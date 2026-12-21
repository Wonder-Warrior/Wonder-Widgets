using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

public sealed class WonderToolbarAddon : IWidgetAddon
{
    public string Id => "wonder-toolbar";
    public string Name => "Fancy Toolbar";
    public string Description => "Modular multi-monitor 3-zone status bar with reorderable modules, GPU/Disk/Workspaces/Keyboard telemetry, hover tooltips, live Wi-Fi/BT/Audio Mixer popovers, and centered Power Menu.";
    public string Version => "2.0";
    public string IconGlyph => "▬";
    public bool EnabledByDefault => false;
    public bool IsRunning => _overlays.Any(o => !o.IsDisposed);
    public bool PauseInGameMode => _cfg.PauseInGameMode;

    private static readonly string[] DateFormatOptions =
    [
        "ddd d MMM, hh:mm tt",
        "ddd d MMM, HH:mm",
        "HH:mm • ddd, MMM d",
        "hh:mm:ss tt",
        "ddd, MMM d  h:mm tt",
        "h:mm tt"
    ];

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private WonderToolbarConfig _cfg = ToolbarPresets.All["Wonder Emerald"]();
    private WidgetPresetStore<WonderToolbarConfig>? _presets;
    private ToolbarSystemMonitor? _monitor;
    private readonly List<ToolbarOverlayForm> _overlays = [];
    private bool _taskbarHiddenByUs;
    private bool _starting;

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_toolbar.json");
        _presets = new WidgetPresetStore<WonderToolbarConfig>(
            Path.Combine(host.ConfigDirectory, "ToolbarPresets"),
            ".wwt",
            "Toolbar Preset",
            ToolbarPresets.All,
            c => c.PresetName,
            (c, n) => c.PresetName = n,
            "Wonder Emerald");
        LoadConfig();
    }

    public void Start()
    {
        if (IsRunning || _starting) return;
        _starting = true;
        try
        {
            _monitor = new ToolbarSystemMonitor();
            NativeTrayHost.Start();
            SpawnMonitorBars();
            SetWindowsTaskbarHidden(_cfg.HideWindowsTaskbar);
        }
        finally
        {
            _starting = false;
        }
    }

    private void SpawnMonitorBars()
    {
        CloseOverlaysOnly();
        if (_monitor == null) return;
        var screens = _cfg.ShowOnAllMonitors ? Screen.AllScreens : [Screen.PrimaryScreen!];
        for (int i = 0; i < screens.Length; i++)
        {
            var ov = new ToolbarOverlayForm(
                _cfg, _monitor, screens[i], isPrimaryHost: i == 0,
                onOpenSettings: () => _host?.OpenDashboard(Id),
                onTogglePinTrayApp: TogglePinTrayApp);
            _overlays.Add(ov);
            ov.Show();
        }
    }

    private void TogglePinTrayApp(string procName)
    {
        if (string.IsNullOrWhiteSpace(procName)) return;
        _cfg.PinnedTrayApps ??= [];
        int idx = _cfg.PinnedTrayApps.FindIndex(x => x.Equals(procName, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) _cfg.PinnedTrayApps.RemoveAt(idx);
        else _cfg.PinnedTrayApps.Add(procName);
        SaveAndApply();
    }

    private void CloseOverlaysOnly()
    {
        foreach (var ov in _overlays)
        {
            try { ov.Close(); } catch { }
            try { ov.Dispose(); } catch { }
        }
        _overlays.Clear();
    }

    public void Stop()
    {
        NativeTrayHost.Stop();
        SetWindowsTaskbarHidden(false);
        ToolbarNativeControls.RestoreNightWarmth();
        ToolbarNativeControls.ClearTransientCaches();
        CloseOverlaysOnly();
        if (_monitor != null)
        {
            _monitor.Dispose();
            _monitor = null;
        }
        Win32.TrimWorkingSet(compact: true);
    }

    public void AutoCenter()
    {
        _cfg.Position = "Top";
        SaveAndApply();
    }

    public void ResetDefaults()
    {
        _cfg = ToolbarPresets.All["Wonder Emerald"]();
        SaveAndApply(respawnMonitors: true);
    }

    public void Dispose() => Stop();

    private void SaveAndApply(bool respawnMonitors = false)
    {
        SaveConfig();
        if (!IsRunning) return;
        SetWindowsTaskbarHidden(_cfg.HideWindowsTaskbar);
        if (respawnMonitors || _overlays.Count != (_cfg.ShowOnAllMonitors ? Screen.AllScreens.Length : 1))
            SpawnMonitorBars();
        else
            foreach (var ov in _overlays) ov.UpdateConfig(_cfg);
    }

    public Control CreateSettingsView(int contentWidth)
    {
        return WidgetSettingsRenderer.Render(BuildSettingsSchema, contentWidth);
    }

    private void LoadPresetByName(string name)
    {
        var next = _presets?.Load(name, out _);
        if (next == null) return;
        bool hideTb = _cfg.HideWindowsTaskbar;
        bool pauseGm = _cfg.PauseInGameMode;
        var pinnedTray = _cfg.PinnedTrayApps ?? [];
        _cfg = next;
        _cfg.PresetName = name;
        _cfg.HideWindowsTaskbar = hideTb;
        _cfg.PauseInGameMode = pauseGm;
        _cfg.PinnedTrayApps = pinnedTray;
        SaveAndApply(respawnMonitors: true);
    }

    private WidgetSettingsSchema BuildSettingsSchema()
    {
        string curFont = ToolbarFonts.Options.Contains(_cfg.FontFamily, StringComparer.OrdinalIgnoreCase) ? _cfg.FontFamily : ToolbarFonts.Options[0];
        string curFmt = DateFormatOptions.Contains(_cfg.DateFormat) ? _cfg.DateFormat : DateFormatOptions[0];

        var appearance = new List<SettingItem>();
        if (_presets != null)
            appearance.AddRange(_presets.BuildSettingItems("Toolbar Preset", () => _cfg, LoadPresetByName, SaveConfig));

        appearance.AddRange([
                new SegmentedItem("Bar Layout Style", ["Full Bar", "Floating Bar", "Floating Pills"], _cfg.BarStyle,
                    v => { _cfg.BarStyle = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new SegmentedItem("Workspaces Style", ["Numbered", "Dotted", "Named"], _cfg.WorkspaceStyle,
                    v => { _cfg.WorkspaceStyle = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new StepperItem("Bar Height", 20, 40, _cfg.BarHeight, 1, " px",
                    v => { _cfg.BarHeight = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new StepperItem("Corner Radius", 0, 18, _cfg.CornerRadius, 1, " px",
                    v => { _cfg.CornerRadius = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new SliderItem("Edge Margin", 0, 120, Math.Clamp(_cfg.EdgeMargin, 0, 120), " px", 0,
                    v => { _cfg.EdgeMargin = (int)v; _overlays.ForEach(o => o.UpdateConfig(_cfg)); }, _ => SaveAndApply(), Span: SettingSpan.Half),
                new StepperItem("Side Padding", 4, 20, _cfg.SidePadding, 1, " px",
                    v => { _cfg.SidePadding = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new SliderItem("Font Size", 10f, 15f, _cfg.FontSize, " px", 1,
                    v => { _cfg.FontSize = v; foreach (var o in _overlays) o.UpdateConfig(_cfg); },
                    _ => SaveAndApply(), Span: SettingSpan.Third),
                new SliderItem("Bg Opacity", 50, 252, _cfg.BgOpacity, "", 0,
                    v => { _cfg.BgOpacity = (int)v; foreach (var o in _overlays) o.UpdateConfig(_cfg); },
                    _ => SaveAndApply(), Span: SettingSpan.Third),
                new SliderItem("Border Opacity", 0, 255, Math.Clamp(_cfg.BorderOpacity, 0, 255), "", 0,
                    v => { _cfg.BorderOpacity = (int)v; foreach (var o in _overlays) o.UpdateConfig(_cfg); },
                    _ => SaveAndApply(), Span: SettingSpan.Third),
                new DropdownItem("Font Family", ToolbarFonts.Options, curFont,
                    v => { _cfg.FontFamily = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new DropdownItem("Date & Clock Format", DateFormatOptions, curFmt,
                    v => { _cfg.DateFormat = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new ColorItem("Surface Bg", _cfg.BgColor, h => { _cfg.BgColor = h; SaveAndApply(); }, Span: SettingSpan.Third),
                new ColorItem("Border", _cfg.BorderColor, h =>
                {
                    _cfg.BorderColor = h;
                    if (_cfg.BorderOpacity < 40) _cfg.BorderOpacity = 180;
                    SaveAndApply();
                }, Span: SettingSpan.Third),
                new ColorItem("Accent", _cfg.AccentColor, h => { _cfg.AccentColor = h; SaveAndApply(); }, Span: SettingSpan.Third),
                new ColorItem("Text", _cfg.TextColor, h => { _cfg.TextColor = h; SaveAndApply(); }, Span: SettingSpan.Half),
                new ColorItem("Muted / Icons", _cfg.MutedColor, h => { _cfg.MutedColor = h; SaveAndApply(); }, Span: SettingSpan.Half)
        ]);

        return new WidgetSettingsSchema
        {
            Title = Name,
            Version = Version,
            Description = Description,
            OnResetDefaults = ResetDefaults,

            Appearance = appearance,

            Behavior =
            [
                new SegmentedItem("Screen Edge", ["Top", "Bottom"], _cfg.Position,
                    v => { _cfg.Position = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new SegmentedItem("Monitors", ["Primary", "All Monitors"], _cfg.ShowOnAllMonitors ? "All Monitors" : "Primary",
                    v => { _cfg.ShowOnAllMonitors = v == "All Monitors"; SaveAndApply(respawnMonitors: true); }, Span: SettingSpan.Half),
                new SegmentedItem("Auto-Hide", ["Never", "OnOverlap", "Always"], _cfg.HideMode,
                    v => { _cfg.HideMode = v; SaveAndApply(); }, Span: SettingSpan.Full),
                new SliderItem("Reveal Delay", 0, 500, _cfg.DelayToShowMs, " ms", 0,
                    v => _cfg.DelayToShowMs = (int)v, _ => SaveAndApply(), Span: SettingSpan.Half),
                new SliderItem("Hide Delay", 150, 2500, _cfg.DelayToHideMs, " ms", 0,
                    v => _cfg.DelayToHideMs = (int)v, _ => SaveAndApply(), Span: SettingSpan.Half),
                new ToggleItem("Remove Windows Taskbar", _cfg.HideWindowsTaskbar,
                    v => { _cfg.HideWindowsTaskbar = v; SaveAndApply(); }, Span: SettingSpan.Full)
            ],

            DataSource =
            [
                new CustomSlotItem("Reorderable 3-Zone Modules", BuildZoneBuilderPanel)
            ]
        };
    }

    private Control BuildZoneBuilderPanel(int w)
    {
        var host = new Panel { Size = new Size(w, 100), BackColor = Color.Transparent };

        void RebuildZones()
        {
            host.SuspendLayout();
            foreach (Control c in host.Controls) c.Dispose();
            host.Controls.Clear();

            int my = 0;
            string[] addOptions = ToolbarModuleCatalog.All.Select(x => x.Label).ToArray();
            string selectedToAdd = addOptions[0];
            var ddAdd = new WonderDropdown(addOptions, selectedToAdd, Math.Max(140, w - 216), 32) { Location = new Point(0, my) };
            ddAdd.SelectionChanged += v => selectedToAdd = v;

            void AddSelectedTo(List<string> zone)
            {
                string id = ToolbarModuleCatalog.All.FirstOrDefault(x => x.Label == selectedToAdd).Id ?? "divider";
                if (id != "divider")
                {
                    _cfg.LeftModules.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
                    _cfg.CenterModules.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
                    _cfg.RightModules.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
                }
                zone.Add(id);
                SaveAndApply();
                RebuildZones();
            }

            var bAddL = new WonderButton("+ Left", 64, 32, primary: true) { Location = new Point(w - 208, my) };
            bAddL.Click += (_, _) => AddSelectedTo(_cfg.LeftModules);
            var bAddC = new WonderButton("+ Center", 70, 32) { Location = new Point(w - 138, my) };
            bAddC.Click += (_, _) => AddSelectedTo(_cfg.CenterModules);
            var bAddR = new WonderButton("+ Right", 64, 32) { Location = new Point(w - 64, my) };
            bAddR.Click += (_, _) => AddSelectedTo(_cfg.RightModules);
            host.Controls.AddRange([ddAdd, bAddL, bAddC, bAddR]);
            my += 42;

            var dropBar = new Panel { Size = new Size(w, 2), BackColor = WonderTheme.Accent, Visible = false };
            host.Controls.Add(dropBar);

            void RenderZone(string title, List<string> zone)
            {
                host.Controls.Add(new Label
                {
                    Text = title,
                    Location = new Point(0, my),
                    AutoSize = true,
                    ForeColor = WonderTheme.TextMetadata,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontMicro
                });
                my += 18;
                if (zone.Count == 0)
                {
                    host.Controls.Add(new Label { Text = "No modules in this zone.", Location = new Point(0, my), AutoSize = true, ForeColor = WonderTheme.TextSecondary, BackColor = Color.Transparent, Font = WonderTheme.FontSmall });
                    my += 24;
                    return;
                }
                int listTopY = my;
                const int rowStepY = 34;
                for (int idx = 0; idx < zone.Count; idx++)
                {
                    int i = idx;
                    string modId = zone[i];
                    var row = new Panel { Location = new Point(0, my), Size = new Size(w, 30), BackColor = WonderTheme.Surface2, Cursor = Cursors.SizeNS };
                    var lbl = new Label
                    {
                        Text = $"⋮⋮  {ToolbarModuleCatalog.GetLabel(modId)}",
                        Location = new Point(8, 6),
                        Size = new Size(Math.Max(80, w - 154), 18),
                        ForeColor = WonderTheme.TextPrimary,
                        BackColor = Color.Transparent,
                        Font = WonderTheme.FontSmall,
                        Cursor = Cursors.SizeNS
                    };
                    row.Controls.Add(lbl);
                    var bUp = new WonderButton("↑", 26, 22) { Location = new Point(w - 136, 4) };
                    bUp.Click += (_, _) => { if (i > 0) { (zone[i - 1], zone[i]) = (zone[i], zone[i - 1]); SaveAndApply(); RebuildZones(); } };
                    var bDn = new WonderButton("↓", 26, 22) { Location = new Point(w - 106, 4) };
                    bDn.Click += (_, _) => { if (i + 1 < zone.Count) { (zone[i + 1], zone[i]) = (zone[i], zone[i + 1]); SaveAndApply(); RebuildZones(); } };
                    var bRm = new WonderButton("Remove", 68, 22, danger: true) { Location = new Point(w - 74, 4) };
                    bRm.Click += (_, _) => { zone.RemoveAt(i); SaveAndApply(); RebuildZones(); };
                    AttachZoneRowDrag(host, dropBar, row, lbl, i, zone.Count, listTopY, rowStepY, (from, to) =>
                    {
                        var moved = zone[from];
                        zone.RemoveAt(from);
                        zone.Insert(to, moved);
                        SaveAndApply();
                        RebuildZones();
                    });
                    row.Controls.AddRange([bUp, bDn, bRm]);
                    host.Controls.Add(row);
                    my += rowStepY;
                }
                my += 6;
            }

            RenderZone("LEFT ZONE", _cfg.LeftModules);
            RenderZone("CENTER ZONE", _cfg.CenterModules);
            RenderZone("RIGHT ZONE", _cfg.RightModules);

            int oldH = host.Height;
            host.Height = my;
            host.ResumeLayout(true);

            if (oldH != my && host.Parent is Panel card && card.Parent is Panel inner)
            {
                int delta = my - oldH;
                card.Height += delta;
                inner.Height += delta;
            }
        }

        RebuildZones();
        return host;
    }

    private static void AttachZoneRowDrag(
        Panel host, Panel dropBar, Panel row, Control handle,
        int itemIndex, int count, int listTopY, int rowStepY,
        Action<int, int> onReorder)
    {
        bool pressed = false;
        bool dragging = false;
        int downScreenY = 0;
        int targetIdx = itemIndex;

        void Wire(Control ctrl)
        {
            ctrl.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left || count < 2) return;
                pressed = true;
                dragging = false;
                downScreenY = Control.MousePosition.Y;
                targetIdx = itemIndex;
                ctrl.Capture = true;
            };
            ctrl.MouseMove += (_, e) =>
            {
                if (!pressed || (e.Button & MouseButtons.Left) == 0) return;
                if (!dragging && Math.Abs(Control.MousePosition.Y - downScreenY) >= 4)
                {
                    dragging = true;
                    row.BackColor = WonderTheme.Surface1;
                    dropBar.BringToFront();
                    dropBar.Visible = true;
                }
                if (dragging)
                {
                    int localY = host.PointToClient(Control.MousePosition).Y;
                    int insertSlot = Math.Clamp((int)Math.Round((localY - listTopY) / (double)rowStepY), 0, count);
                    dropBar.Location = new Point(0, Math.Max(0, listTopY + insertSlot * rowStepY - 2));
                    targetIdx = Math.Clamp(insertSlot > itemIndex ? insertSlot - 1 : insertSlot, 0, count - 1);
                }
            };
            ctrl.MouseUp += (_, e) =>
            {
                if (!pressed) return;
                pressed = false;
                bool didDrag = dragging;
                dragging = false;
                if (ctrl.Capture) ctrl.Capture = false;
                row.BackColor = WonderTheme.Surface2;
                dropBar.Visible = false;
                if (didDrag && targetIdx != itemIndex)
                    onReorder(itemIndex, targetIdx);
            };
            ctrl.MouseCaptureChanged += (_, _) =>
            {
                if (pressed && !ctrl.Capture)
                {
                    pressed = false;
                    dragging = false;
                    row.BackColor = WonderTheme.Surface2;
                    dropBar.Visible = false;
                }
            };
        }

        Wire(row);
        Wire(handle);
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

    private static Label MakeSectionHeader(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        ForeColor = WonderTheme.Brand400,
        BackColor = Color.Transparent,
        Font = WonderTheme.FontSmall
    };

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
                _cfg = JsonSerializer.Deserialize<WonderToolbarConfig>(File.ReadAllText(_cfgPath)) ?? ToolbarPresets.All["Wonder Emerald"]();
            _cfg.LeftModules ??= ["user", "divider", "workspaces", "ram", "cpu", "gpu"];
            _cfg.CenterModules ??= ["media"];
            _cfg.RightModules ??= ["keyboard", "network", "battery", "bluetooth", "volume", "quick-settings", "clock", "power", "notifications"];
        }
        catch { _cfg = ToolbarPresets.All["Wonder Emerald"](); }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    private void SetWindowsTaskbarHidden(bool hide)
    {
        if (hide == _taskbarHiddenByUs) return;
        TaskbarController.SetHidden("wonder-toolbar", hide);
        _taskbarHiddenByUs = hide;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
}
