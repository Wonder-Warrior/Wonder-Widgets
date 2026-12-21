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
    public string IconUri { get; init; } = "";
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
    private const uint WM_LBUTTONDBLCLK = 0x0203;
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
        "TaskListThumbnailWnd", "SysShadow", "Tooltips_class32", "DummyDWMListenerWindow",
        "Base_PowerMessageWindow", "crashpad_SessionEndWatcher", "OleDdeWndClass",
        "DiscordDesktopOverlayInputTrap", "CiceroUIWndFrame", "Electron_NotifyIconHostWindow",
        "vguiPopupWindow", "Chrome_StatusTrayWindow"
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _prettyNameCache = new(StringComparer.OrdinalIgnoreCase);

    public static List<TrayAppItem> EnumeratePinnedTrayApps(IReadOnlyList<string>? pinnedProcs)
    {
        var result = new List<TrayAppItem>();
        if (pinnedProcs == null || pinnedProcs.Count == 0) return result;

        Dictionary<string, (string Tip, string ResolvedExe)>? regMeta = null;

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

            // Elevated / SYSTEM processes (Taskmgr, nvcontainer, etc.): fall back to registry's resolved ExePath!
            if (string.IsNullOrWhiteSpace(bestExe))
            {
                regMeta ??= LoadNotifyIconMeta();
                if (regMeta.TryGetValue(proc, out var m) && !string.IsNullOrWhiteSpace(m.ResolvedExe))
                    bestExe = m.ResolvedExe;
            }

            string iconUri = ResolveIconSource(bestPid, bestExe);
            string displayName = "";
            string cacheKey = !string.IsNullOrEmpty(bestExe) ? bestExe : proc;
            if (_prettyNameCache.TryGetValue(cacheKey, out var cachedName))
            {
                displayName = cachedName;
            }
            else
            {
                regMeta ??= LoadNotifyIconMeta();
                if (regMeta.TryGetValue(proc, out var m) && !string.IsNullOrWhiteSpace(m.Tip))
                    displayName = m.Tip;
                else
                    displayName = FormatPrettyAppName(proc, bestExe);
                _prettyNameCache[cacheKey] = displayName;
            }

            result.Add(new TrayAppItem
            {
                Name = displayName,
                Subtitle = proc,
                ProcessName = proc,
                ExePath = bestExe,
                IconUri = iconUri,
                ProcessId = bestPid,
                IsLiveWin32Tray = false,
                Icon = null
            });
        }
        return result;
    }

    private static Dictionary<string, (string Tip, string ResolvedExe)> LoadNotifyIconMeta()
    {
        var map = new Dictionary<string, (string Tip, string ResolvedExe)>(StringComparer.OrdinalIgnoreCase);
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
                    string resolved = ResolveKnownFolderPath(rawExe);
                    string procName = Path.GetFileNameWithoutExtension(resolved);
                    string tip = (sk.GetValue("InitialTooltip") as string ?? "").Trim().Split('\n', '\r')[0].Trim();
                    if (string.IsNullOrWhiteSpace(procName)) continue;
                    if (!map.TryGetValue(procName, out var prev) ||
                        (string.IsNullOrWhiteSpace(prev.Tip) && !string.IsNullOrWhiteSpace(tip)) ||
                        (!File.Exists(prev.ResolvedExe) && File.Exists(resolved)))
                    {
                        map[procName] = (
                            !string.IsNullOrWhiteSpace(tip) ? tip : prev.Tip ?? "",
                            File.Exists(resolved) ? resolved : (prev.ResolvedExe ?? resolved));
                    }
                }
                catch { }
            }
        }
        catch { }
        return map;
    }

    private static string ResolveIconSource(uint pid, string exePath)
    {
        if (pid != 0 && (string.IsNullOrWhiteSpace(exePath) ||
            exePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) ||
            exePath.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase)))
        {
            string aumid = QueryProcessAumid(pid);
            if (!string.IsNullOrWhiteSpace(aumid))
                return $"shell:AppsFolder\\{aumid}";
        }
        return exePath;
    }

    public static Bitmap? ExtractExeIcon(string path, int size = 24)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        bool isShell = path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
        if (!isShell && !File.Exists(path)) return null;

        // 1. High-DPI IShellItemImageFactory (works on shell:AppsFolder Store apps, WindowsApps, System32, DriverStore, & modern EXEs!)
        var shellBmp = ExtractShellImageBitmap(path, size);
        if (shellBmp != null) return shellBmp;
        if (isShell) return null;

        // 2. Direct PE resource icon extraction
        try
        {
            var hIcons = new IntPtr[1];
            var ids = new uint[1];
            if (PrivateExtractIconsW(path, 0, Math.Max(32, size), Math.Max(32, size), hIcons, ids, 1, 0) > 0 && hIcons[0] != IntPtr.Zero)
            {
                try
                {
                    using var ico = Icon.FromHandle(hIcons[0]);
                    using var raw = ico.ToBitmap();
                    return ResizeTrayBitmap(raw, size);
                }
                finally { DestroyIcon(hIcons[0]); }
            }
        }
        catch { }

        // 3. Classic Icon.ExtractAssociatedIcon fallback
        try
        {
            using var ico = Icon.ExtractAssociatedIcon(path);
            if (ico == null) return null;
            using var raw = ico.ToBitmap();
            return ResizeTrayBitmap(raw, size);
        }
        catch { return null; }
    }

    private static Bitmap? ExtractShellImageBitmap(string path, int size)
    {
        try
        {
            Guid iidFac = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, in iidFac, out IShellItemImageFactory? fac) != 0 || fac == null)
                return null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                int req = Math.Max(48, size * 2);
                uint[] flags = path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                    ? [0x00000004u | 0x00000001u, 0x00000001u, 0u]
                    : [0x00000004u | 0x00000001u];
                foreach (uint fl in flags)
                {
                    if (hbm != IntPtr.Zero) { DeleteObject(hbm); hbm = IntPtr.Zero; }
                    if (fac.GetImage(new SIZE_STRUCT { cx = req, cy = req }, fl, out hbm) == 0 && hbm != IntPtr.Zero)
                    {
                        using var raw = HBitmapToPArgb(hbm);
                        if (raw != null) return ResizeTrayBitmap(raw, size);
                    }
                }
            }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                Marshal.ReleaseComObject(fac);
            }
        }
        catch { }
        return null;
    }

    private static Bitmap? HBitmapToPArgb(IntPtr hBitmap)
    {
        if (hBitmap == IntPtr.Zero) return null;
        if (GetObjectBitmap(hBitmap, Marshal.SizeOf<BITMAP_STRUCT>(), out var bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0)
            return null;
        int w = bm.bmWidth, h = bm.bmHeight;
        var bmi = new BITMAPINFOHEADER_DIB
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER_DIB>(),
            biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32, biCompression = 0
        };
        byte[] buf = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, hBitmap, 0, (uint)h, buf, ref bmi, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }

        bool hasAlpha = false, hasRgb = false;
        for (int i = 0; i + 3 < buf.Length; i += 4)
        {
            if (buf[i + 3] > 0) hasAlpha = true;
            if (buf[i] > 0 || buf[i + 1] > 0 || buf[i + 2] > 0) hasRgb = true;
            if (hasAlpha && hasRgb) break;
        }
        if (!hasRgb) return null;
        if (!hasAlpha)
        {
            for (int i = 3; i < buf.Length; i += 4) buf[i] = 255;
        }
        else
        {
            for (int i = 0; i + 3 < buf.Length; i += 4)
            {
                byte a = buf[i + 3];
                if (a == 0) buf[i] = buf[i + 1] = buf[i + 2] = 0;
                else if (a < 255)
                {
                    buf[i] = (byte)((buf[i] * a + 127) / 255);
                    buf[i + 1] = (byte)((buf[i + 1] * a + 127) / 255);
                    buf[i + 2] = (byte)((buf[i + 2] * a + 127) / 255);
                }
            }
        }
        var dst = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        var data = dst.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try { Marshal.Copy(buf, 0, data.Scan0, buf.Length); }
        finally { dst.UnlockBits(data); }
        return dst;
    }

    private static Bitmap ResizeTrayBitmap(Bitmap src, int size)
    {
        var dst = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(dst);
        g.Clear(Color.Transparent);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        g.DrawImage(src, 0, 0, size, size);
        return dst;
    }

    public static List<TrayAppItem> EnumerateTrayApps()
    {
        var items = new List<TrayAppItem>();
        var seenProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 0. Native Shell_TrayWnd WM_COPYDATA live icons (exact Windows / Seelen UI protocol!)
        try
        {
            foreach (var live in NativeTrayHost.GetLiveIcons())
            {
                if (IgnoredProcs.Contains(live.ProcessName)) continue;
                string key = !string.IsNullOrWhiteSpace(live.ProcessName) ? live.ProcessName : $"{live.Hwnd}_{live.Uid}";
                if (!seenProcs.Add(key)) continue;

                string title = !string.IsNullOrWhiteSpace(live.Tooltip)
                    ? live.Tooltip
                    : FormatPrettyAppName(live.ProcessName, live.ExePath);
                string iconSrc = ResolveIconSource(live.ProcessId, live.ExePath);
                Bitmap? bmp = ExtractBitmapFromHIcon(live.HIcon)
                           ?? ExtractExeIcon(iconSrc, 24)
                           ?? ExtractExeIcon(live.ExePath, 24);

                items.Add(new TrayAppItem
                {
                    Name = title,
                    Subtitle = !string.IsNullOrWhiteSpace(live.ProcessName) ? live.ProcessName : "System Tray",
                    ProcessName = live.ProcessName,
                    ExePath = live.ExePath,
                    IconUri = iconSrc,
                    ProcessId = live.ProcessId,
                    TrayHwnd = live.Hwnd,
                    TrayUid = live.Uid,
                    CallbackMessage = live.CallbackMessage,
                    IsLiveWin32Tray = true,
                    Icon = bmp
                });
            }
        }
        catch { }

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

            // Right-click: dispatch exact native Windows tray callback if captured by NativeTrayHost (shows the app's real native tray menu!),
            // otherwise show WonderWidgets' sleek tray context menu.
            if (rightClick)
            {
                if (NativeTrayHost.TryFindByProcess(item.ProcessName, out var nativeRight) && nativeRight != null &&
                    NativeTrayHost.SendClick(nativeRight, rightClick: true, screenPt))
                {
                    onMenuClosed?.Invoke();
                }
                else if (item.IsLiveWin32Tray && item.TrayHwnd != IntPtr.Zero && IsWindow(item.TrayHwnd))
                {
                    AllowSetForegroundWindow(item.ProcessId != 0 ? item.ProcessId : 0xFFFFFFFF);
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)WM_RBUTTONDOWN);
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)WM_RBUTTONUP);
                    PostMessage(item.TrayHwnd, item.CallbackMessage, (IntPtr)item.TrayUid, (IntPtr)WM_CONTEXTMENU);
                    onMenuClosed?.Invoke();
                }
                else
                {
                    ShowTrayAppContextMenu(item, screenPt, onTogglePin, isPinned, onMenuClosed);
                }
                return;
            }

            // Left-click: run off-thread so WonderWidgets UI never stalls waiting on another app's message loop!
            onMenuClosed?.Invoke();
            ActivateTrayAppAsync(item, screenPt);
        }
        catch { onMenuClosed?.Invoke(); }
    }

    private static void ActivateTrayAppAsync(TrayAppItem item, Point screenPt = default)
    {
        // Snapshot immutable fields so caller disposing TrayAppItem (e.g. flyout closing) stays 100% safe!
        string procName = item.ProcessName;
        string exePath = item.ExePath;
        string iconUri = item.IconUri;
        uint pid = item.ProcessId;
        bool isLive = item.IsLiveWin32Tray;
        IntPtr trayHwnd = item.TrayHwnd;
        uint trayUid = item.TrayUid;
        uint cbMsg = item.CallbackMessage;
        Point pt = screenPt.IsEmpty ? Cursor.Position : screenPt;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                // 0. Native Windows / Seelen UI tray callback dispatch (100% identical to clicking Windows 11 tray!)
                if (NativeTrayHost.TryFindByProcess(procName, out var nativeIcon) && nativeIcon != null &&
                    NativeTrayHost.SendClick(nativeIcon, rightClick: false, pt))
                {
                    return;
                }
                ActivateTrayAppCore(procName, exePath, iconUri, pid, isLive, trayHwnd, trayUid, cbMsg);
            }
            catch { }
        });
    }

    private static void ActivateTrayAppCore(
        string procName, string exePath, string iconUri, uint pid,
        bool isLive, IntPtr trayHwnd, uint trayUid, uint cbMsg)
    {
        var pids = CollectMatchingPids(pid, procName);
        var wins = FindAppWindows(pids, out bool hasElectronTrayHost);

        // 1. If the app ALREADY has a visible window (on screen or minimized to taskbar), focus/restore it safely!
        var visibleWin = wins.FirstOrDefault(w => w.Visible);
        if (visibleWin != null)
        {
            FocusWindowNonBlocking(visibleWin.Hwnd, wasHidden: false);
            return;
        }

        // 2. App is HIDDEN to System Tray:
        //    2a. Forward exact native Win32 ToolbarWindow32 tray click if available
        if (isLive && trayHwnd != IntPtr.Zero && IsWindow(trayHwnd))
        {
            AllowSetForegroundWindow(pid != 0 ? pid : 0xFFFFFFFF);
            PostMessage(trayHwnd, cbMsg, (IntPtr)trayUid, (IntPtr)WM_LBUTTONDOWN);
            PostMessage(trayHwnd, cbMsg, (IntPtr)trayUid, (IntPtr)WM_LBUTTONUP);
            PostMessage(trayHwnd, cbMsg, (IntPtr)trayUid, (IntPtr)NIN_SELECT);
            PostMessage(trayHwnd, cbMsg, (IntPtr)trayUid, (IntPtr)WM_LBUTTONDBLCLK);
            return;
        }
        if (TryForwardLiveWin32TrayClick(procName, rightClick: false))
            return;

        //    2b. MSIX / Store App (e.g. Spotify, WhatsApp, Xbox): NEVER call raw ShowWindow(SW_SHOW) on a hidden
        //        CEF/UWP window (which leaves Spotify's renderer suspended & hung!). Activate via Windows' official
        //        IApplicationActivationManager so the running instance restores cleanly with zero hang & zero restart!
        string aumid = ResolveRunningAumid(iconUri, pids);
        if (!string.IsNullOrWhiteSpace(aumid))
        {
            if (Win32.TryActivateStoreApp(aumid))
                return;
        }

        //    2c. Known companion tray helpers / multi-process launchers
        if (procName.Equals("steam", StringComparison.OrdinalIgnoreCase))
        {
            TryShellOpen("steam://open/main");
            return;
        }
        if (procName.Equals("nvcontainer", StringComparison.OrdinalIgnoreCase) ||
            procName.Equals("NVDisplay.Container", StringComparison.OrdinalIgnoreCase))
        {
            Win32.TryActivateStoreApp("com.nvidia.nvapp");
            return;
        }
        if (procName.Equals("xboxpctray", StringComparison.OrdinalIgnoreCase))
        {
            TryShellOpen("xbox:");
            return;
        }

        //    2d. Hidden Electron / Chromium / CEF single-instance desktop app (e.g. Discord, classic Spotify, Slack):
        //        Re-invoking its executable triggers Chromium's built-in second-instance IPC -> app calls its own
        //        mainWindow.show() cleanly (resuming GPU compositor with zero hang and zero restart!).
        bool isHiddenChromium = hasElectronTrayHost ||
            (wins.Count > 0 && wins[0].ClassName.StartsWith("Chrome_WidgetWin_", StringComparison.OrdinalIgnoreCase));
        if (isHiddenChromium && !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath) &&
            !exePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                AllowSetForegroundWindow(0xFFFFFFFF);
                Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true });
                return;
            }
            catch { }
        }

        //    2e. Classic Win32 / WPF / .NET tray app hidden to tray (e.g. Playnite): non-blocking async restore!
        if (wins.Count > 0)
        {
            FocusWindowNonBlocking(wins[0].Hwnd, wasHidden: true);
            return;
        }

        //    2f. Fallback when an app destroys its window while minimized to tray (no real window exists):
        //        Re-invoke its executable so its single-instance handler opens its main window cleanly.
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath) &&
            !exePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                AllowSetForegroundWindow(0xFFFFFFFF);
                Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true });
            }
            catch { }
        }
    }

    private static string ResolveRunningAumid(string iconUri, HashSet<uint> pids)
    {
        const string prefix = "shell:AppsFolder\\";
        if (!string.IsNullOrWhiteSpace(iconUri) && iconUri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return iconUri[prefix.Length..].Trim();
        foreach (uint p in pids)
        {
            string a = QueryProcessAumid(p);
            if (!string.IsNullOrWhiteSpace(a)) return a;
        }
        return "";
    }

    private static void FocusWindowNonBlocking(IntPtr hwnd, bool wasHidden)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        AllowSetForegroundWindow(0xFFFFFFFF);
        if (IsIconic(hwnd))
            ShowWindowAsync(hwnd, SW_RESTORE);
        else if (wasHidden)
            ShowWindowAsync(hwnd, SW_SHOW);

        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        if (GetForegroundWindow() != hwnd)
            SwitchToThisWindow(hwnd, true);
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
            new(hasVisible ? "Focus Window" : "Open / Restore", () => ActivateTrayAppAsync(item))
        };

        if (hasVisible)
        {
            entries.Add(new("Minimize", () =>
            {
                foreach (var w in wins.Where(x => x.Visible))
                    ShowWindowAsync(w.Hwnd, SW_MINIMIZE);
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

    private sealed record AppWinInfo(IntPtr Hwnd, bool Visible, string Title, bool HasCaption, string ClassName);

    private static HashSet<uint> CollectMatchingPids(TrayAppItem item) =>
        CollectMatchingPids(item.ProcessId, item.ProcessName);

    private static HashSet<uint> CollectMatchingPids(uint processId, string processName)
    {
        var pids = new HashSet<uint>();
        if (processId != 0) pids.Add(processId);

        if (!string.IsNullOrWhiteSpace(processName))
        {
            foreach (var p in Process.GetProcessesByName(processName))
            {
                try { pids.Add((uint)p.Id); }
                catch { }
                finally { p.Dispose(); }
            }
            // Steam's main SDL_app window lives in steamwebhelper.exe while the tray icon belongs to steam.exe
            if (processName.Equals("steam", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var p in Process.GetProcessesByName("steamwebhelper"))
                {
                    try { pids.Add((uint)p.Id); }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
        }
        return pids;
    }

    private static List<AppWinInfo> FindAppWindows(TrayAppItem item) =>
        FindAppWindows(CollectMatchingPids(item), out _);

    private static List<AppWinInfo> FindAppWindows(HashSet<uint> pids, out bool hasElectronTrayHost)
    {
        hasElectronTrayHost = false;
        var found = new List<AppWinInfo>();
        if (pids.Count == 0) return found;

        bool sawElectronHost = false;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (!pids.Contains(pid)) return true;

            string cls = GetClassNameStr(hwnd);
            if (cls.Equals("Electron_NotifyIconHostWindow", StringComparison.OrdinalIgnoreCase))
            {
                sawElectronHost = true;
                return true;
            }
            if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;

            string title = GetWindowTextStr(hwnd);
            if (IgnoredWindowClasses.Contains(cls) ||
                cls.StartsWith("WPFTaskbarIcon_", StringComparison.OrdinalIgnoreCase) ||
                (cls.Equals("Chrome_WidgetWin_0", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(title)) ||
                (cls.StartsWith("WindowsForms10.Window.0.", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(title)) ||
                cls.Contains("BroadcastEventWindow", StringComparison.OrdinalIgnoreCase) ||
                cls.Contains("GDI+ Window", StringComparison.OrdinalIgnoreCase) ||
                title.Equals("SystemResourceNotifyWindow", StringComparison.OrdinalIgnoreCase) ||
                title.Equals("MediaContextNotificationWindow", StringComparison.OrdinalIgnoreCase))
                return true;

            long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            bool vis = IsWindowVisible(hwnd);
            bool hasCaption = (style & (WS_CAPTION | WS_SYSMENU)) != 0;
            bool isTool = (exStyle & WS_EX_TOOLWINDOW) != 0;

            if (vis && !isTool)
            {
                found.Add(new AppWinInfo(hwnd, true, title, hasCaption, cls));
            }
            else if (!vis && !isTool && (hasCaption || !string.IsNullOrWhiteSpace(title)))
            {
                // Reject tiny/placeholder hidden helper windows (e.g. Steam's 51x19 "Untitled" vguiPopupWindow)
                // so we NEVER accidentally unhide an internal dummy window for any app!
                if (title.Equals("Untitled", StringComparison.OrdinalIgnoreCase))
                    return true;
                bool iconic = IsIconic(hwnd);
                if (!iconic && GetWindowRect(hwnd, out var rc))
                {
                    int rw = rc.Right - rc.Left;
                    int rh = rc.Bottom - rc.Top;
                    if (rw < 200 || rh < 120) return true;
                }
                found.Add(new AppWinInfo(hwnd, false, title, hasCaption, cls));
            }

            return true;
        }, IntPtr.Zero);

        hasElectronTrayHost = sawElectronHost;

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
        // Group all running processes by process name (including elevated/SYSTEM apps whose QueryProcessPath fails!)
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
                    runningByName[p.ProcessName] = (pid, path);
                }
                else if (hasWin || string.IsNullOrEmpty(existing.Path))
                {
                    string path = !string.IsNullOrEmpty(existing.Path) ? existing.Path : QueryProcessPath(pid);
                    runningByName[p.ProcessName] = (hasWin ? pid : existing.Pid, path);
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        if (root == null) return;

        // Collect best tooltip & valid exe path per unique running process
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

                // Use live process path when accessible; fall back to registry's resolved path for elevated/SYSTEM apps!
                string bestExe = !string.IsNullOrWhiteSpace(hit.Path) ? hit.Path : resolvedExe;
                string tip = (sk.GetValue("InitialTooltip") as string ?? "").Trim().Split('\n', '\r')[0].Trim();
                if (!candidates.TryGetValue(procName, out var prev) ||
                    (string.IsNullOrWhiteSpace(prev.Tip) && !string.IsNullOrWhiteSpace(tip)) ||
                    (!File.Exists(prev.Exe) && File.Exists(bestExe)))
                {
                    candidates[procName] = (
                        hit.Pid,
                        File.Exists(bestExe) ? bestExe : (prev.Exe ?? bestExe),
                        !string.IsNullOrWhiteSpace(tip) ? tip : (prev.Tip ?? ""));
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
            string iconSrc = ResolveIconSource(info.Pid, info.Exe);

            items.Add(new TrayAppItem
            {
                Name = title,
                Subtitle = procName,
                ProcessName = procName,
                ExePath = info.Exe,
                IconUri = iconSrc,
                ProcessId = info.Pid,
                IsLiveWin32Tray = false,
                Icon = ExtractExeIcon(iconSrc, 24) ?? ExtractExeIcon(info.Exe, 24)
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
            "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}" => Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            "{F38BF404-1D43-42F2-9305-67DE0B28FC23}" => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}" => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "{62AB5D82-FDC1-4DC3-A9DD-070D1D495D97}" => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "{5E6C858F-0E22-4760-9AFE-EA3317B67173}" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "{F7F1ED05-9F6D-47A2-AAAE-29D317C6F066}" => Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            "{DE974D24-D9C6-4D3E-BF91-F4455120B917}" => Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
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

    private static Bitmap? ExtractBitmapFromExe(string path) => ExtractExeIcon(path, 24);

    private static string QueryProcessAumid(uint pid)
    {
        if (pid == 0) return "";
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            uint len = 256;
            var sb = new StringBuilder(256);
            return GetApplicationUserModelId(h, ref len, sb) == 0 && len > 1 ? sb.ToString() : "";
        }
        catch { return ""; }
        finally { CloseHandle(h); }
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

    [StructLayout(LayoutKind.Sequential)] private struct SIZE_STRUCT { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAP_STRUCT { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER_DIB { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE_STRUCT size, uint flags, out IntPtr phbm); }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, in Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint applicationUserModelIdLength, [Out] StringBuilder applicationUserModelId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIconsW(string szFileName, int nIconIndex, int cxIcon, int cyIcon, [Out] IntPtr[] phicon, [Out] uint[] piconid, uint nIcons, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObjectBitmap(IntPtr hObj, int cbBuffer, out BITMAP_STRUCT lpvObject);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFOHEADER_DIB lpbmi, uint usage);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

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
    [StructLayout(LayoutKind.Sequential)] private struct RECT_WIN { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT_WIN lpRect);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint dwProcessId);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);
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
