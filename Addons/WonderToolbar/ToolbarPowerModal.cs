using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

/// <summary>
/// Full-screen dimmed backdrop Power Menu modal with centered glass card, real user profile picture,
/// 3x2 grid of animated 100x100 lift/scale power action tiles (Lock, Sleep, Hibernate, Sign Out, Restart, Shut Down),
/// and immediate surface disposal on close.
/// </summary>
internal sealed unsafe class ToolbarPowerModal : Form
{
    private sealed class PowerTile
    {
        public string Id = "";
        public string Label = "";
        public bool Danger;
        public Action Execute = () => { };
        public RectangleF BaseRect;
        public float HoverAnim;
    }

    private readonly WonderToolbarConfig _cfg;
    private readonly Action _onClosed;
    private readonly Rectangle _scrBounds;

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;

    private readonly List<PowerTile> _tiles;
    private RectangleF _cardRect;
    private int _hoveredIdx = -1;
    private float _openAnim;

    private readonly ManualResetEventSlim _animWake = new(true);
    private readonly CancellationTokenSource _animCts = new();
    private bool _disposed;
    private Thread? _vsyncThread;
    private int _frameQueued;
    private long _lastFrameTs = Stopwatch.GetTimestamp();

    private readonly Font _titleFont;
    private readonly Font _subFont;
    private readonly Font _tileFont;
    private readonly Font _avFont;
    private readonly StringFormat _centerFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

    public ToolbarPowerModal(WonderToolbarConfig cfg, Screen targetScreen, Action onClosed)
    {
        _cfg = cfg;
        _onClosed = onClosed;
        _scrBounds = targetScreen.Bounds;

        string ff = cfg.FontFamily;
        _titleFont = ToolbarFonts.Create(ff, cfg.PowerModalDottedAvatar ? 20f : 17f, semibold: true);
        _subFont   = ToolbarFonts.Create(ff, 12f);
        _tileFont  = ToolbarFonts.Create(ff, 12f, semibold: true);
        _avFont    = ToolbarFonts.Create(ff, 20f, bold: true);

        Text = "Wonder Widgets - Power Menu";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Location = _scrBounds.Location;
        Size = _scrBounds.Size;
        KeyPreview = true;

        _tiles =
        [
            new() { Id = "lock",    Label = "Lock",      Execute = () => LockWorkStation() },
            new() { Id = "sleep",   Label = "Sleep",     Execute = () => SetSuspendState(false, false, false) },
            new() { Id = "hiber",   Label = "Hibernate", Execute = () => SetSuspendState(true, false, false) },
            new() { Id = "signout", Label = "Sign Out",  Execute = () => ExitWindowsEx(0, 0) },
            new() { Id = "restart", Label = "Restart",   Execute = () => TryStart("shutdown.exe", "/r /t 0") },
            new() { Id = "shut",    Label = "Shut Down", Danger = true, Execute = () => TryStart("shutdown.exe", "/s /t 0") }
        ];

        // Exact power-menu.scss layout: padding 24px (--spacing-xl), gap 24px, 3x2 100x100 tiles
        const float pad = 24f, tileW = 100f, tileH = 100f, gap = 24f;
        const float cardW = pad * 2 + tileW * 3 + gap * 2; // 396px
        const float cardH = pad + 48f + 24f + 1f + 24f + (tileH * 2 + gap) + pad; // 369px
        float cx = (_scrBounds.Width - cardW) * 0.5f;
        float cy = (_scrBounds.Height - cardH) * 0.5f;
        _cardRect = new RectangleF(cx, cy, cardW, cardH);

        float gridX = cx + pad;
        float gridY = cy + pad + 48f + 24f + 1f + 24f;
        for (int i = 0; i < _tiles.Count; i++)
        {
            int col = i % 3, row = i / 3;
            _tiles[i].BaseRect = new RectangleF(gridX + col * (tileW + gap), gridY + row * (tileH + gap), tileW, tileH);
        }

        CreateSurface(_scrBounds.Width, _scrBounds.Height);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | 0x00000008 /* WS_EX_TOPMOST */;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _lastFrameTs = Stopwatch.GetTimestamp();
        RenderAndCommit();
        StartVsyncLoop();
        Activate();
    }

