using System.Diagnostics;
using StackFrame = Codalus.Debugging.StackFrame;
using System.Globalization;
using System.Text.Json;
using Codalus.Debugging;
using Codalus.Debugging.Host.Mono;

namespace Codalus.GDScript.Host.Debugging;

/// <summary>
/// The GDScript debugger (M77a, ADR 0141): DAP on one side, Godot's remote debugger protocol on the other
/// (<c>core/debugger/remote_debugger.cpp</c>, MIT). The game connects to <see cref="GodotDebugPeer"/>; it stops at
/// a breakpoint, a step's end, a script error or a pause by sending <c>debug_enter</c>, and answers the commands a
/// stopped thread reads (<c>get_stack_dump</c>, <c>get_stack_frame_vars</c>, <c>evaluate</c>, the scene debugger's
/// <c>scene:inspect_object</c>) until it's told to go on (<c>continue</c>, <c>step</c>, <c>next</c>, <c>out</c>).
/// Breakpoints are lines of <c>res://</c> scripts, set as the game runs (<c>breakpoint</c>) and before it starts
/// (<c>--breakpoints</c>, so one in <c>_ready</c> stops). Conditions, hit counts and log messages are the IDE's: this
/// adapter stops at every hit. Handles (frames, variable references) live until the game goes on.
/// </summary>
internal sealed class GodotDebugSession : IDisposable, IGodotGame
{
    /// <summary>Godot's main thread's id (<c>Thread::MAIN_ID</c>): commands outside a stop go to it.</summary>
    private const ulong MainThread = 1;

    /// <summary>How long the game has to answer a stopped thread's command.</summary>
    private static readonly TimeSpan s_answerTimeout = TimeSpan.FromSeconds(15);

    private static readonly StringComparer s_paths = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    private static readonly JsonElement s_empty = JsonElement.Parse("{}");

    private readonly DapServer _dap;
    private readonly GodotDebugPeer _peer;
    private readonly TextWriter _log;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _query = new(1, 1);
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Each script's breakpoint lines as the IDE wants them, by <c>res://</c> path.</summary>
    private readonly Dictionary<string, SortedSet<int>> _wanted = new(StringComparer.Ordinal);

    /// <summary>Each script's breakpoint lines as the game has them.</summary>
    private readonly Dictionary<string, SortedSet<int>> _sent = new(StringComparer.Ordinal);

    /// <summary>The breakpoints' ids this adapter gave out, by script and line.</summary>
    private readonly Dictionary<(string Path, int Line), int> _breakpointIds = [];

    /// <summary>The game's threads (its own ids) by the ids DAP sees: the main thread is 1, others are numbered as seen.</summary>
    private readonly Dictionary<ulong, int> _threadIds = new() { [MainThread] = 1 };

    private readonly Dictionary<int, (ulong Thread, int Level)> _frames = [];
    private readonly Dictionary<int, Func<Task<IReadOnlyList<Variable>>>> _children = [];
    private readonly Dictionary<int, Task<FrameVariables>> _frameVariables = [];

    /// <summary>What the game answers next, while a command waits for it.</summary>
    private Func<GodotMessage, bool>? _collect;
    private TaskCompletionSource? _answered;

    private GodotDebugArguments? _arguments;
    private Process? _game;

    /// <summary>The Live Visual Tree's agent (M77b), once the game and the IDE's live session are both there.</summary>
    private GodotLiveAgent? _live;

    /// <summary>The launched game's output, read to its end: its exit is reported after it.</summary>
    private Task _output = Task.CompletedTask;
    private bool _configured;
    private Stop? _stop;
    private Stop? _pendingStop;

    /// <summary>The command that made the game go on (<c>step</c>, <c>next</c>, <c>out</c>, <c>break</c>), for the next stop's reason.</summary>
    private string? _lastCommand;

    /// <summary>Break All's stop outside GDScript was stepped on to the next line of GDScript (<see cref="StepToScript"/>).</summary>
    private bool _pauseStepped;
    private int _nextHandle = 1000;
    private int _nextBreakpoint = 1;
    private int _ending;

    /// <summary>A thread the game stopped: its id, and the script error it stopped at (empty for none, and whenever it can go on).</summary>
    private sealed record Stop(ulong Thread, string Error, bool CanContinue);

    /// <summary>A frame's variables as <c>get_stack_frame_vars</c> sends them: locals, the script's members (with <c>self</c>), globals.</summary>
    private sealed record FrameVariables(IReadOnlyList<StackVariable> Locals, IReadOnlyList<StackVariable> Members, IReadOnlyList<StackVariable> Globals)
    {
        public ulong? Self => Members.FirstOrDefault(m => m.Name == "self")?.Value is GodotObjectId { Id: > 0 } self ? self.Id : null;
    }

    /// <summary>One variable of a frame (<c>DebuggerMarshalls::ScriptStackVariable</c>): its name, value and type's name.</summary>
    private sealed record StackVariable(string Name, object? Value, string? TypeHint);

