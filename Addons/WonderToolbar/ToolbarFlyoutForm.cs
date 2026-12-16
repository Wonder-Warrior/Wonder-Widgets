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
    Keyboard,
    Notifications
}

/// <summary>
/// Full-featured native flat per-pixel alpha popover hosting all interactive Fancy Toolbar modules:
/// - Network (Wi-Fi radio toggle, 2.4G/5G/6G bands, inline password connect, disconnect, IPv4 copy)
/// - Bluetooth (paired/connected devices, live battery %, inline Connect/Disconnect)
/// - Media &amp; Audio (3 tabs: Blurred-art Media Sessions w/ scrubbable seek bar, Output+Mic Devices, App Mixer w/ app icons)
/// - User Menu (real Windows profile pic, corner Power/Lock badges, expandable inline file lists)
/// - Calendar (Month view + clickable 3x4 Year/Months picker)
/// - Keyboard Layout Selector (instant layout switching)
/// - System Telemetry (CPU/RAM/GPU sparklines + Disk C: + Network)
/// - Quick Settings (drill-down Wi-Fi/BT, Mute, Power Plan, Night Warmth, Screenshot, Volume + Brightness)
/// - Focus &amp; Status Hub (Do Not Disturb, Clipboard preview, live overview)
/// </summary>
internal sealed unsafe class ToolbarFlyoutForm : Form
{
    private sealed class HitBox { public string Id = ""; public RectangleF Bounds; public Action? OnClick; }
    private sealed class SliderHit { public string Id = ""; public RectangleF Track; public Action<int> OnSetPct = _ => { }; }

    public static bool IsDndActive { get; private set; } = ToolbarNativeControls.GetWindowsDndEnabled();
    private static readonly HashSet<long> _dismissedToastIds = [];

    private readonly WonderToolbarConfig _cfg;
    private readonly ToolbarSystemMonitor _monitor;
    private readonly Rectangle _screenBounds;
    private readonly bool _openUpward;
    private readonly Point _anchorScreenPt;
    private readonly Action _onOpenPowerModal;
    private readonly Action _onClosed;
    private readonly Action _onStateChanged;

    private ToolbarFlyoutKind _kind;
    private ToolbarFlyoutKind? _backKind;

    private const int ShadowPad = 14;
    private int _panelW, _panelH, _surfW, _surfH;

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;

    private readonly List<HitBox> _hits = [];
    private readonly List<SliderHit> _sliders = [];
    private SliderHit? _activeSlider;
    private string _hoveredId = "";
    private string _statusMsg = "";

    // Network state + inline password entry for unsaved secured Wi-Fi
    private List<WifiNetworkInfo> _wifiList = [];
    private Guid _wifiIface = Guid.Empty;
    private bool _wifiRadioOn = true;
    private string _selectedSsid = "";
    private string _wifiPassword = "";
    private bool _wifiScanning;

    // Bluetooth state
    private List<BluetoothDeviceInfo> _btList = [];
    private bool _btRadioOn = true;
    private string _selectedBtAddr = "";

    // Media & Audio state (3 tabs: Media | Devices | Mixer)
    private List<AudioDeviceInfo> _audioOutputs = [];
    private List<AudioDeviceInfo> _audioInputs = [];
    private List<AudioAppSessionInfo> _audioSessions = [];
    private bool _audioLoaded;
    private string _mediaTab = "Media";
    private long _lastAppVolPushTick;
    private (List<uint> Pids, int Pct)? _pendingAppVolFlush;

    // Notifications state
    private List<WindowsToastInfo> _toasts = [];
    private bool _toastsLoaded;

    // User Menu expandable directories
    private string _expandedDirId = "";
    private List<UserFileEntry> _expandedFiles = [];

    // Keyboard layouts
    private List<KeyboardLayoutEntry> _kbLayouts = [];

    // Calendar month/year state
    private DateTime _calMonth = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    private DateTime _selectedDate = DateTime.Today;
    private bool _calYearView;

    // Quick settings & HDR state
    private string _powerPlan = "Balanced";
    private int _brightnessPct = -1;
    private bool _hdrSupported;
    private bool _hdrEnabled;
    private string _clipboardText = "";

    private float _scrollY, _maxScrollY;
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
    private readonly Font _valFont = new("Segoe UI", 14.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _itemFont = new("Segoe UI Semibold", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _textFont = new("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _subFont = new("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _avatarBigFont = new("Segoe UI", 26f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly StringFormat _centerFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private readonly StringFormat _leftFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private readonly StringFormat _rightFmt = new() { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

    public ToolbarFlyoutKind Kind => _kind;

    public ToolbarFlyoutForm(
        WonderToolbarConfig cfg,
        ToolbarSystemMonitor monitor,
        ToolbarFlyoutKind kind,
        Point anchorScreenPt,
        Rectangle screenBounds,
        bool openUpward,
        Action onOpenPowerModal,
        Action onStateChanged,
        Action onClosed)
    {
        _cfg = cfg;
        _monitor = monitor;
        _kind = kind;
        _anchorScreenPt = anchorScreenPt;
        _screenBounds = screenBounds;
        _openUpward = openUpward;
        _onOpenPowerModal = onOpenPowerModal;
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
            if (IsDisposed || _activeSlider != null) return;
            if (_kind is ToolbarFlyoutKind.Performance or ToolbarFlyoutKind.Network)
                _monitor.Refresh(true, true, true, true, true, true, true, true, false, false);
            else if (_kind == ToolbarFlyoutKind.Media)
                _monitor.Refresh(false, false, false, false, false, false, false, true, false, true);
            else if (_kind == ToolbarFlyoutKind.QuickSettings)
                _monitor.Refresh(false, false, false, false, false, true, true, true, false, false);
            RenderAndCommit();
        };
    }

    private void ApplyKindGeometry()
    {
        (_panelW, _panelH) = _kind switch
        {
            ToolbarFlyoutKind.UserMenu      => (344, 412),
            ToolbarFlyoutKind.Performance   => (316, 408),
            ToolbarFlyoutKind.Network       => (326, 412),
            ToolbarFlyoutKind.Bluetooth     => (324, 368),
            ToolbarFlyoutKind.Media         => (328, 406),
            ToolbarFlyoutKind.QuickSettings => (316, 388),
            ToolbarFlyoutKind.Calendar      => (304, 330),
            ToolbarFlyoutKind.Keyboard      => (284, 240),
            ToolbarFlyoutKind.Notifications => (328, 412),
            _                               => (310, 320)
        };
        _surfW = _panelW + ShadowPad * 2;
        _surfH = _panelH + ShadowPad * 2 + 8;

        Size = new Size(_surfW, _surfH);
        int x = Math.Clamp(_anchorScreenPt.X - _surfW / 2, _screenBounds.Left + 4, _screenBounds.Right - _surfW - 4);
        int y = _openUpward
            ? Math.Max(_screenBounds.Top + 4, _anchorScreenPt.Y - _panelH - ShadowPad - 4)
            : Math.Min(_screenBounds.Bottom - _surfH - 4, _anchorScreenPt.Y - ShadowPad + 2);
        Location = new Point(x, y);
        CreateSurface(_surfW, _surfH);
    }

    private void SwitchKindInline(ToolbarFlyoutKind target, ToolbarFlyoutKind? backTarget)
    {
        _kind = target;
        _backKind = backTarget;
        _scrollY = _maxScrollY = 0;
        _hoveredId = "";
        _statusMsg = "";
        _wifiPassword = "";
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
        else if (kind == ToolbarFlyoutKind.Keyboard)
        {
            _kbLayouts = ToolbarNativeControls.GetInstalledKeyboardLayouts();
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (kind == ToolbarFlyoutKind.Network)
                {
                    _wifiScanning = triggerWifiScan;
                    var (nets, iface, radio) = ToolbarNativeControls.GetWifiState(triggerScan: triggerWifiScan);
                    if (triggerWifiScan) { Thread.Sleep(600); (nets, iface, radio) = ToolbarNativeControls.GetWifiState(false); }
                    _wifiScanning = false;
                    PostUi(() => { _wifiList = nets; _wifiIface = iface; _wifiRadioOn = radio; RenderAndCommit(); });
                }
                else if (kind == ToolbarFlyoutKind.Bluetooth)
                {
                    bool btOn = ToolbarNativeControls.GetBluetoothRadioOn();
                    var devs = ToolbarNativeControls.GetBluetoothDevices();
                    var outs = ToolbarNativeControls.GetAudioDevices(inputs: false);
                    PostUi(() => { _btRadioOn = btOn; _btList = devs; _audioOutputs = outs; RenderAndCommit(); });
                }
                else if (kind == ToolbarFlyoutKind.Media)
                {
                    var outs = ToolbarNativeControls.GetAudioDevices(inputs: false);
                    var ins = ToolbarNativeControls.GetAudioDevices(inputs: true);
                    var sess = ToolbarNativeControls.GetAppAudioSessions();
                    PostUi(() => { _audioOutputs = outs; _audioInputs = ins; _audioSessions = sess; _audioLoaded = true; RenderAndCommit(); });
                }
                else if (kind == ToolbarFlyoutKind.QuickSettings)
                {
                    string plan = ToolbarNativeControls.GetActivePowerPlanName();
                    int br = ToolbarNativeControls.GetBrightnessPct();
                    bool btOn = ToolbarNativeControls.GetBluetoothRadioOn();
                    var (hdrSup, hdrOn) = ToolbarNativeControls.GetHdrState();
                    PostUi(() => { _powerPlan = plan; _brightnessPct = br; _btRadioOn = btOn; _hdrSupported = hdrSup; _hdrEnabled = hdrOn; RenderAndCommit(); });
                }
                else if (kind == ToolbarFlyoutKind.Notifications)
                {
                    bool dnd = ToolbarNativeControls.GetWindowsDndEnabled();
                    var rawToasts = ToolbarNativeControls.GetRecentWindowsNotifications(16);
                    var filtered = rawToasts.Where(t => !_dismissedToastIds.Contains(t.Id)).ToList();
                    PostUi(() => { IsDndActive = dnd; _toasts = filtered; _toastsLoaded = true; RenderAndCommit(); });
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
        _monitor.Refresh(true, true, true, true, true, true, true, true, false, _kind == ToolbarFlyoutKind.Media, _kind == ToolbarFlyoutKind.Keyboard);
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
                    catch { Interlocked.Exchange(ref _frameQueued, 0); break; }
                }
            }
        }) { IsBackground = true, Name = "WonderToolbar.FlyoutVSync" };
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

    private bool IsTypingWifiPassword()
    {
        if (_kind != ToolbarFlyoutKind.Network || string.IsNullOrEmpty(_selectedSsid)) return false;
        var net = _wifiList.FirstOrDefault(n => n.Ssid.Equals(_selectedSsid, StringComparison.OrdinalIgnoreCase));
        return net != null && !net.IsConnected && string.IsNullOrEmpty(net.ProfileName) && net.IsSecured;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            if (_backKind.HasValue) SwitchKindInline(_backKind.Value, null);
            else Close();
            return;
        }
        if (IsTypingWifiPassword())
        {
            if (e.KeyCode == Keys.Back && _wifiPassword.Length > 0)
            {
                _wifiPassword = e.Control ? "" : _wifiPassword[..^1];
                RenderAndCommit();
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Enter && _wifiPassword.Length >= 8)
            {
                var net = _wifiList.FirstOrDefault(n => n.Ssid.Equals(_selectedSsid, StringComparison.OrdinalIgnoreCase));
                if (net != null) ConnectUnsavedWifi(net);
                e.Handled = true;
                return;
            }
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (IsTypingWifiPassword() && !char.IsControl(e.KeyChar) && _wifiPassword.Length < 63)
        {
            _wifiPassword += e.KeyChar;
            RenderAndCommit();
            e.Handled = true;
            return;
        }
        base.OnKeyPress(e);
    }

    private void ConnectUnsavedWifi(WifiNetworkInfo net)
    {
        string pass = _wifiPassword;
        _statusMsg = $"Connecting to {net.Ssid}...";
        RenderAndCommit();
        ThreadPool.QueueUserWorkItem(_ =>
        {
            bool ok = ToolbarNativeControls.ConnectWifiWithPassword(net.InterfaceGuid, net.Ssid, pass, net.IsSecured);
            PostUi(() => { _statusMsg = ok ? $"Connected to {net.Ssid}" : "Wrong password or failed"; _wifiPassword = ""; });
            Thread.Sleep(1100);
            LoadNativeDataForCurrentKind();
        });
    }

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if (!IsDisposed) Close(); }
    protected override void OnFormClosed(FormClosedEventArgs e) { base.OnFormClosed(e); _onClosed(); }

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
        if (_activeSlider != null) { ApplySlider(_activeSlider, e.X); return; }

        string nextHov = "";
        for (int i = 0; i < _hits.Count; i++)
            if (_hits[i].Bounds.Contains(e.Location)) { nextHov = _hits[i].Id; break; }
        bool overSlider = _sliders.Any(s => RectangleF.Inflate(s.Track, 6f, 10f).Contains(e.Location));
        if (nextHov != _hoveredId)
        {
            _hoveredId = nextHov;
            Cursor = (!string.IsNullOrEmpty(_hoveredId) || overSlider) ? Cursors.Hand : Cursors.Default;
            RenderAndCommit();
        }
        else if (overSlider && Cursor != Cursors.Hand) Cursor = Cursors.Hand;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_activeSlider != null)
        {
            _activeSlider = null;
            if (_pendingAppVolFlush.HasValue)
            {
                var pending = _pendingAppVolFlush.Value;
                _pendingAppVolFlush = null;
                ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.SetAppSessionVolume(pending.Pids, pending.Pct, null));
            }
            return;
        }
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
        float px = ShadowPad, py = ShadowPad + 4f + slideY;
        var panelR = new RectangleF(px, py, _panelW, _panelH);

