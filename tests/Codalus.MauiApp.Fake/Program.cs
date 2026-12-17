using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls.Maui.Platform;
using AvaloniaControl = Avalonia.Controls.Control;
using TopLevel = Avalonia.Controls.TopLevel;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Themes.Fluent;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Hosting;
using Microsoft.Maui.Controls.Xaml;
using Microsoft.Maui.Hosting;
using MauiApplication = Microsoft.Maui.Controls.Application;
using MauiWindow = Microsoft.Maui.Controls.Window;

namespace Contoso.Fake;

/// <summary>
/// A MAUI app on Avalonia's headless platform: one window with <see cref="TodoPage"/>. The live agent's tests start it
/// with the agent as its startup hook; it runs until they end it.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        TestCommands.Start();
        AppBuilder.Configure<HostApplication>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .StartWithClassicDesktopLifetime(args);
        return 0;
    }
}

/// <summary>Avalonia's side: Fluent and the MAUI backend's control styles, then the MAUI app.</summary>
public sealed class HostApplication : MauiAvaloniaApplication
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://Avalonia.Controls.Maui/"))
        {
            Source = new Uri("avares://Avalonia.Controls.Maui/Styles/Controls.axaml"),
        });
    }

    protected override MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().UseAvaloniaApp();
        return builder.Build();
    }
}

public sealed class App : MauiApplication
{
    protected override MauiWindow CreateWindow(Microsoft.Maui.IActivationState? activationState) =>
        new(new TodoPage()) { Title = "Contoso To-do" };
}

public sealed class TodoItem(string title)
{
    public string Title { get; } = title;
}

public sealed class TodoModel
{
    public string Heading { get; } = "To-do";

    public ObservableCollection<TodoItem> Items { get; } = [new("Milk"), new("Bread")];
}

/// <summary>
/// A page as a Debug build has it: its XAML inflated at run time by MAUI's loader, its class marked with its file by
/// MAUI's XAML generator, its <c>x:Name</c> fields set from the loaded elements.
/// </summary>
[XamlFilePath("TodoPage.xaml")]
public partial class TodoPage : ContentPage
{
    /// <summary>The page's XAML, beside the app (the tests reload changed copies of it).</summary>
    public static string Xaml => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TodoPage.xaml"));

#pragma warning disable IDE0044 // As MAUI's XAML generator writes it: a reload sets it.
    private Button? AddButton;
#pragma warning restore IDE0044

    public TodoPage()
    {
        this.LoadFromXaml(Xaml);
        AddButton = this.FindByName<Button>(nameof(AddButton));
        AddButton.Clicked += (_, _) => Interlocked.Increment(ref s_clicks);
        BindingContext = new TodoModel();
    }

    private static int s_clicks;

    /// <summary>How many times the page's first Add button was clicked.</summary>
    public static int Clicks => Volatile.Read(ref s_clicks);

    /// <summary>The button the page's <c>x:Name</c> field points at now (a reload sets it to the new one).</summary>
    public Button? CurrentAddButton => AddButton;
}

/// <summary>
/// What the tests ask the app itself, one line each on its standard input, answered on its output as
/// <c>fake&lt;tab&gt;answer</c>: <c>adorned</c> (the page's named elements an Avalonia adorner covers, comma-separated),
/// <c>tap name</c> (a mouse click at the named element's center) and <c>clicks</c> (the Add button's clicks so far).
/// </summary>
internal static class TestCommands
{
    private static readonly string[] s_names = ["Heading", "NewItem", "AddButton", "List"];

    public static void Start() => new Thread(Run) { IsBackground = true, Name = "test commands" }.Start();

    private static void Run()
    {
        while (Console.In.ReadLine() is { } line)
        {
            string reply;
            try
            {
                reply = Dispatcher.UIThread.Invoke(() => Answer(line.Split(' ')));
            }
            catch (Exception ex)
            {
                reply = "error " + ex.Message;
            }

            Console.Out.WriteLine("fake\t" + reply);
            Console.Out.Flush();
        }
    }

    private static string Answer(string[] command)
    {
        var page = (MauiApplication.Current?.Windows is { Count: > 0 } windows ? windows[0].Page : null) as TodoPage
            ?? throw new InvalidOperationException("No page yet.");
        switch (command[0])
        {
            case "adorned":
                var layer = AdornerLayer.GetAdornerLayer((Visual)page.Handler!.PlatformView!);
                var adorned = layer?.Children.Select(AdornerLayer.GetAdornedElement).OfType<Visual>().ToHashSet() ?? [];
                return string.Join(",", s_names.Where(n => page.FindByName<VisualElement>(n)?.Handler?.PlatformView is Visual v && adorned.Contains(v)));
            case "tap":
                var target = (AvaloniaControl)page.FindByName<VisualElement>(command[1]).Handler!.PlatformView!;
                var top = TopLevel.GetTopLevel(target)!;
                var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), top)!.Value;
                top.MouseDown(point, MouseButton.Left);
                top.MouseUp(point, MouseButton.Left);
                return "ok";
            case "clicks":
                return TodoPage.Clicks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            default:
                throw new InvalidOperationException("Unknown command " + command[0]);
        }
    }
}
