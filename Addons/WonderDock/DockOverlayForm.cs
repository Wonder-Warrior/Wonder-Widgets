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
/// Interactive per-pixel alpha layered Dock overlay with macOS parabolic wave magnification,
/// pop-up lift, click launch bounce, floating hover tooltips, running dots, instance counters,
/// and smooth edge auto-hide.
/// </summary>
internal sealed unsafe class DockOverlayForm : Form
{
    private readonly DockWindowTracker _tracker;
    private readonly Action<DockPinnedApp> _onPinApp;
    private readonly Action<string> _onUnpinApp;
    private readonly Action _onOpenSettings;

    private WonderDockConfig _cfg;
    private readonly List<DockItemModel> _items = [];
    private readonly Dictionary<string, DockItemModel> _itemByKey = new(StringComparer.OrdinalIgnoreCase);

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;
    private int _surfW, _surfH;

    private readonly System.Windows.Forms.Timer _tickTimer;
    private long _lastFrameTs = Stopwatch.GetTimestamp();
    private long _lastWindowPollTick;
    private long _lastOverlapPollTick;
    private long _edgeEnterTick;
    private long _hoverLeaveTick;

    private float _revealProgress = 1f;
    private bool _wantVisible = true;
    private bool _overlappedByWindow;
    private bool _cursorInDock;
    private bool _menuOpen;
    private Point _lastCursorLocal;
    private int _hoveredIndex = -1;
    private float _tooltipAlpha;
    private string _tooltipText = "";
    private float _tooltipX, _tooltipY;
    private RectangleF _pillBounds;

