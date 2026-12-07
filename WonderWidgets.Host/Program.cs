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
    private DashboardForm? _dashboard;

    public HostApplicationContext()
    {
        _manager = new AddonManager(OpenDashboard);
        _hotkeyWnd = new HotkeyMessageWindow(() => ToggleDashboard(), () => EnsureTrayIconVisible());
        Win32.RegisterHotKey(_hotkeyWnd.Handle, HotkeyId, Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_NOREPEAT, (uint)Keys.M);

        _appIcon = LoadAppIcon();
        _traySmallIcon = new Icon(_appIcon, 32, 32);

        _trayIcon = new NotifyIcon
        {
            Icon = _traySmallIcon,
            Text = "Wonder Widgets",
            Visible = true
        };

        var trayMenu = new ContextMenuStrip();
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
            Win32.TrimWorkingSet();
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

    protected override void ExitThreadCore()
    {
        Win32.UnregisterHotKey(_hotkeyWnd.Handle, HotkeyId);
        _hotkeyWnd.DestroyHandle();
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
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        private readonly Action _onHotkey;
        private readonly Action _onTaskbarCreated;
        private readonly uint _wmTaskbarCreated;

        public HotkeyMessageWindow(Action onHotkey, Action onTaskbarCreated)
        {
            _onHotkey = onHotkey;
            _onTaskbarCreated = onTaskbarCreated;
            _wmTaskbarCreated = RegisterWindowMessage("TaskbarCreated");
            CreateHandle(new CreateParams());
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
            base.WndProc(ref m);
        }
    }
}
