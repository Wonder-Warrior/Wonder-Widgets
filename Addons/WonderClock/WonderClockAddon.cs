using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderClockAddon;

public sealed class WonderClockConfig
{
    public string PresetName { get; set; } = "Windows Lockscreen";
    public string PresetPlacement { get; set; } = "UpperCenter"; // UpperCenter | Center | TopLeft | TopRight | BottomLeft | BottomRight | CenterLeft
    public bool HasSavedPosition { get; set; } = false;
    public int PosX { get; set; } = 0;
    public int PosY { get; set; } = 0;
    public bool HasSavedAnchor { get; set; } = false;
    public double AnchorX { get; set; } = 0;
    public double AnchorY { get; set; } = 0;
    public float Scale { get; set; } = 1.00f;
    public int Opacity { get; set; } = 255;
    public int LineSpacing { get; set; } = 0;
    public string Layout { get; set; } = "Time First"; // Legacy fallback
    public string[] LineOrder { get; set; } = ["Time", "Date", "Day"];
    public string Alignment { get; set; } = "Center";  // Left | Center | Right
    public string LayerMode { get; set; } = "Desktop Wallpaper";
    public bool LockPosition { get; set; } = true;

    // Visibility (always respected across every layout!)
    public bool ShowDay { get; set; } = false;
    public bool ShowDate { get; set; } = true;
    public bool ShowTime { get; set; } = true;
    public bool ShowSeconds { get; set; } = false;
    public bool ShowAmPm { get; set; } = false;
    public bool Uppercase { get; set; } = false;

    // Typography, Sizes & Weights
    public string FontDay { get; set; } = "Segoe UI Semibold";
    public int SizeDay { get; set; } = 16;
    public bool BoldDay { get; set; } = false;
    public int DaySpacing { get; set; } = 2;

    public string FontDate { get; set; } = "Segoe UI Semibold";
    public int SizeDate { get; set; } = 16;
    public bool BoldDate { get; set; } = false;
    public string DateFormat { get; set; } = "Wednesday, November 25";

    public string FontTime { get; set; } = "Segoe UI Semibold";
    public int SizeTime { get; set; } = 76;
    public bool BoldTime { get; set; } = false;
    public string TimeFormat { get; set; } = "12h";
    public string TimeStyle { get; set; } = "Plain";

    // Colors & Glow
    public string ColorDay { get; set; } = "FFFFFF";
    public string ColorDate { get; set; } = "FFFFFF";
    public string ColorTime { get; set; } = "FFFFFF";
    public bool TextGlow { get; set; } = true;
    public string GlowColor { get; set; } = "000000";

    // Backdrop
    public string BackdropStyle { get; set; } = "None"; // None | Soft Glow | Dark Card | Outline | Pill Card | Gradient Card
    public string BackdropColor { get; set; } = "18241C";
    public string BackdropAccent { get; set; } = "FFFFFF";
    public int BackdropOpacity { get; set; } = 175;
    public int BackdropRadius { get; set; } = 22;
    public int BackdropPadding { get; set; } = 24;
    public int BackdropBorderWidth { get; set; } = 1;

    public WonderClockConfig Clone() => JsonSerializer.Deserialize<WonderClockConfig>(JsonSerializer.Serialize(this))!;
}

public sealed class WonderClockAddon : IWidgetAddon
{
    public string Id => "wonder-clock";
    public string Name => "Clock";
    public string Description => "Design your own desktop clock from scratch or pick a curated style below. Customize every font, weight, color, date/time format, line order, and backdrop — download extra fonts with one click, or export your clock as a .wwc file to share.";
    public string Version => "2.6";
    public string IconGlyph => "◷";
    public bool EnabledByDefault => true;
    public bool IsRunning => _window != null && !_window.IsDisposed;

    private static readonly string[] TimeStyles =
    [
        "Plain", "- Time -", "— Time —", "[ Time ]", "• Time •",
        "| Time |", "< Time >", "« Time »", "// Time //", ":: Time ::"
    ];

    private static readonly string[] DateFormats =
    [
        "Wednesday, November 25", "24 November, 2026", "November 24, 2026", "Nov 24, 2026",
        "24 Nov 2026", "Tuesday, Nov 24", "Tue, Nov 24", "24 / 11 / 2026",
        "11 / 24 / 2026", "2026-11-24", "24.11.2026"
    ];

