using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderSpotifyAddon;

public sealed class WonderEqualizerConfig
{
    public string PresetName { get; set; } = "Neon Green";
    public string PresetPlacement { get; set; } = "BottomCenter"; // BottomCenter | Center | TopCenter
    public bool HasSavedPosition { get; set; } = false;
    public int PosX { get; set; } = 0;
    public int PosY { get; set; } = 0;
    public bool HasSavedAnchor { get; set; } = false;
    public double AnchorX { get; set; } = 0;
    public double AnchorY { get; set; } = 0;

    public int Width { get; set; } = 680;
    public int Height { get; set; } = 46;
    public int Opacity { get; set; } = 240;
    public string LayerMode { get; set; } = "Desktop Wallpaper";
    public bool LockPosition { get; set; } = true;

    // Visualizer Style & Audio Response
    public string Style { get; set; } = "Mirrored Bars"; // Classic Bars | Mirrored Bars | Smooth Wave | Segmented LED | Pulse Outline
    public string ColorMode { get; set; } = "Gradient";  // Solid | Gradient | Spectrum
    public string ColorPrimary { get; set; } = "3BFF53";
    public string ColorAccent { get; set; } = "A7FFB5";
    public string PeakColor { get; set; } = "FFFFFF";

    public int BarCount { get; set; } = 48;
    public int BarGap { get; set; } = 4;
    public int BarRadius { get; set; } = 4;
    public float Sensitivity { get; set; } = 1.25f;
    public float Smoothness { get; set; } = 0.68f;
    public float GlowIntensity { get; set; } = 1.20f;
    public int TargetFps { get; set; } = 60; // 30 | 60

    public bool CenterBass { get; set; } = true;      // Symmetric bass-in-center layout (Monstercat style)
    public bool ShowPeakCaps { get; set; } = true;
    public bool SoftGlow { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public bool HideWhenSilent { get; set; } = true;
    public bool FlipVertical { get; set; } = false;

    // Audio Output Device & Source Filter
    public string AudioOutputDevice { get; set; } = "Auto (Active Output)";
    public string AudioFilterMode { get; set; } = "All Apps";
    public List<string> AudioWhitelist { get; set; } = [];
    public List<string> AudioBlacklist { get; set; } = [];

    public WonderEqualizerConfig Clone() => JsonSerializer.Deserialize<WonderEqualizerConfig>(JsonSerializer.Serialize(this))!;
}

internal sealed class EqualizerController : IDisposable
{
            private static string EqDescription => "Real-time desktop audio visualizer that reacts to everything playing on your PC. Choose from bars, mirrored waves, LED blocks, or a pulse ring — with per-app audio filtering and zero-CPU silence sleep.";
                public bool IsRunning => _capture != null;
    public WonderEqualizerConfig Config => _cfg;
    public event Action? LayoutOrVisualChanged;

    private static readonly Dictionary<string, Func<WonderEqualizerConfig>> BuiltInPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Neon Green"] = () => new WonderEqualizerConfig
        {
            PresetName = "Neon Green", PresetPlacement = "BottomCenter",
            Width = 680, Height = 130, Style = "Mirrored Bars", ColorMode = "Gradient",
            ColorPrimary = "3BFF53", ColorAccent = "A7FFB5", PeakColor = "FFFFFF",
            BarCount = 48, BarGap = 4, BarRadius = 4, Sensitivity = 1.25f, Smoothness = 0.68f, GlowIntensity = 1.20f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        },
        ["Clean White"] = () => new WonderEqualizerConfig
        {
            PresetName = "Clean White", PresetPlacement = "BottomCenter",
            Width = 640, Height = 110, Style = "Classic Bars", ColorMode = "Solid",
            ColorPrimary = "FFFFFF", ColorAccent = "CBD5E1", PeakColor = "FFFFFF",
            BarCount = 44, BarGap = 5, BarRadius = 5, Sensitivity = 1.15f, Smoothness = 0.70f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        },
        ["Cyber Sunset"] = () => new WonderEqualizerConfig
        {
            PresetName = "Cyber Sunset", PresetPlacement = "BottomCenter",
            Width = 760, Height = 150, Style = "Smooth Wave", ColorMode = "Gradient",
            ColorPrimary = "FF5E5B", ColorAccent = "A855F7", PeakColor = "FFE5B4",
            BarCount = 56, BarGap = 3, BarRadius = 4, Sensitivity = 1.30f, Smoothness = 0.74f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        },
        ["Retro LED"] = () => new WonderEqualizerConfig
        {
            PresetName = "Retro LED", PresetPlacement = "BottomCenter",
            Width = 620, Height = 136, Style = "Segmented LED", ColorMode = "Gradient",
            ColorPrimary = "22C55E", ColorAccent = "F59E0B", PeakColor = "EF4444",
            BarCount = 32, BarGap = 5, BarRadius = 2, Sensitivity = 1.20f, Smoothness = 0.60f,
            CenterBass = false, ShowPeakCaps = true, SoftGlow = false, HideWhenSilent = false
        },
        ["Spectrum Bar"] = () => new WonderEqualizerConfig
        {
            PresetName = "Spectrum Bar", PresetPlacement = "BottomCenter",
            Width = 820, Height = 130, Style = "Mirrored Bars", ColorMode = "Spectrum",
            ColorPrimary = "38BDF8", ColorAccent = "F472B6", PeakColor = "FFFFFF",
            BarCount = 64, BarGap = 3, BarRadius = 4, Sensitivity = 1.25f, Smoothness = 0.68f, GlowIntensity = 1.20f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        },
        ["Orbit Outline"] = () => new WonderEqualizerConfig
        {
            PresetName = "Orbit Outline", PresetPlacement = "Center",
            Width = 300, Height = 36, Style = "Pulse Outline", ColorMode = "Gradient",
            ColorPrimary = "38BDF8", ColorAccent = "C084FC", PeakColor = "FFFFFF",
            BarCount = 56, BarGap = 2, BarRadius = 3, Sensitivity = 1.30f, Smoothness = 0.70f, GlowIntensity = 1.25f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        },
        ["Midnight Vapor"] = () => new WonderEqualizerConfig
        {
            PresetName = "Midnight Vapor", PresetPlacement = "BottomCenter",
            Width = 780, Height = 148, Style = "Smooth Wave", ColorMode = "Gradient",
            ColorPrimary = "FF2A85", ColorAccent = "00F0FF", PeakColor = "FFFFFF",
            BarCount = 60, BarGap = 3, BarRadius = 4, Sensitivity = 1.30f, Smoothness = 0.75f, GlowIntensity = 1.50f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        },
        ["Arctic Pulse"] = () => new WonderEqualizerConfig
        {
            PresetName = "Arctic Pulse", PresetPlacement = "BottomCenter",
            Width = 720, Height = 118, Style = "Mirrored Bars", ColorMode = "Gradient",
            ColorPrimary = "38BDF8", ColorAccent = "F0F9FF", PeakColor = "FFFFFF",
            BarCount = 64, BarGap = 3, BarRadius = 4, Sensitivity = 1.20f, Smoothness = 0.76f, GlowIntensity = 1.15f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        },
        ["Amber Studio"] = () => new WonderEqualizerConfig
        {
            PresetName = "Amber Studio", PresetPlacement = "BottomCenter",
            Width = 660, Height = 128, Style = "Classic Bars", ColorMode = "Gradient",
            ColorPrimary = "F59E0B", ColorAccent = "FDE68A", PeakColor = "FFFFFF",
            BarCount = 40, BarGap = 5, BarRadius = 3, Sensitivity = 1.20f, Smoothness = 0.64f, GlowIntensity = 0.90f,
            CenterBass = false, ShowPeakCaps = true, SoftGlow = true, HideWhenSilent = true
        },
        ["Crimson Bass"] = () => new WonderEqualizerConfig
        {
            PresetName = "Crimson Bass", PresetPlacement = "Center",
            Width = 320, Height = 40, Style = "Pulse Outline", ColorMode = "Gradient",
            ColorPrimary = "EF4444", ColorAccent = "FB7185", PeakColor = "FFE4E6",
            BarCount = 60, BarGap = 2, BarRadius = 3, Sensitivity = 1.35f, Smoothness = 0.68f, GlowIntensity = 1.60f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        },
        ["Emerald Wave"] = () => new WonderEqualizerConfig
        {
            PresetName = "Emerald Wave", PresetPlacement = "BottomCenter",
            Width = 840, Height = 136, Style = "Smooth Wave", ColorMode = "Gradient",
            ColorPrimary = "3BFF53", ColorAccent = "14B8A6", PeakColor = "D8FFE0",
            BarCount = 64, BarGap = 3, BarRadius = 4, Sensitivity = 1.25f, Smoothness = 0.74f, GlowIntensity = 1.30f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        },
        ["Minimalist Line"] = () => new WonderEqualizerConfig
        {
            PresetName = "Minimalist Line", PresetPlacement = "BottomCenter",
            Width = 720, Height = 74, Style = "Smooth Wave", ColorMode = "Solid",
            ColorPrimary = "FFFFFF", ColorAccent = "E2E8F0", PeakColor = "FFFFFF",
            BarCount = 56, BarGap = 3, BarRadius = 4, Sensitivity = 1.15f, Smoothness = 0.78f, GlowIntensity = 0.65f,
            CenterBass = true, ShowPeakCaps = false, SoftGlow = true, HideWhenSilent = true
        }
    };

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private string _presetsDir = "";
    private WonderEqualizerConfig _cfg = new();

