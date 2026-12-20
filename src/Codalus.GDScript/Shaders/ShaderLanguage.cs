// Ported from Godot Engine's servers/rendering/shader_language.h and shader_language.cpp, tag 4.8-stable.
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// Godot's shader language front end: the tokenizer, the parser, the type checker, constant folding, warnings and
// completion. The method structure follows Godot's (ShaderLanguage::_get_token is GetToken, _parse_expression is
// ParseExpression and so on), so later tags can be ported by diff. This file holds the state, errors, the tokenizer
// and the type helpers; the rest is in ShaderLanguage.*.cs.
//
// What the port adds: every token records its span in the preprocessed code, and an error records the span of the
// last token read when it was set (TkPos carries it, so a peek doesn't move it), so an editor can underline it; the
// syntax tree's declarations record their spans and lines for hover and go-to-definition. Godot's DEBUG_ENABLED parts
// (warnings) and TOOLS_ENABLED parts (completion) are always in.
//
// Not ported: code generation (ShaderCompiler), RenderingServer and anything that needs a GPU. Where Godot asks the
// renderer, the port answers as Godot's editor on the Forward+ renderer does: RenderingServer::is_low_end() is false
// (no high-end-only built-in is refused) and the device-limit warnings (DEVICE_LIMIT_EXCEEDED), which read the GPU's
// uniform buffer size, are not reported. GlobalShaderUniformGetTypeFunc (the project's global uniforms) is optional.
// Godot's uniform_to_property_info, constant_value_to_variant and get_default_datatype_value build engine Variants for
// the material inspector and aren't ported.

using System.Globalization;
using System.Text;

namespace Codalus.GDScript.Shaders;

/// <summary>Godot's <c>ShaderLanguage</c>.</summary>
internal sealed partial class ShaderLanguage
{
    // enum ContextFlag.
    private const uint CfUnspecified = 0U;
    private const uint CfBlock = 1U; // "void test() { <x> }"
    private const uint CfFuncDeclParamSpec = 2U; // "void test(<x> int param) {}"
    private const uint CfFuncDeclParamType = 4U; // "void test(<x> param) {}"
    private const uint CfIfDecl = 8U; // "if(<x>) {}"
    private const uint CfBoolean = 16U; // "bool t = <x>;"
    private const uint CfGlobalSpace = 32U; // "struct", "const", "void" etc.
    private const uint CfDatatype = 64U; // "<x> value;"
    private const uint CfUniformType = 128U; // "uniform <x> myUniform;"
    private const uint CfVaryingType = 256U; // "varying <x> myVarying;"
    private const uint CfPrecisionModifier = 512U; // "<x> vec4 a = vec4(0.0, 1.0, 2.0, 3.0);"
    private const uint CfInterpolationQualifier = 1024U; // "varying <x> vec3 myColor;"
    private const uint CfUniformKeyword = 2048U; // "uniform"
    private const uint CfConstKeyword = 4096U; // "const"
    private const uint CfUniformQualifier = 8192U; // "<x> uniform float t;"
    private const uint CfShaderType = 16384U; // "shader_type"

    private const uint KcfDatatype = CfBlock | CfGlobalSpace | CfDatatype | CfFuncDeclParamType | CfUniformType;
    private const uint KcfSamplerDatatype = CfFuncDeclParamType | CfUniformType;

    private const char Cursor = '\uFFFF';

