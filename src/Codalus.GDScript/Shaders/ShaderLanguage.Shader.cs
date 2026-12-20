// Ported from Godot Engine's servers/rendering/shader_language.cpp, tag 4.8-stable (_parse_shader,
// _find_last_flow_op_in_op, _find_last_flow_op_in_block, _parse_shader_mode, _check_warning_accums, clear, compile and
// the constructor).
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// Where Godot asks the engine, the port answers as Godot's editor does on the Forward+ renderer: global uniforms are
// checked only when a GlobalShaderUniformGetTypeFunc is given (Godot's editor always has the project's list),
// 'hint_normal_roughness_texture' is allowed (RenderingMethod is "forward_plus"), and the varying limit is 31
// (Godot's fallback when no renderer is running; RenderingDevice's limit depends on the GPU). The uniform buffer size
// warning (DEVICE_LIMIT_EXCEEDED) isn't reported, as it depends on the GPU.

namespace Codalus.GDScript.Shaders;

internal sealed partial class ShaderLanguage
{
    /// <summary>Godot's <c>ShaderLanguage::ShaderCompileInfo</c>.</summary>
    internal sealed class ShaderCompileInfo
    {
        public IReadOnlyDictionary<string, FunctionInfo> Functions = new Dictionary<string, FunctionInfo>(StringComparer.Ordinal);
        public IReadOnlyList<ModeInfo> RenderModes = [];
        public IReadOnlyList<ModeInfo> StencilModes = [];
        public VaryingFunctionNames VaryingFunctionNames = new();
        public IReadOnlySet<string> ShaderTypes = new HashSet<string>(StringComparer.Ordinal);
        public GlobalShaderUniformGetTypeFunc? GlobalShaderUniformTypeFunc;
        public bool IsInclude;
        public uint BaseVaryingIndex;
    }

    /// <summary>Godot's <c>OS::get_current_rendering_method()</c>.</summary>
    public string RenderingMethod { get; set; } = "forward_plus";

    /// <summary>Godot's <c>RenderingUtilities::get_maximum_shader_varyings()</c>; 31 is Godot's own fallback.</summary>
    public uint MaxShaderVaryings { get; set; } = 31;

    public ShaderLanguage()
    {
        _completionClass = SubClassTag.Global;

        _warningsCheckMap[ShaderWarning.Code.UnusedConstant] = _usedConstants;
        _warningsCheckMap[ShaderWarning.Code.UnusedFunction] = _usedFunctions;
        _warningsCheckMap[ShaderWarning.Code.UnusedStruct] = _usedStructs;
        _warningsCheckMap[ShaderWarning.Code.UnusedUniform] = _usedUniforms;
        _warningsCheckMap[ShaderWarning.Code.UnusedVarying] = _usedVaryings;

        _warningsCheckMap2[ShaderWarning.Code.UnusedLocalVariable] = _usedLocalVars;
    }

    /// <summary>The syntax tree of the last compile, as far as it got.</summary>
    public ShaderNode? ShaderTree => _shader;

    public string ErrorText => _errorStr;

    public int ErrorLine => _errorLine;

    /// <summary>The span, in the compiled code, of the token the error is about (-1 when there's none).</summary>
    public int ErrorStart => _errorStart;

    public int ErrorEnd => _errorEnd;

    public bool HasError => _errorSet;

    /// <summary>The include stack at the error: the first entry is the main file, the last the one with the error.</summary>
    public IReadOnlyList<FilePosition> IncludePositions => _includePositions;

    public IReadOnlyList<ShaderWarning> Warnings => _warnings;

    public bool WarningCheckingEnabled
    {
        get => _checkWarnings;
        set => _checkWarnings = value;
    }

    public uint WarningFlags
    {
        get => _warningFlags;
        set => _warningFlags = value;
    }

    private void Clear()
    {
        _currentFunction = "";
        _lastName = "";
        _lastType = IdentifierType.Max;
        _currentUniformGroupName = "";
        _currentUniformHint = UniformHint.None;
        _currentUniformFilter = TextureFilter.Default;
        _currentUniformRepeat = TextureRepeat.Default;
        _currentUniformInstanceIndexDefined = false;
        _currentPropertyUsage = PropertyUsageDefault;

        _completionType = CompletionType.None;
        _completionBlock = null;
        _completionFunction = "";
        _completionClass = SubClassTag.Global;
        _completionStruct = "";
        _completionBase = DataType.Void;
        _completionBaseArray = false;

        _includePositions.Clear();
        _includePositions.Add(new FilePosition { File = "", Line = 0 });

        _includeMarkersHandled.Clear();
        _callsInfo.Clear();
        _functionOverloadCount.Clear();

        _keywordCompletionContext = CfUnspecified;
        _usedConstants.Clear();
        _usedVaryings.Clear();
        _usedUniforms.Clear();
        _usedFunctions.Clear();
        _usedStructs.Clear();
        _usedLocalVars.Clear();
        _warnings.Clear();
        _symbolRefs.Clear();

        _errorLine = 0;
        _tkLine = 1;
        _charIdx = 0;
        _errorSet = false;
        _errorStr = "";
        _errorStart = -1;
        _errorEnd = -1;
        _lastTokenStart = -1;
        _lastTokenEnd = -1;
        _isConstDecl = false;
        _shader = null;
        _stages = null;
    }

    private void CheckWarningAccums()
    {
        foreach (var e in _warningsCheckMap2)
        {
            foreach (var t in e.Value)
            {
                foreach (var u in t.Value)
                {
                    if (!u.Value.Used)
                    {
                        AddWarning(e.Key, u.Value.DeclLine, u.Key, u.Value.Start, u.Value.End);
                    }
                }
            }
        }
        foreach (var e in _warningsCheckMap)
        {
            foreach (var u in e.Value)
            {
                if (!u.Value.Used)
                {
                    AddWarning(e.Key, u.Value.DeclLine, u.Key, u.Value.Start, u.Value.End);
                }
            }
        }
    }

    public GodotError Compile(string code, ShaderCompileInfo info)
    {
        Clear();
        _isShaderInc = info.IsInclude;

        _code = code;
        _globalShaderUniformGetTypeFunc = info.GlobalShaderUniformTypeFunc;

        _varyingFunctionNames = info.VaryingFunctionNames;
        _baseVaryingIndex = info.BaseVaryingIndex;

        _shader = new ShaderNode();
        var err = ParseShader(info.Functions, info.RenderModes, info.StencilModes, info.ShaderTypes);

        if (_checkWarnings)
        {
            CheckWarningAccums();
        }

        if (RecordSymbols)
        {
            RecordDeclarations();
        }

        return err;
    }

    private GodotError FindLastFlowOpInOp(ControlFlowNode flow, FlowOperation op)
    {
        for (var i = flow.Blocks.Count - 1; i >= 0; i--)
        {
            if (FindLastFlowOpInBlock(flow.Blocks[i], op) == GodotError.Ok)
            {
                return GodotError.Ok;
            }
        }
        return GodotError.Failed;
    }

    private GodotError FindLastFlowOpInBlock(BlockNode block, FlowOperation op)
    {
        for (var i = block.Statements.Count - 1; i >= 0; i--)
        {
            var statement = block.Statements[i];
            if (statement.Type == NodeType.ControlFlow)
            {
                var flow = (ControlFlowNode)statement;
                if (flow.FlowOp == op)
                {
                    return GodotError.Ok;
                }
                else if (FindLastFlowOpInOp(flow, op) == GodotError.Ok)
                {
                    return GodotError.Ok;
                }
            }
            else if (statement.Type == NodeType.Block)
            {
                if (FindLastFlowOpInBlock((BlockNode)statement, op) == GodotError.Ok)
                {
                    return GodotError.Ok;
                }
            }
        }

        return GodotError.Failed;
    }

    private bool ModeMatches(bool isStencil, IReadOnlyList<ModeInfo> modes, string smode, Dictionary<string, string> definedModes, out bool failed)
    {
        failed = false;
        foreach (var info in modes)
        {
            var name = info.Name;

            if (smode.StartsWith(name, StringComparison.Ordinal))
            {
                if (info.Options.Length > 0)
                {
                    var option = smode.Length > name.Length ? smode[(name.Length + 1)..] : "";
                    if (Array.IndexOf(info.Options, option) >= 0)
                    {
                        if (definedModes.TryGetValue(name, out var defined))
                        {
                            if (isStencil)
                            {
                                SetError(Vformat("Redefinition of stencil mode: '%s'. The '%s' mode has already been set to '%s'.", smode, name, defined));
                            }
                            else
                            {
                                SetError(Vformat("Redefinition of render mode: '%s'. The '%s' mode has already been set to '%s'.", smode, name, defined));
                            }
                            failed = true;
                            return false;
                        }
                        definedModes[name] = smode;
                        return true;
                    }
                }
                else
                {
                    return true;
                }
            }
        }
        return false;
    }

    private GodotError ParseShaderMode(bool isStencil, IReadOnlyList<ModeInfo> modes, Dictionary<string, string> definedModes)
    {
        GetCompletableIdentifier(null, isStencil ? CompletionType.StencilMode : CompletionType.RenderMode, out var mode);

        if (mode.Length == 0)
        {
            SetError(isStencil ? "Expected an identifier for stencil mode." : "Expected an identifier for render mode.");
            return GodotError.ParseError;
        }

        var smode = mode;

        var currentModes = isStencil ? Shader.StencilModes : Shader.RenderModes;

        if (currentModes.Contains(mode))
        {
            SetError(Vformat(isStencil ? "Duplicated stencil mode: '%s'." : "Duplicated render mode: '%s'.", smode));
            return GodotError.ParseError;
        }

        var found = false;

        if (_isShaderInc)
        {
            for (var i = 0; i < (int)ShaderMode.Max; i++)
            {
                var shaderModes = isStencil ? ShaderTypes.Singleton.GetStencilModes((ShaderMode)i) : ShaderTypes.Singleton.GetModes((ShaderMode)i);
                if (ModeMatches(isStencil, shaderModes, smode, definedModes, out var failed))
                {
                    found = true;
                }
                if (failed)
                {
                    return GodotError.ParseError;
                }
            }
        }
        else
        {
            found = ModeMatches(isStencil, modes, smode, definedModes, out var failed);
            if (failed)
            {
                return GodotError.ParseError;
            }
        }

        if (!found)
        {
            SetError(Vformat(isStencil ? "Invalid stencil mode: '%s'." : "Invalid render mode: '%s'.", smode));
            return GodotError.ParseError;
        }

        currentModes.Add(mode);

        return GodotError.Ok;
    }

