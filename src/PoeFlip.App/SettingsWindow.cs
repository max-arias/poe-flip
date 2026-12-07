using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PoeFlip.Market;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PoeFlip.App;

/// <summary>
/// The settings window opened from the tray: a plain Windows dialog with standard edit boxes, used outside
/// the game. One at a time; opening it again brings the open one to the front.
/// </summary>
sealed unsafe class SettingsWindow
{
    const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_SETFONT = 0x0030, WM_COMMAND = 0x0111;
    const int IDOK = 1, IDCANCEL = 2;
    const uint ES_AUTOHSCROLL = 0x80, ES_NUMBER = 0x2000, BS_DEFPUSHBUTTON = 1;
    const int Width = 380, LabelW = 190, EditW = 140, RowH = 32, Margin = 16;

    static SettingsWindow? s_open;
    static nint s_className;

    readonly Func<AppSettings, string?> _onSave;
    readonly string _version;
    HWND _hwnd, _error;
    HFONT _font;
    readonly HWND[] _edits = new HWND[6];

    /// <summary>Shows the window, or brings the one already open to the front.</summary>
    /// <param name="onSave">Applies valid settings; returns an error to show, or null when they were saved.</param>
    public static void Open(AppSettings current, string version, Func<AppSettings, string?> onSave)
    {
        if (s_open is { } open && PInvoke.IsWindow(open._hwnd)) { PInvoke.SetForegroundWindow(open._hwnd); return; }
        s_open = new SettingsWindow(current, version, onSave);
    }

    SettingsWindow(AppSettings s, string version, Func<AppSettings, string?> onSave)
    {
        (_onSave, _version) = (onSave, version);
        var hInstance = (HINSTANCE)PInvoke.GetModuleHandle((PCWSTR)null);
        if (s_className == 0)
        {
            s_className = Marshal.StringToHGlobalUni("PoeFlipSettings");
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = hInstance,
                lpszClassName = (char*)s_className,
                hCursor = PInvoke.LoadCursor(default, PInvoke.IDC_ARROW),
                hbrBackground = PInvoke.GetSysColorBrush(SYS_COLOR_INDEX.COLOR_BTNFACE),
            };
            if (PInvoke.RegisterClassEx(wc) == 0) throw new InvalidOperationException("RegisterClassEx failed.");
        }

        float k = PInvoke.GetDpiForSystem() / 96f;
        int D(int v) => (int)MathF.Round(v * k);
        var inv = CultureInfo.InvariantCulture;
        (string Label, string Value, bool Integer)[] fields =
        [
            ("Budget per buy order (chaos)", s.Budget.ToString("0.##", inv), false),
            ("Survey: lowest price (chaos)", s.SurveyMin.ToString("0.##", inv), false),
            ("Survey: highest price (chaos)", s.SurveyMax.ToString("0.##", inv), false),
            ("Survey: items per run", s.SurveyCount.ToString(inv), true),
            ("League (blank = busiest)", s.League ?? "", false),
            ("Capture delay after Alt (ms)", s.DelayMs.ToString(inv), true),
        ];
        int clientH = Margin + fields.Length * RowH + 8 + 20 + 20 + 12 + 30 + Margin;

        const WINDOW_STYLE Style = WINDOW_STYLE.WS_OVERLAPPED | WINDOW_STYLE.WS_CAPTION | WINDOW_STYLE.WS_SYSMENU;
        var frame = new RECT { right = D(Width), bottom = D(clientH) };
        PInvoke.AdjustWindowRectEx(ref frame, Style, false, WINDOW_EX_STYLE.WS_EX_DLGMODALFRAME);
        int w = frame.right - frame.left, h = frame.bottom - frame.top;
        var monitor = PInvoke.MonitorFromRect(new RECT(), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTOPRIMARY);
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        PInvoke.GetMonitorInfo(monitor, ref mi);
        int x = (mi.rcWork.left + mi.rcWork.right - w) / 2, y = (mi.rcWork.top + mi.rcWork.bottom - h) / 2;

        fixed (char* title = "poe-flip settings")
            _hwnd = PInvoke.CreateWindowEx(WINDOW_EX_STYLE.WS_EX_DLGMODALFRAME, (PCWSTR)(char*)s_className, title, Style,
                x, y, w, h, default, default, hInstance, null);
        if (_hwnd.IsNull) throw new InvalidOperationException("CreateWindowEx failed.");

