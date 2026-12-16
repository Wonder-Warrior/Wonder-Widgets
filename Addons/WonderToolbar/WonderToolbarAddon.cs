using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

public sealed class WonderToolbarAddon : IWidgetAddon
{
    public string Id => "wonder-toolbar";
    public string Name => "Fancy Toolbar";
    public string Description => "Modular 3-zone top or bottom status bar with custom telemetry & calendar flyouts, inline audio/media controls, smooth VSync glass UI, and power menu.";
    public string Version => "1.1";
    public string IconGlyph => "▬";
    public bool EnabledByDefault => false;
    public bool IsRunning => _overlay != null && !_overlay.IsDisposed;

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
    private ToolbarOverlayForm? _overlay;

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
        _overlay = new ToolbarOverlayForm(_cfg, _monitor, onOpenSettings: () => _host?.OpenDashboard(Id));
        _overlay.Show();
    }

    public void Stop()
    {
        ToolbarNativeControls.RestoreNightWarmth();
        if (_overlay != null)
        {
            var ov = _overlay;
            _overlay = null;
            try { ov.Close(); } catch { }
            try { ov.Dispose(); } catch { }
        }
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
            var presetNames = ToolbarPresets.All.Keys.ToArray();
            string curPre = presetNames.Contains(_cfg.PresetName, StringComparer.OrdinalIgnoreCase) ? _cfg.PresetName : presetNames[0];
            var ddPre = new WonderDropdown(presetNames, curPre, innerW, 34) { Location = new Point(padX, py) };
            ddPre.SelectionChanged += name =>
            {
                if (ToolbarPresets.All.TryGetValue(name, out var factory))
                {
                    _cfg = factory();
                    SaveAndApply();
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

            var cPlace = new WonderCard("Presets & Placement", cw, py + 8);
            cPlace.Controls.AddRange([.. pCtrls]);
            cards.Add(cPlace);

            // Card 2: Geometry & Clock Format
            var gCtrls = new List<Control>();
            int gy = 46;

            var sHeight = new WonderSlider("Bar Height", 24, 40, _cfg.BarHeight, " px", 0, colW) { Location = new Point(padX, gy) };
            sHeight.ValueChanged += v => { _cfg.BarHeight = (int)v; _overlay?.UpdateConfig(_cfg); };
            sHeight.ValueCommitted += _ => SaveAndApply();

            var sFont = new WonderSlider("Font Size", 10f, 15f, _cfg.FontSize, " px", 1, colW) { Location = new Point(padX + colStep, gy) };
            sFont.ValueChanged += v => { _cfg.FontSize = v; _overlay?.UpdateConfig(_cfg); };
            sFont.ValueCommitted += _ => SaveAndApply();

            var sMargin = new WonderSlider("Edge Margin", 0, 24, _cfg.EdgeMargin, " px", 0, colW) { Location = new Point(padX + colStep * 2, gy) };
            sMargin.ValueChanged += v => { _cfg.EdgeMargin = (int)v; _overlay?.UpdateConfig(_cfg); };
            sMargin.ValueCommitted += _ => SaveAndApply();
            gCtrls.AddRange([sHeight, sFont, sMargin]);
            gy += 54;

            var sPad = new WonderSlider("Side Padding", 4, 24, _cfg.SidePadding, " px", 0, halfW) { Location = new Point(padX, gy) };
            sPad.ValueChanged += v => { _cfg.SidePadding = (int)v; _overlay?.UpdateConfig(_cfg); };
            sPad.ValueCommitted += _ => SaveAndApply();

            var sRad = new WonderSlider("Corner Radius", 0, 22, _cfg.CornerRadius, " px", 0, halfW) { Location = new Point(padX + halfW + 12, gy) };
            sRad.ValueChanged += v => { _cfg.CornerRadius = (int)v; _overlay?.UpdateConfig(_cfg); };
            sRad.ValueCommitted += _ => SaveAndApply();
            gCtrls.AddRange([sPad, sRad]);
            gy += 54;

            gCtrls.Add(MakeFieldLabel("Date & Clock Format", padX, gy));
            gy += 18;
            string curFmt = DateFormatOptions.Contains(_cfg.DateFormat) ? _cfg.DateFormat : DateFormatOptions[0];
            var ddFmt = new WonderDropdown(DateFormatOptions, curFmt, innerW, 34) { Location = new Point(padX, gy) };
            ddFmt.SelectionChanged += v => { _cfg.DateFormat = v; SaveAndApply(); };
            gCtrls.Add(ddFmt);
            gy += 44;

            var cGeom = new WonderCard("Geometry & Clock Format", cw, gy + 8);
            cGeom.Controls.AddRange([.. gCtrls]);
            cards.Add(cGeom);

            // Card 3: Glass Style & Colors
            var sCtrls = new List<Control>();
            int sy = 46;

            var sBgOp = new WonderSlider("Glass Opacity", 50, 252, _cfg.BgOpacity, "", 0, halfW) { Location = new Point(padX, sy) };
            sBgOp.ValueChanged += v => { _cfg.BgOpacity = (int)v; _overlay?.UpdateConfig(_cfg); };
            sBgOp.ValueCommitted += _ => SaveAndApply();

            var sBdOp = new WonderSlider("Border Opacity", 0, 240, _cfg.BorderOpacity, "", 0, halfW) { Location = new Point(padX + halfW + 12, sy) };
            sBdOp.ValueChanged += v => { _cfg.BorderOpacity = (int)v; _overlay?.UpdateConfig(_cfg); };
            sBdOp.ValueCommitted += _ => SaveAndApply();
            sCtrls.AddRange([sBgOp, sBdOp]);
            sy += 54;

            var chBg = new WonderColorChip("Glass Bg", _cfg.BgColor, colW) { Location = new Point(padX, sy) };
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

            var cStyle = new WonderCard("Glass Style & Colors", cw, sy + 8);
            cStyle.Controls.AddRange([.. sCtrls]);
            cards.Add(cStyle);

            // Card 4: 3-Zone Modules
            var mCtrls = new List<Control>();
            int my = 46;

            mCtrls.Add(MakeSectionHeader("LEFT ZONE", padX, my));
            my += 20;
            var tUser = new WonderToggle("User Menu", _cfg.ShowUserMenu, colW) { Location = new Point(padX, my) };
            tUser.Toggled += v => { _cfg.ShowUserMenu = v; SaveAndApply(); };
            var tCpu = new WonderToggle("CPU Usage", _cfg.ShowCpuUsage, colW) { Location = new Point(padX + colStep, my) };
            tCpu.Toggled += v => { _cfg.ShowCpuUsage = v; SaveAndApply(); };
            var tRam = new WonderToggle("RAM Usage", _cfg.ShowRamUsage, colW) { Location = new Point(padX + colStep * 2, my) };
            tRam.Toggled += v => { _cfg.ShowRamUsage = v; SaveAndApply(); };
            mCtrls.AddRange([tUser, tCpu, tRam]);
            my += 36;

            var tApp = new WonderToggle("Focused App", _cfg.ShowActiveApp, halfW) { Location = new Point(padX, my) };
            tApp.Toggled += v => { _cfg.ShowActiveApp = v; SaveAndApply(); };
            var tNetSpd = new WonderToggle("Live Net Speed", _cfg.ShowNetSpeed, halfW) { Location = new Point(padX + halfW + 12, my) };
            tNetSpd.Toggled += v => { _cfg.ShowNetSpeed = v; SaveAndApply(); };
            mCtrls.AddRange([tApp, tNetSpd]);
            my += 42;

            mCtrls.Add(MakeSectionHeader("CENTER ZONE", padX, my));
            my += 20;
            var tMedia = new WonderToggle("Inline Media Player", _cfg.ShowMediaPill, colW) { Location = new Point(padX, my) };
            tMedia.Toggled += v => { _cfg.ShowMediaPill = v; SaveAndApply(); };
            var tClock = new WonderToggle("Date & Clock", _cfg.ShowDateTime, colW) { Location = new Point(padX + colStep, my) };
            tClock.Toggled += v => { _cfg.ShowDateTime = v; SaveAndApply(); };
            var tCtrClk = new WonderToggle("Clock in Center", _cfg.CenterClock, colW) { Location = new Point(padX + colStep * 2, my) };
            tCtrClk.Toggled += v => { _cfg.CenterClock = v; SaveAndApply(); };
            mCtrls.AddRange([tMedia, tClock, tCtrClk]);
            my += 42;

            mCtrls.Add(MakeSectionHeader("RIGHT ZONE", padX, my));
            my += 20;
            var tNet = new WonderToggle("Network Status", _cfg.ShowNetwork, colW) { Location = new Point(padX, my) };
            tNet.Toggled += v => { _cfg.ShowNetwork = v; SaveAndApply(); };
            var tBt = new WonderToggle("Bluetooth", _cfg.ShowBluetooth, colW) { Location = new Point(padX + colStep, my) };
            tBt.Toggled += v => { _cfg.ShowBluetooth = v; SaveAndApply(); };
            var tVol = new WonderToggle("Volume (Scroll)", _cfg.ShowVolume, colW) { Location = new Point(padX + colStep * 2, my) };
            tVol.Toggled += v => { _cfg.ShowVolume = v; SaveAndApply(); };
            mCtrls.AddRange([tNet, tBt, tVol]);
            my += 36;

            var tBat = new WonderToggle("Battery", _cfg.ShowBattery, colW) { Location = new Point(padX, my) };
            tBat.Toggled += v => { _cfg.ShowBattery = v; SaveAndApply(); };
            var tQs = new WonderToggle("Quick Settings", _cfg.ShowQuickSettings, colW) { Location = new Point(padX + colStep, my) };
            tQs.Toggled += v => { _cfg.ShowQuickSettings = v; SaveAndApply(); };
            var tNotif = new WonderToggle("Notifications", _cfg.ShowNotifications, colW) { Location = new Point(padX + colStep * 2, my) };
            tNotif.Toggled += v => { _cfg.ShowNotifications = v; SaveAndApply(); };
            mCtrls.AddRange([tBat, tQs, tNotif]);
            my += 36;

            var tPow = new WonderToggle("Power Menu Button", _cfg.ShowPowerButton, halfW) { Location = new Point(padX, my) };
            tPow.Toggled += v => { _cfg.ShowPowerButton = v; SaveAndApply(); };
            mCtrls.Add(tPow);
            my += 38;

            var cMods = new WonderCard("Toolbar Modules (Left / Center / Right)", cw, my + 8);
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
        }
        catch { _cfg = ToolbarPresets.All["Wonder Emerald"](); }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }
}
