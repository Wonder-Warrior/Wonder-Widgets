using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

internal sealed class TrayAppItem : IDisposable
{
    public string Name { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string ProcessName { get; init; } = "";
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
/// On-demand, zero-idle-cost Windows System Tray reader and activator.
/// Restores/focuses existing tray app windows across all process instances without EVER killing
/// or restarting running apps, and provides native tray context menus on right-click.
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
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nint SC_CLOSE = 0xF060;
    private const uint NIN_SELECT = 0x0400;

    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const uint GW_OWNER = 4;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;

    private static readonly HashSet<string> IgnoredProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "TextInputHost", "SystemSettings", "ApplicationFrameHost", "SndVol", "ctfmon",
        "RuntimeBroker", "dwm", "conhost", "svchost"
    };

    private static readonly HashSet<string> IgnoredWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "IME", "MSCTFIME UI", "GDI+ Hook Window Class", "CicMarshalWndClass",
        "TaskListThumbnailWnd", "SysShadow", "Tooltips_class32", "DummyDWMListenerWindow"
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _prettyNameCache = new(StringComparer.OrdinalIgnoreCase);

    public static List<TrayAppItem> EnumeratePinnedTrayApps(IReadOnlyList<string>? pinnedProcs)
    {
        var result = new List<TrayAppItem>();
        if (pinnedProcs == null || pinnedProcs.Count == 0) return result;

        // Read Win11 tooltip labels once from registry only if needed for display names (fast dict lookup)
        Dictionary<string, string>? tipsByProc = null;

        foreach (string rawProc in pinnedProcs)
        {
            string proc = (rawProc ?? "").Trim();
            if (string.IsNullOrEmpty(proc)) continue;

            uint bestPid = 0;
            string bestExe = "";
            foreach (var p in Process.GetProcessesByName(proc))
            {
                try
                {
                    uint pid = (uint)p.Id;
                    bool hasWin = p.MainWindowHandle != IntPtr.Zero;
                    if (bestPid == 0)
                    {
                        bestPid = pid;
                        bestExe = QueryProcessPath(pid);
                    }
                    else if (hasWin)
                    {
                        bestPid = pid;
                        if (string.IsNullOrEmpty(bestExe)) bestExe = QueryProcessPath(pid);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }

            if (bestPid == 0) continue;

            string displayName = "";
            if (!string.IsNullOrEmpty(bestExe) && _prettyNameCache.TryGetValue(bestExe, out var cachedName))
            {
                displayName = cachedName;
            }
            else
            {
                tipsByProc ??= LoadNotifyIconTooltips();
                if (tipsByProc.TryGetValue(proc, out var tip) && !string.IsNullOrWhiteSpace(tip))
                    displayName = tip;
                else
                    displayName = FormatPrettyAppName(proc, bestExe);

                if (!string.IsNullOrEmpty(bestExe))
                    _prettyNameCache[bestExe] = displayName;
            }

            result.Add(new TrayAppItem
            {
                Name = displayName,
                Subtitle = proc,
                ProcessName = proc,
                ExePath = bestExe,
                ProcessId = bestPid,
                IsLiveWin32Tray = false,
                Icon = null
            });
        }
        return result;
    }

    private static Dictionary<string, string> LoadNotifyIconTooltips()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (root == null) return map;
            foreach (string subName in root.GetSubKeyNames())
            {
                try
                {
                    using var sk = root.OpenSubKey(subName);
                    if (sk == null) continue;
                    string rawExe = (sk.GetValue("ExecutablePath") as string ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(rawExe)) continue;
                    string procName = Path.GetFileNameWithoutExtension(ResolveKnownFolderPath(rawExe));
                    string tip = (sk.GetValue("InitialTooltip") as string ?? "").Trim().Split('\n', '\r')[0].Trim();
                    if (!string.IsNullOrWhiteSpace(procName) && !string.IsNullOrWhiteSpace(tip) && !map.ContainsKey(procName))
                        map[procName] = tip;
                }
                catch { }
            }
        }
        catch { }
        return map;
    }

