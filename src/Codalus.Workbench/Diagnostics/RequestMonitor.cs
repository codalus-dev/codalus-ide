using Codalus.Diagnostics.Protocol;

namespace Codalus.Workbench.Diagnostics;

/// <summary>
/// A live requests session on an ASP.NET Core app (M73, ADR 0137): the latest <see cref="MaxRequests"/> requests it
/// served, the newest first, as the diagnostics host puts them together. Events arrive on any thread.
/// </summary>
public sealed class RequestMonitor
{
    /// <summary>The requests kept; older ones drop off.</summary>
    public const int MaxRequests = 1000;

    private readonly DiagnosticsService _service;
    private readonly List<AppRequest> _requests = [];
    private readonly TaskCompletionSource<string?> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _total;

    internal RequestMonitor(DiagnosticsService service, string id, DiagnosticsTarget target)
    {
        _service = service;
        Id = id;
        Target = target;
    }

    public string Id { get; }

    public DiagnosticsTarget Target { get; }

    public string ProcessName { get; internal set; } = string.Empty;

    public bool IsRunning => !_ended.Task.IsCompleted;

    /// <summary>Completes when the session ends, with an error message or null.</summary>
    public Task<string?> Ended => _ended.Task;

    /// <summary>Requests that ended (on a background thread), the oldest first.</summary>
    public event EventHandler<IReadOnlyList<AppRequest>>? Received;

    /// <summary>The session ended: the app exited, it was stopped, or the host stopped (with a message).</summary>
    public event EventHandler<string?>? Stopped;

    /// <summary>The requests kept, the newest first.</summary>
    public IReadOnlyList<AppRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. Enumerable.Reverse(_requests)];
            }
        }
    }

    /// <summary>Every request seen since the session started, including those that dropped off.</summary>
    public int Total => Volatile.Read(ref _total);

    /// <summary>Forgets the requests kept so far.</summary>
    public void Clear()
    {
        lock (_requests)
        {
            _requests.Clear();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => _service.StopRequestsAsync(this, cancellationToken);

    internal void OnRequests(IReadOnlyList<AppRequest> requests)
    {
        lock (_requests)
        {
            _requests.AddRange(requests);
            if (_requests.Count > MaxRequests)
            {
                _requests.RemoveRange(0, _requests.Count - MaxRequests);
            }
        }

        Interlocked.Add(ref _total, requests.Count);
        Received?.Invoke(this, requests);
    }

    internal void OnEnded(string? error)
    {
        if (_ended.TrySetResult(error))
        {
            Stopped?.Invoke(this, error);
        }
    }
}
