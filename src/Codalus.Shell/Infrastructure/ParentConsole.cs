using System.Runtime.InteropServices;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// A GUI-subsystem process on Windows has no console: what the command line answers (<c>--version</c>, <c>--help</c>, an
/// MCP server's refusal) borrows the parent's.
/// </summary>
internal static partial class ParentConsole
{
    private const int StdInput = -10;
    private const int StdOutput = -11;
    private const int StdError = -12;
    private const uint FileTypeDisk = 1;
    private const uint FileTypePipe = 3;

    /// <summary>
    /// Attaches to the parent's console for the standard streams that aren't redirected. Windows keeps the redirected ones
    /// only when the parent passed them with <c>STARTF_USESTDHANDLES</c>, which cmd.exe doesn't: attaching replaced the
    /// pipes of an MCP client that starts its servers through <c>cmd.exe /c</c>, and it waited forever (issue 904). So a
    /// stream that is a pipe or a file is put back, and with all three redirected there is nothing to attach for.
    /// </summary>
    public static void Attach()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var redirected = new List<(int Stream, nint Handle)>(3);
        foreach (var stream in (ReadOnlySpan<int>)[StdInput, StdOutput, StdError])
        {
            var handle = GetStdHandle(stream);
            if (GetFileType(handle) is FileTypeDisk or FileTypePipe)
            {
                redirected.Add((stream, handle));
            }
        }

        if (redirected.Count == 3)
        {
            return;
        }

        _ = AttachConsole(-1);
        foreach (var (stream, handle) in redirected)
        {
            _ = SetStdHandle(stream, handle);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetFileType(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetStdHandle(int handle, nint value);
}
