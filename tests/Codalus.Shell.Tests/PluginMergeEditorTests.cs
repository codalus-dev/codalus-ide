using Avalonia.Headless.XUnit;
using Codalus.Plugins.Protocol;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Tests;

/// <summary>The merge editor a plugin opens for a conflict (plugin API 1.8.0, <c>IWindow.ShowMergeEditorAsync</c>).</summary>
public sealed class PluginMergeEditorTests
{
    private static ShowMergeEditorParams Request(ShellFixture f, string @base = "a\nold\nz\nq\n", string current = "a\nmine\nz\nq\n", string incoming = "a\ntheirs\nz\nQ\n") =>
        new("contoso.scm", Path.Combine(f.UserData, "Greeter.cs"), @base, current, incoming, "yours", "changeset 57");

    private static MergeEditorDocument? Open(ShellFixture f) => f.Shell.Layout.Documents.OfType<MergeEditorDocument>().SingleOrDefault();

    [AvaloniaFact]
    public async Task It_merges_what_does_not_overlap_and_gives_the_accepted_text()
    {
        await using var f = ShellFixture.Create();
        var merging = new PluginPrompts(f.Shell).ShowMergeEditorAsync(Request(f), CancellationToken.None);
        await ShellFixture.PumpUntil(() => Open(f) is not null);
        var vm = Open(f)!.ViewModel;

        Assert.Equal(("Current: yours", "Incoming: changeset 57"), (vm.CurrentTitle, vm.IncomingTitle));
        Assert.Single(vm.Conflicts);
        Assert.Equal("a\nold\nz\nQ\n", vm.Result.Text); // the server's Q is in already
        vm.Accept("both");
        await vm.AcceptAsync();

        Assert.Equal("a\nmine\ntheirs\nz\nQ\n", await merging);
        Assert.Null(Open(f));
        Assert.False(File.Exists(vm.Path)); // the plugin writes the file, not the IDE
    }

    [AvaloniaFact]
    public async Task Line_endings_do_not_conflict_and_the_result_has_the_current_versions()
    {
        await using var f = ShellFixture.Create();
        var merging = new PluginPrompts(f.Shell).ShowMergeEditorAsync(Request(f, current: "a\r\nmine\r\nz\r\nq\r\n"), CancellationToken.None);
        await ShellFixture.PumpUntil(() => Open(f) is not null);
        var vm = Open(f)!.ViewModel;

        Assert.Single(vm.Conflicts);
        Assert.Equal("CRLF", vm.LineEndingName);
        vm.Accept("incoming");
        await vm.AcceptAsync();
        Assert.Equal("a\r\ntheirs\r\nz\r\nQ\r\n", await merging);
    }

    [AvaloniaFact]
    public async Task Closing_the_tab_gives_null_and_asking_again_keeps_the_open_ones_work()
    {
        await using var f = ShellFixture.Create();
        var prompts = new PluginPrompts(f.Shell);
        var merging = prompts.ShowMergeEditorAsync(Request(f), CancellationToken.None);
        await ShellFixture.PumpUntil(() => Open(f) is not null);
        var document = Open(f)!;
        document.ViewModel.Accept("current");

        var again = prompts.ShowMergeEditorAsync(Request(f), CancellationToken.None);
        await ShellFixture.PumpUntil(() => again.IsCompleted);
        Assert.Null(await again);
        Assert.Same(document, Open(f));
        Assert.True(document.ViewModel.IsModified);
        Assert.False(merging.IsCompleted);

        f.Shell.Layout.CloseDocument(document);
        await ShellFixture.PumpUntil(() => merging.IsCompleted);
        Assert.Null(await merging);
    }

    [AvaloniaFact]
    public async Task Cancelling_closes_the_tab()
    {
        await using var f = ShellFixture.Create();
        using var cancel = new CancellationTokenSource();
        var merging = new PluginPrompts(f.Shell).ShowMergeEditorAsync(Request(f), cancel.Token);
        await ShellFixture.PumpUntil(() => Open(f) is not null);

        await cancel.CancelAsync();
        await ShellFixture.PumpUntil(() => merging.IsCompleted && Open(f) is null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => merging);
    }
}
