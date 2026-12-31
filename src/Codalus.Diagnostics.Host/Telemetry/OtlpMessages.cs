using System.Globalization;
using Codalus.Diagnostics.Protocol;
using Codalus.Protobuf;

namespace Codalus.Diagnostics.Host.Telemetry;

/// <summary>A span as it arrived. Times are nanoseconds since 1970, as OTLP's.</summary>
internal sealed record OtlpSpan(
    string Trace,
    string Id,
    string? Parent,
    string Name,
    string Service,
    string? Source,
    string Kind,
    ulong Start,
    ulong End,
    string? Error,
    IReadOnlyList<TelemetryValue> Attributes,
    IReadOnlyList<(ulong Time, string Name, IReadOnlyList<TelemetryValue> Attributes)> Events);

/// <summary>A log record as it arrived.</summary>
internal sealed record OtlpLog(ulong Time, int Severity, string Service, string Category, string Message, string? Trace, string? Span, IReadOnlyList<TelemetryValue> Attributes);

/// <summary>One point of a metric's series: a gauge's or counter's value, or a histogram's count, sum and buckets.</summary>
internal sealed record OtlpPoint(
    string Service,
    string Meter,
    string Name,
    string? Unit,
    string? Description,
    string Kind,
    bool IsDelta,
    IReadOnlyList<TelemetryValue> Attributes,
    ulong Start,
    ulong Time,
    double Value,
    long Count,
    IReadOnlyList<ulong> Buckets,
    IReadOnlyList<double> Bounds);

/// <summary>Reads OTLP's three export requests (opentelemetry-proto 1.x: <c>trace</c>, <c>logs</c> and <c>metrics</c>).</summary>
internal static class OtlpMessages
{
    /// <summary>An attribute's value is cut to this many characters: a whole document in one would fill the memory limit.</summary>
    public const int MaxValueLength = 32 * 1024;

    private const int MaxDepth = 16;

    public static List<OtlpSpan> ReadTraces(ReadOnlySpan<byte> request)
    {
        var spans = new List<OtlpSpan>();
        var reader = new ProtobufReader(request);
        while (reader.Next())
        {
            if (reader.Field == 1)
            {
                var resourceSpans = reader.Bytes();
                var service = Service(resourceSpans);
                var scopes = new ProtobufReader(resourceSpans);
                while (scopes.Next())
                {
                    if (scopes.Field == 2)
                    {
                        var scopeSpans = scopes.Bytes();
                        var source = Scope(scopeSpans);
                        var items = new ProtobufReader(scopeSpans);
                        while (items.Next())
                        {
                            if (items.Field == 2)
                            {
                                if (Span(items.Bytes(), service, source) is { } span)
                                {
                                    spans.Add(span);
                                }
                            }
                            else
                            {
                                items.Skip();
                            }
                        }
                    }
                    else
                    {
                        scopes.Skip();
                    }
                }
            }
            else
            {
                reader.Skip();
            }
        }

        return spans;
    }

    public static List<OtlpLog> ReadLogs(ReadOnlySpan<byte> request)
    {
        var logs = new List<OtlpLog>();
        var reader = new ProtobufReader(request);
        while (reader.Next())
        {
            if (reader.Field == 1)
            {
                var resourceLogs = reader.Bytes();
                var service = Service(resourceLogs);
                var scopes = new ProtobufReader(resourceLogs);
                while (scopes.Next())
                {
                    if (scopes.Field == 2)
                    {
                        var scopeLogs = scopes.Bytes();
                        var category = Scope(scopeLogs) ?? string.Empty;
                        var items = new ProtobufReader(scopeLogs);
                        while (items.Next())
                        {
                            if (items.Field == 2)
                            {
                                logs.Add(Log(items.Bytes(), service, category));
                            }
                            else
                            {
                                items.Skip();
                            }
                        }
                    }
                    else
                    {
                        scopes.Skip();
                    }
                }
            }
            else
            {
                reader.Skip();
            }
        }

        return logs;
    }

