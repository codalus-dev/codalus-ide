namespace Codalus.Setup;

/// <summary>
/// What an install folder holds besides the app: the cache and logs, and in the default folder the user's plugins and
/// state. Velopack's installer replaces the whole folder when the app is installed over itself, so Setup moves them to a
/// folder next to it first. The new app's install hook moves them back before the IDE starts, and Setup does when the
/// installer stopped before that. Moves on one drive are renames: nothing is copied. Also compiled into the shell.
/// </summary>
internal static class KeptFiles
{
    /// <summary>What Velopack and its hooks put in the install folder; its launcher has the package's title (<c>eng/package.sh</c>).</summary>
    private static readonly string[] s_app = ["current", "packages", "bin", "Update.exe", "Codalus IDE.exe"];

    public static string FolderOf(string installFolder) => Path.TrimEndingDirectorySeparator(installFolder) + ".kept";

    /// <summary>
    /// Moves everything but the app next to <paramref name="installFolder"/>. When one of them can't be moved (a program
    /// has it open), those moved go back and the exception is the caller's.
    /// </summary>
    public static void SetAside(string installFolder)
    {
        Restore(installFolder); // an earlier Setup that was ended half-way
        if (!Directory.Exists(installFolder))
        {
            return;
        }

        var kept = FolderOf(installFolder);
        if (Directory.Exists(kept))
        {
            Directory.Delete(kept, recursive: true); // older copies of files the folder has again
        }

        try
        {
            foreach (var entry in Directory.GetFileSystemEntries(installFolder).Where(e => !s_app.Contains(Path.GetFileName(e), StringComparer.OrdinalIgnoreCase)))
            {
                Directory.CreateDirectory(kept);
                Move(entry, Path.Combine(kept, Path.GetFileName(entry)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Restore(installFolder);
            throw;
        }
    }

    /// <summary>Moves them back. What is in the install folder already wins; its counterpart stays where it was kept.</summary>
    public static void Restore(string installFolder)
    {
        var kept = FolderOf(installFolder);
        if (!Directory.Exists(kept))
        {
            return;
        }

        Directory.CreateDirectory(installFolder);
        MoveInto(kept, installFolder);
    }

    private static void MoveInto(string source, string target)
    {
        foreach (var entry in Directory.GetFileSystemEntries(source))
        {
            var destination = Path.Combine(target, Path.GetFileName(entry));
            if (Directory.Exists(entry) && Directory.Exists(destination))
            {
                MoveInto(entry, destination);
            }
            else if (!Path.Exists(destination))
            {
                Move(entry, destination);
            }
        }

        if (!Directory.EnumerateFileSystemEntries(source).Any())
        {
            Directory.Delete(source);
        }
    }

    private static void Move(string source, string target)
    {
        if (Directory.Exists(source))
        {
            Directory.Move(source, target);
        }
        else
        {
            File.Move(source, target);
        }
    }
}
