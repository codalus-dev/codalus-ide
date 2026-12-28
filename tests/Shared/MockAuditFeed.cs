using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace Codalus.Tests;

/// <summary>
/// A NuGet V3 feed that restores (M82): packages built in memory with dependencies, a licence of each kind and a
/// deprecation, and, unless <paramref name="advisories"/> is off, the vulnerability database restore's own audit reads.
/// Every URL is under a path of its own, since NuGet keeps them in its machine-wide HTTP cache by URL and a loopback port
/// comes back for later feeds.
/// </summary>
internal sealed class MockAuditFeed : IAsyncDisposable
{
    /// <param name="License">The <c>.nuspec</c>'s licence elements, or null for none.</param>
    /// <param name="Dependencies">Package ids and the ranges asked for.</param>
    public sealed record Package(string Id, string Version, string? License, (string Id, string Range)[] Dependencies, string Framework, string? Alternate)
    {
        public bool Deprecated => Alternate is not null;
    }

    private readonly List<Package> _packages = [];
    private readonly Dictionary<string, List<(string Url, int Severity, string Versions)>> _advisories = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _withAdvisories;
    private readonly MockHttpServer _server;
    private readonly string _prefix = Guid.NewGuid().ToString("N");

    public MockAuditFeed(bool advisories = true)
    {
        _withAdvisories = advisories;
        _server = new MockHttpServer(Handle);
    }

    public const string Advisory = "https://advisories.contoso.example/1";

    /// <summary>The packages of <see cref="WriteSolution"/>: App asks for Contoso.Web, which brings in a vulnerable Contoso.Json.</summary>
    public static MockAuditFeed Sample(bool advisories = true) =>
        new MockAuditFeed(advisories)
            .Add("Contoso.Web", "1.0.0", dependencies: [("Contoso.Json", "1.0.0")])
            .Add("Contoso.Web", "1.1.0", dependencies: [("Contoso.Json", "1.2.0")])
            .Add("Contoso.Json", "1.0.0", """<license type="file">LICENSE.txt</license>""")
            .Add("Contoso.Json", "1.1.0")
            .Add("Contoso.Json", "1.2.0")
            .Add("Contoso.Json", "2.0.0")
            .Add("Contoso.Json", "3.0.0", framework: "net99.0")
            .Add("Contoso.Json", "4.0.0-beta.1")
            .Add("Contoso.Old", "1.0.0", "<licenseUrl>https://contoso.example/licence</licenseUrl>", alternate: "Contoso.New")
            .Add("Contoso.Plain", "1.0.0", license: null)
            .Vulnerable("Contoso.Json", "(, 1.2.0)", 2, Advisory)
            .Vulnerable("Contoso.Json", "[1.0.0]", 1, "https://advisories.contoso.example/2");

