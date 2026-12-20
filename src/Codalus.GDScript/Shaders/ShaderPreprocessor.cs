// Ported from Godot Engine's servers/rendering/shader_preprocessor.h and shader_preprocessor.cpp, tag 4.8-stable.
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// The shader preprocessor: comment removal, #define (with arguments and ##), #undef, #if/#ifdef/#ifndef/#elif/
// #else/#endif, #include, #pragma disable_preprocessor, #error, inactive regions and completion. Its output is
// Godot's, character for character.
//
// What the port adds: every output character records the span of the main file it comes from (a macro's expansion
// the span of its use, an included file's code the span of its #include line), so errors the shader language finds
// in the output can be shown in the main file. Godot's ResourceLoader is a ShaderIncludeResolver callback: it answers
// a res:// path with the file's code, or null when there's no such file; a path that isn't a .gdshaderinc is
// Godot's "Shader include resource type is wrong." Godot's OS::get_current_rendering_method() is RenderingMethod
// ("forward_plus", Godot's editor default). Godot hashes include code to find cycles (hash64); the port compares the
// code itself. Godot's IncludeCompletionFunction (the editor lists the project's include files) is left to the
// caller: the completion type says a path is being completed. On an error, the result keeps the output up to it
// (Godot's has none), so completion still works above the error. Nothing else is left out.

using System.Runtime.InteropServices;
using System.Text;

namespace Codalus.GDScript.Shaders;

/// <summary>Godot's <c>ShaderPreprocessor</c>.</summary>
internal sealed class ShaderPreprocessor
{
    internal const char Cursor = '\uFFFF';

    internal enum CompletionType
    {
        None,
        Directive,
        PragmaDirective,
        Pragma,
        Condition,
        IncludePath,
    }

    internal struct FilePosition
    {
        public string File;
        public int Line;
    }

    internal sealed class Region
    {
        public string File = "";
        public int FromLine = -1;
        public int ToLine = -1;
        public bool Enabled;
        public Region? Parent;
    }

    private readonly struct Token(char text, int line, int index)
    {
        public readonly char Text = text;
        public readonly int Line = line;

        // The port's addition: where the character is in the comment-stripped code.
        public readonly int Index = index;
    }

    // The real preprocessor that understands basic shader and preprocessor language syntax.
    private sealed class Tokenizer(string code)
    {
        public readonly string Code = code;
        public int Line;
        public int Index;
        // Godot's String::size() counts the terminating null, which the tokenizer reads as a character.
        public readonly int Size = code.Length + 1;
        public readonly List<Token> Generated = [];

        public char At(int index) => index >= 0 && index < Code.Length ? Code[index] : '\0';

        private void AddGenerated(Token t) => Generated.Add(t);

        private char Next()
        {
            if (Index < Size)
            {
                return At(Index++);
            }
            return '\0';
        }

        public char Peek()
        {
            if (Index < Size)
            {
                return At(Index);
            }
            return '\0';
        }

        public int ConsumeLineContinuations()
        {
            var skips = 0;

            for (; Index < Size; Index++)
            {
                var c = At(Index);
                if (c != '\\')
                {
                    break;
                }
                if (Index + 1 < Size && At(Index + 1) == '\n')
                {
                    AddGenerated(new Token('\n', Line, Index + 1));
                    Line++;
                    skips++;
                    Index++;
                }
                else
                {
                    break;
                }
            }
            return skips;
        }

        public void Backtrack(char what)
        {
            while (Index >= 0)
            {
                var c = At(Index);
                if (c == what)
                {
                    break;
                }
                Index--;
            }
        }

        public List<Token> Advance(char what)
        {
            List<Token> tokens = [];

            while (Index < Size)
            {
                var c = At(Index);
                if (c == '\\' && ConsumeLineContinuations() > 0)
                {
                    continue;
                }
                Index++;
                if (c == '\n')
                {
                    AddGenerated(new Token('\n', Line, Index - 1));
                    Line++;
                }

                tokens.Add(new Token(c, Line, Index - 1));

                if (c == what || c == '\0')
                {
                    return tokens;
                }
            }
            return [];
        }

        public void SkipWhitespace()
        {
            while (IsCharSpace(Peek()))
            {
                Next();
            }
        }

        public bool ConsumeEmptyLine()
        {
            // Read until newline and return true if the content was all whitespace/empty.
            return GodotString.StripEdges(TokensToString(Advance('\n'))).Length == 0;
        }

        public string GetIdentifier(out bool isCursor, bool started = false)
        {
            isCursor = false;

            var text = new StringBuilder();

            while (true)
            {
                var c = Peek();
                if (c == '\\' && ConsumeLineContinuations() > 0)
                {
                    continue;
                }

                if (IsCharEnd(c) || c == '(' || c == ')' || c == ',' || c == ';')
                {
                    break;
                }

                if (CharUtils.IsWhitespace(c) && started)
                {
                    break;
                }
                if (!CharUtils.IsWhitespace(c))
                {
                    started = true;
                }

                var n = Next();
                if (n == Cursor)
                {
                    isCursor = true;
                }
                else
                {
                    if (started)
                    {
                        text.Append(n);
                    }
                }
            }

            var id = text.ToString();
            if (!IsValidAsciiIdentifier(id))
            {
                return "";
            }

            return id;
        }

        public string GetIdentifier() => GetIdentifier(out _);

        public string PeekIdentifier()
        {
            var original = Index;
            var originalLine = Line;
            var id = GetIdentifier();
            Index = original;
            Line = originalLine;
            return id;
        }

