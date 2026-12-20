using Codalus.GDScript.Host.Project;
using Codalus.GDScript.Shaders;
using Codalus.LanguageServices.Protocol;
using Codalus.Workbench.Localization.Internal;
using LspSymbolKind = Codalus.LanguageServices.Protocol.SymbolKind;

namespace Codalus.GDScript.Host.Features;

/// <summary>
/// Godot's shaders (<c>.gdshader</c>, <c>.gdshaderinc</c>; the <c>gdshader</c> language), M77d: Godot's own shader
/// front end, ported (<c>src/Codalus.GDScript/Shaders</c>), for the errors and warnings Godot's shader editor shows,
/// worded as Godot words them; its completion and call hints; hover, go to definition, the outline and folding. Includes
/// (<c>#include "res://…"</c>) are read from the open documents, then from disk.
/// </summary>
internal static class ShaderFeature
{
    public const string Source = "Godot Shader";

    /// <summary>The files this feature serves, by extension.</summary>
    public static bool Serves(string uriOrPath) =>
        Path.GetExtension(uriOrPath).ToLowerInvariant() is ".gdshader" or ".gdshaderinc";

    /// <summary>A shader, its project and how its includes are read.</summary>
    public sealed record Context(GodotProject Project, string Path, SourceText Text, ShaderIncludeResolver Include)
    {
        public string ResPath => Project.ToResPath(Path);
    }

    public static Diagnostic[] Diagnostics(Context context)
    {
        var text = context.Text;
        // TODO(issue): the project's global uniforms (project.godot's [shader_globals]), so a global uniform is type-checked.
        var result = ShaderCheck.Run(text.Text, context.ResPath, context.Include);
        var diagnostics = new List<Diagnostic>();
        foreach (var error in result.Errors)
        {
            diagnostics.Add(new Diagnostic(Range(text, error), DiagnosticSeverity.Error, null, Source, Message(error)));
        }

        foreach (var warning in result.Warnings)
        {
            // Godot reports what it found unused before an error too, where the parse stopped; that's noise while typing.
            if (result.Errors.Count > 0 && warning.Code?.StartsWith("UNUSED_", StringComparison.Ordinal) == true)
            {
                continue;
            }

            var unused = warning.Code?.StartsWith("UNUSED_", StringComparison.Ordinal) == true && warning.IncludeFile is null;
            diagnostics.Add(new Diagnostic(Range(text, warning), DiagnosticSeverity.Warning, warning.Code, Source, Message(warning))
            {
                Tags = unused ? [DiagnosticTag.Unnecessary] : null,
            });
        }

        // The lines an #if leaves out, faded as Godot's editor greys them (a hint the Error List doesn't show).
        foreach (var region in result.InactiveRegions)
        {
            var from = Math.Clamp(region.FromLine - 1, 0, text.LineCount - 1);
            var to = Math.Clamp(region.ToLine - 1, from, text.LineCount - 1);
            diagnostics.Add(new Diagnostic(text.RangeOf(text.LineStarts[from], text.LineEnd(to)), DiagnosticSeverity.Hint, null, Source, "inactive")
            {
                Tags = [DiagnosticTag.Unnecessary],
            });
        }

        return [.. diagnostics];
    }

    // A problem in an included file stands on the #include line and says where it is, as Godot's editor does.
    private static string Message(ShaderDiagnostic diagnostic) => diagnostic.IncludeFile is { } file
        ? Localizer.Format("gdshader.diagnostic.inInclude", "{0} (in {1}, line {2})", diagnostic.Message, file, diagnostic.IncludeLine)
        : diagnostic.Message;

    // Godot's span of the problem; at least a character, so the editor can underline it.
    private static LanguageServices.Protocol.Range Range(SourceText text, ShaderDiagnostic diagnostic)
    {
        var start = Math.Clamp(diagnostic.Start, 0, text.Length);
        var end = Math.Clamp(diagnostic.Start + diagnostic.Length, start, text.Length);
        if (end == start)
        {
            if (start < text.Length && text.Text[start] is not ('\n' or '\r'))
            {
                end = start + 1;
            }
            else if (start > 0 && text.Text[start - 1] is not ('\n' or '\r'))
            {
                start--;
            }
        }

        return text.RangeOf(start, end);
    }

