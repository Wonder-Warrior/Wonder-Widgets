using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderEqualizerAddon;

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
    public int Height { get; set; } = 130;
    public int Opacity { get; set; } = 240;
    public string LayerMode { get; set; } = "Desktop Wallpaper";
    public bool LockPosition { get; set; } = true;

    // Visualizer Style & Audio Response
    public string Style { get; set; } = "Mirrored Bars"; // Classic Bars | Mirrored Bars | Smooth Wave | Segmented LED | Pulse Ring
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
    public bool HideWhenSilent { get; set; } = true;
    public bool FlipVertical { get; set; } = false;

    // Audio Source Filter (All Apps | Whitelist | Blacklist)
    public string AudioFilterMode { get; set; } = "All Apps";
    public List<string> AudioWhitelist { get; set; } = [];
    public List<string> AudioBlacklist { get; set; } = [];

    public WonderEqualizerConfig Clone() => JsonSerializer.Deserialize<WonderEqualizerConfig>(JsonSerializer.Serialize(this))!;
}

public sealed class WonderEqualizerAddon : IWidgetAddon
{
    public string Id => "wonder-equalizer";
    public string Name => "Equalizer";
    public string Description => "Real-time desktop audio visualizer that reacts to everything playing on your PC. Choose from bars, mirrored waves, LED blocks, or a pulse ring — with per-app audio filtering and zero-CPU silence sleep.";
    public string Version => "1.3";
    public string IconGlyph => "ılı";
    public bool EnabledByDefault => true;
    public bool IsRunning => _window != null && !_window.IsDisposed;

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
        ["Orbit Ring"] = () => new WonderEqualizerConfig
        {
            PresetName = "Orbit Ring", PresetPlacement = "Center",
            Width = 300, Height = 300, Style = "Pulse Ring", ColorMode = "Gradient",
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
            Width = 320, Height = 320, Style = "Pulse Ring", ColorMode = "Gradient",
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

    private LayeredWidgetWindow? _window;
    private WasapiLoopbackCapture? _capture;
    private System.Windows.Forms.Timer? _frameTimer;

    private float[] _rawBands = new float[48];
    private float[] _smoothBands = new float[48];
    private float[] _displayBands = new float[48];
    private float[] _peakCaps = new float[48];
    private float _audioEnergy;
    private float _visProgress = 1f;
    private float _visibilityAlpha = 1f;
    private long _lastFrameTs = System.Diagnostics.Stopwatch.GetTimestamp();
    private bool _sleeping;

    private double _anchorX, _anchorY;
    private bool _anchorInit;
    private WonderPixelInput? _posXInput, _posYInput;

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_equalizer.json");
        _presetsDir = Path.Combine(host.ConfigDirectory, "EqualizerPresets");
        Directory.CreateDirectory(_presetsDir);
        LoadConfig();
    }

    public void Start()
    {
        if (IsRunning) return;

        EnsureBandBuffers();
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

        _visProgress = _cfg.HideWhenSilent ? 0f : 1f;
        _visibilityAlpha = _visProgress;
        _lastFrameTs = System.Diagnostics.Stopwatch.GetTimestamp();
        _sleeping = false;

        CreateWidgetWindow();

        _capture = new WasapiLoopbackCapture();
        SyncAudioFilter();
        _capture.Start();

        _frameTimer = new System.Windows.Forms.Timer { Interval = _cfg.TargetFps >= 50 ? 16 : 33 };
        _frameTimer.Tick += OnFrameTick;
        _frameTimer.Start();
    }

    public void Stop()
    {
        _frameTimer?.Stop();
        _frameTimer?.Dispose();
        _frameTimer = null;

        _capture?.Stop();
        _capture?.Dispose();
        _capture = null;

        DisposeWidgetWindow();
    }

    public void AutoCenter()
    {
        CenterX(save: false);
        CenterY(save: true);
    }

    public void CenterX(bool save = true)
    {
        var b = GetScreenBounds();
        _cfg.PosX = b.X + (b.Width - _cfg.Width) / 2;
        _cfg.HasSavedPosition = true;
        CaptureAnchorFromPos();
        if (_posXInput != null && !_posXInput.IsDisposed) _posXInput.Value = _cfg.PosX;
        ApplyLive(save, keepAnchor: false);
    }

    public void CenterY(bool save = true)
    {
        var b = GetScreenBounds();
        _cfg.PosY = b.Y + (b.Height - _cfg.Height) / 2;
        _cfg.HasSavedPosition = true;
        CaptureAnchorFromPos();
        if (_posYInput != null && !_posYInput.IsDisposed) _posYInput.Value = _cfg.PosY;
        ApplyLive(save, keepAnchor: false);
    }

    public void ResetDefaults()
    {
        _cfg = BuiltInPresets["Neon Green"]();
        _cfg.LockPosition = true;
        _cfg.HasSavedPosition = false;
        _cfg.HasSavedAnchor = false;
        ApplyPresetPlacement(_cfg.PresetPlacement);
        CaptureAnchorFromPos();
        SaveConfig();
        ApplyLive(save: false, keepAnchor: false);
    }

