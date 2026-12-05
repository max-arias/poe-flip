using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.DirectWrite;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Graphics.Gdi;

namespace PoeFlip.App;

/// <summary>A rendered panel: premultiplied BGRA, top-down, <c>Width * 4</c> bytes per row.</summary>
public sealed record PanelImage(int Width, int Height, byte[] PremultipliedBgra);

/// <summary>
/// Draws a <see cref="PanelModel"/> with Direct2D + DirectWrite into a 32bpp DIB through a DC render target.
/// Raw COM pointers (CsWin32 without marshaling); all of them are released in <see cref="Dispose"/>.
/// </summary>
public sealed unsafe class PanelRenderer : IDisposable
{
    public const int Width = 340;
    const float Pad = 12, LabelWidth = 60, RowGap = 3, LadderRow = 18, GapRow = 24;
    const float PriceX = 44, PriceWidth = 116, ItemsX = 168;

    ID2D1Factory* _d2d;
    IDWriteFactory* _dw;
    ID2D1DCRenderTarget* _rt;
    ID2D1SolidColorBrush* _brush;
    IDWriteTextFormat* _normal, _bold, _title, _mono, _big, _small;

    enum OpKind { RoundRect, Rect, Text, Stroke }
    struct Op
    {
        public OpKind Kind;
        public float X, Y, W, H;
        public D2D1_COLOR_F Color;
        public nint Layout;
    }

    static D2D1_COLOR_F Argb(uint argb, float opacity = 1f) => new()
    {
        a = ((argb >> 24) & 0xFF) / 255f * opacity,
        r = ((argb >> 16) & 0xFF) / 255f,
        g = ((argb >> 8) & 0xFF) / 255f,
        b = (argb & 0xFF) / 255f,
    };

    static readonly D2D1_COLOR_F Background = Argb(0xFF12141A, 0.93f);
    static readonly D2D1_COLOR_F Border = Argb(0xFFFFFFFF, 0.14f), TileFill = Argb(0xFFFFFFFF, 0.07f);
    static readonly D2D1_COLOR_F Divider = Argb(0xFF8B949E, 0.45f);
    static readonly D2D1_COLOR_F GapFill = Argb(0xFFD29922, 0.30f);
    static readonly D2D1_COLOR_F TextNormal = Argb(0xFFE6EDF3), TextDim = Argb(0xFF9AA4AF),
        TextGood = Argb(0xFF56D364), TextWarn = Argb(0xFFE3B341), TextBad = Argb(0xFFFF7B72),
        TextAsk = Argb(0xFFFF9C94), TextBid = Argb(0xFF7EE787), TextOnBadge = Argb(0xFF0D1117);

    public PanelRenderer()
    {
        void* f;
        PInvoke.D2D1CreateFactory(D2D1_FACTORY_TYPE.D2D1_FACTORY_TYPE_SINGLE_THREADED, ID2D1Factory.IID_Guid, null, out f).ThrowOnFailure();
        _d2d = (ID2D1Factory*)f;
        PInvoke.DWriteCreateFactory(DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED, out _dw).ThrowOnFailure();

        var props = new D2D1_RENDER_TARGET_PROPERTIES
        {
            type = D2D1_RENDER_TARGET_TYPE.D2D1_RENDER_TARGET_TYPE_DEFAULT,
            pixelFormat = new D2D1_PIXEL_FORMAT
            {
                format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED,
            },
            dpiX = 96,
            dpiY = 96,
            usage = D2D1_RENDER_TARGET_USAGE.D2D1_RENDER_TARGET_USAGE_GDI_COMPATIBLE,
            minLevel = D2D1_FEATURE_LEVEL.D2D1_FEATURE_LEVEL_DEFAULT,
        };
        ID2D1DCRenderTarget* rt;
        _d2d->CreateDCRenderTarget(&props, &rt);
        _rt = rt;
        // ClearType needs opaque pixels; the panel is per-pixel alpha.
        _rt->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE.D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        var white = Argb(0xFFFFFFFF);
        ID2D1SolidColorBrush* brush;
        _rt->CreateSolidColorBrush(&white, null, &brush);
        _brush = brush;

        _normal = Format("Segoe UI", DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, 14);
        _bold = Format("Segoe UI", DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_BOLD, 14);
        _title = Format("Segoe UI", DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_BOLD, 16);
        _mono = Format("Consolas", DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, 13);
        _big = Format("Segoe UI", DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, 24);
        _small = Format("Segoe UI", DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, 11);
    }

