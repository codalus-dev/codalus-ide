namespace Codalus.LanguageServices.Host.Features.DuplicateCode;

/// <summary>
/// A statement as the search compares it: its own tokens, without those of the statements in it, which follow it as
/// lines of their own.
/// </summary>
/// <param name="Shape">What must be equal for two statements to be the same: syntax, member and type names; not the names in <paramref name="Names"/> nor the values of literals.</param>
/// <param name="Text">The hash of the tokens as written.</param>
/// <param name="Names">The names that a copy may have changed (variables, parameters, fields), in the order they occur.</param>
/// <param name="List">The list of statements it's in: siblings share it.</param>
/// <param name="Last">The index of the last statement inside it, its own index when there's none.</param>
/// <param name="Start">Where it starts in the file.</param>
/// <param name="End">Where it ends in the file, with the statements in it.</param>
internal sealed record DuplicateLine(long Shape, long Text, string[] Names, int List, int Last, int Start, int End);

/// <summary>The statements of one member's body, in the order they're written.</summary>
/// <param name="Source">What the caller knows it by (its file and member).</param>
/// <param name="Lines">Its statements, each before the ones in it.</param>
internal sealed record DuplicateBody(object Source, IReadOnlyList<DuplicateLine> Lines);

/// <summary>Whole statements beside each other: <paramref name="First"/> to <paramref name="Last"/>, by index in the body.</summary>
internal readonly record struct DuplicatePlace(DuplicateBody Body, int First, int Last)
{
    public int Statements => Last - First + 1;

    public int Start => Body.Lines[First].Start;

    /// <summary>The end of the last sibling, which isn't the last statement when that one is inside it.</summary>
    public int End
    {
        get
        {
            var end = 0;
            for (var i = First; i <= Last; i = Body.Lines[i].Last + 1)
            {
                end = Body.Lines[i].End;
            }

            return end;
        }
    }
}

/// <summary>How the places of a group differ.</summary>
internal enum DuplicateKind
{
    /// <summary>The same tokens.</summary>
    Exact,

    /// <summary>Names and literals were changed, each name to the same one everywhere.</summary>
    Renamed,

    /// <summary>Statements were added, removed or changed.</summary>
    Similar,
}

/// <summary>Code that occurs in several places. <paramref name="Similarity"/>: the part of the statements that are the same, 0 to 1, between the two least alike.</summary>
internal sealed record DuplicateGroup(DuplicateKind Kind, double Similarity, IReadOnlyList<DuplicatePlace> Places)
{
    public int Statements => Places.Max(p => p.Statements);
}

/// <summary>What the search looks for (M86, D79).</summary>
/// <param name="MinimumStatements">The smallest copy reported.</param>
/// <param name="MinimumSimilarity">The part of the statements that must be the same, 0 to 1; 1 finds exact and renamed copies only.</param>
internal sealed record DuplicateOptions(int MinimumStatements = 6, double MinimumSimilarity = 0.8);

/// <summary>
/// Finds copied code (M86): statements are compared by their shape, so that renamed variables and other literals don't
/// hide a copy, and a few statements added, removed or changed on one side don't either. Every run of
/// <see cref="SeedLength"/> statements that occurs twice is a seed, which grows in both directions while the places go on
/// alike; what it grew to is cut to whole sibling statements, and pairs that share a place make a group.
/// </summary>
internal static class DuplicateFinder
{
    /// <summary>How many statements in a row must be the same for the search to look at two places.</summary>
    internal const int SeedLength = 3;

    /// <summary>How many statements one side may have more, or both may have changed, before a copy ends.</summary>
    private const int MaximumGap = 3;

    /// <summary>
    /// A seed's later occurrences are compared with this many of its first ones, not with each other: a common idiom
    /// (null checks, say) would otherwise cost the square of its occurrences.
    /// </summary>
    private const int Representatives = 16;

