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
    public bool ShowOnAllMonitors { get; set; } = true;
    public bool ShowTooltips { get; set; } = true;
    public string WorkspaceStyle { get; set; } = "Numbered"; // Numbered | Dotted | Named

    // Geometry (slim flat shell bar proportions)
    public int BarHeight { get; set; } = 28;              // 24..40 px
    public float FontSize { get; set; } = 12.0f;          // 10..15 px
    public int EdgeMargin { get; set; } = 0;              // 0..20 px
    public int SidePadding { get; set; } = 8;             // 4..20 px
    public int CornerRadius { get; set; } = 0;            // 0..18 px

    // Appearance (flat translucent surface — Wonder Emerald default)
    public string BgColor { get; set; } = "0D110F";
    public int BgOpacity { get; set; } = 230;
    public string BorderColor { get; set; } = "3BFF53";
    public int BorderOpacity { get; set; } = 0;
    public string TextColor { get; set; } = "ECEFEF";
    public string MutedColor { get; set; } = "9AA8A0";
    public string AccentColor { get; set; } = "3BFF53";

    // Date Format
    public string DateFormat { get; set; } = "ddd d MMM, hh:mm tt";

    // Reorderable 3-Zone Module Layout (any module can live in Left, Center, or Right!)
    public List<string> LeftModules { get; set; } = ["user", "divider", "workspaces", "ram", "cpu", "gpu"];
    public List<string> CenterModules { get; set; } = ["media"];
    public List<string> RightModules { get; set; } = ["keyboard", "network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"];

    public bool HasModule(string id) =>
        LeftModules.Contains(id, StringComparer.OrdinalIgnoreCase) ||
        CenterModules.Contains(id, StringComparer.OrdinalIgnoreCase) ||
        RightModules.Contains(id, StringComparer.OrdinalIgnoreCase);

    public WonderToolbarConfig Clone() =>
        JsonSerializer.Deserialize<WonderToolbarConfig>(JsonSerializer.Serialize(this))!;
}

internal static class ToolbarModuleCatalog
{
    public static readonly (string Id, string Label)[] All =
    [
        ("user",           "User Menu"),
        ("workspaces",     "Workspaces (Virtual Desktops)"),
        ("active-app",     "Focused App Name"),
        ("window-title",   "Focused Window Title"),
        ("ram",            "RAM Usage"),
        ("cpu",            "CPU Usage"),
        ("gpu",            "GPU Usage"),
        ("disk",           "Disk Usage"),
        ("net-speed",      "Live Network Speed"),
        ("media",          "Inline Media Player"),
        ("clock",          "Date & Clock"),
        ("keyboard",       "Keyboard Layout"),
        ("network",        "Network & Wi-Fi"),
        ("battery",        "Battery"),
        ("bluetooth",      "Bluetooth"),
        ("volume",         "Audio & Volume"),
        ("quick-settings", "Quick Settings"),
        ("power",          "Power Menu"),
        ("notifications",  "Notifications & Focus"),
        ("divider",        "Separator (|)")
    ];

    public static string GetLabel(string id) =>
        All.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Label ?? id;
}

internal static class ToolbarPresets
{
    public static readonly Dictionary<string, Func<WonderToolbarConfig>> All = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Wonder Emerald"] = () => new WonderToolbarConfig
        {
            PresetName = "Wonder Emerald",
            Position = "Top", BarStyle = "Full Bar", HideMode = "OnOverlap",
            ShowOnAllMonitors = true, ShowTooltips = true, WorkspaceStyle = "Numbered",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 0, SidePadding = 8, CornerRadius = 0,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 0,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            LeftModules = ["user", "divider", "workspaces", "ram", "cpu", "gpu"],
            CenterModules = ["media"],
            RightModules = ["keyboard", "network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"]
        },
        ["Dark Flat"] = () => new WonderToolbarConfig
        {
            PresetName = "Dark Flat",
            Position = "Top", BarStyle = "Full Bar", HideMode = "OnOverlap",
            ShowOnAllMonitors = true, ShowTooltips = true, WorkspaceStyle = "Numbered",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 0, SidePadding = 8, CornerRadius = 0,
            BgColor = "141518", BgOpacity = 230, BorderColor = "FFFFFF", BorderOpacity = 0,
            TextColor = "F0F2F5", MutedColor = "9EA4AE", AccentColor = "60A5FA",
            LeftModules = ["user", "divider", "workspaces", "ram", "cpu", "gpu"],
            CenterModules = ["media"],
            RightModules = ["keyboard", "network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"]
        },
        ["Floating Bar"] = () => new WonderToolbarConfig
        {
            PresetName = "Floating Bar",
            Position = "Top", BarStyle = "Floating Bar", HideMode = "OnOverlap",
            ShowOnAllMonitors = true, ShowTooltips = true, WorkspaceStyle = "Dotted",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 6, SidePadding = 10, CornerRadius = 8,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 0,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            LeftModules = ["user", "divider", "workspaces", "ram", "cpu", "gpu"],
            CenterModules = ["media"],
            RightModules = ["network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"]
        },
        ["Floating Pills"] = () => new WonderToolbarConfig
        {
            PresetName = "Floating Pills",
            Position = "Top", BarStyle = "Floating Pills", HideMode = "OnOverlap",
            ShowOnAllMonitors = true, ShowTooltips = true, WorkspaceStyle = "Dotted",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 6, SidePadding = 10, CornerRadius = 8,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 0,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            LeftModules = ["user", "workspaces", "ram", "cpu", "gpu"],
            CenterModules = ["clock", "media"],
            RightModules = ["network", "battery", "bluetooth", "volume", "quick-settings", "power", "notifications"]
        },
        ["Bottom Bar"] = () => new WonderToolbarConfig
        {
            PresetName = "Bottom Bar",
            Position = "Bottom", BarStyle = "Full Bar", HideMode = "Always",
            ShowOnAllMonitors = true, ShowTooltips = true, WorkspaceStyle = "Numbered",
            BarHeight = 26, FontSize = 11.5f, EdgeMargin = 0, SidePadding = 8, CornerRadius = 0,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 0,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            LeftModules = ["user", "divider", "ram", "gpu", "cpu"],
            CenterModules = ["media"],
            RightModules = ["network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"]
        }
    };
}
