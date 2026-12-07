using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Reflection;
using Microsoft.Win32;
using WonderWidgets.SDK;

namespace WonderStreamDeckAddon;

internal sealed class FlyoutOptions
{
    public bool Enabled { get; set; } = true;
    public string Preset { get; set; } = "Wonder Neon";        // Wonder Neon | Seelen UI | Windows 11 | Glass Pill | Minimal Bar | Retro Terminal
    public string FlyoutType { get; set; } = "Card";           // Card | Pill | Minimal | HUD Badge | Text Only
    public string Placement { get; set; } = "Top Center";      // Top Center | Bottom Center | Top Left | Top Right | Bottom Left | Bottom Right
    public string ThemeMode { get; set; } = "Custom";          // Auto (Windows) | Custom
    public int SideMargin { get; set; } = 30;
    public float DurationSec { get; set; } = 2.5f;
    public float Scale { get; set; } = 1.00f;
    public float FontSize { get; set; } = 14.5f;
    public float IconSize { get; set; } = 20f;
    public int CornerRadius { get; set; } = 12;
    public int OpacityPct { get; set; } = 96;
    public bool ShowIcon { get; set; } = true;
    public bool ShowBorder { get; set; } = true;
    public bool ShowShadow { get; set; } = true;
    public bool MonospaceFont { get; set; } = false;
    public bool SegmentedBar { get; set; } = false;
    public string BgColor { get; set; } = "0D1110";
    public string FgColor { get; set; } = "EBF5EE";
    public string AccentColor { get; set; } = "3BFF53";
    public string BorderColor { get; set; } = "23592C";
}

internal sealed class FlyoutOverride
{
    public bool Enabled { get; set; } = true;
    public float FontSize { get; set; } = 0f;       // 0 = inherit global
    public float IconSize { get; set; } = 0f;       // 0 = inherit global
    public string FlyoutType { get; set; } = "Inherit"; // Inherit | Card | Pill | Minimal | HUD Badge | Text Only
    public string AccentColor { get; set; } = "";   // empty = inherit global
}

/// <summary>
/// Customizable multi-preset flyout overlay supporting Wonder Neon, pixel-faithful Seelen UI,
/// Windows 11, Glass Pill, Minimal Bar, and Retro Terminal presets, multiple flyout layout types,
/// and per-button icon/font/type/accent overrides.
/// </summary>
internal sealed class SeelenFlyoutOverlay : IDisposable
{
    public static readonly string[] Presets =
    [
        "Wonder Neon", "Seelen UI", "Windows 11", "Glass Pill", "Minimal Bar", "Retro Terminal"
    ];

    public static readonly string[] FlyoutTypes =
    [
        "Card", "Pill", "Minimal", "HUD Badge", "Text Only"
    ];

    public static readonly string[] PerKeyFlyoutTypes =
    [
        "Inherit", "Card", "Pill", "Minimal", "HUD Badge", "Text Only"
    ];

    private const float ShadowMargin = 12f;

    private readonly Dictionary<string, Bitmap?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer _holdTimer;
    private readonly System.Windows.Forms.Timer _fadeTimer;

    private LayeredWidgetWindow? _window;
    private FlyoutOptions _opts = new();
    private FlyoutOverride? _activeOverride;
    private bool _isVolumeMode;
    private int _volumePct;
    private bool _isMuted;
    private string _labelText = "";
    private string _subtitleText = "";
    private string _iconKey = "";

    private long _fadeStartTs;
    private int _winX, _winY, _winW, _winH;
    private byte _targetOpacity = 255;

    public IntPtr Handle => (_window != null && !_window.IsDisposed && _window.IsHandleCreated) ? _window.Handle : IntPtr.Zero;

    public SeelenFlyoutOverlay()
    {
        _holdTimer = new System.Windows.Forms.Timer { Interval = 2500 };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            StartFadeOut();
        };

