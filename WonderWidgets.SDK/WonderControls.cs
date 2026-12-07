using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WonderWidgets.SDK;

/// <summary>
/// Pure Green & Black Wonder Widgets theme (Pixel-sized fonts for DPI-proof layout).
/// </summary>
public static class WonderTheme
{
    public static readonly Color BgWindow   = Color.FromArgb(6, 9, 8);
    public static readonly Color BgSidebar  = Color.FromArgb(10, 14, 12);
    public static readonly Color BgCard     = Color.FromArgb(15, 21, 18);
    public static readonly Color BgCardTop  = Color.FromArgb(20, 29, 24);
    public static readonly Color BgInput    = Color.FromArgb(19, 27, 23);
    public static readonly Color BgHover    = Color.FromArgb(27, 40, 33);
    public static readonly Color Border     = Color.FromArgb(35, 58, 46);
    public static readonly Color BorderLit  = Color.FromArgb(58, 108, 78);
    public static readonly Color Divider    = Color.FromArgb(28, 47, 36);
    public static readonly Color TextMain   = Color.FromArgb(236, 250, 240);
    public static readonly Color TextMuted  = Color.FromArgb(124, 158, 138);
    public static readonly Color Brand600   = Color.FromArgb(22, 186, 68);
    public static readonly Color Brand500   = Color.FromArgb(59, 255, 108);
    public static readonly Color Brand400   = Color.FromArgb(110, 255, 148);
    public static readonly Color Brand300   = Color.FromArgb(172, 255, 194);
    public static readonly Color Danger     = Color.FromArgb(244, 78, 98);

