using Codalus.LanguageServices.Protocol;
using Microsoft.Msagl.Core;
using Microsoft.Msagl.Core.Geometry;
using Microsoft.Msagl.Core.Geometry.Curves;
using Microsoft.Msagl.Core.Layout;
using Microsoft.Msagl.Core.Routing;
using Microsoft.Msagl.Layout.Layered;
using Microsoft.Msagl.Layout.MDS;
using Microsoft.Msagl.Miscellaneous;
using Microsoft.Msagl.Routing;
using MsaglEdge = Microsoft.Msagl.Core.Layout.Edge;
using MsaglNode = Microsoft.Msagl.Core.Layout.Node;
using MsaglPoint = Microsoft.Msagl.Core.Geometry.Point;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// <c>codalus/graphLayout</c> (M78a): the layout of code maps, layer diagrams and class diagrams, with MSAGL's layered
/// (Sugiyama) layout. Groups are laid out bottom-up: each group's children as a graph of their own (the links between
/// their descendants lifted to them, so a group's layers follow the links that cross it), the group's size padded around
/// them with its header band on top, then its parent's level with the group as one box. Each level's connected parts are
/// laid out on their own and packed in rows. Links between two nodes of the same level keep the layered layout's splines;
/// links that cross group borders are routed over the final positions by MSAGL's spline router with the groups as
/// clusters. Large graphs stay within seconds: a part too large for Sugiyama, or past the request's
/// <see cref="QualityBudget"/>, takes MSAGL's pivot MDS, and crossing links past the router's limits or the budget are
/// straight lines between the boundaries. The coordinates are the screen's (y down), from 0. MSAGL has trim warnings,
/// which is why this runs here and not in the Native AOT shell.
/// </summary>
internal static class GraphLayoutFeature
{
    /// <summary>Space between nodes of a layer, between layers, and inside a group's border.</summary>
    internal const double NodeSeparation = 20;
    internal const double LayerSeparation = 40;
    internal const double GroupPadding = 12;

    /// <summary>
    /// Sugiyama's limit for one connected part of a level: above it (or once the request's <see cref="QualityBudget"/> is
    /// spent) the part is laid out with MSAGL's pivot MDS. Sugiyama's time grows with the links' lengths in layers more
    /// than with the counts (a random 200-node part with 500 links takes seconds), which the budget bounds.
    /// </summary>
    internal const int SugiyamaMaxNodes = 1000;
    internal const int SugiyamaMaxLinks = 2500;

    /// <summary>MDS's stress majorization is quadratic per iteration: above this, the pivots' positions alone.</summary>
    internal const int MdsMajorizationMaxNodes = 200;

    /// <summary>The spline router's limit: above it, links that cross group borders are straight lines between boundaries.</summary>
    internal const int RouterMaxObstacles = 1000;
    internal const int RouterMaxLinks = 1000;

    /// <summary>The time a request spends on Sugiyama and the spline router; after it, MDS and straight lines.</summary>
    internal static readonly TimeSpan QualityBudget = TimeSpan.FromSeconds(2);

    private const double Tolerance = 0.01;

    /// <summary>The samples of each curved segment when a curve becomes a polyline.</summary>
    private const int CurveSamples = 8;

    private sealed class Item(int index, GraphLayoutNode node)
    {
        public int Index { get; } = index;
        public GraphLayoutNode Node { get; } = node;
        public int Parent { get; set; } = -1;
        public int Depth { get; set; }
        public List<int> Children { get; } = [];
        public bool IsGroup => Children.Count > 0;

        /// <summary>The header's minimum size (a group's) or the node's size.</summary>
        public double MinWidth { get; } = Clean(node.Width);
        public double MinHeight { get; } = Clean(node.Height);

        /// <summary>The final size, and the top-left corner relative to the parent's content (then absolute).</summary>
        public double Width { get; set; }
        public double Height { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
    }

    /// <summary>A link between two children of one container, lifted from the input's links.</summary>
    private readonly record struct LevelLink(int Source, int Target);

