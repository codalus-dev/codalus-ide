// The public face of the shader language port: checking a shader as Godot's shader editor does
// (editor/shader/shader_text_editor.cpp's _validate_script, tag 4.8-stable), completion as its _code_complete_script
// does, and hover, which Godot's editor doesn't have. Godot Engine is MIT-licensed:
// Copyright (c) 2014-present Godot Engine contributors; Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// As Godot's editor: a .gdshaderinc is checked as an include (no shader type, the unused-global warnings off), a
// preprocessor error stops the check, an error in an include is on the #include line and names the include's file and
// line, and completion offers the preprocessor's options first and its macros after the language's identifiers. Every
// warning is on (Godot's project settings' default). Not ported: the editor's message text ("Error at line %d:"), its
// colors and panels (presentation; the diagnostics carry the same facts), its check that the caret isn't in a comment
// before completing (the caller knows its editor's comments), and the project's global uniforms (Godot's editor asks
// the project settings; without them, global uniforms aren't checked). Completion above a preprocessor error uses the
// preprocessor's output up to the error, where Godot's has none.

using System.Text;

namespace Codalus.GDScript.Shaders;

/// <summary>
/// Reads a shader include file for <c>#include</c>: gets the include's <c>res://</c> path (relative paths are already
/// resolved against the including file's folder, as Godot does) and returns its code, or null when there's no such
/// file.
/// </summary>
public delegate string? ShaderIncludeResolver(string path);

/// <summary>What a name in a shader stands for.</summary>
public enum ShaderSymbolKind
{
    /// <summary>A built-in function (<c>texture</c>, <c>mix</c>) or a stage function (<c>light_compute</c>).</summary>
    BuiltinFunction,

    /// <summary>A function the shader declares.</summary>
    Function,

    /// <summary>A struct the shader declares.</summary>
    Struct,

    /// <summary>A struct's member.</summary>
    StructMember,

    /// <summary>A uniform (global and instance uniforms included).</summary>
    Uniform,

    /// <summary>A varying.</summary>
    Varying,

    /// <summary>A function's parameter.</summary>
    Parameter,

    /// <summary>A local variable.</summary>
    LocalVariable,

    /// <summary>A local constant.</summary>
    LocalConstant,

    /// <summary>A built-in variable of the shader type and processor function (<c>ALBEDO</c>, <c>TIME</c>).</summary>
    BuiltinVariable,

    /// <summary>A constant the shader declares.</summary>
    Constant,
}

/// <summary>An error or a warning, where the checked file shows it.</summary>
/// <param name="Message">Godot's message, in Godot's English.</param>
/// <param name="Code">A warning's name as Godot's <c>ShaderWarning</c> has it (<c>UNUSED_UNIFORM</c>); null for an error.</param>
/// <param name="Line">The line in the checked file, from 1. A problem in an included file is on the <c>#include</c> line.</param>
/// <param name="Column">The column, from 1, in UTF-16 code units.</param>
/// <param name="Start">The offset in the checked file, in UTF-16 code units.</param>
/// <param name="Length">The length to underline, in UTF-16 code units.</param>
/// <param name="IncludeFile">The included file the problem is in, or null when it's in the checked file.</param>
/// <param name="IncludeLine">The line in <paramref name="IncludeFile"/>, from 1; 0 when it's in the checked file.</param>
public sealed record ShaderDiagnostic(string Message, string? Code, int Line, int Column, int Start, int Length, string? IncludeFile, int IncludeLine);

/// <summary>Where something is declared.</summary>
/// <param name="File">The included file, or null for the checked file.</param>
/// <param name="Line">The line, from 1.</param>
/// <param name="Column">The column, from 1, in UTF-16 code units; 0 in an included file (Godot's preprocessor collapses its white space).</param>
/// <param name="Start">The offset in the checked file; -1 in an included file.</param>
/// <param name="Length">The name's length.</param>
public sealed record ShaderLocation(string? File, int Line, int Column, int Start, int Length);

