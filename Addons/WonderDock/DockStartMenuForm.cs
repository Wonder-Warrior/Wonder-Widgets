using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderDockAddon;

/// <summary>
/// Custom per-pixel alpha layered glass Start Menu with instant app search,
/// pinned app grid, scrollable All Apps catalog, quick folders, power actions,
/// and DWM VSync entrance animation. Disposes all surfaces and icon caches on close.
/// </summary>
internal sealed unsafe class DockStartMenuForm : Form
{
    private sealed class HitBox
    {
        public string Id = "";
        public string Tooltip = "";
        public RectangleF Bounds;
        public Action? OnLeftClick;
        public Action? OnRightClick;
    }

    private sealed class DisplayApp
    {
        public string Name = "";
        public string TargetPath = "";
        public string IconPath = "";
        public string ProcessName = "";
        public string Arguments = "";
        public bool IsPinned;
    }

    private WonderDockConfig _cfg;
    private readonly DockWindowTracker _tracker;
    private readonly Action<DockPinnedApp> _onPinDockApp;
    private readonly Action<string> _onUnpinDockApp;
    private readonly Action<DockPinnedApp> _onPinStartApp;
    private readonly Action<string> _onUnpinStartApp;
    private readonly Action<string, int> _onMoveStartApp;
    private readonly Action<int, int> _onReorderStartApp;
    private readonly Action _onClosed;
    private readonly bool _previewMode;

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;

    private const int ShadowPad = 18;
    private int _panelW;
    private int _panelH;
    private int _surfW;
    private int _surfH;

    private bool _openFromTop;
    private float _openAnim;
    private float _scrollOffset;
    private float _scrollTarget;
    private float _maxScroll;

    private string _activeTab = "Pinned"; // Pinned | All
    private string _searchQuery = "";
    private int _selectedIndex;
    private string _hoveredId = "";
    private string _footerHint = "";
    private bool _menuOpen;
    private bool _caretVisible = true;
    private long _lastCaretToggle = Environment.TickCount64;

    private readonly List<DisplayApp> _allApps = [];
    private volatile bool _appsLoaded;
    private readonly List<HitBox> _hits = [];
    private readonly List<(int Index, RectangleF Bounds, DisplayApp App)> _pinnedTiles = [];
    private readonly Dictionary<string, Bitmap> _localIcons = new(StringComparer.OrdinalIgnoreCase);

    // Drag-and-drop reorder state for Pinned tab grid
    private int _dragStartIdx = -1;
    private int _dragHoverIdx = -1;
    private Point _dragDownPt;
    private Point _dragCurrPt;
    private bool _isDragging;
    private DisplayApp? _dragApp;

    private readonly Font _titleFont = new("Segoe UI Semibold", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _searchFont = new("Segoe UI", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _itemFont = new("Segoe UI Semibold", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _listFont = new("Segoe UI Semibold", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _subFont = new("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _avatarFont = new("Segoe UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly StringFormat _centerFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private readonly StringFormat _leftFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };

    private readonly ManualResetEventSlim _animWake = new(true);
    private readonly CancellationTokenSource _animCts = new();
    private bool _disposed;
    private Thread? _vsyncThread;
    private int _frameQueued;
    private long _lastFrameTs = Stopwatch.GetTimestamp();
    private readonly System.Windows.Forms.Timer _caretTimer;

    public DockStartMenuForm(
        WonderDockConfig cfg,
        DockWindowTracker tracker,
        Point anchorScreenPt,
        Action<DockPinnedApp> onPinDockApp,
        Action<string> onUnpinDockApp,
        Action<DockPinnedApp> onPinStartApp,
        Action<string> onUnpinStartApp,
        Action<string, int> onMoveStartApp,
        Action<int, int> onReorderStartApp,
        Action onClosed,
        bool previewMode = false)
    {
        _cfg = cfg;
        _tracker = tracker;
        _onPinDockApp = onPinDockApp;
        _onUnpinDockApp = onUnpinDockApp;
        _onPinStartApp = onPinStartApp;
        _onUnpinStartApp = onUnpinStartApp;
        _onMoveStartApp = onMoveStartApp;
        _onReorderStartApp = onReorderStartApp;
        _onClosed = onClosed;
        _previewMode = previewMode;
        _activeTab = cfg.StartMenuDefaultTab.Equals("All", StringComparison.OrdinalIgnoreCase) ? "All" : "Pinned";

        Text = "Wonder Widgets - Start Menu";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;

        ApplyGeometry(anchorScreenPt);

        _caretTimer = new System.Windows.Forms.Timer { Interval = 520 };
        _caretTimer.Tick += (_, _) =>
        {
            if (IsDisposed) return;
            _caretVisible = !_caretVisible;
            _lastCaretToggle = Environment.TickCount64;
            RenderAndCommit();
        };

        // Scan installed Start Menu apps on background thread so opening is instant (0ms stall)
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var scanned = DockWindowTracker.ScanStartMenuApps();
            var list = scanned.Select(a => new DisplayApp
            {
                Name = a.Name,
                TargetPath = a.ShortcutPath,
                // Always prefer .lnk / .url / shell: ShortcutPath so custom icons (YouTube, VALORANT, Roblox, etc.) are preserved!
                IconPath = !string.IsNullOrWhiteSpace(a.ShortcutPath) ? a.ShortcutPath : a.ResolvedExe,
                ProcessName = a.ProcessName,
                IsPinned = IsPinnedToStart(a.Name, a.ShortcutPath)
            }).ToList();

            if (!IsDisposed && IsHandleCreated)
            {
                try
                {
                    BeginInvoke(() =>
                    {
                        if (IsDisposed) return;
                        _allApps.Clear();
                        _allApps.AddRange(list);
                        _appsLoaded = true;
                        RenderAndCommit();
                    });
                }
                catch { }
            }
        });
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
        _caretTimer.Start();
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
                        if (!IsDisposed && IsHandleCreated)
                            BeginInvoke(StepAnimationFrame);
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
            Name = "WonderDock.StartMenuVSync"
        };
        _vsyncThread.Start();
    }

    private void WakeAnimator() => _animWake.Set();

    private void StepAnimationFrame()
    {
        Interlocked.Exchange(ref _frameQueued, 0);
        if (IsDisposed || !IsHandleCreated) return;

        long now = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((now - _lastFrameTs) / (double)Stopwatch.Frequency), 0.001f, 0.05f);
        _lastFrameTs = now;

        bool keepRunning = false;

        if (_openAnim < 1f)
        {
            _openAnim = MathF.Min(1f, _openAnim + dt * 6.5f);
            keepRunning = true;
        }

        if (MathF.Abs(_scrollTarget - _scrollOffset) > 0.35f)
        {
            _scrollOffset += (_scrollTarget - _scrollOffset) * (1f - MathF.Exp(-18f * dt));
            keepRunning = true;
        }
        else
        {
            _scrollOffset = _scrollTarget;
        }

        RenderAndCommit();

        if (!keepRunning)
            _animWake.Reset();
    }

