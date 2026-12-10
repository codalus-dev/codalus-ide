using Codalus.GDScript.Api;

namespace Codalus.GDScript.Host.Semantics;

/// <summary>A name in a script and what it refers to.</summary>
internal sealed record BoundName(Symbol Symbol, int Start, int End, bool IsDeclaration);

/// <summary>
/// What each name of a script refers to: declarations, uses in expressions, members after a dot, type annotations,
/// <c>extends</c>, <c>super.method()</c>. Hover, go to definition, references and rename all bind through it.
/// </summary>
internal sealed class Binder(ScriptAnalysis script)
{
    private readonly Resolver _resolver = new(script);

    public ScriptAnalysis Script { get; } = script;

    /// <summary>The name at <paramref name="offset"/> (the caret on it or just after it), bound; null when there's none.</summary>
    public BoundName? At(int offset)
    {
        if (Script.Tree is null)
        {
            return null;
        }

        var path = Syntax.PathTo(Script.Tree, offset);
        return path[^1] is IdentifierNode identifier ? Bind(identifier) : null;
    }

    /// <summary>What <paramref name="identifier"/> refers to, from its place in the tree.</summary>
    public BoundName? Bind(IdentifierNode identifier)
    {
        var parent = Script.ParentOf(identifier);
        var symbol = Classify(identifier, parent, out var isDeclaration);
        return symbol is null ? null : new BoundName(symbol, identifier.StartOffset, identifier.EndOffset, isDeclaration);
    }

