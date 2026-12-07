using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PoeFlip.App;

/// <summary>
/// The notification-area icon: shows the app is running and holds its menu (settings, update check, data
/// folder, exit). Messages arrive on a hidden window of the overlay's thread.
/// </summary>
sealed unsafe class TrayIcon : IDisposable
{
    const uint WM_APP_TRAY = 0x8002;        // WM_APP + 2
    const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, NIN_BALLOONUSERCLICK = 0x0405;
    const uint IconId = 1;
    public enum Command { Settings = 1, CheckUpdates, OpenData, Exit }

    readonly HWND _hwnd;
    readonly uint _taskbarCreated;
    readonly Action<Command> _onCommand;
    readonly string _tip;
    HICON _icon;
    string? _balloonUrl;                     // opened when the last balloon is clicked
    bool _added;

    public TrayIcon(OverlayWindow host, string tip, Action<Command> onCommand)
    {
        (_tip, _onCommand) = (tip, onCommand);
        fixed (char* name = "TaskbarCreated") _taskbarCreated = PInvoke.RegisterWindowMessage(name);
        _hwnd = host.CreateInteractive(OnMessage);
        _icon = MakeIcon(PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON));
        Add();
    }

    void Add()
    {
        var data = Data(NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP | NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE);
        data.uCallbackMessage = WM_APP_TRAY;
        data.hIcon = _icon;
        Copy(_tip, (char*)&data.szTip, 128);
        _added = PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, &data);
    }

    NOTIFYICONDATAW Data(NOTIFY_ICON_DATA_FLAGS flags) => new()
    {
        cbSize = (uint)sizeof(NOTIFYICONDATAW),
        hWnd = _hwnd,
        uID = IconId,
        uFlags = flags,
    };

    static void Copy(string text, char* to, int capacity)
    {
        int n = Math.Min(text.Length, capacity - 1);
        text.AsSpan(0, n).CopyTo(new Span<char>(to, n));
        to[n] = '\0';
    }

    /// <summary>A Windows notification from the icon. A click on it opens <paramref name="url"/>, if given.</summary>
    public void Balloon(string title, string text, string? url = null)
    {
        _balloonUrl = url;
        var data = Data(NOTIFY_ICON_DATA_FLAGS.NIF_INFO);
        Copy(title, (char*)&data.szInfoTitle, 64);
        Copy(text, (char*)&data.szInfo, 256);
        data.dwInfoFlags = NOTIFY_ICON_INFOTIP_FLAGS.NIIF_INFO;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, &data);
    }

    LRESULT? OnMessage(uint msg, LPARAM lParam)
    {
        if (msg == _taskbarCreated && _taskbarCreated != 0) { Add(); return (LRESULT)0; }    // Explorer restarted
        if (msg != WM_APP_TRAY) return null;
        switch ((uint)(lParam.Value & 0xFFFF))
        {
            case WM_LBUTTONUP or WM_RBUTTONUP: ShowMenu(); break;
            case NIN_BALLOONUSERCLICK when _balloonUrl is { } url: Open(url); break;
        }
        return (LRESULT)0;
    }

    void ShowMenu()
    {
        var menu = PInvoke.CreatePopupMenu();
        try
        {
            void Item(Command id, string text)
            {
                fixed (char* t = text) PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, (nuint)id, t);
            }
            Item(Command.Settings, "Settings…");
            Item(Command.CheckUpdates, "Check for updates");
            Item(Command.OpenData, "Open data folder");
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
            Item(Command.Exit, "Exit");
            PInvoke.GetCursorPos(out var at);
            // Without this the menu does not close when the user clicks elsewhere (documented TrackPopupMenu caveat).
            PInvoke.SetForegroundWindow(_hwnd);
            var chosen = PInvoke.TrackPopupMenu(menu, TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON
                | TRACK_POPUP_MENU_FLAGS.TPM_BOTTOMALIGN, at.X, at.Y, 0, _hwnd, null);
            if (chosen.Value != 0) _onCommand((Command)chosen.Value);
        }
        finally { PInvoke.DestroyMenu(menu); }
    }

    /// <summary>Opens a folder or web page with the user's default handler.</summary>
    public static void Open(string target)
    {
        fixed (char* verb = "open")
        fixed (char* file = target)
            PInvoke.ShellExecute(default, verb, file, null, null, SHOW_WINDOW_CMD.SW_SHOWNORMAL);
    }

    /// <summary>
    /// Two opposed arrows (the exchange sign) on a gold disc, drawn at the size Windows asks for.
    /// </summary>
    static HICON MakeIcon(int size)
    {
        if (size < 16) size = 16;
        var px = new byte[size * size * 4];
        float s = size, c = (s - 1) / 2f, r = s / 2f - 0.5f, w = MathF.Max(1.1f, s / 14f);
        static float Seg(float x, float y, float ax, float ay, float bx, float by)
        {
            float dx = bx - ax, dy = by - ay;
            float t = Math.Clamp(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy), 0, 1);
            float ex = x - (ax + t * dx), ey = y - (ay + t * dy);
            return MathF.Sqrt(ex * ex + ey * ey);
        }
        float l = s * 0.24f, rr = s * 0.76f, y1 = s * 0.37f, y2 = s * 0.63f, head = s * 0.15f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float fx = x, fy = y;
                float disc = Math.Clamp(r - MathF.Sqrt((fx - c) * (fx - c) + (fy - c) * (fy - c)) + 0.5f, 0, 1);
                float d = MathF.Min(MathF.Min(Seg(fx, fy, l, y1, rr, y1), Seg(fx, fy, rr, y1, rr - head, y1 - head)),
                          MathF.Min(Seg(fx, fy, rr, y2, l, y2), Seg(fx, fy, l, y2, l + head, y2 + head)));
                float ink = Math.Clamp(w / 2 + 0.5f - d, 0, 1) * disc;
                // gold disc (200,160,74) under near-black arrows (18,20,26); straight (not premultiplied) alpha
                float rC = 200 + (18 - 200) * ink, gC = 160 + (20 - 160) * ink, bC = 74 + (26 - 74) * ink;
                int o = (y * size + x) * 4;
                (px[o], px[o + 1], px[o + 2], px[o + 3]) = ((byte)bC, (byte)gC, (byte)rC, (byte)(255 * disc));
            }

        var screen = PInvoke.GetDC(default);
        var color = Dib.Create(screen, size, size, out var bits);
        PInvoke.ReleaseDC(default, screen);
        px.CopyTo(new Span<byte>(bits, px.Length));
        var mask = PInvoke.CreateBitmap(size, size, 1, 1, null);
        try
        {
            var info = new ICONINFO { fIcon = true, hbmColor = color, hbmMask = mask };
            var icon = PInvoke.CreateIconIndirect(&info);
            if (icon.IsNull) throw new InvalidOperationException("CreateIconIndirect failed.");
            return icon;
        }
        finally
        {
            PInvoke.DeleteObject(color);
            PInvoke.DeleteObject(mask);
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = Data(0);
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &data);
            _added = false;
        }
        if (!_icon.IsNull) PInvoke.DestroyIcon(_icon);
        _icon = default;
    }
}
