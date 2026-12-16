using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

/// <summary>
/// Slim, flat translucent 3-zone Fancy Toolbar overlay matching a clean flat shell bar:
/// - Left: User avatar + name, clean inline RAM & CPU stats (optional Active App & Net Speed)
/// - Center: Inline Media Player (title + Prev / Play-Pause / Next buttons), optional centered Clock
/// - Right: Icon-only system cluster (Network, Battery, Bluetooth, Volume w/ scroll, Quick Settings,
///   Date/Clock, Power Menu, Notifications) with soft translucent hover overlays and dedicated popups.
/// </summary>
internal sealed unsafe class ToolbarOverlayForm : Form
{
    private sealed class ModuleHit
    {
        public string Id = "";
        public RectangleF Bounds;
        public Action? OnLeftClick;
        public Action? OnRightClick;
        public bool SupportsVolumeWheel;
    }

    private readonly ToolbarSystemMonitor _monitor;
    private readonly Action _onOpenSettings;
    private WonderToolbarConfig _cfg;

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;
    private int _surfW, _surfH;

    // DWM VSync animator (0% CPU when idle, exact monitor refresh rate during slide/hover)
    private readonly ManualResetEventSlim _animWake = new(false);
    private readonly CancellationTokenSource _animCts = new();
    private bool _disposed;
    private Thread? _vsyncThread;
    private int _frameQueued;

    private readonly System.Windows.Forms.Timer _idleTimer;
    private int _pollBusy;
    private long _lastFrameTs = Stopwatch.GetTimestamp();
    private long _lastTelemetryTick;
    private long _lastFastPollTick;
    private long _lastOverlapTick;
    private long _edgeEnterTick;
    private long _hoverLeaveTick;

    private float _revealProgress = 1f;
    private float _revealVel;
    private bool _wantVisible = true;
    private volatile bool _overlappedByWindow;
    private bool _popupOpen;
    private ToolbarFlyoutForm? _activeFlyout;

    private readonly List<ModuleHit> _hits = [];
    private string _hoveredId = "";
    private string _pressedId = "";
    private string _lastRenderKey = "";