    public static readonly Font FontBrand   = new("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
    public static readonly Font FontTitle   = new("Segoe UI Semibold", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
    public static readonly Font FontSection = new("Segoe UI Semibold", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    public static readonly Font FontBody    = new("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    public static readonly Font FontSmall   = new("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    public static readonly Font FontMono    = new("Consolas", 12f, FontStyle.Regular, GraphicsUnit.Pixel);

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

    public static string SanitizeHex(string? val, string fallback = "3BFF53")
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

        var trackR = new RectangleF(ClientSize.Width - BarWidth + 2, 6, 6, ClientSize.Height - 12);
        using var tp = WonderTheme.RoundRect(trackR, 3);
        using var tb = new SolidBrush(WonderTheme.BgSidebar);
        g.FillPath(tb, tp);

        var thumbR = GetThumbRect();
        if (!thumbR.IsEmpty)
        {
            using var hp = WonderTheme.RoundRect(thumbR, 3);
            using var hb = new SolidBrush(_draggingThumb || _hoverTrack ? WonderTheme.Brand500 : WonderTheme.Border);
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
        BackColor = WonderTheme.BgWindow;
        DoubleBuffered = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = WonderTheme.RoundRect(rect, 16);

        // Layered obsidian glass surface gradient
        using (var fill = new LinearGradientBrush(rect, WonderTheme.BgCardTop, WonderTheme.BgCard, 90f))
            g.FillPath(fill, path);

        // Subtle top specular glass sheen
        var st = g.Save();
        g.SetClip(path);
        using (var sheen = new LinearGradientBrush(new RectangleF(rect.X, rect.Y, rect.Width, MathF.Min(42f, rect.Height)),
            Color.FromArgb(16, WonderTheme.Brand400), Color.FromArgb(0, WonderTheme.Brand400), 90f))
            g.FillRectangle(sheen, rect.X, rect.Y, rect.Width, MathF.Min(42f, rect.Height));
        using (var topRim = new Pen(Color.FromArgb(46, WonderTheme.Brand300), 1f))
            g.DrawLine(topRim, rect.X + 14, rect.Y + 1f, rect.Right - 14, rect.Y + 1f);
        g.Restore(st);

        using var border = new Pen(WonderTheme.Border, 1f);
        g.DrawPath(border, path);

        if (!string.IsNullOrEmpty(Header))
        {
            // Glowing emerald accent capsule beside section header
            var pill = new RectangleF(16, 14, 3.5f, 15f);
            using (var pillPath = WonderTheme.RoundRect(pill, 1.8f))
            using (var pillGlow = new SolidBrush(Color.FromArgb(55, WonderTheme.Brand500)))
            using (var pillBr = new SolidBrush(WonderTheme.Brand500))
            {
                g.FillEllipse(pillGlow, 13.5f, 12f, 8.5f, 19f);
                g.FillPath(pillBr, pillPath);
            }

            using var tb = new SolidBrush(WonderTheme.TextMain);
            g.DrawString(Header, WonderTheme.FontSection, tb, 26, 13);

            using var divGrad = new LinearGradientBrush(new PointF(18, 38), new PointF(Width - 18, 38),
                Color.FromArgb(95, WonderTheme.BorderLit), Color.FromArgb(12, WonderTheme.Divider));
            using var div = new Pen(divGrad, 1f);
            g.DrawLine(div, 18, 38, Width - 18, 38);
        }
    }
}



public sealed class WonderNavButton : Control
{
    private bool _active, _hover;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Active { get => _active; set { if (_active != value) { _active = value; Invalidate(); } } }

    public WonderNavButton(string text, int width = 160, int height = 38)
    {
        Text = text;
        Size = new Size(width, height);
        BackColor = WonderTheme.BgSidebar;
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
        using var p = WonderTheme.RoundRect(r, 12);

        if (_active)
        {
            using var bg = new LinearGradientBrush(r, Color.FromArgb(44, 59, 255, 108), Color.FromArgb(14, 59, 255, 108), 0f);
            using var bd = new Pen(Color.FromArgb(105, 59, 255, 108), 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);

            // Neon active indicator bar on the left edge
            var bar = new RectangleF(4.5f, (Height - 18f) * 0.5f, 3.2f, 18f);
            using var barGlow = new SolidBrush(Color.FromArgb(75, WonderTheme.Brand500));
            g.FillEllipse(barGlow, 1.5f, bar.Y - 2f, 9f, bar.Height + 4f);
            using var barP = WonderTheme.RoundRect(bar, 1.6f);
            using var barBr = new SolidBrush(WonderTheme.Brand500);
            g.FillPath(barBr, barP);
        }
        else if (_hover)
        {
            using var bg = new SolidBrush(WonderTheme.BgHover);
            using var bd = new Pen(Color.FromArgb(65, WonderTheme.BorderLit), 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);
        }

        using var tb = new SolidBrush(_active ? WonderTheme.Brand300 : (_hover ? WonderTheme.TextMain : WonderTheme.TextMuted));
        using var fmt = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(Text, WonderTheme.FontSection, tb, new RectangleF(16, 0, Width - 20, Height), fmt);
    }
}

public sealed class WonderToggle : Control
{
    private bool _checked, _hover;
    private float _anim;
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
            _anim += (target - _anim) * 0.34f;
            if (MathF.Abs(target - _anim) < 0.02f)
            {
                _anim = target;
                t.Stop();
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

        const float pillW = 42f, pillH = 22f;
        float py = (Height - pillH) * 0.5f;
        var pillRect = new RectangleF(1, py, pillW, pillH);
        using var pillPath = WonderTheme.RoundRect(pillRect, pillH * 0.5f);

        // Soft emerald halo behind active toggle
        if (_anim > 0.05f)
        {
            using var glowP = WonderTheme.RoundRect(new RectangleF(0f, py - 1f, pillW + 2f, pillH + 2f), (pillH + 2f) * 0.5f);
            using var glowB = new SolidBrush(Color.FromArgb((int)(42 * _anim), WonderTheme.Brand500));
            g.FillPath(glowB, glowP);
        }

        // Track fill
        using (var bg = new SolidBrush(_hover ? WonderTheme.BgHover : WonderTheme.BgInput))
            g.FillPath(bg, pillPath);

        if (_anim > 0.01f)
        {
            using var grad = new LinearGradientBrush(pillRect,
                Color.FromArgb((int)(255 * _anim), WonderTheme.Brand600),
                Color.FromArgb((int)(255 * _anim), WonderTheme.Brand500), 0f);
            g.FillPath(grad, pillPath);
        }

        using (var bd = new Pen(_anim > 0.5f ? Color.FromArgb(140, WonderTheme.Brand300) : (_hover ? WonderTheme.BorderLit : WonderTheme.Border), 1f))
            g.DrawPath(bd, pillPath);

        float thumbD = 16f;
        float minX = pillRect.X + 3f;
        float maxX = pillRect.Right - thumbD - 3f;
        float tx = minX + (maxX - minX) * _anim;

        using var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0));
        g.FillEllipse(shadow, tx, py + 4f, thumbD, thumbD);
        using var thumb = new SolidBrush(_anim > 0.5f ? Color.FromArgb(245, 255, 248) : Color.FromArgb(160, 190, 172));
        g.FillEllipse(thumb, tx, py + 3f, thumbD, thumbD);

        if (!string.IsNullOrEmpty(Text))
        {
            using var tb = new SolidBrush(_checked ? WonderTheme.TextMain : (_hover ? WonderTheme.TextMain : WonderTheme.TextMuted));
            using var fmt = new StringFormat { LineAlignment = StringAlignment.Center };
            g.DrawString(Text, WonderTheme.FontBody, tb, new RectangleF(pillW + 10, 0, Width - pillW - 10, Height), fmt);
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
        BackColor = WonderTheme.BgCard;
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
        const float pad = 8f;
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

        using var lblBrush = new SolidBrush(_hover || _dragging ? WonderTheme.TextMain : WonderTheme.TextMuted);
        g.DrawString(Text, WonderTheme.FontSmall, lblBrush, 2, 1);

        string valStr = (_decimals == 0 ? ((int)MathF.Round(_val)).ToString() : _val.ToString($"F{_decimals}")) + _suffix;
        using var valBrush = new SolidBrush(_dragging ? WonderTheme.Brand400 : WonderTheme.TextMain);
        using var rFmt = new StringFormat { Alignment = StringAlignment.Far };
        g.DrawString(valStr, WonderTheme.FontMono, valBrush, new RectangleF(0, 1, Width - 2, 18), rFmt);

        const float pad = 8f, trackH = 6f, trackY = 27f;
        float trackW = Width - pad * 2f;
        float t = (_max > _min) ? (_val - _min) / (_max - _min) : 0f;

        using var bgPath = WonderTheme.RoundRect(new RectangleF(pad, trackY, trackW, trackH), 3f);
        using var bgBr = new SolidBrush(WonderTheme.BgInput);
        using var bgBd = new Pen(Color.FromArgb(70, WonderTheme.Border), 1f);
        g.FillPath(bgBr, bgPath);
        g.DrawPath(bgBd, bgPath);

        float fillW = MathF.Max(trackH, trackW * t);
        if (t > 0.005f)
        {
            using var glowPath = WonderTheme.RoundRect(new RectangleF(pad, trackY - 1.5f, fillW, trackH + 3f), 4.5f);
            using var glowBr = new SolidBrush(Color.FromArgb(_dragging ? 55 : 30, WonderTheme.Brand500));
            g.FillPath(glowBr, glowPath);
        }
        using var fgPath = WonderTheme.RoundRect(new RectangleF(pad, trackY, fillW, trackH), 3f);
        using var grad = new LinearGradientBrush(new RectangleF(pad, trackY, MathF.Max(10f, trackW), trackH), WonderTheme.Brand600, WonderTheme.Brand400, 0f);
        g.FillPath(grad, fgPath);

        float cx = pad + trackW * t;
        float cy = trackY + trackH * 0.5f;
        if (_hover || _dragging)
        {
            using var halo = new SolidBrush(Color.FromArgb(_dragging ? 90 : 55, WonderTheme.Brand500));
            g.FillEllipse(halo, cx - 11, cy - 11, 22, 22);
        }
        using var thumbOuter = new SolidBrush(WonderTheme.Brand400);
        using var thumbCore = new SolidBrush(Color.FromArgb(245, 255, 248));
        using var thumbRim = new Pen(WonderTheme.BgWindow, 1.5f);
        g.FillEllipse(thumbOuter, cx - 6.5f, cy - 6.5f, 13, 13);
        g.DrawEllipse(thumbRim, cx - 6.5f, cy - 6.5f, 13, 13);
        g.FillEllipse(thumbCore, cx - 3f, cy - 3f, 6, 6);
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
        BackColor = WonderTheme.BgCard;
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

        using var bgPath = WonderTheme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 11);
        using var bgBr = new SolidBrush(WonderTheme.BgInput);
        using var bdPen = new Pen(WonderTheme.Border, 1f);
        g.FillPath(bgBr, bgPath);
        g.DrawPath(bdPen, bgPath);

        float segW = (Width - 6f) / _options.Length;
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        for (int i = 0; i < _options.Length; i++)
        {
            var r = new RectangleF(3f + i * segW, 3f, segW, Height - 6f);
            if (i == _selectedIndex)
            {
                using var p = WonderTheme.RoundRect(r, 8);
                using var grad = new LinearGradientBrush(r, WonderTheme.Brand600, WonderTheme.Brand400, 15f);
                g.FillPath(grad, p);
                using var hi = new Pen(Color.FromArgb(115, 255, 255, 255), 1f);
                g.DrawLine(hi, r.X + 8, r.Y + 1f, r.Right - 8, r.Y + 1f);
            }
            else if (i == _hoverIndex)
            {
                using var p = WonderTheme.RoundRect(r, 8);
                using var hv = new SolidBrush(WonderTheme.BgHover);
                g.FillPath(hv, p);
            }
            using var tb = new SolidBrush(i == _selectedIndex ? WonderTheme.BgWindow : (i == _hoverIndex ? WonderTheme.TextMain : WonderTheme.TextMuted));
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
        BackColor = WonderTheme.BgCard;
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
        using var p = WonderTheme.RoundRect(r, 11);
        using var bg = new SolidBrush(_hover ? WonderTheme.BgHover : WonderTheme.BgInput);
        using var bd = new Pen(WonderTheme.Border, 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        var sw = new RectangleF(7, 7, 20, 20);
        using var swP = WonderTheme.RoundRect(sw, 6);
        using var swB = new SolidBrush(WonderTheme.FromHex(_hex));
        g.FillPath(swB, swP);
        using var swRim = new Pen(WonderTheme.Border, 1f);
        g.DrawPath(swRim, swP);

        using var mb = new SolidBrush(WonderTheme.TextMuted);
        using var tb = new SolidBrush(WonderTheme.TextMain);
        using var fmt = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(Text, WonderTheme.FontSmall, mb, new RectangleF(34, 0, Width - 92, Height), fmt);
        using var rFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        g.DrawString("#" + _hex, WonderTheme.FontMono, tb, new RectangleF(34, 0, Width - 42, Height), rFmt);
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
        float yOff = _pressed ? 1f : 0f;
        var r = new RectangleF(0.5f, 0.5f + yOff, Width - 1.5f, Height - 1.5f - yOff);
        using var p = WonderTheme.RoundRect(r, 11);

        if (_primary)
        {
            using var grad = new LinearGradientBrush(r,
                _pressed ? WonderTheme.Brand600 : (_hover ? WonderTheme.Brand500 : WonderTheme.Brand600),
                _pressed ? WonderTheme.Brand500 : (_hover ? WonderTheme.Brand300 : WonderTheme.Brand400), 15f);
            g.FillPath(grad, p);
            using var hi = new Pen(Color.FromArgb(125, 255, 255, 255), 1f);
            g.DrawLine(hi, r.X + 10, r.Y + 1f, r.Right - 10, r.Y + 1f);
            using var bd = new Pen(Color.FromArgb(_hover ? 180 : 90, WonderTheme.Brand300), 1f);
            g.DrawPath(bd, p);
        }
        else
        {
            Color bg = _danger
                ? (_hover ? Color.FromArgb(58, 244, 78, 98) : Color.FromArgb(20, 244, 78, 98))
                : (_hover ? WonderTheme.BgHover : WonderTheme.BgInput);
            using var b = new SolidBrush(bg);
            using var bd = new Pen(_danger
                ? Color.FromArgb(_hover ? 190 : 115, WonderTheme.Danger)
                : (_hover ? WonderTheme.BorderLit : WonderTheme.Border), 1f);
            g.FillPath(b, p);
            g.DrawPath(bd, p);
            if (_hover && !_danger)
            {
                using var hi = new Pen(Color.FromArgb(35, WonderTheme.Brand400), 1f);
                g.DrawLine(hi, r.X + 10, r.Y + 1f, r.Right - 10, r.Y + 1f);
            }
        }

        Color fg = !Enabled ? WonderTheme.TextMuted : (_primary ? WonderTheme.BgWindow : (_danger ? WonderTheme.Danger : WonderTheme.TextMain));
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
        using var p = WonderTheme.RoundRect(r, 11);
        using var bg = new SolidBrush(WonderTheme.BgInput);
        using var bd = new Pen(WonderTheme.Border, 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        using var mb = new SolidBrush(WonderTheme.TextMuted);
        using var fmtL = new StringFormat { LineAlignment = StringAlignment.Center };
        using var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(Text, WonderTheme.FontSmall, mb, new RectangleF(10, 0, Width - 134, Height), fmtL);

        DrawStepBtn(g, new RectangleF(Width - 124, 5, 24, 24), "−", _hoverBtn == 1, fmtC);
        DrawStepBtn(g, new RectangleF(Width - 34, 5, 26, 24), "+", _hoverBtn == 2, fmtC);
    }

    private static void DrawStepBtn(Graphics g, RectangleF r, string sym, bool hover, StringFormat fmt)
    {
        using var p = WonderTheme.RoundRect(r, 7);
        using var bg = new SolidBrush(hover ? Color.FromArgb(45, 59, 255, 83) : WonderTheme.BgCard);
        g.FillPath(bg, p);
        using var tb = new SolidBrush(hover ? WonderTheme.Brand400 : WonderTheme.TextMain);
        g.DrawString(sym, WonderTheme.FontSection, tb, r, fmt);
    }
}

/// <summary>
/// Live green-and-black sparkline area graph for Status tab telemetry (RAM, CPU, GPU).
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
        BackColor = WonderTheme.BgCard;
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
        using var op = WonderTheme.RoundRect(outer, 12);
        using var obg = new SolidBrush(WonderTheme.BgInput);
        using var obd = new Pen(WonderTheme.Border, 1f);
        g.FillPath(obg, op);
        g.DrawPath(obd, op);

        using var lblBr = new SolidBrush(WonderTheme.TextMuted);
        g.DrawString(Text, WonderTheme.FontSmall, lblBr, 12, 8);

        using var valBr = new SolidBrush(WonderTheme.Brand400);
        using var rFmt = new StringFormat { Alignment = StringAlignment.Far };
        g.DrawString(_readout, WonderTheme.FontMono, valBr, new RectangleF(0, 8, Width - 12, 18), rFmt);

        var plot = new RectangleF(10, 30, Width - 20, Height - 40);
        using var gridPen = new Pen(WonderTheme.Divider, 1f);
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

        using var fill = new LinearGradientBrush(plot, Color.FromArgb(90, WonderTheme.Brand500), Color.FromArgb(4, WonderTheme.Brand600), 90f);
        g.FillPath(fill, area);

        using var linePen = new Pen(WonderTheme.Brand500, 2f) { LineJoin = LineJoin.Round };
        g.DrawLines(linePen, pts);
    }
}

/// <summary>
/// 100% custom-painted dark green-and-black dropdown (zero white Win32 ComboBox chrome or scrollbar!).
/// </summary>
public sealed class WonderDropdown : Control
{
    private string[] _items;
    private int _selectedIndex;
    private bool _hover;
    private Form? _popup;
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
        BackColor = WonderTheme.BgCard;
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
        ShowPopup();
    }

    private void ShowPopup()
    {
        if (_items.Length == 0) return;
        const int rowH = 30;
        int visibleRows = Math.Min(_items.Length, 7);
        int popH = visibleRows * rowH + 8;

        var screenPt = PointToScreen(new Point(0, Height + 4));
        var popup = new DropdownPopupForm(_items, _selectedIndex, Width, popH, rowH);
        popup.Location = screenPt;
        popup.ItemChosen += idx =>
        {
            _selectedIndex = idx;
            Invalidate();
            SelectionChanged?.Invoke(_items[idx]);
        };
        _popup = popup;
        popup.Show(FindForm());
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, 11);
        using var bg = new SolidBrush(_hover ? WonderTheme.BgHover : WonderTheme.BgInput);
        using var bd = new Pen(_hover ? WonderTheme.Brand600 : WonderTheme.Border, 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        using var tb = new SolidBrush(WonderTheme.TextMain);
        using var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(SelectedItem, WonderTheme.FontBody, tb, new RectangleF(12, 0, Width - 34, Height), fmt);

        using var ab = new SolidBrush(WonderTheme.Brand400);
        using var cFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("▾", WonderTheme.FontSection, ab, new RectangleF(Width - 26, 0, 20, Height), cFmt);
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
            BackColor = WonderTheme.BgSidebar;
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
            using var op = WonderTheme.RoundRect(outer, 11);
            using var obg = new SolidBrush(WonderTheme.BgSidebar);
            using var obd = new Pen(WonderTheme.Border, 1.2f);
            g.FillPath(obg, op);
            g.DrawPath(obd, op);

            int maxVis = Math.Max(1, (Height - 8) / _rowH);
            using var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

            for (int v = 0; v < maxVis && (_scrollIdx + v) < _items.Length; v++)
            {
                int idx = _scrollIdx + v;
                var rr = new RectangleF(5, 4 + v * _rowH, Width - 10, _rowH - 2);
                if (idx == _hoverIdx || idx == _selected)
                {
                    using var rp = WonderTheme.RoundRect(rr, 8);
                    using var rb = new SolidBrush(idx == _selected ? Color.FromArgb(36, 59, 255, 83) : WonderTheme.BgHover);
                    g.FillPath(rb, rp);
                }
                using var tb = new SolidBrush(idx == _selected ? WonderTheme.Brand400 : WonderTheme.TextMain);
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
        using var p = WonderTheme.RoundRect(r, 10);
        using var bg = new SolidBrush(dragging ? Color.FromArgb(46, 59, 255, 83) : (hover ? WonderTheme.BgHover : WonderTheme.BgInput));
        using var bd = new Pen(dragging ? WonderTheme.Brand500 : (hover ? WonderTheme.Brand600 : WonderTheme.Border), dragging ? 1.6f : 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        // Crisp vector-drawn 6-dot drag grip (2 columns x 3 rows)
        using var gripBr = new SolidBrush(dragging ? WonderTheme.Brand400 : WonderTheme.TextMuted);
        float gx = r.X + 12f;
        float gy = r.Y + (r.Height - 11f) * 0.5f;
        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 2; col++)
                g.FillEllipse(gripBr, gx + col * 4.5f, gy + row * 4.5f, 2.4f, 2.4f);
        }

        using var tb = new SolidBrush(dragging ? WonderTheme.Brand400 : WonderTheme.TextMain);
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
            using var ep = WonderTheme.RoundRect(emptyR, 10);
            using var epen = new Pen(WonderTheme.Border, 1f) { DashStyle = DashStyle.Dash };
            g.DrawPath(epen, ep);
            using var eb = new SolidBrush(WonderTheme.TextMuted);
            g.DrawString("No text/bar modules active — click + below to add", WonderTheme.FontSmall, eb, emptyR, fmt);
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
                using var cp = WonderTheme.RoundRect(rects[i], 9);
                using var cbg = new SolidBrush(hov ? Color.FromArgb(40, 59, 255, 83) : WonderTheme.BgInput);
                using var cbd = new Pen(hov ? WonderTheme.Brand400 : WonderTheme.Brand600, 1f) { DashStyle = hov ? DashStyle.Solid : DashStyle.Dash };
                g.FillPath(cbg, cp);
                g.DrawPath(cbd, cp);
                using var ctb = new SolidBrush(hov ? WonderTheme.Brand300 : WonderTheme.Brand400);
                g.DrawString($"+ {avail[i]}", WonderTheme.FontSmall, ctb, rects[i], fmt);
            }
        }
    }

