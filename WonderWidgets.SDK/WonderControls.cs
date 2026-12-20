using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WonderWidgets.SDK;

/// <summary>
/// Precision Matte (Lime &amp; Obsidian) centralized design tokens for Wonder Widgets.
/// Pixel-sized fonts for DPI-proof layout; zero pure #000000, zero neon #00FF00, zero glows.
/// </summary>
public static class WonderTheme
{
    // ---- 1. Color Palette: Surfaces (Matte Obsidian Luminance Stepping) ----
    public static readonly Color Canvas   = Color.FromArgb(12, 13, 12);          // #0C0D0C
    public static readonly Color Surface1 = Color.FromArgb(19, 21, 19);          // #131513
    public static readonly Color Surface2 = Color.FromArgb(27, 30, 27);          // #1B1E1B

    // ---- 1b. Hairline Borders (Translucent for GDI+ OnPaint + Opaque for Win32 child controls) ----
    public static readonly Color BorderDefault       = Color.FromArgb(20, 240, 245, 235);  // rgba(240, 245, 235, 0.08)
    public static readonly Color BorderHover         = Color.FromArgb(46, 240, 245, 235);  // rgba(240, 245, 235, 0.18)
    public static readonly Color BorderDefaultOpaque = Color.FromArgb(37, 40, 37);         // #252825 (8% over #131513)
    public static readonly Color BorderHoverOpaque   = Color.FromArgb(60, 64, 59);         // #3C403B (18% over #131513)

    // ---- 1c. Text Hierarchy ----
    public static readonly Color TextPrimary   = Color.FromArgb(242, 244, 240);  // #F2F4F0
    public static readonly Color TextSecondary = Color.FromArgb(155, 160, 151);  // #9BA097
    public static readonly Color TextMetadata  = Color.FromArgb(95, 100, 92);    // #5F645C

    // ---- 1d. Primary Accent (Signal Lime — strictly for CTAs, active nav, live dots, focus) ----
    public static readonly Color Accent                 = Color.FromArgb(180, 240, 48);      // #B4F030
    public static readonly Color AccentHover            = Color.FromArgb(160, 217, 36);      // #A0D924
    public static readonly Color AccentTint             = Color.FromArgb(26, 180, 240, 48);  // rgba(180, 240, 48, 0.10)
    public static readonly Color AccentBorderTint       = Color.FromArgb(77, 180, 240, 48);  // rgba(180, 240, 48, 0.30)
    public static readonly Color AccentTintOpaque       = Color.FromArgb(35, 43, 22);        // #232B16 (10% over #131513)
    public static readonly Color AccentBorderTintOpaque = Color.FromArgb(67, 87, 28);        // #43571C (30% over #131513)
    public static readonly Color TextOnAccent           = Color.FromArgb(12, 13, 12);        // #0C0D0C (never white on lime)

    // ---- 1e. Semantic Status (Desaturated, harmonious with Signal Lime) ----
    public static readonly Color Success          = Color.FromArgb(76, 184, 106);       // #4CB86A
    public static readonly Color SuccessTint      = Color.FromArgb(26, 76, 184, 106);   // 10%
    public static readonly Color Warning          = Color.FromArgb(217, 161, 38);       // #D9A126
    public static readonly Color WarningTint      = Color.FromArgb(26, 217, 161, 38);   // 10%
    public static readonly Color Danger           = Color.FromArgb(217, 75, 75);        // #D94B4B
    public static readonly Color DangerTint       = Color.FromArgb(26, 217, 75, 75);    // 10%
    public static readonly Color DangerHoverTint  = Color.FromArgb(46, 217, 75, 75);    // 18%
    public static readonly Color DangerBorderTint = Color.FromArgb(90, 217, 75, 75);    // 35%

    // ---- 2. Geometry, Spacing Grid (4px/8px), & Elevation ----
    public const float RadiusCard    = 6f;  // Cards, modals, panels
    public const float RadiusControl = 4f;  // Buttons, inputs, dropdowns, toggles
    public const float RadiusBadge   = 2f;  // Tags, badges, micro-indicators

    public const int Space1 = 4;
    public const int Space2 = 8;
    public const int Space3 = 12;
    public const int Space4 = 16;
    public const int Space5 = 20;
    public const int Space6 = 24;

    // Floating overlays only (modals, popovers, dropdowns) — zero shadows on cards/buttons
    public static readonly Color OverlayShadow = Color.FromArgb(140, 0, 0, 0);

    // ---- 3. Mechanical Motion (150ms cubic-bezier(0.2, 0, 0, 1)) ----
    public const int TransitionMs = 150;

    /// <summary>Evaluates cubic-bezier(0.2, 0, 0, 1) for crisp mechanical UI transitions.</summary>
    public static float EaseMechanical(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        if (t <= 0f) return 0f;
        if (t >= 1f) return 1f;
        // Solve x(u) = 3(1-u)^2*u*0.2 + 3(1-u)*u^2*0 + u^3 = t via Newton-Raphson (4 iterations -> <1e-5 error)
        float u = t;
        for (int i = 0; i < 4; i++)
        {
            float inv = 1f - u;
            float x = 0.6f * inv * inv * u + u * u * u;
            float dx = 0.6f * inv * (inv - 2f * u) + 3f * u * u;
            if (MathF.Abs(dx) < 1e-5f) break;
            u = Math.Clamp(u - (x - t) / dx, 0f, 1f);
        }
        // y(u) = 3(1-u)^2*u*0 + 3(1-u)*u^2*1 + u^3 = u^2 * (3 - 2u)
        return u * u * (3f - 2f * u);
    }

