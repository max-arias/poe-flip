using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PoeFlip.App;

/// <summary>
/// Click-through, never-activated layered popup that shows a rendered panel, and the passive keyboard
/// listener. Keys are observed through Raw Input in sink mode (no hook, nothing is swallowed or sent).
/// </summary>
public sealed unsafe class OverlayWindow : IDisposable
{
    const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_INPUT = 0x00FF, WM_TIMER = 0x0113;
    const nuint CaptureTimerId = 1, SpinTimerId = 2;
    const uint WM_APP_RUN = 0x8001;           // WM_APP + 1: run queued actions on the window thread
    const int SpinSize = 32;
    const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_F12 = 0x7B,
        VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;
    const ushort RI_KEY_BREAK = 1;

    static OverlayWindow? s_self;

    const uint WM_MOUSEACTIVATE = 0x0021, WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
    // The handle: a small bar in the panel's top-right corner. Left half drags, right half closes.
    const int HandleW = 104, HandleCell = 26, HandleH = 20, HandleInset = 6;

    readonly Action _onAltDown, _onTimer, _onClose, _onToggle, _onTrack;
    readonly Action<int, int> _onMoved;
    HWND _hwnd, _handle, _spinner;
    readonly System.Collections.Concurrent.ConcurrentQueue<Action> _queue = new();
    readonly Dictionary<nint, Func<uint, LPARAM, LRESULT?>> _handlers = [];
    readonly nint _className;
    readonly HINSTANCE _hInstance;
    int _spinPhase;
    System.Drawing.Point _spinAt;
    bool _alt, _ctrl, _shift;
    int _x, _y, _width;                       // where the panel is shown
    bool _dragging;
    System.Drawing.Point _dragCursor, _dragOrigin;