    private void DrawModulePill(Graphics g, RectangleF r, int idx, string text, bool hover, bool hoverRem, bool dragging, StringFormat fmt)
    {
        using var p = WonderTheme.RoundRect(r, 10);
        using var bg = new SolidBrush(dragging ? Color.FromArgb(46, 59, 255, 83) : (hover ? WonderTheme.BgHover : WonderTheme.BgInput));
        using var bd = new Pen(dragging ? WonderTheme.Brand500 : (hover ? WonderTheme.Brand600 : WonderTheme.Border), dragging ? 1.6f : 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        // 6-dot drag grip
        using var gripBr = new SolidBrush(dragging ? WonderTheme.Brand400 : WonderTheme.TextMuted);
        float gx = r.X + 10f;
        float gy = r.Y + (r.Height - 11f) * 0.5f;
        for (int row = 0; row < 3; row++)
            for (int col = 0; col < 2; col++)
                g.FillEllipse(gripBr, gx + col * 4f, gy + row * 4.5f, 2.2f, 2.2f);

        // Label
        using var tb = new SolidBrush(dragging ? WonderTheme.Brand400 : WonderTheme.TextMain);
        g.DrawString($"{idx + 1}. {text}", WonderTheme.FontSection, tb, new RectangleF(r.X + 22f, r.Y, MathF.Max(16f, r.Width - 46f), r.Height), fmt);

        // Remove × button
        var rr = GetRemoveRect(r);
        if (hoverRem)
        {
            using var rbg = new SolidBrush(Color.FromArgb(55, WonderTheme.Danger));
            g.FillEllipse(rbg, rr);
        }
        using var xPen = new Pen(hoverRem ? WonderTheme.Danger : WonderTheme.TextMuted, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cx = rr.X + rr.Width * 0.5f;
        float cy = rr.Y + rr.Height * 0.5f;
        g.DrawLine(xPen, cx - 3.5f, cy - 3.5f, cx + 3.5f, cy + 3.5f);
        g.DrawLine(xPen, cx + 3.5f, cy - 3.5f, cx - 3.5f, cy + 3.5f);
    }
}


