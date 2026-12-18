using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// Folding ranges from the syntax tree (Roslyn's block structure service is internal): namespaces, types, members,
/// accessors, statements' blocks (<c>if</c>, <c>else</c>, loops, <c>try</c>, <c>catch</c>, <c>finally</c>, <c>using</c>,
/// <c>lock</c> and the others, and plain nested blocks), multi-line lambdas, initializers, anonymous objects and property
/// patterns, <c>#region</c> blocks, groups of <c>using</c> directives, and comment blocks: every pair of braces over
/// several lines. A range starts on the line where its declaration or statement begins and ends at its closing brace,
/// or on the line before it when the statement goes on after the brace (<c>} else {</c>), so that line stays. Members and
/// accessors are of kind <c>member</c>: Collapse to Definitions folds them (with <c>using</c> groups and comments), as
/// the classic IDE does, and leaves namespaces, types, regions and local functions open.
/// </summary>
internal static class FoldingFeature
{
    public static async Task<FoldingRange[]> FoldingRangesAsync(Document document, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return [];
        }

        if (document.Project.Language == LanguageNames.VisualBasic)
        {
            return [.. VisualBasicStructure.Folding(root, text, cancellationToken)];
        }

        var ranges = new List<FoldingRange>();
        void Add(int start, int end, string? kind = null, string? collapsed = null)
        {
            var startLine = text.Lines.GetLineFromPosition(start);
            var endLine = text.Lines.GetLinePosition(end).Line;
            if (endLine > startLine.LineNumber)
            {
                ranges.Add(new FoldingRange(startLine.LineNumber, endLine)
                {
                    StartCharacter = startLine.End - startLine.Start,
                    Kind = kind,
                    CollapsedText = collapsed,
                });
            }
        }

