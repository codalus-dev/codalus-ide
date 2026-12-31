using System.Text;
using Codalus.Workbench.Http;

namespace Codalus.Workbench.Grpc;

public enum GrpcSuggestionKind
{
    Service,
    Method,
    Field,
    Value,
}

/// <summary>One completion: what it's called, the snippet it inserts, and a word about it.</summary>
public sealed record GrpcSuggestion(GrpcSuggestionKind Kind, string Label, string Snippet, string Detail);

/// <summary>What can be written at a place: from <see cref="Start"/>, and over <see cref="Tail"/> characters after the caret (a closing quote).</summary>
public sealed record GrpcSuggestions(int Start, int Tail, IReadOnlyList<GrpcSuggestion> Items);

/// <summary>
/// Completion in a gRPC request of a <c>.http</c> file (M83, ADR 0167): services and methods in the request line, the
/// message's fields and their values in its JSON, all from the service's description.
/// </summary>
public static class GrpcCompletion
{
    /// <summary>The service whose description a place needs: the request line's, or null outside a gRPC request.</summary>
    public static HttpRequestBlock? RequestAt(string text, int offset)
    {
        var line = 1 + text.AsSpan(0, offset).Count('\n');
        return HttpFileParser.Parse(text).At(line) is { Method: HttpFileParser.Grpc } request && line >= request.RequestLine ? request : null;
    }

    public static GrpcSuggestions? At(string text, int offset, IReadOnlyList<ProtoSchema> schemas)
    {
        if (RequestAt(text, offset) is not { } request)
        {
            return null;
        }

        var lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        if (1 + text.AsSpan(0, offset).Count('\n') == request.RequestLine)
        {
            return RequestLine(text, lineStart, offset, schemas);
        }

        // The body starts after the first empty line.
        var parts = request.Url.TrimEnd('/').Split('/');
        if (parts.Length < 2 || schemas.FirstOrDefault(s => s.Services.ContainsKey(parts[^2])) is not { } schema
            || schema.Services[parts[^2]].Methods.FirstOrDefault(m => m.Name == parts[^1]) is not { } method || Body(text, request.RequestLine) is not { } body || body > offset)
        {
            return null;
        }

        return Json(text, body, offset, schema, method.Input);
    }

    private static int? Body(string text, int requestLine)
    {
        var at = 0;
        for (var line = 1; at < text.Length; line++)
        {
            var end = text.IndexOf('\n', at);
            if (line > requestLine && (end < 0 ? text[at..] : text[at..end]).Trim().Length == 0)
            {
                return end < 0 ? text.Length : end + 1;
            }

            if (end < 0)
            {
                break;
            }

            at = end + 1;
        }

        return null;
    }

    /// <summary><c>GRPC https://host/</c> and then a service, <c>/</c> and a method. The host may be a variable.</summary>
    private static GrpcSuggestions? RequestLine(string text, int lineStart, int offset, IReadOnlyList<ProtoSchema> schemas)
    {
        var typed = text[lineStart..offset];
        var url = typed.LastIndexOf(' ') + 1;
        var scheme = typed.IndexOf("://", url, StringComparison.Ordinal);
        var path = typed.IndexOf('/', scheme < 0 ? url : scheme + 3);
        if (path < 0)
        {
            return null;
        }

        var rest = typed[(path + 1)..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0)
        {
            return new GrpcSuggestions(offset - rest.Length, 0, [.. schemas.SelectMany(s => s.Services.Values).DistinctBy(s => s.FullName).OrderBy(s => s.FullName, StringComparer.Ordinal)
                .Select(s => new GrpcSuggestion(GrpcSuggestionKind.Service, s.FullName, Escaped(s.FullName), string.Join(", ", s.Methods.Select(m => m.Name))))]);
        }

        var service = schemas.Select(s => s.Services.GetValueOrDefault(rest[..slash])).FirstOrDefault(s => s is not null);
        return service is null || rest.IndexOf('/', slash + 1) >= 0 ? null
            : new GrpcSuggestions(offset - (rest.Length - slash - 1), 0, [.. service.Methods.Select(m => new GrpcSuggestion(GrpcSuggestionKind.Method, m.Name, Escaped(m.Name), Signature(m)))]);
    }

    /// <summary>A method as its <c>.proto</c> file writes it, without the packages.</summary>
    public static string Signature(ProtoMethod method) =>
        $"rpc {method.Name} ({(method.ClientStreaming ? "stream " : string.Empty)}{Short(method.Input)}) returns ({(method.ServerStreaming ? "stream " : string.Empty)}{Short(method.Output)})";

    private static string Short(string name) => name[(name.LastIndexOf('.') + 1)..];

    private static string Escaped(string text) => text.Replace("\\", @"\\", StringComparison.Ordinal).Replace("$", @"\$", StringComparison.Ordinal).Replace("}", @"\}", StringComparison.Ordinal);

