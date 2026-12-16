using System.Text.Json;

namespace WonderToolbarAddon;

public sealed class WonderToolbarConfig
{
    public string PresetName { get; set; } = "Wonder Emerald";

    // Placement & Behavior
    public string Position { get; set; } = "Top";         // Top | Bottom
    public string BarStyle { get; set; } = "Full Bar";    // Full Bar | Floating Bar | Floating Pills
    public string HideMode { get; set; } = "OnOverlap";   // Never | OnOverlap | Always
    public int DelayToShowMs { get; set; } = 0;
    public int DelayToHideMs { get; set; } = 900;

    // Geometry (exact slim flat toolbar proportions: 16px icons + compact vertical padding)
    public int BarHeight { get; set; } = 28;              // 24..40 px
    public float FontSize { get; set; } = 12.0f;          // 10..15 px
    public int EdgeMargin { get; set; } = 0;              // 0..20 px (0 for full bar, 6 for floating)
    public int SidePadding { get; set; } = 8;             // 4..20 px
    public int CornerRadius { get; set; } = 0;            // 0..18 px (auto-rounded when floating)

    // Appearance (flat translucent surface — no heavy outer borders; Wonder Emerald accent default)
    public string BgColor { get; set; } = "0D110F";
    public int BgOpacity { get; set; } = 230;             // ~90% opacity
    public string BorderColor { get; set; } = "3BFF53";
    public int BorderOpacity { get; set; } = 0;           // 0 = flat borderless design
    public string TextColor { get; set; } = "ECEFEF";
    public string MutedColor { get; set; } = "9AA8A0";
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
    public bool ShowMediaPill { get; set; } = true;       // Inline title + prev/play/next buttons
    public bool ShowDateTime { get; set; } = true;        // Shown on right (matching classic status bar) unless CenterClock enabled
    public bool CenterClock { get; set; } = false;        // False = Date/Clock in right cluster next to Power/Notifications

    // Right Zone Modules
    public bool ShowNetwork { get; set; } = true;
    public bool ShowBattery { get; set; } = true;
    public bool ShowBluetooth { get; set; } = true;
    public bool ShowVolume { get; set; } = true;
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
            Position = "Top", BarStyle = "Full Bar", HideMode = "OnOverlap",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 0, SidePadding = 8, CornerRadius = 0,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 0,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowMediaPill = true, ShowDateTime = true, CenterClock = false,
            ShowNetwork = true, ShowBattery = true, ShowBluetooth = true, ShowVolume = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        },
        ["Dark Flat"] = () => new WonderToolbarConfig
        {
            PresetName = "Dark Flat",
            Position = "Top", BarStyle = "Full Bar", HideMode = "OnOverlap",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 0, SidePadding = 8, CornerRadius = 0,
            BgColor = "141518", BgOpacity = 230, BorderColor = "FFFFFF", BorderOpacity = 0,
            TextColor = "F0F2F5", MutedColor = "9EA4AE", AccentColor = "60A5FA",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowMediaPill = true, ShowDateTime = true, CenterClock = false,
            ShowNetwork = true, ShowBattery = true, ShowBluetooth = true, ShowVolume = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        },
        ["Floating Bar"] = () => new WonderToolbarConfig
        {
            PresetName = "Floating Bar",
            Position = "Top", BarStyle = "Floating Bar", HideMode = "OnOverlap",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 6, SidePadding = 10, CornerRadius = 8,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 0,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowMediaPill = true, ShowDateTime = true, CenterClock = false,
            ShowNetwork = true, ShowBattery = true, ShowBluetooth = true, ShowVolume = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        },
        ["Floating Pills"] = () => new WonderToolbarConfig
        {
            PresetName = "Floating Pills",
            Position = "Top", BarStyle = "Floating Pills", HideMode = "OnOverlap",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 6, SidePadding = 10, CornerRadius = 8,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 0,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowMediaPill = true, ShowDateTime = true, CenterClock = true,
            ShowNetwork = true, ShowBattery = true, ShowBluetooth = true, ShowVolume = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        },
        ["Bottom Bar"] = () => new WonderToolbarConfig
        {
            PresetName = "Bottom Bar",
            Position = "Bottom", BarStyle = "Full Bar", HideMode = "Always",
            BarHeight = 26, FontSize = 11.5f, EdgeMargin = 0, SidePadding = 8, CornerRadius = 0,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 0,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            ShowUserMenu = true, ShowActiveApp = false, ShowCpuUsage = true, ShowRamUsage = true, ShowNetSpeed = false,
            ShowMediaPill = true, ShowDateTime = true, CenterClock = false,
            ShowNetwork = true, ShowBattery = true, ShowBluetooth = true, ShowVolume = true,
            ShowQuickSettings = true, ShowNotifications = true, ShowPowerButton = true
        }
    };
}
