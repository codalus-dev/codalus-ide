using Codalus.Workbench.Git;

namespace Codalus.Workbench.Ai.Turns;

/// <summary>
/// One change an agent turn made to a file, where it is in the editor's text now (M88b, ADR 0144): <see cref="Change"/>'s
/// lines are the editor's, <see cref="ResultLine"/> the 1-based line of the turn's review (its right side) the change
/// starts at, where the change peek opens.
/// </summary>
public sealed record AgentEdit(LineChange Change, int ResultLine);

/// <summary>
/// Where a turn's changes still to review are in the editor's text (M88b): the review's changes (its left text against its
/// right text) carried through the edits made since (its right text against the editor's). A change line the user has
/// rewritten since isn't marked: it's theirs now.
/// </summary>
public static class AgentEdits
{
    /// <summary>The changes of <paramref name="left"/> → <paramref name="right"/>, placed in <paramref name="current"/>.</summary>
    public static IReadOnlyList<AgentEdit> InCurrent(string left, string right, string current)
    {
        var rightLines = LineDiff.Lines(right);
        var changes = LineDiff.Changes(LineDiff.Lines(left), rightLines);
        if (changes.Count == 0)
        {
            return [];
        }

        // Each line of the right text where it is now, or -1 where it was rewritten or removed (both 1-based).
        var currentLines = LineDiff.Lines(current);
        var map = new int[rightLines.Length + 2];
        if (ReferenceEquals(right, current) || right == current)
        {
            for (var i = 1; i < map.Length; i++)
            {
                map[i] = i;
            }
        }
        else
        {
            Array.Fill(map, -1);
            foreach (var op in LineDiff.Diff(rightLines, currentLines))
            {
                if (op.Kind == ' ')
                {
                    map[op.OldIndex + 1] = op.NewIndex + 1;
                }
            }

            map[rightLines.Length + 1] = currentLines.Length + 1; // the end stays the end
        }

        var edits = new List<AgentEdit>();
        foreach (var change in changes)
        {
            if (change.Kind == LineChangeKind.Deleted)
            {
                // Lines removed right above a line: marked above where that line is now.
                if (change.Line < map.Length && map[change.Line] > 0)
                {
                    edits.Add(new AgentEdit(new LineChange(LineChangeKind.Deleted, map[change.Line], 0), change.Line));
                }

                continue;
            }

            // The run's lines that are still where the agent left them, in runs of the editor's consecutive lines.
            var start = -1;
            var count = 0;
            for (var line = change.Line; line < change.Line + change.Count; line++)
            {
                var now = map[line];
                if (now > 0 && start > 0 && now == start + count)
                {
                    count++;
                    continue;
                }

                if (start > 0)
                {
                    edits.Add(new AgentEdit(new LineChange(change.Kind, start, count), change.Line));
                }

                (start, count) = now > 0 ? (now, 1) : (-1, 0);
            }

            if (start > 0)
            {
                edits.Add(new AgentEdit(new LineChange(change.Kind, start, count), change.Line));
            }
        }

        return edits;
    }
}