    /// <param name="onClose">The handle's close button was clicked.</param>
    /// <param name="onMoved">The panel was dragged by (dx, dy) pixels.</param>
    /// <param name="onTrack">The handle's plus was clicked: track the flip on the panel.</param>
    public OverlayWindow(Action onAltDown, Action onTimer, Action onClose, Action onToggle, Action<int, int> onMoved, Action onTrack)
    {
        (_onAltDown, _onTimer, _onClose, _onToggle, _onMoved, _onTrack) = (onAltDown, onTimer, onClose, onToggle, onMoved, onTrack);
        s_self = this;
        var hInstance = (HINSTANCE)PInvoke.GetModuleHandle((PCWSTR)null);
        var className = _className = Marshal.StringToHGlobalUni("PoeFlipOverlay");
        _hInstance = hInstance;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)sizeof(WNDCLASSEXW),
            lpfnWndProc = &WndProc,
            hInstance = hInstance,
            lpszClassName = (char*)className,
            hCursor = PInvoke.LoadCursor(default, PInvoke.IDC_ARROW),
        };
        if (PInvoke.RegisterClassEx(wc) == 0) throw new InvalidOperationException("RegisterClassEx failed.");

        _hwnd = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_NOACTIVATE
                | WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW,
            (PCWSTR)(char*)className, (PCWSTR)null, WINDOW_STYLE.WS_POPUP, 0, 0, 1, 1, default, default, hInstance, null);
        if (_hwnd.IsNull) throw new InvalidOperationException("CreateWindowEx failed.");

        // Same class, but without WS_EX_TRANSPARENT: this small window takes mouse clicks. It never takes focus.
        _handle = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW,
            (PCWSTR)(char*)className, (PCWSTR)null, WINDOW_STYLE.WS_POPUP, 0, 0, 1, 1, default, default, hInstance, null);
        if (_handle.IsNull) throw new InvalidOperationException("CreateWindowEx failed.");

        // Busy indicator near the mouse; click-through like the panel.
        _spinner = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_NOACTIVATE
                | WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW,
            (PCWSTR)(char*)className, (PCWSTR)null, WINDOW_STYLE.WS_POPUP, 0, 0, 1, 1, default, default, hInstance, null);
        if (_spinner.IsNull) throw new InvalidOperationException("CreateWindowEx failed.");

        // Usage page 1 / usage 6 = keyboard. INPUTSINK delivers WM_INPUT while the game has focus.
        // No NOLEGACY: the keys still reach the game as usual.
        var rid = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 6, dwFlags = RAWINPUTDEVICE_FLAGS.RIDEV_INPUTSINK, hwndTarget = _hwnd };
        if (!PInvoke.RegisterRawInputDevices(&rid, 1, (uint)sizeof(RAWINPUTDEVICE)))
            throw new InvalidOperationException("RegisterRawInputDevices failed.");
    }

    /// <summary>
    /// A further small window that takes mouse clicks but never focus. <paramref name="handler"/> sees its
    /// messages first and returns null for those it leaves alone.
    /// </summary>
    /// <param name="clickThrough">The mouse passes through to whatever is underneath (the game).</param>
    internal HWND CreateInteractive(Func<uint, LPARAM, LRESULT?> handler, bool clickThrough = false)
    {
        var hwnd = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW
                | (clickThrough ? WINDOW_EX_STYLE.WS_EX_TRANSPARENT : 0),
            (PCWSTR)(char*)_className, (PCWSTR)null, WINDOW_STYLE.WS_POPUP, 0, 0, 1, 1, default, default, _hInstance, null);
        if (hwnd.IsNull) throw new InvalidOperationException("CreateWindowEx failed.");
        _handlers[(nint)hwnd.Value] = handler;
        return hwnd;
    }

    /// <summary>Starts (or restarts) the single one-shot timer that ends in <c>onTimer</c>.</summary>
    public void ScheduleOnce(uint delayMs) => PInvoke.SetTimer(_hwnd, CaptureTimerId, delayMs, null);

    /// <summary>The settings window while it is open: its Tab, Enter and Esc keys go through IsDialogMessage.</summary>
    internal static HWND Dialog;

    public void Run()
    {
        while (PInvoke.GetMessage(out var msg, default, 0, 0).Value > 0)
        {
            if (!Dialog.IsNull && PInvoke.IsDialogMessage(Dialog, msg)) continue;
            PInvoke.TranslateMessage(msg);
            PInvoke.DispatchMessage(msg);
        }
    }

    public void Quit() => PInvoke.PostQuitMessage(0);

    /// <summary>Runs an action on the window thread (posts to our own window; nothing is sent to the game).</summary>
    public void Post(Action action)
    {
        _queue.Enqueue(action);
        PInvoke.PostMessage(_hwnd, WM_APP_RUN, default, default);
    }

    /// <summary>Shows a spinner a little above the mouse until <see cref="StopSpinner"/>. The timer only animates it.</summary>
    public void StartSpinner()
    {
        PInvoke.GetCursorPos(out var cursor);
        _spinAt = new System.Drawing.Point(cursor.X - SpinSize / 2, cursor.Y - SpinSize - 24);
        Present(_spinner, SpinnerImage(_spinPhase), _spinAt.X, _spinAt.Y);
        PInvoke.SetTimer(_hwnd, SpinTimerId, 70, null);
    }

    public void StopSpinner()
    {
        PInvoke.KillTimer(_hwnd, SpinTimerId);
        PInvoke.ShowWindow(_spinner, SHOW_WINDOW_CMD.SW_HIDE);
    }

    /// <summary>Eight dots on a ring over a dark disc, the brightest at <paramref name="phase"/>.</summary>
    static PanelImage SpinnerImage(int phase)
    {
        var px = new byte[SpinSize * SpinSize * 4];
        float c = (SpinSize - 1) / 2f;
        for (int y = 0; y < SpinSize; y++)
            for (int x = 0; x < SpinSize; x++)
            {
                float dx = x - c, dy = y - c;
                float disc = Math.Clamp(c - MathF.Sqrt(dx * dx + dy * dy), 0, 1) * 0.72f;       // backing, soft edge
                float dot = 0;
                for (int k = 0; k < 8; k++)
                {
                    float a = k * MathF.PI / 4, ox = c + 9.5f * MathF.Cos(a), oy = c + 9.5f * MathF.Sin(a);
                    float cover = Math.Clamp(2.8f - MathF.Sqrt((x - ox) * (x - ox) + (y - oy) * (y - oy)), 0, 1);
                    float bright = 1f - ((phase - k) % 8 + 8) % 8 / 8f;                         // trailing dots fade
                    dot = MathF.Max(dot, cover * (0.15f + 0.85f * bright));
                }
                float alpha = dot + disc * (1 - dot);
                int o = (y * SpinSize + x) * 4;
                // premultiplied: dots are warm white, the disc is near black
                px[o] = (byte)(255 * (dot * 0.86f + disc * (1 - dot) * 0.08f));
                px[o + 1] = (byte)(255 * (dot * 0.95f + disc * (1 - dot) * 0.07f));
                px[o + 2] = (byte)(255 * (dot * 1.00f + disc * (1 - dot) * 0.06f));
                px[o + 3] = (byte)(255 * alpha);
            }
        return new PanelImage(SpinSize, SpinSize, px);
    }

    public void Hide()
    {
        PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
        PInvoke.ShowWindow(_handle, SHOW_WINDOW_CMD.SW_HIDE);
    }

    /// <summary>The handle's picture: grip dots, a details toggle (three lines), a cross.</summary>
    static PanelImage HandleImage()
    {
        var px = new byte[HandleW * HandleH * 4];
        void Put(int x, int y, byte r, byte g, byte b, byte a = 255)
        {
            if (x < 0 || y < 0 || x >= HandleW || y >= HandleH) return;
            int o = (y * HandleW + x) * 4;
            (px[o], px[o + 1], px[o + 2], px[o + 3]) = ((byte)(b * a / 255), (byte)(g * a / 255), (byte)(r * a / 255), a);
        }
        for (int y = 0; y < HandleH; y++)
            for (int x = 0; x < HandleW; x++) Put(x, y, 255, 255, 255, 22);   // faint, but not fully clear: clear pixels pass clicks through
        for (int y = 3; y < HandleH - 3; y++)
            foreach (int dx in new[] { HandleCell, 2 * HandleCell, 3 * HandleCell }) Put(dx, y, 255, 255, 255, 40);   // dividers
        for (int i = 0; i <= 10; i++)
            for (int t = 0; t < 2; t++)
            {
                Put(60 + i, 9 + t, 86, 211, 100);                                               // plus: track this flip
                Put(64 + t, 5 + i, 86, 211, 100);
            }
        foreach (int ly in new[] { 5, 9, 13 })
            for (int lx = 33; lx <= 45; lx++)
                for (int t = 0; t < 2; t++) Put(lx, ly + t, 150, 158, 170);                       // details lines
        foreach (int gx in new[] { 9, 15 })
            foreach (int gy in new[] { 5, 9, 13 })
                for (int d = 0; d < 4; d++) Put(gx + d % 2, gy + d / 2, 150, 158, 170);         // grip dots
        for (int i = 0; i <= 9; i++)
            for (int t = 0; t < 2; t++)
            {
                Put(86 + i + t, 5 + i, 225, 110, 110);                                          // cross
                Put(95 - i + t, 5 + i, 225, 110, 110);
            }
        return new PanelImage(HandleW, HandleH, px);
    }

    /// <summary>Shows the panel with its top-left at the given screen position, without taking focus.</summary>
    public void Show(PanelImage image, int x, int y)
    {
        (_x, _y, _width) = (x, y, image.Width);
        Present(_hwnd, image, x, y);
        Present(_handle, HandleImage(), x + image.Width - HandleW - HandleInset, y + HandleInset);
    }

    /// <summary>Swaps the panel's picture where it stands (the user may have dragged it).</summary>
    public void Replace(PanelImage image) => Show(image, _x, _y);

    void MoveTo(int x, int y)
    {
        (_x, _y) = (x, y);
        const SET_WINDOW_POS_FLAGS Flags = SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER;
        PInvoke.SetWindowPos(_hwnd, default, x, y, 0, 0, Flags);
        PInvoke.SetWindowPos(_handle, default, x + _width - HandleW - HandleInset, y + HandleInset, 0, 0, Flags);
    }

    internal static void Present(HWND hwnd, PanelImage image, int x, int y)
    {
        var screen = PInvoke.GetDC(default);
        var mem = PInvoke.CreateCompatibleDC(screen);
        var dib = Dib.Create(screen, image.Width, image.Height, out var bits);
        var old = PInvoke.SelectObject(mem, dib);
        try
        {
            image.PremultipliedBgra.CopyTo(new Span<byte>(bits, image.PremultipliedBgra.Length));
            var pos = new System.Drawing.Point(x, y);
            var size = new SIZE { cx = image.Width, cy = image.Height };
            var src = new System.Drawing.Point(0, 0);
            var blend = new BLENDFUNCTION { BlendOp = 0 /* AC_SRC_OVER */, SourceConstantAlpha = 255, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
            if (!PInvoke.UpdateLayeredWindow(hwnd, default, &pos, &size, mem, &src, default, &blend, UPDATE_LAYERED_WINDOW_FLAGS.ULW_ALPHA))
                throw new InvalidOperationException("UpdateLayeredWindow failed.");
            PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
            PInvoke.SetWindowPos(hwnd, new HWND(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        }
        finally
        {
            PInvoke.SelectObject(mem, old);
            PInvoke.DeleteObject(dib);
            PInvoke.DeleteDC(mem);
            PInvoke.ReleaseDC(default, screen);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        var self = s_self;
        try
        {
            if (self is not null && hwnd == self._handle && self.OnHandleMessage(msg, lParam) is { } handled) return handled;
            if (self is not null && self._handlers.TryGetValue((nint)hwnd.Value, out var handler))
            {
                if (msg == WM_MOUSEACTIVATE) return (LRESULT)3;      // MA_NOACTIVATE: the game keeps focus
                if (handler(msg, lParam) is { } done) return done;
                return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);   // closing one of these must not quit the app
            }
            switch (msg)
            {
                case WM_INPUT:
                    self?.OnRawInput((HRAWINPUT)(nint)lParam.Value);
                    break;
                case WM_APP_RUN:
                    while (self is not null && self._queue.TryDequeue(out var action)) action();
                    return default;
                case WM_TIMER when wParam.Value == SpinTimerId && self is not null:
                    self._spinPhase = (self._spinPhase + 1) % 8;
                    Present(self._spinner, SpinnerImage(self._spinPhase), self._spinAt.X, self._spinAt.Y);
                    return default;
                case WM_TIMER when wParam.Value == CaptureTimerId:
                    PInvoke.KillTimer(hwnd, CaptureTimerId);
                    self?._onTimer();
                    return default;
                case WM_CLOSE:
                    PInvoke.DestroyWindow(hwnd);
                    return default;
                case WM_DESTROY:
                    PInvoke.PostQuitMessage(0);
                    return default;
            }
        }
        catch
        {
            // Never let an exception cross the native boundary.
        }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    /// <summary>Mouse on the handle: drag the left cell to move the panel, click the middle one for details, the right one to close.</summary>
    LRESULT? OnHandleMessage(uint msg, LPARAM lParam)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                return (LRESULT)3;                                   // MA_NOACTIVATE: the game keeps focus
            case WM_LBUTTONDOWN:
                int cell = (short)(lParam.Value & 0xFFFF) / HandleCell;
                if (cell >= 3) { _onClose(); return (LRESULT)0; }
                if (cell == 2) { _onTrack(); return (LRESULT)0; }
                if (cell == 1) { _onToggle(); return (LRESULT)0; }
                PInvoke.GetCursorPos(out _dragCursor);
                _dragOrigin = new System.Drawing.Point(_x, _y);
                _dragging = true;
                PInvoke.SetCapture(_handle);
                return (LRESULT)0;
            case WM_MOUSEMOVE when _dragging:
                PInvoke.GetCursorPos(out var now);
                MoveTo(_dragOrigin.X + now.X - _dragCursor.X, _dragOrigin.Y + now.Y - _dragCursor.Y);
                return (LRESULT)0;
            case WM_LBUTTONUP when _dragging:
                _dragging = false;
                PInvoke.ReleaseCapture();
                _onMoved(_x - _dragOrigin.X, _y - _dragOrigin.Y);
                return (LRESULT)0;
        }
        return null;
    }

    void OnRawInput(HRAWINPUT handle)
    {
        uint size = 0;
        uint header = (uint)sizeof(RAWINPUTHEADER);
        PInvoke.GetRawInputData(handle, RAW_INPUT_DATA_COMMAND_FLAGS.RID_INPUT, default, ref size, header);
        if (size == 0 || size > 1024) return;
        Span<byte> buf = stackalloc byte[(int)size];
        if (PInvoke.GetRawInputData(handle, RAW_INPUT_DATA_COMMAND_FLAGS.RID_INPUT, buf, ref size, header) != size) return;

        fixed (byte* p = buf)
        {
            var ri = (RAWINPUT*)p;
            if (ri->header.dwType != 1 /* RIM_TYPEKEYBOARD */) return;
            ushort vk = ri->data.keyboard.VKey;
            bool down = (ri->data.keyboard.Flags & RI_KEY_BREAK) == 0;
            switch (vk)
            {
                case VK_MENU or VK_LMENU or VK_RMENU:
                    // Auto-repeat sends more key-downs; only the up -> down edge counts.
                    bool edge = down && !_alt;
                    _alt = down;
                    if (edge) _onAltDown();
                    break;
                case VK_CONTROL or VK_LCONTROL or VK_RCONTROL: _ctrl = down; break;
                case VK_SHIFT or VK_LSHIFT or VK_RSHIFT: _shift = down; break;
                case VK_F12 when down && _ctrl && _shift: Quit(); break;
            }
        }
    }

    public void Dispose()
    {
        if (!_spinner.IsNull) PInvoke.DestroyWindow(_spinner);
        _spinner = default;
        if (!_handle.IsNull) PInvoke.DestroyWindow(_handle);
        _handle = default;
        if (!_hwnd.IsNull) PInvoke.DestroyWindow(_hwnd);
        _hwnd = default;
    }
}
