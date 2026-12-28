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
/// Slim, flat translucent per-monitor 3-zone Fancy Toolbar supporting fully reorderable modules
/// (User, Workspaces, Focused App/Window Title, RAM/CPU/GPU/Disk/Net, Inline Media Player,
/// Clock, Keyboard Layout, Network, Battery, Bluetooth, Volume, Quick Settings, Power Modal,
/// Notifications), rich hover tooltips with album art preview, and DWM VSync auto-hide.
/// </summary>
internal sealed unsafe class ToolbarOverlayForm : Form
{
    private sealed class ModuleHit
    {
        public string Id = "";
        public string TooltipTitle = "";
        public string? TooltipSub;
        public Bitmap? TooltipThumb;
        public RectangleF Bounds;
        public Action? OnLeftClick;
        public Action? OnRightClick;
        public bool SupportsVolumeWheel;
    }

    private readonly ToolbarSystemMonitor _monitor;
    private readonly Screen _screen;
    private readonly bool _isPrimaryHost;
    private readonly Action _onOpenSettings;
    private readonly Action<string>? _onTogglePinTrayApp;
    private WonderToolbarConfig _cfg;

    private List<TrayAppItem> _pinnedTrayItems = [];
    private readonly Dictionary<string, Bitmap> _pinnedIconCache = new(StringComparer.OrdinalIgnoreCase);
    private long _lastPinnedTrayTick;
    private string _lastPinnedConfigKey = "";

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;
    private int _surfW, _surfH;
    private Rectangle _restBounds;
    private bool _hasEdgeNeighbor;
    private bool _surfaceInitialized;
    private int _lastCommitX = int.MinValue, _lastCommitY = int.MinValue;
    private byte _lastCommitAlpha = 255;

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
    private bool _wasSliding;
    private Point _lastHoverPt = new(-9999, -9999);
    private long _lastHoverMotionTick;
    private volatile bool _overlappedByWindow;
    private bool _popupOpen;
    private ToolbarFlyoutForm? _activeFlyout;
    private string _activeFlyoutAnchor = "";
    private ToolbarFlyoutKind? _lastClosedFlyoutKind;
    private long _lastFlyoutClosedTick;
    private long _lastPowerModalClosedTick;
    private long _lastContextMenuClosedTick;
    private ToolbarPowerModal? _powerModal;
    private ToolbarTooltipPopup? _tooltipPopup;
    private VirtualDesktopState _workspaces = new(0, ["Desktop 1"]);

    private readonly List<ModuleHit> _hits = [];
    private string _hoveredId = "";
    private string _pressedId = "";
    private string _lastRenderKey = "";

