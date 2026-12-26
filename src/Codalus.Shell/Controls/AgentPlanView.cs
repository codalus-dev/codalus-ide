using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Codalus.Workbench.Ai;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Controls;

/// <summary>An agent's plan as a checklist (M91): what's done, what it's on and what's left.</summary>
public sealed class AgentPlanView : ItemsControl
{
    public static readonly StyledProperty<IReadOnlyList<AiPlanEntry>?> PlanProperty =
        AvaloniaProperty.Register<AgentPlanView, IReadOnlyList<AiPlanEntry>?>(nameof(Plan));

    public IReadOnlyList<AiPlanEntry>? Plan
    {
        get => GetValue(PlanProperty);
        set => SetValue(PlanProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlanProperty)
        {
            ItemsSource = (Plan ?? []).Select(Row).ToList();
        }
    }

    /// <summary>How far a plan is, for its title: <c>2 of 5 done</c>.</summary>
    public static string Progress(IReadOnlyList<AiPlanEntry> plan) =>
        Localizer.Format("agentPlan.progress", "{0} of {1} done", plan.Count(p => p.Status == "completed"), plan.Count);

    /// <summary>A status in words, for screen readers.</summary>
    public static string StatusName(string status) => status switch
    {
        "completed" => Localizer.Get("agentPlan.done", "done"),
        "in_progress" => Localizer.Get("agentPlan.now", "in progress"),
        _ => Localizer.Get("agentPlan.toDo", "to do"),
    };

    private static DockPanel Row(AiPlanEntry entry)
    {
        var mark = new TextBlock { Text = entry.Status == "completed" ? "☑" : entry.Status == "in_progress" ? "◐" : "☐", Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Top };
        var text = new TextBlock { Text = entry.Content, TextWrapping = TextWrapping.Wrap };
        foreach (var block in new[] { mark, text })
        {
            block.Classes.Add("small");
            if (entry.Status == "completed")
            {
                block.Classes.Add("muted");
            }
            else if (entry.Status == "in_progress")
            {
                block.FontWeight = FontWeight.SemiBold;
            }
        }

        DockPanel.SetDock(mark, Avalonia.Controls.Dock.Left);
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        AutomationProperties.SetName(text, entry.Content + " (" + StatusName(entry.Status) + ")");
        return new DockPanel { Margin = new Thickness(0, 1), Children = { mark, text } };
    }
}
