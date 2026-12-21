namespace Codalus.Workbench.CodeMaps;

/// <summary>A node to lay out: its size and the group it's in (a group's own size is its header's).</summary>
public sealed record LayoutNode(string Id, double Width, double Height, string? Parent);

/// <summary>A link to route.</summary>
public sealed record LayoutLink(string Source, string Target);

/// <summary>What to lay out, in which direction (<c>TopToBottom</c>, <c>BottomToTop</c>, <c>LeftToRight</c>, <c>RightToLeft</c>).</summary>
public sealed record LayoutRequest(IReadOnlyList<LayoutNode> Nodes, IReadOnlyList<LayoutLink> Links, string Direction);

/// <summary>Where the layout put each node (its box, top-left) and how each link goes (its points, the arrowhead at the last).</summary>
public sealed record LayoutResult(IReadOnlyDictionary<string, DgmlBounds> Boxes, IReadOnlyList<IReadOnlyList<(double X, double Y)>> Routes);

/// <summary>
/// The layout the shell uses when no language host is there to run MSAGL's (M78a): a code map opened without a
/// solution. Layers by the longest path among each group's nodes, groups sized around what's in them, straight links;
/// a reversed direction is laid out as its forward one (a group's header stays on top).
/// </summary>
public static class SimpleGraphLayout
{
    public const double Gap = 28;
    public const double LayerGap = 56;
    public const double Padding = 12;

    public static LayoutResult Layout(LayoutRequest request)
    {
        var horizontal = request.Direction is "LeftToRight" or "RightToLeft";
        var nodes = request.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).Select(g => g.First()).ToDictionary(n => n.Id, StringComparer.Ordinal);
        var children = nodes.Values.Where(n => n.Parent is { } p && nodes.ContainsKey(p) && p != n.Id).GroupBy(n => n.Parent!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var roots = nodes.Values.Where(n => n.Parent is not { } p || !nodes.ContainsKey(p) || p == n.Id).ToList();

        // Each node's chain of groups, to find which of a group's children a link's end is in.
        var parentOf = nodes.Values.ToDictionary(n => n.Id, n => n.Parent is { } p && nodes.ContainsKey(p) && p != n.Id ? p : null, StringComparer.Ordinal);

        // Sizes in the layout's own axes: "across" is the layer's direction, "along" from layer to layer.
        (double Across, double Along) Size(LayoutNode n) => horizontal ? (n.Height, n.Width) : (n.Width, n.Height);

        var local = new Dictionary<string, (double A, double B)>(StringComparer.Ordinal); // position in its group, own axes
        var size = new Dictionary<string, (double Across, double Along)>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);

        (double Across, double Along) Place(List<LayoutNode> members)
        {
            foreach (var member in members)
            {
                Measure(member);
            }

            var ids = members.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            string? Member(string id)
            {
                var seen = 0;
                for (string? at = id; at is not null && seen++ < 256; at = parentOf.GetValueOrDefault(at))
                {
                    if (ids.Contains(at))
                    {
                        return at;
                    }
                }

                return null;
            }

            var edges = request.Links.Select(l => (From: Member(l.Source), To: Member(l.Target)))
                .Where(e => e.From is not null && e.To is not null && e.From != e.To)
                .Select(e => (e.From!, e.To!)).Distinct().ToList();
            var rank = Ranks(members.Select(m => m.Id).ToList(), edges);
            var layers = members.GroupBy(m => rank[m.Id]).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();

            // One pass of barycenters: a node near the nodes it links to in the layer before.
            var position = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var layer in layers)
            {
                var ordered = layer.Select((m, i) => (m, Key: edges.Where(e => e.Item2 == m.Id && position.ContainsKey(e.Item1)).Select(e => position[e.Item1]).DefaultIfEmpty(i).Average()))
                    .OrderBy(x => x.Key).Select(x => x.m).ToList();
                for (var i = 0; i < ordered.Count; i++)
                {
                    position[ordered[i].Id] = i;
                }

                layer.Clear();
                layer.AddRange(ordered);
            }

            var widths = layers.Select(l => l.Sum(m => size[m.Id].Across) + (Gap * Math.Max(0, l.Count - 1))).ToList();
            var widest = widths.DefaultIfEmpty(0).Max();
            double along = 0;
            for (var i = 0; i < layers.Count; i++)
            {
                var across = (widest - widths[i]) / 2;
                var depth = layers[i].Max(m => size[m.Id].Along);
                foreach (var member in layers[i])
                {
                    local[member.Id] = (across, along);
                    across += size[member.Id].Across + Gap;
                }

                along += depth + LayerGap;
            }