    public static Color LerpColor(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            (int)MathF.Round(a.A + (b.A - a.A) * t),
            (int)MathF.Round(a.R + (b.R - a.R) * t),
            (int)MathF.Round(a.G + (b.G - a.G) * t),
            (int)MathF.Round(a.B + (b.B - a.B) * t));
    }

    // ---- 4. Typography (Instrument Sans + JetBrains Mono with native Windows fallbacks) ----
    public static readonly string UiFontFamily       = ResolveFontFamily("Instrument Sans", "Inter", "Segoe UI Variable Text", "Segoe UI");
    public static readonly string UiDisplayFamily    = ResolveFontFamily("Instrument Sans SemiBold", "Inter SemiBold", "Segoe UI Semibold", "Instrument Sans", "Segoe UI");
    public static readonly string UiMediumFamily     = ResolveFontFamily("Instrument Sans Medium", "Inter Medium", "Segoe UI Semibold", "Instrument Sans", "Segoe UI");
    public static readonly string MonoFontFamily     = ResolveFontFamily("JetBrains Mono", "Cascadia Mono", "Consolas");

    public const float TrackingDisplay = -0.025f;
    public const float TrackingSection = -0.015f;
    public const float TrackingMicro   =  0.080f;

    // 600 weight (Semibold) for Display/Title — avoids 800/900 extra-bold; Regular on SemiBold family = true 600
    private static FontStyle SemiBoldStyle(string resolvedFamily) =>
        resolvedFamily.Contains("Semibold", StringComparison.OrdinalIgnoreCase)
            ? FontStyle.Regular
            : FontStyle.Bold;

    private static FontStyle MediumStyle(string resolvedFamily) =>
        resolvedFamily.Contains("Medium", StringComparison.OrdinalIgnoreCase) ||
        resolvedFamily.Contains("Semibold", StringComparison.OrdinalIgnoreCase)
            ? FontStyle.Regular
            : FontStyle.Bold;

    public static readonly Font FontBrand   = new(UiDisplayFamily, 15f, SemiBoldStyle(UiDisplayFamily), GraphicsUnit.Pixel);
    public static readonly Font FontTitle   = new(UiDisplayFamily, 18f, SemiBoldStyle(UiDisplayFamily), GraphicsUnit.Pixel);
    public static readonly Font FontSection = new(UiMediumFamily, 13.5f, MediumStyle(UiMediumFamily), GraphicsUnit.Pixel);
    public static readonly Font FontBody    = new(UiFontFamily, 14f, FontStyle.Regular, GraphicsUnit.Pixel);
    public static readonly Font FontSmall   = new(UiFontFamily, 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    public static readonly Font FontMono    = new(MonoFontFamily, 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    public static readonly Font FontMicro   = new(MonoFontFamily, 11f, FontStyle.Regular, GraphicsUnit.Pixel);

    // ---- Backward-Compatible Aliases (keeps all existing views compiling during Phase 1 -> Phase 2) ----
    public static readonly Color BgWindow   = Canvas;
    public static readonly Color BgSidebar  = Surface1;
    public static readonly Color BgCard     = Surface1;
    public static readonly Color BgCardTop  = Surface1;
    public static readonly Color BgInput    = Surface2;
    public static readonly Color BgHover    = Surface2;
    public static readonly Color Border     = BorderDefaultOpaque;
    public static readonly Color BorderLit  = BorderHoverOpaque;
    public static readonly Color Divider    = BorderDefaultOpaque;
    public static readonly Color TextMain   = TextPrimary;
    public static readonly Color TextMuted  = TextSecondary;
    public static readonly Color Brand600   = AccentHover;
    public static readonly Color Brand500   = Accent;
    public static readonly Color Brand400   = Accent;
    public static readonly Color Brand300   = TextPrimary;

    private static string ResolveFontFamily(params string[] candidates)
    {
        try
        {
            using var installed = new InstalledFontCollection();
            foreach (string candidate in candidates)
            {
                foreach (var fam in installed.Families)
                {
                    if (string.Equals(fam.Name, candidate, StringComparison.OrdinalIgnoreCase))
                        return fam.Name;
                }
            }
        }
        catch { }
        return candidates[^1];
    }

    /// <summary>
    /// Draws a single-line string with exact em-based tracking (e.g. -0.025em for titles, +0.08em for uppercase micro-labels).
    /// </summary>
    public static void DrawTrackedString(Graphics g, string text, Font font, Brush brush, float x, float y, float trackingEm)
    {
        if (string.IsNullOrEmpty(text)) return;
        float extraPx = font.Size * trackingEm;
        using var fmt = StringFormat.GenericTypographic;
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        float cx = x;
        for (int i = 0; i < text.Length; i++)
        {
            string ch = text.Substring(i, 1);
            g.DrawString(ch, font, brush, cx, y, fmt);
            cx += g.MeasureString(ch, font, PointF.Empty, fmt).Width + extraPx;
        }
    }

    public static float MeasureTrackedWidth(Graphics g, string text, Font font, float trackingEm)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        float extraPx = font.Size * trackingEm;
        using var fmt = StringFormat.GenericTypographic;
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        float w = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            w += g.MeasureString(text.Substring(i, 1), font, PointF.Empty, fmt).Width;
            if (i < text.Length - 1) w += extraPx;
        }
        return w;
    }

    public static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float radius = MathF.Min(rad, MathF.Min(r.Width * 0.5f, r.Height * 0.5f));
        if (radius < 0.8f) { p.AddRectangle(r); return p; }
        float d = radius * 2f;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void SetupGfx(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.CompositingQuality = CompositingQuality.HighQuality;
    }

    public static string SanitizeHex(string? val, string fallback = "B4F030")
    {
        if (string.IsNullOrWhiteSpace(val)) return fallback;
        var s = val.Trim().TrimStart('#').ToUpperInvariant();
        if (s.StartsWith("0X")) s = s[2..];
        if (s.Length != 6) return fallback;
        foreach (char c in s)
            if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'))) return fallback;
        return s;
    }

    public static Color FromHex(string hex, int alpha = 255)
    {
        int rgb = Convert.ToInt32(SanitizeHex(hex), 16);
        return Color.FromArgb(Math.Clamp(alpha, 0, 255), (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }

    public static string ToHex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";
}

/// <summary>
/// Custom dark green-and-black scrollable container with a thin rounded pill scrollbar (zero white Win32 scrollbars!).
/// </summary>
public sealed class WonderScrollPanel : Panel
{
    private sealed class BufferedInnerPanel : Panel
    {
        public BufferedInnerPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    private const int WM_SETREDRAW = 0x000B;

    private readonly BufferedInnerPanel _inner;
    private int _scrollY;
    private int _contentH;
    private bool _draggingThumb;
    private int _dragStartY;
    private int _dragStartScroll;
    private bool _hoverTrack;
    private const int BarWidth = 10;

    public WonderScrollPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = WonderTheme.BgWindow;
        DoubleBuffered = true;
        _inner = new BufferedInnerPanel
        {
            BackColor = WonderTheme.BgWindow,
            Location = new Point(0, 0),
            AutoSize = false
        };
        Controls.Add(_inner);
        MouseWheel += OnWheel;
        _inner.MouseWheel += OnWheel;
    }

    public void SetContent(IEnumerable<Control> cards, int gap = 12, bool preserveScroll = false)
    {
        int prevScroll = _scrollY;
        bool lockDraw = IsHandleCreated && Visible;
        if (lockDraw) SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);

        _inner.SuspendLayout();
        try
        {
            while (_inner.Controls.Count > 0)
            {
                var old = _inner.Controls[0];
                _inner.Controls.RemoveAt(0);
                old.Dispose();
            }

            int y = 0;
            int maxW = 0;
            foreach (var c in cards)
            {
                c.Location = new Point(0, y);
                AttachWheelRecursive(c);
                _inner.Controls.Add(c);
                y += c.Height + gap;
                if (c.Width > maxW) maxW = c.Width;
            }
            _contentH = Math.Max(0, y + 6);
            _contentW = maxW;
            _inner.Size = new Size(Math.Max(maxW, 1), _contentH);
            _scrollY = preserveScroll ? Math.Clamp(prevScroll, 0, MaxScroll) : 0;
            CenterInner();
            _inner.Top = -_scrollY;
        }
        finally
        {
            _inner.ResumeLayout(performLayout: true);
            if (lockDraw)
            {
                SendMessage(Handle, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
                Invalidate(true);
                Update();
            }
            else
            {
                Invalidate();
            }
        }
    }

    private int _contentW;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int ScrollY
    {
        get => _scrollY;
        set
        {
            _scrollY = Math.Clamp(value, 0, MaxScroll);
            _inner.Top = -_scrollY;
            Invalidate();
        }
    }

    private void CenterInner()
    {
        int availW = Math.Max(0, ClientSize.Width - BarWidth - 6);
        _inner.Left = Math.Max(0, (availW - _contentW) / 2);
    }

    private void AttachWheelRecursive(Control c)
    {
        c.MouseWheel += OnWheel;
        foreach (Control child in c.Controls)
            AttachWheelRecursive(child);
    }

    private int MaxScroll => Math.Max(0, _contentH - ClientSize.Height);

    private void OnWheel(object? sender, MouseEventArgs e)
    {
        if (MaxScroll <= 0) return;
        _scrollY = Math.Clamp(_scrollY - e.Delta / 2, 0, MaxScroll);
        _inner.Top = -_scrollY;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _scrollY = Math.Clamp(_scrollY, 0, MaxScroll);
        CenterInner();
        _inner.Top = -_scrollY;
        Invalidate();
    }

    private RectangleF GetThumbRect()
    {
        int maxS = MaxScroll;
        if (maxS <= 0 || _contentH <= 0) return RectangleF.Empty;
        float trackH = ClientSize.Height - 12f;
        float thumbH = Math.Clamp(trackH * ((float)ClientSize.Height / _contentH), 32f, trackH);
        float ratio = (float)_scrollY / maxS;
        float thumbY = 6f + ratio * (trackH - thumbH);
        return new RectangleF(ClientSize.Width - BarWidth + 2, thumbY, 6, thumbH);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.X >= ClientSize.Width - BarWidth - 4 && MaxScroll > 0)
        {
            _draggingThumb = true;
            _dragStartY = e.Y;
            _dragStartScroll = _scrollY;
            Capture = true;
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool over = e.X >= ClientSize.Width - BarWidth - 4;
        if (over != _hoverTrack) { _hoverTrack = over; Invalidate(); }

        if (_draggingThumb && MaxScroll > 0)
        {
            var thumb = GetThumbRect();
            float usable = MathF.Max(1f, ClientSize.Height - 12f - thumb.Height);
            int delta = (int)((e.Y - _dragStartY) / usable * MaxScroll);
            _scrollY = Math.Clamp(_dragStartScroll + delta, 0, MaxScroll);
            _inner.Top = -_scrollY;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_draggingThumb) { _draggingThumb = false; Capture = false; Invalidate(); }
        base.OnMouseUp(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoverTrack) { _hoverTrack = false; Invalidate(); }
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (MaxScroll <= 0) return;
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        var trackR = new RectangleF(ClientSize.Width - BarWidth + 3, 6, 4, ClientSize.Height - 12);
        using var tp = WonderTheme.RoundRect(trackR, WonderTheme.RadiusBadge);
        using var tb = new SolidBrush(WonderTheme.Surface1);
        g.FillPath(tb, tp);

        var thumbR = GetThumbRect();
        if (!thumbR.IsEmpty)
        {
            var crispThumb = new RectangleF(ClientSize.Width - BarWidth + 3, thumbR.Y, 4, thumbR.Height);
            using var hp = WonderTheme.RoundRect(crispThumb, WonderTheme.RadiusBadge);
            using var hb = new SolidBrush(_draggingThumb ? WonderTheme.Accent : (_hoverTrack ? WonderTheme.TextMetadata : WonderTheme.BorderHoverOpaque));
            g.FillPath(hb, hp);
        }
    }
}



public sealed class WonderCard : Panel
{
    public string Header { get; }

    public WonderCard(string header, int width, int height)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Header = header;
        Size = new Size(width, height);
        BackColor = WonderTheme.Canvas;
        DoubleBuffered = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = WonderTheme.RoundRect(rect, WonderTheme.RadiusCard);

        // Flat matte Surface1 fill — zero gradients, zero glass sheen, zero glow
        using (var fill = new SolidBrush(WonderTheme.Surface1))
            g.FillPath(fill, path);

        using (var border = new Pen(WonderTheme.BorderDefault, 1f))
            g.DrawPath(border, path);

        if (!string.IsNullOrEmpty(Header))
        {
            using var tb = new SolidBrush(WonderTheme.TextPrimary);
            WonderTheme.DrawTrackedString(g, Header, WonderTheme.FontSection, tb, 16f, 12f, WonderTheme.TrackingSection);

            using var div = new Pen(WonderTheme.BorderDefault, 1f);
            g.DrawLine(div, 1f, 38f, Width - 2f, 38f);
        }
    }
}



