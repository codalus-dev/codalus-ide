// Ported from Godot Engine's servers/rendering/shader_language.cpp, tag 4.8-stable (_parse_block).
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// Statements: local variables and constants, blocks, if, switch/case/default, while, do, for, return, discard, break,
// continue and expressions. Nothing is left out.

namespace Codalus.GDScript.Shaders;

internal sealed partial class ShaderLanguage
{
    private GodotError ParseBlock(BlockNode block, FunctionInfo functionInfo, bool justOne = false, bool canBreak = false, bool canContinue = false)
    {
        while (true)
        {
            var pos = GetTkpos();
            var tk = GetToken();
            var statementStart = tk.Start;

            if (block.BlockType == BlockType.Switch)
            {
                if (tk.Type != TokenType.CfCase && tk.Type != TokenType.CfDefault && tk.Type != TokenType.CurlyBracketClose)
                {
                    SetError(Vformat("A switch may only contain '%s' and '%s' blocks.", "case", "default"));
                    return GodotError.ParseError;
                }
            }

            var isStruct = false;
            RecordStructType(tk);
            if (Shader.Structs.ContainsKey(tk.Text))
            {
                var probe = IdentifierResult.Create();
                isStruct = !FindIdentifier(block, false, functionInfo, tk.Text, ref probe);
            }
            var isVarInit = false;
            var isCondition = false;

            if (tk.Type == TokenType.CurlyBracketClose)
            {
                // End of block.
                if (justOne)
                {
                    SetExpectedError("}");
                    return GodotError.ParseError;
                }

                return GodotError.Ok;
            }
            else if (tk.Type == TokenType.Const || IsTokenPrecision(tk.Type) || IsTokenNonvoidDatatype(tk.Type) || isStruct)
            {
                isVarInit = true;

                var structName = "";
                if (isStruct)
                {
                    structName = tk.Text;
                    if (_checkWarnings && HasWarning(ShaderWarning.UnusedStructFlag) && _usedStructs.TryGetValue(structName, out var structUsage))
                    {
                        structUsage.Used = true;
                    }
                }
                const uint precisionFlag = CfPrecisionModifier;

                _keywordCompletionContext = CfDatatype;
                if (!IsTokenPrecision(tk.Type))
                {
                    if (!isStruct)
                    {
                        _keywordCompletionContext |= precisionFlag;
                    }
                }

                var isConst = false;

                if (tk.Type == TokenType.Const)
                {
                    isConst = true;
                    tk = GetToken();

                    if (!isStruct)
                    {
                        isStruct = Shader.Structs.ContainsKey(tk.Text); // Check again.
                        structName = tk.Text;
                    }
                }

                var precision = DataPrecision.Default;
                if (IsTokenPrecision(tk.Type))
                {
                    precision = GetTokenPrecision(tk.Type);
                    tk = GetToken();

                    if (!isStruct)
                    {
                        isStruct = Shader.Structs.ContainsKey(tk.Text); // Check again.
                    }

                    if ((_keywordCompletionContext & precisionFlag) != 0)
                    {
                        _keywordCompletionContext ^= precisionFlag;
                    }
                }

                if (isConst && LookupNext(out var next))
                {
                    if (IsTokenPrecision(next.Type))
                    {
                        _keywordCompletionContext = CfUnspecified;
                    }
                    if (IsTokenDatatype(next.Type))
                    {
                        _keywordCompletionContext ^= CfDatatype;
                    }
                }

                if (precision != DataPrecision.Default)
                {
                    if (!IsTokenNonvoidDatatype(tk.Type))
                    {
                        SetError("Expected variable type after precision modifier.");
                        return GodotError.ParseError;
                    }
                }

                if (!isStruct)
                {
                    if (!IsTokenVariableDatatype(tk.Type))
                    {
                        SetError("Invalid variable type (samplers are not allowed).");
                        return GodotError.ParseError;
                    }
                }

                var type = isStruct ? DataType.Struct : GetTokenDatatype(tk.Type);

                if (precision != DataPrecision.Default && ValidatePrecision(type, precision) != GodotError.Ok)
                {
                    return GodotError.ParseError;
                }

                _keywordCompletionContext = CfUnspecified;

                var arraySize = 0;
                var fixedArraySize = false;
                var first = true;

                var vdnode = new VariableDeclarationNode { Precision = precision, IsConst = isConst, Start = statementStart };
                if (isStruct)
                {
                    vdnode.StructName = structName;
                    vdnode.Datatype = DataType.Struct;
                }
                else
                {
                    vdnode.Datatype = type;
                }

                do
                {
                    var unknownSize = false;
                    var decl = new Declaration();

                    tk = GetToken();

                    if (first)
                    {
                        first = false;

                        if (tk.Type != TokenType.Identifier && tk.Type != TokenType.BracketOpen)
                        {
                            SetError("Expected an identifier or '[' after type.");
                            return GodotError.ParseError;
                        }

                        if (tk.Type == TokenType.BracketOpen)
                        {
                            var error = ParseArraySize(block, functionInfo, false, out decl.SizeExpression, ref arraySize, ref unknownSize);
                            if (error != GodotError.Ok)
                            {
                                return error;
                            }
                            decl.Size = (uint)arraySize;

                            fixedArraySize = true;
                            tk = GetToken();
                        }
                    }

                    if (tk.Type != TokenType.Identifier)
                    {
                        SetError("Expected an identifier.");
                        return GodotError.ParseError;
                    }

                    var name = tk.Text;
                    var existing = IdentifierResult.Create();
                    if (FindIdentifier(block, true, functionInfo, name, ref existing))
                    {
                        if (existing.Type != IdentifierType.Function)
                        {
                            SetRedefinitionError(name);
                            return GodotError.ParseError;
                        }
                    }
                    decl.Name = name;
                    decl.NameStart = tk.Start;
                    decl.NameEnd = tk.End;

                    if (_checkWarnings && HasWarning(ShaderWarning.UnusedLocalVariableFlag))
                    {
                        var b = block;
                        while (b != null && b.ParentFunction == null)
                        {
                            b = b.ParentBlock;
                        }
                        var parentFunction = b?.ParentFunction;
                        if (parentFunction != null)
                        {
                            var funcName = parentFunction.Name;

                            if (!_usedLocalVars.TryGetValue(funcName, out var locals))
                            {
                                locals = new Dictionary<string, Usage>(StringComparer.Ordinal);
                                _usedLocalVars[funcName] = locals;
                            }

                            locals[name] = new Usage(_tkLine) { Start = tk.Start, End = tk.End };
                        }
                    }
                    _isConstDecl = isConst;

                    var var = new BlockVariable
                    {
                        Type = type,
                        Precision = precision,
                        Line = _tkLine,
                        ArraySize = arraySize,
                        IsConst = isConst,
                        StructName = structName,
                        Start = tk.Start,
                        End = tk.End,
                    };

                    tk = GetToken();

                    if (tk.Type == TokenType.BracketOpen)
                    {
                        var error = ParseArraySize(block, functionInfo, false, out decl.SizeExpression, ref var.ArraySize, ref unknownSize);
                        if (error != GodotError.Ok)
                        {
                            return error;
                        }

                        decl.Size = (uint)var.ArraySize;
                        arraySize = var.ArraySize;

                        tk = GetToken();
                    }
                    if (var.Type == DataType.Bool)
                    {
                        _keywordCompletionContext = CfBoolean;
                    }
                    if (var.ArraySize > 0 || unknownSize)
                    {
                        var fullDef = false;

                        if (tk.Type == TokenType.OpAssign)
                        {
                            var prevPos = GetTkpos();
                            tk = GetToken();

                            if (tk.Type == TokenType.Identifier)
                            {
                                // A function call array initialization.
                                SetTkpos(prevPos);
                                var n = ParseAndReduceExpression(block, functionInfo);

                                if (n == null)
                                {
                                    SetError("Expected array initializer.");
                                    return GodotError.ParseError;
                                }
                                else
                                {
                                    if (unknownSize)
                                    {
                                        decl.Size = (uint)n.GetArraySize();
                                        var.ArraySize = n.GetArraySize();
                                    }

                                    if (!CompareDatatypes(var.Type, var.StructName, var.ArraySize, n.GetDatatype(), n.GetDatatypeName(), n.GetArraySize(), n))
                                    {
                                        return GodotError.ParseError;
                                    }

                                    decl.SingleExpression = true;
                                    decl.Initializer.Add(n);
                                }

                                tk = GetToken();
                            }
                            else
                            {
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

                                    DataType type2;
                                    var structName2 = "";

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

                                    if (precision2 != DataPrecision.Default && ValidatePrecision(type2, precision2) != GodotError.Ok)
                                    {
                                        return GodotError.ParseError;
                                    }

                                    var arraySize2 = 0;

                                    tk = GetToken();
                                    if (tk.Type == TokenType.BracketOpen)
                                    {
                                        var isUnknownSize = false;
                                        var error = ParseArraySize(block, functionInfo, false, out _, ref arraySize2, ref isUnknownSize);
                                        if (error != GodotError.Ok)
                                        {
                                            return error;
                                        }
                                        if (isUnknownSize)
                                        {
                                            arraySize2 = var.ArraySize;
                                        }
                                        tk = GetToken();
                                    }
                                    else
                                    {
                                        SetExpectedError("[");
                                        return GodotError.ParseError;
                                    }

                                    if (precision != precision2 || type != type2 || structName != structName2 || var.ArraySize != arraySize2)
                                    {
                                        var from = "";
                                        if (precision2 != DataPrecision.Default)
                                        {
                                            from += GetPrecisionName(precision2);
                                            from += " ";
                                        }
                                        from += type2 == DataType.Struct ? structName2 : GetDatatypeName(type2);
                                        from += "[";
                                        from += Itos(arraySize2);
                                        from += "]'";

                                        var to = "";
                                        if (precision != DataPrecision.Default)
                                        {
                                            to += GetPrecisionName(precision);
                                            to += " ";
                                        }
                                        to += type == DataType.Struct ? structName : GetDatatypeName(type);
                                        to += "[";
                                        to += Itos(var.ArraySize);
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
                                        var n = ParseAndReduceExpression(block, functionInfo);
                                        if (n == null)
                                        {
                                            return GodotError.ParseError;
                                        }

                                        if (isConst && n.Type == NodeType.Operator && ((OperatorNode)n).Op == Operator.Call)
                                        {
                                            SetError("Expected a constant expression.");
                                            return GodotError.ParseError;
                                        }

                                        if (!CompareDatatypes(var.Type, structName, 0, n.GetDatatype(), n.GetDatatypeName(), 0, n))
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
                                        var.ArraySize = decl.Initializer.Count;
                                    }
                                    else if (decl.Initializer.Count != var.ArraySize)
                                    {
                                        SetError(Vformat("Array size mismatch. Expected %d elements (found %d).", var.ArraySize, decl.Initializer.Count));
                                        return GodotError.ParseError;
                                    }
                                    tk = GetToken();
                                }
                                else
                                {
                                    SetExpectedError("(");
                                    return GodotError.ParseError;
                                }
                            }
                        }
                        else
                        {
                            if (unknownSize)
                            {
                                SetError("Expected array initialization.");
                                return GodotError.ParseError;
                            }
                            if (isConst)
                            {
                                SetError("Expected initialization of constant.");
                                return GodotError.ParseError;
                            }
                        }

                        arraySize = var.ArraySize;
                    }
                    else if (tk.Type == TokenType.OpAssign)
                    {
                        block.UseOpEval = isConst;

                        // Variable created with assignment! Must parse an expression.
                        var n = ParseAndReduceExpression(block, functionInfo);
                        if (n == null)
                        {
                            return GodotError.ParseError;
                        }
                        if (isConst && n.Type == NodeType.Operator && ((OperatorNode)n).Op == Operator.Call)
                        {
                            var op = (OperatorNode)n;
                            for (var i = 1; i < op.Arguments.Count; i++)
                            {
                                if (!CheckNodeConstness(op.Arguments[i]))
                                {
                                    SetError(Vformat("Expected constant expression for argument %d of function call after '='.", i - 1));
                                    return GodotError.ParseError;
                                }
                            }
                        }

                        if (isConst)
                        {
                            var.Values = n.GetValues();
                        }

                        if (!CompareDatatypes(var.Type, var.StructName, var.ArraySize, n.GetDatatype(), n.GetDatatypeName(), n.GetArraySize(), n))
                        {
                            return GodotError.ParseError;
                        }

                        decl.Initializer.Add(n);
                        tk = GetToken();
                    }
                    else
                    {
                        if (isConst)
                        {
                            SetError("Expected initialization of constant.");
                            return GodotError.ParseError;
                        }
                    }

                    vdnode.Declarations.Add(decl);
                    block.Variables[name] = var;
                    _isConstDecl = false;

                    if (!fixedArraySize)
                    {
                        arraySize = 0;
                    }

                    if (tk.Type == TokenType.Semicolon)
                    {
                        break;
                    }
                    else if (tk.Type != TokenType.Comma)
                    {
                        SetExpectedError(",", ";");
                        return GodotError.ParseError;
                    }
                }
                while (tk.Type == TokenType.Comma); // Another variable.

                _keywordCompletionContext = CfBlock;
                vdnode.End = tk.End;
                block.Statements.Add(vdnode);
            }
            else if (tk.Type == TokenType.CurlyBracketOpen)
            {
                // A sub block, just because..
                var subBlock = new BlockNode { ParentBlock = block, Start = tk.Start };
                if (ParseBlock(subBlock, functionInfo, false, canBreak, canContinue) != GodotError.Ok)
                {
                    return GodotError.ParseError;
                }
                subBlock.End = _lastTokenEnd;
                block.Statements.Add(subBlock);
            }
            else if (tk.Type == TokenType.CfIf)
            {
                // if () {}
                tk = GetToken();
                if (tk.Type != TokenType.ParenthesisOpen)
                {
                    SetExpectedAfterError("(", "if");
                    return GodotError.ParseError;
                }

                var cf = new ControlFlowNode { FlowOp = FlowOperation.If, Start = statementStart };
                _keywordCompletionContext = CfIfDecl;
                var n = ParseAndReduceExpression(block, functionInfo);
                if (n == null)
                {
                    return GodotError.ParseError;
                }
                _keywordCompletionContext = CfBlock;

                if (n.GetDatatype() != DataType.Bool)
                {
                    SetError("Expected a boolean expression.");
                    return GodotError.ParseError;
                }

                tk = GetToken();
                if (tk.Type != TokenType.ParenthesisClose)
                {
                    SetExpectedError(")");
                    return GodotError.ParseError;
                }

                var ifBlock = new BlockNode { ParentBlock = block };
                cf.Expressions.Add(n);
                cf.Blocks.Add(ifBlock);
                block.Statements.Add(cf);

                var err = ParseBlock(ifBlock, functionInfo, true, canBreak, canContinue);
                if (err != GodotError.Ok)
                {
                    return err;
                }

                pos = GetTkpos();
                tk = GetToken();
                if (tk.Type == TokenType.CfElse)
                {
                    var elseBlock = new BlockNode { ParentBlock = block };
                    cf.Blocks.Add(elseBlock);
                    err = ParseBlock(elseBlock, functionInfo, true, canBreak, canContinue);
                    if (err != GodotError.Ok)
                    {
                        return err;
                    }
                }
                else
                {
                    SetTkpos(pos); // Rollback.
                }
                cf.End = _lastTokenEnd;
            }
            else if (tk.Type == TokenType.CfSwitch)
            {
                // switch() {}
                tk = GetToken();
                if (tk.Type != TokenType.ParenthesisOpen)
                {
                    SetExpectedAfterError("(", "switch");
                    return GodotError.ParseError;
                }
                var cf = new ControlFlowNode { FlowOp = FlowOperation.Switch, Start = statementStart };
                var n = ParseAndReduceExpression(block, functionInfo);
                if (n == null)
                {
                    return GodotError.ParseError;
                }
                var dataType = n.GetDatatype();
                if (dataType != DataType.Int && dataType != DataType.Uint)
                {
                    SetError("Expected an integer or unsigned integer expression.");
                    return GodotError.ParseError;
                }
                tk = GetToken();
                if (tk.Type != TokenType.ParenthesisClose)
                {
                    SetExpectedError(")");
                    return GodotError.ParseError;
                }
                tk = GetToken();
                if (tk.Type != TokenType.CurlyBracketOpen)
                {
                    SetExpectedAfterError("{", "switch");
                    return GodotError.ParseError;
                }
                var switchBlock = new BlockNode { BlockType = BlockType.Switch, ParentBlock = block, ExpectedType = dataType };
                cf.Expressions.Add(n);
                cf.Blocks.Add(switchBlock);
                block.Statements.Add(cf);

                pos = GetTkpos();
                tk = GetToken();
                var hasDefault = false;
                if (tk.Type is TokenType.CfCase or TokenType.CfDefault)
                {
                    if (tk.Type == TokenType.CfDefault)
                    {
                        hasDefault = true;
                    }
                    SetTkpos(pos);
                }
                else
                {
                    SetExpectedError("case", "default");
                    return GodotError.ParseError;
                }

                while (true)
                {
                    // Go-through multiple cases.
                    if (ParseBlock(switchBlock, functionInfo, true, true, false) != GodotError.Ok)
                    {
                        return GodotError.ParseError;
                    }
                    pos = GetTkpos();
                    tk = GetToken();
                    if (tk.Type == TokenType.CfCase)
                    {
                        SetTkpos(pos);
                        continue;
                    }
                    else if (tk.Type == TokenType.CfDefault)
                    {
                        if (hasDefault)
                        {
                            SetError("Default case must be defined only once.");
                            return GodotError.ParseError;
                        }
                        hasDefault = true;
                        SetTkpos(pos);
                        continue;
                    }
                    else
                    {
                        break;
                    }
                }
                cf.End = _lastTokenEnd;
            }
            else if (tk.Type == TokenType.CfCase)
            {
                // case x : break; | return;

                if (block.BlockType == BlockType.Case)
                {
                    SetTkpos(pos);
                    return GodotError.Ok;
                }

                if (block.BlockType != BlockType.Switch)
                {
                    SetError(Vformat("'%s' must be placed within a '%s' block.", "case", "switch"));
                    return GodotError.ParseError;
                }

                tk = GetToken();

                var sign = 1;

                if (tk.Type == TokenType.OpSub)
                {
                    sign = -1;
                    tk = GetToken();
                }

                Node n;

                if (!tk.IsIntegerConstant())
                {
                    var correctConstantExpression = false;

                    if (tk.Type == TokenType.Identifier)
                    {
                        var r = IdentifierResult.Create();
                        var found = FindIdentifier(block, false, functionInfo, tk.Text, ref r);
                        if (!found)
                        {
                            SetError(Vformat("Undefined identifier '%s' in a case label.", tk.Text));
                            return GodotError.ParseError;
                        }
                        if (r.IsConst && r.DataType == block.ExpectedType)
                        {
                            correctConstantExpression = true;
                        }
                    }

                    if (!correctConstantExpression)
                    {
                        if (block.ExpectedType == DataType.Uint)
                        {
                            SetError("Expected an unsigned integer constant.");
                        }
                        else
                        {
                            SetError("Expected an integer constant.");
                        }
                        return GodotError.ParseError;
                    }

                    var vn = new VariableNode { Name = tk.Text, Start = tk.Start, End = tk.End };
                    {
                        var r = IdentifierResult.Create();
                        FindIdentifier(block, false, functionInfo, vn.Name, ref r, true);
                        var v = r.ConstantValues ?? [];
                        if (v.Count == 0)
                        {
                            // Godot reads v[0] here; a constant has a value by now.
                            SetParsingError();
                            return GodotError.ParseError;
                        }
                        if (r.DataType == DataType.Int)
                        {
                            if (!block.Constants.Add(v[0].Sint))
                            {
                                SetError(Vformat("Duplicated case label: %d.", v[0].Sint));
                                return GodotError.ParseError;
                            }
                        }
                        else
                        {
                            if (!block.Constants.Add(unchecked((int)v[0].Uint)))
                            {
                                SetError(Vformat("Duplicated case label: %d.", v[0].Uint));
                                return GodotError.ParseError;
                            }
                        }
                    }
                    n = vn;
                }
                else
                {
                    var cn = new ConstantNode { Start = tk.Start, End = tk.End };
                    var v = default(Scalar);
                    if (block.ExpectedType == DataType.Uint)
                    {
                        if (tk.Type != TokenType.UintConstant)
                        {
                            SetError("Expected an unsigned integer constant.");
                            return GodotError.ParseError;
                        }
                        v.Uint = unchecked((uint)(long)tk.Constant);
                        if (!block.Constants.Add(unchecked((int)v.Uint)))
                        {
                            SetError(Vformat("Duplicated case label: %d.", v.Uint));
                            return GodotError.ParseError;
                        }
                        cn.Datatype = DataType.Uint;
                    }
                    else
                    {
                        if (tk.Type != TokenType.IntConstant)
                        {
                            SetError("Expected an integer constant.");
                            return GodotError.ParseError;
                        }
                        v.Sint = unchecked((int)(long)tk.Constant * sign);
                        if (!block.Constants.Add(v.Sint))
                        {
                            SetError(Vformat("Duplicated case label: %d.", v.Sint));
                            return GodotError.ParseError;
                        }
                        cn.Datatype = DataType.Int;
                    }
                    cn.Values.Add(v);
                    n = cn;
                }

                tk = GetToken();

                if (tk.Type != TokenType.Colon)
                {
                    SetExpectedError(":");
                    return GodotError.ParseError;
                }

                var cf = new ControlFlowNode { FlowOp = FlowOperation.Case, Start = statementStart };

                var caseBlock = new BlockNode { BlockType = BlockType.Case, ParentBlock = block };
                cf.Expressions.Add(n);
                cf.Blocks.Add(caseBlock);
                block.Statements.Add(cf);

                var err = ParseBlock(caseBlock, functionInfo, false, true, false);
                if (err != GodotError.Ok)
                {
                    return err;
                }

                return GodotError.Ok;
            }
            else if (tk.Type == TokenType.CfDefault)
            {
                if (block.BlockType == BlockType.Case)
                {
                    SetTkpos(pos);
                    return GodotError.Ok;
                }

                if (block.BlockType != BlockType.Switch)
                {
                    SetError(Vformat("'%s' must be placed within a '%s' block.", "default", "switch"));
                    return GodotError.ParseError;
                }

                tk = GetToken();

                if (tk.Type != TokenType.Colon)
                {
                    SetExpectedError(":");
                    return GodotError.ParseError;
                }

                var cf = new ControlFlowNode { FlowOp = FlowOperation.Default, Start = statementStart };

                var defaultBlock = new BlockNode { BlockType = BlockType.Default, ParentBlock = block };
                cf.Blocks.Add(defaultBlock);
                block.Statements.Add(cf);

                var err = ParseBlock(defaultBlock, functionInfo, false, true, false);
                if (err != GodotError.Ok)
                {
                    return err;
                }

                return GodotError.Ok;
            }
            else if (tk.Type is TokenType.CfDo or TokenType.CfWhile)
            {
                // do {} while()
                // while() {}
                var isDo = tk.Type == TokenType.CfDo;

                BlockNode? doBlock = null;
                if (isDo)
                {
                    doBlock = new BlockNode { ParentBlock = block };

                    var err = ParseBlock(doBlock, functionInfo, true, true, true);
                    if (err != GodotError.Ok)
                    {
                        return err;
                    }

                    tk = GetToken();
                    if (tk.Type != TokenType.CfWhile)
                    {
                        SetExpectedAfterError("while", "do");
                        return GodotError.ParseError;
                    }
                }
                tk = GetToken();

                if (tk.Type != TokenType.ParenthesisOpen)
                {
                    SetExpectedAfterError("(", "while");
                    return GodotError.ParseError;
                }

                var cf = new ControlFlowNode { FlowOp = isDo ? FlowOperation.Do : FlowOperation.While, Start = statementStart };
                var n = ParseAndReduceExpression(block, functionInfo);
                if (n == null)
                {
                    return GodotError.ParseError;
                }

                tk = GetToken();
                if (tk.Type != TokenType.ParenthesisClose)
                {
                    SetExpectedError(")");
                    return GodotError.ParseError;
                }
                if (!isDo)
                {
                    var whileBlock = new BlockNode { ParentBlock = block };
                    cf.Expressions.Add(n);
                    cf.Blocks.Add(whileBlock);
                    block.Statements.Add(cf);

                    var err = ParseBlock(whileBlock, functionInfo, true, true, true);
                    if (err != GodotError.Ok)
                    {
                        return err;
                    }
                }
                else
                {
                    cf.Expressions.Add(n);
                    cf.Blocks.Add(doBlock!);
                    block.Statements.Add(cf);

                    tk = GetToken();
                    if (tk.Type != TokenType.Semicolon)
                    {
                        SetExpectedError(";");
                        return GodotError.ParseError;
                    }
                }
                cf.End = _lastTokenEnd;
            }
            else if (tk.Type == TokenType.CfFor)
            {
                // for() {}
                tk = GetToken();
                if (tk.Type != TokenType.ParenthesisOpen)
                {
                    SetExpectedAfterError("(", "for");
                    return GodotError.ParseError;
                }

                var cf = new ControlFlowNode { FlowOp = FlowOperation.For, Start = statementStart };

                var initBlock = new BlockNode { BlockType = BlockType.ForInit, ParentBlock = block, SingleStatement = true };
                cf.Blocks.Add(initBlock);

                _keywordCompletionContext = CfDatatype;
                var err = ParseBlock(initBlock, functionInfo, true, false, false);
                if (err != GodotError.Ok)
                {
                    return err;
                }
                _keywordCompletionContext = CfUnspecified;

                var conditionBlock = new BlockNode { BlockType = BlockType.ForCondition, ParentBlock = initBlock, SingleStatement = true, UseCommaBetweenStatements = true };
                cf.Blocks.Add(conditionBlock);
                err = ParseBlock(conditionBlock, functionInfo, true, false, false);
                if (err != GodotError.Ok)
                {
                    return err;
                }

                var expressionBlock = new BlockNode { BlockType = BlockType.ForExpression, ParentBlock = initBlock, SingleStatement = true, UseCommaBetweenStatements = true };
                cf.Blocks.Add(expressionBlock);
                err = ParseBlock(expressionBlock, functionInfo, true, false, false);
                if (err != GodotError.Ok)
                {
                    return err;
                }

                var forBlock = new BlockNode { ParentBlock = initBlock };
                cf.Blocks.Add(forBlock);
                block.Statements.Add(cf);

                _keywordCompletionContext = CfBlock;
                err = ParseBlock(forBlock, functionInfo, true, true, true);
                if (err != GodotError.Ok)
                {
                    return err;
                }
                cf.End = _lastTokenEnd;
            }
            else if (tk.Type == TokenType.CfReturn)
            {
                // Check return type.
                var b = block;

                while (b != null && b.ParentFunction == null)
                {
                    b = b.ParentBlock;
                }

                if (b == null)
                {
                    SetParsingError();
                    return GodotError.Bug;
                }

                var parentFunction = b.ParentFunction!;
                if (functionInfo.MainFunction)
                {
                    SetError(Vformat("Using '%s' in the '%s' processor function is incorrect.", "return", parentFunction.Name));
                    return GodotError.ParseError;
                }

                var returnStructName = parentFunction.ReturnStructName;
                var arraySizeString = "";

                if (parentFunction.ReturnArraySize > 0)
                {
                    arraySizeString = "[" + Itos(parentFunction.ReturnArraySize) + "]";
                }

                var flow = new ControlFlowNode { FlowOp = FlowOperation.Return, Start = statementStart };

                pos = GetTkpos();
                tk = GetToken();
                if (tk.Type == TokenType.Semicolon)
                {
                    // All is good.
                    if (parentFunction.ReturnType != DataType.Void)
                    {
                        SetError(Vformat("Expected '%s' with an expression of type '%s'.", "return", (returnStructName.Length > 0 ? returnStructName : GetDatatypeName(parentFunction.ReturnType)) + arraySizeString));
                        return GodotError.ParseError;
                    }
                }
                else
                {
                    if (parentFunction.ReturnType == DataType.Void)
                    {
                        SetError(Vformat("'%s' function cannot return a value.", "void"));
                        return GodotError.ParseError;
                    }

                    SetTkpos(pos); // Rollback, wants expression.

                    if (parentFunction.ReturnType == DataType.Bool)
                    {
                        _keywordCompletionContext = CfBoolean;
                    }

                    var expr = ParseAndReduceExpression(block, functionInfo);
                    if (expr == null)
                    {
                        return GodotError.ParseError;
                    }

                    if (parentFunction.ReturnType != expr.GetDatatype() || parentFunction.ReturnArraySize != expr.GetArraySize() || returnStructName != expr.GetDatatypeName())
                    {
                        SetError(Vformat("Expected return with an expression of type '%s'.", (returnStructName.Length > 0 ? returnStructName : GetDatatypeName(parentFunction.ReturnType)) + arraySizeString));
                        return GodotError.ParseError;
                    }

                    tk = GetToken();
                    if (tk.Type != TokenType.Semicolon)
                    {
                        SetExpectedAfterError(";", "return");
                        return GodotError.ParseError;
                    }

                    if (parentFunction.ReturnType == DataType.Bool)
                    {
                        _keywordCompletionContext = CfBlock;
                    }

                    flow.Expressions.Add(expr);
                }

                flow.End = tk.End;
                block.Statements.Add(flow);

                var cb = block;
                while (cb != null)
                {
                    if (cb.BlockType is BlockType.Case or BlockType.Default)
                    {
                        return GodotError.Ok;
                    }
                    cb = cb.ParentBlock;
                }
            }
            else if (tk.Type == TokenType.CfDiscard)
            {
                if (!_isDiscardSupported)
                {
                    SetError(Vformat("Use of '%s' is not supported for the '%s' shader type.", "discard", _shaderTypeIdentifier));
                    return GodotError.ParseError;
                }

                // Check return type.
                var b = block;
                while (b != null && b.ParentFunction == null)
                {
                    b = b.ParentBlock;
                }
                if (b == null)
                {
                    SetParsingError();
                    return GodotError.Bug;
                }

                if (!b.ParentFunction!.CanDiscard)
                {
                    SetError(Vformat("'%s' cannot be used within the '%s' processor function.", "discard", b.ParentFunction.Name));
                    return GodotError.ParseError;
                }

                var flow = new ControlFlowNode { FlowOp = FlowOperation.Discard, Start = statementStart };

                pos = GetTkpos();
                tk = GetToken();

                CallsInfoOf(b.ParentFunction.Name).UsesRestrictedItems.Add(("discard", CallItemType.Builtin, pos));

                if (tk.Type != TokenType.Semicolon)
                {
                    SetExpectedAfterError(";", "discard");
                    return GodotError.ParseError;
                }

                flow.End = tk.End;
                block.Statements.Add(flow);
            }
            else if (tk.Type == TokenType.CfBreak)
            {
                if (!canBreak)
                {
                    SetError(Vformat("'%s' is not allowed outside of a loop or '%s' statement.", "break", "switch"));
                    return GodotError.ParseError;
                }

                var flow = new ControlFlowNode { FlowOp = FlowOperation.Break, Start = statementStart };

                tk = GetToken();
                if (tk.Type != TokenType.Semicolon)
                {
                    SetExpectedAfterError(";", "break");
                    return GodotError.ParseError;
                }

                flow.End = tk.End;
                block.Statements.Add(flow);

                var cb = block;
                while (cb != null)
                {
                    if (cb.BlockType is BlockType.Case or BlockType.Default)
                    {
                        return GodotError.Ok;
                    }
                    cb = cb.ParentBlock;
                }
            }
            else if (tk.Type == TokenType.CfContinue)
            {
                if (!canContinue)
                {
                    SetError(Vformat("'%s' is not allowed outside of a loop.", "continue"));
                    return GodotError.ParseError;
                }

                var flow = new ControlFlowNode { FlowOp = FlowOperation.Continue, Start = statementStart };

                tk = GetToken();
                if (tk.Type != TokenType.Semicolon)
                {
                    // All is good.
                    SetExpectedAfterError(";", "continue");
                    return GodotError.ParseError;
                }

                flow.End = tk.End;
                block.Statements.Add(flow);
            }
            else
            {
                // Nothing else, so expression.
                SetTkpos(pos); // Rollback.
                var expr = ParseAndReduceExpression(block, functionInfo);
                if (expr == null)
                {
                    return GodotError.ParseError;
                }
                isCondition = expr.GetDatatype() == DataType.Bool;

                if (expr.Type == NodeType.Operator)
                {
                    var op = (OperatorNode)expr;
                    if (op.Op == Operator.Empty)
                    {
                        isVarInit = true;
                        isCondition = true;
                    }
                }

                block.Statements.Add(expr);
                tk = GetToken();

                if (block.BlockType == BlockType.ForCondition)
                {
                    if (tk.Type == TokenType.Comma)
                    {
                        if (!isCondition)
                        {
                            SetError("The middle expression is expected to have a boolean data type.");
                            return GodotError.ParseError;
                        }
                        tk = Peek();
                        if (tk.Type == TokenType.Semicolon)
                        {
                            SetError(Vformat("Expected expression, found: '%s'.", GetTokenText(tk)));
                            return GodotError.ParseError;
                        }
                        continue;
                    }
                    if (tk.Type != TokenType.Semicolon)
                    {
                        SetExpectedError(",", ";");
                        return GodotError.ParseError;
                    }
                }
                else if (block.BlockType == BlockType.ForExpression)
                {
                    if (tk.Type == TokenType.Comma)
                    {
                        tk = Peek();
                        if (tk.Type == TokenType.ParenthesisClose)
                        {
                            SetError(Vformat("Expected expression, found: '%s'.", GetTokenText(tk)));
                            return GodotError.ParseError;
                        }
                        continue;
                    }
                    if (tk.Type != TokenType.ParenthesisClose)
                    {
                        SetExpectedError(",", ")");
                        return GodotError.ParseError;
                    }
                }
                else if (tk.Type != TokenType.Semicolon)
                {
                    SetExpectedError(";");
                    return GodotError.ParseError;
                }
            }

            if (block.BlockType == BlockType.ForInit && !isVarInit)
            {
                SetError("The left expression is expected to be a variable declaration.");
                return GodotError.ParseError;
            }
            if (block.BlockType == BlockType.ForCondition && !isCondition)
            {
                SetError("The middle expression is expected to have a boolean data type.");
                return GodotError.ParseError;
            }

            if (justOne)
            {
                break;
            }
        }

        return GodotError.Ok;
    }
}
