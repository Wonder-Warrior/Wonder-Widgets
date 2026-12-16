using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WonderStreamDeckAddon;

/// <summary>
/// Win32 smart window toggling:
/// - Active window -> shows "Closed", sends WM_SYSCOMMAND/SC_CLOSE, waits until closed, then restores previous visible window.
/// - Inactive/minimized window -> restores &amp; brings to foreground, shows "Focused".
/// - Not running -> shows "Opening...", launches target, waits until window appears, focuses it.
/// - Chrome main window and Chrome PWAs (e.g. Gemini) are strictly isolated from each other.
/// </summary>
internal sealed class WindowToggler : IDisposable
{
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nint SC_CLOSE = 0xF060;
    private const int SW_MAXIMIZE = 3;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const int DWMWA_CLOAKED = 14;
    private const uint ASFW_ANY = 0xFFFFFFFF;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    private readonly Action<string, string, int, FlyoutOverride?> _showFlyout; // (label, iconKey, durationMs, override)
    private readonly Action<int> _scheduleFadeOut;
    private readonly Func<IntPtr> _getFlyoutHwnd;

    private System.Windows.Forms.Timer? _waitTimer;
    private System.Windows.Forms.Timer? _focusRetryTimer;
    private long _waitStartTick;
    private int _waitTimeoutMs;
    private int _waitPostDelayMs;
    private Func<bool>? _waitCond;
    private Action? _waitOnDone;

    public WindowToggler(Action<string, string, int, FlyoutOverride?> showFlyout, Action<int> scheduleFadeOut, Func<IntPtr> getFlyoutHwnd)
    {
        _showFlyout = showFlyout;
        _scheduleFadeOut = scheduleFadeOut;
        _getFlyoutHwnd = getFlyoutHwnd;
    }

    public void ToggleApp(string exeName, string launchTarget, string displayName, string iconKey, bool minimizeOnActive = false, FlyoutOverride? ov = null)
    {
        string label = string.IsNullOrWhiteSpace(displayName) ? exeName : displayName;
        HandleToggle(() => FindAppWindow(exeName), launchTarget, label, iconKey, minimizeOnActive, ov);
    }

    public void ToggleChrome(string launchTarget, string displayName, string iconKey, bool minimizeOnActive = false, FlyoutOverride? ov = null)
    {
        HandleToggle(FindMainChromeWindow, launchTarget, string.IsNullOrWhiteSpace(displayName) ? "Chrome" : displayName, iconKey, minimizeOnActive, ov);
    }

    public void ToggleExplorer(string launchTarget, string displayName, string iconKey, bool minimizeOnActive = false, FlyoutOverride? ov = null)
    {
        HandleToggle(FindExplorerWindow, string.IsNullOrWhiteSpace(launchTarget) ? "explorer.exe" : launchTarget,
            string.IsNullOrWhiteSpace(displayName) ? "Explorer" : displayName, iconKey, minimizeOnActive, ov);
    }

    public void TogglePwa(string titleMatch, string launchTarget, string displayName, string iconKey, bool minimizeOnActive = true, FlyoutOverride? ov = null)
    {
        string match = string.IsNullOrWhiteSpace(titleMatch) ? displayName : titleMatch;
        string label = string.IsNullOrWhiteSpace(displayName) ? match : displayName;
        HandleToggle(() => FindChromePwaWindow(match), launchTarget, label, iconKey, minimizeOnActive, ov);
    }

