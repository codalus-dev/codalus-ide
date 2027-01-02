using Codalus.Projects.Host;
using Codalus.Projects.Protocol;

namespace Codalus.Projects.Tests;

/// <summary>NuGet's warnings of a build are listed once, under their project (1.9's quality check: each was there twice).</summary>
public sealed class RestoreDiagnosticsTests
{
    private static readonly string s_folder = Path.Combine(Path.GetTempPath(), "contoso");
    private static readonly string s_solution = Path.Combine(s_folder, "Contoso.slnx");
    private static readonly string s_web = Path.Combine(s_folder, "Web", "Web.csproj");
    private static readonly string s_core = Path.Combine(s_folder, "Core", "Core.csproj");

    private static BuildDiagnosticInfo Warning(string code, string file, string project, string message = "Package 'A' 1.0.0 has a known vulnerability") =>
        new(BuildSeverities.Warning, code, message, file, 0, 0, 0, 0, project, null);

    [Fact]
    public void A_warning_of_the_solutions_restore_and_of_its_projects_build_is_the_projects_once()
    {
        var diagnostics = new RestoreDiagnostics();
        Assert.Equal(s_web, diagnostics.Filter(Warning("NU1903", s_web, s_solution))?.Project);
        Assert.Null(diagnostics.Filter(Warning("NU1903", s_web, s_web))); // the project's own build, for each target framework
        Assert.Null(diagnostics.Filter(Warning("NU1903", s_web, s_web)));
        Assert.Equal(s_core, diagnostics.Filter(Warning("NU1903", s_core, s_solution))?.Project); // another project's
        Assert.NotNull(diagnostics.Filter(Warning("NU1903", s_web, s_web, "Package 'B' 1.0.0 has a known vulnerability")));
        Assert.NotNull(diagnostics.Filter(Warning("NU1903", s_web, s_web) with { Severity = BuildSeverities.Error }));
    }

    [Fact]
    public void Other_diagnostics_are_reported_as_they_come()
    {
        var diagnostics = new RestoreDiagnostics();
        var unused = Warning("CS0168", Path.Combine(s_folder, "Web", "A.cs"), s_web);
        Assert.Same(unused, diagnostics.Filter(unused));
        Assert.Same(unused, diagnostics.Filter(unused));
        var analyzer = Warning("NUnit1001", s_web, s_web); // another tool's code that starts with NU
        Assert.Same(analyzer, diagnostics.Filter(analyzer));
        Assert.Same(analyzer, diagnostics.Filter(analyzer));
    }
}