    public GodotDebugSession(DapServer dap, GodotDebugPeer peer, TextWriter log)
    {
        _dap = dap;
        _peer = peer;
        _log = log;
        _peer.MessageReceived += OnMessage;
        _peer.Problem += problem => _log.WriteLine("[godot] " + problem);
        _ = _peer.Connected.ContinueWith(_ => OnConnectedAsync(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default).Unwrap();
        _ = _peer.Closed.ContinueWith(_ => OnGameClosedAsync(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    /// <summary>Completes when the game has ended or the IDE disconnected.</summary>
    public Task Ended => _ended.Task;

    public async Task<JsonElement?> HandleAsync(string command, JsonElement arguments, CancellationToken cancellationToken)
    {
        var json = DapJsonContext.Default;
        switch (command)
        {
            case "initialize":
                return JsonSerializer.SerializeToElement(new Capabilities
                {
                    SupportsConfigurationDoneRequest = true,
                    SupportsExceptionInfoRequest = true,
                    SupportTerminateDebuggee = true,
                    SupportsSetVariable = true,
                }, json.Capabilities);
            case "launch" or "attach":
                await StartAsync(Read(arguments, json.GodotDebugArguments) ?? throw new DapRequestException("The GDScript debugger needs the game's folder."), command == "launch", cancellationToken).ConfigureAwait(false);
                return null;
            case "setBreakpoints":
                return JsonSerializer.SerializeToElement(await SetBreakpointsAsync(Read(arguments, json.SetBreakpointsArguments)!).ConfigureAwait(false), json.SetBreakpointsResponse);
            case "setFunctionBreakpoints":
                var functions = Read(arguments, json.SetFunctionBreakpointsArguments)?.Breakpoints ?? [];
                return JsonSerializer.SerializeToElement(new SetBreakpointsResponse([.. functions.Select(_ => new Breakpoint(Verified: false, Message: "GDScript has no function breakpoints."))]), json.SetBreakpointsResponse);
            case "setExceptionBreakpoints":
                return null; // a script error always stops, as in Godot's editor
            case "configurationDone":
                await ConfigurationDoneAsync().ConfigureAwait(false);
                return null;
            case "threads":
                return JsonSerializer.SerializeToElement(new ThreadsResponse(Threads()), json.ThreadsResponse);
            case "stackTrace":
                var stack = Read(arguments, json.StackTraceArguments)!;
                return JsonSerializer.SerializeToElement(await StackTraceAsync(stack.ThreadId, stack.StartFrame ?? 0, stack.Levels ?? 0).ConfigureAwait(false), json.StackTraceResponse);
            case "scopes":
                return JsonSerializer.SerializeToElement(new ScopesResponse(Scopes(Read(arguments, json.ScopesArguments)!.FrameId)), json.ScopesResponse);
            case "variables":
                return JsonSerializer.SerializeToElement(new VariablesResponse([.. await VariablesAsync(Read(arguments, json.VariablesArguments)!.VariablesReference).ConfigureAwait(false)]), json.VariablesResponse);
            case "evaluate":
                var evaluate = Read(arguments, json.EvaluateArguments)!;
                return JsonSerializer.SerializeToElement(await EvaluateAsync(evaluate.Expression, evaluate.FrameId).ConfigureAwait(false), json.EvaluateResponse);
            case "setVariable":
                var set = Read(arguments, json.SetVariableArguments)!;
                return JsonSerializer.SerializeToElement(await SetVariableAsync(set.VariablesReference, set.Name, set.Value).ConfigureAwait(false), json.SetVariableResponse);
            case "setExpression":
                throw new DapRequestException("GDScript's debugger changes a member or a property in the Locals window, not an expression.");
            case "continue":
                await GoOnAsync("continue").ConfigureAwait(false);
                return JsonSerializer.SerializeToElement(new ContinueResponse(AllThreadsContinued: true), json.ContinueResponse);
            case "next":
                await GoOnAsync("next").ConfigureAwait(false);
                return null;
            case "stepIn":
                await GoOnAsync("step").ConfigureAwait(false);
                return null;
            case "stepOut":
                await GoOnAsync("out").ConfigureAwait(false);
                return null;
            case "pause":
                await PauseAsync().ConfigureAwait(false);
                return null;
            case "exceptionInfo":
                return JsonSerializer.SerializeToElement(ExceptionInfo(), json.ExceptionInfoResponse);
            case "disconnect" or "terminate":
                await DisconnectAsync(Read(arguments, json.DisconnectArguments)?.TerminateDebuggee ?? true).ConfigureAwait(false);
                return null;
            default:
                return null;
        }
    }

    private static T? Read<T>(JsonElement arguments, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        arguments.ValueKind == JsonValueKind.Object ? arguments.Deserialize(info) : arguments.ValueKind == JsonValueKind.Undefined ? s_empty.Deserialize(info) : default;

    // ------------------------------------------------------------------ starting and ending

    private async Task StartAsync(GodotDebugArguments arguments, bool launch, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _arguments = arguments with { GameDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(arguments.GameDirectory)) };
            foreach (var breakpoint in arguments.Breakpoints ?? [])
            {
                if (ParseBreakpoint(breakpoint) is var (path, line))
                {
                    Lines(_sent, path).Add(line);
                }
            }
        }

        if (launch)
        {
            StartGame(arguments.Program ?? throw new DapRequestException("The GDScript debugger's launch needs Godot's executable."), arguments);
            await _dap.SendEventAsync(DapEvents.Process, new ProcessEvent(Path.GetFileName(arguments.GameDirectory), _game!.Id, IsLocalProcess: true, StartMethod: "launch"), DapJsonContext.Default.ProcessEvent).ConfigureAwait(false);
        }

        _log.WriteLine(launch ? $"Started the game ({_game!.Id}); waiting for it on port {_peer.Port}." : $"Waiting for the game on port {_peer.Port}.");
        await _dap.SendEventAsync(DapEvents.Initialized).ConfigureAwait(false);
        if (_peer.Connected.IsCompletedSuccessfully)
        {
            await SyncBreakpointsAsync().ConfigureAwait(false);
            StartLive();
        }
    }

    /// <summary>The live agent, when the IDE gave its live session (<c>debug.liveVisualTree</c>) and the game is connected.</summary>
    private void StartLive()
    {
        GodotLiveAgent agent;
        int port;
        string token;
        lock (_gate)
        {
            if (_live is not null || _arguments is not { LivePort: { } p, LiveToken: { } t } arguments)
            {
                return;
            }

            port = p;
            token = t;
            agent = _live = new GodotLiveAgent(this, arguments.GameDirectory, _log);
        }

        _ = agent.RunAsync(port, token);
    }

    /// <summary>
    /// Starts the game (a game without C#): Godot with the arguments the IDE planned, its output the session's, and a
    /// process of its own the session ends.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "The user's game, with the environment its launch gives it")]
    private void StartGame(string program, GodotDebugArguments arguments)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            WorkingDirectory = arguments.Cwd ?? arguments.GameDirectory,
        };
        foreach (var argument in arguments.Args ?? [])
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in arguments.Env ?? [])
        {
            start.Environment[name] = value;
        }

        Process game;
        try
        {
            game = Process.Start(start) ?? throw new DapRequestException($"{program} didn't start.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new DapRequestException($"{program} didn't start: {ex.Message}");
        }

        game.EnableRaisingEvents = true;
        _game = game;
        _output = Task.WhenAll(PumpAsync(game.StandardOutput, "stdout"), PumpAsync(game.StandardError, "stderr"));
        _ = game.WaitForExitAsync().ContinueWith(_ => OnGameExitedAsync(game), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    private async Task PumpAsync(StreamReader reader, string category)
    {
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            await _dap.SendEventAsync(DapEvents.Output, new OutputEvent(new string(buffer, 0, read), category), DapJsonContext.Default.OutputEvent).ConfigureAwait(false);
        }
    }

    private async Task OnGameExitedAsync(Process game)
    {
        // Its last output first: the pumps end with the game's pipes, which can outlive it a moment, or, held by a
        // process the game started, much longer (then what came is enough).
        try
        {
            await _output.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException)
        {
        }

        int? code = null;
        try
        {
            code = game.ExitCode;
        }
        catch (InvalidOperationException)
        {
        }

        await EndAsync(code).ConfigureAwait(false);
    }

    private async Task OnConnectedAsync()
    {
        _log.WriteLine("The game connected.");
        bool started;
        lock (_gate)
        {
            started = _arguments is not null;
        }

        if (started)
        {
            await SyncBreakpointsAsync().ConfigureAwait(false);
            StartLive();
        }
    }

    private async Task OnGameClosedAsync()
    {
        _log.WriteLine("The game's connection ended.");
        if (Interlocked.Exchange(ref _live, null) is { } live)
        {
            await live.DisposeAsync().ConfigureAwait(false); // the IDE's live session sees the game end
        }

        if (_game is null)
        {
            // Attached, in a session the C# debugger began (a game with C#): its end, the game's exit, ends the session,
            // which disconnects this part; a game that quits before this part joined ends nothing here either.
            return;
        }

        if (_game is { } game)
        {
            // A launched game's end is its process's (its exit code); a game that only dropped the connection runs on.
            try
            {
                await game.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                return;
            }
            catch (TimeoutException)
            {
            }
        }

        await EndAsync(null).ConfigureAwait(false);
    }

    private async Task EndAsync(int? exitCode)
    {
        if (Interlocked.Exchange(ref _ending, 1) != 0)
        {
            return;
        }

        await _dap.SendEndAsync(exitCode).ConfigureAwait(false);
        _ended.TrySetResult();
    }

    private async Task DisconnectAsync(bool terminate)
    {
        if (_game is { HasExited: false } game && terminate)
        {
            Codalus.Platform.ProcessTree.Kill(game);
            return; // the game's exit ends the session
        }

        // Attached (the C# debugger owns the game) or left running: a stopped game goes on first.
        if (CurrentStop() is { } stop)
        {
            await _peer.SendAsync("continue", stop.Thread, []).ConfigureAwait(false);
        }

        await _peer.DisposeAsync().ConfigureAwait(false);
        await EndAsync(null).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ breakpoints

    /// <summary>A script's <c>res://</c> path and a line from <c>--breakpoints</c>' form (<c>res://a.gd:12</c>, spaces as <c>%20</c>).</summary>
    internal static (string Path, int Line)? ParseBreakpoint(string text)
    {
        var colon = text.LastIndexOf(':');
        return colon > "res://".Length && int.TryParse(text.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var line)
            ? (text[..colon].Replace("%20", " ", StringComparison.Ordinal), line)
            : null;
    }

    private static SortedSet<int> Lines(Dictionary<string, SortedSet<int>> map, string path)
    {
        if (!map.TryGetValue(path, out var lines))
        {
            map[path] = lines = [];
        }

        return lines;
    }

    /// <summary>A file's <c>res://</c> path in the game, or null when it's outside it.</summary>
    private string? ResPath(string? path)
    {
        if (path is null || _arguments is not { } arguments)
        {
            return null;
        }

        var relative = Path.GetRelativePath(arguments.GameDirectory, Path.GetFullPath(path));
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : "res://" + relative.Replace('\\', '/');
    }

    /// <summary>A <c>res://</c> path's file, or null for one that isn't a file (a scene's built-in script).</summary>
    private string? FilePath(string resPath)
    {
        if (_arguments is not { } arguments || !resPath.StartsWith("res://", StringComparison.Ordinal) || resPath.Contains("::", StringComparison.Ordinal))
        {
            return null;
        }

        return Path.GetFullPath(Path.Combine(arguments.GameDirectory, resPath["res://".Length..].Replace('/', Path.DirectorySeparatorChar)));
    }

    private async Task<SetBreakpointsResponse> SetBreakpointsAsync(SetBreakpointsArguments arguments)
    {
        var path = ResPath(arguments.Source.Path);
        if (path is null || !string.Equals(Path.GetExtension(arguments.Source.Path), ".gd", StringComparison.OrdinalIgnoreCase))
        {
            return new SetBreakpointsResponse([.. arguments.Breakpoints.Select(_ => new Breakpoint(Verified: false, Message: "Not a GDScript file of the game."))]);
        }

        Breakpoint[] result;
        lock (_gate)
        {
            var lines = Lines(_wanted, path);
            lines.Clear();
            foreach (var breakpoint in arguments.Breakpoints)
            {
                lines.Add(breakpoint.Line);
            }

            result = [.. arguments.Breakpoints.Select(b => new Breakpoint(Id(path, b.Line), Verified: true, Line: b.Line))];
        }

        await SyncBreakpointsAsync().ConfigureAwait(false);
        return new SetBreakpointsResponse(result);
    }

    private int Id(string path, int line)
    {
        if (!_breakpointIds.TryGetValue((path, line), out var id))
        {
            _breakpointIds[(path, line)] = id = _nextBreakpoint++;
        }

        return id;
    }

    /// <summary>
    /// Sends the game the breakpoints it doesn't have, and takes away the ones the IDE took away. Not before the IDE has
    /// set them all (<c>configurationDone</c>): a game that connected earlier has only <c>--breakpoints</c>' lines, which
    /// the IDE hasn't set yet, and taking them away let the game run past a breakpoint in <c>_ready</c>.
    /// </summary>
    private async Task SyncBreakpointsAsync()
    {
        if (!_peer.Connected.IsCompletedSuccessfully)
        {
            return;
        }

        List<(string Path, int Line, bool Set)> changes = [];
        lock (_gate)
        {
            if (!_configured)
            {
                return;
            }

            foreach (var path in _wanted.Keys.Union(_sent.Keys).ToList())
            {
                var wanted = _wanted.GetValueOrDefault(path) ?? [];
                var sent = Lines(_sent, path);
                changes.AddRange(wanted.Except(sent).Select(l => (path, l, true)));
                changes.AddRange(sent.Except(wanted).Select(l => (path, l, false)));
                sent.Clear();
                sent.UnionWith(wanted);
            }
        }

        // To the stopped thread while one is (it reads its own commands), else to the main thread's loop.
        var thread = CurrentStop()?.Thread ?? MainThread;
        foreach (var (path, line, set) in changes)
        {
            await _peer.SendAsync("breakpoint", thread, [path, (long)line, set]).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ running and stopping

    private async Task ConfigurationDoneAsync()
    {
        Stop? pending;
        lock (_gate)
        {
            _configured = true;
            pending = _pendingStop;
            _pendingStop = null;
        }

        await SyncBreakpointsAsync().ConfigureAwait(false);
        if (pending is not null)
        {
            await ReportStopAsync(pending).ConfigureAwait(false);
        }
    }

    private Stop? CurrentStop()
    {
        lock (_gate)
        {
            return _stop;
        }
    }

    private void OnMessage(GodotMessage message)
    {
        lock (_gate)
        {
            if (_collect is { } collect && collect(message))
            {
                _collect = null;
                _answered?.TrySetResult();
                return;
            }
        }

        switch (message.Name)
        {
            case "debug_enter":
                // [can continue, error, has a stack, thread]: GDScript says "Breakpoint" at a breakpoint and a step's end too
                // (gdscript_vm.cpp's debug_break), so only a stop it can't continue from is a script error.
                var canContinue = message.Data is not [false, ..];
                if (canContinue && message.Data is [_, _, false, ..] && StepToScript(message.Data is [_, _, _, long caller, ..] ? unchecked((ulong)caller) : message.ThreadId))
                {
                    break;
                }

                var stop = new Stop(
                    message.Data is [_, _, _, long thread, ..] ? unchecked((ulong)thread) : message.ThreadId,
                    !canContinue && message.Data is [_, string error, ..] ? error : string.Empty,
                    canContinue);
                bool report;
                lock (_gate)
                {
                    ClearHandles();
                    _stop = stop;
                    report = _configured;
                    if (!report)
                    {
                        _pendingStop = stop;
                    }
                }

                if (report)
                {
                    _ = ReportStopAsync(stop);
                }

                break;
            case "debug_exit":
                lock (_gate)
                {
                    if (_stop?.Thread == message.ThreadId)
                    {
                        _stop = null;
                        ClearHandles();
                    }
                }

                break;
        }
    }

    /// <summary>Tells the IDE where the game stopped and why: a script error, a step's end, a pause or a breakpoint.</summary>
    private async Task ReportStopAsync(Stop stop)
    {
        string? command;
        lock (_gate)
        {
            command = _lastCommand;
            _lastCommand = null;
            _pauseStepped = false;
        }

        var thread = ThreadId(stop.Thread);
        string reason;
        int[]? hit = null;
        if (stop.Error.Length > 0)
        {
            reason = "exception";
        }
        else if (command is "step" or "next" or "out")
        {
            reason = "step";
        }
        else if (command == "break")
        {
            reason = "pause";
        }
        else
        {
            reason = "breakpoint";
            if ((await StackDumpAsync(stop.Thread).ConfigureAwait(false)) is [var top, ..])
            {
                lock (_gate)
                {
                    hit = _breakpointIds.TryGetValue((top.File, top.Line), out var id) && _wanted.GetValueOrDefault(top.File)?.Contains(top.Line) == true ? [id] : null;
                }
            }
        }

        await _dap.SendEventAsync(DapEvents.Stopped, new StoppedEvent(reason, ThreadId: thread, AllThreadsStopped: false, Text: stop.Error.Length > 0 ? stop.Error : null, HitBreakpointIds: hit), DapJsonContext.Default.StoppedEvent).ConfigureAwait(false);
    }

    private async Task GoOnAsync(string command)
    {
        Stop? stop;
        lock (_gate)
        {
            stop = _stop;
            if (stop is not null)
            {
                _stop = null;
                _lastCommand = command;
                ClearHandles();
            }
        }

        if (stop is null)
        {
            return;
        }

        await _peer.SendAsync(command, stop.Thread, []).ConfigureAwait(false);
    }

    /// <summary>
    /// Break All's first stop, which Godot makes in its own loop, with no GDScript on the stack: the game goes on to its
    /// next line of GDScript, where the pause is reported (Godot's step from there). True when it does; false for the
    /// stop after a second <c>break</c>, which comes when no GDScript ran for half a second, and is reported as it is.
    /// </summary>
    private bool StepToScript(ulong thread)
    {
        lock (_gate)
        {
            if (_lastCommand != "break" || _pauseStepped)
            {
                return false;
            }

            _pauseStepped = true;
        }

        _ = Task.Run(async () =>
        {
            await _peer.SendAsync("step", thread, []).ConfigureAwait(false);
            await Task.Delay(500).ConfigureAwait(false);
            bool again;
            lock (_gate)
            {
                again = _pauseStepped && _stop is null && _lastCommand == "break";
            }

            if (again)
            {
                await _peer.SendAsync("break", MainThread, []).ConfigureAwait(false);
            }
        });
        return true;
    }

    private async Task PauseAsync()
    {
        lock (_gate)
        {
            if (_stop is not null)
            {
                return;
            }

            _lastCommand = "break";
            _pauseStepped = false;
        }

        if (!await _peer.SendAsync("break", MainThread, []).ConfigureAwait(false))
        {
            throw new DapRequestException("The game hasn't connected to the debugger yet.");
        }
    }

    private ExceptionInfoResponse ExceptionInfo()
    {
        var error = CurrentStop()?.Error ?? string.Empty;
        return new ExceptionInfoResponse("GDScript error", error, "always", new ExceptionDetails(error, "GDScript error"));
    }

    private int ThreadId(ulong thread)
    {
        lock (_gate)
        {
            if (!_threadIds.TryGetValue(thread, out var id))
            {
                _threadIds[thread] = id = _threadIds.Count + 1;
            }

            return id;
        }
    }

    private DapThread[] Threads()
    {
        lock (_gate)
        {
            return [.. _threadIds.OrderBy(t => t.Value).Select(t => new DapThread(t.Value, t.Key == MainThread ? "Main Thread" : "Thread " + t.Key.ToString(CultureInfo.InvariantCulture)))];
        }
    }

    // ------------------------------------------------------------------ asking the stopped game

    /// <summary>
    /// Sends a stopped thread a command and gathers its answer: <paramref name="collect"/> sees each message, and says
    /// true at the answer's last one. One command at a time: the game answers in order.
    /// </summary>
    private async Task AskAsync(ulong thread, string command, IReadOnlyList<object?> data, Func<GodotMessage, bool> collect)
    {
        await _query.WaitAsync().ConfigureAwait(false);
        try
        {
            var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _collect = collect;
                _answered = answered;
            }

            if (!await _peer.SendAsync(command, thread, data).ConfigureAwait(false))
            {
                throw new DapRequestException("The game isn't connected to the debugger.");
            }

            try
            {
                await answered.Task.WaitAsync(s_answerTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new DapRequestException($"The game didn't answer {command} within {s_answerTimeout.TotalSeconds:0} seconds.");
            }
        }
        finally
        {
            lock (_gate)
            {
                _collect = null;
                _answered = null;
            }

            _query.Release();
        }
    }

    private Stop RequireStop() => CurrentStop() ?? throw new DapRequestException("The game isn't stopped.");

    private async Task<IReadOnlyList<(string File, int Line, string Function)>> StackDumpAsync(ulong thread)
    {
        List<(string, int, string)> frames = [];
        await AskAsync(thread, "get_stack_dump", [], message =>
        {
            if (message.Name != "stack_dump")
            {
                return false;
            }

            // [3 × frames, file, line, function, …] (DebuggerMarshalls::ScriptStackDump)
            var data = message.Data;
            for (var i = 1; i + 2 < data.Count; i += 3)
            {
                frames.Add((data[i] as string ?? string.Empty, data[i + 1] is long line ? (int)line : 0, data[i + 2] as string ?? string.Empty));
            }

            return true;
        }).ConfigureAwait(false);
        return frames;
    }

    private async Task<StackTraceResponse> StackTraceAsync(int threadId, int start, int levels)
    {
        var stop = RequireStop();
        if (ThreadId(stop.Thread) != threadId)
        {
            return new StackTraceResponse([], 0);
        }

        var dump = await StackDumpAsync(stop.Thread).ConfigureAwait(false);
        var frames = new List<StackFrame>();
        lock (_gate)
        {
            for (var level = start; level < dump.Count && (levels <= 0 || frames.Count < levels); level++)
            {
                var (file, line, function) = dump[level];
                var id = _nextHandle++;
                _frames[id] = (stop.Thread, level);
                var path = FilePath(file);
                frames.Add(new StackFrame(id, function, new Source(file.Split('/')[^1], path) { Origin = path is null ? file : null }, line, 1, PresentationHint: path is null ? "subtle" : null));
            }
        }

        return new StackTraceResponse([.. frames], dump.Count);
    }

    private Scope[] Scopes(int frameId)
    {
        lock (_gate)
        {
            if (!_frames.TryGetValue(frameId, out var frame))
            {
                return [];
            }

            int Add(Func<FrameVariables, IReadOnlyList<StackVariable>> pick, bool members)
            {
                var handle = _nextHandle++;
                _children[handle] = async () =>
                {
                    var variables = await FrameVariablesAsync(frameId, frame).ConfigureAwait(false);
                    return Variables(pick(variables), members ? variables.Self : null, handle);
                };
                return handle;
            }

            return
            [
                new Scope("Locals", Add(v => v.Locals, members: false), PresentationHint: "locals"),
                new Scope("Members", Add(v => v.Members, members: true)),
                new Scope("Globals", Add(v => v.Globals, members: false), Expensive: true),
            ];
        }
    }

    private Task<FrameVariables> FrameVariablesAsync(int frameId, (ulong Thread, int Level) frame)
    {
        lock (_gate)
        {
            if (!_frameVariables.TryGetValue(frameId, out var variables))
            {
                _frameVariables[frameId] = variables = LoadFrameVariablesAsync(frame.Thread, frame.Level);
            }

            return variables;
        }
    }

    private async Task<FrameVariables> LoadFrameVariablesAsync(ulong thread, int level)
    {
        List<StackVariable> locals = [], members = [], globals = [];
        var expected = -1;
        await AskAsync(thread, "get_stack_frame_vars", [(long)level], message =>
        {
            if (message.Name == "stack_frame_vars")
            {
                expected = message.Data is [long count, ..] ? (int)count : 0;
                return expected == 0;
            }

            if (message.Name != "stack_frame_var" || expected < 0)
            {
                return false;
            }

            // [name, scope (0 local, 1 member, 2 global), Variant type, value, type hint] (DebuggerMarshalls::ScriptStackVariable)
            if (message.Data is [string name, long scope, _, var value, ..])
            {
                var hint = message.Data is [_, _, _, _, string h, ..] && h.Length > 0 ? h : null;
                (scope switch { 0 => locals, 1 => members, _ => globals }).Add(new StackVariable(name, value, hint));
            }

            return locals.Count + members.Count + globals.Count >= expected;
        }).ConfigureAwait(false);
        return new FrameVariables(locals, members, globals);
    }

    private async Task<IReadOnlyList<Variable>> VariablesAsync(int reference)
    {
        Func<Task<IReadOnlyList<Variable>>>? children;
        lock (_gate)
        {
            children = _children.GetValueOrDefault(reference);
        }

        return children is null ? [] : await children().ConfigureAwait(false);
    }

    /// <summary>
    /// A scope's variables (<paramref name="scope"/> is its handle); <paramref name="owner"/> is the object a member's
    /// change goes to (<c>self</c>), null for locals and globals, which can't be changed.
    /// </summary>
    private IReadOnlyList<Variable> Variables(IReadOnlyList<StackVariable> variables, ulong? owner, int scope)
    {
        lock (_gate)
        {
            return [.. variables.Select(v =>
            {
                if (owner is { } id && v.Name != "self")
                {
                    _settable[(scope, v.Name)] = (id, v.Name);
                }

                return Variable(v.Name, v.Value, v.TypeHint, v.Name);
            })];
        }
    }

    /// <summary>A value's row, with a handle to its children when it has some (called with the gate held).</summary>
    private Variable Variable(string name, object? value, string? className, string? evaluateName)
    {
        var reference = 0;
        if (GodotDisplay.HasChildren(value))
        {
            reference = _nextHandle++;
            var own = reference;
            _children[reference] = () => ChildrenAsync(value, evaluateName, own);
        }

        return new Variable(name, GodotDisplay.Value(value, className), GodotDisplay.Type(value, className), reference, evaluateName);
    }

    /// <summary>The rows a change can go to, by their parent's handle and their name: the object and its property (<c>scene:set_object_property</c>).</summary>
    private readonly Dictionary<(int Parent, string Name), (ulong Object, string Property)> _settable = [];

    private async Task<IReadOnlyList<Variable>> ChildrenAsync(object? value, string? evaluateName, int reference)
    {
        string? Child(string suffix) => evaluateName is null ? null : evaluateName + suffix;
        switch (value)
        {
            case WireArray array:
                lock (_gate)
                {
                    return [.. array.Items.Select((item, i) => Variable($"[{i}]", item, null, Child($"[{i}]")))];
                }

            case GodotPacked packed:
                lock (_gate)
                {
                    return [.. packed.Items.Select((item, i) => Variable($"[{i}]", item, null, Child($"[{i}]")))];
                }

            case WireDictionary dictionary:
                lock (_gate)
                {
                    return [.. dictionary.Entries.Select(e => Variable(GodotDisplay.Value(e.Key), e.Value, null, Child("[" + GodotDisplay.Value(e.Key) + "]")))];
                }

            case GodotMath math:
                lock (_gate)
                {
                    return [.. GodotDisplay.Components(math).Select(c => Variable(c.Name, c.Value, null, Child("." + c.Name)))];
                }

            case WireObject whole:
                lock (_gate)
                {
                    return [.. whole.Properties.Select(p => Variable(p.Name, p.Value, null, Child("." + p.Name)))];
                }

            case GodotObjectId { Id: > 0 } id:
                return await ObjectAsync(id.Id, evaluateName, reference).ConfigureAwait(false);
            default:
                return [];
        }
    }

    private const long UsageGroup = 1 << 6;
    private const long UsageCategory = 1 << 7;
    private const long UsageSubgroup = 1 << 8;

    /// <summary>
    /// An object's properties, as Godot's inspector reads them (<c>scene:inspect_object</c>,
    /// <c>SceneDebuggerObject</c>): the script's members first, then its constants, then the engine's properties.
    /// </summary>
    private async Task<IReadOnlyList<Variable>> ObjectAsync(ulong id, string? evaluateName, int reference)
    {
        var stop = RequireStop();
        List<(string Name, object? Value, string? Hint)> properties = [];
        var found = false;
        await AskAsync(stop.Thread, "scene:inspect_object", [unchecked((long)id)], message =>
        {
            if (message.Name != "scene:inspect_object")
            {
                return false;
            }

            if (message.Data is [_, _, WireArray props, ..])
            {
                found = true;
                foreach (var prop in props.Items)
                {
                    // [name, type, hint, hint string, usage, value]
                    if (prop is WireArray { Items: [string name, _, var hint, var hintString, long usage, var value, ..] }
                        && (usage & (UsageGroup | UsageCategory | UsageSubgroup)) == 0)
                    {
                        properties.Add((name, value, hint is 24L && hintString is string h && h.Length > 0 ? h : null)); // PROPERTY_HINT_OBJECT_ID
                    }
                }
            }

            return true;
        }).ConfigureAwait(false);
        if (!found)
        {
            lock (_gate)
            {
                return [new Variable("(freed)", "The object was freed.", null)];
            }
        }

        static int Order(string name) => name.StartsWith("Members/", StringComparison.Ordinal) ? 0 : name.StartsWith("Constants/", StringComparison.Ordinal) ? 1 : 2;
        static string Shown(string name) => name.StartsWith("Members/", StringComparison.Ordinal) ? name["Members/".Length..] : name.StartsWith("Constants/", StringComparison.Ordinal) ? name["Constants/".Length..] : name;
        lock (_gate)
        {
            return [.. properties.OrderBy(p => Order(p.Name)).Select(p =>
            {
                var shown = Shown(p.Name);
                var simple = !shown.Contains('/', StringComparison.Ordinal);
                if (Order(p.Name) != 1 && simple)
                {
                    _settable[(reference, shown)] = (id, shown); // not a constant, nor a base script's member ("base.gd/x")
                }

                return Variable(shown, p.Value, p.Hint, simple && evaluateName is not null ? evaluateName + "." + shown : null);
            })];
        }
    }

    private async Task<EvaluateResponse> EvaluateAsync(string expression, int? frameId)
    {
        var stop = RequireStop();
        var level = -1;
        lock (_gate)
        {
            if (frameId is { } id && _frames.TryGetValue(id, out var frame))
            {
                level = frame.Level;
            }
        }

        object? value = null;
        string? hint = null;
        await AskAsync(stop.Thread, "evaluate", [expression, (long)level], message =>
        {
            if (message.Name != "evaluation_return")
            {
                return false;
            }

            if (message.Data is [_, _, _, var result, ..])
            {
                value = result;
                hint = message.Data is [_, _, _, _, string h, ..] && h.Length > 0 ? h : null;
            }

            return true;
        }).ConfigureAwait(false);
        lock (_gate)
        {
            var row = Variable(expression, value, hint, expression);
            return new EvaluateResponse(row.Value, row.Type, row.VariablesReference);
        }
    }

    // ------------------------------------------------------------------ changing values

    private async Task<SetVariableResponse> SetVariableAsync(int reference, string name, string text)
    {
        var stop = RequireStop();
        (ulong Object, string Property) target;
        lock (_gate)
        {
            if (!_settable.TryGetValue((reference, name), out target))
            {
                throw new DapRequestException("GDScript's debugger can change a script's member or an object's property, not a local variable.");
            }
        }

        var value = ParseValue(text);
        await _peer.SendAsync("scene:set_object_property", stop.Thread, [unchecked((long)target.Object), target.Property, value]).ConfigureAwait(false);
        lock (_gate)
        {
            return new SetVariableResponse(GodotDisplay.Value(value), GodotDisplay.Type(value));
        }
    }

    // ------------------------------------------------------------------ the live agent's access to the game (M77b)

    event Action<GodotMessage>? IGodotGame.MessageReceived
    {
        add => _peer.MessageReceived += value;
        remove => _peer.MessageReceived -= value;
    }

    async Task<GodotMessage> IGodotGame.QueryAsync(string command, IReadOnlyList<object?> data, Func<GodotMessage, bool> isAnswer)
    {
        GodotMessage? answer = null;
        await AskAsync(CurrentStop()?.Thread ?? MainThread, command, data, message =>
        {
            if (!isAnswer(message))
            {
                return false;
            }

            answer = message;
            return true;
        }).ConfigureAwait(false);
        return answer!;
    }

    async Task IGodotGame.TellAsync(string command, IReadOnlyList<object?> data)
    {
        if (!await _peer.SendAsync(command, CurrentStop()?.Thread ?? MainThread, data).ConfigureAwait(false))
        {
            throw new DapRequestException("The game isn't connected to the debugger.");
        }
    }

    /// <summary>A value typed in the Locals window: a number, a string, true, false or null, as GDScript writes them.</summary>
    internal static object? ParseValue(string text)
    {
        var value = text.Trim();
        if (value is "null")
        {
            return null;
        }

        if (value is "true" or "false")
        {
            return value == "true";
        }

        if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
        {
            return integer;
        }

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }

        if (value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0])
        {
            return System.Text.RegularExpressions.Regex.Unescape(value[1..^1]);
        }

        throw new DapRequestException("Type a number, a string in quotes, true, false or null.");
    }

    public void Dispose() => _query.Dispose();

    private void ClearHandles()
    {
        _frames.Clear();
        _children.Clear();
        _frameVariables.Clear();
        _settable.Clear();
    }
}