/// <summary>A name in the checked file and what it stands for.</summary>
/// <param name="Name">The name.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Detail">Its type as written in a declaration (<c>uniform vec4</c>, <c>const float</c>, <c>vec3[2]</c>), or a
/// function's signatures, one a line, as Godot's call hint shows them (<c>vec4 texture( sampler2D sampler, vec2 coords )</c>).</param>
/// <param name="ReadOnly">Whether it can't be assigned (a constant, a uniform, a read-only built-in).</param>
/// <param name="IsDeclaration">Whether this is where it's declared.</param>
/// <param name="Start">Its offset in the checked file, in UTF-16 code units.</param>
/// <param name="Length">Its length.</param>
/// <param name="Declaration">Where it's declared; null for a built-in.</param>
public sealed record ShaderSymbol(string Name, ShaderSymbolKind Kind, string Detail, bool ReadOnly, bool IsDeclaration, int Start, int Length, ShaderLocation? Declaration);

/// <summary>Lines of the checked file that an <c>#if</c>, <c>#ifdef</c>, <c>#elif</c> or <c>#else</c> leaves out.</summary>
/// <param name="FromLine">The first line, from 1.</param>
/// <param name="ToLine">The last line, from 1.</param>
public sealed record ShaderInactiveRegion(int FromLine, int ToLine);

/// <summary>What <see cref="ShaderCheck.Run"/> found.</summary>
public sealed class ShaderCheckResult
{
    internal ShaderCheckResult()
    {
    }

    /// <summary>The <c>shader_type</c> (<c>spatial</c>, <c>canvas_item</c>…), or "" when there's none (an include).</summary>
    public string ShaderType { get; internal init; } = "";

    /// <summary>Whether the file is a shader include (<c>.gdshaderinc</c>), checked leniently as Godot's editor does.</summary>
    public bool IsInclude { get; internal init; }

    /// <summary>The first error, as Godot stops at it (empty when there's none).</summary>
    public IReadOnlyList<ShaderDiagnostic> Errors { get; internal init; } = [];

    /// <summary>The warnings, all of Godot's on.</summary>
    public IReadOnlyList<ShaderDiagnostic> Warnings { get; internal init; } = [];

    /// <summary>The names in the checked file the parser resolved, and the declarations, in file order.</summary>
    public IReadOnlyList<ShaderSymbol> Symbols { get; internal init; } = [];

    /// <summary>The include files read, in order.</summary>
    public IReadOnlyList<string> Includes { get; internal init; } = [];

    /// <summary>The lines the preprocessor leaves out.</summary>
    public IReadOnlyList<ShaderInactiveRegion> InactiveRegions { get; internal init; } = [];

    /// <summary>The code after the preprocessor, as Godot's shader language reads it; on a preprocessor error, the
    /// output up to it.</summary>
    public string PreprocessedCode { get; internal init; } = "";

    /// <summary>The name at an offset of the checked file (the offset just past a name counts), or null.</summary>
    public ShaderSymbol? SymbolAt(int offset)
    {
        ShaderSymbol? best = null;
        foreach (var symbol in Symbols)
        {
            if (offset >= symbol.Start && offset <= symbol.Start + symbol.Length && (best == null || symbol.Length < best.Length))
            {
                best = symbol;
            }
        }
        return best;
    }
}

