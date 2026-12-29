using Avalonia.Controls;
using Codalus.Shell.Controls;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Infrastructure;

/// <summary>Hand to Agent (M95) for the windows' menus, set by the shell as <see cref="SendToAgentActions"/> is.</summary>
internal static class HandToAgentActions
{
    /// <summary>Whether tasks can run here; without that, no window shows Hand to Agent.</summary>
    public static Func<bool>? CanHand { get; set; }

    /// <summary>Offers what the window with this id has selected as new tasks.</summary>
    public static Func<string?, Task>? Hand { get; set; }

    public static bool IsAvailable => CanHand?.Invoke() == true;

    /// <summary>The menu entry of the window <paramref name="view"/>.</summary>
    public static MenuItem Item(string view) => MenuEntry.Create(Localizer.Get("handToAgent.handToAgent", "Hand to Agent…"), "agents", click: () => _ = Hand?.Invoke(view));
}
