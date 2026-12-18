using System.Collections.ObjectModel;
using System.Globalization;
using Codalus.Diagnostics.Protocol;
using Codalus.LanguageServices.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Diagnostics;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>
/// An app the Requests window can follow: one run, debugged or profiled from the IDE (M73), a program <c>dotnet watch</c>
/// started, an Aspire resource, or a compose service (M73b). A compose service is reached through the diagnostic port its
/// runtime connects to (<see cref="Port"/>), the others by their process id.
/// </summary>
public sealed record RequestTarget(string Name, int ProcessId, string? Project, string Kind, string? Address, string? Port = null)
{
    public const string Debugged = "debugged";
    public const string Run = "run";
    public const string Profiled = "profiled";
    public const string Watch = "watch";
    public const string Aspire = "aspire";
    public const string Compose = "compose";

    /// <summary>What tells two targets apart across refreshes: the diagnostic port, or the process id.</summary>
    public string Key => Port ?? ProcessId.ToString(CultureInfo.InvariantCulture);

    /// <summary>"Contoso.Web (debugged, 1234)", or "web (compose service)" for a target reached through its port.</summary>
    public string Title => Port is null
        ? Localizer.Format("msg.requests.target", "{0} ({1}, {2})", Name, KindText, ProcessId.ToString(CultureInfo.CurrentCulture))
        : Localizer.Format("msg.requests.targetOnPort", "{0} ({1})", Name, KindText);

    private string KindText => Kind switch
    {
        Debugged => Localizer.Get("msg.requests.debugged", "debugged"),
        Profiled => Localizer.Get("msg.requests.profiled", "profiled"),
        Watch => Localizer.Get("msg.requests.watch", "dotnet watch"),
        Aspire => Localizer.Get("msg.requests.aspire", "Aspire resource"),
        Compose => Localizer.Get("msg.requests.compose", "compose service"),
        _ => Localizer.Get("msg.requests.run", "run"),
    };

    /// <summary>Whether <paramref name="other"/> is this app, maybe in a new process (dotnet watch restarted it, it ran again).</summary>
    public bool IsSameApp(RequestTarget other) =>
        Name == other.Name && Kind == other.Kind && string.Equals(Project, other.Project, StringComparison.Ordinal);

    /// <summary>Where the diagnostics host reaches the app.</summary>
    public DiagnosticsTarget Diagnostics => Port is { } port ? DiagnosticsTarget.Socket(port) : DiagnosticsTarget.Process(ProcessId);

    public override string ToString() => Title;
}

/// <summary>A request in the Requests window: when, what, how it ended, its commands, and its marks.</summary>
public sealed class RequestRow(AppRequest request, RequestAnalysis analysis, AspNetEndpoint? endpoint) : Codalus.Shell.Controls.ISortableRow
{
    public AppRequest Request { get; } = request;

    public RequestAnalysis Analysis { get; } = analysis;

    /// <summary>The solution's endpoint whose route matches the request (the Endpoints Explorer's), or null.</summary>
    public AspNetEndpoint? Endpoint { get; } = endpoint;

    public string Time => Request.StartedAt.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture);

    public string Method => Request.Method;

    public string Path => Request.Path + Request.Query;

    public string Route => Endpoint?.Route ?? string.Empty;

    public string Status => Request.Status?.ToString(CultureInfo.CurrentCulture) ?? "?";

    public bool IsError => Analysis.Failed || Request.Status >= 400;

    public string Duration => TimelineRow.FormatDuration(Request.DurationMilliseconds);

    public bool IsSlow => Analysis.Slow;

    /// <summary>"7 in 12 ms".</summary>
    public string Commands => Request.Commands.Count == 0
        ? string.Empty
        : Localizer.Format("msg.requests.commandsIn", "{0} in {1}", Request.Commands.Count.ToString(CultureInfo.CurrentCulture), TimelineRow.FormatDuration(Analysis.CommandMilliseconds));

    /// <summary>"N+1 (6), slow, failed".</summary>
    public string Marks
    {
        get
        {
            var marks = new List<string>();
            if (Analysis.HasRepeated)
            {
                marks.Add(Localizer.Format("msg.requests.repeatedMark", "N+1 ({0})", Analysis.RepeatedCommands.ToString(CultureInfo.CurrentCulture)));
            }

            if (Analysis.SlowCommands > 0)
            {
                marks.Add(Localizer.Format("msg.requests.slowCommandsMark", "slow commands ({0})", Analysis.SlowCommands.ToString(CultureInfo.CurrentCulture)));
            }

            if (Analysis.Slow)
            {
                marks.Add(Localizer.Get("msg.requests.slowMark", "slow"));
            }

            if (Analysis.FailedCommands > 0)
            {
                marks.Add(Localizer.Format("msg.requests.failedCommandsMark", "failed commands ({0})", Analysis.FailedCommands.ToString(CultureInfo.CurrentCulture)));
            }

            if (Request.Exceptions.Count > 0)
            {
                marks.Add(Localizer.Get("msg.requests.exceptionMark", "exception"));
            }

            return string.Join(", ", marks);
        }
    }

    public bool IsMarked => Analysis.HasRepeated || Analysis.Slow || Analysis.Failed || Analysis.SlowCommands > 0 || Analysis.FailedCommands > 0;

    public string AccessibleName => Localizer.Format("msg.requests.requestName", "{0} {1}, {2}, {3}, {4}", Method, Path, Status, Duration, Marks);

    public object? SortValue(string key) => key switch
    {
        "time" => Request.StartedAt,
        "method" => Method,
        "path" => Path,
        "route" => Route,
        "status" => Request.Status,
        "duration" => Request.DurationMilliseconds,
        "commands" => Request.Commands.Count,
        "marks" => Marks,
        _ => null,
    };
}

