using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WonderToolbarAddon;

internal sealed class TrayAppItem : IDisposable
{
    public string Name { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string ExePath { get; init; } = "";
    public uint ProcessId { get; init; }
    public IntPtr TrayHwnd { get; init; }
    public uint TrayUid { get; init; }
    public uint CallbackMessage { get; init; }
    public bool IsLiveWin32Tray { get; init; }
    public Bitmap? Icon { get; init; }

    public void Dispose()
    {
        try { Icon?.Dispose(); } catch { }
    }
}

/// <summary>
/// On-demand, zero-idle-cost Windows System Tray reader.
/// Combines live Win32 ToolbarWindow32 tray buttons (with exact callback message forwarding)
/// and Windows 11 NotifyIconSettings matched against currently running processes.
/// </summary>
internal static class ToolbarTrayReader
{
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;

    private const uint TB_BUTTONCOUNT = 0x0418;
    private const uint TB_GETBUTTON = 0x0417;

    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;

    private static readonly HashSet<string> IgnoredProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "TextInputHost", "SystemSettings", "ApplicationFrameHost", "SndVol", "ctfmon",
        "RuntimeBroker", "dwm", "conhost", "svchost"
    };

    public static List<TrayAppItem> EnumerateTrayApps()
    {
        var items = new List<TrayAppItem>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Live Win32 ToolbarWindow32 buttons (primary tray + overflow window)
        try
        {
            IntPtr shellTray = FindWindow("Shell_TrayWnd", null);
            if (shellTray != IntPtr.Zero)
            {
                IntPtr trayNotify = FindWindowEx(shellTray, IntPtr.Zero, "TrayNotifyWnd", null);
                if (trayNotify != IntPtr.Zero)
                {
                    IntPtr sysPager = FindWindowEx(trayNotify, IntPtr.Zero, "SysPager", null);
                    IntPtr tb = FindWindowEx(sysPager != IntPtr.Zero ? sysPager : trayNotify, IntPtr.Zero, "ToolbarWindow32", null);
                    if (tb != IntPtr.Zero) ReadToolbarButtons(tb, items, seenKeys);
                }
            }

            IntPtr overflow = FindWindow("NotifyIconOverflowWindow", null);
            if (overflow != IntPtr.Zero)
            {
                IntPtr tb = FindWindowEx(overflow, IntPtr.Zero, "ToolbarWindow32", null);
                if (tb != IntPtr.Zero) ReadToolbarButtons(tb, items, seenKeys);
            }
        }
        catch { }

        // 2. Windows 11 XAML Tray (HKCU\Control Panel\NotifyIconSettings) matched to running processes
        try
        {
            ReadWin11NotifyIconSettings(items, seenKeys);
        }
        catch { }

        items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return items;
    }