        Color bg = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color surface = Color.FromArgb((int)(246 * ease), Math.Min(255, bg.R + 6), Math.Min(255, bg.G + 8), Math.Min(255, bg.B + 7));
        Color subSurface = Color.FromArgb((int)(246 * ease), Math.Min(255, bg.R + 17), Math.Min(255, bg.G + 21), Math.Min(255, bg.B + 19));
        Color text = Color.FromArgb((int)(248 * ease), WonderTheme.FromHex(_cfg.TextColor, 255));
        Color muted = Color.FromArgb((int)(210 * ease), WonderTheme.FromHex(_cfg.MutedColor, 255));
        Color accent = Color.FromArgb((int)(255 * ease), WonderTheme.FromHex(_cfg.AccentColor, 255));
        Color divider = Color.FromArgb((int)(46 * ease), muted);

        for (int s = 4; s >= 1; s--)
        {
            float sp = s * 3.0f;
            using var spath = WonderTheme.RoundRect(new RectangleF(px - sp * 0.7f, py - sp * 0.3f + 3f, _panelW + sp * 1.4f, _panelH + sp * 1.1f), 10f + sp * 0.35f);
            using var sbr = new SolidBrush(Color.FromArgb(Math.Clamp((int)(28 * ease * (1f - s / 5f)), 2, 28), 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        using (var path = WonderTheme.RoundRect(panelR, 10f))
        {
            using var br = new SolidBrush(surface); g.FillPath(br, path);
            using var rim = new Pen(Color.FromArgb((int)(18 * ease), 255, 255, 255), 1f); g.DrawPath(rim, path);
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
            case ToolbarFlyoutKind.Keyboard:      DrawKeyboard(g, panelR, subSurface, text, muted, accent, divider, ease); break;
            case ToolbarFlyoutKind.Notifications: DrawNotifications(g, panelR, subSurface, text, muted, accent, divider, ease); break;
        }

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        var ptDst = new Win32.POINT { X = Left, Y = Top };
        var size = new Win32.SIZE { CX = _surfW, CY = _surfH };
        var ptSrc = new Win32.POINT { X = 0, Y = 0 };
        var blend = new Win32.BLENDFUNCTION { BlendOp = Win32.AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = Win32.AC_SRC_ALPHA };
        Win32.UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref size, _hdcMem, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);
    }

    // ---- 1. Network Popup (Wi-Fi Radio Switch, 2.4G/5G/6G Bands, Inline Password Entry, Connect/Disconnect) ----
    private void DrawNetwork(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        float tx = x;
        if (_backKind.HasValue)
        {
            DrawFlatButton(g, new RectangleF(x, y, 26f, 26f), "‹", "nav-back", subSurface, text, accent, ease, () => SwitchKindInline(_backKind.Value, null));
            tx += 32f;
        }
        using (var tb = new SolidBrush(text)) g.DrawString("Network & Wi-Fi", _titleFont, tb, tx, y + 4f);

        // Wi-Fi Radio Switch + Scan
        DrawFlatButton(g, new RectangleF(x + w - 118f, y, 54f, 26f), _wifiRadioOn ? "On" : "Off", "wifi-rad",
            _wifiRadioOn ? accent : subSurface, _wifiRadioOn ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text, accent, ease, () =>
            {
                bool next = !_wifiRadioOn;
                _wifiRadioOn = next;
                _statusMsg = next ? "Turning Wi-Fi on..." : "Turning Wi-Fi off...";
                RenderAndCommit();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    ToolbarNativeControls.SetWifiRadioState(_wifiIface, next);
                    Thread.Sleep(900);
                    PostUi(() => _statusMsg = "");
                    LoadNativeDataForCurrentKind(triggerWifiScan: next);
                });
            });
        DrawFlatButton(g, new RectangleF(x + w - 58f, y, 58f, 26f), _wifiScanning ? "..." : "Scan", "wifi-scan", subSurface, text, accent, ease, () => LoadNativeDataForCurrentKind(true));
        y += 34f;

        // Active Adapter & IPv4 Card
        var adR = new RectangleF(x, y, w, 52f);
        FillRound(g, adR, 8f, _hoveredId == "net-copy" ? Color.FromArgb((int)(44 * ease), accent) : subSurface);
        string adapter = string.IsNullOrWhiteSpace(s.AdapterName) ? (s.NetConnected ? "Connected" : "Offline") : s.AdapterName;
        string ipSub = !string.IsNullOrEmpty(_statusMsg) ? _statusMsg : (string.IsNullOrWhiteSpace(s.LocalIp) ? "No IPv4" : $"{s.LocalIp}  •  Click to copy");
        using (var ab = new SolidBrush(text)) g.DrawString(adapter, _itemFont, ab, new RectangleF(adR.X + 10f, adR.Y + 5f, adR.Width - 96f, 18f), _leftFmt);
        using (var st = new SolidBrush(s.NetConnected ? accent : Color.FromArgb((int)(235 * ease), 248, 113, 113)))
            g.DrawString(s.NetConnected ? "Online" : "Offline", _subFont, st, new RectangleF(adR.X, adR.Y + 5f, adR.Width - 10f, 18f), _rightFmt);
        using (var ib = new SolidBrush(muted)) g.DrawString(ipSub, _subFont, ib, new RectangleF(adR.X + 10f, adR.Y + 22f, adR.Width - 20f, 14f), _leftFmt);
        using (var rb = new SolidBrush(muted)) g.DrawString($"↓ {ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}    ↑ {ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}", _subFont, rb, adR.X + 10f, adR.Y + 35f);
        _hits.Add(new HitBox { Id = "net-copy", Bounds = adR, OnClick = () => { if (!string.IsNullOrWhiteSpace(s.LocalIp)) try { Clipboard.SetText(s.LocalIp); _statusMsg = $"Copied {s.LocalIp}"; RenderAndCommit(); } catch { } } });
        y += 60f;

        using (var lb = new SolidBrush(muted)) g.DrawString($"WI-FI NETWORKS ({_wifiList.Count})", _sectionFont, lb, x + 2f, y);
        y += 18f;

        var listR = new RectangleF(x, y, w, p.Bottom - y - 12f);
        var prevClip = g.Clip; g.SetClip(listR);

