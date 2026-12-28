using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace WonderWidgets.SDK;

/// <summary>
/// Process-wide, owner-ref-counted Windows taskbar hider.
/// Combines ABM_SETSTATE (ABS_AUTOHIDE) + full-screen SPI_SETWORKAREA + an Explorer-scoped
/// SetWinEventHook (EVENT_OBJECT_SHOW &amp; EVENT_OBJECT_LOCATIONCHANGE) + a lightweight guardrail timer
/// so Explorer can never pop the taskbar back up when the cursor touches the screen edge, while
/// maximized windows fill 100% of every monitor. Cleanly restores the taskbar on disable or app exit.
/// </summary>
public static class TaskbarController
{
    private static readonly object _lock = new();
    private static readonly HashSet<string> _owners = new(StringComparer.OrdinalIgnoreCase);
    private static bool _hidden;
    private static int _originalState = -1;
    private static int _shellSyncBusy;
    private static volatile bool _shellSyncPending;
    private static volatile bool _shellSyncTargetHide;

    /// <summary>
    /// Set true by Host during transient power suspend (sleep/hibernate/lock) so stopping addons
    /// does not flash the Windows taskbar or deadlock on cross-process Explorer IPC during hibernate.
    /// </summary>
    public static volatile bool SuppressRestoreDuringSuspend;

    private static IntPtr _primaryTray;
    private static uint _explorerPid;
    private static IntPtr _hookShow;
    private static IntPtr _hookLoc;
    private static WinEventDelegate? _hookDelegate;
    private static System.Windows.Forms.Timer? _guardTimer;

