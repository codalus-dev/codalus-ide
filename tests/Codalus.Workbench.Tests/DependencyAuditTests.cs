using System.Text.Json;
using Codalus.Projects.Protocol;
using Codalus.Workbench.Packages;

namespace Codalus.Workbench.Tests;

/// <summary>The audit's findings, licence rules and bill of materials (M82).</summary>
public sealed class DependencyAuditTests
{
    private const string App = "/src/App/App.csproj";
    private const string Lib = "/src/Lib/Lib.csproj";

    private static AuditedPackage Package(
        string id, string version, (string Project, string Kind)[] uses, string? latest = null, string? license = "MIT", int[]? severities = null, bool deprecated = false, string[]? dependencies = null) =>
        new(
            id, version, [.. uses.Select(u => new PackageUse(u.Project, "net10.0", u.Kind, u.Kind == PackageUse.Transitive ? null : version))], latest ?? version, null,
            [.. (severities ?? []).Select(s => new PackageVulnerability(s, "https://advisories.contoso.example/" + s))],
            deprecated ? new PackageDeprecation(["Legacy"], null, null, null) : null,
            new PackageLicense(license, null, null), "Contoso, Fabrikam", "A package.", "https://contoso.example/", null, new string('a', 128), dependencies ?? []);

    private static PackageAuditResult Result(params AuditedPackage[] packages) =>
        new(packages, [new(App, "App", true, false, null), new(Lib, "Lib", true, false, null), new("/src/New/New.csproj", "New", false, false, null)], ["contoso"], []);

    [Fact]
    public void Findings_are_worst_first_and_say_what_brings_a_package_in()
    {
        var audit = DependencyAudit.Create(Result(
            Package("Contoso.Fine", "1.0.0", [(App, "direct")]),
            Package("Contoso.Json", "1.0.0", [(App, PackageUse.Transitive)], latest: "3.0.0", severities: [1, 3]),
            Package("Contoso.Json", "2.0.0", [(Lib, "direct")], latest: "3.0.0"),
            Package("Contoso.Middle", "1.0.0", [(App, PackageUse.Transitive)], latest: "9.0.0", dependencies: ["contoso.json/1.0.0"]),
            Package("Contoso.Old", "1.0.0", [(App, "direct")], deprecated: true),
            Package("Contoso.Sdk", "1.0.0", [(App, "implicit")], latest: "2.0.0"),
            Package("Contoso.Web", "1.0.0", [(App, "direct")], severities: [2], dependencies: ["Contoso.Middle/1.0.0"])));

        Assert.Equal(
            ["Contoso.Json/1.0.0", "Contoso.Web/1.0.0", "Contoso.Old/1.0.0", "Contoso.Json/2.0.0", "Contoso.Fine/1.0.0", "Contoso.Middle/1.0.0", "Contoso.Sdk/1.0.0"],
            audit.Entries.Select(e => DependencyAudit.Key(e.Package)));
        var json = audit.Entries[0];
        Assert.Equal((AuditFindings.Vulnerable | AuditFindings.Inconsistent, 3, false), (json.Findings, json.Severity, json.IsDirect));
        Assert.Equal(["Contoso.Web/1.0.0"], json.BroughtBy);
        Assert.Equal([App], json.Projects);
        Assert.Equal(AuditFindings.Outdated | AuditFindings.Inconsistent, audit.Entries[3].Findings);
        Assert.Empty(audit.Entries[3].BroughtBy);

        // A transitive package's and an SDK's newer versions aren't findings: no reference would change them.
        Assert.All(audit.Entries.Skip(4), e => Assert.Equal(AuditFindings.None, e.Findings));
        Assert.Equal((2, 1, 1, 2, 0), (audit.Count(AuditFindings.Vulnerable), audit.Count(AuditFindings.Deprecated), audit.Count(AuditFindings.Outdated), audit.Count(AuditFindings.Inconsistent), audit.Count(AuditFindings.License)));
    }

    [Fact]
    public void Only_a_solution_with_allowed_licences_has_licence_findings_and_an_unknown_licence_is_one()
    {
        var result = Result(Package("A", "1.0.0", [(App, "direct")]), Package("B", "1.0.0", [(App, "direct")], license: "GPL-3.0-only"), Package("C", "1.0.0", [(App, "direct")], license: null));
        Assert.Equal(0, DependencyAudit.Create(result).Count(AuditFindings.License));
        Assert.Equal(["B", "C"], DependencyAudit.Create(result, new(["mit"], [])).Entries.Where(e => e.Findings == AuditFindings.License).Select(e => e.Package.Id));

        // A package accepted by hand: this version of B, any version of C; another version of B is asked about again.
        Assert.Equal(0, DependencyAudit.Create(result, new(["MIT"], ["b/1.0.0", "C"])).Count(AuditFindings.License));
        Assert.Equal(1, DependencyAudit.Create(result, new(["MIT"], ["B/0.9.0", "C"])).Count(AuditFindings.License));
    }

