using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderDockAddon;

/// <summary>
/// Interactive per-pixel alpha layered Dock overlay with DWM VSync-locked critically-damped
/// macOS wave spring physics, pop-up lift, click launch bounce, custom Start Menu,
/// dirty-rect partial layered uploads, and smooth edge auto-hide.
/// </summary>
internal sealed unsafe class DockOverlayForm : Form
{
    private readonly DockWindowTracker _tracker;
    private readonly Action<DockPinnedApp> _onPinApp;
    private readonly Action<string> _onUnpinApp;
    private readonly Action<DockPinnedApp> _onPinStartApp;
    private readonly Action<string> _onUnpinStartApp;
    private readonly Action<string, int> _onMoveStartApp;
    private readonly Action<int, int> _onReorderStartApp;
    private readonly Action<int, int> _onReorderPinnedApp;
    private readonly Action<int, int> _onReorderDockModule;
    private readonly Action _onOpenSettings;

    private WonderDockConfig _cfg;
    private readonly List<DockItemModel> _items = [];
    private readonly Dictionary<string, DockItemModel> _itemByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _runningOrder = []; // Stable insertion order prevents icons swapping on focus change

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;
    private int _surfW, _surfH;
    private Rectangle _restBounds;
    private bool _hasEdgeNeighbor;
    private bool _fullSurfaceInitialized;
    private Rectangle _prevDirtyRect;
    private int _lastCommitX = int.MinValue, _lastCommitY = int.MinValue;
    private byte _lastCommitAlpha = 255;

    // VSync animation thread (0% CPU when idle via ManualResetEventSlim, monitor refresh rate when active)
    private readonly ManualResetEventSlim _animWake = new(false);
    private readonly CancellationTokenSource _animCts = new();
    private bool _disposed;
    private Thread? _vsyncThread;
    private int _frameQueued;

    // Low-frequency idle watcher & off-thread window poll trigger
    private readonly System.Windows.Forms.Timer _idleTimer;
    private int _pollBusy;
    private long _lastFrameTs = Stopwatch.GetTimestamp();
    private long _lastWindowPollTick;
    private long _lastOverlapPollTick;
    private long _lastRecyclePollTick;
    private long _recycleBinCount;
    private long _edgeEnterTick;
    private long _hoverLeaveTick;

    private float _revealProgress = 1f;
    private float _revealVel;
    private bool _wantVisible = true;
    private bool _wasSliding;
    private volatile bool _overlappedByWindow;
    private bool _cursorInDock;
    private bool _menuOpen;
    private long _lastStartMenuClosedTick;
    private long _lastContextMenuClosedTick;
    private bool _startMenuClosedOnMouseDown;
    private DockStartMenuForm? _startMenu;
    private DockPreviewPopup? _previewPopup;
    private long _previewHideTick;
    private string _previewTargetKey = "";
    private long _previewHoverStartTick;
    private bool _previewShownForTarget;
    private bool _needSettledPass;

    private int _hoveredIndex = -1;
    private int _pressedIndex = -1;
    private float _tooltipAlpha;
    private string _tooltipText = "";
    private float _tooltipX, _tooltipXVel, _tooltipY;
    private bool _hasTooltipPos;
    private RectangleF _pillBounds;

    // Continuous sub-pixel macOS wave state & zero-GC reusable buffers
    private float _smoothHoverBlend;
    private float _smoothCursorAxis;
    private bool _hasCursorAxis;
    private float _lastFrameDt = 0.016f;
    private long _lastHoverMotionTick;
    private Point _lastHoverMotionPt = new(-9999, -9999);
    private float[] _restCenters = new float[32];
    private readonly PointF[] _blitPts = new PointF[3];
    private string _lastWinSnapSig = "";
    private readonly Dictionary<string, Bitmap> _glyphSpriteCache = new(StringComparer.Ordinal);

