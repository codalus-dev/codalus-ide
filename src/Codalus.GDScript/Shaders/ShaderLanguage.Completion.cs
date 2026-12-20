// Ported from Godot Engine's servers/rendering/shader_language.cpp, tag 4.8-stable (ShaderLanguage::complete).
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// Completion returns Godot's options (text, kind, text to insert) and call hint; the editor's theme colors for
// swizzle letters (Godot's axis_*_color) aren't ported, they're presentation. Nothing else is left out.

namespace Codalus.GDScript.Shaders;

internal sealed partial class ShaderLanguage
{
    /// <summary>Godot's <c>ScriptLanguage::CodeCompletionKind</c>, the kinds shader completion uses.</summary>
    internal enum CompletionKind
    {
        Variable,
        MemberVariable,
        Constant,
        Function,
        Keyword,
        PlainText,
    }

    /// <summary>Godot's <c>ScriptLanguage::CodeCompletionOption</c>: what's shown, its kind and what's inserted.</summary>
    internal readonly record struct CompletionOption(string Display, CompletionKind Kind, string InsertText)
    {
        public CompletionOption(string display, CompletionKind kind) : this(display, kind, display)
        {
        }
    }

    /// <summary>The completion context the last <see cref="Complete"/> found.</summary>
    public CompletionType LastCompletionType => _completionType;

    public GodotError Complete(string code, ShaderCompileInfo info, List<CompletionOption> options, out string callHint)
    {
        callHint = "";
        Clear();
        _isShaderInc = info.IsInclude;

        _code = code;
        _varyingFunctionNames = info.VaryingFunctionNames;

        _globalShaderUniformGetTypeFunc = info.GlobalShaderUniformTypeFunc;

        _shader = new ShaderNode();
        ParseShader(info.Functions, info.RenderModes, info.StencilModes, info.ShaderTypes);

        // Adds context keywords.
        if (_keywordCompletionContext != CfUnspecified)
        {
            foreach (var keyword in s_keywordList)
            {
                if (keyword.Flags == CfUnspecified)
                {
                    break; // Ignore hint keywords (parsed below).
                }
                if ((keyword.Flags & _keywordCompletionContext) != 0)
                {
                    if (Array.IndexOf(keyword.ExcludedShaderTypes, _shaderTypeIdentifier) >= 0 || Array.IndexOf(keyword.ExcludedFunctions, _currentFunction) >= 0)
                    {
                        continue;
                    }
                    options.Add(new CompletionOption(keyword.Text, CompletionKind.Keyword));
                }
            }
        }

        switch (_completionType)
        {
            case CompletionType.None:
                // Do nothing.
                return GodotError.Ok;
            case CompletionType.ShaderType:
                foreach (var shaderType in info.ShaderTypes)
                {
                    options.Add(new CompletionOption(shaderType, CompletionKind.PlainText));
                }
                return GodotError.Ok;
            case CompletionType.RenderMode:
            case CompletionType.StencilMode:
            {
                var isStencil = _completionType == CompletionType.StencilMode;
                var used = isStencil ? Shader.StencilModes : Shader.RenderModes;
                if (_isShaderInc)
                {
                    for (var i = 0; i < (int)ShaderMode.Max; i++)
                    {
                        AddModeOptions(isStencil ? ShaderTypes.Singleton.GetStencilModes((ShaderMode)i) : ShaderTypes.Singleton.GetModes((ShaderMode)i), used, options);
                    }
                }
                else
                {
                    AddModeOptions(isStencil ? info.StencilModes : info.RenderModes, used, options);
                }
                return GodotError.Ok;
            }
            case CompletionType.Struct:
                if (Shader.Structs.TryGetValue(_completionStruct, out var shaderStruct))
                {
                    foreach (var member in shaderStruct.ShaderStructNode!.Members)
                    {
                        options.Add(new CompletionOption(member.Name, CompletionKind.MemberVariable));
                    }
                }
                return GodotError.Ok;
            case CompletionType.MainFunction:
                foreach (var e in info.Functions)
                {
                    if (!e.Value.MainFunction)
                    {
                        continue;
                    }
                    var found = false;
                    foreach (var vfunction in Shader.Vfunctions)
                    {
                        if (vfunction.Name == e.Key)
                        {
                            found = true;
                            break;
                        }
                    }
                    if (found)
                    {
                        continue;
                    }
                    options.Add(new CompletionOption(e.Key, CompletionKind.Function));
                }
                return GodotError.Ok;
            case CompletionType.Identifier:
            case CompletionType.FunctionCall:
                CompleteIdentifier(info, options);
                return GodotError.Ok;
            case CompletionType.CallArguments:
                callHint = CompleteCallArguments();
                return GodotError.Ok;
            case CompletionType.Index:
            {
                var limit = _completionBase switch
                {
                    DataType.Bvec2 or DataType.Ivec2 or DataType.Uvec2 or DataType.Vec2 => 2,
                    DataType.Bvec3 or DataType.Ivec3 or DataType.Uvec3 or DataType.Vec3 => 3,
                    DataType.Bvec4 or DataType.Ivec4 or DataType.Uvec4 or DataType.Vec4 => 4,
                    _ => 0,
                };

                for (var i = 0; i < limit; i++)
                {
                    options.Add(new CompletionOption("rgba"[i].ToString(), CompletionKind.PlainText));
                    options.Add(new CompletionOption("xyzw"[i].ToString(), CompletionKind.PlainText));
                    options.Add(new CompletionOption("stpq"[i].ToString(), CompletionKind.PlainText));
                }
                break;
            }
            case CompletionType.Hint:
                CompleteHint(options);
                break;
        }

        return GodotError.ParseError;
    }

