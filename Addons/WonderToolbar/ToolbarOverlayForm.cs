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
/// Interactive per-pixel alpha layered Fancy Toolbar overlay modeled after Seelen UI.
/// Supports 3 modular zones (Left | Center | Right), Full Bar / Floating Bar / Floating Pills styles,
/// Top / Bottom placement, scroll-to-adjust volume, click quick actions, and smooth auto-hide.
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

    private readonly System.Windows.Forms.Timer _tickTimer;
    private long _lastFrameTs = Stopwatch.GetTimestamp();
    private long _lastTelemetryTick;
    private long _lastFastPollTick;
    private long _lastOverlapTick;
    private long _edgeEnterTick;
    private long _hoverLeaveTick;

    private float _revealProgress = 1f;
    private bool _wantVisible = true;
    private bool _overlappedByWindow;
    private bool _popupOpen;
    private ToolbarPowerPopup? _powerPopup;

    private readonly List<ModuleHit> _hits = [];
    private string _hoveredId = "";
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

        _tickTimer = new System.Windows.Forms.Timer { Interval = 250 };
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
        RebuildSurfaceBounds();
        PollTelemetry(force: true);
        _wantVisible = _cfg.HideMode != "Always";
        _revealProgress = _wantVisible ? 1f : 0f;
        _lastFrameTs = Stopwatch.GetTimestamp();
        RenderAndCommit(force: true);
        _tickTimer.Start();
    }

    public void UpdateConfig(WonderToolbarConfig cfg)
    {
        _cfg = cfg;
        EnsureFonts();
        _lastRenderKey = "";
        RebuildSurfaceBounds();
        PollTelemetry(force: true);
        if (_cfg.HideMode == "Never") _wantVisible = true;
        RenderAndCommit(force: true);
    }

    private void EnsureFonts()
    {
        float sz = Math.Clamp(_cfg.FontSize, 10f, 15f);
        if (MathF.Abs(sz - _cachedFontSize) < 0.05f && _textFont != null) return;
        _textFont?.Dispose();
        _boldFont?.Dispose();
        _smallFont?.Dispose();
        _textFont = new Font("Segoe UI Semibold", sz, FontStyle.Regular, GraphicsUnit.Pixel);
        _boldFont = new Font("Segoe UI", sz, FontStyle.Bold, GraphicsUnit.Pixel);
        _smallFont = new Font("Segoe UI Semibold", Math.Max(9.5f, sz - 1f), FontStyle.Regular, GraphicsUnit.Pixel);
        _cachedFontSize = sz;
    }

    private bool IsBottom => _cfg.Position.Equals("Bottom", StringComparison.OrdinalIgnoreCase);

    private Rectangle GetOverlayBounds()
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        int barH = Math.Clamp(_cfg.BarHeight, 26, 44);
        int margin = _cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 24);
        int surfH = barH + margin + 10;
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

    private void PollTelemetry(bool force)
    {
        long now = Environment.TickCount64;
        if (force || now - _lastTelemetryTick >= 2000)
        {
            _lastTelemetryTick = now;
            _monitor.Refresh(
                wantCpu: _cfg.ShowCpuUsage,
                wantRam: _cfg.ShowRamUsage,
                wantNetSpeed: _cfg.ShowNetSpeed,
                wantNetStatus: _cfg.ShowNetwork,
                wantBattery: _cfg.ShowBattery,
                wantVolume: _cfg.ShowVolume,
                wantActiveApp: _cfg.ShowActiveApp,
                wantMedia: _cfg.ShowMediaPill);
        }
        else if (now - _lastFastPollTick >= 1000)
        {
            _lastFastPollTick = now;
            if (_cfg.ShowActiveApp || _cfg.ShowVolume)
            {
                _monitor.Refresh(false, false, false, false, false, _cfg.ShowVolume, _cfg.ShowActiveApp, false);
            }
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;

        long nowTs = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((nowTs - _lastFrameTs) / (double)Stopwatch.Frequency), 0.001f, 0.08f);
        _lastFrameTs = nowTs;

        long nowMs = Environment.TickCount64;
        PollTelemetry(force: false);

        if (_cfg.HideMode == "OnOverlap" && nowMs - _lastOverlapTick >= 700)
        {
            _lastOverlapTick = nowMs;
            _overlappedByWindow = _monitor.IsAnyWindowOverlappingEdge(Handle, GetOverlapBand());
        }
        else if (_cfg.HideMode != "OnOverlap")
        {
            _overlappedByWindow = false;
        }

        Point screenCursor = Cursor.Position;
        Point localCursor = new(screenCursor.X - Left, screenCursor.Y - Top);
        bool inOverlay = Bounds.Contains(screenCursor);
        bool inEdge = GetEdgeTriggerRect().Contains(screenCursor);

        string nextHover = "";
        if (inOverlay && _revealProgress > 0.7f)
        {
            for (int i = 0; i < _hits.Count; i++)
            {
                if (_hits[i].Bounds.Contains(localCursor))
                {
                    nextHover = _hits[i].Id;
                    break;
                }
            }
        }
        bool hoverChanged = nextHover != _hoveredId;
        if (hoverChanged)
        {
            _hoveredId = nextHover;
            Cursor = string.IsNullOrEmpty(_hoveredId) ? Cursors.Default : Cursors.Hand;
        }

        bool cursorOverBar = inOverlay && _revealProgress > 0.4f &&
            (_hits.Any(h => h.Bounds.Contains(localCursor)) ||
             (_cfg.BarStyle != "Floating Pills" && localCursor.Y >= 0 && localCursor.Y <= _surfH));

        UpdateAutoHide(nowMs, inEdge, cursorOverBar);

        float targetReveal = _wantVisible ? 1f : 0f;
        float speed = _wantVisible ? 8.5f : 6.0f;
        bool revealMoving = false;
        if (MathF.Abs(_revealProgress - targetReveal) > 0.003f)
        {
            _revealProgress = _revealProgress < targetReveal
                ? MathF.Min(targetReveal, _revealProgress + dt * speed)
                : MathF.Max(targetReveal, _revealProgress - dt * speed);
            revealMoving = true;
        }
        else
        {
            _revealProgress = targetReveal;
        }

        bool needsFast = revealMoving || inOverlay || inEdge || _popupOpen;
        int desiredInterval = needsFast ? 16 : 250;
        if (_tickTimer.Interval != desiredInterval)
            _tickTimer.Interval = desiredInterval;

        RenderAndCommit(force: revealMoving || hoverChanged);
    }

    private void UpdateAutoHide(long nowMs, bool inEdge, bool cursorOverBar)
    {
        if (_cfg.HideMode == "Never")
        {
            _wantVisible = true;
            return;
        }

        bool shouldAutoHide = _cfg.HideMode == "Always" || (_cfg.HideMode == "OnOverlap" && _overlappedByWindow);
        if (!shouldAutoHide || _popupOpen)
        {
            _wantVisible = true;
            _edgeEnterTick = 0;
            _hoverLeaveTick = 0;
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
            else
            {
                _edgeEnterTick = 0;
            }
        }
        else
        {
            if (cursorOverBar || inEdge)
            {
                _hoverLeaveTick = 0;
            }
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
        sb.Append(clockStr).Append('|').Append(_hoveredId).Append('|').Append((int)(_revealProgress * 100));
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

        if (_revealProgress > 0.005f)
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
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        int barH = Math.Clamp(_cfg.BarHeight, 26, 44);
        int margin = _cfg.BarStyle == "Full Bar" ? 0 : Math.Clamp(_cfg.EdgeMargin, 0, 24);
        int sidePad = Math.Clamp(_cfg.SidePadding, 4, 24);
        float radius = _cfg.BarStyle == "Full Bar" ? 0f : Math.Clamp(_cfg.CornerRadius, 0, barH / 2);

        float eased = 1f - MathF.Pow(1f - _revealProgress, 3f);
        float slideOffset = (1f - eased) * (barH + margin + 10f);
        float barY = IsBottom ? (_surfH - margin - barH + slideOffset) : (margin - slideOffset);

        Color bgBase = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color bdBase = WonderTheme.FromHex(_cfg.BorderColor, 255);
        Color textCol = WonderTheme.FromHex(_cfg.TextColor, 255);
        Color mutedCol = WonderTheme.FromHex(_cfg.MutedColor, 255);
        Color accentCol = WonderTheme.FromHex(_cfg.AccentColor, 255);
        int bgAlpha = Math.Clamp(_cfg.BgOpacity, 40, 252);
        int bdAlpha = Math.Clamp(_cfg.BorderOpacity, 0, 255);

        // Build left, center, and right segments
        var leftSegs = BuildLeftSegments(g, textCol, mutedCol, accentCol, barH);
        var centerSegs = BuildCenterSegments(g, clockStr, textCol, mutedCol, accentCol, barH);
        var rightSegs = BuildRightSegments(g, textCol, mutedCol, accentCol, barH);

        const float gap = 6f;

        if (_cfg.BarStyle == "Floating Pills")
        {
            float leftW = MeasureZoneWidth(leftSegs, gap, sidePad);
            float centerW = MeasureZoneWidth(centerSegs, gap, sidePad);
            float rightW = MeasureZoneWidth(rightSegs, gap, sidePad);

            if (leftSegs.Count > 0)
            {
                var rL = new RectangleF(margin, barY, leftW, barH);
                DrawGlassPill(g, rL, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false);
                RenderZone(g, leftSegs, rL.X + sidePad, barY, barH, gap, accentCol);
            }

            if (centerSegs.Count > 0)
            {
                float cx = (_surfW - centerW) * 0.5f;
                // Avoid colliding with left/right pills on narrow displays
                if (leftSegs.Count > 0) cx = MathF.Max(cx, margin + leftW + 8f);
                if (rightSegs.Count > 0) cx = MathF.Min(cx, _surfW - margin - rightW - centerW - 8f);
                var rC = new RectangleF(cx, barY, centerW, barH);
                DrawGlassPill(g, rC, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false);
                RenderZone(g, centerSegs, rC.X + sidePad, barY, barH, gap, accentCol);
            }

            if (rightSegs.Count > 0)
            {
                var rR = new RectangleF(_surfW - margin - rightW, barY, rightW, barH);
                DrawGlassPill(g, rR, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: false);
                RenderZone(g, rightSegs, rR.X + sidePad, barY, barH, gap, accentCol);
            }
        }
        else
        {
            bool isFull = _cfg.BarStyle == "Full Bar";
            var barRect = new RectangleF(margin, barY, _surfW - margin * 2, barH);
            DrawGlassPill(g, barRect, radius, bgBase, bgAlpha, bdBase, bdAlpha, fullBar: isFull);

            if (leftSegs.Count > 0)
                RenderZone(g, leftSegs, barRect.X + sidePad, barY, barH, gap, accentCol);

            if (centerSegs.Count > 0)
            {
                float cContentW = MeasureContentOnly(centerSegs, gap);
                float cx = (_surfW - cContentW) * 0.5f;
                RenderZone(g, centerSegs, cx, barY, barH, gap, accentCol);
            }

            if (rightSegs.Count > 0)
            {
                float rContentW = MeasureContentOnly(rightSegs, gap);
                float rx = barRect.Right - sidePad - rContentW;
                RenderZone(g, rightSegs, rx, barY, barH, gap, accentCol);
            }
        }
    }

    private void DrawGlassPill(Graphics g, RectangleF r, float radius, Color bg, int bgAlpha, Color bd, int bdAlpha, bool fullBar)
    {
        if (!fullBar)
        {
            // Subtle drop shadow
            var shRect = new RectangleF(r.X, r.Y + 2f, r.Width, r.Height);
            using var shPath = WonderTheme.RoundRect(shRect, radius);
            using var shBrush = new SolidBrush(Color.FromArgb(48, 0, 0, 0));
            g.FillPath(shBrush, shPath);
        }

        using var path = radius > 0.5f ? WonderTheme.RoundRect(r, radius) : null;
        var topCol = Color.FromArgb(bgAlpha, Math.Min(255, bg.R + 10), Math.Min(255, bg.G + 12), Math.Min(255, bg.B + 15));
        var botCol = Color.FromArgb(bgAlpha, bg.R, bg.G, bg.B);

        using (var grad = new LinearGradientBrush(new RectangleF(r.X, r.Y, Math.Max(1f, r.Width), Math.Max(1f, r.Height)), topCol, botCol, 90f))
        {
            if (path != null) g.FillPath(grad, path);
            else g.FillRectangle(grad, r);
        }

        // Top glass specular sheen
        if (r.Height >= 18f)
        {
            var sheenRect = new RectangleF(r.X + 1f, r.Y + 0.5f, Math.Max(1f, r.Width - 2f), r.Height * 0.45f);
            using var sheenGrad = new LinearGradientBrush(sheenRect, Color.FromArgb(18, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f);
            if (path != null)
            {
                var oldClip = g.Clip;
                g.SetClip(path, CombineMode.Intersect);
                g.FillRectangle(sheenGrad, sheenRect);
                g.Clip = oldClip;
            }
            else
            {
                g.FillRectangle(sheenGrad, sheenRect);
            }
        }

        if (bdAlpha > 0)
        {
            using var pen = new Pen(Color.FromArgb(bdAlpha, bd), 1f);
            if (fullBar)
            {
                float lineY = IsBottom ? r.Y + 0.5f : r.Bottom - 0.5f;
                g.DrawLine(pen, r.X, lineY, r.Right, lineY);
            }
            else if (path != null)
            {
                g.DrawPath(pen, path);
            }
            else
            {
                g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
            }
        }
    }

    private void RenderZone(Graphics g, List<ZoneSegment> segs, float startX, float barY, float barH, float gap, Color accent)
    {
        float x = startX;
        float itemH = Math.Max(18f, barH - 6f);
        float itemY = barY + (barH - itemH) * 0.5f;

        for (int i = 0; i < segs.Count; i++)
        {
            var seg = segs[i];
            var rect = new RectangleF(x, itemY, seg.Width, itemH);
            bool hovered = _hoveredId == seg.Id;

            if (hovered)
            {
                using var hp = WonderTheme.RoundRect(rect, Math.Min(8f, itemH * 0.45f));
                using var hb = new SolidBrush(Color.FromArgb(32, 255, 255, 255));
                using var hpen = new Pen(Color.FromArgb(65, accent), 1f);
                g.FillPath(hb, hp);
                g.DrawPath(hpen, hp);
            }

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

    private List<ZoneSegment> BuildLeftSegments(Graphics g, Color text, Color muted, Color accent, int barH)
    {
        var list = new List<ZoneSegment>();
        var s = _monitor.Current;

        if (_cfg.ShowUserMenu)
        {
            string user = s.UserName;
            string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();
            float tw = MeasureTextW(g, user, _boldFont);
            float w = 26f + tw + 10f;
            list.Add(new ZoneSegment
            {
                Id = "user",
                Width = w,
                OnLeftClick = () => TogglePowerPopup("user"),
                Draw = (gfx, r, hov) =>
                {
                    float d = Math.Min(18f, r.Height - 4f);
                    var av = new RectangleF(r.X + 5f, r.Y + (r.Height - d) * 0.5f, d, d);
                    using (var ab = new SolidBrush(Color.FromArgb(hov ? 70 : 42, accent)))
                        gfx.FillEllipse(ab, av);
                    using (var ap = new Pen(Color.FromArgb(180, accent), 1.2f))
                        gfx.DrawEllipse(ap, av);
                    using (var at = new SolidBrush(accent))
                        gfx.DrawString(initial, _smallFont, at, av, _centerFmt);
                    using (var tb = new SolidBrush(text))
                        gfx.DrawString(user, _boldFont, tb, new RectangleF(av.Right + 6f, r.Y, r.Width - d - 12f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowActiveApp)
        {
            string app = string.IsNullOrWhiteSpace(s.ActiveAppName) ? "Desktop" : s.ActiveAppName;
            float w = Math.Clamp(MeasureTextW(g, app, _textFont) + 16f, 52f, 165f);
            list.Add(new ZoneSegment
            {
                Id = "active-app",
                Width = w,
                OnLeftClick = OpenTaskView,
                Draw = (gfx, r, _) =>
                {
                    using var tb = new SolidBrush(muted);
                    gfx.DrawString(app, _textFont, tb, new RectangleF(r.X + 7f, r.Y, r.Width - 14f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowCpuUsage)
        {
            string txt = $"{s.CpuPct}%";
            Color valCol = s.CpuPct >= 88 ? Color.FromArgb(255, 248, 113, 113)
                         : s.CpuPct >= 65 ? Color.FromArgb(255, 251, 191, 36)
                         : text;
            float w = 22f + MeasureTextW(g, "CPU " + txt, _smallFont) + 10f;
            list.Add(new ZoneSegment
            {
                Id = "cpu",
                Width = w,
                OnLeftClick = OpenTaskManager,
                Draw = (gfx, r, hov) =>
                {
                    DrawCpuGlyph(gfx, r.X + 6f, r.Y + (r.Height - 12f) * 0.5f, hov ? accent : muted);
                    float tx = r.X + 22f;
                    float lblW = MeasureTextW(gfx, "CPU ", _smallFont);
                    using (var mb = new SolidBrush(muted))
                        gfx.DrawString("CPU ", _smallFont, mb, new RectangleF(tx, r.Y, lblW + 6f, r.Height), _leftFmt);
                    using (var vb = new SolidBrush(valCol))
                        gfx.DrawString(txt, _smallFont, vb, new RectangleF(tx + lblW, r.Y, r.Right - tx - lblW, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowRamUsage)
        {
            string txt = $"{s.RamPct}%";
            Color valCol = s.RamPct >= 88 ? Color.FromArgb(255, 248, 113, 113)
                         : s.RamPct >= 72 ? Color.FromArgb(255, 251, 191, 36)
                         : text;
            float w = 22f + MeasureTextW(g, "RAM " + txt, _smallFont) + 10f;
            list.Add(new ZoneSegment
            {
                Id = "ram",
                Width = w,
                OnLeftClick = OpenTaskManager,
                Draw = (gfx, r, hov) =>
                {
                    DrawRamGlyph(gfx, r.X + 6f, r.Y + (r.Height - 12f) * 0.5f, hov ? accent : muted);
                    float tx = r.X + 22f;
                    float lblW = MeasureTextW(gfx, "RAM ", _smallFont);
                    using (var mb = new SolidBrush(muted))
                        gfx.DrawString("RAM ", _smallFont, mb, new RectangleF(tx, r.Y, lblW + 6f, r.Height), _leftFmt);
                    using (var vb = new SolidBrush(valCol))
                        gfx.DrawString(txt, _smallFont, vb, new RectangleF(tx + lblW, r.Y, r.Right - tx - lblW, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowNetSpeed)
        {
            string down = $"↓{ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}";
            string up = $"↑{ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}";
            string full = $"{down}  {up}";
            float w = MeasureTextW(g, full, _smallFont) + 16f;
            list.Add(new ZoneSegment
            {
                Id = "net-speed",
                Width = w,
                OnLeftClick = ToolbarSystemMonitor.OpenNetworkSettings,
                Draw = (gfx, r, _) =>
                {
                    using var mb = new SolidBrush(muted);
                    gfx.DrawString(full, _smallFont, mb, new RectangleF(r.X + 7f, r.Y, r.Width - 14f, r.Height), _leftFmt);
                }
            });
        }

        return list;
    }

    private List<ZoneSegment> BuildCenterSegments(Graphics g, string clockStr, Color text, Color muted, Color accent, int barH)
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
                OnLeftClick = ToolbarSystemMonitor.OpenNotificationsAndCalendar,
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
            if (label.Length > 26) label = label[..25] + "…";
            float w = 24f + MeasureTextW(g, label, _smallFont) + 10f;
            list.Add(new ZoneSegment
            {
                Id = "media",
                Width = Math.Min(w, 220f),
                OnLeftClick = () => { ToolbarSystemMonitor.SendMediaPlayPause(); _lastTelemetryTick = 0; },
                OnRightClick = () => { ToolbarSystemMonitor.SendMediaNext(); _lastTelemetryTick = 0; },
                Draw = (gfx, r, hov) =>
                {
                    Color iconCol = s.MediaPlaying ? accent : muted;
                    DrawMediaGlyph(gfx, r.X + 7f, r.Y + (r.Height - 11f) * 0.5f, s.MediaPlaying, hov ? accent : iconCol);
                    using var tb = new SolidBrush(hasTitle ? text : muted);
                    gfx.DrawString(label, _smallFont, tb, new RectangleF(r.X + 22f, r.Y, r.Width - 28f, r.Height), _leftFmt);
                }
            });
        }

        return list;
    }

    private List<ZoneSegment> BuildRightSegments(Graphics g, Color text, Color muted, Color accent, int barH)
    {
        var list = new List<ZoneSegment>();
        var s = _monitor.Current;

        if (_cfg.ShowNetwork)
        {
            list.Add(new ZoneSegment
            {
                Id = "network",
                Width = 28f,
                OnLeftClick = ToolbarSystemMonitor.OpenNetworkSettings,
                Draw = (gfx, r, hov) =>
                {
                    Color c = !s.NetConnected ? Color.FromArgb(220, 248, 113, 113) : (hov ? accent : text);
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
                OnLeftClick = ToolbarSystemMonitor.OpenBluetoothSettings,
                Draw = (gfx, r, hov) =>
                {
                    DrawBluetoothGlyph(gfx, r.X + (r.Width - 10f) * 0.5f, r.Y + (r.Height - 13f) * 0.5f, hov ? accent : muted);
                }
            });
        }

        if (_cfg.ShowVolume)
        {
            string volTxt = s.IsMuted ? "Mute" : $"{s.VolumePct}%";
            float w = 24f + MeasureTextW(g, volTxt, _smallFont) + 8f;
            list.Add(new ZoneSegment
            {
                Id = "volume",
                Width = w,
                SupportsVolumeWheel = true,
                OnLeftClick = () => { _monitor.ToggleMute(); RenderAndCommit(force: true); },
                OnRightClick = () => TryStart("ms-settings:sound", ""),
                Draw = (gfx, r, hov) =>
                {
                    Color ic = s.IsMuted ? Color.FromArgb(230, 248, 113, 113) : (hov ? accent : text);
                    DrawVolumeGlyph(gfx, r.X + 6f, r.Y + (r.Height - 12f) * 0.5f, s.VolumePct, s.IsMuted, ic);
                    using var tb = new SolidBrush(s.IsMuted ? muted : text);
                    gfx.DrawString(volTxt, _smallFont, tb, new RectangleF(r.X + 23f, r.Y, r.Width - 26f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowBattery && s.HasBattery)
        {
            string batTxt = $"{s.BatteryPct}%";
            float w = 28f + MeasureTextW(g, batTxt, _smallFont) + 8f;
            list.Add(new ZoneSegment
            {
                Id = "battery",
                Width = w,
                OnLeftClick = () => TryStart("ms-settings:powersleep", ""),
                Draw = (gfx, r, hov) =>
                {
                    Color fillCol = s.IsCharging ? accent
                                  : s.BatteryPct <= 20 ? Color.FromArgb(255, 248, 113, 113)
                                  : text;
                    DrawBatteryGlyph(gfx, r.X + 6f, r.Y + (r.Height - 11f) * 0.5f, s.BatteryPct, s.IsCharging, hov ? accent : text, fillCol);
                    using var tb = new SolidBrush(text);
                    gfx.DrawString(batTxt, _smallFont, tb, new RectangleF(r.X + 27f, r.Y, r.Width - 30f, r.Height), _leftFmt);
                }
            });
        }

        if (_cfg.ShowQuickSettings)
        {
            list.Add(new ZoneSegment
            {
                Id = "quick-settings",
                Width = 26f,
                OnLeftClick = ToolbarSystemMonitor.OpenQuickSettings,
                Draw = (gfx, r, hov) =>
                {
                    DrawQuickSettingsGlyph(gfx, r.X + (r.Width - 13f) * 0.5f, r.Y + (r.Height - 11f) * 0.5f, hov ? accent : muted);
                }
            });
        }

        if (_cfg.ShowNotifications)
        {
            list.Add(new ZoneSegment
            {
                Id = "notifications",
                Width = 26f,
                OnLeftClick = ToolbarSystemMonitor.OpenNotificationsAndCalendar,
                Draw = (gfx, r, hov) =>
                {
                    DrawBellGlyph(gfx, r.X + (r.Width - 12f) * 0.5f, r.Y + (r.Height - 13f) * 0.5f, hov ? accent : muted);
                }
            });
        }

        if (_cfg.ShowPowerButton)
        {
            list.Add(new ZoneSegment
            {
                Id = "power",
                Width = 28f,
                OnLeftClick = () => TogglePowerPopup("power"),
                Draw = (gfx, r, hov) =>
                {
                    Color c = hov ? Color.FromArgb(255, 248, 113, 113) : muted;
                    DrawPowerGlyph(gfx, r.X + (r.Width - 12f) * 0.5f, r.Y + (r.Height - 12f) * 0.5f, c);
                }
            });
        }

        return list;
    }

    // ---- Crisp Vector Glyphs ----

    private static void DrawCpuGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.25f);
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
        using var pen = new Pen(c, 1.25f);
        g.DrawRectangle(pen, x + 0.8f, y + 2.5f, 10.4f, 6f);
        g.DrawLine(pen, x + 3f, y + 8.5f, x + 3f, y + 11f);
        g.DrawLine(pen, x + 6f, y + 8.5f, x + 6f, y + 11f);
        g.DrawLine(pen, x + 9f, y + 8.5f, x + 9f, y + 11f);
    }

    private static void DrawMediaGlyph(Graphics g, float x, float y, bool playing, Color c)
    {
        using var br = new SolidBrush(c);
        if (playing)
        {
            g.FillRectangle(br, x + 1.5f, y + 1f, 2.8f, 9f);
            g.FillRectangle(br, x + 6.5f, y + 1f, 2.8f, 9f);
        }
        else
        {
            g.FillPolygon(br, [new PointF(x + 2f, y + 0.8f), new PointF(x + 10f, y + 5.5f), new PointF(x + 2f, y + 10.2f)]);
        }
    }

    private static void DrawNetworkGlyph(Graphics g, float x, float y, bool wifi, bool connected, Color c)
    {
        using var pen = new Pen(c, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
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
        using var pen = new Pen(c, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float mx = x + 5f;
        g.DrawLines(pen,
        [
            new PointF(x + 1.5f, y + 3.5f),
            new PointF(x + 8.5f, y + 9.2f),
            new PointF(mx, y + 12.2f),
            new PointF(mx, y + 0.8f),
            new PointF(x + 8.5f, y + 3.8f),
            new PointF(x + 1.5f, y + 9.5f)
        ]);
    }

    private static void DrawVolumeGlyph(Graphics g, float x, float y, int pct, bool muted, Color c)
    {
        using var br = new SolidBrush(c);
        g.FillPolygon(br,
        [
            new PointF(x + 0.5f, y + 4f),
            new PointF(x + 3.5f, y + 4f),
            new PointF(x + 7f, y + 1f),
            new PointF(x + 7f, y + 11f),
            new PointF(x + 3.5f, y + 8f),
            new PointF(x + 0.5f, y + 8f)
        ]);

        using var pen = new Pen(c, 1.35f) { StartCap = LineCap.Round };
        if (muted || pct == 0)
        {
            g.DrawLine(pen, x + 9f, y + 4f, x + 13f, y + 8f);
            g.DrawLine(pen, x + 13f, y + 4f, x + 9f, y + 8f);
        }
        else
        {
            g.DrawArc(pen, x + 6f, y + 3.2f, 4.5f, 5.6f, -45, 90);
            if (pct >= 45)
                g.DrawArc(pen, x + 6.5f, y + 1.2f, 7f, 9.6f, -48, 96);
        }
    }

    private static void DrawBatteryGlyph(Graphics g, float x, float y, int pct, bool charging, Color outline, Color fill)
    {
        using var pen = new Pen(outline, 1.25f);
        g.DrawRectangle(pen, x + 0.5f, y + 1f, 15.5f, 9f);
        using (var nub = new SolidBrush(outline))
            g.FillRectangle(nub, x + 16.5f, y + 3.6f, 2f, 3.8f);

        float fillW = Math.Clamp(pct / 100f, 0f, 1f) * 12.2f;
        if (fillW > 0.5f)
        {
            using var fb = new SolidBrush(fill);
            g.FillRectangle(fb, x + 2.1f, y + 2.6f, fillW, 5.8f);
        }

        if (charging)
        {
            using var bolt = new Pen(Color.FromArgb(245, 16, 18, 22), 1.4f);
            g.DrawLines(bolt, [new PointF(x + 9.2f, y + 2f), new PointF(x + 7.2f, y + 5.6f), new PointF(x + 9.6f, y + 5.6f), new PointF(x + 7.6f, y + 9f)]);
        }
    }

    private static void DrawQuickSettingsGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.3f) { StartCap = LineCap.Round };
        using var br = new SolidBrush(c);
        g.DrawLine(pen, x + 0.5f, y + 2.8f, x + 12.5f, y + 2.8f);
        g.FillEllipse(br, x + 2.5f, y + 0.8f, 4f, 4f);
        g.DrawLine(pen, x + 0.5f, y + 8.4f, x + 12.5f, y + 8.4f);
        g.FillEllipse(br, x + 7f, y + 6.4f, 4f, 4f);
    }

    private static void DrawBellGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.3f) { StartCap = LineCap.Round, LineJoin = LineJoin.Round };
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
        {
            hit?.OnLeftClick?.Invoke();
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (hit?.OnRightClick != null)
                hit.OnRightClick();
            else
                ShowContextMenu(e.Location);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        HandleWheel(e.Location, e.Delta);
    }

    private void HandleWheel(Point localPt, int delta)
    {
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(localPt));
        if (hit is { SupportsVolumeWheel: true })
        {
            _monitor.AdjustVolume(delta > 0 ? 4 : -4);
            RenderAndCommit(force: true);
        }
    }

    private void TogglePowerPopup(string anchorId)
    {
        if (_powerPopup != null && !_powerPopup.IsDisposed)
        {
            _powerPopup.Close();
            return;
        }

        var hit = _hits.FirstOrDefault(h => h.Id == anchorId);
        int ax = hit != null ? Left + (int)(hit.Bounds.X + hit.Bounds.Width * 0.5f) : Left + Width - 80;
        int ay = IsBottom ? Top + (hit != null ? (int)hit.Bounds.Top : 0) : Top + (hit != null ? (int)hit.Bounds.Bottom : _surfH);

        _popupOpen = true;
        _powerPopup = new ToolbarPowerPopup(_cfg, new Point(ax, ay), openUpward: IsBottom, onClosed: () =>
        {
            _popupOpen = false;
            _powerPopup = null;
        });
        _powerPopup.Show();
        _powerPopup.Activate();
    }

    private void ShowContextMenu(Point localPt)
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
        menu.Items.Add("Fancy Toolbar Settings...", null, (_, _) => _onOpenSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Task Manager", null, (_, _) => OpenTaskManager());
        menu.Items.Add("Quick Settings (Win+A)", null, (_, _) => ToolbarSystemMonitor.OpenQuickSettings());
        menu.Items.Add("Power & User Menu...", null, (_, _) => TogglePowerPopup("power"));

        _popupOpen = true;
        menu.Closed += (_, _) =>
        {
            _popupOpen = false;
            menu.Dispose();
        };
        menu.Show(this, localPt);
    }

    private static void OpenTaskManager() => TryStart("taskmgr.exe", "");

    private static void OpenTaskView()
    {
        keybd_event(0x5B /* LWin */, 0, 0, UIntPtr.Zero);
        keybd_event(0x09 /* Tab */, 0, 0, UIntPtr.Zero);
        keybd_event(0x09, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    private static void TryStart(string file, string args)
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); } catch { }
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
        if (disposing)
        {
            _tickTimer.Stop();
            _tickTimer.Dispose();
            try { _powerPopup?.Close(); } catch { }
            _powerPopup?.Dispose();
            _textFont?.Dispose();
            _boldFont?.Dispose();
            _smallFont?.Dispose();
            _centerFmt.Dispose();
            _leftFmt.Dispose();
            DisposeSurface();
        }
        base.Dispose(disposing);
    }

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
        public override Color ToolStripDropDownBackground => Color.FromArgb(20, 24, 28);
        public override Color MenuBorder => Color.FromArgb(52, 60, 72);
        public override Color MenuItemSelected => Color.FromArgb(40, 56, 48);
        public override Color MenuItemBorder => Color.FromArgb(59, 255, 83);
        public override Color SeparatorDark => Color.FromArgb(48, 56, 66);
        public override Color SeparatorLight => Color.FromArgb(48, 56, 66);
    }
}
