using Codalus.GDScript.Api;
using Codalus.GDScript.Host.Project;

namespace Codalus.GDScript.Host.Semantics;

/// <summary>
/// The types the syntax tree states, without Godot's analyzer: <c>self</c>; a variable, constant or parameter with a type
/// (or with an initializer whose type is known); a class's, autoload's or singleton's name; a literal; a node path
/// (<c>$Path</c>, <c>%Name</c>, <c>get_node("Path")</c>) through the scenes the script is attached to; <c>preload</c> and
/// <c>load</c> of a script; <c>Class.new()</c>; a cast; and a call or property whose declaration states its type. Anything
/// else is unknown (null). <see cref="ScriptAnalysis.TypeOf"/> is the one caller: it asks here first for a node path's node
/// (Godot's analyzer knows only that it's a <c>Node</c>), and for what the analyzer leaves a variant (a value only typed
/// at run time, such as <c>load()</c>'s script).
/// </summary>
internal sealed class TreeTypes(ScriptAnalysis script)
{
    private const int MaxDepth = 12;

    [ThreadStatic]
    private static int s_depth;

    private Resolver Resolver { get; } = new(script);

    public GDType? TypeOf(ExpressionNode? expression)
    {
        if (expression is null || s_depth > MaxDepth)
        {
            return null;
        }

        s_depth++;
        try
        {
            return Compute(expression);
        }
        finally
        {
            s_depth--;
        }
    }

    private GDType? Compute(ExpressionNode expression)
    {
        switch (expression)
        {
            case SelfNode self:
                return (self.CurrentClass ?? script.ClassAt(self.StartOffset)) is { } @class ? new ScriptType(script, @class) : null;
            case IdentifierNode identifier:
                return Resolver.Lookup(identifier) is { } symbol ? TypeOfSymbol(symbol) : null;
            case LiteralNode literal:
                return Builtin(Variant.GetTypeName(literal.Value.Type));
            case ArrayNode:
                return Builtin("Array");
            case DictionaryNode:
                return Builtin("Dictionary");
            case GetNodeNode getNode:
                return NodeType(getNode.FullPath, getNode.StartOffset);
            case CastNode cast when cast.CastType is { } castType:
                return Resolver.TypeOf(script, castType, script.ClassAt(cast.StartOffset));
            case PreloadNode preload:
                return Loaded(preload.ResolvedPath.Length > 0 ? preload.ResolvedPath : (preload.Path as LiteralNode)?.Value.ToString());
            case TernaryOpNode ternary:
                return TypeOf(ternary.TrueExpr) ?? TypeOf(ternary.FalseExpr);
            case AwaitNode @await:
                return @await.ToAwait is CallNode ? TypeOf(@await.ToAwait) : null;
            case SubscriptNode { IsAttribute: true, Attribute: { } attribute } subscript:
                return TypeOf(subscript.Base) is { } baseType && Resolver.Member(baseType, attribute.Name) is { } member ? TypeOfSymbol(member) : null;
            case CallNode call:
                return CallType(call);
            default:
                return null;
        }
    }