    IDWriteTextFormat* Format(string family, DWRITE_FONT_WEIGHT weight, float size)
    {
        IDWriteTextFormat* fmt;
        fixed (char* fam = family)
        fixed (char* locale = "en-us")
            _dw->CreateTextFormat(fam, null, weight, DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL, size, locale, &fmt);
        return fmt;
    }

    public PanelImage Render(PanelModel model)
    {
        int width = model.Width;
        var ops = new List<Op>();
        var layouts = new List<nint>();

        // Creates a layout and records it for release; returns its size.
        (nint Layout, float W, float H) Text(string text, IDWriteTextFormat* fmt, float maxWidth,
            DWRITE_TEXT_ALIGNMENT align = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING, bool wrap = true)
        {
            IDWriteTextLayout* layout;
            fixed (char* p = text) _dw->CreateTextLayout(p, (uint)text.Length, fmt, maxWidth, 10000, &layout);
            layouts.Add((nint)layout);
            layout->SetTextAlignment(align);
            if (!wrap) layout->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);
            DWRITE_TEXT_METRICS m;
            layout->GetMetrics(&m);
            return ((nint)layout, m.widthIncludingTrailingWhitespace, m.height);
        }
        void AddText(nint layout, float x, float y, D2D1_COLOR_F colour) =>
            ops.Add(new Op { Kind = OpKind.Text, X = x, Y = y, Layout = layout, Color = colour });
        void AddRect(OpKind kind, float x, float y, float w, float h, D2D1_COLOR_F colour) =>
            ops.Add(new Op { Kind = kind, X = x, Y = y, W = w, H = h, Color = colour });

