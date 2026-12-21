using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Codalus.Platform;

namespace Codalus.Workbench.Kubernetes;

/// <summary>A port forward the Kubernetes window started: <c>localhost:LocalPort</c> to <see cref="Target"/>'s <see cref="RemotePort"/>.</summary>
public sealed record KubePortForward(string Id, string Context, string? Namespace, string Target, int LocalPort, int RemotePort)
{
    /// <summary><c>localhost:8080 → svc/web:80 (shop)</c>.</summary>
    public string Display => "localhost:" + LocalPort.ToString(CultureInfo.InvariantCulture) + " → " + Target + ":" + RemotePort.ToString(CultureInfo.InvariantCulture) + (Namespace is { Length: > 0 } ? " (" + Namespace + ")" : string.Empty);

    public string Url => "http://localhost:" + LocalPort.ToString(CultureInfo.InvariantCulture) + "/";
}

/// <summary>A port forward that ended by itself, with kubectl's last words.</summary>
public sealed class KubePortForwardEndedEventArgs(KubePortForward forward, string message) : EventArgs
{
    public KubePortForward Forward { get; } = forward;

    public string Message { get; } = message;
}

/// <summary>
/// The Kubernetes window's port forwards (M79a): one <c>kubectl port-forward</c> each, kept until the user stops it or
/// the IDE closes, ready once kubectl says <c>Forwarding from</c>. One that ends by itself (its pod went away) raises
/// <see cref="Ended"/> with kubectl's message.
/// </summary>
public sealed partial class KubePortForwards : IDisposable
{
    private readonly ConcurrentDictionary<string, Running> _running = new(StringComparer.Ordinal);
    private int _next;

    /// <summary>The forwards running, oldest first.</summary>
    public IReadOnlyList<KubePortForward> Forwards => [.. _running.Values.Select(r => r.Forward).OrderBy(f => int.Parse(f.Id, CultureInfo.InvariantCulture))];

    /// <summary>A forward started or stopped (on any thread).</summary>
    public event EventHandler? Changed;

    /// <summary>A forward that ended by itself (on any thread).</summary>
    public event EventHandler<KubePortForwardEndedEventArgs>? Ended;

    /// <summary>
    /// Starts a forward from <paramref name="localPort"/> (0: one kubectl picks) to a resource's port, and returns once
    /// kubectl listens; kubectl's message when it can't (the port is taken, the pod isn't running).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "kubectl, the user's CLI (ADR 0143)")]
    public async Task<KubePortForward> StartAsync(Kubectl kubectl, string context, KubeResource resource, int localPort, int remotePort, CancellationToken cancellationToken)
    {
        await Codalus.Rpc.ProcessEnvironment.WhenReadyAsync(cancellationToken).ConfigureAwait(false);
        var start = new ProcessStartInfo(kubectl.Tool[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in kubectl.Tool.Skip(1).Concat(kubectl.PortForwardArguments(context, resource, localPort, remotePort)))
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in kubectl.Environment)
        {
            start.Environment[name] = value;
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new KubectlException("kubectl did not start.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new KubectlException($"kubectl wasn't found ({ex.Message}). Install kubectl and make sure it is on the search path, or set '{Kubectl.ToolSetting}'.", ex);
        }

        process.StandardInput.Close();
        var id = Interlocked.Increment(ref _next).ToString(CultureInfo.InvariantCulture);
        var running = new Running(process);
        running.Read();
        int port;
        try
        {
            port = await running.Ready.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            running.Stop();
            throw;
        }

        running.Forward = new KubePortForward(id, context, resource.Namespace, resource.Kind.Resource + "/" + resource.Name, port, remotePort);
        _running[id] = running;
        Changed?.Invoke(this, EventArgs.Empty);
        running.OnExited(() =>
        {
            if (_running.TryRemove(new KeyValuePair<string, Running>(id, running)))
            {
                Ended?.Invoke(this, new KubePortForwardEndedEventArgs(running.Forward, running.LastWords()));
                Changed?.Invoke(this, EventArgs.Empty);
            }
        });
        return running.Forward;
    }


    /// <summary>Stops a forward; nothing when it already ended.</summary>
    public void Stop(string id)
    {
        if (_running.TryRemove(id, out var running))
        {
            running.Stop();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Stops every forward (the IDE is closing).</summary>
    public void Dispose()
    {
        foreach (var id in _running.Keys.ToList())
        {
            Stop(id);
        }
    }

    [GeneratedRegex(@"^Forwarding from 127\.0\.0\.1:(?<port>\d+) ->", RegexOptions.CultureInvariant)]
    private static partial Regex ForwardingFrom();

    private sealed class Running(Process process)
    {
        private readonly TaskCompletionSource<int> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Queue<string> _lines = new();

        public Task<int> Ready => _ready.Task;

        public KubePortForward Forward { get; set; } = null!;

        private Action? _exited;
        private bool _hasExited;

        /// <summary>Calls <paramref name="exited"/> once the process ends, at once when it already has.</summary>
        public void OnExited(Action exited)
        {
            lock (_lines)
            {
                if (!_hasExited)
                {
                    _exited = exited;
                    return;
                }
            }

            exited();
        }

        public void Read()
        {
            _ = ReadAsync(process.StandardOutput);
            _ = ReadAsync(process.StandardError);
            _ = WaitAsync();
        }

        private async Task ReadAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
            {
                lock (_lines)
                {
                    _lines.Enqueue(line);
                    if (_lines.Count > 8)
                    {
                        _lines.Dequeue();
                    }
                }

                if (ForwardingFrom().Match(line) is { Success: true } match)
                {
                    _ready.TrySetResult(int.Parse(match.Groups["port"].Value, CultureInfo.InvariantCulture));
                }
            }
        }

        private async Task WaitAsync()
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            // Its output is read to the end before its last words are told.
            await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
            _ready.TrySetException(new KubectlException(LastWords()));
            Action? exited;
            lock (_lines)
            {
                _hasExited = true;
                exited = _exited;
            }

            exited?.Invoke();
            process.Dispose();
        }

        public string LastWords()
        {
            lock (_lines)
            {
                var errors = _lines.Where(l => !l.StartsWith("Forwarding from", StringComparison.Ordinal) && !l.StartsWith("Handling connection", StringComparison.Ordinal)).ToList();
                var text = string.Join('\n', errors).Trim();
                return text.StartsWith("error: ", StringComparison.Ordinal) ? text["error: ".Length..] : text.Length > 0 ? text : "kubectl port-forward ended.";
            }
        }

        public void Stop()
        {
            lock (_lines)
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
