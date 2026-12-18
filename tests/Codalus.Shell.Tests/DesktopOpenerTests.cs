using Avalonia.Headless.XUnit;
using Codalus.Platform;
using Codalus.Workbench.Notifications;

namespace Codalus.Shell.Tests;

/// <summary>
/// The desktop's opener missing (xdg-open on a minimal Linux, a container or WSL): opening a page, a folder or a
/// forwarded port, or revealing a file, says what is missing and what to do, with the address or path to copy, instead
/// of "An unexpected error occurred" (seen when an Aspire AppHost opened its dashboard).
/// </summary>
public sealed class DesktopOpenerTests
{
    private static Action<T> Missing<T>() =>
        _ => throw new OpenerNotFoundException("xdg-open", new System.ComponentModel.Win32Exception(2));

    [AvaloniaFact]
    public async Task A_page_that_cant_be_opened_says_why_and_offers_its_address()
    {
        await using var f = ShellFixture.Create();
        f.Shell.DesktopOpenUrl = Missing<Uri>();

        f.Shell.OpenExternalUrl(new Uri("https://localhost:17112/login?t=abc"));
        f.Shell.RemoteBrowser(new Uri("http://localhost:5000/"));
        f.Shell.OpenHelpUrl(new Uri("https://codalus.dev/docs/"));

        var notices = f.Shell.Workbench.Notifications.Items.Where(n => n.Message.Contains("xdg-open isn't installed", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, notices.Count);
        Assert.All(notices, n => Assert.Equal(NotificationSeverity.Warning, n.Severity));
        Assert.All(notices, n => Assert.Equal(["Copy Address"], n.Actions));
        Assert.StartsWith("https://localhost:17112/login?t=abc couldn't be opened", notices[0].Message, StringComparison.Ordinal);
        Assert.Contains("xdg-utils", notices[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(f.Shell.Workbench.Notifications.Items, n => n.Message.Contains("unexpected", StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task A_folder_or_file_that_cant_be_shown_offers_its_path()
    {
        await using var f = ShellFixture.Create();
        f.Shell.DesktopOpenUrl = Missing<Uri>();
        f.Shell.DesktopReveal = Missing<string>();
        var folder = Path.Combine(Path.GetTempPath(), "Contoso App");

        f.Shell.RevealPath(Path.Combine(folder, "Program.cs"));
        f.Shell.OpenExternalUrl(new Uri(folder + Path.DirectorySeparatorChar));

        var notices = f.Shell.Workbench.Notifications.Items.Where(n => n.Message.Contains("xdg-open isn't installed", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, notices.Count);
        Assert.All(notices, n => Assert.Equal(["Copy Path"], n.Actions));
        Assert.StartsWith(Path.Combine(folder, "Program.cs") + " couldn't be shown", notices[0].Message, StringComparison.Ordinal);
        Assert.StartsWith(folder, notices[1].Message, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Other_failures_still_reach_the_caller()
    {
        await using var f = ShellFixture.Create();
        f.Shell.DesktopOpenUrl = _ => throw new System.ComponentModel.Win32Exception(5, "Access is denied.");

        Assert.Throws<System.ComponentModel.Win32Exception>(() => f.Shell.OpenExternalUrl(new Uri("https://localhost:5000/")));
    }
}
