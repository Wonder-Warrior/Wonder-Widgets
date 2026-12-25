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
    private readonly System.Windows.Forms.Timer _powerDebounceTimer;
    private DashboardForm? _dashboard;
    private volatile bool _sessionLocked;
    private volatile bool _systemSuspended;
    private volatile bool _displayOff;

    public HostApplicationContext()
    {
        _uiInvoker = new Control();
        _ = _uiInvoker.Handle; // Force handle creation on the UI thread for safe cross-thread marshaling
        _manager = new AddonManager(OpenDashboard);
        _powerDebounceTimer = new System.Windows.Forms.Timer { Interval = 200 };
        _powerDebounceTimer.Tick += (_, _) =>
        {
            _powerDebounceTimer.Stop();
            ApplyPowerSuspendStateNow();
        };
        _hotkeyWnd = new HotkeyMessageWindow(
            () => ToggleDashboard(),
            () => EnsureTrayIconVisible(),
            isDisplayOff =>
            {
                _displayOff = isDisplayOff;
                SchedulePowerSuspendSync();
            },
            isSuspended =>
            {
                _systemSuspended = isSuspended;
                if (!isSuspended) _displayOff = false; // Wake from hibernate/sleep clears stale display-off flag
                SchedulePowerSuspendSync();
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

        // Single-click opens/focuses Dashboard; right-click opens Precision Matte menu; double-click exits
        _trayIcon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                WonderContextMenu.ShowMenu(
                [
                    new("Wonder Widgets", IsHeader: true),
                    new("", IsSeparator: true),
                    new("Open Dashboard", () => OpenDashboard(null), Shortcut: "Ctrl+Alt+M"),
                    new("", IsSeparator: true),
                    new("Exit Wonder Widgets", ExitThread, IsDanger: true)
                ], Cursor.Position);
            }
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ToggleDashboard();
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
        _startupTrimTimer = new System.Windows.Forms.Timer { Interval = 9000 };
        _startupTrimTimer.Tick += (_, _) =>
        {
            _startupTrimTimer.Stop();
            GC.Collect(2, GCCollectionMode.Optimized, false);
            Win32.TrimWorkingSet(compact: true);
        };
        _startupTrimTimer.Start();

        // Gentle periodic working-set trim (every 45s when closed & above 90MB, zero work when already lean)
        _periodicTrimTimer = new System.Windows.Forms.Timer { Interval = 45 * 1000 };
        _periodicTrimTimer.Tick += (_, _) =>
        {
            if (_dashboard == null || _dashboard.IsDisposed)
            {
                using var p = Process.GetCurrentProcess();
                if (p.WorkingSet64 > 90L * 1024 * 1024)
                    Win32.TrimWorkingSet(compact: true);
            }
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
            Win32.SetWindowPos(_dashboard.Handle, Win32.HWND_TOP, 0, 0, 0, 0, 0x0001 | 0x0002);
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
        else if (e.Reason == SessionSwitchReason.SessionUnlock) { _sessionLocked = false; _systemSuspended = false; _displayOff = false; }
        else return;
        SchedulePowerSuspendSync();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) _systemSuspended = true;
        else if (e.Mode == PowerModes.Resume) { _systemSuspended = false; _displayOff = false; }
        else return;
        SchedulePowerSuspendSync();
    }

    /// <summary>
    /// Always marshals power/session transitions asynchronously off WndProc(WM_POWERBROADCAST) and
    /// debounces hibernate/sleep wake by 1100ms so DWM, GPU driver, Explorer, and WinRT finish
    /// waking before addons resume (prevents "Not Responding" deadlocks after hibernate).
    /// </summary>
    private void SchedulePowerSuspendSync()
    {
        if (_uiInvoker.IsDisposed || !_uiInvoker.IsHandleCreated) return;
        try
        {
            _uiInvoker.BeginInvoke(() =>
            {
                if (_uiInvoker.IsDisposed) return;
                bool shouldSuspend = _sessionLocked || _systemSuspended || _displayOff;
                _powerDebounceTimer.Stop();
                // Suspend promptly (120ms); debounce wake (1100ms) so hibernate/GPU/Explorer reset settles cleanly
                _powerDebounceTimer.Interval = shouldSuspend ? 120 : 1100;
                _powerDebounceTimer.Start();
            });
        }
        catch { }
    }

    private void ApplyPowerSuspendStateNow()
    {
        bool shouldSuspend = _sessionLocked || _systemSuspended || _displayOff;

        if (shouldSuspend)
        {
            var toSuspend = _manager.GetInstalledAddons()
                .Where(a => !a.Id.Equals("wonder-streamdeck", StringComparison.OrdinalIgnoreCase))
                .Select(a => a.Id)
                .ToList();
            TaskbarController.SuppressRestoreDuringSuspend = true;
            _manager.SetTemporarySuspend("host-power-state", toSuspend);
        }
        else
        {
            TaskbarController.SuppressRestoreDuringSuspend = false;
            _manager.SetTemporarySuspend("host-power-state", null);
        }
    }

    protected override void ExitThreadCore()
    {
        TaskbarController.SuppressRestoreDuringSuspend = false;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Win32.UnregisterHotKey(_hotkeyWnd.Handle, HotkeyId);
        _hotkeyWnd.DisposePowerNotification();
        _hotkeyWnd.DestroyHandle();
        _powerDebounceTimer.Stop();
        _powerDebounceTimer.Dispose();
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
        private const int PBT_APMSUSPEND = 0x0004;
        private const int PBT_APMRESUMESUSPEND = 0x0007;
        private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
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
        private readonly Action<bool> _onSystemSuspendedChanged;
        private readonly uint _wmTaskbarCreated;
        private IntPtr _powerNotifyHandle;

        public HotkeyMessageWindow(Action onHotkey, Action onTaskbarCreated, Action<bool> onDisplayOffChanged, Action<bool> onSystemSuspendedChanged)
        {
            _onHotkey = onHotkey;
            _onTaskbarCreated = onTaskbarCreated;
            _onDisplayOffChanged = onDisplayOffChanged;
            _onSystemSuspendedChanged = onSystemSuspendedChanged;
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
            if (m.Msg == WM_POWERBROADCAST)
            {
                int wp = m.WParam.ToInt32();
                if (wp == PBT_APMSUSPEND)
                {
                    _onSystemSuspendedChanged(true);
                }
                else if (wp is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND)
                {
                    _onSystemSuspendedChanged(false);
                }
                else if (wp == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
                {
                    var setting = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(m.LParam);
                    if (setting.PowerSetting == GUID_CONSOLE_DISPLAY_STATE && setting.DataLength >= 1)
                        _onDisplayOffChanged(setting.Data == 0);
                }
            }
            base.WndProc(ref m);
        }
    }
}
