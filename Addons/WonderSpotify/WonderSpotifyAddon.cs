using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderSpotifyAddon;

public sealed class WonderSpotifyConfig
{
    public string PresetName { get; set; } = "Sleek Glass";
    public string PresetPlacement { get; set; } = "BottomLeft"; // BottomLeft | BottomRight | TopLeft | TopRight | BottomCenter | Center
    public bool HasSavedPosition { get; set; } = false;
    public int PosX { get; set; } = 0;
    public int PosY { get; set; } = 0;
    public bool HasSavedAnchor { get; set; } = false;
    public double AnchorX { get; set; } = 0;
    public double AnchorY { get; set; } = 0;

    public int Width { get; set; } = 376;
    public float Scale { get; set; } = 1.00f;
    public int Opacity { get; set; } = 248;
    public string LayerMode { get; set; } = "Desktop Wallpaper";
    public bool LockPosition { get; set; } = true;

    // Universal media source & behavior
    public string SourceMode { get; set; } = "All Players"; // All Players | Spotify Priority | Spotify Only
    public bool HideWhenIdle { get; set; } = true;
    public bool HideWhenPaused { get; set; } = false;
    public bool PauseInGameMode { get; set; } = true;

    // 2D Composable Layout Builder (add, remove, and drag-reorder modules!)
    public string ArtPosition { get; set; } = "Left";     // Left | Right | Top | Bottom | None
    public string ArtShape { get; set; } = "Rounded";     // Rounded | Circle | Vinyl Disc
    public int ArtSize { get; set; } = 86;                // 44..240 px
    public string[] ActiveModules { get; set; } = ["Badge", "Title", "Artist", "Progress"];
    public Dictionary<string, int> ModuleGaps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string VerticalAlign { get; set; } = "Center"; // Top | Center | Bottom
    public int InnerPadding { get; set; } = 12;           // 4..28 px
    public int ContentGap { get; set; } = 14;             // 4..28 px
    public int LineSpacing { get; set; } = 3;             // 0..14 px
    public string TextAlignment { get; set; } = "Left";   // Left | Center | Right
    public int ArtRadius { get; set; } = 12;              // 0..48 px
    public int ProgressHeight { get; set; } = 4;          // 2..8 px

    // Fully customizable & removable Card / Backdrop
    public string CardStyle { get; set; } = "Glass Card"; // None | Glass Card | Solid Card | Outline | Gradient Card | Soft Glow
    public int CardOpacity { get; set; } = 200;           // 0..245
    public int CornerRadius { get; set; } = 18;           // 0..44 px
    public int CardBorderWidth { get; set; } = 1;         // 0..4 px
    public bool OuterGlow { get; set; } = true;
    public string CardColor { get; set; } = "0A0E0C";
    public string CardAccent { get; set; } = "1DB954";

    // Beat-Responsive Player Effects + Per-Element Targeting
    public string PlayerEffect { get; set; } = "None";    // None | Ghost Echo | Smooth Breath | Ripple Rings | Beat Glow
    public bool BeatResponsive { get; set; } = true;      // Sync effects to live WASAPI FFT kick/bass beats
    public float BeatSensitivity { get; set; } = 1.00f;   // 0.40..2.50 x
    public float EffectSpeed { get; set; } = 1.00f;       // 0.50..2.50 x
    public float EffectStrength { get; set; } = 1.00f;    // 0.25..2.00 x
    public bool EffectOnCover { get; set; } = true;
    public bool EffectOnTitle { get; set; } = true;
    public bool EffectOnArtist { get; set; } = false;
    public bool EffectOnMeta { get; set; } = false;
    public bool EffectOnProgress { get; set; } = false;
    public bool EffectOnCard { get; set; } = false;

    // Per-Element Typography, Font Weights & Colors
    public string FontTitle { get; set; } = "Segoe UI";
    public string WeightTitle { get; set; } = "SemiBold"; // Light | Regular | Medium | SemiBold | Bold | ExtraBold | Black
    public int TitleSize { get; set; } = 16;              // 11..32 px
    public string TitleColor { get; set; } = "FFFFFF";

    public string FontArtist { get; set; } = "Segoe UI";
    public string WeightArtist { get; set; } = "Regular";
    public int ArtistSize { get; set; } = 12;             // 9..24 px
    public string ArtistColor { get; set; } = "A8B5AD";

    public string FontMeta { get; set; } = "Segoe UI";
    public string WeightMeta { get; set; } = "SemiBold";
    public int MetaSize { get; set; } = 10;               // 8..18 px

    public string FontTimestamp { get; set; } = "Consolas";
    public string WeightTimestamp { get; set; } = "Regular";

    public bool DynamicArtColor { get; set; } = true;
    public string AccentColor { get; set; } = "1DB954";

    // Sub-options
    public bool ShowTimestamps { get; set; } = true;
    public bool SpinVinyl { get; set; } = true;

    // Independent Song Change Popup (separate Always-on-Top toast window)
    public bool TrackChangePopup { get; set; } = false;
    public string PopupStyle { get; set; } = "Sleek Toast";       // Sleek Toast | Compact Pill | Minimal Banner
    public string PopupPosition { get; set; } = "Top Right";      // Top Left | Top Center | Top Right | Bottom Left | Bottom Center | Bottom Right
    public float PopupDurationSec { get; set; } = 4.0f;           // 2.0..8.0 s
    public float PopupScale { get; set; } = 1.00f;                // 0.75..1.40 x
    public int PopupOpacity { get; set; } = 236;                  // 100..255
    public int PopupMargin { get; set; } = 24;                    // 0..200 px
    public bool PopupShowArt { get; set; } = true;
    public bool PopupDynamicColor { get; set; } = true;
    public string PopupAccentColor { get; set; } = "3BFF53";
    public string PopupBgColor { get; set; } = "0B100D";

    public WonderSpotifyConfig Clone() => JsonSerializer.Deserialize<WonderSpotifyConfig>(JsonSerializer.Serialize(this))!;
}

public sealed class WonderSpotifyAddon : IWidgetAddon
{
    public string Id => "wonder-spotify";
    public string Name => "Music & Equalizer";
    public string Description => "Universal desktop music player and real-time audio spectrum equalizer with dynamic album-art colors, beat effects, track popups, and per-app audio filtering.";
    public string Version => "2.5";
    public string IconGlyph => "♫";
    public bool EnabledByDefault => false;
    public bool PauseInGameMode => _cfg.PauseInGameMode;
    public bool IsRunning => _window != null && !_window.IsDisposed;

    private static readonly string[] AllModules = ["Badge", "Title", "Artist", "Album", "Progress", "Equalizer"];
    private static readonly string[] FontWeights = ["Light", "Regular", "Medium", "SemiBold", "Bold", "ExtraBold", "Black"];

