using System.Diagnostics.Tracing;
using System.Globalization;
using Codalus.Diagnostics.Host.Requests;
using Codalus.Diagnostics.Protocol;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;

namespace Codalus.Diagnostics.Host.Sessions;

/// <summary>
/// A live requests session (M73, ADR 0137): ASP.NET Core's hosting events, EF Core's and SqlClient's command events
/// and every ActivitySource's stops through the runtime's DiagnosticSource bridge, plus EF Core's command log
/// messages (their parameters) through <c>Microsoft-Extensions-Logging</c>, read as they arrive and put together into
/// requests (<see cref="RequestCollector"/>), which go to the shell a few times a second. Nothing is added to the app:
/// the bridge and the logging EventSource are the runtime's and the host's own. It ends when the process exits.
/// </summary>
internal sealed class RequestSession : IAsyncDisposable
{
    public const string LoggingProvider = "Microsoft-Extensions-Logging";

    /// <summary>EF Core's <c>RelationalEventId.CommandExecuted</c>, whose message lists the command's parameters.</summary>
    public const int CommandExecutedEventId = 20101;

    private static readonly TimeSpan s_flushInterval = TimeSpan.FromMilliseconds(200);

    private readonly RequestsStartParams _parameters;
    private readonly Func<RequestsUpdate, Task> _publish;
    private readonly Func<string?, Task> _ended;
    private readonly RequestCollector _collector = new();
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private EventPipeSession? _session;
    private PortConnections.Lease? _lease;
    private Task _processing = Task.CompletedTask;
    private Task _flushing = Task.CompletedTask;

    public RequestSession(RequestsStartParams parameters, Func<RequestsUpdate, Task> publish, Func<string?, Task> ended)
    {
        _parameters = parameters;
        _publish = publish;
        _ended = ended;
    }

    public string Id => _parameters.Session;

    private DiagnosticsTarget Target => DiagnosticsTarget.Of(_parameters.ProcessId, _parameters.DiagnosticPort);

    /// <summary>
    /// ASP.NET Core's hosting EventSource, whose counters (once a second, the Diagnostic Tools window's interval) keep
    /// the stream moving: the runtime writes a session's events every 100 ms, but a reader (TraceEvent) hands them out
    /// in time order only once a later event has come from some thread (or at a sequence point, every 10 MB), so a
    /// quiet app's last request would wait for its next one. The counters' values aren't read.
    /// </summary>
    public const string HostingProvider = "Microsoft.AspNetCore.Hosting";

    internal static IReadOnlyList<EventPipeProvider> Providers() =>
    [
        new EventPipeProvider(HostingProvider, EventLevel.Critical, 0, new Dictionary<string, string> { ["EventCounterIntervalSec"] = "1" }),
        new EventPipeProvider(DiagnosticsPort.DiagnosticSourceProvider, EventLevel.Verbose, 0x2 /* Events */ | 0x800 /* IgnoreShortCutKeywords */, new Dictionary<string, string> { ["FilterAndPayloadSpecs"] = RequestCollector.Specs }),
        new EventPipeProvider(LoggingProvider, EventLevel.Informational, 0x4 /* FormattedMessage */, new Dictionary<string, string> { ["FilterSpecs"] = "Microsoft.EntityFrameworkCore.Database.Command:Information" }),
    ];

    public async Task<string> StartAsync(CancellationToken cancellationToken)
    {
        var target = Target;
        var name = DiagnosticsPort.NameOf(target);
        (_session, _lease) = await DiagnosticsPort.StartSessionAsync(target, Providers(), rundown: false, stacks: false, bufferMegabytes: 64, slowStart: false, cancellationToken).ConfigureAwait(false);
        var session = _session;
        _processing = Task.Run(() => ProcessAsync(session), CancellationToken.None);
        _flushing = Task.Run(FlushLoopAsync, CancellationToken.None);
        return name;
    }

