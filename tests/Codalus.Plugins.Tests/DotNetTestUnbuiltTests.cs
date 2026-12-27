using Codalus.Workbench.Testing;

namespace Codalus.Plugins.Tests;

/// <summary>
/// samples/Testing restored but not built, each project with tests its files' syntax doesn't show: inherited ones, an
/// attribute with a name of its own, a class under <c>#if DEBUG</c>.
/// </summary>
public sealed class DotNetTestUnbuiltFixture : DotNetTestFixture
{
    private static readonly (string Project, string Using, string Class, string Test, string Base)[] s_frameworks =
    [
        ("XunitV2Tests", "Xunit", "", "Fact", "FactAttribute"),
        ("XunitV3Tests", "Xunit", "", "Fact", "FactAttribute"),
        ("NUnitTests", "NUnit.Framework", "", "Test", "TestAttribute"),
        ("MSTestVSTestTests", "Microsoft.VisualStudio.TestTools.UnitTesting", "[TestClass]", "TestMethod", "TestMethodAttribute"),
        ("MSTestMtpTests", "Microsoft.VisualStudio.TestTools.UnitTesting", "[TestClass]", "TestMethod", "TestMethodAttribute"),
        ("TUnitTests", "TUnit.Core", "[InheritsTests]", "Test", null!), // its source generator takes [Test] itself only
    ];

    /// <summary>
    /// Builds in the host's own MSBuild node. These tests are about the tests a build adds, and the worker nodes' pipes
    /// starve on a busy Windows runner: a build of 10 s took over 4 minutes there (runs 51524193893 and 52019324534).
    /// </summary>
    protected override async Task<IReadOnlyDictionary<string, string>?> BuildHostEnvironmentAsync(string folder, CancellationToken cancellationToken) =>
        new Dictionary<string, string>(await base.BuildHostEnvironmentAsync(folder, cancellationToken) ?? new Dictionary<string, string>()) { ["CODALUS_BUILD_IN_PROCESS"] = "1" };

    protected override async Task PrepareAsync(CancellationToken cancellationToken)
    {
        foreach (var (project, import, cls, test, attribute) in s_frameworks)
        {
            System.IO.File.WriteAllText(File("tests", project, "Contract.cs"), $$"""
                using {{import}};
                namespace {{project}};
                public abstract class Contract
                {
                    [{{test}}]
                    public void Inherited() { }
                }
                """);
            System.IO.File.WriteAllText(File("tests", project, "Derived.cs"), $$"""
                using {{import}};
                namespace {{project}};
                {{cls}}
                public class Derived : Contract { }
                """);
            System.IO.File.WriteAllText(File("tests", project, "Debugging.cs"), $$"""
                #if DEBUG
                using {{import}};
                namespace {{project}};
                {{(project.StartsWith("MSTest", StringComparison.Ordinal) ? cls : string.Empty)}}
                public class Debugging
                {
                    [{{test}}]
                    public void OnlyInDebug() { }
                }
                #endif
                """);
            if (attribute is not null)
            {
                System.IO.File.WriteAllText(File("tests", project, "Custom.cs"), $$"""
                    using {{import}};
                    namespace {{project}};
                    public class NightlyAttribute : {{attribute}} { }
                    {{cls}}
                    public class Custom
                    {
                        [Nightly]
                        public void OwnAttribute() { }
                    }
                    """);
            }
        }

        await DotnetAsync(cancellationToken, "restore", Path.Combine(Folder, "Testing.slnx"), "-nologo", "-v", "quiet");
    }

    /// <summary>Six projects' methods of <c>CalculatorTests</c> and of the files added above, and the multi-targeted project's.</summary>
    protected override Task ReadyAsync(CancellationToken cancellationToken) =>
        WaitUntilAsync(() => s_frameworks.All(f => Methods(f.Project).Count == (f.Project == "TUnitTests" ? 8 : 9)), cancellationToken,
            () => "the tests in source, having " + string.Join("; ", s_frameworks.Select(f => $"{f.Project}: {string.Join(", ", Methods(f.Project))}")));

