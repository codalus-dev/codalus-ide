// Not in Godot: the port's record of what each name in a shader stands for, for hover and go to definition. Godot's
// editor has no hover for shaders; the parser fills this table as it resolves names, when RecordSymbols is on.

using System.Text;

namespace Codalus.GDScript.Shaders;

internal sealed partial class ShaderLanguage
{
    /// <summary>A name the parser resolved, or a declaration, with its span in the compiled code.</summary>
    internal sealed class SymbolRef
    {
        public int Start;
        public int End;
        public string Name = "";
        public ShaderSymbolKind Kind;
        public bool IsDeclaration;

        /// <summary>The type, or for a function its signatures, one a line.</summary>
        public string Detail = "";
        public bool ReadOnly;

        /// <summary>The declaration's name span in the compiled code (-1 for a built-in), and its line in its file.</summary>
        public int DeclStart = -1;
        public int DeclEnd = -1;
        public int DeclLine = -1;
    }

    private readonly List<SymbolRef> _symbolRefs = [];

    /// <summary>Whether the parser records <see cref="SymbolRefs"/>.</summary>
    public bool RecordSymbols { get; set; }

    public IReadOnlyList<SymbolRef> SymbolRefs => _symbolRefs;

    private static string TypeText(DataType type, string structName, int arraySize, DataPrecision precision = DataPrecision.Default)
    {
        var sb = new StringBuilder();
        if (precision != DataPrecision.Default)
        {
            sb.Append(GetPrecisionName(precision)).Append(' ');
        }
        sb.Append(type == DataType.Struct ? structName : GetDatatypeName(type));
        if (arraySize > 0)
        {
            sb.Append('[').Append(Itos(arraySize)).Append(']');
        }
        return sb.ToString();
    }

    private void RecordIdentifier(int start, int end, string name, BlockNode? block, in IdentifierResult r)
    {
        var symbol = new SymbolRef
        {
            Start = start,
            End = end,
            Name = name,
            Detail = TypeText(r.DataType, r.StructName, r.ArraySize),
        };
        switch (r.Type)
        {
            case IdentifierType.BuiltinVar:
                symbol.Kind = ShaderSymbolKind.BuiltinVariable;
                symbol.ReadOnly = r.IsConst;
                break;
            case IdentifierType.LocalVar:
                symbol.Kind = r.IsConst ? ShaderSymbolKind.LocalConstant : ShaderSymbolKind.LocalVariable;
                symbol.ReadOnly = r.IsConst;
                for (var b = block; b != null; b = b.ParentBlock)
                {
                    if (b.Variables.TryGetValue(name, out var variable))
                    {
                        (symbol.DeclStart, symbol.DeclEnd, symbol.DeclLine) = (variable.Start, variable.End, variable.Line);
                        symbol.Detail = TypeText(variable.Type, variable.StructName, variable.ArraySize, variable.Precision);
                        break;
                    }
                    if (b.ParentFunction != null)
                    {
                        break;
                    }
                }
                break;
            case IdentifierType.FunctionArgument:
                symbol.Kind = ShaderSymbolKind.Parameter;
                symbol.ReadOnly = r.IsConst;
                for (var b = block; b != null; b = b.ParentBlock)
                {
                    if (b.ParentFunction != null)
                    {
                        foreach (var argument in b.ParentFunction.Arguments)
                        {
                            if (argument.Name == name)
                            {
                                (symbol.DeclStart, symbol.DeclEnd, symbol.DeclLine) = (argument.Start, argument.End, b.ParentFunction.Line);
                                symbol.Detail = ArgumentText(argument);
                                break;
                            }
                        }
                        break;
                    }
                }
                break;
            case IdentifierType.Uniform:
                symbol.Kind = ShaderSymbolKind.Uniform;
                symbol.ReadOnly = true;
                if (Shader.Uniforms.TryGetValue(name, out var uniform))
                {
                    (symbol.DeclStart, symbol.DeclEnd, symbol.DeclLine) = (uniform.Start, uniform.End, uniform.Line);
                    symbol.Detail = UniformText(uniform);
                }
                break;
            case IdentifierType.Varying:
                symbol.Kind = ShaderSymbolKind.Varying;
                if (Shader.Varyings.TryGetValue(name, out var varying))
                {
                    (symbol.DeclStart, symbol.DeclEnd, symbol.DeclLine) = (varying.Start, varying.End, varying.Line);
                    symbol.Detail = VaryingText(varying);
                }
                break;
            case IdentifierType.Constant:
                symbol.Kind = ShaderSymbolKind.Constant;
                symbol.ReadOnly = true;
                if (Shader.Constants.TryGetValue(name, out var constant))
                {
                    (symbol.DeclStart, symbol.DeclEnd, symbol.DeclLine) = (constant.Start, constant.End, constant.Line);
                    symbol.Detail = "const " + TypeText(constant.Type, constant.StructName, constant.ArraySize, constant.Precision);
                }
                break;
            default:
                return;
        }
        _symbolRefs.Add(symbol);
    }