    private Rectangle GetScreenBounds() =>
        (_window != null && !_window.IsDisposed ? Screen.FromHandle(_window.Handle) : Screen.PrimaryScreen)!.Bounds;

    private void ApplyPresetPlacement(string placement)
    {
        var b = GetScreenBounds();
        switch (placement)
        {
            case "TopCenter":
                _cfg.PosX = b.X + (b.Width - _cfg.Width) / 2;
                _cfg.PosY = b.Y + 64;
                break;
            case "Center":
                _cfg.PosX = b.X + (b.Width - _cfg.Width) / 2;
                _cfg.PosY = b.Y + (b.Height - _cfg.Height) / 2;
                break;
            default: // BottomCenter
                _cfg.PosX = b.X + (b.Width - _cfg.Width) / 2;
                _cfg.PosY = b.Bottom - _cfg.Height - 96;
                break;
        }
    }

    private void CaptureAnchorFromPos()
    {
        _anchorX = _cfg.PosX + _cfg.Width * 0.5;
        _anchorY = _cfg.PosY + _cfg.Height * 0.5;
        _anchorInit = true;
        _cfg.AnchorX = _anchorX;
        _cfg.AnchorY = _anchorY;
        _cfg.HasSavedAnchor = true;
    }

    private void ApplyAnchorToPos()
    {
        if (!_anchorInit) { CaptureAnchorFromPos(); return; }
        _cfg.PosX = (int)Math.Round(_anchorX - _cfg.Width * 0.5);
        _cfg.PosY = (int)Math.Round(_anchorY - _cfg.Height * 0.5);
        if (_posXInput != null && !_posXInput.IsDisposed) _posXInput.Value = _cfg.PosX;
        if (_posYInput != null && !_posYInput.IsDisposed) _posYInput.Value = _cfg.PosY;
    }

