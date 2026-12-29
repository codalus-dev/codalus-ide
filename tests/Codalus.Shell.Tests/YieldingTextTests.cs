using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Codalus.Shell.Controls;

namespace Codalus.Shell.Tests;

/// <summary>QA: a transitive package's source shrank to "C…" beside a long name in a narrow Solution Explorer.</summary>
public sealed class YieldingTextTests
{
    [AvaloniaTheory]
    [InlineData(400, false, false)]
    [InlineData(120, false, true)]
    [InlineData(YieldingText.Narrowest - 1, true, false)]
    [InlineData(0, true, false)]
    public void It_trims_down_to_a_readable_width_and_then_goes(double width, bool gone, bool trimmed)
    {
        var text = new YieldingText { Child = new TextBlock { Text = "Contoso.Services.Notifications", TextTrimming = TextTrimming.CharacterEllipsis } };
        var window = new Window { Width = 600, Height = 200, Content = new Canvas { Children = { new Border { Width = width, Height = 24, Child = text } } } };
        window.Show();
        window.UpdateLayout();
        try
        {
            var natural = new TextBlock { Text = "Contoso.Services.Notifications" };
            natural.Measure(Avalonia.Size.Infinity);
            Assert.Equal(gone, text.DesiredSize.Width == 0);
            Assert.Equal(trimmed, !gone && text.DesiredSize.Width < natural.DesiredSize.Width);
            Assert.True(text.ClipToBounds);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Text_shorter_than_that_shows_while_it_fits()
    {
        var text = new YieldingText { Child = new TextBlock { Text = "Npg" } };
        text.Measure(new Avalonia.Size(YieldingText.Narrowest - 1, 24));
        Assert.True(text.DesiredSize.Width > 0);
        text.Measure(new Avalonia.Size(3, 24));
        Assert.Equal(0, text.DesiredSize.Width);
    }
}