        foreach (var node in root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case NamespaceDeclarationSyntax ns:
                    Add(HeaderStart(ns), ns.Span.End);
                    break;
                case BaseTypeDeclarationSyntax type:
                    Add(HeaderStart(type), type.Span.End);
                    break;
                case BaseMethodDeclarationSyntax { Body: not null } or BaseMethodDeclarationSyntax { ExpressionBody: not null }:
                case PropertyDeclarationSyntax or IndexerDeclarationSyntax or EventDeclarationSyntax:
                    Add(HeaderStart(node), node.Span.End, FoldingKinds.Member);
                    break;
                case LocalFunctionStatementSyntax:
                    Add(HeaderStart(node), node.Span.End);
                    break;
                case AccessorDeclarationSyntax { Body: not null } accessor:
                    Add(HeaderStart(accessor), accessor.Span.End, FoldingKinds.Member);
                    break;
                case AnonymousFunctionExpressionSyntax { Block: { } block }:
                    Add(block.OpenBraceToken.SpanStart, block.Span.End);
                    break;
                case BlockSyntax { Parent: (StatementSyntax and not LocalFunctionStatementSyntax) or ElseClauseSyntax or CatchClauseSyntax or FinallyClauseSyntax or SwitchSectionSyntax or GlobalStatementSyntax } block:
                    Add(StatementHeaderStart(block), StatementBlockEnd(block, text));
                    break;
                case InitializerExpressionSyntax initializer:
                    Add(initializer.OpenBraceToken.SpanStart, initializer.Span.End);
                    break;
                case AnonymousObjectCreationExpressionSyntax anonymous:
                    Add(anonymous.OpenBraceToken.SpanStart, anonymous.Span.End);
                    break;
                case PropertyPatternClauseSyntax pattern:
                    Add(pattern.OpenBraceToken.SpanStart, pattern.Span.End);
                    break;
                case SwitchStatementSyntax or SwitchExpressionSyntax:
                    Add(node.SpanStart, node.Span.End);
                    break;
            }
        }

        // #region … #endregion
        // The tree's directives, in document order: a walk of every trivia (into documentation comments' structure too)
        // was a large file's slowest folding pass.
        var regions = new List<RegionDirectiveTriviaSyntax>();
        if (root is CSharpSyntaxNode csharp && root.ContainsDirectives)
        {
            for (var directive = csharp.GetFirstDirective(d => d is RegionDirectiveTriviaSyntax); directive is not null; directive = directive.GetNextDirective(d => d is RegionDirectiveTriviaSyntax))
            {
                regions.Add((RegionDirectiveTriviaSyntax)directive);
            }
        }

        foreach (var region in regions)
        {
            if (region.GetRelatedDirectives().OfType<EndRegionDirectiveTriviaSyntax>().FirstOrDefault() is { } end)
            {
                var label = region.EndOfDirectiveToken.LeadingTrivia.ToString().Trim();
                Add(region.SpanStart, end.Span.End, FoldingKinds.Region, label.Length > 0 ? label : "#region");
            }
        }

        AddUsingGroups(root, Add);
        AddCommentBlocks(root, text, Add, cancellationToken);
        return [.. ranges.DistinctBy(r => (r.StartLine, r.EndLine)).OrderBy(r => r.StartLine)];
    }

    /// <summary>Where a declaration's header starts: after attributes and documentation comments.</summary>
    private static int HeaderStart(SyntaxNode node)
    {
        var attributes = node switch
        {
            MemberDeclarationSyntax member => member.AttributeLists,
            AccessorDeclarationSyntax accessor => accessor.AttributeLists,
            LocalFunctionStatementSyntax local => local.AttributeLists,
            _ => default,
        };
        var first = attributes.Count > 0 ? attributes.Last().GetLastToken().GetNextToken() : node.GetFirstToken();
        return first.SpanStart;
    }

    /// <summary>
    /// Where a statement's block folds from: its statement's keyword (<c>if</c>, <c>else</c>, <c>for</c>, <c>catch</c>,
    /// <c>await using</c>…), as the classic IDE folds it, or the block's own brace for a block that is a statement itself.
    /// </summary>
    private static int StatementHeaderStart(BlockSyntax block) => block.Parent switch
    {
        ElseClauseSyntax clause => clause.ElseKeyword.SpanStart,
        CatchClauseSyntax clause => clause.CatchKeyword.SpanStart,
        FinallyClauseSyntax clause => clause.FinallyKeyword.SpanStart,
        BlockSyntax or SwitchSectionSyntax or GlobalStatementSyntax or LabeledStatementSyntax => block.OpenBraceToken.SpanStart,
        StatementSyntax statement => (statement.AttributeLists.Count > 0 ? statement.AttributeLists.Last().GetLastToken().GetNextToken() : statement.GetFirstToken()).SpanStart,
        _ => block.OpenBraceToken.SpanStart,
    };

    /// <summary>
    /// Where a statement's block folds to: its closing brace, or the end of the line before it when the statement goes on
    /// after the brace on the same line (<c>} else {</c>, <c>} catch {</c>, <c>} finally {</c>, <c>} while (…);</c>), so a
    /// collapsed <c>if</c> leaves its <c>else</c> in sight.
    /// </summary>
    private static int StatementBlockEnd(BlockSyntax block, SourceText text)
    {
        var close = block.CloseBraceToken;
        var next = close.GetNextToken();
        var closeLine = text.Lines.GetLineFromPosition(close.SpanStart).LineNumber;
        if (!close.IsMissing && closeLine > 0
            && next.Parent is ElseClauseSyntax or CatchClauseSyntax or FinallyClauseSyntax or DoStatementSyntax
            && text.Lines.GetLineFromPosition(next.SpanStart).LineNumber == closeLine)
        {
            return text.Lines[closeLine - 1].End;
        }

        return block.Span.End;
    }

    private static void AddUsingGroups(SyntaxNode root, Action<int, int, string?, string?> add)
    {
        // Usings are only in the compilation unit and namespaces: a walk into those, not into every member's body.
        foreach (var container in root.DescendantNodesAndSelf(descendIntoChildren: n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
                     .Where(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax))
        {
            var usings = container switch
            {
                CompilationUnitSyntax unit => unit.Usings,
                BaseNamespaceDeclarationSyntax ns => ns.Usings,
                _ => default,
            };
            if (usings.Count > 1)
            {
                add(usings[0].SpanStart, usings[^1].Span.End, FoldingKinds.Imports, "using …");
            }
        }
    }

    /// <summary>Runs of two or more single-line comments, documentation comments, and multi-line block comments.</summary>
    private static void AddCommentBlocks(SyntaxNode root, SourceText text, Action<int, int, string?, string?> add, CancellationToken cancellationToken)
    {
        int? runStart = null;
        int runEnd = 0, runLine = -2, runCount = 0;
        string? runLabel = null;
        void Flush()
        {
            if (runStart is { } start && runCount > 1)
            {
                add(start, runEnd, FoldingKinds.Comment, runLabel);
            }

            runStart = null;
            runCount = 0;
        }

        foreach (var trivia in root.DescendantTrivia())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (trivia.Kind())
            {
                case SyntaxKind.SingleLineCommentTrivia:
                    var line = text.Lines.GetLineFromPosition(trivia.SpanStart).LineNumber;
                    if (runStart is null || line != runLine + 1)
                    {
                        Flush();
                        runStart = trivia.SpanStart;
                        runLabel = trivia.ToString().Trim() + " …";
                    }

                    runEnd = trivia.Span.End;
                    runLine = line;
                    runCount++;
                    break;
                case SyntaxKind.SingleLineDocumentationCommentTrivia:
                    Flush();
                    var docEnd = trivia.Span.End;
                    while (docEnd > trivia.SpanStart && char.IsWhiteSpace(text[docEnd - 1]))
                    {
                        docEnd--;
                    }

                    var summary = trivia.GetStructure() is DocumentationCommentTriviaSyntax doc
                        ? doc.Content.OfType<XmlElementSyntax>().FirstOrDefault(e => e.StartTag.Name.LocalName.Text == "summary")?.Content.ToString()
                        : null;
                    var collapsed = summary is null ? "/// …" : "/// " + string.Join(' ', summary.Replace("///", string.Empty, StringComparison.Ordinal).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) + " …";
                    add(trivia.SpanStart, docEnd, FoldingKinds.Comment, collapsed);
                    break;
                case SyntaxKind.MultiLineCommentTrivia:
                    Flush();
                    add(trivia.SpanStart, trivia.Span.End, FoldingKinds.Comment, "/* … */");
                    break;
                case SyntaxKind.WhitespaceTrivia:
                case SyntaxKind.EndOfLineTrivia:
                    break;
                default:
                    Flush();
                    break;
            }
        }

        Flush();
    }
}
