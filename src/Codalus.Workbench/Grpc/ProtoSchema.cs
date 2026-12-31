using Codalus.Protobuf;

namespace Codalus.Workbench.Grpc;

/// <summary>A field's type: the numbers of <c>FieldDescriptorProto.Type</c>.</summary>
public enum ProtoType
{
    Double = 1,
    Float = 2,
    Int64 = 3,
    UInt64 = 4,
    Int32 = 5,
    Fixed64 = 6,
    Fixed32 = 7,
    Bool = 8,
    String = 9,
    Group = 10,
    Message = 11,
    Bytes = 12,
    UInt32 = 13,
    Enum = 14,
    SFixed32 = 15,
    SFixed64 = 16,
    SInt32 = 17,
    SInt64 = 18,
}

/// <summary>
/// A message's field. <c>TypeName</c> is the full name of its message or enum; <c>HasPresence</c> says whether a missing
/// value differs from the default one (a proto3 <c>optional</c>, a <c>oneof</c>'s, a message's, proto2's).
/// </summary>
public sealed record ProtoField(int Number, string Name, string JsonName, ProtoType Type, bool IsRepeated, string? TypeName, bool HasPresence, string? Oneof);

public sealed record ProtoMessage(string FullName, IReadOnlyList<ProtoField> Fields, bool IsMapEntry)
{
    /// <summary>The field a JSON property names: by its JSON name, or as the <c>.proto</c> file spells it.</summary>
    public ProtoField? Find(string property) => Fields.FirstOrDefault(f => f.JsonName == property) ?? Fields.FirstOrDefault(f => f.Name == property);
}

public sealed record ProtoEnumType(string FullName, IReadOnlyList<KeyValuePair<string, int>> Values);

public sealed record ProtoMethod(string Name, string Input, string Output, bool ClientStreaming, bool ServerStreaming);

public sealed record ProtoService(string FullName, IReadOnlyList<ProtoMethod> Methods);

/// <summary>
/// The messages, enums and services of <c>.proto</c> files, read from their compiled descriptors (<c>protoc</c>'s
/// <c>--descriptor_set_out</c>, or a server's reflection): what a gRPC request needs to turn JSON into its message and
/// back (M83, ADR 0167).
/// </summary>
public sealed class ProtoSchema
{
    private readonly HashSet<string> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dependencies = new(StringComparer.Ordinal);