        int height;
        try
        {
            float inner = width - 2 * Pad;
            float y = Pad;

            var (tl, _, th) = Text(model.Title, _title, inner - 106);   // the handle sits in the top-right corner
            AddText(tl, Pad, y, TextNormal);
            y += th + 6;

            if (model.BadgeText is { } badge)
            {
                var (bl, bw, bh) = Text(badge, _bold, 240, wrap: false);
                AddRect(OpKind.RoundRect, Pad, y, bw + 18, bh + 6, Argb(model.BadgeColour));
                AddText(bl, Pad + 9, y + 3, TextOnBadge);
                if (model.BadgeNote is { } note)
                {
                    var (nl, _, _) = Text(note, _normal, inner - bw - 28, wrap: false);
                    AddText(nl, Pad + bw + 28, y + 3, TextDim);
                }
                y += bh + 6 + 10;
            }

            if (model.Tiles is { Count: > 0 } tiles)
            {
                const float gap = 8;
                float tileH = tiles.Any(t => t.Sub is not null) ? 78 : 60;
                float tileW = (inner - gap * (tiles.Count - 1)) / tiles.Count;
                for (int i = 0; i < tiles.Count; i++)
                {
                    float x = Pad + i * (tileW + gap);
                    AddRect(OpKind.RoundRect, x, y, tileW, tileH, TileFill);
                    var (cl, _, _) = Text(tiles[i].Label, _small, tileW - 20, wrap: false);
                    AddText(cl, x + 10, y + 8, TextDim);
                    var (vl, _, _) = Text(tiles[i].Value, _big, tileW - 16, wrap: false);
                    AddText(vl, x + 10, y + 23, tiles[i].Tone switch { Tone.Good => TextBid, Tone.Warn => TextWarn, Tone.Dim => TextDim, _ => TextNormal });
                    if (tiles[i].Sub is { } subText)
                    {
                        var (sl, _, _) = Text(subText, _small, tileW - 16, wrap: false);
                        AddText(sl, x + 10, y + 57, TextDim);
                    }
                    y += i == tiles.Count - 1 ? tileH + 8 : 0;
                }
            }

            foreach (var line in model.Lines)
            {
                var colour = line.Tone switch
                {
                    Tone.Good => TextGood, Tone.Warn => TextWarn, Tone.Bad => TextBad, Tone.Dim => TextDim, _ => TextNormal,
                };
                float rowH = 0;
                if (line.Label.Length > 0)
                {
                    var (ll, _, lh) = Text(line.Label, _bold, LabelWidth, wrap: false);
                    AddText(ll, Pad, y, line.Tone == Tone.Warn ? TextWarn : TextDim);
                    rowH = lh;
                }
                float x = line.Label.Length > 0 ? Pad + LabelWidth : Pad;
                var (tl2, _, th2) = Text(line.Text, line.Big ? _title : _normal, width - Pad - x);
                AddText(tl2, x, y - (line.Big ? 2 : 0), colour);
                y += Math.Max(rowH, th2) + RowGap;
            }

            if (model.Ladder.Count > 0)
            {
                y += 3;
                AddRect(OpKind.Rect, Pad, y, inner, 1, Divider);
                y += 7;
                foreach (var row in model.Ladder)
                {
                    if (row.Kind == LadderKind.Gap)
                    {
                        AddRect(OpKind.RoundRect, Pad - 4, y + 1, inner + 8, GapRow - 2, GapFill);
                        var (gl, _, gh) = Text(row.Price, _mono, inner, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER, wrap: false);
                        AddText(gl, Pad, y + (GapRow - gh) / 2, TextNormal);
                        y += GapRow;
                        continue;
                    }
                    var tone = row.Aggregate ? TextDim : row.Kind == LadderKind.Ask ? TextAsk : TextBid;
                    var (kl, _, _) = Text(row.Kind == LadderKind.Ask ? "ask" : "bid", _mono, PriceX, wrap: false);
                    AddText(kl, Pad, y, TextDim);
                    var (pl, _, _) = Text(row.Price, _mono, PriceWidth, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING, wrap: false);
                    AddText(pl, Pad + PriceX, y, tone);
                    float itemsW = inner - ItemsX;
                    var (il, _, _) = Text(row.Items, _mono, itemsW, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING, wrap: false);
                    AddText(il, Pad + ItemsX, y, tone);
                    y += LadderRow;
                }
            }

            height = (int)MathF.Ceiling(y + Pad - RowGap);
            ops.Insert(0, new Op { Kind = OpKind.RoundRect, W = width, H = height, Color = Background });
            ops.Insert(1, new Op { Kind = OpKind.Stroke, X = 0.5f, Y = 0.5f, W = width - 1, H = height - 1, Color = Border });
            return Draw(ops, width, height);
        }
        finally
        {
            foreach (var l in layouts) ((IDWriteTextLayout*)l)->Release();
        }
    }

    /// <summary>Collects draw operations and the text layouts they use.</summary>
    sealed class Sheet(PanelRenderer r)
    {
        public readonly List<Op> Ops = [];
        readonly List<nint> _layouts = [];

        public (nint Layout, float W, float H) Text(string text, IDWriteTextFormat* fmt, float maxWidth,
            DWRITE_TEXT_ALIGNMENT align = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING)
        {
            IDWriteTextLayout* layout;
            fixed (char* p = text) r._dw->CreateTextLayout(p, (uint)text.Length, fmt, maxWidth, 10000, &layout);
            _layouts.Add((nint)layout);
            layout->SetTextAlignment(align);
            layout->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);
            DWRITE_TEXT_METRICS m;
            layout->GetMetrics(&m);
            return ((nint)layout, m.widthIncludingTrailingWhitespace, m.height);
        }
        public void Put(string text, IDWriteTextFormat* fmt, float x, float y, float maxWidth, D2D1_COLOR_F colour,
            DWRITE_TEXT_ALIGNMENT align = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING) =>
            Ops.Add(new Op { Kind = OpKind.Text, X = x, Y = y, Layout = Text(text, fmt, maxWidth, align).Layout, Color = colour });
        public void Rect(OpKind kind, float x, float y, float w, float h, D2D1_COLOR_F colour) =>
            Ops.Add(new Op { Kind = kind, X = x, Y = y, W = w, H = h, Color = colour });
        public void Release() { foreach (var l in _layouts) ((IDWriteTextLayout*)l)->Release(); }
    }

    public const int WidgetGrip = 26, WidgetFlips = 54, WidgetSurvey = 66, WidgetOrders = 84, WidgetExit = 30, WidgetHeight = 28;
    public const int WidgetWidth = WidgetGrip + WidgetFlips + WidgetSurvey + WidgetOrders + WidgetExit;

    /// <summary>The persistent bar: grip dots, "Flips", "Survey" and "Orders" (lit while open), a cross that quits.</summary>
    public PanelImage RenderWidget(bool listOpen, bool surveyOpen = false, bool ordersOpen = false, int orders = 0)
    {
        const int width = WidgetWidth;
        var s = new Sheet(this);
        try
        {
            s.Rect(OpKind.RoundRect, 0, 0, width, WidgetHeight, Background);
            s.Rect(OpKind.Stroke, 0.5f, 0.5f, width - 1, WidgetHeight - 1, Border);
            foreach (int gx in (int[])[9, 15])
                foreach (int gy in (int[])[8, 13, 18]) s.Rect(OpKind.Rect, gx, gy, 2, 2, TextDim);
            if (listOpen) s.Rect(OpKind.RoundRect, WidgetGrip, 3, WidgetFlips, WidgetHeight - 6, GapFill);
            s.Put("Flips", _bold, WidgetGrip, 4, WidgetFlips, listOpen ? TextWarn : TextNormal, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            if (surveyOpen) s.Rect(OpKind.RoundRect, WidgetGrip + WidgetFlips, 3, WidgetSurvey, WidgetHeight - 6, GapFill);
            s.Put("Survey", _bold, WidgetGrip + WidgetFlips, 4, WidgetSurvey, surveyOpen ? TextWarn : TextNormal, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            int ox = WidgetGrip + WidgetFlips + WidgetSurvey;
            if (ordersOpen) s.Rect(OpKind.RoundRect, ox, 3, WidgetOrders, WidgetHeight - 6, GapFill);
            s.Put(orders > 0 ? $"Orders {orders}" : "Orders", _bold, ox, 4, WidgetOrders, ordersOpen ? TextWarn : orders > 0 ? TextGood : TextNormal, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            s.Put("\u2715", _normal, ox + WidgetOrders, 4, WidgetExit, TextBad, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            return Draw(s.Ops, width, WidgetHeight);
        }
        finally { s.Release(); }
    }

    public const int ListWidth = 470, ListRowHeight = 22;

    /// <summary>The flip list. Rows start at <paramref name="firstRowY"/> and are <see cref="ListRowHeight"/> apart.</summary>
    public PanelImage RenderList(FlipListModel model, out int firstRowY)
    {
        const float nameW = 176, priceX = 188, priceW = 62, rangeX = 250, rangeW = 52, volX = 302, volW = 58, liveX = 372;
        const DWRITE_TEXT_ALIGNMENT right = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING;
        var s = new Sheet(this);
        try
        {
            float y = Pad;
            s.Put(model.Title, _bold, Pad, y, ListWidth - 2 * Pad, TextNormal);
            y += 24;
            s.Put("ITEM", _small, Pad, y, nameW, TextDim);
            s.Put("PRICE", _small, priceX, y, priceW, TextDim, right);
            s.Put("RANGE", _small, rangeX, y, rangeW, TextDim, right);
            s.Put("PER HOUR", _small, volX, y, volW, TextDim, right);
            s.Put("LIVE CHECK", _small, liveX, y, ListWidth - Pad - liveX, TextDim);
            y += 18;
            firstRowY = (int)y;
            foreach (var row in model.Rows)
            {
                if (row.Copied) s.Rect(OpKind.RoundRect, Pad - 6, y - 1, ListWidth - 2 * Pad + 12, ListRowHeight - 2, GapFill);
                var main = row.Dim ? TextDim : TextNormal;
                s.Put(row.Name, _normal, Pad, y, nameW, main);
                s.Put(row.Price, _mono, priceX, y + 2, priceW, main, right);
                s.Put(row.Range, _mono, rangeX, y + 2, rangeW, main, right);
                s.Put(row.PerHour, _mono, volX, y + 2, volW, main, right);
                s.Put(row.Live, _mono, liveX, y + 2, ListWidth - Pad - liveX,
                    row.LiveTone switch { Tone.Good => TextGood, Tone.Bad => TextBad, Tone.Warn => TextWarn, _ => TextDim });
                y += ListRowHeight;
            }
            y += 4;
            foreach (var note in model.Notes)
            {
                s.Put(note, _normal, Pad, y, ListWidth - 2 * Pad, TextDim);
                y += 19;
            }
            int height = (int)MathF.Ceiling(y + Pad - 4);
            s.Ops.Insert(0, new Op { Kind = OpKind.RoundRect, W = ListWidth, H = height, Color = Background });
            s.Ops.Insert(1, new Op { Kind = OpKind.Stroke, X = 0.5f, Y = 0.5f, W = ListWidth - 1, H = height - 1, Color = Border });
            return Draw(s.Ops, ListWidth, height);
        }
        finally { s.Release(); }
    }

    /// <summary>Where the orders list's two buttons start: "mark this step done" and "stop tracking".</summary>
    public const int OrdersWidth = 520, OrdersNextX = 404, OrdersCancelX = 484;

    /// <summary>My open flips. Rows start at <paramref name="firstRowY"/> and are <see cref="ListRowHeight"/> apart.</summary>
    public PanelImage RenderOrders(OrdersModel model, out int firstRowY)
    {
        const float nameW = 150, stateX = 166, stateW = 60, qtyX = 220, qtyW = 52, buyX = 274, sellX = 322, numW = 46, ageX = 370, ageW = 30;
        const DWRITE_TEXT_ALIGNMENT right = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING, centre = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER;
        var s = new Sheet(this);
        try
        {
            float y = Pad;
            s.Put(model.Title, _bold, Pad, y, OrdersWidth - 2 * Pad, TextNormal);
            y += 24;
            if (model.Rows.Count > 0)
            {
                s.Put("ITEM", _small, Pad, y, nameW, TextDim);
                s.Put("STATE", _small, stateX, y, stateW, TextDim);
                s.Put("DONE", _small, qtyX, y, qtyW, TextDim, right);
                s.Put("BUY", _small, buyX, y, numW, TextDim, right);
                s.Put("SELL", _small, sellX, y, numW, TextDim, right);
                s.Put("AGE", _small, ageX, y, ageW, TextDim, right);
                y += 18;
            }
            firstRowY = (int)y;
            foreach (var row in model.Rows)
            {
                s.Put(row.Name, _normal, Pad, y, nameW, TextNormal);
                s.Put(row.State, _small, stateX, y + 3, stateW, row.StateTone switch { Tone.Good => TextGood, Tone.Warn => TextWarn, _ => TextDim });
                s.Put(row.Qty, _mono, qtyX, y + 2, qtyW, TextNormal, right);
                s.Put(row.Buy, _mono, buyX, y + 2, numW, TextBid, right);
                s.Put(row.Sell, _mono, sellX, y + 2, numW, TextWarn, right);
                s.Put(row.Age, _mono, ageX, y + 2, ageW, row.Stale ? TextWarn : TextDim, right);
                s.Rect(OpKind.RoundRect, OrdersNextX, y, OrdersCancelX - OrdersNextX - 8, ListRowHeight - 3, TileFill);
                s.Put("\u2713 " + row.Next, _small, OrdersNextX, y + 3, OrdersCancelX - OrdersNextX - 8, TextGood, centre);
                s.Put("\u2715", _normal, OrdersCancelX, y, OrdersWidth - Pad - OrdersCancelX, TextBad, centre);
                y += ListRowHeight;
            }
            y += 4;
            foreach (var note in model.Notes)
            {
                s.Put(note, _normal, Pad, y, OrdersWidth - 2 * Pad, TextDim);
                y += 19;
            }
            int height = (int)MathF.Ceiling(y + Pad - 4);
            s.Ops.Insert(0, new Op { Kind = OpKind.RoundRect, W = OrdersWidth, H = height, Color = Background });
            s.Ops.Insert(1, new Op { Kind = OpKind.Stroke, X = 0.5f, Y = 0.5f, W = OrdersWidth - 1, H = height - 1, Color = Border });
            return Draw(s.Ops, OrdersWidth, height);
        }
        finally { s.Release(); }
    }

    public const int SurveyWidth = 350;

    /// <summary>The survey card: see-through, one row per item with its verdict and the prices to use.</summary>
    public PanelImage RenderSurvey(SurveyModel model)
    {
        const float nameW = 164, stateX = 178, stateW = 34, buyX = 212, sellX = 256, numW = 42, gainX = 298, gainW = 40;
        const DWRITE_TEXT_ALIGNMENT right = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING;
        var s = new Sheet(this);
        try
        {
            float y = Pad;
            s.Put(model.Title, _bold, Pad, y, SurveyWidth - 2 * Pad, TextNormal);
            y += 24;
            if (model.Rows.Count > 0)
            {
                s.Put("ITEM", _small, Pad, y, nameW, TextDim);
                s.Put("BUY", _small, buyX, y, numW, TextDim, right);
                s.Put("SELL", _small, sellX, y, numW, TextDim, right);
                s.Put("GAP", _small, gainX, y, gainW, TextDim, right);
                y += 18;
            }
            foreach (var row in model.Rows)
            {
                if (row.State == RowState.Next) s.Rect(OpKind.RoundRect, Pad - 6, y - 1, SurveyWidth - 2 * Pad + 12, ListRowHeight - 2, GapFill);
                var tone = row.State switch { RowState.Yes => TextGood, RowState.No => TextBad, _ => TextDim };
                s.Put(row.Name, _normal, Pad, y, nameW, row.State is RowState.Todo or RowState.No ? TextDim : TextNormal);
                s.Put(row.State switch { RowState.Yes => "YES", RowState.No => "NO", RowState.Next => "\u25B6", _ => "" }, _small, stateX, y + 3, stateW, row.State == RowState.Next ? TextWarn : tone);
                s.Put(row.Buy, _mono, buyX, y + 2, numW, row.State == RowState.Yes ? TextNormal : TextDim, right);
                s.Put(row.Sell, _mono, sellX, y + 2, numW, row.State == RowState.Yes ? TextNormal : TextDim, right);
                s.Put(row.Margin, _mono, gainX, y + 2, gainW, tone, right);
                y += ListRowHeight;
            }
            y += 4;
            foreach (var note in model.Notes)
            {
                s.Put(note, _normal, Pad, y, SurveyWidth - 2 * Pad, TextDim);
                y += 19;
            }
            int height = (int)MathF.Ceiling(y + Pad - 4);
            s.Ops.Insert(0, new Op { Kind = OpKind.RoundRect, W = SurveyWidth, H = height, Color = Argb(0xFF12141A, 0.78f) });
            s.Ops.Insert(1, new Op { Kind = OpKind.Stroke, X = 0.5f, Y = 0.5f, W = SurveyWidth - 1, H = height - 1, Color = Border });
            return Draw(s.Ops, SurveyWidth, height);
        }
        finally { s.Release(); }
    }

    PanelImage Draw(List<Op> ops, int width, int height)
    {
        var screen = PInvoke.GetDC(default);
        var mem = PInvoke.CreateCompatibleDC(screen);
        var dib = Dib.Create(screen, width, height, out var bits);
        var old = PInvoke.SelectObject(mem, dib);
        try
        {
            var sub = new RECT { left = 0, top = 0, right = width, bottom = height };
            _rt->BindDC(mem, &sub);
            _rt->BeginDraw();
            var clear = new D2D1_COLOR_F();
            _rt->Clear(&clear);
            foreach (var op in ops)
            {
                var colour = op.Color;
                _brush->SetColor(&colour);
                var brush = (ID2D1Brush*)_brush;
                switch (op.Kind)
                {
                    case OpKind.RoundRect:
                        var rr = new D2D1_ROUNDED_RECT { rect = new D2D_RECT_F { left = op.X, top = op.Y, right = op.X + op.W, bottom = op.Y + op.H }, radiusX = 8, radiusY = 8 };
                        _rt->FillRoundedRectangle(&rr, brush);
                        break;
                    case OpKind.Stroke:
                        var sr = new D2D1_ROUNDED_RECT { rect = new D2D_RECT_F { left = op.X, top = op.Y, right = op.X + op.W, bottom = op.Y + op.H }, radiusX = 8, radiusY = 8 };
                        _rt->DrawRoundedRectangle(&sr, brush, 1f, null);
                        break;
                    case OpKind.Rect:
                        var r = new D2D_RECT_F { left = op.X, top = op.Y, right = op.X + op.W, bottom = op.Y + op.H };
                        _rt->FillRectangle(&r, brush);
                        break;
                    default:
                        _rt->DrawTextLayout(new D2D_POINT_2F { x = op.X, y = op.Y }, (IDWriteTextLayout*)op.Layout, brush, D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE);
                        break;
                }
            }
            _rt->EndDraw().ThrowOnFailure();
            return new PanelImage(width, height, new ReadOnlySpan<byte>(bits, width * height * 4).ToArray());
        }
        finally
        {
            PInvoke.SelectObject(mem, old);
            PInvoke.DeleteObject(dib);
            PInvoke.DeleteDC(mem);
            PInvoke.ReleaseDC(default, screen);
        }
    }

    public void Dispose()
    {
        if (_d2d is null) return;
        _normal->Release(); _bold->Release(); _title->Release(); _mono->Release(); _big->Release(); _small->Release();
        _brush->Release(); _rt->Release(); _dw->Release(); _d2d->Release();
        _d2d = null;
    }
}