    /// <summary>An open object or array: the message of an object, the field whose elements or values it holds, and the names written so far.</summary>
    private sealed record Open(bool IsArray, ProtoMessage? Message, ProtoField? Element)
    {
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        public string? Key { get; set; }

        /// <summary>What comes next is a value, not a name.</summary>
        public bool AfterColon { get; set; }

        /// <summary>A value is complete: a comma or the end comes next.</summary>
        public bool Done { get; set; }
    }

    private static GrpcSuggestions? Json(string text, int start, int offset, ProtoSchema schema, string input)
    {
        var open = new Stack<Open>();
        var quote = -1;
        var word = -1;
        for (var i = start; i < offset; i++)
        {
            var c = text[i];
            if (quote >= 0)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    if (open.TryPeek(out var top))
                    {
                        if (!top.IsArray && !top.AfterColon)
                        {
                            top.Key = text[(quote + 1)..i];
                            top.Names.Add(top.Key);
                        }
                        else
                        {
                            top.Done = true;
                        }
                    }

                    quote = -1;
                }

                continue;
            }

            if (char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or '+')
            {
                word = word < 0 ? i : word;
                continue;
            }

            if (word >= 0 && open.TryPeek(out var written) && (written.IsArray || written.AfterColon))
            {
                written.Done = true;
            }

