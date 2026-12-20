namespace Codalus.Projects.Host;

/// <summary>How a shared project's <c>.projitems</c> file names its items: without MSBuild, so the tests compile it too.</summary>
internal static partial class SharedProject
{
    /// <summary>What a <c>.projitems</c> file writes before every path: the folder the file is in.</summary>
    public const string ThisFileDirectory = "$(MSBuildThisFileDirectory)";

    /// <summary>
    /// The full path an item's <c>Include</c> names: after <see cref="ThisFileDirectory"/>, or a full path. Null for a
    /// wildcard, for a value with another property or an item list in it, and for a relative path without
    /// <see cref="ThisFileDirectory"/>: MSBuild reads that one relative to each project that imports the file, not to
    /// the file's folder (<see cref="IsAnchored"/>).
    /// </summary>
    public static string? FullPath(string itemsDirectory, string value)
    {
        value = value.Trim();
        if (!IsAnchored(value))
        {
            return null;
        }

        if (value.StartsWith(ThisFileDirectory, StringComparison.OrdinalIgnoreCase))
        {
            value = value[ThisFileDirectory.Length..];
        }

        if (value.Length == 0 || value.IndexOfAny(['*', '?', '$', '@', '%']) >= 0)
        {
            return null;
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(itemsDirectory, value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar))));
    }

    /// <summary>
    /// The path as a <c>.projitems</c> file in <paramref name="itemsDirectory"/> writes it, as the classic IDE does: after
    /// <see cref="ThisFileDirectory"/>, relative to the file's folder, with backslashes. A file no relative path reaches
    /// (on another drive, on Windows) by its full path alone.
    /// </summary>
    public static string ItemValue(string itemsDirectory, string path)
    {
        var relative = Path.GetRelativePath(itemsDirectory, path);
        return Path.IsPathRooted(relative) ? relative : ThisFileDirectory + relative.Replace('/', '\\');
    }

    /// <summary>
    /// Whether an item path in an imported file names the same file for every project that imports it: it starts with
    /// <see cref="ThisFileDirectory"/> (as the classic IDE writes each), or it is a full path. A relative path is relative
    /// to the importing project's folder, which differs from one project to the next.
    /// </summary>
    public static bool IsAnchored(string value)
    {
        value = value.Trim();
        return value.StartsWith(ThisFileDirectory, StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(value);
    }
}
