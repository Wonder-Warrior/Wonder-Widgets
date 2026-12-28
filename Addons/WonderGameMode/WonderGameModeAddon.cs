using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderGameModeAddon;

public sealed class WonderGameModeConfig
{
    public string PresetName { get; set; } = "Full Protection";
    public bool Enabled { get; set; } = true;
    public bool DetectDirect3DFullscreen { get; set; } = true;
    public bool DetectBorderlessFullscreen { get; set; } = true;
    public bool ReduceFpsMode { get; set; } = false;
    public int ReducedFpsTarget { get; set; } = 30;
    public List<string> GameApps { get; set; } = [];
    public List<string> NonGameApps { get; set; } = [];
    public List<string> KeepRunningAddonIds { get; set; } = ["wonder-streamdeck"];
}

public sealed class WonderGameModeAddon : IWidgetAddon
{
    public string Id => "wonder-gamemode";
    public string Name => "Game Mode";
    public string Description => "Automatically pauses your desktop widgets while gaming or running fullscreen apps so games get maximum performance, then resumes them seamlessly when you return.";
    public string Version => "1.0";
    public string IconGlyph => "◈";
    public bool EnabledByDefault => false;
    public bool IsRunning => _timer != null;

    private static readonly Dictionary<string, Func<WonderGameModeConfig>> BuiltInPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Full Protection"]      = () => new() { PresetName = "Full Protection", Enabled = true, DetectDirect3DFullscreen = true, DetectBorderlessFullscreen = true, KeepRunningAddonIds = ["wonder-streamdeck"] },
        ["Exclusive Fullscreen"] = () => new() { PresetName = "Exclusive Fullscreen", Enabled = true, DetectDirect3DFullscreen = true, DetectBorderlessFullscreen = false, KeepRunningAddonIds = ["wonder-streamdeck"] },
        ["Borderless + Dock"]    = () => new() { PresetName = "Borderless + Dock", Enabled = true, DetectDirect3DFullscreen = true, DetectBorderlessFullscreen = true, KeepRunningAddonIds = ["wonder-streamdeck", "wonder-dock", "wonder-toolbar"] }
    };

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private WonderGameModeConfig _cfg = new();
    private WidgetPresetStore<WonderGameModeConfig>? _presets;
    private System.Windows.Forms.Timer? _timer;

    private bool _isPaused;
    private bool _winKeyWakeActive;
    private Control? _uiSyncControl;
    private GameModeWinKeyHook? _winKeyHook;
    private string _statusText = "Monitoring";
    private Action<string, bool>? _statusUiCallback;
    private IntPtr _cachedFgHwnd;
    private uint _cachedFgPid;
    private string _cachedFgProcName = "";

    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "WonderWidgets", "SearchHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "ApplicationFrameHost", "LockApp", "TextInputHost"
    };

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_gamemode.json");
        _presets = new WidgetPresetStore<WonderGameModeConfig>(
            Path.Combine(host.ConfigDirectory, "GameModePresets"),
            ".wwg",
            "Game Mode Preset",
            BuiltInPresets,
            c => c.PresetName,
            (c, n) => c.PresetName = n,
            "Full Protection");
        LoadConfig();
    }

    private void LoadPresetByName(string name)
    {
        var next = _presets?.Load(name, out _);
        if (next == null) return;
        var keepGames = _cfg.GameApps;
        var keepNon = _cfg.NonGameApps;
        _cfg = next;
        _cfg.PresetName = name;
        _cfg.GameApps = keepGames;
        _cfg.NonGameApps = keepNon;
        SaveConfig();
        EvaluateForegroundApp(forceApply: true);
    }

    public void Start()
    {
        if (IsRunning) return;
        _isPaused = false;
        _winKeyWakeActive = false;
        _statusText = _cfg.Enabled ? "Monitoring" : "Disabled";

        _uiSyncControl = new Control();
        _ = _uiSyncControl.Handle;

        _timer = new System.Windows.Forms.Timer { Interval = 1500 };
        _timer.Tick += (_, _) => EvaluateForegroundApp();
        _timer.Start();
        WidgetPerfPolicy.Set(_cfg.ReduceFpsMode, _cfg.ReducedFpsTarget);
        EvaluateForegroundApp();
    }

    public void Stop()
    {
        WidgetPerfPolicy.Set(false, 30);
        DisarmWinKeyHook();
        if (_timer != null)
        {
            _timer.Stop();
            _timer.Dispose();
            _timer = null;
        }
        if (_uiSyncControl != null)
        {
            try { _uiSyncControl.Dispose(); } catch { }
            _uiSyncControl = null;
        }
        if (_isPaused || _winKeyWakeActive)
        {
            _isPaused = false;
            _winKeyWakeActive = false;
            _host?.SetTemporarySuspend(Id, null);
        }
        TaskbarController.SetHidden(Id, false);
        _statusText = "Stopped";
    }

    private void ArmWinKeyHook()
    {
        if (_winKeyHook != null) return;
        _winKeyHook = new GameModeWinKeyHook(() =>
        {
            var ctrl = _uiSyncControl;
            if (ctrl != null && !ctrl.IsDisposed && ctrl.IsHandleCreated)
                try { ctrl.BeginInvoke(OnWinKeyPressedWhileGaming); } catch { }
        });
    }

    private void DisarmWinKeyHook()
    {
        if (_winKeyHook != null)
        {
            _winKeyHook.Dispose();
            _winKeyHook = null;
        }
    }

    private void OnWinKeyPressedWhileGaming()
    {
        if (_host == null || !_isPaused || _winKeyWakeActive) return;
        _winKeyWakeActive = true;
        DisarmWinKeyHook();

        // Wake ONLY Dock & Fancy Toolbar (keep all other widgets paused to conserve RAM!)
        var ids = GetTargetAddonIdsToPause();
        ids.RemoveAll(id => id.Equals("wonder-dock", StringComparison.OrdinalIgnoreCase) ||
                            id.Equals("wonder-toolbar", StringComparison.OrdinalIgnoreCase));
        _host.SetTemporarySuspend(Id, ids);
        _statusText = "Game Mode (Start Menu Overlay)";
        _statusUiCallback?.Invoke(_statusText, true);

        // Open Wonder Start Menu immediately once Dock window is ready
        uint openMsg = RegisterWindowMessageW("WonderWidgets_OpenStartMenu");
        if (openMsg != 0)
        {
            IntPtr dockHwnd = FindWindowW(null, "Wonder Widgets - Dock");
            if (dockHwnd != IntPtr.Zero)
                PostMessageW(dockHwnd, openMsg, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void AutoCenter() { }

    public void ResetDefaults()
    {
        _cfg = new WonderGameModeConfig();
        SaveConfig();
        EvaluateForegroundApp(forceApply: true);
    }

    private List<string> GetTargetAddonIdsToPause()
    {
        var result = new List<string>();
        if (_host == null) return result;
        foreach (var (id, _, _) in _host.GetInstalledAddons())
        {
            if (id.Equals(Id, StringComparison.OrdinalIgnoreCase)) continue;
            if (_cfg.KeepRunningAddonIds.Any(k => k.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(id);
        }
        return result;
    }

    private void EvaluateForegroundApp(bool forceApply = false)
    {
        if (_host == null) return;

        bool shouldPause = false;
        string reason = _cfg.Enabled ? "Monitoring" : "Disabled";

        if (_cfg.Enabled)
        {
            IntPtr fg = GetForegroundWindow();
            string procName = "";
            if (fg != IntPtr.Zero)
            {
                GetWindowThreadProcessId(fg, out uint pid);
                if (pid != 0)
                {
                    if (fg == _cachedFgHwnd && pid == _cachedFgPid)
                    {
                        procName = _cachedFgProcName;
                    }
                    else
                    {
                        procName = QueryProcessNameFast(pid);
                        _cachedFgHwnd = fg;
                        _cachedFgPid = pid;
                        _cachedFgProcName = procName;
                    }
                }
            }

            bool isShell = string.IsNullOrEmpty(procName) || ShellProcesses.Contains(procName);
            bool isNonGame = !string.IsNullOrEmpty(procName) && _cfg.NonGameApps.Any(w => w.Equals(procName, StringComparison.OrdinalIgnoreCase));
            bool isCustomGame = !string.IsNullOrEmpty(procName) && _cfg.GameApps.Any(b => b.Equals(procName, StringComparison.OrdinalIgnoreCase));

            if (isCustomGame)
            {
                shouldPause = true;
                reason = $"Paused (Game: {procName})";
            }
            else if (!isNonGame && !isShell && fg != IntPtr.Zero)
            {
                bool d3dFull = _cfg.DetectDirect3DFullscreen
                            && SHQueryUserNotificationState(out int qState) == 0
                            && qState == 3; // QUNS_RUNNING_D3D_FULL_SCREEN

                bool coversMonitor = false;
                if (!d3dFull && _cfg.DetectBorderlessFullscreen && GetWindowRect(fg, out var r))
                {
                    bool hasCaption = (GetWindowLong(fg, -16) & 0x00C00000L) == 0x00C00000L;
                    if (!(IsZoomed(fg) && hasCaption))
                    {
                        var mon = Screen.FromHandle(fg).Bounds;
                        coversMonitor = r.Left <= mon.Left && r.Top <= mon.Top && r.Right >= mon.Right && r.Bottom >= mon.Bottom;
                    }
                }

                if (d3dFull || coversMonitor)
                {
                    shouldPause = true;
                    reason = $"Paused (Fullscreen: {procName})";
                }
            }
        }

        if (_winKeyWakeActive)
        {
            if (shouldPause)
            {
                // User returned to the game -> cleanly re-enforce Game Mode on Dock & Fancy Toolbar!
                _winKeyWakeActive = false;
                forceApply = true;
            }
            else
            {
                // While interacting with Start Menu / Dock / Explorer, keep other heavy widgets suspended to conserve RAM
                IntPtr fgNow = GetForegroundWindow();
                string fgProc = "";
                if (fgNow != IntPtr.Zero)
                {
                    GetWindowThreadProcessId(fgNow, out uint fpid);
                    if (fpid != 0) fgProc = QueryProcessNameFast(fpid);
                }
                if (string.IsNullOrEmpty(fgProc) || ShellProcesses.Contains(fgProc))
                    return;
                // User switched to a normal desktop app -> exit Win-key wake and resume all widgets
                _winKeyWakeActive = false;
                forceApply = true;
            }
        }

        if (forceApply || shouldPause != _isPaused || !reason.Equals(_statusText, StringComparison.Ordinal))
        {
            _isPaused = shouldPause;
            _statusText = reason;

            if (shouldPause)
            {
                // Keep Windows taskbar hidden across Game Mode if Dock or Toolbar was hiding it!
                if (TaskbarController.IsHidden)
                    TaskbarController.SetHidden(Id, true);
                var ids = GetTargetAddonIdsToPause();
                _host.SetTemporarySuspend(Id, ids);
                if (ids.Any(id => id.Equals("wonder-dock", StringComparison.OrdinalIgnoreCase)))
                    ArmWinKeyHook();
                else
                    DisarmWinKeyHook();
                if (ids.Count > 0)
                    _statusText = $"{reason} — {ids.Count} widget{(ids.Count == 1 ? "" : "s")}";
            }
            else
            {
                DisarmWinKeyHook();
                _host.SetTemporarySuspend(Id, null);
                TaskbarController.SetHidden(Id, false);
            }

            _statusUiCallback?.Invoke(_statusText, _isPaused);
        }
    }

    public Control CreateSettingsView(int contentWidth)
    {
        return WidgetSettingsRenderer.Render(BuildSettingsSchema, contentWidth);
    }

    private WidgetSettingsSchema BuildSettingsSchema()
    {
        string detectMode = (_cfg.DetectDirect3DFullscreen, _cfg.DetectBorderlessFullscreen) switch
        {
            (true, true)   => "Both",
            (true, false)  => "Exclusive",
            (false, true)  => "Borderless",
            _              => "Both"
        };

        string selectedGame = _cfg.GameApps.Count > 0 ? _cfg.GameApps[0] : "(Auto fullscreen only)";
        string selectedNonGame = _cfg.NonGameApps.Count > 0 ? _cfg.NonGameApps[0] : "(None)";

        var behavior = new List<SettingItem>
        {
            new ToggleItem("Pause While Gaming / Fullscreen", _cfg.Enabled,
                v =>
                {
                    _cfg.Enabled = v;
                    SaveConfig();
                    EvaluateForegroundApp(forceApply: true);
                },
                Span: SettingSpan.Full, RebuildOnChange: true),
            new ToggleItem("Reduce FPS for All Widgets", _cfg.ReduceFpsMode,
                v =>
                {
                    _cfg.ReduceFpsMode = v;
                    WidgetPerfPolicy.Set(v, _cfg.ReducedFpsTarget);
                    SaveConfig();
                },
                Span: SettingSpan.Half, RebuildOnChange: true)
        };

        if (_cfg.ReduceFpsMode)
        {
            behavior.Add(new SegmentedItem("Widget FPS Cap", ["15", "24", "30", "60"], _cfg.ReducedFpsTarget.ToString(),
                v =>
                {
                    _cfg.ReducedFpsTarget = int.TryParse(v, out int f) ? f : 30;
                    WidgetPerfPolicy.Set(_cfg.ReduceFpsMode, _cfg.ReducedFpsTarget);
                    SaveConfig();
                },
                Span: SettingSpan.Half));
        }

        if (_cfg.Enabled)
        {
            behavior.Add(new SegmentedItem("Fullscreen Detection", ["Exclusive", "Borderless", "Both"], detectMode,
                v =>
                {
                    _cfg.DetectDirect3DFullscreen = v is "Exclusive" or "Both";
                    _cfg.DetectBorderlessFullscreen = v is "Borderless" or "Both";
                    SaveConfig();
                    EvaluateForegroundApp(forceApply: true);
                },
                Span: SettingSpan.Full));

            var otherAddons = (_host?.GetInstalledAddons() ?? [])
                .Where(a => !a.Id.Equals(Id, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (otherAddons.Count > 0)
            {
                behavior.Add(new InfoNoteItem("Select which widgets pause automatically when a game or fullscreen app is active:"));
                foreach (var (aId, aName, _) in otherAddons)
                {
                    string targetId = aId;
                    bool pauseThis = !_cfg.KeepRunningAddonIds.Any(x => x.Equals(targetId, StringComparison.OrdinalIgnoreCase));
                    behavior.Add(new ToggleItem($"Pause {aName}", pauseThis, v =>
                    {
                        _cfg.KeepRunningAddonIds.RemoveAll(x => x.Equals(targetId, StringComparison.OrdinalIgnoreCase));
                        if (!v) _cfg.KeepRunningAddonIds.Add(targetId);
                        SaveConfig();
                        EvaluateForegroundApp(forceApply: true);
                    }, Span: SettingSpan.Half));
                }
            }
        }

        var appearance = new List<SettingItem>();
        if (_presets != null)
            appearance.AddRange(_presets.BuildSettingItems("Game Mode Preset", () => _cfg, LoadPresetByName, SaveConfig));

        return new WidgetSettingsSchema
        {
            Title = Name,
            Version = Version,
            Description = Description,
            InitialStatusText = $"STATUS: {_statusText.ToUpperInvariant()}",
            BindStatusUpdater = cb => _statusUiCallback = cb == null ? null : (status, _) => cb($"STATUS: {status.ToUpperInvariant()}"),
            OnResetDefaults = ResetDefaults,

            Appearance = appearance,
            Behavior = behavior,

            DataSource = _cfg.Enabled ?
            [
                new DropdownItem("Always Treat as Game (pause even when windowed)",
                    _cfg.GameApps.Count > 0 ? [.. _cfg.GameApps] : ["(Auto fullscreen only)"],
                    selectedGame,
                    v => selectedGame = v,
                    Span: SettingSpan.Full),
                new ActionRowItem(null,
                [
                    new SettingAction("+ Add Game App", () =>
                    {
                        using var dlg = new GameAppPickerDialog("Add App to Treat as Game");
                        if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedProcess))
                        {
                            string proc = NormalizeProcName(dlg.SelectedProcess);
                            if (!string.IsNullOrEmpty(proc))
                            {
                                _cfg.NonGameApps.RemoveAll(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase));
                                if (!_cfg.GameApps.Any(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase)))
                                    _cfg.GameApps.Add(proc);
                                SaveConfig();
                                EvaluateForegroundApp(forceApply: true);
                            }
                        }
                    }, Primary: true, RebuildOnClick: true),
                    new SettingAction("Remove Selected", () =>
                    {
                        if (_cfg.GameApps.RemoveAll(x => x.Equals(selectedGame, StringComparison.OrdinalIgnoreCase)) > 0)
                        {
                            SaveConfig();
                            EvaluateForegroundApp(forceApply: true);
                        }
                    }, Danger: true, RebuildOnClick: true)
                ]),
                new DropdownItem("Never Pause (ignore even when fullscreen)",
                    _cfg.NonGameApps.Count > 0 ? [.. _cfg.NonGameApps] : ["(None)"],
                    selectedNonGame,
                    v => selectedNonGame = v,
                    Span: SettingSpan.Full),
                new ActionRowItem(null,
                [
                    new SettingAction("+ Add Ignored App", () =>
                    {
                        using var dlg = new GameAppPickerDialog("Add App to Never Pause");
                        if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedProcess))
                        {
                            string proc = NormalizeProcName(dlg.SelectedProcess);
                            if (!string.IsNullOrEmpty(proc))
                            {
                                _cfg.GameApps.RemoveAll(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase));
                                if (!_cfg.NonGameApps.Any(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase)))
                                    _cfg.NonGameApps.Add(proc);
                                SaveConfig();
                                EvaluateForegroundApp(forceApply: true);
                            }
                        }
                    }, Primary: true, RebuildOnClick: true),
                    new SettingAction("Remove Selected", () =>
                    {
                        if (_cfg.NonGameApps.RemoveAll(x => x.Equals(selectedNonGame, StringComparison.OrdinalIgnoreCase)) > 0)
                        {
                            SaveConfig();
                            EvaluateForegroundApp(forceApply: true);
                        }
                    }, Danger: true, RebuildOnClick: true)
                ])
            ] : []
        };
    }

    private static string NormalizeProcName(string raw)
    {
        string s = raw.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        return s.Trim();
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                _cfg = JsonSerializer.Deserialize<WonderGameModeConfig>(File.ReadAllText(_cfgPath)) ?? new WonderGameModeConfig();
            }
            else if (_host != null)
            {
                // One-time migration of existing GameApps / NonGameApps from Equalizer config
                string eqPath = Path.Combine(_host.ConfigDirectory, "wonder_equalizer.json");
                if (File.Exists(eqPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(eqPath));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("PauseWhileGaming", out var pwg) && pwg.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        _cfg.Enabled = pwg.GetBoolean();
                    if (root.TryGetProperty("GameApps", out var ga) && ga.ValueKind == JsonValueKind.Array)
                        foreach (var el in ga.EnumerateArray())
                            if (el.GetString() is string s && !string.IsNullOrWhiteSpace(s)) _cfg.GameApps.Add(s);
                    if (root.TryGetProperty("NonGameApps", out var nga) && nga.ValueKind == JsonValueKind.Array)
                        foreach (var el in nga.EnumerateArray())
                            if (el.GetString() is string s && !string.IsNullOrWhiteSpace(s)) _cfg.NonGameApps.Add(s);
                    SaveConfig();
                }
            }
            _cfg.GameApps ??= [];
            _cfg.NonGameApps ??= [];
            _cfg.KeepRunningAddonIds ??= ["wonder-streamdeck"];
        }
        catch
        {
            _cfg = new WonderGameModeConfig();
        }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    private static string QueryProcessNameFast(uint pid)
    {
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return "";
        try
        {
            var sb = new System.Text.StringBuilder(260);
            int cap = sb.Capacity;
            if (QueryFullProcessImageName(hProc, 0, sb, ref cap) && cap > 0)
                return Path.GetFileNameWithoutExtension(sb.ToString(0, cap));
        }
        catch { }
        finally
        {
            CloseHandle(hProc);
        }
        return "";
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, System.Text.StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}