    private static void AddModeOptions(IReadOnlyList<ModeInfo> modes, List<string> used, List<CompletionOption> options)
    {
        foreach (var info in modes)
        {
            if (info.Options.Length > 0)
            {
                var found = false;

                foreach (var option in info.Options)
                {
                    if (used.Contains(info.Name + "_" + option))
                    {
                        found = true;
                    }
                }

                if (!found)
                {
                    foreach (var option in info.Options)
                    {
                        options.Add(new CompletionOption(info.Name + "_" + option, CompletionKind.PlainText));
                    }
                }
            }
            else
            {
                if (!used.Contains(info.Name))
                {
                    options.Add(new CompletionOption(info.Name, CompletionKind.PlainText));
                }
            }
        }
    }

    private static void AddBuiltIns(Dictionary<string, CompletionKind> matches, FunctionInfo info)
    {
        foreach (var e in info.BuiltIns)
        {
            matches[e.Key] = e.Value.Constant ? CompletionKind.Constant : CompletionKind.MemberVariable;
        }
    }

    private void CompleteIdentifier(ShaderCompileInfo info, List<CompletionOption> options)
    {
        var compIdent = _completionType == CompletionType.Identifier;
        var matches = new Dictionary<string, CompletionKind>(StringComparer.Ordinal);
        var skipFunction = "";
        var block = _completionBlock;

        if (_completionClass == SubClassTag.Global)
        {
            while (block != null)
            {
                if (compIdent)
                {
                    foreach (var e in block.Variables)
                    {
                        if (e.Value.Line < _completionLine)
                        {
                            matches[e.Key] = CompletionKind.Variable;
                        }
                    }
                }

                if (block.ParentFunction != null)
                {
                    if (compIdent)
                    {
                        foreach (var argument in block.ParentFunction.Arguments)
                        {
                            matches[argument.Name] = CompletionKind.Variable;
                        }
                    }
                    skipFunction = block.ParentFunction.Name;
                }
                block = block.ParentBlock;
            }

            if (compIdent)
            {
                if (_isShaderInc)
                {
                    for (var i = 0; i < (int)ShaderMode.Max; i++)
                    {
                        var functions = ShaderTypes.Singleton.GetFunctions((ShaderMode)i);

                        if (functions.TryGetValue("global", out var global))
                        {
                            AddBuiltIns(matches, global);
                        }

                        if (functions.TryGetValue("constants", out var constants))
                        {
                            AddBuiltIns(matches, constants);
                        }

                        if (skipFunction.Length > 0 && functions.TryGetValue(skipFunction, out var stage))
                        {
                            AddBuiltIns(matches, stage);
                        }
                    }
                }
                else
                {
                    if (info.Functions.TryGetValue("global", out var global))
                    {
                        AddBuiltIns(matches, global);
                    }

                    if (info.Functions.TryGetValue("constants", out var constants))
                    {
                        AddBuiltIns(matches, constants);
                    }

                    if (skipFunction.Length > 0 && info.Functions.TryGetValue(skipFunction, out var stage))
                    {
                        AddBuiltIns(matches, stage);
                    }
                }

                foreach (var e in Shader.Constants)
                {
                    matches[e.Key] = CompletionKind.Constant;
                }
                foreach (var e in Shader.Varyings)
                {
                    matches[e.Key] = CompletionKind.Variable;
                }
                foreach (var e in Shader.Uniforms)
                {
                    matches[e.Key] = CompletionKind.MemberVariable;
                }
            }

            foreach (var vfunction in Shader.Vfunctions)
            {
                if (!vfunction.Callable || vfunction.Name == skipFunction)
                {
                    continue;
                }
                matches[vfunction.Rname] = CompletionKind.Function;
            }

            if (_stages != null)
            {
                // Stage functions can be used in custom functions as well, that why need to check them all.
                foreach (var e in _stages)
                {
                    foreach (var f in e.Value.StageFunctions)
                    {
                        if (f.Value.SkipFunction == skipFunction && _stages.ContainsKey(skipFunction))
                        {
                            continue;
                        }
                        matches[f.Key] = CompletionKind.Function;
                    }
                }
            }

            foreach (var def in BuiltinFuncDefs)
            {
                if ((IsLowEnd && def.HighEnd) || CheckRestrictedFunc(def.Name, skipFunction))
                {
                    continue;
                }

                matches[def.Name] = CompletionKind.Function;
            }
        }
        else
        {
            // Sub-class.
            foreach (var def in BuiltinFuncDefs)
            {
                if (IsLowEnd && def.HighEnd)
                {
                    continue;
                }
                if (def.Tag == _completionClass)
                {
                    matches[def.Name] = CompletionKind.Function;
                }
            }
        }

        foreach (var e in matches)
        {
            options.Add(new CompletionOption(e.Key, e.Value, e.Value == CompletionKind.Function ? e.Key + "(" : e.Key));
        }
    }