    private void HandleToggle(Func<IntPtr> findFn, string launchTarget, string displayName, string iconKey, bool minimizeOnActive, FlyoutOverride? ov)
    {
        CancelWait();
        IntPtr hwnd = findFn();
        if (hwnd != IntPtr.Zero)
        {
            if (GetForegroundWindow() == hwnd)
            {
                IntPtr prevHwnd = FindNextVisibleWindow(hwnd);
                if (minimizeOnActive)
                {
                    ShowWindow(hwnd, SW_MINIMIZE);
                    _showFlyout($"{displayName} • Minimized", iconKey, 900, ov);
                    if (prevHwnd != IntPtr.Zero && IsWindow(prevHwnd) && IsWindowVisible(prevHwnd))
                        ActivateWindow(prevHwnd);
                }
                else
                {
                    _showFlyout($"{displayName} • Closed", iconKey, 0, ov);
                    PostMessage(hwnd, WM_SYSCOMMAND, SC_CLOSE, IntPtr.Zero);
                    StartWait(
                        cond: () => !IsWindow(hwnd) || !IsWindowVisible(hwnd),
                        postDelayMs: 2000,
                        timeoutMs: 15000,
                        onDone: () =>
                        {
                            if (prevHwnd != IntPtr.Zero && IsWindow(prevHwnd) && IsWindowVisible(prevHwnd))
                                ActivateWindow(prevHwnd);
                        });
                }
            }
            else
            {
                ActivateWindow(hwnd);
                ScheduleFocusVerify(hwnd);
                _showFlyout($"{displayName} • Focused", iconKey, 1000, ov);
            }
        }
        else
        {
            _showFlyout($"{displayName} • Opening...", iconKey, 0, ov);
            LaunchTarget(launchTarget);
            StartWait(
                cond: () =>
                {
                    IntPtr newHwnd = findFn();
                    if (newHwnd != IntPtr.Zero)
                    {
                        ActivateWindow(newHwnd);
                        ScheduleFocusVerify(newHwnd);
                        return true;
                    }
                    return false;
                },
                postDelayMs: 400,
                timeoutMs: 15000,
                onDone: null);
        }
    }

    private void StartWait(Func<bool> cond, int postDelayMs, int timeoutMs, Action? onDone)
    {
        CancelWait();
        _waitCond = cond;
        _waitPostDelayMs = postDelayMs;
        _waitTimeoutMs = timeoutMs;
        _waitOnDone = onDone;
        _waitStartTick = Environment.TickCount64;

        _waitTimer = new System.Windows.Forms.Timer { Interval = 100 };
        _waitTimer.Tick += OnWaitTick;
        _waitTimer.Start();
    }

    private void OnWaitTick(object? sender, EventArgs e)
    {
        if (_waitCond == null) { CancelWait(); return; }
        bool done = false;
        try { done = _waitCond() || (Environment.TickCount64 - _waitStartTick >= _waitTimeoutMs); }
        catch { done = true; }

        if (done)
        {
            var cb = _waitOnDone;
            int delay = _waitPostDelayMs;
            CancelWait();
            try { cb?.Invoke(); } catch { }
            _scheduleFadeOut(delay);
        }
    }

    public void CancelWait()
    {
        if (_waitTimer != null)
        {
            _waitTimer.Stop();
            _waitTimer.Tick -= OnWaitTick;
            _waitTimer.Dispose();
            _waitTimer = null;
        }
        _waitCond = null;
        _waitOnDone = null;
    }

    public static void LaunchTarget(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        string raw = Environment.ExpandEnvironmentVariables(target.Trim());

        // Support integer taskbar pin slots 1..9 via Win+1..Win+9
        if (raw.Length == 1 && raw[0] is >= '1' and <= '9')
        {
            byte digitVk = (byte)raw[0];
            keybd_event(0x5B, 0, 0, GlobalKeyHook.MagicExtraInfo); // LWin down
            keybd_event(digitVk, 0, 0, GlobalKeyHook.MagicExtraInfo);
            keybd_event(digitVk, 0, 0x0002, GlobalKeyHook.MagicExtraInfo);
            keybd_event(0x5B, 0, 0x0002, GlobalKeyHook.MagicExtraInfo); // LWin up
            return;
        }

        // Support shell:AppsFolder\... and other shell: URIs reliably via explorer.exe
        // (.NET Process.Start with UseShellExecute=true throws Win32Exception on shell:AppsFolder\...)
        if (raw.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", raw) { UseShellExecute = false });
            }
            catch { }
            return;
        }

        string file = raw;
        string args = "";

