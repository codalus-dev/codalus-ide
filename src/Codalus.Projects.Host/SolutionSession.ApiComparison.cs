using Codalus.Projects.Host.Packages;
using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host;

/// <summary>A library's public API against its last release (M84, ADR 0155).</summary>
internal sealed partial class SolutionSession
{
    public async Task<ApiComparisonResult> CompareApiAsync(ApiComparisonParams parameters, CancellationToken cancellationToken)
    {
        RequireTrusted("Comparing the public API");
        var path = System.IO.Path.GetFullPath(parameters.Project);
        string[] frameworks;
        string packageId, assemblyName;
        string? named, suppressions;
        Dictionary<string, string> packageFolders;
        var (configuration, platform) = ProjectConfiguration(path);
        using (var evaluation = EvaluateForPackages(path))
        {
            var project = evaluation.Outer;
            frameworks = evaluation.Frameworks;
            assemblyName = Property("AssemblyName") ?? System.IO.Path.GetFileNameWithoutExtension(path);
            packageId = Property("PackageValidationBaselineName") ?? Property("PackageId") ?? assemblyName;
            named = Property("PackageValidationBaselineVersion");
            suppressions = System.IO.Path.GetFullPath(Property("CompatibilitySuppressionFilePath") ?? "CompatibilitySuppressions.xml", System.IO.Path.GetDirectoryName(path)!);
            packageFolders = evaluation.Inner.ToDictionary(i => i.Framework, i => NuGetClient.PackageFramework(i.Framework, i.Project.GetPropertyValue("TargetPlatformVersion")));

            string? Property(string name) => project.GetPropertyValue(name) is { Length: > 0 } value ? value : null;
        }

        string? folder = null;
        var baseline = new ApiBaseline(packageId, null, null, FromProject: false);
        if (parameters.BaselineAssembly is { Length: > 0 } assembly)
        {
            baseline = baseline with { Assembly = System.IO.Path.GetFullPath(assembly) };
            if (!File.Exists(baseline.Assembly))
            {
                throw new FileNotFoundException($"{baseline.Assembly} doesn't exist.", baseline.Assembly);
            }
        }
        else
        {
            var version = parameters.BaselineVersion ?? named ?? await NuGet.LatestStableAsync(packageId, parameters.Offline, cancellationToken).ConfigureAwait(false);
            if (version is null)
            {
                return Failed(ApiComparisonErrors.NotPublished, baseline);
            }

            baseline = baseline with { Version = version, FromProject = parameters.BaselineVersion is null && named is not null };
            folder = await NuGet.PackageFolderAsync(packageId, version, parameters.Offline, cancellationToken).ConfigureAwait(false);
            if (folder is null)
            {
                return Failed(ApiComparisonErrors.VersionNotFound, baseline);
            }
        }

        var properties = SolutionProperties();
        (properties["Configuration"], properties["Platform"]) = (parameters.Configuration ?? configuration, platform);
        var compared = new List<ApiFrameworkComparison>();
        foreach (var framework in frameworks)
        {
            (string? Framework, string Path)? released = folder is null
                ? (null, baseline.Assembly!)
                : NuGetClient.BaselineAssembly(folder, framework, assemblyName) is { } found ? (found.Framework, found.Path) : null;
            if (released is not { } assemblyToCompare)
            {
                compared.Add(new ApiFrameworkComparison(framework, null, null, null, []));
                continue;
            }

            var output = Directory.CreateTempSubdirectory("codalus-api-").FullName;
            try
            {
                var arguments = ApiComparer.Arguments(path, framework, frameworks.Length > 1, assemblyToCompare.Path, output, properties);
                var (succeeded, text) = await RunDotnetAsync(arguments, cancellationToken, builds: true).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (!succeeded)
                {
                    return Failed(text.Contains(ApiComparer.SdkTooOld, StringComparison.Ordinal) ? ApiComparisonErrors.SdkTooOld : ApiComparisonErrors.BuildFailed, baseline, text);
                }

                var (built, changes) = ApiComparer.Read(output);

                // A built assembly is in no package: what it's compared with there is the release's own for the framework.
                var packagePath = $"lib/{packageFolders[framework]}/{assemblyName}.dll";
                compared.Add(new ApiFrameworkComparison(framework, assemblyToCompare.Framework, assemblyToCompare.Path, built, changes,
                    folder is null ? packagePath : System.IO.Path.GetRelativePath(folder, assemblyToCompare.Path).Replace('\\', '/'),
                    packagePath));
            }
            finally
            {
                try
                {
                    Directory.Delete(output, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The system's temp folder is cleaned by itself.
                }
            }
        }

        return compared.All(c => c.BaselineAssembly is null)
            ? Failed(ApiComparisonErrors.NoAssembly, baseline)
            : new ApiComparisonResult(baseline, [.. compared], folder is null ? [] : NuGetClient.DroppedFrameworks(folder, frameworks, assemblyName), null, SuppressionFile: suppressions);

        static ApiComparisonResult Failed(string error, ApiBaseline baseline, string? output = null) => new(baseline, [], [], error, output);
    }
}
