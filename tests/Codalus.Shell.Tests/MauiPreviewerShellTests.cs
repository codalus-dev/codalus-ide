using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Previewer;

namespace Codalus.Shell.Tests;

/// <summary>
/// M72a (ADR 0134) in the headless shell on samples/Maui, on every OS: the app gets MAUI's live agent (M72b, ADR 0135),
/// and a MAUI page's <c>.xaml</c> goes to the MAUI
/// previewer. The library's page builds the library and renders at a phone's size with the app's styles and the theme
/// picker; a click selects in the XAML what it hits, an edit renders again and an error says its line. The app's own
/// page renders without a build of the app (its targets are a device's).
/// </summary>
public sealed class MauiPreviewerShellTests
{
    [AvaloniaFact]
    public async Task Maui_xaml_previews_selects_follows_edits_and_the_apps_own_page_needs_no_build()
    {
        var f = ShellFixture.Create();
        await using var _ = f;
        var folder = f.CopySample("Maui");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Maui.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 2 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 240);

        // M72b: the app runs with MAUI's live agent (shipped beside the previewer); the library doesn't run.
        var agent = f.Shell.LiveAgentFor(Path.Combine(folder, "TodoApp", "TodoApp.csproj"));
        Assert.Equal(Path.Combine("liveagent", PreviewService.MauiLiveAgentFileName), Path.GetRelativePath(Path.GetDirectoryName(PreviewService.ResolveMauiPreviewer()!)!, agent ?? "(none)"));
        Assert.True(File.Exists(agent), agent);

        var path = Path.Combine(folder, "MauiViews", "Views", "TodoPage.xaml");
        var document = await f.Shell.OpenFileAsync(path, preview: false, null);
        await ShellFixture.PumpUntil(() => document?.Controller is not null);
        var model = document!.Model;
        var editor = document.Controller!;

        f.Shell.ShowXamlPreview();
        var preview = f.Shell.XamlPreview;
        try
        {
            await ShellFixture.PumpUntil(() => preview.FrameCount > 0, seconds: 300);
        }
        catch (Xunit.Sdk.XunitException)
        {
            Assert.Fail($"No frame: {preview.Status} {preview.Error}\n{f.Shell.PreviewerLog.GetText()}\n{f.Shell.Builds.Channel.GetText()}");
        }

        Assert.Equal(PreviewDialect.Maui, f.Shell.PreviewedTarget?.Dialect);
        Assert.True(preview.SupportsThemes); // MAUI's app themes, light and dark
        preview.ZoomResetCommand.Execute(null);
        Assert.Equal((390d, 844d), (preview.ImageWidth, preview.ImageHeight));

        // A click on the button selects its start tag.
        var session = f.Shell.Previewer.Session!;
        PreviewPathStep[] button = [new("TodoPage", 0), new("Grid", 0), new("Grid", 0), new("Button", 0)];
        var bounds = await session.BoundsAsync(button, ShellFixture.RequestTimeout());
        Assert.NotNull(bounds);
        await f.Shell.SelectFromPreviewAsync(bounds.Value.X + bounds.Value.Width / 2, bounds.Value.Y + bounds.Value.Height / 2);
        await ShellFixture.PumpUntil(() => editor.Editor.SelectedText.StartsWith("<Button", StringComparison.Ordinal), seconds: 30);
        Assert.Contains("Clicked=\"OnAddClicked\"", editor.Editor.SelectedText, StringComparison.Ordinal);

        // The caret in the entry outlines it in the preview (the C# host's logical tree of the XAML names its path).
        await ShellFixture.PumpUntil(() => f.Shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: Codalus.LanguageServices.Protocol.WorkspaceStates.Ready }, seconds: 300);
        editor.Editor.SelectionLength = 0;
        editor.Editor.CaretOffset = model.Text.Text.IndexOf("x:Name=\"NewTitleEntry\"", StringComparison.Ordinal);
        await ShellFixture.PumpUntil(() => preview.Selection is { Width: > 100, Y: > 700 }, seconds: 90);

        // An edit shows up; an unknown property is an error with its line; fixing it renders again.
        var frames = preview.FrameCount;
        var add = model.Text.Text.IndexOf("Text=\"Add\"", StringComparison.Ordinal);
        model.Text.Replace(add, "Text=\"Add\"".Length, "Text=\"Add it\"");
        await ShellFixture.PumpUntil(() => preview.FrameCount > frames && preview.Error is null, seconds: 60);
        var grid = model.Text.Text.IndexOf("<Grid RowDefinitions", StringComparison.Ordinal);
        model.Text.Insert(grid + "<Grid".Length, " Orientation=\"Sideways\"");
        await ShellFixture.PumpUntil(() => preview.Error is not null, seconds: 60);
        Assert.Contains("Orientation", preview.Error, StringComparison.Ordinal);
        Assert.Contains("Line ", preview.Error, StringComparison.Ordinal);
        frames = preview.FrameCount;
        model.Text.Remove(grid + "<Grid".Length, " Orientation=\"Sideways\"".Length);
        await ShellFixture.PumpUntil(() => preview.Error is null && preview.FrameCount > frames, seconds: 60);

        // The app's own page: no build of the app (its targets are Android's, iOS's, Mac Catalyst's and Windows').
        var builds = f.Shell.Builds.LastBuild;
        var shell = await f.Shell.OpenFileAsync(Path.Combine(folder, "TodoApp", "AppShell.xaml"), preview: false, null);
        await ShellFixture.PumpUntil(() => shell?.Controller is not null);
        try
        {
            // The status names the file once its load succeeded; a frame alone can come before the load's error (nightly, run 52787117293).
            await ShellFixture.PumpUntil(() => f.Shell.PreviewedPath == shell!.Model.Path && preview.FrameCount > frames && preview.Status.StartsWith("AppShell.xaml:", StringComparison.Ordinal), seconds: 120);
        }
        catch (Xunit.Sdk.XunitException)
        {
            Assert.Fail($"No frame of AppShell.xaml: {preview.Status} {preview.Error}\n{f.Shell.PreviewerLog.GetText()}");
        }

        // It shows the library's page: the previewer was told where the library's build is.
        Assert.Equal(string.Empty, f.Shell.PreviewedTarget?.Assembly);
        var library = Assert.Single(f.Shell.PreviewedTarget!.Libraries);
        Assert.Equal("MauiViews.dll", Path.GetFileName(library));
        Assert.True(File.Exists(library), library);
        Assert.DoesNotContain("Could not locate type", f.Shell.PreviewerLog.GetText(), StringComparison.Ordinal);

        Assert.Same(builds, f.Shell.Builds.LastBuild);

        // The library is built again: the preview uses the new one by itself.
        session = f.Shell.Previewer.Session!;
        File.AppendAllText(Path.Combine(folder, "MauiViews", "Views", "TodoPage.xaml.cs"), "\n// changed\n");
        Assert.True((await f.Shell.Builds.BuildAsync("Rebuild", Path.Combine(folder, "MauiViews", "MauiViews.csproj"), CancellationToken.None)).Succeeded, f.Shell.Builds.Channel.GetText());
        await ShellFixture.PumpUntil(() => f.Shell.Previewer.Session is { } next && next != session && preview.Status.StartsWith("AppShell.xaml:", StringComparison.Ordinal), seconds: 60);
        Assert.Null(preview.Error);
        f.Shell.Layout.CloseToolWindow(XamlPreviewViewModel.ToolWindowId);
    }
}
