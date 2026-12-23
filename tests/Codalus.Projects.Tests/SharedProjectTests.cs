using Codalus.Projects.Protocol;
using Codalus.Workbench.Build;
using Codalus.Workbench.Output;
using Codalus.Workbench.Projects;

namespace Codalus.Projects.Tests;

/// <summary>
/// Shared projects (<c>.shproj</c> with <c>.projitems</c>): samples/SharedProjects has one whose targets only the
/// classic IDE has. It loads from its XML with the items of its <c>.projitems</c>, gets no design-time build, and the
/// solution's restore and build leave it out; its files compile into the project that imports them.
/// </summary>
public sealed class SharedProjectTests : IAsyncLifetime
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromMinutes(5);
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-shproj-" + Guid.NewGuid().ToString("N"));
    private readonly OutputService _output = new();
    private SolutionService _solutions = null!;

    private static CancellationToken Timeout() =>
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken, new CancellationTokenSource(s_timeout).Token).Token;

    private string Fixture => Path.Combine(_root, "SharedProjects");

    private string Shared => Path.Combine(Fixture, "Shared");

    private string SharedProject => Path.Combine(Shared, "Shared.shproj");

    private string ItemsFile => Path.Combine(Shared, "Shared.projitems");

    private string App => Path.Combine(Fixture, "App", "App.csproj");

    public async ValueTask InitializeAsync()
    {
        var source = Path.Combine(BuildHostIntegrationTests.RepoRoot, "samples", "SharedProjects");
        Directory.CreateDirectory(Path.Combine(Fixture, "App"));
        Directory.CreateDirectory(Path.Combine(Shared, "Models"));
        foreach (var file in new[] { "SharedProjects.slnx", Path.Combine("App", "App.csproj"), Path.Combine("App", "Program.cs"), Path.Combine("Shared", "Shared.shproj"), Path.Combine("Shared", "Shared.projitems"), Path.Combine("Shared", "Greeter.cs"), Path.Combine("Shared", "notes.txt"), Path.Combine("Shared", "Unlisted.cs"), Path.Combine("Shared", "Models", "Person.cs") })
        {
            File.Copy(Path.Combine(source, file), Path.Combine(Fixture, file));
        }

        File.WriteAllText(Path.Combine(_root, "Directory.Build.props"), "<Project />");
        Codalus.Tests.FixtureSdk.Pin(_root);
        File.WriteAllText(Path.Combine(_root, "Directory.Packages.props"), "<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>");

        // The build host gets a template hive of its own (dotnet new's settings folder), in its environment only.
        _solutions = new SolutionService(() => BuildHostIntegrationTests.HostAssemblyPath, hostEnvironment: async (path, cancellationToken) =>
            new Dictionary<string, string>(await BuildHostRuntime.EnvironmentAsync(path, cancellationToken) ?? new Dictionary<string, string>()) { ["CODALUS_TEMPLATE_HIVE"] = Path.Combine(_root, "hive") });
        await _solutions.OpenAsync(Path.Combine(Fixture, "SharedProjects.slnx"), trusted: true, restore: true, Timeout());
        var deadline = DateTime.UtcNow + s_timeout;
        while (!(_solutions.Progress is { Completed: true } && _solutions.Projects.Count == 2))
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out evaluating.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _solutions.DisposeAsync();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task A_shproj_loads_the_items_of_its_projitems_and_the_solution_builds_without_it()
    {
        var shared = _solutions.Projects[SharedProject];
        Assert.True(shared.IsSharedProject);
        Assert.Equal(ProjectStates.Loaded, shared.State);
        Assert.Null(shared.Error);
        Assert.Empty(shared.TargetFrameworks);
        Assert.Contains(shared.Items, i => i.Kind == "Compile" && i.Path == Path.Combine(Shared, "Greeter.cs") && i.Link is null);
        Assert.Contains(shared.Items, i => i.Kind == "Compile" && i.Path == Path.Combine(Shared, "Models", "Person.cs"));
        Assert.Contains(shared.Items, i => i.Kind == "None" && i.Path == Path.Combine(Shared, "notes.txt"));
        Assert.DoesNotContain(shared.Items, i => i.Path == Path.Combine(Shared, "Unlisted.cs"));

        var app = _solutions.Projects[App];
        Assert.Equal(ProjectStates.Loaded, app.State);
        Assert.False(app.IsSharedProject);

        // Only the app gets a design-time build, and the shared files are its compiler's.
        var deadline = DateTime.UtcNow + s_timeout;
        while (_solutions.CompilerInputs.Count == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the design-time build.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        var inputs = Assert.Single(_solutions.CompilerInputs.Values);
        Assert.Equal(App, inputs.Path);
        Assert.Contains(inputs.Arguments, a => a.EndsWith("Greeter.cs", StringComparison.Ordinal));

        var builds = new BuildService(_solutions, _output);
        var result = await builds.BuildAsync(BuildTargets.Build, null, Timeout());
        Assert.True(result.Succeeded, builds.Channel.GetText());
        Assert.True(File.Exists(Path.Combine(Fixture, "App", "bin", "Debug", "net10.0", "App.dll")), builds.Channel.GetText());
        Assert.DoesNotContain("CodeSharing", builds.Channel.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task File_operations_keep_the_projitems_in_step_and_the_importing_project_follows()
    {
        var items = new ProjectItemService(_solutions);
        string ItemsXml() => File.ReadAllText(ItemsFile);

        // A new file is listed, as the classic IDE lists it, and the app that imports the items compiles it.
        var added = Path.Combine(Shared, "Models", "Address.cs");
        var created = await _solutions.CreateFileAsync(added, "namespace Shared.Models;\n\npublic sealed record Address(string City);\n", Timeout());
        Assert.Contains(ItemsFile, created.UpdatedFiles);
        Assert.Contains("""<Compile Include="$(MSBuildThisFileDirectory)Models\Address.cs" />""", ItemsXml(), StringComparison.Ordinal);
        await Until(() => Has(SharedProject, "Compile", added) && Has(App, "Compile", added));

        // A file that isn't code is a None item.
        var text = Path.Combine(Shared, "todo.txt");
        await _solutions.CreateFileAsync(text, "later", Timeout());
        Assert.Contains("""<None Include="$(MSBuildThisFileDirectory)todo.txt" />""", ItemsXml(), StringComparison.Ordinal);

        // A rename rewrites the item and keeps what the file writes before every path.
        var renamed = Path.Combine(Shared, "Models", "PostalAddress.cs");
        var rename = await _solutions.RenameAsync(added, renamed, Timeout());
        Assert.Contains(ItemsFile, rename.UpdatedFiles);
        Assert.Contains("""<Compile Include="$(MSBuildThisFileDirectory)Models\PostalAddress.cs" />""", ItemsXml(), StringComparison.Ordinal);
        Assert.DoesNotContain("Models\\Address.cs", ItemsXml(), StringComparison.Ordinal);
        await Until(() => Has(SharedProject, "Compile", renamed) && !Has(SharedProject, "Compile", added) && Has(App, "Compile", renamed));

        // A folder's rename rewrites the items under it.
        var folder = Path.Combine(Shared, "Domain");
        await _solutions.RenameAsync(Path.Combine(Shared, "Models"), folder, Timeout());
        Assert.Contains("""<Compile Include="$(MSBuildThisFileDirectory)Domain\Person.cs" />""", ItemsXml(), StringComparison.Ordinal);
        Assert.DoesNotContain("Models\\", ItemsXml(), StringComparison.Ordinal);
        await Until(() => Has(SharedProject, "Compile", Path.Combine(folder, "Person.cs")));

        // Exclude From Project takes the item away and leaves the file; Include In Project lists it again.
        var unlisted = Path.Combine(Shared, "Unlisted.cs");
        var include = await items.IncludeAsync(SharedProject, [unlisted], Timeout());
        Assert.True(include.Changed);
        Assert.Equal([ItemsFile], include.UpdatedFiles);
        Assert.Contains("""<Compile Include="$(MSBuildThisFileDirectory)Unlisted.cs" />""", ItemsXml(), StringComparison.Ordinal);
        await Until(() => Has(SharedProject, "Compile", unlisted));
        Assert.True((await items.ExcludeAsync(SharedProject, [unlisted], Timeout())).Changed);
        Assert.DoesNotContain("Unlisted.cs", ItemsXml(), StringComparison.Ordinal);
        Assert.True(File.Exists(unlisted));
        await Until(() => !Has(SharedProject, "Compile", unlisted) && !Has(App, "Compile", unlisted));

        // The Properties window: the build action and metadata are the items file's.
        var notes = Path.Combine(Shared, "notes.txt");
        var described = await items.GetAsync(SharedProject, notes, Timeout());
        Assert.Equal("None", described.ItemType);
        Assert.False(described.IsLinked);
        Assert.Contains("Content", described.ItemTypes);
        await items.SetAsync(SharedProject, notes, "Content", new Dictionary<string, string?> { ["CopyToOutputDirectory"] = "PreserveNewest" }, Timeout());
        Assert.Contains("""<Content Include="$(MSBuildThisFileDirectory)notes.txt">""", ItemsXml(), StringComparison.Ordinal);
        Assert.Contains("<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>", ItemsXml(), StringComparison.Ordinal);
        Assert.DoesNotContain("""<None Include="$(MSBuildThisFileDirectory)notes.txt" />""", ItemsXml(), StringComparison.Ordinal);
        described = await items.GetAsync(SharedProject, notes, Timeout());
        Assert.Equal("Content", described.ItemType);
        Assert.Contains(described.Metadata, m => m is { Name: "CopyToOutputDirectory", Value: "PreserveNewest", ProjectValue: "PreserveNewest" });
        await Until(() => Has(SharedProject, "Content", notes));

        // A delete takes the item away.
        var delete = await _solutions.DeleteAsync([text], Timeout());
        Assert.Contains(ItemsFile, delete.UpdatedFiles);
        Assert.DoesNotContain("todo.txt", ItemsXml(), StringComparison.Ordinal);

        // A new, empty folder is a Folder item, which goes when a file arrives in it.
        var empty = Path.Combine(Shared, "Services");
        await _solutions.CreateFolderAsync(empty, Timeout());
        Assert.Contains("""<Folder Include="$(MSBuildThisFileDirectory)Services\" />""", ItemsXml(), StringComparison.Ordinal);
        await Until(() => Has(SharedProject, "Folder", empty));
        await _solutions.CreateFileAsync(Path.Combine(empty, "Clock.cs"), "namespace Shared.Services;\n\npublic static class Clock;\n", Timeout());
        Assert.DoesNotContain("<Folder ", ItemsXml(), StringComparison.Ordinal);
        Assert.Contains("""<Compile Include="$(MSBuildThisFileDirectory)Services\Clock.cs" />""", ItemsXml(), StringComparison.Ordinal);

        // A file moved in from the app is listed; one moved out to the app is taken off the list (the app's globs have it).
        var helper = Path.Combine(Fixture, "App", "Helper.cs");
        await _solutions.CreateFileAsync(helper, "namespace App;\n\npublic static class Helper;\n", Timeout());
        var movedIn = await _solutions.MoveAsync([helper], Shared, copy: false, Timeout());
        Assert.Contains(ItemsFile, movedIn.UpdatedFiles);
        Assert.Contains("""<Compile Include="$(MSBuildThisFileDirectory)Helper.cs" />""", ItemsXml(), StringComparison.Ordinal);
        var movedOut = await _solutions.MoveAsync([Path.Combine(Shared, "Helper.cs")], Path.Combine(Fixture, "App"), copy: false, Timeout());
        Assert.Contains(ItemsFile, movedOut.UpdatedFiles);
        Assert.DoesNotContain("Helper.cs", ItemsXml(), StringComparison.Ordinal);
        Assert.DoesNotContain("Helper.cs", File.ReadAllText(App), StringComparison.Ordinal);
        await Until(() => Has(App, "Compile", helper) && !Has(SharedProject, "Compile", Path.Combine(Shared, "Helper.cs")));

        // The shared project's own files stay out of its items, and the app still builds with what was edited.
        Assert.DoesNotContain(".shproj", ItemsXml(), StringComparison.Ordinal);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", ItemsXml().TrimStart('\uFEFF'), StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(Fixture, "App", "Program.cs"), "using Shared;\nusing Shared.Domain;\n\nConsole.WriteLine(Greeter.Greet(new Person(new PostalAddress(\"Graz\").City)));\n");
        File.WriteAllText(Path.Combine(Shared, "Greeter.cs"), File.ReadAllText(Path.Combine(Shared, "Greeter.cs")).Replace("Shared.Models", "Shared.Domain", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(folder, "PostalAddress.cs"), "namespace Shared.Domain;\n\npublic sealed record PostalAddress(string City);\n");
        File.WriteAllText(Path.Combine(folder, "Person.cs"), "namespace Shared.Domain;\n\npublic sealed record Person(string Name);\n");
        var builds = new BuildService(_solutions, _output);
        var result = await builds.BuildAsync(BuildTargets.Build, null, Timeout());
        Assert.True(result.Succeeded, builds.Channel.GetText());
    }

    [Fact]
    public async Task A_dotnet_new_item_template_lists_its_file_and_the_root_namespace_is_the_projitems()
    {
        // Add New Item asks for the root namespace: a shared project's is its .projitems file's Import_RootNamespace.
        var management = new ProjectManagementService(_solutions);
        var properties = await management.GetPropertiesAsync(SharedProject, ["RootNamespace", "UseWPF"], null, Timeout());
        Assert.Equal(SharedProject, properties.Project);
        Assert.Equal("Shared", properties.Properties.Single(p => p.Name == "RootNamespace").Value);
        Assert.Equal(string.Empty, properties.Properties.Single(p => p.Name == "UseWPF").Value);

        // dotnet new can't evaluate the shared project: the app that imports its files stands in, and the new file is listed.
        var items = new ProjectItemService(_solutions);
        var models = Path.Combine(Shared, "Models");
        var result = await items.InstantiateAsync(new InstantiateTemplateParams("class", "Invoice", models, SharedProject), Timeout());
        Assert.Equal([Path.Combine(models, "Invoice.cs")], result.CreatedPaths);
        Assert.Contains("class Invoice", File.ReadAllText(result.CreatedPaths[0]), StringComparison.Ordinal);
        Assert.Contains("""<Compile Include="$(MSBuildThisFileDirectory)Models\Invoice.cs" />""", File.ReadAllText(ItemsFile), StringComparison.Ordinal);
        await Until(() => Has(SharedProject, "Compile", result.CreatedPaths[0]) && Has(App, "Compile", result.CreatedPaths[0]));
    }

    [Fact]
    public async Task Renaming_the_shared_folder_or_its_projitems_takes_the_imports_along()
    {
        // The .projitems renamed: the .shproj and the app import it by its new name.
        var renamedItems = Path.Combine(Shared, "Common.projitems");
        var rename = await _solutions.RenameAsync(ItemsFile, renamedItems, Timeout());
        Assert.Contains(App, rename.UpdatedFiles);
        Assert.Contains(SharedProject, rename.UpdatedFiles);
        Assert.Contains("""<Import Project="Common.projitems" Label="Shared" />""", File.ReadAllText(SharedProject), StringComparison.Ordinal);
        Assert.Contains("""<Import Project="..\Shared\Common.projitems" Label="Shared" />""", File.ReadAllText(App), StringComparison.Ordinal);

        // Its folder renamed: the app imports it from there, and still compiles the shared files.
        var common = Path.Combine(Fixture, "Common");
        var move = await _solutions.RenameAsync(Shared, common, Timeout());
        Assert.Contains(App, move.UpdatedFiles);
        Assert.Contains("""<Import Project="..\Common\Common.projitems" Label="Shared" />""", File.ReadAllText(App), StringComparison.Ordinal);
        Assert.Contains("""<Import Project="Common.projitems" Label="Shared" />""", File.ReadAllText(Path.Combine(common, "Shared.shproj")), StringComparison.Ordinal);
        await Until(() => _solutions.Projects.TryGetValue(App, out var app) && app.State == ProjectStates.Loaded && Has(App, "Compile", Path.Combine(common, "Greeter.cs")));
    }

    [Fact]
    public async Task A_projitems_path_without_MSBuildThisFileDirectory_is_the_importing_projects_and_left_alone()
    {
        // MSBuild reads a relative path in an imported file from the importing project's folder: App/Util.cs, not
        // Shared/Util.cs, whatever is in the shared folder. The shared project doesn't list it as its own.
        var appUtil = Path.Combine(Fixture, "App", "Util.cs");
        var sharedUtil = Path.Combine(Shared, "Util.cs");
        File.WriteAllText(appUtil, "namespace App;\n\ninternal static class Util;\n");
        File.WriteAllText(sharedUtil, "// The shared folder's, which no item names.\n");
        // (marker.txt, written as the classic IDE writes items, says the shared project has read the file again.)
        var marker = Path.Combine(Shared, "marker.txt");
        File.WriteAllText(marker, "marker");
        File.WriteAllText(ItemsFile, File.ReadAllText(ItemsFile).Replace(
            "</Project>", "  <ItemGroup>\n    <Compile Include=\"Util.cs\" />\n    <None Include=\"$(MSBuildThisFileDirectory)marker.txt\" />\n  </ItemGroup>\n</Project>", StringComparison.Ordinal));
        await Until(() => Has(App, "Compile", appUtil) && Has(SharedProject, "None", marker));
        Assert.DoesNotContain(_solutions.Projects[SharedProject].Items, i => i.Path == sharedUtil || i.Path == appUtil);

        // Deleting or renaming the shared folder's Util.cs leaves the item, which names the app's file.
        var renamed = Path.Combine(Shared, "Tools.cs");
        await _solutions.RenameAsync(sharedUtil, renamed, Timeout());
        await _solutions.DeleteAsync([renamed], Timeout());
        Assert.Contains("""<Compile Include="Util.cs" />""", File.ReadAllText(ItemsFile), StringComparison.Ordinal);
        Assert.DoesNotContain("Tools.cs", File.ReadAllText(ItemsFile), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dotnet_new_template_on_a_shared_project_no_project_imports_says_why_and_writes_nothing()
    {
        // The app stops importing the shared project's files.
        var greeter = Path.Combine(Shared, "Greeter.cs");
        File.WriteAllText(App, File.ReadAllText(App).Replace("""  <Import Project="..\Shared\Shared.projitems" Label="Shared" />""", string.Empty, StringComparison.Ordinal));
        await Until(() => _solutions.Projects.TryGetValue(App, out var app) && app.State == ProjectStates.Loaded && !Has(App, "Compile", greeter));

        var models = Path.Combine(Shared, "Models");
        var before = Directory.GetFiles(Shared, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        var items = new ProjectItemService(_solutions);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => items.InstantiateAsync(new InstantiateTemplateParams("class", "Invoice", models, SharedProject), Timeout()));
        Assert.Contains("No project imports Shared.shproj yet", error.Message, StringComparison.Ordinal);
        Assert.Contains("Shared.projitems", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, Directory.GetFiles(Shared, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("Invoice", File.ReadAllText(ItemsFile), StringComparison.Ordinal);
    }

    private bool Has(string project, string kind, string path) =>
        _solutions.Projects.TryGetValue(project, out var info) && info.Items.Any(i => i.Kind == kind && i.Path == path);

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + s_timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the projects to be evaluated again.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
