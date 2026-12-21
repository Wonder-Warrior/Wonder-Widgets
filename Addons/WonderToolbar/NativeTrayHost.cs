using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace WonderToolbarAddon;

internal sealed class LiveNativeTrayIcon
{
    public IntPtr Hwnd;
    public uint Uid;
    public uint CallbackMessage;
    public uint Version;
    public uint ProcessId;
    public string ProcessName = "";
    public string ExePath = "";
    public string Tooltip = "";
    public IntPtr HIcon;
    public bool Hidden;
}

/// <summary>
/// Native Windows Shell_TrayWnd WM_COPYDATA (SHELLTRAYDATA) listener — the exact protocol used
/// by Windows Explorer and Seelen UI to receive live Shell_NotifyIconW registrations (hWnd, uID,
/// uCallbackMessage, uVersion, hIcon, szTip), transparently forwarding every message to Explorer's
/// real Shell_TrayWnd while enabling 100% native left-click &amp; right-click tray dispatch.
/// </summary>
internal static class NativeTrayHost
{
    private const uint WM_COPYDATA = 0x004A;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint NIN_SELECT = 0x0400;

    private const uint SHELLTRAY_SIGNATURE = 0x34753423;
    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIM_SETVERSION = 4;

    private const uint NIF_MESSAGE = 0x0001;
    private const uint NIF_ICON = 0x0002;
    private const uint NIF_TIP = 0x0004;
    private const uint NIF_STATE = 0x0008;
    private const uint NIS_HIDDEN = 0x0001;

    private static readonly ConcurrentDictionary<(IntPtr Hwnd, uint Uid), LiveNativeTrayIcon> _icons = new();
    private static readonly object _lifecycleLock = new();
    private static Thread? _thread;
    private static IntPtr _hwnd;
    private static IntPtr _explorerTray;
    private static WndProcDelegate? _wndProc;
    private static volatile bool _running;

