using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Codalus.Shell.Controls;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Editor;

/// <summary>
/// The bar over an editor whose file has an agent turn's changes still to review (M88b, ADR 0144): who changed it and how
/// many changes are left, the previous and next change, Keep All, Undo All and Review (the turn's diff of the file). It
/// shows while the purple markers do; the change peek keeps or undoes one change.
/// </summary>
public sealed class AgentChangesBar : Border
{
    private readonly CodeEditorController _controller;
    private readonly IEditorServices _services;
    private readonly Func<int, bool> _goTo;
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _prompt = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0) };
    private readonly List<Button> _actions = [];

    public AgentChangesBar(CodeEditorController controller, IEditorServices services, Func<int, bool> goTo)
    {
        _controller = controller;
        _services = services;
        _goTo = goTo;
        _prompt.Classes.Add("muted");
        BorderThickness = new Thickness(0, 0, 0, 1);
        Padding = new Thickness(8, 1, 4, 1);
        IsVisible = false;
        this.Bind(BorderBrushProperty, this.GetResourceObservable("Shell.Border"));
        this.Bind(BackgroundProperty, this.GetResourceObservable("Shell.Panel"));
        AutomationProperties.SetName(this, Localizer.Get("agentEdits.name", "Agent changes to review"));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(IconButton("arrow-up", Localizer.Get("agentEdits.previous", "Previous Agent Change"), "ai.turns.previousEditorChange", () => _goTo(-1)));
        buttons.Children.Add(IconButton("arrow-down", Localizer.Get("agentEdits.next", "Next Agent Change"), "ai.turns.nextEditorChange", () => _goTo(1)));
        buttons.Children.Add(LabeledButton("check", Localizer.Get("agentEdits.keepAll", "Keep All"), Localizer.Get("agentEdits.keepAllTip", "Keep All: every change the turn made to this file"), "ai.turns.keepEditorFile", file => _services.AgentChanges?.KeepFileAsync(file)));
        buttons.Children.Add(LabeledButton("undo", Localizer.Get("agentEdits.undoAll", "Undo All"), Localizer.Get("agentEdits.undoAllTip", "Undo All: every change the turn made to this file, merged with your edits since"), "ai.turns.undoEditorFile", file => _services.AgentChanges?.UndoFileAsync(file)));
        buttons.Children.Add(LabeledButton("compare", Localizer.Get("agentEdits.review", "Review"), Localizer.Get("agentEdits.reviewTip", "Review: the turn's changes to this file in a diff"), null, file => _services.AgentChanges?.ReviewAsync(file)));
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);

        var icon = new Icon { Kind = "history", Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(icon, Avalonia.Controls.Dock.Left);
        DockPanel.SetDock(_text, Avalonia.Controls.Dock.Left);
        Child = new DockPanel { Children = { buttons, icon, _text, _prompt } };
        controller.AgentEditsChanged += (_, _) => Update();
    }

    /// <summary>What the bar says (tests): who changed the file and how many changes are left.</summary>
    internal string Text => _text.Text ?? string.Empty;

    /// <summary>Shows the bar while the file has agent changes to review, saying whose and how many.</summary>
    public void Update()
    {
        var edits = _controller.AgentEdits;
        if (_controller.AgentFile is not { } file || edits.Count == 0)
        {
            IsVisible = false;
            return;
        }

        _text.Text = edits.Count == 1
            ? Localizer.Format("agentEdits.oneChange", "{0} changed this file: 1 change to review", file.Agent)
            : Localizer.Format("agentEdits.changes", "{0} changed this file: {1} changes to review", file.Agent, edits.Count);
        ToolTip.SetTip(_text, _text.Text); // trimmed in a narrow editor
        _prompt.Text = file.Turn.Prompt ?? string.Empty;
        ToolTip.SetTip(_prompt, file.Turn.Prompt);
        IsVisible = true;
        foreach (var button in _actions)
        {
            button.IsEnabled = true;
        }
    }

    private string WithShortcut(string text, string? command) =>
        command is not null && _services.KeyLabel(command) is { } keys ? $"{text} ({keys})" : text;

    private Button IconButton(string icon, string name, string command, Action action)
    {
        var button = new Button { Content = new Icon { Kind = icon, Width = 14, Height = 14 } };
        button.Classes.Add("toolbar");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, WithShortcut(name, command));
        button.Click += (_, _) => action();
        return button;
    }

    private Button LabeledButton(string icon, string text, string tooltip, string? command, Func<EditorAgentFile, Task?> action)
    {
        var button = new Button { Content = text };
        button.Classes.AddRange(["toolbar", "iconText"]);
        ButtonIcon.SetKind(button, icon);
        AutomationProperties.SetName(button, text);
        ToolTip.SetTip(button, WithShortcut(tooltip, command));
        button.Click += async (_, _) =>
        {
            if (_controller.AgentFile is not { } file || action(file) is not { } running)
            {
                return;
            }

            // One at a time: a second click while the first merges would act on the file twice.
            foreach (var other in _actions)
            {
                other.IsEnabled = false;
            }

            try
            {
                await running.ConfigureAwait(true);
            }
            finally
            {
                foreach (var other in _actions)
                {
                    other.IsEnabled = true;
                }
            }
        };
        _actions.Add(button);
        return button;
    }
}
