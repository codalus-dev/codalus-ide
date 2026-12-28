using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Ai.Turns;

/// <summary>
/// A file a turn changed, as it is reviewed (M88, ADR 0144): the review compares a left text, the turn's version before
/// it plus what was kept, with a right text, the turn's version after it less what was undone. Keep moves a change into
/// the left text; Undo takes it out of the right text and out of the file. The file is reviewed when both are the same.
/// </summary>
public sealed class AgentTurnFile
{
    public required string Path { get; init; }

    /// <summary>Git's letter: <c>A</c> (the turn created it), <c>M</c>, <c>D</c> (the turn deleted it).</summary>
    public char Status { get; init; }

    /// <summary>The left text's blob when Keep changed it (null: the turn's version before; empty: no file).</summary>
    public string? Base { get; set; }

    /// <summary>The right text's blob when Undo changed it (null: the turn's version after; empty: no file).</summary>
    public string? Result { get; set; }

    public bool Reviewed { get; set; }
}

/// <summary>One agent turn: from the prompt to the answer (M88, D81), with the checkpoints on either side.</summary>
public sealed class AgentTurn
{
    public required string Id { get; init; }

    /// <summary>Where it ran: an AI Console tab (<c>console:…</c>), AI Chat (<c>chat</c>), or a rewind (<c>rewind</c>).</summary>
    public required string Source { get; init; }

    /// <summary>What the window shows for its source: "Claude (AI Console)", "AI Chat".</summary>
    public required string SourceTitle { get; init; }

    public string? Agent { get; init; }

    /// <summary>The prompt's first line, when it is known (an ACP prompt, Claude's hook); null otherwise.</summary>
    public string? Prompt { get; set; }

    public DateTimeOffset Started { get; init; }

    public DateTimeOffset? Ended { get; set; }

    /// <summary>The checkpoint before the turn (a tree).</summary>
    public required string Before { get; init; }

    /// <summary>The checkpoint after it; null while it runs.</summary>
    public string? After { get; set; }

    public List<AgentTurnFile> Files { get; set; } = [];

    [JsonIgnore]
    public bool IsRunning => After is null;

    [JsonIgnore]
    public bool IsReviewed => After is not null && Files.All(f => f.Reviewed);
}

/// <summary>A merge Undo or Rewind couldn't do alone: the user's later edits overlap the agent's change (D81 (5)).</summary>
/// <param name="Path">The file, relative to the workspace.</param>
/// <param name="Base">The text the agent left (the merge's base).</param>
/// <param name="Current">The file as it is now (yours).</param>
/// <param name="Target">The text Undo or Rewind puts back (theirs).</param>
/// <param name="Merged">The merge with conflict markers.</param>
public sealed record AgentTurnConflict(string Path, string Base, string Current, string Target, string Merged);

/// <summary>Reads and writes the workspace's files for the turns: through an open editor's text where there is one.</summary>
public interface IAgentTurnFiles
{
    /// <summary>The file's bytes now (an open editor's text, encoded as its file); null when there is no file.</summary>
    Task<byte[]?> ReadAsync(string path, CancellationToken cancellationToken);

    /// <summary>Writes the file (null: deletes it).</summary>
    Task WriteAsync(string path, byte[]? content, CancellationToken cancellationToken);

    /// <summary>
    /// Lets the user merge a conflict (the merge editor): the text to write, or null when they gave up, which leaves
    /// the file and the turn as they were. A conflict with no <see cref="AgentTurnConflict.Merged"/> text can't be
    /// merged (a binary file, a file one side deleted): any text answers "put the restored version back".
    /// </summary>
    Task<string?> ResolveAsync(AgentTurnConflict conflict, CancellationToken cancellationToken);
}

/// <summary>
/// The agent turns of one workspace (M88, ADR 0144): a checkpoint before each turn and after it, the files it changed,
/// their review (Keep and Undo, per change or per file), and Rewind to before any turn. Undo and Rewind merge three ways
/// (D81 (5)): the base is what the agent left, so the user's later edits stay, and an overlap asks. Kept in the user's
/// state (<c>agent-turns/&lt;hash of the folder&gt;/</c>): the list in <c>turns.json</c>, the checkpoints in a Git folder of
/// their own. Turns older than <see cref="MaxAge"/> go, and the oldest go first while the store is over
/// <see cref="MaxBytes"/> (D81 (6)). Thread-safe.
/// </summary>
public sealed class AgentTurns : IDisposable
{
    /// <summary>Turns are checkpointed and listed (on by default, D81).</summary>
    public const string EnabledSetting = "ai.turns.enabled";