    public static void Start()
    {
        lock (_lifecycleLock)
        {
            if (_running) return;
            _running = true;
            _explorerTray = FindExplorerShellTray();
            _thread = new Thread(MessageLoop)
            {
                IsBackground = true,
                Name = "WonderToolbar.NativeTrayHost"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    public static void Stop()
    {
        lock (_lifecycleLock)
        {
            if (!_running) return;
            _running = false;
            IntPtr h = _hwnd;
            _hwnd = IntPtr.Zero;
            if (h != IntPtr.Zero)
                PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            try { _thread?.Join(400); } catch { }
            _thread = null;
            _icons.Clear();
        }
    }

    public static List<LiveNativeTrayIcon> GetLiveIcons()
    {
        var list = new List<LiveNativeTrayIcon>();
        foreach (var kv in _icons)
        {
            var ic = kv.Value;
            if (ic.Hwnd == IntPtr.Zero || !IsWindow(ic.Hwnd))
            {
                _icons.TryRemove(kv.Key, out _);
                continue;
            }
            if (ic.Hidden) continue;
            list.Add(ic);
        }
        return list;
    }

    public static bool TryFindByProcess(string procName, out LiveNativeTrayIcon? found)
    {
        found = null;
        if (string.IsNullOrWhiteSpace(procName)) return false;
        foreach (var kv in _icons)
        {
            var ic = kv.Value;
            if (ic.Hwnd == IntPtr.Zero || !IsWindow(ic.Hwnd))
            {
                _icons.TryRemove(kv.Key, out _);
                continue;
            }
            if (!ic.Hidden && ic.ProcessName.Equals(procName, StringComparison.OrdinalIgnoreCase))
            {
                found = ic;
                return true;
            }
        }
        return false;
    }

    public static bool SendClick(LiveNativeTrayIcon icon, bool rightClick, Point screenPt)
    {
        if (icon.Hwnd == IntPtr.Zero || !IsWindow(icon.Hwnd) || icon.CallbackMessage == 0)
            return false;

        AllowSetForegroundWindow(icon.ProcessId != 0 ? icon.ProcessId : 0xFFFFFFFF);

        if (icon.Version >= 4)
        {
            IntPtr wParam = (IntPtr)(((screenPt.Y & 0xFFFF) << 16) | (screenPt.X & 0xFFFF));
            IntPtr Pack(uint msg) => (IntPtr)(((icon.Uid & 0xFFFF) << 16) | (msg & 0xFFFF));
            if (rightClick)
            {
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, Pack(WM_RBUTTONDOWN));
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, Pack(WM_RBUTTONUP));
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, Pack(WM_CONTEXTMENU));
            }
            else
            {
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, Pack(WM_LBUTTONDOWN));
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, Pack(WM_LBUTTONUP));
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, Pack(NIN_SELECT));
            }
        }
        else
        {
            IntPtr wParam = (IntPtr)icon.Uid;
            if (rightClick)
            {
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, (IntPtr)WM_RBUTTONDOWN);
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, (IntPtr)WM_RBUTTONUP);
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, (IntPtr)WM_CONTEXTMENU);
            }
            else
            {
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, (IntPtr)WM_LBUTTONDOWN);
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, (IntPtr)WM_LBUTTONUP);
                PostMessage(icon.Hwnd, icon.CallbackMessage, wParam, (IntPtr)WM_LBUTTONDBLCLK);
            }
        }
        return true;
    }

    private static void MessageLoop()
    {
        try
        {
            _wndProc = WndProc;
            IntPtr hInst = GetModuleHandleW(null);
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = _wndProc,
                hInstance = hInst,
                lpszClassName = "Shell_TrayWnd"
            };
            RegisterClassExW(ref wc);

            _hwnd = CreateWindowExW(
                0x00000080 /* WS_EX_TOOLWINDOW */,
                "Shell_TrayWnd",
                "WonderWidgets_TrayProxy",
                0 /* WS_OVERLAPPED (hidden) */,
                0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

            if (_hwnd == IntPtr.Zero) return;

            // Broadcast TaskbarCreated asynchronously so all running tray apps re-register their exact callback info
            uint msgTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            if (msgTaskbarCreated != 0)
                PostMessage(new IntPtr(0xFFFF) /* HWND_BROADCAST */, msgTaskbarCreated, IntPtr.Zero, IntPtr.Zero);

            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch { }
        finally
        {
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
        }
    }

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_COPYDATA && lParam != IntPtr.Zero)
        {
            try
            {
                var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
                if (cds.dwData == (IntPtr)1 && cds.cbData >= 36 && cds.lpData != IntPtr.Zero)
                    HandleTrayNotify(cds.lpData, (int)cds.cbData);
            }
            catch { }

            // Transparently forward to Explorer's real Shell_TrayWnd so Windows stays 100% in sync!
            IntPtr exp = _explorerTray;
            if (exp == IntPtr.Zero || !IsWindow(exp))
                exp = _explorerTray = FindExplorerShellTray();
            if (exp != IntPtr.Zero && exp != hwnd)
            {
                SendMessageTimeoutW(exp, msg, wParam, lParam, 0x0002 /* SMTO_ABORTIFHUNG */, 250, out IntPtr res);
                return res;
            }
            return (IntPtr)1;
        }

        if (msg == WM_DESTROY)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static void HandleTrayNotify(IntPtr data, int len)
    {
        uint sig = (uint)Marshal.ReadInt32(data, 0);
        if (sig != SHELLTRAY_SIGNATURE) return;

        uint dwMessage = (uint)Marshal.ReadInt32(data, 4);
        IntPtr iconHwnd = (IntPtr)Marshal.ReadInt32(data, 12);
        uint uid = (uint)Marshal.ReadInt32(data, 16);
        uint flags = (uint)Marshal.ReadInt32(data, 20);
        uint cbMsg = (uint)Marshal.ReadInt32(data, 24);
        IntPtr hIcon = (IntPtr)Marshal.ReadInt32(data, 28);

        if (iconHwnd == IntPtr.Zero) return;
        var key = (iconHwnd, uid);

        if (dwMessage == NIM_DELETE)
        {
            _icons.TryRemove(key, out _);
            return;
        }

        var entry = _icons.GetOrAdd(key, _ =>
        {
            GetWindowThreadProcessId(iconHwnd, out uint pid);
            string exe = QueryProcessPath(pid);
            string proc = !string.IsNullOrEmpty(exe) ? Path.GetFileNameWithoutExtension(exe) : "";
            return new LiveNativeTrayIcon
            {
                Hwnd = iconHwnd,
                Uid = uid,
                ProcessId = pid,
                ExePath = exe,
                ProcessName = proc
            };
        });

        if (dwMessage == NIM_SETVERSION && len >= 812)
        {
            entry.Version = (uint)Marshal.ReadInt32(data, 808);
            return;
        }

        if (dwMessage is NIM_ADD or NIM_MODIFY)
        {
            if ((flags & NIF_MESSAGE) != 0 && cbMsg != 0)
                entry.CallbackMessage = cbMsg;
            if ((flags & NIF_ICON) != 0 && hIcon != IntPtr.Zero)
                entry.HIcon = hIcon;
            if ((flags & NIF_TIP) != 0 && len >= 288)
            {
                string tip = ReadUtf16Z(data + 32, 128);
                if (!string.IsNullOrWhiteSpace(tip))
                    entry.Tooltip = tip.Split('\n', '\r')[0].Trim();
            }
            if ((flags & NIF_STATE) != 0 && len >= 296)
            {
                uint state = (uint)Marshal.ReadInt32(data, 288);
                uint mask = (uint)Marshal.ReadInt32(data, 292);
                if ((mask & NIS_HIDDEN) != 0)
                    entry.Hidden = (state & NIS_HIDDEN) != 0;
            }
        }
    }

    private static string ReadUtf16Z(IntPtr ptr, int maxChars)
    {
        var sb = new StringBuilder(maxChars);
        for (int i = 0; i < maxChars; i++)
        {
            char c = (char)Marshal.ReadInt16(ptr, i * 2);
            if (c == '\0') break;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static IntPtr FindExplorerShellTray()
    {
        uint selfPid = (uint)Environment.ProcessId;
        IntPtr cur = IntPtr.Zero;
        while ((cur = FindWindowExW(IntPtr.Zero, cur, "Shell_TrayWnd", null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(cur, out uint pid);
            if (pid != 0 && pid != selfPid) return cur;
        }
        return IntPtr.Zero;
    }

    private static string QueryProcessPath(uint pid)
    {
        if (pid == 0) return "";
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var buf = new char[520];
            uint len = (uint)buf.Length;
            return QueryFullProcessImageNameW(h, 0, buf, ref len) && len > 0 ? new string(buf, 0, (int)len) : "";
        }
        catch { return ""; }
        finally { CloseHandle(h); }
    }

    private const uint WM_CLOSE = 0x0010;
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT { public IntPtr dwData; public uint cbData; public IntPtr lpData; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int ptX, ptY; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string lpString);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint dwProcessId);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr hProc, uint flags, [Out] char[] exeName, ref uint size);
}