    public static List<OtlpPoint> ReadMetrics(ReadOnlySpan<byte> request)
    {
        var points = new List<OtlpPoint>();
        var reader = new ProtobufReader(request);
        while (reader.Next())
        {
            if (reader.Field == 1)
            {
                var resourceMetrics = reader.Bytes();
                var service = Service(resourceMetrics);
                var scopes = new ProtobufReader(resourceMetrics);
                while (scopes.Next())
                {
                    if (scopes.Field == 2)
                    {
                        var scopeMetrics = scopes.Bytes();
                        var meter = Scope(scopeMetrics) ?? string.Empty;
                        var items = new ProtobufReader(scopeMetrics);
                        while (items.Next())
                        {
                            if (items.Field == 2)
                            {
                                Metric(items.Bytes(), service, meter, points);
                            }
                            else
                            {
                                items.Skip();
                            }
                        }
                    }
                    else
                    {
                        scopes.Skip();
                    }
                }
            }
            else
            {
                reader.Skip();
            }
        }

        return points;
    }

    /// <summary><c>service.name</c> of a ResourceSpans, ResourceLogs or ResourceMetrics: its resource is field 1 of each.</summary>
    private static string Service(ReadOnlySpan<byte> message)
    {
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            if (reader.Field != 1)
            {
                reader.Skip();
                continue;
            }

            var resource = new ProtobufReader(reader.Bytes());
            while (resource.Next())
            {
                if (resource.Field == 1)
                {
                    if (Attribute(resource.Bytes()) is { Name: "service.name", Value.Length: > 0 } name)
                    {
                        return name.Value;
                    }
                }
                else
                {
                    resource.Skip();
                }
            }
        }

