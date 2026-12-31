using Codalus.Diagnostics.Protocol;

namespace Codalus.Diagnostics.Host.Telemetry;

/// <summary>
/// What the receiver keeps (M80, ADR 0166): the latest spans by trace, the latest logs and each metric series' latest
/// points. Past the limits the oldest trace goes whole, so that a trace that is shown is never half of one, and the
/// oldest logs one by one. Called from any thread.
/// </summary>
internal sealed class TelemetryStore(int maxItems, long maxBytes)
{
    /// <summary>The metric series kept: an attribute with a value per user would otherwise never stop adding them.</summary>
    public const int MaxSeries = 2000;

    /// <summary>The points kept of a series: ten hours at .NET's minute, ten minutes at a second.</summary>
    public const int MaxPoints = 600;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Trace> _traces = new(StringComparer.Ordinal);
    private readonly LinkedList<Trace> _traceOrder = [];
    private readonly LinkedList<StoredLog> _logs = [];
    private readonly Dictionary<string, Series> _series = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _services = new(StringComparer.OrdinalIgnoreCase);
    private int _spans;
    private long _spanBytes;
    private long _logBytes;
    private long _dropped;
    private long _revision;
    private long _nextLog;

    public long Revision => Volatile.Read(ref _revision);

    public void Add(IReadOnlyList<OtlpSpan> spans)
    {
        lock (_gate)
        {
            foreach (var span in spans)
            {
                _services.Add(span.Service);
                if (!_traces.TryGetValue(span.Trace, out var trace))
                {
                    _traces[span.Trace] = trace = new Trace(span.Trace);
                    trace.Node = _traceOrder.AddLast(trace);
                }

                // An exporter that got no answer sends the batch again.
                if (trace.Spans.Remove(span.Id, out var sent))
                {
                    Forget(trace, sent);
                }

                var size = SizeOf(span);
                trace.Spans.Add(span.Id, (span, size));
                trace.Bytes += size;
                _spanBytes += size;
                _spans++;
            }

            Trim();
            _revision++;
        }
    }

    public void Add(IReadOnlyList<OtlpLog> logs)
    {
        lock (_gate)
        {
            foreach (var log in logs)
            {
                _services.Add(log.Service);
                var size = SizeOf(log);
                AddInOrder(new StoredLog(++_nextLog, log, size));
                _logBytes += size;
            }

            Trim();
            _revision++;
        }
    }

    public void Add(IReadOnlyList<OtlpPoint> points)
    {
        lock (_gate)
        {
            foreach (var point in points)
            {
                _services.Add(point.Service);
                var id = string.Join('\u001f', [point.Service, point.Meter, point.Name, .. point.Attributes.SelectMany(a => new[] { a.Name, a.Value })]);
                if (!_series.TryGetValue(id, out var series))
                {
                    if (_series.Count >= MaxSeries)
                    {
                        _dropped++;
                        continue;
                    }

                    _series[id] = series = new Series();
                }

                series.Add(point);
            }

            _revision++;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _traces.Clear();
            _traceOrder.Clear();
            _logs.Clear();
            _series.Clear();
            _services.Clear();
            (_spans, _spanBytes, _logBytes, _dropped) = (0, 0, 0, 0);
            _revision++;
        }
    }

    public TelemetryChanged Summary(string session)
    {
        lock (_gate)
        {
            var errors = _traces.Values.Count(t => t.Spans.Values.Any(s => s.Span.Error is not null));
            return new TelemetryChanged(session, _revision, _traces.Count, _spans, _logs.Count, errors, _series.Count, _dropped, [.. _services]);
        }
    }