    private static readonly KeyWord[] s_keywordList =
    [
        new(TokenType.True, "true", CfBlock | CfIfDecl | CfBoolean, [], []),
        new(TokenType.False, "false", CfBlock | CfIfDecl | CfBoolean, [], []),

        // data types

        new(TokenType.TypeVoid, "void", CfGlobalSpace, [], []),
        new(TokenType.TypeBool, "bool", KcfDatatype, [], []),
        new(TokenType.TypeBvec2, "bvec2", KcfDatatype, [], []),
        new(TokenType.TypeBvec3, "bvec3", KcfDatatype, [], []),
        new(TokenType.TypeBvec4, "bvec4", KcfDatatype, [], []),
        new(TokenType.TypeInt, "int", KcfDatatype, [], []),
        new(TokenType.TypeIvec2, "ivec2", KcfDatatype, [], []),
        new(TokenType.TypeIvec3, "ivec3", KcfDatatype, [], []),
        new(TokenType.TypeIvec4, "ivec4", KcfDatatype, [], []),
        new(TokenType.TypeUint, "uint", KcfDatatype, [], []),
        new(TokenType.TypeUvec2, "uvec2", KcfDatatype, [], []),
        new(TokenType.TypeUvec3, "uvec3", KcfDatatype, [], []),
        new(TokenType.TypeUvec4, "uvec4", KcfDatatype, [], []),
        new(TokenType.TypeFloat, "float", KcfDatatype | CfVaryingType, [], []),
        new(TokenType.TypeVec2, "vec2", KcfDatatype | CfVaryingType, [], []),
        new(TokenType.TypeVec3, "vec3", KcfDatatype | CfVaryingType, [], []),
        new(TokenType.TypeVec4, "vec4", KcfDatatype | CfVaryingType, [], []),
        new(TokenType.TypeMat2, "mat2", KcfDatatype | CfVaryingType, [], []),
        new(TokenType.TypeMat3, "mat3", KcfDatatype | CfVaryingType, [], []),
        new(TokenType.TypeMat4, "mat4", KcfDatatype | CfVaryingType, [], []),
        new(TokenType.TypeSampler2D, "sampler2D", KcfSamplerDatatype, [], []),
        new(TokenType.TypeISampler2D, "isampler2D", KcfSamplerDatatype, [], []),
        new(TokenType.TypeUSampler2D, "usampler2D", KcfSamplerDatatype, [], []),
        new(TokenType.TypeSampler2DArray, "sampler2DArray", KcfSamplerDatatype, [], []),
        new(TokenType.TypeISampler2DArray, "isampler2DArray", KcfSamplerDatatype, [], []),
        new(TokenType.TypeUSampler2DArray, "usampler2DArray", KcfSamplerDatatype, [], []),
        new(TokenType.TypeSampler3D, "sampler3D", KcfSamplerDatatype, [], []),
        new(TokenType.TypeISampler3D, "isampler3D", KcfSamplerDatatype, [], []),
        new(TokenType.TypeUSampler3D, "usampler3D", KcfSamplerDatatype, [], []),
        new(TokenType.TypeSamplerCube, "samplerCube", KcfSamplerDatatype, [], []),
        new(TokenType.TypeSamplerCubeArray, "samplerCubeArray", KcfSamplerDatatype, [], []),
        new(TokenType.TypeSamplerExt, "samplerExternalOES", KcfSamplerDatatype, [], []),

        // interpolation qualifiers

        new(TokenType.InterpolationFlat, "flat", CfInterpolationQualifier, [], []),
        new(TokenType.InterpolationSmooth, "smooth", CfInterpolationQualifier, [], []),

        // precision modifiers

        new(TokenType.PrecisionLow, "lowp", CfBlock | CfPrecisionModifier, [], []),
        new(TokenType.PrecisionMid, "mediump", CfBlock | CfPrecisionModifier, [], []),
        new(TokenType.PrecisionHigh, "highp", CfBlock | CfPrecisionModifier, [], []),

        // global space keywords

        new(TokenType.Uniform, "uniform", CfGlobalSpace | CfUniformKeyword, [], []),
        new(TokenType.UniformGroup, "group_uniforms", CfGlobalSpace, [], []),
        new(TokenType.Varying, "varying", CfGlobalSpace, ["particles", "sky", "fog"], []),
        new(TokenType.Const, "const", CfBlock | CfGlobalSpace | CfConstKeyword, [], []),
        new(TokenType.Struct, "struct", CfGlobalSpace, [], []),
        new(TokenType.ShaderType, "shader_type", CfShaderType, [], []),
        new(TokenType.RenderMode, "render_mode", CfGlobalSpace, [], []),
        new(TokenType.StencilMode, "stencil_mode", CfGlobalSpace, [], []),

        // uniform qualifiers

        new(TokenType.Instance, "instance", CfGlobalSpace | CfUniformQualifier, [], []),
        new(TokenType.Global, "global", CfGlobalSpace | CfUniformQualifier, [], []),

        // block keywords

        new(TokenType.CfIf, "if", CfBlock, [], []),
        new(TokenType.CfElse, "else", CfBlock, [], []),
        new(TokenType.CfFor, "for", CfBlock, [], []),
        new(TokenType.CfWhile, "while", CfBlock, [], []),
        new(TokenType.CfDo, "do", CfBlock, [], []),
        new(TokenType.CfSwitch, "switch", CfBlock, [], []),
        new(TokenType.CfCase, "case", CfBlock, [], []),
        new(TokenType.CfDefault, "default", CfBlock, [], []),
        new(TokenType.CfBreak, "break", CfBlock, [], []),
        new(TokenType.CfContinue, "continue", CfBlock, [], []),
        new(TokenType.CfReturn, "return", CfBlock, [], []),
        new(TokenType.CfDiscard, "discard", CfBlock, ["particles", "sky", "fog"], ["vertex"]),

        // function specifier keywords

        new(TokenType.ArgIn, "in", CfFuncDeclParamSpec, [], []),
        new(TokenType.ArgOut, "out", CfFuncDeclParamSpec, [], []),
        new(TokenType.ArgInout, "inout", CfFuncDeclParamSpec, [], []),

        // hints

        new(TokenType.HintSourceColor, "source_color", CfUnspecified, [], []),
        new(TokenType.HintColorConversionDisabled, "color_conversion_disabled", CfUnspecified, [], []),
        new(TokenType.HintRange, "hint_range", CfUnspecified, [], []),
        new(TokenType.HintEnum, "hint_enum", CfUnspecified, [], []),
        new(TokenType.HintInstanceIndex, "instance_index", CfUnspecified, [], []),

        // sampler hints

        new(TokenType.HintNormalTexture, "hint_normal", CfUnspecified, [], []),
        new(TokenType.HintDefaultWhiteTexture, "hint_default_white", CfUnspecified, [], []),
        new(TokenType.HintDefaultBlackTexture, "hint_default_black", CfUnspecified, [], []),
        new(TokenType.HintDefaultTransparentTexture, "hint_default_transparent", CfUnspecified, [], []),
        new(TokenType.HintAnisotropyTexture, "hint_anisotropy", CfUnspecified, [], []),
        new(TokenType.HintRoughnessR, "hint_roughness_r", CfUnspecified, [], []),
        new(TokenType.HintRoughnessG, "hint_roughness_g", CfUnspecified, [], []),
        new(TokenType.HintRoughnessB, "hint_roughness_b", CfUnspecified, [], []),
        new(TokenType.HintRoughnessA, "hint_roughness_a", CfUnspecified, [], []),
        new(TokenType.HintRoughnessNormalTexture, "hint_roughness_normal", CfUnspecified, [], []),
        new(TokenType.HintRoughnessGray, "hint_roughness_gray", CfUnspecified, [], []),
        new(TokenType.HintScreenTexture, "hint_screen_texture", CfUnspecified, [], []),
        new(TokenType.HintNormalRoughnessTexture, "hint_normal_roughness_texture", CfUnspecified, [], []),
        new(TokenType.HintDepthTexture, "hint_depth_texture", CfUnspecified, [], []),

        new(TokenType.HintBlitSource0, "hint_blit_source0", CfUnspecified, [], []),
        new(TokenType.HintBlitSource1, "hint_blit_source1", CfUnspecified, [], []),
        new(TokenType.HintBlitSource2, "hint_blit_source2", CfUnspecified, [], []),
        new(TokenType.HintBlitSource3, "hint_blit_source3", CfUnspecified, [], []),

        new(TokenType.FilterNearest, "filter_nearest", CfUnspecified, [], []),
        new(TokenType.FilterLinear, "filter_linear", CfUnspecified, [], []),
        new(TokenType.FilterNearestMipmap, "filter_nearest_mipmap", CfUnspecified, [], []),
        new(TokenType.FilterLinearMipmap, "filter_linear_mipmap", CfUnspecified, [], []),
        new(TokenType.FilterNearestMipmapAnisotropic, "filter_nearest_mipmap_anisotropic", CfUnspecified, [], []),
        new(TokenType.FilterLinearMipmapAnisotropic, "filter_linear_mipmap_anisotropic", CfUnspecified, [], []),
        new(TokenType.RepeatEnable, "repeat_enable", CfUnspecified, [], []),
        new(TokenType.RepeatDisable, "repeat_disable", CfUnspecified, [], []),

        // usage flags

        new(TokenType.HintNoStorage, "no_storage", CfUnspecified, [], []),
        new(TokenType.HintNoEditor, "no_editor", CfUnspecified, [], []),
    ];

    // Godot looks keywords up by walking keyword_list ("should be converted to a static map"); this is that map.
    private static readonly Dictionary<string, TokenType> s_keywordMap = CreateKeywordMap();

    private static Dictionary<string, TokenType> CreateKeywordMap()
    {
        var map = new Dictionary<string, TokenType>(StringComparer.Ordinal);
        foreach (var keyword in s_keywordList)
        {
            map.TryAdd(keyword.Text, keyword.Token);
        }
        return map;
    }

    private GlobalShaderUniformGetTypeFunc? _globalShaderUniformGetTypeFunc;

    private bool _errorSet;
    private string _errorStr = "";
    private int _errorLine;
    private int _errorStart = -1;
    private int _errorEnd = -1;

    private readonly List<FilePosition> _includePositions = [];
    private readonly HashSet<string> _includeMarkersHandled = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _functionOverloadCount = new(StringComparer.Ordinal);

    private readonly SortedDictionary<string, CallInfo> _callsInfo = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Usage> _usedConstants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Usage> _usedVaryings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Usage> _usedUniforms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Usage> _usedFunctions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Usage> _usedStructs = new(StringComparer.Ordinal);
    private readonly Dictionary<ShaderWarning.Code, Dictionary<string, Usage>> _warningsCheckMap = [];

