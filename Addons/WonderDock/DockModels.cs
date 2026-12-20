using System.Text.Json;

namespace WonderDockAddon;

public sealed class DockPinnedApp
{
    public string Name { get; set; } = "";
    public string TargetPath { get; set; } = "";      // .exe, .lnk, or shell:AppsFolder\...
    public string ProcessName { get; set; } = "";     // exe name without .exe for running-window matching
    public string Arguments { get; set; } = "";
    public string IconPath { get; set; } = "";        // optional custom .ico/.png/.exe path
}

public sealed class WonderDockConfig
{
    public string PresetName { get; set; } = "Wonder Emerald";

    // Layout & Placement
    public string Position { get; set; } = "Bottom";       // Bottom | Top | Left | Right
    public string DockMode { get; set; } = "Floating Pill"; // Floating Pill | Full Width
    public string HideMode { get; set; } = "OnOverlap";    // Never | OnOverlap | Always
    public int DelayToShowMs { get; set; } = 40;
    public int DelayToHideMs { get; set; } = 750;
    public bool HideWindowsTaskbar { get; set; } = false;
    public bool PauseInGameMode { get; set; } = true;

    // Sizing & macOS/Seelen Wave Animation
    public int IconSize { get; set; } = 50;                // 28..68 px
    public int ZoomSize { get; set; } = 70;                // 44..108 px (pop-up peak size)
    public float WaveRadius { get; set; } = 2.4f;          // 1.2..4.0 wave spread
    public int PopLiftPx { get; set; } = 12;               // 0..32 px upward pop-up lift
    public bool EnableMagnification { get; set; } = true;
    public bool EnableLaunchBounce { get; set; } = true;
    public int ItemSpacing { get; set; } = 8;              // 2..20 px
    public int Padding { get; set; } = 8;                  // 4..20 px
    public int EdgeMargin { get; set; } = 8;               // 0..32 px
    public int CornerRadius { get; set; } = 14;            // 0..36 px

    // Features & Indicators
    public bool ShowStartButton { get; set; } = true;
    public bool UseCustomStartMenu { get; set; } = true;
    public bool ShowRunningApps { get; set; } = true;
    public bool ShowTooltips { get; set; } = true;
    public bool ShowRunningDots { get; set; } = true;
    public bool ShowInstanceCounter { get; set; } = true;
    public bool SeparateRunningApps { get; set; } = true;
    public bool MiddleClickNewInstance { get; set; } = true;

    // Appearance & Icon Filter (Wonder Emerald default)
    public string BgColor { get; set; } = "090E0B";
    public int BgOpacity { get; set; } = 0;                // 0..250 (0 = transparent, no background bar)
    public string BorderColor { get; set; } = "3BFF53";
    public int BorderOpacity { get; set; } = 105;
    public string AccentColor { get; set; } = "3BFF53";
    public string IndicatorColor { get; set; } = "3BFF53";
    public string IconFilter { get; set; } = "Normal";     // Normal | Monochrome | Accent Tint
    public int IconBrightness { get; set; } = 100;         // 60..130 %

    // Pinned Applications
    public bool ImportedTaskbarPins { get; set; } = false;
    public List<DockPinnedApp> PinnedApps { get; set; } = [];

    public WonderDockConfig Clone() =>
        JsonSerializer.Deserialize<WonderDockConfig>(JsonSerializer.Serialize(this))!;
}

internal enum DockEntryKind { StartButton, Separator, PinnedApp, RunningApp }