    public TelemetryTracesResult Traces(TelemetryTracesParams query)
    {
        lock (_gate)
        {
            var found = _traces.Values
                .Where(t => (query.Service is null || t.Spans.Values.Any(s => s.Span.Service == query.Service))
                            && (!query.ErrorsOnly || t.Spans.Values.Any(s => s.Span.Error is not null))
                            && (query.Search is not { Length: > 0 } search || t.Id.StartsWith(search, StringComparison.OrdinalIgnoreCase) || t.Spans.Values.Any(s => Matches(s.Span, search))))
                .OrderByDescending(t => t.Start)
                .ToList();
            return new TelemetryTracesResult(found.Count, [.. found.Skip(Math.Max(0, query.Offset)).Take(Math.Max(0, query.Count)).Select(Describe)]);
        }
    }

    public TelemetryTraceResult TraceOf(string id)
    {
        lock (_gate)
        {
            return _traces.TryGetValue(id, out var trace) ? new TelemetryTraceResult(Describe(trace), Tree(trace)) : new TelemetryTraceResult(null, []);
        }
    }

    public TelemetryLogsResult Logs(TelemetryLogsParams query)
    {
        lock (_gate)
        {
            var total = 0;
            var page = new List<TelemetryLog>();
            for (var node = _logs.Last; node is not null; node = node.Previous)
            {
                var log = node.Value.Log;
                if ((query.Service is not null && log.Service != query.Service)
                    || (query.Trace is not null && log.Trace != query.Trace)
                    || log.Severity < query.MinimumSeverity
                    || (query.Search is { Length: > 0 } search && !Matches(log, search)))
                {
                    continue;
                }

                if (total++ >= query.Offset && page.Count < query.Count)
                {
                    page.Add(new TelemetryLog(node.Value.Id, Time(log.Time), log.Severity, log.Service, log.Category, log.Message, log.Trace, log.Span, log.Attributes));
                }
            }

            return new TelemetryLogsResult(total, page);
        }
    }