    private WasapiLoopbackCapture? _capture;
    internal WasapiLoopbackCapture? ActiveCapture => _capture;
    private Pen? _scratchSpokePen;
    private SolidBrush? _scratchBrush;

    private Pen GetSpokePen(Color col, float width)
    {
        _scratchSpokePen ??= new Pen(col, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        _scratchSpokePen.Color = col;
        _scratchSpokePen.Width = width;
        return _scratchSpokePen;
    }

    private GraphicsPath? _scratchPath;
    private PointF[] _wavePts = new PointF[64];

    private SolidBrush GetBrush(Color col)
    {
        _scratchBrush ??= new SolidBrush(col);
        _scratchBrush.Color = col;
        return _scratchBrush;
    }

    private void FillRoundRectFast(Graphics g, Color col, float x, float y, float w, float h, float radius)
    {
        var br = GetBrush(col);
        float r = MathF.Min(radius, MathF.Min(w, h) * 0.5f);
        if (r < 0.9f)
        {
            g.FillRectangle(br, x, y, w, h);
            return;
        }
        _scratchPath ??= new GraphicsPath();
        _scratchPath.Reset();
        float d = r * 2f;
        _scratchPath.AddArc(x, y, d, d, 180f, 90f);
        _scratchPath.AddArc(x + w - d, y, d, d, 270f, 90f);
        _scratchPath.AddArc(x + w - d, y + h - d, d, d, 0f, 90f);
        _scratchPath.AddArc(x, y + h - d, d, d, 90f, 90f);
        _scratchPath.CloseFigure();
        g.FillPath(br, _scratchPath);
    }

    private float[] _rawBands = new float[48];
    private float[] _smoothBands = new float[48];
    private float[] _displayBands = new float[48];
    private float[] _peakCaps = new float[48];
    private float _audioEnergy;
    private float _visProgress = 1f;
    private float _visibilityAlpha = 1f;
    private long _lastFrameTs = System.Diagnostics.Stopwatch.GetTimestamp();

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_equalizer.json");
        _presetsDir = Path.Combine(host.ConfigDirectory, "EqualizerPresets");
        Directory.CreateDirectory(_presetsDir);
        LoadConfig();
    }

    public void EnsureCaptureRunning(bool shouldRun)
    {
        if (shouldRun)
        {
            if (_capture != null) return;
            EnsureBandBuffers();
            _visProgress = _cfg.HideWhenSilent ? 0f : 1f;
            _visibilityAlpha = _visProgress;
            _lastFrameTs = System.Diagnostics.Stopwatch.GetTimestamp();
            _capture = new WasapiLoopbackCapture();
            _capture.SetPreferredDevice(_cfg.AudioOutputDevice);
            SyncAudioFilter();
            _capture.Start();
        }
        else if (_capture != null)
        {
            Stop();
        }
    }

    public void Start() => EnsureCaptureRunning(true);

    public void Stop()
    {
        _capture?.Stop();
        _capture?.Dispose();
        _capture = null;
        Array.Clear(_smoothBands);
        Array.Clear(_displayBands);
        Array.Clear(_peakCaps);
        _audioEnergy = 0f;
    }

    public void AutoCenter() { }

    public void ResetDefaults()
    {
        _cfg = BuiltInPresets["Neon Green"]();
        _cfg.Height = 46;
        SaveConfig();
        ApplyLive(save: false);
    }

    private void EnsureBandBuffers()
    {
        int n = Math.Clamp(_cfg.BarCount, 12, 96);
        if (_rawBands.Length != n)
        {
            _rawBands = new float[n];
            _smoothBands = new float[n];
            _displayBands = new float[n];
            _peakCaps = new float[n];
        }
    }

    private void ApplyLive(bool save = false, bool keepAnchor = true)
    {
        EnsureBandBuffers();
        if (save) SaveConfig();
        SyncAudioFilter();
        LayoutOrVisualChanged?.Invoke();
    }

    private void SyncAudioFilter()
    {
        if (_capture == null) return;
        IEnumerable<string> list = _cfg.AudioFilterMode == "Whitelist" ? _cfg.AudioWhitelist
            : (_cfg.AudioFilterMode == "Blacklist" ? _cfg.AudioBlacklist : []);
        _capture.SetAudioFilter(_cfg.AudioFilterMode, list);
    }