    private GDType? CallType(CallNode call)
    {
        var name = call.FunctionName;
        if (call.IsSuper)
        {
            var @class = script.ClassAt(call.StartOffset);
            return @class is not null && Resolver.BaseOf(script, @class) is { } baseType && Resolver.Member(baseType, name) is { } method ? ReturnType(method) : null;
        }

        switch (call.Callee)
        {
            case IdentifierNode callee:
            {
                if (name is "get_node" or "get_node_or_null" && call.Arguments.FirstOrDefault() is LiteralNode path)
                {
                    return NodeType(path.Value.ToString(), call.StartOffset);
                }

                if (name is "load" or "preload" && call.Arguments.FirstOrDefault() is LiteralNode resource)
                {
                    return Loaded(resource.Value.ToString());
                }

                var symbol = Resolver.Lookup(callee);
                return symbol switch
                {
                    { Kind: SymbolKind.BuiltInType or SymbolKind.EngineClass, Api: ClassInfo c } => new EngineType(c),
                    { Kind: SymbolKind.ScriptClass or SymbolKind.InnerClass } => TypeOfSymbol(symbol) is ScriptType s ? new ScriptType(s.Script, s.Class) : null,
                    not null => ReturnType(symbol),
                    null => null,
                };
            }

            case SubscriptNode { IsAttribute: true } subscript:
            {
                var baseType = TypeOf(subscript.Base);
                if (baseType is null)
                {
                    return null;
                }

                if (name == "new" && baseType.IsMeta)
                {
                    return baseType switch
                    {
                        ScriptType s => new ScriptType(s.Script, s.Class),
                        EngineType e => new EngineType(e.Class),
                        _ => null,
                    };
                }

                if (name is "get_node" or "get_node_or_null" && call.Arguments.FirstOrDefault() is LiteralNode path && Resolver.IsA(baseType, "Node"))
                {
                    return Builtin("Node") is { } node ? NodeTypeFrom(baseType, path.Value.ToString()) ?? node : null;
                }

                return Resolver.Member(baseType, name) is { } method ? ReturnType(method) : null;
            }

            default:
                return null;
        }
    }

    /// <summary>What a call of <paramref name="symbol"/> returns.</summary>
    private GDType? ReturnType(Symbol symbol) => symbol switch
    {
        { Api: ApiMethod method } => Resolver.FromApi(method.ReturnType),
        { Node: FunctionNode function, Script: { } owner } when function.ReturnType is { } returnType => new Resolver(owner).TypeOf(owner, returnType, symbol.Owner ?? owner.Tree),
        _ => null,
    };

    /// <summary>The type of a value <paramref name="symbol"/> names.</summary>
    public GDType? TypeOfSymbol(Symbol symbol)
    {
        switch (symbol.Kind)
        {
            case SymbolKind.LocalVariable or SymbolKind.LocalConstant or SymbolKind.Parameter or SymbolKind.Variable or SymbolKind.Constant:
                if (symbol.Node is not AssignableNode assignable || symbol.Script is not { } owner)
                {
                    return null;
                }

                if (assignable.DatatypeSpecifier is { } type)
                {
                    return new Resolver(owner).TypeOf(owner, type, symbol.Owner ?? owner.ClassAt(assignable.StartOffset));
                }

                return assignable.Initializer is { } initializer ? (ReferenceEquals(owner, script) ? TypeOf(initializer) : owner.TypeOf(initializer)) : null;
            case SymbolKind.Iterator:
                return symbol.ForStatement?.DatatypeSpecifier is { } iteratorType && symbol.Script is { } iteratorScript
                    ? new Resolver(iteratorScript).TypeOf(iteratorScript, iteratorType, iteratorScript.ClassAt(iteratorType.StartOffset))
                    : null;
            case SymbolKind.Function:
                return Builtin("Callable");
            case SymbolKind.Signal or SymbolKind.EngineSignal:
                return Builtin("Signal");
            case SymbolKind.Enum when symbol is { Node: EnumNode @enum, Script: { } enumScript }:
                return new ScriptEnumType(enumScript, @enum);
            case SymbolKind.EnumValue:
                return Builtin("int");
            case SymbolKind.InnerClass when symbol is { Node: ClassNode inner, Script: { } innerScript }:
                return new ScriptType(innerScript, inner, IsMeta: true);
            case SymbolKind.ScriptClass when symbol is { Node: ClassNode tree, Script: { } classScript }:
                return new ScriptType(classScript, tree, IsMeta: true);
            case SymbolKind.Autoload when symbol is { Autoload: { } autoload, Project: { } project }:
                return AutoloadType(project, autoload);
            case SymbolKind.EngineClass or SymbolKind.BuiltInType when symbol.Api is ClassInfo @class:
                return new EngineType(@class, IsMeta: true);
            case SymbolKind.Singleton when symbol.Api is ClassInfo singleton:
                return new EngineType(singleton);
            case SymbolKind.EngineProperty when symbol.Api is ApiProperty property:
                return Resolver.FromApi(property.Type);
            case SymbolKind.EngineMethod or SymbolKind.GlobalFunction:
                return Builtin("Callable");
            case SymbolKind.EngineEnum or SymbolKind.GlobalEnum when symbol.Api is ApiEnumeration engineEnum:
                return new EngineEnumType(engineEnum);
            case SymbolKind.EngineConstant when symbol.Api is ApiConstant { Enum: not null } or ApiConstant { IntegerValue: not null }:
                return Builtin("int");
            default:
                return null;
        }
    }

