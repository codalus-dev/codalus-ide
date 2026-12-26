using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Tests;

namespace Codalus.Shell.Tests;

/// <summary>The dependency audit's window (M82) on a solution restored from a mock feed, through the real build host.</summary>
public sealed class DependencyAuditShellTests
{
    private static async Task<(DependencyAuditViewModel Audit, string Root)> OpenAsync(ShellFixture f, MockAuditFeed feed)
    {
        f.Window.Width = 1400;
        f.Window.Height = 900;
        var root = Path.Combine(f.UserData, "audit");
        var solution = feed.WriteSolution(root);
        FixtureSdk.Pin(root);
        f.Shell.Trust.Trust(root);
        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions is { RestoreState: "succeeded", Progress.Completed: true } && f.Shell.Solutions.Projects.Values.Count(p => p.Restored) == 2, seconds: 180);
        await f.RunAsync("packages.audit");
        var audit = Assert.IsType<DependencyAuditDocument>(f.Shell.Layout.ActiveDocument).ViewModel;
        await ShellFixture.PumpUntil(() => audit is { IsLoading: false, Rows.Count: > 0 }, seconds: 60, () => $"error '{audit.Error}', summary '{audit.Summary}'");
        return (audit, root);
    }

    private static async Task<DialogRequest> DialogAsync(ShellFixture f)
    {
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.Request is not null, seconds: 60);
        return f.Shell.Dialogs.Request!;
    }

    private static void Answer(ShellFixture f, string button) => f.Shell.Dialogs.Buttons.Single(b => b.Label == button).Command.Execute(null);

    [AvaloniaFact]
    public async Task A_vulnerable_transitive_package_is_listed_with_what_brings_it_in_and_fixed_after_a_preview()
    {
        await using var feed = MockAuditFeed.Sample();
        await using var f = ShellFixture.Create();
        var (audit, root) = await OpenAsync(f, feed);
        var view = f.Window.GetVisualDescendants().OfType<DependencyAuditView>().Single();

        Assert.Equal(["All 5", "Vulnerable 1", "Deprecated 1", "Outdated 1", "Different versions 2", "License"], audit.Filters.Select(x => x.Label));
        Assert.Equal("Packages: 5. Projects: 2. Known vulnerabilities from contoso.", audit.Summary);
        Assert.False(audit.HasWarning);
        audit.Filters[1].IsSelected = true;
        Assert.False(audit.Filters[0].IsSelected);
        var row = Assert.Single(audit.Rows);
        Assert.Equal(("Contoso.Json", "1.0.0", "2.0.0", "high", "LICENSE.txt", "through Contoso.Web"), (row.Id, row.Version, row.Latest, row.SeverityLabel, row.License, row.UsedBy));
        audit.Selected = row;
        ShellFixture.Pump();
        Assert.Equal(["high", "moderate"], row.Advisories.Select(a => a.Severity));
        Assert.Equal("The lowest newer version without a known vulnerability is 1.2.0.", row.SafeVersionText);
        Assert.Contains(view.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && b.Content as string == MockAuditFeed.Advisory);

        // The preview first: cancelling it changes nothing.
        var project = Path.Combine(root, "App", "App.csproj");
        var before = File.ReadAllText(project);
        audit.FixVulnerableCommand.Execute(null);
        var preview = await DialogAsync(f);
        var choice = Assert.Single(preview.Choices!);
        Assert.Equal(("Contoso.Web 1.0.0 → 1.1.0", "App.csproj; brings in Contoso.Json 1.0.0"), (choice.Label, choice.Detail));
        Answer(f, "Cancel");
        await ShellFixture.PumpUntil(() => !audit.IsBusy);
        Assert.Equal(before, File.ReadAllText(project));

        audit.FixVulnerableCommand.Execute(null);
        await DialogAsync(f);
        Answer(f, "Update Packages");
        await ShellFixture.PumpUntil(() => audit is { IsLoading: false, IsBusy: false, HasVulnerable: false }, seconds: 120, () => $"error '{audit.Error}', restore '{audit.RestoreStatus}', {audit.Filters[1].Label}");
        Assert.Contains("""Include="Contoso.Web" Version="1.1.0" """.TrimEnd(), File.ReadAllText(project), StringComparison.Ordinal);
        Assert.True(audit.IsEmpty);
        Assert.Equal("No package has a known vulnerability.", audit.EmptyText);
    }

    [AvaloniaFact]
    public async Task Checked_packages_are_updated_together_and_what_cannot_be_is_said()
    {
        await using var feed = MockAuditFeed.Sample();
        await using var f = ShellFixture.Create();
        var (audit, _) = await OpenAsync(f, feed);

        // Nothing checked: nothing to update.
        Assert.False(audit.UpdateSelectedCommand.CanExecute(null));
        audit.Search = "app old"; // a project's name and part of an ID
        var old = Assert.Single(audit.Rows);
        audit.AllChecked = true;
        Assert.True(old.IsChecked);
        Assert.False(audit.FixSelectedCommand.CanExecute(null));
        audit.UpdateSelectedCommand.Execute(null);
        var nothing = await DialogAsync(f);
        Assert.Equal("Nothing to Update", nothing.Title);
        Assert.StartsWith("Contoso.Old 1.0.0: ", nothing.Message, StringComparison.Ordinal);
        Answer(f, "Close");
        await ShellFixture.PumpUntil(() => !audit.IsBusy);

        audit.Search = "web";
        audit.AllChecked = true;
        audit.Search = string.Empty;
        Assert.Null(audit.AllChecked);
        audit.UpdateSelectedCommand.Execute(null);
        var preview = await DialogAsync(f);
        Assert.Equal(["Contoso.Web 1.0.0 → 1.1.0"], preview.Choices!.Select(c => c.Label));
        Assert.Contains("Contoso.Old 1.0.0: ", preview.Message, StringComparison.Ordinal);
        Answer(f, "Cancel");
    }

    [AvaloniaFact]
    public async Task Without_known_vulnerabilities_to_ask_for_the_window_says_they_were_not_checked()
    {
        await using var feed = MockAuditFeed.Sample(advisories: false);
        await using var f = ShellFixture.Create();
        var (audit, _) = await OpenAsync(f, feed);
        Assert.StartsWith("No package source publishes known vulnerabilities", audit.Warning, StringComparison.Ordinal);
        audit.Filters[1].IsSelected = true;
        Assert.Equal("Known vulnerabilities weren't checked.", audit.EmptyText);

        // The window belongs to the solution.
        await f.Shell.CloseSolutionAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Layout.FindDocument<DependencyAuditDocument>(DependencyAuditDocument.DocumentId) is null);
    }

    [AvaloniaFact]
    public async Task NuGets_audit_warning_opens_the_audit_at_its_package()
    {
        await using var feed = MockAuditFeed.Sample();
        await using var f = ShellFixture.Create();
        var (audit, root) = await OpenAsync(f, feed);
        audit.Search = "nothing";
        var project = Path.Combine(root, "App", "App.csproj");
        ErrorListRow Row(string code, string message) => new("warning", code, message, "App", "App.csproj", 1, 1, project, new Codalus.LanguageServices.Protocol.Position(0, 0));
        static List<string?> Headers(List<Control> items) => [.. items.OfType<MenuItem>().Select(i => i.Header as string)];
        var view = new ErrorListView { DataContext = f.Shell.ErrorList };
        var warning = Row("NU1903", $"Package 'Contoso.Json' 1.0.0 has a known high severity vulnerability, {MockAuditFeed.Advisory}");

        Assert.DoesNotContain("Show in Dependency Audit", Headers(view.MenuItems(f.Shell.ErrorList, Row("NU1603", "Contoso.Json 1.0.0 was not found"))));
        Assert.Contains("Show in Dependency Audit", Headers(view.MenuItems(f.Shell.ErrorList, warning)));
        f.Shell.ErrorList.ShowInDependencyAudit!(warning);
        Assert.Equal(("Contoso.Json", "1.0.0", string.Empty), (audit.Selected?.Id, audit.Selected?.Version, audit.Search));

        // Closed before: it opens, and selects the package once it's read.
        f.Shell.Layout.CloseDocument(f.Shell.Layout.ActiveDocument!);
        f.Shell.ErrorList.ShowInDependencyAudit!(warning);
        var opened = Assert.IsType<DependencyAuditDocument>(f.Shell.Layout.ActiveDocument).ViewModel;
        Assert.NotSame(audit, opened);
        await ShellFixture.PumpUntil(() => opened.Selected?.Id == "Contoso.Json", seconds: 60);
    }

    [AvaloniaFact]
    public async Task Licences_are_checked_once_the_allowed_ones_are_chosen_and_kept_with_the_solution()
    {
        await using var feed = MockAuditFeed.Sample();
        await using var f = ShellFixture.Create();
        var (audit, root) = await OpenAsync(f, feed);
        var licenses = audit.Filters.Single(x => x.Finding == Codalus.Workbench.Packages.AuditFindings.License);
        licenses.IsSelected = true;
        Assert.True(audit is { IsLicenseFilter: true, IsEmpty: true });
        Assert.StartsWith("Licenses aren't checked until", audit.EmptyText, StringComparison.Ordinal);

        audit.AllowedLicensesCommand.Execute(null);
        var dialog = await DialogAsync(f);
        Assert.Equal([("MIT", false, "packages: 2")], dialog.Choices!.Select(c => (c.Label, c.Checked, c.Detail)));
        f.Shell.Dialogs.Choices.Single().IsChecked = true;
        Answer(f, "Allow Checked Licenses");
        await ShellFixture.PumpUntil(() => licenses.Count == 3);
        Assert.Contains("nuget.allowedLicenses", File.ReadAllText(Path.Combine(root, ".codalus", "settings.json")), StringComparison.Ordinal);
        Assert.Equal(["Contoso.Json", "Contoso.Old", "Contoso.Plain"], audit.Rows.Select(r => r.Id).Order());

        // One with a licence of its own is accepted, for its version only.
        audit.Selected = audit.Rows.Single(r => r is { Id: "Contoso.Json", Version: "1.0.0" });
        Assert.Equal("Its license is a file in the package, LICENSE.txt: read it, then accept it for this version.", audit.Selected.LicenseText);
        audit.AcceptLicenseCommand.Execute(null);
        await ShellFixture.PumpUntil(() => licenses.Count == 2);
        Assert.Equal(["Contoso.Old 1.0.0", "Contoso.Plain 1.0.0"], audit.Rows.Select(r => $"{r.Id} {r.Version}").Order());

        // The others at once.
        Assert.False(audit.AcceptCheckedCommand.CanExecute(null));
        audit.AllChecked = true;
        audit.AcceptCheckedCommand.Execute(null);
        await ShellFixture.PumpUntil(() => licenses.Count == 0);
        Assert.Equal("Every package has a license you allowed.", audit.EmptyText);
    }

    [Theory]
    [InlineData("/a/Contoso.cdx.json", 0, "/a/Contoso.cdx.json", false)]
    [InlineData("/a/Contoso.cdx.json", 1, "/a/Contoso.spdx.json", true)] // the type changed, the suggested name didn't
    [InlineData("/a/Contoso.spdx.json", 0, "/a/Contoso.spdx.json", true)] // the name says it
    [InlineData("/a/bom.json", 1, "/a/bom.json", true)]
    [InlineData("/a/bom.json", 0, "/a/bom.json", false)]
    public void The_bill_of_materials_has_the_format_picked_or_named(string path, int type, string expected, bool spdx) =>
        Assert.Equal((expected, spdx), DependencyAuditViewModel.ExportTarget(path, type));

    [AvaloniaFact]
    public async Task Agents_audit_the_packages_without_the_projects_excluded_from_AI()
    {
        await using var feed = MockAuditFeed.Sample();
        await using var f = ShellFixture.Create();
        var (_, root) = await OpenAsync(f, feed);
        async Task<(string Text, bool IsError)> CallAsync(string json)
        {
            var result = await f.Shell.IdeToolAsync("audit_packages", JsonElement.Parse(json), "Claude", TestContext.Current.CancellationToken);
            return (result.Text.ReplaceLineEndings("\n"), result.IsError);
        }

        Assert.Equal("""
            5 packages in 2 project(s).
            Contoso.Json 1.0.0 (App)
              vulnerable, high: https://advisories.contoso.example/1
              vulnerable, moderate: https://advisories.contoso.example/2
              lowest newer version without a known vulnerability: 1.2.0
              projects use different versions of it
              brought in by Contoso.Web 1.0.0

            """.ReplaceLineEndings("\n"), (await CallAsync("""{"finding":"vulnerable"}""")).Text);
        Assert.Contains("Contoso.Old 1.0.0 (App)\n  deprecated (Legacy), use Contoso.New instead\n", (await CallAsync("{}")).Text, StringComparison.Ordinal);
        Assert.Equal("2 packages in 1 project(s).\nNone is vulnerable.\n", (await CallAsync("""{"finding":"vulnerable","project":"Lib"}""")).Text);
        Assert.True((await CallAsync("""{"finding":"old"}""")).IsError);

        // App's packages, and with them the second version of Contoso.Json, aren't anyone's business then.
        File.WriteAllText(Path.Combine(root, ".codalusignore"), "App/App.csproj\n");
        for (var watch = System.Diagnostics.Stopwatch.StartNew(); !(await CallAsync("""{"project":"App"}""")).IsError;)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "The exclusion never applied.");
            ShellFixture.Pump();
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.Equal("2 packages in 1 project(s).\nNothing was found wrong with them.\n1 project(s) excluded from AI aren't shown.\n", (await CallAsync("{}")).Text);
    }
}
