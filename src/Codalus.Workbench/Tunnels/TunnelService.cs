using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Codalus.Platform;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Tunnels;

/// <summary>
/// The tunnels that are open (M102, ADR 0148): one process of the user's own tool each, kept between runs so that its
/// address stays, until the user stops it, the solution closes or the IDE exits. One that ends by itself raises
/// <see cref="Ended"/>. Events come on any thread.
/// </summary>
public sealed class TunnelService : IDisposable
{
    private readonly ConcurrentDictionary<string, Running> _running = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _opening = new(1, 1);
    private int _next;
    private int _generation;
    private volatile bool _disposed;

    /// <summary>A provider's command line (<see cref="TunnelProvider.ToolSetting"/>), asked at each start; empty: its tool on the search path.</summary>
    public Func<TunnelProvider, string?> Tool { get; set; } = _ => null;

    /// <summary>Variables for the tool (tests point the stand-in's script elsewhere).</summary>
    public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

    /// <summary>How long the service may take to give an address and connect.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Whether a new name is in DNS: yes, not yet, or unknown (null).</summary>
    public Func<string, CancellationToken, Task<bool?>> Resolves { get; set; } = PublicDns.ResolvesAsync;

    /// <summary>
    /// How long after the connection the name is first asked for: a new one takes 2 to 3 seconds at best, and the resolver
    /// remembers for a minute that it didn't exist.
    /// </summary>
    public TimeSpan FirstLook { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>The time between two looks.</summary>
    public TimeSpan LookAgain { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a name may take before <see cref="Delayed"/> says it's late.</summary>
    public TimeSpan Grace { get; set; } = TimeSpan.FromSeconds(12);

    /// <summary>The tunnels open, oldest first.</summary>
    public IReadOnlyList<OpenTunnel> Open => [.. _running.Values.Select(r => r.Tunnel).OrderBy(t => int.Parse(t.Id, CultureInfo.InvariantCulture))];

    /// <summary>A tunnel opened or closed.</summary>
    public event EventHandler? Changed;

    /// <summary>A tunnel that ended by itself.</summary>
    public event EventHandler<TunnelEndedEventArgs>? Ended;

    /// <summary>A tunnel is connected, but its name isn't in DNS after <see cref="Grace"/>: nobody can open it yet.</summary>
    public event EventHandler<OpenTunnel>? Delayed;

    /// <summary>The name of a tunnel that was <see cref="Delayed"/> is in DNS now.</summary>
    public event EventHandler<OpenTunnel>? Published;

    /// <summary>A line of the tool's log, for the output channel.</summary>
    public event EventHandler<string>? Log;

    /// <summary>The public address of a local page behind an open tunnel, or null.</summary>
    public Uri? PublicUrl(Uri page) => Open.Select(t => t.Map(page)).FirstOrDefault(u => u is not null);

    /// <summary>Whether an open tunnel's public address can be opened: its name is in DNS, or can't be checked.</summary>
    public bool IsPublished(string id) => _running.TryGetValue(id, out var running) && running.IsPublished;

    /// <summary>Waits until a tunnel's address can be opened (true), or it is late, or the tunnel closed (false).</summary>
    public async Task<bool> WhenPublishedAsync(string id)
    {
        if (!_running.TryGetValue(id, out var running))
        {
            return false;
        }

        await running.Settled.ConfigureAwait(false);
        return running.IsPublished;
    }

    /// <summary>Looks for a new tunnel's name in DNS until it's there or the tunnel closes.</summary>
    private async Task WatchNameAsync(Running running)
    {
        var clock = Stopwatch.StartNew();
        var (late, answered, failures) = (false, false, 0);
        await running.WaitOrClosedAsync(FirstLook).ConfigureAwait(false);
        while (!running.IsClosed)
        {
            var resolves = await Resolves(running.Tunnel.Public.Host, CancellationToken.None).ConfigureAwait(false);
            answered |= resolves is not null;
            if (resolves is true || (!answered && ++failures == 3))
            {
                Publish(); // after three failures DNS can't be asked here: the address is taken as working, as the service says
                return;
            }

            if (answered && !late && clock.Elapsed >= Grace && !running.IsClosed)
            {
                late = true;
                running.Settle();
                Delayed?.Invoke(this, running.Tunnel);
            }

            await running.WaitOrClosedAsync(LookAgain).ConfigureAwait(false);
        }

        void Publish()
        {
            if (!running.Publish())
            {
                return;
            }

            Changed?.Invoke(this, EventArgs.Empty);
            if (late)
            {
                Published?.Invoke(this, running.Tunnel);
            }
        }
    }

    /// <summary>
    /// The tunnel to <paramref name="local"/> with <paramref name="definition"/>'s access: the one that's open, or a new
    /// one, once it's connected. One open to the same address with another definition is closed first, so an address never
    /// stays reachable under the access the user moved away from.
    /// </summary>
    public async Task<OpenTunnel> OpenAsync(TunnelDefinition definition, string name, Uri local, string? project, CancellationToken cancellationToken)
    {
        await _opening.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var open in Open.Where(t => t.Local == local))
            {
                if (SameAccess(open.Definition, definition))
                {
                    return open;
                }

                Close(open.Id);
            }

            // The program moved to another port: what its old tunnel leads to may be anything's by now.
            foreach (var moved in Open.Where(t => project is not null && t.Project == project))
            {
                Close(moved.Id);
            }

            return await StartAsync(definition, name, local, project, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _opening.Release();
        }
    }

    private static bool SameAccess(TunnelDefinition a, TunnelDefinition b) =>
        a.Name == b.Name && a.Provider == b.Provider && a.Emails.SequenceEqual(b.Emails, StringComparer.OrdinalIgnoreCase);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "cloudflared or ngrok, the user's CLI (ADR 0148)")]
    private async Task<OpenTunnel> StartAsync(TunnelDefinition definition, string name, Uri local, string? project, CancellationToken cancellationToken)
    {
        await Codalus.Rpc.ProcessEnvironment.WhenReadyAsync(cancellationToken).ConfigureAwait(false);
        var provider = TunnelProvider.Find(definition.Provider) ?? throw new InvalidOperationException($"No tunnel provider '{definition.Provider}'.");
        var generation = Volatile.Read(ref _generation);
        var tool = Debugging.CommandLine.Split(Tool(provider) ?? string.Empty) is { Count: > 0 } set ? set : [provider.Tool];
        var config = Path.Combine(Path.GetTempPath(), "codalus-tunnel-" + Guid.NewGuid().ToString("N") + ".yml");
        await File.WriteAllTextAsync(config, provider.FileContent(definition.Emails), cancellationToken).ConfigureAwait(false);
        var start = new ProcessStartInfo(tool[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in tool.Skip(1).Concat(provider.Arguments(local, definition.Emails, config)))
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var inherited in start.Environment.Keys.Where(k => provider.OverridingVariables is { } prefix && k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(inherited);
        }

        foreach (var (variable, value) in Environment)
        {
            start.Environment[variable] = value;
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new TunnelException(Localizer.Format("msg.tunnels.toolDidNotStart", "{0} didn't start.", provider.Tool));
        }
        catch (Exception ex)
        {
            Delete(config);
            if (ex is System.ComponentModel.Win32Exception)
            {
                throw new TunnelException(
                    Localizer.Format("msg.tunnels.toolNotFound", "{0}, the tool for tunnels through {1}, wasn't found ({2}). Install it, or set '{3}'.", provider.Tool, provider.Name, start.FileName, provider.ToolSetting), ex) { ToolMissing = true };
            }

            throw;
        }

        process.StandardInput.Close();
        var running = new Running(process, provider, () => Delete(config), line => Log?.Invoke(this, line));
        running.Read();
        Uri address;
        try
        {
            address = await running.Ready.WaitAsync(Timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            running.Stop();
            throw new TunnelException(Localizer.Format("msg.tunnels.timedOut", "{0} didn't connect the tunnel in {1} seconds. {2}", provider.Name, Timeout.TotalSeconds.ToString("0", CultureInfo.CurrentCulture), running.LastWords()).TrimEnd());
        }
        catch (Exception)
        {
            running.Stop();
            throw;
        }

        var id = Interlocked.Increment(ref _next).ToString(CultureInfo.InvariantCulture);
        running.Tunnel = new OpenTunnel(id, definition, name, local, address) { Project = project };
        if (!provider.PublishesNames)
        {
            running.Publish();
        }

        _running[id] = running;
        if (_disposed || generation != Volatile.Read(ref _generation))
        {
            // Everything was closed (the solution, the IDE) while it connected: it must not outlive that.
            Close(id);
            throw new OperationCanceledException();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        if (provider.PublishesNames)
        {
            _ = WatchNameAsync(running);
        }

        running.OnExited(() =>
        {
            if (_running.TryRemove(new KeyValuePair<string, Running>(id, running)))
            {
                Ended?.Invoke(this, new TunnelEndedEventArgs(running.Tunnel, running.LastWords()));
                Changed?.Invoke(this, EventArgs.Empty);
            }
        });
        return running.Tunnel;
    }

    /// <summary>Closes a tunnel; nothing when it already ended.</summary>
    public void Close(string id)
    {
        if (_running.TryRemove(id, out var running))
        {
            running.Stop();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Closes every tunnel, and any that is still connecting.</summary>
    public void CloseAll()
    {
        Interlocked.Increment(ref _generation);
        foreach (var id in _running.Keys.ToList())
        {
            Close(id);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        CloseAll();
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class Running(Process process, TunnelProvider provider, Action cleanUp, Action<string> log)
    {
        private readonly TaskCompletionSource<Uri> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private readonly Queue<(string Message, int Weight)> _errors = new();
        private Uri? _address;
        private string? _last;
        private Action? _exited;
        private bool _hasExited;
        private volatile bool _isPublished;

        /// <summary>The public name can be opened.</summary>
        public bool IsPublished => _isPublished;

        /// <summary>Completes once it's known whether the name was published in time, or the tunnel closed.</summary>
        public Task Settled => _settled.Task;

        /// <summary>The tunnel closed or ended.</summary>
        public bool IsClosed => _closed.Task.IsCompleted;

        /// <summary>Waits a while, or until the tunnel closes.</summary>
        public async Task WaitOrClosedAsync(TimeSpan time)
        {
            try
            {
                await _closed.Task.WaitAsync(time).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
        }

        public void Settle() => _settled.TrySetResult();

        /// <summary>The name is in DNS; false when the tunnel closed meanwhile.</summary>
        public bool Publish()
        {
            lock (_gate)
            {
                if (_closed.Task.IsCompleted)
                {
                    return false;
                }

                _isPublished = true;
            }

            Settle();
            return true;
        }

        private void MarkClosed()
        {
            lock (_gate)
            {
                _isPublished = false;
                _closed.TrySetResult();
            }

            Settle();
        }

        public Task<Uri> Ready => _ready.Task;

        public OpenTunnel Tunnel { get; set; } = null!;

        /// <summary>Calls <paramref name="exited"/> once the process ends, at once when it already has.</summary>
        public void OnExited(Action exited)
        {
            lock (_gate)
            {
                if (!_hasExited)
                {
                    _exited = exited;
                    return;
                }
            }

            exited();
        }

        public void Read() => _ = WaitAsync(ReadAsync(process.StandardOutput), ReadAsync(process.StandardError));

        private async Task ReadAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
            {
                var read = provider.Read(line);
                var (message, isError, address, isConnected) = read;
                if (message.Trim().Length == 0)
                {
                    continue;
                }

                log(message);
                Uri? ready = null;
                lock (_gate)
                {
                    _last = message;
                    if (isError)
                    {
                        _errors.Enqueue((message, read.Weight));
                        if (_errors.Count > 200)
                        {
                            _errors.Dequeue();
                        }
                    }
                    else
                    {
                        _address ??= address;
                        if (isConnected)
                        {
                            ready = _address;
                            _errors.Clear(); // what a retry got over isn't why it ends later
                        }
                    }
                }

                if (ready is not null)
                {
                    _ready.TrySetResult(ready);
                }
            }
        }

        private async Task WaitAsync(params Task[] readers)
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            // Its output is read to the end before its last words are told; a child that kept the pipe open doesn't hold it.
            await Task.WhenAny(Task.WhenAll(readers), Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None)).ConfigureAwait(false);
            cleanUp();
            MarkClosed();
            Action? exited;
            lock (_gate)
            {
                _hasExited = true;
                exited = _exited;
            }

            _ready.TrySetException(new TunnelException(LastWords()) { ToolOutdated = provider.IsOutdated(AllErrors()) });
            _ = _ready.Task.Exception; // observed: nobody waits any more after a cancel
            exited?.Invoke();
            process.Dispose();
        }

        private string AllErrors()
        {
            lock (_gate)
            {
                return string.Join('\n', _errors.Select(e => e.Message));
            }
        }

        /// <summary>Its last errors, or its last line, or that it ended.</summary>
        public string LastWords()
        {
            lock (_gate)
            {
                if (_errors.Count > 0)
                {
                    var surest = _errors.Max(e => e.Weight);
                    return provider.Explain(string.Join('\n', _errors.Where(e => e.Weight == surest).Select(e => e.Message).TakeLast(4).Distinct()), AllErrors());
                }

                return _last ?? Localizer.Format("msg.tunnels.toolEnded", "{0} ended without saying why.", provider.Tool);
            }
        }

        public void Stop()
        {
            MarkClosed();
            lock (_gate)
            {
                _exited = null;
                if (_hasExited)
                {
                    return;
                }
            }

            try
            {
                if (!process.HasExited)
                {
                    ProcessTree.Kill(process);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
    }
}