    public TelemetryMetricsResult Metrics(TelemetryMetricsParams query)
    {
        lock (_gate)
        {
            return new TelemetryMetricsResult(
            [
                .. _series
                    .Where(s => s.Value.Latest is { } p
                                && (query.Service is null || p.Service == query.Service)
                                && (query.Search is not { Length: > 0 } search || Has(p.Name, search) || Has(p.Meter, search) || p.Attributes.Any(a => Has(a.Value, search))))
                    .Select(s => s.Value.Describe(s.Key))
                    .OrderBy(m => m.Service, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(m => m.Meter, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(m => string.Join(' ', m.Attributes.Select(a => a.Value)), StringComparer.OrdinalIgnoreCase),
            ]);
        }
    }

    public TelemetryMetricResult Metric(string id)
    {
        lock (_gate)
        {
            return new TelemetryMetricResult(_series.TryGetValue(id, out var series) ? [.. series.Points] : []);
        }
    }

    internal static DateTimeOffset Time(ulong nanoseconds) =>
        DateTimeOffset.UnixEpoch.AddTicks((long)Math.Min(nanoseconds / 100, (ulong)(DateTimeOffset.MaxValue - DateTimeOffset.UnixEpoch).Ticks));

    private static double Milliseconds(ulong from, ulong to) => to >= from ? (to - from) / 1e6 : -((from - to) / 1e6);

    private static bool Has(string text, string search) => text.Contains(search, StringComparison.OrdinalIgnoreCase);

    private static bool Matches(OtlpSpan span, string search) => Has(span.Name, search) || (span.Error is { } error && Has(error, search)) || span.Attributes.Any(a => Has(a.Value, search));

    private static bool Matches(OtlpLog log, string search) => Has(log.Message, search) || Has(log.Category, search) || log.Attributes.Any(a => Has(a.Value, search));

    private TelemetryTrace Describe(Trace trace)
    {
        var spans = trace.Spans.Values.Select(s => s.Span).ToList();
        var root = spans.Where(s => s.Parent is null).MinBy(s => s.Start);
        var first = root ?? spans.MinBy(s => s.Start)!;
        var start = spans.Min(s => s.Start);
        return new TelemetryTrace(
            trace.Id,
            first.Name,
            first.Service,
            Time(start),
            Milliseconds(start, spans.Max(s => s.End)),
            [.. spans.OrderBy(s => s.Start).Select(s => s.Service).Distinct(StringComparer.Ordinal)],
            spans.Count,
            spans.Count(s => s.Error is not null),
            _logs.Count(l => l.Log.Trace == trace.Id),
            root is not null);
    }

    /// <summary>By time: a batch holds its logs by category, and several apps send in turns.</summary>
    private void AddInOrder(StoredLog log)
    {
        var before = _logs.Last;
        while (before is not null && before.Value.Log.Time > log.Log.Time)
        {
            before = before.Previous;
        }

        if (before is null)
        {
            _logs.AddFirst(log);
        }
        else
        {
            _logs.AddAfter(before, log);
        }
    }

    private static List<TelemetrySpan> Tree(Trace trace)
    {
        var start = trace.Start;
        var children = trace.Spans.Values.Select(s => s.Span).ToLookup(s => s.Parent is { } parent && parent != s.Id && trace.Spans.ContainsKey(parent) ? parent : null);
        var result = new List<TelemetrySpan>(trace.Spans.Count);
        var pending = new Stack<(OtlpSpan Span, int Depth)>(children[null].OrderByDescending(s => s.Start).Select(s => (s, 0)));
        while (pending.TryPop(out var next))
        {
            var (span, depth) = next;
            result.Add(new TelemetrySpan(
                span.Id,
                span.Parent,
                depth,
                span.Name,
                span.Service,
                span.Source,
                span.Kind,
                Milliseconds(start, span.Start),
                Milliseconds(span.Start, span.End),
                span.Error,
                span.Attributes,
                [.. span.Events.Select(e => new TelemetrySpanEvent(Milliseconds(start, e.Time), e.Name, e.Attributes))]));
            foreach (var child in children[span.Id].OrderByDescending(s => s.Start))
            {
                pending.Push((child, depth + 1));
            }
        }

        return result;
    }

    private void Trim()
    {
        while (_spans > maxItems || (_spanBytes + _logBytes > maxBytes && _spanBytes >= _logBytes && _spans > 0))
        {
            var oldest = _traceOrder.First!.Value;
            if (_traceOrder.Count == 1 && oldest.Spans.Count > 1)
            {
                // One trace that alone passes the limit (a job that never ends): its oldest span goes.
                var span = oldest.Spans.Values.MinBy(s => s.Span.Start);
                oldest.Spans.Remove(span.Span.Id);
                Forget(oldest, span);
                _dropped++;
                continue;
            }

            _dropped += oldest.Spans.Count;
            _spans -= oldest.Spans.Count;
            _spanBytes -= oldest.Bytes;
            _traces.Remove(oldest.Id);
            _traceOrder.RemoveFirst();
        }

        while (_logs.Count > maxItems || (_spanBytes + _logBytes > maxBytes && _logs.Count > 0))
        {
            _logBytes -= _logs.First!.Value.Bytes;
            _logs.RemoveFirst();
            _dropped++;
        }
    }

    private void Forget(Trace trace, (OtlpSpan Span, long Bytes) span)
    {
        trace.Bytes -= span.Bytes;
        _spanBytes -= span.Bytes;
        _spans--;
    }

    /// <summary>About what an item takes in memory: its texts in UTF-16, and its objects.</summary>
    private static long SizeOf(OtlpSpan span) =>
        400 + (2L * (span.Name.Length + (span.Error?.Length ?? 0))) + SizeOf(span.Attributes) + span.Events.Sum(e => 100 + (2L * e.Name.Length) + SizeOf(e.Attributes));

    private static long SizeOf(OtlpLog log) => 300 + (2L * (log.Message.Length + log.Category.Length)) + SizeOf(log.Attributes);

    private static long SizeOf(IReadOnlyList<TelemetryValue> attributes) => attributes.Sum(a => 100 + (2L * (a.Name.Length + a.Value.Length)));

    private sealed record StoredLog(long Id, OtlpLog Log, long Bytes);

    private sealed class Trace(string id)
    {
        public string Id { get; } = id;

        public Dictionary<string, (OtlpSpan Span, long Bytes)> Spans { get; } = new(StringComparer.Ordinal);

        public LinkedListNode<Trace>? Node { get; set; }

        public long Bytes { get; set; }

        public ulong Start => Spans.Values.Min(s => s.Span.Start);
    }

    /// <summary>A metric's series: its last point as sent, and the chart's points made from each and the one before.</summary>
    private sealed class Series
    {
        private double? _rate;
        private double? _p50;
        private double? _p95;
        private double? _value;
        private long _measured;
        private double _total;

        public OtlpPoint? Latest { get; private set; }

        public Queue<TelemetryPoint> Points { get; } = new();

        public void Add(OtlpPoint point)
        {
            if (Latest is { } sent && point.Time <= sent.Time)
            {
                return;
            }

            // A cumulative series is compared with the point before, unless the app started again since.
            var before = !point.IsDelta && Latest is { } last && last.Start == point.Start && last.Buckets.Count == point.Buckets.Count && last.Count <= point.Count ? last : null;
            var seconds = Milliseconds(before?.Time ?? point.Start, point.Time) / 1000;
            var chart = point.Kind switch
            {
                "counter" => AddCounter(point, before, seconds),
                "histogram" => AddHistogram(point, before),
                _ => _value = point.Value,
            };
            Latest = point;
            if (chart is { } value && double.IsFinite(value))
            {
                Points.Enqueue(new TelemetryPoint(Time(point.Time), value));
                if (Points.Count > MaxPoints)
                {
                    Points.Dequeue();
                }
            }
        }

        private double? AddCounter(OtlpPoint point, OtlpPoint? before, double seconds)
        {
            _total = point.IsDelta ? _total + point.Value : point.Value;
            _value = _total;
            var added = point.Value - (before is not null && before.Value <= point.Value ? before.Value : 0);
            return _rate = seconds > 0 && point.Start > 0 ? added / seconds : null;
        }

        private double? AddHistogram(OtlpPoint point, OtlpPoint? before)
        {
            _measured = point.IsDelta ? _measured + point.Count : point.Count;
            var count = point.Count - (before?.Count ?? 0);
            if (count <= 0)
            {
                // Nothing measured since: the last values stay, and the chart has no point.
                return null;
            }

            var buckets = point.Buckets.Select((b, i) => before is null || before.Buckets[i] > b ? b : b - before.Buckets[i]).ToList();
            _p50 = Percentile(buckets, point.Bounds, 0.5);
            _p95 = Percentile(buckets, point.Bounds, 0.95);
            return _value = (point.Value - (before?.Value ?? 0)) / count;
        }

        /// <summary>The value below which a share of what was measured is, spread evenly within its bucket; null past the last bound.</summary>
        private static double? Percentile(List<ulong> buckets, IReadOnlyList<double> bounds, double share)
        {
            var total = buckets.Aggregate(0ul, (sum, b) => sum + b);
            if (total == 0 || bounds.Count == 0 || buckets.Count != bounds.Count + 1)
            {
                return null;
            }

            var rank = share * total;
            var below = 0.0;
            for (var i = 0; i < bounds.Count; i++)
            {
                if (below + buckets[i] >= rank && buckets[i] > 0)
                {
                    var from = i == 0 ? Math.Min(0, bounds[0]) : bounds[i - 1];
                    return from + ((bounds[i] - from) * (rank - below) / buckets[i]);
                }

                below += buckets[i];
            }

            return null;
        }

        public TelemetryMetric Describe(string id)
        {
            var point = Latest!;
            return new TelemetryMetric(
                id,
                point.Name,
                point.Meter,
                point.Service,
                point.Unit,
                point.Description,
                point.Kind,
                point.Attributes,
                _value,
                point.Kind == "counter" ? _rate : null,
                _p50,
                _p95,
                point.Kind == "histogram" ? _measured : null);
        }
    }
}
