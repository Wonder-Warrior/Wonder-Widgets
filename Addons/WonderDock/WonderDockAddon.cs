using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderDockAddon;

public sealed class WonderDockAddon : IWidgetAddon
{
    public string Id => "wonder-dock";
    public string Name => "Dock";
    public string Description => "Floating glass dock with macOS parabolic wave magnification, icon pop-up lift, custom Start menu, launch bounce, and smart edge auto-hide.";
    public string Version => "1.1";
    public string IconGlyph => "▤";
    public bool EnabledByDefault => false;
    public bool IsRunning => _overlay != null && !_overlay.IsDisposed;
    public bool PauseInGameMode => _cfg.PauseInGameMode;

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private WonderDockConfig _cfg = DockPresets.All["Wonder Emerald"]();
    private WidgetPresetStore<WonderDockConfig>? _presets;
    private DockWindowTracker? _tracker;
    private DockOverlayForm? _overlay;
    private WinKeyInterceptor? _winKeyHook;
    private bool _starting;

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_dock.json");
        _presets = new WidgetPresetStore<WonderDockConfig>(
            Path.Combine(host.ConfigDirectory, "DockPresets"),
            ".wwd",
            "Dock Preset",
            DockPresets.All,
            c => c.PresetName,
            (c, n) => c.PresetName = n,
            "Seelen UI");
        LoadConfig();
        if (!_cfg.ImportedTaskbarPins && _cfg.PinnedApps.Count == 0)
        {
            _cfg.PinnedApps = DockWindowTracker.ImportWindowsTaskbarPins();
            _cfg.ImportedTaskbarPins = true;
            SaveConfig();
        }
    }

    public void Start()
    {
        if (IsRunning || _starting) return;
        _starting = true;
        try
        {
            // Clean up any leftover hook/tracker if a previous overlay was disposed unexpectedly
            if (_winKeyHook != null) { _winKeyHook.Dispose(); _winKeyHook = null; }
            if (_tracker != null) { _tracker.Dispose(); _tracker = null; }

            _tracker = new DockWindowTracker();
            _overlay = new DockOverlayForm(
                _cfg,
                _tracker,
                onPinApp: app =>
                {
                    bool exists = _cfg.PinnedApps.Any(p =>
                        (!string.IsNullOrWhiteSpace(app.TargetPath) && p.TargetPath.Equals(app.TargetPath, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(app.ProcessName) && p.ProcessName.Equals(app.ProcessName, StringComparison.OrdinalIgnoreCase)));
                    if (!exists)
                        _cfg.PinnedApps.Add(app);
                    EnsurePinnedModuleVisible();
                    SaveAndApply();
                },
                onUnpinApp: target =>
                {
                    _cfg.PinnedApps.RemoveAll(p => p.TargetPath.Equals(target, StringComparison.OrdinalIgnoreCase));
                    SaveAndApply();
                },
                onPinStartApp: PinStartApp,
                onUnpinStartApp: UnpinStartApp,
                onMoveStartApp: MoveStartApp,
                onReorderStartApp: ReorderStartApp,
                onReorderPinnedApp: ReorderPinnedApp,
                onReorderDockModule: ReorderDockModule,
                onOpenSettings: () => _host?.OpenDashboard(Id));
            _overlay.Show();
            _tracker.SetWindowsTaskbarHidden(_cfg.HideWindowsTaskbar);
            _winKeyHook = new WinKeyInterceptor(() =>
            {
                var ov = _overlay;
                if (ov != null && !ov.IsDisposed && ov.IsHandleCreated)
                    try { ov.BeginInvoke(ov.ToggleStartMenuFromWinKey); } catch { }
            });
        }
        finally
        {
            _starting = false;
        }
    }

    public void Stop()
    {
        if (_winKeyHook != null)
        {
            _winKeyHook.Dispose();
            _winKeyHook = null;
        }
        if (_overlay != null)
        {
            var ov = _overlay;
            _overlay = null;
            try { ov.Close(); } catch { }
            try { ov.Dispose(); } catch { }
        }
        if (_tracker != null)
        {
            _tracker.Dispose();
            _tracker = null;
        }
        Win32.TrimWorkingSet(compact: true);
    }

    public void AutoCenter()
    {
        _cfg.Position = "Bottom";
        SaveAndApply();
    }

    private void EnsurePinnedModuleVisible()
    {
        _cfg.HidePinnedModule = false;
        _cfg.DockModules ??= ["start", "search", "taskview", "divider", "pinned", "running", "divider", "player", "recycle-bin", "show-desktop"];
        if (_cfg.DockModules.Any(m => m.Equals("pinned", StringComparison.OrdinalIgnoreCase))) return;
        int runIdx = _cfg.DockModules.FindIndex(m => m.Equals("running", StringComparison.OrdinalIgnoreCase));
        if (runIdx >= 0) { _cfg.DockModules.Insert(runIdx, "pinned"); return; }
        int startIdx = _cfg.DockModules.FindIndex(m => m.Equals("start", StringComparison.OrdinalIgnoreCase));
        if (startIdx >= 0) { _cfg.DockModules.Insert(startIdx + 1, "pinned"); return; }
        _cfg.DockModules.Add("pinned");
    }

    private void EnsureStartPinsMaterialized()
    {
        _cfg.StartMenuPinnedApps ??= [];
        if (!_cfg.HasCustomStartPins)
        {
            if (_cfg.StartMenuPinnedApps.Count == 0 && _cfg.PinnedApps.Count > 0)
            {
                foreach (var p in _cfg.PinnedApps)
                {
                    _cfg.StartMenuPinnedApps.Add(new DockPinnedApp
                    {
                        Name = p.Name,
                        TargetPath = p.TargetPath,
                        ProcessName = p.ProcessName,
                        Arguments = p.Arguments,
                        IconPath = p.IconPath
                    });
                }
            }
            _cfg.HasCustomStartPins = true;
        }
    }

    private void PinStartApp(DockPinnedApp app)
    {
        EnsureStartPinsMaterialized();
        if (!_cfg.StartMenuPinnedApps.Any(p =>
                (!string.IsNullOrWhiteSpace(app.TargetPath) && p.TargetPath.Equals(app.TargetPath, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(app.Name) && p.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase))))
        {
            _cfg.StartMenuPinnedApps.Add(app);
            SaveConfig();
        }
    }

    private void UnpinStartApp(string target)
    {
        EnsureStartPinsMaterialized();
        _cfg.StartMenuPinnedApps.RemoveAll(p =>
            p.TargetPath.Equals(target, StringComparison.OrdinalIgnoreCase) ||
            p.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
        SaveConfig();
    }

    private void MoveStartApp(string target, int delta)
    {
        EnsureStartPinsMaterialized();
        int idx = _cfg.StartMenuPinnedApps.FindIndex(p =>
            p.TargetPath.Equals(target, StringComparison.OrdinalIgnoreCase) ||
            p.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;
        int next = idx + delta;
        if (next < 0 || next >= _cfg.StartMenuPinnedApps.Count) return;
        (_cfg.StartMenuPinnedApps[idx], _cfg.StartMenuPinnedApps[next]) = (_cfg.StartMenuPinnedApps[next], _cfg.StartMenuPinnedApps[idx]);
        SaveConfig();
    }

    private void ReorderStartApp(int fromIdx, int toIdx)
    {
        EnsureStartPinsMaterialized();
        if (fromIdx < 0 || fromIdx >= _cfg.StartMenuPinnedApps.Count) return;
        toIdx = Math.Clamp(toIdx, 0, _cfg.StartMenuPinnedApps.Count - 1);
        if (fromIdx == toIdx) return;
        var item = _cfg.StartMenuPinnedApps[fromIdx];
        _cfg.StartMenuPinnedApps.RemoveAt(fromIdx);
        _cfg.StartMenuPinnedApps.Insert(toIdx, item);
        SaveConfig();
    }

    private void ReorderPinnedApp(int fromIdx, int toIdx)
    {
        if (fromIdx < 0 || fromIdx >= _cfg.PinnedApps.Count) return;
        toIdx = Math.Clamp(toIdx, 0, _cfg.PinnedApps.Count - 1);
        if (fromIdx == toIdx) return;
        var item = _cfg.PinnedApps[fromIdx];
        _cfg.PinnedApps.RemoveAt(fromIdx);
        _cfg.PinnedApps.Insert(toIdx, item);
        SaveAndApply();
    }

    private void ReorderDockModule(int fromIdx, int toIdx)
    {
        _cfg.DockModules ??= ["start", "search", "taskview", "divider", "pinned", "running", "divider", "player", "recycle-bin", "show-desktop"];
        if (fromIdx < 0 || fromIdx >= _cfg.DockModules.Count) return;
        toIdx = Math.Clamp(toIdx, 0, _cfg.DockModules.Count - 1);
        if (fromIdx == toIdx) return;
        var mod = _cfg.DockModules[fromIdx];
        _cfg.DockModules.RemoveAt(fromIdx);
        _cfg.DockModules.Insert(toIdx, mod);
        SaveAndApply();
    }

    public void ResetDefaults()
    {
        var keepPins = _cfg.PinnedApps;
        var keepStartPins = _cfg.StartMenuPinnedApps;
        bool keepCustomStart = _cfg.HasCustomStartPins;
        _cfg = DockPresets.All["Wonder Emerald"]();
        _cfg.PinnedApps = keepPins;
        _cfg.StartMenuPinnedApps = keepStartPins;
        _cfg.HasCustomStartPins = keepCustomStart;
        _cfg.ImportedTaskbarPins = true;
        SaveAndApply();
    }

    public void Dispose() => Stop();

    private void SaveAndApply()
    {
        SaveConfig();
        _overlay?.UpdateConfig(_cfg);
    }

    public Control CreateSettingsView(int contentWidth)
    {
        return WidgetSettingsRenderer.Render(BuildSettingsSchema, contentWidth);
    }

    private void LoadPresetByName(string name)
    {
        var next = _presets?.Load(name, out _);
        if (next == null) return;
        var pins = _cfg.PinnedApps;
        var startPins = _cfg.StartMenuPinnedApps;
        bool hasCustomStart = _cfg.HasCustomStartPins;
        bool hideTb = _cfg.HideWindowsTaskbar;
        bool hidePinned = _cfg.HidePinnedModule;
        bool pauseGm = _cfg.PauseInGameMode;
        string smAlign = _cfg.StartMenuAlignment;
        int smGap = _cfg.StartMenuEdgeGap;
        int smOffX = _cfg.StartMenuOffsetX;
        int smOffY = _cfg.StartMenuOffsetY;
        _cfg = next;
        _cfg.PresetName = name;
        _cfg.PinnedApps = pins;
        _cfg.StartMenuPinnedApps = startPins;
        _cfg.HasCustomStartPins = hasCustomStart;
        _cfg.ImportedTaskbarPins = true;
        _cfg.HideWindowsTaskbar = hideTb;
        _cfg.HidePinnedModule = hidePinned;
        _cfg.PauseInGameMode = pauseGm;
        _cfg.StartMenuAlignment = smAlign;
        _cfg.StartMenuEdgeGap = smGap;
        _cfg.StartMenuOffsetX = smOffX;
        _cfg.StartMenuOffsetY = smOffY;
        SaveAndApply();
    }

    private WidgetSettingsSchema BuildSettingsSchema()
    {
        string startMode = _cfg.UseCustomStartMenu ? "Custom" : "Windows";

        var appearance = new List<SettingItem>();
        if (_presets != null)
            appearance.AddRange(_presets.BuildSettingItems("Dock Preset", () => _cfg, LoadPresetByName, SaveConfig));

        appearance.AddRange([
            new SegmentedItem("Dock Mode", ["Floating Pill", "Full Width"], _cfg.DockMode,
                v => { _cfg.DockMode = v; SaveAndApply(); }, Span: SettingSpan.Half),
            new SegmentedItem("Hover Effect", ["Static", "Magnify"], _cfg.EnableMagnification ? "Magnify" : "Static",
                v => { _cfg.EnableMagnification = v == "Magnify"; SaveAndApply(); }, Span: SettingSpan.Half, RebuildOnChange: true),
            new SliderItem("Base Icon Size", 28, 68, _cfg.IconSize, " px", 0,
                v => { _cfg.IconSize = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Half),
            new SliderItem("Bg Opacity", 0, 250, _cfg.BgOpacity, "", 0,
                v => { _cfg.BgOpacity = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Half)
        ]);

        if (_cfg.EnableMagnification)
        {
            appearance.Add(new SliderItem("Pop-Up Peak Size", 44, 108, _cfg.ZoomSize, " px", 0,
                v => { _cfg.ZoomSize = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Third));
            appearance.Add(new SliderItem("Pop-Up Lift", 0, 32, _cfg.PopLiftPx, " px", 0,
                v => { _cfg.PopLiftPx = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Third));
            appearance.Add(new SliderItem("Wave Spread", 1.2f, 4.0f, _cfg.WaveRadius, "x", 1,
                v => { _cfg.WaveRadius = v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Third));
        }

        appearance.AddRange([
            new StepperItem("Icon Spacing", 2, 20, _cfg.ItemSpacing, 1, " px", v => { _cfg.ItemSpacing = v; SaveAndApply(); }, Span: SettingSpan.Half),
            new StepperItem("Dock Padding", 4, 20, _cfg.Padding, 1, " px", v => { _cfg.Padding = v; SaveAndApply(); }, Span: SettingSpan.Half),
            new SliderItem("Edge Margin", 0, 180, Math.Clamp(_cfg.EdgeMargin, 0, 180), " px", 0,
                v => { _cfg.EdgeMargin = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Half),
            new StepperItem("Corner Radius", 0, 36, _cfg.CornerRadius, 2, " px", v => { _cfg.CornerRadius = v; SaveAndApply(); }, Span: SettingSpan.Half),
            new SegmentedItem("Icon Color Filter", ["Normal", "Monochrome", "Accent Tint"], _cfg.IconFilter,
                v => { _cfg.IconFilter = v; SaveAndApply(); }, Span: SettingSpan.Half),
            new SliderItem("Icon Brightness", 60, 130, _cfg.IconBrightness, "%", 0,
                v => { _cfg.IconBrightness = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Half),
            new ColorItem("Color 1", _cfg.BgColor, h => { _cfg.BgColor = h; SaveAndApply(); }, Span: SettingSpan.Third),
            new ColorItem("Color 2", string.IsNullOrWhiteSpace(_cfg.BgColor2) ? _cfg.BgColor : _cfg.BgColor2, h => { _cfg.BgColor2 = h; SaveAndApply(); }, Span: SettingSpan.Third),
            new SegmentedItem("Gradient", ["0°", "45°", "90°", "135°"], $"{_cfg.BgGradientAngle}°",
                v => { _cfg.BgGradientAngle = int.TryParse(v.TrimEnd('°'), out int a) ? a : 90; SaveAndApply(); }, Span: SettingSpan.Third),
            new ColorItem("Border", _cfg.BorderColor, h => { _cfg.BorderColor = h; SaveAndApply(); }, Span: SettingSpan.Half),
            new ColorItem("Accent", _cfg.AccentColor, h => { _cfg.AccentColor = h; SaveAndApply(); }, Span: SettingSpan.Half)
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
                new SegmentedItem("Screen Edge", ["Bottom", "Top", "Left", "Right"], _cfg.Position,
                    v => { _cfg.Position = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new SegmentedItem("Auto-Hide", ["Never", "OnOverlap", "Always"], _cfg.HideMode,
                    v => { _cfg.HideMode = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new SliderItem("Reveal Delay", 0, 500, _cfg.DelayToShowMs, " ms", 0,
                    v => _cfg.DelayToShowMs = (int)v, _ => SaveAndApply(), Span: SettingSpan.Half),
                new SliderItem("Hide Delay", 150, 2500, _cfg.DelayToHideMs, " ms", 0,
                    v => _cfg.DelayToHideMs = (int)v, _ => SaveAndApply(), Span: SettingSpan.Half),
                new ToggleItem("Remove Windows Taskbar", _cfg.HideWindowsTaskbar,
                    v => { _cfg.HideWindowsTaskbar = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new ToggleItem("End Task in Right-Click", _cfg.ShowEndTask,
                    v => { _cfg.ShowEndTask = v; SaveAndApply(); }, Span: SettingSpan.Half),

                // Start Menu Customization & Positioning (always visible directly in Dashboard!)
                new SegmentedItem("Start Menu Engine", ["Custom", "Windows"], startMode,
                    v => { _cfg.UseCustomStartMenu = v == "Custom"; SaveAndApply(); }, Span: SettingSpan.Half),
                new SegmentedItem("Start Default Tab", ["Pinned", "All"], _cfg.StartMenuDefaultTab,
                    v => { _cfg.StartMenuDefaultTab = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new ActionRowItem("Start Menu Live Preview",
                [
                    new SettingAction("Preview Start Menu", () => _overlay?.PreviewStartMenu(), Primary: true),
                    new SettingAction("Reset Position", () =>
                    {
                        _cfg.StartMenuAlignment = "Center";
                        _cfg.StartMenuEdgeGap = 10;
                        _cfg.StartMenuOffsetX = 0;
                        _cfg.StartMenuOffsetY = 0;
                        SaveAndApply();
                    }, RebuildOnClick: true)
                ]),
                new SegmentedItem("Start Alignment", ["Left", "Center", "Right", "Above Start"], _cfg.StartMenuAlignment,
                    v => { _cfg.StartMenuAlignment = v; SaveAndApply(); }, Span: SettingSpan.Full),
                new SliderItem("Start Edge Gap", 0, 180, Math.Clamp(_cfg.StartMenuEdgeGap, 0, 180), " px", 0,
                    v => { _cfg.StartMenuEdgeGap = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Third),
                new SliderItem("Start Offset X", -600, 600, Math.Clamp(_cfg.StartMenuOffsetX, -600, 600), " px", 0,
                    v => { _cfg.StartMenuOffsetX = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Third),
                new SliderItem("Start Offset Y", -400, 400, Math.Clamp(_cfg.StartMenuOffsetY, -400, 400), " px", 0,
                    v => { _cfg.StartMenuOffsetY = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Third),
                new StepperItem("Start Width", 440, 760, _cfg.StartMenuWidth, 20, " px",
                    v => { _cfg.StartMenuWidth = v; SaveAndApply(); }, Span: SettingSpan.Third),
                new StepperItem("Start Height", 420, 720, _cfg.StartMenuHeight, 20, " px",
                    v => { _cfg.StartMenuHeight = v; SaveAndApply(); }, Span: SettingSpan.Third),
                new StepperItem("Start Grid Columns", 4, 7, _cfg.StartMenuColumns, 1, "",
                    v => { _cfg.StartMenuColumns = v; SaveAndApply(); }, Span: SettingSpan.Third),
                new SliderItem("Start Opacity", 160, 255, Math.Clamp(_cfg.StartMenuOpacity, 160, 255), "", 0,
                    v => { _cfg.StartMenuOpacity = (int)v; _overlay?.UpdateConfig(_cfg); }, _ => SaveAndApply(), Span: SettingSpan.Third),
                new StepperItem("Start Radius", 4, 24, _cfg.StartMenuCornerRadius, 2, " px",
                    v => { _cfg.StartMenuCornerRadius = v; SaveAndApply(); }, Span: SettingSpan.Third),
                new ColorItem("Start Bg Color", string.IsNullOrWhiteSpace(_cfg.StartMenuBgColor) ? _cfg.BgColor : _cfg.StartMenuBgColor,
                    h => { _cfg.StartMenuBgColor = h; SaveAndApply(); }, Span: SettingSpan.Third),
                new ToggleItem("Start Search Bar", _cfg.StartMenuShowSearch,
                    v => { _cfg.StartMenuShowSearch = v; SaveAndApply(); }, Span: SettingSpan.Half),
                new ToggleItem("Start User & Power Bar", _cfg.StartMenuShowFooter,
                    v => { _cfg.StartMenuShowFooter = v; SaveAndApply(); }, Span: SettingSpan.Half)
            ],

            DataSource =
            [
                new CustomSlotItem("Dock Module Manager (Add / Remove / Reorder)", BuildModuleManagerPanel),
                new CustomSlotItem("Dock Pinned Applications", BuildPinnedAppsPanel),
                new CustomSlotItem("Start Menu Pinned Applications", BuildStartPinnedAppsPanel)
            ]
        };
    }

    private Control BuildModuleManagerPanel(int w)
    {
        var host = new Panel { Size = new Size(w, 100), BackColor = Color.Transparent };

        void RebuildModules()
        {
            host.SuspendLayout();
            foreach (Control c in host.Controls) c.Dispose();
            host.Controls.Clear();

            _cfg.DockModules ??= ["start", "search", "taskview", "divider", "pinned", "running", "divider", "player", "recycle-bin", "show-desktop"];

            int my = 0;
            string[] addOptions = DockModuleCatalog.All.Select(x => x.Label).ToArray();
            string selected = addOptions[0];
            var ddAdd = new WonderDropdown(addOptions, selected, Math.Max(150, w - 104), 32) { Location = new Point(0, my) };
            ddAdd.SelectionChanged += v => selected = v;

            var btnAdd = new WonderButton("+ Add", 96, 32, primary: true) { Location = new Point(w - 96, my) };
            btnAdd.Click += (_, _) =>
            {
                string id = DockModuleCatalog.All.FirstOrDefault(x => x.Label == selected).Id ?? "divider";
                if (id != "divider")
                    _cfg.DockModules.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (id.Equals("pinned", StringComparison.OrdinalIgnoreCase))
                    _cfg.HidePinnedModule = false;
                _cfg.DockModules.Add(id);
                SaveAndApply();
                RebuildModules();
            };
            host.Controls.AddRange([ddAdd, btnAdd]);
            my += 40;

            int listTopY = my;
            const int rowStepY = 38;
            var dropBar = new Panel { Size = new Size(w, 2), BackColor = WonderTheme.Accent, Visible = false };
            host.Controls.Add(dropBar);

            for (int idx = 0; idx < _cfg.DockModules.Count; idx++)
            {
                int i = idx;
                string id = _cfg.DockModules[i];
                var row = new Panel { Location = new Point(0, my), Size = new Size(w, 34), BackColor = WonderTheme.Surface2, Cursor = Cursors.SizeNS };
                row.Paint += (_, e) =>
                {
                    using var p = new Pen(WonderTheme.BorderDefaultOpaque, 1f);
                    e.Graphics.DrawRectangle(p, 0, 0, row.Width - 1, row.Height - 1);
                };

                var lbl = new Label
                {
                    Text = $"⋮⋮  {i + 1:D2}  {DockModuleCatalog.GetLabel(id)}",
                    Location = new Point(8, 8),
                    Size = new Size(Math.Max(80, w - 116), 18),
                    ForeColor = id == "divider" ? WonderTheme.TextMuted : WonderTheme.TextPrimary,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall,
                    Cursor = Cursors.SizeNS
                };

                var bUp = new WonderButton("↑", 28, 24) { Location = new Point(w - 96, 5) };
                bUp.Click += (_, _) =>
                {
                    if (i <= 0) return;
                    (_cfg.DockModules[i - 1], _cfg.DockModules[i]) = (_cfg.DockModules[i], _cfg.DockModules[i - 1]);
                    SaveAndApply();
                    RebuildModules();
                };

                var bDn = new WonderButton("↓", 28, 24) { Location = new Point(w - 64, 5) };
                bDn.Click += (_, _) =>
                {
                    if (i >= _cfg.DockModules.Count - 1) return;
                    (_cfg.DockModules[i + 1], _cfg.DockModules[i]) = (_cfg.DockModules[i], _cfg.DockModules[i + 1]);
                    SaveAndApply();
                    RebuildModules();
                };

                var bDel = new WonderButton("×", 28, 24, danger: true) { Location = new Point(w - 32, 5) };
                bDel.Click += (_, _) =>
                {
                    if (_cfg.DockModules[i].Equals("pinned", StringComparison.OrdinalIgnoreCase))
                        _cfg.HidePinnedModule = true;
                    _cfg.DockModules.RemoveAt(i);
                    SaveAndApply();
                    RebuildModules();
                };

                AttachRowDragReorder(host, dropBar, row, lbl, i, _cfg.DockModules.Count, listTopY, rowStepY, (from, to) =>
                {
                    ReorderDockModule(from, to);
                    RebuildModules();
                });

                row.Controls.AddRange([lbl, bUp, bDn, bDel]);
                host.Controls.Add(row);
                my += rowStepY;
            }

            int oldH = host.Height;
            int nextH = Math.Max(48, my + 2);
            host.Height = nextH;
            host.ResumeLayout(true);

            if (oldH != nextH && host.Parent is Panel card && card.Parent is Panel inner)
            {
                int delta = nextH - oldH;
                card.Height += delta;
                inner.Height += delta;
            }
        }

        RebuildModules();
        return host;
    }

    private Control BuildPinnedAppsPanel(int w)
    {
        var host = new Panel { Size = new Size(w, 80), BackColor = Color.Transparent };

        void RebuildPins()
        {
            host.SuspendLayout();
            foreach (Control c in host.Controls) c.Dispose();
            host.Controls.Clear();

            int my = 0;
            var btnAddPin = new WonderButton("+ Pin App...", 130, 32, primary: true) { Location = new Point(0, my) };
            btnAddPin.Click += (_, _) =>
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select App or Shortcut to Pin",
                    Filter = "Apps & Shortcuts|*.exe;*.lnk|All Files|*.*",
                    DereferenceLinks = false
                };
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    string path = dlg.FileName;
                    string resolved = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                        ? DockWindowTracker.ResolveShortcutTarget(path) : path;
                    string name = Path.GetFileNameWithoutExtension(path);
                    string proc = !string.IsNullOrWhiteSpace(resolved)
                        ? Path.GetFileNameWithoutExtension(resolved) : name;
                    _cfg.PinnedApps.Add(new DockPinnedApp
                    {
                        Name = name,
                        TargetPath = path,
                        ProcessName = proc,
                        IconPath = !string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved) ? resolved : path
                    });
                    EnsurePinnedModuleVisible();
                    SaveAndApply();
                    RebuildPins();
                }
            };

            var btnImportWin = new WonderButton("Import Taskbar Pins", 180, 32) { Location = new Point(138, my) };
            btnImportWin.Click += (_, _) =>
            {
                var imported = DockWindowTracker.ImportWindowsTaskbarPins();
                foreach (var app in imported)
                {
                    if (!_cfg.PinnedApps.Any(p => p.TargetPath.Equals(app.TargetPath, StringComparison.OrdinalIgnoreCase)))
                        _cfg.PinnedApps.Add(app);
                }
                EnsurePinnedModuleVisible();
                SaveAndApply();
                RebuildPins();
            };
            host.Controls.AddRange([btnAddPin, btnImportWin]);
            my += 40;

            int listTopY = my;
            const int rowStepY = 36;
            var dropBar = new Panel { Size = new Size(w, 2), BackColor = WonderTheme.Accent, Visible = false };
            host.Controls.Add(dropBar);

            for (int idx = 0; idx < _cfg.PinnedApps.Count; idx++)
            {
                int i = idx;
                var app = _cfg.PinnedApps[i];
                var row = new Panel { Location = new Point(0, my), Size = new Size(w, 32), BackColor = WonderTheme.Surface2, Cursor = Cursors.SizeNS };
                var lbl = new Label
                {
                    Text = $"⋮⋮  {app.Name}  ({app.ProcessName})",
                    Location = new Point(8, 7),
                    Size = new Size(Math.Max(80, w - 158), 18),
                    ForeColor = WonderTheme.TextPrimary,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall,
                    Cursor = Cursors.SizeNS
                };
                row.Controls.Add(lbl);
                var bUp = new WonderButton("↑", 26, 24) { Location = new Point(w - 138, 4) };
                bUp.Click += (_, _) => { if (i > 0) { (_cfg.PinnedApps[i - 1], _cfg.PinnedApps[i]) = (_cfg.PinnedApps[i], _cfg.PinnedApps[i - 1]); SaveAndApply(); RebuildPins(); } };
                var bDn = new WonderButton("↓", 26, 24) { Location = new Point(w - 108, 4) };
                bDn.Click += (_, _) => { if (i + 1 < _cfg.PinnedApps.Count) { (_cfg.PinnedApps[i + 1], _cfg.PinnedApps[i]) = (_cfg.PinnedApps[i], _cfg.PinnedApps[i + 1]); SaveAndApply(); RebuildPins(); } };
                var bRm = new WonderButton("Remove", 68, 24, danger: true) { Location = new Point(w - 74, 4) };
                bRm.Click += (_, _) => { _cfg.PinnedApps.RemoveAt(i); SaveAndApply(); RebuildPins(); };
                AttachRowDragReorder(host, dropBar, row, lbl, i, _cfg.PinnedApps.Count, listTopY, rowStepY, (from, to) =>
                {
                    ReorderPinnedApp(from, to);
                    RebuildPins();
                });
                row.Controls.AddRange([bUp, bDn, bRm]);
                host.Controls.Add(row);
                my += rowStepY;
            }

            if (_cfg.PinnedApps.Count == 0)
            {
                host.Controls.Add(new Label
                {
                    Text = "No pinned apps yet. Click + Pin App... or import Windows Taskbar pins.",
                    Location = new Point(0, my + 2),
                    Size = new Size(w, 20),
                    ForeColor = WonderTheme.TextSecondary,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });
                my += 24;
            }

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

        RebuildPins();
        return host;
    }

    private Control BuildStartPinnedAppsPanel(int w)
    {
        var host = new Panel { Size = new Size(w, 80), BackColor = Color.Transparent };

        void RebuildStartPins()
        {
            host.SuspendLayout();
            foreach (Control c in host.Controls) c.Dispose();
            host.Controls.Clear();

            _cfg.StartMenuPinnedApps ??= [];
            int my = 0;

            var btnAddPin = new WonderButton("+ Pin App...", 130, 32, primary: true) { Location = new Point(0, my) };
            btnAddPin.Click += (_, _) =>
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select App or Shortcut to Pin to Start Menu",
                    Filter = "Apps & Shortcuts|*.exe;*.lnk|All Files|*.*",
                    DereferenceLinks = false
                };
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    string path = dlg.FileName;
                    string resolved = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                        ? DockWindowTracker.ResolveShortcutTarget(path) : path;
                    string name = Path.GetFileNameWithoutExtension(path);
                    string proc = !string.IsNullOrWhiteSpace(resolved)
                        ? Path.GetFileNameWithoutExtension(resolved) : name;
                    PinStartApp(new DockPinnedApp
                    {
                        Name = name,
                        TargetPath = path,
                        ProcessName = proc,
                        IconPath = !string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved) ? resolved : path
                    });
                    RebuildStartPins();
                }
            };

            var btnCopyDock = new WonderButton("Import from Dock", 160, 32) { Location = new Point(138, my) };
            btnCopyDock.Click += (_, _) =>
            {
                foreach (var app in _cfg.PinnedApps)
                {
                    PinStartApp(new DockPinnedApp
                    {
                        Name = app.Name,
                        TargetPath = app.TargetPath,
                        ProcessName = app.ProcessName,
                        Arguments = app.Arguments,
                        IconPath = app.IconPath
                    });
                }
                RebuildStartPins();
            };

            host.Controls.AddRange([btnAddPin, btnCopyDock]);
            my += 40;

            int listTopY = my;
            const int rowStepY = 36;
            var dropBar = new Panel { Size = new Size(w, 2), BackColor = WonderTheme.Accent, Visible = false };
            host.Controls.Add(dropBar);

            for (int idx = 0; idx < _cfg.StartMenuPinnedApps.Count; idx++)
            {
                int i = idx;
                var app = _cfg.StartMenuPinnedApps[i];
                var row = new Panel { Location = new Point(0, my), Size = new Size(w, 32), BackColor = WonderTheme.Surface2, Cursor = Cursors.SizeNS };
                var lbl = new Label
                {
                    Text = $"⋮⋮  {app.Name}  ({app.ProcessName})",
                    Location = new Point(8, 7),
                    Size = new Size(Math.Max(80, w - 158), 18),
                    ForeColor = WonderTheme.TextPrimary,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall,
                    Cursor = Cursors.SizeNS
                };
                row.Controls.Add(lbl);
                var bUp = new WonderButton("↑", 26, 24) { Location = new Point(w - 138, 4) };
                bUp.Click += (_, _) => { if (i > 0) { (_cfg.StartMenuPinnedApps[i - 1], _cfg.StartMenuPinnedApps[i]) = (_cfg.StartMenuPinnedApps[i], _cfg.StartMenuPinnedApps[i - 1]); _cfg.HasCustomStartPins = true; SaveConfig(); RebuildStartPins(); } };
                var bDn = new WonderButton("↓", 26, 24) { Location = new Point(w - 108, 4) };
                bDn.Click += (_, _) => { if (i + 1 < _cfg.StartMenuPinnedApps.Count) { (_cfg.StartMenuPinnedApps[i + 1], _cfg.StartMenuPinnedApps[i]) = (_cfg.StartMenuPinnedApps[i], _cfg.StartMenuPinnedApps[i + 1]); _cfg.HasCustomStartPins = true; SaveConfig(); RebuildStartPins(); } };
                var bRm = new WonderButton("Remove", 68, 24, danger: true) { Location = new Point(w - 74, 4) };
                bRm.Click += (_, _) => { _cfg.StartMenuPinnedApps.RemoveAt(i); _cfg.HasCustomStartPins = true; SaveConfig(); RebuildStartPins(); };
                AttachRowDragReorder(host, dropBar, row, lbl, i, _cfg.StartMenuPinnedApps.Count, listTopY, rowStepY, (from, to) =>
                {
                    ReorderStartApp(from, to);
                    RebuildStartPins();
                });
                row.Controls.AddRange([bUp, bDn, bRm]);
                host.Controls.Add(row);
                my += rowStepY;
            }

            if (_cfg.StartMenuPinnedApps.Count == 0)
            {
                host.Controls.Add(new Label
                {
                    Text = "Right-click any app in Start Menu or click + Pin App... to pin apps to Start.",
                    Location = new Point(0, my + 2),
                    Size = new Size(w, 20),
                    ForeColor = WonderTheme.TextSecondary,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });
                my += 24;
            }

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

        RebuildStartPins();
        return host;
    }

    private static void AttachRowDragReorder(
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

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
                _cfg = JsonSerializer.Deserialize<WonderDockConfig>(File.ReadAllText(_cfgPath)) ?? DockPresets.All["Seelen UI"]();
            _cfg.PinnedApps ??= [];
            _cfg.StartMenuPinnedApps ??= [];
            bool healedPins = false;
            foreach (var pin in _cfg.PinnedApps)
                if (DockWindowTracker.TryHealPinnedApp(pin)) healedPins = true;
            foreach (var pin in _cfg.StartMenuPinnedApps)
                if (DockWindowTracker.TryHealPinnedApp(pin)) healedPins = true;
            if (healedPins) SaveConfig();
            if (_cfg.DockModules == null || _cfg.DockModules.Count == 0)
            {
                _cfg.DockModules = ["start", "search", "taskview", "divider", "pinned", "running", "divider", "player", "recycle-bin", "show-desktop"];
            }
            else if (!_cfg.HidePinnedModule && _cfg.PinnedApps.Count > 0 &&
                     !_cfg.DockModules.Any(m => m.Equals("pinned", StringComparison.OrdinalIgnoreCase)))
            {
                EnsurePinnedModuleVisible();
            }
        }
        catch { _cfg = DockPresets.All["Seelen UI"](); }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }
}
