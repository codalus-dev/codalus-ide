using Codalus.LanguageServices.Host.Features.DuplicateCode;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Location = Codalus.LanguageServices.Protocol.Location;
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

    private const string Report = """
        using System;
        namespace App;

        public class Report
        {
            private readonly int _rate = 2;

            public decimal Net(int[] prices)
            {
                decimal sum = 0;
                foreach (var price in prices)
                {
                    sum += price * _rate;
                }

                Console.WriteLine(sum);
                return sum;
            }

            public decimal Gross(int[] amounts, int tax)
            {
                decimal total = 0;
                foreach (var amount in amounts)
                {
                    total += amount * _rate;
                }

                Console.WriteLine(total);
                return total * tax;
            }

            public decimal Fixed(int[] amounts)
            {
                decimal total = 1;
                foreach (var amount in amounts)
                {
                    total += amount * _rate;
                }

                Console.WriteLine(total);
                return total;
            }
        }

        public class Other
        {
            private readonly int _rate = 3;

            public decimal Net(int[] prices)
            {
                decimal sum = 0;
                foreach (var price in prices)
                {
                    sum += price * _rate;
                }

                Console.WriteLine(sum);
                return sum;
            }
        }
        """;

    /// <summary>The places of <paramref name="lines"/> lines whose first matches <paramref name="start"/>, the one at <paramref name="first"/> first.</summary>
    private static async Task<(ExtractDuplicateResult Result, string Text)> ExtractAsync(string source, string file, int first, int lines, string start, string? name = "Sum")
    {
        using var workspace = new AdhocWorkspace();
        var id = ProjectId.CreateNewId("App");
        var path = Path.Combine(s_folder, file);
        var basic = file.EndsWith(".vb", StringComparison.Ordinal);
        var solution = workspace.CurrentSolution
            .AddProject(ProjectInfo.Create(id, VersionStamp.Default, "App", "App", basic ? LanguageNames.VisualBasic : LanguageNames.CSharp,
                metadataReferences: WorkspaceManager.FrameworkReferences(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory())))
            .AddDocument(DocumentId.CreateNewId(id), file, SourceText.From(source), filePath: path);
        var document = solution.GetProject(id)!.Documents.Single();
        var text = await document.GetTextAsync(TestContext.Current.CancellationToken);
        var places = text.Lines.Where(l => System.Text.RegularExpressions.Regex.IsMatch(l.ToString(), start)).Select(l =>
        {
            var last = text.Lines[l.LineNumber + lines - 1].ToString();
            return new Location(DocumentUris.FromPath(path), new Range(new Position(l.LineNumber, l.ToString().Length - l.ToString().TrimStart().Length), new Position(l.LineNumber + lines - 1, last.Length)));
        }).ToList();
        var chosen = places[first];
        places.RemoveAt(first);
        var result = await ExtractDuplicateFeature.ExtractAsync(document, new ExtractDuplicateParams([chosen, .. places], name, new FormattingOptions(4, true)), _ => null, TestContext.Current.CancellationToken);
        var changed = result.Edit is null ? source : text.WithChanges(result.Edit.DocumentChanges.Single().Edits.Select(e => new TextChange(Positions.ToSpan(text, e.Range), e.NewText))).ToString();
        return (result, changed);
    }

    [Fact]
    public async Task Extracting_a_place_calls_the_method_where_the_same_is_done_in_the_type()
    {
        var (result, text) = await ExtractAsync(Report, "Report.cs", 0, 7, @"^\s*decimal ");

        Assert.Equal([ExtractDuplicateStates.Replaced, ExtractDuplicateStates.Replaced, ExtractDuplicateStates.Different, ExtractDuplicateStates.OtherType], result.Places);
        Assert.Equal(("Sum", "Report", false), (result.Name, result.Type, result.NameTaken));
        Assert.Contains("""
                public decimal Net(int[] prices)
                {
                    decimal sum = Sum(prices);
                    return sum;
                }

                private decimal Sum(int[] prices)
                {
                    decimal sum = 0;
            """, text, StringComparison.Ordinal);
        Assert.Contains("        decimal total = Sum(amounts);\n        return total * tax;", text, StringComparison.Ordinal);
        Assert.Contains("decimal total = 1;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("NewMethod", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_the_type_has_is_said_and_without_a_name_the_method_gets_one()
    {
        Assert.True((await ExtractAsync(Report, "Report.cs", 1, 7, @"^\s*decimal ", "Net")).Result.NameTaken);
        Assert.Equal("NewMethod", (await ExtractAsync(Report, "Report.cs", 1, 7, @"^\s*decimal ", null)).Result.Name);
    }

    [Fact]
    public async Task A_place_that_can_t_be_a_method_is_said_to_be_unsupported()
    {
        var (result, _) = await ExtractAsync("decimal a = 0;\nSystem.Console.WriteLine(a);\n", "Program.cs", 0, 2, @"^\s*decimal ");

        Assert.Null(result.Edit);
        Assert.Equal([ExtractDuplicateStates.Unsupported], result.Places);
    }

    [Theory]
    [InlineData("Order.cs", 5, @"^\s*var ", """
        using System.Collections.Generic;
        public class Order
        {
            public IEnumerable<int> Up(int n)
            {
                var a = n;
                a += 1;
                yield return a;
                a += 2;
                yield return a;
            }

            public IEnumerable<int> Again(int z)
            {
                var b = z;
                b += 1;
                yield return b;
                b += 2;
                yield return b;
            }
        }
        """)]
    [InlineData("Order.vb", 5, "^ *Dim ", """
        Imports System.Collections.Generic
        Public Class Order
            Public Iterator Function Up(n As Integer) As IEnumerable(Of Integer)
                Dim a = n
                a += 1
                Yield a
                a += 2
                Yield a
            End Function

            Public Iterator Function Again(z As Integer) As IEnumerable(Of Integer)
                Dim b = z
                b += 1
                Yield b
                b += 2
                Yield b
            End Function
        End Class
        """)]
    public async Task Code_that_yields_is_unsupported_as_a_method_of_it_would_not_compile(string file, int lines, string start, string source)
    {
        var (result, text) = await ExtractAsync(source, file, 0, lines, start);

        Assert.Null(result.Edit);
        Assert.Equal(ExtractDuplicateStates.Unsupported, result.Places[0]);
        Assert.Equal(source, text);
    }

    [Fact]
    public async Task Code_with_an_error_of_its_own_can_still_be_extracted()
    {
        var broken = Report.Replace("return sum;", "return sum + missing;", StringComparison.Ordinal);
        Assert.NotEqual(Report, broken);

        Assert.NotNull((await ExtractAsync(broken, "Report.cs", 0, 7, @"^\s*decimal ")).Result.Edit);
    }

    [Fact]
    public async Task Extracting_works_in_Visual_Basic()
    {
        var code = BasicCode("Order", "sum");
        var function = code[code.IndexOf("        Public Function", StringComparison.Ordinal)..code.IndexOf("    End Class", StringComparison.Ordinal)];
        code = "Imports System\n" + code.Replace(function, function + "\n" + function.Replace("Total", "Again").Replace("sum", "whole"), StringComparison.Ordinal);
        var (result, text) = await ExtractAsync(code, "Order.vb", 1, 8, " As Decimal = 0", "SumOf");
        Assert.Equal([ExtractDuplicateStates.Replaced, ExtractDuplicateStates.Replaced], result.Places);
        Assert.Contains("Dim sum As Decimal = SumOf(prices)", text, StringComparison.Ordinal);
        Assert.Contains("Dim whole As Decimal = SumOf(prices)", text, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "Function SumOf"));
    }

    [Fact]
    public async Task The_groups_come_by_the_lines_their_copies_take()
    {
        // Three copies of eleven lines save less than two of thirty or so, though the second pair has no more statements.
        static string Tall(string type) => $$"""
            namespace App;

            public class {{type}}
            {
                public string Text(string name)
                {
                    var words = name.Split(
                        ' ',
                        StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length == 0)
                    {
                        return string.Empty;
                    }

                    name = string.Join(
                        "-",
                        words);
                    while (name.StartsWith(
                        '-'))
                    {
                        name = name[1..];
                    }

                    Console.WriteLine(
                        "{0}: {1}",
                        words.Length,
                        name);
                    name += words[^1]
                        .ToUpperInvariant()
                        .Trim(
                            '.',
                            '!');
                    return name;
                }
            }
            """;
        var result = await FindAsync([("App", "A.cs", Code("A", "sum")), ("App", "B.cs", Code("B", "sum")), ("App", "E.cs", Code("E", "sum")), ("App", "C.cs", Tall("C")), ("App", "D.cs", Tall("D"))]);
        var saved = result.Groups.Select(g => (g.Places.Length - 1) * g.Places.Max(p => p.Lines)).ToList();
        Assert.Equal(saved.OrderDescending(), saved);
        Assert.Contains("C.Text", result.Groups[0].Places.Select(p => p.Member));
    }
}