    private static FunctionInfo CopyFunctionInfo(FunctionInfo source)
    {
        var copy = new FunctionInfo { CanDiscard = source.CanDiscard, MainFunction = source.MainFunction };
        foreach (var e in source.BuiltIns)
        {
            copy.BuiltIns[e.Key] = e.Value;
        }
        foreach (var e in source.StageFunctions)
        {
            copy.StageFunctions[e.Key] = e.Value;
        }
        return copy;
    }

    private static readonly TokenType[] s_arrayUniformHints =
    [
        TokenType.HintSourceColor, TokenType.HintColorConversionDisabled, TokenType.RepeatDisable, TokenType.RepeatEnable,
        TokenType.FilterLinear, TokenType.FilterLinearMipmap, TokenType.FilterLinearMipmapAnisotropic,
        TokenType.FilterNearest, TokenType.FilterNearestMipmap, TokenType.FilterNearestMipmapAnisotropic,
        TokenType.HintNoStorage, TokenType.HintNoEditor,
    ];

    private GodotError ParseShader(IReadOnlyDictionary<string, FunctionInfo> functions, IReadOnlyList<ModeInfo> renderModes, IReadOnlyList<ModeInfo> stencilModes, IReadOnlySet<string> shaderTypes)
    {
        Token tk;
        TkPos prevPos;

        if (!_isShaderInc)
        {
            _keywordCompletionContext = CfShaderType;
            tk = GetToken();

            if (tk.Type != TokenType.ShaderType)
            {
                SetError(Vformat("Expected '%s' at the beginning of shader. Valid types are: %s.", "shader_type", GetShaderTypeList(shaderTypes)));
                return GodotError.ParseError;
            }
            _keywordCompletionContext = CfUnspecified;

            GetCompletableIdentifier(null, CompletionType.ShaderType, out _shaderTypeIdentifier);
            if (_shaderTypeIdentifier.Length == 0)
            {
                SetError(Vformat("Expected an identifier after '%s', indicating the type of shader. Valid types are: %s.", "shader_type", GetShaderTypeList(shaderTypes)));
                return GodotError.ParseError;
            }
            if (!shaderTypes.Contains(_shaderTypeIdentifier))
            {
                SetError(Vformat("Invalid shader type. Valid types are: %s", GetShaderTypeList(shaderTypes)));
                return GodotError.ParseError;
            }
            prevPos = GetTkpos();
            tk = GetToken();

            if (tk.Type != TokenType.Semicolon)
            {
                SetTkpos(prevPos);
                SetExpectedAfterError(";", "shader_type " + _shaderTypeIdentifier);
                return GodotError.ParseError;
            }
        }
        else
        {
            _shaderTypeIdentifier = "";
        }

        _keywordCompletionContext = CfGlobalSpace;
        tk = GetToken();

        var textureUniforms = 0;
        var textureBinding = 0;
        var uniforms = 0;
        var instanceIndex = 0;
        var propIndex = 0;
        var uniformScope = UniformScope.Local;

        _stages = functions;

        _isDiscardSupported = _shaderTypeIdentifier is "canvas_item" or "spatial" or "";
        _isSupportedFragOnlyFuncs = _isDiscardSupported || _shaderTypeIdentifier is "sky" or "";

        var constants = functions.TryGetValue("constants", out var constantsInfo) ? constantsInfo : new FunctionInfo();

        var definedRenderModes = new Dictionary<string, string>(StringComparer.Ordinal);
        var definedStencilModes = new Dictionary<string, string>(StringComparer.Ordinal);

        while (tk.Type != TokenType.Eof)
        {
            switch (tk.Type)
            {
                case TokenType.RenderMode:
                {
                    _keywordCompletionContext = CfUnspecified;
                    while (true)
                    {
                        var err = ParseShaderMode(false, renderModes, definedRenderModes);
                        if (err != GodotError.Ok)
                        {
                            return err;
                        }

                        tk = GetToken();

                        if (tk.Type == TokenType.Comma)
                        {
                            // All good, do nothing.
                        }
                        else if (tk.Type == TokenType.Semicolon)
                        {
                            break; // Done.
                        }
                        else
                        {
                            SetError(Vformat("Unexpected token: '%s'.", GetTokenText(tk)));
                            return GodotError.ParseError;
                        }
                    }
                    _keywordCompletionContext = CfGlobalSpace;
                    break;
                }
                case TokenType.StencilMode:
                {
                    _keywordCompletionContext = CfUnspecified;
                    while (true)
                    {
                        var pos = GetTkpos();
                        tk = GetToken();

                        if (tk.IsIntegerConstant())
                        {
                            var referenceValue = unchecked((int)(long)tk.Constant);

                            if (Shader.StencilReference != -1)
                            {
                                SetError(Vformat("Duplicated stencil mode reference value: '%s'.", referenceValue));
                                return GodotError.ParseError;
                            }

                            if (referenceValue < 0)
                            {
                                SetError(Vformat("Stencil mode reference value cannot be negative: '%s'.", referenceValue));
                                return GodotError.ParseError;
                            }

                            if (referenceValue > 255)
                            {
                                SetError(Vformat("Stencil mode reference value cannot be greater than 255: '%s'.", referenceValue));
                                return GodotError.ParseError;
                            }

                            Shader.StencilReference = referenceValue;
                        }
                        else
                        {
                            SetTkpos(pos);

                            var err = ParseShaderMode(true, stencilModes, definedStencilModes);
                            if (err != GodotError.Ok)
                            {
                                return err;
                            }
                        }

                        tk = GetToken();

                        if (tk.Type == TokenType.Comma)
                        {
                            // All good, do nothing.
                        }
                        else if (tk.Type == TokenType.Semicolon)
                        {
                            break; // Done.
                        }
                        else
                        {
                            SetError(Vformat("Unexpected token: '%s'.", GetTokenText(tk)));
                            return GodotError.ParseError;
                        }
                    }
                    _keywordCompletionContext = CfGlobalSpace;
                    break;
                }
                case TokenType.Struct:
                {
                    var err = ParseStruct(constants);
                    if (err != GodotError.Ok)
                    {
                        return err;
                    }
                    break;
                }
                case TokenType.Global:
                case TokenType.Instance:
                case TokenType.Uniform:
                case TokenType.Varying:
                {
                    if (tk.Type == TokenType.Global)
                    {
                        _keywordCompletionContext = CfUniformKeyword;
                        if (LookupNext(out var next))
                        {
                            if (next.Type == TokenType.Uniform)
                            {
                                _keywordCompletionContext ^= CfUniformKeyword;
                            }
                        }
                        tk = GetToken();
                        if (tk.Type != TokenType.Uniform)
                        {
                            SetExpectedAfterError("uniform", "global");
                            return GodotError.ParseError;
                        }
                        uniformScope = UniformScope.Global;
                    }
                    if (tk.Type == TokenType.Instance)
                    {
                        _keywordCompletionContext = CfUniformKeyword;
                        if (LookupNext(out var next))
                        {
                            if (next.Type == TokenType.Uniform)
                            {
                                _keywordCompletionContext ^= CfUniformKeyword;
                            }
                        }
                        if (_shaderTypeIdentifier.Length > 0 && _shaderTypeIdentifier != "spatial" && _shaderTypeIdentifier != "canvas_item")
                        {
                            SetError(Vformat("Uniform instances are not yet implemented for '%s' shaders.", _shaderTypeIdentifier));
                            return GodotError.ParseError;
                        }
                        if (uniformScope == UniformScope.Local)
                        {
                            tk = GetToken();
                            if (tk.Type != TokenType.Uniform)
                            {
                                SetExpectedAfterError("uniform", "instance");
                                return GodotError.ParseError;
                            }
                            uniformScope = UniformScope.Instance;
                        }
                    }

                    var err = ParseUniformOrVarying(functions, constants, ref tk, ref uniformScope, ref textureUniforms, ref textureBinding, ref uniforms, ref instanceIndex, ref propIndex);
                    if (err != GodotError.Ok)
                    {
                        return err;
                    }
                    break;
                }
                case TokenType.UniformGroup:
                {
                    tk = GetToken();
                    if (tk.Type == TokenType.Identifier)
                    {
                        _currentUniformGroupName = tk.Text;

                        tk = GetToken();
                        while (tk.Type == TokenType.Period)
                        {
                            tk = GetToken();

                            if (tk.Type == TokenType.Identifier)
                            {
                                _currentUniformGroupName += "/" + tk.Text;
                            }
                            else
                            {
                                SetError("Expected an uniform subgroup identifier.");
                                return GodotError.ParseError;
                            }

                            tk = GetToken();
                        }

                        if (tk.Type != TokenType.Semicolon)
                        {
                            SetExpectedError(";", ".");
                            return GodotError.ParseError;
                        }
                    }
                    else
                    {
                        if (tk.Type != TokenType.Semicolon)
                        {
                            if (_currentUniformGroupName.Length == 0)
                            {
                                SetError("Expected an uniform group identifier.");
                            }
                            else
                            {
                                SetError("Expected an uniform group identifier or `;`.");
                            }
                            return GodotError.ParseError;
                        }
                        else if (_currentUniformGroupName.Length == 0)
                        {
                            SetError("Group needs to be opened before.");
                            return GodotError.ParseError;
                        }
                        else
                        {
                            _currentUniformGroupName = "";
                        }
                    }
                    break;
                }
                case TokenType.ShaderType:
                {
                    SetError("Shader type is already defined.");
                    return GodotError.ParseError;
                }
                default:
                {
                    var err = ParseConstantOrFunction(functions, constants, ref tk);
                    if (err != GodotError.Ok)
                    {
                        return err;
                    }
                    break;
                }
            }

            tk = GetToken();
        }

        var varyingIndex = _baseVaryingIndex;
        var maxVaryings = MaxShaderVaryings;

        foreach (var kv in Shader.Varyings)
        {
            if (kv.Value.Stage != VaryingStage.Fragment && kv.Value.Type > DataType.Bvec4 && kv.Value.Type < DataType.Float && kv.Value.Interpolation != DataInterpolation.Flat)
            {
                SetTkpos(kv.Value.Tkpos);
                SetError(Vformat("Varying with integer data type must be declared with `%s` interpolation qualifier.", "flat"));
                return GodotError.ParseError;
            }

            if (varyingIndex + kv.Value.GetSize() > maxVaryings)
            {
                SetTkpos(kv.Value.Tkpos);
                SetError(Vformat("Too many varyings used in shader (%d used, maximum supported is %d).", varyingIndex + kv.Value.GetSize(), maxVaryings));
                return GodotError.ParseError;
            }

            varyingIndex += kv.Value.GetSize();
        }

        return GodotError.Ok;
    }

