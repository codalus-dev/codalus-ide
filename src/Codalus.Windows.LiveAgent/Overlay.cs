using System.Runtime.InteropServices;

namespace Codalus.Windows.LiveAgent;

/// <summary>
/// The agent's own windows over the app (M72c), the same for Windows Forms and WinUI: the highlight, four thin topmost
/// windows along the selected element's edges that clicks go through; and the pick overlay, an almost transparent
/// window over the app's window that takes the next click, so it selects an element without pressing it. Plain Win32
/// windows on the app's UI thread, whose message loop serves them; screen pixels throughout.
/// </summary>
internal static unsafe partial class Overlay
{
    private const int Edge = 2;
    private const uint WsPopup = 0x80000000;
    private const int WsExTopmost = 0x8;
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExLayered = 0x80000;
    private const int WsExNoActivate = 0x08000000;
    private const uint LwaAlpha = 0x2;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const uint SwpNoActivate = 0x10;
    private const uint SwpShowWindow = 0x40;
    private const uint WmSetCursor = 0x20;
    private const uint WmMouseActivate = 0x21;
    private const uint WmLButtonDown = 0x201;
    private const int MaNoActivate = 3;
    private const int IdcCross = 32515;

    private static readonly IntPtr[] s_edges = new IntPtr[4];
    private static readonly List<IntPtr> s_pickWindows = [];
    private static Action<int, int>? s_onPick;
    private static ushort s_edgeClass;
    private static ushort s_pickClass;