    public static CompletionList Complete(Context context, int offset)
    {
        var text = context.Text;
        if (InComment(text.Text, offset))
        {
            return new CompletionList(false, []) { InCommentOrString = true };
        }

        var code = Completable(context, offset);
        var result = ShaderCompletion.Complete(code, context.ResPath, offset, context.Include, IncludePaths(context));
        var items = new List<CompletionItem>(result.Items.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in result.Items)
        {
            if (!seen.Add(item.Label))
            {
                continue; // a macro the preprocessor and the language both offer
            }

            items.Add(new CompletionItem(item.Label)
            {
                Kind = item.Kind switch
                {
                    ShaderCompletionKind.Variable => CompletionItemKind.Variable,
                    ShaderCompletionKind.MemberVariable => CompletionItemKind.Field,
                    ShaderCompletionKind.Constant => CompletionItemKind.Constant,
                    ShaderCompletionKind.Function => CompletionItemKind.Function,
                    ShaderCompletionKind.Keyword => CompletionItemKind.Keyword,
                    ShaderCompletionKind.FilePath => CompletionItemKind.File,
                    _ => CompletionItemKind.Text,
                },
                InsertText = item.InsertText,
                SortText = items.Count.ToString("D5", System.Globalization.CultureInfo.InvariantCulture), // Godot's order
            });
        }

        // What the items replace: the name before the caret, or an include's path up to it.
        var start = offset;
        if (items.Count > 0 && items.TrueForAll(i => i.Kind == CompletionItemKind.File))
        {
            while (start > 0 && text.Text[start - 1] is not ('"' or '\n' or '\r'))
            {
                start--;
            }
        }
        else
        {
            while (start > 0 && (char.IsLetterOrDigit(text.Text[start - 1]) || text.Text[start - 1] == '_'))
            {
                start--;
            }
        }

        return new CompletionList(false, [.. items]) { ItemDefaults = new CompletionItemDefaults(text.RangeOf(start, offset)), InCommentOrString = false };
    }

    // Godot's parser stops at the first error, so an error above the caret leaves only the keywords to offer and no
    // call hint (in Godot's editor too). Its line is blanked, braces kept, before completing: a few times, for a few errors.
    private static string Completable(Context context, int offset) => Completable(context, context.Text.PositionAt(offset).Line, 3);

    // The same for the outline (and hover, go to definition): errors on lines before caretLine (0-based) blanked.
    private static string Completable(Context context, int caretLine, int tries)
    {
        var code = context.Text.Text;
        for (var retry = 0; retry < tries; retry++)
        {
            if (ShaderCheck.Run(code, context.ResPath, context.Include).Errors is not [{ IncludeFile: null } error]
                || error.Line - 1 >= caretLine
                || BlankLine(code, error.Line - 1) is not { } blanked)
            {
                break;
            }

            code = blanked;
        }

        return code;
    }

    // The text with one line's code (0-based) turned to spaces, its braces kept: the same length, so offsets hold.
    private static string? BlankLine(string code, int line)
    {
        var start = 0;
        for (var i = 0; i < line; i++)
        {
            start = code.IndexOf('\n', start) + 1;
            if (start == 0)
            {
                return null;
            }
        }

        var end = code.IndexOf('\n', start);
        end = end < 0 ? code.Length : end;
        var chars = code.ToCharArray();
        var changed = false;
        for (var i = start; i < end; i++)
        {
            if (chars[i] is not ('{' or '}' or ' ' or '\t' or '\r'))
            {
                chars[i] = ' ';
                changed = true;
            }
        }

        return changed ? new string(chars) : null;
    }

