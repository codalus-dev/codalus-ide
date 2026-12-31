using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Codalus.Diagnostics.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Diagnostics;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>A trace in the OpenTelemetry window.</summary>
public sealed class TelemetryTraceRow(TelemetryTrace trace) : ObservableObject
{
    public TelemetryTrace Trace { get; private set; } = trace;

    public string Time => Trace.StartedAt.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture);

    public string Name => Trace.HasRoot ? Trace.Name : Trace.Name + " …";

    public string Services => string.Join(", ", Trace.Services);

    public string Duration => TimelineRow.FormatDuration(Trace.DurationMilliseconds);

    public string Spans => Trace.Spans.ToString(CultureInfo.CurrentCulture);

    public string Errors => Trace.Errors == 0 ? string.Empty : Trace.Errors.ToString(CultureInfo.CurrentCulture);

    public bool HasErrors => Trace.Errors > 0;

    public string AccessibleName => Localizer.Format("msg.telemetry.traceName", "{0}, {1}, {2}, {3} spans, {4} errors", Trace.Name, Services, Duration, Trace.Spans, Trace.Errors);

    /// <summary>The trace again, with the spans that arrived since.</summary>
    public void Update(TelemetryTrace trace)
    {
        if (trace.Spans != Trace.Spans || trace.Logs != Trace.Logs || trace.HasRoot != Trace.HasRoot)
        {
            Trace = trace;
            OnPropertyChanged(string.Empty);
        }
    }
}

/// <summary>A span of the selected trace: a row of the waterfall, its bar placed by its share of the trace's time.</summary>
public sealed class TelemetrySpanRow(TelemetrySpan span, double total)
{
    /// <summary>The deepest a row is indented: a recursion's spans would leave no room for their names.</summary>
    private const int MaxIndent = 12;

    public TelemetrySpan Span { get; } = span;

    public Thickness Indent => new(Math.Min(Span.Depth, MaxIndent) * 12, 0, 0, 0);

    public string Name => Span.Name;

    public string Service => Span.Service;

    public bool HasError => Span.Error is not null;

    public string Duration => TimelineRow.FormatDuration(Span.DurationMilliseconds);

    /// <summary>Where the bar starts and how long it is, from 0 to 1.</summary>
    public double Start => total <= 0 ? 0 : Math.Clamp(Span.OffsetMilliseconds / total, 0, 1);

    public double Length => total <= 0 ? 1 : Math.Clamp(Span.DurationMilliseconds / total, 0, 1 - Start);

    public string AccessibleName => Localizer.Format("msg.telemetry.spanName", "{0}, {1}, starts after {2}, takes {3}", Name, Service, TimelineRow.FormatDuration(Math.Max(0, Span.OffsetMilliseconds)), Duration)
        + (HasError ? ", " + Localizer.Get("msg.telemetry.failed", "failed") : string.Empty);
}

/// <summary>A log in the OpenTelemetry window.</summary>
public sealed class TelemetryLogRow(TelemetryLog log)
{
    public TelemetryLog Log { get; } = log;

    public string Time => Log.Time.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture);

    public string Level => LevelText(Log.Severity);

    public bool IsError => Log.Severity >= 17;

    public bool IsWarning => Log.Severity is >= 13 and < 17;

    public string Service => Log.Service;

    public string Category => Log.Category;

    public string Message => string.Join(' ', Log.Message.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));

    public string AccessibleName => $"{Level}, {Service}, {Message}";

    /// <summary>OpenTelemetry's 24 severities in .NET's words, four of the first for each.</summary>
    internal static string LevelText(int severity) => severity switch
    {
        0 => string.Empty,
        < 5 => Localizer.Get("msg.telemetry.trace", "Trace"),
        < 9 => Localizer.Get("msg.telemetry.debug", "Debug"),
        < 13 => Localizer.Get("msg.telemetry.information", "Information"),
        < 17 => Localizer.Get("msg.telemetry.warning", "Warning"),
        < 21 => Localizer.Get("msg.telemetry.error", "Error"),
        _ => Localizer.Get("msg.telemetry.critical", "Critical"),
    };
}