    public bool StepAudio()
    {
        if (_capture == null) return false;

        EnsureBandBuffers();
        int n = _rawBands.Length;
        bool hasAudio = _capture.SampleBands(_rawBands, _cfg.Sensitivity);

        float smooth = Math.Clamp(_cfg.Smoothness, 0.10f, 0.92f);
        float attack = MathF.Min(0.85f, 1f - smooth * 0.55f);
        float decay = 1f - smooth;
        float capDrop = _cfg.TargetFps >= 50 ? 0.014f : 0.026f;

        float maxBar = 0f;
        float energySum = 0f;
        int bassBands = Math.Max(2, n / 6);
        float bassSum = 0f;

        for (int i = 0; i < n; i++)
        {
            if (i < bassBands) bassSum += _rawBands[i];
            energySum += _rawBands[i];

            float target;
            if (_cfg.CenterBass)
            {
                float distFromCenter = MathF.Abs((i + 0.5f) / n - 0.5f) * 2f;
                float exactIdx = distFromCenter * (n - 1);
                int i0 = Math.Clamp((int)MathF.Floor(exactIdx), 0, n - 1);
                int i1 = Math.Clamp(i0 + 1, 0, n - 1);
                float frac = exactIdx - i0;
                target = _rawBands[i0] * (1f - frac) + _rawBands[i1] * frac;
            }
            else
            {
                target = _rawBands[i];
            }

            float cur = _smoothBands[i];
            cur = target > cur
                ? cur + (target - cur) * attack
                : cur + (target - cur) * decay;
            if (cur < 0.002f) cur = 0f;
            _smoothBands[i] = cur;
            if (cur > maxBar) maxBar = cur;

            if (cur >= _peakCaps[i]) _peakCaps[i] = cur;
            else _peakCaps[i] = MathF.Max(0f, _peakCaps[i] - capDrop);
        }

        bool isWave = _cfg.Style == "Smooth Wave";
        float sideW = isWave ? 0.24f : 0.14f;
        float midW = 1f - 2f * sideW;
        for (int i = 0; i < n; i++)
        {
            float prev = _smoothBands[i > 0 ? i - 1 : i];
            float cur = _smoothBands[i];
            float next = _smoothBands[i < n - 1 ? i + 1 : i];
            _displayBands[i] = prev * sideW + cur * midW + next * sideW;
        }

        float instEnergy = Math.Clamp((bassSum / bassBands) * 0.65f + (energySum / n) * 0.55f, 0f, 1f);
        _audioEnergy = instEnergy > _audioEnergy
            ? _audioEnergy + (instEnergy - _audioEnergy) * 0.36f
            : _audioEnergy + (instEnergy - _audioEnergy) * 0.12f;
        if (_audioEnergy < 0.003f) _audioEnergy = 0f;

        long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = Math.Clamp((float)((nowTs - _lastFrameTs) / (double)System.Diagnostics.Stopwatch.Frequency), 0.004f, 0.06f);
        _lastFrameTs = nowTs;

        bool shouldHide = _cfg.HideWhenSilent && !hasAudio;
        float targetVis = shouldHide ? 0f : 1f;
        if (_visProgress < targetVis)
            _visProgress = MathF.Min(targetVis, _visProgress + dt / 0.40f);
        else if (_visProgress > targetVis)
            _visProgress = MathF.Max(targetVis, _visProgress - dt / 0.45f);
        _visibilityAlpha = _visProgress * _visProgress * (3f - 2f * _visProgress);

        bool visMoving = _visProgress > 0f && _visProgress < 1f;
        return hasAudio || maxBar > 0.003f || visMoving;
    }

    private Color GetBandColor(int idx, int count, int alpha)
    {
        float t = count > 1 ? idx / (float)(count - 1) : 0f;
        if (_cfg.ColorMode == "Spectrum")
            return HsvToColor(t * 320f, 0.88f, 1.0f, alpha);

        Color c1 = WonderTheme.FromHex(_cfg.ColorPrimary, alpha);
        if (_cfg.ColorMode == "Solid") return c1;

        Color c2 = WonderTheme.FromHex(_cfg.ColorAccent, alpha);
        int r = (int)(c1.R + (c2.R - c1.R) * t);
        int g = (int)(c1.G + (c2.G - c1.G) * t);
        int b = (int)(c1.B + (c2.B - c1.B) * t);
        return Color.FromArgb(alpha, r, g, b);
    }

