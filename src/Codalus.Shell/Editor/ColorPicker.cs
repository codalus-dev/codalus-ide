using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using Codalus.Shell.Controls;
using Codalus.Workbench.Languages;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Editor;

/// <summary>
/// The color picker of the editor's color squares (issue 903), a browser inspector's: an area of saturation and
/// brightness, bars of hue and opacity, the format the color is written in with each number to type, and the file's other
/// colors. The document changes as the color does; all of it is one undo step. Enter or a click elsewhere keeps it, Escape
/// puts back the color the picker opened on. An edit from elsewhere closes it, so it never writes over other text.
/// </summary>
public sealed class ColorPicker
{
    private const double ContentWidth = 264;
    private const int MaxFileColors = 20;
    private const string HexLabel = "HEX";

    private readonly Popup _popup;
    private readonly Border _frame;
    private readonly ColorArea _area = new() { Height = 140 };
    private readonly ColorBar _hueBar = new() { Maximum = 360 };
    private readonly ColorBar _alphaBar = new() { Maximum = 100 };
    private readonly ColorSquare _preview = new() { Width = 36, Height = 36, Margin = new Thickness(0, 0, 12, 0) };
    private readonly ComboBox _formats = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Grid _boxes = new() { ColumnSpacing = 6 };
    private readonly TextBlock _fileColorsTitle = new() { Classes = { "muted", "small" }, Text = Localizer.Get("colorPicker.fileColors", "Colors in this file") };
    private readonly WrapPanel _fileColors = new() { ItemSpacing = 4, LineSpacing = 4 };
    private readonly List<FormatChoice> _choices;
    private readonly List<TextBox> _values = [];

    private TextEditor? _editor;
    private TextAnchor? _start;
    private int _length;
    private object _undoGroup = new();
    private bool _wrote;
    private bool _writing;
    private bool _syncing;

    private CssColor _color;
    private CssColorSyntax _syntax;
    private double _hue;
    private double _saturation;