    /// <summary>How many days a turn is kept (30 by default).</summary>
    public const string KeepDaysSetting = "ai.turns.keepDays";

    /// <summary>The most a workspace's checkpoints take on the disk, in megabytes (1,024 by default).</summary>
    public const string MaxSizeSetting = "ai.turns.maxSizeMB";

    /// <summary>
    /// Folders a build or a restore writes, never checkpointed, whatever the <c>.gitignore</c> says: a folder with no
    /// ignore file listed the IDE's own design-time build output as a turn's changes (found in QA).
    /// </summary>
    public static readonly IReadOnlyList<string> BuildOutput = ["bin/", "obj/", ".vs/", "node_modules/", "TestResults/"];

    /// <summary>The source of the turns Rewind records, so a rewind can be undone too.</summary>
    public const string RewindSource = "rewind";

    private static readonly UTF8Encoding s_strictUtf8 = new(false, true);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _file;
    private readonly List<AgentTurn> _turns;

    public AgentTurns(GitService git, string stateFolder, string workspaceRoot, IReadOnlyList<string> exclude)
    {
        WorkspaceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        Folder = Path.Combine(stateFolder, "agent-turns", FolderName(WorkspaceRoot));
        _file = Path.Combine(Folder, "turns.json");
        Checkpoints = new AgentCheckpoints(git, Path.Combine(Folder, "store"), WorkspaceRoot, [.. BuildOutput, .. exclude]);
        _turns = Read(_file);
    }

    public string WorkspaceRoot { get; }

    public string Folder { get; }

    public AgentCheckpoints Checkpoints { get; }

    public TimeSpan MaxAge { get; set; } = TimeSpan.FromDays(30);

    public long MaxBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>The clock, for tests.</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;

    /// <summary>A turn began, ended, or its review changed (on any thread).</summary>
    public event EventHandler? Changed;

    /// <summary>The turns, oldest first.</summary>
    public IReadOnlyList<AgentTurn> Turns
    {
        get
        {
            lock (_turns)
            {
                return [.. _turns];
            }
        }
    }

    public AgentTurn? Find(string id) => Turns.FirstOrDefault(t => t.Id == id);

