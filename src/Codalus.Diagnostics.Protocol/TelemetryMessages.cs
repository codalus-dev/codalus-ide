namespace Codalus.Diagnostics.Protocol;

/// <summary>
/// Starts receiving OpenTelemetry (M80, ADR 0166) on a local port, for the apps that get its address. The host keeps the
/// latest <c>MaxItems</c> spans, as many logs, and the metrics' latest points, within <c>MaxBytes</c> together.
/// </summary>
public sealed record TelemetryStartParams(string Session, int MaxItems = 10_000, long MaxBytes = 200L * 1024 * 1024);

/// <summary>The receiver's address (<c>http://127.0.0.1:port</c>), which takes OTLP over gRPC and over HTTP.</summary>
public sealed record TelemetryStartResult(string Endpoint);

/// <summary>
/// Notification: something arrived, a few times a second at most. The counts are of what is kept; <c>Dropped</c> says how
/// many spans and logs were left out for the limits since the start.
/// </summary>
public sealed record TelemetryChanged(string Session, long Revision, int Traces, int Spans, int Logs, int Errors, int Metrics, long Dropped, IReadOnlyList<string> Services);

/// <summary>An attribute of a span, an event, a log or a resource, its value as text.</summary>
public sealed record TelemetryValue(string Name, string Value);

/// <summary>A page of the traces, the newest first: those with a span of <c>Service</c>, with an error, or with <c>Search</c> in a span's name or attributes.</summary>
public sealed record TelemetryTracesParams(string Session, string? Service, string? Search, bool ErrorsOnly, int Offset, int Count);

/// <summary>A trace: its root span's name and service (the first span's while the root hasn't arrived), when it started, how long it took, its services, spans and errors.</summary>
public sealed record TelemetryTrace(string Id, string Name, string Service, DateTimeOffset StartedAt, double DurationMilliseconds, IReadOnlyList<string> Services, int Spans, int Errors, int Logs, bool HasRoot);

public sealed record TelemetryTracesResult(int Total, IReadOnlyList<TelemetryTrace> Traces);

public sealed record TelemetryTraceParams(string Session, string Trace);

/// <summary>
/// A span: its place in the tree (<c>Depth</c>, its parent's id), its start after the trace's, its kind (<c>server</c>,
/// <c>client</c>, <c>producer</c>, <c>consumer</c>, <c>internal</c>), its error (null: none), attributes and events.
/// </summary>
public sealed record TelemetrySpan(
    string Id,
    string? Parent,
    int Depth,
    string Name,
    string Service,
    string? Source,
    string Kind,
    double OffsetMilliseconds,
    double DurationMilliseconds,
    string? Error,
    IReadOnlyList<TelemetryValue> Attributes,
    IReadOnlyList<TelemetrySpanEvent> Events);

/// <summary>Something that happened in a span (an exception), after the trace's start.</summary>
public sealed record TelemetrySpanEvent(double OffsetMilliseconds, string Name, IReadOnlyList<TelemetryValue> Attributes);

/// <summary>A trace's spans, each after its parent, siblings by their start; <c>Trace</c> null: it's no longer kept.</summary>
public sealed record TelemetryTraceResult(TelemetryTrace? Trace, IReadOnlyList<TelemetrySpan> Spans);

/// <summary>A page of the logs, the newest first: of a service, a trace, at <c>MinimumSeverity</c> (OpenTelemetry's 1 to 24) or more, with <c>Search</c> in the message, the category or the attributes.</summary>
public sealed record TelemetryLogsParams(string Session, string? Service, string? Trace, int MinimumSeverity, string? Search, int Offset, int Count);

/// <summary>A log record: its time, severity (1 to 24), category, message, trace and span when it was written in one, and attributes.</summary>
public sealed record TelemetryLog(long Id, DateTimeOffset Time, int Severity, string Service, string Category, string Message, string? Trace, string? Span, IReadOnlyList<TelemetryValue> Attributes);

public sealed record TelemetryLogsResult(int Total, IReadOnlyList<TelemetryLog> Logs);

public sealed record TelemetryMetricsParams(string Session, string? Service, string? Search);

/// <summary>
/// A metric's series: one combination of its attributes. <c>Kind</c> is <c>gauge</c> (the value), <c>counter</c> (the
/// total, and <c>Rate</c> a second) or <c>histogram</c> (<c>Value</c> is the average of the last interval, with its
/// percentiles as far as the buckets tell, and how many were measured in all).
/// </summary>
public sealed record TelemetryMetric(
    string Id,
    string Name,
    string Meter,
    string Service,
    string? Unit,
    string? Description,
    string Kind,
    IReadOnlyList<TelemetryValue> Attributes,
    double? Value,
    double? Rate,
    double? P50,
    double? P95,
    long? Measured);

public sealed record TelemetryMetricsResult(IReadOnlyList<TelemetryMetric> Metrics);

public sealed record TelemetryMetricParams(string Session, string Metric);

/// <summary>A point of a metric's chart: the gauge's value, the counter's rate a second or the histogram's average.</summary>
public sealed record TelemetryPoint(DateTimeOffset Time, double Value);

public sealed record TelemetryMetricResult(IReadOnlyList<TelemetryPoint> Points);
