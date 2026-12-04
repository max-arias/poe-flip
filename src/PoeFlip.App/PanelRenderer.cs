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

            var (tl, _, th) = Text(model.Title, _title, inner - 80);   // the handle sits in the top-right corner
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
                const float gap = 8, tileH = 60;
                float tileW = (inner - gap * (tiles.Count - 1)) / tiles.Count;
                for (int i = 0; i < tiles.Count; i++)
                {
                    float x = Pad + i * (tileW + gap);
                    AddRect(OpKind.RoundRect, x, y, tileW, tileH, TileFill);
                    var (cl, _, _) = Text(tiles[i].Label, _small, tileW - 20, wrap: false);
                    AddText(cl, x + 10, y + 8, TextDim);
                    var (vl, _, _) = Text(tiles[i].Value, _big, tileW - 16, wrap: false);
                    AddText(vl, x + 10, y + 23, tiles[i].Tone switch { Tone.Good => TextBid, Tone.Warn => TextWarn, Tone.Dim => TextDim, _ => TextNormal });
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
