using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Codalus.Workbench.Languages;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Controls;

/// <summary>Draws colors to pick from: the colors are the data here, not the theme's.</summary>
internal static class ColorDrawing
{
    private const double Square = 4;

    public static Color ToColor(CssColor color)
    {
        var (r, g, b, a) = color.ToBytes();
        return Color.FromArgb(a, r, g, b);
    }

    /// <summary>A color's square with its border, over a checkerboard when the color lets it through.</summary>
    public static void Swatch(DrawingContext context, Rect rect, Color color, IPen? border)
    {
        if (color.A < 255)
        {
            Checkerboard(context, rect, Math.Max(2, Math.Floor(rect.Height / 3)));
        }

        context.FillRectangle(new SolidColorBrush(color), rect);
        if (border is not null)
        {
            context.DrawRectangle(border, rect.Deflate(0.5));
        }
    }

    public static void Checkerboard(DrawingContext context, Rect rect, double square = Square)
    {
        using var clip = context.PushClip(rect);
        context.FillRectangle(Brushes.White, rect);
        for (var row = 0; row * square < rect.Height; row++)
        {
            for (var column = row % 2; column * square < rect.Width; column += 2)
            {
                context.FillRectangle(Brushes.Silver, new Rect(rect.X + (column * square), rect.Y + (row * square), square, square));
            }
        }
    }

    /// <summary>The ring that marks the picked point: white, between two dark lines, so it shows on every color.</summary>
    public static void Thumb(DrawingContext context, Point center, double radius)
    {
        context.DrawEllipse(null, new Pen(Brushes.Black, 4), center, radius, radius);
        context.DrawEllipse(null, new Pen(Brushes.White, 2), center, radius, radius);
    }

    public static LinearGradientBrush Gradient(bool vertical, params Color[] colors)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(vertical ? 0 : 1, vertical ? 1 : 0, RelativeUnit.Relative),
        };
        for (var i = 0; i < colors.Length; i++)
        {
            brush.GradientStops.Add(new GradientStop(colors[i], (double)i / (colors.Length - 1)));
        }

        return brush;
    }

    /// <summary>The focus ring (docs/ui-guidelines.md, Focus), drawn when the keyboard brought the focus.</summary>
    public static void FocusRing(DrawingContext context, Control control)
    {
        if (control.Classes.Contains(":focus-visible") && control.TryFindResource("Shell.Focus", control.ActualThemeVariant, out var value) && value is IBrush brush)
        {
            context.DrawRectangle(null, new Pen(brush, 2), new Rect(control.Bounds.Size).Inflate(2), 3, 3);
        }
    }
}

/// <summary>
/// A color picker's area: a hue's colors, its saturation across and its value (brightness) up. Drag, or move with the
/// arrow keys, ten times as far with Shift.
/// </summary>
public sealed class ColorArea : Control
{
    private double _hue;

    public ColorArea()
    {
        Focusable = true;
        ClipToBounds = false;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    /// <summary>The saturation, 0 to 1.</summary>
    public double Saturation { get; private set; }

    /// <summary>The value (brightness), 0 to 1.</summary>
    public double Brightness { get; private set; }

    /// <summary>The user picked a saturation and value.</summary>
    public event EventHandler? Picked;

    /// <summary>Shows a color, without raising <see cref="Picked"/>.</summary>
    public void Show(double hue, double saturation, double brightness)
    {
        (_hue, Saturation, Brightness) = (hue, saturation, brightness);
        AutomationProperties.SetItemStatus(this, Localizer.Format("colorPicker.area.status", "Saturation {0:0}%, brightness {1:0}%", saturation * 100, brightness * 100));
        InvalidateVisual();
    }

    private void Pick(double saturation, double brightness)
    {
        Show(_hue, Math.Clamp(saturation, 0, 1), Math.Clamp(brightness, 0, 1));
        Picked?.Invoke(this, EventArgs.Empty);
    }

    private void Pick(Point at) => Pick(at.X / Math.Max(1, Bounds.Width), 1 - (at.Y / Math.Max(1, Bounds.Height)));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Focus(NavigationMethod.Pointer);
            e.Pointer.Capture(this);
            Pick(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ReferenceEquals(e.Pointer.Captured, this) && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Pick(e.GetPosition(this));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.KeyModifiers == KeyModifiers.Shift ? 0.1 : 0.01;
        (double X, double Y)? move = e.Key switch
        {
            Key.Left => (-step, 0),
            Key.Right => (step, 0),
            Key.Up => (0, step),
            Key.Down => (0, -step),
            _ => null,
        };
        if (move is var (x, y) && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None)
        {
            Pick(Saturation + x, Brightness + y);
            e.Handled = true;
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(ColorDrawing.ToColor(CssColor.FromHsv(_hue, 1, 1, 1))), rect);
        context.FillRectangle(ColorDrawing.Gradient(vertical: false, Colors.White, Color.FromArgb(0, 255, 255, 255)), rect);
        context.FillRectangle(ColorDrawing.Gradient(vertical: true, Color.FromArgb(0, 0, 0, 0), Colors.Black), rect);
        ColorDrawing.Thumb(context, new Point(Saturation * rect.Width, (1 - Brightness) * rect.Height), 6);
        ColorDrawing.FocusRing(context, this);
    }
}

/// <summary>
/// A color picker's bar: the hues, or a color's opacity over a checkerboard. Drag, or move with the arrow keys, ten steps
/// with Shift or Page Up and Page Down.
/// </summary>
public sealed class ColorBar : RangeBase
{
    private Color? _color;
    private bool _showing;

