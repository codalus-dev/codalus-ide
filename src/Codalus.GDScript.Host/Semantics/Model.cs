using Codalus.GDScript.Api;
using Codalus.GDScript.Host.Project;

namespace Codalus.GDScript.Host.Semantics;

/// <summary>What an expression is known to be: an engine class or built-in type, a script's class, or an enum.</summary>
internal abstract record GDType
{
    /// <summary>The type itself (<c>Node.</c>, <c>MyClass.</c>), not a value of it.</summary>
    public abstract bool IsMeta { get; }

    public abstract string DisplayName { get; }
}

/// <summary>An engine class (<c>Node2D</c>) or built-in type (<c>Vector2</c>).</summary>
internal sealed record EngineType(ClassInfo Class, bool IsMeta = false) : GDType
{
    public override bool IsMeta { get; } = IsMeta;

    public override string DisplayName => Class.Name;
}

/// <summary>A script's class: its own (<see cref="ScriptAnalysis.Tree"/>) or an inner class.</summary>
internal sealed record ScriptType(ScriptAnalysis Script, ClassNode Class, bool IsMeta = false) : GDType
{
    public override bool IsMeta { get; } = IsMeta;

    public override string DisplayName =>
        Class.Identifier?.Name is { Length: > 0 } name
            ? ReferenceEquals(Class, Script.Tree) || Class.Outer is null ? name : ScriptTypes.QualifiedName(Class)
            : Script.ResPath;
}

/// <summary>A script's named enum, as its values' container (<c>State.IDLE</c>).</summary>
internal sealed record ScriptEnumType(ScriptAnalysis Script, EnumNode Enum) : GDType
{
    public override bool IsMeta => true;

    public override string DisplayName => Enum.Identifier?.Name ?? "enum";
}

/// <summary>An engine enum, as its values' container (<c>Node.ProcessMode</c>, <c>Error</c>).</summary>
internal sealed record EngineEnumType(ApiEnumeration Enum) : GDType
{
    public override bool IsMeta => true;

    public override string DisplayName => Enum.QualifiedName;
}

internal enum SymbolKind
{
    LocalVariable,
    LocalConstant,
    Parameter,
    Iterator,
    PatternBind,
    Variable,
    Constant,
    Function,
    Signal,
    Enum,
    EnumValue,
    InnerClass,
    ScriptClass,
    Autoload,
    EngineClass,
    BuiltInType,
    Singleton,
    EngineMethod,
    EngineProperty,
    EngineSignal,
    EngineConstant,
    EngineEnum,
    GlobalFunction,
    GlobalConstant,
    GlobalEnum,
}

/// <summary>
/// What a name refers to. A script's own declaration has <see cref="Script"/> and <see cref="Node"/> (the declaring
/// node: a variable, function, signal, enum, class…; the identifier of a loop variable or pattern binding), and its
/// <see cref="Owner"/> class for a member; the engine's has <see cref="Api"/>; an autoload has <see cref="Autoload"/>.
/// </summary>
internal sealed class Symbol
{
    public required SymbolKind Kind { get; init; }

    public required string Name { get; init; }

    public ScriptAnalysis? Script { get; init; }

    public Node? Node { get; init; }

    public ClassNode? Owner { get; init; }

    public EnumNode.Value? EnumValue { get; init; }

    public ApiMember? Api { get; init; }

    public Autoload? Autoload { get; init; }

    /// <summary>A loop variable's <c>for</c>.</summary>
    public ForNode? ForStatement { get; init; }

    /// <summary>The project whose autoload it is (an autoload's script is read from it).</summary>
    public GodotProject? Project { get; init; }

    /// <summary>Declared by the project's scripts (renamed with them), not the engine or a setting.</summary>
    public bool IsDeclaredInScript => Script is not null && Kind is not (SymbolKind.Autoload);

    public bool IsEngine => Api is not null;

    /// <summary>The name in its declaration, or null (a script's own class without <c>class_name</c>).</summary>
    public IdentifierNode? NameNode => Node switch
    {
        _ when EnumValue is not null => EnumValue.Identifier,
        AssignableNode a => a.Identifier,
        FunctionNode f => f.Identifier,
        SignalNode s => s.Identifier,
        EnumNode e => e.Identifier,
        ClassNode c => c.Identifier,
        IdentifierNode i => i,
        _ => null,
    };

    /// <summary>Identifies the declaration across analyses of the same file (each edit makes new nodes).</summary>
    public string Key => Script is not null
        ? $"{Script.Path}|{(NameNode ?? Node)?.StartOffset ?? -1}|{Name}"
        : Api is not null ? "api|" + Api : $"{Kind}|{Name}";
}

internal static class ScriptTypes
{
    /// <summary>An inner class's name with its outer classes' (<c>Outer.Inner</c>).</summary>
    public static string QualifiedName(ClassNode @class)
    {
        var names = new List<string>();
        for (var c = @class; c is not null && c.Outer is not null; c = c.Outer)
        {
            names.Add(c.Identifier?.Name ?? "?");
        }

        names.Reverse();
        return string.Join('.', names);
    }
}