    private Font _textFont = null!;
    private Font _semiFont = null!;
    private Font _smallFont = null!;
    private float _cachedFontSize = -1f;
    private readonly StringFormat _centerFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
    private readonly StringFormat _leftFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };

    public ToolbarOverlayForm(WonderToolbarConfig cfg, ToolbarSystemMonitor monitor, Action onOpenSettings)
    {
        _cfg = cfg;
        _monitor = monitor;
        _onOpenSettings = onOpenSettings;

        Text = "Wonder Widgets - Fancy Toolbar";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;

        EnsureFonts();

        _idleTimer = new System.Windows.Forms.Timer { Interval = 220 };
        _idleTimer.Tick += OnIdleTick;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | 0x00000008 /* WS_EX_TOPMOST */;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RebuildSurfaceBounds();
        _monitor.Refresh(_cfg.ShowCpuUsage, _cfg.ShowRamUsage, _cfg.ShowNetSpeed, _cfg.ShowNetwork, _cfg.ShowBattery, _cfg.ShowVolume, _cfg.ShowActiveApp, _cfg.ShowMediaPill);
        _wantVisible = _cfg.HideMode != "Always";
        _revealProgress = _wantVisible ? 1f : 0f;
        _revealVel = 0f;
        _lastFrameTs = Stopwatch.GetTimestamp();
        RenderAndCommit(force: true);
        StartVsyncLoop();
        _idleTimer.Start();
    }

    public void UpdateConfig(WonderToolbarConfig cfg)
    {
        _cfg = cfg;
        EnsureFonts();
        _lastRenderKey = "";
        RebuildSurfaceBounds();
        if (_cfg.HideMode == "Never") _wantVisible = true;
        RenderAndCommit(force: true);
        WakeAnimator();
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
                            BeginInvoke(StepVsyncFrame);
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
            Priority = ThreadPriority.AboveNormal,
            Name = "WonderToolbar.VSync"
        };
        _vsyncThread.Start();
    }

    private void WakeAnimator()
    {
        if (!IsDisposed && !_disposed && !_animWake.IsSet)
        {
            _lastFrameTs = Stopwatch.GetTimestamp();
            _animWake.Set();
        }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); WakeAnimator(); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); WakeAnimator(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); WakeAnimator(); }

    private void EnsureFonts()
    {
        float sz = Math.Clamp(_cfg.FontSize, 10f, 15f);
        if (MathF.Abs(sz - _cachedFontSize) < 0.05f && _textFont != null) return;
        _textFont?.Dispose();
        _semiFont?.Dispose();
        _smallFont?.Dispose();
        _textFont = new Font("Segoe UI", sz, FontStyle.Regular, GraphicsUnit.Pixel);
        _semiFont = new Font("Segoe UI Semibold", sz, FontStyle.Regular, GraphicsUnit.Pixel);
        _smallFont = new Font("Segoe UI Semibold", Math.Max(9.5f, sz - 0.8f), FontStyle.Regular, GraphicsUnit.Pixel);
        _cachedFontSize = sz;
    }

    private bool IsBottom => _cfg.Position.Equals("Bottom", StringComparison.OrdinalIgnoreCase);

    private Rectangle GetOverlayBounds()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        int barH = Math.Clamp(_cfg.BarHeight, 24, 40);
        int margin = _cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 20);
        int surfH = barH + margin + 6;
        return IsBottom
            ? new Rectangle(scr.Left, scr.Bottom - surfH, scr.Width, surfH)
            : new Rectangle(scr.Left, scr.Top, scr.Width, surfH);
    }

    private Rectangle GetEdgeTriggerRect()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        const int trigger = 4;
        return IsBottom
            ? new Rectangle(scr.Left, scr.Bottom - trigger, scr.Width, trigger)
            : new Rectangle(scr.Left, scr.Top, scr.Width, trigger);
    }

    private Rectangle GetOverlapBand()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        int h = Math.Clamp(_cfg.BarHeight, 24, 40) + (_cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 20));
        return IsBottom
            ? new Rectangle(scr.Left + 40, scr.Bottom - h, Math.Max(200, scr.Width - 80), h)
            : new Rectangle(scr.Left + 40, scr.Top, Math.Max(200, scr.Width - 80), h);
    }

    private void RebuildSurfaceBounds()
    {
        var rc = GetOverlayBounds();
        if (Bounds != rc) Bounds = rc;
        if (_surfW != rc.Width || _surfH != rc.Height || _surfaceBmp == null)
            CreateSurface(rc.Width, rc.Height);
    }

    private void QueueBackgroundPoll(long now)
    {
        bool fullPoll = now - _lastTelemetryTick >= 2000;
        bool fastPoll = !fullPoll && now - _lastFastPollTick >= 1000 && (_cfg.ShowActiveApp || _cfg.ShowVolume);
        bool overlapPoll = _cfg.HideMode == "OnOverlap" && now - _lastOverlapTick >= 700;
        if (!fullPoll && !fastPoll && !overlapPoll) return;
        if (Interlocked.CompareExchange(ref _pollBusy, 1, 0) != 0) return;

        if (fullPoll) _lastTelemetryTick = now;
        if (fastPoll) _lastFastPollTick = now;
        if (overlapPoll) _lastOverlapTick = now;

        IntPtr selfHwnd = IsHandleCreated ? Handle : IntPtr.Zero;
        Rectangle band = overlapPoll ? GetOverlapBand() : Rectangle.Empty;
        var cfg = _cfg;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (fullPoll)
                {
                    _monitor.Refresh(cfg.ShowCpuUsage, cfg.ShowRamUsage, cfg.ShowNetSpeed, cfg.ShowNetwork,
                        cfg.ShowBattery, cfg.ShowVolume, cfg.ShowActiveApp, cfg.ShowMediaPill);
                }
                else if (fastPoll)
                {
                    _monitor.Refresh(false, false, false, false, false, cfg.ShowVolume, cfg.ShowActiveApp, false);
                }

                if (overlapPoll)
                    _overlappedByWindow = _monitor.IsAnyWindowOverlappingEdge(selfHwnd, band);

                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(() =>
                    {
                        if (!IsDisposed && !_animWake.IsSet)
                            RenderAndCommit(force: false);
                    });
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _pollBusy, 0);
            }
        });
    }

    private void OnIdleTick(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        long nowMs = Environment.TickCount64;
        QueueBackgroundPoll(nowMs);

        Point screenCursor = Cursor.Position;
        Point localCursor = new(screenCursor.X - Left, screenCursor.Y - Top);
        bool inOverlay = Bounds.Contains(screenCursor);
        bool inEdge = GetEdgeTriggerRect().Contains(screenCursor);
        bool cursorOverBar = inOverlay && _revealProgress > 0.4f &&
            (_hits.Any(h => h.Bounds.Contains(localCursor)) || (_cfg.BarStyle != "Floating Pills" && localCursor.Y >= 0 && localCursor.Y <= _surfH));

        UpdateAutoHide(nowMs, inEdge, cursorOverBar);

        float targetReveal = _wantVisible ? 1f : 0f;
        bool needSlide = MathF.Abs(targetReveal - _revealProgress) > 0.002f;
        if (inOverlay || inEdge || needSlide)
            WakeAnimator();
        else
            RenderAndCommit(force: false);

        int nextIdle = (_revealProgress <= 0.002f && _cfg.HideMode != "Never") ? 75 : 220;
        if (_idleTimer.Interval != nextIdle) _idleTimer.Interval = nextIdle;
    }

    private void StepVsyncFrame()
    {
        Interlocked.Exchange(ref _frameQueued, 0);
        if (IsDisposed || !IsHandleCreated) return;

        long nowTs = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((nowTs - _lastFrameTs) / (double)Stopwatch.Frequency), 0.001f, 0.04f);
        _lastFrameTs = nowTs;

        long nowMs = Environment.TickCount64;
        Point screenCursor = Cursor.Position;
        Point localCursor = new(screenCursor.X - Left, screenCursor.Y - Top);
        bool inOverlay = Bounds.Contains(screenCursor);
        bool inEdge = GetEdgeTriggerRect().Contains(screenCursor);

        string nextHover = "";
        if (inOverlay && _revealProgress > 0.65f)
        {
            for (int i = 0; i < _hits.Count; i++)
            {
                if (_hits[i].Bounds.Contains(localCursor)) { nextHover = _hits[i].Id; break; }
            }
        }
        bool hoverChanged = nextHover != _hoveredId;
        if (hoverChanged)
        {
            _hoveredId = nextHover;
            Cursor = string.IsNullOrEmpty(_hoveredId) ? Cursors.Default : Cursors.Hand;
        }

        bool cursorOverBar = inOverlay && _revealProgress > 0.4f &&
            (!string.IsNullOrEmpty(nextHover) || (_cfg.BarStyle != "Floating Pills" && localCursor.Y >= 0 && localCursor.Y <= _surfH));
        UpdateAutoHide(nowMs, inEdge, cursorOverBar);

        float targetReveal = _wantVisible ? 1f : 0f;
        StepSpring(ref _revealProgress, ref _revealVel, targetReveal, _wantVisible ? 19f : 14f, dt);
        _revealProgress = Math.Clamp(_revealProgress, 0f, 1f);
        bool sliding = MathF.Abs(targetReveal - _revealProgress) > 0.0015f || MathF.Abs(_revealVel) > 0.004f;
        if (!sliding) { _revealProgress = targetReveal; _revealVel = 0f; }

        RenderAndCommit(force: sliding || hoverChanged);

        if (!sliding && !inOverlay && !inEdge)
            _animWake.Reset();
    }

    private static void StepSpring(ref float val, ref float vel, float target, float omega, float dt)
    {
        float x = val - target;
        float exp = MathF.Exp(-omega * dt);
        float c1 = x;
        float c2 = vel + omega * x;
        float poly = c1 + c2 * dt;
        val = target + poly * exp;
        vel = (c2 - omega * poly) * exp;
    }

    private void UpdateAutoHide(long nowMs, bool inEdge, bool cursorOverBar)
    {
        if (_cfg.HideMode == "Never") { _wantVisible = true; return; }
        bool shouldAutoHide = _cfg.HideMode == "Always" || (_cfg.HideMode == "OnOverlap" && _overlappedByWindow);
        if (!shouldAutoHide || _popupOpen)
        {
            _wantVisible = true;
            _edgeEnterTick = _hoverLeaveTick = 0;
            return;
        }

        if (!_wantVisible)
        {
            if (inEdge)
            {
                if (_edgeEnterTick == 0) _edgeEnterTick = nowMs;
                if (nowMs - _edgeEnterTick >= Math.Clamp(_cfg.DelayToShowMs, 0, 1000))
                {
                    _wantVisible = true;
                    _hoverLeaveTick = 0;
                }
            }
            else _edgeEnterTick = 0;
        }
        else
        {
            if (cursorOverBar || inEdge) _hoverLeaveTick = 0;
            else
            {
                if (_hoverLeaveTick == 0) _hoverLeaveTick = nowMs;
                if (nowMs - _hoverLeaveTick >= Math.Clamp(_cfg.DelayToHideMs, 100, 3000))
                {
                    _wantVisible = false;
                    _edgeEnterTick = 0;
                }
            }
        }
    }

    private string BuildRenderKey(string clockStr)
    {
        var s = _monitor.Current;
        var sb = new StringBuilder(128);
        sb.Append(clockStr).Append('|').Append(_hoveredId).Append('|').Append(_pressedId).Append('|').Append((int)(_revealProgress * 100));
        if (_cfg.ShowActiveApp) sb.Append('|').Append(s.ActiveAppName);
        if (_cfg.ShowCpuUsage) sb.Append("|C").Append(s.CpuPct);
        if (_cfg.ShowRamUsage) sb.Append("|R").Append(s.RamPct);
        if (_cfg.ShowNetSpeed) sb.Append("|N").Append((int)(s.DownBytesPerSec / 512)).Append('/').Append((int)(s.UpBytesPerSec / 512));
        if (_cfg.ShowMediaPill) sb.Append("|M").Append(s.MediaPlaying ? '1' : '0').Append(s.MediaTitle);
        if (_cfg.ShowNetwork) sb.Append("|W").Append(s.NetConnected ? '1' : '0').Append(s.IsWifi ? 'w' : 'e');
        if (_cfg.ShowVolume) sb.Append("|V").Append(s.VolumePct).Append(s.IsMuted ? 'm' : 'u');
        if (_cfg.ShowBattery) sb.Append("|B").Append(s.HasBattery ? s.BatteryPct : -1).Append(s.IsCharging ? '+' : '-');
        return sb.ToString();
    }

    private void RenderAndCommit(bool force)
    {
        if (_surfaceGfx == null || _pBits == IntPtr.Zero) return;

        string clockStr = FormatClockNow();
        string key = BuildRenderKey(clockStr);
        if (!force && key == _lastRenderKey) return;
        _lastRenderKey = key;

        new Span<byte>((void*)_pBits, _surfW * _surfH * 4).Clear();
        _hits.Clear();

        if (_revealProgress > 0.004f)
            DrawToolbar(_surfaceGfx, clockStr);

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

    private string FormatClockNow()
    {
        string fmt = string.IsNullOrWhiteSpace(_cfg.DateFormat) ? "ddd d MMM, hh:mm tt" : _cfg.DateFormat;
        try { return DateTime.Now.ToString(fmt); }
        catch { return DateTime.Now.ToString("ddd d MMM, hh:mm tt"); }
    }

    private sealed class ZoneItem
    {
        public string Id = "";
        public float Width;
        public bool Clickable = true;
        public Action<Graphics, RectangleF, bool>? Draw;
        public Action? OnLeftClick;
        public Action? OnRightClick;
        public bool SupportsVolumeWheel;
    }

    private void DrawToolbar(Graphics g, string clockStr)
    {
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        int barH = Math.Clamp(_cfg.BarHeight, 24, 40);
        bool isFull = _cfg.BarStyle == "Full Bar";
        int margin = isFull ? 0 : Math.Clamp(_cfg.EdgeMargin, 2, 20);
        int sidePad = Math.Clamp(_cfg.SidePadding, 4, 20);
        float radius = isFull ? 0f : (_cfg.CornerRadius > 0 ? Math.Clamp(_cfg.CornerRadius, 0, barH / 2) : barH * 0.3f);

        float eased = 1f - MathF.Pow(1f - _revealProgress, 3f);
        float slideOffset = (1f - eased) * (barH + margin + 6f);
        float barY = MathF.Round(IsBottom ? (_surfH - margin - barH + slideOffset) : (margin - slideOffset));

        Color bgBase = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color bdBase = WonderTheme.FromHex(_cfg.BorderColor, 255);
        Color textCol = WonderTheme.FromHex(_cfg.TextColor, 255);
        Color mutedCol = WonderTheme.FromHex(_cfg.MutedColor, 255);
        Color accentCol = WonderTheme.FromHex(_cfg.AccentColor, 255);
        int bgAlpha = Math.Clamp((int)(Math.Clamp(_cfg.BgOpacity, 40, 252) * eased), 0, 252);
        int bdAlpha = Math.Clamp((int)(Math.Clamp(_cfg.BorderOpacity, 0, 255) * eased), 0, 255);

        var leftItems = BuildLeftItems(g, textCol, mutedCol, accentCol);
        var centerItems = BuildCenterItems(g, clockStr, textCol, mutedCol, accentCol);
        var rightItems = BuildRightItems(g, clockStr, textCol, mutedCol, accentCol);

        const float gap = 2f;

        if (_cfg.BarStyle == "Floating Pills")
        {
            float leftW = MathF.Round(MeasureZoneW(leftItems, gap, sidePad));
            float centerW = MathF.Round(MeasureZoneW(centerItems, gap, sidePad));
            float rightW = MathF.Round(MeasureZoneW(rightItems, gap, sidePad));

            if (leftItems.Count > 0)
            {
                var rL = new RectangleF(margin, barY, leftW, barH);
                DrawBarSurface(g, rL, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false);
                RenderZone(g, leftItems, rL.X + sidePad, barY, barH, gap, accentCol, eased);
            }
            if (centerItems.Count > 0)
            {
                float cx = MathF.Round((_surfW - centerW) * 0.5f);
                if (leftItems.Count > 0) cx = MathF.Max(cx, margin + leftW + 8f);
                if (rightItems.Count > 0) cx = MathF.Min(cx, _surfW - margin - rightW - centerW - 8f);
                var rC = new RectangleF(cx, barY, centerW, barH);
                DrawBarSurface(g, rC, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false);
                RenderZone(g, centerItems, rC.X + sidePad, barY, barH, gap, accentCol, eased);
            }
            if (rightItems.Count > 0)
            {
                var rR = new RectangleF(_surfW - margin - rightW, barY, rightW, barH);
                DrawBarSurface(g, rR, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false);
                RenderZone(g, rightItems, rR.X + sidePad, barY, barH, gap, accentCol, eased);
            }
        }
        else
        {
            var barRect = new RectangleF(margin, barY, _surfW - margin * 2, barH);
            DrawBarSurface(g, barRect, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: isFull);

            if (leftItems.Count > 0)
                RenderZone(g, leftItems, barRect.X + sidePad, barY, barH, gap, accentCol, eased);

            if (centerItems.Count > 0)
            {
                float cw = MeasureContentOnly(centerItems, gap);
                float cx = MathF.Round((_surfW - cw) * 0.5f);
                RenderZone(g, centerItems, cx, barY, barH, gap, accentCol, eased);
            }

            if (rightItems.Count > 0)
            {
                float rw = MeasureContentOnly(rightItems, gap);
                float rx = MathF.Round(barRect.Right - sidePad - rw);
                RenderZone(g, rightItems, rx, barY, barH, gap, accentCol, eased);
            }
        }
    }

    private void DrawBarSurface(Graphics g, RectangleF r, float radius, Color bg, int bgAlpha, Color bd, int bdAlpha, bool fullBar)
    {
        // Flat translucent bar matching clean modern shell design (zero heavy outlines)
        using var path = radius > 0.5f ? WonderTheme.RoundRect(r, radius) : null;
        using (var fill = new SolidBrush(Color.FromArgb(bgAlpha, bg)))
        {
            if (path != null) g.FillPath(fill, path);
            else g.FillRectangle(fill, r);
        }

        if (bdAlpha > 0)
        {
            using var pen = new Pen(Color.FromArgb(bdAlpha, bd), 1f);
            if (fullBar)
            {
                float y = IsBottom ? r.Y + 0.5f : r.Bottom - 0.5f;
                g.DrawLine(pen, r.X, y, r.Right, y);
            }
            else if (path != null) g.DrawPath(pen, path);
            else g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }
    }

    private void RenderZone(Graphics g, List<ZoneItem> items, float startX, float barY, float barH, float gap, Color accent, float eased)
    {
        float x = startX;
        float itemH = Math.Max(18f, barH - 4f);
        float itemY = MathF.Round(barY + (barH - itemH) * 0.5f);

        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var rect = new RectangleF(MathF.Round(x), itemY, MathF.Round(it.Width), itemH);
            bool hov = it.Clickable && _hoveredId == it.Id;
            bool pressed = it.Clickable && _pressedId == it.Id;

            // Soft flat hover/pressed wash (20% / 30% accent overlay, border-radius ~5px, zero outline)
            if (hov || pressed)
            {
                int ovA = Math.Clamp((int)((pressed ? 76 : 50) * eased), 0, 90);
                using var hp = WonderTheme.RoundRect(rect, 5f);
                using var hb = new SolidBrush(Color.FromArgb(ovA, accent));
                g.FillPath(hb, hp);
            }

            it.Draw?.Invoke(g, rect, hov);

            if (it.Clickable)
            {
                _hits.Add(new ModuleHit
                {
                    Id = it.Id,
                    Bounds = rect,
                    OnLeftClick = it.OnLeftClick,
                    OnRightClick = it.OnRightClick,
                    SupportsVolumeWheel = it.SupportsVolumeWheel
                });
            }

            x += it.Width + gap;
        }
    }

    private static float MeasureContentOnly(List<ZoneItem> items, float gap)
    {
        if (items.Count == 0) return 0f;
        float w = 0f;
        for (int i = 0; i < items.Count; i++) w += items[i].Width;
        return w + (items.Count - 1) * gap;
    }

    private static float MeasureZoneW(List<ZoneItem> items, float gap, float sidePad) =>
        items.Count == 0 ? 0f : MeasureContentOnly(items, gap) + sidePad * 2f;

    private float MeasureTextW(Graphics g, string text, Font font) =>
        g.MeasureString(text, font, 600, StringFormat.GenericTypographic).Width;

    // ---- LEFT ZONE: User | RAM | CPU | (optional Active App, Net Speed) ----

    private List<ZoneItem> BuildLeftItems(Graphics g, Color text, Color muted, Color accent)
    {
        var list = new List<ZoneItem>();
        var s = _monitor.Current;

        if (_cfg.ShowUserMenu)
        {
            string user = s.UserName;
            string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();
            float tw = MeasureTextW(g, user, _semiFont);
            list.Add(new ZoneItem
            {
                Id = "user",
                Width = 24f + tw + 10f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.UserMenu, "user"),
                Draw = (gfx, r, _) =>
                {
                    float d = 16f;
                    var av = new RectangleF(r.X + 5f, MathF.Round(r.Y + (r.Height - d) * 0.5f), d, d);
                    using (var ab = new SolidBrush(Color.FromArgb(48, accent))) gfx.FillEllipse(ab, av);
                    using (var at = new SolidBrush(accent)) gfx.DrawString(initial, _smallFont, at, av, _centerFmt);
                    using (var tb = new SolidBrush(text)) gfx.DrawString(user, _semiFont, tb, new RectangleF(av.Right + 5f, r.Y, r.Width - d - 10f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowUserMenu && (_cfg.ShowRamUsage || _cfg.ShowCpuUsage || _cfg.ShowActiveApp || _cfg.ShowNetSpeed))
        {
            list.Add(new ZoneItem
            {
                Id = "sep-l",
                Width = 8f,
                Clickable = false,
                Draw = (gfx, r, _) =>
                {
                    float mx = MathF.Round(r.X + r.Width * 0.5f);
                    using var p = new Pen(Color.FromArgb(65, muted), 1f);
                    gfx.DrawLine(p, mx, r.Y + 4f, mx, r.Bottom - 4f);
                }
            });
        }

        if (_cfg.ShowRamUsage)
        {
            string txt = $"{s.RamPct}%";
            float w = 22f + MeasureTextW(g, txt, _textFont) + 8f;
            list.Add(new ZoneItem
            {
                Id = "ram",
                Width = w,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "ram"),
                Draw = (gfx, r, _) =>
                {
                    DrawRamGlyph(gfx, r.X + 6f, MathF.Round(r.Y + (r.Height - 12f) * 0.5f), muted);
                    using var tb = new SolidBrush(text);
                    gfx.DrawString(txt, _textFont, tb, new RectangleF(r.X + 22f, r.Y, r.Width - 24f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowCpuUsage)
        {
            string txt = $"{s.CpuPct}%";
            float w = 22f + MeasureTextW(g, txt, _textFont) + 8f;
            list.Add(new ZoneItem
            {
                Id = "cpu",
                Width = w,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "cpu"),
                Draw = (gfx, r, _) =>
                {
                    DrawCpuGlyph(gfx, r.X + 6f, MathF.Round(r.Y + (r.Height - 12f) * 0.5f), muted);
                    using var tb = new SolidBrush(text);
                    gfx.DrawString(txt, _textFont, tb, new RectangleF(r.X + 22f, r.Y, r.Width - 24f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowNetSpeed)
        {
            string txt = $"↓{ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}  ↑{ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}";
            list.Add(new ZoneItem
            {
                Id = "net-speed",
                Width = MeasureTextW(g, txt, _textFont) + 14f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "net-speed"),
                Draw = (gfx, r, _) =>
                {
                    using var tb = new SolidBrush(muted);
                    gfx.DrawString(txt, _textFont, tb, new RectangleF(r.X + 7f, r.Y, r.Width - 14f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowActiveApp)
        {
            string app = string.IsNullOrWhiteSpace(s.ActiveAppName) ? "Desktop" : s.ActiveAppName;
            list.Add(new ZoneItem
            {
                Id = "active-app",
                Width = Math.Clamp(MeasureTextW(g, app, _textFont) + 14f, 48f, 150f),
                OnLeftClick = OpenTaskView,
                Draw = (gfx, r, _) =>
                {
                    using var tb = new SolidBrush(muted);
                    gfx.DrawString(app, _textFont, tb, new RectangleF(r.X + 7f, r.Y, r.Width - 14f, r.Height), _leftFmt);
                }
            });
        }

        return list;
    }

    // ---- CENTER ZONE: Inline Media Player (title + ⏮ ▶ ⏭) and optional Centered Clock ----

    private List<ZoneItem> BuildCenterItems(Graphics g, string clockStr, Color text, Color muted, Color accent)
    {
        var list = new List<ZoneItem>();
        var s = _monitor.Current;

        if (_cfg.ShowMediaPill)
        {
            bool hasMedia = !string.IsNullOrWhiteSpace(s.MediaTitle);
            if (!hasMedia)
            {
                list.Add(new ZoneItem
                {
                    Id = "media-idle",
                    Width = 26f,
                    OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Media, "media-idle"),
                    Draw = (gfx, r, _) => DrawMusicNoteGlyph(gfx, MathF.Round(r.X + (r.Width - 12f) * 0.5f), MathF.Round(r.Y + (r.Height - 12f) * 0.5f), muted)
                });
            }
            else
            {
                string title = s.MediaTitle.Length > 30 ? s.MediaTitle[..25] + "..." : s.MediaTitle;
                float tw = MeasureTextW(g, title, _textFont);
                list.Add(new ZoneItem
                {
                    Id = "media-title",
                    Width = 22f + tw + 10f,
                    OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Media, "media-title"),
                    Draw = (gfx, r, _) =>
                    {
                        DrawMusicNoteGlyph(gfx, r.X + 6f, MathF.Round(r.Y + (r.Height - 12f) * 0.5f), s.MediaPlaying ? accent : muted);
                        using var tb = new SolidBrush(text);
                        gfx.DrawString(title, _textFont, tb, new RectangleF(r.X + 22f, r.Y, tw + 6f, r.Height), _leftFmt);
                    }
                });
                list.Add(new ZoneItem
                {
                    Id = "media-prev",
                    Width = 22f,
                    OnLeftClick = () => { ToolbarSystemMonitor.SendMediaPrev(); _lastTelemetryTick = 0; },
                    Draw = (gfx, r, _) => DrawSkipGlyph(gfx, r, next: false, text)
                });
                list.Add(new ZoneItem
                {
                    Id = "media-play",
                    Width = 22f,
                    OnLeftClick = () => { ToolbarSystemMonitor.SendMediaPlayPause(); s.MediaPlaying = !s.MediaPlaying; RenderAndCommit(force: true); },
                    Draw = (gfx, r, _) => DrawPlayPauseGlyph(gfx, r, s.MediaPlaying, text)
                });
                list.Add(new ZoneItem
                {
                    Id = "media-next",
                    Width = 22f,
                    OnLeftClick = () => { ToolbarSystemMonitor.SendMediaNext(); _lastTelemetryTick = 0; },
                    Draw = (gfx, r, _) => DrawSkipGlyph(gfx, r, next: true, text)
                });
            }
        }

        if (_cfg.ShowDateTime && _cfg.CenterClock)
        {
            list.Add(new ZoneItem
            {
                Id = "clock",
                Width = MeasureTextW(g, clockStr, _semiFont) + 14f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Calendar, "clock"),
                Draw = (gfx, r, _) =>
                {
                    using var tb = new SolidBrush(text);
                    gfx.DrawString(clockStr, _semiFont, tb, r, _centerFmt);
                }
            });
        }

        return list;
    }

    // ---- RIGHT ZONE: Icon-only System Cluster (Network, Battery, Bluetooth, Volume, Quick Settings, Clock, Power, Notifications) ----

    private List<ZoneItem> BuildRightItems(Graphics g, string clockStr, Color text, Color muted, Color accent)
    {
        var list = new List<ZoneItem>();
        var s = _monitor.Current;

        if (_cfg.ShowNetwork)
        {
            list.Add(new ZoneItem
            {
                Id = "network",
                Width = 26f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Network, "network"),
                OnRightClick = ToolbarSystemMonitor.OpenNetworkSettings,
                Draw = (gfx, r, _) => DrawNetworkGlyph(gfx, MathF.Round(r.X + (r.Width - 14f) * 0.5f), MathF.Round(r.Y + (r.Height - 12f) * 0.5f), s.IsWifi, s.NetConnected, s.NetConnected ? text : Color.FromArgb(230, 248, 113, 113))
            });
        }

        if (_cfg.ShowBattery && s.HasBattery)
        {
            string batTxt = $"{s.BatteryPct}%";
            float w = 26f + MeasureTextW(g, batTxt, _textFont) + 6f;
            list.Add(new ZoneItem
            {
                Id = "battery",
                Width = w,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.QuickSettings, "battery"),
                Draw = (gfx, r, _) =>
                {
                    Color fill = s.IsCharging ? accent : (s.BatteryPct <= 20 ? Color.FromArgb(255, 248, 113, 113) : text);
                    DrawBatteryGlyph(gfx, r.X + 5f, MathF.Round(r.Y + (r.Height - 10f) * 0.5f), s.BatteryPct, s.IsCharging, text, fill);
                    using var tb = new SolidBrush(text);
                    gfx.DrawString(batTxt, _textFont, tb, new RectangleF(r.X + 25f, r.Y, r.Width - 26f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowBluetooth)
        {
            list.Add(new ZoneItem
            {
                Id = "bluetooth",
                Width = 24f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Bluetooth, "bluetooth"),
                OnRightClick = ToolbarSystemMonitor.OpenBluetoothSettings,
                Draw = (gfx, r, _) => DrawBluetoothGlyph(gfx, MathF.Round(r.X + (r.Width - 10f) * 0.5f), MathF.Round(r.Y + (r.Height - 13f) * 0.5f), text)
            });
        }

        if (_cfg.ShowVolume)
        {
            // Pure clean speaker icon only (scroll wheel adjusts ±4%, click opens Media & Volume popup, right-click mutes)
            list.Add(new ZoneItem
            {
                Id = "volume",
                Width = 26f,
                SupportsVolumeWheel = true,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Media, "volume"),
                OnRightClick = () => { _monitor.ToggleMute(); RenderAndCommit(force: true); },
                Draw = (gfx, r, _) => DrawVolumeGlyph(gfx, MathF.Round(r.X + (r.Width - 14f) * 0.5f), MathF.Round(r.Y + (r.Height - 12f) * 0.5f), s.VolumePct, s.IsMuted, s.IsMuted ? muted : text)
            });
        }

        if (_cfg.ShowQuickSettings)
        {
            list.Add(new ZoneItem
            {
                Id = "quick-settings",
                Width = 26f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.QuickSettings, "quick-settings"),
                OnRightClick = ToolbarSystemMonitor.OpenQuickSettings,
                Draw = (gfx, r, _) => DrawQuickSettingsGlyph(gfx, MathF.Round(r.X + (r.Width - 13f) * 0.5f), MathF.Round(r.Y + (r.Height - 11f) * 0.5f), text)
            });
        }

        if (_cfg.ShowDateTime && !_cfg.CenterClock)
        {
            list.Add(new ZoneItem
            {
                Id = "clock",
                Width = MeasureTextW(g, clockStr, _textFont) + 14f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Calendar, "clock"),
                OnRightClick = ToolbarSystemMonitor.OpenNotificationsAndCalendar,
                Draw = (gfx, r, _) =>
                {
                    using var tb = new SolidBrush(text);
                    gfx.DrawString(clockStr, _textFont, tb, r, _centerFmt);
                }
            });
        }

        if (_cfg.ShowPowerButton)
        {
            list.Add(new ZoneItem
            {
                Id = "power",
                Width = 26f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.PowerMenu, "power"),
                Draw = (gfx, r, _) => DrawPowerGlyph(gfx, MathF.Round(r.X + (r.Width - 12f) * 0.5f), MathF.Round(r.Y + (r.Height - 12f) * 0.5f), text)
            });
        }

        if (_cfg.ShowNotifications)
        {
            list.Add(new ZoneItem
            {
                Id = "notifications",
                Width = 26f,
                OnLeftClick = ToolbarSystemMonitor.OpenNotificationsAndCalendar,
                Draw = (gfx, r, _) => DrawBellGlyph(gfx, MathF.Round(r.X + (r.Width - 12f) * 0.5f), MathF.Round(r.Y + (r.Height - 13f) * 0.5f), text)
            });
        }

        return list;
    }

    // ---- Crisp Flat Vector Icons ----

    private static void DrawCpuGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.2f);
        g.DrawRectangle(pen, x + 2.5f, y + 2.5f, 7f, 7f);
        g.DrawLine(pen, x + 4.5f, y + 0.5f, x + 4.5f, y + 2.5f);
        g.DrawLine(pen, x + 7.5f, y + 0.5f, x + 7.5f, y + 2.5f);
        g.DrawLine(pen, x + 4.5f, y + 9.5f, x + 4.5f, y + 11.5f);
        g.DrawLine(pen, x + 7.5f, y + 9.5f, x + 7.5f, y + 11.5f);
        g.DrawLine(pen, x + 0.5f, y + 4.5f, x + 2.5f, y + 4.5f);
        g.DrawLine(pen, x + 0.5f, y + 7.5f, x + 2.5f, y + 7.5f);
        g.DrawLine(pen, x + 9.5f, y + 4.5f, x + 11.5f, y + 4.5f);
        g.DrawLine(pen, x + 9.5f, y + 7.5f, x + 11.5f, y + 7.5f);
    }

    private static void DrawRamGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.2f);
        g.DrawRectangle(pen, x + 0.8f, y + 2.5f, 10.4f, 6f);
        g.DrawLine(pen, x + 3f, y + 8.5f, x + 3f, y + 11f);
        g.DrawLine(pen, x + 6f, y + 8.5f, x + 6f, y + 11f);
        g.DrawLine(pen, x + 9f, y + 8.5f, x + 9f, y + 11f);
    }

    private static void DrawMusicNoteGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var br = new SolidBrush(c);
        g.DrawLine(pen, x + 4.2f, y + 9.5f, x + 4.2f, y + 2.5f);
        g.DrawLine(pen, x + 4.2f, y + 2.5f, x + 10.5f, y + 1.2f);
        g.DrawLine(pen, x + 10.5f, y + 1.2f, x + 10.5f, y + 8.2f);
        g.FillEllipse(br, x + 1.5f, y + 8.2f, 3.6f, 2.8f);
        g.FillEllipse(br, x + 7.8f, y + 7.0f, 3.6f, 2.8f);
    }

    private static void DrawPlayPauseGlyph(Graphics g, RectangleF r, bool playing, Color c)
    {
        using var br = new SolidBrush(c);
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (playing)
        {
            g.FillRectangle(br, cx - 3.6f, cy - 4.5f, 2.4f, 9f);
            g.FillRectangle(br, cx + 1.2f, cy - 4.5f, 2.4f, 9f);
        }
        else
        {
            g.FillPolygon(br, [new PointF(cx - 3.2f, cy - 4.8f), new PointF(cx + 4.8f, cy), new PointF(cx - 3.2f, cy + 4.8f)]);
        }
    }

    private static void DrawSkipGlyph(Graphics g, RectangleF r, bool next, Color c)
    {
        using var br = new SolidBrush(c);
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (next)
        {
            g.FillPolygon(br, [new PointF(cx - 4.5f, cy - 4f), new PointF(cx + 2f, cy), new PointF(cx - 4.5f, cy + 4f)]);
            g.FillRectangle(br, cx + 2.6f, cy - 4f, 1.8f, 8f);
        }
        else
        {
            g.FillRectangle(br, cx - 4.4f, cy - 4f, 1.8f, 8f);
            g.FillPolygon(br, [new PointF(cx + 4.5f, cy - 4f), new PointF(cx - 2f, cy), new PointF(cx + 4.5f, cy + 4f)]);
        }
    }

    private static void DrawNetworkGlyph(Graphics g, float x, float y, bool wifi, bool connected, Color c)
    {
        using var pen = new Pen(c, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (wifi)
        {
            g.DrawArc(pen, x + 0.5f, y + 1f, 13f, 13f, 225, 90);
            g.DrawArc(pen, x + 3f, y + 3.8f, 8f, 8f, 225, 90);
            using var br = new SolidBrush(c);
            g.FillEllipse(br, x + 5.7f, y + 8.6f, 2.6f, 2.6f);
        }
        else
        {
            g.DrawRectangle(pen, x + 1.5f, y + 1.5f, 11f, 7.5f);
            g.DrawLine(pen, x + 7f, y + 9f, x + 7f, y + 11.5f);
            g.DrawLine(pen, x + 4f, y + 11.5f, x + 10f, y + 11.5f);
        }
        if (!connected) g.DrawLine(pen, x + 1f, y + 11f, x + 13f, y + 1f);
    }

    private static void DrawBluetoothGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.25f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float mx = x + 5f;
        g.DrawLines(pen, [new PointF(x + 1.5f, y + 3.5f), new PointF(x + 8.5f, y + 9.2f), new PointF(mx, y + 12.2f), new PointF(mx, y + 0.8f), new PointF(x + 8.5f, y + 3.8f), new PointF(x + 1.5f, y + 9.5f)]);
    }

    private static void DrawVolumeGlyph(Graphics g, float x, float y, int pct, bool muted, Color c)
    {
        using var pen = new Pen(c, 1.3f) { StartCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPolygon(pen, [new PointF(x + 0.8f, y + 4.2f), new PointF(x + 3.5f, y + 4.2f), new PointF(x + 7f, y + 1.4f), new PointF(x + 7f, y + 10.6f), new PointF(x + 3.5f, y + 7.8f), new PointF(x + 0.8f, y + 7.8f)]);
        if (muted || pct == 0)
        {
            g.DrawLine(pen, x + 9.2f, y + 4.2f, x + 13f, y + 7.8f);
            g.DrawLine(pen, x + 13f, y + 4.2f, x + 9.2f, y + 7.8f);
        }
        else
        {
            if (pct >= 1) g.DrawArc(pen, x + 6.2f, y + 3.5f, 4.2f, 5f, -45, 90);
            if (pct >= 34) g.DrawArc(pen, x + 6.5f, y + 1.6f, 6.8f, 8.8f, -48, 96);
        }
    }

    private static void DrawBatteryGlyph(Graphics g, float x, float y, int pct, bool charging, Color outline, Color fill)
    {
        using (var cap = WonderTheme.RoundRect(new RectangleF(x + 0.5f, y + 0.8f, 14.5f, 8.4f), 2f))
        using (var pen = new Pen(outline, 1.2f))
            g.DrawPath(pen, cap);
        using (var nub = new SolidBrush(outline))
            g.FillRectangle(nub, x + 15.5f, y + 3.2f, 1.8f, 3.6f);
        float fw = Math.Clamp(pct / 100f, 0f, 1f) * 11.4f;
        if (fw > 0.5f)
        {
            using var fp = WonderTheme.RoundRect(new RectangleF(x + 2f, y + 2.3f, fw, 5.4f), 1.2f);
            using var fb = new SolidBrush(fill);
            g.FillPath(fb, fp);
        }
    }

    private static void DrawQuickSettingsGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.25f) { StartCap = LineCap.Round };
        using var br = new SolidBrush(c);
        g.DrawLine(pen, x + 0.5f, y + 2.8f, x + 12.5f, y + 2.8f);
        g.FillEllipse(br, x + 2.5f, y + 0.8f, 4f, 4f);
        g.DrawLine(pen, x + 0.5f, y + 8.4f, x + 12.5f, y + 8.4f);
        g.FillEllipse(br, x + 7f, y + 6.4f, 4f, 4f);
    }

    private static void DrawBellGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.25f) { StartCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawArc(pen, x + 2f, y + 1f, 8f, 8f, 180, 180);
        g.DrawLine(pen, x + 2f, y + 5f, x + 1.2f, y + 9.5f);
        g.DrawLine(pen, x + 10f, y + 5f, x + 10.8f, y + 9.5f);
        g.DrawLine(pen, x + 0.8f, y + 9.5f, x + 11.2f, y + 9.5f);
        g.DrawArc(pen, x + 4.4f, y + 9.6f, 3.2f, 2.4f, 0, 180);
    }

    private static void DrawPowerGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.35f) { StartCap = LineCap.Round };
        g.DrawArc(pen, x + 1f, y + 1.8f, 10f, 10f, -55, 290);
        g.DrawLine(pen, x + 6f, y + 0.5f, x + 6f, y + 6.2f);
    }

    // ---- Interactions ----

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(e.Location));
        if (hit != null)
        {
            _pressedId = hit.Id;
            RenderAndCommit(force: true);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!string.IsNullOrEmpty(_pressedId))
        {
            _pressedId = "";
            RenderAndCommit(force: true);
        }
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(e.Location));
        if (e.Button == MouseButtons.Left)
            hit?.OnLeftClick?.Invoke();
        else if (e.Button == MouseButtons.Right)
        {
            if (hit?.OnRightClick != null) hit.OnRightClick();
            else ShowContextMenu(e.Location);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(e.Location));
        if (hit is { SupportsVolumeWheel: true })
        {
            _monitor.AdjustVolume(e.Delta > 0 ? 4 : -4);
            RenderAndCommit(force: true);
        }
    }

    private void ToggleFlyout(ToolbarFlyoutKind kind, string anchorId)
    {
        if (_activeFlyout != null && !_activeFlyout.IsDisposed)
        {
            bool same = _activeFlyout.Kind == kind;
            _activeFlyout.Close();
            if (same) return;
        }

        var hit = _hits.FirstOrDefault(h => h.Id == anchorId);
        int ax = hit != null ? Left + (int)(hit.Bounds.X + hit.Bounds.Width * 0.5f) : Left + Width / 2;
        int ay = IsBottom
            ? Top + (hit != null ? (int)hit.Bounds.Top - 4 : 0)
            : Top + (hit != null ? (int)hit.Bounds.Bottom + 4 : _surfH);

        _popupOpen = true;
        _activeFlyout = new ToolbarFlyoutForm(
            _cfg,
            _monitor,
            kind,
            new Point(ax, ay),
            openUpward: IsBottom,
            onStateChanged: () => RenderAndCommit(force: true),
            onClosed: () =>
            {
                _popupOpen = false;
                _activeFlyout = null;
                WakeAnimator();
            });
        _activeFlyout.Show();
    }

    private void ShowContextMenu(Point localPt)
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
        menu.Items.Add("Fancy Toolbar Settings...", null, (_, _) => _onOpenSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("System Telemetry", null, (_, _) => ToggleFlyout(ToolbarFlyoutKind.Performance, "cpu"));
        menu.Items.Add("Quick Settings", null, (_, _) => ToggleFlyout(ToolbarFlyoutKind.QuickSettings, "quick-settings"));
        menu.Items.Add("Power Menu", null, (_, _) => ToggleFlyout(ToolbarFlyoutKind.PowerMenu, "power"));

        _popupOpen = true;
        menu.Closed += (_, _) =>
        {
            _popupOpen = false;
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => { try { menu.Dispose(); } catch { } });
            WakeAnimator();
        };
        menu.Show(this, localPt);
    }

    private static void OpenTaskView()
    {
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(0x09, 0, 0, UIntPtr.Zero);
        keybd_event(0x09, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    // ---- Surface & Win32 ----

    private void CreateSurface(int w, int h)
    {
        DisposeSurface();
        _surfW = Math.Max(64, w);
        _surfH = Math.Max(22, h);

        var bmi = new Win32.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
            biWidth = _surfW,
            biHeight = -_surfH,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        _hdcMem = Win32.CreateCompatibleDC(hdcScreen);
        _hDib = Win32.CreateDIBSection(_hdcMem, ref bmi, 0, out _pBits, IntPtr.Zero, 0);
        _hOldBmp = Win32.SelectObject(_hdcMem, _hDib);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);

        _surfaceBmp = new Bitmap(_surfW, _surfH, _surfW * 4, PixelFormat.Format32bppPArgb, _pBits);
        _surfaceGfx = Graphics.FromImage(_surfaceBmp);
    }

    private void DisposeSurface()
    {
        _surfaceGfx?.Dispose(); _surfaceGfx = null;
        _surfaceBmp?.Dispose(); _surfaceBmp = null;
        if (_hdcMem != IntPtr.Zero)
        {
            if (_hOldBmp != IntPtr.Zero) Win32.SelectObject(_hdcMem, _hOldBmp);
            if (_hDib != IntPtr.Zero) Win32.DeleteObject(_hDib);
            Win32.DeleteDC(_hdcMem);
            _hdcMem = _hDib = _hOldBmp = _pBits = IntPtr.Zero;
        }
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_DISPLAYCHANGE = 0x007E;
        const int WM_DPICHANGED = 0x02E0;
        if (m.Msg is WM_DISPLAYCHANGE or WM_DPICHANGED)
            BeginInvoke(() => { RebuildSurfaceBounds(); RenderAndCommit(force: true); });
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _idleTimer.Stop();
            _idleTimer.Dispose();
            try { _animCts.Cancel(); } catch { }
            try { _animWake.Set(); } catch { }
            try { _vsyncThread?.Join(150); } catch { }
            _animCts.Dispose();
            _animWake.Dispose();
            try { _activeFlyout?.Close(); } catch { }
            _activeFlyout?.Dispose();
            _textFont?.Dispose();
            _semiFont?.Dispose();
            _smallFont?.Dispose();
            _centerFmt.Dispose();
            _leftFmt.Dispose();
            DisposeSurface();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable()) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? WonderTheme.TextMain : WonderTheme.TextMuted;
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(18, 22, 20);
        public override Color MenuBorder => Color.FromArgb(44, 52, 48);
        public override Color MenuItemSelected => Color.FromArgb(26, 52, 34);
        public override Color MenuItemBorder => Color.FromArgb(59, 255, 83);
        public override Color SeparatorDark => Color.FromArgb(36, 46, 40);
        public override Color SeparatorLight => Color.FromArgb(36, 46, 40);
    }
}
