using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderStreamDeckAddon;

public sealed class DeckKeyBinding
{
    public string KeyName { get; set; } = "Numpad0";   // Numpad0..Numpad9 | AppsKey
    public string Action { get; set; } = "Disabled";
    public string Label { get; set; } = "";
    public string ProcessOrMatch { get; set; } = "";   // exe name, PWA title match, shortcut combo, or command args
    public string LaunchTarget { get; set; } = "";     // exe path, shell:AppsFolder\..., .lnk, URL, 1-9 taskbar pin, or shell command
    public string ActiveBehavior { get; set; } = "Default"; // Default | Close & Restore Prev | Minimize

    // Per-Button Flyout Settings
    public bool ShowFlyout { get; set; } = true;
    public string Icon { get; set; } = "";             // bundled png name (e.g. spotify.png) or full path
    public string CustomFlyoutText { get; set; } = ""; // optional custom flyout label
    public string FlyoutTypeOverride { get; set; } = "Inherit"; // Inherit | Card | Pill | Minimal | HUD Badge | Text Only
    public float FlyoutFontSize { get; set; } = 0f;    // 0 = inherit global flyout font size
    public float FlyoutIconSize { get; set; } = 0f;    // 0 = inherit global flyout icon size
    public bool UseCustomAccent { get; set; } = false;
    public string FlyoutAccentColor { get; set; } = "3BFF53";
}

public sealed class StreamDeckConfig
{
    public bool RequireNumLock { get; set; } = true;
    public bool AutoRotateInverted { get; set; } = true;
    public int VolumeStep { get; set; } = 5;

    // Spotify Volume Control (Local App Mixer default for zero-config out-of-the-box installs)
    public string VolumeMode { get; set; } = "Local App Mixer"; // Local App Mixer | Spotify API
    public string SpotifyClientId { get; set; } = "";
    public string SpotifyClientSecret { get; set; } = "";
    public string SpotifyRefreshToken { get; set; } = "";
    public string SpotifyRedirectUri { get; set; } = SpotifyOAuthFlow.DefaultRedirectUri;
    public bool SpotifyUsePkce { get; set; }

    // Flyout Settings (Default preset: Wonder Neon; Seelen UI + others available as one-click presets)
    public bool ShowFlyouts { get; set; } = true;
    public string FlyoutPreset { get; set; } = "Wonder Neon";
    public string FlyoutType { get; set; } = "Card";
    public string FlyoutPlacement { get; set; } = "Top Center";
    public string FlyoutTheme { get; set; } = "Custom"; // Auto (Windows) | Custom
    public int FlyoutMargin { get; set; } = 26;
    public float FlyoutDurationSec { get; set; } = 2.5f;
    public float FlyoutScale { get; set; } = 1.00f;
    public float FlyoutFontSize { get; set; } = 14.5f;
    public float FlyoutIconSize { get; set; } = 20f;
    public int FlyoutCornerRadius { get; set; } = 12;
    public int FlyoutOpacityPct { get; set; } = 96;
    public bool FlyoutShowIcon { get; set; } = true;
    public bool FlyoutShowBorder { get; set; } = true;
    public bool FlyoutShowShadow { get; set; } = true;
    public bool FlyoutMonospace { get; set; } = false;
    public bool FlyoutSegmentedBar { get; set; } = false;
    public string FlyoutBgColor { get; set; } = "0D1110";
    public string FlyoutFgColor { get; set; } = "EBF5EE";
    public string FlyoutAccentColor { get; set; } = "3BFF53";
    public string FlyoutBorderColor { get; set; } = "23592C";

    public List<DeckKeyBinding> Bindings { get; set; } = CreateDefaultBindings();

    /// <summary>
    /// Clean, universal fresh-install defaults (zero personal paths or credentials).
    /// </summary>
    public static List<DeckKeyBinding> CreateDefaultBindings() =>
    [
        new() { KeyName = "Numpad0", Action = "Spotify Mute",      Label = "Mute",         Icon = "vol-mute.png" },
        new() { KeyName = "Numpad1", Action = "Spotify Volume -",  Label = "Vol -",        Icon = "vol-low.png" },
        new() { KeyName = "Numpad2", Action = "Toggle App",        Label = "Spotify",      ProcessOrMatch = "Spotify.exe",  LaunchTarget = @"shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", Icon = "spotify.png" },
        new() { KeyName = "Numpad3", Action = "Spotify Volume +",  Label = "Vol +",        Icon = "vol-high.png" },
        new() { KeyName = "Numpad4", Action = "Toggle App",        Label = "Discord",      ProcessOrMatch = "Discord.exe",  LaunchTarget = @"shell:AppsFolder\com.squirrel.Discord.Discord",                 Icon = "discord.png" },
        new() { KeyName = "Numpad5", Action = "Media Play/Pause",  Label = "Play / Pause", Icon = "vol-med.png" },
        new() { KeyName = "Numpad6", Action = "Toggle Chrome",     Label = "Chrome",       ProcessOrMatch = "chrome.exe",   LaunchTarget = @"shell:AppsFolder\Chrome",                                       Icon = "chrome.png" },
        new() { KeyName = "Numpad7", Action = "Toggle Explorer",   Label = "Explorer",     ProcessOrMatch = "explorer.exe", LaunchTarget = "explorer.exe",                                                   Icon = "explorer.png" },
        new() { KeyName = "Numpad8", Action = "Toggle App",        Label = "VS Code",      ProcessOrMatch = "Code.exe",     LaunchTarget = @"shell:AppsFolder\Microsoft.VisualStudioCode",                   Icon = "vscode.png" },
        new() { KeyName = "Numpad9", Action = "Media Next",        Label = "Next Track",   Icon = "vol-high.png" },
        new() { KeyName = "AppsKey", Action = "Disabled",          Label = "Custom Slot",  Icon = "" }
    ];
}

public sealed class WonderStreamDeckAddon : IWidgetAddon
{
    public string Id => "wonder-streamdeck";
    public string Name => "Stream Deck";
    public string Description => "Numpad macro deck with smart app toggling, Spotify & system volume control, media keys, custom shortcuts, 180° keypad auto-remap, and customizable flyout presets (including Seelen UI).";
    public string Version => "1.3";
    public string IconGlyph => "⌘";
    public bool EnabledByDefault => false;
    public bool IsRunning => _hook != null && _hook.IsInstalled;