public sealed class WonderNavButton : Control
{
    private bool _active, _hover;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Active { get => _active; set { if (_active != value) { _active = value; Invalidate(); } } }

    public WonderNavButton(string text, int width = 160, int height = 36)
    {
        Text = text;
        Size = new Size(width, height);
        BackColor = WonderTheme.Surface1;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);

        if (_active)
        {
            using var bg = new SolidBrush(WonderTheme.AccentTint);
            using var bd = new Pen(WonderTheme.AccentBorderTint, 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);

            // Crisp 2px solid Signal Lime active rail (zero glow)
            var bar = new RectangleF(1f, 7f, 2.5f, Height - 14f);
            using var barP = WonderTheme.RoundRect(bar, 1f);
            using var barBr = new SolidBrush(WonderTheme.Accent);
            g.FillPath(barBr, barP);
        }
        else if (_hover)
        {
            using var bg = new SolidBrush(WonderTheme.Surface2);
            using var bd = new Pen(WonderTheme.BorderHover, 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);
        }

        using var tb = new SolidBrush(_active ? WonderTheme.TextPrimary : (_hover ? WonderTheme.TextPrimary : WonderTheme.TextSecondary));
        using var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(Text, _active ? WonderTheme.FontSection : WonderTheme.FontBody, tb, new RectangleF(12, 0, Width - 16, Height), fmt);
    }
}

public sealed class WonderToggle : Control
{
    private bool _checked, _hover;
    private float _anim;
    private long _animStartMs;
    private float _animFrom;
    private System.Windows.Forms.Timer? _animTimer;
    public event Action<bool>? Toggled;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked != value)
            {
                _checked = value;
                StartAnim();
            }
        }
    }

    public WonderToggle(string label, bool initial, int width = 200)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Text = label;
        _checked = initial;
        _anim = initial ? 1f : 0f;
        Size = new Size(width, 28);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    private void StartAnim()
    {
        _animFrom = _anim;
        _animStartMs = Environment.TickCount64;
        _animTimer ??= CreateAnimTimer();
        _animTimer.Start();
        Invalidate();
    }

    private System.Windows.Forms.Timer CreateAnimTimer()
    {
        var t = new System.Windows.Forms.Timer { Interval = 16 };
        t.Tick += (_, _) =>
        {
            float target = _checked ? 1f : 0f;
            float elapsed = (Environment.TickCount64 - _animStartMs) / (float)WonderTheme.TransitionMs;
            if (elapsed >= 1f)
            {
                _anim = target;
                t.Stop();
            }
            else
            {
                float eased = WonderTheme.EaseMechanical(elapsed);
                _anim = _animFrom + (target - _animFrom) * eased;
            }
            Invalidate();
        };
        return t;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer?.Stop();
            _animTimer?.Dispose();
            _animTimer = null;
        }
        base.Dispose(disposing);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnClick(EventArgs e) { _checked = !_checked; StartAnim(); Toggled?.Invoke(_checked); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        // Tight mechanical 4px-radius switch — zero pill rounding, zero glow, zero gradient
        const float trackW = 38f, trackH = 20f;
        float py = (Height - trackH) * 0.5f;
        var trackRect = new RectangleF(1f, py, trackW, trackH);
        using var trackPath = WonderTheme.RoundRect(trackRect, WonderTheme.RadiusControl);

        Color trackFill = WonderTheme.LerpColor(WonderTheme.Surface2, WonderTheme.Accent, _anim);
        Color trackBorder = _anim > 0.5f
            ? WonderTheme.Accent
            : (_hover ? WonderTheme.BorderHover : WonderTheme.BorderDefault);

        using (var bg = new SolidBrush(trackFill))
            g.FillPath(bg, trackPath);
        using (var bd = new Pen(trackBorder, 1f))
            g.DrawPath(bd, trackPath);

        // Crisp 2px-radius rectangular thumb: TextSecondary off -> TextOnAccent (#0C0D0C) on
        const float thumbSize = 14f;
        float minX = trackRect.X + 3f;
        float maxX = trackRect.Right - thumbSize - 3f;
        float tx = minX + (maxX - minX) * _anim;

        var thumbRect = new RectangleF(tx, py + 3f, thumbSize, thumbSize);
        using var thumbPath = WonderTheme.RoundRect(thumbRect, WonderTheme.RadiusBadge);
        Color thumbColor = WonderTheme.LerpColor(_hover ? WonderTheme.TextPrimary : WonderTheme.TextSecondary, WonderTheme.TextOnAccent, _anim);
        using var thumb = new SolidBrush(thumbColor);
        g.FillPath(thumb, thumbPath);

        if (!string.IsNullOrEmpty(Text))
        {
            using var tb = new SolidBrush(_checked || _hover ? WonderTheme.TextPrimary : WonderTheme.TextSecondary);
            using var fmt = new StringFormat { LineAlignment = StringAlignment.Center };
            g.DrawString(Text, WonderTheme.FontBody, tb, new RectangleF(trackW + 10, 0, Width - trackW - 10, Height), fmt);
        }
    }
}



public sealed class WonderSlider : Control
{
    private readonly float _min, _max;
    private float _val;
    private bool _dragging, _hover;
    private readonly string _suffix;
    private readonly int _decimals;
    public event Action<float>? ValueChanged;
    public event Action<float>? ValueCommitted;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float Value { get => _val; set { _val = Math.Clamp(value, _min, _max); Invalidate(); } }

