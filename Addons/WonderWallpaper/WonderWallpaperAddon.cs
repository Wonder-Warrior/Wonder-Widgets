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
        int cw = Math.Max(420, contentWidth);
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Width = cw,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 0, 0, 12)
        };

        // Ensure current VideoPath is in SavedVideos
        if (!string.IsNullOrWhiteSpace(_cfg.VideoPath) && File.Exists(_cfg.VideoPath) &&
            !_cfg.SavedVideos.Any(p => string.Equals(p, _cfg.VideoPath, StringComparison.OrdinalIgnoreCase)))
        {
            _cfg.SavedVideos.Add(_cfg.VideoPath);
        }

        var videoCard = new WonderCard("Video Wallpaper", cw, 166);
        var ddHost = new Panel
        {
            Location = new Point(16, 44),
            Size = new Size(cw - 32, 36),
            BackColor = Color.Transparent
        };
        videoCard.Controls.Add(ddHost);

        void RebuildVideoDropdown()
        {
            foreach (Control old in ddHost.Controls) old.Dispose();
            ddHost.Controls.Clear();
            var validPaths = _cfg.SavedVideos.Where(File.Exists).ToList();
            string[] labels = validPaths.Count > 0
                ? validPaths.Select(p => Path.GetFileName(p)).ToArray()
                : ["(No videos added yet)"];

            string selectedLabel = validPaths.FirstOrDefault(p => string.Equals(p, _cfg.VideoPath, StringComparison.OrdinalIgnoreCase)) is string matched
                ? Path.GetFileName(matched)
                : labels[0];

            var dd = new WonderDropdown(labels, selectedLabel, cw - 32) { Location = new Point(0, 0) };
            dd.SelectionChanged += label =>
            {
                var found = validPaths.FirstOrDefault(p => string.Equals(Path.GetFileName(p), label, StringComparison.OrdinalIgnoreCase));
                if (found != null)
                {
                    _cfg.VideoPath = found;
                    SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen);
                }
            };
            ddHost.Controls.Add(dd);
        }

        RebuildVideoDropdown();

        int btnW = (cw - 44) / 2;
        var btnAdd = new WonderButton("Add Video...", btnW, 34, primary: true) { Location = new Point(16, 90) };
        btnAdd.Click += (_, _) =>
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
                RebuildVideoDropdown();
            }
        };
        videoCard.Controls.Add(btnAdd);

        var btnRemove = new WonderButton("Remove Selected", btnW, 34, danger: true) { Location = new Point(28 + btnW, 90) };
        btnRemove.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_cfg.VideoPath)) return;
            _cfg.SavedVideos.RemoveAll(p => string.Equals(p, _cfg.VideoPath, StringComparison.OrdinalIgnoreCase));
            _cfg.VideoPath = _cfg.SavedVideos.FirstOrDefault(File.Exists) ?? "";
            SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen);
            RebuildVideoDropdown();
        };
        videoCard.Controls.Add(btnRemove);

        var lblStatus = new Label
        {
            Text = $"Status: {_statusText}",
            Location = new Point(16, 134),
            Size = new Size(cw - 32, 20),
            ForeColor = WonderTheme.TextMuted,
            Font = WonderTheme.FontSmall,
            BackColor = Color.Transparent
        };
        videoCard.Controls.Add(lblStatus);

        _statusUiCallback = text =>
        {
            if (lblStatus.IsDisposed || !lblStatus.IsHandleCreated) return;
            try
            {
                lblStatus.BeginInvoke(() =>
                {
                    if (!lblStatus.IsDisposed)
                        lblStatus.Text = $"Status: {text}";
                });
            }
            catch { }
        };

        panel.Controls.Add(videoCard);

        var adjCard = new WonderCard("Appearance & Playback", cw, 512);
        int py = 44;

        int halfW = (cw - 44) / 2;
        adjCard.Controls.Add(new Label
        {
            Text = "Resolution",
            Location = new Point(16, py),
            Size = new Size(halfW, 18),
            ForeColor = WonderTheme.TextMuted,
            Font = WonderTheme.FontSmall,
            BackColor = Color.Transparent
        });
        adjCard.Controls.Add(new Label
        {
            Text = "Framerate",
            Location = new Point(28 + halfW, py),
            Size = new Size(halfW, 18),
            ForeColor = WonderTheme.TextMuted,
            Font = WonderTheme.FontSmall,
            BackColor = Color.Transparent
        });
        py += 20;

        var ddRes = new WonderDropdown(["Native", "1080p", "720p", "540p"], _cfg.Resolution, halfW)
        { Location = new Point(16, py) };
        ddRes.SelectionChanged += v => { _cfg.Resolution = v; SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen); };
        adjCard.Controls.Add(ddRes);

        var ddFps = new WonderDropdown(["Native", "60 FPS", "30 FPS", "24 FPS", "15 FPS"], _cfg.FrameRate, halfW)
        { Location = new Point(28 + halfW, py) };
        ddFps.SelectionChanged += v => { _cfg.FrameRate = v; SaveAndApply(); };
        adjCard.Controls.Add(ddFps);
        py += 48;

        var slSpeed = new WonderSlider("Playback Speed", 0.2f, 2.5f, _cfg.Speed, "x", 1, cw - 32)
        { Location = new Point(16, py) };
        slSpeed.ValueChanged += v => { _cfg.Speed = v; _form?.UpdatePlaybackOnly(_cfg); };
        slSpeed.ValueCommitted += v => { _cfg.Speed = v; SaveConfig(); _form?.UpdatePlaybackOnly(_cfg); };
        adjCard.Controls.Add(slSpeed);
        py += 46;

        var slBright = new WonderSlider("Brightness", 20f, 150f, _cfg.Brightness, "%", 0, cw - 32)
        { Location = new Point(16, py) };
        slBright.ValueChanged += v => _cfg.Brightness = (int)v;
        slBright.ValueCommitted += v => { _cfg.Brightness = (int)v; SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen); };
        adjCard.Controls.Add(slBright);
        py += 46;

        var slContrast = new WonderSlider("Contrast", 50f, 200f, _cfg.Contrast, "%", 0, cw - 32)
        { Location = new Point(16, py) };
        slContrast.ValueChanged += v => _cfg.Contrast = (int)v;
        slContrast.ValueCommitted += v => { _cfg.Contrast = (int)v; SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen); };
        adjCard.Controls.Add(slContrast);
        py += 46;

        var slSat = new WonderSlider("Saturation", 0f, 200f, _cfg.Saturation, "%", 0, cw - 32)
        { Location = new Point(16, py) };
        slSat.ValueChanged += v => _cfg.Saturation = (int)v;
        slSat.ValueCommitted += v => { _cfg.Saturation = (int)v; SaveAndApply(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen); };
        adjCard.Controls.Add(slSat);
        py += 50;

        var togMute = new WonderToggle("Mute video audio", _cfg.VideoMuted, cw - 32)
        { Location = new Point(16, py) };
        togMute.Toggled += v => { _cfg.VideoMuted = v; SaveAndApply(); };
        adjCard.Controls.Add(togMute);
        py += 34;

        var togPause = new WonderToggle("Pause when covered by maximized/fullscreen app", _cfg.PauseWhenCovered, cw - 32)
        { Location = new Point(16, py) };
        togPause.Toggled += v => { _cfg.PauseWhenCovered = v; SaveAndApply(); };
        adjCard.Controls.Add(togPause);
        py += 34;

        var togSpan = new WonderToggle("Span across all monitors", _cfg.SpanAllMonitors, cw - 32)
        { Location = new Point(16, py) };
        togSpan.Toggled += v => { _cfg.SpanAllMonitors = v; SaveAndApply(); };
        adjCard.Controls.Add(togSpan);
        py += 34;

        var togSyncWin = new WonderToggle("Use first frame as home screen wallpaper", _cfg.SyncWindowsWallpaper, cw - 32)
        { Location = new Point(16, py) };
        togSyncWin.Toggled += v => { _cfg.SyncWindowsWallpaper = v; SaveAndApply(forceSyncHome: v, forceSyncLock: false); };
        adjCard.Controls.Add(togSyncWin);
        py += 34;

        var togSyncLock = new WonderToggle("Use first frame as lock screen wallpaper", _cfg.SyncLockScreen, cw - 32)
        { Location = new Point(16, py) };
        togSyncLock.Toggled += v => { _cfg.SyncLockScreen = v; SaveAndApply(forceSyncHome: false, forceSyncLock: v); };
        adjCard.Controls.Add(togSyncLock);

        panel.Controls.Add(adjCard);
        panel.Disposed += (_, _) => _statusUiCallback = null;
        return panel;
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
