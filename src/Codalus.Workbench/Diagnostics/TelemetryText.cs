using System.Globalization;
using System.Text;
using Codalus.Diagnostics.Protocol;

namespace Codalus.Workbench.Diagnostics;

/// <summary>What the OpenTelemetry window received, as text for an agent (the <c>app_telemetry</c> tool, M80). Empty: nothing matches.</summary>
public static class TelemetryText
{
    /// <summary>The spans listed of one trace in a list of traces, and the characters kept of an attribute or a message.</summary>
    private const int MaxSpans = 30;
    private const int MaxValue = 500;

    public static async Task<string> TracesAsync(TelemetryReceiver receiver, string? service, string? search, bool errorsOnly, int count, CancellationToken cancellationToken)
    {
        var page = await receiver.TracesAsync(service, search, errorsOnly, 0, count, cancellationToken).ConfigureAwait(false);
        var text = new StringBuilder();
        foreach (var trace in page.Traces)
        {
            text.Append(CultureInfo.InvariantCulture, $"{trace.StartedAt.ToLocalTime():HH:mm:ss.fff} {trace.Name} {Time(trace.DurationMilliseconds)} ({trace.Spans} spans, {trace.Errors} errors, {trace.Logs} logs) trace {trace.Id}\n");
            var spans = (await receiver.TraceAsync(trace.Id, cancellationToken).ConfigureAwait(false)).Spans;
            foreach (var span in spans.Take(MaxSpans))
            {
                Append(text, span);
            }

            if (spans.Count > MaxSpans)
            {
                text.Append(CultureInfo.InvariantCulture, $"  … {spans.Count - MaxSpans} more\n");
            }

            text.Append('\n');
        }

        return page.Traces.Count == 0 ? string.Empty : $"{page.Total} traces, the newest first:\n\n{text.ToString().TrimEnd()}";
    }

    public static async Task<string> TraceAsync(TelemetryReceiver receiver, string id, CancellationToken cancellationToken)
    {
        var result = await receiver.TraceAsync(id, cancellationToken).ConfigureAwait(false);
        if (result.Trace is not { } trace)
        {
            return $"There is no trace {id} any more: list the traces again.";
        }

        var text = new StringBuilder().Append(CultureInfo.InvariantCulture, $"{trace.Name}, {Time(trace.DurationMilliseconds)}, started {trace.StartedAt.ToLocalTime():HH:mm:ss.fff}:\n\n");
        foreach (var span in result.Spans)
        {
            Append(text, span);
            Append(text, span.Attributes, span.Depth + 2);
            foreach (var e in span.Events)
            {
                text.Append(' ', (span.Depth + 2) * 2).Append(CultureInfo.InvariantCulture, $"event {e.Name} at +{Time(e.OffsetMilliseconds)}\n");
                Append(text, e.Attributes, span.Depth + 3);
            }
        }

        var logs = await receiver.LogsAsync(null, id, 0, null, 0, 100, cancellationToken).ConfigureAwait(false);
        if (logs.Logs.Count > 0)
        {
            text.Append("\nIts logs, the newest first:\n");
            foreach (var log in logs.Logs)
            {
                Append(text, log);
            }
        }

        return text.ToString().TrimEnd();
    }

    public static async Task<string> LogsAsync(TelemetryReceiver receiver, string? service, string? search, bool errorsOnly, int count, CancellationToken cancellationToken)
    {
        var page = await receiver.LogsAsync(service, null, errorsOnly ? 17 : 0, search, 0, count, cancellationToken).ConfigureAwait(false);
        var text = new StringBuilder();
        foreach (var log in page.Logs)
        {
            Append(text, log);
        }

        return page.Logs.Count == 0 ? string.Empty : $"{page.Total} logs, the newest first:\n\n{text.ToString().TrimEnd()}";
    }

    public static async Task<string> MetricsAsync(TelemetryReceiver receiver, string? service, string? search, int count, CancellationToken cancellationToken)
    {
        var metrics = (await receiver.MetricsAsync(service, search, cancellationToken).ConfigureAwait(false)).Metrics;
        var text = new StringBuilder();
        foreach (var metric in metrics.Take(count))
        {
            text.Append(CultureInfo.InvariantCulture, $"{metric.Service} {metric.Name}");
            if (metric.Attributes.Count > 0)
            {
                text.Append(" {").AppendJoin(", ", metric.Attributes.Select(a => $"{a.Name}={Cut(a.Value)}")).Append('}');
            }

            text.Append(CultureInfo.InvariantCulture, $" ({metric.Kind}{(metric.Unit is { } unit ? ", " + unit : string.Empty)}): {metric.Value:0.####}");
            if (metric.Rate is { } rate)
            {
                text.Append(CultureInfo.InvariantCulture, $", {rate:0.###}/s");
            }

            if (metric.P95 is { } p95)
            {
                text.Append(CultureInfo.InvariantCulture, $" on average, p95 {p95:0.####}");
            }

            text.Append('\n');
        }

        return metrics.Count == 0 ? string.Empty : $"{metrics.Count} metrics{(metrics.Count > count ? $", the first {count}" : string.Empty)}:\n\n{text.ToString().TrimEnd()}";
    }

    private static void Append(StringBuilder text, TelemetrySpan span)
    {
        text.Append(' ', (span.Depth + 1) * 2).Append(CultureInfo.InvariantCulture, $"{span.Service}: {span.Name} {Time(span.DurationMilliseconds)} at +{Time(span.OffsetMilliseconds)}");
        if (span.Error is { } error)
        {
            text.Append(" FAILED").Append(error.Length > 0 ? ": " + Cut(error) : string.Empty);
        }

        text.Append('\n');
    }

    private static void Append(StringBuilder text, IReadOnlyList<TelemetryValue> attributes, int depth)
    {
        foreach (var attribute in attributes)
        {
            text.Append(' ', depth * 2).Append(attribute.Name).Append(" = ").Append(Cut(attribute.Value)).Append('\n');
        }
    }

    private static void Append(StringBuilder text, TelemetryLog log)
    {
        text.Append(CultureInfo.InvariantCulture, $"{log.Time.ToLocalTime():HH:mm:ss.fff} {Level(log.Severity)} {log.Service} {log.Category}: {Cut(log.Message)}{(log.Trace is { } trace ? " trace " + trace : string.Empty)}\n");
        if (log.Attributes.FirstOrDefault(a => a.Name == "exception.stacktrace") is { } stack)
        {
            text.Append("  ").Append(Cut(stack.Value)).Append('\n');
        }
    }

    private static string Level(int severity) => severity switch
    {
        0 => "-",
        < 5 => "trace",
        < 9 => "debug",
        < 13 => "info",
        < 17 => "warn",
        < 21 => "error",
        _ => "critical",
    };

    private static string Time(double milliseconds) => milliseconds >= 1000
        ? string.Create(CultureInfo.InvariantCulture, $"{milliseconds / 1000:0.##} s")
        : string.Create(CultureInfo.InvariantCulture, $"{milliseconds:0.##} ms");

    private static string Cut(string value) => value.Length > MaxValue ? value[..MaxValue] + "…" : value;
}
