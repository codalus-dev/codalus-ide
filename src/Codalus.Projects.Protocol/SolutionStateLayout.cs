namespace Codalus.Projects.Protocol;

/// <summary>
/// Where a solution's per-user state lives (ADR 0070, roadmap F7): <c>&lt;solution folder&gt;/.codalus/state/</c>, one
/// folder per solution file (<c>App.slnx/</c>; several solutions can share a folder) and <c>folder/</c> for a folder
/// opened without a solution. The folder ignores itself in Git (its own <c>.gitignore</c> holds <c>*</c>). Shared by
/// the shell, which keeps the session there, and the build host, which keeps the unloaded projects and each project's
/// last evaluation there (ADR 0147).
/// </summary>
public static class SolutionStateLayout
{
    /// <summary>The IDE's folder next to a solution: shared settings, tasks and launch files, and <c>state</c>.</summary>
    public const string FolderName = ".codalus";

    /// <summary>The per-user part of <see cref="FolderName"/>.</summary>
    public const string StateName = "state";

    /// <summary>The state folder of a folder opened without a solution (folder mode, ADR 0033).</summary>
    public const string FolderModeName = "folder";

    /// <summary>The unloaded projects, written by the build host (ADR 0013).</summary>
    public const string UnloadedProjectsFile = "solution.json";

    /// <summary><c>&lt;folder&gt;/.codalus/state</c>.</summary>
    public static string Root(string solutionFolder) => Path.Combine(solutionFolder, FolderName, StateName);

    /// <summary>The folder that holds the solution's (or the folder's) state files.</summary>
    public static string Directory(string solutionPath, bool isFolder) =>
        isFolder
            ? Path.Combine(Root(Path.TrimEndingDirectorySeparator(solutionPath)), FolderModeName)
            : Path.Combine(Root(Path.GetDirectoryName(solutionPath)!), Path.GetFileName(solutionPath));

    /// <summary>
    /// Creates the state folder of a solution, and, the first time, <c>.codalus/state/.gitignore</c> with <c>*</c> so
    /// the state never shows in Git; on Windows <c>.codalus</c> is hidden then, as the classic IDE hides <c>.vs</c>
    /// (<see cref="HideOnce"/>).
    /// Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the folder can't be written.
    /// </summary>
    public static string EnsureDirectory(string solutionPath, bool isFolder)
    {
        var directory = Directory(solutionPath, isFolder);
        var root = Path.GetDirectoryName(directory)!;
        var created = !System.IO.Directory.Exists(root);
        System.IO.Directory.CreateDirectory(directory);
        var gitignore = Path.Combine(root, ".gitignore");
        if (!File.Exists(gitignore))
        {
            try
            {
                WriteAllTextAtomic(gitignore, "# Codalus IDE's per-user state for the solutions in this folder: never committed.\n*\n");
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && File.Exists(gitignore))
            {
                // Another writer made it at the same time (Windows refuses the second move while the first file is open).
            }
        }

        if (OperatingSystem.IsWindows())
        {
            HideOnce(root, created);
        }

        return directory;
    }

    /// <summary>
    /// Hides <c>.codalus</c> on Windows, once: when its <c>state</c> folder is made, or when that folder is one an earlier
    /// version made, which hid <c>state</c> alone (before 1.9). Its hidden attribute says so, and is taken off once
    /// <c>.codalus</c> is hidden, so a <c>.codalus</c> that somebody shows again stays shown.
    /// </summary>
    private static void HideOnce(string state, bool created)
    {
        try
        {
            var attributes = File.GetAttributes(state);
            var hiddenAlone = (attributes & FileAttributes.Hidden) != 0;
            if (!created && !hiddenAlone)
            {
                return;
            }

            var folder = Path.GetDirectoryName(state)!;
            File.SetAttributes(folder, File.GetAttributes(folder) | FileAttributes.Hidden);
            if (hiddenAlone)
            {
                File.SetAttributes(state, attributes & ~FileAttributes.Hidden);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cosmetic only.
        }
    }

    /// <summary>
    /// A file the build host generates for MSBuild (a filter of the projects to build or restore, a folder's solution):
    /// in the solution's state folder, so it never shows in Git. One left from before 0.10, directly in <c>.codalus/</c>
    /// where Git showed it, is deleted.
    /// </summary>
    public static string GeneratedFile(string solutionPath, bool isFolder, string name)
    {
        var folder = isFolder ? Path.TrimEndingDirectorySeparator(solutionPath) : Path.GetDirectoryName(solutionPath)!;
        try
        {
            File.Delete(Path.Combine(folder, FolderName, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left as it was: only Git shows it.
        }

        return Path.Combine(EnsureDirectory(solutionPath, isFolder), name);
    }

    /// <summary>
    /// Writes through a temporary file and a rename, so a crash or a full disk never leaves half a file. Each write has a
    /// temporary file of its own: two threads of a process can write the same file at once.
    /// </summary>
    public static void WriteAllTextAtomic(string path, string text)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The original error is what matters.
            }

            throw;
        }
    }
}