        // Support quoted executable with arguments: "C:\Path\app.exe" --flag value
        if (raw.StartsWith('"'))
        {
            int endQ = raw.IndexOf('"', 1);
            if (endQ > 1)
            {
                file = raw[1..endQ];
                args = raw[(endQ + 1)..].Trim();
            }
        }

        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Maximized };
            if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
            Process.Start(psi);
        }
        catch { }
    }

    private void ScheduleFocusVerify(IntPtr targetHwnd)
    {
        CancelFocusVerify();
        if (targetHwnd == IntPtr.Zero || GetForegroundWindow() == targetHwnd) return;

        // Exclusive Direct3D/Vulkan fullscreen games can take 60-150 ms to finish yielding
        // desktop composition; verify once after transition and re-assert focus if needed.
        var t = new System.Windows.Forms.Timer { Interval = 130 };
        t.Tick += (_, _) =>
        {
            CancelFocusVerify();
            if (IsWindow(targetHwnd) && GetForegroundWindow() != targetHwnd)
            {
                AllowSetForegroundWindow(ASFW_ANY);
                SwitchToThisWindow(targetHwnd, true);
                BringWindowToTop(targetHwnd);
                SetForegroundWindow(targetHwnd);
            }
        };
        _focusRetryTimer = t;
        t.Start();
    }

    private void CancelFocusVerify()
    {
        if (_focusRetryTimer != null)
        {
            _focusRetryTimer.Stop();
            _focusRetryTimer.Dispose();
            _focusRetryTimer = null;
        }
    }

    public static void ActivateWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        try
        {
            IntPtr prevFg = GetForegroundWindow();
            bool prevTopmost = prevFg != IntPtr.Zero && prevFg != hwnd &&
                (GetWindowLongPtr(prevFg, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0;

            if (IsIconic(hwnd) || !IsZoomed(hwnd))
            {
                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(hwnd, ref wp))
                {
                    wp.flags |= 0x0002; // WPF_RESTORETOMAXIMIZED
                    wp.showCmd = SW_MAXIMIZE;
                    SetWindowPlacement(hwnd, ref wp);
                }
                ShowWindow(hwnd, SW_MAXIMIZE);
            }

            AllowSetForegroundWindow(ASFW_ANY);

            // Fast path: direct activation when not foreground-locked or behind a topmost game
            if (!prevTopmost)
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                if (GetForegroundWindow() == hwnd) return;
            }

            // Kernel Alt+Tab switch path: yields exclusive D3D/Vulkan fullscreen games and works across UIPI
            SwitchToThisWindow(hwnd, true);
            if (GetForegroundWindow() == hwnd && !prevTopmost) return;

            IntPtr fg = GetForegroundWindow();
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            uint targetThread = GetWindowThreadProcessId(hwnd, out _);
            uint curThread = GetCurrentThreadId();

            bool attFg = false, attTarget = false;
            if (fgThread != 0 && fgThread != curThread)
                attFg = AttachThreadInput(curThread, fgThread, true);
            if (targetThread != 0 && targetThread != curThread && targetThread != fgThread)
                attTarget = AttachThreadInput(curThread, targetThread, true);

            try
            {
                // If a borderless fullscreen game holds WS_EX_TOPMOST, lower it and bump target Z-order
                if (prevTopmost && prevFg != IntPtr.Zero && IsWindow(prevFg))
                    SetWindowPos(prevFg, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);

                // Last-resort foreground-lock bypass: hold LAlt around SetForegroundWindow so Windows grants focus
                if (GetForegroundWindow() != hwnd)
                {
                    keybd_event(0x12, 0x38, 0, GlobalKeyHook.MagicExtraInfo);
                    try
                    {
                        BringWindowToTop(hwnd);
                        SetForegroundWindow(hwnd);
                        if (GetForegroundWindow() != hwnd)
                            SwitchToThisWindow(hwnd, true);
                    }
                    finally
                    {
                        keybd_event(0x12, 0x38, 0x0002, GlobalKeyHook.MagicExtraInfo);
                    }
                }
            }
            finally
            {
                if (attTarget) AttachThreadInput(curThread, targetThread, false);
                if (attFg) AttachThreadInput(curThread, fgThread, false);
            }
        }
        catch { }
    }

    private static bool IsMainChromeTitle(string title) =>
        title.Equals("Google Chrome", StringComparison.Ordinal) ||
        title.EndsWith(" - Google Chrome", StringComparison.Ordinal);

    private static IntPtr FindMainChromeWindow()
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsIconic(hwnd) && IsCloaked(hwnd)) return true;
            if (!GetClassNameStr(hwnd).Equals("Chrome_WidgetWin_1", StringComparison.Ordinal)) return true;
            if (!GetProcessNameStr(hwnd).Equals("chrome", StringComparison.OrdinalIgnoreCase)) return true;
            if (IsMainChromeTitle(GetWindowTitleStr(hwnd)))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static IntPtr FindChromePwaWindow(string titleMatch)
    {
        if (string.IsNullOrWhiteSpace(titleMatch)) return IntPtr.Zero;
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsIconic(hwnd) && IsCloaked(hwnd)) return true;
            if (!GetClassNameStr(hwnd).Equals("Chrome_WidgetWin_1", StringComparison.Ordinal)) return true;
            if (!GetProcessNameStr(hwnd).Equals("chrome", StringComparison.OrdinalIgnoreCase)) return true;
            string title = GetWindowTitleStr(hwnd);
            if (!string.IsNullOrEmpty(title) &&
                title.Contains(titleMatch, StringComparison.OrdinalIgnoreCase) &&
                !IsMainChromeTitle(title))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static IntPtr FindExplorerWindow()
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsIconic(hwnd) && IsCloaked(hwnd)) return true;
            if (GetClassNameStr(hwnd).Equals("CabinetWClass", StringComparison.Ordinal))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static IntPtr FindAppWindow(string exeName)
    {
        string targetProc = Path.GetFileNameWithoutExtension(exeName.Trim());
        if (string.IsNullOrWhiteSpace(targetProc)) return IntPtr.Zero;

        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsIconic(hwnd) && IsCloaked(hwnd)) return true;
            if (GetProcessNameStr(hwnd).Equals(targetProc, StringComparison.OrdinalIgnoreCase))
            {
                // Minimized windows have a tiny (-32000,-32000) rect; always accept them.
                if (IsIconic(hwnd) || (GetWindowRect(hwnd, out var rc) && (rc.Right - rc.Left) >= 120 && (rc.Bottom - rc.Top) >= 80))
                {
                    found = hwnd;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);

        // Fallback: if the user pointed "Toggle App" at a Chrome PWA name (e.g. "Gemini"), match Chrome PWA by title
        if (found == IntPtr.Zero && !exeName.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            found = FindChromePwaWindow(targetProc);

        return found;
    }

    private IntPtr FindNextVisibleWindow(IntPtr excludeHwnd)
    {
        IntPtr flyoutHwnd = _getFlyoutHwnd();
        IntPtr found = IntPtr.Zero;

        EnumWindows((hwnd, _) =>
        {
            if (hwnd == excludeHwnd || hwnd == flyoutHwnd) return true;
            if (!IsEligibleTopWindow(hwnd)) return true;
            if (IsIconic(hwnd)) return true;

            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return true;

            string cls = GetClassNameStr(hwnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

            string proc = GetProcessNameStr(hwnd);
            if (proc.Equals("seelen-ui", StringComparison.OrdinalIgnoreCase)) return true;

            string title = GetWindowTitleStr(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;
            if (proc.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase) && title.StartsWith("Wonder Widgets - ", StringComparison.Ordinal))
                return true;

            found = hwnd;
            return false;
        }, IntPtr.Zero);

        return found;
    }

    private static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    private static bool IsEligibleTopWindow(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd)) return false;
        if (IsCloaked(hwnd)) return false;
        return true;
    }

    private static string GetWindowTitleStr(IntPtr hwnd)
    {
        int len = GetWindowTextLengthW(hwnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetClassNameStr(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetProcessNameStr(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return "";
        IntPtr hProc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (hProc != IntPtr.Zero)
        {
            try
            {
                var buf = new char[260];
                uint len = (uint)buf.Length;
                if (QueryFullProcessImageName(hProc, 0, buf, ref len) && len > 0)
                    return Path.GetFileNameWithoutExtension(new string(buf, 0, (int)len));
            }
            catch { }
            finally { CloseHandle(hProc); }
        }
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch { return ""; }
    }

    public void Dispose()
    {
        CancelWait();
        CancelFocusVerify();
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, [In] ref WINDOWPLACEMENT lpwndpl);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint dwProcessId);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint Msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
}