    public void RefreshLayoutFromConfig(WonderDockConfig cfg, Point anchorScreenPt)
    {
        if (IsDisposed) return;
        _cfg = cfg;
        ApplyGeometry(anchorScreenPt);
        RenderAndCommit();
    }

    private void ApplyGeometry(Point anchorScreenPt)
    {
        _openFromTop = _cfg.Position.Equals("Top", StringComparison.OrdinalIgnoreCase);

        int newPanelW = Math.Clamp(_cfg.StartMenuWidth, 440, 760);
        int newPanelH = Math.Clamp(_cfg.StartMenuHeight, 420, 720);
        int newSurfW = newPanelW + ShadowPad * 2;
        int newSurfH = newPanelH + ShadowPad * 2 + 16;
        bool sizeChanged = newSurfW != _surfW || newSurfH != _surfH || _surfaceGfx == null;

        _panelW = newPanelW;
        _panelH = newPanelH;
        _surfW = newSurfW;
        _surfH = newSurfH;

        var scr = Screen.FromPoint(anchorScreenPt).Bounds;
        int edgeGap = Math.Clamp(_cfg.StartMenuEdgeGap, 0, 180);
        int offX = Math.Clamp(_cfg.StartMenuOffsetX, -600, 600);
        int offY = Math.Clamp(_cfg.StartMenuOffsetY, -400, 400);

        int minX = scr.Left - ShadowPad + 4;
        int maxX = Math.Max(minX, scr.Right - ShadowPad - _panelW - 4);
        int minY = scr.Top - ShadowPad - 4;
        int maxY = Math.Max(minY, scr.Bottom - ShadowPad - 8 - _panelH - 4);

        bool isLeftDock = _cfg.Position.Equals("Left", StringComparison.OrdinalIgnoreCase);
        bool isRightDock = _cfg.Position.Equals("Right", StringComparison.OrdinalIgnoreCase);

        int baseX, baseY;
        if (isLeftDock || isRightDock)
        {
            baseX = _cfg.StartMenuAlignment switch
            {
                "Left"  => isLeftDock ? (anchorScreenPt.X - ShadowPad + edgeGap) : (scr.Left + 12 - ShadowPad),
                "Right" => isRightDock ? (anchorScreenPt.X - _panelW - ShadowPad - edgeGap) : (scr.Right - 12 - _panelW - ShadowPad),
                "Above Start" => isLeftDock
                    ? (anchorScreenPt.X - ShadowPad + edgeGap)
                    : (anchorScreenPt.X - _panelW - ShadowPad - edgeGap),
                _ => scr.Left + (scr.Width - _surfW) / 2
            };
            baseY = _cfg.StartMenuAlignment.Equals("Above Start", StringComparison.OrdinalIgnoreCase)
                ? (anchorScreenPt.Y - _surfH / 2)
                : (scr.Top + (scr.Height - _surfH) / 2);
        }
        else
        {
            baseX = _cfg.StartMenuAlignment switch
            {
                "Left"        => scr.Left + 12 - ShadowPad,
                "Right"       => scr.Right - 12 - _panelW - ShadowPad,
                "Above Start" => anchorScreenPt.X - _surfW / 2,
                _             => scr.Left + (scr.Width - _surfW) / 2
            };
            baseY = _openFromTop
                ? (anchorScreenPt.Y - ShadowPad - 8 + edgeGap)
                : (anchorScreenPt.Y - _panelH - ShadowPad - 8 - edgeGap);
        }

        int x = Math.Clamp(baseX + offX, minX, maxX);
        int y = Math.Clamp(baseY + offY, minY, maxY);

        Size = new Size(_surfW, _surfH);
        Location = new Point(x, y);

        if (sizeChanged)
            CreateSurface(_surfW, _surfH);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (_menuOpen || IsDisposed) return;
        if (_previewMode)
        {
            try
            {
                BeginInvoke(() =>
                {
                    if (_menuOpen || IsDisposed) return;
                    GetWindowThreadProcessId(GetForegroundWindow(), out uint fgPid);
                    if (fgPid != (uint)Environment.ProcessId)
                        Close();
                });
            }
            catch { }
            return;
        }
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _onClosed();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            if (!string.IsNullOrEmpty(_searchQuery))
            {
                _searchQuery = "";
                _selectedIndex = 0;
                _scrollTarget = _scrollOffset = 0;
                RenderAndCommit();
            }
            else
            {
                Close();
            }
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.Back && _searchQuery.Length > 0)
        {
            _searchQuery = e.Control ? "" : _searchQuery[..^1];
            _selectedIndex = 0;
            _scrollTarget = _scrollOffset = 0;
            _caretVisible = true;
            RenderAndCommit();
            e.Handled = true;
            return;
        }