            return (widest, Math.Max(0, along - LayerGap));
        }

        void Measure(LayoutNode node)
        {
            if (size.ContainsKey(node.Id))
            {
                return;
            }

            var own = Size(node);
            if (!children.TryGetValue(node.Id, out var members) || !visiting.Add(node.Id))
            {
                size[node.Id] = own;
                return;
            }

            var inner = Place(members);
            visiting.Remove(node.Id);
            var header = node.Height; // the header band is always on top
            size[node.Id] = horizontal
                ? (Math.Max(own.Across, inner.Across + header + Padding * 2), Math.Max(own.Along, inner.Along + Padding * 2))
                : (Math.Max(own.Across, inner.Across + Padding * 2), Math.Max(own.Along, inner.Along + header + Padding * 2));
        }

        Place(roots);

        // From own axes and group-relative positions to the canvas.
        var boxes = new Dictionary<string, DgmlBounds>(StringComparer.Ordinal);
        void Absolute(LayoutNode node, double offsetA, double offsetB)
        {
            var (a, b) = local[node.Id];
            var (across, along) = size[node.Id];
            var x = horizontal ? offsetB + b : offsetA + a;
            var y = horizontal ? offsetA + a : offsetB + b;
            var box = horizontal ? new DgmlBounds(x, y, along, across) : new DgmlBounds(x, y, across, along);
            boxes[node.Id] = box;
            if (children.TryGetValue(node.Id, out var members))
            {
                // Children below the header: in own axes, the header is on the "along" side only when vertical.
                var innerA = horizontal ? box.Y + node.Height + Padding : box.X + Padding;
                var innerB = horizontal ? box.X + Padding : box.Y + node.Height + Padding;
                foreach (var member in members.Where(m => local.ContainsKey(m.Id)))
                {
                    Absolute(member, innerA, innerB);
                }
            }
        }

        foreach (var root in roots)
        {
            Absolute(root, Padding, Padding);
        }

        var routes = request.Links.Select(l => boxes.TryGetValue(l.Source, out var from) && boxes.TryGetValue(l.Target, out var to)
            ? Straight(from, to)
            : (IReadOnlyList<(double X, double Y)>)[]).ToList();
        return new LayoutResult(boxes, routes);
    }

    /// <summary>A straight link from one box's edge to the other's, toward their centers.</summary>
    public static IReadOnlyList<(double X, double Y)> Straight(DgmlBounds from, DgmlBounds to)
    {
        var a = (X: from.X + (from.Width / 2), Y: from.Y + (from.Height / 2));
        var b = (X: to.X + (to.Width / 2), Y: to.Y + (to.Height / 2));
        return [Clip(from, a, b), Clip(to, b, a)];
    }

    private static (double X, double Y) Clip(DgmlBounds box, (double X, double Y) center, (double X, double Y) toward)
    {
        var dx = toward.X - center.X;
        var dy = toward.Y - center.Y;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9)
        {
            return center;
        }

        var sx = Math.Abs(dx) < 1e-9 ? double.MaxValue : (box.Width / 2) / Math.Abs(dx);
        var sy = Math.Abs(dy) < 1e-9 ? double.MaxValue : (box.Height / 2) / Math.Abs(dy);
        var s = Math.Min(1, Math.Min(sx, sy));
        return (center.X + (dx * s), center.Y + (dy * s));
    }

    /// <summary>Each node's layer: the longest path to it, cycles broken where a depth-first walk meets its own path.</summary>
    private static Dictionary<string, int> Ranks(List<string> ids, List<(string From, string To)> edges)
    {
        var outgoing = ids.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);
        foreach (var (from, to) in edges)
        {
            outgoing[from].Add(to);
        }

        // Drop the edges that close a cycle.
        var state = ids.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        var kept = new List<(string, string)>();
        void Walk(string id)
        {
            state[id] = 1;
            foreach (var next in outgoing[id])
            {
                if (state[next] == 1)
                {
                    continue;
                }

                kept.Add((id, next));
                if (state[next] == 0)
                {
                    Walk(next);
                }
            }

            state[id] = 2;
        }

        foreach (var id in ids.Where(id => state[id] == 0))
        {
            Walk(id);
        }

        var rank = ids.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        var incoming = kept.GroupBy(e => e.Item2).ToDictionary(g => g.Key, g => g.Select(e => e.Item1).ToList(), StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        int Rank(string id, int depth)
        {
            if (done.Contains(id) || depth > ids.Count)
            {
                return rank[id];
            }

            rank[id] = incoming.TryGetValue(id, out var from) ? from.Max(f => Rank(f, depth + 1) + 1) : 0;
            done.Add(id);
            return rank[id];
        }

        foreach (var id in ids)
        {
            Rank(id, 0);
        }

        return rank;
    }
}