/// <summary>Checks Godot shaders (<c>.gdshader</c>, <c>.gdshaderinc</c>) as Godot's shader editor does.</summary>
public static class ShaderCheck
{
    /// <summary>Preprocesses and checks a shader: its errors, warnings, names and inactive lines.</summary>
    /// <param name="text">The file's text.</param>
    /// <param name="path">The file's <c>res://</c> path: relative includes resolve against its folder, and a
    /// <c>.gdshaderinc</c> is checked as an include.</param>
    /// <param name="include">Reads include files; without it, every <c>#include</c> is a missing file.</param>
    public static ShaderCheckResult Run(string text, string path, ShaderIncludeResolver? include = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(path);

        var isInclude = IsIncludePath(path);
        var pp = new ShaderPreprocessor().PreprocessForEditor(text, path, include);
        var map = new ShaderSourceMap(text, pp);

        List<ShaderInactiveRegion> regions = [];
        foreach (var region in pp.Regions)
        {
            if (!region.Enabled && region.ToLine >= region.FromLine)
            {
                regions.Add(new ShaderInactiveRegion(region.FromLine + 1, region.ToLine + 1));
            }
        }

        if (pp.Error != GodotError.Ok)
        {
            return new ShaderCheckResult
            {
                ShaderType = isInclude ? "" : ShaderLanguage.GetShaderType(text),
                IsInclude = isInclude,
                Errors = [map.PreprocessorError(pp)],
                Includes = pp.Includes,
                InactiveRegions = regions,
                PreprocessedCode = pp.Code,
            };
        }

        var code = pp.Code;
        var shaderType = isInclude ? "" : ShaderLanguage.GetShaderType(code);
        var language = new ShaderLanguage
        {
            WarningCheckingEnabled = true,
            WarningFlags = WarningFlags(isInclude),
            RecordSymbols = true,
        };
        var error = language.Compile(code, CompileInfo(isInclude, shaderType));

        List<ShaderDiagnostic> errors = [];
        if (error != GodotError.Ok)
        {
            errors.Add(map.LanguageError(language));
        }

        List<ShaderDiagnostic> warnings = [];
        foreach (var warning in language.Warnings)
        {
            warnings.Add(map.Warning(warning));
        }

        return new ShaderCheckResult
        {
            ShaderType = shaderType,
            IsInclude = isInclude,
            Errors = errors,
            Warnings = warnings,
            Symbols = map.Symbols(language.SymbolRefs),
            Includes = pp.Includes,
            InactiveRegions = regions,
            PreprocessedCode = code,
        };
    }

    internal static bool IsIncludePath(string path) => path.EndsWith(".gdshaderinc", StringComparison.OrdinalIgnoreCase);

    /// <summary>Godot's editor turns off the warnings about unused globals in an include: the shaders that include it
    /// use them.</summary>
    internal static uint WarningFlags(bool isInclude) => isInclude
        ? ShaderWarning.AllFlags & ~(ShaderWarning.UnusedConstantFlag | ShaderWarning.UnusedFunctionFlag | ShaderWarning.UnusedStructFlag | ShaderWarning.UnusedUniformFlag | ShaderWarning.UnusedVaryingFlag)
        : ShaderWarning.AllFlags;

    /// <summary>Godot's <c>Shader::set_code</c>: the mode a shader type stands for, spatial when it's none of them.</summary>
    internal static ShaderMode ModeOf(string shaderType) => shaderType switch
    {
        "canvas_item" => ShaderMode.CanvasItem,
        "particles" => ShaderMode.Particles,
        "sky" => ShaderMode.Sky,
        "fog" => ShaderMode.Fog,
        "texture_blit" => ShaderMode.TextureBlit,
        _ => ShaderMode.Spatial,
    };

    internal static ShaderLanguage.ShaderCompileInfo CompileInfo(bool isInclude, string shaderType)
    {
        if (isInclude)
        {
            return new ShaderLanguage.ShaderCompileInfo { IsInclude = true };
        }
        var mode = ModeOf(shaderType);
        return new ShaderLanguage.ShaderCompileInfo
        {
            Functions = ShaderTypes.Singleton.GetFunctions(mode),
            RenderModes = ShaderTypes.Singleton.GetModes(mode),
            StencilModes = ShaderTypes.Singleton.GetStencilModes(mode),
            ShaderTypes = ShaderTypes.Singleton.GetTypes(),
        };
    }
}

/// <summary>What a completion item is.</summary>
public enum ShaderCompletionKind
{
    /// <summary>A variable, a uniform, a varying or a built-in.</summary>
    Variable,

    /// <summary>A struct member or a swizzle.</summary>
    MemberVariable,

    /// <summary>A constant or a preprocessor macro.</summary>
    Constant,

    /// <summary>A function.</summary>
    Function,

    /// <summary>A keyword or a type.</summary>
    Keyword,

    /// <summary>Plain text: a render mode, a hint, a shader type, a directive.</summary>
    PlainText,

    /// <summary>An include file's path.</summary>
    FilePath,
}

/// <summary>A completion item.</summary>
/// <param name="Label">What the list shows.</param>
/// <param name="Kind">What it is.</param>
/// <param name="InsertText">What's inserted (a function's name with its opening parenthesis).</param>
public sealed record ShaderCompletionItem(string Label, ShaderCompletionKind Kind, string InsertText);

