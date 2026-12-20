using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Codalus.GDScript.Host.Debugging;

/// <summary>Godot 4's <c>Variant::Type</c>, the first byte of an encoded Variant's header (<c>core/variant/variant.h</c>).</summary>
internal enum GodotType
{
    Nil,
    Bool,
    Int,
    Float,
    String,
    Vector2,
    Vector2i,
    Rect2,
    Rect2i,
    Vector3,
    Vector3i,
    Transform2D,
    Vector4,
    Vector4i,
    Plane,
    Quaternion,
    Aabb,
    Basis,
    Transform3D,
    Projection,
    Color,
    StringName,
    NodePath,
    Rid,
    Object,
    Callable,
    Signal,
    Dictionary,
    Array,
    PackedByteArray,
    PackedInt32Array,
    PackedInt64Array,
    PackedFloat32Array,
    PackedFloat64Array,
    PackedStringArray,
    PackedVector2Array,
    PackedVector3Array,
    PackedColorArray,
    PackedVector4Array,
}

/// <summary>A <c>StringName</c> (it reads as a string, and shows as <c>&amp;"name"</c>).</summary>
internal sealed record GodotStringName(string Value);

/// <summary>A <c>NodePath</c>: its names, its subnames (properties), and whether it starts at the root.</summary>
internal sealed record GodotNodePath(IReadOnlyList<string> Names, IReadOnlyList<string> SubNames, bool Absolute)
{
    public static GodotNodePath Parse(string text)
    {
        var absolute = text.StartsWith('/');
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        var path = colon < 0 ? text : text[..colon];
        var subs = colon < 0 ? [] : text[(colon + 1)..].Split(':', StringSplitOptions.RemoveEmptyEntries);
        return new GodotNodePath(path.Split('/', StringSplitOptions.RemoveEmptyEntries), subs, absolute);
    }

    public override string ToString() =>
        (Absolute ? "/" : string.Empty) + string.Join('/', Names) + (SubNames.Count > 0 ? ":" + string.Join(':', SubNames) : string.Empty);
}

/// <summary>An object, as the debugger sends one: by its instance id (<c>EncodedObjectAsID</c>); 0 is a null object.</summary>
internal sealed record GodotObjectId(ulong Id);

/// <summary>An object sent whole (its class and properties), which the debugger doesn't send but the format has.</summary>
internal sealed record WireObject(string ClassName, IReadOnlyList<(string Name, object? Value)> Properties);

internal sealed record GodotRid(ulong Id);

internal sealed record GodotCallable;

internal sealed record GodotSignal(string Name, ulong ObjectId);

/// <summary>An <c>Array</c>.</summary>
internal sealed record WireArray(IReadOnlyList<object?> Items);

/// <summary>A <c>Dictionary</c>, its entries in order.</summary>
internal sealed record WireDictionary(IReadOnlyList<KeyValuePair<object?, object?>> Entries);

/// <summary>A math value (<c>Vector2</c> … <c>Projection</c>, <c>Color</c>): its components in Godot's order.</summary>
internal sealed record GodotMath(GodotType Type, double[] Values);

/// <summary>A packed array: bytes and numbers as <see cref="long"/> or <see cref="double"/>, strings, vectors and colors as <see cref="GodotMath"/>.</summary>
internal sealed record GodotPacked(GodotType Type, IReadOnlyList<object?> Items);

/// <summary>
/// Godot 4's binary Variant format (<c>core/io/marshalls.cpp</c>, MIT), which its remote debugger speaks: a 32-bit
/// little-endian header (the type in its low byte, flags above), then the value, each part padded to 4 bytes. Decodes
/// to <see cref="bool"/>, <see cref="long"/>, <see cref="double"/>, <see cref="string"/> and the records above;
/// encodes the same back (math types as doubles, objects by id).
/// </summary>
internal static class GodotVariant
{
    private const uint Flag64 = 1 << 16;
    private const uint ObjectAsId = 1 << 16;
    private const int MaxDepth = 512;

    public static object? Decode(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        return reader.Read(0);
    }

    public static byte[] Encode(object? value)
    {
        var buffer = new MemoryStream();
        Write(buffer, value, 0);
        return buffer.ToArray();
    }

