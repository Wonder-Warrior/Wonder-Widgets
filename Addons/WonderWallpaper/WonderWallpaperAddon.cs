using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderWallpaperAddon;

public sealed class WonderWallpaperConfig
{
    public string VideoPath { get; set; } = "";
    public List<string> SavedVideos { get; set; } = [];
    public string Resolution { get; set; } = "Native";
    public string FrameRate { get; set; } = "60 FPS";
    public float Speed { get; set; } = 1.0f;
    public int Brightness { get; set; } = 100;
    public int Contrast { get; set; } = 100;
    public int Saturation { get; set; } = 100;
    public bool VideoMuted { get; set; } = true;
    public bool SpanAllMonitors { get; set; } = false;
    public bool PauseWhenCovered { get; set; } = true;
    public bool PauseInGameMode { get; set; } = true;
    public bool SyncWindowsWallpaper { get; set; } = false;
    public bool SyncLockScreen { get; set; } = false;
}

public sealed class WonderWallpaperAddon : IWidgetAddon
{
    public string Id => "wonder-wallpaper";
    public string Name => "Live Wallpaper";
    public string Description => "Lightweight hardware-accelerated video desktop wallpaper that automatically pauses when covered by fullscreen apps.";
    public string Version => "1.2";
    public string IconGlyph => "✦";
    public bool EnabledByDefault => false;
    public bool IsRunning => _form != null && !_form.IsDisposed;
    public bool PauseInGameMode => _cfg.PauseInGameMode;

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private WonderWallpaperConfig _cfg = new();
    private WallpaperForm? _form;
    private string _statusText = "Stopped";
    private Action<string>? _statusUiCallback;

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_wallpaper.json");
        LoadConfig();
    }

    public void Start()
    {
        if (IsRunning) return;
        _statusText = "Starting...";
        _form = new WallpaperForm(_cfg, UpdateStatus);
        _form.Show();
    }

    public void Stop()
    {
        if (_form != null)
        {
            var f = _form;
            _form = null;
            try { f.Close(); } catch { }
            try { f.Dispose(); } catch { }
            Win32.TrimWorkingSet(compact: true);
        }
        UpdateStatus("Stopped");
    }

    public void AutoCenter() { }

    public void ResetDefaults()
    {
        string keepVideo = _cfg.VideoPath;
        var keepList = _cfg.SavedVideos;
        _cfg = new WonderWallpaperConfig
        {
            VideoPath = keepVideo,
            SavedVideos = keepList
        };
        SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen);
    }

    public void Dispose() => Stop();

    private void UpdateStatus(string text)
    {
        _statusText = text;
        try { _statusUiCallback?.Invoke(text); } catch { }
    }

    public Control CreateSettingsView(int contentWidth)
    {
        return WidgetSettingsRenderer.Render(BuildSettingsSchema, contentWidth);
    }

    private WidgetSettingsSchema BuildSettingsSchema()
    {
        if (!string.IsNullOrWhiteSpace(_cfg.VideoPath) && File.Exists(_cfg.VideoPath) &&
            !_cfg.SavedVideos.Any(p => string.Equals(p, _cfg.VideoPath, StringComparison.OrdinalIgnoreCase)))
        {
            _cfg.SavedVideos.Add(_cfg.VideoPath);
        }

        var validPaths = _cfg.SavedVideos.Where(File.Exists).ToList();
        string[] labels = validPaths.Count > 0
            ? validPaths.Select(p => Path.GetFileName(p)).ToArray()
            : ["(No videos added yet)"];
        string selectedLabel = validPaths.FirstOrDefault(p => string.Equals(p, _cfg.VideoPath, StringComparison.OrdinalIgnoreCase)) is string matched
            ? Path.GetFileName(matched)
            : labels[0];

        string syncMode = (_cfg.SyncWindowsWallpaper, _cfg.SyncLockScreen) switch
        {
            (true, true)   => "Both",
            (true, false)  => "Home",
            (false, true)  => "Lock",
            _              => "Off"
        };

        return new WidgetSettingsSchema
        {
            Title = Name,
            Version = Version,
            Description = Description,
            InitialStatusText = $"STATUS: {_statusText.ToUpperInvariant()}",
            BindStatusUpdater = cb => _statusUiCallback = cb == null ? null : text => cb($"STATUS: {text.ToUpperInvariant()}"),
            OnResetDefaults = ResetDefaults,

            Appearance =
            [
                new SegmentedItem("Resolution", ["Native", "1080p", "720p", "540p"], _cfg.Resolution,
                    v => { _cfg.Resolution = v; SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen); },
                    Span: SettingSpan.Half),
                new DropdownItem("Framerate", ["Native", "60 FPS", "30 FPS", "24 FPS", "15 FPS"], _cfg.FrameRate,
                    v => { _cfg.FrameRate = v; SaveAndApply(); },
                    Span: SettingSpan.Half),
                new SliderItem("Playback Speed", 0.2f, 2.5f, _cfg.Speed, "x", 1,
                    v => { _cfg.Speed = v; _form?.UpdatePlaybackOnly(_cfg); },
                    v => { _cfg.Speed = v; SaveConfig(); _form?.UpdatePlaybackOnly(_cfg); },
                    Span: SettingSpan.Full),
                new SliderItem("Brightness", 20f, 150f, _cfg.Brightness, "%", 0,
                    v => _cfg.Brightness = (int)v,
                    v => { _cfg.Brightness = (int)v; SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen); },
                    Span: SettingSpan.Third),
                new SliderItem("Contrast", 50f, 200f, _cfg.Contrast, "%", 0,
                    v => _cfg.Contrast = (int)v,
                    v => { _cfg.Contrast = (int)v; SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen); },
                    Span: SettingSpan.Third),
                new SliderItem("Saturation", 0f, 200f, _cfg.Saturation, "%", 0,
                    v => _cfg.Saturation = (int)v,
                    v => { _cfg.Saturation = (int)v; SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen); },
                    Span: SettingSpan.Third)
            ],

            Behavior =
            [
                new SegmentedItem("Monitors", ["Primary", "All Monitors"], _cfg.SpanAllMonitors ? "All Monitors" : "Primary",
                    v => { _cfg.SpanAllMonitors = v == "All Monitors"; SaveAndApply(); },
                    Span: SettingSpan.Half),
                new SegmentedItem("Sync First Frame to Windows", ["Off", "Home", "Lock", "Both"], syncMode,
                    v =>
                    {
                        bool prevHome = _cfg.SyncWindowsWallpaper;
                        bool prevLock = _cfg.SyncLockScreen;
                        _cfg.SyncWindowsWallpaper = v is "Home" or "Both";
                        _cfg.SyncLockScreen = v is "Lock" or "Both";
                        SaveAndApply(
                            forceSyncHome: _cfg.SyncWindowsWallpaper && (!prevHome || v is "Home" or "Both"),
                            forceSyncLock: _cfg.SyncLockScreen && (!prevLock || v is "Lock" or "Both"));
                    },
                    Span: SettingSpan.Half),
                new ToggleItem("Mute Video Audio", _cfg.VideoMuted,
                    v => { _cfg.VideoMuted = v; SaveAndApply(); },
                    Span: SettingSpan.Third),
                new ToggleItem("Pause When Covered", _cfg.PauseWhenCovered,
                    v => { _cfg.PauseWhenCovered = v; SaveAndApply(); },
                    Span: SettingSpan.Third),
                new ToggleItem("Pause in Game Mode", _cfg.PauseInGameMode,
                    v => { _cfg.PauseInGameMode = v; SaveConfig(); _host?.NotifyAddonStateChanged(Id); },
                    Span: SettingSpan.Third)
            ],

            DataSource =
            [
                new DropdownItem("Active Video", labels, selectedLabel,
                    label =>
                    {
                        var found = validPaths.FirstOrDefault(p => string.Equals(Path.GetFileName(p), label, StringComparison.OrdinalIgnoreCase));
                        if (found != null)
                        {
                            _cfg.VideoPath = found;
                            SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen);
                        }
                    },
                    Span: SettingSpan.Full),
                new ActionRowItem(null,
                [
                    new SettingAction("Add Video...", () =>
                    {
                        using var dlg = new OpenFileDialog
                        {
                            Title = "Select Video Wallpaper",
                            Filter = "Video Files|*.mp4;*.wmv;*.mov;*.mkv;*.avi;*.webm|All Files|*.*"
                        };
                        if (dlg.ShowDialog() == DialogResult.OK)
                        {
                            if (!_cfg.SavedVideos.Any(p => string.Equals(p, dlg.FileName, StringComparison.OrdinalIgnoreCase)))
                                _cfg.SavedVideos.Add(dlg.FileName);
                            _cfg.VideoPath = dlg.FileName;
                            SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen);
                        }
                    }, Primary: true, RebuildOnClick: true),
                    new SettingAction("Remove Selected", () =>
                    {
                        if (string.IsNullOrWhiteSpace(_cfg.VideoPath)) return;
                        _cfg.SavedVideos.RemoveAll(p => string.Equals(p, _cfg.VideoPath, StringComparison.OrdinalIgnoreCase));
                        _cfg.VideoPath = _cfg.SavedVideos.FirstOrDefault(File.Exists) ?? "";
                        SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen);
                    }, Danger: true, RebuildOnClick: true)
                ])
            ]
        };
    }

    private void SaveAndApply(bool forceSyncHome = false, bool forceSyncLock = false)
    {
        SaveConfig();
        if (_form != null && !_form.IsDisposed)
        {
            _form.UpdateConfig(_cfg, forceSyncHome, forceSyncLock);
        }
        else if ((forceSyncHome || forceSyncLock) && !string.IsNullOrWhiteSpace(_cfg.VideoPath) && File.Exists(_cfg.VideoPath))
        {
            string videoPath = _cfg.VideoPath;
            int brightness = _cfg.Brightness, contrast = _cfg.Contrast, saturation = _cfg.Saturation;
            UpdateStatus("Syncing first frame...");
            _ = Task.Run(() =>
            {
                var res = WindowsWallpaperSync.ApplyFirstFrame(
                    videoPath,
                    setHomeScreen: forceSyncHome,
                    setLockScreen: forceSyncLock,
                    applyColorEdits: true,
                    brightness: brightness,
                    contrast: contrast,
                    saturation: saturation);

                if (res.Error != null)
                    UpdateStatus($"Sync failed ({res.Error})");
                else if (res.HomeApplied && res.LockApplied)
                    UpdateStatus("Synced home & lock screen");
                else if (res.HomeApplied)
                    UpdateStatus("Synced home screen wallpaper");
                else if (res.LockApplied)
                    UpdateStatus("Synced lock screen wallpaper");
            });
        }
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                var loaded = JsonSerializer.Deserialize<WonderWallpaperConfig>(File.ReadAllText(_cfgPath));
                if (loaded != null) _cfg = loaded;
            }
        }
        catch { }
    }

    private void SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cfgPath)!);
            File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
