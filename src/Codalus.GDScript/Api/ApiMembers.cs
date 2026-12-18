namespace Codalus.GDScript.Api;

/// <summary>What a <see cref="ClassInfo"/> is.</summary>
public enum ClassKind
{
    /// <summary>A class of the engine, <c>Object</c> or one inheriting from it.</summary>
    Object,

    /// <summary>A built-in Variant type: <c>int</c>, <c>String</c>, <c>Vector2</c>, <c>Array</c>, <c>Callable</c>…</summary>
    BuiltIn,

    /// <summary><c>@GlobalScope</c> or <c>@GDScript</c>: global functions, constants, enums and annotations.</summary>
    Global,

    /// <summary><c>Variant</c> itself, the type of any value.</summary>
    Variant,
}

/// <summary>The documentation every member carries.</summary>
public abstract class ApiMember
{
    private protected ApiMember(string name) => Name = name;

    /// <summary>Its name.</summary>
    public string Name { get; }

    /// <summary>The first sentence of its description, in Markdown; null when Godot documents none.</summary>
    public string? Description { get; internal set; }

    /// <summary>Why it's deprecated and what to use instead (empty when Godot says only that it is); null when it isn't.</summary>
    public string? Deprecated { get; internal set; }

    /// <summary>Why it's experimental (empty when Godot says only that it is); null when it isn't.</summary>
    public string? Experimental { get; internal set; }

    /// <summary>The class, built-in type or global scope that declares it (null for a class itself).</summary>
    public ClassInfo? DeclaringClass { get; internal set; }

    /// <inheritdoc/>
    public override string ToString() => DeclaringClass is null ? Name : DeclaringClass.Name + "." + Name;
}

/// <summary>A parameter of a method, signal, constructor or annotation.</summary>
public sealed class ApiParameter(string name, ApiType type, string? defaultValue)
{
    /// <summary>Its name.</summary>
    public string Name { get; } = name;

    /// <summary>Its type.</summary>
    public ApiType Type { get; } = type;

    /// <summary>Its default value as Godot writes it (<c>false</c>, <c>Vector2(0, 0)</c>, <c>&amp;""</c>); null when it has none.</summary>
    public string? DefaultValue { get; } = defaultValue;

    /// <summary>Whether a call may leave it out.</summary>
    public bool IsOptional => DefaultValue is not null;

    /// <inheritdoc/>
    public override string ToString() =>
        DefaultValue is null ? Name + ": " + Type.DisplayName : Name + ": " + Type.DisplayName + " = " + DefaultValue;
}

/// <summary>A method, a global function or a built-in type's method.</summary>
public sealed class ApiMethod : ApiMember
{
    internal ApiMethod(string name, ApiType returnType, IReadOnlyList<ApiParameter> parameters, string? qualifiers) : base(name)
    {
        ReturnType = returnType;
        Parameters = parameters;
        Qualifiers = qualifiers ?? "";
        foreach (string q in Qualifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (q)
            {
                case "const": IsConst = true; break;
                case "static": IsStatic = true; break;
                case "vararg": IsVararg = true; break;
                case "virtual": IsVirtual = true; break;
                case "required": IsRequired = true; break;
            }
        }
    }

    /// <summary>What it returns (<see cref="ApiType.IsVoid"/> when nothing).</summary>
    public ApiType ReturnType { get; }

    /// <summary>Its parameters.</summary>
    public IReadOnlyList<ApiParameter> Parameters { get; }

    /// <summary>Godot's qualifiers, space-separated (<c>const</c>, <c>static</c>, <c>vararg</c>, <c>virtual</c>, <c>required</c>).</summary>
    public string Qualifiers { get; }

    /// <summary>Whether it doesn't change the object.</summary>
    public bool IsConst { get; }

    /// <summary>Whether it's called on the type rather than on a value.</summary>
    public bool IsStatic { get; }

    /// <summary>Whether it takes any number of arguments after its parameters.</summary>
    public bool IsVararg { get; }

    /// <summary>Whether a script overrides it (<c>_ready</c>, <c>_process</c>…).</summary>
    public bool IsVirtual { get; }

    /// <summary>Whether a script extending the class must override it.</summary>
    public bool IsRequired { get; }

    /// <summary>The number of arguments a call must pass.</summary>
    public int RequiredParameterCount => Parameters.Count(p => !p.IsOptional);
}

