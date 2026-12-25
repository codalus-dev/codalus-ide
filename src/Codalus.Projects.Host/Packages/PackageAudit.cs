using System.Xml;
using System.Xml.Linq;
using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host.Packages;

/// <summary>
/// What the audit reads from the disk (M82): each project's packages per target framework, from its evaluation and its
/// assets file, and each package's licence, origin and hash, from the folder the restore put it in.
/// </summary>
internal static class PackageAudit
{
    /// <param name="Project">The project.</param>
    /// <param name="Packages">Its packages, one per framework.</param>
    /// <param name="PackageFolders">Where the restore put them.</param>
    /// <param name="Name">The name graphs of projects that reference it have it under (a package ID or an assembly name).</param>
    /// <param name="References">The projects it references, directly or not, by that name.</param>
    public sealed record ProjectGraph(AuditedProject Project, IReadOnlyList<GraphPackage> Packages, IReadOnlyList<string> PackageFolders, string? Name, IReadOnlySet<string> References);

    public sealed record GraphPackage(string Id, string Version, PackageUse Use, string[] Dependencies);

    /// <summary>What a package's own files say of it.</summary>
    public sealed record PackageFacts(PackageLicense License, string? Authors, string? Description, string? ProjectUrl, string? RepositoryUrl, string? Sha512);

    /// <summary>
    /// The project's packages in each framework. A package can be asked for in one framework and brought in by another in
    /// the next, or at another version, so each framework has its own entry.
    /// </summary>
    public static ProjectGraph Read(PackageReferences.Evaluation evaluation)
    {
        var installed = PackageReferences.Read(evaluation);
        var packagesConfig = NetFramework.PackagesConfigOf(installed.Project) is not null;

        // A non-SDK-style project that asks for no package gets no assets file: there's nothing to restore.
        var needsRestore = !packagesConfig && (installed.Packages.Length > 0 || evaluation.Outer.GetPropertyValue("UsingMicrosoftNETSdk").Equals("true", StringComparison.OrdinalIgnoreCase));
        var project = new AuditedProject(installed.Project, installed.Name, installed.Restored || !needsRestore, installed.CentralPackageManagement, installed.CentralPackagesFile, packagesConfig)
        {
            // Restoring a solution with a package that no source has still writes an assets file, without that package.
            Missing = installed.Restored ? [.. installed.Packages.Where(p => p.Resolved is null).Select(p => p.Id)] : [],
        };
        var graph = PackageGraph.TryLoad(evaluation.Outer.GetPropertyValue("ProjectAssetsFile"));
        if (graph is null)
        {
            return new ProjectGraph(project, [], [], null, new HashSet<string>());
        }

        var asked = installed.Packages.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var packages = new List<GraphPackage>();
        foreach (var framework in graph.Frameworks)
        {
            foreach (var library in framework.Libraries.Values.Where(l => l.Type == "package"))
            {
                var direct = asked.GetValueOrDefault(library.Id) is { } reference
                             && (reference.Frameworks.Length <= 1 && evaluation.Frameworks.Length <= 1 || reference.Frameworks.Any(f => PackageGraph.FrameworkMatches(framework.Name, f)))
                    ? reference
                    : null;
                packages.Add(new GraphPackage(
                    library.Id,
                    library.Version,
                    new PackageUse(installed.Project, framework.Name, direct?.Kind ?? PackageUse.Transitive, direct?.Requested),
                    [.. library.Dependencies.Select(framework.Libraries.GetValueOrDefault).OfType<PackageGraph.Library>().Where(d => d.Type == "package").Select(d => $"{d.Id}/{d.Version}")]));
            }
        }

        return new ProjectGraph(
            project,
            packages,
            graph.PackageFolders,
            graph.ProjectName,
            graph.Frameworks.SelectMany(f => f.Libraries.Values).Where(l => l.Type == "project").Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Reads the <c>.nuspec</c> and the hash file of a restored package; null when no folder has it.</summary>
    public static PackageFacts? ReadFacts(IEnumerable<string> packageFolders, string id, string version)
    {
        var name = id.ToLowerInvariant();
        foreach (var folder in packageFolders)
        {
            var package = Path.Combine(folder, name, version.ToLowerInvariant());
            var nuspec = Path.Combine(package, name + ".nuspec");
            if (!File.Exists(nuspec))
            {
                continue;
            }

            try
            {
                using var stream = File.OpenRead(nuspec);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                var metadata = XDocument.Load(reader).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
                var hash = Path.Combine(package, $"{name}.{version.ToLowerInvariant()}.nupkg.sha512");
                return new PackageFacts(
                    License(metadata),
                    Text(metadata, "authors"),
                    Text(metadata, "description"),
                    Web(Text(metadata, "projectUrl")),
                    Web(metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "repository")?.Attribute("url")?.Value),
                    File.Exists(hash) ? Hex(File.ReadAllText(hash)) : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                // A broken extraction: another folder may have it, and the sources' metadata has most of this too.
            }
        }

        return null;
    }

    private static PackageLicense License(XElement? metadata)
    {
        var license = metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "license");
        var value = string.IsNullOrWhiteSpace(license?.Value) ? null : license.Value.Trim();
        var isFile = string.Equals(license?.Attribute("type")?.Value, "file", StringComparison.OrdinalIgnoreCase);

        // With a license element, pack writes a licenseUrl that only says so (aka.ms/deprecateLicenseUrl, licenses.nuget.org).
        return new PackageLicense(isFile ? null : value, isFile ? value : null, value is null ? Web(Text(metadata, "licenseUrl")) : null);
    }

    private static string? Text(XElement? metadata, string name) =>
        metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } text ? text : null;

    /// <summary>Only http(s) links reach the UI and the bill of materials.</summary>
    private static string? Web(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri.AbsoluteUri : null;

    private static string? Hex(string base64)
    {
        var bytes = new byte[64];
        return Convert.TryFromBase64String(base64.Trim(), bytes, out var length) && length == bytes.Length ? Convert.ToHexStringLower(bytes) : null;
    }
}
