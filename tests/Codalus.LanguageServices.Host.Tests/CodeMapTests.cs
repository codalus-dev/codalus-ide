using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// <c>codalus/codeMap</c> (M78a) on a solution of two C# projects and a Visual Basic one: the solution's assemblies and
/// references, expanding assemblies, namespaces and types with the links rolled up into each child, the symbols at
/// positions, each relation, and ids that resolve again.
/// </summary>
public sealed class CodeMapTests
{
    private const string Core = """
        namespace App.Core.Models
        {
            public class Customer
            {
                private int _visits;

                public string Name { get; set; } = "";

                public void Save(int id)
                {
                    _visits++;
                    Validate();
                }

                private void Validate()
                {
                }

                public class Address
                {
                    public string City = "";
                }
            }
        }

        namespace App.Core.Data
        {
            using App.Core.Models;

            public interface ICustomerStore
            {
                Customer Find(int id);

                void Add(Customer customer);
            }
        }
        """;

    private const string Web = """
        using System;
        using App.Core.Data;
        using App.Core.Models;

        namespace App.Web
        {
            public class CustomerController
            {
                private readonly ICustomerStore _store;

                public CustomerController(ICustomerStore store)
                {
                    _store = store;
                }

                public void Save(int id)
                {
                    var customer = _store.Find(id);
                    customer.Save(id);
                    customer.Save(id + 1);
                    Console.WriteLine(customer.Name);
                }
            }

            public class MemoryStore : ICustomerStore
            {
                public Customer Find(int id) => new Customer();

                public void Add(Customer customer)
                {
                }
            }

            public class SpecialStore : MemoryStore
            {
            }
        }
        """;

    private const string Legacy = """
        Imports App.Core.Models

        Namespace Legacy
            Public Class Importer
                Public Sub Run()
                    Dim c As New Customer()
                    c.Save(1)
                End Sub
            End Class
        End Namespace
        """;

    private static readonly string s_folder = Path.Combine(Path.GetTempPath(), "codalus-codemap");
    private static readonly string s_core = Path.Combine(s_folder, "App.Core", "Customer.cs");
    private static readonly string s_web = Path.Combine(s_folder, "App.Web", "CustomerController.cs");
    private static readonly string s_legacy = Path.Combine(s_folder, "App.Legacy", "Importer.vb");

    private const string CustomerId = "App.Core|T:App.Core.Models.Customer";
    private const string SaveId = "App.Core|M:App.Core.Models.Customer.Save(System.Int32)";
    private const string StoreId = "App.Core|T:App.Core.Data.ICustomerStore";
    private const string ControllerId = "App.Web|T:App.Web.CustomerController";
    private const string ControllerSaveId = "App.Web|M:App.Web.CustomerController.Save(System.Int32)";
    private const string MemoryStoreId = "App.Web|T:App.Web.MemoryStore";
    private const string SpecialStoreId = "App.Web|T:App.Web.SpecialStore";