/// <summary>A metric's series in the OpenTelemetry window.</summary>
public sealed class TelemetryMetricRow(TelemetryMetric metric) : ObservableObject
{
    public TelemetryMetric Metric { get; private set; } = metric;

    public string Name => Metric.Name;

    public string Attributes => string.Join(", ", Metric.Attributes.Select(a => $"{a.Name}={a.Value}"));

    public string Service => Metric.Service;

    /// <summary>"12 (0.5/s)" for a counter, "8.2 ms (p95 20 ms)" for a histogram, the value for a gauge.</summary>
    public string Value => Metric switch
    {
        { Value: null } => string.Empty,
        { Kind: "counter", Rate: { } rate } => $"{Number(Metric.Value.Value)} ({Localizer.Format("msg.telemetry.perSecond", "{0}/s", Number(rate))})",
        { Kind: "histogram", P95: { } p95 } => $"{WithUnit(Metric.Value.Value)} (p95 {WithUnit(p95)})",
        _ => WithUnit(Metric.Value.Value),
    };

    public string AccessibleName => $"{Name}, {Attributes}, {Service}, {Value}";

    public void Update(TelemetryMetric metric)
    {
        Metric = metric;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>A unit in braces is a note ({request}), not a unit.</summary>
    internal string? Unit => Metric.Unit is { } unit && !unit.StartsWith('{') && unit != "1" ? unit : null;

    private string WithUnit(double value) => Unit is { } unit ? $"{Number(value)} {unit}" : Number(value);

    internal static string Number(double value) => Math.Abs(value) switch
    {
        0 => "0",
        >= 1000 => value.ToString("#,0", CultureInfo.CurrentCulture),
        >= 1 => value.ToString("0.##", CultureInfo.CurrentCulture),
        >= 0.001 => value.ToString("0.####", CultureInfo.CurrentCulture),
        _ => value.ToString("0.##E+0", CultureInfo.CurrentCulture),
    };
}

/// <summary>What the window needs from the shell.</summary>
public sealed record TelemetryActions
{
    /// <summary>Starts receiving; null: the diagnostics host isn't there.</summary>
    public required Func<CancellationToken, Task<TelemetryReceiver>> Start { get; init; }

    /// <summary>Whether a span's or a log's attributes lead to code, and going there.</summary>
    public Func<IReadOnlyList<TelemetryValue>, bool>? CanGoToSource { get; init; }

    public Func<IReadOnlyList<TelemetryValue>, Task>? GoToSource { get; init; }

    public Func<string, Task>? CopyText { get; init; }

    /// <summary>What the message's button does: starts an app again, or sets it up.</summary>
    public Func<Task>? Offer { get; init; }
}

/// <summary>
/// The OpenTelemetry window (M80, ADR 0166; Debug → Windows → OpenTelemetry): the traces, logs and metrics of the apps
/// that were run or debugged while it was open, as they send them. The diagnostics host receives and keeps them; the
/// window asks for the page it shows, again whenever something arrived. It receives only while it's open.
/// </summary>
public sealed class OpenTelemetryViewModel : ObservableObject, IDisposable
{
    public const string ToolWindowId = "diagnostics.openTelemetry";

    /// <summary>The rows asked for: the newest, which the filters narrow.</summary>
    public const int MaxTraces = 200;
    public const int MaxLogs = 500;

    private readonly TelemetryActions _actions;
    private readonly SemaphoreSlim _starting = new(1, 1);
    private TelemetryReceiver? _receiver;
    private readonly CancellationTokenSource _refresh = new();
    private bool _isRefreshing;
    private bool _isDirty;
    private bool _isOpen;
    private bool _isOffering;
    private int _view;
    private string? _service;
    private string _search = string.Empty;
    private bool _errorsOnly;
    private int _level;
    private string _status = string.Empty;
    private string? _message;
    private string? _offer;
    private string? _messageService;
    private string? _onlyTrace;
    private TelemetryTraceRow? _selectedTrace;
    private TelemetrySpanRow? _selectedSpan;
    private TelemetryLogRow? _selectedLog;
    private TelemetryMetricRow? _selectedMetric;
    private IReadOnlyList<CounterPoint> _points = [];
    private double _chartSeconds;

