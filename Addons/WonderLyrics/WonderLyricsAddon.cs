using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderLyricsAddon;

public sealed class WonderLyricsConfig
{
    public string PresetName { get; set; } = "Floating Lyrics";
    public string PresetPlacement { get; set; } = "Center"; // Center | CenterLeft | BottomCenter | TopCenter | BottomLeft | BottomRight
    public bool HasSavedPosition { get; set; } = false;
    public int PosX { get; set; } = 0;
    public int PosY { get; set; } = 0;
    public bool HasSavedAnchor { get; set; } = false;
    public double AnchorX { get; set; } = 0;
    public double AnchorY { get; set; } = 0;

    // Display Format: Classic Scroll | Floating Lyrics
    public string DisplayMode { get; set; } = "Floating Lyrics";

    // Classic Scroll Layout & Dimensions
    public int Width { get; set; } = 540;
    public float Scale { get; set; } = 1.00f;
    public int Opacity { get; set; } = 248;
    public int VisibleLines { get; set; } = 5;             // 1 | 3 | 5 | 7
    public string FocusPosition { get; set; } = "Centered"; // Centered | Top
    public string Alignment { get; set; } = "Left";         // Left | Center | Right
    public int LineSpacing { get; set; } = 12;              // 2..34 px
    public int InnerPadding { get; set; } = 20;             // 6..36 px
    public string LayerMode { get; set; } = "Desktop Wallpaper";
    public bool LockPosition { get; set; } = true;
    public bool WordWrap { get; set; } = true;

    // Floating Lyrics Settings
    public int SkyWidth { get; set; } = 820;                // 360..1400 px
    public int SkyHeight { get; set; } = 340;               // 180..760 px
    public int SkyMaxRotation { get; set; } = 10;           // 0..25 deg
    public string SkySpread { get; set; } = "Balanced";     // Compact | Balanced | Wide Sky
    public string SkyFlow { get; set; } = "Gentle Flow";    // Organic Scatter | Gentle Flow
    public string SkyTransition { get; set; } = "Drift & Dissolve"; // Drift & Dissolve | Constellation Trail | Clear Per Line
    public string SkyEntryEffect { get; set; } = "Float Up"; // Float Up | Soft Fade | Pop
    public string SkyWordTiming { get; set; } = "Natural Syllables"; // Natural Syllables | Even Split
    public float SkyWordPace { get; set; } = 1.00f;         // 0.60..1.60 x
    public float SkyEntryDuration { get; set; } = 0.30f;    // 0.10..0.80 s
    public float SkyMotionAmount { get; set; } = 1.00f;     // 0..2 x
    public float SkyMotionSpeed { get; set; } = 1.00f;      // 0.25..2 x
    public int SkySizeVariety { get; set; } = 16;           // 0..40 %
    public bool SkyFloatMotion { get; set; } = true;
    public bool SkyGuideLine { get; set; } = true;
    public bool SkyWordBackdrop { get; set; }
    public int SkyWordBackdropOpacity { get; set; } = 90;   // 0..180
    public string FocusMode { get; set; } = "AI + Local"; // AI + Local | Local Lyrics | Audio Drop | Off
    public string FocusEffect { get; set; } = "Halo Bloom"; // Ghost Pop | Halo Bloom | Echo Ripple | Starburst | Kinetic Pop | Neon Pulse
    public string GeminiApiKey { get; set; } = "";
    public string GeminiModel { get; set; } = "gemini-3.5-flash-lite";
    public bool SkyShowGuide { get; set; } = false;
    public bool SkyFullscreen { get; set; } = false;
    public List<SkyRectZone> SkyZones { get; set; } = [];

    // Visibility & Behavior
    public string SourceMode { get; set; } = "All Players"; // All Players | Spotify Priority | Spotify Only
    public string LyricsProvider { get; set; } = "Auto (Best Synced)"; // Auto (Best Synced) | LyricsPlus | LRCLIB | NetEase | Lyrics.ovh
    public bool HideWhenIdle { get; set; } = true;
    public bool HideWhenPaused { get; set; } = false;
    public bool ShowTrackHeader { get; set; } = false;
    public bool ShowInstrumentalDots { get; set; } = false;
    public string InstrumentalDotsPosition { get; set; } = "Bottom"; // Center | Top | Bottom | Top Left | Top Right | Bottom Left | Bottom Right
    public bool ShowProgressBar { get; set; } = false;
    public int SyncOffsetMs { get; set; } = 0;              // -3000..+3000 ms (global)
    public Dictionary<string, int> SongOffsets { get; set; } = new(); // per-song timing offsets (ms)

    // Highlight & Animation
    public string HighlightStyle { get; set; } = "Bold Glow";   // Bold Glow | Karaoke Fill | Gradient Fill | Pill Highlight | Clean
    public string ScrollAnimation { get; set; } = "Smooth Spring"; // Smooth Spring | Soft Fade | Slide Up | Instant

    // Typography
    public string FontFamily { get; set; } = "Segoe UI";
    public int ActiveFontSize { get; set; } = 28;           // 14..52 px
    public int InactiveFontSize { get; set; } = 18;         // 10..34 px
    public string ActiveWeight { get; set; } = "Bold";      // Regular | SemiBold | Bold
    public bool Uppercase { get; set; } = false;
    public bool Italic { get; set; } = false;

    // Colors & Effects
    public bool DynamicArtColor { get; set; } = true;
    public string ActiveColor { get; set; } = "FFFFFF";
    public string GradientColor { get; set; } = "3BFF53";
    public string InactiveColor { get; set; } = "C8D4CE";
    public string GlowColor { get; set; } = "3BFF53";
    public int InactiveOpacityPct { get; set; } = 42;       // 15..85 %
    public bool DimPastLines { get; set; } = true;
    public bool TextGlow { get; set; } = true;
    public float GlowStrength { get; set; } = 0.90f;        // 0.2..2.0
    public bool TextShadow { get; set; } = true;

    // Card / Backdrop
    public string CardStyle { get; set; } = "None";         // None | Glass Card | Solid Card | Outline | Gradient Card | Soft Glow
    public int CardOpacity { get; set; } = 0;               // 0..245
    public int CornerRadius { get; set; } = 20;             // 0..40 px
    public int BorderWidth { get; set; } = 1;               // 0..4 px
    public string CardColor { get; set; } = "0B0F0D";
    public string CardAccent { get; set; } = "3BFF53";

    public WonderLyricsConfig Clone() => JsonSerializer.Deserialize<WonderLyricsConfig>(JsonSerializer.Serialize(this))!;
}

public sealed class WonderLyricsAddon : IWidgetAddon
{
    public string Id => "wonder-lyrics";
    public string Name => "Lyrics";
    public string Description => "Real-time synced desktop lyrics with floating words, scrolling lines, and dynamic word focus.";
    public string Version => "1.1";
    public string IconGlyph => "♪";
    public bool EnabledByDefault => false;
    public bool IsRunning => _window != null && !_window.IsDisposed;