/// <summary>
/// Ultra-lightweight standalone Windows-key hook armed ONLY while Game Mode has paused Dock/Toolbar.
/// Intercepts a standalone LWin/RWin tap (never chords like Win+G / Win+Shift+S) so the Start Menu
/// opens cleanly and wakes ONLY Dock + Fancy Toolbar while conserving RAM for all other widgets.
/// </summary>
internal sealed class GameModeWinKeyHook : IDisposable
{
    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    private static readonly LowLevelKeyboardProc _staticProc = StaticHookCallback;
    private static IntPtr _staticHookId;
    private static volatile GameModeWinKeyHook? _active;

    private readonly Action _onStandaloneWinKey;
    private bool _winDown;
    private bool _otherKeyPressed;

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;
    private const ushort VK_MASK = 0xE8;
    private const int LLKHF_INJECTED = 0x10;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    public GameModeWinKeyHook(Action onStandaloneWinKey)
    {
        _onStandaloneWinKey = onStandaloneWinKey;
        if (_staticHookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_staticHookId);
            _staticHookId = IntPtr.Zero;
        }
        _active = this;
        _staticHookId = SetWindowsHookExW(WH_KEYBOARD_LL, _staticProc, IntPtr.Zero, 0);
    }

    private static IntPtr StaticHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        var inst = _active;
        if (inst != null && nCode >= 0)
            return inst.HookCallback(nCode, wParam, lParam);
        return CallNextHookEx(_staticHookId, nCode, wParam, lParam);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        int vk = Marshal.ReadInt32(lParam);
        int flags = Marshal.ReadInt32(lParam, 8);
        int msg = wParam.ToInt32();

        if (vk == VK_MASK || (flags & LLKHF_INJECTED) != 0)
            return CallNextHookEx(_staticHookId, nCode, wParam, lParam);

        bool isWin = vk == VK_LWIN || vk == VK_RWIN;
        if (isWin && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN))
        {
            if (!_winDown) { _winDown = true; _otherKeyPressed = false; }
        }
        else if (isWin && (msg == WM_KEYUP || msg == WM_SYSKEYUP))
        {
            bool standalone = _winDown && !_otherKeyPressed;
            _winDown = false;
            _otherKeyPressed = false;
            if (standalone)
            {
                SendMaskKey();
                _onStandaloneWinKey();
            }
        }
        else if (_winDown && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN))
        {
            _otherKeyPressed = true;
        }
        return CallNextHookEx(_staticHookId, nCode, wParam, lParam);
    }

    private static void SendMaskKey()
    {
        var inputs = new INPUT[2];
        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].u.ki.wVk = VK_MASK;
        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].u.ki.wVk = VK_MASK;
        inputs[1].u.ki.dwFlags = KEYEVENTF_KEYUP;
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        if (ReferenceEquals(_active, this))
        {
            _active = null;
            if (_staticHookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_staticHookId);
                _staticHookId = IntPtr.Zero;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
}

