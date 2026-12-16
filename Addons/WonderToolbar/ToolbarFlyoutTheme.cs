using System.Drawing;
using System.Drawing.Drawing2D;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

/// <summary>
/// Centralized 1:1 layout tokens translated directly from Seelen UI's
/// spacings.css, radius.css, fancy-toolbar.scss, and popover stylesheets.
/// </summary>
internal static class SeelenMetrics
{
    // spacings.css
    public const float Space2Xs = 4f;
    public const float SpaceXs = 8f;
    public const float SpaceS = 12f;
    public const float SpaceM = 16f;
    public const float SpaceL = 20f;

    // radius.css
    public const float RadiusXs = 4f;
    public const float RadiusS = 6f;
    public const float RadiusM = 10f;
    public const float RadiusL = 16f;

    // Popover & Context Menu dimensions
    public const int PopupWidth = 350;
    public const float PopupPad = 12f;
    public const float SectionGap = 12f;
    public const float CardPadX = 12f;
    public const float CardPadY = 10f;
    public const float RowHeight = 34f;
    public const float ContextMenuPad = 6f;
    public const float ContextMenuRowH = 32f;
}

internal enum FlyoutBtnSkin { Transparent, Default, Solid }

internal sealed class FlyoutHitBox
{
    public string Id { get; set; } = "";
    public RectangleF Bounds { get; set; }
    public Action? OnClick { get; set; }
}

internal sealed class FlyoutSliderHit
{
    public string Id { get; set; } = "";
    public RectangleF Track { get; set; }
    public Action<int> OnSetPct { get; set; } = _ => { };
}

/// <summary>
/// Contrast-adaptive palette and exact design tokens (spacing 4/8/12/16/20/24, radius 4/6/10/16,
/// flat 24px pill sliders, 36x18 toggle switches, 16px radios, and crisp vector glyphs).
/// </summary>
internal readonly struct FlyoutPalette
{
    public readonly Color BgDark, Bg, BgLight, Fg, FgSec, FgMuted, Accent, UiFg, Hover, Pressed, Selected;

    public FlyoutPalette(WonderToolbarConfig cfg, float ease)
    {
        Color b = WonderTheme.FromHex(cfg.BgColor, 255);
        Color fg = WonderTheme.FromHex(cfg.TextColor, 255);
        Color mu = WonderTheme.FromHex(cfg.MutedColor, 255);
        Color ac = WonderTheme.FromHex(cfg.AccentColor, 255);

        int aSurf = Math.Clamp((int)(250 * ease), 0, 250);
        BgDark   = Color.FromArgb(aSurf, Math.Max(0, b.R - 6), Math.Max(0, b.G - 6), Math.Max(0, b.B - 6));
        Bg       = Color.FromArgb(aSurf, Math.Min(255, b.R + 4), Math.Min(255, b.G + 5), Math.Min(255, b.B + 4));
        BgLight  = Color.FromArgb(aSurf, Math.Min(255, b.R + 16), Math.Min(255, b.G + 19), Math.Min(255, b.B + 17));
        Fg       = Color.FromArgb(Math.Clamp((int)(248 * ease), 0, 248), fg);
        FgSec    = Color.FromArgb(Math.Clamp((int)(215 * ease), 0, 215), mu);
        FgMuted  = Color.FromArgb(Math.Clamp((int)(120 * ease), 0, 120), mu);
        Accent   = Color.FromArgb(Math.Clamp((int)(255 * ease), 0, 255), ac);

        double lum = 0.299 * ac.R + 0.587 * ac.G + 0.114 * ac.B;
        UiFg = lum > 135
            ? Color.FromArgb(Math.Clamp((int)(255 * ease), 0, 255), 14, 18, 16)
            : Color.FromArgb(Math.Clamp((int)(255 * ease), 0, 255), 248, 250, 252);

        Hover    = Color.FromArgb(Math.Clamp((int)(51 * ease), 0, 56), ac); // 20%
        Pressed  = Color.FromArgb(Math.Clamp((int)(76 * ease), 0, 80), ac); // 30%
        Selected = Color.FromArgb(Math.Clamp((int)(26 * ease), 0, 30), ac); // 10%
    }
}

internal static class FlyoutUi
{
    public const float Pad = 8f;    // --spacing-xs
    public const float GapXs = 8f;  // --spacing-xs
    public const float Gap2Xs = 4f; // --spacing-2xs
    public const float RadXs = 4f;  // --radius-xs
    public const float RadS = 6f;   // --radius-s
    public const float RadM = 10f;  // --radius-m

    public static void FillRound(Graphics g, RectangleF r, float radius, Color col)
    {
        using var p = WonderTheme.RoundRect(r, radius);
        using var b = new SolidBrush(col);
        g.FillPath(b, p);
    }

