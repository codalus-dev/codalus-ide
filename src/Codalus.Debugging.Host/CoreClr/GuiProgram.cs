using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Codalus.Debugging.Host.CoreClr;

/// <summary>
/// A Windows GUI program (a PE whose subsystem is <c>IMAGE_SUBSYSTEM_WINDOWS_GUI</c>, such as Godot's editor and game
/// executable, or a .NET <c>WinExe</c> that writes to the console) started for the debugger with the launcher's standard
/// handles. dbgshim's <c>CreateProcessForLaunch</c> passes none, and Windows gives a program its parent's standard
/// handles by itself only when it is a console program: a GUI program gets none, so what it writes (Godot attaches to
/// the parent's console and writes there) never reached the Debug Console (Windows CI, run 48635425969).
/// </summary>
internal static partial class GuiProgram
{
    private const ushort ImageSubsystemWindowsGui = 2;
    private const int StartfUseStdHandles = 0x100;
    private const uint CreateSuspended = 0x4;
    private const uint HandleFlagInherit = 1;

    /// <summary>Whether <paramref name="program"/> is a Windows executable built for the GUI subsystem; false for anything else, or a file that can't be read.</summary>
    public static bool IsWindowsGui(string program)
    {
        try
        {
            using var file = File.OpenRead(program);
            using var reader = new BinaryReader(file);
            if (file.Length < 0x40 || reader.ReadUInt16() != 0x5A4D) // MZ
            {
                return false;
            }

            file.Position = 0x3C;
            var header = reader.ReadInt32();
            // The PE signature, the 20-byte file header, then the optional header, whose Subsystem is at 68 in PE32 and PE32+.
            if (header <= 0 || header + 4 + 20 + 70 > file.Length)
            {
                return false;
            }

            file.Position = header;
            if (reader.ReadUInt32() != 0x00004550) // PE\0\0
            {
                return false;
            }

            file.Position = header + 4 + 20 + 68;
            return reader.ReadUInt16() == ImageSubsystemWindowsGui;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Starts <paramref name="commandLine"/> suspended, as <c>CreateProcessForLaunch</c> does, but with this process's
    /// standard handles as the program's: the process id, and its main thread for <see cref="Resume"/> or <see cref="Close"/>.
    /// </summary>
    public static unsafe (int ProcessId, nint Thread) StartSuspended(string commandLine)
    {
        var startup = new StartupInfo
        {
            cb = sizeof(StartupInfo),
            dwFlags = StartfUseStdHandles,
            hStdInput = Inheritable(GetStdHandle(-10)),
            hStdOutput = Inheritable(GetStdHandle(-11)),
            hStdError = Inheritable(GetStdHandle(-12)),
        };

        // CreateProcessW may write to its command line, so it gets a copy of its own.
        var buffer = (commandLine + "\0").ToCharArray();
        fixed (char* line = buffer)
        {
            if (!CreateProcessW(null, line, 0, 0, inheritHandles: true, CreateSuspended, 0, null, ref startup, out var process))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            CloseHandle(process.hProcess);
            return (process.dwProcessId, process.hThread);
        }
    }

    public static void Resume(nint thread)
    {
        ResumeThread(thread);
        CloseHandle(thread);
    }

    public static void Close(nint thread) => CloseHandle(thread);

    /// <summary>A standard handle the program can inherit; none (zero) when this process has none.</summary>
    private static nint Inheritable(nint handle)
    {
        if (handle == 0 || handle == -1)
        {
            return 0;
        }

        SetHandleInformation(handle, HandleFlagInherit, HandleFlagInherit);
        return handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int cb;
        public nint lpReserved;
        public nint lpDesktop;
        public nint lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public nint lpReserved2;
        public nint hStdInput;
        public nint hStdOutput;
        public nint hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint hProcess;
        public nint hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreateProcessW(
        string? applicationName,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        string? currentDirectory,
        ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int which);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetHandleInformation(nint handle, uint mask, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