internal sealed class DockItemModel
{
    public string Key { get; set; } = "";
    public DockEntryKind Kind { get; set; }
    public string DisplayName { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string LaunchPath { get; set; } = "";
    public string LaunchArgs { get; set; } = "";
    public string IconPath { get; set; } = "";
    public bool IsPinned { get; set; }
    public bool IsRunning { get; set; }
    public bool IsFocused { get; set; }
    public int WindowCount { get; set; }
    public List<IntPtr> Windows { get; } = [];
    public IntPtr PrimaryHwnd => Windows.Count > 0 ? Windows[0] : IntPtr.Zero;

    // Per-item second-order spring physics state (VSync-paced during interaction)
    public float CurrentSize;
    public float SizeVel;
    public float CurrentLift;
    public float LiftVel;
    public float BouncePhase; // > 0 when playing macOS launch bounce
    public float HoverGlow;
    public System.Drawing.RectangleF LastHitRect;
}

internal static class DockPresets
{
    public static readonly Dictionary<string, Func<WonderDockConfig>> All = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Wonder Emerald"] = () => new WonderDockConfig
        {
            PresetName = "Wonder Emerald",
            Position = "Bottom", DockMode = "Floating Pill", HideMode = "OnOverlap",
            IconSize = 50, ZoomSize = 70, WaveRadius = 2.4f, PopLiftPx = 12,
            EnableMagnification = true, EnableLaunchBounce = true, UseCustomStartMenu = true,
            ItemSpacing = 8, Padding = 8, EdgeMargin = 8, CornerRadius = 14,
            BgColor = "0B100D", BgOpacity = 220, BorderColor = "3BFF53", BorderOpacity = 85,
            AccentColor = "3BFF53", IndicatorColor = "3BFF53", IconFilter = "Normal", IconBrightness = 100
        },
        ["Dark Glass"] = () => new WonderDockConfig
        {
            PresetName = "Dark Glass",
            Position = "Bottom", DockMode = "Floating Pill", HideMode = "OnOverlap",
            IconSize = 50, ZoomSize = 70, WaveRadius = 2.4f, PopLiftPx = 12,
            EnableMagnification = true, EnableLaunchBounce = true, UseCustomStartMenu = true,
            ItemSpacing = 8, Padding = 8, EdgeMargin = 8, CornerRadius = 14,
            BgColor = "16181C", BgOpacity = 212, BorderColor = "FFFFFF", BorderOpacity = 34,
            AccentColor = "60A5FA", IndicatorColor = "FFFFFF", IconFilter = "Normal", IconBrightness = 100
        },
        ["macOS Frosted"] = () => new WonderDockConfig
        {
            PresetName = "macOS Frosted",
            Position = "Bottom", DockMode = "Floating Pill", HideMode = "OnOverlap",
            IconSize = 48, ZoomSize = 82, WaveRadius = 2.7f, PopLiftPx = 18,
            EnableMagnification = true, EnableLaunchBounce = true, UseCustomStartMenu = true,
            ItemSpacing = 7, Padding = 8, EdgeMargin = 8, CornerRadius = 22,
            BgColor = "1E2128", BgOpacity = 190, BorderColor = "FFFFFF", BorderOpacity = 65,
            AccentColor = "60A5FA", IndicatorColor = "E2E8F0", IconFilter = "Normal", IconBrightness = 100
        },
        ["Minimal Mono"] = () => new WonderDockConfig
        {
            PresetName = "Minimal Mono",
            Position = "Bottom", DockMode = "Floating Pill", HideMode = "Always",
            IconSize = 46, ZoomSize = 72, WaveRadius = 2.4f, PopLiftPx = 13,
            EnableMagnification = true, EnableLaunchBounce = true, UseCustomStartMenu = true,
            ItemSpacing = 8, Padding = 8, EdgeMargin = 8, CornerRadius = 18,
            BgColor = "0B0C0E", BgOpacity = 218, BorderColor = "2E343D", BorderOpacity = 115,
            AccentColor = "FFFFFF", IndicatorColor = "FFFFFF", IconFilter = "Monochrome", IconBrightness = 95
        },
        ["Full Width Taskbar"] = () => new WonderDockConfig
        {
            PresetName = "Full Width Taskbar",
            Position = "Bottom", DockMode = "Full Width", HideMode = "Never",
            IconSize = 40, ZoomSize = 58, WaveRadius = 2.1f, PopLiftPx = 9,
            EnableMagnification = true, EnableLaunchBounce = true, UseCustomStartMenu = true,
            ItemSpacing = 6, Padding = 6, EdgeMargin = 0, CornerRadius = 0,
            BgColor = "0B100D", BgOpacity = 228, BorderColor = "3BFF53", BorderOpacity = 95,
            AccentColor = "3BFF53", IndicatorColor = "3BFF53", IconFilter = "Normal", IconBrightness = 100
        }
    };
}
