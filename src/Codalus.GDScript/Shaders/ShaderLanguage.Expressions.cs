// Ported from Godot Engine's servers/rendering/shader_language.cpp, tag 4.8-stable (_parse_array_constructor,
// _parse_expression, _reduce_expression, _parse_and_reduce_expression, _get_shader_type_list, _get_qualifier_str,
// _validate_precision, _parse_numeric_constant_expression and token_names).
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// Godot's RendererCompositor::is_xr_enabled() (the project's XR shaders setting, off by default) is false here, so
// the multiview sampler check of custom function arguments never fires. Nothing else is left out.

namespace Codalus.GDScript.Shaders;

internal sealed partial class ShaderLanguage
{
    // Godot's token_names, entry for entry: it has no name for TK_STENCIL_MODE, so every name after "RENDER_MODE" is
    // the next token's and TK_EOF has none, which Godot's messages show.
    private static readonly string[] s_tokenNames =
    [
        "EMPTY", "IDENTIFIER", "TRUE", "FALSE", "FLOAT_CONSTANT", "INT_CONSTANT", "UINT_CONSTANT", "STRING_CONSTANT",
        "TYPE_VOID", "TYPE_BOOL", "TYPE_BVEC2", "TYPE_BVEC3", "TYPE_BVEC4", "TYPE_INT", "TYPE_IVEC2", "TYPE_IVEC3",
        "TYPE_IVEC4", "TYPE_UINT", "TYPE_UVEC2", "TYPE_UVEC3", "TYPE_UVEC4", "TYPE_FLOAT", "TYPE_VEC2", "TYPE_VEC3",
        "TYPE_VEC4", "TYPE_MAT2", "TYPE_MAT3", "TYPE_MAT4", "TYPE_SAMPLER2D", "TYPE_ISAMPLER2D", "TYPE_USAMPLER2D",
        "TYPE_SAMPLER2DARRAY", "TYPE_ISAMPLER2DARRAY", "TYPE_USAMPLER2DARRAY", "TYPE_SAMPLER3D", "TYPE_ISAMPLER3D",
        "TYPE_USAMPLER3D", "TYPE_SAMPLERCUBE", "TYPE_SAMPLERCUBEARRAY", "TYPE_SAMPLEREXT", "INTERPOLATION_FLAT",
        "INTERPOLATION_SMOOTH", "CONST", "STRUCT", "PRECISION_LOW", "PRECISION_MID", "PRECISION_HIGH", "OP_EQUAL",
        "OP_NOT_EQUAL", "OP_LESS", "OP_LESS_EQUAL", "OP_GREATER", "OP_GREATER_EQUAL", "OP_AND", "OP_OR", "OP_NOT",
        "OP_ADD", "OP_SUB", "OP_MUL", "OP_DIV", "OP_MOD", "OP_SHIFT_LEFT", "OP_SHIFT_RIGHT", "OP_ASSIGN",
        "OP_ASSIGN_ADD", "OP_ASSIGN_SUB", "OP_ASSIGN_MUL", "OP_ASSIGN_DIV", "OP_ASSIGN_MOD", "OP_ASSIGN_SHIFT_LEFT",
        "OP_ASSIGN_SHIFT_RIGHT", "OP_ASSIGN_BIT_AND", "OP_ASSIGN_BIT_OR", "OP_ASSIGN_BIT_XOR", "OP_BIT_AND",
        "OP_BIT_OR", "OP_BIT_XOR", "OP_BIT_INVERT", "OP_INCREMENT", "OP_DECREMENT", "CF_IF", "CF_ELSE", "CF_FOR",
        "CF_WHILE", "CF_DO", "CF_SWITCH", "CF_CASE", "CF_DEFAULT", "CF_BREAK", "CF_CONTINUE", "CF_RETURN",
        "CF_DISCARD", "BRACKET_OPEN", "BRACKET_CLOSE", "CURLY_BRACKET_OPEN", "CURLY_BRACKET_CLOSE", "PARENTHESIS_OPEN",
        "PARENTHESIS_CLOSE", "QUESTION", "COMMA", "COLON", "SEMICOLON", "PERIOD", "UNIFORM", "UNIFORM_GROUP",
        "INSTANCE", "GLOBAL", "VARYING", "ARG_IN", "ARG_OUT", "ARG_INOUT", "RENDER_MODE",
        "HINT_DEFAULT_WHITE_TEXTURE", "HINT_DEFAULT_BLACK_TEXTURE", "HINT_DEFAULT_TRANSPARENT_TEXTURE",
        "HINT_NORMAL_TEXTURE", "HINT_ROUGHNESS_NORMAL_TEXTURE", "HINT_ROUGHNESS_R", "HINT_ROUGHNESS_G",
        "HINT_ROUGHNESS_B", "HINT_ROUGHNESS_A", "HINT_ROUGHNESS_GRAY", "HINT_ANISOTROPY_TEXTURE", "HINT_SOURCE_COLOR",
        "HINT_COLOR_CONVERSION_DISABLED", "HINT_RANGE", "HINT_ENUM", "HINT_INSTANCE_INDEX", "HINT_SCREEN_TEXTURE",
        "HINT_NORMAL_ROUGHNESS_TEXTURE", "HINT_DEPTH_TEXTURE", "HINT_BLIT_SOURCE0", "HINT_BLIT_SOURCE1",
        "HINT_BLIT_SOURCE2", "HINT_BLIT_SOURCE3", "FILTER_NEAREST", "FILTER_LINEAR", "FILTER_NEAREST_MIPMAP",
        "FILTER_LINEAR_MIPMAP", "FILTER_NEAREST_MIPMAP_ANISOTROPIC", "FILTER_LINEAR_MIPMAP_ANISOTROPIC",
        "REPEAT_ENABLE", "REPEAT_DISABLE", "NO_STORAGE", "NO_EDITOR", "SHADER_TYPE", "CURSOR", "ERROR", "EOF",
    ];

    internal static string GetTokenText(Token token)
    {
        var name = (int)token.Type < s_tokenNames.Length ? s_tokenNames[(int)token.Type] : "";
        if (token.IsIntegerConstant() || token.Type == TokenType.FloatConstant)
        {
            name += "(" + Rtos(token.Constant) + ")";
        }
        else if (token.Type == TokenType.Identifier)
        {
            name += "(" + token.Text + ")";
        }
        else if (token.Type == TokenType.Error)
        {
            name += "(" + token.Text + ")";
        }

        return name;
    }

    private static string GetShaderTypeList(IEnumerable<string> shaderTypes)
    {
        // Return a list of shader types as an human-readable string.
        var validTypes = "";
        foreach (var e in shaderTypes)
        {
            if (validTypes.Length > 0)
            {
                validTypes += ", ";
            }

            validTypes += "'" + e + "'";
        }

        return validTypes;
    }

    private static string GetQualifierStr(ArgumentQualifier qualifier) => qualifier switch
    {
        ArgumentQualifier.In => "in",
        ArgumentQualifier.Out => "out",
        ArgumentQualifier.Inout => "inout",
        _ => "",
    };

    private GodotError ValidatePrecision(DataType type, DataPrecision precision)
    {
        _ = precision;
        switch (type)
        {
            case DataType.Struct:
                SetError("The precision modifier cannot be used on structs.");
                return GodotError.Failed;
            case DataType.Bool:
            case DataType.Bvec2:
            case DataType.Bvec3:
            case DataType.Bvec4:
                SetError("The precision modifier cannot be used on boolean types.");
                return GodotError.Failed;
        }
        return GodotError.Ok;
    }

    private bool ParseNumericConstantExpression(FunctionInfo functionInfo, out float constant)
    {
        constant = 0;
        var expr = ParseAndReduceExpression(null, functionInfo);
        if (expr == null)
        {
            return false;
        }

        List<Scalar> values;
        if (expr.Type == NodeType.Variable)
        {
            var r = IdentifierResult.Create();
            FindIdentifier(null, false, functionInfo, ((VariableNode)expr).Name, ref r, true);
            values = r.ConstantValues ?? [];
        }
        else
        {
            values = expr.GetValues();
        }

        if (values.Count == 0)
        {
            return false; // To prevent possible crash.
        }

        switch (expr.GetDatatype())
        {
            case DataType.Float:
                constant = values[0].Real;
                break;
            case DataType.Int:
                constant = values[0].Sint;
                break;
            case DataType.Uint:
                constant = values[0].Uint;
                break;
            default:
                return false;
        }

        return true;
    }

