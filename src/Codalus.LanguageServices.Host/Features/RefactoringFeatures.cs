using System.Globalization;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Options;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Text;
using Location = Codalus.LanguageServices.Protocol.Location;
using SymbolKind = Codalus.LanguageServices.Protocol.SymbolKind;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>Find All References and Rename with <see cref="SymbolFinder"/> and <see cref="Renamer"/>.</summary>
internal static class ReferencesFeature
{
    public static async Task<Location[]> ReferencesAsync(Document document, int position, bool includeDeclaration, CancellationToken cancellationToken)
    {
        if (await NavigationFeature.SymbolAtAsync(document, position, cancellationToken).ConfigureAwait(false) is not { } symbol)
        {
            return [];
        }

        var solution = document.Project.Solution;
        var result = new List<Location>();
        foreach (var referenced in await SymbolFinder.FindReferencesAsync(symbol, solution, cancellationToken).ConfigureAwait(false))
        {
            if (includeDeclaration)
            {
                result.AddRange(await NavigationFeature.LocationsAsync(solution, referenced.Definition.Locations, cancellationToken).ConfigureAwait(false));
            }

            foreach (var reference in referenced.Locations.Where(l => !l.IsImplicit))
            {
                if (Razor.RazorLocations.IsRazorGenerated(reference.Location.SourceTree?.FilePath))
                {
                    // A reference in a Razor file's generated C#: where it is in the Razor file, unless the generator wrote it.
                    if (reference.Location.GetMappedLineSpan() is { HasMappedPath: true } mapped && Razor.RazorFiles.IsRazor(mapped.Path))
                    {
                        result.Add(new Location(DocumentUris.FromPath(Path.GetFullPath(mapped.Path)), Positions.ToRange(mapped.Span)));
                    }

                    continue;
                }

                var text = await reference.Document.GetTextAsync(cancellationToken).ConfigureAwait(false);
                result.Add(new Location(WorkspaceManager.UriOf(reference.Document), Positions.ToRange(text, reference.Location.SourceSpan)));
            }
        }

        return [.. result.Distinct().OrderBy(l => l.Uri, StringComparer.Ordinal).ThenBy(l => l.Range.Start.Line).ThenBy(l => l.Range.Start.Character)];
    }
}

internal static class RenameFeature
{
    /// <summary>The identifier to rename at <paramref name="position"/>, if it is a symbol defined in the solution.</summary>
    public static async Task<PrepareRenameResult?> PrepareAsync(Document document, int position, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return null;
        }

        var token = root.FindToken(position);
        if (!token.IsKind(SyntaxKind.IdentifierToken) && position > 0)
        {
            token = root.FindToken(position - 1);
        }

        if (!token.IsKind(SyntaxKind.IdentifierToken)
            || await NavigationFeature.SymbolAtAsync(document, token.SpanStart, cancellationToken).ConfigureAwait(false) is not { } symbol
            || !symbol.Locations.Any(l => l.IsInSource && document.Project.Solution.GetDocument(l.SourceTree) is not null))
        {
            return null;
        }