    public static void DrawElevatedCard(Graphics g, RectangleF r, float radius, Color fill, float ease)
    {
        using (var sp = WonderTheme.RoundRect(new RectangleF(r.X, r.Y + 1.5f, r.Width, r.Height), radius))
        using (var sb = new SolidBrush(Color.FromArgb(Math.Clamp((int)(34 * ease), 0, 36), 0, 0, 0)))
            g.FillPath(sb, sp);
        FillRound(g, r, radius, fill);
    }

    public static void DrawRadioDot(Graphics g, float x, float y, bool isChecked, FlyoutPalette pal)
    {
        if (isChecked)
        {
            using var ab = new SolidBrush(pal.Accent); g.FillEllipse(ab, x, y, 16f, 16f);
            using var ib = new SolidBrush(pal.UiFg); g.FillEllipse(ib, x + 4f, y + 4f, 8f, 8f);
        }
        else
        {
            using var pen = new Pen(pal.FgMuted, 1.8f); g.DrawEllipse(pen, x + 1f, y + 1f, 14f, 14f);
        }
    }

    public static string FormatMinSec(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes}:{ts.Seconds:00}";
    }

    public static void DrawWifiGlyphSmall(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, x + 0.5f, y + 1f, 13f, 13f, 225, 90);
        g.DrawArc(pen, x + 3f, y + 3.8f, 8f, 8f, 225, 90);
        using var br = new SolidBrush(c);
        g.FillEllipse(br, x + 5.7f, y + 8.6f, 2.6f, 2.6f);
    }

    public static void DrawWifiSignalBars(Graphics g, float x, float y, int pct, Color active, Color inactive)
    {
        int bars = pct <= 0 ? 0 : pct >= 75 ? 4 : pct >= 50 ? 3 : pct >= 25 ? 2 : 1;
        for (int b = 0; b < 4; b++)
        {
            float bh = 3.5f + b * 2.5f;
            using var br = new SolidBrush(b < bars ? active : inactive);
            g.FillRectangle(br, x + b * 3.5f, y + (12f - bh), 2.3f, bh);
        }
    }

    public static void DrawMiniBatteryIcon(Graphics g, float x, float y, int pct, Color c)
    {
        using (var pen = new Pen(c, 1.1f)) g.DrawRectangle(pen, x, y, 14f, 8f);
        using (var br = new SolidBrush(c))
        {
            g.FillRectangle(br, x + 14.5f, y + 2f, 1.8f, 4f);
            float fw = Math.Clamp(pct / 100f, 0f, 1f) * 10.6f;
            if (fw > 0.5f) g.FillRectangle(br, x + 1.7f, y + 1.7f, fw, 4.6f);
        }
    }

    public static void DrawBtCategoryGlyph(Graphics g, float x, float y, string cat, Color c)
    {
        using var pen = new Pen(c, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (cat)
        {
            case "Audio": g.DrawArc(pen, x + 1f, y + 1f, 11f, 11f, 180, 180); g.DrawRectangle(pen, x + 0.5f, y + 6.5f, 2.8f, 4.5f); g.DrawRectangle(pen, x + 9.7f, y + 6.5f, 2.8f, 4.5f); break;
            case "Input": g.DrawEllipse(pen, x + 2.5f, y + 0.5f, 8f, 12f); g.DrawLine(pen, x + 6.5f, y + 2.5f, x + 6.5f, y + 5.5f); break;
            case "Phone": g.DrawRectangle(pen, x + 3f, y + 0.5f, 7f, 12f); g.DrawLine(pen, x + 5.5f, y + 10.5f, x + 7.5f, y + 10.5f); break;
            default: g.DrawLines(pen, [new PointF(x + 3f, y + 3f), new PointF(x + 10f, y + 9f), new PointF(x + 6.5f, y + 12f), new PointF(x + 6.5f, y + 0.5f), new PointF(x + 10f, y + 3.5f), new PointF(x + 3f, y + 9.5f)]); break;
        }
    }

    public static void DrawSunGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.3f) { StartCap = LineCap.Round };
        float cx = x + 7f, cy = y + 7f;
        g.DrawEllipse(pen, cx - 3f, cy - 3f, 6f, 6f);
        for (int i = 0; i < 8; i++)
        {
            float ang = i * MathF.PI * 0.25f;
            g.DrawLine(pen, cx + MathF.Cos(ang) * 4.8f, cy + MathF.Sin(ang) * 4.8f, cx + MathF.Cos(ang) * 6.4f, cy + MathF.Sin(ang) * 6.4f);
        }
    }

    public static void DrawSparkline(Graphics g, RectangleF r, byte[] ring, int head, int count, Color col, float ease)
    {
        int n = Math.Max(2, count);
        var pts = new PointF[n];
        int len = ring.Length;
        for (int i = 0; i < n; i++)
        {
            int idx = count < len ? i : (head + i) % len;
            byte val = count > 0 ? ring[idx % len] : (byte)0;
            pts[i] = new PointF(r.X + (i / (float)(n - 1)) * r.Width, r.Bottom - Math.Clamp(val / 100f, 0f, 1f) * (r.Height - 4f) - 2f);
        }
        using var fillPath = new GraphicsPath();
        fillPath.AddLines(pts); fillPath.AddLine(pts[^1].X, r.Bottom, pts[0].X, r.Bottom); fillPath.CloseFigure();
        using (var fillBr = new LinearGradientBrush(r, Color.FromArgb((int)(65 * ease), col), Color.FromArgb(0, col), 90f)) g.FillPath(fillBr, fillPath);
        using (var pen = new Pen(Color.FromArgb((int)(225 * ease), col), 1.6f) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts);
    }

    public static void DrawFolderGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.35f) { LineJoin = LineJoin.Round };
        g.DrawLines(pen, [new PointF(x, y + 2), new PointF(x + 4.5f, y + 2), new PointF(x + 6, y + 4), new PointF(x + 13, y + 4), new PointF(x + 13, y + 11.5f), new PointF(x, y + 11.5f), new PointF(x, y + 2)]);
    }

    public static void DrawSpeakerGlyph(Graphics g, float x, float y, bool muted, Color c)
    {
        using var pen = new Pen(c, 1.3f) { StartCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPolygon(pen, [new PointF(x + 0.5f, y + 4), new PointF(x + 3.5f, y + 4), new PointF(x + 7, y + 1), new PointF(x + 7, y + 11), new PointF(x + 3.5f, y + 8), new PointF(x + 0.5f, y + 8)]);
        if (muted) { g.DrawLine(pen, x + 9.2f, y + 4, x + 13, y + 8); g.DrawLine(pen, x + 13, y + 4, x + 9.2f, y + 8); }
        else g.DrawArc(pen, x + 6.5f, y + 2.5f, 5.5f, 7f, -45, 90);
    }

    public static void DrawQuickIcon(Graphics g, string id, RectangleF r, Color c, string fontFamily)
    {
        using var pen = new Pen(c, 1.85f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        switch (id)
        {
            case "qs-net":
                g.DrawArc(pen, r.X + 2, r.Y + 4, 20, 20, 225, 90);
                g.DrawArc(pen, r.X + 6, r.Y + 8, 12, 12, 225, 90);
                using (var br = new SolidBrush(c)) g.FillEllipse(br, cx - 1.8f, r.Y + 16.5f, 3.6f, 3.6f);
                break;
            case "qs-bt":
                g.DrawLines(pen, [new PointF(r.X + 6, r.Y + 6.5f), new PointF(r.X + 18, r.Y + 16.5f), new PointF(cx, r.Y + 21), new PointF(cx, r.Y + 3), new PointF(r.X + 18, r.Y + 7.5f), new PointF(r.X + 6, r.Y + 17.5f)]);
                break;
            case "qs-aud":
                g.DrawPolygon(pen, [new PointF(r.X + 3, cy - 3), new PointF(r.X + 7.5f, cy - 3), new PointF(r.X + 12.5f, cy - 7.5f), new PointF(r.X + 12.5f, cy + 7.5f), new PointF(r.X + 7.5f, cy + 3), new PointF(r.X + 3, cy + 3)]);
                g.DrawArc(pen, r.X + 12, cy - 4.5f, 6, 9, -45, 90);
                g.DrawArc(pen, r.X + 13, cy - 7f, 9, 14, -48, 96);
                break;
            case "qs-pwr":
                g.DrawLines(pen, [new PointF(cx + 2f, r.Y + 2.5f), new PointF(cx - 5.5f, cy + 1f), new PointF(cx + 0.5f, cy + 1f), new PointF(cx - 2f, r.Bottom - 2.5f), new PointF(cx + 5.5f, cy - 1f), new PointF(cx - 0.5f, cy - 1f), new PointF(cx + 2f, r.Y + 2.5f)]);
                break;
            case "qs-nl":
                g.DrawArc(pen, r.X + 4, r.Y + 3.5f, 16, 16, 35, 235);
                break;
            case "qs-hdr":
                using (var hp = WonderTheme.RoundRect(new RectangleF(r.X - 2f, r.Y + 4f, r.Width + 4f, r.Height - 8f), 5f))
                    g.DrawPath(pen, hp);
                using (var fnt = ToolbarFonts.Create(fontFamily, 9.5f, bold: true))
                using (var br = new SolidBrush(c))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("HDR", fnt, br, new RectangleF(r.X - 2f, r.Y + 4f, r.Width + 4f, r.Height - 8f), sf);
                break;
        }
    }
}