    /// <summary>Shows the highlight around a screen rectangle, or hides it (null).</summary>
    public static void Highlight((int X, int Y, int Width, int Height)? bounds)
    {
        if (bounds is not { } b || b.Width <= 0 || b.Height <= 0)
        {
            foreach (var edge in s_edges)
            {
                if (edge != IntPtr.Zero)
                {
                    _ = ShowWindow(edge, SwHide);
                }
            }

            return;
        }

        if (s_edges[0] == IntPtr.Zero)
        {
            s_edgeClass = Register("CodalusLiveHighlight", DefWindowProcAddress(), CreateSolidBrush(0x00FF901E)); // #1E90FF
            for (var i = 0; i < s_edges.Length; i++)
            {
                s_edges[i] = CreateWindowExW(WsExTopmost | WsExToolWindow | WsExNoActivate | WsExTransparent | WsExLayered, s_edgeClass, null, WsPopup,
                    0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
                _ = SetLayeredWindowAttributes(s_edges[i], 0, 255, LwaAlpha);
            }
        }

        Place(s_edges[0], b.X - Edge, b.Y - Edge, b.Width + 2 * Edge, Edge);
        Place(s_edges[1], b.X - Edge, b.Y + b.Height, b.Width + 2 * Edge, Edge);
        Place(s_edges[2], b.X - Edge, b.Y, Edge, b.Height);
        Place(s_edges[3], b.X + b.Width, b.Y, Edge, b.Height);
    }

    /// <summary>
    /// Covers each of the app's windows (their screen rectangles) until the next click, which goes to
    /// <paramref name="picked"/> with its screen point instead of the app; <see cref="StopPick"/> takes them away.
    /// </summary>
    public static void StartPick(IEnumerable<(IntPtr Owner, int X, int Y, int Width, int Height)> windows, Action<int, int> picked)
    {
        StopPick();
        if (s_pickClass == 0)
        {
            s_pickClass = Register("CodalusLivePick", (IntPtr)(delegate* unmanaged<IntPtr, uint, IntPtr, IntPtr, IntPtr>)&PickProc, CreateSolidBrush(0));
        }

        s_onPick = picked;
        foreach (var (owner, x, y, width, height) in windows)
        {
            var window = CreateWindowExW(WsExTopmost | WsExToolWindow | WsExNoActivate | WsExLayered, s_pickClass, null, WsPopup,
                x, y, Math.Max(1, width), Math.Max(1, height), owner, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (window == IntPtr.Zero)
            {
                continue;
            }

            // Alpha 1, not 0: a layered window takes clicks only where it isn't fully transparent.
            _ = SetLayeredWindowAttributes(window, 0, 1, LwaAlpha);
            Place(window, x, y, Math.Max(1, width), Math.Max(1, height));
            s_pickWindows.Add(window);
        }
    }

    public static void StopPick()
    {
        s_onPick = null;
        foreach (var window in s_pickWindows)
        {
            _ = DestroyWindow(window);
        }

        s_pickWindows.Clear();
    }

    /// <summary>A window's client area on the screen, in pixels.</summary>
    public static (int X, int Y, int Width, int Height) ClientOnScreen(IntPtr window)
    {
        if (GetClientRect(window, out var rect) == 0)
        {
            return default;
        }

        var origin = new Point { X = 0, Y = 0 };
        _ = ClientToScreen(window, ref origin);
        return (origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    /// <summary>A screen point in a window's client pixels.</summary>
    public static (int X, int Y) ToClient(IntPtr window, int x, int y)
    {
        var point = new Point { X = x, Y = y };
        _ = ScreenToClient(window, ref point);
        return (point.X, point.Y);
    }

    /// <summary>A window's client point on the screen.</summary>
    public static (int X, int Y) ToScreen(IntPtr window, int x, int y)
    {
        var point = new Point { X = x, Y = y };
        _ = ClientToScreen(window, ref point);
        return (point.X, point.Y);
    }

    private static void Place(IntPtr window, int x, int y, int width, int height)
    {
        _ = SetWindowPos(window, new IntPtr(-1), x, y, width, height, SwpNoActivate | SwpShowWindow);
        _ = ShowWindow(window, SwShowNoActivate);
    }

    private static ushort Register(string name, IntPtr procedure, IntPtr brush)
    {
        var info = new WindowClass
        {
            Size = (uint)sizeof(WindowClass),
            Procedure = procedure,
            Instance = GetModuleHandleW(null),
            Cursor = LoadCursorW(IntPtr.Zero, new IntPtr(IdcCross)),
            Background = brush,
            // Never freed: the class lives as long as the app.
            ClassName = Marshal.StringToHGlobalUni(name + "." + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        return RegisterClassExW(&info);
    }

    private static IntPtr DefWindowProcAddress() => NativeLibrary.GetExport(NativeLibrary.Load("user32.dll"), "DefWindowProcW");

    /// <summary>The pick overlay's messages: the click is the pick; the overlay never takes the focus. Nothing in here throws.</summary>
    [UnmanagedCallersOnly]
    private static IntPtr PickProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (message)
            {
                case WmMouseActivate:
                    return new IntPtr(MaNoActivate);
                case WmSetCursor:
                    _ = SetCursor(LoadCursorW(IntPtr.Zero, new IntPtr(IdcCross)));
                    return new IntPtr(1);
                case WmLButtonDown:
                    if (GetCursorPos(out var point) != 0 && s_onPick is { } picked)
                    {
                        StopPick();
                        picked(point.X, point.Y);
                    }

                    return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Codalus live agent: " + ex.Message);
            return IntPtr.Zero;
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public IntPtr Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public IntPtr MenuName;
        public IntPtr ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    private static partial ushort RegisterClassExW(WindowClass* info);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateWindowExW(int exStyle, nint className, string? windowName, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [LibraryImport("user32.dll")]
    private static partial int DestroyWindow(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial int ShowWindow(IntPtr window, int command);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);

    [LibraryImport("user32.dll")]
    private static partial IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll")]
    private static partial IntPtr LoadCursorW(IntPtr instance, IntPtr name);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetCursor(IntPtr cursor);

    [LibraryImport("user32.dll")]
    private static partial int GetCursorPos(out Point point);

    [LibraryImport("user32.dll")]
    private static partial int GetClientRect(IntPtr window, out Rect rect);

    [LibraryImport("user32.dll")]
    private static partial int ClientToScreen(IntPtr window, ref Point point);

    [LibraryImport("user32.dll")]
    private static partial int ScreenToClient(IntPtr window, ref Point point);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateSolidBrush(uint color);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr GetModuleHandleW(string? name);
}
