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
    Notifications,
    SystemTray
}

/// <summary>
/// Matte layered per-pixel alpha popover implementing the exact spacing (--spacing-2xs=4..xl=24),
/// corner radii (--radius-xs=4, s=6, m=10), flat 24px pill sliders, 36x18 toggle switches, 16px radios,
/// button skins (transparent/default/solid), and component layouts for every Fancy Toolbar module.
/// </summary>
internal sealed unsafe class ToolbarFlyoutForm : Form
{
    private enum BtnSkin { Transparent, Default, Solid }

    private sealed class HitBox { public string Id = ""; public RectangleF Bounds; public Action? OnClick; public Action? OnRightClick; }
    private sealed class SliderHit { public string Id = ""; public RectangleF Track; public Action<int> OnSetPct = _ => { }; }

    private readonly struct Palette
    {
        public readonly Color BgDark, Bg, BgLight, Fg, FgSec, FgMuted, Accent, UiFg, Hover, Pressed, Selected;
        public Palette(WonderToolbarConfig cfg, float ease)
        {
            Color b = WonderTheme.FromHex(cfg.BgColor, 255);
            Color fg = WonderTheme.FromHex(cfg.TextColor, 255);
            Color mu = WonderTheme.FromHex(cfg.MutedColor, 255);
            Color ac = WonderTheme.FromHex(cfg.AccentColor, 255);

            int aSurf = Math.Clamp((int)(250 * ease), 0, 250);
            BgDark   = Color.FromArgb(aSurf, Math.Max(0, b.R - 6), Math.Max(0, b.G - 6), Math.Max(0, b.B - 6));
            Bg       = Color.FromArgb(aSurf, Math.Min(255, b.R + 4), Math.Min(255, b.G + 5), Math.Min(255, b.B + 4));
            BgLight  = Color.FromArgb(aSurf, Math.Min(255, b.R + 16), Math.Min(255, b.G + 19), Math.Min(255, b.B + 17));
            Fg       = Color.FromArgb(Math.Clamp((int)(248 * ease), 0, 248), fg);
            FgSec    = Color.FromArgb(Math.Clamp((int)(215 * ease), 0, 215), mu);
            FgMuted  = Color.FromArgb(Math.Clamp((int)(120 * ease), 0, 120), mu);
            Accent   = Color.FromArgb(Math.Clamp((int)(255 * ease), 0, 255), ac);

            double lum = 0.299 * ac.R + 0.587 * ac.G + 0.114 * ac.B;
            UiFg     = lum > 135
                ? Color.FromArgb(Math.Clamp((int)(255 * ease), 0, 255), 14, 18, 16)
                : Color.FromArgb(Math.Clamp((int)(255 * ease), 0, 255), 248, 250, 252);

            Hover    = Color.FromArgb(Math.Clamp((int)(51 * ease), 0, 56), ac);   // 20%
            Pressed  = Color.FromArgb(Math.Clamp((int)(76 * ease), 0, 80), ac);   // 30%
            Selected = Color.FromArgb(Math.Clamp((int)(26 * ease), 0, 30), ac);   // 10%
        }
    }

    public static bool IsDndActive { get; private set; } = ToolbarNativeControls.GetWindowsDndEnabled();
    public static int UnreadToastCount { get; private set; } = RefreshInitialUnreadCount();
    private static readonly HashSet<long> _dismissedToastIds = [];

    private static int RefreshInitialUnreadCount()
    {
        try { return ToolbarNativeControls.GetRecentWindowsNotifications(12).Count; }
        catch { return 0; }
    }

    private readonly WonderToolbarConfig _cfg;
    private readonly ToolbarSystemMonitor _monitor;
    private readonly Rectangle _screenBounds;
    private readonly bool _openUpward;
    private readonly Point _anchorScreenPt;
    private readonly Action _onOpenPowerModal;
    private readonly Action _onClosed;
    private readonly Action _onStateChanged;
    private readonly Action? _onOpenSettings;
    private readonly Action<string>? _onTogglePinTrayApp;

    private ToolbarFlyoutKind _kind;
    private ToolbarFlyoutKind? _backKind;

    private const int ShadowPad = 12;
    private const float Pad = 8f;       // --spacing-xs
    private const float GapXs = 8f;     // --spacing-xs
    private const float Gap2Xs = 4f;    // --spacing-2xs
    private const float RadXs = 4f;     // --radius-xs
    private const float RadS = 6f;      // --radius-s
    private const float RadM = 10f;     // --radius-m

    private int _panelW, _panelH, _surfW, _surfH;

    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;

    private readonly List<HitBox> _hits = [];
    private readonly List<SliderHit> _sliders = [];
    private SliderHit? _activeSlider;
    private string _hoveredId = "";
    private string _pressedId = "";
    private string _statusMsg = "";

    // Network state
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

    // Media & Device/Mixer drill-in state (exact .media-main-view / .media-device-view)
    private List<AudioDeviceInfo> _audioOutputs = [];
    private List<AudioDeviceInfo> _audioInputs = [];
    private List<AudioAppSessionInfo> _audioSessions = [];
    private bool _audioLoaded;
    private AudioDeviceInfo? _detailDevice; // null = .media-main-view, non-null = .media-device-view (with App Mixer)
    private bool _openMixerOnLoad;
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