    private readonly Font _tooltipFont = new("Segoe UI Variable Text Semibold", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _playerTitleFont = new("Segoe UI Variable Text Semibold", 13.0f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _badgeFont = new("Segoe UI Variable Text Semibold", 10f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly StringFormat _centerFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
    private readonly StringFormat _leftEllipFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private ImageAttributes? _iconAttr;
    private string _filterKey = "";
    private string _lastIdleRenderKey = "";

    // Seelen UI Live Media Player Module state
    private readonly DockMediaReader _mediaReader = new();
    private DockMediaState _media = new();
    private ulong _mediaThumbHash;
    private Bitmap? _mediaCoverBmp;
    private Bitmap? _mediaBackdropBmp;
    private RectangleF _mediaPrevRect;
    private RectangleF _mediaPlayRect;
    private RectangleF _mediaNextRect;
    private Point _lastLocalCursor = new(-9999, -9999);

    // Live drag-and-drop reorder state for Dock icons & modules
    private DockItemModel? _dragItem;
    private Point _dragDownPt;
    private Point _dragCurrPt;
    private bool _isDragging;
    private int _dragTargetIdx = -1;
    private float _dragDropBarPos = -1f;

    public DockOverlayForm(
        WonderDockConfig cfg,
        DockWindowTracker tracker,
        Action<DockPinnedApp> onPinApp,
        Action<string> onUnpinApp,
        Action<DockPinnedApp> onPinStartApp,
        Action<string> onUnpinStartApp,
        Action<string, int> onMoveStartApp,
        Action<int, int> onReorderStartApp,
        Action<int, int> onReorderPinnedApp,
        Action<int, int> onReorderDockModule,
        Action onOpenSettings)
    {
        _cfg = cfg;
        _tracker = tracker;
        _onPinApp = onPinApp;
        _onUnpinApp = onUnpinApp;
        _onPinStartApp = onPinStartApp;
        _onUnpinStartApp = onUnpinStartApp;
        _onMoveStartApp = onMoveStartApp;
        _onReorderStartApp = onReorderStartApp;
        _onReorderPinnedApp = onReorderPinnedApp;
        _onReorderDockModule = onReorderDockModule;
        _onOpenSettings = onOpenSettings;

        Text = "Wonder Widgets - Dock";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;

        _idleTimer = new System.Windows.Forms.Timer { Interval = 160 };
        _idleTimer.Tick += OnIdleTick;

        _mediaReader.StateUpdated += OnMediaStateUpdated;
    }

    private void OnMediaStateUpdated(DockMediaState st)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                bool changed = st.HasSession != _media.HasSession ||
                               st.IsPlaying != _media.IsPlaying ||
                               !string.Equals(st.Title, _media.Title, StringComparison.Ordinal) ||
                               st.ThumbnailHash != _mediaThumbHash;
                _media = st;
                if (st.ThumbnailHash != _mediaThumbHash)
                {
                    _mediaThumbHash = st.ThumbnailHash;
                    _mediaCoverBmp?.Dispose(); _mediaCoverBmp = null;
                    _mediaBackdropBmp?.Dispose(); _mediaBackdropBmp = null;
                    if (st.ThumbnailBytes is { Length: > 64 })
                    {
                        var (cov, bg) = DockMediaReader.DecodeArtAndBackdrop(st.ThumbnailBytes);
                        _mediaCoverBmp = cov;
                        _mediaBackdropBmp = bg;
                    }
                }
                if (changed)
                {
                    _lastIdleRenderKey = "";
                    RenderAndCommit(forceFull: false);
                }
            });
        }
        catch { }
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
        _tracker.SetWindowsTaskbarHidden(_cfg.HideWindowsTaskbar);
        _mediaReader.SetEnabled(_cfg.HasModule("player"));
        RebuildSurfaceBounds();
        // Show pinned apps on frame 1 (0ms); fetch running windows off-thread so startup/hibernate wake never blocks UI!
        ApplyWindowSnapshot([]);
        _wantVisible = _cfg.HideMode != "Always";
        _revealProgress = _wantVisible ? 1f : 0f;
        _revealVel = 0f;
        _lastFrameTs = Stopwatch.GetTimestamp();
        RenderAndCommit(forceFull: true);
        _lastWindowPollTick = 0;
        QueueBackgroundPoll(Environment.TickCount64 + 10000);
        StartVsyncLoop();
        _idleTimer.Start();
    }

    public void UpdateConfig(WonderDockConfig cfg)
    {
        _cfg = cfg;
        _filterKey = "";
        _lastIdleRenderKey = "";
        _lastWinSnapSig = "";
        DisposeGlyphSprites();
        _tracker.SetWindowsTaskbarHidden(_cfg.HideWindowsTaskbar);
        _mediaReader.SetEnabled(_cfg.HasModule("player"));
        RebuildSurfaceBounds();
        ApplyWindowSnapshot(_tracker.SnapshotRunningWindows(IsHandleCreated ? Handle : IntPtr.Zero));
        if (_cfg.HideMode == "Never") _wantVisible = true;
        RenderAndCommit(forceFull: true);
        if (_startMenu != null && !_startMenu.IsDisposed)
            _startMenu.RefreshLayoutFromConfig(_cfg, GetStartMenuAnchor());
        WakeAnimator();
    }

    private void DisposeGlyphSprites()
    {
        foreach (var bmp in _glyphSpriteCache.Values) { try { bmp.Dispose(); } catch { } }
        _glyphSpriteCache.Clear();
    }

    private Point GetStartMenuAnchor(DockItemModel? triggerItem = null)
    {
        // Always compute from the resting visible dock geometry so auto-hidden/sliding states
        // never push the Start Menu anchor down to the very bottom edge of the screen.
        var scr = Screen.PrimaryScreen!.Bounds;
        int pillCross = Math.Clamp(_cfg.IconSize, 28, 68) + Math.Clamp(_cfg.Padding, 4, 20) * 2;
        int margin = Math.Clamp(_cfg.EdgeMargin, 0, 180);
        var startBtn = triggerItem ?? _items.FirstOrDefault(i => i.Kind == DockEntryKind.StartButton);
        bool useVisibleBtn = _revealProgress > 0.5f && startBtn != null && startBtn.LastHitRect.Width > 0 && startBtn.LastHitRect.Height > 0;

        if (IsVertical)
        {
            int ax = _cfg.Position == "Left"
                ? scr.Left + margin + pillCross
                : scr.Right - margin - pillCross;
            int ay = useVisibleBtn
                ? _restBounds.Top + (int)(startBtn!.LastHitRect.Y + startBtn.LastHitRect.Height * 0.5f)
                : scr.Top + scr.Height / 2;
            return new Point(ax, ay);
        }
        else
        {
            int ax = useVisibleBtn
                ? _restBounds.Left + (int)(startBtn!.LastHitRect.X + startBtn.LastHitRect.Width * 0.5f)
                : scr.Left + scr.Width / 2;
            int ay = _cfg.Position == "Top"
                ? scr.Top + margin + pillCross
                : scr.Bottom - margin - pillCross;
            return new Point(ax, ay);
        }
    }

    public void PreviewStartMenu()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (_startMenu != null && !_startMenu.IsDisposed)
        {
            _startMenu.Close();
            return;
        }
        if ((Environment.TickCount64 - _lastStartMenuClosedTick) < 320)
        {
            _lastStartMenuClosedTick = 0;
            return;
        }
        OpenStartMenuAt(GetStartMenuAnchor(), previewMode: true);
    }

    private void OpenStartMenuAt(Point anchorScreenPt, bool previewMode = false)
    {
        _menuOpen = true;
        _startMenu = new DockStartMenuForm(
            _cfg,
            _tracker,
            anchorScreenPt,
            onPinDockApp: _onPinApp,
            onUnpinDockApp: _onUnpinApp,
            onPinStartApp: _onPinStartApp,
            onUnpinStartApp: _onUnpinStartApp,
            onMoveStartApp: _onMoveStartApp,
            onReorderStartApp: _onReorderStartApp,
            onClosed: () =>
            {
                _menuOpen = false;
                _startMenu = null;
                _lastStartMenuClosedTick = Environment.TickCount64;
                _lastIdleRenderKey = "";
                WakeAnimator();
            },
            previewMode: previewMode);
        _startMenu.Show();
        _lastIdleRenderKey = "";
        RenderAndCommit(forceFull: false);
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
                else if (DwmFlush() != 0 || (Stopwatch.GetTimestamp() - dwmT0) < (Stopwatch.Frequency / 500))
                {
                    Thread.Sleep(16);
                }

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
            Name = "WonderDock.VSync"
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

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        WakeAnimator();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragItem != null && (e.Button & MouseButtons.Left) != 0)
        {
            int dx = e.X - _dragDownPt.X, dy = e.Y - _dragDownPt.Y;
            if (!_isDragging && (dx * dx + dy * dy) >= 36)
            {
                _isDragging = true;
                Capture = true;
                _previewPopup?.HidePreview();
                Cursor = Cursors.SizeAll;
            }
            if (_isDragging)
            {
                _dragCurrPt = e.Location;
                UpdateDockDragTarget(e.Location);
                RenderAndCommit(forceFull: true);
                return;
            }
        }
        WakeAnimator();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_isDragging && !Capture)
        {
            _dragItem = null;
            _isDragging = false;
            _dragTargetIdx = -1;
            _dragDropBarPos = -1f;
            _pressedIndex = -1;
            Cursor = Cursors.Default;
            RenderAndCommit(forceFull: true);
            WakeAnimator();
        }
    }

    private void UpdateDockDragTarget(Point pt)
    {
        if (_dragItem == null) return;
        float axis = IsVertical ? pt.Y : pt.X;
        float EdgeStart(RectangleF r) => IsVertical ? r.Top : r.Left;
        float EdgeEnd(RectangleF r) => IsVertical ? r.Bottom : r.Right;
        float Center(RectangleF r) => IsVertical ? (r.Top + r.Height * 0.5f) : (r.Left + r.Width * 0.5f);

        // Unified slot-boundary calculation: insertSlot is in [0..list.Count] where 0 = before first, Count = after last.
        // Drop bar position and final index are guaranteed 100% consistent (including first & last slots!).
        (int FinalIdx, float BarPos) ComputeSlot<T>(IReadOnlyList<T> list, int fromListIdx, Func<T, RectangleF> rectOf)
        {
            int insertSlot = list.Count;
            float bar = EdgeEnd(rectOf(list[^1])) + 2f;
            for (int i = 0; i < list.Count; i++)
            {
                if (axis < Center(rectOf(list[i])))
                {
                    insertSlot = i;
                    bar = EdgeStart(rectOf(list[i])) - 2f;
                    break;
                }
            }
            int finalIdx = insertSlot > fromListIdx ? insertSlot - 1 : insertSlot;
            finalIdx = Math.Clamp(finalIdx, 0, list.Count - 1);
            return (finalIdx, bar);
        }

        if (_dragItem.Kind == DockEntryKind.PinnedApp)
        {
            var pinned = _items.Where(x => x.Kind == DockEntryKind.PinnedApp && x.PinnedIndex >= 0).ToList();
            if (pinned.Count < 2) { _dragTargetIdx = _dragItem.PinnedIndex; _dragDropBarPos = -1f; return; }
            int fromPos = pinned.FindIndex(x => x.PinnedIndex == _dragItem.PinnedIndex);
            if (fromPos < 0) return;
            var (finalPos, bar) = ComputeSlot(pinned, fromPos, x => x.LastHitRect);
            _dragTargetIdx = pinned[finalPos].PinnedIndex;
            _dragDropBarPos = bar;
            return;
        }

        if (_dragItem.Kind == DockEntryKind.RunningApp)
        {
            var running = _items.Where(x => x.Kind == DockEntryKind.RunningApp).ToList();
            if (running.Count < 2) { _dragTargetIdx = -1; _dragDropBarPos = -1f; return; }
            int fromPos = running.FindIndex(x => x.ProcessName.Equals(_dragItem.ProcessName, StringComparison.OrdinalIgnoreCase));
            if (fromPos < 0) return;
            var (finalPos, bar) = ComputeSlot(running, fromPos, x => x.LastHitRect);
            _dragTargetIdx = finalPos;
            _dragDropBarPos = bar;
            return;
        }

        // Dock module drag: group distinct ModuleIndex spans so multi-icon modules (pinned/running) act as one unit
        var modGroups = new List<(int ModIdx, RectangleF Span)>();
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (it.ModuleIndex < 0 || it.Kind == DockEntryKind.Separator) continue;
            int existing = modGroups.FindIndex(m => m.ModIdx == it.ModuleIndex);
            if (existing >= 0)
                modGroups[existing] = (it.ModuleIndex, RectangleF.Union(modGroups[existing].Span, it.LastHitRect));
            else
                modGroups.Add((it.ModuleIndex, it.LastHitRect));
        }
        if (modGroups.Count < 2) { _dragTargetIdx = _dragItem.ModuleIndex; _dragDropBarPos = -1f; return; }
        int fromModPos = modGroups.FindIndex(m => m.ModIdx == _dragItem.ModuleIndex);
        if (fromModPos < 0) return;
        var (finalModPos, modBar) = ComputeSlot(modGroups, fromModPos, m => m.Span);
        _dragTargetIdx = modGroups[finalModPos].ModIdx;
        _dragDropBarPos = modBar;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        WakeAnimator();
    }

    private bool IsVertical => _cfg.Position is "Left" or "Right";

    private Rectangle GetOverlayBounds()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        int baseSz = Math.Clamp(_cfg.IconSize, 28, 68);
        int zoomSz = _cfg.EnableMagnification ? Math.Max(baseSz, Math.Clamp(_cfg.ZoomSize, 44, 108)) : baseSz;
        int lift = _cfg.EnableMagnification ? Math.Clamp(_cfg.PopLiftPx, 0, 32) : 0;
        int pad = Math.Clamp(_cfg.Padding, 4, 20);
        int margin = Math.Clamp(_cfg.EdgeMargin, 0, 180);
        int depth = margin + pad * 2 + zoomSz + lift + 46;
        int maxH = (scr.Height * 2) / 3;
        int maxW = (scr.Width * 2) / 3;

        return _cfg.Position switch
        {
            "Top"   => new Rectangle(scr.Left, scr.Top, scr.Width, Math.Min(maxH, depth)),
            "Left"  => new Rectangle(scr.Left, scr.Top, Math.Min(maxW, depth + 64), scr.Height),
            "Right" => new Rectangle(scr.Right - Math.Min(maxW, depth + 64), scr.Top, Math.Min(maxW, depth + 64), scr.Height),
            _       => new Rectangle(scr.Left, scr.Bottom - Math.Min(maxH, depth), scr.Width, Math.Min(maxH, depth))
        };
    }

    private Rectangle GetEdgeTriggerRect()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        const int trigger = 5;
        return _cfg.Position switch
        {
            "Top"   => new Rectangle(scr.Left, scr.Top, scr.Width, trigger),
            "Left"  => new Rectangle(scr.Left, scr.Top, trigger, scr.Height),
            "Right" => new Rectangle(scr.Right - trigger, scr.Top, trigger, scr.Height),
            _       => new Rectangle(scr.Left, scr.Bottom - trigger, scr.Width, trigger)
        };
    }

    private Rectangle GetOverlapCheckBand()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        int band = Math.Clamp(_cfg.IconSize, 28, 68) + Math.Clamp(_cfg.Padding, 4, 20) * 2 + Math.Clamp(_cfg.EdgeMargin, 0, 180);
        return _cfg.Position switch
        {
            "Top"   => new Rectangle(scr.Left + 80, scr.Top, Math.Max(200, scr.Width - 160), band),
            "Left"  => new Rectangle(scr.Left, scr.Top + 80, band, Math.Max(200, scr.Height - 160)),
            "Right" => new Rectangle(scr.Right - band, scr.Top + 80, band, Math.Max(200, scr.Height - 160)),
            _       => new Rectangle(scr.Left + 80, scr.Bottom - band, Math.Max(200, scr.Width - 160), band)
        };
    }

    private static bool CheckHasNeighborOnEdge(Rectangle scr, string pos)
    {
        var probe = pos switch
        {
            "Top"   => new Rectangle(scr.Left + 8, scr.Top - 24, Math.Max(16, scr.Width - 16), 20),
            "Left"  => new Rectangle(scr.Left - 24, scr.Top + 8, 20, Math.Max(16, scr.Height - 16)),
            "Right" => new Rectangle(scr.Right + 4, scr.Top + 8, 20, Math.Max(16, scr.Height - 16)),
            _       => new Rectangle(scr.Left + 8, scr.Bottom + 4, Math.Max(16, scr.Width - 16), 20)
        };
        foreach (var s in Screen.AllScreens)
            if (s.Bounds != scr && s.Bounds.IntersectsWith(probe)) return true;
        return false;
    }

    private void RebuildSurfaceBounds()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        _hasEdgeNeighbor = CheckHasNeighborOnEdge(scr, _cfg.Position);
        var b = GetOverlayBounds();
        _restBounds = b;
        if (b.Width != _surfW || b.Height != _surfH || _surfaceGfx == null)
        {
            CreateSurface(b.Width, b.Height);
            _fullSurfaceInitialized = false;
            _prevDirtyRect = new Rectangle(0, 0, _surfW, _surfH);
        }
        _lastCommitX = int.MinValue;
        _lastCommitY = int.MinValue;
        Location = b.Location;
        Size = b.Size;
        if (IsHandleCreated)
            Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
    }

    private void QueueBackgroundPoll(long nowTick)
    {
        bool dockHidden = _revealProgress <= 0.01f && _cfg.HideMode != "Never";
        bool needWins = !dockHidden && nowTick - _lastWindowPollTick >= 1100;
        bool needOverlap = _cfg.HideMode == "OnOverlap" && nowTick - _lastOverlapPollTick >= 900;
        bool needRecycle = !dockHidden && _cfg.HasModule("recycle-bin") && nowTick - _lastRecyclePollTick >= 6000;
        if (!needWins && !needOverlap && !needRecycle) return;
        if (Interlocked.CompareExchange(ref _pollBusy, 1, 0) != 0) return;

        if (needWins) _lastWindowPollTick = nowTick;
        if (needOverlap) _lastOverlapPollTick = nowTick;
        if (needRecycle) _lastRecyclePollTick = nowTick;
        IntPtr selfHwnd = IsHandleCreated ? Handle : IntPtr.Zero;
        Rectangle overlapBand = needOverlap ? GetOverlapCheckBand() : Rectangle.Empty;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                List<DockWindowTracker.RunningWindowInfo>? wins = needWins ? _tracker.SnapshotRunningWindows(selfHwnd) : null;
                bool winsChanged = false;
                if (wins != null)
                {
                    var sigSb = new StringBuilder(wins.Count * 24);
                    for (int i = 0; i < wins.Count; i++)
                        sigSb.Append(wins[i].Hwnd).Append(':').Append(wins[i].GroupKey).Append(wins[i].IsFocused ? 'F' : 'n').Append(';');
                    string sig = sigSb.ToString();
                    if (sig != _lastWinSnapSig)
                    {
                        _lastWinSnapSig = sig;
                        winsChanged = true;
                    }
                }
                bool? overlap = needOverlap ? _tracker.IsAnyWindowOverlappingEdge(selfHwnd, overlapBand) : null;
                long? binCount = needRecycle ? DockWindowTracker.QueryRecycleBinCount() : null;

                bool needUiUpdate = winsChanged ||
                    (overlap.HasValue && overlap.Value != _overlappedByWindow) ||
                    (binCount.HasValue && binCount.Value != _recycleBinCount);

                if (needUiUpdate && !IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(() =>
                    {
                        if (IsDisposed) return;
                        if (overlap.HasValue) _overlappedByWindow = overlap.Value;
                        if (binCount.HasValue) _recycleBinCount = binCount.Value;
                        if (winsChanged && wins != null && !_isDragging)
                        {
                            ApplyWindowSnapshot(wins);
                            if (_revealProgress > 0.05f) WakeAnimator();
                        }
                        if (!_animWake.IsSet)
                            RenderAndCommit(forceFull: false);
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

    private void ApplyWindowSnapshot(List<DockWindowTracker.RunningWindowInfo> running)
    {
        var byGroup = new Dictionary<string, List<DockWindowTracker.RunningWindowInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in running)
        {
            string gk = string.IsNullOrWhiteSpace(w.GroupKey) ? w.ProcessName : w.GroupKey;
            if (!byGroup.TryGetValue(gk, out var grp))
            {
                grp = [];
                byGroup[gk] = grp;
            }
            grp.Add(w);
        }

        var nextItems = new List<DockItemModel>();
        var consumedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        float baseSz = Math.Clamp(_cfg.IconSize, 28, 68);

        DockItemModel ReuseOrCreate(string key, DockEntryKind kind)
        {
            if (_itemByKey.TryGetValue(key, out var existing))
            {
                existing.Kind = kind;
                existing.Windows.Clear();
                return existing;
            }
            var created = new DockItemModel { Key = key, Kind = kind, CurrentSize = baseSz };
            _itemByKey[key] = created;
            return created;
        }

        var modules = (_cfg.DockModules != null && _cfg.DockModules.Count > 0)
            ? _cfg.DockModules
            : ["start", "search", "taskview", "divider", "pinned", "running", "divider", "player", "recycle-bin", "show-desktop"];

        if (modules.Contains("pinned", StringComparer.OrdinalIgnoreCase))
        {
            foreach (var pin in _cfg.PinnedApps)
            {
                string pgk = _tracker.GetPinGroupKey(pin);
                if (!string.IsNullOrWhiteSpace(pgk) && byGroup.ContainsKey(pgk))
                    consumedGroups.Add(pgk);
            }
        }

        int sepIdx = 0;
        for (int modIdx = 0; modIdx < modules.Count; modIdx++)
        {
            string mod = modules[modIdx];
            switch (mod.ToLowerInvariant())
            {
                case "start":
                {
                    var start = ReuseOrCreate("__start__", DockEntryKind.StartButton);
                    start.DisplayName = "Start"; start.IsPinned = true; start.IsRunning = false; start.IsFocused = false; start.WindowCount = 0;
                    start.ModuleIndex = modIdx; start.PinnedIndex = -1;
                    nextItems.Add(start);
                    break;
                }
                case "search":
                {
                    var search = ReuseOrCreate("__search__", DockEntryKind.SearchButton);
                    search.DisplayName = "Search"; search.IsPinned = true; search.IsRunning = false; search.IsFocused = false; search.WindowCount = 0;
                    search.ModuleIndex = modIdx; search.PinnedIndex = -1;
                    nextItems.Add(search);
                    break;
                }
                case "taskview":
                {
                    var tv = ReuseOrCreate("__taskview__", DockEntryKind.TaskViewButton);
                    tv.DisplayName = "Task View"; tv.IsPinned = true; tv.IsRunning = false; tv.IsFocused = false; tv.WindowCount = 0;
                    tv.ModuleIndex = modIdx; tv.PinnedIndex = -1;
                    nextItems.Add(tv);
                    break;
                }
                case "divider":
                {
                    if (nextItems.Count > 0 && nextItems[^1].Kind != DockEntryKind.Separator)
                        nextItems.Add(new DockItemModel { Key = $"__sep_{sepIdx++}__", Kind = DockEntryKind.Separator, ModuleIndex = modIdx, PinnedIndex = -1 });
                    break;
                }
                case "pinned":
                {
                    for (int pinIdx = 0; pinIdx < _cfg.PinnedApps.Count; pinIdx++)
                    {
                        var pin = _cfg.PinnedApps[pinIdx];
                        string key = $"pin:{pin.TargetPath}|{pin.Name}";
                        var item = ReuseOrCreate(key, DockEntryKind.PinnedApp);
                        item.DisplayName = string.IsNullOrWhiteSpace(pin.Name) ? pin.ProcessName : pin.Name;
                        item.ProcessName = pin.ProcessName;
                        item.LaunchPath = pin.TargetPath;
                        item.LaunchArgs = pin.Arguments;
                        // Prefer .lnk / .url TargetPath so pinned custom-icon shortcuts (PWAs, games) always keep their real icon!
                        string pinIcon = (!string.IsNullOrWhiteSpace(pin.TargetPath) &&
                            (pin.TargetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || pin.TargetPath.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) &&
                            File.Exists(pin.TargetPath))
                            ? pin.TargetPath
                            : (string.IsNullOrWhiteSpace(pin.IconPath) ? pin.TargetPath : pin.IconPath);
                        item.IconPath = pinIcon;
                        item.IsPinned = true;
                        item.ModuleIndex = modIdx;
                        item.PinnedIndex = pinIdx;

                        string pinGroupKey = _tracker.GetPinGroupKey(pin);
                        if (!string.IsNullOrWhiteSpace(pinGroupKey) && byGroup.TryGetValue(pinGroupKey, out var matched))
                        {
                            item.IsRunning = true;
                            item.IsFocused = matched.Any(x => x.IsFocused);
                            item.WindowCount = matched.Count;
                            foreach (var mw in matched) item.Windows.Add(mw.Hwnd);
                            bool iconMissing = string.IsNullOrWhiteSpace(item.IconPath) ||
                                (!item.IconPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !File.Exists(item.IconPath));
                            if (iconMissing)
                            {
                                string liveIcon = !string.IsNullOrWhiteSpace(matched[0].IconUri) ? matched[0].IconUri : matched[0].ExePath;
                                if (!string.IsNullOrWhiteSpace(liveIcon)) item.IconPath = liveIcon;
                            }
                        }
                        else
                        {
                            item.IsRunning = false; item.IsFocused = false; item.WindowCount = 0;
                        }
                        nextItems.Add(item);
                    }
                    break;
                }
                case "running":
                {
                    _runningOrder.RemoveAll(g => !byGroup.ContainsKey(g) || consumedGroups.Contains(g));
                    foreach (var gk in byGroup.Keys)
                    {
                        if (!consumedGroups.Contains(gk) && !_runningOrder.Contains(gk, StringComparer.OrdinalIgnoreCase))
                            _runningOrder.Add(gk);
                    }

                    foreach (var gk in _runningOrder)
                    {
                        if (!byGroup.TryGetValue(gk, out var wins) || wins.Count == 0) continue;
                        string key = $"run:{gk}";
                        var item = ReuseOrCreate(key, DockEntryKind.RunningApp);
                        item.DisplayName = !string.IsNullOrWhiteSpace(wins[0].DisplayOverride)
                            ? wins[0].DisplayOverride
                            : FormatFriendlyName(wins[0].ProcessName, wins[0].Title);
                        item.ProcessName = gk;
                        bool isStoreApp = !string.IsNullOrWhiteSpace(wins[0].IconUri) &&
                                          wins[0].IconUri.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase);
                        item.LaunchPath = isStoreApp ? wins[0].IconUri : wins[0].ExePath;
                        item.LaunchArgs = wins[0].LaunchArgs;
                        item.IconPath = wins[0].IconUri;
                        item.IsPinned = false;
                        item.IsRunning = true;
                        item.IsFocused = wins.Any(x => x.IsFocused);
                        item.WindowCount = wins.Count;
                        item.ModuleIndex = modIdx;
                        item.PinnedIndex = -1;
                        foreach (var mw in wins) item.Windows.Add(mw.Hwnd);
                        nextItems.Add(item);
                    }
                    break;
                }
                case "player":
                {
                    var pl = ReuseOrCreate("__player__", DockEntryKind.MediaPlayer);
                    pl.DisplayName = _media.HasSession ? _media.Title : "No Media Playing";
                    pl.IsPinned = true; pl.IsRunning = false; pl.IsFocused = false; pl.WindowCount = 0;
                    pl.ModuleIndex = modIdx; pl.PinnedIndex = -1;
                    nextItems.Add(pl);
                    break;
                }
                case "media-mini":
                {
                    var prev = ReuseOrCreate("__media_prev__", DockEntryKind.MediaPrev);
                    prev.DisplayName = "Previous Track"; prev.IsPinned = true; prev.IsRunning = false; prev.IsFocused = false; prev.WindowCount = 0;
                    prev.ModuleIndex = modIdx; prev.PinnedIndex = -1;
                    var play = ReuseOrCreate("__media_play__", DockEntryKind.MediaPlayPause);
                    play.DisplayName = "Play / Pause"; play.IsPinned = true; play.IsRunning = false; play.IsFocused = false; play.WindowCount = 0;
                    play.ModuleIndex = modIdx; play.PinnedIndex = -1;
                    var next = ReuseOrCreate("__media_next__", DockEntryKind.MediaNext);
                    next.DisplayName = "Next Track"; next.IsPinned = true; next.IsRunning = false; next.IsFocused = false; next.WindowCount = 0;
                    next.ModuleIndex = modIdx; next.PinnedIndex = -1;
                    nextItems.Add(prev); nextItems.Add(play); nextItems.Add(next);
                    break;
                }
                case "recycle-bin":
                {
                    var bin = ReuseOrCreate("__recycle_bin__", DockEntryKind.RecycleBin);
                    bin.DisplayName = _recycleBinCount > 0 ? $"Recycle Bin ({_recycleBinCount})" : "Recycle Bin";
                    bin.IsPinned = true; bin.IsRunning = false; bin.IsFocused = false;
                    bin.WindowCount = (int)Math.Min(99, _recycleBinCount);
                    bin.ModuleIndex = modIdx; bin.PinnedIndex = -1;
                    nextItems.Add(bin);
                    break;
                }
                case "show-desktop":
                {
                    var desk = ReuseOrCreate("__show_desktop__", DockEntryKind.ShowDesktop);
                    desk.DisplayName = "Show Desktop"; desk.IsPinned = true; desk.IsRunning = false; desk.IsFocused = false; desk.WindowCount = 0;
                    desk.ModuleIndex = modIdx; desk.PinnedIndex = -1;
                    nextItems.Add(desk);
                    break;
                }
            }
        }

        while (nextItems.Count > 0 && nextItems[^1].Kind == DockEntryKind.Separator)
            nextItems.RemoveAt(nextItems.Count - 1);

        _items.Clear();
        _items.AddRange(nextItems);

        if (_itemByKey.Count > _items.Count + 24)
        {
            var activeKeys = new HashSet<string>(_items.Select(x => x.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var k in _itemByKey.Keys.Where(k => !activeKeys.Contains(k)).ToList())
                _itemByKey.Remove(k);
        }
    }

    private static string FormatFriendlyName(string proc, string title)
    {
        if (proc.Equals("Code", StringComparison.OrdinalIgnoreCase)) return "VS Code";
        if (proc.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return "File Explorer";
        if (proc.Equals("chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
        if (proc.Equals("msedge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        if (proc.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase)) return "Terminal";
        if (proc.Equals("SystemSettings", StringComparison.OrdinalIgnoreCase)) return "Settings";
        if (!string.IsNullOrWhiteSpace(proc))
            return char.ToUpperInvariant(proc[0]) + proc[1..];
        return title.Length > 24 ? title[..24] + "…" : title;
    }

    /// <summary>
    /// Computes the stable resting keep-alive hover zone (NEVER shifts while sliding!) and extends
    /// all the way to the screen edge behind/below the dock so the dock stays rock-solid up when the
    /// cursor sits below the dock or at its boundary (zero up-and-down bouncing!).
    /// </summary>
    private RectangleF GetKeepAliveZone()
    {
        float baseSz = Math.Clamp(_cfg.IconSize, 28, 68);
        float pad = Math.Clamp(_cfg.Padding, 4, 20);
        float margin = Math.Clamp(_cfg.EdgeMargin, 0, 180);
        float pillCross = baseSz + pad * 2f;
        float extraCross = MathF.Max(38f, Math.Max(0, _cfg.ZoomSize - _cfg.IconSize) + Math.Max(0, _cfg.PopLiftPx) + 20f);
        float hyst = _cursorInDock ? 14f : 0f;

        if (!IsVertical)
        {
            float pLeft = _pillBounds.IsEmpty ? 0f : _pillBounds.Left;
            float pRight = _pillBounds.IsEmpty ? _surfW : _pillBounds.Right;
            float left = MathF.Max(0f, pLeft - 20f - hyst);
            float right = MathF.Min(_surfW, pRight + 20f + hyst);
            if (_cfg.Position == "Top")
                return RectangleF.FromLTRB(left, -4f, right, margin + pillCross + extraCross + hyst);
            float restPillTop = _surfH - margin - pillCross;
            return RectangleF.FromLTRB(left, restPillTop - extraCross - hyst, right, _surfH + 4f);
        }
        else
        {
            float pTop = _pillBounds.IsEmpty ? 0f : _pillBounds.Top;
            float pBot = _pillBounds.IsEmpty ? _surfH : _pillBounds.Bottom;
            float top = MathF.Max(0f, pTop - 20f - hyst);
            float bot = MathF.Min(_surfH, pBot + 20f + hyst);
            if (_cfg.Position == "Left")
                return RectangleF.FromLTRB(-4f, top, margin + pillCross + extraCross + hyst, bot);
            float restPillLeft = _surfW - margin - pillCross;
            return RectangleF.FromLTRB(restPillLeft - extraCross - hyst, top, _surfW + 4f, bot);
        }
    }

    /// <summary>Zone over the dock pill &amp; lifted icons where wave magnification activates.</summary>
    private RectangleF GetIconWaveZone()
    {
        if (_pillBounds.IsEmpty) return RectangleF.Empty;
        float baseSz = Math.Clamp(_cfg.IconSize, 28, 68);
        float pad = Math.Clamp(_cfg.Padding, 4, 20);
        float margin = Math.Clamp(_cfg.EdgeMargin, 0, 180);
        float pillCross = baseSz + pad * 2f;
        float extraCross = MathF.Max(38f, Math.Max(0, _cfg.ZoomSize - _cfg.IconSize) + Math.Max(0, _cfg.PopLiftPx) + 20f);

        return _cfg.Position switch
        {
            "Top"   => RectangleF.FromLTRB(_pillBounds.Left - 18f, margin - 6f, _pillBounds.Right + 18f, margin + pillCross + extraCross),
            "Left"  => RectangleF.FromLTRB(margin - 6f, _pillBounds.Top - 18f, margin + pillCross + extraCross, _pillBounds.Bottom + 18f),
            "Right" => RectangleF.FromLTRB(_surfW - margin - pillCross - extraCross, _pillBounds.Top - 18f, _surfW - margin + 6f, _pillBounds.Bottom + 18f),
            _       => RectangleF.FromLTRB(_pillBounds.Left - 18f, _surfH - margin - pillCross - extraCross, _pillBounds.Right + 18f, _surfH - margin + 6f)
        };
    }

    private void OnIdleTick(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        long nowTick = Environment.TickCount64;
        QueueBackgroundPoll(nowTick);

        Point cursorScreen = Cursor.Position;
        Point local = new(cursorScreen.X - _restBounds.Left, cursorScreen.Y - _restBounds.Top);
        _lastLocalCursor = local;
        bool inEdge = GetEdgeTriggerRect().Contains(cursorScreen);
        bool inKeepAlive = (_revealProgress > 0.15f || _wantVisible) && GetKeepAliveZone().Contains(local);
        bool overPreview = _previewPopup is { IsCursorInside: true };

        EvaluateAutoHide(nowTick, inEdge, inKeepAlive || _menuOpen || overPreview || _isDragging);

        if (_previewPopup is { Visible: true } && !inKeepAlive && !overPreview)
        {
            if (_previewHideTick == 0) _previewHideTick = nowTick;
            else if (nowTick - _previewHideTick >= 180)
            {
                _previewPopup.HidePreview();
                _previewHideTick = 0;
            }
        }
        else if (overPreview)
        {
            _previewHideTick = 0;
        }

        float targetReveal = _wantVisible ? 1f : 0f;
        bool needSlide = MathF.Abs(targetReveal - _revealProgress) > 0.002f;
        if (inKeepAlive || inEdge || needSlide)
            WakeAnimator();

        // Fast 28ms edge response when hidden so pop-in starts immediately with zero perceptible lag (~0.001% CPU)
        int nextIdleMs = (_revealProgress <= 0.002f && _cfg.HideMode != "Never") ? 28 : 140;
        if (_idleTimer.Interval != nextIdleMs)
            _idleTimer.Interval = nextIdleMs;
    }

    private void EvaluateAutoHide(long nowTick, bool inEdge, bool cursorInDock)
    {
        _cursorInDock = cursorInDock;
        if (_cfg.HideMode == "Never")
        {
            _wantVisible = true;
            return;
        }

        bool shouldAutoHide = _cfg.HideMode == "Always" || _overlappedByWindow;
        if (!shouldAutoHide || _cursorInDock)
        {
            _wantVisible = true;
            _edgeEnterTick = 0;
            _hoverLeaveTick = 0;
            return;
        }

        if (inEdge)
        {
            if (_edgeEnterTick == 0) _edgeEnterTick = nowTick;
            if (nowTick - _edgeEnterTick >= Math.Clamp(_cfg.DelayToShowMs, 0, 1000))
            {
                _wantVisible = true;
                _hoverLeaveTick = 0;
            }
        }
        else
        {
            _edgeEnterTick = 0;
            if (_wantVisible)
            {
                if (_hoverLeaveTick == 0) _hoverLeaveTick = nowTick;
                if (nowTick - _hoverLeaveTick >= Math.Clamp(_cfg.DelayToHideMs, 100, 4000))
                    _wantVisible = false;
            }
        }
    }

    private void StepVsyncFrame()
    {
        Interlocked.Exchange(ref _frameQueued, 0);
        if (IsDisposed || !IsHandleCreated) return;

        long nowTick = Environment.TickCount64;
        long nowTs = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((nowTs - _lastFrameTs) / (double)Stopwatch.Frequency), 0.001f, 0.035f);
        _lastFrameTs = nowTs;
        _lastFrameDt = dt;

        Point cursorScreen = Cursor.Position;
        Point local = new(cursorScreen.X - _restBounds.Left, cursorScreen.Y - _restBounds.Top);
        _lastLocalCursor = local;

        bool inEdge = GetEdgeTriggerRect().Contains(cursorScreen);
        bool inKeepAlive = (_revealProgress > 0.15f || _wantVisible) && GetKeepAliveZone().Contains(local);
        bool overIconsNow = _revealProgress > 0.45f && GetIconWaveZone().Contains(local);
        bool overPreview = _previewPopup is { IsCursorInside: true };
        if (overIconsNow && (local.X != _lastHoverMotionPt.X || local.Y != _lastHoverMotionPt.Y))
        {
            _lastHoverMotionPt = local;
            _lastHoverMotionTick = nowTick;
        }

        EvaluateAutoHide(nowTick, inEdge, inKeepAlive || _menuOpen || overPreview || _isDragging);

        // Smooth critically-damped spring for edge auto-hide slide (used directly without double cubic easing!)
        float targetReveal = _wantVisible ? 1f : 0f;
        float revealOmega = _wantVisible ? 20.0f : 15.5f;
        StepSpring(ref _revealProgress, ref _revealVel, targetReveal, revealOmega, dt);
        _revealProgress = Math.Clamp(_revealProgress, 0f, 1f);
        bool sliding = MathF.Abs(targetReveal - _revealProgress) > 0.0012f || MathF.Abs(_revealVel) > 0.003f;
        if (!sliding)
        {
            _revealProgress = targetReveal;
            _revealVel = 0f;
        }

        // Smooth critically-damped macOS continuous cosine wave magnification & bounce (paused during drag so drop slots never shift!)
        bool animating = UpdateIconPhysics(dt, local, overIconsNow && !_menuOpen && !_isDragging);
        bool waitingForPreview = _cfg.ShowTooltips && overIconsNow && !_menuOpen && !_previewShownForTarget && !string.IsNullOrEmpty(_previewTargetKey);
        bool recentCursorSweep = overIconsNow && (nowTick - _lastHoverMotionTick) < 180;
        bool activeAnim = animating || _tooltipAlpha > 0.005f;
        bool wasSliding = _wasSliding;
        _wasSliding = sliding;

        if (activeAnim)
        {
            _needSettledPass = true;
            RenderAndCommit(forceFull: false, animating: true);
        }
        else if (_needSettledPass)
        {
            // One final crisp pixel-snapped HighQualityBicubic pass once icon springs settle
            _needSettledPass = false;
            RenderAndCommit(forceFull: false, animating: false);
        }
        else if (sliding || wasSliding)
        {
            // Pure pop-in / pop-out slide: 0.02ms GPU-composited DWM slide (ZERO pixel redraws!)
            if (!_hasEdgeNeighbor && _fullSurfaceInitialized)
                CommitSlideTransformOnly();
            else
                RenderAndCommit(forceFull: false, animating: sliding);
        }
        else if (overIconsNow)
        {
            RenderAndCommit(forceFull: false, animating: false);
        }

        if (!activeAnim && !sliding && !waitingForPreview && !recentCursorSweep)
            _animWake.Reset();
    }

    /// <summary>Exact analytical critically-damped spring integration (unconditionally smooth at 60–240 Hz).</summary>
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

    private bool UpdateIconPhysics(float dt, Point localCursor, bool hovering)
    {
        float baseSz = Math.Clamp(_cfg.IconSize, 28, 68);
        float zoomSz = _cfg.EnableMagnification ? Math.Max(baseSz, Math.Clamp(_cfg.ZoomSize, 44, 108)) : baseSz;
        float maxLift = _cfg.EnableMagnification ? Math.Clamp(_cfg.PopLiftPx, 0, 32) : 0f;
        float waveRad = Math.Clamp(_cfg.WaveRadius, 1.2f, 4.0f);
        float spacing = Math.Clamp(_cfg.ItemSpacing, 2, 20);
        const float sepSpan = 14f;
        float playerSpan = IsVertical ? baseSz : Math.Clamp(baseSz * 4.4f, 185f, 232f);

        bool anyMoving = false;
        int newHovered = -1;
        float cursorAxis = IsVertical ? localCursor.Y : localCursor.X;

        if (hovering)
        {
            float bestDist = float.MaxValue;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.Kind == DockEntryKind.Separator) continue;
                if (it.LastHitRect.Contains(localCursor))
                {
                    float center = IsVertical
                        ? it.LastHitRect.Y + it.LastHitRect.Height * 0.5f
                        : it.LastHitRect.X + it.LastHitRect.Width * 0.5f;
                    float d = MathF.Abs(cursorAxis - center);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        newHovered = i;
                    }
                }
            }
        }

        // Compute stable resting slot centers (independent of current magnification) so our
        // continuous raised-cosine macOS wave glides smoothly across icons with ZERO boundary snapping
        // and ZERO magnification-feedback oscillation!
        int count = _items.Count;
        if (_restCenters.Length < count) _restCenters = new float[Math.Max(count, _restCenters.Length * 2)];
        float restTotal = 0f;
        for (int i = 0; i < count; i++)
        {
            if (i > 0) restTotal += spacing;
            var k = _items[i].Kind;
            restTotal += k == DockEntryKind.Separator ? sepSpan : (k == DockEntryKind.MediaPlayer ? playerSpan : baseSz);
        }
        float restPos = ((IsVertical ? _surfH : _surfW) - restTotal) * 0.5f;
        for (int i = 0; i < count; i++)
        {
            var k = _items[i].Kind;
            float sp = k == DockEntryKind.Separator ? sepSpan : (k == DockEntryKind.MediaPlayer ? playerSpan : baseSz);
            _restCenters[i] = restPos + sp * 0.5f;
            restPos += sp + spacing;
        }

        bool overMediaCard = newHovered >= 0 && _items[newHovered].Kind == DockEntryKind.MediaPlayer;
        bool wantWave = hovering && !overMediaCard;
        float targetHoverBlend = wantWave ? 1f : 0f;
        float blendRate = wantWave ? 22f : 16f;
        _smoothHoverBlend += (targetHoverBlend - _smoothHoverBlend) * (1f - MathF.Exp(-blendRate * dt));
        if (MathF.Abs(targetHoverBlend - _smoothHoverBlend) > 0.004f)
            anyMoving = true;
        else
            _smoothHoverBlend = targetHoverBlend;

        if (wantWave)
        {
            if (!_hasCursorAxis)
            {
                _smoothCursorAxis = cursorAxis;
                _hasCursorAxis = true;
            }
            else if (MathF.Abs(cursorAxis - _smoothCursorAxis) > 0.6f)
            {
                _smoothCursorAxis += (cursorAxis - _smoothCursorAxis) * (1f - MathF.Exp(-44f * dt));
                if (MathF.Abs(cursorAxis - _smoothCursorAxis) > 0.35f) anyMoving = true;
            }
        }
        else if (_smoothHoverBlend <= 0.005f)
        {
            _hasCursorAxis = false;
        }

        float slotPitch = baseSz + spacing;
        float waveRangePx = MathF.Max(slotPitch * 1.15f, waveRad * slotPitch * 1.05f);
        const float springOmega = 24f; // Silky critically-damped settle (fluid, responsive, zero overshoot)
        float glowSmooth = 1f - MathF.Exp(-24f * dt);

        for (int i = 0; i < count; i++)
        {
            var item = _items[i];
            if (item.Kind == DockEntryKind.Separator) continue;

            if (item.Kind == DockEntryKind.MediaPlayer)
            {
                item.CurrentSize = playerSpan;
                item.SizeVel = 0f;
                item.CurrentLift = 0f;
                item.LiftVel = 0f;
                float gT = (i == newHovered) ? 1f : 0f;
                item.HoverGlow += (gT - item.HoverGlow) * glowSmooth;
                if (MathF.Abs(gT - item.HoverGlow) > 0.008f) anyMoving = true;
                continue;
            }

            float wave = 0f;
            if (_smoothHoverBlend > 0.004f && _hasCursorAxis)
            {
                float normDist = MathF.Abs(_smoothCursorAxis - _restCenters[i]) / waveRangePx;
                if (normDist < 1f)
                    wave = 0.5f * (1f + MathF.Cos(MathF.PI * normDist)) * _smoothHoverBlend;
            }

            // Focused item gets subtle prominence when idle, pressed item squishes cleanly
            float focusBoost = (item.IsFocused && !wantWave) ? 2.5f : 0f;
            float pressScale = (i == _pressedIndex) ? 0.88f : 1.00f;
            float targetSz = (baseSz + (zoomSz - baseSz) * wave + focusBoost) * pressScale;
            float targetLift = maxLift * wave;
            float targetGlow = (i == newHovered) ? 1f : 0f;

            if (item.CurrentSize <= 1f) item.CurrentSize = baseSz;
            StepSpring(ref item.CurrentSize, ref item.SizeVel, targetSz, springOmega, dt);
            StepSpring(ref item.CurrentLift, ref item.LiftVel, targetLift, springOmega, dt);
            item.HoverGlow += (targetGlow - item.HoverGlow) * glowSmooth;

            if (MathF.Abs(targetSz - item.CurrentSize) > 0.05f || MathF.Abs(item.SizeVel) > 0.18f ||
                MathF.Abs(targetLift - item.CurrentLift) > 0.05f || MathF.Abs(item.LiftVel) > 0.18f ||
                MathF.Abs(targetGlow - item.HoverGlow) > 0.008f)
            {
                anyMoving = true;
            }
            else
            {
                item.CurrentSize = targetSz;
                item.SizeVel = 0f;
                item.CurrentLift = targetLift;
                item.LiftVel = 0f;
                item.HoverGlow = targetGlow;
            }

            if (item.BouncePhase > 0f)
            {
                item.BouncePhase = MathF.Max(0f, item.BouncePhase - dt * 1.65f);
                anyMoving = true;
            }

            // Smooth spring animation for the active-window notch/pill (0 -> 6px running -> 16px focused)
            float targetNotchW = item.IsRunning ? (item.IsFocused ? 16f : 6f) : 0f;
            float targetNotchA = item.IsRunning ? 1f : 0f;
            float targetFocusB = (item.IsRunning && item.IsFocused) ? 1f : 0f;
            StepSpring(ref item.NotchWidth, ref item.NotchWidthVel, targetNotchW, 22f, dt);
            item.NotchWidth = MathF.Max(0f, item.NotchWidth);
            float notchLerp = 1f - MathF.Exp(-18f * dt);
            item.NotchAlpha += (targetNotchA - item.NotchAlpha) * notchLerp;
            item.NotchFocusBlend += (targetFocusB - item.NotchFocusBlend) * notchLerp;

            if (MathF.Abs(targetNotchW - item.NotchWidth) > 0.08f || MathF.Abs(item.NotchWidthVel) > 0.15f ||
                MathF.Abs(targetNotchA - item.NotchAlpha) > 0.01f || MathF.Abs(targetFocusB - item.NotchFocusBlend) > 0.01f)
            {
                anyMoving = true;
            }
            else
            {
                item.NotchWidth = targetNotchW;
                item.NotchWidthVel = 0f;
                item.NotchAlpha = targetNotchA;
                item.NotchFocusBlend = targetFocusB;
            }
        }

        _hoveredIndex = newHovered;

        // Floating text tooltip for non-running items / Seelen Weg utility modules (player card already displays title)
        bool showTextTip = _cfg.ShowTooltips && hovering && !_menuOpen && newHovered >= 0 && newHovered < _items.Count &&
                           _items[newHovered].Kind != DockEntryKind.MediaPlayer &&
                           !(_items[newHovered].IsRunning && _items[newHovered].Windows.Count > 0);
        float tipTarget = showTextTip ? 1f : 0f;
        if (showTextTip)
            _tooltipText = _items[newHovered].DisplayName;
        _tooltipAlpha += (tipTarget - _tooltipAlpha) * (1f - MathF.Exp(-20f * dt));
        if (MathF.Abs(tipTarget - _tooltipAlpha) < 0.01f)
            _tooltipAlpha = tipTarget;
        else
            anyMoving = true;
        if (_tooltipAlpha <= 0.005f) _hasTooltipPos = false;

        // Live DWM window preview popup (dwell-gated + anchored to stable dock edge so it never spams SetWindowPos or jitters)
        long nowMs = Environment.TickCount64;
        bool overPreview = _previewPopup is { IsCursorInside: true };
        if (_cfg.ShowTooltips && hovering && !_menuOpen && newHovered >= 0 && newHovered < _items.Count)
        {
            var hovItem = _items[newHovered];
            if (hovItem.IsRunning && hovItem.Windows.Count > 0)
            {
                _previewHideTick = 0;
                if (!string.Equals(_previewTargetKey, hovItem.Key, StringComparison.Ordinal))
                {
                    _previewTargetKey = hovItem.Key;
                    _previewHoverStartTick = nowMs;
                    _previewShownForTarget = false;
                }

                int dwellMs = (_previewPopup is { Visible: true }) ? 45 : 150;
                if (!_previewShownForTarget && nowMs - _previewHoverStartTick >= dwellMs)
                {
                    _previewShownForTarget = true;
                    _previewPopup ??= new DockPreviewPopup(
                        onActivateWindow: hwnd => { DockWindowTracker.ActivateWindow(hwnd); _lastWindowPollTick = 0; },
                        onCloseWindow: hwnd => { DockWindowTracker.CloseWindow(hwnd); _lastWindowPollTick = 0; });

                    float zoomExtra = _cfg.EnableMagnification
                        ? MathF.Max(0f, Math.Clamp(_cfg.ZoomSize, 44, 108) - Math.Clamp(_cfg.IconSize, 28, 68)) + Math.Clamp(_cfg.PopLiftPx, 0, 32)
                        : 0f;
                    int ax = _restBounds.Left + (int)(hovItem.LastHitRect.X + hovItem.LastHitRect.Width * 0.5f);
                    int ay = _cfg.Position switch
                    {
                        "Top"   => _restBounds.Top + (int)(_pillBounds.Bottom + zoomExtra + 6f),
                        "Left"  => _restBounds.Top + (int)(hovItem.LastHitRect.Y + hovItem.LastHitRect.Height * 0.5f),
                        "Right" => _restBounds.Top + (int)(hovItem.LastHitRect.Y + hovItem.LastHitRect.Height * 0.5f),
                        _       => _restBounds.Top + (int)(_pillBounds.Top - zoomExtra - 6f)
                    };
                    if (_cfg.Position == "Left") ax = _restBounds.Left + (int)(_pillBounds.Right + zoomExtra + 6f);
                    else if (_cfg.Position == "Right") ax = _restBounds.Left + (int)(_pillBounds.Left - zoomExtra - 6f);

                    _previewPopup.ShowForItem(hovItem, new Point(ax, ay), _cfg);
                }
            }
            else if (!overPreview)
            {
                _previewTargetKey = "";
                _previewShownForTarget = false;
                _previewPopup?.HidePreview();
            }
        }
        else if (!overPreview && _previewPopup is { Visible: true })
        {
            _previewTargetKey = "";
            _previewShownForTarget = false;
            if (_previewHideTick == 0) _previewHideTick = nowMs;
            else if (nowMs - _previewHideTick >= 180)
            {
                _previewPopup.HidePreview();
                _previewHideTick = 0;
            }
        }
        else if (!hovering)
        {
            _previewTargetKey = "";
            _previewShownForTarget = false;
        }

        return anyMoving;
    }

    private (int DstX, int DstY, byte Alpha) ComputeGpuSlideTransform()
    {
        if (_hasEdgeNeighbor)
            return (_restBounds.Left, _restBounds.Top, 255);

        float baseSz = Math.Clamp(_cfg.IconSize, 28, 68);
        float pad = Math.Clamp(_cfg.Padding, 4, 20);
        float margin = Math.Clamp(_cfg.EdgeMargin, 0, 180);
        float maxSlide = baseSz + pad * 2f + margin + 12f;
        float offset = (1f - _revealProgress) * maxSlide;
        int dx = 0, dy = 0;
        switch (_cfg.Position)
        {
            case "Top":   dy = -(int)MathF.Round(offset); break;
            case "Left":  dx = -(int)MathF.Round(offset); break;
            case "Right": dx =  (int)MathF.Round(offset); break;
            default:      dy =  (int)MathF.Round(offset); break;
        }
        // Smooth opacity ramp (0 when fully hidden so layered window is 100% click-through!)
        byte alpha = _revealProgress <= 0.002f
            ? (byte)0
            : (byte)Math.Clamp((int)MathF.Round(MathF.Min(1f, _revealProgress * 1.45f) * 255f), 0, 255);
        return (_restBounds.Left + dx, _restBounds.Top + dy, alpha);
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

    private void RenderAndCommit(bool forceFull, bool animating = false)
    {
        if (_surfaceGfx == null || _pBits == IntPtr.Zero) return;

        if (!forceFull && !animating)
        {
            int mediaBtn = _mediaPrevRect.Contains(_lastLocalCursor) ? 1
                : (_mediaPlayRect.Contains(_lastLocalCursor) ? 2
                : (_mediaNextRect.Contains(_lastLocalCursor) ? 3 : 0));
            var sb = new StringBuilder(128);
            if (_hasEdgeNeighbor) sb.Append((int)(_revealProgress * 100)).Append('|');
            sb.Append(_hoveredIndex).Append('|').Append(mediaBtn).Append('|');
            foreach (var it in _items)
                sb.Append(it.Key).Append(':').Append(it.IsRunning ? '1' : '0').Append(it.IsFocused ? 'F' : 'n').Append(it.WindowCount).Append(',');
            string key = sb.ToString();
            if (key == _lastIdleRenderKey)
            {
                if (!_hasEdgeNeighbor && _fullSurfaceInitialized) CommitSlideTransformOnly();
                return;
            }
            _lastIdleRenderKey = key;
        }
        else
        {
            _lastIdleRenderKey = "";
        }

        // Compute tight dirty region so VSync frames only clear & upload the dock pill area
        Rectangle fullRect = new(0, 0, _surfW, _surfH);
        Rectangle currDirty = ComputeCurrentDrawBounds();
        Rectangle dirty = (!_fullSurfaceInitialized || forceFull || _prevDirtyRect.IsEmpty)
            ? fullRect
            : Rectangle.Intersect(fullRect, Rectangle.Union(_prevDirtyRect, currDirty));

        if (dirty.Width <= 0 || dirty.Height <= 0)
            dirty = fullRect;

        ClearSurfaceRect(dirty);

        bool shouldDrawPixels = _items.Count > 0 && (!_hasEdgeNeighbor || _revealProgress > 0.004f);
        if (shouldDrawPixels)
        {
            _surfaceGfx.SetClip(dirty);
            DrawDock(_surfaceGfx, fastFrame: animating);
            _surfaceGfx.ResetClip();
        }

        _prevDirtyRect = currDirty;

        var (dstX, dstY, srcAlpha) = ComputeGpuSlideTransform();
        _lastCommitX = dstX;
        _lastCommitY = dstY;
        _lastCommitAlpha = srcAlpha;

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        var ptDst = new Win32.POINT { X = dstX, Y = dstY };
        var size = new Win32.SIZE { CX = _surfW, CY = _surfH };
        var ptSrc = new Win32.POINT { X = 0, Y = 0 };
        var blend = new Win32.BLENDFUNCTION
        {
            BlendOp = Win32.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = srcAlpha,
            AlphaFormat = Win32.AC_SRC_ALPHA
        };

        if (!_fullSurfaceInitialized || forceFull || dirty == fullRect)
        {
            Win32.UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref size, _hdcMem, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
            _fullSurfaceInitialized = true;
        }
        else
        {
            var rcDirty = new Win32.RECT { Left = dirty.Left, Top = dirty.Top, Right = dirty.Right, Bottom = dirty.Bottom };
            var info = new Win32.UPDATELAYEREDWINDOWINFO
            {
                cbSize = (uint)Marshal.SizeOf<Win32.UPDATELAYEREDWINDOWINFO>(),
                hdcDst = hdcScreen,
                pptDst = &ptDst,
                psize = &size,
                hdcSrc = _hdcMem,
                pptSrc = &ptSrc,
                crKey = 0,
                pblend = &blend,
                dwFlags = Win32.ULW_ALPHA,
                prcDirty = &rcDirty
            };
            if (!Win32.UpdateLayeredWindowIndirect(Handle, ref info))
                Win32.UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref size, _hdcMem, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
        }
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);
    }

    private Rectangle ComputeCurrentDrawBounds()
    {
        if (_cfg.DockMode == "Full Width")
            return new Rectangle(0, 0, _surfW, _surfH);

        float spacing = Math.Clamp(_cfg.ItemSpacing, 2, 20);
        float pad = Math.Clamp(_cfg.Padding, 4, 20);
        float span = 0f;
        for (int i = 0; i < _items.Count; i++)
        {
            if (i > 0) span += spacing;
            span += _items[i].Kind == DockEntryKind.Separator ? 14f : MathF.Max(28f, _items[i].CurrentSize);
        }
        float pillSpan = span + pad * 2.6f + 160f; // generous margin so magnified icons never clip or ghost

        if (!IsVertical)
        {
            int x = Math.Max(0, (int)((_surfW - pillSpan) * 0.5f));
            int w = Math.Min(_surfW - x, (int)MathF.Ceiling(pillSpan));
            return new Rectangle(x, 0, Math.Max(1, w), _surfH);
        }
        else
        {
            int y = Math.Max(0, (int)((_surfH - pillSpan) * 0.5f));
            int h = Math.Min(_surfH - y, (int)MathF.Ceiling(pillSpan));
            return new Rectangle(0, y, _surfW, Math.Max(1, h));
        }
    }

    private void ClearSurfaceRect(Rectangle r)
    {
        if (r.Left == 0 && r.Top == 0 && r.Width == _surfW && r.Height == _surfH)
        {
            new Span<byte>((void*)_pBits, _surfW * _surfH * 4).Clear();
            return;
        }
        int stride = _surfW * 4;
        int rowBytes = r.Width * 4;
        byte* basePtr = (byte*)_pBits + r.Top * stride + r.Left * 4;
        for (int row = 0; row < r.Height; row++)
            new Span<byte>(basePtr + row * stride, rowBytes).Clear();
    }

    private void DrawDock(Graphics g, bool fastFrame = false)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = fastFrame ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
        // Keep PixelOffsetMode and CompositingQuality identical on animating and settled frames!
        // Switching CompositingQuality to HighQuality enables GDI+ gamma-2.2 alpha blending, which makes
        // semi-transparent borders, separators, and icon highlights suddenly flash ~2x brighter when settling.
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        float baseSz = Math.Clamp(_cfg.IconSize, 28, 68);
        float spacing = Math.Clamp(_cfg.ItemSpacing, 2, 20);
        float pad = Math.Clamp(_cfg.Padding, 4, 20);
        float margin = Math.Clamp(_cfg.EdgeMargin, 0, 180);
        float sepSpan = 14f;

        float contentSpan = 0f;
        for (int i = 0; i < _items.Count; i++)
        {
            if (i > 0) contentSpan += spacing;
            contentSpan += _items[i].Kind == DockEntryKind.Separator ? sepSpan : _items[i].CurrentSize;
        }

        // When GPU slide mode is active (!_hasEdgeNeighbor), always draw at resting full-visibility coords
        // so DWM translates & fades the layered surface in 0.02ms with zero CPU redraws!
        float easedReveal = _hasEdgeNeighbor ? _revealProgress : 1f;
        float pillCross = baseSz + pad * 2f; // Fixed dock bar thickness; magnified icons overflow cleanly upward
        float slideDist = _hasEdgeNeighbor ? ((1f - easedReveal) * (pillCross + margin + 18f)) : 0f;

        float Snap(float v) => fastFrame ? v : MathF.Round(v);

        bool fullWidth = _cfg.DockMode == "Full Width";
        float pillW, pillH, pillX, pillY;

        if (!IsVertical)
        {
            pillW = fullWidth ? MathF.Max(220f, _surfW - margin * 2f) : Snap(MathF.Min(_surfW - 16f, contentSpan + pad * 2.2f));
            pillH = pillCross;
            pillX = Snap((_surfW - pillW) * 0.5f);
            pillY = Snap(_cfg.Position == "Top"
                ? (margin - slideDist)
                : (_surfH - margin - pillH + slideDist));
        }
        else
        {
            pillW = pillCross;
            pillH = fullWidth ? MathF.Max(220f, _surfH - margin * 2f) : Snap(MathF.Min(_surfH - 16f, contentSpan + pad * 2.2f));
            pillY = Snap((_surfH - pillH) * 0.5f);
            pillX = Snap(_cfg.Position == "Left"
                ? (margin - slideDist)
                : (_surfW - margin - pillW + slideDist));
        }

        _pillBounds = new RectangleF(pillX, pillY, pillW, pillH);
        float rad = fullWidth ? Math.Clamp(_cfg.CornerRadius, 0, 16) : MathF.Min(Math.Clamp(_cfg.CornerRadius, 0, 36), MathF.Min(pillW, pillH) * 0.5f);

        int bgOp = Math.Clamp(_cfg.BgOpacity, 0, 250);
        // 1. Lightweight 2-pass soft shadow + clean 2-color gradient pill body (only when Background Opacity > 0)
        int bgAlpha = (int)(bgOp * easedReveal);
        Color bgCol1 = WonderTheme.FromHex(_cfg.BgColor, bgAlpha);
        string hex2 = string.IsNullOrWhiteSpace(_cfg.BgColor2) ? _cfg.BgColor : _cfg.BgColor2;
        Color bgCol2 = WonderTheme.FromHex(hex2, bgAlpha);
        Color bdCol = WonderTheme.FromHex(_cfg.BorderColor, (int)(Math.Clamp(_cfg.BorderOpacity, 0, 255) * easedReveal));
        Color accentCol = WonderTheme.FromHex(_cfg.AccentColor, 255);
        Color indCol = WonderTheme.FromHex(_cfg.IndicatorColor, 255);

        if (bgOp > 2)
        {
            float bgFactor = bgOp / 255f;
            for (int s = 2; s >= 1; s--)
            {
                float sp = s * 3.6f;
                int sa = Math.Clamp((int)(22 * easedReveal * bgFactor * (1f - s / 3.2f)), 0, 26);
                if (sa <= 0) continue;
                var sr = new RectangleF(pillX - sp * 0.6f, pillY - sp * 0.25f + 2.5f, pillW + sp * 1.2f, pillH + sp * 0.85f);
                using var spath = WonderTheme.RoundRect(sr, rad + sp * 0.35f);
                using var sbr = new SolidBrush(Color.FromArgb(sa, 0, 0, 0));
                g.FillPath(sbr, spath);
            }

            using (var pillPath = WonderTheme.RoundRect(_pillBounds, rad))
            {
                if (bgCol1.ToArgb() == bgCol2.ToArgb())
                {
                    using var fillBr = new SolidBrush(bgCol1);
                    g.FillPath(fillBr, pillPath);
                }
                else
                {
                    using var gradBr = new LinearGradientBrush(_pillBounds, bgCol1, bgCol2, _cfg.BgGradientAngle);
                    g.FillPath(gradBr, pillPath);
                }

                if (bdCol.A > 2)
                {
                    using var bdPen = new Pen(bdCol, 1f);
                    g.DrawPath(bdPen, pillPath);
                }
            }
        }

        // 3. Layout & Draw Dock Items (true sub-pixel floats during VSync motion, pixel-snapped when settled!)
        float cursor = IsVertical ? (pillY + (pillH - contentSpan) * 0.5f) : (pillX + (pillW - contentSpan) * 0.5f);
        var iconAttr = GetIconAttributes();

        float targetTipX = _tooltipX;
        float targetTipY = _tooltipY;

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.Kind == DockEntryKind.Separator)
            {
                using var sepPen = new Pen(Color.FromArgb((int)(42 * easedReveal), 255, 255, 255), 1f);
                if (!IsVertical)
                {
                    float sx = Snap(cursor + sepSpan * 0.5f);
                    g.DrawLine(sepPen, sx, pillY + pad + 6f, sx, pillY + pillH - pad - 6f);
                }
                else
                {
                    float sy = Snap(cursor + sepSpan * 0.5f);
                    g.DrawLine(sepPen, pillX + pad + 6f, sy, pillX + pillW - pad - 6f, sy);
                }
                cursor += sepSpan + spacing;
                continue;
            }

            float sz = Snap(item.CurrentSize);
            if (item.Kind == DockEntryKind.MediaPlayer)
            {
                float cardW = IsVertical ? baseSz : sz;
                float cardH = baseSz + 4f;
                float cardX = !IsVertical ? Snap(cursor) : Snap(pillX + (pillW - cardW) * 0.5f);
                float cardY = !IsVertical ? Snap(pillY + (pillH - cardH) * 0.5f) : Snap(cursor);
                var cardR = new RectangleF(cardX, cardY, cardW, cardH);
                item.LastHitRect = cardR;
                DrawMediaPlayerPill(g, cardR, accentCol, easedReveal);
                cursor += item.CurrentSize + spacing;
                continue;
            }

            float bounceOffset = 0f;
            if (item.BouncePhase > 0f && _cfg.EnableLaunchBounce)
            {
                float progress = 1f - item.BouncePhase;
                bounceOffset = MathF.Abs(MathF.Sin(progress * MathF.PI * 2f)) * (1f - progress * 0.55f) * 16f;
            }
            float totalLift = Snap(item.CurrentLift + bounceOffset);

            float ix, iy;
            if (!IsVertical)
            {
                ix = Snap(cursor);
                float baselineY = _cfg.Position == "Top"
                    ? (pillY + pad)
                    : (pillY + pillH - pad - sz);
                iy = Snap(_cfg.Position == "Top" ? (baselineY + totalLift) : (baselineY - totalLift));
            }
            else
            {
                iy = Snap(cursor);
                float baselineX = _cfg.Position == "Left"
                    ? (pillX + pad)
                    : (pillX + pillW - pad - sz);
                ix = Snap(_cfg.Position == "Left" ? (baselineX + totalLift) : (baselineX - totalLift));
            }

            var tileRect = new RectangleF(ix, iy, sz, sz);
            // Hit rect covers full slot width + generous vertical reach from dock edge to lifted icon top
            item.LastHitRect = !IsVertical
                ? new RectangleF(ix - spacing * 0.5f, MathF.Min(iy - 6f, pillY), sz + spacing, MathF.Max(pillY + pillH, iy + sz) - MathF.Min(iy - 6f, pillY))
                : new RectangleF(MathF.Min(ix - 6f, pillX), iy - spacing * 0.5f, MathF.Max(pillX + pillW, ix + sz) - MathF.Min(ix - 6f, pillX), sz + spacing);

            // Highlight lifts & zooms seamlessly with the icon (matching Dock Corner Radius).
            bool isStartOpenHere = _startMenu != null && !_startMenu.IsDisposed && item.Kind == DockEntryKind.StartButton;
            bool isActiveTile = item.IsFocused || isStartOpenHere;
            if (isActiveTile || item.HoverGlow > 0.03f)
            {
                float tileRad = MathF.Min(Math.Clamp(_cfg.CornerRadius, 0, 36), sz * 0.5f);
                using var gp = WonderTheme.RoundRect(tileRect, tileRad);

                if (bgOp > 2 && item.HoverGlow > 0.03f)
                {
                    Color dockMid = Blend(bgCol1, bgCol2, 0.5f);
                    Color liftSurface = Blend(dockMid, Color.White, 0.09f);
                    int liftA = Math.Clamp((int)(Math.Max(bgAlpha, 215) * item.HoverGlow * easedReveal), 0, 236);
                    using var liftBr = new SolidBrush(Color.FromArgb(liftA, liftSurface));
                    g.FillPath(liftBr, gp);
                }
                else
                {
                    int fillA = Math.Clamp((int)((isActiveTile ? 18f : 0f) + item.HoverGlow * 24f), 0, 38);
                    using var gbr = new SolidBrush(Color.FromArgb(fillA, 255, 255, 255));
                    g.FillPath(gbr, gp);
                }

                int rimA = Math.Clamp((int)((isActiveTile ? 22f : 0f) + item.HoverGlow * 34f), 0, 48);
                if (rimA > 4)
                {
                    using var rpen = new Pen(Color.FromArgb(rimA, 255, 255, 255), 1f);
                    g.DrawPath(rpen, gp);
                }
            }

            // Tight uniform inner inset (6%) so all icons feel large & consistent
            float inset = sz * 0.06f;
            var iconRect = new RectangleF(ix + inset, iy + inset, MathF.Max(1f, sz - inset * 2f), MathF.Max(1f, sz - inset * 2f));

            if (item.Kind is DockEntryKind.StartButton or DockEntryKind.SearchButton or DockEntryKind.TaskViewButton
                or DockEntryKind.MediaPrev or DockEntryKind.MediaPlayPause or DockEntryKind.MediaNext
                or DockEntryKind.RecycleBin or DockEntryKind.ShowDesktop)
            {
                // Blit pre-rendered 128x128 PArgb vector sprite (10x faster than recreating paths/gradients per frame!)
                var sprite = GetOrCreateGlyphSprite(item.Kind, item.Kind == DockEntryKind.RecycleBin && _recycleBinCount > 0);
                g.DrawImage(sprite, tileRect);
            }
            else
            {
                var bmp = _tracker.GetOrExtractIcon($"{item.Key}|{item.IconPath}", item.IconPath, item.PrimaryHwnd, item.DisplayName);
                if (iconAttr == null)
                {
                    // Fast SIMD Format32bppPArgb -> Format32bppPArgb sub-pixel blit (3x faster than ImageAttributes!)
                    g.DrawImage(bmp, iconRect);
                }
                else
                {
                    _blitPts[0] = new PointF(iconRect.Left, iconRect.Top);
                    _blitPts[1] = new PointF(iconRect.Right, iconRect.Top);
                    _blitPts[2] = new PointF(iconRect.Left, iconRect.Bottom);
                    g.DrawImage(bmp, _blitPts, new RectangleF(0, 0, bmp.Width, bmp.Height), GraphicsUnit.Pixel, iconAttr);
                }
            }

            // Animated bottom-edge running/focused indicator notch (expands 0 -> 6px running -> 16px focused)
            if (_cfg.ShowRunningDots && item.NotchAlpha > 0.02f && item.NotchWidth > 0.6f)
            {
                float dotW = item.NotchWidth;
                float dotH = 3f * MathF.Min(1f, item.NotchAlpha * 1.4f);
                Color baseCol = Blend(indCol, accentCol, item.NotchFocusBlend);
                int dotA = Math.Clamp((int)MathF.Round((185f + 70f * item.NotchFocusBlend) * item.NotchAlpha * easedReveal), 0, 255);
                Color dotCol = Color.FromArgb(dotA, baseCol);

                RectangleF dotR;
                if (!IsVertical)
                {
                    float dx = ix + (sz - dotW) * 0.5f;
                    float dy = _cfg.Position == "Top" ? (pillY + 2.5f) : (pillY + pillH - 2.5f - dotH);
                    dotR = new RectangleF(dx, dy, dotW, dotH);
                }
                else
                {
                    float dy = iy + (sz - dotW) * 0.5f;
                    float dx = _cfg.Position == "Left" ? (pillX + 2.5f) : (pillX + pillW - 2.5f - dotH);
                    dotR = new RectangleF(dx, dy, dotH, dotW);
                }
                using var dp = WonderTheme.RoundRect(dotR, MathF.Min(1.5f, dotH * 0.5f));
                using var dbr = new SolidBrush(dotCol);
                g.FillPath(dbr, dp);
            }

            // Instance counter badge (multi-window apps + non-empty Recycle Bin)
            if (_cfg.ShowInstanceCounter && (item.WindowCount > 1 || (item.Kind == DockEntryKind.RecycleBin && _recycleBinCount > 0)))
            {
                long countVal = item.Kind == DockEntryKind.RecycleBin ? _recycleBinCount : item.WindowCount;
                string cntText = countVal > 9 ? "9+" : countVal.ToString();
                float bSz = 16f;
                var bRect = new RectangleF(tileRect.Right - bSz + 1f, tileRect.Top - 1f, bSz, bSz);
                using var bp = WonderTheme.RoundRect(bRect, bSz * 0.5f);
                using var bBg = new SolidBrush(Color.FromArgb(238, 12, 18, 14));
                using var bBd = new Pen(accentCol, 1f);
                using var bTxt = new SolidBrush(Color.White);
                g.FillPath(bBg, bp);
                g.DrawPath(bBd, bp);
                g.DrawString(cntText, _badgeFont, bTxt, bRect, _centerFmt);
            }

            if (i == _hoveredIndex)
            {
                targetTipX = ix + sz * 0.5f;
                targetTipY = _cfg.Position == "Top" ? (tileRect.Bottom + 10f) : (tileRect.Top - 10f);
            }

            cursor += item.CurrentSize + spacing;
        }

        // Smoothly glide floating tooltip horizontally between icons using true frame dt
        if (_hoveredIndex >= 0)
        {
            if (!_hasTooltipPos)
            {
                _tooltipX = targetTipX;
                _tooltipY = targetTipY;
                _tooltipXVel = 0f;
                _hasTooltipPos = true;
            }
            else
            {
                StepSpring(ref _tooltipX, ref _tooltipXVel, targetTipX, 24f, _lastFrameDt);
                _tooltipY += (targetTipY - _tooltipY) * (1f - MathF.Exp(-24f * _lastFrameDt));
            }
        }

        // 4. Floating Hover Tooltip Pill (suppressed while dragging)
        if (!_isDragging && _cfg.ShowTooltips && _tooltipAlpha > 0.015f && !string.IsNullOrWhiteSpace(_tooltipText))
            DrawFloatingTooltip(g, _tooltipText, _tooltipX, _tooltipY, _tooltipAlpha, accentCol);

        // 5. Live Drag-and-Reorder Drop Bar + Floating Ghost Badge
        if (_isDragging && _dragItem != null)
        {
            if (_dragDropBarPos >= 0f)
            {
                RectangleF barR = !IsVertical
                    ? new RectangleF(_dragDropBarPos - 1.5f, _pillBounds.Y + 6f, 3f, MathF.Max(14f, _pillBounds.Height - 12f))
                    : new RectangleF(_pillBounds.X + 6f, _dragDropBarPos - 1.5f, MathF.Max(14f, _pillBounds.Width - 12f), 3f);
                using var bp = WonderTheme.RoundRect(barR, 1.5f);
                using var bbr = new SolidBrush(accentCol);
                g.FillPath(bbr, bp);
            }

            float gSz = MathF.Min(48f, baseSz + 4f);
            var ghostR = new RectangleF(_dragCurrPt.X - gSz * 0.5f, _dragCurrPt.Y - gSz * 0.5f, gSz, gSz);
            using (var gp = WonderTheme.RoundRect(ghostR, MathF.Min(10f, rad)))
            {
                using var gbg = new SolidBrush(Color.FromArgb(220, 19, 21, 19));
                using var gbd = new Pen(accentCol, 1.4f);
                g.FillPath(gbg, gp);
                g.DrawPath(gbd, gp);
            }
            if (_dragItem.Kind is DockEntryKind.PinnedApp or DockEntryKind.RunningApp)
            {
                var gBmp = _tracker.GetOrExtractIcon(_dragItem.Key, _dragItem.IconPath, _dragItem.PrimaryHwnd, _dragItem.DisplayName);
                var gIco = RectangleF.Inflate(ghostR, -6f, -6f);
                g.DrawImage(gBmp, gIco);
            }
            else
            {
                string shortLbl = _dragItem.DisplayName.Length > 10 ? _dragItem.DisplayName[..10] : _dragItem.DisplayName;
                using var tb = new SolidBrush(Color.FromArgb(245, 242, 244, 240));
                g.DrawString(shortLbl, _badgeFont, tb, ghostR, _centerFmt);
            }
        }
    }

    private void DrawMediaPlayerPill(Graphics g, RectangleF r, Color accent, float ease)
    {
        float rad = MathF.Min(Math.Clamp(_cfg.CornerRadius, 4, 24), r.Height * 0.5f);
        using var cardPath = WonderTheme.RoundRect(r, rad);

        // 1. Base dark surface + soft ambient blurred album art backdrop (matches Seelen UI Weg Media Player)
        using (var baseBr = new SolidBrush(Color.FromArgb((int)(228 * ease), 20, 22, 20)))
            g.FillPath(baseBr, cardPath);

        float artW = MathF.Min(r.Height * 1.15f, r.Width * 0.34f);
        var artR = new RectangleF(r.X, r.Y, artW, r.Height);
        var infoR = new RectangleF(r.X + artW, r.Y, r.Width - artW, r.Height);

        var clipState = g.Save();
        g.SetClip(cardPath, CombineMode.Intersect);
        if (_mediaBackdropBmp != null)
        {
            g.DrawImage(_mediaBackdropBmp, infoR);
            using var scrim = new SolidBrush(Color.FromArgb((int)(85 * ease), 14, 16, 15));
            g.FillRectangle(scrim, infoR);
        }

        if (_mediaCoverBmp != null)
        {
            g.DrawImage(_mediaCoverBmp, artR);
        }
        else
        {
            using var artBg = new SolidBrush(Color.FromArgb((int)(200 * ease), 30, 34, 32));
            g.FillRectangle(artBg, artR);
            using var noteBr = new SolidBrush(Color.FromArgb((int)(180 * ease), accent));
            g.DrawString("♫", _playerTitleFont, noteBr, artR, _centerFmt);
        }
        g.Restore(clipState);

        using (var bd = new Pen(Color.FromArgb((int)(42 * ease), 255, 255, 255), 1f))
            g.DrawPath(bd, cardPath);

        if (IsVertical)
        {
            _mediaPrevRect = RectangleF.Empty;
            _mediaPlayRect = r;
            _mediaNextRect = RectangleF.Empty;
            return;
        }

        string title = _media.HasSession && !string.IsNullOrWhiteSpace(_media.Title) ? _media.Title : "No Media";
        var titleR = new RectangleF(infoR.X + 8f, infoR.Y + 3f, infoR.Width - 14f, infoR.Height * 0.48f);
        using (var tb = new SolidBrush(Color.FromArgb((int)(250 * ease), 248, 250, 248)))
            g.DrawString(title, _playerTitleFont, tb, titleR, _leftEllipFmt);

        float btnY = infoR.Y + infoR.Height * 0.50f;
        float btnH = infoR.Height * 0.46f;
        float btnW = 24f;
        float gap = 10f;
        float totalCtrlW = btnW * 3f + gap * 2f;
        float startX = infoR.X + (infoR.Width - totalCtrlW) * 0.5f;

        _mediaPrevRect = new RectangleF(startX, btnY, btnW, btnH);
        _mediaPlayRect = new RectangleF(startX + btnW + gap, btnY, btnW, btnH);
        _mediaNextRect = new RectangleF(startX + (btnW + gap) * 2f, btnY, btnW, btnH);

        DrawPlayerCtrlGlyph(g, _mediaPrevRect, "prev", _mediaPrevRect.Contains(_lastLocalCursor), accent, ease);
        DrawPlayerCtrlGlyph(g, _mediaPlayRect, _media.IsPlaying ? "pause" : "play", _mediaPlayRect.Contains(_lastLocalCursor), accent, ease);
        DrawPlayerCtrlGlyph(g, _mediaNextRect, "next", _mediaNextRect.Contains(_lastLocalCursor), accent, ease);
    }

    private static void DrawPlayerCtrlGlyph(Graphics g, RectangleF r, string kind, bool hovered, Color accent, float ease)
    {
        if (hovered)
        {
            using var hp = WonderTheme.RoundRect(r, 4f);
            using var hb = new SolidBrush(Color.FromArgb((int)(42 * ease), 255, 255, 255));
            g.FillPath(hb, hp);
        }
        Color col = hovered ? Color.FromArgb((int)(255 * ease), 255, 255, 255) : Color.FromArgb((int)(210 * ease), 232, 236, 232);
        using var br = new SolidBrush(col);
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        float s = 5.2f;

        if (kind == "play")
        {
            g.FillPolygon(br, [new PointF(cx - s * 0.65f, cy - s), new PointF(cx + s * 0.95f, cy), new PointF(cx - s * 0.65f, cy + s)]);
        }
        else if (kind == "pause")
        {
            g.FillRectangle(br, cx - s * 0.72f, cy - s * 0.9f, 2.6f, s * 1.8f);
            g.FillRectangle(br, cx + s * 0.22f, cy - s * 0.9f, 2.6f, s * 1.8f);
        }
        else if (kind == "prev")
        {
            g.FillRectangle(br, cx - s * 0.95f, cy - s * 0.8f, 1.8f, s * 1.6f);
            g.FillPolygon(br, [new PointF(cx + s * 0.85f, cy - s * 0.8f), new PointF(cx - s * 0.45f, cy), new PointF(cx + s * 0.85f, cy + s * 0.8f)]);
        }
        else
        {
            g.FillPolygon(br, [new PointF(cx - s * 0.85f, cy - s * 0.8f), new PointF(cx + s * 0.45f, cy), new PointF(cx - s * 0.85f, cy + s * 0.8f)]);
            g.FillRectangle(br, cx + s * 0.62f, cy - s * 0.8f, 1.8f, s * 1.6f);
        }
    }

    private static Color ScaleBrightness(Color c, float bright) => Color.FromArgb(c.A,
        Math.Clamp((int)MathF.Round(c.R * bright), 0, 255),
        Math.Clamp((int)MathF.Round(c.G * bright), 0, 255),
        Math.Clamp((int)MathF.Round(c.B * bright), 0, 255));

    private Color GetGlyphColor(Color baseCol, Color accent, float hover)
    {
        float bright = Math.Clamp(_cfg.IconBrightness, 60, 130) / 100f;
        Color col = _cfg.IconFilter == "Accent Tint"
            ? Blend(accent, Color.White, hover * 0.16f)
            : Blend(baseCol, Color.White, hover);
        return ScaleBrightness(col, bright);
    }

    private void DrawStartButtonIcon(Graphics g, RectangleF r, Color accent, float hover)
    {
        // Iconic Windows 11 4-pane square logo — honors IconFilter (Normal / Monochrome / Accent Tint) & IconBrightness!
        var padR = RectangleF.Inflate(r, -r.Width * 0.15f, -r.Height * 0.15f);
        float gap = MathF.Max(1.8f, padR.Width * 0.065f);
        float tile = (padR.Width - gap) * 0.5f;
        float bright = Math.Clamp(_cfg.IconBrightness, 60, 130) / 100f;

        Color topLeft, bottomRight;
        if (_cfg.IconFilter == "Monochrome")
        {
            topLeft = ScaleBrightness(Color.FromArgb(255, 234, 236, 232), bright);
            bottomRight = ScaleBrightness(Color.FromArgb(255, 174, 180, 174), bright);
        }
        else if (_cfg.IconFilter == "Accent Tint")
        {
            topLeft = ScaleBrightness(Blend(accent, Color.White, 0.12f), bright);
            bottomRight = ScaleBrightness(Blend(accent, Color.Black, 0.22f), bright);
        }
        else
        {
            topLeft = ScaleBrightness(Blend(Color.FromArgb(255, 80, 230, 255), Color.White, hover * 0.12f), bright);
            bottomRight = ScaleBrightness(Blend(Color.FromArgb(255, 0, 120, 212), Color.FromArgb(255, 40, 168, 234), hover * 0.18f), bright);
        }

        using var br = new LinearGradientBrush(padR, topLeft, bottomRight, 45f);
        for (int row = 0; row < 2; row++)
        {
            for (int col = 0; col < 2; col++)
            {
                var tr = new RectangleF(padR.X + col * (tile + gap), padR.Y + row * (tile + gap), tile, tile);
                using var tp = WonderTheme.RoundRect(tr, 1.4f);
                g.FillPath(br, tp);
            }
        }
    }

    private void DrawSearchIcon(Graphics g, RectangleF r, Color accent, float hover)
    {
        Color col = GetGlyphColor(Color.FromArgb(255, 214, 218, 212), accent, hover);
        float cx = r.X + r.Width * 0.45f;
        float cy = r.Y + r.Height * 0.45f;
        float rad = r.Width * 0.22f;
        using var pen = new Pen(col, MathF.Max(1.8f, r.Width * 0.055f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawEllipse(pen, cx - rad, cy - rad, rad * 2f, rad * 2f);
        float hOff = rad * 0.72f;
        g.DrawLine(pen, cx + hOff, cy + hOff, r.X + r.Width * 0.78f, r.Y + r.Height * 0.78f);
    }

    private void DrawTaskViewIcon(Graphics g, RectangleF r, Color accent, float hover)
    {
        Color fg = GetGlyphColor(Color.FromArgb(255, 214, 218, 212), accent, hover);
        Color bg = Color.FromArgb(140, fg);
        float pad = r.Width * 0.20f;
        float w = r.Width * 0.42f;
        float h = r.Height * 0.34f;
        using var backPen = new Pen(bg, MathF.Max(1.6f, r.Width * 0.045f));
        using var frontPen = new Pen(fg, MathF.Max(1.7f, r.Width * 0.05f));
        using var backP = WonderTheme.RoundRect(new RectangleF(r.X + pad + r.Width * 0.16f, r.Y + pad, w, h), 3f);
        using var frontP = WonderTheme.RoundRect(new RectangleF(r.X + pad, r.Y + pad + r.Height * 0.22f, w, h), 3f);
        g.DrawPath(backPen, backP);
        using var fill = new SolidBrush(Color.FromArgb(90, fg));
        g.FillPath(fill, frontP);
        g.DrawPath(frontPen, frontP);
    }

    private void DrawMediaIcon(Graphics g, RectangleF r, DockEntryKind kind, Color accent, float hover)
    {
        Color col = GetGlyphColor(Color.FromArgb(255, 214, 218, 212), accent, hover);
        using var br = new SolidBrush(col);
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        float s = r.Width * 0.20f;

        if (kind == DockEntryKind.MediaPlayPause)
        {
            g.FillPolygon(br, [new PointF(cx - s * 0.7f, cy - s), new PointF(cx + s * 1.0f, cy), new PointF(cx - s * 0.7f, cy + s)]);
        }
        else if (kind == DockEntryKind.MediaPrev)
        {
            g.FillRectangle(br, cx - s * 1.05f, cy - s * 0.85f, MathF.Max(2f, s * 0.28f), s * 1.7f);
            g.FillPolygon(br, [new PointF(cx + s * 0.95f, cy - s * 0.85f), new PointF(cx - s * 0.55f, cy), new PointF(cx + s * 0.95f, cy + s * 0.85f)]);
        }
        else
        {
            g.FillPolygon(br, [new PointF(cx - s * 0.95f, cy - s * 0.85f), new PointF(cx + s * 0.55f, cy), new PointF(cx - s * 0.95f, cy + s * 0.85f)]);
            g.FillRectangle(br, cx + s * 0.72f, cy - s * 0.85f, MathF.Max(2f, s * 0.28f), s * 1.7f);
        }
    }

    private void DrawRecycleBinIcon(Graphics g, RectangleF r, bool hasItems, Color accent, float hover)
    {
        Color col = GetGlyphColor(hasItems ? Color.FromArgb(255, 232, 236, 230) : Color.FromArgb(255, 196, 202, 194), accent, hover);
        float stroke = MathF.Max(1.6f, r.Width * 0.048f);
        using var pen = new Pen(col, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

        float left = r.X + r.Width * 0.28f;
        float right = r.X + r.Width * 0.72f;
        float top = r.Y + r.Height * 0.32f;
        float bottom = r.Y + r.Height * 0.78f;

        g.DrawLine(pen, left - r.Width * 0.05f, top, right + r.Width * 0.05f, top);
        g.DrawLine(pen, r.X + r.Width * 0.41f, top - r.Height * 0.09f, r.X + r.Width * 0.59f, top - r.Height * 0.09f);

        var pts = new[]
        {
            new PointF(left, top),
            new PointF(left + r.Width * 0.05f, bottom),
            new PointF(right - r.Width * 0.05f, bottom),
            new PointF(right, top)
        };
        if (hasItems)
        {
            using var fill = new SolidBrush(Color.FromArgb(42, col));
            g.FillPolygon(fill, pts);
        }
        g.DrawLines(pen, pts);

        float ribTop = top + r.Height * 0.12f;
        float ribBot = bottom - r.Height * 0.10f;
        g.DrawLine(pen, r.X + r.Width * 0.43f, ribTop, r.X + r.Width * 0.44f, ribBot);
        g.DrawLine(pen, r.X + r.Width * 0.57f, ribTop, r.X + r.Width * 0.56f, ribBot);
    }

    private void DrawShowDesktopIcon(Graphics g, RectangleF r, Color accent, float hover)
    {
        Color col = GetGlyphColor(Color.FromArgb(255, 210, 216, 208), accent, hover);
        float stroke = MathF.Max(1.6f, r.Width * 0.048f);
        using var pen = new Pen(col, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var box = new RectangleF(r.X + r.Width * 0.22f, r.Y + r.Height * 0.26f, r.Width * 0.56f, r.Height * 0.48f);
        using var bp = WonderTheme.RoundRect(box, 3f);
        g.DrawPath(pen, bp);
        g.DrawLine(pen, box.X + 3f, box.Bottom - box.Height * 0.28f, box.Right - 3f, box.Bottom - box.Height * 0.28f);
    }

    private void DrawFloatingTooltip(Graphics g, string text, float anchorX, float anchorY, float alpha, Color accent)
    {
        SizeF txtSz = g.MeasureString(text, _tooltipFont, 320, _centerFmt);
        float tw = MathF.Ceiling(txtSz.Width) + 22f;
        float th = 26f;

        float tx = Math.Clamp(anchorX - tw * 0.5f, 8f, _surfW - tw - 8f);
        float ty = _cfg.Position == "Top"
            ? Math.Min(_surfH - th - 4f, anchorY)
            : Math.Max(4f, anchorY - th);

        var tr = new RectangleF(tx, ty, tw, th);
        int bgA = Math.Clamp((int)(234 * alpha), 0, 240);
        int bdA = Math.Clamp((int)(125 * alpha), 0, 145);
        int txA = Math.Clamp((int)(250 * alpha), 0, 255);

        using var tp = WonderTheme.RoundRect(tr, 9f);
        using var bg = new SolidBrush(Color.FromArgb(bgA, 11, 16, 13));
        using var bd = new Pen(Color.FromArgb(bdA, accent), 1f);
        using var tbr = new SolidBrush(Color.FromArgb(txA, 242, 249, 245));
        g.FillPath(bg, tp);
        g.DrawPath(bd, tp);
        g.DrawString(text, _tooltipFont, tbr, tr, _centerFmt);
    }

    private Bitmap GetOrCreateGlyphSprite(DockEntryKind kind, bool recycleHasItems)
    {
        int bright = Math.Clamp(_cfg.IconBrightness, 60, 130);
        string key = $"{kind}|{(kind == DockEntryKind.RecycleBin && recycleHasItems ? "1" : "0")}|{_cfg.IconFilter}|{bright}|{_cfg.AccentColor}";
        if (_glyphSpriteCache.TryGetValue(key, out var cached)) return cached;

        const int dim = 128;
        var bmp = new Bitmap(dim, dim, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            var r = new RectangleF(0, 0, dim, dim);
            Color acc = WonderTheme.FromHex(_cfg.AccentColor, 255);
            switch (kind)
            {
                case DockEntryKind.StartButton: DrawStartButtonIcon(g, r, acc, 0f); break;
                case DockEntryKind.SearchButton: DrawSearchIcon(g, r, acc, 0.35f); break;
                case DockEntryKind.TaskViewButton: DrawTaskViewIcon(g, r, acc, 0.35f); break;
                case DockEntryKind.MediaPrev:
                case DockEntryKind.MediaPlayPause:
                case DockEntryKind.MediaNext: DrawMediaIcon(g, r, kind, acc, 0.35f); break;
                case DockEntryKind.RecycleBin: DrawRecycleBinIcon(g, r, recycleHasItems, acc, 0.35f); break;
                case DockEntryKind.ShowDesktop: DrawShowDesktopIcon(g, r, acc, 0.35f); break;
            }
        }
        _glyphSpriteCache[key] = bmp;
        return bmp;
    }

    private ImageAttributes? GetIconAttributes()
    {
        int bright = Math.Clamp(_cfg.IconBrightness, 60, 130);
        if (_cfg.IconFilter == "Normal" && bright == 100)
            return null;

        string key = $"{_cfg.IconFilter}|{bright}|{_cfg.AccentColor}";
        if (key == _filterKey && _iconAttr != null) return _iconAttr;

        _iconAttr?.Dispose();
        _iconAttr = new ImageAttributes();
        _iconAttr.SetWrapMode(WrapMode.TileFlipXY);
        _filterKey = key;

        float b = bright / 100f;
        ColorMatrix cm;
        if (_cfg.IconFilter == "Monochrome")
        {
            float r = 0.299f * b, gr = 0.587f * b, bl = 0.114f * b;
            cm = new ColorMatrix(new[]
            {
                new[] { r, r, r, 0f, 0f },
                new[] { gr, gr, gr, 0f, 0f },
                new[] { bl, bl, bl, 0f, 0f },
                new[] { 0f, 0f, 0f, 1f, 0f },
                new[] { 0f, 0f, 0f, 0f, 1f }
            });
        }
        else if (_cfg.IconFilter == "Accent Tint")
        {
            Color ac = WonderTheme.FromHex(_cfg.AccentColor, 255);
            float ar = ac.R / 255f * b, ag = ac.G / 255f * b, ab = ac.B / 255f * b;
            cm = new ColorMatrix(new[]
            {
                new[] { 0.299f * ar, 0.299f * ag, 0.299f * ab, 0f, 0f },
                new[] { 0.587f * ar, 0.587f * ag, 0.587f * ab, 0f, 0f },
                new[] { 0.114f * ar, 0.114f * ag, 0.114f * ab, 0f, 0f },
                new[] { 0f, 0f, 0f, 1f, 0f },
                new[] { 0f, 0f, 0f, 0f, 1f }
            });
        }
        else
        {
            cm = new ColorMatrix(new[]
            {
                new[] { b, 0f, 0f, 0f, 0f },
                new[] { 0f, b, 0f, 0f, 0f },
                new[] { 0f, 0f, b, 0f, 0f },
                new[] { 0f, 0f, 0f, 1f, 0f },
                new[] { 0f, 0f, 0f, 0f, 1f }
            });
        }

        _iconAttr.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
        return _iconAttr;
    }

    public void ToggleStartMenuFromWinKey()
    {
        if (IsDisposed || !IsHandleCreated || !_cfg.UseCustomStartMenu) return;
        if (_startMenu != null && !_startMenu.IsDisposed)
        {
            _startMenu.Close();
            return;
        }
        if ((Environment.TickCount64 - _lastStartMenuClosedTick) < 220)
        {
            _lastStartMenuClosedTick = 0;
            return;
        }
        OpenStartMenuAt(GetStartMenuAnchor());
    }

    private void ToggleCustomStartMenu(DockItemModel startItem)
    {
        if (_startMenu != null && !_startMenu.IsDisposed)
        {
            _startMenu.Close();
            return;
        }
        if (_startMenuClosedOnMouseDown || (Environment.TickCount64 - _lastStartMenuClosedTick) < 320)
        {
            _startMenuClosedOnMouseDown = false;
            _lastStartMenuClosedTick = 0;
            return;
        }

        OpenStartMenuAt(GetStartMenuAnchor(startItem));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _startMenuClosedOnMouseDown = false;
        var hit = HitTestItem(e.Location);

        if (e.Button == MouseButtons.Left && _startMenu != null && !_startMenu.IsDisposed &&
            hit != null && hit.Kind is DockEntryKind.StartButton or DockEntryKind.SearchButton)
        {
            _startMenuClosedOnMouseDown = true;
            _startMenu.Close();
            return;
        }

        if (hit == null)
        {
            if (e.Button == MouseButtons.Right)
                ShowItemContextMenu(null, e.Location);
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            _previewPopup?.HidePreview();
            _pressedIndex = _items.IndexOf(hit);
            _dragItem = hit;
            _dragDownPt = e.Location;
            _dragCurrPt = e.Location;
            _isDragging = false;
            _dragTargetIdx = -1;
            _dragDropBarPos = -1f;
            Capture = true;
            WakeAnimator();
        }
        else if (e.Button == MouseButtons.Middle && _cfg.MiddleClickNewInstance)
        {
            if (hit.Kind != DockEntryKind.StartButton && !string.IsNullOrWhiteSpace(hit.LaunchPath))
            {
                hit.BouncePhase = 1f;
                DockWindowTracker.LaunchApp(hit.LaunchPath, hit.LaunchArgs, hit.IconPath, hit.ProcessName);
                WakeAnimator();
            }
        }
        else if (e.Button == MouseButtons.Right)
        {
            ShowItemContextMenu(hit, e.Location);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var hit = HitTestItem(e.Location);
        if (hit != null && hit.IsRunning && hit.Windows.Count > 1)
        {
            int curIdx = 0;
            for (int i = 0; i < hit.Windows.Count; i++)
            {
                if (hit.Windows[i] == hit.PrimaryHwnd) { curIdx = i; break; }
            }
            int nextIdx = (curIdx + (e.Delta > 0 ? 1 : -1) + hit.Windows.Count) % hit.Windows.Count;
            DockWindowTracker.ActivateWindow(hit.Windows[nextIdx]);
            _lastWindowPollTick = 0;
            WakeAnimator();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        int wasPressed = _pressedIndex;
        _pressedIndex = -1;
        if (wasPressed >= 0) WakeAnimator();

        if (e.Button == MouseButtons.Left && _dragItem != null)
        {
            bool wasDrag = _isDragging;
            var dragged = _dragItem;
            int targetIdx = _dragTargetIdx;
            _dragItem = null;
            _isDragging = false;
            _dragTargetIdx = -1;
            _dragDropBarPos = -1f;
            if (Capture) Capture = false;
            Cursor = Cursors.Default;

            if (wasDrag)
            {
                if (dragged.Kind == DockEntryKind.PinnedApp && dragged.PinnedIndex >= 0 && targetIdx >= 0 && targetIdx != dragged.PinnedIndex)
                {
                    _onReorderPinnedApp(dragged.PinnedIndex, targetIdx);
                }
                else if (dragged.Kind == DockEntryKind.RunningApp && targetIdx >= 0)
                {
                    int fromRun = _runningOrder.FindIndex(p => p.Equals(dragged.ProcessName, StringComparison.OrdinalIgnoreCase));
                    if (fromRun >= 0 && targetIdx < _runningOrder.Count && fromRun != targetIdx)
                    {
                        string proc = _runningOrder[fromRun];
                        _runningOrder.RemoveAt(fromRun);
                        _runningOrder.Insert(targetIdx, proc);
                        ApplyWindowSnapshot(_tracker.SnapshotRunningWindows(IsHandleCreated ? Handle : IntPtr.Zero));
                    }
                }
                else if (dragged.ModuleIndex >= 0 && targetIdx >= 0 && targetIdx != dragged.ModuleIndex)
                {
                    _onReorderDockModule(dragged.ModuleIndex, targetIdx);
                }
                RenderAndCommit(forceFull: true);
                WakeAnimator();
                return;
            }
        }

        if (e.Button != MouseButtons.Left) return;
        if ((Environment.TickCount64 - _lastContextMenuClosedTick) < 220)
        {
            _lastContextMenuClosedTick = 0;
            return;
        }
        var hit = HitTestItem(e.Location);
        if (hit == null) return;

        switch (hit.Kind)
        {
            case DockEntryKind.StartButton:
                if (_cfg.UseCustomStartMenu) ToggleCustomStartMenu(hit);
                else _tracker.HandleItemClick(hit);
                return;
            case DockEntryKind.SearchButton:
                if (_cfg.UseCustomStartMenu) ToggleCustomStartMenu(hit);
                else DockWindowTracker.OpenWindowsSearch();
                return;
            case DockEntryKind.TaskViewButton:
                DockWindowTracker.ToggleTaskView();
                return;
            case DockEntryKind.MediaPlayer:
                if (_mediaPrevRect.Contains(e.Location)) _mediaReader.SendCommand("prev");
                else if (_mediaNextRect.Contains(e.Location)) _mediaReader.SendCommand("next");
                else _mediaReader.SendCommand("playpause");
                return;
            case DockEntryKind.MediaPrev:
                DockWindowTracker.SendMediaKey(0xB1 /* VK_MEDIA_PREV_TRACK */);
                return;
            case DockEntryKind.MediaPlayPause:
                DockWindowTracker.SendMediaKey(0xB3 /* VK_MEDIA_PLAY_PAUSE */);
                return;
            case DockEntryKind.MediaNext:
                DockWindowTracker.SendMediaKey(0xB0 /* VK_MEDIA_NEXT_TRACK */);
                return;
            case DockEntryKind.RecycleBin:
                DockWindowTracker.OpenRecycleBin();
                return;
            case DockEntryKind.ShowDesktop:
                DockWindowTracker.ToggleShowDesktop();
                return;
        }

        if (!hit.IsRunning)
            hit.BouncePhase = 1f;
        _tracker.HandleItemClick(hit);
        _lastWindowPollTick = 0;
        WakeAnimator();
    }

    private DockItemModel? HitTestItem(Point pt)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (it.Kind == DockEntryKind.Separator) continue;
            if (it.LastHitRect.Contains(pt)) return it;
        }
        return null;
    }

    private void ShowItemContextMenu(DockItemModel? item, Point localPt)
    {
        var entries = new List<WonderMenuEntry>();

        if (item != null && item.Kind is DockEntryKind.PinnedApp or DockEntryKind.RunningApp)
        {
            entries.Add(new WonderMenuEntry(item.DisplayName, IsHeader: true));
            entries.Add(new WonderMenuEntry("", IsSeparator: true));

            entries.Add(new WonderMenuEntry(item.IsRunning ? "Focus / Switch" : "Open", () => _tracker.HandleItemClick(item)));
            if (!string.IsNullOrWhiteSpace(item.LaunchPath))
                entries.Add(new WonderMenuEntry("New Window", () => DockWindowTracker.LaunchApp(item.LaunchPath, item.LaunchArgs, item.IconPath, item.ProcessName)));

            if (item.IsPinned)
            {
                entries.Add(new WonderMenuEntry("Unpin from Dock", () => _onUnpinApp(item.LaunchPath)));
            }
            else if (!string.IsNullOrWhiteSpace(item.LaunchPath))
            {
                entries.Add(new WonderMenuEntry("Pin to Dock", () => _onPinApp(new DockPinnedApp
                {
                    Name = item.DisplayName,
                    TargetPath = item.LaunchPath,
                    Arguments = item.LaunchArgs,
                    ProcessName = item.ProcessName,
                    IconPath = item.IconPath
                })));
            }

            if (!string.IsNullOrWhiteSpace(item.LaunchPath))
            {
                var startList = _cfg.HasCustomStartPins ? _cfg.StartMenuPinnedApps : (_cfg.StartMenuPinnedApps.Count > 0 ? _cfg.StartMenuPinnedApps : _cfg.PinnedApps);
                bool pinnedStart = startList.Any(p =>
                    p.TargetPath.Equals(item.LaunchPath, StringComparison.OrdinalIgnoreCase) ||
                    p.Name.Equals(item.DisplayName, StringComparison.OrdinalIgnoreCase));
                entries.Add(new WonderMenuEntry(
                    pinnedStart ? "Unpin from Start Menu" : "Pin to Start Menu",
                    () =>
                    {
                        if (pinnedStart) _onUnpinStartApp(item.LaunchPath);
                        else _onPinStartApp(new DockPinnedApp
                        {
                            Name = item.DisplayName,
                            TargetPath = item.LaunchPath,
                            ProcessName = item.ProcessName,
                            IconPath = string.IsNullOrWhiteSpace(item.IconPath) ? item.LaunchPath : item.IconPath
                        });
                    }));
            }

            if (!string.IsNullOrWhiteSpace(item.LaunchPath) && File.Exists(item.LaunchPath))
                entries.Add(new WonderMenuEntry("Open File Location", () =>
                {
                    try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.LaunchPath}\"") { UseShellExecute = true }); } catch { }
                }));

            if (item.IsRunning && item.PrimaryHwnd != IntPtr.Zero)
            {
                entries.Add(new WonderMenuEntry("", IsSeparator: true));
                if (item.Windows.Count > 1)
                {
                    var allHwnds = new List<IntPtr>(item.Windows);
                    entries.Add(new WonderMenuEntry($"Close All ({allHwnds.Count})", () =>
                    {
                        DockWindowTracker.CloseAllWindows(allHwnds);
                        _lastWindowPollTick = 0;
                    }, IsDanger: true));
                }
                else
                {
                    entries.Add(new WonderMenuEntry("Close Window", () =>
                    {
                        DockWindowTracker.CloseWindow(item.PrimaryHwnd);
                        _lastWindowPollTick = 0;
                    }, IsDanger: true));
                }

                if (_cfg.ShowEndTask)
                {
                    entries.Add(new WonderMenuEntry("End Task", () =>
                    {
                        DockWindowTracker.EndProcessTask(item.PrimaryHwnd);
                        _lastWindowPollTick = 0;
                    }, IsDanger: true));
                }
            }
            entries.Add(new WonderMenuEntry("", IsSeparator: true));
        }
        else if (item?.Kind == DockEntryKind.MediaPlayer)
        {
            entries.Add(new WonderMenuEntry(_media.HasSession ? _media.Title : "Media Player", IsHeader: true));
            entries.Add(new WonderMenuEntry("", IsSeparator: true));
            entries.Add(new WonderMenuEntry(_media.IsPlaying ? "Pause" : "Play", () => _mediaReader.SendCommand("playpause")));
            entries.Add(new WonderMenuEntry("Previous Track", () => _mediaReader.SendCommand("prev")));
            entries.Add(new WonderMenuEntry("Next Track", () => _mediaReader.SendCommand("next")));
            entries.Add(new WonderMenuEntry("", IsSeparator: true));
        }
        else if (item?.Kind == DockEntryKind.RecycleBin)
        {
            entries.Add(new WonderMenuEntry("Recycle Bin", IsHeader: true));
            entries.Add(new WonderMenuEntry("", IsSeparator: true));
            entries.Add(new WonderMenuEntry("Open Recycle Bin", DockWindowTracker.OpenRecycleBin));
            entries.Add(new WonderMenuEntry("Empty Recycle Bin", () =>
            {
                DockWindowTracker.EmptyRecycleBin(Handle);
                _lastRecyclePollTick = 0;
            }, IsDanger: true));
            entries.Add(new WonderMenuEntry("", IsSeparator: true));
        }
        else if (item?.Kind == DockEntryKind.TaskViewButton)
        {
            entries.Add(new WonderMenuEntry("Workspaces", IsHeader: true));
            entries.Add(new WonderMenuEntry("", IsSeparator: true));
            entries.Add(new WonderMenuEntry("Open Task View", DockWindowTracker.ToggleTaskView, Shortcut: "Win+Tab"));
            entries.Add(new WonderMenuEntry("New Virtual Desktop", DockWindowTracker.CreateNewDesktop, Shortcut: "Win+Ctrl+D"));
            entries.Add(new WonderMenuEntry("", IsSeparator: true));
        }
        else
        {
            entries.Add(new WonderMenuEntry("Wonder Dock", IsHeader: true));
            entries.Add(new WonderMenuEntry("", IsSeparator: true));
            entries.Add(new WonderMenuEntry("Show Desktop", DockWindowTracker.ToggleShowDesktop, Shortcut: "Win+D"));
            entries.Add(new WonderMenuEntry("", IsSeparator: true));
        }

        entries.Add(new WonderMenuEntry("Dock Settings...", () => _onOpenSettings()));

        _menuOpen = true;
        WonderContextMenu.ShowMenu(entries, PointToScreen(localPt), onClosed: () =>
        {
            _menuOpen = false;
            _lastContextMenuClosedTick = Environment.TickCount64;
            WakeAnimator();
        });
    }

    private void CreateSurface(int w, int h)
    {
        DisposeSurface();
        _surfW = Math.Max(32, w);
        _surfH = Math.Max(32, h);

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

    private static readonly int WM_WONDER_OPEN_START = (int)RegisterWindowMessageW("WonderWidgets_OpenStartMenu");

    protected override void WndProc(ref Message m)
    {
        const int WM_DISPLAYCHANGE = 0x007E;
        const int WM_DPICHANGED = 0x02E0;
        if (WM_WONDER_OPEN_START != 0 && m.Msg == WM_WONDER_OPEN_START)
        {
            BeginInvoke(ToggleStartMenuFromWinKey);
            return;
        }
        if (m.Msg is WM_DISPLAYCHANGE or WM_DPICHANGED)
            BeginInvoke(() => { RebuildSurfaceBounds(); RenderAndCommit(forceFull: true); });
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
            try { _startMenu?.Close(); } catch { }
            _startMenu?.Dispose();
            try { _previewPopup?.HidePreview(); } catch { }
            _previewPopup?.Dispose();
            _tooltipFont.Dispose();
            _playerTitleFont.Dispose();
            _badgeFont.Dispose();
            _centerFmt.Dispose();
            _leftEllipFmt.Dispose();
            _iconAttr?.Dispose();
            _mediaReader.Dispose();
            _mediaCoverBmp?.Dispose();
            _mediaBackdropBmp?.Dispose();
            foreach (var bmp in _glyphSpriteCache.Values) { try { bmp.Dispose(); } catch { } }
            _glyphSpriteCache.Clear();
            DisposeSurface();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string lpString);

    private static Color Blend(Color a, Color b, float t) => Color.FromArgb(255,
        Math.Clamp((int)MathF.Round(a.R * (1f - t) + b.R * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.G * (1f - t) + b.G * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.B * (1f - t) + b.B * t), 0, 255));
}
