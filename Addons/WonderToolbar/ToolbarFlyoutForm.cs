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
    Performance,
    Calendar,
    AudioMedia,
    QuickControls,
    UserPower
}

/// <summary>
/// Unified per-pixel alpha layered glass flyout for every Fancy Toolbar module.
/// Only one flyout exists at a time and all DIB surfaces are disposed immediately on close
/// so closed flyouts consume zero persistent memory.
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

    private const int ShadowPad = 16;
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
    private DateTime _calMonth = new(DateTime.Now.Year, DateTime.Now.Month, 1);

    private float _openAnim;
    private readonly ManualResetEventSlim _animWake = new(true);
    private readonly CancellationTokenSource _animCts = new();
    private bool _disposed;
    private Thread? _vsyncThread;
    private int _frameQueued;
    private long _lastFrameTs = Stopwatch.GetTimestamp();
    private readonly System.Windows.Forms.Timer _liveRefreshTimer;

    private readonly Font _titleFont = new("Segoe UI Semibold", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _bigFont = new("Segoe UI", 24f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _valFont = new("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _itemFont = new("Segoe UI Semibold", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _subFont = new("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _avatarFont = new("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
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
            ToolbarFlyoutKind.Performance   => (316, 344),
            ToolbarFlyoutKind.Calendar      => (308, 360),
            ToolbarFlyoutKind.AudioMedia    => (304, 242),
            ToolbarFlyoutKind.QuickControls => (312, 316),
            _                               => (248, 304)
        };
        _surfW = _panelW + ShadowPad * 2;
        _surfH = _panelH + ShadowPad * 2 + 12;

        Text = $"Wonder Widgets - {kind}";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(_surfW, _surfH);
        KeyPreview = true;

        var scr = Screen.PrimaryScreen!.Bounds;
        int x = Math.Clamp(anchorScreenPt.X - _surfW / 2, scr.Left + 4, scr.Right - _surfW - 4);
        int y = openUpward
            ? Math.Max(scr.Top + 4, anchorScreenPt.Y - _panelH - ShadowPad - 8)
            : Math.Min(scr.Bottom - _surfH - 4, anchorScreenPt.Y - ShadowPad + 2);
        Location = new Point(x, y);

        CreateSurface(_surfW, _surfH);

        _liveRefreshTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _liveRefreshTimer.Tick += (_, _) =>
        {
            if (IsDisposed) return;
            if (_kind == ToolbarFlyoutKind.Performance)
                _monitor.Refresh(true, true, true, true, false, false, false, false);
            else if (_kind == ToolbarFlyoutKind.AudioMedia)
                _monitor.Refresh(false, false, false, false, false, true, false, true);
            else if (_kind == ToolbarFlyoutKind.QuickControls)
                _monitor.Refresh(false, false, true, true, true, true, false, false);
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
        if (_kind == ToolbarFlyoutKind.Performance)
            _monitor.Refresh(true, true, true, true, false, false, false, false);
        else if (_kind == ToolbarFlyoutKind.AudioMedia)
            _monitor.Refresh(false, false, false, false, false, true, false, true);
        else if (_kind == ToolbarFlyoutKind.QuickControls)
            _monitor.Refresh(false, false, true, true, true, true, false, false);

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
                        if (!IsDisposed && IsHandleCreated)
                            BeginInvoke(StepOpenAnim);
                        else
                            Interlocked.Exchange(ref _frameQueued, 0);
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

        _openAnim = MathF.Min(1f, _openAnim + dt * 7.2f);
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
        if (_draggingVol)
        {
            _draggingVol = false;
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(e.Location));
        hit?.OnClick?.Invoke();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_kind is ToolbarFlyoutKind.AudioMedia or ToolbarFlyoutKind.QuickControls)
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
        float slideY = (1f - ease) * (_openUpward ? 12f : -12f);
        float px = ShadowPad;
        float py = ShadowPad + 6f + slideY;
        var panelR = new RectangleF(px, py, _panelW, _panelH);

        Color bg = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color bd = WonderTheme.FromHex(_cfg.BorderColor, 255);
        Color text = Color.FromArgb((int)(248 * ease), WonderTheme.FromHex(_cfg.TextColor, 255));
        Color muted = Color.FromArgb((int)(215 * ease), WonderTheme.FromHex(_cfg.MutedColor, 255));
        Color accent = Color.FromArgb((int)(255 * ease), WonderTheme.FromHex(_cfg.AccentColor, 255));

        // Soft multi-layer anti-aliased drop shadow
        for (int s = 4; s >= 1; s--)
        {
            float sp = s * 3.2f;
            int sa = Math.Clamp((int)(32 * ease * (1f - s / 5f)), 2, 32);
            using var spath = WonderTheme.RoundRect(new RectangleF(px - sp, py - sp + 2.5f, _panelW + sp * 2f, _panelH + sp * 2f), 16f + sp * 0.45f);
            using var sbr = new SolidBrush(Color.FromArgb(sa, 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        // Main Fluent acrylic glass container (12px crisp corners, subtle top sheen, 1px rim)
        int bgA = Math.Clamp((int)(Math.Max(_cfg.BgOpacity, 232) * ease), 0, 248);
        using (var path = WonderTheme.RoundRect(panelR, 12f))
        {
            var topCol = Color.FromArgb(bgA, Math.Min(255, bg.R + 8), Math.Min(255, bg.G + 11), Math.Min(255, bg.B + 9));
            var botCol = Color.FromArgb(bgA, bg.R, bg.G, bg.B);
            using (var grad = new LinearGradientBrush(panelR, topCol, botCol, 90f))
                g.FillPath(grad, path);

            var sheenR = new RectangleF(px + 1, py + 1, _panelW - 2, 56f);
            using (var sheen = new LinearGradientBrush(sheenR, Color.FromArgb((int)(14 * ease), 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
            {
                var oldClip = g.Clip;
                g.SetClip(path, CombineMode.Intersect);
                g.FillRectangle(sheen, sheenR);
                g.Clip = oldClip;
            }

            using var bdPen = new Pen(Color.FromArgb((int)(Math.Max(90, _cfg.BorderOpacity) * ease), bd), 1f);
            g.DrawPath(bdPen, path);
        }

        switch (_kind)
        {
            case ToolbarFlyoutKind.Performance:
                DrawPerformanceContent(g, panelR, text, muted, accent, bd, ease);
                break;
            case ToolbarFlyoutKind.Calendar:
                DrawCalendarContent(g, panelR, text, muted, accent, bd, ease);
                break;
            case ToolbarFlyoutKind.AudioMedia:
                DrawAudioMediaContent(g, panelR, text, muted, accent, bd, ease);
                break;
            case ToolbarFlyoutKind.QuickControls:
                DrawQuickControlsContent(g, panelR, text, muted, accent, bd, ease);
                break;
            case ToolbarFlyoutKind.UserPower:
                DrawUserPowerContent(g, panelR, text, muted, accent, bd, ease);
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

    // ---- 1. Performance Flyout ----
    private void DrawPerformanceContent(Graphics g, RectangleF p, Color text, Color muted, Color accent, Color bd, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 16f, w = p.Width - 32f, y = p.Y + 14f;

        using (var tb = new SolidBrush(text))
            g.DrawString("System Telemetry", _titleFont, tb, x, y);
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string upStr = up.Days > 0 ? $"Up {up.Days}d {up.Hours}h" : $"Up {up.Hours}h {up.Minutes}m";
        using (var mb = new SolidBrush(muted))
            g.DrawString(upStr, _subFont, mb, new RectangleF(x, y + 2, w, 16), _rightFmt);
        y += 28f;

        // CPU Sparkline Card
        var cpuR = new RectangleF(x, y, w, 86f);
        DrawSubCard(g, cpuR, bd, ease);
        Color cpuCol = s.CpuPct >= 88 ? Color.FromArgb((int)(255 * ease), 248, 113, 113)
                     : s.CpuPct >= 65 ? Color.FromArgb((int)(255 * ease), 251, 191, 36) : accent;
        using (var mb = new SolidBrush(muted)) g.DrawString("PROCESSOR (CPU)", _subFont, mb, cpuR.X + 12, cpuR.Y + 8);
        using (var vb = new SolidBrush(cpuCol)) g.DrawString($"{s.CpuPct}%", _valFont, vb, new RectangleF(cpuR.X, cpuR.Y + 4, cpuR.Width - 12, 24), _rightFmt);
        DrawSparkline(g, new RectangleF(cpuR.X + 10, cpuR.Y + 30, cpuR.Width - 20, 46), s.CpuHistory, s.HistoryHead, s.HistoryCount, cpuCol, ease);
        y += 96f;

        // RAM Sparkline Card
        var ramR = new RectangleF(x, y, w, 92f);
        DrawSubCard(g, ramR, bd, ease);
        Color ramCol = s.RamPct >= 88 ? Color.FromArgb((int)(255 * ease), 248, 113, 113)
                     : s.RamPct >= 72 ? Color.FromArgb((int)(255 * ease), 251, 191, 36) : Color.FromArgb((int)(255 * ease), 74, 222, 128);
        using (var mb = new SolidBrush(muted)) g.DrawString($"MEMORY  ({s.RamUsedGb:0.0} / {s.RamTotalGb:0.0} GB)", _subFont, mb, ramR.X + 12, ramR.Y + 8);
        using (var vb = new SolidBrush(ramCol)) g.DrawString($"{s.RamPct}%", _valFont, vb, new RectangleF(ramR.X, ramR.Y + 4, ramR.Width - 12, 24), _rightFmt);
        DrawSparkline(g, new RectangleF(ramR.X + 10, ramR.Y + 32, ramR.Width - 20, 48), s.RamHistory, s.HistoryHead, s.HistoryCount, ramCol, ease);
        y += 102f;

        // Network Rate Row
        var netR = new RectangleF(x, y, w, 52f);
        DrawSubCard(g, netR, bd, ease);
        string adapter = string.IsNullOrWhiteSpace(s.AdapterName) ? (s.NetConnected ? "Connected" : "Offline") : s.AdapterName;
        string ip = string.IsNullOrWhiteSpace(s.LocalIp) ? "" : $"  •  {s.LocalIp}";
        using (var mb = new SolidBrush(muted)) g.DrawString(adapter + ip, _subFont, mb, new RectangleF(netR.X + 12, netR.Y + 7, netR.Width - 24, 16), _leftFmt);
        using (var db = new SolidBrush(accent)) g.DrawString($"↓ {ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}", _itemFont, db, netR.X + 12, netR.Y + 26);
        using (var ub = new SolidBrush(Color.FromArgb((int)(240 * ease), 96, 165, 250))) g.DrawString($"↑ {ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}", _itemFont, ub, netR.X + 148, netR.Y + 26);
        y += 62f;

        // Action Buttons
        float bw = (w - 10f) * 0.5f;
        var bTm = new RectangleF(x, y, bw, 32f);
        var bTrim = new RectangleF(x + bw + 10f, y, bw, 32f);
        DrawActionButton(g, bTm, "Task Manager", "perf-tm", accent, text, ease, () => { Close(); TryStart("taskmgr.exe", ""); });
        DrawActionButton(g, bTrim, "Trim RAM", "perf-trim", accent, text, ease, () => { Win32.TrimWorkingSet(compact: true); RenderAndCommit(); });
    }

    private static void DrawSparkline(Graphics g, RectangleF r, byte[] ring, int head, int count, Color col, float ease)
    {
        // Subtle gridlines
        using (var grid = new Pen(Color.FromArgb((int)(26 * ease), 255, 255, 255), 1f))
        {
            g.DrawLine(grid, r.X, r.Y + r.Height * 0.5f, r.Right, r.Y + r.Height * 0.5f);
            g.DrawLine(grid, r.X, r.Bottom, r.Right, r.Bottom);
        }

        int n = Math.Max(2, count);
        var pts = new PointF[n];
        int len = ring.Length;
        for (int i = 0; i < n; i++)
        {
            int idx = count < len ? i : (head + i) % len;
            byte val = count > 0 ? ring[idx % len] : (byte)0;
            float fx = r.X + (i / (float)(n - 1)) * r.Width;
            float fy = r.Bottom - Math.Clamp(val / 100f, 0f, 1f) * (r.Height - 4f) - 2f;
            pts[i] = new PointF(fx, fy);
        }

        using var fillPath = new GraphicsPath();
        fillPath.AddLines(pts);
        fillPath.AddLine(pts[^1].X, r.Bottom, pts[0].X, r.Bottom);
        fillPath.CloseFigure();

        using (var fillBr = new LinearGradientBrush(r, Color.FromArgb((int)(78 * ease), col), Color.FromArgb(0, col), 90f))
            g.FillPath(fillBr, fillPath);
        using (var linePen = new Pen(Color.FromArgb((int)(235 * ease), col), 1.8f) { LineJoin = LineJoin.Round })
            g.DrawLines(linePen, pts);
    }

    // ---- 2. Calendar & Clock Flyout ----
    private void DrawCalendarContent(Graphics g, RectangleF p, Color text, Color muted, Color accent, Color bd, float ease)
    {
        float x = p.X + 16f, w = p.Width - 32f, y = p.Y + 14f;
        DateTime now = DateTime.Now;

        using (var bb = new SolidBrush(text))
            g.DrawString(now.ToString("hh:mm:ss tt"), _bigFont, bb, x, y);
        using (var mb = new SolidBrush(accent))
            g.DrawString(now.ToString("dddd, MMMM d, yyyy"), _itemFont, mb, x + 2, y + 32);
        y += 58f;

        using (var sep = new Pen(Color.FromArgb((int)(65 * ease), bd), 1f))
            g.DrawLine(sep, x, y, x + w, y);
        y += 10f;

        // Month Header
        var prevR = new RectangleF(x, y, 28f, 26f);
        var titleR = new RectangleF(x + 32f, y, w - 64f, 26f);
        var nextR = new RectangleF(x + w - 28f, y, 28f, 26f);

        DrawActionButton(g, prevR, "‹", "cal-prev", accent, text, ease, () => { _calMonth = _calMonth.AddMonths(-1); RenderAndCommit(); });
        DrawActionButton(g, nextR, "›", "cal-next", accent, text, ease, () => { _calMonth = _calMonth.AddMonths(1); RenderAndCommit(); });
        using (var tb = new SolidBrush(text))
            g.DrawString(_calMonth.ToString("MMMM yyyy", CultureInfo.CurrentCulture), _titleFont, tb, titleR, _centerFmt);
        _hits.Add(new HitBox { Id = "cal-today", Bounds = titleR, OnClick = () => { _calMonth = new DateTime(now.Year, now.Month, 1); RenderAndCommit(); } });
        y += 34f;

        // Weekday labels
        string[] days = ["Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"];
        float colW = w / 7f;
        using (var mb = new SolidBrush(muted))
        {
            for (int c = 0; c < 7; c++)
                g.DrawString(days[c], _subFont, mb, new RectangleF(x + c * colW, y, colW, 18f), _centerFmt);
        }
        y += 22f;

        // 6-row Month Grid
        int firstDow = (int)_calMonth.DayOfWeek;
        DateTime gridStart = _calMonth.AddDays(-firstDow);
        const float cellH = 29f;

        for (int row = 0; row < 6; row++)
        {
            for (int col = 0; col < 7; col++)
            {
                DateTime day = gridStart.AddDays(row * 7 + col);
                bool inMonth = day.Month == _calMonth.Month;
                bool isToday = day.Date == now.Date;
                var cr = new RectangleF(x + col * colW + 3f, y + row * cellH + 1f, colW - 6f, cellH - 3f);

                if (isToday)
                {
                    using var tp = WonderTheme.RoundRect(cr, 9f);
                    using var tb = new SolidBrush(Color.FromArgb((int)(225 * ease), accent));
                    g.FillPath(tb, tp);
                    using var tt = new SolidBrush(Color.FromArgb((int)(255 * ease), 10, 14, 11));
                    g.DrawString(day.Day.ToString(), _itemFont, tt, cr, _centerFmt);
                }
                else
                {
                    using var dtb = new SolidBrush(inMonth ? text : Color.FromArgb((int)(95 * ease), muted));
                    g.DrawString(day.Day.ToString(), _subFont, dtb, cr, _centerFmt);
                }
            }
        }

        y += 6 * cellH + 10f;
        DrawActionButton(g, new RectangleF(x, y, w, 32f), "Windows Notifications (Win+N)", "cal-notif", accent, text, ease, () =>
        {
            Close();
            ToolbarSystemMonitor.OpenNotificationsAndCalendar();
        });
    }

    // ---- 3. Audio & Media Flyout ----
    private void DrawAudioMediaContent(Graphics g, RectangleF p, Color text, Color muted, Color accent, Color bd, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 16f, w = p.Width - 32f, y = p.Y + 14f;

        // Now Playing Card
        var npR = new RectangleF(x, y, w, 108f);
        DrawSubCard(g, npR, bd, ease);

        string title = string.IsNullOrWhiteSpace(s.MediaTitle) ? "Nothing Playing" : s.MediaTitle;
        string artist = string.IsNullOrWhiteSpace(s.MediaArtist) ? (s.MediaPlaying ? "Playing" : "Media Ready") : s.MediaArtist;
        using (var tb = new SolidBrush(text))
            g.DrawString(title, _titleFont, tb, new RectangleF(npR.X + 12, npR.Y + 10, npR.Width - 24, 20), _leftFmt);
        using (var mb = new SolidBrush(s.MediaPlaying ? accent : muted))
            g.DrawString(artist, _subFont, mb, new RectangleF(npR.X + 12, npR.Y + 30, npR.Width - 24, 18), _leftFmt);

        // Transport Buttons (Prev | Play-Pause | Next)
        float cy = npR.Y + 56f;
        float cx = npR.X + npR.Width * 0.5f;
        DrawCircleMediaBtn(g, new RectangleF(cx - 72, cy + 4, 34, 34), "media-prev", false, accent, text, ease, () =>
        {
            ToolbarSystemMonitor.SendMediaPrev();
            _monitor.Refresh(false, false, false, false, false, false, false, true);
            _onStateChanged();
        });
        DrawCircleMediaBtn(g, new RectangleF(cx - 21, cy, 42, 42), "media-play", true, accent, text, ease, () =>
        {
            ToolbarSystemMonitor.SendMediaPlayPause();
            s.MediaPlaying = !s.MediaPlaying;
            _onStateChanged();
            RenderAndCommit();
        });
        DrawCircleMediaBtn(g, new RectangleF(cx + 38, cy + 4, 34, 34), "media-next", false, accent, text, ease, () =>
        {
            ToolbarSystemMonitor.SendMediaNext();
            _monitor.Refresh(false, false, false, false, false, false, false, true);
            _onStateChanged();
        });
        y += 120f;

        // Interactive Volume Card
        var volR = new RectangleF(x, y, w, 62f);
        DrawSubCard(g, volR, bd, ease);
        DrawVolumeSliderRow(g, volR, text, muted, accent, ease);
        y += 72f;

        // Bottom Buttons
        float bw = (w - 10f) * 0.5f;
        DrawActionButton(g, new RectangleF(x, y, bw, 30f), s.IsMuted ? "Unmute" : "Mute", "aud-mute", accent, text, ease, () =>
        {
            _monitor.ToggleMute();
            _onStateChanged();
            RenderAndCommit();
        });
        DrawActionButton(g, new RectangleF(x + bw + 10f, y, bw, 30f), "Sound Mixer", "aud-mix", accent, text, ease, () =>
        {
            Close();
            TryStart("ms-settings:apps-volume", "");
        });
    }

    private void DrawCircleMediaBtn(Graphics g, RectangleF r, string id, bool primary, Color accent, Color text, float ease, Action onClick)
    {
        bool hov = _hoveredId == id;
        Color fill = primary
            ? Color.FromArgb((int)((hov ? 235 : 195) * ease), accent)
            : Color.FromArgb((int)((hov ? 50 : 22) * ease), 255, 255, 255);
        using (var br = new SolidBrush(fill)) g.FillEllipse(br, r);
        if (!primary && hov)
        {
            using var pen = new Pen(Color.FromArgb((int)(120 * ease), accent), 1.1f);
            g.DrawEllipse(pen, r);
        }

        Color glyphCol = primary ? Color.FromArgb((int)(255 * ease), 10, 14, 11) : text;
        using var gbr = new SolidBrush(glyphCol);
        float mx = r.X + r.Width * 0.5f;
        float my = r.Y + r.Height * 0.5f;

        if (id == "media-play")
        {
            if (_monitor.Current.MediaPlaying)
            {
                g.FillRectangle(gbr, mx - 5f, my - 6.5f, 3.6f, 13f);
                g.FillRectangle(gbr, mx + 1.4f, my - 6.5f, 3.6f, 13f);
            }
            else
            {
                g.FillPolygon(gbr, [new PointF(mx - 4.5f, my - 7f), new PointF(mx + 7.5f, my), new PointF(mx - 4.5f, my + 7f)]);
            }
        }
        else if (id == "media-prev")
        {
            g.FillRectangle(gbr, mx - 6f, my - 5f, 2f, 10f);
            g.FillPolygon(gbr, [new PointF(mx + 5.5f, my - 5.5f), new PointF(mx - 3f, my), new PointF(mx + 5.5f, my + 5.5f)]);
        }
        else
        {
            g.FillPolygon(gbr, [new PointF(mx - 5.5f, my - 5.5f), new PointF(mx + 3f, my), new PointF(mx - 5.5f, my + 5.5f)]);
            g.FillRectangle(gbr, mx + 4f, my - 5f, 2f, 10f);
        }

        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
    }

    // ---- 4. Quick Controls Flyout ----
    private void DrawQuickControlsContent(Graphics g, RectangleF p, Color text, Color muted, Color accent, Color bd, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 16f, w = p.Width - 32f, y = p.Y + 14f;

        using (var tb = new SolidBrush(text))
            g.DrawString("Quick Controls", _titleFont, tb, x, y);
        y += 26f;

        // Status Mini Cards (Network + Battery)
        float hw = (w - 10f) * 0.5f;
        var netCard = new RectangleF(x, y, hw, 58f);
        var batCard = new RectangleF(x + hw + 10f, y, hw, 58f);
        DrawSubCard(g, netCard, bd, ease);
        DrawSubCard(g, batCard, bd, ease);

        using (var mb = new SolidBrush(muted)) g.DrawString(s.IsWifi ? "WI-FI" : "ETHERNET", _subFont, mb, netCard.X + 10, netCard.Y + 8);
        using (var tb = new SolidBrush(s.NetConnected ? accent : Color.FromArgb((int)(240 * ease), 248, 113, 113)))
            g.DrawString(s.NetConnected ? (string.IsNullOrWhiteSpace(s.AdapterName) ? "Connected" : s.AdapterName) : "Offline", _itemFont, tb, new RectangleF(netCard.X + 10, netCard.Y + 24, netCard.Width - 18, 16), _leftFmt);
        using (var sb = new SolidBrush(muted))
            g.DrawString(string.IsNullOrWhiteSpace(s.LocalIp) ? "No IP" : s.LocalIp, _subFont, sb, new RectangleF(netCard.X + 10, netCard.Y + 40, netCard.Width - 18, 14), _leftFmt);

        using (var mb = new SolidBrush(muted)) g.DrawString("POWER", _subFont, mb, batCard.X + 10, batCard.Y + 8);
        string batTitle = s.HasBattery ? $"{s.BatteryPct}%{(s.IsCharging ? " ⚡" : "")}" : "AC Power";
        string batSub = s.HasBattery
            ? (s.IsCharging ? "Charging" : (s.BatteryLifeSec > 60 ? $"{s.BatteryLifeSec / 3600}h {(s.BatteryLifeSec % 3600) / 60}m left" : "On Battery"))
            : "Desktop";
        using (var tb = new SolidBrush(s.IsCharging ? accent : text))
            g.DrawString(batTitle, _itemFont, tb, batCard.X + 10, batCard.Y + 24);
        using (var sb = new SolidBrush(muted))
            g.DrawString(batSub, _subFont, sb, batCard.X + 10, batCard.Y + 40);
        y += 68f;

        // 2x3 Quick Toggle Tile Grid
        (string id, string label, bool active, Action act)[] tiles =
        [
            ("qc-net",  s.IsWifi ? "Wi-Fi" : "Network", s.NetConnected, () => { Close(); ToolbarSystemMonitor.OpenNetworkSettings(); }),
            ("qc-bt",   "Bluetooth",  false,      () => { Close(); ToolbarSystemMonitor.OpenBluetoothSettings(); }),
            ("qc-mute", s.IsMuted ? "Muted" : "Audio On", !s.IsMuted, () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); }),
            ("qc-nl",   "Night Light", false,     () => { Close(); TryStart("ms-settings:nightlight", ""); }),
            ("qc-snip", "Screenshot",  false,     () => { Close(); ToolbarSystemMonitor.TriggerScreenshotSnip(); }),
            ("qc-set",  "Settings",    false,     () => { Close(); TryStart("ms-settings:", ""); })
        ];

        const float tileH = 54f;
        float tileW = (w - 16f) / 3f;
        for (int i = 0; i < tiles.Length; i++)
        {
            int col = i % 3, row = i / 3;
            var tr = new RectangleF(x + col * (tileW + 8f), y + row * (tileH + 8f), tileW, tileH);
            var t = tiles[i];
            bool hov = _hoveredId == t.id;

            using var tp = WonderTheme.RoundRect(tr, 8f);
            Color fill = t.active
                ? Color.FromArgb((int)((hov ? 235 : 210) * ease), accent)
                : Color.FromArgb((int)((hov ? 38 : 18) * ease), 255, 255, 255);
            using (var fb = new SolidBrush(fill)) g.FillPath(fb, tp);
            using (var fp = new Pen(Color.FromArgb((int)((t.active ? 0 : (hov ? 95 : 36)) * ease), hov ? accent : bd), 1f))
                if (!t.active) g.DrawPath(fp, tp);

            Color ic = t.active ? Color.FromArgb((int)(255 * ease), 10, 14, 11) : (hov ? accent : text);
            DrawQuickTileGlyph(g, t.id, new RectangleF(tr.X + (tr.Width - 14f) * 0.5f, tr.Y + 11f, 14f, 14f), ic);
            using (var lb = new SolidBrush(t.active ? Color.FromArgb((int)(255 * ease), 10, 14, 11) : (hov ? text : muted)))
                g.DrawString(t.label, _subFont, lb, new RectangleF(tr.X + 4, tr.Y + 31f, tr.Width - 8, 16f), _centerFmt);

            _hits.Add(new HitBox { Id = t.id, Bounds = tr, OnClick = t.act });
        }
        y += 2 * (tileH + 8f) + 6f;

        // Inline Volume Slider Card
        var volR = new RectangleF(x, y, w, 62f);
        DrawSubCard(g, volR, bd, ease);
        DrawVolumeSliderRow(g, volR, text, muted, accent, ease);
    }

    private void DrawVolumeSliderRow(Graphics g, RectangleF r, Color text, Color muted, Color accent, float ease)
    {
        var s = _monitor.Current;
        using (var mb = new SolidBrush(muted)) g.DrawString("MASTER VOLUME", _subFont, mb, r.X + 12, r.Y + 8);
        string vTxt = s.IsMuted ? "Muted" : $"{s.VolumePct}%";
        using (var vb = new SolidBrush(s.IsMuted ? Color.FromArgb((int)(240 * ease), 248, 113, 113) : accent))
            g.DrawString(vTxt, _itemFont, vb, new RectangleF(r.X, r.Y + 6, r.Width - 12, 18), _rightFmt);

        var trackR = new RectangleF(r.X + 14f, r.Y + 36f, r.Width - 28f, 7f);
        _volSliderRect = trackR;

        using (var tp = WonderTheme.RoundRect(trackR, 3.5f))
        using (var tb = new SolidBrush(Color.FromArgb((int)(45 * ease), 255, 255, 255)))
            g.FillPath(tb, tp);

        float frac = s.IsMuted ? 0f : Math.Clamp(s.VolumePct / 100f, 0f, 1f);
        float fillW = MathF.Max(7f, trackR.Width * frac);
        if (frac > 0.005f)
        {
            using var fp = WonderTheme.RoundRect(new RectangleF(trackR.X, trackR.Y, fillW, trackR.Height), 3.5f);
            using var fb = new SolidBrush(Color.FromArgb((int)(235 * ease), accent));
            g.FillPath(fb, fp);
        }

        // Crisp circular thumb
        float thumbX = trackR.X + trackR.Width * frac;
        var thumbR = new RectangleF(thumbX - 7.5f, trackR.Y - 4f, 15f, 15f);
        using (var thb = new SolidBrush(Color.FromArgb((int)(255 * ease), 242, 250, 245)))
            g.FillEllipse(thb, thumbR);
        using (var thp = new Pen(Color.FromArgb((int)(230 * ease), accent), 1.8f))
            g.DrawEllipse(thp, thumbR);
    }

    // ---- 5. User & Power Flyout ----
    private void DrawUserPowerContent(Graphics g, RectangleF p, Color text, Color muted, Color accent, Color bd, float ease)
    {
        float x = p.X + 14f, w = p.Width - 28f, y = p.Y + 14f;

        string user = Environment.UserName;
        string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();
        var avR = new RectangleF(x + 2, y, 38, 38);
        using (var ab = new SolidBrush(Color.FromArgb((int)(44 * ease), accent))) g.FillEllipse(ab, avR);
        using (var ap = new Pen(Color.FromArgb((int)(180 * ease), accent), 1.4f)) g.DrawEllipse(ap, avR);
        using (var at = new SolidBrush(accent)) g.DrawString(initial, _avatarFont, at, avR, _centerFmt);

        using (var ub = new SolidBrush(text)) g.DrawString(user, _titleFont, ub, x + 48, y + 2);
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string upStr = up.Days > 0 ? $"Up {up.Days}d {up.Hours}h {up.Minutes}m" : $"Up {up.Hours}h {up.Minutes}m";
        using (var mb = new SolidBrush(muted)) g.DrawString(upStr, _subFont, mb, x + 48, y + 21);

        y += 48f;
        using (var sep = new Pen(Color.FromArgb((int)(75 * ease), bd), 1f))
            g.DrawLine(sep, x, y, x + w, y);
        y += 8f;

        (string id, string label, string sub, bool danger, Action act)[] actions =
        [
            ("pw-lock",    "Lock",         "Win+L",       false, () => LockWorkStation()),
            ("pw-sleep",   "Sleep",        "Low power",   false, () => SetSuspendState(false, false, false)),
            ("pw-tm",      "Task Manager", "Processes",   false, () => TryStart("taskmgr.exe", "")),
            ("pw-signout", "Sign Out",     "End session", false, () => ExitWindowsEx(0, 0)),
            ("pw-restart", "Restart",      "Reboot PC",   false, () => TryStart("shutdown.exe", "/r /t 0")),
            ("pw-shut",    "Shut Down",    "Power off",   true,  () => TryStart("shutdown.exe", "/s /t 0"))
        ];

        const float rowH = 36f;
        foreach (var (id, label, sub, danger, act) in actions)
        {
            var r = new RectangleF(x, y, w, rowH - 3f);
            bool hov = _hoveredId == id;

            if (hov)
            {
                Color hf = danger ? Color.FromArgb((int)(55 * ease), 240, 72, 72) : Color.FromArgb((int)(38 * ease), accent);
                Color hb = danger ? Color.FromArgb((int)(145 * ease), 248, 113, 113) : Color.FromArgb((int)(115 * ease), accent);
                using var hp = WonderTheme.RoundRect(r, 9f);
                using var hbr = new SolidBrush(hf);
                using var hpen = new Pen(hb, 1f);
                g.FillPath(hbr, hp);
                g.DrawPath(hpen, hp);
            }

            Color ic = danger
                ? (hov ? Color.FromArgb((int)(255 * ease), 252, 165, 165) : Color.FromArgb((int)(225 * ease), 248, 113, 113))
                : (hov ? accent : muted);
            DrawPowerActionGlyph(g, id, new RectangleF(r.X + 10, r.Y + (r.Height - 14) * 0.5f, 14, 14), ic);

            using (var lb = new SolidBrush(danger && hov ? Color.FromArgb((int)(255 * ease), 254, 202, 202) : text))
                g.DrawString(label, _itemFont, lb, new RectangleF(r.X + 32, r.Y, r.Width - 102, r.Height), _leftFmt);
            using (var sb = new SolidBrush(Color.FromArgb((int)(175 * ease), muted)))
                g.DrawString(sub, _subFont, sb, new RectangleF(r.X + 8, r.Y, r.Width - 18, r.Height), _rightFmt);

            var captured = act;
            _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = () => { Close(); try { captured(); } catch { } } });
            y += rowH;
        }
    }

    // ---- Shared Drawing Helpers ----

    private static void DrawSubCard(Graphics g, RectangleF r, Color bd, float ease)
    {
        using var path = WonderTheme.RoundRect(r, 11f);
        using var br = new SolidBrush(Color.FromArgb((int)(18 * ease), 255, 255, 255));
        using var pen = new Pen(Color.FromArgb((int)(46 * ease), bd), 1f);
        g.FillPath(br, path);
        g.DrawPath(pen, path);
    }

    private void DrawActionButton(Graphics g, RectangleF r, string label, string id, Color accent, Color text, float ease, Action onClick)
    {
        bool hov = _hoveredId == id;
        using var p = WonderTheme.RoundRect(r, 9f);
        using (var br = new SolidBrush(hov ? Color.FromArgb((int)(48 * ease), accent) : Color.FromArgb((int)(22 * ease), 255, 255, 255)))
            g.FillPath(br, p);
        using (var pen = new Pen(Color.FromArgb((int)((hov ? 145 : 55) * ease), accent), 1f))
            g.DrawPath(pen, p);
        using (var tb = new SolidBrush(hov ? accent : text))
            g.DrawString(label, _itemFont, tb, r, _centerFmt);
        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
    }

    private static void DrawQuickTileGlyph(Graphics g, string id, RectangleF r, Color c)
    {
        using var pen = new Pen(c, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        switch (id)
        {
            case "qc-net":
                g.DrawArc(pen, r.X + 0.5f, r.Y + 1.5f, 13f, 13f, 225, 90);
                g.DrawArc(pen, r.X + 3f, r.Y + 4.2f, 8f, 8f, 225, 90);
                using (var br = new SolidBrush(c)) g.FillEllipse(br, cx - 1.3f, r.Y + 9.2f, 2.6f, 2.6f);
                break;
            case "qc-bt":
                g.DrawLines(pen, [new PointF(r.X + 3, r.Y + 4), new PointF(r.X + 10.5f, r.Y + 9.5f), new PointF(cx, r.Y + 12.5f), new PointF(cx, r.Y + 1.5f), new PointF(r.X + 10.5f, r.Y + 4.5f), new PointF(r.X + 3, r.Y + 10)]);
                break;
            case "qc-mute":
                g.DrawPolygon(pen, [new PointF(r.X + 1, cy - 2), new PointF(r.X + 4, cy - 2), new PointF(r.X + 7.5f, r.Y + 2), new PointF(r.X + 7.5f, r.Bottom - 2), new PointF(r.X + 4, cy + 2), new PointF(r.X + 1, cy + 2)]);
                g.DrawArc(pen, r.X + 7f, r.Y + 3f, 5f, 8f, -45, 90);
                break;
            case "qc-nl":
                g.DrawArc(pen, r.X + 2f, r.Y + 1.5f, 10f, 10f, 35, 230);
                break;
            case "qc-snip":
                g.DrawRectangle(pen, r.X + 1.5f, r.Y + 2.5f, 11f, 9f);
                g.DrawLine(pen, cx, r.Y + 0.8f, cx, r.Y + 4.2f);
                break;
            case "qc-set":
                g.DrawEllipse(pen, cx - 2.5f, cy - 2.5f, 5f, 5f);
                g.DrawEllipse(pen, cx - 5.5f, cy - 5.5f, 11f, 11f);
                break;
        }
    }

    private static void DrawPowerActionGlyph(Graphics g, string id, RectangleF r, Color c)
    {
        using var pen = new Pen(c, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        switch (id)
        {
            case "pw-lock":
                g.DrawArc(pen, cx - 3.4f, r.Y + 1, 6.8f, 6.8f, 180, 180);
                g.DrawRectangle(pen, cx - 5f, r.Y + 5.5f, 10f, 7.2f);
                break;
            case "pw-sleep":
                g.DrawArc(pen, r.X + 2, r.Y + 1.5f, 10, 10, 35, 225);
                break;
            case "pw-tm":
                g.DrawRectangle(pen, r.X + 1, r.Y + 2, 12, 10);
                g.DrawLines(pen, [new PointF(r.X + 2.5f, cy + 1), new PointF(r.X + 5.2f, cy + 1), new PointF(r.X + 6.8f, cy - 2.5f), new PointF(r.X + 8.6f, cy + 2.5f), new PointF(r.X + 11.5f, cy)]);
                break;
            case "pw-signout":
                g.DrawLines(pen, [new PointF(r.X + 7, r.Y + 1.5f), new PointF(r.X + 2, r.Y + 1.5f), new PointF(r.X + 2, r.Bottom - 1.5f), new PointF(r.X + 7, r.Bottom - 1.5f)]);
                g.DrawLine(pen, r.X + 5.5f, cy, r.Right - 1.5f, cy);
                g.DrawLine(pen, r.Right - 4f, cy - 2.8f, r.Right - 1.5f, cy);
                g.DrawLine(pen, r.Right - 4f, cy + 2.8f, r.Right - 1.5f, cy);
                break;
            case "pw-restart":
                g.DrawArc(pen, r.X + 1.5f, r.Y + 1.5f, 11, 11, 35, 285);
                g.DrawLine(pen, r.Right - 2.5f, r.Y + 2, r.Right - 1.5f, r.Y + 5.5f);
                g.DrawLine(pen, r.Right - 5f, r.Y + 5, r.Right - 1.5f, r.Y + 5.5f);
                break;
            case "pw-shut":
                g.DrawArc(pen, r.X + 1.5f, r.Y + 2, 11, 11, -55, 290);
                g.DrawLine(pen, cx, r.Y + 0.8f, cx, cy + 0.5f);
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
            _bigFont.Dispose();
            _valFont.Dispose();
            _itemFont.Dispose();
            _subFont.Dispose();
            _avatarFont.Dispose();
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