        var metrics = new NONCLIENTMETRICSW { cbSize = (uint)sizeof(NONCLIENTMETRICSW) };
        if (PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETNONCLIENTMETRICS, metrics.cbSize, &metrics, 0))
            _font = PInvoke.CreateFontIndirect(&metrics.lfMessageFont);

        HWND Child(string cls, string text, uint style, int cx, int cy, int cw, int ch, int id = 0, WINDOW_EX_STYLE ex = 0)
        {
            HWND hwnd;
            fixed (char* c = cls)
            fixed (char* t = text)
                hwnd = PInvoke.CreateWindowEx(ex, c, t, WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE | (WINDOW_STYLE)style,
                    D(cx), D(cy), D(cw), D(ch), _hwnd, (HMENU)(nint)id, hInstance, null);
            if (!_font.IsNull) PInvoke.SendMessage(hwnd, WM_SETFONT, (WPARAM)(nuint)(nint)_font.Value, (LPARAM)1);
            return hwnd;
        }

        int row = Margin;
        for (int i = 0; i < fields.Length; i++, row += RowH)
        {
            Child("STATIC", fields[i].Label, 0, Margin, row + 4, LabelW, 20);
            _edits[i] = Child("EDIT", fields[i].Value, (uint)WINDOW_STYLE.WS_TABSTOP | ES_AUTOHSCROLL | (fields[i].Integer ? ES_NUMBER : 0),
                Margin + LabelW + 8, row, EditW, 24, 100 + i, WINDOW_EX_STYLE.WS_EX_CLIENTEDGE);
        }
        row += 8;
        Child("STATIC", "A new league applies after a restart. Command-line options still win at startup.", 0, Margin, row, Width - 2 * Margin, 20);
        row += 20;
        _error = Child("STATIC", "", 0, Margin, row, Width - 2 * Margin, 20);
        row += 20 + 12;
        Child("STATIC", "Version " + _version, 0, Margin, row + 6, 140, 20);
        Child("BUTTON", "Save", (uint)WINDOW_STYLE.WS_TABSTOP | BS_DEFPUSHBUTTON, Width - Margin - 2 * 88 - 8, row, 88, 28, IDOK);
        Child("BUTTON", "Cancel", (uint)WINDOW_STYLE.WS_TABSTOP, Width - Margin - 88, row, 88, 28, IDCANCEL);

        OverlayWindow.Dialog = _hwnd;
        PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_SHOW);
        PInvoke.SetForegroundWindow(_hwnd);
        PInvoke.SetFocus(_edits[0]);
    }

    static string Text(HWND hwnd)
    {
        int n = PInvoke.GetWindowTextLength(hwnd);
        if (n <= 0) return "";
        var buf = new char[n + 1];
        fixed (char* p = buf) n = PInvoke.GetWindowText(hwnd, p, buf.Length);
        return new string(buf, 0, n);
    }

    void Save()
    {
        var parsed = AppSettings.Parse(Text(_edits[0]), Text(_edits[1]), Text(_edits[2]), Text(_edits[3]), Text(_edits[4]), Text(_edits[5]), out var error);
        error ??= _onSave(parsed!);
        if (error is not null)
        {
            fixed (char* t = error) PInvoke.SetWindowText(_error, t);
            return;
        }
        PInvoke.DestroyWindow(_hwnd);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            var self = s_open;
            switch (msg)
            {
                case WM_COMMAND when self is not null && (wParam.Value & 0xFFFF) == IDOK:
                    self.Save();
                    return default;
                case WM_COMMAND when (wParam.Value & 0xFFFF) == IDCANCEL:
                case WM_CLOSE:
                    PInvoke.DestroyWindow(hwnd);
                    return default;
                case WM_DESTROY:
                    // Closing settings must not end the app: no PostQuitMessage here.
                    if (self is not null && self._hwnd == hwnd)
                    {
                        if (!self._font.IsNull) PInvoke.DeleteObject(self._font);
                        s_open = null;
                    }
                    if (OverlayWindow.Dialog == hwnd) OverlayWindow.Dialog = default;
                    return default;
            }
        }
        catch
        {
            // Never let an exception cross the native boundary.
        }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }
}