/// <summary>A property of a class or a built-in type.</summary>
public sealed class ApiProperty : ApiMember
{
    internal ApiProperty(string name, ApiType type, string? setter, string? getter, string? defaultValue, string? overrides) : base(name)
    {
        Type = type;
        Setter = setter;
        Getter = getter;
        DefaultValue = defaultValue;
        Overrides = overrides;
    }

    /// <summary>Its type.</summary>
    public ApiType Type { get; }

    /// <summary>The method that sets it; null for a built-in type's field and a read-only property.</summary>
    public string? Setter { get; }

    /// <summary>The method that reads it; null for a built-in type's field.</summary>
    public string? Getter { get; }

    /// <summary>Its default value as Godot writes it; null when it has none.</summary>
    public string? DefaultValue { get; }

    /// <summary>The class whose property this one restates with another default; null when it's the class's own.</summary>
    public string? Overrides { get; }

    /// <summary>Whether a script can't set it: a class's property with a getter and no setter.</summary>
    public bool IsReadOnly => Getter is not null && Setter is null;
}

/// <summary>A signal.</summary>
public sealed class ApiSignal : ApiMember
{
    internal ApiSignal(string name, IReadOnlyList<ApiParameter> parameters) : base(name) => Parameters = parameters;

    /// <summary>The arguments it's emitted with.</summary>
    public IReadOnlyList<ApiParameter> Parameters { get; }
}

/// <summary>A constant, or a value of an enum.</summary>
public sealed class ApiConstant : ApiMember
{
    internal ApiConstant(string name, string value) : base(name) => Value = value;

    /// <summary>Its value as Godot writes it (<c>10</c>, <c>3.14159265358979</c>, <c>inf</c>, <c>Vector2(0, 0)</c>).</summary>
    public string Value { get; }

    /// <summary>The enum it belongs to; null for a plain constant.</summary>
    public ApiEnumeration? Enum { get; internal set; }

    /// <summary>Its value as an integer, when it is one.</summary>
    public long? IntegerValue =>
        long.TryParse(Value, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long v) ? v : null;
}

/// <summary>An enum or a bitfield.</summary>
public sealed class ApiEnumeration : ApiMember
{
    internal ApiEnumeration(string name, bool isBitfield, IReadOnlyList<ApiConstant> values) : base(name)
    {
        IsBitfield = isBitfield;
        Values = values;
    }

    /// <summary>Whether its values are flags to combine.</summary>
    public bool IsBitfield { get; }

    /// <summary>Its values, in declaration order.</summary>
    public IReadOnlyList<ApiConstant> Values { get; }

    /// <summary>Its name as a type: <c>Node.ProcessMode</c>, or the name alone for a global enum.</summary>
    public string QualifiedName => DeclaringClass is null || DeclaringClass.Kind == ClassKind.Global ? Name : DeclaringClass.Name + "." + Name;
}

/// <summary>An operator of a built-in type, with the type on its left.</summary>
public sealed class ApiOperator : ApiMember
{
    internal ApiOperator(string op, ApiType? right, ApiType returnType) : base(op)
    {
        RightType = right;
        ReturnType = returnType;
    }

    /// <summary>The operator: <c>+</c>, <c>==</c>, <c>[]</c> (indexing), <c>unary-</c>, <c>unary+</c>, <c>~</c>…</summary>
    public string Operator => Name;

    /// <summary>The right operand's type; null for a unary operator.</summary>
    public ApiType? RightType { get; }

    /// <summary>Whether it takes one operand.</summary>
    public bool IsUnary => RightType is null;

    /// <summary>The result's type.</summary>
    public ApiType ReturnType { get; }
}

/// <summary>A constructor of a built-in type.</summary>
public sealed class ApiConstructor : ApiMember
{
    internal ApiConstructor(string typeName, IReadOnlyList<ApiParameter> parameters) : base(typeName) => Parameters = parameters;

    /// <summary>Its parameters (none for the default value).</summary>
    public IReadOnlyList<ApiParameter> Parameters { get; }
}

/// <summary>A GDScript annotation (<c>@export</c>, <c>@onready</c>, <c>@tool</c>…).</summary>
public sealed class ApiAnnotation : ApiMember
{
    internal ApiAnnotation(string name, IReadOnlyList<ApiParameter> parameters, string? qualifiers) : base(name)
    {
        Parameters = parameters;
        IsVararg = (qualifiers ?? "").Contains("vararg", StringComparison.Ordinal);
    }

    /// <summary>Its parameters.</summary>
    public IReadOnlyList<ApiParameter> Parameters { get; }

    /// <summary>Whether it takes any number of arguments after its parameters.</summary>
    public bool IsVararg { get; }
}
