using Avalonia.Controls;
using Codalus.Shell.Controls;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Infrastructure;

/// <summary>Send to Agent (M90) for the windows' menus and buttons, set by the shell: a window in a frame of its own has no shell to ask.</summary>
internal static class SendToAgentActions
{
    /// <summary>Whether there is an agent or AI Chat to send to; without one, no window shows Send to Agent.</summary>
    public static Func<bool>? CanSend { get; set; }

    /// <summary>Sends what the window with this id has selected.</summary>
    public static Func<string?, Task>? Send { get; set; }

    public static bool IsAvailable => CanSend?.Invoke() == true;

    public static string Label => Localizer.Get("sendToAgent.sendToAgent", "Send to Agent");

    /// <summary>The menu entry of the window <paramref name="view"/>.</summary>
    public static MenuItem Item(string view) => MenuEntry.Create(Label, "send", click: () => _ = Send?.Invoke(view));
}
