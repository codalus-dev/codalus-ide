using Codalus.LanguageServices.Host.Features.DuplicateCode;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Range = Codalus.LanguageServices.Protocol.Range;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary><c>codalus/duplicateCode</c> (M86) on a solution of two C# projects and a Visual Basic one: its scopes, what it reads and how it names the places.</summary>
public sealed class DuplicateCodeTests
{
    private static readonly string s_folder = Path.Combine(Path.GetTempPath(), "codalus-duplicates");

    private static string Code(string type, string total, string extra = "") => $$"""
        using System;
        namespace App;

        public class {{type}}
        {
            public decimal Total(int[] prices)
            {
                decimal {{total}} = 0;
                var count = 0;
                foreach (var price in prices)
                {
                    {{total}} += price;
                    count++;
                }

                Console.WriteLine({{total}});
                Console.WriteLine(count);
                return {{total}};
            }
            {{extra}}
        }
        """;

    private const string Basic = """
        Namespace App
            Public Class {0}
                Public Function Total(prices As Integer()) As Decimal
                    Dim {1} As Decimal = 0
                    Dim count = 0
                    For Each price In prices
                        {1} += price
                        count += 1
                    Next
                    Console.WriteLine({1})
                    Console.WriteLine(count)
                    Return {1}
                End Function
            End Class
        End Namespace
        """;

    private static string BasicCode(string type, string total) => Basic.Replace("{0}", type).Replace("{1}", total);

    private static async Task<DuplicateCodeResult> FindAsync((string Project, string File, string Text)[] files, string? scope = null, Range? range = null)
    {
        using var workspace = new AdhocWorkspace();
        var solution = workspace.CurrentSolution;
        foreach (var project in files.GroupBy(f => f.Project))
        {
            var id = ProjectId.CreateNewId(project.Key);
            var language = project.First().File.EndsWith(".vb", StringComparison.Ordinal) ? LanguageNames.VisualBasic : LanguageNames.CSharp;
            solution = solution.AddProject(ProjectInfo.Create(id, VersionStamp.Default, project.Key, project.Key, language));
            solution = project.Aggregate(solution, (s, f) => s.AddDocument(DocumentId.CreateNewId(id), Path.GetFileName(f.File), SourceText.From(f.Text), filePath: Path.Combine(s_folder, f.File)));
        }

        var document = scope is null ? null : solution.Projects.SelectMany(p => p.Documents).First(d => d.Name == scope);
        return await DuplicateCodeFeature.FindAsync(solution, document, new DuplicateCodeParams(null, range, 6, 0.8), ProjectId.CreateNewId("none"), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_solution_s_copies_are_found_across_projects_with_their_member_and_range()
    {
        var result = await FindAsync([("App.Core", "Order.cs", Code("Order", "sum")), ("App.Web", "Cart.cs", Code("Cart", "total"))]);

        Assert.Equal(2, result.Files);
        var group = Assert.Single(result.Groups);
        Assert.Equal(DuplicateCodeKinds.Renamed, group.Kind);
        Assert.Equal(1, group.Similarity);
        Assert.Equal(["Cart.Total App.Web", "Order.Total App.Core"], group.Places.Select(p => $"{p.Member} {p.Project}"));
        Assert.All(group.Places, p => Assert.Equal((7, 8, 17), (p.Location.Range.Start.Line, p.Location.Range.Start.Character, p.Location.Range.End.Line)));
        Assert.All(group.Places, p => Assert.Equal(11, p.Lines));
    }

    [Fact]
    public async Task A_project_s_copies_are_those_within_it()
    {
        (string, string, string)[] files = [("App.Core", "Order.cs", Code("Order", "sum")), ("App.Core", "Offer.cs", Code("Offer", "sum")), ("App.Web", "Cart.cs", Code("Cart", "sum"))];

        var group = Assert.Single((await FindAsync(files, "Order.cs")).Groups);
        Assert.Equal(DuplicateCodeKinds.Exact, group.Kind);
        Assert.Equal(["Offer.Total", "Order.Total"], group.Places.Select(p => p.Member));
        Assert.Empty((await FindAsync(files, "Cart.cs")).Groups);
    }

    [Fact]
    public async Task A_selection_s_copies_are_looked_for_in_the_whole_solution()
    {
        (string, string, string)[] files = [("App.Core", "Order.cs", Code("Order", "sum")), ("App.Web", "Cart.cs", Code("Cart", "sum"))];

        Assert.Equal(2, Assert.Single((await FindAsync(files, "Order.cs", new Range(new Position(8, 0), new Position(10, 0)))).Groups).Places.Length);
        Assert.Empty((await FindAsync(files, "Order.cs", new Range(new Position(0, 0), new Position(2, 0)))).Groups);
    }

    [Fact]
    public async Task Generated_files_and_a_file_shared_by_projects_are_not_copies()
    {
        var code = Code("Order", "sum");
        var result = await FindAsync(
        [
            ("App.Core", "Order.cs", code),
            ("App.Web", "Order.cs", code), // linked, or the project's other target framework
            ("App.Core", "Order.g.cs", code),
            ("App.Core", "Form1.Designer.cs", code),
            ("App.Core", Path.Combine("obj", "Order2.cs"), code),
            ("App.Core", "Client.cs", "// <auto-generated/>\n" + code),
        ]);

        Assert.Empty(result.Groups);
    }

    [Fact]
    public async Task Visual_Basic_s_copies_are_found_too()
    {
        var result = await FindAsync([("App.Legacy", "Order.vb", BasicCode("Order", "sum")), ("App.Legacy", "Cart.vb", BasicCode("Cart", "total"))]);

        var group = Assert.Single(result.Groups);
        Assert.Equal(DuplicateCodeKinds.Renamed, group.Kind);
        Assert.Equal(["Cart.Total", "Order.Total"], group.Places.Select(p => p.Member));
        Assert.Equal(8, group.Statements);
    }
}
