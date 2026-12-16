using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

internal enum ToolbarFlyoutKind
{
    UserMenu,
    Performance,
    Network,
    Bluetooth,
    Media,
    QuickSettings,
    Calendar,
    PowerMenu
}

/// <summary>
/// Unified flat per-pixel alpha popover matching a clean modern shell design system:
/// soft ambient shadow, flat surface (no heavy neon borders), 20% accent hover wash,
/// dedicated User Menu, Telemetry, Network, Bluetooth, Media, Quick Settings, Calendar, and 3x2 Power Menu popups.
/// </summary>
internal sealed unsafe class ToolbarFlyoutForm : Form
{
    private sealed class HitBox
    {
        public string Id = "";
        public RectangleF Bounds;
        public Action? OnClick;
    }

    private readonly WonderToolbarConfig _cfg;
    private readonly ToolbarSystemMonitor _monitor;
    private readonly ToolbarFlyoutKind _kind;
    private readonly bool _openUpward;
    private readonly Action _onClosed;
    private readonly Action _onStateChanged;

    private const int ShadowPad = 14;
    private readonly int _panelW;
    private readonly int _panelH;
    private readonly int _surfW;
    private readonly int _surfH;

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;

    private readonly List<HitBox> _hits = [];
    private RectangleF _volSliderRect;
    private bool _draggingVol;
    private string _hoveredId = "";
    private string _copiedFeedback = "";
    private DateTime _calMonth = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    private DateTime _selectedDate = DateTime.Today;

    private float _openAnim;
    private readonly ManualResetEventSlim _animWake = new(true);
    private readonly CancellationTokenSource _animCts = new();
    private bool _disposed;
    private Thread? _vsyncThread;
    private int _frameQueued;
    private long _lastFrameTs = Stopwatch.GetTimestamp();
    private readonly System.Windows.Forms.Timer _liveRefreshTimer;

    private readonly Font _titleFont = new("Segoe UI Semibold", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _sectionFont = new("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _valFont = new("Segoe UI", 15.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _itemFont = new("Segoe UI Semibold", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _textFont = new("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _subFont = new("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _avatarBigFont = new("Segoe UI", 26f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _avatarMedFont = new("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly StringFormat _centerFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private readonly StringFormat _leftFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private readonly StringFormat _rightFmt = new() { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

    public ToolbarFlyoutKind Kind => _kind;

    public ToolbarFlyoutForm(
        WonderToolbarConfig cfg,
        ToolbarSystemMonitor monitor,
        ToolbarFlyoutKind kind,
        Point anchorScreenPt,
        bool openUpward,
        Action onStateChanged,
        Action onClosed)
    {
        _cfg = cfg;
        _monitor = monitor;
        _kind = kind;
        _openUpward = openUpward;
        _onStateChanged = onStateChanged;
        _onClosed = onClosed;

        (_panelW, _panelH) = kind switch
        {
            ToolbarFlyoutKind.UserMenu      => (332, 326),
            ToolbarFlyoutKind.Performance   => (304, 328),
            ToolbarFlyoutKind.Network       => (300, 232),
            ToolbarFlyoutKind.Bluetooth     => (300, 200),
            ToolbarFlyoutKind.Media         => (300, 250),
            ToolbarFlyoutKind.QuickSettings => (304, 344),
            ToolbarFlyoutKind.Calendar      => (300, 324),
            ToolbarFlyoutKind.PowerMenu     => (348, 326),
            _                               => (300, 280)
        };
        _surfW = _panelW + ShadowPad * 2;
        _surfH = _panelH + ShadowPad * 2 + 8;

        Text = $"Wonder Widgets - {kind}";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(_surfW, _surfH);
        KeyPreview = true;

        var scr = Screen.PrimaryScreen!.Bounds;
        int x = Math.Clamp(anchorScreenPt.X - _surfW / 2, scr.Left + 4, scr.Right - _surfW - 4);
        int y = openUpward
            ? Math.Max(scr.Top + 4, anchorScreenPt.Y - _panelH - ShadowPad - 4)
            : Math.Min(scr.Bottom - _surfH - 4, anchorScreenPt.Y - ShadowPad + 2);
        Location = new Point(x, y);

        CreateSurface(_surfW, _surfH);

        _liveRefreshTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _liveRefreshTimer.Tick += (_, _) =>
        {
            if (IsDisposed) return;
            if (_kind is ToolbarFlyoutKind.Performance or ToolbarFlyoutKind.Network)
                _monitor.Refresh(true, true, true, true, false, false, false, false);
            else if (_kind == ToolbarFlyoutKind.Media)
                _monitor.Refresh(false, false, false, false, false, true, false, true);
            else if (_kind == ToolbarFlyoutKind.QuickSettings)
                _monitor.Refresh(false, false, false, true, true, true, false, false);
            RenderAndCommit();
        };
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
        if (_kind is ToolbarFlyoutKind.Performance or ToolbarFlyoutKind.Network)
            _monitor.Refresh(true, true, true, true, false, false, false, false);
        else if (_kind == ToolbarFlyoutKind.Media)
            _monitor.Refresh(false, false, false, false, false, true, false, true);
        else if (_kind == ToolbarFlyoutKind.QuickSettings)
            _monitor.Refresh(false, false, false, true, true, true, false, false);

        _lastFrameTs = Stopwatch.GetTimestamp();
        RenderAndCommit();
        _liveRefreshTimer.Start();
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
                DwmFlush();
                if (Interlocked.CompareExchange(ref _frameQueued, 1, 0) == 0)
                {
                    try
                    {
                        if (!IsDisposed && IsHandleCreated) BeginInvoke(StepOpenAnim);
                        else Interlocked.Exchange(ref _frameQueued, 0);
                    }
                    catch
                    {
                        Interlocked.Exchange(ref _frameQueued, 0);
                        break;
                    }
                }
            }
        })
        {
            IsBackground = true,
            Name = "WonderToolbar.FlyoutVSync"
        };
        _vsyncThread.Start();
    }

    private void StepOpenAnim()
    {
        Interlocked.Exchange(ref _frameQueued, 0);
        if (IsDisposed || !IsHandleCreated) return;
        long now = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((now - _lastFrameTs) / (double)Stopwatch.Frequency), 0.001f, 0.05f);
        _lastFrameTs = now;

        _openAnim = MathF.Min(1f, _openAnim + dt * 7.5f);
        RenderAndCommit();
        if (_openAnim >= 1f) _animWake.Reset();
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

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && !_volSliderRect.IsEmpty && RectangleF.Inflate(_volSliderRect, 6f, 10f).Contains(e.Location))
        {
            _draggingVol = true;
            ApplyVolumeFromX(e.X);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_draggingVol)
        {
            ApplyVolumeFromX(e.X);
            return;
        }