    private GodotError ParseStruct(FunctionInfo constants)
    {
        var st = new ShaderStruct();
        _keywordCompletionContext = CfUnspecified;
        var tk = GetToken();
        if (tk.Type == TokenType.Identifier)
        {
            st.Name = tk.Text;
            st.Line = _tkLine;
            st.Start = tk.Start;
            st.End = tk.End;
            if (Shader.Functions.ContainsKey(st.Name) || Shader.Constants.ContainsKey(st.Name) || Shader.Structs.ContainsKey(st.Name))
            {
                SetRedefinitionError(st.Name);
                return GodotError.ParseError;
            }
            tk = GetToken();
            if (tk.Type != TokenType.CurlyBracketOpen)
            {
                SetExpectedError("{");
                return GodotError.ParseError;
            }
        }
        else
        {
            SetError("Expected a struct identifier.");
            return GodotError.ParseError;
        }

        var stNode = new StructNode { Start = st.Start };
        st.ShaderStructNode = stNode;

        var memberCount = 0;
        var memberNames = new HashSet<string>(StringComparer.Ordinal);

        while (true)
        {
            // Variables list.
            _keywordCompletionContext = CfDatatype | CfPrecisionModifier;

            tk = GetToken();
            if (tk.Type == TokenType.CurlyBracketClose)
            {
                break;
            }
            var structName = "";
            var structDt = false;
            var precision = DataPrecision.Default;

            if (tk.Type == TokenType.Struct)
            {
                SetError("Nested structs are not allowed.");
                return GodotError.ParseError;
            }

            if (IsTokenPrecision(tk.Type))
            {
                precision = GetTokenPrecision(tk.Type);
                tk = GetToken();
                _keywordCompletionContext ^= CfPrecisionModifier;
            }

            RecordStructType(tk);
            if (Shader.Structs.ContainsKey(tk.Text))
            {
                structName = tk.Text;
                if (_checkWarnings && HasWarning(ShaderWarning.UnusedStructFlag) && _usedStructs.TryGetValue(structName, out var structUsage))
                {
                    structUsage.Used = true;
                }
                structDt = true;
            }

            if (!IsTokenDatatype(tk.Type) && !structDt)
            {
                SetError("Expected data type.");
                return GodotError.ParseError;
            }
            else
            {
                var type = structDt ? DataType.Struct : GetTokenDatatype(tk.Type);

                if (precision != DataPrecision.Default && ValidatePrecision(type, precision) != GodotError.Ok)
                {
                    return GodotError.ParseError;
                }

                if (type == DataType.Void || IsSamplerType(type))
                {
                    SetError(Vformat("A '%s' data type is not allowed here.", GetDatatypeName(type)));
                    return GodotError.ParseError;
                }
                _keywordCompletionContext = CfUnspecified;

                var first = true;
                var fixedArraySize = false;
                var arraySize = 0;

                do
                {
                    tk = GetToken();

                    if (first)
                    {
                        first = false;

                        if (tk.Type != TokenType.Identifier && tk.Type != TokenType.BracketOpen)
                        {
                            SetError("Expected an identifier or '['.");
                            return GodotError.ParseError;
                        }

                        if (tk.Type == TokenType.BracketOpen)
                        {
                            var unused = false;
                            var err = ParseArraySize(null, constants, true, out _, ref arraySize, ref unused);
                            if (err != GodotError.Ok)
                            {
                                return err;
                            }
                            fixedArraySize = true;
                            tk = GetToken();
                        }
                    }

                    if (tk.Type != TokenType.Identifier)
                    {
                        SetError("Expected an identifier.");
                        return GodotError.ParseError;
                    }

                    var member = new MemberNode
                    {
                        Precision = precision,
                        Datatype = type,
                        StructName = structName,
                        Name = tk.Text,
                        ArraySize = arraySize,
                        Start = tk.Start,
                        End = tk.End,
                    };

                    if (!memberNames.Add(member.Name))
                    {
                        SetRedefinitionError(member.Name);
                        return GodotError.ParseError;
                    }
                    tk = GetToken();

                    if (tk.Type == TokenType.BracketOpen)
                    {
                        var unused = false;
                        var err = ParseArraySize(null, constants, true, out _, ref member.ArraySize, ref unused);
                        if (err != GodotError.Ok)
                        {
                            return err;
                        }
                        tk = GetToken();
                    }

                    if (!fixedArraySize)
                    {
                        arraySize = 0;
                    }

                    if (tk.Type != TokenType.Semicolon && tk.Type != TokenType.Comma)
                    {
                        SetExpectedError(",", ";");
                        return GodotError.ParseError;
                    }

                    stNode.Members.Add(member);
                    memberCount++;
                }
                while (tk.Type == TokenType.Comma); // Another member.
            }
        }
        if (memberCount == 0)
        {
            SetError("Empty structs are not allowed.");
            return GodotError.ParseError;
        }
        _keywordCompletionContext = CfUnspecified;

        tk = GetToken();
        if (tk.Type != TokenType.Semicolon)
        {
            SetExpectedError(";");
            return GodotError.ParseError;
        }
        _keywordCompletionContext = CfGlobalSpace;

        stNode.End = tk.End;
        Shader.Structs[st.Name] = st;
        Shader.Vstructs.Add(st); // Struct's order is important!
        if (_checkWarnings && HasWarning(ShaderWarning.UnusedStructFlag))
        {
            _usedStructs[st.Name] = new Usage(_tkLine) { Start = st.Start, End = st.End };
        }
        return GodotError.Ok;
    }