    private void CreateWidgetWindow()
    {
        DisposeWidgetWindow();
        _window = new LayeredWidgetWindow("Wonder Widgets - Equalizer", _cfg.PosX, _cfg.PosY, _cfg.Width, _cfg.Height)
        {
            LockPosition = _cfg.LockPosition,
            LayerMode = _cfg.LayerMode,
            MasterOpacity = (byte)Math.Clamp(_cfg.Opacity, 30, 255)
        };
        _window.RenderFrame += OnRender;
        _window.DisplaySettingsChanged += () =>
        {
            if (_window == null || _window.IsDisposed) return;
            _window.ApplyLayerMode(_cfg.PosX, _cfg.PosY, _cfg.Width, _cfg.Height);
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
        if (keepAnchor) ApplyAnchorToPos();
        else CaptureAnchorFromPos();

        if (save) SaveConfig();
        if (!IsRunning || _window == null) return;

        if (_frameTimer != null)
            _frameTimer.Interval = _cfg.TargetFps >= 50 ? 16 : 33;

        if (_window.LayerMode != _cfg.LayerMode)
        {
            CreateWidgetWindow();
            return;
        }

        _sleeping = false;
        _window.LockPosition = _cfg.LockPosition;
        _window.MasterOpacity = (byte)Math.Clamp(_cfg.Opacity, 30, 255);
        _window.UpdateBoundsAndRedraw(_cfg.PosX, _cfg.PosY, _cfg.Width, _cfg.Height);
    }

    private void SyncAudioFilter()
    {
        if (_capture == null) return;
        IEnumerable<string> list = _cfg.AudioFilterMode == "Whitelist" ? _cfg.AudioWhitelist
            : (_cfg.AudioFilterMode == "Blacklist" ? _cfg.AudioBlacklist : []);
        _capture.SetAudioFilter(_cfg.AudioFilterMode, list);
    }

    private void OnFrameTick(object? sender, EventArgs e)
    {
        if (_capture == null || _window == null || _window.IsDisposed) return;

        EnsureBandBuffers();
        int n = _rawBands.Length;
        bool hasAudio = _capture.SampleBands(_rawBands, _cfg.Sensitivity);

        // Optional symmetric bass-in-center mirror (Monstercat style!)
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
                // Smoothly interpolate mirrored bass-in-center mapping (no duplicate adjacent bins!)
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

        // Spatial 3-tap smoothing into _displayBands (liquid-smooth wave & organic bar transitions, zero plateaus!)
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

        // Track live sound energy (weighted toward bass punch + overall loudness) for sound-reactive glow!
        float instEnergy = Math.Clamp((bassSum / bassBands) * 0.65f + (energySum / n) * 0.55f, 0f, 1f);
        _audioEnergy = instEnergy > _audioEnergy
            ? _audioEnergy + (instEnergy - _audioEnergy) * 0.36f
            : _audioEnergy + (instEnergy - _audioEnergy) * 0.12f;
        if (_audioEnergy < 0.003f) _audioEnergy = 0f;

        // Unified smooth S-curve fade-out / fade-in (identical 0.45s hide / 0.40s show transition across all widgets)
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
        _window.MasterOpacity = (byte)Math.Clamp((int)MathF.Round(255f * _visibilityAlpha), 0, 255);

        // Zero-CPU sleep when completely silent and settled!
        bool settled = !hasAudio && maxBar < 0.003f && (!_cfg.HideWhenSilent || _visProgress <= 0f);
        if (settled)
        {
            if (!_sleeping)
            {
                _sleeping = true;
                _window.UpdateBoundsAndRedraw(_cfg.PosX, _cfg.PosY, _cfg.Width, _cfg.Height);
            }
            return;
        }

        _sleeping = false;
        _window.UpdateBoundsAndRedraw(_cfg.PosX, _cfg.PosY, _cfg.Width, _cfg.Height);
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

    private void OnRender(Graphics g, int w, int h)
    {
        if (_visibilityAlpha <= 0.005f) return;

        int alpha = 255;
        int n = _displayBands.Length;
        if (n == 0) return;

        // Sound-reactive glow intensity (applied directly to each bar / wave / LED / ring element — no floating background blob!)
        float glowPower = _cfg.SoftGlow ? Math.Clamp(_cfg.GlowIntensity, 0f, 2.2f) : 0f;

        // Subtle unlock guide border so user can see drag bounds while unlocked
        if (!_cfg.LockPosition)
        {
            using var guide = new Pen(Color.FromArgb(95, WonderTheme.Brand400), 1f) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(guide, 1, 1, w - 3, h - 3);
        }

        switch (_cfg.Style)
        {
            case "Pulse Ring":
                RenderPulseRing(g, w, h, n, alpha, glowPower);
                break;
            case "Smooth Wave":
                RenderSmoothWave(g, w, h, n, alpha, glowPower);
                break;
            case "Segmented LED":
                RenderSegmentedLed(g, w, h, n, alpha, glowPower);
                break;
            case "Mirrored Bars":
                RenderBars(g, w, h, n, alpha, mirrored: true, glowPower);
                break;
            default:
                RenderBars(g, w, h, n, alpha, mirrored: false, glowPower);
                break;
        }
    }

    private void RenderBars(Graphics g, int w, int h, int n, int alpha, bool mirrored, float glowPower)
    {
        const float pad = 12f;
        float usableW = MathF.Max(20f, w - pad * 2f);
        float usableH = MathF.Max(20f, h - pad * 2f);
        float gap = Math.Clamp(_cfg.BarGap, 1, 12);
        float barW = MathF.Max(2f, (usableW - gap * (n - 1)) / n);
        float rad = MathF.Min(_cfg.BarRadius, barW * 0.5f);
        Color peakBase = WonderTheme.FromHex(_cfg.PeakColor, alpha);

        for (int i = 0; i < n; i++)
        {
            float val = _displayBands[i];
            float x = pad + i * (barW + gap);
            float bh = MathF.Max(3f, val * (mirrored ? usableH * 0.94f : usableH));
            float y = mirrored
                ? (h - bh) * 0.5f
                : (_cfg.FlipVertical ? pad : h - pad - bh);

            Color col = GetBandColor(i, n, alpha);

            if (glowPower > 0.02f && val > 0.03f)
            {
                // 5-layer feathered quadratic falloff -> silky soft halo with zero distinguishable bands!
                float reactivity = Math.Clamp((val * 0.65f + _audioEnergy * 0.45f) * glowPower, 0f, 1.5f);
                float maxSpread = 2.5f + reactivity * 5.0f;
                const int layers = 5;
                for (int l = layers; l >= 1; l--)
                {
                    float frac = l / (float)layers;
                    float sp = maxSpread * frac;
                    float falloff = (1f - frac * 0.82f);
                    int ga = Math.Clamp((int)(alpha * 0.11f * reactivity * falloff * falloff), 1, 64);
                    using var gp = WonderTheme.RoundRect(new RectangleF(x - sp, y - sp, barW + sp * 2f, bh + sp * 2f), rad + sp);
                    using var gbr = new SolidBrush(Color.FromArgb(ga, col));
                    g.FillPath(gbr, gp);
                }
            }

            using var path = WonderTheme.RoundRect(new RectangleF(x, y, barW, bh), rad);
            using var br = new SolidBrush(col);
            g.FillPath(br, path);

            if (_cfg.ShowPeakCaps && !mirrored && _peakCaps[i] > 0.03f)
            {
                float capY = _cfg.FlipVertical
                    ? pad + _peakCaps[i] * usableH + 2f
                    : h - pad - _peakCaps[i] * usableH - 5f;
                capY = Math.Clamp(capY, pad, h - pad - 3f);
                using var capPath = WonderTheme.RoundRect(new RectangleF(x, capY, barW, 3f), 1.5f);
                using var capBr = new SolidBrush(peakBase);
                g.FillPath(capBr, capPath);
            }
        }
    }

    private void RenderSegmentedLed(Graphics g, int w, int h, int n, int alpha, float glowPower)
    {
        const float pad = 12f;
        float usableW = MathF.Max(20f, w - pad * 2f);
        float usableH = MathF.Max(20f, h - pad * 2f);
        float gap = Math.Clamp(_cfg.BarGap, 1, 12);
        float barW = MathF.Max(3f, (usableW - gap * (n - 1)) / n);
        const float segH = 5f;
        const float segGap = 3f;
        int maxSegs = Math.Max(4, (int)(usableH / (segH + segGap)));
        float rad = MathF.Min(_cfg.BarRadius, 2.5f);
        Color peakCol = WonderTheme.FromHex(_cfg.PeakColor, alpha);

        for (int i = 0; i < n; i++)
        {
            float val = _displayBands[i];
            float x = pad + i * (barW + gap);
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
                    float maxSp = 2f + react * 3.2f;
                    for (int l = 4; l >= 1; l--)
                    {
                        float frac = l / 4f;
                        float sp = maxSp * frac;
                        float falloff = 1f - frac * 0.80f;
                        int ga = Math.Clamp((int)(alpha * 0.10f * react * falloff * falloff), 1, 52);
                        using var gp = WonderTheme.RoundRect(new RectangleF(x - sp, y - sp, barW + sp * 2f, segH + sp * 2f), rad + sp);
                        using var gbr = new SolidBrush(Color.FromArgb(ga, col));
                        g.FillPath(gbr, gp);
                    }
                }
                using var p = WonderTheme.RoundRect(new RectangleF(x, y, barW, segH), rad);
                using var br = new SolidBrush(col);
                g.FillPath(br, p);
            }

            if (_cfg.ShowPeakCaps && _peakCaps[i] > 0.04f)
            {
                int ps = Math.Clamp((int)MathF.Round(_peakCaps[i] * (maxSegs - 1)), 0, maxSegs - 1);
                float py = _cfg.FlipVertical
                    ? pad + ps * (segH + segGap)
                    : h - pad - (ps + 1) * segH - ps * segGap;
                using var pp = WonderTheme.RoundRect(new RectangleF(x, py, barW, segH), rad);
                using var pbr = new SolidBrush(peakCol);
                g.FillPath(pbr, pp);
            }
        }
    }

