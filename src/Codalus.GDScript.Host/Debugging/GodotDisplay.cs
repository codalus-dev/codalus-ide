using System.Globalization;
using System.Text;

namespace Codalus.GDScript.Host.Debugging;

/// <summary>
/// How a decoded Variant reads in the Locals, Watch and Autos windows and in data tips: as Godot writes it (<c>str()</c>,
/// with strings quoted as GDScript writes them), and its GDScript type's name.
/// </summary>
internal static class GodotDisplay
{
    /// <summary>The most items a collection's one-line value shows before "…".</summary>
    private const int Preview = 10;

    public static string Value(object? value, string? className = null) => Value(value, className, depth: 0);

    private static string Value(object? value, string? className, int depth) => value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        long l => l.ToString(CultureInfo.InvariantCulture),
        double d => Float(d),
        string s => Quote(s),
        GodotStringName name => "&" + Quote(name.Value),
        GodotNodePath path => "^" + Quote(path.ToString()),
        GodotObjectId { Id: 0 } => "null",
        GodotObjectId id => $"<{className ?? "Object"}#{id.Id.ToString(CultureInfo.InvariantCulture)}>",
        WireObject o => $"<{o.ClassName}>",
        GodotRid rid => $"RID({rid.Id.ToString(CultureInfo.InvariantCulture)})",
        GodotCallable => "Callable()",
        GodotSignal signal => $"Signal({signal.Name})",
        GodotMath math => Math(math),
        WireArray array => depth > 2 ? "[…]" : "[" + List(array.Items.Select(i => Value(i, null, depth + 1)), array.Items.Count) + "]",
        GodotPacked packed => depth > 2 ? "[…]" : "[" + List(packed.Items.Select(i => Value(i, null, depth + 1)), packed.Items.Count) + "]",
        WireDictionary dictionary => depth > 2 ? "{…}" : dictionary.Entries.Count == 0 ? "{}"
            : "{ " + List(dictionary.Entries.Select(e => Value(e.Key, null, depth + 1) + ": " + Value(e.Value, null, depth + 1)), dictionary.Entries.Count) + " }",
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>The value's GDScript type: its Variant type's name, or an object's class (<paramref name="className"/>).</summary>
    public static string Type(object? value, string? className = null) => value switch
    {
        null => "null",
        bool => "bool",
        long => "int",
        double => "float",
        string => "String",
        GodotStringName => "StringName",
        GodotNodePath => "NodePath",
        GodotObjectId or WireObject => className is { Length: > 0 } ? className : value is WireObject o ? o.ClassName : "Object",
        GodotRid => "RID",
        GodotCallable => "Callable",
        GodotSignal => "Signal",
        GodotMath math => TypeName(math.Type),
        WireArray => "Array",
        GodotPacked packed => TypeName(packed.Type),
        WireDictionary => "Dictionary",
        _ => value.GetType().Name,
    };

    /// <summary>Whether the value has children to expand: a collection with items, or an object.</summary>
    public static bool HasChildren(object? value) => value switch
    {
        WireArray array => array.Items.Count > 0,
        GodotPacked packed => packed.Items.Count > 0,
        WireDictionary dictionary => dictionary.Entries.Count > 0,
        GodotObjectId { Id: > 0 } => true,
        WireObject { Properties.Count: > 0 } => true,
        GodotMath => true,
        _ => false,
    };