/// <summary>What <see cref="ShaderCompletion.Complete"/> found.</summary>
/// <param name="Items">The items, in Godot's order.</param>
/// <param name="CallHint">Inside a call's parentheses, its signatures, one a line, the current argument between two
/// U+FFFF characters as Godot's call hint marks it; "" elsewhere.</param>
public sealed record ShaderCompletionResult(IReadOnlyList<ShaderCompletionItem> Items, string CallHint);

/// <summary>Completion in Godot shaders, as Godot's shader editor offers it.</summary>
public static class ShaderCompletion
{
    /// <summary>The completion items at an offset.</summary>
    /// <param name="text">The file's text.</param>
    /// <param name="path">The file's <c>res://</c> path (see <see cref="ShaderCheck.Run"/>).</param>
    /// <param name="offset">The caret's offset, in UTF-16 code units.</param>
    /// <param name="include">Reads include files.</param>
    /// <param name="includePaths">What to offer in an <c>#include "…"</c> path (Godot's editor lists the project's
    /// include files).</param>
    public static ShaderCompletionResult Complete(string text, string path, int offset, ShaderIncludeResolver? include = null, IReadOnlyList<string>? includePaths = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(path);
        offset = Math.Clamp(offset, 0, text.Length);

        var code = string.Concat(text.AsSpan(0, offset), [ShaderPreprocessor.Cursor], text.AsSpan(offset));
        var pp = new ShaderPreprocessor().PreprocessForEditor(code, path, include, saveRegions: false);

        List<ShaderCompletionItem> items = [];
        switch (pp.CompletionType)
        {
            case ShaderPreprocessor.CompletionType.Directive:
                foreach (var keyword in ShaderPreprocessor.GetKeywordList(true, true))
                {
                    items.Add(new ShaderCompletionItem(keyword, ShaderCompletionKind.PlainText, keyword));
                }
                break;
            case ShaderPreprocessor.CompletionType.Pragma:
                foreach (var pragma in ShaderPreprocessor.GetPragmaList())
                {
                    items.Add(new ShaderCompletionItem(pragma, ShaderCompletionKind.PlainText, pragma));
                }
                break;
            case ShaderPreprocessor.CompletionType.Condition:
                items.Add(new ShaderCompletionItem("defined", ShaderCompletionKind.PlainText, "defined"));
                break;
            case ShaderPreprocessor.CompletionType.IncludePath:
                foreach (var includePath in includePaths ?? [])
                {
                    items.Add(new ShaderCompletionItem(includePath, ShaderCompletionKind.FilePath, includePath));
                }
                break;
        }
        if (pp.CompletionShowDefines)
        {
            foreach (var define in pp.Defines)
            {
                items.Add(new ShaderCompletionItem(define, ShaderCompletionKind.Constant, define));
            }
        }
        if (items.Count > 0 || pp.CompletionType == ShaderPreprocessor.CompletionType.IncludePath)
        {
            return new ShaderCompletionResult(items, "");
        }

        var isInclude = ShaderCheck.IsIncludePath(path);
        var shaderType = isInclude ? "" : ShaderLanguage.GetShaderType(pp.Error == GodotError.Ok ? pp.Code : text);
        var language = new ShaderLanguage();
        List<ShaderLanguage.CompletionOption> options = [];
        language.Complete(pp.Code, ShaderCheck.CompileInfo(isInclude, shaderType), options, out var callHint);
        foreach (var option in options)
        {
            items.Add(new ShaderCompletionItem(option.Display, (ShaderCompletionKind)option.Kind, option.InsertText));
        }
        if (language.LastCompletionType == ShaderLanguage.CompletionType.Identifier)
        {
            foreach (var define in pp.Defines)
            {
                items.Add(new ShaderCompletionItem(define, ShaderCompletionKind.Constant, define));
            }
        }
        return new ShaderCompletionResult(items, callHint);
    }
}

