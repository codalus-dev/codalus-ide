using System.Globalization;
using System.Text;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Ai.Turns;

/// <summary>A file a turn added, modified or deleted (git's status letter: <c>A</c>, <c>M</c>, <c>D</c>).</summary>
public sealed record CheckpointChange(string Path, char Status);

/// <summary>
/// The checkpoints of a workspace's agent turns (M88, ADR 0144): a Git folder of its own in the user's state, never the
/// repository's, whose work tree is the workspace. A checkpoint is a tree (<c>git add -A</c> into its own index, then
/// <c>git write-tree</c>), so it follows the workspace's <c>.gitignore</c> files, works in a folder that isn't a
/// repository, and adds nothing to the repository's history or refs. Each kept tree has a ref (<c>refs/turns/…</c>), so
/// a prune drops what no turn needs. One operation at a time; git is the user's CLI, one process per operation.
/// </summary>
public sealed class AgentCheckpoints : IDisposable
{
    private static readonly UTF8Encoding s_utf8 = new(false);
    private readonly GitService _git;
    private readonly IReadOnlyList<string> _exclude;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _ready;

    /// <param name="git">Runs the user's git.</param>
    /// <param name="folder">The store's folder (its Git folder and index).</param>
    /// <param name="workspaceRoot">The workspace, the store's work tree.</param>
    /// <param name="exclude">Patterns (gitignore's form) never kept: files that hold secrets, <c>ai.exclude</c>.</param>
    public AgentCheckpoints(GitService git, string folder, string workspaceRoot, IReadOnlyList<string> exclude)
    {
        _git = git;
        Folder = folder;
        WorkspaceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        _exclude = exclude;
    }

    public string Folder { get; }

    public string WorkspaceRoot { get; }

    private string GitFolder => Path.Combine(Folder, "git");

    private Dictionary<string, string> Environment => new(StringComparer.Ordinal)
    {
        ["GIT_DIR"] = GitFolder,
        ["GIT_WORK_TREE"] = WorkspaceRoot,
        ["GIT_INDEX_FILE"] = Path.Combine(Folder, "index"),

        // The user's global settings stay out of the store's work (hooks, filters, an fsmonitor, signing).
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_CONFIG_GLOBAL"] = Path.Combine(Folder, "empty.gitconfig"),

        // Nor settings in the IDE's own environment (a GIT_CONFIG_COUNT whose keys aren't all there stops every git
        // command: found in QA, under a sandbox that passed the count and dropped the keys).
        ["GIT_CONFIG_COUNT"] = "0",
        ["GIT_CONFIG_PARAMETERS"] = "",
        ["GIT_AUTHOR_NAME"] = "Codalus",
        ["GIT_AUTHOR_EMAIL"] = "checkpoints@codalus.invalid",
        ["GIT_COMMITTER_NAME"] = "Codalus",
        ["GIT_COMMITTER_EMAIL"] = "checkpoints@codalus.invalid",
    };

    /// <summary>A checkpoint of the workspace as it is now: the id of its tree.</summary>
    public async Task<string> SnapshotAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureAsync(cancellationToken).ConfigureAwait(false);