    public WonderSlider(string label, float min, float max, float initial, string suffix = "", int decimals = 0, int width = 240)
    {
        Text = label;
        _min = min; _max = max; _val = Math.Clamp(initial, min, max);
        _suffix = suffix; _decimals = decimals;
        Size = new Size(width, 42);
        BackColor = WonderTheme.Surface1;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _dragging = true; UpdateFromX(e.X); } }
    protected override void OnMouseMove(MouseEventArgs e) { if (_dragging) UpdateFromX(e.X); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            Invalidate();
            ValueCommitted?.Invoke(_val);
        }
    }

    private void UpdateFromX(int mx)
    {
        const float pad = 6f;
        float t = Math.Clamp((mx - pad) / MathF.Max(1f, Width - pad * 2f), 0f, 1f);
        float raw = _min + t * (_max - _min);
        float snapped = _decimals == 0 ? MathF.Round(raw) : MathF.Round(raw, _decimals);
        if (MathF.Abs(snapped - _val) > 0.0001f)
        {
            _val = snapped;
            Invalidate();
            ValueChanged?.Invoke(_val);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        using var lblBrush = new SolidBrush(_hover || _dragging ? WonderTheme.TextPrimary : WonderTheme.TextSecondary);
        g.DrawString(Text, WonderTheme.FontSmall, lblBrush, 1, 1);

        string valStr = (_decimals == 0 ? ((int)MathF.Round(_val)).ToString() : _val.ToString($"F{_decimals}")) + _suffix;
        using var valBrush = new SolidBrush(_dragging ? WonderTheme.Accent : WonderTheme.TextPrimary);
        using var rFmt = new StringFormat { Alignment = StringAlignment.Far };
        g.DrawString(valStr, WonderTheme.FontMicro, valBrush, new RectangleF(0, 2, Width - 1, 18), rFmt);

        // Flat precision 2px track + crisp rectangular 2px-radius thumb (zero glow, zero gradient)
        const float pad = 6f, trackH = 3f, trackY = 28f;
        float trackW = Width - pad * 2f;
        float t = (_max > _min) ? (_val - _min) / (_max - _min) : 0f;

        using var bgPath = WonderTheme.RoundRect(new RectangleF(pad, trackY, trackW, trackH), 1.5f);
        using var bgBr = new SolidBrush(WonderTheme.Surface2);
        g.FillPath(bgBr, bgPath);

        float fillW = MathF.Max(0f, trackW * t);
        if (fillW > 1f)
        {
            using var fgPath = WonderTheme.RoundRect(new RectangleF(pad, trackY, fillW, trackH), 1.5f);
            using var fgBr = new SolidBrush(WonderTheme.Accent);
            g.FillPath(fgBr, fgPath);
        }

        float cx = pad + trackW * t;
        float cy = trackY + trackH * 0.5f;
        var thumbR = new RectangleF(cx - 4f, cy - 7f, 8f, 14f);
        using var thumbP = WonderTheme.RoundRect(thumbR, WonderTheme.RadiusBadge);
        using var thumbBr = new SolidBrush(_dragging || _hover ? WonderTheme.Accent : WonderTheme.TextPrimary);
        using var thumbRim = new Pen(WonderTheme.Canvas, 1f);
        g.FillPath(thumbBr, thumbP);
        g.DrawPath(thumbRim, thumbP);
    }
}

public sealed class WonderPillSelector : Control
{
    private readonly string[] _options;
    private int _selectedIndex;
    private int _hoverIndex = -1;
    public event Action<string>? SelectionChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedValue
    {
        get => _options[_selectedIndex];
        set
        {
            int idx = Array.FindIndex(_options, o => o.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0 && idx != _selectedIndex) { _selectedIndex = idx; Invalidate(); }
        }
    }

    public WonderPillSelector(string[] options, string initial, int width, int height = 32)
    {
        _options = options;
        _selectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Equals(initial, StringComparison.OrdinalIgnoreCase)));
        Size = new Size(width, height);
        BackColor = WonderTheme.Surface1;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int idx = Math.Clamp((int)(e.X / ((float)Width / _options.Length)), 0, _options.Length - 1);
        if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hoverIndex = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int idx = Math.Clamp((int)(e.X / ((float)Width / _options.Length)), 0, _options.Length - 1);
        if (idx != _selectedIndex)
        {
            _selectedIndex = idx;
            Invalidate();
            SelectionChanged?.Invoke(_options[_selectedIndex]);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        // Segmented 4px control bar — zero pill rounding, zero gradient, strict dark text on lime
        using var bgPath = WonderTheme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), WonderTheme.RadiusControl);
        using var bgBr = new SolidBrush(WonderTheme.Surface2);
        using var bdPen = new Pen(WonderTheme.BorderDefault, 1f);
        g.FillPath(bgBr, bgPath);
        g.DrawPath(bdPen, bgPath);

        float segW = (Width - 6f) / _options.Length;
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        for (int i = 0; i < _options.Length; i++)
        {
            var r = new RectangleF(3f + i * segW, 3f, segW, Height - 6f);
            if (i == _selectedIndex)
            {
                using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusBadge);
                using var fill = new SolidBrush(WonderTheme.Accent);
                g.FillPath(fill, p);
            }
            else if (i == _hoverIndex)
            {
                using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusBadge);
                using var hv = new SolidBrush(WonderTheme.Surface1);
                using var hbd = new Pen(WonderTheme.BorderHover, 1f);
                g.FillPath(hv, p);
                g.DrawPath(hbd, p);
            }
            using var tb = new SolidBrush(i == _selectedIndex ? WonderTheme.TextOnAccent : (i == _hoverIndex ? WonderTheme.TextPrimary : WonderTheme.TextSecondary));
            g.DrawString(_options[i], i == _selectedIndex ? WonderTheme.FontSection : WonderTheme.FontSmall, tb, r, fmt);
        }
    }
}



public sealed class WonderColorChip : Control
{
    private string _hex;
    private bool _hover;
    public event Action<string>? ColorPicked;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Hex { get => _hex; set { _hex = WonderTheme.SanitizeHex(value); Invalidate(); } }

    public WonderColorChip(string label, string initialHex, int width = 170)
    {
        Text = label;
        _hex = WonderTheme.SanitizeHex(initialHex);
        Size = new Size(width, 34);
        BackColor = WonderTheme.Surface1;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }

    protected override void OnClick(EventArgs e)
    {
        using var dlg = new ColorDialog { FullOpen = true, Color = WonderTheme.FromHex(_hex) };
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _hex = WonderTheme.ToHex(dlg.Color);
            Invalidate();
            ColorPicked?.Invoke(_hex);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);
        using var bg = new SolidBrush(WonderTheme.Surface2);
        using var bd = new Pen(_hover ? WonderTheme.BorderHover : WonderTheme.BorderDefault, 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        var sw = new RectangleF(8, 8, 18, 18);
        using var swP = WonderTheme.RoundRect(sw, WonderTheme.RadiusBadge);
        using var swB = new SolidBrush(WonderTheme.FromHex(_hex));
        g.FillPath(swB, swP);
        using var swRim = new Pen(WonderTheme.BorderHover, 1f);
        g.DrawPath(swRim, swP);

        using var mb = new SolidBrush(_hover ? WonderTheme.TextPrimary : WonderTheme.TextSecondary);
        using var tb = new SolidBrush(WonderTheme.TextPrimary);
        using var fmt = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(Text, WonderTheme.FontSmall, mb, new RectangleF(34, 0, Width - 96, Height), fmt);
        using var rFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        g.DrawString("#" + _hex, WonderTheme.FontMicro, tb, new RectangleF(34, 0, Width - 42, Height), rFmt);
    }
}

public sealed class WonderButton : Control
{
    private readonly bool _primary, _danger;
    private bool _hover, _pressed;

    public WonderButton(string text, int width, int height = 34, bool primary = false, bool danger = false)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Text = text;
        _primary = primary;
        _danger = danger;
        Size = new Size(width, height);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);

        if (!Enabled)
        {
            using var b = new SolidBrush(WonderTheme.Surface2);
            using var bd = new Pen(WonderTheme.BorderDefault, 1f);
            g.FillPath(b, p);
            g.DrawPath(bd, p);
        }
        else if (_primary)
        {
            // Flat Signal Lime CTA with #0C0D0C text — zero gradient, zero glow, zero shadow
            Color bgCol = _pressed ? WonderTheme.AccentHover : (_hover ? WonderTheme.AccentHover : WonderTheme.Accent);
            using var b = new SolidBrush(bgCol);
            g.FillPath(b, p);
        }
        else if (_danger)
        {
            Color bgCol = _pressed ? WonderTheme.DangerHoverTint : (_hover ? WonderTheme.DangerHoverTint : WonderTheme.DangerTint);
            using var b = new SolidBrush(bgCol);
            using var bd = new Pen(_hover ? WonderTheme.Danger : WonderTheme.DangerBorderTint, 1f);
            g.FillPath(b, p);
            g.DrawPath(bd, p);
        }
        else
        {
            Color bgCol = _pressed ? WonderTheme.Surface1 : WonderTheme.Surface2;
            using var b = new SolidBrush(bgCol);
            using var bd = new Pen(_hover ? WonderTheme.BorderHover : WonderTheme.BorderDefault, 1f);
            g.FillPath(b, p);
            g.DrawPath(bd, p);
        }

        Color fg = !Enabled
            ? WonderTheme.TextMetadata
            : (_primary ? WonderTheme.TextOnAccent : (_danger ? WonderTheme.Danger : WonderTheme.TextPrimary));
        using var tb = new SolidBrush(fg);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(Text, WonderTheme.FontSection, tb, r, fmt);
    }
}

