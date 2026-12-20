using System.Globalization;
using System.Text;

namespace Codalus.GDScript.Host.Debugging;

/// <summary>A resource a scene refers to by its id: <c>ExtResource("1_abc")</c> or <c>SubResource("Shape_x")</c>.</summary>
internal sealed record GodotResourceRef(bool External, string Id);

/// <summary>
/// Godot's text form of a Variant (<c>core/variant/variant_parser.cpp</c>, MIT), as <c>.tscn</c> and <c>.tres</c> files and
/// the Live Property Explorer write values: <c>null</c>, <c>true</c>, numbers, <c>"strings"</c>, <c>&amp;"names"</c>,
/// <c>^"node/paths"</c>, constructors (<c>Vector2(1, 2)</c>, <c>Color(…)</c>, <c>PackedStringArray(…)</c>,
/// <c>NodePath(…)</c>, <c>ExtResource(…)</c>), <c>[arrays]</c> (typed ones too) and <c>{ dictionaries }</c>. Decodes to
/// the same values as <see cref="GodotVariant"/>, so they can be sent to the game.
/// </summary>
internal ref struct GodotText
{
    private readonly ReadOnlySpan<char> _text;
    private int _position;

    private GodotText(ReadOnlySpan<char> text, int position = 0)
    {
        _text = text;
        _position = position;
    }

    /// <summary>The position after the last value read.</summary>
    public readonly int Position => _position;

    /// <summary>One whole value; throws <see cref="FormatException"/> with what's wrong.</summary>
    public static object? Parse(string text)
    {
        var parser = new GodotText(text);
        var value = parser.Value();
        parser.SkipSpace();
        return parser._position < parser._text.Length ? throw new FormatException($"Unexpected '{parser._text[parser._position]}' after the value.") : value;
    }

    /// <summary>The value that starts at <paramref name="start"/>, and where it ends.</summary>
    public static (object? Value, int End) ParseAt(ReadOnlySpan<char> text, int start)
    {
        var parser = new GodotText(text, start);
        var value = parser.Value();
        return (value, parser._position);
    }

    private static readonly Dictionary<string, GodotType> s_math = new(StringComparer.Ordinal)
    {
        ["Vector2"] = GodotType.Vector2,
        ["Vector2i"] = GodotType.Vector2i,
        ["Rect2"] = GodotType.Rect2,
        ["Rect2i"] = GodotType.Rect2i,
        ["Vector3"] = GodotType.Vector3,
        ["Vector3i"] = GodotType.Vector3i,
        ["Transform2D"] = GodotType.Transform2D,
        ["Vector4"] = GodotType.Vector4,
        ["Vector4i"] = GodotType.Vector4i,
        ["Plane"] = GodotType.Plane,
        ["Quaternion"] = GodotType.Quaternion,
        ["AABB"] = GodotType.Aabb,
        ["Basis"] = GodotType.Basis,
        ["Transform3D"] = GodotType.Transform3D,
        ["Projection"] = GodotType.Projection,
        ["Color"] = GodotType.Color,
    };

    private static readonly Dictionary<string, GodotType> s_packed = new(StringComparer.Ordinal)
    {
        ["PackedByteArray"] = GodotType.PackedByteArray,
        ["PackedInt32Array"] = GodotType.PackedInt32Array,
        ["PackedInt64Array"] = GodotType.PackedInt64Array,
        ["PackedFloat32Array"] = GodotType.PackedFloat32Array,
        ["PackedFloat64Array"] = GodotType.PackedFloat64Array,
        ["PackedStringArray"] = GodotType.PackedStringArray,
        ["PackedVector2Array"] = GodotType.PackedVector2Array,
        ["PackedVector3Array"] = GodotType.PackedVector3Array,
        ["PackedColorArray"] = GodotType.PackedColorArray,
        ["PackedVector4Array"] = GodotType.PackedVector4Array,
    };

    /// <summary>Whether <paramref name="name"/> is a math type's constructor, and which type.</summary>
    public static bool IsMathType(string name, out GodotType type) => s_math.TryGetValue(name, out type);

    private object? Value()
    {
        SkipSpace();
        if (_position >= _text.Length)
        {
            throw new FormatException("A value was expected.");
        }

        var c = _text[_position];
        switch (c)
        {
            case '"':
                return String();
            case '&' when Peek(1) == '"':
                _position++;
                return new GodotStringName(String());
            case '^' when Peek(1) == '"':
                _position++;
                return GodotNodePath.Parse(String());
            case '[':
                return Array();
            case '{':
                return Dictionary();
        }

        if (c is '-' or '+' or '.' || char.IsAsciiDigit(c))
        {
            return Number();
        }

        if (!IsIdentifierStart(c))
        {
            throw new FormatException($"Unexpected '{c}'.");
        }

        var name = Identifier();
        switch (name)
        {
            case "null" or "nil":
                return null;
            case "true":
                return true;
            case "false":
                return false;
            case "inf":
                return double.PositiveInfinity;
            case "inf_neg":
                return double.NegativeInfinity;
            case "nan":
                return double.NaN;
        }

        SkipSpace();
        if (name == "Array" && Peek(0) == '[')
        {
            // A typed array: Array[int]([1, 2]); the type is the game's to check.
            SkipBalanced('[', ']');
            Expect('(');
            var items = Array();
            Expect(')');
            return items;
        }

        if (name == "Dictionary" && Peek(0) == '[')
        {
            SkipBalanced('[', ']');
            Expect('(');
            var entries = Dictionary();
            Expect(')');
            return entries;
        }

        var arguments = Arguments(name);
        if (s_math.TryGetValue(name, out var math))
        {
            return Math(math, arguments, name);
        }

        if (s_packed.TryGetValue(name, out var packed))
        {
            return Packed(packed, arguments, name);
        }

        return name switch
        {
            "String" when arguments is [string s] => s,
            "StringName" when arguments is [string s] => new GodotStringName(s),
            "NodePath" when arguments is [string s] => GodotNodePath.Parse(s),
            "ExtResource" when arguments is [string or long] => new GodotResourceRef(true, Text(arguments[0])),
            "SubResource" when arguments is [string or long] => new GodotResourceRef(false, Text(arguments[0])),
            "Array" when arguments is [WireArray a] => a,
            "Array" when arguments.Count == 0 => new WireArray([]),
            "Dictionary" when arguments is [WireDictionary d] => d,
            "Dictionary" when arguments.Count == 0 => new WireDictionary([]),
            "Callable" when arguments.Count == 0 => new GodotCallable(),
            "RID" when arguments.Count == 0 => new GodotRid(0),
            "RID" when arguments is [long id] => new GodotRid(unchecked((ulong)id)),
            _ => throw new FormatException($"{name}(…) isn't a value Godot's text form has, or not with these arguments."),
        };

        static string Text(object? argument) => argument as string ?? Convert.ToString(argument, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static GodotMath Math(GodotType type, List<object?> arguments, string name)
    {
        var (count, _) = GodotVariant.MathShape(type);
        if (type == GodotType.Color && arguments.Count == 3)
        {
            arguments.Add(1.0); // Color(r, g, b): opaque
        }

        if (arguments.Count != count || arguments.Any(a => a is not (long or double)))
        {
            throw new FormatException($"{name} takes {count} numbers.");
        }

        return new GodotMath(type, [.. arguments.Select(a => Convert.ToDouble(a, CultureInfo.InvariantCulture))]);
    }

    private static GodotPacked Packed(GodotType type, List<object?> arguments, string name)
    {
        if (type == GodotType.PackedByteArray && arguments is [string base64])
        {
            // Godot 4.3+ writes a byte array as base64.
            return new GodotPacked(type, [.. Convert.FromBase64String(base64).Select(b => (object?)(long)b)]);
        }

        if (type == GodotType.PackedStringArray)
        {
            return arguments.All(a => a is string)
                ? new GodotPacked(type, arguments)
                : throw new FormatException($"{name} takes strings.");
        }

        if (arguments.Any(a => a is not (long or double)))
        {
            throw new FormatException($"{name} takes numbers.");
        }

        var (component, size) = type switch
        {
            GodotType.PackedVector2Array => (GodotType.Vector2, 2),
            GodotType.PackedVector3Array => (GodotType.Vector3, 3),
            GodotType.PackedVector4Array => (GodotType.Vector4, 4),
            GodotType.PackedColorArray => (GodotType.Color, 4),
            _ => (GodotType.Nil, 1),
        };
        if (size == 1)
        {
            var floats = type is GodotType.PackedFloat32Array or GodotType.PackedFloat64Array;
            return new GodotPacked(type, [.. arguments.Select(a => floats ? (object?)Convert.ToDouble(a, CultureInfo.InvariantCulture) : Convert.ToInt64(a, CultureInfo.InvariantCulture))]);
        }

        if (arguments.Count % size != 0)
        {
            throw new FormatException($"{name} takes a multiple of {size} numbers.");
        }

        var numbers = arguments.Select(a => Convert.ToDouble(a, CultureInfo.InvariantCulture)).ToArray();
        return new GodotPacked(type, [.. Enumerable.Range(0, numbers.Length / size).Select(i => (object?)new GodotMath(component, numbers[(i * size)..((i + 1) * size)]))]);
    }

    private List<object?> Arguments(string name)
    {
        if (Peek(0) != '(')
        {
            throw new FormatException($"'{name}' isn't a value: a constructor needs its arguments in parentheses.");
        }

        _position++;
        List<object?> arguments = [];
        SkipSpace();
        if (Peek(0) == ')')
        {
            _position++;
            return arguments;
        }

        while (true)
        {
            arguments.Add(Value());
            SkipSpace();
            var c = Peek(0);
            _position++;
            if (c == ')')
            {
                return arguments;
            }

            if (c != ',')
            {
                throw new FormatException($"',' or ')' was expected in {name}(…).");
            }
        }
    }

    private WireArray Array()
    {
        Expect('[');
        List<object?> items = [];
        SkipSpace();
        if (Peek(0) == ']')
        {
            _position++;
            return new WireArray(items);
        }

        while (true)
        {
            items.Add(Value());
            SkipSpace();
            var c = Peek(0);
            _position++;
            if (c == ']')
            {
                return new WireArray(items);
            }

            if (c != ',')
            {
                throw new FormatException("',' or ']' was expected in the array.");
            }

            SkipSpace();
            if (Peek(0) == ']')
            {
                _position++;
                return new WireArray(items); // a trailing comma
            }
        }
    }

    private WireDictionary Dictionary()
    {
        Expect('{');
        List<KeyValuePair<object?, object?>> entries = [];
        SkipSpace();
        if (Peek(0) == '}')
        {
            _position++;
            return new WireDictionary(entries);
        }

        while (true)
        {
            var key = Value();
            SkipSpace();
            Expect(':');
            var value = Value();
            entries.Add(new(key, value));
            SkipSpace();
            var c = Peek(0);
            _position++;
            if (c == '}')
            {
                return new WireDictionary(entries);
            }

            if (c != ',')
            {
                throw new FormatException("',' or '}' was expected in the dictionary.");
            }

            SkipSpace();
            if (Peek(0) == '}')
            {
                _position++;
                return new WireDictionary(entries);
            }
        }
    }

    private string String()
    {
        Expect('"');
        var builder = new StringBuilder();
        while (_position < _text.Length)
        {
            var c = _text[_position++];
            if (c == '"')
            {
                return builder.ToString();
            }

            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }

            if (_position >= _text.Length)
            {
                break;
            }

            var escape = _text[_position++];
            switch (escape)
            {
                case 'n':
                    builder.Append('\n');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'u' when _position + 4 <= _text.Length && int.TryParse(_text.Slice(_position, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code):
                    builder.Append((char)code);
                    _position += 4;
                    break;
                case 'U' when _position + 6 <= _text.Length && int.TryParse(_text.Slice(_position, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var wide):
                    builder.Append(char.ConvertFromUtf32(wide));
                    _position += 6;
                    break;
                default:
                    builder.Append(escape); // \" \\ \' and the rest as themselves
                    break;
            }
        }

        throw new FormatException("The string has no closing quote.");
    }

    private object Number()
    {
        var start = _position;
        if (Peek(0) is '-' or '+')
        {
            _position++;
        }

        if (Peek(0) == 'i' && _text[_position..].StartsWith("inf"))
        {
            _position += 3;
            return _text[start] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
        }

        if (Peek(0) == '0' && Peek(1) is 'x' or 'X')
        {
            _position += 2;
            var hexStart = _position;
            while (_position < _text.Length && char.IsAsciiHexDigit(_text[_position]))
            {
                _position++;
            }

            var hex = long.Parse(_text[hexStart.._position], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return _text[start] == '-' ? -hex : hex;
        }

        var real = false;
        while (_position < _text.Length)
        {
            var c = _text[_position];
            if (char.IsAsciiDigit(c) || c == '_')
            {
                _position++;
            }
            else if (c is '.' or 'e' or 'E')
            {
                real = true;
                _position++;
                if (c is 'e' or 'E' && Peek(0) is '-' or '+')
                {
                    _position++;
                }
            }
            else
            {
                break;
            }
        }

        var text = _text[start.._position].ToString().Replace("_", string.Empty, StringComparison.Ordinal);
        if (!real && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
        {
            return integer;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new FormatException($"'{text}' isn't a number.");
    }

    private string Identifier()
    {
        var start = _position;
        while (_position < _text.Length && (char.IsAsciiLetterOrDigit(_text[_position]) || _text[_position] == '_'))
        {
            _position++;
        }

        return _text[start.._position].ToString();
    }

    private static bool IsIdentifierStart(char c) => char.IsAsciiLetter(c) || c == '_';

    private void SkipBalanced(char open, char close)
    {
        var depth = 0;
        do
        {
            var c = Peek(0);
            if (c == '\0')
            {
                throw new FormatException($"'{close}' was expected.");
            }

            depth += c == open ? 1 : c == close ? -1 : 0;
            _position++;
        }
        while (depth > 0);
        SkipSpace();
    }

    private void Expect(char c)
    {
        SkipSpace();
        if (Peek(0) != c)
        {
            throw new FormatException($"'{c}' was expected.");
        }

        _position++;
    }

    private readonly char Peek(int offset) => _position + offset < _text.Length ? _text[_position + offset] : '\0';

    public void SkipSpace()
    {
        while (_position < _text.Length)
        {
            var c = _text[_position];
            if (c == ';')
            {
                // A comment, to the line's end.
                while (_position < _text.Length && _text[_position] != '\n')
                {
                    _position++;
                }
            }
            else if (char.IsWhiteSpace(c))
            {
                _position++;
            }
            else
            {
                return;
            }
        }
    }
}
