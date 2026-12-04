using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace PoeFlip.App;

/// <summary>Finds the game's top-level window and its client area in physical screen pixels.</summary>
static unsafe class GameWindow
{
    /// <summary>Assumption, not verified against a running client: override with --class.</summary>
    public const string DefaultClass = "POEWindowClass";

    static string? s_class, s_title;
    static HWND s_found;

    /// <summary>First visible top-level window of the class, or (when <paramref name="title"/> is set) whose title contains it.</summary>
    public static HWND Find(string cls, string? title)
    {
        (s_class, s_title, s_found) = (cls, title, default);
        PInvoke.EnumWindows(&OnWindow, 0);
        return s_found;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static BOOL OnWindow(HWND hwnd, LPARAM _)
    {
        if (!PInvoke.IsWindowVisible(hwnd)) return true;
        Span<char> buf = stackalloc char[512];
        bool match;
        if (s_title is not null)
        {
            int n = PInvoke.GetWindowText(hwnd, buf);
            match = n > 0 && new string(buf[..n]).Contains(s_title, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            int n = PInvoke.GetClassName(hwnd, buf);
            match = n > 0 && new string(buf[..n]).Equals(s_class, StringComparison.Ordinal);
        }
        if (!match) return true;
        s_found = hwnd;
        return false;
    }

    public static bool IsMinimised(HWND hwnd) => PInvoke.IsIconic(hwnd);

    /// <summary>The client area in screen coordinates. False if it is empty.</summary>
    public static bool TryGetClientRect(HWND hwnd, out RECT screen)
    {
        screen = default;
        if (!PInvoke.GetClientRect(hwnd, out var c)) return false;
        var origin = new System.Drawing.Point(0, 0);
        if (!PInvoke.ClientToScreen(hwnd, ref origin)) return false;
        screen = new RECT { left = origin.X, top = origin.Y, right = origin.X + c.right, bottom = origin.Y + c.bottom };
        return c.right > 0 && c.bottom > 0;
    }
}