internal sealed class GameAppPickerDialog : Form
{
    private readonly TextBox _input;
    public string SelectedProcess => _input.Text.Trim();

    public GameAppPickerDialog(string title)
    {
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(420, 420);
        BackColor = WonderTheme.BgWindow;
        ForeColor = WonderTheme.TextMain;
        DoubleBuffered = true;
        KeyPreview = true;
        Text = title;

        Controls.Add(new Label
        {
            Text = title,
            Location = new Point(18, 16),
            AutoSize = true,
            ForeColor = WonderTheme.Brand400,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontTitle
        });

        Controls.Add(new Label
        {
            Text = "Pick a running app below or type a process name (e.g. cs2, chrome):",
            Location = new Point(18, 42),
            Size = new Size(384, 20),
            ForeColor = WonderTheme.TextMuted,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        });

        var boxHost = new Panel { Location = new Point(18, 66), Size = new Size(384, 34), BackColor = WonderTheme.BgInput };
        boxHost.Paint += (_, e) =>
        {
            using var p = new Pen(WonderTheme.Border, 1f);
            e.Graphics.DrawRectangle(p, 0, 0, boxHost.Width - 1, boxHost.Height - 1);
        };
        _input = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = WonderTheme.BgInput,
            ForeColor = WonderTheme.TextMain,
            Font = WonderTheme.FontBody,
            Location = new Point(10, 8),
            Size = new Size(364, 20)
        };
        boxHost.Controls.Add(_input);
        Controls.Add(boxHost);

        var scroll = new WonderScrollPanel { Location = new Point(18, 110), Size = new Size(384, 250) };
        var running = new List<string>();
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.ProcessName) &&
                        !p.ProcessName.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase) &&
                        !running.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase))
                    {
                        running.Add(p.ProcessName);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            running.Sort(StringComparer.OrdinalIgnoreCase);
        }
        catch { }

        var rows = new List<Control>();
        foreach (var proc in running)
        {
            var btn = new WonderButton(proc, 366, 32);
            btn.Click += (_, _) => { _input.Text = proc; DialogResult = DialogResult.OK; Close(); };
            rows.Add(btn);
        }
        scroll.SetContent(rows, gap: 6);
        Controls.Add(scroll);

        var btnCancel = new WonderButton("Cancel", 104, 32) { Location = new Point(186, 372) };
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        var btnOk = new WonderButton("Add App", 104, 32, primary: true) { Location = new Point(298, 372) };
        btnOk.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        Controls.AddRange([btnCancel, btnOk]);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.EnableRoundedDarkFrame(Handle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _input.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); }
        else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        base.OnKeyDown(e);
    }
}
