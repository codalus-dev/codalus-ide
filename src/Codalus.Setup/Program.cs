using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Codalus.Setup;

/// <summary>
/// Windows' Setup.exe (M101, ADR 0145): asks for the folder, then runs Velopack's installer with it. That one installs,
/// updates or repairs, adds the Start menu entry and starts the IDE, as it did on its own.
/// </summary>
internal static partial class Program
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";

    [STAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Codalus IDE's Setup runs on Windows.");
            return 1;
        }

        return Run(args);
    }

    [SupportedOSPlatform("windows")]
    [SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "Velopack's installer has no telemetry, and it starts the IDE, which must get the user's own environment.")]
    private static int Run(string[] args)
    {
        var text = new SetupText(SetupText.LanguageOf(GetUserDefaultUILanguage()));
        var asks = SetupArguments.AsksForFolder(args);
        var quiet = args.TakeWhile(a => a != "--").Any(a => a is "--silent" or "-s");
        if (SetupPayload.Read(Environment.ProcessPath!) is not { } payload)
        {
            return Fail(text["damaged"]);
        }

        IReadOnlyList<string> arguments = args;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), payload.Id);
        if (asks)
        {
            if (InstalledFolder(payload.Id, folder) is { } installed)
            {
                // Velopack's installer says where the app is and offers to update or repair it there.
                folder = installed;
            }
            else if (SetupWindow.AskForFolder(text, payload, folder, Drive) is { } chosen)
            {
                folder = chosen;
            }
            else
            {
                return 0;
            }

            arguments = SetupArguments.WithFolder(args, folder);
        }

        string? staging = null;
        try
        {
            staging = CreateStaging(folder, payload.Length, payload.InstalledSize);
            var installer = quiet || !asks
                ? payload.Extract(staging, CancellationToken.None)
                : SetupWindow.Prepare(text, cancellation => payload.Extract(staging, cancellation));
            if (installer is null)
            {
                return 0;
            }

            using var process = Process.Start(new ProcessStartInfo(installer, arguments) { UseShellExecute = false })!;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return Fail(text.Format("failed", ex.Message));
        }
        finally
        {
            Delete(staging);
        }

        int Fail(string message)
        {
            if (quiet)
            {
                Console.Error.WriteLine(message);
            }
            else
            {
                SetupWindow.ShowError(text, message);
            }

            return 1;
        }
    }

    /// <summary>
    /// A folder for Velopack's installer: the temp folder, or next to the chosen one when the temp folder's drive (often
    /// the full <c>C:</c> the user is avoiding) has no room for it.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static string CreateStaging(string folder, long payload, long installed)
    {
        var temp = Path.GetTempPath();
        var sameDrive = string.Equals(Path.GetPathRoot(temp), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase);
        if (sameDrive || Drive(temp).Free > payload + (64L << 20) || Drive(folder).Free < payload + installed)
        {
            return Directory.CreateTempSubdirectory("codalus-setup-").FullName;
        }

        var existing = folder;
        while (!Directory.Exists(existing) || string.Equals(existing, folder, StringComparison.OrdinalIgnoreCase))
        {
            existing = Path.GetDirectoryName(existing) ?? temp;
        }

        return Directory.CreateDirectory(Path.Combine(existing, $"codalus-setup-{Guid.NewGuid():N}")).FullName;
    }

    private static void Delete(string? folder)
    {
        try
        {
            if (folder is not null)
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An antivirus may still read the installer: it's left in the temp folder.
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? InstalledFolder(string id, string defaultFolder)
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey + id);
        return key?.GetValue("InstallLocation") is string { Length: > 0 } folder && InstallFolder.HasApp(folder) ? Path.TrimEndingDirectorySeparator(folder)
            : InstallFolder.HasApp(defaultFolder) ? defaultFolder
            : null;
    }

    /// <summary>The drive of a folder, by its root: a network folder (<c>\\server\share</c>) isn't fixed.</summary>
    [SupportedOSPlatform("windows")]
    private static DriveState Drive(string folder)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(folder)!);
            return new DriveState(drive.DriveType == DriveType.Fixed, drive.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return new DriveState(IsFixed: false, 0);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}