    /// <summary>
    /// A turn of <paramref name="source"/> begins: the checkpoint before it. A turn of the same source that hasn't ended
    /// ends first (a CLI that says only when a turn begins).
    /// </summary>
    public async Task<AgentTurn> BeginAsync(string source, string sourceTitle, string? agent, string? prompt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var before = await Checkpoints.SnapshotAsync(cancellationToken).ConfigureAwait(false);
            if (Turns.LastOrDefault(t => t.Source == source && t.IsRunning) is { } open)
            {
                await EndLockedAsync(open, before, cancellationToken).ConfigureAwait(false);
            }

            var turn = new AgentTurn
            {
                Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
                Source = source,
                SourceTitle = sourceTitle,
                Agent = agent,
                Prompt = FirstLine(prompt),
                Started = Now(),
                Before = before,
            };
            lock (_turns)
            {
                _turns.Add(turn);
            }

            await Checkpoints.KeepAsync(turn.Id, new Dictionary<string, string> { ["before"] = before }, cancellationToken).ConfigureAwait(false);
            Save();
            return turn;
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The running turn of <paramref name="source"/> ends: the checkpoint after it. Nothing when none runs.</summary>
    public async Task<AgentTurn?> EndAsync(string source, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Turns.LastOrDefault(t => t.Source == source && t.IsRunning) is not { } open)
            {
                return null;
            }

            var after = await Checkpoints.SnapshotAsync(cancellationToken).ConfigureAwait(false);
            return await EndLockedAsync(open, after, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether a turn of <paramref name="source"/> is running.</summary>
    public bool IsRunning(string source) => Turns.Any(t => t.Source == source && t.IsRunning);

    /// <summary>
    /// The files a running turn changed so far (a checkpoint now, compared with the one before it); an ended turn's
    /// files as they are.
    /// </summary>
    public async Task<IReadOnlyList<CheckpointChange>> ChangesSoFarAsync(AgentTurn turn, CancellationToken cancellationToken)
    {
        if (!turn.IsRunning)
        {
            return [.. turn.Files.Select(f => new CheckpointChange(f.Path, f.Status))];
        }

        var now = await Checkpoints.SnapshotAsync(cancellationToken).ConfigureAwait(false);
        return await Checkpoints.ChangesAsync(turn.Before, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The newest ended turn that changed a file (a path under the workspace) and has changes to it still to review, with
    /// that file's entry (M88b: what the editor marks). Null when none has, or the path is outside the workspace.
    /// </summary>
    public (AgentTurn Turn, AgentTurnFile File)? PendingFor(string path)
    {
        if (RelativePath(path) is not { } relative)
        {
            return null;
        }

        var turns = Turns;
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            if (turns[i] is { IsRunning: false } turn && turn.Files.FirstOrDefault(f => !f.Reviewed && string.Equals(f.Path, relative, PathComparison)) is { } file)
            {
                return (turn, file);
            }
        }

        return null;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>A path of this system as Git names it in the workspace; null outside it.</summary>
    private string? RelativePath(string path)
    {
        var relative = Path.GetRelativePath(WorkspaceRoot, path).Replace('\\', '/');
        return relative.StartsWith("../", StringComparison.Ordinal) || relative == ".." || Path.IsPathRooted(relative) ? null : relative;
    }

    /// <summary>
    /// A file's text before <paramref name="turn"/> (a full path): empty when the turn created it, null when the checkpoint
    /// can't say (a file it leaves out, one outside the workspace, not UTF-8 text).
    /// </summary>
    public async Task<string?> TextBeforeAsync(AgentTurn turn, string path, CancellationToken cancellationToken)
    {
        if (RelativePath(path) is not { } relative)
        {
            return null;
        }

        var bytes = await Checkpoints.ReadAsync(turn.Before, relative, cancellationToken).ConfigureAwait(false);
        if (bytes is null)
        {
            // Not there by that name: created since, named in another case (Windows, macOS), or left out of the checkpoints.
            var change = (await ChangesSoFarAsync(turn, cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => string.Equals(c.Path, relative, PathComparison));
            if (change is null)
            {
                return null;
            }

            bytes = change.Status == 'A' ? [] : await Checkpoints.ReadAsync(turn.Before, change.Path, cancellationToken).ConfigureAwait(false);
        }

        return bytes is null ? null : AsText(bytes);
    }

    /// <summary>
    /// A turn's file (<see cref="AgentTurnFile.Path"/>, Git's, with <c>/</c>) as a path of this system, as the editors
    /// name it: with the slashes left in it on Windows, an Undo didn't find the open editor and wrote the disk under it.
    /// </summary>
    public string FullPath(string path) => Path.GetFullPath(path, WorkspaceRoot);

    /// <summary>The review's two sides of a file: the left text's bytes and the right text's (null: no file).</summary>
    public async Task<(byte[]? Left, byte[]? Right)> ReviewAsync(AgentTurn turn, AgentTurnFile file, CancellationToken cancellationToken)
    {
        var left = await SideAsync(file.Base, turn.Before, file.Path, cancellationToken).ConfigureAwait(false);
        var right = await SideAsync(file.Result, turn.After ?? throw new InvalidOperationException("The turn is running."), file.Path, cancellationToken).ConfigureAwait(false);
        return (left, right);
    }

    /// <summary>
    /// Keep: <paramref name="left"/> becomes the review's left text (the whole right text for Keep File, or the left
    /// text with one change taken in). The file isn't touched.
    /// </summary>
    public async Task KeepAsync(AgentTurn turn, AgentTurnFile file, byte[]? left, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            file.Base = left is null ? string.Empty : await Checkpoints.WriteBlobAsync(left, cancellationToken).ConfigureAwait(false);
            await AfterReviewLockedAsync(turn, file, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Undo: <paramref name="right"/> becomes the review's right text (the left text for Undo File, or the right text with
    /// one change taken out), and the file follows: merged three ways with what the agent left as the base, so the
    /// user's edits since stay; an overlap goes to <see cref="IAgentTurnFiles.ResolveAsync"/>. False when the user gave
    /// up a merge (nothing changed).
    /// </summary>
    public async Task<bool> UndoAsync(AgentTurn turn, AgentTurnFile file, byte[]? right, IAgentTurnFiles files, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (_, agent) = await ReviewAsync(turn, file, cancellationToken).ConfigureAwait(false);
            if (!await PutBackAsync(file.Path, agent, right, files, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            file.Result = right is null ? string.Empty : await Checkpoints.WriteBlobAsync(right, cancellationToken).ConfigureAwait(false);
            await AfterReviewLockedAsync(turn, file, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Rewind: the workspace back to how it was before <paramref name="turn"/>, recorded as a turn of its own (so it can be
    /// undone or rewound in turn). Every file a turn changed since is merged back three ways (the agents' last
    /// checkpoint as the base, so the user's own edits stay); files no turn since changed aren't touched. False when the
    /// user gave up a merge: the files already put back stay, and the rewind's turn lists them.
    /// </summary>
    public async Task<bool> RewindAsync(AgentTurn turn, string sourceTitle, IAgentTurnFiles files, CancellationToken cancellationToken)
    {
        var rewind = await BeginAsync(RewindSource, sourceTitle, null, turn.Prompt, cancellationToken).ConfigureAwait(false);
        var completed = true;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // What the agents left: the last ended turn's checkpoint after it (the rewind's own before, if none).
            var since = Turns.Where(t => t.Started >= turn.Started && t.Id != rewind.Id && t.After is not null).ToList();
            var agentsLeft = since.Count > 0 ? since[^1].After! : rewind.Before;
            var touched = since.SelectMany(t => t.Files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
            foreach (var change in (await Checkpoints.ChangesAsync(turn.Before, agentsLeft, cancellationToken).ConfigureAwait(false)).Where(c => touched.Contains(c.Path)))
            {
                var target = await Checkpoints.ReadAsync(turn.Before, change.Path, cancellationToken).ConfigureAwait(false);
                var left = await Checkpoints.ReadAsync(agentsLeft, change.Path, cancellationToken).ConfigureAwait(false);
                if (!await PutBackAsync(change.Path, left, target, files, cancellationToken).ConfigureAwait(false))
                {
                    completed = false;
                    break;
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        if (await EndAsync(RewindSource, cancellationToken).ConfigureAwait(false) is { } ended)
        {
            // Rewinding is the user's choice: nothing to review in it.
            foreach (var file in ended.Files)
            {
                file.Reviewed = true;
            }

            Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return completed;
    }

    /// <summary>Drops the turns older than <see cref="MaxAge"/>, then the oldest while the store is over <see cref="MaxBytes"/>.</summary>
    public async Task PruneAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cutoff = Now() - MaxAge;
            var gone = Turns.Where(t => !t.IsRunning && (t.Ended ?? t.Started) < cutoff).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            if (gone.Count > 0)
            {
                await DropLockedAsync(gone, cancellationToken).ConfigureAwait(false);
            }

            while (Checkpoints.Size() > MaxBytes && Turns.FirstOrDefault(t => !t.IsRunning) is { } oldest)
            {
                await DropLockedAsync(new HashSet<string>(StringComparer.Ordinal) { oldest.Id }, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Forgets every turn and deletes the checkpoints (Clear Agent Changes).</summary>
    public async Task ClearAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DropLockedAsync(Turns.Where(t => !t.IsRunning).Select(t => t.Id).ToHashSet(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A text's bytes decoded, when they are UTF-8 (a byte order mark stays, as U+FEFF); null for any other bytes.</summary>
    public static string? AsText(byte[]? bytes)
    {
        if (bytes is null)
        {
            return string.Empty;
        }

        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            return null;
        }

        try
        {
            return s_strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>A text as the bytes <see cref="AsText"/> read it from.</summary>
    public static byte[] AsBytes(string text) => new UTF8Encoding(false).GetBytes(text);

    private async Task<AgentTurn> EndLockedAsync(AgentTurn turn, string after, CancellationToken cancellationToken)
    {
        var changes = await Checkpoints.ChangesAsync(turn.Before, after, cancellationToken).ConfigureAwait(false);
        turn.After = after;
        turn.Ended = Now();
        turn.Files = [.. changes.Select(c => new AgentTurnFile { Path = c.Path, Status = c.Status })];
        if (changes.Count == 0)
        {
            // A turn that changed nothing isn't listed.
            await DropLockedAsync(new HashSet<string>(StringComparer.Ordinal) { turn.Id }, cancellationToken, prune: false).ConfigureAwait(false);
            return turn;
        }

        await Checkpoints.KeepAsync(turn.Id, new Dictionary<string, string> { ["before"] = turn.Before, ["after"] = after }, cancellationToken).ConfigureAwait(false);
        Save();
        return turn;
    }

    private async Task AfterReviewLockedAsync(AgentTurn turn, AgentTurnFile file, CancellationToken cancellationToken)
    {
        var (left, right) = await ReviewAsync(turn, file, cancellationToken).ConfigureAwait(false);
        file.Reviewed = Same(left, right);
        var keep = new Dictionary<string, string> { ["before"] = turn.Before, ["after"] = turn.After! };
        foreach (var (f, i) in turn.Files.Select((f, i) => (f, i)))
        {
            if (f.Base is { Length: > 0 } b)
            {
                keep["base" + i.ToString(CultureInfo.InvariantCulture)] = b;
            }

            if (f.Result is { Length: > 0 } r)
            {
                keep["result" + i.ToString(CultureInfo.InvariantCulture)] = r;
            }
        }

        await Checkpoints.KeepAsync(turn.Id, keep, cancellationToken).ConfigureAwait(false);
        Save();
    }

    /// <summary>
    /// Puts <paramref name="target"/> back in the file where <paramref name="agent"/> is what the agent left: as it is
    /// when the file is still the agent's, else merged three ways (a binary file, or a file the user deleted or created,
    /// can't be merged: the user picks). False when the user gave up.
    /// </summary>
    private static async Task<bool> PutBackAsync(string path, byte[]? agent, byte[]? target, IAgentTurnFiles files, CancellationToken cancellationToken)
    {
        var current = await files.ReadAsync(path, cancellationToken).ConfigureAwait(false);
        if (Same(current, target))
        {
            return true;
        }

        if (Same(current, agent))
        {
            await files.WriteAsync(path, target, cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (AsText(agent) is { } @base && AsText(current) is { } ours && AsText(target) is { } theirs && current is not null && target is not null)
        {
            var merged = ThreeWayMerge.Merge(@base, ours, theirs, "current", "agent", "restored");
            if (ThreeWayMerge.ConflictLabels(merged) is null)
            {
                await files.WriteAsync(path, AsBytes(merged), cancellationToken).ConfigureAwait(false);
                return true;
            }

            if (await files.ResolveAsync(new AgentTurnConflict(path, @base, ours, theirs, merged), cancellationToken).ConfigureAwait(false) is not { } resolved)
            {
                return false;
            }

            await files.WriteAsync(path, AsBytes(resolved), cancellationToken).ConfigureAwait(false);
            return true;
        }

        // Not text, or the file is gone or new on one side: the user's version or the restored one, as a whole.
        var choice = await files.ResolveAsync(
            new AgentTurnConflict(path, AsText(agent) ?? string.Empty, AsText(current) ?? string.Empty, AsText(target) ?? string.Empty, string.Empty),
            cancellationToken).ConfigureAwait(false);
        if (choice is null)
        {
            return false;
        }

        await files.WriteAsync(path, target, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<byte[]?> SideAsync(string? blob, string tree, string path, CancellationToken cancellationToken) => blob switch
    {
        null => await Checkpoints.ReadAsync(tree, path, cancellationToken).ConfigureAwait(false),
        { Length: 0 } => null,
        _ => await Checkpoints.ReadAsync(blob, null, cancellationToken).ConfigureAwait(false),
    };

    private async Task DropLockedAsync(HashSet<string> ids, CancellationToken cancellationToken, bool prune = true)
    {
        lock (_turns)
        {
            _turns.RemoveAll(t => ids.Contains(t.Id));
        }

        Save();
        if (ids.Count > 0)
        {
            await Checkpoints.PruneAsync([.. ids], cancellationToken, collect: prune).ConfigureAwait(false);
        }
    }

    private static bool Same(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    private static string? FirstLine(string? text) =>
        text?.Split('\n', 2)[0].Trim() is { Length: > 0 } line ? (line.Length > 200 ? line[..200] + "…" : line) : null;

    private static string FolderName(string root) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsLinux() ? root : root.ToUpperInvariant())))[..16].ToLowerInvariant();

    private void Save()
    {
        List<AgentTurn> turns;
        lock (_turns)
        {
            turns = [.. _turns];
        }

        try
        {
            Directory.CreateDirectory(Folder);
            var temporary = _file + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new AgentTurnsFile(WorkspaceRoot, turns), AgentTurnsJson.Default.AgentTurnsFile));
            File.Move(temporary, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not kept: the window still lists them until the IDE closes.
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
        Checkpoints.Dispose();
    }

    private static List<AgentTurn> Read(string file)
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize(File.ReadAllText(file), AgentTurnsJson.Default.AgentTurnsFile) is { Turns: { } turns })
            {
                // A turn that was running when the IDE closed never ended: its checkpoint before is all there is.
                return [.. turns.Where(t => t.After is not null && t.Id is { Length: > 0 })];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable: no turns.
        }

        return [];
    }
}

internal sealed record AgentTurnsFile(string Workspace, List<AgentTurn> Turns);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentTurnsFile))]
internal sealed partial class AgentTurnsJson : JsonSerializerContext;