    private static Color HsvToColor(float hue, float sat, float val, int alpha)
    {
        float c = val * sat;
        float x = c * (1f - MathF.Abs((hue / 60f) % 2f - 1f));
        float m = val - c;
        (float r, float g, float b) = hue switch
        {
            < 60f  => (c, x, 0f),
            < 120f => (x, c, 0f),
            < 180f => (0f, c, x),
            < 240f => (0f, x, c),
            < 300f => (x, 0f, c),
            _      => (c, 0f, x)
        };
        return Color.FromArgb(alpha, (int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
    }

    public void RenderInline(Graphics g, RectangleF bounds)
    {
        if (_visibilityAlpha <= 0.005f) return;
        int alpha = Math.Clamp((int)MathF.Round(Math.Clamp(_cfg.Opacity, 40, 255) * _visibilityAlpha), 0, 255);
        int n = _displayBands.Length;
        if (n == 0 || bounds.Width < 16f || bounds.Height < 10f) return;

        float glowPower = _cfg.SoftGlow ? Math.Clamp(_cfg.GlowIntensity, 0f, 2.2f) : 0f;
        var st = g.Save();
        g.TranslateTransform(bounds.X, bounds.Y);
        int w = Math.Max(16, (int)MathF.Round(bounds.Width));
        int h = Math.Max(12, (int)MathF.Round(bounds.Height));

        switch (_cfg.Style)
        {
            case "Smooth Wave":
                RenderSmoothWave(g, w, h, n, alpha, glowPower);
                break;
            case "Segmented LED":
                RenderSegmentedLed(g, w, h, n, alpha, glowPower);
                break;
            case "Mirrored Bars":
            case "Pulse Outline":
                RenderBars(g, w, h, n, alpha, mirrored: true, glowPower);
                break;
            default:
                RenderBars(g, w, h, n, alpha, mirrored: false, glowPower);
                break;
        }

        g.Restore(st);
    }

    /// <summary>
    /// Renders Pulse Outline radiating outward along the exact perimeter of the cover art (rounded/square) or vinyl/circle.
    /// </summary>
    public void RenderPulseOutline(Graphics g, RectangleF artRect, bool isCircle, float cornerRadius)
    {
        if (_visibilityAlpha <= 0.005f) return;
        int alpha = Math.Clamp((int)MathF.Round(Math.Clamp(_cfg.Opacity, 40, 255) * _visibilityAlpha), 0, 255);
        int n = _displayBands.Length;
        if (n == 0 || artRect.Width < 16f || artRect.Height < 16f) return;

        float glowPower = _cfg.SoftGlow ? Math.Clamp(_cfg.GlowIntensity, 0f, 2.2f) : 0f;
        float maxBarLen = Math.Clamp(_cfg.Height * 0.48f, 14f, 48f);
        float gapFromArt = 3.5f + _audioEnergy * 2.5f;

        if (isCircle)
        {
            float cx = artRect.X + artRect.Width * 0.5f;
            float cy = artRect.Y + artRect.Height * 0.5f;
            float innerR = artRect.Width * 0.5f + gapFromArt;
            float strokeW = MathF.Max(1.8f, (2f * MathF.PI * innerR / n) * 0.56f);

            for (int i = 0; i < n; i++)
            {
                float angle = (i / (float)n) * 2f * MathF.PI - MathF.PI * 0.5f;
                float cos = MathF.Cos(angle);
                float sin = MathF.Sin(angle);
                float val = _displayBands[i];
                float len = MathF.Max(2.5f, val * maxBarLen);

                float x1 = cx + cos * innerR;
                float y1 = cy + sin * innerR;
                float x2 = cx + cos * (innerR + len);
                float y2 = cy + sin * (innerR + len);
                DrawOutlineSpoke(g, x1, y1, x2, y2, i, n, val, alpha, strokeW, glowPower);
            }

            int rimA = Math.Clamp((int)(alpha * (0.28f + _audioEnergy * 0.48f)), 0, 220);
            using var rim = new Pen(Color.FromArgb(rimA, WonderTheme.FromHex(_cfg.ColorPrimary)), 1.4f + _audioEnergy * 1.1f);
            g.DrawEllipse(rim, cx - innerR + 1.5f, cy - innerR + 1.5f, (innerR - 1.5f) * 2f, (innerR - 1.5f) * 2f);
            return;
        }

        // Rounded-rectangle / square cover art perimeter walker
        var outlineR = new RectangleF(
            artRect.X - gapFromArt,
            artRect.Y - gapFromArt,
            artRect.Width + gapFromArt * 2f,
            artRect.Height + gapFromArt * 2f);
        float rad = Math.Clamp(cornerRadius + gapFromArt * 0.6f, 0f, MathF.Min(outlineR.Width, outlineR.Height) * 0.5f);

        float straightW = MathF.Max(0f, outlineR.Width - rad * 2f);
        float straightH = MathF.Max(0f, outlineR.Height - rad * 2f);
        float arcLen = 0.5f * MathF.PI * rad;
        float totalPerim = 2f * (straightW + straightH) + 4f * arcLen;
        if (totalPerim < 8f) return;

        float strokeWRect = MathF.Max(1.8f, (totalPerim / n) * 0.54f);
        for (int i = 0; i < n; i++)
        {
            float dist = (i / (float)n) * totalPerim;
            SampleRoundedRectPerimeter(outlineR, rad, straightW, straightH, arcLen, dist, out float px, out float py, out float nx, out float ny);
            float val = _displayBands[i];
            float len = MathF.Max(2.5f, val * maxBarLen);
            DrawOutlineSpoke(g, px, py, px + nx * len, py + ny * len, i, n, val, alpha, strokeWRect, glowPower);
        }

        int rectRimA = Math.Clamp((int)(alpha * (0.28f + _audioEnergy * 0.48f)), 0, 220);
        using var rPath = WonderTheme.RoundRect(outlineR, rad);
        using var rPen = new Pen(Color.FromArgb(rectRimA, WonderTheme.FromHex(_cfg.ColorPrimary)), 1.4f + _audioEnergy * 1.1f);
        g.DrawPath(rPen, rPath);
    }

    private void DrawOutlineSpoke(Graphics g, float x1, float y1, float x2, float y2, int i, int n, float val, int alpha, float strokeW, float glowPower)
    {
        Color col = GetBandColor(i, n, alpha);
        if (glowPower > 0.02f && val > 0.04f)
        {
            float react = Math.Clamp((val * 0.6f + _audioEnergy * 0.5f) * glowPower, 0f, 1.4f);
            float maxExtra = 2.2f + react * 5.8f;
            int outerA = Math.Clamp((int)(alpha * 0.09f * react), 1, 38);
            int innerA = Math.Clamp((int)(alpha * 0.20f * react), 2, 72);
            g.DrawLine(GetSpokePen(Color.FromArgb(outerA, col), strokeW + maxExtra), x1, y1, x2, y2);
            g.DrawLine(GetSpokePen(Color.FromArgb(innerA, col), strokeW + maxExtra * 0.45f), x1, y1, x2, y2);
        }
        g.DrawLine(GetSpokePen(col, strokeW), x1, y1, x2, y2);
    }

    private static void SampleRoundedRectPerimeter(
        RectangleF r, float rad, float sw, float sh, float arc, float d,
        out float px, out float py, out float nx, out float ny)
    {
        // Segment 0: Top straight (left -> right)
        if (d < sw) { px = r.X + rad + d; py = r.Y; nx = 0f; ny = -1f; return; }
        d -= sw;
        // Segment 1: Top-right corner (-90° -> 0°)
        if (d < arc && rad > 0.01f)
        {
            float a = -MathF.PI * 0.5f + (d / arc) * (MathF.PI * 0.5f);
            nx = MathF.Cos(a); ny = MathF.Sin(a);
            px = (r.Right - rad) + nx * rad; py = (r.Y + rad) + ny * rad;
            return;
        }
        d -= arc;
        // Segment 2: Right straight (top -> bottom)
        if (d < sh) { px = r.Right; py = r.Y + rad + d; nx = 1f; ny = 0f; return; }
        d -= sh;
        // Segment 3: Bottom-right corner (0° -> 90°)
        if (d < arc && rad > 0.01f)
        {
            float a = (d / arc) * (MathF.PI * 0.5f);
            nx = MathF.Cos(a); ny = MathF.Sin(a);
            px = (r.Right - rad) + nx * rad; py = (r.Bottom - rad) + ny * rad;
            return;
        }
        d -= arc;
        // Segment 4: Bottom straight (right -> left)
        if (d < sw) { px = r.Right - rad - d; py = r.Bottom; nx = 0f; ny = 1f; return; }
        d -= sw;
        // Segment 5: Bottom-left corner (90° -> 180°)
        if (d < arc && rad > 0.01f)
        {
            float a = MathF.PI * 0.5f + (d / arc) * (MathF.PI * 0.5f);
            nx = MathF.Cos(a); ny = MathF.Sin(a);
            px = (r.X + rad) + nx * rad; py = (r.Bottom - rad) + ny * rad;
            return;
        }
        d -= arc;
        // Segment 6: Left straight (bottom -> top)
        if (d < sh) { px = r.X; py = r.Bottom - rad - d; nx = -1f; ny = 0f; return; }
        d -= sh;
        // Segment 7: Top-left corner (180° -> 270°)
        if (rad > 0.01f)
        {
            float a = MathF.PI + Math.Clamp(d / MathF.Max(0.01f, arc), 0f, 1f) * (MathF.PI * 0.5f);
            nx = MathF.Cos(a); ny = MathF.Sin(a);
            px = (r.X + rad) + nx * rad; py = (r.Y + rad) + ny * rad;
            return;
        }
        px = r.X; py = r.Y; nx = 0f; ny = -1f;
    }

    private void RenderBars(Graphics g, int w, int h, int n, int alpha, bool mirrored, float glowPower)
    {
        const float pad = 4f;
        float usableW = MathF.Max(20f, w - pad * 2f);
        float usableH = MathF.Max(20f, h - pad * 2f);
        float cfgGap = Math.Clamp(_cfg.BarGap, 1, 12);
        float gap = n > 1 ? MathF.Min(cfgGap, MathF.Max(0.5f, (usableW - n * 1.5f) / (n - 1))) : 0f;
        float barW = MathF.Max(1.5f, (usableW - gap * Math.Max(0, n - 1)) / n);
        float totalW = n * barW + Math.Max(0, n - 1) * gap;
        float startX = pad + MathF.Max(0f, (usableW - totalW) * 0.5f);
        float rad = MathF.Min(_cfg.BarRadius, barW * 0.5f);
        Color peakBase = WonderTheme.FromHex(_cfg.PeakColor, alpha);

        for (int i = 0; i < n; i++)
        {
            float val = _displayBands[i];
            float x = startX + i * (barW + gap);
            float bh = MathF.Max(3f, val * (mirrored ? usableH * 0.94f : usableH));
            float y = mirrored
                ? (h - bh) * 0.5f
                : (_cfg.FlipVertical ? pad : h - pad - bh);

            Color col = GetBandColor(i, n, alpha);

            if (glowPower > 0.02f && val > 0.03f)
            {
                float reactivity = Math.Clamp((val * 0.65f + _audioEnergy * 0.45f) * glowPower, 0f, 1.5f);
                float maxSpread = 2.5f + reactivity * 5.0f;
                int outerA = Math.Clamp((int)(alpha * 0.08f * reactivity), 1, 36);
                int innerA = Math.Clamp((int)(alpha * 0.18f * reactivity), 2, 70);
                FillRoundRectFast(g, Color.FromArgb(outerA, col), x - maxSpread, y - maxSpread, barW + maxSpread * 2f, bh + maxSpread * 2f, rad + maxSpread);
                float sp2 = maxSpread * 0.45f;
                FillRoundRectFast(g, Color.FromArgb(innerA, col), x - sp2, y - sp2, barW + sp2 * 2f, bh + sp2 * 2f, rad + sp2);
            }

            FillRoundRectFast(g, col, x, y, barW, bh, rad);

            if (_cfg.ShowPeakCaps && !mirrored && _peakCaps[i] > 0.03f)
            {
                float capY = _cfg.FlipVertical
                    ? pad + _peakCaps[i] * usableH + 2f
                    : h - pad - _peakCaps[i] * usableH - 5f;
                capY = Math.Clamp(capY, pad, h - pad - 3f);
                FillRoundRectFast(g, peakBase, x, capY, barW, 3f, 1.5f);
            }
        }
    }

    private void RenderSegmentedLed(Graphics g, int w, int h, int n, int alpha, float glowPower)
    {
        const float pad = 4f;
        float usableW = MathF.Max(20f, w - pad * 2f);
        float usableH = MathF.Max(20f, h - pad * 2f);
        float cfgGap = Math.Clamp(_cfg.BarGap, 1, 12);
        float gap = n > 1 ? MathF.Min(cfgGap, MathF.Max(0.5f, (usableW - n * 2f) / (n - 1))) : 0f;
        float barW = MathF.Max(2f, (usableW - gap * Math.Max(0, n - 1)) / n);
        float totalW = n * barW + Math.Max(0, n - 1) * gap;
        float startX = pad + MathF.Max(0f, (usableW - totalW) * 0.5f);
        const float segH = 5f;
        const float segGap = 3f;
        int maxSegs = Math.Max(4, (int)(usableH / (segH + segGap)));
        float rad = MathF.Min(_cfg.BarRadius, 2.5f);
        Color peakCol = WonderTheme.FromHex(_cfg.PeakColor, alpha);

        for (int i = 0; i < n; i++)
        {
            float val = _displayBands[i];
            float x = startX + i * (barW + gap);
            int lit = Math.Clamp((int)MathF.Round(val * maxSegs), 1, maxSegs);

            for (int s = 0; s < lit; s++)
            {
                float y = _cfg.FlipVertical
                    ? pad + s * (segH + segGap)
                    : h - pad - (s + 1) * segH - s * segGap;
                Color col = _cfg.ColorMode == "Gradient"
                    ? LerpColor(WonderTheme.FromHex(_cfg.ColorPrimary, alpha), WonderTheme.FromHex(_cfg.ColorAccent, alpha), s / (float)Math.Max(1, maxSegs - 1))
                    : GetBandColor(i, n, alpha);
                if (glowPower > 0.02f && val > 0.05f)
                {
                    float react = Math.Clamp(val * glowPower, 0f, 1.4f);
                    float sp = 2f + react * 2.8f;
                    int ga = Math.Clamp((int)(alpha * 0.14f * react), 2, 54);
                    FillRoundRectFast(g, Color.FromArgb(ga, col), x - sp, y - sp, barW + sp * 2f, segH + sp * 2f, rad + sp);
                }
                FillRoundRectFast(g, col, x, y, barW, segH, rad);
            }

            if (_cfg.ShowPeakCaps && _peakCaps[i] > 0.04f)
            {
                int ps = Math.Clamp((int)MathF.Round(_peakCaps[i] * (maxSegs - 1)), 0, maxSegs - 1);
                float py = _cfg.FlipVertical
                    ? pad + ps * (segH + segGap)
                    : h - pad - (ps + 1) * segH - ps * segGap;
                FillRoundRectFast(g, peakCol, x, py, barW, segH, rad);
            }
        }
    }

    private void RenderSmoothWave(Graphics g, int w, int h, int n, int alpha, float glowPower)
    {
        const float pad = 4f;
        float usableW = MathF.Max(20f, w - pad * 2f);
        float usableH = MathF.Max(20f, h - pad * 2f);
        float baseY = _cfg.FlipVertical ? pad : h - pad;

        if (_wavePts.Length != n) _wavePts = new PointF[n];
        for (int i = 0; i < n; i++)
        {
            float x = pad + (i / (float)Math.Max(1, n - 1)) * usableW;
            float edgeTaper = Math.Min(1f, Math.Min(i, n - 1 - i) / 2.5f);
            float amp = _displayBands[i] * edgeTaper * usableH;
            float y = _cfg.FlipVertical ? pad + amp : h - pad - amp;
            _wavePts[i] = new PointF(x, y);
        }

        Color c1 = WonderTheme.FromHex(_cfg.ColorPrimary, alpha);
        Color c2 = _cfg.ColorMode == "Solid" ? c1 : WonderTheme.FromHex(_cfg.ColorAccent, alpha);

        _scratchPath ??= new GraphicsPath();
        _scratchPath.Reset();
        _scratchPath.AddLine(_wavePts[0].X, baseY, _wavePts[0].X, _wavePts[0].Y);
        _scratchPath.AddCurve(_wavePts, 0.45f);
        _scratchPath.AddLine(_wavePts[^1].X, _wavePts[^1].Y, _wavePts[^1].X, baseY);
        _scratchPath.CloseFigure();

        float reactivity = Math.Clamp(_audioEnergy * glowPower, 0f, 1.5f);
        int fillTopAlpha = Math.Clamp((int)(alpha * (0.28f + reactivity * 0.24f)), 10, 195);
        using var fillGrad = new LinearGradientBrush(
            new RectangleF(0, pad, w, usableH),
            Color.FromArgb(fillTopAlpha, c1),
            Color.FromArgb(0, c2),
            _cfg.FlipVertical ? 270f : 90f);
        g.FillPath(fillGrad, _scratchPath);

        if (glowPower > 0.02f && _audioEnergy > 0.01f)
        {
            float maxW = 5f + reactivity * 13f;
            const int layers = 4;
            for (int l = layers; l >= 1; l--)
            {
                float frac = l / (float)layers;
                float lw = 2.4f + maxW * frac;
                float falloff = 1f - frac * 0.84f;
                int ga = Math.Clamp((int)(alpha * 0.14f * reactivity * falloff * falloff), 1, 58);
                g.DrawCurve(GetSpokePen(Color.FromArgb(ga, c1), lw), _wavePts, 0.45f);
            }
        }
        using var lineGrad = new LinearGradientBrush(new RectangleF(pad, 0, usableW, h), c1, c2, 0f);
        using var pen = new Pen(lineGrad, 2.4f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawCurve(pen, _wavePts, 0.45f);
    }

    private void RenderPulseRing(Graphics g, int w, int h, int n, int alpha, float glowPower)
    {
        float cx = w * 0.5f;
        float cy = h * 0.5f;
        float minDim = MathF.Min(w, h);
        // Ring breathes outward slightly with the beat!
        float beatExpand = _audioEnergy * minDim * 0.025f;
        float innerR = minDim * 0.26f + beatExpand;
        float maxBarLen = minDim * 0.20f;
        float strokeW = MathF.Max(2f, (2f * MathF.PI * innerR / n) * 0.58f);

        for (int i = 0; i < n; i++)
        {
            float angle = (i / (float)n) * 2f * MathF.PI - MathF.PI * 0.5f;
            float cos = MathF.Cos(angle);
            float sin = MathF.Sin(angle);
            float val = _displayBands[i];
            float len = MathF.Max(4f, val * maxBarLen);

            float x1 = cx + cos * innerR;
            float y1 = cy + sin * innerR;
            float x2 = cx + cos * (innerR + len);
            float y2 = cy + sin * (innerR + len);

            Color col = GetBandColor(i, n, alpha);
            if (glowPower > 0.02f && val > 0.04f)
            {
                float react = Math.Clamp((val * 0.6f + _audioEnergy * 0.5f) * glowPower, 0f, 1.4f);
                float maxExtra = 2.5f + react * 6.5f;
                for (int l = 4; l >= 1; l--)
                {
                    float frac = l / 4f;
                    float falloff = 1f - frac * 0.82f;
                    int ga = Math.Clamp((int)(alpha * 0.11f * react * falloff * falloff), 1, 56);
                    using var gp = new Pen(Color.FromArgb(ga, col), strokeW + maxExtra * frac) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawLine(gp, x1, y1, x2, y2);
                }
            }
            using var p = new Pen(col, strokeW) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(p, x1, y1, x2, y2);
        }

        // Sound-reactive inner ring rim
        int rimA = Math.Clamp((int)(alpha * (0.25f + _audioEnergy * 0.45f)), 0, 220);
        using var rim = new Pen(Color.FromArgb(rimA, WonderTheme.FromHex(_cfg.ColorPrimary)), 1.5f + _audioEnergy * 1.2f);
        g.DrawEllipse(rim, cx - innerR + 2, cy - innerR + 2, (innerR - 2) * 2, (innerR - 2) * 2);
    }

    private static Color LerpColor(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(a.A, (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    // --- Preset Management (Save / Save As / Rename / Delete / Import / Export .wwe) ---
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
        File.WriteAllText(Path.Combine(_presetsDir, name + ".wwe"),
            JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true }));
        var hidden = LoadHiddenPresets();
        if (hidden.Remove(name)) SaveHiddenPresets(hidden);
        _cfg.PresetName = name;
        SaveConfig();
    }

    private void DeletePreset(string name)
    {
        string p = Path.Combine(_presetsDir, name + ".wwe");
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
            foreach (var f in Directory.GetFiles(_presetsDir, "*.wwe"))
            {
                string n = Path.GetFileNameWithoutExtension(f);
                if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
            }
        }
        if (names.Count == 0) names.Add("Neon Green");
        return [.. names];
    }

    private void LoadPresetByName(string name)
    {
        string keepLayer = _cfg.LayerMode;
        bool keepLock = _cfg.LockPosition;
        string keepAudioDevice = _cfg.AudioOutputDevice;
        string keepAudioMode = _cfg.AudioFilterMode;
        var keepAudioWhite = new List<string>(_cfg.AudioWhitelist);
        var keepAudioBlack = new List<string>(_cfg.AudioBlacklist);
        WonderEqualizerConfig? next = null;

        string p = Path.Combine(_presetsDir, name + ".wwe");
        if (File.Exists(p))
        {
            try { next = JsonSerializer.Deserialize<WonderEqualizerConfig>(File.ReadAllText(p)); } catch { }
        }
        else if (BuiltInPresets.TryGetValue(name, out var factory))
        {
            next = factory();
        }
        if (next == null) return;

        next.PresetName = name;
        next.LayerMode = keepLayer;
        next.LockPosition = keepLock;
        next.AudioOutputDevice = string.IsNullOrWhiteSpace(keepAudioDevice) ? "Auto (Active Output)" : keepAudioDevice;
        next.AudioFilterMode = keepAudioMode;
        next.AudioWhitelist = keepAudioWhite;
        next.AudioBlacklist = keepAudioBlack;
        _cfg = next;
        if (_cfg.Style.Equals("Pulse Ring", StringComparison.OrdinalIgnoreCase)) _cfg.Style = "Pulse Outline";
        if (_cfg.Height > 160) _cfg.Height = 46;
        _capture?.SetPreferredDevice(_cfg.AudioOutputDevice);
        SyncAudioFilter();
        ApplyLive(save: true);
    }

    public void AppendSchemaItems(List<SettingItem> appearance, List<SettingItem> behavior, List<SettingItem> dataSource,
        bool isModuleEnabled = true, Action<bool>? setModuleEnabled = null)
    {
        bool isBarStyle = _cfg.Style is "Classic Bars" or "Mirrored Bars" or "Segmented LED";
        string countLbl = _cfg.Style == "Smooth Wave" ? "Points" : (_cfg.Style == "Pulse Outline" ? "Spokes" : "Bars");
        string sizeLbl = _cfg.Style == "Pulse Outline" ? "Outline Reach" : "Height";

        if (setModuleEnabled != null)
        {
            appearance.Add(new ToggleItem("Show Audio Equalizer", isModuleEnabled,
                v => setModuleEnabled(v), Span: SettingSpan.Full, RebuildOnChange: true));
        }

        appearance.AddRange([
            new DropdownItem("Visualizer Preset", GetAllPresetNames(), _cfg.PresetName,
                name => { if (!isModuleEnabled) setModuleEnabled?.Invoke(true); LoadPresetByName(name); }, Span: SettingSpan.Full, RebuildOnChange: true),
            new ActionRowItem(null,
            [
                new SettingAction("Save", () => SaveCurrentPresetAs(string.IsNullOrWhiteSpace(_cfg.PresetName) ? "Custom" : _cfg.PresetName), Primary: true, RebuildOnClick: true),
                new SettingAction("Save As", () =>
                {
                    using var dlg = new EqNameDialog("Save Preset As", _cfg.PresetName);
                    if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
                        SaveCurrentPresetAs(dlg.EnteredName);
                }, RebuildOnClick: true),
                new SettingAction("Delete", () =>
                {
                    string toDelete = _cfg.PresetName;
                    DeletePreset(toDelete);
                    string nextName = GetAllPresetNames().FirstOrDefault(x => !x.Equals(toDelete, StringComparison.OrdinalIgnoreCase)) ?? "Neon Green";
                    LoadPresetByName(nextName);
                }, Danger: true, RebuildOnClick: true),
                new SettingAction("Import", () =>
                {
                    using var dlg = new OpenFileDialog { Title = "Import Spectrum Preset", Filter = "Spectrum Preset (*.wwe)|*.wwe" };
                    if (dlg.ShowDialog() == DialogResult.OK)
                    {
                        try
                        {
                            var imp = JsonSerializer.Deserialize<WonderEqualizerConfig>(File.ReadAllText(dlg.FileName));
                            if (imp != null)
                            {
                                string name = SanitizeName(Path.GetFileNameWithoutExtension(dlg.FileName));
                                imp.PresetName = name;
                                File.WriteAllText(Path.Combine(_presetsDir, name + ".wwe"), JsonSerializer.Serialize(imp, new JsonSerializerOptions { WriteIndented = true }));
                                if (!isModuleEnabled) setModuleEnabled?.Invoke(true);
                                LoadPresetByName(name);
                            }
                        }
                        catch { }
                    }
                }, RebuildOnClick: true),
                new SettingAction("Export", () =>
                {
                    using var dlg = new SaveFileDialog { Title = "Export Spectrum Preset", Filter = "Spectrum Preset (*.wwe)|*.wwe", FileName = $"{_cfg.PresetName}.wwe" };
                    if (dlg.ShowDialog() == DialogResult.OK)
                        File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true }));
                })
            ]),
            new DropdownItem("Visualizer Style", ["Classic Bars", "Mirrored Bars", "Smooth Wave", "Segmented LED", "Pulse Outline"], _cfg.Style,
                v => { _cfg.Style = v; if (!isModuleEnabled) setModuleEnabled?.Invoke(true); ApplyLive(save: true); }, Span: SettingSpan.Half, RebuildOnChange: true),
            new SegmentedItem("Color Mode", ["Gradient", "Solid", "Spectrum"], _cfg.ColorMode,
                v => { _cfg.ColorMode = v; ApplyLive(save: true); }, Span: SettingSpan.Half, RebuildOnChange: true)
        ]);

