namespace Codalus.Setup;

/// <summary>Why a folder can't be used.</summary>
internal enum FolderProblem
{
    None,

    /// <summary>Not a folder on a drive of this PC (a network folder, a removable or optical drive).</summary>
    NotAFixedDrive,

    /// <summary>The folder and its <c>Codalus</c> folder both have other files.</summary>
    Occupied,

    /// <summary>The user can't create files there.</summary>
    NotWritable,

    NotEnoughSpace,
}

/// <summary>A drive as the rules see it: whether it's a fixed one, and its free bytes.</summary>
internal readonly record struct DriveState(bool IsFixed, long Free);

/// <summary>
/// Where the app goes for a folder the user picked. Velopack's installer replaces a folder that exists, with all it
/// holds, so the app only ever gets a new or empty folder, or the one it's already in.
/// </summary>
/// <param name="Path">The folder the app is installed into.</param>
/// <param name="Nested">Whether that is a folder inside the picked one, as the picked one has other files.</param>
internal sealed record InstallFolder(string Path, bool Nested, long Free, FolderProblem Problem)
{
    public const string Name = "Codalus";

    /// <summary>The folder Setup has always used. Its rules don't apply there: earlier installs keep their data in it.</summary>
    public static InstallFolder Default(string path, long size, Func<string, DriveState> drive)
    {
        var free = drive(path).Free;
        return new InstallFolder(path, Nested: false, free, free < size ? FolderProblem.NotEnoughSpace : FolderProblem.None);
    }

    /// <summary>
    /// Whether Velopack installed the app in <paramref name="folder"/>, or a Setup that was installing over it was ended
    /// half-way: the app may be gone then, but the user's files wait next to the folder (<see cref="KeptFiles"/>).
    /// </summary>
    public static bool HasApp(string folder) =>
        Directory.Exists(KeptFiles.FolderOf(folder)) || File.Exists(System.IO.Path.Combine(folder, "Update.exe")) && Directory.Exists(System.IO.Path.Combine(folder, "current"));

    public static InstallFolder For(string picked, long size, Func<string, DriveState> drive)
    {
        var path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(picked));
        var state = drive(path);
        if (!state.IsFixed)
        {
            return new InstallFolder(path, Nested: false, state.Free, FolderProblem.NotAFixedDrive);
        }

        var nested = false;
        try
        {
            if (!IsUsable(path))
            {
                path = System.IO.Path.Combine(path, Name);
                nested = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(path)) is not null; // a drive's root may be empty
                if (!IsUsable(path))
                {
                    return new InstallFolder(path, nested, state.Free, FolderProblem.Occupied);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new InstallFolder(path, nested, state.Free, FolderProblem.NotWritable);
        }

        var problem = !IsWritable(path) ? FolderProblem.NotWritable
            : state.Free < size ? FolderProblem.NotEnoughSpace
            : FolderProblem.None;
        return new InstallFolder(path, nested, state.Free, problem);
    }

    /// <summary>A folder that isn't there, is empty or has the app already; never a drive's root.</summary>
    private static bool IsUsable(string folder) =>
        System.IO.Path.GetDirectoryName(folder) is not null && !File.Exists(folder)
        && (!Directory.Exists(folder) || HasApp(folder) || !Directory.EnumerateFileSystemEntries(folder).Any());

    /// <summary>Tries it in the nearest folder that exists: access rules can't tell for sure.</summary>
    private static bool IsWritable(string folder)
    {
        var existing = folder;
        while (!Directory.Exists(existing))
        {
            if (System.IO.Path.GetDirectoryName(existing) is not { } parent)
            {
                return false;
            }

            existing = parent;
        }

        var probe = System.IO.Path.Combine(existing, $".codalus-setup-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(probe);
            Directory.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