    // Exact typography scale (0.8rem = 12.8px base, driven by _cfg.FontFamily)
    private readonly Font _titleFont;
    private readonly Font _sectionFont;
    private readonly Font _valFont;
    private readonly Font _semiFont;
    private readonly Font _textFont;
    private readonly Font _subFont;
    private readonly Font _subBoldFont;
    private readonly Font _avatarBigFont;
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
        Action onClosed,
        Action? onOpenSettings = null,
        Action<string>? onTogglePinTrayApp = null)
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
        _onOpenSettings = onOpenSettings;
        _onTogglePinTrayApp = onTogglePinTrayApp;

        string ff = cfg.FontFamily;
        _titleFont     = ToolbarFonts.Create(ff, 13f, semibold: true);
        _sectionFont   = ToolbarFonts.Create(ff, 10.5f, semibold: true);
        _valFont       = ToolbarFonts.Create(ff, 14f, bold: true);
        _semiFont      = ToolbarFonts.Create(ff, 12.5f, semibold: true);
        _textFont      = ToolbarFonts.Create(ff, 12.5f);
        _subFont       = ToolbarFonts.Create(ff, 11.2f);
        _subBoldFont   = ToolbarFonts.Create(ff, 11.2f, semibold: true);
        _avatarBigFont = ToolbarFonts.Create(ff, 28f, bold: true);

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

    private float Dpi => IsHandleCreated ? Math.Clamp(DeviceDpi / 96f, 1f, 3f) : 1f;
    private PointF ToLogical(Point physical) { float d = Dpi; return new PointF(physical.X / d, physical.Y / d); }

    private void ApplyKindGeometry()
    {
        // Exact official .slu-std-popover logical widths (300px standard, 350px User Menu & Notifications)
        (_panelW, _panelH) = _kind switch
        {
            ToolbarFlyoutKind.UserMenu      => (350, 420),
            ToolbarFlyoutKind.Performance   => (300, 404),
            ToolbarFlyoutKind.Network       => (300, 426),
            ToolbarFlyoutKind.Bluetooth     => (300, 368),
            ToolbarFlyoutKind.Media         => (300, 434),
            ToolbarFlyoutKind.QuickSettings => (300, 386),
            ToolbarFlyoutKind.Calendar      => (300, 326),
            ToolbarFlyoutKind.Keyboard      => (300, 232),
            ToolbarFlyoutKind.Notifications => (350, 424),
            ToolbarFlyoutKind.SystemTray    => (300, 344),
            _                               => (300, 320)
        };
        float d = Dpi;
        _surfW = (int)MathF.Ceiling((_panelW + ShadowPad * 2) * d);
        _surfH = (int)MathF.Ceiling((_panelH + ShadowPad * 2 + 8) * d);

        Size = new Size(_surfW, _surfH);
        int x = Math.Clamp(_anchorScreenPt.X - _surfW / 2, _screenBounds.Left + 4, _screenBounds.Right - _surfW - 4);
        int y = _openUpward
            ? Math.Max(_screenBounds.Top + 4, _anchorScreenPt.Y - (int)MathF.Ceiling((_panelH + ShadowPad + 4) * d))
            : Math.Min(_screenBounds.Bottom - _surfH - 4, _anchorScreenPt.Y - (int)MathF.Ceiling((ShadowPad - 2) * d));
        Location = new Point(x, y);
        CreateSurface(_surfW, _surfH);
    }

    private void SwitchKindInline(ToolbarFlyoutKind target, ToolbarFlyoutKind? backTarget)
    {
        _kind = target;
        _backKind = backTarget;
        _scrollY = _maxScrollY = 0;
        _hoveredId = _pressedId = "";
        _statusMsg = "";
        _wifiPassword = "";
        if (target != ToolbarFlyoutKind.Media) _detailDevice = null;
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
                    PostUi(() =>
                    {
                        _audioOutputs = outs;
                        _audioInputs = ins;
                        _audioSessions = sess;
                        _audioLoaded = true;
                        if (_openMixerOnLoad)
                        {
                            _openMixerOnLoad = false;
                            _detailDevice = outs.FirstOrDefault(d => d.IsDefault) ?? outs.FirstOrDefault();
                        }
                        else if (_detailDevice != null)
                        {
                            _detailDevice = outs.FirstOrDefault(d => d.DeviceId == _detailDevice.DeviceId)
                                         ?? ins.FirstOrDefault(d => d.DeviceId == _detailDevice.DeviceId)
                                         ?? _detailDevice;
                        }
                        RenderAndCommit();
                    });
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
                    PostUi(() =>
                    {
                        IsDndActive = dnd;
                        _toasts = filtered;
                        UnreadToastCount = filtered.Count;
                        _toastsLoaded = true;
                        _onStateChanged();
                        RenderAndCommit();
                    });
                }
                else if (kind == ToolbarFlyoutKind.SystemTray)
                {
                    var apps = ToolbarTrayReader.EnumerateTrayApps();
                    PostUi(() =>
                    {
                        DisposeTrayApps();
                        _trayApps = apps;
                        _trayLoaded = true;
                        RenderAndCommit();
                    });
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
        ApplyKindGeometry(); // Re-apply with exact per-monitor DeviceDpi now that handle is created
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
                long dwmT0 = Stopwatch.GetTimestamp();
                if (DwmFlush() != 0 || (Stopwatch.GetTimestamp() - dwmT0) < (Stopwatch.Frequency / 500))
                    Thread.Sleep(16);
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
        _openAnim = MathF.Min(1f, _openAnim + dt * 8.2f);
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
            if (_kind == ToolbarFlyoutKind.Media && _detailDevice != null) { _detailDevice = null; _scrollY = 0; RenderAndCommit(); return; }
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
        var pt = ToLogical(e.Location);
        for (int i = 0; i < _sliders.Count; i++)
        {
            if (RectangleF.Inflate(_sliders[i].Track, 4f, 4f).Contains(pt))
            {
                _activeSlider = _sliders[i];
                ApplySlider(_activeSlider, pt.X);
                return;
            }
        }
        var hit = _hits.FirstOrDefault(h => h.Bounds.Contains(pt));
        if (hit != null) { _pressedId = hit.Id; RenderAndCommit(); }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pt = ToLogical(e.Location);
        if (_activeSlider != null) { ApplySlider(_activeSlider, pt.X); return; }

        string nextHov = "";
        for (int i = 0; i < _hits.Count; i++)
            if (_hits[i].Bounds.Contains(pt)) { nextHov = _hits[i].Id; break; }
        bool overSlider = _sliders.Any(s => RectangleF.Inflate(s.Track, 4f, 4f).Contains(pt));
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
        if (!string.IsNullOrEmpty(_pressedId)) { _pressedId = ""; RenderAndCommit(); }
        var pt = ToLogical(e.Location);
        if (e.Button == MouseButtons.Left)
            _hits.FirstOrDefault(h => h.Bounds.Contains(pt))?.OnClick?.Invoke();
        else if (e.Button == MouseButtons.Right)
            _hits.FirstOrDefault(h => h.Bounds.Contains(pt))?.OnRightClick?.Invoke();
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

    private void ApplySlider(SliderHit slider, float mouseX)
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
        float dpi = Dpi;
        g.ResetTransform();
        g.ScaleTransform(dpi, dpi);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        float ease = 1f - MathF.Pow(1f - _openAnim, 3f);
        float slideY = (1f - ease) * (_openUpward ? 8f : -8f);
        float px = ShadowPad, py = ShadowPad + 4f + slideY;
        var panelR = new RectangleF(px, py, _panelW, _panelH);
        var pal = new Palette(_cfg, ease);

        // Exact .slu-std-popover soft --shadow-m (zero outer border rim)
        for (int s = 4; s >= 1; s--)
        {
            float sp = s * 2.8f;
            using var spath = WonderTheme.RoundRect(new RectangleF(px - sp * 0.65f, py - sp * 0.2f + 3f, _panelW + sp * 1.3f, _panelH + sp * 1.0f), RadM + sp * 0.3f);
            using var sbr = new SolidBrush(Color.FromArgb(Math.Clamp((int)(28 * ease * (1f - s / 5f)), 2, 28), 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        FillRound(g, panelR, RadM, pal.Bg);

        switch (_kind)
        {
            case ToolbarFlyoutKind.UserMenu:      DrawUserMenu(g, panelR, pal, ease); break;
            case ToolbarFlyoutKind.Performance:   DrawPerformance(g, panelR, pal, ease); break;
            case ToolbarFlyoutKind.Network:       DrawNetwork(g, panelR, pal, ease); break;
            case ToolbarFlyoutKind.Bluetooth:     DrawBluetooth(g, panelR, pal, ease); break;
            case ToolbarFlyoutKind.Media:         DrawMedia(g, panelR, pal, ease); break;
            case ToolbarFlyoutKind.QuickSettings: DrawQuickSettings(g, panelR, pal, ease); break;
            case ToolbarFlyoutKind.Calendar:      DrawCalendar(g, panelR, pal, ease); break;
            case ToolbarFlyoutKind.Keyboard:      DrawKeyboard(g, panelR, pal, ease); break;
            case ToolbarFlyoutKind.Notifications: DrawNotifications(g, panelR, pal, ease); break;
            case ToolbarFlyoutKind.SystemTray:    DrawSystemTray(g, panelR, pal, ease); break;
        }
        g.ResetTransform();

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        var ptDst = new Win32.POINT { X = Left, Y = Top };
        var size = new Win32.SIZE { CX = _surfW, CY = _surfH };
        var ptSrc = new Win32.POINT { X = 0, Y = 0 };
        var blend = new Win32.BLENDFUNCTION { BlendOp = Win32.AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = Win32.AC_SRC_ALPHA };
        Win32.UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref size, _hdcMem, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);
    }

    // =========================================================================
    // 1. NETWORK POPUP (exact network-popup.scss)
    // =========================================================================
    // ---- 1. NETWORK POPUP (exact network-popup.scss: Adapters -> Wi-Fi -> Hotspot -> Available Networks -> Footer) ----
    private long _ipCopiedTicks;
    private bool _hotspotOn;
    private bool _adaptersCollapsed;
    private bool _showNetDetails;
    private int _micPct = 55;
    private bool _micMuted;
    private bool _darkMode = ToolbarNativeControls.GetWindowsDarkMode();

    private void DrawNetwork(Graphics g, RectangleF p, Palette pal, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + SeelenMetrics.PopupPad, w = p.Width - SeelenMetrics.PopupPad * 2f, y = p.Y + SeelenMetrics.PopupPad;

        if (_showNetDetails)
        {
            var bkR = new RectangleF(x, y, 26f, 24f);
            if (_hoveredId == "net-det-back") FillRound(g, bkR, SeelenMetrics.RadiusS, pal.Hover);
            ToolbarSvgIcons.Draw(g, "IoArrowBack", bkR.X + 13f, bkR.Y + 12f, 15f, pal.Fg);
            _hits.Add(new HitBox { Id = "net-det-back", Bounds = bkR, OnClick = () => { _showNetDetails = false; RenderAndCommit(); } });
            using (var tb = new SolidBrush(pal.Fg)) g.DrawString("Network Details", _titleFont, tb, x + 32f, y + 3f);
            y += 34f;

            var cardR = new RectangleF(x, y, w, 152f);
            DrawElevatedCard(g, cardR, SeelenMetrics.RadiusM, pal.BgLight, ease);
            string[] keys = ["Adapter", "Status", "IPv4 Address", "Download", "Upload", "Wi-Fi Radio"];
            string[] vals =
            [
                string.IsNullOrWhiteSpace(s.AdapterName) ? "None" : s.AdapterName,
                s.NetConnected ? "Connected" : "Offline",
                string.IsNullOrWhiteSpace(s.LocalIp) ? "Unavailable" : s.LocalIp,
                ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec),
                ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec),
                _wifiRadioOn ? "Enabled" : "Disabled"
            ];
            float ry = cardR.Y + 10f;
            for (int i = 0; i < keys.Length; i++)
            {
                using (var kb = new SolidBrush(pal.FgSec)) g.DrawString(keys[i], _subBoldFont, kb, cardR.X + 12f, ry);
                using (var vb = new SolidBrush(pal.Fg)) g.DrawString(vals[i], _subFont, vb, new RectangleF(cardR.X + 100f, ry, cardR.Width - 112f, 18f), _rightFmt);
                ry += 22f;
            }
            return;
        }

        if (_backKind.HasValue)
        {
            var bkR = new RectangleF(x, y, 26f, 24f);
            if (_hoveredId == "nav-back") FillRound(g, bkR, SeelenMetrics.RadiusS, pal.Hover);
            ToolbarSvgIcons.Draw(g, "IoArrowBack", bkR.X + 13f, bkR.Y + 12f, 15f, pal.Fg);
            _hits.Add(new HitBox { Id = "nav-back", Bounds = bkR, OnClick = () => SwitchKindInline(_backKind.Value, null) });
            using var tb = new SolidBrush(pal.Fg); g.DrawString("Network", _titleFont, tb, x + 32f, y + 3f);
            y += 30f;
        }

        // 1) NETWORK ADAPTERS header (20px) + IoChevronDown (14x14)
        using (var lb = new SolidBrush(pal.FgSec)) g.DrawString("NETWORK ADAPTERS", _sectionFont, lb, x, y + 3f);
        var colR = new RectangleF(x + w - 20f, y, 20f, 20f);
        if (_hoveredId == "net-col") FillRound(g, colR, 6f, pal.Hover);
        ToolbarSvgIcons.Draw(g, _adaptersCollapsed ? "IoChevronForward" : "IoChevronDown", colR.X + 10f, colR.Y + 10f, 14f, pal.FgSec);
        _hits.Add(new HitBox { Id = "net-col", Bounds = colR, OnClick = () => { _adaptersCollapsed = !_adaptersCollapsed; RenderAndCommit(); } });
        y += 20f;

        if (!_adaptersCollapsed)
        {
            y += 8f; // 8px top margin
            var adR = new RectangleF(x, y, w, 48f);
            ToolbarSvgIcons.Draw(g, "TbNetwork", adR.X + 12f, adR.Y + 24f, 20f, s.NetConnected ? pal.Fg : pal.FgMuted);
            string adapter = string.IsNullOrWhiteSpace(s.AdapterName) ? (s.NetConnected ? "Connected" : "Offline") : s.AdapterName;
            using (var ab = new SolidBrush(pal.Fg)) g.DrawString(adapter, _semiFont, ab, new RectangleF(adR.X + 34f, adR.Y + 4f, adR.Width - 38f, 18f), _leftFmt);

            string stTxt = s.NetConnected ? "Connected" : "Disconnected";
            using (var stb = new SolidBrush(pal.FgSec)) g.DrawString(stTxt, _subFont, stb, adR.X + 34f, adR.Y + 25f);
            if (!string.IsNullOrWhiteSpace(s.LocalIp))
            {
                float stW = g.MeasureString(stTxt, _subFont).Width;
                float ipX = adR.X + 34f + stW + 12f;
                using (var ib = new SolidBrush(pal.FgSec)) g.DrawString(s.LocalIp, _subFont, ib, ipX, adR.Y + 25f);
                float ipW = g.MeasureString(s.LocalIp, _subFont).Width;
                var cpR = new RectangleF(MathF.Min(adR.Right - 22f, ipX + ipW + 8f), adR.Y + 23f, 20f, 20f);
                if (_hoveredId == "net-copy") FillRound(g, cpR, 5f, pal.Hover);
                bool copied = Environment.TickCount64 - _ipCopiedTicks < 1500;
                ToolbarSvgIcons.Draw(g, copied ? "IoCheckmark" : "IoCopyOutline", cpR.X + 10f, cpR.Y + 10f, 14f, copied ? pal.Accent : (_hoveredId == "net-copy" ? pal.Fg : pal.FgSec));
                _hits.Add(new HitBox { Id = "net-copy", Bounds = cpR, OnClick = () => { try { Clipboard.SetText(s.LocalIp); _ipCopiedTicks = Environment.TickCount64; RenderAndCommit(); } catch { } } });
            }
            y += 48f;
        }

        // 1px Horizontal Divider (10px vertical margin)
        y += 10f;
        using (var div1 = new Pen(Color.FromArgb((int)(18 * ease), 255, 255, 255), 1f)) g.DrawLine(div1, x, y, x + w, y);
        y += 10f;

        // 2) Wi-Fi Master Toggle Pill (42px height, 10px radius, #1f1f23 fill, 12px horizontal padding)
        var radR = new RectangleF(x, y, w, 42f);
        DrawElevatedCard(g, radR, 10f, pal.BgLight, ease);
        ToolbarSvgIcons.Draw(g, "IoWifiSharp", radR.X + 21f, radR.Y + 21f, 18f, _wifiRadioOn ? pal.Fg : pal.FgMuted);
        using (var lb = new SolidBrush(pal.Fg)) g.DrawString("Wi-Fi", _semiFont, lb, radR.X + 40f, radR.Y + 12f);

        // 38x20 pill switch (10px radius, 14px thumb 3px from edge)
        var swR = new RectangleF(radR.Right - 50f, radR.Y + 11f, 38f, 20f);
        FillRound(g, swR, 10f, _wifiRadioOn ? pal.Accent : Color.FromArgb((int)(255 * ease), 63, 63, 70));
        float kx = _wifiRadioOn ? swR.Right - 17f : swR.X + 3f;
        using (var kb = new SolidBrush(_wifiRadioOn ? pal.UiFg : Color.FromArgb((int)(255 * ease), 161, 161, 170)))
            g.FillEllipse(kb, kx, swR.Y + 3f, 14f, 14f);
        _hits.Add(new HitBox
        {
            Id = "wifi-rad",
            Bounds = RectangleF.Inflate(swR, 4f, 4f),
            OnClick = () =>
            {
                bool next = !_wifiRadioOn;
                _wifiRadioOn = next;
                _statusMsg = next ? "Enabling Wi-Fi..." : "Wi-Fi turned off";
                RenderAndCommit();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    ToolbarNativeControls.SetWifiRadioState(_wifiIface, next);
                    Thread.Sleep(900);
                    PostUi(() => _statusMsg = "");
                    LoadNativeDataForCurrentKind(triggerWifiScan: next);
                });
            }
        });
        y += 42f;

        // 3) HOTSPOT Section (20px header, 10px top margin + 38px row, 6px top margin)
        y += 10f;
        using (var lb = new SolidBrush(pal.FgSec)) g.DrawString("HOTSPOT", _sectionFont, lb, x, y + 3f);
        y += 26f;
        var hsR = new RectangleF(x, y, w, 38f);
        if (_hoveredId == "net-hs") FillRound(g, hsR, 6f, pal.Hover);
        ToolbarSvgIcons.Draw(g, "MdWifiTethering", hsR.X + 17f, hsR.Y + 19f, 18f, _hotspotOn ? pal.Accent : pal.Fg);
        using (var lb = new SolidBrush(pal.Fg)) g.DrawString(Environment.MachineName, _semiFont, lb, new RectangleF(hsR.X + 36f, hsR.Y + 10f, hsR.Width - 106f, 18f), _leftFmt);
        using (var sb = new SolidBrush(_hotspotOn ? pal.Accent : pal.FgSec))
            g.DrawString(_hotspotOn ? "On" : "Off", _subFont, sb, new RectangleF(hsR.Right - 64f, hsR.Y + 10f, 38f, 18f), _rightFmt);
        ToolbarSvgIcons.Draw(g, "IoChevronForward", hsR.Right - 14f, hsR.Y + 19f, 14f, pal.FgSec);
        _hits.Add(new HitBox { Id = "net-hs", Bounds = hsR, OnClick = () => { _hotspotOn = !_hotspotOn; RenderAndCommit(); } });
        y += 38f;

        // 1px Horizontal Divider (8px vertical margin)
        y += 8f;
        using (var div2 = new Pen(Color.FromArgb((int)(18 * ease), 255, 255, 255), 1f)) g.DrawLine(div2, x, y, x + w, y);
        y += 8f;

        // 4) AVAILABLE NETWORKS header (22px) + 16x16 TbRefresh
        using (var lb = new SolidBrush(pal.FgSec)) g.DrawString("AVAILABLE NETWORKS", _sectionFont, lb, x, y + 4f);
        var refR = new RectangleF(x + w - 24f, y, 24f, 22f);
        if (_hoveredId == "wifi-scan") FillRound(g, refR, 11f, pal.Hover);
        ToolbarSvgIcons.Draw(g, "TbRefresh", refR.X + 12f, refR.Y + 11f, 16f, _wifiScanning ? pal.Accent : pal.FgSec);
        _hits.Add(new HitBox { Id = "wifi-scan", Bounds = refR, OnClick = () => LoadNativeDataForCurrentKind(true) });
        y += 24f;

        float footerH = 48f;
        var listR = new RectangleF(x, y, w, MathF.Max(70f, p.Bottom - y - footerH - SeelenMetrics.PopupPad));
        var prevClip = g.Clip; g.SetClip(listR);

        if (!_wifiRadioOn)
        {
            using var mb = new SolidBrush(pal.FgMuted);
            g.DrawString("Wi-Fi is turned off", _textFont, mb, listR, _centerFmt);
        }
        else if (_wifiList.Count == 0)
        {
            using var mb = new SolidBrush(pal.FgMuted);
            g.DrawString(_wifiScanning ? "Scanning..." : "No networks found", _textFont, mb, listR, _centerFmt);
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
                float rowH = sel ? (needsPass ? 126f : 98f) : 34f;
                totalH += rowH + Gap2Xs;

                var rr = new RectangleF(listR.X, curY, listR.Width - 6f, rowH);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    string rid = $"wifi:{i}";
                    if (sel) FillRound(g, rr, RadS, pal.Selected);
                    else if (_hoveredId == rid) FillRound(g, rr, RadS, pal.Hover);

                    // .wlan-entry-info
                    DrawWifiSignalBars(g, rr.X + 8f, rr.Y + 11f, net.IsInRange ? net.SignalPct : 0, net.IsConnected ? pal.Accent : pal.Fg, pal.FgMuted);
                    using (var nb = new SolidBrush(net.IsConnected ? pal.Accent : pal.Fg))
                        g.DrawString(net.Ssid, _semiFont, nb, new RectangleF(rr.X + 28f, rr.Y + 7f, rr.Width - 116f, 20f), _leftFmt);

                    // .wlan-entry-band pill (2.4G / 5G) + PiPasswordFill lock badge
                    if (!string.IsNullOrEmpty(net.Band))
                    {
                        var br = new RectangleF(rr.Right - (net.IsSecured ? 62f : 42f), rr.Y + 9f, 34f, 16f);
                        FillRound(g, br, RadXs, pal.BgLight);
                        using var bb = new SolidBrush(pal.FgSec); g.DrawString(net.Band, _subBoldFont, bb, br, _centerFmt);
                    }
                    if (net.IsSecured)
                        ToolbarSvgIcons.Draw(g, "PiPasswordFill", rr.Right - 14f, rr.Y + 17f, 13f, net.IsConnected ? pal.Accent : pal.FgSec);

                    var captured = net;
                    if (sel)
                    {
                        // .wlan-entry-extra-info key-value summary
                        float iy = rr.Y + 34f;
                        string secTxt = net.IsSecured ? "Secured" : "Open";
                        string bandTxt = string.IsNullOrEmpty(net.Band) ? "Auto" : net.Band;
                        using (var kb = new SolidBrush(pal.Fg)) g.DrawString("Status", _subBoldFont, kb, rr.X + 10f, iy);
                        using (var vb = new SolidBrush(pal.FgSec)) g.DrawString(net.IsConnected ? "Connected" : (net.IsInRange ? $"Available ({net.SignalPct}%)" : "Saved profile"), _subFont, vb, rr.X + 76f, iy);
                        iy += 16f;
                        using (var kb = new SolidBrush(pal.Fg)) g.DrawString("Security", _subBoldFont, kb, rr.X + 10f, iy);
                        using (var vb = new SolidBrush(pal.FgSec)) g.DrawString($"{secTxt}  •  {bandTxt}", _subFont, vb, rr.X + 76f, iy);

                        if (needsPass)
                        {
                            var passR = new RectangleF(rr.X + 8f, rr.Y + 68f, rr.Width - 16f, 24f);
                            FillRound(g, passR, RadS, pal.BgLight);
                            using (var pen = new Pen(pal.BgDark, 1f))
                            using (var pp = WonderTheme.RoundRect(passR, RadS)) g.DrawPath(pen, pp);
                            string shown = string.IsNullOrEmpty(_wifiPassword) ? "Enter password..." : new string('•', _wifiPassword.Length);
                            using var pb = new SolidBrush(string.IsNullOrEmpty(_wifiPassword) ? pal.FgMuted : pal.Fg);
                            g.DrawString(shown, _subFont, pb, new RectangleF(passR.X + 8f, passR.Y, passR.Width - 16f, passR.Height), _leftFmt);

                            DrawStdBtn(g, new RectangleF(rr.Right - 82f, rr.Y + 96f, 74f, 24f), "Connect", $"wact:{i}", BtnSkin.Solid, pal, ease, () => ConnectUnsavedWifi(captured));
                        }
                        else if (net.IsConnected)
                        {
                            DrawStdBtn(g, new RectangleF(rr.Right - 92f, rr.Y + 68f, 84f, 24f), "Disconnect", $"wact:{i}", BtnSkin.Default, pal, ease, () =>
                            {
                                _statusMsg = $"Disconnecting {captured.Ssid}..."; RenderAndCommit();
                                ThreadPool.QueueUserWorkItem(_ => { ToolbarNativeControls.DisconnectWifi(captured.InterfaceGuid); Thread.Sleep(500); PostUi(() => _statusMsg = ""); LoadNativeDataForCurrentKind(); });
                            });
                        }
                        else
                        {
                            DrawStdBtn(g, new RectangleF(rr.Right - 82f, rr.Y + 68f, 74f, 24f), "Connect", $"wact:{i}", BtnSkin.Solid, pal, ease, () =>
                            {
                                _statusMsg = $"Connecting {captured.Ssid}..."; RenderAndCommit();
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
                curY += rowH + Gap2Xs;
            }
            _maxScrollY = MathF.Max(0f, totalH - listR.Height);
            DrawScrollbar(g, listR, totalH, pal);
        }
        g.Clip = prevClip;

        // 5) Footer: 1px separator + More Network Settings (inline details sub-view, never ms-settings:)
        float fy = listR.Bottom + 6f;
        using (var sep = new Pen(pal.FgMuted, 1f)) g.DrawLine(sep, x, fy, x + w, fy);
        DrawStdBtn(g, new RectangleF(x, fy + 6f, w, 26f), "More Network Settings", "net-more", BtnSkin.Transparent, pal, ease, () => { _showNetDetails = true; RenderAndCommit(); });
    }

    // =========================================================================
    // 2. BLUETOOTH POPUP (exact bluetooth-popup.scss)
    // =========================================================================
    private void DrawBluetooth(Graphics g, RectangleF p, Palette pal, float ease)
    {
        float x = p.X + Pad, w = p.Width - Pad * 2f, y = p.Y + Pad;

        if (_backKind.HasValue)
        {
            DrawStdBtn(g, new RectangleF(x, y, 26f, 24f), "‹", "nav-back", BtnSkin.Transparent, pal, ease, () => SwitchKindInline(_backKind.Value, null));
            using var tb = new SolidBrush(pal.Fg); g.DrawString("Bluetooth", _titleFont, tb, x + 32f, y + 3f);
            y += 30f;
        }

        // .bluetooth-radio-control (bg-light + --shadow-s, radius 6px, icon + label + 36x18 pill switch)
        var radR = new RectangleF(x, y, w, 38f);
        DrawElevatedCard(g, radR, RadS, pal.BgLight, ease);
        DrawBtCategoryGlyph(g, radR.X + 10f, radR.Y + 12f, "Device", _btRadioOn ? pal.Accent : pal.FgMuted);
        using (var lb = new SolidBrush(pal.Fg)) g.DrawString("Bluetooth", _semiFont, lb, radR.X + 30f, radR.Y + 10f);
        DrawPillSwitch(g, radR.Right - 46f, radR.Y + 10f, _btRadioOn, "bt-rad", pal, () =>
        {
            bool next = !_btRadioOn;
            _btRadioOn = next;
            _statusMsg = next ? "Turning Bluetooth on..." : "Turning Bluetooth off...";
            RenderAndCommit();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                ToolbarNativeControls.SetBluetoothRadioOn(next);
                Thread.Sleep(850);
                PostUi(() => _statusMsg = "");
                LoadNativeDataForCurrentKind();
            });
        });
        y += 46f;

        // .bt-list header
        using (var lb = new SolidBrush(pal.FgSec)) g.DrawString("PAIRED DEVICES", _sectionFont, lb, x + Pad, y + 4f);
        DrawStdBtn(g, new RectangleF(x + w - 60f, y, 60f, 22f), "Refresh", "bt-ref", BtnSkin.Transparent, pal, ease, () => LoadNativeDataForCurrentKind());
        y += 26f;

        if (!string.IsNullOrEmpty(_statusMsg))
        {
            using var sb = new SolidBrush(pal.FgSec); g.DrawString(_statusMsg, _subFont, sb, x + Pad, y);
            y += 18f;
        }

        var listR = new RectangleF(x, y, w, p.Bottom - y - Pad);
        var prevClip = g.Clip; g.SetClip(listR);

        if (!_btRadioOn)
        {
            using var mb = new SolidBrush(pal.FgMuted);
            g.DrawString("Bluetooth is turned off", _textFont, mb, listR, _centerFmt);
        }
        else if (_btList.Count == 0)
        {
            using var mb = new SolidBrush(pal.FgMuted);
            g.DrawString("No paired devices", _textFont, mb, listR, _centerFmt);
        }
        else
        {
            float curY = listR.Y - _scrollY;
            float totalH = 0f;
            for (int i = 0; i < _btList.Count; i++)
            {
                var dev = _btList[i];
                bool sel = _selectedBtAddr == dev.AddressFormatted;
                float rowH = sel ? 104f : 36f;
                totalH += rowH + Gap2Xs;

                var rr = new RectangleF(listR.X, curY, listR.Width - 6f, rowH);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    string rid = $"bt:{i}";
                    if (sel) FillRound(g, rr, RadS, pal.Selected);
                    else if (_hoveredId == rid) FillRound(g, rr, RadS, pal.Hover);

                    DrawBtCategoryGlyph(g, rr.X + 8f, rr.Y + 11f, dev.Category, dev.IsConnected ? pal.Accent : pal.FgSec);
                    using (var nb = new SolidBrush(dev.IsConnected ? pal.Fg : pal.FgSec))
                        g.DrawString(dev.Name, _semiFont, nb, new RectangleF(rr.X + 28f, rr.Y + 8f, rr.Width - 102f, 20f), _leftFmt);

                    // .bt-device-battery (mini battery icon + percentage)
                    if (dev.BatteryPct >= 0)
                    {
                        DrawMiniBatteryIcon(g, rr.Right - 56f, rr.Y + 13f, dev.BatteryPct, dev.IsConnected ? pal.Accent : pal.FgSec);
                        using var bt = new SolidBrush(pal.FgSec);
                        g.DrawString($"{dev.BatteryPct}%", _subFont, bt, new RectangleF(rr.X, rr.Y + 9f, rr.Width - 8f, 18f), _rightFmt);
                    }
                    else
                    {
                        using var st = new SolidBrush(dev.IsConnected ? pal.Accent : pal.FgMuted);
                        g.DrawString(dev.IsConnected ? "On" : "Paired", _subFont, st, new RectangleF(rr.X, rr.Y + 9f, rr.Width - 8f, 18f), _rightFmt);
                    }

                    var captured = dev;
                    if (sel)
                    {
                        // .bt-device-extra-info
                        float iy = rr.Y + 36f;
                        using (var kb = new SolidBrush(pal.Fg)) g.DrawString("Status", _subBoldFont, kb, rr.X + 10f, iy);
                        using (var vb = new SolidBrush(pal.FgSec)) g.DrawString(dev.IsConnected ? "Connected" : "Paired", _subFont, vb, rr.X + 76f, iy);
                        iy += 16f;
                        using (var kb = new SolidBrush(pal.Fg)) g.DrawString("Address", _subBoldFont, kb, rr.X + 10f, iy);
                        using (var vb = new SolidBrush(pal.FgSec)) g.DrawString(dev.AddressFormatted, _subFont, vb, rr.X + 76f, iy);

                        // .bt-device-actions
                        if (dev.Category == "Audio")
                        {
                            var matchOut = _audioOutputs.FirstOrDefault(a => a.FriendlyName.Contains(dev.Name, StringComparison.OrdinalIgnoreCase));
                            float btnRight = rr.Right - 8f;
                            if (matchOut != null && !matchOut.IsDefault)
                            {
                                var useR = new RectangleF(btnRight - 76f, rr.Y + 72f, 76f, 24f);
                                DrawStdBtn(g, useR, "Use Audio", $"btuse:{i}", BtnSkin.Solid, pal, ease, () =>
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
                            DrawStdBtn(g, new RectangleF(btnRight - 80f, rr.Y + 72f, 80f, 24f), wantConnect ? "Connect" : "Disconnect", $"btact:{i}",
                                wantConnect ? BtnSkin.Solid : BtnSkin.Default, pal, ease, () =>
                                {
                                    _statusMsg = wantConnect ? $"Connecting {captured.Name}..." : $"Disconnecting {captured.Name}...";
                                    RenderAndCommit();
                                    ThreadPool.QueueUserWorkItem(_ =>
                                    {
                                        bool ok = ToolbarNativeControls.ToggleBluetoothAudioConnection(captured.RawAddress, wantConnect);
                                        Thread.Sleep(750);
                                        PostUi(() => _statusMsg = ok ? "" : "Admin needed for BT service toggle");
                                        LoadNativeDataForCurrentKind();
                                    });
                                });
                        }
                    }

                    var rowHit = RectangleF.Intersect(new RectangleF(rr.X, rr.Y, rr.Width, 36f), listR);
                    if (rowHit.Height > 4f)
                        _hits.Add(new HitBox { Id = rid, Bounds = rowHit, OnClick = () => { _selectedBtAddr = sel ? "" : captured.AddressFormatted; RenderAndCommit(); } });
                }
                curY += rowH + Gap2Xs;
            }
            _maxScrollY = MathF.Max(0f, totalH - listR.Height);
            DrawScrollbar(g, listR, totalH, pal);
        }
        g.Clip = prevClip;

    }

    // =========================================================================
    // 3. MEDIA & AUDIO POPUP (exact media-popup.scss: .media-main-view + .media-device-view drill-in)
    // =========================================================================
    private void DrawMedia(Graphics g, RectangleF p, Palette pal, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + Pad, w = p.Width - Pad * 2f, y = p.Y + Pad;

        if (_detailDevice != null)
        {
            DrawMediaDeviceView(g, p, pal, ease, _detailDevice);
            return;
        }

        if (_backKind.HasValue)
        {
            DrawStdBtn(g, new RectangleF(x, y, 26f, 24f), "‹", "nav-back", BtnSkin.Transparent, pal, ease, () => SwitchKindInline(_backKind.Value, null));
            using var tb = new SolidBrush(pal.Fg); g.DrawString("Media & Audio", _titleFont, tb, x + 32f, y + 3f);
            y += 30f;
        }

        // Scrollable .media-main-view (Master Volume -> Media Sessions -> Output Devices -> Input Devices)
        var viewR = new RectangleF(x, y, w, p.Bottom - y - Pad);
        var prevClip = g.Clip; g.SetClip(viewR);
        float curY = viewR.Y - _scrollY;
        float startY = curY;
        float rw = viewR.Width - 6f;

        // 1) MULTIMEDIA VOLUME (Speaker + Mic thick rounded-pill bars + right-aligned RiEqualizerLine)
        using (var lb = new SolidBrush(pal.FgSec)) g.DrawString("MULTIMEDIA VOLUME", _sectionFont, lb, viewR.X + 2f, curY);
        curY += 16f;
        DrawFlatSliderRow(g, new RectangleF(viewR.X, curY, rw - 28f, 26f), "vol-master", s.IsMuted ? 0 : s.VolumePct, s.IsMuted,
            () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); },
            pct => { _monitor.SetVolumePct(pct); _onStateChanged(); }, false, pal, viewR);
        var eqOutR = new RectangleF(viewR.X + rw - 24f, curY + 1f, 24f, 24f);
        if (_hoveredId == "eq-out") FillRound(g, eqOutR, RadS, pal.Hover);
        ToolbarSvgIcons.Draw(g, "RiEqualizerLine", eqOutR.X + 12f, eqOutR.Y + 12f, 14f, pal.FgSec);
        if (RectangleF.Intersect(eqOutR, viewR).Height > 4f)
            _hits.Add(new HitBox { Id = "eq-out", Bounds = RectangleF.Intersect(eqOutR, viewR), OnClick = () => { _detailDevice = _audioOutputs.FirstOrDefault(d => d.IsDefault) ?? new AudioDeviceInfo("", "Output", true, false); _scrollY = 0; RenderAndCommit(); } });
        curY += 32f;

        // Mic volume row
        var micIconR = new RectangleF(viewR.X, curY, 26f, 26f);
        if (_hoveredId == "mic-mute") FillRound(g, micIconR, RadS, pal.Hover);
        ToolbarSvgIcons.Draw(g, _micMuted ? "IoMicOffOutline" : "IoMicOutline", micIconR.X + 13f, micIconR.Y + 13f, 15f, _micMuted ? pal.FgMuted : pal.Fg);
        if (RectangleF.Intersect(micIconR, viewR).Height > 4f)
            _hits.Add(new HitBox { Id = "mic-mute", Bounds = RectangleF.Intersect(micIconR, viewR), OnClick = () => { _micMuted = !_micMuted; ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.ToggleMicMute()); RenderAndCommit(); } });
        var micTrackR = new RectangleF(viewR.X + 30f, curY + 1f, rw - 60f, 24f);
        FillRound(g, micTrackR, 6f, pal.BgLight);
        float mFrac = _micMuted ? 0f : Math.Clamp(_micPct / 100f, 0f, 1f);
        if (mFrac > 0.01f) FillRound(g, new RectangleF(micTrackR.X, micTrackR.Y, MathF.Max(10f, micTrackR.Width * mFrac), micTrackR.Height), 6f, pal.Accent);
        if (RectangleF.Intersect(micTrackR, viewR).Height > 4f)
            _sliders.Add(new SliderHit { Id = "vol-mic", Track = micTrackR, OnSetPct = pct => { _micPct = Math.Clamp(pct, 0, 100); _micMuted = false; ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.SetMicVolumePct(_micPct)); } });
        var eqInR = new RectangleF(viewR.X + rw - 24f, curY + 1f, 24f, 24f);
        ToolbarSvgIcons.Draw(g, "RiEqualizerLine", eqInR.X + 12f, eqInR.Y + 12f, 14f, pal.FgMuted);
        curY += 36f;

        // 2) Media Sessions (.media-control-session-list -> .media-session)
        if (s.MediaSessions.Count > 0)
        {
            using (var lb = new SolidBrush(pal.FgSec)) g.DrawString("MEDIA", _sectionFont, lb, viewR.X + 2f, curY);
            curY += 16f;
            for (int i = 0; i < s.MediaSessions.Count; i++)
            {
                var sess = s.MediaSessions[i];
                var msR = new RectangleF(viewR.X, curY, rw, 108f);
                if (msR.Bottom >= viewR.Top && msR.Top <= viewR.Bottom)
                {
                    using (var cardPath = WonderTheme.RoundRect(msR, RadM))
                    {
                        var old = g.Clip; g.SetClip(cardPath, CombineMode.Intersect);
                        if (sess.BlurredBg != null)
                        {
                            g.DrawImage(sess.BlurredBg, msR);
                            using var scrim = new SolidBrush(Color.FromArgb((int)(145 * ease), 10, 14, 12));
                            g.FillRectangle(scrim, msR);
                        }
                        else
                        {
                            using var fb = new SolidBrush(pal.BgLight); g.FillRectangle(fb, msR);
                        }
                        g.Clip = old;
                    }

                    // 40x40 thumbnail (.media-session-thumbnail-container)
                    var artR = new RectangleF(msR.X + 8f, msR.Y + 8f, 40f, 40f);
                    if (sess.Thumbnail != null)
                    {
                        using var ap = WonderTheme.RoundRect(artR, RadS);
                        var old = g.Clip; g.SetClip(ap, CombineMode.Intersect); g.DrawImage(sess.Thumbnail, artR); g.Clip = old;
                    }
                    else
                    {
                        FillRound(g, artR, RadS, pal.Selected);
                        using var mb = new SolidBrush(pal.Accent); g.DrawString("♪", _titleFont, mb, artR, _centerFmt);
                    }

                    // Title & Artist with soft shadow
                    var titleR = new RectangleF(artR.Right + 8f, msR.Y + 9f, msR.Width - 64f, 18f);
                    var artSubR = new RectangleF(artR.Right + 8f, msR.Y + 28f, msR.Width - 64f, 16f);
                    using (var sh = new SolidBrush(Color.FromArgb((int)(120 * ease), 0, 0, 0)))
                        g.DrawString(sess.Title, _semiFont, sh, new RectangleF(titleR.X, titleR.Y + 1f, titleR.Width, titleR.Height), _leftFmt);
                    using (var tb = new SolidBrush(pal.Fg)) g.DrawString(sess.Title, _semiFont, tb, titleR, _leftFmt);
                    using (var ab = new SolidBrush(pal.FgSec)) g.DrawString(string.IsNullOrWhiteSpace(sess.Artist) ? (sess.IsPlaying ? "Playing" : "Paused") : sess.Artist, _subFont, ab, artSubR, _leftFmt);

                    // 4px Progress Bar (.media-session-progress)
                    float progY = msR.Y + 55f;
                    string tCur = FormatMinSec(sess.PositionSec);
                    string tEnd = sess.DurationSec > 1 ? FormatMinSec(sess.DurationSec) : "--:--";
                    using (var lb = new SolidBrush(pal.FgSec)) g.DrawString(tCur, _subFont, lb, new RectangleF(msR.X + 8f, progY - 5f, 34f, 16f), _leftFmt);
                    using (var rb = new SolidBrush(pal.FgSec)) g.DrawString(tEnd, _subFont, rb, new RectangleF(msR.Right - 42f, progY - 5f, 34f, 16f), _rightFmt);

                    var trackR = new RectangleF(msR.X + 44f, progY + 1f, msR.Width - 88f, 4f);
                    FillRound(g, trackR, 2f, pal.BgDark);
                    float frac = sess.DurationSec > 1 ? (float)Math.Clamp(sess.PositionSec / sess.DurationSec, 0.0, 1.0) : 0f;
                    if (frac > 0.005f) FillRound(g, new RectangleF(trackR.X, trackR.Y, MathF.Max(4f, trackR.Width * frac), trackR.Height), 2f, pal.Accent);

                    int sIdx = sess.SessionIndex;
                    double dur = sess.DurationSec;
                    if (dur > 1 && RectangleF.Intersect(trackR, viewR).Height > 1f)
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

                    // Centered Transport Actions (.media-session-actions)
                    float by = msR.Y + 74f, cx = msR.X + msR.Width * 0.5f;
                    DrawMediaTransportBtn(g, new RectangleF(cx - 52f, by, 28f, 26f), $"mp:{i}", false, pal, viewR, () => ThreadPool.QueueUserWorkItem(_ => { _monitor.ControlSession(sIdx, "prev"); Thread.Sleep(300); _monitor.Refresh(false, false, false, false, false, false, false, false, false, true); PostUi(RenderAndCommit); }));
                    DrawMediaTransportBtn(g, new RectangleF(cx - 14f, by, 28f, 26f), $"mplay:{i}", sess.IsPlaying, pal, viewR, () => { sess.IsPlaying = !sess.IsPlaying; ThreadPool.QueueUserWorkItem(_ => _monitor.ControlSession(sIdx, "playpause")); _onStateChanged(); RenderAndCommit(); });
                    DrawMediaTransportBtn(g, new RectangleF(cx + 24f, by, 28f, 26f), $"mn:{i}", false, pal, viewR, () => ThreadPool.QueueUserWorkItem(_ => { _monitor.ControlSession(sIdx, "next"); Thread.Sleep(300); _monitor.Refresh(false, false, false, false, false, false, false, false, false, true); PostUi(RenderAndCommit); }));
                }
                curY += 116f;
            }
        }

        // 3) Output Devices + 4) Input Devices (.media-device-group -> .media-device with 16px radio + › mixer button)
        void DrawDevGroup(string title, List<AudioDeviceInfo> devs, string tag, bool isInput)
        {
            using (var lb = new SolidBrush(pal.FgSec)) g.DrawString(title, _sectionFont, lb, viewR.X + 2f, curY);
            curY += 18f;
            if (!_audioLoaded && devs.Count == 0)
            {
                using var eb = new SolidBrush(pal.FgMuted); g.DrawString("Loading...", _subFont, eb, viewR.X + 6f, curY + 2f);
                curY += 24f;
                return;
            }
            if (devs.Count == 0)
            {
                using var eb = new SolidBrush(pal.FgMuted); g.DrawString("None available", _subFont, eb, viewR.X + 6f, curY + 2f);
                curY += 24f;
                return;
            }
            for (int i = 0; i < devs.Count; i++)
            {
                var dev = devs[i];
                var rr = new RectangleF(viewR.X, curY, rw, 30f);
                if (rr.Bottom >= viewR.Top && rr.Top <= viewR.Bottom)
                {
                    string did = $"{tag}:{i}";
                    bool showMixerChevron = !isInput;
                    float nameRightPad = showMixerChevron ? 30f : 6f;
                    var selectR = new RectangleF(rr.X, rr.Y, rr.Width - nameRightPad, rr.Height);
                    if (_hoveredId == did) FillRound(g, selectR, RadS, pal.Hover);

                    // Dual-segment [IoMusicalNotes | IoCall] Multimedia / Communications role pill!
                    var multR = new RectangleF(rr.X, rr.Y + 2f, 24f, 24f);
                    var commR = new RectangleF(rr.X + 25f, rr.Y + 2f, 24f, 24f);
                    string mid = $"{did}:m", cid = $"{did}:c";
                    FillRound(g, multR, RadXs, dev.IsDefault ? pal.Accent : (_hoveredId == mid ? pal.Hover : pal.BgLight));
                    FillRound(g, commR, RadXs, dev.IsDefaultCommunications ? pal.Accent : (_hoveredId == cid ? pal.Hover : pal.BgLight));
                    ToolbarSvgIcons.Draw(g, "IoMusicalNotes", multR.X + 12f, multR.Y + 12f, 12f, dev.IsDefault ? pal.UiFg : pal.FgSec);
                    ToolbarSvgIcons.Draw(g, "IoCall", commR.X + 12f, commR.Y + 12f, 11f, dev.IsDefaultCommunications ? pal.UiFg : pal.FgSec, flipX: true);

                    using (var nb = new SolidBrush(dev.IsDefault ? pal.Fg : pal.FgSec))
                        g.DrawString(dev.FriendlyName, dev.IsDefault ? _semiFont : _textFont, nb, new RectangleF(rr.X + 55f, rr.Y, rr.Width - 55f - nameRightPad, rr.Height), _leftFmt);

                    var captured = dev;
                    var hitM = RectangleF.Intersect(multR, viewR);
                    if (hitM.Height > 4f)
                    {
                        _hits.Add(new HitBox
                        {
                            Id = mid,
                            Bounds = hitM,
                            OnClick = () =>
                            {
                                if (isInput) _audioInputs = _audioInputs.Select(d => d with { IsDefault = d.DeviceId == captured.DeviceId }).ToList();
                                else _audioOutputs = _audioOutputs.Select(d => d with { IsDefault = d.DeviceId == captured.DeviceId }).ToList();
                                RenderAndCommit();
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    ToolbarNativeControls.SetDefaultAudioDeviceRole(captured.DeviceId, communications: false);
                                    if (!isInput) _monitor.ResetAudioEndpoint();
                                    Thread.Sleep(150);
                                    var outs = ToolbarNativeControls.GetAudioDevices(inputs: false);
                                    var ins = ToolbarNativeControls.GetAudioDevices(inputs: true);
                                    PostUi(() => { _audioOutputs = outs; _audioInputs = ins; _onStateChanged(); RenderAndCommit(); });
                                });
                            }
                        });
                    }
                    var hitC = RectangleF.Intersect(commR, viewR);
                    if (hitC.Height > 4f)
                    {
                        _hits.Add(new HitBox
                        {
                            Id = cid,
                            Bounds = hitC,
                            OnClick = () =>
                            {
                                if (isInput) _audioInputs = _audioInputs.Select(d => d with { IsDefaultCommunications = d.DeviceId == captured.DeviceId }).ToList();
                                else _audioOutputs = _audioOutputs.Select(d => d with { IsDefaultCommunications = d.DeviceId == captured.DeviceId }).ToList();
                                RenderAndCommit();
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    ToolbarNativeControls.SetDefaultAudioDeviceRole(captured.DeviceId, communications: true);
                                    Thread.Sleep(150);
                                    var outs = ToolbarNativeControls.GetAudioDevices(inputs: false);
                                    var ins = ToolbarNativeControls.GetAudioDevices(inputs: true);
                                    PostUi(() => { _audioOutputs = outs; _audioInputs = ins; _onStateChanged(); RenderAndCommit(); });
                                });
                            }
                        });
                    }

                    // Right-side RiEqualizerLine drill-in button to App Volume Mixer
                    if (showMixerChevron)
                    {
                        var mixR = new RectangleF(rr.Right - 26f, rr.Y + 2f, 26f, 26f);
                        var mixHit = RectangleF.Intersect(mixR, viewR);
                        if (mixHit.Height > 4f)
                        {
                            if (_hoveredId == $"dmix:{i}") FillRound(g, mixR, RadS, pal.Hover);
                            ToolbarSvgIcons.Draw(g, "RiEqualizerLine", mixR.X + 13f, mixR.Y + 13f, 14f, pal.FgSec);
                            _hits.Add(new HitBox { Id = $"dmix:{i}", Bounds = mixHit, OnClick = () => { _detailDevice = captured; _scrollY = 0; LoadNativeDataForCurrentKind(); RenderAndCommit(); } });
                        }
                    }
                }
                curY += 34f;
            }
            curY += 8f;
        }

        DrawDevGroup("OUTPUT DEVICES", _audioOutputs, "out", isInput: false);
        DrawDevGroup("INPUT DEVICES", _audioInputs, "in", isInput: true);

        // Quick inline App Mixer summary shortcut at bottom of main view
        if (_audioSessions.Count > 0)
        {
            var mixBtnR = new RectangleF(viewR.X, curY, rw, 28f);
            if (mixBtnR.Bottom >= viewR.Top && mixBtnR.Top <= viewR.Bottom)
            {
                var defOut = _audioOutputs.FirstOrDefault(d => d.IsDefault) ?? _audioOutputs.FirstOrDefault();
                DrawStdBtn(g, mixBtnR, $"App Volume Mixer ({_audioSessions.Count})  ›", "open-mix", BtnSkin.Default, pal, ease, () =>
                {
                    _detailDevice = defOut ?? new AudioDeviceInfo("", "Audio Output", true, false);
                    _scrollY = 0;
                    RenderAndCommit();
                }, clipRect: viewR);
            }
            curY += 34f;
        }

        float totalH = curY - startY;
        _maxScrollY = MathF.Max(0f, totalH - viewR.Height);
        DrawScrollbar(g, viewR, totalH, pal);
        g.Clip = prevClip;

    }

    // ---- 3B. Media Device Detail & App Mixer View (.media-device-view) ----
    private void DrawMediaDeviceView(Graphics g, RectangleF p, Palette pal, float ease, AudioDeviceInfo dev)
    {
        var s = _monitor.Current;
        float x = p.X + Pad, w = p.Width - Pad * 2f, y = p.Y + Pad;

        // .media-device-header
        DrawStdBtn(g, new RectangleF(x, y, 26f, 26f), "‹", "dev-back", BtnSkin.Transparent, pal, ease, () =>
        {
            if (_backKind.HasValue && _detailDevice != null)
            {
                _detailDevice = null;
                _scrollY = 0;
                RenderAndCommit();
            }
            else
            {
                _detailDevice = null;
                _scrollY = 0;
                RenderAndCommit();
            }
        });
        using (var tb = new SolidBrush(pal.Fg))
            g.DrawString(dev.FriendlyName, _titleFont, tb, new RectangleF(x + 32f, y + 3f, w - 34f, 20f), _leftFmt);
        y += 34f;

        // Device Master Volume
        using (var lb = new SolidBrush(pal.FgSec)) g.DrawString("VOLUME", _sectionFont, lb, x + 2f, y);
        y += 16f;
        DrawFlatSliderRow(g, new RectangleF(x, y, w, 26f), "dev-vol", s.IsMuted ? 0 : s.VolumePct, s.IsMuted,
            () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); },
            pct => { _monitor.SetVolumePct(pct); _onStateChanged(); }, false, pal, null);
        y += 34f;

        // .media-device-mixer
        using (var lb = new SolidBrush(pal.FgSec)) g.DrawString($"APP MIXER ({_audioSessions.Count})", _sectionFont, lb, x + 2f, y);
        y += 18f;

        float footerH = !dev.IsDefault && !string.IsNullOrEmpty(dev.DeviceId) ? 40f : 0f;
        var listR = new RectangleF(x, y, w, p.Bottom - y - footerH - Pad);
        var prevClip = g.Clip; g.SetClip(listR);

        if (_audioSessions.Count == 0)
        {
            using var mb = new SolidBrush(pal.FgMuted);
            g.DrawString("No active audio apps", _textFont, mb, listR, _centerFmt);
        }
        else
        {
            float curY = listR.Y - _scrollY;
            float totalH = _audioSessions.Count * 50f;
            for (int i = 0; i < _audioSessions.Count; i++)
            {
                var app = _audioSessions[i];
                var rr = new RectangleF(listR.X, curY, listR.Width - 6f, 44f);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    // .media-device-mixer-entry: 16x16 app icon + app label + 24px flat pill slider
                    var ico = ToolbarNativeControls.GetSmallAppIcon(app.ExePath);
                    float nx = rr.X + 4f;
                    if (ico != null) { g.DrawImage(ico, new RectangleF(nx, rr.Y + 1f, 16f, 16f)); nx += 22f; }
                    using (var nb = new SolidBrush(pal.Fg))
                        g.DrawString(app.Name, _subBoldFont, nb, new RectangleF(nx, rr.Y, rr.Right - nx - 4f, 16f), _leftFmt);

                    var captured = app;
                    var pids = captured.Pids.Count > 0 ? captured.Pids : [captured.Pid];
                    DrawFlatSliderRow(g, new RectangleF(rr.X, rr.Y + 19f, rr.Width, 24f), $"appvol:{i}",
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
                            else _pendingAppVolFlush = (pids, pct);
                        },
                        false, pal, listR);
                }
                curY += 50f;
            }
            _maxScrollY = MathF.Max(0f, totalH - listR.Height);
            DrawScrollbar(g, listR, totalH, pal);
        }
        g.Clip = prevClip;

        // .media-device-footer
        if (footerH > 0)
        {
            float fy = p.Bottom - footerH;
            using (var sep = new Pen(pal.FgMuted, 1f)) g.DrawLine(sep, x, fy, x + w, fy);
            DrawStdBtn(g, new RectangleF(x, fy + 8f, w, 26f), "Set as Default Device", "dev-setdef", BtnSkin.Solid, pal, ease, () =>
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    ToolbarNativeControls.SetDefaultAudioDevice(dev.DeviceId);
                    _monitor.ResetAudioEndpoint();
                    LoadNativeDataForCurrentKind();
                });
            });
        }
    }

    // =========================================================================
    // 4. USER MENU POPUP (exact user-menu.scss: 350px, 70px avatar, 28px corner buttons, expandable dirs)
    // =========================================================================
    private void DrawUserMenu(Graphics g, RectangleF p, Palette pal, float ease)
    {
        float x = p.X + Pad, w = p.Width - Pad * 2f, y = p.Y + Pad;
        string user = ToolbarNativeControls.GetUserDisplayName();
        string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();

        // .user-profile-container (70x70 avatar + 28x28 corner Power & Lock buttons w/ 2px bg border)
        var avR = new RectangleF(x + 4f, y + 4f, 70f, 70f);
        var avBmp = ToolbarNativeControls.GetUserProfileBitmap();
        if (avBmp != null) g.DrawImage(avBmp, avR);
        else
        {
            using var ab = new SolidBrush(pal.BgLight); g.FillEllipse(ab, avR);
            using var at = new SolidBrush(pal.FgSec); g.DrawString(initial, _avatarBigFont, at, avR, _centerFmt);
        }

        DrawUserCornerCircle(g, new RectangleF(avR.X - 4f, avR.Bottom - 24f, 28f, 28f), "usr-pwr", pal, () => { Close(); _onOpenPowerModal(); });
        DrawUserCornerCircle(g, new RectangleF(avR.Right - 24f, avR.Bottom - 24f, 28f, 28f), "usr-lock", pal, () => { Close(); LockWorkStation(); });

        using (var ub = new SolidBrush(pal.Fg)) g.DrawString(user, _titleFont, ub, avR.Right + 14f, avR.Y + 18f);
        using (var mb = new SolidBrush(pal.FgSec)) g.DrawString(Environment.MachineName, _textFont, mb, avR.Right + 14f, avR.Y + 38f);

        y = avR.Bottom + 14f;
        using (var lb = new SolidBrush(pal.FgSec)) g.DrawString("DIRECTORIES", _sectionFont, lb, x + Pad, y);
        y += 18f;

        (string id, string label, string path)[] dirs =
        [
            ("dir-desk", "Desktop",   Environment.GetFolderPath(Environment.SpecialFolder.Desktop)),
            ("dir-docs", "Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("dir-dl",   "Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")),
            ("dir-pics", "Pictures",  Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("dir-mus",  "Music",     Environment.GetFolderPath(Environment.SpecialFolder.MyMusic))
        ];

        var listR = new RectangleF(x, y, w, p.Bottom - y - Pad);
        var prevClip = g.Clip; g.SetClip(listR);
        float curY = listR.Y - _scrollY;
        float startY = curY;

        foreach (var (id, label, dirPath) in dirs)
        {
            bool expanded = _expandedDirId == id;
            var rr = new RectangleF(listR.X, curY, listR.Width - 6f, 32f);
            if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
            {
                if (_hoveredId == id) FillRound(g, rr, RadS, pal.Hover);
                DrawFolderGlyph(g, rr.X + 8f, rr.Y + 10f, expanded ? pal.Accent : pal.FgSec);
                using (var tb = new SolidBrush(expanded ? pal.Accent : pal.Fg))
                    g.DrawString(label, _semiFont, tb, new RectangleF(rr.X + 30f, rr.Y, rr.Width - 98f, rr.Height), _leftFmt);

                DrawStdBtn(g, new RectangleF(rr.Right - 66f, rr.Y + 5f, 44f, 22f), "Open", $"op:{id}", BtnSkin.Transparent, pal, ease, () => { Close(); TryStart("explorer.exe", dirPath); }, clipRect: listR);
                using (var cb = new SolidBrush(pal.FgSec))
                    g.DrawString(expanded ? "⌄" : "›", _semiFont, cb, new RectangleF(rr.Right - 20f, rr.Y, 16f, rr.Height), _centerFmt);

                var rowHit = RectangleF.Intersect(new RectangleF(rr.X, rr.Y, rr.Width - 70f, rr.Height), listR);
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
            curY += 34f;

            if (expanded)
            {
                if (_expandedFiles.Count == 0)
                {
                    using var eb = new SolidBrush(pal.FgMuted);
                    g.DrawString("Empty folder", _subFont, eb, listR.X + 30f, curY + 4f);
                    curY += 24f;
                }
                else
                {
                    for (int f = 0; f < _expandedFiles.Count; f++)
                    {
                        var fe = _expandedFiles[f];
                        var fr = new RectangleF(listR.X + 12f, curY, listR.Width - 18f, 26f);
                        if (fr.Bottom >= listR.Top && fr.Top <= listR.Bottom)
                        {
                            string fid = $"file:{f}";
                            if (_hoveredId == fid) FillRound(g, fr, RadS, pal.Hover);
                            using (var nb = new SolidBrush(pal.Fg))
                                g.DrawString(fe.Name, _subFont, nb, new RectangleF(fr.X + 8f, fr.Y, fr.Width - 66f, fr.Height), _leftFmt);
                            using (var db = new SolidBrush(pal.FgMuted))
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
        DrawScrollbar(g, listR, totalH, pal);
        g.Clip = prevClip;

    }

    // =========================================================================
    // 5. CALENDAR POPUP (exact calendar-popup.scss: 300px, clickable header, 1:1 cells, 3x4 year view)
    // =========================================================================
    private void DrawCalendar(Graphics g, RectangleF p, Palette pal, float ease)
    {
        float x = p.X + Pad, w = p.Width - Pad * 2f, y = p.Y + Pad;
        DateTime now = DateTime.Now;

        // .calendar-header (margin-bottom: 16px)
        string hdrTxt = _calYearView ? _calMonth.Year.ToString() : _calMonth.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
        var titleR = new RectangleF(x, y, w - 60f, 26f);
        if (_hoveredId == "cal-mode") FillRound(g, titleR, RadS, pal.Hover);
        using (var tb = new SolidBrush(pal.Fg))
            g.DrawString(hdrTxt, _titleFont, tb, new RectangleF(titleR.X + 8f, titleR.Y, titleR.Width - 8f, titleR.Height), _leftFmt);
        _hits.Add(new HitBox { Id = "cal-mode", Bounds = titleR, OnClick = () => { _calYearView = !_calYearView; RenderAndCommit(); } });

        DrawStdBtn(g, new RectangleF(x + w - 56f, y, 26f, 26f), "‹", "cal-prev", BtnSkin.Transparent, pal, ease, () => { _calMonth = _calYearView ? _calMonth.AddYears(-1) : _calMonth.AddMonths(-1); RenderAndCommit(); });
        DrawStdBtn(g, new RectangleF(x + w - 26f, y, 26f, 26f), "›", "cal-next", BtnSkin.Transparent, pal, ease, () => { _calMonth = _calYearView ? _calMonth.AddYears(1) : _calMonth.AddMonths(1); RenderAndCommit(); });
        y += 38f;

        if (_calYearView)
        {
            // .calendar-year-view (3x4 grid, gap 8px)
            float cw = (w - GapXs * 2f) / 3f;
            const float ch = 52f;
            for (int m = 1; m <= 12; m++)
            {
                int col = (m - 1) % 3, row = (m - 1) / 3;
                var mr = new RectangleF(x + col * (cw + GapXs), y + row * (ch + GapXs), cw, ch);
                bool isCur = _calMonth.Year == now.Year && m == now.Month;
                string mid = $"cm:{m}";
                if (_hoveredId == mid) FillRound(g, mr, RadS, pal.Hover);
                using var mb = new SolidBrush(isCur ? pal.Accent : pal.Fg);
                g.DrawString(CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedMonthName(m), isCur ? _titleFont : _semiFont, mb, mr, _centerFmt);
                int capM = m;
                _hits.Add(new HitBox { Id = mid, Bounds = mr, OnClick = () => { _calMonth = new DateTime(_calMonth.Year, capM, 1); _calYearView = false; RenderAndCommit(); } });
            }
            y += 4 * (ch + GapXs) + 4f;
        }
        else
        {
            string[] days = ["Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"];
            float colW = w / 7f;
            using (var mb = new SolidBrush(pal.FgSec))
                for (int c = 0; c < 7; c++) g.DrawString(days[c], _semiFont, mb, new RectangleF(x + c * colW, y, colW, 20f), _centerFmt);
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
                        FillRound(g, cr, RadS, pal.Accent);
                        using var st = new SolidBrush(pal.UiFg);
                        g.DrawString(day.Day.ToString(), _semiFont, st, cr, _centerFmt);
                    }
                    else
                    {
                        if (_hoveredId == cid) FillRound(g, cr, RadS, pal.Hover);
                        using var dt = new SolidBrush(isToday ? pal.Accent : (inMonth ? pal.Fg : pal.FgMuted));
                        g.DrawString(day.Day.ToString(), isToday ? _titleFont : _textFont, dt, cr, _centerFmt);
                    }
                    DateTime capDay = day;
                    _hits.Add(new HitBox { Id = cid, Bounds = cr, OnClick = () => { _selectedDate = capDay; RenderAndCommit(); } });
                }
            }
            y += 6 * cellH + 8f;
        }

        var footR = new RectangleF(x, y, w, 24f);
        if (_hoveredId == "cal-now") FillRound(g, footR, RadS, pal.Hover);
        using (var tb = new SolidBrush(pal.FgSec)) g.DrawString(now.ToString("dddd, MMM d  •  hh:mm:ss tt"), _subFont, tb, footR, _centerFmt);
        _hits.Add(new HitBox { Id = "cal-now", Bounds = footR, OnClick = () => { _calMonth = new DateTime(now.Year, now.Month, 1); _selectedDate = now.Date; _calYearView = false; RenderAndCommit(); } });
    }

    // =========================================================================
    // 6. KEYBOARD LAYOUT SELECTOR (exact keyboard-selector.scss: 300px, 20px code + stacked info)
    // =========================================================================
    private void DrawKeyboard(Graphics g, RectangleF p, Palette pal, float ease)
    {
        float x = p.X + Pad, w = p.Width - Pad * 2f, y = p.Y + Pad;
        using (var tb = new SolidBrush(pal.Fg)) g.DrawString("Keyboard Layout", _titleFont, tb, x + 4f, y + 2f);
        y += 28f;

        if (_kbLayouts.Count == 0)
        {
            using var mb = new SolidBrush(pal.FgMuted);
            g.DrawString("Single system layout active", _textFont, mb, new RectangleF(x, y, w, 80f), _centerFmt);
            return;
        }

        for (int i = 0; i < _kbLayouts.Count && y + 40f < p.Bottom - Pad; i++)
        {
            var kb = _kbLayouts[i];
            var rr = new RectangleF(x, y, w, 40f);
            string kid = $"kb:{i}";
            if (kb.IsActive) FillRound(g, rr, RadS, pal.Selected);
            else if (_hoveredId == kid) FillRound(g, rr, RadS, pal.Hover);

            using (var cb = new SolidBrush(kb.IsActive ? pal.Accent : pal.FgSec))
                g.DrawString(kb.ShortCode, _semiFont, cb, new RectangleF(rr.X + 8f, rr.Y, 32f, rr.Height), _centerFmt);
            using (var nb = new SolidBrush(kb.IsActive ? pal.Accent : pal.Fg))
                g.DrawString(kb.DisplayName, _semiFont, nb, new RectangleF(rr.X + 46f, rr.Y + 4f, rr.Width - 54f, 18f), _leftFmt);
            using (var sb = new SolidBrush(pal.FgSec))
                g.DrawString(kb.IsActive ? "Active layout" : "Click to switch", _subFont, sb, new RectangleF(rr.X + 46f, rr.Y + 21f, rr.Width - 54f, 15f), _leftFmt);

            IntPtr hkl = kb.Hkl;
            _hits.Add(new HitBox { Id = kid, Bounds = rr, OnClick = () => { ToolbarNativeControls.SwitchKeyboardLayout(hkl); _monitor.Refresh(false, false, false, false, false, false, false, false, false, false, true); _onStateChanged(); Close(); } });
            y += 44f;
        }
    }

    // =========================================================================
    // 7. SYSTEM PERFORMANCE POPUP (300px, elevated bg-light sparkline cards)
    // =========================================================================
    private void DrawPerformance(Graphics g, RectangleF p, Palette pal, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + Pad, w = p.Width - Pad * 2f, y = p.Y + Pad;

        using (var tb = new SolidBrush(pal.FgSec)) g.DrawString("SYSTEM PERFORMANCE", _sectionFont, tb, x + 2f, y);
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string upStr = up.Days > 0 ? $"Up {up.Days}d {up.Hours}h" : $"Up {up.Hours}h {up.Minutes}m";
        using (var mb = new SolidBrush(pal.FgSec)) g.DrawString(upStr, _subFont, mb, new RectangleF(x, y - 1f, w, 16f), _rightFmt);
        y += 20f;

        void DrawMetricCard(string label, string val, byte[] ring)
        {
            var r = new RectangleF(x, y, w, 72f);
            DrawElevatedCard(g, r, RadM, pal.BgLight, ease);
            using (var mb = new SolidBrush(pal.FgSec)) g.DrawString(label, _sectionFont, mb, r.X + 10f, r.Y + 7f);
            using (var vb = new SolidBrush(pal.Fg)) g.DrawString(val, _valFont, vb, new RectangleF(r.X, r.Y + 4f, r.Width - 10f, 20f), _rightFmt);
            DrawSparkline(g, new RectangleF(r.X + 10f, r.Y + 26f, r.Width - 20f, 38f), ring, s.HistoryHead, s.HistoryCount, pal.Accent, ease);
            y += 78f;
        }

        DrawMetricCard("CPU", $"{s.CpuPct}%", s.CpuHistory);
        DrawMetricCard($"MEMORY ({s.RamUsedGb:0.0}/{s.RamTotalGb:0.0} GB)", $"{s.RamPct}%", s.RamHistory);
        DrawMetricCard("GPU 3D ENGINE", $"{s.GpuPct}%", s.GpuHistory);

        var dnR = new RectangleF(x, y, w, 52f);
        DrawElevatedCard(g, dnR, RadM, pal.BgLight, ease);
        string diskStr = s.DiskTotalGb > 0 ? $"Disk C: {s.DiskUsedGb:0}/{s.DiskTotalGb:0} GB ({s.DiskPct}%)" : $"Disk Activity: {s.DiskPct}%";
        using (var db = new SolidBrush(pal.Fg)) g.DrawString(diskStr, _subFont, db, dnR.X + 10f, dnR.Y + 8f);
        using (var nb = new SolidBrush(pal.FgSec)) g.DrawString($"Net: ↓ {ToolbarSystemMonitor.FormatSpeed(s.DownBytesPerSec)}  •  ↑ {ToolbarSystemMonitor.FormatSpeed(s.UpBytesPerSec)}", _subFont, nb, dnR.X + 10f, dnR.Y + 28f);
        y += 60f;

        float bw = (w - GapXs) * 0.5f;
        DrawStdBtn(g, new RectangleF(x, y, bw, 30f), "Task Manager", "perf-tm", BtnSkin.Default, pal, ease, () => { Close(); TryStart("taskmgr.exe", ""); });
        DrawStdBtn(g, new RectangleF(x + bw + GapXs, y, bw, 30f), "Trim RAM", "perf-trim", BtnSkin.Default, pal, ease, () => { Win32.TrimWorkingSet(compact: true); RenderAndCommit(); });
    }

    // =========================================================================
    // 8. QUICK SETTINGS POPUP (exact quick-settings.scss: 300px, 2x3 80px tiles + HDR + 24px flat sliders)
    // =========================================================================
    private void DrawQuickSettings(Graphics g, RectangleF p, Palette pal, float ease)
    {
        var s = _monitor.Current;
        float x = p.X + Pad, w = p.Width - Pad * 2f, y = p.Y + Pad;

        (string id, string icon, string label, bool active, Action act)[] tiles =
        [
            ("qs-net", "IoWifiSharp", "Wi-Fi", _wifiRadioOn || s.NetConnected, () => SwitchKindInline(ToolbarFlyoutKind.Network, ToolbarFlyoutKind.QuickSettings)),
            ("qs-bt",  "IoBluetooth", "Bluetooth", _btRadioOn, () => SwitchKindInline(ToolbarFlyoutKind.Bluetooth, ToolbarFlyoutKind.QuickSettings)),
            ("qs-hs",  "MdWifiTethering", "Hotspot", _hotspotOn, () => { _hotspotOn = !_hotspotOn; RenderAndCommit(); }),
            ("qs-hdr", "TbHdr", "High Dynamic Range", _hdrSupported && _hdrEnabled, () =>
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
            }),
            ("qs-dm",  _darkMode ? "IoMoon" : "IoSunny", _darkMode ? "Dark Mode" : "Light Mode", _darkMode, () =>
            {
                _darkMode = !_darkMode;
                RenderAndCommit();
                ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.SetWindowsDarkMode(_darkMode));
            }),
            ("qs-eye", "IoEye", "Eye Care", ToolbarNativeControls.IsNightWarmthEnabled, () => { ToolbarNativeControls.ToggleNightWarmth(); RenderAndCommit(); })
        ];

        // .radio-buttons-container (2x3 grid, gap 8px, min-height 72px, radius 10px, exact react-icons)
        float tileW = (w - GapXs) * 0.5f;
        const float tileH = 72f;
        for (int i = 0; i < tiles.Length; i++)
        {
            int col = i % 2, row = i / 2;
            var tr = new RectangleF(x + col * (tileW + GapXs), y + row * (tileH + GapXs), tileW, tileH);
            var t = tiles[i];
            bool hov = _hoveredId == t.id;
            Color fill = t.active
                ? (hov ? Color.FromArgb((int)(235 * ease), pal.Accent) : pal.Accent)
                : (hov ? pal.Hover : pal.BgLight);
            if (!hov && !t.active) DrawElevatedCard(g, tr, RadM, fill, ease);
            else FillRound(g, tr, RadM, fill);

            Color fg = t.active ? pal.UiFg : pal.Fg;
            ToolbarSvgIcons.Draw(g, t.icon, tr.X + tr.Width * 0.5f, tr.Y + 25f, 24f, fg);
            using (var lb = new SolidBrush(fg)) g.DrawString(t.label, _subBoldFont, lb, new RectangleF(tr.X + 4f, tr.Y + 44f, tr.Width - 8f, 22f), _centerFmt);
            _hits.Add(new HitBox { Id = t.id, Bounds = tr, OnClick = t.act });
        }

        // Brightness pill bar
        y += 3 * (tileH + GapXs) + 4f;
        int brVal = _brightnessPct >= 0 ? _brightnessPct : 100;
        DrawFlatSliderRow(g, new RectangleF(x, y, w, 26f), "qs-br", brVal, false,
            () => { int next = brVal > 55 ? 40 : 100; _brightnessPct = next; ToolbarNativeControls.SetBrightnessPct(next); RenderAndCommit(); },
            pct => { _brightnessPct = Math.Clamp(pct, 5, 100); ToolbarNativeControls.SetBrightnessPct(_brightnessPct); }, true, pal, null);
        y += 32f;

        // DEFAULT MULTIMEDIA VOLUME (Speaker + Mic pill bars with 100% / 55% labels)
        using (var lb = new SolidBrush(pal.FgSec)) g.DrawString("DEFAULT MULTIMEDIA VOLUME", _sectionFont, lb, x + 2f, y);
        y += 16f;
        DrawFlatSliderRow(g, new RectangleF(x, y, w, 26f), "qs-vol", s.IsMuted ? 0 : s.VolumePct, s.IsMuted,
            () => { _monitor.ToggleMute(); _onStateChanged(); RenderAndCommit(); },
            pct => { _monitor.SetVolumePct(pct); _onStateChanged(); }, false, pal, null);
        y += 30f;

        var mIconR = new RectangleF(x, y, 26f, 26f);
        if (_hoveredId == "qs-mic") FillRound(g, mIconR, RadS, pal.Hover);
        ToolbarSvgIcons.Draw(g, _micMuted ? "IoMicOffOutline" : "IoMicOutline", mIconR.X + 13f, mIconR.Y + 13f, 15f, _micMuted ? pal.FgMuted : pal.Fg);
        _hits.Add(new HitBox { Id = "qs-mic", Bounds = mIconR, OnClick = () => { _micMuted = !_micMuted; ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.ToggleMicMute()); RenderAndCommit(); } });
        var mTrackR = new RectangleF(x + 32f, y + 1f, w - 70f, 24f);
        FillRound(g, mTrackR, 6f, pal.BgLight);
        float mf = _micMuted ? 0f : Math.Clamp(_micPct / 100f, 0f, 1f);
        if (mf > 0.01f) FillRound(g, new RectangleF(mTrackR.X, mTrackR.Y, MathF.Max(10f, mTrackR.Width * mf), mTrackR.Height), 6f, pal.Accent);
        _sliders.Add(new SliderHit { Id = "qs-mic-sl", Track = mTrackR, OnSetPct = pct => { _micPct = Math.Clamp(pct, 0, 100); _micMuted = false; ThreadPool.QueueUserWorkItem(_ => ToolbarNativeControls.SetMicVolumePct(_micPct)); } });
        using (var pb = new SolidBrush(pal.FgSec)) g.DrawString($"{(_micMuted ? 0 : _micPct)}%", _subFont, pb, new RectangleF(x + w - 34f, y, 34f, 26f), _rightFmt);
        y += 32f;

        // .quick-settings-footer: bottom-right gear (RiSettings4Fill) + power (IoPower)
        string batInfo = s.HasBattery ? $"Battery {s.BatteryPct}%{(s.IsCharging ? " · Charging" : "")}" : "AC Power";
        using (var mb = new SolidBrush(pal.FgSec)) g.DrawString(batInfo, _subFont, mb, new RectangleF(x + 2f, y, w - 76f, 26f), _leftFmt);

        var gearR = new RectangleF(x + w - 60f, y, 28f, 26f);
        if (_hoveredId == "qs-gear") FillRound(g, gearR, RadS, pal.Hover);
        ToolbarSvgIcons.Draw(g, "RiSettings4Fill", gearR.X + 14f, gearR.Y + 13f, 15f, pal.Fg);
        _hits.Add(new HitBox { Id = "qs-gear", Bounds = gearR, OnClick = () => { _openMixerOnLoad = true; SwitchKindInline(ToolbarFlyoutKind.Media, ToolbarFlyoutKind.QuickSettings); } });

        var pwrR = new RectangleF(x + w - 28f, y, 28f, 26f);
        if (_hoveredId == "qs-pm") FillRound(g, pwrR, RadS, pal.Hover);
        ToolbarSvgIcons.Draw(g, "IoPower", pwrR.X + 14f, pwrR.Y + 13f, 15f, pal.Fg);
        _hits.Add(new HitBox { Id = "qs-pm", Bounds = pwrR, OnClick = () => { Close(); _onOpenPowerModal(); } });
    }

    // =========================================================================
    // 9. NOTIFICATIONS POPUP (exact notifications.scss: 350px, elevated cards w/ header divider)
    // =========================================================================
    private void DrawNotifications(Graphics g, RectangleF p, Palette pal, float ease)
    {
        float x = p.X + Pad, w = p.Width - Pad * 2f, y = p.Y + Pad;

        // .notifications-popup-header
        using (var tb = new SolidBrush(pal.Fg)) g.DrawString("Notifications", _titleFont, tb, x + 4f, y + 3f);

        // DND Pill Switch + Label
        using (var db = new SolidBrush(IsDndActive ? pal.Accent : pal.FgSec))
            g.DrawString("DND", _subBoldFont, db, new RectangleF(x + w - 146f, y + 4f, 34f, 18f), _rightFmt);
        DrawPillSwitch(g, x + w - 108f, y + 4f, IsDndActive, "notif-dnd", pal, () =>
        {
            IsDndActive = ToolbarNativeControls.SetWindowsDndEnabled(!IsDndActive);
            _onStateChanged();
            RenderAndCommit();
        });
        DrawStdBtn(g, new RectangleF(x + w - 66f, y, 66f, 24f), "Clear All", "notif-clr", BtnSkin.Transparent, pal, ease, () =>
        {
            foreach (var t in _toasts) _dismissedToastIds.Add(t.Id);
            _toasts.Clear();
            UnreadToastCount = 0;
            _onStateChanged();
            RenderAndCommit();
        });
        y += 32f;

        // .notifications-popup-body
        float footerH = 66f;
        var listR = new RectangleF(x, y, w, p.Bottom - y - footerH - Pad);
        var prevClip = g.Clip; g.SetClip(listR);

        if (!_toastsLoaded)
        {
            using var mb = new SolidBrush(pal.FgMuted); g.DrawString("Loading notifications...", _semiFont, mb, listR, _centerFmt);
        }
        else if (_toasts.Count == 0)
        {
            using var mb = new SolidBrush(pal.FgMuted); g.DrawString("No notifications", _semiFont, mb, listR, _centerFmt);
        }
        else
        {
            float curY = listR.Y - _scrollY;
            float totalH = 0f;
            for (int i = 0; i < _toasts.Count; i++)
            {
                var toast = _toasts[i];
                bool hasBody = !string.IsNullOrWhiteSpace(toast.Body);
                float rowH = hasBody ? 76f : 56f;
                totalH += rowH + GapXs;

                var rr = new RectangleF(listR.X, curY, listR.Width - 6f, rowH);
                if (rr.Bottom >= listR.Top && rr.Top <= listR.Bottom)
                {
                    string nid = $"ntf:{i}";
                    // .notification (bg-light + --shadow-s, radius-m 10px, padding 8px)
                    DrawElevatedCard(g, rr, RadM, _hoveredId == nid ? Color.FromArgb(pal.BgLight.A, Math.Min(255, pal.BgLight.R + 6), Math.Min(255, pal.BgLight.G + 8), Math.Min(255, pal.BgLight.B + 7)) : pal.BgLight, ease);

                    // .notification-header (with 1px bottom border!)
                    using (var ab = new SolidBrush(pal.FgSec))
                        g.DrawString(toast.AppName, _subBoldFont, ab, new RectangleF(rr.X + 8f, rr.Y + 6f, rr.Width - 96f, 16f), _leftFmt);

                    string timeStr = toast.ArrivalTime.Date == DateTime.Today ? toast.ArrivalTime.ToString("hh:mm tt") : toast.ArrivalTime.ToString("MMM d");
                    using (var tm = new SolidBrush(pal.FgMuted))
                        g.DrawString(timeStr, _subFont, tm, new RectangleF(rr.X, rr.Y + 6f, rr.Width - 28f, 16f), _rightFmt);

                    var capToast = toast;
                    var disR = new RectangleF(rr.Right - 24f, rr.Y + 4f, 20f, 20f);
                    if (_hoveredId == $"ntfx:{i}") FillRound(g, disR, RadXs, pal.Hover);
                    using (var xb = new SolidBrush(pal.FgSec)) g.DrawString("×", _semiFont, xb, disR, _centerFmt);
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
                                UnreadToastCount = _toasts.Count;
                                _onStateChanged();
                                RenderAndCommit();
                            }
                        });
                    }

                    using (var sep = new Pen(pal.FgMuted, 1f))
                        g.DrawLine(sep, rr.X + 8f, rr.Y + 25f, rr.Right - 8f, rr.Y + 25f);

                    // .notification-body (bold title + body)
                    using (var ttl = new SolidBrush(pal.Fg))
                        g.DrawString(toast.Title, _semiFont, ttl, new RectangleF(rr.X + 8f, rr.Y + 29f, rr.Width - 16f, 18f), _leftFmt);
                    if (hasBody)
                    {
                        using var bd = new SolidBrush(pal.FgSec);
                        g.DrawString(toast.Body, _subFont, bd, new RectangleF(rr.X + 8f, rr.Y + 48f, rr.Width - 16f, 20f), _leftFmt);
                    }

                    var cardHit = RectangleF.Intersect(new RectangleF(rr.X, rr.Y, rr.Width - 26f, rr.Height), listR);
                    if (cardHit.Height > 4f)
                    {
                        _hits.Add(new HitBox
                        {
                            Id = nid,
                            Bounds = cardHit,
                            OnClick = () =>
                            {
                                Close();
                                if (!string.IsNullOrWhiteSpace(capToast.LaunchUri) && capToast.LaunchUri.Contains("://"))
                                    TryStart(capToast.LaunchUri, "");
                                else
                                    ToolbarSystemMonitor.OpenNotificationsAndCalendar();
                            }
                        });
                    }
                }
                curY += rowH + GapXs;
            }
            _maxScrollY = MathF.Max(0f, totalH - listR.Height);
            DrawScrollbar(g, listR, totalH, pal);
        }
        g.Clip = prevClip;

        // .notifications-popup-footer (Clipboard + Refresh + Win Center)
        float fy = listR.Bottom + 6f;
        var clipR = new RectangleF(x, fy, w, 26f);
        FillRound(g, clipR, RadS, pal.BgLight);
        string clipPreview = string.IsNullOrWhiteSpace(_clipboardText) ? "Clipboard is empty" : "Clipboard: " + _clipboardText.Replace('\r', ' ').Replace('\n', ' ');
        using (var cb = new SolidBrush(string.IsNullOrWhiteSpace(_clipboardText) ? pal.FgMuted : pal.FgSec))
            g.DrawString(clipPreview, _subFont, cb, new RectangleF(clipR.X + 8f, clipR.Y, clipR.Width - 54f, clipR.Height), _leftFmt);
        DrawStdBtn(g, new RectangleF(clipR.Right - 46f, clipR.Y + 3f, 42f, 20f), "Clear", "clip-clr", BtnSkin.Transparent, pal, ease, () =>
        {
            try { Clipboard.Clear(); _clipboardText = ""; RenderAndCommit(); } catch { }
        });

        fy += 32f;
        DrawStdBtn(g, new RectangleF(x, fy, 74f, 24f), "Refresh", "notif-ref", BtnSkin.Transparent, pal, ease, () =>
        {
            _dismissedToastIds.Clear();
            LoadNativeDataForCurrentKind();
        });
        DrawStdBtn(g, new RectangleF(x + 80f, fy, 118f, 24f), "Windows Center", "notif-win", BtnSkin.Transparent, pal, ease, () =>
        {
            Close();
            ToolbarSystemMonitor.OpenNotificationsAndCalendar();
        });
    }

    // =========================================================================
    // EXACT SHARED CONTROLS (inputs.scss & buttons.scss)
    // =========================================================================

    /// <summary>Exact input[type="range"][data-skin="flat"]: 24px tall rounded bar, accent@20% track, solid accent fill, zero thumb.</summary>
    private void DrawFlatSliderRow(Graphics g, RectangleF r, string id, int pct, bool mutedIcon, Action onIconClick, Action<int> onSetPct, bool isBrightness, Palette pal, RectangleF? clipRect)
    {
        var iconR = new RectangleF(r.X, r.Y + (r.Height - 24f) * 0.5f, 26f, 24f);
        if (_hoveredId == id + ":ico") FillRound(g, iconR, RadS, pal.Hover);
        if (isBrightness) ToolbarSvgIcons.Draw(g, "IoSunny", iconR.X + 13f, iconR.Y + 12f, 15f, pal.Fg);
        else ToolbarSvgIcons.Draw(g, (mutedIcon || pct == 0) ? "IoVolumeMuteOutline" : "IoVolumeHighOutline", iconR.X + 13f, iconR.Y + 12f, 15f, mutedIcon ? pal.FgMuted : pal.Fg);

        var iconHit = clipRect.HasValue ? RectangleF.Intersect(iconR, clipRect.Value) : iconR;
        if (iconHit.Height > 4f)
            _hits.Add(new HitBox { Id = id + ":ico", Bounds = iconHit, OnClick = onIconClick });

        // Exact 24px (1.5rem) flat pill slider
        var trackR = new RectangleF(r.X + 32f, r.Y + (r.Height - 24f) * 0.5f, r.Width - 68f, 24f);
        var slHit = clipRect.HasValue ? RectangleF.Intersect(trackR, clipRect.Value) : trackR;
        if (slHit.Height > 4f)
            _sliders.Add(new SliderHit { Id = id, Track = trackR, OnSetPct = onSetPct });

        using (var tp = WonderTheme.RoundRect(trackR, RadS))
        {
            using (var tbr = new SolidBrush(pal.Hover)) g.FillPath(tbr, tp);
            float frac = Math.Clamp(pct / 100f, 0f, 1f);
            if (frac > 0.005f)
            {
                var old = g.Clip;
                g.SetClip(tp, CombineMode.Intersect);
                using var fbr = new SolidBrush(pal.Accent);
                g.FillRectangle(fbr, trackR.X, trackR.Y, trackR.Width * frac, trackR.Height);
                g.Clip = old;
            }
        }

        using var vb = new SolidBrush(pal.FgSec);
        g.DrawString($"{pct}%", _subFont, vb, new RectangleF(r.Right - 32f, r.Y, 32f, r.Height), _rightFmt);
    }

    /// <summary>Exact input[type="checkbox"][data-skin="switch"]: 36x18 pill track + 14x14 circular knob.</summary>
    private void DrawPillSwitch(Graphics g, float x, float y, bool isOn, string id, Palette pal, Action onToggle)
    {
        var r = new RectangleF(x, y, 36f, 18f);
        Color trackCol = isOn ? pal.Accent : pal.FgMuted;
        FillRound(g, r, 9f, trackCol);
        float kx = isOn ? x + 20f : x + 2f;
        using (var kb = new SolidBrush(isOn ? pal.UiFg : pal.Fg))
            g.FillEllipse(kb, kx, y + 2f, 14f, 14f);
        _hits.Add(new HitBox { Id = id, Bounds = RectangleF.Inflate(r, 3f, 3f), OnClick = onToggle });
    }

    /// <summary>Exact input[type="radio"][data-skin="default"]: 16x16 circle, 2px border unchecked, solid accent + 8px center dot checked.</summary>
    private static void DrawRadioDot(Graphics g, float x, float y, bool isChecked, Palette pal)
    {
        if (isChecked)
        {
            using var ab = new SolidBrush(pal.Accent); g.FillEllipse(ab, x, y, 16f, 16f);
            using var ib = new SolidBrush(pal.UiFg); g.FillEllipse(ib, x + 4f, y + 4f, 8f, 8f);
        }
        else
        {
            using var pen = new Pen(pal.FgMuted, 1.8f); g.DrawEllipse(pen, x + 1f, y + 1f, 14f, 14f);
        }
    }

    /// <summary>Exact button[data-skin="transparent"|"default"|"solid"] from shared/buttons.scss.</summary>
    private void DrawStdBtn(Graphics g, RectangleF r, string label, string id, BtnSkin skin, Palette pal, float ease, Action onClick, RectangleF? clipRect = null)
    {
        bool hov = _hoveredId == id;
        bool prs = _pressedId == id;
        var drawR = prs ? new RectangleF(r.X + 0.5f, r.Y + 1f, r.Width - 1f, r.Height - 1f) : r;

        Color fg = pal.Fg;
        if (skin == BtnSkin.Solid)
        {
            DrawElevatedCard(g, drawR, RadS, hov ? Color.FromArgb(pal.Accent.A, Math.Min(255, pal.Accent.R + 14), Math.Min(255, pal.Accent.G + 14), Math.Min(255, pal.Accent.B + 14)) : pal.Accent, ease);
            fg = pal.UiFg;
        }
        else if (skin == BtnSkin.Default)
        {
            DrawElevatedCard(g, drawR, RadS, pal.BgLight, ease);
            if (hov) fg = pal.Accent;
        }
        else
        {
            if (prs) FillRound(g, drawR, RadS, pal.Pressed);
            else if (hov) FillRound(g, drawR, RadS, pal.Hover);
        }

        using var tb = new SolidBrush(fg);
        g.DrawString(label, _semiFont, tb, drawR, _centerFmt);

        var hitR = clipRect.HasValue ? RectangleF.Intersect(r, clipRect.Value) : r;
        if (hitR.Height > 4f)
            _hits.Add(new HitBox { Id = id, Bounds = hitR, OnClick = onClick });
    }

    private void DrawUserCornerCircle(Graphics g, RectangleF r, string id, Palette pal, Action onClick)
    {
        bool hov = _hoveredId == id;
        using (var br = new SolidBrush(hov ? pal.BgDark : pal.Bg)) g.FillEllipse(br, r);
        using (var pen = new Pen(pal.Bg, 2f)) g.DrawEllipse(pen, r);

        using var ipen = new Pen(hov ? pal.Accent : pal.FgSec, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (id == "usr-lock") { g.DrawArc(ipen, cx - 2.6f, cy - 5.2f, 5.2f, 5.2f, 180, 180); g.DrawRectangle(ipen, cx - 4f, cy - 1.5f, 8f, 5.8f); }
        else { g.DrawArc(ipen, cx - 4.6f, cy - 4.2f, 9.2f, 9.2f, -55, 290); g.DrawLine(ipen, cx, cy - 5.4f, cx, cy + 0.5f); }
        _hits.Add(new HitBox { Id = id, Bounds = r, OnClick = onClick });
    }

    private void DrawMediaTransportBtn(Graphics g, RectangleF r, string id, bool isPlaying, Palette pal, RectangleF clipRect, Action onClick)
    {
        if (_hoveredId == id) FillRound(g, r, RadS, pal.Hover);
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        if (id.StartsWith("mplay:"))
            ToolbarSvgIcons.Draw(g, isPlaying ? "IoPause" : "IoPlay", cx, cy, 14f, pal.Fg);
        else if (id.StartsWith("mp:"))
            ToolbarSvgIcons.Draw(g, "IoPlaySkipBack", cx, cy, 13f, pal.Fg);
        else
            ToolbarSvgIcons.Draw(g, "IoPlaySkipForward", cx, cy, 13f, pal.Fg);
        var hit = RectangleF.Intersect(r, clipRect);
        if (hit.Height > 4f) _hits.Add(new HitBox { Id = id, Bounds = hit, OnClick = onClick });
    }

    private void DrawScrollbar(Graphics g, RectangleF viewport, float totalH, Palette pal)
    {
        if (totalH <= viewport.Height + 1f || _maxScrollY <= 0.5f) return;
        float thumbH = MathF.Max(22f, viewport.Height * (viewport.Height / totalH));
        float thumbY = viewport.Y + (_scrollY / _maxScrollY) * (viewport.Height - thumbH);
        FillRound(g, new RectangleF(viewport.Right - 4f, thumbY, 4f, thumbH), 2f, pal.FgMuted);
    }

    private static void DrawElevatedCard(Graphics g, RectangleF r, float radius, Color fill, float ease)
    {
        using (var sp = WonderTheme.RoundRect(new RectangleF(r.X, r.Y + 1.5f, r.Width, r.Height), radius))
        using (var sb = new SolidBrush(Color.FromArgb(Math.Clamp((int)(34 * ease), 0, 36), 0, 0, 0)))
            g.FillPath(sb, sp);
        FillRound(g, r, radius, fill);
    }

    private static void FillRound(Graphics g, RectangleF r, float radius, Color col)
    {
        using var p = WonderTheme.RoundRect(r, radius);
        using var b = new SolidBrush(col);
        g.FillPath(b, p);
    }

    private static string FormatMinSec(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes}:{ts.Seconds:00}";
    }

    // ---- Crisp Vector Glyphs ----

    private static void DrawWifiGlyphSmall(Graphics g, float x, float y, Color c)
    {
        using var pen = new Pen(c, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, x + 0.5f, y + 1f, 13f, 13f, 225, 90);
        g.DrawArc(pen, x + 3f, y + 3.8f, 8f, 8f, 225, 90);
        using var br = new SolidBrush(c);
        g.FillEllipse(br, x + 5.7f, y + 8.6f, 2.6f, 2.6f);
    }

    private static void DrawWifiSignalBars(Graphics g, float x, float y, int pct, Color active, Color inactive)
    {
        int bars = pct <= 0 ? 0 : pct >= 75 ? 4 : pct >= 50 ? 3 : pct >= 25 ? 2 : 1;
        for (int b = 0; b < 4; b++)
        {
            float bh = 3.5f + b * 2.5f;
            using var br = new SolidBrush(b < bars ? active : inactive);
            g.FillRectangle(br, x + b * 3.5f, y + (12f - bh), 2.3f, bh);
        }
    }

    private static void DrawMiniBatteryIcon(Graphics g, float x, float y, int pct, Color c)
    {
        using (var pen = new Pen(c, 1.1f)) g.DrawRectangle(pen, x, y, 14f, 8f);
        using (var br = new SolidBrush(c))
        {
            g.FillRectangle(br, x + 14.5f, y + 2f, 1.8f, 4f);
            float fw = Math.Clamp(pct / 100f, 0f, 1f) * 10.6f;
            if (fw > 0.5f) g.FillRectangle(br, x + 1.7f, y + 1.7f, fw, 4.6f);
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
        using var pen = new Pen(c, 1.85f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
        switch (id)
        {
            case "qs-net":
                g.DrawArc(pen, r.X + 2, r.Y + 4, 20, 20, 225, 90);
                g.DrawArc(pen, r.X + 6, r.Y + 8, 12, 12, 225, 90);
                using (var br = new SolidBrush(c)) g.FillEllipse(br, cx - 1.8f, r.Y + 16.5f, 3.6f, 3.6f);
                break;
            case "qs-bt":
                g.DrawLines(pen, [new PointF(r.X + 6, r.Y + 6.5f), new PointF(r.X + 18, r.Y + 16.5f), new PointF(cx, r.Y + 21), new PointF(cx, r.Y + 3), new PointF(r.X + 18, r.Y + 7.5f), new PointF(r.X + 6, r.Y + 17.5f)]);
                break;
            case "qs-aud":
                g.DrawPolygon(pen, [new PointF(r.X + 3, cy - 3), new PointF(r.X + 7.5f, cy - 3), new PointF(r.X + 12.5f, cy - 7.5f), new PointF(r.X + 12.5f, cy + 7.5f), new PointF(r.X + 7.5f, cy + 3), new PointF(r.X + 3, cy + 3)]);
                g.DrawArc(pen, r.X + 12, cy - 4.5f, 6, 9, -45, 90);
                g.DrawArc(pen, r.X + 13, cy - 7f, 9, 14, -48, 96);
                break;
            case "qs-pwr":
                g.DrawLines(pen, [new PointF(cx + 2f, r.Y + 2.5f), new PointF(cx - 5.5f, cy + 1f), new PointF(cx + 0.5f, cy + 1f), new PointF(cx - 2f, r.Bottom - 2.5f), new PointF(cx + 5.5f, cy - 1f), new PointF(cx - 0.5f, cy - 1f), new PointF(cx + 2f, r.Y + 2.5f)]);
                break;
            case "qs-nl":
                g.DrawArc(pen, r.X + 4, r.Y + 3.5f, 16, 16, 35, 235);
                break;
            case "qs-hdr":
                using (var hp = WonderTheme.RoundRect(new RectangleF(r.X - 2f, r.Y + 4f, r.Width + 4f, r.Height - 8f), 5f))
                    g.DrawPath(pen, hp);
                using (var fnt = new Font("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var br = new SolidBrush(c))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("HDR", fnt, br, new RectangleF(r.X - 2f, r.Y + 4f, r.Width + 4f, r.Height - 8f), sf);
                break;
        }
    }

    private List<TrayAppItem> _trayApps = [];
    private bool _trayLoaded;

    private void DisposeTrayApps()
    {
        foreach (var t in _trayApps) t.Dispose();
        _trayApps.Clear();
    }

    private void DrawSystemTray(Graphics g, RectangleF panelR, Palette pal, float ease)
    {
        float x = panelR.X + 14f, y = panelR.Y + 14f, w = panelR.Width - 28f;

        // Header: SYSTEM TRAY + count + Refresh button
        using (var lb = new SolidBrush(pal.FgSec))
            g.DrawString($"SYSTEM TRAY ({_trayApps.Count})", _sectionFont, lb, x, y + 4f);

        var refR = new RectangleF(x + w - 58f, y, 58f, 22f);
        FillRound(g, refR, 4f, _hoveredId == "tray-refresh" ? pal.Hover : pal.BgLight);
        using (var rb = new SolidBrush(_hoveredId == "tray-refresh" ? pal.Accent : pal.FgSec))
            g.DrawString("Refresh", _subFont, rb, refR, _centerFmt);
        _hits.Add(new HitBox
        {
            Id = "tray-refresh",
            Bounds = refR,
            OnClick = () => { _trayLoaded = false; LoadNativeDataForCurrentKind(); RenderAndCommit(); }
        });
        y += 30f;

        using (var div = new Pen(Color.FromArgb((int)(20 * ease), 255, 255, 255), 1f))
            g.DrawLine(div, x, y, x + w, y);
        y += 10f;

        float listH = panelR.Bottom - y - 30f;
        var listR = new RectangleF(x, y, w, MathF.Max(60f, listH));

        if (!_trayLoaded)
        {
            using var mb = new SolidBrush(pal.FgSec);
            g.DrawString("Scanning system tray apps...", _textFont, mb, listR, _centerFmt);
        }
        else if (_trayApps.Count == 0)
        {
            using var mb = new SolidBrush(pal.FgSec);
            g.DrawString("No background tray apps detected.", _textFont, mb, listR, _centerFmt);
        }
        else
        {
            const float rowH = 32f;
            const float gap = 3f;
            float contentH = _trayApps.Count * (rowH + gap);
            _maxScrollY = MathF.Max(0f, contentH - listR.Height);
            _scrollY = Math.Clamp(_scrollY, 0f, _maxScrollY);

            var oldClip = g.Clip;
            g.SetClip(listR);

            float rowW = _maxScrollY > 0.5f ? (listR.Width - 8f) : listR.Width;
            float ry = listR.Y - _scrollY;
            for (int i = 0; i < _trayApps.Count; i++)
            {
                var app = _trayApps[i];
                var rr = new RectangleF(listR.X, ry, rowW, rowH);
                if (rr.Bottom >= listR.Y && rr.Top <= listR.Bottom)
                {
                    string hid = $"tray-app-{i}";
                    string pinId = $"tray-pin-{i}";
                    string pinKey = !string.IsNullOrWhiteSpace(app.ProcessName) ? app.ProcessName : app.Name;
                    bool isPinned = !string.IsNullOrWhiteSpace(pinKey) &&
                        (_cfg.PinnedTrayApps?.Any(p => p.Equals(pinKey, StringComparison.OrdinalIgnoreCase)) ?? false);
                    bool rowHov = _hoveredId == hid;
                    bool pinHov = _hoveredId == pinId;
                    bool anyHov = rowHov || pinHov;

                    FillRound(g, rr, 5f, anyHov ? pal.Hover : pal.BgDark);
                    if (anyHov)
                    {
                        using var bp = WonderTheme.RoundRect(rr, 5f);
                        using var pen = new Pen(Color.FromArgb((int)(85 * ease), pal.Accent), 1f);
                        g.DrawPath(pen, bp);
                    }

                    // App icon (18x18)
                    var iconR = new RectangleF(rr.X + 8f, rr.Y + (rowH - 18f) * 0.5f, 18f, 18f);
                    if (app.Icon != null)
                    {
                        g.DrawImage(app.Icon, iconR);
                    }
                    else
                    {
                        FillRound(g, iconR, 4f, pal.BgLight);
                        using var ib = new SolidBrush(pal.Accent);
                        string ch = string.IsNullOrEmpty(app.Name) ? "•" : app.Name[..1].ToUpperInvariant();
                        g.DrawString(ch, _subBoldFont, ib, iconR, _centerFmt);
                    }

                    // App Name ONLY (clean single-line, vertically centered)
                    var pinR = new RectangleF(rr.Right - 26f, rr.Y + (rowH - 22f) * 0.5f, 22f, 22f);
                    float tx = iconR.Right + 9f;
                    float tw = MathF.Max(20f, pinR.X - tx - 6f);
                    using (var tb = new SolidBrush(rowHov ? pal.Accent : pal.Fg))
                        g.DrawString(app.Name, _semiFont, tb, new RectangleF(tx, rr.Y, tw, rowH), _leftFmt);

                    // Compact pin icon button on the right
                    if (pinHov) FillRound(g, pinR, 4f, pal.Pressed);
                    else if (isPinned) FillRound(g, pinR, 4f, pal.Selected);

                    Color pinCol = isPinned ? pal.Accent : (pinHov ? pal.Fg : pal.FgMuted);
                    DrawTrayPinGlyph(g, pinR, isPinned, pinCol);

                    var captured = app;
                    string capturedPinKey = pinKey;
                    bool capturedPinned = isPinned;

                    var pinHit = RectangleF.Intersect(pinR, listR);
                    if (pinHit.Height > 4f && !string.IsNullOrWhiteSpace(capturedPinKey))
                    {
                        _hits.Add(new HitBox
                        {
                            Id = pinId,
                            Bounds = pinHit,
                            OnClick = () =>
                            {
                                _onTogglePinTrayApp?.Invoke(capturedPinKey);
                                RenderAndCommit();
                            }
                        });
                    }

                    var rowHit = RectangleF.Intersect(new RectangleF(rr.X, rr.Y, MathF.Max(10f, pinR.X - rr.X - 2f), rr.Height), listR);
                    if (rowHit.Height > 4f)
                    {
                        _hits.Add(new HitBox
                        {
                            Id = hid,
                            Bounds = rowHit,
                            OnClick = () =>
                            {
                                var pt = Cursor.Position;
                                Close();
                                ToolbarTrayReader.ActivateItem(captured, rightClick: false, pt, _onOpenSettings);
                            },
                            OnRightClick = () =>
                            {
                                var pt = Cursor.Position;
                                Close();
                                ToolbarTrayReader.ActivateItem(captured, rightClick: true, pt, _onOpenSettings,
                                    onTogglePin: () => _onTogglePinTrayApp?.Invoke(capturedPinKey),
                                    isPinned: capturedPinned);
                            }
                        });
                    }
                }
                ry += rowH + gap;
            }

            DrawScrollbar(g, listR, contentH, pal);
            g.Clip = oldClip;
        }

        // Footer hint
        var footR = new RectangleF(x, panelR.Bottom - 24f, w, 16f);
        using var fb = new SolidBrush(pal.FgMuted);
        g.DrawString("Click: Open  ·  Right-click: Menu  ·  Pin: Show on bar", _subFont, fb, footR, _centerFmt);
    }

    private static void DrawTrayPinGlyph(Graphics g, RectangleF r, bool filled, Color col)
    {
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        var st = g.Save();
        g.TranslateTransform(cx, cy);
        g.RotateTransform(45f);

        using var pen = new Pen(col, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        // Pin head + body + needle (tilted 45deg)
        var headPts = new[]
        {
            new PointF(-2.5f, -5.0f),
            new PointF( 2.5f, -5.0f),
            new PointF( 1.8f, -1.0f),
            new PointF( 3.6f,  0.8f),
            new PointF(-3.6f,  0.8f),
            new PointF(-1.8f, -1.0f)
        };
        if (filled)
        {
            using var br = new SolidBrush(col);
            g.FillPolygon(br, headPts);
        }
        g.DrawPolygon(pen, headPts);
        g.DrawLine(pen, 0f, 0.8f, 0f, 5.2f);
        g.Restore(st);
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
            _titleFont.Dispose(); _sectionFont.Dispose(); _valFont.Dispose(); _semiFont.Dispose(); _textFont.Dispose(); _subFont.Dispose(); _subBoldFont.Dispose(); _avatarBigFont.Dispose();
            _centerFmt.Dispose(); _leftFmt.Dispose(); _rightFmt.Dispose();
            DisposeTrayApps();
            DisposeSurface();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
}
