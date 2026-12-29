using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Ai.History;

/// <summary>
/// The lines a turn or a commit added to a file or removed from it, as hashes: enough to say that a commit has a turn's
/// lines without keeping them twice. A line is compared without its whitespace (a formatter moves it), and one with
/// fewer than three letters or digits isn't counted: every file has a <c>}</c>.
/// </summary>
public static class AgentLines
{
    /// <summary>The most lines kept of one side of a file.</summary>
    public const int Max = 5000;

    /// <summary>A line's hash; null when the line says too little.</summary>
    public static long? Hash(string line)
    {
        var letters = 0;
        foreach (var c in line)
        {
            if (char.IsLetterOrDigit(c) && ++letters == 3)
            {
                Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
                SHA256.HashData(MemoryMarshal.AsBytes(LineDiff.WithoutWhitespace(line).AsSpan()), hash);
                return BinaryPrimitives.ReadInt64LittleEndian(hash);
            }
        }

        return null;
    }

    /// <summary>What differs between two texts of a file.</summary>
    public static (HashSet<long> Added, HashSet<long> Removed) Changed(string before, string after)
    {
        var (old, now) = (LineDiff.Lines(before), LineDiff.Lines(after));
        var (added, removed) = (new HashSet<long>(), new HashSet<long>());
        foreach (var op in LineDiff.Diff(old, now))
        {
            if (op.OldIndex < 0 && added.Count < Max && Hash(now[op.NewIndex]) is { } a)
            {
                added.Add(a);
            }
            else if (op.NewIndex < 0 && removed.Count < Max && Hash(old[op.OldIndex]) is { } r)
            {
                removed.Add(r);
            }
        }

        // A line only moved is on both sides.
        var moved = added.Where(removed.Contains).ToList();
        added.ExceptWith(moved);
        removed.ExceptWith(moved);
        return (added, removed);
    }

    public static string? Pack(IReadOnlyCollection<long> lines)
    {
        if (lines.Count == 0)
        {
            return null;
        }

        var bytes = new byte[lines.Count * sizeof(long)];
        var at = 0;
        foreach (var line in lines)
        {
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(at), line);
            at += sizeof(long);
        }

        return Convert.ToBase64String(bytes);
    }

    public static HashSet<long> Unpack(string? packed)
    {
        var lines = new HashSet<long>();
        if (packed is null)
        {
            return lines;
        }

        try
        {
            var bytes = Convert.FromBase64String(packed);
            for (var at = 0; at + sizeof(long) <= bytes.Length; at += sizeof(long))
            {
                lines.Add(BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(at)));
            }
        }
        catch (FormatException)
        {
            // Edited by hand: no lines.
        }

        return lines;
    }

    /// <summary>
    /// Whether a change has another's lines: three of them, or half when it has fewer than six (the user may have edited
    /// the rest first). One common line (<c>return null;</c>) of several, in a file both touched, says nothing.
    /// </summary>
    public static bool Has(HashSet<long> change, HashSet<long> lines) => lines.Count > 0 && lines.Count(change.Contains) >= Math.Min(3, (lines.Count + 1) / 2);
}

/// <summary>A commit's changes to a file, by its lines.</summary>
public sealed record CommitFileLines(string Path, HashSet<long> Added, HashSet<long> Removed);

/// <summary>A commit as the history reads it: its time and its files' lines.</summary>
public sealed record CommitLines(string Hash, DateTimeOffset At, string Subject, IReadOnlyList<CommitFileLines> Files)
{
    /// <summary>The format <see cref="Parse"/> reads, for <c>git log -p --unified=0</c>.</summary>
    public const string Format = "--format=%x00%H %ct %s";

    /// <summary>The commits of a log (or, with no header, one patch: what's staged, with an empty hash).</summary>
    public static IReadOnlyList<CommitLines> Parse(string output)
    {
        var commits = new List<CommitLines>();
        List<CommitFileLines>? files = null;
        CommitFileLines? file = null;
        var hunk = 0; // the lines left in the hunk, so a line of text that looks like a header isn't one
        foreach (var line in output.Split('\n'))
        {
            if (hunk > 0 && line.Length > 0 && line[0] is '+' or '-')
            {
                hunk--;
                if (file is not null && AgentLines.Hash(line[1..]) is { } hash && (line[0] == '+' ? file.Added : file.Removed) is { Count: < AgentLines.Max } side)
                {
                    side.Add(hash);
                }
            }
            else if (line.StartsWith('\0'))
            {
                var parts = line[1..].Split(' ', 3);
                files = [];
                file = null;
                commits.Add(new CommitLines(parts[0], DateTimeOffset.FromUnixTimeSeconds(parts.Length > 1 && long.TryParse(parts[1], out var at) ? at : 0), parts.Length > 2 ? parts[2].TrimEnd('\r') : string.Empty, files));
            }
            else if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                file = null;
            }
            else if (line.StartsWith("--- a/", StringComparison.Ordinal) || line.StartsWith("+++ b/", StringComparison.Ordinal))
            {
                // A deleted file has its name on the --- line only; a renamed one is known by its new name.
                file = new CommitFileLines(line[6..].TrimEnd('\t', '\r'), [], []);
                if (files is null)
                {
                    commits.Add(new CommitLines(string.Empty, default, string.Empty, files = []));
                }

                if (line[0] == '+' && files.Count > 0 && files[^1] is { Added.Count: 0, Removed.Count: 0 })
                {
                    files.RemoveAt(files.Count - 1); // the --- line's name for the same file
                }

                files.Add(file);
            }
            else if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                hunk = Count(line, '-') + Count(line, '+');
            }
        }

        return commits;
    }

    /// <summary>The line count of one side of a hunk's header (<c>@@ -3,2 +3 @@</c>).</summary>
    private static int Count(string header, char side)
    {
        var at = header.IndexOf(' ' + side.ToString(), StringComparison.Ordinal);
        if (at < 0)
        {
            return 0;
        }

        var range = header[(at + 2)..].Split(' ')[0].Split(',');
        return range.Length < 2 ? 1 : int.TryParse(range[1], out var count) ? count : 0;
    }
}
