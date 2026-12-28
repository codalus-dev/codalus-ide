using System.Text.Json;
using Codalus.Projects.Protocol;

namespace Codalus.Workbench.Packages;

/// <summary>
/// Writes an audited solution's bill of materials as CycloneDX 1.6 JSON (M82, ADR 0154): the solution, its projects, every
/// restored package with its licence, hash and origin, and what depends on what. It is an inventory, so the known
/// vulnerabilities, which change every day, aren't in it.
/// </summary>
public static class CycloneDxWriter
{
    public static void Write(Stream stream, PackageAuditResult audit, string solution, string toolVersion, DateTimeOffset now, Guid serial)
    {
        using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        var root = "solution:" + solution;
        var projects = audit.Projects.Where(p => p.Restored).ToList();

        // By the reference its component has: another project's graph can spell the ID in another case.
        var references = audit.Packages.ToDictionary(DependencyAudit.Key, p => Purl(p.Id, p.Version), StringComparer.OrdinalIgnoreCase);
        json.WriteStartObject();
        json.WriteString("$schema", "http://cyclonedx.org/schema/bom-1.6.schema.json");
        json.WriteString("bomFormat", "CycloneDX");
        json.WriteString("specVersion", "1.6");
        json.WriteString("serialNumber", "urn:uuid:" + serial.ToString("D"));
        json.WriteNumber("version", 1);

        json.WriteStartObject("metadata");
        json.WriteString("timestamp", now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
        json.WriteStartObject("tools");
        json.WriteStartArray("components");
        json.WriteStartObject();
        json.WriteString("type", "application");
        json.WriteString("name", "Codalus IDE");
        json.WriteString("version", toolVersion);
        json.WriteEndObject();
        json.WriteEndArray();
        json.WriteEndObject();
        Component("component", "application", root, solution);
        json.WriteEndObject();

        json.WriteStartArray("components");
        foreach (var project in projects)
        {
            Component(null, "application", ProjectRef(project.Project), project.Name);
        }

        foreach (var package in audit.Packages)
        {
            Package(package);
        }

        json.WriteEndArray();

        json.WriteStartArray("dependencies");
        Dependencies(root, projects.Select(p => ProjectRef(p.Project)));
        foreach (var project in projects)
        {
            Dependencies(ProjectRef(project.Project), audit.Packages.Where(p => p.Uses.Any(u => u.Project == project.Project && u.Kind != PackageUse.Transitive)).Select(p => Purl(p.Id, p.Version)));
        }

        foreach (var package in audit.Packages)
        {
            Dependencies(Purl(package.Id, package.Version), package.Dependencies.Select(references.GetValueOrDefault).OfType<string>());
        }

        json.WriteEndArray();
        json.WriteEndObject();

        string ProjectRef(string path) => "project:" + (projects.FindIndex(p => p.Project == path) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

        void Component(string? property, string type, string reference, string name)
        {
            if (property is null)
            {
                json.WriteStartObject();
            }
            else
            {
                json.WriteStartObject(property);
            }

            json.WriteString("type", type);
            json.WriteString("bom-ref", reference);
            json.WriteString("name", name);
            json.WriteEndObject();
        }

        void Package(AuditedPackage package)
        {
            var purl = Purl(package.Id, package.Version);
            json.WriteStartObject();
            json.WriteString("type", "library");
            json.WriteString("bom-ref", purl);
            if (package.Authors is { } authors)
            {
                json.WriteStartArray("authors");
                foreach (var author in authors.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    json.WriteStartObject();
                    json.WriteString("name", author);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
            }

            json.WriteString("name", package.Id);
            json.WriteString("version", package.Version);
            if (package.Description is { } description)
            {
                json.WriteString("description", description);
            }

            if (package.Sha512 is { } hash)
            {
                json.WriteStartArray("hashes");
                json.WriteStartObject();
                json.WriteString("alg", "SHA-512");
                json.WriteString("content", hash);
                json.WriteEndObject();
                json.WriteEndArray();
            }

            License(package.License);
            json.WriteString("purl", purl);
            if (package.ProjectUrl is not null || package.RepositoryUrl is not null)
            {
                json.WriteStartArray("externalReferences");
                Reference("website", package.ProjectUrl);
                Reference("vcs", package.RepositoryUrl);
                json.WriteEndArray();
            }

            json.WriteEndObject();
        }

        void License(PackageLicense license)
        {
            if (license is { Expression: null, File: null, Url: null })
            {
                return;
            }

            json.WriteStartArray("licenses");
            json.WriteStartObject();
            if (license.Expression is { } expression)
            {
                json.WriteString("expression", expression);
            }
            else
            {
                json.WriteStartObject("license");
                json.WriteString("name", license.File is { } file ? $"See {file} in the package" : "See the licence's page");
                if (license.Url is { } url)
                {
                    json.WriteString("url", url);
                }

                json.WriteEndObject();
            }

            json.WriteEndObject();
            json.WriteEndArray();
        }

        void Reference(string type, string? url)
        {
            if (url is not null)
            {
                json.WriteStartObject();
                json.WriteString("type", type);
                json.WriteString("url", url);
                json.WriteEndObject();
            }
        }

        void Dependencies(string reference, IEnumerable<string> dependsOn)
        {
            json.WriteStartObject();
            json.WriteString("ref", reference);
            json.WriteStartArray("dependsOn");
            foreach (var dependency in dependsOn.Distinct(StringComparer.Ordinal))
            {
                json.WriteStringValue(dependency);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }
    }

    /// <summary>The package URL (<c>pkg:nuget/Id@version</c>) tools match packages by.</summary>
    internal static string Purl(string id, string version) => $"pkg:nuget/{Uri.EscapeDataString(id)}@{Uri.EscapeDataString(version)}";
}