    private static Solution Solution(AdhocWorkspace workspace)
    {
        var framework = WorkspaceManager.FrameworkReferences(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
        var core = ProjectId.CreateNewId("App.Core");
        var web = ProjectId.CreateNewId("App.Web");
        var legacy = ProjectId.CreateNewId("App.Legacy");
        return workspace.CurrentSolution
            .AddProject(ProjectInfo.Create(core, VersionStamp.Default, "App.Core", "App.Core", LanguageNames.CSharp, filePath: Path.Combine(s_folder, "App.Core", "App.Core.csproj"),
                metadataReferences: framework, compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)))
            .AddDocument(DocumentId.CreateNewId(core), "Customer.cs", SourceText.From(Core), filePath: s_core)
            .AddProject(ProjectInfo.Create(web, VersionStamp.Default, "App.Web", "App.Web", LanguageNames.CSharp, filePath: Path.Combine(s_folder, "App.Web", "App.Web.csproj"),
                metadataReferences: framework, projectReferences: [new ProjectReference(core)],
                compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)))
            .AddDocument(DocumentId.CreateNewId(web), "CustomerController.cs", SourceText.From(Web), filePath: s_web)
            .AddProject(ProjectInfo.Create(legacy, VersionStamp.Default, "App.Legacy", "App.Legacy", LanguageNames.VisualBasic, filePath: Path.Combine(s_folder, "App.Legacy", "App.Legacy.vbproj"),
                metadataReferences: framework, projectReferences: [new ProjectReference(core)],
                compilationOptions: new Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary)))
            .AddDocument(DocumentId.CreateNewId(legacy), "Importer.vb", SourceText.From(Legacy), filePath: s_legacy);
    }

    private static async Task<CodeMapResult> MapAsync(CodeMapParams p)
    {
        using var workspace = new AdhocWorkspace();
        return await CodeMapFeature.MapAsync(Solution(workspace), p, TestContext.Current.CancellationToken);
    }

    private static Task<CodeMapResult> ExpandAsync(string id) => MapAsync(new CodeMapParams(CodeMapParams.Expand, id, null, null));

    private static Task<CodeMapResult> RelatedAsync(string id, string relation) => MapAsync(new CodeMapParams(CodeMapParams.Related, id, null, relation));

    private static CodeMapLink Link(CodeMapResult result, string source, string target, string category) =>
        Assert.Single(result.Links, l => l.Source == source && l.Target == target && l.Category == category);

    private static CodeMapNode Node(CodeMapResult result, string id) => Assert.Single(result.Nodes, n => n.Id == id);

    /// <summary>A position (0-based) at the first <paramref name="marker"/> in <paramref name="code"/>, plus an offset into it.</summary>
    private static Position At(string code, string marker, int offset = 0)
    {
        var index = code.IndexOf(marker, StringComparison.Ordinal) + offset;
        var before = code[..index].ReplaceLineEndings("\n");
        var line = before.Count(c => c == '\n');
        return new Position(line, before.Length - (before.LastIndexOf('\n') + 1));
    }

    /// <summary>Every link's target is the last of its path, and every node's parent is a node of the result.</summary>
    private static void AssertConsistent(CodeMapResult result)
    {
        Assert.All(result.Links, l => Assert.Equal(l.Target, l.TargetPath[^1]));
        Assert.All(result.Links, l => Assert.True(l.Count > 0));
        Assert.Equal(result.Nodes.Length, result.Nodes.Select(n => n.Id).Distinct().Count());
    }

    [Fact]
    public async Task The_solution_has_its_assemblies_their_references_and_the_external_assemblies_they_use()
    {
        var result = await MapAsync(new CodeMapParams(CodeMapParams.Solution, null, null, null));
        AssertConsistent(result);

        foreach (var name in new[] { "App.Core", "App.Web", "App.Legacy" })
        {
            var node = Node(result, name);
            Assert.Equal(("Assembly", false, true, (string?)null), (node.Category, node.External, node.HasChildren, node.Parent));
            Assert.EndsWith(name + (name == "App.Legacy" ? ".vbproj" : ".csproj"), DocumentUris.ToPath(node.Uri!), StringComparison.Ordinal);
        }

        Assert.Equal(["App.Core"], Link(result, "App.Web", "App.Core", "References").TargetPath);
        Link(result, "App.Legacy", "App.Core", "References");
        Assert.DoesNotContain(result.Links, l => l.Source == "App.Core" && l.Target.StartsWith("App.", StringComparison.Ordinal));

        // Console.WriteLine: App.Web uses System.Console, an external assembly; nobody uses System.Xml.
        var console = Node(result, "System.Console");
        Assert.Equal(("Assembly", true, false), (console.Category, console.External, console.HasChildren));
        Assert.Equal(["System.Console"], Link(result, "App.Web", "System.Console", "References").TargetPath);
        Assert.DoesNotContain(result.Links, l => l.Source == "App.Core" && l.Target == "System.Console");
        Assert.DoesNotContain(result.Nodes, n => n.Id == "System.Xml");
        Assert.Contains(result.Links, l => l.Source == "App.Core" && result.Nodes.Single(n => n.Id == l.Target).External);
    }

    [Fact]
    public async Task An_assembly_expands_to_its_namespaces_with_the_links_between_them()
    {
        var result = await ExpandAsync("App.Core");
        AssertConsistent(result);
        Assert.Equal(["App.Core|N:App.Core.Data", "App.Core|N:App.Core.Models"], result.Nodes.Select(n => n.Id));
        var models = Node(result, "App.Core|N:App.Core.Models");
        Assert.Equal(("App.Core.Models", "Namespace", "App.Core", true, false), (models.Label, models.Category, models.Parent, models.HasChildren, models.External));

        // ICustomerStore's Find returns a Customer and Add takes one: two uses, to the type, with its whole path.
        var uses = Link(result, "App.Core|N:App.Core.Data", CustomerId, "References");
        Assert.Equal(["App.Core", "App.Core|N:App.Core.Models", CustomerId], uses.TargetPath);
        Assert.Equal(2, uses.Count);

        // Within a namespace nothing is a link of it; outside the solution, a link goes to the assembly.
        Assert.DoesNotContain(result.Links, l => l.Source == "App.Core|N:App.Core.Models" && l.Target.StartsWith("App.Core|", StringComparison.Ordinal));
        Assert.Contains(result.Links, l => l.Source == "App.Core|N:App.Core.Models" && l.TargetPath is [var external] && external == l.Target && !external.Contains('|', StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_namespace_expands_to_its_types_with_calls_implements_inherits_and_references()
    {
        var result = await ExpandAsync("App.Web|N:App.Web");
        AssertConsistent(result);
        Assert.Equal([ControllerId, MemoryStoreId, SpecialStoreId], result.Nodes.Select(n => n.Id));
        var controller = Node(result, ControllerId);
        Assert.Equal(("CustomerController", "Class", "App.Web|N:App.Web", true, "Public"), (controller.Label, controller.Category, controller.Parent, controller.HasChildren, controller.Accessibility));
        Assert.Equal(DocumentUris.FromPath(s_web), controller.Uri);
        Assert.Equal(At(Web, "CustomerController").Line, controller.Range!.Start.Line);

        // Customer.Save called twice, ICustomerStore.Find once, the store's type used by the field and the constructor.
        var save = Link(result, ControllerId, SaveId, "Calls");
        Assert.Equal(["App.Core", "App.Core|N:App.Core.Models", CustomerId, SaveId], save.TargetPath);
        Assert.Equal(2, save.Count);
        Assert.Equal(1, Link(result, ControllerId, "App.Core|M:App.Core.Data.ICustomerStore.Find(System.Int32)", "Calls").Count);
        Assert.Equal(2, Link(result, ControllerId, StoreId, "References").Count);

        // A property's getter is a reference to the property; Console is its assembly's.
        Assert.Equal(1, Link(result, ControllerId, "App.Core|P:App.Core.Models.Customer.Name", "References").Count);
        Assert.Equal(["System.Console"], Link(result, ControllerId, "System.Console", "Calls").TargetPath);
        Assert.DoesNotContain(result.Links, l => l.Source == ControllerId && l.Target.StartsWith("App.Core|M:App.Core.Models.Customer.get_", StringComparison.Ordinal));

        // The base lists, and a compiler's default constructor rolled up into its type.
        Assert.Equal(1, Link(result, MemoryStoreId, StoreId, "Implements").Count);
        Link(result, SpecialStoreId, MemoryStoreId, "InheritsFrom");
        Link(result, MemoryStoreId, CustomerId, "Calls");
        Assert.DoesNotContain(result.Links, l => l.Source == SpecialStoreId && l.Target == StoreId);
    }

    [Fact]
    public async Task A_type_expands_to_its_nested_types_and_members_and_their_ids_expand_again()
    {
        var result = await ExpandAsync(CustomerId);
        AssertConsistent(result);
        Assert.Equal(
            ["App.Core|T:App.Core.Models.Customer.Address", "App.Core|F:App.Core.Models.Customer._visits", "App.Core|P:App.Core.Models.Customer.Name",
             SaveId, "App.Core|M:App.Core.Models.Customer.Validate"],
            result.Nodes.Select(n => n.Id));
        Assert.Equal(["Address", "_visits", "Name", "Save(int)", "Validate()"], result.Nodes.Select(n => n.Label));
        Assert.Equal(["Class", "Field", "Property", "Method", "Method"], result.Nodes.Select(n => n.Category));
        Assert.All(result.Nodes, n => Assert.Equal(CustomerId, n.Parent));
        Assert.Equal(("Private", false), (Node(result, "App.Core|M:App.Core.Models.Customer.Validate").Accessibility, Node(result, SaveId).HasChildren));
        Assert.Equal(At(Core, "public void Save").Line, Node(result, SaveId).Range!.Start.Line);

        // Siblings' links: Save calls Validate and uses the field.
        Link(result, SaveId, "App.Core|M:App.Core.Models.Customer.Validate", "Calls");
        Link(result, SaveId, "App.Core|F:App.Core.Models.Customer._visits", "References");

        // The nested type's id from this result expands again; a member, an external assembly or nonsense expand to nothing.
        var address = await ExpandAsync(result.Nodes[0].Id);
        Assert.Equal(["App.Core|F:App.Core.Models.Customer.Address.City"], address.Nodes.Select(n => n.Id));
        Assert.Empty((await ExpandAsync(SaveId)).Nodes);
        Assert.Empty((await ExpandAsync("System.Console")).Nodes);
        Assert.Empty((await ExpandAsync("Nowhere|T:Nothing")).Nodes);
        Assert.Empty((await ExpandAsync("App.Core|T:App.Core.Missing")).Nodes);
    }

    [Fact]
    public async Task Visual_Basic_code_has_the_same_nodes_and_links()
    {
        var ns = await ExpandAsync("App.Legacy");
        Assert.Equal(["App.Legacy|N:Legacy"], ns.Nodes.Select(n => n.Id));

        var types = await ExpandAsync("App.Legacy|N:Legacy");
        AssertConsistent(types);
        var importer = Node(types, "App.Legacy|T:Legacy.Importer");
        Assert.Equal(("Importer", "Class", DocumentUris.FromPath(s_legacy)), (importer.Label, importer.Category, importer.Uri));

        // The C# project's symbols reach Visual Basic as metadata: the same ids, in App.Core.
        Assert.Equal(["App.Core", "App.Core|N:App.Core.Models", CustomerId, SaveId], Link(types, "App.Legacy|T:Legacy.Importer", SaveId, "Calls").TargetPath);
        Link(types, "App.Legacy|T:Legacy.Importer", CustomerId, "Calls");

        var members = await ExpandAsync("App.Legacy|T:Legacy.Importer");
        var run = Assert.Single(members.Nodes);
        Assert.Equal(("App.Legacy|M:Legacy.Importer.Run", "Run()", "Method"), (run.Id, run.Label, run.Category));
        Link(members, run.Id, SaveId, "Calls");
    }

    [Fact]
    public async Task Symbols_at_positions_come_with_their_ancestors_and_their_links()
    {
        // The caret on a call: the called method, nested in its assembly, namespace and type.
        var call = await MapAsync(new CodeMapParams(CodeMapParams.SymbolsRequest, null, [new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(s_web)), At(Web, "customer.Save(id);", "customer.".Length + 1))], null));
        AssertConsistent(call);
        Assert.Equal(["App.Core", "App.Core|N:App.Core.Models", CustomerId, SaveId], call.Nodes.Select(n => n.Id));
        Assert.Equal(["App.Core", "App.Core|N:App.Core.Models", CustomerId], call.Nodes.Skip(1).Select(n => n.Parent));
        Link(call, SaveId, "App.Core|M:App.Core.Models.Customer.Validate", "Calls");

        // The caret in a method's body, between its statements: the method.
        var body = await MapAsync(new CodeMapParams(CodeMapParams.SymbolsRequest, null, [new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(s_web)), At(Web, "    customer.Save(id + 1);"))], null));
        Assert.Equal(ControllerSaveId, body.Nodes[^1].Id);
        Assert.Equal(2, Link(body, ControllerSaveId, SaveId, "Calls").Count);

        // A file (0,0): its types; a Visual Basic file's too.
        var file = await MapAsync(new CodeMapParams(CodeMapParams.SymbolsRequest, null,
            [new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(s_web)), new Position(0, 0)), new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(s_legacy)), new Position(0, 0))], null));
        AssertConsistent(file);
        Assert.Equal(["App.Web", "App.Web|N:App.Web", ControllerId, MemoryStoreId, SpecialStoreId, "App.Legacy", "App.Legacy|N:Legacy", "App.Legacy|T:Legacy.Importer"], file.Nodes.Select(n => n.Id));
        Link(file, SpecialStoreId, MemoryStoreId, "InheritsFrom");

        // An unknown file is nothing.
        Assert.Empty((await MapAsync(new CodeMapParams(CodeMapParams.SymbolsRequest, null, [new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(Path.Combine(s_folder, "None.cs"))), new Position(0, 0))], null))).Nodes);
    }

    [Fact]
    public async Task Related_calls_and_callers()
    {
        var calls = await RelatedAsync(ControllerSaveId, CodeMapParams.Calls);
        AssertConsistent(calls);
        Assert.Equal(2, Link(calls, ControllerSaveId, SaveId, "Calls").Count);
        Node(calls, SaveId);
        Node(calls, CustomerId);

        // Outside the solution, down to the type: Console in its namespace in its assembly.
        var console = Node(calls, "System.Console|T:System.Console");
        Assert.Equal(("Console", true, false, "System.Console|N:System"), (console.Label, console.External, console.HasChildren, console.Parent));
        Assert.True(Node(calls, "System.Console|N:System").External);
        Assert.Equal(["System.Console", "System.Console|N:System", "System.Console|T:System.Console"], Link(calls, ControllerSaveId, "System.Console|T:System.Console", "Calls").TargetPath);
        Assert.DoesNotContain(calls.Links, l => l.Category != "Calls");

        var callers = await RelatedAsync(SaveId, CodeMapParams.Callers);
        AssertConsistent(callers);
        Assert.Equal(2, Link(callers, ControllerSaveId, SaveId, "Calls").Count);
        Link(callers, "App.Legacy|M:Legacy.Importer.Run", SaveId, "Calls");
        Assert.Equal("App.Legacy|T:Legacy.Importer", Node(callers, "App.Legacy|M:Legacy.Importer.Run").Parent);
    }

    [Fact]
    public async Task Related_base_and_derived_types()
    {
        var bases = await RelatedAsync(SpecialStoreId, CodeMapParams.Base);
        AssertConsistent(bases);
        Link(bases, SpecialStoreId, MemoryStoreId, "InheritsFrom");
        Link(bases, MemoryStoreId, StoreId, "Implements");
        Assert.DoesNotContain(bases.Nodes, n => n.Id.EndsWith("T:System.Object", StringComparison.Ordinal));

        var derived = await RelatedAsync(StoreId, CodeMapParams.Derived);
        AssertConsistent(derived);
        Node(derived, MemoryStoreId);
        Node(derived, SpecialStoreId);
        Link(derived, MemoryStoreId, StoreId, "Implements");
        Link(derived, SpecialStoreId, MemoryStoreId, "InheritsFrom");

        // A member: the interface member it implements, and its implementations.
        var implemented = await RelatedAsync("App.Web|M:App.Web.MemoryStore.Find(System.Int32)", CodeMapParams.Base);
        Link(implemented, "App.Web|M:App.Web.MemoryStore.Find(System.Int32)", "App.Core|M:App.Core.Data.ICustomerStore.Find(System.Int32)", "Implements");
        var implementations = await RelatedAsync("App.Core|M:App.Core.Data.ICustomerStore.Find(System.Int32)", CodeMapParams.Derived);
        Node(implementations, "App.Web|M:App.Web.MemoryStore.Find(System.Int32)");
    }

    [Fact]
    public async Task Related_references_fields_members_and_containing_type()
    {
        var references = await RelatedAsync(CustomerId, CodeMapParams.References);
        AssertConsistent(references);
        Link(references, "App.Core|M:App.Core.Data.ICustomerStore.Find(System.Int32)", CustomerId, "References");
        Link(references, "App.Core|M:App.Core.Data.ICustomerStore.Add(App.Core.Models.Customer)", CustomerId, "References");
        Link(references, "App.Web|M:App.Web.MemoryStore.Find(System.Int32)", CustomerId, "References");
        Link(references, "App.Legacy|M:Legacy.Importer.Run", CustomerId, "References");
        Assert.Equal("App.Legacy|N:Legacy", Node(references, "App.Legacy|T:Legacy.Importer").Parent);

        var fields = await RelatedAsync(CustomerId, CodeMapParams.Fields);
        Assert.Contains(fields.Nodes, n => n.Id == "App.Core|F:App.Core.Models.Customer._visits" && n.Parent == CustomerId);
        Assert.DoesNotContain(fields.Nodes, n => n.Category is "Property" or "Method");

        var members = await RelatedAsync(CustomerId, CodeMapParams.Members);
        Assert.Contains(members.Nodes, n => n.Id == SaveId);
        Link(members, SaveId, "App.Core|M:App.Core.Models.Customer.Validate", "Calls");

        var containing = await RelatedAsync(SaveId, CodeMapParams.ContainingType);
        Assert.Equal(["App.Core", "App.Core|N:App.Core.Models", CustomerId], containing.Nodes.Select(n => n.Id));
        Assert.Empty(containing.Links);

        Assert.Empty((await RelatedAsync(CustomerId, "sideways")).Nodes);
        Assert.Empty((await RelatedAsync("App.Core", CodeMapParams.Calls)).Nodes);
    }

    [Fact]
    public async Task The_records_cross_the_protocol_as_json()
    {
        var p = new CodeMapParams(CodeMapParams.SymbolsRequest, null, [new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(s_web)), new Position(3, 4))], null);
        var json = System.Text.Json.JsonSerializer.Serialize(p, ProtocolJsonContext.Default.CodeMapParams);
        Assert.Contains("\"request\":\"symbols\"", json, StringComparison.Ordinal);
        Assert.Equal(new Position(3, 4), System.Text.Json.JsonSerializer.Deserialize(json, ProtocolJsonContext.Default.CodeMapParams)!.Symbols![0].Position);

        var result = await ExpandAsync("App.Web|N:App.Web");
        var resultJson = System.Text.Json.JsonSerializer.Serialize(result, ProtocolJsonContext.Default.CodeMapResult);
        Assert.Contains("\"targetPath\":[\"App.Core\"", resultJson, StringComparison.Ordinal);
        var back = System.Text.Json.JsonSerializer.Deserialize(resultJson, ProtocolJsonContext.Default.CodeMapResult)!;
        Assert.Equal(result.Nodes, back.Nodes);
        Assert.Equal(result.Links.Select(l => (l.Source, l.Target, l.Category, l.Count, string.Join("/", l.TargetPath))), back.Links.Select(l => (l.Source, l.Target, l.Category, l.Count, string.Join("/", l.TargetPath))));
    }

    [Fact]
    public async Task Top_level_statements_are_the_Program_class_that_holds_them()
    {
        // An app written with top-level statements (every new console app): what they use is Program's, so expanding
        // the app still shows its dependency on the library (QA of M78a: the link went away when the app was expanded).
        using var workspace = new AdhocWorkspace();
        var framework = WorkspaceManager.FrameworkReferences(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
        var cli = ProjectId.CreateNewId("App.Cli");
        var program = Path.Combine(s_folder, "App.Cli", "Program.cs");
        var solution = Solution(workspace);
        var core = solution.Projects.Single(p => p.Name == "App.Core").Id;
        solution = solution.AddProject(ProjectInfo.Create(cli, VersionStamp.Default, "App.Cli", "App.Cli", LanguageNames.CSharp, filePath: Path.Combine(s_folder, "App.Cli", "App.Cli.csproj"),
            metadataReferences: framework, projectReferences: [new ProjectReference(core)],
            compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.ConsoleApplication)));
        solution = solution.AddDocument(DocumentId.CreateNewId(cli), "Program.cs", SourceText.From("""
            using App.Core.Models;

            var customer = new Customer();
            customer.Save(1);
            """), filePath: program);
        var token = TestContext.Current.CancellationToken;

        var app = await CodeMapFeature.MapAsync(solution, new CodeMapParams(CodeMapParams.Expand, "App.Cli", null, null), token);
        AssertConsistent(app);
        var global = Assert.Single(app.Nodes);
        Assert.Contains(app.Links, l => l.Source == global.Id && l.TargetPath[0] == "App.Core" && l.Category == "Calls");

        var types = await CodeMapFeature.MapAsync(solution, new CodeMapParams(CodeMapParams.Expand, global.Id, null, null), token);
        var main = Assert.Single(types.Nodes);
        Assert.Equal(("App.Cli|T:Program", "Program"), (main.Id, main.Label));
        Assert.Contains(types.Links, l => l.Source == main.Id && l.Target == SaveId && l.Category == "Calls");

        // Callers of Customer.Save count the statements as Program's, not as the compiler's entry point.
        var callers = await CodeMapFeature.MapAsync(solution, new CodeMapParams(CodeMapParams.Related, SaveId, null, CodeMapParams.Callers), token);
        Assert.Contains(callers.Nodes, n => n.Id == "App.Cli|T:Program");
        Assert.DoesNotContain(callers.Nodes, n => n.Id.Contains("<Main>$", StringComparison.Ordinal));

        // Show on Code Map for the file (Solution Explorer) or for Program (Class View, which gives the file's start):
        // its types are the statements' Program (QA of M78a: nothing was added, as the file declares no type).
        var shown = await CodeMapFeature.MapAsync(solution, new CodeMapParams(CodeMapParams.SymbolsRequest, null,
            [new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(program)), new Position(0, 0))], null), token);
        Assert.Contains(shown.Nodes, n => n.Id == "App.Cli|T:Program");

        // Class View says Program is declared where its first statement starts: that's Program, not what it begins with.
        var declared = await CodeMapFeature.MapAsync(solution, new CodeMapParams(CodeMapParams.SymbolsRequest, null,
            [new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(program)), new Position(2, 0))], null), token);
        Assert.Contains(declared.Nodes, n => n.Id == "App.Cli|T:Program");
        Assert.DoesNotContain(declared.Nodes, n => n.Id.Contains("Customer", StringComparison.Ordinal) && n.Category == "Type");
    }

    [Fact]
    public async Task Types_only_a_tool_wrote_are_left_off_the_map()
    {
        // QA of M78a: every test project showed the test platform's generated entry point. A type declared only in a file
        // marked <auto-generated> (C# or Visual Basic) isn't the app's own; a partial type with a part of its own is.
        using var workspace = new AdhocWorkspace();
        var solution = Solution(workspace);
        var core = solution.Projects.Single(p => p.Name == "App.Core").Id;
        var legacy = solution.Projects.Single(p => p.Name == "App.Legacy").Id;
        solution = solution
            .AddDocument(DocumentId.CreateNewId(core), "AutoGeneratedProgram.cs", SourceText.From("""
                // <auto-generated>
                //   This file was generated by a tool.
                // </auto-generated>
                namespace App.Core.Models
                {
                    internal sealed class __GeneratedEntryPoint { }
                    public partial class Invoice { public int Generated; }
                }
                """), filePath: Path.Combine(s_folder, "App.Core", "obj", "AutoGeneratedProgram.cs"))
            .AddDocument(DocumentId.CreateNewId(core), "Invoice.cs", SourceText.From("namespace App.Core.Models { public partial class Invoice { } }"), filePath: Path.Combine(s_folder, "App.Core", "Invoice.cs"))
            .AddDocument(DocumentId.CreateNewId(legacy), "Generated.vb", SourceText.From("""
                '------------------------------------------------------------------------------
                ' <auto-generated>
                ' </auto-generated>
                '------------------------------------------------------------------------------
                Friend Module __GeneratedModule
                End Module
                """), filePath: Path.Combine(s_folder, "App.Legacy", "obj", "Generated.vb"));
        var token = TestContext.Current.CancellationToken;

        var models = await CodeMapFeature.MapAsync(solution, new CodeMapParams(CodeMapParams.Expand, "App.Core|N:App.Core.Models", null, null), token);
        Assert.Contains(models.Nodes, n => n.Id == "App.Core|T:App.Core.Models.Invoice");
        Assert.DoesNotContain(models.Nodes, n => n.Label.Contains("Generated", StringComparison.Ordinal));
        var vb = await CodeMapFeature.MapAsync(solution, new CodeMapParams(CodeMapParams.Expand, "App.Legacy", null, null), token);
        foreach (var ns in vb.Nodes)
        {
            var types = await CodeMapFeature.MapAsync(solution, new CodeMapParams(CodeMapParams.Expand, ns.Id, null, null), token);
            Assert.DoesNotContain(types.Nodes, n => n.Label.Contains("Generated", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Cancellation_stops_the_request()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var workspace = new AdhocWorkspace();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CodeMapFeature.MapAsync(Solution(workspace), new CodeMapParams(CodeMapParams.Solution, null, null, null), cancelled.Token));
    }
}
