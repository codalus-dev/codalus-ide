using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Codalus.Protobuf;

/// <summary>Writes protobuf's wire format, field by field (see <see cref="ProtobufReader"/>).</summary>
internal sealed class ProtobufWriter
{
    private readonly ArrayBufferWriter<byte> _data = new();

    public byte[] ToArray() => _data.WrittenSpan.ToArray();

    public void Tag(int field, int wire) => Varint(((ulong)field << 3) | (uint)wire);

    public void Varint(ulong value)
    {
        var span = _data.GetSpan(10);
        var count = 0;
        for (; value >= 0x80; value >>= 7)
        {
            span[count++] = (byte)(value | 0x80);
        }

        span[count++] = (byte)value;
        _data.Advance(count);
    }

    public void Fixed32(uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_data.GetSpan(4), value);
        _data.Advance(4);
    }

    public void Fixed64(ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(_data.GetSpan(8), value);
        _data.Advance(8);
    }

    public void Int64(int field, long value)
    {
        Tag(field, 0);
        Varint((ulong)value);
    }

    public void Bytes(int field, ReadOnlySpan<byte> value)
    {
        Tag(field, 2);
        Varint((ulong)value.Length);
        _data.Write(value);
    }

    public void String(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));
}
