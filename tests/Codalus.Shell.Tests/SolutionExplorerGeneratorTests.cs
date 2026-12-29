using Avalonia.Headless.XUnit;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Projects;

namespace Codalus.Shell.Tests;

/// <summary>
/// The files of a source generator that is a project of the same solution, in the Solution Explorer and the editor (#943),
/// with real builds of <c>samples/Debugging</c>'s generator and the project that uses it.
/// </summary>
public sealed class SolutionExplorerGeneratorTests
{
    [AvaloniaFact]
    public async Task A_generator_built_in_the_solution_lists_its_files_after_each_build()
    {
        await using var f = ShellFixture.Create();
        var folder = f.CopySample("Debugging");
        var target = Path.Combine(folder, "GeneratorTarget", "GeneratorTarget.csproj");
        var program = Path.Combine(folder, "GeneratorTarget", "Program.cs");
        var solution = Path.Combine(folder, "Generators.slnx");
        File.WriteAllText(solution, """
            <Solution>
              <Project Path="Generator/Generator.csproj" />
              <Project Path="GeneratorTarget/GeneratorTarget.csproj" />
            </Solution>
            """);
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await OpenAsync();
        var explorer = f.Shell.Explorer;

        // A fresh clone: nothing is built, so the analyzer has no files, and expanding it takes its arrow away.
        string? id = null;
        await ShellFixture.PumpUntil(() => (id = Analyzer()) is not null, seconds: 90);
        explorer.Reveal(id!);
        explorer.SetExpanded(Row(), true);
        await ShellFixture.PumpUntil(() => !Row().HasChildren, seconds: 60);
        await f.Shell.OpenFileAsync(program);
        await ShellFixture.PumpUntil(() => Errors().Any(e => e.Contains("'Generated'", StringComparison.Ordinal)), seconds: 60);

        // Built: its file is listed, and the code that uses it has no error.
        await BuildAsync();
        await ShellFixture.PumpUntil(() => Files() is ["Hello.g.cs"], seconds: 60, Describe);
        await ShellFixture.PumpUntil(() => Errors().Count == 0, seconds: 60, Describe);

        // An open generated file follows what its generator writes: an edit to the code it reads, then a new generator.
        await explorer.ActivateAsync(explorer.Rows.First(r => r.Node.Kind == ExplorerNodeKind.GeneratedFile));
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model is { IsReadOnly: true, Name: "Hello.g.cs" }, seconds: 30);
        var opened = f.Shell.ActiveEditor!.Model;
        Assert.Contains("Names = \"Program, Order, Customer\"", opened.Text.Text, StringComparison.Ordinal);
        await f.Shell.OpenFileAsync(program);
        var code = f.Shell.ActiveEditor!.Model.Text;
        code.Insert(code.TextLength, "\ninternal sealed class Invoice { }\n");
        await ShellFixture.PumpUntil(() => opened.Text.Text.Contains("Invoice", StringComparison.Ordinal), seconds: 60, () => opened.Text.Text);
        await f.Shell.ActiveEditor.Model.SaveAsync(TestContext.Current.CancellationToken);
        var source = Path.Combine(folder, "Generator", "HelloGenerator.cs");
        File.WriteAllText(source, File.ReadAllText(source).Replace("public static class Hello", "/// <summary>New.</summary>\\npublic static class Hello", StringComparison.Ordinal));
        await BuildAsync();
        await ShellFixture.PumpUntil(() => opened.Text.Text.Contains("<summary>New.</summary>", StringComparison.Ordinal), seconds: 60, () => opened.Text.Text);
        Assert.True(opened is { IsModified: false, IsReadOnly: true });

