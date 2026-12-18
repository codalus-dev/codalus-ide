using System.Globalization;
using System.Text.Json;
using Codalus.Diagnostics.Protocol;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Ide;
using Codalus.Workbench.Build;
using Codalus.Workbench.Diagnostics;
using Codalus.Workbench.Localization;

namespace Codalus.Shell;

/// <summary>
/// The Requests window (M73, ADR 0137): the requests the ASP.NET Core app run, debugged or profiled from the IDE serves,
/// each with its database commands and its marks (N+1, slow, failed). It listens to the app (through
/// <c>codalus-diaghost</c>'s EventPipe session) only while the window is open, and follows the newest app as programs
/// start and end. The agents' <c>app_requests</c> tool reads the same list.
/// </summary>
public sealed partial class ShellHost
{
    public RequestsViewModel Requests { get; private set; } = null!;

    /// <summary>The endpoints' refresh the Requests window started for its Route column, while it runs (once per opening).</summary>
    private Task? _requestsEndpoints;

    private void InitializeRequests()
    {
        Requests = new RequestsViewModel(Profiling, RequestThresholdsSetting, EndpointOf)
        {
            CopyHttp = CopyRequestAsHttpAsync,
            OpenEndpoint = endpoint => OpenLocationWithHistoryAsync(endpoint.Location),
            OpenCommand = text => OpenQueryAsync(null, text),
            CopyText = text => CopyTextAsync(text),
        };
        Runs.RunningChanged += (_, _) => Ui.Post(() =>
        {
            WatchRequestTargets();
            FollowRequests();
        });
        Debugger.ProcessesChanged += (_, _) => Ui.Post(FollowRequests);
        Workbench.Settings.Changed += (_, e) =>
        {
            if (e.Affects(RequestThresholds.RepeatedCommandsSetting) || e.Affects(RequestThresholds.SlowCommandSetting) || e.Affects(RequestThresholds.SlowRequestSetting))
            {
                Ui.Post(Requests.Reanalyze);
            }
        };
        Layout.ToolWindowClosed += (_, id) =>
        {
            if (id == RequestsViewModel.ToolWindowId)
            {
                Requests.SetTargets([]);
            }
        };
        // Opened another way than ShowRequests or ShowDiagnosticTools (View: Requests from the search box only shows the
        // window), each still follows the app that runs: it stayed idle until the next app started.
        Layout.ToolWindowOpened += (_, id) =>
        {
            if (id == RequestsViewModel.ToolWindowId)
            {
                Ui.Post(StartRequests);
            }
            else if (id == DiagnosticToolsViewModel.ToolWindowId)
            {
                Ui.Post(FollowPrograms);
            }
        };
    }

    /// <summary>Opens the Requests window and follows the app being run, debugged or profiled.</summary>
    public void ShowRequests(bool focus = true)
    {
        Layout.ShowToolWindow(RequestsViewModel.ToolWindowId, focus);
        StartRequests();
    }

    /// <summary>The open Requests window follows the app being run, debugged or profiled, its routes from the solution's endpoints.</summary>
    private void StartRequests()
    {
        if (Endpoints.Endpoints.Count == 0 && _requestsEndpoints is not { IsCompleted: false })
        {
            _requestsEndpoints = Endpoints.RefreshAsync();
        }

        FollowRequests();
    }

    /// <summary>While the Requests window is open, the apps it can follow: debugged, profiled, compose services, run; the newest first.</summary>
    private void FollowRequests()
    {
        if (Layout is null || !Layout.IsVisible(RequestsViewModel.ToolWindowId))
        {
            return;
        }

        Requests.SetTargets(RequestTargets());
    }

    internal List<RequestTarget> RequestTargets()
    {
        var targets = new List<RequestTarget>();
        void Add(RequestTarget target)
        {
            if ((target.Port is not null || target.ProcessId > 0) && targets.All(t => t.Key != target.Key))
            {
                targets.Add(target);
            }
        }

        if (Debugger.IsActive)
        {
            foreach (var process in Debugger.Processes.Where(p => p is { Id: not null, Ended: false, Target: null }).Reverse())
            {
                Add(new RequestTarget(process.Name, process.Id!.Value, process.Project, RequestTarget.Debugged, AddressOf(process.Project)));
            }
        }

        if (ActiveProfiling is { ProcessId: > 0, ComposeService: null } profiling)
        {
            Add(new RequestTarget(profiling.Target, profiling.ProcessId, _profiledProgram?.Project, RequestTarget.Profiled, AddressOf(_profiledProgram?.Project)));
        }

        // A compose app's .NET services in fast mode, through the diagnostic port each runtime connects to (Linux only:
        // ComposeFastService.DiagnosticsSocket), whether the debugger started them or not.
        if (_compose is { } compose)
        {
            foreach (var service in compose.Services.Where(s => s.DiagnosticsSocket is not null))
            {
                Add(new RequestTarget(service.Service.Service, 0, service.Service.Project, RequestTarget.Compose, null, service.DiagnosticsSocket));
            }
        }

        // TODO(issue): programs on another machine (codalus-server), and compose services where the engine can't share
        // a Unix socket with this machine (macOS, Windows, an engine in WSL).
        var aspire = _aspire?.Programs.Values.ToHashSet() ?? [];
        foreach (var program in Runs.Running.Where(p => !p.HasExited && p.Machine is null).Reverse())
        {
            if (program.HotReload is { } watch)
            {
                // The process is dotnet watch: the app is the one its agent says it loaded into (SDK 11 on).
                if (watch is { IsAppRunning: true, AppProcessId: { } app })
                {
                    Add(new RequestTarget(program.Name, app, program.Project, RequestTarget.Watch, AddressOf(program.Project)));
                }

                continue;
            }

            Add(new RequestTarget(program.Name, program.ProcessId, program.Project, aspire.Contains(program) ? RequestTarget.Aspire : RequestTarget.Run, AddressOf(program.Project)));
        }

        return targets;
    }

