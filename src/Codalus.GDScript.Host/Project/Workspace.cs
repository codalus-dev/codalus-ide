using System.Collections.Concurrent;

namespace Codalus.GDScript.Host.Project;

/// <summary>
/// The Godot projects the host serves, and its open documents. A script belongs to the project of the nearest
/// <c>project.godot</c> above it (its folder is the project's <c>res://</c>); the workspace's own folder's projects are
/// known from the start (<see cref="AddFolder"/>), so workspace symbols find their scripts before any is opened.
/// </summary>
internal sealed class Workspace
{
    private const string ProjectFile = "project.godot";

    private readonly ConcurrentDictionary<string, GodotProject> _projects = new(Paths.Comparer);
    private readonly ConcurrentDictionary<string, string?> _rootOfFolder = new(Paths.Comparer);

    public OpenDocuments Documents { get; } = new();

    public IReadOnlyList<GodotProject> Projects => [.. _projects.Values.Where(p => !p.IsLoose).OrderBy(p => p.Root, Paths.Comparer)];

    /// <summary>The project of a file: the nearest <c>project.godot</c> above it, else a loose project of its folder.</summary>
    public GodotProject ProjectFor(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? path;
        var root = RootAbove(folder);
        return root is not null
            ? _projects.GetOrAdd(root, r => new GodotProject(r, isLoose: false, Documents))
            : _projects.GetOrAdd(folder, f => new GodotProject(f, isLoose: true, Documents));
    }

    /// <summary>The projects in a workspace folder: its own <c>project.godot</c>, or those up to two folders below it.</summary>
    public void AddFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in ProjectFilesIn(folder, depth: 2))
        {
            var root = Path.GetDirectoryName(file)!;
            _projects.GetOrAdd(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), r => new GodotProject(r, isLoose: false, Documents));
        }
    }

    /// <summary>Files changed on disk: each project reads its folder again at its next request.</summary>
    public void Invalidate(string? path = null)
    {
        _rootOfFolder.Clear();
        foreach (var project in _projects.Values.Where(p => path is null || Paths.IsUnder(path, p.Root)))
        {
            project.Invalidate();
        }
    }

    private string? RootAbove(string folder) =>
        _rootOfFolder.GetOrAdd(folder, f =>
        {
            for (var current = f; current is not null; current = Path.GetDirectoryName(current))
            {
                if (File.Exists(Path.Combine(current, ProjectFile)))
                {
                    return Path.TrimEndingDirectorySeparator(current);
                }
            }

            return null;
        });

    private static IEnumerable<string> ProjectFilesIn(string folder, int depth)
    {
        var own = Path.Combine(folder, ProjectFile);
        if (File.Exists(own))
        {
            yield return own;
            yield break;
        }

        if (depth == 0)
        {
            yield break;
        }

        IEnumerable<string> children;
        try
        {
            children = [.. Directory.EnumerateDirectories(folder).Where(d => !Path.GetFileName(d).StartsWith('.'))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var child in children)
        {
            foreach (var file in ProjectFilesIn(child, depth - 1))
            {
                yield return file;
            }
        }
    }
}