        // Changed and built again: the new generator's file, and the code that uses what it writes now.
        var generator = Path.Combine(folder, "Generator", "HelloGenerator.cs");
        File.WriteAllText(generator, File.ReadAllText(generator).Replace("string Names", "string Classes", StringComparison.Ordinal).Replace("Hello.g.cs", "Greeting.g.cs", StringComparison.Ordinal));
        var text = f.Shell.ActiveEditor!.Model.Text;
        text.Replace(text.Text.IndexOf("Hello.Names", StringComparison.Ordinal), "Hello.Names".Length, "Hello.Classes");
        await ShellFixture.PumpUntil(() => Errors().Any(e => e.Contains("'Classes'", StringComparison.Ordinal)), seconds: 60, Describe);
        await f.Shell.ActiveEditor.Model.SaveAsync(TestContext.Current.CancellationToken);
        await BuildAsync();
        await ShellFixture.PumpUntil(() => Files() is ["Greeting.g.cs"], seconds: 60, Describe);
        await ShellFixture.PumpUntil(() => Errors().Count == 0, seconds: 60, Describe);

        // Opened again: still there.
        await f.Shell.CloseSolutionAsync();
        await OpenAsync();
        await ShellFixture.PumpUntil(() => (id = Analyzer()) is not null, seconds: 90);
        explorer.Reveal(id!);
        await ShellFixture.PumpUntil(() => Row().HasChildren, seconds: 60);
        explorer.SetExpanded(Row(), true);
        await ShellFixture.PumpUntil(() => Files() is ["Greeting.g.cs"], seconds: 60, Describe);