    private ArrayConstructNode? ParseArrayConstructor(BlockNode? block, FunctionInfo functionInfo)
    {
        var type = DataType.Void;
        var structName = "";
        var arraySize = 0;
        var autoSize = false;
        var undefinedSize = false;
        var tk = GetToken();
        var start = tk.Start;

        if (tk.Type == TokenType.CurlyBracketOpen)
        {
            autoSize = true;
        }
        else
        {
            if (tk.Type == TokenType.Identifier && Shader.Structs.ContainsKey(tk.Text))
            {
                type = DataType.Struct;
                structName = tk.Text;
            }
            else
            {
                if (!IsTokenVariableDatatype(tk.Type))
                {
                    SetError("Invalid data type for the array.");
                    return null;
                }
                type = GetTokenDatatype(tk.Type);
            }
            tk = GetToken();
            if (tk.Type == TokenType.BracketOpen)
            {
                var error = ParseArraySize(block, functionInfo, false, out _, ref arraySize, ref undefinedSize);
                if (error != GodotError.Ok)
                {
                    return null;
                }
                tk = GetToken();
            }
            else
            {
                SetExpectedError("[");
                return null;
            }
        }

        var an = new ArrayConstructNode { Start = start };

        if (tk.Type == TokenType.ParenthesisOpen || autoSize)
        {
            // Initialization.
            var idx = 0;
            while (true)
            {
                var n = ParseAndReduceExpression(block, functionInfo);
                if (n == null)
                {
                    return null;
                }

                // Define type by using the first member.
                if (autoSize && idx == 0)
                {
                    type = n.GetDatatype();
                    if (type == DataType.Struct)
                    {
                        structName = n.GetDatatypeName();
                    }
                }
                else
                {
                    if (!CompareDatatypes(type, structName, 0, n.GetDatatype(), n.GetDatatypeName(), 0, n))
                    {
                        return null;
                    }
                }

                tk = GetToken();
                if (tk.Type == TokenType.Comma)
                {
                    an.Initializer.Add(n);
                }
                else if (!autoSize && tk.Type == TokenType.ParenthesisClose)
                {
                    an.Initializer.Add(n);
                    break;
                }
                else if (autoSize && tk.Type == TokenType.CurlyBracketClose)
                {
                    an.Initializer.Add(n);
                    break;
                }
                else
                {
                    if (autoSize)
                    {
                        SetExpectedError("}", ",");
                    }
                    else
                    {
                        SetExpectedError(")", ",");
                    }
                    return null;
                }
                idx++;
            }
            if (!autoSize && !undefinedSize && an.Initializer.Count != arraySize)
            {
                SetError(Vformat("Array size mismatch. Expected %d elements (found %d).", arraySize, an.Initializer.Count));
                return null;
            }
        }
        else
        {
            SetError("Expected array initialization.");
            return null;
        }

        an.Datatype = type;
        an.StructName = structName;
        an.End = tk.End;
        return an;
    }

    private Node? ParseArrayConstructor(BlockNode? block, FunctionInfo functionInfo, DataType expectedType, string expectedStructName, int expectedArraySize)
    {
        var type = DataType.Void;
        var structName = "";
        var arraySize = 0;
        var autoSize = false;
        var prevPos = GetTkpos();
        var tk = GetToken();
        var start = tk.Start;

        if (tk.Type == TokenType.CurlyBracketOpen)
        {
            autoSize = true;
        }
        else
        {
            if (tk.Type == TokenType.Identifier && Shader.Structs.ContainsKey(tk.Text))
            {
                type = DataType.Struct;
                structName = tk.Text;
            }
            else
            {
                if (!IsTokenVariableDatatype(tk.Type))
                {
                    SetTkpos(prevPos);

                    var n = ParseAndReduceExpression(block, functionInfo);

                    if (n == null)
                    {
                        SetError("Invalid data type for the array.");
                        return null;
                    }

                    if (!CompareDatatypes(expectedType, expectedStructName, expectedArraySize, n.GetDatatype(), n.GetDatatypeName(), n.GetArraySize(), n))
                    {
                        return null;
                    }
                    return n;
                }
                type = GetTokenDatatype(tk.Type);
            }
            tk = GetToken();
            if (tk.Type == TokenType.BracketOpen)
            {
                var isUnknownSize = false;
                var error = ParseArraySize(block, functionInfo, false, out _, ref arraySize, ref isUnknownSize);
                if (error != GodotError.Ok)
                {
                    return null;
                }
                if (isUnknownSize)
                {
                    arraySize = expectedArraySize;
                }
                tk = GetToken();
            }
            else
            {
                SetExpectedError("[");
                return null;
            }

            if (type != expectedType || structName != expectedStructName || arraySize != expectedArraySize)
            {
                var from = (type == DataType.Struct ? structName : GetDatatypeName(type)) + "[" + Itos(arraySize) + "]'";
                var to = (type == DataType.Struct ? expectedStructName : GetDatatypeName(expectedType)) + "[" + Itos(expectedArraySize) + "]'";

                SetError(Vformat("Cannot convert from '%s' to '%s'.", from, to));
                return null;
            }
        }

        var an = new ArrayConstructNode { Datatype = expectedType, StructName = expectedStructName, Start = start };

        if (tk.Type == TokenType.ParenthesisOpen || autoSize)
        {
            // Initialization.
            while (true)
            {
                var n = ParseAndReduceExpression(block, functionInfo);
                if (n == null)
                {
                    return null;
                }

                if (!CompareDatatypes(expectedType, expectedStructName, 0, n.GetDatatype(), n.GetDatatypeName(), n.GetArraySize(), n))
                {
                    return null;
                }

                tk = GetToken();
                if (tk.Type == TokenType.Comma)
                {
                    an.Initializer.Add(n);
                }
                else if (!autoSize && tk.Type == TokenType.ParenthesisClose)
                {
                    an.Initializer.Add(n);
                    break;
                }
                else if (autoSize && tk.Type == TokenType.CurlyBracketClose)
                {
                    an.Initializer.Add(n);
                    break;
                }
                else
                {
                    if (autoSize)
                    {
                        SetExpectedError("}", ",");
                    }
                    else
                    {
                        SetExpectedError(")", ",");
                    }
                    return null;
                }
            }
            if (an.Initializer.Count != expectedArraySize)
            {
                SetError(Vformat("Array size mismatch. Expected %d elements (found %d).", expectedArraySize, an.Initializer.Count));
                return null;
            }
        }
        else
        {
            SetError("Expected array initialization.");
            return null;
        }

        an.End = tk.End;
        return an;
    }

    private CallInfo CallsInfoOf(string name)
    {
        if (!_callsInfo.TryGetValue(name, out var info))
        {
            info = new CallInfo();
            _callsInfo[name] = info;
        }
        return info;
    }

    private string EnclosingFunctionName(BlockNode? block)
    {
        var b = block;
        while (b != null)
        {
            if (b.ParentFunction != null)
            {
                return b.ParentFunction.Name;
            }
            b = b.ParentBlock;
        }
        return "";
    }

    private static Expression OperandExpression(Node node) => new() { IsOp = false, Node = node };

    private static Expression OperatorExpression(Operator op, Token tk) => new() { IsOp = true, Op = op, OpStart = tk.Start, OpEnd = tk.End };