        public Token GetToken()
        {
            while (Index < Size)
            {
                var c = At(Index++);
                var t = new Token(c, Line, Index - 1);

                switch (c)
                {
                    case ' ':
                    case '\t':
                        SkipWhitespace();
                        return new Token(' ', Line, t.Index);
                    case '\n':
                        Line++;
                        return t;
                    default:
                        return t;
                }
            }
            return new Token('\0', Line, -1);
        }
    }

    private sealed class CommentRemover(string code)
    {
        private readonly StringBuilder _stripped = new(code.Length);

        // The port's addition: where each stripped character is in the code.
        private readonly List<int> _map = new(code.Length);
        private readonly string _code = code;
        private int _index;
        private int _line;
        private int _commentLineOpen;
        private int _commentsOpen;
        private int _stringsOpen;

        public List<int> Map => _map;

        public string GetError()
        {
            if (_commentsOpen != 0)
            {
                return "Block comment mismatch";
            }
            return "";
        }

        public int GetErrorLine()
        {
            if (_commentsOpen != 0)
            {
                return _commentLineOpen;
            }
            return -1;
        }

        private char Peek()
        {
            if (_index < _code.Length)
            {
                return _code[_index];
            }
            return '\0';
        }

        private void Push(char c, int index)
        {
            _stripped.Append(c);
            _map.Add(index);
        }

        private bool Advance(char what)
        {
            while (_index < _code.Length)
            {
                var c = _code[_index++];

                if (c == '\n')
                {
                    _line++;
                    Push('\n', _index - 1);
                }

                if (c == what)
                {
                    return true;
                }
            }
            return false;
        }

        public string Strip()
        {
            _stripped.Clear();
            _map.Clear();
            _index = 0;
            _line = 0;
            _commentLineOpen = 0;
            _commentsOpen = 0;
            _stringsOpen = 0;

            while (_index < _code.Length)
            {
                var c = _code[_index++];

                if (c == Cursor)
                {
                    // Cursor. Maintain.
                    Push(c, _index - 1);
                }
                else if (c == '"')
                {
                    if (_stringsOpen <= 0)
                    {
                        _stringsOpen++;
                    }
                    else
                    {
                        _stringsOpen--;
                    }
                    Push(c, _index - 1);
                }
                else if (c == '/' && _stringsOpen == 0)
                {
                    var p = Peek();
                    if (p == '/')
                    {
                        // Single line comment.
                        Advance('\n');
                    }
                    else if (p == '*')
                    {
                        // Start of a block comment.
                        _index++;
                        _commentLineOpen = _line;
                        _commentsOpen++;
                        while (Advance('*'))
                        {
                            if (Peek() == '/')
                            {
                                // End of a block comment.
                                _commentsOpen--;
                                _index++;
                                break;
                            }
                        }
                    }
                    else
                    {
                        Push(c, _index - 1);
                    }
                }
                else if (c == '*' && _stringsOpen == 0)
                {
                    if (Peek() == '/')
                    {
                        // Unmatched end of a block comment.
                        _commentLineOpen = _line;
                        _commentsOpen--;
                    }
                    else
                    {
                        Push(c, _index - 1);
                    }
                }
                else if (c == '\n')
                {
                    _line++;
                    Push(c, _index - 1);
                }
                else
                {
                    Push(c, _index - 1);
                }
            }
            return _stripped.ToString();
        }
    }

    private sealed class Define
    {
        public List<string> Arguments = [];
        public string Body = "";
        public bool IsBuiltin;
    }

    private sealed class Branch(bool condition, Branch? parent)
    {
        public readonly List<bool> Conditions = [condition];
        public readonly Branch? Parent = parent;
        public bool ElseDefined;
    }

    private sealed class State
    {
        internal readonly SortedDictionary<string, Define> Defines = new(StringComparer.Ordinal);
        internal readonly List<Branch> Branches = [];
        internal Branch? CurrentBranch;
        public int ConditionDepth;
        public readonly HashSet<string> Includes = new(StringComparer.Ordinal);
        public readonly List<string> CyclicIncludeCodes = []; // Holds the code of includes.
        public int IncludeDepth;
        public string CurrentFilename = "";
        public string CurrentShaderType = "";
        public string Error = "";
        public readonly List<FilePosition> IncludePositions = [];
        public bool SaveRegions;
        public readonly Dictionary<string, List<Region>> Regions = new(StringComparer.Ordinal);
        public Region? PreviousRegion;
        public bool Disabled;
        public CompletionType CompletionType = CompletionType.None;
        public readonly List<string> ShaderIncludes = [];
        public bool CompletionShowDefines;

        public ShaderIncludeResolver? Resolver;
    }

    /// <summary>What <see cref="PreprocessForEditor"/> found.</summary>
    internal sealed class Result
    {
        /// <summary>The preprocessed code; on an error, the output so far.</summary>
        public string Code = "";

        /// <summary>For each character of <see cref="Code"/>, the span of the main file it comes from.</summary>
        public int[] OriginStart = [];

        public int[] OriginEnd = [];

        public GodotError Error;
        public string ErrorText = "";
        public List<FilePosition> ErrorPositions = [];
        public List<Region> Regions = [];
        public CompletionType CompletionType;
        public bool CompletionShowDefines;

        /// <summary>The macros defined at the end, built-in ones included, in Godot's order.</summary>
        public List<string> Defines = [];

        /// <summary>The include files read, in order.</summary>
        public List<string> Includes = [];
    }

    private readonly List<char> _output = [];
    private readonly List<int> _outStart = [];
    private readonly List<int> _outEnd = [];
    private List<int> _map = [];
    private readonly (int Start, int End)? _originOverride;
    private int _directiveStart;
    private State _state = null!;

