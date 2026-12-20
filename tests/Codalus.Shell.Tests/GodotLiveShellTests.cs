using System.Net.Sockets;
using System.Text;
using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Build;
using Codalus.Workbench.Previewer;

namespace Codalus.Shell.Tests;

/// <summary>
/// A Godot game's live tools in the headless shell (M77b, ADR 0141), with a stand-in for GDScript's debugger, the game's
/// agent: debugging the game opens a live session the agent connects to, the Live Visual Tree shows the game's nodes, Go
/// to Scene opens a node's <c>[node]</c> in its <c>.tscn</c>, and saving a script or a scene sends it to the game, with a
/// restart offer in the Error List for what the running game can't take. <c>GodotLiveTests</c> runs the real agent in a
/// real Godot.
/// </summary>
public sealed class GodotLiveShellTests
{
    private const string Scene = """
        [gd_scene load_steps=2 format=3]

        [ext_resource type="Script" path="res://main.gd" id="1_main"]

        [node name="Main" type="Node2D"]
        script = ExtResource("1_main")

        [node name="Player" type="Node2D" parent="."]
        position = Vector2(10, 20)

        [node name="Score" type="Label" parent="Player"]
        text = "0"

        """;

    [Fact]
    public void A_nodes_line_is_its_node_header_in_the_scene()
    {
        Assert.Equal(5, ShellHost.SceneNodeLine(Scene, "."));
        Assert.Equal(8, ShellHost.SceneNodeLine(Scene, "Player"));
        Assert.Equal(11, ShellHost.SceneNodeLine(Scene, "Player/Score"));
        Assert.Equal(0, ShellHost.SceneNodeLine(Scene, "Score"));
        Assert.Equal(0, ShellHost.SceneNodeLine(Scene, "Player/Missing"));

        // An instance's node and attributes in another order.
        const string instanced = "[node name=\"Main\" type=\"Node\"]\n\n[node name=\"Enemy\" parent=\".\" instance=ExtResource(\"2\")]\n\n[node parent=\"Enemy\" name=\"Gun\" type=\"Node2D\"]\n";
        Assert.Equal(3, ShellHost.SceneNodeLine(instanced, "Enemy"));
    }

    [AvaloniaFact]
    public async Task A_debugged_games_nodes_reach_the_live_tree_and_its_saves_reach_the_game()
    {
        await using var f = ShellFixture.Create();
        var game = Path.Combine(f.UserData, "work", "Contoso Game");
        Directory.CreateDirectory(game);
        await File.WriteAllTextAsync(Path.Combine(game, "project.godot"), "config_version=5\n\n[application]\n\nrun/main_scene=\"res://main.tscn\"\n", TestContext.Current.CancellationToken);
        var sceneFile = Path.Combine(game, "main.tscn");
        await File.WriteAllTextAsync(sceneFile, Scene, TestContext.Current.CancellationToken);
        var script = Path.Combine(game, "main.gd");
        await File.WriteAllTextAsync(script, "extends Node2D\n", TestContext.Current.CancellationToken);

        // The debugger asks for a live session as it starts the game; the IDE's tree is the game's from then on.
        var live = f.Shell.Debugger.GodotLive?.Invoke(new GodotGameLaunch(game, CSharp: false));
        Assert.NotNull(live);
        await ShellFixture.PumpUntil(() => f.Shell.LiveTree.IsGodot, seconds: 10);
        Assert.Equal("Go to Scene", f.Shell.LiveTree.GoToName);

        using var agent = new TcpClient();
        await agent.ConnectAsync(System.Net.IPAddress.Loopback, live.Value.Port, TestContext.Current.CancellationToken);
        var stream = agent.GetStream();
        var reader = new StreamReader(stream, Encoding.UTF8);
        var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var reloads = new List<string>();
        var answering = Task.Run(async () =>
        {
            await writer.WriteLineAsync("hello\t" + live.Value.Token);
            while (await reader.ReadLineAsync(TestContext.Current.CancellationToken) is { } line)
            {
                var parts = line.Split('\t');
                var reply = parts[1] switch
                {
                    "windows" => "ok\t1\u001fres://main.tscn\u001fWindow",
                    "tree" => "ok\t1\u001f0\u001fWindow\u001froot\u001f0\u001e2\u001f1\u001fNode2D\u001fMain\u001f0\u001e3\u001f2\u001fNode2D\u001fPlayer\u001f0\u001e4\u001f3\u001fLabel\u001fScore\u001f0",
                    "props" => "ok\ttext\u001f0\u001fString\u001fLabel\u001f0",
                    "path" => parts[2] switch
                    {
                        "4" => "ok\tres://main.tscn\tPlayer/Score",
                        "2" => "ok\tres://main.tscn\t",
                        _ => "ok\tres://elsewhere.tscn\tPlayer",
                    },
                    "reload" => Reload(parts),
                    _ => "ok\t",
                };
                await writer.WriteLineAsync(parts[0] + "\t" + reply);
            }
        }, TestContext.Current.CancellationToken);

        string Reload(string[] parts)
        {
            var path = parts[^1];
            lock (reloads)
            {
                reloads.Add(Path.GetFileName(path));
            }

            var text = Encoding.UTF8.GetString(Convert.FromBase64String(parts[^2]));
            return path.EndsWith(".tscn", StringComparison.Ordinal)
                ? "ok\tfailed\t11\t1\t1 changes applied; a restart applies the rest: a signal connection changed."
                : text.Contains("func (", StringComparison.Ordinal) ? "ok\tfailed\t4\t6\tExpected function name after \"func\"."
                : "ok\tapplied\t1";
        }

        await ShellFixture.PumpUntil(() => f.Shell.Live is { IsConnected: true }, seconds: 30);
        var tree = f.Shell.LiveTree;
        await ShellFixture.PumpUntil(() => tree.Roots.Count > 0 && tree.Roots[0].SelfAndDescendants().Any(n => n.Name == "Score"), seconds: 30, () => "The tree stayed empty: " + tree.Message);
        Assert.Equal("Window", tree.Roots[0].Type);

        // Go to Scene: the node's [node] header in its scene; the scene's root at the scene's first node.
        await f.Shell.GoToXamlAsync(tree.Roots[0].SelfAndDescendants().First(n => n.Name == "Score"));
        var afterGoTo = f.Shell.StatusBar.DisplayMessage;
        var editor = f.Shell.ActiveEditor;
        Assert.NotNull(editor);
        Assert.Equal(Path.GetFullPath(sceneFile), Path.GetFullPath(editor.Model.Path));
        await ShellFixture.PumpUntil(() => editor.Controller?.Editor.SelectedText.StartsWith("[node name=\"Score\"", StringComparison.Ordinal) == true, seconds: 30,
            () => $"Selected: '{editor.Controller?.Editor.SelectedText}', controller {editor.Controller is not null}, caret {editor.Controller?.Editor.CaretOffset}, status '{afterGoTo}'");
        await f.Shell.GoToXamlAsync(tree.Roots[0].SelfAndDescendants().First(n => n.Name == "Main"));
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Controller?.Editor.SelectedText.StartsWith("[node name=\"Main\"", StringComparison.Ordinal) == true, seconds: 30);