    private readonly Dictionary<string, Dictionary<string, Usage>> _usedLocalVars = new(StringComparer.Ordinal);
    private readonly Dictionary<ShaderWarning.Code, Dictionary<string, Dictionary<string, Usage>>> _warningsCheckMap2 = [];

    private readonly List<ShaderWarning> _warnings = [];

    private bool _checkWarnings;
    private uint _warningFlags;

    private string _code = "";
    private int _charIdx;
    private int _tkLine;

    // The span of the token being read, and of the last token read.
    private int _tokenStart;
    private int _lastTokenStart;
    private int _lastTokenEnd;

    private string _shaderTypeIdentifier = "";
    private string _currentFunction = "";
    private bool _isConstDecl;
    private string _lastName = "";
    private bool _isShaderInc;

    private string _currentUniformGroupName = "";

    private VaryingFunctionNames _varyingFunctionNames = new();
    private uint _baseVaryingIndex;

    private ShaderNode? _shader;

    private IdentifierType _lastType = IdentifierType.Max;

    private CompletionType _completionType;
    private UniformHint _currentUniformHint = UniformHint.None;
    private TextureFilter _currentUniformFilter = TextureFilter.Default;
    private TextureRepeat _currentUniformRepeat = TextureRepeat.Default;
    private bool _currentUniformInstanceIndexDefined;
    private uint _currentPropertyUsage = PropertyUsageDefault;
    private int _completionLine;
    private BlockNode? _completionBlock;
    private DataType _completionBase;
    private bool _completionBaseArray;
    private SubClassTag _completionClass;
    private string _completionFunction = "";
    private string _completionStruct = "";
    private int _completionArgument;

    private uint _keywordCompletionContext;

    private IReadOnlyDictionary<string, FunctionInfo>? _stages;
    private bool _isSupportedFragOnlyFuncs;
    private bool _isDiscardSupported;

    /// <summary>Godot's <c>RenderingServer::is_low_end()</c>; Godot's editor on Forward+ or Mobile answers false.</summary>
    public bool IsLowEnd { get; set; }

    private ShaderNode Shader => _shader!;

    private TkPos GetTkpos() => new() { CharIdx = _charIdx, TkLine = _tkLine, LastStart = _lastTokenStart, LastEnd = _lastTokenEnd };

    private void SetTkpos(TkPos pos)
    {
        _charIdx = pos.CharIdx;
        _tkLine = pos.TkLine;
        _lastTokenStart = pos.LastStart;
        _lastTokenEnd = pos.LastEnd;
    }

    private void SetError(string str)
    {
        if (_errorSet)
        {
            return;
        }

        _errorLine = _tkLine;
        _errorSet = true;
        _errorStr = str;
        _errorStart = _lastTokenStart;
        _errorEnd = _lastTokenEnd;
        _includePositions[^1] = _includePositions[^1] with { Line = _tkLine };
    }

    private void SetExpectedError(string what) => SetError(Vformat("Expected a '%s'.", what));

    private void SetExpectedError(string first, string second) => SetError(Vformat("Expected a '%s' or '%s'.", first, second));

    private void SetExpectedAfterError(string what, string after) => SetError(Vformat("Expected a '%s' after '%s'.", what, after));

    private void SetRedefinitionError(string what) => SetError(Vformat("Redefinition of '%s'.", what));

    private void SetParsingError() => SetError("Parser bug.");

    private void AddLineWarning(ShaderWarning.Code code, string subject = "") =>
        _warnings.Add(new ShaderWarning(code, _tkLine, subject, _lastTokenStart, _lastTokenEnd));

    private void AddGlobalWarning(ShaderWarning.Code code, string subject = "") =>
        _warnings.Add(new ShaderWarning(code, -1, subject, -1, -1));

    private void AddWarning(ShaderWarning.Code code, int line, string subject = "", int start = -1, int end = -1) =>
        _warnings.Add(new ShaderWarning(code, line, subject, start, end));

    private bool HasWarning(uint flag) => (_warningFlags & flag) != 0;

    /// <summary>Godot's <c>vformat</c> for the <c>%s</c> and <c>%d</c> its messages use.</summary>
    internal static string Vformat(string format, params object[] args)
    {
        var builder = new StringBuilder(format.Length + 16);
        var next = 0;
        for (var i = 0; i < format.Length; i++)
        {
            var c = format[i];
            if (c == '%' && i + 1 < format.Length)
            {
                var spec = format[i + 1];
                if (spec == '%')
                {
                    builder.Append('%');
                    i++;
                    continue;
                }
                if (spec is 's' or 'd')
                {
                    var arg = next < args.Length ? args[next++] : "";
                    builder.Append(arg is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : arg?.ToString());
                    i++;
                    continue;
                }
            }
            builder.Append(c);
        }
        return builder.ToString();
    }

    private static string Itos(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Godot's <c>rtos</c> (String::num with 14 significant digits, no trailing zeros).</summary>
    internal static string Rtos(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }
        if (double.IsInfinity(value))
        {
            return value > 0 ? "inf" : "-inf";
        }
        var text = value.ToString("0.##############", CultureInfo.InvariantCulture);
        return text == "-0" ? "-0" : text;
    }

    // Tokenizer.

    private Token MakeToken(TokenType type, string text = "")
    {
        var tk = new Token
        {
            Type = type,
            Text = text,
            Line = _tkLine,
            Start = Math.Min(_tokenStart, _code.Length),
            End = Math.Min(_charIdx, _code.Length),
        };
        _lastTokenStart = tk.Start;
        _lastTokenEnd = Math.Max(tk.End, tk.Start);
        if (tk.Type == TokenType.Error)
        {
            SetError(text);
        }
        return tk;
    }

    private char Getchar(int idx) => _charIdx + idx < _code.Length && _charIdx + idx >= 0 ? _code[_charIdx + idx] : '\0';