        if (_cfg.ColorMode != "Spectrum")
            appearance.Add(new ColorItem("Primary Color", _cfg.ColorPrimary, h => { _cfg.ColorPrimary = h; ApplyLive(save: true); }, Span: _cfg.ColorMode == "Gradient" ? SettingSpan.Half : SettingSpan.Full));
        if (_cfg.ColorMode == "Gradient")
            appearance.Add(new ColorItem("Accent Color", _cfg.ColorAccent, h => { _cfg.ColorAccent = h; ApplyLive(save: true); }, Span: SettingSpan.Half));

        appearance.AddRange([
            new SliderItem(countLbl, 12, 96, _cfg.BarCount, "", 0, v => { _cfg.BarCount = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), Span: SettingSpan.Third),
            new SliderItem(sizeLbl, 22, 160, Math.Clamp(_cfg.Height, 22, 160), " px", 0, v => { _cfg.Height = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), Span: SettingSpan.Third),
            new SliderItem("Opacity", 40, 255, _cfg.Opacity, "", 0, v => { _cfg.Opacity = (int)v; ApplyLive(save: false); }, _ => SaveConfig(), Span: SettingSpan.Third)
        ]);

        if (isBarStyle)
        {
            appearance.Add(new StepperItem("Bar Gap", 1, 12, _cfg.BarGap, 1, " px", v => { _cfg.BarGap = v; ApplyLive(save: true); }, Span: SettingSpan.Half));
            appearance.Add(new StepperItem("Bar Radius", 0, 12, _cfg.BarRadius, 1, " px", v => { _cfg.BarRadius = v; ApplyLive(save: true); }, Span: SettingSpan.Half));
        }