    private void StartVsyncLoop()
    {
        _vsyncThread = new Thread(() =>
        {
            var token = _animCts.Token;
            while (!token.IsCancellationRequested)
            {
                try { _animWake.Wait(token); }
                catch (OperationCanceledException) { break; }
                if (token.IsCancellationRequested) break;
                long dwmT0 = Stopwatch.GetTimestamp();
                if (DwmFlush() != 0 || (Stopwatch.GetTimestamp() - dwmT0) < (Stopwatch.Frequency / 500))
                    Thread.Sleep(16);
                if (Interlocked.CompareExchange(ref _frameQueued, 1, 0) == 0)
                {
                    try
                    {
                        if (!IsDisposed && IsHandleCreated) BeginInvoke(StepFrame);
                        else Interlocked.Exchange(ref _frameQueued, 0);
                    }
                    catch { Interlocked.Exchange(ref _frameQueued, 0); break; }
                }
            }
        }) { IsBackground = true, Name = "WonderToolbar.PowerModalVSync" };
        _vsyncThread.Start();
    }

    private void StepFrame()
    {
        Interlocked.Exchange(ref _frameQueued, 0);
        if (IsDisposed || !IsHandleCreated) return;

        long now = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((now - _lastFrameTs) / (double)Stopwatch.Frequency), 0.001f, 0.05f);
        _lastFrameTs = now;

        bool moving = false;
        if (_openAnim < 1f)
        {
            _openAnim = MathF.Min(1f, _openAnim + dt * 7.5f);
            moving = true;
        }

        float smooth = 1f - MathF.Exp(-20f * dt);
        for (int i = 0; i < _tiles.Count; i++)
        {
            float target = i == _hoveredIdx ? 1f : 0f;
            _tiles[i].HoverAnim += (target - _tiles[i].HoverAnim) * smooth;
            if (MathF.Abs(target - _tiles[i].HoverAnim) > 0.008f) moving = true;
            else _tiles[i].HoverAnim = target;
        }

        RenderAndCommit();
        if (!moving) _animWake.Reset();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { Close(); return; }
        base.OnKeyDown(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!IsDisposed) Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _onClosed();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int next = -1;
        for (int i = 0; i < _tiles.Count; i++)
        {
            if (_tiles[i].BaseRect.Contains(e.Location)) { next = i; break; }
        }
        if (next != _hoveredIdx)
        {
            _hoveredIdx = next;
            Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
            if (!_disposed) { _lastFrameTs = Stopwatch.GetTimestamp(); _animWake.Set(); }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        for (int i = 0; i < _tiles.Count; i++)
        {
            if (_tiles[i].BaseRect.Contains(e.Location))
            {
                var act = _tiles[i].Execute;
                Close();
                try { act(); } catch { }
                return;
            }
        }

        // Clicking outside the centered card dismisses the modal
        if (!_cardRect.Contains(e.Location))
            Close();
    }

