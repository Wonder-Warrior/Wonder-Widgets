using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WonderWidgets.SDK;

namespace WonderWidgets.Host;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Replace any previously running WonderWidgets instance cleanly
        int myPid = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("WonderWidgets"))
        {
            if (p.Id != myPid)
            {
                try { p.Kill(); p.WaitForExit(500); } catch { }
            }
            p.Dispose();
        }

        ApplicationConfiguration.Initialize();
        using var ctx = new HostApplicationContext();
        Application.Run(ctx);
    }
}

internal sealed class HostApplicationContext : ApplicationContext
{
    private const int HotkeyId = 0x5757; // Ctrl+Alt+M
    private readonly AddonManager _manager;
    private readonly NotifyIcon _trayIcon;
    private readonly Icon _appIcon;
    private readonly Icon _traySmallIcon;
    private readonly HotkeyMessageWindow _hotkeyWnd;
    private readonly Control _uiInvoker;
    private readonly System.Windows.Forms.Timer _startupTrimTimer;
    private readonly System.Windows.Forms.Timer _periodicTrimTimer;
    private DashboardForm? _dashboard;
    private bool _sessionLocked;
    private bool _systemSuspended;
    private bool _displayOff;

    public HostApplicationContext()
    {
        _uiInvoker = new Control();
        _ = _uiInvoker.Handle; // Force handle creation on the UI thread for safe cross-thread marshaling
        _manager = new AddonManager(OpenDashboard);
        _hotkeyWnd = new HotkeyMessageWindow(
            () => ToggleDashboard(),
            () => EnsureTrayIconVisible(),
            isDisplayOff =>
            {
                _displayOff = isDisplayOff;
                SyncPowerSuspendState();
            });
        Win32.RegisterHotKey(_hotkeyWnd.Handle, HotkeyId, Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_NOREPEAT, (uint)Keys.M);
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _appIcon = LoadAppIcon();
        _traySmallIcon = new Icon(_appIcon, 32, 32);

        _trayIcon = new NotifyIcon
        {
            Icon = _traySmallIcon,
            Text = "Wonder Widgets",
            Visible = true
        };

        var trayMenu = new ContextMenuStrip
        {
            BackColor = WonderTheme.Surface1,
            ForeColor = WonderTheme.TextPrimary,
            Font = WonderTheme.FontSmall,
            ShowImageMargin = false,
            Renderer = new PrecisionMatteMenuRenderer()
        };
        trayMenu.Items.Add("Open Dashboard", null, (_, _) => OpenDashboard(null));
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Exit Wonder Widgets", null, (_, _) => ExitThread());
        _trayIcon.ContextMenuStrip = trayMenu;

        // Single-click opens or focuses the Dashboard; double-click exits Wonder Widgets
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                OpenDashboard(null);
        };
        _trayIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ExitThread();
        };

        // Ensure Windows 11 / Seelen UI promotes our tray icon out of the hidden overflow chevron
        var promoteTimer = new System.Windows.Forms.Timer { Interval = 600 };
        promoteTimer.Tick += (_, _) =>
        {
            promoteTimer.Stop();
            promoteTimer.Dispose();
            PromoteTrayIconInWindows11();
        };
        promoteTimer.Start();

        _manager.DiscoverAndStartAll();

        // Trim cold initialization pages once async addon startup (e.g., Media Foundation, SMTC) settles
        _startupTrimTimer = new System.Windows.Forms.Timer { Interval = 4500 };
        _startupTrimTimer.Tick += (_, _) =>
        {
            _startupTrimTimer.Stop();
            Win32.TrimWorkingSet(compact: true);
        };
        _startupTrimTimer.Start();

        // Gentle periodic working-set trim during multi-hour uptime (skipped while Dashboard is open)
        _periodicTrimTimer = new System.Windows.Forms.Timer { Interval = 15 * 60 * 1000 };
        _periodicTrimTimer.Tick += (_, _) =>
        {
            if (_dashboard == null || _dashboard.IsDisposed)
                Win32.TrimWorkingSet(compact: false);
        };
        _periodicTrimTimer.Start();
    }

    private static void PromoteTrayIconInWindows11()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: false);
            if (root == null) return;
            foreach (var subName in root.GetSubKeyNames())
            {
                try
                {
                    using var sub = Registry.CurrentUser.OpenSubKey($@"Control Panel\NotifyIconSettings\{subName}", writable: true);
                    if (sub == null) continue;
                    string? path = sub.GetValue("ExecutablePath") as string;
                    if (path != null && path.Equals(exe, StringComparison.OrdinalIgnoreCase))
                    {
                        if (sub.GetValue("IsPromoted") == null)
                            sub.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private void EnsureTrayIconVisible()
    {
        try
        {
            _trayIcon.Visible = false;
            _trayIcon.Icon = _traySmallIcon;
            _trayIcon.Visible = true;
        }
        catch { }
    }

    private void ToggleDashboard()
    {
        if (_dashboard != null && !_dashboard.IsDisposed)
        {
            if (_dashboard.WindowState == FormWindowState.Minimized)
            {
                _dashboard.WindowState = FormWindowState.Normal;
                _dashboard.BringToFront();
                _dashboard.Activate();
            }
            else
            {
                _dashboard.Close();
            }
            return;
        }
        OpenDashboard(null);
    }

    private void OpenDashboard(string? addonId)
    {
        if (!_uiInvoker.IsDisposed && _uiInvoker.IsHandleCreated && _uiInvoker.InvokeRequired)
        {
            try { _uiInvoker.BeginInvoke(() => OpenDashboard(addonId)); } catch { }
            return;
        }

        if (_dashboard != null && !_dashboard.IsDisposed)
        {
            if (_dashboard.WindowState == FormWindowState.Minimized)
                _dashboard.WindowState = FormWindowState.Normal;
            if (!string.IsNullOrEmpty(addonId)) _dashboard.SelectView(addonId);
            // Briefly toggle TopMost to reliably bring the window above other apps on Windows
            _dashboard.TopMost = true;
            _dashboard.TopMost = false;
            _dashboard.BringToFront();
            _dashboard.Activate();
            return;
        }

        _dashboard = new DashboardForm(_manager, addonId, _appIcon, () => ExitThread());
        _dashboard.FormClosed += (_, _) =>
        {
            _dashboard?.Dispose();
            _dashboard = null;
            Win32.TrimWorkingSet(compact: true);
        };
        _dashboard.Show();
        _dashboard.Activate();
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            using var stream = typeof(Program).Assembly.GetManifestResourceStream("WonderWidgets.Host.app.ico");
            if (stream != null) return new Icon(stream);
        }
        catch { }
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
            {
                var extracted = Icon.ExtractAssociatedIcon(exe);
                if (extracted != null) return extracted;
            }
        }
        catch { }
        return CreateFallbackIcon();
    }

    private static Icon CreateFallbackIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = WonderTheme.RoundRect(new RectangleF(2, 2, 28, 28), 8);
        using var bg = new LinearGradientBrush(new Rectangle(2, 2, 28, 28), WonderTheme.Brand600, WonderTheme.Brand300, -45f);
        g.FillPath(bg, path);
        using var bar = new SolidBrush(WonderTheme.BgWindow);
        g.FillRectangle(bar, 9, 15, 3, 9);
        g.FillRectangle(bar, 14, 9, 4, 15);
        g.FillRectangle(bar, 20, 13, 3, 11);
        return Icon.FromHandle(bmp.GetHicon());
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) _sessionLocked = true;
        else if (e.Reason == SessionSwitchReason.SessionUnlock) _sessionLocked = false;
        else return;
        SyncPowerSuspendState();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) _systemSuspended = true;
        else if (e.Mode == PowerModes.Resume) _systemSuspended = false;
        else return;
        SyncPowerSuspendState();
    }

    private void SyncPowerSuspendState()
    {
        bool shouldSuspend = _sessionLocked || _systemSuspended || _displayOff;
        void Apply()
        {
            if (shouldSuspend)
            {
                var toSuspend = _manager.GetInstalledAddons()
                    .Where(a => !a.Id.Equals("wonder-streamdeck", StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.Id)
                    .ToList();
                _manager.SetTemporarySuspend("host-power-state", toSuspend);
            }
            else
            {
                _manager.SetTemporarySuspend("host-power-state", null);
            }
        }

        if (_uiInvoker.IsDisposed || !_uiInvoker.IsHandleCreated) return;
        try
        {
            if (_uiInvoker.InvokeRequired)
                _uiInvoker.BeginInvoke(Apply);
            else
                Apply();
        }
        catch { }
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Win32.UnregisterHotKey(_hotkeyWnd.Handle, HotkeyId);
        _hotkeyWnd.DisposePowerNotification();
        _hotkeyWnd.DestroyHandle();
        _startupTrimTimer.Stop();
        _startupTrimTimer.Dispose();
        _periodicTrimTimer.Stop();
        _periodicTrimTimer.Dispose();
        _uiInvoker.Dispose();
        _dashboard?.Close();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _traySmallIcon.Dispose();
        _appIcon.Dispose();
        _manager.Dispose();
        base.ExitThreadCore();
    }

    private sealed class HotkeyMessageWindow : NativeWindow
    {
        private const int WM_POWERBROADCAST = 0x0218;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;
        private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;
        private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

        [StructLayout(LayoutKind.Sequential)]
        private struct POWERBROADCAST_SETTING
        {
            public Guid PowerSetting;
            public uint DataLength;
            public byte Data;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid PowerSettingGuid, uint Flags);

        [DllImport("user32.dll")]
        private static extern bool UnregisterPowerSettingNotification(IntPtr Handle);

        private readonly Action _onHotkey;
        private readonly Action _onTaskbarCreated;
        private readonly Action<bool> _onDisplayOffChanged;
        private readonly uint _wmTaskbarCreated;
        private IntPtr _powerNotifyHandle;

        public HotkeyMessageWindow(Action onHotkey, Action onTaskbarCreated, Action<bool> onDisplayOffChanged)
        {
            _onHotkey = onHotkey;
            _onTaskbarCreated = onTaskbarCreated;
            _onDisplayOffChanged = onDisplayOffChanged;
            _wmTaskbarCreated = RegisterWindowMessage("TaskbarCreated");
            CreateHandle(new CreateParams());
            Guid guid = GUID_CONSOLE_DISPLAY_STATE;
            _powerNotifyHandle = RegisterPowerSettingNotification(Handle, ref guid, DEVICE_NOTIFY_WINDOW_HANDLE);
        }

        public void DisposePowerNotification()
        {
            if (_powerNotifyHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_powerNotifyHandle);
                _powerNotifyHandle = IntPtr.Zero;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
            {
                _onHotkey();
                return;
            }
            if (_wmTaskbarCreated != 0 && (uint)m.Msg == _wmTaskbarCreated)
            {
                _onTaskbarCreated();
                return;
            }
            if (m.Msg == WM_POWERBROADCAST && m.WParam.ToInt32() == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
            {
                var setting = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(m.LParam);
                if (setting.PowerSetting == GUID_CONSOLE_DISPLAY_STATE && setting.DataLength >= 1)
                {
                    _onDisplayOffChanged(setting.Data == 0);
                }
            }
            base.WndProc(ref m);
        }
    }
}

internal sealed class PrecisionMatteMenuRenderer : ToolStripProfessionalRenderer
{
    public PrecisionMatteMenuRenderer() : base(new PrecisionMatteColorTable()) { }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var br = new SolidBrush(WonderTheme.Surface1);
        e.Graphics.FillRectangle(br, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(WonderTheme.BorderHoverOpaque, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var r = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
        using var br = new SolidBrush(e.Item.Selected ? WonderTheme.Surface2 : WonderTheme.Surface1);
        e.Graphics.FillRectangle(br, r);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Selected ? WonderTheme.TextPrimary : WonderTheme.TextSecondary;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(WonderTheme.BorderDefaultOpaque, 1f);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    private sealed class PrecisionMatteColorTable : ProfessionalColorTable
    {
        public override Color MenuBorder => WonderTheme.BorderHoverOpaque;
        public override Color MenuItemBorder => WonderTheme.BorderDefaultOpaque;
        public override Color MenuItemSelected => WonderTheme.Surface2;
        public override Color ToolStripDropDownBackground => WonderTheme.Surface1;
        public override Color ImageMarginGradientBegin => WonderTheme.Surface1;
        public override Color ImageMarginGradientMiddle => WonderTheme.Surface1;
        public override Color ImageMarginGradientEnd => WonderTheme.Surface1;
    }
}
