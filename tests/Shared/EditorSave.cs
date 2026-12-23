using System.Diagnostics;

namespace Codalus.Tests;

/// <summary>A test's save of a file that the IDE, a host or a build may have open.</summary>
internal static class EditorSave
{
    /// <summary>
    /// Saves <paramref name="path"/> as an editor does, waiting while another process reads it: on Windows a write can't
    /// open a project file while the build host evaluates it, "The process cannot access the file '…\Tool.csproj' because it
    /// is being used by another process" (Windows CI, develop's dry run 44922234897, with the runner's CPU queue at 57).
    /// The wait is logged, so a run says when it waited.
    /// </summary>
    public static async Task SaveAsync(string path, string text, Action<string> log, CancellationToken ct)
    {
        var waited = Stopwatch.StartNew();
        var tries = 0;
        while (true)
        {
            try
            {
                await File.WriteAllTextAsync(path, text, ct);
                if (tries > 0)
                {
                    log($"saved {Path.GetFileName(path)} after {waited.ElapsedMilliseconds} ms open in another process");
                }

                return;
            }
            catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xFFFF) is 32 or 33)
            {
                // ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION: another process has it open.
                if (waited.Elapsed > TimeSpan.FromSeconds(10))
                {
                    throw new IOException($"{path} was open in another process for {waited.ElapsedMilliseconds} ms ({tries} tries).", ex);
                }

                tries++;
                await Task.Delay(100, ct);
            }
        }
    }
}
