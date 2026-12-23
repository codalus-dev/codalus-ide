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

    /// <summary>cloudflared's command line (<see cref="Cloudflared.ToolSetting"/>), asked at each start.</summary>
    public Func<string?> Tool { get; set; } = () => null;

    /// <summary>Variables for the tool (tests point the stand-in's script elsewhere).</summary>
    public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

    /// <summary>How long the service may take to give an address and connect.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The tunnels open, oldest first.</summary>
    public IReadOnlyList<OpenTunnel> Open => [.. _running.Values.Select(r => r.Tunnel).OrderBy(t => int.Parse(t.Id, CultureInfo.InvariantCulture))];

    /// <summary>A tunnel opened or closed.</summary>
    public event EventHandler? Changed;

    /// <summary>A tunnel that ended by itself.</summary>
    public event EventHandler<TunnelEndedEventArgs>? Ended;

    /// <summary>A line of the tool's log, for the output channel.</summary>
    public event EventHandler<string>? Log;

    /// <summary>The public address of a local page behind an open tunnel, or null.</summary>
    public Uri? PublicUrl(Uri page) => Open.Select(t => t.Map(page)).FirstOrDefault(u => u is not null);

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

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "cloudflared, the user's CLI (ADR 0148)")]
    private async Task<OpenTunnel> StartAsync(TunnelDefinition definition, string name, Uri local, string? project, CancellationToken cancellationToken)
    {
        await Codalus.Rpc.ProcessEnvironment.WhenReadyAsync(cancellationToken).ConfigureAwait(false);
        var generation = Volatile.Read(ref _generation);
        var tool = Debugging.CommandLine.Split(Tool() ?? string.Empty) is { Count: > 0 } set ? set : ["cloudflared"];
        var config = Path.Combine(Path.GetTempPath(), "codalus-tunnel-" + Guid.NewGuid().ToString("N") + ".yml");
        await File.WriteAllTextAsync(config, string.Empty, cancellationToken).ConfigureAwait(false);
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
        foreach (var argument in tool.Skip(1).Concat(Cloudflared.Arguments(local, definition.Emails, config)))
        {
            start.ArgumentList.Add(argument);
        }

        // cloudflared reads its options from these too: a token or an address of the user's own tunnel would win here.
        foreach (var inherited in start.Environment.Keys.Where(k => k.StartsWith("TUNNEL_", StringComparison.OrdinalIgnoreCase)).ToList())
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
            process = Process.Start(start) ?? throw new TunnelException(Localizer.Get("msg.tunnels.toolDidNotStart", "cloudflared didn't start."));
        }
        catch (Exception ex)
        {
            Delete(config);
            if (ex is System.ComponentModel.Win32Exception)
            {
                throw new TunnelException(
                    Localizer.Format("msg.tunnels.toolNotFound", "cloudflared, Cloudflare's tunnel tool, wasn't found ({0}). Install it, or set '{1}'.", start.FileName, Cloudflared.ToolSetting), ex) { ToolMissing = true };
            }

            throw;
        }

        process.StandardInput.Close();
        var running = new Running(process, () => Delete(config), line => Log?.Invoke(this, line));
        running.Read();
        Uri address;
        try
        {
            address = await running.Ready.WaitAsync(Timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            running.Stop();
            throw new TunnelException(Localizer.Format("msg.tunnels.timedOut", "Cloudflare didn't connect the tunnel in {0} seconds. {1}", Timeout.TotalSeconds.ToString("0", CultureInfo.CurrentCulture), running.LastWords()).TrimEnd());
        }
        catch (Exception)
        {
            running.Stop();
            throw;
        }

        var id = Interlocked.Increment(ref _next).ToString(CultureInfo.InvariantCulture);
        running.Tunnel = new OpenTunnel(id, definition, name, local, address) { Project = project };
        _running[id] = running;
        if (_disposed || generation != Volatile.Read(ref _generation))
        {
            // Everything was closed (the solution, the IDE) while it connected: it must not outlive that.
            Close(id);
            throw new OperationCanceledException();
        }

        Changed?.Invoke(this, EventArgs.Empty);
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

    private sealed class Running(Process process, Action cleanUp, Action<string> log)
    {
        private readonly TaskCompletionSource<Uri> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private readonly Queue<string> _errors = new();
        private Uri? _address;
        private string? _last;
        private Action? _exited;
        private bool _hasExited;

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
                var (message, isError) = Cloudflared.Read(line);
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
                        _errors.Enqueue(message);
                        if (_errors.Count > 4)
                        {
                            _errors.Dequeue();
                        }
                    }
                    else
                    {
                        _address ??= Cloudflared.PublicUrl(message);
                        if (Cloudflared.IsConnected(message))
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
            Action? exited;
            lock (_gate)
            {
                _hasExited = true;
                exited = _exited;
            }

            _ready.TrySetException(new TunnelException(LastWords()));
            _ = _ready.Task.Exception; // observed: nobody waits any more after a cancel
            exited?.Invoke();
            process.Dispose();
        }

        /// <summary>Its last errors, or its last line, or that it ended.</summary>
        public string LastWords()
        {
            lock (_gate)
            {
                return _errors.Count > 0 ? string.Join('\n', _errors) : _last ?? Localizer.Get("msg.tunnels.toolEnded", "cloudflared ended without saying why.");
            }
        }

        public void Stop()
        {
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
