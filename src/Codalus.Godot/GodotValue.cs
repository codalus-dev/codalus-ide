using System.Collections.Immutable;
using System.Globalization;

namespace Codalus.Godot;

/// <summary>
/// A value of Godot's text formats (a Variant as <c>core/variant/variant_parser.cpp</c> writes it), kept as written: the
/// readers need strings, paths and resource references, never the engine's objects. Constructors (<c>Vector2(…)</c>,
/// <c>ExtResource("1_ab")</c>, <c>NodePath("…")</c>, <c>Object(InputEventKey, "k": v)</c>, <c>Array[int]([…])</c>) are
/// <see cref="GodotConstruct"/>.
/// </summary>
public abstract record GodotValue
{
    public static GodotValue Null { get; } = new GodotNull();

    /// <summary>The text of a string, a string name (<c>&amp;"…"</c>) or a <c>NodePath("…")</c>; null for anything else.</summary>
    public virtual string? AsString => null;

    /// <summary>A boolean's value; null for anything else.</summary>
    public virtual bool? AsBool => null;

    /// <summary>An integer's value; null for anything else.</summary>
    public virtual long? AsInteger => null;
}

public sealed record GodotNull : GodotValue
{
    public override string ToString() => "null";
}

public sealed record GodotBool(bool Value) : GodotValue
{
    public override bool? AsBool => Value;

    public override string ToString() => Value ? "true" : "false";
}

public sealed record GodotInteger(long Value) : GodotValue
{
    public override long? AsInteger => Value;

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

public sealed record GodotReal(double Value) : GodotValue
{
    public override string ToString() => Value.ToString("R", CultureInfo.InvariantCulture);
}

/// <summary>A string, or a string name (<c>&amp;"…"</c>) when <see cref="IsStringName"/>.</summary>
public sealed record GodotString(string Value, bool IsStringName = false) : GodotValue
{
    public override string? AsString => Value;

    public override string ToString() => (IsStringName ? "&" : string.Empty) + "\"" + Value + "\"";
}

/// <summary>A color written as <c>#rrggbb[aa]</c>.</summary>
public sealed record GodotHtmlColor(string Html) : GodotValue
{
    public override string ToString() => Html;
}

/// <summary>A bare identifier: an <c>Object(…)</c>'s class, a typed array's element type.</summary>
public sealed record GodotIdentifier(string Name) : GodotValue
{
    public override string ToString() => Name;
}

public sealed record GodotArray(ImmutableArray<GodotValue> Items) : GodotValue
{
    public override string ToString() => "[" + string.Join(", ", Items) + "]";
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "The name of the Variant type in Godot.")]
public sealed record GodotDictionary(ImmutableArray<KeyValuePair<GodotValue, GodotValue>> Entries) : GodotValue
{
    /// <summary>The value of the entry whose key is the string (or string name) <paramref name="key"/>.</summary>
    public GodotValue? this[string key] => Entries.FirstOrDefault(e => e.Key.AsString == key).Value;

    public override string ToString() => "{" + string.Join(", ", Entries.Select(e => e.Key + ": " + e.Value)) + "}";
}

/// <summary>A <c>"key": value</c> pair of an <c>Object(…)</c> constructor.</summary>
public sealed record GodotPair(GodotValue Key, GodotValue Value) : GodotValue
{
    public override string ToString() => Key + ": " + Value;
}

/// <summary>
/// A constructor: <c>Name[TypeArguments](Arguments)</c>. <c>ExtResource("id")</c> and <c>SubResource("id")</c> refer to
/// the file's resources by id, <c>Resource("path")</c> to a file.
/// </summary>
public sealed record GodotConstruct(string Name, ImmutableArray<GodotValue> TypeArguments, ImmutableArray<GodotValue> Arguments) : GodotValue
{
    public override string? AsString => Name is "NodePath" or "StringName" && Arguments.Length == 1 ? Arguments[0].AsString : null;

    /// <summary>The id of an <c>ExtResource("id")</c>; null for anything else.</summary>
    public string? ExtResourceId => Name == "ExtResource" && Arguments.Length >= 1 ? Arguments[0].AsString : null;

    /// <summary>The id of a <c>SubResource("id")</c>; null for anything else.</summary>
    public string? SubResourceId => Name == "SubResource" && Arguments.Length >= 1 ? Arguments[0].AsString : null;

    public override string ToString() =>
        Name + (TypeArguments.IsDefaultOrEmpty ? string.Empty : "[" + string.Join(", ", TypeArguments) + "]") + "(" + string.Join(", ", Arguments) + ")";
}