    /// <summary>
    /// Writes Contoso.slnx (App and the multi-targeted Lib) into a folder, restoring from this feed into a packages folder
    /// of its own, with the vulnerabilities of <paramref name="audit"/> when it's given. Returns the solution's path.
    /// </summary>
    public string WriteSolution(string root, MockAuditFeed? audit = null)
    {
        Directory.CreateDirectory(root);

        // Nothing comes from anywhere but the mock feed: no targeting packs either, so no code to miss them.
        File.WriteAllText(Path.Combine(root, "Directory.Build.props"), """
            <Project>
              <PropertyGroup>
                <DisableImplicitFrameworkReferences>true</DisableImplicitFrameworkReferences>
                <DisableTransitiveFrameworkReferenceDownloads>true</DisableTransitiveFrameworkReferenceDownloads>
                <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
                <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"), "<Project />");
        File.WriteAllText(Path.Combine(root, "nuget.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config><add key="globalPackagesFolder" value="{Path.Combine(root, "packages")}" /></config>
              <packageSources><clear /><add key="contoso" value="{IndexUrl}" allowInsecureConnections="true" /></packageSources>
              <packageSourceMapping><clear /></packageSourceMapping>
              {(audit is null ? null : $"""<auditSources><clear /><add key="advisories" value="{audit.IndexUrl}" allowInsecureConnections="true" /></auditSources>""")}
            </configuration>
            """);
        Project("App", "net10.0", ("Contoso.Web", "1.0.0"), ("Contoso.Old", "1.0.0"));
        Project("Lib", "net8.0;net10.0", ("Contoso.Json", "2.0.0"), ("Contoso.Plain", "1.0.0"));
        var solution = Path.Combine(root, "Contoso.slnx");
        File.WriteAllText(solution, """<Solution><Project Path="App/App.csproj" /><Project Path="Lib/Lib.csproj" /></Solution>""");
        return solution;

        void Project(string name, string frameworks, params (string Id, string Version)[] packages)
        {
            Directory.CreateDirectory(Path.Combine(root, name));
            File.WriteAllText(Path.Combine(root, name, name + ".csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFrameworks>{frameworks}</TargetFrameworks></PropertyGroup>
                  <ItemGroup>{string.Concat(packages.Select(p => $"""<PackageReference Include="{p.Id}" Version="{p.Version}" />"""))}</ItemGroup>
                </Project>
                """);
        }
    }

    public string IndexUrl => Base + "v3/index.json";

    private string Base => _server.BaseUrl.TrimEnd('/') + "/" + _prefix + "/";

    public MockAuditFeed Add(string id, string version, string? license = """<license type="expression">MIT</license>""", (string Id, string Range)[]? dependencies = null, string framework = "net8.0", string? alternate = null)
    {
        _packages.Add(new Package(id, version, license, dependencies ?? [], framework, alternate));
        return this;
    }

    /// <summary>A known vulnerability (0 low, 1 moderate, 2 high, 3 critical) of the versions in a range.</summary>
    public MockAuditFeed Vulnerable(string id, string versions, int severity, string url)
    {
        if (!_advisories.TryGetValue(id, out var list))
        {
            _advisories[id] = list = [];
        }

        list.Add((url, severity, versions));
        return this;
    }

    private MockHttpResponse Handle(MockHttpRequest request)
    {
        var path = request.Path.TrimStart('/');
        if (!path.StartsWith(_prefix + "/", StringComparison.Ordinal))
        {
            return MockHttpResponse.NotFound();
        }

        return path[(_prefix.Length + 1)..].Split('/') switch
        {
            ["v3", "index.json"] => Index(),
            ["vulnerabilities", "index.json"] => MockHttpResponse.Json($$"""[ { "@name": "base", "@id": "{{Base}}vulnerabilities/base.json", "@updated": "2026-12-01T00:00:00Z" } ]"""),
            ["vulnerabilities", "base.json"] => MockHttpResponse.Json(new JsonObject(_advisories.Select(a => KeyValuePair.Create<string, JsonNode?>(a.Key.ToLowerInvariant(), Array(a.Value.Select(v => new JsonObject { ["url"] = v.Url, ["severity"] = v.Severity, ["versions"] = v.Versions }))))).ToJsonString()),
            ["registration", var id, "index.json"] => Registration(id),
            ["flat", var id, "index.json"] when Versions(id) is { Count: > 0 } versions => MockHttpResponse.Json(new JsonObject { ["versions"] = Array(versions.Select(v => JsonValue.Create(v.Version))) }.ToJsonString()),
            ["flat", var id, var version, _] when Versions(id).FirstOrDefault(v => v.Version == version) is { } package => new MockHttpResponse(200, Build(package), "application/octet-stream"),
            _ => MockHttpResponse.NotFound(),
        };
    }

    /// <summary>Built as nodes, not serialized by reflection: the published app's smoke test runs this feed too (Native AOT).</summary>
    private static JsonArray Array(IEnumerable<JsonNode> nodes) => new([.. nodes]);

    private List<Package> Versions(string id) => [.. _packages.Where(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))];

    private MockHttpResponse Index()
    {
        var resources = new List<JsonObject>
        {
            Resource("registration/", "RegistrationsBaseUrl"),
            Resource("registration/", "RegistrationsBaseUrl/3.6.0"),
            Resource("flat/", "PackageBaseAddress/3.0.0"),
        };
        if (_withAdvisories)
        {
            resources.Add(Resource("vulnerabilities/index.json", "VulnerabilityInfo/6.7.0"));
        }

        return MockHttpResponse.Json(new JsonObject { ["version"] = "3.0.0", ["resources"] = Array(resources) }.ToJsonString());

        JsonObject Resource(string path, string type) => new() { ["@id"] = Base + path, ["@type"] = type };
    }

    private MockHttpResponse Registration(string id)
    {
        var versions = Versions(id);
        if (versions.Count == 0)
        {
            return MockHttpResponse.NotFound();
        }

        var leaves = versions.Select(v => $$"""
            {
              "@id": "{{Base}}registration/{{id}}/{{v.Version}}.json",
              "catalogEntry": {
                "@id": "{{Base}}catalog/{{id}}.{{v.Version}}.json",
                "id": "{{v.Id}}", "version": "{{v.Version}}", "description": "A test package.", "authors": "Contoso", "listed": true,
                "dependencyGroups": [ { "targetFramework": "{{v.Framework}}", "dependencies": {{Array(v.Dependencies.Select(d => new JsonObject { ["id"] = d.Id, ["range"] = d.Range })).ToJsonString()}} } ]
                {{(v.Deprecated ? $$""", "deprecation": { "reasons": [ "Legacy" ], "message": "No longer maintained.", "alternatePackage": { "id": "{{v.Alternate}}", "range": "*" } }""" : string.Empty)}}
              },
              "packageContent": "{{Base}}flat/{{id}}/{{v.Version}}/{{id}}.{{v.Version}}.nupkg"
            }
            """);
        return MockHttpResponse.Json($$"""
            { "count": 1, "items": [ { "@id": "{{Base}}registration/{{id}}/index.json#page", "count": {{versions.Count}}, "lower": "{{versions[0].Version}}", "upper": "{{versions[^1].Version}}", "items": [ {{string.Join(",", leaves)}} ] } ] }
            """);
    }

    private static byte[] Build(Package package)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }

            Add(package.Id + ".nuspec", $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>{package.Id}</id>
                    <version>{package.Version}</version>
                    <authors>Contoso</authors>
                    <description>A test package.</description>
                    {package.License}
                    <projectUrl>https://contoso.example/{package.Id}</projectUrl>
                    <repository type="git" url="https://git.contoso.example/{package.Id}" />
                    <dependencies>
                      <group targetFramework="{package.Framework}">
                        {string.Concat(package.Dependencies.Select(d => $"<dependency id=\"{d.Id}\" version=\"{d.Range}\" />"))}
                      </group>
                    </dependencies>
                  </metadata>
                </package>
                """);
            Add($"lib/{package.Framework}/_._", string.Empty);
            Add("LICENSE.txt", "A licence of its own.");
        }

        return stream.ToArray();
    }

    public ValueTask DisposeAsync() => _server.DisposeAsync();
}
