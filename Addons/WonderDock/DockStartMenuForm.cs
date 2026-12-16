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

    private readonly WonderDockConfig _cfg;
    private readonly DockWindowTracker _tracker;
    private readonly Action<DockPinnedApp> _onPinApp;
    private readonly Action _onClosed;

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;

    private const int ShadowPad = 18;
    private const int PanelW = 580;
    private const int PanelH = 556;
    private const int SurfW = PanelW + ShadowPad * 2;
    private const int SurfH = PanelH + ShadowPad * 2 + 16;

    private readonly bool _openFromTop;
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
    private readonly Dictionary<string, Bitmap> _localIcons = new(StringComparer.OrdinalIgnoreCase);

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
        Action<DockPinnedApp> onPinApp,
        Action onClosed)
    {
        _cfg = cfg;
        _tracker = tracker;
        _onPinApp = onPinApp;
        _onClosed = onClosed;
        _openFromTop = cfg.Position.Equals("Top", StringComparison.OrdinalIgnoreCase);

        Text = "Wonder Widgets - Start Menu";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(SurfW, SurfH);
        KeyPreview = true;

        var scr = Screen.PrimaryScreen!.Bounds;
        int x = Math.Clamp(anchorScreenPt.X - SurfW / 2, scr.Left + 4, scr.Right - SurfW - 4);
        int y = _openFromTop
            ? Math.Min(scr.Bottom - SurfH - 4, anchorScreenPt.Y - ShadowPad + 4)
            : Math.Max(scr.Top + 4, anchorScreenPt.Y - PanelH - ShadowPad - 10);
        Location = new Point(x, y);

        CreateSurface(SurfW, SurfH);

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
                IconPath = !string.IsNullOrWhiteSpace(a.ResolvedExe) && File.Exists(a.ResolvedExe) ? a.ResolvedExe : a.ShortcutPath,
                ProcessName = a.ProcessName,
                IsPinned = _cfg.PinnedApps.Any(p => p.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase))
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
                DwmFlush();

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

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!_menuOpen && !IsDisposed) Close();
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

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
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
        if (!string.IsNullOrEmpty(_hoveredId))
        {
            _hoveredId = "";
            _footerHint = "";
            Cursor = Cursors.Default;
            RenderAndCommit();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(e.Location));
        if (e.Button == MouseButtons.Left)
            hit?.OnLeftClick?.Invoke();
        else if (e.Button == MouseButtons.Right)
            hit?.OnRightClick?.Invoke();
    }

    private List<DisplayApp> GetVisibleApps()
    {
        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            string q = _searchQuery.Trim();
            var starts = _allApps.Where(a => a.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase));
            var contains = _allApps.Where(a => !a.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) &&
                                               a.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
            return starts.Concat(contains).Take(60).ToList();
        }

        if (_activeTab == "All")
            return _allApps;

        // Pinned tab: user's Dock pinned apps + top installed apps to fill a balanced grid
        var list = _cfg.PinnedApps.Select(p => new DisplayApp
        {
            Name = string.IsNullOrWhiteSpace(p.Name) ? p.ProcessName : p.Name,
            TargetPath = p.TargetPath,
            IconPath = string.IsNullOrWhiteSpace(p.IconPath) ? p.TargetPath : p.IconPath,
            ProcessName = p.ProcessName,
            Arguments = p.Arguments,
            IsPinned = true
        }).ToList();

        if (list.Count < 20 && _allApps.Count > 0)
        {
            var existing = new HashSet<string>(list.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var app in _allApps)
            {
                if (list.Count >= 20) break;
                if (existing.Add(app.Name))
                    list.Add(app);
            }
        }
        return list;
    }

    private Bitmap GetAppIcon(DisplayApp app)
    {
        string key = $"sm:{app.IconPath}|{app.Name}";
        if (_localIcons.TryGetValue(key, out var cached)) return cached;

        // Limit local transient icon cache to keep RAM tiny
        if (_localIcons.Count > 64)
        {
            var oldest = _localIcons.Keys.First();
            _localIcons[oldest].Dispose();
            _localIcons.Remove(oldest);
        }

        // Reuse tracker icon extractor and clone so our transient cache owns only Start Menu icons
        var extracted = _tracker.GetOrExtractIcon(key, app.IconPath, IntPtr.Zero, app.Name);
        var copy = new Bitmap(extracted);
        _localIcons[key] = copy;
        return copy;
    }

    private void RenderAndCommit()
    {
        if (_surfaceGfx == null || _pBits == IntPtr.Zero || IsDisposed || !IsHandleCreated) return;

        new Span<byte>((void*)_pBits, SurfW * SurfH * 4).Clear();
        _hits.Clear();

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
        var panelR = new RectangleF(px, py, PanelW, PanelH);

        Color bgBase = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color bdBase = WonderTheme.FromHex(_cfg.BorderColor, 255);
        Color accent = WonderTheme.FromHex(_cfg.AccentColor, 255);
        Color textCol = Color.FromArgb((int)(246 * ease), 238, 246, 241);
        Color mutedCol = Color.FromArgb((int)(210 * ease), 146, 168, 154);

        // 1. Soft multi-layer anti-aliased drop shadow
        for (int s = 4; s >= 1; s--)
        {
            float sp = s * 3.5f;
            int sa = Math.Clamp((int)(34 * ease * (1f - s / 5f)), 2, 34);
            using var spath = WonderTheme.RoundRect(new RectangleF(px - sp, py - sp + 3f, PanelW + sp * 2f, PanelH + sp * 2f), 20f + sp * 0.5f);
            using var sbr = new SolidBrush(Color.FromArgb(sa, 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        // 2. Main Fluent acrylic glass card (14px radius, subtle top sheen, crisp 1px edge)
        int bgA = Math.Clamp((int)(Math.Max(_cfg.BgOpacity, 232) * ease), 0, 248);
        using (var path = WonderTheme.RoundRect(panelR, 14f))
        {
            var topCol = Color.FromArgb(bgA, Math.Min(255, bgBase.R + 8), Math.Min(255, bgBase.G + 11), Math.Min(255, bgBase.B + 9));
            var botCol = Color.FromArgb(bgA, bgBase.R, bgBase.G, bgBase.B);
            using (var grad = new LinearGradientBrush(panelR, topCol, botCol, 90f))
                g.FillPath(grad, path);

            var sheenR = new RectangleF(px + 1, py + 1, PanelW - 2, 72f);
            using (var sheen = new LinearGradientBrush(sheenR, Color.FromArgb((int)(14 * ease), 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
            {
                var oldClip = g.Clip;
                g.SetClip(path, CombineMode.Intersect);
                g.FillRectangle(sheen, sheenR);
                g.Clip = oldClip;
            }

            using var bdPen = new Pen(Color.FromArgb((int)(Math.Max(95, _cfg.BorderOpacity) * ease), bdBase), 1f);
            g.DrawPath(bdPen, path);
        }

        // 3. Fluent Pill Search Bar with subtle bottom accent highlight
        var searchR = new RectangleF(px + 22f, py + 18f, PanelW - 44f, 36f);
        using (var sp = WonderTheme.RoundRect(searchR, 18f))
        {
            using var sb = new SolidBrush(Color.FromArgb((int)(175 * ease), 12, 17, 14));
            using var sbd = new Pen(Color.FromArgb((int)((string.IsNullOrEmpty(_searchQuery) ? 62 : 165) * ease), accent), 1f);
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

        // 4. Header Row (Tabs: Pinned | All Apps)
        float headerY = py + 68f;
        bool searching = !string.IsNullOrWhiteSpace(_searchQuery);
        string sectionTitle = searching ? $"Search Results" : (_activeTab == "Pinned" ? "Pinned & Quick Apps" : "All Installed Apps");
        using (var ht = new SolidBrush(textCol))
            g.DrawString(sectionTitle, _titleFont, ht, px + 22f, headerY + 4f);

        if (!searching)
        {
            var tabPinnedR = new RectangleF(px + PanelW - 178f, headerY, 74f, 26f);
            var tabAllR = new RectangleF(px + PanelW - 98f, headerY, 78f, 26f);
            DrawTabPill(g, tabPinnedR, "Pinned", _activeTab == "Pinned", _hoveredId == "tab-pinned", accent, textCol, mutedCol, ease);
            DrawTabPill(g, tabAllR, "All Apps", _activeTab == "All", _hoveredId == "tab-all", accent, textCol, mutedCol, ease);

            _hits.Add(new HitBox { Id = "tab-pinned", Bounds = tabPinnedR, OnLeftClick = () => { _activeTab = "Pinned"; _scrollOffset = _scrollTarget = 0; RenderAndCommit(); } });
            _hits.Add(new HitBox { Id = "tab-all", Bounds = tabAllR, OnLeftClick = () => { _activeTab = "All"; _scrollOffset = _scrollTarget = 0; RenderAndCommit(); } });
        }

        // 5. Content Viewport (Grid for Pinned, List for All Apps / Search)
        var contentR = new RectangleF(px + 16f, py + 104f, PanelW - 32f, 362f);
        var apps = GetVisibleApps();

        var prevClip = g.Clip;
        g.SetClip(contentR);

        if (!searching && _activeTab == "Pinned")
        {
            const int cols = 5;
            const float cellW = 104f;
            const float cellH = 88f;
            const float gapX = 6f;
            const float gapY = 6f;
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
                bool hov = _hoveredId == hid;

                if (hov)
                {
                    using var tp = WonderTheme.RoundRect(tileR, 9f);
                    using var tb = new SolidBrush(Color.FromArgb((int)(32 * ease), accent));
                    using var tpen = new Pen(Color.FromArgb((int)(90 * ease), accent), 1f);
                    g.FillPath(tb, tp);
                    g.DrawPath(tpen, tp);
                }

                var bmp = GetAppIcon(app);
                float icoSz = hov ? 40f : 36f;
                var icoR = new RectangleF(MathF.Round(cx + (cellW - icoSz) * 0.5f), MathF.Round(cy + 14f - (hov ? 1.5f : 0f)), icoSz, icoSz);
                g.DrawImage(bmp, icoR);

                using (var nb = new SolidBrush(textCol))
                    g.DrawString(app.Name, _itemFont, nb, new RectangleF(cx + 4f, cy + 58f, cellW - 8f, 22f), _centerFmt);

                if (tileR.Top >= contentR.Top - 10 && tileR.Bottom <= contentR.Bottom + 10)
                {
                    var captured = app;
                    _hits.Add(new HitBox
                    {
                        Id = hid,
                        Tooltip = captured.Name,
                        Bounds = tileR,
                        OnLeftClick = () => LaunchAndClose(captured),
                        OnRightClick = () => ShowAppContextMenu(captured, new Point((int)(tileR.X + tileR.Width * 0.5f), (int)(tileR.Y + tileR.Height * 0.5f)))
                    });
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
                        g.DrawString(app.Name, _listFont, nb, new RectangleF(rowR.X + 46f, rowR.Y, rowR.Width - 92f, rowR.Height), _leftFmt);

                    if (app.IsPinned)
                    {
                        using var pb = new SolidBrush(Color.FromArgb((int)(180 * ease), accent));
                        g.DrawString("Pinned", _subFont, pb, new RectangleF(rowR.Right - 52f, rowR.Y, 46f, rowR.Height), _centerFmt);
                    }

                    var captured = app;
                    _hits.Add(new HitBox
                    {
                        Id = hid,
                        Tooltip = captured.Name,
                        Bounds = RectangleF.Intersect(rowR, contentR),
                        OnLeftClick = () => LaunchAndClose(captured),
                        OnRightClick = () => ShowAppContextMenu(captured, new Point((int)(rowR.X + 120), (int)(rowR.Y + 18)))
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

        g.Clip = prevClip;

        // 6. Footer Bar (User + Quick Folders + Power Actions)
        float footY = py + PanelH - 64f;
        using (var sep = new Pen(Color.FromArgb((int)(75 * ease), bdBase), 1f))
            g.DrawLine(sep, px + 18f, footY, px + PanelW - 18f, footY);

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

        // Quick action icon buttons on footer right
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
        float bx = px + PanelW - 20f - (footBtns.Length * btnSz + (footBtns.Length - 1) * btnGap);
        float by = footY + 15f;

        foreach (var (id, tip, danger, act) in footBtns)
        {
            var br = new RectangleF(bx, by, btnSz, btnSz);
            bool hov = _hoveredId == id;
            Color col = danger
                ? (hov ? Color.FromArgb((int)(255 * ease), 252, 165, 165) : Color.FromArgb((int)(210 * ease), 248, 113, 113))
                : (hov ? Color.FromArgb((int)(255 * ease), accent) : mutedCol);

            using (var bp = WonderTheme.RoundRect(br, 9f))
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

        // Commit layered surface
        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        var ptDst = new Win32.POINT { X = Left, Y = Top };
        var size = new Win32.SIZE { CX = SurfW, CY = SurfH };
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
                g.DrawArc(pen, r.X + 2, r.Y + 1.5f, 10, 10, 35, 225);
                break;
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
        DockWindowTracker.LaunchApp(app.TargetPath, app.Arguments);
    }

    private void ShowAppContextMenu(DisplayApp app, Point pt)
    {
        var menu = new ContextMenuStrip { Renderer = new StartDarkMenuRenderer(), ShowImageMargin = false };
        menu.Items.Add("Open", null, (_, _) => LaunchAndClose(app));
        menu.Items.Add("Pin to Dock", null, (_, _) =>
        {
            _onPinApp(new DockPinnedApp
            {
                Name = app.Name,
                TargetPath = app.TargetPath,
                ProcessName = app.ProcessName,
                IconPath = app.IconPath,
                Arguments = app.Arguments
            });
            app.IsPinned = true;
            RenderAndCommit();
        });
        if (File.Exists(app.TargetPath))
            menu.Items.Add("Open File Location", null, (_, _) => TryStart("explorer.exe", $"/select,\"{app.TargetPath}\""));

        _menuOpen = true;
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => { try { menu.Dispose(); } catch { } });
        };
        menu.Show(this, pt);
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
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    private sealed class StartDarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public StartDarkMenuRenderer() : base(new StartDarkColorTable()) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = WonderTheme.TextMain;
            base.OnRenderItemText(e);
        }
    }

    private sealed class StartDarkColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(14, 19, 16);
        public override Color MenuBorder => Color.FromArgb(59, 255, 83);
        public override Color MenuItemSelected => Color.FromArgb(26, 52, 34);
        public override Color MenuItemBorder => Color.FromArgb(59, 255, 83);
        public override Color SeparatorDark => Color.FromArgb(36, 52, 42);
        public override Color SeparatorLight => Color.FromArgb(36, 52, 42);
    }
}

/// <summary>
/// Low-level keyboard hook (WH_KEYBOARD_LL) that intercepts standalone VK_LWIN / VK_RWIN
/// press+release without interfering with Win+E, Win+R, Win+Shift+S, Win+Tab, or any other Win chord.
/// </summary>
internal sealed class WinKeyInterceptor : IDisposable
{
    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    private readonly LowLevelKeyboardProc _proc;
    private readonly Action _onStandaloneWinKey;
    private IntPtr _hookId;
    private bool _winDown;
    private bool _otherKeyPressed;

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;

    public WinKeyInterceptor(Action onStandaloneWinKey)
    {
        _onStandaloneWinKey = onStandaloneWinKey;
        _proc = HookCallback;
        _hookId = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int vk = Marshal.ReadInt32(lParam);
            int msg = wParam.ToInt32();
            bool isWin = vk == VK_LWIN || vk == VK_RWIN;

            if (isWin && msg == WM_KEYDOWN)
            {
                if (!_winDown) { _winDown = true; _otherKeyPressed = false; }
            }
            else if (isWin && msg == WM_KEYUP)
            {
                bool standalone = _winDown && !_otherKeyPressed;
                _winDown = false;
                _otherKeyPressed = false;
                if (standalone)
                {
                    _onStandaloneWinKey();
                    return (IntPtr)1;
                }
            }
            else if (_winDown && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN))
            {
                _otherKeyPressed = true;
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hookId != IntPtr.Zero) { UnhookWindowsHookEx(_hookId); _hookId = IntPtr.Zero; }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
}
