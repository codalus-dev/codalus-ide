using System.Diagnostics;
using System.Text;

namespace Codalus.Workbench.FileSystem;

/// <summary>
/// Reads a user's file without keeping a writer out, and replaces one that something else is reading. <c>File.ReadAllText</c> shares the file for reading only, so on
/// Windows an editor's or a tool's save fails while the read lasts ("being used by another process"): a test's write of
/// <c>launchSettings.json</c> failed while the Debug Properties page read it (Windows CI, PR #508's run 44963672088).
/// </summary>
public static class SharedFile
{
    public static string ReadAllText(string path)
    {
        using var stream = Open(path, useAsync: false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public static async Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = Open(path, useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves <paramref name="temporary"/> over <paramref name="path"/>, the last step of a save. On Windows that fails while
    /// any other program has the file open without sharing it for deleting (a compiler, a virus scanner, a design-time
    /// build just after the solution opened), usually for a few milliseconds: it is tried again for up to
    /// two seconds. A file that can't be replaced at all (read-only) fails at once, and a failure leaves no temporary file.
    /// </summary>
    public static Task ReplaceAsync(string temporary, string path, CancellationToken cancellationToken) =>
        ReplaceAsync(temporary, path, static (from, to) => File.Move(from, to, overwrite: true), OperatingSystem.IsWindows() ? s_busyLimit : TimeSpan.Zero, cancellationToken);

    /// <summary>The same with the move and the time to keep trying given (tests: only Windows refuses the move).</summary>
    internal static async Task ReplaceAsync(string temporary, string path, Action<string, string> move, TimeSpan limit, CancellationToken cancellationToken)
    {
        var started = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                try
                {
                    move(temporary, path);
                    return;
                }
                catch (Exception ex) when (IsBusy(ex) && started.Elapsed < limit && !IsReadOnly(path))
                {
                    await Task.Delay(s_busyPause, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The save's own failure is the one to report.
            }

            throw;
        }
    }

    private static readonly TimeSpan s_busyLimit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_busyPause = TimeSpan.FromMilliseconds(20);

    /// <summary>ERROR_ACCESS_DENIED, ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION: what Windows answers for a target that is open elsewhere.</summary>
    private static bool IsBusy(Exception ex) => (ex is IOException or UnauthorizedAccessException) && (ex.HResult & 0xFFFF) is (5 or 32 or 33);

    private static bool IsReadOnly(string path) => File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;

    private static FileStream Open(string path, bool useAsync) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, useAsync);
}
