using System.Collections.Concurrent;
using Codalus.Godot;

namespace Codalus.LanguageServices.Host.Godot;

/// <summary>
/// The Godot games the open C# belongs to (ADR 0121): each game folder's index (<see cref="GodotProject"/>), read when
/// a check first needs it and kept up to date by a watcher of the folder, as the workspace watches its projects'
/// folders (scenes and <c>project.godot</c> aren't documents of the workspace, and the editor doesn't send them).
/// <see cref="Changed"/> says when a game's scenes, settings, uids or files changed, so its C# is checked again.
/// </summary>
internal sealed class GodotGames : IDisposable
{
    private static readonly TimeSpan s_settle = TimeSpan.FromMilliseconds(300);

    private readonly ConcurrentDictionary<string, string?> _rootOfFolder = new(Paths.Comparer);
    private readonly ConcurrentDictionary<string, Game> _games = new(Paths.Comparer);
    private readonly bool _watch;

    /// <param name="watch">Whether games' folders are watched (tests tell changes with <see cref="Refresh"/>).</param>
    public GodotGames(bool watch = true) => _watch = watch;

    /// <summary>The host's games, which the checks and the re-checks share.</summary>
    public static GodotGames Shared { get; } = new();

    /// <summary>A game's index changed: its root folder.</summary>
    public event Action<string>? Changed;

    public event Action<string>? Log;

    private sealed class Game(string root) : IDisposable
    {
        public string Root { get; } = root;

        public readonly Lock Gate = new();

        public GodotProject? Project;

        public FileSystemWatcher? Watcher;

        public readonly HashSet<string> Pending = new(StringComparer.Ordinal);

        public Timer? Settle;

        public void Dispose()
        {
            Watcher?.Dispose();
            Settle?.Dispose();
        }
    }

    /// <summary>
    /// The game folder of a C# file: the Godot .NET SDK's <c>GodotProjectDir</c> when the project sets it and the folder
    /// has <c>project.godot</c>, else the nearest folder above the file that has it. Null outside a game.
    /// </summary>
    public string? RootOf(string? godotProjectDir, string? filePath)
    {
        if (!string.IsNullOrWhiteSpace(godotProjectDir))
        {
            var configured = Path.TrimEndingDirectorySeparator(Path.GetFullPath(godotProjectDir.Trim()));
            if (_rootOfFolder.GetOrAdd(configured, f => File.Exists(Path.Combine(f, GodotProject.ProjectFileName)) ? f : null) is { } root)
            {
                return root;
            }
        }

        return string.IsNullOrEmpty(filePath) || Path.GetDirectoryName(Path.GetFullPath(filePath)) is not { } folder
            ? null
            : _rootOfFolder.GetOrAdd(folder, GodotProject.FindRoot);
    }

    /// <summary>The game's index as it is now, read the first time (and its folder watched from then on).</summary>
    public GodotProject? Project(string root)
    {
        var game = _games.GetOrAdd(root, r => new Game(r));
        lock (game.Gate)
        {
            if (game.Project is { } project)
            {
                return project;
            }

            try
            {
                game.Project = GodotProject.Load(root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log?.Invoke($"Godot: {root} couldn't be read: {ex.Message}");
                return null;
            }

            if (_watch)
            {
                Watch(game);
            }

            return game.Project;
        }
    }

    /// <summary>Reads again what changed at <paramref name="paths"/> (full paths) in a game already read; raises <see cref="Changed"/> when its index did.</summary>
    public void Refresh(string root, IEnumerable<string> paths)
    {
        if (!_games.TryGetValue(root, out var game))
        {
            return;
        }

        bool changed;
        lock (game.Gate)
        {
            if (game.Project is not { } before)
            {
                return;
            }

            game.Project = before.Update(paths);
            changed = !ReferenceEquals(before, game.Project);
        }

        if (changed)
        {
            Changed?.Invoke(root);
        }
    }

    private void Watch(Game game)
    {
        try
        {
            var watcher = new FileSystemWatcher(game.Root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Changed += (_, e) => Queue(game, e.FullPath);
            watcher.Created += (_, e) => Queue(game, e.FullPath);
            watcher.Deleted += (_, e) => Queue(game, e.FullPath);
            watcher.Renamed += (_, e) =>
            {
                Queue(game, e.OldFullPath);
                Queue(game, e.FullPath);
            };

            // Events were lost (the buffer overflowed): the whole folder again.
            watcher.Error += (_, _) => Queue(game, game.Root);
            game.Settle = new Timer(_ => Flush(game));
            game.Watcher = watcher;
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
        {
            Log?.Invoke($"Godot: {game.Root} isn't watched ({ex.Message}); its scenes are read once.");
        }
    }

    private static void Queue(Game game, string path)
    {
        // The editor's cache (.godot) changes all the time while Godot runs: none of it is the game's.
        var relative = Path.GetRelativePath(game.Root, path);
        if (relative.StartsWith('.') && relative != ".")
        {
            return;
        }

        lock (game.Gate)
        {
            game.Pending.Add(path);
            game.Settle?.Change(s_settle, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush(Game game)
    {
        string[] paths;
        lock (game.Gate)
        {
            paths = [.. game.Pending];
            game.Pending.Clear();
        }

        if (paths.Length == 0)
        {
            return;
        }

        try
        {
            if (paths.Contains(game.Root, Paths.Comparer))
            {
                lock (game.Gate)
                {
                    game.Project = GodotProject.Load(game.Root);
                }

                Changed?.Invoke(game.Root);
                return;
            }

            Refresh(game.Root, paths);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log?.Invoke($"Godot: reading {game.Root} again failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        foreach (var game in _games.Values)
        {
            game.Dispose();
        }

        _games.Clear();
    }
}