        if (!_wifiRadioOn)
        {
            using var mb = new SolidBrush(muted);
            g.DrawString("Wi-Fi is turned off.", _textFont, mb, listR, _centerFmt);
        }
        else if (_wifiList.Count == 0)
        {
            using var mb = new SolidBrush(muted);
            g.DrawString(_wifiScanning ? "Scanning networks..." : "No Wi-Fi networks found.", _textFont, mb, listR, _centerFmt);
        }
        else
        {
            float curY = listR.Y - _scrollY;
            float totalH = 0f;
            for (int i = 0; i < _wifiList.Count; i++)
            {
                var net = _wifiList[i];
                bool sel = _selectedSsid.Equals(net.Ssid, StringComparison.OrdinalIgnoreCase);
                bool needsPass = sel && !net.IsConnected && string.IsNullOrEmpty(net.ProfileName) && net.IsSecured;
                float rowH = sel ? (needsPass ? 96f : 68f) : 38f;
                totalH += rowH + 4f;

                var rr = new RectangleF(listR.X, curY, listR.Width - 6f, rowH);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    string rid = $"wifi:{i}";
                    if (sel) FillRound(g, rr, 7f, Color.FromArgb((int)(28 * ease), accent));
                    else if (_hoveredId == rid) DrawHoverOverlay(g, rr, 7f, accent, ease);

                    DrawWifiSignalBars(g, rr.X + 10f, rr.Y + 12f, net.SignalPct, net.IsConnected ? accent : text, muted);
                    using (var nb = new SolidBrush(net.IsConnected ? accent : text))
                        g.DrawString(net.Ssid, _itemFont, nb, new RectangleF(rr.X + 30f, rr.Y + 8f, rr.Width - 134f, 20f), _leftFmt);

                    // 2.4G / 5G / 6G Band Badge
                    if (!string.IsNullOrEmpty(net.Band))
                    {
                        var br = new RectangleF(rr.Right - 96f, rr.Y + 10f, 30f, 16f);
                        FillRound(g, br, 4f, subSurface);
                        using var bb = new SolidBrush(muted);
                        g.DrawString(net.Band, _subFont, bb, br, _centerFmt);
                    }

                    string tag = net.IsConnected ? "Connected" : (net.IsInRange ? $"{net.SignalPct}%" : "Saved");
                    using (var tb = new SolidBrush(net.IsConnected ? accent : muted))
                        g.DrawString(tag, _subFont, tb, new RectangleF(rr.X, rr.Y + 9f, rr.Width - 8f, 18f), _rightFmt);

                    var captured = net;
                    if (sel)
                    {
                        if (needsPass)
                        {
                            // Inline Wi-Fi password input field
                            var passR = new RectangleF(rr.X + 10f, rr.Y + 34f, rr.Width - 20f, 26f);
                            FillRound(g, passR, 5f, Color.FromArgb((int)(210 * ease), 10, 14, 12));
                            using (var ppen = new Pen(Color.FromArgb((int)(140 * ease), accent), 1f))
                            using (var pp = WonderTheme.RoundRect(passR, 5f)) g.DrawPath(ppen, pp);

                            string shown = string.IsNullOrEmpty(_wifiPassword) ? "Type Wi-Fi password..." : new string('•', _wifiPassword.Length);
                            using var pb = new SolidBrush(string.IsNullOrEmpty(_wifiPassword) ? muted : text);
                            g.DrawString(shown, _subFont, pb, new RectangleF(passR.X + 8f, passR.Y, passR.Width - 16f, passR.Height), _leftFmt);

                            DrawFlatButton(g, new RectangleF(rr.Right - 88f, rr.Y + 64f, 78f, 24f), "Connect", $"wact:{i}", accent, Color.FromArgb((int)(255 * ease), 12, 16, 13), accent, ease, () => ConnectUnsavedWifi(captured));
                        }
                        else if (net.IsConnected)
                        {
                            DrawFlatButton(g, new RectangleF(rr.Right - 94f, rr.Y + 34f, 84f, 26f), "Disconnect", $"wact:{i}", subSurface, text, accent, ease, () =>
                            {
                                _statusMsg = $"Disconnecting {captured.Ssid}..."; RenderAndCommit();
                                ThreadPool.QueueUserWorkItem(_ => { ToolbarNativeControls.DisconnectWifi(captured.InterfaceGuid); Thread.Sleep(500); LoadNativeDataForCurrentKind(); });
                            });
                        }
                        else
                        {
                            DrawFlatButton(g, new RectangleF(rr.Right - 88f, rr.Y + 34f, 78f, 26f), "Connect", $"wact:{i}", accent, Color.FromArgb((int)(255 * ease), 12, 16, 13), accent, ease, () =>
                            {
                                _statusMsg = $"Connecting to {captured.Ssid}..."; RenderAndCommit();
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    bool ok = !string.IsNullOrEmpty(captured.ProfileName)
                                        ? ToolbarNativeControls.ConnectWifiProfile(captured.InterfaceGuid, captured.ProfileName)
                                        : ToolbarNativeControls.ConnectWifiWithPassword(captured.InterfaceGuid, captured.Ssid, "", false);
                                    PostUi(() => _statusMsg = ok ? $"Connected to {captured.Ssid}" : "Connection failed");
                                    Thread.Sleep(900);
                                    LoadNativeDataForCurrentKind();
                                });
                            });
                        }
                    }