/// <summary>Hover in Godot shaders.</summary>
public static class ShaderHover
{
    /// <summary>The name at an offset and what it stands for, or null.</summary>
    /// <param name="text">The file's text.</param>
    /// <param name="path">The file's <c>res://</c> path (see <see cref="ShaderCheck.Run"/>).</param>
    /// <param name="offset">The offset, in UTF-16 code units.</param>
    /// <param name="include">Reads include files.</param>
    public static ShaderSymbol? At(string text, string path, int offset, ShaderIncludeResolver? include = null) =>
        ShaderCheck.Run(text, path, include).SymbolAt(offset);

    /// <summary>A built-in function's signatures, one a line, as Godot's call hint shows them ("" when there's no
    /// such function).</summary>
    public static string BuiltinFunctionSignatures(string name)
    {
        var sb = new StringBuilder();
        ShaderLanguage.AppendBuiltinSignatures(sb, name, null);
        return sb.ToString();
    }
}

/// <summary>Maps spans of the preprocessed code back to the checked file.</summary>
internal sealed class ShaderSourceMap
{
    private readonly string _text;
    private readonly ShaderPreprocessor.Result _pp;
    private readonly List<int> _lineStarts = [0];
    private List<(int Start, int End, string File)>? _includeRanges;

    public ShaderSourceMap(string text, ShaderPreprocessor.Result pp)
    {
        _text = text;
        _pp = pp;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                _lineStarts.Add(i + 1);
            }
        }
    }

    /// <summary>The line (from 1) and column (from 1) of an offset of the checked file.</summary>
    public (int Line, int Column) LineColumn(int offset)
    {
        var index = _lineStarts.BinarySearch(offset);
        if (index < 0)
        {
            index = ~index - 1;
        }
        return (index + 1, offset - _lineStarts[index] + 1);
    }

    /// <summary>A line's text without its leading and trailing white space, as a span (from 1).</summary>
    private (int Start, int Length) LineSpan(int line)
    {
        line = Math.Clamp(line, 1, _lineStarts.Count);
        var start = _lineStarts[line - 1];
        var end = line < _lineStarts.Count ? _lineStarts[line] - 1 : _text.Length;
        while (start < end && _text[start] <= ' ')
        {
            start++;
        }
        while (end > start && _text[end - 1] <= ' ')
        {
            end--;
        }
        return (start, end - start);
    }

    /// <summary>Where a span of the preprocessed code comes from in the checked file, or null.</summary>
    private (int Start, int End)? Map(int start, int end)
    {
        var origins = _pp.OriginStart;
        if (start < 0 || origins.Length == 0)
        {
            return null;
        }
        if (start >= origins.Length)
        {
            // Past the end: the end of the file.
            return (_text.Length, _text.Length);
        }
        end = Math.Clamp(end, start + 1, origins.Length);
        var mappedStart = int.MaxValue;
        var mappedEnd = -1;
        for (var i = start; i < end; i++)
        {
            if (origins[i] >= 0)
            {
                mappedStart = Math.Min(mappedStart, origins[i]);
                mappedEnd = Math.Max(mappedEnd, _pp.OriginEnd[i]);
            }
        }
        return mappedEnd < 0 ? null : (mappedStart, Math.Min(mappedEnd, _text.Length));
    }

    /// <summary>Whether a span of the preprocessed code is the checked file's own text, character for character.</summary>
    private bool IsVerbatim(int start, int end)
    {
        var origins = _pp.OriginStart;
        if (start < 0 || end > origins.Length || end <= start || IncludeAt(start) != null)
        {
            return false;
        }
        for (var i = start; i < end; i++)
        {
            if (origins[i] < 0 || _pp.OriginEnd[i] != origins[i] + 1 || (i > start && origins[i] != origins[i - 1] + 1))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The included file a position of the preprocessed code is in, or null for the checked file.</summary>
    private string? IncludeAt(int index)
    {
        _includeRanges ??= FindIncludeRanges(_pp.Code);
        string? file = null;
        var best = int.MaxValue;
        foreach (var (start, end, path) in _includeRanges)
        {
            if (index >= start && index < end && end - start < best)
            {
                best = end - start;
                file = path;
            }
        }
        return file;
    }

    private static List<(int Start, int End, string File)> FindIncludeRanges(string code)
    {
        List<(int Start, int End, string File)> ranges = [];
        Stack<(int Start, string File)> open = new();
        var i = 0;
        while ((i = code.IndexOf("@@", i, StringComparison.Ordinal)) >= 0)
        {
            if (i + 2 >= code.Length)
            {
                break;
            }
            var kind = code[i + 2];
            var lineEnd = code.IndexOf('\n', i);
            if (lineEnd < 0)
            {
                lineEnd = code.Length;
            }
            if (kind == '>')
            {
                open.Push((lineEnd + 1, code[(i + 3)..lineEnd]));
            }
            else if (kind == '<' && open.Count > 0)
            {
                var (start, file) = open.Pop();
                ranges.Add((start, i, file));
            }
            i = lineEnd;
        }
        return ranges;
    }

    private ShaderDiagnostic Diagnostic(string message, string? code, (int Start, int End)? span, int line, string? includeFile, int includeLine)
    {
        int start;
        int length;
        if (span is { } s)
        {
            (start, length) = (s.Start, s.End - s.Start);
            line = LineColumn(start).Line;
        }
        else
        {
            (start, length) = LineSpan(line);
        }
        var (l, column) = LineColumn(start);
        return new ShaderDiagnostic(message, code, span == null ? Math.Max(line, 1) : l, column, start, length, includeFile, includeFile == null ? 0 : includeLine);
    }

    /// <summary>Godot's editor: a preprocessor error is on its line, or in an include on the <c>#include</c> line.</summary>
    public ShaderDiagnostic PreprocessorError(ShaderPreprocessor.Result pp)
    {
        var positions = pp.ErrorPositions;
        var line = positions.Count > 0 ? positions[0].Line : 1;
        if (positions.Count > 1)
        {
            return Diagnostic(pp.ErrorText, null, null, line, positions[^1].File, positions[^1].Line);
        }
        return Diagnostic(pp.ErrorText, null, null, line, null, 0);
    }

    /// <summary>Godot's editor: a language error is at its token, or in an include on the <c>#include</c> line.</summary>
    public ShaderDiagnostic LanguageError(ShaderLanguage language)
    {
        var positions = language.IncludePositions;
        var span = Map(language.ErrorStart, language.ErrorEnd);
        if (positions.Count > 1)
        {
            return Diagnostic(language.ErrorText, null, span, positions[0].Line, positions[^1].File, positions[^1].Line);
        }
        return Diagnostic(language.ErrorText, null, span, language.ErrorLine, null, 0);
    }

    public ShaderDiagnostic Warning(ShaderWarning warning)
    {
        var message = warning.GetMessage();
        var name = warning.GetName();
        if (warning.Start < 0)
        {
            return Diagnostic(message, name, null, Math.Max(warning.GetLine(), 1), null, 0);
        }
        var include = IncludeAt(warning.Start);
        var span = Map(warning.Start, warning.End);
        return Diagnostic(message, name, span, warning.GetLine(), include, warning.GetLine());
    }

    public List<ShaderSymbol> Symbols(IReadOnlyList<ShaderLanguage.SymbolRef> refs)
    {
        List<ShaderSymbol> symbols = [];
        HashSet<(int, int)> seen = [];
        foreach (var r in refs)
        {
            if (!IsVerbatim(r.Start, r.End))
            {
                continue;
            }
            var start = _pp.OriginStart[r.Start];
            var length = r.End - r.Start;
            if (!seen.Add((start, length)))
            {
                continue;
            }
            symbols.Add(new ShaderSymbol(r.Name, r.Kind, r.Detail, r.ReadOnly, r.IsDeclaration, start, length, Declaration(r)));
        }
        symbols.Sort((a, b) => a.Start.CompareTo(b.Start));
        return symbols;
    }

    private ShaderLocation? Declaration(ShaderLanguage.SymbolRef r)
    {
        if (r.DeclStart < 0)
        {
            return null;
        }
        var include = IncludeAt(r.DeclStart);
        if (include != null)
        {
            return new ShaderLocation(include, r.DeclLine, 0, -1, r.DeclEnd - r.DeclStart);
        }
        if (Map(r.DeclStart, r.DeclEnd) is not { } span)
        {
            return null;
        }
        var (line, column) = LineColumn(span.Start);
        return new ShaderLocation(null, line, column, span.Start, span.End - span.Start);
    }
}