    public ColorPicker(Control owner)
    {
        _choices = [.. Enum.GetValues<CssColorFormat>().Select(f => new FormatChoice(f))];
        _formats.ItemTemplate = new FuncDataTemplate<FormatChoice>((choice, _) => choice is null ? null : FormatRow(choice));
        _formats.SelectionBoxItemTemplate = new FuncDataTemplate<FormatChoice>((choice, _) => new TextBlock { Text = choice?.Title });

        Name(_area, Localizer.Get("colorPicker.area", "Saturation and brightness"));
        Name(_hueBar, Localizer.Get("colorPicker.hue", "Hue"));
        Name(_alphaBar, Localizer.Get("colorPicker.opacity", "Opacity"));
        Name(_formats, Localizer.Get("colorPicker.format", "Color format"));

        _area.Picked += (_, _) => PickHsv(_hue, _area.Saturation, _area.Brightness);
        _hueBar.Picked += (_, _) => PickHsv(_hueBar.Value, _saturation, _area.Brightness);
        _alphaBar.Picked += (_, _) => Pick(_color with { Alpha = _alphaBar.Value / 100 });
        _formats.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _formats.SelectedItem is FormatChoice choice)
            {
                _syntax = _syntax with { Format = choice.Format };
                BuildBoxes();
                Write();
                ShowColor();
            }
        };

        var bars = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { _hueBar, _alphaBar } };
        DockPanel.SetDock(_preview, Avalonia.Controls.Dock.Left);
        var body = new StackPanel
        {
            Spacing = 12,
            Width = ContentWidth,
            Children =
            {
                _area,
                new DockPanel { Children = { _preview, bars } },
                _formats,
                _boxes,
                _fileColorsTitle,
                _fileColors,
            },
        };
        _fileColorsTitle.Margin = new Thickness(0, 0, 0, -6);
        _frame = new Border { Child = body, Classes = { "overlay" }, Padding = new Thickness(12) };
        Name(_frame, Localizer.Get("colorPicker.name", "Color picker"));

        _popup = new Popup
        {
            Child = _frame,
            IsLightDismissEnabled = true,
            WindowManagerAddShadowHint = true,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupAnchor.BottomLeft,
            PlacementGravity = PopupGravity.BottomRight,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideX | PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideY,
            PlacementTarget = owner,
        };
        _popup.Closed += (_, _) => OnClosed();
        _frame.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _formats.DropDownClosed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // The closed list left the focus with the code, under the open picker: what's typed next went there.
            if (IsOpen && !_frame.IsKeyboardFocusWithin)
            {
                _formats.Focus();
            }
        });
    }

    /// <summary>The popup; the editor view adds it to its tree.</summary>
    public Popup Popup => _popup;

    public bool IsOpen => _popup.IsOpen;

    /// <summary>The color shown and how it's written (tests).</summary>
    public (CssColor Color, CssColorSyntax Syntax) Current => (_color, _syntax);

    internal ColorArea Area => _area;

    internal ColorBar HueBar => _hueBar;

    internal ColorBar OpacityBar => _alphaBar;

    internal ComboBox Formats => _formats;

    internal IReadOnlyList<TextBox> Values => _values;

    internal IReadOnlyList<Button> FileColors => [.. _fileColors.Children.OfType<Button>()];

    /// <summary>Opens on a color of <paramref name="editor"/>'s document; <paramref name="fileColors"/> are the ones it offers.</summary>
    public void Show(TextEditor editor, ColorPick pick, IEnumerable<CssColorSpan> fileColors)
    {
        Close();
        _editor = editor;
        _start = editor.Document.CreateAnchor(pick.Offset);
        _start.MovementType = AnchorMovementType.BeforeInsertion;
        _length = pick.Length;
        _undoGroup = new object();
        _wrote = false;
        (_color, _syntax) = (pick.Color, pick.Syntax);
        (_hue, _saturation, _) = _color.ToHsv();
        editor.Document.Changed += OnDocumentChanged;

        ShowFileColors(fileColors);
        BuildBoxes();
        ShowColor();
        _popup.PlacementTarget = editor.TextArea.TextView;
        _popup.PlacementRect = new Rect(pick.Anchor.X, pick.Anchor.Y - editor.TextArea.TextView.DefaultLineHeight, 1, editor.TextArea.TextView.DefaultLineHeight);
        _popup.IsOpen = true;

        // The first number, selected: typing replaces it. Once more after the popup's first layout.
        FocusFirst();
        Avalonia.Threading.Dispatcher.UIThread.Post(FocusFirst, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void FocusFirst()
    {
        if (IsOpen && _values.Count > 0)
        {
            _values[0].Focus();
            _values[0].SelectAll();
        }
    }

    public void Close() => _popup.IsOpen = false;

    private void OnClosed()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        editor.Document.Changed -= OnDocumentChanged;
        _editor = null;
        _start = null;
        var focused = TopLevel.GetTopLevel(editor)?.FocusManager?.GetFocusedElement();
        if (focused is null or not Visual || focused is Visual visual && (visual == _frame || _frame.IsVisualAncestorOf(visual)))
        {
            editor.TextArea.Focus(); // Enter and Escape: back to the code; a click elsewhere took the focus itself
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_formats.IsDropDownOpen)
        {
            return; // the list's own Enter and Escape
        }

        if (e.Key == Key.Escape)
        {
            Revert();
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.Source is not Button)
        {
            Close();
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ the document

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (!_writing)
        {
            Close(); // undo, an agent's edit, a reload: the text isn't the picker's any more
        }
    }

    private void Write()
    {
        if (_editor?.Document is not { } document || _start is not { IsDeleted: false } start)
        {
            return;
        }

        var text = _color.Format(_syntax, _hue);
        if (document.GetText(start.Offset, _length) == text)
        {
            return;
        }

        _writing = true;
        try
        {
            // Every change since the picker opened is one step to undo.
            if (_wrote)
            {
                document.UndoStack.StartContinuedUndoGroup(_undoGroup);
            }
            else
            {
                document.UndoStack.StartUndoGroup(_undoGroup);
            }

            document.Replace(start.Offset, _length, text);
            document.UndoStack.EndUndoGroup();
            _length = text.Length;
            _wrote = true;
        }
        finally
        {
            _writing = false;
        }
    }

    /// <summary>Puts back the text the picker opened on, as undoing its step does: a file it had saved is unmodified again.</summary>
    private void Revert()
    {
        if (_wrote && _editor?.Document.UndoStack is { CanUndo: true } undo && ReferenceEquals(undo.LastGroupDescriptor, _undoGroup))
        {
            _writing = true;
            undo.Undo();
            _writing = false;
        }
    }

    // ------------------------------------------------------------------ the color

    private void PickHsv(double hue, double saturation, double value)
    {
        (_hue, _saturation) = (hue, saturation);
        Pick(CssColor.FromHsv(hue, saturation, value, _color.Alpha));
    }

    /// <summary>The user picked a color: written, and shown everywhere but in <paramref name="typedIn"/>, the box they type in.</summary>
    private void Pick(CssColor color, TextBox? typedIn = null)
    {
        _color = color;
        if (_syntax.Format == CssColorFormat.Name && CssColorNames.Find(color) is null)
        {
            _syntax = _syntax with { Format = CssColorFormat.Hex }; // no name for it
            NameBox(_values[0], (TextBlock)((StackPanel)_values[0].Parent!).Children[1], HexLabel); // the box stays: it may be the one typed in
        }

        Write();
        ShowColor(typedIn);
    }

    /// <summary>A color from elsewhere (typed, pasted, another of the file's): its own hue and saturation, where it has them.</summary>
    private void PickOther(CssColor color, TextBox? typedIn = null)
    {
        var (hue, saturation, value) = color.ToHsv(_hue);
        (_hue, _saturation) = (hue, value > 0 ? saturation : _saturation);
        Pick(color, typedIn);
    }

    private void ShowColor(TextBox? except = null)
    {
        _syncing = true;
        var (_, _, value) = _color.ToHsv(_hue);
        _area.Show(_hue, _saturation, value);
        _hueBar.Show(_hue);
        _alphaBar.Show(_color.Alpha * 100, ColorDrawing.ToColor(_color));
        _preview.Color = _color;

        foreach (var choice in _choices)
        {
            choice.SetText(_color.Format(_syntax with { Format = choice.Format }, _hue));
        }

        // Name is a choice only for a color that has one.
        var named = CssColorNames.Find(_color) is not null;
        if (_formats.ItemCount != (named ? _choices.Count : _choices.Count - 1))
        {
            _formats.ItemsSource = _choices.Where(c => named || c.Format != CssColorFormat.Name).ToList();
        }

        _formats.SelectedItem = _choices[(int)_syntax.Format];
        var texts = BoxTexts();
        for (var i = 0; i < _values.Count; i++)
        {
            if (_values[i] != except)
            {
                _values[i].Text = texts[i];
                _values[i].Classes.Remove("invalid");
            }
        }

        _syncing = false;
    }

    // ------------------------------------------------------------------ the numbers

    /// <summary>The boxes' texts: the whole color for a hex color or a name, else its three numbers and its opacity.</summary>
    private string[] BoxTexts()
    {
        var channels = CssColor.ChannelsOf(_syntax.Format);
        if (channels.Count == 0)
        {
            return [_color.Format(_syntax)];
        }

        var values = _color.ToChannels(_syntax.Format, _hue);
        return [channels[0].Format(values[0]), channels[1].Format(values[1]), channels[2].Format(values[2]), s_opacity.Format(_color.Alpha * 100)];
    }

    private static readonly CssColorChannel s_opacity = new("A", 0, 100, 1, 1, "%");

    private void BuildBoxes()
    {
        _values.Clear();
        _boxes.Children.Clear();
        _boxes.ColumnDefinitions.Clear();
        var channels = CssColor.ChannelsOf(_syntax.Format);
        if (channels.Count == 0)
        {
            AddBox(null, _syntax.Format == CssColorFormat.Name ? Localizer.Get("colorPicker.colorName", "Name") : HexLabel);
            return;
        }

        foreach (var channel in channels.Append(s_opacity))
        {
            AddBox(channel, channel.Unit.Length > 0 ? $"{channel.Label} {channel.Unit}" : channel.Label);
        }
    }

    private void AddBox(CssColorChannel? channel, string label)
    {
        var box = new TextBox { MinWidth = 0, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 0) };
        var index = _values.Count;
        box.PropertyChanged += (_, e) =>
        {
            // Not TextChanged, which comes later: the picker's own texts would read as typed.
            if (e.Property == TextBox.TextProperty && !_syncing)
            {
                Typed(box, index);
            }
        };
        box.LostFocus += (_, _) =>
        {
            if (IsOpen && _values.Contains(box))
            {
                ShowColor(); // what isn't a color goes, and a number is written as the document has it
            }
        };
        if (channel is not null)
        {
            box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key is Key.Up or Key.Down && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None)
                {
                    Step(index, channel, (e.Key == Key.Up ? 1 : -1) * channel.Step * (e.KeyModifiers == KeyModifiers.Shift ? 10 : 1));
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
        }

        var caption = new TextBlock { Classes = { "muted", "small" }, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        NameBox(box, caption, label);
        var cell = new StackPanel { Children = { box, caption } };
        Grid.SetColumn(cell, index);
        _boxes.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        _boxes.Children.Add(cell);
        _values.Add(box);
    }

    private static void NameBox(TextBox box, TextBlock caption, string label)
    {
        caption.Text = label;
        Name(box, label);
    }

    /// <summary>Text typed in a box: its number, or a whole color (pasted into any of them).</summary>
    private void Typed(TextBox box, int index)
    {
        var text = (box.Text ?? string.Empty).Trim();
        var channels = CssColor.ChannelsOf(_syntax.Format);
        CssColor? color = null;
        if (channels.Count > 0
            && double.TryParse(text.TrimEnd('%'), System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            SetNumber(index, number, box);
            box.Classes.Remove("invalid");
            return;
        }

        if (CssColor.TryParse(text, out var whole, out _) || (channels.Count == 0 && CssColor.TryParse("#" + text, out whole, out _)))
        {
            color = whole;
        }

        box.Classes.Set("invalid", color is null);
        if (color is { } typed)
        {
            PickOther(typed, box);
        }
    }

    private void Step(int index, CssColorChannel channel, double by)
    {
        var value = index == 3 ? _color.Alpha * 100 : _color.ToChannels(_syntax.Format, _hue)[index];
        SetNumber(index, Math.Clamp(value + by, channel.Minimum, channel.Maximum), null);
        _values[index].SelectAll();
    }

    private void SetNumber(int index, double number, TextBox? typedIn)
    {
        if (index == 3)
        {
            Pick(_color with { Alpha = Math.Clamp(number, 0, 100) / 100 }, typedIn);
            return;
        }

        var values = _color.ToChannels(_syntax.Format, _hue);
        values[index] = number;
        var color = CssColor.FromChannels(_syntax.Format, values, _color.Alpha);
        if (CssColor.ChannelsOf(_syntax.Format)[index].Label == "H")
        {
            // A gray keeps the hue typed for it, though its color doesn't have one.
            _hue = color.ToHsv(((number % 360) + 360) % 360).Hue;
        }

        PickOther(color, typedIn);
    }

    // ------------------------------------------------------------------ the file's colors

    private void ShowFileColors(IEnumerable<CssColorSpan> colors)
    {
        _fileColors.Children.Clear();

        // The most used first.
        foreach (var color in colors.GroupBy(c => c.Color.ToBytes()).OrderByDescending(g => g.Count()).Take(MaxFileColors).Select(g => g.First()))
        {
            var text = color.Color.Format(color.Syntax);
            var button = new Button { Classes = { "colorSquare" }, Width = 22, Height = 22, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), BorderThickness = new Thickness(0), Content = new ColorSquare { Color = color.Color, Width = 22, Height = 22 } };
            Name(button, text);
            ToolTip.SetTip(button, text);
            button.Click += (_, _) => PickOther(color.Color);
            _fileColors.Children.Add(button);
        }

        _fileColors.IsVisible = _fileColorsTitle.IsVisible = _fileColors.Children.Count > 1;
    }

    // ------------------------------------------------------------------ the formats

    /// <summary>A format of the list, with the color as it writes it.</summary>
    private sealed class FormatChoice(CssColorFormat format)
    {
        public CssColorFormat Format { get; } = format;

        public string Title { get; } = format switch
        {
            CssColorFormat.Name => Localizer.Get("colorPicker.colorName", "Name"),
            CssColorFormat.Lab => "Lab",
            CssColorFormat.Lch => "LCH",
            CssColorFormat.Oklab => "Oklab",
            CssColorFormat.Oklch => "OKLCH",
            _ => format.ToString().ToUpperInvariant(),
        };

        public string Text { get; private set; } = string.Empty;

        public event Action? Changed;

        public void SetText(string text)
        {
            Text = text;
            Changed?.Invoke();
        }

        public override string ToString() => Title; // the list's type-ahead and a screen reader
    }

    private static DockPanel FormatRow(FormatChoice choice)
    {
        var title = new TextBlock { Text = choice.Title, Width = 52 };
        var text = new TextBlock { Classes = { "muted" }, Text = choice.Text, TextTrimming = TextTrimming.CharacterEllipsis };
        choice.Changed += () => text.Text = choice.Text;
        DockPanel.SetDock(title, Avalonia.Controls.Dock.Left);
        return new DockPanel { Children = { title, text } };
    }

    private static void Name(Control control, string name) => AutomationProperties.SetName(control, name);
}