        behavior.AddRange([
            new SegmentedItem("Target Framerate", ["30 FPS", "60 FPS"], _cfg.TargetFps >= 50 ? "60 FPS" : "30 FPS",
                v => { _cfg.TargetFps = v.StartsWith("60") ? 60 : 30; ApplyLive(save: true); }, Span: SettingSpan.Half),
            new ToggleItem("Hide When Silent", _cfg.HideWhenSilent, v => { _cfg.HideWhenSilent = v; ApplyLive(save: true); }, Span: SettingSpan.Half),
            new SliderItem("Sensitivity", 0.4f, 3.0f, _cfg.Sensitivity, "x", 2, v => _cfg.Sensitivity = v, _ => SaveConfig(), Span: SettingSpan.Half),
            new SliderItem("Smoothness", 0.15f, 0.90f, _cfg.Smoothness, "", 2, v => _cfg.Smoothness = v, _ => SaveConfig(), Span: SettingSpan.Half)
        ]);

        var outputDevices = new List<string> { "Auto (Active Output)" };
        foreach (var devName in WasapiLoopbackCapture.GetActiveOutputDeviceNames())
            if (!outputDevices.Contains(devName, StringComparer.OrdinalIgnoreCase))
                outputDevices.Add(devName);
        if (!string.IsNullOrWhiteSpace(_cfg.AudioOutputDevice) &&
            !outputDevices.Contains(_cfg.AudioOutputDevice, StringComparer.OrdinalIgnoreCase))
            outputDevices.Add(_cfg.AudioOutputDevice);

