using System.Drawing;
using System.Text.Json;

namespace WonderToolbarAddon;

internal static class ToolbarFonts
{
    public static readonly string[] Options =
    [
        "Segoe UI Variable Text",
        "Segoe UI Variable Display",
        "Segoe UI",
        "Quicksand",
        "Inter",
        "Outfit",
        "Poppins",
        "Montserrat"
    ];

    public static Font Create(string? family, float px, bool semibold = false, bool bold = false)
    {
        string fam = string.IsNullOrWhiteSpace(family) ? "Segoe UI Variable Text" : family.Trim();
        try
        {
            if (semibold && !bold)
            {
                if (fam.Equals("Segoe UI Variable Text", StringComparison.OrdinalIgnoreCase))
                    return new Font("Segoe UI Variable Text Semibold", px, FontStyle.Regular, GraphicsUnit.Pixel);
                if (fam.Equals("Segoe UI Variable Display", StringComparison.OrdinalIgnoreCase))
                    return new Font("Segoe UI Variable Display Semib", px, FontStyle.Regular, GraphicsUnit.Pixel);
                if (fam.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase))
                    return new Font("Segoe UI Semibold", px, FontStyle.Regular, GraphicsUnit.Pixel);
                if (fam.Equals("Quicksand", StringComparison.OrdinalIgnoreCase))
                    return new Font("Quicksand SemiBold", px, FontStyle.Regular, GraphicsUnit.Pixel);
                return new Font(fam, px, FontStyle.Bold, GraphicsUnit.Pixel);
            }
            return new Font(fam, px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }
        catch
        {
            return new Font(semibold ? "Segoe UI Semibold" : "Segoe UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }
    }
}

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
    public bool HideWindowsTaskbar { get; set; } = false;
    public bool PauseInGameMode { get; set; } = true;
    public string WorkspaceStyle { get; set; } = "Numbered"; // Numbered | Dotted | Named

    // Geometry & Typography
    public int BarHeight { get; set; } = 28;              // 20..40 px
    public string FontFamily { get; set; } = "Segoe UI Variable Text";
    public float FontSize { get; set; } = 12.0f;          // 10..15 px
    public int EdgeMargin { get; set; } = 0;              // 0..120 px
    public int SidePadding { get; set; } = 8;             // 4..20 px
    public int CornerRadius { get; set; } = 0;            // 0..18 px

    // Appearance (flat translucent surface — Wonder Emerald default)
    public string BgColor { get; set; } = "0D110F";
    public int BgOpacity { get; set; } = 230;
    public string BorderColor { get; set; } = "2E343D";
    public int BorderOpacity { get; set; } = 90;
    public string TextColor { get; set; } = "ECEFEF";
    public string MutedColor { get; set; } = "9AA8A0";
    public string AccentColor { get; set; } = "3BFF53";

    // Optional Power Modal custom overrides (used by Mond Classic preset)
    public string PowerModalBgColor { get; set; } = "";
    public string PowerModalTileColor { get; set; } = "";
    public bool PowerModalDottedAvatar { get; set; }

    // Date Format
    public string DateFormat { get; set; } = "ddd d MMM, hh:mm tt";

    // Reorderable 3-Zone Module Layout (any module can live in Left, Center, or Right!)
    public List<string> LeftModules { get; set; } = ["user", "divider", "workspaces", "ram", "cpu", "gpu"];
    public List<string> CenterModules { get; set; } = ["media"];
    public List<string> RightModules { get; set; } = ["tray", "keyboard", "network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"];

    // Tray apps pinned directly beside the System Tray icon on the bar (stored by ProcessName)
    public List<string> PinnedTrayApps { get; set; } = [];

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
        ("tray",           "System Tray"),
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
            BarHeight = 28, FontFamily = "Segoe UI Variable Text", FontSize = 12f, EdgeMargin = 0, SidePadding = 8, CornerRadius = 0,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 70,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            LeftModules = ["user", "divider", "workspaces", "ram", "cpu", "gpu"],
            CenterModules = ["media"],
            RightModules = ["tray", "keyboard", "network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"]
        },
        ["Mond Classic"] = () => new WonderToolbarConfig
        {
            PresetName = "Mond Classic",
            Position = "Bottom", BarStyle = "Full Bar", HideMode = "Always",
            DelayToShowMs = 0, DelayToHideMs = 910,
            ShowOnAllMonitors = true, ShowTooltips = true, WorkspaceStyle = "Numbered",
            BarHeight = 22, FontFamily = "Segoe UI Variable Text", FontSize = 11.8f, EdgeMargin = 0, SidePadding = 6, CornerRadius = 0,
            BgColor = "18181B", BgOpacity = 230, BorderColor = "27272A", BorderOpacity = 110,
            TextColor = "F4F4F5", MutedColor = "A1A1AA", AccentColor = "E183D9",
            PowerModalBgColor = "000000", PowerModalTileColor = "700084", PowerModalDottedAvatar = true,
            DateFormat = "ddd d MMM, hh:mm tt",
            LeftModules = ["divider", "user", "ram", "gpu", "cpu"],
            CenterModules = ["media"],
            RightModules = ["tray", "network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"]
        },
        ["Dark Flat"] = () => new WonderToolbarConfig
        {
            PresetName = "Dark Flat",
            Position = "Top", BarStyle = "Full Bar", HideMode = "OnOverlap",
            ShowOnAllMonitors = true, ShowTooltips = true, WorkspaceStyle = "Numbered",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 0, SidePadding = 8, CornerRadius = 0,
            BgColor = "141518", BgOpacity = 230, BorderColor = "2E343D", BorderOpacity = 110,
            TextColor = "F0F2F5", MutedColor = "9EA4AE", AccentColor = "60A5FA",
            LeftModules = ["user", "divider", "workspaces", "ram", "cpu", "gpu"],
            CenterModules = ["media"],
            RightModules = ["tray", "keyboard", "network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"]
        },
        ["Floating Bar"] = () => new WonderToolbarConfig
        {
            PresetName = "Floating Bar",
            Position = "Top", BarStyle = "Floating Bar", HideMode = "OnOverlap",
            ShowOnAllMonitors = true, ShowTooltips = true, WorkspaceStyle = "Dotted",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 6, SidePadding = 10, CornerRadius = 8,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 70,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            LeftModules = ["user", "divider", "workspaces", "ram", "cpu", "gpu"],
            CenterModules = ["media"],
            RightModules = ["tray", "network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"]
        },
        ["Floating Pills"] = () => new WonderToolbarConfig
        {
            PresetName = "Floating Pills",
            Position = "Top", BarStyle = "Floating Pills", HideMode = "OnOverlap",
            ShowOnAllMonitors = true, ShowTooltips = true, WorkspaceStyle = "Dotted",
            BarHeight = 28, FontSize = 12f, EdgeMargin = 6, SidePadding = 10, CornerRadius = 8,
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 70,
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
            BgColor = "0D110F", BgOpacity = 230, BorderColor = "3BFF53", BorderOpacity = 70,
            TextColor = "ECEFEF", MutedColor = "9AA8A0", AccentColor = "3BFF53",
            LeftModules = ["user", "divider", "ram", "gpu", "cpu"],
            CenterModules = ["media"],
            RightModules = ["network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"]
        }
    };
}