    [Fact]
    public void An_expressions_licences_are_listed_with_their_exceptions()
    {
        Assert.Equal(["Apache-2.0", "GPL-2.0-only WITH Classpath-exception-2.0", "MIT"], LicenseExpression.Licenses("(Apache-2.0 OR GPL-2.0-only WITH Classpath-exception-2.0) AND MIT"));
        Assert.Empty(LicenseExpression.Licenses(""));
    }

    [Theory]
    [InlineData("MIT", true)]
    [InlineData("mit", true)]
    [InlineData("GPL-3.0-only", false)]
    [InlineData("GPL-3.0-only OR MIT", true)]
    [InlineData("MIT AND GPL-3.0-only", false)]
    [InlineData("MIT OR GPL-3.0-only AND LGPL-2.1-only", true)] // AND binds tighter
    [InlineData("(MIT OR GPL-3.0-only) AND LGPL-2.1-only", false)]
    [InlineData("(Apache-2.0 OR GPL-3.0-only) AND (MIT)", true)]
    [InlineData("Apache-2.0 WITH LLVM-exception", true)]
    [InlineData("GPL-2.0-only WITH Classpath-exception-2.0", true)] // listed with its exception
    [InlineData("GPL-2.0-only", false)]
    [InlineData("", false)]
    [InlineData("MIT OR", false)]
    [InlineData("(MIT", false)]
    [InlineData("MIT)", false)]
    [InlineData("MIT Apache-2.0", false)]
    [InlineData("OR MIT", false)]
    public void An_expression_is_allowed_by_its_licences(string expression, bool allowed) =>
        Assert.Equal(allowed, LicenseExpression.IsAllowed(expression, ["MIT", "Apache-2.0", "GPL-2.0-only WITH Classpath-exception-2.0"]));

    [Fact]
    public void The_bill_of_materials_has_every_restored_project_and_package_and_what_depends_on_what()
    {
        var result = Result(
            Package("Contoso.Json", "1.0.0-beta+1", [(App, PackageUse.Transitive)], license: null),
            Package("Contoso.Web", "1.0.0", [(App, "direct"), (Lib, "direct")], dependencies: ["contoso.json/1.0.0-beta+1"]));
        result.Packages[0] = result.Packages[0] with { License = new PackageLicense(null, null, "https://contoso.example/licence"), RepositoryUrl = "https://git.contoso.example/json" };
        using var stream = new MemoryStream();
        CycloneDxWriter.Write(stream, result, "Contoso", "1.7.0", new DateTimeOffset(2027, 1, 2, 5, 4, 5, TimeSpan.FromHours(2)), Guid.Parse("3e671687-395b-41f5-a30f-a58921a69b79"));
        using var document = JsonDocument.Parse(stream.ToArray());
        var bom = document.RootElement;
        Assert.Equal(("CycloneDX", "1.6", "urn:uuid:3e671687-395b-41f5-a30f-a58921a69b79"), (Text(bom, "bomFormat"), Text(bom, "specVersion"), Text(bom, "serialNumber")));
        Assert.Equal("2027-01-02T03:04:05Z", Text(bom.GetProperty("metadata"), "timestamp"));
        Assert.Equal("Contoso", Text(bom.GetProperty("metadata").GetProperty("component"), "name"));

        var components = bom.GetProperty("components").EnumerateArray().ToList();
        Assert.Equal(["App", "Lib", "Contoso.Json", "Contoso.Web"], components.Select(c => Text(c, "name")));
        var json = components[2];
        Assert.Equal("pkg:nuget/Contoso.Json@1.0.0-beta%2B1", Text(json, "purl"));
        Assert.Equal("https://contoso.example/licence", Text(json.GetProperty("licenses")[0].GetProperty("license"), "url"));
        Assert.Equal(["website", "vcs"], json.GetProperty("externalReferences").EnumerateArray().Select(r => Text(r, "type")));
        Assert.Equal("MIT", Text(components[3].GetProperty("licenses")[0], "expression"));
        Assert.Equal(new string('a', 128), Text(components[3].GetProperty("hashes")[0], "content"));
        Assert.Equal(["Contoso", "Fabrikam"], components[3].GetProperty("authors").EnumerateArray().Select(a => Text(a, "name")));

        var dependencies = bom.GetProperty("dependencies").EnumerateArray().ToDictionary(d => Text(d, "ref"), d => string.Join(" ", d.GetProperty("dependsOn").EnumerateArray().Select(r => r.GetString())));
        Assert.Equal("project:1 project:2", dependencies["solution:Contoso"]);
        Assert.Equal("pkg:nuget/Contoso.Web@1.0.0", dependencies["project:1"]);
        Assert.Equal("pkg:nuget/Contoso.Json@1.0.0-beta%2B1", dependencies["pkg:nuget/Contoso.Web@1.0.0"]);

        // Every reference is a component's, and no two components share one.
        var references = components.Append(bom.GetProperty("metadata").GetProperty("component")).Select(c => Text(c, "bom-ref")).ToList();
        Assert.Equal(references.Count, references.Distinct().Count());
        Assert.Equal(references.Order(), dependencies.Keys.Order());
        Assert.All(dependencies.Values.SelectMany(v => v.Split(' ', StringSplitOptions.RemoveEmptyEntries)), r => Assert.Contains(r, references));
    }

