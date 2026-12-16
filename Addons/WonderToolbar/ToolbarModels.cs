using System.Text.Json;

namespace WonderToolbarAddon;

public sealed class WonderToolbarConfig
{
    public string PresetName { get; set; } = "Wonder Emerald";

    // Placement & Behavior
    public string Position { get; set; } = "Top";            // Top | Bottom
    public string BarStyle { get; set; } = "Floating Pills"; // Full Bar | Floating Bar | Floating Pills
    public string HideMode { get; set; } = "OnOverlap";      // Never | OnOverlap | Always
    public int DelayToShowMs { get; set; } = 0;
    public int DelayToHideMs { get; set; } = 900;

    // Geometry (crisp Fluent 2 proportions)
    public int BarHeight { get; set; } = 30;                 // 26..44 px
    public float FontSize { get; set; } = 11.8f;             // 10..15 px
    public int EdgeMargin { get; set; } = 6;                 // 0..24 px
    public int SidePadding { get; set; } = 10;               // 4..24 px
    public int CornerRadius { get; set; } = 10;              // 0..22 px

    // Appearance (Wonder Emerald default)
    public string BgColor { get; set; } = "0B100D";
    public int BgOpacity { get; set; } = 226;                // 50..252
    public string BorderColor { get; set; } = "3BFF53";
    public int BorderOpacity { get; set; } = 85;
    public string TextColor { get; set; } = "ECF6EF";
    public string MutedColor { get; set; } = "9BB5A4";
    public string AccentColor { get; set; } = "3BFF53";

    // Date Format
    public string DateFormat { get; set; } = "ddd d MMM, hh:mm tt";

    // Left Zone Modules
    public bool ShowUserMenu { get; set; } = true;
    public bool ShowActiveApp { get; set; } = false;
    public bool ShowCpuUsage { get; set; } = true;
    public bool ShowRamUsage { get; set; } = true;
    public bool ShowNetSpeed { get; set; } = false;

    // Center Zone Modules
    public bool ShowDateTime { get; set; } = true;
    public bool ShowMediaPill { get; set; } = true;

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
        ["Wonder Emerald"] = () => new WonderToolbarConfig
        {
            PresetName = "Wonder Emerald",
            Position = "Top", BarStyle = "Floating Pills", HideMode = "OnOverlap",
            BarHeight = 30, FontSize = 11.8f, EdgeMargin = 6, SidePadding = 10, CornerRadius = 10,
            BgColor = "0B100D", BgOpacity = 226, BorderColor = "3BFF53", BorderOpacity = 85,
            TextColor = "ECF6EF", MutedColor = "9BB5A4", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowDateTime = true, ShowMediaPill = true,
            ShowNetwork = true, ShowVolume = true, ShowBattery = true, ShowBluetooth = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        },
        ["Dark Glass"] = () => new WonderToolbarConfig
        {
            PresetName = "Dark Glass",
            Position = "Top", BarStyle = "Floating Bar", HideMode = "OnOverlap",
            BarHeight = 30, FontSize = 11.8f, EdgeMargin = 6, SidePadding = 10, CornerRadius = 10,
            BgColor = "14161A", BgOpacity = 216, BorderColor = "FFFFFF", BorderOpacity = 32,
            TextColor = "EEF2F6", MutedColor = "9AA6B2", AccentColor = "60A5FA",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowDateTime = true, ShowMediaPill = false,
            ShowNetwork = true, ShowVolume = true, ShowBattery = true, ShowBluetooth = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        },
        ["Floating Pills"] = () => new WonderToolbarConfig
        {
            PresetName = "Floating Pills",
            Position = "Top", BarStyle = "Floating Pills", HideMode = "OnOverlap",
            BarHeight = 32, FontSize = 12f, EdgeMargin = 8, SidePadding = 10, CornerRadius = 16,
            BgColor = "12151B", BgOpacity = 218, BorderColor = "3F4856", BorderOpacity = 135,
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
            BgColor = "14161A", BgOpacity = 198, BorderColor = "FFFFFF", BorderOpacity = 34,
            TextColor = "F8FAFC", MutedColor = "CBD5E1", AccentColor = "60A5FA",
            ShowUserMenu = true, ShowActiveApp = true, ShowCpuUsage = false, ShowRamUsage = false, ShowNetSpeed = false,
            ShowDateTime = true, ShowMediaPill = false,
            ShowNetwork = true, ShowVolume = true, ShowBattery = true, ShowBluetooth = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = false
        },
        ["Bottom Bar"] = () => new WonderToolbarConfig
        {
            PresetName = "Bottom Bar",
            Position = "Bottom", BarStyle = "Full Bar", HideMode = "Always",
            BarHeight = 30, FontSize = 11.5f, EdgeMargin = 0, SidePadding = 10, CornerRadius = 0,
            BgColor = "090E0B", BgOpacity = 225, BorderColor = "3BFF53", BorderOpacity = 90,
            TextColor = "ECF6EF", MutedColor = "8BA895", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowDateTime = true, ShowMediaPill = false,
            ShowNetwork = true, ShowVolume = true, ShowBattery = true, ShowBluetooth = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        }
    };
}
