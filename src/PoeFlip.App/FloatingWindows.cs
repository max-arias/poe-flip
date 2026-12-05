using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PoeFlip.App;

/// <summary>
/// The persistent bar over the game: drag by the grip, "Flips" toggles the list, the cross quits.
/// Takes clicks, never focus.
/// </summary>
sealed unsafe class WidgetWindow
{
    const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;

    readonly HWND _hwnd;
    readonly Action _onFlips, _onSurvey, _onOrders, _onExit;
    readonly Action<int, int> _onDragging, _onDropped;
    bool _dragging;
    System.Drawing.Point _dragCursor, _dragOrigin;

    public int X { get; private set; }
    public int Y { get; private set; }
    public bool Visible { get; private set; }

    /// <param name="onDragging">The bar moved to (x, y) while being dragged.</param>
    /// <param name="onDropped">The drag ended at (x, y).</param>
    public WidgetWindow(OverlayWindow host, Action onFlips, Action onSurvey, Action onOrders, Action onExit, Action<int, int> onDragging, Action<int, int> onDropped)
    {
        (_onFlips, _onSurvey, _onOrders, _onExit, _onDragging, _onDropped) = (onFlips, onSurvey, onOrders, onExit, onDragging, onDropped);
        _hwnd = host.CreateInteractive(OnMessage);
    }

    public void Show(PanelImage image, int x, int y)
    {
        (X, Y, Visible) = (x, y, true);
        OverlayWindow.Present(_hwnd, image, x, y);
    }

    public void Hide()
    {
        Visible = false;
        PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
    }

    LRESULT? OnMessage(uint msg, LPARAM lParam)
    {
        switch (msg)
        {
            case WM_LBUTTONDOWN:
                int x = (short)(lParam.Value & 0xFFFF);
                if (x >= PanelRenderer.WidgetWidth - PanelRenderer.WidgetExit) { _onExit(); return (LRESULT)0; }
                if (x >= PanelRenderer.WidgetGrip + PanelRenderer.WidgetFlips + PanelRenderer.WidgetSurvey) { _onOrders(); return (LRESULT)0; }
                if (x >= PanelRenderer.WidgetGrip + PanelRenderer.WidgetFlips) { _onSurvey(); return (LRESULT)0; }
                if (x >= PanelRenderer.WidgetGrip) { _onFlips(); return (LRESULT)0; }
                PInvoke.GetCursorPos(out _dragCursor);
                _dragOrigin = new System.Drawing.Point(X, Y);
                _dragging = true;
                PInvoke.SetCapture(_hwnd);
                return (LRESULT)0;
            case WM_MOUSEMOVE when _dragging:
                PInvoke.GetCursorPos(out var now);
                (X, Y) = (_dragOrigin.X + now.X - _dragCursor.X, _dragOrigin.Y + now.Y - _dragCursor.Y);
                PInvoke.SetWindowPos(_hwnd, default, X, Y, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);
                _onDragging(X, Y);
                return (LRESULT)0;
            case WM_LBUTTONUP when _dragging:
                _dragging = false;
                PInvoke.ReleaseCapture();
                _onDropped(X, Y);
                return (LRESULT)0;
        }
        return null;
    }
}

/// <summary>The flip list: a picture with clickable rows. Takes clicks, never focus.</summary>
sealed unsafe class ListWindow
{
    const uint WM_LBUTTONDOWN = 0x0201;

    readonly HWND _hwnd;
    readonly Action<int, int> _onRow;
    int _firstRowY, _rows;

    /// <param name="onRow">A row was clicked: its index and the click's x inside the list.</param>
    public ListWindow(OverlayWindow host, Action<int, int> onRow)
    {
        _onRow = onRow;
        _hwnd = host.CreateInteractive(OnMessage);
    }

    public void Show(PanelImage image, int x, int y, int firstRowY, int rows)
    {
        (_firstRowY, _rows) = (firstRowY, rows);
        OverlayWindow.Present(_hwnd, image, x, y);
    }

    public void MoveTo(int x, int y) => PInvoke.SetWindowPos(_hwnd, default, x, y, 0, 0,
        SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);

    public void Hide() => PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);

    LRESULT? OnMessage(uint msg, LPARAM lParam)
    {
        if (msg != WM_LBUTTONDOWN) return null;
        int y = (short)((lParam.Value >> 16) & 0xFFFF) - _firstRowY;
        if (y >= 0 && y / PanelRenderer.ListRowHeight < _rows) _onRow(y / PanelRenderer.ListRowHeight, (short)(lParam.Value & 0xFFFF));
        return (LRESULT)0;
    }
}

/// <summary>The survey card: a picture over the game's right edge. The mouse passes through it.</summary>
sealed class SurveyWindow(OverlayWindow host)
{
    readonly HWND _hwnd = host.CreateInteractive((_, _) => null, clickThrough: true);

    public void Show(PanelImage image, int x, int y) => OverlayWindow.Present(_hwnd, image, x, y);
    public void Hide() => PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
}

/// <summary>
/// Tells when the foreground window changes or a window stops being moved, so the bar can follow the game.
/// Event-driven (a WinEvent hook delivered on this thread's message loop): nothing is polled.
/// </summary>
static unsafe class ForegroundWatch
{
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MOVESIZEEND = 0x000B, EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    static Action? s_changed;

    public static void Start(Action changed)
    {
        s_changed = changed;
        PInvoke.SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_MINIMIZEEND, default, &OnEvent, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static void OnEvent(HWINEVENTHOOK hook, uint evt, HWND hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (evt is not (EVENT_SYSTEM_FOREGROUND or EVENT_SYSTEM_MOVESIZEEND or EVENT_SYSTEM_MINIMIZESTART or EVENT_SYSTEM_MINIMIZEEND)) return;
        try { s_changed?.Invoke(); } catch { }
    }
}

/// <summary>Puts text on the clipboard. This is the only thing the tool hands over; pasting is the user's.</summary>
static unsafe class Clipboard
{
    public static bool SetText(string text)
    {
        if (!PInvoke.OpenClipboard(default)) return false;
        try
        {
            PInvoke.EmptyClipboard();
            nuint bytes = (nuint)((text.Length + 1) * sizeof(char));
            var mem = PInvoke.GlobalAlloc(Windows.Win32.System.Memory.GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, bytes);
            if (mem.IsNull) return false;
            var p = (char*)PInvoke.GlobalLock(mem);
            text.AsSpan().CopyTo(new Span<char>(p, text.Length));
            p[text.Length] = '\0';
            PInvoke.GlobalUnlock(mem);
            // On success the clipboard owns the memory.
            if (PInvoke.SetClipboardData(13 /* CF_UNICODETEXT */, new HANDLE(mem.Value)).IsNull) { PInvoke.GlobalFree(mem); return false; }
            return true;
        }
        finally { PInvoke.CloseClipboard(); }
    }
}
