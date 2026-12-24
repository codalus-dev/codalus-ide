using System.Globalization;
using System.Text.Json;
using Codalus.Projects.Protocol;

namespace Codalus.Workbench.Packages;

/// <summary>
/// Writes an audited solution's bill of materials as SPDX 2.3 JSON (M82, ADR 0154), with what <see cref="CycloneDxWriter"/>
/// writes. SPDX wants a statement on what isn't known: <c>NOASSERTION</c>.
/// </summary>
public static class SpdxWriter
{
    private const string Document = "SPDXRef-DOCUMENT";
    private const string Root = "SPDXRef-Solution";
    private const string Unknown = "NOASSERTION";

    public static void Write(Stream stream, PackageAuditResult audit, string solution, string toolVersion, DateTimeOffset now, Guid id)
    {
        using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        var projects = audit.Projects.Where(p => p.Restored).ToList();

        // An SPDX id has only letters, digits, dots and dashes, so each element has its number.
        var packageIds = audit.Packages.Select((p, index) => (Key: DependencyAudit.Key(p), Id: "SPDXRef-Package-" + Number(index))).ToDictionary(p => p.Key, p => p.Id, StringComparer.OrdinalIgnoreCase);
        json.WriteStartObject();
        json.WriteString("spdxVersion", "SPDX-2.3");
        json.WriteString("dataLicense", "CC0-1.0");
        json.WriteString("SPDXID", Document);
        json.WriteString("name", solution);
        json.WriteString("documentNamespace", $"https://spdx.org/spdxdocs/{Uri.EscapeDataString(solution)}-{id:D}");
        json.WriteStartObject("creationInfo");
        json.WriteString("created", now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        json.WriteStartArray("creators");
        json.WriteStringValue("Tool: Codalus IDE-" + toolVersion);
        json.WriteEndArray();
        json.WriteEndObject();

        json.WriteStartArray("packages");
        Element(Root, solution, "APPLICATION", null);
        for (var i = 0; i < projects.Count; i++)
        {
            Element(ProjectId(i), projects[i].Name, "APPLICATION", null);
        }

        foreach (var package in audit.Packages)
        {
            Element(packageIds[DependencyAudit.Key(package)], package.Id, "LIBRARY", package);
        }

        json.WriteEndArray();

        json.WriteStartArray("relationships");
        Relationship(Document, "DESCRIBES", Root);
        for (var i = 0; i < projects.Count; i++)
        {
            Relationship(Root, "CONTAINS", ProjectId(i));
            foreach (var package in audit.Packages.Where(p => p.Uses.Any(u => u.Project == projects[i].Project && u.Kind != PackageUse.Transitive)))
            {
                Relationship(ProjectId(i), "DEPENDS_ON", packageIds[DependencyAudit.Key(package)]);
            }
        }

        foreach (var package in audit.Packages)
        {
            foreach (var dependency in package.Dependencies.Select(packageIds.GetValueOrDefault).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                Relationship(packageIds[DependencyAudit.Key(package)], "DEPENDS_ON", dependency);
            }
        }

        json.WriteEndArray();
        json.WriteEndObject();

        static string Number(int index) => (index + 1).ToString(CultureInfo.InvariantCulture);

        static string ProjectId(int index) => "SPDXRef-Project-" + Number(index);

        void Element(string reference, string name, string purpose, AuditedPackage? package)
        {
            json.WriteStartObject();
            json.WriteString("SPDXID", reference);
            json.WriteString("name", name);
            if (package is not null)
            {
                json.WriteString("versionInfo", package.Version);
                json.WriteString("supplier", package.Authors is { } authors ? "Organization: " + authors : Unknown);
            }

            json.WriteString("downloadLocation", Unknown);
            json.WriteBoolean("filesAnalyzed", false);
            json.WriteString("licenseConcluded", Unknown);
            json.WriteString("licenseDeclared", package?.License.Expression ?? Unknown);
            if (package is { License: { Expression: null } license } && (license.File ?? license.Url) is { } where)
            {
                json.WriteString("licenseComments", license.File is null ? "The package names a page: " + where : "The package has a file: " + where);
            }

            json.WriteString("copyrightText", Unknown);
            json.WriteString("primaryPackagePurpose", purpose);
            if (package is not null)
            {
                Details(package);
            }

            json.WriteEndObject();
        }

        void Details(AuditedPackage package)
        {
            if (package.Description is { } description)
            {
                json.WriteString("description", description);
            }

            if ((package.ProjectUrl ?? package.RepositoryUrl) is { } homepage)
            {
                json.WriteString("homepage", homepage);
            }

            if (package.Sha512 is { } hash)
            {
                json.WriteStartArray("checksums");
                json.WriteStartObject();
                json.WriteString("algorithm", "SHA512");
                json.WriteString("checksumValue", hash);
                json.WriteEndObject();
                json.WriteEndArray();
            }

            json.WriteStartArray("externalRefs");
            json.WriteStartObject();
            json.WriteString("referenceCategory", "PACKAGE-MANAGER");
            json.WriteString("referenceType", "purl");
            json.WriteString("referenceLocator", CycloneDxWriter.Purl(package.Id, package.Version));
            json.WriteEndObject();
            json.WriteEndArray();
        }

        void Relationship(string from, string type, string to)
        {
            json.WriteStartObject();
            json.WriteString("spdxElementId", from);
            json.WriteString("relationshipType", type);
            json.WriteString("relatedSpdxElement", to);
            json.WriteEndObject();
        }
    }
}