    public OpenTelemetryViewModel(TelemetryActions actions)
    {
        _actions = actions;
        Services.Add(AllServices);
        ClearCommand = new RelayCommand(() => _ = ClearAsync(), () => _receiver is { Latest.Revision: > 0 });
        GoToSourceCommand = new RelayCommand(() => _ = GoToSourceAsync(), () => Attributes is { } attributes && _actions.CanGoToSource?.Invoke(attributes) == true);
        ShowLogsCommand = new RelayCommand(ShowLogsOfTrace, () => _selectedTrace is { Trace.Logs: > 0 });
        ShowTraceCommand = new RelayCommand(() => _ = ShowTraceOfLogAsync(), () => _selectedLog?.Log.Trace is not null);
        CopyCommand = new RelayCommand(() => _ = _actions.CopyText?.Invoke(Details), () => Details.Length > 0);
        CopyHttpCommand = new RelayCommand(() => _ = _actions.CopyText?.Invoke(HttpRequest(_selectedSpan!.Span)!), () => _selectedSpan is { } row && HttpRequest(row.Span) is not null);
        AllLogsCommand = new RelayCommand(() => OnlyTrace = null);
        OfferCommand = new RelayCommand(() => _ = OfferAsync(), () => !_isOffering);
    }

    private static string AllServices => Localizer.Get("msg.telemetry.allServices", "All services");

    public RelayCommand ClearCommand { get; }

    public RelayCommand GoToSourceCommand { get; }

    public RelayCommand ShowLogsCommand { get; }

    public RelayCommand ShowTraceCommand { get; }

    public RelayCommand CopyCommand { get; }

    public RelayCommand CopyHttpCommand { get; }

    public RelayCommand AllLogsCommand { get; }

    public RelayCommand OfferCommand { get; }

    public ResettableCollection<TelemetryTraceRow> Traces { get; } = [];

    public ResettableCollection<TelemetrySpanRow> Spans { get; } = [];

    public ResettableCollection<TelemetryLogRow> Logs { get; } = [];

    public ResettableCollection<TelemetryMetricRow> Metrics { get; } = [];

    /// <summary>"All services", then those that sent something.</summary>
    public ObservableCollection<string> Services { get; } = [];

    /// <summary>The receiver while the window is open (the runs, the agents' tool).</summary>
    public TelemetryReceiver? Receiver => _receiver is { IsRunning: true } receiver ? receiver : null;

    /// <summary>0 traces, 1 logs, 2 metrics.</summary>
    public int View
    {
        get => _view;
        set
        {
            if (value is >= 0 and <= 2 && SetField(ref _view, value))
            {
                Raise(nameof(IsTraces), nameof(IsLogs), nameof(IsMetrics), nameof(ShowsOnlyTrace));
                RaiseContent();
                RaiseDetails();
                Refresh();
            }
        }
    }

    public bool IsTraces => _view == 0;

    public bool IsLogs => _view == 1;

    public bool IsMetrics => _view == 2;

    public string SelectedService
    {
        get => _service ?? AllServices;
        set
        {
            // The picker clears its choice while its list changes: that isn't the user's.
            if (value is not null && SetField(ref _service, value == AllServices ? null : value))
            {
                Refresh();
            }
        }
    }