    public static void ActivateItem(TrayAppItem item, bool rightClick)
    {
        try
        {
            if (item.IsLiveWin32Tray && item.TrayHwnd != IntPtr.Zero && IsWindow(item.TrayHwnd))
            {
                if (rightClick)
                {
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)WM_RBUTTONDOWN);
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)WM_RBUTTONUP);
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)WM_CONTEXTMENU);
                }
                else
                {
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)WM_LBUTTONDOWN);
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)WM_LBUTTONUP);
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)WM_LBUTTONDBLCLK);
                }
                return;
            }

            // Fallback for Win11 XAML tray apps: restore/focus their existing window or re-launch single-instance exe
            if (item.ProcessId != 0)
            {
                try
                {
                    using var proc = Process.GetProcessById((int)item.ProcessId);
                    IntPtr h = proc.MainWindowHandle;
                    if (h != IntPtr.Zero && IsWindow(h))
                    {
                        ShowWindow(h, IsIconic(h) ? 9 /* SW_RESTORE */ : 5 /* SW_SHOW */);
                        SetForegroundWindow(h);
                        return;
                    }
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(item.ExePath) && File.Exists(item.ExePath))
            {
                Process.Start(new ProcessStartInfo(item.ExePath) { UseShellExecute = true });
            }
        }
        catch { }
    }

    private static void ReadToolbarButtons(IntPtr toolbarHwnd, List<TrayAppItem> items, HashSet<string> seenKeys)
    {
        int count = (int)SendMessage(toolbarHwnd, TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero);
        if (count <= 0 || count > 128) return;

        GetWindowThreadProcessId(toolbarHwnd, out uint explorerPid);
        if (explorerPid == 0) return;

        IntPtr hProc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ, false, explorerPid);
        if (hProc == IntPtr.Zero) return;

        IntPtr remoteBuf = VirtualAllocEx(hProc, IntPtr.Zero, 512, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        if (remoteBuf == IntPtr.Zero) { CloseHandle(hProc); return; }

        try
        {
            byte[] btnBuf = new byte[48];
            byte[] dataBuf = new byte[48];
            byte[] strBuf = new byte[256];

            for (int i = 0; i < count; i++)
            {
                if (SendMessage(toolbarHwnd, TB_GETBUTTON, (IntPtr)i, remoteBuf) == IntPtr.Zero) continue;
                if (!ReadProcessMemory(hProc, remoteBuf, btnBuf, btnBuf.Length, out _)) continue;

                byte fsState = btnBuf[8];
                if ((fsState & 0x08) != 0) continue; // TBSTATE_HIDDEN

                // 64-bit TBBUTTON: dwData at offset 16 (IntPtr), iString at offset 24 (IntPtr)
                long dwData = BitConverter.ToInt64(btnBuf, 16);
                long iString = BitConverter.ToInt64(btnBuf, 24);
                if (dwData == 0) continue;

                if (!ReadProcessMemory(hProc, (IntPtr)dwData, dataBuf, 32, out _)) continue;
                IntPtr ownerHwnd = (IntPtr)BitConverter.ToInt64(dataBuf, 0);
                uint uid = BitConverter.ToUInt32(dataBuf, 8);
                uint callbackMsg = BitConverter.ToUInt32(dataBuf, 12);
                IntPtr hIcon = (IntPtr)BitConverter.ToInt64(dataBuf, 24);

                if (ownerHwnd == IntPtr.Zero || !IsWindow(ownerHwnd)) continue;

                GetWindowThreadProcessId(ownerHwnd, out uint ownerPid);
                string exePath = QueryProcessPath(ownerPid);
                string procName = !string.IsNullOrEmpty(exePath) ? Path.GetFileNameWithoutExtension(exePath) : "";
                if (IgnoredProcs.Contains(procName)) continue;

                string tip = "";
                if (iString > 0xFFFF && ReadProcessMemory(hProc, (IntPtr)iString, strBuf, strBuf.Length, out _))
                {
                    tip = System.Text.Encoding.Unicode.GetString(strBuf).Split('\0')[0].Trim();
                }

                string displayName = !string.IsNullOrWhiteSpace(tip) ? tip.Split('\n', '\r')[0].Trim()
                    : (!string.IsNullOrWhiteSpace(procName) ? procName : "Tray App");
                string key = !string.IsNullOrWhiteSpace(exePath) ? exePath : $"{ownerHwnd}_{uid}";
                if (!seenKeys.Add(key)) continue;

                Bitmap? iconBmp = ExtractBitmapFromHIcon(hIcon) ?? ExtractBitmapFromExe(exePath);
                items.Add(new TrayAppItem
                {
                    Name = displayName,
                    Subtitle = !string.IsNullOrWhiteSpace(procName) ? procName : "Background Tray",
                    ExePath = exePath,
                    ProcessId = ownerPid,
                    TrayHwnd = ownerHwnd,
                    TrayUid = uid,
                    CallbackMessage = callbackMsg,
                    IsLiveWin32Tray = true,
                    Icon = iconBmp
                });
            }
        }
        finally
        {
            VirtualFreeEx(hProc, remoteBuf, 0, MEM_RELEASE);
            CloseHandle(hProc);
        }
    }

    private static void ReadWin11NotifyIconSettings(List<TrayAppItem> items, HashSet<string> seenKeys)
    {
        // Build lookup of currently running processes by normalized full path and process name
        var runningByPath = new Dictionary<string, (uint Pid, string Name)>(StringComparer.OrdinalIgnoreCase);
        var runningByName = new Dictionary<string, (uint Pid, string Path)>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (IgnoredProcs.Contains(p.ProcessName)) continue;
                uint pid = (uint)p.Id;
                string path = QueryProcessPath(pid);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    runningByPath.TryAdd(path, (pid, p.ProcessName));
                    runningByName.TryAdd(p.ProcessName, (pid, path));
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        if (root == null) return;

        foreach (string subName in root.GetSubKeyNames())
        {
            try
            {
                using var sk = root.OpenSubKey(subName);
                if (sk == null) continue;
                string rawExe = (sk.GetValue("ExecutablePath") as string ?? "").Trim();
                if (string.IsNullOrWhiteSpace(rawExe)) continue;

                string resolvedExe = ResolveKnownFolderPath(rawExe);
                string procName = Path.GetFileNameWithoutExtension(resolvedExe);
                if (string.IsNullOrWhiteSpace(procName) || IgnoredProcs.Contains(procName)) continue;

                uint pid = 0;
                if (runningByPath.TryGetValue(resolvedExe, out var hit))
                {
                    pid = hit.Pid;
                }
                else if (runningByName.TryGetValue(procName, out var nameHit))
                {
                    pid = nameHit.Pid;
                    resolvedExe = nameHit.Path;
                }
                else
                {
                    continue; // App is not currently running
                }

                if (!seenKeys.Add(resolvedExe)) continue;

                string tip = (sk.GetValue("InitialTooltip") as string ?? "").Trim();
                string title = !string.IsNullOrWhiteSpace(tip) ? tip.Split('\n', '\r')[0].Trim() : procName;
                Bitmap? icon = ExtractBitmapFromExe(resolvedExe);

                items.Add(new TrayAppItem
                {
                    Name = title,
                    Subtitle = procName,
                    ExePath = resolvedExe,
                    ProcessId = pid,
                    IsLiveWin32Tray = false,
                    Icon = icon
                });
            }
            catch { }
        }
    }

    private static string ResolveKnownFolderPath(string raw)
    {
        if (!raw.StartsWith('{')) return raw;
        int end = raw.IndexOf('}');
        if (end <= 1) return raw;
        string guidPart = raw[..(end + 1)];
        string tail = raw[(end + 1)..].TrimStart('\\');
        string? baseDir = guidPart.ToUpperInvariant() switch
        {
            "{6D809377-6AF0-444B-8957-A3773F02200E}" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}" => Environment.GetFolderPath(Environment.SpecialFolder.System),
            "{F38BF404-1D43-42F2-9305-67DE0B28FC23}" => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            _ => null
        };
        return baseDir != null ? Path.Combine(baseDir, tail) : raw;
    }

    private static Bitmap? ExtractBitmapFromHIcon(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        try
        {
            using var ico = Icon.FromHandle(hIcon);
            using var raw = ico.ToBitmap();
            return new Bitmap(raw, 24, 24);
        }
        catch { return null; }
    }

    private static Bitmap? ExtractBitmapFromExe(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            using var ico = Icon.ExtractAssociatedIcon(path);
            if (ico == null) return null;
            using var raw = ico.ToBitmap();
            return new Bitmap(raw, 24, 24);
        }
        catch { return null; }
    }

    private static string QueryProcessPath(uint pid)
    {
        if (pid == 0) return "";
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var buf = new char[520];
            uint len = (uint)buf.Length;
            return QueryFullProcessImageName(h, 0, buf, ref len) && len > 0 ? new string(buf, 0, (int)len) : "";
        }
        catch { return ""; }
        finally { CloseHandle(h); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAllocEx(IntPtr hProc, IntPtr addr, uint size, uint allocType, uint protect);
    [DllImport("kernel32.dll")] private static extern bool VirtualFreeEx(IntPtr hProc, IntPtr addr, uint size, uint freeType);
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr hProc, IntPtr baseAddr, [Out] byte[] buf, int size, out IntPtr read);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hProc, uint flags, [Out] char[] exeName, ref uint size);
}
