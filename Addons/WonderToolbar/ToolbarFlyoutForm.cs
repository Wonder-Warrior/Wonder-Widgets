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
    PowerMenu,
    Notifications
}

/// <summary>
/// Unified flat per-pixel alpha popover providing real in-app interactive controls for every
/// Fancy Toolbar module (live Wi-Fi connect/disconnect, Bluetooth devices, CoreAudio output switcher
/// &amp; per-app Volume Mixer, Power Plan &amp; Brightness &amp; Night Warmth, Calendar, Telemetry, and Power Menu).
/// Zero Windows Settings redirects and immediate surface disposal on close.
/// </summary>
internal sealed unsafe class ToolbarFlyoutForm : Form
{
    private sealed class HitBox
    {
        public string Id = "";
        public RectangleF Bounds;
        public Action? OnClick;
    }

    private sealed class SliderHit
    {
        public string Id = "";
        public RectangleF Track;
        public Action<int> OnSetPct = _ => { };
    }

    private readonly WonderToolbarConfig _cfg;
    private readonly ToolbarSystemMonitor _monitor;
    private readonly bool _openUpward;
    private readonly Point _anchorScreenPt;
    private readonly Action _onClosed;
    private readonly Action _onStateChanged;

    private ToolbarFlyoutKind _kind;
    private ToolbarFlyoutKind? _backKind;

    private const int ShadowPad = 14;
    private int _panelW;
    private int _panelH;
    private int _surfW;
    private int _surfH;

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;

    private readonly List<HitBox> _hits = [];
    private readonly List<SliderHit> _sliders = [];
    private SliderHit? _activeSlider;
    private string _hoveredId = "";
    private string _statusMsg = "";

    // Dynamic native data loaded asynchronously (zero UI stall)
    private List<WifiNetworkInfo> _wifiList = [];
    private string _selectedSsid = "";
    private bool _wifiScanning;

    private List<BluetoothDeviceInfo> _btList = [];
    private string _selectedBtAddr = "";

    private List<AudioOutputDeviceInfo> _audioOutputs = [];
    private List<AudioAppSessionInfo> _audioSessions = [];
    private string _mediaTab = "Devices"; // Devices | Mixer

    private string _powerPlan = "Balanced";
    private int _brightnessPct = -1;
    private string _clipboardText = "";
    private static bool _dndActive;

    private DateTime _calMonth = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    private DateTime _selectedDate = DateTime.Today;
    private float _scrollY;
    private float _maxScrollY;

    private float _openAnim;
    private readonly ManualResetEventSlim _animWake = new(true);
    private readonly CancellationTokenSource _animCts = new();
    private bool _disposed;
    private Thread? _vsyncThread;
    private int _frameQueued;
    private long _lastFrameTs = Stopwatch.GetTimestamp();
    private readonly System.Windows.Forms.Timer _liveRefreshTimer;