    private async Task ProcessAsync(EventPipeSession session)
    {
        string? error = null;
        try
        {
            using var source = new EventPipeEventSource(session.EventStream);
            source.Dynamic.All += OnEvent;
            source.Process();
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or InvalidOperationException or ObjectDisposedException or FormatException)
        {
            // A process that exits (or is killed) cuts the stream short: the session's normal end. The stream can end a
            // moment before the process is gone (Linux), so it is given a little time (as CounterSession).
            if (!_stop.IsCancellationRequested && ex is not EndOfStreamException && await StillAliveAsync().ConfigureAwait(false))
            {
                error = ex.Message;
            }
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        if (_lease is { } lease)
        {
            await lease.DisposeAsync().ConfigureAwait(false);
        }

        try
        {
            await _flushing.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        await FlushAsync(all: true).ConfigureAwait(false);
        await _ended(error).ConfigureAwait(false);
    }

    private async Task<bool> StillAliveAsync()
    {
        for (var i = 0; i < 20; i++)
        {
            if (!DiagnosticsPort.IsAlive(Target))
            {
                return false;
            }

            await Task.Delay(100).ConfigureAwait(false);
        }

        return true;
    }

    private void OnEvent(TraceEvent data)
    {
        RequestEvent? e = null;
        if (data.ProviderName == DiagnosticsPort.DiagnosticSourceProvider)
        {
            if (data.EventName is "Event" or "Activity/Stop")
            {
                var source = data.PayloadByName("SourceName") as string ?? string.Empty;
                var name = data.EventName == "Event" ? data.PayloadByName("EventName") as string ?? string.Empty : RequestCollector.ActivityStop;
                e = new RequestEvent(source, name, Arguments(data), data.TimeStamp.ToUniversalTime(), data.ThreadID);
            }
        }
        else if (data.ProviderName == LoggingProvider && data.EventName == "FormattedMessage"
                 && Convert.ToInt32(data.PayloadByName("EventId"), CultureInfo.InvariantCulture) == CommandExecutedEventId
                 && data.PayloadByName("FormattedMessage") is string message)
        {
            e = new RequestEvent(RequestCollector.Log, "CommandExecuted", new Dictionary<string, string> { ["Message"] = message }, data.TimeStamp.ToUniversalTime(), data.ThreadID);
        }

        if (e is not null)
        {
            lock (_gate)
            {
                _collector.Add(e, Environment.TickCount64);
            }
        }
    }

    /// <summary>DiagnosticSource's <c>Arguments</c>: a list of key/value pairs.</summary>
    private static Dictionary<string, string> Arguments(TraceEvent e)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (e.PayloadByName("Arguments") is System.Collections.IEnumerable list)
        {
            foreach (var item in list)
            {
                if (item is IDictionary<string, object> pair && pair.TryGetValue("Key", out var key) && key is string k)
                {
                    result[k] = pair.TryGetValue("Value", out var value) ? value?.ToString() ?? string.Empty : string.Empty;
                }
            }
        }

        return result;
    }

    private async Task FlushLoopAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(s_flushInterval, token).ConfigureAwait(false);
            await FlushAsync(all: false).ConfigureAwait(false);
        }
    }

    private async Task FlushAsync(bool all)
    {
        IReadOnlyList<AppRequest> requests;
        lock (_gate)
        {
            requests = _collector.Drain(Environment.TickCount64, all);
        }

        if (requests.Count == 0)
        {
            return;
        }

        try
        {
            await _publish(new RequestsUpdate(Id, requests)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or Codalus.Rpc.JsonRpcConnectionLostException)
        {
            // The shell has gone.
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_session is { } session && !_processing.IsCompleted)
        {
            try
            {
                await session.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ServerNotAvailableException or IOException or EndOfStreamException or ServerErrorException or UnsupportedCommandException or TimeoutException)
            {
                // The process has exited: its stream has ended too.
            }
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _processing.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }

        _session?.Dispose();
        if (_lease is { } lease)
        {
            await lease.DisposeAsync().ConfigureAwait(false);
        }

        if (_processing.IsCompleted)
        {
            _stop.Dispose();
        }
    }
}