    private void RecordCall(int start, int end, string name, FunctionNode? function, FunctionInfo functionInfo)
    {
        var symbol = new SymbolRef { Start = start, End = end, Name = name, ReadOnly = true };
        var sb = new StringBuilder();
        if (function != null)
        {
            symbol.Kind = ShaderSymbolKind.Function;
            (symbol.DeclStart, symbol.DeclEnd, symbol.DeclLine) = (function.NameStart, function.NameEnd, function.Line);
            AppendFunctionSignature(sb, name, function, -1);
        }
        else
        {
            symbol.Kind = ShaderSymbolKind.BuiltinFunction;
            AppendBuiltinSignatures(sb, name, functionInfo);
        }
        symbol.Detail = sb.ToString();
        _symbolRefs.Add(symbol);
    }

    /// <summary>Every signature of a built-in or stage function, one a line, as Godot's call hint shows them.</summary>
    internal static void AppendBuiltinSignatures(StringBuilder sb, string name, FunctionInfo? functionInfo)
    {
        if (functionInfo != null && functionInfo.StageFunctions.TryGetValue(name, out var stageFunction))
        {
            AppendStageFunctionSignature(sb, name, stageFunction, -1);
            return;
        }
        foreach (var def in BuiltinFuncDefs)
        {
            if (def.Name == name && def.Tag == SubClassTag.Global)
            {
                AppendBuiltinSignature(sb, def, -1);
            }
        }
    }

    private void RecordStructType(Token tk)
    {
        if (RecordSymbols && tk.Type == TokenType.Identifier)
        {
            RecordStructUse(tk.Start, tk.End, tk.Text);
        }
    }

    private void RecordStructUse(int start, int end, string name)
    {
        if (!Shader.Structs.TryGetValue(name, out var shaderStruct))
        {
            return;
        }
        _symbolRefs.Add(new SymbolRef
        {
            Start = start,
            End = end,
            Name = name,
            Kind = ShaderSymbolKind.Struct,
            Detail = "struct " + name,
            ReadOnly = true,
            DeclStart = shaderStruct.Start,
            DeclEnd = shaderStruct.End,
            DeclLine = shaderStruct.Line,
        });
    }

    private void RecordMember(int start, int end, string structName, string name)
    {
        if (!Shader.Structs.TryGetValue(structName, out var shaderStruct) || shaderStruct.ShaderStructNode == null)
        {
            return;
        }
        foreach (var member in shaderStruct.ShaderStructNode.Members)
        {
            if (member.Name == name)
            {
                _symbolRefs.Add(new SymbolRef
                {
                    Start = start,
                    End = end,
                    Name = name,
                    Kind = ShaderSymbolKind.StructMember,
                    Detail = TypeText(member.Datatype, member.StructName, member.ArraySize, member.Precision),
                    DeclStart = member.Start,
                    DeclEnd = member.End,
                    DeclLine = shaderStruct.Line,
                });
                return;
            }
        }
    }

    private static string ArgumentText(FunctionArgument argument)
    {
        var sb = new StringBuilder();
        if (argument.IsConst)
        {
            sb.Append("const ");
        }
        if (argument.Qualifier != ArgumentQualifier.In)
        {
            sb.Append(argument.Qualifier == ArgumentQualifier.Out ? "out " : "inout ");
        }
        sb.Append(TypeText(argument.Type, argument.StructName, argument.ArraySize, argument.Precision));
        return sb.ToString();
    }

