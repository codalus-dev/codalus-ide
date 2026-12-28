using Codalus.LanguageServices.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Output;
using Codalus.Workbench.Projects;
using Codalus.Shell.Editor;

namespace Codalus.Shell;

/// <summary>A library's public API against its release (M84, ADR 0155): the window, and its breaking changes in the Error List.</summary>
public sealed partial class ShellHost
{
    internal const string ApiChangesSource = "api.changes";

    private OutputChannel ApiChangesLog => Workbench.Output.GetOrCreate("codalus.apiChanges", "API Changes");

    /// <summary>Opens the API changes of a project: the one given, the current one, the only one, or the one picked.</summary>
    public async Task CompareApiAsync(string? project)
    {
        project = CurrentProject(project);
        if (project is null && Solutions.Projects.Values.Where(p => !p.IsSharedProject).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList() is { Count: > 0 } projects)
        {
            project = projects is [var only]
                ? only.Path
                : (await Palette.ShowAsync([.. projects.Select(p => new QuickPickItem(p.Name) { Tag = p.Path, Detail = p.Path })], Localizer.Get("msg.apiChanges.pickProject", "Compare which project's public API?")).ConfigureAwait(true))?.Tag as string;
            if (project is null)
            {
                return;
            }
        }

        OpenApiChanges(project);
    }

    /// <summary>Opens the API changes of a project (the current one when null), and compares it, with the default baseline unless one is given.</summary>
    public ApiChangesViewModel? OpenApiChanges(string? project, ApiBaselineChoice? baseline = null)
    {
        if (!RequireTrustedSolution(Localizer.Get("msg.apiChanges.feature", "the API comparison")))
        {
            return null;
        }

        project = CurrentProject(project);
        if (project is null)
        {
            StatusBar.ShowMessage(Localizer.Get("msg.apiChanges.selectAProject", "Select a library project to compare its API."), TimeSpan.FromSeconds(4));
            return null;
        }

        if (RefuseSharedProject(project))
        {
            return null;
        }

        if (Layout.FindDocument<ApiChangesDocument>(ApiChangesDocument.IdOf(project)) is { } open)
        {
            Layout.OpenDocument(open, focus: true);
            return open.ViewModel;
        }

        var name = Solutions.Projects.TryGetValue(project, out var info) ? info.Name : Path.GetFileNameWithoutExtension(project);
        var viewModel = new ApiChangesViewModel(Packages, project, name, new ApiChangesContext(
            Dialogs,
            ApiSymbolsAsync,
            GoToApiSymbolAsync,
            PickApiBaselineAsync,
            output =>
            {
                ApiChangesLog.Clear();
                ApiChangesLog.AppendLine(output);
                Workbench.Output.Show(ApiChangesLog);
            },
            rows => ListApiChanges(project, rows)), baseline);
        Layout.OpenDocument(new ApiChangesDocument(viewModel), focus: true);
        return viewModel;
    }

    /// <summary>From an Error List row: its project's API changes, at its change.</summary>
    private void ShowApiChange(ErrorListRow row)
    {
        var project = Solutions.Projects.Values.FirstOrDefault(p => SolutionPaths.Comparer.Equals(p.Path, row.Path))
                      ?? Solutions.Projects.Values.FirstOrDefault(p => p.Name == row.Project);
        OpenApiChanges(project?.Path)?.Reveal(row.Code, row.Description);
    }

    /// <summary>The breaking changes that aren't accepted, on the project file: a removed member has no line of its own.</summary>
    private void ListApiChanges(string project, IReadOnlyList<ApiChangeRowViewModel> rows) =>
        Languages.Diagnostics.Set(project, ApiChangesSource, null,
        [
            .. rows.Where(r => r.IsBreaking).Select(r => new Diagnostic(
                new LanguageServices.Protocol.Range(new Position(0, 0), new Position(0, 0)),
                DiagnosticSeverity.Warning,
                r.Rule,
                ApiChangesSource,
                $"{r.Name}: {r.Explanation}")),
        ]);

    private async Task<ApiSymbol[]> ApiSymbolsAsync(string project, string baseline, string[] ids, CancellationToken cancellationToken)
    {
        if (Languages.RunningClient(CSharpLanguageId) is not { } client)
        {
            return [];
        }

        try
        {
            return (await client.ApiSymbolsAsync(project, baseline, ids, cancellationToken).ConfigureAwait(true)).Symbols;
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or JsonRpcConnectionLostException or IOException or InvalidOperationException or TimeoutException)
        {
            Workbench.Log.AppendLine($"[api] {ex.Message}");
            return [];
        }
    }

    private async Task<bool> GoToApiSymbolAsync(string project, string? baseline, string id)
    {
        if (Languages.RunningClient(CSharpLanguageId) is not { } client)
        {
            return false;
        }

        try
        {
            var location = baseline is null
                ? (await client.DescribeAsync(project, id, CancellationToken.None).ConfigureAwait(true))?.Location
                : await client.ApiReleasedDefinitionAsync(project, baseline, id, CancellationToken.None).ConfigureAwait(true);
            if (location is null)
            {
                return false;
            }

            await OpenLocationAsync(location).ConfigureAwait(true);
            return true;
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or JsonRpcConnectionLostException or IOException or InvalidOperationException or TimeoutException)
        {
            Workbench.Log.AppendLine($"[api] {ex.Message}");
            return false;
        }
    }

    /// <summary>The default, the package's versions, newest first, or an assembly.</summary>
    private async Task<ApiBaselineChoice?> PickApiBaselineAsync(ApiBaseline? current)
    {
        var assembly = new QuickPickItem(Localizer.Get("msg.apiChanges.pickAssembly", "A Built Assembly…"));
        var items = new List<QuickPickItem>
        {
            new(Localizer.Get("msg.apiChanges.pickDefault", "Default")) { Detail = Localizer.Get("msg.apiChanges.pickDefaultDetail", "The version the project names for package validation, else the latest stable one"), Tag = new ApiBaselineChoice(null, null) },
            assembly,
        };
        if (current is { PackageId.Length: > 0 })
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var details = await Packages.DetailsAsync(current.PackageId, prerelease: true, null, null, timeout.Token).ConfigureAwait(true);
                items.AddRange(details.Versions.Select(v => new QuickPickItem(v.Version) { Tag = new ApiBaselineChoice(v.Version, null) }));
            }
            catch (Exception ex) when (PackageManagerViewModel.IsExpected(ex) || ex is OperationCanceledException)
            {
                Workbench.Log.AppendLine($"[api] {ex.Message}"); // no versions to offer: an assembly still is
            }
        }

        var picked = await Palette.ShowAsync(items, Localizer.Get("msg.apiChanges.pickBaseline", "Compare the public API with…")).ConfigureAwait(true);
        if (picked == assembly)
        {
            return Window is { } window && await window.PickFileAsync(Localizer.Get("msg.apiChanges.pickAssemblyTitle", "Compare with a Built Assembly"), Localizer.Get("msg.apiChanges.assemblies", ".NET assemblies"), ["*.dll"]).ConfigureAwait(true) is { } path
                ? new ApiBaselineChoice(null, path)
                : null;
        }

        return picked?.Tag as ApiBaselineChoice;
    }
}