    public Dictionary<string, ProtoMessage> Messages { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, ProtoEnumType> Enums { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, ProtoService> Services { get; } = new(StringComparer.Ordinal);

    /// <summary>The files described, by the names they are imported by.</summary>
    public IReadOnlyCollection<string> Files => _files;

    /// <summary>The imported files whose descriptors aren't here yet.</summary>
    public IReadOnlyList<string> MissingFiles => [.. _dependencies.Where(d => !_files.Contains(d)).Order(StringComparer.Ordinal)];

    /// <summary>Reads a <c>FileDescriptorSet</c>. Malformed data throws <see cref="FormatException"/>.</summary>
    public static ProtoSchema Read(ReadOnlySpan<byte> descriptorSet)
    {
        var schema = new ProtoSchema();
        var reader = new ProtobufReader(descriptorSet);
        while (reader.Next())
        {
            if (reader.Field == 1)
            {
                schema.AddFile(reader.Bytes());
            }
            else
            {
                reader.Skip();
            }
        }

        return schema;
    }

    /// <summary>Adds a file's <c>FileDescriptorProto</c>; one that is here already is left as it is.</summary>
    public void AddFile(ReadOnlySpan<byte> file)
    {
        var (name, package, syntax) = (string.Empty, string.Empty, string.Empty);
        var header = new ProtobufReader(file);
        while (header.Next())
        {
            switch (header.Field)
            {
                case 1:
                    name = header.String();
                    break;
                case 2:
                    package = header.String();
                    break;
                case 3:
                    _dependencies.Add(header.String());
                    break;
                case 12:
                    syntax = header.String();
                    break;
                default:
                    header.Skip();
                    break;
            }
        }

        if (!_files.Add(name))
        {
            return;
        }

        var scope = package.Length == 0 ? string.Empty : package + ".";
        var reader = new ProtobufReader(file);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 4:
                    AddMessage(reader.Bytes(), scope, syntax == "proto3");
                    break;
                case 5:
                    AddEnum(reader.Bytes(), scope);
                    break;
                case 6:
                    AddService(reader.Bytes(), scope);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
    }

    private void AddMessage(ReadOnlySpan<byte> data, string scope, bool isProto3)
    {
        // The name first: nested types are written before it is known otherwise, and a oneof is named after its fields.
        var name = string.Empty;
        var oneofs = new List<string>();
        var isMapEntry = false;
        var header = new ProtobufReader(data);
        while (header.Next())
        {
            switch (header.Field)
            {
                case 1:
                    name = scope + header.String();
                    break;
                case 7:
                    isMapEntry = Flag(header.Bytes(), 7);
                    break;
                case 8:
                    oneofs.Add(Text(header.Bytes(), 1));
                    break;
                default:
                    header.Skip();
                    break;
            }
        }

        var fields = new List<ProtoField>();
        var reader = new ProtobufReader(data);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 2:
                    fields.Add(Field(reader.Bytes(), oneofs, isProto3));
                    break;
                case 3:
                    AddMessage(reader.Bytes(), name + ".", isProto3);
                    break;
                case 4:
                    AddEnum(reader.Bytes(), name + ".");
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        Messages[name] = new ProtoMessage(name, fields, isMapEntry);
    }

    private static ProtoField Field(ReadOnlySpan<byte> data, List<string> oneofs, bool isProto3)
    {
        var (name, json, typeName) = (string.Empty, string.Empty, (string?)null);
        var (number, label, type, oneof, optional) = (0, 0L, 0L, -1, false);
        var reader = new ProtobufReader(data);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 1:
                    name = reader.String();
                    break;
                case 3:
                    number = (int)reader.Int64();
                    break;
                case 4:
                    label = reader.Int64();
                    break;
                case 5:
                    type = reader.Int64();
                    break;
                case 6:
                    typeName = reader.String().TrimStart('.');
                    break;
                case 9:
                    oneof = (int)reader.Int64();
                    break;
                case 10:
                    json = reader.String();
                    break;
                case 17:
                    optional = reader.Int64() != 0;
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        var kind = (ProtoType)type;
        // A proto3 optional is a oneof of its own in the descriptor, which isn't one the user wrote.
        return new ProtoField(number, name, json.Length > 0 ? json : name, kind, label == 3, typeName,
            !isProto3 || oneof >= 0 || kind is ProtoType.Message or ProtoType.Group, oneof >= 0 && oneof < oneofs.Count && !optional ? oneofs[oneof] : null);
    }

    private void AddEnum(ReadOnlySpan<byte> data, string scope)
    {
        var name = string.Empty;
        var values = new List<KeyValuePair<string, int>>();
        var reader = new ProtobufReader(data);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 1:
                    name = scope + reader.String();
                    break;
                case 2:
                    var (label, number) = (string.Empty, 0);
                    var value = new ProtobufReader(reader.Bytes());
                    while (value.Next())
                    {
                        switch (value.Field)
                        {
                            case 1:
                                label = value.String();
                                break;
                            case 2:
                                number = (int)value.Int64();
                                break;
                            default:
                                value.Skip();
                                break;
                        }
                    }

                    values.Add(new(label, number));
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        Enums[name] = new ProtoEnumType(name, values);
    }

    private void AddService(ReadOnlySpan<byte> data, string scope)
    {
        var name = string.Empty;
        var methods = new List<ProtoMethod>();
        var reader = new ProtobufReader(data);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 1:
                    name = scope + reader.String();
                    break;
                case 2:
                    var method = reader.Bytes();
                    methods.Add(new ProtoMethod(Text(method, 1), Text(method, 2).TrimStart('.'), Text(method, 3).TrimStart('.'), Flag(method, 5), Flag(method, 6)));
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        Services[name] = new ProtoService(name, methods);
    }

    private static string Text(ReadOnlySpan<byte> message, int field)
    {
        var text = string.Empty;
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            if (reader.Field == field)
            {
                text = reader.String();
            }
            else
            {
                reader.Skip();
            }
        }

        return text;
    }

    private static bool Flag(ReadOnlySpan<byte> message, int field)
    {
        var flag = false;
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            if (reader.Field == field)
            {
                flag = reader.Int64() != 0;
            }
            else
            {
                reader.Skip();
            }
        }

        return flag;
    }
}
