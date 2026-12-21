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
    public string PresetName { get; set; } = "Seelen UI";

    // Layout & Placement
    public string Position { get; set; } = "Bottom";       // Bottom | Top | Left | Right
    public string DockMode { get; set; } = "Floating Pill"; // Floating Pill | Full Width
    public string HideMode { get; set; } = "OnOverlap";    // Never | OnOverlap | Always
    public int DelayToShowMs { get; set; } = 40;
    public int DelayToHideMs { get; set; } = 750;
    public bool HideWindowsTaskbar { get; set; } = false;
    public bool PauseInGameMode { get; set; } = true;

    // Sizing & Seelen Weg / macOS Wave Animation
    public int IconSize { get; set; } = 44;                // 28..68 px
    public int ZoomSize { get; set; } = 64;                // 44..108 px (pop-up peak size)
    public float WaveRadius { get; set; } = 2.4f;          // 1.2..4.0 wave spread
    public int PopLiftPx { get; set; } = 10;               // 0..32 px upward pop-up lift
    public bool EnableMagnification { get; set; } = true;
    public bool EnableLaunchBounce { get; set; } = true;
    public int ItemSpacing { get; set; } = 6;              // 2..20 px
    public int Padding { get; set; } = 7;                  // 4..20 px
    public int EdgeMargin { get; set; } = 8;               // 0..180 px
    public int CornerRadius { get; set; } = 12;            // 0..36 px

    // Seelen UI Weg Dock Modules (ordered module manager list)
    public List<string> DockModules { get; set; } =
    [
        "start", "search", "taskview", "divider", "pinned", "running", "divider", "player", "recycle-bin", "show-desktop"
    ];

    // Legacy flags retained for backward-compatible JSON loading & behavior options
    public bool ShowStartButton { get; set; } = true;
    public bool ShowSearchButton { get; set; } = true;
    public bool ShowTaskViewButton { get; set; } = true;
    public bool ShowMediaModule { get; set; } = false;
    public bool ShowRecycleBin { get; set; } = true;
    public bool ShowDesktopButton { get; set; } = true;
    public bool ShowEndTask { get; set; } = true;
    public bool UseCustomStartMenu { get; set; } = true;
    public bool ShowRunningApps { get; set; } = true;
    public bool ShowTooltips { get; set; } = true;
    public bool ShowRunningDots { get; set; } = true;
    public bool ShowInstanceCounter { get; set; } = true;
    public bool SeparateRunningApps { get; set; } = true;
    public bool MiddleClickNewInstance { get; set; } = true;

    public bool HasModule(string id) =>
        DockModules != null && DockModules.Contains(id, StringComparer.OrdinalIgnoreCase);

    // Appearance & Icon Filter (Seelen UI / 2-color gradient background)
    public string BgColor { get; set; } = "131513";
    public string BgColor2 { get; set; } = "1E231E";
    public int BgGradientAngle { get; set; } = 90;         // 0 | 45 | 90 | 135 deg
    public int BgOpacity { get; set; } = 228;              // 0..250 (0 = transparent floating icons)
    public string BorderColor { get; set; } = "FFFFFF";
    public int BorderOpacity { get; set; } = 28;
    public string AccentColor { get; set; } = "B4F030";
    public string IndicatorColor { get; set; } = "B4F030";
    public string IconFilter { get; set; } = "Normal";     // Normal | Monochrome | Accent Tint
    public int IconBrightness { get; set; } = 100;         // 60..130 %

    // Custom Start Menu Customization
    public string StartMenuAlignment { get; set; } = "Center"; // Left | Center | Right | Above Start
    public int StartMenuEdgeGap { get; set; } = 10;            // 0..180 px gap from dock/edge
    public int StartMenuOffsetX { get; set; } = 0;             // -600..600 px horizontal offset
    public int StartMenuOffsetY { get; set; } = 0;             // -400..400 px vertical offset
    public string StartMenuDefaultTab { get; set; } = "Pinned"; // Pinned | All
    public int StartMenuWidth { get; set; } = 580;             // 440..760 px
    public int StartMenuHeight { get; set; } = 556;            // 420..720 px
    public int StartMenuColumns { get; set; } = 5;             // 4..7 grid columns
    public int StartMenuCornerRadius { get; set; } = 12;       // 4..24 px
    public int StartMenuOpacity { get; set; } = 242;           // 160..255
    public string StartMenuBgColor { get; set; } = "131513";   // hex color
    public bool StartMenuShowSearch { get; set; } = true;
    public bool StartMenuShowFooter { get; set; } = true;

    // Pinned Applications
    public bool ImportedTaskbarPins { get; set; } = false;
    public bool HidePinnedModule { get; set; } = false;
    public List<DockPinnedApp> PinnedApps { get; set; } = [];
    public bool HasCustomStartPins { get; set; } = false;
    public List<DockPinnedApp> StartMenuPinnedApps { get; set; } = [];

    public WonderDockConfig Clone() =>
        JsonSerializer.Deserialize<WonderDockConfig>(JsonSerializer.Serialize(this))!;
}

