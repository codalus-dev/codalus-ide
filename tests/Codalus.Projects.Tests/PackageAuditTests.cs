using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Tests;
using Codalus.Workbench.Packages;
using Codalus.Workbench.Projects;

namespace Codalus.Projects.Tests;

/// <summary>The dependency audit (M82) through the real build host and a real restore, on a mock feed.</summary>
public sealed class PackageAuditTests : IAsyncLifetime
{
    private const string Advisory = MockAuditFeed.Advisory;
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-audit-" + Guid.NewGuid().ToString("N"));
    private SolutionService _service = null!;
    private PackageService _packages = null!;

    private static CancellationToken Timeout() =>
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken, new CancellationTokenSource(TimeSpan.FromSeconds(180)).Token).Token;

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        FixtureSdk.Pin(_root);
        _service = new SolutionService(() => BuildHostIntegrationTests.HostAssemblyPath, new SupervisionPolicy { InitialBackoff = TimeSpan.FromMilliseconds(50) });
        _service.Log += (_, line) => Console.Error.WriteLine("[host] " + line);
        _service.RestoreOutput += (_, line) => Console.Error.WriteLine("[restore] " + line);
        _packages = new PackageService(_service);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Write(MockAuditFeed feed, MockAuditFeed? auditFeed = null) => feed.WriteSolution(_root, auditFeed);

    private async Task RestoredAfterAsync(Func<Task> action, string state = "succeeded")
    {
        var restored = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, RestoreStateChangedEventArgs e)
        {
            if (e.State != "running")
            {
                restored.TrySetResult(e.State);
            }
        }

        _service.RestoreStateChanged += Handler;
        await action();
        Assert.Equal(state, await restored.Task.WaitAsync(Timeout()));
        _service.RestoreStateChanged -= Handler;
    }

    private async Task<PackageAuditResult> AuditRestoredAsync()
    {
        await RestoredAfterAsync(() => _service.OpenAsync(Path.Combine(_root, "Contoso.slnx"), trusted: true, restore: true, Timeout()));
        return await _packages.AuditAsync(prerelease: false, Timeout());
    }

    [Fact]
    public async Task Every_package_of_the_solution_has_its_uses_advisories_versions_deprecation_and_licence()
    {
        await using var feed = MockAuditFeed.Sample();
        Write(feed);
        var audit = await AuditRestoredAsync();

        Assert.Empty(audit.Errors);
        Assert.Equal(["contoso"], audit.AdvisorySources);
        Assert.Equal([("App", true), ("Lib", true)], audit.Projects.Select(p => (p.Name, p.Restored)));
        Assert.Equal(["Contoso.Json/1.0.0", "Contoso.Json/2.0.0", "Contoso.Old/1.0.0", "Contoso.Plain/1.0.0", "Contoso.Web/1.0.0"], audit.Packages.Select(p => $"{p.Id}/{p.Version}"));

        // The transitive one: who uses it, both advisories with the worst first, the lowest version without one, and the
        // newest that supports net10.0 (3.0.0 doesn't, and 4.0.0 is a prerelease).
        var json = audit.Packages[0];
        Assert.Equal([("App.csproj", "net10.0", PackageUse.Transitive, null)], json.Uses.Select(u => (Path.GetFileName(u.Project), u.Framework, u.Kind, u.Requested)));
        Assert.Equal([(2, Advisory), (1, "https://advisories.contoso.example/2")], json.Vulnerabilities.Select(v => (v.Severity, v.AdvisoryUrl)));
        Assert.Equal(("1.2.0", "2.0.0"), (json.SafeVersion, json.Latest));
        Assert.Equal(new PackageLicense(null, "LICENSE.txt", null), json.License);

        // The same package asked for by another project, in both its frameworks, at a version that's fine.
        var direct = audit.Packages[1];
        Assert.Equal([("net10.0", InstalledPackageKinds.Direct, "2.0.0"), ("net8.0", InstalledPackageKinds.Direct, "2.0.0")], direct.Uses.Select(u => (u.Framework, u.Kind, u.Requested)).Order());
        Assert.Empty(direct.Vulnerabilities);
        Assert.Null(direct.SafeVersion);

        var old = audit.Packages[2];
        Assert.Equal("Contoso.New", old.Deprecation?.AlternateId);
        Assert.Equal(new PackageLicense(null, null, "https://contoso.example/licence"), old.License);
        Assert.Equal(new PackageLicense(null, null, null), audit.Packages[3].License);

        var web = audit.Packages[4];
        Assert.Equal(new PackageLicense("MIT", null, null), web.License);
        Assert.Equal(["Contoso.Json/1.0.0"], web.Dependencies);
        Assert.Equal("1.1.0", web.Latest);
        Assert.Equal(("Contoso", "https://contoso.example/Contoso.Web", "https://git.contoso.example/Contoso.Web"), (web.Authors, web.ProjectUrl, web.RepositoryUrl));
        Assert.Equal(128, web.Sha512?.Length);
    }

    [Fact]
    public async Task A_pinned_package_isnt_outdated_and_a_capped_one_is_only_within_its_range()
    {
        // #1033, in the audit: App pins Contoso.Web, and Lib stays below 2.0 of Contoso.Json.
        await using var feed = MockAuditFeed.Sample();
        Write(feed);
        Change("App", "Contoso.Web\" Version=\"1.0.0", "Contoso.Web\" Version=\"[1.0.0]");
        Change("Lib", "Contoso.Json\" Version=\"2.0.0", "Contoso.Json\" Version=\"[1.1.0, 2.0)");
        await RestoredAfterAsync(() => _service.OpenAsync(Path.Combine(_root, "Contoso.slnx"), trusted: true, restore: true, Timeout()));

        var audit = DependencyAudit.Create(await _packages.AuditAsync(prerelease: false, Timeout()));
        var web = audit.Entries.Single(e => e.Package.Id == "Contoso.Web");
        Assert.Equal(("1.0.0", false), (web.Package.Latest, web.Findings.HasFlag(AuditFindings.Outdated)));
        var json = audit.Entries.Single(e => e.Package is { Id: "Contoso.Json", Version: "1.1.0" });
        Assert.Equal(("1.2.0", true), (json.Package.Latest, json.Findings.HasFlag(AuditFindings.Outdated)));

        // Update Selected moves it to the same version, and keeps the range's end.
        var plan = await _packages.PlanFixesAsync([new("Contoso.Json", "1.1.0", Latest: true)], prerelease: false, pinTransitive: false, Timeout());
        Assert.Equal("1.2.0", Assert.Single(plan.Fixes).To);
        await _packages.InstallAsync([new PackageEditTarget(Path.Combine(_root, "Lib", "Lib.csproj"))], "Contoso.Json", "1.2.0", versionOverride: false, Timeout());
        Assert.Contains("\"[1.2.0, 2.0)\"", File.ReadAllText(Path.Combine(_root, "Lib", "Lib.csproj")), StringComparison.Ordinal);

        void Change(string project, string from, string to)
        {
            var file = Path.Combine(_root, project, project + ".csproj");
            var text = File.ReadAllText(file);
            Assert.Contains(from, text, StringComparison.Ordinal);
            File.WriteAllText(file, text.Replace(from, to, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Audit_sources_are_asked_for_advisories_in_place_of_the_package_sources()
    {
        await using var feed = MockAuditFeed.Sample(advisories: false);
        await using var advisories = new MockAuditFeed().Vulnerable("Contoso.Web", "[1.0.0]", 3, Advisory);
        Write(feed, advisories);
        var audit = await AuditRestoredAsync();
        Assert.Equal(["advisories"], audit.AdvisorySources);
        Assert.Equal(["Contoso.Web"], audit.Packages.Where(p => p.Vulnerabilities.Length > 0).Select(p => p.Id));
        Assert.Equal("1.1.0", audit.Packages.Single(p => p.Id == "Contoso.Web").SafeVersion);
    }

    [Fact]
    public async Task Without_a_restore_or_a_source_of_advisories_the_audit_says_so()
    {
        await using var feed = MockAuditFeed.Sample(advisories: false);
        Write(feed);

        // Two non-SDK-style projects: Legacy has a packages.config, which no graph is written for, and Plain asks for nothing.
        foreach (var name in new[] { "Legacy", "Plain" })
        {
            Directory.CreateDirectory(Path.Combine(_root, name));
            File.WriteAllText(Path.Combine(_root, name, name + ".csproj"), """
                <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
                  <PropertyGroup><TargetFrameworkVersion>v4.8</TargetFrameworkVersion><OutputType>Library</OutputType></PropertyGroup>
                  <Import Project="$(MSBuildToolsPath)\Microsoft.CSharp.targets" />
                </Project>
                """);
        }

        File.WriteAllText(Path.Combine(_root, "Legacy", "packages.config"), """<packages><package id="Contoso.Json" version="1.0.0" targetFramework="net48" /></packages>""");
        File.WriteAllText(Path.Combine(_root, "Contoso.slnx"), """<Solution><Project Path="App/App.csproj" /><Project Path="Lib/Lib.csproj" /><Project Path="Legacy/Legacy.csproj" /><Project Path="Plain/Plain.csproj" /></Solution>""");
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _service.ProgressChanged += (_, _) =>
        {
            if (_service.Progress is { Completed: true })
            {
                loaded.TrySetResult();
            }
        };
        await _service.OpenAsync(Path.Combine(_root, "Contoso.slnx"), trusted: true, restore: false, Timeout());
        await loaded.Task.WaitAsync(Timeout());
        var audit = await _packages.AuditAsync(prerelease: false, Timeout());
        Assert.Empty(audit.Packages);
        Assert.Empty(audit.AdvisorySources);
        Assert.Equal(
            [("App", false, false), ("Legacy", true, true), ("Lib", false, false), ("Plain", true, false)],
            audit.Projects.Select(p => (p.Name, p.Restored, p.PackagesConfig)).Order());
    }

    [Fact]
    public async Task A_package_that_no_source_has_is_named_with_its_project()
    {
        await using var feed = MockAuditFeed.Sample();
        Write(feed);
        var lib = Path.Combine(_root, "Lib", "Lib.csproj");
        await File.WriteAllTextAsync(lib, (await File.ReadAllTextAsync(lib, Timeout())).Replace("</Project>", """<ItemGroup><PackageReference Include="Contoso.Nowhere" Version="1.0.0" /></ItemGroup></Project>""", StringComparison.Ordinal), Timeout());
        await RestoredAfterAsync(() => _service.OpenAsync(Path.Combine(_root, "Contoso.slnx"), trusted: true, restore: true, Timeout()), "failed");

        // The restore still writes an assets file, without the package: the rest of the solution is audited.
        var audit = await _packages.AuditAsync(prerelease: false, Timeout());
        Assert.Equal([("App", true, ""), ("Lib", true, "Contoso.Nowhere")], audit.Projects.Select(p => (p.Name, p.Restored, string.Join(",", p.Missing))).Order());
        Assert.Contains(audit.Packages, p => p.Id == "Contoso.Web");
    }

    private static readonly PackageFixRequest s_vulnerable = new("Contoso.Json", "1.0.0", Latest: false);

    private static string Describe(PackageFixPlan plan) =>
        string.Join("; ", plan.Fixes.Select(f => $"{f.Kind} {f.Id} {string.Join(",", f.Projects.Select(p => $"{Path.GetFileNameWithoutExtension(p.Project)}:{p.From}:{Path.GetFileName(p.File)}"))} -> {f.To}")
            .Concat(plan.Blocked.Select(b => $"{b.Reason} {b.Id}/{b.Version}")));

    [Fact]
    public async Task A_vulnerable_transitive_package_is_fixed_by_the_lowest_version_of_its_parent_that_brings_a_safe_one()
    {
        // 1.0.5 still brings in a vulnerable Contoso.Json; 1.1.0 and 1.2.0 a safe one.
        await using var feed = MockAuditFeed.Sample().Add("Contoso.Web", "1.0.5", dependencies: [("Contoso.Json", "1.1.0")]).Add("Contoso.Web", "1.2.0", dependencies: [("Contoso.Json", "2.0.0")]);
        Write(feed);
        await AuditRestoredAsync();
        var plan = await _packages.PlanFixesAsync([s_vulnerable], prerelease: false, pinTransitive: false, Timeout());
        Assert.Equal("update Contoso.Web App:1.0.0:App.csproj -> 1.1.0", Describe(plan));
        Assert.Equal(["Contoso.Json/1.0.0"], plan.Fixes[0].Resolves);

        var project = Path.Combine(_root, "App", "App.csproj");
        IReadOnlyList<string> files = [];
        await RestoredAfterAsync(async () => files = await _packages.ApplyFixesAsync(plan.Fixes, Timeout()));
        Assert.Equal([project], files);
        Assert.Contains("""<PackageReference Include="Contoso.Web" Version="1.1.0" />""", File.ReadAllText(project), StringComparison.Ordinal);
        var audit = await _packages.AuditAsync(prerelease: false, Timeout());
        Assert.DoesNotContain(audit.Packages, p => p.Vulnerabilities.Length > 0);
        Assert.Contains(audit.Packages, p => p is { Id: "Contoso.Json", Version: "1.2.0" });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // asked to pin, although the parent has a version that fixes it
    public async Task A_transitive_package_no_parent_fixes_gets_a_reference_of_its_own(bool pin)
    {
        await using var feed = new MockAuditFeed()
            .Add("Contoso.Web", "1.0.0", dependencies: [("Contoso.Middle", "1.0.0")])
            .Add("Contoso.Web", "1.1.0", dependencies: [("Contoso.Middle", pin ? "1.1.0" : "1.0.0")])
            .Add("Contoso.Middle", "1.0.0", dependencies: [("Contoso.Json", "1.0.0")])
            .Add("Contoso.Middle", "1.1.0", dependencies: [("Contoso.Json", "1.2.0")])
            .Add("Contoso.Json", "1.0.0").Add("Contoso.Json", "1.2.0").Add("Contoso.Json", "2.0.0")
            .Add("Contoso.Old", "1.0.0").Add("Contoso.Plain", "1.0.0")
            .Vulnerable("Contoso.Json", "(, 1.2.0)", 2, Advisory);
        Write(feed);
        await AuditRestoredAsync();
        Assert.Equal("pin Contoso.Json App:1.0.0:App.csproj -> 1.2.0", Describe(await _packages.PlanFixesAsync([s_vulnerable], prerelease: false, pin, Timeout())));
        if (pin)
        {
            // Through Contoso.Middle, a package the project doesn't ask for itself.
            Assert.Equal("update Contoso.Web App:1.0.0:App.csproj -> 1.1.0", Describe(await _packages.PlanFixesAsync([s_vulnerable], prerelease: false, pinTransitive: false, Timeout())));
        }
    }

    [Fact]
    public async Task A_project_that_references_the_fixed_one_needs_no_change_of_its_own()
    {
        // App gets Contoso.Json 1.0.0 from Contoso.Web and from Lib: once Lib asks for a safe one, so does App.
        await using var feed = MockAuditFeed.Sample();
        Write(feed);
        var (app, lib) = (Path.Combine(_root, "App", "App.csproj"), Path.Combine(_root, "Lib", "Lib.csproj"));
        File.WriteAllText(app, File.ReadAllText(app).Replace("<ItemGroup>", """<ItemGroup><ProjectReference Include="../Lib/Lib.csproj" />""", StringComparison.Ordinal));
        File.WriteAllText(lib, File.ReadAllText(lib).Replace("2.0.0", "1.0.0", StringComparison.Ordinal));
        await AuditRestoredAsync();
        var plan = await _packages.PlanFixesAsync([s_vulnerable], prerelease: false, pinTransitive: false, Timeout());
        Assert.Equal("update Contoso.Json Lib:1.0.0:Lib.csproj -> 1.2.0", Describe(plan));
        await RestoredAfterAsync(() => _packages.ApplyFixesAsync(plan.Fixes, Timeout()));
        Assert.Equal(["Contoso.Json/1.2.0"], (await _packages.AuditAsync(prerelease: false, Timeout())).Packages.Where(p => p.Id == "Contoso.Json").Select(p => $"{p.Id}/{p.Version}"));
    }

    [Fact]
    public async Task With_central_package_management_a_plan_changes_the_central_versions()
    {
        await using var feed = MockAuditFeed.Sample();
        Write(feed);
        var central = Path.Combine(_root, "Directory.Packages.props");
        File.WriteAllText(central, """
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Contoso.Web" Version="1.0.0" />
                <PackageVersion Include="Contoso.Old" Version="1.0.0" />
                <PackageVersion Include="Contoso.Plain" Version="1.0.0" />
                <PackageVersion Include="Contoso.Json" Version="1.1.0" />
              </ItemGroup>
            </Project>
            """);
        foreach (var name in new[] { "App", "Lib" })
        {
            var project = Path.Combine(_root, name, name + ".csproj");
            File.WriteAllText(project, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(project), " Version=\"[^\"]*\"", string.Empty));
        }

        await AuditRestoredAsync();
        var plan = await _packages.PlanFixesAsync([s_vulnerable, new("Contoso.Json", "1.1.0", Latest: true), new("Contoso.Old", "1.0.0", Latest: true)], prerelease: false, pinTransitive: false, Timeout());
        Assert.Equal("update Contoso.Json Lib:1.1.0:Directory.Packages.props -> 2.0.0; update Contoso.Web App:1.0.0:Directory.Packages.props -> 1.1.0; noVersion Contoso.Old/1.0.0", Describe(plan));
        IReadOnlyList<string> files = [];
        await RestoredAfterAsync(async () => files = await _packages.ApplyFixesAsync(plan.Fixes, Timeout()));
        Assert.Equal([central], files);
        Assert.DoesNotContain((await _packages.AuditAsync(prerelease: false, Timeout())).Packages, p => p.Vulnerabilities.Length > 0);
    }
}