/// <summary>A command of the selected request: when it started in the request, how long it took, its rows and marks.</summary>
public sealed class RequestCommandRow(int number, AppCommand command, CommandMarks marks)
{
    public AppCommand Command { get; } = command;

    public CommandMarks MarksValue { get; } = marks;

    public string Number => number.ToString(CultureInfo.CurrentCulture);

    public string Offset => "+" + TimelineRow.FormatDuration(Command.OffsetMilliseconds);

    public string Duration => Command.DurationMilliseconds is { } ms ? TimelineRow.FormatDuration(ms) : Localizer.Get("msg.requests.notEnded", "not ended");

    public string Rows => RequestMarks.RowsText(Command) ?? string.Empty;

    public string Source => Command.Source;

    /// <summary>The command's text on one line.</summary>
    public string Text => string.Join(' ', Command.Text.Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));

    public bool IsRepeated => MarksValue.HasFlag(CommandMarks.Repeated);

    public bool IsSlow => MarksValue.HasFlag(CommandMarks.Slow);

    public bool IsFailed => MarksValue.HasFlag(CommandMarks.Failed);

    public string Marks
    {
        get
        {
            var marks = new List<string>();
            if (IsRepeated)
            {
                marks.Add(Localizer.Get("msg.requests.nPlusOne", "N+1"));
            }

            if (IsSlow)
            {
                marks.Add(Localizer.Get("msg.requests.slowMark", "slow"));
            }

            if (IsFailed)
            {
                marks.Add(Localizer.Get("msg.requests.failedMark", "failed"));
            }

            return string.Join(", ", marks);
        }
    }

    /// <summary>The command's full text, its parameters and its error, for the details box.</summary>
    public string Details
    {
        get
        {
            var text = new System.Text.StringBuilder(Command.Text.Trim());
            if (Command.Parameters is { Count: > 0 } parameters)
            {
                text.Append("\n\n").Append(Localizer.Get("msg.requests.parameters", "Parameters:"));
                foreach (var parameter in parameters)
                {
                    text.Append("\n  ").Append(parameter.Name).Append(" = ").Append(parameter.Value ?? Localizer.Get("msg.requests.valueNotLogged", "? (not logged: EF Core logs values with EnableSensitiveDataLogging)"));
                    if (parameter.Details is { } details)
                    {
                        text.Append(' ').Append(details);
                    }
                }
            }

            if (Command.Error is { } error)
            {
                text.Append("\n\n").Append(Localizer.Format("msg.requests.commandError", "Error: {0}", error));
            }

            return text.ToString();
        }
    }

    public string AccessibleName => Localizer.Format("msg.requests.commandName", "Command {0}, {1}, {2}, {3}", Number, Duration, Marks, Text);
}

/// <summary>
/// The Requests window (M73, Debug → Windows → Requests): each request the followed ASP.NET Core app serves, the
/// newest first, with its database commands, spans and exceptions, and its marks (N+1, slow, failed). While it's
/// open it follows the app run, debugged or profiled from the IDE (a picker when there are several); the diagnostics
/// host listens to the app only while it's open (<see cref="SetTargets"/>). Events arrive on any thread.
/// </summary>
public sealed class RequestsViewModel : ObservableObject, IDisposable
{
    public const string ToolWindowId = "diagnostics.requests";

