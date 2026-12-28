using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Views;

/// <summary>
/// AI Requests (ADR 0162): the requests beside the selected one's prompt or reply; in a narrow window they're above it.
/// An answer that is still coming is appended, and the end stays in view while the user is there.
/// </summary>
public sealed partial class AiRequestsView : UserControl, IPaneView
{
    /// <summary>The narrowest window with the list beside the text.</summary>
    private const double MinWidthForSides = 560;

    private readonly HeadingColorizer _headings;
    private AiRequestsViewModel? _viewModel;
    private (AiRequestRow? Row, int Part) _shown;
    private string _text = string.Empty;
    private bool? _sides;

    public AiRequestsView()
    {
        InitializeComponent();
        Editor.Options.AllowScrollBelowDocument = false;
        _headings = new HeadingColorizer(this);
        Editor.TextArea.TextView.LineTransformers.Add(_headings);
        ActualThemeVariantChanged += (_, _) => Editor.TextArea.TextView.Redraw();
        SizeChanged += (_, _) => Arrange();
        List.AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        Arrange();
    }

    /// <summary>The text shown (tests).</summary>
    internal string Text => Editor.Text;

    public void FocusPrimary() => Dispatcher.UIThread.Post(() =>
    {
        if (List.ItemCount > 0 && List.ContainerFromIndex(Math.Max(0, List.SelectedIndex))?.Focus(NavigationMethod.Tab) == true)
        {
            return;
        }

        List.Focus();
    }, DispatcherPriority.Loaded); // once its rows are there

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel = DataContext as AiRequestsViewModel;
        if (_viewModel is not null)
        {
            _viewModel.TextChanged += OnTextChanged;
            ShowText();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_viewModel is not null)
        {
            _viewModel.TextChanged -= OnTextChanged;
        }
    }

    private void OnTextChanged(object? sender, EventArgs e) => ShowText();

    private void ShowText()
    {
        if (_viewModel is not { } vm)
        {
            return;
        }

        var text = vm.Text;
        var shown = (vm.Selected, vm.Part);
        _headings.Headings = text.Headings;
        if (shown == _shown && text.Text.StartsWith(_text, StringComparison.Ordinal))
        {
            if (text.Text.Length > _text.Length)
            {
                var atEnd = Editor.VerticalOffset + Editor.ViewportHeight >= Editor.ExtentHeight - 2;
                Editor.Document.Insert(Editor.Document.TextLength, text.Text[_text.Length..]);
                if (atEnd)
                {
                    Dispatcher.UIThread.Post(Editor.ScrollToEnd, DispatcherPriority.Loaded);
                }
            }
        }
        else
        {
            Editor.Document = new TextDocument(text.Text);
            Editor.ScrollToHome();
        }

        _shown = shown;
        _text = text.Text;
        Editor.TextArea.TextView.Redraw();
    }

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } && List.SelectedItem is not null)
        {
            Editor.TextArea.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.C && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) && _viewModel is { } vm && vm.CopyCommand.CanExecute(null))
        {
            vm.CopyCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>The columns or rows that fit. Built again only when that changes, so the splitter's place stays.</summary>
    private void Arrange()
    {
        var sides = Bounds.Width is 0 or >= MinWidthForSides;
        if (sides == _sides)
        {
            return;
        }

        _sides = sides;
        (Body.ColumnDefinitions, Body.RowDefinitions) = sides
            ? (new ColumnDefinitions("2*,4,5*"), new RowDefinitions())
            : (new ColumnDefinitions(), new RowDefinitions("*,4,2*"));
        if (sides)
        {
            Body.ColumnDefinitions[0].MinWidth = 160;
            Body.ColumnDefinitions[2].MinWidth = 240;
        }
        else
        {
            Body.RowDefinitions[0].MinHeight = 48;
            Body.RowDefinitions[2].MinHeight = 80;
        }

        Place(Splitter, 1, sides);
        Place(Details, 2, sides);
        Splitter.ResizeDirection = sides ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        List.BorderThickness = sides ? new Thickness(0, 0, 1, 0) : new Thickness(0, 0, 0, 1);
    }

    private static void Place(Control control, int index, bool sides)
    {
        Grid.SetColumn(control, sides ? index : 0);
        Grid.SetRow(control, sides ? 0 : index);
    }

    /// <summary>The headings are the IDE's words, not the prompt's or the answer's: bold and in the link color.</summary>
    private sealed class HeadingColorizer(Control owner) : DocumentColorizingTransformer
    {
        public IReadOnlyList<(int Start, int Length)> Headings { get; set; } = [];

        protected override void ColorizeLine(DocumentLine line)
        {
            foreach (var (start, length) in Headings)
            {
                if (start == line.Offset && line.Length == length && length > 0)
                {
                    ChangeLinePart(line.Offset, line.EndOffset, element =>
                    {
                        var face = element.TextRunProperties.Typeface;
                        element.TextRunProperties.SetTypeface(new Typeface(face.FontFamily, face.Style, FontWeight.Bold));
                        if (owner.TryFindResource("Shell.Link", owner.ActualThemeVariant, out var brush) && brush is IBrush link)
                        {
                            element.TextRunProperties.SetForegroundBrush(link);
                        }
                    });
                }
            }
        }
    }
}