    /// <summary>How many components each math type has, and whether they are integers.</summary>
    public static (int Count, bool Integer) MathShape(GodotType type) => type switch
    {
        GodotType.Vector2 => (2, false),
        GodotType.Vector2i => (2, true),
        GodotType.Rect2 => (4, false),
        GodotType.Rect2i => (4, true),
        GodotType.Vector3 => (3, false),
        GodotType.Vector3i => (3, true),
        GodotType.Transform2D => (6, false),
        GodotType.Vector4 => (4, false),
        GodotType.Vector4i => (4, true),
        GodotType.Plane => (4, false),
        GodotType.Quaternion => (4, false),
        GodotType.Aabb => (6, false),
        GodotType.Basis => (9, false),
        GodotType.Transform3D => (12, false),
        GodotType.Projection => (16, false),
        GodotType.Color => (4, false),
        _ => (0, false),
    };

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public object? Read(int depth)
        {
            if (depth > MaxDepth)
            {
                throw new InvalidDataException("The value is nested too deep.");
            }

            var header = UInt32();
            var type = (GodotType)(header & 0xFF);
            switch (type)
            {
                case GodotType.Nil:
                    return null;
                case GodotType.Bool:
                    return UInt32() != 0;
                case GodotType.Int:
                    return (header & Flag64) != 0 ? Int64() : Int32();
                case GodotType.Float:
                    return (header & Flag64) != 0 ? Double() : Single();
                case GodotType.String:
                    return String();
                case GodotType.StringName:
                    return new GodotStringName(String());
                case GodotType.Color:
                    return new GodotMath(type, [Single(), Single(), Single(), Single()]); // always single precision
                case >= GodotType.Vector2 and <= GodotType.Projection:
                    return Math(type, (header & Flag64) != 0);
                case GodotType.NodePath:
                    return NodePath();
                case GodotType.Rid:
                    return new GodotRid(UInt64());
                case GodotType.Object:
                    return Object(header, depth);
                case GodotType.Callable:
                    return new GodotCallable();
                case GodotType.Signal:
                    var name = String();
                    return new GodotSignal(name, UInt64());
                case GodotType.Dictionary:
                    ContainerType((header >> 16) & 3);
                    ContainerType((header >> 18) & 3);
                    var entries = new List<KeyValuePair<object?, object?>>();
                    var pairs = Count();
                    for (var i = 0; i < pairs; i++)
                    {
                        var key = Read(depth + 1);
                        entries.Add(new(key, Read(depth + 1)));
                    }

                    return new WireDictionary(entries);
                case GodotType.Array:
                    ContainerType((header >> 16) & 3);
                    var items = new List<object?>();
                    var count = Count();
                    for (var i = 0; i < count; i++)
                    {
                        items.Add(Read(depth + 1));
                    }

                    return new WireArray(items);
                case GodotType.PackedByteArray:
                    var bytes = Length(1);
                    var list = new List<object?>(bytes);
                    foreach (var b in Take(bytes))
                    {
                        list.Add((long)b);
                    }

                    Pad(bytes);
                    return new GodotPacked(type, list);
                case GodotType.PackedInt32Array:
                    return Packed(type, 4, (ref Reader r) => (long)r.Int32());
                case GodotType.PackedInt64Array:
                    return Packed(type, 8, (ref Reader r) => r.Int64());
                case GodotType.PackedFloat32Array:
                    return Packed(type, 4, (ref Reader r) => r.Single());
                case GodotType.PackedFloat64Array:
                    return Packed(type, 8, (ref Reader r) => r.Double());
                case GodotType.PackedStringArray:
                    var strings = new List<object?>();
                    var stringCount = Count();
                    for (var i = 0; i < stringCount; i++)
                    {
                        strings.Add(String());
                    }

                    return new GodotPacked(type, strings);
                case GodotType.PackedVector2Array:
                    return PackedMath(type, GodotType.Vector2, (header & Flag64) != 0);
                case GodotType.PackedVector3Array:
                    return PackedMath(type, GodotType.Vector3, (header & Flag64) != 0);
                case GodotType.PackedVector4Array:
                    return PackedMath(type, GodotType.Vector4, (header & Flag64) != 0);
                case GodotType.PackedColorArray:
                    var colors = new List<object?>();
                    var colorCount = Length(16);
                    for (var i = 0; i < colorCount; i++)
                    {
                        colors.Add(new GodotMath(GodotType.Color, [Single(), Single(), Single(), Single()]));
                    }

                    return new GodotPacked(type, colors);
                default:
                    throw new InvalidDataException($"Unknown Variant type {(int)type}.");
            }
        }

        private delegate object? ItemReader(ref Reader reader);

        private GodotPacked Packed(GodotType type, int size, ItemReader read)
        {
            var count = Length(size);
            var items = new List<object?>(count);
            for (var i = 0; i < count; i++)
            {
                items.Add(read(ref this));
            }

            return new GodotPacked(type, items);
        }