    private Node? ParseExpression(BlockNode? block, FunctionInfo functionInfo, ExpressionInfo? previousExpressionInfo = null)
    {
        List<Expression> expression = [];

        var checkPositionWrite = _checkWarnings && HasWarning(ShaderWarning.MagicPositionWriteFlag);
        checkPositionWrite = checkPositionWrite && _shaderTypeIdentifier == "spatial" && _currentFunction == "vertex";

        while (true)
        {
            Node? expr = null;
            var prepos = GetTkpos();
            var tk = GetToken();
            var pos = GetTkpos();
            var exprStart = tk.Start;

            var isConst = false;

            if (tk.Type == TokenType.ParenthesisOpen)
            {
                // Handle subexpression.
                expr = ParseAndReduceExpression(block, functionInfo);
                if (expr == null)
                {
                    return null;
                }

                tk = GetToken();

                if (tk.Type != TokenType.ParenthesisClose)
                {
                    SetError("Expected ')' in expression.");
                    return null;
                }
            }
            else if (tk.Type == TokenType.FloatConstant)
            {
                var constant = new ConstantNode { Datatype = DataType.Float, Start = tk.Start, End = tk.End };
                constant.Values.Add(Scalar.FromReal((float)tk.Constant));
                expr = constant;
            }
            else if (tk.Type == TokenType.IntConstant)
            {
                var constant = new ConstantNode { Datatype = DataType.Int, Start = tk.Start, End = tk.End };
                constant.Values.Add(Scalar.FromSint(unchecked((int)(long)tk.Constant)));
                expr = constant;
            }
            else if (tk.Type == TokenType.UintConstant)
            {
                var constant = new ConstantNode { Datatype = DataType.Uint, Start = tk.Start, End = tk.End };
                constant.Values.Add(Scalar.FromUint(unchecked((uint)(long)tk.Constant)));
                expr = constant;
            }
            else if (tk.Type == TokenType.True)
            {
                // Handle true constant.
                var constant = new ConstantNode { Datatype = DataType.Bool, Start = tk.Start, End = tk.End };
                constant.Values.Add(Scalar.FromBool(true));
                expr = constant;
            }
            else if (tk.Type == TokenType.False)
            {
                // Handle false constant.
                var constant = new ConstantNode { Datatype = DataType.Bool, Start = tk.Start, End = tk.End };
                constant.Values.Add(Scalar.FromBool(false));
                expr = constant;
            }
            else if (tk.Type == TokenType.TypeVoid)
            {
                // Make sure void is not used in expression.
                SetError("Void value not allowed in expression.");
                return null;
            }
            else if (IsTokenNonvoidDatatype(tk.Type) || tk.Type == TokenType.CurlyBracketOpen)
            {
                if (tk.Type == TokenType.CurlyBracketOpen)
                {
                    // Array constructor.
                    SetTkpos(prepos);
                    expr = ParseArrayConstructor(block, functionInfo);
                }
                else
                {
                    var precision = DataPrecision.Default;

                    if (IsTokenPrecision(tk.Type))
                    {
                        precision = GetTokenPrecision(tk.Type);
                        tk = GetToken();
                    }

                    var datatype = GetTokenDatatype(tk.Type);
                    var typeTokenEnd = tk.End;
                    if (precision != DataPrecision.Default && ValidatePrecision(datatype, precision) != GodotError.Ok)
                    {
                        return null;
                    }

                    tk = GetToken();

                    if (tk.Type == TokenType.BracketOpen)
                    {
                        // Array constructor.
                        SetTkpos(prepos);
                        expr = ParseArrayConstructor(block, functionInfo);
                    }
                    else
                    {
                        if (tk.Type != TokenType.ParenthesisOpen)
                        {
                            SetError("Expected '(' after the type name.");
                            return null;
                        }
                        // Basic type constructor.

                        var func = new OperatorNode { Op = Operator.Construct, Start = exprStart };

                        if (precision != DataPrecision.Default)
                        {
                            func.ReturnPrecisionCache = precision;
                        }

                        var funcname = new VariableNode { Name = GetDatatypeName(datatype) };
                        func.Arguments.Add(funcname);

                        var carg = -1;

                        var ok = ParseFunctionArguments(block, functionInfo, func, true, ref carg);

                        if (carg >= 0)
                        {
                            _completionType = CompletionType.CallArguments;
                            _completionLine = _tkLine;
                            _completionBlock = block;
                            _completionFunction = funcname.Name;
                            _completionArgument = carg;
                        }

                        if (!ok)
                        {
                            return null;
                        }

                        func.End = _lastTokenEnd;

                        // The port's addition: an error about the call is about the type name.
                        var savedSpan = (_lastTokenStart, _lastTokenEnd);
                        (_lastTokenStart, _lastTokenEnd) = (exprStart, typeTokenEnd);
                        if (!ValidateFunctionCall(block, functionInfo, func, out func.ReturnCache, out func.StructName, out _))
                        {
                            SetError(Vformat("No matching constructor found for: '%s'.", funcname.Name));
                            return null;
                        }
                        (_lastTokenStart, _lastTokenEnd) = savedSpan;

                        expr = ReduceExpression(block, func);
                    }
                }
            }
            else if (tk.Type == TokenType.Identifier)
            {
                SetTkpos(prepos);

                StructNode? pstruct = null;
                var structInit = false;

                GetCompletableIdentifier(block, CompletionType.Identifier, out var identifier);
                var identifierStart = _lastTokenStart;
                var identifierEnd = _lastTokenEnd;

                if (Shader.Structs.TryGetValue(identifier, out var shaderStruct))
                {
                    pstruct = shaderStruct.ShaderStructNode;
                    structInit = true;
                }

                tk = GetToken();
                if (tk.Type == TokenType.ParenthesisOpen)
                {
                    if (structInit)
                    {
                        // A struct constructor.
                        var name = identifier;

                        var func = new OperatorNode { Op = Operator.Struct, StructName = name, ReturnCache = DataType.Struct, Start = exprStart };
                        var funcname = new VariableNode { Name = name };
                        func.Arguments.Add(funcname);

                        var members = pstruct!.Members;
                        for (var m = 0; m < members.Count; m++)
                        {
                            var member = members[m];
                            Node? nexpr;

                            if (member.ArraySize != 0)
                            {
                                nexpr = ParseArrayConstructor(block, functionInfo, member.GetDatatype(), member.StructName, member.ArraySize);
                                if (nexpr == null)
                                {
                                    return null;
                                }
                            }
                            else
                            {
                                nexpr = ParseAndReduceExpression(block, functionInfo);
                                if (nexpr == null)
                                {
                                    return null;
                                }
                                if (!CompareDatatypesInNodes(member, nexpr))
                                {
                                    return null;
                                }
                            }

                            if (m + 1 < members.Count)
                            {
                                tk = GetToken();
                                if (tk.Type != TokenType.Comma)
                                {
                                    SetExpectedError(",");
                                    return null;
                                }
                            }
                            func.Arguments.Add(nexpr);
                        }
                        tk = GetToken();
                        if (tk.Type != TokenType.ParenthesisClose)
                        {
                            SetExpectedError(")");
                            return null;
                        }

                        func.End = tk.End;
                        expr = func;
                        if (RecordSymbols)
                        {
                            RecordStructUse(identifierStart, identifierEnd, name);
                        }
                    }
                    else
                    {
                        // A function call.

                        // Non-builtin function call is forbidden for constant declaration.
                        if (_isConstDecl)
                        {
                            if (Shader.Functions.ContainsKey(identifier))
                            {
                                SetError("Expected constant expression.");
                                return null;
                            }
                        }

                        var rname = identifier;
                        var name = identifier;

                        var func = new OperatorNode { Op = Operator.Call, Start = exprStart };

                        var funcname = new VariableNode { Name = name, Rname = name, Start = identifierStart, End = identifierEnd };

                        func.Arguments.Add(funcname);

                        var carg = -1;

                        var ok = ParseFunctionArguments(block, functionInfo, func, true, ref carg);
                        func.End = _lastTokenEnd;

                        // Check if block has a variable with the same name as function to prevent shader crash.
                        var bnode = block;
                        while (bnode != null)
                        {
                            if (bnode.Variables.ContainsKey(name))
                            {
                                SetError("Expected a function name.");
                                return null;
                            }
                            bnode = bnode.ParentBlock;
                        }

                        var argCount = func.Arguments.Count;
                        var argCount2 = func.Arguments.Count - 1;

                        // Test if function was parsed first.
                        var functionIndex = -1;
                        for (int i = 0, maxValidArgs = 0; i < Shader.Vfunctions.Count; i++)
                        {
                            var vfunction = Shader.Vfunctions[i];
                            if (!vfunction.Callable || vfunction.Rname != rname || argCount2 != vfunction.Function!.Arguments.Count)
                            {
                                continue;
                            }

                            var found = true;
                            var validArgs = 0;

                            // Search for correct overload.
                            for (var j = 1; j < argCount; j++)
                            {
                                var a = vfunction.Function.Arguments[j - 1];
                                var b = func.Arguments[j];

                                if (a.Type == b.GetDatatype() && a.ArraySize == b.GetArraySize())
                                {
                                    if (a.Type == DataType.Struct)
                                    {
                                        if (a.StructName != b.GetDatatypeName())
                                        {
                                            found = false;
                                            break;
                                        }
                                        else
                                        {
                                            validArgs++;
                                        }
                                    }
                                    else
                                    {
                                        validArgs++;
                                    }
                                }
                                else
                                {
                                    _functionOverloadCount.TryGetValue(rname, out var overloadCount);
                                    _functionOverloadCount[rname] = overloadCount;
                                    if (overloadCount == 0 && GetScalarType(a.Type) == a.Type && b.Type == NodeType.Constant && a.ArraySize == 0 && ConvertConstant((ConstantNode)b, a.Type))
                                    {
                                        // Implicit cast if no overloads.
                                        continue;
                                    }
                                    found = false;
                                    break;
                                }
                            }

                            // Using the best match index for completion hint if the function not found.
                            if (validArgs > maxValidArgs)
                            {
                                name = vfunction.Name;
                                funcname.Name = name;
                                maxValidArgs = validArgs;
                            }

                            if (!found)
                            {
                                continue;
                            }

                            // Add to current function as dependency.
                            foreach (var other in Shader.Vfunctions)
                            {
                                if (other.Name == _currentFunction)
                                {
                                    other.UsesFunction.Add(name);
                                    break;
                                }
                            }

                            name = vfunction.Name;
                            funcname.Name = name;

                            // See if texture arguments must connect.
                            functionIndex = i;
                            break;
                        }

                        if (carg >= 0)
                        {
                            _completionType = CompletionType.CallArguments;
                            _completionLine = _tkLine;
                            _completionBlock = block;
                            _completionFunction = funcname.Name;
                            _completionArgument = carg;
                        }

                        if (!ok)
                        {
                            return null;
                        }

                        // The port's addition: an error about the call is about the function's name.
                        var savedCallSpan = (_lastTokenStart, _lastTokenEnd);
                        (_lastTokenStart, _lastTokenEnd) = (identifierStart, identifierEnd);

                        if (name != _currentFunction)
                        {
                            // Recursion is not allowed.
                            // Register call.
                            if (_callsInfo.TryGetValue(name, out var calledInfo))
                            {
                                CallsInfoOf(_currentFunction).Calls.Add(calledInfo);
                            }

                            var isBuiltin = false;

                            if (_isSupportedFragOnlyFuncs && _stages != null)
                            {
                                foreach (var e in _stages)
                                {
                                    if (e.Value.StageFunctions.ContainsKey(name))
                                    {
                                        // Register usage of the restricted stage function.
                                        CallsInfoOf(_currentFunction).UsesRestrictedItems.Add((name, CallItemType.Builtin, GetTkpos()));
                                        isBuiltin = true;
                                        break;
                                    }
                                }
                            }

                            if (!isBuiltin)
                            {
                                foreach (var fragOnly in FragOnlyFuncDefs)
                                {
                                    if (fragOnly == name)
                                    {
                                        // If a built-in function not found for the current shader type, then it shouldn't be parsed further.
                                        if (!_isSupportedFragOnlyFuncs)
                                        {
                                            SetError(Vformat("Built-in function '%s' is not supported for the '%s' shader type.", name, _shaderTypeIdentifier));
                                            return null;
                                        }
                                        // Register usage of the restricted function.
                                        CallsInfoOf(_currentFunction).UsesRestrictedItems.Add((name, CallItemType.Builtin, GetTkpos()));
                                        isBuiltin = true;
                                        break;
                                    }
                                }
                            }

                            // Recursively checks for the restricted function call.
                            if (_isSupportedFragOnlyFuncs && _currentFunction == "vertex" && _stages!.ContainsKey(_currentFunction) && !ValidateRestrictedFunc(name, CallsInfoOf(_currentFunction), isBuiltin))
                            {
                                return null;
                            }
                        }

                        if (!ValidateFunctionCall(block, functionInfo, func, out func.ReturnCache, out func.StructName, out var isCustomFunc))
                        {
                            SetError(Vformat("No matching function found for: '%s'.", funcname.Rname));
                            return null;
                        }
                        _completionClass = SubClassTag.Global; // Reset sub-class.
                        if (RecordSymbols)
                        {
                            RecordCall(identifierStart, identifierEnd, name, isCustomFunc && functionIndex >= 0 ? Shader.Vfunctions[functionIndex].Function : null, functionInfo);
                        }
                        if (functionIndex >= 0)
                        {
                            // Connect texture arguments, so we can cache in the
                            // argument what type of filter and repeat to use.

                            var callFunction = Shader.Vfunctions[functionIndex].Function;
                            if (callFunction != null)
                            {
                                func.ReturnCache = callFunction.GetDatatype();
                                func.StructName = callFunction.GetDatatypeName();
                                func.ReturnArraySize = callFunction.GetArraySize();

                                // Get current base function.
                                FunctionNode? baseFunction = null;
                                {
                                    var b = block;

                                    while (b != null)
                                    {
                                        if (b.ParentFunction != null)
                                        {
                                            baseFunction = b.ParentFunction;
                                            break;
                                        }
                                        else
                                        {
                                            b = b.ParentBlock;
                                        }
                                    }
                                }

                                if (baseFunction == null)
                                {
                                    return null; // Bug.
                                }

                                if (!ConnectCallArguments(functionInfo, func, callFunction, baseFunction, name, argCount, isCustomFunc))
                                {
                                    return null;
                                }
                            }
                        }
                        (_lastTokenStart, _lastTokenEnd) = savedCallSpan;
                        expr = func;
                        if (_checkWarnings && isCustomFunc)
                        {
                            var funcName = "";

                            if (block != null && block.ParentFunction != null)
                            {
                                funcName = block.ParentFunction.Name;
                            }

                            ParseUsedIdentifier(name, IdentifierType.Function, funcName);
                        }
                    }
                }
                else
                {
                    // An identifier.

                    _lastName = identifier;
                    _lastType = IdentifierType.Max;
                    SetTkpos(pos);
                    _lastTokenStart = identifierStart;
                    _lastTokenEnd = identifierEnd;

                    var r = IdentifierResult.Create();
                    r.DataType = DataType.Max;
                    var isLocal = false;

                    if (block != null && block.BlockTag != SubClassTag.Global)
                    {
                        var found = false;

                        foreach (var def in BuiltinFuncDefs)
                        {
                            if (def.Tag == block.BlockTag && def.Name == identifier)
                            {
                                found = true;
                                break;
                            }
                        }
                        if (!found)
                        {
                            SetError(Vformat("Unknown identifier in expression: '%s'.", identifier));
                            return null;
                        }
                    }
                    else
                    {
                        if (!FindIdentifier(block, false, functionInfo, identifier, ref r))
                        {
                            if (identifier is "SCREEN_TEXTURE" or "DEPTH_TEXTURE" or "NORMAL_ROUGHNESS_TEXTURE")
                            {
                                var nameLower = identifier.ToLowerInvariant();
                                SetError(Vformat("%s has been removed in favor of using hint_%s with a uniform.\nTo continue with minimal code changes add 'uniform sampler2D %s : hint_%s, filter_linear_mipmap;' near the top of your shader.", identifier, nameLower, identifier, nameLower));
                                return null;
                            }
                            SetError(Vformat("Unknown identifier in expression: '%s'.", identifier));
                            return null;
                        }
                        isConst = r.IsConst;
                        if (_isConstDecl && !isConst)
                        {
                            SetError("Expected constant expression.");
                            return null;
                        }
                        if (r.Type == IdentifierType.Function)
                        {
                            SetError(Vformat("Can't use function as identifier: '%s'.", identifier));
                            return null;
                        }
                        if (_checkWarnings)
                        {
                            ParseUsedIdentifier(identifier, r.Type, EnclosingFunctionName(block));
                        }
                        if (r.Type == IdentifierType.Varying)
                        {
                            var prevPos = GetTkpos();
                            var nextToken = GetToken();

                            // An array of varyings.
                            if (nextToken.Type == TokenType.BracketOpen)
                            {
                                GetToken(); // Pass constant.
                                GetToken(); // Pass TK_BRACKET_CLOSE.
                                nextToken = GetToken();
                            }
                            SetTkpos(prevPos);

                            var var = Shader.Varyings[identifier];
                            CallsInfoOf(_currentFunction).UsesRestrictedItems.Add((identifier, CallItemType.Varying, prevPos));

                            if (IsTokenOperatorAssign(nextToken.Type))
                            {
                                if (!ValidateVaryingAssign(var, out var error))
                                {
                                    SetError(error);
                                    return null;
                                }
                            }
                            else
                            {
                                if (var.Stage == VaryingStage.Unknown && var.Type < DataType.Int)
                                {
                                    if (_currentFunction == _varyingFunctionNames.Vertex)
                                    {
                                        SetError(Vformat("Varying with '%s' data type may only be used in the '%s' function.", GetDatatypeName(var.Type), "fragment"));
                                    }
                                    else
                                    {
                                        SetError(Vformat("Varying '%s' must be assigned in the '%s' function first.", identifier, "fragment"));
                                    }
                                    return null;
                                }
                            }
                        }
                        if (checkPositionWrite && r.Type == IdentifierType.BuiltinVar)
                        {
                            if (identifier == "POSITION")
                            {
                                // Check if the user wrote "POSITION = vec4(VERTEX," and warn if they did.
                                var prevPos = GetTkpos();
                                if (GetToken().Type == TokenType.OpAssign
                                    && GetToken().Type == TokenType.TypeVec4
                                    && GetToken().Type == TokenType.ParenthesisOpen
                                    && GetToken().Text == "VERTEX"
                                    && GetToken().Type == TokenType.Comma)
                                {
                                    var warnLine = _tkLine;
                                    SetTkpos(prevPos);
                                    AddWarning(ShaderWarning.Code.MagicPositionWrite, warnLine, "", identifierStart, identifierEnd);
                                }

                                // Reset the position so compiling can continue as normal.
                                SetTkpos(prevPos);
                            }
                        }
                        _lastType = isConst ? IdentifierType.Constant : r.Type;

                        isLocal = r.Type is IdentifierType.LocalVar or IdentifierType.FunctionArgument;

                        if (RecordSymbols)
                        {
                            RecordIdentifier(identifierStart, identifierEnd, identifier, block, r);
                        }
                    }

                    var dataType = r.DataType;
                    var arraySize = r.ArraySize;
                    var structName = r.StructName;

                    Node? indexExpression = null;
                    Node? callExpression = null;
                    Node? assignExpression = null;

                    if (arraySize > 0)
                    {
                        prepos = GetTkpos();
                        tk = GetToken();

                        if (tk.Type == TokenType.OpAssign)
                        {
                            if (isConst)
                            {
                                SetError("Constants cannot be modified.");
                                return null;
                            }
                            assignExpression = ParseArrayConstructor(block, functionInfo, dataType, structName, arraySize);
                            if (assignExpression == null)
                            {
                                return null;
                            }
                        }
                        else if (tk.Type == TokenType.Period)
                        {
                            _completionClass = SubClassTag.Array;
                            if (block != null)
                            {
                                block.BlockTag = SubClassTag.Array;
                            }
                            callExpression = ParseAndReduceExpression(block, functionInfo);
                            if (block != null)
                            {
                                block.BlockTag = SubClassTag.Global;
                            }
                            if (callExpression == null)
                            {
                                return null;
                            }
                        }
                        else if (tk.Type == TokenType.BracketOpen)
                        {
                            // Indexing.
                            indexExpression = ParseAndReduceExpression(block, functionInfo);
                            if (indexExpression == null)
                            {
                                return null;
                            }

                            if (indexExpression.GetArraySize() != 0 || (indexExpression.GetDatatype() != DataType.Int && indexExpression.GetDatatype() != DataType.Uint))
                            {
                                SetError("Only integer expressions are allowed for indexing.");
                                return null;
                            }

                            if (indexExpression.Type == NodeType.Constant)
                            {
                                var cnode = (ConstantNode)indexExpression;
                                if (cnode.Values.Count > 0)
                                {
                                    var value = cnode.Values[0].Sint;
                                    if (value < 0 || value >= arraySize)
                                    {
                                        SetError(Vformat("Index [%d] out of range [%d..%d].", value, 0, arraySize - 1));
                                        return null;
                                    }
                                }
                            }

                            tk = GetToken();
                            if (tk.Type != TokenType.BracketClose)
                            {
                                SetExpectedError("]");
                                return null;
                            }
                        }
                        else
                        {
                            SetTkpos(prepos);
                        }

                        expr = new ArrayNode
                        {
                            Name = identifier,
                            DatatypeCache = dataType,
                            StructName = structName,
                            IndexExpression = indexExpression,
                            CallExpression = callExpression,
                            AssignExpression = assignExpression,
                            IsConst = isConst,
                            ArraySize = arraySize,
                            IsLocal = isLocal,
                            Start = identifierStart,
                            End = _lastTokenEnd,
                        };
                    }
                    else
                    {
                        expr = new VariableNode
                        {
                            Name = identifier,
                            DatatypeCache = dataType,
                            IsConst = isConst,
                            StructName = structName,
                            IsLocal = isLocal,
                            Start = identifierStart,
                            End = identifierEnd,
                        };
                    }
                }
            }
            else if (tk.Type == TokenType.OpAdd)
            {
                continue; // This one does nothing.
            }
            else if (tk.Type is TokenType.OpSub or TokenType.OpNot or TokenType.OpBitInvert or TokenType.OpIncrement or TokenType.OpDecrement)
            {
                var op = tk.Type switch
                {
                    TokenType.OpSub => Operator.Negate,
                    TokenType.OpNot => Operator.Not,
                    TokenType.OpBitInvert => Operator.BitInvert,
                    TokenType.OpIncrement => Operator.Increment,
                    _ => Operator.Decrement,
                };

                expression.Add(OperatorExpression(op, tk));
                continue;
            }
            else
            {
                var valid = false;
                if (block != null && block.BlockType == BlockType.ForExpression && tk.Type == TokenType.ParenthesisClose)
                {
                    valid = true;
                    SetTkpos(prepos);

                    expr = new OperatorNode { Op = Operator.Empty };
                }
                if (!valid)
                {
                    if (tk.Type != TokenType.Semicolon)
                    {
                        SetError(Vformat("Expected expression, found: '%s'.", GetTokenText(tk)));
                        return null;
                    }
                    else
                    {
                        if (block == null || (block.BlockType != BlockType.ForInit && block.BlockType != BlockType.ForCondition))
                        {
                            if (_checkWarnings && HasWarning(ShaderWarning.FormattingErrorFlag))
                            {
                                AddLineWarning(ShaderWarning.Code.FormattingError, "Empty statement. Remove ';' to fix this warning.");
                            }
                        }
                        SetTkpos(prepos);

                        expr = new OperatorNode { Op = Operator.Empty };
                    }
                }
            }

            if (expr == null)
            {
                return null;
            }

            // OK now see what's NEXT to the operator..

            while (true)
            {
                var pos2 = GetTkpos();
                tk = GetToken();

                if (tk.Type == TokenType.Cursor)
                {
                    // Do nothing.
                }
                else if (tk.Type == TokenType.Period)
                {
                    var prevKeywordCompletionContext = _keywordCompletionContext;
                    _keywordCompletionContext = CfUnspecified;

                    var dt = expr.GetDatatype();
                    var st = expr.GetDatatypeName();

                    if (!expr.IsIndexed() && expr.GetArraySize() > 0)
                    {
                        _completionClass = SubClassTag.Array;
                        if (block != null)
                        {
                            block.BlockTag = SubClassTag.Array;
                        }
                        var callExpression = ParseAndReduceExpression(block, functionInfo);
                        if (block != null)
                        {
                            block.BlockTag = SubClassTag.Global;
                        }
                        if (callExpression == null)
                        {
                            return null;
                        }
                        expr = callExpression;
                        break;
                    }

                    var identCompletable = GetCompletableIdentifier(block, dt == DataType.Struct ? CompletionType.Struct : CompletionType.Index, out var ident);
                    var (identStart, identEnd) = (_lastTokenStart, _lastTokenEnd);
                    if (identCompletable)
                    {
                        if (dt == DataType.Struct)
                        {
                            _completionStruct = st;
                        }
                        else
                        {
                            _completionBase = dt;
                        }
                    }

                    if (ident.Length == 0)
                    {
                        SetError("Expected an identifier as a member.");
                        return null;
                    }

                    if (!ParseSwizzleOrMember(dt, st, ident, out var memberType, out var memberStructName, out var arraySize, out var repeated))
                    {
                        return null;
                    }

                    if (RecordSymbols && dt == DataType.Struct)
                    {
                        RecordMember(identStart, identEnd, st, ident);
                    }

                    var mn = new MemberNode
                    {
                        Basetype = dt,
                        BasetypeConst = isConst,
                        Datatype = memberType,
                        BaseStructName = st,
                        StructName = memberStructName,
                        ArraySize = arraySize,
                        Name = ident,
                        Owner = expr,
                        HasSwizzlingDuplicates = repeated,
                        Start = expr.Start,
                        End = _lastTokenEnd,
                    };

                    if (arraySize > 0)
                    {
                        var prevPos = GetTkpos();
                        tk = GetToken();
                        if (tk.Type == TokenType.OpAssign)
                        {
                            if (_lastType == IdentifierType.Constant)
                            {
                                SetError("Constants cannot be modified.");
                                return null;
                            }
                            var assignExpression = ParseArrayConstructor(block, functionInfo, memberType, memberStructName, arraySize);
                            if (assignExpression == null)
                            {
                                return null;
                            }
                            mn.AssignExpression = assignExpression;
                        }
                        else if (tk.Type == TokenType.Period)
                        {
                            _completionClass = SubClassTag.Array;
                            if (block != null)
                            {
                                block.BlockTag = SubClassTag.Array;
                            }
                            mn.CallExpression = ParseAndReduceExpression(block, functionInfo);
                            if (block != null)
                            {
                                block.BlockTag = SubClassTag.Global;
                            }
                            if (mn.CallExpression == null)
                            {
                                return null;
                            }
                        }
                        else if (tk.Type == TokenType.BracketOpen)
                        {
                            var indexExpression = ParseAndReduceExpression(block, functionInfo);
                            if (indexExpression == null)
                            {
                                return null;
                            }

                            if (indexExpression.GetArraySize() != 0 || (indexExpression.GetDatatype() != DataType.Int && indexExpression.GetDatatype() != DataType.Uint))
                            {
                                SetError("Only integer expressions are allowed for indexing.");
                                return null;
                            }

                            if (indexExpression.Type == NodeType.Constant)
                            {
                                var cnode = (ConstantNode)indexExpression;
                                if (cnode.Values.Count > 0)
                                {
                                    var value = cnode.Values[0].Sint;
                                    if (value < 0 || value >= arraySize)
                                    {
                                        SetError(Vformat("Index [%d] out of range [%d..%d].", value, 0, arraySize - 1));
                                        return null;
                                    }
                                }
                            }

                            tk = GetToken();
                            if (tk.Type != TokenType.BracketClose)
                            {
                                SetExpectedError("]");
                                return null;
                            }
                            mn.IndexExpression = indexExpression;
                        }
                        else
                        {
                            SetTkpos(prevPos);
                        }
                    }
                    expr = mn;

                    _keywordCompletionContext = prevKeywordCompletionContext;

                    // Todo: member (period) has priority over any operator, creates a subindexing expression in place.
                }
                else if (tk.Type == TokenType.BracketOpen)
                {
                    var index = ParseAndReduceExpression(block, functionInfo);
                    if (index == null)
                    {
                        return null;
                    }

                    if (index.GetArraySize() != 0 || (index.GetDatatype() != DataType.Int && index.GetDatatype() != DataType.Uint))
                    {
                        SetError("Only integer expressions are allowed for indexing.");
                        return null;
                    }

                    var memberType = DataType.Void;
                    var memberStructName = "";

                    if (expr.GetArraySize() > 0)
                    {
                        if (index.Type == NodeType.Constant)
                        {
                            var indexConstant = ((ConstantNode)index).Values[0].Uint;
                            if (indexConstant >= (uint)expr.GetArraySize())
                            {
                                SetError(Vformat("Index [%d] out of range [%d..%d].", indexConstant, 0, expr.GetArraySize() - 1));
                                return null;
                            }
                        }
                        memberType = expr.GetDatatype();
                        if (memberType == DataType.Struct)
                        {
                            memberStructName = expr.GetDatatypeName();
                        }
                    }
                    else
                    {
                        var indexed = expr.GetDatatype();
                        int count;
                        switch (indexed)
                        {
                            case DataType.Bvec2:
                            case DataType.Vec2:
                            case DataType.Ivec2:
                            case DataType.Uvec2:
                            case DataType.Mat2:
                                count = 2;
                                break;
                            case DataType.Bvec3:
                            case DataType.Vec3:
                            case DataType.Ivec3:
                            case DataType.Uvec3:
                            case DataType.Mat3:
                                count = 3;
                                break;
                            case DataType.Bvec4:
                            case DataType.Vec4:
                            case DataType.Ivec4:
                            case DataType.Uvec4:
                            case DataType.Mat4:
                                count = 4;
                                break;
                            default:
                                SetError(Vformat("An object of type '%s' can't be indexed.", indexed == DataType.Struct ? expr.GetDatatypeName() : GetDatatypeName(indexed)));
                                return null;
                        }

                        if (index.Type == NodeType.Constant)
                        {
                            var indexConstant = ((ConstantNode)index).Values[0].Uint;
                            if (indexConstant >= (uint)count)
                            {
                                SetError(Vformat("Index [%d] out of range [%d..%d].", indexConstant, 0, count - 1));
                                return null;
                            }
                        }

                        memberType = indexed switch
                        {
                            DataType.Bvec2 or DataType.Bvec3 or DataType.Bvec4 => DataType.Bool,
                            DataType.Vec2 or DataType.Vec3 or DataType.Vec4 => DataType.Float,
                            DataType.Ivec2 or DataType.Ivec3 or DataType.Ivec4 => DataType.Int,
                            DataType.Uvec2 or DataType.Uvec3 or DataType.Uvec4 => DataType.Uint,
                            DataType.Mat2 => DataType.Vec2,
                            DataType.Mat3 => DataType.Vec3,
                            _ => DataType.Vec4,
                        };
                    }
                    var op = new OperatorNode { Op = Operator.Index, ReturnCache = memberType, StructName = memberStructName, Start = expr.Start };
                    op.Arguments.Add(expr);
                    op.Arguments.Add(index);
                    expr = op;

                    tk = GetToken();
                    if (tk.Type != TokenType.BracketClose)
                    {
                        SetExpectedError("]");
                        return null;
                    }
                    op.End = tk.End;
                }
                else if (tk.Type is TokenType.OpIncrement or TokenType.OpDecrement)
                {
                    var op = new OperatorNode { Op = tk.Type == TokenType.OpDecrement ? Operator.PostDecrement : Operator.PostIncrement, Start = expr.Start, End = tk.End };
                    op.Arguments.Add(expr);

                    if (!ValidateOperator(block, functionInfo, op, out op.ReturnCache, out op.ReturnArraySize, out _))
                    {
                        SetError("Invalid base type for increment/decrement operator.");
                        return null;
                    }

                    if (!ValidateAssign(expr, functionInfo, out var error))
                    {
                        SetError(error);
                        return null;
                    }
                    expr = op;
                }
                else
                {
                    SetTkpos(pos2);
                    break;
                }
            }

            expression.Add(OperandExpression(expr));

            pos = GetTkpos();
            tk = GetToken();

            if (previousExpressionInfo != null && tk.Type == previousExpressionInfo.TtBreak && !previousExpressionInfo.IsLastExpr)
            {
                break;
            }

            if (IsTokenOperator(tk.Type))
            {
                var op = tk.Type switch
                {
                    TokenType.OpEqual => Operator.Equal,
                    TokenType.OpNotEqual => Operator.NotEqual,
                    TokenType.OpLess => Operator.Less,
                    TokenType.OpLessEqual => Operator.LessEqual,
                    TokenType.OpGreater => Operator.Greater,
                    TokenType.OpGreaterEqual => Operator.GreaterEqual,
                    TokenType.OpAnd => Operator.And,
                    TokenType.OpOr => Operator.Or,
                    TokenType.OpAdd => Operator.Add,
                    TokenType.OpSub => Operator.Sub,
                    TokenType.OpMul => Operator.Mul,
                    TokenType.OpDiv => Operator.Div,
                    TokenType.OpMod => Operator.Mod,
                    TokenType.OpShiftLeft => Operator.ShiftLeft,
                    TokenType.OpShiftRight => Operator.ShiftRight,
                    TokenType.OpAssign => Operator.Assign,
                    TokenType.OpAssignAdd => Operator.AssignAdd,
                    TokenType.OpAssignSub => Operator.AssignSub,
                    TokenType.OpAssignMul => Operator.AssignMul,
                    TokenType.OpAssignDiv => Operator.AssignDiv,
                    TokenType.OpAssignMod => Operator.AssignMod,
                    TokenType.OpAssignShiftLeft => Operator.AssignShiftLeft,
                    TokenType.OpAssignShiftRight => Operator.AssignShiftRight,
                    TokenType.OpAssignBitAnd => Operator.AssignBitAnd,
                    TokenType.OpAssignBitOr => Operator.AssignBitOr,
                    TokenType.OpAssignBitXor => Operator.AssignBitXor,
                    TokenType.OpBitAnd => Operator.BitAnd,
                    TokenType.OpBitOr => Operator.BitOr,
                    TokenType.OpBitXor => Operator.BitXor,
                    TokenType.Question => Operator.SelectIf,
                    TokenType.Colon => Operator.SelectElse,
                    _ => Operator.Max,
                };
                if (op == Operator.Max)
                {
                    SetError(Vformat("Invalid token for the operator: '%s'.", GetTokenText(tk)));
                    return null;
                }

                var o = OperatorExpression(op, tk);
                expression.Add(o);

                if (o.Op == Operator.SelectIf)
                {
                    var info = new ExpressionInfo { Expression = expression, TtBreak = TokenType.Colon };

                    expr = ParseAndReduceExpression(block, functionInfo, info);
                    if (expr == null)
                    {
                        return null;
                    }

                    expression.Add(new Expression { IsOp = true, Op = Operator.SelectElse, OpStart = _lastTokenStart, OpEnd = _lastTokenEnd });

                    info.IsLastExpr = previousExpressionInfo == null || previousExpressionInfo.IsLastExpr;

                    expr = ParseAndReduceExpression(block, functionInfo, info);
                    if (expr == null)
                    {
                        return null;
                    }

                    break;
                }
            }
            else
            {
                SetTkpos(pos); // Something else, so rollback and end.
                break;
            }
        }

        // Reduce the set set of expressions and place them in an operator tree, respecting precedence.

        while (expression.Count > 1)
        {
            var nextOp = -1;
            var minPriority = 0xFFFFF;
            var isUnary = false;
            var isTernary = false;

            for (var i = 0; i < expression.Count; i++)
            {
                if (!expression[i].IsOp)
                {
                    continue;
                }

                var unary = false;
                var ternary = false;
                var op = expression[i].Op;

                int priority;
                switch (op)
                {
                    case Operator.Equal:
                    case Operator.NotEqual:
                        priority = 8;
                        break;
                    case Operator.Less:
                    case Operator.LessEqual:
                    case Operator.Greater:
                    case Operator.GreaterEqual:
                        priority = 7;
                        break;
                    case Operator.And:
                        priority = 12;
                        break;
                    case Operator.Or:
                        priority = 14;
                        break;
                    case Operator.Not:
                    case Operator.Negate:
                        priority = 3;
                        unary = true;
                        break;
                    case Operator.Add:
                    case Operator.Sub:
                        priority = 5;
                        break;
                    case Operator.Mul:
                    case Operator.Div:
                    case Operator.Mod:
                        priority = 4;
                        break;
                    case Operator.ShiftLeft:
                    case Operator.ShiftRight:
                        priority = 6;
                        break;
                    case Operator.Assign:
                    case Operator.AssignAdd:
                    case Operator.AssignSub:
                    case Operator.AssignMul:
                    case Operator.AssignDiv:
                    case Operator.AssignMod:
                    case Operator.AssignShiftLeft:
                    case Operator.AssignShiftRight:
                    case Operator.AssignBitAnd:
                    case Operator.AssignBitOr:
                    case Operator.AssignBitXor:
                        priority = 16;
                        break;
                    case Operator.BitAnd:
                        priority = 9;
                        break;
                    case Operator.BitOr:
                        priority = 11;
                        break;
                    case Operator.BitXor:
                        priority = 10;
                        break;
                    case Operator.BitInvert:
                    case Operator.Increment:
                    case Operator.Decrement:
                        priority = 3;
                        unary = true;
                        break;
                    case Operator.SelectIf:
                    case Operator.SelectElse:
                        priority = 15;
                        ternary = true;
                        break;
                    default:
                        return null; // Unexpected operator.
                }

                if (_checkWarnings && HasWarning(ShaderWarning.FloatComparisonFlag) && op is Operator.Equal or Operator.NotEqual
                    && i > 0 && i + 1 < expression.Count
                    && !expression[i - 1].IsOp && !expression[i + 1].IsOp
                    && expression[i - 1].Node!.GetDatatype() == DataType.Float && expression[i + 1].Node!.GetDatatype() == DataType.Float)
                {
                    AddWarning(ShaderWarning.Code.FloatComparison, _tkLine, "", expression[i].OpStart, expression[i].OpEnd);
                }

                if (priority < minPriority)
                {
                    // < is used for left to right (default)
                    // <= is used for right to left
                    nextOp = i;
                    minPriority = priority;
                    isUnary = unary;
                    isTernary = ternary;
                }
            }

            if (nextOp == -1)
            {
                return null;
            }

            // OK! create operator..
            if (isUnary)
            {
                var exprPos = nextOp;
                while (expression[exprPos].IsOp)
                {
                    exprPos++;
                    if (exprPos == expression.Count)
                    {
                        // Can happen..
                        SetError("Unexpected end of expression.");
                        return null;
                    }
                }

                // Consecutively do unary operators.
                for (var i = exprPos - 1; i >= nextOp; i--)
                {
                    var operand = expression[i + 1].Node!;
                    var op = new OperatorNode { Op = expression[i].Op, Start = expression[i].OpStart, End = operand.End };

                    if (op.Op is Operator.Increment or Operator.Decrement && !ValidateAssign(operand, functionInfo, out var error))
                    {
                        SetError(error);
                        return null;
                    }
                    op.Arguments.Add(operand);

                    expression[i] = OperandExpression(op);

                    if (!ValidateOperator(block, functionInfo, op, out op.ReturnCache, out op.ReturnArraySize, out _))
                    {
                        if (_errorSet)
                        {
                            return null;
                        }

                        var at = "";
                        for (var j = 0; j < op.Arguments.Count; j++)
                        {
                            if (j > 0)
                            {
                                at += ", ";
                            }
                            at += GetDatatypeName(op.Arguments[j].GetDatatype());
                            if (!op.Arguments[j].IsIndexed() && op.Arguments[j].GetArraySize() > 0)
                            {
                                at += "[" + Itos(op.Arguments[j].GetArraySize()) + "]";
                            }
                        }
                        SetError(Vformat("Invalid arguments to unary operator '%s': %s.", GetOperatorText(op.Op), at));
                        return null;
                    }
                    expression[i] = OperandExpression(ReduceExpression(block, op));
                    expression.RemoveAt(i + 1);
                }
            }
            else if (isTernary)
            {
                if (nextOp < 1 || nextOp >= expression.Count - 1)
                {
                    SetParsingError();
                    return null;
                }

                if (nextOp + 2 >= expression.Count || !expression[nextOp + 2].IsOp || expression[nextOp + 2].Op != Operator.SelectElse)
                {
                    SetError("Missing matching ':' for select operator.");
                    return null;
                }

                var op = new OperatorNode { Op = expression[nextOp].Op };
                op.Arguments.Add(expression[nextOp - 1].Node!);
                op.Arguments.Add(expression[nextOp + 1].Node!);
                op.Arguments.Add(expression[nextOp + 3].Node!);
                op.Start = op.Arguments[0].Start;
                op.End = op.Arguments[2].End;

                expression[nextOp - 1] = OperandExpression(op);
                if (!ValidateOperator(block, functionInfo, op, out op.ReturnCache, out op.ReturnArraySize, out op.StructName))
                {
                    if (_errorSet)
                    {
                        return null;
                    }

                    var at = "";
                    for (var i = 0; i < op.Arguments.Count; i++)
                    {
                        if (i > 0)
                        {
                            at += ", ";
                        }
                        var dt = op.Arguments[i].GetDatatype();
                        at += dt == DataType.Struct ? op.Arguments[i].GetDatatypeName() : GetDatatypeName(dt);
                        if (!op.Arguments[i].IsIndexed() && op.Arguments[i].GetArraySize() > 0)
                        {
                            at += "[" + Itos(op.Arguments[i].GetArraySize()) + "]";
                        }
                    }
                    SetError(Vformat("Invalid argument to ternary operator: '%s'.", at));
                    return null;
                }

                for (var i = 0; i < 4; i++)
                {
                    expression.RemoveAt(nextOp);
                }
            }
            else
            {
                if (nextOp < 1 || nextOp >= expression.Count - 1)
                {
                    SetParsingError();
                    return null;
                }

                var op = new OperatorNode { Op = expression[nextOp].Op };

                if (expression[nextOp - 1].IsOp)
                {
                    SetParsingError();
                    return null;
                }

                if (IsOperatorAssign(op.Op))
                {
                    if (block != null && expression[nextOp - 1].Node!.Type == NodeType.Variable)
                    {
                        var vn = (VariableNode)expression[nextOp - 1].Node!;
                        block.UseOpEval = vn.IsConst;
                    }

                    if (!ValidateAssign(expression[nextOp - 1].Node!, functionInfo, out var assignMessage))
                    {
                        // The port's addition: the error is about what's assigned to.
                        var target = expression[nextOp - 1].Node!;
                        (_lastTokenStart, _lastTokenEnd) = target.Start >= 0 ? (target.Start, target.End) : (expression[nextOp].OpStart, expression[nextOp].OpEnd);
                        SetError(assignMessage);
                        return null;
                    }
                }

                if (expression[nextOp + 1].IsOp)
                {
                    // This is not invalid and can really appear
                    // but it becomes invalid anyway because no binary op
                    // can be followed by a unary op in a valid combination,
                    // due to how precedence works, unaries will always disappear first.
                    SetParsingError();
                    return null;
                }

                op.Arguments.Add(expression[nextOp - 1].Node!); // Expression goes as left.
                op.Arguments.Add(expression[nextOp + 1].Node!); // Next expression goes as right.
                op.Start = op.Arguments[0].Start;
                op.End = op.Arguments[1].End;
                expression[nextOp - 1] = OperandExpression(op);

                // Replace all 3 nodes by this operator and make it an expression.

                if (!ValidateOperator(block, functionInfo, op, out op.ReturnCache, out op.ReturnArraySize, out _))
                {
                    if (_errorSet)
                    {
                        return null;
                    }

                    var at = "";
                    for (var i = 0; i < op.Arguments.Count; i++)
                    {
                        if (i > 0)
                        {
                            at += ", ";
                        }
                        at += op.Arguments[i].GetDatatype() == DataType.Struct ? op.Arguments[i].GetDatatypeName() : GetDatatypeName(op.Arguments[i].GetDatatype());
                        if (!op.Arguments[i].IsIndexed() && op.Arguments[i].GetArraySize() > 0)
                        {
                            at += "[" + Itos(op.Arguments[i].GetArraySize()) + "]";
                        }
                    }
                    _lastTokenStart = expression[nextOp].OpStart;
                    _lastTokenEnd = expression[nextOp].OpEnd;
                    SetError(Vformat("Invalid arguments to operator '%s': '%s'.", GetOperatorText(op.Op), at));
                    return null;
                }

                expression.RemoveAt(nextOp);
                expression.RemoveAt(nextOp);
            }
        }

        if (block != null)
        {
            block.UseOpEval = true;
        }

        if (expression.Count == 0)
        {
            return null;
        }

        previousExpressionInfo?.Expression?.Add(expression[0]);

        return expression[0].Node;
    }

