using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Codalus.Shell.Terminal;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Terminal;

namespace Codalus.Shell.Views;

/// <summary>A terminal session with its scroll bar, in the terminal's font and colors: a task's console (M89).</summary>
public sealed class ConsolePane : DockPanel
{
    private readonly ScrollBar _scroll = new() { Orientation = Orientation.Vertical, AllowAutoHide = true };
    private TerminalAppearance? _appearance;

    public ConsolePane()
    {
        SetDock(_scroll, Avalonia.Controls.Dock.Right);
        Children.Add(_scroll);
        Children.Add(Terminal);
        Terminal.ViewportChanged += (_, _) => SyncScroll();
        Terminal.LinkActivated += (_, link) => OpenLink?.Invoke(link);
        _scroll.Scroll += (_, e) => Terminal.ScrollTo((int)Math.Round(e.NewValue));
    }

    public TerminalControl Terminal { get; } = new();

    public Action<TerminalLinkActivation>? OpenLink { get; set; }

    public TerminalSession? Session
    {
        get => Terminal.Session;
        set
        {
            Terminal.Session = value;
            SyncScroll();
        }
    }

    public TerminalAppearance? Appearance
    {
        get => _appearance;
        set
        {
            if (_appearance is not null)
            {
                _appearance.PropertyChanged -= OnAppearanceChanged;
            }

            _appearance = value;
            if (value is not null)
            {
                value.PropertyChanged += OnAppearanceChanged;
                Apply(value);
            }
        }
    }

    private void OnAppearanceChanged(object? sender, PropertyChangedEventArgs e) => Apply(_appearance!);

    private void Apply(TerminalAppearance appearance)
    {
        Terminal.SetFont(appearance.FontFamily, appearance.FontSize);
        Terminal.Palette = appearance.Palette;
        Terminal.CopyOnSelect = appearance.CopyOnSelect;
    }

    private void SyncScroll()
    {
        _scroll.Maximum = Terminal.MaximumTop;
        _scroll.ViewportSize = Terminal.Rows;
        _scroll.Value = Terminal.ViewportTop;
        _scroll.IsVisible = Terminal.MaximumTop > 0;
    }
}
