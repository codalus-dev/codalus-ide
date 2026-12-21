using System.Diagnostics;
using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Codalus.Tests;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// <c>codalus/graphLayout</c> (M78a): MSAGL's layered layout with nested groups, as code maps, layer diagrams and class
/// diagrams use it: no overlaps, children inside their groups below the header band, every link routed, the direction
/// kept, odd input taken, large graphs in a few seconds, and cancellation.
/// </summary>
public sealed class GraphLayoutTests
{
    private const double Tolerance = 0.5;

    private static GraphLayoutResult Layout(GraphLayoutParams p) => GraphLayoutFeature.Layout(p, TestContext.Current.CancellationToken);

    private static GraphLayoutParams Chain(string direction) => new(
        [new("a", 100, 30, null), new("b", 120, 30, null), new("c", 80, 40, null)],
        [new("a", "b"), new("b", "c")],
        direction);

    /// <summary>Two code-map-like groups, one with a nested group, links within and across them, and a node at the top.</summary>
    private static GraphLayoutParams Grouped() => new(
        [
            new("App.Core", 140, 26, null),
            new("App.Web", 140, 26, null),
            new("Models", 120, 24, "App.Core"),
            new("Customer", 100, 30, "Models"),
            new("Order", 100, 30, "Models"),
            new("Store", 100, 30, "App.Core"),
            new("Controller", 110, 30, "App.Web"),
            new("Startup", 90, 30, "App.Web"),
            new("Externals", 90, 30, null),
        ],
        [
            new("Order", "Customer"),
            new("Store", "Customer"),
            new("Controller", "Store"),
            new("Controller", "Order"),
            new("Startup", "Controller"),
            new("App.Web", "App.Core"),
            new("Controller", "Externals"),
            new("Models", "Customer"),
        ],
        GraphLayoutParams.TopToBottom);

    private static GraphLayoutNodeResult Node(GraphLayoutResult result, string id) => result.Nodes.Single(n => n.Id == id);

    private static (double X, double Y) Center(GraphLayoutNodeResult node) => (node.X + node.Width / 2, node.Y + node.Height / 2);

    private static bool Inside(GraphLayoutNodeResult inner, GraphLayoutNodeResult outer, double header = 0) =>
        inner.X >= outer.X - Tolerance && inner.Y >= outer.Y + header - Tolerance
        && inner.X + inner.Width <= outer.X + outer.Width + Tolerance && inner.Y + inner.Height <= outer.Y + outer.Height + Tolerance;

    private static bool Overlap(GraphLayoutNodeResult a, GraphLayoutNodeResult b) =>
        a.X < b.X + b.Width - Tolerance && b.X < a.X + a.Width - Tolerance && a.Y < b.Y + b.Height - Tolerance && b.Y < a.Y + a.Height - Tolerance;

    /// <summary>No two nodes overlap unless one encloses the other; everything is in the drawing, from 0.</summary>
    private static void AssertPlaced(GraphLayoutParams p, GraphLayoutResult result)
    {
        var parents = p.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First().Parent);
        bool Encloses(string outer, string inner)
        {
            for (var at = parents[inner]; at is not null; at = parents.GetValueOrDefault(at))
            {
                if (at == outer)
                {
                    return true;
                }
            }

            return false;
        }

        var nodes = result.Nodes;
        Assert.Equal(parents.Count, nodes.Length);
        foreach (var node in nodes)
        {
            Assert.True(node.X >= 0 && node.Y >= 0, $"{node.Id} at {node.X},{node.Y}");
            Assert.True(node.X + node.Width <= result.Width + Tolerance && node.Y + node.Height <= result.Height + Tolerance, $"{node.Id} outside the drawing");
        }

        for (var i = 0; i < nodes.Length; i++)
        {
            for (var j = i + 1; j < nodes.Length; j++)
            {
                if (!Encloses(nodes[i].Id, nodes[j].Id) && !Encloses(nodes[j].Id, nodes[i].Id))
                {
                    Assert.False(Overlap(nodes[i], nodes[j]), $"{nodes[i]} overlaps {nodes[j]}");
                }
            }
        }