    /// <summary>A project's test methods, <c>Class.Method</c>, in order.</summary>
    public List<string> Methods(string project) => Tests.Read(roots => roots.Where(r => r.Label == project)
        .SelectMany(r => r.Children).SelectMany(ns => ns.Children).SelectMany(c => c.Children.Select(m => c.Label + "." + m.Label)).Order(StringComparer.Ordinal).ToList());
}

/// <summary>What the Test Explorer lists before any build, against what the runners list after one (ADR 0010).</summary>
public sealed class DotNetTestUnbuiltTests(DotNetTestUnbuiltFixture fixture) : IClassFixture<DotNetTestUnbuiltFixture>
{
    private static readonly string[] s_projects = ["XunitV2Tests", "XunitV3Tests", "NUnitTests", "MSTestVSTestTests", "MSTestMtpTests", "TUnitTests"];

    [Fact]
    public async Task Every_test_method_shows_before_a_build_and_the_runners_list_the_same_ones()
    {
        // The build, the runners' listing and the run have a limit each, as the build in the other fixture has its own: on
        // Windows' busy runner the three together took more than one (run 51524193893). The log says how long each took.
        CancellationTokenSource Limit()
        {
            var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            limit.CancelAfter(DotNetTestFixture.Timeout);
            return limit;
        }

        using var timeout = Limit();
        fixture.Record("[test] started");
        var before = s_projects.ToDictionary(p => p, fixture.Methods);
        Assert.All(before.Values, methods => Assert.Contains("Derived.Inherited", methods));
        Assert.All(before.Values, methods => Assert.Contains("Debugging.OnlyInDebug", methods));
        Assert.All(before.Where(p => p.Key != "TUnitTests"), p => Assert.Contains("Custom.OwnAttribute", p.Value));

        // An inherited test opens where the base class declares it; a theory says its cases come later.
        var inherited = fixture.Node("NUnitTests", "NUnitTests", "Derived", "Inherited");
        Assert.EndsWith("/Contract.cs", inherited.Uri, StringComparison.Ordinal);
        Assert.Equal("cases listed after a build", fixture.Node("NUnitTests", "NUnitTests", "CalculatorTests", "Divides").Description);
        Assert.Null(inherited.Description);

        // A file another program changed: a new test in a base class shows in the derived one, with no file opened.
        var contract = fixture.File("tests", "XunitV2Tests", "Contract.cs");
        var text = await System.IO.File.ReadAllTextAsync(contract, timeout.Token);
        await System.IO.File.WriteAllTextAsync(contract, text.Replace("public void Inherited() { }", "public void Inherited() { }\n    [Fact]\n    public void AddedOutside() { }", StringComparison.Ordinal), timeout.Token);
        await fixture.WaitUntilAsync(() => fixture.Methods("XunitV2Tests").Contains("Derived.AddedOutside"), timeout.Token, () => "the test added on disk");
        before["XunitV2Tests"] = fixture.Methods("XunitV2Tests");

        fixture.Record("[test] the test added on disk shows; building");

        // Built: the runners' tests join the source's methods, so nothing shows twice and nothing goes.
        using var building = Limit();
        var result = await fixture.Builds.BuildAsync("build", null, building.Token);
        Assert.True(result.Succeeded, fixture.Log);
        fixture.Record("[test] built");
        using var listing = Limit();
        await fixture.WaitUntilAsync(() => s_projects.All(p => fixture.Node(p, p, "CalculatorTests", "Divides").Children.Count == 2), listing.Token, () => "the runners' tests");
        Assert.All(s_projects, p => Assert.Equal(before[p], fixture.Methods(p)));
        Assert.All(s_projects, p => Assert.Null(fixture.Node(p, p, "CalculatorTests", "Divides").Description));

        fixture.Record("[test] the runners' tests listed; running");

        // Every method found in source is one the runners have.
        var classes = s_projects.Select(p => fixture.Node(p, p, "Derived").Key).ToList();
        using var running = Limit();
        Assert.True(await fixture.Tests.RunAsync(TestRunKind.Run, classes, running.Token), fixture.Log);
        Assert.False(running.IsCancellationRequested, "Timed out running the tests. Log:\n" + fixture.Log); // a cancelled run returns with no results
        Assert.All(s_projects, p => Assert.Equal(TestOutcome.Passed, fixture.Node(p, p, "Derived", "Inherited").AggregateOutcome()));
    }
}
