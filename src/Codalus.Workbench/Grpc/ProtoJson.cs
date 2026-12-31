using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Codalus.Protobuf;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Grpc;

/// <summary>JSON that doesn't fit its message; <c>Path</c> names the property (<c>items[0].price</c>).</summary>
public sealed class ProtoJsonException(string path, string message) : FormatException(path.Length == 0 ? message : $"{path}: {message}")
{
    public string Path { get; } = path;
}

/// <summary>
/// Turns JSON into a protobuf message and back by the message's <see cref="ProtoSchema"/> (M83, ADR 0167), in protobuf's
/// own JSON mapping: 64-bit numbers as strings, enums by name, bytes as base64, and the well-known types (timestamps,
/// durations, wrappers, <c>Struct</c>, <c>Any</c>, field masks) in their short forms. A message is read with its default
/// values, so that a zero is seen; only fields that say whether they were set are left out when they weren't.
/// </summary>
public sealed partial class ProtoJson(ProtoSchema schema)
{
    // Deeper than any real message; a server's data must not overflow the stack.
    private const int MaxDepth = 100;

    private static readonly JsonWriterOptions s_indented = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly SearchValues<char> s_urlSafe = SearchValues.Create("-_");

    // ------------------------------------------------------------------ JSON to protobuf

    /// <summary>The message <paramref name="type"/> that <paramref name="json"/> describes; throws <see cref="ProtoJsonException"/>.</summary>
    public byte[] Encode(string type, JsonElement json) => Encode(type, json, string.Empty, 0);

    private byte[] Encode(string type, JsonElement json, string path, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new ProtoJsonException(path, Localizer.Get("msg.grpc.tooDeep", "The message is nested too deep."));
        }

        var writer = new ProtobufWriter();
        if (EncodeWellKnown(writer, type, json, path, depth))
        {
            return writer.ToArray();
        }