    /// <summary>Every name of the script, bound (each identifier once).</summary>
    public IEnumerable<BoundName> All(CancellationToken cancellationToken)
    {
        if (Script.Tree is null)
        {
            yield break;
        }

        foreach (var (node, _) in Syntax.Descendants(Script.Tree))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is IdentifierNode identifier && Bind(identifier) is { } bound)
            {
                yield return bound;
            }
        }
    }

    private Symbol? Classify(IdentifierNode id, Node? parent, out bool isDeclaration)
    {
        isDeclaration = false;
        switch (parent)
        {
            case SubscriptNode { IsAttribute: true } subscript when ReferenceEquals(subscript.Attribute, id):
                return Script.TypeOf(subscript.Base!) is { } baseType ? _resolver.Member(baseType, id.Name) : null;
            case CallNode { IsSuper: true } call when ReferenceEquals(call.Callee, id):
                return Script.ClassAt(call.StartOffset) is { } current && _resolver.BaseOf(Script, current) is { } baseClass ? _resolver.Member(baseClass, id.Name) : null;
            case TypeNode type:
                return TypeChain(type.TypeChain, id, Script.ClassAt(type.StartOffset));
            case ClassNode @class when @class.Extends.Contains(id):
                return ExtendsChain(@class, id);
            case ClassNode @class when ReferenceEquals(@class.Identifier, id):
                isDeclaration = true;
                return ReferenceEquals(@class, Script.Tree)
                    ? new Symbol { Kind = SymbolKind.ScriptClass, Name = id.Name, Script = Script, Node = @class }
                    : new Symbol { Kind = SymbolKind.InnerClass, Name = id.Name, Script = Script, Node = @class, Owner = Script.ParentOf(@class) as ClassNode };
            case ClassNode @class:
            {
                // A value of an unnamed enum, a member of the class.
                var member = @class.Members.FirstOrDefault(m => m.Type == ClassNode.Member.MemberType.EnumValue && ReferenceEquals(m.EnumValue.Identifier, id));
                isDeclaration = member is not null;
                return member is null ? null : Resolver.MemberSymbol(Script, @class, member);
            }

            case EnumNode @enum when ReferenceEquals(@enum.Identifier, id):
                isDeclaration = true;
                return Declared(@enum, SymbolKind.Enum, id.Name);
            case EnumNode @enum:
            {
                var value = @enum.Values.FirstOrDefault(v => ReferenceEquals(v.Identifier, id));
                isDeclaration = value is not null;
                return value is null ? null : new Symbol { Kind = SymbolKind.EnumValue, Name = id.Name, Script = Script, Node = @enum, EnumValue = value, Owner = Script.ParentOf(@enum) as ClassNode };
            }

            case VariableNode variable when ReferenceEquals(variable.GetterPointer, id) || ReferenceEquals(variable.SetterPointer, id):
                return Script.ParentOf(variable) is ClassNode owner ? _resolver.MemberInHierarchy(new ScriptType(Script, owner), id.Name) : null;
            case ParameterNode parameter when ReferenceEquals(parameter.Identifier, id):
                isDeclaration = true;
                return new Symbol { Kind = SymbolKind.Parameter, Name = id.Name, Script = Script, Node = parameter };
            case VariableNode variable when ReferenceEquals(variable.Identifier, id):
                isDeclaration = true;
                return Declared(variable, SymbolKind.Variable, id.Name);
            case ConstantNode constant when ReferenceEquals(constant.Identifier, id):
                isDeclaration = true;
                return Declared(constant, SymbolKind.Constant, id.Name);
            case FunctionNode function when ReferenceEquals(function.Identifier, id):
                isDeclaration = true;
                return Declared(function, SymbolKind.Function, id.Name);
            case SignalNode signal when ReferenceEquals(signal.Identifier, id):
                isDeclaration = true;
                return Declared(signal, SymbolKind.Signal, id.Name);
            case ForNode @for when ReferenceEquals(@for.Variable, id):
                isDeclaration = true;
                return new Symbol { Kind = SymbolKind.Iterator, Name = id.Name, Script = Script, Node = id, ForStatement = @for };
            case PatternNode pattern when pattern.Pattern == PatternNode.PatternType.Bind && ReferenceEquals(pattern.Bind, id):
                isDeclaration = true;
                return new Symbol { Kind = SymbolKind.PatternBind, Name = id.Name, Script = Script, Node = id };
            case AnnotationNode:
                return id.Suite is null && id.Source == IdentifierNode.IdentifierSource.UndefinedSource && Script.ClassAt(id.StartOffset) is { } annotated
                    ? _resolver.Lookup(id.Name, id.StartOffset, null, annotated)
                    : _resolver.Lookup(id);
            default:
                return _resolver.Lookup(id);
        }
    }

    /// <summary>A declaration's symbol: a member when its parent is a class, else a local.</summary>
    private Symbol Declared(Node node, SymbolKind memberKind, string name)
    {
        if (Script.ParentOf(node) is ClassNode owner)
        {
            return new Symbol { Kind = memberKind, Name = name, Script = Script, Node = node, Owner = owner };
        }

        var kind = memberKind switch
        {
            SymbolKind.Variable => SymbolKind.LocalVariable,
            SymbolKind.Constant => SymbolKind.LocalConstant,
            _ => memberKind,
        };
        return new Symbol { Kind = kind, Name = name, Script = Script, Node = node };
    }

    private Symbol? TypeChain(List<IdentifierNode> chain, IdentifierNode id, ClassNode? context)
    {
        GDType? current = null;
        for (var i = 0; i < chain.Count; i++)
        {
            var name = chain[i].Name;
            current = i == 0 ? _resolver.TypeName(Script, name, context) : current switch
            {
                ScriptType s when Resolver.InnerClass(s.Script, s.Class, name) is { } inner => new ScriptType(s.Script, inner, IsMeta: true),
                ScriptType s when s.Class.MembersIndices.TryGetValue(name, out var index) && s.Class.Members[index].Type == ClassNode.Member.MemberType.Enum
                    => new ScriptEnumType(s.Script, s.Class.Members[index].MEnum),
                EngineType e when e.Class.FindEnum(name) is { } @enum => new EngineEnumType(@enum),
                _ => null,
            };
            if (ReferenceEquals(chain[i], id))
            {
                return SymbolOf(current, name);
            }
        }

        return null;
    }

    private Symbol? ExtendsChain(ClassNode @class, IdentifierNode id)
    {
        GDType? current = null;
        for (var i = 0; i < @class.Extends.Count; i++)
        {
            var name = @class.Extends[i].Name;
            if (i == 0)
            {
                current = @class.ExtendsPath.Length > 0
                    ? Resolver.ResolvePath(Script, @class.ExtendsPath) is { Tree: { } tree } based && Resolver.InnerClass(based, tree, name) is { } inner ? new ScriptType(based, inner, IsMeta: true) : null
                    : _resolver.TypeName(Script, name, @class.Outer ?? @class, skip: @class);
            }
            else
            {
                current = current is ScriptType s && Resolver.InnerClass(s.Script, s.Class, name) is { } inner ? new ScriptType(s.Script, inner, IsMeta: true) : null;
            }

            if (ReferenceEquals(@class.Extends[i], id))
            {
                return SymbolOf(current, name);
            }
        }

        return null;
    }

    /// <summary>The symbol a type names: a script's class (global or inner), a script enum, an engine class or enum.</summary>
    public static Symbol? SymbolOf(GDType? type, string name) => type switch
    {
        ScriptType s when ReferenceEquals(s.Class, s.Script.Tree) => new Symbol { Kind = SymbolKind.ScriptClass, Name = name, Script = s.Script, Node = s.Class },
        ScriptType s => new Symbol { Kind = SymbolKind.InnerClass, Name = name, Script = s.Script, Node = s.Class, Owner = s.Class.Outer },
        ScriptEnumType e => new Symbol { Kind = SymbolKind.Enum, Name = name, Script = e.Script, Node = e.Enum, Owner = e.Script.ParentOf(e.Enum) as ClassNode },
        EngineType e => new Symbol { Kind = e.Class.Kind == ClassKind.Object ? SymbolKind.EngineClass : SymbolKind.BuiltInType, Name = name, Api = e.Class },
        EngineEnumType e => new Symbol { Kind = SymbolKind.EngineEnum, Name = name, Api = e.Enum },
        _ => null,
    };
}