    // The member and swizzle part of Godot's _parse_expression (the TK_PERIOD case).
    private bool ParseSwizzleOrMember(DataType dt, string st, string ident, out DataType memberType, out string memberStructName, out int arraySize, out bool repeated)
    {
        var ok = true;
        repeated = false;
        memberType = DataType.Void;
        memberStructName = "";
        arraySize = 0;

        var positionSymbols = new HashSet<char>();
        var colorSymbols = new HashSet<char>();
        var textureSymbols = new HashSet<char>();

        var mixError = false;

        string colorSet;
        string positionSet;
        string textureSet;
        int baseOffset;

        switch (dt)
        {
            case DataType.Struct:
            {
                ok = false;
                if (Shader.Structs.TryGetValue(st, out var shaderStruct))
                {
                    foreach (var e in shaderStruct.ShaderStructNode!.Members)
                    {
                        if (e.Name == ident)
                        {
                            memberType = e.Datatype;
                            arraySize = e.ArraySize;
                            if (memberType == DataType.Struct)
                            {
                                memberStructName = e.StructName;
                            }
                            ok = true;
                            break;
                        }
                    }
                }
                goto Done;
            }
            case DataType.Bvec2:
            case DataType.Ivec2:
            case DataType.Uvec2:
            case DataType.Vec2:
                colorSet = "rg";
                positionSet = "xy";
                textureSet = "st";
                baseOffset = 2;
                break;
            case DataType.Bvec3:
            case DataType.Ivec3:
            case DataType.Uvec3:
            case DataType.Vec3:
                colorSet = "rgb";
                positionSet = "xyz";
                textureSet = "stp";
                baseOffset = 3;
                break;
            case DataType.Bvec4:
            case DataType.Ivec4:
            case DataType.Uvec4:
            case DataType.Vec4:
                colorSet = "rgba";
                positionSet = "xyzw";
                textureSet = "stpq";
                baseOffset = 4;
                break;
            default:
                ok = false;
                goto Done;
        }

        {
            var l = ident.Length;
            if (l >= 1 && l <= 4)
            {
                // Godot: a swizzle of length l of a vecN is the vec type l - N steps away (scalar for one).
                memberType = (DataType)((int)dt + (l - baseOffset));
            }
            else
            {
                ok = false;
                goto Done;
            }

            foreach (var c in ident)
            {
                if (colorSet.Contains(c, StringComparison.Ordinal))
                {
                    if (positionSymbols.Count > 0 || textureSymbols.Count > 0)
                    {
                        mixError = true;
                        continue;
                    }
                    if (!colorSymbols.Add(c))
                    {
                        repeated = true;
                    }
                }
                else if (positionSet.Contains(c, StringComparison.Ordinal))
                {
                    if (colorSymbols.Count > 0 || textureSymbols.Count > 0)
                    {
                        mixError = true;
                        continue;
                    }
                    if (!positionSymbols.Add(c))
                    {
                        repeated = true;
                    }
                }
                else if (textureSet.Contains(c, StringComparison.Ordinal))
                {
                    if (colorSymbols.Count > 0 || positionSymbols.Count > 0)
                    {
                        mixError = true;
                        continue;
                    }
                    if (!textureSymbols.Add(c))
                    {
                        repeated = true;
                    }
                }
                else
                {
                    ok = false;
                }
            }
        }

    Done:
        if (mixError)
        {
            SetError(Vformat("Cannot combine symbols from different sets in expression '.%s'.", ident));
            return false;
        }

        if (!ok)
        {
            SetError(Vformat("Invalid member for '%s' expression: '.%s'.", dt == DataType.Struct ? st : GetDatatypeName(dt), ident));
            return false;
        }

        return true;
    }