/// <summary>
/// Dark green-and-black numeric pixel stepper: [ Label   -  616 px  + ]
/// Supports clicking -/+ buttons, mouse wheel, or typing directly.
/// </summary>
public sealed class WonderPixelInput : Control
{
    private readonly int _min, _max, _step;
    private int _val;
    private readonly TextBox _edit;
    private int _hoverBtn; // 1 = minus, 2 = plus
    private int _heldDir;  // -1 = minus, +1 = plus, 0 = none
    private long _holdStartTick;
    private readonly System.Windows.Forms.Timer _repeatTimer;
    public event Action<int>? ValueChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _val;
        set
        {
            int clamped = Math.Clamp(value, _min, _max);
            if (_val != clamped)
            {
                _val = clamped;
                if (_edit.Text != _val.ToString()) _edit.Text = _val.ToString();
                Invalidate();
            }
        }
    }

    public WonderPixelInput(string label, int min, int max, int initial, int step = 10, int width = 178)
    {
        Text = label;
        _min = min; _max = max; _step = step;
        _val = Math.Clamp(initial, min, max);
        Size = new Size(width, 34);
        BackColor = WonderTheme.BgCard;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

        _edit = new TextBox
        {
            Text = _val.ToString(),
            BorderStyle = BorderStyle.None,
            BackColor = WonderTheme.BgInput,
            ForeColor = WonderTheme.TextMain,
            Font = WonderTheme.FontMono,
            TextAlign = HorizontalAlignment.Center,
            Location = new Point(width - 96, 10),
            Size = new Size(52, 16)
        };
        _edit.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { CommitEdit(); e.SuppressKeyPress = true; }
        };
        _edit.LostFocus += (_, _) => CommitEdit();
        Controls.Add(_edit);

        _repeatTimer = new System.Windows.Forms.Timer { Interval = 300 };
        _repeatTimer.Tick += (_, _) =>
        {
            if (_heldDir == 0) { _repeatTimer.Stop(); return; }
            _repeatTimer.Interval = 42;
            long heldMs = Environment.TickCount64 - _holdStartTick;
            int mult = heldMs > 1600 ? 3 : (heldMs > 850 ? 2 : 1);
            SetAndNotify(_val + _heldDir * _step * mult);
        };
    }

    private void CommitEdit()
    {
        if (int.TryParse(_edit.Text.Trim(), out int parsed))
            SetAndNotify(parsed);
        else
            _edit.Text = _val.ToString();
    }

    private void SetAndNotify(int v)
    {
        int clamped = Math.Clamp(v, _min, _max);
        _val = clamped;
        if (_edit.Text != _val.ToString()) _edit.Text = _val.ToString();
        Invalidate();
        ValueChanged?.Invoke(_val);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        // Do not change X/Y via scroll wheel; forward to parent scroll container instead.
        base.OnMouseWheel(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int b = 0;
        if (e.X >= Width - 124 && e.X <= Width - 100) b = 1;
        else if (e.X >= Width - 38 && e.X <= Width - 8) b = 2;
        if (b != _hoverBtn) { _hoverBtn = b; Cursor = b > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    private void StopRepeat()
    {
        _heldDir = 0;
        _repeatTimer.Stop();
        _repeatTimer.Interval = 300;
        if (Capture) Capture = false;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        int dir = 0;
        if (e.X >= Width - 124 && e.X <= Width - 100) dir = -1;
        else if (e.X >= Width - 38 && e.X <= Width - 8) dir = 1;
        if (dir != 0)
        {
            _heldDir = dir;
            _holdStartTick = Environment.TickCount64;
            Capture = true;
            SetAndNotify(_val + dir * _step);
            _repeatTimer.Interval = 300;
            _repeatTimer.Start();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        StopRepeat();
        base.OnMouseUp(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_heldDir == 0)
        {
            _hoverBtn = 0;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _repeatTimer.Stop();
            _repeatTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);
        using var bg = new SolidBrush(WonderTheme.Surface2);
        using var bd = new Pen(_hoverBtn > 0 || _edit.Focused ? WonderTheme.BorderHover : WonderTheme.BorderDefault, 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        using var mb = new SolidBrush(WonderTheme.TextSecondary);
        using var fmtL = new StringFormat { LineAlignment = StringAlignment.Center };
        using var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(Text, WonderTheme.FontSmall, mb, new RectangleF(10, 0, Width - 134, Height), fmtL);

        DrawStepBtn(g, new RectangleF(Width - 124, 5, 24, 24), "−", _hoverBtn == 1, fmtC);
        DrawStepBtn(g, new RectangleF(Width - 34, 5, 26, 24), "+", _hoverBtn == 2, fmtC);
    }

    private static void DrawStepBtn(Graphics g, RectangleF r, string sym, bool hover, StringFormat fmt)
    {
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusBadge);
        using var bg = new SolidBrush(hover ? WonderTheme.AccentTint : WonderTheme.Surface1);
        using var bd = new Pen(hover ? WonderTheme.AccentBorderTint : WonderTheme.BorderDefault, 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);
        using var tb = new SolidBrush(hover ? WonderTheme.Accent : WonderTheme.TextPrimary);
        g.DrawString(sym, WonderTheme.FontSection, tb, r, fmt);
    }
}

/// <summary>
/// Precision Matte sparkline telemetry graph (RAM, CPU, GPU) — flat tint fill, hairline grid, tabular micro readout.
/// </summary>
public sealed class WonderSparkGraph : Control
{
    private readonly float[] _samples;
    private int _count;
    private readonly float _maxVal;
    private string _readout = "--";

    public WonderSparkGraph(string title, float maxVal, int width, int height = 104, int capacity = 50)
    {
        Text = title;
        _maxVal = MathF.Max(1f, maxVal);
        _samples = new float[capacity];
        Size = new Size(width, height);
        BackColor = WonderTheme.Surface1;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    public void PushSample(float value, string readoutText)
    {
        if (_count < _samples.Length)
        {
            _samples[_count++] = MathF.Max(0f, value);
        }
        else
        {
            Array.Copy(_samples, 1, _samples, 0, _samples.Length - 1);
            _samples[^1] = MathF.Max(0f, value);
        }
        _readout = readoutText;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var op = WonderTheme.RoundRect(outer, WonderTheme.RadiusCard);
        using var obg = new SolidBrush(WonderTheme.Canvas);
        using var obd = new Pen(WonderTheme.BorderDefault, 1f);
        g.FillPath(obg, op);
        g.DrawPath(obd, op);

        using var lblBr = new SolidBrush(WonderTheme.TextSecondary);
        WonderTheme.DrawTrackedString(g, Text.ToUpperInvariant(), WonderTheme.FontMicro, lblBr, 12f, 9f, WonderTheme.TrackingMicro);

        using var valBr = new SolidBrush(WonderTheme.Accent);
        using var rFmt = new StringFormat { Alignment = StringAlignment.Far };
        g.DrawString(_readout, WonderTheme.FontMicro, valBr, new RectangleF(0, 9, Width - 12, 18), rFmt);

        var plot = new RectangleF(10, 30, Width - 20, Height - 40);
        using var gridPen = new Pen(WonderTheme.BorderDefault, 1f);
        g.DrawLine(gridPen, plot.Left, plot.Top + plot.Height * 0.5f, plot.Right, plot.Top + plot.Height * 0.5f);
        g.DrawLine(gridPen, plot.Left, plot.Bottom, plot.Right, plot.Bottom);

        if (_count < 2) return;

        float dynMax = _maxVal;
        for (int i = 0; i < _count; i++)
            if (_samples[i] > dynMax) dynMax = _samples[i] * 1.15f;

        var pts = new PointF[_count];
        float stepX = plot.Width / (_samples.Length - 1);
        int startXOffset = _samples.Length - _count;
        for (int i = 0; i < _count; i++)
        {
            float t = Math.Clamp(_samples[i] / dynMax, 0f, 1f);
            pts[i] = new PointF(plot.Left + (startXOffset + i) * stepX, plot.Bottom - t * plot.Height);
        }

        using var area = new GraphicsPath();
        area.AddLine(pts[0].X, plot.Bottom, pts[0].X, pts[0].Y);
        area.AddLines(pts);
        area.AddLine(pts[^1].X, pts[^1].Y, pts[^1].X, plot.Bottom);
        area.CloseFigure();

        // Flat subtle AccentTint fill — zero gradients
        using var fill = new SolidBrush(WonderTheme.AccentTint);
        g.FillPath(fill, area);

        using var linePen = new Pen(WonderTheme.Accent, 1.5f) { LineJoin = LineJoin.Round };
        g.DrawLines(linePen, pts);
    }
}

/// <summary>
/// Precision Matte custom-painted dropdown (4px control radius, 6px floating popup surface).
/// </summary>
public sealed class WonderDropdown : Control
{
    private string[] _items;
    private int _selectedIndex;
    private bool _hover;
    private Form? _popup;
    private long _lastPopupClosedTick;
    public event Action<string>? SelectionChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedItem
    {
        get => (_selectedIndex >= 0 && _selectedIndex < _items.Length) ? _items[_selectedIndex] : "";
        set
        {
            int idx = Array.FindIndex(_items, x => x.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) { _selectedIndex = idx; Invalidate(); }
        }
    }

    public WonderDropdown(string[] items, string initial, int width, int height = 34)
    {
        _items = items;
        _selectedIndex = Math.Max(0, Array.FindIndex(items, x => x.Equals(initial, StringComparison.OrdinalIgnoreCase)));
        Size = new Size(width, height);
        BackColor = WonderTheme.Surface1;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    public void SetItems(string[] items, string selected)
    {
        _items = items;
        _selectedIndex = Math.Max(0, Array.FindIndex(items, x => x.Equals(selected, StringComparison.OrdinalIgnoreCase)));
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }

    protected override void OnClick(EventArgs e)
    {
        if (_popup != null && !_popup.IsDisposed) { _popup.Close(); return; }
        if ((Environment.TickCount64 - _lastPopupClosedTick) < 280)
        {
            _lastPopupClosedTick = 0;
            return;
        }
        ShowPopup();
    }

    private void ShowPopup()
    {
        if (_items.Length == 0) return;
        const int rowH = 30;
        int visibleRows = Math.Min(_items.Length, 7);
        int popH = visibleRows * rowH + 8;

        var screenPt = PointToScreen(new Point(0, Height + 4));
        var wa = Screen.FromControl(this).WorkingArea;
        if (screenPt.Y + popH > wa.Bottom)
        {
            int aboveY = PointToScreen(new Point(0, -popH - 4)).Y;
            screenPt.Y = aboveY >= wa.Top ? aboveY : Math.Max(wa.Top, wa.Bottom - popH);
        }
        screenPt.X = Math.Clamp(screenPt.X, wa.Left, Math.Max(wa.Left, wa.Right - Width));

        var popup = new DropdownPopupForm(_items, _selectedIndex, Width, popH, rowH);
        popup.Location = screenPt;
        popup.ItemChosen += idx =>
        {
            _selectedIndex = idx;
            Invalidate();
            SelectionChanged?.Invoke(_items[idx]);
        };
        popup.FormClosed += (_, _) => { _popup = null; _lastPopupClosedTick = Environment.TickCount64; Invalidate(); };
        _popup = popup;
        Invalidate();
        popup.Show(FindForm());
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        bool open = _popup != null && !_popup.IsDisposed;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);
        using var bg = new SolidBrush(WonderTheme.Surface2);
        using var bd = new Pen(open ? WonderTheme.AccentBorderTint : (_hover ? WonderTheme.BorderHover : WonderTheme.BorderDefault), 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        using var tb = new SolidBrush(WonderTheme.TextPrimary);
        using var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(SelectedItem, WonderTheme.FontBody, tb, new RectangleF(12, 0, Width - 34, Height), fmt);

        // Crisp vector chevron
        float cx = Width - 16f, cy = Height * 0.5f;
        using var chevPen = new Pen(open ? WonderTheme.Accent : (_hover ? WonderTheme.TextPrimary : WonderTheme.TextSecondary), 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(chevPen, cx - 3.5f, cy - 1.5f, cx, cy + 2f);
        g.DrawLine(chevPen, cx, cy + 2f, cx + 3.5f, cy - 1.5f);
    }

    private sealed class DropdownPopupForm : Form
    {
        private readonly string[] _items;
        private readonly int _selected;
        private readonly int _rowH;
        private int _hoverIdx = -1;
        private int _scrollIdx;
        public event Action<int>? ItemChosen;

        public DropdownPopupForm(string[] items, int selected, int w, int h, int rowH)
        {
            _items = items;
            _selected = selected;
            _rowH = rowH;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Size = new Size(w, h);
            BackColor = WonderTheme.Surface1;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Win32.EnableRoundedDarkFrame(Handle);
        }

        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Close(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int maxVis = Math.Max(1, (Height - 8) / _rowH);
            int maxScroll = Math.Max(0, _items.Length - maxVis);
            _scrollIdx = Math.Clamp(_scrollIdx - Math.Sign(e.Delta), 0, maxScroll);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int idx = _scrollIdx + (e.Y - 4) / _rowH;
            if (idx < 0 || idx >= _items.Length) idx = -1;
            if (idx != _hoverIdx) { _hoverIdx = idx; Invalidate(); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int idx = _scrollIdx + (e.Y - 4) / _rowH;
            if (idx >= 0 && idx < _items.Length)
            {
                ItemChosen?.Invoke(idx);
                Close();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            WonderTheme.SetupGfx(g);
            var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using var op = WonderTheme.RoundRect(outer, WonderTheme.RadiusCard);
            using var obg = new SolidBrush(WonderTheme.Surface1);
            using var obd = new Pen(WonderTheme.BorderHover, 1f);
            g.FillPath(obg, op);
            g.DrawPath(obd, op);

            int maxVis = Math.Max(1, (Height - 8) / _rowH);
            using var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

            for (int v = 0; v < maxVis && (_scrollIdx + v) < _items.Length; v++)
            {
                int idx = _scrollIdx + v;
                var rr = new RectangleF(4, 4 + v * _rowH, Width - 8, _rowH - 2);
                if (idx == _selected)
                {
                    using var rp = WonderTheme.RoundRect(rr, WonderTheme.RadiusControl);
                    using var rb = new SolidBrush(WonderTheme.AccentTint);
                    using var rbd = new Pen(WonderTheme.AccentBorderTint, 1f);
                    g.FillPath(rb, rp);
                    g.DrawPath(rbd, rp);
                }
                else if (idx == _hoverIdx)
                {
                    using var rp = WonderTheme.RoundRect(rr, WonderTheme.RadiusControl);
                    using var rb = new SolidBrush(WonderTheme.Surface2);
                    g.FillPath(rb, rp);
                }
                using var tb = new SolidBrush(idx == _selected ? WonderTheme.Accent : WonderTheme.TextPrimary);
                g.DrawString(_items[idx], WonderTheme.FontBody, tb, new RectangleF(rr.X + 10, rr.Y, rr.Width - 14, rr.Height), fmt);
            }
        }
    }
}


/// <summary>
/// Pure green-and-black drag-and-drop reorderable strip (e.g. [ ⋮⋮ 1. Time ] [ ⋮⋮ 2. Date ] [ ⋮⋮ 3. Day ]).
/// Drag any item left or right to reorder live!
/// </summary>
public sealed class WonderReorderList : Control
{
    private readonly List<string> _items;
    private int _dragIdx = -1;
    private int _hoverIdx = -1;
    private float _dragOffsetX;
    private float _dragCurX;
    private const int Gap = 8;

    public event Action<string[]>? OrderChanged;
    public event Action<string[]>? OrderCommitted;

    public WonderReorderList(IEnumerable<string> items, int width, int height = 36)
    {
        _items = [.. items];
        Size = new Size(width, height);
        BackColor = WonderTheme.BgCard;
        Cursor = Cursors.SizeWE;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    private float ItemWidth => _items.Count > 0 ? (Width - Gap * (_items.Count - 1)) / (float)_items.Count : Width;

    private int HitIndex(int x)
    {
        if (_items.Count == 0) return -1;
        float w = ItemWidth + Gap;
        return Math.Clamp((int)(x / w), 0, _items.Count - 1);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _items.Count == 0) return;
        int idx = HitIndex(e.X);
        if (idx >= 0)
        {
            _dragIdx = idx;
            float slotX = idx * (ItemWidth + Gap);
            _dragOffsetX = e.X - slotX;
            _dragCurX = slotX;
            Capture = true;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragIdx >= 0)
        {
            _dragCurX = Math.Clamp(e.X - _dragOffsetX, 0, Width - ItemWidth);
            int targetIdx = HitIndex((int)(_dragCurX + ItemWidth * 0.5f));
            if (targetIdx != _dragIdx && targetIdx >= 0 && targetIdx < _items.Count)
            {
                string item = _items[_dragIdx];
                _items.RemoveAt(_dragIdx);
                _items.Insert(targetIdx, item);
                _dragIdx = targetIdx;
                OrderChanged?.Invoke([.. _items]);
            }
            Invalidate();
        }
        else
        {
            int h = HitIndex(e.X);
            if (h != _hoverIdx) { _hoverIdx = h; Invalidate(); }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragIdx >= 0)
        {
            _dragIdx = -1;
            Capture = false;
            Invalidate();
            OrderCommitted?.Invoke([.. _items]);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoverIdx != -1) { _hoverIdx = -1; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        if (_items.Count == 0) return;

        float iw = ItemWidth;
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        // Draw non-dragged items first
        for (int i = 0; i < _items.Count; i++)
        {
            if (i == _dragIdx) continue;
            DrawPill(g, new RectangleF(i * (iw + Gap), 1, iw, Height - 2), i, _items[i], i == _hoverIdx, false, fmt);
        }

        // Draw dragged item on top
        if (_dragIdx >= 0)
        {
            DrawPill(g, new RectangleF(_dragCurX, 1, iw, Height - 2), _dragIdx, _items[_dragIdx], true, true, fmt);
        }
    }

    private static void DrawPill(Graphics g, RectangleF r, int idx, string text, bool hover, bool dragging, StringFormat fmt)
    {
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);
        using var bg = new SolidBrush(dragging ? WonderTheme.AccentTint : WonderTheme.Surface2);
        using var bd = new Pen(dragging ? WonderTheme.AccentBorderTint : (hover ? WonderTheme.BorderHover : WonderTheme.BorderDefault), 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        // Crisp 6-dot drag grip (2 columns x 3 rows)
        using var gripBr = new SolidBrush(dragging ? WonderTheme.Accent : WonderTheme.TextMetadata);
        float gx = r.X + 12f;
        float gy = r.Y + (r.Height - 10f) * 0.5f;
        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 2; col++)
                g.FillRectangle(gripBr, gx + col * 4f, gy + row * 4f, 2f, 2f);
        }

        using var tb = new SolidBrush(dragging ? WonderTheme.Accent : WonderTheme.TextPrimary);
        g.DrawString($"{idx + 1}. {text}", WonderTheme.FontSection, tb, new RectangleF(r.X + 24, r.Y, r.Width - 30, r.Height), fmt);
    }
}

/// <summary>
/// Interactive drag-and-drop module builder: drag active pills left/right to reorder,
/// click × on any pill to remove it, and click "+ Module" chips below to add removed modules back!
/// </summary>
public sealed class WonderModuleList : Control
{
    private readonly List<string> _allModules;
    private readonly List<string> _active;
    private int _dragIdx = -1;
    private int _hoverIdx = -1;
    private int _hoverRemoveIdx = -1;
    private int _hoverAddIdx = -1;
    private float _dragOffsetX;
    private float _dragCurX;
    private const int Gap = 8;
    private const int RowH = 38;
    private const int AddRowY = 46;
    private const int AddRowH = 28;

    public event Action<string[]>? ModulesChanged;
    public event Action<string[]>? ModulesCommitted;

    public WonderModuleList(IEnumerable<string> allModules, IEnumerable<string> activeModules, int width)
    {
        _allModules = [.. allModules];
        _active = [.. activeModules.Where(m => _allModules.Contains(m, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];
        Size = new Size(width, HasAvailable ? AddRowY + AddRowH : RowH);
        BackColor = WonderTheme.BgCard;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    private List<string> GetAvailable() =>
        [.. _allModules.Where(m => !_active.Contains(m, StringComparer.OrdinalIgnoreCase))];

    private bool HasAvailable => _active.Count < _allModules.Count;

    private float ActiveItemWidth => _active.Count > 0 ? (Width - Gap * (_active.Count - 1)) / (float)_active.Count : Width;

    private RectangleF GetActiveRect(int i)
    {
        float iw = ActiveItemWidth;
        return new RectangleF(i * (iw + Gap), 1, iw, RowH - 2);
    }

    private RectangleF GetRemoveRect(RectangleF pillRect) =>
        new RectangleF(pillRect.Right - 24f, pillRect.Y + (pillRect.Height - 20f) * 0.5f, 20f, 20f);

    private List<RectangleF> GetAddChipRects(List<string> avail)
    {
        var rects = new List<RectangleF>(avail.Count);
        float x = 0f;
        foreach (var item in avail)
        {
            float w = MathF.Max(78f, item.Length * 7.6f + 30f);
            rects.Add(new RectangleF(x, AddRowY, w, AddRowH));
            x += w + 8f;
        }
        return rects;
    }

    private int HitActiveIndex(int x, int y)
    {
        if (y < 0 || y > RowH || _active.Count == 0) return -1;
        float step = ActiveItemWidth + Gap;
        int idx = Math.Clamp((int)(x / step), 0, _active.Count - 1);
        return GetActiveRect(idx).Contains(x, y) ? idx : -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;

        // 1. Check "+ Add" chips row
        if (e.Y >= AddRowY && HasAvailable)
        {
            var avail = GetAvailable();
            var rects = GetAddChipRects(avail);
            for (int i = 0; i < rects.Count; i++)
            {
                if (rects[i].Contains(e.X, e.Y))
                {
                    _active.Add(avail[i]);
                    Height = HasAvailable ? AddRowY + AddRowH : RowH;
                    Invalidate();
                    ModulesCommitted?.Invoke([.. _active]);
                    return;
                }
            }
            return;
        }

        // 2. Check active pills (remove × button OR drag start)
        int idx = HitActiveIndex(e.X, e.Y);
        if (idx >= 0)
        {
            var pr = GetActiveRect(idx);
            if (GetRemoveRect(pr).Contains(e.X, e.Y))
            {
                _active.RemoveAt(idx);
                _hoverIdx = -1;
                _hoverRemoveIdx = -1;
                Height = HasAvailable ? AddRowY + AddRowH : RowH;
                Invalidate();
                ModulesCommitted?.Invoke([.. _active]);
                return;
            }

            _dragIdx = idx;
            _dragOffsetX = e.X - pr.X;
            _dragCurX = pr.X;
            Capture = true;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragIdx >= 0)
        {
            float iw = ActiveItemWidth;
            _dragCurX = Math.Clamp(e.X - _dragOffsetX, 0, MathF.Max(0, Width - iw));
            int targetIdx = Math.Clamp((int)((_dragCurX + iw * 0.5f) / (iw + Gap)), 0, _active.Count - 1);
            if (targetIdx != _dragIdx)
            {
                string item = _active[_dragIdx];
                _active.RemoveAt(_dragIdx);
                _active.Insert(targetIdx, item);
                _dragIdx = targetIdx;
                ModulesChanged?.Invoke([.. _active]);
            }
            Invalidate();
            return;
        }

        int hIdx = HitActiveIndex(e.X, e.Y);
        int hRem = -1;
        if (hIdx >= 0 && GetRemoveRect(GetActiveRect(hIdx)).Contains(e.X, e.Y))
            hRem = hIdx;

        int hAdd = -1;
        if (e.Y >= AddRowY && HasAvailable)
        {
            var avail = GetAvailable();
            var rects = GetAddChipRects(avail);
            for (int i = 0; i < rects.Count; i++)
                if (rects[i].Contains(e.X, e.Y)) { hAdd = i; break; }
        }

        if (hIdx != _hoverIdx || hRem != _hoverRemoveIdx || hAdd != _hoverAddIdx)
        {
            _hoverIdx = hIdx;
            _hoverRemoveIdx = hRem;
            _hoverAddIdx = hAdd;
            Cursor = hRem >= 0 || hAdd >= 0 ? Cursors.Hand : (hIdx >= 0 ? Cursors.SizeWE : Cursors.Default);
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragIdx >= 0)
        {
            _dragIdx = -1;
            Capture = false;
            Invalidate();
            ModulesCommitted?.Invoke([.. _active]);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_dragIdx < 0)
        {
            _hoverIdx = -1;
            _hoverRemoveIdx = -1;
            _hoverAddIdx = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        if (_active.Count == 0)
        {
            var emptyR = new RectangleF(0.5f, 1, Width - 1.5f, RowH - 2);
            using var ep = WonderTheme.RoundRect(emptyR, WonderTheme.RadiusControl);
            using var epen = new Pen(WonderTheme.BorderDefault, 1f) { DashStyle = DashStyle.Dash };
            g.DrawPath(epen, ep);
            using var eb = new SolidBrush(WonderTheme.TextSecondary);
            g.DrawString("No active modules — click + below to add", WonderTheme.FontSmall, eb, emptyR, fmt);
        }
        else
        {
            for (int i = 0; i < _active.Count; i++)
            {
                if (i == _dragIdx) continue;
                DrawModulePill(g, GetActiveRect(i), i, _active[i], i == _hoverIdx, i == _hoverRemoveIdx, false, fmt);
            }
            if (_dragIdx >= 0)
            {
                DrawModulePill(g, new RectangleF(_dragCurX, 1, ActiveItemWidth, RowH - 2), _dragIdx, _active[_dragIdx], true, false, true, fmt);
            }
        }

        if (HasAvailable)
        {
            var avail = GetAvailable();
            var rects = GetAddChipRects(avail);
            for (int i = 0; i < avail.Count; i++)
            {
                bool hov = i == _hoverAddIdx;
                using var cp = WonderTheme.RoundRect(rects[i], WonderTheme.RadiusControl);
                using var cbg = new SolidBrush(hov ? WonderTheme.AccentTint : WonderTheme.Surface2);
                using var cbd = new Pen(hov ? WonderTheme.AccentBorderTint : WonderTheme.BorderHover, 1f) { DashStyle = hov ? DashStyle.Solid : DashStyle.Dash };
                g.FillPath(cbg, cp);
                g.DrawPath(cbd, cp);
                using var ctb = new SolidBrush(hov ? WonderTheme.Accent : WonderTheme.TextSecondary);
                g.DrawString($"+ {avail[i]}", WonderTheme.FontSmall, ctb, rects[i], fmt);
            }
        }
    }

    private void DrawModulePill(Graphics g, RectangleF r, int idx, string text, bool hover, bool hoverRem, bool dragging, StringFormat fmt)
    {
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);
        using var bg = new SolidBrush(dragging ? WonderTheme.AccentTint : WonderTheme.Surface2);
        using var bd = new Pen(dragging ? WonderTheme.AccentBorderTint : (hover ? WonderTheme.BorderHover : WonderTheme.BorderDefault), 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        // 6-dot square grip
        using var gripBr = new SolidBrush(dragging ? WonderTheme.Accent : WonderTheme.TextMetadata);
        float gx = r.X + 10f;
        float gy = r.Y + (r.Height - 10f) * 0.5f;
        for (int row = 0; row < 3; row++)
            for (int col = 0; col < 2; col++)
                g.FillRectangle(gripBr, gx + col * 4f, gy + row * 4f, 2f, 2f);

        // Label
        using var tb = new SolidBrush(dragging ? WonderTheme.Accent : WonderTheme.TextPrimary);
        g.DrawString($"{idx + 1}. {text}", WonderTheme.FontSection, tb, new RectangleF(r.X + 22f, r.Y, MathF.Max(16f, r.Width - 46f), r.Height), fmt);

        // Remove × button
        var rr = GetRemoveRect(r);
        if (hoverRem)
        {
            using var rp = WonderTheme.RoundRect(rr, WonderTheme.RadiusBadge);
            using var rbg = new SolidBrush(WonderTheme.DangerTint);
            g.FillPath(rbg, rp);
        }
        using var xPen = new Pen(hoverRem ? WonderTheme.Danger : WonderTheme.TextSecondary, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cx = rr.X + rr.Width * 0.5f;
        float cy = rr.Y + rr.Height * 0.5f;
        g.DrawLine(xPen, cx - 3.5f, cy - 3.5f, cx + 3.5f, cy + 3.5f);
        g.DrawLine(xPen, cx + 3.5f, cy - 3.5f, cx - 3.5f, cy + 3.5f);
    }
}

/// <summary>
/// Centralized Precision Matte text input (Surface2, 4px radius, hairline border -> AccentBorderTint on focus).
/// Replaces ad-hoc MakeDarkTextBox helpers across addons.
/// </summary>
public sealed class WonderTextBox : Panel
{
    private readonly TextBox _tb;
    private bool _hover;
    private bool _focused;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public new string Text
    {
        get => _tb.Text;
        set => _tb.Text = value;
    }

    public TextBox InnerTextBox => _tb;

    public WonderTextBox(string initial, int width, Action<string>? onChanged = null, bool password = false, bool mono = false, int height = 34)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Size = new Size(width, height);
        BackColor = WonderTheme.Surface1;
        Cursor = Cursors.IBeam;

        _tb = new TextBox
        {
            Text = initial,
            BorderStyle = BorderStyle.None,
            BackColor = WonderTheme.Surface2,
            ForeColor = WonderTheme.TextPrimary,
            Font = mono ? WonderTheme.FontMono : WonderTheme.FontBody,
            UseSystemPasswordChar = password,
            Location = new Point(10, Math.Max(6, (height - 18) / 2)),
            Size = new Size(Math.Max(24, width - 20), 18)
        };
        if (onChanged != null)
            _tb.TextChanged += (_, _) => onChanged(_tb.Text);
        _tb.GotFocus += (_, _) => { _focused = true; Invalidate(); };
        _tb.LostFocus += (_, _) => { _focused = false; Invalidate(); };
        _tb.MouseEnter += (_, _) => { _hover = true; Invalidate(); };
        _tb.MouseLeave += (_, _) => { _hover = false; Invalidate(); };
        Controls.Add(_tb);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnClick(EventArgs e) { _tb.Focus(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);
        using var bg = new SolidBrush(WonderTheme.Surface2);
        Color bdCol = _focused
            ? WonderTheme.AccentBorderTint
            : (_hover ? WonderTheme.BorderHover : WonderTheme.BorderDefault);
        using var bd = new Pen(bdCol, 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);
    }
}

public enum WonderBadgeTone { Neutral, Accent, Success, Warning, Danger }

/// <summary>
/// Precision Matte micro badge (2px radius, JetBrains Mono 11px uppercase +0.08em tracking).
/// </summary>
public sealed class WonderBadge : Control
{
    private WonderBadgeTone _tone;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public WonderBadgeTone Tone
    {
        get => _tone;
        set { if (_tone != value) { _tone = value; Invalidate(); } }
    }

    public WonderBadge(string text, WonderBadgeTone tone = WonderBadgeTone.Neutral, int width = 76, int height = 20)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Text = text;
        _tone = tone;
        Size = new Size(width, height);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusBadge);

        var (fill, border, fg) = _tone switch
        {
            WonderBadgeTone.Accent  => (WonderTheme.AccentTint, WonderTheme.AccentBorderTint, WonderTheme.Accent),
            WonderBadgeTone.Success => (WonderTheme.SuccessTint, Color.FromArgb(77, WonderTheme.Success), WonderTheme.Success),
            WonderBadgeTone.Warning => (WonderTheme.WarningTint, Color.FromArgb(77, WonderTheme.Warning), WonderTheme.Warning),
            WonderBadgeTone.Danger  => (WonderTheme.DangerTint, WonderTheme.DangerBorderTint, WonderTheme.Danger),
            _                       => (WonderTheme.Surface2, WonderTheme.BorderDefault, WonderTheme.TextSecondary)
        };

        using var bg = new SolidBrush(fill);
        using var bd = new Pen(border, 1f);
        using var tb = new SolidBrush(fg);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        string up = Text.ToUpperInvariant();
        float tw = WonderTheme.MeasureTrackedWidth(g, up, WonderTheme.FontMicro, WonderTheme.TrackingMicro);
        float tx = MathF.Max(4f, (Width - tw) * 0.5f);
        float ty = (Height - WonderTheme.FontMicro.Size) * 0.5f - 1f;
        WonderTheme.DrawTrackedString(g, up, WonderTheme.FontMicro, tb, tx, ty, WonderTheme.TrackingMicro);
    }
}