    /// <summary>Godot's call hint, as signature help: each overload, the argument the caret is on marked by Godot.</summary>
    public static SignatureHelp? Help(Context context, int offset)
    {
        if (InComment(context.Text.Text, offset))
        {
            return null;
        }

        var hint = ShaderCompletion.Complete(Completable(context, offset), context.ResPath, offset, context.Include).CallHint;
        if (hint.Length == 0)
        {
            return null;
        }

        var signatures = new List<SignatureInformation>();
        var activeSignature = -1;
        var activeParameter = 0;
        foreach (var line in hint.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var label = line.Replace("\uFFFF", string.Empty, StringComparison.Ordinal);
            var open = label.IndexOf('(', StringComparison.Ordinal);
            var close = label.LastIndexOf(')');
            var parameters = open < 0 || close <= open
                ? []
                : label[(open + 1)..close].Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
            var marked = line.IndexOf('\uFFFF', StringComparison.Ordinal);
            var index = marked < 0 || open < 0 ? -1 : line[(open + 1)..marked].Count(c => c == ',');
            if (index >= 0 && activeSignature < 0)
            {
                activeSignature = signatures.Count;
                activeParameter = index;
            }

            signatures.Add(new SignatureInformation(label, null, [.. parameters.Select(p => new ParameterInformation(p, null))])
            {
                ActiveParameter = index >= 0 ? index : null,
            });
        }

        return new SignatureHelp([.. signatures], Math.Max(0, activeSignature), activeParameter);
    }

    public static Hover? Hover(Context context, int offset)
    {
        var text = context.Text;
        if (ShaderHover.At(Completable(context, offset), context.ResPath, offset, context.Include) is not { } symbol)
        {
            return null;
        }

        var markdown = $"```gdshader\n{Signature(symbol)}\n```";
        var note = symbol.Kind switch
        {
            ShaderSymbolKind.Parameter => Localizer.Get("gdscript.hover.parameter", "Parameter"),
            ShaderSymbolKind.LocalVariable => Localizer.Get("gdscript.hover.localVariable", "Local variable"),
            ShaderSymbolKind.LocalConstant => Localizer.Get("gdscript.hover.localConstant", "Local constant"),
            _ => null,
        };
        if (note is not null)
        {
            markdown += "\n\n" + note;
        }

        if (symbol.Declaration is { File: { } file })
        {
            markdown += "\n\n" + Localizer.Format("gdscript.hover.declaredIn", "Declared in {0}.", $"{file}:{symbol.Declaration.Line}");
        }

        return new Hover(MarkupContent.Markdown(markdown), text.RangeOf(symbol.Start, symbol.Start + symbol.Length));
    }

    private static string Signature(ShaderSymbol symbol) => symbol.Kind switch
    {
        ShaderSymbolKind.BuiltinFunction or ShaderSymbolKind.Function or ShaderSymbolKind.Struct => symbol.Detail,
        ShaderSymbolKind.BuiltinVariable when symbol.ReadOnly => $"in {symbol.Detail} {symbol.Name}", // as Godot's documentation shows a read-only built-in
        _ => $"{symbol.Detail} {symbol.Name}",
    };

    public static Location[] Definition(Context context, string uri, int offset)
    {
        var text = context.Text;
        var result = ShaderCheck.Run(Completable(context, offset), context.ResPath, context.Include);
        if (result.SymbolAt(offset)?.Declaration is not { } declaration)
        {
            return [];
        }

        if (declaration.File is null)
        {
            return [new Location(uri, text.RangeOf(declaration.Start, declaration.Start + declaration.Length))];
        }

        if (context.Project.FromResPath(declaration.File) is not { } path)
        {
            return [];
        }

        // In an include, Godot's preprocessor keeps the line, not the column.
        var line = Math.Max(0, declaration.Line - 1);
        var column = Math.Max(0, declaration.Column - 1);
        return [new Location(DocumentUris.FromPath(path), new LanguageServices.Protocol.Range(new Position(line, column), new Position(line, column + declaration.Length)))];
    }