        string activeDevTag = !string.IsNullOrWhiteSpace(_capture?.ActiveDeviceName)
            ? $" ({_capture!.ActiveDeviceName})"
            : "";
        dataSource.Add(new DropdownItem($"Audio Output Device{activeDevTag}", [.. outputDevices],
            string.IsNullOrWhiteSpace(_cfg.AudioOutputDevice) ? "Auto (Active Output)" : _cfg.AudioOutputDevice,
            v =>
            {
                _cfg.AudioOutputDevice = v;
                _capture?.SetPreferredDevice(v);
                SaveConfig();
            }, Span: SettingSpan.Full));

        dataSource.Add(new SegmentedItem($"Audio Source Filter ({_capture?.ActiveSourceSummary ?? _cfg.AudioFilterMode})",
            ["All Apps", "Whitelist", "Blacklist"], _cfg.AudioFilterMode,
            v => { _cfg.AudioFilterMode = v; SyncAudioFilter(); SaveConfig(); }, Span: SettingSpan.Full, RebuildOnChange: true));

        if (_cfg.AudioFilterMode == "Whitelist")
        {
            string selW = _cfg.AudioWhitelist.Count > 0 ? _cfg.AudioWhitelist[0] : "(None)";
            dataSource.Add(new DropdownItem("Sound Whitelist (react ONLY to these apps)",
                _cfg.AudioWhitelist.Count > 0 ? [.. _cfg.AudioWhitelist] : ["(None)"], selW, v => selW = v, Span: SettingSpan.Full));
            dataSource.Add(new ActionRowItem(null,
            [
                new SettingAction("+ Add App", () =>
                {
                    using var dlg = new AppRulePickerDialog("Add Sound Source to Whitelist", audioAppsFirst: true);
                    if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedProcess))
                    {
                        string proc = NormalizeProcName(dlg.SelectedProcess);
                        if (!string.IsNullOrEmpty(proc) && !_cfg.AudioWhitelist.Any(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase)))
                            _cfg.AudioWhitelist.Add(proc);
                        SyncAudioFilter(); SaveConfig();
                    }
                }, Primary: true, RebuildOnClick: true),
                new SettingAction("Remove", () =>
                {
                    if (_cfg.AudioWhitelist.RemoveAll(x => x.Equals(selW, StringComparison.OrdinalIgnoreCase)) > 0)
                    { SyncAudioFilter(); SaveConfig(); }
                }, Danger: true, RebuildOnClick: true)
            ]));
        }
        else if (_cfg.AudioFilterMode == "Blacklist")
        {
            string selB = _cfg.AudioBlacklist.Count > 0 ? _cfg.AudioBlacklist[0] : "(None)";
            dataSource.Add(new DropdownItem("Sound Blacklist (ignore these apps)",
                _cfg.AudioBlacklist.Count > 0 ? [.. _cfg.AudioBlacklist] : ["(None)"], selB, v => selB = v, Span: SettingSpan.Full));
            dataSource.Add(new ActionRowItem(null,
            [
                new SettingAction("+ Add App", () =>
                {
                    using var dlg = new AppRulePickerDialog("Add Sound Source to Blacklist", audioAppsFirst: true);
                    if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedProcess))
                    {
                        string proc = NormalizeProcName(dlg.SelectedProcess);
                        if (!string.IsNullOrEmpty(proc) && !_cfg.AudioBlacklist.Any(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase)))
                            _cfg.AudioBlacklist.Add(proc);
                        SyncAudioFilter(); SaveConfig();
                    }
                }, Primary: true, RebuildOnClick: true),
                new SettingAction("Remove", () =>
                {
                    if (_cfg.AudioBlacklist.RemoveAll(x => x.Equals(selB, StringComparison.OrdinalIgnoreCase)) > 0)
                    { SyncAudioFilter(); SaveConfig(); }
                }, Danger: true, RebuildOnClick: true)
            ]));
        }
    }

    private static string NormalizeProcName(string raw)
    {
        string s = raw.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        return s.Trim();
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
                _cfg = JsonSerializer.Deserialize<WonderEqualizerConfig>(File.ReadAllText(_cfgPath)) ?? new WonderEqualizerConfig();
            if (_cfg.Style.Equals("Pulse Ring", StringComparison.OrdinalIgnoreCase)) _cfg.Style = "Pulse Outline";
            if (_cfg.Height > 160 || _cfg.Height < 22) _cfg.Height = 46;
            if (string.IsNullOrWhiteSpace(_cfg.AudioOutputDevice)) _cfg.AudioOutputDevice = "Auto (Active Output)";
            _cfg.AudioWhitelist ??= [];
            _cfg.AudioBlacklist ??= [];
        }
        catch { _cfg = new WonderEqualizerConfig(); }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        _scratchSpokePen?.Dispose(); _scratchSpokePen = null;
        _scratchBrush?.Dispose(); _scratchBrush = null;
        _scratchPath?.Dispose(); _scratchPath = null;
    }
}