        foreach (var link in result.Links)
        {
            Assert.True(link.Points.Length >= 2, $"link {link.Index} has {link.Points.Length} points");
            Assert.All(link.Points, pt => Assert.True(pt.X >= -Tolerance && pt.Y >= -Tolerance && pt.X <= result.Width + Tolerance && pt.Y <= result.Height + Tolerance, $"link {link.Index} leaves the drawing at {pt}"));
        }
    }

    [Fact]
    public void An_empty_graph_has_an_empty_layout()
    {
        var result = Layout(new GraphLayoutParams([], [], GraphLayoutParams.TopToBottom));
        Assert.Empty(result.Nodes);
        Assert.Empty(result.Links);
        Assert.Equal(0, result.Width);
        Assert.Equal(0, result.Height);
    }

    [Theory]
    [InlineData(GraphLayoutParams.TopToBottom)]
    [InlineData(GraphLayoutParams.BottomToTop)]
    [InlineData(GraphLayoutParams.LeftToRight)]
    [InlineData(GraphLayoutParams.RightToLeft)]
    public void A_chain_follows_the_direction(string direction)
    {
        var p = Chain(direction);
        var result = Layout(p);
        AssertPlaced(p, result);
        var (a, b, c) = (Center(Node(result, "a")), Center(Node(result, "b")), Center(Node(result, "c")));
        switch (direction)
        {
            case GraphLayoutParams.TopToBottom:
                Assert.True(a.Y < b.Y && b.Y < c.Y, $"{a} {b} {c}");
                break;
            case GraphLayoutParams.BottomToTop:
                Assert.True(a.Y > b.Y && b.Y > c.Y, $"{a} {b} {c}");
                break;
            case GraphLayoutParams.LeftToRight:
                Assert.True(a.X < b.X && b.X < c.X, $"{a} {b} {c}");
                break;
            default:
                Assert.True(a.X > b.X && b.X > c.X, $"{a} {b} {c}");
                break;
        }

        // The sizes are kept, and each link goes from its source's boundary to its target's.
        Assert.Equal((100, 30), (Node(result, "a").Width, Node(result, "a").Height));
        Assert.Equal([0, 1], result.Links.Select(l => l.Index));
        var first = result.Links[0].Points;
        Assert.True(OnBoundary(Node(result, "a"), first[0]), $"{first[0]} isn't on a's boundary");
        Assert.True(OnBoundary(Node(result, "b"), first[^1]), $"{first[^1]} isn't on b's boundary");
    }

    private static bool OnBoundary(GraphLayoutNodeResult node, GraphPoint pt, double tolerance = 2)
    {
        var inside = pt.X >= node.X - tolerance && pt.X <= node.X + node.Width + tolerance && pt.Y >= node.Y - tolerance && pt.Y <= node.Y + node.Height + tolerance;
        var nearEdge = Math.Abs(pt.X - node.X) <= tolerance || Math.Abs(pt.X - node.X - node.Width) <= tolerance
            || Math.Abs(pt.Y - node.Y) <= tolerance || Math.Abs(pt.Y - node.Y - node.Height) <= tolerance;
        return inside && nearEdge;
    }

    [Fact]
    public void Groups_enclose_their_children_below_the_header_band()
    {
        var p = Grouped();
        var result = Layout(p);
        AssertPlaced(p, result);

        foreach (var node in p.Nodes.Where(n => n.Parent is not null))
        {
            var parent = p.Nodes.Single(n => n.Id == node.Parent);
            Assert.True(Inside(Node(result, node.Id), Node(result, parent.Id), parent.Height), $"{node.Id} isn't inside {parent.Id} below its header");
        }

        // A group is at least its header's size; a leaf keeps its own.
        Assert.True(Node(result, "App.Core").Width >= 140 && Node(result, "App.Core").Height > 26);
        Assert.Equal((90, 30), (Node(result, "Externals").Width, Node(result, "Externals").Height));

        // The links that cross groups are routed too; within Models, Order is above Customer (its link points down).
        Assert.Equal(Enumerable.Range(0, p.Links.Length), result.Links.Select(l => l.Index));
        Assert.True(Center(Node(result, "Order")).Y < Center(Node(result, "Customer")).Y);

        // App.Web uses App.Core: the group above the other, as its links lift to the top level.
        Assert.True(Node(result, "App.Web").Y + Node(result, "App.Web").Height <= Node(result, "App.Core").Y + Tolerance);
    }

    [Fact]
    public void Self_duplicate_and_unknown_links_are_taken()
    {
        var p = new GraphLayoutParams(
            [new("a", 100, 30, null), new("b", 100, 30, null), new("a", 50, 50, null), new("g", 60, 20, null), new("c", 80, 30, "g"), new("loop", 40, 20, "loop")],
            [new("a", "a"), new("a", "b"), new("a", "b"), new("a", "nowhere"), new("c", "g"), new("g", "c"), new("b", "c")],
            "Sideways");
        var result = Layout(p);

        // The first of a duplicated id; a node that is its own parent is at the top; an unknown direction is top to bottom.
        Assert.Equal(["a", "b", "g", "c", "loop"], result.Nodes.Select(n => n.Id));
        Assert.Equal((100, 30), (Node(result, "a").Width, Node(result, "a").Height));
        Assert.True(Center(Node(result, "a")).Y < Center(Node(result, "b")).Y);

        // Every link but the unknown one, each with a route; the duplicates alike.
        Assert.Equal([0, 1, 2, 4, 5, 6], result.Links.Select(l => l.Index));
        Assert.All(result.Links, l => Assert.True(l.Points.Length >= 2));
        Assert.Equal(result.Links[1].Points, result.Links[2].Points);
        Assert.True(result.Links[0].Points.Length >= 3, "a self link is a loop");
    }

    [Fact]
    public void Odd_sizes_are_at_least_one()
    {
        var result = Layout(new GraphLayoutParams([new("a", 0, -5, null), new("b", double.NaN, double.PositiveInfinity, null)], [new("a", "b")], GraphLayoutParams.LeftToRight));
        Assert.All(result.Nodes, n => Assert.True(n.Width >= 1 && n.Height >= 1 && double.IsFinite(n.X) && double.IsFinite(n.Y)));

        // Parents in a cycle: one of them goes to the top, the other stays in it.
        var cycle = new GraphLayoutParams([new("x", 50, 20, "y"), new("y", 50, 20, "x"), new("z", 50, 20, "unknown")], [new("x", "z")], GraphLayoutParams.TopToBottom);
        var placed = Layout(cycle);
        AssertPlaced(cycle with { Nodes = [new("x", 50, 20, null), new("y", 50, 20, "x"), new("z", 50, 20, null)] }, placed);
        Assert.True(Inside(Node(placed, "y"), Node(placed, "x"), 20));
    }

    /// <summary>A code map of 2000 nodes (100 groups in two levels) and 5000 links: done in a few seconds, nothing overlapping.</summary>
    [Fact]
    public void A_large_graph_is_laid_out_in_a_few_seconds()
    {
        var p = Large(2000, 5000);
        var (result, cpu, wall) = Timed(() => Layout(p));
        TestContext.Current.SendDiagnosticMessage($"2000 nodes, 5000 links: {cpu.TotalMilliseconds:F0} ms CPU, {wall.TotalMilliseconds:F0} ms wall, {result.Width:F0} x {result.Height:F0}");
        AssertPlaced(p, result);
        Assert.Equal(p.Links.Count(l => l.Source is not null), result.Links.Length);

        // A few seconds on a developer's machine. The layout runs on this thread, so its CPU time is what it costs: a busy
        // CI runner took 57 s of wall time for the flat graph below, seven on a quiet machine (run 50695384795).
        Assert.True(cpu < TimeSpan.FromSeconds(30), $"{cpu.TotalMilliseconds:F0} ms CPU, {wall.TotalMilliseconds:F0} ms wall");

        // Without groups (one level of 2000 nodes, past Sugiyama's limit) too.
        var flat = p with { Nodes = [.. p.Nodes.Select(n => n with { Parent = null })] };
        (var flatResult, cpu, wall) = Timed(() => Layout(flat));
        TestContext.Current.SendDiagnosticMessage($"flat: {cpu.TotalMilliseconds:F0} ms CPU, {wall.TotalMilliseconds:F0} ms wall");
        AssertPlaced(flat, flatResult);
        Assert.True(cpu < TimeSpan.FromSeconds(30), $"flat: {cpu.TotalMilliseconds:F0} ms CPU, {wall.TotalMilliseconds:F0} ms wall");
    }

    private static (T Result, TimeSpan Cpu, TimeSpan Wall) Timed<T>(Func<T> run)
    {
        var wall = Stopwatch.StartNew();
        var start = ThreadCpuTime.Now();
        var result = run();
        return (result, ThreadCpuTime.Now() - start, wall.Elapsed);
    }

    private static GraphLayoutParams Large(int count, int links)
    {
        var random = new Random(78);
        var nodes = new List<GraphLayoutNode>();
        const int Groups = 100;
        for (var g = 0; g < Groups; g++)
        {
            nodes.Add(new GraphLayoutNode($"g{g}", 120, 24, g < 10 ? null : $"g{g % 10}"));
        }

        while (nodes.Count < count)
        {
            nodes.Add(new GraphLayoutNode($"n{nodes.Count}", 80 + random.Next(80), 30, $"g{random.Next(Groups)}"));
        }

        var edges = new List<GraphLayoutLink>();
        for (var i = 0; i < links; i++)
        {
            edges.Add(new GraphLayoutLink(nodes[Groups + random.Next(count - Groups)].Id, nodes[Groups + random.Next(count - Groups)].Id));
        }

        return new GraphLayoutParams([.. nodes], [.. edges], GraphLayoutParams.TopToBottom);
    }

    [Fact]
    public void Cancellation_stops_the_layout()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => GraphLayoutFeature.Layout(Chain(GraphLayoutParams.TopToBottom), cancelled.Token));

        // Mid-way through a large layout: it stops, rather than finishing (which would return, not throw). The bound
        // only catches a hang: a busy CI runner can run several times slower than a quiet machine (run 50670535834).
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        soon.CancelAfter(TimeSpan.FromMilliseconds(100));
        var stopwatch = Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => GraphLayoutFeature.Layout(Large(2000, 5000) with { Nodes = [.. Large(2000, 5000).Nodes.Select(n => n with { Parent = null })] }, soon.Token));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(60), $"{stopwatch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void The_records_cross_the_protocol_as_json()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Grouped(), ProtocolJsonContext.Default.GraphLayoutParams);
        Assert.Contains("\"direction\":\"TopToBottom\"", json, StringComparison.Ordinal);
        Assert.Contains("\"parent\":\"App.Core\"", json, StringComparison.Ordinal);
        var back = System.Text.Json.JsonSerializer.Deserialize(json, ProtocolJsonContext.Default.GraphLayoutParams)!;
        Assert.Equal(Grouped().Nodes, back.Nodes);
        Assert.Equal(Grouped().Links, back.Links);

        var result = Layout(Grouped());
        var resultJson = System.Text.Json.JsonSerializer.Serialize(result, ProtocolJsonContext.Default.GraphLayoutResult);
        Assert.Contains("\"points\":[{\"x\":", resultJson, StringComparison.Ordinal);
        var resultBack = System.Text.Json.JsonSerializer.Deserialize(resultJson, ProtocolJsonContext.Default.GraphLayoutResult)!;
        Assert.Equal(result.Nodes, resultBack.Nodes);
        Assert.Equal(result.Links.Select(l => l.Points.Length), resultBack.Links.Select(l => l.Points.Length));
    }

    [Fact]
    public async Task The_request_runs_off_the_caller_s_thread()
    {
        var result = await GraphLayoutFeature.LayoutAsync(Grouped(), TestContext.Current.CancellationToken);
        Assert.Equal(9, result.Nodes.Length);
    }
}
