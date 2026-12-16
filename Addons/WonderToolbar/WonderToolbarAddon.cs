using System.Drawing;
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
    private ToolbarSystemMonitor? _monitor;
    private readonly List<ToolbarOverlayForm> _overlays = [];

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_toolbar.json");
        LoadConfig();
    }

    public void Start()
    {
        if (IsRunning) return;
        _monitor = new ToolbarSystemMonitor();
        SpawnMonitorBars();
    }

    private void SpawnMonitorBars()
    {
        CloseOverlaysOnly();
        if (_monitor == null) return;
        var screens = _cfg.ShowOnAllMonitors ? Screen.AllScreens : [Screen.PrimaryScreen!];
        for (int i = 0; i < screens.Length; i++)
        {
            var ov = new ToolbarOverlayForm(_cfg, _monitor, screens[i], isPrimaryHost: i == 0, onOpenSettings: () => _host?.OpenDashboard(Id));
            _overlays.Add(ov);
            ov.Show();
        }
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
        if (respawnMonitors || _overlays.Count != (_cfg.ShowOnAllMonitors ? Screen.AllScreens.Length : 1))
            SpawnMonitorBars();
        else
            foreach (var ov in _overlays) ov.UpdateConfig(_cfg);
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
            var cHdr = new WonderCard("", cw, 92);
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
                Size = new Size(innerW - 110, 44),
                ForeColor = WonderTheme.TextMuted,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            });
            var btnReset = new WonderButton("Reset", 86, 30, danger: true) { Location = new Point(cw - padX - 86, 14) };
            btnReset.Click += (_, _) => { ResetDefaults(); RebuildCards(true); };
            cHdr.Controls.Add(btnReset);
            cards.Add(cHdr);

            // Card 1: Presets, Monitors & Placement
            var pCtrls = new List<Control>();
            int py = 46;

            pCtrls.Add(MakeFieldLabel("Visual Preset", padX, py));
            py += 18;
            var presetNames = ToolbarPresets.All.Keys.ToArray();
            string curPre = presetNames.Contains(_cfg.PresetName, StringComparer.OrdinalIgnoreCase) ? _cfg.PresetName : presetNames[0];
            var ddPre = new WonderDropdown(presetNames, curPre, innerW, 34) { Location = new Point(padX, py) };
            ddPre.SelectionChanged += name =>
            {
                if (ToolbarPresets.All.TryGetValue(name, out var factory))
                {
                    _cfg = factory();
                    SaveAndApply(respawnMonitors: true);
                    RebuildCards(true);
                }
            };
            pCtrls.Add(ddPre);
            py += 44;

            pCtrls.Add(MakeFieldLabel("Screen Edge", padX, py));
            pCtrls.Add(MakeFieldLabel("Bar Layout Style", padX + halfW + 12, py));
            py += 18;
            var pPos = new WonderPillSelector(["Top", "Bottom"], _cfg.Position, halfW, 32) { Location = new Point(padX, py) };
            pPos.SelectionChanged += v => { _cfg.Position = v; SaveAndApply(); };
            var pStyle = new WonderPillSelector(["Full Bar", "Floating Bar", "Floating Pills"], _cfg.BarStyle, halfW, 32) { Location = new Point(padX + halfW + 12, py) };
            pStyle.SelectionChanged += v => { _cfg.BarStyle = v; SaveAndApply(); };
            pCtrls.AddRange([pPos, pStyle]);
            py += 42;

            pCtrls.Add(MakeFieldLabel("Auto-Hide Behavior", padX, py));
            pCtrls.Add(MakeFieldLabel("Workspaces Style", padX + halfW + 12, py));
            py += 18;
            var pHide = new WonderPillSelector(["Never", "OnOverlap", "Always"], _cfg.HideMode, halfW, 32) { Location = new Point(padX, py) };
            pHide.SelectionChanged += v => { _cfg.HideMode = v; SaveAndApply(); };
            var pWs = new WonderPillSelector(["Numbered", "Dotted", "Named"], _cfg.WorkspaceStyle, halfW, 32) { Location = new Point(padX + halfW + 12, py) };
            pWs.SelectionChanged += v => { _cfg.WorkspaceStyle = v; SaveAndApply(); };
            pCtrls.AddRange([pHide, pWs]);
            py += 42;

            var tAllMon = new WonderToggle("Show on All Monitors", _cfg.ShowOnAllMonitors, halfW) { Location = new Point(padX, py) };
            tAllMon.Toggled += v => { _cfg.ShowOnAllMonitors = v; SaveAndApply(respawnMonitors: true); };
            var tTips = new WonderToggle("Rich Bar Hover Tooltips", _cfg.ShowTooltips, halfW) { Location = new Point(padX + halfW + 12, py) };
            tTips.Toggled += v => { _cfg.ShowTooltips = v; SaveAndApply(); };
            pCtrls.AddRange([tAllMon, tTips]);
            py += 38;

            var sShow = new WonderSlider("Reveal Delay", 0, 500, _cfg.DelayToShowMs, " ms", 0, halfW) { Location = new Point(padX, py) };
            sShow.ValueChanged += v => _cfg.DelayToShowMs = (int)v;
            sShow.ValueCommitted += _ => SaveAndApply();
            var sHide = new WonderSlider("Hide Delay", 150, 2500, _cfg.DelayToHideMs, " ms", 0, halfW) { Location = new Point(padX + halfW + 12, py) };
            sHide.ValueChanged += v => _cfg.DelayToHideMs = (int)v;
            sHide.ValueCommitted += _ => SaveAndApply();
            pCtrls.AddRange([sShow, sHide]);
            py += 54;

            var cPlace = new WonderCard("Presets, Monitors & Behavior", cw, py + 8);
            cPlace.Controls.AddRange([.. pCtrls]);
            cards.Add(cPlace);

            // Card 2: Geometry & Clock Format
            var gCtrls = new List<Control>();
            int gy = 46;

            var sHeight = new WonderSlider("Bar Height", 20, 40, _cfg.BarHeight, " px", 0, colW) { Location = new Point(padX, gy) };
            sHeight.ValueChanged += v => { _cfg.BarHeight = (int)v; foreach (var o in _overlays) o.UpdateConfig(_cfg); };
            sHeight.ValueCommitted += _ => SaveAndApply();
            var sFont = new WonderSlider("Font Size", 10f, 15f, _cfg.FontSize, " px", 1, colW) { Location = new Point(padX + colStep, gy) };
            sFont.ValueChanged += v => { _cfg.FontSize = v; foreach (var o in _overlays) o.UpdateConfig(_cfg); };
            sFont.ValueCommitted += _ => SaveAndApply();
            var sMargin = new WonderSlider("Edge Margin", 0, 20, _cfg.EdgeMargin, " px", 0, colW) { Location = new Point(padX + colStep * 2, gy) };
            sMargin.ValueChanged += v => { _cfg.EdgeMargin = (int)v; foreach (var o in _overlays) o.UpdateConfig(_cfg); };
            sMargin.ValueCommitted += _ => SaveAndApply();
            gCtrls.AddRange([sHeight, sFont, sMargin]);
            gy += 54;

            var sPad = new WonderSlider("Side Padding", 4, 20, _cfg.SidePadding, " px", 0, halfW) { Location = new Point(padX, gy) };
            sPad.ValueChanged += v => { _cfg.SidePadding = (int)v; foreach (var o in _overlays) o.UpdateConfig(_cfg); };
            sPad.ValueCommitted += _ => SaveAndApply();
            var sRad = new WonderSlider("Corner Radius", 0, 18, _cfg.CornerRadius, " px", 0, halfW) { Location = new Point(padX + halfW + 12, gy) };
            sRad.ValueChanged += v => { _cfg.CornerRadius = (int)v; foreach (var o in _overlays) o.UpdateConfig(_cfg); };
            sRad.ValueCommitted += _ => SaveAndApply();
            gCtrls.AddRange([sPad, sRad]);
            gy += 54;

            gCtrls.Add(MakeFieldLabel("Font Family", padX, gy));
            gCtrls.Add(MakeFieldLabel("Date & Clock Format", padX + halfW + 12, gy));
            gy += 18;
            string curFont = ToolbarFonts.Options.Contains(_cfg.FontFamily, StringComparer.OrdinalIgnoreCase) ? _cfg.FontFamily : ToolbarFonts.Options[0];
            var ddFont = new WonderDropdown(ToolbarFonts.Options, curFont, halfW, 34) { Location = new Point(padX, gy) };
            ddFont.SelectionChanged += v => { _cfg.FontFamily = v; SaveAndApply(); };
            string curFmt = DateFormatOptions.Contains(_cfg.DateFormat) ? _cfg.DateFormat : DateFormatOptions[0];
            var ddFmt = new WonderDropdown(DateFormatOptions, curFmt, halfW, 34) { Location = new Point(padX + halfW + 12, gy) };
            ddFmt.SelectionChanged += v => { _cfg.DateFormat = v; SaveAndApply(); };
            gCtrls.AddRange([ddFont, ddFmt]);
            gy += 44;

            var cGeom = new WonderCard("Geometry, Font & Clock Format", cw, gy + 8);
            cGeom.Controls.AddRange([.. gCtrls]);
            cards.Add(cGeom);

            // Card 3: Surface & Colors
            var sCtrls = new List<Control>();
            int sy = 46;

            var sBgOp = new WonderSlider("Background Opacity", 50, 252, _cfg.BgOpacity, "", 0, halfW) { Location = new Point(padX, sy) };
            sBgOp.ValueChanged += v => { _cfg.BgOpacity = (int)v; foreach (var o in _overlays) o.UpdateConfig(_cfg); };
            sBgOp.ValueCommitted += _ => SaveAndApply();
            var sBdOp = new WonderSlider("Border Opacity", 0, 240, _cfg.BorderOpacity, "", 0, halfW) { Location = new Point(padX + halfW + 12, sy) };
            sBdOp.ValueChanged += v => { _cfg.BorderOpacity = (int)v; foreach (var o in _overlays) o.UpdateConfig(_cfg); };
            sBdOp.ValueCommitted += _ => SaveAndApply();
            sCtrls.AddRange([sBgOp, sBdOp]);
            sy += 54;

            var chBg = new WonderColorChip("Surface Bg", _cfg.BgColor, colW) { Location = new Point(padX, sy) };
            chBg.ColorPicked += h => { _cfg.BgColor = h; SaveAndApply(); };
            var chBd = new WonderColorChip("Border", _cfg.BorderColor, colW) { Location = new Point(padX + colStep, sy) };
            chBd.ColorPicked += h => { _cfg.BorderColor = h; SaveAndApply(); };
            var chAc = new WonderColorChip("Accent", _cfg.AccentColor, colW) { Location = new Point(padX + colStep * 2, sy) };
            chAc.ColorPicked += h => { _cfg.AccentColor = h; SaveAndApply(); };
            sCtrls.AddRange([chBg, chBd, chAc]);
            sy += 44;

            var chTx = new WonderColorChip("Text", _cfg.TextColor, halfW) { Location = new Point(padX, sy) };
            chTx.ColorPicked += h => { _cfg.TextColor = h; SaveAndApply(); };
            var chMu = new WonderColorChip("Muted / Icons", _cfg.MutedColor, halfW) { Location = new Point(padX + halfW + 12, sy) };
            chMu.ColorPicked += h => { _cfg.MutedColor = h; SaveAndApply(); };
            sCtrls.AddRange([chTx, chMu]);
            sy += 46;

            var cStyle = new WonderCard("Surface & Colors", cw, sy + 8);
            cStyle.Controls.AddRange([.. sCtrls]);
            cards.Add(cStyle);

            // Card 4: Reorderable 3-Zone Module Builder
            var mCtrls = new List<Control>();
            int my = 46;

            string[] addOptions = ToolbarModuleCatalog.All.Select(x => x.Label).ToArray();
            string selectedToAdd = addOptions[0];
            var ddAdd = new WonderDropdown(addOptions, selectedToAdd, innerW - 220, 32) { Location = new Point(padX, my) };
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
                RebuildCards(true);
            }

            var bAddL = new WonderButton("+ Left", 66, 32, primary: true) { Location = new Point(padX + innerW - 210, my) };
            bAddL.Click += (_, _) => AddSelectedTo(_cfg.LeftModules);
            var bAddC = new WonderButton("+ Center", 72, 32) { Location = new Point(padX + innerW - 140, my) };
            bAddC.Click += (_, _) => AddSelectedTo(_cfg.CenterModules);
            var bAddR = new WonderButton("+ Right", 66, 32) { Location = new Point(padX + innerW - 66, my) };
            bAddR.Click += (_, _) => AddSelectedTo(_cfg.RightModules);
            mCtrls.AddRange([ddAdd, bAddL, bAddC, bAddR]);
            my += 44;

            void RenderZoneEditor(string title, List<string> zone)
            {
                mCtrls.Add(MakeSectionHeader(title, padX, my));
                my += 20;
                if (zone.Count == 0)
                {
                    mCtrls.Add(new Label { Text = "No modules in this zone.", Location = new Point(padX, my), AutoSize = true, ForeColor = WonderTheme.TextMuted, BackColor = Color.Transparent, Font = WonderTheme.FontSmall });
                    my += 24;
                    return;
                }

                for (int idx = 0; idx < zone.Count; idx++)
                {
                    int i = idx;
                    string modId = zone[i];
                    var row = new Panel { Location = new Point(padX, my), Size = new Size(innerW, 30), BackColor = WonderTheme.BgInput };
                    row.Controls.Add(new Label
                    {
                        Text = ToolbarModuleCatalog.GetLabel(modId),
                        Location = new Point(10, 6),
                        Size = new Size(innerW - 160, 18),
                        ForeColor = WonderTheme.TextMain,
                        BackColor = Color.Transparent,
                        Font = WonderTheme.FontSmall
                    });

                    var bUp = new WonderButton("↑", 28, 22) { Location = new Point(innerW - 140, 4) };
                    bUp.Click += (_, _) => { if (i > 0) { (zone[i - 1], zone[i]) = (zone[i], zone[i - 1]); SaveAndApply(); RebuildCards(true); } };
                    var bDn = new WonderButton("↓", 28, 22) { Location = new Point(innerW - 108, 4) };
                    bDn.Click += (_, _) => { if (i + 1 < zone.Count) { (zone[i + 1], zone[i]) = (zone[i], zone[i + 1]); SaveAndApply(); RebuildCards(true); } };
                    var bRm = new WonderButton("Remove", 68, 22, danger: true) { Location = new Point(innerW - 74, 4) };
                    bRm.Click += (_, _) => { zone.RemoveAt(i); SaveAndApply(); RebuildCards(true); };
                    row.Controls.AddRange([bUp, bDn, bRm]);
                    mCtrls.Add(row);
                    my += 34;
                }
                my += 8;
            }

            RenderZoneEditor("LEFT ZONE", _cfg.LeftModules);
            RenderZoneEditor("CENTER ZONE", _cfg.CenterModules);
            RenderZoneEditor("RIGHT ZONE", _cfg.RightModules);

            var cMods = new WonderCard("Reorderable 3-Zone Modules", cw, my + 8);
            cMods.Controls.AddRange([.. mCtrls]);
            cards.Add(cMods);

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
}