    private readonly DiagnosticsService _service;
    private readonly Func<RequestThresholds> _thresholds;
    private readonly Func<AppRequest, AspNetEndpoint?> _endpointOf;
    private readonly List<RequestRow> _all = [];

    // The app whose requests _all holds.
    private RequestTarget? _listed;
    private RequestMonitor? _monitor;
    private RequestTarget? _target;
    private RequestRow? _selected;
    private RequestCommandRow? _selectedCommand;
    private string _filter = string.Empty;
    private bool _markedOnly;
    private string? _status;
    private int _generation;
    private bool _updating;

    public RequestsViewModel(DiagnosticsService service, Func<RequestThresholds> thresholds, Func<AppRequest, AspNetEndpoint?> endpointOf)
    {
        _service = service;
        _thresholds = thresholds;
        _endpointOf = endpointOf;
        Status = Idle;
    }

    private static string Idle => Localizer.Get("msg.requests.idle", "Run, debug or profile an ASP.NET Core app to see the requests it serves.");

    /// <summary>Copies a request as a <c>.http</c> request.</summary>
    public Func<AppRequest, Task>? CopyHttp { get; init; }

    /// <summary>Goes to the endpoint that handled a request.</summary>
    public Func<AspNetEndpoint, Task>? OpenEndpoint { get; init; }

    /// <summary>Opens a command's text in a query editor.</summary>
    public Func<string, Task>? OpenCommand { get; init; }

    public Func<string, Task>? CopyText { get; init; }

    /// <summary>When the window started listening to the app it follows (null: it doesn't listen).</summary>
    public DateTimeOffset? FollowingSince { get; private set; }

    /// <summary>The apps that can be followed; more than one shows a picker.</summary>
    public ObservableCollection<RequestTarget> Targets { get; } = [];

    public bool HasChoice => Targets.Count > 1;

    /// <summary>The app followed; choosing another follows it instead.</summary>
    public RequestTarget? Target
    {
        get => _target;
        set
        {
            // The picker clears its choice while SetTargets refills the list: that isn't the user's.
            if (!_updating && value != _target && (value is null || Targets.Contains(value)))
            {
                var other = value?.Key != _target?.Key;
                _target = value;
                OnPropertyChanged();
                if (other)
                {
                    _ = FollowAsync(value);
                }
            }
        }
    }

    public ResettableCollection<RequestRow> Rows { get; } = [];

    public ResettableCollection<RequestCommandRow> CommandRows { get; } = [];