        return "unknown_service";
    }

    /// <summary>The scope's name (the ActivitySource, the logger's category, the meter): field 1 of each Scope message.</summary>
    private static string? Scope(ReadOnlySpan<byte> message)
    {
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            if (reader.Field != 1)
            {
                reader.Skip();
                continue;
            }

            var scope = new ProtobufReader(reader.Bytes());
            while (scope.Next())
            {
                if (scope.Field == 1)
                {
                    return scope.String() is { Length: > 0 } name ? name : null;
                }

                scope.Skip();
            }
        }

        return null;
    }

    private static OtlpSpan? Span(ReadOnlySpan<byte> message, string service, string? source)
    {
        string trace = string.Empty, id = string.Empty, name = string.Empty, kind = "internal";
        string? parent = null, error = null;
        ulong start = 0, end = 0;
        var attributes = new List<TelemetryValue>();
        var events = new List<(ulong, string, IReadOnlyList<TelemetryValue>)>();
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 1:
                    trace = Convert.ToHexStringLower(reader.Bytes());
                    break;
                case 2:
                    id = Convert.ToHexStringLower(reader.Bytes());
                    break;
                case 4:
                    parent = Id(reader.Bytes());
                    break;
                case 5:
                    name = reader.String();
                    break;
                case 6:
                    kind = reader.Int64() switch { 2 => "server", 3 => "client", 4 => "producer", 5 => "consumer", _ => "internal" };
                    break;
                case 7:
                    start = reader.Fixed64();
                    break;
                case 8:
                    end = reader.Fixed64();
                    break;
                case 9:
                    attributes.Add(Attribute(reader.Bytes()));
                    break;
                case 11:
                    events.Add(Event(reader.Bytes()));
                    break;
                case 15:
                    error = Error(reader.Bytes());
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return trace.Length == 0 || id.Length == 0 ? null : new OtlpSpan(trace, id, parent, name, service, source, kind, start, Math.Max(start, end), error, attributes, events);
    }

    private static (ulong, string, IReadOnlyList<TelemetryValue>) Event(ReadOnlySpan<byte> message)
    {
        ulong time = 0;
        var name = string.Empty;
        var attributes = new List<TelemetryValue>();
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 1:
                    time = reader.Fixed64();
                    break;
                case 2:
                    name = reader.String();
                    break;
                case 3:
                    attributes.Add(Attribute(reader.Bytes()));
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return (time, name, attributes);
    }

    /// <summary>A status with the code Error: its message, or an empty text.</summary>
    private static string? Error(ReadOnlySpan<byte> message)
    {
        var text = string.Empty;
        long code = 0;
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 2:
                    text = reader.String();
                    break;
                case 3:
                    code = reader.Int64();
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return code == 2 ? text : null;
    }

    private static OtlpLog Log(ReadOnlySpan<byte> message, string service, string category)
    {
        ulong time = 0, observed = 0;
        var severity = 0;
        var body = string.Empty;
        string? trace = null, span = null;
        var attributes = new List<TelemetryValue>();
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 1:
                    time = reader.Fixed64();
                    break;
                case 2:
                    severity = (int)Math.Clamp(reader.Int64(), 0, 24);
                    break;
                case 5:
                    body = Value(reader.Bytes(), 0);
                    break;
                case 6:
                    attributes.Add(Attribute(reader.Bytes()));
                    break;
                case 9:
                    trace = Id(reader.Bytes());
                    break;
                case 10:
                    span = Id(reader.Bytes());
                    break;
                case 11:
                    observed = reader.Fixed64();
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return new OtlpLog(time == 0 ? observed : time, severity, service, category, Formatted(body, attributes), trace, span, attributes);
    }

    /// <summary>
    /// .NET's exporter sends the message's template as the body unless the app sets <c>IncludeFormattedMessage</c>:
    /// its placeholders are filled from the attributes, as the logger would.
    /// </summary>
    private static string Formatted(string body, List<TelemetryValue> attributes)
    {
        if (!body.Contains('{', StringComparison.Ordinal))
        {
            return body;
        }

        foreach (var attribute in attributes)
        {
            body = body.Replace("{" + attribute.Name + "}", attribute.Value, StringComparison.Ordinal);
        }

        return body;
    }

    private static void Metric(ReadOnlySpan<byte> message, string service, string meter, List<OtlpPoint> points)
    {
        var name = string.Empty;
        string? unit = null, description = null;
        var header = new ProtobufReader(message);
        while (header.Next())
        {
            switch (header.Field)
            {
                case 1:
                    name = header.String();
                    break;
                case 2:
                    description = header.String() is { Length: > 0 } d ? d : null;
                    break;
                case 3:
                    unit = header.String() is { Length: > 0 } u ? u : null;
                    break;
                default:
                    header.Skip();
                    break;
            }
        }

        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            // 5 gauge, 7 sum, 9 histogram, 10 exponential histogram, 11 summary.
            if (reader.Field is not (5 or 7 or 9 or 10 or 11))
            {
                reader.Skip();
                continue;
            }

            var type = reader.Field;
            var data = reader.Bytes();
            bool delta = false, monotonic = false;
            var options = new ProtobufReader(data);
            while (options.Next())
            {
                if (options.Field == 2 && type != 11)
                {
                    delta = options.Int64() == 1;
                }
                else if (options.Field == 3 && type == 7)
                {
                    monotonic = options.Int64() != 0;
                }
                else
                {
                    options.Skip();
                }
            }

            var kind = type switch { 5 => "gauge", 7 => monotonic ? "counter" : "gauge", _ => "histogram" };
            var items = new ProtobufReader(data);
            while (items.Next())
            {
                if (items.Field == 1)
                {
                    points.Add(Point(items.Bytes(), type, new OtlpPoint(service, meter, name, unit, description, kind, delta, [], 0, 0, 0, 0, [], [])));
                }
                else
                {
                    items.Skip();
                }
            }
        }
    }

    private static OtlpPoint Point(ReadOnlySpan<byte> message, int type, OtlpPoint metric)
    {
        var isNumber = type is 5 or 7;
        var attributesField = type switch { 9 => 9, 10 => 1, _ => 7 };
        ulong start = 0, time = 0;
        double value = 0;
        long count = 0;
        var attributes = new List<TelemetryValue>();
        var buckets = new List<ulong>();
        var bounds = new List<ulong>();
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            if (reader.Field == attributesField)
            {
                attributes.Add(Attribute(reader.Bytes()));
                continue;
            }

            switch (reader.Field)
            {
                case 2:
                    start = reader.Fixed64();
                    break;
                case 3:
                    time = reader.Fixed64();
                    break;
                case 4 when isNumber:
                    value = reader.Double();
                    break;
                case 6 when isNumber:
                    value = (long)reader.Fixed64();
                    break;
                case 4:
                    count = (long)reader.Fixed64();
                    break;
                case 5 when !isNumber:
                    value = reader.Double();
                    break;
                case 6 when type == 9:
                    reader.Fixed64s(buckets);
                    break;
                case 7 when type == 9:
                    reader.Fixed64s(bounds);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return metric with
        {
            Attributes = [.. attributes.OrderBy(a => a.Name, StringComparer.Ordinal)],
            Start = start,
            Time = time,
            Value = value,
            Count = count,
            Buckets = buckets,
            Bounds = [.. bounds.Select(BitConverter.UInt64BitsToDouble)],
        };
    }

    private static TelemetryValue Attribute(ReadOnlySpan<byte> message)
    {
        string name = string.Empty, value = string.Empty;
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 1:
                    name = reader.String();
                    break;
                case 2:
                    value = Value(reader.Bytes(), 0);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return new TelemetryValue(name, value.Length > MaxValueLength ? value[..MaxValueLength] + "…" : value);
    }

    /// <summary>An AnyValue as text: arrays in brackets, lists of keys and values in braces, bytes as base 64.</summary>
    private static string Value(ReadOnlySpan<byte> message, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new FormatException("The message's values are nested too deeply.");
        }

        var reader = new ProtobufReader(message);
        var text = string.Empty;
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case 1:
                    text = reader.String();
                    break;
                case 2:
                    text = reader.Int64() != 0 ? "true" : "false";
                    break;
                case 3:
                    text = reader.Int64().ToString(CultureInfo.InvariantCulture);
                    break;
                case 4:
                    text = reader.Double().ToString(CultureInfo.InvariantCulture);
                    break;
                case 5:
                    text = "[" + string.Join(", ", Items(reader.Bytes(), depth, pairs: false)) + "]";
                    break;
                case 6:
                    text = "{" + string.Join(", ", Items(reader.Bytes(), depth, pairs: true)) + "}";
                    break;
                case 7:
                    text = Convert.ToBase64String(reader.Bytes());
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return text;
    }

    private static List<string> Items(ReadOnlySpan<byte> message, int depth, bool pairs)
    {
        var items = new List<string>();
        var reader = new ProtobufReader(message);
        while (reader.Next())
        {
            if (reader.Field != 1)
            {
                reader.Skip();
            }
            else if (!pairs)
            {
                items.Add(Value(reader.Bytes(), depth + 1));
            }
            else
            {
                string key = string.Empty, value = string.Empty;
                var pair = new ProtobufReader(reader.Bytes());
                while (pair.Next())
                {
                    switch (pair.Field)
                    {
                        case 1:
                            key = pair.String();
                            break;
                        case 2:
                            value = Value(pair.Bytes(), depth + 1);
                            break;
                        default:
                            pair.Skip();
                            break;
                    }
                }

                items.Add(key + ": " + value);
            }
        }

        return items;
    }

    /// <summary>A trace's or span's id, or null when it's empty or all zeros (none).</summary>
    private static string? Id(ReadOnlySpan<byte> bytes) => bytes.IndexOfAnyExcept((byte)0) < 0 ? null : Convert.ToHexStringLower(bytes);
}
