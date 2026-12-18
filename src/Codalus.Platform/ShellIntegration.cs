using System.Diagnostics;

namespace Codalus.Platform;

/// <summary>Hands work to the OS shell (default browser, file manager).</summary>
public static class ShellIntegration
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "Opens a URL or a file with the OS")]
    public static void OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme is not ("http" or "https" or "file" or "mailto"))
        {
            throw new ArgumentException($"Refusing to open a '{url.Scheme}' URL.", nameof(url));
        }

        Start(PlatformInfo.Current switch
        {
            PlatformKind.Windows => new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true },
            PlatformKind.MacOS => Args("open", url.AbsoluteUri),
            _ => Args("xdg-open", url.AbsoluteUri),
        });
    }

    /// <summary>
    /// Opens a page of Windows' Settings app (<c>ms-settings:developers</c>, M44). Only a page name (letters, digits,
    /// hyphens) is accepted, and only on Windows.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "Opens a URL or a file with the OS")]
    public static void OpenWindowsSettings(string page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Length == 0 || !page.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            throw new ArgumentException($"'{page}' isn't a Settings page.", nameof(page));
        }

        if (PlatformInfo.Current != PlatformKind.Windows)
        {
            throw new PlatformNotSupportedException("Windows' Settings open only on Windows.");
        }

        Start(new ProcessStartInfo("ms-settings:" + page) { UseShellExecute = true });
    }

    /// <summary>Shows a file or folder in Explorer, Finder or the default Linux file manager.</summary>
    public static void RevealInFileManager(string path) => Start(RevealStartInfo(Path.GetFullPath(path), PlatformInfo.Current));

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "Opens a URL or a file with the OS")]
    internal static ProcessStartInfo RevealStartInfo(string full, PlatformKind platform) => platform switch
    {
        // Explorer reads its own command line and knows the switch only unquoted: ArgumentList would quote all of
        // "/select,<path>" when the path has a space, and Explorer would open Documents instead. A Windows path can't
        // contain a quote, so quoting the path alone is safe.
        PlatformKind.Windows => new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = false },
        PlatformKind.MacOS => Args("open", "-R", full),
        _ => Args("xdg-open", Directory.Exists(full) ? full : Path.GetDirectoryName(full) ?? full),
    };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "Opens a URL or a file with the OS")]
    private static ProcessStartInfo Args(string file, params string[] arguments)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        return psi;
    }

    internal static void Start(ProcessStartInfo psi)
    {
        try
        {
            using var _ = Process.Start(psi);
        }
        catch (System.ComponentModel.Win32Exception ex) when (!psi.UseShellExecute && ex.NativeErrorCode == 2)
        {
            // ENOENT (ERROR_FILE_NOT_FOUND on Windows): the opener itself is missing, as xdg-open is on a minimal Linux.
            throw new OpenerNotFoundException(psi.FileName, ex);
        }
    }
}

/// <summary>
/// The program that hands a URL or a folder to the desktop isn't installed (<c>xdg-open</c>, from xdg-utils, on a
/// minimal Linux, a container or WSL), so nothing could be opened.
/// </summary>
public sealed class OpenerNotFoundException(string opener, Exception innerException)
    : InvalidOperationException($"'{opener}' isn't installed, so nothing can open it.", innerException)
{
    public string Opener { get; } = opener;
}
