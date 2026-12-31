using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Codalus.Workbench.Ai.Turns;
using Codalus.Workbench.Git;

namespace Codalus.Workbench.Ai.History;

/// <summary>
/// The agent sessions of one workspace, kept once they end (M92, ADR 0160): each turn's prompt, the files it read and
/// changed, the commands and tools it ran, and the texts of what it changed; never the agent's own words. In the user's
/// state (<c>agent-history/&lt;hash of the folder&gt;/</c>): a file per session, the texts in a Git folder of their own,
/// and which commits have which turns' changes.
/// <para>
/// A commit is linked by its lines, whoever made it (the IDE, a terminal, the agent) and again after an amend or a
/// rebase, which make a new commit with the same lines. Nothing is written to the repository. A session stays while a
/// commit has its changes; the others go after <see cref="KeepUnlinked"/>. Thread-safe.
/// </para>
/// </summary>
public sealed class AgentHistory : IDisposable
{
    /// <summary>Sessions are kept (on by default).</summary>
    public const string EnabledSetting = "ai.history.enabled";

    /// <summary>How many days a session stays that no commit links to (90 by default).</summary>
    public const string KeepDaysSetting = "ai.history.keepDays";

    /// <summary>A commit made in the IDE names its sessions in its message (off by default).</summary>
    public const string CommitLineSetting = "ai.history.commitLine";

    /// <summary>The line's name in a commit message (a Git trailer).</summary>
    public const string CommitLineName = "Agent-Session";

    /// <summary>The most steps kept of a turn; the rest are counted.</summary>
    public const int MaxSteps = 1000;

    /// <summary>The most files of a turn whose texts are kept, and the longest text.</summary>
    private const int MaxFiles = 200;
    private const int MaxFileBytes = 1024 * 1024;
    private const int MaxPrompt = 20_000;
    private const int MaxTarget = 400;

    /// <summary>The most commits read at once (a pull of a year's work isn't an agent's).</summary>
    private const int MaxCommits = 300;

    private static readonly StringComparer s_paths = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private readonly GitService _git;
    private readonly AgentCheckpoints _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private readonly List<AgentSession> _sessions = [];
    private readonly Dictionary<string, Running> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentSession> _open = new(StringComparer.Ordinal);
    private readonly HashSet<Running> _keeping = [];
    private AgentHistoryLinks _links = new();
    private bool _loaded;

    /// <summary>A turn that runs, or just ended and isn't kept yet.</summary>
    public sealed class Running
    {
        internal Running(AgentSession session, AgentHistoryTurn turn) => (Session, Turn) = (session, turn);

        internal AgentSession Session { get; }

        internal AgentHistoryTurn Turn { get; }
    }

