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
/// Interactive per-pixel alpha layered Fancy Toolbar overlay with 3 modular zones (Left | Center | Right),
/// custom module visuals (circular CPU/RAM arc gauges, inline volume bar, media pulse bars),
/// custom anti-aliased module flyouts, DWM VSync spring slide/hover animations, and off-thread telemetry.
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

    // DWM VSync animator (0% CPU when idle, exact monitor refresh rate when sliding or hovering)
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

    // Smooth animated hover pill state
    private readonly List<ModuleHit> _hits = [];
    private string _hoveredId = "";
    private float _hoverX, _hoverXVel, _hoverW, _hoverWVel, _hoverY, _hoverH, _hoverAlpha;
    private bool _hasHoverPos;
    private string _lastRenderKey = "";

    private Font _textFont = null!;
    private Font _boldFont = null!;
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
        if (!IsDisposed && !_animWake.IsSet)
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
        _boldFont?.Dispose();
        _smallFont?.Dispose();
        _textFont = new Font("Segoe UI Semibold", sz, FontStyle.Regular, GraphicsUnit.Pixel);
        _boldFont = new Font("Segoe UI", sz, FontStyle.Bold, GraphicsUnit.Pixel);
        _smallFont = new Font("Segoe UI Semibold", Math.Max(9.5f, sz - 0.8f), FontStyle.Regular, GraphicsUnit.Pixel);
        _cachedFontSize = sz;
    }

    private bool IsBottom => _cfg.Position.Equals("Bottom", StringComparison.OrdinalIgnoreCase);

    private Rectangle GetOverlayBounds()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        int barH = Math.Clamp(_cfg.BarHeight, 26, 44);
        int margin = _cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 24);
        int surfH = barH + margin + 12;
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
        int h = Math.Clamp(_cfg.BarHeight, 26, 44) + (_cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 24));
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
        if (inOverlay || inEdge || needSlide || _hoverAlpha > 0.01f)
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

        ModuleHit? hoveredHit = null;
        if (inOverlay && _revealProgress > 0.65f)
        {
            for (int i = 0; i < _hits.Count; i++)
            {
                if (_hits[i].Bounds.Contains(localCursor)) { hoveredHit = _hits[i]; break; }
            }
        }

        string nextHover = hoveredHit?.Id ?? "";
        if (nextHover != _hoveredId)
        {
            _hoveredId = nextHover;
            Cursor = string.IsNullOrEmpty(_hoveredId) ? Cursors.Default : Cursors.Hand;
        }

        bool cursorOverBar = inOverlay && _revealProgress > 0.4f &&
            (hoveredHit != null || (_cfg.BarStyle != "Floating Pills" && localCursor.Y >= 0 && localCursor.Y <= _surfH));
        UpdateAutoHide(nowMs, inEdge, cursorOverBar);

        // Smooth critically-damped auto-hide slide spring
        float targetReveal = _wantVisible ? 1f : 0f;
        StepSpring(ref _revealProgress, ref _revealVel, targetReveal, _wantVisible ? 18f : 13.5f, dt);
        _revealProgress = Math.Clamp(_revealProgress, 0f, 1f);
        bool sliding = MathF.Abs(targetReveal - _revealProgress) > 0.0015f || MathF.Abs(_revealVel) > 0.004f;
        if (!sliding) { _revealProgress = targetReveal; _revealVel = 0f; }

        // Smooth sliding & fading hover highlight capsule
        bool hoverMoving = false;
        float targetHoverAlpha = hoveredHit != null ? 1f : 0f;
        _hoverAlpha += (targetHoverAlpha - _hoverAlpha) * (1f - MathF.Exp(-22f * dt));
        if (MathF.Abs(targetHoverAlpha - _hoverAlpha) > 0.006f) hoverMoving = true;
        else _hoverAlpha = targetHoverAlpha;

        if (hoveredHit != null)
        {
            if (!_hasHoverPos || MathF.Abs(hoveredHit.Bounds.X - _hoverX) > 220f)
            {
                // Snap immediately if jumping across separate pills (Left -> Center -> Right)
                _hoverX = hoveredHit.Bounds.X;
                _hoverW = hoveredHit.Bounds.Width;
                _hoverXVel = _hoverWVel = 0f;
                _hasHoverPos = true;
            }
            else
            {
                StepSpring(ref _hoverX, ref _hoverXVel, hoveredHit.Bounds.X, 28f, dt);
                StepSpring(ref _hoverW, ref _hoverWVel, hoveredHit.Bounds.Width, 28f, dt);
                if (MathF.Abs(hoveredHit.Bounds.X - _hoverX) > 0.1f || MathF.Abs(hoveredHit.Bounds.Width - _hoverW) > 0.1f)
                    hoverMoving = true;
            }
            _hoverY = hoveredHit.Bounds.Y;
            _hoverH = hoveredHit.Bounds.Height;
        }
        else if (_hoverAlpha < 0.01f)
        {
            _hasHoverPos = false;
        }

        bool activeAnim = sliding || hoverMoving || inOverlay || inEdge;
        RenderAndCommit(force: sliding || hoverMoving);

        if (!activeAnim)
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
        sb.Append(clockStr).Append('|').Append(_hoveredId).Append('|').Append((int)(_hoverAlpha * 100))
          .Append('|').Append((int)_hoverX).Append('|').Append((int)(_revealProgress * 100));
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

    private sealed class ZoneSegment
    {
        public string Id = "";
        public float Width;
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

        int barH = Math.Clamp(_cfg.BarHeight, 26, 44);
        int margin = _cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 24);
        int sidePad = Math.Clamp(_cfg.SidePadding, 4, 24);
        float radius = _cfg.BarStyle == "Full Bar" ? 0f : Math.Clamp(_cfg.CornerRadius, 0, barH / 2);

        float eased = 1f - MathF.Pow(1f - _revealProgress, 3f);
        float slideOffset = (1f - eased) * (barH + margin + 12f);
        float barY = IsBottom ? (_surfH - margin - barH + slideOffset) : (margin - slideOffset);

        Color bgBase = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color bdBase = WonderTheme.FromHex(_cfg.BorderColor, 255);
        Color textCol = WonderTheme.FromHex(_cfg.TextColor, 255);
        Color mutedCol = WonderTheme.FromHex(_cfg.MutedColor, 255);
        Color accentCol = WonderTheme.FromHex(_cfg.AccentColor, 255);
        int bgAlpha = Math.Clamp((int)(Math.Clamp(_cfg.BgOpacity, 40, 252) * eased), 0, 252);
        int bdAlpha = Math.Clamp((int)(Math.Clamp(_cfg.BorderOpacity, 0, 255) * eased), 0, 255);

        var leftSegs = BuildLeftSegments(g, textCol, mutedCol, accentCol);
        var centerSegs = BuildCenterSegments(g, clockStr, textCol, mutedCol, accentCol);
        var rightSegs = BuildRightSegments(g, textCol, mutedCol, accentCol);

        const float gap = 3f;

        if (_cfg.BarStyle == "Floating Pills")
        {
            float leftW = MathF.Round(MeasureZoneWidth(leftSegs, gap, sidePad));
            float centerW = MathF.Round(MeasureZoneWidth(centerSegs, gap, sidePad));
            float rightW = MathF.Round(MeasureZoneWidth(rightSegs, gap, sidePad));

            if (leftSegs.Count > 0)
            {
                var rL = new RectangleF(margin, MathF.Round(barY), leftW, barH);
                DrawGlassPill(g, rL, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false, eased);
                DrawSmoothHoverPillIfInside(g, rL, accentCol, eased);
                RenderZone(g, leftSegs, rL.X + sidePad, rL.Y, barH, gap);
            }

            if (centerSegs.Count > 0)
            {
                float cx = MathF.Round((_surfW - centerW) * 0.5f);
                if (leftSegs.Count > 0) cx = MathF.Max(cx, margin + leftW + 8f);
                if (rightSegs.Count > 0) cx = MathF.Min(cx, _surfW - margin - rightW - centerW - 8f);
                var rC = new RectangleF(cx, MathF.Round(barY), centerW, barH);
                DrawGlassPill(g, rC, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false, eased);
                DrawSmoothHoverPillIfInside(g, rC, accentCol, eased);
                RenderZone(g, centerSegs, rC.X + sidePad, rC.Y, barH, gap);
            }

            if (rightSegs.Count > 0)
            {
                var rR = new RectangleF(_surfW - margin - rightW, MathF.Round(barY), rightW, barH);
                DrawGlassPill(g, rR, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false, eased);
                DrawSmoothHoverPillIfInside(g, rR, accentCol, eased);
                RenderZone(g, rightSegs, rR.X + sidePad, rR.Y, barH, gap);
            }
        }
        else
        {
            bool isFull = _cfg.BarStyle == "Full Bar";
            var barRect = new RectangleF(margin, MathF.Round(barY), _surfW - margin * 2, barH);
            DrawGlassPill(g, barRect, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: isFull, eased);
            DrawSmoothHoverPillIfInside(g, barRect, accentCol, eased);

            if (leftSegs.Count > 0)
                RenderZone(g, leftSegs, barRect.X + sidePad, barRect.Y, barH, gap);

            if (centerSegs.Count > 0)
            {
                float cContentW = MeasureContentOnly(centerSegs, gap);
                float cx = MathF.Round((_surfW - cContentW) * 0.5f);
                RenderZone(g, centerSegs, cx, barRect.Y, barH, gap);
            }

            if (rightSegs.Count > 0)
            {
                float rContentW = MeasureContentOnly(rightSegs, gap);
                float rx = MathF.Round(barRect.Right - sidePad - rContentW);
                RenderZone(g, rightSegs, rx, barRect.Y, barH, gap);
            }
        }
    }

    private void DrawSmoothHoverPillIfInside(Graphics g, RectangleF container, Color accent, float eased)
    {
        if (!_hasHoverPos || _hoverAlpha <= 0.01f || _hoverW <= 2f) return;
        float midX = _hoverX + _hoverW * 0.5f;
        if (midX < container.Left || midX > container.Right) return;

        var hr = new RectangleF(MathF.Round(_hoverX), MathF.Round(_hoverY), MathF.Round(_hoverW), MathF.Round(_hoverH));
        using var hp = WonderTheme.RoundRect(hr, MathF.Min(7f, _hoverH * 0.35f));
        using var hb = new SolidBrush(Color.FromArgb(Math.Clamp((int)(28 * _hoverAlpha * eased), 0, 38), accent));
        using var hpen = new Pen(Color.FromArgb(Math.Clamp((int)(78 * _hoverAlpha * eased), 0, 96), accent), 1f);
        g.FillPath(hb, hp);
        g.DrawPath(hpen, hp);
    }

    private void DrawGlassPill(Graphics g, RectangleF r, float radius, Color bg, int bgAlpha, Color bd, int bdAlpha, bool fullBar, float eased)
    {
        if (!fullBar)
        {
            for (int s = 2; s >= 1; s--)
            {
                float sp = s * 2.2f;
                int sa = Math.Clamp((int)(24 * eased * (1f - s / 3.2f)), 2, 28);
                using var shPath = WonderTheme.RoundRect(new RectangleF(r.X - sp * 0.5f, r.Y + sp * 0.6f, r.Width + sp, r.Height + sp * 0.6f), radius + sp * 0.3f);
                using var shBrush = new SolidBrush(Color.FromArgb(sa, 0, 0, 0));
                g.FillPath(shBrush, shPath);
            }
        }

        using var path = radius > 0.5f ? WonderTheme.RoundRect(r, radius) : null;
        var topCol = Color.FromArgb(bgAlpha, Math.Min(255, bg.R + 10), Math.Min(255, bg.G + 14), Math.Min(255, bg.B + 12));
        var botCol = Color.FromArgb(bgAlpha, bg.R, bg.G, bg.B);

        using (var grad = new LinearGradientBrush(new RectangleF(r.X, r.Y, Math.Max(1f, r.Width), Math.Max(1f, r.Height)), topCol, botCol, 90f))
        {
            if (path != null) g.FillPath(grad, path);
            else g.FillRectangle(grad, r);
        }

        if (r.Height >= 18f)
        {
            var sheenRect = new RectangleF(r.X + 1f, r.Y + 0.5f, Math.Max(1f, r.Width - 2f), r.Height * 0.45f);
            using var sheenGrad = new LinearGradientBrush(sheenRect, Color.FromArgb((int)(18 * eased), 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f);
            if (path != null)
            {
                var oldClip = g.Clip;
                g.SetClip(path, CombineMode.Intersect);
                g.FillRectangle(sheenGrad, sheenRect);
                g.Clip = oldClip;
            }
            else g.FillRectangle(sheenGrad, sheenRect);
        }

        if (bdAlpha > 0)
        {
            using var pen = new Pen(Color.FromArgb(bdAlpha, bd), 1f);
            if (fullBar)
            {
                float lineY = IsBottom ? r.Y + 0.5f : r.Bottom - 0.5f;
                g.DrawLine(pen, r.X, lineY, r.Right, lineY);
            }
            else if (path != null) g.DrawPath(pen, path);
            else g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }
    }

    private void RenderZone(Graphics g, List<ZoneSegment> segs, float startX, float barY, float barH, float gap)
    {
        float x = startX;
        float itemH = Math.Max(20f, barH - 6f);
        float itemY = barY + (barH - itemH) * 0.5f;

        for (int i = 0; i < segs.Count; i++)
        {
            var seg = segs[i];
            var rect = new RectangleF(x, itemY, seg.Width, itemH);
            bool hovered = _hoveredId == seg.Id;

            seg.Draw?.Invoke(g, rect, hovered);

            _hits.Add(new ModuleHit
            {
                Id = seg.Id,
                Bounds = rect,
                OnLeftClick = seg.OnLeftClick,
                OnRightClick = seg.OnRightClick,
                SupportsVolumeWheel = seg.SupportsVolumeWheel
            });

            x += seg.Width + gap;
        }
    }

    private static float MeasureContentOnly(List<ZoneSegment> segs, float gap)
    {
        if (segs.Count == 0) return 0f;
        float w = 0f;
        for (int i = 0; i < segs.Count; i++) w += segs[i].Width;
        return w + (segs.Count - 1) * gap;
    }

    private static float MeasureZoneWidth(List<ZoneSegment> segs, float gap, float sidePad) =>
        segs.Count == 0 ? 0f : MeasureContentOnly(segs, gap) + sidePad * 2f;

    private float MeasureTextW(Graphics g, string text, Font font) =>
        g.MeasureString(text, font, 600, StringFormat.GenericTypographic).Width;

    private List<ZoneSegment> BuildLeftSegments(Graphics g, Color text, Color muted, Color accent)
    {
        var list = new List<ZoneSegment>();
        var s = _monitor.Current;

        if (_cfg.ShowUserMenu)
        {
            string user = s.UserName;
            string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();
            float tw = MeasureTextW(g, user, _boldFont);
            list.Add(new ZoneSegment
            {
                Id = "user",
                Width = 28f + tw + 10f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.UserPower, "user"),
                Draw = (gfx, r, hov) =>
                {
                    float d = Math.Min(19f, r.Height - 3f);
                    var av = new RectangleF(r.X + 5f, r.Y + (r.Height - d) * 0.5f, d, d);
                    using (var ab = new SolidBrush(Color.FromArgb(hov ? 78 : 44, accent))) gfx.FillEllipse(ab, av);
                    using (var ap = new Pen(Color.FromArgb(195, accent), 1.3f)) gfx.DrawEllipse(ap, av);
                    using (var at = new SolidBrush(accent)) gfx.DrawString(initial, _smallFont, at, av, _centerFmt);
                    using (var tb = new SolidBrush(text)) gfx.DrawString(user, _boldFont, tb, new RectangleF(av.Right + 6f, r.Y, r.Width - d - 12f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowActiveApp)
        {
            string app = string.IsNullOrWhiteSpace(s.ActiveAppName) ? "Desktop" : s.ActiveAppName;
            float w = Math.Clamp(MeasureTextW(g, app, _textFont) + 18f, 54f, 165f);
            list.Add(new ZoneSegment
            {
                Id = "active-app",
                Width = w,
                OnLeftClick = OpenTaskView,
                Draw = (gfx, r, hov) =>
                {
                    using var tb = new SolidBrush(hov ? text : muted);
                    gfx.DrawString(app, _textFont, tb, new RectangleF(r.X + 8f, r.Y, r.Width - 16f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowCpuUsage)
        {
            string txt = $"{s.CpuPct}%";
            Color ringCol = s.CpuPct >= 88 ? Color.FromArgb(255, 248, 113, 113)
                          : s.CpuPct >= 65 ? Color.FromArgb(255, 251, 191, 36) : accent;
            float w = 24f + MeasureTextW(g, "CPU " + txt, _smallFont) + 10f;
            list.Add(new ZoneSegment
            {
                Id = "cpu",
                Width = w,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "cpu"),
                Draw = (gfx, r, _) =>
                {
                    DrawMiniArcGauge(gfx, r.X + 6f, r.Y + (r.Height - 13f) * 0.5f, 13f, s.CpuPct / 100f, ringCol);
                    float tx = r.X + 23f;
                    float lblW = MeasureTextW(g, "CPU ", _smallFont);
                    using (var mb = new SolidBrush(muted)) gfx.DrawString("CPU ", _smallFont, mb, new RectangleF(tx, r.Y, lblW + 6f, r.Height), _leftFmt);
                    using (var vb = new SolidBrush(s.CpuPct >= 65 ? ringCol : text)) gfx.DrawString(txt, _smallFont, vb, new RectangleF(tx + lblW, r.Y, r.Right - tx - lblW, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowRamUsage)
        {
            string txt = $"{s.RamPct}%";
            Color ringCol = s.RamPct >= 88 ? Color.FromArgb(255, 248, 113, 113)
                          : s.RamPct >= 72 ? Color.FromArgb(255, 251, 191, 36) : Color.FromArgb(255, 74, 222, 128);
            float w = 24f + MeasureTextW(g, "RAM " + txt, _smallFont) + 10f;
            list.Add(new ZoneSegment
            {
                Id = "ram",
                Width = w,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "ram"),
                Draw = (gfx, r, _) =>
                {
                    DrawMiniArcGauge(gfx, r.X + 6f, r.Y + (r.Height - 13f) * 0.5f, 13f, s.RamPct / 100f, ringCol);
                    float tx = r.X + 23f;
                    float lblW = MeasureTextW(g, "RAM ", _smallFont);
                    using (var mb = new SolidBrush(muted)) gfx.DrawString("RAM ", _smallFont, mb, new RectangleF(tx, r.Y, lblW + 6f, r.Height), _leftFmt);
                    using (var vb = new SolidBrush(s.RamPct >= 72 ? ringCol : text)) gfx.DrawString(txt, _smallFont, vb, new RectangleF(tx + lblW, r.Y, r.Right - tx - lblW, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowNetSpeed)
        {
            string down = $"↓{ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}";
            string up = $"↑{ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}";
            float dw = MeasureTextW(g, down, _smallFont);
            float uw = MeasureTextW(g, up, _smallFont);
            list.Add(new ZoneSegment
            {
                Id = "net-speed",
                Width = dw + uw + 22f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "net-speed"),
                Draw = (gfx, r, _) =>
                {
                    using (var db = new SolidBrush(accent))
                        gfx.DrawString(down, _smallFont, db, new RectangleF(r.X + 7f, r.Y, dw + 6f, r.Height), _leftFmt);
                    using (var ub = new SolidBrush(Color.FromArgb(225, 96, 165, 250)))
                        gfx.DrawString(up, _smallFont, ub, new RectangleF(r.X + 13f + dw, r.Y, uw + 6f, r.Height), _leftFmt);
                }
            });
        }

        return list;
    }

    private List<ZoneSegment> BuildCenterSegments(Graphics g, string clockStr, Color text, Color muted, Color accent)
    {
        var list = new List<ZoneSegment>();
        var s = _monitor.Current;

        if (_cfg.ShowDateTime)
        {
            float w = MeasureTextW(g, clockStr, _boldFont) + 18f;
            list.Add(new ZoneSegment
            {
                Id = "clock",
                Width = w,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Calendar, "clock"),
                OnRightClick = ToolbarSystemMonitor.OpenNotificationsAndCalendar,
                Draw = (gfx, r, _) =>
                {
                    using var tb = new SolidBrush(text);
                    gfx.DrawString(clockStr, _boldFont, tb, r, _centerFmt);
                }
            });
        }

        if (_cfg.ShowMediaPill)
        {
            bool hasTitle = !string.IsNullOrWhiteSpace(s.MediaTitle);
            string label = hasTitle ? s.MediaTitle : "Media";
            if (label.Length > 24) label = label[..23] + "…";
            float w = 28f + MeasureTextW(g, label, _smallFont) + 12f;
            list.Add(new ZoneSegment
            {
                Id = "media",
                Width = Math.Min(w, 224f),
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.AudioMedia, "media"),
                OnRightClick = () => { ToolbarSystemMonitor.SendMediaPlayPause(); _lastTelemetryTick = 0; },
                Draw = (gfx, r, hov) =>
                {
                    // Subtle inner capsule chip for media
                    using (var mp = WonderTheme.RoundRect(r, MathF.Min(9f, r.Height * 0.45f)))
                    using (var mb = new SolidBrush(Color.FromArgb(s.MediaPlaying ? 26 : 14, accent)))
                        gfx.FillPath(mb, mp);

                    DrawMediaEqGlyph(gfx, r.X + 8f, r.Y + (r.Height - 11f) * 0.5f, s.MediaPlaying, hov || s.MediaPlaying ? accent : muted);
                    using var tb = new SolidBrush(hasTitle ? text : muted);
                    gfx.DrawString(label, _smallFont, tb, new RectangleF(r.X + 24f, r.Y, r.Width - 30f, r.Height), _leftFmt);
                }
            });
        }

        return list;
    }

    private List<ZoneSegment> BuildRightSegments(Graphics g, Color text, Color muted, Color accent)
    {
        var list = new List<ZoneSegment>();
        var s = _monitor.Current;

        if (_cfg.ShowNetwork)
        {
            list.Add(new ZoneSegment
            {
                Id = "network",
                Width = 28f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.QuickControls, "network"),
                OnRightClick = ToolbarSystemMonitor.OpenNetworkSettings,
                Draw = (gfx, r, hov) =>
                {
                    Color c = !s.NetConnected ? Color.FromArgb(230, 248, 113, 113) : (hov ? accent : text);
                    DrawNetworkGlyph(gfx, r.X + (r.Width - 14f) * 0.5f, r.Y + (r.Height - 12f) * 0.5f, s.IsWifi, s.NetConnected, c);
                }
            });
        }

        if (_cfg.ShowBluetooth)
        {
            list.Add(new ZoneSegment
            {
                Id = "bluetooth",
                Width = 26f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.QuickControls, "bluetooth"),
                OnRightClick = ToolbarSystemMonitor.OpenBluetoothSettings,
                Draw = (gfx, r, hov) =>
                {
                    DrawBluetoothGlyph(gfx, r.X + (r.Width - 10f) * 0.5f, r.Y + (r.Height - 13f) * 0.5f, hov ? accent : muted);
                }
            });
        }

        if (_cfg.ShowVolume)
        {
            string volTxt = s.IsMuted ? "Mute" : $"{s.VolumePct}%";
            float txtW = MeasureTextW(g, volTxt, _smallFont);
            // Speaker + inline mini volume bar + percentage
            float w = 23f + 26f + txtW + 12f;
            list.Add(new ZoneSegment
            {
                Id = "volume",
                Width = w,
                SupportsVolumeWheel = true,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.AudioMedia, "volume"),
                OnRightClick = () => { _monitor.ToggleMute(); RenderAndCommit(force: true); },
                Draw = (gfx, r, hov) =>
                {
                    Color ic = s.IsMuted ? Color.FromArgb(235, 248, 113, 113) : (hov ? accent : text);
                    DrawVolumeGlyph(gfx, r.X + 6f, r.Y + (r.Height - 12f) * 0.5f, s.VolumePct, s.IsMuted, ic);

                    // Inline mini volume progress bar
                    var barR = new RectangleF(r.X + 23f, r.Y + (r.Height - 4.5f) * 0.5f, 24f, 4.5f);
                    using (var bp = WonderTheme.RoundRect(barR, 2.2f))
                    using (var bb = new SolidBrush(Color.FromArgb(46, 255, 255, 255)))
                        gfx.FillPath(bb, bp);
                    if (!s.IsMuted && s.VolumePct > 0)
                    {
                        float fw = MathF.Max(4f, barR.Width * Math.Clamp(s.VolumePct / 100f, 0f, 1f));
                        using var fp = WonderTheme.RoundRect(new RectangleF(barR.X, barR.Y, fw, barR.Height), 2.2f);
                        using var fb = new SolidBrush(accent);
                        gfx.FillPath(fb, fp);
                    }

                    using var tb = new SolidBrush(s.IsMuted ? muted : text);
                    gfx.DrawString(volTxt, _smallFont, tb, new RectangleF(barR.Right + 5f, r.Y, txtW + 6f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowBattery && s.HasBattery)
        {
            string batTxt = $"{s.BatteryPct}%";
            float w = 29f + MeasureTextW(g, batTxt, _smallFont) + 8f;
            list.Add(new ZoneSegment
            {
                Id = "battery",
                Width = w,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.QuickControls, "battery"),
                Draw = (gfx, r, hov) =>
                {
                    Color fillCol = s.IsCharging ? accent
                                  : s.BatteryPct <= 20 ? Color.FromArgb(255, 248, 113, 113) : text;
                    DrawBatteryGlyph(gfx, r.X + 6f, r.Y + (r.Height - 11f) * 0.5f, s.BatteryPct, s.IsCharging, hov ? accent : text, fillCol);
                    using var tb = new SolidBrush(text);
                    gfx.DrawString(batTxt, _smallFont, tb, new RectangleF(r.X + 28f, r.Y, r.Width - 30f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowQuickSettings)
        {
            list.Add(new ZoneSegment
            {
                Id = "quick-settings",
                Width = 26f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.QuickControls, "quick-settings"),
                OnRightClick = ToolbarSystemMonitor.OpenQuickSettings,
                Draw = (gfx, r, hov) => DrawQuickSettingsGlyph(gfx, r.X + (r.Width - 13f) * 0.5f, r.Y + (r.Height - 11f) * 0.5f, hov ? accent : muted)
            });
        }

        if (_cfg.ShowNotifications)
        {
            list.Add(new ZoneSegment
            {
                Id = "notifications",
                Width = 26f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Calendar, "notifications"),
                OnRightClick = ToolbarSystemMonitor.OpenNotificationsAndCalendar,
                Draw = (gfx, r, hov) => DrawBellGlyph(gfx, r.X + (r.Width - 12f) * 0.5f, r.Y + (r.Height - 13f) * 0.5f, hov ? accent : muted)
            });
        }

        if (_cfg.ShowPowerButton)
        {
            list.Add(new ZoneSegment
            {
                Id = "power",
                Width = 28f,
                OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.UserPower, "power"),
                Draw = (gfx, r, hov) => DrawPowerGlyph(gfx, r.X + (r.Width - 12f) * 0.5f, r.Y + (r.Height - 12f) * 0.5f, hov ? Color.FromArgb(255, 248, 113, 113) : muted)
            });
        }

        return list;
    }

    // ---- Crisp Anti-Aliased Custom Module Glyphs ----

    private static void DrawMiniArcGauge(Graphics g, float x, float y, float d, float pct, Color col)
    {
        using var track = new Pen(Color.FromArgb(46, 255, 255, 255), 2.1f);
        g.DrawEllipse(track, x + 1f, y + 1f, d - 2f, d - 2f);
        float sweep = Math.Clamp(pct, 0.04f, 1f) * 360f;
        using var arc = new Pen(col, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(arc, x + 1f, y + 1f, d - 2f, d - 2f, -90f, sweep);
    }

    private static void DrawMediaEqGlyph(Graphics g, float x, float y, bool playing, Color c)
    {
        using var br = new SolidBrush(c);
        if (playing)
        {
            // Crisp 3-bar audio badge
            using var p1 = WonderTheme.RoundRect(new RectangleF(x + 1f, y + 3.5f, 2.4f, 7.5f), 1.2f);
            using var p2 = WonderTheme.RoundRect(new RectangleF(x + 4.8f, y + 1f, 2.4f, 10f), 1.2f);
            using var p3 = WonderTheme.RoundRect(new RectangleF(x + 8.6f, y + 4.8f, 2.4f, 6.2f), 1.2f);
            g.FillPath(br, p1);
            g.FillPath(br, p2);
            g.FillPath(br, p3);
        }
        else
        {
            g.FillPolygon(br, [new PointF(x + 2f, y + 0.8f), new PointF(x + 10.5f, y + 5.5f), new PointF(x + 2f, y + 10.2f)]);
        }
    }

    private static void DrawNetworkGlyph(Graphics g, float x, float y, bool wifi, bool connected, Color c)
    {
        using var pen = new Pen(c, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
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
        if (!connected)
            g.DrawLine(pen, x + 1f, y + 11f, x + 13f, y + 1f);
    }

    private static void DrawBluetoothGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float mx = x + 5f;
        g.DrawLines(pen, [new PointF(x + 1.5f, y + 3.5f), new PointF(x + 8.5f, y + 9.2f), new PointF(mx, y + 12.2f), new PointF(mx, y + 0.8f), new PointF(x + 8.5f, y + 3.8f), new PointF(x + 1.5f, y + 9.5f)]);
    }

    private static void DrawVolumeGlyph(Graphics g, float x, float y, int pct, bool muted, Color c)
    {
        using var br = new SolidBrush(c);
        g.FillPolygon(br, [new PointF(x + 0.5f, y + 4f), new PointF(x + 3.5f, y + 4f), new PointF(x + 7f, y + 1f), new PointF(x + 7f, y + 11f), new PointF(x + 3.5f, y + 8f), new PointF(x + 0.5f, y + 8f)]);
        using var pen = new Pen(c, 1.35f) { StartCap = LineCap.Round };
        if (muted || pct == 0)
        {
            g.DrawLine(pen, x + 9f, y + 4f, x + 13f, y + 8f);
            g.DrawLine(pen, x + 13f, y + 4f, x + 9f, y + 8f);
        }
        else
        {
            g.DrawArc(pen, x + 6f, y + 3.2f, 4.5f, 5.6f, -45, 90);
            if (pct >= 45) g.DrawArc(pen, x + 6.5f, y + 1.2f, 7f, 9.6f, -48, 96);
        }
    }

    private static void DrawBatteryGlyph(Graphics g, float x, float y, int pct, bool charging, Color outline, Color fill)
    {
        using (var cap = WonderTheme.RoundRect(new RectangleF(x + 0.5f, y + 1f, 15.5f, 9f), 2.5f))
        using (var pen = new Pen(outline, 1.25f))
            g.DrawPath(pen, cap);
        using (var nub = new SolidBrush(outline))
            g.FillRectangle(nub, x + 16.5f, y + 3.6f, 2f, 3.8f);

        float fillW = Math.Clamp(pct / 100f, 0f, 1f) * 12.2f;
        if (fillW > 0.5f)
        {
            using var fp = WonderTheme.RoundRect(new RectangleF(x + 2.1f, y + 2.6f, fillW, 5.8f), 1.4f);
            using var fb = new SolidBrush(fill);
            g.FillPath(fb, fp);
        }

        if (charging)
        {
            using var bolt = new Pen(Color.FromArgb(245, 10, 14, 11), 1.4f);
            g.DrawLines(bolt, [new PointF(x + 9.2f, y + 2f), new PointF(x + 7.2f, y + 5.6f), new PointF(x + 9.6f, y + 5.6f), new PointF(x + 7.6f, y + 9f)]);
        }
    }

    private static void DrawQuickSettingsGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.35f) { StartCap = LineCap.Round };
        using var br = new SolidBrush(c);
        g.DrawLine(pen, x + 0.5f, y + 2.8f, x + 12.5f, y + 2.8f);
        g.FillEllipse(br, x + 2.5f, y + 0.8f, 4f, 4f);
        g.DrawLine(pen, x + 0.5f, y + 8.4f, x + 12.5f, y + 8.4f);
        g.FillEllipse(br, x + 7f, y + 6.4f, 4f, 4f);
    }

    private static void DrawBellGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.35f) { StartCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawArc(pen, x + 2f, y + 1f, 8f, 8f, 180, 180);
        g.DrawLine(pen, x + 2f, y + 5f, x + 1.2f, y + 9.5f);
        g.DrawLine(pen, x + 10f, y + 5f, x + 10.8f, y + 9.5f);
        g.DrawLine(pen, x + 0.8f, y + 9.5f, x + 11.2f, y + 9.5f);
        g.DrawArc(pen, x + 4.4f, y + 9.6f, 3.2f, 2.6f, 0, 180);
    }

    private static void DrawPowerGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.45f) { StartCap = LineCap.Round };
        g.DrawArc(pen, x + 1f, y + 1.8f, 10f, 10f, -55, 290);
        g.DrawLine(pen, x + 6f, y + 0.5f, x + 6f, y + 6.2f);
    }

    // ---- Interactions ----

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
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
            ? Top + (hit != null ? (int)hit.Bounds.Top - 6 : 0)
            : Top + (hit != null ? (int)hit.Bounds.Bottom + 6 : _surfH);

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
        menu.Items.Add("Quick Controls", null, (_, _) => ToggleFlyout(ToolbarFlyoutKind.QuickControls, "quick-settings"));
        menu.Items.Add("Power & User Menu", null, (_, _) => ToggleFlyout(ToolbarFlyoutKind.UserPower, "power"));

        _popupOpen = true;
        menu.Closed += (_, _) =>
        {
            _popupOpen = false;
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
        _surfH = Math.Max(24, h);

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
            _boldFont?.Dispose();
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
        public override Color ToolStripDropDownBackground => Color.FromArgb(14, 19, 16);
        public override Color MenuBorder => Color.FromArgb(59, 255, 83);
        public override Color MenuItemSelected => Color.FromArgb(26, 52, 34);
        public override Color MenuItemBorder => Color.FromArgb(59, 255, 83);
        public override Color SeparatorDark => Color.FromArgb(36, 52, 42);
        public override Color SeparatorLight => Color.FromArgb(36, 52, 42);
    }
}