        var message = Message(type, path);
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw Expected(path, "{ }", json);
        }

        var oneofs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in json.EnumerateObject())
        {
            var at = path.Length == 0 ? property.Name : path + "." + property.Name;
            var field = message.Find(property.Name) ?? throw new ProtoJsonException(at, Localizer.Format("msg.grpc.unknownField", "{0} has no field with this name. Its fields: {1}", type, string.Join(", ", message.Fields.Select(f => f.JsonName))));
            if (property.Value.ValueKind == JsonValueKind.Null && field.TypeName != "google.protobuf.Value")
            {
                continue; // as if it weren't there
            }

            if (field.Oneof is { } oneof && !oneofs.TryAdd(oneof, property.Name))
            {
                throw new ProtoJsonException(at, Localizer.Format("msg.grpc.oneof", "Only one of a oneof's fields can be set, and {0} is set already.", oneofs[oneof]));
            }

            EncodeField(writer, field, property.Value, at, depth);
        }

        return writer.ToArray();
    }

    private void EncodeField(ProtobufWriter writer, ProtoField field, JsonElement json, string path, int depth)
    {
        if (!field.IsRepeated)
        {
            EncodeValue(writer, field, json, path, depth, tagged: true);
            return;
        }

        if (field.Type == ProtoType.Message && schema.Messages.TryGetValue(field.TypeName!, out var entry) && entry.IsMapEntry)
        {
            if (json.ValueKind != JsonValueKind.Object)
            {
                throw Expected(path, "{ }", json);
            }

            var (key, value) = (entry.Fields.First(f => f.Number == 1), entry.Fields.First(f => f.Number == 2));
            foreach (var property in json.EnumerateObject())
            {
                var at = $"{path}[\"{property.Name}\"]";
                var pair = new ProtobufWriter();
                using var name = JsonDocument.Parse(key.Type == ProtoType.Bool ? property.Name is "true" or "false" ? property.Name : throw new ProtoJsonException(at, "true, false") : Quoted(property.Name));
                EncodeValue(pair, key, name.RootElement, at, depth, tagged: true);
                EncodeValue(pair, value, property.Value, at, depth, tagged: true);
                writer.Bytes(field.Number, pair.ToArray());
            }

            return;
        }

        if (json.ValueKind != JsonValueKind.Array)
        {
            throw Expected(path, "[ ]", json);
        }

        var index = 0;
        if (field.Type is ProtoType.String or ProtoType.Bytes or ProtoType.Message or ProtoType.Group)
        {
            foreach (var item in json.EnumerateArray())
            {
                EncodeValue(writer, field, item, $"{path}[{index++}]", depth, tagged: true);
            }

            return;
        }

        // Numbers, booleans and enums packed: every reader takes both forms.
        var packed = new ProtobufWriter();
        foreach (var item in json.EnumerateArray())
        {
            EncodeValue(packed, field, item, $"{path}[{index++}]", depth, tagged: false);
        }

        if (index > 0)
        {
            writer.Bytes(field.Number, packed.ToArray());
        }
    }

    private void EncodeValue(ProtobufWriter writer, ProtoField field, JsonElement json, string path, int depth, bool tagged)
    {
        void Tag(int wire)
        {
            if (tagged)
            {
                writer.Tag(field.Number, wire);
            }
        }

        switch (field.Type)
        {
            case ProtoType.String:
                writer.String(field.Number, json.ValueKind == JsonValueKind.String ? json.GetString()! : throw Expected(path, "\"…\"", json));
                break;
            case ProtoType.Bytes:
                writer.Bytes(field.Number, Base64(json, path));
                break;
            case ProtoType.Message:
                writer.Bytes(field.Number, Encode(field.TypeName!, json, path, depth + 1));
                break;
            case ProtoType.Bool:
                Tag(0);
                writer.Varint(json.ValueKind switch { JsonValueKind.True => 1UL, JsonValueKind.False => 0UL, _ => throw Expected(path, "true, false", json) });
                break;
            case ProtoType.Enum:
                Tag(0);
                writer.Varint((ulong)(long)EnumValue(field.TypeName!, json, path));
                break;
            case ProtoType.Double:
                Tag(1);
                writer.Fixed64(BitConverter.DoubleToUInt64Bits(Floating(json, path)));
                break;
            case ProtoType.Float:
                Tag(5);
                writer.Fixed32(BitConverter.SingleToUInt32Bits((float)Floating(json, path)));
                break;
            case ProtoType.Int32:
                Tag(0);
                writer.Varint((ulong)(long)Integer(json, path, int.MinValue, int.MaxValue));
                break;
            case ProtoType.Int64:
                Tag(0);
                writer.Varint((ulong)(long)Integer(json, path, long.MinValue, long.MaxValue));
                break;
            case ProtoType.UInt32:
                Tag(0);
                writer.Varint((ulong)Integer(json, path, 0, uint.MaxValue));
                break;
            case ProtoType.UInt64:
                Tag(0);
                writer.Varint((ulong)Integer(json, path, 0, ulong.MaxValue));
                break;
            case ProtoType.SInt32:
            {
                Tag(0);
                var value = (int)Integer(json, path, int.MinValue, int.MaxValue);
                writer.Varint((uint)((value << 1) ^ (value >> 31)));
                break;
            }

            case ProtoType.SInt64:
            {
                Tag(0);
                var value = (long)Integer(json, path, long.MinValue, long.MaxValue);
                writer.Varint((ulong)((value << 1) ^ (value >> 63)));
                break;
            }

            case ProtoType.Fixed32:
                Tag(5);
                writer.Fixed32((uint)Integer(json, path, 0, uint.MaxValue));
                break;
            case ProtoType.SFixed32:
                Tag(5);
                writer.Fixed32((uint)(int)Integer(json, path, int.MinValue, int.MaxValue));
                break;
            case ProtoType.Fixed64:
                Tag(1);
                writer.Fixed64((ulong)Integer(json, path, 0, ulong.MaxValue));
                break;
            case ProtoType.SFixed64:
                Tag(1);
                writer.Fixed64((ulong)(long)Integer(json, path, long.MinValue, long.MaxValue));
                break;
            default:
                throw new ProtoJsonException(path, Localizer.Get("msg.grpc.group", "Protobuf groups aren't supported."));
        }
    }

    private int EnumValue(string type, JsonElement json, string path)
    {
        if (json.ValueKind == JsonValueKind.Number)
        {
            return (int)Integer(json, path, int.MinValue, int.MaxValue);
        }

        var values = schema.Enums.TryGetValue(type, out var found) ? found.Values : throw Unknown(type, path);
        var name = json.ValueKind == JsonValueKind.String ? json.GetString() : null;
        return values.Where(v => v.Key == name).Select(v => (int?)v.Value).FirstOrDefault()
            ?? throw Expected(path, string.Join(", ", values.Select(v => $"\"{v.Key}\"")), json);
    }

    private static byte[] Base64(JsonElement json, string path)
    {
        if (json.ValueKind == JsonValueKind.String)
        {
            var text = json.GetString()!;
            if (text.AsSpan().ContainsAny(s_urlSafe))
            {
                text = text.Replace('-', '+').Replace('_', '/');
            }

            text = text.TrimEnd('=');
            text = text.PadRight((text.Length + 3) / 4 * 4, '=');
            try
            {
                return Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
            }
        }

        throw Expected(path, "base64", json);
    }

    private static double Floating(JsonElement json, string path) => json.ValueKind switch
    {
        JsonValueKind.Number => json.GetDouble(),
        JsonValueKind.String => json.GetString() switch
        {
            "NaN" => double.NaN,
            "Infinity" => double.PositiveInfinity,
            "-Infinity" => double.NegativeInfinity,
            var text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) => value,
            _ => throw Expected(path, "1.5", json),
        },
        _ => throw Expected(path, "1.5", json),
    };

    /// <summary>A whole number within a type's range, written as a number (<c>1e3</c> and <c>1.0</c> too) or a string.</summary>
    private static decimal Integer(JsonElement json, string path, decimal from, decimal to)
    {
        var text = json.ValueKind switch { JsonValueKind.Number => json.GetRawText(), JsonValueKind.String => json.GetString(), _ => null };
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || decimal.Truncate(value) != value)
        {
            throw Expected(path, "123", json);
        }

        return value >= from && value <= to ? value : throw new ProtoJsonException(path, Localizer.Format("msg.grpc.range", "{0} is out of range: {1} to {2}.", text, from, to));
    }

    // ------------------------------------------------------------------ the well-known types, from JSON

    private bool EncodeWellKnown(ProtobufWriter writer, string type, JsonElement json, string path, int depth)
    {
        switch (type)
        {
            case "google.protobuf.Timestamp":
            {
                // The fraction apart: .NET's times end at 100 nanoseconds.
                if (json.ValueKind != JsonValueKind.String || Rfc3339().Match(json.GetString()!) is not { Success: true } parts
                    || !DateTimeOffset.TryParse(parts.Groups["time"].Value + parts.Groups["zone"].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                {
                    throw Expected(path, "\"2026-12-31T10:00:00Z\"", json);
                }

                var fraction = parts.Groups["fraction"].Value.PadRight(9, '0');
                Seconds(writer, time.ToUnixTimeSeconds(), long.Parse(fraction, CultureInfo.InvariantCulture));
                return true;
            }

            case "google.protobuf.Duration":
            {
                if (json.ValueKind != JsonValueKind.String || json.GetString() is not { } text || !text.EndsWith('s') || !decimal.TryParse(text[..^1], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var length) || Math.Abs(length) > 315_576_000_000m)
                {
                    throw Expected(path, "\"1.5s\"", json);
                }

                var whole = decimal.Truncate(length);
                Seconds(writer, (long)whole, (long)((length - whole) * 1_000_000_000m));
                return true;
            }

            case "google.protobuf.FieldMask":
                if (json.ValueKind != JsonValueKind.String)
                {
                    throw Expected(path, "\"name,address.city\"", json);
                }

                foreach (var mask in json.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    writer.String(1, string.Concat(mask.Select(c => char.IsAsciiLetterUpper(c) ? "_" + char.ToLowerInvariant(c) : c.ToString())));
                }

                return true;
            case "google.protobuf.Struct":
                if (json.ValueKind != JsonValueKind.Object)
                {
                    throw Expected(path, "{ }", json);
                }

                foreach (var property in json.EnumerateObject())
                {
                    var entry = new ProtobufWriter();
                    entry.String(1, property.Name);
                    entry.Bytes(2, Encode("google.protobuf.Value", property.Value, path + "." + property.Name, depth + 1));
                    writer.Bytes(1, entry.ToArray());
                }

                return true;
            case "google.protobuf.ListValue":
                if (json.ValueKind != JsonValueKind.Array)
                {
                    throw Expected(path, "[ ]", json);
                }

                foreach (var item in json.EnumerateArray())
                {
                    writer.Bytes(1, Encode("google.protobuf.Value", item, path + "[]", depth + 1));
                }

                return true;
            case "google.protobuf.Value":
                switch (json.ValueKind)
                {
                    case JsonValueKind.Number:
                        writer.Tag(2, 1);
                        writer.Fixed64(BitConverter.DoubleToUInt64Bits(json.GetDouble()));
                        break;
                    case JsonValueKind.String:
                        writer.String(3, json.GetString()!);
                        break;
                    case JsonValueKind.True or JsonValueKind.False:
                        writer.Int64(4, json.ValueKind == JsonValueKind.True ? 1 : 0);
                        break;
                    case JsonValueKind.Object:
                        writer.Bytes(5, Encode("google.protobuf.Struct", json, path, depth + 1));
                        break;
                    case JsonValueKind.Array:
                        writer.Bytes(6, Encode("google.protobuf.ListValue", json, path, depth + 1));
                        break;
                    default:
                        writer.Int64(1, 0);
                        break;
                }

                return true;
            case "google.protobuf.Any":
            {
                if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("@type", out var url) || url.ValueKind != JsonValueKind.String)
                {
                    throw Expected(path, "{ \"@type\": \"type.googleapis.com/…\" }", json);
                }

                var inner = url.GetString()!;
                var name = inner[(inner.LastIndexOf('/') + 1)..];
                writer.String(1, inner);
                using var content = JsonDocument.Parse(IsShort(name) ? json.TryGetProperty("value", out var value) ? value.GetRawText() : "null" : Without(json, "@type"));
                writer.Bytes(2, Encode(name, content.RootElement, path, depth + 1));
                return true;
            }

            default:
                if (Wrapped(type) is { } wrapped)
                {
                    EncodeValue(writer, wrapped, json, path, depth, tagged: true);
                    return true;
                }

                return false;
        }
    }

    [GeneratedRegex(@"^(?<time>\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.(?<fraction>\d{1,9}))?(?<zone>Z|[+-]\d\d:\d\d)$", RegexOptions.CultureInvariant)]
    private static partial Regex Rfc3339();

    private static void Seconds(ProtobufWriter writer, long seconds, long nanoseconds)
    {
        if (seconds != 0)
        {
            writer.Int64(1, seconds);
        }

        if (nanoseconds != 0)
        {
            writer.Int64(2, nanoseconds);
        }
    }

    private static string Without(JsonElement json, string property)
    {
        var data = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(data))
        {
            writer.WriteStartObject();
            foreach (var other in json.EnumerateObject().Where(p => p.Name != property))
            {
                other.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(data.WrittenSpan);
    }

    private static string Quoted(string text) => "\"" + JsonEncodedText.Encode(text) + "\"";

    /// <summary>The value a wrapper type (<c>google.protobuf.Int32Value</c>) holds, or null.</summary>
    private static ProtoField? Wrapped(string type)
    {
        ProtoType? kind = type switch
        {
            "google.protobuf.DoubleValue" => ProtoType.Double,
            "google.protobuf.FloatValue" => ProtoType.Float,
            "google.protobuf.Int64Value" => ProtoType.Int64,
            "google.protobuf.UInt64Value" => ProtoType.UInt64,
            "google.protobuf.Int32Value" => ProtoType.Int32,
            "google.protobuf.UInt32Value" => ProtoType.UInt32,
            "google.protobuf.BoolValue" => ProtoType.Bool,
            "google.protobuf.StringValue" => ProtoType.String,
            "google.protobuf.BytesValue" => ProtoType.Bytes,
            _ => null,
        };
        return kind is { } known ? new ProtoField(1, "value", "value", known, false, null, false, null) : null;
    }

    /// <summary>Whether a type's JSON isn't an object of its fields, so that <c>Any</c> puts it under <c>value</c>.</summary>
    private static bool IsShort(string type) => Wrapped(type) is not null
        || type is "google.protobuf.Timestamp" or "google.protobuf.Duration" or "google.protobuf.FieldMask" or "google.protobuf.Struct" or "google.protobuf.ListValue" or "google.protobuf.Value" or "google.protobuf.Any";

    private ProtoMessage Message(string type, string path) => schema.Messages.TryGetValue(type, out var message) ? message : throw Unknown(type, path);

    private static ProtoJsonException Unknown(string type, string path) => new(path, Localizer.Format("msg.grpc.unknownType", "The type {0} isn't known: its .proto file wasn't found.", type));

    private static ProtoJsonException Expected(string path, string expected, JsonElement actual)
    {
        var text = actual.ValueKind == JsonValueKind.Undefined ? string.Empty : actual.GetRawText();
        return new(path, Localizer.Format("msg.grpc.expected", "{0} doesn't fit here. Expected: {1}", text.Length > 40 ? text[..40] + "…" : text, expected));
    }

    // ------------------------------------------------------------------ protobuf to JSON

    /// <summary>The message as indented JSON; malformed data throws <see cref="FormatException"/>.</summary>
    public string Decode(string type, ReadOnlySpan<byte> message)
    {
        var data = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(data, s_indented))
        {
            Write(writer, type, message, 0);
        }

        return Encoding.UTF8.GetString(data.WrittenSpan);
    }

    /// <summary>A value as it was written: a number's bits, or bytes.</summary>
    private readonly record struct Raw(ulong Bits, byte[]? Bytes);

    private void Write(Utf8JsonWriter json, string type, ReadOnlySpan<byte> data, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new FormatException(Localizer.Get("msg.grpc.tooDeep", "The message is nested too deep."));
        }

        if (WriteWellKnown(json, type, data, depth))
        {
            return;
        }

        json.WriteStartObject();
        WriteFields(json, type, data, depth);
        json.WriteEndObject();
    }

    private void WriteFields(Utf8JsonWriter json, string type, ReadOnlySpan<byte> data, int depth)
    {
        var message = Message(type, string.Empty);
        var values = Read(message, data);
        foreach (var field in message.Fields)
        {
            var found = values.GetValueOrDefault(field.Number);
            if (field.IsRepeated)
            {
                json.WritePropertyName(field.JsonName);
                if (field.Type == ProtoType.Message && schema.Messages.TryGetValue(field.TypeName!, out var entry) && entry.IsMapEntry)
                {
                    WriteMap(json, entry, found ?? [], depth);
                    continue;
                }

                json.WriteStartArray();
                foreach (var value in found ?? [])
                {
                    WriteValue(json, field, value, depth);
                }

                json.WriteEndArray();
            }
            else if (found is { Count: > 0 })
            {
                json.WritePropertyName(field.JsonName);

                // The last value counts; a message's parts are one message.
                WriteValue(json, field, field.Type == ProtoType.Message && found.Count > 1 ? new Raw(0, [.. found.SelectMany(f => f.Bytes!)]) : found[^1], depth);
            }
            else if (!field.HasPresence)
            {
                json.WritePropertyName(field.JsonName);
                WriteValue(json, field, new Raw(0, []), depth);
            }
        }
    }

    private void WriteMap(Utf8JsonWriter json, ProtoMessage entry, List<Raw> pairs, int depth)
    {
        var (key, value) = (entry.Fields.First(f => f.Number == 1), entry.Fields.First(f => f.Number == 2));
        var entries = new Dictionary<string, Raw>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            var values = Read(entry, pair.Bytes);
            var name = values.TryGetValue(1, out var k) ? k[^1] : new Raw(0, []);
            entries[key.Type == ProtoType.String ? Encoding.UTF8.GetString(name.Bytes ?? []) : key.Type == ProtoType.Bool ? (name.Bits != 0 ? "true" : "false") : Number(key.Type, name.Bits)] = values.TryGetValue(2, out var v) ? v[^1] : new Raw(0, []);
        }

        json.WriteStartObject();
        foreach (var (name, content) in entries)
        {
            json.WritePropertyName(name);
            WriteValue(json, value, content, depth);
        }

        json.WriteEndObject();
    }

    private static Dictionary<int, List<Raw>> Read(ProtoMessage message, ReadOnlySpan<byte> data)
    {
        var values = new Dictionary<int, List<Raw>>();
        var reader = new ProtobufReader(data);
        while (reader.Next())
        {
            var number = reader.Field;
            if (message.Fields.FirstOrDefault(f => f.Number == number) is not { } field)
            {
                reader.Skip();
                continue;
            }

            if (!values.TryGetValue(field.Number, out var list))
            {
                values[field.Number] = list = [];
            }

            var wire = WireOf(field.Type);
            if (reader.Wire == 2 && wire != 2)
            {
                var packed = new ProtobufReader(reader.Bytes());
                while (!packed.AtEnd)
                {
                    list.Add(new Raw(packed.Packed(wire), null));
                }
            }
            else
            {
                list.Add(wire switch
                {
                    0 => new Raw((ulong)reader.Int64(), null),
                    1 => new Raw(reader.Fixed64(), null),
                    5 => new Raw(reader.Fixed32(), null),
                    _ => new Raw(0, reader.Bytes().ToArray()),
                });
            }
        }

        return values;
    }

    private static int WireOf(ProtoType type) => type switch
    {
        ProtoType.Double or ProtoType.Fixed64 or ProtoType.SFixed64 => 1,
        ProtoType.Float or ProtoType.Fixed32 or ProtoType.SFixed32 => 5,
        ProtoType.String or ProtoType.Bytes or ProtoType.Message or ProtoType.Group => 2,
        _ => 0,
    };

    private void WriteValue(Utf8JsonWriter json, ProtoField field, Raw value, int depth)
    {
        switch (field.Type)
        {
            case ProtoType.String:
                json.WriteStringValue(Encoding.UTF8.GetString(value.Bytes ?? []));
                break;
            case ProtoType.Bytes:
                json.WriteBase64StringValue(value.Bytes ?? []);
                break;
            case ProtoType.Message:
                Write(json, field.TypeName!, value.Bytes, depth + 1);
                break;
            case ProtoType.Bool:
                json.WriteBooleanValue(value.Bits != 0);
                break;
            case ProtoType.Enum when field.TypeName == "google.protobuf.NullValue":
                json.WriteNullValue();
                break;
            case ProtoType.Enum:
                var number = (int)value.Bits;
                if (schema.Enums.TryGetValue(field.TypeName!, out var type) && type.Values.Where(v => v.Value == number).Select(v => v.Key).FirstOrDefault() is { } name)
                {
                    json.WriteStringValue(name);
                }
                else
                {
                    json.WriteNumberValue(number); // a newer version's
                }

                break;
            case ProtoType.Double:
                WriteFloating(json, BitConverter.UInt64BitsToDouble(value.Bits));
                break;
            case ProtoType.Float:
                var single = BitConverter.UInt32BitsToSingle((uint)value.Bits);
                if (float.IsFinite(single))
                {
                    json.WriteNumberValue(single);
                }
                else
                {
                    WriteFloating(json, single);
                }

                break;
            case ProtoType.Int64 or ProtoType.UInt64 or ProtoType.SInt64 or ProtoType.Fixed64 or ProtoType.SFixed64:
                json.WriteStringValue(Number(field.Type, value.Bits)); // JSON readers round large numbers
                break;
            default:
                json.WriteRawValue(Number(field.Type, value.Bits));
                break;
        }
    }

    private static void WriteFloating(Utf8JsonWriter json, double value)
    {
        if (double.IsFinite(value))
        {
            json.WriteNumberValue(value);
        }
        else
        {
            json.WriteStringValue(double.IsNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity");
        }
    }

    private static string Number(ProtoType type, ulong bits) => type switch
    {
        ProtoType.Int64 or ProtoType.SFixed64 => ((long)bits).ToString(CultureInfo.InvariantCulture),
        ProtoType.SInt64 => ((long)(bits >> 1) ^ -(long)(bits & 1)).ToString(CultureInfo.InvariantCulture),
        ProtoType.Int32 or ProtoType.SFixed32 => ((int)bits).ToString(CultureInfo.InvariantCulture),
        ProtoType.SInt32 => ((int)((uint)bits >> 1) ^ -(int)(bits & 1)).ToString(CultureInfo.InvariantCulture),
        ProtoType.UInt32 or ProtoType.Fixed32 => ((uint)bits).ToString(CultureInfo.InvariantCulture),
        _ => bits.ToString(CultureInfo.InvariantCulture),
    };

    // ------------------------------------------------------------------ the well-known types, to JSON

    private bool WriteWellKnown(Utf8JsonWriter json, string type, ReadOnlySpan<byte> data, int depth)
    {
        switch (type)
        {
            case "google.protobuf.Timestamp":
            {
                var (seconds, nanoseconds) = Seconds(data);
                if (seconds is < -62_135_596_800 or > 253_402_300_799)
                {
                    json.WriteStringValue(seconds.ToString(CultureInfo.InvariantCulture)); // not a date
                    return true;
                }

                json.WriteStringValue(DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + Fraction(nanoseconds) + "Z");
                return true;
            }

            case "google.protobuf.Duration":
            {
                var (seconds, nanoseconds) = Seconds(data);
                json.WriteStringValue((seconds < 0 || nanoseconds < 0 ? "-" : string.Empty) + Math.Abs((decimal)seconds).ToString(CultureInfo.InvariantCulture) + Fraction(Math.Abs(nanoseconds)) + "s");
                return true;
            }

            case "google.protobuf.FieldMask":
            {
                var paths = new List<string>();
                var reader = new ProtobufReader(data);
                while (reader.Next())
                {
                    if (reader.Field == 1)
                    {
                        var parts = reader.String().Split('_');
                        paths.Add(parts[0] + string.Concat(parts.Skip(1).Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..])));
                    }
                    else
                    {
                        reader.Skip();
                    }
                }

                json.WriteStringValue(string.Join(',', paths));
                return true;
            }

            case "google.protobuf.Struct":
            {
                json.WriteStartObject();
                var reader = new ProtobufReader(data);
                while (reader.Next())
                {
                    if (reader.Field != 1)
                    {
                        reader.Skip();
                        continue;
                    }

                    var (name, value) = (string.Empty, Array.Empty<byte>());
                    var entry = new ProtobufReader(reader.Bytes());
                    while (entry.Next())
                    {
                        switch (entry.Field)
                        {
                            case 1:
                                name = entry.String();
                                break;
                            case 2:
                                value = entry.Bytes().ToArray();
                                break;
                            default:
                                entry.Skip();
                                break;
                        }
                    }

                    json.WritePropertyName(name);
                    Write(json, "google.protobuf.Value", value, depth + 1);
                }

                json.WriteEndObject();
                return true;
            }

            case "google.protobuf.ListValue":
            {
                json.WriteStartArray();
                var reader = new ProtobufReader(data);
                while (reader.Next())
                {
                    if (reader.Field == 1)
                    {
                        Write(json, "google.protobuf.Value", reader.Bytes(), depth + 1);
                    }
                    else
                    {
                        reader.Skip();
                    }
                }

                json.WriteEndArray();
                return true;
            }

            case "google.protobuf.Value":
                WriteAnyJson(json, data, depth);
                return true;
            case "google.protobuf.Any":
            {
                var (url, value) = (string.Empty, Array.Empty<byte>());
                var reader = new ProtobufReader(data);
                while (reader.Next())
                {
                    switch (reader.Field)
                    {
                        case 1:
                            url = reader.String();
                            break;
                        case 2:
                            value = reader.Bytes().ToArray();
                            break;
                        default:
                            reader.Skip();
                            break;
                    }
                }

                var name = url[(url.LastIndexOf('/') + 1)..];
                json.WriteStartObject();
                if (url.Length > 0)
                {
                    json.WriteString("@type", url);
                }

                if (IsShort(name))
                {
                    json.WritePropertyName("value");
                    Write(json, name, value, depth + 1);
                }
                else if (schema.Messages.ContainsKey(name))
                {
                    if (depth >= MaxDepth)
                    {
                        throw new FormatException(Localizer.Get("msg.grpc.tooDeep", "The message is nested too deep."));
                    }

                    WriteFields(json, name, value, depth + 1);
                }
                else if (value.Length > 0)
                {
                    json.WriteBase64String("value", value); // a type that none of the .proto files has
                }

                json.WriteEndObject();
                return true;
            }

            default:
                if (Wrapped(type) is not { } wrapped)
                {
                    return false;
                }

                var held = Read(new ProtoMessage(type, [wrapped], false), data);
                WriteValue(json, wrapped, held.TryGetValue(1, out var found) ? found[^1] : new Raw(0, []), depth);
                return true;
        }
    }

    /// <summary>A <c>google.protobuf.Value</c>: any JSON.</summary>
    private void WriteAnyJson(Utf8JsonWriter json, ReadOnlySpan<byte> data, int depth)
    {
        var reader = new ProtobufReader(data);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 2:
                    WriteFloating(json, reader.Double());
                    return;
                case 3:
                    json.WriteStringValue(reader.String());
                    return;
                case 4:
                    json.WriteBooleanValue(reader.Int64() != 0);
                    return;
                case 5:
                    Write(json, "google.protobuf.Struct", reader.Bytes(), depth + 1);
                    return;
                case 6:
                    Write(json, "google.protobuf.ListValue", reader.Bytes(), depth + 1);
                    return;
                default:
                    reader.Skip();
                    break;
            }
        }

        json.WriteNullValue();
    }

    private static (long Seconds, long Nanoseconds) Seconds(ReadOnlySpan<byte> data)
    {
        var (seconds, nanoseconds) = (0L, 0L);
        var reader = new ProtobufReader(data);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 1:
                    seconds = reader.Int64();
                    break;
                case 2:
                    nanoseconds = reader.Int64();
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return (seconds, nanoseconds);
    }

    /// <summary>A second's fraction in 0, 3, 6 or 9 digits.</summary>
    private static string Fraction(long nanoseconds)
    {
        var digits = nanoseconds.ToString("D9", CultureInfo.InvariantCulture);
        return nanoseconds == 0 ? string.Empty : "." + (digits.EndsWith("000000", StringComparison.Ordinal) ? digits[..3] : digits.EndsWith("000", StringComparison.Ordinal) ? digits[..6] : digits);
    }
}