    private GodotError ParseUniformOrVarying(IReadOnlyDictionary<string, FunctionInfo> functions, FunctionInfo constants, ref Token tk, ref UniformScope uniformScope,
        ref int textureUniforms, ref int textureBinding, ref int uniforms, ref int instanceIndex, ref int propIndex)
    {
        var isUniform = tk.Type == TokenType.Uniform;
        _keywordCompletionContext = CfUnspecified;
        if (!isUniform)
        {
            if (_shaderTypeIdentifier is "particles" or "sky" or "fog")
            {
                SetError(Vformat("Varyings cannot be used in '%s' shaders.", _shaderTypeIdentifier));
                return GodotError.ParseError;
            }
        }
        var precision = DataPrecision.Default;
        var interpolation = DataInterpolation.Default;
        var arraySize = 0;

        tk = GetToken();
        var tempError = false;
        uint datatypeFlag;

        if (!isUniform)
        {
            datatypeFlag = CfVaryingType;
            _keywordCompletionContext = CfInterpolationQualifier | CfPrecisionModifier | datatypeFlag;

            if (LookupNext(out var next))
            {
                if (IsTokenInterpolation(next.Type))
                {
                    _keywordCompletionContext ^= CfInterpolationQualifier | datatypeFlag;
                }
                else if (IsTokenPrecision(next.Type))
                {
                    _keywordCompletionContext ^= CfPrecisionModifier | datatypeFlag;
                }
                else if (IsTokenDatatype(next.Type))
                {
                    _keywordCompletionContext ^= datatypeFlag;
                }
            }
        }
        else
        {
            datatypeFlag = CfUniformType;
            _keywordCompletionContext = CfPrecisionModifier | datatypeFlag;

            if (LookupNext(out var next))
            {
                if (IsTokenPrecision(next.Type))
                {
                    _keywordCompletionContext ^= CfPrecisionModifier | datatypeFlag;
                }
                else if (IsTokenDatatype(next.Type))
                {
                    _keywordCompletionContext ^= datatypeFlag;
                }
            }
        }

        if (IsTokenInterpolation(tk.Type))
        {
            if (isUniform)
            {
                SetError("Interpolation qualifiers are not supported for uniforms.");
                tempError = true;
            }
            interpolation = GetTokenInterpolation(tk.Type);
            tk = GetToken();
            if ((_keywordCompletionContext & CfInterpolationQualifier) != 0)
            {
                _keywordCompletionContext ^= CfInterpolationQualifier;
            }
            if (LookupNext(out var next))
            {
                if (IsTokenPrecision(next.Type))
                {
                    _keywordCompletionContext ^= CfPrecisionModifier;
                }
                else if (IsTokenDatatype(next.Type))
                {
                    _keywordCompletionContext ^= datatypeFlag;
                }
            }
            if (tempError)
            {
                return GodotError.ParseError;
            }
        }

        if (IsTokenPrecision(tk.Type))
        {
            precision = GetTokenPrecision(tk.Type);
            tk = GetToken();
            if ((_keywordCompletionContext & CfInterpolationQualifier) != 0)
            {
                _keywordCompletionContext ^= CfInterpolationQualifier;
            }
            if ((_keywordCompletionContext & CfPrecisionModifier) != 0)
            {
                _keywordCompletionContext ^= CfPrecisionModifier;
            }
            if (LookupNext(out var next))
            {
                if (IsTokenDatatype(next.Type))
                {
                    _keywordCompletionContext = CfUnspecified;
                }
            }
        }

        if (Shader.Structs.ContainsKey(tk.Text))
        {
            if (isUniform)
            {
                SetError(Vformat("The '%s' data type is not supported for uniforms.", "struct"));
                return GodotError.ParseError;
            }
            else
            {
                SetError(Vformat("The '%s' data type is not allowed here.", "struct"));
                return GodotError.ParseError;
            }
        }

        if (!IsTokenDatatype(tk.Type))
        {
            SetError("Expected data type.");
            return GodotError.ParseError;
        }

        var type = GetTokenDatatype(tk.Type);

        if (precision != DataPrecision.Default && ValidatePrecision(type, precision) != GodotError.Ok)
        {
            return GodotError.ParseError;
        }

        if (type == DataType.Void)
        {
            SetError(Vformat("The '%s' data type is not allowed here.", "void"));
            return GodotError.ParseError;
        }

        if (!isUniform && interpolation != DataInterpolation.Default && type < DataType.Int)
        {
            SetError(Vformat("Interpolation modifier '%s' cannot be used with boolean types.", GetInterpolationName(interpolation)));
            return GodotError.ParseError;
        }

        if (!isUniform && type > DataType.Mat4)
        {
            SetError("Invalid data type for varying.");
            return GodotError.ParseError;
        }

        _keywordCompletionContext = CfUnspecified;
        tk = GetToken();

        if (tk.Type != TokenType.Identifier && tk.Type != TokenType.BracketOpen)
        {
            SetError("Expected an identifier or '['.");
            return GodotError.ParseError;
        }

        if (tk.Type == TokenType.BracketOpen)
        {
            var unused = false;
            var err = ParseArraySize(null, constants, true, out _, ref arraySize, ref unused);
            if (err != GodotError.Ok)
            {
                return err;
            }
            tk = GetToken();
        }

        if (tk.Type != TokenType.Identifier)
        {
            SetError("Expected an identifier.");
            return GodotError.ParseError;
        }

        var prevPos = GetTkpos();
        var name = tk.Text;
        var nameLine = _tkLine;
        var nameStart = tk.Start;
        var nameEnd = tk.End;

        var probe = IdentifierResult.Create();
        if (FindIdentifier(null, false, constants, name, ref probe))
        {
            SetRedefinitionError(name);
            return GodotError.ParseError;
        }

        if (HasBuiltin(functions, name))
        {
            SetRedefinitionError(name);
            return GodotError.ParseError;
        }

        if (isUniform)
        {
            if (uniformScope == UniformScope.Global && _globalShaderUniformGetTypeFunc != null)
            {
                // Validate global uniform.
                var gvtype = _globalShaderUniformGetTypeFunc(name);
                if (gvtype == DataType.Max)
                {
                    SetError(Vformat("Global uniform '%s' does not exist. Create it in Project Settings.", name));
                    return GodotError.ParseError;
                }

                if (type != gvtype)
                {
                    SetError(Vformat("Global uniform '%s' must be of type '%s'.", name, GetDatatypeName(gvtype)));
                    return GodotError.ParseError;
                }
            }
            var uniform = new ShaderUniform
            {
                Type = type,
                Scope = uniformScope,
                Precision = precision,
                ArraySize = arraySize,
                Group = _currentUniformGroupName,
                Line = nameLine,
                Start = nameStart,
                End = nameEnd,
            };

            tk = GetToken();
            if (tk.Type == TokenType.BracketOpen)
            {
                var unused = false;
                var err = ParseArraySize(null, constants, true, out _, ref uniform.ArraySize, ref unused);
                if (err != GodotError.Ok)
                {
                    return err;
                }
                tk = GetToken();
            }

            if (IsSamplerType(type))
            {
                if (uniformScope == UniformScope.Instance)
                {
                    SetError(Vformat("The '%s' qualifier is not supported for sampler types.", "SCOPE_INSTANCE"));
                    return GodotError.ParseError;
                }
                uniform.TextureOrder = textureUniforms++;
                uniform.TextureBinding = textureBinding;
                if (uniform.ArraySize > 0)
                {
                    textureBinding += uniform.ArraySize;
                }
                else
                {
                    ++textureBinding;
                }
                uniform.Order = -1;
                uniform.PropOrder = propIndex++;
            }
            else
            {
                if (uniformScope == UniformScope.Instance && type is DataType.Mat2 or DataType.Mat3 or DataType.Mat4)
                {
                    SetError(Vformat("The '%s' qualifier is not supported for matrix types.", "SCOPE_INSTANCE"));
                    return GodotError.ParseError;
                }
                uniform.TextureOrder = -1;
                if (uniformScope != UniformScope.Instance)
                {
                    uniform.Order = uniforms++;
                    uniform.PropOrder = propIndex++;
                }
            }

            if (uniform.ArraySize > 0)
            {
                if (uniformScope == UniformScope.Global)
                {
                    SetError(Vformat("The '%s' qualifier is not supported for uniform arrays.", "SCOPE_GLOBAL"));
                    return GodotError.ParseError;
                }
                if (uniformScope == UniformScope.Instance)
                {
                    SetError(Vformat("The '%s' qualifier is not supported for uniform arrays.", "SCOPE_INSTANCE"));
                    return GodotError.ParseError;
                }
            }

            var customInstanceIndex = -1;

            if (tk.Type == TokenType.Colon)
            {
                _completionType = CompletionType.Hint;
                _completionBase = type;
                _completionBaseArray = uniform.ArraySize > 0;

                // Hint.
                do
                {
                    tk = GetToken();
                    _completionLine = tk.Line;

                    if (!IsTokenHint(tk.Type))
                    {
                        SetError("Expected valid type hint after ':'.");
                        return GodotError.ParseError;
                    }

                    if (uniform.ArraySize > 0)
                    {
                        if (Array.IndexOf(s_arrayUniformHints, tk.Type) < 0)
                        {
                            SetError("This hint is not supported for uniform arrays.");
                            return GodotError.ParseError;
                        }
                    }

                    var newHint = UniformHint.None;
                    var newFilter = TextureFilter.Default;
                    var newRepeat = TextureRepeat.Default;
                    uint unsetPropertyUsage = 0;

                    switch (tk.Type)
                    {
                        case TokenType.HintSourceColor:
                            if (type != DataType.Vec3 && type != DataType.Vec4 && !IsSamplerType(type))
                            {
                                SetError(Vformat("Source color hint is for '%s', '%s' or sampler types only.", "vec3", "vec4"));
                                return GodotError.ParseError;
                            }

                            if (IsSamplerType(type))
                            {
                                if (uniform.UseColor)
                                {
                                    SetError(Vformat("Duplicated hint: '%s'.", "source_color"));
                                    return GodotError.ParseError;
                                }
                                uniform.UseColor = true;
                            }
                            else
                            {
                                newHint = UniformHint.SourceColor;
                            }
                            break;
                        case TokenType.HintColorConversionDisabled:
                            if (type != DataType.Vec3 && type != DataType.Vec4)
                            {
                                SetError(Vformat("Source color conversion disabled hint is for '%s', '%s'.", "vec3", "vec4"));
                                return GodotError.ParseError;
                            }
                            if (uniform.Hint != UniformHint.SourceColor)
                            {
                                SetError(Vformat("Hint '%s' should be preceded by '%s'.", "color_conversion_disabled", "source_color"));
                                return GodotError.ParseError;
                            }
                            uniform.Hint = UniformHint.None;
                            newHint = UniformHint.ColorConversionDisabled;
                            break;
                        case TokenType.HintDefaultBlackTexture:
                            newHint = UniformHint.DefaultBlack;
                            break;
                        case TokenType.HintDefaultWhiteTexture:
                            newHint = UniformHint.DefaultWhite;
                            break;
                        case TokenType.HintDefaultTransparentTexture:
                            newHint = UniformHint.DefaultTransparent;
                            break;
                        case TokenType.HintNormalTexture:
                            newHint = UniformHint.Normal;
                            break;
                        case TokenType.HintRoughnessNormalTexture:
                            newHint = UniformHint.RoughnessNormal;
                            break;
                        case TokenType.HintRoughnessR:
                            newHint = UniformHint.RoughnessR;
                            break;
                        case TokenType.HintRoughnessG:
                            newHint = UniformHint.RoughnessG;
                            break;
                        case TokenType.HintRoughnessB:
                            newHint = UniformHint.RoughnessB;
                            break;
                        case TokenType.HintRoughnessA:
                            newHint = UniformHint.RoughnessA;
                            break;
                        case TokenType.HintRoughnessGray:
                            newHint = UniformHint.RoughnessGray;
                            break;
                        case TokenType.HintAnisotropyTexture:
                            newHint = UniformHint.Anisotropy;
                            break;
                        case TokenType.HintRange:
                        {
                            if (type != DataType.Float && type != DataType.Int)
                            {
                                SetError(Vformat("Range hint is for '%s' and '%s' only.", "float", "int"));
                                return GodotError.ParseError;
                            }

                            tk = GetToken();
                            if (tk.Type != TokenType.ParenthesisOpen)
                            {
                                SetExpectedAfterError("(", "hint_range");
                                return GodotError.ParseError;
                            }

                            if (!ParseNumericConstantExpression(constants, out uniform.HintRange[0]))
                            {
                                SetError("Expected a valid numeric expression.");
                                return GodotError.ParseError;
                            }

                            tk = GetToken();

                            if (tk.Type != TokenType.Comma)
                            {
                                SetExpectedError(",");
                                return GodotError.ParseError;
                            }

                            if (!ParseNumericConstantExpression(constants, out uniform.HintRange[1]))
                            {
                                SetError("Expected a valid numeric expression after ','.");
                                return GodotError.ParseError;
                            }

                            tk = GetToken();

                            if (tk.Type == TokenType.Comma)
                            {
                                if (!ParseNumericConstantExpression(constants, out uniform.HintRange[2]))
                                {
                                    SetError("Expected a valid numeric expression after ','.");
                                    return GodotError.ParseError;
                                }
                                tk = GetToken();
                            }
                            else
                            {
                                uniform.HintRange[2] = type == DataType.Int ? 1 : 0.001f;
                            }

                            if (tk.Type != TokenType.ParenthesisClose)
                            {
                                SetExpectedError(")");
                                return GodotError.ParseError;
                            }

                            newHint = UniformHint.Range;
                            break;
                        }
                        case TokenType.HintEnum:
                        {
                            if (type != DataType.Int)
                            {
                                SetError(Vformat("Enum hint is for '%s' only.", "int"));
                                return GodotError.ParseError;
                            }

                            tk = GetToken();
                            if (tk.Type != TokenType.ParenthesisOpen)
                            {
                                SetExpectedAfterError("(", "hint_enum");
                                return GodotError.ParseError;
                            }

                            while (true)
                            {
                                tk = GetToken();

                                if (tk.Type != TokenType.StringConstant)
                                {
                                    SetError("Expected a string constant.");
                                    return GodotError.ParseError;
                                }

                                uniform.HintEnumNames.Add(tk.Text);

                                tk = GetToken();

                                if (tk.Type == TokenType.ParenthesisClose)
                                {
                                    break;
                                }
                                else if (tk.Type != TokenType.Comma)
                                {
                                    SetError("Expected ',' or ')' after string constant.");
                                    return GodotError.ParseError;
                                }
                            }

                            newHint = UniformHint.Enum;
                            break;
                        }
                        case TokenType.HintNoStorage:
                            unsetPropertyUsage = PropertyUsageStorage;
                            break;
                        case TokenType.HintNoEditor:
                            unsetPropertyUsage = PropertyUsageEditor;
                            break;
                        case TokenType.HintInstanceIndex:
                        {
                            if (customInstanceIndex != -1)
                            {
                                SetError(Vformat("Can only specify '%s' once.", "instance_index"));
                                return GodotError.ParseError;
                            }

                            tk = GetToken();
                            if (tk.Type != TokenType.ParenthesisOpen)
                            {
                                SetExpectedAfterError("(", "instance_index");
                                return GodotError.ParseError;
                            }

                            tk = GetToken();

                            if (tk.Type == TokenType.OpSub)
                            {
                                SetError("The instance index can't be negative.");
                                return GodotError.ParseError;
                            }

                            if (!tk.IsIntegerConstant())
                            {
                                SetError("Expected an integer constant.");
                                return GodotError.ParseError;
                            }

                            customInstanceIndex = unchecked((int)(long)tk.Constant);
                            _currentUniformInstanceIndexDefined = true;

                            if (customInstanceIndex >= MaxInstanceUniformIndices)
                            {
                                SetError(Vformat("Allowed instance uniform indices must be within [0..%d] range.", MaxInstanceUniformIndices - 1));
                                return GodotError.ParseError;
                            }

                            tk = GetToken();

                            if (tk.Type != TokenType.ParenthesisClose)
                            {
                                SetExpectedError(")");
                                return GodotError.ParseError;
                            }
                            break;
                        }
                        case TokenType.HintScreenTexture:
                            newHint = UniformHint.ScreenTexture;
                            --textureUniforms;
                            --textureBinding;
                            if (_shaderTypeIdentifier.Length > 0 && !(_shaderTypeIdentifier is "spatial" or "canvas_item"))
                            {
                                SetError(Vformat("'hint_screen_texture' is not supported in '%s' shaders.", _shaderTypeIdentifier));
                                return GodotError.ParseError;
                            }
                            break;
                        case TokenType.HintNormalRoughnessTexture:
                            newHint = UniformHint.NormalRoughnessTexture;
                            --textureUniforms;
                            --textureBinding;
                            if (RenderingMethod != "forward_plus")
                            {
                                SetError("'hint_normal_roughness_texture' is only available when using the Forward+ renderer.");
                                return GodotError.ParseError;
                            }
                            if (_shaderTypeIdentifier.Length > 0 && _shaderTypeIdentifier != "spatial")
                            {
                                SetError(Vformat("'hint_normal_roughness_texture' is not supported in '%s' shaders.", _shaderTypeIdentifier));
                                return GodotError.ParseError;
                            }
                            break;
                        case TokenType.HintDepthTexture:
                            newHint = UniformHint.DepthTexture;
                            --textureUniforms;
                            --textureBinding;
                            if (_shaderTypeIdentifier.Length > 0 && _shaderTypeIdentifier != "spatial")
                            {
                                SetError(Vformat("'hint_depth_texture' is not supported in '%s' shaders.", _shaderTypeIdentifier));
                                return GodotError.ParseError;
                            }
                            break;
                        case TokenType.HintBlitSource0:
                        case TokenType.HintBlitSource1:
                        case TokenType.HintBlitSource2:
                        case TokenType.HintBlitSource3:
                            newHint = tk.Type switch
                            {
                                TokenType.HintBlitSource0 => UniformHint.BlitSource0,
                                TokenType.HintBlitSource1 => UniformHint.BlitSource1,
                                TokenType.HintBlitSource2 => UniformHint.BlitSource2,
                                _ => UniformHint.BlitSource3,
                            };
                            --textureUniforms;
                            --textureBinding;
                            if (_shaderTypeIdentifier.Length > 0 && _shaderTypeIdentifier != "texture_blit")
                            {
                                SetError(Vformat("'hint_blit_source' is not supported in '%s' shaders.", _shaderTypeIdentifier));
                                return GodotError.ParseError;
                            }
                            break;
                        case TokenType.FilterNearest:
                            newFilter = TextureFilter.Nearest;
                            break;
                        case TokenType.FilterLinear:
                            newFilter = TextureFilter.Linear;
                            break;
                        case TokenType.FilterNearestMipmap:
                            newFilter = TextureFilter.NearestMipmap;
                            break;
                        case TokenType.FilterLinearMipmap:
                            newFilter = TextureFilter.LinearMipmap;
                            break;
                        case TokenType.FilterNearestMipmapAnisotropic:
                            newFilter = TextureFilter.NearestMipmapAnisotropic;
                            break;
                        case TokenType.FilterLinearMipmapAnisotropic:
                            newFilter = TextureFilter.LinearMipmapAnisotropic;
                            break;
                        case TokenType.RepeatDisable:
                            newRepeat = TextureRepeat.Disable;
                            break;
                        case TokenType.RepeatEnable:
                            newRepeat = TextureRepeat.Enable;
                            break;
                        default:
                            break;
                    }

                    var isSamplerHint = newHint != UniformHint.None && newHint != UniformHint.SourceColor && newHint != UniformHint.ColorConversionDisabled && newHint != UniformHint.Range && newHint != UniformHint.Enum;
                    if ((newFilter != TextureFilter.Default || newRepeat != TextureRepeat.Default || isSamplerHint) && !IsSamplerType(type))
                    {
                        SetError("This hint is only for sampler types.");
                        return GodotError.ParseError;
                    }

                    if (newHint != UniformHint.None)
                    {
                        if (uniform.Hint != UniformHint.None)
                        {
                            if (uniform.Hint == newHint)
                            {
                                SetError(Vformat("Duplicated hint: '%s'.", GetUniformHintName(newHint)));
                            }
                            else
                            {
                                SetError(Vformat("Redefinition of hint: '%s'. The hint has already been set to '%s'.", GetUniformHintName(newHint), GetUniformHintName(uniform.Hint)));
                            }
                            return GodotError.ParseError;
                        }
                        else
                        {
                            uniform.Hint = newHint;
                            _currentUniformHint = newHint;
                        }
                    }

                    if (unsetPropertyUsage != 0)
                    {
                        if ((uniform.PropertyUsage & unsetPropertyUsage) == 0)
                        {
                            SetError(Vformat("Duplicated property usage flag '%s'.", GetUnsetPropertyUsageName(unsetPropertyUsage)));
                            return GodotError.ParseError;
                        }
                        else
                        {
                            uniform.PropertyUsage &= ~unsetPropertyUsage;
                            _currentPropertyUsage = uniform.PropertyUsage;
                        }
                    }

                    if (newFilter != TextureFilter.Default)
                    {
                        if (uniform.Filter != TextureFilter.Default)
                        {
                            if (uniform.Filter == newFilter)
                            {
                                SetError(Vformat("Duplicated filter mode: '%s'.", GetTextureFilterName(newFilter)));
                            }
                            else
                            {
                                SetError(Vformat("Redefinition of filter mode: '%s'. The filter mode has already been set to '%s'.", GetTextureFilterName(newFilter), GetTextureFilterName(uniform.Filter)));
                            }
                            return GodotError.ParseError;
                        }
                        else
                        {
                            uniform.Filter = newFilter;
                            _currentUniformFilter = newFilter;
                        }
                    }

                    if (newRepeat != TextureRepeat.Default)
                    {
                        if (uniform.Repeat != TextureRepeat.Default)
                        {
                            if (uniform.Repeat == newRepeat)
                            {
                                SetError(Vformat("Duplicated repeat mode: '%s'.", GetTextureRepeatName(newRepeat)));
                            }
                            else
                            {
                                SetError(Vformat("Redefinition of repeat mode: '%s'. The repeat mode has already been set to '%s'.", GetTextureRepeatName(newRepeat), GetTextureRepeatName(uniform.Repeat)));
                            }
                            return GodotError.ParseError;
                        }
                        else
                        {
                            uniform.Repeat = newRepeat;
                            _currentUniformRepeat = newRepeat;
                        }
                    }

                    tk = GetToken();
                }
                while (tk.Type == TokenType.Comma);
            }

            if (uniformScope == UniformScope.Instance)
            {
                if (customInstanceIndex >= 0)
                {
                    uniform.InstanceIndex = customInstanceIndex;
                }
                else
                {
                    uniform.InstanceIndex = instanceIndex++;
                    if (instanceIndex > MaxInstanceUniformIndices)
                    {
                        SetError(Vformat("Too many '%s' uniforms in shader, maximum supported is %d.", "instance", MaxInstanceUniformIndices));
                        return GodotError.ParseError;
                    }
                }
            }

            if (tk.Type == TokenType.OpAssign)
            {
                if (uniform.ArraySize > 0)
                {
                    SetError("Setting default values to uniform arrays is not supported.");
                    return GodotError.ParseError;
                }

                var expr = ParseAndReduceExpression(null, constants);
                if (expr == null)
                {
                    return GodotError.ParseError;
                }
                if (expr.Type != NodeType.Constant)
                {
                    SetError("Expected constant expression after '='.");
                    return GodotError.ParseError;
                }

                var cn = (ConstantNode)expr;

                var defaultValue = new Scalar[cn.Values.Count];

                if (!ConvertConstant(cn, uniform.Type, defaultValue))
                {
                    SetError(Vformat("Can't convert constant to '%s'.", GetDatatypeName(uniform.Type)));
                    return GodotError.ParseError;
                }
                uniform.DefaultValue = [.. defaultValue];
                tk = GetToken();
            }

            Shader.Uniforms[name] = uniform;
            if (_checkWarnings && HasWarning(ShaderWarning.UnusedUniformFlag))
            {
                _usedUniforms[name] = new Usage(_tkLine) { Start = nameStart, End = nameEnd };
            }

            // Reset scope for next uniform.
            uniformScope = UniformScope.Local;

            if (tk.Type != TokenType.Semicolon)
            {
                SetExpectedError(";");
                return GodotError.ParseError;
            }

            _keywordCompletionContext = CfGlobalSpace;
            _completionType = CompletionType.None;

            _currentUniformHint = UniformHint.None;
            _currentUniformFilter = TextureFilter.Default;
            _currentUniformRepeat = TextureRepeat.Default;
            _currentUniformInstanceIndexDefined = false;
            _currentPropertyUsage = PropertyUsageDefault;
        }
        else
        {
            // Varying.
            var varying = new ShaderVarying
            {
                Type = type,
                Precision = precision,
                Interpolation = interpolation,
                Tkpos = prevPos,
                ArraySize = arraySize,
                Line = nameLine,
                Start = nameStart,
                End = nameEnd,
            };

            tk = GetToken();
            if (tk.Type != TokenType.Semicolon && tk.Type != TokenType.BracketOpen)
            {
                if (arraySize == 0)
                {
                    SetExpectedError(";", "[");
                }
                else
                {
                    SetExpectedError(";");
                }
                return GodotError.ParseError;
            }

            if (tk.Type == TokenType.BracketOpen)
            {
                var unused = false;
                var err = ParseArraySize(null, constants, true, out _, ref varying.ArraySize, ref unused);
                if (err != GodotError.Ok)
                {
                    return err;
                }
                tk = GetToken();
            }

            Shader.Varyings[name] = varying;
            if (_checkWarnings && HasWarning(ShaderWarning.UnusedVaryingFlag))
            {
                _usedVaryings[name] = new Usage(_tkLine) { Start = nameStart, End = nameEnd };
            }
        }

        return GodotError.Ok;
    }

