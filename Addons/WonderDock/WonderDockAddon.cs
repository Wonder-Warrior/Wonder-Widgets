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

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private WonderDockConfig _cfg = DockPresets.All["Wonder Emerald"]();
    private DockWindowTracker? _tracker;
    private DockOverlayForm? _overlay;
    private WinKeyInterceptor? _winKeyHook;

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_dock.json");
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
        if (IsRunning) return;
        _tracker = new DockWindowTracker();
        _overlay = new DockOverlayForm(
            _cfg,
            _tracker,
            onPinApp: app =>
            {
                if (!_cfg.PinnedApps.Any(p => p.TargetPath.Equals(app.TargetPath, StringComparison.OrdinalIgnoreCase)))
                {
                    _cfg.PinnedApps.Add(app);
                    SaveAndApply();
                }
            },
            onUnpinApp: target =>
            {
                _cfg.PinnedApps.RemoveAll(p => p.TargetPath.Equals(target, StringComparison.OrdinalIgnoreCase));
                SaveAndApply();
            },
            onOpenSettings: () => _host?.OpenDashboard(Id));
        _overlay.Show();
        _winKeyHook = new WinKeyInterceptor(() =>
        {
            var ov = _overlay;
            if (ov != null && !ov.IsDisposed && ov.IsHandleCreated)
                try { ov.BeginInvoke(ov.ToggleStartMenuFromWinKey); } catch { }
        });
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

    public void ResetDefaults()
    {
        var keepPins = _cfg.PinnedApps;
        _cfg = DockPresets.All["Wonder Emerald"]();
        _cfg.PinnedApps = keepPins;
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
        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        int cw = Math.Max(560, contentWidth);
        const int padX = 18;
        int innerW = cw - padX * 2;
        int halfW = (innerW - 12) / 2;
        int colW = (innerW - 24) / 3;
        int colStep = colW + 12;

        void RebuildCards(bool preserveScroll)
        {
            if (scroll.IsDisposed) return;
            var cards = new List<Control>();

            // Header Card
            var cHdr = new WonderCard("", cw, 88);
            cHdr.Controls.Add(new Label
            {
                Text = $"{IconGlyph}  {Name}   v{Version}",
                Location = new Point(padX, 14),
                AutoSize = true,
                ForeColor = WonderTheme.Brand400,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontTitle
            });
            cHdr.Controls.Add(new Label
            {
                Text = Description,
                Location = new Point(padX, 38),
                Size = new Size(innerW - 110, 42),
                ForeColor = WonderTheme.TextMuted,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            });
            var btnReset = new WonderButton("Reset", 86, 30, danger: true) { Location = new Point(cw - padX - 86, 14) };
            btnReset.Click += (_, _) => { ResetDefaults(); RebuildCards(true); };
            cHdr.Controls.Add(btnReset);
            cards.Add(cHdr);

            // Card 1: Presets & Placement
            var pCtrls = new List<Control>();
            int py = 46;
            pCtrls.Add(MakeFieldLabel("Visual Preset", padX, py));
            py += 18;
            var presetNames = DockPresets.All.Keys.ToArray();
            string curPre = presetNames.Contains(_cfg.PresetName, StringComparer.OrdinalIgnoreCase) ? _cfg.PresetName : presetNames[0];
            var ddPre = new WonderDropdown(presetNames, curPre, innerW, 34) { Location = new Point(padX, py) };
            ddPre.SelectionChanged += name =>
            {
                if (DockPresets.All.TryGetValue(name, out var factory))
                {
                    var pins = _cfg.PinnedApps;
                    bool hideTb = _cfg.HideWindowsTaskbar;
                    _cfg = factory();
                    _cfg.PinnedApps = pins;
                    _cfg.ImportedTaskbarPins = true;
                    _cfg.HideWindowsTaskbar = hideTb;
                    SaveAndApply();
                    RebuildCards(true);
                }
            };
            pCtrls.Add(ddPre);
            py += 44;

            pCtrls.Add(MakeFieldLabel("Screen Edge", padX, py));
            pCtrls.Add(MakeFieldLabel("Dock Mode", padX + halfW + 12, py));
            py += 18;
            var pPos = new WonderPillSelector(["Bottom", "Top", "Left", "Right"], _cfg.Position, halfW, 32) { Location = new Point(padX, py) };
            pPos.SelectionChanged += v => { _cfg.Position = v; SaveAndApply(); };
            var pMode = new WonderPillSelector(["Floating Pill", "Full Width"], _cfg.DockMode, halfW, 32) { Location = new Point(padX + halfW + 12, py) };
            pMode.SelectionChanged += v => { _cfg.DockMode = v; SaveAndApply(); };
            pCtrls.AddRange([pPos, pMode]);
            py += 42;

            pCtrls.Add(MakeFieldLabel("Auto-Hide Behavior", padX, py));
            py += 18;
            var pHide = new WonderPillSelector(["Never", "OnOverlap", "Always"], _cfg.HideMode, innerW, 32) { Location = new Point(padX, py) };
            pHide.SelectionChanged += v => { _cfg.HideMode = v; SaveAndApply(); };
            pCtrls.Add(pHide);
            py += 42;

            var sShow = new WonderSlider("Reveal Delay", 0, 500, _cfg.DelayToShowMs, " ms", 0, halfW) { Location = new Point(padX, py) };
            sShow.ValueChanged += v => _cfg.DelayToShowMs = (int)v;
            sShow.ValueCommitted += _ => SaveAndApply();

            var sHide = new WonderSlider("Hide Delay", 150, 2500, _cfg.DelayToHideMs, " ms", 0, halfW) { Location = new Point(padX + halfW + 12, py) };
            sHide.ValueChanged += v => _cfg.DelayToHideMs = (int)v;
            sHide.ValueCommitted += _ => SaveAndApply();
            pCtrls.AddRange([sShow, sHide]);
            py += 54;

            var tHideTb = new WonderToggle("Hide Native Windows Taskbar (restored automatically on exit)", _cfg.HideWindowsTaskbar, innerW) { Location = new Point(padX, py) };
            tHideTb.Toggled += v => { _cfg.HideWindowsTaskbar = v; SaveAndApply(); };
            pCtrls.Add(tHideTb);
            py += 36;

            var cPlace = new WonderCard("Presets & Placement", cw, py + 8);
            cPlace.Controls.AddRange([.. pCtrls]);
            cards.Add(cPlace);

            // Card 2: macOS Wave Pop-Up Animation & Sizing
            var aCtrls = new List<Control>();
            int ay = 46;

            var tMag = new WonderToggle("macOS Hover Magnification", _cfg.EnableMagnification, halfW) { Location = new Point(padX, ay) };
            tMag.Toggled += v => { _cfg.EnableMagnification = v; SaveAndApply(); };
            var tBounce = new WonderToggle("Click Launch Bounce", _cfg.EnableLaunchBounce, halfW) { Location = new Point(padX + halfW + 12, ay) };
            tBounce.Toggled += v => { _cfg.EnableLaunchBounce = v; SaveAndApply(); };
            aCtrls.AddRange([tMag, tBounce]);
            ay += 38;

            var sIcon = new WonderSlider("Base Icon Size", 28, 68, _cfg.IconSize, " px", 0, colW) { Location = new Point(padX, ay) };
            sIcon.ValueChanged += v => { _cfg.IconSize = (int)v; _overlay?.UpdateConfig(_cfg); };
            sIcon.ValueCommitted += _ => SaveAndApply();

            var sZoom = new WonderSlider("Pop-Up Peak Size", 44, 108, _cfg.ZoomSize, " px", 0, colW) { Location = new Point(padX + colStep, ay) };
            sZoom.ValueChanged += v => { _cfg.ZoomSize = (int)v; _overlay?.UpdateConfig(_cfg); };
            sZoom.ValueCommitted += _ => SaveAndApply();

            var sLift = new WonderSlider("Pop-Up Lift", 0, 32, _cfg.PopLiftPx, " px", 0, colW) { Location = new Point(padX + colStep * 2, ay) };
            sLift.ValueChanged += v => { _cfg.PopLiftPx = (int)v; _overlay?.UpdateConfig(_cfg); };
            sLift.ValueCommitted += _ => SaveAndApply();
            aCtrls.AddRange([sIcon, sZoom, sLift]);
            ay += 54;

            var sWave = new WonderSlider("Wave Spread", 1.2f, 4.0f, _cfg.WaveRadius, "x", 1, colW) { Location = new Point(padX, ay) };
            sWave.ValueChanged += v => { _cfg.WaveRadius = v; _overlay?.UpdateConfig(_cfg); };
            sWave.ValueCommitted += _ => SaveAndApply();

            var sGap = new WonderSlider("Icon Spacing", 2, 20, _cfg.ItemSpacing, " px", 0, colW) { Location = new Point(padX + colStep, ay) };
            sGap.ValueChanged += v => { _cfg.ItemSpacing = (int)v; _overlay?.UpdateConfig(_cfg); };
            sGap.ValueCommitted += _ => SaveAndApply();

            var sPad = new WonderSlider("Dock Padding", 4, 20, _cfg.Padding, " px", 0, colW) { Location = new Point(padX + colStep * 2, ay) };
            sPad.ValueChanged += v => { _cfg.Padding = (int)v; _overlay?.UpdateConfig(_cfg); };
            sPad.ValueCommitted += _ => SaveAndApply();
            aCtrls.AddRange([sWave, sGap, sPad]);
            ay += 54;

            var sMargin = new WonderSlider("Edge Margin", 0, 32, _cfg.EdgeMargin, " px", 0, halfW) { Location = new Point(padX, ay) };
            sMargin.ValueChanged += v => { _cfg.EdgeMargin = (int)v; _overlay?.UpdateConfig(_cfg); };
            sMargin.ValueCommitted += _ => SaveAndApply();

            var sRad = new WonderSlider("Corner Radius", 0, 36, _cfg.CornerRadius, " px", 0, halfW) { Location = new Point(padX + halfW + 12, ay) };
            sRad.ValueChanged += v => { _cfg.CornerRadius = (int)v; _overlay?.UpdateConfig(_cfg); };
            sRad.ValueCommitted += _ => SaveAndApply();
            aCtrls.AddRange([sMargin, sRad]);
            ay += 54;

            var cAnim = new WonderCard("macOS Wave Animation & Geometry", cw, ay + 8);
            cAnim.Controls.AddRange([.. aCtrls]);
            cards.Add(cAnim);

            // Card 3: Style, Indicators & Icon Filter
            var sCtrls = new List<Control>();
            int sy = 46;

            var tStart = new WonderToggle("Start Button", _cfg.ShowStartButton, colW) { Location = new Point(padX, sy) };
            tStart.Toggled += v => { _cfg.ShowStartButton = v; SaveAndApply(); };
            var tCustomStart = new WonderToggle("Custom Start Menu", _cfg.UseCustomStartMenu, colW) { Location = new Point(padX + colStep, sy) };
            tCustomStart.Toggled += v => { _cfg.UseCustomStartMenu = v; SaveAndApply(); };
            var tRun = new WonderToggle("Running Apps", _cfg.ShowRunningApps, colW) { Location = new Point(padX + colStep * 2, sy) };
            tRun.Toggled += v => { _cfg.ShowRunningApps = v; SaveAndApply(); };
            sCtrls.AddRange([tStart, tCustomStart, tRun]);
            sy += 36;

            var tTip = new WonderToggle("Window Previews", _cfg.ShowTooltips, colW) { Location = new Point(padX, sy) };
            tTip.Toggled += v => { _cfg.ShowTooltips = v; SaveAndApply(); };
            var tDots = new WonderToggle("Running Dots", _cfg.ShowRunningDots, colW) { Location = new Point(padX + colStep, sy) };
            tDots.Toggled += v => { _cfg.ShowRunningDots = v; SaveAndApply(); };
            var tCnt = new WonderToggle("Instance Counter", _cfg.ShowInstanceCounter, colW) { Location = new Point(padX + colStep * 2, sy) };
            tCnt.Toggled += v => { _cfg.ShowInstanceCounter = v; SaveAndApply(); };
            sCtrls.AddRange([tTip, tDots, tCnt]);
            sy += 36;

            var tSep = new WonderToggle("Divider Between Pinned & Running Apps", _cfg.SeparateRunningApps, innerW) { Location = new Point(padX, sy) };
            tSep.Toggled += v => { _cfg.SeparateRunningApps = v; SaveAndApply(); };
            sCtrls.Add(tSep);
            sy += 40;

            sCtrls.Add(MakeFieldLabel("Icon Color Filter", padX, sy));
            sy += 18;
            var pFilt = new WonderPillSelector(["Normal", "Monochrome", "Accent Tint"], _cfg.IconFilter, innerW, 32) { Location = new Point(padX, sy) };
            pFilt.SelectionChanged += v => { _cfg.IconFilter = v; SaveAndApply(); };
            sCtrls.Add(pFilt);
            sy += 42;

            var sBgOp = new WonderSlider("Glass Opacity", 40, 250, _cfg.BgOpacity, "", 0, halfW) { Location = new Point(padX, sy) };
            sBgOp.ValueChanged += v => { _cfg.BgOpacity = (int)v; _overlay?.UpdateConfig(_cfg); };
            sBgOp.ValueCommitted += _ => SaveAndApply();

            var sBr = new WonderSlider("Icon Brightness", 60, 130, _cfg.IconBrightness, "%", 0, halfW) { Location = new Point(padX + halfW + 12, sy) };
            sBr.ValueChanged += v => { _cfg.IconBrightness = (int)v; _overlay?.UpdateConfig(_cfg); };
            sBr.ValueCommitted += _ => SaveAndApply();
            sCtrls.AddRange([sBgOp, sBr]);
            sy += 54;

            int chipW = (innerW - 24) / 3;
            int chipStep = chipW + 12;
            var chBg = new WonderColorChip("Glass Bg", _cfg.BgColor, chipW) { Location = new Point(padX, sy) };
            chBg.ColorPicked += h => { _cfg.BgColor = h; SaveAndApply(); };
            var chBd = new WonderColorChip("Border", _cfg.BorderColor, chipW) { Location = new Point(padX + chipStep, sy) };
            chBd.ColorPicked += h => { _cfg.BorderColor = h; SaveAndApply(); };
            var chAc = new WonderColorChip("Accent", _cfg.AccentColor, chipW) { Location = new Point(padX + chipStep * 2, sy) };
            chAc.ColorPicked += h => { _cfg.AccentColor = h; SaveAndApply(); };
            sCtrls.AddRange([chBg, chBd, chAc]);
            sy += 46;

            var cStyle = new WonderCard("Glass Style & Indicators", cw, sy + 8);
            cStyle.Controls.AddRange([.. sCtrls]);
            cards.Add(cStyle);

            // Card 4: Pinned Apps Manager
            var mCtrls = new List<Control>();
            int my = 46;
            var btnAddPin = new WonderButton("+ Pin App...", 130, 32, primary: true) { Location = new Point(padX, my) };
            btnAddPin.Click += (_, _) =>
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select App or Shortcut to Pin",
                    Filter = "Apps & Shortcuts|*.exe;*.lnk|All Files|*.*",
                    DereferenceLinks = false
                };
                if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK)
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
                    SaveAndApply();
                    RebuildCards(true);
                }
            };

            var btnImportWin = new WonderButton("Import Windows Taskbar Pins", 216, 32) { Location = new Point(padX + 140, my) };
            btnImportWin.Click += (_, _) =>
            {
                var imported = DockWindowTracker.ImportWindowsTaskbarPins();
                foreach (var app in imported)
                {
                    if (!_cfg.PinnedApps.Any(p => p.TargetPath.Equals(app.TargetPath, StringComparison.OrdinalIgnoreCase)))
                        _cfg.PinnedApps.Add(app);
                }
                SaveAndApply();
                RebuildCards(true);
            };
            mCtrls.AddRange([btnAddPin, btnImportWin]);
            my += 42;

            for (int idx = 0; idx < _cfg.PinnedApps.Count; idx++)
            {
                int i = idx;
                var app = _cfg.PinnedApps[i];
                var row = new Panel { Location = new Point(padX, my), Size = new Size(innerW, 34), BackColor = WonderTheme.BgInput };
                row.Controls.Add(new Label
                {
                    Text = $"{app.Name}   ({app.ProcessName})",
                    Location = new Point(10, 8),
                    Size = new Size(innerW - 170, 18),
                    ForeColor = WonderTheme.TextMain,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });

                var bUp = new WonderButton("↑", 32, 26) { Location = new Point(innerW - 150, 4) };
                bUp.Click += (_, _) =>
                {
                    if (i > 0)
                    {
                        (_cfg.PinnedApps[i - 1], _cfg.PinnedApps[i]) = (_cfg.PinnedApps[i], _cfg.PinnedApps[i - 1]);
                        SaveAndApply();
                        RebuildCards(true);
                    }
                };
                var bDn = new WonderButton("↓", 32, 26) { Location = new Point(innerW - 112, 4) };
                bDn.Click += (_, _) =>
                {
                    if (i + 1 < _cfg.PinnedApps.Count)
                    {
                        (_cfg.PinnedApps[i + 1], _cfg.PinnedApps[i]) = (_cfg.PinnedApps[i], _cfg.PinnedApps[i + 1]);
                        SaveAndApply();
                        RebuildCards(true);
                    }
                };
                var bRm = new WonderButton("Remove", 70, 26, danger: true) { Location = new Point(innerW - 74, 4) };
                bRm.Click += (_, _) =>
                {
                    _cfg.PinnedApps.RemoveAt(i);
                    SaveAndApply();
                    RebuildCards(true);
                };
                row.Controls.AddRange([bUp, bDn, bRm]);
                mCtrls.Add(row);
                my += 38;
            }

            if (_cfg.PinnedApps.Count == 0)
            {
                mCtrls.Add(new Label
                {
                    Text = "No pinned apps yet. Right-click any running app on the dock or click '+ Pin App...'",
                    Location = new Point(padX, my + 4),
                    Size = new Size(innerW, 20),
                    ForeColor = WonderTheme.TextMuted,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });
                my += 28;
            }

            var cPins = new WonderCard("Pinned Applications", cw, my + 10);
            cPins.Controls.AddRange([.. mCtrls]);
            cards.Add(cPins);

            scroll.SetContent(cards, gap: 12, preserveScroll: preserveScroll);
        }

        RebuildCards(false);
        return scroll;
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
                _cfg = JsonSerializer.Deserialize<WonderDockConfig>(File.ReadAllText(_cfgPath)) ?? DockPresets.All["Wonder Emerald"]();
            _cfg.PinnedApps ??= [];
        }
        catch { _cfg = DockPresets.All["Wonder Emerald"](); }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }
}
