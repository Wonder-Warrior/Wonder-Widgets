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
        LoadConfig();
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
        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        scroll.Disposed += (_, _) =>
        {
            if (_captureMode != null)
            {
                _captureMode = null;
                _hook?.CancelCapture();
            }
        };
        int cw = Math.Max(580, contentWidth);
        const int padX = 18;
        int innerW = cw - padX * 2;
        const int colGap = 14;
        int colW = (innerW - colGap * 2) / 3;
        int colStep = colW + colGap;

        void RebuildCards(bool preserveScroll)
        {
            if (scroll.IsDisposed) return;
            var cards = new List<Control>();
            string[] iconNames = SeelenFlyoutOverlay.GetBuiltInIconNames();

            // Header Info Card
            var cInfo = new WonderCard("", cw, 92);
            cInfo.Controls.Add(new Label
            {
                Text = $"{IconGlyph}  {Name}   v{Version}",
                Location = new Point(padX, 14),
                AutoSize = true,
                ForeColor = WonderTheme.Brand400,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontTitle
            });
            cInfo.Controls.Add(new Label
            {
                Text = Description,
                Location = new Point(padX, 38),
                Size = new Size(innerW, 46),
                ForeColor = WonderTheme.TextMuted,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            });
            cards.Add(cInfo);

            // =====================================================================
            // Card 1: Interactive Numpad Deck + Selected Button Action & Flyout Editor
            // =====================================================================
            var deckCtrls = new List<Control>();
            int dy = 48;

            bool nlOn = GlobalKeyHook.IsNumLockOn();
            bool inv = GlobalKeyHook.IsScreenInverted();
            string lastKey = string.IsNullOrEmpty(_hook?.LastKeySummary) ? "" : $"   •   Last: {_hook.LastKeySummary}";
            deckCtrls.Add(new Label
            {
                Text = $"●  Hook: {(IsRunning ? "Active" : "Paused")}   •   NumLock: {(nlOn ? "ON" : "OFF")}   •   Display: {(inv ? "180° Inverted" : "Normal")}{lastKey}",
                Location = new Point(padX, dy),
                Size = new Size(innerW - 96, 20),
                ForeColor = IsRunning ? WonderTheme.Brand400 : WonderTheme.TextMuted,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            });
            var btnReset = new WonderButton("Reset", 86, 28, danger: true) { Location = new Point(cw - padX - 86, dy - 4) };
            btnReset.Click += (_, _) => { ResetDefaults(); RebuildCards(preserveScroll: true); };
            deckCtrls.Add(btnReset);
            dy += 30;

            // Visual Numpad Grid: [7 8 9], [4 5 6], [1 2 3], [0 (wide) | AppsKey]
            string[][] gridRows =
            [
                ["Numpad7", "Numpad8", "Numpad9"],
                ["Numpad4", "Numpad5", "Numpad6"],
                ["Numpad1", "Numpad2", "Numpad3"],
                ["Numpad0", "AppsKey"]
            ];

            int tileGap = 10;
            int tileW = (innerW - tileGap * 2) / 3;
            int tileH = 54;

            for (int r = 0; r < gridRows.Length; r++)
            {
                var row = gridRows[r];
                for (int c = 0; c < row.Length; c++)
                {
                    string keyName = row[c];
                    var b = FindBinding(keyName) ?? new DeckKeyBinding { KeyName = keyName };
                    int w = (r == 3 && c == 0) ? (tileW * 2 + tileGap) : tileW;
                    int x = padX + (r == 3 && c == 1 ? (tileW * 2 + tileGap * 2) : c * (tileW + tileGap));
                    int y = dy + r * (tileH + 8);
                    Bitmap? ico = _flyout?.GetIcon(b.Icon);

                    var tile = new DeckKeyTile(keyName, string.IsNullOrWhiteSpace(b.Label) ? b.Action : b.Label, b.Action, ico,
                        selected: keyName.Equals(_selectedKeyName, StringComparison.OrdinalIgnoreCase), w, tileH)
                    {
                        Location = new Point(x, y)
                    };
                    tile.Click += (_, _) =>
                    {
                        _selectedKeyName = keyName;
                        RebuildCards(preserveScroll: true);
                    };
                    deckCtrls.Add(tile);
                }
            }
            dy += gridRows.Length * (tileH + 8) + 12;

            // Custom Keys Section (any extra keys or combos added by the user)
            var customBindings = _cfg.Bindings
                .Where(b => !BuiltInDeckKeys.Contains(b.KeyName))
                .ToList();

            deckCtrls.Add(new Label
            {
                Text = customBindings.Count == 0
                    ? "Custom Keys  (add any keyboard key or Ctrl/Alt/Shift/Win combo)"
                    : $"Custom Keys ({customBindings.Count})",
                Location = new Point(padX, dy + 4),
                AutoSize = true,
                ForeColor = WonderTheme.TextMuted,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            });

            bool addingNow = _captureMode == "add";
            int addBtnW = addingNow ? 220 : 112;
            var btnAddKey = new WonderButton(addingNow ? "Press any key (Esc cancel)..." : "+ Add Key", addBtnW, 28, primary: !addingNow, danger: addingNow)
            {
                Location = new Point(cw - padX - addBtnW, dy)
            };
            btnAddKey.Click += (_, _) =>
            {
                if (_captureMode == "add")
                {
                    _captureMode = null;
                    _hook?.CancelCapture();
                    RebuildCards(preserveScroll: true);
                    return;
                }
                if (_hook == null || !_hook.IsInstalled)
                    Start();

                _captureMode = "add";
                RebuildCards(preserveScroll: true);
                _hook?.BeginCapture(_uiMarshal, capturedKey =>
                {
                    _captureMode = null;
                    if (!string.IsNullOrWhiteSpace(capturedKey))
                    {
                        var existing = FindBinding(capturedKey);
                        if (existing == null)
                        {
                            _cfg.Bindings.Add(new DeckKeyBinding
                            {
                                KeyName = capturedKey,
                                Action = "Launch Target",
                                Label = capturedKey,
                                Icon = ""
                            });
                            SaveConfig();
                        }
                        _selectedKeyName = capturedKey;
                    }
                    RebuildCards(preserveScroll: true);
                });
            };
            deckCtrls.Add(btnAddKey);
            dy += 36;

            if (customBindings.Count > 0)
            {
                for (int i = 0; i < customBindings.Count; i++)
                {
                    var cb = customBindings[i];
                    int r = i / 3;
                    int c = i % 3;
                    int x = padX + c * (tileW + tileGap);
                    int y = dy + r * (tileH + 8);
                    Bitmap? ico = _flyout?.GetIcon(cb.Icon);

                    var tile = new DeckKeyTile(cb.KeyName, string.IsNullOrWhiteSpace(cb.Label) ? cb.Action : cb.Label, cb.Action, ico,
                        selected: cb.KeyName.Equals(_selectedKeyName, StringComparison.OrdinalIgnoreCase), tileW, tileH)
                    {
                        Location = new Point(x, y)
                    };
                    string capName = cb.KeyName;
                    tile.Click += (_, _) =>
                    {
                        _selectedKeyName = capName;
                        RebuildCards(preserveScroll: true);
                    };
                    deckCtrls.Add(tile);
                }
                int customRows = (customBindings.Count + 2) / 3;
                dy += customRows * (tileH + 8) + 10;
            }

            // Selected Button Editor Header
            var sel = FindBinding(_selectedKeyName);
            if (sel == null)
            {
                sel = new DeckKeyBinding { KeyName = _selectedKeyName };
                _cfg.Bindings.Add(sel);
            }
            bool isCustomKey = !BuiltInDeckKeys.Contains(sel.KeyName);

            string selHeader = sel.KeyName.Equals("AppsKey", StringComparison.OrdinalIgnoreCase)
                ? "Button Settings:  AppsKey (Context Menu)"
                : $"Button Settings:  {sel.KeyName}";
            deckCtrls.Add(new Label
            {
                Text = selHeader,
                Location = new Point(padX, dy),
                AutoSize = true,
                ForeColor = WonderTheme.Brand400,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSection
            });

            int rx = cw - padX;
            var btnTestKey = new WonderButton("Trigger Key", 104, 28, primary: true) { Location = new Point(rx - 104, dy - 4) };
            btnTestKey.Click += (_, _) => ExecuteBinding(sel);
            rx -= 112;

            var btnPreviewKey = new WonderButton("Preview", 82, 28) { Location = new Point(rx - 82, dy - 4) };
            btnPreviewKey.Click += (_, _) => PreviewBindingFlyout(sel);
            rx -= 90;

            deckCtrls.AddRange([btnPreviewKey, btnTestKey]);

            if (isCustomKey)
            {
                var btnRemoveKey = new WonderButton("Remove", 74, 28, danger: true) { Location = new Point(rx - 74, dy - 4) };
                btnRemoveKey.Click += (_, _) =>
                {
                    _cfg.Bindings.Remove(sel);
                    _selectedKeyName = "Numpad2";
                    SaveConfig();
                    RebuildCards(preserveScroll: true);
                };
                rx -= 82;

                bool rebindingNow = _captureMode == "rebind";
                int rbW = rebindingNow ? 150 : 78;
                var btnRebind = new WonderButton(rebindingNow ? "Press key..." : "Rebind", rbW, 28, danger: rebindingNow)
                {
                    Location = new Point(rx - rbW, dy - 4)
                };
                btnRebind.Click += (_, _) =>
                {
                    if (_captureMode == "rebind")
                    {
                        _captureMode = null;
                        _hook?.CancelCapture();
                        RebuildCards(preserveScroll: true);
                        return;
                    }
                    if (_hook == null || !_hook.IsInstalled)
                        Start();

                    _captureMode = "rebind";
                    RebuildCards(preserveScroll: true);
                    _hook?.BeginCapture(_uiMarshal, capturedKey =>
                    {
                        _captureMode = null;
                        if (!string.IsNullOrWhiteSpace(capturedKey) && FindBinding(capturedKey) == null)
                        {
                            sel.KeyName = capturedKey;
                            _selectedKeyName = capturedKey;
                            SaveConfig();
                        }
                        RebuildCards(preserveScroll: true);
                    });
                };
                deckCtrls.AddRange([btnRemoveKey, btnRebind]);
            }
            dy += 34;

            // Action + Label row
            int halfW = (innerW - 12) / 2;
            deckCtrls.Add(MakeFieldLabel("Button Action", padX, dy));
            deckCtrls.Add(MakeFieldLabel("Display Label", padX + halfW + 12, dy));
            dy += 18;

            var ddAct = new WonderDropdown(AllActions, sel.Action, halfW, 32) { Location = new Point(padX, dy) };
            ddAct.SelectionChanged += v => { sel.Action = v; SaveConfig(); RebuildCards(preserveScroll: true); };

            var tbLabel = MakeDarkTextBox(sel.Label, halfW, v => { sel.Label = v; SaveConfig(); });
            tbLabel.Location = new Point(padX + halfW + 12, dy);
            deckCtrls.AddRange([ddAct, tbLabel]);
            dy += 44;

            if (sel.Action != "Disabled")
            {
                bool isToggleAction = sel.Action is "Toggle App" or "Toggle Chrome" or "Toggle Explorer" or "Toggle Chrome PWA";
                bool needsProc = sel.Action is "Toggle App" or "Toggle Chrome PWA" or "Send Shortcut";
                bool needsTarget = sel.Action is "Toggle App" or "Toggle Chrome" or "Toggle Explorer" or "Toggle Chrome PWA" or "Launch Target" or "Run Command";

                if (isToggleAction)
                {
                    deckCtrls.Add(MakeFieldLabel("When Window Is Already Focused", padX, dy));
                    if (needsProc)
                        deckCtrls.Add(MakeFieldLabel(sel.Action == "Toggle Chrome PWA" ? "Window Title Match (e.g. Gemini, Notion)" : "Process Name (.exe or PWA Title)", padX + halfW + 12, dy));
                    dy += 18;

                    string curBeh = string.IsNullOrWhiteSpace(sel.ActiveBehavior) ? "Default" : sel.ActiveBehavior;
                    var ddBeh = new WonderDropdown(["Default", "Close & Restore Prev", "Minimize"], curBeh, needsProc ? halfW : innerW, 32)
                    {
                        Location = new Point(padX, dy)
                    };
                    ddBeh.SelectionChanged += v => { sel.ActiveBehavior = v; SaveConfig(); };
                    deckCtrls.Add(ddBeh);

                    if (needsProc)
                    {
                        var tbProc = MakeDarkTextBox(sel.ProcessOrMatch, halfW, v => { sel.ProcessOrMatch = v; SaveConfig(); });
                        tbProc.Location = new Point(padX + halfW + 12, dy);
                        deckCtrls.Add(tbProc);
                    }
                    dy += 44;
                }
                else if (needsProc)
                {
                    deckCtrls.Add(MakeFieldLabel("Shortcut Combo (e.g. Ctrl+Shift+M, Win+D, Alt+F4)", padX, dy));
                    dy += 18;
                    var tbProc = MakeDarkTextBox(sel.ProcessOrMatch, innerW, v => { sel.ProcessOrMatch = v; SaveConfig(); });
                    tbProc.Location = new Point(padX, dy);
                    deckCtrls.Add(tbProc);
                    dy += 44;
                }

                if (needsTarget)
                {
                    string targetTitle = sel.Action == "Run Command"
                        ? "Command Line (executed via cmd /c)"
                        : "Launch Target (exe path, shell:AppsFolder\\..., .lnk, URL, or 1–9 taskbar pin)";
                    deckCtrls.Add(MakeFieldLabel(targetTitle, padX, dy));
                    dy += 18;

                    if (sel.Action == "Run Command")
                    {
                        var tbTarget = MakeDarkTextBox(sel.LaunchTarget, innerW, v => { sel.LaunchTarget = v; SaveConfig(); });
                        tbTarget.Location = new Point(padX, dy);
                        deckCtrls.Add(tbTarget);
                    }
                    else
                    {
                        var tbTarget = MakeDarkTextBox(sel.LaunchTarget, innerW - 86, v => { sel.LaunchTarget = v; SaveConfig(); });
                        tbTarget.Location = new Point(padX, dy);
                        var btnBrowseExe = new WonderButton("Browse", 78, 32) { Location = new Point(cw - padX - 78, dy) };
                        btnBrowseExe.Click += (_, _) =>
                        {
                            using var dlg = new OpenFileDialog { Title = "Choose Application or Shortcut", Filter = "Programs & Shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All Files (*.*)|*.*" };
                            if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK)
                            {
                                sel.LaunchTarget = dlg.FileName;
                                if (string.IsNullOrWhiteSpace(sel.ProcessOrMatch) && dlg.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                    sel.ProcessOrMatch = Path.GetFileName(dlg.FileName);
                                if (string.IsNullOrWhiteSpace(sel.Label))
                                    sel.Label = Path.GetFileNameWithoutExtension(dlg.FileName);
                                SaveConfig();
                                RebuildCards(preserveScroll: true);
                            }
                        };
                        deckCtrls.AddRange([tbTarget, btnBrowseExe]);
                    }
                    dy += 44;
                }

                // Per-Button Flyout Customization Sub-section
                deckCtrls.Add(new Label
                {
                    Text = $"Notification Settings for {sel.KeyName}",
                    Location = new Point(padX, dy + 2),
                    AutoSize = true,
                    ForeColor = WonderTheme.Brand400,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });
                dy += 22;

                var tKeyFly = new WonderToggle("Show Notification", sel.ShowFlyout, halfW) { Location = new Point(padX, dy) };
                tKeyFly.Toggled += v => { sel.ShowFlyout = v; SaveConfig(); RebuildCards(preserveScroll: true); };

                var tKeyAc = new WonderToggle("Custom Accent Color", sel.UseCustomAccent, halfW) { Location = new Point(padX + halfW + 12, dy) };
                tKeyAc.Toggled += v => { sel.UseCustomAccent = v; SaveConfig(); RebuildCards(preserveScroll: true); };
                deckCtrls.AddRange([tKeyFly, tKeyAc]);
                dy += 38;

                if (sel.ShowFlyout)
                {
                    // Icon + Flyout Type Override
                    deckCtrls.Add(MakeFieldLabel("Notification Icon", padX, dy));
                    deckCtrls.Add(MakeFieldLabel("Style Override", padX + halfW + 12, dy));
                    dy += 18;

                    string curIconSel = string.IsNullOrWhiteSpace(sel.Icon) ? "(None)"
                        : (iconNames.Contains(sel.Icon, StringComparer.OrdinalIgnoreCase) ? sel.Icon : Path.GetFileName(sel.Icon));
                    string[] ddIconItems = iconNames.Contains(curIconSel, StringComparer.OrdinalIgnoreCase) ? iconNames : [.. iconNames, curIconSel];
                    var ddIcon = new WonderDropdown(ddIconItems, curIconSel, halfW - 84, 32) { Location = new Point(padX, dy) };
                    ddIcon.SelectionChanged += v => { sel.Icon = v == "(None)" ? "" : v; SaveConfig(); RebuildCards(preserveScroll: true); };

                    var btnBrowseIco = new WonderButton("PNG...", 76, 32) { Location = new Point(padX + halfW - 76, dy) };
                    btnBrowseIco.Click += (_, _) =>
                    {
                        using var dlg = new OpenFileDialog { Title = "Choose Icon PNG", Filter = "PNG Icon (*.png)|*.png|All Images (*.png;*.ico)|*.png;*.ico" };
                        if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK)
                        {
                            sel.Icon = dlg.FileName;
                            SaveConfig();
                            RebuildCards(preserveScroll: true);
                        }
                    };

                    var ddKeyType = new WonderDropdown(SeelenFlyoutOverlay.PerKeyFlyoutTypes,
                        string.IsNullOrWhiteSpace(sel.FlyoutTypeOverride) ? "Inherit" : sel.FlyoutTypeOverride, halfW, 32)
                    {
                        Location = new Point(padX + halfW + 12, dy)
                    };
                    ddKeyType.SelectionChanged += v => { sel.FlyoutTypeOverride = v; SaveConfig(); PreviewBindingFlyout(sel); };
                    deckCtrls.AddRange([ddIcon, btnBrowseIco, ddKeyType]);
                    dy += 44;

                    // Per-button Font Size (0 = Global) + Icon Size (0 = Global) + optional Accent Color Chip
                    int sliderCols = sel.UseCustomAccent ? 3 : 2;
                    int sW = sliderCols == 3 ? colW : halfW;
                    int sStep = sliderCols == 3 ? colStep : (halfW + 12);

                    var sKeyFont = new WonderSlider("Font Size (0=Global)", 0f, 28f, sel.FlyoutFontSize, " px", 1, sW) { Location = new Point(padX, dy) };
                    sKeyFont.ValueChanged += v => sel.FlyoutFontSize = v is > 0f and < 10f ? 10f : v;
                    sKeyFont.ValueCommitted += _ => { SaveConfig(); PreviewBindingFlyout(sel); };

                    var sKeyIco = new WonderSlider("Icon Size (0=Global)", 0f, 36f, sel.FlyoutIconSize, " px", 0, sW) { Location = new Point(padX + sStep, dy) };
                    sKeyIco.ValueChanged += v => sel.FlyoutIconSize = v is > 0f and < 12f ? 12f : v;
                    sKeyIco.ValueCommitted += _ => { SaveConfig(); PreviewBindingFlyout(sel); };

                    deckCtrls.AddRange([sKeyFont, sKeyIco]);

                    if (sel.UseCustomAccent)
                    {
                        var cKeyAc = new WonderColorChip("Button Accent", sel.FlyoutAccentColor, colW) { Location = new Point(padX + colStep * 2, dy + 14) };
                        cKeyAc.ColorPicked += h => { sel.FlyoutAccentColor = h; SaveConfig(); PreviewBindingFlyout(sel); };
                        deckCtrls.Add(cKeyAc);
                    }
                    dy += 58;

                    deckCtrls.Add(MakeFieldLabel("Custom Notification Text (optional)", padX, dy));
                    dy += 18;
                    var tbCustomFly = MakeDarkTextBox(sel.CustomFlyoutText, innerW, v => { sel.CustomFlyoutText = v; SaveConfig(); });
                    tbCustomFly.Location = new Point(padX, dy);
                    deckCtrls.Add(tbCustomFly);
                    dy += 44;
                }
            }

            var cDeck = new WonderCard("Macro Deck & Button Editor", cw, dy + 8);
            cDeck.Controls.AddRange([.. deckCtrls]);
            cards.Add(cDeck);

            // =====================================================================
            // Card 2: Behavior & Volume Control
            // =====================================================================
            var behCtrls = new List<Control>();
            int by = 50;

            var tNumLock = new WonderToggle("Require NumLock", _cfg.RequireNumLock, colW) { Location = new Point(padX, by) };
            tNumLock.Toggled += v => { _cfg.RequireNumLock = v; SaveConfig(); };

            var tRotate = new WonderToggle("Auto-Rotate 180°", _cfg.AutoRotateInverted, colW) { Location = new Point(padX + colStep, by) };
            tRotate.Toggled += v => { _cfg.AutoRotateInverted = v; SaveConfig(); };

            var tFly = new WonderToggle("Show Notifications", _cfg.ShowFlyouts, colW) { Location = new Point(padX + colStep * 2, by) };
            tFly.Toggled += v => { _cfg.ShowFlyouts = v; SyncFlyoutOptions(); SaveConfig(); RebuildCards(preserveScroll: true); };

            behCtrls.AddRange([tNumLock, tRotate, tFly]);
            by += 42;

            var pVolMode = new WonderPillSelector(["Local App Mixer", "Spotify API"], _cfg.VolumeMode, innerW - colW - 14, 34) { Location = new Point(padX, by + 6) };
            pVolMode.SelectionChanged += v => { _cfg.VolumeMode = v; SyncSpotifyOptions(); SaveConfig(); RebuildCards(preserveScroll: true); };

            var sVolStep = new WonderSlider("Volume Step", 1, 20, _cfg.VolumeStep, "%", 0, colW) { Location = new Point(cw - padX - colW, by - 4) };
            sVolStep.ValueChanged += v => _cfg.VolumeStep = (int)v;
            sVolStep.ValueCommitted += _ => SaveConfig();

            behCtrls.AddRange([pVolMode, sVolStep]);
            by += 56;

            if (_cfg.VolumeMode == "Spotify API")
            {
                behCtrls.Add(MakeFieldLabel("Spotify Client ID", padX, by));
                behCtrls.Add(MakeFieldLabel("Spotify Client Secret (legacy)", padX + halfW + 12, by));
                by += 18;

                var tbCid = MakeDarkTextBox(_cfg.SpotifyClientId, halfW, v => { _cfg.SpotifyClientId = v; SyncSpotifyOptions(); SaveConfig(); });
                tbCid.Location = new Point(padX, by);
                var tbCsec = MakeDarkTextBox(_cfg.SpotifyClientSecret, halfW, v => { _cfg.SpotifyClientSecret = v; SyncSpotifyOptions(); SaveConfig(); }, password: true);
                tbCsec.Location = new Point(padX + halfW + 12, by);
                behCtrls.AddRange([tbCid, tbCsec]);
                by += 44;

                behCtrls.Add(MakeFieldLabel("Spotify Refresh Token", padX, by));
                by += 18;
                var tbRef = MakeDarkTextBox(_cfg.SpotifyRefreshToken, innerW, v => { _cfg.SpotifyRefreshToken = v; SyncSpotifyOptions(); SaveConfig(); }, password: true);
                tbRef.Location = new Point(padX, by);
                behCtrls.Add(tbRef);
                by += 44;

                behCtrls.Add(MakeFieldLabel("Spotify Redirect URI (must match Spotify Developer Dashboard)", padX, by));
                by += 18;
                var tbRedirect = MakeDarkTextBox(
                    string.IsNullOrWhiteSpace(_cfg.SpotifyRedirectUri) ? SpotifyOAuthFlow.DefaultRedirectUri : _cfg.SpotifyRedirectUri,
                    innerW,
                    v => { _cfg.SpotifyRedirectUri = string.IsNullOrWhiteSpace(v) ? SpotifyOAuthFlow.DefaultRedirectUri : v.Trim(); SaveConfig(); });
                tbRedirect.Location = new Point(padX, by);
                behCtrls.Add(tbRedirect);
                by += 44;

                var btnGetToken = new WonderButton("Get Refresh Token", 168, 30, primary: true) { Location = new Point(padX, by) };
                btnGetToken.Click += async (_, _) =>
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

                    btnGetToken.Enabled = false;
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                        _cfg.SpotifyRefreshToken = await SpotifyOAuthFlow.GetRefreshTokenAsync(_cfg.SpotifyClientId, activeRedirectUri, timeout.Token);
                        _cfg.SpotifyUsePkce = true;
                        SaveConfig();
                        SyncSpotifyOptions();
                        MessageBox.Show("Spotify is connected. Your refresh token has been saved in the local Wonder Widgets configuration.", "Spotify Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        RebuildCards(preserveScroll: true);
                    }
                    catch (OperationCanceledException)
                    {
                        MessageBox.Show("Spotify authorization timed out. Please try again.", "Spotify Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Could not get a Spotify refresh token:\n\n{ex.Message}", "Spotify Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    finally
                    {
                        if (!btnGetToken.IsDisposed) btnGetToken.Enabled = true;
                    }
                };
                behCtrls.Add(btnGetToken);
                by += 38;
            }

            var cBehavior = new WonderCard("Behavior & Volume Control", cw, by + 8);
            cBehavior.Controls.AddRange([.. behCtrls]);
            cards.Add(cBehavior);

            // =====================================================================
            // Card 3: Flyout Presets & Appearance
            // =====================================================================
            if (_cfg.ShowFlyouts)
            {
                var flyCtrls = new List<Control>();
                int fy = 48;

                flyCtrls.Add(MakeFieldLabel("Notification Preset", padX, fy));
                fy += 18;
                var pPreset = new WonderPillSelector(SeelenFlyoutOverlay.Presets, _cfg.FlyoutPreset, innerW, 34) { Location = new Point(padX, fy) };
                pPreset.SelectionChanged += v =>
                {
                    SeelenFlyoutOverlay.ApplyPresetToConfig(_cfg, v);
                    SyncFlyoutOptions();
                    SaveConfig();
                    RebuildCards(preserveScroll: true);
                    _flyout?.ShowVolume(75, false, $"{v} Preset");
                };
                flyCtrls.Add(pPreset);
                fy += 44;

                flyCtrls.Add(MakeFieldLabel("Notification Style", padX, fy));
                fy += 18;
                var pType = new WonderPillSelector(SeelenFlyoutOverlay.FlyoutTypes, _cfg.FlyoutType, innerW, 32) { Location = new Point(padX, fy) };
                pType.SelectionChanged += v =>
                {
                    _cfg.FlyoutType = v;
                    SyncFlyoutOptions();
                    SaveConfig();
                    _flyout?.ShowVolume(75, false, $"Style: {v}");
                };
                flyCtrls.Add(pType);
                fy += 42;

                flyCtrls.Add(MakeFieldLabel("Screen Placement", padX, fy));
                fy += 18;
                var pPlace = new WonderPillSelector(["Top Center", "Bottom Center", "Top Left", "Top Right", "Bottom Left", "Bottom Right"], _cfg.FlyoutPlacement, innerW, 32)
                {
                    Location = new Point(padX, fy)
                };
                pPlace.SelectionChanged += v => { _cfg.FlyoutPlacement = v; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowLabel("Stream Deck • Position", "spotify.png", 1800); };
                flyCtrls.Add(pPlace);
                fy += 44;

                int themeW = innerW - 236;
                string normalizedTheme = _cfg.FlyoutTheme == "Seelen Auto" ? "Auto (Windows)" : _cfg.FlyoutTheme;
                var pTheme = new WonderPillSelector(["Auto (Windows)", "Custom"], normalizedTheme, themeW, 32) { Location = new Point(padX, fy) };
                pTheme.SelectionChanged += v => { _cfg.FlyoutTheme = v; SyncFlyoutOptions(); SaveConfig(); RebuildCards(preserveScroll: true); _flyout?.ShowVolume(75, false, "Spotify"); };

                var btnTestVol = new WonderButton("Test Volume", 108, 32, primary: true) { Location = new Point(padX + themeW + 10, fy) };
                btnTestVol.Click += (_, _) => _flyout?.ShowVolume(75, false, "Spotify");
                var btnTestApp = new WonderButton("Test Label", 108, 32) { Location = new Point(cw - padX - 108, fy) };
                btnTestApp.Click += (_, _) => _flyout?.ShowLabel("Spotify • Focused", "spotify.png", 2000);
                flyCtrls.AddRange([pTheme, btnTestVol, btnTestApp]);
                fy += 44;

                // Row 1 sliders: Font Size, Icon Size, Corner Radius
                var sFont = new WonderSlider("Font Size", 10f, 26f, _cfg.FlyoutFontSize, " px", 1, colW) { Location = new Point(padX, fy) };
                sFont.ValueChanged += v => { _cfg.FlyoutFontSize = v; SyncFlyoutOptions(); };
                sFont.ValueCommitted += _ => { SaveConfig(); _flyout?.ShowLabel("Spotify • Font Preview", "spotify.png", 1600); };

                var sIcon = new WonderSlider("Icon Size", 12f, 36f, _cfg.FlyoutIconSize, " px", 0, colW) { Location = new Point(padX + colStep, fy) };
                sIcon.ValueChanged += v => { _cfg.FlyoutIconSize = v; SyncFlyoutOptions(); };
                sIcon.ValueCommitted += _ => { SaveConfig(); _flyout?.ShowLabel("Spotify • Icon Preview", "spotify.png", 1600); };

                var sRad = new WonderSlider("Corner Radius", 0, 28, _cfg.FlyoutCornerRadius, " px", 0, colW) { Location = new Point(padX + colStep * 2, fy) };
                sRad.ValueChanged += v => { _cfg.FlyoutCornerRadius = (int)v; SyncFlyoutOptions(); };
                sRad.ValueCommitted += _ => { SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };
                flyCtrls.AddRange([sFont, sIcon, sRad]);
                fy += 58;

                // Row 2 sliders: Opacity, Side Margin, Scale
                var sOp = new WonderSlider("Opacity", 40, 100, _cfg.FlyoutOpacityPct, "%", 0, colW) { Location = new Point(padX, fy) };
                sOp.ValueChanged += v => { _cfg.FlyoutOpacityPct = (int)v; SyncFlyoutOptions(); };
                sOp.ValueCommitted += _ => { SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };

                var sMarg = new WonderSlider("Side Margin", 4, 90, _cfg.FlyoutMargin, " px", 0, colW) { Location = new Point(padX + colStep, fy) };
                sMarg.ValueChanged += v => { _cfg.FlyoutMargin = (int)v; SyncFlyoutOptions(); };
                sMarg.ValueCommitted += _ => { SaveConfig(); _flyout?.ShowLabel("Stream Deck • Margin", "spotify.png", 1200); };

                var sScale = new WonderSlider("Scale", 0.75f, 1.50f, _cfg.FlyoutScale, "x", 2, colW) { Location = new Point(padX + colStep * 2, fy) };
                sScale.ValueChanged += v => { _cfg.FlyoutScale = v; SyncFlyoutOptions(); };
                sScale.ValueCommitted += _ => { SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };
                flyCtrls.AddRange([sOp, sMarg, sScale]);
                fy += 58;

                // Row 3: Duration + visual toggles
                var sDur = new WonderSlider("Duration", 1.0f, 8.0f, _cfg.FlyoutDurationSec, " s", 1, colW) { Location = new Point(padX, fy) };
                sDur.ValueChanged += v => { _cfg.FlyoutDurationSec = v; SyncFlyoutOptions(); };
                sDur.ValueCommitted += _ => SaveConfig();

                var tShowIco = new WonderToggle("Show Icon", _cfg.FlyoutShowIcon, colW) { Location = new Point(padX + colStep, fy + 10) };
                tShowIco.Toggled += v => { _cfg.FlyoutShowIcon = v; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowLabel("Spotify • Focused", "spotify.png", 1400); };

                var tShowBd = new WonderToggle("Show Border", _cfg.FlyoutShowBorder, colW) { Location = new Point(padX + colStep * 2, fy + 10) };
                tShowBd.Toggled += v => { _cfg.FlyoutShowBorder = v; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };
                flyCtrls.AddRange([sDur, tShowIco, tShowBd]);
                fy += 56;

                var tShadow = new WonderToggle("Drop Shadow", _cfg.FlyoutShowShadow, colW) { Location = new Point(padX, fy) };
                tShadow.Toggled += v => { _cfg.FlyoutShowShadow = v; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };

                var tMono = new WonderToggle("Monospace Font", _cfg.FlyoutMonospace, colW) { Location = new Point(padX + colStep, fy) };
                tMono.Toggled += v => { _cfg.FlyoutMonospace = v; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowLabel("Spotify • Monospace", "spotify.png", 1400); };

                var tSeg = new WonderToggle("Segmented Bar", _cfg.FlyoutSegmentedBar, colW) { Location = new Point(padX + colStep * 2, fy) };
                tSeg.Toggled += v => { _cfg.FlyoutSegmentedBar = v; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };
                flyCtrls.AddRange([tShadow, tMono, tSeg]);
                fy += 42;

                if (normalizedTheme == "Custom")
                {
                    int cW = (innerW - 12 * 3) / 4;
                    int cStep = cW + 12;

                    var cBg = new WonderColorChip("Card Bg", _cfg.FlyoutBgColor, cW) { Location = new Point(padX, fy) };
                    cBg.ColorPicked += h => { _cfg.FlyoutBgColor = h; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };

                    var cFg = new WonderColorChip("Text", _cfg.FlyoutFgColor, cW) { Location = new Point(padX + cStep, fy) };
                    cFg.ColorPicked += h => { _cfg.FlyoutFgColor = h; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };

                    var cAc = new WonderColorChip("Accent", _cfg.FlyoutAccentColor, cW) { Location = new Point(padX + cStep * 2, fy) };
                    cAc.ColorPicked += h => { _cfg.FlyoutAccentColor = h; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };

                    var cBd = new WonderColorChip("Border", _cfg.FlyoutBorderColor, cW) { Location = new Point(padX + cStep * 3, fy) };
                    cBd.ColorPicked += h => { _cfg.FlyoutBorderColor = h; SyncFlyoutOptions(); SaveConfig(); _flyout?.ShowVolume(75, false, "Spotify"); };

                    flyCtrls.AddRange([cBg, cFg, cAc, cBd]);
                    fy += 46;
                }

                var cFlyout = new WonderCard("On-Screen Notifications", cw, fy + 8);
                cFlyout.Controls.AddRange([.. flyCtrls]);
                cards.Add(cFlyout);
            }

            scroll.SetContent(cards, gap: 12, preserveScroll: preserveScroll);
        }

        RebuildCards(preserveScroll: false);
        return scroll;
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

    private static Panel MakeDarkTextBox(string initial, int width, Action<string> onChanged, bool password = false)
    {
        var host = new Panel { Size = new Size(width, 32), BackColor = WonderTheme.BgInput };
        host.Paint += (_, e) =>
        {
            using var p = new Pen(WonderTheme.Border, 1f);
            e.Graphics.DrawRectangle(p, 0, 0, host.Width - 1, host.Height - 1);
        };
        var tb = new TextBox
        {
            Text = initial,
            BorderStyle = BorderStyle.None,
            BackColor = WonderTheme.BgInput,
            ForeColor = WonderTheme.TextMain,
            Font = WonderTheme.FontBody,
            UseSystemPasswordChar = password,
            Location = new Point(9, 8),
            Size = new Size(Math.Max(20, width - 18), 18)
        };
        tb.TextChanged += (_, _) => onChanged(tb.Text);
        host.Controls.Add(tb);
        return host;
    }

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