    private static string UniformText(ShaderUniform uniform)
    {
        var prefix = uniform.Scope switch
        {
            UniformScope.Global => "global uniform ",
            UniformScope.Instance => "instance uniform ",
            _ => "uniform ",
        };
        return prefix + TypeText(uniform.Type, "", uniform.ArraySize, uniform.Precision);
    }

    private static string VaryingText(ShaderVarying varying)
    {
        var interpolation = varying.Interpolation switch
        {
            DataInterpolation.Flat => "flat ",
            DataInterpolation.Smooth => "smooth ",
            _ => "",
        };
        return "varying " + interpolation + TypeText(varying.Type, "", varying.ArraySize, varying.Precision);
    }

    /// <summary>Adds every declaration in the tree to <see cref="SymbolRefs"/>, so hovering a name where it's
    /// declared shows it too.</summary>
    private void RecordDeclarations()
    {
        if (_shader == null)
        {
            return;
        }
        foreach (var e in Shader.Uniforms)
        {
            AddDeclaration(e.Value.Start, e.Value.End, e.Value.Line, e.Key, ShaderSymbolKind.Uniform, UniformText(e.Value), true);
        }
        foreach (var e in Shader.Varyings)
        {
            AddDeclaration(e.Value.Start, e.Value.End, e.Value.Line, e.Key, ShaderSymbolKind.Varying, VaryingText(e.Value), false);
        }
        foreach (var e in Shader.Constants)
        {
            AddDeclaration(e.Value.Start, e.Value.End, e.Value.Line, e.Key, ShaderSymbolKind.Constant, "const " + TypeText(e.Value.Type, e.Value.StructName, e.Value.ArraySize, e.Value.Precision), true);
        }
        foreach (var e in Shader.Structs)
        {
            AddDeclaration(e.Value.Start, e.Value.End, e.Value.Line, e.Key, ShaderSymbolKind.Struct, "struct " + e.Key, true);
            if (e.Value.ShaderStructNode != null)
            {
                foreach (var member in e.Value.ShaderStructNode.Members)
                {
                    AddDeclaration(member.Start, member.End, e.Value.Line, member.Name, ShaderSymbolKind.StructMember, TypeText(member.Datatype, member.StructName, member.ArraySize, member.Precision), false);
                }
            }
        }
        foreach (var vfunction in Shader.Vfunctions)
        {
            var function = vfunction.Function;
            if (function == null)
            {
                continue;
            }
            var sb = new StringBuilder();
            AppendFunctionSignature(sb, vfunction.Rname, function, -1);
            AddDeclaration(function.NameStart, function.NameEnd, function.Line, vfunction.Rname, ShaderSymbolKind.Function, sb.ToString(), true);
            foreach (var argument in function.Arguments)
            {
                AddDeclaration(argument.Start, argument.End, function.Line, argument.Name, ShaderSymbolKind.Parameter, ArgumentText(argument), argument.IsConst);
            }
            if (function.Body != null)
            {
                RecordBlockDeclarations(function.Body);
            }
        }
    }

    private void RecordBlockDeclarations(BlockNode block)
    {
        foreach (var e in block.Variables)
        {
            var v = e.Value;
            AddDeclaration(v.Start, v.End, v.Line, e.Key, v.IsConst ? ShaderSymbolKind.LocalConstant : ShaderSymbolKind.LocalVariable, TypeText(v.Type, v.StructName, v.ArraySize, v.Precision), v.IsConst);
        }
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case BlockNode inner:
                    RecordBlockDeclarations(inner);
                    break;
                case ControlFlowNode flow:
                    foreach (var b in flow.Blocks)
                    {
                        RecordBlockDeclarations(b);
                    }
                    break;
            }
        }
    }

    private void AddDeclaration(int start, int end, int line, string name, ShaderSymbolKind kind, string detail, bool readOnly)
    {
        if (start < 0 || end <= start)
        {
            return;
        }
        _symbolRefs.Add(new SymbolRef
        {
            Start = start,
            End = end,
            Name = name,
            Kind = kind,
            IsDeclaration = true,
            Detail = detail,
            ReadOnly = readOnly,
            DeclStart = start,
            DeclEnd = end,
            DeclLine = line,
        });
    }
}