    private string CompleteCallArguments()
    {
        var blockFunction = "";
        var block = _completionBlock;
        var calltip = new System.Text.StringBuilder();

        while (block != null)
        {
            if (block.ParentFunction != null)
            {
                blockFunction = block.ParentFunction.Name;
            }
            block = block.ParentBlock;
        }

        var overloadIndex = 0;
        foreach (var vfunction in Shader.Vfunctions)
        {
            if (!vfunction.Callable || vfunction.Rname != _completionFunction)
            {
                continue;
            }

            AppendFunctionSignature(calltip, vfunction.Rname, vfunction.Function!, _completionArgument);

            _functionOverloadCount.TryGetValue(vfunction.Rname, out var overloadCount);
            _functionOverloadCount[vfunction.Rname] = overloadCount;
            if (overloadIndex < overloadCount)
            {
                overloadIndex++;
                calltip.Append('\n');
                continue;
            }

            return calltip.ToString();
        }

        if (_stages != null)
        {
            // Stage functions can be used in custom functions as well, that why need to check them all.
            foreach (var s in _stages)
            {
                foreach (var e in s.Value.StageFunctions)
                {
                    // No need to check for the skip function here.
                    if (_completionFunction != e.Key)
                    {
                        continue;
                    }

                    AppendStageFunctionSignature(calltip, e.Key, e.Value, _completionArgument);

                    return calltip.ToString();
                }
            }
        }

        foreach (var def in BuiltinFuncDefs)
        {
            if ((IsLowEnd && def.HighEnd) || CheckRestrictedFunc(def.Name, blockFunction))
            {
                continue;
            }

            if (_completionFunction == def.Name)
            {
                if (def.Tag != _completionClass)
                {
                    continue;
                }

                AppendBuiltinSignature(calltip, def, _completionArgument);
            }
        }

        return calltip.ToString();
    }

