using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Contoso.UiTests.TestAppBuilder))]

namespace Contoso.UiTests;

public class TestApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
}

public static class TestAppBuilder
{
    // Real rendering with Skia, so the windows can be pictured.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public class OrderWindowTests
{
    private static Window Orders(string total)
    {
        var window = new Window
        {
            Title = "Contoso Orders",
            Width = 320,
            Height = 160,
            Content = new TextBlock { Text = total, FontSize = 24, Foreground = Brushes.DarkRed, Margin = new Thickness(16) },
        };
        window.Show();
        return window;
    }

    [AvaloniaFact]
    public void Shows_the_total()
    {
        var window = Orders("Total: 41");
        Assert.Equal("Total: 42", ((TextBlock)window.Content!).Text); // fails on purpose: its picture is attached
    }

    [AvaloniaFact]
    public void Shows_the_title()
    {
        var window = Orders("Total: 42");
        Assert.Equal("Contoso Orders", window.Title);
    }
}