    /// <summary>A copy has at least this many different statements: a list of alike calls (registrations, checks) isn't a copy of itself.</summary>
    private const int DifferentStatements = 3;

    /// <summary>Two finds in one body are the same place when they share this part of the longer one.</summary>
    private const double SamePlace = 0.8;

    private sealed record Pair(DuplicatePlace A, DuplicatePlace B, DuplicateKind Kind, double Similarity);

    public static IReadOnlyList<DuplicateGroup> Find(IReadOnlyList<DuplicateBody> bodies, DuplicateOptions options, CancellationToken cancellationToken)
    {
        var seeds = new Dictionary<(long, long, long), List<(int Body, int Line)>>();
        for (var b = 0; b < bodies.Count; b++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lines = bodies[b].Lines;
            if (lines.Count < options.MinimumStatements * options.MinimumSimilarity)
            {
                continue;
            }

            for (var i = 0; i + SeedLength <= lines.Count; i++)
            {
                var key = (lines[i].Shape, lines[i + 1].Shape, lines[i + 2].Shape);
                if (!seeds.TryGetValue(key, out var places))
                {
                    seeds[key] = places = [];
                }

                places.Add((b, i));
            }
        }

        // The pairs of statements that a found copy already joins: their seeds grow to the same copy.
        var joined = new HashSet<(int, int, int, int)>();
        var pairs = new List<Pair>();
        foreach (var places in seeds.Values.Where(p => p.Count > 1).OrderBy(p => p[0]))
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var second = 1; second < places.Count; second++)
            {
                for (var first = 0; first < Math.Min(second, Representatives); first++)
                {
                    var (a, b) = (places[first], places[second]);
                    if (!joined.Contains((a.Body, a.Line, b.Body, b.Line)) && Grow(bodies, a, b, joined, options) is { } pair)
                    {
                        pairs.Add(pair);
                    }
                }
            }
        }

        return Group(pairs, cancellationToken);
    }

    /// <summary>What two occurrences of a seed grow to, when it's enough to report.</summary>
    private static Pair? Grow(IReadOnlyList<DuplicateBody> bodies, (int Body, int Line) a, (int Body, int Line) b, HashSet<(int, int, int, int)> joined, DuplicateOptions options)
    {
        var (left, right) = (bodies[a.Body], bodies[b.Body]);

        // In one body, the first copy ends before the second begins.
        var (leftEnd, rightStart) = a.Body == b.Body ? (b.Line, a.Line + 1) : (left.Lines.Count, 0);
        var names = new Renaming();
        var matches = new List<(int A, int B)>();
        var gap = options.MinimumSimilarity >= 1 ? 0 : MaximumGap;
        Extend(left.Lines, right.Lines, a.Line, b.Line, 1, 0, leftEnd, rightStart, names, matches, gap);
        Extend(left.Lines, right.Lines, a.Line - 1, b.Line - 1, -1, 0, leftEnd, rightStart, names, matches, gap);
        matches.Sort();

        // Growing backwards in one body can meet the first copy's end.
        while (a.Body == b.Body && matches[^1].A >= matches[0].B)
        {
            matches.RemoveAt(0);
        }

        foreach (var match in matches)
        {
            joined.Add((a.Body, match.A, b.Body, match.B));
        }

        return Cut(left, right, matches, options);
    }

    /// <summary>Follows two places from (<paramref name="i"/>, <paramref name="j"/>) in one direction while they stay alike.</summary>
    private static void Extend(
        IReadOnlyList<DuplicateLine> left, IReadOnlyList<DuplicateLine> right, int i, int j, int step, int leftStart, int leftEnd, int rightStart,
        Renaming names, List<(int A, int B)> matches, int maximumGap)
    {
        bool Inside(int x, int y) => x >= leftStart && x < leftEnd && y >= rightStart && y < right.Count;
        bool AgreesAfter(int x, int y) => Inside(x, y)
            ? names.Agrees(left[x], right[y])
            : (x < leftStart || x >= leftEnd) && (y < rightStart || y >= right.Count); // the end of both
        while (Inside(i, j))
        {
            if (names.TryMatch(left[i], right[j]))
            {
                matches.Add((i, j));
                (i, j) = (i + step, j + step);
                continue;
            }

            // The nearest place where both go on alike: a changed statement on each side, or some that one side has more.
            // Two statements in a row have to agree there, since a single one often does by chance.
            var found = false;
            for (var skipped = 1; skipped <= maximumGap * 2 && !found; skipped++)
            {
                for (var x = Math.Max(0, skipped - maximumGap); x <= Math.Min(skipped, maximumGap) && !found; x++)
                {
                    var (nextA, nextB) = (i + (x * step), j + ((skipped - x) * step));
                    if (Inside(nextA, nextB) && names.Agrees(left[nextA], right[nextB]) && AgreesAfter(nextA + step, nextB + step))
                    {
                        (i, j, found) = (nextA, nextB, true);
                    }
                }
            }

            if (!found)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Cuts what two places have in common to whole statements beside each other on both sides, the part with the most
    /// statements: half a loop is neither readable as a copy nor can it be extracted.
    /// </summary>
    private static Pair? Cut(DuplicateBody left, DuplicateBody right, List<(int A, int B)> matches, DuplicateOptions options)
    {
        Pair? best = null;
        var begun = new HashSet<(int, int)>();
        for (var from = 0; from < matches.Count; from++)
        {
            var (firstA, firstB) = matches[from];
            var lists = (left.Lines[firstA].List, right.Lines[firstB].List);

            // Only the first match of a list on both sides can begin the longest run in it.
            if (!begun.Add(lists))
            {
                continue;
            }

            for (var (to, inside) = (from, from); to < matches.Count; to++)
            {
                var (lastA, lastB) = matches[to];
                if ((left.Lines[lastA].List, right.Lines[lastB].List) != lists)
                {
                    continue;
                }

                var (a, b) = (new DuplicatePlace(left, firstA, left.Lines[lastA].Last), new DuplicatePlace(right, firstB, right.Lines[lastB].Last));
                for (inside = Math.Max(inside, to); inside + 1 < matches.Count && matches[inside + 1].A <= a.Last && matches[inside + 1].B <= b.Last;)
                {
                    inside++;
                }

                var count = inside - from + 1;
                var similarity = 2.0 * count / (a.Statements + b.Statements);
                if (Math.Min(a.Statements, b.Statements) < options.MinimumStatements || similarity < options.MinimumSimilarity
                    || (best is not null && a.Statements + b.Statements <= best.A.Statements + best.B.Statements)
                    || (ReferenceEquals(left, right) && b.First <= a.Last))
                {
                    continue;
                }

                var same = matches.GetRange(from, count);
                if (same.Select(m => left.Lines[m.A].Shape).Distinct().Take(DifferentStatements).Count() < DifferentStatements)
                {
                    continue;
                }

                var kind = count < Math.Max(a.Statements, b.Statements) ? DuplicateKind.Similar
                    : same.All(m => left.Lines[m.A].Text == right.Lines[m.B].Text) ? DuplicateKind.Exact
                    : DuplicateKind.Renamed;
                best = new Pair(a, b, kind, similarity);
            }
        }

        return best;
    }

    /// <summary>Pairs that share a place are one group; a group whose places are all inside another's isn't reported.</summary>
    private static List<DuplicateGroup> Group(List<Pair> pairs, CancellationToken cancellationToken)
    {
        // The places of each body, those found more than once under slightly different bounds as one.
        var places = new Dictionary<DuplicateBody, List<DuplicatePlace>>(ReferenceEqualityComparer.Instance);
        DuplicatePlace Canonical(DuplicatePlace place)
        {
            if (!places.TryGetValue(place.Body, out var known))
            {
                places[place.Body] = known = [];
            }

            foreach (var other in known)
            {
                var shared = Math.Min(place.Last, other.Last) - Math.Max(place.First, other.First) + 1;
                if (shared >= SamePlace * Math.Max(place.Statements, other.Statements))
                {
                    return other;
                }
            }

            known.Add(place);
            return place;
        }

        var parent = new Dictionary<DuplicatePlace, DuplicatePlace>();
        DuplicatePlace Root(DuplicatePlace place)
        {
            parent.TryAdd(place, place);
            while (parent[place] != place)
            {
                place = parent[place] = parent[parent[place]];
            }

            return place;
        }

        // The longest first, so that a place's bounds are those of its longest copy.
        var joined = pairs.OrderByDescending(p => p.A.Statements + p.B.Statements).Select(p => (A: Canonical(p.A), B: Canonical(p.B), Pair: p)).ToList();
        foreach (var (a, b, _) in joined)
        {
            parent[Root(a)] = Root(b);
        }

        var groups = joined.GroupBy(p => Root(p.A)).Select(g =>
        {
            var kind = g.Max(p => p.Pair.Kind);
            var members = new List<DuplicatePlace>();
            foreach (var place in g.SelectMany(p => new[] { p.A, p.B }).Distinct().OrderByDescending(p => p.Statements))
            {
                // Code that is like itself a statement further on is one place, not two.
                if (!members.Any(m => ReferenceEquals(m.Body, place.Body) && m.First <= place.Last && place.First <= m.Last))
                {
                    members.Add(place);
                }
            }

            return new DuplicateGroup(kind, g.Min(p => p.Pair.Similarity), members);
        }).Where(g => g.Places.Count > 1).OrderByDescending(g => g.Statements).ToList();

        var kept = new List<DuplicateGroup>();
        var inside = new Dictionary<DuplicateBody, List<(int Group, DuplicatePlace Place)>>(ReferenceEqualityComparer.Instance);
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var around = group.Places.Select(p => inside.TryGetValue(p.Body, out var larger)
                ? larger.Where(l => l.Place.First <= p.First && l.Place.Last >= p.Last).Select(l => l.Group).ToHashSet()
                : []).ToList();
            if (around.Aggregate((x, y) => [.. x.Intersect(y)]).Count > 0)
            {
                continue;
            }

            foreach (var place in group.Places)
            {
                if (!inside.TryGetValue(place.Body, out var list))
                {
                    inside[place.Body] = list = [];
                }

                list.Add((kept.Count, place));
            }

            kept.Add(group);
        }

        return [.. kept.OrderByDescending(g => (g.Places.Count - 1) * g.Statements)];
    }

    /// <summary>
    /// The names one place has for the other's: a copy renames a variable everywhere, so a name that would stand for two
    /// makes the statement a different one.
    /// </summary>
    private sealed class Renaming
    {
        private readonly Dictionary<string, string> _there = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _back = new(StringComparer.Ordinal);

        public bool Agrees(DuplicateLine a, DuplicateLine b)
        {
            if (a.Shape != b.Shape || a.Names.Length != b.Names.Length)
            {
                return false;
            }

            for (var i = 0; i < a.Names.Length; i++)
            {
                if (_there.TryGetValue(a.Names[i], out var there) ? there != b.Names[i] : _back.ContainsKey(b.Names[i]))
                {
                    return false;
                }

                // Within the statement too: x + y isn't z + z.
                for (var j = 0; j < i; j++)
                {
                    if ((a.Names[j] == a.Names[i]) != (b.Names[j] == b.Names[i]))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        public bool TryMatch(DuplicateLine a, DuplicateLine b)
        {
            if (!Agrees(a, b))
            {
                return false;
            }

            for (var i = 0; i < a.Names.Length; i++)
            {
                _there[a.Names[i]] = b.Names[i];
                _back[b.Names[i]] = a.Names[i];
            }

            return true;
        }
    }
}