        return new PrepareRenameResult(Positions.ToRange(text, token.Span), token.ValueText);
    }

    public static async Task<WorkspaceEdit?> RenameAsync(Document document, int position, string newName, Func<string, int?> versionOf, CancellationToken cancellationToken)
    {
        if (!SyntaxFacts.IsValidIdentifier(newName)
            || await NavigationFeature.SymbolAtAsync(document, position, cancellationToken).ConfigureAwait(false) is not { } symbol)
        {
            return null;
        }

        var solution = document.Project.Solution;
        var renamed = await Renamer.RenameSymbolAsync(solution, symbol, new SymbolRenameOptions(), newName, cancellationToken).ConfigureAwait(false);
        var edit = await WorkspaceEdits.ComputeAsync(solution, renamed, versionOf, cancellationToken).ConfigureAwait(false);

        // Its uses in Razor files (#391): the generated C# maps them back; Renamer leaves generated documents alone.
        edit = await Razor.RazorRename.WithRazorAsync(edit, solution, symbol, newName, versionOf, cancellationToken).ConfigureAwait(false);

        // Its uses in the solution's XAML (M64, ADR 0103): binding paths, x:Class, types, x:Static, event handlers.
        return await Xaml.XamlRename.WithXamlAsync(edit, solution, symbol, newName, versionOf, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Formatting with Roslyn's formatter, which follows the project's <c>.editorconfig</c>.</summary>
internal static class FormattingFeature
{
    /// <summary>
    /// C#'s <c>}</c>, <c>;</c> and Enter between an empty block's braces; Visual Basic's Enter and <c>&gt;</c> (M35,
    /// <see cref="VisualBasicPrettyListing"/>).
    /// </summary>
    public static DocumentOnTypeFormattingOptions OnTypeOptions => new("}", [";", "\n", ">"]);

    public static async Task<Protocol.TextEdit[]> FormatAsync(Document document, TextSpan? span, Protocol.FormattingOptions? editor, CancellationToken cancellationToken)
    {
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var options = await OptionsAsync(document, editor, cancellationToken).ConfigureAwait(false);
        var formatted = span is { } s
            ? await Formatter.FormatAsync(document, s, options, cancellationToken).ConfigureAwait(false)
            : await Formatter.FormatAsync(document, options, cancellationToken).ConfigureAwait(false);
        var changes = await formatted.GetTextChangesAsync(document, cancellationToken).ConfigureAwait(false);
        return [.. changes.Select(c => new Protocol.TextEdit(Positions.ToRange(text, c.Span), InDocumentsLineEndings(c.NewText, text)))];
    }

    /// <summary>
    /// What a document's <c>.editorconfig</c> says of its indentation: each null when it doesn't say (or there's none),
    /// so the editor's own setting applies (#788). As the EditorConfig specification has it, <c>tab_width</c> defaults
    /// to <c>indent_size</c>, and <c>indent_size</c> (missing, or <c>tab</c>) to <c>tab_width</c>.
    /// </summary>
    public static (bool? InsertSpaces, int? TabSize, int? IndentSize) EditorConfigIndentation(AnalyzerConfigOptions config)
    {
        bool? insertSpaces = config.TryGetValue("indent_style", out var style) ? style.ToLowerInvariant() switch
        {
            "space" => true,
            "tab" => false,
            _ => null,
        } : null;
        var tabWidth = Size(config, "tab_width");
        var indentSize = Size(config, "indent_size");
        return (insertSpaces, tabWidth ?? indentSize, indentSize ?? tabWidth);

        static int? Size(AnalyzerConfigOptions config, string key) =>
            config.TryGetValue(key, out var value) && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : null;
    }

    /// <summary>
    /// The options to format <paramref name="document"/> with: the indentation its <c>.editorconfig</c> sets, and the
    /// editor's (<paramref name="editor"/>, from the request, as LSP has it) where it doesn't, instead of Roslyn's own
    /// default of four spaces whatever the user's <c>editor.insertSpaces</c> (#788); the rest is the document's. Null
    /// without editor options: the document's own.
    /// </summary>
    internal static async Task<OptionSet?> OptionsAsync(Document document, Protocol.FormattingOptions? editor, CancellationToken cancellationToken)
    {
        if (editor is null || await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false) is not { } tree)
        {
            return null;
        }

        var (insertSpaces, tabSize, indentSize) = EditorConfigIndentation(document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(tree));
        var size = Math.Clamp(editor.TabSize, 1, 64);
        return (await document.GetOptionsAsync(cancellationToken).ConfigureAwait(false))
            .WithChangedOption(Microsoft.CodeAnalysis.Formatting.FormattingOptions.UseTabs, !(insertSpaces ?? editor.InsertSpaces))
            .WithChangedOption(Microsoft.CodeAnalysis.Formatting.FormattingOptions.TabSize, tabSize ?? size)
            .WithChangedOption(Microsoft.CodeAnalysis.Formatting.FormattingOptions.IndentationSize, indentSize ?? size);
    }

    /// <summary>
    /// Whether <paramref name="options"/> (<see cref="OptionsAsync"/>'s) indent as Roslyn's own options for
    /// <paramref name="document"/> do (its <c>.editorconfig</c>'s, else four spaces), which its code actions go by (#830).
    /// </summary>
    internal static async Task<bool> IsRoslynsAsync(Document document, OptionSet options, CancellationToken cancellationToken)
    {
        var own = await document.GetOptionsAsync(cancellationToken).ConfigureAwait(false);
        var language = document.Project.Language;
        return options.GetOption(Microsoft.CodeAnalysis.Formatting.FormattingOptions.UseTabs, language) == own.GetOption(Microsoft.CodeAnalysis.Formatting.FormattingOptions.UseTabs, language)
            && options.GetOption(Microsoft.CodeAnalysis.Formatting.FormattingOptions.TabSize, language) == own.GetOption(Microsoft.CodeAnalysis.Formatting.FormattingOptions.TabSize, language)
            && options.GetOption(Microsoft.CodeAnalysis.Formatting.FormattingOptions.IndentationSize, language) == own.GetOption(Microsoft.CodeAnalysis.Formatting.FormattingOptions.IndentationSize, language);
    }

    /// <summary>
    /// <paramref name="changed"/> with what a code action wrote in each C# and Visual Basic document it changed given the
    /// document's own line ending (Roslyn writes the OS's, CRLF on Windows, where the <c>.editorconfig</c> sets no
    /// <c>end_of_line</c>: a file with LF lines got CRLF ones mixed in, Windows nightly 50696418829), and formatted again
    /// where <see cref="OptionsAsync"/>'s indentation isn't Roslyn's own: a fix formats the code it writes with the
    /// <c>.editorconfig</c>'s indentation, else four spaces, whatever <paramref name="editor"/> says, and Roslyn's way to
    /// give it the editor's (the solution's fallback options) isn't public (#830). Only the changed spans of the
    /// documents it changed, and the whole of those it added, are formatted; without editor options, none.
    /// </summary>
    internal static async Task<Solution> FormatChangesAsync(Solution original, Solution changed, Protocol.FormattingOptions? editor, CancellationToken cancellationToken)
    {
        var result = changed;
        foreach (var project in changed.GetChanges(original).GetProjectChanges())
        {
            foreach (var id in project.GetChangedDocuments(onlyGetDocumentsWithTextChanges: true).Concat(project.GetAddedDocuments()))
            {
                if (result.GetDocument(id) is not { SupportsSyntaxTree: true } document)
                {
                    continue;
                }

                var before = original.GetDocument(id);
                if (editor is not null
                    && await OptionsAsync(document, editor, cancellationToken).ConfigureAwait(false) is { } options
                    && !await IsRoslynsAsync(document, options, cancellationToken).ConfigureAwait(false))
                {
                    var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
                    var spans = before is not null
                        ? Changed(await document.GetTextChangesAsync(before, cancellationToken).ConfigureAwait(false))
                        : [new TextSpan(0, text.Length)];
                    if (spans.Count > 0)
                    {
                        var formatted = await Formatter.FormatAsync(document, spans, options, cancellationToken: cancellationToken).ConfigureAwait(false);
                        result = result.WithDocumentText(id, await formatted.GetTextAsync(cancellationToken).ConfigureAwait(false));
                        document = result.GetDocument(id)!;
                    }
                }

                // Last, so that the lines it widens the changes to aren't formatted.
                if (before is not null)
                {
                    var beforeText = await before.GetTextAsync(cancellationToken).ConfigureAwait(false);
                    var written = await document.GetTextChangesAsync(before, cancellationToken).ConfigureAwait(false);
                    result = result.WithDocumentText(id, InDocumentsLineEndings(beforeText, await document.GetTextAsync(cancellationToken).ConfigureAwait(false), written));
                }
            }
        }

        return result;

        // The changes' spans in the changed text (theirs are in the original's).
        static List<TextSpan> Changed(IEnumerable<TextChange> changes)
        {
            var spans = new List<TextSpan>();
            var delta = 0;
            foreach (var change in changes.OrderBy(c => c.Span.Start))
            {
                var length = change.NewText?.Length ?? 0;
                if (length > 0)
                {
                    spans.Add(new TextSpan(change.Span.Start + delta, length));
                }

                delta += length - change.Span.Length;
            }

            return spans;
        }
    }

    /// <summary>
    /// Roslyn's "Fix formatting" (IDE0055) with the editor's indentation: Roslyn's own formats with its defaults, so on
    /// a line indented with spaces in a file in tabs it changes nothing (#830).
    /// </summary>
    internal static async Task<Solution> FormatSpanAsync(Document document, TextSpan span, OptionSet options, CancellationToken cancellationToken)
    {
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var formatted = await Formatter.FormatAsync(document, span, options, cancellationToken).ConfigureAwait(false);
        var changes = await formatted.GetTextChangesAsync(document, cancellationToken).ConfigureAwait(false);
        return document.WithText(text.WithChanges(changes.Select(c => new TextChange(c.Span, InDocumentsLineEndings(c.NewText, text))))).Project.Solution;
    }

    /// <summary>
    /// <paramref name="after"/> (<paramref name="before"/> with <paramref name="changes"/>) with the lines the changes
    /// touch ending as <paramref name="before"/>'s do (<see cref="InDocumentsLineEndings(string?, SourceText)"/>). Each
    /// change is widened to whole lines first, those sharing a line made one: a diff can split a CRLF, replacing
    /// <c>" => 2;\r"</c> and keeping its <c>\n</c>, and the text of that change alone can't be given the right ending.
    /// </summary>
    internal static SourceText InDocumentsLineEndings(SourceText before, SourceText after, IEnumerable<TextChange> changes)
    {
        var lines = new List<(int Start, int End, int NewStart, int NewEnd)>();
        var delta = 0;
        foreach (var change in changes.OrderBy(c => c.Span.Start))
        {
            var start = before.Lines.GetLineFromPosition(change.Span.Start).Start;
            var end = before.Lines.GetLineFromPosition(change.Span.End).EndIncludingLineBreak;
            var deltaAfter = delta + (change.NewText?.Length ?? 0) - change.Span.Length;
            if (lines.Count > 0 && start <= lines[^1].End)
            {
                var last = lines[^1];
                end = Math.Max(end, last.End);
                lines[^1] = (last.Start, end, last.NewStart, end + deltaAfter);
            }
            else
            {
                lines.Add((start, end, start + delta, end + deltaAfter));
            }

            delta = deltaAfter;
        }

        return before.WithChanges(lines.Select(l => new TextChange(TextSpan.FromBounds(l.Start, l.End), InDocumentsLineEndings(after.ToString(TextSpan.FromBounds(l.NewStart, l.NewEnd)), before))));
    }

    /// <summary>
    /// <paramref name="newText"/> with the document's own line ending: without <c>end_of_line</c> in the
    /// <c>.editorconfig</c>, Roslyn's formatter inserts the OS's (CRLF on Windows), so a file with LF lines got CRLF
    /// ones mixed in (Windows CI, runs 43452171892 and 43458220239).
    /// </summary>
    internal static string InDocumentsLineEndings(string? newText, SourceText text)
    {
        if (string.IsNullOrEmpty(newText) || !newText.Contains('\n', StringComparison.Ordinal))
        {
            return newText ?? string.Empty;
        }

        foreach (var line in text.Lines)
        {
            if (line.EndIncludingLineBreak > line.End)
            {
                return newText.ReplaceLineEndings(text.ToString(TextSpan.FromBounds(line.End, line.EndIncludingLineBreak)));
            }
        }

        return newText; // no line break yet: the formatter's
    }

    /// <summary>
    /// After <c>}</c>: the block it closes; after <c>;</c>: the statement or member it ends; after Enter between an empty
    /// block's braces: where its opening brace goes (<see cref="OpenBraceAsync"/>).
    /// </summary>
    public static async Task<Protocol.TextEdit[]> OnTypeAsync(Document document, int position, string ch, Protocol.FormattingOptions? editor, CancellationToken cancellationToken)
    {
        if (document.Project.Language == LanguageNames.VisualBasic)
        {
            return await VisualBasicPrettyListing.OnTypeAsync(document, position, ch, cancellationToken).ConfigureAwait(false);
        }

        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || position == 0)
        {
            return [];
        }

        if (ch == "\n")
        {
            return await OpenBraceAsync(document, root, position, editor, cancellationToken).ConfigureAwait(false);
        }

        var token = root.FindToken(position - 1);
        var node = (ch, token.Kind()) switch
        {
            ("}", SyntaxKind.CloseBraceToken) => token.Parent,
            (";", SyntaxKind.SemicolonToken) => token.Parent?.FirstAncestorOrSelf<SyntaxNode>(n => n is StatementSyntax or MemberDeclarationSyntax or UsingDirectiveSyntax),
            _ => null,
        };
        return node is null || node.ContainsDiagnostics && ch == ";"
            ? []
            : await FormatAsync(document, node.FullSpan, editor, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Enter between an empty block's braces, which the editor has split onto lines of their own with the caret on the
    /// line between: the opening brace goes where the formatter puts it (<c>csharp_new_line_before_open_brace</c>, on a
    /// line of its own by default), as the classic IDE's brace completion. Only the text before the brace changes: the
    /// caret's line and the closing brace's are the editor's.
    /// </summary>
    private static async Task<Protocol.TextEdit[]> OpenBraceAsync(Document document, SyntaxNode root, int position, Protocol.FormattingOptions? editor, CancellationToken cancellationToken)
    {
        var close = root.FindToken(position);
        var open = close.GetPreviousToken();
        var before = open.GetPreviousToken();
        if (!close.IsKind(SyntaxKind.CloseBraceToken) || !open.IsKind(SyntaxKind.OpenBraceToken) || open.Parent != close.Parent
            || open.Parent is InterpolationSyntax || before.IsKind(SyntaxKind.None) || close.SpanStart < position || open.Span.End >= position)
        {
            return [];
        }

        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        if (text.Lines.GetLineFromPosition(open.SpanStart).LineNumber == text.Lines.GetLineFromPosition(position).LineNumber)
        {
            return [];
        }

        var options = await OptionsAsync(document, editor, cancellationToken).ConfigureAwait(false);
        var formatted = await Formatter.FormatAsync(document, TextSpan.FromBounds(before.Span.End, open.Span.End), options, cancellationToken).ConfigureAwait(false);
        var changes = await formatted.GetTextChangesAsync(document, cancellationToken).ConfigureAwait(false);
        return [.. changes.Where(c => c.Span.Start >= before.Span.End && c.Span.End <= open.SpanStart)
            .Select(c => new Protocol.TextEdit(Positions.ToRange(text, c.Span), InDocumentsLineEndings(c.NewText, text)))];
    }
}

/// <summary>Go To All's symbol search: declarations in the solution matching a (camel-case or substring) pattern.</summary>
internal static class WorkspaceSymbolsFeature
{
    private const int MaxResults = 200;

    public static async Task<SymbolInformation[]> SearchAsync(Solution solution, ProjectId miscellaneous, string query, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var found = new List<ISymbol>();
        foreach (var project in solution.Projects.Where(p => p.Id != miscellaneous))
        {
            found.AddRange(await SymbolFinder.FindSourceDeclarationsWithPatternAsync(project, query.Trim(), SymbolFilter.TypeAndMember, cancellationToken).ConfigureAwait(false));
            if (found.Count > MaxResults * 4)
            {
                break;
            }
        }

        var result = new List<SymbolInformation>();
        foreach (var symbol in found
                     .Where(s => !s.IsImplicitlyDeclared && s.Locations.Any(l => l.IsInSource))
                     .DistinctBy(s => (s.Name, s.Locations.First().SourceTree?.FilePath, s.Locations.First().SourceSpan.Start))
                     .OrderBy(s => s.Name.StartsWith(query.Trim(), StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                     .ThenBy(s => s.Name.Length)
                     .ThenBy(s => s.Name, StringComparer.Ordinal)
                     .Take(MaxResults))
        {
            var locations = await NavigationFeature.LocationsAsync(solution, symbol.Locations.Take(1), cancellationToken).ConfigureAwait(false);
            if (locations.Length > 0)
            {
                result.Add(new SymbolInformation(symbol.Name, Kind(symbol), locations[0]) { ContainerName = symbol.ContainingSymbol?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) });
            }
        }

        return [.. result];
    }

    internal static int Kind(ISymbol symbol) => symbol switch
    {
        INamedTypeSymbol { TypeKind: TypeKind.Interface } => SymbolKind.Interface,
        INamedTypeSymbol { TypeKind: TypeKind.Enum } => SymbolKind.Enum,
        INamedTypeSymbol { TypeKind: TypeKind.Struct } => SymbolKind.Struct,
        INamedTypeSymbol => SymbolKind.Class,
        IMethodSymbol { MethodKind: MethodKind.Constructor } => SymbolKind.Constructor,
        IMethodSymbol => SymbolKind.Method,
        IPropertySymbol => SymbolKind.Property,
        IFieldSymbol { IsConst: true } => SymbolKind.Constant,
        IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => SymbolKind.EnumMember,
        IFieldSymbol => SymbolKind.Field,
        IEventSymbol => SymbolKind.Event,
        _ => SymbolKind.Variable,
    };
}
