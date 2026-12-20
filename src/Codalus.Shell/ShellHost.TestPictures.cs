using Codalus.LanguageServices.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Packages;
using Codalus.Workbench.Projects;

namespace Codalus.Shell;

/// <summary>
/// Pictures of failed UI tests (M74b, ADR 0138): a failed Avalonia headless test's project that doesn't take them yet is
/// offered <c>Codalus.Testing.Avalonia</c>, which adds a picture of each window the test opened to its result.
/// </summary>
public sealed partial class ShellHost
{
    internal const string HeadlessTestsPackage = "Avalonia.Headless.XUnit";

    internal const string PicturesPackage = "Codalus.Testing.Avalonia";

    /// <summary>The version the offer adds: the package's own, published with the IDE.</summary>
    internal const string PicturesPackageVersion = "1.0.0";

    /// <summary>
    /// The project of a test file (a <c>file:</c> URI) when it runs Avalonia headless tests under xUnit and doesn't
    /// reference <see cref="PicturesPackage"/>; null otherwise.
    /// </summary>
    internal string? HeadlessProjectWithoutPictures(string? testUri)
    {
        if (testUri is null || DocumentUris.ToPath(testUri) is not { } file)
        {
            return null;
        }

        var project = Solutions.Projects.Values.FirstOrDefault(p => !p.IsSharedProject && p.Items.Any(i => SolutionService.PathComparer.Equals(i.Path, file)));
        if (project is null)
        {
            return null;
        }

        bool References(string id) => project.References.Any(r => r.Kind == ReferenceKinds.Package && r.Name.Equals(id, StringComparison.OrdinalIgnoreCase));
        return References(HeadlessTestsPackage) && !References(PicturesPackage) ? project.Path : null;
    }

    /// <summary>Adds <see cref="PicturesPackage"/> to a test project: its next failed test shows pictures of its windows.</summary>
    internal async Task AddPicturesOfFailedTestsAsync(string project)
    {
        if (!RequireTrustedSolution(Localizer.Get("msg.testing.picturesOfFailedTestsFeature", "Adding pictures of failed tests")))
        {
            return;
        }

        try
        {
            await Packages.InstallAsync([new PackageEditTarget(project)], PicturesPackage, PicturesPackageVersion, versionOverride: false, CancellationToken.None).ConfigureAwait(true);
            Workbench.Notifications.Info(Localizer.Format(
                "msg.testing.picturesOfFailedTestsAdded",
                "Added {0} to {1}: a UI test that fails from now on shows pictures of its windows in the Test Explorer.",
                PicturesPackage,
                Path.GetFileNameWithoutExtension(project)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.testing.picturesOfFailedTestsNotAdded", "{0} could not be added: {1}", PicturesPackage, ex.Message));
        }
    }
}
