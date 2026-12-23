using System.Globalization;
using System.Text.RegularExpressions;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Build;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Previewer;

namespace Codalus.Shell;

/// <summary>
/// A Godot game's live tools (M77b, ADR 0141): debugging a Godot game (<c>F5</c>) gives GDScript's debugger a live
/// session (<see cref="LiveSession.Listen"/>) it connects to as the game's agent, so the Live Visual Tree shows the
/// game's scene tree, the Live Property Explorer its nodes' properties (changed live), picking selects a node clicked in
/// the game, and Go to Scene opens the node in its <c>.tscn</c>. Saving a script, a scene or a resource of the game
/// applies it to the running game (Hot Reload, with <c>debug.hotReload</c> on): a script reloads, a resource reloads,
/// and a scene's changes reach its running instances; what can't be applied is an Error List row with a restart offer.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>The code of a scene edit Hot Reload couldn't apply to the running game.</summary>
    public const string GodotHotReloadCode = "GODOT0100";

    /// <summary>The Godot game the live tools are connected to (its folder), or null for another app's.</summary>
    private volatile string? _liveGodotGame;

    /// <summary>The last Hot Reload of a Godot game's file, for tests: the file and what happened.</summary>
    public (string Path, LiveReloadResult Result)? LastGodotReload { get; private set; }

    /// <summary>
    /// A Godot game about to start under the debugger (<see cref="Codalus.Workbench.Debugging.DebugService.GodotLive"/>,
    /// any thread): a new live session, which replaces the last run's, and where GDScript's debugger connects to it.
    /// </summary>
    private (int Port, string Token)? StartGodotLive(GodotGameLaunch game)
    {
        if (!Workbench.Settings.GetBoolean(LiveVisualTreeSetting, true))
        {
            return null;
        }

        var session = LiveSession.Listen();
        var previous = Interlocked.Exchange(ref _live, session);
        _liveProject = null;
        _liveGodotGame = game.GameDirectory;
        Ui.Post(() => LiveTree.IsGodot = true);
        session.Connected += (_, _) => Ui.Post(() =>
        {
            if (ReferenceEquals(Live, session))
            {
                _xamlReloadRows.Clear();
                ShowLiveRows();
                _ = LiveTree.RefreshAsync();
            }
        });
        session.Disconnected += (_, _) => Ui.Post(() =>
        {
            if (ReferenceEquals(Live, session))
            {
                _ = LiveTree.RefreshAsync();
            }
        });
        session.Picked += (_, e) => Ui.Post(() => _ = LiveTree.SelectAsync(e.Element));
        if (previous is not null)
        {
            _ = previous.DisposeAsync().AsTask();
        }

        return (session.Port, session.Token);
    }

    // ------------------------------------------------------------------ Go to Scene

    /// <summary>Opens the node's scene file (<paramref name="path"/>: the scene's <c>res://</c> path and the node's path in it) at its <c>[node]</c>.</summary>
    private async Task GoToSceneAsync(string game, LivePath path)
    {
        var scene = path.WindowType;
        var file = Path.GetFullPath(Path.Combine(game, scene.StartsWith("res://", StringComparison.Ordinal) ? scene["res://".Length..] : scene));
        if (!File.Exists(file))
        {
            StatusBar.ShowMessage(Localizer.Format("msg.godotLive.noScene", "The node's scene, {0}, isn't in the game's folder.", scene), TimeSpan.FromSeconds(6));
            return;
        }

        // The agent's steps are the node names from the scene's root (the first field of a step; Godot's names have no ':' or '/').
        var nodePath = path.Steps.Count == 0 ? "." : string.Join('/', path.Steps.Select(s => s.Type));
        var line = await Task.Run(() => TryRead(file) is { } text ? SceneNodeLine(text, nodePath) : 0).ConfigureAwait(true);
        // Opened without a position: a new tab moves its caret there once its view is made, which would drop the selection.
        if (await OpenFileAsync(file, preview: false).ConfigureAwait(true) is { } editor
            && line > 0 && await editor.ControllerAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true) is { } controller)
        {
            var document = editor.Model.Text;
            var at = document.GetLineByNumber(Math.Clamp(line, 1, document.LineCount));
            controller.Editor.Select(at.Offset, at.Length);
            controller.Editor.ScrollTo(line, 1);
        }
        else if (line == 0)
        {
            StatusBar.ShowMessage(Localizer.Format("msg.godotLive.nodeNotInScene", "{0} has no node {1}: the game's code made it, or the file changed since the game started.", Path.GetFileName(file), nodePath), TimeSpan.FromSeconds(6));
        }
    }

    /// <summary>The line (1-based) of the <c>[node]</c> whose path from the scene's root is <paramref name="nodePath"/> (<c>.</c>: the root); 0 when none.</summary>
    internal static int SceneNodeLine(string text, string nodePath)
    {
        foreach (Match match in SceneNodeRegex().Matches(text))
        {
            var name = match.Groups["name"].Value;
            var parent = match.Groups["parent"].Success ? match.Groups["parent"].Value : null;
            var path = parent is null ? "." : parent == "." ? name : parent + "/" + name;
            if (path == nodePath)
            {
                return text.AsSpan(0, match.Index).Count('\n') + 1;
            }
        }

        return 0;
    }

    [GeneratedRegex(@"^\[node\s+name=""(?<name>[^""]*)""(?:[^\]\n]*?\sparent=""(?<parent>[^""]*)"")?", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SceneNodeRegex();

    // ------------------------------------------------------------------ Hot Reload

    /// <summary>The files of a Godot game that Hot Reload applies to it while it runs.</summary>
    private static bool IsGodotReloadable(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".gd" or ".tscn" or ".tres" or ".gdshader" or ".gdshaderinc";

    /// <summary>Whether a save of <paramref name="path"/> goes to the running Godot game (its folder's script, scene or resource).</summary>
    private bool GodotHotReloadTakes(string path) =>
        _liveGodotGame is { } game && IsGodotReloadable(path) && Live is { IsConnected: true }
        && Workbench.Settings.GetBoolean(DebugHotReloadSetting, true)
        && Path.GetFullPath(path).StartsWith(game + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private void OnSavedForGodotHotReload(string path)
    {
        if (GodotHotReloadTakes(path) && Live is { } session)
        {
            _ = ApplyGodotAsync(session, path);
        }
    }

    /// <summary>Applies the saved file to the running game, and says how it went: the status bar, the Error List, a restart offer.</summary>
    public async Task<LiveReloadResult?> ApplyGodotAsync(LiveSession session, string path)
    {
        var name = Path.GetFileName(path);
        try
        {
            var text = await File.ReadAllTextAsync(path).ConfigureAwait(true);
            var result = await session.ReloadAsync("-", "-", "-", false, text, CancellationToken.None, path).ConfigureAwait(true);
            return ReportGodot(path, result);
        }
        catch (Exception ex) when (ex is PreviewerException or IOException or UnauthorizedAccessException)
        {
            StatusBar.ShowMessage(Localizer.Format("msg.godotLive.failed", "Hot Reload: {0} wasn't applied to the game: {1}", name, ex.Message), TimeSpan.FromSeconds(8));
            return null;
        }
    }

    private LiveReloadResult ReportGodot(string path, LiveReloadResult result)
    {
        var name = Path.GetFileName(path);
        LastGodotReload = (path, result);
        _xamlReloadRows.Remove(path);
        switch (result.Outcome)
        {
            case LiveReloadOutcome.Applied:
                var scene = path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase);
                StatusBar.ShowMessage(!scene
                    ? Localizer.Format("msg.godotLive.applied", "Hot Reload: {0} reloaded in the running game.", name)
                    : result.Count == 1
                        ? Localizer.Format("msg.godotLive.sceneAppliedOne", "Hot Reload: {0} applied to the running game (1 change).", name)
                    : result.Count > 0
                        ? Localizer.Format("msg.godotLive.sceneApplied", "Hot Reload: {0} applied to the running game ({1} changes).", name, result.Count.ToString(CultureInfo.CurrentCulture))
                        : Localizer.Format("msg.godotLive.sceneNothing", "Hot Reload: {0} reloaded; nothing of it that runs now changed.", name), TimeSpan.FromSeconds(6));
                break;
            case LiveReloadOutcome.Failed when path.EndsWith(".gd", StringComparison.OrdinalIgnoreCase):
                // A script that doesn't parse: the game keeps its old code, and the language service lists the error.
                StatusBar.ShowMessage(Localizer.Format("msg.godotLive.scriptErrors", "Hot Reload: {0} wasn't applied to the game: it has errors (line {1}). The game keeps its old code.",
                    name, Math.Max(1, result.Line).ToString(CultureInfo.CurrentCulture)), TimeSpan.FromSeconds(8));
                break;
            case LiveReloadOutcome.Failed:
                var line = Math.Max(1, result.Line);
                var column = Math.Max(1, result.Column);
                var message = Localizer.Format("msg.godotLive.rude", "This scene edit can't all be applied to the running game; restart it to apply it. {0}", result.Message);
                _xamlReloadRows[path] = new ErrorListRow("warning", GodotHotReloadCode, message, string.Empty, name, line, column, path, new Position(line - 1, column - 1));
                var restart = Localizer.Get("action.debugHotReload.restart", "Restart");
                _ = Workbench.Notifications.Warning(message, restart).Result.ContinueWith(t =>
                {
                    if (t.Result == restart)
                    {
                        Ui.Post(() => _ = RestartLiveAppAsync());
                    }
                }, TaskScheduler.Default);
                break;
        }

        ShowLiveRows();
        return result;
    }
}
