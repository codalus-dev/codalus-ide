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
    private static int Run(string[] args)
    {
        var text = new SetupText(SetupText.LanguageOf(GetUserDefaultUILanguage()));
        var asks = SetupArguments.AsksForFolder(args);
        var quiet = args.TakeWhile(a => a != "--").Any(a => a is "--silent" or "-s");
        if (SetupPayload.Read(Environment.ProcessPath!) is not { } payload)
        {
            return Fail(text["damaged"]);
        }

        if (args.TakeWhile(a => a != "--").Any(a => a is "--help" or "-h"))
        {
            return Passed(args, Path.GetTempPath());
        }

        // Without a folder given, an app that's installed is installed over, wherever it is.
        var defaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), payload.Id);
        var installed = InstalledFolder(payload.Id, defaultFolder);
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(SetupArguments.FolderIn(args) ?? installed ?? defaultFolder));
        if (asks && installed is not null && !SetupWindow.AskToInstallOver(text, payload, folder, () => IsRunning(folder)))
        {
            return 0;
        }

        if (asks && installed is null)
        {
            if (SetupWindow.AskForFolder(text, payload, defaultFolder, Drive) is not { } chosen)
            {
                return 0;
            }

            folder = chosen;
        }

        var arguments = SetupArguments.FolderIn(args) is null ? SetupArguments.WithFolder(args, folder) : args;

        // The user's files are in an install folder and in the default one; another folder given by hand is replaced.
        var keeps = InstallFolder.HasApp(folder) || (Directory.Exists(folder) && string.Equals(folder, defaultFolder, StringComparison.OrdinalIgnoreCase));
        if (!keeps)
        {
            return Passed(arguments, folder);
        }

        if (IsRunning(folder))
        {
            return Fail(text[quiet ? "runningQuiet" : "running"]);
        }

        // Asked here already: Velopack's own question would come with the files moved away.
        return Passed(quiet ? arguments : ["--silent", .. arguments], folder, keeps: true);

        int Passed(IReadOnlyList<string> passed, string target, bool keeps = false)
        {
            string? staging = null;
            try
            {
                staging = CreateStaging(target, payload.Length, payload.InstalledSize);
                var installer = quiet || !asks
                    ? payload.Extract(staging, CancellationToken.None)
                    : SetupWindow.Prepare(text, cancellation => payload.Extract(staging, cancellation));
                if (installer is null)
                {
                    return 0;
                }

                if (!keeps)
                {
                    return RunInstaller(installer, passed);
                }

                var code = quiet ? RunOver(installer, passed, target) : SetupWindow.Wait(text, () => RunOver(installer, passed, target));
                if (code == 0 && !quiet)
                {
                    Start(target); // a silent installer doesn't
                }

                return code == 0 || quiet ? code : Fail(text.Format("failed", text.Format("exitCode", code)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                return Fail(text.Format("failed", ex.Message));
            }
            finally
            {
                Delete(staging);
            }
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

    [SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "Velopack's installer has no telemetry, and it starts the IDE, which must get the user's own environment.")]
    private static int RunInstaller(string installer, IReadOnlyList<string> arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(installer, arguments) { UseShellExecute = false })!;
        process.WaitForExit();
        return process.ExitCode;
    }

    [SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "The IDE gets the user's own environment.")]
    private static void Start(string folder)
    {
        using var app = Process.Start(new ProcessStartInfo(Path.Combine(folder, "current", "codalus.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        });
    }

    /// <summary>Installs over the app in <paramref name="folder"/> and keeps the user's files there.</summary>
    private static int RunOver(string installer, IReadOnlyList<string> arguments, string folder)
    {
        KeptFiles.SetAside(folder);
        try
        {
            return RunInstaller(installer, arguments);
        }
        finally
        {
            KeptFiles.Restore(folder); // the new app's install hook did, unless the installer stopped before it
        }
    }

    /// <summary>Whether the IDE in <paramref name="folder"/> runs: Windows lets nobody write a program that does.</summary>
    private static bool IsRunning(string folder)
    {
        try
        {
            using var program = File.Open(Path.Combine(folder, "current", "codalus.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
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
        foreach (var old in Directory.EnumerateDirectories(temp, "codalus-setup-*").Where(f => Directory.GetCreationTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
        {
            Delete(old); // a Setup that was ended couldn't
        }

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