    static TaskbarController()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            SuppressRestoreDuringSuspend = false;
            lock (_lock)
            {
                if (!_hidden) return;
                try { Apply(false, synchronousShellIpc: true); } catch { }
                _hidden = false;
                _owners.Clear();
            }
        };
    }

    public static bool IsHidden
    {
        get { lock (_lock) return _hidden; }
    }

    public static void SetHidden(string owner, bool hide)
    {
        lock (_lock)
        {
            if (!hide && SuppressRestoreDuringSuspend)
            {
                // Transient sleep/hibernate/lock: keep the taskbar hidden without blocking Explorer IPC
                return;
            }
            if (hide) _owners.Add(owner); else _owners.Remove(owner);
            bool want = _owners.Count > 0;
            if (want == _hidden)
            {
                // Re-enforce non-blockingly if already hidden
                if (want)
                {
                    try { HideAllTrayWindowsAsync(); QueueShellSync(hide: true); } catch { }
                }
                return;
            }
            _hidden = want;
            try { Apply(want, synchronousShellIpc: false); } catch { }
        }
    }

    private static IntPtr FindExplorerShellTray()
    {
        uint selfPid = (uint)Environment.ProcessId;
        IntPtr cur = IntPtr.Zero;
        while ((cur = FindWindowEx(IntPtr.Zero, cur, "Shell_TrayWnd", null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(cur, out uint pid);
            if (pid != 0 && pid != selfPid) return cur;
        }
        return IntPtr.Zero;
    }

    private static void Apply(bool hide, bool synchronousShellIpc)
    {
        IntPtr tray = FindExplorerShellTray();
        _primaryTray = tray;

        if (hide)
        {
            HideAllTrayWindowsAsync();
            InstallExplorerHooks(tray);
            StartGuardTimer();
            if (synchronousShellIpc) ApplyShellAppBarAndWorkArea(hide: true);
            else QueueShellSync(hide: true);
        }
        else
        {
            StopGuardTimer();
            UninstallExplorerHooks();
            ShowAllTrayWindowsAsync();
            if (synchronousShellIpc) ApplyShellAppBarAndWorkArea(hide: false);
            else QueueShellSync(hide: false);
        }
    }

    private static void QueueShellSync(bool hide)
    {
        _shellSyncTargetHide = hide;
        _shellSyncPending = true;
        if (Interlocked.CompareExchange(ref _shellSyncBusy, 1, 0) != 0) return;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                while (_shellSyncPending)
                {
                    _shellSyncPending = false;
                    bool target = _shellSyncTargetHide;
                    ApplyShellAppBarAndWorkArea(target);
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _shellSyncBusy, 0);
                if (_shellSyncPending) QueueShellSync(_shellSyncTargetHide);
            }
        });
    }

    private static void ApplyShellAppBarAndWorkArea(bool hide)
    {
        try
        {
            IntPtr tray = FindExplorerShellTray();
            if (hide)
            {
                if (tray != IntPtr.Zero)
                {
                    var abd = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
                    if (_originalState < 0)
                        _originalState = (int)SHAppBarMessage(ABM_GETSTATE, ref abd);
                    abd.lParam = (IntPtr)ABS_AUTOHIDE;
                    SHAppBarMessage(ABM_SETSTATE, ref abd);
                }
                HideAllTrayWindowsAsync();
                EnsureFullWorkAreas();
            }
            else
            {
                ShowAllTrayWindowsAsync();
                if (tray != IntPtr.Zero)
                {
                    var abd = new APPBARDATA
                    {
                        cbSize = (uint)Marshal.SizeOf<APPBARDATA>(),
                        hWnd = tray,
                        lParam = (IntPtr)(_originalState < 0 ? ABS_ALWAYSONTOP : _originalState)
                    };
                    _originalState = -1;
                    SHAppBarMessage(ABM_SETSTATE, ref abd);
                }
                var rc = new RECT();
                SystemParametersInfo(SPI_SETWORKAREA, 0, ref rc, SPIF_SENDCHANGE);
            }
        }
        catch { }
    }

    private static void HideAllTrayWindowsAsync()
    {
        IntPtr tray = FindExplorerShellTray();
        _primaryTray = tray;
        if (tray != IntPtr.Zero)
            SuppressTrayWindow(tray);

        IntPtr sec = IntPtr.Zero;
        while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            SuppressTrayWindow(sec);
    }

    private static void ShowAllTrayWindowsAsync()
    {
        IntPtr tray = FindExplorerShellTray();
        if (tray != IntPtr.Zero)
        {
            EnableWindow(tray, true);
            ShowWindowAsync(tray, SW_SHOW);
        }

        IntPtr sec = IntPtr.Zero;
        while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            EnableWindow(sec, true);
            ShowWindowAsync(sec, SW_SHOW);
        }
    }

    private static void SuppressTrayWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        EnableWindow(hwnd, false);
        ShowWindowAsync(hwnd, SW_HIDE);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_HIDEWINDOW | SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_ASYNCWINDOWPOS);
    }

    private static void EnsureFullWorkAreas()
    {
        foreach (var scr in Screen.AllScreens)
        {
            if (scr.WorkingArea == scr.Bounds) continue;
            var b = scr.Bounds;
            var rc = new RECT { Left = b.Left, Top = b.Top, Right = b.Right, Bottom = b.Bottom };
            SystemParametersInfo(SPI_SETWORKAREA, 0, ref rc, SPIF_SENDCHANGE);
        }
    }

    private static void InstallExplorerHooks(IntPtr tray)
    {
        UninstallExplorerHooks();
        if (tray == IntPtr.Zero) return;
        GetWindowThreadProcessId(tray, out uint pid);
        if (pid == 0) return;

        _explorerPid = pid;
        _hookDelegate ??= OnWinEvent;
        _hookShow = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _hookDelegate,
            pid, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _hookLoc = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _hookDelegate,
            pid, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    }

    private static void UninstallExplorerHooks()
    {
        if (_hookShow != IntPtr.Zero) { UnhookWinEvent(_hookShow); _hookShow = IntPtr.Zero; }
        if (_hookLoc != IntPtr.Zero) { UnhookWinEvent(_hookLoc); _hookLoc = IntPtr.Zero; }
        _explorerPid = 0;
    }

    private static void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (!_hidden || idObject != OBJID_WINDOW || hwnd == IntPtr.Zero) return;
        if (hwnd == _primaryTray || IsTrayClass(hwnd))
            SuppressTrayWindow(hwnd);
    }

    private static bool IsTrayClass(IntPtr hwnd)
    {
        var sb = new StringBuilder(32);
        if (GetClassNameW(hwnd, sb, sb.Capacity) <= 0) return false;
        string cls = sb.ToString();
        return cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
               cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase);
    }

    private static void StartGuardTimer()
    {
        if (_guardTimer != null) return;
        _guardTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _guardTimer.Tick += (_, _) =>
        {
            if (!_hidden || SuppressRestoreDuringSuspend) return;
            try
            {
                IntPtr tray = FindExplorerShellTray();
                bool needShellSync = false;
                if (tray != IntPtr.Zero)
                {
                    GetWindowThreadProcessId(tray, out uint pid);
                    if (tray != _primaryTray || pid != _explorerPid)
                    {
                        _primaryTray = tray;
                        InstallExplorerHooks(tray);
                        needShellSync = true;
                    }
                    if (IsWindowVisible(tray))
                        SuppressTrayWindow(tray);
                }

                IntPtr sec = IntPtr.Zero;
                while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                {
                    if (IsWindowVisible(sec))
                        SuppressTrayWindow(sec);
                }

                foreach (var scr in Screen.AllScreens)
                {
                    if (scr.WorkingArea != scr.Bounds) { needShellSync = true; break; }
                }
                if (needShellSync) QueueShellSync(hide: true);
            }
            catch { }
        };
        _guardTimer.Start();
    }

    private static void StopGuardTimer()
    {
        if (_guardTimer == null) return;
        try { _guardTimer.Stop(); _guardTimer.Dispose(); } catch { }
        _guardTimer = null;
    }

    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    private const uint ABM_GETSTATE = 0x4;
    private const uint ABM_SETSTATE = 0xA;
    private const int ABS_AUTOHIDE = 0x1;
    private const int ABS_ALWAYSONTOP = 0x2;
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const uint SPI_SETWORKAREA = 0x002F;
    private const uint SPIF_SENDCHANGE = 0x2;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const uint SWP_ASYNCWINDOWPOS = 0x4000;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")] private static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfo(uint action, uint param, ref RECT rc, uint winIni);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
}