    // The custom function call part of Godot's _parse_expression: connects texture arguments and checks the arguments'
    // qualifiers.
    private bool ConnectCallArguments(FunctionInfo functionInfo, OperatorNode func, FunctionNode callFunction, FunctionNode baseFunction, string name, int argCount, bool isCustomFunc)
    {
        _ = isCustomFunc;
        for (var i = 0; i < callFunction.Arguments.Count; i++)
        {
            var argidx = i + 1;
            if (argidx >= argCount)
            {
                break;
            }
            var error = false;
            var n = func.Arguments[argidx];
            var argQual = callFunction.Arguments[i].Qualifier;
            var isOutArg = argQual != ArgumentQualifier.In;

            if (n.Type is NodeType.Variable or NodeType.Array)
            {
                var varname = n.Type == NodeType.Variable ? ((VariableNode)n).Name : ((ArrayNode)n).Name;

                if (Shader.Varyings.TryGetValue(varname, out var varying))
                {
                    switch (varying.Stage)
                    {
                        case VaryingStage.Unknown:
                            if (isOutArg)
                            {
                                error = true;
                            }
                            break;
                        case VaryingStage.Vertex:
                            if (isOutArg && _currentFunction != _varyingFunctionNames.Vertex)
                            {
                                // inout/out
                                error = true;
                            }
                            break;
                        case VaryingStage.Fragment:
                            if (!isOutArg)
                            {
                                if (_currentFunction != _varyingFunctionNames.Fragment && _currentFunction != _varyingFunctionNames.Light)
                                {
                                    error = true;
                                }
                            }
                            else if (_currentFunction != _varyingFunctionNames.Fragment)
                            {
                                // inout/out
                                error = true;
                            }
                            break;
                    }

                    if (error)
                    {
                        SetError(Vformat("Varying '%s' cannot be passed for the '%s' parameter in that context.", varname, GetQualifierStr(argQual)));
                        return false;
                    }
                }
            }

            var isConstArg = callFunction.Arguments[i].IsConst;

            if (isConstArg || isOutArg)
            {
                var varname = "";

                if (n.Type is NodeType.Constant or NodeType.Operator or NodeType.ArrayConstruct)
                {
                    if (!isConstArg)
                    {
                        error = true;
                    }
                }
                else if (n.Type == NodeType.Array)
                {
                    var an = (ArrayNode)n;
                    if (!isConstArg && (an.CallExpression != null || an.IsConst))
                    {
                        error = true;
                    }
                    varname = an.Name;
                }
                else if (n.Type == NodeType.Variable)
                {
                    var vn = (VariableNode)n;
                    if (vn.IsConst && !isConstArg)
                    {
                        error = true;
                    }
                    varname = vn.Name;
                }
                else if (n.Type == NodeType.Member)
                {
                    var mn = (MemberNode)n;
                    if (mn.BasetypeConst && isOutArg)
                    {
                        error = true;
                    }
                }
                if (!error && varname.Length > 0)
                {
                    if (Shader.Constants.ContainsKey(varname))
                    {
                        error = true;
                    }
                    else if (Shader.Uniforms.ContainsKey(varname))
                    {
                        error = true;
                    }
                    else if (functionInfo.BuiltIns.TryGetValue(varname, out var info))
                    {
                        if (info.Constant)
                        {
                            error = true;
                        }
                    }
                }

                if (error)
                {
                    SetError(Vformat("A constant value cannot be passed for the '%s' parameter.", GetQualifierStr(argQual)));
                    return false;
                }
            }
            if (IsSamplerType(callFunction.Arguments[i].Type))
            {
                // Let's see where our argument comes from.
                var varname = "";
                if (n.Type == NodeType.Variable)
                {
                    varname = ((VariableNode)n).Name;
                }
                else if (n.Type == NodeType.Array)
                {
                    varname = ((ArrayNode)n).Name;
                }

                if (Shader.Uniforms.TryGetValue(varname, out var u))
                {
                    // Being sampler, this either comes from a uniform.
                    if (u.Type != callFunction.Arguments[i].Type)
                    {
                        continue; // This should have been validated previously.
                    }

                    // Godot checks multiview samplers here when XR shaders are enabled (off by default).

                    // Propagate.
                    if (!PropagateFunctionCallSamplerUniformSettings(name, i, u.Filter, u.Repeat, u.Hint))
                    {
                        return false;
                    }
                }
                else if (functionInfo.BuiltIns.ContainsKey(varname))
                {
                    if (isCustomFunc && varname == "RADIANCE")
                    {
                        SetError("Unable to pass RADIANCE texture sampler as a parameter to a custom function. Consider sampling it in the main function and then passing the vector result to the custom function.");
                        return false;
                    }

                    // A built-in.
                    if (!PropagateFunctionCallSamplerBuiltinReference(name, i, varname))
                    {
                        return false;
                    }
                }
                else
                {
                    // Or this comes from an argument, but nothing else can be a sampler.
                    foreach (var argument in baseFunction.Arguments)
                    {
                        if (argument.Name == varname)
                        {
                            if (!argument.TexArgumentConnect.TryGetValue(callFunction.Name, out var connect))
                            {
                                connect = [];
                                argument.TexArgumentConnect[callFunction.Name] = connect;
                            }
                            connect.Add(i);
                            break;
                        }
                    }
                }
            }
        }
        return true;
    }

