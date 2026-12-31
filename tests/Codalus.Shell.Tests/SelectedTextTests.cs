using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Codalus.Shell.Controls;
using Codalus.Shell.Editor;
using Codalus.Shell.Theming;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// Selected text can be read in every theme (#1013): Fluent filled it with the system's accent color, whatever that was,
/// and left the text its color, dark on dark blue in Classic's Blue and Light and in every family's Light.
/// </summary>
public sealed class SelectedTextTests
{
    [AvaloniaFact]
    public void Selected_text_is_readable_in_every_theme()
    {
        var failures = new List<string>();
        foreach (var (id, variant) in ThemeService.Themes)
        {
            var content = new StackPanel
            {
                Children =
                {
                    new TextBox { Name = "Box", Text = "abc" },
                    new TextBox { Name = "ReadOnly", Text = "abc", IsReadOnly = true },
                    new ComboBox { Name = "Combo", IsEditable = true, Text = "abc" },
                    new NumericUpDown { Name = "Number", Value = 12 },
                    new AutoCompleteBox { Name = "AutoComplete", Text = "abc" },
                    new SelectableTextBlock { Name = "Text", Text = "abc" },
                    new SelectableTextBlock { Name = "Muted", Text = "abc", Classes = { "muted" } },
                },
            };
            var window = new Window { RequestedThemeVariant = variant, Content = content };
            window.Show();
            ShellFixture.Pump();

            var accent = Color("Shell.Accent", variant);
            var checkedCount = 0;
            foreach (var control in content.Children)
            {
                var (fill, text) = control.GetSelfAndVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } box
                    ? (box.SelectionBrush, box.SelectionForegroundBrush ?? box.Foreground)
                    : control is SelectableTextBlock block ? (block.SelectionBrush, block.SelectionForegroundBrush ?? block.Foreground) : default;
                var (fillColor, textColor) = (Assert.IsAssignableFrom<ISolidColorBrush>(fill).Color, Assert.IsAssignableFrom<ISolidColorBrush>(text).Color);
                checkedCount++;
                var required = Required(variant);
                if (fillColor != accent || PolishTests.Contrast(textColor, fillColor) < required)
                {
                    failures.Add(string.Create(CultureInfo.InvariantCulture, $"{ThemeService.Title(id)}, {control.Name}: {textColor} on {fillColor} is {PolishTests.Contrast(textColor, fillColor):0.00}:1, below {required}:1 or not the theme's accent"));
                }
            }

            Assert.Equal(7, checkedCount);
            window.Close();
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    /// <summary>A family's High contrast variant fills a selected row with the accent, so an accent selection in it wouldn't show.</summary>
    [AvaloniaFact]
    public void Text_selected_in_a_selected_row_stands_out_from_the_row_in_every_theme()
    {
        var failures = new List<string>();
        foreach (var (id, variant) in ThemeService.Themes)
        {
            var inList = new SelectableTextBlock { Text = "abc" };
            var inTree = new XmlNodeText { NodeName = "Name", NodeValue = "value" };
            var notSelected = new SelectableTextBlock { Text = "abc" };
            var window = new Window
            {
                RequestedThemeVariant = variant,
                Content = new StackPanel
                {
                    Children =
                    {
                        new ListBox { Items = { new ListBoxItem { Content = inList, IsSelected = true }, new ListBoxItem { Content = notSelected } } },
                        new TreeView { Items = { new TreeViewItem { Header = new StackPanel { Children = { inTree } }, IsSelected = true } } },
                    },
                },
            };
            window.Show();
            ShellFixture.Pump();

            var row = Color("Shell.Selection", variant);
            foreach (var block in new[] { inList, inTree })
            {
                var fill = Assert.IsAssignableFrom<ISolidColorBrush>(block.SelectionBrush).Color;
                var text = Assert.IsAssignableFrom<ISolidColorBrush>(block.SelectionForegroundBrush).Color;
                if (PolishTests.Contrast(fill, row) < 3 || PolishTests.Contrast(text, fill) < Required(variant))
                {
                    failures.Add($"{ThemeService.Title(id)}: {text} on {fill}, in a row filled with {row}");
                }
            }

            Assert.Equal(Color("Shell.Accent", variant), Assert.IsAssignableFrom<ISolidColorBrush>(notSelected.SelectionBrush).Color);
            window.Close();
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    /// <summary>
    /// The text views (Output, the Debug Console, C# Interactive, the read-only code views) select as the code editor does,
    /// whose selection keeps the text's colors.
    /// </summary>
    [AvaloniaFact]
    public void Text_views_select_in_the_code_editors_color_in_every_theme()
    {
        foreach (var (id, variant) in ThemeService.Themes)
        {
            var editor = new TextEditor { Text = "abc" };
            var window = new Window { RequestedThemeVariant = variant, Content = editor };
            window.Show();
            ShellFixture.Pump();

            var expected = Assert.IsAssignableFrom<ISolidColorBrush>(EditorTheme.For(id).Selection).Color;
            Assert.Equal((id, expected), (id, Assert.IsAssignableFrom<ISolidColorBrush>(editor.TextArea.SelectionBrush).Color));
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Text_views_follow_the_users_selection_color()
    {
        await using var f = ShellFixture.Create();
        static Color? Selection() => Application.Current!.TryGetResource("Shell.Editor.Selection", Application.Current.ActualThemeVariant, out var value) ? (value as ISolidColorBrush)?.Color : null;
        var own = Selection();
        var colors = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["editor.selectionBackground"] = "#123456" });
        await f.Shell.Workbench.Settings.SetAsync(ColorCustomizations.WorkbenchKey, colors, SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => Selection() == Avalonia.Media.Color.Parse("#123456"));

        await f.Shell.Workbench.Settings.SetAsync(ColorCustomizations.WorkbenchKey, JsonSerializer.SerializeToElement(new Dictionary<string, string>()), SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => Selection() == own);
    }

    private static double Required(ThemeVariant variant) => ThemeService.IsHighContrast(variant) && variant != ThemeService.HighContrast ? 7 : 4.5;

    private static Color Color(string key, ThemeVariant variant)
    {
        Assert.True(Application.Current!.TryGetResource(key, variant, out var value), $"{key} is not a color in {variant}");
        return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
    }
}