        // A node of a scene that isn't in the game's folder says so.
        await f.Shell.GoToXamlAsync(tree.Roots[0].SelfAndDescendants().First(n => n.Name == "Player"));
        Assert.Contains("elsewhere.tscn", f.Shell.StatusBar.DisplayMessage, StringComparison.Ordinal);

        // Saving the script sends it to the game, which reloads it.
        await f.Shell.OpenFileAsync(script, preview: false, null);
        f.Shell.ActiveEditor!.Model.Text.Insert(f.Shell.ActiveEditor.Model.Text.TextLength, "\nfunc word():\n\treturn \"after\"\n");
        await f.Shell.SaveActiveDocumentAsync();
        await ShellFixture.PumpUntil(() => f.Shell.LastGodotReload?.Path == script, seconds: 30);
        Assert.Equal(LiveReloadOutcome.Applied, f.Shell.LastGodotReload!.Value.Result.Outcome);
        Assert.Contains("main.gd reloaded", f.Shell.StatusBar.DisplayMessage, StringComparison.Ordinal);

        // A script that doesn't parse isn't applied: the status bar says where, with no restart offer (the game keeps its code).
        var notifications = f.Shell.Workbench.Notifications.Items.Count;
        f.Shell.ActiveEditor!.Model.Text.Insert(f.Shell.ActiveEditor.Model.Text.TextLength, "\nfunc (\n");
        await f.Shell.SaveActiveDocumentAsync();
        await ShellFixture.PumpUntil(() => f.Shell.LastGodotReload is { Result.Outcome: LiveReloadOutcome.Failed }, seconds: 30);
        Assert.Contains("main.gd wasn't applied to the game: it has errors (line 4)", f.Shell.StatusBar.DisplayMessage, StringComparison.Ordinal);
        Assert.Equal(notifications, f.Shell.Workbench.Notifications.Items.Count);
        Assert.DoesNotContain(f.Shell.ErrorList.LiveRows(ErrorListViewModel.XamlHotReloadSource), r => r.Code == ShellHost.GodotHotReloadCode);

        // A scene edit the running game can't all take: an Error List warning at the line, with a restart offer.
        await f.Shell.OpenFileAsync(sceneFile, preview: false, null);
        f.Shell.ActiveEditor!.Model.Text.Replace(f.Shell.ActiveEditor.Model.Text.Text.IndexOf("\"0\"", StringComparison.Ordinal), 3, "\"42\"");
        await f.Shell.SaveActiveDocumentAsync();
        var errors = f.Shell.ErrorList;
        await ShellFixture.PumpUntil(() => errors.LiveRows(ErrorListViewModel.XamlHotReloadSource).Any(r => r.Code == ShellHost.GodotHotReloadCode), seconds: 30,
            () => "Rows: " + string.Join("; ", errors.LiveRows(ErrorListViewModel.XamlHotReloadSource).Select(r => r.Description)));
        var row = errors.LiveRows(ErrorListViewModel.XamlHotReloadSource).Single(r => r.Code == ShellHost.GodotHotReloadCode);
        Assert.Equal(("warning", 11), (row.Icon, row.Line));
        Assert.Contains("a signal connection changed", row.Description, StringComparison.Ordinal);
        Assert.Contains(f.Shell.Workbench.Notifications.Items, n => n.Message.Contains("restart it", StringComparison.Ordinal));

        // A file outside the game's folder isn't the game's: it's not sent.
        var other = Path.Combine(f.UserData, "work", "other.gd");
        await File.WriteAllTextAsync(other, "extends Node\n", TestContext.Current.CancellationToken);
        await f.Shell.OpenFileAsync(other, preview: false, null);
        f.Shell.ActiveEditor!.Model.Text.Insert(0, "# ");
        await f.Shell.SaveActiveDocumentAsync();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        ShellFixture.Pump();
        lock (reloads)
        {
            Assert.Equal(["main.gd", "main.gd", "main.tscn"], reloads);
        }

        agent.Dispose();
        await ShellFixture.PumpUntil(() => f.Shell.Live is not { IsConnected: true }, seconds: 30);
        await answering.ContinueWith(_ => { }, TaskScheduler.Default);
    }
}