                    var rowHit = RectangleF.Intersect(new RectangleF(rr.X, rr.Y, rr.Width, 34f), listR);
                    if (rowHit.Height > 4f)
                        _hits.Add(new HitBox { Id = rid, Bounds = rowHit, OnClick = () => { _selectedSsid = sel ? "" : captured.Ssid; _wifiPassword = ""; RenderAndCommit(); } });
                }
                curY += rowH + 4f;
            }
            _maxScrollY = MathF.Max(0f, totalH - listR.Height);
            DrawScrollbar(g, listR, totalH, accent, ease);
        }
        g.Clip = prevClip;
    }

    // ---- 2. Bluetooth Popup (Radio On/Off Toggle + Live Devices + Battery % + Audio Switch + Connect/Disconnect) ----
    private void DrawBluetooth(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        float tx = x;
        if (_backKind.HasValue)
        {
            DrawFlatButton(g, new RectangleF(x, y, 26f, 26f), "‹", "nav-back", subSurface, text, accent, ease, () => SwitchKindInline(_backKind.Value, null));
            tx += 32f;
        }
        using (var tb = new SolidBrush(text)) g.DrawString("Bluetooth", _titleFont, tb, tx, y + 4f);

        // Live Bluetooth Radio Toggle (WinRT IRadioStatics — no admin required)
        DrawFlatButton(g, new RectangleF(x + w - 126f, y, 52f, 26f), _btRadioOn ? "On" : "Off", "bt-rad",
            _btRadioOn ? accent : subSurface, _btRadioOn ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text, accent, ease, () =>
            {
                bool next = !_btRadioOn;
                _btRadioOn = next;
                _statusMsg = next ? "Turning Bluetooth on..." : "Turning Bluetooth off...";
                RenderAndCommit();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    bool ok = ToolbarNativeControls.SetBluetoothRadioOn(next);
                    Thread.Sleep(850);
                    PostUi(() => _statusMsg = ok ? "" : "Could not toggle Bluetooth");
                    LoadNativeDataForCurrentKind();
                });
            });
        DrawFlatButton(g, new RectangleF(x + w - 68f, y, 68f, 26f), "Refresh", "bt-ref", subSurface, text, accent, ease, () => LoadNativeDataForCurrentKind());
        y += 34f;

        int connCount = _btList.Count(d => d.IsConnected);
        var sumR = new RectangleF(x, y, w, 34f);
        FillRound(g, sumR, 7f, subSurface);
        string leftSummary = !string.IsNullOrEmpty(_statusMsg) ? _statusMsg : (!_btRadioOn ? "Bluetooth is off" : $"{_btList.Count} Paired");
        using (var tb = new SolidBrush(text)) g.DrawString(leftSummary, _itemFont, tb, sumR.X + 10f, sumR.Y + 9f);
        using (var sb = new SolidBrush(_btRadioOn && connCount > 0 ? accent : muted))
            g.DrawString(!_btRadioOn ? "Off" : (connCount > 0 ? $"{connCount} Connected" : "Ready"), _subFont, sb, new RectangleF(sumR.X, sumR.Y, sumR.Width - 10f, sumR.Height), _rightFmt);
        y += 44f;

        var listR = new RectangleF(x, y, w, p.Bottom - y - 12f);
        var prevClip = g.Clip; g.SetClip(listR);

        if (!_btRadioOn)
        {
            using var mb = new SolidBrush(muted);
            g.DrawString("Bluetooth radio is turned off.", _textFont, mb, listR, _centerFmt);
        }
        else if (_btList.Count == 0)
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
                float rowH = sel ? 76f : 42f;
                totalH += rowH + 4f;

                var rr = new RectangleF(listR.X, curY, listR.Width - 6f, rowH);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    string rid = $"bt:{i}";
                    if (sel) FillRound(g, rr, 7f, Color.FromArgb((int)(28 * ease), accent));
                    else if (_hoveredId == rid) DrawHoverOverlay(g, rr, 7f, accent, ease);

                    DrawBtCategoryGlyph(g, rr.X + 10f, rr.Y + 14f, dev.Category, dev.IsConnected ? accent : muted);
                    using (var nb = new SolidBrush(dev.IsConnected ? text : muted))
                        g.DrawString(dev.Name, _itemFont, nb, new RectangleF(rr.X + 30f, rr.Y + 10f, rr.Width - 134f, 20f), _leftFmt);

                    string rightTag = dev.BatteryPct >= 0
                        ? $"{dev.BatteryPct}%  •  {(dev.IsConnected ? "On" : "Paired")}"
                        : (dev.IsConnected ? "Connected" : "Paired");
                    using (var st = new SolidBrush(dev.IsConnected ? accent : muted))
                        g.DrawString(rightTag, _subFont, st, new RectangleF(rr.X, rr.Y + 11f, rr.Width - 10f, 18f), _rightFmt);

                    var captured = dev;
                    if (sel)
                    {
                        using (var db = new SolidBrush(muted))
                            g.DrawString($"{dev.Category}  •  {dev.AddressFormatted}", _subFont, db, rr.X + 12f, rr.Y + 45f);

                        if (dev.Category == "Audio")
                        {
                            // If this Bluetooth audio device has an active output endpoint, let user switch output to it in 1 click!
                            var matchOut = _audioOutputs.FirstOrDefault(a => a.FriendlyName.Contains(dev.Name, StringComparison.OrdinalIgnoreCase));
                            float btnRight = rr.Right - 10f;
                            if (matchOut != null && !matchOut.IsDefault)
                            {
                                var useR = new RectangleF(btnRight - 82f, rr.Y + 40f, 82f, 25f);
                                DrawFlatButton(g, useR, "Use Audio", $"btuse:{i}", accent, Color.FromArgb((int)(255 * ease), 12, 16, 13), accent, ease, () =>
                                {
                                    _statusMsg = $"Switched to {captured.Name}";
                                    RenderAndCommit();
                                    ThreadPool.QueueUserWorkItem(_ =>
                                    {
                                        ToolbarNativeControls.SetDefaultAudioDevice(matchOut.DeviceId);
                                        _monitor.ResetAudioEndpoint();
                                        LoadNativeDataForCurrentKind();
                                    });
                                });
                                btnRight = useR.Left - 6f;
                            }

                            bool wantConnect = !dev.IsConnected;
                            DrawFlatButton(g, new RectangleF(btnRight - 80f, rr.Y + 40f, 80f, 25f), wantConnect ? "Connect" : "Disconnect", $"btact:{i}",
                                wantConnect ? accent : subSurface, wantConnect ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text, accent, ease, () =>
                                {
                                    _statusMsg = wantConnect ? $"Connecting {captured.Name}..." : $"Disconnecting {captured.Name}...";
                                    RenderAndCommit();
                                    ThreadPool.QueueUserWorkItem(_ =>
                                    {
                                        bool ok = ToolbarNativeControls.ToggleBluetoothAudioConnection(captured.RawAddress, wantConnect);
                                        Thread.Sleep(750);
                                        PostUi(() => _statusMsg = ok ? "" : "Requires admin for BT service toggle");
                                        LoadNativeDataForCurrentKind();
                                    });
                                });
                        }
                    }

                    var rowHit = RectangleF.Intersect(new RectangleF(rr.X, rr.Y, rr.Width, 38f), listR);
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

    // ---- 3. Media, Devices (Output + Mic), & Per-App Mixer (w/ App Icons + Blurred Album Art + Seek Bar) ----
    private void DrawMedia(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        float tx = x;
        if (_backKind.HasValue)
        {
            DrawFlatButton(g, new RectangleF(x, y, 26f, 28f), "‹", "nav-back", subSurface, text, accent, ease, () => SwitchKindInline(_backKind.Value, null));
            tx += 32f;
        }
        float tw = (x + w - tx - 8f) / 3f;
        DrawTabBtn(g, new RectangleF(tx, y, tw, 28f), "Media", "mt-med", _mediaTab == "Media", subSurface, text, accent, ease, () => { _mediaTab = "Media"; _scrollY = 0; RenderAndCommit(); });
        DrawTabBtn(g, new RectangleF(tx + tw + 4f, y, tw, 28f), "Devices", "mt-dev", _mediaTab == "Devices", subSurface, text, accent, ease, () => { _mediaTab = "Devices"; _scrollY = 0; LoadNativeDataForCurrentKind(); RenderAndCommit(); });
        DrawTabBtn(g, new RectangleF(tx + (tw + 4f) * 2f, y, tw, 28f), $"Mixer ({_audioSessions.Count})", "mt-mix", _mediaTab == "Mixer", subSurface, text, accent, ease, () => { _mediaTab = "Mixer"; _scrollY = 0; LoadNativeDataForCurrentKind(); RenderAndCommit(); });
        y += 38f;

        if (_mediaTab == "Media")
        {
            using (var lb = new SolidBrush(muted)) g.DrawString("MASTER VOLUME", _sectionFont, lb, x + 2f, y);
            y += 18f;
            DrawSliderRow(g, new RectangleF(x, y, w, 28f), "vol-master", s.IsMuted ? 0 : s.VolumePct, s.IsMuted,
                () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); },
                pct => { _monitor.SetVolumePct(pct); _onStateChanged(); }, false, text, muted, accent, ease);
            y += 36f;

            using (var lb = new SolidBrush(muted)) g.DrawString($"MEDIA SESSIONS ({s.MediaSessions.Count})", _sectionFont, lb, x + 2f, y);
            y += 18f;

            var listR = new RectangleF(x, y, w, p.Bottom - y - 12f);
            var prevClip = g.Clip; g.SetClip(listR);

            if (s.MediaSessions.Count == 0)
            {
                using var mb = new SolidBrush(muted);
                g.DrawString("No active media sessions.", _textFont, mb, listR, _centerFmt);
            }
            else
            {
                float curY = listR.Y - _scrollY;
                float totalH = s.MediaSessions.Count * 126f;
                for (int i = 0; i < s.MediaSessions.Count; i++)
                {
                    var sess = s.MediaSessions[i];
                    var msR = new RectangleF(listR.X, curY, listR.Width - 4f, 118f);
                    if (msR.Bottom >= listR.Top && msR.Top <= listR.Bottom)
                    {
                        // Blurred album art backdrop (.media-session-blurred-thumbnail)
                        using (var cardPath = WonderTheme.RoundRect(msR, 9f))
                        {
                            var old = g.Clip; g.SetClip(cardPath, CombineMode.Intersect);
                            if (sess.BlurredBg != null)
                            {
                                g.DrawImage(sess.BlurredBg, msR);
                                using var scrim = new SolidBrush(Color.FromArgb((int)(168 * ease), 10, 14, 12));
                                g.FillRectangle(scrim, msR);
                            }
                            else
                            {
                                using var fb = new SolidBrush(subSurface);
                                g.FillRectangle(fb, msR);
                            }
                            g.Clip = old;
                        }

                        var artR = new RectangleF(msR.X + 10f, msR.Y + 10f, 44f, 44f);
                        if (sess.Thumbnail != null)
                        {
                            using var ap = WonderTheme.RoundRect(artR, 6f);
                            var old = g.Clip; g.SetClip(ap, CombineMode.Intersect); g.DrawImage(sess.Thumbnail, artR); g.Clip = old;
                        }
                        else
                        {
                            FillRound(g, artR, 6f, Color.FromArgb((int)(42 * ease), accent));
                            using var mb = new SolidBrush(accent); g.DrawString("♪", _titleFont, mb, artR, _centerFmt);
                        }

                        using (var tb = new SolidBrush(text)) g.DrawString(sess.Title, _itemFont, tb, new RectangleF(artR.Right + 10f, msR.Y + 12f, msR.Width - 72f, 18f), _leftFmt);
                        using (var ab = new SolidBrush(muted)) g.DrawString(string.IsNullOrWhiteSpace(sess.Artist) ? (sess.IsPlaying ? "Playing" : "Paused") : sess.Artist, _subFont, ab, new RectangleF(artR.Right + 10f, msR.Y + 32f, msR.Width - 72f, 16f), _leftFmt);

                        // Scrubbable Seek / Progress Bar + Timestamps
                        float progY = msR.Y + 62f;
                        string tCur = FormatMinSec(sess.PositionSec);
                        string tEnd = sess.DurationSec > 1 ? FormatMinSec(sess.DurationSec) : "--:--";
                        using (var lb = new SolidBrush(muted)) g.DrawString(tCur, _subFont, lb, new RectangleF(msR.X + 10f, progY - 4f, 34f, 16f), _leftFmt);
                        using (var rb = new SolidBrush(muted)) g.DrawString(tEnd, _subFont, rb, new RectangleF(msR.Right - 44f, progY - 4f, 34f, 16f), _rightFmt);

                        var trackR = new RectangleF(msR.X + 46f, progY + 2f, msR.Width - 92f, 4.5f);
                        FillRound(g, trackR, 2.2f, Color.FromArgb((int)(55 * ease), 255, 255, 255));
                        float frac = sess.DurationSec > 1 ? (float)Math.Clamp(sess.PositionSec / sess.DurationSec, 0.0, 1.0) : 0f;
                        if (frac > 0.005f) FillRound(g, new RectangleF(trackR.X, trackR.Y, MathF.Max(4f, trackR.Width * frac), trackR.Height), 2.2f, accent);

                        int sIdx = sess.SessionIndex;
                        double dur = sess.DurationSec;
                        if (dur > 1)
                        {
                            _sliders.Add(new SliderHit
                            {
                                Id = $"seek:{sIdx}",
                                Track = trackR,
                                OnSetPct = pct =>
                                {
                                    double targetSec = dur * (pct / 100.0);
                                    sess.PositionSec = targetSec;
                                    ThreadPool.QueueUserWorkItem(_ => _monitor.ControlSession(sIdx, "seek", targetSec));
                                }
                            });
                        }

                        // Centered Transport Controls
                        float by = msR.Y + 82f, cx = msR.X + msR.Width * 0.5f;
                        DrawMediaTransportBtn(g, new RectangleF(cx - 56f, by, 32f, 26f), $"mp:{i}", false, text, accent, ease, () => ThreadPool.QueueUserWorkItem(_ => { _monitor.ControlSession(sIdx, "prev"); Thread.Sleep(300); _monitor.Refresh(false, false, false, false, false, false, false, false, false, true); PostUi(RenderAndCommit); }));
                        DrawMediaTransportBtn(g, new RectangleF(cx - 16f, by, 32f, 26f), $"mplay:{i}", sess.IsPlaying, text, accent, ease, () => { sess.IsPlaying = !sess.IsPlaying; ThreadPool.QueueUserWorkItem(_ => _monitor.ControlSession(sIdx, "playpause")); _onStateChanged(); RenderAndCommit(); });
                        DrawMediaTransportBtn(g, new RectangleF(cx + 24f, by, 32f, 26f), $"mn:{i}", false, text, accent, ease, () => ThreadPool.QueueUserWorkItem(_ => { _monitor.ControlSession(sIdx, "next"); Thread.Sleep(300); _monitor.Refresh(false, false, false, false, false, false, false, false, false, true); PostUi(RenderAndCommit); }));
                    }
                    curY += 126f;
                }
                _maxScrollY = MathF.Max(0f, totalH - listR.Height);
                DrawScrollbar(g, listR, totalH, accent, ease);
            }
            g.Clip = prevClip;
        }
        else if (_mediaTab == "Devices")
        {
            var listR = new RectangleF(x, y, w, p.Bottom - y - 12f);
            var prevClip = g.Clip; g.SetClip(listR);

            if (!_audioLoaded && _audioOutputs.Count == 0 && _audioInputs.Count == 0)
            {
                using var mb = new SolidBrush(muted);
                g.DrawString("Loading audio devices...", _textFont, mb, listR, _centerFmt);
            }
            else
            {
                float curY = listR.Y - _scrollY;
                float startY = curY;

                void DrawDevGroup(string title, List<AudioDeviceInfo> devs, string tag, bool isInput)
                {
                    using (var lb = new SolidBrush(muted)) g.DrawString(title, _sectionFont, lb, listR.X + 2f, curY);
                    curY += 18f;
                    if (devs.Count == 0)
                    {
                        using var eb = new SolidBrush(muted);
                        g.DrawString("No active devices found.", _subFont, eb, listR.X + 8f, curY + 4f);
                        curY += 28f;
                        return;
                    }
                    for (int i = 0; i < devs.Count; i++)
                    {
                        var dev = devs[i];
                        var rr = new RectangleF(listR.X, curY, listR.Width - 6f, 34f);
                        if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                        {
                            string did = $"{tag}:{i}";
                            if (dev.IsDefault) FillRound(g, rr, 6f, Color.FromArgb((int)(34 * ease), accent));
                            else if (_hoveredId == did) DrawHoverOverlay(g, rr, 6f, accent, ease);
                            using (var dot = new SolidBrush(dev.IsDefault ? accent : Color.FromArgb((int)(90 * ease), muted)))
                                g.FillEllipse(dot, rr.X + 10f, rr.Y + 13f, 8f, 8f);
                            using (var nb = new SolidBrush(dev.IsDefault ? accent : text))
                                g.DrawString(dev.FriendlyName, _textFont, nb, new RectangleF(rr.X + 26f, rr.Y, rr.Width - 34f, rr.Height), _leftFmt);

                            var captured = dev;
                            var hitR = RectangleF.Intersect(rr, listR);
                            if (hitR.Height > 4f)
                            {
                                _hits.Add(new HitBox
                                {
                                    Id = did,
                                    Bounds = hitR,
                                    OnClick = () =>
                                    {
                                        // Optimistic highlight + real switch + reset cached master volume endpoint
                                        if (isInput)
                                            _audioInputs = _audioInputs.Select(d => d with { IsDefault = d.DeviceId == captured.DeviceId }).ToList();
                                        else
                                            _audioOutputs = _audioOutputs.Select(d => d with { IsDefault = d.DeviceId == captured.DeviceId }).ToList();
                                        RenderAndCommit();

                                        ThreadPool.QueueUserWorkItem(_ =>
                                        {
                                            ToolbarNativeControls.SetDefaultAudioDevice(captured.DeviceId);
                                            if (!isInput) _monitor.ResetAudioEndpoint();
                                            Thread.Sleep(150);
                                            var outs = ToolbarNativeControls.GetAudioDevices(inputs: false);
                                            var ins = ToolbarNativeControls.GetAudioDevices(inputs: true);
                                            var sess = ToolbarNativeControls.GetAppAudioSessions();
                                            PostUi(() =>
                                            {
                                                _audioOutputs = outs;
                                                _audioInputs = ins;
                                                _audioSessions = sess;
                                                _onStateChanged();
                                                RenderAndCommit();
                                            });
                                        });
                                    }
                                });
                            }
                        }
                        curY += 37f;
                    }
                    curY += 10f;
                }

                DrawDevGroup("OUTPUT DEVICES (SPEAKERS)", _audioOutputs, "out", isInput: false);
                DrawDevGroup("INPUT DEVICES (MICROPHONES)", _audioInputs, "in", isInput: true);
                float totalH = curY - startY;
                _maxScrollY = MathF.Max(0f, totalH - listR.Height);
                DrawScrollbar(g, listR, totalH, accent, ease);
            }
            g.Clip = prevClip;
        }
        else
        {
            using (var lb = new SolidBrush(muted)) g.DrawString("APP VOLUME MIXER", _sectionFont, lb, x + 2f, y);
            y += 18f;
            var listR = new RectangleF(x, y, w, p.Bottom - y - 12f);
            var prevClip = g.Clip; g.SetClip(listR);

            if (!_audioLoaded && _audioSessions.Count == 0)
            {
                using var mb = new SolidBrush(muted);
                g.DrawString("Loading audio mixer...", _textFont, mb, listR, _centerFmt);
            }
            else if (_audioSessions.Count == 0)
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
                        var ico = ToolbarNativeControls.GetSmallAppIcon(app.ExePath);
                        float nameX = rr.X + 10f;
                        if (ico != null) { g.DrawImage(ico, new RectangleF(rr.X + 8f, rr.Y + 4f, 16f, 16f)); nameX += 20f; }
                        using (var nb = new SolidBrush(text))
                            g.DrawString(app.Name, _itemFont, nb, new RectangleF(nameX, rr.Y + 3f, rr.Right - nameX - 10f, 16f), _leftFmt);

                        var captured = app;
                        var pids = captured.Pids.Count > 0 ? captured.Pids : [captured.Pid];
                        DrawSliderRow(g, new RectangleF(rr.X + 6f, rr.Y + 21f, rr.Width - 12f, 24f), $"appvol:{i}",
                            app.IsMuted ? 0 : app.VolumePct, app.IsMuted,
                            () =>
                            {
                                captured.IsMuted = !captured.IsMuted;
                                ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.SetAppSessionVolume(pids, null, true));
                                RenderAndCommit();
                            },
                            pct =>
                            {
                                captured.VolumePct = pct;
                                captured.IsMuted = pct == 0;
                                long now = Environment.TickCount64;
                                if (now - _lastAppVolPushTick >= 35)
                                {
                                    _lastAppVolPushTick = now;
                                    _pendingAppVolFlush = null;
                                    ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.SetAppSessionVolume(pids, pct, null));
                                }
                                else
                                {
                                    _pendingAppVolFlush = (pids, pct);
                                }
                            },
                            false, text, muted, accent, ease);
                    }
                    curY += 54f;
                }
                _maxScrollY = MathF.Max(0f, totalH - listR.Height);
                DrawScrollbar(g, listR, totalH, accent, ease);
            }
            g.Clip = prevClip;
        }
    }

    // ---- 4. User Menu (Real Profile Pic + Corner Power/Lock + Expandable Inline File Browser) ----
    private void DrawUserMenu(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 14f, w = p.Width - 28f, y = p.Y + 14f;
        string user = Environment.UserName;
        string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();

        var avR = new RectangleF(x, y, 68f, 68f);
        var avBmp = ToolbarNativeControls.GetUserProfileBitmap();
        if (avBmp != null) g.DrawImage(avBmp, avR);
        else
        {
            using var ab = new SolidBrush(subSurface); g.FillEllipse(ab, avR);
            using var at = new SolidBrush(accent); g.DrawString(initial, _avatarBigFont, at, avR, _centerFmt);
        }

        DrawMiniCornerBadge(g, new RectangleF(avR.X - 3f, avR.Bottom - 23f, 24f, 24f), "usr-pwr", subSurface, text, accent, ease, () => { Close(); _onOpenPowerModal(); });
        DrawMiniCornerBadge(g, new RectangleF(avR.Right - 21f, avR.Bottom - 23f, 24f, 24f), "usr-lock", subSurface, text, accent, ease, () => { Close(); LockWorkStation(); });

        using (var ub = new SolidBrush(text)) g.DrawString(user, _titleFont, ub, x + 82f, y + 16f);
        using (var mb = new SolidBrush(muted)) g.DrawString(Environment.MachineName, _textFont, mb, x + 82f, y + 36f);

        y += 80f;
        using (var sep = new Pen(divider, 1f)) g.DrawLine(sep, x, y, x + w, y);
        y += 10f;

        using (var lb = new SolidBrush(muted)) g.DrawString("USER DIRECTORIES (CLICK TO EXPAND)", _sectionFont, lb, x + 2f, y);
        y += 20f;

        (string id, string label, string path)[] dirs =
        [
            ("dir-desk", "Desktop",   Environment.GetFolderPath(Environment.SpecialFolder.Desktop)),
            ("dir-docs", "Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("dir-dl",   "Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")),
            ("dir-pics", "Pictures",  Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("dir-mus",  "Music",     Environment.GetFolderPath(Environment.SpecialFolder.MyMusic))
        ];

        var listR = new RectangleF(x, y, w, p.Bottom - y - 12f);
        var prevClip = g.Clip; g.SetClip(listR);
        float curY = listR.Y - _scrollY;
        float startY = curY;

        foreach (var (id, label, dirPath) in dirs)
        {
            bool expanded = _expandedDirId == id;
            var rr = new RectangleF(listR.X, curY, listR.Width - 6f, 34f);
            if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
            {
                if (_hoveredId == id) DrawHoverOverlay(g, rr, 6f, accent, ease);
                DrawFolderGlyph(g, rr.X + 10f, rr.Y + 11f, expanded ? accent : muted);
                using (var tb = new SolidBrush(expanded ? accent : text))
                    g.DrawString(label, _itemFont, tb, new RectangleF(rr.X + 34f, rr.Y, rr.Width - 96f, rr.Height), _leftFmt);

                // Small "Open" button on right + expand chevron
                var openBtn = new RectangleF(rr.Right - 64f, rr.Y + 6f, 40f, 22f);
                DrawFlatButton(g, openBtn, "Open", $"op:{id}", subSurface, muted, accent, ease, () => { Close(); TryStart("explorer.exe", dirPath); });
                using (var cb = new SolidBrush(muted))
                    g.DrawString(expanded ? "⌄" : "›", _itemFont, cb, new RectangleF(rr.Right - 20f, rr.Y, 16f, rr.Height), _centerFmt);

                var rowHit = RectangleF.Intersect(new RectangleF(rr.X, rr.Y, rr.Width - 68f, rr.Height), listR);
                if (rowHit.Height > 4f)
                {
                    string capId = id, capPath = dirPath;
                    _hits.Add(new HitBox
                    {
                        Id = capId,
                        Bounds = rowHit,
                        OnClick = () =>
                        {
                            if (_expandedDirId == capId) { _expandedDirId = ""; _expandedFiles.Clear(); }
                            else { _expandedDirId = capId; _expandedFiles = ToolbarNativeControls.GetRecentFilesInDirectory(capPath, 10); }
                            RenderAndCommit();
                        }
                    });
                }
            }
            curY += 36f;

            if (expanded)
            {
                if (_expandedFiles.Count == 0)
                {
                    using var eb = new SolidBrush(muted);
                    g.DrawString("Folder is empty", _subFont, eb, listR.X + 34f, curY + 4f);
                    curY += 24f;
                }
                else
                {
                    for (int f = 0; f < _expandedFiles.Count; f++)
                    {
                        var fe = _expandedFiles[f];
                        var fr = new RectangleF(listR.X + 18f, curY, listR.Width - 24f, 26f);
                        if (fr.Bottom >= listR.Top && fr.Top <= listR.Bottom)
                        {
                            string fid = $"file:{f}";
                            if (_hoveredId == fid) DrawHoverOverlay(g, fr, 5f, accent, ease);
                            using (var nb = new SolidBrush(text))
                                g.DrawString(fe.Name, _subFont, nb, new RectangleF(fr.X + 8f, fr.Y, fr.Width - 74f, fr.Height), _leftFmt);
                            using (var db = new SolidBrush(muted))
                                g.DrawString(fe.Modified.ToString("MMM d"), _subFont, db, new RectangleF(fr.X, fr.Y, fr.Width - 8f, fr.Height), _rightFmt);

                            string fp = fe.FullPath;
                            var fHit = RectangleF.Intersect(fr, listR);
                            if (fHit.Height > 4f)
                                _hits.Add(new HitBox { Id = fid, Bounds = fHit, OnClick = () => { Close(); TryStart(fp, ""); } });
                        }
                        curY += 28f;
                    }
                }
                curY += 4f;
            }
        }

        float totalH = curY - startY;
        _maxScrollY = MathF.Max(0f, totalH - listR.Height);
        DrawScrollbar(g, listR, totalH, accent, ease);
        g.Clip = prevClip;
    }

    // ---- 5. Calendar Popup (Month View + 3x4 Year/Months Picker View) ----
    private void DrawCalendar(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;
        DateTime now = DateTime.Now;

        string hdrTxt = _calYearView ? _calMonth.Year.ToString() : _calMonth.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
        var titleR = new RectangleF(x, y, w - 64f, 28f);
        if (_hoveredId == "cal-mode") DrawHoverOverlay(g, titleR, 6f, accent, ease);
        using (var tb = new SolidBrush(text))
            g.DrawString(hdrTxt + (_calYearView ? " ▴" : " ▾"), _titleFont, tb, new RectangleF(titleR.X + 6f, titleR.Y, titleR.Width - 8f, titleR.Height), _leftFmt);
        _hits.Add(new HitBox { Id = "cal-mode", Bounds = titleR, OnClick = () => { _calYearView = !_calYearView; RenderAndCommit(); } });

        DrawFlatButton(g, new RectangleF(x + w - 58f, y, 26f, 26f), "‹", "cal-prev", subSurface, text, accent, ease, () => { _calMonth = _calYearView ? _calMonth.AddYears(-1) : _calMonth.AddMonths(-1); RenderAndCommit(); });
        DrawFlatButton(g, new RectangleF(x + w - 28f, y, 26f, 26f), "›", "cal-next", subSurface, text, accent, ease, () => { _calMonth = _calYearView ? _calMonth.AddYears(1) : _calMonth.AddMonths(1); RenderAndCommit(); });
        y += 38f;

        if (_calYearView)
        {
            // 3x4 Months Grid (.calendar-year-view)
            float cw = (w - 12f) / 3f;
            const float ch = 50f;
            for (int m = 1; m <= 12; m++)
            {
                int col = (m - 1) % 3, row = (m - 1) / 3;
                var mr = new RectangleF(x + col * (cw + 6f), y + row * (ch + 6f), cw, ch);
                bool isCur = _calMonth.Year == now.Year && m == now.Month;
                string mid = $"cm:{m}";
                if (_hoveredId == mid) DrawHoverOverlay(g, mr, 7f, accent, ease);
                else FillRound(g, mr, 7f, subSurface);
                using var mb = new SolidBrush(isCur ? accent : text);
                g.DrawString(CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedMonthName(m), isCur ? _titleFont : _itemFont, mb, mr, _centerFmt);
                int capM = m;
                _hits.Add(new HitBox { Id = mid, Bounds = mr, OnClick = () => { _calMonth = new DateTime(_calMonth.Year, capM, 1); _calYearView = false; RenderAndCommit(); } });
            }
            y += 4 * (ch + 6f) + 6f;
        }
        else
        {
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
                    DateTime capDay = day;
                    _hits.Add(new HitBox { Id = cid, Bounds = cr, OnClick = () => { _selectedDate = capDay; RenderAndCommit(); } });
                }
            }
            y += 6 * cellH + 8f;
        }

        using (var sep = new Pen(divider, 1f)) g.DrawLine(sep, x, y, x + w, y);
        y += 8f;
        var footR = new RectangleF(x, y, w, 22f);
        if (_hoveredId == "cal-now") DrawHoverOverlay(g, footR, 5f, accent, ease);
        using (var tb = new SolidBrush(muted)) g.DrawString(now.ToString("dddd, MMM d  •  hh:mm:ss tt"), _subFont, tb, footR, _centerFmt);
        _hits.Add(new HitBox { Id = "cal-now", Bounds = footR, OnClick = () => { _calMonth = new DateTime(now.Year, now.Month, 1); _selectedDate = now.Date; _calYearView = false; RenderAndCommit(); } });
    }

    // ---- 6. Keyboard Layout Selector ----
    private void DrawKeyboard(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;
        using (var tb = new SolidBrush(text)) g.DrawString("Keyboard Layout", _titleFont, tb, x + 2f, y + 2f);
        y += 30f;

        if (_kbLayouts.Count == 0)
        {
            using var mb = new SolidBrush(muted);
            g.DrawString("Single system layout active.", _textFont, mb, new RectangleF(x, y, w, 80f), _centerFmt);
            return;
        }

        for (int i = 0; i < _kbLayouts.Count && y + 36f < p.Bottom - 8f; i++)
        {
            var kb = _kbLayouts[i];
            var rr = new RectangleF(x, y, w, 36f);
            string kid = $"kb:{i}";
            if (kb.IsActive) FillRound(g, rr, 7f, Color.FromArgb((int)(34 * ease), accent));
            else if (_hoveredId == kid) DrawHoverOverlay(g, rr, 7f, accent, ease);
            else FillRound(g, rr, 7f, subSurface);

            var badgeR = new RectangleF(rr.X + 8f, rr.Y + 7f, 36f, 22f);
            FillRound(g, badgeR, 5f, kb.IsActive ? accent : Color.FromArgb((int)(28 * ease), 255, 255, 255));
            using (var cb = new SolidBrush(kb.IsActive ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text))
                g.DrawString(kb.ShortCode, _itemFont, cb, badgeR, _centerFmt);
            using (var nb = new SolidBrush(kb.IsActive ? accent : text))
                g.DrawString(kb.DisplayName, _textFont, nb, new RectangleF(badgeR.Right + 10f, rr.Y, rr.Width - 62f, rr.Height), _leftFmt);

            IntPtr hkl = kb.Hkl;
            _hits.Add(new HitBox { Id = kid, Bounds = rr, OnClick = () => { ToolbarNativeControls.SwitchKeyboardLayout(hkl); _monitor.Refresh(false, false, false, false, false, false, false, false, false, false, true); _onStateChanged(); Close(); } });
            y += 42f;
        }
    }

    // ---- 7. System Performance (CPU, RAM, GPU sparklines + Disk + Network) ----
    private void DrawPerformance(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        using (var tb = new SolidBrush(muted)) g.DrawString("SYSTEM PERFORMANCE", _sectionFont, tb, x + 2f, y);
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string upStr = up.Days > 0 ? $"Up {up.Days}d {up.Hours}h" : $"Up {up.Hours}h {up.Minutes}m";
        using (var mb = new SolidBrush(muted)) g.DrawString(upStr, _subFont, mb, new RectangleF(x, y - 1f, w, 16f), _rightFmt);
        y += 20f;

        void DrawMetricCard(string label, string val, byte[] ring)
        {
            var r = new RectangleF(x, y, w, 72f);
            FillRound(g, r, 8f, subSurface);
            using (var mb = new SolidBrush(muted)) g.DrawString(label, _sectionFont, mb, r.X + 10f, r.Y + 7f);
            using (var vb = new SolidBrush(text)) g.DrawString(val, _valFont, vb, new RectangleF(r.X, r.Y + 3f, r.Width - 10f, 22f), _rightFmt);
            DrawSparkline(g, new RectangleF(r.X + 10f, r.Y + 26f, r.Width - 20f, 38f), ring, s.HistoryHead, s.HistoryCount, accent, ease);
            y += 78f;
        }

        DrawMetricCard("CPU", $"{s.CpuPct}%", s.CpuHistory);
        DrawMetricCard($"MEMORY  ({s.RamUsedGb:0.0} / {s.RamTotalGb:0.0} GB)", $"{s.RamPct}%", s.RamHistory);
        DrawMetricCard("GPU 3D ENGINE", $"{s.GpuPct}%", s.GpuHistory);

        // Disk + Network compact card
        var dnR = new RectangleF(x, y, w, 54f);
        FillRound(g, dnR, 8f, subSurface);
        string diskStr = s.DiskTotalGb > 0 ? $"Disk C: {s.DiskUsedGb:0}/{s.DiskTotalGb:0} GB  ({s.DiskPct}%)" : $"Disk Activity: {s.DiskPct}%";
        using (var db = new SolidBrush(text)) g.DrawString(diskStr, _subFont, db, dnR.X + 10f, dnR.Y + 8f);
        using (var nb = new SolidBrush(muted)) g.DrawString($"Net: ↓ {ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}    ↑ {ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}", _subFont, nb, dnR.X + 10f, dnR.Y + 29f);
        y += 62f;

        float bw = (w - 8f) * 0.5f;
        DrawFlatButton(g, new RectangleF(x, y, bw, 32f), "Task Manager", "perf-tm", subSurface, text, accent, ease, () => { Close(); TryStart("taskmgr.exe", ""); });
        DrawFlatButton(g, new RectangleF(x + bw + 8f, y, bw, 32f), "Trim RAM", "perf-trim", subSurface, text, accent, ease, () => { Win32.TrimWorkingSet(compact: true); RenderAndCommit(); });
    }

    // ---- 8. Quick Settings ----
    private void DrawQuickSettings(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        (string id, string label, bool active, Action act)[] tiles =
        [
            ("qs-net", s.NetConnected ? (s.IsWifi ? "Wi-Fi  ›" : "Ethernet ›") : "Network ›", s.NetConnected, () => SwitchKindInline(ToolbarFlyoutKind.Network, ToolbarFlyoutKind.QuickSettings)),
            ("qs-bt",  _btRadioOn ? "Bluetooth ›" : "BT Off  ›", _btRadioOn, () => SwitchKindInline(ToolbarFlyoutKind.Bluetooth, ToolbarFlyoutKind.QuickSettings)),
            ("qs-aud", s.IsMuted ? "Muted" : "Sound On", !s.IsMuted, () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); }),
            ("qs-pwr", _powerPlan, _powerPlan == "High Perf", () => { _powerPlan = ToolbarNativeControls.CyclePowerPlan(); RenderAndCommit(); }),
            ("qs-nl",  ToolbarNativeControls.IsNightWarmthEnabled ? "Night On" : "Night Warmth", ToolbarNativeControls.IsNightWarmthEnabled, () => { ToolbarNativeControls.ToggleNightWarmth(); RenderAndCommit(); }),
            ("qs-hdr", _hdrSupported ? (_hdrEnabled ? "HDR On" : "HDR Off") : "HDR N/A", _hdrSupported && _hdrEnabled, () =>
            {
                if (!_hdrSupported) return;
                bool target = !_hdrEnabled;
                _hdrEnabled = target;
                RenderAndCommit();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    var (sup, en) = ToolbarNativeControls.SetHdrEnabled(target);
                    PostUi(() => { _hdrSupported = sup; _hdrEnabled = en; RenderAndCommit(); });
                });
            })
        ];

        float tileW = (w - 8f) * 0.5f;
        const float tileH = 70f;
        for (int i = 0; i < tiles.Length; i++)
        {
            int col = i % 2, row = i / 2;
            var tr = new RectangleF(x + col * (tileW + 8f), y + row * (tileH + 8f), tileW, tileH);
            var t = tiles[i];
            bool hov = _hoveredId == t.id;
            Color fill = t.active ? Color.FromArgb((int)((hov ? 238 : 215) * ease), accent) : (hov ? Color.FromArgb((int)(52 * ease), accent) : subSurface);
            FillRound(g, tr, 8f, fill);

            Color fg = t.active ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text;
            DrawQuickIcon(g, t.id, new RectangleF(tr.X + (tr.Width - 18f) * 0.5f, tr.Y + 14f, 18f, 18f), fg);
            using (var lb = new SolidBrush(fg)) g.DrawString(t.label, _itemFont, lb, new RectangleF(tr.X + 6f, tr.Y + 40f, tr.Width - 12f, 20f), _centerFmt);
            _hits.Add(new HitBox { Id = t.id, Bounds = tr, OnClick = t.act });
        }

        y += 3 * (tileH + 8f) + 6f;
        DrawSliderRow(g, new RectangleF(x, y, w, 28f), "qs-vol", s.IsMuted ? 0 : s.VolumePct, s.IsMuted,
            () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); },
            pct => { _monitor.SetVolumePct(pct); _onStateChanged(); }, false, text, muted, accent, ease);
        y += 34f;

        int brVal = _brightnessPct >= 0 ? _brightnessPct : 100;
        DrawSliderRow(g, new RectangleF(x, y, w, 28f), "qs-br", brVal, false,
            () => { int next = brVal > 55 ? 40 : 100; _brightnessPct = next; ToolbarNativeControls.SetBrightnessPct(next); RenderAndCommit(); },
            pct => { _brightnessPct = Math.Clamp(pct, 5, 100); ToolbarNativeControls.SetBrightnessPct(_brightnessPct); }, true, text, muted, accent, ease);
        y += 38f;

        string batInfo = s.HasBattery ? $"Battery {s.BatteryPct}%{(s.IsCharging ? " ⚡" : "")}" : "AC Power";
        using (var mb = new SolidBrush(muted)) g.DrawString(batInfo, _subFont, mb, new RectangleF(x + 2f, y, w - 144f, 28f), _leftFmt);
        DrawFlatButton(g, new RectangleF(x + w - 138f, y, 68f, 28f), "Mixer", "qs-mix", subSurface, text, accent, ease, () => { _mediaTab = "Mixer"; SwitchKindInline(ToolbarFlyoutKind.Media, ToolbarFlyoutKind.QuickSettings); });
        DrawFlatButton(g, new RectangleF(x + w - 64f, y, 64f, 28f), "Power", "qs-pm", subSurface, text, accent, ease, () => { Close(); _onOpenPowerModal(); });
    }

    // ---- 9. Real Windows Notifications & Do Not Disturb ----
    private void DrawNotifications(Graphics g, RectangleF p, Color subSurface, Color text, Color muted, Color accent, Color divider, float ease)
    {
        float x = p.X + 12f, w = p.Width - 24f, y = p.Y + 12f;

        using (var tb = new SolidBrush(text)) g.DrawString($"Notifications ({_toasts.Count})", _titleFont, tb, x + 2f, y + 3f);

        // Real Windows DND toggle (syncs with HKCU Notifications\Settings\NOC_GLOBAL_SETTING_TOASTS_ENABLED)
        DrawFlatButton(g, new RectangleF(x + w - 134f, y, 74f, 26f), IsDndActive ? "DND: On" : "DND: Off", "notif-dnd",
            IsDndActive ? accent : subSurface, IsDndActive ? Color.FromArgb((int)(255 * ease), 12, 16, 13) : text, accent, ease, () =>
            {
                bool next = !IsDndActive;
                IsDndActive = ToolbarNativeControls.SetWindowsDndEnabled(next);
                _onStateChanged();
                RenderAndCommit();
            });
        DrawFlatButton(g, new RectangleF(x + w - 56f, y, 56f, 26f), "Clear", "notif-clr", subSurface, text, accent, ease, () =>
        {
            foreach (var t in _toasts) _dismissedToastIds.Add(t.Id);
            _toasts.Clear();
            RenderAndCommit();
        });
        y += 34f;

        // Scrollable real Windows toast notifications list
        float footerH = 74f;
        var listR = new RectangleF(x, y, w, p.Bottom - y - footerH - 10f);
        var prevClip = g.Clip; g.SetClip(listR);

        if (!_toastsLoaded)
        {
            using var mb = new SolidBrush(muted);
            g.DrawString("Loading notifications...", _textFont, mb, listR, _centerFmt);
        }
        else if (_toasts.Count == 0)
        {
            using var mb = new SolidBrush(muted);
            g.DrawString("You're all caught up — no notifications.", _textFont, mb, listR, _centerFmt);
        }
        else
        {
            float curY = listR.Y - _scrollY;
            float totalH = 0f;
            for (int i = 0; i < _toasts.Count; i++)
            {
                var toast = _toasts[i];
                bool hasBody = !string.IsNullOrWhiteSpace(toast.Body);
                float rowH = hasBody ? 66f : 48f;
                totalH += rowH + 6f;

                var rr = new RectangleF(listR.X, curY, listR.Width - 6f, rowH);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    string nid = $"ntf:{i}";
                    FillRound(g, rr, 8f, _hoveredId == nid ? Color.FromArgb((int)(42 * ease), accent) : subSurface);

                    // Top row: App name + time + dismiss ×
                    using (var ab = new SolidBrush(accent))
                        g.DrawString(toast.AppName, _sectionFont, ab, new RectangleF(rr.X + 10f, rr.Y + 6f, rr.Width - 96f, 14f), _leftFmt);

                    string timeStr = toast.ArrivalTime.Date == DateTime.Today
                        ? toast.ArrivalTime.ToString("hh:mm tt")
                        : toast.ArrivalTime.ToString("MMM d");
                    using (var tm = new SolidBrush(muted))
                        g.DrawString(timeStr, _subFont, tm, new RectangleF(rr.X, rr.Y + 5f, rr.Width - 28f, 15f), _rightFmt);

                    var capToast = toast;
                    var disR = new RectangleF(rr.Right - 22f, rr.Y + 4f, 18f, 18f);
                    if (_hoveredId == $"ntfx:{i}") DrawHoverOverlay(g, disR, 4f, accent, ease);
                    using (var xb = new SolidBrush(muted)) g.DrawString("×", _itemFont, xb, disR, _centerFmt);
                    var disHit = RectangleF.Intersect(disR, listR);
                    if (disHit.Height > 4f)
                    {
                        _hits.Add(new HitBox
                        {
                            Id = $"ntfx:{i}",
                            Bounds = disHit,
                            OnClick = () =>
                            {
                                _dismissedToastIds.Add(capToast.Id);
                                _toasts.RemoveAll(t => t.Id == capToast.Id);
                                RenderAndCommit();
                            }
                        });
                    }

                    using (var ttl = new SolidBrush(text))
                        g.DrawString(toast.Title, _itemFont, ttl, new RectangleF(rr.X + 10f, rr.Y + 21f, rr.Width - 20f, 18f), _leftFmt);

                    if (hasBody)
                    {
                        using var bd = new SolidBrush(muted);
                        g.DrawString(toast.Body, _subFont, bd, new RectangleF(rr.X + 10f, rr.Y + 40f, rr.Width - 20f, 18f), _leftFmt);
                    }

                    var cardHit = RectangleF.Intersect(new RectangleF(rr.X, rr.Y, rr.Width - 24f, rr.Height), listR);
                    if (cardHit.Height > 4f)
                    {
                        _hits.Add(new HitBox
                        {
                            Id = nid,
                            Bounds = cardHit,
                            OnClick = () =>
                            {
                                if (!string.IsNullOrWhiteSpace(capToast.LaunchUri) && capToast.LaunchUri.Contains("://"))
                                {
                                    Close();
                                    TryStart(capToast.LaunchUri, "");
                                }
                                else
                                {
                                    Close();
                                    ToolbarSystemMonitor.OpenNotificationsAndCalendar();
                                }
                            }
                        });
                    }
                }
                curY += rowH + 6f;
            }
            _maxScrollY = MathF.Max(0f, totalH - listR.Height);
            DrawScrollbar(g, listR, totalH, accent, ease);
        }
        g.Clip = prevClip;

        // Compact Clipboard + Windows Action Center Footer
        float fy = listR.Bottom + 8f;
        using (var sep = new Pen(divider, 1f)) g.DrawLine(sep, x, fy, x + w, fy);
        fy += 8f;

        var clipR = new RectangleF(x, fy, w, 28f);
        FillRound(g, clipR, 6f, subSurface);
        string clipPreview = string.IsNullOrWhiteSpace(_clipboardText) ? "Clipboard is empty" : "Clip: " + _clipboardText.Replace('\r', ' ').Replace('\n', ' ');
        using (var cb = new SolidBrush(string.IsNullOrWhiteSpace(_clipboardText) ? muted : text))
            g.DrawString(clipPreview, _subFont, cb, new RectangleF(clipR.X + 8f, clipR.Y, clipR.Width - 62f, clipR.Height), _leftFmt);
        DrawFlatButton(g, new RectangleF(clipR.Right - 50f, clipR.Y + 4f, 46f, 20f), "Clear", "clip-clr", Color.FromArgb((int)(24 * ease), 255, 255, 255), muted, accent, ease, () =>
        {
            try { Clipboard.Clear(); _clipboardText = ""; RenderAndCommit(); } catch { }
        });

        fy += 34f;
        float bw = (w - 6f) * 0.5f;
        DrawFlatButton(g, new RectangleF(x, fy, bw, 24f), "Refresh", "notif-ref", subSurface, text, accent, ease, () =>
        {
            _dismissedToastIds.Clear();
            LoadNativeDataForCurrentKind();
        });
        DrawFlatButton(g, new RectangleF(x + bw + 6f, fy, bw, 24f), "Win Center", "notif-win", subSurface, text, accent, ease, () =>
        {
            Close();
            ToolbarSystemMonitor.OpenNotificationsAndCalendar();
        });
    }

    // ---- Shared Helpers & Vector Glyphs ----

    private void DrawMiniCornerBadge(Graphics g, RectangleF r, string id, Color bg, Color text, Color accent, float ease, Action onClick)
    {
        bool hov = _hoveredId == id;
        using (var br = new SolidBrush(hov ? Color.FromArgb((int)(220 * ease), accent) : bg)) g.FillEllipse(br, r);
        using (var pen = new Pen(Color.FromArgb((int)(255 * ease), 14, 18, 16), 2f)) g.DrawEllipse(pen, r);

        Color ic = hov ? Color.FromArgb((int)(255 * ease), 10, 14, 11) : text;
        using var ipen = new Pen(ic, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (id == "usr-lock") { g.DrawArc(ipen, cx - 2.4f, cy - 4.8f, 4.8f, 4.8f, 180, 180); g.DrawRectangle(ipen, cx - 3.6f, cy - 1.5f, 7.2f, 5.2f); }
        else { g.DrawArc(ipen, cx - 4.2f, cy - 3.8f, 8.4f, 8.4f, -55, 290); g.DrawLine(ipen, cx, cy - 4.8f, cx, cy + 0.5f); }
        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
    }

    private void DrawSliderRow(Graphics g, RectangleF r, string id, int pct, bool mutedIcon, Action onIconClick, Action<int> onSetPct, bool isBrightness, Color text, Color muted, Color accent, float ease)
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
        if (frac > 0.005f) FillRound(g, new RectangleF(trackR.X, trackR.Y, MathF.Max(5f, trackR.Width * frac), trackR.Height), 2.5f, accent);
        float tx = trackR.X + trackR.Width * frac;
        using (var tb = new SolidBrush(text)) g.FillEllipse(tb, tx - 5.5f, trackR.Y - 3.25f, 11f, 11f);
        using (var vb = new SolidBrush(muted)) g.DrawString($"{pct}%", _subFont, vb, new RectangleF(r.Right - 34f, r.Y, 34f, r.Height), _rightFmt);
    }

    private void DrawTabBtn(Graphics g, RectangleF r, string label, string id, bool active, Color subSurface, Color text, Color accent, float ease, Action onClick)
    {
        bool hov = _hoveredId == id;
        FillRound(g, r, 6f, active ? accent : (hov ? Color.FromArgb((int)(52 * ease), accent) : subSurface));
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

    private void DrawMediaTransportBtn(Graphics g, RectangleF r, string id, bool isPlaying, Color text, Color accent, float ease, Action onClick)
    {
        if (_hoveredId == id) DrawHoverOverlay(g, r, 6f, accent, ease);
        using var br = new SolidBrush(text);
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (id.StartsWith("mplay:"))
        {
            if (isPlaying) { g.FillRectangle(br, cx - 4.2f, cy - 5.5f, 2.8f, 11f); g.FillRectangle(br, cx + 1.4f, cy - 5.5f, 2.8f, 11f); }
            else g.FillPolygon(br, [new PointF(cx - 4f, cy - 6f), new PointF(cx + 6f, cy), new PointF(cx - 4f, cy + 6f)]);
        }
        else if (id.StartsWith("mp:"))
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

    private static string FormatMinSec(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes}:{ts.Seconds:00}";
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
            case "Audio": g.DrawArc(pen, x + 1f, y + 1f, 11f, 11f, 180, 180); g.DrawRectangle(pen, x + 0.5f, y + 6.5f, 2.8f, 4.5f); g.DrawRectangle(pen, x + 9.7f, y + 6.5f, 2.8f, 4.5f); break;
            case "Input": g.DrawEllipse(pen, x + 2.5f, y + 0.5f, 8f, 12f); g.DrawLine(pen, x + 6.5f, y + 2.5f, x + 6.5f, y + 5.5f); break;
            case "Phone": g.DrawRectangle(pen, x + 3f, y + 0.5f, 7f, 12f); g.DrawLine(pen, x + 5.5f, y + 10.5f, x + 7.5f, y + 10.5f); break;
            default: g.DrawLines(pen, [new PointF(x + 3f, y + 3f), new PointF(x + 10f, y + 9f), new PointF(x + 6.5f, y + 12f), new PointF(x + 6.5f, y + 0.5f), new PointF(x + 10f, y + 3.5f), new PointF(x + 3f, y + 9.5f)]); break;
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
        fillPath.AddLines(pts); fillPath.AddLine(pts[^1].X, r.Bottom, pts[0].X, r.Bottom); fillPath.CloseFigure();
        using (var fillBr = new LinearGradientBrush(r, Color.FromArgb((int)(65 * ease), col), Color.FromArgb(0, col), 90f)) g.FillPath(fillBr, fillPath);
        using (var pen = new Pen(Color.FromArgb((int)(225 * ease), col), 1.6f) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts);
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
        if (muted) { g.DrawLine(pen, x + 9.2f, y + 4, x + 13, y + 8); g.DrawLine(pen, x + 13, y + 4, x + 9.2f, y + 8); }
        else g.DrawArc(pen, x + 6.5f, y + 2.5f, 5.5f, 7f, -45, 90);
    }

    private static void DrawQuickIcon(Graphics g, string id, RectangleF r, Color c)
    {
        using var pen = new Pen(c, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        switch (id)
        {
            case "qs-net": g.DrawArc(pen, r.X + 1, r.Y + 2, 16, 16, 225, 90); g.DrawArc(pen, r.X + 4.5f, r.Y + 5.5f, 9, 9, 225, 90); using (var br = new SolidBrush(c)) g.FillEllipse(br, cx - 1.5f, r.Y + 12f, 3f, 3f); break;
            case "qs-bt": g.DrawLines(pen, [new PointF(r.X + 4, r.Y + 5), new PointF(r.X + 13.5f, r.Y + 12.5f), new PointF(cx, r.Y + 16), new PointF(cx, r.Y + 2), new PointF(r.X + 13.5f, r.Y + 5.5f), new PointF(r.X + 4, r.Y + 13)]); break;
            case "qs-aud": DrawSpeakerGlyph(g, r.X + 2, r.Y + 3, false, c); break;
            case "qs-pwr": g.DrawLines(pen, [new PointF(cx + 1.5f, r.Y + 1.5f), new PointF(cx - 4f, cy + 1f), new PointF(cx + 0.5f, cy + 1f), new PointF(cx - 1.5f, r.Bottom - 1.5f), new PointF(cx + 4.5f, cy - 1f), new PointF(cx, cy - 1f), new PointF(cx + 1.5f, r.Y + 1.5f)]); break;
            case "qs-nl": g.DrawArc(pen, r.X + 2.5f, r.Y + 2, 13, 13, 35, 230); break;
            case "qs-hdr":
                using (var hp = WonderTheme.RoundRect(new RectangleF(r.X - 3f, r.Y + 2f, r.Width + 6f, r.Height - 4f), 4f))
                    g.DrawPath(pen, hp);
                using (var fnt = new Font("Segoe UI", 8.2f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var br = new SolidBrush(c))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("HDR", fnt, br, new RectangleF(r.X - 3f, r.Y + 2f, r.Width + 6f, r.Height - 4f), sf);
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
        var bmi = new Win32.BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32, biCompression = 0 };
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
            _animCts.Dispose(); _animWake.Dispose();
            _liveRefreshTimer.Stop(); _liveRefreshTimer.Dispose();
            _titleFont.Dispose(); _sectionFont.Dispose(); _valFont.Dispose(); _itemFont.Dispose(); _textFont.Dispose(); _subFont.Dispose(); _avatarBigFont.Dispose();
            _centerFmt.Dispose(); _leftFmt.Dispose(); _rightFmt.Dispose();
            DisposeSurface();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
}