    private readonly Font _titleFont = new("Segoe UI Semibold", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _sectionFont = new("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _valFont = new("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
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
        _anchorScreenPt = anchorScreenPt;
        _openUpward = openUpward;
        _onStateChanged = onStateChanged;
        _onClosed = onClosed;

        Text = $"Wonder Widgets - {kind}";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;

        ApplyKindGeometry();

        _liveRefreshTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _liveRefreshTimer.Tick += (_, _) =>
        {
            if (IsDisposed) return;
            if (_kind is ToolbarFlyoutKind.Performance or ToolbarFlyoutKind.Network or ToolbarFlyoutKind.Notifications)
                _monitor.Refresh(true, true, true, true, true, true, false, false);
            else if (_kind == ToolbarFlyoutKind.Media)
                _monitor.Refresh(false, false, false, false, false, true, false, true);
            else if (_kind == ToolbarFlyoutKind.QuickSettings)
                _monitor.Refresh(false, false, false, true, true, true, false, false);
            RenderAndCommit();
        };
    }

    private void ApplyKindGeometry()
    {
        (_panelW, _panelH) = _kind switch
        {
            ToolbarFlyoutKind.UserMenu      => (332, 326),
            ToolbarFlyoutKind.Performance   => (308, 332),
            ToolbarFlyoutKind.Network       => (318, 386),
            ToolbarFlyoutKind.Bluetooth     => (318, 344),
            ToolbarFlyoutKind.Media         => (318, 382),
            ToolbarFlyoutKind.QuickSettings => (316, 388),
            ToolbarFlyoutKind.Calendar      => (300, 324),
            ToolbarFlyoutKind.PowerMenu     => (348, 326),
            ToolbarFlyoutKind.Notifications => (316, 336),
            _                               => (308, 300)
        };
        _surfW = _panelW + ShadowPad * 2;
        _surfH = _panelH + ShadowPad * 2 + 8;

        Size = new Size(_surfW, _surfH);
        var scr = Screen.PrimaryScreen!.Bounds;
        int x = Math.Clamp(_anchorScreenPt.X - _surfW / 2, scr.Left + 4, scr.Right - _surfW - 4);
        int y = _openUpward
            ? Math.Max(scr.Top + 4, _anchorScreenPt.Y - _panelH - ShadowPad - 4)
            : Math.Min(scr.Bottom - _surfH - 4, _anchorScreenPt.Y - ShadowPad + 2);
        Location = new Point(x, y);
        CreateSurface(_surfW, _surfH);
    }

    private void SwitchKindInline(ToolbarFlyoutKind target, ToolbarFlyoutKind? backTarget)
    {
        _kind = target;
        _backKind = backTarget;
        _scrollY = 0;
        _maxScrollY = 0;
        _hoveredId = "";
        _statusMsg = "";
        ApplyKindGeometry();
        LoadNativeDataForCurrentKind();
        RenderAndCommit();
    }

    private void LoadNativeDataForCurrentKind(bool triggerWifiScan = false)
    {
        var kind = _kind;
        if (kind == ToolbarFlyoutKind.Notifications)
        {
            try { _clipboardText = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : ""; }
            catch { _clipboardText = ""; }
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (kind == ToolbarFlyoutKind.Network)
                {
                    _wifiScanning = triggerWifiScan;
                    var nets = ToolbarNativeControls.GetWifiNetworks(triggerScan: triggerWifiScan);
                    if (triggerWifiScan)
                    {
                        Thread.Sleep(600);
                        nets = ToolbarNativeControls.GetWifiNetworks(triggerScan: false);
                    }
                    _wifiScanning = false;
                    PostUi(() => { _wifiList = nets; RenderAndCommit(); });
                }
                else if (kind == ToolbarFlyoutKind.Bluetooth)
                {
                    var devs = ToolbarNativeControls.GetBluetoothDevices();
                    PostUi(() => { _btList = devs; RenderAndCommit(); });
                }
                else if (kind == ToolbarFlyoutKind.Media)
                {
                    var outs = ToolbarNativeControls.GetAudioOutputs();
                    var sess = ToolbarNativeControls.GetAppAudioSessions();
                    PostUi(() => { _audioOutputs = outs; _audioSessions = sess; RenderAndCommit(); });
                }
                else if (kind == ToolbarFlyoutKind.QuickSettings)
                {
                    string plan = ToolbarNativeControls.GetActivePowerPlanName();
                    int br = ToolbarNativeControls.GetBrightnessPct();
                    PostUi(() => { _powerPlan = plan; _brightnessPct = br; RenderAndCommit(); });
                }
                else if (kind == ToolbarFlyoutKind.Notifications)
                {
                    string plan = ToolbarNativeControls.GetActivePowerPlanName();
                    var outs = ToolbarNativeControls.GetAudioOutputs();
                    PostUi(() => { _powerPlan = plan; _audioOutputs = outs; RenderAndCommit(); });
                }
            }
            catch { }
        });
    }

    private void PostUi(Action act)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!IsDisposed) act(); }); } catch { }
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
        _monitor.Refresh(true, true, true, true, true, true, false, _kind == ToolbarFlyoutKind.Media);
        LoadNativeDataForCurrentKind();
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

        _openAnim = MathF.Min(1f, _openAnim + dt * 7.8f);
        RenderAndCommit();
        if (_openAnim >= 1f) _animWake.Reset();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            if (_backKind.HasValue) SwitchKindInline(_backKind.Value, null);
            else Close();
            return;
        }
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
        if (e.Button != MouseButtons.Left) return;
        for (int i = 0; i < _sliders.Count; i++)
        {
            if (RectangleF.Inflate(_sliders[i].Track, 6f, 10f).Contains(e.Location))
            {
                _activeSlider = _sliders[i];
                ApplySlider(_activeSlider, e.X);
                return;
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_activeSlider != null)
        {
            ApplySlider(_activeSlider, e.X);
            return;
        }

        string nextHov = "";
        for (int i = 0; i < _hits.Count; i++)
        {
            if (_hits[i].Bounds.Contains(e.Location)) { nextHov = _hits[i].Id; break; }
        }
        bool overSlider = _sliders.Any(s => RectangleF.Inflate(s.Track, 6f, 10f).Contains(e.Location));
        if (nextHov != _hoveredId)
        {
            _hoveredId = nextHov;
            Cursor = (!string.IsNullOrEmpty(_hoveredId) || overSlider) ? Cursors.Hand : Cursors.Default;
            RenderAndCommit();
        }
        else if (overSlider && Cursor != Cursors.Hand)
        {
            Cursor = Cursors.Hand;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_activeSlider != null) { _activeSlider = null; return; }
        if (e.Button != MouseButtons.Left) return;
        _hits.FirstOrDefault(h => h.Bounds.Contains(e.Location))?.OnClick?.Invoke();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_maxScrollY > 0.5f)
        {
            _scrollY = Math.Clamp(_scrollY - e.Delta * 0.35f, 0f, _maxScrollY);
            RenderAndCommit();
            return;
        }
        if (_kind is ToolbarFlyoutKind.Media or ToolbarFlyoutKind.QuickSettings)
        {
            _monitor.AdjustVolume(e.Delta > 0 ? 4 : -4);
            _onStateChanged();
            RenderAndCommit();
        }
    }

    private void ApplySlider(SliderHit slider, int mouseX)
    {
        if (slider.Track.Width <= 1f) return;
        float frac = Math.Clamp((mouseX - slider.Track.X) / slider.Track.Width, 0f, 1f);
        slider.OnSetPct((int)MathF.Round(frac * 100f));
        RenderAndCommit();
    }

    private void RenderAndCommit()
    {
        if (_surfaceGfx == null || _pBits == IntPtr.Zero || IsDisposed || !IsHandleCreated) return;

        new Span<byte>((void*)_pBits, _surfW * _surfH * 4).Clear();
        _hits.Clear();
        _sliders.Clear();
        _maxScrollY = 0f;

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
        Color subSurface = Color.FromArgb((int)(246 * ease), Math.Min(255, bg.R + 17), Math.Min(255, bg.G + 21), Math.Min(255, bg.B + 19));
        Color text = Color.FromArgb((int)(248 * ease), WonderTheme.FromHex(_cfg.TextColor, 255));
        Color muted = Color.FromArgb((int)(210 * ease), WonderTheme.FromHex(_cfg.MutedColor, 255));
        Color accent = Color.FromArgb((int)(255 * ease), WonderTheme.FromHex(_cfg.AccentColor, 255));
        Color divider = Color.FromArgb((int)(46 * ease), muted);

        // Soft elevation drop shadow
        for (int s = 4; s >= 1; s--)
        {
            float sp = s * 3.0f;
            int sa = Math.Clamp((int)(28 * ease * (1f - s / 5f)), 2, 28);
            using var spath = WonderTheme.RoundRect(new RectangleF(px - sp * 0.7f, py - sp * 0.3f + 3f, _panelW + sp * 1.4f, _panelH + sp * 1.1f), 10f + sp * 0.35f);
            using var sbr = new SolidBrush(Color.FromArgb(sa, 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        // Flat borderless popover surface
        using (var path = WonderTheme.RoundRect(panelR, 10f))
        {
            using var br = new SolidBrush(surface);
            g.FillPath(br, path);
            using var rim = new Pen(Color.FromArgb((int)(18 * ease), 255, 255, 255), 1f);
            g.DrawPath(rim, path);
        }

        switch (_kind)
        {
            case ToolbarFlyoutKind.UserMenu:      DrawUserMenu(g, panelR, subSurface, text, muted, accent, divider, ease); break;
            case ToolbarFlyoutKind.Performance:   DrawPerformance(g, panelR, subSurface, text, muted, accent, divider, ease); break;
            case ToolbarFlyoutKind.Network:       DrawNetwork(g, panelR, subSurface, text, muted, accent, divider, ease); break;
            case ToolbarFlyoutKind.Bluetooth:     DrawBluetooth(g, panelR, subSurface, text, muted, accent, divider, ease); break;
            case ToolbarFlyoutKind.Media:         DrawMedia(g, panelR, subSurface, text, muted, accent, divider, ease); break;
            case ToolbarFlyoutKind.QuickSettings: DrawQuickSettings(g, panelR, subSurface, text, muted, accent, divider, ease); break;
            case ToolbarFlyoutKind.Calendar:      DrawCalendar(g, panelR, subSurface, text, muted, accent, divider, ease); break;
            case ToolbarFlyoutKind.PowerMenu:     DrawPowerMenu(g, panelR, subSurface, text, muted, accent, divider, ease); break;
            case ToolbarFlyoutKind.Notifications: DrawNotifications(g, panelR, subSurface, text, muted, accent, divider, ease); break;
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

    // ---- 1. Network Popup (Live Wi-Fi Scanner + Connect/Disconnect + Active Adapter) ----
    private void DrawNetwork(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        // Top Bar (Back arrow if navigated from Quick Settings + Title + Scan button)
        float tx = x;
        if (_backKind.HasValue)
        {
            var backR = new RectangleF(x, y, 26f, 26f);
            DrawFlatButton(g, backR, "‹", "nav-back", subSurface, text, accent, ease, () => SwitchKindInline(_backKind.Value, null));
            tx += 32f;
        }
        using (var tb = new SolidBrush(text)) g.DrawString("Network & Wi-Fi", _titleFont, tb, tx, y + 4f);
        DrawFlatButton(g, new RectangleF(x + w - 62f, y, 62f, 26f), _wifiScanning ? "..." : "Scan", "wifi-scan", subSurface, text, accent, ease, () => LoadNativeDataForCurrentKind(triggerWifiScan: true));
        y += 34f;

        // Active Adapter & IPv4 Card
        var adR = new RectangleF(x, y, w, 54f);
        FillRound(g, adR, 8f, _hoveredId == "net-copy" ? Color.FromArgb((int)(46 * ease), accent) : subSurface);
        string adapter = string.IsNullOrWhiteSpace(s.AdapterName) ? (s.NetConnected ? "Connected" : "Offline") : s.AdapterName;
        string ipSub = !string.IsNullOrEmpty(_statusMsg) ? _statusMsg : (string.IsNullOrWhiteSpace(s.LocalIp) ? "No IPv4" : $"{s.LocalIp}  •  Click to copy");
        using (var ab = new SolidBrush(text)) g.DrawString(adapter, _itemFont, ab, new RectangleF(adR.X + 10f, adR.Y + 6f, adR.Width - 96f, 18f), _leftFmt);
        using (var st = new SolidBrush(s.NetConnected ? accent : Color.FromArgb((int)(235 * ease), 248, 113, 113)))
            g.DrawString(s.NetConnected ? "Online" : "Offline", _subFont, st, new RectangleF(adR.X, adR.Y + 6f, adR.Width - 10f, 18f), _rightFmt);
        using (var ib = new SolidBrush(muted)) g.DrawString(ipSub, _subFont, ib, new RectangleF(adR.X + 10f, adR.Y + 24f, adR.Width - 20f, 14f), _leftFmt);
        using (var rb = new SolidBrush(muted)) g.DrawString($"↓ {ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}    ↑ {ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}", _subFont, rb, adR.X + 10f, adR.Y + 37f);
        _hits.Add(new HitBox
        {
            Id = "net-copy",
            Bounds = adR,
            OnClick = () =>
            {
                if (!string.IsNullOrWhiteSpace(s.LocalIp))
                {
                    try { Clipboard.SetText(s.LocalIp); _statusMsg = $"Copied {s.LocalIp}"; RenderAndCommit(); } catch { }
                }
            }
        });
        y += 64f;

        using (var lb = new SolidBrush(muted)) g.DrawString($"WI-FI NETWORKS ({_wifiList.Count})", _sectionFont, lb, x + 2f, y);
        y += 18f;

        var listR = new RectangleF(x, y, w, p.Bottom - y - 12f);
        var prevClip = g.Clip;
        g.SetClip(listR);

        if (_wifiList.Count == 0)
        {
            using var mb = new SolidBrush(muted);
            g.DrawString(_wifiScanning ? "Scanning Wi-Fi networks..." : "No Wi-Fi networks detected.", _textFont, mb, listR, _centerFmt);
        }
        else
        {
            float curY = listR.Y - _scrollY;
            float totalH = 0f;
            for (int i = 0; i < _wifiList.Count; i++)
            {
                var net = _wifiList[i];
                bool sel = _selectedSsid.Equals(net.Ssid, StringComparison.OrdinalIgnoreCase);
                float rowH = sel ? 68f : 38f;
                totalH += rowH + 4f;

                var rr = new RectangleF(listR.X, curY, listR.Width - 6f, rowH);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    string rid = $"wifi:{i}";
                    bool hov = _hoveredId == rid;
                    if (sel) FillRound(g, rr, 7f, Color.FromArgb((int)(30 * ease), accent));
                    else if (hov) DrawHoverOverlay(g, rr, 7f, accent, ease);

                    DrawWifiSignalBars(g, rr.X + 10f, rr.Y + 12f, net.SignalPct, net.IsConnected ? accent : text, muted);
                    using (var nb = new SolidBrush(net.IsConnected ? accent : text))
                        g.DrawString(net.Ssid, _itemFont, nb, new RectangleF(rr.X + 30f, rr.Y + 8f, rr.Width - 108f, 20f), _leftFmt);

                    string tag = net.IsConnected ? "Connected" : (!string.IsNullOrEmpty(net.ProfileName) ? $"{net.SignalPct}%" : (net.IsSecured ? "Locked" : "Open"));
                    using (var tb = new SolidBrush(net.IsConnected ? accent : muted))
                        g.DrawString(tag, _subFont, tb, new RectangleF(rr.X, rr.Y + 9f, rr.Width - 10f, 18f), _rightFmt);

                    var captured = net;
                    if (sel)
                    {
                        var actR = new RectangleF(rr.Right - 94f, rr.Y + 34f, 84f, 26f);
                        if (net.IsConnected)
                        {
                            DrawFlatButton(g, actR, "Disconnect", $"wact:{i}", subSurface, text, accent, ease, () =>
                            {
                                _statusMsg = $"Disconnecting {captured.Ssid}...";
                                RenderAndCommit();
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    ToolbarNativeControls.DisconnectWifi(captured.InterfaceGuid);
                                    Thread.Sleep(500);
                                    LoadNativeDataForCurrentKind();
                                });
                            });
                        }
                        else if (!string.IsNullOrEmpty(net.ProfileName))
                        {
                            DrawFlatButton(g, actR, "Connect", $"wact:{i}", accent, Color.FromArgb((int)(255 * ease), 12, 16, 13), accent, ease, () =>
                            {
                                _statusMsg = $"Connecting to {captured.Ssid}...";
                                RenderAndCommit();
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    bool ok = ToolbarNativeControls.ConnectWifiProfile(captured.InterfaceGuid, captured.ProfileName);
                                    PostUi(() => { _statusMsg = ok ? $"Connected to {captured.Ssid}" : "Connection failed"; });
                                    Thread.Sleep(900);
                                    LoadNativeDataForCurrentKind();
                                });
                            });
                        }
                        else
                        {
                            using var sb = new SolidBrush(muted);
                            g.DrawString("Unsaved network", _subFont, sb, rr.X + 30f, rr.Y + 40f);
                        }
                    }

                    // Row click toggles expanded selection (if not clicking action button)
                    var rowHit = RectangleF.Intersect(new RectangleF(rr.X, rr.Y, rr.Width, 36f), listR);
                    if (rowHit.Height > 4f)
                        _hits.Add(new HitBox { Id = rid, Bounds = rowHit, OnClick = () => { _selectedSsid = sel ? "" : captured.Ssid; RenderAndCommit(); } });
                }
                curY += rowH + 4f;
            }
            _maxScrollY = MathF.Max(0f, totalH - listR.Height);
            DrawScrollbar(g, listR, totalH, accent, ease);
        }
        g.Clip = prevClip;
    }

    // ---- 2. Bluetooth Popup (Live Paired & Connected Devices List) ----
    private void DrawBluetooth(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        float tx = x;
        if (_backKind.HasValue)
        {
            DrawFlatButton(g, new RectangleF(x, y, 26f, 26f), "‹", "nav-back", subSurface, text, accent, ease, () => SwitchKindInline(_backKind.Value, null));
            tx += 32f;
        }
        int connCount = _btList.Count(d => d.IsConnected);
        using (var tb = new SolidBrush(text)) g.DrawString("Bluetooth Devices", _titleFont, tb, tx, y + 4f);
        DrawFlatButton(g, new RectangleF(x + w - 68f, y, 68f, 26f), "Refresh", "bt-ref", subSurface, text, accent, ease, () => LoadNativeDataForCurrentKind());
        y += 34f;

        var sumR = new RectangleF(x, y, w, 34f);
        FillRound(g, sumR, 7f, subSurface);
        using (var tb = new SolidBrush(text)) g.DrawString($"{_btList.Count} Paired", _itemFont, tb, sumR.X + 10f, sumR.Y + 9f);
        using (var sb = new SolidBrush(connCount > 0 ? accent : muted))
            g.DrawString(connCount > 0 ? $"{connCount} Connected" : "None Connected", _subFont, sb, new RectangleF(sumR.X, sumR.Y, sumR.Width - 10f, sumR.Height), _rightFmt);
        y += 44f;

        var listR = new RectangleF(x, y, w, p.Bottom - y - 12f);
        var prevClip = g.Clip;
        g.SetClip(listR);

        if (_btList.Count == 0)
        {
            using var mb = new SolidBrush(muted);
            g.DrawString("No paired Bluetooth devices found.", _textFont, mb, listR, _centerFmt);
        }
        else
        {
            float curY = listR.Y - _scrollY;
            float totalH = 0f;
            for (int i = 0; i < _btList.Count; i++)
            {
                var dev = _btList[i];
                bool sel = _selectedBtAddr == dev.AddressFormatted;
                float rowH = sel ? 62f : 38f;
                totalH += rowH + 4f;

                var rr = new RectangleF(listR.X, curY, listR.Width - 6f, rowH);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    string rid = $"bt:{i}";
                    if (sel) FillRound(g, rr, 7f, Color.FromArgb((int)(28 * ease), accent));
                    else if (_hoveredId == rid) DrawHoverOverlay(g, rr, 7f, accent, ease);

                    DrawBtCategoryGlyph(g, rr.X + 10f, rr.Y + 12f, dev.Category, dev.IsConnected ? accent : muted);
                    using (var nb = new SolidBrush(dev.IsConnected ? text : muted))
                        g.DrawString(dev.Name, _itemFont, nb, new RectangleF(rr.X + 30f, rr.Y + 8f, rr.Width - 108f, 20f), _leftFmt);
                    using (var st = new SolidBrush(dev.IsConnected ? accent : muted))
                        g.DrawString(dev.IsConnected ? "Connected" : "Paired", _subFont, st, new RectangleF(rr.X, rr.Y + 9f, rr.Width - 10f, 18f), _rightFmt);

                    if (sel)
                    {
                        using var db = new SolidBrush(muted);
                        g.DrawString($"{dev.Category}  •  {dev.AddressFormatted}", _subFont, db, rr.X + 30f, rr.Y + 36f);
                    }

                    var captured = dev;
                    var rowHit = RectangleF.Intersect(rr, listR);
                    if (rowHit.Height > 4f)
                        _hits.Add(new HitBox { Id = rid, Bounds = rowHit, OnClick = () => { _selectedBtAddr = sel ? "" : captured.AddressFormatted; RenderAndCommit(); } });
                }
                curY += rowH + 4f;
            }
            _maxScrollY = MathF.Max(0f, totalH - listR.Height);
            DrawScrollbar(g, listR, totalH, accent, ease);
        }
        g.Clip = prevClip;
    }

    // ---- 3. Media, Audio Output Switcher & Per-App Volume Mixer ----
    private void DrawMedia(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        // Top tab selector: Volume & Devices | App Mixer
        float tx = x;
        if (_backKind.HasValue)
        {
            DrawFlatButton(g, new RectangleF(x, y, 26f, 28f), "‹", "nav-back", subSurface, text, accent, ease, () => SwitchKindInline(_backKind.Value, null));
            tx += 32f;
        }
        float tw = (x + w - tx - 6f) * 0.5f;
        DrawTabBtn(g, new RectangleF(tx, y, tw, 28f), "Audio & Media", "mt-dev", _mediaTab == "Devices", subSurface, text, accent, ease, () => { _mediaTab = "Devices"; _scrollY = 0; RenderAndCommit(); });
        DrawTabBtn(g, new RectangleF(tx + tw + 6f, y, tw, 28f), $"App Mixer ({_audioSessions.Count})", "mt-mix", _mediaTab == "Mixer", subSurface, text, accent, ease, () => { _mediaTab = "Mixer"; _scrollY = 0; LoadNativeDataForCurrentKind(); RenderAndCommit(); });
        y += 38f;

        if (_mediaTab == "Devices")
        {
            // Master Volume
            using (var lb = new SolidBrush(muted)) g.DrawString("MASTER VOLUME", _sectionFont, lb, x + 2f, y);
            y += 18f;
            DrawSliderRow(g, new RectangleF(x, y, w, 28f), "vol-master", s.IsMuted ? 0 : s.VolumePct, s.IsMuted,
                onIconClick: () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); },
                onSetPct: pct => { _monitor.SetVolumePct(pct); _onStateChanged(); },
                isBrightness: false, text, muted, accent, ease);
            y += 34f;

            // Now Playing Media Session Card
            var msR = new RectangleF(x, y, w, 92f);
            FillRound(g, msR, 8f, subSurface);
            var artR = new RectangleF(msR.X + 10f, msR.Y + 10f, 38f, 38f);
            FillRound(g, artR, 6f, Color.FromArgb((int)(42 * ease), accent));
            using (var mb = new SolidBrush(accent)) g.DrawString("♪", _titleFont, mb, artR, _centerFmt);

            string title = string.IsNullOrWhiteSpace(s.MediaTitle) ? "No Active Media" : s.MediaTitle;
            string artist = string.IsNullOrWhiteSpace(s.MediaArtist) ? (s.MediaPlaying ? "Playing" : "Idle") : s.MediaArtist;
            using (var tb = new SolidBrush(text)) g.DrawString(title, _itemFont, tb, new RectangleF(artR.Right + 10f, msR.Y + 10f, msR.Width - 66f, 18f), _leftFmt);
            using (var ab = new SolidBrush(muted)) g.DrawString(artist, _subFont, ab, new RectangleF(artR.Right + 10f, msR.Y + 28f, msR.Width - 66f, 16f), _leftFmt);

            float by = msR.Y + 54f, cx = msR.X + msR.Width * 0.5f;
            DrawMediaTransportBtn(g, new RectangleF(cx - 56f, by, 32f, 28f), "m-prev", text, accent, ease, () => { ToolbarSystemMonitor.SendMediaPrev(); _monitor.Refresh(false, false, false, false, false, false, false, true); _onStateChanged(); });
            DrawMediaTransportBtn(g, new RectangleF(cx - 16f, by, 32f, 28f), "m-play", text, accent, ease, () => { ToolbarSystemMonitor.SendMediaPlayPause(); s.MediaPlaying = !s.MediaPlaying; _onStateChanged(); RenderAndCommit(); });
            DrawMediaTransportBtn(g, new RectangleF(cx + 24f, by, 32f, 28f), "m-next", text, accent, ease, () => { ToolbarSystemMonitor.SendMediaNext(); _monitor.Refresh(false, false, false, false, false, false, false, true); _onStateChanged(); });
            y += 102f;

            // Live Audio Output Device Switcher
            using (var lb = new SolidBrush(muted)) g.DrawString("OUTPUT DEVICES", _sectionFont, lb, x + 2f, y);
            y += 18f;

            var listR = new RectangleF(x, y, w, p.Bottom - y - 10f);
            var prevClip = g.Clip;
            g.SetClip(listR);

            float curY = listR.Y - _scrollY;
            float totalH = _audioOutputs.Count * 36f;
            for (int i = 0; i < _audioOutputs.Count; i++)
            {
                var dev = _audioOutputs[i];
                var rr = new RectangleF(listR.X, curY, listR.Width - 4f, 32f);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    string did = $"aout:{i}";
                    if (dev.IsDefault) FillRound(g, rr, 6f, Color.FromArgb((int)(34 * ease), accent));
                    else if (_hoveredId == did) DrawHoverOverlay(g, rr, 6f, accent, ease);

                    using (var dot = new SolidBrush(dev.IsDefault ? accent : Color.FromArgb((int)(90 * ease), muted)))
                        g.FillEllipse(dot, rr.X + 10f, rr.Y + 12f, 8f, 8f);
                    using (var nb = new SolidBrush(dev.IsDefault ? accent : text))
                        g.DrawString(dev.FriendlyName, _textFont, nb, new RectangleF(rr.X + 26f, rr.Y, rr.Width - 34f, rr.Height), _leftFmt);

                    var captured = dev;
                    var hitR = RectangleF.Intersect(rr, listR);
                    if (hitR.Height > 4f)
                        _hits.Add(new HitBox
                        {
                            Id = did,
                            Bounds = hitR,
                            OnClick = () =>
                            {
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    ToolbarNativeControls.SetDefaultAudioOutput(captured.DeviceId);
                                    LoadNativeDataForCurrentKind();
                                });
                            }
                        });
                }
                curY += 36f;
            }
            _maxScrollY = MathF.Max(0f, totalH - listR.Height);
            DrawScrollbar(g, listR, totalH, accent, ease);
            g.Clip = prevClip;
        }
        else
        {
            // Tab 2: Live Per-App Volume Mixer
            using (var lb = new SolidBrush(muted)) g.DrawString("ACTIVE APP SESSIONS", _sectionFont, lb, x + 2f, y);
            y += 18f;

            var listR = new RectangleF(x, y, w, p.Bottom - y - 12f);
            var prevClip = g.Clip;
            g.SetClip(listR);

            if (_audioSessions.Count == 0)
            {
                using var mb = new SolidBrush(muted);
                g.DrawString("No active audio apps right now.", _textFont, mb, listR, _centerFmt);
            }
            else
            {
                float curY = listR.Y - _scrollY;
                float totalH = _audioSessions.Count * 54f;
                for (int i = 0; i < _audioSessions.Count; i++)
                {
                    var app = _audioSessions[i];
                    var rr = new RectangleF(listR.X, curY, listR.Width - 6f, 48f);
                    if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                    {
                        FillRound(g, rr, 7f, subSurface);
                        using (var nb = new SolidBrush(text))
                            g.DrawString(app.Name, _itemFont, nb, new RectangleF(rr.X + 10f, rr.Y + 4f, rr.Width - 20f, 16f), _leftFmt);

                        var captured = app;
                        DrawSliderRow(g, new RectangleF(rr.X + 6f, rr.Y + 20f, rr.Width - 12f, 24f), $"appvol:{app.Pid}",
                            app.IsMuted ? 0 : app.VolumePct, app.IsMuted,
                            onIconClick: () =>
                            {
                                captured.IsMuted = !captured.IsMuted;
                                ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.SetAppSessionVolume(captured.Pid, null, true));
                                RenderAndCommit();
                            },
                            onSetPct: pct =>
                            {
                                captured.VolumePct = pct;
                                captured.IsMuted = pct == 0;
                                ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.SetAppSessionVolume(captured.Pid, pct, null));
                            },
                            isBrightness: false, text, muted, accent, ease);
                    }
                    curY += 54f;
                }
                _maxScrollY = MathF.Max(0f, totalH - listR.Height);
                DrawScrollbar(g, listR, totalH, accent, ease);
            }
            g.Clip = prevClip;
        }
    }

    // ---- 4. Quick Settings (All 6 Native In-App Tiles + Volume + Brightness Sliders) ----
    private void DrawQuickSettings(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        (string id, string label, bool active, Action act)[] tiles =
        [
            ("qs-net",  s.NetConnected ? (s.IsWifi ? "Wi-Fi  ›" : "Ethernet ›") : "Network ›", s.NetConnected, () => SwitchKindInline(ToolbarFlyoutKind.Network, ToolbarFlyoutKind.QuickSettings)),
            ("qs-bt",   "Bluetooth ›", false, () => SwitchKindInline(ToolbarFlyoutKind.Bluetooth, ToolbarFlyoutKind.QuickSettings)),
            ("qs-aud",  s.IsMuted ? "Muted" : "Sound On", !s.IsMuted, () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); }),
            ("qs-pwr",  _powerPlan, _powerPlan == "High Perf", () => { _powerPlan = ToolbarNativeControls.CyclePowerPlan(); RenderAndCommit(); }),
            ("qs-nl",   ToolbarNativeControls.IsNightWarmthEnabled ? "Night On" : "Night Warmth", ToolbarNativeControls.IsNightWarmthEnabled, () => { ToolbarNativeControls.ToggleNightWarmth(); RenderAndCommit(); }),
            ("qs-snip", "Screenshot", false, () => { Close(); ToolbarSystemMonitor.TriggerScreenshotSnip(); })
        ];

        float tileW = (w - 8f) * 0.5f;
        const float tileH = 70f;
        for (int i = 0; i < tiles.Length; i++)
        {
            int col = i % 2, row = i / 2;
            var tr = new RectangleF(x + col * (tileW + 8f), y + row * (tileH + 8f), tileW, tileH);
            var t = tiles[i];
            bool hov = _hoveredId == t.id;

            Color fill = t.active
                ? Color.FromArgb((int)((hov ? 238 : 215) * ease), accent)
                : (hov ? Color.FromArgb((int)(52 * ease), accent) : subSurface);
            FillRound(g, tr, 8f, fill);

            Color fg = t.active ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text;
            DrawQuickIcon(g, t.id, new RectangleF(tr.X + (tr.Width - 18f) * 0.5f, tr.Y + 14f, 18f, 18f), fg);
            using (var lb = new SolidBrush(fg))
                g.DrawString(t.label, _itemFont, lb, new RectangleF(tr.X + 6f, tr.Y + 40f, tr.Width - 12f, 20f), _centerFmt);

            _hits.Add(new HitBox { Id = t.id, Bounds = tr, OnClick = t.act });
        }

        y += 3 * (tileH + 8f) + 6f;

        // Master Volume Slider
        DrawSliderRow(g, new RectangleF(x, y, w, 28f), "qs-vol", s.IsMuted ? 0 : s.VolumePct, s.IsMuted,
            onIconClick: () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); },
            onSetPct: pct => { _monitor.SetVolumePct(pct); _onStateChanged(); },
            isBrightness: false, text, muted, accent, ease);
        y += 34f;

        // Native Screen Brightness Slider
        int brVal = _brightnessPct >= 0 ? _brightnessPct : 100;
        DrawSliderRow(g, new RectangleF(x, y, w, 28f), "qs-br", brVal, mutedIcon: false,
            onIconClick: () => { int next = brVal > 55 ? 40 : 100; _brightnessPct = next; ToolbarNativeControls.SetBrightnessPct(next); RenderAndCommit(); },
            onSetPct: pct => { _brightnessPct = Math.Clamp(pct, 5, 100); ToolbarNativeControls.SetBrightnessPct(_brightnessPct); },
            isBrightness: true, text, muted, accent, ease);
        y += 38f;

        // Footer: Battery status + inline Mixer & Power switchers
        string batInfo = s.HasBattery ? $"Battery {s.BatteryPct}%{(s.IsCharging ? " ⚡" : "")}" : "AC Power";
        using (var mb = new SolidBrush(muted)) g.DrawString(batInfo, _subFont, mb, new RectangleF(x + 2f, y, w - 144f, 28f), _leftFmt);
        DrawFlatButton(g, new RectangleF(x + w - 138f, y, 68f, 28f), "Mixer", "qs-mix", subSurface, text, accent, ease, () => { _mediaTab = "Mixer"; SwitchKindInline(ToolbarFlyoutKind.Media, ToolbarFlyoutKind.QuickSettings); });
        DrawFlatButton(g, new RectangleF(x + w - 64f, y, 64f, 28f), "Power", "qs-pm", subSurface, text, accent, ease, () => SwitchKindInline(ToolbarFlyoutKind.PowerMenu, ToolbarFlyoutKind.QuickSettings));
    }

    // ---- 5. Notifications, Focus & Clipboard Hub ----
    private void DrawNotifications(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        using (var tb = new SolidBrush(text)) g.DrawString("Focus & Status Hub", _titleFont, tb, x + 2f, y + 2f);
        DrawFlatButton(g, new RectangleF(x + w - 92f, y, 92f, 26f), _dndActive ? "DND: On" : "DND: Off", "notif-dnd", _dndActive ? accent : subSurface, _dndActive ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text, accent, ease, () =>
        {
            _dndActive = !_dndActive;
            RenderAndCommit();
        });
        y += 36f;

        // Clipboard Quick Preview Card
        using (var lb = new SolidBrush(muted)) g.DrawString("CLIPBOARD", _sectionFont, lb, x + 2f, y);
        y += 18f;
        var clipR = new RectangleF(x, y, w, 66f);
        FillRound(g, clipR, 8f, subSurface);
        string clipPreview = string.IsNullOrWhiteSpace(_clipboardText) ? "Clipboard is empty" : _clipboardText.Replace('\r', ' ').Replace('\n', ' ');
        if (clipPreview.Length > 76) clipPreview = clipPreview[..75] + "…";
        using (var cb = new SolidBrush(string.IsNullOrWhiteSpace(_clipboardText) ? muted : text))
            g.DrawString(clipPreview, _textFont, cb, new RectangleF(clipR.X + 10f, clipR.Y + 8f, clipR.Width - 20f, 34f));
        DrawFlatButton(g, new RectangleF(clipR.Right - 64f, clipR.Bottom - 26f, 56f, 20f), "Clear", "clip-clr", Color.FromArgb((int)(24 * ease), 255, 255, 255), muted, accent, ease, () =>
        {
            try { Clipboard.Clear(); _clipboardText = ""; RenderAndCommit(); } catch { }
        });
        y += 76f;

        // Live System Overview
        using (var lb = new SolidBrush(muted)) g.DrawString("SYSTEM STATUS", _sectionFont, lb, x + 2f, y);
        y += 18f;
        var defAudio = _audioOutputs.FirstOrDefault(a => a.IsDefault)?.FriendlyName ?? "Default Output";
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string upStr = up.Days > 0 ? $"{up.Days}d {up.Hours}h {up.Minutes}m" : $"{up.Hours}h {up.Minutes}m";

        (string k, string v)[] rows =
        [
            ("Network", s.NetConnected ? $"{s.AdapterName} ({s.LocalIp})" : "Offline"),
            ("Audio", defAudio),
            ("Power Plan", _powerPlan),
            ("Uptime", upStr)
        ];
        foreach (var (k, v) in rows)
        {
            var r = new RectangleF(x, y, w, 28f);
            FillRound(g, r, 6f, subSurface);
            using (var kb = new SolidBrush(muted)) g.DrawString(k, _subFont, kb, new RectangleF(r.X + 10f, r.Y, 76f, r.Height), _leftFmt);
            using (var vb = new SolidBrush(text)) g.DrawString(v, _subFont, vb, new RectangleF(r.X + 88f, r.Y, r.Width - 98f, r.Height), _rightFmt);
            y += 32f;
        }
    }

    // ---- 6. User Menu (Avatar + Corner Power/Lock Badges + Quick User Directories) ----
    private void DrawUserMenu(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 14f, w = p.Width - 28f, y = p.Y + 14f;
        string user = Environment.UserName;
        string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();

        var avR = new RectangleF(x, y, 68f, 68f);
        using (var ab = new SolidBrush(subSurface)) g.FillEllipse(ab, avR);
        using (var at = new SolidBrush(accent)) g.DrawString(initial, _avatarBigFont, at, avR, _centerFmt);

        DrawMiniCornerBadge(g, new RectangleF(avR.X - 3f, avR.Bottom - 23f, 24f, 24f), "usr-pwr", subSurface, text, accent, ease, () => SwitchKindInline(ToolbarFlyoutKind.PowerMenu, ToolbarFlyoutKind.UserMenu));
        DrawMiniCornerBadge(g, new RectangleF(avR.Right - 21f, avR.Bottom - 23f, 24f, 24f), "usr-lock", subSurface, text, accent, ease, () => { Close(); LockWorkStation(); });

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
            using (var tb = new SolidBrush(text)) g.DrawString(label, _itemFont, tb, new RectangleF(r.X + 34f, r.Y, r.Width - 60f, r.Height), _leftFmt);
            using (var cb = new SolidBrush(muted)) g.DrawString("›", _itemFont, cb, new RectangleF(r.X, r.Y, r.Width - 10f, r.Height), _rightFmt);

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
        using (var br = new SolidBrush(hov ? Color.FromArgb((int)(220 * ease), accent) : bg)) g.FillEllipse(br, r);
        using (var pen = new Pen(Color.FromArgb((int)(255 * ease), 14, 18, 16), 2f)) g.DrawEllipse(pen, r);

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
            g.DrawArc(ipen, cx - 4.2f, cy - 3.8f, 8.4f, 8.4f, -55, 290);
            g.DrawLine(ipen, cx, cy - 4.8f, cx, cy + 0.5f);
        }
        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
    }

    // ---- 7. System Performance ----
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

    // ---- 8. Calendar Popup ----
    private void DrawCalendar(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;
        DateTime now = DateTime.Now;

        var titleR = new RectangleF(x, y, w - 64f, 28f);
        if (_hoveredId == "cal-today") DrawHoverOverlay(g, titleR, 6f, accent, ease);
        using (var tb = new SolidBrush(text))
            g.DrawString(_calMonth.ToString("MMMM yyyy", CultureInfo.CurrentCulture), _titleFont, tb, new RectangleF(titleR.X + 6f, titleR.Y, titleR.Width - 8f, titleR.Height), _leftFmt);
        _hits.Add(new HitBox { Id = "cal-today", Bounds = titleR, OnClick = () => { _calMonth = new DateTime(now.Year, now.Month, 1); _selectedDate = now.Date; RenderAndCommit(); } });

        DrawFlatButton(g, new RectangleF(x + w - 58f, y, 26f, 26f), "‹", "cal-prev", subSurface, text, accent, ease, () => { _calMonth = _calMonth.AddMonths(-1); RenderAndCommit(); });
        DrawFlatButton(g, new RectangleF(x + w - 28f, y, 26f, 26f), "›", "cal-next", subSurface, text, accent, ease, () => { _calMonth = _calMonth.AddMonths(1); RenderAndCommit(); });
        y += 38f;

        string[] days = ["Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"];
        float colW = w / 7f;
        using (var mb = new SolidBrush(muted))
            for (int c = 0; c < 7; c++) g.DrawString(days[c], _itemFont, mb, new RectangleF(x + c * colW, y, colW, 20f), _centerFmt);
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
                    using var dt = new SolidBrush(isToday ? accent : (inMonth ? text : Color.FromArgb((int)(90 * ease), muted)));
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

    // ---- 9. 3x2 Power Menu ----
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
            ("pm-lock",    "Lock",      false, () => LockWorkStation()),
            ("pm-sleep",   "Sleep",     false, () => SetSuspendState(false, false, false)),
            ("pm-signout", "Sign Out",  false, () => ExitWindowsEx(0, 0)),
            ("pm-tm",      "Task Mgr",  false, () => TryStart("taskmgr.exe", "")),
            ("pm-restart", "Restart",   false, () => TryStart("shutdown.exe", "/r /t 0")),
            ("pm-shut",    "Shut Down", true,  () => TryStart("shutdown.exe", "/s /t 0"))
        ];

        const float gap = 12f;
        float tileSz = (w - gap * 2f) / 3f;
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

    // ---- Shared UI Primitives & Vector Glyphs ----

    private void DrawSliderRow(
        Graphics g, RectangleF r, string id, int pct, bool mutedIcon,
        Action onIconClick, Action<int> onSetPct, bool isBrightness,
        Color text, Color muted, Color accent, float ease)
    {
        var iconR = new RectangleF(r.X, r.Y + (r.Height - 24f) * 0.5f, 24f, 24f);
        if (_hoveredId == id + ":ico") DrawHoverOverlay(g, iconR, 5f, accent, ease);
        if (isBrightness) DrawSunGlyph(g, iconR.X + 5f, iconR.Y + 5f, text);
        else DrawSpeakerGlyph(g, iconR.X + 5f, iconR.Y + 6f, mutedIcon || pct == 0, mutedIcon ? muted : text);
        _hits.Add(new HitBox { Id = id + ":ico", Bounds = iconR, OnClick = onIconClick });

        var trackR = new RectangleF(r.X + 32f, r.Y + (r.Height - 5f) * 0.5f, r.Width - 72f, 5f);
        _sliders.Add(new SliderHit { Id = id, Track = trackR, OnSetPct = onSetPct });

        FillRound(g, trackR, 2.5f, Color.FromArgb((int)(45 * ease), 255, 255, 255));
        float frac = Math.Clamp(pct / 100f, 0f, 1f);
        if (frac > 0.005f)
            FillRound(g, new RectangleF(trackR.X, trackR.Y, MathF.Max(5f, trackR.Width * frac), trackR.Height), 2.5f, accent);

        float tx = trackR.X + trackR.Width * frac;
        using (var tb = new SolidBrush(text)) g.FillEllipse(tb, tx - 5.5f, trackR.Y - 3.25f, 11f, 11f);
        using (var vb = new SolidBrush(muted))
            g.DrawString($"{pct}%", _subFont, vb, new RectangleF(r.Right - 34f, r.Y, 34f, r.Height), _rightFmt);
    }

    private void DrawTabBtn(Graphics g, RectangleF r, string label, string id, bool active, Color subSurface, Color text, Color accent, float ease, Action onClick)
    {
        bool hov = _hoveredId == id;
        Color fill = active ? accent : (hov ? Color.FromArgb((int)(52 * ease), accent) : subSurface);
        FillRound(g, r, 6f, fill);
        using var tb = new SolidBrush(active ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text);
        g.DrawString(label, _itemFont, tb, r, _centerFmt);
        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
    }

    private void DrawFlatButton(Graphics g, RectangleF r, string label, string id, Color bgCol, Color fgCol, Color accent, float ease, Action onClick)
    {
        bool hov = _hoveredId == id;
        FillRound(g, r, 6f, hov && bgCol != accent ? Color.FromArgb((int)(54 * ease), accent) : bgCol);
        using var tb = new SolidBrush(fgCol);
        g.DrawString(label, _itemFont, tb, r, _centerFmt);
        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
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

    private void DrawScrollbar(Graphics g, RectangleF viewport, float totalH, Color accent, float ease)
    {
        if (totalH <= viewport.Height + 1f || _maxScrollY <= 0.5f) return;
        float thumbH = MathF.Max(22f, viewport.Height * (viewport.Height / totalH));
        float thumbY = viewport.Y + (_scrollY / _maxScrollY) * (viewport.Height - thumbH);
        FillRound(g, new RectangleF(viewport.Right - 3.5f, thumbY, 3f, thumbH), 1.5f, Color.FromArgb((int)(110 * ease), accent));
    }

    private static void DrawHoverOverlay(Graphics g, RectangleF r, float radius, Color accent, float ease) =>
        FillRound(g, r, radius, Color.FromArgb((int)(50 * ease), accent));

    private static void FillRound(Graphics g, RectangleF r, float radius, Color col)
    {
        using var p = WonderTheme.RoundRect(r, radius);
        using var b = new SolidBrush(col);
        g.FillPath(b, p);
    }

    private static void DrawWifiSignalBars(Graphics g, float x, float y, int pct, Color active, Color inactive)
    {
        int bars = pct >= 75 ? 4 : pct >= 50 ? 3 : pct >= 25 ? 2 : 1;
        for (int b = 0; b < 4; b++)
        {
            float bh = 3.5f + b * 2.5f;
            using var br = new SolidBrush(b < bars ? active : Color.FromArgb(65, inactive));
            g.FillRectangle(br, x + b * 3.5f, y + (12f - bh), 2.3f, bh);
        }
    }

    private static void DrawBtCategoryGlyph(Graphics g, float x, float y, string cat, Color c)
    {
        using var pen = new Pen(c, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (cat)
        {
            case "Audio":
                g.DrawArc(pen, x + 1f, y + 1f, 11f, 11f, 180, 180);
                g.DrawRectangle(pen, x + 0.5f, y + 6.5f, 2.8f, 4.5f);
                g.DrawRectangle(pen, x + 9.7f, y + 6.5f, 2.8f, 4.5f);
                break;
            case "Input":
                g.DrawEllipse(pen, x + 2.5f, y + 0.5f, 8f, 12f);
                g.DrawLine(pen, x + 6.5f, y + 2.5f, x + 6.5f, y + 5.5f);
                break;
            case "Phone":
                g.DrawRectangle(pen, x + 3f, y + 0.5f, 7f, 12f);
                g.DrawLine(pen, x + 5.5f, y + 10.5f, x + 7.5f, y + 10.5f);
                break;
            default:
                g.DrawLines(pen, [new PointF(x + 3f, y + 3f), new PointF(x + 10f, y + 9f), new PointF(x + 6.5f, y + 12f), new PointF(x + 6.5f, y + 0.5f), new PointF(x + 10f, y + 3.5f), new PointF(x + 3f, y + 9.5f)]);
                break;
        }
    }

    private static void DrawSunGlyph(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.3f) { StartCap = LineCap.Round };
        float cx = x + 7f, cy = y + 7f;
        g.DrawEllipse(pen, cx - 3f, cy - 3f, 6f, 6f);
        for (int i = 0; i < 8; i++)
        {
            float ang = i * MathF.PI * 0.25f;
            g.DrawLine(pen, cx + MathF.Cos(ang) * 4.8f, cy + MathF.Sin(ang) * 4.8f, cx + MathF.Cos(ang) * 6.4f, cy + MathF.Sin(ang) * 6.4f);
        }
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
            case "qs-pwr":
                g.DrawLines(pen, [new PointF(cx + 1.5f, r.Y + 1.5f), new PointF(cx - 4f, cy + 1f), new PointF(cx + 0.5f, cy + 1f), new PointF(cx - 1.5f, r.Bottom - 1.5f), new PointF(cx + 4.5f, cy - 1f), new PointF(cx, cy - 1f), new PointF(cx + 1.5f, r.Y + 1.5f)]);
                break;
            case "qs-nl":
                g.DrawArc(pen, r.X + 2.5f, r.Y + 2, 13, 13, 35, 230);
                break;
            case "qs-snip":
                g.DrawRectangle(pen, r.X + 2, r.Y + 3.5f, 14, 11);
                g.DrawLine(pen, cx, r.Y + 1.5f, cx, r.Y + 5.5f);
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
            DisposeSurface();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("user32.dll")] private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
