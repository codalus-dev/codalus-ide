using System.Diagnostics;
using System.IO.Compression;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Tests;
using Codalus.Workbench.Packages;
using Codalus.Workbench.Projects;

namespace Codalus.Projects.Tests;

/// <summary>A library's public API against its releases on a folder feed (M84, ADR 0155), with the SDK's own comparison.</summary>
public sealed class ApiComparisonTests : IAsyncLifetime
{
    private const string Released = """
        namespace Contoso;
        public class Order { public int Id { get; set; } public void Ship(string to) { } public int Total() => 0; }
        public interface IShop { void Open(); }
        public class Gone { }
        public enum Kind { A = 1, B = 2 }
        """;

    private const string Changed = """
        namespace Contoso;
        public sealed class Order { public int Id { get; set; } public void Ship(string to, bool fast) { } public int Total() => 0; }
        public interface IShop { void Open(); void Close(); }
        public class Fresh { }
        public enum Kind { A = 1, B = 3 }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus api " + Guid.NewGuid().ToString("N"));
    private SolutionService _service = null!;
    private PackageService _packages = null!;

    private static CancellationToken Timeout() => new CancellationTokenSource(TimeSpan.FromMinutes(4)).Token;

    private string Library => Path.Combine(_root, "Lib", "Lib.csproj");

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Lib"));
        Directory.CreateDirectory(Path.Combine(_root, "feed"));
        FixtureSdk.Pin(_root);

        // Nothing comes from anywhere but the folder feed: no targeting packs for frameworks the library doesn't use.
        File.WriteAllText(Path.Combine(_root, "Directory.Build.props"), "<Project><PropertyGroup><DisableTransitiveFrameworkReferenceDownloads>true</DisableTransitiveFrameworkReferenceDownloads></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(_root, "Directory.Packages.props"), "<Project />");
        File.WriteAllText(Path.Combine(_root, "nuget.config"), $"""
            <configuration>
              <config><add key="globalPackagesFolder" value="{Path.Combine(_root, "packages")}" /></config>
              <packageSources><clear /><add key="contoso" value="{Path.Combine(_root, "feed")}" /></packageSources>
              <packageSourceMapping><clear /></packageSourceMapping>
            </configuration>
            """);
        File.WriteAllText(Path.Combine(_root, "Contoso.slnx"), """<Solution><Project Path="Lib/Lib.csproj" /></Solution>""");
        _service = new SolutionService(() => BuildHostIntegrationTests.HostAssemblyPath, new SupervisionPolicy { InitialBackoff = TimeSpan.FromMilliseconds(50) });
        _service.Log += (_, line) => Console.Error.WriteLine("[host] " + line);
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

    private void Write(string code, string version, string properties = "")
    {
        File.WriteAllText(Library, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <AssemblyName>Contoso.Lib</AssemblyName>
                <Version>{version}</Version>
                {properties}
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_root, "Lib", "Api.cs"), code);
    }

    private async Task ReleaseAsync(string code, string version)
    {
        Write(code, version);
        var (packed, output) = await PackAsync();
        Assert.True(packed, output);
    }

    private async Task<(bool Succeeded, string Output)> PackAsync()
    {
        var start = new ProcessStartInfo("dotnet", ["pack", Library, "-o", Path.Combine(_root, "feed"), "-nologo", "-nodeReuse:false", "-p:UseSharedCompilation=false"]) { WorkingDirectory = _root, RedirectStandardOutput = true };
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync(Timeout());
        await process.WaitForExitAsync(Timeout());
        return (process.ExitCode == 0, output);
    }

    private async Task<ApiComparisonResult> CompareAsync(string? version = null, string? assembly = null)
    {
        await _service.OpenAsync(Path.Combine(_root, "Contoso.slnx"), trusted: true, restore: false, Timeout());
        return await _packages.CompareApiAsync(Library, Timeout(), version, assembly);
    }

    private static string[] Describe(IEnumerable<ApiChange> changes) => [.. changes.Select(c => $"{(c.Breaking ? "!" : "")}{c.Kind} {c.Target}")];

    [Fact]
    public async Task The_public_api_is_compared_with_the_latest_stable_release_by_default()
    {
        await ReleaseAsync("public class Early { }", "0.9.0");
        await ReleaseAsync(Released, "1.0.0");
        await ReleaseAsync("public class Preview { }", "2.0.0-beta.1");
        Write(Changed, "2.0.0");

        var result = await CompareAsync();
        Assert.True(result.Error is null, result.Error + result.Output);
        Assert.Equal(("Contoso.Lib", "1.0.0", false), (result.Baseline.PackageId, result.Baseline.Version, result.Baseline.FromProject));
        Assert.Empty(result.DroppedFrameworks);
        var framework = Assert.Single(result.Frameworks);
        Assert.True(File.Exists(framework.BaselineAssembly) && File.Exists(framework.Assembly));
        Assert.Equal(
            [
                "added T:Contoso.Fresh",
                "!removed T:Contoso.Gone",
                "!added M:Contoso.IShop.Close",
                "!changed F:Contoso.Kind.B",
                "!changed T:Contoso.Order",
                "!removed M:Contoso.Order.Ship(System.String)",
                "added M:Contoso.Order.Ship(System.String,System.Boolean)",
            ],
            Describe(framework.Changes));

        // What's accepted in the project's file is what package validation accepts after dotnet pack.
        Write(Changed, "2.0.0", "<EnablePackageValidation>true</EnablePackageValidation><PackageValidationBaselineVersion>1.0.0</PackageValidationBaselineVersion>");
        Assert.Equal(Path.Combine(_root, "Lib", "CompatibilitySuppressions.xml"), result.SuppressionFile);
        ApiSuppressions.Accept(result.SuppressionFile!, framework.Changes.Where(c => c is { Breaking: true, Rule: not "CP0011" }).Select(c => (c, framework)), "Planned for 2.0");
        var (packed, output) = await PackAsync();
        Assert.False(packed, output);
        Assert.Contains("CP0011", output);
        Assert.DoesNotContain("CP0002", output);
        ApiSuppressions.Accept(result.SuppressionFile!, framework.Changes.Where(c => c.Breaking).Select(c => (c, framework)), "Planned for 2.0");
        (packed, output) = await PackAsync();
        Assert.True(packed, output);
        Assert.All(ApiComparison.Differences(result, ApiSuppressions.Load(result.SuppressionFile!)), d => Assert.False(d.IsBreaking));

        // Accepted against the released assembly itself, a change is the same one in the file.
        File.Delete(result.SuppressionFile!);
        var built = await _packages.CompareApiAsync(Library, Timeout(), assembly: framework.BaselineAssembly);
        Assert.Equal(framework.Changes, Assert.Single(built.Frameworks).Changes);
        ApiSuppressions.Accept(built.SuppressionFile!, built.Frameworks[0].Changes.Where(c => c.Breaking).Select(c => (c, built.Frameworks[0])), "Planned for 2.0");
        Assert.All(ApiComparison.Differences(built, ApiSuppressions.Load(built.SuppressionFile!)), d => Assert.False(d.IsBreaking));
        (packed, output) = await PackAsync();
        Assert.True(packed, output);

        // The same source as the release has no differences, and an assembly can be compared with too.
        Write(Released, "2.0.0");
        var same = await _packages.CompareApiAsync(Library, Timeout(), assembly: framework.BaselineAssembly);
        Assert.True(same.Error is null, same.Error + same.Output);
        Assert.Empty(Assert.Single(same.Frameworks).Changes);
    }

    [Fact]
    public async Task The_projects_own_baseline_wins_and_what_cant_be_compared_says_why()
    {
        Write(Released, "1.0.0");
        Assert.Equal(ApiComparisonErrors.NotPublished, (await CompareAsync()).Error);

        await ReleaseAsync("namespace Contoso; public class Early { }", "0.9.0");
        await ReleaseAsync(Released, "1.0.0");
        Assert.Equal(ApiComparisonErrors.VersionNotFound, (await _packages.CompareApiAsync(Library, Timeout(), "7.0.0")).Error);

        Write(Released, "2.0.0", "<PackageValidationBaselineVersion>0.9.0</PackageValidationBaselineVersion>");
        var result = await _packages.CompareApiAsync(Library, Timeout());
        Assert.True(result.Error is null, result.Error + result.Output);
        Assert.Equal(("0.9.0", true), (result.Baseline.Version, result.Baseline.FromProject));
        Assert.Contains("!removed T:Contoso.Early", Describe(result.Frameworks[0].Changes));

        Write("not C#", "2.0.0");
        var broken = await _packages.CompareApiAsync(Library, Timeout());
        Assert.Equal(ApiComparisonErrors.BuildFailed, broken.Error);
        Assert.Contains("Api.cs", broken.Output);
    }

    [Fact]
    public async Task A_framework_is_compared_with_the_nearest_one_of_the_release()
    {
        await ReleaseAsync(Released, "1.0.0");

        // The same assembly, released for frameworks that the project no longer targets.
        var feed = Path.Combine(_root, "feed");
        using (var source = ZipFile.OpenRead(Path.Combine(feed, "Contoso.Lib.1.0.0.nupkg")))
        using (var package = ZipFile.Open(Path.Combine(feed, "Contoso.Lib.1.1.0.nupkg"), ZipArchiveMode.Create))
        {
            await using var nuspec = new StreamWriter(await package.CreateEntry("Contoso.Lib.nuspec").OpenAsync(Timeout()));
            await nuspec.WriteAsync("""<package><metadata><id>Contoso.Lib</id><version>1.1.0</version><authors>Contoso</authors><description>A library.</description></metadata></package>""");
            await nuspec.DisposeAsync();
            foreach (var framework in new[] { "net472", "netstandard2.0" })
            {
                await using var from = await source.Entries.Single(e => e.Name == "Contoso.Lib.dll").OpenAsync(Timeout());
                await using var to = await package.CreateEntry($"lib/{framework}/Contoso.Lib.dll").OpenAsync(Timeout());
                await from.CopyToAsync(to, Timeout());
            }
        }

        Write(Released, "2.0.0");
        var result = await CompareAsync();
        Assert.True(result.Error is null, result.Error + result.Output);
        Assert.Equal(("1.1.0", "netstandard2.0"), (result.Baseline.Version, Assert.Single(result.Frameworks).BaselineFramework));
        Assert.Empty(result.Frameworks[0].Changes);
        Assert.Equal(["net472", "netstandard2.0"], result.DroppedFrameworks);
    }
}