    private void RenderSmoothWave(Graphics g, int w, int h, int n, int alpha, float glowPower)
    {
        const float pad = 16f;
        float usableW = MathF.Max(20f, w - pad * 2f);
        float usableH = MathF.Max(20f, h - pad * 2f);
        float baseY = _cfg.FlipVertical ? pad : h - pad;

        var pts = new PointF[n];
        for (int i = 0; i < n; i++)
        {
            float x = pad + (i / (float)Math.Max(1, n - 1)) * usableW;
            // Gentle sine taper on the outermost 2 points so edges dissolve smoothly into the baseline
            float edgeTaper = Math.Min(1f, Math.Min(i, n - 1 - i) / 2.5f);
            float amp = _displayBands[i] * edgeTaper * usableH;
            float y = _cfg.FlipVertical ? pad + amp : h - pad - amp;
            pts[i] = new PointF(x, y);
        }

        Color c1 = WonderTheme.FromHex(_cfg.ColorPrimary, alpha);
        Color c2 = _cfg.ColorMode == "Solid" ? c1 : WonderTheme.FromHex(_cfg.ColorAccent, alpha);

        using var area = new GraphicsPath();
        area.AddLine(pts[0].X, baseY, pts[0].X, pts[0].Y);
        area.AddCurve(pts, 0.45f);
        area.AddLine(pts[^1].X, pts[^1].Y, pts[^1].X, baseY);
        area.CloseFigure();

        float reactivity = Math.Clamp(_audioEnergy * glowPower, 0f, 1.5f);
        int fillTopAlpha = Math.Clamp((int)(alpha * (0.28f + reactivity * 0.24f)), 10, 195);
        using var fillGrad = new LinearGradientBrush(
            new RectangleF(0, pad, w, usableH),
            Color.FromArgb(fillTopAlpha, c1),
            Color.FromArgb(0, c2),
            _cfg.FlipVertical ? 270f : 90f);
        g.FillPath(fillGrad, area);

        using var lineGrad = new LinearGradientBrush(new RectangleF(pad, 0, usableW, h), c1, c2, 0f);
        if (glowPower > 0.02f && _audioEnergy > 0.01f)
        {
            // 6-layer feathered neon bloom along the wave curve -> completely seamless fade!
            float maxW = 5f + reactivity * 13f;
            const int layers = 6;
            for (int l = layers; l >= 1; l--)
            {
                float frac = l / (float)layers;
                float lw = 2.4f + maxW * frac;
                float falloff = 1f - frac * 0.84f;
                int ga = Math.Clamp((int)(alpha * 0.12f * reactivity * falloff * falloff), 1, 56);
                using var gPen = new Pen(Color.FromArgb(ga, c1), lw) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawCurve(gPen, pts, 0.45f);
            }
        }
        using var pen = new Pen(lineGrad, 2.4f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawCurve(pen, pts, 0.45f);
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
        string keepAudioMode = _cfg.AudioFilterMode;
        var keepAudioWhite = new List<string>(_cfg.AudioWhitelist);
        var keepAudioBlack = new List<string>(_cfg.AudioBlacklist);
        WonderEqualizerConfig? next = null;
        bool isBuiltIn = false;

        string p = Path.Combine(_presetsDir, name + ".wwe");
        if (File.Exists(p))
        {
            try { next = JsonSerializer.Deserialize<WonderEqualizerConfig>(File.ReadAllText(p)); } catch { }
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
        next.AudioFilterMode = keepAudioMode;
        next.AudioWhitelist = keepAudioWhite;
        next.AudioBlacklist = keepAudioBlack;
        _cfg = next;
        SyncAudioFilter();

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

            // Header Info Card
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

            // Card 1: Presets
            var cPresets = new WonderCard("Visualizer Presets", cw, 144);
            int pDdW = innerW - 234; var ddPreset = new WonderDropdown(GetAllPresetNames(), _cfg.PresetName, pDdW, 34) { Location = new Point(18, 50) };
            ddPreset.SelectionChanged += name => { LoadPresetByName(name); RebuildCards(preserveScroll: true); };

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
                using var dlg = new EqNameDialog("Save Preset As", _cfg.PresetName);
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
                using var dlg = new EqNameDialog("Rename Preset", oldName);
                if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
                {
                    string newName = SanitizeName(dlg.EnteredName);
                    if (!string.IsNullOrWhiteSpace(newName) && !newName.Equals(oldName, StringComparison.OrdinalIgnoreCase))
                    {
                        SaveCurrentPresetAs(newName);
                        DeletePreset(oldName);
                        ddPreset.SetItems(GetAllPresetNames(), newName);
                    }
                }
            };

            var btnDelete = new WonderButton("Delete", pBtnW, 34, danger: true) { Location = new Point(18 + (pBtnW + 10), 94) };
            btnDelete.Click += (_, _) =>
            {
                string toDelete = _cfg.PresetName;
                DeletePreset(toDelete);
                string nextName = GetAllPresetNames().FirstOrDefault(x => !x.Equals(toDelete, StringComparison.OrdinalIgnoreCase)) ?? "Neon Green";
                LoadPresetByName(nextName);
                RebuildCards(preserveScroll: true);
            };

            var btnImport = new WonderButton("Import", pBtnW, 34) { Location = new Point(18 + (pBtnW + 10) * 2, 94) };
            btnImport.Click += (_, _) =>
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
                            File.WriteAllText(Path.Combine(_presetsDir, name + ".wwe"),
                                JsonSerializer.Serialize(imp, new JsonSerializerOptions { WriteIndented = true }));
                            LoadPresetByName(name);
                            RebuildCards(preserveScroll: true);
                        }
                    }
                    catch { }
                }
            };

            var btnExport = new WonderButton("Export", innerW - (pBtnW + 10) * 3, 34) { Location = new Point(18 + (pBtnW + 10) * 3, 94) };
            btnExport.Click += (_, _) =>
            {
                using var dlg = new SaveFileDialog { Title = "Export Spectrum Preset", Filter = "Spectrum Preset (*.wwe)|*.wwe", FileName = $"{_cfg.PresetName}.wwe" };
                if (dlg.ShowDialog() == DialogResult.OK)
                    File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true }));
            };

            cPresets.Controls.AddRange([ddPreset, btnSave, btnSaveAs, btnRename, btnDelete, btnImport, btnExport]);
            cards.Add(cPresets);

            // Card 2: Style & Colors (context-aware: only show relevant color chips!)
            bool isBarStyle = _cfg.Style is "Classic Bars" or "Mirrored Bars" or "Segmented LED";
            bool supportsPeakCaps = _cfg.Style is "Classic Bars" or "Segmented LED";
            bool supportsFlip = _cfg.Style is "Classic Bars" or "Smooth Wave" or "Segmented LED";

            var styleCtrls = new List<Control>();
            var pStyle = new WonderPillSelector(["Classic Bars", "Mirrored Bars", "Smooth Wave", "Segmented LED", "Pulse Ring"], _cfg.Style, cw - 36, 34)
            {
                Location = new Point(18, 50)
            };
            pStyle.SelectionChanged += v => { _cfg.Style = v; ApplyLive(save: true); RebuildCards(preserveScroll: true); };

            int cModeW = innerW - 268; var pColor = new WonderPillSelector(["Gradient", "Solid", "Spectrum"], _cfg.ColorMode, cModeW, 32) { Location = new Point(18, 96) };
            pColor.SelectionChanged += v => { _cfg.ColorMode = v; ApplyLive(save: true); RebuildCards(preserveScroll: true); };

            var pFps = new WonderPillSelector(["30 FPS", "60 FPS"], _cfg.TargetFps >= 50 ? "60 FPS" : "30 FPS", 156, 32) { Location = new Point(18 + cModeW + 14, 96) };
            pFps.SelectionChanged += v => { _cfg.TargetFps = v.StartsWith("60") ? 60 : 30; ApplyLive(save: true); };

            var btnReset = new WonderButton("Reset", 86, 32, danger: true) { Location = new Point(cw - 104, 96) };
            btnReset.Click += (_, _) => { ResetDefaults(); RebuildCards(preserveScroll: true); };
            styleCtrls.AddRange([pStyle, pColor, pFps, btnReset]);

            var colorChips = new List<Control>();
            if (_cfg.ColorMode != "Spectrum")
            {
                var col1 = new WonderColorChip("Primary", _cfg.ColorPrimary, colW);
                col1.ColorPicked += h => { _cfg.ColorPrimary = h; ApplyLive(save: true); };
                colorChips.Add(col1);
            }
            if (_cfg.ColorMode == "Gradient")
            {
                var col2 = new WonderColorChip("Accent", _cfg.ColorAccent, colW);
                col2.ColorPicked += h => { _cfg.ColorAccent = h; ApplyLive(save: true); };
                colorChips.Add(col2);
            }
            if (supportsPeakCaps && _cfg.ShowPeakCaps)
            {
                var colPeak = new WonderColorChip("Peak", _cfg.PeakColor, colW);
                colPeak.ColorPicked += h => { _cfg.PeakColor = h; ApplyLive(save: true); };
                colorChips.Add(colPeak);
            }

            int styleH = 144;
            if (colorChips.Count > 0)
            {
                for (int i = 0; i < colorChips.Count; i++)
                {
                    colorChips[i].Location = new Point(18 + i * colStep, 142);
                    styleCtrls.Add(colorChips[i]);
                }
                styleH = 192;
            }
            var cStyle = new WonderCard("Style & Colors", cw, styleH);
            cStyle.Controls.AddRange([.. styleCtrls]);
            cards.Add(cStyle);

            // Card 3: Audio Response & Shape (ONLY shows controls that apply to the selected style!)
            var audioSliders = new List<Control>();
            string countLbl = _cfg.Style == "Smooth Wave" ? "Points" : (_cfg.Style == "Pulse Ring" ? "Spokes" : "Bars");
            var sBars = new WonderSlider(countLbl, 12, 96, _cfg.BarCount, "", 0, colW);
            sBars.ValueChanged += v => { _cfg.BarCount = (int)v; ApplyLive(save: false); };
            sBars.ValueCommitted += _ => SaveConfig();
            audioSliders.Add(sBars);

            if (isBarStyle)
            {
                var sGap = new WonderSlider("Bar Gap", 1, 12, _cfg.BarGap, " px", 0, colW);
                sGap.ValueChanged += v => { _cfg.BarGap = (int)v; ApplyLive(save: false); };
                sGap.ValueCommitted += _ => SaveConfig();
                audioSliders.Add(sGap);

                var sRad = new WonderSlider("Roundness", 0, 12, _cfg.BarRadius, " px", 0, colW);
                sRad.ValueChanged += v => { _cfg.BarRadius = (int)v; ApplyLive(save: false); };
                sRad.ValueCommitted += _ => SaveConfig();
                audioSliders.Add(sRad);
            }

            var sSens = new WonderSlider("Sensitivity", 0.4f, 3.0f, _cfg.Sensitivity, "x", 2, colW);
            sSens.ValueChanged += v => _cfg.Sensitivity = v;
            sSens.ValueCommitted += _ => SaveConfig();
            audioSliders.Add(sSens);

            var sSmooth = new WonderSlider("Smoothness", 0.15f, 0.90f, _cfg.Smoothness, "", 2, colW);
            sSmooth.ValueChanged += v => _cfg.Smoothness = v;
            sSmooth.ValueCommitted += _ => SaveConfig();
            audioSliders.Add(sSmooth);

            var sOp = new WonderSlider("Opacity", 40, 255, _cfg.Opacity, "", 0, colW);
            sOp.ValueChanged += v => { _cfg.Opacity = (int)v; ApplyLive(save: false); };
            sOp.ValueCommitted += _ => SaveConfig();
            audioSliders.Add(sOp);

            if (_cfg.SoftGlow)
            {
                var sGlow = new WonderSlider("Reactive Glow", 0.0f, 2.2f, _cfg.GlowIntensity, "x", 2, colW);
                sGlow.ValueChanged += v => _cfg.GlowIntensity = v;
                sGlow.ValueCommitted += _ => SaveConfig();
                audioSliders.Add(sGlow);
            }

            var audioCtrls = new List<Control>();
            int ay = 50;
            for (int i = 0; i < audioSliders.Count; i++)
            {
                audioSliders[i].Location = new Point(18 + (i % 3) * colStep, ay + (i / 3) * 54);
                audioCtrls.Add(audioSliders[i]);
            }
            ay += ((audioSliders.Count + 2) / 3) * 54 + 10;

            var audioToggles = new List<Control>();
            var tGlow = new WonderToggle("Sound-Reactive Glow", _cfg.SoftGlow, colW);
            tGlow.Toggled += v => { _cfg.SoftGlow = v; ApplyLive(save: true); RebuildCards(preserveScroll: true); };
            audioToggles.Add(tGlow);

            var tCenter = new WonderToggle("Center Bass", _cfg.CenterBass, colW);
            tCenter.Toggled += v => { _cfg.CenterBass = v; ApplyLive(save: true); };
            audioToggles.Add(tCenter);

            var tHide = new WonderToggle("Hide When Silent", _cfg.HideWhenSilent, colW);
            tHide.Toggled += v => { _cfg.HideWhenSilent = v; ApplyLive(save: true); };
            audioToggles.Add(tHide);

            if (supportsPeakCaps)
            {
                var tPeaks = new WonderToggle("Peak Caps", _cfg.ShowPeakCaps, colW);
                tPeaks.Toggled += v => { _cfg.ShowPeakCaps = v; ApplyLive(save: true); RebuildCards(preserveScroll: true); };
                audioToggles.Add(tPeaks);
            }

            if (supportsFlip)
            {
                var tFlip = new WonderToggle("Flip Upside Down", _cfg.FlipVertical, colW);
                tFlip.Toggled += v => { _cfg.FlipVertical = v; ApplyLive(save: true); };
                audioToggles.Add(tFlip);
            }

            for (int i = 0; i < audioToggles.Count; i++)
            {
                audioToggles[i].Location = new Point(18 + (i % 3) * colStep, ay + (i / 3) * 38);
                audioCtrls.Add(audioToggles[i]);
            }
            ay += ((audioToggles.Count + 2) / 3) * 38 + 14;

            var cAudio = new WonderCard("Bars & Audio Response", cw, ay);
            cAudio.Controls.AddRange([.. audioCtrls]);
            cards.Add(cAudio);

            // Card 4: Position & Size
            var cPos = new WonderCard("Position, Size & Layer", cw, 212);

            int xyW = (innerW - 210) / 2; _posXInput = new WonderPixelInput("X", -3840, 7680, _cfg.PosX, 10, xyW) { Location = new Point(18, 50) };
            _posXInput.ValueChanged += v => { _cfg.PosX = v; _cfg.HasSavedPosition = true; ApplyLive(save: true, keepAnchor: false); };

            _posYInput = new WonderPixelInput("Y", -2160, 4320, _cfg.PosY, 10, xyW) { Location = new Point(18 + xyW + 10, 50) };
            _posYInput.ValueChanged += v => { _cfg.PosY = v; _cfg.HasSavedPosition = true; ApplyLive(save: true, keepAnchor: false); };

            var btnCX = new WonderButton("Center X", 92, 34, primary: true) { Location = new Point(18 + xyW * 2 + 20, 50) };
            btnCX.Click += (_, _) => CenterX(save: true);

            var btnCY = new WonderButton("Center Y", innerW - (xyW * 2 + 118), 34, primary: true) { Location = new Point(18 + xyW * 2 + 118, 50) };
            btnCY.Click += (_, _) => CenterY(save: true);

            var sW = new WonderSlider("Width", 200, 1920, _cfg.Width, " px", 0, colW) { Location = new Point(18, 96) };
            sW.ValueChanged += v => { _cfg.Width = (int)v; ApplyLive(save: false); };
            sW.ValueCommitted += _ => SaveConfig();

            var sH = new WonderSlider("Height", 60, 420, _cfg.Height, " px", 0, colW) { Location = new Point(18 + colStep, 96) };
            sH.ValueChanged += v => { _cfg.Height = (int)v; ApplyLive(save: false); };
            sH.ValueCommitted += _ => SaveConfig();

            var tLock = new WonderToggle("Lock Position", _cfg.LockPosition, colW) { Location = new Point(18 + colStep * 2, 108) };
            tLock.Toggled += v => { _cfg.LockPosition = v; ApplyLive(save: true); };

            var pLayer = new WonderPillSelector(["Desktop Wallpaper", "Normal Window", "Always on Top"], _cfg.LayerMode, cw - 36, 32) { Location = new Point(18, 160) };
            pLayer.SelectionChanged += v => { _cfg.LayerMode = v; ApplyLive(save: true); };

            cPos.Controls.AddRange([_posXInput, _posYInput, btnCX, btnCY, sW, sH, tLock, pLayer]);
            cards.Add(cPos);

            // Card 5: Audio Source Filter (context-aware: only shows active mode's list!)
            int filterH = _cfg.AudioFilterMode == "All Apps" ? 96 : 160;
            var cAudioFilter = new WonderCard("Audio Source Filter", cw, filterH);

            var lblAudioSource = new Label
            {
                Text = $"●  {_capture?.ActiveSourceSummary ?? "All Apps"}",
                Location = new Point(366, 55),
                Size = new Size(cw - 384, 22),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = WonderTheme.Brand400,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            };
            cAudioFilter.Controls.Add(lblAudioSource);

            var pAudioMode = new WonderPillSelector(["All Apps", "Whitelist", "Blacklist"], _cfg.AudioFilterMode, 340, 32)
            {
                Location = new Point(18, 50)
            };
            pAudioMode.SelectionChanged += v =>
            {
                _cfg.AudioFilterMode = v;
                SyncAudioFilter();
                SaveConfig();
                RebuildCards(preserveScroll: true);
            };
            cAudioFilter.Controls.Add(pAudioMode);

            if (_cfg.AudioFilterMode == "Whitelist")
            {
                cAudioFilter.Controls.Add(new Label
                {
                    Text = "Sound Whitelist (react ONLY to these apps):",
                    Location = new Point(18, 92),
                    AutoSize = true,
                    ForeColor = WonderTheme.TextMuted,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });
                string[] aWhiteItems = _cfg.AudioWhitelist.Count > 0 ? [.. _cfg.AudioWhitelist] : ["(None)"];
                var ddAWhite = new WonderDropdown(aWhiteItems, aWhiteItems[0], innerW - 224, 32) { Location = new Point(18, 114) };
                var btnAddAWhite = new WonderButton("+ Add", 104, 32, primary: true) { Location = new Point(cw - 232, 114) };
                btnAddAWhite.Click += (_, _) =>
                {
                    using var dlg = new AppRulePickerDialog("Add Sound Source to Whitelist", audioAppsFirst: true);
                    if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedProcess))
                    {
                        string proc = NormalizeProcName(dlg.SelectedProcess);
                        if (!string.IsNullOrEmpty(proc))
                        {
                            if (!_cfg.AudioWhitelist.Any(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase)))
                                _cfg.AudioWhitelist.Add(proc);
                            SyncAudioFilter();
                            SaveConfig();
                            ddAWhite.SetItems([.. _cfg.AudioWhitelist], proc);
                            lblAudioSource.Text = $"●  {_capture?.ActiveSourceSummary ?? _cfg.AudioFilterMode}";
                        }
                    }
                };
                var btnRemAWhite = new WonderButton("Remove", 100, 32, danger: true) { Location = new Point(cw - 118, 114) };
                btnRemAWhite.Click += (_, _) =>
                {
                    if (_cfg.AudioWhitelist.RemoveAll(x => x.Equals(ddAWhite.SelectedItem, StringComparison.OrdinalIgnoreCase)) > 0)
                    {
                        SyncAudioFilter();
                        SaveConfig();
                        string[] next = _cfg.AudioWhitelist.Count > 0 ? [.. _cfg.AudioWhitelist] : ["(None)"];
                        ddAWhite.SetItems(next, next[0]);
                        lblAudioSource.Text = $"●  {_capture?.ActiveSourceSummary ?? _cfg.AudioFilterMode}";
                    }
                };
                cAudioFilter.Controls.AddRange([ddAWhite, btnAddAWhite, btnRemAWhite]);
            }
            else if (_cfg.AudioFilterMode == "Blacklist")
            {
                cAudioFilter.Controls.Add(new Label
                {
                    Text = "Sound Blacklist (ignore audio from these apps):",
                    Location = new Point(18, 92),
                    AutoSize = true,
                    ForeColor = WonderTheme.TextMuted,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });
                string[] aBlackItems = _cfg.AudioBlacklist.Count > 0 ? [.. _cfg.AudioBlacklist] : ["(None)"];
                var ddABlack = new WonderDropdown(aBlackItems, aBlackItems[0], innerW - 224, 32) { Location = new Point(18, 114) };
                var btnAddABlack = new WonderButton("+ Add", 104, 32, primary: true) { Location = new Point(cw - 232, 114) };
                btnAddABlack.Click += (_, _) =>
                {
                    using var dlg = new AppRulePickerDialog("Add Sound Source to Blacklist", audioAppsFirst: true);
                    if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedProcess))
                    {
                        string proc = NormalizeProcName(dlg.SelectedProcess);
                        if (!string.IsNullOrEmpty(proc))
                        {
                            if (!_cfg.AudioBlacklist.Any(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase)))
                                _cfg.AudioBlacklist.Add(proc);
                            SyncAudioFilter();
                            SaveConfig();
                            ddABlack.SetItems([.. _cfg.AudioBlacklist], proc);
                            lblAudioSource.Text = $"●  {_capture?.ActiveSourceSummary ?? _cfg.AudioFilterMode}";
                        }
                    }
                };
                var btnRemABlack = new WonderButton("Remove", 100, 32, danger: true) { Location = new Point(cw - 118, 114) };
                btnRemABlack.Click += (_, _) =>
                {
                    if (_cfg.AudioBlacklist.RemoveAll(x => x.Equals(ddABlack.SelectedItem, StringComparison.OrdinalIgnoreCase)) > 0)
                    {
                        SyncAudioFilter();
                        SaveConfig();
                        string[] next = _cfg.AudioBlacklist.Count > 0 ? [.. _cfg.AudioBlacklist] : ["(None)"];
                        ddABlack.SetItems(next, next[0]);
                        lblAudioSource.Text = $"●  {_capture?.ActiveSourceSummary ?? _cfg.AudioFilterMode}";
                    }
                };
                cAudioFilter.Controls.AddRange([ddABlack, btnAddABlack, btnRemABlack]);
            }
            cards.Add(cAudioFilter);

            scroll.SetContent(cards, gap: 12, preserveScroll: preserveScroll);
        }

        RebuildCards(preserveScroll: false);
        return scroll;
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

    public void Dispose() => Stop();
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