            word = -1;
            switch (c)
            {
                case '"':
                    quote = i;
                    break;
                case '{' or '[':
                    open.Push(Next(schema, open.TryPeek(out var parent) ? parent : null, c == '[', input));
                    break;
                case '}' or ']':
                    open.TryPop(out _);
                    if (open.TryPeek(out var around))
                    {
                        around.Done = true;
                    }

                    break;
                case ':' when open.TryPeek(out var named):
                    named.AfterColon = true;
                    break;
                case ',' when open.TryPeek(out var ended):
                    (ended.AfterColon, ended.Done, ended.Key) = (false, false, null);
                    break;
                case '/' when i + 1 < offset && text[i + 1] == '/':
                    i = text.IndexOf('\n', i) is >= 0 and var end && end < offset ? end : offset;
                    if (i == offset)
                    {
                        return null; // in a comment
                    }

                    break;
                default:
                    break;
            }
        }

        var from = quote >= 0 ? quote + 1 : word >= 0 ? word : offset;
        var tail = quote >= 0 && offset < text.Length && text[offset] == '"' ? 1 : 0;
        if (!open.TryPeek(out var current) || current.Done)
        {
            return null;
        }

        if (current.IsArray || current.AfterColon)
        {
            var field = current.IsArray ? current.Element : current.Message is { } m ? m.Find(current.Key ?? string.Empty) : current.Element;
            return field is null || (!current.IsArray && field.IsRepeated && current.Message is not null) ? null : new GrpcSuggestions(from, tail, Values(schema, field, quote >= 0));
        }

        if (current.Message is not { } message || message.FullName.StartsWith("google.protobuf.", StringComparison.Ordinal))
        {
            return null;
        }

        // A name that has its colon already is only renamed.
        var after = offset + tail;
        while (after < text.Length && text[after] is ' ' or '\t')
        {
            after++;
        }

        var hasValue = after < text.Length && text[after] == ':';
        return new GrpcSuggestions(from, tail, [.. message.Fields.Where(f => !current.Names.Contains(f.JsonName) && !current.Names.Contains(f.Name)).Select(f =>
            new GrpcSuggestion(GrpcSuggestionKind.Field, f.JsonName, (quote >= 0 ? string.Empty : "\"") + Escaped(f.JsonName) + "\"" + (hasValue ? string.Empty : ": " + Placeholder(schema, f)), Type(schema, f)))]);
    }

    private static Open Next(ProtoSchema schema, Open? parent, bool isArray, string input)
    {
        if (parent is null)
        {
            return new Open(isArray, isArray ? null : schema.Messages.GetValueOrDefault(input), null);
        }

        var field = parent.IsArray || parent.Message is null ? parent.Element : parent.Message.Find(parent.Key ?? string.Empty);
        if (field is null)
        {
            return new Open(isArray, null, null);
        }

        if (isArray)
        {
            return new Open(true, null, field.IsRepeated && !parent.IsArray ? field : null);
        }

        var message = field.TypeName is { } type ? schema.Messages.GetValueOrDefault(type) : null;
        return message is { IsMapEntry: true } && !(parent.Message is null && !parent.IsArray)
            ? new Open(false, null, message.Fields.First(f => f.Number == 2)) // a map's object: any name, each with this value
            : new Open(false, message, null);
    }

    /// <summary>An enum's names, true and false, or a new message.</summary>
    private static IReadOnlyList<GrpcSuggestion> Values(ProtoSchema schema, ProtoField field, bool quoted) => field.Type switch
    {
        ProtoType.Enum when schema.Enums.TryGetValue(field.TypeName!, out var named) =>
            [.. named.Values.Select(v => new GrpcSuggestion(GrpcSuggestionKind.Value, v.Key, quoted ? Escaped(v.Key) + "\"" : "\"" + Escaped(v.Key) + "\"", $"{Short(named.FullName)} = {v.Value}"))],
        ProtoType.Bool when !quoted => [new(GrpcSuggestionKind.Value, "true", "true", "bool"), new(GrpcSuggestionKind.Value, "false", "false", "bool")],
        _ => [],
    };

    /// <summary>A field's type, as its <c>.proto</c> file writes it.</summary>
    private static string Type(ProtoSchema schema, ProtoField field)
    {
        if (field.TypeName is { } name && schema.Messages.GetValueOrDefault(name) is { IsMapEntry: true } entry)
        {
            return $"map<{Type(schema, entry.Fields.First(f => f.Number == 1))}, {Type(schema, entry.Fields.First(f => f.Number == 2))}>";
        }

        return (field.IsRepeated ? "repeated " : string.Empty) + (field.TypeName is { } type ? Short(type) : field.Type.ToString().ToLowerInvariant()) + (field.Oneof is { } choice ? $" (oneof {choice})" : string.Empty);
    }

    private static string Placeholder(ProtoSchema schema, ProtoField field)
    {
        if (field.TypeName is { } name && schema.Messages.GetValueOrDefault(name) is { IsMapEntry: true })
        {
            return "{ $0 }";
        }

        if (field.IsRepeated)
        {
            return "[$0]";
        }

        return field.Type switch
        {
            ProtoType.Message when field.TypeName == "google.protobuf.Any" => "{ \"@type\": \"type.googleapis.com/$0\" }",
            ProtoType.Message => WellKnown(field.TypeName!) is { } example ? "${1:" + Escaped(example) + "}" : "{ $0 }",
            ProtoType.String or ProtoType.Bytes or ProtoType.Enum => "\"$0\"",
            _ => "$0",
        };
    }

    /// <summary>How protobuf's own types are written in JSON, when that isn't an object.</summary>
    private static string? WellKnown(string type) => type switch
    {
        "google.protobuf.Timestamp" => "\"2026-01-31T12:00:00Z\"",
        "google.protobuf.Duration" => "\"1.5s\"",
        "google.protobuf.FieldMask" => "\"name,price\"",
        "google.protobuf.StringValue" or "google.protobuf.BytesValue" => "\"\"",
        "google.protobuf.BoolValue" => "false",
        "google.protobuf.DoubleValue" or "google.protobuf.FloatValue" or "google.protobuf.Int32Value" or "google.protobuf.UInt32Value" => "0",
        "google.protobuf.Int64Value" or "google.protobuf.UInt64Value" => "\"0\"",
        "google.protobuf.Value" or "google.protobuf.Any" => "null",
        "google.protobuf.ListValue" => "[]",
        _ => null,
    };

    /// <summary>A message with every field at its default, as the start of a request (Generate Request): a choice (oneof) has its first field only.</summary>
    public static string Template(ProtoSchema schema, string type)
    {
        var text = new StringBuilder();
        Write(text, schema, type, 0, []);
        return text.ToString();
    }

    private static void Write(StringBuilder text, ProtoSchema schema, string type, int depth, HashSet<string> outer)
    {
        if (schema.Messages.GetValueOrDefault(type) is not { } message || message.Fields.Count == 0 || type.StartsWith("google.protobuf.", StringComparison.Ordinal) || !outer.Add(type))
        {
            text.Append("{}");
            return;
        }

        var choices = new HashSet<string>(StringComparer.Ordinal);
        var fields = message.Fields.Where(f => f.Oneof is not { } choice || choices.Add(choice)).ToList();
        text.Append("{\n");
        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            text.Append(' ', (depth + 1) * 2).Append('"').Append(field.JsonName).Append("\": ");
            if (field.TypeName is { } name && schema.Messages.GetValueOrDefault(name) is { IsMapEntry: true })
            {
                text.Append("{}");
            }
            else if (field.IsRepeated)
            {
                text.Append("[]");
            }
            else if (field.Type == ProtoType.Message)
            {
                if (WellKnown(field.TypeName!) is { } example)
                {
                    text.Append(example);
                }
                else
                {
                    Write(text, schema, field.TypeName!, depth + 1, outer);
                }
            }
            else
            {
                text.Append(field.Type switch
                {
                    ProtoType.Enum => "\"" + (schema.Enums.GetValueOrDefault(field.TypeName!) is { Values: [var first, ..] } ? first.Key : string.Empty) + "\"",
                    ProtoType.String or ProtoType.Bytes => "\"\"",
                    ProtoType.Bool => "false",
                    _ => "0",
                });
            }

            text.Append(i < fields.Count - 1 ? ",\n" : "\n");
        }

        text.Append(' ', depth * 2).Append('}');
        outer.Remove(type);
    }
}