    /// <summary>A math value's components, named as GDScript names them (<c>x</c>, <c>y</c>; <c>r</c>, <c>g</c>…).</summary>
    public static IReadOnlyList<(string Name, object? Value)> Components(GodotMath math)
    {
        string[] names = math.Type switch
        {
            GodotType.Vector2 or GodotType.Vector2i => ["x", "y"],
            GodotType.Vector3 or GodotType.Vector3i => ["x", "y", "z"],
            GodotType.Vector4 or GodotType.Vector4i or GodotType.Quaternion => ["x", "y", "z", "w"],
            GodotType.Plane => ["x", "y", "z", "d"],
            GodotType.Color => ["r", "g", "b", "a"],
            GodotType.Rect2 or GodotType.Rect2i => ["position", "size"],
            GodotType.Aabb => ["position", "size"],
            GodotType.Transform2D => ["x", "y", "origin"],
            GodotType.Basis => ["x", "y", "z"],
            GodotType.Transform3D => ["basis", "origin"],
            GodotType.Projection => ["x", "y", "z", "w"],
            _ => [],
        };
        var integer = GodotVariant.MathShape(math.Type).Integer;
        object? Number(double d) => integer ? (long)d : d;
        GodotMath Part(GodotType type, int start, int count) => new(type, math.Values[start..(start + count)]);
        return math.Type switch
        {
            GodotType.Rect2 => [(names[0], Part(GodotType.Vector2, 0, 2)), (names[1], Part(GodotType.Vector2, 2, 2))],
            GodotType.Rect2i => [(names[0], Part(GodotType.Vector2i, 0, 2)), (names[1], Part(GodotType.Vector2i, 2, 2))],
            GodotType.Aabb => [(names[0], Part(GodotType.Vector3, 0, 3)), (names[1], Part(GodotType.Vector3, 3, 3))],
            GodotType.Transform2D => [.. names.Select((n, i) => (n, (object?)Part(GodotType.Vector2, i * 2, 2)))],
            GodotType.Basis => [.. names.Select((n, i) => (n, (object?)Part(GodotType.Vector3, i * 3, 3)))],
            GodotType.Transform3D => [(names[0], Part(GodotType.Basis, 0, 9)), (names[1], Part(GodotType.Vector3, 9, 3))],
            GodotType.Projection => [.. names.Select((n, i) => (n, (object?)Part(GodotType.Vector4, i * 4, 4)))],
            _ => [.. names.Zip(math.Values, (n, v) => (n, Number(v)))],
        };
    }

    /// <summary>GDScript's name of a Variant type (<c>Vector2</c>, <c>PackedStringArray</c>).</summary>
    public static string TypeName(GodotType type) => type switch
    {
        GodotType.Nil => "null",
        GodotType.Bool => "bool",
        GodotType.Int => "int",
        GodotType.Float => "float",
        GodotType.Vector2i => "Vector2i",
        GodotType.Rect2i => "Rect2i",
        GodotType.Vector3i => "Vector3i",
        GodotType.Vector4i => "Vector4i",
        GodotType.Aabb => "AABB",
        GodotType.Rid => "RID",
        _ => type.ToString(),
    };

    private static string Math(GodotMath math)
    {
        var integer = GodotVariant.MathShape(math.Type).Integer;
        string Number(double d) => integer ? ((long)d).ToString(CultureInfo.InvariantCulture) : Float(d);
        string Group(int start, int count) => "(" + string.Join(", ", math.Values.Skip(start).Take(count).Select(Number)) + ")";
        return math.Type switch
        {
            GodotType.Rect2 or GodotType.Rect2i => "[P: " + Group(0, 2) + ", S: " + Group(2, 2) + "]",
            GodotType.Aabb => "[P: " + Group(0, 3) + ", S: " + Group(3, 3) + "]",
            GodotType.Transform2D => "[X: " + Group(0, 2) + ", Y: " + Group(2, 2) + ", O: " + Group(4, 2) + "]",
            GodotType.Basis => "[X: " + Group(0, 3) + ", Y: " + Group(3, 3) + ", Z: " + Group(6, 3) + "]",
            GodotType.Transform3D => "[X: " + Group(0, 3) + ", Y: " + Group(3, 3) + ", Z: " + Group(6, 3) + ", O: " + Group(9, 3) + "]",
            GodotType.Projection => "[X: " + Group(0, 4) + ", Y: " + Group(4, 4) + ", Z: " + Group(8, 4) + ", W: " + Group(12, 4) + "]",
            _ => Group(0, math.Values.Length),
        };
    }

    /// <summary>A float as Godot prints one: whole numbers keep ".0", others their shortest round-trip form.</summary>
    public static string Float(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? "inf" : "-inf";
        }

        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) || text.Contains('E', StringComparison.Ordinal) ? text.Replace("E", "e", StringComparison.Ordinal) : text + ".0";
    }

    /// <summary>A string as GDScript writes it: in double quotes, with its escapes.</summary>
    public static string Quote(string text)
    {
        var builder = new StringBuilder(text.Length + 2).Append('"');
        foreach (var c in text)
        {
            builder.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => c.ToString(),
            });
        }

        return builder.Append('"').ToString();
    }

    private static string List(IEnumerable<string> items, int count)
    {
        var shown = string.Join(", ", items.Take(Preview));
        return count > Preview ? shown + ", …" : shown;
    }
}
