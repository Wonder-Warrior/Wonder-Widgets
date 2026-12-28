using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace WonderDockAddon;

/// <summary>
/// Tracks live Windows top-level applications, imports Windows pinned taskbar apps,
/// extracts and caches crisp application icons, activates/minimizes/cycles windows,
/// and optionally hides/restores the native Windows taskbar cleanly.
/// </summary>
internal sealed class DockWindowTracker : IDisposable
{
    private readonly Dictionary<string, Bitmap> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, string> _pidPathCache = new();
    private bool _taskbarHiddenByUs;
    private readonly Dictionary<string, int> _cycleIndex = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "DV2ControlHost", "MsgrIMEWindowClass",
        "SysShadow", "Button", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
        "ForegroundStaging", "ApplicationManager_DesktopShellWindow", "MultitaskingViewFrame",
        "Xaml_WindowedPopupClass", "EdgeUiInputTopWndClass",
        "DiscordDesktopOverlayInputTrap", "Electron_NotifyIconHostWindow"
    };

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "TextInputHost", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost",
        "LockApp", "ScreenClippingHost", "WonderWidgets"
    };

    public sealed record StartMenuAppEntry(string Name, string ShortcutPath, string ResolvedExe, string ProcessName);

    /// <summary>
    /// Scans all installed applications: Start Menu shortcuts, shell:AppsFolder (all Microsoft Store /
    /// UWP / MSIX / PWA / Win32 apps registered with Windows 11 Start), and Desktop shortcuts.
    /// </summary>
    public static List<StartMenuAppEntry> ScanStartMenuApps()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<StartMenuAppEntry>();

        static bool IsJunkEntry(string name, string target)
        {
            string lower = name.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(lower)) return true;
            if (lower.Contains("uninstall") || lower.Contains("readme") || lower.Contains("license") ||
                lower.Contains("website") || lower.Contains("manual") || lower.Contains("safe mode") ||
                lower.StartsWith("about ") || lower.StartsWith("visit ") || lower.EndsWith(" help") ||
                lower == "help" || lower == "get help")
                return true;
            if (!string.IsNullOrWhiteSpace(target))
            {
                string tl = target.Trim().ToLowerInvariant();
                if (tl.StartsWith("http://") || tl.StartsWith("https://") ||
                    tl.EndsWith(".chm") || tl.EndsWith(".txt") || tl.EndsWith(".pdf") ||
                    tl.Contains("unins000.exe") || tl.Contains("uninstall.exe"))
                    return true;
            }
            return false;
        }

        static void TryAddUrlShortcut(string urlFile, HashSet<string> seenSet, List<StartMenuAppEntry> dest)
        {
            try
            {
                string name = Path.GetFileNameWithoutExtension(urlFile);
                if (IsJunkEntry(name, "")) return;
                string url = "";
                string iconFile = "";
                foreach (var rawLine in File.ReadLines(urlFile))
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                        url = line[4..].Trim();
                    else if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                        iconFile = line[9..].Trim();
                }
                if (string.IsNullOrWhiteSpace(url)) return;
                // Only include native protocol game/app launchers (steam://, epic, uplay, etc.), skip web links
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return;
                if (!seenSet.Add(name)) return;
                dest.Add(new StartMenuAppEntry(name, urlFile, iconFile, GuessProcessName(name)));
            }
            catch { }
        }

        // 1. Start Menu .lnk & game .url shortcuts (recursive)
        string[] recursiveRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
        ];

        foreach (string root in recursiveRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (string lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(lnk);
                    string target = ResolveShortcutTarget(lnk);
                    if (IsJunkEntry(name, target)) continue;
                    if (!seen.Add(name)) continue;

                    string proc = !string.IsNullOrWhiteSpace(target)
                        ? Path.GetFileNameWithoutExtension(target)
                        : GuessProcessName(name);
                    entries.Add(new StartMenuAppEntry(name, lnk, target, proc));
                }
                foreach (string urlFile in Directory.EnumerateFiles(root, "*.url", SearchOption.AllDirectories))
                    TryAddUrlShortcut(urlFile, seen, entries);
            }
            catch { }
        }

        // 2. Windows 11 shell:AppsFolder (finds ALL Microsoft Store / UWP / MSIX / PWA / Steam / NVIDIA / AMD apps)
        foreach (var (name, parsingPath) in EnumerateShellAppsFolder())
        {
            if (IsJunkEntry(name, parsingPath)) continue;
            if (!seen.Add(name)) continue;

            bool isExe = !string.IsNullOrWhiteSpace(parsingPath) &&
                         parsingPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                         File.Exists(parsingPath);
            string launch = isExe ? parsingPath : $"shell:AppsFolder\\{parsingPath}";
            string resolved = isExe ? parsingPath : "";
            string proc = isExe ? Path.GetFileNameWithoutExtension(parsingPath) : GuessProcessName(name);
            entries.Add(new StartMenuAppEntry(name, launch, resolved, proc));
        }

        // 3. Desktop .lnk & game .url shortcuts (top-level only, catches portable apps & games not in Start Menu)
        string[] desktopRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        ];

        foreach (string root in desktopRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (string lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileNameWithoutExtension(lnk);
                    string target = ResolveShortcutTarget(lnk);
                    if (IsJunkEntry(name, target)) continue;
                    if (!seen.Add(name)) continue;

                    string proc = !string.IsNullOrWhiteSpace(target)
                        ? Path.GetFileNameWithoutExtension(target)
                        : GuessProcessName(name);
                    entries.Add(new StartMenuAppEntry(name, lnk, target, proc));
                }
                foreach (string urlFile in Directory.EnumerateFiles(root, "*.url", SearchOption.TopDirectoryOnly))
                    TryAddUrlShortcut(urlFile, seen, entries);
            }
            catch { }
        }

        entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return entries;
    }

    private static List<(string Name, string ParsingPath)> EnumerateShellAppsFolder()
    {
        var results = new List<(string Name, string ParsingPath)>();
        var thread = new Thread(() =>
        {
            IShellItem? folder = null;
            IEnumShellItems? enumerator = null;
            try
            {
                Guid iidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
                Guid bhidEnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
                Guid iidEnumShellItems = new("70629033-e363-4a28-a567-0db78006e6d7");

                if (SHCreateItemFromParsingNameShell("shell:AppsFolder", IntPtr.Zero, in iidShellItem, out folder) != 0 || folder == null)
                    return;
                if (folder.BindToHandler(IntPtr.Zero, in bhidEnumItems, in iidEnumShellItems, out object? enumObj) != 0 ||
                    enumObj is not IEnumShellItems enumIt)
                    return;
                enumerator = enumIt;

                while (enumerator.Next(1, out IShellItem? child, out uint fetched) == 0 && fetched == 1 && child != null)
                {
                    try
                    {
                        if (child.GetDisplayName(0x00000000 /* SIGDN_NORMALDISPLAY */, out string? name) == 0 &&
                            child.GetDisplayName(0x80018001 /* SIGDN_PARENTRELATIVEPARSING */, out string? parsing) == 0 &&
                            !string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(parsing))
                        {
                            results.Add((name.Trim(), parsing.Trim()));
                        }
                    }
                    catch { }
                    finally
                    {
                        Marshal.ReleaseComObject(child);
                    }
                }
            }
            catch { }
            finally
            {
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
                if (folder != null) Marshal.ReleaseComObject(folder);
            }
        })
        { IsBackground = true, Name = "WonderDock.AppsFolderScan" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(2500);
        return results;
    }

    /// <summary>Imports the user's current Windows Taskbar pinned shortcuts on first run.</summary>
    public static List<DockPinnedApp> ImportWindowsTaskbarPins()
    {
        var result = new List<DockPinnedApp>();
        try
        {
            string pinnedDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

            if (Directory.Exists(pinnedDir))
            {
                foreach (var lnk in Directory.GetFiles(pinnedDir, "*.lnk").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string name = Path.GetFileNameWithoutExtension(lnk);
                    string resolved = ResolveShortcutTarget(lnk);
                    string proc = !string.IsNullOrWhiteSpace(resolved)
                        ? Path.GetFileNameWithoutExtension(resolved)
                        : GuessProcessName(name);

                    result.Add(new DockPinnedApp
                    {
                        Name = name,
                        TargetPath = lnk,
                        ProcessName = proc,
                        IconPath = !string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved) ? resolved : lnk
                    });
                }
            }
        }
        catch { }

        if (result.Count == 0)
        {
            result.Add(new DockPinnedApp
            {
                Name = "File Explorer",
                TargetPath = "explorer.exe",
                ProcessName = "explorer",
                IconPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")
            });
        }

        return result;
    }

    private static string GuessProcessName(string displayName)
    {
        string lower = displayName.Trim().ToLowerInvariant();
        if (lower.Contains("explorer")) return "explorer";
        if (lower.Contains("chrome")) return "chrome";
        if (lower.Contains("edge")) return "msedge";
        if (lower.Contains("firefox")) return "firefox";
        if (lower.Contains("visual studio code") || lower == "vs code") return "Code";
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("discord")) return "Discord";
        if (lower.Contains("terminal")) return "WindowsTerminal";
        return displayName.Replace(" ", "");
    }

    /// <summary>Lightweight ShellLink (.lnk) target resolver via COM IShellLinkW (zero external references).</summary>
    public static string ResolveShortcutTarget(string lnkPath)
    {
        if (!File.Exists(lnkPath)) return "";
        IShellLinkW? link = null;
        try
        {
            link = (IShellLinkW)new ShellLinkCom();
            if (link is IPersistFile pf)
            {
                pf.Load(lnkPath, 0);
                var sb = new StringBuilder(520);
                var data = new WIN32_FIND_DATAW();
                link.GetPath(sb, sb.Capacity, ref data, 0);
                string target = sb.ToString().Trim();
                if (!string.IsNullOrEmpty(target))
                    return Environment.ExpandEnvironmentVariables(target);
            }
        }
        catch { }
        finally
        {
            if (link != null) try { Marshal.ReleaseComObject(link); } catch { }
        }
        return "";
    }

    public static (string IconFile, int IconIndex) ResolveShortcutIconLocation(string lnkPath)
    {
        if (!File.Exists(lnkPath)) return ("", 0);
        IShellLinkW? link = null;
        try
        {
            link = (IShellLinkW)new ShellLinkCom();
            if (link is IPersistFile pf)
            {
                pf.Load(lnkPath, 0);
                var sb = new StringBuilder(520);
                link.GetIconLocation(sb, sb.Capacity, out int idx);
                string raw = sb.ToString().Trim();
                if (!string.IsNullOrEmpty(raw))
                {
                    string expanded = Environment.ExpandEnvironmentVariables(raw).Replace('/', '\\');
                    return (expanded, idx);
                }
            }
        }
        catch { }
        finally
        {
            if (link != null) try { Marshal.ReleaseComObject(link); } catch { }
        }
        return ("", 0);
    }

    public sealed record RunningWindowInfo(
        IntPtr Hwnd, uint Pid, string ProcessName, string GroupKey,
        string ExePath, string LaunchArgs, string IconUri,
        string Title, string DisplayOverride, bool IsFocused, bool IsMinimized);

    private readonly Dictionary<uint, string> _pidAumidCache = new();
    private readonly Dictionary<IntPtr, PwaWindowMeta?> _hwndPwaCache = new();
    private readonly Dictionary<string, string> _pinGroupKeyCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed record PwaWindowMeta(string AppId, string DisplayName, string LaunchExe, string LaunchArgs, string IconPath);

    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "opera", "vivaldi", "arc", "chromium", "thorium",
        "chrome_proxy", "msedge_proxy", "brave_proxy"
    };

    /// <summary>
    /// Computes the stable grouping key for a pinned app so pinned Chromium PWAs (e.g. YouTube.lnk
    /// with --app-id=...) match ONLY their own PWA windows and never collide with the main browser.
    /// </summary>
    public string GetPinGroupKey(DockPinnedApp pin)
    {
        if (!string.IsNullOrWhiteSpace(pin.ProcessName) &&
            pin.ProcessName.StartsWith("pwa:", StringComparison.OrdinalIgnoreCase))
            return pin.ProcessName;

        string cacheKey = $"{pin.TargetPath}|{pin.Arguments}|{pin.ProcessName}";
        if (_pinGroupKeyCache.TryGetValue(cacheKey, out var cached))
            return cached;

        string? appId = ExtractAppIdFromArgs(pin.Arguments);
        if (string.IsNullOrEmpty(appId) && !string.IsNullOrWhiteSpace(pin.TargetPath) &&
            pin.TargetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(pin.TargetPath))
        {
            string lnkArgs = ResolveShortcutArguments(pin.TargetPath);
            appId = ExtractAppIdFromArgs(lnkArgs);
        }

        string key = !string.IsNullOrEmpty(appId) ? $"pwa:{appId}" : (pin.ProcessName ?? "");
        _pinGroupKeyCache[cacheKey] = key;
        return key;
    }

    private static string ResolveShortcutArguments(string lnkPath)
    {
        if (!File.Exists(lnkPath)) return "";
        IShellLinkW? link = null;
        try
        {
            link = (IShellLinkW)new ShellLinkCom();
            if (link is IPersistFile pf)
            {
                pf.Load(lnkPath, 0);
                var sb = new StringBuilder(520);
                link.GetArguments(sb, sb.Capacity);
                return sb.ToString().Trim();
            }
        }
        catch { }
        finally
        {
            if (link != null) try { Marshal.ReleaseComObject(link); } catch { }
        }
        return "";
    }

    private static string? ExtractAppIdFromArgs(string? args)
    {
        if (string.IsNullOrWhiteSpace(args)) return null;
        int idx = args.IndexOf("--app-id=", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        string tail = args[(idx + "--app-id=".Length)..].TrimStart();
        if (tail.Length == 0) return null;
        if (tail[0] == '"')
        {
            int endQ = tail.IndexOf('"', 1);
            return endQ > 1 ? tail[1..endQ].Trim() : tail[1..].Trim();
        }
        int sp = tail.IndexOf(' ');
        return (sp > 0 ? tail[..sp] : tail).Trim();
    }

    private PwaWindowMeta? QueryPwaWindowMetaCached(IntPtr hwnd)
    {
        if (_hwndPwaCache.TryGetValue(hwnd, out var cached))
            return cached;

        PwaWindowMeta? meta = QueryPwaWindowMeta(hwnd);
        _hwndPwaCache[hwnd] = meta;
        return meta;
    }

    private static PwaWindowMeta? QueryPwaWindowMeta(IntPtr hwnd)
    {
        IPropertyStore? store = null;
        try
        {
            Guid iidPropStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
            if (SHGetPropertyStoreForWindow(hwnd, in iidPropStore, out store) != 0 || store == null)
                return null;

            string aumid = GetStoreString(store, PKEY_AppUserModel_ID);
            if (string.IsNullOrWhiteSpace(aumid)) return null;

            int crxIdx = aumid.IndexOf("._crx_", StringComparison.OrdinalIgnoreCase);
            if (crxIdx < 0) return null;

            string appId = aumid[(crxIdx + "._crx_".Length)..].Trim();
            if (string.IsNullOrWhiteSpace(appId)) return null;

            string display = GetStoreString(store, PKEY_AppUserModel_RelaunchDisplayNameResource);
            string relaunchCmd = GetStoreString(store, PKEY_AppUserModel_RelaunchCommand);
            string iconRes = GetStoreString(store, PKEY_AppUserModel_RelaunchIconResource);

            string launchExe = "";
            string launchArgs = "";
            if (!string.IsNullOrWhiteSpace(relaunchCmd))
                SplitCommandLine(relaunchCmd, out launchExe, out launchArgs);

            string iconPath = "";
            if (!string.IsNullOrWhiteSpace(iconRes))
            {
                int comma = iconRes.LastIndexOf(',');
                string cand = Environment.ExpandEnvironmentVariables((comma > 0 ? iconRes[..comma] : iconRes).Trim().Trim('"'));
                if (File.Exists(cand)) iconPath = cand;
            }
            var (foundIcon, fullAppId) = FindChromiumWebAppIcon(appId, launchArgs);
            if (string.IsNullOrWhiteSpace(iconPath))
                iconPath = foundIcon;
            if (!string.IsNullOrWhiteSpace(fullAppId))
                appId = fullAppId;

            return new PwaWindowMeta(appId, display, launchExe, launchArgs, iconPath);
        }
        catch { return null; }
        finally
        {
            if (store != null) try { Marshal.ReleaseComObject(store); } catch { }
        }
    }

    private static (string IconPath, string FullAppId) FindChromiumWebAppIcon(string appId, string launchArgs)
    {
        try
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localApp)) return ("", "");

            string profile = "Default";
            int pIdx = launchArgs.IndexOf("--profile-directory=", StringComparison.OrdinalIgnoreCase);
            if (pIdx >= 0)
            {
                string tail = launchArgs[(pIdx + "--profile-directory=".Length)..].TrimStart();
                if (tail.StartsWith('"'))
                {
                    int endQ = tail.IndexOf('"', 1);
                    if (endQ > 1) profile = tail[1..endQ];
                }
                else
                {
                    int sp = tail.IndexOf(' ');
                    profile = sp > 0 ? tail[..sp] : tail;
                }
            }

            string[] userDataRoots =
            [
                Path.Combine(localApp, @"Google\Chrome\User Data"),
                Path.Combine(localApp, @"Microsoft\Edge\User Data"),
                Path.Combine(localApp, @"BraveSoftware\Brave-Browser\User Data")
            ];

            bool MatchCrxDir(string dirName, out string matchedId)
            {
                matchedId = "";
                if (!dirName.StartsWith("_crx_", StringComparison.OrdinalIgnoreCase)) return false;
                string id = dirName[5..];
                if (id.Equals(appId, StringComparison.OrdinalIgnoreCase))
                {
                    matchedId = id;
                    return true;
                }
                // Chrome abbreviates 32-char CRX AppIds in AUMIDs to 26 chars (first 10 + last 16)
                if (appId.Length >= 20 && id.Length > appId.Length &&
                    id.StartsWith(appId[..10], StringComparison.OrdinalIgnoreCase) &&
                    id.EndsWith(appId[^10..], StringComparison.OrdinalIgnoreCase))
                {
                    matchedId = id;
                    return true;
                }
                return false;
            }

            string? TryProfileWebApps(string profPath, out string resolvedId)
            {
                resolvedId = "";
                string webApps = Path.Combine(profPath, "Web Applications");
                if (!Directory.Exists(webApps)) return null;

                string exactDir = Path.Combine(webApps, $"_crx_{appId}");
                if (Directory.Exists(exactDir))
                {
                    var ico = Directory.EnumerateFiles(exactDir, "*.ico").FirstOrDefault();
                    if (!string.IsNullOrEmpty(ico)) { resolvedId = appId; return ico; }
                }

                foreach (string dir in Directory.EnumerateDirectories(webApps, "_crx_*"))
                {
                    string dirName = Path.GetFileName(dir);
                    if (MatchCrxDir(dirName, out string fullId))
                    {
                        var ico = Directory.EnumerateFiles(dir, "*.ico").FirstOrDefault();
                        if (!string.IsNullOrEmpty(ico)) { resolvedId = fullId; return ico; }
                    }
                }
                return null;
            }

            foreach (string root in userDataRoots)
            {
                if (!Directory.Exists(root)) continue;
                string directProf = Path.Combine(root, profile);
                if (Directory.Exists(directProf))
                {
                    var hit = TryProfileWebApps(directProf, out string fullId);
                    if (!string.IsNullOrEmpty(hit)) return (hit, fullId);
                }
                foreach (string profDir in Directory.EnumerateDirectories(root, "Profile *"))
                {
                    var hit = TryProfileWebApps(profDir, out string fullId);
                    if (!string.IsNullOrEmpty(hit)) return (hit, fullId);
                }
            }
        }
        catch { }
        return ("", "");
    }

    private static void SplitCommandLine(string cmd, out string exe, out string args)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith('"'))
        {
            int endQ = cmd.IndexOf('"', 1);
            if (endQ > 1)
            {
                exe = cmd[1..endQ].Trim();
                args = cmd[(endQ + 1)..].Trim();
                return;
            }
        }
        int sp = cmd.IndexOf(' ');
        if (sp > 0) { exe = cmd[..sp].Trim(); args = cmd[(sp + 1)..].Trim(); }
        else { exe = cmd; args = ""; }
    }

    private static string GetStoreString(IPropertyStore store, PROPERTYKEY key)
    {
        var pv = new PROPVARIANT();
        try
        {
            if (store.GetValue(in key, out pv) == 0 && pv.vt == 31 /* VT_LPWSTR */ && pv.ptr != IntPtr.Zero)
                return Marshal.PtrToStringUni(pv.ptr) ?? "";
        }
        catch { }
        finally
        {
            PropVariantClear(ref pv);
        }
        return "";
    }

    private string QueryProcessAumidCached(uint pid)
    {
        if (_pidAumidCache.TryGetValue(pid, out var cached)) return cached;
        string aumid = "";
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                uint len = 256;
                var sb = new StringBuilder(256);
                if (GetApplicationUserModelId(h, ref len, sb) == 0 && len > 1)
                    aumid = sb.ToString();
            }
            catch { }
            finally { CloseHandle(h); }
        }
        _pidAumidCache[pid] = aumid;
        return aumid;
    }

    private static string ResolveElevatedSystemExe(string procName)
    {
        if (string.IsNullOrWhiteSpace(procName)) return "";
        string sys32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), procName + ".exe");
        if (File.Exists(sys32)) return sys32;
        string winDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), procName + ".exe");
        if (File.Exists(winDir)) return winDir;
        return "";
    }

    public List<RunningWindowInfo> SnapshotRunningWindows(IntPtr ignoreSelfHwnd)
    {
        var list = new List<RunningWindowInfo>(16);
        IntPtr fg = GetForegroundWindow();
        var seenPids = new HashSet<uint>();

        EnumWindows((hwnd, _) =>
        {
            if (hwnd == ignoreSelfHwnd || !IsWindowVisible(hwnd)) return true;

            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOOLWINDOW) != 0) return true;
            if ((ex & 0x00000020L /* WS_EX_TRANSPARENT */) != 0) return true;
            if ((ex & WS_EX_NOACTIVATE) != 0 && (ex & WS_EX_APPWINDOW) == 0) return true;
            if ((ex & WS_EX_APPWINDOW) == 0 && GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
            // Globally ignore borderless topmost overlays/HUDs (not real app windows)
            if ((ex & 0x00000008L /* WS_EX_TOPMOST */) != 0 &&
                (GetWindowLongPtr(hwnd, -16 /* GWL_STYLE */).ToInt64() & 0x00C00000L /* WS_CAPTION */) == 0)
                return true;

            bool iconic = IsIconic(hwnd);
            if (!iconic && IsCloaked(hwnd)) return true;

            string cls = GetClassNameStr(hwnd);
            if (IgnoredClasses.Contains(cls)) return true;

            string title = GetWindowTitleStr(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return true;

            // Handle UWP ApplicationFrameHost -> resolve real hosted app PID
            string exePath = QueryProcessPathCached(pid);
            string procName = string.IsNullOrEmpty(exePath) ? "" : Path.GetFileNameWithoutExtension(exePath);

            if (procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                uint realPid = FindHostedUwpPid(hwnd, pid);
                if (realPid != 0)
                {
                    pid = realPid;
                    exePath = QueryProcessPathCached(pid);
                    procName = string.IsNullOrEmpty(exePath) ? "" : Path.GetFileNameWithoutExtension(exePath);
                }
            }

            // Elevated / PPL processes (e.g. Task Manager): QueryFullProcessImageName can fail; fall back cleanly!
            if (string.IsNullOrEmpty(procName))
            {
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    procName = p.ProcessName;
                    if (string.IsNullOrEmpty(exePath))
                        exePath = ResolveElevatedSystemExe(procName);
                }
                catch { }
            }

            if (string.IsNullOrEmpty(procName) || IgnoredProcesses.Contains(procName))
            {
                // Allow WonderWidgets Dashboard window itself to appear on dock, just not desktop widget overlays
                if (!(procName.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase) && title.Equals("Wonder Widgets", StringComparison.Ordinal)))
                    return true;
            }

            // Skip tiny phantom helper windows (unless minimized)
            if (!iconic && GetWindowRect(hwnd, out var rc))
            {
                if ((rc.Right - rc.Left) < 80 || (rc.Bottom - rc.Top) < 50) return true;
            }

            // Prefer shell:AppsFolder\<AUMID> for MSIX / Store / WindowsApps / SystemApps (e.g. Windows Settings!)
            string groupKey = procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
                ? $"uwp:{title}"
                : procName;
            string launchExe = exePath;
            string launchArgs = "";
            string displayOverride = procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ? title : "";
            string iconUri = exePath;

            if (BrowserProcesses.Contains(procName))
            {
                var pwa = QueryPwaWindowMetaCached(hwnd);
                if (pwa != null)
                {
                    groupKey = $"pwa:{pwa.AppId}";
                    if (!string.IsNullOrWhiteSpace(pwa.DisplayName)) displayOverride = pwa.DisplayName;
                    if (!string.IsNullOrWhiteSpace(pwa.LaunchExe))
                    {
                        launchExe = pwa.LaunchExe;
                        launchArgs = pwa.LaunchArgs;
                    }
                    // Prefer the PWA's own .ico; if unavailable, pass empty so ExtractWindowIcon pulls the live PWA window icon (never Chrome's!)
                    iconUri = !string.IsNullOrWhiteSpace(pwa.IconPath) ? pwa.IconPath : "";
                }
            }
            else if (string.IsNullOrEmpty(exePath) ||
                exePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) ||
                exePath.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase))
            {
                string aumid = QueryProcessAumidCached(pid);
                if (!string.IsNullOrWhiteSpace(aumid))
                    iconUri = $"shell:AppsFolder\\{aumid}";
            }

            seenPids.Add(pid);
            list.Add(new RunningWindowInfo(hwnd, pid, procName, groupKey, launchExe, launchArgs, iconUri, title, displayOverride, hwnd == fg, iconic));
            return true;
        }, IntPtr.Zero);

        // Prune dead PIDs & closed HWNDs from caches periodically
        if (_hwndPwaCache.Count > 48)
        {
            var aliveHwnds = new HashSet<IntPtr>(list.Select(w => w.Hwnd));
            foreach (var h in _hwndPwaCache.Keys.Where(h => !aliveHwnds.Contains(h)).ToList())
                _hwndPwaCache.Remove(h);
        }

        // Prune dead PIDs from caches periodically
        if (_pidPathCache.Count > 64)
        {
            foreach (var k in _pidPathCache.Keys.Where(k => !seenPids.Contains(k)).ToList())
                _pidPathCache.Remove(k);
        }
        if (_pidAumidCache.Count > 64)
        {
            foreach (var k in _pidAumidCache.Keys.Where(k => !seenPids.Contains(k)).ToList())
                _pidAumidCache.Remove(k);
        }

        return list;
    }

    private static uint FindHostedUwpPid(IntPtr frameHwnd, uint hostPid)
    {
        uint found = 0;
        EnumChildWindows(frameHwnd, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint cpid);
            if (cpid != 0 && cpid != hostPid)
            {
                found = cpid;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public bool IsAnyWindowOverlappingEdge(IntPtr ignoreSelfHwnd, Rectangle edgeBand)
    {
        bool overlaps = false;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == ignoreSelfHwnd || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return true;
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return true;

            string cls = GetClassNameStr(hwnd);
            if (IgnoredClasses.Contains(cls)) return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            string exePath = pid != 0 ? QueryProcessPathCached(pid) : "";
            string proc = string.IsNullOrEmpty(exePath) ? "" : Path.GetFileNameWithoutExtension(exePath);
            if (proc.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase))
            {
                string title = GetWindowTitleStr(hwnd);
                if (!title.Equals("Wonder Widgets", StringComparison.Ordinal)) return true;
            }

            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT rc, Marshal.SizeOf<RECT>()) != 0)
            {
                if (!GetWindowRect(hwnd, out rc)) return true;
            }

            var wr = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            if (wr.Width < 120 || wr.Height < 80) return true;
            if (wr.IntersectsWith(edgeBand))
            {
                overlaps = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return overlaps;
    }

    public Bitmap GetOrExtractIcon(string cacheKey, string? filePath, IntPtr hwnd, string fallbackLabel)
    {
        if (_iconCache.TryGetValue(cacheKey, out var cached))
            return cached;

        if (_iconCache.Count >= 128)
        {
            foreach (var oldKey in _iconCache.Keys.Take(24).ToList())
            {
                _iconCache[oldKey].Dispose();
                _iconCache.Remove(oldKey);
            }
        }

        var bmp = ExtractIconCore(filePath, null, hwnd, fallbackLabel, 96);
        _iconCache[cacheKey] = bmp;
        return bmp;
    }

    /// <summary>
    /// Standalone extractor for transient Start Menu icons so scrolling 160+ installed apps
    /// never pollutes or evicts the Dock's live icon cache.
    /// </summary>
    public Bitmap ExtractIconBitmapStandalone(string? primaryPath, string? fallbackPath, string fallbackLabel, int targetSize = 48) =>
        ExtractIconCore(primaryPath, fallbackPath, IntPtr.Zero, fallbackLabel, targetSize);

    private static Bitmap ExtractIconCore(string? filePath, string? fallbackPath, IntPtr hwnd, string fallbackLabel, int targetSize)
    {
        Bitmap? bmp = TryExtractFromAnySource(filePath, targetSize);
        if (bmp == null && !string.IsNullOrWhiteSpace(fallbackPath) && !fallbackPath.Equals(filePath, StringComparison.OrdinalIgnoreCase))
            bmp = TryExtractFromAnySource(fallbackPath, targetSize);

        // Live window icon handle (WM_GETICON / GCLP_HICON)
        if (bmp == null && hwnd != IntPtr.Zero && IsWindow(hwnd))
            bmp = ExtractWindowIcon(hwnd, targetSize);

        return bmp ?? CreateFallbackMonogram(fallbackLabel);
    }

    private static Bitmap? TryExtractFromAnySource(string? filePath, int targetSize)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        string normalized = filePath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            ? filePath
            : Environment.ExpandEnvironmentVariables(filePath).Replace('/', '\\');

        // 1. Direct image or .ico file
        if (File.Exists(normalized))
        {
            if (normalized.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                normalized.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                normalized.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
            {
                try { using var raw = new Bitmap(normalized); return ResizeToIconBitmap(raw, targetSize); }
                catch { }
            }
            if (normalized.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                var icoBmp = ExtractFromExplicitIconLocation(normalized, 0, targetSize);
                if (icoBmp != null) return icoBmp;
            }
        }

        // 2. Steam / Epic .url game shortcuts (parse IconFile= & IconIndex=)
        if (normalized.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && File.Exists(normalized))
        {
            try
            {
                string iconFile = "";
                int iconIndex = 0;
                foreach (var rawLine in File.ReadLines(normalized))
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                        iconFile = Environment.ExpandEnvironmentVariables(line[9..].Trim()).Replace('/', '\\');
                    else if (line.StartsWith("IconIndex=", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(line[10..].Trim(), out iconIndex);
                }
                if (!string.IsNullOrWhiteSpace(iconFile))
                {
                    var fromUrl = ExtractFromExplicitIconLocation(iconFile, iconIndex, targetSize)
                               ?? (File.Exists(iconFile) ? ExtractShellIcon(iconFile, targetSize) : null);
                    if (fromUrl != null) return fromUrl;
                }
            }
            catch { }
            return ExtractShellIcon(normalized, targetSize);
        }

        // 3. shell:AppsFolder URI
        if (normalized.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return ExtractShellIcon(normalized, targetSize);

        // 4. .lnk shortcut: honor custom IconLocation (e.g. YouTube.ico, VALORANT.ico, imageres.dll,-114) FIRST!
        if (normalized.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(normalized))
        {
            var (icoLoc, icoIdx) = ResolveShortcutIconLocation(normalized);
            if (!string.IsNullOrWhiteSpace(icoLoc) && File.Exists(icoLoc))
            {
                var explicitBmp = ExtractFromExplicitIconLocation(icoLoc, icoIdx, targetSize);
                if (explicitBmp != null) return explicitBmp;
            }

            var lnkBmp = ExtractShellIcon(normalized, targetSize);
            if (lnkBmp != null) return lnkBmp;

            string resolved = ResolveShortcutTarget(normalized);
            if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
                return ExtractShellIcon(resolved, targetSize);
            return null;
        }

        // 5. Regular .exe / .dll / file
        if (File.Exists(normalized))
            return ExtractShellIcon(normalized, targetSize);

        return null;
    }

    private static Bitmap? ExtractFromExplicitIconLocation(string iconFile, int iconIndex, int targetSize)
    {
        if (string.IsNullOrWhiteSpace(iconFile) || !File.Exists(iconFile)) return null;
        try
        {
            if (iconFile.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                // Decode the highest-resolution frame (e.g. 256x256 lossless PNG) directly from the ICO
                // so multi-size .ico files (like Chrome PWAs starting at 8x8) NEVER upscale a blurry tiny frame!
                var hiRes = DecodeLargestIcoFrame(iconFile, targetSize);
                if (hiRes != null) return hiRes;

                try
                {
                    using var ico = new Icon(iconFile, new Size(256, 256));
                    using var raw = ico.ToBitmap();
                    return ResizeToIconBitmap(raw, targetSize);
                }
                catch
                {
                    using var ico = new Icon(iconFile);
                    using var raw = ico.ToBitmap();
                    return ResizeToIconBitmap(raw, targetSize);
                }
            }

            if (iconFile.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                iconFile.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
            {
                using var raw = new Bitmap(iconFile);
                return ResizeToIconBitmap(raw, targetSize);
            }

            // DLL / EXE resource icon at explicit index (supports negative resource IDs like imageres.dll,-114!)
            foreach (int dim in new[] { 128, 64, 48, 32 })
            {
                var hIcons = new IntPtr[1];
                var ids = new uint[1];
                uint got = PrivateExtractIconsW(iconFile, iconIndex, dim, dim, hIcons, ids, 1, 0);
                if (got > 0 && hIcons[0] != IntPtr.Zero)
                {
                    try
                    {
                        using var ico = Icon.FromHandle(hIcons[0]);
                        using var raw = ico.ToBitmap();
                        return ResizeToIconBitmap(raw, targetSize);
                    }
                    finally { DestroyIcon(hIcons[0]); }
                }
            }
        }
        catch { }
        return null;
    }

    private static Bitmap? DecodeLargestIcoFrame(string icoPath, int targetSize)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(icoPath);
            if (bytes.Length < 22 || BitConverter.ToUInt16(bytes, 0) != 0 || BitConverter.ToUInt16(bytes, 2) != 1)
                return null;
            int count = BitConverter.ToUInt16(bytes, 4);
            if (count <= 0 || bytes.Length < 6 + count * 16) return null;

            int bestArea = -1;
            int bestSize = 0;
            int bestOffset = 0;
            int bestW = 0, bestH = 0;

            for (int i = 0; i < count; i++)
            {
                int off = 6 + i * 16;
                int w = bytes[off] == 0 ? 256 : bytes[off];
                int h = bytes[off + 1] == 0 ? 256 : bytes[off + 1];
                int bpp = BitConverter.ToUInt16(bytes, off + 6);
                int dataSize = (int)BitConverter.ToUInt32(bytes, off + 8);
                int dataOff = (int)BitConverter.ToUInt32(bytes, off + 12);
                if (dataOff <= 0 || dataSize <= 8 || dataOff + dataSize > bytes.Length) continue;

                int score = w * h * 100 + bpp;
                if (score > bestArea)
                {
                    bestArea = score;
                    bestSize = dataSize;
                    bestOffset = dataOff;
                    bestW = w;
                    bestH = h;
                }
            }

            if (bestOffset <= 0) return null;

            // PNG-compressed ICO frame (256x256 lossless ARGB)
            if (bestSize >= 8 && bytes[bestOffset] == 0x89 && bytes[bestOffset + 1] == 0x50 &&
                bytes[bestOffset + 2] == 0x4E && bytes[bestOffset + 3] == 0x47)
            {
                using var ms = new MemoryStream(bytes, bestOffset, bestSize, writable: false);
                using var raw = new Bitmap(ms);
                return ResizeToIconBitmap(raw, targetSize);
            }

            // Uncompressed DIB ICO frame -> wrap in Icon(ms, w, h)
            using var singleIco = new MemoryStream(22 + bestSize);
            using (var bw = new BinaryWriter(singleIco, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                bw.Write((ushort)0);
                bw.Write((ushort)1);
                bw.Write((ushort)1);
                bw.Write((byte)(bestW >= 256 ? 0 : bestW));
                bw.Write((byte)(bestH >= 256 ? 0 : bestH));
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((ushort)1);
                bw.Write((ushort)32);
                bw.Write((uint)bestSize);
                bw.Write((uint)22);
                bw.Write(bytes, bestOffset, bestSize);
            }
            singleIco.Position = 0;
            using var ico = new Icon(singleIco, new Size(bestW, bestH));
            using var bmpRaw = ico.ToBitmap();
            return ResizeToIconBitmap(bmpRaw, targetSize);
        }
        catch { return null; }
    }

    public void InvalidateIconCache()
    {
        foreach (var b in _iconCache.Values) b.Dispose();
        _iconCache.Clear();
    }

    private static Bitmap? ExtractShellIcon(string path, int targetSize = 96)
    {
        // 1. Primary: IShellItemImageFactory (128px first, 48px fallback, plus opaque fallback so legacy apps never drop!)
        bool isShellUri = path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
        try
        {
            Guid iidFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, in iidFactory, out IShellItemImageFactory? factory) == 0 && factory != null)
            {
                IntPtr hBmp = IntPtr.Zero;
                try
                {
                    (int dim, uint fl, bool allowOpaque)[] attempts = isShellUri
                        ? [(128, 0x00000004u | 0x00000001u, false), (128, 0x00000001u, true), (64, 0x00000001u, true), (48, 0x00000000u, true)]
                        : [(128, 0x00000004u | 0x00000001u, false), (48, 0x00000004u | 0x00000001u, false), (48, 0x00000004u | 0x00000001u, true)];

                    foreach (var (dim, fl, allowOpaque) in attempts)
                    {
                        if (hBmp != IntPtr.Zero) { DeleteObject(hBmp); hBmp = IntPtr.Zero; }
                        var sz = new SIZE_STRUCT { cx = dim, cy = dim };
                        if (factory.GetImage(sz, fl, out hBmp) == 0 && hBmp != IntPtr.Zero)
                        {
                            using var raw = BitmapFromHBitmapWithAlpha(hBmp, allowOpaque);
                            if (raw != null && (dim <= 64 || !IsTinyCornerIcon(raw)))
                                return ResizeToIconBitmap(raw, targetSize);
                        }
                    }
                }
                finally
                {
                    if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                    Marshal.ReleaseComObject(factory);
                }
            }
        }
        catch { }

        if (isShellUri) return null;

        // 2. Fallback: SHGetFileInfo -> SHIL_JUMBO (256px) or SHIL_EXTRALARGE (48px)
        try
        {
            var shfi = new SHFILEINFOW();
            IntPtr res = SHGetFileInfoW(path, 0, ref shfi, (uint)Marshal.SizeOf<SHFILEINFOW>(), SHGFI_SYSICONINDEX);
            if (res != IntPtr.Zero && shfi.iIcon >= 0)
            {
                foreach (int shil in new[] { 4, 2 })
                {
                    Guid iid = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
                    if (SHGetImageList(shil, ref iid, out IImageList? imgList) == 0 && imgList != null)
                    {
                        IntPtr hIcon = IntPtr.Zero;
                        try
                        {
                            if (imgList.GetIcon(shfi.iIcon, 0x00000001 /* ILD_TRANSPARENT */, out hIcon) == 0 && hIcon != IntPtr.Zero)
                            {
                                using var ico = Icon.FromHandle(hIcon);
                                using var raw = ico.ToBitmap();
                                if (shil == 4 && IsTinyCornerIcon(raw))
                                    continue;
                                return ResizeToIconBitmap(raw, targetSize);
                            }
                        }
                        finally
                        {
                            if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
                            Marshal.ReleaseComObject(imgList);
                        }
                    }
                }
            }
        }
        catch { }

        // 3. Direct PE resource icon extraction
        var peBmp = ExtractFromExplicitIconLocation(path, 0, targetSize);
        if (peBmp != null) return peBmp;

        try
        {
            using var ico = Icon.ExtractAssociatedIcon(path);
            if (ico != null)
            {
                using var raw = ico.ToBitmap();
                return ResizeToIconBitmap(raw, targetSize);
            }
        }
        catch { }
        return null;
    }

    private static Bitmap? BitmapFromHBitmapWithAlpha(IntPtr hBitmap, bool allowOpaqueFallback = false)
    {
        if (hBitmap == IntPtr.Zero) return null;
        try
        {
            if (GetObjectBitmap(hBitmap, Marshal.SizeOf<BITMAP_STRUCT>(), out var bm) == 0 ||
                bm.bmWidth <= 0 || bm.bmHeight <= 0)
                return null;

            int w = bm.bmWidth;
            int h = bm.bmHeight;
            var bmi = new BITMAPINFOHEADER_DIB
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER_DIB>(),
                biWidth = w,
                biHeight = -h, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            };

            byte[] buf = new byte[w * h * 4];
            IntPtr screenDc = GetDC(IntPtr.Zero);
            try
            {
                if (GetDIBits(screenDc, hBitmap, 0, (uint)h, buf, ref bmi, 0) == 0)
                    return null;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }

            // Verify real alpha exists; some UWP/shell tile bitmaps return 0 alpha with valid RGB
            bool hasAlpha = false;
            bool hasNonZeroRgb = false;
            for (int i = 0; i + 3 < buf.Length; i += 4)
            {
                if (buf[i + 3] > 0) hasAlpha = true;
                if (buf[i] > 0 || buf[i + 1] > 0 || buf[i + 2] > 0) hasNonZeroRgb = true;
                if (hasAlpha && hasNonZeroRgb) break;
            }

            if (!hasAlpha)
            {
                if (!allowOpaqueFallback || !hasNonZeroRgb)
                    return null; // Let SHGetImageList / Icon.FromHandle extract with mask instead of solid black!
                for (int i = 3; i < buf.Length; i += 4)
                    buf[i] = 255;
            }

            // Premultiply RGB by Alpha for Format32bppPArgb (exact layered window composition)
            for (int i = 0; i + 3 < buf.Length; i += 4)
            {
                byte a = buf[i + 3];
                if (a == 0)
                {
                    buf[i] = buf[i + 1] = buf[i + 2] = 0;
                }
                else if (a < 255)
                {
                    buf[i]     = (byte)((buf[i] * a + 127) / 255);
                    buf[i + 1] = (byte)((buf[i + 1] * a + 127) / 255);
                    buf[i + 2] = (byte)((buf[i + 2] * a + 127) / 255);
                }
            }

            var dst = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            var rect = new Rectangle(0, 0, w, h);
            var dstData = dst.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                Marshal.Copy(buf, 0, dstData.Scan0, buf.Length);
            }
            finally
            {
                dst.UnlockBits(dstData);
            }
            return dst;
        }
        catch { return null; }
    }

    private static bool IsTinyCornerIcon(Bitmap bmp)
    {
        if (bmp.Width < 128 || bmp.Height < 128) return false;
        // Sample center and lower-right quadrant; if completely transparent, it's an old 32/48px icon in a 256px frame
        int w = bmp.Width, h = bmp.Height;
        for (int y = h / 2; y < h - 16; y += 16)
        {
            for (int x = w / 2; x < w - 16; x += 16)
            {
                if (bmp.GetPixel(x, y).A > 15)
                    return false;
            }
        }
        return true;
    }

    private static Bitmap? ExtractWindowIcon(IntPtr hwnd, int targetSize = 96)
    {
        IntPtr hIcon = IntPtr.Zero;
        SendMessageTimeout(hwnd, WM_GETICON, (IntPtr)2 /* ICON_BIG2 */, IntPtr.Zero, 0x0002, 120, out hIcon);
        if (hIcon == IntPtr.Zero)
            SendMessageTimeout(hwnd, WM_GETICON, (IntPtr)1 /* ICON_BIG */, IntPtr.Zero, 0x0002, 120, out hIcon);
        if (hIcon == IntPtr.Zero)
            hIcon = GetClassLongPtr(hwnd, GCLP_HICON);
        if (hIcon == IntPtr.Zero)
            SendMessageTimeout(hwnd, WM_GETICON, IntPtr.Zero /* ICON_SMALL */, IntPtr.Zero, 0x0002, 120, out hIcon);
        if (hIcon == IntPtr.Zero) return null;

        try
        {
            using var ico = Icon.FromHandle(hIcon);
            using var raw = ico.ToBitmap();
            return ResizeToIconBitmap(raw, targetSize);
        }
        catch { return null; }
    }

    private static Bitmap ResizeToIconBitmap(Bitmap src, int size)
    {
        // 1. Detect & strip Windows 11 dark-framed box wrapping a tiny centered icon (e.g. UWP / PWA / legacy shortcuts)
        Bitmap? strippedPlate = TryStripFramedTinyIcon(src);
        Bitmap work = strippedPlate ?? src;
        try
        {
            // 2. Auto-trim invisible transparent margins so small icons fill the dock uniformly
            Rectangle srcRect = FindVisibleContentBounds(work);
            int contentSpan = Math.Max(srcRect.Width, srcRect.Height);
            float fillFrac = contentSpan / (float)Math.Max(1, Math.Max(work.Width, work.Height));

            if (strippedPlate != null || (fillFrac > 0.05f && fillFrac < 0.88f))
            {
                int dstPad = (int)MathF.Round(size * 0.05f);
                int avail = Math.Max(8, size - dstPad * 2);
                float scale = MathF.Min(avail / (float)srcRect.Width, avail / (float)srcRect.Height);
                int dw = Math.Max(1, (int)MathF.Round(srcRect.Width * scale));
                int dh = Math.Max(1, (int)MathF.Round(srcRect.Height * scale));
                int dx = (size - dw) / 2;
                int dy = (size - dh) / 2;

                var croppedDst = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                using var cg = Graphics.FromImage(croppedDst);
                cg.Clear(Color.Transparent);
                cg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                cg.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                cg.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                cg.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                using var cia = new ImageAttributes();
                cia.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                cg.DrawImage(work, new Rectangle(dx, dy, dw, dh), srcRect.X, srcRect.Y, srcRect.Width, srcRect.Height, GraphicsUnit.Pixel, cia);
                return croppedDst;
            }

            var dst = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(dst);
            g.Clear(Color.Transparent);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
            using var ia = new ImageAttributes();
            ia.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
            g.DrawImage(work, new Rectangle(0, 0, size, size), 0, 0, work.Width, work.Height, GraphicsUnit.Pixel, ia);
            return dst;
        }
        finally
        {
            strippedPlate?.Dispose();
        }
    }

    /// <summary>
    /// Detects shell icons that wrap a tiny centered glyph (&lt;54% of frame) inside a flat dark/neutral
    /// bordered tile plate (common for Windows 11 UWP/PWA/media shortcuts) and extracts the clean glyph.
    /// </summary>
    private static Bitmap? TryStripFramedTinyIcon(Bitmap src)
    {
        int w = src.Width, h = src.Height;
        if (w < 48 || h < 48) return null;

        Bitmap? tmp = null;
        Bitmap target = src;
        if (src.PixelFormat != PixelFormat.Format32bppArgb && src.PixelFormat != PixelFormat.Format32bppPArgb)
        {
            tmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using var tg = Graphics.FromImage(tmp);
            tg.DrawImage(src, 0, 0, w, h);
            target = tmp;
        }

        try
        {
            var data = target.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] buf;
            int stride;
            try
            {
                stride = Math.Abs(data.Stride);
                buf = new byte[stride * h];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            }
            finally { target.UnlockBits(data); }

            // Sample inner ring at 14% inset (inside any 1-4px outer shell border, outside centered glyph)
            int insetX = Math.Max(4, (int)(w * 0.14f));
            int insetY = Math.Max(4, (int)(h * 0.14f));
            int ringTotal = 0, ringTransparent = 0;

            for (int x = insetX; x < w - insetX; x += 2)
            {
                foreach (int y in new[] { insetY, h - 1 - insetY })
                {
                    ringTotal++;
                    if (buf[y * stride + x * 4 + 3] < 32) ringTransparent++;
                }
            }
            for (int y = insetY; y < h - insetY; y += 2)
            {
                foreach (int x in new[] { insetX, w - 1 - insetX })
                {
                    ringTotal++;
                    if (buf[y * stride + x * 4 + 3] < 32) ringTransparent++;
                }
            }

            // CASE A: Windows Shell 1-4px gray border frame around a TRANSPARENT interior with a tiny centered icon!
            if (ringTotal > 0 && ringTransparent >= ringTotal * 0.85f)
            {
                int padXA = Math.Max(6, (int)(w * 0.08f));
                int padYA = Math.Max(6, (int)(h * 0.08f));
                int tMinX = w, tMinY = h, tMaxX = -1, tMaxY = -1;
                for (int y = padYA; y < h - padYA; y++)
                {
                    int row = y * stride;
                    for (int x = padXA; x < w - padXA; x++)
                    {
                        if (buf[row + x * 4 + 3] > 24)
                        {
                            if (x < tMinX) tMinX = x;
                            if (x > tMaxX) tMaxX = x;
                            if (y < tMinY) tMinY = y;
                            if (y > tMaxY) tMaxY = y;
                        }
                    }
                }
                if (tMaxX > tMinX && tMaxY > tMinY)
                {
                    int iw = tMaxX - tMinX + 1;
                    int ih = tMaxY - tMinY + 1;
                    if (iw >= w * 0.08f && ih >= h * 0.08f && iw <= w * 0.72f && ih <= h * 0.72f)
                    {
                        tMinX = Math.Max(padXA, tMinX - 1);
                        tMinY = Math.Max(padYA, tMinY - 1);
                        tMaxX = Math.Min(w - padXA - 1, tMaxX + 1);
                        tMaxY = Math.Min(h - padYA - 1, tMaxY + 1);
                        int cwA = tMaxX - tMinX + 1;
                        int chA = tMaxY - tMinY + 1;
                        var cleanA = new Bitmap(cwA, chA, PixelFormat.Format32bppArgb);
                        var outDataA = cleanA.LockBits(new Rectangle(0, 0, cwA, chA), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            int outStrideA = Math.Abs(outDataA.Stride);
                            byte[] outBufA = new byte[outStrideA * chA];
                            for (int y = 0; y < chA; y++)
                                Buffer.BlockCopy(buf, (tMinY + y) * stride + tMinX * 4, outBufA, y * outStrideA, cwA * 4);
                            Marshal.Copy(outBufA, 0, outDataA.Scan0, outBufA.Length);
                        }
                        finally { cleanA.UnlockBits(outDataA); }
                        return cleanA;
                    }
                }
                return null;
            }

            // CASE B: Opaque flat dark/neutral tile plate wrapping a tiny centered icon
            int refOff = insetY * stride + insetX * 4;
            byte refB = buf[refOff], refG = buf[refOff + 1], refR = buf[refOff + 2], refA = buf[refOff + 3];
            if (refA < 100) return null;

            int maxC = Math.Max(refR, Math.Max(refG, refB));
            int minC = Math.Min(refR, Math.Min(refG, refB));
            if (maxC - minC > 24 || maxC > 90) return null;

            ringTotal = 0;
            int ringMatch = 0;
            for (int x = insetX; x < w - insetX; x += 2)
            {
                foreach (int y in new[] { insetY, h - 1 - insetY })
                {
                    int o = y * stride + x * 4;
                    ringTotal++;
                    if (Math.Abs(buf[o] - refB) + Math.Abs(buf[o + 1] - refG) + Math.Abs(buf[o + 2] - refR) <= 28)
                        ringMatch++;
                }
            }
            for (int y = insetY; y < h - insetY; y += 2)
            {
                foreach (int x in new[] { insetX, w - 1 - insetX })
                {
                    int o = y * stride + x * 4;
                    ringTotal++;
                    if (Math.Abs(buf[o] - refB) + Math.Abs(buf[o + 1] - refG) + Math.Abs(buf[o + 2] - refR) <= 28)
                        ringMatch++;
                }
            }
            if (ringTotal == 0 || ringMatch < ringTotal * 0.82f) return null;

            // Find tight bounding box of interior foreground artwork (skip outer 8% border line)
            int padX = Math.Max(4, (int)(w * 0.10f));
            int padY = Math.Max(4, (int)(h * 0.10f));
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = padY; y < h - padY; y++)
            {
                int row = y * stride;
                for (int x = padX; x < w - padX; x++)
                {
                    int o = row + x * 4;
                    if (buf[o + 3] < 40) continue;
                    int diff = Math.Abs(buf[o] - refB) + Math.Abs(buf[o + 1] - refG) + Math.Abs(buf[o + 2] - refR);
                    if (diff > 36)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (maxX <= minX || maxY <= minY) return null;
            int fgW = maxX - minX + 1;
            int fgH = maxY - minY + 1;
            if (fgW < w * 0.08f || fgH < h * 0.08f) return null;
            if (fgW > w * 0.56f || fgH > h * 0.56f) return null; // Normal full-size icon -> keep untouched!

            // Extract clean cropped foreground with plate background pixels cleared to transparent
            minX = Math.Max(padX, minX - 1);
            minY = Math.Max(padY, minY - 1);
            maxX = Math.Min(w - padX - 1, maxX + 1);
            maxY = Math.Min(h - padY - 1, maxY + 1);
            int cw = maxX - minX + 1;
            int ch = maxY - minY + 1;

            var clean = new Bitmap(cw, ch, PixelFormat.Format32bppArgb);
            var outData = clean.LockBits(new Rectangle(0, 0, cw, ch), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int outStride = Math.Abs(outData.Stride);
                byte[] outBuf = new byte[outStride * ch];
                for (int y = 0; y < ch; y++)
                {
                    int srcRow = (minY + y) * stride;
                    int dstRow = y * outStride;
                    for (int x = 0; x < cw; x++)
                    {
                        int so = srcRow + (minX + x) * 4;
                        int diff = Math.Abs(buf[so] - refB) + Math.Abs(buf[so + 1] - refG) + Math.Abs(buf[so + 2] - refR);
                        if (diff <= 22) continue; // Leave plate background transparent
                        int doff = dstRow + x * 4;
                        outBuf[doff] = buf[so];
                        outBuf[doff + 1] = buf[so + 1];
                        outBuf[doff + 2] = buf[so + 2];
                        outBuf[doff + 3] = buf[so + 3];
                    }
                }
                Marshal.Copy(outBuf, 0, outData.Scan0, outBuf.Length);
            }
            finally { clean.UnlockBits(outData); }
            return clean;
        }
        catch { return null; }
        finally { tmp?.Dispose(); }
    }

    private static Rectangle FindVisibleContentBounds(Bitmap src)
    {
        int w = src.Width, h = src.Height;
        if (w <= 4 || h <= 4) return new Rectangle(0, 0, w, h);

        int minX = w, minY = h, maxX = -1, maxY = -1;
        Bitmap? tempArgb = null;
        Bitmap target = src;
        if (src.PixelFormat != PixelFormat.Format32bppArgb && src.PixelFormat != PixelFormat.Format32bppPArgb)
        {
            tempArgb = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using var tg = Graphics.FromImage(tempArgb);
            tg.DrawImage(src, 0, 0, w, h);
            target = tempArgb;
        }

        try
        {
            var data = target.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = Math.Abs(data.Stride);
                byte[] buf = new byte[stride * h];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                for (int y = 0; y < h; y++)
                {
                    int row = y * stride;
                    for (int x = 0; x < w; x++)
                    {
                        if (buf[row + x * 4 + 3] > 20)
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
            }
            finally { target.UnlockBits(data); }
        }
        catch { return new Rectangle(0, 0, w, h); }
        finally { tempArgb?.Dispose(); }

        if (maxX < minX || maxY < minY) return new Rectangle(0, 0, w, h);
        // Add 1px safety feather so anti-aliased edges never clip
        minX = Math.Max(0, minX - 1);
        minY = Math.Max(0, minY - 1);
        maxX = Math.Min(w - 1, maxX + 1);
        maxY = Math.Min(h - 1, maxY + 1);
        return new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static Bitmap CreateFallbackMonogram(string label)
    {
        var bmp = new Bitmap(128, 128, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var path = WonderWidgets.SDK.WonderTheme.RoundRect(new RectangleF(8, 8, 112, 112), 26);
        using var br = new System.Drawing.Drawing2D.LinearGradientBrush(
            new Rectangle(8, 8, 112, 112), Color.FromArgb(255, 22, 34, 28), Color.FromArgb(255, 11, 16, 13), 45f);
        g.FillPath(br, path);
        using var pen = new Pen(Color.FromArgb(110, 59, 255, 83), 2.2f);
        g.DrawPath(pen, path);

        string ch = string.IsNullOrWhiteSpace(label) ? "?" : label.Trim()[0].ToString().ToUpperInvariant();
        using var f = new Font("Segoe UI Semibold", 52f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var tbr = new SolidBrush(Color.FromArgb(240, 245, 250));
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(ch, f, tbr, new RectangleF(8, 8, 112, 112), fmt);
        return bmp;
    }

    public void HandleItemClick(DockItemModel item)
    {
        if (item.Kind == DockEntryKind.StartButton)
        {
            // Trigger Windows Start Menu via synthetic LWin tap
            keybd_event(0x5B, 0, 0, UIntPtr.Zero);
            keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
            return;
        }

        if (item.Windows.Count == 0)
        {
            LaunchApp(item.LaunchPath, item.LaunchArgs, item.IconPath, item.ProcessName);
            return;
        }

        IntPtr fg = GetForegroundWindow();
        int focusedIdx = item.Windows.IndexOf(fg);

        if (item.Windows.Count == 1)
        {
            IntPtr target = item.Windows[0];
            if (focusedIdx == 0 && !IsIconic(target))
                ShowWindow(target, SW_MINIMIZE);
            else
                ActivateWindow(target);
            return;
        }

        // Multiple windows of same app: cycle to next window cleanly
        int nextIdx;
        if (focusedIdx >= 0)
            nextIdx = (focusedIdx + 1) % item.Windows.Count;
        else
        {
            _cycleIndex.TryGetValue(item.Key, out int prev);
            nextIdx = prev % item.Windows.Count;
        }
        _cycleIndex[item.Key] = (nextIdx + 1) % item.Windows.Count;
        ActivateWindow(item.Windows[nextIdx]);
    }

    public static void LaunchApp(string targetPath, string args = "", string? fallbackIconOrShellUri = null, string? processName = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath) && string.IsNullOrWhiteSpace(fallbackIconOrShellUri)) return;
        string capturedTarget = targetPath ?? "";
        string capturedArgs = args ?? "";
        string capturedFallback = fallbackIconOrShellUri ?? "";
        string capturedProc = processName ?? "";

        ThreadPool.QueueUserWorkItem(_ => LaunchAppCore(capturedTarget, capturedArgs, capturedFallback, capturedProc));
    }

    private static void LaunchAppCore(string targetPath, string args, string fallbackIconOrShellUri, string processName)
    {
        try
        {
            string raw = Environment.ExpandEnvironmentVariables(targetPath.Trim());

            if (raw.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
            {
                WonderWidgets.SDK.Win32.TryActivateStoreApp(raw, args);
                return;
            }
            if (raw.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", raw) { UseShellExecute = false });
                return;
            }

            // Windows blocks direct Process.Start on executables inside C:\Program Files\WindowsApps\...
            // Activate via the MSIX package's real AUMID (shell:AppsFolder\<AUMID>) instead!
            if (raw.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            {
                string aumid = ResolveStoreAumid(raw, fallbackIconOrShellUri, processName);
                if (!string.IsNullOrWhiteSpace(aumid) && WonderWidgets.SDK.Win32.TryActivateStoreApp(aumid, args))
                    return;
            }

            // Auto-heal stale versioned Electron/Squirrel paths (e.g. Discord\app-1.0.9270\Discord.exe after auto-update)
            if (!string.IsNullOrWhiteSpace(raw) && !File.Exists(raw) &&
                TryResolveUpdatedElectronExe(raw, out string healedExe))
            {
                raw = healedExe;
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                if (fallbackIconOrShellUri.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
                    WonderWidgets.SDK.Win32.TryActivateStoreApp(fallbackIconOrShellUri, args);
                return;
            }

            var psi = new ProcessStartInfo(raw) { UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(args)) psi.Arguments = args;
            Process.Start(psi);
        }
        catch
        {
            // Fallback: if direct shell execute failed (e.g. WindowsApps permission error), try AUMID activation
            string aumid = ResolveStoreAumid(targetPath, fallbackIconOrShellUri, processName);
            if (!string.IsNullOrWhiteSpace(aumid))
                WonderWidgets.SDK.Win32.TryActivateStoreApp(aumid, args);
        }
    }

    /// <summary>
    /// Auto-heals pinned apps whose TargetPath points directly into C:\Program Files\WindowsApps\...
    /// (unlaunchable via Process.Start) or a stale versioned Electron app-* folder.
    /// </summary>
    public static bool TryHealPinnedApp(DockPinnedApp pin)
    {
        bool changed = false;
        if (!string.IsNullOrWhiteSpace(pin.TargetPath) &&
            pin.TargetPath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
        {
            string aumid = ResolveStoreAumid(pin.TargetPath, pin.IconPath, pin.ProcessName);
            if (!string.IsNullOrWhiteSpace(aumid))
            {
                string shellUri = aumid.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase)
                    ? aumid
                    : $"shell:AppsFolder\\{aumid}";
                pin.TargetPath = shellUri;
                if (string.IsNullOrWhiteSpace(pin.IconPath) || pin.IconPath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
                    pin.IconPath = shellUri;
                changed = true;
            }
        }
        else if (!string.IsNullOrWhiteSpace(pin.TargetPath) &&
                 !pin.TargetPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                 !File.Exists(pin.TargetPath) &&
                 TryResolveUpdatedElectronExe(pin.TargetPath, out string healed))
        {
            if (string.Equals(pin.IconPath, pin.TargetPath, StringComparison.OrdinalIgnoreCase))
                pin.IconPath = healed;
            pin.TargetPath = healed;
            changed = true;
        }
        return changed;
    }

    private static bool TryResolveUpdatedElectronExe(string stalePath, out string updatedPath)
    {
        updatedPath = "";
        try
        {
            string? dir = Path.GetDirectoryName(stalePath);
            string exeName = Path.GetFileName(stalePath);
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(exeName)) return false;
            string folderName = Path.GetFileName(dir);
            if (!folderName.StartsWith("app-", StringComparison.OrdinalIgnoreCase)) return false;
            string? parent = Path.GetDirectoryName(dir);
            if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent)) return false;

            var newest = Directory.EnumerateDirectories(parent, "app-*")
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .Select(d => Path.Combine(d, exeName))
                .FirstOrDefault(File.Exists);
            if (!string.IsNullOrWhiteSpace(newest))
            {
                updatedPath = newest;
                return true;
            }
        }
        catch { }
        return false;
    }

    private static string ResolveStoreAumid(string windowsAppsPath, string? fallbackIconOrShellUri, string? processName)
    {
        const string prefix = "shell:AppsFolder\\";
        if (!string.IsNullOrWhiteSpace(fallbackIconOrShellUri) &&
            fallbackIconOrShellUri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return fallbackIconOrShellUri[prefix.Length..].Trim();

        // 1. Check live running process AUMID (fastest, 0.1ms)
        if (!string.IsNullOrWhiteSpace(processName))
        {
            foreach (var p in Process.GetProcessesByName(processName))
            {
                try
                {
                    IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)p.Id);
                    if (h != IntPtr.Zero)
                    {
                        try
                        {
                            uint len = 256;
                            var sb = new StringBuilder(256);
                            if (GetApplicationUserModelId(h, ref len, sb) == 0 && len > 1)
                                return sb.ToString();
                        }
                        finally { CloseHandle(h); }
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        // 2. Parse PackageFamilyName from WindowsApps\<PkgName>_<Ver>_<Arch>_<Res>_<PubId>\... and match shell:AppsFolder
        try
        {
            int idx = windowsAppsPath.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string tail = windowsAppsPath[(idx + @"\WindowsApps\".Length)..];
                int slash = tail.IndexOf('\\');
                string pkgFull = slash > 0 ? tail[..slash] : tail;
                int firstUs = pkgFull.IndexOf('_');
                int lastDblUs = pkgFull.LastIndexOf("__", StringComparison.Ordinal);
                if (firstUs > 0 && lastDblUs > firstUs)
                {
                    string family = pkgFull[..firstUs] + "_" + pkgFull[(lastDblUs + 2)..];
                    foreach (var (_, parsingPath) in EnumerateShellAppsFolder())
                    {
                        if (parsingPath.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase))
                            return parsingPath;
                    }
                }
            }
        }
        catch { }
        return "";
    }

    public static void CloseWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero && IsWindow(hwnd))
            PostMessage(hwnd, WM_SYSCOMMAND, SC_CLOSE, IntPtr.Zero);
    }

    public static void ActivateWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        try
        {
            if (IsIconic(hwnd))
                ShowWindow(hwnd, SW_RESTORE);

            AllowSetForegroundWindow(0xFFFFFFFF);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            if (GetForegroundWindow() == hwnd) return;

            SwitchToThisWindow(hwnd, true);
            if (GetForegroundWindow() == hwnd) return;

            IntPtr fg = GetForegroundWindow();
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            uint targetThread = GetWindowThreadProcessId(hwnd, out _);
            uint curThread = GetCurrentThreadId();

            bool attFg = fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true);
            bool attTarget = targetThread != 0 && targetThread != curThread && targetThread != fgThread && AttachThreadInput(curThread, targetThread, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attTarget) AttachThreadInput(curThread, targetThread, false);
                if (attFg) AttachThreadInput(curThread, fgThread, false);
            }
        }
        catch { }
    }

    public void SetWindowsTaskbarHidden(bool hide)
    {
        if (hide == _taskbarHiddenByUs) return;
        WonderWidgets.SDK.TaskbarController.SetHidden("wonder-dock", hide);
        _taskbarHiddenByUs = hide;
    }

    public static void EndProcessTask(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != 0)
            {
                using var p = Process.GetProcessById((int)pid);
                p.Kill(entireProcessTree: false);
            }
        }
        catch { }
    }

    public static void CloseAllWindows(List<IntPtr> hwnds)
    {
        foreach (var h in hwnds)
            CloseWindow(h);
    }

    public static long QueryRecycleBinCount()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBinW(null, ref info) == 0)
                return info.i64NumItems;
        }
        catch { }
        return 0;
    }

    public static void OpenRecycleBin()
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); }
        catch { }
    }

    public static void EmptyRecycleBin(IntPtr ownerHwnd)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { SHEmptyRecycleBinW(ownerHwnd, null, 0x00000002 /* SHERB_NOPROGRESSUI */); }
            catch { }
        });
    }

    public static void SendMediaKey(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0x0002, UIntPtr.Zero);
    }

    public static void ToggleTaskView()
    {
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(0x09, 0, 0, UIntPtr.Zero);
        keybd_event(0x09, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    public static void CreateNewDesktop()
    {
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x44, 0, 0, UIntPtr.Zero);
        keybd_event(0x44, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    public static void ToggleShowDesktop()
    {
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(0x44, 0, 0, UIntPtr.Zero);
        keybd_event(0x44, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    public static void OpenWindowsSearch()
    {
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(0x53, 0, 0, UIntPtr.Zero);
        keybd_event(0x53, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    public string QueryProcessPathCached(uint pid)
    {
        if (_pidPathCache.TryGetValue(pid, out var p)) return p;
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var buf = new char[520];
            uint len = (uint)buf.Length;
            if (QueryFullProcessImageName(h, 0, buf, ref len) && len > 0)
            {
                string path = new string(buf, 0, (int)len);
                _pidPathCache[pid] = path;
                return path;
            }
        }
        catch { }
        finally { CloseHandle(h); }
        return "";
    }

    public void Dispose()
    {
        SetWindowsTaskbarHidden(false);
        InvalidateIconCache();
        _pidPathCache.Clear();
    }

    private static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    private static string GetWindowTitleStr(IntPtr hwnd)
    {
        int len = GetWindowTextLengthW(hwnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(Math.Min(len + 1, 256));
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetClassNameStr(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private const int GWL_EXSTYLE = -20;
    private const int GCLP_HICON = -14;
    private const uint GW_OWNER = 4;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;
    private const uint WM_GETICON = 0x007F;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nint SC_CLOSE = 0xF060;
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;
    private const uint SHGFI_SYSICONINDEX = 0x00004000;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFOW
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public long ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLinkCom { }
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, ref WIN32_FIND_DATAW pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("46EB5926-582E-4017-9FDF-E8998DAA0950")]
    private interface IImageList
    {
        [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
        [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        [PreserveSig] int Draw(IntPtr pimldp);
        [PreserveSig] int Remove(int i);
        [PreserveSig] int GetIcon(int i, int flags, out IntPtr picon);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE_STRUCT { public int cx, cy; }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE_STRUCT size, uint flags, out IntPtr phbm);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, in Guid bhid, in Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);
        [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string? ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare([MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("70629033-e363-4a28-a567-0db78006e6d7")]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out IShellItem? rgelt, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone([MarshalAs(UnmanagedType.Interface)] out IEnumShellItems? ppenum);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfoW(string pszPath, uint dwFileAttributes, ref SHFILEINFOW psfi, uint cbFileInfo, uint uFlags);
    [DllImport("shell32.dll", EntryPoint = "#727")] private static extern int SHGetImageList(int iImageList, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IImageList ppv);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, in Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);
    [DllImport("shell32.dll", EntryPoint = "SHCreateItemFromParsingName", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingNameShell(string pszPath, IntPtr pbc, in Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint dwProcessId);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint Msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr hParent, IntPtr hAfter, string? lpszClass, string? lpszWindow);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern IntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint applicationUserModelIdLength, [Out] StringBuilder applicationUserModelId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIconsW(string szFileName, int nIconIndex, int cxIcon, int cyIcon, [Out] IntPtr[] phicon, [Out] uint[] piconid, uint nIcons, uint flags);
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP_STRUCT
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER_DIB
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO
    {
        public uint cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    private static readonly Guid FMTID_AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private static readonly PROPERTYKEY PKEY_AppUserModel_RelaunchCommand = new(FMTID_AppUserModel, 2);
    private static readonly PROPERTYKEY PKEY_AppUserModel_RelaunchIconResource = new(FMTID_AppUserModel, 3);
    private static readonly PROPERTYKEY PKEY_AppUserModel_RelaunchDisplayNameResource = new(FMTID_AppUserModel, 4);
    private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new(FMTID_AppUserModel, 5);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
        public PROPERTYKEY(Guid fmtid, uint pid) { this.fmtid = fmtid; this.pid = pid; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt, wReserved1, wReserved2, wReserved3;
        public IntPtr ptr;
        public IntPtr ptr2;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(in PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(in PROPERTYKEY key, in PROPVARIANT pv);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, in Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? ppv);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pvar);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBinW(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObjectBitmap(IntPtr hObj, int cbBuffer, out BITMAP_STRUCT lpvObject);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFOHEADER_DIB lpbmi, uint usage);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);
}