    /// <summary>Appends a shader function's signature as Godot's call hint shows it, marking the argument at
    /// <paramref name="argument"/> with U+FFFF on both sides.</summary>
    internal static void AppendFunctionSignature(System.Text.StringBuilder calltip, string name, FunctionNode function, int argument)
    {
        calltip.Append(function.ReturnType == DataType.Struct ? function.ReturnStructName : GetDatatypeName(function.ReturnType));

        if (function.ReturnArraySize > 0)
        {
            calltip.Append('[').Append(Itos(function.ReturnArraySize)).Append(']');
        }

        calltip.Append(' ').Append(name).Append('(');

        for (var j = 0; j < function.Arguments.Count; j++)
        {
            var arg = function.Arguments[j];
            calltip.Append(j > 0 ? ", " : " ");

            if (j == argument)
            {
                calltip.Append(Cursor);
            }

            if (arg.IsConst)
            {
                calltip.Append("const ");
            }

            if (arg.Qualifier != ArgumentQualifier.In)
            {
                calltip.Append(arg.Qualifier == ArgumentQualifier.Out ? "out " : "inout ");
            }

            calltip.Append(arg.Type == DataType.Struct ? arg.StructName : GetDatatypeName(arg.Type));
            calltip.Append(' ').Append(arg.Name);

            if (arg.ArraySize > 0)
            {
                calltip.Append('[').Append(Itos(arg.ArraySize)).Append(']');
            }

            if (j == argument)
            {
                calltip.Append(Cursor);
            }
        }

        if (function.Arguments.Count > 0)
        {
            calltip.Append(' ');
        }
        calltip.Append(')');
    }

    /// <summary>Appends a stage function's signature as Godot's call hint shows it.</summary>
    internal static void AppendStageFunctionSignature(System.Text.StringBuilder calltip, string name, StageFunctionInfo function, int argument)
    {
        calltip.Append(GetDatatypeName(function.ReturnType)).Append(' ').Append(name).Append('(');

        for (var i = 0; i < function.Arguments.Count; i++)
        {
            calltip.Append(i > 0 ? ", " : " ");

            if (i == argument)
            {
                calltip.Append(Cursor);
            }

            calltip.Append(GetDatatypeName(function.Arguments[i].Type)).Append(' ').Append(function.Arguments[i].Name);

            if (i == argument)
            {
                calltip.Append(Cursor);
            }
        }

        if (function.Arguments.Count > 0)
        {
            calltip.Append(' ');
        }
        calltip.Append(')');
    }

    /// <summary>Appends a built-in overload as Godot's call hint shows it, marking the argument at
    /// <paramref name="argument"/> with U+FFFF on both sides.</summary>
    internal static void AppendBuiltinSignature(System.Text.StringBuilder calltip, BuiltinFuncDef def, int argument)
    {
        HashSet<int> outArgs = [];
        foreach (var outArg in BuiltinFuncOutArgsTable)
        {
            if (outArg.Name == def.Name)
            {
                foreach (var arg in outArg.Arguments)
                {
                    if (arg == -1)
                    {
                        break;
                    }
                    outArgs.Add(arg);
                }
                break;
            }
        }

        if (calltip.Length > 0)
        {
            calltip.Append('\n');
        }

        calltip.Append(GetDatatypeName(def.Rettype)).Append(' ').Append(def.Name).Append('(');

        var foundArg = false;
        for (var i = 0; i < BuiltinFuncDef.MaxArgs - 1; i++)
        {
            if (def.Args[i] == DataType.Void)
            {
                break;
            }

            calltip.Append(i > 0 ? ", " : " ");

            if (i == argument)
            {
                calltip.Append(Cursor);
            }

            if (outArgs.Contains(i))
            {
                calltip.Append("out ");
            }

            calltip.Append(GetDatatypeName(def.Args[i]));

            var argName = def.ArgsNames[i];
            if (!string.IsNullOrEmpty(argName))
            {
                calltip.Append(' ').Append(argName);
            }

            if (i == argument)
            {
                calltip.Append(Cursor);
            }

            foundArg = true;
        }

        if (foundArg)
        {
            calltip.Append(' ');
        }
        calltip.Append(')');
    }