    public static Task<GraphLayoutResult> LayoutAsync(GraphLayoutParams p, CancellationToken cancellationToken) =>
        Task.Run(() => Layout(p, cancellationToken), cancellationToken);

    public static GraphLayoutResult Layout(GraphLayoutParams p, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var nodes = p.Nodes ?? [];
        var links = p.Links ?? [];
        if (nodes.Length == 0)
        {
            return new GraphLayoutResult([], [], 0, 0);
        }

        // The nodes, the first of each id; parents that are unknown, themselves or in a cycle make a node top-level.
        var items = new List<Item>(nodes.Length);
        var byId = new Dictionary<string, int>(nodes.Length, StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (node?.Id is { } id && !byId.ContainsKey(id))
            {
                byId[id] = items.Count;
                items.Add(new Item(items.Count, node));
            }
        }

        foreach (var item in items)
        {
            if (item.Node.Parent is { } parent && byId.TryGetValue(parent, out var index) && index != item.Index)
            {
                item.Parent = index;
            }
        }

        foreach (var item in items)
        {
            // A chain of parents longer than the node count loops: the node goes to the top.
            var seen = 0;
            for (var at = item.Parent; at >= 0 && seen <= items.Count; at = items[at].Parent)
            {
                seen++;
            }

            if (seen > items.Count)
            {
                item.Parent = -1;
            }
        }

        var roots = new List<int>();
        foreach (var item in items)
        {
            if (item.Parent >= 0)
            {
                items[item.Parent].Children.Add(item.Index);
            }
            else
            {
                roots.Add(item.Index);
            }
        }

        foreach (var item in items)
        {
            var depth = 0;
            for (var at = item.Parent; at >= 0; at = items[at].Parent)
            {
                depth++;
            }

            item.Depth = depth;
        }

        var direction = p.Direction switch
        {
            GraphLayoutParams.BottomToTop or GraphLayoutParams.LeftToRight or GraphLayoutParams.RightToLeft => p.Direction,
            _ => GraphLayoutParams.TopToBottom,
        };

        // Each link lifted to the level where it's drawn: the two children of the deepest container holding both ends.
        var resolved = new (int Source, int Target)[links.Length];
        var levelLinks = new Dictionary<int, HashSet<LevelLink>>();
        var direct = new Dictionary<(int Container, LevelLink Link), List<int>>();
        for (var i = 0; i < links.Length; i++)
        {
            resolved[i] = (-1, -1);
            if (links[i] is not { } link || link.Source is null || link.Target is null
                || !byId.TryGetValue(link.Source, out var source) || !byId.TryGetValue(link.Target, out var target))
            {
                continue;
            }

            resolved[i] = (source, target);
            if (source == target)
            {
                continue;
            }

            var (a, b) = (source, target);
            while (items[a].Depth > items[b].Depth)
            {
                a = items[a].Parent;
            }

            while (items[b].Depth > items[a].Depth)
            {
                b = items[b].Parent;
            }

            if (a == b)
            {
                continue; // between a node and its own group: no layering
            }

            while (items[a].Parent != items[b].Parent)
            {
                a = items[a].Parent;
                b = items[b].Parent;
            }

            var container = items[a].Parent;
            var lifted = new LevelLink(a, b);
            if (!levelLinks.TryGetValue(container, out var set))
            {
                levelLinks[container] = set = [];
            }

            set.Add(lifted);
            if (a == source && b == target)
            {
                if (!direct.TryGetValue((container, lifted), out var indexes))
                {
                    direct[(container, lifted)] = indexes = [];
                }

                indexes.Add(i);
            }
        }

        var budget = new Budget(QualityBudget);

        // Bottom-up: the deepest groups first, so each group's size is known when its parent's level is laid out.
        var routes = new Dictionary<int, List<MsaglPoint>>();
        foreach (var group in items.Where(i => i.IsGroup).OrderByDescending(i => i.Depth))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (contentWidth, contentHeight) = LayoutLevel(items, group.Children, group.Index, levelLinks, direct, routes, direction, budget, cancellationToken);
            var headerHeight = group.MinHeight;
            group.Width = Math.Max(group.MinWidth, contentWidth + 2 * GroupPadding);
            group.Height = headerHeight + contentHeight + 2 * GroupPadding;

            // The children below the header band, centered when the header is wider than they are.
            var offsetX = (group.Width - contentWidth) / 2;
            var offsetY = headerHeight + GroupPadding;
            foreach (var child in group.Children)
            {
                items[child].X += offsetX;
                items[child].Y += offsetY;
            }

            Translate(routes, direct, group.Index, offsetX, offsetY);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var (totalWidth, totalHeight) = LayoutLevel(items, roots, -1, levelLinks, direct, routes, direction, budget, cancellationToken);

        // Absolute positions, top-down.
        foreach (var item in items.OrderBy(i => i.Depth))
        {
            if (item.Parent >= 0)
            {
                item.X += items[item.Parent].X;
                item.Y += items[item.Parent].Y;
            }
        }

        // The levels' routes to absolute coordinates: a group's are relative to its top-left corner by now.
        foreach (var ((container, _), indexes) in direct)
        {
            if (container < 0)
            {
                continue;
            }

            foreach (var index in indexes)
            {
                if (routes.TryGetValue(index, out var points))
                {
                    for (var k = 0; k < points.Count; k++)
                    {
                        points[k] = new MsaglPoint(points[k].X + items[container].X, points[k].Y + items[container].Y);
                    }
                }
            }
        }

        var results = new List<GraphLayoutLinkResult>(links.Length);
        var crossing = new List<int>();
        for (var i = 0; i < links.Length; i++)
        {
            var (source, target) = resolved[i];
            if (source < 0)
            {
                continue;
            }

            if (routes.TryGetValue(i, out var points) && points.Count >= 2)
            {
                results.Add(new GraphLayoutLinkResult(i, [.. points.Select(pt => new GraphPoint(pt.X, pt.Y))]));
            }
            else if (source == target)
            {
                results.Add(new GraphLayoutLinkResult(i, SelfLoop(items[source])));
            }
            else
            {
                crossing.Add(i);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        results.AddRange(RouteCrossing(items, resolved, crossing, budget, cancellationToken));
        results.Sort((x, y) => x.Index.CompareTo(y.Index));

        // Everything from 0: routes can bulge past the nodes (a spline's curve, a self link's loop).
        var minX = Math.Min(0, results.SelectMany(r => r.Points).Select(pt => pt.X).DefaultIfEmpty().Min());
        var minY = Math.Min(0, results.SelectMany(r => r.Points).Select(pt => pt.Y).DefaultIfEmpty().Min());
        minX = Math.Min(minX, items.Min(i => i.X));
        minY = Math.Min(minY, items.Min(i => i.Y));
        var placed = items.Select(i => new GraphLayoutNodeResult(i.Node.Id, i.X - minX, i.Y - minY, i.Width, i.Height)).ToArray();
        var shifted = results.Select(r => r with { Points = [.. r.Points.Select(pt => new GraphPoint(pt.X - minX, pt.Y - minY))] }).ToArray();
        var width = Math.Max(totalWidth - minX, Math.Max(placed.Max(n => n.X + n.Width), shifted.SelectMany(r => r.Points).Select(pt => pt.X).DefaultIfEmpty().Max()));
        var height = Math.Max(totalHeight - minY, Math.Max(placed.Max(n => n.Y + n.Height), shifted.SelectMany(r => r.Points).Select(pt => pt.Y).DefaultIfEmpty().Max()));
        return new GraphLayoutResult(placed, shifted, width, height);
    }

    private static double Clean(double value) => double.IsFinite(value) && value >= 1 ? value : 1;

    private static void Translate(Dictionary<int, List<MsaglPoint>> routes, Dictionary<(int Container, LevelLink Link), List<int>> direct, int container, double dx, double dy)
    {
        foreach (var ((owner, _), indexes) in direct)
        {
            if (owner != container)
            {
                continue;
            }

            foreach (var index in indexes)
            {
                if (routes.TryGetValue(index, out var points))
                {
                    for (var k = 0; k < points.Count; k++)
                    {
                        points[k] = new MsaglPoint(points[k].X + dx, points[k].Y + dy);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Lays out one level: <paramref name="children"/> (sized already) placed with their top-left corners relative to the
    /// level's origin, the routes of the links drawn at this level, and the level's size. Each connected part of the level
    /// is laid out on its own, and the parts are packed in rows.
    /// </summary>
    private static (double Width, double Height) LayoutLevel(
        List<Item> items, List<int> children, int container, Dictionary<int, HashSet<LevelLink>> levelLinks,
        Dictionary<(int Container, LevelLink Link), List<int>> direct, Dictionary<int, List<MsaglPoint>> routes, string direction,
        Budget budget, CancellationToken cancellationToken)
    {
        // Leaves have their own size; groups were sized by their own level.
        foreach (var child in children)
        {
            var item = items[child];
            if (!item.IsGroup)
            {
                item.Width = item.MinWidth;
                item.Height = item.MinHeight;
            }
        }

        // Laid out top to bottom, then turned: left-to-right levels lay out the transposed sizes.
        var transposed = direction is GraphLayoutParams.LeftToRight or GraphLayoutParams.RightToLeft;
        var sizes = new Dictionary<int, (double Width, double Height)>(children.Count);
        foreach (var child in children)
        {
            var item = items[child];
            sizes[child] = transposed ? (item.Height, item.Width) : (item.Width, item.Height);
        }

        var linksHere = levelLinks.TryGetValue(container, out var set) ? set : [];
        var parts = new List<Part>();
        foreach (var (members, partLinks) in Components(children, linksHere))
        {
            cancellationToken.ThrowIfCancellationRequested();
            parts.Add(LayoutPart(members, partLinks, sizes, budget, cancellationToken));
        }

        // The parts in rows (the largest first), then each node's and route's canonical place: y down, from 0.
        var (canonicalWidth, canonicalHeight) = Pack(parts.Select(p => (p.Width, p.Height)).ToList(), out var offsets);
        var centers = new Dictionary<int, MsaglPoint>(children.Count);
        var levelRoutes = new Dictionary<LevelLink, List<MsaglPoint>>();
        for (var k = 0; k < parts.Count; k++)
        {
            var offset = offsets[k];
            foreach (var (child, center) in parts[k].Centers)
            {
                centers[child] = center + offset;
            }

            foreach (var (link, points) in parts[k].Routes)
            {
                levelRoutes[link] = [.. points.Select(pt => pt + offset)];
            }
        }

        MsaglPoint ToLevel(MsaglPoint pt) => direction switch
        {
            GraphLayoutParams.BottomToTop => new MsaglPoint(pt.X, canonicalHeight - pt.Y),
            GraphLayoutParams.LeftToRight => new MsaglPoint(pt.Y, pt.X),
            GraphLayoutParams.RightToLeft => new MsaglPoint(canonicalHeight - pt.Y, pt.X),
            _ => pt,
        };

        foreach (var (child, center) in centers)
        {
            var item = items[child];
            var placed = ToLevel(center);
            item.X = placed.X - item.Width / 2;
            item.Y = placed.Y - item.Height / 2;
        }

        // The routes of the links drawn here between the very nodes they join (lifted ones are routed at the end).
        foreach (var (link, points) in levelRoutes)
        {
            if (points.Count >= 2 && direct.TryGetValue((container, link), out var indexes))
            {
                var converted = points.Select(ToLevel).ToList();
                foreach (var index in indexes)
                {
                    routes[index] = [.. converted];
                }
            }
        }

        return transposed ? (canonicalHeight, canonicalWidth) : (canonicalWidth, canonicalHeight);
    }

    /// <summary>A connected part of a level, laid out: node centers and link routes, y down from its own 0, and its size.</summary>
    private sealed record Part(Dictionary<int, MsaglPoint> Centers, Dictionary<LevelLink, List<MsaglPoint>> Routes, double Width, double Height);

    /// <summary>The connected parts of a level (in the children's order), with their links.</summary>
    private static List<(List<int> Members, List<LevelLink> Links)> Components(List<int> children, HashSet<LevelLink> links)
    {
        var root = children.ToDictionary(c => c, c => c);
        int Find(int x)
        {
            while (root[x] != x)
            {
                root[x] = root[root[x]];
                x = root[x];
            }

            return x;
        }

        foreach (var link in links)
        {
            var (a, b) = (Find(link.Source), Find(link.Target));
            if (a != b)
            {
                root[a] = b;
            }
        }

        var byRoot = new Dictionary<int, (List<int> Members, List<LevelLink> Links)>();
        var order = new List<int>();
        foreach (var child in children)
        {
            var r = Find(child);
            if (!byRoot.TryGetValue(r, out var component))
            {
                byRoot[r] = component = ([], []);
                order.Add(r);
            }

            component.Members.Add(child);
        }

        foreach (var link in links)
        {
            byRoot[Find(link.Source)].Links.Add(link);
        }

        return [.. order.Select(r => byRoot[r])];
    }

    /// <summary>
    /// One connected part: Sugiyama's layered layout while the request's time budget lasts and the part isn't too large
    /// for it (its crossing minimization grows quickly with long links); else MSAGL's pivot MDS with its overlaps removed,
    /// a fraction of the time, positions following the links without layers; rows if MDS fails.
    /// </summary>
    private static Part LayoutPart(List<int> members, List<LevelLink> links, Dictionary<int, (double Width, double Height)> sizes, Budget budget, CancellationToken cancellationToken)
    {
        if (members.Count == 1)
        {
            var (w, h) = sizes[members[0]];
            return new Part(new() { [members[0]] = new MsaglPoint(w / 2, h / 2) }, [], w, h);
        }

        if (members.Count <= SugiyamaMaxNodes && links.Count <= SugiyamaMaxLinks && budget.Remaining > TimeSpan.Zero)
        {
            var settings = new SugiyamaLayoutSettings
            {
                NodeSeparation = NodeSeparation,
                LayerSeparation = LayerSeparation,
                EdgeRoutingSettings = { EdgeRoutingMode = EdgeRoutingMode.SugiyamaSplines },
            };
            if (Run(members, links, sizes, settings, budget.Remaining, cancellationToken) is { } layered)
            {
                return layered;
            }
        }

        var mds = new MdsLayoutSettings
        {
            NodeSeparation = NodeSeparation,
            RemoveOverlaps = true,
            RunInParallel = false,
            EdgeRoutingSettings = { EdgeRoutingMode = EdgeRoutingMode.StraightLine },
        };
        if (members.Count > MdsMajorizationMaxNodes)
        {
            // Stress majorization is quadratic per iteration: the pivots' positions alone on large parts.
            mds.IterationsWithMajorization = 0;
        }

        if (Run(members, links, sizes, mds, null, cancellationToken) is { } placed && !Overlaps(placed, sizes))
        {
            return placed;
        }

        var (width, height) = Pack(members.Select(m => sizes[m]).ToList(), out var offsets);
        var centers = new Dictionary<int, MsaglPoint>(members.Count);
        for (var k = 0; k < members.Count; k++)
        {
            centers[members[k]] = offsets[k] + new MsaglPoint(sizes[members[k]].Width / 2, sizes[members[k]].Height / 2);
        }

        return new Part(centers, [], width, height);
    }

    /// <summary>
    /// Runs an MSAGL layout of one part, null when it fails or runs past <paramref name="limit"/>; throws when the request
    /// is cancelled.
    /// </summary>
    private static Part? Run(List<int> members, List<LevelLink> links, Dictionary<int, (double Width, double Height)> sizes, LayoutAlgorithmSettings settings, TimeSpan? limit, CancellationToken cancellationToken)
    {
        var graph = new GeometryGraph();
        var nodes = new Dictionary<int, MsaglNode>(members.Count);
        foreach (var member in members)
        {
            var (w, h) = sizes[member];
            var node = new MsaglNode(CurveFactory.CreateRectangle(w, h, new MsaglPoint()), member);
            nodes[member] = node;
            graph.Nodes.Add(node);
        }

        var edges = new List<(MsaglEdge Edge, LevelLink Link)>(links.Count);
        foreach (var link in links)
        {
            var edge = new MsaglEdge(nodes[link.Source], nodes[link.Target]);
            graph.Edges.Add(edge);
            edges.Add((edge, link));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (limit is { } time)
        {
            timeout.CancelAfter(time);
        }

        var cancel = new CancelToken();
        using (timeout.Token.Register(() => cancel.Canceled = true))
        {
            try
            {
                LayoutHelpers.CalculateLayout(graph, settings, cancel);
            }
            catch (Exception)
            {
                // Cancelled (MSAGL throws its own exceptions, wrapped when parallel), or past the budget, or MSAGL failed on
                // this geometry: the caller's next way.
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // MSAGL's y goes up: the part's box (the routes' bulges too), then y down from its top-left.
        var box = new Rectangle(graph.Nodes.Select(n => n.BoundingBox));
        var curves = new Dictionary<LevelLink, List<MsaglPoint>>();
        foreach (var (edge, link) in edges)
        {
            if (edge.Curve is null)
            {
                continue;
            }

            var points = Sample(edge.Curve);
            if (edge.EdgeGeometry?.SourceArrowhead is { } sourceArrowhead)
            {
                points.Insert(0, sourceArrowhead.TipPosition);
            }

            if (edge.EdgeGeometry?.TargetArrowhead is { } arrowhead)
            {
                points.Add(arrowhead.TipPosition);
            }

            foreach (var pt in points)
            {
                box.Add(pt);
            }

            curves[link] = points;
        }

        MsaglPoint Down(MsaglPoint pt) => new(pt.X - box.Left, box.Top - pt.Y);
        var centers = nodes.ToDictionary(n => n.Key, n => Down(n.Value.Center));
        var routes = curves.ToDictionary(c => c.Key, c => c.Value.Select(Down).ToList());
        return new Part(centers, routes, box.Width, box.Height);
    }

    private static bool Overlaps(Part part, Dictionary<int, (double Width, double Height)> sizes)
    {
        // A sweep along x: each box against those that start before it ends.
        var boxes = part.Centers.Select(c => (Left: c.Value.X - sizes[c.Key].Width / 2, Right: c.Value.X + sizes[c.Key].Width / 2,
            Top: c.Value.Y - sizes[c.Key].Height / 2, Bottom: c.Value.Y + sizes[c.Key].Height / 2)).OrderBy(b => b.Left).ToList();
        for (var i = 0; i < boxes.Count; i++)
        {
            for (var j = i + 1; j < boxes.Count && boxes[j].Left < boxes[i].Right - Tolerance; j++)
            {
                if (boxes[j].Top < boxes[i].Bottom - Tolerance && boxes[i].Top < boxes[j].Bottom - Tolerance)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Boxes in rows, the tallest first, each row as wide as the widest box or the square root of the boxes' area (times
    /// 1.5): every box's top-left corner (in the given order), and the size of all.
    /// </summary>
    private static (double Width, double Height) Pack(List<(double Width, double Height)> boxes, out MsaglPoint[] offsets)
    {
        offsets = new MsaglPoint[boxes.Count];
        if (boxes.Count == 1)
        {
            offsets[0] = new MsaglPoint();
            return boxes[0];
        }

        var gap = 2 * NodeSeparation;
        var area = boxes.Sum(b => (b.Width + gap) * (b.Height + gap));
        var rowWidth = Math.Max(boxes.Max(b => b.Width), Math.Sqrt(area * 1.5));
        double x = 0, y = 0, rowHeight = 0, width = 0;
        foreach (var k in Enumerable.Range(0, boxes.Count).OrderByDescending(k => boxes[k].Height).ThenBy(k => k))
        {
            var (w, h) = boxes[k];
            if (x > 0 && x + w > rowWidth)
            {
                y += rowHeight + gap;
                x = 0;
                rowHeight = 0;
            }

            offsets[k] = new MsaglPoint(x, y);
            width = Math.Max(width, x + w);
            rowHeight = Math.Max(rowHeight, h);
            x += w + gap;
        }

        return (width, y + rowHeight);
    }

    /// <summary>The time a request may spend on Sugiyama and the spline router, from its start; the rest uses the faster ways.</summary>
    private sealed class Budget(TimeSpan total)
    {
        private readonly long _start = System.Diagnostics.Stopwatch.GetTimestamp();

        public TimeSpan Remaining => total - System.Diagnostics.Stopwatch.GetElapsedTime(_start);
    }

    /// <summary>A curve as a polyline: line segments' ends, and samples along the curved ones.</summary>
    private static List<MsaglPoint> Sample(ICurve curve)
    {
        var points = new List<MsaglPoint>();
        void Add(MsaglPoint pt)
        {
            if (points.Count == 0 || (points[^1] - pt).Length > 1e-6)
            {
                points.Add(pt);
            }
        }

        void Segment(ICurve segment)
        {
            switch (segment)
            {
                case LineSegment line:
                    Add(line.Start);
                    Add(line.End);
                    break;
                case Polyline polyline:
                    foreach (var pt in polyline)
                    {
                        Add(pt);
                    }

                    break;
                case Curve composite:
                    foreach (var part in composite.Segments)
                    {
                        Segment(part);
                    }

                    break;
                default:
                    for (var k = 0; k <= CurveSamples; k++)
                    {
                        Add(segment[segment.ParStart + (segment.ParEnd - segment.ParStart) * k / CurveSamples]);
                    }

                    break;
            }
        }

        Segment(curve);
        return points;
    }

    private static GraphPoint[] SelfLoop(Item item)
    {
        var right = item.X + item.Width;
        var top = item.Y + item.Height / 4;
        var bottom = item.Y + item.Height * 3 / 4;
        var loop = Math.Max(12, item.Height / 2);
        return [new(right, top), new(right + loop, top), new(right + loop, bottom), new(right, bottom)];
    }

    /// <summary>
    /// The links that cross group borders (or join a node to its own group), over the final positions: MSAGL's spline
    /// router with the groups as clusters while the budget lasts and the graph is small enough, else straight lines
    /// between the boundaries. A link between a node and its own group is a short line from the node up to the header.
    /// </summary>
    private static IEnumerable<GraphLayoutLinkResult> RouteCrossing(List<Item> items, (int Source, int Target)[] resolved, List<int> crossing, Budget budget, CancellationToken cancellationToken)
    {
        if (crossing.Count == 0)
        {
            return [];
        }

        var routable = crossing.Where(i => !IsAncestor(items, items[resolved[i].Source], items[resolved[i].Target])
            && !IsAncestor(items, items[resolved[i].Target], items[resolved[i].Source])).ToList();
        var routed = new Dictionary<int, GraphPoint[]>();
        if (routable.Count > 0 && items.Count <= RouterMaxObstacles && routable.Count <= RouterMaxLinks && budget.Remaining > TimeSpan.Zero)
        {
            foreach (var (index, points) in SplineRoute(items, resolved, routable, budget.Remaining, cancellationToken))
            {
                routed[index] = points;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return crossing.Select(i => new GraphLayoutLinkResult(i, routed.TryGetValue(i, out var points) && points.Length >= 2
            ? points
            : Straight(items, items[resolved[i].Source], items[resolved[i].Target])));
    }

    /// <summary>The routes the spline router finds within <paramref name="limit"/>; none when it fails or runs past it.</summary>
    private static List<(int Index, GraphPoint[] Points)> SplineRoute(List<Item> items, (int Source, int Target)[] resolved, List<int> crossing, TimeSpan limit, CancellationToken cancellationToken)
    {
        // The final geometry, y up as MSAGL has it (y negated), groups as clusters with their boxes as boundaries.
        var graph = new GeometryGraph();
        var msagl = new MsaglNode[items.Count];
        foreach (var item in items.OrderBy(i => i.Depth))
        {
            var center = new MsaglPoint(item.X + item.Width / 2, -(item.Y + item.Height / 2));
            var curve = CurveFactory.CreateRectangle(item.Width, item.Height, center);
            if (item.IsGroup)
            {
                var cluster = new Cluster { BoundaryCurve = curve, UserData = item.Index };
                cluster.RectangularBoundary = new RectangularClusterBoundary
                {
                    TopMargin = item.MinHeight,
                    LeftMargin = GroupPadding,
                    RightMargin = GroupPadding,
                    BottomMargin = GroupPadding,
                };
                msagl[item.Index] = cluster;
            }
            else
            {
                msagl[item.Index] = new MsaglNode(curve, item.Index);
                graph.Nodes.Add(msagl[item.Index]);
            }

            if (item.Parent >= 0)
            {
                ((Cluster)msagl[item.Parent]).AddChild(msagl[item.Index]);
            }
            else if (item.IsGroup)
            {
                graph.RootCluster.AddChild(msagl[item.Index]);
            }
        }

        var edges = new List<(int Index, MsaglEdge Edge)>();
        foreach (var index in crossing)
        {
            var (source, target) = resolved[index];
            var edge = new MsaglEdge(msagl[source], msagl[target]);
            graph.Edges.Add(edge);
            edges.Add((index, edge));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var router = new SplineRouter(graph, GroupPadding / 2, GroupPadding, Math.PI / 6, null) { ContinueOnOverlaps = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        var cancel = new CancelToken();
        using (timeout.Token.Register(() => cancel.Canceled = true))
        {
            try
            {
                router.Run(cancel);
            }
            catch (Exception)
            {
                // Cancelled, or past the budget, or the router refused the geometry (obstacles it can't separate): straight lines.
                cancellationToken.ThrowIfCancellationRequested();
                return [];
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var results = new List<(int, GraphPoint[])>(edges.Count);
        foreach (var (index, edge) in edges)
        {
            if (edge.Curve is null)
            {
                continue;
            }

            var points = Sample(edge.Curve);
            if (edge.EdgeGeometry?.TargetArrowhead is { } arrowhead)
            {
                points.Add(arrowhead.TipPosition);
            }

            results.Add((index, [.. points.Select(pt => new GraphPoint(pt.X, -pt.Y))]));
        }

        return results;
    }

    /// <summary>A straight line between two boxes' boundaries, along the line between their centers.</summary>
    private static GraphPoint[] Straight(List<Item> items, Item source, Item target)
    {
        // A node and its own group: from the node's top to the bottom of the group's header band.
        if (IsAncestor(items, source, target) || IsAncestor(items, target, source))
        {
            var (inner, outer) = IsAncestor(items, source, target) ? (target, source) : (source, target);
            var x = inner.X + inner.Width / 2;
            GraphPoint innerPoint = new(x, inner.Y);
            GraphPoint outerPoint = new(x, outer.Y + outer.MinHeight);
            return ReferenceEquals(inner, source) ? [innerPoint, outerPoint] : [outerPoint, innerPoint];
        }

        var from = new GraphPoint(source.X + source.Width / 2, source.Y + source.Height / 2);
        var to = new GraphPoint(target.X + target.Width / 2, target.Y + target.Height / 2);
        return [Clip(source, from, to), Clip(target, to, from)];
    }

    private static bool IsAncestor(List<Item> items, Item ancestor, Item node)
    {
        for (var at = node.Parent; at >= 0; at = items[at].Parent)
        {
            if (at == ancestor.Index)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Where the segment from <paramref name="inside"/> (the box's center) toward <paramref name="toward"/> leaves the box.</summary>
    private static GraphPoint Clip(Item box, GraphPoint inside, GraphPoint toward)
    {
        var dx = toward.X - inside.X;
        var dy = toward.Y - inside.Y;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9)
        {
            return inside;
        }

        var tx = Math.Abs(dx) < 1e-9 ? double.PositiveInfinity : box.Width / 2 / Math.Abs(dx);
        var ty = Math.Abs(dy) < 1e-9 ? double.PositiveInfinity : box.Height / 2 / Math.Abs(dy);
        var t = Math.Min(1, Math.Min(tx, ty));
        return new GraphPoint(inside.X + dx * t, inside.Y + dy * t);
    }
}