    public ColorBar()
    {
        Focusable = true;
        ClipToBounds = false;
        Height = 12;
        SmallChange = 1;
        LargeChange = 10;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    /// <summary>The user picked a value.</summary>
    public event EventHandler? Picked;

    /// <summary>Shows a value, without raising <see cref="Picked"/>; <paramref name="color"/> is the opacity's, null for the hues.</summary>
    public void Show(double value, Color? color = null)
    {
        _showing = true;
        _color = color;
        Value = value;
        _showing = false;
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty)
        {
            InvalidateVisual();
            if (!_showing)
            {
                Picked?.Invoke(this, EventArgs.Empty); // the pointer, the keys and a screen reader's change alike
            }
        }
    }

    private void Pick(Point at) => Value = Minimum + (Math.Clamp(at.X / Math.Max(1, Bounds.Width), 0, 1) * (Maximum - Minimum));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Focus(NavigationMethod.Pointer);
            e.Pointer.Capture(this);
            Pick(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ReferenceEquals(e.Pointer.Captured, this) && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Pick(e.GetPosition(this));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.KeyModifiers == KeyModifiers.Shift ? LargeChange : SmallChange;
        double? value = e.Key switch
        {
            Key.Left or Key.Down => Value - step,
            Key.Right or Key.Up => Value + step,
            Key.PageDown => Value - LargeChange,
            Key.PageUp => Value + LargeChange,
            Key.Home => Minimum,
            Key.End => Maximum,
            _ => null,
        };
        if (value is { } to && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None)
        {
            Value = Math.Clamp(to, Minimum, Maximum);
            e.Handled = true;
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        IBrush fill;
        if (_color is { } color)
        {
            ColorDrawing.Checkerboard(context, rect);
            fill = ColorDrawing.Gradient(vertical: false, new Color(0, color.R, color.G, color.B), new Color(255, color.R, color.G, color.B));
        }
        else
        {
            fill = ColorDrawing.Gradient(vertical: false, Colors.Red, Colors.Yellow, Colors.Lime, Colors.Cyan, Colors.Blue, Colors.Magenta, Colors.Red);
        }

        context.FillRectangle(fill, rect);
        ColorDrawing.Thumb(context, new Point((Value - Minimum) / (Maximum - Minimum) * rect.Width, rect.Height / 2), 6);
        ColorDrawing.FocusRing(context, this);
    }
}

/// <summary>A color's square, over a checkerboard when it isn't opaque.</summary>
public sealed class ColorSquare : Control
{
    private CssColor _color;

    public CssColor Color
    {
        get => _color;
        set
        {
            _color = value;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context) =>
        ColorDrawing.Swatch(context, new Rect(Bounds.Size), ColorDrawing.ToColor(_color), this.TryFindResource("Shell.MutedForeground", ActualThemeVariant, out var value) && value is IBrush brush ? new Pen(brush) : null);
}
