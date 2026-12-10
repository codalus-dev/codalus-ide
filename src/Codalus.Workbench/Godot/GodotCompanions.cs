namespace Codalus.Workbench.Godot;

/// <summary>
/// A file's Godot companions (ADR 0121): <c>Foo.cs.uid</c> and <c>Foo.gd.uid</c> (the resource's stable id, Godot 4.4
/// and later) and <c>icon.png.import</c> (how the asset is imported). Godot's own editor renames, moves and deletes them
/// with their file; so does the IDE, in the same operation, only inside a Godot game (a folder under a
/// <c>project.godot</c>): elsewhere a <c>.uid</c> file is nobody's companion.
/// </summary>
public static class GodotCompanions
{
    /// <summary>The extensions Godot adds to a file's name for its companions.</summary>
    public static IReadOnlyList<string> Suffixes { get; } = [".uid", ".import"];

    /// <summary>Whether <paramref name="path"/>'s name is a companion's (it ends with <c>.uid</c> or <c>.import</c> after another extension).</summary>
    public static bool IsCompanionName(string path)
    {
        var name = Path.GetFileName(path);
        return Suffixes.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase) && Path.HasExtension(name[..^s.Length]));
    }

    /// <summary>
    /// The companions of a file that exist, when the file is in a Godot game; none for a folder (its contents move with
    /// it), for a companion itself, or outside a game.
    /// </summary>
    public static IReadOnlyList<string> Of(string path, Func<string, bool>? exists = null, Func<string, string?>? gameRoot = null)
    {
        exists ??= File.Exists;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (IsCompanionName(full) || Directory.Exists(full) || (gameRoot ?? GodotProject.FindRoot)(full) is null)
        {
            return [];
        }

        return [.. Suffixes.Select(s => full + s).Where(exists)];
    }

    /// <summary>
    /// <paramref name="paths"/> with each one's companions after it (<see cref="Of"/>), each path once: what a delete or a
    /// move of the files takes. A companion already among the paths isn't added again.
    /// </summary>
    public static IReadOnlyList<string> With(IEnumerable<string> paths, Func<string, bool>? exists = null, Func<string, string?>? gameRoot = null)
    {
        var all = new List<string>();
        var seen = new HashSet<string>(Projects.SolutionService.PathComparer);
        var list = paths.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).ToList();
        foreach (var path in list)
        {
            if (seen.Add(path))
            {
                all.Add(path);
            }
        }

        foreach (var path in list)
        {
            foreach (var companion in Of(path, exists, gameRoot))
            {
                if (seen.Add(companion))
                {
                    all.Add(companion);
                }
            }
        }

        return all;
    }

    /// <summary>
    /// The renames a rename of <paramref name="oldPath"/> to <paramref name="newPath"/> carries (<c>Foo.cs.uid</c> to
    /// <c>Bar.cs.uid</c>): each existing companion to the new name with the same suffix. None where <see cref="Of"/> has
    /// none, or where the new name's companion exists already (it isn't overwritten).
    /// </summary>
    public static IReadOnlyList<(string From, string To)> Renames(string oldPath, string newPath, Func<string, bool>? exists = null, Func<string, string?>? gameRoot = null)
    {
        exists ??= File.Exists;
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(newPath));
        return
        [
            .. Of(oldPath, exists, gameRoot)
                .Select(companion => (From: companion, To: target + companion[^Suffixes.First(s => companion.EndsWith(s, StringComparison.OrdinalIgnoreCase)).Length..]))
                .Where(r => !exists(r.To)),
        ];
    }
}
