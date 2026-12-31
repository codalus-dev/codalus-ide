using System.Buffers.Binary;
using System.Text;

namespace Codalus.Protobuf;

/// <summary>
/// Reads protobuf's wire format, field by field, with no generated code: OTLP's messages in the diagnostics host (linked
/// there), and gRPC's by their descriptors. A field nobody asks for is skipped, so newer versions' fields are too.
/// Malformed input throws <see cref="FormatException"/>.
/// </summary>
internal ref struct ProtobufReader(ReadOnlySpan<byte> data)
{
    private ReadOnlySpan<byte> _rest = data;
    private int _wire;

    /// <summary>The number of the field that <see cref="Next"/> moved to.</summary>
    public int Field { get; private set; }

    /// <summary>How the field is written: 0 varint, 1 eight bytes, 2 length and bytes, 5 four bytes.</summary>
    public readonly int Wire => _wire;

    /// <summary>Whether everything was read (a packed field's values, read with <see cref="Packed"/>).</summary>
    public readonly bool AtEnd => _rest.IsEmpty;

    /// <summary>Moves to the next field; its value must be read or skipped before the next call.</summary>
    public bool Next()
    {
        if (_rest.IsEmpty)
        {
            return false;
        }

        var tag = Varint();
        Field = (int)(tag >> 3);
        _wire = (int)(tag & 7);
        return Field > 0 ? true : throw Malformed();
    }

    public void Skip()
    {
        switch (_wire)
        {
            case 0:
                Varint();
                break;
            case 1:
                Take(8);
                break;
            case 2:
                Bytes();
                break;
            case 5:
                Take(4);
                break;
            default:
                throw Malformed();
        }
    }

    /// <summary>A varint field: an int32, int64, uint32, bool or enum.</summary>
    public long Int64()
    {
        Expect(0);
        return (long)Varint();
    }

    public ulong Fixed64()
    {
        Expect(1);
        return BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
    }

    public uint Fixed32()
    {
        Expect(5);
        return BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    }

    /// <summary>One value of a packed field, written as <paramref name="wire"/>.</summary>
    public ulong Packed(int wire) => wire switch
    {
        0 => Varint(),
        1 => BinaryPrimitives.ReadUInt64LittleEndian(Take(8)),
        _ => BinaryPrimitives.ReadUInt32LittleEndian(Take(4)),
    };

    public double Double() => BitConverter.UInt64BitsToDouble(Fixed64());

    public ReadOnlySpan<byte> Bytes()
    {
        Expect(2);
        var length = Varint();
        return length <= (ulong)_rest.Length ? Take((int)length) : throw Malformed();
    }

    public string String() => Encoding.UTF8.GetString(Bytes());

    /// <summary>A repeated fixed64 or double field: packed, or one value of it.</summary>
    public void Fixed64s(List<ulong> values)
    {
        if (_wire == 1)
        {
            values.Add(Fixed64());
            return;
        }

        var packed = Bytes();
        if (packed.Length % 8 != 0)
        {
            throw Malformed();
        }

        for (; !packed.IsEmpty; packed = packed[8..])
        {
            values.Add(BinaryPrimitives.ReadUInt64LittleEndian(packed));
        }
    }

    private readonly void Expect(int wire)
    {
        if (_wire != wire)
        {
            throw Malformed();
        }
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count > _rest.Length)
        {
            throw Malformed();
        }

        var taken = _rest[..count];
        _rest = _rest[count..];
        return taken;
    }

    private ulong Varint()
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var next = Take(1)[0];
            value |= (ulong)(next & 0x7F) << shift;
            if (next < 0x80)
            {
                return value;
            }
        }

        throw Malformed();
    }

    private static FormatException Malformed() => new("The message isn't valid protobuf.");
}