    private void CompleteHint(List<CompletionOption> options)
    {
        if (_completionBase is DataType.Vec3 or DataType.Vec4)
        {
            if (_currentUniformHint == UniformHint.None)
            {
                options.Add(new CompletionOption("source_color", CompletionKind.PlainText));
                options.Add(new CompletionOption("color_conversion_disabled", CompletionKind.PlainText));
            }
        }
        else if (_completionBase is DataType.Int or DataType.Float && !_completionBaseArray)
        {
            if (_currentUniformHint == UniformHint.None)
            {
                List<string> hintOptions = [];

                if (_completionBase == DataType.Int)
                {
                    hintOptions.Add("hint_range(0, 100, 1)");
                    hintOptions.Add("hint_enum(\"Zero\", \"One\", \"Two\")");
                }
                else
                {
                    hintOptions.Add("hint_range(0.0, 1.0, 0.1)");
                }

                foreach (var optionText in hintOptions)
                {
                    var hintName = optionText[..optionText.IndexOf('(', StringComparison.Ordinal)];
                    options.Add(new CompletionOption(hintName, CompletionKind.PlainText, optionText));
                }
            }
        }
        else if (_completionBase > DataType.Mat4 && _completionBase < DataType.Struct)
        {
            List<string> hintOptions = [];
            if (_currentUniformFilter == TextureFilter.Default)
            {
                hintOptions.Add("filter_linear");
                hintOptions.Add("filter_linear_mipmap");
                hintOptions.Add("filter_linear_mipmap_anisotropic");
                hintOptions.Add("filter_nearest");
                hintOptions.Add("filter_nearest_mipmap");
                hintOptions.Add("filter_nearest_mipmap_anisotropic");
            }
            if (_currentUniformRepeat == TextureRepeat.Default)
            {
                hintOptions.Add("repeat_enable");
                hintOptions.Add("repeat_disable");
            }
            if (_completionBaseArray)
            {
                if (_currentUniformHint == UniformHint.None)
                {
                    hintOptions.Add("source_color");
                }
            }
            else
            {
                if (_currentUniformHint == UniformHint.None)
                {
                    hintOptions.AddRange([
                        "hint_anisotropy", "hint_default_black", "hint_default_white", "hint_default_transparent", "hint_normal",
                        "hint_roughness_a", "hint_roughness_b", "hint_roughness_g", "hint_roughness_gray", "hint_roughness_normal",
                        "hint_roughness_r", "hint_screen_texture", "hint_normal_roughness_texture", "hint_depth_texture",
                        "hint_blit_source0", "hint_blit_source1", "hint_blit_source2", "hint_blit_source3", "source_color",
                    ]);
                }
            }

            foreach (var option in hintOptions)
            {
                options.Add(new CompletionOption(option, CompletionKind.PlainText));
            }
        }
        if (!_completionBaseArray && !_currentUniformInstanceIndexDefined)
        {
            options.Add(new CompletionOption("instance_index", CompletionKind.PlainText, "instance_index(0)"));
        }
        if ((_currentPropertyUsage & PropertyUsageStorage) != 0)
        {
            options.Add(new CompletionOption("no_storage", CompletionKind.PlainText));
        }
        if ((_currentPropertyUsage & PropertyUsageEditor) != 0)
        {
            options.Add(new CompletionOption("no_editor", CompletionKind.PlainText));
        }
    }
}