    private Node ReduceExpression(BlockNode? block, Node node)
    {
        if (node.Type != NodeType.Operator)
        {
            return node;
        }

        // For now only reduce simple constructors.
        var op = (OperatorNode)node;

        if (op.Op == Operator.Construct)
        {
            if (op.Arguments[0].Type != NodeType.Variable)
            {
                return node;
            }

            var type = op.GetDatatype();
            var baseType = GetScalarType(type);
            var cardinality = GetCardinality(type);

            List<Scalar> values = [];

            for (var i = 1; i < op.Arguments.Count; i++)
            {
                op.Arguments[i] = ReduceExpression(block, op.Arguments[i]);
                if (op.Arguments[i].Type == NodeType.Constant)
                {
                    var cn = (ConstantNode)op.Arguments[i];

                    if (GetScalarType(cn.Datatype) == baseType)
                    {
                        values.AddRange(cn.Values);
                    }
                    else if (GetScalarType(cn.Datatype) == cn.Datatype)
                    {
                        var v = new Scalar[1];
                        if (!ConvertConstant(cn, baseType, v))
                        {
                            return node;
                        }
                        values.Add(v[0]);
                    }
                    else
                    {
                        return node;
                    }
                }
                else
                {
                    return node;
                }
            }

            if (values.Count == 1)
            {
                if (type >= DataType.Mat2 && type <= DataType.Mat4)
                {
                    var value = values[0];
                    var zero = Scalar.FromReal(0.0f);
                    var size = 2 + (type - DataType.Mat2);

                    values.Clear();
                    for (var i = 0; i < size; i++)
                    {
                        for (var j = 0; j < size; j++)
                        {
                            values.Add(i == j ? value : zero);
                        }
                    }
                }
                else
                {
                    var value = values[0];
                    for (var i = 1; i < cardinality; i++)
                    {
                        values.Add(value);
                    }
                }
            }
            else if (values.Count != cardinality)
            {
                // Godot: "Failed to reduce expression, values and cardinality mismatch."
                return node;
            }

            return new ConstantNode { Datatype = op.GetDatatype(), Values = values, Start = op.Start, End = op.End };
        }
        else if (op.Op == Operator.Negate)
        {
            op.Arguments[0] = ReduceExpression(block, op.Arguments[0]);
            if (op.Arguments[0].Type == NodeType.Constant)
            {
                var cn = (ConstantNode)op.Arguments[0];

                var baseType = GetScalarType(cn.Datatype);

                List<Scalar> values = [];

                foreach (var value in cn.Values)
                {
                    var nv = default(Scalar);
                    switch (baseType)
                    {
                        case DataType.Bool:
                            nv.Boolean = !value.Boolean;
                            break;
                        case DataType.Int:
                            nv.Sint = unchecked(-value.Sint);
                            break;
                        case DataType.Uint:
                            // Intentionally wrap the unsigned int value, because GLSL does.
                            nv.Uint = unchecked(0 - value.Uint);
                            break;
                        case DataType.Float:
                            nv.Real = -value.Real;
                            break;
                    }

                    values.Add(nv);
                }

                cn.Values = values;
                cn.Start = op.Start;
                return cn;
            }
        }

        return node;
    }

    private Node? ParseAndReduceExpression(BlockNode? block, FunctionInfo functionInfo, ExpressionInfo? previousExpressionInfo = null)
    {
        var expr = ParseExpression(block, functionInfo, previousExpressionInfo);
        if (expr == null)
        {
            // Errored.
            return null;
        }

        expr = ReduceExpression(block, expr);

        return expr;
    }
}