    private static readonly string[] AllActions =
    [
        "Toggle App",
        "Toggle Chrome",
        "Toggle Explorer",
        "Toggle Chrome PWA",
        "Launch Target",
        "Spotify Volume +",
        "Spotify Volume -",
        "Spotify Mute",
        "System Volume +",
        "System Volume -",
        "System Mute",
        "Media Play/Pause",
        "Media Next",
        "Media Prev",
        "Send Shortcut",
        "Run Command",
        "Disabled"
    ];

    // Physical 180-degree rotation mapping on a numpad
    private static readonly Dictionary<string, string> InvertedKeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Numpad1"] = "Numpad9", ["Numpad9"] = "Numpad1",
        ["Numpad2"] = "Numpad8", ["Numpad8"] = "Numpad2",
        ["Numpad3"] = "Numpad7", ["Numpad7"] = "Numpad3",
        ["Numpad4"] = "Numpad6", ["Numpad6"] = "Numpad4",
        ["Numpad5"] = "Numpad5", ["Numpad0"] = "Numpad0",
        ["AppsKey"] = "AppsKey"
    };

    private static readonly HashSet<string> BuiltInDeckKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Numpad0", "Numpad1", "Numpad2", "Numpad3", "Numpad4",
        "Numpad5", "Numpad6", "Numpad7", "Numpad8", "Numpad9", "AppsKey"
    };

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private StreamDeckConfig _cfg = new();
    private WidgetPresetStore<StreamDeckConfig>? _presets;

    private GlobalKeyHook? _hook;
    private SeelenFlyoutOverlay? _flyout;
    private WindowToggler? _toggler;
    private SpotifyVolumeController? _spotifyVol;
    private Control? _uiMarshal;
    private string _selectedKeyName = "Numpad2";
    private string? _captureMode; // null | "add" | "rebind"

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_streamdeck.json");
        var builtIns = new Dictionary<string, Func<StreamDeckConfig>>(StringComparer.OrdinalIgnoreCase);
        foreach (string pName in SeelenFlyoutOverlay.Presets)
        {
            string cap = pName;
            builtIns[cap] = () =>
            {
                var c = new StreamDeckConfig();
                SeelenFlyoutOverlay.ApplyPresetToConfig(c, cap);
                return c;
            };
        }
        _presets = new WidgetPresetStore<StreamDeckConfig>(
            Path.Combine(host.ConfigDirectory, "StreamDeckPresets"),
            ".wwsd",
            "Stream Deck Preset",
            builtIns,
            c => c.FlyoutPreset,
            (c, n) => c.FlyoutPreset = n,
            "Wonder Neon");
        LoadConfig();
    }

    private void LoadPresetByName(string name)
    {
        if (_presets == null) return;
        var next = _presets.Load(name, out bool isBuiltIn);
        if (next == null) return;
        if (isBuiltIn)
        {
            SeelenFlyoutOverlay.ApplyPresetToConfig(_cfg, name);
        }
        else
        {
            // Preserve user's credentials, bindings, and volume mode while applying visual flyout preset
            _cfg.FlyoutPreset = name;
            _cfg.ShowFlyouts = next.ShowFlyouts;
            _cfg.FlyoutType = next.FlyoutType;
            _cfg.FlyoutPlacement = next.FlyoutPlacement;
            _cfg.FlyoutTheme = next.FlyoutTheme;
            _cfg.FlyoutFontSize = next.FlyoutFontSize;
            _cfg.FlyoutIconSize = next.FlyoutIconSize;
            _cfg.FlyoutCornerRadius = next.FlyoutCornerRadius;
            _cfg.FlyoutOpacityPct = next.FlyoutOpacityPct;
            _cfg.FlyoutMargin = next.FlyoutMargin;
            _cfg.FlyoutScale = next.FlyoutScale;
            _cfg.FlyoutDurationSec = next.FlyoutDurationSec;
            _cfg.FlyoutBgColor = next.FlyoutBgColor;
            _cfg.FlyoutFgColor = next.FlyoutFgColor;
            _cfg.FlyoutAccentColor = next.FlyoutAccentColor;
            _cfg.FlyoutBorderColor = next.FlyoutBorderColor;
        }
        SyncFlyoutOptions();
        SaveConfig();
        _flyout?.ShowVolume(75, false, $"{name} Preset");
    }

    public void Start()
    {
        if (IsRunning) return;

        // Always create a dedicated message-loop Control handle so WH_KEYBOARD_LL can BeginInvoke
        // asynchronously even when Start() runs before Application.Run() installs SynchronizationContext!
        _uiMarshal = new Control();
        _ = _uiMarshal.Handle;

        _flyout = new SeelenFlyoutOverlay();
        SyncFlyoutOptions();

        _spotifyVol = new SpotifyVolumeController();
        SyncSpotifyOptions();

        _toggler = new WindowToggler(
            showFlyout: (text, icon, dur, ov) => _flyout?.ShowLabel(text, icon, dur, ov),
            scheduleFadeOut: delay => _flyout?.ScheduleFadeOut(delay),
            getFlyoutHwnd: () => _flyout?.Handle ?? IntPtr.Zero);

        _hook = new GlobalKeyHook(OnGlobalKeyDown);
        _hook.Install();
    }

    public void Stop()
    {
        _hook?.Uninstall();
        _hook?.Dispose();
        _hook = null;

        _toggler?.Dispose();
        _toggler = null;

        _spotifyVol?.Dispose();
        _spotifyVol = null;

        _flyout?.Dispose();
        _flyout = null;

        _uiMarshal?.Dispose();
        _uiMarshal = null;
    }

    private void SyncFlyoutOptions()
    {
        _flyout?.UpdateOptions(new FlyoutOptions
        {
            Enabled = _cfg.ShowFlyouts,
            Preset = _cfg.FlyoutPreset,
            FlyoutType = _cfg.FlyoutType,
            Placement = _cfg.FlyoutPlacement,
            ThemeMode = _cfg.FlyoutTheme,
            SideMargin = _cfg.FlyoutMargin,
            DurationSec = _cfg.FlyoutDurationSec,
            Scale = _cfg.FlyoutScale,
            FontSize = _cfg.FlyoutFontSize,
            IconSize = _cfg.FlyoutIconSize,
            CornerRadius = _cfg.FlyoutCornerRadius,
            OpacityPct = _cfg.FlyoutOpacityPct,
            ShowIcon = _cfg.FlyoutShowIcon,
            ShowBorder = _cfg.FlyoutShowBorder,
            ShowShadow = _cfg.FlyoutShowShadow,
            MonospaceFont = _cfg.FlyoutMonospace,
            SegmentedBar = _cfg.FlyoutSegmentedBar,
            BgColor = _cfg.FlyoutBgColor,
            FgColor = _cfg.FlyoutFgColor,
            AccentColor = _cfg.FlyoutAccentColor,
            BorderColor = _cfg.FlyoutBorderColor
        });
    }

    private void SyncSpotifyOptions()
    {
        _spotifyVol?.Configure(_cfg.VolumeMode, _cfg.SpotifyClientId, _cfg.SpotifyClientSecret, _cfg.SpotifyRefreshToken, _cfg.SpotifyUsePkce);
    }

    private static FlyoutOverride BuildOverride(DeckKeyBinding b) => new()
    {
        Enabled = b.ShowFlyout,
        FontSize = b.FlyoutFontSize,
        IconSize = b.FlyoutIconSize,
        FlyoutType = b.FlyoutTypeOverride,
        AccentColor = b.UseCustomAccent ? b.FlyoutAccentColor : ""
    };

    private DeckKeyBinding? FindBinding(string keyName) =>
        _cfg.Bindings.FirstOrDefault(b => b.KeyName.Equals(keyName, StringComparison.OrdinalIgnoreCase));

    private bool OnGlobalKeyDown(GlobalKeyHook.KeyEvent ev)
    {
        bool noMods = !ev.Ctrl && !ev.Alt && !ev.Shift && !ev.Win;
        string baseName = GlobalKeyHook.VkToName(ev.VkCode);
        if (string.IsNullOrEmpty(baseName)) return false;

        DeckKeyBinding? binding = null;

        // 1. Plain Numpad0..9 (respects NumLock gating and 180-degree screen rotation)
        if (noMods && baseName.Length == 7 && baseName.StartsWith("Numpad", StringComparison.Ordinal) && char.IsDigit(baseName[6]))
        {
            if (_cfg.RequireNumLock && !ev.NumLockOn)
                return false;

            string logicalKey = (_cfg.AutoRotateInverted && ev.ScreenInverted && InvertedKeyMap.TryGetValue(baseName, out var mapped))
                ? mapped
                : baseName;
            binding = FindBinding(logicalKey);
        }
        else
        {
            // 2. Exact match for any key or modifier combo (e.g. AppsKey, F13, Numpad+, Ctrl+Shift+G)
            string combo = GlobalKeyHook.FormatKeyCombo(ev.VkCode, ev.Ctrl, ev.Alt, ev.Shift, ev.Win);
            binding = FindBinding(combo);
        }

        if (binding == null || binding.Action == "Disabled")
            return false;

        bool isRepeatable = binding.Action is "Spotify Volume +" or "Spotify Volume -" or "System Volume +" or "System Volume -";
        if (ev.IsRepeat && !isRepeatable)
            return true;

        var snapBinding = binding;
        var marshal = _uiMarshal;
        if (marshal != null && !marshal.IsDisposed && marshal.IsHandleCreated)
            marshal.BeginInvoke(() => ExecuteBinding(snapBinding));
        else
            ExecuteBinding(snapBinding);

        return true;
    }

    private void PreviewBindingFlyout(DeckKeyBinding b)
    {
        if (_flyout == null) return;
        var ov = BuildOverride(b);
        string title = !string.IsNullOrWhiteSpace(b.CustomFlyoutText)
            ? b.CustomFlyoutText
            : (string.IsNullOrWhiteSpace(b.Label) ? b.KeyName : b.Label);

        bool isVol = b.Action is "Spotify Volume +" or "Spotify Volume -" or "Spotify Mute"
                              or "System Volume +" or "System Volume -" or "System Mute";
        if (isVol)
        {
            bool muted = b.Action is "Spotify Mute" or "System Mute";
            string? icoOv = string.IsNullOrWhiteSpace(b.Icon) || b.Icon.StartsWith("vol-", StringComparison.OrdinalIgnoreCase) ? null : b.Icon;
            _flyout.ShowVolume(muted ? 0 : 70, muted, title, icoOv, ov);
        }
        else
        {
            string msg = !string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? b.CustomFlyoutText : $"{title} • Preview";
            _flyout.ShowLabel(msg, b.Icon, 2200, ov);
        }
    }

    private void ExecuteBinding(DeckKeyBinding b)
    {
        if (!IsRunning) return;
        int step = Math.Clamp(_cfg.VolumeStep, 1, 25);
        var ov = BuildOverride(b);
        string title = !string.IsNullOrWhiteSpace(b.CustomFlyoutText)
            ? b.CustomFlyoutText
            : (string.IsNullOrWhiteSpace(b.Label) ? b.KeyName : b.Label);
        string? customVolIcon = string.IsNullOrWhiteSpace(b.Icon) || b.Icon.StartsWith("vol-", StringComparison.OrdinalIgnoreCase)
            ? null : b.Icon;

        switch (b.Action)
        {
            case "Spotify Volume +":
                if (_spotifyVol != null)
                {
                    var (pct, muted) = _spotifyVol.AdjustVolume(step);
                    _flyout?.ShowVolume(pct, muted, string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? "Spotify" : b.CustomFlyoutText, customVolIcon, ov);
                }
                break;

            case "Spotify Volume -":
                if (_spotifyVol != null)
                {
                    var (pct, muted) = _spotifyVol.AdjustVolume(-step);
                    _flyout?.ShowVolume(pct, muted, string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? "Spotify" : b.CustomFlyoutText, customVolIcon, ov);
                }
                break;

            case "Spotify Mute":
                if (_spotifyVol != null)
                {
                    var (pct, muted) = _spotifyVol.ToggleMute();
                    _flyout?.ShowVolume(pct, muted, string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? "Spotify" : b.CustomFlyoutText, customVolIcon, ov);
                }
                break;

            case "System Volume +":
            {
                var (pct, muted) = SpotifyVolumeController.AdjustSystemVolume(step);
                _flyout?.ShowVolume(pct, muted, string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? "System Volume" : b.CustomFlyoutText, customVolIcon, ov);
                break;
            }

            case "System Volume -":
            {
                var (pct, muted) = SpotifyVolumeController.AdjustSystemVolume(-step);
                _flyout?.ShowVolume(pct, muted, string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? "System Volume" : b.CustomFlyoutText, customVolIcon, ov);
                break;
            }

            case "System Mute":
            {
                var (pct, muted) = SpotifyVolumeController.ToggleSystemMute();
                _flyout?.ShowVolume(pct, muted, string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? "System Volume" : b.CustomFlyoutText, customVolIcon, ov);
                break;
            }

            case "Media Play/Pause":
                SpotifyVolumeController.SendMediaKey(SpotifyVolumeController.VK_MEDIA_PLAY_PAUSE);
                _flyout?.ShowLabel(string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? $"{title} • Toggled" : b.CustomFlyoutText, b.Icon, 1400, ov);
                break;

            case "Media Next":
                SpotifyVolumeController.SendMediaKey(SpotifyVolumeController.VK_MEDIA_NEXT_TRACK);
                _flyout?.ShowLabel(string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? $"{title} • Skipped" : b.CustomFlyoutText, b.Icon, 1400, ov);
                break;

            case "Media Prev":
                SpotifyVolumeController.SendMediaKey(SpotifyVolumeController.VK_MEDIA_PREV_TRACK);
                _flyout?.ShowLabel(string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? $"{title} • Previous" : b.CustomFlyoutText, b.Icon, 1400, ov);
                break;

            case "Send Shortcut":
                SpotifyVolumeController.SendShortcut(b.ProcessOrMatch);
                _flyout?.ShowLabel(string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? $"{title} • {b.ProcessOrMatch}" : b.CustomFlyoutText, b.Icon, 1400, ov);
                break;

            case "Run Command":
                if (!string.IsNullOrWhiteSpace(b.LaunchTarget))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo("cmd.exe", $"/c {b.LaunchTarget}")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                    }
                    catch { }
                }
                _flyout?.ShowLabel(string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? $"{title} • Executed" : b.CustomFlyoutText, b.Icon, 1400, ov);
                break;

            case "Toggle App":
                _toggler?.ToggleApp(b.ProcessOrMatch, b.LaunchTarget, title, b.Icon,
                    minimizeOnActive: b.ActiveBehavior == "Minimize", ov);
                break;

            case "Toggle Chrome":
                _toggler?.ToggleChrome(b.LaunchTarget, title, b.Icon,
                    minimizeOnActive: b.ActiveBehavior == "Minimize", ov);
                break;

            case "Toggle Explorer":
                _toggler?.ToggleExplorer(b.LaunchTarget, title, b.Icon,
                    minimizeOnActive: b.ActiveBehavior == "Minimize", ov);
                break;

            case "Toggle Chrome PWA":
                _toggler?.TogglePwa(b.ProcessOrMatch, b.LaunchTarget, title, b.Icon,
                    minimizeOnActive: b.ActiveBehavior != "Close & Restore Prev", ov);
                break;

            case "Launch Target":
                _flyout?.ShowLabel(string.IsNullOrWhiteSpace(b.CustomFlyoutText) ? $"{title} • Launched" : b.CustomFlyoutText, b.Icon, 1400, ov);
                WindowToggler.LaunchTarget(b.LaunchTarget);
                break;
        }
    }

    public void AutoCenter() { }

    public void ResetDefaults()
    {
        _cfg = new StreamDeckConfig();
        SaveConfig();
        SyncFlyoutOptions();
        SyncSpotifyOptions();
    }

    public Control CreateSettingsView(int contentWidth)
    {
        WonderScrollPanel? scrollRef = null;
        Action triggerRebuild = () => _host?.OpenDashboard(Id);

        var scroll = WidgetSettingsRenderer.Render(() =>
        {
            bool nlOn = GlobalKeyHook.IsNumLockOn();
            bool inv = GlobalKeyHook.IsScreenInverted();
            string lastKey = string.IsNullOrEmpty(_hook?.LastKeySummary) ? "" : $"  /  LAST: {_hook.LastKeySummary.ToUpperInvariant()}";
            string statusLine = $"HOOK: {(IsRunning ? "ACTIVE" : "PAUSED")}  /  NUMLOCK: {(nlOn ? "ON" : "OFF")}  /  DISPLAY: {(inv ? "180°" : "NORMAL")}{lastKey}";

            var appearance = new List<SettingItem>();
            if (_presets != null)
                appearance.AddRange(_presets.BuildSettingItems("Stream Deck Preset", () => _cfg, LoadPresetByName, SaveConfig));

            if (_cfg.ShowFlyouts)
            {
                string normalizedTheme = _cfg.FlyoutTheme == "Seelen Auto" ? "Auto (Windows)" : _cfg.FlyoutTheme;
                appearance.AddRange([
                    new DropdownItem("Notification Style", SeelenFlyoutOverlay.FlyoutTypes, _cfg.FlyoutType,
                        v => { _cfg.FlyoutType = v; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowVolume(75, false, $"Style: {v}"); },
                        Span: SettingSpan.Half),
                    new DropdownItem("Screen Placement", ["Top Center", "Bottom Center", "Top Left", "Top Right", "Bottom Left", "Bottom Right"], _cfg.FlyoutPlacement,
                        v => { _cfg.FlyoutPlacement = v; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowLabel("Stream Deck • Position", "spotify.png", 1800); },
                        Span: SettingSpan.Half),
                    new SegmentedItem("Theme", ["Auto (Windows)", "Custom"], normalizedTheme,
                        v => { _cfg.FlyoutTheme = v; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); },
                        Span: SettingSpan.Full, RebuildOnChange: true),
                    new ActionRowItem(null,
                    [
                        new SettingAction("Test Volume Flyout", () => _flyout?.ShowVolume(75, false, "Spotify"), Primary: true),
                        new SettingAction("Test Label Flyout", () => _flyout?.ShowLabel("Spotify • Focused", "spotify.png", 2000))
                    ]),
                    new SliderItem("Font Size", 10f, 26f, _cfg.FlyoutFontSize, " px", 1,
                        v => { _cfg.FlyoutFontSize = v; SyncFlyoutOptions(); }, _ => SaveConfig(), Span: SettingSpan.Third),
                    new SliderItem("Icon Size", 12f, 36f, _cfg.FlyoutIconSize, " px", 0,
                        v => { _cfg.FlyoutIconSize = v; SyncFlyoutOptions(); }, _ => SaveConfig(), Span: SettingSpan.Third),
                    new StepperItem("Corner Radius", 0, 28, _cfg.FlyoutCornerRadius, 1, " px",
                        v => { _cfg.FlyoutCornerRadius = v; SyncFlyoutOptions(); SaveConfig(); }, Span: SettingSpan.Third),
                    new SliderItem("Opacity", 40, 100, _cfg.FlyoutOpacityPct, "%", 0,
                        v => { _cfg.FlyoutOpacityPct = (int)v; SyncFlyoutOptions(); }, _ => SaveConfig(), Span: SettingSpan.Third),
                    new SliderItem("Side Margin", 0, 200, Math.Clamp(_cfg.FlyoutMargin, 0, 200), " px", 0,
                        v => { _cfg.FlyoutMargin = (int)v; SyncFlyoutOptions(); }, _ => SaveConfig(), Span: SettingSpan.Third),
                    new SliderItem("Scale", 0.75f, 1.50f, _cfg.FlyoutScale, "x", 2,
                        v => { _cfg.FlyoutScale = v; SyncFlyoutOptions(); }, _ => SaveConfig(), Span: SettingSpan.Third),
                    new SliderItem("Duration", 1.0f, 8.0f, _cfg.FlyoutDurationSec, " s", 1,
                        v => { _cfg.FlyoutDurationSec = v; SyncFlyoutOptions(); }, _ => SaveConfig(), Span: SettingSpan.Full)
                ]);

                if (normalizedTheme == "Custom")
                {
                    appearance.AddRange([
                        new ColorItem("Card Bg", _cfg.FlyoutBgColor, h => { _cfg.FlyoutBgColor = h; SyncFlyoutOptions(); SaveConfig(); }, Span: SettingSpan.Half),
                        new ColorItem("Text", _cfg.FlyoutFgColor, h => { _cfg.FlyoutFgColor = h; SyncFlyoutOptions(); SaveConfig(); }, Span: SettingSpan.Half),
                        new ColorItem("Accent", _cfg.FlyoutAccentColor, h => { _cfg.FlyoutAccentColor = h; SyncFlyoutOptions(); SaveConfig(); }, Span: SettingSpan.Half),
                        new ColorItem("Border", _cfg.FlyoutBorderColor, h => { _cfg.FlyoutBorderColor = h; SyncFlyoutOptions(); SaveConfig(); }, Span: SettingSpan.Half)
                    ]);
                }
            }

            var behavior = new List<SettingItem>
            {
                new SegmentedItem("Volume Control Mode", ["Local App Mixer", "Spotify API"], _cfg.VolumeMode,
                    v => { _cfg.VolumeMode = v; SyncSpotifyOptions(); SaveConfig(); },
                    Span: SettingSpan.Half, RebuildOnChange: true),
                new StepperItem("Volume Step", 1, 20, _cfg.VolumeStep, 1, "%",
                    v => { _cfg.VolumeStep = v; SaveConfig(); },
                    Span: SettingSpan.Half),
                new ToggleItem("Require NumLock", _cfg.RequireNumLock,
                    v => { _cfg.RequireNumLock = v; SaveConfig(); }, Span: SettingSpan.Half),
                new ToggleItem("Show On-Screen Notifications", _cfg.ShowFlyouts,
                    v => { _cfg.ShowFlyouts = v; SyncFlyoutOptions(); SaveConfig(); }, Span: SettingSpan.Half, RebuildOnChange: true)
            };

            var dataSource = new List<SettingItem>
            {
                new CustomSlotItem("Macro Deck & Button Editor", w => BuildMacroDeckPanel(w, triggerRebuild))
            };

            if (_cfg.VolumeMode == "Spotify API")
            {
                dataSource.AddRange([
                    new TextItem("Spotify Client ID", _cfg.SpotifyClientId, v => { _cfg.SpotifyClientId = v; SyncSpotifyOptions(); SaveConfig(); }, Mono: true, Span: SettingSpan.Half),
                    new TextItem("Spotify Client Secret (legacy)", _cfg.SpotifyClientSecret, v => { _cfg.SpotifyClientSecret = v; SyncSpotifyOptions(); SaveConfig(); }, Password: true, Mono: true, Span: SettingSpan.Half),
                    new TextItem("Spotify Refresh Token", _cfg.SpotifyRefreshToken, v => { _cfg.SpotifyRefreshToken = v; SyncSpotifyOptions(); SaveConfig(); }, Password: true, Mono: true, Span: SettingSpan.Full),
                    new TextItem("Spotify Redirect URI (must match Spotify Developer Dashboard)",
                        string.IsNullOrWhiteSpace(_cfg.SpotifyRedirectUri) ? SpotifyOAuthFlow.DefaultRedirectUri : _cfg.SpotifyRedirectUri,
                        v => { _cfg.SpotifyRedirectUri = string.IsNullOrWhiteSpace(v) ? SpotifyOAuthFlow.DefaultRedirectUri : v.Trim(); SaveConfig(); },
                        Mono: true, Span: SettingSpan.Full),
                    new ActionRowItem(null,
                    [
                        new SettingAction("Get Refresh Token", () => _ = RunSpotifyOAuthAsync(triggerRebuild), Primary: true, FixedWidth: 168)
                    ])
                ]);
            }

            return new WidgetSettingsSchema
            {
                Title = Name,
                Version = Version,
                Description = Description,
                InitialStatusText = statusLine,
                OnResetDefaults = ResetDefaults,
                Appearance = appearance,
                Behavior = behavior,
                DataSource = dataSource
            };
        }, contentWidth);

        scrollRef = scroll;
        scroll.Disposed += (_, _) =>
        {
            if (_captureMode != null)
            {
                _captureMode = null;
                _hook?.CancelCapture();
            }
        };
        return scroll;
    }

    private async Task RunSpotifyOAuthAsync(Action onUpdated)
    {
        if (string.IsNullOrWhiteSpace(_cfg.SpotifyClientId))
        {
            MessageBox.Show("Enter your Spotify Client ID first.", "Spotify Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string activeRedirectUri = string.IsNullOrWhiteSpace(_cfg.SpotifyRedirectUri)
            ? SpotifyOAuthFlow.DefaultRedirectUri
            : _cfg.SpotifyRedirectUri.Trim();

        MessageBox.Show(
            $"In the Spotify Developer Dashboard, add this exact Redirect URI to your app and save it:\n\n{activeRedirectUri}\n\nThen approve Wonder Widgets in the browser that opens. A Client Secret is not needed for this PKCE flow.",
            "Spotify Setup",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            _cfg.SpotifyRefreshToken = await SpotifyOAuthFlow.GetRefreshTokenAsync(_cfg.SpotifyClientId, activeRedirectUri, timeout.Token);
            _cfg.SpotifyUsePkce = true;
            SaveConfig();
            SyncSpotifyOptions();
            MessageBox.Show("Spotify is connected. Your refresh token has been saved in the local Wonder Widgets configuration.", "Spotify Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            onUpdated();
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show("Spotify authorization timed out. Please try again.", "Spotify Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not get a Spotify refresh token:\n\n{ex.Message}", "Spotify Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private Control BuildMacroDeckPanel(int innerW, Action rebuildFull)
    {
        var host = new Panel { Size = new Size(innerW, 200), BackColor = Color.Transparent };
        string[] iconNames = SeelenFlyoutOverlay.GetBuiltInIconNames();
        int halfW = (innerW - 12) / 2;
        int colW = (innerW - 24) / 3;
        int colStep = colW + 12;

        void RebuildDeck()
        {
            host.SuspendLayout();
            foreach (Control c in host.Controls) c.Dispose();
            host.Controls.Clear();

            int dy = 0;
            string[][] gridRows =
            [
                ["Numpad7", "Numpad8", "Numpad9"],
                ["Numpad4", "Numpad5", "Numpad6"],
                ["Numpad1", "Numpad2", "Numpad3"],
                ["Numpad0", "AppsKey"]
            ];

            int tileGap = 8;
            int tileW = (innerW - tileGap * 2) / 3;
            int tileH = 52;

            for (int r = 0; r < gridRows.Length; r++)
            {
                var row = gridRows[r];
                for (int c = 0; c < row.Length; c++)
                {
                    string keyName = row[c];
                    var b = FindBinding(keyName) ?? new DeckKeyBinding { KeyName = keyName };
                    int w = (r == 3 && c == 0) ? (tileW * 2 + tileGap) : tileW;
                    int x = (r == 3 && c == 1) ? (tileW * 2 + tileGap * 2) : c * (tileW + tileGap);
                    int y = dy + r * (tileH + 8);
                    Bitmap? ico = _flyout?.GetIcon(b.Icon);

                    var tile = new DeckKeyTile(keyName, string.IsNullOrWhiteSpace(b.Label) ? b.Action : b.Label, b.Action, ico,
                        selected: keyName.Equals(_selectedKeyName, StringComparison.OrdinalIgnoreCase), w, tileH)
                    { Location = new Point(x, y) };
                    tile.Click += (_, _) => { _selectedKeyName = keyName; RebuildDeck(); };
                    host.Controls.Add(tile);
                }
            }
            dy += gridRows.Length * (tileH + 8) + 10;

            var customBindings = _cfg.Bindings.Where(b => !BuiltInDeckKeys.Contains(b.KeyName)).ToList();
            host.Controls.Add(new Label
            {
                Text = customBindings.Count == 0 ? "CUSTOM KEYS (ANY KEY OR COMBO)" : $"CUSTOM KEYS ({customBindings.Count})",
                Location = new Point(0, dy + 6),
                AutoSize = true,
                ForeColor = WonderTheme.TextMetadata,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontMicro
            });

            bool addingNow = _captureMode == "add";
            int addBtnW = addingNow ? 220 : 108;
            var btnAddKey = new WonderButton(addingNow ? "Press any key (Esc cancel)..." : "+ Add Key", addBtnW, 28, primary: !addingNow, danger: addingNow)
            { Location = new Point(innerW - addBtnW, dy) };
            btnAddKey.Click += (_, _) =>
            {
                if (_captureMode == "add") { _captureMode = null; _hook?.CancelCapture(); RebuildDeck(); return; }
                if (_hook == null || !_hook.IsInstalled) Start();
                _captureMode = "add";
                RebuildDeck();
                _hook?.BeginCapture(_uiMarshal, capturedKey =>
                {
                    _captureMode = null;
                    if (!string.IsNullOrWhiteSpace(capturedKey))
                    {
                        if (FindBinding(capturedKey) == null)
                        {
                            _cfg.Bindings.Add(new DeckKeyBinding { KeyName = capturedKey, Action = "Launch Target", Label = capturedKey, Icon = "" });
                            SaveConfig();
                        }
                        _selectedKeyName = capturedKey;
                    }
                    RebuildDeck();
                });
            };
            host.Controls.Add(btnAddKey);
            dy += 36;

            if (customBindings.Count > 0)
            {
                for (int i = 0; i < customBindings.Count; i++)
                {
                    var cb = customBindings[i];
                    int r = i / 3, c = i % 3;
                    var tile = new DeckKeyTile(cb.KeyName, string.IsNullOrWhiteSpace(cb.Label) ? cb.Action : cb.Label, cb.Action, _flyout?.GetIcon(cb.Icon),
                        selected: cb.KeyName.Equals(_selectedKeyName, StringComparison.OrdinalIgnoreCase), tileW, tileH)
                    { Location = new Point(c * (tileW + tileGap), dy + r * (tileH + 8)) };
                    string capName = cb.KeyName;
                    tile.Click += (_, _) => { _selectedKeyName = capName; RebuildDeck(); };
                    host.Controls.Add(tile);
                }
                dy += ((customBindings.Count + 2) / 3) * (tileH + 8) + 8;
            }

            var sel = FindBinding(_selectedKeyName);
            if (sel == null) { sel = new DeckKeyBinding { KeyName = _selectedKeyName }; _cfg.Bindings.Add(sel); }
            bool isCustomKey = !BuiltInDeckKeys.Contains(sel.KeyName);

            host.Controls.Add(new Label
            {
                Text = $"SELECTED KEY: {sel.KeyName.ToUpperInvariant()}",
                Location = new Point(0, dy + 5),
                AutoSize = true,
                ForeColor = WonderTheme.Accent,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontMicro
            });

            int rx = innerW;
            var btnTestKey = new WonderButton("Trigger", 86, 28, primary: true) { Location = new Point(rx - 86, dy) };
            btnTestKey.Click += (_, _) => ExecuteBinding(sel);
            rx -= 94;
            var btnPreviewKey = new WonderButton("Preview", 80, 28) { Location = new Point(rx - 80, dy) };
            btnPreviewKey.Click += (_, _) => PreviewBindingFlyout(sel);
            rx -= 88;
            host.Controls.AddRange([btnPreviewKey, btnTestKey]);

            if (isCustomKey)
            {
                var btnRemoveKey = new WonderButton("Remove", 74, 28, danger: true) { Location = new Point(rx - 74, dy) };
                btnRemoveKey.Click += (_, _) => { _cfg.Bindings.Remove(sel); _selectedKeyName = "Numpad2"; SaveConfig(); RebuildDeck(); };
                rx -= 82;
                bool rebindingNow = _captureMode == "rebind";
                int rbW = rebindingNow ? 140 : 76;
                var btnRebind = new WonderButton(rebindingNow ? "Press key..." : "Rebind", rbW, 28, danger: rebindingNow) { Location = new Point(rx - rbW, dy) };
                btnRebind.Click += (_, _) =>
                {
                    if (_captureMode == "rebind") { _captureMode = null; _hook?.CancelCapture(); RebuildDeck(); return; }
                    if (_hook == null || !_hook.IsInstalled) Start();
                    _captureMode = "rebind";
                    RebuildDeck();
                    _hook?.BeginCapture(_uiMarshal, capturedKey =>
                    {
                        _captureMode = null;
                        if (!string.IsNullOrWhiteSpace(capturedKey) && FindBinding(capturedKey) == null)
                        {
                            sel.KeyName = capturedKey;
                            _selectedKeyName = capturedKey;
                            SaveConfig();
                        }
                        RebuildDeck();
                    });
                };
                host.Controls.AddRange([btnRemoveKey, btnRebind]);
            }
            dy += 36;

            host.Controls.Add(MakeFieldLabel("BUTTON ACTION", 0, dy));
            host.Controls.Add(MakeFieldLabel("DISPLAY LABEL", halfW + 12, dy));
            dy += 18;

            var ddAct = new WonderDropdown(AllActions, sel.Action, halfW, 32) { Location = new Point(0, dy) };
            ddAct.SelectionChanged += v => { sel.Action = v; SaveConfig(); RebuildDeck(); };
            var tbLabel = MakeDarkTextBox(sel.Label, halfW, v => { sel.Label = v; SaveConfig(); });
            tbLabel.Location = new Point(halfW + 12, dy);
            host.Controls.AddRange([ddAct, tbLabel]);
            dy += 42;

            if (sel.Action != "Disabled")
            {
                bool isToggleAction = sel.Action is "Toggle App" or "Toggle Chrome" or "Toggle Explorer" or "Toggle Chrome PWA";
                bool needsProc = sel.Action is "Toggle App" or "Toggle Chrome PWA" or "Send Shortcut";
                bool needsTarget = sel.Action is "Toggle App" or "Toggle Chrome" or "Toggle Explorer" or "Toggle Chrome PWA" or "Launch Target" or "Run Command";

                if (isToggleAction)
                {
                    host.Controls.Add(MakeFieldLabel("WHEN ALREADY FOCUSED", 0, dy));
                    if (needsProc)
                        host.Controls.Add(MakeFieldLabel(sel.Action == "Toggle Chrome PWA" ? "WINDOW TITLE MATCH" : "PROCESS NAME (.EXE)", halfW + 12, dy));
                    dy += 18;
                    string curBeh = string.IsNullOrWhiteSpace(sel.ActiveBehavior) ? "Default" : sel.ActiveBehavior;
                    var pBeh = new WonderPillSelector(["Default", "Close & Restore Prev", "Minimize"], curBeh, needsProc ? halfW : innerW, 32) { Location = new Point(0, dy) };
                    pBeh.SelectionChanged += v => { sel.ActiveBehavior = v; SaveConfig(); };
                    host.Controls.Add(pBeh);
                    if (needsProc)
                    {
                        var tbProc = MakeDarkTextBox(sel.ProcessOrMatch, halfW, v => { sel.ProcessOrMatch = v; SaveConfig(); });
                        tbProc.Location = new Point(halfW + 12, dy);
                        host.Controls.Add(tbProc);
                    }
                    dy += 42;
                }
                else if (needsProc)
                {
                    host.Controls.Add(MakeFieldLabel("SHORTCUT COMBO (E.G. CTRL+SHIFT+M, WIN+D)", 0, dy));
                    dy += 18;
                    var tbProc = MakeDarkTextBox(sel.ProcessOrMatch, innerW, v => { sel.ProcessOrMatch = v; SaveConfig(); });
                    tbProc.Location = new Point(0, dy);
                    host.Controls.Add(tbProc);
                    dy += 42;
                }

                if (needsTarget)
                {
                    host.Controls.Add(MakeFieldLabel(sel.Action == "Run Command" ? "COMMAND LINE" : "LAUNCH TARGET (.EXE / .LNK / URL / 1-9 PIN)", 0, dy));
                    dy += 18;
                    if (sel.Action == "Run Command")
                    {
                        var tbTarget = MakeDarkTextBox(sel.LaunchTarget, innerW, v => { sel.LaunchTarget = v; SaveConfig(); });
                        tbTarget.Location = new Point(0, dy);
                        host.Controls.Add(tbTarget);
                    }
                    else
                    {
                        var tbTarget = MakeDarkTextBox(sel.LaunchTarget, innerW - 86, v => { sel.LaunchTarget = v; SaveConfig(); });
                        tbTarget.Location = new Point(0, dy);
                        var btnBrowseExe = new WonderButton("Browse", 78, 32) { Location = new Point(innerW - 78, dy) };
                        btnBrowseExe.Click += (_, _) =>
                        {
                            using var dlg = new OpenFileDialog { Title = "Choose Application or Shortcut", Filter = "Programs & Shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All Files (*.*)|*.*" };
                            if (dlg.ShowDialog() == DialogResult.OK)
                            {
                                sel.LaunchTarget = dlg.FileName;
                                if (string.IsNullOrWhiteSpace(sel.ProcessOrMatch) && dlg.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                    sel.ProcessOrMatch = Path.GetFileName(dlg.FileName);
                                if (string.IsNullOrWhiteSpace(sel.Label))
                                    sel.Label = Path.GetFileNameWithoutExtension(dlg.FileName);
                                SaveConfig();
                                RebuildDeck();
                            }
                        };
                        host.Controls.AddRange([tbTarget, btnBrowseExe]);
                    }
                    dy += 42;
                }

                var tKeyFly = new WonderToggle("Show Notification for This Key", sel.ShowFlyout, innerW) { Location = new Point(0, dy) };
                tKeyFly.Toggled += v => { sel.ShowFlyout = v; SaveConfig(); RebuildDeck(); };
                host.Controls.Add(tKeyFly);
                dy += 34;

                if (sel.ShowFlyout)
                {
                    host.Controls.Add(MakeFieldLabel("ICON", 0, dy));
                    host.Controls.Add(MakeFieldLabel("STYLE OVERRIDE", halfW + 12, dy));
                    dy += 18;
                    string curIconSel = string.IsNullOrWhiteSpace(sel.Icon) ? "(None)"
                        : (iconNames.Contains(sel.Icon, StringComparer.OrdinalIgnoreCase) ? sel.Icon : Path.GetFileName(sel.Icon));
                    string[] ddIconItems = iconNames.Contains(curIconSel, StringComparer.OrdinalIgnoreCase) ? iconNames : [.. iconNames, curIconSel];
                    var ddIcon = new WonderDropdown(ddIconItems, curIconSel, halfW - 84, 32) { Location = new Point(0, dy) };
                    ddIcon.SelectionChanged += v => { sel.Icon = v == "(None)" ? "" : v; SaveConfig(); RebuildDeck(); };
                    var btnBrowseIco = new WonderButton("PNG...", 76, 32) { Location = new Point(halfW - 76, dy) };
                    btnBrowseIco.Click += (_, _) =>
                    {
                        using var dlg = new OpenFileDialog { Title = "Choose Icon PNG", Filter = "PNG Icon (*.png)|*.png|All Images (*.png;*.ico)|*.png;*.ico" };
                        if (dlg.ShowDialog() == DialogResult.OK) { sel.Icon = dlg.FileName; SaveConfig(); RebuildDeck(); }
                    };
                    var ddKeyType = new WonderDropdown(SeelenFlyoutOverlay.PerKeyFlyoutTypes,
                        string.IsNullOrWhiteSpace(sel.FlyoutTypeOverride) ? "Inherit" : sel.FlyoutTypeOverride, halfW, 32)
                    { Location = new Point(halfW + 12, dy) };
                    ddKeyType.SelectionChanged += v => { sel.FlyoutTypeOverride = v; SaveConfig(); PreviewBindingFlyout(sel); };
                    host.Controls.AddRange([ddIcon, btnBrowseIco, ddKeyType]);
                    dy += 42;

                    host.Controls.Add(MakeFieldLabel("CUSTOM NOTIFICATION TEXT (OPTIONAL)", 0, dy));
                    dy += 18;
                    var tbCustomFly = MakeDarkTextBox(sel.CustomFlyoutText, halfW, v => { sel.CustomFlyoutText = v; SaveConfig(); });
                    tbCustomFly.Location = new Point(0, dy);
                    var cKeyAc = new WonderColorChip("Accent", sel.FlyoutAccentColor, halfW) { Location = new Point(halfW + 12, dy) };
                    cKeyAc.ColorPicked += h => { sel.FlyoutAccentColor = h; sel.UseCustomAccent = true; SaveConfig(); PreviewBindingFlyout(sel); };
                    host.Controls.AddRange([tbCustomFly, cKeyAc]);
                    dy += 40;
                }
            }

            int oldH = host.Height;
            host.Height = dy;
            host.ResumeLayout(true);

            if (oldH != dy && host.Parent is Panel card && card.Parent is Panel inner)
            {
                int delta = dy - oldH;
                card.Height += delta;
                inner.Height += delta;
            }
        }

        RebuildDeck();
        return host;
    }

    private static Label MakeFieldLabel(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        ForeColor = WonderTheme.TextMuted,
        BackColor = Color.Transparent,
        Font = WonderTheme.FontSmall
    };

    private static Panel MakeDarkTextBox(string initial, int width, Action<string> onChanged, bool password = false) =>
        new WonderTextBox(initial, width, onChanged, password: password, height: 32);

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                _cfg = JsonSerializer.Deserialize<StreamDeckConfig>(File.ReadAllText(_cfgPath)) ?? new StreamDeckConfig();
                if (_cfg.Bindings == null || _cfg.Bindings.Count == 0)
                    _cfg.Bindings = StreamDeckConfig.CreateDefaultBindings();
            }
            else
            {
                _cfg = new StreamDeckConfig();
                SaveConfig();
            }
        }
        catch { _cfg = new StreamDeckConfig(); }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    public void Dispose() => Stop();
}

internal sealed class DeckKeyTile : Control
{
    private readonly string _keyLabel;
    private readonly string _title;
    private readonly string _sub;
    private readonly Bitmap? _icon;
    private readonly bool _selected;
    private bool _hover;

    public DeckKeyTile(string keyName, string title, string action, Bitmap? icon, bool selected, int width, int height)
    {
        _keyLabel = keyName.Equals("AppsKey", StringComparison.OrdinalIgnoreCase)
            ? "MENU"
            : keyName.Replace("Numpad", "NUM ");
        _title = title;
        _sub = action == "Disabled" ? "Disabled" : action;
        _icon = icon;
        _selected = selected;
        Size = new Size(width, height);
        BackColor = WonderTheme.BgCard;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = WonderTheme.RoundRect(r, 11);
        using var bg = new SolidBrush(_selected ? Color.FromArgb(42, 59, 255, 83) : (_hover ? WonderTheme.BgHover : WonderTheme.BgInput));
        using var bd = new Pen(_selected ? WonderTheme.Brand500 : (_hover ? WonderTheme.Brand600 : WonderTheme.Border), _selected ? 1.6f : 1f);
        g.FillPath(bg, p);
        g.DrawPath(bd, p);

        using var keyBr = new SolidBrush(_selected ? WonderTheme.Brand400 : WonderTheme.TextMuted);
        using var fmtR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(_keyLabel, WonderTheme.FontMono, keyBr, new RectangleF(8, 6, Width - 16, 16), fmtR);

        float tx = 12f;
        if (_icon != null)
        {
            g.DrawImage(_icon, new RectangleF(12f, (Height - 24f) * 0.5f, 24f, 24f));
            tx = 44f;
        }

        using var titleBr = new SolidBrush(_selected ? WonderTheme.Brand300 : WonderTheme.TextMain);
        using var subBr = new SolidBrush(WonderTheme.TextMuted);
        using var fmtL = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(_title, WonderTheme.FontSection, titleBr, new RectangleF(tx, 10f, MathF.Max(20f, Width - tx - 56f), 19f), fmtL);
        g.DrawString(_sub, WonderTheme.FontSmall, subBr, new RectangleF(tx, 30f, MathF.Max(20f, Width - tx - 10f), 16f), fmtL);
    }
}