    private readonly Font _tooltipFont = new("Segoe UI Semibold", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _badgeFont = new("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly StringFormat _centerFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
    private ImageAttributes? _filterAttr;
    private string _filterKey = "";
    private string _lastIdleRenderKey = "";

    public DockOverlayForm(
        WonderDockConfig cfg,
        DockWindowTracker tracker,
        Action<DockPinnedApp> onPinApp,
        Action<string> onUnpinApp,
        Action onOpenSettings)
    {
        _cfg = cfg;
        _tracker = tracker;
        _onPinApp = onPinApp;
        _onUnpinApp = onUnpinApp;
        _onOpenSettings = onOpenSettings;

        Text = "Wonder Widgets - Dock";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;

        _tickTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _tickTimer.Tick += OnTick;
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
        RebuildSurfaceBounds();
        RefreshItemsFromWindows();
        _wantVisible = _cfg.HideMode != "Always";
        _revealProgress = _wantVisible ? 1f : 0f;
        _lastFrameTs = Stopwatch.GetTimestamp();
        RenderAndCommit(force: true);
        _tickTimer.Start();
    }

    public void UpdateConfig(WonderDockConfig cfg)
    {
        _cfg = cfg;
        _filterKey = "";
        _lastIdleRenderKey = "";
        _tracker.SetWindowsTaskbarHidden(_cfg.HideWindowsTaskbar);
        RebuildSurfaceBounds();
        RefreshItemsFromWindows();
        if (_cfg.HideMode == "Never")
            _wantVisible = true;
        RenderAndCommit(force: true);
        if (_tickTimer.Interval != 16) _tickTimer.Interval = 16;
    }

    private bool IsVertical => _cfg.Position is "Left" or "Right";

    private Rectangle GetOverlayBounds()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        int baseSz = Math.Clamp(_cfg.IconSize, 28, 68);
        int zoomSz = _cfg.EnableMagnification ? Math.Max(baseSz, Math.Clamp(_cfg.ZoomSize, 44, 108)) : baseSz;
        int lift = _cfg.EnableMagnification ? Math.Clamp(_cfg.PopLiftPx, 0, 32) : 0;
        int pad = Math.Clamp(_cfg.Padding, 4, 20);
        int margin = Math.Clamp(_cfg.EdgeMargin, 0, 32);
        int depth = margin + pad * 2 + zoomSz + lift + 42; // extra headroom for pop-up + tooltip

        return _cfg.Position switch
        {
            "Top"   => new Rectangle(scr.Left, scr.Top, scr.Width, Math.Min(scr.Height / 2, depth)),
            "Left"  => new Rectangle(scr.Left, scr.Top, Math.Min(scr.Width / 2, depth + 60), scr.Height),
            "Right" => new Rectangle(scr.Right - Math.Min(scr.Width / 2, depth + 60), scr.Top, Math.Min(scr.Width / 2, depth + 60), scr.Height),
            _       => new Rectangle(scr.Left, scr.Bottom - Math.Min(scr.Height / 2, depth), scr.Width, Math.Min(scr.Height / 2, depth))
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
        int band = Math.Clamp(_cfg.IconSize, 28, 68) + Math.Clamp(_cfg.Padding, 4, 20) * 2 + Math.Clamp(_cfg.EdgeMargin, 0, 32);
        return _cfg.Position switch
        {
            "Top"   => new Rectangle(scr.Left + 80, scr.Top, Math.Max(200, scr.Width - 160), band),
            "Left"  => new Rectangle(scr.Left, scr.Top + 80, band, Math.Max(200, scr.Height - 160)),
            "Right" => new Rectangle(scr.Right - band, scr.Top + 80, band, Math.Max(200, scr.Height - 160)),
            _       => new Rectangle(scr.Left + 80, scr.Bottom - band, Math.Max(200, scr.Width - 160), band)
        };
    }

    private void RebuildSurfaceBounds()
    {
        var b = GetOverlayBounds();
        if (b.Width != _surfW || b.Height != _surfH || _surfaceGfx == null)
            CreateSurface(b.Width, b.Height);
        Location = b.Location;
        Size = b.Size;
        if (IsHandleCreated)
            Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
    }

    private void RefreshItemsFromWindows()
    {
        var running = _tracker.SnapshotRunningWindows(IsHandleCreated ? Handle : IntPtr.Zero);
        var byProc = new Dictionary<string, List<DockWindowTracker.RunningWindowInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in running)
        {
            if (!byProc.TryGetValue(w.ProcessName, out var grp))
            {
                grp = [];
                byProc[w.ProcessName] = grp;
            }
            grp.Add(w);
        }

        var nextItems = new List<DockItemModel>();
        var consumedProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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

        // 1. Start Menu button
        if (_cfg.ShowStartButton)
        {
            var start = ReuseOrCreate("__start__", DockEntryKind.StartButton);
            start.DisplayName = "Start";
            start.IsPinned = true;
            start.IsRunning = false;
            start.IsFocused = false;
            start.WindowCount = 0;
            nextItems.Add(start);
        }

        // 2. Pinned Apps
        foreach (var pin in _cfg.PinnedApps)
        {
            string key = $"pin:{pin.TargetPath}|{pin.Name}";
            var item = ReuseOrCreate(key, DockEntryKind.PinnedApp);
            item.DisplayName = string.IsNullOrWhiteSpace(pin.Name) ? pin.ProcessName : pin.Name;
            item.ProcessName = pin.ProcessName;
            item.LaunchPath = pin.TargetPath;
            item.LaunchArgs = pin.Arguments;
            item.IconPath = string.IsNullOrWhiteSpace(pin.IconPath) ? pin.TargetPath : pin.IconPath;
            item.IsPinned = true;

            if (!string.IsNullOrWhiteSpace(pin.ProcessName) && byProc.TryGetValue(pin.ProcessName, out var matched))
            {
                consumedProcs.Add(pin.ProcessName);
                item.IsRunning = true;
                item.IsFocused = matched.Any(x => x.IsFocused);
                item.WindowCount = matched.Count;
                foreach (var mw in matched) item.Windows.Add(mw.Hwnd);
                if (string.IsNullOrWhiteSpace(item.IconPath) && !string.IsNullOrWhiteSpace(matched[0].ExePath))
                    item.IconPath = matched[0].ExePath;
            }
            else
            {
                item.IsRunning = false;
                item.IsFocused = false;
                item.WindowCount = 0;
            }
            nextItems.Add(item);
        }

        // 3. Running Unpinned Apps (temporal items)
        if (_cfg.ShowRunningApps)
        {
            var tempApps = new List<DockItemModel>();
            foreach (var (proc, wins) in byProc)
            {
                if (consumedProcs.Contains(proc)) continue;
                string key = $"run:{proc}";
                var item = ReuseOrCreate(key, DockEntryKind.RunningApp);
                item.DisplayName = FormatFriendlyName(proc, wins[0].Title);
                item.ProcessName = proc;
                item.LaunchPath = wins[0].ExePath;
                item.LaunchArgs = "";
                item.IconPath = wins[0].ExePath;
                item.IsPinned = false;
                item.IsRunning = true;
                item.IsFocused = wins.Any(x => x.IsFocused);
                item.WindowCount = wins.Count;
                foreach (var mw in wins) item.Windows.Add(mw.Hwnd);
                tempApps.Add(item);
            }

            if (tempApps.Count > 0)
            {
                if (_cfg.SeparateRunningApps && nextItems.Count > 0)
                    nextItems.Add(new DockItemModel { Key = "__sep__", Kind = DockEntryKind.Separator });
                nextItems.AddRange(tempApps);
            }
        }

        _items.Clear();
        _items.AddRange(nextItems);

        // Trim stale keys from animation cache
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
        if (!string.IsNullOrWhiteSpace(proc))
            return char.ToUpperInvariant(proc[0]) + proc[1..];
        return title.Length > 24 ? title[..24] + "…" : title;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;

        long nowTick = Environment.TickCount64;
        long nowTs = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((nowTs - _lastFrameTs) / (double)Stopwatch.Frequency), 0.004f, 0.05f);
        _lastFrameTs = nowTs;

        // 1. Poll running windows every 500ms
        if (nowTick - _lastWindowPollTick >= 500)
        {
            _lastWindowPollTick = nowTick;
            RefreshItemsFromWindows();
        }

        // 2. Check cursor position for hover & edge reveal
        Point cursorScreen = Cursor.Position;
        Point local = new(cursorScreen.X - Left, cursorScreen.Y - Top);
        _lastCursorLocal = local;

        bool inEdge = GetEdgeTriggerRect().Contains(cursorScreen);
        RectangleF hoverZone = _pillBounds.IsEmpty
            ? RectangleF.Empty
            : RectangleF.Inflate(_pillBounds, 14f, 26f);
        bool overDockNow = _revealProgress > 0.25f && hoverZone.Contains(local);
        _cursorInDock = overDockNow || _menuOpen;

        // 3. Auto-hide evaluation (Never | OnOverlap | Always)
        if (_cfg.HideMode == "Never")
        {
            _wantVisible = true;
        }
        else
        {
            if (_cfg.HideMode == "OnOverlap" && nowTick - _lastOverlapPollTick >= 450)
            {
                _lastOverlapPollTick = nowTick;
                _overlappedByWindow = _tracker.IsAnyWindowOverlappingEdge(Handle, GetOverlapCheckBand());
            }

            bool shouldAutoHide = _cfg.HideMode == "Always" || _overlappedByWindow;
            if (!shouldAutoHide)
            {
                _wantVisible = true;
                _hoverLeaveTick = 0;
            }
            else if (_cursorInDock)
            {
                _wantVisible = true;
                _hoverLeaveTick = 0;
            }
            else if (inEdge)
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

        // 4. Smooth slide reveal spring
        float targetReveal = _wantVisible ? 1f : 0f;
        float revealRate = _wantVisible ? 11.5f : 9.0f;
        _revealProgress += (targetReveal - _revealProgress) * (1f - MathF.Exp(-revealRate * dt));
        if (MathF.Abs(targetReveal - _revealProgress) < 0.004f)
            _revealProgress = targetReveal;

        // 5. macOS Parabolic Wave Magnification & Launch Bounce Physics
        bool animating = UpdateIconPhysics(dt, local, overDockNow && !_menuOpen);
        bool sliding = _revealProgress > 0f && _revealProgress < 1f;
        bool activeAnim = animating || sliding || overDockNow || _tooltipAlpha > 0.01f;

        // 6. Dynamic timer pacing (60 FPS during wave/slide, low-CPU idle otherwise)
        int wantInterval = activeAnim ? 16 : (_revealProgress <= 0.001f ? 120 : 400);
        if (_tickTimer.Interval != wantInterval)
            _tickTimer.Interval = wantInterval;

        RenderAndCommit(force: activeAnim);
    }

    private bool UpdateIconPhysics(float dt, Point localCursor, bool hovering)
    {
        float baseSz = Math.Clamp(_cfg.IconSize, 28, 68);
        float zoomSz = _cfg.EnableMagnification ? Math.Max(baseSz, Math.Clamp(_cfg.ZoomSize, 44, 108)) : baseSz;
        float maxLift = _cfg.EnableMagnification ? Math.Clamp(_cfg.PopLiftPx, 0, 32) : 0f;
        float waveRad = Math.Clamp(_cfg.WaveRadius, 1.2f, 4.0f);
        float spacing = Math.Clamp(_cfg.ItemSpacing, 2, 20);
        float slotPitch = baseSz + spacing;

        bool anyMoving = false;
        int newHovered = -1;
        float bestHoverDist = float.MaxValue;

        // Compute base rest centers so wave magnification is rock-solid with zero feedback oscillation
        int interactiveCount = _items.Count(x => x.Kind != DockEntryKind.Separator);
        int sepCount = _items.Count - interactiveCount;
        float sepW = 14f;
        float totalRestSpan = interactiveCount * baseSz + sepCount * sepW + Math.Max(0, _items.Count - 1) * spacing;
        float axisCenter = IsVertical ? _surfH * 0.5f : _surfW * 0.5f;
        float restCursor = axisCenter - totalRestSpan * 0.5f;

        float cursorAxis = IsVertical ? localCursor.Y : localCursor.X;
        float smooth = 1f - MathF.Exp(-19f * dt);

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.Kind == DockEntryKind.Separator)
            {
                restCursor += sepW + spacing;
                continue;
            }

            float restCenter = restCursor + baseSz * 0.5f;
            restCursor += baseSz + spacing;

            float wave = 0f;
            if (hovering)
            {
                // Use current animated hit center for accurate hover targeting, blended with rest center for stable wave
                float dist = MathF.Abs(cursorAxis - restCenter);
                float norm = dist / MathF.Max(20f, waveRad * slotPitch);
                if (norm < 1f)
                {
                    // Classic macOS smooth raised-cosine bell curve
                    wave = 0.5f * (1f + MathF.Cos(norm * MathF.PI));
                }

                if (item.LastHitRect.Contains(localCursor))
                {
                    float hitDist = MathF.Abs(cursorAxis - (IsVertical ? item.LastHitRect.Y + item.LastHitRect.Height * 0.5f : item.LastHitRect.X + item.LastHitRect.Width * 0.5f));
                    if (hitDist < bestHoverDist)
                    {
                        bestHoverDist = hitDist;
                        newHovered = i;
                    }
                }
            }

            float targetSz = baseSz + (zoomSz - baseSz) * wave;
            float targetLift = maxLift * wave;
            float targetGlow = (i == newHovered) ? 1f : wave * 0.35f;

            if (item.CurrentSize <= 1f) item.CurrentSize = baseSz;
            item.CurrentSize += (targetSz - item.CurrentSize) * smooth;
            item.CurrentLift += (targetLift - item.CurrentLift) * smooth;
            item.HoverGlow += (targetGlow - item.HoverGlow) * smooth;

            if (MathF.Abs(targetSz - item.CurrentSize) > 0.12f || MathF.Abs(targetLift - item.CurrentLift) > 0.08f)
                anyMoving = true;
            else
            {
                item.CurrentSize = targetSz;
                item.CurrentLift = targetLift;
            }

            // macOS click launch bounce (2 crisp damped hops over ~0.75s)
            if (item.BouncePhase > 0f)
            {
                item.BouncePhase = MathF.Max(0f, item.BouncePhase - dt * 1.35f);
                anyMoving = true;
            }
        }