internal sealed class AppRulePickerDialog : Form
{
    private readonly TextBox _input;
    public string SelectedProcess => _input.Text.Trim();

    public AppRulePickerDialog(string title, bool audioAppsFirst = false)
    {
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(420, 420);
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

        Controls.Add(new Label
        {
            Text = audioAppsFirst
                ? "Pick an audio app below or type a process name (e.g. Spotify, Discord):"
                : "Pick a running app below or type a process name (e.g. cs2, chrome):",
            Location = new Point(18, 42),
            Size = new Size(384, 20),
            ForeColor = WonderTheme.TextMuted,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        });

        var boxHost = new Panel { Location = new Point(18, 66), Size = new Size(384, 34), BackColor = WonderTheme.BgInput };
        boxHost.Paint += (_, e) =>
        {
            using var p = new Pen(WonderTheme.Border, 1f);
            e.Graphics.DrawRectangle(p, 0, 0, boxHost.Width - 1, boxHost.Height - 1);
        };
        _input = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = WonderTheme.BgInput,
            ForeColor = WonderTheme.TextMain,
            Font = WonderTheme.FontBody,
            Location = new Point(10, 8),
            Size = new Size(364, 20)
        };
        boxHost.Controls.Add(_input);
        Controls.Add(boxHost);

        var scroll = new WonderScrollPanel { Location = new Point(18, 110), Size = new Size(384, 250) };
        var running = new List<string>();
        if (audioAppsFirst)
        {
            foreach (var a in WasapiLoopbackCapture.GetActiveAudioAppNames())
                if (!running.Contains(a, StringComparer.OrdinalIgnoreCase)) running.Add(a);
        }
        try
        {
            var others = new List<string>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.ProcessName) &&
                        !p.ProcessName.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase) &&
                        !running.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase) &&
                        !others.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase))
                    {
                        others.Add(p.ProcessName);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            others.Sort(StringComparer.OrdinalIgnoreCase);
            running.AddRange(others);
        }
        catch { }

        var rows = new List<Control>();
        foreach (var proc in running)
        {
            var btn = new WonderButton(proc, 366, 32);
            btn.Click += (_, _) => { _input.Text = proc; DialogResult = DialogResult.OK; Close(); };
            rows.Add(btn);
        }
        scroll.SetContent(rows, gap: 6);
        Controls.Add(scroll);

        var btnCancel = new WonderButton("Cancel", 104, 32) { Location = new Point(186, 372) };
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        var btnOk = new WonderButton("Add App", 104, 32, primary: true) { Location = new Point(298, 372) };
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
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); }
        else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        base.OnKeyDown(e);
    }
}

internal sealed class EqNameDialog : Form
{
    private readonly TextBox _input;
    public string EnteredName => _input.Text.Trim();

    public EqNameDialog(string title, string initial)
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