    private void RenderAndCommit()
    {
        if (_surfaceGfx == null || _pBits == IntPtr.Zero || IsDisposed || !IsHandleCreated) return;

        var g = _surfaceGfx;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        // Exact power-menu.scss backdrop: oklch(... / 0.4)
        float ease = 1f - MathF.Pow(1f - _openAnim, 3f);
        g.Clear(Color.FromArgb(Math.Clamp((int)(102 * ease), 0, 108), 8, 10, 12));

        Color bg = WonderTheme.FromHex(string.IsNullOrWhiteSpace(_cfg.PowerModalBgColor) ? _cfg.BgColor : _cfg.PowerModalBgColor, 255);
        Color surface = string.IsNullOrWhiteSpace(_cfg.PowerModalBgColor)
            ? Color.FromArgb((int)(250 * ease), Math.Min(255, bg.R + 12), Math.Min(255, bg.G + 14), Math.Min(255, bg.B + 12))
            : Color.FromArgb((int)(248 * ease), bg);
        Color text = Color.FromArgb((int)(250 * ease), WonderTheme.FromHex(_cfg.TextColor, 255));
        Color muted = Color.FromArgb((int)(205 * ease), WonderTheme.FromHex(_cfg.MutedColor, 255));
        Color accent = Color.FromArgb((int)(255 * ease), WonderTheme.FromHex(_cfg.AccentColor, 255));
        bool hasCustomTile = !string.IsNullOrWhiteSpace(_cfg.PowerModalTileColor);
        Color customTileCol = hasCustomTile ? WonderTheme.FromHex(_cfg.PowerModalTileColor, 255) : accent;

        float scaleY = (1f - ease) * 12f;
        var card = new RectangleF(_cardRect.X, _cardRect.Y + scaleY, _cardRect.Width, _cardRect.Height);

        // Soft --shadow-l elevation
        for (int s = 5; s >= 1; s--)
        {
            float sp = s * 4.5f;
            using var spath = WonderTheme.RoundRect(new RectangleF(card.X - sp, card.Y - sp * 0.4f + 8f, card.Width + sp * 2, card.Height + sp * 1.6f), 14f + sp * 0.35f);
            using var sbr = new SolidBrush(Color.FromArgb(Math.Clamp((int)(26 * ease * (1f - s / 6f)), 2, 26), 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        using (var path = WonderTheme.RoundRect(card, 16f))
        {
            using var br = new SolidBrush(surface);
            g.FillPath(br, path);
            using var rim = new Pen(Color.FromArgb((int)(24 * ease), 255, 255, 255), 1f);
            g.DrawPath(rim, path);
        }

        // User Profile Header (.power-menu-header: 48x48 circular avatar + 16px gap)
        float hx = card.X + 24f, hy = card.Y + 24f;
        var avR = new RectangleF(hx, hy, 48f, 48f);
        var avatar = ToolbarNativeControls.GetUserProfileBitmap();
        string dispName = ToolbarNativeControls.GetUserDisplayName();
        if (avatar != null)
        {
            g.DrawImage(avatar, avR);
        }
        else
        {
            using var ab = new SolidBrush(Color.FromArgb((int)(40 * ease), accent));
            g.FillEllipse(ab, avR);
            string init = string.IsNullOrWhiteSpace(dispName) ? "U" : dispName[..1].ToUpperInvariant();
            using var at = new SolidBrush(accent);
            g.DrawString(init, _avFont, at, avR, _centerFmt);
        }
        if (_cfg.PowerModalDottedAvatar)
        {
            using var dotPen = new Pen(Color.FromArgb((int)(220 * ease), accent), 2.5f) { DashStyle = DashStyle.Dot };
            g.DrawEllipse(dotPen, RectangleF.Inflate(avR, 2f, 2f));
        }

        using (var tb = new SolidBrush(text))
            g.DrawString($"See you soon, {dispName}", _titleFont, tb, hx + 64f, hy + 5f);
        using (var mb = new SolidBrush(muted))
            g.DrawString(Environment.MachineName, _subFont, mb, hx + 64f, hy + 28f);

        using (var sep = new Pen(Color.FromArgb((int)(72 * ease), muted), 1f))
            g.DrawLine(sep, card.X + 24f, card.Y + 96f, card.Right - 24f, card.Y + 96f);

        // 3x2 Animated Lift/Scale Tiles (.power-menu-item: 100x100, radius 10px, accent @ 10% -> 20%, translateY(-4px) scale(1.05))
        foreach (var t in _tiles)
        {
            float h = t.HoverAnim;
            float lift = h * 4f;
            float grow = h * 2.5f;
            var r = new RectangleF(t.BaseRect.X - grow, t.BaseRect.Y + scaleY - lift - grow, t.BaseRect.Width + grow * 2f, t.BaseRect.Height + grow * 2f);

            if (h > 0.05f)
            {
                using var shp = WonderTheme.RoundRect(new RectangleF(r.X, r.Y + 8f, r.Width, r.Height), 10f);
                using var shb = new SolidBrush(Color.FromArgb(Math.Clamp((int)(48 * h * ease), 0, 56), 0, 0, 0));
                g.FillPath(shb, shp);
            }

            Color tileFill = hasCustomTile
                ? Color.FromArgb((int)((195 + h * 55) * ease), customTileCol)
                : Color.FromArgb((int)((26 + h * 28) * ease), accent);
            using (var tp = WonderTheme.RoundRect(r, 10f))
            {
                using var tbr = new SolidBrush(tileFill);
                g.FillPath(tbr, tp);
            }

            Color fg = t.Danger && h > 0.35f ? Color.FromArgb((int)(255 * ease), 248, 113, 113) : text;
            DrawPowerIcon(g, t.Id, new RectangleF(r.X + (r.Width - 25f) * 0.5f, r.Y + 23f, 25f, 25f), fg);
            using var lbr = new SolidBrush(fg);
            g.DrawString(t.Label, _tileFont, lbr, new RectangleF(r.X + 4f, r.Y + 60f, r.Width - 8f, 22f), _centerFmt);
        }

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        var ptDst = new Win32.POINT { X = Left, Y = Top };
        var size = new Win32.SIZE { CX = _scrBounds.Width, CY = _scrBounds.Height };
        var ptSrc = new Win32.POINT { X = 0, Y = 0 };
        var blend = new Win32.BLENDFUNCTION { BlendOp = Win32.AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = Win32.AC_SRC_ALPHA };
        Win32.UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref size, _hdcMem, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);
    }

    private static void DrawPowerIcon(Graphics g, string id, RectangleF r, Color c)
    {
        using var pen = new Pen(c, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        switch (id)
        {
            case "lock":
                g.DrawArc(pen, cx - 5.5f, r.Y + 1.5f, 11f, 11f, 180, 180);
                g.DrawRectangle(pen, cx - 8f, r.Y + 10f, 16f, 11.5f);
                break;
            case "sleep":
            {
                // Sleek closed crescent moon (outer 240° arc + concave inner 138° arc)
                float s = MathF.Min(r.Width, r.Height);
                float ox = r.X + (r.Width - s) * 0.5f;
                float oy = r.Y + (r.Height - s) * 0.5f;
                float rOut = s * 0.42f;
                float cxOut = ox + s * 0.48f, cyOut = oy + s * 0.52f;
                float rIn = s * 0.39f;
                float cxIn = ox + s * 0.7275f, cyIn = oy + s * 0.2725f;
                using var moon = new GraphicsPath();
                moon.AddArc(cxOut - rOut, cyOut - rOut, rOut * 2f, rOut * 2f, 15f, 240f);
                moon.AddArc(cxIn - rIn, cyIn - rIn, rIn * 2f, rIn * 2f, 204f, -138f);
                moon.CloseFigure();
                g.DrawPath(pen, moon);
                break;
            }
            case "hiber":
                g.DrawEllipse(pen, r.X + 3f, r.Y + 3f, 18f, 18f);
                g.DrawLine(pen, cx, r.Y + 7f, cx, cy);
                g.DrawLine(pen, cx, cy, cx + 4.5f, cy + 3f);
                break;
            case "signout":
                g.DrawLines(pen, [new PointF(r.X + 12, r.Y + 2), new PointF(r.X + 3, r.Y + 2), new PointF(r.X + 3, r.Bottom - 2), new PointF(r.X + 12, r.Bottom - 2)]);
                g.DrawLine(pen, r.X + 9.5f, cy, r.Right - 2, cy);
                g.DrawLine(pen, r.Right - 6.5f, cy - 4.5f, r.Right - 2, cy);
                g.DrawLine(pen, r.Right - 6.5f, cy + 4.5f, r.Right - 2, cy);
                break;
            case "restart":
                g.DrawArc(pen, r.X + 2.5f, r.Y + 2.5f, 19f, 19f, 35, 285);
                g.DrawLine(pen, r.Right - 4.5f, r.Y + 3.5f, r.Right - 2.5f, r.Y + 9.5f);
                g.DrawLine(pen, r.Right - 8.5f, r.Y + 8.5f, r.Right - 2.5f, r.Y + 9.5f);
                break;
            case "shut":
                g.DrawArc(pen, r.X + 2.5f, r.Y + 3f, 19f, 19f, -55, 290);
                g.DrawLine(pen, cx, r.Y + 1f, cx, cy + 1f);
                break;
        }
    }

    private static void TryStart(string file, string args)
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, CreateNoWindow = true }); }
        catch { }
    }

    private void CreateSurface(int w, int h)
    {
        var bmi = new Win32.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };
        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        _hdcMem = Win32.CreateCompatibleDC(hdcScreen);
        _hDib = Win32.CreateDIBSection(_hdcMem, ref bmi, 0, out _pBits, IntPtr.Zero, 0);
        _hOldBmp = Win32.SelectObject(_hdcMem, _hDib);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);
        _surfaceBmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _pBits);
        _surfaceGfx = Graphics.FromImage(_surfaceBmp);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try { _animCts.Cancel(); } catch { }
            try { _animWake.Set(); } catch { }
            try { _vsyncThread?.Join(150); } catch { }
            _animCts.Dispose();
            _animWake.Dispose();
            _titleFont.Dispose();
            _subFont.Dispose();
            _tileFont.Dispose();
            _avFont.Dispose();
            _centerFmt.Dispose();
            _surfaceGfx?.Dispose();
            _surfaceBmp?.Dispose();
            if (_hdcMem != IntPtr.Zero)
            {
                if (_hOldBmp != IntPtr.Zero) Win32.SelectObject(_hdcMem, _hOldBmp);
                if (_hDib != IntPtr.Zero) Win32.DeleteObject(_hDib);
                Win32.DeleteDC(_hdcMem);
                _hdcMem = _hDib = _hOldBmp = _pBits = IntPtr.Zero;
            }
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("user32.dll")] private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