        _hoveredIndex = newHovered;

        // Smooth floating tooltip alpha
        float targetTip = (_cfg.ShowTooltips && _hoveredIndex >= 0 && _revealProgress > 0.85f) ? 1f : 0f;
        _tooltipAlpha += (targetTip - _tooltipAlpha) * (1f - MathF.Exp(-16f * dt));
        if (MathF.Abs(targetTip - _tooltipAlpha) > 0.01f) anyMoving = true;
        else _tooltipAlpha = targetTip;

        if (_hoveredIndex >= 0 && _hoveredIndex < _items.Count)
            _tooltipText = _items[_hoveredIndex].DisplayName;

        return anyMoving;
    }

    private void RenderAndCommit(bool force)
    {
        if (_surfaceGfx == null || _pBits == IntPtr.Zero || !IsHandleCreated) return;

        if (!force)
        {
            var sb = new System.Text.StringBuilder(128);
            sb.Append((int)(_revealProgress * 100)).Append('|').Append(_items.Count).Append('|');
            foreach (var it in _items)
                sb.Append(it.Key).Append(':').Append(it.IsRunning ? '1' : '0').Append(it.IsFocused ? 'F' : 'n').Append(it.WindowCount).Append(',');
            string key = sb.ToString();
            if (key == _lastIdleRenderKey) return;
            _lastIdleRenderKey = key;
        }
        else
        {
            _lastIdleRenderKey = "";
        }

        new Span<byte>((void*)_pBits, _surfW * _surfH * 4).Clear();

        if (_revealProgress > 0.005f && _items.Count > 0)
            DrawDock(_surfaceGfx);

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

    private void DrawDock(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        float baseSz = Math.Clamp(_cfg.IconSize, 28, 68);
        float spacing = Math.Clamp(_cfg.ItemSpacing, 2, 20);
        float pad = Math.Clamp(_cfg.Padding, 4, 20);
        float margin = Math.Clamp(_cfg.EdgeMargin, 0, 32);
        float sepSpan = 14f;

        // Compute total animated span along the dock's main axis
        float contentSpan = 0f;
        for (int i = 0; i < _items.Count; i++)
        {
            if (i > 0) contentSpan += spacing;
            contentSpan += _items[i].Kind == DockEntryKind.Separator ? sepSpan : _items[i].CurrentSize;
        }

        float easedReveal = 1f - MathF.Pow(1f - _revealProgress, 3f);
        float pillCross = baseSz + pad * 2f + (_cfg.ShowRunningDots ? 6f : 0f);
        float slideDist = (1f - easedReveal) * (pillCross + margin + 18f);

        bool fullWidth = _cfg.DockMode == "Full Width";
        float pillW, pillH, pillX, pillY;

        if (!IsVertical)
        {
            pillW = fullWidth ? (_surfW - margin * 2f) : MathF.Min(_surfW - 16f, contentSpan + pad * 2.4f);
            pillH = pillCross;
            pillX = (_surfW - pillW) * 0.5f;
            pillY = _cfg.Position == "Top"
                ? (margin - slideDist)
                : (_surfH - margin - pillH + slideDist);
        }
        else
        {
            pillW = pillCross;
            pillH = fullWidth ? (_surfH - margin * 2f) : MathF.Min(_surfH - 16f, contentSpan + pad * 2.4f);
            pillY = (_surfH - pillH) * 0.5f;
            pillX = _cfg.Position == "Left"
                ? (margin - slideDist)
                : (_surfW - margin - pillW + slideDist);
        }

        _pillBounds = new RectangleF(pillX, pillY, pillW, pillH);
        float rad = fullWidth ? Math.Clamp(_cfg.CornerRadius, 0, 16) : MathF.Min(Math.Clamp(_cfg.CornerRadius, 0, 36), MathF.Min(pillW, pillH) * 0.5f);

        // 1. Soft multi-layer ambient drop shadow
        int bgOp = Math.Clamp(_cfg.BgOpacity, 40, 250);
        for (int s = 3; s >= 1; s--)
        {
            float sp = s * 3.0f;
            int sa = Math.Clamp((int)(28 * easedReveal * (1f - s / 4.2f)), 2, 34);
            var sr = new RectangleF(pillX - sp, pillY - sp + 2f, pillW + sp * 2f, pillH + sp * 2f);
            using var spath = WonderTheme.RoundRect(sr, rad + sp * 0.5f);
            using var sbr = new SolidBrush(Color.FromArgb(sa, 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        // 2. Frosted dark glass pill body + top specular sheen + crisp border
        Color bgCol = WonderTheme.FromHex(_cfg.BgColor, (int)(bgOp * easedReveal));
        Color bdCol = WonderTheme.FromHex(_cfg.BorderColor, (int)(Math.Clamp(_cfg.BorderOpacity, 0, 255) * easedReveal));
        Color accentCol = WonderTheme.FromHex(_cfg.AccentColor, 255);
        Color indCol = WonderTheme.FromHex(_cfg.IndicatorColor, 255);

        using (var pillPath = WonderTheme.RoundRect(_pillBounds, rad))
        {
            using (var fillBr = new SolidBrush(bgCol))
                g.FillPath(fillBr, pillPath);

            // Subtle Apple/Seelen glass top sheen
            using (var sheenBr = new LinearGradientBrush(_pillBounds,
                Color.FromArgb((int)(24 * easedReveal), 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255), 90f))
                g.FillPath(sheenBr, pillPath);

            if (bdCol.A > 2)
            {
                using var bdPen = new Pen(bdCol, 1.15f);
                g.DrawPath(bdPen, pillPath);
            }
        }

        // 3. Layout & Draw Dock Items (with MacBook pop-up lift & bounce!)
        float cursor = (IsVertical ? (pillY + (pillH - contentSpan) * 0.5f) : (pillX + (pillW - contentSpan) * 0.5f));
        var filterAttr = GetIconFilterAttributes();

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.Kind == DockEntryKind.Separator)
            {
                using var sepPen = new Pen(Color.FromArgb((int)(75 * easedReveal), 255, 255, 255), 1.2f);
                if (!IsVertical)
                {
                    float sx = cursor + sepSpan * 0.5f;
                    g.DrawLine(sepPen, sx, pillY + pad + 4f, sx, pillY + pillH - pad - 4f);
                }
                else
                {
                    float sy = cursor + sepSpan * 0.5f;
                    g.DrawLine(sepPen, pillX + pad + 4f, sy, pillX + pillW - pad - 4f, sy);
                }
                cursor += sepSpan + spacing;
                continue;
            }

            float sz = item.CurrentSize;
            float bounceOffset = 0f;
            if (item.BouncePhase > 0f && _cfg.EnableLaunchBounce)
            {
                float progress = 1f - item.BouncePhase;
                bounceOffset = MathF.Abs(MathF.Sin(progress * MathF.PI * 2f)) * (1f - progress * 0.55f) * 18f;
            }
            float totalLift = item.CurrentLift + bounceOffset;

            float ix, iy;
            if (!IsVertical)
            {
                ix = cursor;
                float baselineY = _cfg.Position == "Top"
                    ? (pillY + pad + (_cfg.ShowRunningDots ? 4f : 0f))
                    : (pillY + pillH - pad - (_cfg.ShowRunningDots ? 6f : 0f) - sz);
                iy = _cfg.Position == "Top" ? (baselineY + totalLift) : (baselineY - totalLift);
            }
            else
            {
                iy = cursor;
                float baselineX = _cfg.Position == "Left"
                    ? (pillX + pad + (_cfg.ShowRunningDots ? 4f : 0f))
                    : (pillX + pillW - pad - (_cfg.ShowRunningDots ? 6f : 0f) - sz);
                ix = _cfg.Position == "Left" ? (baselineX + totalLift) : (baselineX - totalLift);
            }

            var iconRect = new RectangleF(ix, iy, sz, sz);
            // Expand hit rect slightly toward the dock bar so moving smoothly from pill to lifted icon never flickers
            item.LastHitRect = RectangleF.Inflate(iconRect, spacing * 0.55f, 12f);

            // Focused / Hovered soft pill highlight behind icon
            if (item.IsFocused || item.HoverGlow > 0.05f)
            {
                int ga = Math.Clamp((int)((item.IsFocused ? 34f : 0f) + item.HoverGlow * 38f), 0, 72);
                var glowR = RectangleF.Inflate(iconRect, 3f, 3f);
                using var gp = WonderTheme.RoundRect(glowR, MathF.Min(14f, sz * 0.28f));
                using var gbr = new SolidBrush(Color.FromArgb(ga, item.IsFocused ? accentCol : Color.White));
                g.FillPath(gbr, gp);
            }

            // Icon rendering
            if (item.Kind == DockEntryKind.StartButton)
            {
                DrawStartButtonIcon(g, iconRect, accentCol, item.HoverGlow);
            }
            else
            {
                var bmp = _tracker.GetOrExtractIcon(item.Key, item.IconPath, item.PrimaryHwnd, item.DisplayName);
                // Subtle drop shadow underneath magnified icon for true MacBook depth
                if (totalLift > 2f)
                {
                    int shA = Math.Clamp((int)(totalLift * 2.2f), 0, 48);
                    using var shBr = new SolidBrush(Color.FromArgb(shA, 0, 0, 0));
                    g.FillEllipse(shBr, ix + sz * 0.15f, iy + sz - 3f, sz * 0.70f, 6f);
                }

                if (filterAttr != null)
                {
                    PointF[] pts = [new(ix, iy), new(ix + sz, iy), new(ix, iy + sz)];
                    g.DrawImage(bmp, pts, new RectangleF(0, 0, bmp.Width, bmp.Height), GraphicsUnit.Pixel, filterAttr);
                }
                else
                {
                    g.DrawImage(bmp, iconRect);
                }
            }

            // Running indicator pill/dot (mirrors Seelen UI active bar + running dot)
            if (_cfg.ShowRunningDots && item.IsRunning)
            {
                float dotW = item.IsFocused ? MathF.Min(18f, sz * 0.34f) : 5f;
                float dotH = 3.4f;
                Color dotCol = item.IsFocused ? accentCol : Color.FromArgb(200, indCol);

                RectangleF dotR;
                if (!IsVertical)
                {
                    float dx = ix + (sz - dotW) * 0.5f;
                    float dy = _cfg.Position == "Top" ? (pillY + 3f) : (pillY + pillH - 6.5f);
                    dotR = new RectangleF(dx, dy, dotW, dotH);
                }
                else
                {
                    float dy = iy + (sz - dotW) * 0.5f;
                    float dx = _cfg.Position == "Left" ? (pillX + 3f) : (pillX + pillW - 6.5f);
                    dotR = new RectangleF(dx, dy, dotH, dotW);
                }
                using var dp = WonderTheme.RoundRect(dotR, 2f);
                using var dbr = new SolidBrush(dotCol);
                g.FillPath(dbr, dp);
            }

            // Instance counter badge (when 2+ windows of the same app are open)
            if (_cfg.ShowInstanceCounter && item.WindowCount > 1)
            {
                string cntText = item.WindowCount > 9 ? "9+" : item.WindowCount.ToString();
                float bSz = 16f;
                var bRect = new RectangleF(iconRect.Right - bSz + 2f, iconRect.Top - 2f, bSz, bSz);
                using var bp = WonderTheme.RoundRect(bRect, bSz * 0.5f);
                using var bBg = new SolidBrush(Color.FromArgb(235, 18, 22, 28));
                using var bBd = new Pen(accentCol, 1.1f);
                using var bTxt = new SolidBrush(Color.White);
                g.FillPath(bBg, bp);
                g.DrawPath(bBd, bp);
                g.DrawString(cntText, _badgeFont, bTxt, bRect, _centerFmt);
            }

            if (i == _hoveredIndex)
            {
                _tooltipX = ix + sz * 0.5f;
                _tooltipY = _cfg.Position == "Top" ? (iconRect.Bottom + 10f) : (iconRect.Top - 10f);
            }

            cursor += sz + spacing;
        }

        // 4. Floating MacBook/Seelen Hover Tooltip Pill
        if (_cfg.ShowTooltips && _tooltipAlpha > 0.02f && !string.IsNullOrWhiteSpace(_tooltipText))
            DrawFloatingTooltip(g, _tooltipText, _tooltipX, _tooltipY, _tooltipAlpha);
    }

    private static void DrawStartButtonIcon(Graphics g, RectangleF r, Color accent, float hover)
    {
        var padR = RectangleF.Inflate(r, -r.Width * 0.14f, -r.Height * 0.14f);
        float gap = MathF.Max(2.2f, padR.Width * 0.08f);
        float tile = (padR.Width - gap) * 0.5f;
        float rad = MathF.Max(2f, tile * 0.22f);

        Color c1 = Blend(Color.FromArgb(230, 240, 248), accent, 0.25f + hover * 0.55f);
        Color c2 = Blend(Color.FromArgb(180, 200, 220), accent, 0.45f + hover * 0.45f);
        using var br = new LinearGradientBrush(padR, c1, c2, 45f);

        for (int row = 0; row < 2; row++)
        {
            for (int col = 0; col < 2; col++)
            {
                var tr = new RectangleF(padR.X + col * (tile + gap), padR.Y + row * (tile + gap), tile, tile);
                using var tp = WonderTheme.RoundRect(tr, rad);
                g.FillPath(br, tp);
            }
        }
    }

    private void DrawFloatingTooltip(Graphics g, string text, float anchorX, float anchorY, float alpha)
    {
        SizeF txtSz = g.MeasureString(text, _tooltipFont, 320, _centerFmt);
        float tw = MathF.Ceiling(txtSz.Width) + 22f;
        float th = 26f;

        float tx = Math.Clamp(anchorX - tw * 0.5f, 8f, _surfW - tw - 8f);
        float ty = _cfg.Position == "Top"
            ? Math.Min(_surfH - th - 4f, anchorY)
            : Math.Max(4f, anchorY - th);

        var tr = new RectangleF(tx, ty, tw, th);
        int bgA = Math.Clamp((int)(230 * alpha), 0, 235);
        int bdA = Math.Clamp((int)(120 * alpha), 0, 140);
        int txA = Math.Clamp((int)(248 * alpha), 0, 255);

        using var tp = WonderTheme.RoundRect(tr, 9f);
        using var bg = new SolidBrush(Color.FromArgb(bgA, 16, 19, 24));
        using var bd = new Pen(Color.FromArgb(bdA, 255, 255, 255), 1f);
        using var tbr = new SolidBrush(Color.FromArgb(txA, 245, 248, 252));
        g.FillPath(bg, tp);
        g.DrawPath(bd, tp);
        g.DrawString(text, _tooltipFont, tbr, tr, _centerFmt);
    }

    private ImageAttributes? GetIconFilterAttributes()
    {
        int bright = Math.Clamp(_cfg.IconBrightness, 60, 130);
        string key = $"{_cfg.IconFilter}|{bright}|{_cfg.AccentColor}";
        if (key == _filterKey) return _filterAttr;

        _filterAttr?.Dispose();
        _filterAttr = null;
        _filterKey = key;

        if (_cfg.IconFilter == "Normal" && bright == 100) return null;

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

        _filterAttr = new ImageAttributes();
        _filterAttr.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
        return _filterAttr;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var hit = HitTestItem(e.Location);
        if (hit == null)
        {
            if (e.Button == MouseButtons.Right)
                ShowItemContextMenu(null, e.Location);
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            if (!hit.IsRunning && hit.Kind != DockEntryKind.StartButton)
                hit.BouncePhase = 1f;
            _tracker.HandleItemClick(hit);
            _lastWindowPollTick = 0;
            if (_tickTimer.Interval != 16) _tickTimer.Interval = 16;
        }
        else if (e.Button == MouseButtons.Middle && _cfg.MiddleClickNewInstance)
        {
            if (hit.Kind != DockEntryKind.StartButton && !string.IsNullOrWhiteSpace(hit.LaunchPath))
            {
                hit.BouncePhase = 1f;
                DockWindowTracker.LaunchApp(hit.LaunchPath, hit.LaunchArgs);
            }
        }
        else if (e.Button == MouseButtons.Right)
        {
            ShowItemContextMenu(hit, e.Location);
        }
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
        var menu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            ShowImageMargin = false
        };

        if (item != null && item.Kind != DockEntryKind.StartButton)
        {
            var hdr = new ToolStripMenuItem(item.DisplayName) { Enabled = false };
            menu.Items.Add(hdr);
            menu.Items.Add(new ToolStripSeparator());

            menu.Items.Add(item.IsRunning ? "Focus / Switch" : "Open", null, (_, _) => _tracker.HandleItemClick(item));
            if (!string.IsNullOrWhiteSpace(item.LaunchPath))
                menu.Items.Add("New Window", null, (_, _) => DockWindowTracker.LaunchApp(item.LaunchPath, item.LaunchArgs));

            if (item.IsPinned)
            {
                menu.Items.Add("Unpin from Dock", null, (_, _) => _onUnpinApp(item.LaunchPath));
            }
            else if (!string.IsNullOrWhiteSpace(item.LaunchPath))
            {
                menu.Items.Add("Pin to Dock", null, (_, _) => _onPinApp(new DockPinnedApp
                {
                    Name = item.DisplayName,
                    TargetPath = item.LaunchPath,
                    ProcessName = item.ProcessName,
                    IconPath = item.IconPath
                }));
            }

            if (item.IsRunning && item.PrimaryHwnd != IntPtr.Zero)
            {
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Close Window", null, (_, _) =>
                {
                    DockWindowTracker.CloseWindow(item.PrimaryHwnd);
                    _lastWindowPollTick = 0;
                });
            }
            menu.Items.Add(new ToolStripSeparator());
        }

        menu.Items.Add("Dock Settings...", null, (_, _) => _onOpenSettings());

        _menuOpen = true;
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            menu.Dispose();
        };
        menu.Show(this, localPt);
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
        if (disposing)
        {
            _tickTimer.Stop();
            _tickTimer.Dispose();
            _tooltipFont.Dispose();
            _badgeFont.Dispose();
            _centerFmt.Dispose();
            _filterAttr?.Dispose();
            DisposeSurface();
        }
        base.Dispose(disposing);
    }

    private static Color Blend(Color a, Color b, float t) => Color.FromArgb(255,
        Math.Clamp((int)MathF.Round(a.R * (1f - t) + b.R * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.G * (1f - t) + b.G * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.B * (1f - t) + b.B * t), 0, 255));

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
        public override Color ToolStripDropDownBackground => Color.FromArgb(20, 24, 28);
        public override Color MenuBorder => Color.FromArgb(52, 60, 72);
        public override Color MenuItemSelected => Color.FromArgb(40, 56, 48);
        public override Color MenuItemBorder => Color.FromArgb(59, 255, 83);
        public override Color SeparatorDark => Color.FromArgb(48, 56, 66);
        public override Color SeparatorLight => Color.FromArgb(48, 56, 66);
    }
}