        var visible = GetVisibleApps();
        if (e.KeyCode == Keys.Down && visible.Count > 0)
        {
            _selectedIndex = Math.Min(visible.Count - 1, _selectedIndex + 1);
            EnsureSelectedVisible();
            RenderAndCommit();
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.Up && visible.Count > 0)
        {
            _selectedIndex = Math.Max(0, _selectedIndex - 1);
            EnsureSelectedVisible();
            RenderAndCommit();
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.Enter && visible.Count > 0)
        {
            int idx = Math.Clamp(_selectedIndex, 0, visible.Count - 1);
            LaunchAndClose(visible[idx]);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar) && _searchQuery.Length < 48)
        {
            _searchQuery += e.KeyChar;
            _selectedIndex = 0;
            _scrollTarget = _scrollOffset = 0;
            _caretVisible = true;
            RenderAndCommit();
            e.Handled = true;
            return;
        }
        base.OnKeyPress(e);
    }

    private void EnsureSelectedVisible()
    {
        if (_activeTab == "Pinned" && string.IsNullOrEmpty(_searchQuery)) return;
        const float rowH = 42f;
        const float viewH = 356f;
        float top = _selectedIndex * rowH;
        float bot = top + rowH;
        if (top < _scrollTarget) _scrollTarget = top;
        else if (bot > _scrollTarget + viewH) _scrollTarget = bot - viewH;
        _scrollTarget = Math.Clamp(_scrollTarget, 0f, _maxScroll);
        WakeAnimator();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_maxScroll <= 0f) return;
        _scrollTarget = Math.Clamp(_scrollTarget - e.Delta * 0.48f, 0f, _maxScroll);
        WakeAnimator();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && string.IsNullOrWhiteSpace(_searchQuery) && _activeTab == "Pinned")
        {
            for (int i = 0; i < _pinnedTiles.Count; i++)
            {
                if (_pinnedTiles[i].Bounds.Contains(e.Location))
                {
                    _dragStartIdx = _pinnedTiles[i].Index;
                    _dragHoverIdx = _dragStartIdx;
                    _dragApp = _pinnedTiles[i].App;
                    _dragDownPt = e.Location;
                    _dragCurrPt = e.Location;
                    _isDragging = false;
                    Capture = true;
                    break;
                }
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragStartIdx >= 0 && (e.Button & MouseButtons.Left) != 0)
        {
            int dx = e.X - _dragDownPt.X, dy = e.Y - _dragDownPt.Y;
            if (!_isDragging && (dx * dx + dy * dy) >= 25)
            {
                _isDragging = true;
                Capture = true;
                Cursor = Cursors.SizeAll;
            }
            if (_isDragging)
            {
                _dragCurrPt = e.Location;
                int bestIdx = _dragHoverIdx;
                float bestDist = float.MaxValue;
                for (int i = 0; i < _pinnedTiles.Count; i++)
                {
                    var b = _pinnedTiles[i].Bounds;
                    float cx = b.X + b.Width * 0.5f;
                    float cy = b.Y + b.Height * 0.5f;
                    float d2 = (e.X - cx) * (e.X - cx) + (e.Y - cy) * (e.Y - cy);
                    if (d2 < bestDist)
                    {
                        bestDist = d2;
                        bestIdx = _pinnedTiles[i].Index;
                    }
                }
                _dragHoverIdx = bestIdx;
                _footerHint = _dragApp != null ? $"Dragging {_dragApp.Name} — drop to reorder" : "";
                RenderAndCommit();
                return;
            }
        }

        string nextHov = "";
        string nextHint = "";
        for (int i = 0; i < _hits.Count; i++)
        {
            if (_hits[i].Bounds.Contains(e.Location))
            {
                nextHov = _hits[i].Id;
                nextHint = _hits[i].Tooltip;
                break;
            }
        }
        if (nextHov != _hoveredId || nextHint != _footerHint)
        {
            _hoveredId = nextHov;
            _footerHint = nextHint;
            Cursor = string.IsNullOrEmpty(_hoveredId) ? Cursors.Default : Cursors.Hand;
            RenderAndCommit();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_isDragging) return;
        if (!string.IsNullOrEmpty(_hoveredId))
        {
            _hoveredId = "";
            _footerHint = "";
            Cursor = Cursors.Default;
            RenderAndCommit();
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_isDragging && !Capture)
        {
            _dragStartIdx = -1;
            _dragHoverIdx = -1;
            _isDragging = false;
            _dragApp = null;
            _footerHint = "";
            Cursor = Cursors.Default;
            RenderAndCommit();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _dragStartIdx >= 0)
        {
            bool wasDrag = _isDragging;
            int fromIdx = _dragStartIdx;
            int toIdx = _dragHoverIdx;
            _dragStartIdx = -1;
            _dragHoverIdx = -1;
            _isDragging = false;
            _dragApp = null;
            if (Capture) Capture = false;
            Cursor = Cursors.Default;
            if (wasDrag)
            {
                if (fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx)
                    _onReorderStartApp(fromIdx, toIdx);
                _footerHint = "";
                RenderAndCommit();
                return;
            }
        }

        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(e.Location));
        if (e.Button == MouseButtons.Left)
            hit?.OnLeftClick?.Invoke();
        else if (e.Button == MouseButtons.Right)
            hit?.OnRightClick?.Invoke();
    }

    private bool IsPinnedToStart(string name, string targetPath)
    {
        var list = _cfg.HasCustomStartPins ? _cfg.StartMenuPinnedApps : (_cfg.StartMenuPinnedApps.Count > 0 ? _cfg.StartMenuPinnedApps : _cfg.PinnedApps);
        return list.Any(p =>
            (!string.IsNullOrWhiteSpace(targetPath) && p.TargetPath.Equals(targetPath, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(name) && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
    }

    private bool IsPinnedToDock(string name, string targetPath) =>
        _cfg.PinnedApps.Any(p =>
            (!string.IsNullOrWhiteSpace(targetPath) && p.TargetPath.Equals(targetPath, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(name) && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));

    private void SyncAllAppsPinnedFlags()
    {
        foreach (var a in _allApps)
            a.IsPinned = IsPinnedToStart(a.Name, a.TargetPath);
    }

    private void TogglePinToStart(DisplayApp app)
    {
        if (IsPinnedToStart(app.Name, app.TargetPath))
        {
            _onUnpinStartApp(app.TargetPath);
        }
        else
        {
            _onPinStartApp(new DockPinnedApp
            {
                Name = app.Name,
                TargetPath = app.TargetPath,
                ProcessName = app.ProcessName,
                IconPath = app.IconPath,
                Arguments = app.Arguments
            });
        }
        SyncAllAppsPinnedFlags();
        RenderAndCommit();
    }

    private List<DisplayApp> GetVisibleApps()
    {
        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            string q = _searchQuery.Trim();
            var starts = _allApps.Where(a =>
                a.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ||
                a.ProcessName.StartsWith(q, StringComparison.OrdinalIgnoreCase));
            var contains = _allApps.Where(a =>
                !a.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) &&
                !a.ProcessName.StartsWith(q, StringComparison.OrdinalIgnoreCase) &&
                (a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 a.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase)));
            return starts.Concat(contains).Take(60).ToList();
        }

        if (_activeTab == "All")
            return _allApps;

        // Pinned tab: dedicated Start Menu pinned apps (falls back to Dock pins + quick apps until user customizes)
        var sourcePins = _cfg.HasCustomStartPins
            ? _cfg.StartMenuPinnedApps
            : (_cfg.StartMenuPinnedApps.Count > 0 ? _cfg.StartMenuPinnedApps : _cfg.PinnedApps);

        var list = sourcePins.Select(p =>
        {
            // Prefer .lnk / .url TargetPath when present so pinned shortcuts (e.g. YouTube.lnk) use their own custom icon!
            string preferredIcon = (!string.IsNullOrWhiteSpace(p.TargetPath) &&
                (p.TargetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || p.TargetPath.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) &&
                File.Exists(p.TargetPath))
                ? p.TargetPath
                : (string.IsNullOrWhiteSpace(p.IconPath) ? p.TargetPath : p.IconPath);
            return new DisplayApp
            {
                Name = string.IsNullOrWhiteSpace(p.Name) ? p.ProcessName : p.Name,
                TargetPath = p.TargetPath,
                IconPath = preferredIcon,
                ProcessName = p.ProcessName,
                Arguments = p.Arguments,
                IsPinned = true
            };
        }).ToList();

        if (!_cfg.HasCustomStartPins && list.Count < 15 && _allApps.Count > 0)
        {
            var existing = new HashSet<string>(list.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var app in _allApps)
            {
                if (list.Count >= 15) break;
                if (existing.Add(app.Name))
                    list.Add(app);
            }
        }
        return list;
    }

    private Bitmap GetAppIcon(DisplayApp app)
    {
        string key = $"sm:{app.IconPath}|{app.TargetPath}|{app.Name}";
        if (_localIcons.TryGetValue(key, out var cached)) return cached;

        // Compact 48x48 transient cache (220 icons = ~1.9 MB, disposed on close) isolated from Dock's icon cache!
        if (_localIcons.Count > 220)
        {
            var oldest = _localIcons.Keys.First();
            _localIcons[oldest].Dispose();
            _localIcons.Remove(oldest);
        }

        var bmp = _tracker.ExtractIconBitmapStandalone(app.IconPath, app.TargetPath, app.Name, 48);
        _localIcons[key] = bmp;
        return bmp;
    }

    private void RenderAndCommit()
    {
        if (_surfaceGfx == null || _pBits == IntPtr.Zero || IsDisposed || !IsHandleCreated) return;

        new Span<byte>((void*)_pBits, _surfW * _surfH * 4).Clear();
        _hits.Clear();
        _pinnedTiles.Clear();

        var g = _surfaceGfx;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        float ease = 1f - MathF.Pow(1f - _openAnim, 3f);
        float slideY = (1f - ease) * (_openFromTop ? -14f : 14f);
        float px = ShadowPad;
        float py = ShadowPad + 8f + slideY;
        var panelR = new RectangleF(px, py, _panelW, _panelH);

        string bgHex = string.IsNullOrWhiteSpace(_cfg.StartMenuBgColor) ? _cfg.BgColor : _cfg.StartMenuBgColor;
        Color bgBase = WonderTheme.FromHex(bgHex, 255);
        Color bdBase = WonderTheme.FromHex(_cfg.BorderColor, 255);
        Color accent = WonderTheme.FromHex(_cfg.AccentColor, 255);
        Color textCol = Color.FromArgb((int)(246 * ease), 238, 246, 241);
        Color mutedCol = Color.FromArgb((int)(210 * ease), 146, 168, 154);
        float cardRad = Math.Clamp(_cfg.StartMenuCornerRadius, 4, 24);

        // 1. Soft multi-layer anti-aliased drop shadow
        for (int s = 4; s >= 1; s--)
        {
            float sp = s * 3.5f;
            int sa = Math.Clamp((int)(34 * ease * (1f - s / 5f)), 2, 34);
            using var spath = WonderTheme.RoundRect(new RectangleF(px - sp, py - sp + 3f, _panelW + sp * 2f, _panelH + sp * 2f), cardRad + 4f + sp * 0.5f);
            using var sbr = new SolidBrush(Color.FromArgb(sa, 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        // 2. Main Start Menu Card (customizable background, opacity, radius)
        int bgA = Math.Clamp((int)(Math.Clamp(_cfg.StartMenuOpacity, 160, 255) * ease), 0, 255);
        using (var path = WonderTheme.RoundRect(panelR, cardRad))
        {
            using (var bgBr = new SolidBrush(Color.FromArgb(bgA, bgBase)))
                g.FillPath(bgBr, path);

            using var bdPen = new Pen(Color.FromArgb((int)(Math.Max(52, _cfg.BorderOpacity) * ease), bdBase), 1f);
            g.DrawPath(bdPen, path);
        }

        // 3. Optional Search Bar
        float curY = py + 18f;
        if (_cfg.StartMenuShowSearch)
        {
            var searchR = new RectangleF(px + 22f, curY, _panelW - 44f, 36f);
            using (var sp = WonderTheme.RoundRect(searchR, MathF.Min(10f, cardRad)))
            {
                using var sb = new SolidBrush(Color.FromArgb((int)(190 * ease), 12, 13, 12));
                using var sbd = new Pen(Color.FromArgb((int)((string.IsNullOrEmpty(_searchQuery) ? 55 : 165) * ease), accent), 1f);
                g.FillPath(sb, sp);
                g.DrawPath(sbd, sp);
            }
            DrawSearchGlyph(g, searchR.X + 13f, searchR.Y + 12f, Color.FromArgb((int)(210 * ease), accent));

            string displaySearch = string.IsNullOrEmpty(_searchQuery) ? "Type to search apps..." : _searchQuery;
            var textR = new RectangleF(searchR.X + 36f, searchR.Y, searchR.Width - 48f, searchR.Height);
            using (var stb = new SolidBrush(string.IsNullOrEmpty(_searchQuery) ? mutedCol : textCol))
                g.DrawString(displaySearch, _searchFont, stb, textR, _leftFmt);

            if (_caretVisible && ease > 0.7f)
            {
                float cx = searchR.X + 36f + (string.IsNullOrEmpty(_searchQuery) ? 0f : g.MeasureString(_searchQuery, _searchFont, 420, StringFormat.GenericTypographic).Width + 2f);
                using var cpen = new Pen(Color.FromArgb((int)(230 * ease), accent), 1.6f);
                g.DrawLine(cpen, cx, searchR.Y + 9f, cx, searchR.Bottom - 9f);
            }

            if (!string.IsNullOrEmpty(_searchQuery))
            {
                var clrR = new RectangleF(searchR.Right - 28f, searchR.Y + 6f, 22f, 24f);
                bool clrHov = _hoveredId == "search-clear";
                using var cbr = new SolidBrush(clrHov ? textCol : mutedCol);
                g.DrawString("×", _titleFont, cbr, clrR, _centerFmt);
                _hits.Add(new HitBox
                {
                    Id = "search-clear",
                    Tooltip = "Clear search",
                    Bounds = clrR,
                    OnLeftClick = () => { _searchQuery = ""; _selectedIndex = 0; _scrollTarget = _scrollOffset = 0; RenderAndCommit(); }
                });
            }
            curY += 50f;
        }

        // 4. Header Row (Tabs: Pinned | All Apps)
        float headerY = curY;
        bool searching = !string.IsNullOrWhiteSpace(_searchQuery);
        string sectionTitle = searching ? "Search Results" : (_activeTab == "Pinned" ? "Pinned Apps" : "All Installed Apps");
        using (var ht = new SolidBrush(textCol))
            g.DrawString(sectionTitle, _titleFont, ht, px + 22f, headerY + 4f);

        if (!searching)
        {
            var tabAllR = new RectangleF(px + _panelW - 96f, headerY, 74f, 26f);
            var tabPinnedR = new RectangleF(tabAllR.X - 78f, headerY, 72f, 26f);
            DrawTabPill(g, tabPinnedR, "Pinned", _activeTab == "Pinned", _hoveredId == "tab-pinned", accent, textCol, mutedCol, ease);
            DrawTabPill(g, tabAllR, "All Apps", _activeTab == "All", _hoveredId == "tab-all", accent, textCol, mutedCol, ease);

            _hits.Add(new HitBox { Id = "tab-pinned", Bounds = tabPinnedR, OnLeftClick = () => { _activeTab = "Pinned"; _scrollOffset = _scrollTarget = 0; RenderAndCommit(); } });
            _hits.Add(new HitBox { Id = "tab-all", Bounds = tabAllR, OnLeftClick = () => { _activeTab = "All"; _scrollOffset = _scrollTarget = 0; RenderAndCommit(); } });
        }

        // 5. Content Viewport (Responsive Grid for Pinned, List for All Apps / Search)
        float footerReserve = _cfg.StartMenuShowFooter ? 76f : 18f;
        float contentTop = headerY + 36f;
        var contentR = new RectangleF(px + 16f, contentTop, _panelW - 32f, MathF.Max(120f, py + _panelH - footerReserve - contentTop));
        var apps = GetVisibleApps();

        g.SetClip(contentR);

        if (!searching && _activeTab == "Pinned")
        {
            if (apps.Count == 0)
            {
                _maxScroll = 0f;
                using var mb = new SolidBrush(mutedCol);
                g.DrawString("No pinned apps yet — right-click any app in All Apps to pin it.", _listFont, mb, contentR, _centerFmt);
            }
            else
            {
                int cols = Math.Clamp(_cfg.StartMenuColumns, 4, 7);
                const float gapX = 6f;
                const float gapY = 6f;
                float cellW = MathF.Floor((contentR.Width - 4f - gapX * (cols - 1)) / cols);
                const float cellH = 88f;
                int rows = (apps.Count + cols - 1) / cols;
                float totalH = rows * (cellH + gapY);
                _maxScroll = MathF.Max(0f, totalH - contentR.Height);

                for (int i = 0; i < apps.Count; i++)
                {
                    int col = i % cols;
                    int row = i / cols;
                    float cx = contentR.X + 2f + col * (cellW + gapX);
                    float cy = contentR.Y + row * (cellH + gapY) - _scrollOffset;
                    if (cy + cellH < contentR.Top || cy > contentR.Bottom) continue;

                    var app = apps[i];
                    var tileR = new RectangleF(cx, cy, cellW, cellH);
                    string hid = $"app:{i}";
                    bool isDragSrc = _isDragging && _dragStartIdx == i;
                    bool isDragDst = _isDragging && _dragHoverIdx == i && _dragHoverIdx != _dragStartIdx;
                    bool hov = !_isDragging && _hoveredId == hid;

                    if (isDragSrc)
                    {
                        using var tp = WonderTheme.RoundRect(tileR, 9f);
                        using var tpen = new Pen(Color.FromArgb((int)(95 * ease), accent), 1.2f) { DashStyle = DashStyle.Dash };
                        g.DrawPath(tpen, tp);
                    }
                    else if (hov || isDragDst)
                    {
                        using var tp = WonderTheme.RoundRect(tileR, 9f);
                        using var tb = new SolidBrush(Color.FromArgb((int)((isDragDst ? 44 : 32) * ease), accent));
                        using var tpen = new Pen(Color.FromArgb((int)((isDragDst ? 150 : 90) * ease), accent), 1f);
                        g.FillPath(tb, tp);
                        g.DrawPath(tpen, tp);
                    }

                    if (isDragDst)
                    {
                        float barX = _dragHoverIdx < _dragStartIdx ? tileR.X - 3.5f : tileR.Right + 0.5f;
                        using var barP = WonderTheme.RoundRect(new RectangleF(barX, tileR.Y + 10f, 3f, tileR.Height - 20f), 1.5f);
                        using var barB = new SolidBrush(Color.FromArgb((int)(245 * ease), accent));
                        g.FillPath(barB, barP);
                    }

                    var bmp = GetAppIcon(app);
                    float icoSz = hov ? 40f : 36f;
                    var icoR = new RectangleF(MathF.Round(cx + (cellW - icoSz) * 0.5f), MathF.Round(cy + 14f - (hov ? 1.5f : 0f)), icoSz, icoSz);
                    if (isDragSrc)
                    {
                        using var ia = new ImageAttributes();
                        ia.SetColorMatrix(new ColorMatrix { Matrix33 = 0.28f });
                        g.DrawImage(bmp, Rectangle.Round(icoR), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
                    }
                    else
                    {
                        g.DrawImage(bmp, icoR);
                    }

                    using (var nb = new SolidBrush(isDragSrc ? Color.FromArgb((int)(90 * ease), textCol) : textCol))
                        g.DrawString(app.Name, _itemFont, nb, new RectangleF(cx + 4f, cy + 58f, cellW - 8f, 22f), _centerFmt);

                    if (tileR.Top >= contentR.Top - 10 && tileR.Bottom <= contentR.Bottom + 10)
                    {
                        var captured = app;
                        _pinnedTiles.Add((i, tileR, captured));
                        _hits.Add(new HitBox
                        {
                            Id = hid,
                            Tooltip = $"{captured.Name}  •  Drag to reorder  •  Right-click for options",
                            Bounds = tileR,
                            OnLeftClick = () => LaunchAndClose(captured),
                            OnRightClick = () => ShowAppContextMenu(captured, new Point((int)(tileR.X + tileR.Width * 0.5f), (int)(tileR.Y + tileR.Height * 0.5f)), inPinnedGrid: true)
                        });
                    }
                }
            }
        }
        else
        {
            const float rowH = 42f;
            float totalH = apps.Count * rowH;
            _maxScroll = MathF.Max(0f, totalH - contentR.Height);

            if (apps.Count == 0)
            {
                string msg = _appsLoaded ? "No matching apps found." : "Loading installed apps...";
                using var mb = new SolidBrush(mutedCol);
                g.DrawString(msg, _listFont, mb, contentR, _centerFmt);
            }
            else
            {
                int first = Math.Max(0, (int)(_scrollOffset / rowH) - 1);
                int last = Math.Min(apps.Count - 1, (int)((_scrollOffset + contentR.Height) / rowH) + 1);

                for (int i = first; i <= last; i++)
                {
                    float ry = contentR.Y + i * rowH - _scrollOffset;
                    var rowR = new RectangleF(contentR.X + 2f, ry + 2f, contentR.Width - 10f, rowH - 4f);
                    var app = apps[i];
                    string hid = $"row:{i}";
                    bool hov = _hoveredId == hid || (searching && i == _selectedIndex);

                    if (hov)
                    {
                        using var rp = WonderTheme.RoundRect(rowR, 10f);
                        using var rb = new SolidBrush(Color.FromArgb((int)(36 * ease), accent));
                        using var rpen = new Pen(Color.FromArgb((int)(115 * ease), accent), 1f);
                        g.FillPath(rb, rp);
                        g.DrawPath(rpen, rp);
                    }

                    var bmp = GetAppIcon(app);
                    g.DrawImage(bmp, new RectangleF(rowR.X + 10f, rowR.Y + 6f, 26f, 26f));

                    using (var nb = new SolidBrush(textCol))
                        g.DrawString(app.Name, _listFont, nb, new RectangleF(rowR.X + 46f, rowR.Y, rowR.Width - 56f, rowR.Height), _leftFmt);

                    var captured = app;
                    _hits.Add(new HitBox
                    {
                        Id = hid,
                        Tooltip = $"{captured.Name}  •  Right-click for options",
                        Bounds = RectangleF.Intersect(rowR, contentR),
                        OnLeftClick = () => LaunchAndClose(captured),
                        OnRightClick = () => ShowAppContextMenu(captured, new Point((int)(rowR.X + 120), (int)(rowR.Y + 18)), inPinnedGrid: false)
                    });
                }

                // Sleek thin scrollbar thumb
                if (_maxScroll > 1f)
                {
                    float thumbH = MathF.Max(28f, contentR.Height * (contentR.Height / totalH));
                    float thumbY = contentR.Y + (_scrollOffset / _maxScroll) * (contentR.Height - thumbH);
                    using var sbp = WonderTheme.RoundRect(new RectangleF(contentR.Right - 4.5f, thumbY, 3.5f, thumbH), 2f);
                    using var sbbr = new SolidBrush(Color.FromArgb((int)(120 * ease), accent));
                    g.FillPath(sbbr, sbp);
                }
            }
        }

        g.ResetClip();

        // 6. Optional Footer Bar (User + Quick Folders + Power Actions)
        if (_cfg.StartMenuShowFooter)
        {
            float footY = py + _panelH - 64f;
            using (var sep = new Pen(Color.FromArgb((int)(55 * ease), bdBase), 1f))
                g.DrawLine(sep, px + 18f, footY, px + _panelW - 18f, footY);

            string user = Environment.UserName;
            string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();
            var avR = new RectangleF(px + 20f, footY + 14f, 34f, 34f);
            using (var avb = new SolidBrush(Color.FromArgb((int)(42 * ease), accent))) g.FillEllipse(avb, avR);
            using (var avp = new Pen(Color.FromArgb((int)(180 * ease), accent), 1.3f)) g.DrawEllipse(avp, avR);
            using (var avt = new SolidBrush(Color.FromArgb((int)(255 * ease), accent))) g.DrawString(initial, _avatarFont, avt, avR, _centerFmt);

            using (var ub = new SolidBrush(textCol))
                g.DrawString(user, _listFont, ub, px + 62f, footY + 14f);
            using (var hb = new SolidBrush(mutedCol))
                g.DrawString(string.IsNullOrEmpty(_footerHint) ? "Wonder Start" : _footerHint, _subFont, hb, px + 62f, footY + 32f);

            (string id, string tip, bool danger, Action act)[] footBtns =
            [
                ("f-files",    "File Explorer", false, () => TryStart("explorer.exe", "")),
                ("f-settings", "Settings",      false, () => TryStart("ms-settings:", "")),
                ("f-term",     "Terminal",      false, () => TryStart("wt.exe", "")),
                ("f-lock",     "Lock PC",       false, () => LockWorkStation()),
                ("f-sleep",    "Sleep",         false, () => SetSuspendState(false, false, false)),
                ("f-restart",  "Restart",       false, () => TryStart("shutdown.exe", "/r /t 0")),
                ("f-shut",     "Shut Down",     true,  () => TryStart("shutdown.exe", "/s /t 0"))
            ];

            float btnSz = 32f;
            float btnGap = 6f;
            float bx = px + _panelW - 20f - (footBtns.Length * btnSz + (footBtns.Length - 1) * btnGap);
            float by = footY + 15f;

            foreach (var (id, tip, danger, act) in footBtns)
            {
                var br = new RectangleF(bx, by, btnSz, btnSz);
                bool hov = _hoveredId == id;
                Color col = danger
                    ? (hov ? Color.FromArgb((int)(255 * ease), 252, 165, 165) : Color.FromArgb((int)(210 * ease), 248, 113, 113))
                    : (hov ? Color.FromArgb((int)(255 * ease), accent) : mutedCol);

                using (var bp = WonderTheme.RoundRect(br, 6f))
                {
                    Color fill = hov
                        ? (danger ? Color.FromArgb((int)(55 * ease), 240, 72, 72) : Color.FromArgb((int)(38 * ease), accent))
                        : Color.FromArgb((int)(18 * ease), 255, 255, 255);
                    using var fb = new SolidBrush(fill);
                    g.FillPath(fb, bp);
                    if (hov)
                    {
                        using var fpen = new Pen(Color.FromArgb((int)(120 * ease), danger ? Color.FromArgb(248, 113, 113) : accent), 1f);
                        g.DrawPath(fpen, bp);
                    }
                }

                DrawFooterGlyph(g, id, new RectangleF(br.X + 9f, br.Y + 9f, 14f, 14f), col);

                var capturedAct = act;
                _hits.Add(new HitBox
                {
                    Id = id,
                    Tooltip = tip,
                    Bounds = br,
                    OnLeftClick = () => { Close(); try { capturedAct(); } catch { } }
                });
                bx += btnSz + btnGap;
            }
        }

        // Floating drag ghost tile on top of everything
        if (_isDragging && _dragApp != null)
        {
            var ghostR = new RectangleF(_dragCurrPt.X - 44f, _dragCurrPt.Y - 44f, 88f, 88f);
            using (var gp = WonderTheme.RoundRect(ghostR, 10f))
            {
                using var gbg = new SolidBrush(Color.FromArgb(220, bgBase));
                using var gbd = new Pen(Color.FromArgb(215, accent), 1.4f);
                g.FillPath(gbg, gp);
                g.DrawPath(gbd, gp);
            }
            var gBmp = GetAppIcon(_dragApp);
            g.DrawImage(gBmp, new RectangleF(MathF.Round(ghostR.X + 24f), MathF.Round(ghostR.Y + 12f), 40f, 40f));
            using var gtb = new SolidBrush(textCol);
            g.DrawString(_dragApp.Name, _itemFont, gtb, new RectangleF(ghostR.X + 4f, ghostR.Y + 56f, ghostR.Width - 8f, 22f), _centerFmt);
        }

        // Commit layered surface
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

    private void DrawTabPill(Graphics g, RectangleF r, string label, bool active, bool hov, Color accent, Color text, Color muted, float ease)
    {
        using var p = WonderTheme.RoundRect(r, 8f);
        if (active || hov)
        {
            using var br = new SolidBrush(Color.FromArgb((int)((active ? 44 : 22) * ease), accent));
            g.FillPath(br, p);
        }
        if (active)
        {
            using var pen = new Pen(Color.FromArgb((int)(140 * ease), accent), 1f);
            g.DrawPath(pen, p);
        }
        using var tb = new SolidBrush(active ? Color.FromArgb((int)(255 * ease), accent) : (hov ? text : muted));
        g.DrawString(label, _itemFont, tb, r, _centerFmt);
    }

    private static void DrawSearchGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawEllipse(pen, x, y, 10f, 10f);
        g.DrawLine(pen, x + 8.5f, y + 8.5f, x + 13f, y + 13f);
    }

    private static void DrawFooterGlyph(Graphics g, string id, RectangleF r, Color c)
    {
        using var pen = new Pen(c, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;

        switch (id)
        {
            case "f-files":
                g.DrawLines(pen, [new PointF(r.X + 1, r.Y + 3), new PointF(r.X + 5, r.Y + 3), new PointF(r.X + 6.5f, r.Y + 5), new PointF(r.Right - 1, r.Y + 5), new PointF(r.Right - 1, r.Bottom - 2), new PointF(r.X + 1, r.Bottom - 2), new PointF(r.X + 1, r.Y + 3)]);
                break;
            case "f-settings":
                g.DrawEllipse(pen, cx - 2.6f, cy - 2.6f, 5.2f, 5.2f);
                g.DrawEllipse(pen, cx - 5.5f, cy - 5.5f, 11f, 11f);
                break;
            case "f-term":
                g.DrawRectangle(pen, r.X + 1, r.Y + 2, 12, 10);
                g.DrawLines(pen, [new PointF(r.X + 3.5f, r.Y + 5), new PointF(r.X + 6f, cy), new PointF(r.X + 3.5f, r.Y + 9)]);
                g.DrawLine(pen, r.X + 7.5f, r.Y + 9, r.X + 10.5f, r.Y + 9);
                break;
            case "f-lock":
                g.DrawArc(pen, cx - 3.2f, r.Y + 1, 6.4f, 6.4f, 180, 180);
                g.DrawRectangle(pen, cx - 4.8f, r.Y + 5.5f, 9.6f, 7f);
                break;
            case "f-sleep":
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
            case "f-restart":
                g.DrawArc(pen, r.X + 1.5f, r.Y + 1.5f, 11, 11, 35, 285);
                g.DrawLine(pen, r.Right - 2.5f, r.Y + 2, r.Right - 1.5f, r.Y + 5.5f);
                g.DrawLine(pen, r.Right - 5f, r.Y + 5, r.Right - 1.5f, r.Y + 5.5f);
                break;
            case "f-shut":
                g.DrawArc(pen, r.X + 1.5f, r.Y + 2, 11, 11, -55, 290);
                g.DrawLine(pen, cx, r.Y + 0.8f, cx, cy + 0.5f);
                break;
        }
    }

    private void LaunchAndClose(DisplayApp app)
    {
        Close();
        DockWindowTracker.LaunchApp(app.TargetPath, app.Arguments, app.IconPath, app.ProcessName);
    }

    private void ShowAppContextMenu(DisplayApp app, Point pt, bool inPinnedGrid = false)
    {
        bool pinnedStart = IsPinnedToStart(app.Name, app.TargetPath);
        bool pinnedDock = IsPinnedToDock(app.Name, app.TargetPath);

        var entries = new List<WonderMenuEntry>
        {
            new(app.Name, IsHeader: true),
            new("", IsSeparator: true),
            new("Open", () => LaunchAndClose(app)),
            new("Run as Administrator", () =>
            {
                Close();
                try
                {
                    Process.Start(new ProcessStartInfo(app.TargetPath, app.Arguments)
                    {
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                }
                catch { }
            }),
            new("", IsSeparator: true),
            new(pinnedStart ? "Unpin from Start Menu" : "Pin to Start Menu", () => TogglePinToStart(app), IsDanger: pinnedStart)
        };

        if (inPinnedGrid && pinnedStart)
        {
            entries.Add(new("Move Left", () => { _onMoveStartApp(app.TargetPath, -1); RenderAndCommit(); }));
            entries.Add(new("Move Right", () => { _onMoveStartApp(app.TargetPath, 1); RenderAndCommit(); }));
        }

        entries.Add(new(pinnedDock ? "Unpin from Dock" : "Pin to Dock", () =>
        {
            if (pinnedDock)
            {
                _onUnpinDockApp(app.TargetPath);
            }
            else
            {
                _onPinDockApp(new DockPinnedApp
                {
                    Name = app.Name,
                    TargetPath = app.TargetPath,
                    ProcessName = app.ProcessName,
                    IconPath = app.IconPath,
                    Arguments = app.Arguments
                });
            }
            RenderAndCommit();
        }));

        if (File.Exists(app.TargetPath))
        {
            entries.Add(new("", IsSeparator: true));
            entries.Add(new("Open File Location", () => TryStart("explorer.exe", $"/select,\"{app.TargetPath}\"")));
        }

        _menuOpen = true;
        WonderContextMenu.ShowMenu(entries, PointToScreen(pt), onClosed: () =>
        {
            _menuOpen = false;
            if (!IsDisposed) Activate();
        });
    }

    private static void TryStart(string file, string args)
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, CreateNoWindow = true }); }
        catch { }
    }

    private void DisposeSurface()
    {
        _surfaceGfx?.Dispose();
        _surfaceGfx = null;
        _surfaceBmp?.Dispose();
        _surfaceBmp = null;
        if (_hdcMem != IntPtr.Zero)
        {
            if (_hOldBmp != IntPtr.Zero) Win32.SelectObject(_hdcMem, _hOldBmp);
            if (_hDib != IntPtr.Zero) Win32.DeleteObject(_hDib);
            Win32.DeleteDC(_hdcMem);
            _hdcMem = _hDib = _hOldBmp = _pBits = IntPtr.Zero;
        }
    }

    private void CreateSurface(int w, int h)
    {
        DisposeSurface();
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
            _caretTimer.Stop();
            _caretTimer.Dispose();

            foreach (var bmp in _localIcons.Values) bmp.Dispose();
            _localIcons.Clear();

            _titleFont.Dispose();
            _searchFont.Dispose();
            _itemFont.Dispose();
            _listFont.Dispose();
            _subFont.Dispose();
            _avatarFont.Dispose();
            _centerFmt.Dispose();
            _leftFmt.Dispose();

            DisposeSurface();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}

/// <summary>
/// Low-level keyboard hook (WH_KEYBOARD_LL) that intercepts standalone VK_LWIN / VK_RWIN
/// press+release without interfering with Win+E, Win+R, Win+Shift+S, Win+Tab, or any other Win chord.
/// </summary>
internal sealed class WinKeyInterceptor : IDisposable
{
    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    // Permanently rooted static delegate so GC can NEVER collect the native WH_KEYBOARD_LL callback
    private static readonly LowLevelKeyboardProc _staticProc = StaticHookCallback;
    private static IntPtr _staticHookId;
    private static volatile WinKeyInterceptor? _active;

    private readonly Action _onStandaloneWinKey;
    private bool _winDown;
    private bool _otherKeyPressed;

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;
    private const ushort VK_MASK = 0xE8;
    private const int LLKHF_INJECTED = 0x10;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    public WinKeyInterceptor(Action onStandaloneWinKey)
    {
        _onStandaloneWinKey = onStandaloneWinKey;
        if (_staticHookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_staticHookId);
            _staticHookId = IntPtr.Zero;
        }
        _active = this;
        _staticHookId = SetWindowsHookExW(WH_KEYBOARD_LL, _staticProc, IntPtr.Zero, 0);
    }

    private static IntPtr StaticHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        var inst = _active;
        if (inst != null && nCode >= 0)
            return inst.HookCallback(nCode, wParam, lParam);
        return CallNextHookEx(_staticHookId, nCode, wParam, lParam);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        int vk = Marshal.ReadInt32(lParam);
        int flags = Marshal.ReadInt32(lParam, 8);
        int msg = wParam.ToInt32();

        // Ignore our own injected mask key and synthetic events
        if (vk == VK_MASK || (flags & LLKHF_INJECTED) != 0)
            return CallNextHookEx(_staticHookId, nCode, wParam, lParam);

        bool isWin = vk == VK_LWIN || vk == VK_RWIN;

        if (isWin && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN))
        {
            if (!_winDown) { _winDown = true; _otherKeyPressed = false; }
        }
        else if (isWin && (msg == WM_KEYUP || msg == WM_SYSKEYUP))
        {
            bool standalone = _winDown && !_otherKeyPressed;
            _winDown = false;
            _otherKeyPressed = false;
            if (standalone)
            {
                // Inject unassigned mask key BEFORE letting real Win key-up pass through:
                // Explorer cancels native Start Menu AND Windows kernel cleanly releases Win key!
                SendMaskKey();
                _onStandaloneWinKey();
            }
        }
        else if (_winDown && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN))
        {
            _otherKeyPressed = true;
        }
        return CallNextHookEx(_staticHookId, nCode, wParam, lParam);
    }

    private static void SendMaskKey()
    {
        var inputs = new INPUT[2];
        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].u.ki.wVk = VK_MASK;
        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].u.ki.wVk = VK_MASK;
        inputs[1].u.ki.dwFlags = KEYEVENTF_KEYUP;
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        if (ReferenceEquals(_active, this))
        {
            _active = null;
            if (_staticHookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_staticHookId);
                _staticHookId = IntPtr.Zero;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
}