            // An unreadable file (locked on Windows) is left as it was in the last checkpoint rather than failing it.
            await RunAsync(["add", "-A", "--ignore-errors", "--", "."], cancellationToken, check: false).ConfigureAwait(false);
            return Text(await RunAsync(["write-tree"], cancellationToken).ConfigureAwait(false)).Trim();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The files that differ from <paramref name="from"/> to <paramref name="to"/> (two trees), by path.</summary>
    public async Task<IReadOnlyList<CheckpointChange>> ChangesAsync(string from, string to, CancellationToken cancellationToken)
    {
        if (from == to)
        {
            return [];
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureAsync(cancellationToken).ConfigureAwait(false);
            var output = Text(await RunAsync(["diff-tree", "-r", "-z", "--no-renames", "--name-status", from, to], cancellationToken).ConfigureAwait(false));
            var parts = output.Split('\0');
            var changes = new List<CheckpointChange>();
            for (var i = 0; i + 1 < parts.Length; i += 2)
            {
                if (parts[i].Length > 0)
                {
                    changes.Add(new CheckpointChange(parts[i + 1], parts[i][0]));
                }
            }

            return [.. changes.OrderBy(c => c.Path, StringComparer.Ordinal)];
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A file's bytes in a checkpoint (or a blob's, by its id with no path); null when it isn't there.</summary>
    public async Task<byte[]?> ReadAsync(string tree, string? path, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureAsync(cancellationToken).ConfigureAwait(false);
            var (code, output, _) = await _git.RunBytesAsync(WorkspaceRoot, ["cat-file", "blob", path is null ? tree : tree + ":" + path], Environment, null, readOnly: true, cancellationToken).ConfigureAwait(false);
            return code == 0 ? output : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Keeps <paramref name="content"/> in the store: the id of its blob (a review's text, kept with its turn).</summary>
    public async Task<string> WriteBlobAsync(byte[] content, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureAsync(cancellationToken).ConfigureAwait(false);
            return Text(await RunAsync(["hash-object", "-w", "--stdin"], cancellationToken, input: content).ConfigureAwait(false)).Trim();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The objects a turn needs, under <c>refs/turns/&lt;name&gt;/…</c>, so a prune keeps them: each named id points at a
    /// tree or a blob. Replaces the turn's refs.
    /// </summary>
    public async Task KeepAsync(string turn, IReadOnlyDictionary<string, string> objects, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureAsync(cancellationToken).ConfigureAwait(false);
            var commands = new StringBuilder();
            foreach (var (name, id) in objects)
            {
                commands.Append(CultureInfo.InvariantCulture, $"update refs/turns/{turn}/{name} {id}\n");
            }

            await RunAsync(["update-ref", "--stdin"], cancellationToken, input: s_utf8.GetBytes(commands.ToString())).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Drops the turns' refs and, with <paramref name="collect"/>, every object no other turn needs (<c>git gc --prune=now</c>).</summary>
    public async Task PruneAsync(IReadOnlyCollection<string> turns, CancellationToken cancellationToken, bool collect = true)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(GitFolder))
            {
                return;
            }

            var refs = Text(await RunAsync(["for-each-ref", "--format=%(refname)", "refs/turns/"], cancellationToken).ConfigureAwait(false))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var commands = new StringBuilder();
            foreach (var name in refs.Where(r => turns.Contains(r.Split('/')[2])))
            {
                commands.Append(CultureInfo.InvariantCulture, $"delete {name}\n");
            }

            if (commands.Length > 0)
            {
                await RunAsync(["update-ref", "--stdin"], cancellationToken, input: s_utf8.GetBytes(commands.ToString())).ConfigureAwait(false);
            }

            if (collect)
            {
                await RunAsync(["gc", "--prune=now", "--quiet"], cancellationToken, check: false).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The store's size on the disk, in bytes.</summary>
    public long Size()
    {
        try
        {
            return Directory.Exists(Folder) ? new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private async Task EnsureAsync(CancellationToken cancellationToken)
    {
        if (_ready && Directory.Exists(GitFolder))
        {
            return;
        }

        Directory.CreateDirectory(Folder);
        await File.WriteAllTextAsync(Path.Combine(Folder, "empty.gitconfig"), string.Empty, cancellationToken).ConfigureAwait(false);
        if (!File.Exists(Path.Combine(GitFolder, "HEAD")))
        {
            await RunAsync(["init", "-q"], cancellationToken).ConfigureAwait(false);
        }

        foreach (var (key, value) in new[]
        {
            ("core.autocrlf", "false"), ("core.safecrlf", "false"), ("core.fsmonitor", "false"), ("core.longpaths", "true"),
            ("core.quotepath", "false"), ("core.hooksPath", OperatingSystem.IsWindows() ? "NUL" : "/dev/null"), ("gc.auto", "0"), ("maintenance.auto", "false"),
            ("advice.addEmbeddedRepo", "false"), ("advice.addIgnoredFile", "false"),
        })
        {
            await RunAsync(["config", key, value], cancellationToken).ConfigureAwait(false);
        }

        // The repository's own Git folder, and what is never kept.
        var info = Path.Combine(GitFolder, "info");
        Directory.CreateDirectory(info);
        await File.WriteAllLinesAsync(Path.Combine(info, "exclude"), [".git", .. _exclude], cancellationToken).ConfigureAwait(false);
        _ready = true;
    }

    private async Task<byte[]> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken, bool check = true, byte[]? input = null)
    {
        var (code, output, error) = await _git.RunBytesAsync(WorkspaceRoot, arguments, Environment, input, readOnly: true, cancellationToken).ConfigureAwait(false);
        if (check && code != 0)
        {
            throw new GitException(error.Trim().Length > 0 ? error.Trim() : $"git {arguments[0]} failed (exit code {code.ToString(CultureInfo.InvariantCulture)}).", code);
        }

        return output;
    }

    private static string Text(byte[] bytes) => s_utf8.GetString(bytes);

    public void Dispose() => _gate.Dispose();
}