    private Font _textFont = null!;
    private Font _semiFont = null!;
    private Font _smallFont = null!;
    private float _cachedFontSize = -1f;
    private string _cachedFontFamily = "";
    private readonly StringFormat _centerFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
    private readonly StringFormat _leftFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };

    public ToolbarOverlayForm(
        WonderToolbarConfig cfg,
        ToolbarSystemMonitor monitor,
        Screen screen,
        bool isPrimaryHost,
        Action onOpenSettings,
        Action<string>? onTogglePinTrayApp = null)
    {
        _cfg = cfg;
        _monitor = monitor;
        _screen = screen;
        _isPrimaryHost = isPrimaryHost;
        _onOpenSettings = onOpenSettings;
        _onTogglePinTrayApp = onTogglePinTrayApp;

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
        _wantVisible = _cfg.HideMode != "Always";
        _revealProgress = _wantVisible ? 1f : 0f;
        _revealVel = 0f;
        _lastFrameTs = Stopwatch.GetTimestamp();
        _lastPinnedConfigKey = BuildPinnedConfigKey();
        RenderAndCommit(force: true);
        // Never block the UI thread on PDH/CoreAudio/SMTC/VirtualDesktop COM during startup or hibernate resume
        QueueBackgroundPoll(Environment.TickCount64 + 10000);
        if ((_cfg.PinnedTrayApps?.Count ?? 0) > 0)
            RefreshPinnedTrayImmediate();
        StartVsyncLoop();
        _idleTimer.Start();
    }

    private string BuildPinnedConfigKey() =>
        _cfg.PinnedTrayApps == null || _cfg.PinnedTrayApps.Count == 0
            ? ""
            : string.Join('|', _cfg.PinnedTrayApps);

    private void RefreshPinnedTrayImmediate()
    {
        var snap = _cfg.PinnedTrayApps?.ToList() ?? [];
        if (snap.Count == 0)
        {
            _pinnedTrayItems = [];
            _lastRenderKey = "";
            RenderAndCommit(force: true);
            return;
        }
        _lastPinnedTrayTick = Environment.TickCount64;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var found = ToolbarTrayReader.EnumeratePinnedTrayApps(snap);
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(() =>
                    {
                        if (IsDisposed) return;
                        ApplyPinnedTrayItems(found);
                    });
                }
            }
            catch { }
        });
    }

    private void ApplyPinnedTrayItems(List<TrayAppItem> found)
    {
        _pinnedTrayItems = found;
        foreach (var item in found)
        {
            string iconKey = !string.IsNullOrWhiteSpace(item.IconUri) ? item.IconUri : item.ExePath;
            if (!string.IsNullOrWhiteSpace(iconKey) && !_pinnedIconCache.ContainsKey(iconKey))
            {
                var bmp = ToolbarTrayReader.ExtractExeIcon(iconKey, 24)
                       ?? (!string.IsNullOrWhiteSpace(item.ExePath) && item.ExePath != iconKey
                           ? ToolbarTrayReader.ExtractExeIcon(item.ExePath, 24) : null);
                if (bmp != null) _pinnedIconCache[iconKey] = bmp;
            }
        }
        if (!_animWake.IsSet) RenderAndCommit(force: false);
    }

    public void UpdateConfig(WonderToolbarConfig cfg)
    {
        _cfg = cfg;
        EnsureFonts();
        _lastRenderKey = "";
        RebuildSurfaceBounds();
        if (_cfg.HideMode == "Never") _wantVisible = true;
        string pinKey = BuildPinnedConfigKey();
        if (pinKey != _lastPinnedConfigKey)
        {
            _lastPinnedConfigKey = pinKey;
            RefreshPinnedTrayImmediate();
        }
        RenderAndCommit(force: true);
        WakeAnimator();
    }

    private void RefreshMonitorNow()
    {
        _monitor.Refresh(
            wantCpu: _cfg.HasModule("cpu"),
            wantRam: _cfg.HasModule("ram"),
            wantGpu: _cfg.HasModule("gpu"),
            wantDisk: _cfg.HasModule("disk"),
            wantNetSpeed: _cfg.HasModule("net-speed"),
            wantNetStatus: _cfg.HasModule("network"),
            wantBattery: _cfg.HasModule("battery"),
            wantVolume: _cfg.HasModule("volume"),
            wantActiveApp: _cfg.HasModule("active-app") || _cfg.HasModule("window-title"),
            wantMedia: _cfg.HasModule("media"),
            wantKeyboard: _cfg.HasModule("keyboard"));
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
                int capSleep = WidgetPerfPolicy.GetFrameSleepMs();
                if (capSleep > 0)
                {
                    Thread.Sleep(capSleep);
                }
                else
                {
                    int dwmHr = DwmFlush();
                    // Guard against DwmFlush returning immediately during hibernate/sleep/GPU reset (prevents 100% spin + UI flood!)
                    if (dwmHr != 0 || (Stopwatch.GetTimestamp() - dwmT0) < (Stopwatch.Frequency / 500))
                        Thread.Sleep(16);
                }

                if (Interlocked.CompareExchange(ref _frameQueued, 1, 0) == 0)
                {
                    try
                    {
                        if (!IsDisposed && IsHandleCreated) BeginInvoke(StepVsyncFrame);
                        else Interlocked.Exchange(ref _frameQueued, 0);
                    }
                    catch { Interlocked.Exchange(ref _frameQueued, 0); break; }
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
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _tooltipPopup?.HideTooltip(); WakeAnimator(); }

    private void EnsureFonts()
    {
        float sz = Math.Clamp(_cfg.FontSize, 10f, 15f);
        string fam = _cfg.FontFamily ?? "Segoe UI Variable Text";
        if (MathF.Abs(sz - _cachedFontSize) < 0.05f && fam.Equals(_cachedFontFamily, StringComparison.OrdinalIgnoreCase) && _textFont != null) return;
        _textFont?.Dispose();
        _semiFont?.Dispose();
        _smallFont?.Dispose();
        _textFont = ToolbarFonts.Create(fam, sz);
        _semiFont = ToolbarFonts.Create(fam, sz, semibold: true);
        _smallFont = ToolbarFonts.Create(fam, Math.Max(9.5f, sz - 0.8f), semibold: true);
        _cachedFontSize = sz;
        _cachedFontFamily = fam;
    }

    private float Dpi => IsHandleCreated ? Math.Clamp(DeviceDpi / 96f, 1f, 3f) : 1f;
    private float LogW => _surfW / Dpi;
    private float LogH => _surfH / Dpi;
    private PointF ToLogical(Point physical) { float d = Dpi; return new PointF(physical.X / d, physical.Y / d); }

    private bool IsBottom => _cfg.Position.Equals("Bottom", StringComparison.OrdinalIgnoreCase);

    private Rectangle GetOverlayBounds()
    {
        var scr = _screen.Bounds;
        float d = Dpi;
        int barH = Math.Clamp(_cfg.BarHeight, 20, 40);
        int margin = _cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 120);
        int surfH = (int)MathF.Ceiling((barH + margin + 8) * d);
        return IsBottom
            ? new Rectangle(scr.Left, scr.Bottom - surfH, scr.Width, surfH)
            : new Rectangle(scr.Left, scr.Top, scr.Width, surfH);
    }

    private Rectangle GetEdgeTriggerRect()
    {
        var scr = _screen.Bounds;
        int trigger = (int)MathF.Ceiling(5f * Dpi);
        return IsBottom
            ? new Rectangle(scr.Left, scr.Bottom - trigger, scr.Width, trigger)
            : new Rectangle(scr.Left, scr.Top, scr.Width, trigger);
    }

    private Rectangle GetOverlapBand()
    {
        var scr = _screen.Bounds;
        float d = Dpi;
        int h = (int)MathF.Ceiling((Math.Clamp(_cfg.BarHeight, 20, 40) + (_cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 120))) * d);
        return IsBottom
            ? new Rectangle(scr.Left + 40, scr.Bottom - h, Math.Max(200, scr.Width - 80), h)
            : new Rectangle(scr.Left + 40, scr.Top, Math.Max(200, scr.Width - 80), h);
    }

    private static bool CheckHasNeighborOnEdge(Rectangle scr, bool isBottom)
    {
        var probe = isBottom
            ? new Rectangle(scr.Left + 8, scr.Bottom + 4, Math.Max(16, scr.Width - 16), 20)
            : new Rectangle(scr.Left + 8, scr.Top - 24, Math.Max(16, scr.Width - 16), 20);
        foreach (var s in Screen.AllScreens)
            if (s.Bounds != scr && s.Bounds.IntersectsWith(probe)) return true;
        return false;
    }

    private void RebuildSurfaceBounds()
    {
        _hasEdgeNeighbor = CheckHasNeighborOnEdge(_screen.Bounds, IsBottom);
        var rc = GetOverlayBounds();
        _restBounds = rc;
        if (Bounds != rc) Bounds = rc;
        if (_surfW != rc.Width || _surfH != rc.Height || _surfaceBmp == null)
        {
            CreateSurface(rc.Width, rc.Height);
            _surfaceInitialized = false;
        }
        _lastCommitX = int.MinValue;
        _lastCommitY = int.MinValue;
    }

    private void QueueBackgroundPoll(long now)
    {
        bool barHidden = _revealProgress <= 0.01f && _cfg.HideMode != "Never";
        bool fullPoll = !barHidden && _isPrimaryHost && now - _lastTelemetryTick >= 2500;
        bool fastPoll = !barHidden && _isPrimaryHost && !fullPoll && now - _lastFastPollTick >= 1500;
        bool wsPoll = !barHidden && now - _lastFastPollTick >= 1500 && _cfg.HasModule("workspaces");
        bool pinnedPoll = !barHidden && (_cfg.PinnedTrayApps?.Count ?? 0) > 0 && now - _lastPinnedTrayTick >= 4000;
        bool overlapPoll = _cfg.HideMode == "OnOverlap" && now - _lastOverlapTick >= 1000;
        if (!fullPoll && !fastPoll && !wsPoll && !pinnedPoll && !overlapPoll) return;
        if (Interlocked.CompareExchange(ref _pollBusy, 1, 0) != 0) return;

        if (fullPoll) _lastTelemetryTick = now;
        if (fastPoll || wsPoll) _lastFastPollTick = now;
        if (pinnedPoll) _lastPinnedTrayTick = now;
        if (overlapPoll) _lastOverlapTick = now;

        IntPtr selfHwnd = IsHandleCreated ? Handle : IntPtr.Zero;
        Rectangle band = overlapPoll ? GetOverlapBand() : Rectangle.Empty;
        List<string>? pinnedSnap = pinnedPoll ? _cfg.PinnedTrayApps?.ToList() : null;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (fullPoll) RefreshMonitorNow();
                else if (fastPoll)
                {
                    _monitor.Refresh(false, false, false, false, false, false, false,
                        _cfg.HasModule("volume"),
                        _cfg.HasModule("active-app") || _cfg.HasModule("window-title"),
                        false,
                        _cfg.HasModule("keyboard"));
                }

                VirtualDesktopState? ws = wsPoll ? ToolbarNativeControls.GetVirtualDesktops() : null;
                List<TrayAppItem>? pinnedFound = pinnedSnap != null ? ToolbarTrayReader.EnumeratePinnedTrayApps(pinnedSnap) : null;
                if (overlapPoll)
                    _overlappedByWindow = _monitor.IsAnyWindowOverlappingEdge(selfHwnd, band);

                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(() =>
                    {
                        if (IsDisposed) return;
                        if (ws != null) _workspaces = ws;
                        if (pinnedFound != null) ApplyPinnedTrayItems(pinnedFound);
                        else if (!_animWake.IsSet) RenderAndCommit(force: false);
                    });
                }
            }
            catch { }
            finally { Interlocked.Exchange(ref _pollBusy, 0); }
        });
    }

    private void OnIdleTick(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        long nowMs = Environment.TickCount64;
        QueueBackgroundPoll(nowMs);

        Point screenCursor = Cursor.Position;
        PointF localCursor = ToLogical(new Point(screenCursor.X - _restBounds.Left, screenCursor.Y - _restBounds.Top));
        bool inOverlay = _restBounds.Contains(screenCursor);
        bool inEdge = GetEdgeTriggerRect().Contains(screenCursor);
        bool cursorOverBar = inOverlay && (_revealProgress > 0.25f || _wantVisible) &&
            (_hits.Any(h => h.Bounds.Contains(localCursor)) ||
             (_cfg.BarStyle != "Floating Pills" && localCursor.Y >= 0 && localCursor.Y <= LogH) ||
             (_cfg.BarStyle == "Floating Pills" && _hits.Any(h => localCursor.X >= h.Bounds.Left - 12f && localCursor.X <= h.Bounds.Right + 12f)));

        UpdateAutoHide(nowMs, inEdge, cursorOverBar);

        if (!inOverlay && _tooltipPopup is { Visible: true })
            _tooltipPopup.HideTooltip();

        float targetReveal = _wantVisible ? 1f : 0f;
        bool needSlide = MathF.Abs(targetReveal - _revealProgress) > 0.002f;
        if (inOverlay || inEdge || needSlide)
            WakeAnimator();
        else
            RenderAndCommit(force: false);

        int nextIdle = (_revealProgress <= 0.002f && _cfg.HideMode != "Never") ? 28 : 160;
        if (_idleTimer.Interval != nextIdle) _idleTimer.Interval = nextIdle;
    }

    private void StepVsyncFrame()
    {
        Interlocked.Exchange(ref _frameQueued, 0);
        if (IsDisposed || !IsHandleCreated) return;

        long nowTs = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((nowTs - _lastFrameTs) / (double)Stopwatch.Frequency), 0.001f, 0.035f);
        _lastFrameTs = nowTs;

        long nowMs = Environment.TickCount64;
        Point screenCursor = Cursor.Position;
        PointF localCursor = ToLogical(new Point(screenCursor.X - _restBounds.Left, screenCursor.Y - _restBounds.Top));
        bool inOverlay = _restBounds.Contains(screenCursor);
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
        bool hoverChanged = nextHover != _hoveredId;
        if (hoverChanged)
        {
            _hoveredId = nextHover;
            Cursor = string.IsNullOrEmpty(_hoveredId) ? Cursors.Default : Cursors.Hand;
        }

        // Rich bar hover tooltips
        if (_cfg.ShowTooltips && !_popupOpen && hoveredHit != null && !string.IsNullOrWhiteSpace(hoveredHit.TooltipTitle))
        {
            _tooltipPopup ??= new ToolbarTooltipPopup();
            float d = Dpi;
            int ax = _restBounds.Left + (int)((hoveredHit.Bounds.X + hoveredHit.Bounds.Width * 0.5f) * d);
            int ay = IsBottom ? _restBounds.Top + (int)((hoveredHit.Bounds.Top - 6f) * d) : _restBounds.Top + (int)((hoveredHit.Bounds.Bottom + 6f) * d);
            _tooltipPopup.ShowTooltip(hoveredHit.Id, hoveredHit.TooltipTitle, hoveredHit.TooltipSub, hoveredHit.TooltipThumb,
                new Point(ax, ay), _screen.Bounds, openUpward: IsBottom, _cfg);
        }
        else if (_tooltipPopup is { Visible: true })
        {
            _tooltipPopup.HideTooltip();
        }

        if (inOverlay && (screenCursor.X != _lastHoverPt.X || screenCursor.Y != _lastHoverPt.Y))
        {
            _lastHoverPt = screenCursor;
            _lastHoverMotionTick = nowMs;
        }

        bool cursorOverBar = inOverlay && (_revealProgress > 0.25f || _wantVisible) &&
            (hoveredHit != null ||
             (_cfg.BarStyle != "Floating Pills" && localCursor.Y >= 0 && localCursor.Y <= LogH) ||
             (_cfg.BarStyle == "Floating Pills" && _hits.Any(h => localCursor.X >= h.Bounds.Left - 12f && localCursor.X <= h.Bounds.Right + 12f)));
        UpdateAutoHide(nowMs, inEdge, cursorOverBar);

        float targetReveal = _wantVisible ? 1f : 0f;
        StepSpring(ref _revealProgress, ref _revealVel, targetReveal, _wantVisible ? 20f : 15.5f, dt);
        _revealProgress = Math.Clamp(_revealProgress, 0f, 1f);
        bool sliding = MathF.Abs(targetReveal - _revealProgress) > 0.0012f || MathF.Abs(_revealVel) > 0.003f;
        if (!sliding) { _revealProgress = targetReveal; _revealVel = 0f; }
        bool wasSliding = _wasSliding;
        _wasSliding = sliding;

        if (hoverChanged || !_surfaceInitialized || (_hasEdgeNeighbor && (sliding || wasSliding)))
            RenderAndCommit(force: hoverChanged || (_hasEdgeNeighbor && (sliding || wasSliding)));
        else if (sliding || wasSliding)
            CommitSlideTransformOnly();

        bool recentMotion = inOverlay && (nowMs - _lastHoverMotionTick) < 150;
        if (!sliding && !inEdge && !recentMotion)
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
                if (nowMs - _edgeEnterTick >= Math.Clamp(_cfg.DelayToShowMs, 0, 1000)) { _wantVisible = true; _hoverLeaveTick = 0; }
            }
            else _edgeEnterTick = 0;
        }
        else
        {
            if (cursorOverBar || inEdge) _hoverLeaveTick = 0;
            else
            {
                if (_hoverLeaveTick == 0) _hoverLeaveTick = nowMs;
                if (nowMs - _hoverLeaveTick >= Math.Clamp(_cfg.DelayToHideMs, 100, 3000)) { _wantVisible = false; _edgeEnterTick = 0; }
            }
        }
    }

    private string BuildRenderKey(string clockStr)
    {
        var s = _monitor.Current;
        var sb = new StringBuilder(160);
        sb.Append(clockStr).Append('|').Append(_hoveredId).Append('|').Append(_pressedId);
        if (_hasEdgeNeighbor) sb.Append('|').Append((int)(_revealProgress * 100));
        sb.Append('|').Append(_workspaces.ActiveIndex).Append('/').Append(_workspaces.Names.Count)
          .Append('|').Append(ToolbarFlyoutForm.IsDndActive ? 'D' : 'n').Append(ToolbarFlyoutForm.UnreadToastCount)
          .Append('|').Append(s.ActiveLangShort)
          .Append('|').Append(s.ActiveAppName).Append('|').Append(s.ActiveWindowTitle)
          .Append("|C").Append(s.CpuPct).Append("|R").Append(s.RamPct)
          .Append("|G").Append(s.GpuPct).Append("|D").Append(s.DiskPct)
          .Append("|N").Append((int)(s.DownBytesPerSec / 512)).Append('/').Append((int)(s.UpBytesPerSec / 512))
          .Append("|M").Append(s.MediaPlaying ? '1' : '0').Append(s.MediaTitle)
          .Append("|W").Append(s.NetConnected ? '1' : '0').Append(s.IsWifi ? 'w' : 'e')
          .Append("|V").Append(s.VolumePct).Append(s.IsMuted ? 'm' : 'u')
          .Append("|B").Append(s.HasBattery ? s.BatteryPct : -1).Append(s.IsCharging ? '+' : '-')
          .Append("|P").Append(_pinnedTrayItems.Count);
        for (int i = 0; i < _pinnedTrayItems.Count; i++)
            sb.Append(',').Append(_pinnedTrayItems[i].ProcessName);
        return sb.ToString();
    }

    private (int DstX, int DstY, byte Alpha) ComputeGpuSlideTransform()
    {
        if (_hasEdgeNeighbor)
            return (_restBounds.Left, _restBounds.Top, 255);

        int barH = Math.Clamp(_cfg.BarHeight, 20, 40);
        int margin = _cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 120);
        float maxSlide = (barH + margin + 6f) * Dpi;
        int dy = (int)MathF.Round((1f - _revealProgress) * maxSlide) * (IsBottom ? 1 : -1);
        byte alpha = _revealProgress <= 0.002f
            ? (byte)0
            : (byte)Math.Clamp((int)MathF.Round(MathF.Min(1f, _revealProgress * 1.45f) * 255f), 0, 255);
        return (_restBounds.Left, _restBounds.Top + dy, alpha);
    }

    private void CommitSlideTransformOnly()
    {
        if (!IsHandleCreated || _disposed) return;
        var (dx, dy, alpha) = ComputeGpuSlideTransform();
        if (dx == _lastCommitX && dy == _lastCommitY && alpha == _lastCommitAlpha) return;
        _lastCommitX = dx;
        _lastCommitY = dy;
        _lastCommitAlpha = alpha;

        var ptDst = new Win32.POINT { X = dx, Y = dy };
        var blend = new Win32.BLENDFUNCTION
        {
            BlendOp = Win32.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = alpha,
            AlphaFormat = Win32.AC_SRC_ALPHA
        };
        Win32.UpdateLayeredWindowPositionAndAlpha(Handle, IntPtr.Zero, ref ptDst, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, Win32.ULW_ALPHA);
    }

    private void RenderAndCommit(bool force)
    {
        if (_surfaceGfx == null || _pBits == IntPtr.Zero) return;
        string clockStr = FormatClockNow();
        string key = BuildRenderKey(clockStr);
        if (!force && _surfaceInitialized && key == _lastRenderKey)
        {
            if (!_hasEdgeNeighbor) CommitSlideTransformOnly();
            return;
        }
        _lastRenderKey = key;

        new Span<byte>((void*)_pBits, _surfW * _surfH * 4).Clear();
        _hits.Clear();

        if (!_hasEdgeNeighbor || _revealProgress > 0.004f)
            DrawToolbar(_surfaceGfx, clockStr);

        var (dstX, dstY, srcAlpha) = ComputeGpuSlideTransform();
        _lastCommitX = dstX;
        _lastCommitY = dstY;
        _lastCommitAlpha = srcAlpha;

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        var ptDst = new Win32.POINT { X = dstX, Y = dstY };
        var size = new Win32.SIZE { CX = _surfW, CY = _surfH };
        var ptSrc = new Win32.POINT { X = 0, Y = 0 };
        var blend = new Win32.BLENDFUNCTION { BlendOp = Win32.AC_SRC_OVER, SourceConstantAlpha = srcAlpha, AlphaFormat = Win32.AC_SRC_ALPHA };
        Win32.UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref size, _hdcMem, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);
        _surfaceInitialized = true;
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
        public string TooltipTitle = "";
        public string? TooltipSub;
        public Bitmap? TooltipThumb;
        public float Width;
        public bool Clickable = true;
        public Action<Graphics, RectangleF, bool>? Draw;
        public Action? OnLeftClick;
        public Action? OnRightClick;
        public bool SupportsVolumeWheel;
    }

    private void DrawToolbar(Graphics g, string clockStr)
    {
        float dpi = Dpi;
        float lw = LogW, lh = LogH;
        g.ResetTransform();
        g.ScaleTransform(dpi, dpi);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        int barH = Math.Clamp(_cfg.BarHeight, 20, 40);
        bool isFull = _cfg.BarStyle == "Full Bar";
        int margin = isFull ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 120);
        int sidePad = Math.Clamp(_cfg.SidePadding, 4, 20);
        float radius = isFull ? 0f : (_cfg.CornerRadius > 0 ? Math.Clamp(_cfg.CornerRadius, 0, barH / 2) : barH * 0.35f);

        float eased = _hasEdgeNeighbor ? _revealProgress : 1f;
        float slideOffset = _hasEdgeNeighbor ? ((1f - eased) * (barH + margin + 8f)) : 0f;
        float barY = IsBottom ? (lh - margin - barH + slideOffset) : (margin - slideOffset);

        Color bgBase = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color bdBase = WonderTheme.FromHex(_cfg.BorderColor, 255);
        Color textCol = WonderTheme.FromHex(_cfg.TextColor, 255);
        Color mutedCol = WonderTheme.FromHex(_cfg.MutedColor, 255);
        Color accentCol = WonderTheme.FromHex(_cfg.AccentColor, 255);
        int bgAlpha = Math.Clamp((int)(Math.Clamp(_cfg.BgOpacity, 40, 252) * eased), 0, 252);
        int bdAlpha = Math.Clamp((int)(Math.Clamp(_cfg.BorderOpacity, 0, 255) * eased), 0, 255);

        var leftItems = BuildZoneItems(_cfg.LeftModules, "L", g, clockStr, textCol, mutedCol, accentCol);
        var centerItems = BuildZoneItems(_cfg.CenterModules, "C", g, clockStr, textCol, mutedCol, accentCol);
        var rightItems = BuildZoneItems(_cfg.RightModules, "R", g, clockStr, textCol, mutedCol, accentCol);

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
                float cx = (lw - centerW) * 0.5f;
                if (leftItems.Count > 0) cx = MathF.Max(cx, margin + leftW + 8f);
                if (rightItems.Count > 0) cx = MathF.Min(cx, lw - margin - rightW - centerW - 8f);
                var rC = new RectangleF(cx, barY, centerW, barH);
                DrawBarSurface(g, rC, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false);
                RenderZone(g, centerItems, rC.X + sidePad, barY, barH, gap, accentCol, eased);
            }
            if (rightItems.Count > 0)
            {
                var rR = new RectangleF(lw - margin - rightW, barY, rightW, barH);
                DrawBarSurface(g, rR, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false);
                RenderZone(g, rightItems, rR.X + sidePad, barY, barH, gap, accentCol, eased);
            }
        }
        else
        {
            var barRect = new RectangleF(margin, barY, lw - margin * 2, barH);
            DrawBarSurface(g, barRect, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: isFull);

            if (leftItems.Count > 0) RenderZone(g, leftItems, barRect.X + sidePad, barY, barH, gap, accentCol, eased);
            if (centerItems.Count > 0)
            {
                float cw = MeasureContentOnly(centerItems, gap);
                RenderZone(g, centerItems, (lw - cw) * 0.5f, barY, barH, gap, accentCol, eased);
            }
            if (rightItems.Count > 0)
            {
                float rw = MeasureContentOnly(rightItems, gap);
                RenderZone(g, rightItems, barRect.Right - sidePad - rw, barY, barH, gap, accentCol, eased);
            }
        }
        g.ResetTransform();
    }

    private List<ZoneItem> BuildZoneItems(List<string> moduleIds, string zoneTag, Graphics g, string clockStr, Color text, Color muted, Color accent)
    {
        var list = new List<ZoneItem>();
        var s = _monitor.Current;

        for (int idx = 0; idx < moduleIds.Count; idx++)
        {
            string mod = moduleIds[idx].ToLowerInvariant();
            switch (mod)
            {
                case "divider":
                    list.Add(new ZoneItem
                    {
                        Id = $"div:{zoneTag}:{idx}",
                        Width = 8f,
                        Clickable = false,
                        Draw = (gfx, r, _) =>
                        {
                            float mx = MathF.Round(r.X + r.Width * 0.5f);
                            using var p = new Pen(Color.FromArgb(65, muted), 1f);
                            gfx.DrawLine(p, mx, r.Y + 4f, mx, r.Bottom - 4f);
                        }
                    });
                    break;

                case "user":
                {
                    string user = s.UserName;
                    string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();
                    var avBmp = ToolbarNativeControls.GetUserProfileBitmap();
                    float tw = MeasureTextW(g, user, _semiFont);
                    list.Add(new ZoneItem
                    {
                        Id = "user",
                        TooltipTitle = user,
                        TooltipSub = Environment.MachineName,
                        Width = 24f + tw + 10f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.UserMenu, "user"),
                        Draw = (gfx, r, _) =>
                        {
                            // Exact fancy-toolbar.scss: .ft-bar-item-content img { border-radius: itemSize * 0.3 }
                            var av = new RectangleF(r.X + 5f, MathF.Round(r.Y + (r.Height - 16f) * 0.5f), 16f, 16f);
                            using var avClip = WonderTheme.RoundRect(av, 4.8f);
                            if (avBmp != null)
                            {
                                var old = gfx.Clip; gfx.SetClip(avClip); gfx.DrawImage(avBmp, av); gfx.Clip = old;
                            }
                            else
                            {
                                using var ab = new SolidBrush(Color.FromArgb(48, accent)); gfx.FillPath(ab, avClip);
                                using var at = new SolidBrush(accent); gfx.DrawString(initial, _smallFont, at, av, _centerFmt);
                            }
                            using var tb = new SolidBrush(text);
                            gfx.DrawString(user, _semiFont, tb, new RectangleF(av.Right + 5f, r.Y, r.Width - 26f, r.Height), _leftFmt);
                        }
                    });
                    break;
                }

                case "workspaces":
                {
                    var ws = _workspaces;
                    for (int w = 0; w < ws.Names.Count; w++)
                    {
                        int wi = w;
                        bool active = wi == ws.ActiveIndex;
                        string label = _cfg.WorkspaceStyle switch
                        {
                            "Dotted" => "",
                            "Named"  => ws.Names[wi].Length > 12 ? ws.Names[wi][..11] + "…" : ws.Names[wi],
                            _        => (wi + 1).ToString()
                        };
                        float itemW = _cfg.WorkspaceStyle == "Dotted" ? (active ? 18f : 12f) : MathF.Max(20f, MeasureTextW(g, label, _semiFont) + 12f);
                        list.Add(new ZoneItem
                        {
                            Id = $"ws:{wi}",
                            TooltipTitle = ws.Names[wi],
                            TooltipSub = active ? "Active workspace" : "Click to switch",
                            Width = itemW,
                            OnLeftClick = () => { ToolbarNativeControls.SwitchVirtualDesktop(ws.ActiveIndex, wi); _lastFastPollTick = 0; },
                            Draw = (gfx, r, _) =>
                            {
                                if (_cfg.WorkspaceStyle == "Dotted")
                                {
                                    float dw = active ? 12f : 5f;
                                    var dr = new RectangleF(MathF.Round(r.X + (r.Width - dw) * 0.5f), MathF.Round(r.Y + (r.Height - 5f) * 0.5f), dw, 5f);
                                    using var dp = WonderTheme.RoundRect(dr, 2.5f);
                                    using var db = new SolidBrush(active ? accent : Color.FromArgb(145, muted));
                                    gfx.FillPath(db, dp);
                                }
                                else
                                {
                                    if (active)
                                    {
                                        using var ap = WonderTheme.RoundRect(RectangleF.Inflate(r, -1f, -2f), 4f);
                                        using var ab = new SolidBrush(Color.FromArgb(46, accent));
                                        gfx.FillPath(ab, ap);
                                    }
                                    using var tb = new SolidBrush(active ? accent : muted);
                                    gfx.DrawString(label, active ? _semiFont : _textFont, tb, r, _centerFmt);
                                }
                            }
                        });
                    }
                    list.Add(new ZoneItem
                    {
                        Id = "ws-add",
                        TooltipTitle = "New Desktop",
                        TooltipSub = "Ctrl+Win+D",
                        Width = 20f,
                        OnLeftClick = () => { ToolbarNativeControls.CreateVirtualDesktop(); _lastFastPollTick = 0; },
                        Draw = (gfx, r, _) => { using var tb = new SolidBrush(muted); gfx.DrawString("+", _semiFont, tb, r, _centerFmt); }
                    });
                    break;
                }

                case "active-app":
                {
                    string app = string.IsNullOrWhiteSpace(s.ActiveAppName) ? "Desktop" : s.ActiveAppName;
                    list.Add(new ZoneItem
                    {
                        Id = "active-app",
                        TooltipTitle = app,
                        TooltipSub = string.IsNullOrWhiteSpace(s.ActiveWindowTitle) ? "Active application" : s.ActiveWindowTitle,
                        Width = Math.Clamp(MeasureTextW(g, app, _semiFont) + 14f, 48f, 150f),
                        OnLeftClick = OpenTaskView,
                        Draw = (gfx, r, _) => { using var tb = new SolidBrush(text); gfx.DrawString(app, _semiFont, tb, new RectangleF(r.X + 7f, r.Y, r.Width - 14f, r.Height), _leftFmt); }
                    });
                    break;
                }

                case "window-title":
                {
                    string wt = string.IsNullOrWhiteSpace(s.ActiveWindowTitle) ? s.ActiveAppName : s.ActiveWindowTitle;
                    if (wt.Length > 34) wt = wt[..33] + "…";
                    list.Add(new ZoneItem
                    {
                        Id = "window-title",
                        TooltipTitle = s.ActiveAppName,
                        TooltipSub = s.ActiveWindowTitle,
                        Width = Math.Clamp(MeasureTextW(g, wt, _textFont) + 14f, 52f, 220f),
                        OnLeftClick = OpenTaskView,
                        Draw = (gfx, r, _) => { using var tb = new SolidBrush(muted); gfx.DrawString(wt, _textFont, tb, new RectangleF(r.X + 7f, r.Y, r.Width - 14f, r.Height), _leftFmt); }
                    });
                    break;
                }

                case "ram":
                {
                    string txt = $"{s.RamPct}%";
                    list.Add(new ZoneItem
                    {
                        Id = "ram",
                        TooltipTitle = $"Memory: {s.RamPct}%",
                        TooltipSub = $"{s.RamUsedGb:0.0} / {s.RamTotalGb:0.0} GB used",
                        Width = 24f + MeasureTextW(g, txt, _textFont) + 8f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "ram"),
                        Draw = (gfx, r, _) =>
                        {
                            DrawRamGlyph(gfx, r.X + 6f, MathF.Round(r.Y + (r.Height - 14f) * 0.5f), muted);
                            using var tb = new SolidBrush(text);
                            gfx.DrawString(txt, _textFont, tb, new RectangleF(r.X + 24f, r.Y, r.Width - 26f, r.Height), _leftFmt);
                        }
                    });
                    break;
                }

                case "cpu":
                {
                    string txt = $"{s.CpuPct}%";
                    list.Add(new ZoneItem
                    {
                        Id = "cpu",
                        TooltipTitle = $"Processor: {s.CpuPct}%",
                        TooltipSub = "Click for live telemetry",
                        Width = 24f + MeasureTextW(g, txt, _textFont) + 8f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "cpu"),
                        Draw = (gfx, r, _) =>
                        {
                            DrawCpuGlyph(gfx, r.X + 6f, MathF.Round(r.Y + (r.Height - 14f) * 0.5f), muted);
                            using var tb = new SolidBrush(text);
                            gfx.DrawString(txt, _textFont, tb, new RectangleF(r.X + 24f, r.Y, r.Width - 26f, r.Height), _leftFmt);
                        }
                    });
                    break;
                }

                case "gpu":
                {
                    string txt = $"{s.GpuPct}%";
                    list.Add(new ZoneItem
                    {
                        Id = "gpu",
                        TooltipTitle = $"GPU 3D Engine: {s.GpuPct}%",
                        TooltipSub = "Click for live telemetry",
                        Width = 24f + MeasureTextW(g, txt, _textFont) + 8f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "gpu"),
                        Draw = (gfx, r, _) =>
                        {
                            DrawGpuGlyph(gfx, r.X + 6f, MathF.Round(r.Y + (r.Height - 14f) * 0.5f), muted);
                            using var tb = new SolidBrush(text);
                            gfx.DrawString(txt, _textFont, tb, new RectangleF(r.X + 24f, r.Y, r.Width - 26f, r.Height), _leftFmt);
                        }
                    });
                    break;
                }

                case "disk":
                {
                    string txt = $"{s.DiskPct}%";
                    list.Add(new ZoneItem
                    {
                        Id = "disk",
                        TooltipTitle = $"Disk Activity: {s.DiskPct}%",
                        TooltipSub = s.DiskTotalGb > 0 ? $"System Drive: {s.DiskUsedGb:0} / {s.DiskTotalGb:0} GB" : null,
                        Width = 24f + MeasureTextW(g, txt, _textFont) + 8f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Performance, "disk"),
                        Draw = (gfx, r, _) =>
                        {
                            DrawDiskGlyph(gfx, r.X + 6f, MathF.Round(r.Y + (r.Height - 14f) * 0.5f), muted);
                            using var tb = new SolidBrush(text);
                            gfx.DrawString(txt, _textFont, tb, new RectangleF(r.X + 24f, r.Y, r.Width - 26f, r.Height), _leftFmt);
                        }
                    });
                    break;
                }

                case "net-speed":
                {
                    // Exact tb_network_usage/plugin/template.js format: ⇅ rx | tx
                    string rx = s.DownBytesPerSec < 128 ? "-" : ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec);
                    string tx = s.UpBytesPerSec < 128 ? "-" : ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec);
                    string txt = $"⇅ {rx} | {tx}";
                    list.Add(new ZoneItem
                    {
                        Id = "net-speed",
                        TooltipTitle = s.NetConnected ? $"{s.AdapterName} ({s.LocalIp})" : "Offline",
                        TooltipSub = $"Down: {rx}  •  Up: {tx}",
                        Width = MeasureTextW(g, txt, _textFont) + 14f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Network, "net-speed"),
                        Draw = (gfx, r, _) => { using var tb = new SolidBrush(muted); gfx.DrawString(txt, _textFont, tb, new RectangleF(r.X + 7f, r.Y, r.Width - 14f, r.Height), _leftFmt); }
                    });
                    break;
                }

                case "media":
                {
                    bool hasMedia = !string.IsNullOrWhiteSpace(s.MediaTitle);
                    if (!hasMedia)
                    {
                        list.Add(new ZoneItem
                        {
                            Id = "media-idle",
                            TooltipTitle = "No Media Playing",
                            TooltipSub = "Click for Audio & Mixer",
                            Width = 26f,
                            OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Media, "media-idle"),
                            Draw = (gfx, r, _) => DrawMusicNoteGlyph(gfx, MathF.Round(r.X + (r.Width - 14f) * 0.5f), MathF.Round(r.Y + (r.Height - 14f) * 0.5f), muted)
                        });
                    }
                    else
                    {
                        string title = s.MediaTitle.Length > 30 ? s.MediaTitle[..25] + "..." : s.MediaTitle;
                        float tw = MeasureTextW(g, title, _textFont);
                        string timeSub = s.MediaDurSec > 1
                            ? $"{s.MediaArtist}  •  {FormatMinSec(s.MediaPosSec)} / {FormatMinSec(s.MediaDurSec)}"
                            : s.MediaArtist;
                        list.Add(new ZoneItem
                        {
                            Id = "media-title",
                            TooltipTitle = s.MediaTitle,
                            TooltipSub = timeSub,
                            TooltipThumb = s.MediaThumb,
                            Width = 24f + tw + 10f,
                            OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Media, "media-title"),
                            Draw = (gfx, r, _) =>
                            {
                                if (s.MediaThumb != null)
                                {
                                    var tr = new RectangleF(r.X + 5f, MathF.Round(r.Y + (r.Height - 14f) * 0.5f), 14f, 14f);
                                    using var tp = WonderTheme.RoundRect(tr, 3f);
                                    var old = gfx.Clip; gfx.SetClip(tp); gfx.DrawImage(s.MediaThumb, tr); gfx.Clip = old;
                                }
                                else DrawMusicNoteGlyph(gfx, r.X + 5f, MathF.Round(r.Y + (r.Height - 14f) * 0.5f), s.MediaPlaying ? accent : muted);
                                using var tb = new SolidBrush(text);
                                gfx.DrawString(title, _textFont, tb, new RectangleF(r.X + 24f, r.Y, tw + 6f, r.Height), _leftFmt);
                            }
                        });
                        list.Add(new ZoneItem { Id = "media-prev", TooltipTitle = "Previous Track", Width = 24f, OnLeftClick = () => { ToolbarSystemMonitor.SendMediaPrev(); _lastTelemetryTick = 0; }, Draw = (gfx, r, _) => DrawSkipGlyph(gfx, r, false, text) });
                        list.Add(new ZoneItem { Id = "media-play", TooltipTitle = s.MediaPlaying ? "Pause" : "Play", Width = 24f, OnLeftClick = () => { ToolbarSystemMonitor.SendMediaPlayPause(); s.MediaPlaying = !s.MediaPlaying; RenderAndCommit(force: true); }, Draw = (gfx, r, _) => DrawPlayPauseGlyph(gfx, r, s.MediaPlaying, text) });
                        list.Add(new ZoneItem { Id = "media-next", TooltipTitle = "Next Track", Width = 24f, OnLeftClick = () => { ToolbarSystemMonitor.SendMediaNext(); _lastTelemetryTick = 0; }, Draw = (gfx, r, _) => DrawSkipGlyph(gfx, r, true, text) });
                    }
                    break;
                }

                case "keyboard":
                {
                    string code = s.ActiveLangShort;
                    list.Add(new ZoneItem
                    {
                        Id = "keyboard",
                        TooltipTitle = s.ActiveLangFull,
                        TooltipSub = "Click to switch keyboard layout",
                        Width = MeasureTextW(g, code, _semiFont) + 12f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Keyboard, "keyboard"),
                        Draw = (gfx, r, _) => { using var tb = new SolidBrush(text); gfx.DrawString(code, _semiFont, tb, r, _centerFmt); }
                    });
                    break;
                }

                case "tray":
                    list.Add(new ZoneItem
                    {
                        Id = "tray",
                        TooltipTitle = "System Tray",
                        TooltipSub = "Click to view background tray apps",
                        Width = 26f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.SystemTray, "tray"),
                        Draw = (gfx, r, _) => DrawTrayGlyph(gfx, MathF.Round(r.X + r.Width * 0.5f), MathF.Round(r.Y + r.Height * 0.5f), _cfg.Position == "Top", text)
                    });
                    for (int pi = 0; pi < _pinnedTrayItems.Count; pi++)
                    {
                        var pApp = _pinnedTrayItems[pi];
                        string pKey = !string.IsNullOrWhiteSpace(pApp.ProcessName) ? pApp.ProcessName : pApp.Name;
                        string iconKey = !string.IsNullOrWhiteSpace(pApp.IconUri) ? pApp.IconUri : pApp.ExePath;
                        Bitmap? pIcon = !string.IsNullOrWhiteSpace(iconKey) && _pinnedIconCache.TryGetValue(iconKey, out var cachedIco)
                            ? cachedIco : null;
                        list.Add(new ZoneItem
                        {
                            Id = $"tray-pin:{pKey}",
                            TooltipTitle = pApp.Name,
                            TooltipSub = "Click: Open  •  Right-click: Menu",
                            Width = 24f,
                            OnLeftClick = () => ToolbarTrayReader.ActivateItem(pApp, rightClick: false, Cursor.Position, _onOpenSettings),
                            OnRightClick = () =>
                            {
                                _tooltipPopup?.HideTooltip();
                                _popupOpen = true;
                                ToolbarTrayReader.ActivateItem(
                                    pApp,
                                    rightClick: true,
                                    Cursor.Position,
                                    _onOpenSettings,
                                    onTogglePin: () => _onTogglePinTrayApp?.Invoke(pKey),
                                    isPinned: true,
                                    onMenuClosed: () =>
                                    {
                                        _popupOpen = false;
                                        _lastContextMenuClosedTick = Environment.TickCount64;
                                        WakeAnimator();
                                    });
                            },
                            Draw = (gfx, r, _) =>
                            {
                                var ir = new RectangleF(MathF.Round(r.X + (r.Width - 16f) * 0.5f), MathF.Round(r.Y + (r.Height - 16f) * 0.5f), 16f, 16f);
                                if (pIcon != null)
                                {
                                    gfx.DrawImage(pIcon, ir);
                                }
                                else
                                {
                                    using var br = new SolidBrush(Color.FromArgb(44, accent));
                                    using var rp = WonderTheme.RoundRect(ir, 3f);
                                    gfx.FillPath(br, rp);
                                    using var tb = new SolidBrush(text);
                                    string ch = string.IsNullOrEmpty(pApp.Name) ? "•" : pApp.Name[..1].ToUpperInvariant();
                                    gfx.DrawString(ch, _smallFont, tb, ir, _centerFmt);
                                }
                            }
                        });
                    }
                    break;

                case "network":
                    list.Add(new ZoneItem
                    {
                        Id = "network",
                        TooltipTitle = s.NetConnected ? (s.IsWifi ? $"Wi-Fi: {s.AdapterName}" : $"Ethernet: {s.AdapterName}") : "Disconnected",
                        TooltipSub = string.IsNullOrWhiteSpace(s.LocalIp) ? null : $"IP: {s.LocalIp}  •  ↓{ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}",
                        Width = 26f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Network, "network"),
                        Draw = (gfx, r, _) => DrawNetworkGlyph(gfx, MathF.Round(r.X + (r.Width - 14f) * 0.5f), MathF.Round(r.Y + (r.Height - 14f) * 0.5f), s.IsWifi, s.NetConnected, s.NetConnected ? text : Color.FromArgb(230, 248, 113, 113))
                    });
                    break;

                case "battery":
                    if (s.HasBattery)
                    {
                        // Exact tb_default_power/plugin/template.js: [bolt if charging] [battery icon] [XX%]
                        string batTxt = $"{s.BatteryPct}%";
                        string rem = s.IsCharging ? "Plugged in, charging"
                            : (s.BatteryLifeSec > 60 ? $"{s.BatteryLifeSec / 3600}h {(s.BatteryLifeSec % 3600) / 60}m remaining" : "On battery");
                        float boltW = s.IsCharging ? 10f : 0f;
                        list.Add(new ZoneItem
                        {
                            Id = "battery",
                            TooltipTitle = $"Battery: {s.BatteryPct}%",
                            TooltipSub = rem,
                            Width = boltW + 24f + MeasureTextW(g, batTxt, _textFont) + 6f,
                            OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.QuickSettings, "battery"),
                            Draw = (gfx, r, _) =>
                            {
                                Color fill = s.IsCharging ? accent : (s.BatteryPct <= 20 ? Color.FromArgb(255, 248, 113, 113) : text);
                                float bx = r.X + 5f;
                                if (s.IsCharging)
                                {
                                    float cy = r.Y + r.Height * 0.5f;
                                    using var boltBr = new SolidBrush(accent);
                                    gfx.FillPolygon(boltBr, [
                                        new PointF(bx + 4.5f, cy - 5.2f), new PointF(bx + 0.5f, cy + 0.6f),
                                        new PointF(bx + 3.4f, cy + 0.6f), new PointF(bx + 2.2f, cy + 5.2f),
                                        new PointF(bx + 6.8f, cy - 0.8f), new PointF(bx + 3.8f, cy - 0.8f)
                                    ]);
                                    bx += 9f;
                                }
                                DrawBatteryGlyph(gfx, bx, MathF.Round(r.Y + (r.Height - 14f) * 0.5f), s.BatteryPct, text, fill);
                                using var tb = new SolidBrush(text);
                                gfx.DrawString(batTxt, _textFont, tb, new RectangleF(bx + 18f, r.Y, r.Width - (bx - r.X) - 18f, r.Height), _leftFmt);
                            }
                        });
                    }
                    break;

                case "bluetooth":
                    list.Add(new ZoneItem
                    {
                        Id = "bluetooth",
                        TooltipTitle = "Bluetooth",
                        TooltipSub = "Click for paired devices & battery",
                        Width = 26f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Bluetooth, "bluetooth"),
                        Draw = (gfx, r, _) => DrawBluetoothGlyph(gfx, MathF.Round(r.X + (r.Width - 14f) * 0.5f), MathF.Round(r.Y + (r.Height - 14f) * 0.5f), text)
                    });
                    break;

                case "volume":
                    list.Add(new ZoneItem
                    {
                        Id = "volume",
                        TooltipTitle = s.IsMuted ? "Volume: Muted" : $"Volume: {s.VolumePct}%",
                        TooltipSub = "Scroll to adjust  •  Click for Mixer",
                        Width = 26f,
                        SupportsVolumeWheel = true,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Media, "volume"),
                        OnRightClick = () => { _monitor.ToggleMute(); RenderAndCommit(force: true); },
                        Draw = (gfx, r, _) => DrawVolumeGlyph(gfx, MathF.Round(r.X + (r.Width - 14f) * 0.5f), MathF.Round(r.Y + (r.Height - 14f) * 0.5f), s.VolumePct, s.IsMuted, s.IsMuted ? muted : text)
                    });
                    break;

                case "quick-settings":
                    list.Add(new ZoneItem
                    {
                        Id = "quick-settings",
                        TooltipTitle = "Quick Settings",
                        TooltipSub = "Wi-Fi, Bluetooth, Brightness, Power Mode",
                        Width = 26f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.QuickSettings, "quick-settings"),
                        Draw = (gfx, r, _) => DrawQuickSettingsGlyph(gfx, MathF.Round(r.X + (r.Width - 14f) * 0.5f), MathF.Round(r.Y + (r.Height - 14f) * 0.5f), text)
                    });
                    break;

                case "clock":
                    list.Add(new ZoneItem
                    {
                        Id = "clock",
                        TooltipTitle = DateTime.Now.ToString("dddd, MMMM d, yyyy"),
                        TooltipSub = "Click to open Calendar",
                        Width = MeasureTextW(g, clockStr, _textFont) + 14f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Calendar, "clock"),
                        Draw = (gfx, r, _) => { using var tb = new SolidBrush(text); gfx.DrawString(clockStr, _textFont, tb, r, _centerFmt); }
                    });
                    break;

                case "power":
                    list.Add(new ZoneItem
                    {
                        Id = "power",
                        TooltipTitle = "Power Menu",
                        TooltipSub = "Lock, Sleep, Hibernate, Restart, Shut Down",
                        Width = 26f,
                        OnLeftClick = OpenPowerModal,
                        Draw = (gfx, r, _) => DrawPowerGlyph(gfx, MathF.Round(r.X + (r.Width - 14f) * 0.5f), MathF.Round(r.Y + (r.Height - 14f) * 0.5f), text)
                    });
                    break;

                case "notifications":
                {
                    bool dnd = ToolbarFlyoutForm.IsDndActive;
                    int unread = ToolbarFlyoutForm.UnreadToastCount;
                    list.Add(new ZoneItem
                    {
                        Id = "notifications",
                        TooltipTitle = dnd ? "Notifications (Do Not Disturb On)" : (unread > 0 ? $"Notifications ({unread})" : "Notifications"),
                        TooltipSub = "Recent Windows alerts, DND & Clipboard",
                        Width = (dnd || unread > 0) ? 28f : 26f,
                        OnLeftClick = () => ToggleFlyout(ToolbarFlyoutKind.Notifications, "notifications"),
                        Draw = (gfx, r, _) =>
                        {
                            DrawBellGlyph(gfx, MathF.Round(r.X + (r.Width - 14f) * 0.5f), MathF.Round(r.Y + (r.Height - 14f) * 0.5f), dnd ? accent : text);
                            // Exact .ft-bar-item-badge: 12x12 circular pill top-right with inverse text
                            if (dnd || unread > 0)
                            {
                                string btxt = dnd ? "z" : (unread > 9 ? "9+" : unread.ToString());
                                float bw = btxt.Length > 1 ? 15f : 12f;
                                var br = new RectangleF(r.Right - bw - 1f, r.Y + 1f, bw, 12f);
                                using var bp = WonderTheme.RoundRect(br, 6f);
                                using var bgBr = new SolidBrush(accent);
                                gfx.FillPath(bgBr, bp);
                                Color fgBadge = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) > 140 ? Color.FromArgb(255, 12, 16, 13) : Color.White;
                                using var fnt = ToolbarFonts.Create(_cfg.FontFamily, 8.2f, bold: true);
                                using var fgBr = new SolidBrush(fgBadge);
                                gfx.DrawString(btxt, fnt, fgBr, br, _centerFmt);
                            }
                        }
                    });
                    break;
                }
            }
        }

        return list;
    }

    private void DrawBarSurface(Graphics g, RectangleF r, float radius, Color bg, int bgAlpha, Color bd, int bdAlpha, bool fullBar)
    {
        using var path = radius > 0.5f ? WonderTheme.RoundRect(r, radius) : null;
        using (var fill = new SolidBrush(Color.FromArgb(bgAlpha, bg)))
        {
            if (path != null) g.FillPath(fill, path);
            else g.FillRectangle(fill, r);
        }
        if (bdAlpha > 0)
        {
            using var pen = new Pen(Color.FromArgb(bdAlpha, bd), 1.25f);
            if (fullBar)
            {
                float y = IsBottom ? (r.Y + 0.6f) : (r.Bottom - 0.6f);
                g.DrawLine(pen, r.X, y, r.Right, y);
            }
            else if (path != null) g.DrawPath(pen, path);
            else g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }
    }

    private void RenderZone(Graphics g, List<ZoneItem> items, float startX, float barY, float barH, float gap, Color accent, float eased)
    {
        float x = startX;
        bool hasBd = _cfg.BorderOpacity > 0;
        float bdTop = hasBd ? (_cfg.BarStyle == "Full Bar" ? (IsBottom ? 1.25f : 0f) : 1.25f) : 0f;
        float bdBot = hasBd ? (_cfg.BarStyle == "Full Bar" ? (IsBottom ? 0f : 1.25f) : 1.25f) : 0f;
        float innerY = barY + bdTop;
        float innerH = Math.Max(14f, barH - bdTop - bdBot);
        float itemH = Math.Max(14f, Math.Min(innerH, barH - 4f));
        float itemY = innerY + (innerH - itemH) * 0.5f;

        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var rect = new RectangleF(MathF.Round(x), itemY, MathF.Round(it.Width), itemH);
            bool hov = it.Clickable && _hoveredId == it.Id;
            bool pressed = it.Clickable && _pressedId == it.Id;
            bool activeOpen = it.Clickable && (
                (_activeFlyout != null && !_activeFlyout.IsDisposed && string.Equals(_activeFlyoutAnchor, it.Id, StringComparison.OrdinalIgnoreCase)) ||
                (_powerModal != null && !_powerModal.IsDisposed && it.Id == "power"));

            if (hov || pressed || activeOpen)
            {
                using var hp = WonderTheme.RoundRect(rect, 5f);
                int bgA = pressed ? 76 : (activeOpen ? 58 : 50);
                using var hb = new SolidBrush(Color.FromArgb(Math.Clamp((int)(bgA * eased), 0, 90), accent));
                g.FillPath(hb, hp);
            }

            it.Draw?.Invoke(g, rect, hov);

            if (it.Clickable)
            {
                _hits.Add(new ModuleHit
                {
                    Id = it.Id,
                    TooltipTitle = it.TooltipTitle,
                    TooltipSub = it.TooltipSub,
                    TooltipThumb = it.TooltipThumb,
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

    private static string FormatMinSec(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes}:{ts.Seconds:00}";
    }

    // ---- Uniform 14x14 Geometric Outline Vector Icon System (1.45px stroke, Round caps/joins) ----

    private static Pen IconPen(Color c) => new(c, 1.45f)
    {
        StartCap = LineCap.Round,
        EndCap = LineCap.Round,
        LineJoin = LineJoin.Round
    };

    private static void DrawCpuGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = IconPen(c);
        using var body = WonderTheme.RoundRect(new RectangleF(x + 3.2f, y + 3.2f, 7.6f, 7.6f), 1.5f);
        g.DrawPath(pen, body);
        g.DrawLine(pen, x + 5.4f, y + 1.2f, x + 5.4f, y + 3.0f);
        g.DrawLine(pen, x + 8.6f, y + 1.2f, x + 8.6f, y + 3.0f);
        g.DrawLine(pen, x + 5.4f, y + 11.0f, x + 5.4f, y + 12.8f);
        g.DrawLine(pen, x + 8.6f, y + 11.0f, x + 8.6f, y + 12.8f);
        g.DrawLine(pen, x + 1.2f, y + 5.4f, x + 3.0f, y + 5.4f);
        g.DrawLine(pen, x + 1.2f, y + 8.6f, x + 3.0f, y + 8.6f);
        g.DrawLine(pen, x + 11.0f, y + 5.4f, x + 12.8f, y + 5.4f);
        g.DrawLine(pen, x + 11.0f, y + 8.6f, x + 12.8f, y + 8.6f);
    }

    private static void DrawRamGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = IconPen(c);
        using var body = WonderTheme.RoundRect(new RectangleF(x + 1.2f, y + 3.0f, 11.6f, 6.4f), 1.5f);
        g.DrawPath(pen, body);
        g.DrawLine(pen, x + 3.8f, y + 9.6f, x + 3.8f, y + 12.2f);
        g.DrawLine(pen, x + 7.0f, y + 9.6f, x + 7.0f, y + 12.2f);
        g.DrawLine(pen, x + 10.2f, y + 9.6f, x + 10.2f, y + 12.2f);
    }

    private static void DrawGpuGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = IconPen(c);
        using var body = WonderTheme.RoundRect(new RectangleF(x + 2.4f, y + 3.0f, 10.4f, 7.2f), 1.5f);
        g.DrawPath(pen, body);
        g.DrawLine(pen, x + 1.2f, y + 2.0f, x + 1.2f, y + 12.0f);
        g.DrawEllipse(pen, x + 4.2f, y + 4.8f, 3.4f, 3.4f);
        g.DrawEllipse(pen, x + 8.4f, y + 4.8f, 3.0f, 3.0f);
    }

    private static void DrawDiskGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = IconPen(c);
        using var body = WonderTheme.RoundRect(new RectangleF(x + 1.5f, y + 2.2f, 11.0f, 9.6f), 1.8f);
        g.DrawPath(pen, body);
        g.DrawLine(pen, x + 1.8f, y + 8.4f, x + 12.2f, y + 8.4f);
        using var br = new SolidBrush(c);
        g.FillEllipse(br, x + 9.2f, y + 9.4f, 1.8f, 1.8f);
    }

    private static void DrawMusicNoteGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = IconPen(c);
        g.DrawLine(pen, x + 5.2f, y + 10.4f, x + 5.2f, y + 3.2f);
        g.DrawLine(pen, x + 5.2f, y + 3.2f, x + 11.6f, y + 1.8f);
        g.DrawLine(pen, x + 11.6f, y + 1.8f, x + 11.6f, y + 9.0f);
        g.DrawEllipse(pen, x + 2.0f, y + 9.0f, 3.2f, 2.8f);
        g.DrawEllipse(pen, x + 8.4f, y + 7.6f, 3.2f, 2.8f);
    }

    private static void DrawPlayPauseGlyph(Graphics g, RectangleF r, bool playing, Color c)
    {
        using var pen = IconPen(c);
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (playing)
        {
            g.DrawLine(pen, cx - 2.6f, cy - 4.4f, cx - 2.6f, cy + 4.4f);
            g.DrawLine(pen, cx + 2.6f, cy - 4.4f, cx + 2.6f, cy + 4.4f);
        }
        else
        {
            g.DrawPolygon(pen, [new PointF(cx - 3.2f, cy - 4.6f), new PointF(cx + 4.6f, cy), new PointF(cx - 3.2f, cy + 4.6f)]);
        }
    }

    private static void DrawSkipGlyph(Graphics g, RectangleF r, bool next, Color c)
    {
        using var pen = IconPen(c);
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (next)
        {
            g.DrawPolygon(pen, [new PointF(cx - 4.4f, cy - 4.0f), new PointF(cx + 1.6f, cy), new PointF(cx - 4.4f, cy + 4.0f)]);
            g.DrawLine(pen, cx + 4.0f, cy - 4.0f, cx + 4.0f, cy + 4.0f);
        }
        else
        {
            g.DrawLine(pen, cx - 4.0f, cy - 4.0f, cx - 4.0f, cy + 4.0f);
            g.DrawPolygon(pen, [new PointF(cx + 4.4f, cy - 4.0f), new PointF(cx - 1.6f, cy), new PointF(cx + 4.4f, cy + 4.0f)]);
        }
    }

    private static void DrawTrayGlyph(Graphics g, float cx, float cy, bool barAtTop, Color c)
    {
        using var pen = IconPen(c);
        float dy = barAtTop ? 2.2f : -2.2f;
        g.DrawLines(pen, [new PointF(cx - 4.2f, cy - dy), new PointF(cx, cy + dy), new PointF(cx + 4.2f, cy - dy)]);
    }

    private static void DrawNetworkGlyph(Graphics g, float x, float y, bool wifi, bool connected, Color c)
    {
        using var pen = IconPen(c);
        if (wifi)
        {
            float cx = x + 7.0f, cy = y + 11.4f;
            g.DrawArc(pen, cx - 3.7f, cy - 3.7f, 7.4f, 7.4f, -135f, 90f);
            g.DrawArc(pen, cx - 6.5f, cy - 6.5f, 13.0f, 13.0f, -135f, 90f);
            g.DrawArc(pen, cx - 9.3f, cy - 9.3f, 18.6f, 18.6f, -135f, 90f);
            using var br = new SolidBrush(c);
            g.FillEllipse(br, cx - 1.05f, cy - 1.05f, 2.1f, 2.1f);
            if (!connected)
            {
                using var slash = IconPen(Color.FromArgb(245, 217, 75, 75));
                g.DrawLine(slash, x + 2.0f, y + 12.0f, x + 12.2f, y + 1.8f);
            }
            return;
        }
        using var mon = WonderTheme.RoundRect(new RectangleF(x + 1.5f, y + 2.0f, 11.0f, 7.6f), 1.6f);
        g.DrawPath(pen, mon);
        g.DrawLine(pen, x + 7.0f, y + 9.6f, x + 7.0f, y + 12.2f);
        g.DrawLine(pen, x + 4.2f, y + 12.2f, x + 9.8f, y + 12.2f);
        if (!connected)
        {
            using var slash = IconPen(Color.FromArgb(245, 217, 75, 75));
            g.DrawLine(slash, x + 2.0f, y + 12.0f, x + 12.2f, y + 1.8f);
        }
    }

    private static void DrawBluetoothGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = IconPen(c);
        float mx = x + 6.8f;
        g.DrawLines(pen, [
            new PointF(x + 3.2f, y + 4.0f),
            new PointF(x + 10.6f, y + 9.8f),
            new PointF(mx, y + 12.6f),
            new PointF(mx, y + 1.4f),
            new PointF(x + 10.6f, y + 4.2f),
            new PointF(x + 3.2f, y + 10.0f)
        ]);
    }

    private static void DrawVolumeGlyph(Graphics g, float x, float y, int pct, bool muted, Color c)
    {
        using var pen = IconPen(c);
        g.DrawPolygon(pen, [
            new PointF(x + 1.2f, y + 5.0f),
            new PointF(x + 3.8f, y + 5.0f),
            new PointF(x + 7.2f, y + 2.2f),
            new PointF(x + 7.2f, y + 11.8f),
            new PointF(x + 3.8f, y + 9.0f),
            new PointF(x + 1.2f, y + 9.0f)
        ]);
        if (muted || pct == 0)
        {
            g.DrawLine(pen, x + 9.6f, y + 5.2f, x + 13.0f, y + 8.8f);
            g.DrawLine(pen, x + 13.0f, y + 5.2f, x + 9.6f, y + 8.8f);
        }
        else
        {
            if (pct >= 1) g.DrawArc(pen, x + 6.5f, y + 4.5f, 4.2f, 5.0f, -45f, 90f);
            if (pct >= 34) g.DrawArc(pen, x + 6.4f, y + 2.5f, 6.8f, 9.0f, -48f, 96f);
        }
    }

    private static void DrawBatteryGlyph(Graphics g, float x, float y, int pct, Color outline, Color fill)
    {
        using (var cap = WonderTheme.RoundRect(new RectangleF(x + 0.8f, y + 3.0f, 11.6f, 8.0f), 1.8f))
        using (var pen = IconPen(outline)) g.DrawPath(pen, cap);
        using (var nub = new SolidBrush(outline)) g.FillRectangle(nub, x + 13.0f, y + 5.2f, 1.6f, 3.6f);
        float fw = Math.Clamp(pct / 100f, 0f, 1f) * 8.4f;
        if (fw > 0.5f)
        {
            using var fp = WonderTheme.RoundRect(new RectangleF(x + 2.4f, y + 4.6f, fw, 4.8f), 1.0f);
            using var fb = new SolidBrush(fill);
            g.FillPath(fb, fp);
        }
    }

    private static void DrawQuickSettingsGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = IconPen(c);
        g.DrawLine(pen, x + 1.4f, y + 4.2f, x + 3.4f, y + 4.2f);
        g.DrawLine(pen, x + 7.2f, y + 4.2f, x + 12.6f, y + 4.2f);
        g.DrawEllipse(pen, x + 3.6f, y + 2.4f, 3.6f, 3.6f);
        g.DrawLine(pen, x + 1.4f, y + 9.8f, x + 6.8f, y + 9.8f);
        g.DrawLine(pen, x + 10.6f, y + 9.8f, x + 12.6f, y + 9.8f);
        g.DrawEllipse(pen, x + 6.8f, y + 8.0f, 3.6f, 3.6f);
    }

    private static void DrawBellGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = IconPen(c);
        g.DrawArc(pen, x + 3.0f, y + 1.8f, 8.0f, 8.0f, 180f, 180f);
        g.DrawLine(pen, x + 3.0f, y + 5.8f, x + 2.0f, y + 10.2f);
        g.DrawLine(pen, x + 11.0f, y + 5.8f, x + 12.0f, y + 10.2f);
        g.DrawLine(pen, x + 1.6f, y + 10.2f, x + 12.4f, y + 10.2f);
        g.DrawArc(pen, x + 5.4f, y + 10.2f, 3.2f, 2.4f, 0f, 180f);
    }

    private static void DrawPowerGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = IconPen(c);
        g.DrawArc(pen, x + 2.0f, y + 2.6f, 10.0f, 10.0f, -52f, 284f);
        g.DrawLine(pen, x + 7.0f, y + 1.2f, x + 7.0f, y + 6.6f);
    }

    // ---- Interactions ----

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _tooltipPopup?.HideTooltip();
        var pt = ToLogical(e.Location);
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(pt));
        if (hit != null) { _pressedId = hit.Id; RenderAndCommit(force: true); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!string.IsNullOrEmpty(_pressedId)) { _pressedId = ""; RenderAndCommit(force: true); }
        var pt = ToLogical(e.Location);
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(pt));
        if (e.Button == MouseButtons.Left)
        {
            if ((Environment.TickCount64 - _lastContextMenuClosedTick) < 220)
            {
                _lastContextMenuClosedTick = 0;
                return;
            }
            hit?.OnLeftClick?.Invoke();
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (hit?.OnRightClick != null) hit.OnRightClick();
            else ShowContextMenu(e.Location);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var pt = ToLogical(e.Location);
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(pt));
        if (hit is { SupportsVolumeWheel: true })
        {
            _monitor.AdjustVolume(e.Delta > 0 ? 4 : -4);
            RenderAndCommit(force: true);
            if (_cfg.ShowTooltips && !_popupOpen)
            {
                _tooltipPopup ??= new ToolbarTooltipPopup();
                float d = Dpi;
                int ax = _restBounds.Left + (int)((hit.Bounds.X + hit.Bounds.Width * 0.5f) * d);
                int ay = IsBottom ? _restBounds.Top + (int)((hit.Bounds.Top - 6f) * d) : _restBounds.Top + (int)((hit.Bounds.Bottom + 6f) * d);
                _tooltipPopup.ShowTooltip("volume", _monitor.Current.IsMuted ? "Volume: Muted" : $"Volume: {_monitor.Current.VolumePct}%",
                    null, null, new Point(ax, ay), _screen.Bounds, openUpward: IsBottom, _cfg);
            }
        }
    }

    private void OpenPowerModal()
    {
        _tooltipPopup?.HideTooltip();
        if (_activeFlyout != null && !_activeFlyout.IsDisposed) _activeFlyout.Close();
        if (_powerModal != null && !_powerModal.IsDisposed) { _powerModal.Close(); return; }
        if ((Environment.TickCount64 - _lastPowerModalClosedTick) < 320)
        {
            _lastPowerModalClosedTick = 0;
            return;
        }

        _popupOpen = true;
        _powerModal = new ToolbarPowerModal(_cfg, _screen, onClosed: () =>
        {
            _popupOpen = false;
            _powerModal = null;
            _lastPowerModalClosedTick = Environment.TickCount64;
            RenderAndCommit(force: true);
            WakeAnimator();
        });
        _powerModal.Show();
        RenderAndCommit(force: true);
    }

    private void ToggleFlyout(ToolbarFlyoutKind kind, string anchorId)
    {
        _tooltipPopup?.HideTooltip();
        if (_powerModal != null && !_powerModal.IsDisposed) _powerModal.Close();
        if (_activeFlyout != null && !_activeFlyout.IsDisposed)
        {
            bool same = _activeFlyout.Kind == kind;
            _activeFlyout.Close();
            if (same) return;
        }

        // Pressing the same toolbar module button again after OnDeactivate just closed its flyout
        // on mouse-down should leave it closed instead of replaying the open animation!
        if (_lastClosedFlyoutKind == kind && (Environment.TickCount64 - _lastFlyoutClosedTick) < 320)
        {
            _lastClosedFlyoutKind = null;
            _lastFlyoutClosedTick = 0;
            return;
        }

        var hit = _hits.FirstOrDefault(h => h.Id == anchorId);
        float d = Dpi;
        int ax = hit != null ? _restBounds.Left + (int)((hit.Bounds.X + hit.Bounds.Width * 0.5f) * d) : _restBounds.Left + _restBounds.Width / 2;
        int ay = IsBottom
            ? _restBounds.Top + (hit != null ? (int)((hit.Bounds.Top - 4f) * d) : 0)
            : _restBounds.Top + (hit != null ? (int)((hit.Bounds.Bottom + 4f) * d) : _surfH);

        _popupOpen = true;
        _activeFlyoutAnchor = anchorId;
        var openedKind = kind;
        _activeFlyout = new ToolbarFlyoutForm(
            _cfg,
            _monitor,
            kind,
            new Point(ax, ay),
            _screen.Bounds,
            openUpward: IsBottom,
            onOpenPowerModal: OpenPowerModal,
            onStateChanged: () => RenderAndCommit(force: true),
            onClosed: () =>
            {
                _popupOpen = false;
                _activeFlyout = null;
                _activeFlyoutAnchor = "";
                _lastClosedFlyoutKind = openedKind;
                _lastFlyoutClosedTick = Environment.TickCount64;
                RenderAndCommit(force: true);
                WakeAnimator();
            },
            onOpenSettings: _onOpenSettings,
            onTogglePinTrayApp: _onTogglePinTrayApp);
        _activeFlyout.Show();
        RenderAndCommit(force: true);
    }

    private void ShowContextMenu(Point localPt)
    {
        _tooltipPopup?.HideTooltip();
        static Action<Graphics, RectangleF, Color> Icon(string name) =>
            (g, r, c) => ToolbarSvgIcons.Draw(g, name, r.X + r.Width * 0.5f, r.Y + r.Height * 0.5f, 14f, c);

        var items = new List<WonderMenuEntry>
        {
            new("Fancy Toolbar", IsHeader: true),
            new("", IsSeparator: true),
            new("Fancy Toolbar Settings...", () => _onOpenSettings(), DrawIcon: Icon("RiSettings4Fill")),
            new("", IsSeparator: true),
            new("System Telemetry", () => ToggleFlyout(ToolbarFlyoutKind.Performance, "cpu"), DrawIcon: Icon("TbNetwork")),
            new("Quick Settings", () => ToggleFlyout(ToolbarFlyoutKind.QuickSettings, "quick-settings"), DrawIcon: Icon("IoWifiSharp")),
            new("", IsSeparator: true),
            new("Power Menu", OpenPowerModal, IsDanger: true, DrawIcon: Icon("IoPower"))
        };

        _popupOpen = true;
        WonderContextMenu.ShowMenu(items, PointToScreen(localPt), onClosed: () =>
        {
            _popupOpen = false;
            _lastContextMenuClosedTick = Environment.TickCount64;
            WakeAnimator();
        }, outlineColor: WonderTheme.FromHex(_cfg.BorderColor, 255));
    }

    private static void OpenTaskView()
    {
        keybd_event(0x5B, 0, 0, UIntPtr.Zero); keybd_event(0x09, 0, 0, UIntPtr.Zero);
        keybd_event(0x09, 0, 0x0002, UIntPtr.Zero); keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    private void CreateSurface(int w, int h)
    {
        DisposeSurface();
        _surfW = Math.Max(64, w);
        _surfH = Math.Max(22, h);
        var bmi = new Win32.BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(), biWidth = _surfW, biHeight = -_surfH, biPlanes = 1, biBitCount = 32, biCompression = 0 };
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
            _idleTimer.Stop(); _idleTimer.Dispose();
            try { _animCts.Cancel(); } catch { }
            try { _animWake.Set(); } catch { }
            try { _vsyncThread?.Join(150); } catch { }
            _animCts.Dispose(); _animWake.Dispose();
            try { _tooltipPopup?.HideTooltip(); } catch { }
            _tooltipPopup?.Dispose();
            try { _activeFlyout?.Close(); } catch { }
            _activeFlyout?.Dispose();
            try { _powerModal?.Close(); } catch { }
            _powerModal?.Dispose();
            _textFont?.Dispose(); _semiFont?.Dispose(); _smallFont?.Dispose();
            _centerFmt.Dispose(); _leftFmt.Dispose();
            foreach (var bmp in _pinnedIconCache.Values) { try { bmp.Dispose(); } catch { } }
            _pinnedIconCache.Clear();
            DisposeSurface();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