internal static class DockModuleCatalog
{
    public static readonly (string Id, string Label)[] All =
    [
        ("start",        "Start Menu"),
        ("search",       "Search"),
        ("taskview",     "Task View"),
        ("pinned",       "Pinned Apps"),
        ("running",      "Running Apps"),
        ("player",       "Media Player (Now Playing)"),
        ("media-mini",   "Media Buttons (Mini)"),
        ("recycle-bin",  "Recycle Bin"),
        ("show-desktop", "Show Desktop"),
        ("divider",      "Separator (|)")
    ];

    public static string GetLabel(string id) =>
        All.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Label ?? id;
}

internal enum DockEntryKind
{
    StartButton,
    SearchButton,
    TaskViewButton,
    Separator,
    PinnedApp,
    RunningApp,
    MediaPlayer,
    MediaPrev,
    MediaPlayPause,
    MediaNext,
    RecycleBin,
    ShowDesktop
}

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
    public int ModuleIndex { get; set; } = -1;
    public int PinnedIndex { get; set; } = -1;
    public List<IntPtr> Windows { get; } = [];
    public IntPtr PrimaryHwnd => Windows.Count > 0 ? Windows[0] : IntPtr.Zero;

    // Per-item second-order spring physics state (VSync-paced during interaction)
    public float CurrentSize;
    public float SizeVel;
    public float CurrentLift;
    public float LiftVel;
    public float BouncePhase; // > 0 when playing macOS launch bounce
    public float HoverGlow;
    public float NotchWidth;      // Animated active-window indicator length (0 -> 6 -> 16px)
    public float NotchWidthVel;
    public float NotchAlpha;      // 0..1 fade-in/out when app opens/closes
    public float NotchFocusBlend; // 0..1 smooth color blend between running & focused accent
    public System.Drawing.RectangleF LastHitRect;
}

internal static class DockPresets
{
    public static readonly Dictionary<string, Func<WonderDockConfig>> All = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Seelen UI"] = () => new WonderDockConfig
        {
            PresetName = "Seelen UI",
            Position = "Bottom", DockMode = "Floating Pill", HideMode = "OnOverlap",
            IconSize = 44, ZoomSize = 64, WaveRadius = 2.4f, PopLiftPx = 10,
            EnableMagnification = true, EnableLaunchBounce = true, UseCustomStartMenu = true,
            ShowStartButton = true, ShowSearchButton = true, ShowTaskViewButton = true,
            ShowMediaModule = true, ShowRecycleBin = true, ShowDesktopButton = true, ShowEndTask = true,
            ItemSpacing = 6, Padding = 7, EdgeMargin = 8, CornerRadius = 12,
            BgColor = "131513", BgColor2 = "1E231E", BgGradientAngle = 90, BgOpacity = 228, BorderColor = "FFFFFF", BorderOpacity = 28,
            AccentColor = "B4F030", IndicatorColor = "B4F030", IconFilter = "Normal", IconBrightness = 100
        },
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
