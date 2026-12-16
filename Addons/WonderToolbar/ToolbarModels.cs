using System.Text.Json;

namespace WonderToolbarAddon;

public sealed class WonderToolbarConfig
{
    public string PresetName { get; set; } = "Seelen Dark Glass";

    // Placement & Behavior (mirrors Seelen UI Fancy Toolbar)
    public string Position { get; set; } = "Top";          // Top | Bottom
    public string BarStyle { get; set; } = "Floating Bar"; // Full Bar | Floating Bar | Floating Pills
    public string HideMode { get; set; } = "OnOverlap";    // Never | OnOverlap | Always
    public int DelayToShowMs { get; set; } = 0;
    public int DelayToHideMs { get; set; } = 900;

    // Geometry
    public int BarHeight { get; set; } = 32;               // 26..44 px
    public float FontSize { get; set; } = 12.0f;           // 10..15 px
    public int EdgeMargin { get; set; } = 6;               // 0..24 px
    public int SidePadding { get; set; } = 10;             // 4..24 px
    public int CornerRadius { get; set; } = 12;            // 0..22 px

    // Appearance
    public string BgColor { get; set; } = "101216";
    public int BgOpacity { get; set; } = 212;              // 50..252
    public string BorderColor { get; set; } = "343C48";
    public int BorderOpacity { get; set; } = 120;
    public string TextColor { get; set; } = "EEF2F6";
    public string MutedColor { get; set; } = "9AA6B2";
    public string AccentColor { get; set; } = "3BFF53";

    // Date Format (Seelen default: ddd d MMM, hh:mm tt)
    public string DateFormat { get; set; } = "ddd d MMM, hh:mm tt";

    // Left Zone Modules
    public bool ShowUserMenu { get; set; } = true;
    public bool ShowActiveApp { get; set; } = false;
    public bool ShowCpuUsage { get; set; } = true;
    public bool ShowRamUsage { get; set; } = true;
    public bool ShowNetSpeed { get; set; } = false;

    // Center Zone Modules
    public bool ShowDateTime { get; set; } = true;
    public bool ShowMediaPill { get; set; } = false;

    // Right Zone Modules
    public bool ShowNetwork { get; set; } = true;
    public bool ShowVolume { get; set; } = true;
    public bool ShowBattery { get; set; } = true;
    public bool ShowBluetooth { get; set; } = true;
    public bool ShowQuickSettings { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool ShowPowerButton { get; set; } = true;

    public WonderToolbarConfig Clone() =>
        JsonSerializer.Deserialize<WonderToolbarConfig>(JsonSerializer.Serialize(this))!;
}

internal static class ToolbarPresets
{
    public static readonly Dictionary<string, Func<WonderToolbarConfig>> All = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Seelen Dark Glass"] = () => new WonderToolbarConfig
        {
            PresetName = "Seelen Dark Glass",
            Position = "Top", BarStyle = "Floating Bar", HideMode = "OnOverlap",
            BarHeight = 32, FontSize = 12f, EdgeMargin = 6, SidePadding = 10, CornerRadius = 12,
            BgColor = "101216", BgOpacity = 212, BorderColor = "343C48", BorderOpacity = 120,
            TextColor = "EEF2F6", MutedColor = "9AA6B2", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowDateTime = true, ShowMediaPill = false,
            ShowNetwork = true, ShowVolume = true, ShowBattery = true, ShowBluetooth = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        },
        ["Seelen Floating Pills"] = () => new WonderToolbarConfig
        {
            PresetName = "Seelen Floating Pills",
            Position = "Top", BarStyle = "Floating Pills", HideMode = "OnOverlap",
            BarHeight = 32, FontSize = 12f, EdgeMargin = 8, SidePadding = 10, CornerRadius = 16,
            BgColor = "12151B", BgOpacity = 215, BorderColor = "3F4856", BorderOpacity = 130,
            TextColor = "F1F5F9", MutedColor = "94A3B8", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = true,
            ShowDateTime = true, ShowMediaPill = false,
            ShowNetwork = true, ShowVolume = true, ShowBattery = true, ShowBluetooth = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        },
        ["macOS Menu Bar"] = () => new WonderToolbarConfig
        {
            PresetName = "macOS Menu Bar",
            Position = "Top", BarStyle = "Full Bar", HideMode = "Never",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 0, SidePadding = 12, CornerRadius = 0,
            BgColor = "14161A", BgOpacity = 195, BorderColor = "FFFFFF", BorderOpacity = 32,
            TextColor = "F8FAFC", MutedColor = "CBD5E1", AccentColor = "60A5FA",
            ShowUserMenu = true, ShowActiveApp = true, ShowCpuUsage = false, ShowRamUsage = false, ShowNetSpeed = false,
            ShowDateTime = true, ShowMediaPill = false,
            ShowNetwork = true, ShowVolume = true, ShowBattery = true, ShowBluetooth = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = false
        },
        ["Wonder Emerald"] = () => new WonderToolbarConfig
        {
            PresetName = "Wonder Emerald",
            Position = "Top", BarStyle = "Floating Pills", HideMode = "OnOverlap",
            BarHeight = 34, FontSize = 12f, EdgeMargin = 8, SidePadding = 12, CornerRadius = 14,
            BgColor = "090E0B", BgOpacity = 225, BorderColor = "3BFF53", BorderOpacity = 95,
            TextColor = "EBF5EE", MutedColor = "8DA897", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowDateTime = true, ShowMediaPill = true,
            ShowNetwork = true, ShowVolume = true, ShowBattery = true, ShowBluetooth = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        },
        ["Seelen Bottom Bar"] = () => new WonderToolbarConfig
        {
            PresetName = "Seelen Bottom Bar",
            Position = "Bottom", BarStyle = "Full Bar", HideMode = "Always",
            BarHeight = 30, FontSize = 11.5f, EdgeMargin = 0, SidePadding = 10, CornerRadius = 0,
            BgColor = "0E1014", BgOpacity = 220, BorderColor = "2D3440", BorderOpacity = 110,
            TextColor = "EEF2F6", MutedColor = "9AA6B2", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowDateTime = true, ShowMediaPill = false,
            ShowNetwork = true, ShowVolume = true, ShowBattery = true, ShowBluetooth = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        }
    };
}
