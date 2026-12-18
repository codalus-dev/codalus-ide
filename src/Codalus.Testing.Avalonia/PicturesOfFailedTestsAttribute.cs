using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;
using Xunit.v3;

namespace Codalus.Testing.Avalonia;

/// <summary>
/// When a test fails, attaches a PNG picture of each window it left open to its result (xUnit v3's
/// <see cref="ITestContext.AddAttachment(string, byte[], string)"/>), which Codalus IDE's Test Explorer shows in the
/// test's details. For tests on Avalonia.Headless.XUnit (<c>[AvaloniaFact]</c>, <c>[AvaloniaTheory]</c>), which run
/// on Avalonia's UI thread; the session must render for real (<c>UseHeadlessDrawing = false</c> with Skia), or there is
/// no frame to take. The package applies it to the whole assembly; it can also go on a class or a method.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class PicturesOfFailedTestsAttribute : BeforeAfterTestAttribute
{
    /// <summary>The most windows pictured for one test.</summary>
    public const int MaxWindows = 8;

    // How many windows had opened before each test: earlier tests' windows stay open in the session unless they close them.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IXunitTest, object> s_openedBefore = [];

    /// <inheritdoc />
    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        OpenWindows.Track();
        s_openedBefore.AddOrUpdate(test, OpenWindows.Opened);
    }

    /// <inheritdoc />
    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (TestContext.Current.TestState?.Result != TestResult.Failed || !Dispatcher.UIThread.CheckAccess())
        {
            return;
        }

        // The windows the test opened; when it opened none (a window a fixture shows), every window open.
        var open = OpenWindows.Current();
        var before = s_openedBefore.TryGetValue(test, out var opened) ? (long)opened : 0;
        var own = open.Where(w => w.Sequence > before).ToList();
        var number = 0;
        foreach (var (window, _) in (own.Count > 0 ? own : open).Take(MaxWindows))
        {
            number++;
            try
            {
                using var frame = window.CaptureRenderedFrame();
                if (frame is null)
                {
                    // Headless drawing alone renders nothing.
                    TestContext.Current.AddWarning($"No picture of window {number}: nothing was rendered. Draw with Skia (UseHeadlessDrawing = false in the test application's AppBuilder).");
                    continue;
                }

                using var png = new MemoryStream();
                frame.Save(png, global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                TestContext.Current.AddAttachment(AttachmentName(window, number), png.ToArray(), "image/png");
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException)
            {
                TestContext.Current.AddWarning($"No picture of window {number}: {ex.Message}");
            }
        }
    }

    /// <summary>The attachment's name: the window's title (or its type) and its number among the test's windows.</summary>
    internal static string AttachmentName(Window window, int number)
    {
        var title = string.IsNullOrWhiteSpace(window.Title) ? window.GetType().Name : window.Title!;
        var name = new string([.. title.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c)]).Trim();
        if (name.Length > 60)
        {
            name = name[..60];
        }

        return $"Window {number} - {name}.png";
    }
}

/// <summary>The windows shown and not closed yet, in the order they opened (Avalonia keeps no list without a lifetime).</summary>
internal static class OpenWindows
{
    private static readonly List<(WeakReference<Window> Window, long Sequence)> s_open = [];
    private static bool s_tracking;
    private static long s_opened;

    /// <summary>How many windows have opened so far: the next one's sequence number is one more.</summary>
    public static long Opened
    {
        get
        {
            lock (s_open)
            {
                return s_opened;
            }
        }
    }

    public static void Track()
    {
        if (s_tracking || !Dispatcher.UIThread.CheckAccess())
        {
            return;
        }

        s_tracking = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            lock (s_open)
            {
                s_open.Add((new WeakReference<Window>(window), ++s_opened));
            }
        }, RoutingStrategies.Direct);
        Window.WindowClosedEvent.AddClassHandler<Window>((window, _) =>
        {
            lock (s_open)
            {
                s_open.RemoveAll(w => !w.Window.TryGetTarget(out var open) || ReferenceEquals(open, window));
            }
        }, RoutingStrategies.Direct);
    }

    public static IReadOnlyList<(Window Window, long Sequence)> Current()
    {
        lock (s_open)
        {
            s_open.RemoveAll(w => !w.Window.TryGetTarget(out _));
            var open = new List<(Window, long)>();
            foreach (var (reference, sequence) in s_open)
            {
                if (reference.TryGetTarget(out var window) && window.IsVisible)
                {
                    open.Add((window, sequence));
                }
            }

            return open;
        }
    }
}
