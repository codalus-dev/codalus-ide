using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Codalus.Shell.Controls;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>
/// A schema compare's page (M70d, ADR 0133): the differences on the left, each checked to go in the script; the
/// selected one's details on the right; Compare Definitions for a diff, and Generate Script for a query editor on the
/// target.
/// </summary>
public sealed class SchemaCompareView : UserControl, IPaneView
{
    private readonly SchemaCompareViewModel _vm;
    private readonly ListBox _list = new() { Background = Brushes.Transparent };
    private readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
    private readonly TextBlock _notes = new() { Margin = new Thickness(10, 2), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { Margin = new Thickness(10, 2), TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _details = new() { Margin = new Thickness(10, 6), TextWrapping = TextWrapping.Wrap };

    public SchemaCompareView(SchemaCompareViewModel vm, EditorFont? font = null)
    {
        _vm = vm;
        DataContext = vm;
        _summary.Classes.Add("muted");
        _notes.Classes.Add("muted");
        if (font is not null)
        {
            _details.FontFamily = font.Family;
        }

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 3) };
        toolbar.Children.Add(Button("refresh", null, vm.CompareCommand, Localizer.Get("msg.schemaCompare.compareAgain", "Compare Again")));
        toolbar.Children.Add(Button(null, Localizer.Get("msg.schemaCompare.generateScript", "Generate Script"), vm.GenerateScriptCommand, Localizer.Get("msg.schemaCompare.generateScriptTip", "Open the checked differences' script in a query editor on the target, to read, change and run")));
        toolbar.Children.Add(Button("compare", null, vm.CompareDefinitionsCommand, Localizer.Get("msg.schemaCompare.compareDefinitions", "Compare Definitions")));
        toolbar.Children.Add(Button(null, Localizer.Get("msg.schemaCompare.checkAll", "Check All"), vm.CheckAllCommand, Localizer.Get("msg.schemaCompare.checkAllTip", "Put every difference in the script")));
        toolbar.Children.Add(Button(null, Localizer.Get("msg.schemaCompare.uncheckAll", "Uncheck All"), vm.UncheckAllCommand, Localizer.Get("msg.schemaCompare.uncheckAllTip", "Leave every difference out of the script")));
        toolbar.Children.Add(_summary);

        _list.ItemTemplate = new FuncDataTemplate<SchemaDifferenceRow>((row, _) =>
        {
            if (row is null)
            {
                return new Panel();
            }

            var line = new DockPanel { Margin = new Thickness(2, 1) };
            var check = new CheckBox { IsChecked = row.IsChecked, IsVisible = vm.CanScript, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            AutomationProperties.SetName(check, Localizer.Format("msg.schemaCompare.inScript", "{0} in the script", row.AccessibleName));
            check.IsCheckedChanged += (_, _) => row.IsChecked = check.IsChecked == true;
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SchemaDifferenceRow.IsChecked))
                {
                    check.IsChecked = row.IsChecked;
                }
            };
            var change = new TextBlock { Text = row.Change, Width = 60, VerticalAlignment = VerticalAlignment.Center };
            change.Classes.Add("muted");
            var kind = new TextBlock { Text = row.Kind, Width = 80, VerticalAlignment = VerticalAlignment.Center };
            kind.Classes.Add("muted");
            DockPanel.SetDock(check, Avalonia.Controls.Dock.Left);
            DockPanel.SetDock(change, Avalonia.Controls.Dock.Left);
            DockPanel.SetDock(kind, Avalonia.Controls.Dock.Left);
            line.Children.Add(check);
            line.Children.Add(change);
            line.Children.Add(kind);
            line.Children.Add(new TextBlock { Text = row.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(line, row.AccessibleName);
            return line;
        });
        _list.ItemsSource = vm.Differences;
        AutomationProperties.SetName(_list, Localizer.Get("msg.schemaCompare.differences", "Differences"));
        _list.SelectionChanged += (_, _) => vm.Selected = _list.SelectedItem as SchemaDifferenceRow;
        _list.DoubleTapped += (_, _) => vm.CompareDefinitionsCommand.Execute(null);

        var details = new ScrollViewer { Content = _details, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        AutomationProperties.SetName(_details, Localizer.Get("msg.schemaCompare.details", "Details"));
        var split = new Avalonia.Controls.Grid { ColumnDefinitions = new ColumnDefinitions("2*,Auto,3*") };
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Width = 4 };
        Avalonia.Controls.Grid.SetColumn(splitter, 1);
        Avalonia.Controls.Grid.SetColumn(details, 2);
        split.Children.Add(new ScrollViewer { Content = _list });
        split.Children.Add(splitter);
        split.Children.Add(details);

        var top = new StackPanel();
        top.Children.Add(toolbar);
        top.Children.Add(_notes);
        top.Children.Add(_message);
        var root = new DockPanel();
        DockPanel.SetDock(top, Avalonia.Controls.Dock.Top);
        root.Children.Add(top);
        root.Children.Add(split);
        Content = root;

        vm.PropertyChanged += OnChanged;
        Update();
    }

    public SchemaCompareViewModel ViewModel => _vm;

    /// <summary>
    /// The selected difference (the first), whose row takes the focus: a <see cref="ListBox"/> itself takes none. While
    /// the compare runs there's none, so the pane keeps the focus (drawing no border) until the differences come.
    /// </summary>
    public void FocusPrimary()
    {
        if (_list.ContainerFromIndex(Math.Max(0, _list.SelectedIndex)) is { } row)
        {
            row.Focus(NavigationMethod.Tab);
            return;
        }

        _focusWhenListed = true;
        PaneHost.Of(this)?.Focus(); // no keyboard focus border: nothing was tabbed to
    }

    /// <summary>The page was focused before it had differences: the first takes the focus when they come.</summary>
    private bool _focusWhenListed;

    public ListBox List => _list;

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Ui.Post(Update);

    private void Update()
    {
        _summary.Text = _vm.IsBusy ? Localizer.Get("msg.schemaCompare.comparing", "Comparing…") : _vm.Summary;
        _notes.Text = _vm.Notes;
        _notes.IsVisible = _vm.Notes.Length > 0;
        _message.Text = _vm.Message;
        _message.IsVisible = !_vm.IsBusy && _vm.Message is { Length: > 0 };
        _details.Text = _vm.DetailsText;
        if (!ReferenceEquals(_list.SelectedItem, _vm.Selected))
        {
            _list.SelectedItem = _vm.Selected;
        }

        // Still the pane's focus (nothing else was clicked meanwhile): the first difference, once its row is made.
        if (_focusWhenListed && !_vm.IsBusy && _vm.Differences.Count > 0)
        {
            _focusWhenListed = false;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (PaneHost.Of(this) is { IsFocused: true })
                {
                    FocusPrimary();
                }
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    private static Button Button(string? icon, string? text, System.Windows.Input.ICommand command, string tip)
    {
        var button = new Button { Command = command, Content = icon is not null ? new Icon { Kind = icon } : text };
        button.Classes.Add("toolbar");
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, text is { Length: > 2 } ? text : tip);
        return button;
    }
}