    [Fact]
    public void The_spdx_bill_of_materials_has_the_same_packages_and_dependencies()
    {
        var result = Result(
            Package("Contoso.Json", "1.0.0-beta+1", [(App, PackageUse.Transitive)], license: null),
            Package("Contoso.Web", "1.0.0", [(App, "direct"), (Lib, "direct")], dependencies: ["contoso.json/1.0.0-beta+1"]));
        result.Packages[0] = result.Packages[0] with { License = new PackageLicense(null, "LICENSE.txt", null) };
        using var stream = new MemoryStream();
        SpdxWriter.Write(stream, result, "Contoso Shop", "1.7.0", new DateTimeOffset(2027, 1, 2, 5, 4, 5, TimeSpan.FromHours(2)), Guid.Parse("3e671687-395b-41f5-a30f-a58921a69b79"));
        using var document = JsonDocument.Parse(stream.ToArray());
        var bom = document.RootElement;
        Assert.Equal(("SPDX-2.3", "CC0-1.0", "https://spdx.org/spdxdocs/Contoso%20Shop-3e671687-395b-41f5-a30f-a58921a69b79"), (Text(bom, "spdxVersion"), Text(bom, "dataLicense"), Text(bom, "documentNamespace")));
        Assert.Equal("2027-01-02T03:04:05Z", Text(bom.GetProperty("creationInfo"), "created"));

        var packages = bom.GetProperty("packages").EnumerateArray().ToList();
        Assert.Equal(["Contoso Shop", "App", "Lib", "Contoso.Json", "Contoso.Web"], packages.Select(p => Text(p, "name")));
        Assert.Equal(("NOASSERTION", "The package has a file: LICENSE.txt"), (Text(packages[3], "licenseDeclared"), Text(packages[3], "licenseComments")));
        Assert.Equal("pkg:nuget/Contoso.Json@1.0.0-beta%2B1", Text(packages[3].GetProperty("externalRefs")[0], "referenceLocator"));
        Assert.Equal(("MIT", "1.0.0", new string('a', 128)), (Text(packages[4], "licenseDeclared"), Text(packages[4], "versionInfo"), Text(packages[4].GetProperty("checksums")[0], "checksumValue")));

        var names = packages.ToDictionary(p => Text(p, "SPDXID"), p => Text(p, "name"));
        Assert.All(names.Keys, k => Assert.Matches("^SPDXRef-[A-Za-z0-9.-]+$", k));
        names["SPDXRef-DOCUMENT"] = "document";
        Assert.Equal(
            ["document DESCRIBES Contoso Shop", "Contoso Shop CONTAINS App", "App DEPENDS_ON Contoso.Web", "Contoso Shop CONTAINS Lib", "Lib DEPENDS_ON Contoso.Web", "Contoso.Web DEPENDS_ON Contoso.Json"],
            bom.GetProperty("relationships").EnumerateArray().Select(r => $"{names[Text(r, "spdxElementId")]} {Text(r, "relationshipType")} {names[Text(r, "relatedSpdxElement")]}"));
    }

    private static string Text(JsonElement element, string property) => element.GetProperty(property).GetString()!;
}
