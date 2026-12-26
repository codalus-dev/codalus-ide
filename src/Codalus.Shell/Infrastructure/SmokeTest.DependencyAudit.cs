using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// <c>packages.auditFix</c> (M82): a solution restored from a mock feed with advisories, its vulnerable package fixed in
/// the shipped app after the preview. Nothing reaches a real feed.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task AuditFixStepAsync()
    {
        await using var feed = Tests.MockAuditFeed.Sample();
        var root = Path.Combine(Work, "Audit");
        await shell.OpenSolutionAsync(feed.WriteSolution(root)).ConfigureAwait(true);
        await WaitAsync(() => shell.Solutions is { RestoreState: "succeeded", Progress.Completed: true } && shell.Solutions.Projects.Values.Count(p => p.Restored) == 2, "the solution is open and restored from the mock feed", 300).ConfigureAwait(true);

        var audit = shell.OpenDependencyAudit() ?? throw new SmokeFailure("Dependency Audit did not open.");
        await WaitAsync(() => audit is { IsLoading: false, HasVulnerable: true }, () => $"the audit finds the vulnerable package (error: {audit.Error ?? "none"}; {audit.Summary})", 120).ConfigureAwait(true);
        audit.Selected = audit.Rows.First(r => r is { Id: "Contoso.Json", Advisories.Count: > 0 });
        Check(audit.Selected.Entry.BroughtBy.Any(b => b.StartsWith("Contoso.Web/", StringComparison.Ordinal)), "Contoso.Web brings it in");
        await WebsiteScreenshotAsync("smoke-test-dependency-audit.png", ErrorListViewModel.ToolWindowId, wide: true).ConfigureAwait(true);

        audit.FixVulnerableCommand.Execute(null);
        await WaitAsync(() => shell.Dialogs.Request is not null, "the preview shows what will change", 60).ConfigureAwait(true);
        shell.Dialogs.Buttons.First(b => b.IsDefault).Command.Execute(null);
        await WaitAsync(() => audit is { IsLoading: false, IsBusy: false, HasVulnerable: false }, () => $"no package is vulnerable after the update (error: {audit.Error ?? "none"}; restore: {audit.RestoreStatus})", 180).ConfigureAwait(true);
        Check(ReadText(Path.Combine(root, "App", "App.csproj")).Contains("Include=\"Contoso.Web\" Version=\"1.1.0\"", StringComparison.Ordinal), "the package that brings it in is updated in the project");
    }
}
