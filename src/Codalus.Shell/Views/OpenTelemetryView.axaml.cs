using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Views;

/// <summary>The OpenTelemetry window (M80): the traces, logs or metrics, and the selected one's spans, text or chart.</summary>
public sealed partial class OpenTelemetryView : UserControl, IPaneView
{
    /// <summary>The width from which the details are right of the list; a narrower window has them under it from <see cref="TallFrom"/>, else none.</summary>
    private const double WideFrom = 800;

    private const double TallFrom = 380;

    public static readonly StyledProperty<bool> HasRoomForDetailsProperty = AvaloniaProperty.Register<OpenTelemetryView, bool>(nameof(HasRoomForDetails), true);

    private Avalonia.Controls.Dock? _details;

    public OpenTelemetryView()
    {
        InitializeComponent();
        Arrange(Avalonia.Controls.Dock.Right);
        SizeChanged += (_, e) =>
        {
            Avalonia.Controls.Dock? place = e.NewSize.Width >= WideFrom ? Avalonia.Controls.Dock.Right : e.NewSize.Height >= TallFrom ? Avalonia.Controls.Dock.Bottom : null;
            if (place != _details)
            {
                Arrange(place);
            }
        };
        foreach (var list in new[] { SpanList, LogList })
        {
            // Before the list, which takes Enter to select its row.
            list.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
                {
                    _ = Model?.GoToSourceAsync();
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
            list.DoubleTapped += (_, _) => _ = Model?.GoToSourceAsync();
        }

        // Enter on a trace goes on to its spans.
        TraceList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && HasRoomForDetails)
            {
                Focus(SpanList);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        foreach (var list in new[] { TraceList, SpanList, LogList, MetricList })
        {
            list.ContextRequested += (_, e) =>
            {
                if (e.Source is StyledElement { DataContext: { } under } && list.Items.Contains(under))
                {
                    list.SelectedItem = under;
                }

                if (list.SelectedItem is not null && Model is { } model)
                {
                    MenuEntry.OpenRowMenu(new ContextMenu { ItemsSource = MenuItems(model) }, list, e);
                }
            };
        }
    }

    /// <summary>Whether the window is large enough for the details next to the list.</summary>
    public bool HasRoomForDetails
    {
        get => GetValue(HasRoomForDetailsProperty);
        set => SetValue(HasRoomForDetailsProperty, value);
    }

    private OpenTelemetryViewModel? Model => DataContext as OpenTelemetryViewModel;

    public void FocusPrimary()
    {
        if (Model is not { HasRows: true } model)
        {
            Views.Focus();
            return;
        }

        Focus(model.IsTraces ? TraceList : model.IsLogs ? LogList : MetricList);
    }

    /// <summary>The menu of the selected row (tests): the details' links.</summary>
    internal static List<Control> MenuItems(OpenTelemetryViewModel model)
    {
        var items = new List<Control>();
        if (!model.IsMetrics)
        {
            items.Add(MenuEntry.Create(Localizer.Get("telemetry.goToSource", "Go to Source"), "go-to", model.GoToSourceCommand));
        }

        if (model.IsTraces)
        {
            items.Add(MenuEntry.Create(Localizer.Get("telemetry.showLogs", "Show Logs"), "output", model.ShowLogsCommand));
            items.Add(MenuEntry.Create(Localizer.Get("telemetry.copyHttp", "Copy as .http"), "copy", model.CopyHttpCommand));
        }
        else if (model.IsLogs)
        {
            items.Add(MenuEntry.Create(Localizer.Get("telemetry.showTrace", "Show Trace"), "radar", model.ShowTraceCommand));
        }

        items.Add(MenuEntry.Create(Localizer.Get("telemetry.copy", "Copy"), "copy", model.CopyCommand));
        return items;
    }

    private static void Focus(ListBox list)
    {
        if (list.SelectedIndex < 0 && list.ItemCount > 0)
        {
            list.SelectedIndex = 0;
        }

        if (list.ContainerFromIndex(Math.Max(0, list.SelectedIndex)) is not { } row || !row.Focus(NavigationMethod.Directional))
        {
            list.Focus();
        }
    }

    private void Arrange(Avalonia.Controls.Dock? details)
    {
        _details = details;
        Body.ColumnDefinitions = details == Avalonia.Controls.Dock.Right ? new ColumnDefinitions("9*,4,11*") : [];
        Body.RowDefinitions = details == Avalonia.Controls.Dock.Bottom ? new RowDefinitions("*,4,*") : [];
        Splitter.ResizeDirection = details == Avalonia.Controls.Dock.Bottom ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        HasRoomForDetails = details is not null;
        foreach (var (control, at) in new (Control, int)[] { (Splitter, 1), (Details, 2) })
        {
            Grid.SetColumn(control, details == Avalonia.Controls.Dock.Right ? at : 0);
            Grid.SetRow(control, details == Avalonia.Controls.Dock.Bottom ? at : 0);
        }
    }
}