    public static Bitmap? ExtractExeIcon(string path, int size = 24)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            using var ico = Icon.ExtractAssociatedIcon(path);
            if (ico == null) return null;
            using var raw = ico.ToBitmap();
            return new Bitmap(raw, size, size);
        }
        catch { return null; }
    }

    public static List<TrayAppItem> EnumerateTrayApps()
    {
        var items = new List<TrayAppItem>();
        var seenProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Live Win32 ToolbarWindow32 buttons (if available)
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
                    if (tb != IntPtr.Zero) ReadToolbarButtons(tb, items, seenProcs);
                }
            }

            IntPtr overflow = FindWindow("NotifyIconOverflowWindow", null);
            if (overflow != IntPtr.Zero)
            {
                IntPtr tb = FindWindowEx(overflow, IntPtr.Zero, "ToolbarWindow32", null);
                if (tb != IntPtr.Zero) ReadToolbarButtons(tb, items, seenProcs);
            }
        }
        catch { }

        // 2. Windows 11 XAML Tray (HKCU\Control Panel\NotifyIconSettings) matched to running processes
        try
        {
            ReadWin11NotifyIconSettings(items, seenProcs);
        }
        catch { }

        items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return items;
    }

    public static bool IsSelfApp(TrayAppItem item)
    {
        if (item.ProcessId == (uint)Environment.ProcessId) return true;
        if (item.ProcessName.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static void ActivateItem(
        TrayAppItem item,
        bool rightClick,
        Point screenPt,
        Action? onOpenOwnDashboard = null,
        Action? onTogglePin = null,
        bool isPinned = false,
        Action? onMenuClosed = null)
    {
        try
        {
            // Never spawn a second WonderWidgets.exe (which kills/restarts the running instance!)
            if (IsSelfApp(item))
            {
                if (rightClick)
                {
                    var entries = new List<WonderMenuEntry>
                    {
                        new("Wonder Widgets", IsHeader: true),
                        new("", IsSeparator: true),
                        new("Open Dashboard", () => onOpenOwnDashboard?.Invoke())
                    };
                    if (onTogglePin != null)
                        entries.Add(new(isPinned ? "Unpin from Toolbar" : "Pin beside Tray", onTogglePin));
                    WonderContextMenu.ShowMenu(entries, screenPt, onClosed: onMenuClosed);
                }
                else
                {
                    onOpenOwnDashboard?.Invoke();
                    onMenuClosed?.Invoke();
                }
                return;
            }

            // Live Win32 ToolbarWindow32 tray icon: forward exact native Win32 notify messages
            if (item.IsLiveWin32Tray && item.TrayHwnd != IntPtr.Zero && IsWindow(item.TrayHwnd))
            {
                AllowSetForegroundWindow(item.ProcessId != 0 ? item.ProcessId : 0xFFFFFFFF);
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
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)NIN_SELECT);
                }
                onMenuClosed?.Invoke();
                return;
            }

            // Windows 11 XAML Tray App:
            // Right-click opens a sleek tray context menu (NEVER restarts the app!)
            if (rightClick)
            {
                ShowTrayAppContextMenu(item, screenPt, onTogglePin, isPinned, onMenuClosed);
                return;
            }

            // Left-click: restore / focus the app's EXISTING window across ALL its PIDs (NEVER restarts!)
            if (TryFocusOrRestoreExistingWindow(item))
            {
                onMenuClosed?.Invoke();
                return;
            }

            // Fallback: check if a live Win32 tray button exists for this process
            if (TryForwardLiveWin32TrayClick(item.ProcessName, rightClick: false))
            {
                onMenuClosed?.Invoke();
                return;
            }

            // Known companion tray helpers that intentionally have no window of their own
            if (item.ProcessName.Equals("nvcontainer", StringComparison.OrdinalIgnoreCase))
            {
                TryShellOpen("shell:AppsFolder\\com.nvidia.nvapp");
                onMenuClosed?.Invoke();
                return;
            }
            if (item.ProcessName.Equals("xboxpctray", StringComparison.OrdinalIgnoreCase))
            {
                TryShellOpen("xbox:");
                onMenuClosed?.Invoke();
                return;
            }
            onMenuClosed?.Invoke();
        }
        catch { onMenuClosed?.Invoke(); }
    }

    private static bool TryForwardLiveWin32TrayClick(string procName, bool rightClick)
    {
        if (string.IsNullOrWhiteSpace(procName)) return false;
        var live = new List<TrayAppItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
                    if (tb != IntPtr.Zero) ReadToolbarButtons(tb, live, seen);
                }
            }
            IntPtr overflow = FindWindow("NotifyIconOverflowWindow", null);
            if (overflow != IntPtr.Zero)
            {
                IntPtr tb = FindWindowEx(overflow, IntPtr.Zero, "ToolbarWindow32", null);
                if (tb != IntPtr.Zero) ReadToolbarButtons(tb, live, seen);
            }
            var match = live.FirstOrDefault(x => x.ProcessName.Equals(procName, StringComparison.OrdinalIgnoreCase));
            if (match != null && match.TrayHwnd != IntPtr.Zero && IsWindow(match.TrayHwnd))
            {
                AllowSetForegroundWindow(match.ProcessId != 0 ? match.ProcessId : 0xFFFFFFFF);
                if (rightClick)
                {
                    PostMessage(match.TrayHwnd, match.CallbackMessage, (IntPtr)match.TrayUid, (IntPtr)WM_RBUTTONDOWN);
                    PostMessage(match.TrayHwnd, match.CallbackMessage, (IntPtr)match.TrayUid, (IntPtr)WM_RBUTTONUP);
                    PostMessage(match.TrayHwnd, match.CallbackMessage, (IntPtr)match.TrayUid, (IntPtr)WM_CONTEXTMENU);
                }
                else
                {
                    PostMessage(match.TrayHwnd, match.CallbackMessage, (IntPtr)match.TrayUid, (IntPtr)WM_LBUTTONDOWN);
                    PostMessage(match.TrayHwnd, match.CallbackMessage, (IntPtr)match.TrayUid, (IntPtr)WM_LBUTTONUP);
                    PostMessage(match.TrayHwnd, match.CallbackMessage, (IntPtr)match.TrayUid, (IntPtr)NIN_SELECT);
                }
                return true;
            }
        }
        catch { }
        finally
        {
            foreach (var it in live) it.Dispose();
        }
        return false;
    }

    private static void ShowTrayAppContextMenu(
        TrayAppItem item,
        Point screenPt,
        Action? onTogglePin = null,
        bool isPinned = false,
        Action? onMenuClosed = null)
    {
        var wins = FindAppWindows(item);
        bool hasVisible = wins.Any(w => w.Visible);
        var entries = new List<WonderMenuEntry>
        {
            new(item.Name, IsHeader: true),
            new("", IsSeparator: true),
            new(hasVisible ? "Focus Window" : "Open / Restore", () => TryFocusOrRestoreExistingWindow(item))
        };

        if (hasVisible)
        {
            entries.Add(new("Minimize", () =>
            {
                foreach (var w in wins.Where(x => x.Visible))
                    ShowWindow(w.Hwnd, SW_MINIMIZE);
            }));
        }

        if (onTogglePin != null)
            entries.Add(new(isPinned ? "Unpin from Toolbar" : "Pin beside Tray", onTogglePin));

        if (!string.IsNullOrWhiteSpace(item.ExePath) && File.Exists(item.ExePath))
        {
            entries.Add(new("Open File Location", () =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.ExePath}\"") { UseShellExecute = true }); }
                catch { }
            }));
        }

        entries.Add(new("", IsSeparator: true));
        entries.Add(new("Quit App", () => QuitAppGracefully(item), IsDanger: true));

        WonderContextMenu.ShowMenu(entries, screenPt, onClosed: onMenuClosed);
    }

    private sealed record AppWinInfo(IntPtr Hwnd, bool Visible, string Title, bool HasCaption);

    private static HashSet<uint> CollectMatchingPids(TrayAppItem item)
    {
        var pids = new HashSet<uint>();
        if (item.ProcessId != 0) pids.Add(item.ProcessId);

        if (!string.IsNullOrWhiteSpace(item.ProcessName))
        {
            foreach (var p in Process.GetProcessesByName(item.ProcessName))
            {
                try { pids.Add((uint)p.Id); }
                catch { }
                finally { p.Dispose(); }
            }
        }
        return pids;
    }

    private static List<AppWinInfo> FindAppWindows(TrayAppItem item)
    {
        var pids = CollectMatchingPids(item);
        var found = new List<AppWinInfo>();
        if (pids.Count == 0) return found;

        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (!pids.Contains(pid)) return true;
            if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;

            string cls = GetClassNameStr(hwnd);
            if (IgnoredWindowClasses.Contains(cls) ||
                cls.StartsWith("WindowsForms10.Window.0.", StringComparison.OrdinalIgnoreCase) && GetWindowTextLengthW(hwnd) == 0 ||
                cls.Contains("BroadcastEventWindow", StringComparison.OrdinalIgnoreCase) ||
                cls.Contains("GDI+ Window", StringComparison.OrdinalIgnoreCase))
                return true;

            long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            bool vis = IsWindowVisible(hwnd);
            string title = GetWindowTextStr(hwnd);
            bool hasCaption = (style & (WS_CAPTION | WS_SYSMENU)) != 0;
            bool isTool = (exStyle & WS_EX_TOOLWINDOW) != 0;

            if (vis && !isTool)
                found.Add(new AppWinInfo(hwnd, true, title, hasCaption));
            else if (!vis && !isTool && (hasCaption || !string.IsNullOrWhiteSpace(title)))
                found.Add(new AppWinInfo(hwnd, false, title, hasCaption));

            return true;
        }, IntPtr.Zero);

        // Sort: visible with title first, then visible, then hidden with title+caption, then hidden with caption
        found.Sort((a, b) =>
        {
            int Score(AppWinInfo w) =>
                (w.Visible ? 100 : 0) +
                (!string.IsNullOrWhiteSpace(w.Title) ? 20 : 0) +
                (w.HasCaption ? 10 : 0);
            return Score(b).CompareTo(Score(a));
        });
        return found;
    }

    private static bool TryFocusOrRestoreExistingWindow(TrayAppItem item)
    {
        var wins = FindAppWindows(item);
        if (wins.Count == 0) return false;

        var target = wins[0];
        if (!target.Visible)
            ShowWindow(target.Hwnd, SW_SHOW);
        if (IsIconic(target.Hwnd) || !target.Visible)
            ShowWindow(target.Hwnd, SW_RESTORE);

        AllowSetForegroundWindow(0xFFFFFFFF);
        BringWindowToTop(target.Hwnd);
        SetForegroundWindow(target.Hwnd);
        return true;
    }

    private static void QuitAppGracefully(TrayAppItem item)
    {
        try
        {
            var wins = FindAppWindows(item);
            if (wins.Count > 0)
            {
                foreach (var w in wins)
                    PostMessage(w.Hwnd, WM_SYSCOMMAND, SC_CLOSE, IntPtr.Zero);
                return;
            }
            foreach (uint pid in CollectMatchingPids(item))
            {
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    if (!p.CloseMainWindow()) p.Kill(entireProcessTree: false);
                }
                catch { }
            }
        }
        catch { }
    }

    private static void TryShellOpen(string target)
    {
        try
        {
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch { }
    }

    private static void ReadToolbarButtons(IntPtr toolbarHwnd, List<TrayAppItem> items, HashSet<string> seenProcs)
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
                    tip = Encoding.Unicode.GetString(strBuf).Split('\0')[0].Trim();

                string displayName = !string.IsNullOrWhiteSpace(tip) ? tip.Split('\n', '\r')[0].Trim()
                    : FormatPrettyAppName(procName, exePath);
                string key = !string.IsNullOrWhiteSpace(procName) ? procName : $"{ownerHwnd}_{uid}";
                if (!seenProcs.Add(key)) continue;

                Bitmap? iconBmp = ExtractBitmapFromHIcon(hIcon) ?? ExtractBitmapFromExe(exePath);
                items.Add(new TrayAppItem
                {
                    Name = displayName,
                    Subtitle = !string.IsNullOrWhiteSpace(procName) ? procName : "Background Tray",
                    ProcessName = procName,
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

    private static void ReadWin11NotifyIconSettings(List<TrayAppItem> items, HashSet<string> seenProcs)
    {
        // Group all running processes by process name so we prefer the PID that actually owns a window
        var runningByName = new Dictionary<string, (uint Pid, string Path)>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (IgnoredProcs.Contains(p.ProcessName)) continue;
                uint pid = (uint)p.Id;
                bool hasWin = p.MainWindowHandle != IntPtr.Zero;
                if (!runningByName.TryGetValue(p.ProcessName, out var existing))
                {
                    string path = QueryProcessPath(pid);
                    if (!string.IsNullOrWhiteSpace(path))
                        runningByName[p.ProcessName] = (pid, path);
                }
                else if (hasWin)
                {
                    // Prefer the main UI PID over renderer/helper child PIDs
                    runningByName[p.ProcessName] = (pid, existing.Path);
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        if (root == null) return;

        // Collect best tooltip per unique running process (avoids duplicates across app updates)
        var candidates = new Dictionary<string, (uint Pid, string Exe, string Tip)>(StringComparer.OrdinalIgnoreCase);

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
                if (seenProcs.Contains(procName)) continue;
                if (!runningByName.TryGetValue(procName, out var hit)) continue;

                string tip = (sk.GetValue("InitialTooltip") as string ?? "").Trim().Split('\n', '\r')[0].Trim();
                if (!candidates.TryGetValue(procName, out var prev) ||
                    (string.IsNullOrWhiteSpace(prev.Tip) && !string.IsNullOrWhiteSpace(tip)))
                {
                    candidates[procName] = (hit.Pid, hit.Path, tip);
                }
            }
            catch { }
        }

        foreach (var (procName, info) in candidates)
        {
            seenProcs.Add(procName);
            string title = !string.IsNullOrWhiteSpace(info.Tip)
                ? info.Tip
                : FormatPrettyAppName(procName, info.Exe);

            items.Add(new TrayAppItem
            {
                Name = title,
                Subtitle = procName,
                ProcessName = procName,
                ExePath = info.Exe,
                ProcessId = info.Pid,
                IsLiveWin32Tray = false,
                Icon = ExtractBitmapFromExe(info.Exe)
            });
        }
    }

    private static string FormatPrettyAppName(string procName, string exePath)
    {
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            try
            {
                var fv = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(fv.ProductName) && fv.ProductName.Length <= 40)
                    return fv.ProductName.Trim();
                if (!string.IsNullOrWhiteSpace(fv.FileDescription) && fv.FileDescription.Length <= 40)
                    return fv.FileDescription.Trim();
            }
            catch { }
        }
        if (string.IsNullOrWhiteSpace(procName)) return "Tray App";
        string clean = procName.Replace(".DesktopApp", "", StringComparison.OrdinalIgnoreCase);
        return char.ToUpperInvariant(clean[0]) + clean[1..];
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

    private static string GetClassNameStr(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetWindowTextStr(IntPtr hwnd)
    {
        int len = GetWindowTextLengthW(hwnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(Math.Min(len + 1, 256));
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint dwProcessId);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAllocEx(IntPtr hProc, IntPtr addr, uint size, uint allocType, uint protect);
    [DllImport("kernel32.dll")] private static extern bool VirtualFreeEx(IntPtr hProc, IntPtr addr, uint size, uint freeType);
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr hProc, IntPtr baseAddr, [Out] byte[] buf, int size, out IntPtr read);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hProc, uint flags, [Out] char[] exeName, ref uint size);
}