        _fadeTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _fadeTimer.Tick += OnFadeTick;
    }

    public static void ApplyPresetToConfig(StreamDeckConfig cfg, string preset)
    {
        cfg.FlyoutPreset = preset;
        switch (preset)
        {
            case "Seelen UI":
                cfg.FlyoutType = "Card";
                cfg.FlyoutPlacement = "Top Center";
                cfg.FlyoutTheme = "Auto (Windows)";
                cfg.FlyoutMargin = 30;
                cfg.FlyoutDurationSec = 4.0f;
                cfg.FlyoutScale = 1.00f;
                cfg.FlyoutFontSize = 16.0f;
                cfg.FlyoutIconSize = 24f;
                cfg.FlyoutCornerRadius = 10;
                cfg.FlyoutOpacityPct = 100;
                cfg.FlyoutShowIcon = true;
                cfg.FlyoutShowBorder = false;
                cfg.FlyoutShowShadow = false;
                cfg.FlyoutMonospace = false;
                cfg.FlyoutSegmentedBar = false;
                cfg.FlyoutBgColor = "181818";
                cfg.FlyoutFgColor = "E4E4E4";
                cfg.FlyoutAccentColor = "CB4FBF";
                cfg.FlyoutBorderColor = "303030";
                break;

            case "Windows 11":
                cfg.FlyoutType = "Card";
                cfg.FlyoutPlacement = "Bottom Center";
                cfg.FlyoutTheme = "Custom";
                cfg.FlyoutMargin = 20;
                cfg.FlyoutDurationSec = 2.5f;
                cfg.FlyoutScale = 1.00f;
                cfg.FlyoutFontSize = 14.0f;
                cfg.FlyoutIconSize = 18f;
                cfg.FlyoutCornerRadius = 12;
                cfg.FlyoutOpacityPct = 95;
                cfg.FlyoutShowIcon = true;
                cfg.FlyoutShowBorder = true;
                cfg.FlyoutShowShadow = true;
                cfg.FlyoutMonospace = false;
                cfg.FlyoutSegmentedBar = false;
                cfg.FlyoutBgColor = "202020";
                cfg.FlyoutFgColor = "F5F5F5";
                cfg.FlyoutAccentColor = "60CDFF";
                cfg.FlyoutBorderColor = "3D3D3D";
                break;

            case "Glass Pill":
                cfg.FlyoutType = "Pill";
                cfg.FlyoutPlacement = "Top Center";
                cfg.FlyoutTheme = "Custom";
                cfg.FlyoutMargin = 26;
                cfg.FlyoutDurationSec = 2.2f;
                cfg.FlyoutScale = 1.00f;
                cfg.FlyoutFontSize = 14.0f;
                cfg.FlyoutIconSize = 20f;
                cfg.FlyoutCornerRadius = 24;
                cfg.FlyoutOpacityPct = 88;
                cfg.FlyoutShowIcon = true;
                cfg.FlyoutShowBorder = true;
                cfg.FlyoutShowShadow = true;
                cfg.FlyoutMonospace = false;
                cfg.FlyoutSegmentedBar = false;
                cfg.FlyoutBgColor = "12161E";
                cfg.FlyoutFgColor = "F2F6FA";
                cfg.FlyoutAccentColor = "5CE1E6";
                cfg.FlyoutBorderColor = "2E3B4E";
                break;

            case "Minimal Bar":
                cfg.FlyoutType = "Minimal";
                cfg.FlyoutPlacement = "Top Center";
                cfg.FlyoutTheme = "Custom";
                cfg.FlyoutMargin = 18;
                cfg.FlyoutDurationSec = 2.0f;
                cfg.FlyoutScale = 1.00f;
                cfg.FlyoutFontSize = 13.0f;
                cfg.FlyoutIconSize = 16f;
                cfg.FlyoutCornerRadius = 6;
                cfg.FlyoutOpacityPct = 94;
                cfg.FlyoutShowIcon = true;
                cfg.FlyoutShowBorder = true;
                cfg.FlyoutShowShadow = false;
                cfg.FlyoutMonospace = false;
                cfg.FlyoutSegmentedBar = false;
                cfg.FlyoutBgColor = "101211";
                cfg.FlyoutFgColor = "EAEAEA";
                cfg.FlyoutAccentColor = "3BFF53";
                cfg.FlyoutBorderColor = "242B26";
                break;

            case "Retro Terminal":
                cfg.FlyoutType = "Card";
                cfg.FlyoutPlacement = "Top Center";
                cfg.FlyoutTheme = "Custom";
                cfg.FlyoutMargin = 24;
                cfg.FlyoutDurationSec = 2.5f;
                cfg.FlyoutScale = 1.00f;
                cfg.FlyoutFontSize = 14.0f;
                cfg.FlyoutIconSize = 18f;
                cfg.FlyoutCornerRadius = 2;
                cfg.FlyoutOpacityPct = 98;
                cfg.FlyoutShowIcon = true;
                cfg.FlyoutShowBorder = true;
                cfg.FlyoutShowShadow = false;
                cfg.FlyoutMonospace = true;
                cfg.FlyoutSegmentedBar = true;
                cfg.FlyoutBgColor = "060C08";
                cfg.FlyoutFgColor = "3BFF53";
                cfg.FlyoutAccentColor = "3BFF53";
                cfg.FlyoutBorderColor = "1F7A2E";
                break;

            default: // Wonder Neon
                cfg.FlyoutPreset = "Wonder Neon";
                cfg.FlyoutType = "Card";
                cfg.FlyoutPlacement = "Top Center";
                cfg.FlyoutTheme = "Custom";
                cfg.FlyoutMargin = 26;
                cfg.FlyoutDurationSec = 2.5f;
                cfg.FlyoutScale = 1.00f;
                cfg.FlyoutFontSize = 14.5f;
                cfg.FlyoutIconSize = 20f;
                cfg.FlyoutCornerRadius = 12;
                cfg.FlyoutOpacityPct = 96;
                cfg.FlyoutShowIcon = true;
                cfg.FlyoutShowBorder = true;
                cfg.FlyoutShowShadow = true;
                cfg.FlyoutMonospace = false;
                cfg.FlyoutSegmentedBar = false;
                cfg.FlyoutBgColor = "0D1110";
                cfg.FlyoutFgColor = "EBF5EE";
                cfg.FlyoutAccentColor = "3BFF53";
                cfg.FlyoutBorderColor = "23592C";
                break;
        }
    }

    public void UpdateOptions(FlyoutOptions opts) => _opts = opts;

    public void ShowVolume(int percent, bool isMuted, string? title = null, string? iconOverride = null, FlyoutOverride? ov = null)
    {
        if (!_opts.Enabled || (ov != null && !ov.Enabled)) return;
        _activeOverride = ov;
        _isVolumeMode = true;
        _volumePct = Math.Clamp(percent, 0, 100);
        _isMuted = isMuted;
        _labelText = string.IsNullOrWhiteSpace(title) ? "Volume" : title;
        _subtitleText = isMuted ? "Muted" : $"{_volumePct}%";
        _iconKey = !string.IsNullOrWhiteSpace(iconOverride) ? iconOverride
            : isMuted ? "vol-mute.png"
            : _volumePct >= 66 ? "vol-high.png"
            : _volumePct >= 33 ? "vol-med.png"
            : _volumePct > 0 ? "vol-low.png"
            : "vol-off.png";

        Present((int)MathF.Round(Math.Clamp(_opts.DurationSec, 0.8f, 8.0f) * 1000f));
    }

    public void ShowLabel(string text, string iconKey, int durationMs = -1, FlyoutOverride? ov = null)
    {
        if (!_opts.Enabled || (ov != null && !ov.Enabled)) return;
        _activeOverride = ov;
        _isVolumeMode = false;
        _iconKey = iconKey ?? "";

        int sep = text.IndexOf(" • ", StringComparison.Ordinal);
        if (sep > 0)
        {
            _labelText = text[..sep];
            _subtitleText = text[(sep + 3)..];
        }
        else
        {
            _labelText = text;
            _subtitleText = "";
        }

        int dur = durationMs < 0 ? (int)MathF.Round(Math.Clamp(_opts.DurationSec, 0.8f, 8.0f) * 1000f) : durationMs;
        Present(dur);
    }

    public void ScheduleFadeOut(int delayMs)
    {
        _holdTimer.Stop();
        if (delayMs <= 0)
        {
            StartFadeOut();
            return;
        }
        _holdTimer.Interval = Math.Max(50, delayMs);
        _holdTimer.Start();
    }

    private string EffectiveFlyoutType()
    {
        if (_activeOverride != null && !string.IsNullOrWhiteSpace(_activeOverride.FlyoutType)
            && !_activeOverride.FlyoutType.Equals("Inherit", StringComparison.OrdinalIgnoreCase))
            return _activeOverride.FlyoutType;
        return string.IsNullOrWhiteSpace(_opts.FlyoutType) ? "Card" : _opts.FlyoutType;
    }

    private float EffectiveFontSize()
    {
        float f = (_activeOverride != null && _activeOverride.FontSize >= 9f) ? _activeOverride.FontSize : _opts.FontSize;
        return Math.Clamp(f, 9f, 28f);
    }

    private float EffectiveIconSize()
    {
        float s = (_activeOverride != null && _activeOverride.IconSize >= 10f) ? _activeOverride.IconSize : _opts.IconSize;
        return Math.Clamp(s, 10f, 38f);
    }

    private static float GetDpiScale()
    {
        try
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            return Math.Clamp(g.DpiX / 96f, 1.0f, 3.0f);
        }
        catch { return 1.0f; }
    }

    private float EffectiveScale() => Math.Clamp(_opts.Scale, 0.70f, 1.60f) * GetDpiScale();

    private (float CardW, float CardH, float PadX, float PadY) ComputeLogicalCardSize()
    {
        string kind = EffectiveFlyoutType();
        float fontSz = EffectiveFontSize();
        float icoSz = EffectiveIconSize();

        if (kind == "Card" && _opts.Preset == "Seelen UI" && MathF.Abs(fontSz - 16.0f) < 0.6f && MathF.Abs(icoSz - 24f) < 1f)
            return (272f, 40f, 8f, 8f); // Exact Seelen UI @seelen/flyouts: 256+16 x 24+16 CSS px

        return kind switch
        {
            "HUD Badge" => (
                MathF.Max(290f, 240f + fontSz * 3.5f),
                MathF.Max(66f, MathF.Max(icoSz + 26f, fontSz * 3.1f + 22f)),
                14f, 11f),

            "Minimal" => (
                MathF.Max(236f, 200f + fontSz * 2.5f),
                MathF.Max(32f, MathF.Max(icoSz + 10f, fontSz + 16f)),
                10f, 6f),

            "Pill" => (
                MathF.Max(268f, 224f + fontSz * 3.0f),
                MathF.Max(42f, MathF.Max(icoSz + 16f, fontSz + 22f)),
                16f, 8f),

            "Text Only" => (
                MathF.Max(230f, 180f + fontSz * 4.5f),
                MathF.Max(36f, MathF.Max(icoSz + 14f, fontSz + 18f)),
                14f, 8f),

            _ => ( // "Card"
                MathF.Max(272f, 232f + fontSz * 2.6f),
                MathF.Max(40f, MathF.Max(icoSz + 16f, fontSz + 22f)),
                10f, 8f)
        };
    }

    private void Present(int durationMs)
    {
        _holdTimer.Stop();
        _fadeTimer.Stop();

        float sc = EffectiveScale();
        var (cardW, cardH, _, _) = ComputeLogicalCardSize();
        float margin = ShadowMargin * sc;
        _winW = (int)MathF.Round(cardW * sc + margin * 2f);
        _winH = (int)MathF.Round(cardH * sc + margin * 2f);
        _targetOpacity = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(_opts.OpacityPct, 40, 100) * 2.55f), 100, 255);

        var scr = Screen.PrimaryScreen!.Bounds;
        int side = (int)MathF.Round(Math.Clamp(_opts.SideMargin, 4, 120) * sc);
        (_winX, _winY) = _opts.Placement switch
        {
            "Bottom Center" => (scr.Left + (scr.Width - _winW) / 2, scr.Bottom - _winH - side - 48),
            "Top Left"      => (scr.Left + side, scr.Top + side),
            "Top Right"     => (scr.Right - _winW - side, scr.Top + side),
            "Bottom Left"   => (scr.Left + side, scr.Bottom - _winH - side - 48),
            "Bottom Right"  => (scr.Right - _winW - side, scr.Bottom - _winH - side - 48),
            _               => (scr.Left + (scr.Width - _winW) / 2, scr.Top + side)
        };

        if (_window == null || _window.IsDisposed)
        {
            _window = new LayeredWidgetWindow("Wonder Widgets - Stream Deck Flyout", _winX, _winY, _winW, _winH)
            {
                LayerMode = "Always on Top",
                LockPosition = true,
                MasterOpacity = _targetOpacity
            };
            _window.RenderFrame += OnRender;
            _window.DisplaySettingsChanged += CloseWindow;
            _window.Show();
            _window.ApplyLayerMode(_winX, _winY, _winW, _winH);
        }
        else
        {
            _window.MasterOpacity = _targetOpacity;
            _window.UpdateBoundsAndRedraw(_winX, _winY, _winW, _winH);
        }

        if (durationMs > 0)
        {
            _holdTimer.Interval = durationMs;
            _holdTimer.Start();
        }
    }

    private void StartFadeOut()
    {
        if (_window == null || _window.IsDisposed) return;
        _fadeStartTs = Stopwatch.GetTimestamp();
        _fadeTimer.Start();
    }

    private void OnFadeTick(object? sender, EventArgs e)
    {
        if (_window == null || _window.IsDisposed)
        {
            _fadeTimer.Stop();
            return;
        }
        double elapsedMs = (Stopwatch.GetTimestamp() - _fadeStartTs) * 1000.0 / Stopwatch.Frequency;
        float t = (float)(elapsedMs / 150.0); // 150 ms quadratic ease-out fade
        if (t >= 1f)
        {
            _fadeTimer.Stop();
            CloseWindow();
            return;
        }
        float inv = 1f - t;
        _window.MasterOpacity = (byte)Math.Clamp((int)MathF.Round(_targetOpacity * inv * inv), 0, 255);
        _window.UpdateBoundsAndRedraw(_winX, _winY, _winW, _winH);
    }

    private void CloseWindow()
    {
        _holdTimer.Stop();
        _fadeTimer.Stop();
        if (_window != null)
        {
            try { _window.Close(); _window.Dispose(); } catch { }
            _window = null;
        }
    }

    private (Color Bg, Color Fg, Color Accent, Color Track, Color Border) ResolveThemeColors()
    {
        Color bg, fg, accent, track, border;

        if (_opts.ThemeMode is "Auto (Windows)" or "Seelen Auto")
        {
            bool isLight = false;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (k?.GetValue("AppsUseLightTheme") is int v && v == 1) isLight = true;
            }
            catch { }

            Color accentLight = Color.FromArgb(255, 0xCB, 0x4F, 0xBF);
            Color accentBase  = Color.FromArgb(255, 0xC2, 0x39, 0xB3);
            Color accentDark  = Color.FromArgb(255, 0xAE, 0x30, 0xA0);

            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
                if (k?.GetValue("AccentPalette") is byte[] pal && pal.Length >= 20)
                {
                    accentLight = Color.FromArgb(255, pal[8], pal[9], pal[10]);
                    accentBase  = Color.FromArgb(255, pal[12], pal[13], pal[14]);
                    accentDark  = Color.FromArgb(255, pal[16], pal[17], pal[18]);
                }
            }
            catch { }

            bg = isLight ? Color.FromArgb(255, 0xF9, 0xF9, 0xF9) : Color.FromArgb(255, 0x18, 0x18, 0x18);
            fg = isLight ? Color.FromArgb(255, 0x12, 0x12, 0x12) : Color.FromArgb(255, 0xE4, 0xE4, 0xE4);
            accent = isLight ? accentDark : accentLight;
            border = isLight ? Color.FromArgb(255, 0xD4, 0xD4, 0xD4) : Color.FromArgb(255, 0x32, 0x32, 0x32);
            track = Mix(bg, accentBase, 0.20f);
        }
        else
        {
            bg = WonderTheme.FromHex(_opts.BgColor, 255);
            fg = WonderTheme.FromHex(_opts.FgColor, 255);
            accent = WonderTheme.FromHex(_opts.AccentColor, 255);
            border = WonderTheme.FromHex(_opts.BorderColor, 255);
            track = Mix(bg, accent, 0.22f);
        }

        // Apply per-button accent color override if set
        if (_activeOverride != null && !string.IsNullOrWhiteSpace(_activeOverride.AccentColor))
        {
            accent = WonderTheme.FromHex(_activeOverride.AccentColor, 255);
            track = Mix(bg, accent, 0.22f);
            if (_opts.ShowBorder)
                border = Mix(bg, accent, 0.45f);
        }

        return (bg, fg, accent, track, border);
    }

    private static Color Mix(Color a, Color b, float t) => Color.FromArgb(255,
        Math.Clamp((int)MathF.Round(a.R * (1f - t) + b.R * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.G * (1f - t) + b.G * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.B * (1f - t) + b.B * t), 0, 255));

    private void OnRender(Graphics g, int w, int h)
    {
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        float sc = EffectiveScale();
        g.ScaleTransform(sc, sc);

        string kind = EffectiveFlyoutType();
        float fontSz = EffectiveFontSize();
        float icoSz = EffectiveIconSize();
        var (cardW, cardH, padX, padY) = ComputeLogicalCardSize();
        var (bg, fg, accent, track, border) = ResolveThemeColors();

        float radius = kind == "Pill"
            ? cardH * 0.5f
            : MathF.Min(Math.Clamp(_opts.CornerRadius, 0, 32), cardH * 0.5f);

        var cardRect = new RectangleF(ShadowMargin, ShadowMargin, cardW, cardH);

        // Drop shadow
        if (_opts.ShowShadow)
        {
            for (int s = 4; s >= 1; s--)
            {
                float sp = s * 1.6f;
                using var shP = WonderTheme.RoundRect(
                    new RectangleF(cardRect.X - sp * 0.6f, cardRect.Y + sp * 0.5f, cardRect.Width + sp * 1.2f, cardRect.Height + sp * 1.1f),
                    radius + sp * 0.35f);
                using var shBr = new SolidBrush(Color.FromArgb(14, 0, 0, 0));
                g.FillPath(shBr, shP);
            }
        }

        // Card background + optional border
        using (var cardP = WonderTheme.RoundRect(cardRect, radius))
        {
            using (var bgBr = new SolidBrush(bg))
                g.FillPath(bgBr, cardP);

            if (_opts.ShowBorder)
            {
                using var bdPen = new Pen(border, 1.2f);
                g.DrawPath(bdPen, cardP);
            }
        }

        string titleFamily = _opts.MonospaceFont ? "Consolas" : "Segoe UI Semibold";
        string subFamily   = _opts.MonospaceFont ? "Consolas" : "Segoe UI";
        using var fontTitle = new Font(titleFamily, fontSz, _opts.MonospaceFont ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var fontSub   = new Font(subFamily, MathF.Max(10f, fontSz * 0.80f), FontStyle.Regular, GraphicsUnit.Pixel);

        float cx = cardRect.X + padX;
        float cy = cardRect.Y + padY;
        float cw = cardW - padX * 2f;
        float ch = cardH - padY * 2f;
        Bitmap? ico = _opts.ShowIcon ? GetIcon(_iconKey) : null;

        if (kind == "HUD Badge")
            RenderHudBadge(g, cx, cy, cw, ch, ico, icoSz, fontTitle, fontSub, fg, accent, track);
        else if (kind == "Minimal")
            RenderMinimal(g, cx, cy, cw, ch, ico, icoSz, fontTitle, fontSub, fg, accent, track);
        else if (kind == "Text Only")
            RenderTextOnly(g, cx, cy, cw, ch, ico, icoSz, fontTitle, fg, accent);
        else
            RenderCardOrPill(g, cx, cy, cw, ch, kind == "Pill", ico, icoSz, fontTitle, fontSub, fg, accent, track);

        g.ResetTransform();
    }

    private void DrawIcon(Graphics g, Bitmap ico, RectangleF dest, Color fg)
    {
        // Tint monochrome white vol-*.png icons to fgColor (matching Stream Deck.ahk ColorMatrix!)
        // so volume icons stay crisp on BOTH Windows Light Mode and Dark Mode.
        bool isMonoVol = Path.GetFileName(_iconKey).StartsWith("vol-", StringComparison.OrdinalIgnoreCase);
        if (!isMonoVol)
        {
            g.DrawImage(ico, dest);
            return;
        }
        using var ia = new ImageAttributes();
        var cm = new ColorMatrix(new float[][]
        {
            [fg.R / 255f, 0, 0, 0, 0],
            [0, fg.G / 255f, 0, 0, 0],
            [0, 0, fg.B / 255f, 0, 0],
            [0, 0, 0, 1f, 0],
            [0, 0, 0, 0, 1f]
        });
        ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
        g.DrawImage(ico,
            new Rectangle((int)MathF.Round(dest.X), (int)MathF.Round(dest.Y), (int)MathF.Round(dest.Width), (int)MathF.Round(dest.Height)),
            0, 0, ico.Width, ico.Height, GraphicsUnit.Pixel, ia);
    }

    private void RenderCardOrPill(Graphics g, float cx, float cy, float cw, float ch, bool isPill,
        Bitmap? ico, float icoSz, Font fontTitle, Font fontSub, Color fg, Color accent, Color track)
    {
        const float gap = 8f;
        if (_isVolumeMode)
        {
            bool isSeelenDefault = _opts.Preset == "Seelen UI" && (_activeOverride == null || _activeOverride.IconSize < 10f);
            float drawIco = MathF.Min(isSeelenDefault ? 16f : icoSz, ch);
            float sliderX = cx;
            if (ico != null)
            {
                DrawIcon(g, ico, new RectangleF(cx, cy + (ch - drawIco) * 0.5f, drawIco, drawIco), fg);
                sliderX = cx + drawIco + gap;
            }

            float pctW = MathF.Max(32f, fontSub.Size * 2.65f);
            float sliderW = MathF.Max(40f, cx + cw - sliderX - gap - pctW);
            float barH = isPill ? MathF.Min(12f, ch * 0.55f) : MathF.Min(24f, ch);
            float barY = cy + (ch - barH) * 0.5f;
            float barR = isPill ? barH * 0.5f : MathF.Min(6f, _opts.CornerRadius);

            DrawProgressBar(g, new RectangleF(sliderX, barY, sliderW, barH), barR, _volumePct / 100f, track, accent);

            using var fgBr = new SolidBrush(fg);
            using var fmtR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString($"{_volumePct}%", fontSub, fgBr, new RectangleF(sliderX + sliderW + gap, cy, pctW, ch), fmtR);
        }
        else
        {
            float drawIco = MathF.Min(icoSz, ch);
            float textX = cx;
            float textW = cw;
            if (ico != null)
            {
                DrawIcon(g, ico, new RectangleF(cx, cy + (ch - drawIco) * 0.5f, drawIco, drawIco), fg);
                textX = cx + drawIco + gap;
                textW = MathF.Max(20f, cw - drawIco - gap);
            }

            string full = string.IsNullOrEmpty(_subtitleText) ? _labelText : $"{_labelText} • {_subtitleText}";
            using var fgBr = new SolidBrush(fg);
            using var fmtL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(full, fontTitle, fgBr, new RectangleF(textX, cy, textW, ch), fmtL);
        }
    }

    private void RenderMinimal(Graphics g, float cx, float cy, float cw, float ch,
        Bitmap? ico, float icoSz, Font fontTitle, Font fontSub, Color fg, Color accent, Color track)
    {
        const float gap = 7f;
        float barH = 4f;
        float topH = _isVolumeMode ? MathF.Max(14f, ch - barH - 4f) : ch;
        float drawIco = MathF.Min(icoSz * 0.85f, topH);
        float textX = cx;
        if (ico != null)
        {
            DrawIcon(g, ico, new RectangleF(cx, cy + (topH - drawIco) * 0.5f, drawIco, drawIco), fg);
            textX = cx + drawIco + gap;
        }

        using var fgBr = new SolidBrush(fg);
        using var acBr = new SolidBrush(accent);
        using var fmtL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using var fmtR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        if (_isVolumeMode)
        {
            g.DrawString(_labelText, fontSub, fgBr, new RectangleF(textX, cy, cw - (textX - cx) - 42f, topH), fmtL);
            g.DrawString(_isMuted ? "MUTE" : $"{_volumePct}%", fontSub, acBr, new RectangleF(cx + cw - 44f, cy, 44f, topH), fmtR);
            DrawProgressBar(g, new RectangleF(cx, cy + ch - barH, cw, barH), 2f, _volumePct / 100f, track, accent);
        }
        else
        {
            // Left accent pip
            using var pipBr = new SolidBrush(accent);
            if (ico == null)
            {
                g.FillRectangle(pipBr, cx, cy + 2f, 3f, ch - 4f);
                textX = cx + 9f;
            }
            string full = string.IsNullOrEmpty(_subtitleText) ? _labelText : $"{_labelText} — {_subtitleText}";
            g.DrawString(full, fontTitle, fgBr, new RectangleF(textX, cy, cw - (textX - cx), ch), fmtL);
        }
    }

    private void RenderHudBadge(Graphics g, float cx, float cy, float cw, float ch,
        Bitmap? ico, float icoSz, Font fontTitle, Font fontSub, Color fg, Color accent, Color track)
    {
        float drawIco = MathF.Min(MathF.Max(icoSz, 26f), ch);
        float bodyX = cx;
        if (ico != null)
        {
            // Soft tinted icon badge background
            var badgeRect = new RectangleF(cx, cy + (ch - drawIco - 8f) * 0.5f, drawIco + 8f, drawIco + 8f);
            using var bp = WonderTheme.RoundRect(badgeRect, 8f);
            using var bbr = new SolidBrush(Color.FromArgb(40, accent));
            g.FillPath(bbr, bp);
            DrawIcon(g, ico, new RectangleF(badgeRect.X + 4f, badgeRect.Y + 4f, drawIco, drawIco), fg);
            bodyX = badgeRect.Right + 12f;
        }

        float bodyW = MathF.Max(40f, cx + cw - bodyX);
        float topH = ch * 0.54f;

        using var fgBr = new SolidBrush(fg);
        using var subBr = new SolidBrush(Color.FromArgb(185, fg));
        using var acBr = new SolidBrush(accent);
        using var fmtL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using var fmtR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        if (_isVolumeMode)
        {
            g.DrawString(_labelText, fontTitle, fgBr, new RectangleF(bodyX, cy, bodyW - 44f, topH), fmtL);
            g.DrawString(_isMuted ? "MUTE" : $"{_volumePct}%", fontSub, acBr, new RectangleF(bodyX + bodyW - 48f, cy, 48f, topH), fmtR);
            float barH = 10f;
            DrawProgressBar(g, new RectangleF(bodyX, cy + ch - barH - 2f, bodyW, barH), 5f, _volumePct / 100f, track, accent);
        }
        else
        {
            g.DrawString(_labelText, fontTitle, fgBr, new RectangleF(bodyX, cy, bodyW, topH), fmtL);
            string sub = string.IsNullOrEmpty(_subtitleText) ? "Stream Deck" : _subtitleText;
            g.DrawString(sub, fontSub, acBr, new RectangleF(bodyX, cy + topH, bodyW, ch - topH), fmtL);
        }
    }

    private void RenderTextOnly(Graphics g, float cx, float cy, float cw, float ch,
        Bitmap? ico, float icoSz, Font fontTitle, Color fg, Color accent)
    {
        float textX = cx;
        float drawIco = MathF.Min(icoSz, ch);
        if (ico != null)
        {
            DrawIcon(g, ico, new RectangleF(cx, cy + (ch - drawIco) * 0.5f, drawIco, drawIco), fg);
            textX = cx + drawIco + 8f;
        }

        string msg = _isVolumeMode
            ? $"{_labelText}  {(_isMuted ? "Muted" : $"{_volumePct}%")}"
            : (string.IsNullOrEmpty(_subtitleText) ? _labelText : $"{_labelText} • {_subtitleText}");

        using var br = new SolidBrush(_isVolumeMode && _isMuted ? accent : fg);
        using var fmt = new StringFormat
        {
            Alignment = ico != null ? StringAlignment.Near : StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(msg, fontTitle, br, new RectangleF(textX, cy, cx + cw - textX, ch), fmt);
    }

    private void DrawProgressBar(Graphics g, RectangleF rect, float radius, float pct, Color track, Color accent)
    {
        pct = Math.Clamp(pct, 0f, 1f);
        if (_opts.SegmentedBar)
        {
            const int segs = 16;
            float gap = 2.5f;
            float segW = (rect.Width - gap * (segs - 1)) / segs;
            int lit = (int)MathF.Round(pct * segs);
            using var trkBr = new SolidBrush(track);
            using var acBr = new SolidBrush(accent);
            for (int i = 0; i < segs; i++)
            {
                float sx = rect.X + i * (segW + gap);
                g.FillRectangle(i < lit ? acBr : trkBr, sx, rect.Y, MathF.Max(2f, segW), rect.Height);
            }
            return;
        }

        using var sliderPath = WonderTheme.RoundRect(rect, MathF.Min(radius, rect.Height * 0.5f));
        using (var trkBr = new SolidBrush(track))
            g.FillPath(trkBr, sliderPath);

        float fillW = rect.Width * pct;
        if (fillW > 0.5f)
        {
            var st = g.Save();
            g.SetClip(sliderPath);
            using var uiBr = new SolidBrush(accent);
            g.FillRectangle(uiBr, rect.X, rect.Y, fillW, rect.Height);
            g.Restore(st);
        }
    }

    public Bitmap? GetIcon(string iconKey)
    {
        if (string.IsNullOrWhiteSpace(iconKey)) return null;
        if (_iconCache.TryGetValue(iconKey, out var cached)) return cached;

        Bitmap? bmp = null;
        try
        {
            if (File.Exists(iconKey))
            {
                using var raw = new Bitmap(iconKey);
                bmp = new Bitmap(raw);
            }
            else
            {
                string fileName = Path.GetFileName(iconKey);
                var asm = Assembly.GetExecutingAssembly();
                string? resName = asm.GetManifestResourceNames()
                    .FirstOrDefault(r => r.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
                if (resName != null)
                {
                    using var stream = asm.GetManifestResourceStream(resName);
                    if (stream != null)
                    {
                        using var raw = new Bitmap(stream);
                        bmp = new Bitmap(raw);
                    }
                }
            }
        }
        catch { bmp = null; }

        _iconCache[iconKey] = bmp;
        return bmp;
    }

    public static string[] GetBuiltInIconNames()
    {
        var asm = Assembly.GetExecutingAssembly();
        var list = new List<string> { "(None)" };
        foreach (var r in asm.GetManifestResourceNames().OrderBy(x => x))
        {
            if (!r.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
            int idx = r.IndexOf(".Icons.", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) list.Add(r[(idx + 7)..]);
        }
        return [.. list];
    }

    public void Dispose()
    {
        CloseWindow();
        _holdTimer.Dispose();
        _fadeTimer.Dispose();
        foreach (var bmp in _iconCache.Values) bmp?.Dispose();
        _iconCache.Clear();
    }
}