    public ObservableCollection<AppSpan> Spans { get; } = [];

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>What the window does now: following an app (and how many requests), or why not.</summary>
    public string? Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetField(ref _filter, value ?? string.Empty))
            {
                Fill();
            }
        }
    }

    /// <summary>Lists only requests with a mark (N+1, slow, failed).</summary>
    public bool MarkedOnly
    {
        get => _markedOnly;
        set
        {
            if (SetField(ref _markedOnly, value))
            {
                Fill();
            }
        }
    }

    public RequestRow? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                ShowDetails();
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(SelectedSummary));
                OnPropertyChanged(nameof(SelectedExceptions));
                OnPropertyChanged(nameof(HasExceptions));
                OnPropertyChanged(nameof(HasEndpoint));
            }
        }
    }

    public bool HasSelection => _selected is not null;

    public bool HasEndpoint => _selected?.Endpoint is not null;

    /// <summary>"GET /orders → 200 in 25 ms, 7 commands (3 ms); handled by Program.GetOrders (/orders)".</summary>
    public string SelectedSummary => _selected is not { } row
        ? string.Empty
        : Localizer.Format("msg.requests.summary", "{0} {1} → {2} in {3}, {4} commands", row.Method, row.Path, row.Status, row.Duration, row.Request.Commands.Count.ToString(CultureInfo.CurrentCulture))
          + (row.Endpoint is { } endpoint ? Localizer.Format("msg.requests.handledBy", "; handled by {0} ({1})", endpoint.Handler, endpoint.Route) : string.Empty);

    public string SelectedExceptions => _selected is { } row ? string.Join("\n", row.Request.Exceptions) : string.Empty;

    public bool HasExceptions => _selected is { Request.Exceptions.Count: > 0 };

    public RequestCommandRow? SelectedCommand
    {
        get => _selectedCommand;
        set
        {
            if (SetField(ref _selectedCommand, value))
            {
                OnPropertyChanged(nameof(CommandDetails));
                OnPropertyChanged(nameof(HasCommand));
            }
        }
    }

    public bool HasCommand => _selectedCommand is not null;

    public string CommandDetails => _selectedCommand?.Details ?? string.Empty;

    /// <summary>The monitor followed now (tests).</summary>
    internal RequestMonitor? Monitor => _monitor;

    /// <summary>
    /// The apps that can be followed now, the newest first: the window keeps following its app while it's among them,
    /// and otherwise follows the first. An empty list (the window closed, nothing running) stops listening.
    /// </summary>
    public void SetTargets(IReadOnlyList<RequestTarget> targets)
    {
        var keep = _target is { } current ? targets.FirstOrDefault(t => t.Key == current.Key) : null;
        _updating = true;
        try
        {
            Targets.Clear();
            foreach (var target in targets)
            {
                Targets.Add(target);
            }
        }
        finally
        {
            _updating = false;
        }

        OnPropertyChanged(nameof(HasChoice));
        var next = keep ?? (targets.Count > 0 ? targets[0] : null);
        var other = next?.Key != _target?.Key;
        _target = next;
        OnPropertyChanged(nameof(Target));
        if (other)
        {
            _ = FollowAsync(next);
        }
    }

    private async Task FollowAsync(RequestTarget? target)
    {
        var generation = ++_generation;
        if (Interlocked.Exchange(ref _monitor, null) is { } old)
        {
            old.Received -= OnReceived;
            old.Stopped -= OnStopped;
            try
            {
                await old.StopAsync(CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
            {
            }
        }

        FollowingSince = null;
        if (target is null)
        {
            Status = Idle;
            return;
        }

        ListFor(target);

        if (!_service.IsAvailable)
        {
            Status = Localizer.Get("msg.profiling.theDiagnosticsHostCodalusDiaghostWas", "The diagnostics host (codalus-diaghost) was not found.");
            return;
        }

        Status = Localizer.Format("msg.requests.connecting", "Connecting to {0}…", target.Name);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var monitor = await _service.StartRequestsAsync(target.Diagnostics, timeout.Token).ConfigureAwait(true);
            if (generation != _generation)
            {
                await monitor.StopAsync(CancellationToken.None).ConfigureAwait(true);
                return;
            }

            monitor.Received += OnReceived;
            monitor.Stopped += OnStopped;
            _monitor = monitor;
            FollowingSince = DateTimeOffset.Now;
            UpdateStatus();
        }
        catch (Exception ex) when (ex is OperationCanceledException or JsonRpcRemoteException or JsonRpcConnectionLostException or InvalidOperationException or IOException)
        {
            if (generation == _generation)
            {
                Status = Localizer.Format("msg.requests.couldNotFollow", "The requests of {0} could not be followed: {1}", target.Name, ex.Message);
            }
        }
    }

    private void OnReceived(object? sender, IReadOnlyList<AppRequest> requests) => Ui.Post(() =>
    {
        if (!ReferenceEquals(sender, _monitor))
        {
            return;
        }

        var thresholds = _thresholds();
        foreach (var request in requests)
        {
            var row = new RequestRow(request, RequestMarks.Analyze(request, thresholds), _endpointOf(request));
            _all.Insert(0, row);
            if (Matches(row))
            {
                Rows.Insert(0, row);
            }
        }

        if (_all.Count > RequestMonitor.MaxRequests)
        {
            foreach (var dropped in _all.Skip(RequestMonitor.MaxRequests).ToList())
            {
                Rows.Remove(dropped);
            }

            _all.RemoveRange(RequestMonitor.MaxRequests, _all.Count - RequestMonitor.MaxRequests);
        }

        OnPropertyChanged(nameof(IsEmpty));
        UpdateStatus();
    });

    private void OnStopped(object? sender, string? error) => Ui.Post(() =>
    {
        if (!ReferenceEquals(sender, _monitor))
        {
            return;
        }

        _monitor = null;
        Status = error is null
            ? Localizer.Format("msg.requests.ended", "{0} ended.", _target?.Name ?? string.Empty)
            : Localizer.Format("msg.requests.endedWith", "Following {0} ended: {1}", _target?.Name ?? string.Empty, error);
    });

    private void UpdateStatus()
    {
        if (_monitor is { } monitor && _target is { } target)
        {
            Status = monitor.Total == 1
                ? Localizer.Format("msg.requests.followingOne", "Following {0}: 1 request", target.Title)
                : Localizer.Format("msg.requests.following", "Following {0}: {1} requests", target.Title, monitor.Total.ToString(CultureInfo.CurrentCulture));
        }
    }

    private bool Matches(RequestRow row) =>
        (!_markedOnly || row.IsMarked)
        && (_filter.Length == 0
            || row.Path.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.Method.Equals(_filter, StringComparison.OrdinalIgnoreCase)
            || row.Route.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.Status == _filter);

    private void Fill()
    {
        Rows.Reset(_all.Where(Matches));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void ShowDetails()
    {
        SelectedCommand = null;
        Spans.Clear();
        if (_selected is not { } row)
        {
            CommandRows.Reset([]);
            return;
        }

        CommandRows.Reset(row.Request.Commands.Select((c, i) => new RequestCommandRow(i + 1, c, row.Analysis.Commands[i])));
        foreach (var span in row.Request.Spans)
        {
            Spans.Add(span);
        }

        SelectedCommand = CommandRows.FirstOrDefault(c => c.IsRepeated || c.IsSlow || c.IsFailed);
    }

    /// <summary>
    /// Another app's requests aren't this one's: its list starts empty (switching from one compose service to another kept
    /// the first one's rows under the second's count, found by hand). A new process of the same app, as after dotnet watch
    /// restarts it, keeps the list.
    /// </summary>
    private void ListFor(RequestTarget target)
    {
        if (_listed is { } listed && !listed.IsSameApp(target))
        {
            _all.Clear();
            Selected = null;
            Fill();
        }

        _listed = target;
    }

    /// <summary>Follows <paramref name="target"/> through a monitor already started (tests).</summary>
    internal void Attach(RequestTarget target, RequestMonitor monitor)
    {
        _generation++;
        ListFor(target);
        Targets.Add(target);
        _target = target;
        OnPropertyChanged(nameof(Target));
        monitor.Received += OnReceived;
        monitor.Stopped += OnStopped;
        _monitor = monitor;
        FollowingSince = DateTimeOffset.Now;
        UpdateStatus();
    }

    /// <summary>Forgets the requests listed so far.</summary>
    public void Clear()
    {
        _all.Clear();
        _monitor?.Clear();
        Selected = null;
        Fill();
    }

    /// <summary>The marks again, after a threshold changed.</summary>
    public void Reanalyze()
    {
        var thresholds = _thresholds();
        var selected = _selected?.Request;
        for (var i = 0; i < _all.Count; i++)
        {
            _all[i] = new RequestRow(_all[i].Request, RequestMarks.Analyze(_all[i].Request, thresholds), _all[i].Endpoint);
        }

        Fill();
        Selected = selected is null ? null : Rows.FirstOrDefault(r => ReferenceEquals(r.Request, selected));
    }

    /// <summary>Copies the selected request as a <c>.http</c> request.</summary>
    public Task CopyAsHttpAsync() => _selected is { } row && CopyHttp is { } copy ? copy(row.Request) : Task.CompletedTask;

    /// <summary>Goes to the code of the endpoint that handled the selected request.</summary>
    public Task GoToEndpointAsync() => _selected?.Endpoint is { } endpoint && OpenEndpoint is { } open ? open(endpoint) : Task.CompletedTask;

    /// <summary>Opens the selected command's text in a query editor.</summary>
    public Task OpenCommandAsync() => _selectedCommand is { } command && OpenCommand is { } open ? open(command.Command.Text.Trim()) : Task.CompletedTask;

    /// <summary>Copies the selected request (with its commands) as text.</summary>
    public Task CopyAsync() => _selected is { } row && CopyText is { } copy ? copy(RequestMarks.Describe(row.Request, _thresholds(), commands: true)) : Task.CompletedTask;

    /// <summary>Copies the selected command's text with its parameters.</summary>
    public Task CopyCommandAsync() => _selectedCommand is { } command && CopyText is { } copy ? copy(command.Details) : Task.CompletedTask;

    /// <summary>The newest requests (optionally to paths containing <paramref name="path"/>), as text: what the agents' tool gives.</summary>
    public string Describe(int count, bool commands, string? path = null)
    {
        var thresholds = _thresholds();
        return string.Concat(_all
            .Where(r => path is null || r.Path.Contains(path, StringComparison.OrdinalIgnoreCase))
            .Take(count)
            .Select(r => RequestMarks.Describe(r.Request, thresholds, commands)));
    }

    public void Dispose()
    {
        _generation++;
        if (Interlocked.Exchange(ref _monitor, null) is { } monitor)
        {
            _ = monitor.StopAsync(CancellationToken.None);
        }
    }
}
