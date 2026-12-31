using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Tests;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// The AI Requests window (ADR 0162): each AI action's prompt and reply, word for word, while it runs and after, against
/// <see cref="MockModelServers"/>.
/// </summary>
public sealed class AiRequestsTests
{
    private static async Task<ShellFixture> SetUpAsync(MockHttpServer server)
    {
        var f = ShellFixture.Create(builtInPlugins: ShellFixture.PluginBin("Codalus.Plugins.OpenAI"));
        var settings = f.Shell.Workbench.Settings;
        await settings.SetAsync("ai.openai.endpoint", server.BaseUrl + "/v1", SettingScope.User, CancellationToken.None);
        await settings.SetAsync(AiService.EnabledSetting, true, SettingScope.User, CancellationToken.None);
        await settings.SetAsync(AiService.ProviderSetting, "openai", SettingScope.User, CancellationToken.None);
        await settings.SetAsync(AiService.ModelSetting, "gpt-test", SettingScope.User, CancellationToken.None);
        await f.Shell.Secrets.StoreAsync("codalus.openai", "apiKey:openai", MockModelServers.Key, CancellationToken.None);
        return f;
    }

    private static Task<AiFix?> FixAsync(ShellFixture f, string name) =>
        AiActions.FixAsync(f.Shell.Ai, Path.Combine(f.UserData, name), "csharp", "class A\n{\n    int x = y;\n}\n", 3, "CS0103", "The name 'y' does not exist", TestContext.Current.CancellationToken);

    [AvaloniaFact]
    public async Task An_action_shows_its_prompt_at_once_and_its_reply_when_it_comes()
    {
        using var release = new ManualResetEventSlim();
        await using var server = MockModelServers.OpenAI(_ =>
        {
            release.Wait(TimeSpan.FromSeconds(60)); // held until the test has seen it run
            return "```csharp\n    int x = 0;\n```";
        });
        await using var f = await SetUpAsync(server);
        await f.Shell.Workbench.Commands.ExecuteAsync("ai.requests.show", [], CancellationToken.None);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<AiRequestsView>().Any(v => v.IsEffectivelyVisible));
        var view = f.Window.GetVisualDescendants().OfType<AiRequestsView>().Single();
        var requests = f.Shell.AiRequests;
        Assert.True(requests.IsEmpty);
        Assert.False(requests.CopyCommand.CanExecute(null));

        var fixing = FixAsync(f, "Calc.cs");
        await ShellFixture.PumpUntil(() => requests.Rows.Count == 1 && view.Text.Length > 0);
        var row = requests.Rows[0];
        Assert.Equal(row, requests.Selected);
        Assert.Equal("Fix with AI: Calc.cs", row.Title);
        Assert.Contains("(gpt-test) · working…", row.Detail, StringComparison.Ordinal);
        Assert.StartsWith("Instructions\n" + AiActions.FixPrompt.ReplaceLineEndings("\n"), view.Text, StringComparison.Ordinal);
        Assert.Contains("\n\nMessage\n", view.Text, StringComparison.Ordinal);
        Assert.Contains("3 |     int x = y;", view.Text, StringComparison.Ordinal);
        Assert.EndsWith("Fix CS0103 at line 3: The name 'y' does not exist", view.Text, StringComparison.Ordinal);

        requests.Part = 1;
        Assert.Equal("Waiting for the answer…", requests.Waiting);
        Assert.False(requests.ClearCommand.CanExecute(null)); // nothing has finished

        release.Set();
        await fixing;
        await ShellFixture.PumpUntil(() => !row.IsRunning && view.Text.Length > 0 && requests.ClearCommand.CanExecute(null));
        Assert.Equal("```csharp\n    int x = 0;\n```", view.Text);
        Assert.False(requests.IsWaiting);
        Assert.Equal("check", row.Icon);

        // The next one is followed; an older one that's selected stays, with the part.
        await FixAsync(f, "Other.cs");
        await ShellFixture.PumpUntil(() => requests.Rows.Count == 2);
        Assert.Equal("Fix with AI: Other.cs", requests.Selected!.Title);
        requests.Selected = row;
        await FixAsync(f, "Third.cs");
        await ShellFixture.PumpUntil(() => requests.Rows.Count == 3);
        Assert.Equal(row, requests.Selected);
        Assert.Equal(1, requests.Part);

        requests.ClearCommand.Execute(null);
        await ShellFixture.PumpUntil(() => requests.IsEmpty && view.Text.Length == 0);
        Assert.False(requests.HasSelection);
    }

    [AvaloniaFact]
    public async Task A_failure_says_why_in_the_reply()
    {
        await using var server = MockModelServers.OpenAI("unused");
        await using var f = await SetUpAsync(server);
        await f.Shell.Secrets.StoreAsync("codalus.openai", "apiKey:openai", "a wrong key", CancellationToken.None);
        var failure = await Assert.ThrowsAsync<AiUnavailableException>(() => FixAsync(f, "Calc.cs"));
        var requests = f.Shell.AiRequests;
        await ShellFixture.PumpUntil(() => requests.Rows is [{ IsRunning: false }]);
        requests.Part = 1;
        Assert.Equal("error", requests.Rows[0].Icon);
        Assert.Equal("Failed\n" + failure.Message.ReplaceLineEndings("\n"), requests.Text.Text);
        Assert.Equal((0, "Failed".Length), Assert.Single(requests.Text.Headings));
        Assert.False(requests.IsWaiting);
    }

    [AvaloniaFact]
    public async Task Enter_on_a_request_goes_to_its_text_and_the_copy_key_takes_both_parts()
    {
        await using var server = MockModelServers.OpenAI("the fix");
        await using var f = await SetUpAsync(server);
        await FixAsync(f, "Calc.cs");
        f.Shell.ShowAiRequests();
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<AiRequestsView>().Any(v => v.IsEffectivelyVisible && v.Text.Length > 0));
        var view = f.Window.GetVisualDescendants().OfType<AiRequestsView>().Single();
        view.FocusPrimary();
        await ShellFixture.PumpUntil(() => f.Window.FocusManager!.GetFocusedElement() is ListBoxItem);

        f.Window.KeyPressQwerty(PhysicalKey.C, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        string? copied = null;
        for (var tries = 0; copied is null && tries < 100; tries++)
        {
            ShellFixture.Pump();
            copied = await Infrastructure.SafeClipboard.TryGetTextAsync(f.Window.Clipboard!);
        }

        Assert.StartsWith("# Prompt\n\nInstructions\n", copied, StringComparison.Ordinal);
        Assert.EndsWith("# Reply\n\nthe fix\n", copied, StringComparison.Ordinal);

        f.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.True(view.FindControl<AvaloniaEdit.TextEditor>("Editor")!.TextArea.IsFocused);
    }
}
