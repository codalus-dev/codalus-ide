using Codalus.Diagnostics.Protocol;

namespace Codalus.Workbench.Diagnostics;

/// <summary>
/// The IDE's OpenTelemetry receiver (M80, ADR 0166): the address the apps it runs send their traces, logs and metrics
/// to, and what arrived, which the diagnostics host keeps and answers page by page. Events arrive on any thread.
/// </summary>
public sealed class TelemetryReceiver
{
    /// <summary>The variable every OpenTelemetry SDK reads its exporter's address from.</summary>
    public const string EndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";

    /// <summary>The variable that names the app in what it sends (<c>service.name</c>), unless its code does.</summary>
    public const string ServiceNameVariable = "OTEL_SERVICE_NAME";

    private readonly DiagnosticsService _service;
    private readonly TaskCompletionSource<string?> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal TelemetryReceiver(DiagnosticsService service, string id)
    {
        _service = service;
        Id = id;
        Latest = new TelemetryChanged(id, 0, 0, 0, 0, 0, 0, 0, []);
    }

    public string Id { get; }

    /// <summary><c>http://127.0.0.1:port</c>: OTLP over gRPC and over HTTP.</summary>
    public string Endpoint { get; internal set; } = string.Empty;

    /// <summary>What is kept, as last reported.</summary>
    public TelemetryChanged Latest { get; private set; }

    public bool IsRunning => !_ended.Task.IsCompleted;

    /// <summary>Completes when the receiver ends, with an error message or null.</summary>
    public Task<string?> Ended => _ended.Task;

    /// <summary>Something arrived (on a background thread), a few times a second at most.</summary>
    public event EventHandler<TelemetryChanged>? Changed;

    /// <summary>The receiver was stopped, or the host ended (with a message): what it kept is gone.</summary>
    public event EventHandler<string?>? Stopped;

    private static DiagnosticsJsonContext Json => DiagnosticsJsonContext.Default;

    public Task StopAsync(CancellationToken cancellationToken) => _service.StopTelemetryAsync(this, cancellationToken);

    /// <summary>Forgets what was received; the apps go on sending.</summary>
    public Task ClearAsync(CancellationToken cancellationToken) =>
        _service.AskTelemetryAsync(this, DiagnosticsMethods.TelemetryClear, new SessionParams(Id), Json.SessionParams, Json.DiagnosticsEmpty, cancellationToken);

    public Task<TelemetryTracesResult> TracesAsync(string? service, string? search, bool errorsOnly, int offset, int count, CancellationToken cancellationToken) =>
        _service.AskTelemetryAsync(this, DiagnosticsMethods.TelemetryTraces, new TelemetryTracesParams(Id, service, search, errorsOnly, offset, count), Json.TelemetryTracesParams, Json.TelemetryTracesResult, cancellationToken);

    public Task<TelemetryTraceResult> TraceAsync(string trace, CancellationToken cancellationToken) =>
        _service.AskTelemetryAsync(this, DiagnosticsMethods.TelemetryTrace, new TelemetryTraceParams(Id, trace), Json.TelemetryTraceParams, Json.TelemetryTraceResult, cancellationToken);

    public Task<TelemetryLogsResult> LogsAsync(string? service, string? trace, int minimumSeverity, string? search, int offset, int count, CancellationToken cancellationToken) =>
        _service.AskTelemetryAsync(this, DiagnosticsMethods.TelemetryLogs, new TelemetryLogsParams(Id, service, trace, minimumSeverity, search, offset, count), Json.TelemetryLogsParams, Json.TelemetryLogsResult, cancellationToken);

    public Task<TelemetryMetricsResult> MetricsAsync(string? service, string? search, CancellationToken cancellationToken) =>
        _service.AskTelemetryAsync(this, DiagnosticsMethods.TelemetryMetrics, new TelemetryMetricsParams(Id, service, search), Json.TelemetryMetricsParams, Json.TelemetryMetricsResult, cancellationToken);

    /// <summary>A metric's chart: the gauge's values, the counter's rates or the histogram's averages, the oldest first.</summary>
    public async Task<IReadOnlyList<TelemetryPoint>> PointsAsync(string metric, CancellationToken cancellationToken) =>
        (await _service.AskTelemetryAsync(this, DiagnosticsMethods.TelemetryMetric, new TelemetryMetricParams(Id, metric), Json.TelemetryMetricParams, Json.TelemetryMetricResult, cancellationToken).ConfigureAwait(false)).Points;

    internal void OnChanged(TelemetryChanged changed)
    {
        Latest = changed;
        Changed?.Invoke(this, changed);
    }

    internal void OnEnded(string? error)
    {
        if (_ended.TrySetResult(error))
        {
            Stopped?.Invoke(this, error);
        }
    }
}