        private GodotPacked PackedMath(GodotType type, GodotType item, bool doubles)
        {
            var (components, _) = MathShape(item);
            var count = Length(components * (doubles ? 8 : 4));
            var items = new List<object?>(count);
            for (var i = 0; i < count; i++)
            {
                var values = new double[components];
                for (var c = 0; c < components; c++)
                {
                    values[c] = doubles ? Double() : Single();
                }

                items.Add(new GodotMath(item, values));
            }

            return new GodotPacked(type, items);
        }

        private GodotMath Math(GodotType type, bool doubles)
        {
            var (count, integer) = MathShape(type);
            var values = new double[count];
            for (var i = 0; i < count; i++)
            {
                values[i] = integer ? Int32() : doubles ? Double() : Single();
            }

            return new GodotMath(type, values);
        }

        private GodotNodePath NodePath()
        {
            var first = UInt32();
            if ((first & 0x80000000) == 0)
            {
                throw new InvalidDataException("A node path in the old format.");
            }

            var names = (int)(first & 0x7FFFFFFF);
            var subnames = (int)UInt32();
            var flags = UInt32();
            if ((flags & 2) != 0)
            {
                subnames++; // the obsolete format, with the property apart from the subpath
            }

            var all = new List<string>();
            for (var i = 0; i < names + subnames; i++)
            {
                all.Add(String());
            }

            return new GodotNodePath(all.GetRange(0, names), all.GetRange(names, all.Count - names), (flags & 1) != 0);
        }

        private object? Object(uint header, int depth)
        {
            if ((header & ObjectAsId) != 0)
            {
                return new GodotObjectId(UInt64());
            }

            var className = String();
            if (className.Length == 0)
            {
                return null;
            }

            var properties = new List<(string, object?)>();
            var count = Count();
            for (var i = 0; i < count; i++)
            {
                var name = String();
                properties.Add((name, Read(depth + 1)));
            }

            return new WireObject(className, properties);
        }

        /// <summary>A typed container's element type: a built-in type's id, or a class name or a script's path, skipped.</summary>
        private void ContainerType(uint kind)
        {
            switch (kind)
            {
                case 1:
                    _ = UInt32();
                    break;
                case 2 or 3:
                    _ = String();
                    break;
            }
        }

        /// <summary>A container's count, without its "shared" bit.</summary>
        private int Count() => (int)(UInt32() & 0x7FFFFFFF);

        /// <summary>A packed array's count, checked against what is left.</summary>
        private int Length(int itemSize)
        {
            var count = Int32();
            if (count < 0 || (long)count * itemSize > _data.Length - _position)
            {
                throw new InvalidDataException("A packed array longer than its message.");
            }

            return count;
        }

        private string String()
        {
            var length = Length(1);
            var text = Encoding.UTF8.GetString(Take(length));
            Pad(length);
            return text;
        }