    /// <summary>The outline: the shader's functions, structs, uniforms, varyings and constants, in file order.</summary>
    public static DocumentSymbol[] Symbols(Context context)
    {
        var text = context.Text;
        var result = ShaderCheck.Run(Completable(context, int.MaxValue, 5), context.ResPath, context.Include);
        var symbols = new List<DocumentSymbol>();
        foreach (var symbol in result.Symbols)
        {
            if (!symbol.IsDeclaration || symbol.Declaration is { File: not null })
            {
                continue;
            }

            int? kind = symbol.Kind switch
            {
                ShaderSymbolKind.Function => LspSymbolKind.Function,
                ShaderSymbolKind.Struct => LspSymbolKind.Struct,
                ShaderSymbolKind.Uniform => LspSymbolKind.Property,
                ShaderSymbolKind.Varying => LspSymbolKind.Variable,
                ShaderSymbolKind.Constant => LspSymbolKind.Constant,
                _ => null,
            };
            if (kind is { } k)
            {
                var range = text.RangeOf(symbol.Start, symbol.Start + symbol.Length);
                symbols.Add(new DocumentSymbol(symbol.Name, k, range, range) { Detail = symbol.Detail });
            }
        }

        return [.. symbols];
    }

    /// <summary>Folding: braces, block comments and <c>#if</c> … <c>#endif</c>, each from its first line to its last.</summary>
    public static FoldingRange[] Folding(SourceText text)
    {
        var s = text.Text;
        var ranges = new List<FoldingRange>();
        var braces = new Stack<int>();
        var conditions = new Stack<int>();
        var line = 0;
        var lineStart = true;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\n')
            {
                line++;
                lineStart = true;
                continue;
            }

            if (lineStart && c == '#')
            {
                var end = s.IndexOf('\n', i);
                var directive = s[i..(end < 0 ? s.Length : end)].TrimEnd('\r');
                var word = directive.TrimStart('#').TrimStart();
                if (word.StartsWith("if", StringComparison.Ordinal))
                {
                    conditions.Push(line);
                }
                else if (word.StartsWith("endif", StringComparison.Ordinal) && conditions.TryPop(out var from) && line - 1 > from)
                {
                    ranges.Add(new FoldingRange(from, line - 1) { Kind = FoldingKinds.Region });
                }

                i = (end < 0 ? s.Length : end) - 1;
                continue;
            }

            if (!char.IsWhiteSpace(c))
            {
                lineStart = false;
            }

            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                var end = s.IndexOf('\n', i);
                i = (end < 0 ? s.Length : end) - 1;
            }
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                var from = line;
                var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? s.Length : end + 2;
                line += s.AsSpan(i, end - i).Count('\n');
                if (line > from)
                {
                    ranges.Add(new FoldingRange(from, line) { Kind = FoldingKinds.Comment });
                }

                i = end - 1;
            }
            else if (c == '{')
            {
                braces.Push(line);
            }
            else if (c == '}' && braces.TryPop(out var from) && line > from)
            {
                ranges.Add(new FoldingRange(from, line - 1));
            }
        }

        return [.. ranges.Where(r => r.EndLine > r.StartLine).OrderBy(r => r.StartLine)];
    }

    /// <summary>Whether <paramref name="offset"/> is in a comment (Godot's editor completes nowhere there).</summary>
    public static bool InComment(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        for (var i = 0; i < offset; i++)
        {
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                var end = text.IndexOf('\n', i);
                if (end < 0 || end >= offset)
                {
                    return true;
                }

                i = end;
            }
            else if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0 || end + 2 > offset)
                {
                    return true;
                }

                i = end + 1;
            }
            else if (text[i] == '"')
            {
                var end = text.IndexOfAny(['"', '\n'], i + 1);
                if (end < 0 || end >= offset)
                {
                    return false; // an include's path: completed
                }

                i = end;
            }
        }

        return false;
    }

    // The project's shader includes, for #include "…" (Godot's editor lists them all).
    private static List<string> IncludePaths(Context context)
    {
        var paths = new List<string>();
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true };
            foreach (var file in Directory.EnumerateFiles(context.Project.Root, "*.gdshaderinc", options))
            {
                var relative = System.IO.Path.GetRelativePath(context.Project.Root, file);
                if (relative.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar).Any(part => part.StartsWith('.')) || Paths.Same(file, context.Path))
                {
                    continue; // Godot's own folders (.godot) and the file itself
                }

                paths.Add(context.Project.ToResPath(file));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        paths.Sort(StringComparer.Ordinal);
        return paths;
    }
}