    private Token GetToken()
    {
        while (true)
        {
            _charIdx++;
            _tokenStart = _charIdx - 1;
            switch (Getchar(-1))
            {
                case '\0':
                    return MakeToken(TokenType.Eof);
                case Cursor:
                    return MakeToken(TokenType.Cursor); // For completion.
                case '\t':
                case '\r':
                case ' ':
                    continue;
                case '\n':
                    _tkLine++;
                    continue;
                case '/':
                {
                    switch (Getchar(0))
                    {
                        case '*':
                        {
                            // Block comment.
                            _charIdx++;
                            while (true)
                            {
                                if (Getchar(0) == '\0')
                                {
                                    return MakeToken(TokenType.Eof);
                                }
                                if (Getchar(0) == '*' && Getchar(1) == '/')
                                {
                                    _charIdx += 2;
                                    break;
                                }
                                else if (Getchar(0) == '\n')
                                {
                                    _tkLine++;
                                }

                                _charIdx++;
                            }
                            break;
                        }
                        case '/':
                        {
                            // Line comment skip.
                            while (true)
                            {
                                if (Getchar(0) == '\n')
                                {
                                    _tkLine++;
                                    _charIdx++;
                                    break;
                                }
                                if (Getchar(0) == '\0')
                                {
                                    return MakeToken(TokenType.Eof);
                                }
                                _charIdx++;
                            }
                            break;
                        }
                        case '=':
                            // Diveq.
                            _charIdx++;
                            return MakeToken(TokenType.OpAssignDiv);
                        default:
                            return MakeToken(TokenType.OpDiv);
                    }

                    continue; // A comment, continue to next token.
                }
                case '=':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpEqual);
                    }

                    return MakeToken(TokenType.OpAssign);
                case '<':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpLessEqual);
                    }
                    else if (Getchar(0) == '<')
                    {
                        _charIdx++;
                        if (Getchar(0) == '=')
                        {
                            _charIdx++;
                            return MakeToken(TokenType.OpAssignShiftLeft);
                        }

                        return MakeToken(TokenType.OpShiftLeft);
                    }

                    return MakeToken(TokenType.OpLess);
                case '>':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpGreaterEqual);
                    }
                    else if (Getchar(0) == '>')
                    {
                        _charIdx++;
                        if (Getchar(0) == '=')
                        {
                            _charIdx++;
                            return MakeToken(TokenType.OpAssignShiftRight);
                        }

                        return MakeToken(TokenType.OpShiftRight);
                    }

                    return MakeToken(TokenType.OpGreater);
                case '!':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpNotEqual);
                    }

                    return MakeToken(TokenType.OpNot);
                case '"':
                {
                    var content = new StringBuilder();
                    var previousBackslash = false;

                    while (true)
                    {
                        var ended = false;
                        var c = Getchar(0);
                        if (c == '\0')
                        {
                            return MakeToken(TokenType.Error, "EOF reached before string termination.");
                        }
                        switch (c)
                        {
                            case '"':
                                if (previousBackslash)
                                {
                                    content.Append('"');
                                    previousBackslash = false;
                                }
                                else
                                {
                                    ended = true;
                                }
                                break;
                            case '\\':
                                if (previousBackslash)
                                {
                                    content.Append('\\');
                                }
                                previousBackslash = !previousBackslash;
                                break;
                            case '\n':
                                return MakeToken(TokenType.Error, "Unexpected end of string.");
                            default:
                                if (!previousBackslash)
                                {
                                    content.Append(c);
                                }
                                else
                                {
                                    return MakeToken(TokenType.Error, "Only \\\" and \\\\ escape characters supported.");
                                }
                                break;
                        }

                        _charIdx++;
                        if (ended)
                        {
                            break;
                        }
                    }

                    return MakeToken(TokenType.StringConstant, content.ToString());
                }
                case '{':
                    return MakeToken(TokenType.CurlyBracketOpen);
                case '}':
                    return MakeToken(TokenType.CurlyBracketClose);
                case '[':
                    return MakeToken(TokenType.BracketOpen);
                case ']':
                    return MakeToken(TokenType.BracketClose);
                case '(':
                    return MakeToken(TokenType.ParenthesisOpen);
                case ')':
                    return MakeToken(TokenType.ParenthesisClose);
                case ',':
                    return MakeToken(TokenType.Comma);
                case ';':
                    return MakeToken(TokenType.Semicolon);
                case '?':
                    return MakeToken(TokenType.Question);
                case ':':
                    return MakeToken(TokenType.Colon);
                case '^':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpAssignBitXor);
                    }
                    return MakeToken(TokenType.OpBitXor);
                case '~':
                    return MakeToken(TokenType.OpBitInvert);
                case '&':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpAssignBitAnd);
                    }
                    else if (Getchar(0) == '&')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpAnd);
                    }
                    return MakeToken(TokenType.OpBitAnd);
                case '|':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpAssignBitOr);
                    }
                    else if (Getchar(0) == '|')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpOr);
                    }
                    return MakeToken(TokenType.OpBitOr);
                case '*':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpAssignMul);
                    }
                    return MakeToken(TokenType.OpMul);
                case '+':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpAssignAdd);
                    }
                    else if (Getchar(0) == '+')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpIncrement);
                    }

                    return MakeToken(TokenType.OpAdd);
                case '-':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpAssignSub);
                    }
                    else if (Getchar(0) == '-')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpDecrement);
                    }

                    return MakeToken(TokenType.OpSub);
                case '%':
                    if (Getchar(0) == '=')
                    {
                        _charIdx++;
                        return MakeToken(TokenType.OpAssignMod);
                    }

                    return MakeToken(TokenType.OpMod);
                case '@':
                {
                    if (Getchar(0) == '@' && Getchar(1) == '>')
                    {
                        _charIdx += 2;

                        var incp = new StringBuilder();
                        while (Getchar(0) != '\n' && Getchar(0) != '\0')
                        {
                            incp.Append(Getchar(0));
                            _charIdx++;
                        }
                        var includePath = incp.ToString();
                        _includePositions[^1] = _includePositions[^1] with { Line = _tkLine };

                        var marker = ">>" + includePath;
                        if (_includeMarkersHandled.Add(marker))
                        {
                            _tkLine = 0;
                            _includePositions.Add(new FilePosition { File = includePath, Line = 0 });
                        }
                    }
                    else if (Getchar(0) == '@' && Getchar(1) == '<')
                    {
                        _charIdx += 2;

                        var incp = new StringBuilder();
                        while (Getchar(0) != '\n' && Getchar(0) != '\0')
                        {
                            incp.Append(Getchar(0));
                            _charIdx++;
                        }
                        var includePath = incp.ToString();

                        var marker = "<<" + includePath;
                        if (_includeMarkersHandled.Add(marker))
                        {
                            if (_includePositions.Count == 1)
                            {
                                return MakeToken(TokenType.Error, "Invalid include exit hint @@< without matching enter hint.");
                            }
                            _includePositions.RemoveAt(_includePositions.Count - 1); // Pop back.
                        }

                        _tkLine = _includePositions[^1].Line - 1; // Restore line.
                    }
                    else
                    {
                        return MakeToken(TokenType.Error, "Invalid include enter/exit hint token (@@> and @@<)");
                    }
                    break;
                }
                default:
                {
                    _charIdx--; // Go back one, since we have no idea what this is.
                    _tokenStart = _charIdx;

                    if (CharUtils.IsDigit(Getchar(0)) || (Getchar(0) == '.' && CharUtils.IsDigit(Getchar(1))))
                    {
                        return ParseNumber();
                    }

                    if (Getchar(0) == '.')
                    {
                        // Parse period.
                        _charIdx++;
                        return MakeToken(TokenType.Period);
                    }

                    if (IsAsciiIdentifierChar(Getchar(0)))
                    {
                        // Parse identifier.
                        var start = _charIdx;
                        while (IsAsciiIdentifierChar(Getchar(0)))
                        {
                            _charIdx++;
                        }
                        var str = _code[start.._charIdx];

                        // See if keyword.
                        if (s_keywordMap.TryGetValue(str, out var keyword))
                        {
                            return MakeToken(keyword);
                        }

                        str = str.Replace("dus_", "_", StringComparison.Ordinal);

                        return MakeToken(TokenType.Identifier, str);
                    }

                    _charIdx++;
                    var ch = Getchar(-1);
                    if (ch > 32)
                    {
                        return MakeToken(TokenType.Error, "Tokenizer: Unknown character #" + Itos(ch) + ": '" + ch + "'");
                    }
                    else
                    {
                        return MakeToken(TokenType.Error, "Tokenizer: Unknown character #" + Itos(ch));
                    }
                }
            }
        }
    }

    private static bool IsAsciiIdentifierChar(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';

    private enum LutCase
    {
        All,
        HexaPeriod,
        Exponent,
        SignAfterExponent,
        None,
    }

    private static bool SuffixLut(LutCase lutCase, char t) => lutCase switch
    {
        LutCase.All => t is '.' or 'x' or 'e' or 'f' or 'u' or '-' or '+',
        LutCase.HexaPeriod => t is 'e' or 'f' or 'u',
        LutCase.Exponent => t is 'f' or '-' or '+',
        LutCase.SignAfterExponent => t == 'f',
        _ => false,
    };

    private Token ParseNumber()
    {
        var hexaFound = false;
        var periodFound = false;
        var exponentFound = false;
        var floatSuffixFound = false;
        var uintSuffixFound = false;
        var endSuffixFound = false;

        var lutCase = LutCase.All;

        var str = new StringBuilder();
        var i = 0;
        var digitAfterExp = false;

        while (true)
        {
            var symbol = char.ToLowerInvariant(Getchar(i));
            var error = false;

            if (CharUtils.IsDigit(symbol))
            {
                if (exponentFound)
                {
                    digitAfterExp = true;
                }
                if (endSuffixFound)
                {
                    error = true;
                }
            }
            else
            {
                if (symbol < 0x7F && SuffixLut(lutCase, symbol))
                {
                    if (symbol == 'x')
                    {
                        hexaFound = true;
                        lutCase = LutCase.HexaPeriod;
                    }
                    else if (symbol == '.')
                    {
                        periodFound = true;
                        lutCase = LutCase.HexaPeriod;
                    }
                    else if (symbol == 'e' && !hexaFound)
                    {
                        exponentFound = true;
                        lutCase = LutCase.Exponent;
                    }
                    else if (symbol == 'f' && !hexaFound)
                    {
                        if (!periodFound && !exponentFound)
                        {
                            error = true;
                        }
                        floatSuffixFound = true;
                        endSuffixFound = true;
                        lutCase = LutCase.None;
                    }
                    else if (symbol == 'u')
                    {
                        uintSuffixFound = true;
                        endSuffixFound = true;
                        lutCase = LutCase.None;
                    }
                    else if (symbol is '-' or '+')
                    {
                        if (exponentFound)
                        {
                            lutCase = LutCase.SignAfterExponent;
                        }
                        else
                        {
                            break;
                        }
                    }
                }
                else if (!hexaFound || !CharUtils.IsHexDigit(symbol))
                {
                    if (IsAsciiIdentifierChar(symbol))
                    {
                        error = true;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            if (error)
            {
                var errorEnd = _charIdx + i + 1;
                return MakeErrorToken(errorEnd, hexaFound ? "Invalid (hexadecimal) numeric constant"
                    : periodFound || exponentFound || floatSuffixFound ? "Invalid (float) numeric constant"
                    : uintSuffixFound ? "Invalid (unsigned integer) numeric constant" : "Invalid (integer) numeric constant");
            }
            str.Append(symbol);
            i++;
        }

        var text = str.ToString();
        var lastChar = text[^1];
        var consumed = text.Length;

        Token Invalid(string message) => MakeErrorToken(_charIdx + consumed, message);

        if (hexaFound)
        {
            // Integer (hex).
            if (uintSuffixFound)
            {
                // Strip the suffix.
                text = text[..^1];
            }
            if (text.Length > 10 || !IsValidHexNumber(text, true))
            {
                // > 0xFFFFFFFF
                return Invalid("Invalid (hexadecimal) numeric constant");
            }
        }
        else if (periodFound || exponentFound || floatSuffixFound)
        {
            // Float.
            if (exponentFound && (!digitAfterExp || (!CharUtils.IsDigit(lastChar) && lastChar != 'f')))
            {
                // Checks for eg: "2E", "2E-", "2E+" and 0ef, 0e+f, 0.0ef, 0.0e-f (exponent without digit after it).
                return Invalid("Invalid (float) numeric constant");
            }
            if (periodFound)
            {
                if (floatSuffixFound)
                {
                    // Checks for eg "1.f" or "1.99f" notations.
                    if (lastChar != 'f')
                    {
                        return Invalid("Invalid (float) numeric constant");
                    }
                }
                else
                {
                    // Checks for eg. "1." or "1.99" notations.
                    if (lastChar != '.' && !CharUtils.IsDigit(lastChar))
                    {
                        return Invalid("Invalid (float) numeric constant");
                    }
                }
            }
            else if (floatSuffixFound)
            {
                // If no period found the float suffix must be the last character, like in "2f" for "2.0".
                if (lastChar != 'f')
                {
                    return Invalid("Invalid (float) numeric constant");
                }
            }

            if (floatSuffixFound)
            {
                // Strip the suffix.
                text = text[..^1];
            }

            if (!IsValidFloat(text))
            {
                return Invalid("Invalid (float) numeric constant");
            }
        }
        else
        {
            // Integer.
            if (uintSuffixFound)
            {
                // Strip the suffix.
                text = text[..^1];
            }
            if (!GodotString.IsValidInt(text))
            {
                return Invalid(uintSuffixFound ? "Invalid (unsigned integer) numeric constant" : "Invalid (integer) numeric constant");
            }
        }

        _charIdx += consumed;
        var tk = new Token
        {
            Type = periodFound || exponentFound || floatSuffixFound ? TokenType.FloatConstant
                : uintSuffixFound ? TokenType.UintConstant : TokenType.IntConstant,
            Text = "",
            Constant = hexaFound ? GodotString.HexToInt(text) : GodotString.ToFloat(text),
            Line = _tkLine,
            Start = _tokenStart,
            End = _charIdx,
        };
        _lastTokenStart = tk.Start;
        _lastTokenEnd = tk.End;
        return tk;
    }

    // An error token spanning to end, with the tokenizer left where Godot leaves it.
    private Token MakeErrorToken(int end, string message)
    {
        var save = _charIdx;
        _charIdx = end;
        var tk = MakeToken(TokenType.Error, message);
        _charIdx = save;
        return tk;
    }

    /// <summary>Godot's <c>String::is_valid_hex_number</c>.</summary>
    private static bool IsValidHexNumber(string s, bool withPrefix)
    {
        var len = s.Length;
        if (len == 0)
        {
            return false;
        }
        var from = 0;
        if (len != 1 && (s[0] == '+' || s[0] == '-'))
        {
            from++;
        }
        if (withPrefix)
        {
            if (len < 3)
            {
                return false;
            }
            if (s[from] != '0' || s[from + 1] != 'x')
            {
                return false;
            }
            from += 2;
        }
        for (var i = from; i < len; i++)
        {
            if (!CharUtils.IsHexDigit(s[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Godot's <c>String::is_valid_float</c>.</summary>
    private static bool IsValidFloat(string s)
    {
        var len = s.Length;
        if (len == 0)
        {
            return false;
        }
        var from = 0;
        if (s[0] == '+' || s[0] == '-')
        {
            from++;
        }
        var exponentFound = false;
        var periodFound = false;
        var signFound = false;
        var exponentValuesFound = false;
        var numbersFound = false;
        for (var i = from; i < len; i++)
        {
            var c = s[i];
            if (CharUtils.IsDigit(c))
            {
                if (exponentFound)
                {
                    exponentValuesFound = true;
                }
                else
                {
                    numbersFound = true;
                }
            }
            else if (numbersFound && !exponentFound && c == 'e')
            {
                exponentFound = true;
            }
            else if (!periodFound && !exponentFound && c == '.')
            {
                periodFound = true;
            }
            else if ((c == '-' || c == '+') && exponentFound && !exponentValuesFound && !signFound)
            {
                signFound = true;
            }
            else
            {
                return false;
            }
        }
        return numbersFound;
    }

    private bool LookupNext(out Token tk)
    {
        var prePos = GetTkpos();
        var line = prePos.TkLine;
        GetToken();
        var next = GetToken();
        SetTkpos(prePos);
        tk = next;
        return next.Line == line;
    }

    private Token Peek()
    {
        var prePos = GetTkpos();
        var tk = GetToken();
        SetTkpos(prePos);
        return tk;
    }

    // Type helpers.

    internal static bool IsTokenVariableDatatype(TokenType type) => type >= TokenType.TypeVoid && type <= TokenType.TypeMat4;

    internal static bool IsTokenDatatype(TokenType type) => type >= TokenType.TypeVoid && type <= TokenType.TypeSamplerExt;

    internal static DataType GetTokenDatatype(TokenType type) => (DataType)(type - TokenType.TypeVoid);

    internal static bool IsTokenInterpolation(TokenType type) => type is TokenType.InterpolationFlat or TokenType.InterpolationSmooth;

    internal static DataInterpolation GetTokenInterpolation(TokenType type) =>
        type == TokenType.InterpolationFlat ? DataInterpolation.Flat : DataInterpolation.Smooth;

    internal static bool IsTokenPrecision(TokenType type) => type is TokenType.PrecisionLow or TokenType.PrecisionMid or TokenType.PrecisionHigh;

    internal static bool IsTokenArgQual(TokenType type) => type is TokenType.ArgIn or TokenType.ArgOut or TokenType.ArgInout;

    internal static DataPrecision GetTokenPrecision(TokenType type) => type switch
    {
        TokenType.PrecisionLow => DataPrecision.Lowp,
        TokenType.PrecisionHigh => DataPrecision.Highp,
        _ => DataPrecision.Mediump,
    };

    internal static string GetPrecisionName(DataPrecision type) => type switch
    {
        DataPrecision.Lowp => "lowp",
        DataPrecision.Mediump => "mediump",
        DataPrecision.Highp => "highp",
        _ => "",
    };

    internal static string GetInterpolationName(DataInterpolation interpolation) => interpolation switch
    {
        DataInterpolation.Flat => "flat",
        DataInterpolation.Smooth => "smooth",
        _ => "",
    };

    internal static string GetDatatypeName(DataType type) => type switch
    {
        DataType.Void => "void",
        DataType.Bool => "bool",
        DataType.Bvec2 => "bvec2",
        DataType.Bvec3 => "bvec3",
        DataType.Bvec4 => "bvec4",
        DataType.Int => "int",
        DataType.Ivec2 => "ivec2",
        DataType.Ivec3 => "ivec3",
        DataType.Ivec4 => "ivec4",
        DataType.Uint => "uint",
        DataType.Uvec2 => "uvec2",
        DataType.Uvec3 => "uvec3",
        DataType.Uvec4 => "uvec4",
        DataType.Float => "float",
        DataType.Vec2 => "vec2",
        DataType.Vec3 => "vec3",
        DataType.Vec4 => "vec4",
        DataType.Mat2 => "mat2",
        DataType.Mat3 => "mat3",
        DataType.Mat4 => "mat4",
        DataType.Sampler2D => "sampler2D",
        DataType.ISampler2D => "isampler2D",
        DataType.USampler2D => "usampler2D",
        DataType.Sampler2DArray => "sampler2DArray",
        DataType.ISampler2DArray => "isampler2DArray",
        DataType.USampler2DArray => "usampler2DArray",
        DataType.Sampler3D => "sampler3D",
        DataType.ISampler3D => "isampler3D",
        DataType.USampler3D => "usampler3D",
        DataType.SamplerCube => "samplerCube",
        DataType.SamplerCubeArray => "samplerCubeArray",
        DataType.SamplerExt => "samplerExternalOES",
        DataType.Struct => "struct",
        DataType.Max => "invalid",
        _ => "",
    };

    internal static string GetUniformHintName(UniformHint hint) => hint switch
    {
        UniformHint.Range => "hint_range",
        UniformHint.Enum => "hint_enum",
        UniformHint.SourceColor => "source_color",
        UniformHint.ColorConversionDisabled => "color_conversion_disabled",
        UniformHint.Normal => "hint_normal",
        UniformHint.RoughnessNormal => "hint_roughness_normal",
        UniformHint.RoughnessR => "hint_roughness_r",
        UniformHint.RoughnessG => "hint_roughness_g",
        UniformHint.RoughnessB => "hint_roughness_b",
        UniformHint.RoughnessA => "hint_roughness_a",
        UniformHint.RoughnessGray => "hint_roughness_gray",
        UniformHint.DefaultBlack => "hint_default_black",
        UniformHint.DefaultWhite => "hint_default_white",
        UniformHint.DefaultTransparent => "hint_default_transparent",
        UniformHint.Anisotropy => "hint_anisotropy",
        UniformHint.ScreenTexture => "hint_screen_texture",
        UniformHint.NormalRoughnessTexture => "hint_normal_roughness_texture",
        UniformHint.DepthTexture => "hint_depth_texture",
        UniformHint.BlitSource0 => "hint_blit_source0",
        UniformHint.BlitSource1 => "hint_blit_source1",
        UniformHint.BlitSource2 => "hint_blit_source2",
        UniformHint.BlitSource3 => "hint_blit_source3",
        _ => "",
    };

    internal static string GetTextureFilterName(TextureFilter filter) => filter switch
    {
        TextureFilter.Nearest => "filter_nearest",
        TextureFilter.Linear => "filter_linear",
        TextureFilter.NearestMipmap => "filter_nearest_mipmap",
        TextureFilter.LinearMipmap => "filter_linear_mipmap",
        TextureFilter.NearestMipmapAnisotropic => "filter_nearest_mipmap_anisotropic",
        TextureFilter.LinearMipmapAnisotropic => "filter_linear_mipmap_anisotropic",
        _ => "",
    };

    internal static string GetTextureRepeatName(TextureRepeat repeat) => repeat switch
    {
        TextureRepeat.Disable => "repeat_disable",
        TextureRepeat.Enable => "repeat_enable",
        _ => "",
    };

    internal static string GetUnsetPropertyUsageName(uint usage) => usage switch
    {
        PropertyUsageStorage => "no_storage",
        PropertyUsageEditor => "no_editor",
        _ => "",
    };

    internal static bool IsTokenNonvoidDatatype(TokenType type) => IsTokenDatatype(type) && type != TokenType.TypeVoid;

    internal static string GetOperatorText(Operator op) => op switch
    {
        Operator.Equal => "==",
        Operator.NotEqual => "!=",
        Operator.Less => "<",
        Operator.LessEqual => "<=",
        Operator.Greater => ">",
        Operator.GreaterEqual => ">=",
        Operator.And => "&&",
        Operator.Or => "||",
        Operator.Not => "!",
        Operator.Negate => "-",
        Operator.Add => "+",
        Operator.Sub => "-",
        Operator.Mul => "*",
        Operator.Div => "/",
        Operator.Mod => "%",
        Operator.ShiftLeft => "<<",
        Operator.ShiftRight => ">>",
        Operator.Assign => "=",
        Operator.AssignAdd => "+=",
        Operator.AssignSub => "-=",
        Operator.AssignMul => "*=",
        Operator.AssignDiv => "/=",
        Operator.AssignMod => "%=",
        Operator.AssignShiftLeft => "<<=",
        Operator.AssignShiftRight => ">>=",
        Operator.AssignBitAnd => "&=",
        Operator.AssignBitOr => "|=",
        Operator.AssignBitXor => "^=",
        Operator.BitAnd => "&",
        Operator.BitOr => "|",
        Operator.BitXor => "^",
        Operator.BitInvert => "~",
        Operator.Increment => "++",
        Operator.Decrement => "--",
        Operator.SelectIf => "?",
        Operator.SelectElse => ":",
        Operator.PostIncrement => "++",
        Operator.PostDecrement => "--",
        Operator.Call => "()",
        Operator.Construct => "construct",
        Operator.Struct => "index",
        Operator.Index => "empty",
        _ => "",
    };

    internal static bool IsTokenOperator(TokenType type) =>
        (type >= TokenType.OpEqual && type <= TokenType.OpDecrement) || type == TokenType.Question || type == TokenType.Colon;

    internal static bool IsTokenOperatorAssign(TokenType type) => type >= TokenType.OpAssign && type <= TokenType.OpAssignBitXor;

    internal static bool IsTokenHint(TokenType type) => (int)type > (int)TokenType.StencilMode && (int)type < (int)TokenType.ShaderType;

    internal static bool ConvertOperator(OperatorNode op, DataType toType, Scalar[]? value = null, bool inConstructor = false)
    {
        if (op.Values.Count == 0)
        {
            if (ConvertScalar(op.GetDatatype(), toType))
            {
                return true;
            }
            if (inConstructor)
            {
                return ConvertBooleanScalar(op.GetDatatype(), toType);
            }
            return false;
        }
        if (op.GetDatatype() == toType)
        {
            if (value != null)
            {
                for (var i = 0; i < op.Values.Count && i < value.Length; i++)
                {
                    value[i] = op.Values[i];
                }
            }
            return true;
        }
        var scalar = op.Values[0];
        if (ConvertScalar(op.GetDatatype(), toType, scalar, value))
        {
            return true;
        }
        if (inConstructor)
        {
            return ConvertBooleanScalar(op.GetDatatype(), toType, scalar, value);
        }
        return false;
    }

    internal static bool ConvertConstant(ConstantNode constant, DataType toType, Scalar[]? value = null, bool inConstructor = false)
    {
        if (constant.Values.Count == 0)
        {
            if (ConvertScalar(constant.GetDatatype(), toType))
            {
                return true;
            }
            if (inConstructor)
            {
                return ConvertBooleanScalar(constant.GetDatatype(), toType);
            }
            return false;
        }
        if (constant.GetDatatype() == toType)
        {
            if (value != null)
            {
                for (var i = 0; i < constant.Values.Count && i < value.Length; i++)
                {
                    value[i] = constant.Values[i];
                }
            }
            return true;
        }
        var scalar = constant.Values[0];
        if (ConvertScalar(constant.GetDatatype(), toType, scalar, value))
        {
            return true;
        }
        if (inConstructor)
        {
            return ConvertBooleanScalar(constant.GetDatatype(), toType, scalar, value);
        }
        return false;
    }

    internal static bool ConvertScalar(DataType fromType, DataType toType, Scalar? scalar = null, Scalar[]? value = null)
    {
        if (fromType == DataType.Int && toType == DataType.Float)
        {
            if (scalar.HasValue && value != null)
            {
                value[0].Real = scalar.Value.Sint;
            }
            return true;
        }
        else if (fromType == DataType.Uint && toType == DataType.Float)
        {
            if (scalar.HasValue && value != null)
            {
                value[0].Real = scalar.Value.Uint;
            }
            return true;
        }
        else if (fromType == DataType.Int && toType == DataType.Uint)
        {
            if (scalar.HasValue)
            {
                if (scalar.Value.Sint < 0)
                {
                    return false;
                }
                if (value != null)
                {
                    value[0].Uint = (uint)scalar.Value.Sint;
                }
            }
            return true;
        }
        else if (fromType == DataType.Uint && toType == DataType.Int)
        {
            if (scalar.HasValue)
            {
                if (scalar.Value.Uint > 0x7FFFFFFF)
                {
                    return false;
                }
                if (value != null)
                {
                    value[0].Sint = (int)scalar.Value.Uint;
                }
            }
            return true;
        }
        else
        {
            return false;
        }
    }

    internal static bool ConvertBooleanScalar(DataType fromType, DataType toType, Scalar? scalar = null, Scalar[]? value = null)
    {
        if (fromType != DataType.Bool)
        {
            return false;
        }
        if (toType == DataType.Float)
        {
            if (scalar.HasValue && value != null)
            {
                value[0].Real = scalar.Value.Boolean ? 1.0f : 0.0f;
            }
            return true;
        }
        else if (toType == DataType.Uint)
        {
            if (scalar.HasValue && value != null)
            {
                value[0].Uint = scalar.Value.Boolean ? 1U : 0U;
            }
            return true;
        }
        else if (toType == DataType.Int)
        {
            if (scalar.HasValue && value != null)
            {
                value[0].Sint = scalar.Value.Boolean ? 1 : 0;
            }
            return true;
        }
        return false;
    }

    internal static bool IsScalarType(DataType type) => type is DataType.Bool or DataType.Int or DataType.Uint or DataType.Float;

    internal static bool IsFloatType(DataType type) => type is DataType.Float or DataType.Vec2 or DataType.Vec3 or DataType.Vec4
        or DataType.Mat2 or DataType.Mat3 or DataType.Mat4 or DataType.Sampler2D or DataType.Sampler2DArray
        or DataType.Sampler3D or DataType.SamplerCube or DataType.SamplerCubeArray;

    internal static bool IsSamplerType(DataType type) => type > DataType.Mat4 && type < DataType.Struct;

    internal static bool IsHintColor(UniformHint hint) => hint is UniformHint.SourceColor or UniformHint.ColorConversionDisabled;

    internal static uint GetDatatypeSize(DataType type) => type switch
    {
        DataType.Void => 0,
        DataType.Bool or DataType.Int or DataType.Uint or DataType.Float => 4,
        DataType.Bvec2 or DataType.Ivec2 or DataType.Uvec2 or DataType.Vec2 => 8,
        DataType.Bvec3 or DataType.Ivec3 or DataType.Uvec3 or DataType.Vec3 => 12,
        DataType.Bvec4 or DataType.Ivec4 or DataType.Uvec4 or DataType.Vec4 => 16,
        DataType.Mat2 => 32, // 4 * 4 + 4 * 4
        DataType.Mat3 => 48, // 4 * 4 + 4 * 4 + 4 * 4
        DataType.Mat4 => 64,
        DataType.Struct => 0,
        DataType.Max => 0,
        _ => 16, // Samplers.
    };

    internal static uint GetDatatypeComponentCount(DataType type) => type switch
    {
        DataType.Bool or DataType.Int or DataType.Uint or DataType.Float => 1U,
        DataType.Bvec2 or DataType.Ivec2 or DataType.Uvec2 or DataType.Vec2 => 2U,
        DataType.Bvec3 or DataType.Ivec3 or DataType.Uvec3 or DataType.Vec3 => 3U,
        DataType.Bvec4 or DataType.Ivec4 or DataType.Uvec4 or DataType.Vec4 => 4U,
        DataType.Mat2 => 4U,
        DataType.Mat3 => 9U,
        DataType.Mat4 => 16U,
        _ => 0U,
    };

    /// <summary>Godot's <c>get_keyword_list</c>: the keywords and the built-in functions' names.</summary>
    internal static List<string> GetKeywordList()
    {
        var kws = new HashSet<string>(StringComparer.Ordinal);
        foreach (var keyword in s_keywordList)
        {
            kws.Add(keyword.Text);
        }
        foreach (var def in BuiltinFuncDefs)
        {
            kws.Add(def.Name);
        }
        return [.. kws];
    }

    internal static bool IsControlFlowKeyword(string keyword) => keyword is "break" or "case" or "continue" or "default"
        or "do" or "else" or "for" or "if" or "return" or "switch" or "while";

    internal static List<string> GetBuiltinFuncs()
    {
        var kws = new HashSet<string>(StringComparer.Ordinal);
        foreach (var def in BuiltinFuncDefs)
        {
            kws.Add(def.Name);
        }
        return [.. kws];
    }

    private static readonly DataType[] s_scalarTypes =
    [
        DataType.Void,
        DataType.Bool,
        DataType.Bool,
        DataType.Bool,
        DataType.Bool,
        DataType.Int,
        DataType.Int,
        DataType.Int,
        DataType.Int,
        DataType.Uint,
        DataType.Uint,
        DataType.Uint,
        DataType.Uint,
        DataType.Float,
        DataType.Float,
        DataType.Float,
        DataType.Float,
        DataType.Float,
        DataType.Float,
        DataType.Float,
        DataType.Float,
        DataType.Int,
        DataType.Uint,
        DataType.Float,
        DataType.Int,
        DataType.Uint,
        DataType.Float,
        DataType.Int,
        DataType.Uint,
        DataType.Float,
        DataType.Float,
        DataType.Float,
        DataType.Void,
    ];

    internal static DataType GetScalarType(DataType type) => (int)type < s_scalarTypes.Length ? s_scalarTypes[(int)type] : DataType.Void;

    private static readonly int[] s_cardinalityTable = [0, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 4, 9, 16, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1];

    internal static int GetCardinality(DataType type) => (int)type < s_cardinalityTable.Length ? s_cardinalityTable[(int)type] : 0;

    internal static bool IsBuiltinVecConstructor(string name) => Array.IndexOf(BuiltinVectorizedConstructors, name) >= 0;

    internal static bool IsBuiltinFuncOutParameter(string name, int param)
    {
        foreach (var outArgs in BuiltinFuncOutArgsTable)
        {
            if (name == outArgs.Name)
            {
                for (var j = 0; j < BuiltinFuncOutArgs.MaxArgs; j++)
                {
                    var arg = outArgs.Arguments[j];
                    if (arg == param)
                    {
                        return true;
                    }
                    if (arg < 0)
                    {
                        return false;
                    }
                }
            }
        }
        return false;
    }

    private static readonly HashSet<string> s_globalFuncSet = CreateGlobalFuncSet();

    private static HashSet<string> CreateGlobalFuncSet()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var def in BuiltinFuncDefs)
        {
            if (def.Tag == SubClassTag.Global)
            {
                set.Add(def.Name);
            }
        }
        return set;
    }

    internal static bool HasBuiltin(IReadOnlyDictionary<string, FunctionInfo> functions, string name, bool checkGlobalFuncs = false)
    {
        if (checkGlobalFuncs && s_globalFuncSet.Contains(name))
        {
            return true;
        }

        foreach (var e in functions)
        {
            if (e.Value.BuiltIns.ContainsKey(name))
            {
                return true;
            }
        }

        return false;
    }

    // Skips over whitespace and /* */ and // comments.
    private static int GetFirstIdentPos(string code)
    {
        var idx = 0;

        char At(int i) => idx + i < code.Length ? code[idx + i] : '\0';

        while (true)
        {
            if (At(0) == '/' && At(1) == '/')
            {
                idx += 2;
                while (true)
                {
                    if (At(0) == '\0')
                    {
                        return 0;
                    }
                    if (At(0) == '\n')
                    {
                        idx++;
                        break; // Loop.
                    }
                    idx++;
                }
            }
            else if (At(0) == '/' && At(1) == '*')
            {
                idx += 2;
                while (true)
                {
                    if (At(0) == '\0')
                    {
                        return 0;
                    }
                    if (At(0) == '*' && At(1) == '/')
                    {
                        idx += 2;
                        break; // Loop.
                    }
                    idx++;
                }
            }
            else
            {
                switch (At(0))
                {
                    case ' ':
                    case '\t':
                    case '\r':
                    case '\n':
                        idx++;
                        break; // Switch.
                    default:
                        return idx;
                }
            }
        }
    }

    /// <summary>Godot's <c>get_shader_type</c>: the type after the first <c>shader_type</c>, or "".</summary>
    internal static string GetShaderType(string code)
    {
        var readingType = false;

        var curIdentifier = new StringBuilder();

        for (var i = GetFirstIdentPos(code); i < code.Length; i++)
        {
            if (code[i] == ';')
            {
                break;
            }
            else if (code[i] <= 32)
            {
                if (curIdentifier.Length > 0)
                {
                    if (!readingType)
                    {
                        if (curIdentifier.ToString() != "shader_type")
                        {
                            return "";
                        }

                        readingType = true;
                        curIdentifier.Clear();
                    }
                    else
                    {
                        return curIdentifier.ToString();
                    }
                }
            }
            else
            {
                curIdentifier.Append(code[i]);
            }
        }

        if (readingType)
        {
            return curIdentifier.ToString();
        }

        return "";
    }
}
