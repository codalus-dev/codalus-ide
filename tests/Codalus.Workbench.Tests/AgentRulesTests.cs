using Codalus.Workbench.Ai.Rules;

namespace Codalus.Workbench.Tests;

/// <summary>M93: the files that hold agents' rules, what's wrong in them, and a first one made from the solution.</summary>
public sealed class AgentRulesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("codalus-rules-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string path, string text = "")
    {
        var full = Path.GetFullPath(Path.Combine(_root, path)); // with Windows' separators, as the product's paths are
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private IReadOnlyList<AgentRulesFile> Find() => AgentRulesFiles.Find(_root, TestContext.Current.CancellationToken);

    /// <summary>The problems of a file, as "kind name @ line:column".</summary>
    private string[] Check(string path, string text)
    {
        Write(path, text);
        var files = Find();
        return [.. AgentRulesCheck.Check(files.Single(f => f.RelativePath == path), text, _root, files).Select(p => $"{p.Kind} {p.Name} @ {p.Line + 1}:{p.Column + 1}")];
    }

    [Fact]
    public void Every_agents_rules_are_found_nested_ones_too_and_nothing_else()
    {
        foreach (var path in new[]
        {
            "AGENTS.md", "CLAUDE.md", "CLAUDE.local.md", "GEMINI.md", ".github/copilot-instructions.md", ".github/instructions/tests.instructions.md",
            ".claude/rules/style.md", ".claude/rules/web/css.md", "src/App/AGENTS.md",
            // Not rules, or not this repository's.
            "README.md", "docs/agents.md", ".github/PULL_REQUEST_TEMPLATE.md", ".github/instructions/notes.md", ".claude/skills/qa/SKILL.md", ".claude/commands/go.md",
            ".claude/worktrees/one/AGENTS.md", "node_modules/x/AGENTS.md", "src/App/bin/AGENTS.md", ".cache/AGENTS.md", "external/lib/.git", "external/lib/AGENTS.md",
        })
        {
            Write(path);
        }

        Assert.Equal(
            ["AGENTS.md", "CLAUDE.local.md", "CLAUDE.md", "GEMINI.md", ".github/copilot-instructions.md", "src/App/AGENTS.md", ".claude/rules/style.md", ".github/instructions/tests.instructions.md", ".claude/rules/web/css.md"],
            Find().Select(f => f.RelativePath).OrderBy(p => p.Count(c => c == '/')).ThenBy(p => AgentRulesFiles.KindOf(_root, Path.Combine(_root, p))).ThenBy(p => p, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(_root, Find().Single(f => f.RelativePath == ".claude/rules/web/css.md").Scope);
    }

    [Fact]
    public void Links_imports_and_paths_that_arent_there_are_problems()
    {
        Write("docs/guide.md");
        Write("src/App/Program.cs");
        Assert.Equal(
            ["Link docs/gone.md#part @ 1:33", "Import @docs/no.md @ 2:22", "Path src/App/Gone.cs @ 3:28", "Link /docs/none.md @ 6:5", "Link no%20such.md @ 6:24"],
            Check("AGENTS.md", """
                See [it](docs/guide.md), [this](docs/gone.md#part), [web](https://contoso.com/x.md) and [below](#rules).
                @docs/guide.md and   @docs/no.md, but not @contoso, me@contoso.com or `@docs/none.md`.
                The app is `src/App`, not `src/App/Gone.cs:12`; `src/App/Program.cs:3` is.
                Not paths: `origin/main`, `text/html`, `src/**/*.cs`, `src/<Name>/X.cs`, `src/App/bin/x.dll`, `and/or`, `src/{a,b}`, `src/App/#part`.
                <!-- [old](docs/old.md) -->
                [r](/docs/none.md) [s](no%20such.md)
                """));
    }

    [Fact]
    public void Commands_that_name_what_isnt_there_are_problems()
    {
        Write("Contoso.slnx");
        Write("eng/build.sh");
        Write("package.json", """{ "scripts": { "build": "x" } }""");
        Assert.Equal(
            ["Command Old.slnx @ 3:14", "Command eng/gone.sh @ 5:6", "Command lint @ 7:9", "Command src/No App/x.csproj @ 8:15", "Command src/App/App.csproj @ 14:37"],
            Check("AGENTS.md", """
                ```bash
                dotnet build Contoso.slnx -o eng/out   # src/none/x.csproj in a comment
                dotnet build Old.slnx
                bash eng/build.sh > eng/log.txt
                bash eng/gone.sh
                npm run build
                npm run lint
                dotnet build "src/No App/x.csproj" -m "eng/a sentence" --data eng/data
                ```
                ```csharp
                var x = "eng/gone.cs";
                ```
                `cd web && npm run anything`
                Start it with `dotnet run --project src/App/App.csproj`.
                """));
    }

    [Fact]
    public void A_claude_file_that_hides_agents_md_says_so_until_it_imports_it()
    {
        Write("AGENTS.md", "# Rules");
        Assert.Equal(["HidesAgents AGENTS.md @ 1:1"], Check("CLAUDE.md", "# Ours\nText"));
        Assert.Empty(Check("CLAUDE.md", "# Ours\n\n@AGENTS.md\n"));
        Assert.Empty(Check("CLAUDE.local.md", "Mine")); // CLAUDE.md, beside it, imports it
        Assert.Empty(Check(".claude/rules/style.md", "Rules are read beside AGENTS.md"));
        Assert.Empty(Check("src/CLAUDE.md", "No AGENTS.md here"));
    }

    [Fact]
    public void Only_the_agents_that_wouldnt_read_agents_md_get_a_pointer()
    {
        Write("AGENTS.md");
        Assert.Empty(AgentRulesPointers.Missing(_root, Find(), usesGemini: false));
        Assert.Equal([new(Path.Combine(_root, "GEMINI.md"), "@AGENTS.md", Creates: true)], AgentRulesPointers.Missing(_root, Find(), usesGemini: true));

        var claude = Write(".claude/CLAUDE.md", "Ours\r\n");
        var gemini = Write("GEMINI.md", "");
        Assert.Equal([new(claude, "@../AGENTS.md", Creates: false), new(gemini, "@AGENTS.md", Creates: false)], AgentRulesPointers.Missing(_root, Find(), usesGemini: false));
        File.WriteAllText(claude, AgentRulesPointers.Add(File.ReadAllText(claude), "@../AGENTS.md"));
        File.WriteAllText(gemini, AgentRulesPointers.Add("", "@AGENTS.md"));
        Assert.Equal("@../AGENTS.md\r\n\r\nOurs\r\n", File.ReadAllText(claude));
        Assert.Empty(AgentRulesPointers.Missing(_root, Find(), usesGemini: true));
    }

    [Fact]
    public void The_first_rules_say_how_the_solution_builds_and_what_its_conventions_are()
    {
        Write("Contoso.slnx");
        Write("README.md");
        Write("global.json", """{ "sdk": { "version": "11.0.101" }, "test": { "runner": "Microsoft.Testing.Platform" } }""");
        Write(".editorconfig", "root = true\n[*]\nindent_style = space\nindent_size = 2\n[*.{cs,vb}]\nindent_size = 4\ncsharp_style_namespace_declarations = file_scoped:warning\n[*.xml]\nindent_size = 8\n");
        Write("Directory.Build.props", "<Project><PropertyGroup><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>");
        Write("Directory.Packages.props", "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup><GlobalPackageReference Include=\"Meziantou.Analyzer\" Version=\"1\" /></ItemGroup></Project>");
        var app = Write("src/My App/My App.csproj");
        var tests = Write("tests/App.Tests/App.Tests.csproj");
        var text = AgentRulesGenerator.Generate(new AgentRulesFacts("Contoso", _root, Path.Combine(_root, "Contoso.slnx"),
        [
            new("My App", app, "a web app", ["net11.0"], Runs: true),
            new("App.Tests", tests, "tests", ["net11.0"], IsTest: true, Runs: true),
        ]).WithFiles());

        Assert.Equal("""
            # Contoso

            A .NET solution with 2 projects (net11.0).
            Read [README.md](README.md) for the background.

            ## Commands

            `global.json` asks for the .NET SDK 11.0.101.

            ```bash
            dotnet build Contoso.slnx
            dotnet test --solution Contoso.slnx                             # every test
            dotnet test --project tests/App.Tests/App.Tests.csproj          # one project's tests
            dotnet run --project "src/My App/My App.csproj"
            dotnet format Contoso.slnx                                      # the style of .editorconfig
            ```

            ## Projects

            - `src/My App`: My App, a web app
            - `tests/App.Tests`: App.Tests, tests

            ## Conventions

            - C# is indented with 4 spaces.
            - Namespaces are file-scoped.
            - Nullable reference types are on in every project.
            - Warnings are errors: the build fails on them.
            - Analyzers check every project: `Meziantou.Analyzer`.
            - Package versions are in `Directory.Packages.props`: a project's `PackageReference` has no `Version`.

            ## Rules

            """.ReplaceLineEndings("\n"), text[..text.IndexOf("<!--", StringComparison.Ordinal)].TrimEnd('\n') + "\n\n".Replace("\n\n", "\n", StringComparison.Ordinal), ignoreAllWhiteSpace: true);
        Assert.Empty(Check("AGENTS.md", text)); // what it says is so
    }

    [Fact]
    public void An_open_folders_only_solution_is_the_one_to_build()
    {
        // QA: a folder with its solution one level down got a file without a command.
        Write("code/Contoso.sln");
        Write("code/Contoso.slnx");
        string Text() => AgentRulesGenerator.Generate(new AgentRulesFacts("folder", _root, null, []).WithFiles());
        Assert.Contains("dotnet build code/Contoso.slnx\n", Text(), StringComparison.Ordinal);
        Write("Other.slnx");
        Assert.DoesNotContain("dotnet build", Text(), StringComparison.Ordinal);
    }

    [Fact]
    public void This_repositorys_own_rules_name_only_what_is_there()
    {
        var root = ContainerToolsTests.RepoRoot;
        var files = AgentRulesFiles.Find(root, TestContext.Current.CancellationToken);
        Assert.Contains(files, f => f.RelativePath == "CLAUDE.md");
        Assert.Empty(files.SelectMany(f => AgentRulesCheck.Check(f, File.ReadAllText(f.Path), root, files).Select(p => $"{f.RelativePath}:{p.Line + 1} {p.Kind} {p.Name}")));
    }

    [Fact]
    public void Nothing_known_still_makes_a_file_to_write_in()
    {
        var text = AgentRulesGenerator.Generate(new AgentRulesFacts("folder", _root, null, []).WithFiles());
        Assert.StartsWith("# folder\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## Commands", text, StringComparison.Ordinal);
        Assert.Contains("## Rules", text, StringComparison.Ordinal);
    }
}
