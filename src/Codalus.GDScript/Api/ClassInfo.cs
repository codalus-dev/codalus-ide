namespace Codalus.GDScript.Api;

/// <summary>
/// A class of the engine, a built-in Variant type, or a global scope (<c>@GlobalScope</c>, <c>@GDScript</c>), as
/// Godot's class reference documents it. The <c>Find…</c> methods look in the class and then in the classes it
/// inherits from; the <c>Get…</c> methods look in the class alone.
/// </summary>
public sealed class ClassInfo : ApiMember
{
    private readonly Dictionary<string, ApiMethod> _methods = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ApiProperty> _properties = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ApiSignal> _signals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ApiConstant> _constants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ApiEnumeration> _enums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ApiAnnotation> _annotations = new(StringComparer.Ordinal);

    internal ClassInfo(string name, string? inherits, ClassKind kind) : base(name)
    {
        Inherits = inherits;
        Kind = kind;
    }

    /// <summary>The name of the class it inherits from; null for <c>Object</c>, built-in types and global scopes.</summary>
    public string? Inherits { get; }

    /// <summary>The class it inherits from, when the API has it.</summary>
    public ClassInfo? Base { get; internal set; }

    /// <summary>What it is.</summary>
    public ClassKind Kind { get; }

    /// <summary>Whether it's a built-in Variant type (<c>int</c>, <c>Vector2</c>, <c>Array</c>…).</summary>
    public bool IsBuiltIn => Kind == ClassKind.BuiltIn;

    /// <summary>Whether it's an engine singleton, reached by its name from any script (<c>Input</c>, <c>Engine</c>…).</summary>
    public bool IsSingleton { get; internal set; }

    /// <summary>Whether it exists only in Godot's editor (<c>EditorPlugin</c>, <c>EditorInterface</c>…).</summary>
    public bool IsEditorOnly { get; internal set; }

    /// <summary>Its methods (for a global scope, the global functions), by name.</summary>
    public IReadOnlyList<ApiMethod> Methods { get; internal set; } = [];

    /// <summary>Its properties (for <c>@GlobalScope</c>, the singletons), by name.</summary>
    public IReadOnlyList<ApiProperty> Properties { get; internal set; } = [];

    /// <summary>Its signals, by name.</summary>
    public IReadOnlyList<ApiSignal> Signals { get; internal set; } = [];

    /// <summary>Its constants, the values of its enums among them, in declaration order (plain constants first).</summary>
    public IReadOnlyList<ApiConstant> Constants { get; internal set; } = [];

    /// <summary>Its enums and bitfields, by name.</summary>
    public IReadOnlyList<ApiEnumeration> Enums { get; internal set; } = [];

    /// <summary>A built-in type's operators, with this type on the left.</summary>
    public IReadOnlyList<ApiOperator> Operators { get; internal set; } = [];

    /// <summary>A built-in type's constructors.</summary>
    public IReadOnlyList<ApiConstructor> Constructors { get; internal set; } = [];

    /// <summary><c>@GDScript</c>'s annotations, by name.</summary>
    public IReadOnlyList<ApiAnnotation> Annotations { get; internal set; } = [];

    /// <summary>The class and the classes it inherits from, nearest first.</summary>
    public IEnumerable<ClassInfo> SelfAndBases()
    {
        for (ClassInfo? c = this; c is not null; c = c.Base)
            yield return c;
    }

    /// <summary>
    /// Whether it is <paramref name="baseName"/> or inherits from it (as Godot's <c>ClassDB::is_parent_class</c>):
    /// <c>Node2D</c> is a subclass of <c>Node</c>, <c>CanvasItem</c> and itself.
    /// </summary>
    public bool IsSubclassOf(string baseName)
    {
        foreach (ClassInfo c in SelfAndBases())
        {
            if (string.Equals(c.Name, baseName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>Its own method named <paramref name="name"/>.</summary>
    public ApiMethod? GetMethod(string name) => _methods.GetValueOrDefault(name);

    /// <summary>Its own property named <paramref name="name"/>.</summary>
    public ApiProperty? GetProperty(string name) => _properties.GetValueOrDefault(name);

    /// <summary>Its own signal named <paramref name="name"/>.</summary>
    public ApiSignal? GetSignal(string name) => _signals.GetValueOrDefault(name);

    /// <summary>Its own constant or enum value named <paramref name="name"/>.</summary>
    public ApiConstant? GetConstant(string name) => _constants.GetValueOrDefault(name);

    /// <summary>Its own enum named <paramref name="name"/> (<c>ProcessMode</c>, not <c>Node.ProcessMode</c>).</summary>
    public ApiEnumeration? GetEnum(string name) => _enums.GetValueOrDefault(name);

    /// <summary>The annotation named <paramref name="name"/>, with or without its <c>@</c>.</summary>
    public ApiAnnotation? GetAnnotation(string name) =>
        _annotations.GetValueOrDefault(name.StartsWith('@') ? name : "@" + name);

    /// <summary>The method named <paramref name="name"/>, its own or inherited (the nearest).</summary>
    public ApiMethod? FindMethod(string name) => Walk(name, static (c, n) => c.GetMethod(n));

    /// <summary>
    /// The property named <paramref name="name"/>, its own or inherited (the nearest, so a property a class restates
    /// with another default comes with that default, and the description of the class that declares it).
    /// </summary>
    public ApiProperty? FindProperty(string name) => Walk(name, static (c, n) => c.GetProperty(n));

    /// <summary>The signal named <paramref name="name"/>, its own or inherited.</summary>
    public ApiSignal? FindSignal(string name) => Walk(name, static (c, n) => c.GetSignal(n));

    /// <summary>The constant or enum value named <paramref name="name"/>, its own or inherited.</summary>
    public ApiConstant? FindConstant(string name) => Walk(name, static (c, n) => c.GetConstant(n));

    /// <summary>The enum named <paramref name="name"/>, its own or inherited.</summary>
    public ApiEnumeration? FindEnum(string name) => Walk(name, static (c, n) => c.GetEnum(n));

    /// <summary>
    /// A built-in type's operator <paramref name="op"/> (<c>+</c>, <c>==</c>, <c>[]</c>, <c>unary-</c>…) with
    /// <paramref name="rightType"/> on the right (null for a unary operator); an operator documented with a
    /// <c>Variant</c> right operand matches any.
    /// </summary>
    public ApiOperator? FindOperator(string op, string? rightType)
    {
        ApiOperator? any = null;
        foreach (ApiOperator o in Operators)
        {
            if (!string.Equals(o.Operator, op, StringComparison.Ordinal))
                continue;
            if (rightType is null ? o.RightType is null : o.RightType?.Text == rightType)
                return o;
            if (rightType is not null && o.RightType is { IsVariant: true })
                any ??= o;
        }
        return any;
    }

    private T? Walk<T>(string name, Func<ClassInfo, string, T?> get) where T : class
    {
        foreach (ClassInfo c in SelfAndBases())
        {
            if (get(c, name) is { } found)
                return found;
        }
        return null;
    }

    internal void Index()
    {
        foreach (ApiMethod m in Methods)
            _methods.TryAdd(m.Name, m);
        foreach (ApiProperty p in Properties)
            _properties.TryAdd(p.Name, p);
        foreach (ApiSignal s in Signals)
            _signals.TryAdd(s.Name, s);
        foreach (ApiConstant k in Constants)
            _constants.TryAdd(k.Name, k);
        foreach (ApiEnumeration e in Enums)
            _enums.TryAdd(e.Name, e);
        foreach (ApiAnnotation a in Annotations)
            _annotations.TryAdd(a.Name, a);
    }
}