    private static readonly Dictionary<string, Func<WonderLyricsConfig>> BuiltInPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Floating Lyrics"] = () => new WonderLyricsConfig
        {
            PresetName = "Floating Lyrics", PresetPlacement = "Center", DisplayMode = "Floating Lyrics",
            SkyWidth = 820, SkyHeight = 340, SkyMaxRotation = 10, SkySpread = "Balanced", SkyFlow = "Gentle Flow",
            SkyTransition = "Drift & Dissolve", SkyWordTiming = "Natural Syllables", SkyWordPace = 1.00f, SkySizeVariety = 16, SkyFloatMotion = true,
            Scale = 1.00f, Opacity = 252, InnerPadding = 16, HighlightStyle = "Bold Glow",
            FontFamily = "Segoe UI", ActiveFontSize = 28, ActiveWeight = "Bold", Uppercase = false, Italic = false,
            DynamicArtColor = true, ActiveColor = "FFFFFF", GradientColor = "8BE9FD", InactiveColor = "C8D4CE", GlowColor = "FFFFFF",
            DimPastLines = true, TextGlow = true, GlowStrength = 0.90f, TextShadow = true,
            CardStyle = "None", CardOpacity = 0, ShowTrackHeader = false, ShowInstrumentalDots = true, ShowProgressBar = false
        },
        ["Starlight Poetry"] = () => new WonderLyricsConfig
        {
            PresetName = "Starlight Poetry", PresetPlacement = "Center", DisplayMode = "Floating Lyrics",
            SkyWidth = 780, SkyHeight = 320, SkyMaxRotation = 13, SkySpread = "Wide Sky", SkyFlow = "Organic Scatter",
            SkyTransition = "Constellation Trail", SkyWordTiming = "Natural Syllables", SkyWordPace = 0.95f, SkySizeVariety = 22, SkyFloatMotion = true,
            Scale = 1.00f, Opacity = 255, InnerPadding = 16, HighlightStyle = "Gradient Fill",
            FontFamily = "Georgia", ActiveFontSize = 29, ActiveWeight = "Regular", Uppercase = false, Italic = true,
            DynamicArtColor = false, ActiveColor = "FAF3E8", GradientColor = "FFD166", InactiveColor = "D6C7B2", GlowColor = "FFD166",
            DimPastLines = true, TextGlow = true, GlowStrength = 0.75f, TextShadow = true,
            CardStyle = "None", CardOpacity = 0, ShowTrackHeader = false, ShowInstrumentalDots = true, ShowProgressBar = false
        },
        ["Neon Skyfall"] = () => new WonderLyricsConfig
        {
            PresetName = "Neon Skyfall", PresetPlacement = "Center", DisplayMode = "Floating Lyrics",
            SkyWidth = 860, SkyHeight = 360, SkyMaxRotation = 8, SkySpread = "Wide Sky", SkyFlow = "Organic Scatter",
            SkyTransition = "Drift & Dissolve", SkyWordTiming = "Natural Syllables", SkyWordPace = 1.05f, SkySizeVariety = 18, SkyFloatMotion = true,
            Scale = 1.00f, Opacity = 255, InnerPadding = 16, HighlightStyle = "Gradient Fill",
            FontFamily = "Segoe UI", ActiveFontSize = 26, ActiveWeight = "Bold", Uppercase = true, Italic = false,
            DynamicArtColor = false, ActiveColor = "3BFF53", GradientColor = "38BDF8", InactiveColor = "7BA886", GlowColor = "3BFF53",
            DimPastLines = true, TextGlow = true, GlowStrength = 1.35f, TextShadow = true,
            CardStyle = "None", CardOpacity = 0, ShowTrackHeader = false, ShowInstrumentalDots = true, ShowProgressBar = false
        },
        ["Apple Music"] = () => new WonderLyricsConfig
        {
            PresetName = "Apple Music", PresetPlacement = "CenterLeft", DisplayMode = "Classic Scroll",
            Width = 540, Scale = 1.00f, Opacity = 248, VisibleLines = 5, FocusPosition = "Centered", Alignment = "Left",
            LineSpacing = 14, InnerPadding = 22, HighlightStyle = "Bold Glow", ScrollAnimation = "Smooth Spring",
            FontFamily = "Segoe UI", ActiveFontSize = 26, InactiveFontSize = 18, ActiveWeight = "Bold", Uppercase = false, Italic = false,
            DynamicArtColor = true, ActiveColor = "FFFFFF", GradientColor = "8BE9FD", InactiveColor = "CBD5E1", GlowColor = "FFFFFF",
            InactiveOpacityPct = 40, DimPastLines = true, TextGlow = true, GlowStrength = 0.70f, TextShadow = true,
            CardStyle = "Glass Card", CardOpacity = 155, CornerRadius = 22, BorderWidth = 1, CardColor = "0B0F14", CardAccent = "3BFF53",
            ShowTrackHeader = true, ShowInstrumentalDots = true, ShowProgressBar = false
        },
        ["Spotify Clean"] = () => new WonderLyricsConfig
        {
            PresetName = "Spotify Clean", PresetPlacement = "BottomCenter", DisplayMode = "Classic Scroll",
            Width = 600, Scale = 1.00f, Opacity = 250, VisibleLines = 5, FocusPosition = "Centered", Alignment = "Center",
            LineSpacing = 12, InnerPadding = 20, HighlightStyle = "Bold Glow", ScrollAnimation = "Smooth Spring",
            FontFamily = "Segoe UI", ActiveFontSize = 24, InactiveFontSize = 16, ActiveWeight = "Bold", Uppercase = false, Italic = false,
            DynamicArtColor = true, ActiveColor = "FFFFFF", GradientColor = "1DB954", InactiveColor = "B3C2B8", GlowColor = "1DB954",
            InactiveOpacityPct = 44, DimPastLines = true, TextGlow = true, GlowStrength = 0.90f, TextShadow = true,
            CardStyle = "Glass Card", CardOpacity = 185, CornerRadius = 20, BorderWidth = 1, CardColor = "090E0B", CardAccent = "1DB954",
            ShowTrackHeader = true, ShowInstrumentalDots = true, ShowProgressBar = true
        },
        ["Karaoke Glow"] = () => new WonderLyricsConfig
        {
            PresetName = "Karaoke Glow", PresetPlacement = "BottomCenter", DisplayMode = "Classic Scroll",
            Width = 660, Scale = 1.00f, Opacity = 255, VisibleLines = 3, FocusPosition = "Centered", Alignment = "Center",
            LineSpacing = 14, InnerPadding = 18, HighlightStyle = "Karaoke Fill", ScrollAnimation = "Smooth Spring",
            FontFamily = "Segoe UI", ActiveFontSize = 28, InactiveFontSize = 17, ActiveWeight = "Bold", Uppercase = false, Italic = false,
            DynamicArtColor = false, ActiveColor = "3BFF53", GradientColor = "38BDF8", InactiveColor = "D1E3D8", GlowColor = "3BFF53",
            InactiveOpacityPct = 42, DimPastLines = true, TextGlow = true, GlowStrength = 1.15f, TextShadow = true,
            CardStyle = "Glass Card", CardOpacity = 160, CornerRadius = 22, BorderWidth = 1, CardColor = "070C0A", CardAccent = "3BFF53",
            ShowTrackHeader = false, ShowInstrumentalDots = true, ShowProgressBar = true
        },
        ["Floating Minimal"] = () => new WonderLyricsConfig
        {
            PresetName = "Floating Minimal", PresetPlacement = "BottomCenter", DisplayMode = "Classic Scroll",
            Width = 680, Scale = 1.00f, Opacity = 255, VisibleLines = 3, FocusPosition = "Centered", Alignment = "Center",
            LineSpacing = 10, InnerPadding = 14, HighlightStyle = "Clean", ScrollAnimation = "Smooth Spring",
            FontFamily = "Segoe UI Semibold", ActiveFontSize = 26, InactiveFontSize = 16, ActiveWeight = "SemiBold", Uppercase = false, Italic = false,
            DynamicArtColor = false, ActiveColor = "FFFFFF", GradientColor = "FFFFFF", InactiveColor = "E2E8F0", GlowColor = "000000",
            InactiveOpacityPct = 45, DimPastLines = true, TextGlow = false, GlowStrength = 0.50f, TextShadow = true,
            CardStyle = "None", CardOpacity = 0, CornerRadius = 16, BorderWidth = 0, CardColor = "000000", CardAccent = "FFFFFF",
            ShowTrackHeader = false, ShowInstrumentalDots = true, ShowProgressBar = false
        },
        ["Single-Line Subtitle"] = () => new WonderLyricsConfig
        {
            PresetName = "Single-Line Subtitle", PresetPlacement = "BottomCenter", DisplayMode = "Classic Scroll",
            Width = 760, Scale = 1.00f, Opacity = 255, VisibleLines = 1, FocusPosition = "Centered", Alignment = "Center",
            LineSpacing = 8, InnerPadding = 14, HighlightStyle = "Karaoke Fill", ScrollAnimation = "Soft Fade",
            FontFamily = "Segoe UI", ActiveFontSize = 24, InactiveFontSize = 16, ActiveWeight = "Bold", Uppercase = false, Italic = false,
            DynamicArtColor = false, ActiveColor = "FFFFFF", GradientColor = "FDE047", InactiveColor = "CBD5E1", GlowColor = "000000",
            InactiveOpacityPct = 55, DimPastLines = false, TextGlow = false, GlowStrength = 0.40f, TextShadow = true,
            CardStyle = "Solid Card", CardOpacity = 165, CornerRadius = 14, BorderWidth = 0, CardColor = "0A0A0C", CardAccent = "3BFF53",
            ShowTrackHeader = false, ShowInstrumentalDots = true, ShowProgressBar = false
        },
        ["Neon Cyber"] = () => new WonderLyricsConfig
        {
            PresetName = "Neon Cyber", PresetPlacement = "Center", DisplayMode = "Classic Scroll",
            Width = 600, Scale = 1.00f, Opacity = 252, VisibleLines = 5, FocusPosition = "Centered", Alignment = "Center",
            LineSpacing = 12, InnerPadding = 20, HighlightStyle = "Bold Glow", ScrollAnimation = "Slide Up",
            FontFamily = "Segoe UI", ActiveFontSize = 24, InactiveFontSize = 15, ActiveWeight = "Bold", Uppercase = true, Italic = false,
            DynamicArtColor = false, ActiveColor = "3BFF53", GradientColor = "00F0FF", InactiveColor = "7BA886", GlowColor = "3BFF53",
            InactiveOpacityPct = 42, DimPastLines = true, TextGlow = true, GlowStrength = 1.45f, TextShadow = true,
            CardStyle = "Glass Card", CardOpacity = 190, CornerRadius = 14, BorderWidth = 2, CardColor = "060C08", CardAccent = "3BFF53",
            ShowTrackHeader = true, ShowInstrumentalDots = true, ShowProgressBar = true
        },
        ["Editorial Serif"] = () => new WonderLyricsConfig
        {
            PresetName = "Editorial Serif", PresetPlacement = "CenterLeft", DisplayMode = "Classic Scroll",
            Width = 560, Scale = 1.00f, Opacity = 255, VisibleLines = 5, FocusPosition = "Centered", Alignment = "Left",
            LineSpacing = 14, InnerPadding = 16, HighlightStyle = "Clean", ScrollAnimation = "Soft Fade",
            FontFamily = "Georgia", ActiveFontSize = 26, InactiveFontSize = 17, ActiveWeight = "Regular", Uppercase = false, Italic = true,
            DynamicArtColor = false, ActiveColor = "FAF3E8", GradientColor = "E9C46A", InactiveColor = "D6C7B2", GlowColor = "000000",
            InactiveOpacityPct = 46, DimPastLines = true, TextGlow = false, GlowStrength = 0.40f, TextShadow = true,
            CardStyle = "None", CardOpacity = 0, CornerRadius = 16, BorderWidth = 0, CardColor = "0F0D0B", CardAccent = "E9C46A",
            ShowTrackHeader = true, ShowInstrumentalDots = true, ShowProgressBar = false
        },
        ["Typewriter Mono"] = () => new WonderLyricsConfig
        {
            PresetName = "Typewriter Mono", PresetPlacement = "BottomLeft", DisplayMode = "Classic Scroll",
            Width = 580, Scale = 1.00f, Opacity = 248, VisibleLines = 5, FocusPosition = "Top", Alignment = "Left",
            LineSpacing = 10, InnerPadding = 18, HighlightStyle = "Pill Highlight", ScrollAnimation = "Instant",
            FontFamily = "Consolas", ActiveFontSize = 19, InactiveFontSize = 14, ActiveWeight = "Bold", Uppercase = false, Italic = false,
            DynamicArtColor = false, ActiveColor = "3BFF53", GradientColor = "3BFF53", InactiveColor = "82A88B", GlowColor = "3BFF53",
            InactiveOpacityPct = 50, DimPastLines = true, TextGlow = true, GlowStrength = 0.65f, TextShadow = false,
            CardStyle = "Outline", CardOpacity = 185, CornerRadius = 4, BorderWidth = 1, CardColor = "060B07", CardAccent = "237A32",
            ShowTrackHeader = true, ShowInstrumentalDots = true, ShowProgressBar = true
        },
        ["Sunset Gradient"] = () => new WonderLyricsConfig
        {
            PresetName = "Sunset Gradient", PresetPlacement = "Center", DisplayMode = "Classic Scroll",
            Width = 620, Scale = 1.00f, Opacity = 252, VisibleLines = 5, FocusPosition = "Centered", Alignment = "Center",
            LineSpacing = 13, InnerPadding = 22, HighlightStyle = "Gradient Fill", ScrollAnimation = "Smooth Spring",
            FontFamily = "Segoe UI", ActiveFontSize = 27, InactiveFontSize = 17, ActiveWeight = "Bold", Uppercase = false, Italic = false,
            DynamicArtColor = false, ActiveColor = "FFD166", GradientColor = "FF5E5B", InactiveColor = "FDE2C8", GlowColor = "FF5E5B",
            InactiveOpacityPct = 42, DimPastLines = true, TextGlow = true, GlowStrength = 1.15f, TextShadow = true,
            CardStyle = "Soft Glow", CardOpacity = 155, CornerRadius = 24, BorderWidth = 0, CardColor = "1F0D14", CardAccent = "FF5E5B",
            ShowTrackHeader = true, ShowInstrumentalDots = true, ShowProgressBar = false
        }
    };

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private string _customPresetsDir = "";
    private WonderLyricsConfig _cfg = new();
    private readonly Dictionary<string, WonderLyricsConfig> _customPresets = new(StringComparer.OrdinalIgnoreCase);

    // Shared custom fonts from Config\Fonts\ (same folder Clock downloads Google Fonts into!)
    private readonly PrivateFontCollection _pfc = new();
    private readonly Dictionary<string, FontFamily> _customFonts = new(StringComparer.OrdinalIgnoreCase);

    private LayeredWidgetWindow? _window;
    private LyricsMediaReader? _reader;
    private LyricsProvider? _provider;
    private SkyBeatReactor? _beatReactor;
    private readonly SkyLyricsEngine _skyEngine = new();
    private System.Windows.Forms.Timer? _uiTimer;

    private readonly object _snapLock = new();
    private LyricsMediaSnapshot _snapshot = new();
    private TrackLyrics _lyrics = new();
    private string _lastTrackKey = "";
    private double _monoPosSec;
    private long _monoClockTs = Stopwatch.GetTimestamp();
    private bool _monoPlaying;
    private CancellationTokenSource? _fetchCts;
    private Color _dynamicAccent = WonderTheme.Brand500;
    private bool _previewMode;
    private long _previewStartTs;

    private float _smoothScrollIdx;
    private int _lastActiveIdx = -1;
    private int _waitSkipLineIdx = -1;
    private long _lineChangedTs;
    private long _lastFrameTs;
    private int _lastWinW, _lastWinH;
    private float _visProgress = 1f;
    private string _lastStaticRenderKey = "";
    private Label? _liveStatusLbl;
    private Label? _liveProviderLbl;
    private Label? _liveFocusLbl;
    private Label? _songOffsetLbl;
    private WonderSlider? _songOffsetSlider;
    private string _shownOffsetTrackKey = "";

    private (string Text, Color Color) FormatActiveSource(TrackLyrics lyrics, bool hasSession)
    {
        if (_previewMode)
            return ("Currently using: Preview Demo", WonderTheme.Brand400);
        if (!hasSession)
            return ("Currently using: Waiting for music...", WonderTheme.TextMuted);
        if (string.IsNullOrWhiteSpace(lyrics.StatusNote) || lyrics.StatusNote == "Fetching lyrics...")
            return ("Currently using: Searching providers...", WonderTheme.TextMuted);
        Color col = (lyrics.IsSynced || lyrics.IsInstrumental) ? WonderTheme.Brand400 : WonderTheme.TextMuted;
        return ($"Currently using: {lyrics.StatusNote}", col);
    }

    private int GetCurrentSongOffsetMs()
    {
        if (string.IsNullOrEmpty(_lastTrackKey) || _cfg.SongOffsets == null) return 0;
        return _cfg.SongOffsets.TryGetValue(_lastTrackKey, out int ms) ? ms : 0;
    }

    private void SetCurrentSongOffsetMs(int ms)
    {
        if (string.IsNullOrEmpty(_lastTrackKey)) return;
        ms = Math.Clamp((int)Math.Round(ms / 50.0) * 50, -15000, 15000);
        _cfg.SongOffsets ??= new();
        if (ms == 0) _cfg.SongOffsets.Remove(_lastTrackKey);
        else _cfg.SongOffsets[_lastTrackKey] = ms;
        _lastStaticRenderKey = "";
        if (_window != null && !_window.IsDisposed && _visProgress > 0f)
            _window.Redraw();
    }

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_lyrics.json");
        _customPresetsDir = Path.Combine(host.ConfigDirectory, "LyricsPresets");
        try { Directory.CreateDirectory(_customPresetsDir); } catch { }
        _provider = new LyricsProvider(host.ConfigDirectory);
        LoadSharedCustomFonts(Path.Combine(host.ConfigDirectory, "Fonts"));
        LoadCustomPresets();
        LoadConfig();
    }

    private void LoadSharedCustomFonts(string fontsDir)
    {
        if (!Directory.Exists(fontsDir)) return;
        foreach (var file in Directory.GetFiles(fontsDir, "*.ttf").Concat(Directory.GetFiles(fontsDir, "*.otf")))
        {
            try { _pfc.AddFontFile(file); } catch { }
        }
        foreach (var fam in _pfc.Families)
            _customFonts[fam.Name] = fam;
    }

    private void LoadCustomPresets()
    {
        _customPresets.Clear();
        if (!Directory.Exists(_customPresetsDir)) return;
        foreach (var f in Directory.GetFiles(_customPresetsDir, "*.wwl"))
        {
            try
            {
                var p = JsonSerializer.Deserialize<WonderLyricsConfig>(File.ReadAllText(f));
                if (p != null && !string.IsNullOrWhiteSpace(p.PresetName))
                    _customPresets[p.PresetName] = p;
            }
            catch { }
        }
    }

    public void Start()
    {
        if (IsRunning) return;

        var (w, h) = ComputeWindowSize();
        var (x, y) = ResolveInitialPosition(w, h);
        _lastWinW = w;
        _lastWinH = h;

        _window = new LayeredWidgetWindow("Wonder Widgets - Lyrics", x, y, w, h)
        {
            LayerMode = _cfg.LayerMode,
            LockPosition = _cfg.LockPosition,
            MasterOpacity = (byte)Math.Clamp(_cfg.Opacity, 40, 255)
        };
        _window.RenderFrameDirty = OnRenderDirty;
        _window.PositionChanged += (nx, ny) =>
        {
            _cfg.HasSavedPosition = true;
            _cfg.PosX = nx;
            _cfg.PosY = ny;
            var scr = Screen.FromPoint(new Point(nx + _lastWinW / 2, ny + _lastWinH / 2)).Bounds;
            _cfg.HasSavedAnchor = true;
            _cfg.AnchorX = (nx + _lastWinW * 0.5 - scr.Left) / Math.Max(1, scr.Width);
            _cfg.AnchorY = (ny + _lastWinH * 0.5 - scr.Top) / Math.Max(1, scr.Height);
            SaveConfig();
        };
        _window.DisplaySettingsChanged += () => RepositionAndRedraw(reapplyLayer: true);
        _window.Show();
        _window.ApplyLayerMode(x, y, w, h);

        _reader = new LyricsMediaReader();
        _reader.SetSourceMode(_cfg.SourceMode);
        _reader.SnapshotUpdated += OnSnapshotUpdated;
        _reader.Start();

        _beatReactor = new SkyBeatReactor();

        _lastFrameTs = Stopwatch.GetTimestamp();
        _lastStaticRenderKey = "";
        _uiTimer = new System.Windows.Forms.Timer { Interval = 200 };
        _uiTimer.Tick += OnFrameTick;
        _uiTimer.Start();
    }

    public void Stop()
    {
        _previewMode = false;
        _waitSkipLineIdx = -1;
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        _fetchCts = null;

        if (_uiTimer != null)
        {
            _uiTimer.Stop();
            _uiTimer.Dispose();
            _uiTimer = null;
        }
        if (_beatReactor != null)
        {
            _beatReactor.Stop();
            _beatReactor.Dispose();
            _beatReactor = null;
        }
        if (_reader != null)
        {
            _reader.SnapshotUpdated -= OnSnapshotUpdated;
            _reader.Stop();
            _reader.Dispose();
            _reader = null;
        }
        if (_window != null)
        {
            try { _window.Close(); _window.Dispose(); } catch { }
            _window = null;
        }
        _skyEngine.InvalidateLayout();
        _skyEngine.Dispose();
    }

    private void OnSnapshotUpdated(LyricsMediaSnapshot snap)
    {
        bool trackChanged = false;
        byte[]? newThumb = null;
        long nowTs = Stopwatch.GetTimestamp();
        lock (_snapLock)
        {
            double dtSince = (nowTs - _monoClockTs) / (double)Stopwatch.Frequency;
            double predicted = _monoPosSec + (_monoPlaying ? Math.Clamp(dtSince, 0, 10) : 0);
            double snapPos = snap.HasSession ? snap.LivePosition(0).TotalSeconds : 0;

            _snapshot = snap;
            if (snap.HasSession && !snap.TrackKey.Equals(_lastTrackKey, StringComparison.Ordinal))
            {
                _lastTrackKey = snap.TrackKey;
                _monoPosSec = snapPos;
                _monoClockTs = nowTs;
                _monoPlaying = snap.IsPlaying;
                _waitSkipLineIdx = -1;
                trackChanged = true;
                newThumb = snap.ThumbnailBytes;
            }
            else if (!snap.HasSession && !string.IsNullOrEmpty(_lastTrackKey))
            {
                _lastTrackKey = "";
                _monoPosSec = 0;
                _monoClockTs = nowTs;
                _monoPlaying = false;
                _waitSkipLineIdx = -1;
                _lyrics = new TrackLyrics { StatusNote = "Nothing playing" };
            }
            else if (snap.HasSession)
            {
                if (Math.Abs(snapPos - predicted) > 0.70)
                {
                    // Genuine seek or skip
                    _monoPosSec = snapPos;
                    _waitSkipLineIdx = -1;
                }
                else if (snap.IsPlaying)
                {
                    // Strictly monotonic phase correction: never jump backward on SMTC poll jitter!
                    double diff = snapPos - predicted;
                    _monoPosSec = diff > 0 ? predicted + diff * 0.14 : predicted;
                }
                else
                {
                    _monoPosSec = predicted;
                }
                _monoClockTs = nowTs;
                _monoPlaying = snap.IsPlaying;
            }
        }

        if (trackChanged)
        {
            _skyEngine.InvalidateLayout();
            if (newThumb != null)
                _dynamicAccent = LyricsMediaReader.ExtractVibrantAccent(newThumb, WonderTheme.FromHex(_cfg.ActiveColor, 255));
            else
                _dynamicAccent = WonderTheme.FromHex(_cfg.ActiveColor, 255);

            _ = LoadLyricsForTrackAsync(snap);
        }
    }

    private async Task LoadLyricsForTrackAsync(LyricsMediaSnapshot snap)
    {
        var prevCts = _fetchCts;
        var cts = new CancellationTokenSource();
        _fetchCts = cts;
        if (prevCts != null)
        {
            try { prevCts.Cancel(); } catch { }
            try { prevCts.Dispose(); } catch { }
        }

        lock (_snapLock)
        {
            _lyrics = new TrackLyrics { Title = snap.Title, Artist = snap.Artist, StatusNote = "Fetching lyrics..." };
        }

        if (_provider == null) return;
        try
        {
            var fetched = await _provider.FetchLyricsAsync(
                snap.Title, snap.Artist, snap.Album, snap.Duration.TotalSeconds,
                cts.Token, _cfg.LyricsProvider).ConfigureAwait(false);
            if (cts.IsCancellationRequested) return;

            // Step 1: Instant local lyric focus pre-analysis if not already cached
            bool needsLocal = fetched.Lines.Count > 0 && (fetched.FocusWords == null || fetched.FocusWords.Count == 0);
            if (needsLocal)
            {
                fetched.FocusWords = LyricsFocusAnalyzer.AnalyzeLocal(fetched);
                fetched.FocusSource = "Local";
            }
            if (string.IsNullOrWhiteSpace(fetched.FocusSummary) && fetched.Lines.Count > 0)
                fetched.FocusSummary = LyricsFocusAnalyzer.BuildFocusPreview(fetched, fetched.FocusSource == "AI" ? "Gemini AI" : "Local");

            lock (_snapLock)
            {
                if (_lastTrackKey == snap.TrackKey)
                {
                    bool wasEmpty = _lyrics.Lines.Count == 0;
                    _lyrics = fetched;
                    _skyEngine.InvalidateLayout();

                    // If lyrics arrived mid-line while the song is already playing, keep showing the music emblem
                    // and enter smoothly on the next line instead of popping in halfway through a line
                    if (wasEmpty && fetched.Lines.Count > 1 && _monoPlaying)
                    {
                        double dtSince = (Stopwatch.GetTimestamp() - _monoClockTs) / (double)Stopwatch.Frequency;
                        int totalOffsetMs = _cfg.SyncOffsetMs + GetCurrentSongOffsetMs();
                        double curPos = _monoPosSec + Math.Clamp(dtSince, 0, 30) + totalOffsetMs / 1000.0;
                        double dur = _snapshot.Duration.TotalSeconds;
                        int curIdx = FindActiveLineIndex(fetched, curPos, dur);
                        if (curIdx >= 0 && curIdx + 1 < fetched.Lines.Count)
                        {
                            double lineStart = fetched.IsSynced
                                ? fetched.Lines[curIdx].TimeSec
                                : (dur > 1 ? curIdx * (dur / fetched.Lines.Count) : 0);
                            if (curPos > lineStart + 0.65)
                                _waitSkipLineIdx = curIdx;
                        }
                    }
                }
            }

            // Step 2: Optional Gemini AI pre-analysis (runs once per song and caches permanently!)
            bool wantAi = _cfg.FocusMode == "AI + Local"
                       && !string.IsNullOrWhiteSpace(_cfg.GeminiApiKey)
                       && fetched.Lines.Count > 0
                       && !fetched.FocusSource.Equals("AI", StringComparison.OrdinalIgnoreCase);

            if (wantAi)
            {
                var (aiFocus, diag) = await LyricsFocusAnalyzer.AnalyzeWithGeminiAsync(fetched, _cfg.GeminiApiKey, _cfg.GeminiModel, cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested)
                {
                    if (aiFocus is { Count: > 0 })
                    {
                        fetched.FocusWords = aiFocus;
                        fetched.FocusSource = "AI";
                        fetched.FocusSummary = LyricsFocusAnalyzer.BuildFocusPreview(fetched, diag);
                        await _provider.SaveToCacheAsync(snap.Title, snap.Artist, fetched, _cfg.LyricsProvider, cts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        fetched.FocusSummary = $"{LyricsFocusAnalyzer.BuildFocusPreview(fetched, $"Local ({diag})")}";
                    }
                    lock (_snapLock)
                    {
                        if (_lastTrackKey == snap.TrackKey)
                        {
                            _lyrics = fetched;
                            _skyEngine.InvalidateLayout();
                        }
                    }
                }
            }
            else if (needsLocal && fetched.Lines.Count > 0)
            {
                await _provider.SaveToCacheAsync(snap.Title, snap.Artist, fetched, _cfg.LyricsProvider, cts.Token).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private (TrackLyrics Lyrics, double PosSec, double DurSec, bool IsPlaying, bool HasSession, string Title, string Artist) GetLiveState()
    {
        if (_previewMode)
        {
            double elapsed = (Stopwatch.GetTimestamp() - _previewStartTs) / (double)Stopwatch.Frequency;
            double loopPos = elapsed % 28.5;
            var demo = LyricsProvider.CreateDemoLyrics();
            demo.FocusWords = LyricsFocusAnalyzer.AnalyzeLocal(demo);
            return (demo, loopPos, 28.5, true, true, demo.Title, demo.Artist);
        }

        lock (_snapLock)
        {
            var snap = _snapshot;
            double pos = 0;
            if (snap.HasSession)
            {
                double dtSince = (Stopwatch.GetTimestamp() - _monoClockTs) / (double)Stopwatch.Frequency;
                int totalOffsetMs = _cfg.SyncOffsetMs + GetCurrentSongOffsetMs();
                pos = _monoPosSec + (_monoPlaying ? Math.Clamp(dtSince, 0, 30) : 0) + totalOffsetMs / 1000.0;
                if (snap.Duration.TotalSeconds > 1)
                    pos = Math.Clamp(pos, 0, snap.Duration.TotalSeconds);
                else
                    pos = Math.Max(0, pos);
            }
            return (_lyrics, pos, snap.Duration.TotalSeconds, snap.IsPlaying, snap.HasSession, snap.Title, snap.Artist);
        }
    }

    private void OnFrameTick(object? sender, EventArgs e)
    {
        if (_window == null || _window.IsDisposed) return;

        long nowTs = Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((nowTs - _lastFrameTs) / (double)Stopwatch.Frequency), 0.004f, 0.1f);
        _lastFrameTs = nowTs;

        var (lyrics, posSec, durSec, isPlaying, hasSession, title, artist) = GetLiveState();

        if (_liveStatusLbl != null && !_liveStatusLbl.IsDisposed)
        {
            string st = _previewMode
                ? "●  Preview active"
                : hasSession
                    ? $"●  {title}{(string.IsNullOrWhiteSpace(artist) ? "" : $" — {artist}")}   •   {(string.IsNullOrWhiteSpace(lyrics.StatusNote) ? "Ready" : lyrics.StatusNote)}"
                    : "●  Waiting for music...";
            if (_liveStatusLbl.Text != st) _liveStatusLbl.Text = st;
        }

        if (_liveProviderLbl != null && !_liveProviderLbl.IsDisposed)
        {
            var (provText, provColor) = FormatActiveSource(lyrics, hasSession);
            if (_liveProviderLbl.Text != provText) _liveProviderLbl.Text = provText;
            if (_liveProviderLbl.ForeColor != provColor) _liveProviderLbl.ForeColor = provColor;
        }

        if (_liveFocusLbl != null && !_liveFocusLbl.IsDisposed)
        {
            string fs = !hasSession
                ? "Focused words: play a song to see analyzed focus words"
                : string.IsNullOrWhiteSpace(lyrics.FocusSummary)
                    ? LyricsFocusAnalyzer.BuildFocusPreview(lyrics, lyrics.FocusSource == "AI" ? "Gemini AI" : "Local")
                    : lyrics.FocusSummary;
            if (_liveFocusLbl.Text != fs) _liveFocusLbl.Text = fs;
        }

        if (_songOffsetLbl != null && !_songOffsetLbl.IsDisposed && _songOffsetSlider != null && !_songOffsetSlider.IsDisposed)
        {
            string curKey = hasSession ? _lastTrackKey : "";
            if (!curKey.Equals(_shownOffsetTrackKey, StringComparison.Ordinal))
            {
                _shownOffsetTrackKey = curKey;
                _songOffsetLbl.Text = hasSession
                    ? $"This Song Offset — {title}{(string.IsNullOrWhiteSpace(artist) ? "" : $" ({artist})")}"
                    : "This Song Offset (play a song to save per-song timing)";
                _songOffsetSlider.Value = hasSession ? GetCurrentSongOffsetMs() : 0;
            }
        }

        bool needAudioDrop = isPlaying && _cfg.FocusMode == "Audio Drop";
        if (needAudioDrop) _beatReactor?.Start();
        else _beatReactor?.Stop();

        bool shouldHide = !_previewMode && ((!hasSession && _cfg.HideWhenIdle) || (hasSession && !isPlaying && _cfg.HideWhenPaused));
        float targetVis = shouldHide ? 0f : 1f;
        if (_visProgress < targetVis)
            _visProgress = MathF.Min(targetVis, _visProgress + dt / 0.40f);
        else if (_visProgress > targetVis)
            _visProgress = MathF.Max(targetVis, _visProgress - dt / 0.45f);
        float easedVis = _visProgress * _visProgress * (3f - 2f * _visProgress);
        bool visTransitioning = _visProgress > 0f && _visProgress < 1f;

        if (_visProgress <= 0f)
        {
            if (_window.MasterOpacity != 0)
            {
                _window.MasterOpacity = 0;
                _window.Redraw();
                _lastStaticRenderKey = "";
            }
            if (_uiTimer != null && _uiTimer.Interval != 900) _uiTimer.Interval = 900;
            return;
        }

        int activeIdx = FindActiveLineIndex(lyrics, posSec, durSec);
        if (_waitSkipLineIdx >= 0 && activeIdx != _waitSkipLineIdx)
            _waitSkipLineIdx = -1;
        if (activeIdx != _lastActiveIdx)
        {
            _lastActiveIdx = activeIdx;
            _lineChangedTs = nowTs;
            if (_cfg.ScrollAnimation == "Instant")
                _smoothScrollIdx = activeIdx;
        }

        if (_cfg.ScrollAnimation == "Instant")
            _smoothScrollIdx = activeIdx;
        else
        {
            float speed = _cfg.ScrollAnimation == "Slide Up" ? 14f : 9.5f;
            float alpha = 1f - MathF.Exp(-speed * dt);
            _smoothScrollIdx += (activeIdx - _smoothScrollIdx) * alpha;
            if (MathF.Abs(activeIdx - _smoothScrollIdx) < 0.002f)
                _smoothScrollIdx = activeIdx;
        }

        bool needsFast = isPlaying || visTransitioning || MathF.Abs(activeIdx - _smoothScrollIdx) > 0.005f || _previewMode;
        bool isSkyMode = _cfg.DisplayMode == "Floating Lyrics";
        bool isLargeSky = isSkyMode && (_cfg.SkyFullscreen || _lastWinW * _lastWinH > 800_000);
        int targetInterval = visTransitioning
            ? 16
            : needsFast
                ? (isLargeSky ? 25 : 16)
                : 500;
        if (_uiTimer != null && _uiTimer.Interval != targetInterval)
            _uiTimer.Interval = targetInterval;

        _window.MasterOpacity = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(_cfg.Opacity, 40, 255) * easedVis), 0, 255);

        if (!needsFast)
        {
            string staticKey = $"{_lastTrackKey}|{activeIdx}|{lyrics.Lines.Count}|{_window.MasterOpacity}|{_cfg.DisplayMode}|{_cfg.SkyShowGuide}";
            if (staticKey.Equals(_lastStaticRenderKey, StringComparison.Ordinal))
                return;
            _lastStaticRenderKey = staticKey;
        }
        else
        {
            _lastStaticRenderKey = "";
        }

        _window.Redraw();
    }

    private static int FindActiveLineIndex(TrackLyrics lyrics, double posSec, double durSec)
    {
        int n = lyrics.Lines.Count;
        if (n == 0) return -1;
        if (!lyrics.IsSynced)
            return durSec > 1 ? Math.Clamp((int)Math.Floor((posSec / durSec) * n), 0, n - 1) : 0;

        int active = -1;
        for (int i = 0; i < n; i++)
        {
            if (lyrics.Lines[i].TimeSec <= posSec) active = i;
            else break;
        }
        return active;
    }

    private (int W, int H) ComputeWindowSize()
    {
        float sc = Math.Clamp(_cfg.Scale, 0.70f, 1.60f);
        if (_cfg.DisplayMode == "Floating Lyrics")
        {
            if (_cfg.SkyFullscreen)
            {
                var scr = Screen.PrimaryScreen!.Bounds;
                return (scr.Width, scr.Height);
            }
            int sw = Math.Max(340, _cfg.SkyWidth) + 32;
            int sh = Math.Max(160, _cfg.SkyHeight) + (_cfg.ShowTrackHeader ? 34 : 0) + (_cfg.ShowProgressBar ? 18 : 0) + 32;
            return ((int)MathF.Round(sw * sc), (int)MathF.Round(sh * sc));
        }

        int lines = Math.Clamp(_cfg.VisibleLines, 1, 7);
        int actH = (int)MathF.Ceiling(_cfg.ActiveFontSize * (_cfg.WordWrap ? 2.15f : 1.45f));
        int inactH = (int)MathF.Ceiling(_cfg.InactiveFontSize * (_cfg.WordWrap ? 1.75f : 1.35f));
        int headerH = _cfg.ShowTrackHeader ? 30 : 0;
        int progH = _cfg.ShowProgressBar ? 14 : 0;
        int bodyH = actH + Math.Max(0, lines - 1) * (inactH + _cfg.LineSpacing);
        int logicalH = _cfg.InnerPadding * 2 + headerH + bodyH + progH + 24;
        int logicalW = Math.Clamp(_cfg.Width, 260, 1150) + 24;
        return (Math.Max(220, (int)MathF.Round(logicalW * sc)), Math.Max(74, (int)MathF.Round(logicalH * sc)));
    }

    private (int X, int Y) ResolveInitialPosition(int w, int h)
    {
        var scr = Screen.PrimaryScreen!.Bounds;
        if (_cfg.DisplayMode == "Floating Lyrics" && _cfg.SkyFullscreen)
            return (scr.Left, scr.Top);
        if (_cfg.HasSavedAnchor)
        {
            int ax = (int)Math.Round(scr.Left + _cfg.AnchorX * scr.Width - w * 0.5);
            int ay = (int)Math.Round(scr.Top + _cfg.AnchorY * scr.Height - h * 0.5);
            return (Math.Clamp(ax, scr.Left - w / 2, scr.Right - w / 2), Math.Clamp(ay, scr.Top - h / 2, scr.Bottom - h / 2));
        }
        if (_cfg.HasSavedPosition) return (_cfg.PosX, _cfg.PosY);

        var wa = Screen.PrimaryScreen!.WorkingArea;
        return _cfg.PresetPlacement switch
        {
            "Center"      => (wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2),
            "CenterLeft"  => (wa.Left + 44, wa.Top + (wa.Height - h) / 2),
            "TopCenter"   => (wa.Left + (wa.Width - w) / 2, wa.Top + 36),
            "BottomLeft"  => (wa.Left + 44, wa.Bottom - h - 44),
            "BottomRight" => (wa.Right - w - 44, wa.Bottom - h - 44),
            _             => (wa.Left + (wa.Width - w) / 2, wa.Bottom - h - 56)
        };
    }

    private void RepositionAndRedraw(bool reapplyLayer = false)
    {
        if (_window == null || _window.IsDisposed) return;
        var (w, h) = ComputeWindowSize();
        var (x, y) = ResolveInitialPosition(w, h);
        _lastWinW = w;
        _lastWinH = h;
        _window.LayerMode = _cfg.LayerMode;
        _window.LockPosition = _cfg.LockPosition;
        float easedVis = _visProgress * _visProgress * (3f - 2f * _visProgress);
        _window.MasterOpacity = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(_cfg.Opacity, 40, 255) * easedVis), 0, 255);
        _lastStaticRenderKey = "";
        if (reapplyLayer)
            _window.ApplyLayerMode(x, y, w, h);
        else
            _window.UpdateBoundsAndRedraw(x, y, w, h);
    }

    public void AutoCenter()
    {
        _cfg.HasSavedPosition = false;
        _cfg.HasSavedAnchor = false;
        _cfg.PresetPlacement = "Center";
        SaveConfig();
        RepositionAndRedraw();
    }

    public void ResetDefaults()
    {
        _cfg = BuiltInPresets["Floating Lyrics"]();
        SaveConfig();
        _reader?.SetSourceMode(_cfg.SourceMode);
        _skyEngine.InvalidateLayout();
        RepositionAndRedraw(reapplyLayer: true);
    }

    // =========================================================================
    // RENDERER (FLOATING LYRICS + CLASSIC SCROLL)
    // =========================================================================
    private Rectangle OnRenderDirty(Graphics g, int w, int h)
    {
        if (_visProgress <= 0.001f) return Rectangle.Empty;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        float sc = Math.Clamp(_cfg.Scale, 0.70f, 1.60f);
        g.ScaleTransform(sc, sc);

        float lw = w / sc;
        float lh = h / sc;
        const float outerPad = 14f;
        var cardRect = new RectangleF(outerPad, outerPad, lw - outerPad * 2f, lh - outerPad * 2f);

        Color baseActive = WonderTheme.FromHex(_cfg.ActiveColor, 255);
        Color accent = _cfg.DynamicArtColor ? _dynamicAccent : WonderTheme.FromHex(_cfg.CardAccent, 255);
        Color activeColor = _cfg.DynamicArtColor && _cfg.HighlightStyle is "Karaoke Fill" or "Gradient Fill"
            ? Blend(baseActive, accent, 0.35f)
            : baseActive;
        Color gradColor = _cfg.DynamicArtColor ? accent : WonderTheme.FromHex(_cfg.GradientColor, 255);
        Color glowColor = _cfg.DynamicArtColor ? accent : WonderTheme.FromHex(_cfg.GlowColor, 255);
        Color inactiveBase = WonderTheme.FromHex(_cfg.InactiveColor, 255);

        bool trackDirty = _cfg.DisplayMode == "Floating Lyrics" && _cfg.CardStyle == "None";
        RectangleF dirtyLogical = RectangleF.Empty;
        static void AddDirty(ref RectangleF acc, RectangleF r)
        {
            if (r.Width <= 0f || r.Height <= 0f) return;
            acc = acc.IsEmpty ? r : RectangleF.Union(acc, r);
        }

        DrawBackdrop(g, cardRect, accent);

        var (lyrics, posSec, durSec, _, hasSession, title, artist) = GetLiveState();

        float pad = _cfg.InnerPadding;
        float contentX = cardRect.X + pad;
        float contentW = MathF.Max(80f, cardRect.Width - pad * 2f);
        float topY = cardRect.Y + pad;
        float bottomY = cardRect.Bottom - pad;

        StringAlignment align = _cfg.Alignment switch
        {
            "Left"  => StringAlignment.Near,
            "Right" => StringAlignment.Far,
            _       => StringAlignment.Center
        };

        if (_cfg.ShowTrackHeader && hasSession)
        {
            string hdr = string.IsNullOrWhiteSpace(artist) ? title : $"{title}  •  {artist}";
            using var hdrFont = CreateSafeFont(_cfg.FontFamily, 11.5f, FontStyle.Bold);
            using var hdrBr = new SolidBrush(Color.FromArgb(165, inactiveBase));
            using var fmtH = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            var hdrRect = new RectangleF(contentX, topY, contentW, 20f);
            g.DrawString(hdr, hdrFont, hdrBr, hdrRect, fmtH);
            if (trackDirty) AddDirty(ref dirtyLogical, RectangleF.Inflate(hdrRect, 4f, 4f));
            topY += 26f;
        }

        if (_cfg.ShowProgressBar)
        {
            float barH = 3.5f;
            float barY = bottomY - barH;
            var barRect = new RectangleF(contentX, barY, contentW, barH);
            using var bp = WonderTheme.RoundRect(barRect, 2f);
            using (var trk = new SolidBrush(Color.FromArgb(55, inactiveBase)))
                g.FillPath(trk, bp);
            float pct = durSec > 1 ? Math.Clamp((float)(posSec / durSec), 0f, 1f) : 0f;
            if (pct > 0.005f)
            {
                var stBar = g.Save();
                g.SetClip(bp);
                using var fillBr = new LinearGradientBrush(barRect, activeColor, gradColor, 0f);
                g.FillRectangle(fillBr, barRect.X, barRect.Y, barRect.Width * pct, barRect.Height);
                g.Restore(stBar);
            }
            if (trackDirty) AddDirty(ref dirtyLogical, RectangleF.Inflate(barRect, 4f, 4f));
            bottomY -= 14f;
        }

        float bodyH = MathF.Max(30f, bottomY - topY);

        Rectangle ToPixelDirty(RectangleF logical)
        {
            if (logical.IsEmpty) return Rectangle.Empty;
            int x1 = Math.Clamp((int)MathF.Floor(logical.Left * sc) - 6, 0, w);
            int y1 = Math.Clamp((int)MathF.Floor(logical.Top * sc) - 6, 0, h);
            int x2 = Math.Clamp((int)MathF.Ceiling(logical.Right * sc) + 6, 0, w);
            int y2 = Math.Clamp((int)MathF.Ceiling(logical.Bottom * sc) + 6, 0, h);
            return (x2 > x1 && y2 > y1) ? Rectangle.FromLTRB(x1, y1, x2, y2) : Rectangle.Empty;
        }

        if (!hasSession || lyrics.Lines.Count == 0)
        {
            if (_cfg.DisplayMode == "Floating Lyrics" && (!_cfg.LockPosition || _cfg.SkyShowGuide))
            {
                var guideR = new RectangleF(contentX, topY, contentW, bodyH);
                using var gp = WonderTheme.RoundRect(guideR, 14f);
                using var pen = new Pen(Color.FromArgb(110, accent), 1.3f) { DashStyle = DashStyle.Dash };
                g.DrawPath(pen, gp);
                if (trackDirty) AddDirty(ref dirtyLogical, RectangleF.Inflate(guideR, 4f, 4f));
            }
            if (!hasSession)
            {
                using var phFont = CreateSafeFont(_cfg.FontFamily, MathF.Max(14f, _cfg.InactiveFontSize), _cfg.Italic ? FontStyle.Italic : FontStyle.Regular);
                using var phBr = new SolidBrush(Color.FromArgb(165, inactiveBase));
                using var fmtP = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
                g.DrawString("♪  Play music to show lyrics", phFont, phBr, new RectangleF(contentX, topY, contentW, bodyH), fmtP);
                g.ResetTransform();
                return new Rectangle(0, 0, w, h);
            }
            else
            {
                // Show the animated music symbol while lyrics are loading or unavailable
                var bodyRect = new RectangleF(contentX, topY, contentW, bodyH);
                if (_cfg.DisplayMode == "Floating Lyrics")
                {
                    var embDirty = _skyEngine.RenderWaitingEmblem(g, posSec, 1f, bodyRect, _cfg, activeColor, gradColor, glowColor, CreateSafeFont);
                    if (trackDirty) AddDirty(ref dirtyLogical, embDirty);
                }
                else
                {
                    DrawSingleLyricLine(g, FormatBreathingDots(posSec), bodyRect, align, isActive: true, opacity: 0.90f, 1f,
                        activeColor, gradColor, inactiveBase, glowColor, accent);
                }
            }
            g.ResetTransform();
            return trackDirty ? ToPixelDirty(dirtyLogical) : new Rectangle(0, 0, w, h);
        }

        int activeIdx = FindActiveLineIndex(lyrics, posSec, durSec);
        int waitSkip = _waitSkipLineIdx;

        // MODE A: FLOATING LYRICS
        if (_cfg.DisplayMode == "Floating Lyrics")
        {
            float db = _beatReactor?.DropBoost ?? 0f;
            var skyRect = new RectangleF(contentX, topY, contentW, bodyH);
            var skyDirty = _skyEngine.RenderSky(g, lyrics, activeIdx, posSec, durSec, db, skyRect, _cfg,
                activeColor, gradColor, inactiveBase, glowColor, accent, CreateSafeFont, waitSkip);
            if (trackDirty) AddDirty(ref dirtyLogical, skyDirty);
            g.ResetTransform();
            return trackDirty ? ToPixelDirty(dirtyLogical) : new Rectangle(0, 0, w, h);
        }

        // MODE B: CLASSIC SCROLL / KARAOKE / SUBTITLE
        var clipRect = new RectangleF(cardRect.X + 4f, topY - 4f, cardRect.Width - 8f, bodyH + 8f);
        var clipSt = g.Save();
        g.SetClip(clipRect);

        int visLines = Math.Clamp(_cfg.VisibleLines, 1, 7);
        float slotH = _cfg.InactiveFontSize * (_cfg.WordWrap ? 1.75f : 1.35f) + _cfg.LineSpacing;
        float actSlotH = _cfg.ActiveFontSize * (_cfg.WordWrap ? 2.15f : 1.45f) + _cfg.LineSpacing;

        bool inLongGap = waitSkip >= 0 && activeIdx == waitSkip;
        if (!inLongGap && activeIdx >= 0 && activeIdx < lyrics.Lines.Count && !string.IsNullOrWhiteSpace(lyrics.Lines[activeIdx].Text))
        {
            bool isLast = activeIdx == lyrics.Lines.Count - 1;
            double curStart = lyrics.IsSynced ? lyrics.Lines[activeIdx].TimeSec : (durSec > 1 ? activeIdx * (durSec / lyrics.Lines.Count) : 0);
            double nextStart = !isLast
                ? (lyrics.IsSynced ? lyrics.Lines[activeIdx + 1].TimeSec : (durSec > 1 ? (activeIdx + 1) * (durSec / lyrics.Lines.Count) : curStart + 4))
                : (durSec > curStart + 0.5 ? durSec : curStart + 4);
            var curLine = lyrics.Lines[activeIdx];
            double vocalEnd = curLine.Words is { Length: > 0 } wArr
                ? wArr[^1].TimeSec + 1.2
                : curStart + Math.Min((nextStart - curStart) * 0.65, Math.Max(2.0, curLine.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length * 0.50));
            if (isLast ? (posSec >= vocalEnd + 1.0) : (nextStart - vocalEnd >= 4.5 && posSec >= vocalEnd + 1.0 && posSec < nextStart))
                inLongGap = true;
        }

        bool inInstrumental = (activeIdx < 0 && lyrics.Lines.Count > 0 && lyrics.Lines[0].TimeSec > posSec + 0.3)
                           || (activeIdx >= 0 && activeIdx < lyrics.Lines.Count && string.IsNullOrWhiteSpace(lyrics.Lines[activeIdx].Text))
                           || inLongGap;

        float anchorY = (_cfg.FocusPosition == "Top" && visLines > 1)
            ? topY + actSlotH * 0.5f
            : topY + bodyH * 0.5f;

        if (visLines == 1)
        {
            string lineText = inInstrumental
                ? ((_cfg.ShowInstrumentalDots || inLongGap) ? FormatBreathingDots(posSec) : "")
                : (activeIdx >= 0 ? lyrics.Lines[activeIdx].Text : "");

            if (!string.IsNullOrWhiteSpace(lineText))
            {
                float progress = ComputeLineProgress(lyrics, activeIdx, posSec, durSec);
                float fadeIn = _cfg.ScrollAnimation == "Soft Fade"
                    ? Math.Clamp((float)((Stopwatch.GetTimestamp() - _lineChangedTs) / (double)Stopwatch.Frequency / 0.22), 0f, 1f)
                    : 1f;
                DrawSingleLyricLine(g, FormatDisplayText(lineText), new RectangleF(contentX, topY, contentW, bodyH),
                    align, isActive: true, opacity: fadeIn, progress, activeColor, gradColor, inactiveBase, glowColor, accent);
            }
        }
        else
        {
            float focusIdx = activeIdx < 0 ? 0f : _smoothScrollIdx;
            int minIdx = Math.Max(0, (int)MathF.Floor(focusIdx) - visLines);
            int maxIdx = Math.Min(lyrics.Lines.Count - 1, (int)MathF.Ceiling(focusIdx) + visLines);

            if (inInstrumental && activeIdx < 0 && _cfg.ShowInstrumentalDots)
            {
                DrawSingleLyricLine(g, FormatBreathingDots(posSec), new RectangleF(contentX, anchorY - actSlotH * 0.5f, contentW, actSlotH),
                    align, isActive: true, opacity: 0.92f, 1f, activeColor, gradColor, inactiveBase, glowColor, accent);
            }

            for (int i = minIdx; i <= maxIdx; i++)
            {
                string txt = (i == activeIdx && inLongGap) ? FormatBreathingDots(posSec) : lyrics.Lines[i].Text;
                if (string.IsNullOrWhiteSpace(txt))
                {
                    if (i == activeIdx && _cfg.ShowInstrumentalDots) txt = FormatBreathingDots(posSec);
                    else continue;
                }

                float rel = i - focusIdx;
                float centerY = anchorY + rel * ((MathF.Abs(rel) < 0.85f) ? (actSlotH * 0.5f + slotH * 0.5f) : slotH);
                float lineH = MathF.Abs(rel) < 0.5f ? actSlotH : slotH;
                var rect = new RectangleF(contentX, centerY - lineH * 0.5f, contentW, lineH);
                if (rect.Bottom < topY - 10f || rect.Top > bottomY + 10f) continue;

                bool isAct = i == activeIdx;
                float dist = MathF.Abs(rel);
                float edgeNorm = Math.Clamp(dist / MathF.Max(1.2f, visLines * 0.55f), 0f, 1f);
                float baseInactAlpha = Math.Clamp(_cfg.InactiveOpacityPct / 100f, 0.15f, 0.90f);
                float alpha;
                if (isAct)
                {
                    alpha = _cfg.ScrollAnimation == "Soft Fade"
                        ? Math.Clamp(0.35f + 0.65f * (float)((Stopwatch.GetTimestamp() - _lineChangedTs) / (double)Stopwatch.Frequency / 0.22), 0.35f, 1f)
                        : 1f;
                }
                else
                {
                    alpha = baseInactAlpha * (1f - edgeNorm * 0.62f);
                    if (_cfg.DimPastLines && rel < 0) alpha *= 0.72f;
                }
                if (alpha <= 0.03f) continue;

                float progress = isAct ? ComputeLineProgress(lyrics, i, posSec, durSec) : 0f;
                DrawSingleLyricLine(g, FormatDisplayText(txt), rect, align, isAct, alpha, progress,
                    activeColor, gradColor, inactiveBase, glowColor, accent);
            }
        }

        g.Restore(clipSt);
        g.ResetTransform();
        return new Rectangle(0, 0, w, h);
    }

    private void DrawSingleLyricLine(Graphics g, string text, RectangleF rect, StringAlignment align,
        bool isActive, float opacity, float karaokeProgress,
        Color activeColor, Color gradColor, Color inactiveBase, Color glowColor, Color accent)
    {
        string trimmed = text.Trim();
        bool isParenLine = (trimmed.StartsWith('(') && trimmed.EndsWith(')')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']'));

        FontStyle weightStyle = isParenLine
            ? FontStyle.Italic
            : (isActive ? (_cfg.ActiveWeight == "Bold" ? FontStyle.Bold : FontStyle.Regular) : FontStyle.Regular);
        if (_cfg.Italic) weightStyle |= FontStyle.Italic;

        string fam = _cfg.FontFamily;
        if (isActive && !isParenLine && _cfg.ActiveWeight == "SemiBold" && fam.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase))
            fam = "Segoe UI Semibold";

        float fontSz = (isActive ? _cfg.ActiveFontSize : _cfg.InactiveFontSize) * (isParenLine ? 0.84f : 1f);
        using var font = CreateSafeFont(fam, fontSz, weightStyle);
        using var fmt = new StringFormat
        {
            Alignment = align,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = _cfg.WordWrap ? 0 : StringFormatFlags.NoWrap
        };

        float effOpacity = isParenLine ? opacity * 0.52f : opacity;
        int alpha255 = Math.Clamp((int)MathF.Round(effOpacity * 255f), 0, 255);

        if (isActive && _cfg.HighlightStyle == "Pill Highlight")
        {
            SizeF measured = g.MeasureString(text, font, new SizeF(rect.Width, rect.Height), fmt);
            float pw = MathF.Min(rect.Width, measured.Width + 22f);
            float ph = MathF.Min(rect.Height, measured.Height + 10f);
            float px = align switch
            {
                StringAlignment.Near => rect.X - 6f,
                StringAlignment.Far  => rect.Right - pw + 6f,
                _                    => rect.X + (rect.Width - pw) * 0.5f
            };
            var pillRect = new RectangleF(px, rect.Y + (rect.Height - ph) * 0.5f, pw, ph);
            using var pp = WonderTheme.RoundRect(pillRect, MathF.Min(12f, ph * 0.45f));
            using var pbr = new SolidBrush(Color.FromArgb(46, accent));
            using var pbd = new Pen(Color.FromArgb(95, accent), 1f);
            g.FillPath(pbr, pp);
            g.DrawPath(pbd, pp);
        }

        if (_cfg.TextShadow)
        {
            int shA = Math.Clamp((int)(alpha255 * (isActive ? 0.55f : 0.35f)), 0, 170);
            using var shBr = new SolidBrush(Color.FromArgb(shA, 0, 0, 0));
            g.DrawString(text, font, shBr, new RectangleF(rect.X + 1.2f, rect.Y + 1.6f, rect.Width, rect.Height), fmt);
        }

        if (isActive && _cfg.TextGlow && _cfg.HighlightStyle is not "Clean")
        {
            float gs = Math.Clamp(_cfg.GlowStrength, 0.2f, 2.0f);
            int gA = Math.Clamp((int)(24 * gs * opacity), 6, 65);
            using var gBr = new SolidBrush(Color.FromArgb(gA, glowColor));
            float off = 1.6f * gs;
            g.DrawString(text, font, gBr, new RectangleF(rect.X - off, rect.Y, rect.Width, rect.Height), fmt);
            g.DrawString(text, font, gBr, new RectangleF(rect.X + off, rect.Y, rect.Width, rect.Height), fmt);
            g.DrawString(text, font, gBr, new RectangleF(rect.X, rect.Y - off, rect.Width, rect.Height), fmt);
            g.DrawString(text, font, gBr, new RectangleF(rect.X, rect.Y + off, rect.Width, rect.Height), fmt);
        }

        if (!isActive)
        {
            using var br = new SolidBrush(Color.FromArgb(alpha255, inactiveBase));
            g.DrawString(text, font, br, rect, fmt);
            return;
        }

        if (_cfg.HighlightStyle == "Karaoke Fill")
        {
            using var baseBr = new SolidBrush(Color.FromArgb((int)(alpha255 * 0.45f), inactiveBase));
            g.DrawString(text, font, baseBr, rect, fmt);

            SizeF measured = g.MeasureString(text, font, new SizeF(rect.Width, rect.Height), fmt);
            float textLeft = align switch
            {
                StringAlignment.Near => rect.X,
                StringAlignment.Far  => rect.Right - measured.Width,
                _                    => rect.X + (rect.Width - measured.Width) * 0.5f
            };
            float sweepW = MathF.Max(0f, measured.Width * Math.Clamp(karaokeProgress, 0f, 1f));
            if (sweepW > 0.5f)
            {
                var st = g.Save();
                g.SetClip(new RectangleF(textLeft - 2f, rect.Y, sweepW + 4f, rect.Height), CombineMode.Intersect);
                using var litBr = new LinearGradientBrush(
                    new RectangleF(textLeft, rect.Y, MathF.Max(10f, measured.Width), rect.Height),
                    Color.FromArgb(alpha255, activeColor),
                    Color.FromArgb(alpha255, gradColor), 0f);
                g.DrawString(text, font, litBr, rect, fmt);
                g.Restore(st);
            }
        }
        else if (_cfg.HighlightStyle == "Gradient Fill")
        {
            using var gradBr = new LinearGradientBrush(rect,
                Color.FromArgb(alpha255, activeColor),
                Color.FromArgb(alpha255, gradColor), 0f);
            g.DrawString(text, font, gradBr, rect, fmt);
        }
        else
        {
            using var actBr = new SolidBrush(Color.FromArgb(alpha255, activeColor));
            g.DrawString(text, font, actBr, rect, fmt);
        }
    }

    private void DrawBackdrop(Graphics g, RectangleF rect, Color accent)
    {
        if (_cfg.CardStyle == "None" || _cfg.CardOpacity <= 0) return;

        float rad = MathF.Min(Math.Clamp(_cfg.CornerRadius, 0, 44), MathF.Min(rect.Width, rect.Height) * 0.5f);
        Color bg = WonderTheme.FromHex(_cfg.CardColor, Math.Clamp(_cfg.CardOpacity, 0, 245));

        if (_cfg.CardStyle == "Soft Glow")
        {
            for (int i = 4; i >= 1; i--)
            {
                float pad = i * 3.5f;
                var gr = new RectangleF(rect.X - pad, rect.Y - pad, rect.Width + pad * 2f, rect.Height + pad * 2f);
                using var gp = WonderTheme.RoundRect(gr, rad + pad * 0.5f);
                using var gbr = new SolidBrush(Color.FromArgb(Math.Clamp(_cfg.CardOpacity / (6 + i * 2), 6, 48), accent));
                g.FillPath(gbr, gp);
            }
            using var innerP = WonderTheme.RoundRect(rect, rad);
            using var innerBr = new SolidBrush(bg);
            g.FillPath(innerBr, innerP);
            return;
        }

        using var cardP = WonderTheme.RoundRect(rect, rad);
        if (_cfg.CardStyle == "Gradient Card")
        {
            Color bg2 = Blend(WonderTheme.FromHex(_cfg.CardColor, 255), accent, 0.22f);
            using var br = new LinearGradientBrush(rect, bg, Color.FromArgb(Math.Clamp(_cfg.CardOpacity, 0, 245), bg2), 135f);
            g.FillPath(br, cardP);
        }
        else if (_cfg.CardStyle == "Glass Card")
        {
            using var br = new LinearGradientBrush(rect,
                Color.FromArgb(Math.Clamp(_cfg.CardOpacity, 0, 245), WonderTheme.FromHex(_cfg.CardColor, 255)),
                Color.FromArgb(Math.Clamp((int)(_cfg.CardOpacity * 0.84f), 0, 245), Blend(WonderTheme.FromHex(_cfg.CardColor, 255), accent, 0.12f)),
                125f);
            g.FillPath(br, cardP);
        }
        else
        {
            using var br = new SolidBrush(bg);
            g.FillPath(br, cardP);
        }

        if (_cfg.BorderWidth > 0 || _cfg.CardStyle == "Outline")
        {
            float bw = MathF.Max(_cfg.CardStyle == "Outline" ? 1.4f : 0f, _cfg.BorderWidth);
            if (bw > 0)
            {
                int bdA = _cfg.CardStyle == "Outline" ? 165 : 85;
                using var pen = new Pen(Color.FromArgb(bdA, accent), bw);
                g.DrawPath(pen, cardP);
            }
        }
    }

    private static float ComputeLineProgress(TrackLyrics lyrics, int idx, double posSec, double durSec)
    {
        if (idx < 0 || idx >= lyrics.Lines.Count) return 0f;
        var line = lyrics.Lines[idx];

        if (line.Words is { Length: > 0 } words)
        {
            int totalChars = words.Sum(w => w.Text.Length);
            if (totalChars > 0)
            {
                double doneChars = 0;
                for (int i = 0; i < words.Length; i++)
                {
                    double wStart = words[i].TimeSec;
                    double wEnd = (i + 1 < words.Length) ? words[i + 1].TimeSec : wStart + 0.45;
                    if (posSec >= wEnd) doneChars += words[i].Text.Length;
                    else if (posSec > wStart)
                    {
                        doneChars += words[i].Text.Length * Math.Clamp((posSec - wStart) / Math.Max(0.08, wEnd - wStart), 0, 1);
                        break;
                    }
                    else break;
                }
                return Math.Clamp((float)(doneChars / totalChars), 0f, 1f);
            }
        }

        double start = line.TimeSec;
        double end = (idx + 1 < lyrics.Lines.Count)
            ? lyrics.Lines[idx + 1].TimeSec
            : (durSec > start ? Math.Min(durSec, start + 5.0) : start + 4.0);
        double span = Math.Clamp(end - start, 0.6, 8.0);
        return Math.Clamp((float)((posSec - start) / span), 0f, 1f);
    }

    private string FormatDisplayText(string s) => _cfg.Uppercase ? s.ToUpperInvariant() : s;

    private static string FormatBreathingDots(double posSec) => "♪   •   ♪";

    private Font CreateSafeFont(string family, float size, FontStyle style)
    {
        float sz = Math.Clamp(size, 8f, 72f);
        try
        {
            if (_customFonts.TryGetValue(family, out var cf))
            {
                if (!cf.IsStyleAvailable(style))
                    style = cf.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold;
                return new Font(cf, sz, style, GraphicsUnit.Pixel);
            }
            return new Font(family, sz, style, GraphicsUnit.Pixel);
        }
        catch
        {
            try { return new Font(family, sz, FontStyle.Regular, GraphicsUnit.Pixel); }
            catch { return new Font("Segoe UI", sz, FontStyle.Regular, GraphicsUnit.Pixel); }
        }
    }

    private static Color Blend(Color a, Color b, float t) => Color.FromArgb(255,
        Math.Clamp((int)MathF.Round(a.R * (1f - t) + b.R * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.G * (1f - t) + b.G * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.B * (1f - t) + b.B * t), 0, 255));

    private string[] GetSelectableFonts()
    {
        string[] featured = ["Segoe UI", "Segoe UI Semibold", "Segoe UI Light", "Outfit", "Quicksand", "Anurati", "Cinzel", "Playfair Display", "Space Grotesk", "Rajdhani", "JetBrains Mono", "Georgia", "Consolas", "Calibri", "Trebuchet MS", "Verdana"];
        var list = new List<string>();
        var installed = new HashSet<string>(FontFamily.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var cf in _customFonts.Keys) installed.Add(cf);

        foreach (var f in featured)
            if (installed.Contains(f)) list.Add(f);
        foreach (var cf in _customFonts.Keys.OrderBy(x => x))
            if (!list.Contains(cf, StringComparer.OrdinalIgnoreCase)) list.Add(cf);
        foreach (var f in installed.OrderBy(x => x))
            if (!list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);
        return [.. list];
    }

    // =========================================================================
    // VISUAL PRESET GALLERY & GREEN/BLACK CUSTOMIZATION DASHBOARD
    // =========================================================================
    public Control CreateSettingsView(int contentWidth)
    {
        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        scroll.Disposed += (_, _) => { _liveStatusLbl = null; _liveProviderLbl = null; _liveFocusLbl = null; _songOffsetLbl = null; _songOffsetSlider = null; };

        int cw = Math.Max(580, contentWidth);
        const int padX = 18;
        int innerW = cw - padX * 2;
        const int colGap = 14;
        int colW = (innerW - colGap * 2) / 3;
        int colStep = colW + colGap;
        int halfW = (innerW - 12) / 2;

        void RebuildCards(bool preserveScroll)
        {
            if (scroll.IsDisposed) return;
            var cards = new List<Control>();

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

            // =================================================================
            // Card 1: Visual Preset Gallery + Save / Delete / Import / Export
            // =================================================================
            var preCtrls = new List<Control>();
            int py = 48;

            _liveStatusLbl = new Label
            {
                Text = _previewMode ? "●  Preview active" : "●  Ready",
                Location = new Point(padX, py),
                Size = new Size(innerW - 220, 20),
                ForeColor = WonderTheme.Brand400,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            };
            var btnPreview = new WonderButton(_previewMode ? "Stop Preview" : "Preview Demo", 118, 28, primary: !_previewMode, danger: _previewMode)
            {
                Location = new Point(cw - padX - 212, py - 4)
            };
            btnPreview.Click += (_, _) =>
            {
                _previewMode = !_previewMode;
                if (_previewMode)
                {
                    _previewStartTs = Stopwatch.GetTimestamp();
                    _smoothScrollIdx = 0f;
                    _lastActiveIdx = -1;
                    _skyEngine.InvalidateLayout();
                }
                RebuildCards(preserveScroll: true);
            };
            var btnReset = new WonderButton("Reset", 86, 28, danger: true) { Location = new Point(cw - padX - 86, py - 4) };
            btnReset.Click += (_, _) => { ResetDefaults(); RebuildCards(preserveScroll: true); };
            preCtrls.AddRange([_liveStatusLbl, btnPreview, btnReset]);
            py += 34;

            // Preset Dropdown + Import / Export / Save / Delete
            var allPresetNames = new List<string>(BuiltInPresets.Keys);
            foreach (var k in _customPresets.Keys.OrderBy(x => x))
                if (!allPresetNames.Contains(k, StringComparer.OrdinalIgnoreCase))
                    allPresetNames.Add(k);

            string curPreset = allPresetNames.Contains(_cfg.PresetName, StringComparer.OrdinalIgnoreCase)
                ? _cfg.PresetName
                : allPresetNames[0];

            var ddPresets = new WonderDropdown([.. allPresetNames], curPreset, innerW - 160, 34) { Location = new Point(padX, py) };
            ddPresets.SelectionChanged += name => ApplyPreset(name);

            var btnImp = new WonderButton("Import", 74, 34) { Location = new Point(cw - padX - 152, py) };
            btnImp.Click += (_, _) =>
            {
                using var dlg = new OpenFileDialog { Title = "Import Lyrics Preset", Filter = "Wonder Lyrics Preset (*.wwl)|*.wwl|JSON (*.json)|*.json" };
                if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK)
                {
                    try
                    {
                        var imp = JsonSerializer.Deserialize<WonderLyricsConfig>(File.ReadAllText(dlg.FileName));
                        if (imp != null)
                        {
                            if (imp.DisplayMode == "Words in the Sky") imp.DisplayMode = "Floating Lyrics";
                            if (string.IsNullOrWhiteSpace(imp.PresetName))
                                imp.PresetName = Path.GetFileNameWithoutExtension(dlg.FileName);
                            SaveCustomPreset(imp);
                            ApplyPreset(imp.PresetName);
                        }
                    }
                    catch { }
                }
            };

            var btnExp = new WonderButton("Export", 74, 34) { Location = new Point(cw - padX - 74, py) };
            btnExp.Click += (_, _) =>
            {
                using var dlg = new SaveFileDialog { Title = "Export Lyrics Preset", Filter = "Wonder Lyrics Preset (*.wwl)|*.wwl", FileName = $"{SanitizeFileName(_cfg.PresetName)}.wwl" };
                if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK)
                {
                    try { File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
                    catch { }
                }
            };
            preCtrls.AddRange([ddPresets, btnImp, btnExp]);
            py += 44;

            // Save Custom Preset / Delete bar
            string saveNameDraft = _customPresets.ContainsKey(_cfg.PresetName) ? _cfg.PresetName : "My Lyrics Preset";
            bool isCustomSelected = _customPresets.ContainsKey(_cfg.PresetName);
            int rightBtnsW = isCustomSelected ? 204 : 124;
            var tbPresetName = MakeDarkTextBox(saveNameDraft, Math.Max(140, innerW - rightBtnsW - 10), v => saveNameDraft = v);
            tbPresetName.Location = new Point(padX, py);

            int bx = cw - padX;
            if (isCustomSelected)
            {
                var btnDel = new WonderButton("Delete", 74, 32, danger: true) { Location = new Point(bx - 74, py) };
                btnDel.Click += (_, _) =>
                {
                    DeleteCustomPreset(_cfg.PresetName);
                    RebuildCards(preserveScroll: true);
                };
                preCtrls.Add(btnDel);
                bx -= 82;
            }

            var btnSavePre = new WonderButton("+ Save Preset", 120, 32, primary: true) { Location = new Point(bx - 120, py) };
            btnSavePre.Click += (_, _) =>
            {
                string clean = string.IsNullOrWhiteSpace(saveNameDraft) ? "Custom Preset" : saveNameDraft.Trim();
                var clone = _cfg.Clone();
                clone.PresetName = clean;
                SaveCustomPreset(clone);
                _cfg.PresetName = clean;
                SaveConfig();
                RebuildCards(preserveScroll: true);
            };
            preCtrls.AddRange([tbPresetName, btnSavePre]);
            py += 44;

            var cPresets = new WonderCard("Presets & Custom Styles", cw, py + 6);
            cPresets.Controls.AddRange([.. preCtrls]);
            cards.Add(cPresets);

            // =================================================================
            // Card 2: Format ("Floating Lyrics" vs "Classic Scroll") & Layout
            // =================================================================
            var layCtrls = new List<Control>();
            int ly = 48;

            layCtrls.Add(MakeFieldLabel("Display Style", padX, ly));
            ly += 18;
            var pMode = new WonderPillSelector(["Floating Lyrics", "Classic Scroll"], _cfg.DisplayMode, innerW, 34) { Location = new Point(padX, ly) };
            pMode.SelectionChanged += v =>
            {
                _cfg.DisplayMode = v;
                _skyEngine.InvalidateLayout();
                SaveConfig();
                RepositionAndRedraw();
                RebuildCards(preserveScroll: true);
            };
            layCtrls.Add(pMode);
            ly += 44;

            if (_cfg.DisplayMode == "Floating Lyrics")
            {
                // Dedicated "Words in the Sky" Controls
                layCtrls.Add(MakeFieldLabel("Word Flow", padX, ly));
                layCtrls.Add(MakeFieldLabel("Spread Area", padX + halfW + 12, ly));
                ly += 18;

                var pFlow = new WonderPillSelector(["Gentle Flow", "Organic Scatter"], _cfg.SkyFlow, halfW, 32) { Location = new Point(padX, ly) };
                pFlow.SelectionChanged += v => { _cfg.SkyFlow = v; _skyEngine.InvalidateLayout(); SaveConfig(); };

                var pSpread = new WonderPillSelector(["Compact", "Balanced", "Wide Sky"], _cfg.SkySpread, halfW, 32) { Location = new Point(padX + halfW + 12, ly) };
                pSpread.SelectionChanged += v => { _cfg.SkySpread = v; _skyEngine.InvalidateLayout(); SaveConfig(); };
                layCtrls.AddRange([pFlow, pSpread]);
                ly += 42;

                layCtrls.Add(MakeFieldLabel("Line Transition", padX, ly));
                layCtrls.Add(MakeFieldLabel("Word Timing", padX + halfW + 12, ly));
                ly += 18;

                var pTrans = new WonderPillSelector(["Drift & Dissolve", "Constellation Trail", "Clear Per Line"], _cfg.SkyTransition, halfW, 32) { Location = new Point(padX, ly) };
                pTrans.SelectionChanged += v => { _cfg.SkyTransition = v; SaveConfig(); };

                var pTime = new WonderPillSelector(["Natural Syllables", "Even Split"], _cfg.SkyWordTiming, halfW, 32) { Location = new Point(padX + halfW + 12, ly) };
                pTime.SelectionChanged += v => { _cfg.SkyWordTiming = v; _skyEngine.InvalidateLayout(); SaveConfig(); };
                layCtrls.AddRange([pTrans, pTime]);
                ly += 44;

                var scrBounds = Screen.PrimaryScreen!.Bounds;
                int maxSkyW = Math.Max(2560, scrBounds.Width);
                int maxSkyH = Math.Max(1440, scrBounds.Height);

                var sSkyW = new WonderSlider("Area Width", 360, maxSkyW, Math.Min(_cfg.SkyWidth, maxSkyW), " px", 0, colW) { Location = new Point(padX, ly) };
                sSkyW.ValueChanged += v => { _cfg.SkyFullscreen = false; _cfg.SkyWidth = (int)v; _skyEngine.InvalidateLayout(); RepositionAndRedraw(); };
                sSkyW.ValueCommitted += _ => SaveConfig();

                var sSkyH = new WonderSlider("Area Height", 180, maxSkyH, Math.Min(_cfg.SkyHeight, maxSkyH), " px", 0, colW) { Location = new Point(padX + colStep, ly) };
                sSkyH.ValueChanged += v => { _cfg.SkyFullscreen = false; _cfg.SkyHeight = (int)v; _skyEngine.InvalidateLayout(); RepositionAndRedraw(); };
                sSkyH.ValueCommitted += _ => SaveConfig();

                var sRot = new WonderSlider("Max Rotation", 0, 25, _cfg.SkyMaxRotation, "°", 0, colW) { Location = new Point(padX + colStep * 2, ly) };
                sRot.ValueChanged += v => { _cfg.SkyMaxRotation = (int)v; _skyEngine.InvalidateLayout(); };
                sRot.ValueCommitted += _ => SaveConfig();
                layCtrls.AddRange([sSkyW, sSkyH, sRot]);
                ly += 58;

                var sPace = new WonderSlider("Word Pace", 0.60f, 1.60f, _cfg.SkyWordPace, "x", 2, colW) { Location = new Point(padX, ly) };
                sPace.ValueChanged += v => { _cfg.SkyWordPace = v; _skyEngine.InvalidateLayout(); };
                sPace.ValueCommitted += _ => SaveConfig();

                var sVar = new WonderSlider("Size Variety", 0, 40, _cfg.SkySizeVariety, "%", 0, colW) { Location = new Point(padX + colStep, ly) };
                sVar.ValueChanged += v => { _cfg.SkySizeVariety = (int)v; _skyEngine.InvalidateLayout(); };
                sVar.ValueCommitted += _ => SaveConfig();

                var sOp = new WonderSlider("Opacity", 40, 255, _cfg.Opacity, "", 0, colW) { Location = new Point(padX + colStep * 2, ly) };
                sOp.ValueChanged += v => { _cfg.Opacity = (int)v; RepositionAndRedraw(); };
                sOp.ValueCommitted += _ => SaveConfig();
                layCtrls.AddRange([sPace, sVar, sOp]);
                ly += 58;

                layCtrls.Add(MakeFieldLabel("Word Entrance", padX, ly));
                layCtrls.Add(MakeFieldLabel("Entrance Duration", padX + halfW + 12, ly));
                ly += 18;

                var pEntry = new WonderPillSelector(["Float Up", "Soft Fade", "Pop"], _cfg.SkyEntryEffect, halfW, 32) { Location = new Point(padX, ly) };
                pEntry.SelectionChanged += v => { _cfg.SkyEntryEffect = v; SaveConfig(); RepositionAndRedraw(); };

                var sEntryDuration = new WonderSlider("Duration", 0.10f, 0.80f, _cfg.SkyEntryDuration, " s", 2, halfW) { Location = new Point(padX + halfW + 12, ly) };
                sEntryDuration.ValueChanged += v => { _cfg.SkyEntryDuration = v; RepositionAndRedraw(); };
                sEntryDuration.ValueCommitted += _ => SaveConfig();
                layCtrls.AddRange([pEntry, sEntryDuration]);
                ly += 48;

                var sMotionAmount = new WonderSlider("Motion Amount", 0f, 2f, _cfg.SkyMotionAmount, "x", 2, halfW) { Location = new Point(padX, ly) };
                sMotionAmount.ValueChanged += v => { _cfg.SkyMotionAmount = v; RepositionAndRedraw(); };
                sMotionAmount.ValueCommitted += _ => SaveConfig();

                var sMotionSpeed = new WonderSlider("Motion Speed", 0.25f, 2f, _cfg.SkyMotionSpeed, "x", 2, halfW) { Location = new Point(padX + halfW + 12, ly) };
                sMotionSpeed.ValueChanged += v => { _cfg.SkyMotionSpeed = v; RepositionAndRedraw(); };
                sMotionSpeed.ValueCommitted += _ => SaveConfig();
                layCtrls.AddRange([sMotionAmount, sMotionSpeed]);
                ly += 54;

                var tFull = new WonderToggle("Fullscreen Area", _cfg.SkyFullscreen, colW) { Location = new Point(padX, ly) };
                tFull.Toggled += v =>
                {
                    _cfg.SkyFullscreen = v;
                    if (v) { _cfg.SkyWidth = scrBounds.Width; _cfg.SkyHeight = scrBounds.Height; }
                    _skyEngine.InvalidateLayout();
                    SaveConfig();
                    RepositionAndRedraw();
                    RebuildCards(preserveScroll: true);
                };

                var tFloat = new WonderToggle("Floating Motion", _cfg.SkyFloatMotion, colW) { Location = new Point(padX + colStep, ly) };
                tFloat.Toggled += v => { _cfg.SkyFloatMotion = v; SaveConfig(); };

                var tLine = new WonderToggle("Word Guide Line", _cfg.SkyGuideLine, colW) { Location = new Point(padX + colStep * 2, ly) };
                tLine.Toggled += v => { _cfg.SkyGuideLine = v; SaveConfig(); };
                layCtrls.AddRange([tFull, tFloat, tLine]);
                ly += 38;

                var tGuide = new WonderToggle("Show Area Outline", _cfg.SkyShowGuide, colW) { Location = new Point(padX, ly) };
                tGuide.Toggled += v => { _cfg.SkyShowGuide = v; SaveConfig(); RepositionAndRedraw(); };
                layCtrls.Add(tGuide);
                ly += 38;

                // Live On-Screen Sky Zone Editor
                int allowCnt = _cfg.SkyZones?.Count(z => !z.IsBlock) ?? 0;
                int blockCnt = _cfg.SkyZones?.Count(z => z.IsBlock) ?? 0;
                string zSummary = (allowCnt == 0 && blockCnt == 0)
                    ? "Active Area:  Full screen"
                    : $"Active Area:  {allowCnt} allowed  •  {blockCnt} excluded";

                layCtrls.Add(new Label
                {
                    Text = zSummary,
                    Location = new Point(padX, ly + 7),
                    AutoSize = true,
                    ForeColor = WonderTheme.Brand400,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });

                var btnEditZones = new WonderButton("Edit Zones on Screen", 168, 32, primary: true) { Location = new Point(cw - padX - 270, ly) };
                btnEditZones.Click += (_, _) =>
                {
                    var (w, h) = ComputeWindowSize();
                    var (x, y) = ResolveInitialPosition(w, h);
                    var dash = scroll.FindForm();
                    if (dash != null) dash.Hide();

                    var editor = new SkyZoneOverlayEditor(new Rectangle(x, y, w, h), _cfg.SkyZones ?? [], updated =>
                    {
                        _cfg.SkyZones = updated;
                        _skyEngine.InvalidateLayout();
                        SaveConfig();
                        RepositionAndRedraw();
                        if (dash != null && !dash.IsDisposed)
                        {
                            dash.Show();
                            dash.Activate();
                        }
                        RebuildCards(preserveScroll: true);
                    });
                    editor.Show();
                };

                var btnClearZones = new WonderButton("Clear Zones", 94, 32, danger: true) { Location = new Point(cw - padX - 94, ly) };
                btnClearZones.Click += (_, _) =>
                {
                    _cfg.SkyZones = [];
                    _skyEngine.InvalidateLayout();
                    SaveConfig();
                    RepositionAndRedraw();
                    RebuildCards(preserveScroll: true);
                };

                layCtrls.AddRange([btnEditZones, btnClearZones]);
                ly += 44;
            }
            else
            {
                // Classic Scroll Controls
                layCtrls.Add(MakeFieldLabel("Highlight Style", padX, ly));
                ly += 18;
                var pHi = new WonderPillSelector(["Bold Glow", "Karaoke Fill", "Gradient Fill", "Pill Highlight", "Clean"], _cfg.HighlightStyle, innerW, 32) { Location = new Point(padX, ly) };
                pHi.SelectionChanged += v => { _cfg.HighlightStyle = v; SaveConfig(); RepositionAndRedraw(); };
                layCtrls.Add(pHi);
                ly += 42;

                layCtrls.Add(MakeFieldLabel("Scroll Animation", padX, ly));
                ly += 18;
                var pAnim = new WonderPillSelector(["Smooth Spring", "Soft Fade", "Slide Up", "Instant"], _cfg.ScrollAnimation, innerW, 32) { Location = new Point(padX, ly) };
                pAnim.SelectionChanged += v => { _cfg.ScrollAnimation = v; SaveConfig(); };
                layCtrls.Add(pAnim);
                ly += 42;

                layCtrls.Add(MakeFieldLabel("Visible Lines", padX, ly));
                layCtrls.Add(MakeFieldLabel("Alignment", padX + colStep, ly));
                layCtrls.Add(MakeFieldLabel("Active Focus", padX + colStep * 2, ly));
                ly += 18;

                var pLines = new WonderPillSelector(["1", "3", "5", "7"], _cfg.VisibleLines.ToString(), colW, 32) { Location = new Point(padX, ly) };
                pLines.SelectionChanged += v => { if (int.TryParse(v, out int n)) { _cfg.VisibleLines = n; SaveConfig(); RepositionAndRedraw(); } };

                var pAlign = new WonderPillSelector(["Left", "Center", "Right"], _cfg.Alignment, colW, 32) { Location = new Point(padX + colStep, ly) };
                pAlign.SelectionChanged += v => { _cfg.Alignment = v; SaveConfig(); RepositionAndRedraw(); };

                var pFocus = new WonderPillSelector(["Centered", "Top"], _cfg.FocusPosition, colW, 32) { Location = new Point(padX + colStep * 2, ly) };
                pFocus.SelectionChanged += v => { _cfg.FocusPosition = v; SaveConfig(); RepositionAndRedraw(); };
                layCtrls.AddRange([pLines, pAlign, pFocus]);
                ly += 44;

                var sW = new WonderSlider("Width", 280, 1100, _cfg.Width, " px", 0, colW) { Location = new Point(padX, ly) };
                sW.ValueChanged += v => { _cfg.Width = (int)v; RepositionAndRedraw(); };
                sW.ValueCommitted += _ => SaveConfig();

                var sScale = new WonderSlider("Scale", 0.70f, 1.60f, _cfg.Scale, "x", 2, colW) { Location = new Point(padX + colStep, ly) };
                sScale.ValueChanged += v => { _cfg.Scale = v; RepositionAndRedraw(); };
                sScale.ValueCommitted += _ => SaveConfig();

                var sOp = new WonderSlider("Opacity", 40, 255, _cfg.Opacity, "", 0, colW) { Location = new Point(padX + colStep * 2, ly) };
                sOp.ValueChanged += v => { _cfg.Opacity = (int)v; RepositionAndRedraw(); };
                sOp.ValueCommitted += _ => SaveConfig();
                layCtrls.AddRange([sW, sScale, sOp]);
                ly += 58;

                var sSp = new WonderSlider("Line Spacing", 2, 34, _cfg.LineSpacing, " px", 0, halfW) { Location = new Point(padX, ly) };
                sSp.ValueChanged += v => { _cfg.LineSpacing = (int)v; RepositionAndRedraw(); };
                sSp.ValueCommitted += _ => SaveConfig();

                var sPad = new WonderSlider("Inner Padding", 6, 36, _cfg.InnerPadding, " px", 0, halfW) { Location = new Point(padX + halfW + 12, ly) };
                sPad.ValueChanged += v => { _cfg.InnerPadding = (int)v; RepositionAndRedraw(); };
                sPad.ValueCommitted += _ => SaveConfig();
                layCtrls.AddRange([sSp, sPad]);
                ly += 58;
            }

            // Common Layer / Visibility row
            var pLayer = new WonderPillSelector(["Desktop Wallpaper", "Normal", "Always on Top"], _cfg.LayerMode, innerW - 122, 32) { Location = new Point(padX, ly) };
            pLayer.SelectionChanged += v => { _cfg.LayerMode = v; SaveConfig(); RepositionAndRedraw(reapplyLayer: true); };
            var btnCenter = new WonderButton("Auto-Center", 112, 32) { Location = new Point(cw - padX - 112, ly) };
            btnCenter.Click += (_, _) => AutoCenter();
            layCtrls.AddRange([pLayer, btnCenter]);
            ly += 44;

            var tLock = new WonderToggle("Lock Position", _cfg.LockPosition, colW) { Location = new Point(padX, ly) };
            tLock.Toggled += v => { _cfg.LockPosition = v; SaveConfig(); RepositionAndRedraw(); };

            var tIdle = new WonderToggle("Hide When Idle", _cfg.HideWhenIdle, colW) { Location = new Point(padX + colStep, ly) };
            tIdle.Toggled += v => { _cfg.HideWhenIdle = v; SaveConfig(); };

            var tPaused = new WonderToggle("Hide When Paused", _cfg.HideWhenPaused, colW) { Location = new Point(padX + colStep * 2, ly) };
            tPaused.Toggled += v => { _cfg.HideWhenPaused = v; SaveConfig(); };
            layCtrls.AddRange([tLock, tIdle, tPaused]);
            ly += 38;

            var tHdr = new WonderToggle("Track Header", _cfg.ShowTrackHeader, colW) { Location = new Point(padX, ly) };
            tHdr.Toggled += v => { _cfg.ShowTrackHeader = v; SaveConfig(); RepositionAndRedraw(); };

            var tDots = new WonderToggle("Instrumental Dots", _cfg.ShowInstrumentalDots, colW) { Location = new Point(padX + colStep, ly) };
            tDots.Toggled += v => { _cfg.ShowInstrumentalDots = v; SaveConfig(); RebuildCards(preserveScroll: true); };

            var tProg = new WonderToggle("Progress Bar", _cfg.ShowProgressBar, colW) { Location = new Point(padX + colStep * 2, ly) };
            tProg.Toggled += v => { _cfg.ShowProgressBar = v; SaveConfig(); RepositionAndRedraw(); };
            layCtrls.AddRange([tHdr, tDots, tProg]);
            ly += 38;

            if (_cfg.ShowInstrumentalDots && _cfg.DisplayMode == "Floating Lyrics")
            {
                layCtrls.Add(MakeFieldLabel("Instrumental Dots Position", padX, ly));
                ly += 18;
                var pDotsPos = new WonderPillSelector(["Center", "Top", "Bottom", "Top Left", "Top Right", "Bottom Left", "Bottom Right"],
                    string.IsNullOrWhiteSpace(_cfg.InstrumentalDotsPosition) ? "Bottom" : _cfg.InstrumentalDotsPosition, innerW, 32)
                {
                    Location = new Point(padX, ly)
                };
                pDotsPos.SelectionChanged += v => { _cfg.InstrumentalDotsPosition = v; SaveConfig(); RepositionAndRedraw(); };
                layCtrls.Add(pDotsPos);
                ly += 40;
            }

            var cLayout = new WonderCard(_cfg.DisplayMode == "Floating Lyrics" ? "Floating Lyrics Layout" : "Layout & Animation", cw, ly + 8);
            cLayout.Controls.AddRange([.. layCtrls]);
            cards.Add(cLayout);

            // Card 3: Typography
            var typCtrls = new List<Control>();
            int ty = 48;

            typCtrls.Add(MakeFieldLabel("Font Family", padX, ty));
            typCtrls.Add(MakeFieldLabel("Active Weight", padX + halfW + 12, ty));
            ty += 18;

            var ddFont = new WonderDropdown(GetSelectableFonts(), _cfg.FontFamily, halfW, 32) { Location = new Point(padX, ty) };
            ddFont.SelectionChanged += v => { _cfg.FontFamily = v; _skyEngine.InvalidateLayout(); SaveConfig(); RepositionAndRedraw(); };

            var pWeight = new WonderPillSelector(["Regular", "SemiBold", "Bold"], _cfg.ActiveWeight, halfW, 32) { Location = new Point(padX + halfW + 12, ty) };
            pWeight.SelectionChanged += v => { _cfg.ActiveWeight = v; _skyEngine.InvalidateLayout(); SaveConfig(); RepositionAndRedraw(); };
            typCtrls.AddRange([ddFont, pWeight]);
            ty += 44;

            var sActSz = new WonderSlider(_cfg.DisplayMode == "Floating Lyrics" ? "Word Size" : "Active Size", 14, 52, _cfg.ActiveFontSize, " px", 0, halfW) { Location = new Point(padX, ty) };
            sActSz.ValueChanged += v => { _cfg.ActiveFontSize = (int)v; _skyEngine.InvalidateLayout(); RepositionAndRedraw(); };
            sActSz.ValueCommitted += _ => SaveConfig();

            var sInactSz = new WonderSlider("Inactive Size", 10, 34, _cfg.InactiveFontSize, " px", 0, halfW) { Location = new Point(padX + halfW + 12, ty) };
            sInactSz.ValueChanged += v => { _cfg.InactiveFontSize = (int)v; RepositionAndRedraw(); };
            sInactSz.ValueCommitted += _ => SaveConfig();
            typCtrls.AddRange([sActSz, sInactSz]);
            ty += 58;

            var tUpper = new WonderToggle("Uppercase", _cfg.Uppercase, colW) { Location = new Point(padX, ty) };
            tUpper.Toggled += v => { _cfg.Uppercase = v; _skyEngine.InvalidateLayout(); SaveConfig(); RepositionAndRedraw(); };

            var tItal = new WonderToggle("Italic", _cfg.Italic, colW) { Location = new Point(padX + colStep, ty) };
            tItal.Toggled += v => { _cfg.Italic = v; _skyEngine.InvalidateLayout(); SaveConfig(); RepositionAndRedraw(); };
            typCtrls.AddRange([tUpper, tItal]);
            ty += 38;

            var cTypo = new WonderCard("Typography", cw, ty + 8);
            cTypo.Controls.AddRange([.. typCtrls]);
            cards.Add(cTypo);

            // Card 4: Colors & Glow
            var colCtrls = new List<Control>();
            int cy = 48;

            var tDyn = new WonderToggle("Dynamic Album Color", _cfg.DynamicArtColor, colW) { Location = new Point(padX, cy) };
            tDyn.Toggled += v => { _cfg.DynamicArtColor = v; SaveConfig(); RepositionAndRedraw(); };

            var tGlow = new WonderToggle("Text Glow", _cfg.TextGlow, colW) { Location = new Point(padX + colStep, cy) };
            tGlow.Toggled += v => { _cfg.TextGlow = v; SaveConfig(); RepositionAndRedraw(); };

            var tShad = new WonderToggle("Text Shadow", _cfg.TextShadow, colW) { Location = new Point(padX + colStep * 2, cy) };
            tShad.Toggled += v => { _cfg.TextShadow = v; SaveConfig(); RepositionAndRedraw(); };
            colCtrls.AddRange([tDyn, tGlow, tShad]);
            cy += 38;

            var sInOp = new WonderSlider("Inactive Opacity", 15, 85, _cfg.InactiveOpacityPct, "%", 0, halfW) { Location = new Point(padX, cy) };
            sInOp.ValueChanged += v => { _cfg.InactiveOpacityPct = (int)v; RepositionAndRedraw(); };
            sInOp.ValueCommitted += _ => SaveConfig();

            var sGlowStr = new WonderSlider("Glow Strength", 0.2f, 2.0f, _cfg.GlowStrength, "x", 2, halfW) { Location = new Point(padX + halfW + 12, cy) };
            sGlowStr.ValueChanged += v => { _cfg.GlowStrength = v; RepositionAndRedraw(); };
            sGlowStr.ValueCommitted += _ => SaveConfig();
            colCtrls.AddRange([sInOp, sGlowStr]);
            cy += 58;

            if (_cfg.DisplayMode == "Floating Lyrics")
            {
                var tSkyBackdrop = new WonderToggle("Word Backdrop", _cfg.SkyWordBackdrop, colW) { Location = new Point(padX, cy) };
                tSkyBackdrop.Toggled += v => { _cfg.SkyWordBackdrop = v; SaveConfig(); RepositionAndRedraw(); };

                var sSkyBackdrop = new WonderSlider("Backdrop Opacity", 0, 180, _cfg.SkyWordBackdropOpacity, "", 0, halfW) { Location = new Point(padX + halfW + 12, cy) };
                sSkyBackdrop.ValueChanged += v => { _cfg.SkyWordBackdropOpacity = (int)v; RepositionAndRedraw(); };
                sSkyBackdrop.ValueCommitted += _ => SaveConfig();
                colCtrls.AddRange([tSkyBackdrop, sSkyBackdrop]);
                cy += 44;
            }

            int chipW = (innerW - 12 * 3) / 4;
            int chipStep = chipW + 12;
            var chAct = new WonderColorChip("Active", _cfg.ActiveColor, chipW) { Location = new Point(padX, cy) };
            chAct.ColorPicked += h => { _cfg.ActiveColor = h; SaveConfig(); RepositionAndRedraw(); };

            var chInact = new WonderColorChip("Inactive", _cfg.InactiveColor, chipW) { Location = new Point(padX + chipStep, cy) };
            chInact.ColorPicked += h => { _cfg.InactiveColor = h; SaveConfig(); RepositionAndRedraw(); };

            var chGlow = new WonderColorChip("Glow", _cfg.GlowColor, chipW) { Location = new Point(padX + chipStep * 2, cy) };
            chGlow.ColorPicked += h => { _cfg.GlowColor = h; SaveConfig(); RepositionAndRedraw(); };

            var chGrad = new WonderColorChip("Gradient", _cfg.GradientColor, chipW) { Location = new Point(padX + chipStep * 3, cy) };
            chGrad.ColorPicked += h => { _cfg.GradientColor = h; SaveConfig(); RepositionAndRedraw(); };
            colCtrls.AddRange([chAct, chInact, chGlow, chGrad]);
            cy += 46;

            var cColors = new WonderCard("Colors & Glow", cw, cy + 8);
            cColors.Controls.AddRange([.. colCtrls]);
            cards.Add(cColors);

            // Card 5: Card & Backdrop
            var bgCtrls = new List<Control>();
            int by = 48;

            var pCard = new WonderPillSelector(["None", "Glass Card", "Solid Card", "Outline", "Gradient Card", "Soft Glow"], _cfg.CardStyle, innerW, 32) { Location = new Point(padX, by) };
            pCard.SelectionChanged += v => { _cfg.CardStyle = v; if (v != "None" && _cfg.CardOpacity == 0) _cfg.CardOpacity = 165; SaveConfig(); RebuildCards(preserveScroll: true); RepositionAndRedraw(); };
            bgCtrls.Add(pCard);
            by += 44;

            if (_cfg.CardStyle != "None")
            {
                var sCOp = new WonderSlider("Card Opacity", 0, 245, _cfg.CardOpacity, "", 0, colW) { Location = new Point(padX, by) };
                sCOp.ValueChanged += v => { _cfg.CardOpacity = (int)v; RepositionAndRedraw(); };
                sCOp.ValueCommitted += _ => SaveConfig();

                var sCRad = new WonderSlider("Corner Radius", 0, 40, _cfg.CornerRadius, " px", 0, colW) { Location = new Point(padX + colStep, by) };
                sCRad.ValueChanged += v => { _cfg.CornerRadius = (int)v; RepositionAndRedraw(); };
                sCRad.ValueCommitted += _ => SaveConfig();

                var sCBd = new WonderSlider("Border Width", 0, 4, _cfg.BorderWidth, " px", 0, colW) { Location = new Point(padX + colStep * 2, by) };
                sCBd.ValueChanged += v => { _cfg.BorderWidth = (int)v; RepositionAndRedraw(); };
                sCBd.ValueCommitted += _ => SaveConfig();
                bgCtrls.AddRange([sCOp, sCRad, sCBd]);
                by += 58;

                var chBg = new WonderColorChip("Card Bg", _cfg.CardColor, halfW) { Location = new Point(padX, by) };
                chBg.ColorPicked += h => { _cfg.CardColor = h; SaveConfig(); RepositionAndRedraw(); };

                var chAc = new WonderColorChip("Card Accent", _cfg.CardAccent, halfW) { Location = new Point(padX + halfW + 12, by) };
                chAc.ColorPicked += h => { _cfg.CardAccent = h; SaveConfig(); RepositionAndRedraw(); };
                bgCtrls.AddRange([chBg, chAc]);
                by += 46;
            }

            var cBg = new WonderCard("Card & Backdrop", cw, by + 8);
            cBg.Controls.AddRange([.. bgCtrls]);
            cards.Add(cBg);

            // Card 6: Word Focus & AI Analysis
            var focusCtrls = new List<Control>();
            int fy = 48;

            focusCtrls.Add(MakeFieldLabel("Word Focus Mode", padX, fy));
            fy += 18;
            var pFocusMode = new WonderPillSelector(["AI + Local", "Local Lyrics", "Audio Drop", "Off"], _cfg.FocusMode, innerW, 32) { Location = new Point(padX, fy) };
            pFocusMode.SelectionChanged += v =>
            {
                _cfg.FocusMode = v;
                if (v != "Audio Drop") _beatReactor?.Stop();
                SaveConfig();
                RebuildCards(preserveScroll: true);
            };
            focusCtrls.Add(pFocusMode);
            fy += 42;

            if (_cfg.FocusMode != "Off")
            {
                focusCtrls.Add(MakeFieldLabel("Focused Word Effect", padX, fy));
                fy += 18;
                var pFx = new WonderPillSelector(["Ghost Pop", "Halo Bloom", "Echo Ripple", "Starburst", "Kinetic Pop", "Neon Pulse"],
                    string.IsNullOrWhiteSpace(_cfg.FocusEffect) ? "Ghost Pop" : _cfg.FocusEffect, innerW, 32)
                {
                    Location = new Point(padX, fy)
                };
                pFx.SelectionChanged += v => { _cfg.FocusEffect = v; SaveConfig(); RepositionAndRedraw(); };
                focusCtrls.Add(pFx);
                fy += 42;

                _liveFocusLbl = new Label
                {
                    Text = "Focused words: waiting for track...",
                    Location = new Point(padX, fy),
                    Size = new Size(innerW, 38),
                    ForeColor = WonderTheme.Brand400,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                };
                focusCtrls.Add(_liveFocusLbl);
                fy += 44;
            }

            if (_cfg.FocusMode == "AI + Local")
            {
                focusCtrls.Add(MakeFieldLabel("Gemini API Key (optional)", padX, fy));
                focusCtrls.Add(MakeFieldLabel("Model", padX + innerW - 196, fy));
                fy += 18;

                var tbApi = MakeDarkTextBox(_cfg.GeminiApiKey, innerW - 208, v => { _cfg.GeminiApiKey = v.Trim(); SaveConfig(); }, password: true);
                tbApi.Location = new Point(padX, fy);

                string[] modelOpts = ["gemini-flash-latest", "gemini-flash-lite-latest", "gemini-3.5-flash-lite", "gemini-3.6-flash", "gemini-3.8-flash"];
                string curModel = modelOpts.Contains(_cfg.GeminiModel, StringComparer.OrdinalIgnoreCase)
                    ? _cfg.GeminiModel
                    : modelOpts[0];
                _cfg.GeminiModel = curModel;
                var ddModel = new WonderDropdown(modelOpts, curModel, 196, 32)
                {
                    Location = new Point(cw - padX - 196, fy)
                };
                ddModel.SelectionChanged += v =>
                {
                    _cfg.GeminiModel = v;
                    SaveConfig();
                    LyricsMediaSnapshot snapCopy;
                    lock (_snapLock)
                    {
                        snapCopy = _snapshot;
                        _lyrics.FocusSource = "";
                        _lyrics.FocusWords = new();
                    }
                    if (snapCopy.HasSession)
                        _ = LoadLyricsForTrackAsync(snapCopy);
                };
                focusCtrls.AddRange([tbApi, ddModel]);
                fy += 44;

                var btnReanalyze = new WonderButton("Re-Analyze Current Song", 184, 30, primary: true) { Location = new Point(padX, fy) };
                btnReanalyze.Click += (_, _) =>
                {
                    LyricsMediaSnapshot snapCopy;
                    lock (_snapLock)
                    {
                        snapCopy = _snapshot;
                        _lyrics.FocusSource = "";
                        _lyrics.FocusWords = new();
                    }
                    if (snapCopy.HasSession)
                        _ = LoadLyricsForTrackAsync(snapCopy);
                };
                focusCtrls.Add(btnReanalyze);
                fy += 38;
            }

            var cFocus = new WonderCard("Word Focus & AI", cw, fy + 8);
            cFocus.Controls.AddRange([.. focusCtrls]);
            cards.Add(cFocus);

            // Card 7: Timing Sync & Media Source
            var syncCtrls = new List<Control>();
            int sy = 48;

            var pSrc = new WonderPillSelector(["All Players", "Spotify Priority", "Spotify Only"], _cfg.SourceMode, innerW, 32) { Location = new Point(padX, sy) };
            pSrc.SelectionChanged += v => { _cfg.SourceMode = v; _reader?.SetSourceMode(v); SaveConfig(); };
            syncCtrls.Add(pSrc);
            sy += 42;

            syncCtrls.Add(MakeFieldLabel("Lyrics Provider  (Auto priority: LyricsPlus → LRCLIB → NetEase → Lyrics.ovh)", padX, sy));
            sy += 18;
            string currentProv = _cfg.LyricsProvider is "LyricsPlus (Word-Synced)" or "LRCLIB" or "NetEase" or "Lyrics.ovh"
                ? _cfg.LyricsProvider
                : "Auto (Best Synced)";
            var ddProv = new WonderDropdown(
                ["Auto (Best Synced)", "LyricsPlus (Word-Synced)", "LRCLIB", "NetEase", "Lyrics.ovh"],
                currentProv,
                innerW)
            { Location = new Point(padX, sy) };
            ddProv.SelectionChanged += v =>
            {
                _cfg.LyricsProvider = v;
                SaveConfig();
                LyricsMediaSnapshot curSnap;
                lock (_snapLock) { curSnap = _snapshot; }
                if (curSnap.HasSession && !string.IsNullOrWhiteSpace(curSnap.Title))
                    _ = LoadLyricsForTrackAsync(curSnap);
            };
            syncCtrls.Add(ddProv);
            sy += 38;

            var (initProvText, initProvColor) = GetLiveState() is var liveNow
                ? FormatActiveSource(liveNow.Lyrics, liveNow.HasSession)
                : ("Currently using: Waiting for music...", WonderTheme.TextMuted);
            _liveProviderLbl = new Label
            {
                Text = initProvText,
                Location = new Point(padX, sy),
                Size = new Size(innerW, 20),
                ForeColor = initProvColor,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            };
            syncCtrls.Add(_liveProviderLbl);
            sy += 26;

            // Song-specific timing offset (saved per song!)
            string curTrackTitle = "";
            string curTrackArtist = "";
            bool hasTrack = false;
            lock (_snapLock)
            {
                hasTrack = _snapshot.HasSession && !string.IsNullOrEmpty(_lastTrackKey);
                curTrackTitle = _snapshot.Title;
                curTrackArtist = _snapshot.Artist;
                _shownOffsetTrackKey = hasTrack ? _lastTrackKey : "";
            }

            _songOffsetLbl = MakeFieldLabel(
                hasTrack ? $"This Song Offset — {curTrackTitle}{(string.IsNullOrWhiteSpace(curTrackArtist) ? "" : $" ({curTrackArtist})")}"
                         : "This Song Offset (play a song to save per-song timing)",
                padX, sy);
            _songOffsetLbl.ForeColor = WonderTheme.Brand400;
            syncCtrls.Add(_songOffsetLbl);
            sy += 18;

            _songOffsetSlider = new WonderSlider("Song Offset", -15000, 15000, hasTrack ? GetCurrentSongOffsetMs() : 0, " ms", 0, innerW - 210) { Location = new Point(padX, sy) };
            _songOffsetSlider.ValueChanged += v =>
            {
                int snapped = (int)Math.Round(v / 50.0) * 50;
                SetCurrentSongOffsetMs(snapped);
            };
            _songOffsetSlider.ValueCommitted += v =>
            {
                int snapped = (int)Math.Round(v / 50.0) * 50;
                if (_songOffsetSlider != null && !_songOffsetSlider.IsDisposed) _songOffsetSlider.Value = snapped;
                SetCurrentSongOffsetMs(snapped);
                SaveConfig();
            };

            void NudgeSongOffset(int deltaMs)
            {
                int next = Math.Clamp(GetCurrentSongOffsetMs() + deltaMs, -15000, 15000);
                SetCurrentSongOffsetMs(next);
                if (_songOffsetSlider != null && !_songOffsetSlider.IsDisposed) _songOffsetSlider.Value = next;
                SaveConfig();
            }

            var btnSongMinus = new WonderButton("-250", 62, 32) { Location = new Point(cw - padX - 198, sy + 12) };
            btnSongMinus.Click += (_, _) => NudgeSongOffset(-250);

            var btnSongZero = new WonderButton("0 ms", 62, 32) { Location = new Point(cw - padX - 130, sy + 12) };
            btnSongZero.Click += (_, _) =>
            {
                SetCurrentSongOffsetMs(0);
                if (_songOffsetSlider != null && !_songOffsetSlider.IsDisposed) _songOffsetSlider.Value = 0;
                SaveConfig();
            };

            var btnSongPlus = new WonderButton("+250", 62, 32) { Location = new Point(cw - padX - 62, sy + 12) };
            btnSongPlus.Click += (_, _) => NudgeSongOffset(250);

            syncCtrls.AddRange([_songOffsetSlider, btnSongMinus, btnSongZero, btnSongPlus]);
            sy += 58;

            var sOff = new WonderSlider("Global Timing Offset", -15000, 15000, _cfg.SyncOffsetMs, " ms", 0, innerW - 244) { Location = new Point(padX, sy) };
            sOff.ValueChanged += v =>
            {
                _cfg.SyncOffsetMs = (int)Math.Round(v / 50.0) * 50;
                _lastStaticRenderKey = "";
                if (_window != null && !_window.IsDisposed && _visProgress > 0f) _window.Redraw();
            };
            sOff.ValueCommitted += v =>
            {
                _cfg.SyncOffsetMs = (int)Math.Round(v / 50.0) * 50;
                sOff.Value = _cfg.SyncOffsetMs;
                SaveConfig();
            };

            var btnZero = new WonderButton("0 ms", 72, 32) { Location = new Point(cw - padX - 232, sy + 12) };
            btnZero.Click += (_, _) => { _cfg.SyncOffsetMs = 0; SaveConfig(); RebuildCards(preserveScroll: true); };

            var btnClearCache = new WonderButton("Clear Cache", 148, 32, danger: true) { Location = new Point(cw - padX - 148, sy + 12) };
            btnClearCache.Click += (_, _) =>
            {
                _provider?.ClearCache();
                lock (_snapLock) { _lastTrackKey = ""; }
            };
            syncCtrls.AddRange([sOff, btnZero, btnClearCache]);
            sy += 62;

            var cSync = new WonderCard("Timing Sync & Media Source", cw, sy + 8);
            cSync.Controls.AddRange([.. syncCtrls]);
            cards.Add(cSync);

            scroll.SetContent(cards, gap: 12, preserveScroll: preserveScroll);
        }

        void ApplyPreset(string presetName)
        {
            WonderLyricsConfig? next = null;
            if (BuiltInPresets.TryGetValue(presetName, out var factory))
                next = factory();
            else if (_customPresets.TryGetValue(presetName, out var custom))
                next = custom.Clone();
            if (next == null) return;

            var keepLayer = _cfg.LayerMode;
            var keepLock = _cfg.LockPosition;
            var keepSource = _cfg.SourceMode;
            var keepProvider = _cfg.LyricsProvider;
            var keepOffset = _cfg.SyncOffsetMs;
            var keepSongOffsets = _cfg.SongOffsets;
            var keepFocus = _cfg.FocusMode;
            var keepFx = _cfg.FocusEffect;
            var keepKey = _cfg.GeminiApiKey;
            var keepModel = _cfg.GeminiModel;

            _cfg = next;
            _cfg.LayerMode = keepLayer;
            _cfg.LockPosition = keepLock;
            _cfg.SourceMode = keepSource;
            _cfg.LyricsProvider = keepProvider;
            _cfg.SyncOffsetMs = keepOffset;
            _cfg.SongOffsets = keepSongOffsets ?? new();
            _cfg.FocusMode = keepFocus;
            _cfg.FocusEffect = keepFx;
            _cfg.GeminiApiKey = keepKey;
            _cfg.GeminiModel = keepModel;
            _skyEngine.InvalidateLayout();
            SaveConfig();
            RepositionAndRedraw();
            RebuildCards(preserveScroll: true);
        }

        RebuildCards(preserveScroll: false);
        return scroll;
    }

    private void SaveCustomPreset(WonderLyricsConfig preset)
    {
        _customPresets[preset.PresetName] = preset.Clone();
        try
        {
            string path = Path.Combine(_customPresetsDir, SanitizeFileName(preset.PresetName) + ".wwl");
            File.WriteAllText(path, JsonSerializer.Serialize(preset, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private void DeleteCustomPreset(string name)
    {
        _customPresets.Remove(name);
        try
        {
            string path = Path.Combine(_customPresetsDir, SanitizeFileName(name) + ".wwl");
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "preset" : name.Trim();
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
                _cfg = JsonSerializer.Deserialize<WonderLyricsConfig>(File.ReadAllText(_cfgPath)) ?? BuiltInPresets["Floating Lyrics"]();
                if (_cfg.DisplayMode == "Floating Lyrics") _cfg.DisplayMode = "Floating Lyrics";
                if (_cfg.PresetName == "Words in the Sky") _cfg.PresetName = "Floating Lyrics";
            }
            else
            {
                _cfg = BuiltInPresets["Floating Lyrics"]();
                SaveConfig();
            }
        }
        catch { _cfg = BuiltInPresets["Floating Lyrics"](); }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        _skyEngine.Dispose();
        _pfc.Dispose();
    }
}