    // Curated presets with rich, confident font weights, distinct palettes, and signature screen placements.
    // Any Google Font used by a preset is downloaded FIRST before the widget updates!
    private static readonly Dictionary<string, Func<WonderClockConfig>> BuiltInPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Windows Lockscreen"] = () => new WonderClockConfig
        {
            PresetName = "Windows Lockscreen", PresetPlacement = "UpperCenter", Layout = "Time First", LineOrder = ["Time", "Date", "Day"], Alignment = "Center", Scale = 1.00f,
            ShowDay = false, ShowDate = true, ShowTime = true, Uppercase = false,
            FontTime = "Segoe UI Semibold", SizeTime = 76, BoldTime = false, TimeFormat = "12h", ShowAmPm = false, TimeStyle = "Plain", ColorTime = "FFFFFF",
            FontDate = "Segoe UI Semibold", SizeDate = 16, BoldDate = false, DateFormat = "Wednesday, November 25", ColorDate = "FFFFFF",
            FontDay = "Segoe UI Semibold", SizeDay = 16, BoldDay = false, DaySpacing = 2, ColorDay = "FFFFFF",
            LineSpacing = 0, TextGlow = true, GlowColor = "000000", BackdropStyle = "None"
        },
        ["Mond Classic"] = () => new WonderClockConfig
        {
            PresetName = "Mond Classic", PresetPlacement = "Center", Layout = "Classic", LineOrder = ["Day", "Date", "Time"], Alignment = "Center", Scale = 1.00f,
            ShowDay = true, ShowDate = true, ShowTime = true, Uppercase = true,
            FontDay = "Anurati", SizeDay = 40, BoldDay = true, DaySpacing = 2, ColorDay = "FFFFFF",
            FontDate = "Quicksand", SizeDate = 14, BoldDate = true, DateFormat = "24 November, 2026", ColorDate = "E8ECEF",
            FontTime = "Quicksand", SizeTime = 14, BoldTime = true, TimeFormat = "12h", ShowAmPm = true, TimeStyle = "- Time -", ColorTime = "FFFFFF",
            LineSpacing = 5, TextGlow = true, GlowColor = "000000", BackdropStyle = "None"
        },
        ["Editorial Serif"] = () => new WonderClockConfig
        {
            PresetName = "Editorial Serif", PresetPlacement = "BottomLeft", Layout = "Classic", LineOrder = ["Day", "Date", "Time"], Alignment = "Left",
            ShowDay = true, ShowDate = true, ShowTime = true, Uppercase = true,
            FontDay = "Cinzel", SizeDay = 34, BoldDay = true, DaySpacing = 2, ColorDay = "FAF3E8",
            FontDate = "Playfair Display", SizeDate = 15, BoldDate = true, DateFormat = "November 24, 2026", ColorDate = "E5D4BD",
            FontTime = "Cinzel", SizeTime = 24, BoldTime = true, TimeFormat = "12h", ShowAmPm = true, TimeStyle = "— Time —", ColorTime = "FFFFFF",
            LineSpacing = 6, TextGlow = true, GlowColor = "000000", BackdropStyle = "None"
        },
        ["Warm Sunset"] = () => new WonderClockConfig
        {
            PresetName = "Warm Sunset", PresetPlacement = "UpperCenter", Layout = "Time First", LineOrder = ["Time", "Day", "Date"], Alignment = "Center",
            ShowDay = true, ShowDate = true, ShowTime = true, Uppercase = true,
            FontTime = "Outfit", SizeTime = 66, BoldTime = true, TimeFormat = "12h", ShowAmPm = false, TimeStyle = "Plain", ColorTime = "FFF1D6",
            FontDay = "Outfit", SizeDay = 16, BoldDay = true, DaySpacing = 4, ColorDay = "FF9F68",
            FontDate = "Plus Jakarta Sans", SizeDate = 13, BoldDate = true, DateFormat = "Nov 24, 2026", ColorDate = "FFD166",
            LineSpacing = 4, TextGlow = true, GlowColor = "3B1408", BackdropStyle = "Soft Glow", BackdropColor = "C2410C", BackdropOpacity = 165
        },
        ["Nordic Frost"] = () => new WonderClockConfig
        {
            PresetName = "Nordic Frost", PresetPlacement = "TopRight", Layout = "Time First", LineOrder = ["Time", "Date", "Day"], Alignment = "Right",
            ShowDay = false, ShowDate = true, ShowTime = true, Uppercase = false,
            FontTime = "Space Grotesk", SizeTime = 54, BoldTime = true, TimeFormat = "24h", TimeStyle = "Plain", ColorTime = "F0F9FF",
            FontDate = "Inter", SizeDate = 14, BoldDate = true, DateFormat = "Wednesday, November 25", ColorDate = "7DD3FC",
            FontDay = "Space Grotesk", SizeDay = 16, BoldDay = true, DaySpacing = 2, ColorDay = "BAE6FD",
            LineSpacing = 6, BackdropStyle = "Dark Card", BackdropColor = "0B1220", BackdropAccent = "38BDF8",
            BackdropOpacity = 195, BackdropRadius = 20, BackdropPadding = 26, BackdropBorderWidth = 2
        },
        ["Neon Green"] = () => new WonderClockConfig
        {
            PresetName = "Neon Green", PresetPlacement = "Center", Layout = "Time First", LineOrder = ["Time", "Day", "Date"], Alignment = "Center",
            ShowDay = true, ShowDate = true, ShowTime = true, Uppercase = true,
            FontTime = "Rajdhani", SizeTime = 68, BoldTime = true, TimeFormat = "12h", ShowAmPm = true, TimeStyle = "Plain", ColorTime = "3BFF53",
            FontDay = "Quicksand", SizeDay = 16, BoldDay = true, DaySpacing = 4, ColorDay = "D8FFE0",
            FontDate = "Quicksand", SizeDate = 13, BoldDate = true, DateFormat = "Tue, Nov 24", ColorDate = "76B882",
            LineSpacing = 4, TextGlow = true, GlowColor = "0B3B12", BackdropStyle = "Soft Glow", BackdropColor = "16A34A", BackdropOpacity = 155
        },
        ["Amber Terminal"] = () => new WonderClockConfig
        {
            PresetName = "Amber Terminal", PresetPlacement = "TopLeft", Layout = "Time First", LineOrder = ["Time", "Day", "Date"], Alignment = "Left",
            ShowDay = true, ShowDate = true, ShowTime = true, ShowSeconds = true, Uppercase = true,
            FontTime = "JetBrains Mono", SizeTime = 40, BoldTime = true, TimeFormat = "24h", TimeStyle = "[ Time ]", ColorTime = "FFB703",
            FontDay = "JetBrains Mono", SizeDay = 14, BoldDay = true, DaySpacing = 2, ColorDay = "FB8500",
            FontDate = "JetBrains Mono", SizeDate = 13, BoldDate = true, DateFormat = "2026-11-24", ColorDate = "E9C46A",
            LineSpacing = 6, BackdropStyle = "Outline", BackdropColor = "100C06", BackdropAccent = "FFB703",
            BackdropOpacity = 215, BackdropRadius = 12, BackdropPadding = 22, BackdropBorderWidth = 2
        },
        ["Rose Velvet"] = () => new WonderClockConfig
        {
            PresetName = "Rose Velvet", PresetPlacement = "BottomRight", Layout = "Time First", LineOrder = ["Time", "Date", "Day"], Alignment = "Center",
            ShowDay = false, ShowDate = true, ShowTime = true, Uppercase = false,
            FontTime = "Poppins", SizeTime = 38, BoldTime = true, TimeFormat = "12h", ShowAmPm = true, TimeStyle = "Plain", ColorTime = "FFF0F7",
            FontDate = "Poppins", SizeDate = 13, BoldDate = true, DateFormat = "Tue, Nov 24", ColorDate = "F9A8D4",
            FontDay = "Poppins", SizeDay = 15, BoldDay = true, DaySpacing = 2, ColorDay = "FBCFE8",
            LineSpacing = 3, BackdropStyle = "Pill Card", BackdropColor = "1E0F19", BackdropAccent = "F472B6",
            BackdropOpacity = 200, BackdropPadding = 24, BackdropBorderWidth = 2
        },
        ["Bold Poster"] = () => new WonderClockConfig
        {
            PresetName = "Bold Poster", PresetPlacement = "CenterLeft", Layout = "Time First", LineOrder = ["Time", "Day", "Date"], Alignment = "Left",
            ShowDay = true, ShowDate = true, ShowTime = true, Uppercase = true,
            FontTime = "Bebas Neue", SizeTime = 84, BoldTime = true, TimeFormat = "12h", ShowAmPm = false, TimeStyle = "Plain", ColorTime = "FFFFFF",
            FontDay = "Montserrat", SizeDay = 16, BoldDay = true, DaySpacing = 4, ColorDay = "FF5E5B",
            FontDate = "Montserrat", SizeDate = 13, BoldDate = true, DateFormat = "24.11.2026", ColorDate = "E2E8F0",
            LineSpacing = 2, TextGlow = true, GlowColor = "000000", BackdropStyle = "None"
        },
        ["Slate Desk"] = () => new WonderClockConfig
        {
            PresetName = "Slate Desk", PresetPlacement = "BottomLeft", Layout = "Time First", LineOrder = ["Time", "Day", "Date"], Alignment = "Left",
            ShowDay = true, ShowDate = true, ShowTime = true, Uppercase = false,
            FontTime = "Inter", SizeTime = 50, BoldTime = true, TimeFormat = "12h", ShowAmPm = true, TimeStyle = "Plain", ColorTime = "FFFFFF",
            FontDay = "Inter", SizeDay = 17, BoldDay = true, DaySpacing = 0, ColorDay = "CBD5E1",
            FontDate = "Inter", SizeDate = 14, BoldDate = true, DateFormat = "November 24, 2026", ColorDate = "94A3B8",
            LineSpacing = 4, BackdropStyle = "Gradient Card", BackdropColor = "0F172A", BackdropAccent = "1E293B",
            BackdropOpacity = 205, BackdropRadius = 18, BackdropPadding = 26, BackdropBorderWidth = 1
        }
    };

    private IWidgetHost? _host;
    private FontLibrary? _fonts;
    private string _cfgPath = "";
    private string _presetsDir = "";
    private WonderClockConfig _cfg = new();
    private LayeredWidgetWindow? _window;
    private System.Windows.Forms.Timer? _timer;
    private string _lastKey = "";
    private int _calcW = 480, _calcH = 160;

    // Exact floating-point anchor prevents ±1px rounding bounce when dragging Scale / Padding sliders!
    private double _anchorX, _anchorY;
    private bool _anchorInit;

    private Font? _fontDay, _fontDate, _fontTime;
    private readonly Bitmap _measureBmp = new(8, 8);
    private WonderPixelInput? _posXInput, _posYInput;

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_clock.json");
        _presetsDir = Path.Combine(host.ConfigDirectory, "ClockPresets");
        Directory.CreateDirectory(_presetsDir);
        _fonts = new FontLibrary(host.ConfigDirectory);
        LoadConfig();
    }

    private bool _starting;

    public void Start()
    {
        if (IsRunning || _starting) return;
        _starting = true;
        try
        {
            // Ensure any missing preset fonts are downloaded BEFORE creating the window.
            // Runs synchronously on startup if needed so CreateWidgetWindow() ALWAYS executes on the WinForms UI thread!
            bool needsDownload = _fonts != null && new[] { _cfg.FontDay, _cfg.FontDate, _cfg.FontTime }
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Any(f => !_fonts.IsFontAvailable(f));

            if (needsDownload)
                Task.Run(() => EnsureConfigFontsAsync(_cfg)).GetAwaiter().GetResult();

            RebuildFontsAndMeasure();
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

            _lastKey = "";
            _timer = new System.Windows.Forms.Timer { Interval = _cfg.ShowSeconds ? 1000 : 2500 };
            _timer.Tick += (_, _) => CheckClockTick();
            _timer.Start();
        }
        finally
        {
            _starting = false;
        }
    }

    private async Task EnsureConfigFontsAsync(WonderClockConfig cfg)
    {
        if (_fonts == null) return;
        foreach (var f in new[] { cfg.FontDay, cfg.FontDate, cfg.FontTime }.Distinct(StringComparer.OrdinalIgnoreCase))
            await _fonts.EnsureFontDownloadedAsync(f);
    }

    private void ApplyPresetPlacement(string placement)
    {
        var b = GetScreenBounds();
        const int marginX = 64;
        const int marginTop = 58;
        const int marginBottom = 92;

        switch (placement)
        {
            case "UpperCenter":
                _cfg.PosX = b.X + (b.Width - _calcW) / 2;
                _cfg.PosY = b.Y + (int)(b.Height * 0.13);
                break;
            case "TopLeft":
                _cfg.PosX = b.X + marginX;
                _cfg.PosY = b.Y + marginTop;
                break;
            case "TopRight":
                _cfg.PosX = b.Right - _calcW - marginX;
                _cfg.PosY = b.Y + marginTop;
                break;
            case "BottomLeft":
                _cfg.PosX = b.X + marginX;
                _cfg.PosY = b.Bottom - _calcH - marginBottom;
                break;
            case "BottomRight":
                _cfg.PosX = b.Right - _calcW - marginX;
                _cfg.PosY = b.Bottom - _calcH - marginBottom;
                break;
            case "CenterLeft":
                _cfg.PosX = b.X + marginX;
                _cfg.PosY = b.Y + (b.Height - _calcH) / 2;
                break;
            default: // Center
                _cfg.PosX = b.X + (b.Width - _calcW) / 2;
                _cfg.PosY = b.Y + (b.Height - _calcH) / 2;
                break;
        }
    }

    private void CaptureAnchorFromPos()
    {
        _anchorY = _cfg.PosY + _calcH * 0.5;
        _anchorX = _cfg.Alignment switch
        {
            "Left"  => _cfg.PosX,
            "Right" => _cfg.PosX + _calcW,
            _       => _cfg.PosX + _calcW * 0.5
        };
        _anchorInit = true;
        _cfg.AnchorX = _anchorX;
        _cfg.AnchorY = _anchorY;
        _cfg.HasSavedAnchor = true;
    }

    private void ApplyAnchorToPos()
    {
        if (!_anchorInit) { CaptureAnchorFromPos(); return; }
        _cfg.PosY = (int)Math.Round(_anchorY - _calcH * 0.5);
        _cfg.PosX = _cfg.Alignment switch
        {
            "Left"  => (int)Math.Round(_anchorX),
            "Right" => (int)Math.Round(_anchorX - _calcW),
            _       => (int)Math.Round(_anchorX - _calcW * 0.5)
        };
        if (_posXInput != null && !_posXInput.IsDisposed) _posXInput.Value = _cfg.PosX;
        if (_posYInput != null && !_posYInput.IsDisposed) _posYInput.Value = _cfg.PosY;
    }

    private void CreateWidgetWindow()
    {
        DisposeWidgetWindow();
        _window = new LayeredWidgetWindow("Wonder Widgets - Clock", _cfg.PosX, _cfg.PosY, _calcW, _calcH)
        {
            LockPosition = _cfg.LockPosition,
            LayerMode = _cfg.LayerMode,
            MasterOpacity = (byte)Math.Clamp(_cfg.Opacity, 25, 255)
        };
        _window.RenderFrame += OnRender;
        _window.DisplaySettingsChanged += () =>
        {
            // Recover cleanly after fullscreen games or display resolution changes!
            if (_window == null || _window.IsDisposed) return;
            RebuildFontsAndMeasure(rebuildFonts: false);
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

    public void Stop()
    {
        _timer?.Stop();
        _timer?.Dispose();
        _timer = null;
        DisposeWidgetWindow();
        DisposeFonts();
    }

    public void AutoCenter()
    {
        CenterX(save: false);
        CenterY(save: true);
    }

    public void CenterX(bool save = true)
    {
        RebuildFontsAndMeasure();
        var b = GetScreenBounds();
        _cfg.PosX = b.X + (b.Width - _calcW) / 2;
        _cfg.HasSavedPosition = true;
        CaptureAnchorFromPos();
        if (_posXInput != null && !_posXInput.IsDisposed) _posXInput.Value = _cfg.PosX;
        ApplyLive(save, keepAnchor: false);
    }

    public void CenterY(bool save = true)
    {
        RebuildFontsAndMeasure();
        var b = GetScreenBounds();
        _cfg.PosY = b.Y + (b.Height - _calcH) / 2;
        _cfg.HasSavedPosition = true;
        CaptureAnchorFromPos();
        if (_posYInput != null && !_posYInput.IsDisposed) _posYInput.Value = _cfg.PosY;
        ApplyLive(save, keepAnchor: false);
    }

    private Rectangle GetScreenBounds() =>
        (_window != null && !_window.IsDisposed ? Screen.FromHandle(_window.Handle) : Screen.PrimaryScreen)!.Bounds;

    public void ResetDefaults()
    {
        _cfg = BuiltInPresets["Windows Lockscreen"]();
        _cfg.LockPosition = true;
        _cfg.HasSavedPosition = false;
        RebuildFontsAndMeasure();
        ApplyPresetPlacement(_cfg.PresetPlacement);
        CaptureAnchorFromPos();
        SaveConfig();
        ApplyLive(save: false, keepAnchor: false);
    }

    private void CheckClockTick()
    {
        if (_cfg.LayerMode == "Desktop Wallpaper" && _window != null && Win32.IsDesktopOccluded(_window.Handle))
            return;

        string key = _cfg.ShowSeconds ? DateTime.Now.ToString("yyyyMMddHHmmss") : DateTime.Now.ToString("yyyyMMddHHmm");
        if (key != _lastKey)
        {
            _lastKey = key;
            int oldW = _calcW, oldH = _calcH;
            RebuildFontsAndMeasure(rebuildFonts: false);
            if (_calcW != oldW || _calcH != oldH)
                ApplyAnchorToPos();
            _window?.UpdateBoundsAndRedraw(_cfg.PosX, _cfg.PosY, _calcW, _calcH);
        }
    }

    private void ApplyLive(bool save = false, bool keepAnchor = true)
    {
        if (!IsRunning || _window == null)
        {
            if (save) SaveConfig();
            return;
        }

        RebuildFontsAndMeasure();
        if (keepAnchor) ApplyAnchorToPos();
        else CaptureAnchorFromPos();

        if (save) SaveConfig();

        bool layerChanged = _window.LayerMode != _cfg.LayerMode;
        if (layerChanged)
        {
            CreateWidgetWindow();
            return;
        }

        if (_timer != null) _timer.Interval = _cfg.ShowSeconds ? 1000 : 2500;
        _window.LockPosition = _cfg.LockPosition;
        _window.MasterOpacity = (byte)Math.Clamp(_cfg.Opacity, 25, 255);
        _window.UpdateBoundsAndRedraw(_cfg.PosX, _cfg.PosY, _calcW, _calcH);
    }

    private List<(string Text, Font Font, Color Color, bool FauxBold)> BuildActiveLines()
    {
        var list = new List<(string, Font, Color, bool)>(3);
        if (_fontDay == null || _fontDate == null || _fontTime == null) return list;
        var now = DateTime.Now;

        string dayStr = now.ToString("dddd");
        if (_cfg.Uppercase) dayStr = dayStr.ToUpperInvariant();
        dayStr = AddSpacing(dayStr, _cfg.DaySpacing);

        string dateStr = FormatDate(now, _cfg.DateFormat);
        if (_cfg.Uppercase) dateStr = dateStr.ToUpperInvariant();

        string timeStr = FormatTime(now);
        bool fauxDay  = _cfg.BoldDay  && !(_fonts?.HasNativeBold(_cfg.FontDay)  ?? true);
        bool fauxDate = _cfg.BoldDate && !(_fonts?.HasNativeBold(_cfg.FontDate) ?? true);
        bool fauxTime = _cfg.BoldTime && !(_fonts?.HasNativeBold(_cfg.FontTime) ?? true);

        var dayItem  = (dayStr,  _fontDay,  WonderTheme.FromHex(_cfg.ColorDay),  fauxDay);
        var dateItem = (dateStr, _fontDate, WonderTheme.FromHex(_cfg.ColorDate), fauxDate);
        var timeItem = (timeStr, _fontTime, WonderTheme.FromHex(_cfg.ColorTime), fauxTime);

        // Honor drag-and-drop LineOrder (with legacy Layout fallback for older .wwc files)
        string[] order = _cfg.LineOrder is { Length: > 0 }
            ? _cfg.LineOrder
            : (_cfg.Layout == "Classic" ? ["Day", "Date", "Time"]
              : _cfg.Layout == "Date Top" ? ["Date", "Time", "Day"]
              : ["Time", "Day", "Date"]);

        foreach (var part in order)
        {
            if (part.Equals("Day", StringComparison.OrdinalIgnoreCase) && _cfg.ShowDay) list.Add(dayItem);
            else if (part.Equals("Date", StringComparison.OrdinalIgnoreCase) && _cfg.ShowDate) list.Add(dateItem);
            else if (part.Equals("Time", StringComparison.OrdinalIgnoreCase) && _cfg.ShowTime) list.Add(timeItem);
        }

        if (list.Count == 0) list.Add(timeItem);
        return list;
    }

    private void RebuildFontsAndMeasure(bool rebuildFonts = true)
    {
        if (rebuildFonts && _fonts != null)
        {
            DisposeFonts();
            float s = Math.Clamp(_cfg.Scale, 0.45f, 2.50f);
            _fontDay  = _fonts.CreateFont(_cfg.FontDay,  MathF.Max(10f, _cfg.SizeDay * s),  _cfg.BoldDay  ? FontStyle.Bold : FontStyle.Regular);
            _fontDate = _fonts.CreateFont(_cfg.FontDate, MathF.Max(8f,  _cfg.SizeDate * s), _cfg.BoldDate ? FontStyle.Bold : FontStyle.Regular);
            _fontTime = _fonts.CreateFont(_cfg.FontTime, MathF.Max(8f,  _cfg.SizeTime * s), _cfg.BoldTime ? FontStyle.Bold : FontStyle.Regular);
        }

        var lines = BuildActiveLines();
        using var g = Graphics.FromImage(_measureBmp);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        float maxW = 120f;
        float totalH = 0f;
        float gap = _cfg.LineSpacing * _cfg.Scale;

        for (int i = 0; i < lines.Count; i++)
        {
            var sz = g.MeasureString(lines[i].Text, lines[i].Font, 4000, StringFormat.GenericTypographic);
            // Extra overhang safety margin for wide geometric display fonts (e.g. Anurati on WEDNESDAY)
            float safeW = sz.Width + lines[i].Font.Size * 0.45f;
            if (safeW > maxW) maxW = safeW;
            totalH += sz.Height;
            if (i > 0) totalH += gap;
        }

        float basePad = _cfg.BackdropStyle == "None" ? 18f : _cfg.BackdropPadding;
        int padX = _cfg.BackdropStyle == "Soft Glow"
            ? (int)MathF.Ceiling((basePad + 76f) * _cfg.Scale)
            : (int)MathF.Ceiling((basePad + 12f) * _cfg.Scale);
        int padY = _cfg.BackdropStyle == "Soft Glow"
            ? (int)MathF.Ceiling((basePad + 58f) * _cfg.Scale)
            : (int)MathF.Ceiling(basePad * _cfg.Scale);

        _calcW = Math.Clamp((int)MathF.Ceiling(maxW) + padX * 2, 140, 3200);
        _calcH = Math.Clamp((int)MathF.Ceiling(totalH) + padY * 2, 60, 1400);
    }

    private void OnRender(Graphics g, int w, int h)
    {
        var lines = BuildActiveLines();
        if (lines.Count == 0) return;

        // 1. Backdrop
        int op = Math.Clamp(_cfg.BackdropOpacity, 0, 245);
        if (_cfg.BackdropStyle != "None" && op > 0)
        {
            var fillCol = WonderTheme.FromHex(_cfg.BackdropColor, op);
            var accCol  = WonderTheme.FromHex(_cfg.BackdropAccent, Math.Min(230, op + 20));
            float bw    = Math.Clamp(_cfg.BackdropBorderWidth, 0, 4);
            float rad   = _cfg.BackdropStyle == "Pill Card" ? h * 0.5f : _cfg.BackdropRadius;

            if (_cfg.BackdropStyle == "Soft Glow")
            {
                // Lush, smooth radial glow with FocusScales so the core visibly illuminates behind the text
                // while fading seamlessly to 0% alpha at the outer boundary (zero rings or hard edges).
                using var path = new GraphicsPath();
                path.AddEllipse(1, 1, Math.Max(8, w - 2), Math.Max(8, h - 2));
                using var pgb = new PathGradientBrush(path)
                {
                    CenterPoint = new PointF(w * 0.5f, h * 0.5f),
                    FocusScales = new PointF(0.32f, 0.28f),
                    InterpolationColors = new ColorBlend
                    {
                        Colors =
                        [
                            Color.FromArgb(0, fillCol.R, fillCol.G, fillCol.B),
                            Color.FromArgb((int)(op * 0.16f), fillCol.R, fillCol.G, fillCol.B),
                            Color.FromArgb((int)(op * 0.50f), fillCol.R, fillCol.G, fillCol.B),
                            Color.FromArgb((int)(op * 0.86f), fillCol.R, fillCol.G, fillCol.B),
                            fillCol
                        ],
                        Positions = [0f, 0.22f, 0.48f, 0.76f, 1f]
                    }
                };
                g.FillPath(pgb, path);
            }
            else if (_cfg.BackdropStyle is "Dark Card" or "Pill Card")
            {
                using var path = WonderTheme.RoundRect(new RectangleF(2, 2, w - 4, h - 4), rad);
                using var br = new SolidBrush(fillCol);
                g.FillPath(br, path);
                if (bw > 0)
                {
                    using var pen = new Pen(Color.FromArgb(Math.Min(150, op), accCol), bw);
                    g.DrawPath(pen, path);
                }
            }
            else if (_cfg.BackdropStyle == "Gradient Card")
            {
                using var path = WonderTheme.RoundRect(new RectangleF(2, 2, w - 4, h - 4), rad);
                using var grad = new LinearGradientBrush(new RectangleF(0, 0, w, h), fillCol, Color.FromArgb(op, accCol), 25f);
                g.FillPath(grad, path);
                if (bw > 0)
                {
                    using var pen = new Pen(Color.FromArgb(Math.Min(170, op), accCol), bw);
                    g.DrawPath(pen, path);
                }
            }
            else if (_cfg.BackdropStyle == "Outline")
            {
                using var path = WonderTheme.RoundRect(new RectangleF(3, 3, w - 6, h - 6), rad);
                using var pen = new Pen(accCol, MathF.Max(1.2f, bw));
                g.DrawPath(pen, path);
            }
        }

        // 2. Render clock lines
        float padX = _cfg.BackdropStyle == "Soft Glow"
            ? (76f + _cfg.BackdropPadding) * _cfg.Scale
            : (_cfg.BackdropStyle == "None" ? 18f : _cfg.BackdropPadding + 12f) * _cfg.Scale;
        float gap = _cfg.LineSpacing * _cfg.Scale;

        var heights = new float[lines.Count];
        float sumH = 0f;
        for (int i = 0; i < lines.Count; i++)
        {
            heights[i] = g.MeasureString(lines[i].Text, lines[i].Font, 4000, StringFormat.GenericTypographic).Height;
            sumH += heights[i];
            if (i > 0) sumH += gap;
        }

        using var fmt = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = _cfg.Alignment switch
            {
                "Left"  => StringAlignment.Near,
                "Right" => StringAlignment.Far,
                _       => StringAlignment.Center
            },
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoClip | StringFormatFlags.NoWrap
        };

        float y = (h - sumH) * 0.5f;
        Color glowCol = WonderTheme.FromHex(_cfg.GlowColor);

        for (int i = 0; i < lines.Count; i++)
        {
            var (text, font, col, fauxBold) = lines[i];
            float opticalShiftX = 0f;
            if (_cfg.Alignment == "Center" && !string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var path = new GraphicsPath();
                    float emSize = font.SizeInPoints * g.DpiY / 72f;
                    path.AddString(text, font.FontFamily, (int)font.Style, emSize, PointF.Empty, StringFormat.GenericTypographic);
                    var ink = path.GetBounds();
                    if (ink.Width > 1f)
                    {
                        float advW = g.MeasureString(text, font, 4000, StringFormat.GenericTypographic).Width;
                        opticalShiftX = (advW * 0.5f) - (ink.X + ink.Width * 0.5f);
                    }
                }
                catch { }
            }

            var rect = new RectangleF(padX + opticalShiftX, y, MathF.Max(20f, w - padX * 2f), heights[i]);

            if (_cfg.TextGlow)
            {
                using var sh = new SolidBrush(Color.FromArgb(105, glowCol));
                g.DrawString(text, font, sh, new RectangleF(rect.X, rect.Y + 2f, rect.Width, rect.Height), fmt);
                using var gl = new SolidBrush(Color.FromArgb(46, glowCol));
                g.DrawString(text, font, gl, new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), fmt);
            }
            using var br = new SolidBrush(col);
            g.DrawString(text, font, br, rect, fmt);
            if (fauxBold)
            {
                // Crisp subpixel weight boost for single-weight display fonts (e.g. Anurati, Bebas Neue)
                float off = Math.Clamp(font.Size * 0.028f, 0.55f, 1.4f);
                g.DrawString(text, font, br, new RectangleF(rect.X + off, rect.Y, rect.Width, rect.Height), fmt);
                g.DrawString(text, font, br, new RectangleF(rect.X, rect.Y + off * 0.6f, rect.Width, rect.Height), fmt);
            }
            y += heights[i] + gap;
        }
    }

    private string FormatTime(DateTime now)
    {
        string fmt = _cfg.TimeFormat == "24h"
            ? (_cfg.ShowSeconds ? "HH:mm:ss" : "HH:mm")
            : (_cfg.ShowSeconds
                ? (_cfg.ShowAmPm ? "h:mm:ss tt" : "h:mm:ss")
                : (_cfg.ShowAmPm ? "h:mm tt" : "h:mm"));
        string core = now.ToString(fmt);
        if (_cfg.Uppercase) core = core.ToUpperInvariant();
        return _cfg.TimeStyle switch
        {
            "- Time -"   => $"- {core} -",
            "— Time —"   => $"— {core} —",
            "[ Time ]"   => $"[ {core} ]",
            "• Time •"   => $"• {core} •",
            "| Time |"   => $"| {core} |",
            "< Time >"   => $"< {core} >",
            "« Time »"   => $"« {core} »",
            "// Time //" => $"// {core} //",
            ":: Time ::" => $":: {core} ::",
            _            => core
        };
    }

    private static string FormatDate(DateTime now, string pattern) => pattern switch
    {
        "Wednesday, November 25" => now.ToString("dddd, MMMM d"),
        "November 24, 2026"      => now.ToString("MMMM dd, yyyy"),
        "Nov 24, 2026"           => now.ToString("MMM dd, yyyy"),
        "24 Nov 2026"            => now.ToString("dd MMM yyyy"),
        "Tuesday, Nov 24"        => now.ToString("dddd, MMM dd"),
        "Tue, Nov 24"            => now.ToString("ddd, MMM dd"),
        "24 / 11 / 2026"         => now.ToString("dd / MM / yyyy"),
        "11 / 24 / 2026"         => now.ToString("MM / dd / yyyy"),
        "2026-11-24"             => now.ToString("yyyy-MM-dd"),
        "24.11.2026"             => now.ToString("dd.MM.yyyy"),
        _                        => $"{now:dd}  {now:MMMM},  {now:yyyy}."
    };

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
        try
        {
            File.WriteAllText(Path.Combine(_presetsDir, ".hidden.json"),
                JsonSerializer.Serialize(hidden.ToArray(), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static string SanitizePresetName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Trim();
    }

    private void SaveCurrentPresetAs(string name)
    {
        name = SanitizePresetName(name);
        if (string.IsNullOrWhiteSpace(name)) return;
        var copy = _cfg.Clone();
        copy.PresetName = name;
        File.WriteAllText(Path.Combine(_presetsDir, name + ".wwc"),
            JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true }));
        var hidden = LoadHiddenPresets();
        if (hidden.Remove(name)) SaveHiddenPresets(hidden);
        _cfg.PresetName = name;
        SaveConfig();
    }

    private void DeletePreset(string name)
    {
        string p1 = Path.Combine(_presetsDir, name + ".wwc");
        string p2 = Path.Combine(_presetsDir, name + ".wwclock.json");
        try { if (File.Exists(p1)) File.Delete(p1); } catch { }
        try { if (File.Exists(p2)) File.Delete(p2); } catch { }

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
            foreach (var f in Directory.GetFiles(_presetsDir, "*.wwc").Concat(Directory.GetFiles(_presetsDir, "*.wwclock.json")))
            {
                string n = Path.GetFileName(f)
                    .Replace(".wwclock.json", "", StringComparison.OrdinalIgnoreCase)
                    .Replace(".wwc", "", StringComparison.OrdinalIgnoreCase);
                if (!names.Contains(n, StringComparer.OrdinalIgnoreCase))
                    names.Add(n);
            }
        }
        if (names.Count == 0) names.Add("Windows Lockscreen");
        return [.. names];
    }

    private async Task LoadPresetByNameAsync(string name)
    {
        string keepLayer = _cfg.LayerMode;
        bool keepLock = _cfg.LockPosition;

        WonderClockConfig? next = null;
        bool isBuiltIn = false;

        string p1 = Path.Combine(_presetsDir, name + ".wwc");
        string p2 = Path.Combine(_presetsDir, name + ".wwclock.json");
        string? customPath = File.Exists(p1) ? p1 : (File.Exists(p2) ? p2 : null);

        if (customPath != null)
        {
            try { next = JsonSerializer.Deserialize<WonderClockConfig>(File.ReadAllText(customPath)); }
            catch { }
        }
        else if (BuiltInPresets.TryGetValue(name, out var factory))
        {
            next = factory();
            isBuiltIn = true;
        }

        if (next == null) return;

        // Download any required preset fonts FIRST before showing/updating the widget!
        await EnsureConfigFontsAsync(next);

        next.PresetName = name;
        next.LayerMode = keepLayer;
        next.LockPosition = keepLock;
        _cfg = next;

        RebuildFontsAndMeasure();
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
        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        int cw = Math.Max(580, contentWidth);
        int innerW = cw - 36;
        int colGap = 14;
        int colW = (innerW - colGap * 2) / 3;
        int colStep = colW + colGap;

        void RebuildCards(bool preserveScroll)
        {
            var cards = new List<Control>();
            string[] fonts = _fonts?.GetSelectableFonts() ?? ["Anurati", "Quicksand", "Segoe UI Light", "Segoe UI", "Consolas", "Arial"];

        // Elaborate, user-friendly Header Info Card
        var cInfo = new WonderCard("", cw, 92);
        cInfo.Controls.Add(new Label
        {
            Text = $"{IconGlyph}  {Name}   v{Version}",
            Location = new Point(18, 14),
            AutoSize = true,
            ForeColor = WonderTheme.Brand400,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontTitle
        });
        cInfo.Controls.Add(new Label
        {
            Text = Description,
            Location = new Point(18, 38),
            Size = new Size(cw - 36, 46),
            ForeColor = WonderTheme.TextMuted,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        });
        cards.Add(cInfo);

        // Card 1: Clock Presets + Save / Save As / Rename / Delete / Import / Export (.wwc)
        var cPresets = new WonderCard("Clock Presets", cw, 144);
        int pDdW = innerW - 234; var ddPreset = new WonderDropdown(GetAllPresetNames(), _cfg.PresetName, pDdW, 34) { Location = new Point(18, 50) };
        ddPreset.SelectionChanged += async name =>
        {
            await LoadPresetByNameAsync(name);
            _host?.OpenDashboard(Id);
        };

        var btnSave = new WonderButton("Save", 108, 34, primary: true) { Location = new Point(18 + pDdW + 10, 50) };
        btnSave.Click += (_, _) =>
        {
            string target = string.IsNullOrWhiteSpace(_cfg.PresetName) ? "Custom" : _cfg.PresetName;
            SaveCurrentPresetAs(target);
            ddPreset.SetItems(GetAllPresetNames(), target);
        };

        var btnSaveAs = new WonderButton("Save As", 106, 34) { Location = new Point(18 + pDdW + 128, 50) };
        btnSaveAs.Click += (_, _) =>
        {
            using var dlg = new PresetNameDialog("Save Preset As", _cfg.PresetName);
            if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
            {
                SaveCurrentPresetAs(dlg.EnteredName);
                ddPreset.SetItems(GetAllPresetNames(), _cfg.PresetName);
            }
        };

        int pBtnW = (innerW - 30) / 4; var btnRename = new WonderButton("Rename", pBtnW, 34) { Location = new Point(18, 94) };
        btnRename.Click += (_, _) =>
        {
            string oldName = _cfg.PresetName;
            using var dlg = new PresetNameDialog("Rename Preset", oldName);
            if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
            {
                string newName = SanitizePresetName(dlg.EnteredName);
                if (!string.IsNullOrWhiteSpace(newName) && !newName.Equals(oldName, StringComparison.OrdinalIgnoreCase))
                {
                    SaveCurrentPresetAs(newName);
                    DeletePreset(oldName);
                    ddPreset.SetItems(GetAllPresetNames(), newName);
                }
            }
        };

        var btnDelete = new WonderButton("Delete", pBtnW, 34, danger: true) { Location = new Point(18 + (pBtnW + 10), 94) };
        btnDelete.Click += async (_, _) =>
        {
            string toDelete = _cfg.PresetName;
            DeletePreset(toDelete);
            var remaining = GetAllPresetNames();
            string nextName = remaining.FirstOrDefault(x => !x.Equals(toDelete, StringComparison.OrdinalIgnoreCase)) ?? "Windows Lockscreen";
            await LoadPresetByNameAsync(nextName);
            _host?.OpenDashboard(Id);
        };

        var btnImport = new WonderButton("Import", pBtnW, 34) { Location = new Point(18 + (pBtnW + 10) * 2, 94) };
        btnImport.Click += async (_, _) =>
        {
            using var dlg = new OpenFileDialog { Title = "Import Clock", Filter = "Wonder Clock (*.wwc)|*.wwc|All JSON (*.wwc;*.json)|*.wwc;*.json" };
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                try
                {
                    var imported = JsonSerializer.Deserialize<WonderClockConfig>(File.ReadAllText(dlg.FileName));
                    if (imported != null)
                    {
                        string name = SanitizePresetName(Path.GetFileNameWithoutExtension(dlg.FileName).Replace(".wwclock", ""));
                        imported.PresetName = name;
                        File.WriteAllText(Path.Combine(_presetsDir, name + ".wwc"),
                            JsonSerializer.Serialize(imported, new JsonSerializerOptions { WriteIndented = true }));
                        await LoadPresetByNameAsync(name);
                        _host?.OpenDashboard(Id);
                    }
                }
                catch { }
            }
        };

        var btnExport = new WonderButton("Export", innerW - (pBtnW + 10) * 3, 34) { Location = new Point(18 + (pBtnW + 10) * 3, 94) };
        btnExport.Click += (_, _) =>
        {
            using var dlg = new SaveFileDialog
            {
                Title = "Export Clock",
                Filter = "Wonder Clock (*.wwc)|*.wwc",
                FileName = $"{_cfg.PresetName}.wwc"
            };
            if (dlg.ShowDialog() == DialogResult.OK)
                File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true }));
        };

        cPresets.Controls.AddRange([ddPreset, btnSave, btnSaveAs, btnRename, btnDelete, btnImport, btnExport]);
        cards.Add(cPresets);

        // Card 2: Position, Scale & Layout
        var cLayout = new WonderCard("Position, Scale & Layout", cw, 286);
        string[] currentOrder = _cfg.LineOrder is { Length: 3 } ? _cfg.LineOrder : ["Time", "Date", "Day"];
        var pOrder = new WonderReorderList(currentOrder, cw - 36, 36) { Location = new Point(18, 49) };
        pOrder.OrderChanged += order => { _cfg.LineOrder = order; ApplyLive(save: false); };
        pOrder.OrderCommitted += order => { _cfg.LineOrder = order; ApplyLive(save: true); };

        int xyW = (innerW - 210) / 2; _posXInput = new WonderPixelInput("X", -3840, 7680, _cfg.PosX, 10, xyW) { Location = new Point(18, 94) };
        _posXInput.ValueChanged += v => { _cfg.PosX = v; _cfg.HasSavedPosition = true; ApplyLive(save: true, keepAnchor: false); };

        _posYInput = new WonderPixelInput("Y", -2160, 4320, _cfg.PosY, 10, xyW) { Location = new Point(18 + xyW + 10, 94) };
        _posYInput.ValueChanged += v => { _cfg.PosY = v; _cfg.HasSavedPosition = true; ApplyLive(save: true, keepAnchor: false); };

        var btnCX = new WonderButton("Center X", 92, 34, primary: true) { Location = new Point(18 + xyW * 2 + 20, 94) };
        btnCX.Click += (_, _) => CenterX(save: true);

        var btnCY = new WonderButton("Center Y", innerW - (xyW * 2 + 118), 34, primary: true) { Location = new Point(18 + xyW * 2 + 118, 94) };
        btnCY.Click += (_, _) => CenterY(save: true);

        int alignW = innerW - 268; var pAlign = new WonderPillSelector(["Left", "Center", "Right"], _cfg.Alignment, alignW, 32) { Location = new Point(18, 138) };
        pAlign.SelectionChanged += v => { _cfg.Alignment = v; CaptureAnchorFromPos(); ApplyLive(save: true, keepAnchor: false); };

        var tLock = new WonderToggle("Lock Position", _cfg.LockPosition, 154) { Location = new Point(18 + alignW + 16, 140) };
        tLock.Toggled += v => { _cfg.LockPosition = v; ApplyLive(save: true); };

        var btnReset = new WonderButton("Reset", 86, 32, danger: true) { Location = new Point(cw - 104, 138) };
        btnReset.Click += (_, _) => { ResetDefaults(); _host?.OpenDashboard(Id); };

        var sScale = new WonderSlider("Scale", 0.50f, 2.20f, _cfg.Scale, "x", 2, colW) { Location = new Point(18, 182) };
        sScale.ValueChanged += v => { _cfg.Scale = v; ApplyLive(save: false); };
        sScale.ValueCommitted += _ => SaveConfig();

        var sOp = new WonderSlider("Opacity", 30, 255, _cfg.Opacity, "", 0, colW) { Location = new Point(18 + colStep, 182) };
        sOp.ValueChanged += v => { _cfg.Opacity = (int)v; ApplyLive(save: false); };
        sOp.ValueCommitted += _ => SaveConfig();

        var sGap = new WonderSlider("Line Spacing", 0, 28, _cfg.LineSpacing, " px", 0, colW) { Location = new Point(18 + colStep * 2, 182) };
        sGap.ValueChanged += v => { _cfg.LineSpacing = (int)v; ApplyLive(save: false); };
        sGap.ValueCommitted += _ => SaveConfig();

        var pLayer = new WonderPillSelector(["Desktop Wallpaper", "Normal Window", "Always on Top"], _cfg.LayerMode, cw - 36, 32) { Location = new Point(18, 238) };
        pLayer.SelectionChanged += v => { _cfg.LayerMode = v; ApplyLive(save: true); };

        cLayout.Controls.AddRange([pOrder, _posXInput, _posYInput, btnCX, btnCY, pAlign, tLock, btnReset, sScale, sOp, sGap, pLayer]);
        cards.Add(cLayout);

        // Card 3: Fonts, Sizes & Weights + Get Fonts! (context-aware: hides AM/PM in 24h & Day Spacing when Day is off)
        var fontCtrls = new List<Control>();
        var btnGetFonts = new WonderButton("+ Get Fonts", 104, 26, primary: true) { Location = new Point(cw - 122, 8) };
        btnGetFonts.Click += (_, _) =>
        {
            if (_fonts == null) return;
            using var dlg = new FontDownloadForm(_fonts, () => _host?.OpenDashboard(Id));
            dlg.ShowDialog(scroll.FindForm());
        };
        fontCtrls.Add(btnGetFonts);

        // Row 1: Visibility toggles
        var tShowDay = new WonderToggle("Day", _cfg.ShowDay, 100) { Location = new Point(18, 52) };
        tShowDay.Toggled += v => { _cfg.ShowDay = v; ApplyLive(save: true); RebuildCards(preserveScroll: true); };
        var tShowDate = new WonderToggle("Date", _cfg.ShowDate, 100) { Location = new Point(128, 52) };
        tShowDate.Toggled += v => { _cfg.ShowDate = v; ApplyLive(save: true); };
        var tShowTime = new WonderToggle("Time", _cfg.ShowTime, 100) { Location = new Point(238, 52) };
        tShowTime.Toggled += v => { _cfg.ShowTime = v; ApplyLive(save: true); };
        var tSec = new WonderToggle("Seconds", _cfg.ShowSeconds, 120) { Location = new Point(348, 52) };
        tSec.Toggled += v => { _cfg.ShowSeconds = v; ApplyLive(save: true); };
        fontCtrls.AddRange([tShowDay, tShowDate, tShowTime, tSec]);
        if (_cfg.TimeFormat == "12h")
        {
            var tAmPm = new WonderToggle("AM/PM", _cfg.ShowAmPm, 110) { Location = new Point(474, 52) };
            tAmPm.Toggled += v => { _cfg.ShowAmPm = v; ApplyLive(save: true); };
            fontCtrls.Add(tAmPm);
        }

        // Row 2: Bold weight toggles
        var tBoldDay = new WonderToggle("Bold Day", _cfg.BoldDay, colW) { Location = new Point(18, 92) };
        tBoldDay.Toggled += v => { _cfg.BoldDay = v; ApplyLive(save: true); };
        var tBoldDate = new WonderToggle("Bold Date", _cfg.BoldDate, colW) { Location = new Point(18 + colStep, 92) };
        tBoldDate.Toggled += v => { _cfg.BoldDate = v; ApplyLive(save: true); };
        var tBoldTime = new WonderToggle("Bold Time", _cfg.BoldTime, colW) { Location = new Point(18 + colStep * 2, 92) };
        tBoldTime.Toggled += v => { _cfg.BoldTime = v; ApplyLive(save: true); };
        fontCtrls.AddRange([tBoldDay, tBoldDate, tBoldTime]);

        // Row 3: Font selection (placed after toggles and bold options!)
        var ddDay = new WonderDropdown(fonts, _cfg.FontDay, colW) { Location = new Point(18, 134) };
        ddDay.SelectionChanged += v => { _cfg.FontDay = v; ApplyLive(save: true); };
        var ddDate = new WonderDropdown(fonts, _cfg.FontDate, colW) { Location = new Point(18 + colStep, 134) };
        ddDate.SelectionChanged += v => { _cfg.FontDate = v; ApplyLive(save: true); };
        var ddTime = new WonderDropdown(fonts, _cfg.FontTime, colW) { Location = new Point(18 + colStep * 2, 134) };
        ddTime.SelectionChanged += v => { _cfg.FontTime = v; ApplyLive(save: true); };
        fontCtrls.AddRange([ddDay, ddDate, ddTime]);

        // Row 4: Font size sliders
        var sDaySz = new WonderSlider("Day Size", 12, 72, _cfg.SizeDay, " pt", 0, colW) { Location = new Point(18, 180) };
        sDaySz.ValueChanged += v => { _cfg.SizeDay = (int)v; ApplyLive(save: false); };
        sDaySz.ValueCommitted += _ => SaveConfig();

        var sDateSz = new WonderSlider("Date Size", 10, 44, _cfg.SizeDate, " pt", 0, colW) { Location = new Point(18 + colStep, 180) };
        sDateSz.ValueChanged += v => { _cfg.SizeDate = (int)v; ApplyLive(save: false); };
        sDateSz.ValueCommitted += _ => SaveConfig();

        var sTimeSz = new WonderSlider("Time Size", 10, 96, _cfg.SizeTime, " pt", 0, colW) { Location = new Point(18 + colStep * 2, 180) };
        sTimeSz.ValueChanged += v => { _cfg.SizeTime = (int)v; ApplyLive(save: false); };
        sTimeSz.ValueCommitted += _ => SaveConfig();
        fontCtrls.AddRange([sDaySz, sDateSz, sTimeSz]);

        // Row 5: Day spacing (only when Day is shown) & Uppercase
        int fontCardH = 282;
        if (_cfg.ShowDay)
        {
            var sDaySp = new WonderSlider("Day Letter Spacing", 0, 6, _cfg.DaySpacing, " sp", 0, 260) { Location = new Point(18, 234) };
            sDaySp.ValueChanged += v => { _cfg.DaySpacing = (int)v; ApplyLive(save: false); };
            sDaySp.ValueCommitted += _ => SaveConfig();
            var tUpper = new WonderToggle("Uppercase", _cfg.Uppercase, 160) { Location = new Point(304, 244) };
            tUpper.Toggled += v => { _cfg.Uppercase = v; ApplyLive(save: true); };
            fontCtrls.AddRange([sDaySp, tUpper]);
            fontCardH = 294;
        }
        else
        {
            var tUpper = new WonderToggle("Uppercase", _cfg.Uppercase, 160) { Location = new Point(18, 238) };
            tUpper.Toggled += v => { _cfg.Uppercase = v; ApplyLive(save: true); };
            fontCtrls.Add(tUpper);
        }

        var cFonts = new WonderCard("Fonts, Sizes & Weights", cw, fontCardH);
        cFonts.Controls.AddRange([.. fontCtrls]);
        cards.Add(cFonts);

        // Card 4: Formats & Colors (hides Glow chip when Shadow/Glow is OFF)
        var cColors = new WonderCard("Formats & Colors", cw, 200);
        var pFmt = new WonderPillSelector(["12h", "24h"], _cfg.TimeFormat, 130, 34) { Location = new Point(18, 50) };
        pFmt.SelectionChanged += v => { _cfg.TimeFormat = v; ApplyLive(save: true); RebuildCards(preserveScroll: true); };

        int fmtRem = innerW - 154; int tsW = fmtRem * 44 / 100; var ddTimeStyle = new WonderDropdown(TimeStyles, _cfg.TimeStyle, tsW) { Location = new Point(160, 50) };
        ddTimeStyle.SelectionChanged += v => { _cfg.TimeStyle = v; ApplyLive(save: true); };

        var ddDateFmt = new WonderDropdown(DateFormats, _cfg.DateFormat, fmtRem - tsW - 12) { Location = new Point(160 + tsW + 12, 50) };
        ddDateFmt.SelectionChanged += v => { _cfg.DateFormat = v; ApplyLive(save: true); };

        var colDay = new WonderColorChip("Day", _cfg.ColorDay, colW) { Location = new Point(18, 100) };
        colDay.ColorPicked += h => { _cfg.ColorDay = h; ApplyLive(save: true); };
        var colDate = new WonderColorChip("Date", _cfg.ColorDate, colW) { Location = new Point(18 + colStep, 100) };
        colDate.ColorPicked += h => { _cfg.ColorDate = h; ApplyLive(save: true); };
        var colTime = new WonderColorChip("Time", _cfg.ColorTime, colW) { Location = new Point(18 + colStep * 2, 100) };
        colTime.ColorPicked += h => { _cfg.ColorTime = h; ApplyLive(save: true); };

        var tGlow = new WonderToggle("Shadow / Glow", _cfg.TextGlow, 178) { Location = new Point(18, 152) };
        tGlow.Toggled += v => { _cfg.TextGlow = v; ApplyLive(save: true); RebuildCards(preserveScroll: true); };
        cColors.Controls.AddRange([pFmt, ddTimeStyle, ddDateFmt, colDay, colDate, colTime, tGlow]);
        if (_cfg.TextGlow)
        {
            var colGlow = new WonderColorChip("Glow", _cfg.GlowColor, colW) { Location = new Point(18 + colStep, 148) };
            colGlow.ColorPicked += h => { _cfg.GlowColor = h; ApplyLive(save: true); };
            cColors.Controls.Add(colGlow);
        }
        cards.Add(cColors);

        // Card 5: Backdrop (ONLY shows controls that apply to the selected Backdrop style!)
        var bgCtrls = new List<Control>();
        var pBg = new WonderPillSelector(["None", "Soft Glow", "Dark Card", "Outline", "Pill Card", "Gradient Card"], _cfg.BackdropStyle, cw - 36, 34) { Location = new Point(18, 50) };
        pBg.SelectionChanged += v => { _cfg.BackdropStyle = v; ApplyLive(save: true); RebuildCards(preserveScroll: true); };
        bgCtrls.Add(pBg);

        int bgH = 100;
        if (_cfg.BackdropStyle != "None")
        {
            bool bgHasRadius = _cfg.BackdropStyle is "Dark Card" or "Outline" or "Gradient Card";
            bool bgHasBorder = _cfg.BackdropStyle is "Dark Card" or "Outline" or "Pill Card" or "Gradient Card";
            bool bgHasFill   = _cfg.BackdropStyle != "Outline";
            bool bgHasAccent = _cfg.BackdropStyle is "Dark Card" or "Outline" or "Pill Card" or "Gradient Card";

            var bgSliders = new List<Control>();
            var sBgOp = new WonderSlider("Strength", 0, 245, _cfg.BackdropOpacity, "", 0, colW);
            sBgOp.ValueChanged += v => { _cfg.BackdropOpacity = (int)v; ApplyLive(save: false); };
            sBgOp.ValueCommitted += _ => SaveConfig();
            bgSliders.Add(sBgOp);

            var sBgPad = new WonderSlider("Padding", 8, 64, _cfg.BackdropPadding, " px", 0, colW);
            sBgPad.ValueChanged += v => { _cfg.BackdropPadding = (int)v; ApplyLive(save: false); };
            sBgPad.ValueCommitted += _ => SaveConfig();
            bgSliders.Add(sBgPad);

            if (bgHasRadius)
            {
                var sBgRad = new WonderSlider("Corner Radius", 0, 50, _cfg.BackdropRadius, " px", 0, colW);
                sBgRad.ValueChanged += v => { _cfg.BackdropRadius = (int)v; ApplyLive(save: false); };
                sBgRad.ValueCommitted += _ => SaveConfig();
                bgSliders.Add(sBgRad);
            }

            if (bgHasBorder)
            {
                var sBgBw = new WonderSlider("Border Width", 0, 4, _cfg.BackdropBorderWidth, " px", 0, colW);
                sBgBw.ValueChanged += v => { _cfg.BackdropBorderWidth = (int)v; ApplyLive(save: false); };
                sBgBw.ValueCommitted += _ => SaveConfig();
                bgSliders.Add(sBgBw);
            }

            int by = 96;
            for (int i = 0; i < bgSliders.Count; i++)
            {
                bgSliders[i].Location = new Point(18 + (i % 3) * colStep, by + (i / 3) * 54);
                bgCtrls.Add(bgSliders[i]);
            }

            int chipColStart = bgSliders.Count % 3;
            int chipY = by + (bgSliders.Count / 3) * 54 + 4;
            if (chipColStart == 0) chipY = by + (bgSliders.Count / 3) * 54 + 6;
            var bgChips = new List<Control>();
            if (bgHasFill)
            {
                var colBg = new WonderColorChip("Fill", _cfg.BackdropColor, colW);
                colBg.ColorPicked += h => { _cfg.BackdropColor = h; ApplyLive(save: true); };
                bgChips.Add(colBg);
            }
            if (bgHasAccent)
            {
                var colBgAcc = new WonderColorChip("Accent", _cfg.BackdropAccent, colW);
                colBgAcc.ColorPicked += h => { _cfg.BackdropAccent = h; ApplyLive(save: true); };
                bgChips.Add(colBgAcc);
            }

            int slot = bgSliders.Count;
            foreach (var ch in bgChips)
            {
                ch.Location = new Point(18 + (slot % 3) * colStep, by + (slot / 3) * 54 + 6);
                bgCtrls.Add(ch);
                slot++;
            }
            bgH = by + ((slot + 2) / 3) * 54 + 14;
        }

        var cBg = new WonderCard("Backdrop", cw, bgH);
        cBg.Controls.AddRange([.. bgCtrls]);
        cards.Add(cBg);

        scroll.SetContent(cards, gap: 12, preserveScroll: preserveScroll);
        }

        RebuildCards(preserveScroll: false);
        return scroll;
    }

    private void DisposeFonts()
    {
        _fontDay?.Dispose(); _fontDate?.Dispose(); _fontTime?.Dispose();
        _fontDay = null; _fontDate = null; _fontTime = null;
    }

    private static string AddSpacing(string s, int spaces) =>
        spaces <= 0 ? s : string.Join(new string(' ', spaces), s.ToCharArray());

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                _cfg = JsonSerializer.Deserialize<WonderClockConfig>(File.ReadAllText(_cfgPath)) ?? new WonderClockConfig();
                if (_cfg.PresetName.Equals("Clean Minimal", StringComparison.OrdinalIgnoreCase))
                {
                    _cfg = BuiltInPresets["Windows Lockscreen"]();
                    SaveConfig();
                }
            }
        }
        catch { _cfg = new WonderClockConfig(); }
    }

    private void SaveConfig()
    {
        try
        {
            File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        _fonts?.Dispose();
        _measureBmp.Dispose();
    }
}

internal sealed class PresetNameDialog : Form
{
    private readonly TextBox _input;
    public string EnteredName => _input.Text.Trim();

    public PresetNameDialog(string title, string initial)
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