    public AgentHistory(GitService git, string stateFolder, string workspaceRoot)
    {
        _git = git;
        WorkspaceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsLinux() ? WorkspaceRoot : WorkspaceRoot.ToUpperInvariant())))[..16].ToLowerInvariant();
        Folder = Path.Combine(stateFolder, "agent-history", name);
        _store = new AgentCheckpoints(git, Path.Combine(Folder, "store"), WorkspaceRoot, []);
    }

    public string WorkspaceRoot { get; }

    public string Folder { get; }

    public TimeSpan KeepUnlinked { get; set; } = TimeSpan.FromDays(90);

    /// <summary>The clock, for tests.</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;

    /// <summary>A session was added, went on, was linked to a commit or went (on any thread).</summary>
    public event EventHandler? Changed;

    private string SessionsFolder => Path.Combine(Folder, "sessions");

    private string LinksFile => Path.Combine(Folder, "commits.json");

    /// <summary>The kept sessions, the one used last first; empty until <see cref="LoadAsync"/>.</summary>
    public IReadOnlyList<AgentSession> Sessions
    {
        get
        {
            lock (_lock)
            {
                return [.. _sessions.Where(s => s.Turns.Count > 0).OrderByDescending(s => s.LastUsed)];
            }
        }
    }

    /// <summary>Reads the kept sessions, once. Any other call does it first.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ---------------------------------------------------------------- recording

    /// <summary>
    /// A turn of <paramref name="source"/> (a console, AI Chat) begins. It goes on with the source's session, or the kept
    /// one of the same <paramref name="conversation"/> (resumed after a restart), else a new one.
    /// </summary>
    /// <param name="cli">The agent's name in <c>ai.agents</c> when its CLI can resume the conversation.</param>
    public void Begin(string source, string title, string? agent, string? conversation, string? prompt, string? cli = null)
    {
        lock (_lock)
        {
            _running.Remove(source);
            if (!_open.TryGetValue(source, out var session))
            {
                session = (conversation is null ? null : _sessions.Find(s => s.Conversation == conversation && s.Agent == agent))
                    ?? new AgentSession { Id = NewId(), Title = title, Agent = agent, Cli = cli, Conversation = conversation, Started = Now() };
                _open[source] = session;
            }

            _running[source] = new Running(session, new AgentHistoryTurn { Id = NewId(), Prompt = Prompt(prompt), Started = Now() });
        }
    }

    /// <summary>What the running turn of a source did; the same step again right after isn't another one.</summary>
    public void Step(string source, AgentStepKind kind, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        lock (_lock)
        {
            if (_running.TryGetValue(source, out var running))
            {
                Add(running.Turn, new AgentStep(kind, Target(kind, target), Now()));
            }
        }
    }

    /// <summary>Whether a turn of <paramref name="source"/> is running.</summary>
    public bool IsRunning(string source)
    {
        lock (_lock)
        {
            return _running.ContainsKey(source);
        }
    }

    /// <summary>The running turn of a source ends, to be kept with <see cref="KeepAsync"/>: the next one may begin meanwhile. Null when none runs.</summary>
    public Running? Take(string source)
    {
        lock (_lock)
        {
            if (!_running.Remove(source, out var running))
            {
                return null;
            }

            running.Turn.Ended = Now();
            _keeping.Add(running);
            return running;
        }
    }

    /// <summary>Ends and keeps the running turn of a source, with what Agent Changes recorded of it.</summary>
    public Task EndAsync(string source, AgentTurn? recorded, AgentCheckpoints? checkpoints, CancellationToken cancellationToken) =>
        Take(source) is { } running ? KeepAsync(running, ChangesOf(recorded, checkpoints), sinceStart: false, cancellationToken) : Task.CompletedTask;

    /// <summary>What Agent Changes recorded of a turn, as <see cref="KeepAsync"/> takes it.</summary>
    public static IReadOnlyList<AgentChangedFile> ChangesOf(AgentTurn? recorded, AgentCheckpoints? checkpoints) =>
        recorded is not { After: { } after } || checkpoints is null ? [] : [.. recorded.Files.Select(f => new AgentChangedFile(f.Path, f.Status, async ct => (
            f.Status == 'A' ? null : await checkpoints.ReadAsync(recorded.Before, f.Path, ct).ConfigureAwait(false),
            f.Status == 'D' ? null : await checkpoints.ReadAsync(after, f.Path, ct).ConfigureAwait(false))))];

    /// <summary>
    /// Keeps an ended turn with the files it changed. A turn with no prompt, step or change isn't kept.
    /// </summary>
    /// <param name="sinceStart">The files are what the whole session changed (a task's worktree against its base): what its turns before this one did is left out.</param>
    public async Task KeepAsync(Running running, IReadOnlyList<AgentChangedFile> changed, bool sinceStart, CancellationToken cancellationToken)
    {
        var (session, turn) = (running.Session, running.Turn);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            if (changed.Count > 0)
            {
                turn.Files = await FilesAsync(sinceStart ? session : null, turn, changed, cancellationToken).ConfigureAwait(false);
            }

            if (turn.Prompt is null && turn.Steps.Count == 0 && turn.Files.Count == 0)
            {
                return;
            }

            lock (_lock)
            {
                session.Turns.Add(turn);
                if (!_sessions.Contains(session))
                {
                    _sessions.Add(session);
                }
            }

            Save(session);
        }
        finally
        {
            lock (_lock)
            {
                _keeping.Remove(running);
            }

            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The source's conversation is over (its console closed or started again, the chat was cleared): its next turn is another session's.</summary>
    public void Close(string source)
    {
        lock (_lock)
        {
            _open.Remove(source);
        }
    }

    private async Task<List<AgentHistoryFile>> FilesAsync(AgentSession? since, AgentHistoryTurn turn, IReadOnlyList<AgentChangedFile> changed, CancellationToken cancellationToken)
    {
        var files = new List<AgentHistoryFile>();
        var keep = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in changed)
        {
            if (files.Count >= MaxFiles)
            {
                files.Add(new AgentHistoryFile { Path = file.Path, Status = file.Status, ContentLeftOut = true });
                continue;
            }

            var (before, after) = await file.ReadAsync(cancellationToken).ConfigureAwait(false);
            var status = file.Status;
            if (since?.Turns.SelectMany(t => t.Files).LastOrDefault(f => s_paths.Equals(f.Path, file.Path)) is { ContentLeftOut: false } earlier)
            {
                before = earlier.After is null ? null : await _store.ReadAsync(earlier.After, null, cancellationToken).ConfigureAwait(false);
                if ((before ?? []).AsSpan().SequenceEqual(after ?? []) && before is null == after is null)
                {
                    continue; // an earlier turn's
                }

                status = after is null ? 'D' : before is null ? 'A' : 'M';
            }

            if (Math.Max(before?.Length ?? 0, after?.Length ?? 0) > MaxFileBytes || AgentTurns.AsText(before) is not { } old || AgentTurns.AsText(after) is not { } now)
            {
                files.Add(new AgentHistoryFile { Path = file.Path, Status = status, ContentLeftOut = true });
                continue;
            }

            var (added, removed) = AgentLines.Changed(old, now);
            files.Add(new AgentHistoryFile
            {
                Path = file.Path,
                Status = status,
                Before = await BlobAsync("b", before).ConfigureAwait(false),
                After = await BlobAsync("a", after).ConfigureAwait(false),
                Added = AgentLines.Pack(added),
                Removed = AgentLines.Pack(removed),
            });
        }

        if (keep.Count > 0)
        {
            await _store.KeepAsync(turn.Id, keep, cancellationToken).ConfigureAwait(false);
        }

        return files;

        async Task<string?> BlobAsync(string side, byte[]? content) => content is null
            ? null
            : keep[side + files.Count.ToString(CultureInfo.InvariantCulture)] = await _store.WriteBlobAsync(content, cancellationToken).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- reading

    /// <summary>A file of a turn, before and after it; null where the text wasn't kept.</summary>
    public async Task<(string Before, string After)?> TextsAsync(AgentHistoryFile file, CancellationToken cancellationToken)
    {
        if (file.ContentLeftOut)
        {
            return null;
        }

        var before = file.Before is null ? null : await _store.ReadAsync(file.Before, null, cancellationToken).ConfigureAwait(false);
        var after = file.After is null ? null : await _store.ReadAsync(file.After, null, cancellationToken).ConfigureAwait(false);
        return (file.Before is not null && before is null) || (file.After is not null && after is null)
            ? null
            : (AgentTurns.AsText(before) ?? string.Empty, AgentTurns.AsText(after) ?? string.Empty);
    }

    /// <summary>A path of the turns on the disk.</summary>
    public string FullPath(string path) => Path.GetFullPath(path, WorkspaceRoot);

    /// <summary>
    /// The sessions that have every word of <paramref name="text"/> somewhere: in a prompt, a file's path, a command, the
    /// agent's name or the start of a commit's hash.
    /// </summary>
    public IReadOnlyList<AgentSession> Find(string? text)
    {
        var words = (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? Sessions : [.. Sessions.Where(s =>
        {
            var commits = CommitsOf(s);
            bool Has(string? value, string word) => value?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true;
            return words.All(w => Has(s.Title, w) || Has(s.Agent, w) || commits.Any(c => w.Length >= 4 && c.Commit.StartsWith(w, StringComparison.OrdinalIgnoreCase))
                || s.Turns.Exists(t => Has(t.Prompt, w) || t.Files.Exists(f => Has(f.Path, w)) || t.Steps.Exists(p => Has(p.Target, w))));
        })];
    }

    /// <summary>The commits that have changes of a session's turns, with the turns.</summary>
    public IReadOnlyList<(string Commit, AgentCommitLink Link)> CommitsOf(AgentSession session)
    {
        lock (_lock)
        {
            var turns = session.Turns.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            return [.. _links.Commits.Where(c => c.Value.Turns.Exists(turns.Contains)).OrderBy(c => c.Value.At).Select(c => (c.Key, c.Value))];
        }
    }

    /// <summary>The turns whose changes a commit has, oldest first.</summary>
    public IReadOnlyList<AgentSessionTurn> OfCommit(string commit)
    {
        lock (_lock)
        {
            return _links.Commits.TryGetValue(commit, out var link) ? [.. Turns().Where(t => link.Turns.Contains(t.Turn.Id)).OrderBy(t => t.Turn.Started)] : [];
        }
    }

    /// <summary>
    /// For each of these <paramref name="lines"/> of a file, one run of a commit's as blame gives it, the turn that wrote
    /// it: the last one that added such a line. A line that says too little to tell (empty, a brace) is its neighbor's.
    /// Null where the commit has the line from somebody else.
    /// </summary>
    /// <param name="commit">Null for lines that aren't committed yet: any turn may have written them.</param>
    public IReadOnlyList<AgentSessionTurn?> Wrote(string? commit, string path, IReadOnlyList<string> lines)
    {
        var wrote = new AgentSessionTurn?[lines.Count];
        var relative = Relative(path);
        var by = new Dictionary<long, AgentSessionTurn>();
        lock (_lock)
        {
            foreach (var turn in commit is null ? [.. Turns().OrderBy(t => t.Turn.Started)] : OfCommit(commit))
            {
                foreach (var hash in turn.Turn.Files.Where(f => s_paths.Equals(f.Path, relative)).SelectMany(f => AgentLines.Unpack(f.Added)))
                {
                    by[hash] = turn;
                }
            }
        }

        if (by.Count == 0)
        {
            return wrote;
        }

        var hashes = lines.Select(AgentLines.Hash).ToList();
        for (var i = 0; i < wrote.Length; i++)
        {
            wrote[i] = hashes[i] is { } hash ? by.GetValueOrDefault(hash) : i > 0 ? wrote[i - 1] : null;
        }

        for (var i = wrote.Length - 2; i >= 0; i--)
        {
            wrote[i] ??= hashes[i] is null ? wrote[i + 1] : null; // the empty lines above the first one that tells
        }

        return wrote;
    }

    // ---------------------------------------------------------------- commits

    /// <summary>Whether <see cref="LinkAsync"/> has something to read: a repository's HEAD moved since it last did, and there are turns to link.</summary>
    public bool NeedsLink(string repository, string? head)
    {
        lock (_lock)
        {
            return head is not null && _loaded && _links.Heads.GetValueOrDefault(repository) != head && Turns().Any(t => t.Turn.Files.Count > 0);
        }
    }

    /// <summary>
    /// Reads the commits made in a repository since the last time and links those that have a turn's lines. While a turn
    /// runs they're read again after it: a commit the agent makes comes before its turn is kept.
    /// </summary>
    public async Task LinkAsync(string repository, CancellationToken cancellationToken)
    {
        var linked = false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            List<AgentSessionTurn> turns;
            bool running;
            lock (_lock)
            {
                turns = [.. Turns().Where(t => t.Turn.Files.Count > 0)];
                running = _running.Count + _keeping.Count > 0;
            }

            var (code, output, _) = await RunAsync(repository, ["rev-parse", "--verify", "-q", "HEAD"], cancellationToken).ConfigureAwait(false);
            var head = output.Trim();
            var last = _links.Heads.GetValueOrDefault(repository);
            if (code != 0 || turns.Count == 0 || head == last)
            {
                return;
            }

            var since = turns.Min(t => t.Turn.Started).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            string[] log = ["log", "-p", "--unified=0", "--no-merges", "--no-color", "--no-ext-diff", "--no-textconv", "-M", CommitLines.Format, "--since=" + since, "-n", MaxCommits.ToString(CultureInfo.InvariantCulture), head];
            (code, output, _) = await RunAsync(repository, last is null ? log : [.. log, "--not", last], cancellationToken).ConfigureAwait(false);
            if (code != 0 && last is not null)
            {
                (code, output, _) = await RunAsync(repository, log, cancellationToken).ConfigureAwait(false); // the last HEAD is gone (git gc)
            }

            if (code != 0)
            {
                return;
            }

            var superseded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var commit in CommitLines.Parse(output))
            {
                var ids = Match(repository, commit, turns).Where(t => t.Turn.Started <= commit.At.AddSeconds(1)).Select(t => t.Turn.Id).ToList();
                if (ids.Count > 0)
                {
                    lock (_lock)
                    {
                        var before = _links.Commits.GetValueOrDefault(commit.Hash)?.Turns ?? [];
                        linked |= ids.Exists(i => !before.Contains(i));
                        superseded.UnionWith(_links.Commits.Where(c => c.Key != commit.Hash && c.Value.Repository == repository && c.Value.Turns.Intersect(ids).Any()).Select(c => c.Key));
                        _links.Commits[commit.Hash] = new AgentCommitLink(repository, [.. before.Union(ids)], commit.Subject, commit.At);
                    }
                }
            }

            // An amend's or a rebase's new commits have the old ones' lines: those that no branch has any more go.
            foreach (var commit in superseded)
            {
                (code, output, _) = await RunAsync(repository, ["branch", "--all", "--contains", commit, "--format=%(refname)"], cancellationToken).ConfigureAwait(false);
                if (code == 0 && string.IsNullOrWhiteSpace(output))
                {
                    lock (_lock)
                    {
                        _links.Commits.Remove(commit);
                    }
                }
            }

            if (!running)
            {
                _links.Heads[repository] = head;
            }

            SaveLinks();
        }
        finally
        {
            _gate.Release();
        }

        if (linked)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The sessions whose changes are about to be committed: what's staged, or with <paramref name="all"/> every tracked change.</summary>
    public async Task<IReadOnlyList<AgentSession>> OfChangesAsync(string repository, bool all, CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        List<AgentSessionTurn> turns;
        lock (_lock)
        {
            turns = [.. Turns().Where(t => t.Turn.Files.Count > 0)];
        }

        if (turns.Count == 0)
        {
            return [];
        }

        var (code, output, _) = await RunAsync(repository, ["diff", all ? "HEAD" : "--cached", "--unified=0", "--no-color", "--no-ext-diff", "--no-textconv", "-M"], cancellationToken).ConfigureAwait(false);
        return code != 0 ? [] : [.. CommitLines.Parse(output).SelectMany(c => Match(repository, c, turns)).Select(t => t.Session).Distinct()];
    }

    /// <summary>A commit message with the line that names its sessions, after the trailers it has.</summary>
    public static string WithCommitLine(string message, IReadOnlyList<AgentSession> sessions)
    {
        var lines = sessions.Select(s => $"{CommitLineName}: {s.Id} ({s.Agent ?? s.Title})").Where(l => !message.Contains(l, StringComparison.Ordinal)).ToList();
        if (lines.Count == 0)
        {
            return message;
        }

        var text = message.TrimEnd();
        var last = text.Split('\n')[^1].TrimEnd('\r');
        var colon = last.IndexOf(": ", StringComparison.Ordinal);
        var trailer = text.Contains('\n') && colon > 0 && last[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
        return text + (trailer ? "\n" : "\n\n") + string.Join('\n', lines) + "\n";
    }

    private IEnumerable<AgentSessionTurn> Match(string repository, CommitLines commit, List<AgentSessionTurn> turns)
    {
        var files = new Dictionary<string, CommitFileLines>(s_paths);
        foreach (var file in commit.Files)
        {
            files[Relative(Path.Combine(repository, file.Path))] = file;
        }

        return turns.Where(t => t.Turn.Files.Exists(f => files.TryGetValue(f.Path, out var lines)
            && (AgentLines.Has(lines.Added, AgentLines.Unpack(f.Added)) || (f.Added is null && AgentLines.Has(lines.Removed, AgentLines.Unpack(f.Removed))))));
    }

    // ---------------------------------------------------------------- keeping

    /// <summary>Forgets the commits that are gone, then the sessions older than <see cref="KeepUnlinked"/> that no commit links to.</summary>
    public async Task PruneAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            var cutoff = Now() - KeepUnlinked;
            List<AgentSession> old;
            lock (_lock)
            {
                old = [.. _sessions.Where(s => s.LastUsed < cutoff && !_open.ContainsValue(s))];
            }

            if (old.Count == 0)
            {
                return; // nothing would go, so nothing needs asking
            }

            foreach (var repository in _links.Commits.Values.Select(c => c.Repository).Distinct().ToList())
            {
                await ForgetGoneCommitsAsync(repository, cancellationToken).ConfigureAwait(false);
            }

            await DropLockedAsync([.. old.Where(s => CommitsOf(s).Count == 0)], cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes sessions with their texts and links.</summary>
    public async Task DeleteAsync(IReadOnlyCollection<AgentSession> sessions, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            await DropLockedAsync(sessions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task ForgetGoneCommitsAsync(string repository, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(repository))
        {
            return; // a drive that isn't there: its commits may be back
        }

        var commits = _links.Commits.Where(c => c.Value.Repository == repository).Select(c => c.Key).ToList();
        var (code, output, _) = await _git.RunBytesAsync(repository, ["cat-file", "--batch-check"], null, Encoding.ASCII.GetBytes(string.Join('\n', commits) + "\n"), readOnly: true, cancellationToken).ConfigureAwait(false);
        if (code != 0)
        {
            return;
        }

        lock (_lock)
        {
            foreach (var line in Encoding.ASCII.GetString(output).Split('\n').Where(l => l.EndsWith(" missing", StringComparison.Ordinal)))
            {
                _links.Commits.Remove(line.Split(' ')[0]);
            }
        }
    }

    private async Task DropLockedAsync(IReadOnlyCollection<AgentSession> sessions, CancellationToken cancellationToken)
    {
        if (sessions.Count == 0)
        {
            SaveLinks();
            return;
        }

        var turns = sessions.SelectMany(s => s.Turns).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        lock (_lock)
        {
            _sessions.RemoveAll(sessions.Contains);
            foreach (var source in _open.Where(o => sessions.Contains(o.Value)).Select(o => o.Key).ToList())
            {
                _open.Remove(source);
            }

            foreach (var (commit, link) in _links.Commits.ToList())
            {
                link.Turns.RemoveAll(turns.Contains);
                if (link.Turns.Count == 0)
                {
                    _links.Commits.Remove(commit);
                }
            }
        }

        foreach (var session in sessions)
        {
            try
            {
                File.Delete(SessionFile(session));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // It's listed again after a restart, to delete then.
            }
        }

        SaveLinks();
        await _store.PruneAsync(turns, cancellationToken).ConfigureAwait(false);
    }

    private async Task LoadLockedAsync(CancellationToken cancellationToken)
    {
        if (_loaded)
        {
            return;
        }

        var (sessions, links) = await Task.Run(() =>
        {
            var files = Directory.Exists(SessionsFolder) ? Directory.GetFiles(SessionsFolder, "*.json") : [];
            return (files.Select(f => Read(f, AgentHistoryJson.Default.AgentSession)).OfType<AgentSession>().Where(s => s.Id is { Length: > 0 }).ToList(),
                Read(LinksFile, AgentHistoryJson.Default.AgentHistoryLinks) ?? new AgentHistoryLinks());
        }, cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            // A session that began before this was read stays the open one.
            _sessions.AddRange(sessions.Where(s => !_sessions.Exists(o => o.Id == s.Id)));
            _links = links;
            _loaded = true;
        }
    }

    private static T? Read<T>(string file, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize(File.ReadAllText(file), info) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void Save(AgentSession session)
    {
        string text;
        lock (_lock)
        {
            text = JsonSerializer.Serialize(session, AgentHistoryJson.Default.AgentSession);
        }

        Write(SessionFile(session), text);
    }

    private void SaveLinks()
    {
        string text;
        lock (_lock)
        {
            text = JsonSerializer.Serialize(_links, AgentHistoryJson.Default.AgentHistoryLinks);
        }

        Write(LinksFile, text);
    }

    private static void Write(string file, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", text);
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not kept: listed until the IDE closes.
        }
    }

    private string SessionFile(AgentSession session) => Path.Combine(SessionsFolder, session.Id + ".json");

    private IEnumerable<AgentSessionTurn> Turns() => _sessions.SelectMany(s => s.Turns.Select(t => new AgentSessionTurn(s, t)));

    private async Task<(int Code, string Output, string Error)> RunAsync(string repository, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var (code, output, error) = await _git.RunBytesAsync(repository, ["-c", "core.quotepath=false", "-c", "diff.noprefix=false", "-c", "diff.mnemonicPrefix=false", .. arguments], null, null, readOnly: true, cancellationToken).ConfigureAwait(false);
        return (code, Encoding.UTF8.GetString(output), error);
    }

    /// <summary>A path as the turns name it. Git resolves links in a repository's folder and the workspace's may have one (macOS's <c>/tmp</c>).</summary>
    private string Relative(string path)
    {
        var relative = Path.GetRelativePath(WorkspaceRoot, path);
        if (relative.StartsWith("..", StringComparison.Ordinal))
        {
            relative = Path.GetRelativePath(Codalus.Platform.RealPath.Resolve(WorkspaceRoot), Codalus.Platform.RealPath.Resolve(path));
        }

        return relative.Replace('\\', '/');
    }

    private string Target(AgentStepKind kind, string target)
    {
        if (kind is AgentStepKind.Read or AgentStepKind.Edit)
        {
            var relative = Path.IsPathRooted(target) ? Relative(target) : target.Replace('\\', '/');
            return relative.StartsWith("../", StringComparison.Ordinal) ? target : relative;
        }

        return Cut(SecretRedactor.Redact(target).Text.Trim(), MaxTarget);
    }

    private static void Add(AgentHistoryTurn turn, AgentStep step)
    {
        if (turn.Steps is [.., var last] && last.Kind == step.Kind && last.Target == step.Target)
        {
            return;
        }

        if (turn.Steps.Count < MaxSteps)
        {
            turn.Steps.Add(step);
        }
        else
        {
            turn.MoreSteps++;
        }
    }

    private static string? Prompt(string? prompt) => string.IsNullOrWhiteSpace(prompt) ? null : Cut(SecretRedactor.Redact(prompt).Text.Trim(), MaxPrompt);

    private static string Cut(string text, int length) =>
        text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)] + "…";

    private static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    public void Dispose()
    {
        _gate.Dispose();
        _store.Dispose();
    }
}