        private void Pad(int length)
        {
            if (length % 4 != 0)
            {
                _ = Take(4 - (length % 4));
            }
        }

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || _position + count > _data.Length)
            {
                throw new InvalidDataException("The message ends inside a value.");
            }

            var span = _data.Slice(_position, count);
            _position += count;
            return span;
        }

        private uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

        private int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

        private long Int64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));

        private ulong UInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

        private double Single() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));

        private double Double() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
    }

    // ------------------------------------------------------------------ encoding

    private static void Write(MemoryStream output, object? value, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidDataException("The value is nested too deep.");
        }

        switch (value)
        {
            case null:
                UInt32(output, (uint)GodotType.Nil);
                break;
            case bool b:
                UInt32(output, (uint)GodotType.Bool);
                UInt32(output, b ? 1u : 0u);
                break;
            case int or long or short or byte or uint:
                var integer = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                if (integer is >= int.MinValue and <= int.MaxValue)
                {
                    UInt32(output, (uint)GodotType.Int);
                    Int32(output, (int)integer);
                }
                else
                {
                    UInt32(output, (uint)GodotType.Int | Flag64);
                    Int64(output, integer);
                }

                break;
            case ulong id:
                UInt32(output, (uint)GodotType.Int | Flag64);
                Int64(output, unchecked((long)id));
                break;
            case double or float:
                UInt32(output, (uint)GodotType.Float | Flag64);
                Double(output, Convert.ToDouble(value, CultureInfo.InvariantCulture));
                break;
            case string text:
                UInt32(output, (uint)GodotType.String);
                String(output, text);
                break;
            case GodotStringName name:
                UInt32(output, (uint)GodotType.StringName);
                String(output, name.Value);
                break;
            case GodotNodePath path:
                UInt32(output, (uint)GodotType.NodePath);
                UInt32(output, (uint)path.Names.Count | 0x80000000);
                UInt32(output, (uint)path.SubNames.Count);
                UInt32(output, path.Absolute ? 1u : 0u);
                foreach (var part in path.Names.Concat(path.SubNames))
                {
                    String(output, part);
                }

                break;
            case GodotMath { Type: GodotType.Color } color:
                UInt32(output, (uint)GodotType.Color);
                foreach (var component in color.Values)
                {
                    Single(output, component);
                }

                break;
            case GodotMath math:
                var (count, isInteger) = MathShape(math.Type);
                if (count == 0 || math.Values.Length != count)
                {
                    throw new InvalidDataException($"A {math.Type} has {count} components.");
                }

                UInt32(output, (uint)math.Type | (isInteger ? 0 : Flag64));
                foreach (var component in math.Values)
                {
                    if (isInteger)
                    {
                        Int32(output, (int)component);
                    }
                    else
                    {
                        Double(output, component);
                    }
                }

                break;
            case GodotRid rid:
                UInt32(output, (uint)GodotType.Rid);
                Int64(output, unchecked((long)rid.Id));
                break;
            case GodotObjectId objectId:
                UInt32(output, (uint)GodotType.Object | ObjectAsId);
                Int64(output, unchecked((long)objectId.Id));
                break;
            case GodotCallable:
                UInt32(output, (uint)GodotType.Callable);
                break;
            case GodotSignal signal:
                UInt32(output, (uint)GodotType.Signal);
                String(output, signal.Name);
                Int64(output, unchecked((long)signal.ObjectId));
                break;
            case WireDictionary dictionary:
                UInt32(output, (uint)GodotType.Dictionary);
                UInt32(output, (uint)dictionary.Entries.Count);
                foreach (var (key, item) in dictionary.Entries)
                {
                    Write(output, key, depth + 1);
                    Write(output, item, depth + 1);
                }

                break;
            case WireArray array:
                WriteArray(output, array.Items, depth);
                break;
            case IReadOnlyList<object?> items:
                WriteArray(output, items, depth);
                break;
            case GodotPacked packed:
                WritePacked(output, packed);
                break;
            default:
                throw new InvalidDataException($"{value.GetType().Name} has no Variant form.");
        }
    }

    private static void WriteArray(MemoryStream output, IReadOnlyList<object?> items, int depth)
    {
        UInt32(output, (uint)GodotType.Array);
        UInt32(output, (uint)items.Count);
        foreach (var item in items)
        {
            Write(output, item, depth + 1);
        }
    }

    private static void WritePacked(MemoryStream output, GodotPacked packed)
    {
        var doubles = packed.Type is GodotType.PackedVector2Array or GodotType.PackedVector3Array or GodotType.PackedVector4Array;
        UInt32(output, (uint)packed.Type | (doubles ? Flag64 : 0));
        Int32(output, packed.Items.Count);
        foreach (var item in packed.Items)
        {
            switch (packed.Type)
            {
                case GodotType.PackedByteArray:
                    output.WriteByte((byte)Convert.ToInt64(item, CultureInfo.InvariantCulture));
                    break;
                case GodotType.PackedInt32Array:
                    Int32(output, (int)Convert.ToInt64(item, CultureInfo.InvariantCulture));
                    break;
                case GodotType.PackedInt64Array:
                    Int64(output, Convert.ToInt64(item, CultureInfo.InvariantCulture));
                    break;
                case GodotType.PackedFloat32Array:
                    Single(output, Convert.ToDouble(item, CultureInfo.InvariantCulture));
                    break;
                case GodotType.PackedFloat64Array:
                    Double(output, Convert.ToDouble(item, CultureInfo.InvariantCulture));
                    break;
                case GodotType.PackedStringArray:
                    String(output, (string?)item ?? string.Empty);
                    break;
                case GodotType.PackedColorArray:
                    foreach (var component in ((GodotMath)item!).Values)
                    {
                        Single(output, component);
                    }

                    break;
                default:
                    foreach (var component in ((GodotMath)item!).Values)
                    {
                        Double(output, component);
                    }

                    break;
            }
        }

        if (packed.Type == GodotType.PackedByteArray && packed.Items.Count % 4 != 0)
        {
            output.Write(new byte[4 - (packed.Items.Count % 4)]);
        }
    }

    private static void String(MemoryStream output, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Int32(output, bytes.Length);
        output.Write(bytes);
        if (bytes.Length % 4 != 0)
        {
            output.Write(new byte[4 - (bytes.Length % 4)]);
        }
    }

    private static void UInt32(MemoryStream output, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        output.Write(bytes);
    }

    private static void Int32(MemoryStream output, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        output.Write(bytes);
    }

    private static void Int64(MemoryStream output, long value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        output.Write(bytes);
    }

    private static void Single(MemoryStream output, double value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, (float)value);
        output.Write(bytes);
    }

    private static void Double(MemoryStream output, double value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(bytes, value);
        output.Write(bytes);
    }
}