    /// <summary>An autoload's value: its script's class, or its scene's root (its script, else its type).</summary>
    public static GDType? AutoloadType(GodotProject project, Autoload autoload)
    {
        if (autoload.ResPath.EndsWith(".gd", StringComparison.OrdinalIgnoreCase))
        {
            return project.ScriptAt(autoload.ResPath) is { Tree: { } tree } autoloadScript ? new ScriptType(autoloadScript, tree) : Builtin("Node");
        }

        return project.FromResPath(autoload.ResPath) is { } scenePath && project.Scene(scenePath) is { Root: { } root } ? SceneNodeType(project, root, 0) : Builtin("Node");
    }

    /// <summary>The type of the node <paramref name="path"/> names from the node this script is attached to; <c>Node</c> when no scene says.</summary>
    private GDType? NodeType(string path, int offset)
    {
        foreach (var (_, scene, node) in script.Project.NodesWithScript(script))
        {
            if (scene.Resolve(node, path) is { } target)
            {
                return SceneNodeType(script.Project, target, 0);
            }
        }

        _ = offset;
        return Builtin("Node");
    }

    // `x.get_node("Path")` where x is a script's node: that script's scenes.
    private GDType? NodeTypeFrom(GDType baseType, string path) =>
        baseType is ScriptType { Script: { } other } && !ReferenceEquals(other, script) ? new TreeTypes(other).NodeType(path, 0) : null;

    /// <summary>A scene node's type: its script's class, else its type, else (an instanced scene) that scene's root's.</summary>
    public static GDType? SceneNodeType(GodotProject project, SceneNode node, int depth)
    {
        if (node.Script is { } scriptPath && project.ScriptAt(scriptPath) is { Tree: { } tree } attached)
        {
            return new ScriptType(attached, tree);
        }

        if (node.Type is { } type && Resolver.Api.Find(type) is { } engine)
        {
            return new EngineType(engine);
        }

        if (node.Instance is { } instance && depth < 8 && project.FromResPath(instance) is { } scenePath && project.Scene(scenePath) is { Root: { } root })
        {
            return SceneNodeType(project, root, depth + 1);
        }

        return Builtin("Node");
    }

    // A loaded resource: a script as its class (`preload("res://enemy.gd").new()`), a scene as a PackedScene.
    private GDType? Loaded(string? path)
    {
        if (path is null)
        {
            return null;
        }

        if (path.EndsWith(".gd", StringComparison.OrdinalIgnoreCase) || path.StartsWith("uid://", StringComparison.Ordinal))
        {
            if (Resolver.ResolvePath(script, path) is { Tree: { } tree } loaded)
            {
                return new ScriptType(loaded, tree, IsMeta: true);
            }

            return path.StartsWith("uid://", StringComparison.Ordinal) ? Builtin("Resource") : Builtin("GDScript");
        }

        return path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".scn", StringComparison.OrdinalIgnoreCase) ? Builtin("PackedScene") : Builtin("Resource");
    }

    private static EngineType? Builtin(string name) => Resolver.Api.Find(name) is { } c ? new EngineType(c) : null;
}