    private GodotError ParseConstantOrFunction(IReadOnlyDictionary<string, FunctionInfo> functions, FunctionInfo constants, ref Token tk)
    {
        // Function or constant variable.

        var isConstant = false;
        var isStruct = false;
        var structName = "";
        var precision = DataPrecision.Default;
        DataType type;
        var arraySize = 0;

        if (tk.Type == TokenType.Const)
        {
            isConstant = true;
            tk = GetToken();
        }

        if (IsTokenPrecision(tk.Type))
        {
            precision = GetTokenPrecision(tk.Type);
            tk = GetToken();
        }

        RecordStructType(tk);
        if (Shader.Structs.ContainsKey(tk.Text))
        {
            isStruct = true;
            structName = tk.Text;
        }
        else
        {
            if (LookupNext(out var next))
            {
                if (next.Type == TokenType.Uniform)
                {
                    _keywordCompletionContext = CfUniformQualifier;
                }
            }
            if (!IsTokenDatatype(tk.Type))
            {
                SetError("Expected constant, function, uniform or varying.");
                return GodotError.ParseError;
            }

            if (!IsTokenVariableDatatype(tk.Type))
            {
                if (isConstant)
                {
                    SetError("Invalid constant type (samplers are not allowed).");
                }
                else
                {
                    SetError("Invalid function type (samplers are not allowed).");
                }
                return GodotError.ParseError;
            }
        }

        type = isStruct ? DataType.Struct : GetTokenDatatype(tk.Type);

        if (precision != DataPrecision.Default && ValidatePrecision(type, precision) != GodotError.Ok)
        {
            return GodotError.ParseError;
        }

        var prevPos = GetTkpos();
        tk = GetToken();

        _keywordCompletionContext = CfUnspecified;

        var unknownSize = false;
        var fixedArraySize = false;

        if (tk.Type == TokenType.BracketOpen)
        {
            var err = ParseArraySize(null, constants, !isConstant, out _, ref arraySize, ref unknownSize);
            if (err != GodotError.Ok)
            {
                return err;
            }
            fixedArraySize = true;
            prevPos = GetTkpos();
        }

        SetTkpos(prevPos);

        GetCompletableIdentifier(null, CompletionType.MainFunction, out var name);
        var nameLine = _tkLine;
        var nameStart = _lastTokenStart;
        var nameEnd = _lastTokenEnd;

        if (name.Length == 0)
        {
            if (isConstant)
            {
                SetError("Expected an identifier or '[' after type.");
            }
            else
            {
                SetError("Expected a function name after type.");
            }
            return GodotError.ParseError;
        }

        var found = IdentifierResult.Create();
        if (Shader.Structs.ContainsKey(name) || (FindIdentifier(null, false, constants, name, ref found) && found.Type != IdentifierType.Function) || HasBuiltin(functions, name, !isConstant))
        {
            SetRedefinitionError(name);
            return GodotError.ParseError;
        }

        tk = GetToken();
        if (tk.Type != TokenType.ParenthesisOpen)
        {
            if (type == DataType.Void)
            {
                SetError("Expected '(' after function identifier.");
                return GodotError.ParseError;
            }

            // Variable.
            while (true)
            {
                var constant = new ShaderConstant
                {
                    Name = name,
                    Type = isStruct ? DataType.Struct : type,
                    StructName = structName,
                    Precision = precision,
                    Initializer = null,
                    ArraySize = arraySize,
                    Line = nameLine,
                    Start = nameStart,
                    End = nameEnd,
                };
                _isConstDecl = true;

                if (tk.Type == TokenType.BracketOpen)
                {
                    var err = ParseArraySize(null, constants, false, out _, ref constant.ArraySize, ref unknownSize);
                    if (err != GodotError.Ok)
                    {
                        return err;
                    }
                    tk = GetToken();
                }

                if (tk.Type == TokenType.OpAssign)
                {
                    if (!isConstant)
                    {
                        SetError(Vformat("Global non-constant variables are not supported. Expected '%s' keyword before constant definition.", "const"));
                        return GodotError.ParseError;
                    }

                    if (constant.ArraySize > 0 || unknownSize)
                    {
                        var fullDef = false;

                        var decl = new Declaration { Name = name, Size = (uint)constant.ArraySize, NameStart = nameStart, NameEnd = nameEnd };

                        tk = GetToken();

                        if (tk.Type != TokenType.CurlyBracketOpen)
                        {
                            if (unknownSize)
                            {
                                SetExpectedError("{");
                                return GodotError.ParseError;
                            }

                            fullDef = true;

                            var precision2 = DataPrecision.Default;
                            if (IsTokenPrecision(tk.Type))
                            {
                                precision2 = GetTokenPrecision(tk.Type);
                                tk = GetToken();
                                if (!IsTokenNonvoidDatatype(tk.Type))
                                {
                                    SetError("Expected data type after precision modifier.");
                                    return GodotError.ParseError;
                                }
                            }

                            var structName2 = "";
                            DataType type2;

                            if (Shader.Structs.ContainsKey(tk.Text))
                            {
                                type2 = DataType.Struct;
                                structName2 = tk.Text;
                            }
                            else
                            {
                                if (!IsTokenVariableDatatype(tk.Type))
                                {
                                    SetError("Invalid data type for the array.");
                                    return GodotError.ParseError;
                                }
                                type2 = GetTokenDatatype(tk.Type);
                            }

                            var arraySize2 = 0;
                            tk = GetToken();

                            if (tk.Type == TokenType.BracketOpen)
                            {
                                var isUnknownSize = false;
                                var err = ParseArraySize(null, constants, false, out _, ref arraySize2, ref isUnknownSize);
                                if (err != GodotError.Ok)
                                {
                                    return err;
                                }
                                if (isUnknownSize)
                                {
                                    arraySize2 = constant.ArraySize;
                                }
                                tk = GetToken();
                            }
                            else
                            {
                                SetExpectedError("[");
                                return GodotError.ParseError;
                            }

                            if (constant.Precision != precision2 || constant.Type != type2 || structName != structName2 || constant.ArraySize != arraySize2)
                            {
                                var from = "";
                                if (type2 == DataType.Struct)
                                {
                                    from += structName2;
                                }
                                else
                                {
                                    if (precision2 != DataPrecision.Default)
                                    {
                                        from += GetPrecisionName(precision2);
                                        from += " ";
                                    }
                                    from += GetDatatypeName(type2);
                                }
                                from += "[";
                                from += Itos(arraySize2);
                                from += "]'";

                                var to = "";
                                if (type == DataType.Struct)
                                {
                                    to += structName;
                                }
                                else
                                {
                                    if (precision != DataPrecision.Default)
                                    {
                                        to += GetPrecisionName(precision);
                                        to += " ";
                                    }
                                    to += GetDatatypeName(type);
                                }
                                to += "[";
                                to += Itos(constant.ArraySize);
                                to += "]'";

                                SetError(Vformat("Cannot convert from '%s' to '%s'.", from, to));
                                return GodotError.ParseError;
                            }
                        }

                        var curly = tk.Type == TokenType.CurlyBracketOpen;

                        if (unknownSize)
                        {
                            if (!curly)
                            {
                                SetExpectedError("{");
                                return GodotError.ParseError;
                            }
                        }
                        else
                        {
                            if (fullDef)
                            {
                                if (curly)
                                {
                                    SetExpectedError("(");
                                    return GodotError.ParseError;
                                }
                            }
                        }

                        if (tk.Type == TokenType.ParenthesisOpen || curly)
                        {
                            // Initialization.
                            while (true)
                            {
                                var n = ParseAndReduceExpression(null, constants);
                                if (n == null)
                                {
                                    return GodotError.ParseError;
                                }

                                if (n.Type == NodeType.Operator && ((OperatorNode)n).Op == Operator.Call)
                                {
                                    SetError("Expected constant expression.");
                                    return GodotError.ParseError;
                                }

                                if (!CompareDatatypes(constant.Type, structName, 0, n.GetDatatype(), n.GetDatatypeName(), 0, n))
                                {
                                    return GodotError.ParseError;
                                }

                                tk = GetToken();
                                if (tk.Type == TokenType.Comma)
                                {
                                    decl.Initializer.Add(n);
                                    continue;
                                }
                                else if (!curly && tk.Type == TokenType.ParenthesisClose)
                                {
                                    decl.Initializer.Add(n);
                                    break;
                                }
                                else if (curly && tk.Type == TokenType.CurlyBracketClose)
                                {
                                    decl.Initializer.Add(n);
                                    break;
                                }
                                else
                                {
                                    if (curly)
                                    {
                                        SetExpectedError("}", ",");
                                    }
                                    else
                                    {
                                        SetExpectedError(")", ",");
                                    }
                                    return GodotError.ParseError;
                                }
                            }
                            if (unknownSize)
                            {
                                decl.Size = (uint)decl.Initializer.Count;
                                constant.ArraySize = decl.Initializer.Count;
                            }
                            else if (decl.Initializer.Count != constant.ArraySize)
                            {
                                SetError(Vformat("Array size mismatch. Expected %d elements (found %d).", constant.ArraySize, decl.Initializer.Count));
                                return GodotError.ParseError;
                            }
                        }
                        else
                        {
                            SetExpectedError("(");
                            return GodotError.ParseError;
                        }

                        arraySize = constant.ArraySize;

                        var expr = new ConstantNode
                        {
                            Datatype = constant.Type,
                            StructName = constant.StructName,
                            ArraySize = constant.ArraySize,
                        };
                        expr.ArrayDeclarations.Add(decl);

                        constant.Initializer = expr;
                    }
                    else
                    {
                        if (constant.Type == DataType.Bool)
                        {
                            _keywordCompletionContext = CfBoolean;
                        }

                        // Variable created with assignment! Must parse an expression.
                        var expr = ParseAndReduceExpression(null, constants);
                        if (expr == null)
                        {
                            return GodotError.ParseError;
                        }
                        if (constant.Type == DataType.Bool)
                        {
                            _keywordCompletionContext = CfGlobalSpace;
                        }
                        if (expr.Type == NodeType.Operator && ((OperatorNode)expr).Op == Operator.Call)
                        {
                            var op = (OperatorNode)expr;
                            for (var i = 1; i < op.Arguments.Count; i++)
                            {
                                if (!CheckNodeConstness(op.Arguments[i]))
                                {
                                    SetError(Vformat("Expected constant expression for argument %d of function call after '='.", i - 1));
                                    return GodotError.ParseError;
                                }
                            }
                        }

                        constant.Initializer = expr;

                        if (!CompareDatatypes(type, structName, 0, expr.GetDatatype(), expr.GetDatatypeName(), expr.GetArraySize(), expr))
                        {
                            return GodotError.ParseError;
                        }
                    }
                    tk = GetToken();
                }
                else
                {
                    if (constant.ArraySize > 0 || unknownSize)
                    {
                        SetError("Expected array initialization.");
                        return GodotError.ParseError;
                    }
                    else
                    {
                        SetError("Expected initialization of constant.");
                        return GodotError.ParseError;
                    }
                }

                Shader.Constants[name] = constant;
                Shader.Vconstants.Add(constant);
                if (_checkWarnings && HasWarning(ShaderWarning.UnusedConstantFlag))
                {
                    _usedConstants[name] = new Usage(_tkLine) { Start = constant.Start, End = constant.End };
                }

                if (tk.Type == TokenType.Comma)
                {
                    tk = GetToken();
                    if (tk.Type != TokenType.Identifier)
                    {
                        SetError("Expected an identifier after type.");
                        return GodotError.ParseError;
                    }

                    name = tk.Text;
                    nameLine = _tkLine;
                    nameStart = tk.Start;
                    nameEnd = tk.End;
                    var existing = IdentifierResult.Create();
                    if (FindIdentifier(null, false, constants, name, ref existing))
                    {
                        SetRedefinitionError(name);
                        return GodotError.ParseError;
                    }

                    if (HasBuiltin(functions, name))
                    {
                        SetRedefinitionError(name);
                        return GodotError.ParseError;
                    }

                    tk = GetToken();

                    if (!fixedArraySize)
                    {
                        arraySize = 0;
                    }
                    unknownSize = false;
                }
                else if (tk.Type == TokenType.Semicolon)
                {
                    _isConstDecl = false;
                    break;
                }
                else
                {
                    SetExpectedError(",", ";");
                    return GodotError.ParseError;
                }
            }

            return GodotError.Ok;
        }

        if (isConstant)
        {
            SetError(Vformat("'%s' qualifier cannot be used with a function return type.", "const"));
            return GodotError.ParseError;
        }

        return ParseFunction(functions, constants, ref tk, name, nameLine, nameStart, nameEnd, type, structName, precision, arraySize);
    }

