using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Codalus.Diagnostics.Protocol;
using Codalus.LanguageServices.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Ide;
using Codalus.Workbench.Build;
using Codalus.Workbench.Diagnostics;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Packages;
using SolutionPaths = Codalus.Workbench.Projects.SolutionService;

namespace Codalus.Shell;

/// <summary>
/// The OpenTelemetry window (M80, ADR 0166): the traces, logs and metrics of the apps started while it is open. It
/// receives only while it's open; a run started then gets its address (<see cref="TelemetryLaunch"/>). For an app that
/// doesn't send here the window says why, and offers what helps: to start it again, or to set OpenTelemetry up in it.
/// The agents' <c>app_telemetry</c> tool reads the same.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>How a project's last run under the open window sends: <c>null</c> as the address, here; else where its settings say.</summary>
    private readonly ConcurrentDictionary<string, string?> _telemetryRuns = new(SolutionPaths.PathComparer);

    /// <summary>The app the window's offer is about, and what it does.</summary>
    private Func<Task>? _telemetryOffer;

    public OpenTelemetryViewModel OpenTelemetry { get; private set; } = null!;

    private void InitializeOpenTelemetry()
    {
        OpenTelemetry = new OpenTelemetryViewModel(new TelemetryActions
        {
            Start = Profiling.StartTelemetryAsync,
            CanGoToSource = CanGoToTelemetrySource,
            GoToSource = GoToTelemetrySourceAsync,
            CopyText = text => CopyTextAsync(text),
            Offer = () => _telemetryOffer?.Invoke() ?? Task.CompletedTask,
        });
        Runs.PrepareTelemetry = PrepareTelemetryAsync;
        Runs.RunningChanged += (_, _) => Ui.Post(ExplainTelemetry);
        Debugger.ProcessesChanged += (_, _) => Ui.Post(ExplainTelemetry);
        Layout.ToolWindowOpened += (_, id) =>
        {
            if (id == OpenTelemetryViewModel.ToolWindowId)
            {
                Ui.Post(() => _ = StartTelemetryAsync());
            }
        };
        Layout.ToolWindowClosed += (_, id) =>
        {
            if (id == OpenTelemetryViewModel.ToolWindowId)
            {
                _telemetryRuns.Clear();
                _telemetryOffer = null;
                _ = OpenTelemetry.CloseAsync();
            }
        };
    }

    /// <summary>Opens the OpenTelemetry window, which receives from then on.</summary>
    public void ShowOpenTelemetry(bool focus = true) => Layout.ShowToolWindow(OpenTelemetryViewModel.ToolWindowId, focus);

    private async Task StartTelemetryAsync()
    {
        if (!Layout.IsVisible(OpenTelemetryViewModel.ToolWindowId))
        {
            return; // closed again meanwhile
        }

        if (Solutions.IsOpen && Endpoints.Endpoints.Count == 0)
        {
            _ = Endpoints.RefreshAsync(); // Go to Source on a request's span
        }

        await OpenTelemetry.OpenAsync().ConfigureAwait(true);
        ExplainTelemetry();
    }

    /// <summary>A run is about to start: with the window open it gets the window's address, unless it has one of its own.</summary>
    private async Task<LaunchPlan> PrepareTelemetryAsync(RunInfo info, LaunchPlan plan, CancellationToken cancellationToken)
    {
        var receiving = await Ui.RunAsync(() => IsAspireHost(info.Path) ? Task.FromResult<string?>(null) : OpenTelemetry.EndpointAsync(cancellationToken)).ConfigureAwait(false);
        if (await receiving.ConfigureAwait(false) is not { } endpoint)
        {
            return plan; // an AppHost gives its apps its dashboard's address
        }

        var launch = TelemetryLaunch.Apply(plan, endpoint, TelemetryService(info.Path));
        _telemetryRuns[info.Path] = launch.OwnEndpoint;
        return launch.Plan;
    }

    /// <summary>The name a project's app sends under when it sets none itself.</summary>
    private static string TelemetryService(string project) => Path.GetFileNameWithoutExtension(project);

    /// <summary>Says in the open window why the newest app doesn't send here, and offers what helps.</summary>
    private void ExplainTelemetry()
    {
        if (OpenTelemetry.Receiver is null || !Layout.IsVisible(OpenTelemetryViewModel.ToolWindowId))
        {
            return;
        }

        if (_aspire is not null)
        {
            _telemetryOffer = null;
            OpenTelemetry.SetMessage(Localizer.Get("msg.telemetry.aspire", "An Aspire app sends its telemetry to the Aspire dashboard, not here."), null);
            return;
        }

        // The newest first. A program the debugger attached to isn't the IDE's to start again.
        var target = RequestTargets().FirstOrDefault(t => t.Project is not null && t.Kind is RequestTarget.Run or RequestTarget.Watch || (t is { Kind: RequestTarget.Debugged, Project: not null } && !Debugger.IsAttached));
        if (target?.Project is not { } project)
        {
            return; // nothing runs: what was said about the last app still helps
        }

        var service = TelemetryService(project);
        if (!_telemetryRuns.TryGetValue(project, out var own))
        {
            var debugged = target.Kind == RequestTarget.Debugged;
            _telemetryOffer = () => RestartForTelemetryAsync(project, debugged);
            OpenTelemetry.SetMessage(
                Localizer.Format("msg.telemetry.startedBefore", "{0} started before this window opened, so it doesn't send its telemetry here.", service),
                Localizer.Format("msg.telemetry.restart", "Restart {0}", service));
        }
        else if (own is not null)
        {
            _telemetryOffer = null;
            OpenTelemetry.SetMessage(Localizer.Format("msg.telemetry.ownEndpoint", "{0} sends its telemetry to {1}, as its settings say. Remove that address (OTEL_EXPORTER_OTLP_ENDPOINT) to see it here.", service, own), null, service);
        }
        else if (!OpenTelemetry.HasReceivedFrom(service))
        {
            _ = ExplainMissingTelemetryAsync(project, service);
        }
        else
        {
            _telemetryOffer = null;
            OpenTelemetry.SetMessage(null, null);
        }
    }

    /// <summary>An app that got the address but can't use it: one without OpenTelemetry, or without its OTLP exporter.</summary>
    private async Task ExplainMissingTelemetryAsync(string project, string service)
    {
        ProjectPackages? packages;
        try
        {
            packages = await PackagesOfAsync(project, _lifetime.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or JsonRpcConnectionLostException or InvalidOperationException or OperationCanceledException)
        {
            return;
        }

        // Package names that aren't known yet (not restored) say nothing.
        if (packages is not { Restored: true } || OpenTelemetry.Receiver is null || OpenTelemetry.HasReceivedFrom(service) || !_telemetryRuns.ContainsKey(project))
        {
            return;
        }

        var ids = packages.Packages.Select(p => p.Id).Concat(packages.Transitive.Select(t => t.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ids.Contains(TelemetrySetup.ExporterPackage))
        {
            _telemetryOffer = null;
            OpenTelemetry.SetMessage(null, null);
        }
        else if (ids.Contains("OpenTelemetry") || ids.Contains("OpenTelemetry.Api"))
        {
            _telemetryOffer = null;
            OpenTelemetry.SetMessage(Localizer.Format("msg.telemetry.noExporter", "{0} uses OpenTelemetry without its OTLP exporter, so nothing arrives. Add the package {1} and call UseOtlpExporter() where the app sets OpenTelemetry up.", service, TelemetrySetup.ExporterPackage), null, service);
        }
        else
        {
            var canSetUp = Path.GetExtension(project).Equals(".csproj", StringComparison.OrdinalIgnoreCase);
            _telemetryOffer = canSetUp ? () => SetUpTelemetryAsync(project) : null;
            OpenTelemetry.SetMessage(
                Localizer.Format("msg.telemetry.notUsed", "{0} doesn't use OpenTelemetry, so nothing arrives from it.", service),
                canSetUp ? Localizer.Get("msg.telemetry.setUp", "Set Up OpenTelemetry…") : null,
                service);
        }
    }

    private async Task RestartForTelemetryAsync(string project, bool debugged)
    {
        if (debugged)
        {
            await RestartDebuggingAsync().ConfigureAwait(true);
            return;
        }

        var hotReload = false;
        foreach (var program in Runs.Running.Where(p => !p.HasExited && SolutionPaths.PathComparer.Equals(p.Project, project)).ToList())
        {
            hotReload |= program.HotReload is not null;
            await program.StopAsync().ConfigureAwait(true);
        }

        await StartWithoutDebuggingAsync(project, hotReload).ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ Set Up OpenTelemetry

    /// <summary>
    /// Adds OpenTelemetry to an app: the packages and the lines where it creates its builder, shown first. A file whose
    /// builder isn't found gets no lines: the user is told, with the lines to put there.
    /// </summary>
    public async Task SetUpTelemetryAsync(string project)
    {
        var (file, plan) = await TelemetryPlanAsync(project).ConfigureAwait(true);
        if (file is null || plan is null)
        {
            Workbench.Notifications.Warning(Localizer.Format("msg.telemetry.noBuilder", "{0} has no Program.cs that creates its builder with WebApplication.CreateBuilder or Host.CreateApplicationBuilder, so OpenTelemetry can't be set up in it automatically.", TelemetryService(project)));
            return;
        }

        List<(string Id, string Version)> packages = [];
        string? central = null;
        try
        {
            var installed = await PackagesOfAsync(project, _lifetime.Token).ConfigureAwait(true);
            central = installed is { CentralPackageManagement: true } ? installed.CentralPackagesFile : null;
            foreach (var id in plan.Packages.Where(id => installed?.Packages.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) != true))
            {
                var details = await Packages.DetailsAsync(id, prerelease: false, null, null, _lifetime.Token, installed?.TargetFrameworks ?? []).ConfigureAwait(true);
                packages.Add((details.Id, details.Version));
            }
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or JsonRpcConnectionLostException or InvalidOperationException or IOException or HttpRequestException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.telemetry.noPackages", "The OpenTelemetry packages can't be read from the package sources: {0}", ex.Message));
            return;
        }

        var edit = new WorkspaceEdit([new TextDocumentEdit(new OptionalVersionedTextDocumentIdentifier(DocumentUris.FromPath(file), null),
            [.. plan.Insertions.Select(i => new TextEdit(new LanguageServices.Protocol.Range(new Position(i.Line, 0), new Position(i.Line, 0)), i.Text))])]);
        var apply = Localizer.Get("msg.refactoring.apply", "Apply");
        List<DetailLine> lines =
        [
            .. packages.Count == 0 ? [] : new[] { new DetailLine(project, "header") },
            .. packages.Select(p => new DetailLine($"+ {p.Id}{(central is null ? " " + p.Version : string.Empty)}", "added")),
            .. central is null || packages.Count == 0 ? [] : new[] { new DetailLine(central, "header") }.Concat(packages.Select(p => new DetailLine($"+ {p.Id} {p.Version}", "added"))),
            .. await PreviewAsync(edit).ConfigureAwait(true),
        ];
        var choice = await Dialogs.ShowAsync(new DialogRequest(
            Localizer.Get("msg.telemetry.setUpTitle", "Set Up OpenTelemetry"),
            Localizer.Format("msg.telemetry.setUpText", "Adds these packages and lines to {0}. It then exports its traces, logs and metrics while OTEL_EXPORTER_OTLP_ENDPOINT is set, as Codalus IDE does while this window is open, and nothing otherwise.", TelemetryService(project)),
            [apply, Localizer.Get("msg.refactoring.cancel", "Cancel")])
        {
            Details = lines,
        }).ConfigureAwait(true);
        if (choice.Button != apply)
        {
            return;
        }

        try
        {
            foreach (var (id, version) in packages)
            {
                await Packages.InstallAsync([new PackageEditTarget(project)], id, version, versionOverride: false, _lifetime.Token).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or JsonRpcConnectionLostException or InvalidOperationException or IOException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.telemetry.notInstalled", "The OpenTelemetry packages could not be added to {0}: {1}", TelemetryService(project), ex.Message));
            return;
        }

        if (!await ApplyWorkspaceEditAsync(edit).ConfigureAwait(true))
        {
            return;
        }

        // The comment above the lines, after the blank line and below the usings that were added.
        var added = new Position(plan.Insertions[^1].Line + 1 + plan.Insertions.SkipLast(1).Sum(i => i.Text.Count(c => c == '\n')), 0);
        await OpenLocationWithHistoryAsync(new Location(DocumentUris.FromPath(file), new LanguageServices.Protocol.Range(added, added))).ConfigureAwait(true);
        var debugged = Debugger.IsActive;
        _telemetryOffer = () => RestartForTelemetryAsync(project, debugged && Debugger.IsActive);
        OpenTelemetry.SetMessage(
            Localizer.Format("msg.telemetry.isSetUp", "OpenTelemetry is set up in {0}. Start it again to see its telemetry here.", TelemetryService(project)),
            Localizer.Format("msg.telemetry.restart", "Restart {0}", TelemetryService(project)),
            TelemetryService(project));
    }

    /// <summary>The project's file that creates the app's builder (Program.cs first, else another next to the project), and what it gets.</summary>
    private async Task<(string? File, TelemetrySetupPlan? Plan)> TelemetryPlanAsync(string project)
    {
        var folder = Path.GetDirectoryName(project)!;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs").OrderByDescending(f => Path.GetFileName(f).Equals("Program.cs", StringComparison.OrdinalIgnoreCase)).ThenBy(f => f, StringComparer.Ordinal))
            {
                var text = OpenTextOf(file) ?? (await TextFiles.ReadAsync(file, _lifetime.Token).ConfigureAwait(true)).Text;
                if (TelemetrySetup.Plan(text) is { } plan)
                {
                    return (file, plan);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return (null, null);
    }

    // ------------------------------------------------------------------ Go to Source

    private static string? Attribute(IReadOnlyList<TelemetryValue> attributes, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
        {
            if (attributes.FirstOrDefault(a => a.Name == name) is { Value.Length: > 0 } found)
            {
                return found.Value;
            }
        }

        return null;
    }

    /// <summary>Whether the attributes name a file, a function, an endpoint's route or a log's class (OpenTelemetry's names, new and old).</summary>
    private bool CanGoToTelemetrySource(IReadOnlyList<TelemetryValue> attributes) =>
        TelemetryFile(attributes) is not null
        || (Solutions.IsOpen && (TelemetrySymbol(attributes) is not null || TelemetryEndpoint(attributes) is not null));

    /// <summary>The line the attributes name: where an exception was thrown, by its stack trace's first line of a file that's here, else the code's own attributes.</summary>
    private static (string File, int Line)? TelemetryFile(IReadOnlyList<TelemetryValue> attributes)
    {
        foreach (System.Text.RegularExpressions.Match frame in StackFrameFile().Matches(Attribute(attributes, "exception.stacktrace") ?? string.Empty))
        {
            if (File.Exists(frame.Groups["file"].Value) && int.TryParse(frame.Groups["line"].Value, CultureInfo.InvariantCulture, out var thrown))
            {
                return (frame.Groups["file"].Value, Math.Max(0, thrown - 1));
            }
        }

        return Attribute(attributes, "code.file.path", "code.filepath") is { } file && File.Exists(file)
            ? (file, int.TryParse(Attribute(attributes, "code.line.number", "code.lineno"), CultureInfo.InvariantCulture, out var number) ? Math.Max(0, number - 1) : 0)
            : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@" in (?<file>[^\r\n]+):line (?<line>\d+)")]
    private static partial System.Text.RegularExpressions.Regex StackFrameFile();

    /// <summary>The function or class the attributes name, with its namespace.</summary>
    private static string? TelemetrySymbol(IReadOnlyList<TelemetryValue> attributes)
    {
        var function = Attribute(attributes, "code.function.name", "code.function");
        if (function is not null)
        {
            return Attribute(attributes, "code.namespace") is { } type && !function.StartsWith(type + ".", StringComparison.Ordinal) ? type + "." + function : function;
        }

        // The frameworks' own categories have no source here.
        return Attribute(attributes, OpenTelemetryViewModel.CategoryAttribute) is { } category
            && !category.StartsWith("Microsoft.", StringComparison.Ordinal) && !category.StartsWith("System.", StringComparison.Ordinal)
            ? category : null;
    }

    private AspNetEndpoint? TelemetryEndpoint(IReadOnlyList<TelemetryValue> attributes) =>
        Attribute(attributes, "http.route") is { } route
            ? Endpoints.Endpoints.FirstOrDefault(e => e.Route.Trim('/').Equals(route.Trim('/'), StringComparison.OrdinalIgnoreCase)
                && (Attribute(attributes, "http.request.method", "http.method") is not { } method || e.HttpMethod.Length == 0 || e.HttpMethod.Contains(method, StringComparison.OrdinalIgnoreCase)))
              ?? Endpoints.Endpoints.FirstOrDefault(e => e.Route.Trim('/').Equals(route.Trim('/'), StringComparison.OrdinalIgnoreCase))
            : null;

    private async Task GoToTelemetrySourceAsync(IReadOnlyList<TelemetryValue> attributes)
    {
        if (TelemetryFile(attributes) is { } place)
        {
            await OpenAtAsync(place.File, place.Line, 0).ConfigureAwait(true);
        }
        else if (TelemetryEndpoint(attributes) is { } endpoint)
        {
            await OpenLocationWithHistoryAsync(endpoint.Location).ConfigureAwait(true);
        }
        else if (TelemetrySymbol(attributes) is { } symbol)
        {
            try
            {
                var (path, line, column) = await FindSymbolAsync(symbol, null, _lifetime.Token).ConfigureAwait(true);
                await OpenAtAsync(path, line, column).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IdeToolException or OperationCanceledException or JsonRpcRemoteException or JsonRpcConnectionLostException)
            {
                StatusBar.ShowMessage(Localizer.Format("msg.telemetry.noSource", "{0} isn't in this solution's code.", symbol), TimeSpan.FromSeconds(6));
            }
        }

        Task OpenAtAsync(string path, int line, int column) =>
            OpenLocationWithHistoryAsync(new Location(DocumentUris.FromPath(path), new LanguageServices.Protocol.Range(new Position(line, column), new Position(line, column))));
    }

    // ------------------------------------------------------------------ the agents' tool

    private async Task<IdeToolResult> AppTelemetryToolAsync(JsonElement args, CancellationToken cancellationToken)
    {
        if (!Profiling.IsAvailable)
        {
            return IdeToolResult.Error("The diagnostics host (codalus-diaghost) isn't installed with this IDE, so it can't receive OpenTelemetry.");
        }

        ShowOpenTelemetry(focus: false);
        await OpenTelemetry.OpenAsync().ConfigureAwait(true);
        if (OpenTelemetry.Receiver is not { } receiver)
        {
            return IdeToolResult.Error("The OpenTelemetry window can't receive: " + OpenTelemetry.Message);
        }

        var count = Math.Clamp(Int(args, "count") ?? 20, 1, 100);
        var service = Str(args, "service") is { Length: > 0 } s ? s : null;
        var search = Str(args, "search") is { Length: > 0 } q ? q : null;
        var errors = Bool(args, "errors") == true;
        string text;
        try
        {
            text = Str(args, "trace") is { Length: > 0 } trace ? await TelemetryText.TraceAsync(receiver, trace.Trim(), cancellationToken).ConfigureAwait(true)
                : Str(args, "show") switch
                {
                    "logs" => await TelemetryText.LogsAsync(receiver, service, search, errors, count, cancellationToken).ConfigureAwait(true),
                    "metrics" => await TelemetryText.MetricsAsync(receiver, service, search, count, cancellationToken).ConfigureAwait(true),
                    null or "" or "traces" => await TelemetryText.TracesAsync(receiver, service, search, errors, count, cancellationToken).ConfigureAwait(true),
                    var other => throw new IdeToolException($"'{other}' isn't traces, logs or metrics."),
                };
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonRpcConnectionLostException or JsonRpcRemoteException)
        {
            return IdeToolResult.Error("The OpenTelemetry window stopped receiving: " + ex.Message);
        }

        ExplainTelemetry();
        if (text.Length > 0)
        {
            return new(text);
        }

        var latest = receiver.Latest;
        return latest is { Spans: 0, Logs: 0, Metrics: 0 }
            ? new("Nothing arrived yet. " + (OpenTelemetry.Message ?? "Start the program with run_project or debug_start while the OpenTelemetry window is open (it is now), make it do some work, then call app_telemetry again; exporters send every second."))
            : new($"Nothing matches. Received so far: {latest.Traces} traces, {latest.Logs} logs and {latest.Metrics} metrics from {string.Join(", ", latest.Services)}.");
    }
}