    public string Search
    {
        get => _search;
        set
        {
            if (SetField(ref _search, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    /// <summary>Lists only the traces with a failed span.</summary>
    public bool ErrorsOnly
    {
        get => _errorsOnly;
        set
        {
            if (SetField(ref _errorsOnly, value))
            {
                Refresh();
            }
        }
    }

    /// <summary>The least severe logs listed: 0 all, then from Debug to Critical.</summary>
    public int Level
    {
        get => _level;
        set
        {
            if (value >= 0 && SetField(ref _level, value))
            {
                Refresh();
            }
        }
    }

    public IReadOnlyList<string> Levels { get; } =
    [
        Localizer.Get("msg.telemetry.allLevels", "All levels"),
        .. new[] { 5, 9, 13, 17, 21 }.Select(TelemetryLogRow.LevelText),
    ];

    /// <summary>Lists only this trace's logs; null: every trace's.</summary>
    public string? OnlyTrace
    {
        get => _onlyTrace;
        private set
        {
            if (SetField(ref _onlyTrace, value))
            {
                Raise(nameof(ShowsOnlyTrace));
                Refresh();
            }
        }
    }

    public bool ShowsOnlyTrace => IsLogs && _onlyTrace is not null;

    /// <summary>How much is kept, and what the limits left out.</summary>
    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    /// <summary>Why an app's telemetry doesn't arrive, with <see cref="OfferText"/> for what to do about it.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetField(ref _message, value))
            {
                Raise(nameof(HasMessage), nameof(ShowsEmpty));
            }
        }
    }

    public bool HasMessage => _message is not null;

    public string? OfferText
    {
        get => _offer;
        private set
        {
            if (SetField(ref _offer, value))
            {
                Raise(nameof(HasOffer));
            }
        }
    }

    public bool HasOffer => _offer is not null;

    public bool HasRows => IsTraces ? Traces.Count > 0 : IsLogs ? Logs.Count > 0 : Metrics.Count > 0;

    public bool ShowsEmpty => !HasRows && !HasMessage;

    private bool IsFiltered => _service is not null || _search.Length > 0 || (IsTraces && _errorsOnly) || (IsLogs && (_level > 0 || _onlyTrace is not null));

    public string EmptyText => _receiver is not { Latest: { } latest } || latest is { Spans: 0, Logs: 0, Metrics: 0 }
        ? Localizer.Get("msg.telemetry.idle", "Run or debug an app that exports OpenTelemetry while this window is open: its traces, logs and metrics appear here. The app needs no address; Codalus IDE gives it this window's.")
        : IsFiltered && (IsTraces ? latest.Traces : IsLogs ? latest.Logs : latest.Metrics) > 0
            ? Localizer.Get("msg.telemetry.noMatch", "Nothing matches the filters.")
            : IsTraces ? Localizer.Get("msg.telemetry.noTraces", "No traces yet.")
            : IsLogs ? Localizer.Get("msg.telemetry.noLogs", "No logs yet.")
            : Localizer.Get("msg.telemetry.noMetrics", "No metrics yet.");

    public TelemetryTraceRow? SelectedTrace
    {
        get => _selectedTrace;
        set
        {
            if (SetField(ref _selectedTrace, value))
            {
                Spans.Clear();
                SelectedSpan = null;
                RaiseDetails();
                Refresh();
            }
        }
    }

    public TelemetrySpanRow? SelectedSpan
    {
        get => _selectedSpan;
        set
        {
            if (SetField(ref _selectedSpan, value))
            {
                RaiseDetails();
            }
        }
    }

    public TelemetryLogRow? SelectedLog
    {
        get => _selectedLog;
        set
        {
            if (SetField(ref _selectedLog, value))
            {
                RaiseDetails();
            }
        }
    }

    public TelemetryMetricRow? SelectedMetric
    {
        get => _selectedMetric;
        set
        {
            if (SetField(ref _selectedMetric, value))
            {
                Points = [];
                RaiseDetails();
                Refresh();
            }
        }
    }

    /// <summary>The selected metric's chart: the gauge's values, the counter's rates, the histogram's averages.</summary>
    public IReadOnlyList<CounterPoint> Points
    {
        get => _points;
        private set => SetField(ref _points, value);
    }

    public double ChartSeconds
    {
        get => _chartSeconds;
        private set => SetField(ref _chartSeconds, value);
    }

    public string? ChartUnit => _selectedMetric switch
    {
        null => null,
        { Metric.Kind: "counter" } row => (row.Unit ?? string.Empty) + "/s",
        var row => row.Unit,
    };

    public bool HasDetails => IsTraces ? _selectedTrace is not null : IsLogs ? _selectedLog is not null : _selectedMetric is not null;

    public string DetailsTitle => IsTraces ? _selectedTrace is { } trace ? $"{trace.Trace.Name} · {trace.Duration}" : string.Empty
        : IsLogs ? _selectedLog is { } log ? string.Join(" · ", new[] { log.Level, log.Service, log.Category }.Where(t => t.Length > 0)) : string.Empty
        : _selectedMetric is { } metric ? metric.Name + (metric.Attributes.Length > 0 ? $" ({metric.Attributes})" : string.Empty) : string.Empty;

    /// <summary>The name a log's category goes to the shell under: the class that wrote it, where no attribute says more.</summary>
    public const string CategoryAttribute = "category";

    /// <summary>The attributes of the selected span or log, for Go to Source.</summary>
    private IReadOnlyList<TelemetryValue>? Attributes => IsTraces ? _selectedSpan is { Span: var span } ? [.. span.Attributes, .. span.Events.SelectMany(e => e.Attributes)] : null
        : IsLogs && _selectedLog is { Log: var log } ? [.. log.Attributes, new TelemetryValue(CategoryAttribute, log.Category)] : null;

    /// <summary>The selected span, log or metric in words, for the details box and Copy.</summary>
    public string Details => IsTraces ? _selectedSpan is { } span ? Describe(span.Span) : string.Empty
        : IsLogs ? _selectedLog is { } log ? Describe(log.Log) : string.Empty
        : _selectedMetric is { } metric ? Describe(metric) : string.Empty;

    /// <summary>Does what the message offers, once: a second click while the app stops and starts again does nothing.</summary>
    private async Task OfferAsync()
    {
        _isOffering = true;
        OfferCommand.RaiseCanExecuteChanged();
        try
        {
            await (_actions.Offer?.Invoke() ?? Task.CompletedTask).ConfigureAwait(true);
        }
        finally
        {
            _isOffering = false;
            OfferCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The window opened: starts receiving. Runs wait for it (<see cref="EndpointAsync"/>).</summary>
    public async Task OpenAsync()
    {
        _isOpen = true;
        await EndpointAsync(CancellationToken.None).ConfigureAwait(true);
    }

    /// <summary>The window closed: stops receiving, and what was received is gone.</summary>
    public async Task CloseAsync()
    {
        _isOpen = false;
        await _starting.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_receiver is { } receiver)
            {
                Detach(receiver);
                await receiver.StopAsync(CancellationToken.None).ConfigureAwait(true);
            }

            Reset();
            SetMessage(null, null);
        }
        finally
        {
            _starting.Release();
        }
    }

    /// <summary>The address to give an app that is about to start: null while the window is closed, or when it can't receive.</summary>
    public async Task<string?> EndpointAsync(CancellationToken cancellationToken)
    {
        if (!_isOpen)
        {
            return null;
        }

        await _starting.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (_isOpen && _receiver is not { IsRunning: true })
            {
                var receiver = await _actions.Start(cancellationToken).ConfigureAwait(true);
                _receiver = receiver;
                receiver.Changed += OnChanged;
                receiver.Stopped += OnStopped;
                SetMessage(null, null);
            }

            return _isOpen ? _receiver?.Endpoint : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonRpcRemoteException or JsonRpcConnectionLostException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            SetMessage(Localizer.Format("msg.telemetry.cantReceive", "OpenTelemetry can't be received: {0}", ex.Message), null);
            return null;
        }
        finally
        {
            _starting.Release();
        }
    }

    /// <summary>Says why nothing arrives from <paramref name="service"/>, until something does; or takes that back.</summary>
    public void SetMessage(string? message, string? offer, string? service = null)
    {
        _messageService = service;
        OfferText = offer;
        Message = message;
    }

    /// <summary>Whether <paramref name="service"/> sent anything since the window opened.</summary>
    public bool HasReceivedFrom(string service) => _receiver?.Latest.Services.Contains(service, StringComparer.OrdinalIgnoreCase) == true;

    public void Dispose()
    {
        if (_receiver is { } receiver)
        {
            Detach(receiver);
        }

        _refresh.Cancel();
        _refresh.Dispose();
        _starting.Dispose();
    }

    private void OnChanged(object? sender, TelemetryChanged changed) => Ui.Post(Refresh);

    private void OnStopped(object? sender, string? error) => Ui.Post(() =>
    {
        if (sender is TelemetryReceiver receiver && receiver == _receiver)
        {
            Detach(receiver);
            Reset();
            SetMessage(Localizer.Format("msg.telemetry.ended", "The diagnostics host stopped, and what it received is gone: {0} Run the app again to receive more.", error ?? string.Empty), null);
        }
    });

    private void Detach(TelemetryReceiver receiver)
    {
        receiver.Changed -= OnChanged;
        receiver.Stopped -= OnStopped;
        _receiver = null;
    }

    private void Reset()
    {
        _selectedTrace = null;
        _selectedSpan = null;
        _selectedLog = null;
        _selectedMetric = null;
        _onlyTrace = null;
        _service = null;
        Traces.Clear();
        Spans.Clear();
        Logs.Clear();
        Metrics.Clear();
        Points = [];
        Status = string.Empty;
        while (Services.Count > 1)
        {
            Services.RemoveAt(1);
        }

        Raise(nameof(SelectedTrace), nameof(SelectedSpan), nameof(SelectedLog), nameof(SelectedMetric), nameof(SelectedService), nameof(OnlyTrace), nameof(ShowsOnlyTrace));
        RaiseContent();
        RaiseDetails();
    }

    private async Task ClearAsync()
    {
        if (_receiver is { } receiver)
        {
            await AskAsync(() => receiver.ClearAsync(CancellationToken.None)).ConfigureAwait(true);
            Reset();
        }
    }

    /// <summary>Asks for what is shown again: at once, or once the refresh under way is done.</summary>
    internal void Refresh()
    {
        _isDirty = true;
        if (!_isRefreshing)
        {
            _ = RefreshAsync();
        }
    }

    private async Task RefreshAsync()
    {
        _isRefreshing = true;
        try
        {
            while (_isDirty && _receiver is { } receiver)
            {
                _isDirty = false;
                await AskAsync(() => RefreshAsync(receiver, _refresh.Token)).ConfigureAwait(true);
            }
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    /// <summary>The receiver can end between the question and the answer: <see cref="OnStopped"/> says so then.</summary>
    private static async Task AskAsync(Func<Task> ask)
    {
        try
        {
            await ask().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonRpcRemoteException or JsonRpcConnectionLostException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private async Task RefreshAsync(TelemetryReceiver receiver, CancellationToken cancellationToken)
    {
        var latest = receiver.Latest;
        foreach (var service in latest.Services.Where(s => !Services.Contains(s)).ToList())
        {
            Services.Add(service);
        }

        if (_messageService is { } waited && HasReceivedFrom(waited))
        {
            SetMessage(null, null);
        }

        if (IsTraces)
        {
            var page = await receiver.TracesAsync(_service, _search.Trim(), _errorsOnly, 0, MaxTraces, cancellationToken).ConfigureAwait(true);
            if (receiver != _receiver)
            {
                return;
            }

            Traces.Patch(page.Traces, (row, t) => row.Trace.Id == t.Id, t => new TelemetryTraceRow(t), (row, t) => row.Update(t));
            if (_selectedTrace is { } selected)
            {
                await ShowSpansAsync(receiver, selected, cancellationToken).ConfigureAwait(true);
            }
        }
        else if (IsLogs)
        {
            var page = await receiver.LogsAsync(_service, _onlyTrace, _level == 0 ? 0 : 1 + (_level * 4), _search.Trim(), 0, MaxLogs, cancellationToken).ConfigureAwait(true);
            if (receiver != _receiver)
            {
                return;
            }

            Logs.Patch(page.Logs, (row, l) => row.Log.Id == l.Id, l => new TelemetryLogRow(l));
        }
        else
        {
            var page = await receiver.MetricsAsync(_service, _search.Trim(), cancellationToken).ConfigureAwait(true);
            if (receiver != _receiver)
            {
                return;
            }

            Metrics.Patch(page.Metrics, (row, m) => row.Metric.Id == m.Id, m => new TelemetryMetricRow(m), (row, m) => row.Update(m));
            if (_selectedMetric is { } metric)
            {
                var points = await receiver.PointsAsync(metric.Metric.Id, cancellationToken).ConfigureAwait(true);
                if (metric == _selectedMetric && points.Count > 0)
                {
                    var start = points[0].Time;
                    ChartSeconds = Math.Max(60, (points[^1].Time - start).TotalSeconds);
                    Points = [.. points.Select(p => new CounterPoint((p.Time - start).TotalSeconds, p.Value))];
                    RaiseDetails();
                }
            }
        }

        Status = Summary(latest);
        RaiseContent();
    }

    private async Task ShowSpansAsync(TelemetryReceiver receiver, TelemetryTraceRow selected, CancellationToken cancellationToken)
    {
        if (Spans.Count == selected.Trace.Spans)
        {
            return;
        }

        var trace = await receiver.TraceAsync(selected.Trace.Id, cancellationToken).ConfigureAwait(true);
        if (selected != _selectedTrace || trace.Trace is null)
        {
            return;
        }

        var span = _selectedSpan?.Span.Id;
        Spans.Reset([.. trace.Spans.Select(s => new TelemetrySpanRow(s, trace.Trace.DurationMilliseconds))]);
        // A failed span is what one opens a trace for.
        SelectedSpan = Spans.FirstOrDefault(s => s.Span.Id == span) ?? Spans.LastOrDefault(s => s.HasError) ?? Spans.FirstOrDefault();
        RaiseDetails();
    }

    private static string Summary(TelemetryChanged latest)
    {
        if (latest is { Spans: 0, Logs: 0, Metrics: 0 })
        {
            return string.Empty;
        }

        var text = Localizer.Format("msg.telemetry.summary", "Traces: {0} · spans: {1} · logs: {2} · metrics: {3}", latest.Traces, latest.Spans, latest.Logs, latest.Metrics);
        return latest.Dropped == 0 ? text : text + " · " + Localizer.Format("msg.telemetry.dropped", "older items left out: {0}", latest.Dropped);
    }

    private void ShowLogsOfTrace()
    {
        if (_selectedTrace is { } trace)
        {
            _search = string.Empty;
            _service = null;
            _level = 0;
            _onlyTrace = trace.Trace.Id;
            Raise(nameof(Search), nameof(SelectedService), nameof(Level), nameof(OnlyTrace));
            View = 1;
        }
    }

    private async Task ShowTraceOfLogAsync()
    {
        if (_selectedLog?.Log is not { Trace: { } id } log || _receiver is not { } receiver)
        {
            return;
        }

        await AskAsync(async () =>
        {
            if ((await receiver.TraceAsync(id, CancellationToken.None).ConfigureAwait(true)).Trace is not { } trace)
            {
                SetMessage(Localizer.Get("msg.telemetry.traceGone", "The log's trace isn't kept: it was left out for newer ones, or hasn't arrived."), null);
                return;
            }

            _search = string.Empty;
            _service = null;
            _errorsOnly = false;
            Raise(nameof(Search), nameof(SelectedService), nameof(ErrorsOnly));
            View = 0;
            var row = Traces.FirstOrDefault(t => t.Trace.Id == id);
            if (row is null)
            {
                row = new TelemetryTraceRow(trace);
                Traces.Insert(0, row);
            }

            SelectedTrace = row;
            Spans.Reset([.. (await receiver.TraceAsync(id, CancellationToken.None).ConfigureAwait(true)).Spans.Select(s => new TelemetrySpanRow(s, trace.DurationMilliseconds))]);
            SelectedSpan = Spans.FirstOrDefault(s => s.Span.Id == log.Span) ?? Spans.FirstOrDefault();
        }).ConfigureAwait(true);
    }

    public Task GoToSourceAsync() => Attributes is { } attributes && _actions.CanGoToSource?.Invoke(attributes) == true ? _actions.GoToSource?.Invoke(attributes) ?? Task.CompletedTask : Task.CompletedTask;

    private void RaiseContent()
    {
        Raise(nameof(HasRows), nameof(ShowsEmpty), nameof(EmptyText));
        ClearCommand.RaiseCanExecuteChanged();
    }

    private void RaiseDetails()
    {
        Raise(nameof(HasDetails), nameof(DetailsTitle), nameof(Details), nameof(ChartUnit));
        foreach (var command in new[] { GoToSourceCommand, ShowLogsCommand, ShowTraceCommand, CopyCommand, CopyHttpCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    private void Raise(params string[] names)
    {
        foreach (var name in names)
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>A span's values by name: today's names, or those of OpenTelemetry's conventions before 1.21.</summary>
    internal static string? Value(IReadOnlyList<TelemetryValue> attributes, params string[] names) =>
        names.Select(n => attributes.FirstOrDefault(a => a.Name == n)?.Value).FirstOrDefault(v => v is { Length: > 0 });

    /// <summary>The request of an incoming HTTP span as <c>.http</c> text, or null for another span.</summary>
    internal static string? HttpRequest(TelemetrySpan span)
    {
        if (span.Kind != "server" || Value(span.Attributes, "http.request.method", "http.method") is not { } method || Value(span.Attributes, "url.path", "http.target") is not { } path)
        {
            return null;
        }

        var host = Value(span.Attributes, "server.address", "net.host.name") ?? "localhost";
        var port = Value(span.Attributes, "server.port", "net.host.port") is { } p ? ":" + p : string.Empty;
        var query = Value(span.Attributes, "url.query") is { } q ? "?" + q.TrimStart('?') : string.Empty;
        return $"{method} {Value(span.Attributes, "url.scheme", "http.scheme") ?? "http"}://{host}{port}{path}{query}\n";
    }

    private static string Describe(TelemetrySpan span)
    {
        var text = new StringBuilder(span.Name).Append('\n').Append(span.Service);
        if (span.Source is { } source)
        {
            text.Append(" · ").Append(source);
        }

        text.Append(" · ").Append(span.Kind);
        if (span.OffsetMilliseconds > 0)
        {
            text.Append(" · +").Append(TimelineRow.FormatDuration(span.OffsetMilliseconds));
        }

        text.Append(" · ").Append(TimelineRow.FormatDuration(span.DurationMilliseconds));
        if (span.Error is { } error)
        {
            text.Append("\n\n").Append(error.Length > 0 ? Localizer.Format("msg.telemetry.failedWith", "Failed: {0}", error) : Localizer.Get("msg.telemetry.failedAlone", "Failed"));
        }

        Append(text, span.Attributes);
        foreach (var e in span.Events)
        {
            text.Append("\n\n+").Append(TimelineRow.FormatDuration(Math.Max(0, e.OffsetMilliseconds))).Append("  ").Append(e.Name);
            Append(text, e.Attributes, "\n  ");
        }

        return text.ToString();
    }

    private static string Describe(TelemetryLog log)
    {
        var text = new StringBuilder(log.Message);
        Append(text, log.Attributes);
        if (log.Trace is { } trace)
        {
            text.Append("\n\n").Append(Localizer.Format("msg.telemetry.inTrace", "Trace: {0}", trace));
        }

        return text.ToString();
    }

    private static string Describe(TelemetryMetricRow row)
    {
        var metric = row.Metric;
        var text = new StringBuilder(row.Value).Append('\n').Append(metric.Service).Append(" · ").Append(metric.Meter).Append(" · ").Append(metric.Kind);
        if (metric.Description is { } description)
        {
            text.Append('\n').Append(description);
        }

        if (metric is { Kind: "histogram", Measured: { } measured })
        {
            text.Append('\n').Append(Localizer.Format("msg.telemetry.measured", "Average of the last interval; measured in all: {0}", measured));
        }

        Append(text, metric.Attributes);
        return text.ToString();
    }

    private static void Append(StringBuilder text, IReadOnlyList<TelemetryValue> attributes, string separator = "\n")
    {
        if (attributes.Count > 0 && separator == "\n")
        {
            text.Append('\n');
        }

        foreach (var attribute in attributes.OrderBy(a => a.Name, StringComparer.Ordinal))
        {
            text.Append(separator).Append(attribute.Name).Append(" = ").Append(attribute.Value);
        }
    }
}