    private GodotError ParseFunction(IReadOnlyDictionary<string, FunctionInfo> functions, FunctionInfo constants, ref Token tk, string name, int nameLine, int nameStart, int nameEnd,
        DataType type, string structName, DataPrecision precision, int arraySize)
    {
        var builtins = functions.TryGetValue(name, out var stageInfo) ? CopyFunctionInfo(stageInfo) : new FunctionInfo();

        if (functions.TryGetValue("global", out var globalInfo))
        {
            // Adds global variables: 'TIME'
            foreach (var e in globalInfo.BuiltIns)
            {
                builtins.BuiltIns[e.Key] = e.Value;
            }
        }

        if (functions.TryGetValue("constants", out var constantsInfo))
        {
            // Adds global constants: 'PI', 'TAU', 'E'
            foreach (var e in constantsInfo.BuiltIns)
            {
                builtins.BuiltIns[e.Key] = e.Value;
            }
        }

        foreach (var vfunction in Shader.Vfunctions)
        {
            if (!vfunction.Callable && vfunction.Name == name)
            {
                SetRedefinitionError(name);
                return GodotError.ParseError;
            }
        }

        var function = new ShaderFunction
        {
            Callable = !functions.ContainsKey(name),
            Name = name,
            Rname = name,
        };

        var funcNode = new FunctionNode
        {
            Name = name,
            Rname = name,
            ReturnType = type,
            ReturnStructName = structName,
            ReturnPrecision = precision,
            ReturnArraySize = arraySize,
            Line = nameLine,
            NameStart = nameStart,
            NameEnd = nameEnd,
            Start = nameStart,
        };
        function.Function = funcNode;

        funcNode.CanDiscard = stageInfo != null ? stageInfo.CanDiscard : _isDiscardSupported; // Allow use it for custom functions (in supported shader types).

        if (!_functionOverloadCount.TryGetValue(name, out var overloadCount))
        {
            _functionOverloadCount[name] = 0;
        }
        else
        {
            _functionOverloadCount[name] = overloadCount + 1;
        }

        funcNode.Body = new BlockNode { ParentFunction = funcNode };

        tk = GetToken();

        while (true)
        {
            if (tk.Type == TokenType.ParenthesisClose)
            {
                break;
            }
            _keywordCompletionContext = CfConstKeyword | CfFuncDeclParamSpec | CfPrecisionModifier | CfFuncDeclParamType; // E.g. const in mediump float

            if (LookupNext(out var next))
            {
                if (next.Type == TokenType.Const)
                {
                    _keywordCompletionContext = CfUnspecified;
                }
                else if (IsTokenArgQual(next.Type))
                {
                    _keywordCompletionContext = CfConstKeyword;
                }
                else if (IsTokenPrecision(next.Type))
                {
                    _keywordCompletionContext = CfConstKeyword | CfFuncDeclParamSpec | CfFuncDeclParamType;
                }
                else if (IsTokenDatatype(next.Type))
                {
                    _keywordCompletionContext = CfConstKeyword | CfFuncDeclParamSpec | CfPrecisionModifier;
                }
            }

            var paramIsConst = false;
            if (tk.Type == TokenType.Const)
            {
                paramIsConst = true;
                tk = GetToken();

                if ((_keywordCompletionContext & CfConstKeyword) != 0)
                {
                    _keywordCompletionContext ^= CfConstKeyword;
                }

                if (LookupNext(out next))
                {
                    if (IsTokenArgQual(next.Type))
                    {
                        _keywordCompletionContext = CfUnspecified;
                    }
                    else if (IsTokenPrecision(next.Type))
                    {
                        _keywordCompletionContext = CfFuncDeclParamSpec | CfFuncDeclParamType;
                    }
                    else if (IsTokenDatatype(next.Type))
                    {
                        _keywordCompletionContext = CfFuncDeclParamSpec | CfPrecisionModifier;
                    }
                }
            }

            var paramQualifier = ArgumentQualifier.In;
            if (IsTokenArgQual(tk.Type))
            {
                var error = false;
                switch (tk.Type)
                {
                    case TokenType.ArgIn:
                        paramQualifier = ArgumentQualifier.In;
                        break;
                    case TokenType.ArgOut:
                        if (paramIsConst)
                        {
                            SetError(Vformat("The '%s' qualifier cannot be used within a function parameter declared with '%s'.", "out", "const"));
                            error = true;
                        }
                        paramQualifier = ArgumentQualifier.Out;
                        break;
                    case TokenType.ArgInout:
                        if (paramIsConst)
                        {
                            SetError(Vformat("The '%s' qualifier cannot be used within a function parameter declared with '%s'.", "inout", "const"));
                            error = true;
                        }
                        paramQualifier = ArgumentQualifier.Inout;
                        break;
                    default:
                        error = true;
                        break;
                }
                tk = GetToken();
                if ((_keywordCompletionContext & CfConstKeyword) != 0)
                {
                    _keywordCompletionContext ^= CfConstKeyword;
                }
                if ((_keywordCompletionContext & CfFuncDeclParamSpec) != 0)
                {
                    _keywordCompletionContext ^= CfFuncDeclParamSpec;
                }

                if (LookupNext(out next))
                {
                    if (IsTokenPrecision(next.Type))
                    {
                        _keywordCompletionContext = CfFuncDeclParamType;
                    }
                    else if (IsTokenDatatype(next.Type))
                    {
                        _keywordCompletionContext = CfPrecisionModifier;
                    }
                }
                if (error)
                {
                    return GodotError.ParseError;
                }
            }

            DataType paramType;
            var paramStructName = "";
            var paramPrecision = DataPrecision.Default;
            var argArraySize = 0;

            if (IsTokenPrecision(tk.Type))
            {
                paramPrecision = GetTokenPrecision(tk.Type);
                tk = GetToken();
                if ((_keywordCompletionContext & CfConstKeyword) != 0)
                {
                    _keywordCompletionContext ^= CfConstKeyword;
                }
                if ((_keywordCompletionContext & CfFuncDeclParamSpec) != 0)
                {
                    _keywordCompletionContext ^= CfFuncDeclParamSpec;
                }
                if ((_keywordCompletionContext & CfPrecisionModifier) != 0)
                {
                    _keywordCompletionContext ^= CfPrecisionModifier;
                }

                if (LookupNext(out next))
                {
                    if (IsTokenDatatype(next.Type))
                    {
                        _keywordCompletionContext = CfUnspecified;
                    }
                }
            }

            var isStruct = false;

            RecordStructType(tk);
            if (Shader.Structs.ContainsKey(tk.Text))
            {
                isStruct = true;
                paramStructName = tk.Text;
                if (_checkWarnings && HasWarning(ShaderWarning.UnusedStructFlag) && _usedStructs.TryGetValue(paramStructName, out var structUsage))
                {
                    structUsage.Used = true;
                }
            }

            if (!isStruct && !IsTokenDatatype(tk.Type))
            {
                SetError("Expected a valid data type for argument.");
                return GodotError.ParseError;
            }

            if (paramQualifier is ArgumentQualifier.Out or ArgumentQualifier.Inout)
            {
                if (IsSamplerType(GetTokenDatatype(tk.Type)))
                {
                    SetError("Opaque types cannot be output parameters.");
                    return GodotError.ParseError;
                }
            }

            if (isStruct)
            {
                paramType = DataType.Struct;
            }
            else
            {
                paramType = GetTokenDatatype(tk.Type);
                if (paramType == DataType.Void)
                {
                    SetError("Void type not allowed as argument.");
                    return GodotError.ParseError;
                }
            }

            if (paramPrecision != DataPrecision.Default && ValidatePrecision(paramType, paramPrecision) != GodotError.Ok)
            {
                return GodotError.ParseError;
            }
            _keywordCompletionContext = CfUnspecified;
            tk = GetToken();

            if (tk.Type == TokenType.BracketOpen)
            {
                var unused = false;
                var err = ParseArraySize(null, constants, true, out _, ref argArraySize, ref unused);
                if (err != GodotError.Ok)
                {
                    return err;
                }
                tk = GetToken();
            }
            if (tk.Type != TokenType.Identifier)
            {
                SetError("Expected an identifier for argument name.");
                return GodotError.ParseError;
            }

            var paramName = tk.Text;
            var paramStart = tk.Start;
            var paramEnd = tk.End;

            var existing = IdentifierResult.Create();
            if (FindIdentifier(funcNode.Body, false, builtins, paramName, ref existing))
            {
                if (existing.Type != IdentifierType.Function)
                {
                    SetRedefinitionError(paramName);
                    return GodotError.ParseError;
                }
            }

            if (HasBuiltin(functions, paramName))
            {
                SetRedefinitionError(paramName);
                return GodotError.ParseError;
            }

            var arg = new FunctionArgument
            {
                Type = paramType,
                Name = paramName,
                StructName = paramStructName,
                Precision = paramPrecision,
                Qualifier = paramQualifier,
                TexArgumentCheck = false,
                TexBuiltinCheck = false,
                TexArgumentFilter = TextureFilter.Default,
                TexArgumentRepeat = TextureRepeat.Default,
                IsConst = paramIsConst,
                Start = paramStart,
                End = paramEnd,
            };

            tk = GetToken();
            if (tk.Type == TokenType.BracketOpen)
            {
                var unused = false;
                var err = ParseArraySize(null, constants, true, out _, ref argArraySize, ref unused);
                if (err != GodotError.Ok)
                {
                    return err;
                }
                tk = GetToken();
            }

            arg.ArraySize = argArraySize;
            funcNode.Arguments.Add(arg);

            if (tk.Type == TokenType.Comma)
            {
                tk = GetToken();
                // Do none and go on.
            }
            else if (tk.Type != TokenType.ParenthesisClose)
            {
                SetExpectedError(",", ")");
                return GodotError.ParseError;
            }
        }

        // Searches for function index and check for the exact duplicate in overloads.
        var functionIndex = 0;
        foreach (var vfunction in Shader.Vfunctions)
        {
            if (!vfunction.Callable || vfunction.Rname != name)
            {
                continue;
            }

            functionIndex++;

            if (vfunction.Function!.Arguments.Count != funcNode.Arguments.Count)
            {
                continue;
            }

            var isSame = true;

            for (var j = 0; j < vfunction.Function.Arguments.Count; j++)
            {
                var a = funcNode.Arguments[j];
                var b = vfunction.Function.Arguments[j];

                if (a.Type == b.Type && a.ArraySize == b.ArraySize)
                {
                    if (a.Type == DataType.Struct)
                    {
                        isSame = a.StructName == b.StructName;
                    }
                }
                else
                {
                    isSame = false;
                }

                if (!isSame)
                {
                    break;
                }
            }

            if (isSame)
            {
                SetRedefinitionError(name);
                return GodotError.ParseError;
            }
        }

        // Creates a fake name for function overload, which will be replaced by the real name by the compiler.
        var name2 = name;
        if (functionIndex > 0)
        {
            name2 = Vformat("%s@%s", name, Itos(functionIndex + 1));

            function.Name = name2;
            funcNode.Name = name2;
        }

        Shader.Functions[name2] = function;
        Shader.Vfunctions.Add(function);

        _callsInfo[name2] = new CallInfo { Name = name2 };

        if (_checkWarnings && HasWarning(ShaderWarning.UnusedFunctionFlag) && !functions.ContainsKey(name))
        {
            _usedFunctions[name2] = new Usage(_tkLine) { Start = nameStart, End = nameEnd };
        }

        if (functions.ContainsKey(name))
        {
            // If one of the core functions, make sure they are of the correct form.
            if (funcNode.Arguments.Count > 0)
            {
                SetError(Vformat("Function '%s' expects no arguments.", name));
                return GodotError.ParseError;
            }
            if (funcNode.ReturnType != DataType.Void)
            {
                SetError(Vformat("Function '%s' must be of '%s' return type.", name, "void"));
                return GodotError.ParseError;
            }
        }

        // All good let's parse inside the function!
        tk = GetToken();
        if (tk.Type != TokenType.CurlyBracketOpen)
        {
            SetError("Expected a '{' to begin function.");
            return GodotError.ParseError;
        }

        _currentFunction = name2;

        _keywordCompletionContext = CfBlock;
        funcNode.Body.Start = tk.Start;
        var blockErr = ParseBlock(funcNode.Body, builtins);
        if (blockErr != GodotError.Ok)
        {
            return blockErr;
        }
        funcNode.Body.End = _lastTokenEnd;
        funcNode.End = _lastTokenEnd;
        _keywordCompletionContext = CfGlobalSpace;
        if (funcNode.ReturnType != DataType.Void)
        {
            if (FindLastFlowOpInBlock(funcNode.Body, FlowOperation.Return) != GodotError.Ok)
            {
                (_lastTokenStart, _lastTokenEnd) = (nameStart, nameEnd);
                SetError(Vformat("Expected at least one '%s' statement in a non-void function.", "return"));
                return GodotError.ParseError;
            }
        }
        _currentFunction = "";
        return GodotError.Ok;
    }
}