        string nextHov = "";
        for (int i = 0; i < _hits.Count; i++)
        {
            if (_hits[i].Bounds.Contains(e.Location)) { nextHov = _hits[i].Id; break; }
        }
        bool overVol = !_volSliderRect.IsEmpty && RectangleF.Inflate(_volSliderRect, 6f, 10f).Contains(e.Location);
        if (nextHov != _hoveredId)
        {
            _hoveredId = nextHov;
            Cursor = (!string.IsNullOrEmpty(_hoveredId) || overVol) ? Cursors.Hand : Cursors.Default;
            RenderAndCommit();
        }
        else if (overVol && Cursor != Cursors.Hand)
        {
            Cursor = Cursors.Hand;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_draggingVol) { _draggingVol = false; return; }
        if (e.Button != MouseButtons.Left) return;
        _hits.FirstOrDefault(h => h.Bounds.Contains(e.Location))?.OnClick?.Invoke();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_kind is ToolbarFlyoutKind.Media or ToolbarFlyoutKind.QuickSettings)
        {
            _monitor.AdjustVolume(e.Delta > 0 ? 4 : -4);
            _onStateChanged();
            RenderAndCommit();
        }
    }

    private void ApplyVolumeFromX(int mouseX)
    {
        if (_volSliderRect.Width <= 1f) return;
        float frac = Math.Clamp((mouseX - _volSliderRect.X) / _volSliderRect.Width, 0f, 1f);
        _monitor.SetVolumePct((int)MathF.Round(frac * 100f));
        _onStateChanged();
        RenderAndCommit();
    }

    private void RenderAndCommit()
    {
        if (_surfaceGfx == null || _pBits == IntPtr.Zero || IsDisposed || !IsHandleCreated) return;

        new Span<byte>((void*)_pBits, _surfW * _surfH * 4).Clear();
        _hits.Clear();
        _volSliderRect = RectangleF.Empty;

        var g = _surfaceGfx;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        float ease = 1f - MathF.Pow(1f - _openAnim, 3f);
        float slideY = (1f - ease) * (_openUpward ? 10f : -10f);
        float px = ShadowPad;
        float py = ShadowPad + 4f + slideY;
        var panelR = new RectangleF(px, py, _panelW, _panelH);

        Color bg = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color surface = Color.FromArgb((int)(246 * ease), Math.Min(255, bg.R + 6), Math.Min(255, bg.G + 8), Math.Min(255, bg.B + 7));
        Color subSurface = Color.FromArgb((int)(246 * ease), Math.Min(255, bg.R + 16), Math.Min(255, bg.G + 20), Math.Min(255, bg.B + 18));
        Color text = Color.FromArgb((int)(248 * ease), WonderTheme.FromHex(_cfg.TextColor, 255));
        Color muted = Color.FromArgb((int)(210 * ease), WonderTheme.FromHex(_cfg.MutedColor, 255));
        Color accent = Color.FromArgb((int)(255 * ease), WonderTheme.FromHex(_cfg.AccentColor, 255));
        Color divider = Color.FromArgb((int)(46 * ease), muted);

        // Soft elevation drop shadow (--shadow-m)
        for (int s = 4; s >= 1; s--)
        {
            float sp = s * 3.0f;
            int sa = Math.Clamp((int)(28 * ease * (1f - s / 5f)), 2, 28);
            using var spath = WonderTheme.RoundRect(new RectangleF(px - sp * 0.7f, py - sp * 0.3f + 3f, _panelW + sp * 1.4f, _panelH + sp * 1.1f), 10f + sp * 0.35f);
            using var sbr = new SolidBrush(Color.FromArgb(sa, 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        // Flat sleek borderless popover container (.slu-std-popover)
        using (var path = WonderTheme.RoundRect(panelR, 10f))
        {
            using var br = new SolidBrush(surface);
            g.FillPath(br, path);
            using var rim = new Pen(Color.FromArgb((int)(18 * ease), 255, 255, 255), 1f);
            g.DrawPath(rim, path);
        }

        switch (_kind)
        {
            case ToolbarFlyoutKind.UserMenu:
                DrawUserMenu(g, panelR, subSurface, text, muted, accent, divider, ease);
                break;
            case ToolbarFlyoutKind.Performance:
                DrawPerformance(g, panelR, subSurface, text, muted, accent, divider, ease);
                break;
            case ToolbarFlyoutKind.Network:
                DrawNetwork(g, panelR, subSurface, text, muted, accent, divider, ease);
                break;
            case ToolbarFlyoutKind.Bluetooth:
                DrawBluetooth(g, panelR, subSurface, text, muted, accent, divider, ease);
                break;
            case ToolbarFlyoutKind.Media:
                DrawMedia(g, panelR, subSurface, text, muted, accent, divider, ease);
                break;
            case ToolbarFlyoutKind.QuickSettings:
                DrawQuickSettings(g, panelR, subSurface, text, muted, accent, divider, ease);
                break;
            case ToolbarFlyoutKind.Calendar:
                DrawCalendar(g, panelR, subSurface, text, muted, accent, divider, ease);
                break;
            case ToolbarFlyoutKind.PowerMenu:
                DrawPowerMenu(g, panelR, subSurface, text, muted, accent, divider, ease);
                break;
        }

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        var ptDst = new Win32.POINT { X = Left, Y = Top };
        var size = new Win32.SIZE { CX = _surfW, CY = _surfH };
        var ptSrc = new Win32.POINT { X = 0, Y = 0 };
        var blend = new Win32.BLENDFUNCTION
        {
            BlendOp = Win32.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = Win32.AC_SRC_ALPHA
        };
        Win32.UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref size, _hdcMem, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);
    }

    // ---- 1. User Menu (.user-popup) ----
    private void DrawUserMenu(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 14f, w = p.Width - 28f, y = p.Y + 14f;
        string user = Environment.UserName;
        string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();

        // 68x68 avatar with overlaid mini Settings (bottom-left) & Lock (bottom-right) circular buttons
        var avR = new RectangleF(x, y, 68f, 68f);
        using (var ab = new SolidBrush(subSurface)) g.FillEllipse(ab, avR);
        using (var at = new SolidBrush(accent)) g.DrawString(initial, _avatarBigFont, at, avR, _centerFmt);

        var setBtn = new RectangleF(avR.X - 3f, avR.Bottom - 23f, 24f, 24f);
        var lockBtn = new RectangleF(avR.Right - 21f, avR.Bottom - 23f, 24f, 24f);
        DrawMiniCornerBadge(g, setBtn, "usr-set", subSurface, text, accent, ease, () => { Close(); TryStart("ms-settings:yourinfo", ""); });
        DrawMiniCornerBadge(g, lockBtn, "usr-lock", subSurface, text, accent, ease, () => { Close(); LockWorkStation(); });

        using (var ub = new SolidBrush(text)) g.DrawString(user, _titleFont, ub, x + 82f, y + 16f);
        using (var mb = new SolidBrush(muted)) g.DrawString(Environment.MachineName, _textFont, mb, x + 82f, y + 36f);

        y += 82f;
        using (var sep = new Pen(divider, 1f)) g.DrawLine(sep, x, y, x + w, y);
        y += 10f;

        using (var lb = new SolidBrush(muted)) g.DrawString("USER DIRECTORIES", _sectionFont, lb, x + 4f, y);
        y += 22f;

        (string id, string label, Environment.SpecialFolder folder)[] dirs =
        [
            ("dir-desk", "Desktop",   Environment.SpecialFolder.Desktop),
            ("dir-docs", "Documents", Environment.SpecialFolder.MyDocuments),
            ("dir-dl",   "Downloads", Environment.SpecialFolder.UserProfile),
            ("dir-pics", "Pictures",  Environment.SpecialFolder.MyPictures),
            ("dir-mus",  "Music",     Environment.SpecialFolder.MyMusic)
        ];

        foreach (var (id, label, folder) in dirs)
        {
            var r = new RectangleF(x, y, w, 34f);
            bool hov = _hoveredId == id;
            if (hov) DrawHoverOverlay(g, r, 6f, accent, ease);
            DrawFolderGlyph(g, r.X + 10f, r.Y + 11f, hov ? accent : muted);
            using (var tb = new SolidBrush(text))
                g.DrawString(label, _itemFont, tb, new RectangleF(r.X + 34f, r.Y, r.Width - 60f, r.Height), _leftFmt);
            using (var cb = new SolidBrush(muted))
                g.DrawString("›", _itemFont, cb, new RectangleF(r.X, r.Y, r.Width - 10f, r.Height), _rightFmt);

            string targetPath = id == "dir-dl"
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                : Environment.GetFolderPath(folder);
            _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = () => { Close(); TryStart("explorer.exe", targetPath); } });
            y += 37f;
        }
    }

    private void DrawMiniCornerBadge(Graphics g, RectangleF r, string id, Color bg, Color text, Color accent, float ease, Action onClick)
    {
        bool hov = _hoveredId == id;
        using (var br = new SolidBrush(hov ? Color.FromArgb((int)(220 * ease), accent) : bg))
            g.FillEllipse(br, r);
        using var pen = new Pen(Color.FromArgb((int)(255 * ease), 14, 18, 16), 2f);
        g.DrawEllipse(pen, r);

        Color ic = hov ? Color.FromArgb((int)(255 * ease), 10, 14, 11) : text;
        using var ipen = new Pen(ic, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (id == "usr-lock")
        {
            g.DrawArc(ipen, cx - 2.4f, cy - 4.8f, 4.8f, 4.8f, 180, 180);
            g.DrawRectangle(ipen, cx - 3.6f, cy - 1.5f, 7.2f, 5.2f);
        }
        else
        {
            g.DrawEllipse(ipen, cx - 1.8f, cy - 1.8f, 3.6f, 3.6f);
            g.DrawEllipse(ipen, cx - 4.2f, cy - 4.2f, 8.4f, 8.4f);
        }
        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
    }

    // ---- 2. Performance Telemetry ----
    private void DrawPerformance(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        using (var tb = new SolidBrush(muted)) g.DrawString("SYSTEM PERFORMANCE", _sectionFont, tb, x + 2f, y);
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string upStr = up.Days > 0 ? $"Up {up.Days}d {up.Hours}h" : $"Up {up.Hours}h {up.Minutes}m";
        using (var mb = new SolidBrush(muted)) g.DrawString(upStr, _subFont, mb, new RectangleF(x, y - 1f, w, 16f), _rightFmt);
        y += 22f;

        var cpuR = new RectangleF(x, y, w, 86f);
        FillRound(g, cpuR, 8f, subSurface);
        using (var mb = new SolidBrush(muted)) g.DrawString("CPU", _sectionFont, mb, cpuR.X + 10f, cpuR.Y + 8f);
        using (var vb = new SolidBrush(text)) g.DrawString($"{s.CpuPct}%", _valFont, vb, new RectangleF(cpuR.X, cpuR.Y + 4f, cpuR.Width - 10f, 24f), _rightFmt);
        DrawSparkline(g, new RectangleF(cpuR.X + 10f, cpuR.Y + 30f, cpuR.Width - 20f, 46f), s.CpuHistory, s.HistoryHead, s.HistoryCount, accent, ease);
        y += 94f;

        var ramR = new RectangleF(x, y, w, 88f);
        FillRound(g, ramR, 8f, subSurface);
        using (var mb = new SolidBrush(muted)) g.DrawString($"MEMORY  {s.RamUsedGb:0.0} / {s.RamTotalGb:0.0} GB", _sectionFont, mb, ramR.X + 10f, ramR.Y + 8f);
        using (var vb = new SolidBrush(text)) g.DrawString($"{s.RamPct}%", _valFont, vb, new RectangleF(ramR.X, ramR.Y + 4f, ramR.Width - 10f, 24f), _rightFmt);
        DrawSparkline(g, new RectangleF(ramR.X + 10f, ramR.Y + 30f, ramR.Width - 20f, 48f), s.RamHistory, s.HistoryHead, s.HistoryCount, accent, ease);
        y += 96f;

        var netR = new RectangleF(x, y, w, 46f);
        FillRound(g, netR, 8f, subSurface);
        using (var mb = new SolidBrush(muted)) g.DrawString("NETWORK", _sectionFont, mb, netR.X + 10f, netR.Y + 6f);
        using (var db = new SolidBrush(text)) g.DrawString($"↓ {ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}", _itemFont, db, netR.X + 10f, netR.Y + 23f);
        using (var ub = new SolidBrush(muted)) g.DrawString($"↑ {ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}", _itemFont, ub, netR.X + 144f, netR.Y + 23f);
        y += 56f;

        float bw = (w - 8f) * 0.5f;
        DrawFlatButton(g, new RectangleF(x, y, bw, 32f), "Task Manager", "perf-tm", subSurface, text, accent, ease, () => { Close(); TryStart("taskmgr.exe", ""); });
        DrawFlatButton(g, new RectangleF(x + bw + 8f, y, bw, 32f), "Trim RAM", "perf-trim", subSurface, text, accent, ease, () => { Win32.TrimWorkingSet(compact: true); RenderAndCommit(); });
    }

    // ---- 3. Network Popup (.network-popup) ----
    private void DrawNetwork(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        var hdrR = new RectangleF(x, y, w, 38f);
        FillRound(g, hdrR, 7f, subSurface);
        using (var tb = new SolidBrush(text)) g.DrawString(s.IsWifi ? "Wi-Fi" : "Ethernet", _itemFont, tb, hdrR.X + 12f, hdrR.Y + 11f);
        using (var sb = new SolidBrush(s.NetConnected ? accent : Color.FromArgb((int)(235 * ease), 248, 113, 113)))
            g.DrawString(s.NetConnected ? "Connected" : "Offline", _itemFont, sb, new RectangleF(hdrR.X, hdrR.Y, hdrR.Width - 12f, hdrR.Height), _rightFmt);
        y += 48f;

        using (var lb = new SolidBrush(muted)) g.DrawString("ADAPTER", _sectionFont, lb, x + 4f, y);
        y += 20f;

        var adR = new RectangleF(x, y, w, 62f);
        bool adHov = _hoveredId == "net-copy";
        if (adHov) DrawHoverOverlay(g, adR, 7f, accent, ease);
        string adapter = string.IsNullOrWhiteSpace(s.AdapterName) ? "No active adapter" : s.AdapterName;
        string ipText = !string.IsNullOrEmpty(_copiedFeedback) ? _copiedFeedback : (string.IsNullOrWhiteSpace(s.LocalIp) ? "No IPv4" : $"IP: {s.LocalIp}  (click to copy)");
        using (var tb = new SolidBrush(text)) g.DrawString(adapter, _itemFont, tb, new RectangleF(adR.X + 10f, adR.Y + 7f, adR.Width - 20f, 18f), _leftFmt);
        using (var mb = new SolidBrush(muted)) g.DrawString(ipText, _subFont, mb, new RectangleF(adR.X + 10f, adR.Y + 26f, adR.Width - 20f, 16f), _leftFmt);
        using (var rb = new SolidBrush(muted)) g.DrawString($"↓ {ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}    ↑ {ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}", _subFont, rb, adR.X + 10f, adR.Y + 43f);
        _hits.Add(new HitBox
        {
            Id = "net-copy",
            Bounds = adR,
            OnClick = () =>
            {
                if (!string.IsNullOrWhiteSpace(s.LocalIp))
                {
                    try { Clipboard.SetText(s.LocalIp); _copiedFeedback = $"Copied {s.LocalIp}"; RenderAndCommit(); } catch { }
                }
            }
        });

        y += 72f;
        using (var sep = new Pen(divider, 1f)) g.DrawLine(sep, x, y, x + w, y);
        y += 10f;

        DrawFlatButton(g, new RectangleF(x, y, w, 34f), "Network & Internet Settings", "net-set", subSurface, text, accent, ease, () => { Close(); ToolbarSystemMonitor.OpenNetworkSettings(); });
    }

    // ---- 4. Bluetooth Popup (.bluetooth-popup) ----
    private void DrawBluetooth(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        var hdrR = new RectangleF(x, y, w, 38f);
        FillRound(g, hdrR, 7f, subSurface);
        using (var tb = new SolidBrush(text)) g.DrawString("Bluetooth", _itemFont, tb, hdrR.X + 12f, hdrR.Y + 11f);
        using (var sb = new SolidBrush(accent)) g.DrawString("Ready", _subFont, sb, new RectangleF(hdrR.X, hdrR.Y, hdrR.Width - 12f, hdrR.Height), _rightFmt);
        y += 48f;

        using (var lb = new SolidBrush(muted)) g.DrawString("DEVICES & SETTINGS", _sectionFont, lb, x + 4f, y);
        y += 20f;

        (string id, string label, string uri)[] rows =
        [
            ("bt-main", "Bluetooth & Devices", "ms-settings:bluetooth"),
            ("bt-aud",  "Audio Output Devices", "ms-settings:sound")
        ];
        foreach (var (id, label, uri) in rows)
        {
            var r = new RectangleF(x, y, w, 34f);
            if (_hoveredId == id) DrawHoverOverlay(g, r, 6f, accent, ease);
            using (var tb = new SolidBrush(text)) g.DrawString(label, _itemFont, tb, new RectangleF(r.X + 10f, r.Y, r.Width - 30f, r.Height), _leftFmt);
            using (var cb = new SolidBrush(muted)) g.DrawString("›", _itemFont, cb, new RectangleF(r.X, r.Y, r.Width - 10f, r.Height), _rightFmt);
            string captured = uri;
            _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = () => { Close(); TryStart(captured, ""); } });
            y += 38f;
        }

        y += 4f;
        DrawFlatButton(g, new RectangleF(x, y, w, 32f), "Pair New Device", "bt-pair", subSurface, text, accent, ease, () => { Close(); TryStart("ms-settings:bluetooth", ""); });
    }

    // ---- 5. Media & Volume Popup (.media-popup) ----
    private void DrawMedia(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        using (var lb = new SolidBrush(muted)) g.DrawString("VOLUME", _sectionFont, lb, x + 2f, y);
        y += 20f;
        DrawVolumeRow(g, new RectangleF(x, y, w, 30f), text, muted, accent, ease);
        y += 38f;

        using (var lb = new SolidBrush(muted)) g.DrawString("MEDIA SESSIONS", _sectionFont, lb, x + 2f, y);
        y += 20f;

        // .media-session card
        var msR = new RectangleF(x, y, w, 100f);
        FillRound(g, msR, 8f, subSurface);

        // 40x40 thumbnail badge
        var artR = new RectangleF(msR.X + 10f, msR.Y + 10f, 40f, 40f);
        FillRound(g, artR, 6f, Color.FromArgb((int)(42 * ease), accent));
        using (var mb = new SolidBrush(accent)) g.DrawString("♪", _titleFont, mb, artR, _centerFmt);

        string title = string.IsNullOrWhiteSpace(s.MediaTitle) ? "No Active Media" : s.MediaTitle;
        string artist = string.IsNullOrWhiteSpace(s.MediaArtist) ? (s.MediaPlaying ? "Playing" : "Idle") : s.MediaArtist;
        using (var tb = new SolidBrush(text)) g.DrawString(title, _itemFont, tb, new RectangleF(artR.Right + 10f, msR.Y + 11f, msR.Width - 68f, 18f), _leftFmt);
        using (var ab = new SolidBrush(muted)) g.DrawString(artist, _subFont, ab, new RectangleF(artR.Right + 10f, msR.Y + 30f, msR.Width - 68f, 16f), _leftFmt);

        // Centered Prev / Play-Pause / Next buttons
        float by = msR.Y + 60f, cx = msR.X + msR.Width * 0.5f;
        DrawMediaTransportBtn(g, new RectangleF(cx - 56f, by, 32f, 30f), "m-prev", text, accent, ease, () => { ToolbarSystemMonitor.SendMediaPrev(); _monitor.Refresh(false, false, false, false, false, false, false, true); _onStateChanged(); });
        DrawMediaTransportBtn(g, new RectangleF(cx - 16f, by, 32f, 30f), "m-play", text, accent, ease, () => { ToolbarSystemMonitor.SendMediaPlayPause(); s.MediaPlaying = !s.MediaPlaying; _onStateChanged(); RenderAndCommit(); });
        DrawMediaTransportBtn(g, new RectangleF(cx + 24f, by, 32f, 30f), "m-next", text, accent, ease, () => { ToolbarSystemMonitor.SendMediaNext(); _monitor.Refresh(false, false, false, false, false, false, false, true); _onStateChanged(); });

        y += 110f;
        using (var sep = new Pen(divider, 1f)) g.DrawLine(sep, x, y, x + w, y);
        y += 8f;
        DrawFlatButton(g, new RectangleF(x, y, w, 32f), "Volume Mixer", "m-mix", subSurface, text, accent, ease, () => { Close(); TryStart("ms-settings:apps-volume", ""); });
    }

    private void DrawMediaTransportBtn(Graphics g, RectangleF r, string id, Color text, Color accent, float ease, Action onClick)
    {
        if (_hoveredId == id) DrawHoverOverlay(g, r, 6f, accent, ease);
        using var br = new SolidBrush(text);
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (id == "m-play")
        {
            if (_monitor.Current.MediaPlaying)
            {
                g.FillRectangle(br, cx - 4.2f, cy - 5.5f, 2.8f, 11f);
                g.FillRectangle(br, cx + 1.4f, cy - 5.5f, 2.8f, 11f);
            }
            else g.FillPolygon(br, [new PointF(cx - 4f, cy - 6f), new PointF(cx + 6f, cy), new PointF(cx - 4f, cy + 6f)]);
        }
        else if (id == "m-prev")
        {
            g.FillRectangle(br, cx - 5.5f, cy - 4.5f, 2f, 9f);
            g.FillPolygon(br, [new PointF(cx + 5f, cy - 5f), new PointF(cx - 2.5f, cy), new PointF(cx + 5f, cy + 5f)]);
        }
        else
        {
            g.FillPolygon(br, [new PointF(cx - 5f, cy - 5f), new PointF(cx + 2.5f, cy), new PointF(cx - 5f, cy + 5f)]);
            g.FillRectangle(br, cx + 3.5f, cy - 4.5f, 2f, 9f);
        }
        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
    }

    // ---- 6. Quick Settings (.quick-settings: 2-column 76px tall radio tiles + slider row + footer) ----
    private void DrawQuickSettings(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        (string id, string label, bool active, Action act)[] tiles =
        [
            ("qs-net",  s.IsWifi ? "Wi-Fi" : "Ethernet", s.NetConnected, () => { Close(); ToolbarSystemMonitor.OpenNetworkSettings(); }),
            ("qs-bt",   "Bluetooth",   false,      () => { Close(); ToolbarSystemMonitor.OpenBluetoothSettings(); }),
            ("qs-aud",  s.IsMuted ? "Muted" : "Sound On", !s.IsMuted, () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); }),
            ("qs-nl",   "Night Light", false,      () => { Close(); TryStart("ms-settings:nightlight", ""); }),
            ("qs-snip", "Screenshot",  false,      () => { Close(); ToolbarSystemMonitor.TriggerScreenshotSnip(); }),
            ("qs-set",  "All Settings", false,     () => { Close(); TryStart("ms-settings:", ""); })
        ];

        float tileW = (w - 8f) * 0.5f;
        const float tileH = 74f;
        for (int i = 0; i < tiles.Length; i++)
        {
            int col = i % 2, row = i / 2;
            var tr = new RectangleF(x + col * (tileW + 8f), y + row * (tileH + 8f), tileW, tileH);
            var t = tiles[i];
            bool hov = _hoveredId == t.id;

            Color fill = t.active
                ? Color.FromArgb((int)((hov ? 235 : 215) * ease), accent)
                : (hov ? Color.FromArgb((int)(52 * ease), accent) : subSurface);
            FillRound(g, tr, 8f, fill);

            Color fg = t.active ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text;
            DrawQuickIcon(g, t.id, new RectangleF(tr.X + (tr.Width - 18f) * 0.5f, tr.Y + 16f, 18f, 18f), fg);
            using (var lb = new SolidBrush(fg))
                g.DrawString(t.label, _itemFont, lb, new RectangleF(tr.X + 6f, tr.Y + 42f, tr.Width - 12f, 20f), _centerFmt);

            _hits.Add(new HitBox { Id = t.id, Bounds = tr, OnClick = t.act });
        }

        y += 3 * (tileH + 8f) + 6f;
        DrawVolumeRow(g, new RectangleF(x, y, w, 30f), text, muted, accent, ease);
        y += 38f;

        // Footer: Battery status on left + Settings on right
        string batInfo = s.HasBattery ? $"Battery {s.BatteryPct}%{(s.IsCharging ? " • Charging" : "")}" : "AC Power";
        using (var mb = new SolidBrush(muted)) g.DrawString(batInfo, _subFont, mb, new RectangleF(x + 2f, y, w - 90f, 26f), _leftFmt);
        DrawFlatButton(g, new RectangleF(x + w - 82f, y, 82f, 26f), "Settings", "qs-foot", subSurface, text, accent, ease, () => { Close(); TryStart("ms-settings:", ""); });
    }

    // ---- 7. Calendar Popup (.calendar-popup) ----
    private void DrawCalendar(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;
        DateTime now = DateTime.Now;

        // .calendar-header: clickable Month Year on left, prev/next on right
        var titleR = new RectangleF(x, y, w - 64f, 28f);
        if (_hoveredId == "cal-today") DrawHoverOverlay(g, titleR, 6f, accent, ease);
        using (var tb = new SolidBrush(text))
            g.DrawString(_calMonth.ToString("MMMM yyyy", CultureInfo.CurrentCulture), _titleFont, tb, new RectangleF(titleR.X + 6f, titleR.Y, titleR.Width - 8f, titleR.Height), _leftFmt);
        _hits.Add(new HitBox { Id = "cal-today", Bounds = titleR, OnClick = () => { _calMonth = new DateTime(now.Year, now.Month, 1); _selectedDate = now.Date; RenderAndCommit(); } });

        var prevR = new RectangleF(x + w - 58f, y, 26f, 26f);
        var nextR = new RectangleF(x + w - 28f, y, 26f, 26f);
        DrawFlatButton(g, prevR, "‹", "cal-prev", subSurface, text, accent, ease, () => { _calMonth = _calMonth.AddMonths(-1); RenderAndCommit(); });
        DrawFlatButton(g, nextR, "›", "cal-next", subSurface, text, accent, ease, () => { _calMonth = _calMonth.AddMonths(1); RenderAndCommit(); });
        y += 38f;

        string[] days = ["Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"];
        float colW = w / 7f;
        using (var mb = new SolidBrush(muted))
        {
            for (int c = 0; c < 7; c++)
                g.DrawString(days[c], _itemFont, mb, new RectangleF(x + c * colW, y, colW, 20f), _centerFmt);
        }
        y += 24f;

        int firstDow = (int)_calMonth.DayOfWeek;
        DateTime gridStart = _calMonth.AddDays(-firstDow);
        const float cellH = 34f;

        for (int row = 0; row < 6; row++)
        {
            for (int col = 0; col < 7; col++)
            {
                DateTime day = gridStart.AddDays(row * 7 + col);
                bool inMonth = day.Month == _calMonth.Month;
                bool isToday = day.Date == now.Date;
                bool isSel = day.Date == _selectedDate.Date;
                string cid = $"d:{day:yyyyMMdd}";
                var cr = new RectangleF(x + col * colW + 2f, y + row * cellH + 2f, colW - 4f, cellH - 4f);

                if (isSel)
                {
                    FillRound(g, cr, 6f, accent);
                    using var st = new SolidBrush(Color.FromArgb((int)(255 * ease), 12, 16, 13));
                    g.DrawString(day.Day.ToString(), _itemFont, st, cr, _centerFmt);
                }
                else
                {
                    if (_hoveredId == cid) DrawHoverOverlay(g, cr, 6f, accent, ease);
                    Color fg = isToday ? accent : (inMonth ? text : Color.FromArgb((int)(90 * ease), muted));
                    using var dt = new SolidBrush(fg);
                    g.DrawString(day.Day.ToString(), isToday ? _itemFont : _textFont, dt, cr, _centerFmt);
                }
                DateTime captured = day;
                _hits.Add(new HitBox { Id = cid, Bounds = cr, OnClick = () => { _selectedDate = captured; RenderAndCommit(); } });
            }
        }

        y += 6 * cellH + 8f;
        using (var sep = new Pen(divider, 1f)) g.DrawLine(sep, x, y, x + w, y);
        y += 8f;
        using (var tb = new SolidBrush(muted))
            g.DrawString(now.ToString("dddd, MMM d  •  hh:mm:ss tt"), _subFont, tb, new RectangleF(x, y, w, 20f), _centerFmt);
    }

    // ---- 8. Power Menu (.power-popup: 48px user header + separator + 3x2 96x96 tile grid) ----
    private void DrawPowerMenu(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 18f, w = p.Width - 36f, y = p.Y + 18f;
        string user = Environment.UserName;
        string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();

        var avR = new RectangleF(x, y, 48f, 48f);
        using (var ab = new SolidBrush(subSurface)) g.FillEllipse(ab, avR);
        using (var at = new SolidBrush(accent)) g.DrawString(initial, _avatarMedFont, at, avR, _centerFmt);

        using (var tb = new SolidBrush(text)) g.DrawString($"See you soon, {user}", _titleFont, tb, x + 60f, y + 6f);
        using (var mb = new SolidBrush(muted)) g.DrawString(Environment.MachineName, _subFont, mb, x + 60f, y + 27f);

        y += 62f;
        using (var sep = new Pen(divider, 1f)) g.DrawLine(sep, x, y, x + w, y);
        y += 16f;

        (string id, string label, bool danger, Action act)[] tiles =
        [
            ("pm-lock",    "Lock",         false, () => LockWorkStation()),
            ("pm-sleep",   "Sleep",        false, () => SetSuspendState(false, false, false)),
            ("pm-signout", "Sign Out",     false, () => ExitWindowsEx(0, 0)),
            ("pm-tm",      "Task Mgr",     false, () => TryStart("taskmgr.exe", "")),
            ("pm-restart", "Restart",      false, () => TryStart("shutdown.exe", "/r /t 0")),
            ("pm-shut",    "Shut Down",    true,  () => TryStart("shutdown.exe", "/s /t 0"))
        ];

        const float gap = 12f;
        float tileSz = (w - gap * 2f) / 3f; // ~96px square tiles
        for (int i = 0; i < tiles.Length; i++)
        {
            int col = i % 3, row = i / 3;
            var t = tiles[i];
            bool hov = _hoveredId == t.id;
            var tr = new RectangleF(x + col * (tileSz + gap), y + row * (tileSz + gap) - (hov ? 2f : 0f), tileSz, tileSz);

            Color fill = hov
                ? (t.danger ? Color.FromArgb((int)(65 * ease), 239, 68, 68) : Color.FromArgb((int)(52 * ease), accent))
                : Color.FromArgb((int)(26 * ease), accent);
            FillRound(g, tr, 10f, fill);

            Color ic = t.danger && hov ? Color.FromArgb((int)(255 * ease), 252, 165, 165) : (hov ? accent : text);
            DrawPowerTileIcon(g, t.id, new RectangleF(tr.X + (tr.Width - 22f) * 0.5f, tr.Y + 22f, 22f, 22f), ic);
            using (var lb = new SolidBrush(text))
                g.DrawString(t.label, _itemFont, lb, new RectangleF(tr.X + 4f, tr.Y + 56f, tr.Width - 8f, 22f), _centerFmt);

            var captured = t.act;
            _hits.Add(new HitBox { Id = t.id, Bounds = tr, OnClick = () => { Close(); try { captured(); } catch { } } });
        }
    }

    // ---- Shared Flat UI Primitives ----

    private void DrawVolumeRow(Graphics g, RectangleF r, Color text, Color muted, Color accent, float ease)
    {
        var s = _monitor.Current;
        var muteR = new RectangleF(r.X, r.Y + 2f, 26f, 26f);
        if (_hoveredId == "vol-mute") DrawHoverOverlay(g, muteR, 6f, accent, ease);
        DrawSpeakerGlyph(g, muteR.X + 6f, muteR.Y + 7f, s.IsMuted || s.VolumePct == 0, s.IsMuted ? muted : text);
        _hits.Add(new HitBox { Id = "vol-mute", Bounds = muteR, OnClick = () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); } });

        var trackR = new RectangleF(r.X + 34f, r.Y + 12f, r.Width - 76f, 5f);
        _volSliderRect = trackR;
        FillRound(g, trackR, 2.5f, Color.FromArgb((int)(45 * ease), 255, 255, 255));

        float frac = s.IsMuted ? 0f : Math.Clamp(s.VolumePct / 100f, 0f, 1f);
        if (frac > 0.005f)
            FillRound(g, new RectangleF(trackR.X, trackR.Y, MathF.Max(5f, trackR.Width * frac), trackR.Height), 2.5f, accent);

        float tx = trackR.X + trackR.Width * frac;
        using (var tb = new SolidBrush(text)) g.FillEllipse(tb, tx - 6f, trackR.Y - 3.5f, 12f, 12f);

        using (var vb = new SolidBrush(muted))
            g.DrawString(s.IsMuted ? "0%" : $"{s.VolumePct}%", _subFont, vb, new RectangleF(r.Right - 36f, r.Y, 36f, r.Height), _rightFmt);
    }

    private void DrawFlatButton(Graphics g, RectangleF r, string label, string id, Color subSurface, Color text, Color accent, float ease, Action onClick)
    {
        bool hov = _hoveredId == id;
        FillRound(g, r, 6f, hov ? Color.FromArgb((int)(54 * ease), accent) : subSurface);
        using (var tb = new SolidBrush(text)) g.DrawString(label, _itemFont, tb, r, _centerFmt);
        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
    }

    private static void DrawHoverOverlay(Graphics g, RectangleF r, float radius, Color accent, float ease) =>
        FillRound(g, r, radius, Color.FromArgb((int)(50 * ease), accent));

    private static void FillRound(Graphics g, RectangleF r, float radius, Color col)
    {
        using var p = WonderTheme.RoundRect(r, radius);
        using var b = new SolidBrush(col);
        g.FillPath(b, p);
    }

    private static void DrawSparkline(Graphics g, RectangleF r, byte[] ring, int head, int count, Color col, float ease)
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
        fillPath.AddLines(pts);
        fillPath.AddLine(pts[^1].X, r.Bottom, pts[0].X, r.Bottom);
        fillPath.CloseFigure();
        using (var fillBr = new LinearGradientBrush(r, Color.FromArgb((int)(65 * ease), col), Color.FromArgb(0, col), 90f))
            g.FillPath(fillBr, fillPath);
        using (var pen = new Pen(Color.FromArgb((int)(225 * ease), col), 1.6f) { LineJoin = LineJoin.Round })
            g.DrawLines(pen, pts);
    }

    private static void DrawFolderGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.35f) { LineJoin = LineJoin.Round };
        g.DrawLines(pen, [new PointF(x, y + 2), new PointF(x + 4.5f, y + 2), new PointF(x + 6, y + 4), new PointF(x + 13, y + 4), new PointF(x + 13, y + 11.5f), new PointF(x, y + 11.5f), new PointF(x, y + 2)]);
    }

    private static void DrawSpeakerGlyph(Graphics g, float x, float y, bool muted, Color c)
    {
        using var pen = new Pen(c, 1.3f) { StartCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPolygon(pen, [new PointF(x + 0.5f, y + 4), new PointF(x + 3.5f, y + 4), new PointF(x + 7, y + 1), new PointF(x + 7, y + 11), new PointF(x + 3.5f, y + 8), new PointF(x + 0.5f, y + 8)]);
        if (muted)
        {
            g.DrawLine(pen, x + 9.2f, y + 4, x + 13, y + 8);
            g.DrawLine(pen, x + 13, y + 4, x + 9.2f, y + 8);
        }
        else g.DrawArc(pen, x + 6.5f, y + 2.5f, 5.5f, 7f, -45, 90);
    }

    private static void DrawQuickIcon(Graphics g, string id, RectangleF r, Color c)
    {
        using var pen = new Pen(c, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        switch (id)
        {
            case "qs-net":
                g.DrawArc(pen, r.X + 1, r.Y + 2, 16, 16, 225, 90);
                g.DrawArc(pen, r.X + 4.5f, r.Y + 5.5f, 9, 9, 225, 90);
                using (var br = new SolidBrush(c)) g.FillEllipse(br, cx - 1.5f, r.Y + 12f, 3f, 3f);
                break;
            case "qs-bt":
                g.DrawLines(pen, [new PointF(r.X + 4, r.Y + 5), new PointF(r.X + 13.5f, r.Y + 12.5f), new PointF(cx, r.Y + 16), new PointF(cx, r.Y + 2), new PointF(r.X + 13.5f, r.Y + 5.5f), new PointF(r.X + 4, r.Y + 13)]);
                break;
            case "qs-aud":
                DrawSpeakerGlyph(g, r.X + 2, r.Y + 3, false, c);
                break;
            case "qs-nl":
                g.DrawArc(pen, r.X + 2.5f, r.Y + 2, 13, 13, 35, 230);
                break;
            case "qs-snip":
                g.DrawRectangle(pen, r.X + 2, r.Y + 3.5f, 14, 11);
                g.DrawLine(pen, cx, r.Y + 1.5f, cx, r.Y + 5.5f);
                break;
            case "qs-set":
                g.DrawEllipse(pen, cx - 3, cy - 3, 6, 6);
                g.DrawEllipse(pen, cx - 7, cy - 7, 14, 14);
                break;
        }
    }

    private static void DrawPowerTileIcon(Graphics g, string id, RectangleF r, Color c)
    {
        using var pen = new Pen(c, 1.85f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        switch (id)
        {
            case "pm-lock":
                g.DrawArc(pen, cx - 5f, r.Y + 1.5f, 10f, 10f, 180, 180);
                g.DrawRectangle(pen, cx - 7.5f, r.Y + 9f, 15f, 11f);
                break;
            case "pm-sleep":
                g.DrawArc(pen, r.X + 3f, r.Y + 2f, 16f, 16f, 35, 225);
                break;
            case "pm-signout":
                g.DrawLines(pen, [new PointF(r.X + 11, r.Y + 2), new PointF(r.X + 3, r.Y + 2), new PointF(r.X + 3, r.Bottom - 2), new PointF(r.X + 11, r.Bottom - 2)]);
                g.DrawLine(pen, r.X + 9, cy, r.Right - 2, cy);
                g.DrawLine(pen, r.Right - 6, cy - 4, r.Right - 2, cy);
                g.DrawLine(pen, r.Right - 6, cy + 4, r.Right - 2, cy);
                break;
            case "pm-tm":
                g.DrawRectangle(pen, r.X + 2, r.Y + 3, 18, 16);
                g.DrawLines(pen, [new PointF(r.X + 4, cy + 1), new PointF(r.X + 8, cy + 1), new PointF(r.X + 10.5f, cy - 4), new PointF(r.X + 13.5f, cy + 4), new PointF(r.X + 18, cy)]);
                break;
            case "pm-restart":
                g.DrawArc(pen, r.X + 2.5f, r.Y + 2.5f, 17f, 17f, 35, 285);
                g.DrawLine(pen, r.Right - 4f, r.Y + 3f, r.Right - 2.5f, r.Y + 8.5f);
                g.DrawLine(pen, r.Right - 8f, r.Y + 7.5f, r.Right - 2.5f, r.Y + 8.5f);
                break;
            case "pm-shut":
                g.DrawArc(pen, r.X + 2.5f, r.Y + 3f, 17f, 17f, -55, 290);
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
            try { _vsyncThread?.Join(120); } catch { }
            _animCts.Dispose();
            _animWake.Dispose();
            _liveRefreshTimer.Stop();
            _liveRefreshTimer.Dispose();
            _titleFont.Dispose();
            _sectionFont.Dispose();
            _valFont.Dispose();
            _itemFont.Dispose();
            _textFont.Dispose();
            _subFont.Dispose();
            _avatarBigFont.Dispose();
            _avatarMedFont.Dispose();
            _centerFmt.Dispose();
            _leftFmt.Dispose();
            _rightFmt.Dispose();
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