        async Task OpenAsync()
        {
            await f.Shell.OpenSolutionAsync(solution);
            await ShellFixture.PumpUntil(() => f.Shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: "ready", Projects: 2 }, seconds: 180);
        }

        async Task BuildAsync()
        {
            var result = await f.Shell.Builds.BuildAsync("Build", null, TestContext.Current.CancellationToken);
            Assert.True(result?.Succeeded, "The build failed.");
        }

        string? Analyzer() => explorer.Root is { } root
            ? Find(root, n => n.Kind == ExplorerNodeKind.Dependency && n.ProjectPath == target && n.Name == "Generator" && n.Id.Contains("|" + Codalus.Projects.Protocol.ReferenceKinds.Analyzer + "|", StringComparison.Ordinal))
            : null;
        ExplorerRowViewModel Row() => explorer.Rows.First(r => r.Id == id);
        string[] Files() => [.. explorer.Rows.Where(r => r.Node.Kind == ExplorerNodeKind.GeneratedFile).Select(r => r.Node.Name)];
        List<string> Errors() => [.. f.Shell.Languages.Diagnostics.For(program).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message)];
        string Describe() => $"files: {string.Join(", ", Files())}; errors: {string.Join(" | ", Errors())}";
    }

    [AvaloniaFact]
    public async Task Every_target_framework_lists_its_analyzers_and_their_files()
    {
        // The reporter's solution (#943): the test project targets net10.0 and net11.0, and only net10.0 had Analyzers.
        await using var f = ShellFixture.Create();
        var folder = f.CopySample("Debugging");
        var target = Path.Combine(folder, "GeneratorTarget", "GeneratorTarget.csproj");
        File.WriteAllText(target, File.ReadAllText(target).Replace("<TargetFramework>net11.0</TargetFramework>", "<TargetFrameworks>net10.0;net11.0</TargetFrameworks>", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(folder, "GeneratorTarget", "Newer.cs"), """
            #if NET11_0_OR_GREATER
            internal sealed class Newer { }
            #endif
            """);
        var solution = Path.Combine(folder, "Generators.slnx");
        File.WriteAllText(solution, """
            <Solution>
              <Project Path="Generator/Generator.csproj" />
              <Project Path="GeneratorTarget/GeneratorTarget.csproj" />
            </Solution>
            """);
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: "ready", Projects: 2 }, seconds: 180);
        var explorer = f.Shell.Explorer;
        var group = $"deps:{target}|net11.0|{Codalus.Projects.Protocol.ReferenceKinds.Analyzer}";

        // Before any build: the other framework's analyzers are read when they are expanded.
        await ShellFixture.PumpUntil(() => explorer.Root is { } root && Find(root, n => n.Id == group) is not null, seconds: 90);
        explorer.Reveal(group);
        Assert.True(Row(group)!.HasChildren);
        explorer.SetExpanded(Row(group)!, true);
        await ShellFixture.PumpUntil(() => Row(group + "|Generator") is { Node.IsWarning: true }, seconds: 90, Describe);

        // Built: its files, which aren't the active framework's.
        Assert.True((await f.Shell.Builds.BuildAsync("Build", null, TestContext.Current.CancellationToken))?.Succeeded, "The build failed.");
        await ShellFixture.PumpUntil(() => Row(group + "|Generator") is { Node.IsWarning: false }, seconds: 90, Describe);
        explorer.SetExpanded(Row(group + "|Generator")!, true);
        await ShellFixture.PumpUntil(() => Files().Count == 1, seconds: 60, Describe);
        await explorer.ActivateAsync(Files()[0]);
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model is { IsReadOnly: true, Name: "Hello.g.cs" }, seconds: 30);
        var eleven = f.Shell.ActiveEditor!.Model;
        Assert.Contains("Newer", eleven.Text.Text, StringComparison.Ordinal);
        Assert.Equal("Hello.g.cs [generated, net11.0]", f.Shell.ActiveEditor.Title);

        var active = $"deps:{target}|net10.0|{Codalus.Projects.Protocol.ReferenceKinds.Analyzer}|Generator";
        explorer.Reveal(active);
        explorer.SetExpanded(Row(active)!, true);
        await ShellFixture.PumpUntil(() => Files().Count == 2, seconds: 60, Describe);
        await explorer.ActivateAsync(Files().First(r => r.Id.StartsWith(active, StringComparison.Ordinal)));
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model is { IsReadOnly: true } model && model != eleven, seconds: 30);
        Assert.DoesNotContain("Newer", f.Shell.ActiveEditor!.Model.Text.Text, StringComparison.Ordinal);
        Assert.Equal("Hello.g.cs [generated, net10.0]", f.Shell.ActiveEditor.Title);

        // An edit reaches the open file of the framework that isn't active too.
        await f.Shell.OpenFileAsync(Path.Combine(folder, "GeneratorTarget", "Program.cs"));
        var code = f.Shell.ActiveEditor!.Model.Text;
        code.Insert(code.TextLength, "\ninternal sealed class Invoice { }\n");
        await ShellFixture.PumpUntil(() => eleven.Text.Text.Contains("Invoice", StringComparison.Ordinal), seconds: 60, () => eleven.Text.Text);

        // Switched to it: the groups change places, and what was expanded stays.
        await f.Shell.SetActiveFrameworkAsync(target, "net11.0");
        await ShellFixture.PumpUntil(() => Row(group)?.Node.OtherFramework is null && Row(group + "|Generator") is not null
                                           && Row($"deps:{target}|net10.0|{Codalus.Projects.Protocol.ReferenceKinds.Analyzer}")?.Node.OtherFramework == "net10.0" && Files().Count == 2, seconds: 90, Describe);

        ExplorerRowViewModel? Row(string id) => explorer.Rows.FirstOrDefault(r => r.Id == id);
        List<ExplorerRowViewModel> Files() => [.. explorer.Rows.Where(r => r.Node.Kind == ExplorerNodeKind.GeneratedFile)];
        string Describe() => string.Join("\n", explorer.Rows.Where(r => r.Id.StartsWith("deps:" + target, StringComparison.Ordinal)).Select(r => $"{r.Id} {r.Node.Name} {r.Node.IsWarning}"));
    }

    private static string? Find(ExplorerNode node, Func<ExplorerNode, bool> match) =>
        match(node) ? node.Id : node.Children.Select(c => Find(c, match)).FirstOrDefault(id => id is not null);
}