    // Every built-in preset is 100% built from the exact 2D composable layout, card, typography & effect controls!
    private static readonly Dictionary<string, Func<WonderSpotifyConfig>> BuiltInPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sleek Glass"] = () => new WonderSpotifyConfig
        {
            PresetName = "Sleek Glass", PresetPlacement = "BottomLeft",
            ArtPosition = "Left", ArtShape = "Rounded", ArtSize = 86, VerticalAlign = "Center",
            ActiveModules = ["Badge", "Title", "Artist", "Progress"],
            CardStyle = "Glass Card", Width = 376, Scale = 1.00f, Opacity = 248,
            InnerPadding = 12, ContentGap = 14, LineSpacing = 3, TextAlignment = "Left",
            CardOpacity = 200, CornerRadius = 18, CardBorderWidth = 1, OuterGlow = true, ArtRadius = 12, ProgressHeight = 4,
            PlayerEffect = "None", BeatResponsive = true, BeatSensitivity = 1.00f, EffectSpeed = 1.00f, EffectStrength = 1.00f,
            EffectOnCover = true, EffectOnTitle = true, EffectOnArtist = false, EffectOnMeta = false, EffectOnProgress = false, EffectOnCard = false,
            FontTitle = "Segoe UI", WeightTitle = "SemiBold", TitleSize = 16, TitleColor = "FFFFFF",
            FontArtist = "Segoe UI", WeightArtist = "Regular", ArtistSize = 12, ArtistColor = "A8B5AD",
            FontMeta = "Segoe UI", WeightMeta = "SemiBold", MetaSize = 10, FontTimestamp = "Consolas", WeightTimestamp = "Regular",
            DynamicArtColor = true, AccentColor = "1DB954", CardColor = "0A0E0C", CardAccent = "1DB954", ShowTimestamps = true
        },
        ["Ghost Pulse"] = () => new WonderSpotifyConfig
        {
            PresetName = "Ghost Pulse", PresetPlacement = "BottomLeft",
            ArtPosition = "Left", ArtShape = "Rounded", ArtSize = 90, VerticalAlign = "Center",
            ActiveModules = ["Badge", "Title", "Artist", "Progress"],
            CardStyle = "None", Width = 368, Scale = 1.00f, Opacity = 255,
            InnerPadding = 10, ContentGap = 16, LineSpacing = 3, TextAlignment = "Left",
            CardOpacity = 0, CornerRadius = 18, CardBorderWidth = 0, OuterGlow = false, ArtRadius = 14, ProgressHeight = 4,
            PlayerEffect = "Ghost Echo", BeatResponsive = true, BeatSensitivity = 1.15f, EffectSpeed = 1.00f, EffectStrength = 1.15f,
            EffectOnCover = true, EffectOnTitle = true, EffectOnArtist = false, EffectOnMeta = false, EffectOnProgress = true, EffectOnCard = false,
            FontTitle = "Segoe UI", WeightTitle = "Bold", TitleSize = 18, TitleColor = "FFFFFF",
            FontArtist = "Segoe UI", WeightArtist = "Medium", ArtistSize = 13, ArtistColor = "CBD5E1",
            FontMeta = "Segoe UI", WeightMeta = "SemiBold", MetaSize = 10, FontTimestamp = "Consolas", WeightTimestamp = "Regular",
            DynamicArtColor = true, AccentColor = "3BFF53", CardColor = "0A0E0C", CardAccent = "3BFF53", ShowTimestamps = true
        },
        ["Floating Art"] = () => new WonderSpotifyConfig
        {
            PresetName = "Floating Art", PresetPlacement = "TopRight",
            ArtPosition = "Top", ArtShape = "Rounded", ArtSize = 196, VerticalAlign = "Center",
            ActiveModules = ["Title", "Artist", "Progress"],
            CardStyle = "None", Width = 224, Scale = 1.00f, Opacity = 255,
            InnerPadding = 8, ContentGap = 12, LineSpacing = 3, TextAlignment = "Center",
            CardOpacity = 0, CornerRadius = 18, CardBorderWidth = 0, OuterGlow = false, ArtRadius = 16, ProgressHeight = 3,
            PlayerEffect = "Smooth Breath", BeatResponsive = true, BeatSensitivity = 1.10f, EffectSpeed = 1.00f, EffectStrength = 1.00f,
            EffectOnCover = true, EffectOnTitle = true, EffectOnArtist = false, EffectOnMeta = false, EffectOnProgress = false, EffectOnCard = false,
            FontTitle = "Segoe UI", WeightTitle = "SemiBold", TitleSize = 16, TitleColor = "FFFFFF",
            FontArtist = "Segoe UI", WeightArtist = "Light", ArtistSize = 12, ArtistColor = "CBD5E1",
            FontMeta = "Segoe UI", WeightMeta = "SemiBold", MetaSize = 10, FontTimestamp = "Consolas", WeightTimestamp = "Regular",
            DynamicArtColor = true, AccentColor = "FFFFFF", CardColor = "0A0E0C", CardAccent = "FFFFFF", ShowTimestamps = false
        },
        ["Vinyl Echo"] = () => new WonderSpotifyConfig
        {
            PresetName = "Vinyl Echo", PresetPlacement = "BottomLeft",
            ArtPosition = "Left", ArtShape = "Vinyl Disc", ArtSize = 96, VerticalAlign = "Center",
            ActiveModules = ["Title", "Artist", "Progress"],
            CardStyle = "Soft Glow", Width = 376, Scale = 1.00f, Opacity = 250,
            InnerPadding = 12, ContentGap = 16, LineSpacing = 4, TextAlignment = "Left",
            CardOpacity = 145, CornerRadius = 20, CardBorderWidth = 0, OuterGlow = false, ArtRadius = 48, ProgressHeight = 4,
            PlayerEffect = "Ghost Echo", BeatResponsive = true, BeatSensitivity = 1.10f, EffectSpeed = 0.90f, EffectStrength = 1.15f,
            EffectOnCover = true, EffectOnTitle = true, EffectOnArtist = false, EffectOnMeta = false, EffectOnProgress = false, EffectOnCard = false,
            FontTitle = "Segoe UI", WeightTitle = "SemiBold", TitleSize = 16, TitleColor = "FFFFFF",
            FontArtist = "Segoe UI", WeightArtist = "Regular", ArtistSize = 12, ArtistColor = "B0BDB5",
            FontMeta = "Segoe UI", WeightMeta = "SemiBold", MetaSize = 10, FontTimestamp = "Consolas", WeightTimestamp = "Regular",
            DynamicArtColor = true, AccentColor = "1DB954", CardColor = "12291A", CardAccent = "1DB954",
            SpinVinyl = true, ShowTimestamps = true
        },
        ["Compact Pill"] = () => new WonderSpotifyConfig
        {
            PresetName = "Compact Pill", PresetPlacement = "BottomRight",
            ArtPosition = "Left", ArtShape = "Circle", ArtSize = 48, VerticalAlign = "Center",
            ActiveModules = ["Title", "Artist", "Progress"],
            CardStyle = "Glass Card", Width = 324, Scale = 1.00f, Opacity = 248,
            InnerPadding = 8, ContentGap = 12, LineSpacing = 2, TextAlignment = "Left",
            CardOpacity = 215, CornerRadius = 36, CardBorderWidth = 1, OuterGlow = true, ArtRadius = 28, ProgressHeight = 3,
            PlayerEffect = "Beat Glow", BeatResponsive = true, BeatSensitivity = 1.10f, EffectSpeed = 1.00f, EffectStrength = 1.00f,
            EffectOnCover = true, EffectOnTitle = false, EffectOnArtist = false, EffectOnMeta = false, EffectOnProgress = true, EffectOnCard = true,
            FontTitle = "Segoe UI", WeightTitle = "SemiBold", TitleSize = 14, TitleColor = "FFFFFF",
            FontArtist = "Segoe UI", WeightArtist = "Regular", ArtistSize = 11, ArtistColor = "9CA8A0",
            FontMeta = "Segoe UI", WeightMeta = "SemiBold", MetaSize = 10, FontTimestamp = "Consolas", WeightTimestamp = "Regular",
            DynamicArtColor = true, AccentColor = "1DB954", CardColor = "0B0F0D", CardAccent = "1DB954", ShowTimestamps = false
        },
        ["Minimal Text"] = () => new WonderSpotifyConfig
        {
            PresetName = "Minimal Text", PresetPlacement = "TopLeft",
            ArtPosition = "None", ArtShape = "Rounded", ArtSize = 80, VerticalAlign = "Center",
            ActiveModules = ["Title", "Artist", "Progress"],
            CardStyle = "None", Width = 340, Scale = 1.00f, Opacity = 255,
            InnerPadding = 8, ContentGap = 10, LineSpacing = 4, TextAlignment = "Left",
            CardOpacity = 0, CornerRadius = 16, CardBorderWidth = 0, OuterGlow = false, ArtRadius = 10, ProgressHeight = 3,
            PlayerEffect = "Ghost Echo", BeatResponsive = true, BeatSensitivity = 1.10f, EffectSpeed = 1.00f, EffectStrength = 1.05f,
            EffectOnCover = false, EffectOnTitle = true, EffectOnArtist = true, EffectOnMeta = false, EffectOnProgress = true, EffectOnCard = false,
            FontTitle = "Segoe UI", WeightTitle = "Bold", TitleSize = 19, TitleColor = "FFFFFF",
            FontArtist = "Segoe UI", WeightArtist = "Medium", ArtistSize = 13, ArtistColor = "CBD5E1",
            FontMeta = "Segoe UI", WeightMeta = "Regular", MetaSize = 10, FontTimestamp = "Consolas", WeightTimestamp = "Regular",
            DynamicArtColor = false, AccentColor = "FFFFFF", CardColor = "000000", CardAccent = "FFFFFF", ShowTimestamps = false
        },
        ["Album Showcase"] = () => new WonderSpotifyConfig
        {
            PresetName = "Album Showcase", PresetPlacement = "TopRight",
            ArtPosition = "Top", ArtShape = "Rounded", ArtSize = 212, VerticalAlign = "Center",
            ActiveModules = ["Title", "Artist", "Album", "Progress"],
            CardStyle = "Gradient Card", Width = 236, Scale = 1.00f, Opacity = 250,
            InnerPadding = 12, ContentGap = 10, LineSpacing = 3, TextAlignment = "Center",
            CardOpacity = 210, CornerRadius = 20, CardBorderWidth = 1, OuterGlow = true, ArtRadius = 14, ProgressHeight = 4,
            PlayerEffect = "Ripple Rings", BeatResponsive = true, BeatSensitivity = 1.10f, EffectSpeed = 1.00f, EffectStrength = 1.00f,
            EffectOnCover = true, EffectOnTitle = true, EffectOnArtist = false, EffectOnMeta = false, EffectOnProgress = false, EffectOnCard = false,
            FontTitle = "Segoe UI", WeightTitle = "SemiBold", TitleSize = 15, TitleColor = "FFFFFF",
            FontArtist = "Segoe UI", WeightArtist = "Regular", ArtistSize = 12, ArtistColor = "A8B5AD",
            FontMeta = "Segoe UI", WeightMeta = "Regular", MetaSize = 10, FontTimestamp = "Consolas", WeightTimestamp = "Regular",
            DynamicArtColor = true, AccentColor = "1DB954", CardColor = "0B0E0D", CardAccent = "1E2D24", ShowTimestamps = true
        }
    };

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private string _presetsDir = "";
    private string _sharedFontsDir = "";
    private WonderSpotifyConfig _cfg = new();

    private LayeredWidgetWindow? _window;
    private LayeredWidgetWindow? _popupWindow;
    private SpotifyMediaReader? _reader;
    private System.Windows.Forms.Timer? _uiTimer;

    private readonly PrivateFontCollection _pfc = new();
    private readonly Dictionary<string, FontFamily> _customFonts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, FontFamily> SystemFonts = BuildSystemFonts();
    private readonly Dictionary<(string Family, string Weight), (FontFamily Fam, FontStyle Style, float ExtraStroke)> _weightedFontCache = new();
    private readonly Dictionary<(string Text, string Family, int HalfPx, string Weight, int W, int H, StringAlignment Align), GraphicsPath> _textPathCache = new();
    private Bitmap? _backdropCache;
    private int _backdropCacheKey;
    private Bitmap? _artCacheBmp;
    private string _artCacheKey = "";
    private ImageAttributes? _artAlphaAttr;
    private readonly ColorMatrix _artAlphaMatrix = new();
    private readonly PointF[] _artDestPts = new PointF[3];

    private static Dictionary<string, FontFamily> BuildSystemFonts()
    {
        var map = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in FontFamily.Families)
            map.TryAdd(f.Name, f);
        return map;
    }

    private void ClearRenderCaches()
    {
        _backdropCache?.Dispose(); _backdropCache = null; _backdropCacheKey = 0;
        _artCacheBmp?.Dispose(); _artCacheBmp = null; _artCacheKey = "";
        _artAlphaAttr?.Dispose(); _artAlphaAttr = null;
        foreach (var p in _textPathCache.Values) p.Dispose();
        _textPathCache.Clear();
    }

    private readonly object _snapLock = new();
    private MediaSnapshot _snap = new();
    private string _artTrackKey = "";
    private ulong _artThumbHash;
    private Bitmap? _artBmp;
    private Color _dynamicAccent = Color.FromArgb(29, 185, 84);
    private float _vinylAngle;
    private float _animPhase;
    private float _effectPhase; // [0..1) cyclic clock for Ghost Echo / Ripple / Breath / Glow
    private long _lastAnimTs;
    private long _lastUiSyncTick;

    // Independent Toast Popup animation state
    private long _popupStartTick;
    private long _popupEndTick;
    private int _popupW = 330, _popupH = 82, _popupTargetX, _popupTargetY;

    // Beat-responsive audio analysis (only active when PlayerEffect != None && BeatResponsive)
    private AudioBeatDetector? _beatDetector;
    private int _lastSeenBeatCount;
    private float _beatBass;
    private float _beatPulse;
    private float _smoothBreath;
    private float _breathVel;
    private readonly List<(float Age, float Strength)> _beatWaves = new();
    private Action<float, float, bool, float>? _beatMeterUiCallback;

    private int _calcW = 376, _calcH = 112;
    private double _anchorX, _anchorY;
    private bool _anchorInit;
    private float _visProgress = 1f;
    private long _lastActivePlaybackTick;
    private string _lastStaticRenderKey = "";
    private long _lastOcclusionCheckTick;
    private bool _isOccluded;
    private WonderPixelInput? _posXInput, _posYInput;
    private Action<MediaSnapshot>? _nowPlayingUiCallback;
    private readonly EqualizerController _eq = new();

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_spotify.json");
        _presetsDir = Path.Combine(host.ConfigDirectory, "SpotifyPresets");
        _sharedFontsDir = Path.Combine(host.ConfigDirectory, "Fonts");
        Directory.CreateDirectory(_presetsDir);
        LoadSharedFonts();
        LoadConfig();
        _eq.Initialize(host);
        _eq.LayoutOrVisualChanged += () => ApplyLive(save: false);
    }

    private void LoadSharedFonts()
    {
        _customFonts.Clear();
        _weightedFontCache.Clear();
        if (!Directory.Exists(_sharedFontsDir)) return;
        foreach (var f in Directory.GetFiles(_sharedFontsDir, "*.ttf").Concat(Directory.GetFiles(_sharedFontsDir, "*.otf")))
        {
            try { _pfc.AddFontFile(f); } catch { }
        }
        foreach (var fam in _pfc.Families)
            _customFonts[fam.Name] = fam;
    }

    private string[] GetAvailableFonts()
    {
        var list = new List<string>();
        string[] featured = ["Segoe UI Semibold", "Segoe UI", "Segoe UI Light", "Outfit", "Inter", "Plus Jakarta Sans", "Poppins", "Space Grotesk", "Montserrat", "Quicksand", "JetBrains Mono", "Consolas", "Georgia", "Arial"];
        foreach (var f in featured)
        {
            if (_customFonts.ContainsKey(f) || SystemFonts.ContainsKey(f))
                if (!list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);
        }
        foreach (var f in _customFonts.Keys.OrderBy(x => x))
            if (!list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);
        foreach (var name in SystemFonts.Keys.OrderBy(x => x))
            if (!list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
        return [.. list];
    }

    private (FontFamily Family, FontStyle Style, float ExtraStroke) ResolveWeightedFont(string family, string weight)
    {
        var cacheKey = (family ?? "", weight ?? "");
        if (_weightedFontCache.TryGetValue(cacheKey, out var cached))
            return cached;

        string baseName = (family ?? "")
            .Replace(" Semibold", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Light", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Black", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Semilight", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "Segoe UI";

        FontFamily? TryFind(string name)
        {
            if (_customFonts.TryGetValue(name, out var cf)) return cf;
            return SystemFonts.TryGetValue(name, out var sys) ? sys : null;
        }

        // Try native weight family first (e.g. Segoe UI Light / Segoe UI Semibold / Segoe UI Black)
        string[] candidates = weight switch
        {
            "Light"     => [$"{baseName} Light", $"{baseName} Semilight", baseName],
            "Medium"    => [$"{baseName} Medium", $"{baseName} Semibold", baseName],
            "SemiBold"  => [$"{baseName} Semibold", $"{baseName} SemiBold", baseName],
            "Bold"      => [baseName],
            "ExtraBold" => [$"{baseName} ExtraBold", $"{baseName} Black", baseName],
            "Black"     => [$"{baseName} Black", $"{baseName} Heavy", baseName],
            _           => [baseName]
        };

        FontFamily? resolved = null;
        bool matchedNativeWeight = false;
        for (int i = 0; i < candidates.Length; i++)
        {
            resolved = TryFind(candidates[i]);
            if (resolved != null)
            {
                matchedNativeWeight = i < candidates.Length - 1;
                break;
            }
        }
        resolved ??= TryFind(family ?? "") ?? FontFamily.GenericSansSerif;

        FontStyle style = FontStyle.Regular;
        float stroke = 0f;

        switch (weight)
        {
            case "Light":
                style = FontStyle.Regular;
                stroke = 0f;
                break;
            case "Medium":
                style = FontStyle.Regular;
                stroke = matchedNativeWeight ? 0f : 0.35f;
                break;
            case "SemiBold":
                style = FontStyle.Regular;
                stroke = matchedNativeWeight ? 0f : 0.65f;
                break;
            case "Bold":
                style = resolved.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
                stroke = style == FontStyle.Bold ? 0f : 0.95f;
                break;
            case "ExtraBold":
                style = resolved.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
                stroke = matchedNativeWeight ? 0f : 0.65f;
                break;
            case "Black":
                style = resolved.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
                stroke = matchedNativeWeight ? 0f : 1.25f;
                break;
            default:
                style = FontStyle.Regular;
                stroke = 0f;
                break;
        }

        if (!resolved.IsStyleAvailable(style))
            style = resolved.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold;

        var res = (resolved, style, stroke);
        if (_weightedFontCache.Count > 64) _weightedFontCache.Clear();
        _weightedFontCache[cacheKey] = res;
        return res;
    }

    private Font MakeFont(string family, float pixelSize, string weight)
    {
        try
        {
            var (fam, st, _) = ResolveWeightedFont(family, weight);
            return new Font(fam, MathF.Max(8f, pixelSize), st, GraphicsUnit.Pixel);
        }
        catch
        {
            return new Font("Segoe UI", MathF.Max(8f, pixelSize), FontStyle.Regular, GraphicsUnit.Pixel);
        }
    }

    public void Start()
    {
        if (IsRunning) return;

        ComputeCanvasSize();
        if (_cfg.HasSavedAnchor)
        {
            _anchorX = _cfg.AnchorX;
            _anchorY = _cfg.AnchorY;
            _anchorInit = true;
            ApplyAnchorToPos();
        }
        else if (!_cfg.HasSavedPosition)
        {
            ApplyPresetPlacement(_cfg.PresetPlacement);
            CaptureAnchorFromPos();
        }
        else
        {
            CaptureAnchorFromPos();
        }

        CreateWidgetWindow();

        _reader = new SpotifyMediaReader();
        _reader.SetSourceMode(_cfg.SourceMode);
        _reader.SnapshotUpdated += OnSnapshotFromWorker;
        _reader.Start();

        _lastAnimTs = Stopwatch.GetTimestamp();
        _lastActivePlaybackTick = 0;
        _lastStaticRenderKey = "";
        _uiTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _uiTimer.Tick += OnUiTick;
        _uiTimer.Start();
        _eq.EnsureCaptureRunning(false);
        SyncBeatDetector(activePlayback: false);
    }

    private void SyncBeatDetector(bool activePlayback = true)
    {
        bool needBeat = IsRunning && activePlayback && _cfg.PlayerEffect != "None" && _cfg.BeatResponsive;
        var sharedCap = _eq.ActiveCapture;
        if (needBeat)
        {
            if (_beatDetector == null)
            {
                _beatDetector = new AudioBeatDetector { Sensitivity = _cfg.BeatSensitivity };
                _lastSeenBeatCount = 0;
                _beatWaves.Clear();
            }
            else
            {
                _beatDetector.Sensitivity = _cfg.BeatSensitivity;
            }

            if (sharedCap != null)
            {
                if (!_beatDetector.IsRunning || !_beatDetector.IsExternalMode)
                    _beatDetector.StartExternal();
                if (sharedCap.OnMonoSamples == null)
                {
                    var det = _beatDetector;
                    sharedCap.OnMonoSamples = det.FeedMonoSamples;
                    sharedCap.OnSilenceTick = det.OnExternalSilenceTick;
                }
            }
            else if (!_beatDetector.IsRunning || _beatDetector.IsExternalMode)
            {
                _beatDetector.Start();
            }
        }
        else
        {
            if (sharedCap != null)
            {
                sharedCap.OnMonoSamples = null;
                sharedCap.OnSilenceTick = null;
            }
            if (_beatDetector != null)
            {
                _beatDetector.Stop();
                _beatDetector.Dispose();
                _beatDetector = null;
                _beatBass = 0f;
                _beatPulse = 0f;
                _beatWaves.Clear();
            }
        }
    }

    public void Stop()
    {
        _uiTimer?.Stop();
        _uiTimer?.Dispose();
        _uiTimer = null;

        if (_beatDetector != null)
        {
            _beatDetector.Stop();
            _beatDetector.Dispose();
            _beatDetector = null;
        }
        _beatWaves.Clear();

        if (_reader != null)
        {
            _reader.SnapshotUpdated -= OnSnapshotFromWorker;
            _reader.Stop();
            _reader.Dispose();
            _reader = null;
        }

        ClosePopupWindow();
        DisposeWidgetWindow();
        _eq.Stop();
        ClearRenderCaches();
        _artBmp?.Dispose();
        _artBmp = null;
        _artTrackKey = "";
        _artThumbHash = 0;
    }

    public void AutoCenter()
    {
        CenterX(save: false);
        CenterY(save: true);
        _eq.AutoCenter();
    }

    public void CenterX(bool save = true)
    {
        ComputeCanvasSize();
        var b = GetScreenBounds();
        _cfg.PosX = b.X + (b.Width - _calcW) / 2;
        _cfg.HasSavedPosition = true;
        CaptureAnchorFromPos();
        if (_posXInput != null && !_posXInput.IsDisposed) _posXInput.Value = _cfg.PosX;
        ApplyLive(save, keepAnchor: false);
    }

    public void CenterY(bool save = true)
    {
        ComputeCanvasSize();
        var b = GetScreenBounds();
        _cfg.PosY = b.Y + (b.Height - _calcH) / 2;
        _cfg.HasSavedPosition = true;
        CaptureAnchorFromPos();
        if (_posYInput != null && !_posYInput.IsDisposed) _posYInput.Value = _cfg.PosY;
        ApplyLive(save, keepAnchor: false);
    }

    public void ResetDefaults()
    {
        _cfg = BuiltInPresets["Sleek Glass"]();
        _cfg.LockPosition = true;
        _cfg.HasSavedPosition = false;
        _cfg.HasSavedAnchor = false;
        ComputeCanvasSize();
        ApplyPresetPlacement(_cfg.PresetPlacement);
        CaptureAnchorFromPos();
        SaveConfig();
        _reader?.SetSourceMode(_cfg.SourceMode);
        ApplyLive(save: false, keepAnchor: false);
        _host?.NotifyAddonStateChanged(Id);
    }

    private Rectangle GetScreenBounds() =>
        (_window != null && !_window.IsDisposed ? Screen.FromHandle(_window.Handle) : Screen.PrimaryScreen)!.Bounds;

    private string[] GetActiveModules()
    {
        var result = new List<string>(5);
        if (_cfg.ActiveModules != null)
        {
            foreach (var item in _cfg.ActiveModules)
            {
                var match = AllModules.FirstOrDefault(x => x.Equals(item, StringComparison.OrdinalIgnoreCase));
                if (match != null && !result.Contains(match, StringComparer.OrdinalIgnoreCase))
                    result.Add(match);
            }
        }
        return [.. result];
    }

    private bool HasModule(string name) =>
        _cfg.ActiveModules != null && _cfg.ActiveModules.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));

    private bool IsEqualizerOutline => HasModule("Equalizer") && _cfg.ArtPosition != "None" && _eq.Config.Style.Equals("Pulse Outline", StringComparison.OrdinalIgnoreCase);
    private bool IsEqualizerInline => HasModule("Equalizer") && !IsEqualizerOutline;

    private float GetElementHeight(string item, bool hasAlbumText) => item switch
    {
        "Badge"     => Math.Clamp(_cfg.MetaSize, 8, 18) + 6f,
        "Title"     => Math.Clamp(_cfg.TitleSize, 11, 32) + 6f,
        "Artist"    => Math.Clamp(_cfg.ArtistSize, 9, 24) + 5f,
        "Album"     => hasAlbumText ? Math.Clamp(_cfg.MetaSize, 8, 18) + 5f : 0f,
        "Progress"  => Math.Clamp(_cfg.ProgressHeight, 2, 8) + 6f + (_cfg.ShowTimestamps ? 14f : 0f),
        "Equalizer" => IsEqualizerInline ? Math.Clamp(_eq.Config.Height, 22, 160) : 0f,
        _           => 0f
    };

    private int GetGapBetween(string above, string below)
    {
        if (_cfg.ModuleGaps != null && _cfg.ModuleGaps.TryGetValue($"{above}->{below}", out int custom))
            return Math.Clamp(custom, -4, 32);
        return Math.Clamp(_cfg.LineSpacing, 0, 14);
    }

    private float MeasureStackHeight(bool includeAlbum = true)
    {
        float total = 0f;
        string? prev = null;
        foreach (var item in GetActiveModules())
        {
            float ih = GetElementHeight(item, includeAlbum);
            if (ih <= 0f) continue;
            if (prev != null) total += GetGapBetween(prev, item);
            total += ih;
            prev = item;
        }
        return prev != null ? MathF.Max(0f, total) : 0f;
    }

    private float GetOuterBleedMargin()
    {
        float bleed = 6f;
        if (_cfg.CardStyle == "Soft Glow") bleed = MathF.Max(bleed, 38f);
        else if (_cfg.CardStyle != "None" && _cfg.OuterGlow) bleed = MathF.Max(bleed, 14f);

        if (_cfg.PlayerEffect is "Ghost Echo" or "Ripple Rings")
            bleed = MathF.Max(bleed, 30f);
        else if (_cfg.PlayerEffect is "Smooth Breath" or "Beat Glow")
            bleed = MathF.Max(bleed, 18f);

        if (IsEqualizerOutline && _cfg.ArtPosition != "None")
            bleed = MathF.Max(bleed, Math.Clamp(_eq.Config.Height * 0.45f, 20f, 48f));

        return bleed;
    }

    private void ComputeCanvasSize()
    {
        float s = Math.Clamp(_cfg.Scale, 0.65f, 1.85f);
        int baseW = Math.Clamp(_cfg.Width, 180, 760);
        int pad = Math.Clamp(_cfg.InnerPadding, 4, 28);
        int gap = Math.Clamp(_cfg.ContentGap, 4, 28);
        int artSz = Math.Clamp(_cfg.ArtSize, 44, 240);
        float stackH = MeasureStackHeight(includeAlbum: HasModule("Album"));

        bool hasArt = _cfg.ArtPosition != "None";
        bool verticalArt = _cfg.ArtPosition is "Top" or "Bottom";
        float baseH;
        if (!hasArt)
        {
            baseH = pad * 2f + MathF.Max(24f, stackH);
        }
        else if (verticalArt)
        {
            float clampedArt = MathF.Min(artSz, MathF.Max(44f, baseW - pad * 2f));
            baseH = pad * 2f + clampedArt + (stackH > 0f ? gap + stackH : 0f);
        }
        else
        {
            baseH = pad * 2f + MathF.Max(artSz, stackH);
        }

        float bleed = GetOuterBleedMargin();
        _calcW = (int)Math.Round((baseW + bleed * 2f) * s);
        _calcH = (int)Math.Round((baseH + bleed * 2f) * s);
    }

    private void ApplyPresetPlacement(string placement)
    {
        var b = GetScreenBounds();
        const int mx = 42, mt = 48, mb = 88;
        switch (placement)
        {
            case "TopLeft":
                _cfg.PosX = b.X + mx;
                _cfg.PosY = b.Y + mt;
                break;
            case "TopRight":
                _cfg.PosX = b.Right - _calcW - mx;
                _cfg.PosY = b.Y + mt;
                break;
            case "BottomRight":
                _cfg.PosX = b.Right - _calcW - mx;
                _cfg.PosY = b.Bottom - _calcH - mb;
                break;
            case "BottomCenter":
                _cfg.PosX = b.X + (b.Width - _calcW) / 2;
                _cfg.PosY = b.Bottom - _calcH - mb;
                break;
            case "Center":
                _cfg.PosX = b.X + (b.Width - _calcW) / 2;
                _cfg.PosY = b.Y + (b.Height - _calcH) / 2;
                break;
            default:
                _cfg.PosX = b.X + mx;
                _cfg.PosY = b.Bottom - _calcH - mb;
                break;
        }
    }

    private void CaptureAnchorFromPos()
    {
        _anchorX = _cfg.PosX + _calcW * 0.5;
        _anchorY = _cfg.PosY + _calcH * 0.5;
        _anchorInit = true;
        _cfg.AnchorX = _anchorX;
        _cfg.AnchorY = _anchorY;
        _cfg.HasSavedAnchor = true;
    }

    private void ApplyAnchorToPos()
    {
        if (!_anchorInit) { CaptureAnchorFromPos(); return; }
        _cfg.PosX = (int)Math.Round(_anchorX - _calcW * 0.5);
        _cfg.PosY = (int)Math.Round(_anchorY - _calcH * 0.5);
        if (_posXInput != null && !_posXInput.IsDisposed) _posXInput.Value = _cfg.PosX;
        if (_posYInput != null && !_posYInput.IsDisposed) _posYInput.Value = _cfg.PosY;
    }

    private void CreateWidgetWindow()
    {
        DisposeWidgetWindow();
        _window = new LayeredWidgetWindow("Wonder Widgets - Music", _cfg.PosX, _cfg.PosY, _calcW, _calcH)
        {
            LockPosition = _cfg.LockPosition,
            LayerMode = _cfg.LayerMode,
            MasterOpacity = (byte)Math.Clamp(_cfg.Opacity, 30, 255)
        };
        _window.RenderFrame += OnRender;
        _window.DisplaySettingsChanged += () =>
        {
            if (_window == null || _window.IsDisposed) return;
            _window.ApplyLayerMode(_cfg.PosX, _cfg.PosY, _calcW, _calcH);
        };
        _window.PositionChanged += (x, y) =>
        {
            _cfg.PosX = x;
            _cfg.PosY = y;
            _cfg.HasSavedPosition = true;
            CaptureAnchorFromPos();
            SaveConfig();
            if (_posXInput != null && !_posXInput.IsDisposed) _posXInput.Value = x;
            if (_posYInput != null && !_posYInput.IsDisposed) _posYInput.Value = y;
        };
        _window.Show();
    }

    private void DisposeWidgetWindow()
    {
        if (_window != null)
        {
            _window.Close();
            _window.Dispose();
            _window = null;
        }
    }

    // --- Independent Song Change Toast Popup ---
    private void TriggerSongPopup()
    {
        float ps = Math.Clamp(_cfg.PopupScale, 0.75f, 1.40f);
        (int bw, int bh) = _cfg.PopupStyle switch
        {
            "Compact Pill"   => (300, 60),
            "Minimal Banner" => (380, 68),
            _                => (336, 82)
        };
        _popupW = (int)Math.Round((bw + 16) * ps);
        _popupH = (int)Math.Round((bh + 16) * ps);

        var scr = Screen.PrimaryScreen!.WorkingArea;
        int m = Math.Clamp(_cfg.PopupMargin, 0, 200);
        (_popupTargetX, _popupTargetY) = _cfg.PopupPosition switch
        {
            "Top Left"      => (scr.Left + m, scr.Top + m),
            "Top Center"    => (scr.Left + (scr.Width - _popupW) / 2, scr.Top + m),
            "Bottom Left"   => (scr.Left + m, scr.Bottom - _popupH - m),
            "Bottom Center" => (scr.Left + (scr.Width - _popupW) / 2, scr.Bottom - _popupH - m),
            "Bottom Right"  => (scr.Right - _popupW - m, scr.Bottom - _popupH - m),
            _               => (scr.Right - _popupW - m, scr.Top + m)
        };

        long now = Environment.TickCount64;
        _popupStartTick = now;
        _popupEndTick = now + (long)(Math.Clamp(_cfg.PopupDurationSec, 2f, 8f) * 1000f);

        if (_popupWindow == null || _popupWindow.IsDisposed)
        {
            _popupWindow = new LayeredWidgetWindow("Wonder Widgets - Track Toast", _popupTargetX, _popupTargetY, _popupW, _popupH)
            {
                LockPosition = true,
                LayerMode = "Always on Top",
                MasterOpacity = 1
            };
            _popupWindow.RenderFrame += OnRenderPopup;
            _popupWindow.Show();
        }
        UpdatePopupAnimation(now);
    }

    private void UpdatePopupAnimation(long now)
    {
        if (_popupWindow == null || _popupWindow.IsDisposed) return;

        if (now >= _popupEndTick)
        {
            ClosePopupWindow();
            return;
        }

        const float fadeInMs = 240f;
        const float fadeOutMs = 360f;
        float elapsed = now - _popupStartTick;
        float remaining = _popupEndTick - now;

        float t = 1f;
        if (elapsed < fadeInMs) t = Math.Clamp(elapsed / fadeInMs, 0f, 1f);
        else if (remaining < fadeOutMs) t = Math.Clamp(remaining / fadeOutMs, 0f, 1f);

        float eased = 1f - MathF.Pow(1f - t, 3f);
        bool isTop = _cfg.PopupPosition.StartsWith("Top");
        int slideY = (int)MathF.Round((1f - eased) * (isTop ? -18f : 18f));

        _popupWindow.MasterOpacity = (byte)Math.Clamp((int)(Math.Clamp(_cfg.PopupOpacity, 100, 255) * eased), 1, 255);
        _popupWindow.UpdateBoundsAndRedraw(_popupTargetX, _popupTargetY + slideY, _popupW, _popupH);
    }

    private void ClosePopupWindow()
    {
        if (_popupWindow != null)
        {
            _popupWindow.Close();
            _popupWindow.Dispose();
            _popupWindow = null;
        }
        _popupEndTick = 0;
    }

    private void OnRenderPopup(Graphics g, int w, int h)
    {
        MediaSnapshot snap;
        lock (_snapLock) { snap = _snap; }

        float ps = Math.Clamp(_cfg.PopupScale, 0.75f, 1.40f);
        g.ScaleTransform(ps, ps);
        float lw = w / ps;
        float lh = h / ps;

        Color accent = _cfg.PopupDynamicColor && _artBmp != null ? _dynamicAccent : WonderTheme.FromHex(_cfg.PopupAccentColor);
        Color bgCol = WonderTheme.FromHex(_cfg.PopupBgColor, 232);
        var card = new RectangleF(8, 8, lw - 16, lh - 16);
        float rad = _cfg.PopupStyle == "Compact Pill" ? card.Height * 0.5f : (_cfg.PopupStyle == "Minimal Banner" ? 12f : 16f);

        for (int l = 4; l >= 1; l--)
        {
            float sp = l * 1.8f;
            int ga = Math.Clamp((int)(28 * (1f - l / 5f)), 1, 28);
            using var gp = WonderTheme.RoundRect(new RectangleF(card.X - sp, card.Y - sp, card.Width + sp * 2, card.Height + sp * 2), rad + sp);
            using var gbr = new SolidBrush(Color.FromArgb(ga, accent));
            g.FillPath(gbr, gp);
        }

        using var bgPath = WonderTheme.RoundRect(card, rad);
        using var bgBr = new SolidBrush(bgCol);
        g.FillPath(bgBr, bgPath);
        using var sheen = new LinearGradientBrush(card, Color.FromArgb(38, accent), Color.FromArgb(0, accent), 20f);
        g.FillPath(sheen, bgPath);
        using var rim = new Pen(Color.FromArgb(115, accent), 1.2f);
        g.DrawPath(rim, bgPath);

        string title = snap.HasSession ? snap.Title : "Track Preview";
        string artist = snap.HasSession
            ? (string.IsNullOrWhiteSpace(snap.Artist) ? snap.SourceApp : snap.Artist)
            : "Your song-change popup looks like this";
        string src = snap.HasSession ? snap.SourceApp : "Music";

        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        float pad = _cfg.PopupStyle == "Compact Pill" ? 7f : 10f;
        float tx = card.X + pad;

        if (_cfg.PopupShowArt)
        {
            float artSz = card.Height - pad * 2f;
            float artRad = _cfg.PopupStyle == "Compact Pill" ? artSz * 0.5f : 9f;
            DrawAlbumArt(g, new RectangleF(card.X + pad, card.Y + pad, artSz, artSz), artRad, accent, 1f);
            tx = card.X + pad + artSz + 12f;
        }
        else if (_cfg.PopupStyle == "Minimal Banner")
        {
            using var barBr = new SolidBrush(accent);
            g.FillRectangle(barBr, card.X + 10f, card.Y + 12f, 3.5f, card.Height - 24f);
            tx = card.X + 22f;
        }

        float tw = MathF.Max(60f, card.Right - pad - tx);
        if (_cfg.PopupStyle == "Sleek Toast")
        {
            using var fTag = new Font("Segoe UI Semibold", 9.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brTag = new SolidBrush(accent);
            g.DrawString($"♫  {src.ToUpperInvariant()}", fTag, brTag, new RectangleF(tx, card.Y + 10f, tw, 13f), fmt);

            using var fT = new Font("Segoe UI Semibold", 14.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brT = new SolidBrush(Color.White);
            g.DrawString(title, fT, brT, new RectangleF(tx, card.Y + 25f, tw, 20f), fmt);

            using var fA = new Font("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brA = new SolidBrush(Color.FromArgb(190, 226, 232, 240));
            g.DrawString(artist, fA, brA, new RectangleF(tx, card.Y + 46f, tw, 17f), fmt);
        }
        else
        {
            using var fT = new Font("Segoe UI Semibold", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brT = new SolidBrush(Color.White);
            g.DrawString(title, fT, brT, new RectangleF(tx, card.Y + pad + 4f, tw, 19f), fmt);

            using var fA = new Font("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brA = new SolidBrush(Color.FromArgb(185, 226, 232, 240));
            g.DrawString($"{artist}  •  {src}", fA, brA, new RectangleF(tx, card.Y + pad + 24f, tw, 16f), fmt);
        }

        if (_cfg.PopupStyle != "Compact Pill" && _popupEndTick > _popupStartTick)
        {
            float leftFrac = Math.Clamp((_popupEndTick - Environment.TickCount64) / (float)(_popupEndTick - _popupStartTick), 0f, 1f);
            using var lineBr = new SolidBrush(Color.FromArgb(175, accent));
            g.FillRectangle(lineBr, card.X + 12f, card.Bottom - 3f, (card.Width - 24f) * leftFrac, 2.2f);
        }

        g.ResetTransform();
    }

    private void ApplyLive(bool save = false, bool keepAnchor = true)
    {
        ComputeCanvasSize();
        if (keepAnchor) ApplyAnchorToPos();
        else CaptureAnchorFromPos();

        if (save) SaveConfig();
        if (!IsRunning || _window == null) return;
        bool playingNow;
        bool hasSessionNow;
        lock (_snapLock) { playingNow = _snap.IsPlaying; hasSessionNow = _snap.HasSession; }
        bool shouldHideNow = ((!hasSessionNow && _cfg.HideWhenIdle) || (hasSessionNow && !playingNow && _cfg.HideWhenPaused)) && _cfg.LockPosition;
        bool eqShouldRun = !_isOccluded && !shouldHideNow && HasModule("Equalizer");
        _eq.EnsureCaptureRunning(eqShouldRun);
        SyncBeatDetector(!_isOccluded && !shouldHideNow && (playingNow || (Environment.TickCount64 - _lastActivePlaybackTick) < 3500 || (eqShouldRun && (_eq.ActiveCapture?.HasActiveAudio ?? false))));

        if (_window.LayerMode != _cfg.LayerMode)
        {
            CreateWidgetWindow();
            return;
        }

        _window.LockPosition = _cfg.LockPosition;
        float easedVis = _visProgress * _visProgress * (3f - 2f * _visProgress);
        _window.MasterOpacity = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(_cfg.Opacity, 30, 255) * easedVis), 0, 255);
        _lastStaticRenderKey = "";
        _window.UpdateBoundsAndRedraw(_cfg.PosX, _cfg.PosY, _calcW, _calcH);
    }

    private void OnSnapshotFromWorker(MediaSnapshot snap)
    {
        lock (_snapLock) { _snap = snap; }
        _nowPlayingUiCallback?.Invoke(snap);
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        if (_window == null || _window.IsDisposed) return;

        MediaSnapshot snap;
        lock (_snapLock) { snap = _snap; }

        bool trackChanged = !snap.TrackKey.Equals(_artTrackKey, StringComparison.Ordinal);
        bool thumbChanged = snap.ThumbnailHash != _artThumbHash;
        if (trackChanged || thumbChanged)
        {
            bool hadPreviousTrack = !string.IsNullOrEmpty(_artTrackKey);
            _artTrackKey = snap.TrackKey;
            _artThumbHash = snap.ThumbnailHash;
            _artBmp?.Dispose();
            _artBmp = null;
            _artCacheBmp?.Dispose();
            _artCacheBmp = null;
            _artCacheKey = "";
            _dynamicAccent = WonderTheme.FromHex(_cfg.AccentColor);

            if (snap.ThumbnailBytes is { Length: > 64 })
            {
                try
                {
                    using var ms = new MemoryStream(snap.ThumbnailBytes);
                    using var raw = new Bitmap(ms);
                    const int maxArtDim = 256;
                    if (raw.Width > maxArtDim || raw.Height > maxArtDim)
                    {
                        float scale = MathF.Min(maxArtDim / (float)raw.Width, maxArtDim / (float)raw.Height);
                        int nw = Math.Max(16, (int)MathF.Round(raw.Width * scale));
                        int nh = Math.Max(16, (int)MathF.Round(raw.Height * scale));
                        _artBmp = new Bitmap(nw, nh, PixelFormat.Format32bppPArgb);
                        using var ag = Graphics.FromImage(_artBmp);
                        ag.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        ag.DrawImage(raw, 0, 0, nw, nh);
                    }
                    else
                    {
                        _artBmp = new Bitmap(raw);
                    }
                    _dynamicAccent = SpotifyMediaReader.ExtractVibrantAccent(_artBmp, WonderTheme.FromHex(_cfg.AccentColor));
                }
                catch
                {
                    _artBmp?.Dispose();
                    _artBmp = null;
                }
            }

            if (trackChanged && hadPreviousTrack && snap.HasSession && _cfg.TrackChangePopup)
                TriggerSongPopup();
        }

        long now = Environment.TickCount64;
        long nowTs = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((nowTs - _lastAnimTs) / (double)Stopwatch.Frequency), 0.002f, 0.050f);
        _lastAnimTs = nowTs;

        bool popupActive = _popupWindow != null && !_popupWindow.IsDisposed;
        if (popupActive) UpdatePopupAnimation(now);

        if (snap.HasSession && snap.IsPlaying)
            _lastActivePlaybackTick = now;

        // Desktop occlusion sleep: when behind a maximized/covering app on Desktop Wallpaper layer,
        // stop WASAPI FFT capture & beat detector and sleep at 0% CPU / 0% GPU while keeping Track Change Popups active!
        bool settingsOpen = _beatMeterUiCallback != null || _nowPlayingUiCallback != null;
        if (_cfg.LayerMode == "Desktop Wallpaper" && !settingsOpen)
        {
            if (now - _lastOcclusionCheckTick >= 600)
            {
                _lastOcclusionCheckTick = now;
                bool nowOccluded = Win32.IsDesktopOccludedByForeground(new Rectangle(_cfg.PosX, _cfg.PosY, _calcW, _calcH), _window.Handle);
                if (nowOccluded && !_isOccluded)
                {
                    _eq.EnsureCaptureRunning(false);
                    SyncBeatDetector(false);
                    _lastStaticRenderKey = "";
                }
                _isOccluded = nowOccluded;
            }
            if (_isOccluded && !popupActive)
            {
                if (_uiTimer != null && _uiTimer.Interval != 600) _uiTimer.Interval = 600;
                return;
            }
        }
        else
        {
            _isOccluded = false;
        }

        bool shouldHide = ((!snap.HasSession && _cfg.HideWhenIdle) || (snap.HasSession && !snap.IsPlaying && _cfg.HideWhenPaused)) && _cfg.LockPosition;
        float targetVis = shouldHide ? 0f : 1f;
        if (_visProgress < targetVis)
            _visProgress = MathF.Min(targetVis, _visProgress + dt / 0.40f);
        else if (_visProgress > targetVis)
            _visProgress = MathF.Max(targetVis, _visProgress - dt / 0.45f);
        float easedVis = _visProgress * _visProgress * (3f - 2f * _visProgress);
        bool visTransitioning = _visProgress > 0f && _visProgress < 1f;
        byte targetOpacity = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(_cfg.Opacity, 30, 255) * easedVis), 0, 255);

        if (_visProgress <= 0f)
        {
            _eq.EnsureCaptureRunning(false);
            SyncBeatDetector(false);
            if (_window.MasterOpacity != 0)
            {
                _window.MasterOpacity = 0;
                _window.UpdateBoundsAndRedraw(_cfg.PosX, _cfg.PosY, _calcW, _calcH);
                ClearRenderCaches();
                _lastStaticRenderKey = "";
            }
            if (_uiTimer != null && _uiTimer.Interval != 900)
                _uiTimer.Interval = 900;
            return;
        }

        // Never gate the Equalizer on SMTC snap.IsPlaying: apps like Spotify frequently report Paused in SMTC
        // while playing, and users often play YouTube/Brave/Discord/games while the widget is visible.
        // WasapiLoopbackCapture already sleeps at 40ms / ~0% CPU during digital silence.
        bool eqInLayout = HasModule("Equalizer");
        bool eqCaptureAllowed = !_isOccluded && eqInLayout;
        _eq.EnsureCaptureRunning(eqCaptureAllowed);

        bool eqLiveAudio = eqCaptureAllowed && (_eq.ActiveCapture?.HasActiveAudio ?? false);
        bool beatCaptureAllowed = !_isOccluded && (snap.IsPlaying || (now - _lastActivePlaybackTick) < 3500 || eqLiveAudio);
        SyncBeatDetector(beatCaptureAllowed);

        bool audioLive = (_beatDetector != null && _beatDetector.HasActiveAudio) || eqLiveAudio;
        bool playing = (snap.HasSession && snap.IsPlaying) || (snap.HasSession && _cfg.BeatResponsive && audioLive);
        bool spinning = _cfg.ArtPosition != "None" && _cfg.ArtShape == "Vinyl Disc" && _cfg.SpinVinyl && playing;
        bool hasActiveWaves = _beatWaves.Count > 0 || _smoothBreath > 0.005f;
        bool hasEffect = _cfg.PlayerEffect != "None" && (playing || hasActiveWaves || (_cfg.BeatResponsive && audioLive));
        bool animatingBars = HasModule("Badge") && playing;

        _window.MasterOpacity = targetOpacity;
        bool eqActive = eqCaptureAllowed && _eq.StepAudio();

        bool meterActive = _beatMeterUiCallback != null && audioLive;
        if (_uiTimer != null)
        {
            int fastInterval = eqActive
                ? (_eq.Config.TargetFps <= 30 ? 33 : 20)
                : (visTransitioning || popupActive ? 20 : 25);
            int wantInterval = (visTransitioning || eqActive || spinning || hasEffect || popupActive || meterActive)
                ? fastInterval
                : (animatingBars || playing ? 180 : 500);
            if (_uiTimer.Interval != wantInterval)
                _uiTimer.Interval = wantInterval;
        }

        if (spinning) _vinylAngle = (_vinylAngle + dt * 42f) % 360f;
        float dtClamped = Math.Clamp(dt, 0.005f, 0.045f); // clamp dt so spring physics never jump!

        if (playing || hasEffect)
        {
            _animPhase = (_animPhase + dtClamped * 6.5f) % (MathF.PI * 2f);
            float spd = Math.Clamp(_cfg.EffectSpeed, 0.5f, 2.5f);
            _effectPhase = (_effectPhase + dtClamped * 0.52f * spd) % 1f;

            if (hasEffect && _cfg.BeatResponsive)
            {
                if (_beatDetector != null && _beatDetector.HasActiveAudio)
                {
                    _beatBass = _beatDetector.BassLevel;
                    _beatPulse = _beatDetector.BeatPulse;

                    int bc = _beatDetector.BeatCounter;
                    if (bc != _lastSeenBeatCount)
                    {
                        _lastSeenBeatCount = bc;
                        float str = Math.Clamp(_beatDetector.LastBeatStrength, 0.55f, 1.0f);
                        if (_beatWaves.Count >= 4) _beatWaves.RemoveAt(0);
                        _beatWaves.Add((0f, str));
                        // Kick the critically-damped breath spring cleanly on each beat!
                        _breathVel = MathF.Max(_breathVel, 6.8f * str);
                    }
                }
                else
                {
                    _beatBass *= 0.85f;
                    _beatPulse *= 0.85f;
                }

                for (int i = _beatWaves.Count - 1; i >= 0; i--)
                {
                    var wv = _beatWaves[i];
                    wv.Age += dtClamped * 1.25f;
                    if (wv.Age >= 1f) _beatWaves.RemoveAt(i);
                    else _beatWaves[i] = wv;
                }

                // 2nd-order critically damped spring toward smooth baseline (settles cleanly to 0 during silence!)
                float target = _beatBass * 0.35f;
                const float omega = 9.0f;
                float accel = omega * omega * (target - _smoothBreath) - 2f * omega * _breathVel;
                _breathVel += accel * dtClamped;
                _smoothBreath = Math.Clamp(_smoothBreath + _breathVel * dtClamped, 0f, 1.25f);
            }
            else
            {
                if (_beatWaves.Count > 0) _beatWaves.Clear();
                float targetBreath = hasEffect ? (0.5f + 0.5f * MathF.Sin(_effectPhase * MathF.PI * 2f)) : 0f;
                float omega = 10f;
                float accel = omega * omega * (targetBreath - _smoothBreath) - 2f * omega * _breathVel;
                _breathVel += accel * dtClamped;
                _smoothBreath = Math.Clamp(_smoothBreath + _breathVel * dtClamped, 0f, 1.25f);
            }
        }
        else
        {
            _beatBass *= 0.85f;
            _beatPulse *= 0.85f;
            _breathVel *= 0.80f;
            _smoothBreath *= MathF.Exp(-dtClamped * 8f);
            if (_beatWaves.Count > 0) _beatWaves.Clear();
        }

        if (_beatMeterUiCallback != null && _beatDetector != null)
        {
            bool recentBeat = (now - _beatDetector.LastBeatTick) < 150;
            float bpm = _beatDetector.LockConfidence >= 0.28f ? _beatDetector.EstimatedBpm : 0f;
            _beatMeterUiCallback.Invoke(_beatDetector.BassLevel, _beatDetector.BeatPulse, recentBeat, bpm);
        }

        if (_nowPlayingUiCallback != null && snap.HasSession && (now - _lastUiSyncTick) >= 200)
        {
            _lastUiSyncTick = now;
            _nowPlayingUiCallback.Invoke(snap);
        }

        bool needsRedraw = visTransitioning || eqActive || spinning || hasEffect || animatingBars || playing;
        if (!needsRedraw)
        {
            string staticKey = $"{snap.HasSession}|{snap.IsPlaying}|{snap.Title}|{snap.Artist}|{(int)snap.Position.TotalSeconds}|{_window.MasterOpacity}|{_cfg.PosX}|{_cfg.PosY}|{_calcW}|{_calcH}";
            if (staticKey.Equals(_lastStaticRenderKey, StringComparison.Ordinal))
                return;
            _lastStaticRenderKey = staticKey;
        }
        else
        {
            _lastStaticRenderKey = "";
        }

        _window.UpdateBoundsAndRedraw(_cfg.PosX, _cfg.PosY, _calcW, _calcH);
    }

    private static TimeSpan GetInterpolatedPosition(MediaSnapshot snap)
    {
        if (!snap.HasSession) return TimeSpan.Zero;
        var pos = snap.Position;
        if (snap.IsPlaying && snap.Duration > TimeSpan.Zero)
        {
            var elapsed = DateTime.UtcNow - snap.LastUpdatedUtc;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(10))
                pos += elapsed;
            if (pos > snap.Duration) pos = snap.Duration;
        }
        return pos < TimeSpan.Zero ? TimeSpan.Zero : pos;
    }

    private static string FormatTs(TimeSpan ts) =>
        ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes}:{ts.Seconds:D2}";

    private StringAlignment GetTextAlign() => _cfg.TextAlignment switch
    {
        "Center" => StringAlignment.Center,
        "Right"  => StringAlignment.Far,
        _        => StringAlignment.Near
    };

    private void OnRender(Graphics g, int w, int h)
    {
        MediaSnapshot snap;
        lock (_snapLock) { snap = _snap; }

        if (_visProgress <= 0.001f) return;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        float s = Math.Clamp(_cfg.Scale, 0.65f, 1.85f);
        g.ScaleTransform(s, s);
        float lw = w / s;
        float lh = h / s;

        Color accent = _cfg.DynamicArtColor && _artBmp != null ? _dynamicAccent : WonderTheme.FromHex(_cfg.AccentColor);
        Color cardAccent = _cfg.DynamicArtColor && _artBmp != null ? _dynamicAccent : WonderTheme.FromHex(_cfg.CardAccent);
        Color titleCol = WonderTheme.FromHex(_cfg.TitleColor);
        Color artistCol = WonderTheme.FromHex(_cfg.ArtistColor);

        float bleed = GetOuterBleedMargin();
        var cardRect = new RectangleF(bleed, bleed, lw - bleed * 2f, lh - bleed * 2f);
        float cardRad = MathF.Min(_cfg.CornerRadius, cardRect.Height * 0.5f);

        bool audioLive = _beatDetector != null && _beatDetector.HasActiveAudio;
        bool playing = (snap.HasSession && snap.IsPlaying) || (_cfg.BeatResponsive && audioLive);

        // If Card Smooth Breath is active, scale card + all contents atomically in one transform -> ZERO desync!
        var wholeCardState = g.Save();
        bool wholeCardBreath = playing && _cfg.PlayerEffect == "Smooth Breath" && _cfg.EffectOnCard && _cfg.CardStyle != "None";
        if (wholeCardBreath)
        {
            float strength = Math.Clamp(_cfg.EffectStrength, 0.25f, 2.0f);
            float sc = 1f + _smoothBreath * 0.028f * MathF.Min(1.5f, strength);
            float cx = cardRect.X + cardRect.Width * 0.5f;
            float cy = cardRect.Y + cardRect.Height * 0.5f;
            g.TranslateTransform(cx, cy);
            g.ScaleTransform(sc, sc);
            g.TranslateTransform(-cx, -cy);
        }

        // 1. Fully customizable (or completely removable!) Card / Backdrop with optional card effects
        RenderCardBackdrop(g, lw, lh, cardRect, cardRad, cardAccent, playing);

        if (!_cfg.LockPosition)
        {
            using var guide = new Pen(Color.FromArgb(110, WonderTheme.Brand400), 1f) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(guide, 1, 1, lw - 3, lh - 3);
        }

        string title = snap.HasSession ? snap.Title : "Nothing Playing";
        string artist = snap.HasSession
            ? (string.IsNullOrWhiteSpace(snap.Artist) ? snap.SourceApp : snap.Artist)
            : "Play music in any player to see live info";
        string album = snap.HasSession ? snap.Album : "";
        string sourceApp = snap.HasSession ? snap.SourceApp : "Music";
        var pos = GetInterpolatedPosition(snap);
        var dur = snap.Duration;
        float progress = dur.TotalSeconds > 1 ? Math.Clamp((float)(pos.TotalSeconds / dur.TotalSeconds), 0f, 1f) : 0f;

        // 2. Composable 2D Layout Engine (ArtPosition + ArtShape + Drag-Reorderable Element Stack)
        RenderComposablePlayer(g, cardRect, title, artist, album, sourceApp, pos, dur, progress, playing, accent, titleCol, artistCol);

        g.Restore(wholeCardState);
        g.ResetTransform();
    }

    private void RenderCardBackdrop(Graphics g, float lw, float lh, RectangleF cardRect, float rad, Color cardAccent, bool playing)
    {
        if (_cfg.CardStyle == "None") return;
        int op = Math.Clamp(_cfg.CardOpacity, 0, 245);
        if (op <= 0 && _cfg.CardStyle != "Outline") return;

        Color fillCol = WonderTheme.FromHex(_cfg.CardColor, op);
        float bw = Math.Clamp(_cfg.CardBorderWidth, 0, 4);

        // Per-element Card Effects (Ghost Echo, Ripple Rings, Beat Glow; Smooth Breath is applied atomically in OnRender!)
        bool cardEff = playing && _cfg.PlayerEffect != "None" && _cfg.EffectOnCard;
        var cardState = g.Save();
        if (cardEff)
        {
            float strength = Math.Clamp(_cfg.EffectStrength, 0.25f, 2.0f);
            bool useBeat = _cfg.BeatResponsive;

            if (_cfg.PlayerEffect is "Ghost Echo" or "Ripple Rings")
            {
                int count = useBeat ? _beatWaves.Count : 2;
                for (int i = 0; i < count; i++)
                {
                    float t = useBeat ? _beatWaves[i].Age : (_effectPhase + i * 0.5f) % 1f;
                    float amp = useBeat ? _beatWaves[i].Strength : 1f;
                    float eased = 1f - MathF.Pow(1f - t, 1.7f);
                    float expand = eased * 20f * MathF.Min(1.35f, strength) * (0.7f + 0.45f * amp);
                    float fade = MathF.Pow(1f - t, 1.45f);
                    int ea = Math.Clamp((int)(95 * fade * strength * amp), 0, 160);
                    if (ea < 2) continue;
                    var er = new RectangleF(cardRect.X - expand, cardRect.Y - expand * 0.7f, cardRect.Width + expand * 2f, cardRect.Height + expand * 1.4f);
                    using var ep = WonderTheme.RoundRect(er, rad + expand * 0.5f);
                    if (_cfg.PlayerEffect == "Ghost Echo")
                    {
                        using var ebr = new SolidBrush(Color.FromArgb((int)(ea * 0.35f), cardAccent));
                        g.FillPath(ebr, ep);
                    }
                    using var epen = new Pen(Color.FromArgb(ea, cardAccent), 1.5f);
                    g.DrawPath(epen, ep);
                }
            }
            else if (_cfg.PlayerEffect == "Beat Glow")
            {
                float pulse = Math.Clamp(_smoothBreath, 0f, 1.2f);
                float maxSp = (4f + pulse * 14f) * MathF.Min(1.4f, strength);
                for (int l = 5; l >= 1; l--)
                {
                    float frac = l / 5f;
                    float sp = maxSp * frac;
                    int ga = Math.Clamp((int)(34 * (0.18f + pulse * 0.85f) * (1f - frac * 0.78f) * strength), 1, 68);
                    using var gp = WonderTheme.RoundRect(new RectangleF(cardRect.X - sp, cardRect.Y - sp, cardRect.Width + sp * 2f, cardRect.Height + sp * 2f), rad + sp);
                    using var gbr = new SolidBrush(Color.FromArgb(ga, cardAccent));
                    g.FillPath(gbr, gp);
                }
            }
        }

        int bwPx = Math.Max(8, (int)MathF.Ceiling(lw));
        int bhPx = Math.Max(8, (int)MathF.Ceiling(lh));
        int cacheKey = HashCode.Combine(
            bwPx, bhPx, _cfg.CardStyle, fillCol.ToArgb(), cardAccent.ToArgb(),
            (int)MathF.Round(rad * 4f), (int)MathF.Round(bw * 4f),
            HashCode.Combine(_cfg.OuterGlow, (int)MathF.Round(cardRect.X * 2f), (int)MathF.Round(cardRect.Y * 2f), (int)MathF.Round(cardRect.Width * 2f), (int)MathF.Round(cardRect.Height * 2f)));

        if (_backdropCache == null || _backdropCacheKey != cacheKey)
        {
            _backdropCache?.Dispose();
            _backdropCache = new Bitmap(bwPx, bhPx, PixelFormat.Format32bppPArgb);
            _backdropCacheKey = cacheKey;
            using var bg = Graphics.FromImage(_backdropCache);
            bg.Clear(Color.Transparent);
            bg.SmoothingMode = SmoothingMode.AntiAlias;
            bg.PixelOffsetMode = PixelOffsetMode.Half;

            if (_cfg.CardStyle == "Soft Glow")
            {
                using var path = new GraphicsPath();
                path.AddEllipse(1, 1, MathF.Max(8f, lw - 2f), MathF.Max(8f, lh - 2f));
                using var pgb = new PathGradientBrush(path)
                {
                    CenterPoint = new PointF(lw * 0.5f, lh * 0.5f),
                    FocusScales = new PointF(0.36f, 0.30f),
                    InterpolationColors = new ColorBlend
                    {
                        Colors =
                        [
                            Color.FromArgb(0, fillCol.R, fillCol.G, fillCol.B),
                            Color.FromArgb((int)(op * 0.16f), fillCol.R, fillCol.G, fillCol.B),
                            Color.FromArgb((int)(op * 0.50f), fillCol.R, fillCol.G, fillCol.B),
                            Color.FromArgb((int)(op * 0.85f), fillCol.R, fillCol.G, fillCol.B),
                            fillCol
                        ],
                        Positions = [0f, 0.22f, 0.48f, 0.76f, 1f]
                    }
                };
                bg.FillPath(pgb, path);
            }
            else
            {
                if (_cfg.OuterGlow)
                {
                    for (int l = 5; l >= 1; l--)
                    {
                        float frac = l / 5f;
                        float sp = 8f * frac;
                        float fall = 1f - frac * 0.82f;
                        int ga = Math.Clamp((int)(34 * fall * fall), 1, 32);
                        using var gp = WonderTheme.RoundRect(new RectangleF(cardRect.X - sp, cardRect.Y - sp, cardRect.Width + sp * 2, cardRect.Height + sp * 2), rad + sp);
                        using var gbr = new SolidBrush(Color.FromArgb(ga, cardAccent));
                        bg.FillPath(gbr, gp);
                    }
                }

                using var bgPath = WonderTheme.RoundRect(cardRect, rad);

                if (_cfg.CardStyle == "Outline")
                {
                    using var pen = new Pen(Color.FromArgb(Math.Clamp(op, 60, 245), cardAccent), MathF.Max(1.2f, bw));
                    bg.DrawPath(pen, bgPath);
                }
                else if (_cfg.CardStyle == "Gradient Card")
                {
                    using var grad = new LinearGradientBrush(cardRect, fillCol, Color.FromArgb(op, cardAccent), 25f);
                    bg.FillPath(grad, bgPath);
                    if (bw > 0)
                    {
                        using var rim = new Pen(Color.FromArgb(Math.Min(140, op), cardAccent), bw);
                        bg.DrawPath(rim, bgPath);
                    }
                }
                else if (_cfg.CardStyle == "Glass Card")
                {
                    Color topGlass = Color.FromArgb(Math.Clamp((int)(op * 0.88f), 20, 235),
                        Math.Min(255, fillCol.R + 18), Math.Min(255, fillCol.G + 22), Math.Min(255, fillCol.B + 22));
                    Color botGlass = Color.FromArgb(Math.Clamp((int)(op * 0.96f), 25, 242),
                        fillCol.R, fillCol.G, fillCol.B);
                    using var glassGrad = new LinearGradientBrush(cardRect, topGlass, botGlass, 90f);
                    bg.FillPath(glassGrad, bgPath);

                    using var topSheen = new LinearGradientBrush(cardRect, Color.Transparent, Color.Transparent, 90f)
                    {
                        InterpolationColors = new ColorBlend
                        {
                            Colors =
                            [
                                Color.FromArgb(Math.Clamp(op / 8, 8, 30), 255, 255, 255),
                                Color.FromArgb(0, 255, 255, 255),
                                Color.FromArgb(0, 255, 255, 255)
                            ],
                            Positions = [0f, 0.42f, 1f]
                        }
                    };
                    bg.FillPath(topSheen, bgPath);

                    if (bw > 0)
                    {
                        using var rimGrad = new LinearGradientBrush(cardRect,
                            Color.FromArgb(Math.Clamp((int)(op * 0.34f), 24, 88), 255, 255, 255),
                            Color.FromArgb(Math.Clamp((int)(op * 0.12f), 10, 34), 255, 255, 255), 90f);
                        using var rimPen = new Pen(rimGrad, bw);
                        bg.DrawPath(rimPen, bgPath);
                    }
                }
                else
                {
                    using var bgBr = new SolidBrush(fillCol);
                    bg.FillPath(bgBr, bgPath);
                    if (bw > 0)
                    {
                        using var rim = new Pen(Color.FromArgb(Math.Min(140, op), cardAccent), bw);
                        bg.DrawPath(rim, bgPath);
                    }
                }
            }
        }

        g.DrawImageUnscaled(_backdropCache, 0, 0);
        g.Restore(cardState);
    }

    // --- Unified 2D Composable Layout & Silky Per-Element Beat-Responsive Effects ---
    private void RenderComposablePlayer(Graphics g, RectangleF r, string title, string artist, string album, string sourceApp,
        TimeSpan pos, TimeSpan dur, float progress, bool playing, Color accent, Color titleCol, Color artistCol)
    {
        float pad = Math.Clamp(_cfg.InnerPadding, 4, 28);
        float gap = Math.Clamp(_cfg.ContentGap, 4, 28);
        float ls = Math.Clamp(_cfg.LineSpacing, 0, 14);
        var inner = new RectangleF(r.X + pad, r.Y + pad, MathF.Max(40f, r.Width - pad * 2f), MathF.Max(20f, r.Height - pad * 2f));

        bool hasArt = _cfg.ArtPosition != "None";
        bool verticalArt = _cfg.ArtPosition is "Top" or "Bottom";
        float artSize = Math.Clamp(_cfg.ArtSize, 44, 240);
        if (verticalArt) artSize = MathF.Min(artSize, inner.Width);
        else if (hasArt) artSize = MathF.Min(artSize, inner.Height);

        RectangleF artRect = RectangleF.Empty;
        RectangleF contentRect = inner;

        if (hasArt)
        {
            switch (_cfg.ArtPosition)
            {
                case "Right":
                    artRect = new RectangleF(inner.Right - artSize, inner.Y + (inner.Height - artSize) * 0.5f, artSize, artSize);
                    contentRect = new RectangleF(inner.X, inner.Y, MathF.Max(40f, inner.Width - artSize - gap), inner.Height);
                    break;
                case "Top":
                    artRect = new RectangleF(inner.X + (inner.Width - artSize) * 0.5f, inner.Y, artSize, artSize);
                    contentRect = new RectangleF(inner.X, artRect.Bottom + gap, inner.Width, MathF.Max(20f, inner.Bottom - (artRect.Bottom + gap)));
                    break;
                case "Bottom":
                    artRect = new RectangleF(inner.X + (inner.Width - artSize) * 0.5f, inner.Bottom - artSize, artSize, artSize);
                    contentRect = new RectangleF(inner.X, inner.Y, inner.Width, MathF.Max(20f, artRect.Y - gap - inner.Y));
                    break;
                default: // Left
                    artRect = new RectangleF(inner.X, inner.Y + (inner.Height - artSize) * 0.5f, artSize, artSize);
                    contentRect = new RectangleF(artRect.Right + gap, inner.Y, MathF.Max(40f, inner.Right - (artRect.Right + gap)), inner.Height);
                    break;
            }
        }

        // Draw Artwork (with optional Pulse Outline wrapping cover/vinyl + Cover Effects)
        if (hasArt && artRect.Width >= 16f)
        {
            if (IsEqualizerOutline)
            {
                bool isCircleArt = _cfg.ArtShape is "Circle" or "Vinyl Disc";
                float artRad = _cfg.ArtShape == "Square" ? 0f : _cfg.ArtRadius;
                _eq.RenderPulseOutline(g, artRect, isCircleArt, artRad);
            }
            DrawComposableArtwork(g, artRect, accent, playing);
        }

        // Compute stacked element vertical offset (respecting VerticalAlign for Left/Right layouts)
        bool hasAlbumText = !string.IsNullOrWhiteSpace(album);
        var order = GetActiveModules();
        float stackH = 0f;
        string? prevM = null;
        foreach (var item in order)
        {
            float ih = GetElementHeight(item, hasAlbumText);
            if (ih <= 0f) continue;
            if (prevM != null) stackH += GetGapBetween(prevM, item);
            stackH += ih;
            prevM = item;
        }

        float curY = contentRect.Y;
        if (!verticalArt && stackH < contentRect.Height)
        {
            curY = _cfg.VerticalAlign switch
            {
                "Top"    => contentRect.Y,
                "Bottom" => contentRect.Bottom - stackH,
                _        => contentRect.Y + (contentRect.Height - stackH) * 0.5f
            };
        }

        using var fmt = new StringFormat { Alignment = GetTextAlign(), Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        string? prevDrawn = null;
        foreach (var item in order)
        {
            float ih = GetElementHeight(item, hasAlbumText);
            if (ih <= 0f) continue;
            if (prevDrawn != null) curY += GetGapBetween(prevDrawn, item);

            switch (item)
            {
                case "Badge":
                {
                    float bx = contentRect.X;
                    float bw = contentRect.Width;
                    if (_cfg.TextAlignment == "Left")
                    {
                        DrawMiniEqBars(g, contentRect.X, curY + 1f, playing, accent);
                        bx += 15f;
                        bw = MathF.Max(20f, bw - 15f);
                    }
                    string badge = playing ? $"{sourceApp.ToUpperInvariant()}  •  PLAYING" : $"{sourceApp.ToUpperInvariant()}  •  PAUSED";
                    DrawEffectText(g, badge, _cfg.FontMeta, _cfg.MetaSize, _cfg.WeightMeta, Color.FromArgb(225, accent), accent, new RectangleF(bx, curY, bw, ih), fmt, playing, _cfg.EffectOnMeta);
                    break;
                }
                case "Title":
                {
                    DrawEffectText(g, title, _cfg.FontTitle, _cfg.TitleSize, _cfg.WeightTitle, titleCol, accent, new RectangleF(contentRect.X, curY, contentRect.Width, ih), fmt, playing, _cfg.EffectOnTitle);
                    break;
                }
                case "Artist":
                {
                    DrawEffectText(g, artist, _cfg.FontArtist, _cfg.ArtistSize, _cfg.WeightArtist, artistCol, accent, new RectangleF(contentRect.X, curY, contentRect.Width, ih), fmt, playing, _cfg.EffectOnArtist);
                    break;
                }
                case "Album":
                {
                    DrawEffectText(g, album, _cfg.FontMeta, _cfg.MetaSize, _cfg.WeightMeta, Color.FromArgb(170, artistCol), accent, new RectangleF(contentRect.X, curY, contentRect.Width, ih), fmt, playing, _cfg.EffectOnMeta);
                    break;
                }
                case "Progress":
                {
                    float barH = Math.Clamp(_cfg.ProgressHeight, 2, 8);
                    var barRect = new RectangleF(contentRect.X, curY + 2f, contentRect.Width, barH);
                    DrawEffectProgressBar(g, barRect, progress, accent, playing, _cfg.EffectOnProgress);
                    if (_cfg.ShowTimestamps && dur.TotalSeconds > 1)
                    {
                        float tsY = barRect.Bottom + 3f;
                        using var lFmt = new StringFormat { Alignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap };
                        using var rFmt = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
                        DrawVectorWeightedString(g, FormatTs(pos), _cfg.FontTimestamp, 9.5f, _cfg.WeightTimestamp, Color.FromArgb(185, artistCol), new RectangleF(contentRect.X, tsY, contentRect.Width * 0.5f, 13f), lFmt, shadow: false);
                        DrawVectorWeightedString(g, FormatTs(dur), _cfg.FontTimestamp, 9.5f, _cfg.WeightTimestamp, Color.FromArgb(185, artistCol), new RectangleF(contentRect.X + contentRect.Width * 0.5f, tsY, contentRect.Width * 0.5f, 13f), rFmt, shadow: false);
                    }
                    break;
                }
                case "Equalizer":
                {
                    if (IsEqualizerInline)
                        _eq.RenderInline(g, new RectangleF(contentRect.X, curY, contentRect.Width, ih));
                    break;
                }
            }

            curY += ih;
            prevDrawn = item;
        }
    }

    private void DrawComposableArtwork(Graphics g, RectangleF artRect, Color accent, bool playing)
    {
        bool isVinyl = _cfg.ArtShape == "Vinyl Disc";
        bool isCircle = _cfg.ArtShape is "Circle" or "Vinyl Disc";
        float radius = isCircle ? artRect.Width * 0.5f : _cfg.ArtRadius;
        bool eff = playing && _cfg.PlayerEffect != "None" && _cfg.EffectOnCover;
        float strength = Math.Clamp(_cfg.EffectStrength, 0.25f, 2.0f);
        bool useBeat = _cfg.BeatResponsive;

        // 1. Behind-artwork effects (Ghost Echo, Ripple Rings, Beat Glow, Smooth Breath Halo)
        if (eff)
        {
            if (_cfg.PlayerEffect == "Ghost Echo")
            {
                int count = useBeat ? _beatWaves.Count : 2;
                for (int echo = 0; echo < count; echo++)
                {
                    float t = useBeat ? _beatWaves[echo].Age : (_effectPhase + echo * 0.5f) % 1f;
                    float amp = useBeat ? _beatWaves[echo].Strength : 1f;
                    float eased = 1f - MathF.Pow(1f - t, 1.8f);
                    float scale = 1f + eased * (0.38f * MathF.Min(1.35f, strength) * (0.72f + 0.45f * amp));
                    float fade = MathF.Pow(1f - t, 1.45f);
                    float ghostAlpha = Math.Clamp(0.48f * fade * strength * amp, 0f, 0.70f);
                    if (ghostAlpha < 0.015f) continue;

                    float gw = artRect.Width * scale;
                    float gh = artRect.Height * scale;
                    var gr = new RectangleF(artRect.X + (artRect.Width - gw) * 0.5f, artRect.Y + (artRect.Height - gh) * 0.5f, gw, gh);
                    if (isVinyl)
                    {
                        int ga = Math.Clamp((int)(255 * ghostAlpha), 0, 190);
                        using var vbr = new SolidBrush(Color.FromArgb((int)(ga * 0.42f), accent));
                        g.FillEllipse(vbr, gr);
                        float lbl = gw * 0.56f;
                        DrawAlbumArt(g, new RectangleF(gr.X + (gw - lbl) * 0.5f, gr.Y + (gh - lbl) * 0.5f, lbl, lbl), lbl * 0.5f, accent, ghostAlpha);
                        using var vrim = new Pen(Color.FromArgb(ga, accent), 1.4f);
                        g.DrawEllipse(vrim, gr);
                    }
                    else
                    {
                        DrawAlbumArt(g, gr, radius * scale, accent, ghostAlpha);
                    }
                }
            }
            else if (_cfg.PlayerEffect == "Ripple Rings")
            {
                int count = useBeat ? _beatWaves.Count : 3;
                for (int ring = 0; ring < count; ring++)
                {
                    float t = useBeat ? _beatWaves[ring].Age : (_effectPhase + ring / 3f) % 1f;
                    float amp = useBeat ? _beatWaves[ring].Strength : 1f;
                    float eased = 1f - MathF.Pow(1f - t, 2.2f);
                    float expand = eased * 28f * MathF.Min(1.35f, strength) * (0.75f + 0.45f * amp);
                    float fade = (1f - t) * (1f - t);
                    int ra = Math.Clamp((int)(170 * fade * strength * amp), 0, 230);
                    if (ra < 3) continue;

                    var rr = new RectangleF(artRect.X - expand, artRect.Y - expand, artRect.Width + expand * 2f, artRect.Height + expand * 2f);
                    using var pen = new Pen(Color.FromArgb(ra, accent), (1.8f + 0.6f * amp) * (1f - t * 0.45f));
                    if (isCircle)
                    {
                        g.DrawEllipse(pen, rr);
                    }
                    else
                    {
                        using var rp = WonderTheme.RoundRect(rr, MathF.Min(rr.Width * 0.5f, radius + expand * 0.7f));
                        g.DrawPath(pen, rp);
                    }
                }
            }
            else if (_cfg.PlayerEffect is "Beat Glow" or "Smooth Breath")
            {
                float pulse = Math.Clamp(_smoothBreath, 0f, 1.2f);
                float maxSp = (_cfg.PlayerEffect == "Beat Glow" ? 4f + pulse * 14f : 2f + pulse * 9f) * MathF.Min(1.4f, strength);
                int maxAlpha = _cfg.PlayerEffect == "Beat Glow" ? 48 : 30;
                for (int l = 5; l >= 1; l--)
                {
                    float frac = l / 5f;
                    float sp = maxSp * frac;
                    int ga = Math.Clamp((int)(maxAlpha * (0.18f + pulse * 0.85f) * (1f - frac * 0.78f) * strength), 1, 90);
                    var gr = new RectangleF(artRect.X - sp, artRect.Y - sp, artRect.Width + sp * 2f, artRect.Height + sp * 2f);
                    using var br = new SolidBrush(Color.FromArgb(ga, accent));
                    if (isCircle)
                    {
                        g.FillEllipse(br, gr);
                    }
                    else
                    {
                        using var gp = WonderTheme.RoundRect(gr, radius + sp);
                        g.FillPath(br, gp);
                    }
                }
            }
        }

        // 2. Sub-pixel smooth center-transform for Smooth Breath (zero jitter!)
        var state = g.Save();
        float cx = artRect.X + artRect.Width * 0.5f;
        float cy = artRect.Y + artRect.Height * 0.5f;
        if (eff && _cfg.PlayerEffect == "Smooth Breath")
        {
            float sc = 1f + _smoothBreath * 0.055f * MathF.Min(1.5f, strength);
            g.TranslateTransform(cx, cy);
            g.ScaleTransform(sc, sc);
            g.TranslateTransform(-cx, -cy);
        }

        if (isVinyl)
        {
            g.TranslateTransform(cx, cy);
            g.RotateTransform(_vinylAngle);
            g.TranslateTransform(-cx, -cy);

            using (var vinylBr = new SolidBrush(Color.FromArgb(245, 16, 18, 17)))
                g.FillEllipse(vinylBr, artRect);

            float ds = artRect.Width;
            using (var groovePen = new Pen(Color.FromArgb(42, 255, 255, 255), 1f))
            {
                g.DrawEllipse(groovePen, cx - ds * 0.44f, cy - ds * 0.44f, ds * 0.88f, ds * 0.88f);
                g.DrawEllipse(groovePen, cx - ds * 0.36f, cy - ds * 0.36f, ds * 0.72f, ds * 0.72f);
            }

            float lblSize = ds * 0.56f;
            DrawAlbumArt(g, new RectangleF(cx - lblSize * 0.5f, cy - lblSize * 0.5f, lblSize, lblSize), lblSize * 0.5f, accent, 1f);

            using (var holeBr = new SolidBrush(Color.FromArgb(245, 10, 12, 11)))
                g.FillEllipse(holeBr, cx - 4f, cy - 4f, 8f, 8f);
            using (var rimPen = new Pen(Color.FromArgb(140, accent), 1.2f))
                g.DrawEllipse(rimPen, artRect);
        }
        else
        {
            DrawAlbumArt(g, artRect, radius, accent, 1f);
        }

        g.Restore(state);
    }

    private GraphicsPath GetOrCreateTextPath(string text, string family, float pixelSize, string weight, RectangleF rect, StringFormat fmt, out float extraStroke)
    {
        var (fam, style, stroke) = ResolveWeightedFont(family, weight);
        extraStroke = stroke;
        float emSize = MathF.Max(8f, pixelSize);
        int halfPx = (int)MathF.Round(emSize * 2f);
        int rw = Math.Max(4, (int)MathF.Round(rect.Width));
        int rh = Math.Max(4, (int)MathF.Round(rect.Height));
        var key = (text, family ?? "", halfPx, weight ?? "", rw, rh, fmt.Alignment);
        if (_textPathCache.TryGetValue(key, out var cached))
            return cached;

        if (_textPathCache.Count >= 16)
        {
            foreach (var p in _textPathCache.Values) p.Dispose();
            _textPathCache.Clear();
        }
        var path = new GraphicsPath();
        path.AddString(text, fam, (int)style, emSize, new RectangleF(0f, 0f, rect.Width, rect.Height), fmt);
        _textPathCache[key] = path;
        return path;
    }

    private void DrawVectorWeightedString(Graphics g, string text, string family, float pixelSize, string weight,
        Color color, RectangleF rect, StringFormat fmt, bool shadow)
    {
        if (string.IsNullOrEmpty(text)) return;
        float emSize = MathF.Max(8f, pixelSize);
        var path = GetOrCreateTextPath(text, family, emSize, weight, rect, fmt, out float extraStroke);

        var st = g.Save();
        g.TranslateTransform(rect.X, rect.Y);

        if (shadow)
        {
            g.TranslateTransform(0f, 1.5f);
            using var shBr = new SolidBrush(Color.FromArgb(140, 0, 0, 0));
            g.FillPath(shBr, path);
            g.TranslateTransform(0f, -1.5f);
        }

        if (extraStroke > 0.05f)
        {
            using var strokePen = new Pen(color, extraStroke * (emSize / 16f)) { LineJoin = LineJoin.Round };
            g.DrawPath(strokePen, path);
        }
        using var fillBr = new SolidBrush(color);
        g.FillPath(fillBr, path);
        g.Restore(st);
    }

    private void DrawEffectText(Graphics g, string text, string family, float pixelSize, string weight,
        Color color, Color accent, RectangleF rect, StringFormat fmt, bool playing, bool enableEffect)
    {
        if (string.IsNullOrEmpty(text)) return;

        bool eff = enableEffect && playing && _cfg.PlayerEffect != "None";
        float strength = Math.Clamp(_cfg.EffectStrength, 0.25f, 2.0f);
        bool useBeat = _cfg.BeatResponsive;
        bool needShadow = _cfg.CardStyle is "None" or "Soft Glow" or "Outline";

        // Pivot point aligned with text justification so text scales smoothly without drifting off margin
        float px = fmt.Alignment switch
        {
            StringAlignment.Center => rect.X + rect.Width * 0.5f,
            StringAlignment.Far    => rect.Right,
            _                      => rect.X
        };
        float py = rect.Y + rect.Height * 0.48f;

        if (eff && _cfg.PlayerEffect == "Ghost Echo")
        {
            int count = useBeat ? _beatWaves.Count : 2;
            for (int i = 0; i < count; i++)
            {
                float t = useBeat ? _beatWaves[i].Age : (_effectPhase + i * 0.5f) % 1f;
                float amp = useBeat ? _beatWaves[i].Strength : 1f;
                float eased = 1f - MathF.Pow(1f - t, 1.8f);
                float sc = 1f + eased * 0.22f * MathF.Min(1.5f, strength) * (0.72f + 0.45f * amp);
                int ga = Math.Clamp((int)(135 * MathF.Pow(1f - t, 1.45f) * strength * amp), 0, 185);
                if (ga < 3) continue;

                var gs = g.Save();
                g.TranslateTransform(px, py);
                g.ScaleTransform(sc, sc);
                g.TranslateTransform(-px, -py);
                DrawVectorWeightedString(g, text, family, pixelSize, weight, Color.FromArgb(ga, accent), rect, fmt, shadow: false);
                g.Restore(gs);
            }
        }
        else if (eff && _cfg.PlayerEffect is "Beat Glow" or "Ripple Rings")
        {
            float pulse = Math.Clamp(_smoothBreath, 0f, 1.2f);
            int ga = Math.Clamp((int)((_cfg.PlayerEffect == "Beat Glow" ? 50 : 36) * (0.15f + pulse * 0.85f) * strength), 0, 95);
            if (ga > 2)
            {
                var glowPath = GetOrCreateTextPath(text, family, MathF.Max(8f, pixelSize), weight, rect, fmt, out _);
                float spread = (2.0f + pulse * 4.5f) * MathF.Min(1.4f, strength);
                var gs = g.Save();
                g.TranslateTransform(rect.X, rect.Y);
                using var penOuter = new Pen(Color.FromArgb(ga / 2, accent), spread * 1.8f) { LineJoin = LineJoin.Round };
                using var penInner = new Pen(Color.FromArgb(ga, accent), spread * 0.9f) { LineJoin = LineJoin.Round };
                g.DrawPath(penOuter, glowPath);
                g.DrawPath(penInner, glowPath);
                g.Restore(gs);
            }
        }

        var state = g.Save();
        if (eff && _cfg.PlayerEffect == "Smooth Breath")
        {
            float sc = 1f + _smoothBreath * 0.055f * MathF.Min(1.5f, strength);
            g.TranslateTransform(px, py);
            g.ScaleTransform(sc, sc);
            g.TranslateTransform(-px, -py);
        }

        DrawVectorWeightedString(g, text, family, pixelSize, weight, color, rect, fmt, shadow: needShadow);
        g.Restore(state);
    }

    private void DrawEffectProgressBar(Graphics g, RectangleF r, float progress, Color accent, bool playing, bool enableEffect)
    {
        bool eff = enableEffect && playing && _cfg.PlayerEffect != "None";
        float strength = Math.Clamp(_cfg.EffectStrength, 0.25f, 2.0f);
        bool useBeat = _cfg.BeatResponsive;

        if (eff && _cfg.PlayerEffect is "Ghost Echo" or "Ripple Rings")
        {
            int count = useBeat ? _beatWaves.Count : 2;
            for (int i = 0; i < count; i++)
            {
                float t = useBeat ? _beatWaves[i].Age : (_effectPhase + i * 0.5f) % 1f;
                float amp = useBeat ? _beatWaves[i].Strength : 1f;
                float expX = t * 8f * MathF.Min(1.4f, strength) * (0.75f + 0.45f * amp);
                float expY = t * 6f * MathF.Min(1.4f, strength) * (0.75f + 0.45f * amp);
                int ga = Math.Clamp((int)(120 * MathF.Pow(1f - t, 1.4f) * strength * amp), 0, 170);
                if (ga < 3) continue;

                var er = new RectangleF(r.X - expX, r.Y - expY, r.Width + expX * 2f, r.Height + expY * 2f);
                using var ep = WonderTheme.RoundRect(er, er.Height * 0.5f);
                if (_cfg.PlayerEffect == "Ghost Echo")
                {
                    using var ebr = new SolidBrush(Color.FromArgb((int)(ga * 0.45f), accent));
                    g.FillPath(ebr, ep);
                }
                else
                {
                    using var epen = new Pen(Color.FromArgb(ga, accent), 1.2f);
                    g.DrawPath(epen, ep);
                }
            }
        }
        else if (eff && _cfg.PlayerEffect == "Beat Glow")
        {
            float pulse = Math.Clamp(_smoothBreath, 0f, 1.2f);
            float sp = (2f + pulse * 5f) * MathF.Min(1.4f, strength);
            int ga = Math.Clamp((int)(65 * (0.15f + pulse * 0.85f) * strength), 0, 110);
            if (ga > 2)
            {
                var gr = new RectangleF(r.X - sp, r.Y - sp * 0.8f, r.Width + sp * 2f, r.Height + sp * 1.6f);
                using var gp = WonderTheme.RoundRect(gr, gr.Height * 0.5f);
                using var gbr = new SolidBrush(Color.FromArgb(ga, accent));
                g.FillPath(gbr, gp);
            }
        }

        var state = g.Save();
        if (eff && _cfg.PlayerEffect == "Smooth Breath")
        {
            float scY = 1f + _smoothBreath * 0.35f * MathF.Min(1.5f, strength);
            float cx = r.X + r.Width * 0.5f;
            float cy = r.Y + r.Height * 0.5f;
            g.TranslateTransform(cx, cy);
            g.ScaleTransform(1f, scY);
            g.TranslateTransform(-cx, -cy);
        }

        DrawProgressBar(g, r, progress, accent);
        g.Restore(state);
    }

    private void DrawMiniEqBars(Graphics g, float x, float y, bool playing, Color accent)
    {
        float beatBoost = _cfg.BeatResponsive && _beatDetector != null && _beatDetector.HasActiveAudio
            ? (0.35f + 0.65f * Math.Clamp(_beatBass * 0.7f + _beatPulse * 0.5f, 0f, 1f))
            : 1f;
        for (int i = 0; i < 3; i++)
        {
            float bh = playing
                ? 2.5f + (0.4f + 0.6f * MathF.Sin(_animPhase * (1.4f + i * 0.5f) + i * 2.1f)) * 7.5f * beatBoost
                : 3f;
            using var br = new SolidBrush(playing ? accent : Color.FromArgb(120, accent));
            g.FillRectangle(br, x + i * 3.5f, y + (10f - bh), 2.2f, bh);
        }
    }

    private void DrawTextWithShadowIfNoCard(Graphics g, string text, Font font, Color color, RectangleF rect, StringFormat fmt)
    {
        if (_cfg.CardStyle is "None" or "Soft Glow" or "Outline")
        {
            using var sh = new SolidBrush(Color.FromArgb(145, 0, 0, 0));
            g.DrawString(text, font, sh, new RectangleF(rect.X, rect.Y + 1.5f, rect.Width, rect.Height), fmt);
        }
        using var br = new SolidBrush(color);
        g.DrawString(text, font, br, rect, fmt);
    }

    private Bitmap GetOrBakeAlbumArt(int pw, int ph, float rad, bool includeRim)
    {
        string key = $"{_artTrackKey}|{pw}x{ph}|{(int)MathF.Round(rad * 2f)}|{includeRim}";
        if (_artCacheBmp != null && _artCacheKey == key)
            return _artCacheBmp;

        _artCacheBmp?.Dispose();
        _artCacheBmp = new Bitmap(pw, ph, PixelFormat.Format32bppPArgb);
        _artCacheKey = key;

        using var ag = Graphics.FromImage(_artCacheBmp);
        ag.Clear(Color.Transparent);
        ag.SmoothingMode = SmoothingMode.AntiAlias;
        ag.InterpolationMode = InterpolationMode.HighQualityBicubic;
        ag.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var localRect = new RectangleF(0f, 0f, pw, ph);
        using var clipPath = WonderTheme.RoundRect(localRect, MathF.Min(rad, MathF.Min(pw, ph) * 0.5f));

        float srcRatio = _artBmp!.Width / (float)Math.Max(1, _artBmp.Height);
        float dstRatio = pw / (float)Math.Max(1, ph);
        float sx, sy, sw, sh;
        if (srcRatio > dstRatio)
        {
            sh = _artBmp.Height;
            sw = sh * dstRatio;
            sx = (_artBmp.Width - sw) * 0.5f;
            sy = 0;
        }
        else
        {
            sw = _artBmp.Width;
            sh = sw / dstRatio;
            sx = 0;
            sy = (_artBmp.Height - sh) * 0.5f;
        }

        using var ia = new ImageAttributes();
        ia.SetWrapMode(WrapMode.TileFlipXY);
        using var texBrush = new TextureBrush(_artBmp, new RectangleF(sx, sy, MathF.Max(1f, sw), MathF.Max(1f, sh)), ia);
        texBrush.WrapMode = WrapMode.Clamp;
        texBrush.ScaleTransform(pw / MathF.Max(1f, sw), ph / MathF.Max(1f, sh));
        ag.FillPath(texBrush, clipPath);

        if (includeRim)
        {
            using var rim = new Pen(Color.FromArgb(70, 255, 255, 255), 1f);
            ag.DrawPath(rim, clipPath);
        }
        return _artCacheBmp;
    }

    private void DrawAlbumArt(Graphics g, RectangleF rect, float radius, Color accent, float opacity)
    {
        if (opacity <= 0.01f || rect.Width < 2f || rect.Height < 2f) return;
        float rad = MathF.Min(radius, MathF.Min(rect.Width, rect.Height) * 0.5f);

        if (_artBmp != null)
        {
            if (opacity >= 0.99f)
            {
                int pw = Math.Max(4, (int)MathF.Round(rect.Width));
                int ph = Math.Max(4, (int)MathF.Round(rect.Height));
                var cached = GetOrBakeAlbumArt(pw, ph, rad, includeRim: true);
                g.DrawImage(cached, rect);
                return;
            }

            // Transparent Ghost Echo: reuse the baked art bitmap with an alpha ColorMatrix (zero TextureBrush churn)
            Bitmap? ghostSrc = _artCacheBmp;
            if (ghostSrc == null)
            {
                int pw = Math.Max(4, (int)MathF.Round(rect.Width));
                int ph = Math.Max(4, (int)MathF.Round(rect.Height));
                ghostSrc = GetOrBakeAlbumArt(pw, ph, rad, includeRim: false);
            }
            _artAlphaAttr ??= new ImageAttributes();
            _artAlphaMatrix.Matrix33 = Math.Clamp(opacity, 0f, 1f);
            _artAlphaAttr.SetColorMatrix(_artAlphaMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
            _artDestPts[0] = new PointF(rect.Left, rect.Top);
            _artDestPts[1] = new PointF(rect.Right, rect.Top);
            _artDestPts[2] = new PointF(rect.Left, rect.Bottom);
            g.DrawImage(ghostSrc, _artDestPts, new RectangleF(0, 0, ghostSrc.Width, ghostSrc.Height), GraphicsUnit.Pixel, _artAlphaAttr);
            return;
        }

        using var clipPath = WonderTheme.RoundRect(rect, rad);
        int a = Math.Clamp((int)(220 * opacity), 0, 220);
        using var grad = new LinearGradientBrush(rect, Color.FromArgb(a, 22, 32, 26), Color.FromArgb(a, accent.R / 4, accent.G / 4, accent.B / 4), 45f);
        g.FillPath(grad, clipPath);
        using var noteBr = new SolidBrush(Color.FromArgb(Math.Clamp((int)(255 * opacity), 0, 255), accent));
        using var noteFont = new Font("Segoe UI", MathF.Max(10f, rect.Height * 0.42f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var cFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("♫", noteFont, noteBr, rect, cFmt);

        if (opacity >= 0.95f)
        {
            using var rim = new Pen(Color.FromArgb(70, 255, 255, 255), 1f);
            g.DrawPath(rim, clipPath);
        }
    }

    private static void DrawProgressBar(Graphics g, RectangleF r, float progress, Color accent)
    {
        float rad = r.Height * 0.5f;
        using var trkPath = WonderTheme.RoundRect(r, rad);
        using var trkBr = new SolidBrush(Color.FromArgb(55, 255, 255, 255));
        g.FillPath(trkBr, trkPath);

        float fw = MathF.Max(r.Height, r.Width * Math.Clamp(progress, 0f, 1f));
        if (progress > 0.002f)
        {
            using var fillPath = WonderTheme.RoundRect(new RectangleF(r.X, r.Y, fw, r.Height), rad);
            using var fillBr = new SolidBrush(accent);
            g.FillPath(fillBr, fillPath);
        }
    }

    // --- Preset Management (.wws) ---
    private HashSet<string> LoadHiddenPresets()
    {
        try
        {
            string p = Path.Combine(_presetsDir, ".hidden.json");
            if (File.Exists(p))
            {
                var arr = JsonSerializer.Deserialize<string[]>(File.ReadAllText(p));
                if (arr != null) return new HashSet<string>(arr, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveHiddenPresets(HashSet<string> hidden)
    {
        try { File.WriteAllText(Path.Combine(_presetsDir, ".hidden.json"), JsonSerializer.Serialize(hidden.ToArray())); }
        catch { }
    }

    private static string SanitizeName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Trim();
    }

    private void SaveCurrentPresetAs(string name)
    {
        name = SanitizeName(name);
        if (string.IsNullOrWhiteSpace(name)) return;
        var copy = _cfg.Clone();
        copy.PresetName = name;
        File.WriteAllText(Path.Combine(_presetsDir, name + ".wws"),
            JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true }));
        var hidden = LoadHiddenPresets();
        if (hidden.Remove(name)) SaveHiddenPresets(hidden);
        _cfg.PresetName = name;
        SaveConfig();
    }

    private void DeletePreset(string name)
    {
        string p = Path.Combine(_presetsDir, name + ".wws");
        try { if (File.Exists(p)) File.Delete(p); } catch { }
        if (BuiltInPresets.ContainsKey(name))
        {
            var hidden = LoadHiddenPresets();
            hidden.Add(name);
            SaveHiddenPresets(hidden);
        }
    }

    private string[] GetAllPresetNames()
    {
        var hidden = LoadHiddenPresets();
        var names = new List<string>();
        foreach (var k in BuiltInPresets.Keys)
            if (!hidden.Contains(k)) names.Add(k);
        if (Directory.Exists(_presetsDir))
        {
            foreach (var f in Directory.GetFiles(_presetsDir, "*.wws"))
            {
                string n = Path.GetFileNameWithoutExtension(f);
                if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
            }
        }
        if (names.Count == 0) names.Add("Sleek Glass");
        return [.. names];
    }

    private void LoadPresetByName(string name)
    {
        string keepLayer = _cfg.LayerMode;
        bool keepLock = _cfg.LockPosition;
        bool keepPauseGame = _cfg.PauseInGameMode;
        string keepSource = _cfg.SourceMode;
        bool keepPopup = _cfg.TrackChangePopup;
        string keepPStyle = _cfg.PopupStyle, keepPPos = _cfg.PopupPosition, keepPAcc = _cfg.PopupAccentColor, keepPBg = _cfg.PopupBgColor;
        float keepPDur = _cfg.PopupDurationSec, keepPScale = _cfg.PopupScale;
        int keepPOp = _cfg.PopupOpacity, keepPMarg = _cfg.PopupMargin;
        bool keepPArt = _cfg.PopupShowArt, keepPDyn = _cfg.PopupDynamicColor;

        WonderSpotifyConfig? next = null;
        bool isBuiltIn = false;

        string p = Path.Combine(_presetsDir, name + ".wws");
        if (File.Exists(p))
        {
            try { next = JsonSerializer.Deserialize<WonderSpotifyConfig>(File.ReadAllText(p)); } catch { }
        }
        else if (BuiltInPresets.TryGetValue(name, out var factory))
        {
            next = factory();
            isBuiltIn = true;
        }
        if (next == null) return;

        next.PresetName = name;
        next.LayerMode = keepLayer;
        next.LockPosition = keepLock;
        next.PauseInGameMode = keepPauseGame;
        next.SourceMode = keepSource;
        next.TrackChangePopup = keepPopup;
        next.PopupStyle = keepPStyle;
        next.PopupPosition = keepPPos;
        next.PopupDurationSec = keepPDur;
        next.PopupScale = keepPScale;
        next.PopupOpacity = keepPOp;
        next.PopupMargin = keepPMarg;
        next.PopupShowArt = keepPArt;
        next.PopupDynamicColor = keepPDyn;
        next.PopupAccentColor = keepPAcc;
        next.PopupBgColor = keepPBg;
        _cfg = next;

        ComputeCanvasSize();
        if (isBuiltIn || !_cfg.HasSavedPosition)
        {
            ApplyPresetPlacement(_cfg.PresetPlacement);
            _cfg.HasSavedPosition = true;
        }
        CaptureAnchorFromPos();
        ApplyLive(save: true, keepAnchor: false);
    }

    public Control CreateSettingsView(int contentWidth)
    {
        Control? rootHost = null;
        Action? triggerRebuild = null;

        WidgetSettingsSchema BuildSchema()
        {
            _nowPlayingUiCallback = null;
            _beatMeterUiCallback = null;
            _posXInput = null;
            _posYInput = null;
            LoadSharedFonts();
            string[] fonts = GetAvailableFonts();

            var appearance = new List<SettingItem>();
            var behavior = new List<SettingItem>();
            var dataSource = new List<SettingItem>();

            // Music Player Appearance
            bool hasArt = _cfg.ArtPosition != "None";
            bool sideArt = _cfg.ArtPosition is "Left" or "Right";
            bool roundedArt = hasArt && _cfg.ArtShape == "Rounded";
            bool hasTitle = HasModule("Title");
            bool hasArtist = HasModule("Artist");
            bool hasAlbum = HasModule("Album");
            bool hasBadge = HasModule("Badge");
            bool hasProgress = HasModule("Progress");
            bool hasMetaElement = hasBadge || hasAlbum;

            appearance.Add(new DropdownItem("Preset", GetAllPresetNames(), _cfg.PresetName,
                LoadPresetByName, SettingSpan.Full, RebuildOnChange: true));

            appearance.Add(new ActionRowItem(null,
            [
                new SettingAction("Save", () =>
                {
                    string target = string.IsNullOrWhiteSpace(_cfg.PresetName) ? "Custom" : _cfg.PresetName;
                    SaveCurrentPresetAs(target);
                }, Primary: true, RebuildOnClick: true),
                new SettingAction("Save As", () =>
                {
                    using var dlg = new SpotifyNameDialog("Save Music Preset", _cfg.PresetName);
                    if (dlg.ShowDialog(rootHost?.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
                        SaveCurrentPresetAs(dlg.EnteredName);
                }, RebuildOnClick: true),
                new SettingAction("Rename", () =>
                {
                    string oldName = _cfg.PresetName;
                    using var dlg = new SpotifyNameDialog("Rename Preset", oldName);
                    if (dlg.ShowDialog(rootHost?.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
                    {
                        string newName = SanitizeName(dlg.EnteredName);
                        if (!string.IsNullOrWhiteSpace(newName) && !newName.Equals(oldName, StringComparison.OrdinalIgnoreCase))
                        {
                            SaveCurrentPresetAs(newName);
                            DeletePreset(oldName);
                        }
                    }
                }, RebuildOnClick: true),
                new SettingAction("Delete", () =>
                {
                    string toDelete = _cfg.PresetName;
                    DeletePreset(toDelete);
                    var rem = GetAllPresetNames();
                    string next = rem.FirstOrDefault(x => !x.Equals(toDelete, StringComparison.OrdinalIgnoreCase)) ?? "Sleek Glass";
                    LoadPresetByName(next);
                }, Danger: true, RebuildOnClick: true),
                new SettingAction("Import", () =>
                {
                    using var dlg = new OpenFileDialog { Title = "Import Music Preset", Filter = "Music Preset (*.wws)|*.wws|All JSON (*.wws;*.json)|*.wws;*.json" };
                    if (dlg.ShowDialog(rootHost?.FindForm()) == DialogResult.OK)
                    {
                        try
                        {
                            var imp = JsonSerializer.Deserialize<WonderSpotifyConfig>(File.ReadAllText(dlg.FileName));
                            if (imp != null)
                            {
                                string name = SanitizeName(Path.GetFileNameWithoutExtension(dlg.FileName));
                                imp.PresetName = name;
                                File.WriteAllText(Path.Combine(_presetsDir, name + ".wws"),
                                    JsonSerializer.Serialize(imp, new JsonSerializerOptions { WriteIndented = true }));
                                LoadPresetByName(name);
                            }
                        }
                        catch { }
                    }
                }, RebuildOnClick: true),
                new SettingAction("Export", () =>
                {
                    using var dlg = new SaveFileDialog { Title = "Export Music Preset", Filter = "Music Preset (*.wws)|*.wws", FileName = $"{_cfg.PresetName}.wws" };
                    if (dlg.ShowDialog(rootHost?.FindForm()) == DialogResult.OK)
                        File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true }));
                })
            ]));

            appearance.Add(new DropdownItem("Album Art Position", ["Left", "Right", "Top", "Bottom", "None"], _cfg.ArtPosition,
                v => { _cfg.ArtPosition = v; ApplyLive(save: true); },
                Span: hasArt ? SettingSpan.Half : SettingSpan.Full, RebuildOnChange: true));

            if (hasArt)
            {
                appearance.Add(new SegmentedItem("Art Shape", ["Rounded", "Circle", "Vinyl Disc"], _cfg.ArtShape,
                    v => { _cfg.ArtShape = v; _cfg.SpinVinyl = v == "Vinyl Disc"; ApplyLive(save: true); },
                    SettingSpan.Half, RebuildOnChange: true));

                if (sideArt)
                {
                    appearance.Add(new SegmentedItem("Vertical Align", ["Top", "Center", "Bottom"], _cfg.VerticalAlign,
                        v => { _cfg.VerticalAlign = v; ApplyLive(save: true); }, SettingSpan.Half));
                }
            }

            appearance.Add(new SegmentedItem("Text Alignment", ["Left", "Center", "Right"], _cfg.TextAlignment,
                v => { _cfg.TextAlignment = v; ApplyLive(save: true); }, sideArt ? SettingSpan.Half : SettingSpan.Full));

            var activeMods = GetActiveModules();
            appearance.Add(new CustomSlotItem("Visible Elements (Drag to Reorder, × to Hide)", w =>
            {
                var modList = new WonderModuleList(AllModules, activeMods, w);
                modList.ModulesChanged += mods => { _cfg.ActiveModules = mods; ApplyLive(save: false); };
                modList.ModulesCommitted += mods =>
                {
                    _cfg.ActiveModules = mods;
                    _eq.EnsureCaptureRunning(HasModule("Equalizer"));
                    ApplyLive(save: true);
                    triggerRebuild?.Invoke();
                };
                return modList;
            }));

            if (activeMods.Length >= 2)
            {
                int gapCount = activeMods.Length - 1;
                var gapSpan = gapCount >= 3 ? SettingSpan.Third : (gapCount == 2 ? SettingSpan.Half : SettingSpan.Full);
                for (int i = 0; i < gapCount; i++)
                {
                    string a = activeMods[i];
                    string b = activeMods[i + 1];
                    string key = $"{a}->{b}";
                    appearance.Add(new StepperItem($"{a} ↔ {b}", -4, 32, GetGapBetween(a, b), 2, " px", v =>
                    {
                        _cfg.ModuleGaps ??= new(StringComparer.OrdinalIgnoreCase);
                        _cfg.ModuleGaps[key] = v;
                        ApplyLive(save: true);
                    }, gapSpan));
                }
            }

            if (hasArt)
            {
                appearance.Add(new SliderItem("Cover Size", 44, 240, _cfg.ArtSize, " px", 0,
                    v => { _cfg.ArtSize = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), SettingSpan.Full));
            }

            var dimSteppers = new List<SettingItem>();
            if (roundedArt)
                dimSteppers.Add(new StepperItem("Cover Radius", 0, 48, _cfg.ArtRadius, 2, " px", v => { _cfg.ArtRadius = v; ApplyLive(save: true); }, SettingSpan.Half));
            dimSteppers.Add(new StepperItem("Inner Margin", 4, 28, _cfg.InnerPadding, 2, " px", v => { _cfg.InnerPadding = v; ApplyLive(save: true); }, SettingSpan.Half));
            if (hasArt)
                dimSteppers.Add(new StepperItem("Cover / Text Gap", 4, 28, _cfg.ContentGap, 2, " px", v => { _cfg.ContentGap = v; ApplyLive(save: true); }, SettingSpan.Half));
            dimSteppers.Add(new StepperItem("Line Spacing", 0, 14, _cfg.LineSpacing, 1, " px", v => { _cfg.LineSpacing = v; ApplyLive(save: true); }, SettingSpan.Half));
            if (hasProgress)
                dimSteppers.Add(new StepperItem("Bar Thickness", 2, 8, _cfg.ProgressHeight, 1, " px", v => { _cfg.ProgressHeight = v; ApplyLive(save: true); }, SettingSpan.Half));
            appearance.AddRange(dimSteppers);

            // Player Effects (Dropdown for 5 options; element targeting uses clean preset defaults)
            appearance.Add(new DropdownItem("Player Effect", ["None", "Ghost Echo", "Smooth Breath", "Ripple Rings", "Beat Glow"], _cfg.PlayerEffect,
                v => { _cfg.PlayerEffect = v; ApplyLive(save: true); }, SettingSpan.Full, RebuildOnChange: true));

            if (_cfg.PlayerEffect != "None")
            {
                appearance.Add(new ToggleItem("Beat Responsive (Audio FFT)", _cfg.BeatResponsive,
                    v => { _cfg.BeatResponsive = v; ApplyLive(save: true); }, SettingSpan.Full, RebuildOnChange: true));

                if (_cfg.BeatResponsive)
                {
                    appearance.Add(new SliderItem("Beat Sensitivity", 0.40f, 2.50f, _cfg.BeatSensitivity, "x", 2,
                        v => { _cfg.BeatSensitivity = v; if (_beatDetector != null) _beatDetector.Sensitivity = v; },
                        _ => SaveConfig(), SettingSpan.Half));
                }
                else
                {
                    appearance.Add(new SliderItem("Effect Speed", 0.50f, 2.50f, _cfg.EffectSpeed, "x", 2,
                        v => _cfg.EffectSpeed = v, _ => SaveConfig(), SettingSpan.Half));
                }

                appearance.Add(new SliderItem("Effect Strength", 0.25f, 2.00f, _cfg.EffectStrength, "x", 2,
                    v => _cfg.EffectStrength = v, _ => SaveConfig(), SettingSpan.Half));

                if (_cfg.BeatResponsive)
                {
                    appearance.Add(new CustomSlotItem(null, w =>
                    {
                        var beatMeter = new LiveBeatMeter(w, 30);
                        _beatMeterUiCallback = (bass, pulse, isBeat, bpm) =>
                        {
                            if (!beatMeter.IsDisposed && beatMeter.IsHandleCreated)
                                beatMeter.UpdateLevel(bass, pulse, isBeat, bpm);
                        };
                        return beatMeter;
                    }));
                }
            }

            // Card & Backdrop
            appearance.Add(new DropdownItem("Card Backdrop", ["None", "Glass Card", "Solid Card", "Outline", "Gradient Card", "Soft Glow"], _cfg.CardStyle,
                v => { _cfg.CardStyle = v; ApplyLive(save: true); }, SettingSpan.Full, RebuildOnChange: true));

            if (_cfg.CardStyle != "None")
            {
                bool isSoftGlow = _cfg.CardStyle == "Soft Glow";
                appearance.Add(new SliderItem(isSoftGlow ? "Glow Strength" : "Card Opacity", 0, 245, _cfg.CardOpacity, "", 0,
                    v => { _cfg.CardOpacity = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), SettingSpan.Full));

                if (!isSoftGlow)
                {
                    appearance.Add(new StepperItem("Corner Radius", 0, 44, _cfg.CornerRadius, 2, " px",
                        v => { _cfg.CornerRadius = v; ApplyLive(save: true); }, SettingSpan.Half));
                    appearance.Add(new StepperItem("Border Width", 0, 4, _cfg.CardBorderWidth, 1, " px",
                        v => { _cfg.CardBorderWidth = v; ApplyLive(save: true); }, SettingSpan.Half));
                }

                bool hasCardFill = _cfg.CardStyle != "Outline";
                bool hasCardAcc = !_cfg.DynamicArtColor && !isSoftGlow;
                if (hasCardFill)
                    appearance.Add(new ColorItem("Card Fill", _cfg.CardColor, h => { _cfg.CardColor = h; ApplyLive(save: true); }, hasCardAcc ? SettingSpan.Half : SettingSpan.Full));
                if (hasCardAcc)
                    appearance.Add(new ColorItem("Card Accent", _cfg.CardAccent, h => { _cfg.CardAccent = h; ApplyLive(save: true); }, hasCardFill ? SettingSpan.Half : SettingSpan.Full));
            }

            // Per-Element Typography & Colors
            if (hasTitle)
            {
                appearance.Add(new DropdownItem("Title Font", fonts, _cfg.FontTitle, v => { _cfg.FontTitle = v; ApplyLive(save: true); }, SettingSpan.Half));
                appearance.Add(new DropdownItem("Title Weight", FontWeights, _cfg.WeightTitle, v => { _cfg.WeightTitle = v; ApplyLive(save: true); }, SettingSpan.Half));
            }
            if (hasArtist)
            {
                appearance.Add(new DropdownItem("Artist Font", fonts, _cfg.FontArtist, v => { _cfg.FontArtist = v; ApplyLive(save: true); }, SettingSpan.Half));
                appearance.Add(new DropdownItem("Artist Weight", FontWeights, _cfg.WeightArtist, v => { _cfg.WeightArtist = v; ApplyLive(save: true); }, SettingSpan.Half));
            }
            if (hasMetaElement)
            {
                appearance.Add(new DropdownItem("Album / Badge Font", fonts, _cfg.FontMeta, v => { _cfg.FontMeta = v; ApplyLive(save: true); }, SettingSpan.Half));
                appearance.Add(new DropdownItem("Album / Badge Weight", FontWeights, _cfg.WeightMeta, v => { _cfg.WeightMeta = v; ApplyLive(save: true); }, SettingSpan.Half));
            }
            if (hasProgress && _cfg.ShowTimestamps)
            {
                appearance.Add(new DropdownItem("Timestamp Font", fonts, _cfg.FontTimestamp, v => { _cfg.FontTimestamp = v; ApplyLive(save: true); }, SettingSpan.Half));
                appearance.Add(new DropdownItem("Timestamp Weight", FontWeights, _cfg.WeightTimestamp, v => { _cfg.WeightTimestamp = v; ApplyLive(save: true); }, SettingSpan.Half));
            }

            int szCount = (hasTitle ? 1 : 0) + (hasArtist ? 1 : 0) + (hasMetaElement ? 1 : 0);
            var szSpan = szCount == 3 ? SettingSpan.Third : (szCount == 2 ? SettingSpan.Half : SettingSpan.Full);
            if (hasTitle)
                appearance.Add(new SliderItem("Title Size", 11, 32, _cfg.TitleSize, " px", 0, v => { _cfg.TitleSize = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), szSpan));
            if (hasArtist)
                appearance.Add(new SliderItem("Artist Size", 9, 24, _cfg.ArtistSize, " px", 0, v => { _cfg.ArtistSize = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), szSpan));
            if (hasMetaElement)
                appearance.Add(new SliderItem("Info Size", 8, 18, _cfg.MetaSize, " px", 0, v => { _cfg.MetaSize = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), szSpan));

            appearance.Add(new ToggleItem("Dynamic Album Color", _cfg.DynamicArtColor,
                v => { _cfg.DynamicArtColor = v; ApplyLive(save: true); }, hasProgress ? SettingSpan.Half : SettingSpan.Full, RebuildOnChange: true));
            if (hasProgress)
            {
                appearance.Add(new ToggleItem("Show Timestamps", _cfg.ShowTimestamps,
                    v => { _cfg.ShowTimestamps = v; ApplyLive(save: true); }, SettingSpan.Half, RebuildOnChange: true));
            }

            int colorCount = (hasTitle ? 1 : 0) + (hasArtist ? 1 : 0) + (!_cfg.DynamicArtColor ? 1 : 0);
            var colorSpan = colorCount == 3 ? SettingSpan.Third : (colorCount == 2 ? SettingSpan.Half : SettingSpan.Full);
            if (hasTitle)
                appearance.Add(new ColorItem("Title", _cfg.TitleColor, h => { _cfg.TitleColor = h; ApplyLive(save: true); }, colorSpan));
            if (hasArtist)
                appearance.Add(new ColorItem("Artist", _cfg.ArtistColor, h => { _cfg.ArtistColor = h; ApplyLive(save: true); }, colorSpan));
            if (!_cfg.DynamicArtColor)
                appearance.Add(new ColorItem("Accent", _cfg.AccentColor, h => { _cfg.AccentColor = h; ApplyLive(save: true); }, colorSpan));

            // BEHAVIOR
            string visMode = _cfg.HideWhenPaused ? "Hide Paused" : (_cfg.HideWhenIdle ? "Hide Closed" : "Always");
            behavior.Add(new SegmentedItem("Desktop Layer", ["Desktop Wallpaper", "Normal Window", "Always on Top"], _cfg.LayerMode,
                v => { _cfg.LayerMode = v; ApplyLive(save: true); }, SettingSpan.Full));
            behavior.Add(new SegmentedItem("Visibility", ["Always", "Hide Closed", "Hide Paused"], visMode, v =>
            {
                _cfg.HideWhenIdle = v != "Always";
                _cfg.HideWhenPaused = v == "Hide Paused";
                ApplyLive(save: true);
            }, SettingSpan.Full));

            behavior.Add(new CustomSlotItem("Position", w =>
            {
                var p = new Panel { Size = new Size(w, 34), BackColor = Color.Transparent };
                int cBtnW = 86;
                int xyW = (w - cBtnW * 2 - 22) / 2;

                _posXInput = new WonderPixelInput("X", -3840, 7680, _cfg.PosX, 10, xyW) { Location = new Point(0, 0) };
                _posXInput.ValueChanged += v => { _cfg.PosX = v; _cfg.HasSavedPosition = true; ApplyLive(save: true, keepAnchor: false); };

                _posYInput = new WonderPixelInput("Y", -2160, 4320, _cfg.PosY, 10, xyW) { Location = new Point(xyW + 8, 0) };
                _posYInput.ValueChanged += v => { _cfg.PosY = v; _cfg.HasSavedPosition = true; ApplyLive(save: true, keepAnchor: false); };

                var btnCX = new WonderButton("Center X", cBtnW, 34) { Location = new Point(xyW * 2 + 16, 0) };
                btnCX.Click += (_, _) => CenterX(save: true);

                var btnCY = new WonderButton("Center Y", w - (xyW * 2 + 16 + cBtnW + 6), 34) { Location = new Point(xyW * 2 + 16 + cBtnW + 6, 0) };
                btnCY.Click += (_, _) => CenterY(save: true);

                p.Controls.AddRange([_posXInput, _posYInput, btnCX, btnCY]);
                return p;
            }));

            behavior.Add(new SliderItem("Width", 180, 760, _cfg.Width, " px", 0, v => { _cfg.Width = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), SettingSpan.Third));
            behavior.Add(new SliderItem("Scale", 0.70f, 1.75f, _cfg.Scale, "x", 2, v => { _cfg.Scale = v; ApplyLive(save: false); }, _ => SaveConfig(), SettingSpan.Third));
            behavior.Add(new SliderItem("Opacity", 40, 255, _cfg.Opacity, "", 0, v => { _cfg.Opacity = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), SettingSpan.Third));

            behavior.Add(new ToggleItem("Lock Position", _cfg.LockPosition, v => { _cfg.LockPosition = v; ApplyLive(save: true); }, SettingSpan.Full));

            // Song Change Popup
            behavior.Add(new ToggleItem("Song Change Popup", _cfg.TrackChangePopup,
                v => { _cfg.TrackChangePopup = v; SaveConfig(); }, SettingSpan.Full, RebuildOnChange: true));

            if (_cfg.TrackChangePopup)
            {
                behavior.Add(new SegmentedItem("Popup Style", ["Sleek Toast", "Compact Pill", "Minimal Banner"], _cfg.PopupStyle,
                    v => { _cfg.PopupStyle = v; SaveConfig(); TriggerSongPopup(); }, SettingSpan.Half));
                behavior.Add(new DropdownItem("Popup Position", ["Top Left", "Top Center", "Top Right", "Bottom Left", "Bottom Center", "Bottom Right"], _cfg.PopupPosition,
                    v => { _cfg.PopupPosition = v; SaveConfig(); TriggerSongPopup(); }, SettingSpan.Half));

                behavior.Add(new SliderItem("Duration", 2.0f, 8.0f, _cfg.PopupDurationSec, " s", 1, v => _cfg.PopupDurationSec = v, _ => SaveConfig(), SettingSpan.Third));
                behavior.Add(new SliderItem("Popup Scale", 0.75f, 1.40f, _cfg.PopupScale, "x", 2, v => _cfg.PopupScale = v, _ => { SaveConfig(); TriggerSongPopup(); }, SettingSpan.Third));
                behavior.Add(new SliderItem("Popup Opacity", 100, 255, _cfg.PopupOpacity, "", 0, v => _cfg.PopupOpacity = (int)v, _ => SaveConfig(), SettingSpan.Third));

                behavior.Add(new SliderItem("Edge Margin", 0, 200, Math.Clamp(_cfg.PopupMargin, 0, 200), " px", 0,
                    v => _cfg.PopupMargin = (int)v, _ => { SaveConfig(); TriggerSongPopup(); }, SettingSpan.Half));
                behavior.Add(new ColorItem("Toast Background", _cfg.PopupBgColor,
                    h => { _cfg.PopupBgColor = h; SaveConfig(); TriggerSongPopup(); }, SettingSpan.Half));

                behavior.Add(new ActionRowItem(null, [new SettingAction("Test Popup", TriggerSongPopup, Primary: true)]));
            }

            // DATA / SOURCE
            dataSource.Add(new CustomSlotItem("Now Playing & Controls", w =>
            {
                MediaSnapshot initSnap;
                lock (_snapLock) { initSnap = _snap; }

                var p = new Panel { Size = new Size(w, 78), BackColor = Color.Transparent };
                var lblTrack = new Label
                {
                    Text = initSnap.HasSession ? $"{initSnap.Title} — {initSnap.Artist}" : "No active music player detected",
                    Location = new Point(0, 0),
                    Size = new Size(Math.Max(120, w - 180), 22),
                    ForeColor = WonderTheme.TextPrimary,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSection
                };
                var lblSub = new Label
                {
                    Text = initSnap.HasSession ? $"{initSnap.SourceApp} · {(initSnap.IsPlaying ? "Playing" : "Paused")}" : "Play music in Spotify, YouTube Music, Apple Music, or browser",
                    Location = new Point(0, 23),
                    Size = new Size(Math.Max(120, w - 180), 18),
                    ForeColor = WonderTheme.Accent,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                };

                var btnPrev = new MediaGlyphButton(MediaGlyph.Previous, 46, 34) { Location = new Point(w - 168, 4) };
                btnPrev.Click += (_, _) => _reader?.SendCommand("prev");
                var btnPlay = new MediaGlyphButton(initSnap.IsPlaying ? MediaGlyph.Pause : MediaGlyph.Play, 56, 34, primary: true) { Location = new Point(w - 114, 4) };
                btnPlay.Click += (_, _) => _reader?.SendCommand("playpause");
                var btnNext = new MediaGlyphButton(MediaGlyph.Next, 46, 34) { Location = new Point(w - 50, 4) };
                btnNext.Click += (_, _) => _reader?.SendCommand("next");

                var seekBar = new MediaSeekBar(w, 20) { Location = new Point(0, 52) };
                var initPos = GetInterpolatedPosition(initSnap);
                float initFrac = initSnap.Duration.TotalSeconds > 1 ? Math.Clamp((float)(initPos.TotalSeconds / initSnap.Duration.TotalSeconds), 0f, 1f) : 0f;
                seekBar.SetState(initFrac, FormatTs(initPos), initSnap.Duration.TotalSeconds > 1 ? FormatTs(initSnap.Duration) : "--:--");
                seekBar.SeekRequested += frac =>
                {
                    MediaSnapshot cur;
                    lock (_snapLock) { cur = _snap; }
                    if (cur.HasSession && cur.Duration.TotalSeconds > 1)
                        _reader?.SeekTo(TimeSpan.FromSeconds(cur.Duration.TotalSeconds * frac));
                };

                p.Controls.AddRange([lblTrack, lblSub, btnPrev, btnPlay, btnNext, seekBar]);

                _nowPlayingUiCallback = snap =>
                {
                    if (p.IsDisposed || !p.IsHandleCreated) return;
                    try
                    {
                        p.BeginInvoke(() =>
                        {
                            if (lblTrack.IsDisposed) return;
                            lblTrack.Text = snap.HasSession ? $"{snap.Title} — {snap.Artist}" : "No active music player detected";
                            lblSub.Text = snap.HasSession ? $"{snap.SourceApp} · {(snap.IsPlaying ? "Playing" : "Paused")}" : "Play music in Spotify, YouTube Music, Apple Music, or browser";
                            btnPlay.Glyph = snap.IsPlaying ? MediaGlyph.Pause : MediaGlyph.Play;
                            var pos = GetInterpolatedPosition(snap);
                            float fr = snap.Duration.TotalSeconds > 1 ? Math.Clamp((float)(pos.TotalSeconds / snap.Duration.TotalSeconds), 0f, 1f) : 0f;
                            seekBar.SetState(fr, FormatTs(pos), snap.Duration.TotalSeconds > 1 ? FormatTs(snap.Duration) : "--:--");
                        });
                    }
                    catch { }
                };

                return p;
            }));

            dataSource.Add(new SegmentedItem("Media Source", ["All Players", "Spotify Priority", "Spotify Only"], _cfg.SourceMode,
                v => { _cfg.SourceMode = v; _reader?.SetSourceMode(v); SaveConfig(); }, SettingSpan.Full));

            // Unified Audio Equalizer settings directly in the same view (no separate tab)
            _eq.AppendSchemaItems(appearance, behavior, dataSource,
                isModuleEnabled: HasModule("Equalizer"),
                setModuleEnabled: enabled =>
                {
                    var list = GetActiveModules().ToList();
                    list.RemoveAll(m => m.Equals("Equalizer", StringComparison.OrdinalIgnoreCase));
                    if (enabled) list.Add("Equalizer");
                    _cfg.ActiveModules = [.. list];
                    _eq.EnsureCaptureRunning(enabled);
                    ApplyLive(save: true);
                });

            return new WidgetSettingsSchema
            {
                Title = Name,
                Version = Version,
                Description = Description,
                OnResetDefaults = () => { ResetDefaults(); _eq.ResetDefaults(); },
                BindRebuild = r => triggerRebuild = r,
                Appearance = appearance,
                Behavior = behavior,
                DataSource = dataSource
            };
        }

        var scroll = WidgetSettingsRenderer.Render(BuildSchema, contentWidth);
        rootHost = scroll;
        scroll.Disposed += (_, _) =>
        {
            _nowPlayingUiCallback = null;
            _beatMeterUiCallback = null;
            _posXInput = null;
            _posYInput = null;
        };
        return scroll;
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                _cfg = JsonSerializer.Deserialize<WonderSpotifyConfig>(File.ReadAllText(_cfgPath)) ?? new WonderSpotifyConfig();
                if (_cfg.PlayerEffect.Equals("Art Breath", StringComparison.OrdinalIgnoreCase)) _cfg.PlayerEffect = "Smooth Breath";
                if (_cfg.PlayerEffect.Equals("Shimmer Sweep", StringComparison.OrdinalIgnoreCase)) _cfg.PlayerEffect = "Beat Glow";
                if (_cfg.PresetName.Equals("Spotify Sleek", StringComparison.OrdinalIgnoreCase)) _cfg.PresetName = "Sleek Glass";
                if (_cfg.SourceMode.Equals("Any Media Player", StringComparison.OrdinalIgnoreCase)) _cfg.SourceMode = "All Players";
                _cfg.ActiveModules = GetActiveModules();
            }
        }
        catch { _cfg = new WonderSpotifyConfig(); }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        _eq.Dispose();
        _pfc.Dispose();
    }
}

internal enum MediaGlyph { Previous, Play, Pause, Next }

internal sealed class MediaGlyphButton : Control
{
    private readonly bool _primary;
    private bool _hover;
    private MediaGlyph _glyph;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public MediaGlyph Glyph
    {
        get => _glyph;
        set { if (_glyph != value) { _glyph = value; Invalidate(); } }
    }

    public MediaGlyphButton(MediaGlyph glyph, int width, int height, bool primary = false)
    {
        _glyph = glyph;
        _primary = primary;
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
        using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);

        if (_primary)
        {
            using var bg = new SolidBrush(_hover ? WonderTheme.AccentHover : WonderTheme.Accent);
            g.FillPath(bg, p);
        }
        else
        {
            using var bg = new SolidBrush(_hover ? WonderTheme.Surface2 : WonderTheme.Surface1);
            using var bd = new Pen(_hover ? WonderTheme.BorderHover : WonderTheme.BorderDefault, 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);
        }

        using var br = new SolidBrush(_primary ? WonderTheme.TextOnAccent : (_hover ? WonderTheme.Accent : WonderTheme.TextPrimary));
        float cx = Width * 0.5f;
        float cy = Height * 0.5f;

        switch (_glyph)
        {
            case MediaGlyph.Play:
                g.FillPolygon(br, [new PointF(cx - 4.5f, cy - 6.5f), new PointF(cx + 6.5f, cy), new PointF(cx - 4.5f, cy + 6.5f)]);
                break;
            case MediaGlyph.Pause:
                g.FillRectangle(br, cx - 5f, cy - 6f, 3.4f, 12f);
                g.FillRectangle(br, cx + 1.6f, cy - 6f, 3.4f, 12f);
                break;
            case MediaGlyph.Previous:
                g.FillRectangle(br, cx - 7f, cy - 5.5f, 2.4f, 11f);
                g.FillPolygon(br, [new PointF(cx + 6.5f, cy - 5.5f), new PointF(cx - 3.5f, cy), new PointF(cx + 6.5f, cy + 5.5f)]);
                break;
            case MediaGlyph.Next:
                g.FillPolygon(br, [new PointF(cx - 6.5f, cy - 5.5f), new PointF(cx + 3.5f, cy), new PointF(cx - 6.5f, cy + 5.5f)]);
                g.FillRectangle(br, cx + 4.6f, cy - 5.5f, 2.4f, 11f);
                break;
        }
    }
}

internal sealed class MediaSeekBar : Control
{
    private float _progress;
    private string _leftTs = "0:00", _rightTs = "--:--";
    private bool _hover;
    public event Action<float>? SeekRequested;

    public MediaSeekBar(int width, int height)
    {
        Size = new Size(width, height);
        BackColor = WonderTheme.BgCard;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    public void SetState(float progress, string leftTs, string rightTs)
    {
        _progress = Math.Clamp(progress, 0f, 1f);
        _leftTs = leftTs;
        _rightTs = rightTs;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        float trackX = 44f, trackW = MathF.Max(20f, Width - 88f);
        float frac = Math.Clamp((e.X - trackX) / trackW, 0f, 1f);
        _progress = frac;
        Invalidate();
        SeekRequested?.Invoke(frac);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        using var tsBr = new SolidBrush(WonderTheme.TextMuted);
        using var lFmt = new StringFormat { LineAlignment = StringAlignment.Center };
        using var rFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        g.DrawString(_leftTs, WonderTheme.FontMono, tsBr, new RectangleF(0, 0, 40, Height), lFmt);
        g.DrawString(_rightTs, WonderTheme.FontMono, tsBr, new RectangleF(Width - 40, 0, 40, Height), rFmt);

        float trackX = 44f;
        float trackW = MathF.Max(20f, Width - 88f);
        float barH = _hover ? 6f : 4.5f;
        float barY = (Height - barH) * 0.5f;
        var trackRect = new RectangleF(trackX, barY, trackW, barH);

        using var trkP = WonderTheme.RoundRect(trackRect, barH * 0.5f);
        using var trkBr = new SolidBrush(WonderTheme.BgInput);
        g.FillPath(trkBr, trkP);

        if (_progress > 0.002f)
        {
            float fw = MathF.Max(barH, trackW * _progress);
            using var fillP = WonderTheme.RoundRect(new RectangleF(trackX, barY, fw, barH), barH * 0.5f);
            using var fillBr = new SolidBrush(WonderTheme.Brand500);
            g.FillPath(fillBr, fillP);

            if (_hover)
            {
                using var thumbBr = new SolidBrush(WonderTheme.Brand300);
                g.FillEllipse(thumbBr, trackX + fw - 5f, Height * 0.5f - 5f, 10f, 10f);
            }
        }
    }
}

internal sealed class SpotifyNameDialog : Form
{
    private readonly TextBox _input;
    public string EnteredName => _input.Text.Trim();

    public SpotifyNameDialog(string title, string initial)
    {
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(360, 152);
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

        var boxHost = new Panel { Location = new Point(18, 48), Size = new Size(324, 36), BackColor = WonderTheme.BgInput };
        boxHost.Paint += (_, e) =>
        {
            using var p = new Pen(WonderTheme.Border, 1f);
            e.Graphics.DrawRectangle(p, 0, 0, boxHost.Width - 1, boxHost.Height - 1);
        };
        _input = new TextBox
        {
            Text = initial,
            BorderStyle = BorderStyle.None,
            BackColor = WonderTheme.BgInput,
            ForeColor = WonderTheme.TextMain,
            Font = WonderTheme.FontBody,
            Location = new Point(10, 9),
            Size = new Size(304, 20)
        };
        boxHost.Controls.Add(_input);
        Controls.Add(boxHost);

        var btnCancel = new WonderButton("Cancel", 96, 32) { Location = new Point(140, 102) };
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        var btnOk = new WonderButton("Save", 96, 32, primary: true) { Location = new Point(246, 102) };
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
        _input.SelectAll();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); }
        else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        base.OnKeyDown(e);
    }
}

internal sealed class LiveBeatMeter : Control
{
    private float _bass;
    private float _pulse;
    private bool _beatFlash;
    private float _bpm;

    public LiveBeatMeter(int width, int height)
    {
        Size = new Size(width, height);
        BackColor = WonderTheme.BgCard;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    public void UpdateLevel(float bass, float pulse, bool beatFlash, float bpm)
    {
        _bass = Math.Clamp(bass, 0f, 1f);
        _pulse = Math.Clamp(pulse, 0f, 1f);
        _beatFlash = beatFlash;
        _bpm = bpm;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var bgP = WonderTheme.RoundRect(r, WonderTheme.RadiusControl);
        using var bgBr = new SolidBrush(WonderTheme.Surface2);
        using var bdPen = new Pen(_beatFlash ? WonderTheme.Accent : WonderTheme.BorderDefault, 1f);
        g.FillPath(bgBr, bgP);
        g.DrawPath(bdPen, bgP);

        // Beat + Locked BPM indicator badge on left
        string badgeText = _bpm >= 60f ? $"BEAT  {Math.Round(_bpm):0} BPM" : "BEAT";
        float pillW = _bpm >= 60f ? 104f : 56f;
        var pillR = new RectangleF(6, 5, pillW, Height - 10);
        using var pillP = WonderTheme.RoundRect(pillR, WonderTheme.RadiusBadge);
        using var pillBr = new SolidBrush(_beatFlash ? WonderTheme.Accent : WonderTheme.AccentTint);
        g.FillPath(pillBr, pillP);
        using var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var pillTxt = new SolidBrush(_beatFlash ? WonderTheme.TextOnAccent : (_bpm >= 60f ? WonderTheme.Accent : WonderTheme.TextSecondary));
        g.DrawString(badgeText, WonderTheme.FontMicro, pillTxt, pillR, fmtC);

        // Live bass & beat bar
        float bx = pillR.Right + 10f;
        float bw = MathF.Max(20f, Width - bx - 10f);
        float bh = 6f;
        float by = (Height - bh) * 0.5f;
        var trkR = new RectangleF(bx, by, bw, bh);
        using var trkP = WonderTheme.RoundRect(trkR, WonderTheme.RadiusBadge);
        using var trkBr = new SolidBrush(WonderTheme.Surface1);
        g.FillPath(trkBr, trkP);

        float level = MathF.Max(_bass, _pulse);
        if (level > 0.01f)
        {
            float fw = MathF.Max(bh, bw * level);
            using var fillP = WonderTheme.RoundRect(new RectangleF(bx, by, fw, bh), WonderTheme.RadiusBadge);
            using var fillBr = new SolidBrush(WonderTheme.Accent);
            g.FillPath(fillBr, fillP);
        }
    }
}