    /// <summary>Godot's <c>OS::get_current_rendering_method()</c>, for CURRENT_RENDERER.</summary>
    public string RenderingMethod { get; set; } = "forward_plus";

    public ShaderPreprocessor()
    {
    }

    private ShaderPreprocessor((int Start, int End) originOverride)
    {
        _originOverride = originOverride;
    }

    private static bool IsCharWord(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';

    private static bool IsCharSpace(char c) => c is ' ' or '\t';

    private static bool IsCharEnd(char c) => c is '\n' or '\0';

    private static bool IsValidAsciiIdentifier(string s)
    {
        if (s.Length == 0 || CharUtils.IsDigit(s[0]))
        {
            return false;
        }
        foreach (var c in s)
        {
            if (!IsCharWord(c))
            {
                return false;
            }
        }
        return true;
    }

    private static string TokensToString(List<Token> tokens)
    {
        var result = new StringBuilder(tokens.Count);
        foreach (var token in tokens)
        {
            result.Append(token.Text);
        }
        return result.ToString();
    }

    private (int Start, int End) Origin(int strippedIndex)
    {
        if (_originOverride is { } span)
        {
            return span;
        }
        if (strippedIndex < 0 || _map.Count == 0)
        {
            return (-1, -1);
        }
        var original = _map[Math.Min(strippedIndex, _map.Count - 1)];
        return (original, original + 1);
    }

    private void Push(Token t)
    {
        _output.Add(t.Text);
        var (start, end) = Origin(t.Index);
        _outStart.Add(start);
        _outEnd.Add(end);
    }

    private void FlushGenerated(Tokenizer tokenizer)
    {
        foreach (var t in tokenizer.Generated)
        {
            Push(t);
        }
        tokenizer.Generated.Clear();
    }

    private void SetExpectedError(string what, int line) => SetError(ShaderLanguage.Vformat("Expected a '%s'.", what), line);

    private void SetUnexpectedTokenError(string what, int line) => SetError(ShaderLanguage.Vformat("Unexpected token: '%s'.", what), line);

    private void ProcessDirective(Tokenizer tokenizer)
    {
        var directive = tokenizer.GetIdentifier(out var isCursor, true);
        if (isCursor)
        {
            _state.CompletionType = CompletionType.Directive;
        }

        switch (directive)
        {
            case "if":
                ProcessIf(tokenizer);
                break;
            case "ifdef":
                ProcessIfdef(tokenizer);
                break;
            case "ifndef":
                ProcessIfndef(tokenizer);
                break;
            case "elif":
                ProcessElif(tokenizer);
                break;
            case "else":
                ProcessElse(tokenizer);
                break;
            case "endif":
                ProcessEndif(tokenizer);
                break;
            case "error":
                ProcessError(tokenizer);
                break;
            case "define":
                ProcessDefine(tokenizer);
                break;
            case "undef":
                ProcessUndef(tokenizer);
                break;
            case "include":
                ProcessInclude(tokenizer);
                break;
            case "pragma":
                ProcessPragma(tokenizer);
                break;
            default:
                SetError("Unknown directive.", tokenizer.Line);
                break;
        }
    }

    private void ProcessDefine(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        var label = tokenizer.GetIdentifier();
        if (label.Length == 0)
        {
            SetError("Invalid macro name.", line);
            return;
        }

        if (_state.Defines.ContainsKey(label))
        {
            SetError("Macro redefinition.", line);
            return;
        }

        List<string> args = [];
        if (tokenizer.Peek() == '(')
        {
            // Macro has arguments.
            tokenizer.GetToken();

            while (true)
            {
                var name = tokenizer.GetIdentifier();
                if (name.Length == 0)
                {
                    SetError("Invalid argument name.", line);
                    return;
                }
                args.Add(name);

                tokenizer.SkipWhitespace();
                var next = tokenizer.GetToken().Text;
                if (next == ')')
                {
                    break;
                }
                else if (next != ',')
                {
                    SetError("Expected a comma in the macro argument list.", line);
                    return;
                }
            }
        }

        var body = GodotString.StripEdges(TokensToString(tokenizer.Advance('\n')));
        if (body.StartsWith("##", StringComparison.Ordinal))
        {
            SetError("'##' must not appear at beginning of macro expansion.", line);
            return;
        }
        if (body.EndsWith("##", StringComparison.Ordinal))
        {
            SetError("'##' must not appear at end of macro expansion.", line);
            return;
        }

        _state.Defines[label] = new Define { Arguments = args, Body = body };
    }

    private bool EvaluateCondition(string body, int line, out bool success)
    {
        success = false;
        var error = ExpandCondition(body, line, out body);
        if (error != GodotError.Ok)
        {
            return false;
        }

        error = ExpandMacros(body, line, out body);
        if (error != GodotError.Ok)
        {
            return false;
        }

        var expression = new ShaderExpression();
        error = expression.Parse(body);
        if (error != GodotError.Ok)
        {
            SetError(expression.ErrorText, line);
            return false;
        }

        var v = expression.Execute();
        if (v.Kind == ShaderExpression.ValueKind.Nil)
        {
            SetError("Condition evaluation error.", line);
            return false;
        }

        success = v.Booleanize();
        return true;
    }

    private void ProcessElif(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        if (_state.CurrentBranch == null || _state.CurrentBranch.ElseDefined)
        {
            SetError(ShaderLanguage.Vformat("Unmatched '%s' directive.", "elif"), line);
            return;
        }
        if (_state.PreviousRegion != null)
        {
            _state.PreviousRegion.ToLine = line - 1;
        }

        var body = GodotString.StripEdges(TokensToString(tokenizer.Advance('\n')));
        if (body.Length == 0)
        {
            SetError("Missing condition.", line);
            return;
        }

        if (!EvaluateCondition(body, line, out var value))
        {
            return;
        }

        var skip = false;
        foreach (var condition in _state.CurrentBranch.Conditions)
        {
            if (condition)
            {
                skip = true;
                break;
            }
        }

        var success = !skip && value;
        StartBranchCondition(tokenizer, success, true);

        if (_state.SaveRegions)
        {
            AddRegion(line + 1, success, _state.PreviousRegion?.Parent);
        }
    }

    private void ProcessElse(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        if (_state.CurrentBranch == null || _state.CurrentBranch.ElseDefined)
        {
            SetError(ShaderLanguage.Vformat("Unmatched '%s' directive.", "else"), line);
            return;
        }
        if (_state.PreviousRegion != null)
        {
            _state.PreviousRegion.ToLine = line - 1;
        }

        if (!tokenizer.ConsumeEmptyLine())
        {
            SetError(ShaderLanguage.Vformat("Invalid '%s' directive.", "else"), line);
        }

        var skip = false;
        foreach (var condition in _state.CurrentBranch.Conditions)
        {
            if (condition)
            {
                skip = true;
                break;
            }
        }
        _state.CurrentBranch.ElseDefined = true;

        if (_state.SaveRegions)
        {
            AddRegion(line + 1, !skip, _state.PreviousRegion?.Parent);
        }

        if (skip)
        {
            NextDirective(tokenizer, ["endif"]);
        }
    }

    private void ProcessEndif(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        _state.ConditionDepth--;
        if (_state.ConditionDepth < 0)
        {
            SetError(ShaderLanguage.Vformat("Unmatched '%s' directive.", "endif"), line);
            return;
        }
        if (_state.PreviousRegion != null)
        {
            _state.PreviousRegion.ToLine = line - 1;
            _state.PreviousRegion = _state.PreviousRegion.Parent;
        }

        if (!tokenizer.ConsumeEmptyLine())
        {
            SetError(ShaderLanguage.Vformat("Invalid '%s' directive.", "endif"), line);
        }

        _state.CurrentBranch = _state.CurrentBranch?.Parent;
        if (_state.Branches.Count > 0)
        {
            _state.Branches.RemoveAt(_state.Branches.Count - 1);
        }
    }

    private void ProcessError(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        var body = GodotString.StripEdges(TokensToString(tokenizer.Advance('\n')));
        if (body.Length == 0)
        {
            SetError(" ", line);
        }
        else
        {
            SetError(body, line);
        }

        if (!tokenizer.ConsumeEmptyLine())
        {
            SetError(ShaderLanguage.Vformat("Invalid '%s' directive.", "error"), line);
        }
    }

    private void ProcessIf(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        var body = GodotString.StripEdges(TokensToString(tokenizer.Advance('\n')));
        if (body.Length == 0)
        {
            SetError("Missing condition.", line);
            return;
        }

        if (!EvaluateCondition(body, line, out var success))
        {
            return;
        }

        StartBranchCondition(tokenizer, success);

        if (_state.SaveRegions)
        {
            AddRegion(line + 1, success, _state.PreviousRegion);
        }
    }

    private void ProcessIfdef(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        var label = tokenizer.GetIdentifier(out var isCursor);
        if (label.Length == 0)
        {
            SetError("Invalid macro name.", line);
            return;
        }

        if (isCursor)
        {
            _state.CompletionShowDefines = true;
        }

        if (!tokenizer.ConsumeEmptyLine())
        {
            SetError(ShaderLanguage.Vformat("Invalid '%s' directive.", "ifdef"), line);
            return;
        }

        var success = _state.Defines.ContainsKey(label);
        StartBranchCondition(tokenizer, success);

        if (_state.SaveRegions)
        {
            AddRegion(line + 1, success, _state.PreviousRegion);
        }
    }

    private void ProcessIfndef(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        var label = tokenizer.GetIdentifier();
        if (label.Length == 0)
        {
            SetError("Invalid macro name.", line);
            return;
        }

        if (!tokenizer.ConsumeEmptyLine())
        {
            SetError(ShaderLanguage.Vformat("Invalid '%s' directive.", "ifndef"), line);
            return;
        }

        var success = !_state.Defines.ContainsKey(label);
        StartBranchCondition(tokenizer, success);

        if (_state.SaveRegions)
        {
            AddRegion(line + 1, success, _state.PreviousRegion);
        }
    }

    private (int Start, int End) DirectiveSpan(Tokenizer tokenizer)
    {
        if (_originOverride is { } span)
        {
            return span;
        }
        var last = Math.Min(tokenizer.Index, tokenizer.Code.Length) - 1;
        while (last > _directiveStart && (tokenizer.Code[last] == '\n' || tokenizer.Code[last] == '\r'))
        {
            last--;
        }
        var (start, _) = Origin(_directiveStart);
        var (_, end) = Origin(Math.Max(last, _directiveStart));
        return (start, end);
    }

    private void ProcessInclude(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        tokenizer.Advance('"');
        var path = TokensToString(tokenizer.Advance('"'));
        foreach (var c in path)
        {
            if (c == '\n')
            {
                break; // Stop parsing.
            }
            if (c == Cursor)
            {
                _state.CompletionType = CompletionType.IncludePath;
                break;
            }
        }
        path = path.Length > 0 ? path[..^1] : path;

        if (path.Length == 0 || !tokenizer.ConsumeEmptyLine())
        {
            SetError("Invalid path.", line);
            return;
        }

        path = GodotString.SimplifyPath(path);
        if (GodotString.IsRelativePath(path))
        {
            path = GodotString.PathJoin(GodotString.GetBaseDir(_state.CurrentFilename), path);
        }

        var included = _state.Resolver?.Invoke(path);
        if (included == null)
        {
            SetError("Shader include file does not exist:" + " " + path, line);
            return;
        }

        if (!path.EndsWith(".gdshaderinc", StringComparison.OrdinalIgnoreCase))
        {
            SetError("Shader include resource type is wrong.", line);
            return;
        }

        if (included.Length > 0)
        {
            if (_state.CyclicIncludeCodes.Contains(included))
            {
                SetError("Cyclic include found" + ": " + path, line);
                return;
            }
        }

        if (!_state.ShaderIncludes.Contains(path))
        {
            _state.ShaderIncludes.Add(path);
        }

        var realPath = path;
        if (!_state.Includes.Add(realPath))
        {
            // Already included, skip.
            // This is a valid check because 2 separate include paths could use some
            // of the same shared functions from a common shader include.
            return;
        }

        _state.IncludeDepth++;
        if (_state.IncludeDepth > 25)
        {
            SetError("Shader max include depth exceeded.", line);
            return;
        }

        var span = DirectiveSpan(tokenizer);

        var oldFilename = _state.CurrentFilename;
        _state.CurrentFilename = realPath;
        var processor = new ShaderPreprocessor(span) { RenderingMethod = RenderingMethod };

        var prevConditionDepth = _state.ConditionDepth;
        _state.ConditionDepth = 0;

        _state.IncludePositions.Add(new FilePosition { File = _state.CurrentFilename, Line = line + 1 });

        processor.Preprocess(_state, included, out var result);
        AddToOutput("@@>" + realPath + "\n", span); // Add token for enter include path.
        AddToOutput(result, span);
        AddToOutput("\n@@<" + realPath + "\n", span); // Add token for exit include path.

        // Reset to last include if there are no errors. We want to use this as context.
        if (_state.Error.Length == 0)
        {
            _state.CurrentFilename = oldFilename;
            _state.IncludePositions.RemoveAt(_state.IncludePositions.Count - 1);
        }
        else
        {
            return;
        }

        _state.IncludeDepth--;
        _state.ConditionDepth = prevConditionDepth;
    }

    private void ProcessPragma(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;

        var label = tokenizer.GetIdentifier(out var isCursor);
        if (isCursor)
        {
            _state.CompletionType = CompletionType.Pragma;
        }

        if (label.Length == 0)
        {
            SetError(ShaderLanguage.Vformat("Invalid '%s' directive.", "pragma"), line);
            return;
        }

        // Explicitly handle pragma values here.
        // If more pragma options are created, then refactor into a more defined structure.
        if (label == "disable_preprocessor")
        {
            _state.Disabled = true;
        }
        else
        {
            SetError(ShaderLanguage.Vformat("Invalid '%s' directive.", "pragma"), line);
            return;
        }

        if (!tokenizer.ConsumeEmptyLine())
        {
            SetError(ShaderLanguage.Vformat("Invalid '%s' directive.", "pragma"), line);
        }
    }

    private void ProcessUndef(Tokenizer tokenizer)
    {
        var line = tokenizer.Line;
        var label = tokenizer.GetIdentifier();
        if (label.Length == 0 || !tokenizer.ConsumeEmptyLine())
        {
            SetError(ShaderLanguage.Vformat("Invalid '%s' directive.", "undef"), line);
            return;
        }

        if (_state.Defines.TryGetValue(label, out var define))
        {
            if (define.IsBuiltin)
            {
                SetError(ShaderLanguage.Vformat("Cannot use '%s' on built-in define.", "undef"), line);
                return;
            }

            _state.Defines.Remove(label);
        }
    }

    private void AddRegion(int line, bool enabled, Region? parentRegion)
    {
        var region = new Region
        {
            File = _state.CurrentFilename,
            Enabled = enabled,
            FromLine = line,
            Parent = parentRegion,
        };
        if (!_state.Regions.TryGetValue(region.File, out var regions))
        {
            regions = [];
            _state.Regions[region.File] = regions;
        }
        regions.Add(region);
        _state.PreviousRegion = region;
    }

    private void StartBranchCondition(Tokenizer tokenizer, bool success, bool @continue = false)
    {
        if (!@continue)
        {
            _state.ConditionDepth++;
            var branch = new Branch(success, _state.CurrentBranch);
            _state.Branches.Add(branch);
            _state.CurrentBranch = branch;
        }
        else
        {
            _state.CurrentBranch!.Conditions.Add(success);
        }
        if (!success)
        {
            NextDirective(tokenizer, ["elif", "else", "endif"]);
        }
    }

    private void ExpandOutputMacros(int start, int lineNumber)
    {
        var count = _output.Count - start;
        var line = new string(CollectionsMarshal.AsSpan(_output).Slice(start, count));
        var starts = _outStart.GetRange(start, count);
        var ends = _outEnd.GetRange(start, count);

        var error = ExpandMacros(line, lineNumber - 1, out line, starts, ends); // We are already on next line, so -1.
        if (error != GodotError.Ok)
        {
            return;
        }

        _output.RemoveRange(start, count);
        _outStart.RemoveRange(start, count);
        _outEnd.RemoveRange(start, count);

        _output.AddRange(line);
        _outStart.AddRange(starts);
        _outEnd.AddRange(ends);
    }

    private GodotError ExpandCondition(string text, int line, out string expanded)
    {
        expanded = text;

        // Checks bracket count to be even + check the cursor position.
        {
            var bracketStartCount = 0;
            var bracketEndCount = 0;

            foreach (var c in text)
            {
                switch (c)
                {
                    case Cursor:
                        _state.CompletionType = CompletionType.Condition;
                        _state.CompletionShowDefines = true;
                        break;
                    case '(':
                        bracketStartCount++;
                        break;
                    case ')':
                        bracketEndCount++;
                        break;
                }
            }
            if (bracketStartCount > bracketEndCount)
            {
                SetExpectedError(")", line);
                return GodotError.Failed;
            }
            if (bracketEndCount > bracketStartCount)
            {
                SetExpectedError("(", line);
                return GodotError.Failed;
            }
        }

        var result = text;

        var index = 0;
        var indexStart = 0;
        var indexEnd = 0;

        while (FindMatch(result, "defined", ref index, ref indexStart))
        {
            var openBracket = false;
            var foundWord = false;
            var wordCompleted = false;

            var word = new StringBuilder();
            var postBracketIndex = -1;
            // Godot walks the string's buffer, terminator included.
            var size = result.Length + 1;

            for (var i = indexStart - 1; i < size; i++)
            {
                var c = i < result.Length ? result[i] : '\0';
                if (c == '\0')
                {
                    if (foundWord)
                    {
                        wordCompleted = true;
                    }
                    break;
                }
                var s = c.ToString();
                var isSpace = IsCharSpace(c);

                if (wordCompleted)
                {
                    if (c == ')')
                    {
                        continue;
                    }
                    if (c is '|' or '&')
                    {
                        if (openBracket)
                        {
                            SetUnexpectedTokenError(s, line);
                            return GodotError.Failed;
                        }
                        break;
                    }
                    else if (!isSpace)
                    {
                        SetUnexpectedTokenError(s, line);
                        return GodotError.Failed;
                    }
                }
                else if (isSpace)
                {
                    if (foundWord && !openBracket)
                    {
                        indexEnd = i;
                        wordCompleted = true;
                    }
                }
                else if (c == '(')
                {
                    if (openBracket)
                    {
                        SetUnexpectedTokenError(s, line);
                        return GodotError.Failed;
                    }
                    openBracket = true;
                }
                else if (c == ')')
                {
                    if (openBracket)
                    {
                        if (!foundWord)
                        {
                            SetUnexpectedTokenError(s, line);
                            return GodotError.Failed;
                        }
                        openBracket = false;
                        postBracketIndex = i + 1;
                    }
                    else
                    {
                        indexEnd = i;
                    }
                    wordCompleted = true;
                }
                else if (IsCharWord(c))
                {
                    word.Append(c);
                    foundWord = true;
                }
                else
                {
                    SetUnexpectedTokenError(s, line);
                    return GodotError.Failed;
                }
            }

            if (wordCompleted)
            {
                if (openBracket)
                {
                    SetExpectedError(")", line);
                    return GodotError.Failed;
                }
                if (postBracketIndex != -1)
                {
                    indexEnd = postBracketIndex;
                }

                var body = _state.Defines.ContainsKey(word.ToString()) ? "true" : "false";
                var temp = result;

                result = result[..index] + body;
                indexStart = result.Length;
                if (indexEnd > 0)
                {
                    result += indexEnd < temp.Length ? temp[indexEnd..] : "";
                }
            }
            else
            {
                SetError("Invalid macro name.", line);
                return GodotError.Failed;
            }
        }
        expanded = result;
        return GodotError.Ok;
    }

    private GodotError ExpandMacros(string text, int line, out string expanded, List<int>? starts = null, List<int>? ends = null)
    {
        var iterative = text;
        var passCount = 0;
        var didExpand = true;

        while (didExpand)
        {
            didExpand = false;

            // As long as we find something to expand, keep going.
            foreach (var define in _state.Defines)
            {
                if (ExpandMacrosOnce(iterative, line, define.Key, define.Value, out iterative, starts, ends))
                {
                    didExpand = true;
                }
            }

            passCount++;
            if (passCount > 50)
            {
                SetError("Macro expansion limit exceeded.", line);
                break;
            }
        }

        expanded = iterative;

        if (_state.Error.Length != 0)
        {
            return GodotError.Failed;
        }
        return GodotError.Ok;
    }

    private bool ExpandMacrosOnce(string line, int lineNumber, string key, Define define, out string expanded, List<int>? starts, List<int>? ends)
    {
        expanded = line;
        var result = line;

        var indexStart = 0;
        var index = 0;
        if (FindMatch(result, key, ref index, ref indexStart))
        {
            var body = define.Body;
            int replacedEnd;
            if (define.Arguments.Count > 0)
            {
                // Complex macro with arguments.

                var argsStart = -1;
                var argsEnd = -1;
                var bracketsOpen = 0;
                List<string> args = [];
                for (var i = indexStart - 1; i < line.Length; i++)
                {
                    var addArgument = false;
                    var reachedEnd = false;
                    var c = line[i];

                    if (c == '(')
                    {
                        bracketsOpen++;
                        if (bracketsOpen == 1)
                        {
                            argsStart = i + 1;
                            argsEnd = -1;
                        }
                    }
                    else if (c == ')')
                    {
                        bracketsOpen--;
                        if (bracketsOpen == 0)
                        {
                            argsEnd = i;
                            addArgument = true;
                            reachedEnd = true;
                        }
                    }
                    else if (c == ',')
                    {
                        if (bracketsOpen == 1)
                        {
                            argsEnd = i;
                            addArgument = true;
                        }
                    }

                    if (addArgument)
                    {
                        if (argsStart == -1 || argsEnd == -1)
                        {
                            SetError("Invalid macro argument list.", lineNumber);
                            return false;
                        }

                        var arg = GodotString.StripEdges(line[argsStart..argsEnd]);
                        if (arg.Length == 0)
                        {
                            SetError("Invalid macro argument.", lineNumber);
                            return false;
                        }
                        args.Add(arg);

                        argsStart = argsEnd + 1;
                    }

                    if (reachedEnd)
                    {
                        break;
                    }
                }

                if (args.Count != define.Arguments.Count)
                {
                    SetError("Invalid macro argument count.", lineNumber);
                    return false;
                }

                // Insert macro arguments into the body.
                for (var i = 0; i < args.Count; i++)
                {
                    var argName = define.Arguments[i];
                    var argIndexStart = 0;
                    var argIndex = 0;
                    while (FindMatch(body, argName, ref argIndex, ref argIndexStart))
                    {
                        body = body[..argIndex] + args[i] + body[(argIndex + argName.Length)..];
                        // Manually reset arg_index_start to where the arg value of the define finishes.
                        // This ensures we don't skip the other args of this macro in the string.
                        argIndexStart = argIndex + args[i].Length + 1;
                    }
                }

                body = ConcatenateMacroBody(body);

                replacedEnd = argsEnd + 1;
            }
            else
            {
                body = ConcatenateMacroBody(body);

                replacedEnd = index + key.Length;
            }

            var inserted = " " + body + " ";
            result = result[..index] + inserted + (replacedEnd < result.Length ? result[replacedEnd..] : "");

            if (starts != null && ends != null)
            {
                // The port's addition: the expansion comes from the span of the macro's use.
                var spanStart = int.MaxValue;
                var spanEnd = -1;
                for (var i = index; i < replacedEnd && i < starts.Count; i++)
                {
                    if (starts[i] >= 0)
                    {
                        spanStart = Math.Min(spanStart, starts[i]);
                        spanEnd = Math.Max(spanEnd, ends[i]);
                    }
                }
                if (spanEnd < 0)
                {
                    spanStart = -1;
                }
                var removeCount = Math.Min(replacedEnd, starts.Count) - index;
                starts.RemoveRange(index, removeCount);
                ends.RemoveRange(index, removeCount);
                starts.InsertRange(index, Enumerable.Repeat(spanStart, inserted.Length));
                ends.InsertRange(index, Enumerable.Repeat(spanEnd, inserted.Length));
            }

            expanded = result;
            return true;
        }

        return false;
    }

    private static bool FindMatch(string text, string value, ref int index, ref int indexStart)
    {
        // Looks for value in string and then determines if the boundaries
        // are non-word characters. This method semi-emulates \b in regex.
        index = indexStart <= text.Length ? text.IndexOf(value, indexStart, StringComparison.Ordinal) : -1;
        while (index > -1)
        {
            if (index > 0)
            {
                if (IsCharWord(text[index - 1]))
                {
                    indexStart = index + 1;
                    index = indexStart <= text.Length ? text.IndexOf(value, indexStart, StringComparison.Ordinal) : -1;
                    continue;
                }
            }

            if (index + value.Length < text.Length)
            {
                if (IsCharWord(text[index + value.Length]))
                {
                    indexStart = index + value.Length + 1;
                    index = indexStart <= text.Length ? text.IndexOf(value, indexStart, StringComparison.Ordinal) : -1;
                    continue;
                }
            }

            // Return and shift index start automatically for next call.
            indexStart = index + value.Length + 1;
            return true;
        }

        return false;
    }

    private static string ConcatenateMacroBody(string body)
    {
        var indexStart = body.IndexOf("##", StringComparison.Ordinal);
        while (indexStart > -1)
        {
            var indexEnd = indexStart + 2; // First character after ##.
            // The macro was checked during creation so this should never happen.
            if (indexEnd >= body.Length + 1)
            {
                return body;
            }

            // If there more than two # in a row, then it's not a concatenation.
            var isConcat = true;
            while (indexEnd < body.Length && body[indexEnd] == '#')
            {
                indexEnd++;
                isConcat = false;
            }
            if (!isConcat)
            {
                indexStart = indexEnd <= body.Length ? body.IndexOf("##", indexEnd, StringComparison.Ordinal) : -1;
                continue;
            }

            // Skip whitespace after ##.
            while (indexEnd < body.Length && IsCharSpace(body[indexEnd]))
            {
                indexEnd++;
            }

            // Skip whitespace before ##.
            while (indexStart >= 1 && IsCharSpace(body[indexStart - 1]))
            {
                indexStart--;
            }

            body = body[..indexStart] + body[indexEnd..];

            indexStart = body.IndexOf("##", indexStart, StringComparison.Ordinal);
        }
        return body;
    }

    private string NextDirective(Tokenizer tokenizer, string[] directives)
    {
        var line = tokenizer.Line;
        var nesting = 0;

        while (true)
        {
            tokenizer.Advance('#');

            var id = tokenizer.PeekIdentifier();
            if (id.Length == 0)
            {
                break;
            }

            if (nesting == 0)
            {
                foreach (var directive in directives)
                {
                    if (directive == id)
                    {
                        tokenizer.Backtrack('#');
                        return id;
                    }
                }
            }

            if (id is "ifdef" or "ifndef" or "if")
            {
                nesting++;
            }
            else if (id == "endif")
            {
                nesting--;
            }
        }

        SetError("Can't find matching branch directive.", line);
        return "";
    }

    private void AddToOutput(string text, (int Start, int End) origin)
    {
        foreach (var c in text)
        {
            _output.Add(c);
            _outStart.Add(origin.Start);
            _outEnd.Add(origin.End);
        }
    }

    private void SetError(string error, int line)
    {
        if (_state.Error.Length == 0)
        {
            _state.Error = error;
            _state.IncludePositions.Add(new FilePosition { File = _state.CurrentFilename, Line = line + 1 });
        }
    }

    private static void InsertBuiltinDefine(string name, string value, State state) =>
        state.Defines[name] = new Define { IsBuiltin = true, Body = value };

    private GodotError Preprocess(State state, string code, out string result)
    {
        result = "";
        _output.Clear();
        _outStart.Clear();
        _outEnd.Clear();

        _state = state;

        var remover = new CommentRemover(code);
        var stripped = remover.Strip();
        _map = remover.Map;
        var error = remover.GetError();
        if (error.Length != 0)
        {
            SetError(error, remover.GetErrorLine());
            return GodotError.Failed;
        }

        // Track code to prevent cyclic include.
        _state.CyclicIncludeCodes.Add(code);

        var tokenizer = new Tokenizer(stripped);
        var lastSize = 0;
        var hasSymbolsBeforeDirective = false;

        while (true)
        {
            var t = tokenizer.GetToken();

            if (t.Text == '\0')
            {
                break;
            }

            // Add autogenerated tokens if there are any.
            FlushGenerated(tokenizer);

            if (_state.Disabled)
            {
                // Preprocessor was disabled.
                // Read the rest of the file into the output.
                Push(t);
                continue;
            }

            if (t.Text == '#')
            {
                if (hasSymbolsBeforeDirective)
                {
                    SetError("Invalid symbols placed before directive.", tokenizer.Line);
                    _state.CyclicIncludeCodes.Remove(code); // Remove this code.
                    return GodotError.Failed;
                }
                _directiveStart = t.Index;
                ProcessDirective(tokenizer);
            }
            else
            {
                if (IsCharEnd(t.Text))
                {
                    ExpandOutputMacros(lastSize, tokenizer.Line);
                    lastSize = _output.Count;
                    hasSymbolsBeforeDirective = false;
                }
                else if (!IsCharSpace(t.Text))
                {
                    hasSymbolsBeforeDirective = true;
                }
                Push(t);
            }

            if (_state.Error.Length != 0)
            {
                _state.CyclicIncludeCodes.Remove(code); // Remove this code.
                return GodotError.Failed;
            }
        }
        _state.CyclicIncludeCodes.Remove(code); // Remove this code.

        if (!_state.Disabled)
        {
            if (_state.ConditionDepth != 0)
            {
                SetError("Unmatched conditional statement.", tokenizer.Line);
                return GodotError.Failed;
            }

            ExpandOutputMacros(lastSize, tokenizer.Line);
        }

        result = new string(CollectionsMarshal.AsSpan(_output));

        return GodotError.Ok;
    }

    private void PrepareState(State state, string filename, bool saveRegions)
    {
        if (filename.Length > 0)
        {
            state.CurrentFilename = filename;
            state.SaveRegions = saveRegions;
        }

        // Built-in defines.
        {
            if (RenderingMethod == "forward_plus")
            {
                InsertBuiltinDefine("CURRENT_RENDERER", "2", state);
            }
            else if (RenderingMethod == "mobile")
            {
                InsertBuiltinDefine("CURRENT_RENDERER", "1", state);
            }
            else
            {
                // gl_compatibility
                InsertBuiltinDefine("CURRENT_RENDERER", "0", state);
            }

            InsertBuiltinDefine("RENDERER_COMPATIBILITY", "0", state);
            InsertBuiltinDefine("RENDERER_MOBILE", "1", state);
            InsertBuiltinDefine("RENDERER_FORWARD_PLUS", "2", state);
        }
    }

    /// <summary>Godot's <c>preprocess_for_editor</c>, with the source map the port adds.</summary>
    public Result PreprocessForEditor(string code, string filename, ShaderIncludeResolver? resolver, bool saveRegions = true)
    {
        var state = new State { Resolver = resolver };
        PrepareState(state, filename, saveRegions);
        var err = Preprocess(state, code, out var result);

        var r = new Result
        {
            // The port's addition: on an error, the output so far (Godot gives none), so completion still works
            // above the error.
            Code = err == GodotError.Ok ? result : new string(CollectionsMarshal.AsSpan(_output)),
            OriginStart = [.. _outStart],
            OriginEnd = [.. _outEnd],
            Error = err,
            CompletionType = state.CompletionType,
            CompletionShowDefines = state.CompletionShowDefines,
            Defines = [.. state.Defines.Keys],
            Includes = [.. state.ShaderIncludes],
        };
        if (err != GodotError.Ok)
        {
            r.ErrorText = state.Error;
            r.ErrorPositions = [.. state.IncludePositions];
        }
        if (saveRegions && state.Regions.TryGetValue(filename, out var regions))
        {
            r.Regions = regions;
        }
        return r;
    }

    /// <summary>Godot's <c>get_keyword_list</c>.</summary>
    public static List<string> GetKeywordList(bool includeShaderKeywords, bool ignoreContextKeywords = false)
    {
        List<string> keywords = ["define"];
        if (!ignoreContextKeywords)
        {
            keywords.Add("defined");
        }
        keywords.Add("elif");
        if (includeShaderKeywords)
        {
            keywords.Add("else");
        }
        keywords.Add("endif");
        keywords.Add("error");
        if (includeShaderKeywords)
        {
            keywords.Add("if");
        }
        keywords.AddRange(["ifdef", "ifndef", "include", "pragma", "undef"]);
        return keywords;
    }

    /// <summary>Godot's <c>get_pragma_list</c>.</summary>
    public static List<string> GetPragmaList() => ["disable_preprocessor"];
}
