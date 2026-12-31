using Codalus.LanguageServices.Host.Features.DuplicateCode;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>The search for copied code (M86, ADR 0165), on C# text: what is a copy, where it begins and ends, and what isn't one.</summary>
public sealed class DuplicateFinderTests
{
    private const string Total = """
        var total = 0m;
        foreach (var line in order.Lines)
        {
            if (line.Quantity <= 0)
            {
                continue;
            }

            total += line.Price * line.Quantity;
        }

        logger.Write("Total: " + total);
        return Math.Round(total, 2);
        """;

    private static string Methods(params string[] bodies) =>
        "class C {\n" + string.Join("\n", bodies.Select((b, i) => $"decimal M{i}(Order order, Order invoice, ILogger logger) {{\n{b}\n}}")) + "\n}";

    private static List<(DuplicateGroup Group, string[] Places)> Find(string code, DuplicateOptions? options = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = CSharpSyntaxTree.ParseText(code, cancellationToken: ct).GetRoot(ct);
        Assert.DoesNotContain(root.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var groups = DuplicateFinder.Find([.. CSharpDuplicateBodies.Of(root, n => n, ct)], options ?? new DuplicateOptions(), ct);
        return [.. groups.Select(g => (g, g.Places.Select(p => code[p.Start..p.End]).ToArray()))];
    }

    [Fact]
    public void A_copied_body_is_one_group_of_whole_statements()
    {
        var (group, places) = Assert.Single(Find(Methods(Total, "Prepare();\n" + Total, "return 1;")));
        Assert.Equal((DuplicateKind.Exact, 1d, 7), (group.Kind, group.Similarity, group.Statements));
        Assert.Equal([Total, Total], places);
    }

    [Fact]
    public void Renamed_variables_and_other_literals_dont_hide_a_copy()
    {
        var renamed = Total.Replace("total", "sum", StringComparison.Ordinal).Replace("order", "invoice", StringComparison.Ordinal).Replace("line", "row", StringComparison.Ordinal).Replace("Total: ", "Sum: ", StringComparison.Ordinal);
        var (group, places) = Assert.Single(Find(Methods(Total, renamed)));
        Assert.Equal(DuplicateKind.Renamed, group.Kind);
        Assert.Equal([Total, renamed], places.OrderBy(p => p != Total));

        // One name for two of the other's isn't a renaming.
        Assert.Empty(Find(Methods(Total, renamed.Replace("row.Price * row.Quantity", "sum.Price * row.Quantity", StringComparison.Ordinal)), new DuplicateOptions(MinimumSimilarity: 1)));
    }

    [Theory]
    [InlineData("total += line.Price * line.Quantity;", "total += line.Price * line.Quantity;\nCount(line);")] // one more
    [InlineData("total += line.Price * line.Quantity;", "total += line.Cost(line.Quantity);")] // one changed
    [InlineData("logger.Write(\"Total: \" + total);\n", "")] // one fewer
    public void A_copy_that_drifted_is_found_and_says_how_alike_it_is(string code, string changed)
    {
        var drifted = Total.Replace(code, changed, StringComparison.Ordinal);
        Assert.NotEqual(Total, drifted);
        var (group, places) = Assert.Single(Find(Methods(Total, drifted)));
        Assert.Equal(DuplicateKind.Similar, group.Kind);
        Assert.InRange(group.Similarity, 0.8, 0.99);
        Assert.Equal([Total, drifted], places.OrderBy(p => p != Total));

        Assert.Empty(Find(Methods(Total, drifted), new DuplicateOptions(MinimumSimilarity: 1)));
    }

    [Fact]
    public void A_copy_inside_a_loop_begins_and_ends_at_whole_statements()
    {
        var (_, places) = Assert.Single(Find(Methods(Total, "while (true)\n{\n" + Total + "\n}", "lock (this)\n{\nif (order.Lines.Count > 0)\n{\n" + Total + "\n}\n}")));
        Assert.Equal([Total, Total, Total], places);
    }

    [Fact]
    public void Short_copies_other_calls_and_a_list_of_alike_calls_arent_reported()
    {
        Assert.Empty(Find(Methods("var a = 1;\nWrite(a);\nreturn a;", "var a = 1;\nWrite(a);\nreturn a;")));
        Assert.Empty(Find(Methods(Total, Total.Replace("Price", "Weight", StringComparison.Ordinal).Replace("Write", "Warn", StringComparison.Ordinal).Replace("Round", "Floor", StringComparison.Ordinal).Replace("Lines", "Parts", StringComparison.Ordinal))));
        Assert.Empty(Find(Methods(string.Join('\n', Enumerable.Range(0, 40).Select(i => $"Add(\"{i}\", {i});")) + "\nreturn 1;")));
    }

    [Fact]
    public void Code_copied_within_a_method_is_two_places_that_dont_overlap()
    {
        var part = Total.Replace("return Math.Round(total, 2);", "Save(Math.Round(total, 2));", StringComparison.Ordinal);
        var (group, places) = Assert.Single(Find(Methods("{\n" + part + "\n}\n{\n" + part + "\n}\nreturn 1;")));
        Assert.Equal([part, part], places);
        Assert.True(group.Places.Min(p => p.Last) < group.Places.Max(p => p.First));
    }

    [Fact]
    public void Lambdas_local_functions_accessors_and_top_level_statements_are_searched()
    {
        var (_, places) = Assert.Single(Find($$"""
            {{Total.Replace("return Math.Round(total, 2);", "return (int)Math.Round(total, 2);", StringComparison.Ordinal)}}
            class C
            {
                decimal P { get { {{Total}} } }
                void M() { Run(order => { {{Total}} }); }
                void N() { decimal Local() { {{Total}} } Local(); }
            }
            """));
        Assert.Equal(4, places.Length);
    }

    [Fact]
    public void A_group_inside_a_longer_one_is_reported_only_when_it_has_more_places()
    {
        var longer = "Begin(order);\nCheck(order, 1);\nLock(order.Id);\nOpen(order);\n" + Total;
        var found = Find(Methods(longer, longer, "Other();\n" + Total));
        Assert.Equal([(2, longer), (3, Total)], found.Select(f => (f.Places.Length, f.Places[0])).OrderBy(f => f.Length));
        Assert.Single(Find(Methods(longer, longer)));
    }
}