    /// <summary>Follows the apps <c>dotnet watch</c> starts and ends, which <see cref="RunService.RunningChanged"/> doesn't report.</summary>
    private void WatchRequestTargets()
    {
        foreach (var program in Runs.Running)
        {
            if (program.HotReload is { } session && _requestWatchSessions.Add(session))
            {
                session.AppStarted += _ => Ui.Post(FollowRequests);
                session.AppEnded += () => Ui.Post(FollowRequests);
                session.RestartAnnounced += () => Ui.Post(FollowRequests);
            }
        }

        _requestWatchSessions.RemoveWhere(s => !Runs.Running.Any(p => p.HotReload == s));
    }

    private readonly HashSet<HotReloadSession> _requestWatchSessions = [];

    /// <summary>The address the project's running program listens on, when it said so.</summary>
    private string? AddressOf(string? project) =>
        project is null ? null
        : Runs.Running.LastOrDefault(p => !p.HasExited && string.Equals(p.Project, project, StringComparison.OrdinalIgnoreCase)) is { Listening.IsCompletedSuccessfully: true } program
            ? program.Listening.Result
            : null;

    private RequestThresholds RequestThresholdsSetting() => new(
        Math.Max(2, Workbench.Settings.GetInt32(RequestThresholds.RepeatedCommandsSetting, RequestThresholds.DefaultRepeatedCommands)),
        Math.Max(1, Workbench.Settings.GetInt32(RequestThresholds.SlowCommandSetting, (int)RequestThresholds.DefaultSlowCommandMilliseconds)),
        Math.Max(1, Workbench.Settings.GetInt32(RequestThresholds.SlowRequestSetting, (int)RequestThresholds.DefaultSlowRequestMilliseconds)));

    /// <summary>The solution's endpoint (the Endpoints Explorer's) whose route matches the request, preferring the followed app's project.</summary>
    private AspNetEndpoint? EndpointOf(AppRequest request)
    {
        var all = Endpoints.Endpoints;
        if (all.Count == 0)
        {
            return null;
        }

        var project = Requests.Target?.Project;
        var candidates = project is not null && all.Any(e => string.Equals(e.ProjectPath, project, StringComparison.OrdinalIgnoreCase))
            ? all.Where(e => string.Equals(e.ProjectPath, project, StringComparison.OrdinalIgnoreCase)).ToList()
            : [.. all];
        return RouteTemplates.Match(request.Method, request.Path, [.. candidates.Select(e => (e.HttpMethod, e.Route))]) is { } index ? candidates[index] : null;
    }

    /// <summary>Copies the request as a <c>.http</c> request, on the address the app listens on (its launch profile's otherwise).</summary>
    private async Task CopyRequestAsHttpAsync(AppRequest request)
    {
        var host = Requests.Target?.Address
                   ?? (Requests.Target?.Project is { } project ? await HostAddressAsync(project).ConfigureAwait(true) : "http://localhost:5000");
        await CopyTextAsync(RequestMarks.HttpRequest(request, host)).ConfigureAwait(true);
        StatusBar.ShowMessage(Localizer.Get("msg.requests.copiedHttp", "The request was copied as a .http request."));
    }

    // ------------------------------------------------------------------ the agents' tool

    /// <summary>How long app_requests waits for the Requests window to start listening to the app.</summary>
    private static readonly TimeSpan s_requestsConnectWait = TimeSpan.FromSeconds(60);

    private async Task<IdeToolResult> AppRequestsToolAsync(JsonElement args, CancellationToken cancellationToken)
    {
        if (!Profiling.IsAvailable)
        {
            return IdeToolResult.Error("The diagnostics host (codalus-diaghost) isn't installed with this IDE, so it can't follow the app's requests.");
        }

        ShowRequests(focus: false);
        if (Requests.Target is null)
        {
            return IdeToolResult.Error("No app runs on this machine: start the web app with run_project or debug_start, make it serve the requests (browser_* or an HTTP call), then call app_requests again.");
        }

        var started = DateTime.UtcNow;
        while (Requests.Monitor is null && DateTime.UtcNow - started < s_requestsConnectWait)
        {
            await Task.Delay(100, cancellationToken).ConfigureAwait(true);
        }

        if (Requests.Monitor is not { } monitor)
        {
            return IdeToolResult.Error("The Requests window couldn't listen to " + Requests.Target.Title + ": " + Requests.Status);
        }

        var count = Math.Clamp(Int(args, "count") ?? 20, 1, 100);
        var path = Str(args, "path") is { Length: > 0 } p ? p : null;
        var commands = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("commands", out var c) && c.ValueKind == JsonValueKind.False ? false : true;
        var text = Requests.Describe(count, commands, path);
        var since = Requests.FollowingSince?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? "?";
        return new(text.Length == 0
            ? $"No requests{(path is null ? string.Empty : " to " + path)} since the IDE started listening to {Requests.Target.Title} at {since}: make the app serve them (browser_* or an HTTP call), then call app_requests again. Requests served before that aren't known."
            : $"The requests {Requests.Target.Title} served since {since}, the newest first ({monitor.Total} in all):\n\n{text}");
    }
}
