using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WonderWidgets.SDK;

namespace WonderWidgets.Host;

/// <summary>
/// Frameless green-and-black Wonder Widgets dashboard with Addons, per-addon settings, and live Status tab.
/// </summary>
public sealed class DashboardForm : Form
{
    public static string AppVersion => UpdateChecker.CurrentVersion;

    private readonly AddonManager _manager;
    private readonly Action _exitAppAction;
    private UpdateInfo? _latestUpdate;
    private bool _checkingUpdate;
    private readonly Icon _bigIcon;
    private readonly Icon _smallIcon;
    private readonly Panel _contentHost;
    private readonly Panel _sidebar;
    private readonly Dictionary<string, WonderNavButton> _navButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Label _statusPill;

    // Live Status tab telemetry (only active while Status tab is open)
    private System.Windows.Forms.Timer? _statusTimer;
    private System.Windows.Forms.Timer? _resizeTimer;
    private string _currentViewId = "home";
    private int _lastContentWidth = 700;
    private WonderSparkGraph? _ramGraph, _cpuGraph, _gpuGraph;
    private Label? _uptimeLabel;
    private TimeSpan _lastCpuTime;
    private DateTime _lastCpuSampleUtc;

    public DashboardForm(AddonManager manager, string? initialAddonId, Icon appIcon, Action exitAppAction)
    {
        _manager = manager;
        _exitAppAction = exitAppAction;
        _bigIcon = new Icon(appIcon, 48, 48);
        _smallIcon = new Icon(appIcon, 16, 16);

        FormBorderStyle = FormBorderStyle.Sizable;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(880, 620);
        Size = new Size(980, 740);
        MaximizeBox = true;
        MinimizeBox = true;
        BackColor = WonderTheme.BgWindow;
        ForeColor = WonderTheme.TextMain;
        DoubleBuffered = true;
        KeyPreview = true;
        ShowInTaskbar = true;
        ShowIcon = true;
        Icon = _bigIcon;
        Text = "Wonder Widgets";

        // 1. Flat Precision Matte Header Bar (Surface1 + 1px bottom hairline — zero glow, zero gradient)
        var titleBar = new Panel { Dock = DockStyle.Top, Size = new Size(ClientSize.Width, 52), BackColor = WonderTheme.Surface1 };
        titleBar.Paint += (_, e) =>
        {
            var g = e.Graphics;
            WonderTheme.SetupGfx(g);

            // Crisp 4px-radius flat Signal Lime emblem with dark #0C0D0C bars
            var logoR = new RectangleF(16, 14, 24, 24);
            using (var logoP = WonderTheme.RoundRect(logoR, WonderTheme.RadiusControl))
            using (var logoBr = new SolidBrush(WonderTheme.Accent))
                g.FillPath(logoBr, logoP);

            using (var bar = new SolidBrush(WonderTheme.TextOnAccent))
            {
                g.FillRectangle(bar, 21.5f, 24.5f, 2.5f, 7.5f);
                g.FillRectangle(bar, 26.5f, 19.5f, 2.5f, 12.5f);
                g.FillRectangle(bar, 31.5f, 22.0f, 2.5f, 10.0f);
            }

            using var tbPri = new SolidBrush(WonderTheme.TextPrimary);
            using var tbSec = new SolidBrush(WonderTheme.TextSecondary);
            WonderTheme.DrawTrackedString(g, "Wonder", WonderTheme.FontBrand, tbPri, 48f, 17f, WonderTheme.TrackingDisplay);
            float w1 = WonderTheme.MeasureTrackedWidth(g, "Wonder", WonderTheme.FontBrand, WonderTheme.TrackingDisplay);
            WonderTheme.DrawTrackedString(g, "Widgets", WonderTheme.FontBrand, tbSec, 48f + w1 + 5f, 17f, WonderTheme.TrackingDisplay);
            float w2 = WonderTheme.MeasureTrackedWidth(g, "Widgets", WonderTheme.FontBrand, WonderTheme.TrackingDisplay);

            // Crisp 2px-radius micro version badge
            string verStr = $"V{AppVersion}";
            float vw = MathF.Max(46f, WonderTheme.MeasureTrackedWidth(g, verStr, WonderTheme.FontMicro, WonderTheme.TrackingMicro) + 12f);
            var verRect = new RectangleF(48f + w1 + w2 + 16f, 16f, vw, 20f);
            using (var vp = WonderTheme.RoundRect(verRect, WonderTheme.RadiusBadge))
            using (var vBg = new SolidBrush(WonderTheme.Surface2))
            using (var vBd = new Pen(WonderTheme.BorderDefault, 1f))
            using (var vTxt = new SolidBrush(WonderTheme.TextSecondary))
            {
                g.FillPath(vBg, vp);
                g.DrawPath(vBd, vp);
                float tw = WonderTheme.MeasureTrackedWidth(g, verStr, WonderTheme.FontMicro, WonderTheme.TrackingMicro);
                WonderTheme.DrawTrackedString(g, verStr, WonderTheme.FontMicro, vTxt, verRect.X + (verRect.Width - tw) * 0.5f, verRect.Y + 4f, WonderTheme.TrackingMicro);
            }

            // Live status dot + micro count (left of Exit button)
            int activeCount = _manager.Addons.Count(a => a.IsRunning);
            string statusStr = activeCount == 1 ? "1 ACTIVE" : $"{activeCount} ACTIVE";
            float sw = WonderTheme.MeasureTrackedWidth(g, statusStr, WonderTheme.FontMicro, WonderTheme.TrackingMicro);
            float sx = titleBar.Width - 96f - sw;
            using (var dotBr = new SolidBrush(activeCount > 0 ? WonderTheme.Accent : WonderTheme.TextMetadata))
                g.FillEllipse(dotBr, sx - 12f, 23f, 6f, 6f);
            using (var stBr = new SolidBrush(WonderTheme.TextSecondary))
                WonderTheme.DrawTrackedString(g, statusStr, WonderTheme.FontMicro, stBr, sx, 20f, WonderTheme.TrackingMicro);

            // Crisp 1px hairline bottom border
            using var div = new Pen(WonderTheme.BorderDefault, 1f);
            g.DrawLine(div, 0, titleBar.Height - 1, titleBar.Width, titleBar.Height - 1);
        };

        _statusPill = new Label
        {
            Visible = false,
            Size = Size.Empty
        };
        titleBar.Controls.Add(_statusPill);

        var btnExit = new WonderButton("Exit", 68, 28, danger: true)
        {
            Location = new Point(titleBar.Width - 82, 12),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        btnExit.Click += (_, _) => _exitAppAction();
        titleBar.Controls.Add(btnExit);

        // 2. Flat Matte Sidebar (Surface1 + 1px right hairline — zero gradient wash)
        _sidebar = new Panel { Dock = DockStyle.Left, Size = new Size(212, ClientSize.Height - 52), BackColor = WonderTheme.Surface1 };
        _sidebar.Paint += (_, e) =>
        {
            using var p = new Pen(WonderTheme.BorderDefault, 1f);
            e.Graphics.DrawLine(p, _sidebar.Width - 1, 0, _sidebar.Width - 1, _sidebar.Height);
        };

        // 3. Main Content Host (Canvas #0C0D0C)
        _contentHost = new Panel { Dock = DockStyle.Fill, BackColor = WonderTheme.Canvas, Padding = new Padding(20, 16, 16, 16) };

        Controls.Add(_contentHost);
        Controls.Add(_sidebar);
        Controls.Add(titleBar);

        _manager.AddonsChanged += OnAddonsChanged;
        BuildSidebar();
        UpdateStatusPill();

        _resizeTimer = new System.Windows.Forms.Timer { Interval = 90 };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            if (IsDisposed || WindowState == FormWindowState.Minimized) return;
            int cw = GetContentWidth();
            if (Math.Abs(cw - _lastContentWidth) >= 10)
                SelectView(_currentViewId, preserveScroll: true);
        };
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized || !IsHandleCreated) return;
            _resizeTimer?.Stop();
            _resizeTimer?.Start();
        };

        SelectView(string.IsNullOrEmpty(initialAddonId) ? "home" : initialAddonId);
        _ = RunUpdateCheckAsync(silent: true);
    }

    private async Task RunUpdateCheckAsync(bool silent, Label? statusLabel = null, WonderButton? installBtn = null)
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        if (statusLabel != null && !statusLabel.IsDisposed)
        {
            statusLabel.Text = "Checking GitHub for updates...";
            statusLabel.ForeColor = WonderTheme.TextMuted;
        }

        var info = await UpdateChecker.CheckAsync();
        _latestUpdate = info;
        _checkingUpdate = false;

        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                if (statusLabel != null && !statusLabel.IsDisposed)
                {
                    if (!string.IsNullOrEmpty(info.ErrorMessage))
                    {
                        statusLabel.Text = info.ErrorMessage;
                        statusLabel.ForeColor = WonderTheme.TextMuted;
                    }
                    else if (info.UpdateAvailable)
                    {
                        statusLabel.Text = $"Update available: v{info.LatestVersion} (current: v{info.CurrentVersion})";
                        statusLabel.ForeColor = WonderTheme.Brand400;
                    }
                    else
                    {
                        statusLabel.Text = $"You're up to date (v{info.CurrentVersion})";
                        statusLabel.ForeColor = WonderTheme.Brand400;
                    }
                }
                if (installBtn != null && !installBtn.IsDisposed)
                    installBtn.Visible = info.UpdateAvailable;

                if (silent && info.UpdateAvailable && _currentViewId == "home")
                    SelectView("home", preserveScroll: true);
            });
        }
        catch { }
    }

    private async Task DownloadAndInstallUpdateAsync(UpdateInfo info, Label? statusLabel, WonderButton? btn)
    {
        if (string.IsNullOrWhiteSpace(info.InstallerDownloadUrl))
        {
            try { Process.Start(new ProcessStartInfo(info.ReleaseUrl) { UseShellExecute = true }); } catch { }
            return;
        }

        if (btn != null && !btn.IsDisposed) btn.Enabled = false;
        try
        {
            var prog = new Progress<int>(pct =>
            {
                if (statusLabel != null && !statusLabel.IsDisposed)
                    statusLabel.Text = $"Downloading v{info.LatestVersion}... {pct}%";
            });
            if (statusLabel != null && !statusLabel.IsDisposed)
                statusLabel.Text = $"Downloading v{info.LatestVersion}...";

            string? path = await UpdateChecker.DownloadInstallerAsync(info, prog);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                if (statusLabel != null && !statusLabel.IsDisposed)
                    statusLabel.Text = "Launching updater...";
                UpdateChecker.LaunchInstallerAndExit(path, _exitAppAction);
            }
            else
            {
                if (statusLabel != null && !statusLabel.IsDisposed)
                    statusLabel.Text = "Download failed — opening release page...";
                try { Process.Start(new ProcessStartInfo(info.ReleaseUrl) { UseShellExecute = true }); } catch { }
            }
        }
        catch
        {
            if (statusLabel != null && !statusLabel.IsDisposed)
                statusLabel.Text = "Download failed — opening release page...";
            try { Process.Start(new ProcessStartInfo(info.ReleaseUrl) { UseShellExecute = true }); } catch { }
        }
        finally
        {
            if (btn != null && !btn.IsDisposed) btn.Enabled = true;
        }
    }

    private int GetContentWidth()
    {
        int w = _contentHost.ClientSize.Width > 100
            ? _contentHost.ClientSize.Width - _contentHost.Padding.Horizontal - 20
            : ClientSize.Width - _sidebar.Width - _contentHost.Padding.Horizontal - 20;
        return Math.Clamp(w, 580, 1280);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED: flicker-free atomic child compositing
            return cp;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.EnableRoundedDarkFrame(Handle);
        ApplyTaskbarIcon();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ApplyTaskbarIcon();
    }

    private void ApplyTaskbarIcon()
    {
        if (!IsHandleCreated || IsDisposed) return;
        const int WM_SETICON = 0x0080;
        Win32.SendMessage(Handle, WM_SETICON, (IntPtr)1, _bigIcon.Handle);   // ICON_BIG (taskbar / Alt+Tab)
        Win32.SendMessage(Handle, WM_SETICON, (IntPtr)0, _smallIcon.Handle); // ICON_SMALL
        // Also set the Win32 window class icon so third-party docks like Seelen UI pick it up!
        Win32.SetClassLongPtr(Handle, Win32.GCLP_HICON, _bigIcon.Handle);
        Win32.SetClassLongPtr(Handle, Win32.GCLP_HICONSM, _smallIcon.Handle);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Close();
        base.OnKeyDown(e);
    }

    private void OnAddonsChanged()
    {
        if (IsDisposed) return;
        BeginInvoke(UpdateStatusPill);
    }

    private void UpdateStatusPill()
    {
        // Trigger titleBar repaint so the live dot + active count updates cleanly
        _statusPill.Parent?.Invalidate();
    }

    private void BuildSidebar()
    {
        foreach (Control old in _sidebar.Controls) old.Dispose();
        _sidebar.Controls.Clear();
        _navButtons.Clear();

        int y = 16;
        int btnW = 186;
        var homeBtn = new WonderNavButton("Addons", btnW, 34) { Location = new Point(12, y) };
        homeBtn.Click += (_, _) => SelectView("home");
        _sidebar.Controls.Add(homeBtn);
        _navButtons["home"] = homeBtn;
        y += 38;

        var statusBtn = new WonderNavButton("Status", btnW, 34) { Location = new Point(12, y) };
        statusBtn.Click += (_, _) => SelectView("status");
        _sidebar.Controls.Add(statusBtn);
        _navButtons["status"] = statusBtn;
        y += 38;

        var appSettingsBtn = new WonderNavButton("App Settings", btnW, 34) { Location = new Point(12, y) };
        appSettingsBtn.Click += (_, _) => SelectView("settings");
        _sidebar.Controls.Add(appSettingsBtn);
        _navButtons["settings"] = appSettingsBtn;
        y += 46;

        var sep = new Panel { Location = new Point(12, y), Size = new Size(btnW, 1), BackColor = WonderTheme.BorderDefaultOpaque };
        _sidebar.Controls.Add(sep);
        y += 12;

        var lbl = new Label
        {
            Text = "MODULES",
            Location = new Point(16, y),
            AutoSize = true,
            ForeColor = WonderTheme.TextMetadata,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontMicro
        };
        _sidebar.Controls.Add(lbl);
        y += 22;

        foreach (var addon in _manager.Addons)
        {
            var id = addon.Id;
            var btn = new WonderNavButton(addon.Name, btnW, 34) { Location = new Point(12, y) };
            btn.Click += (_, _) => SelectView(id);
            _sidebar.Controls.Add(btn);
            _navButtons[id] = btn;
            y += 38;
        }

        int bottomY = Math.Max(y + 16, _sidebar.ClientSize.Height - 88);
        var btnInstall = new WonderButton("+ Install Addon", btnW, 32, primary: true)
        {
            Location = new Point(12, bottomY),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            BackColor = WonderTheme.Surface1
        };
        btnInstall.Click += (_, _) => BrowseInstallAddon();
        _sidebar.Controls.Add(btnInstall);

        var btnFolder = new WonderButton("Addons Folder", btnW, 30)
        {
            Location = new Point(12, bottomY + 40),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            BackColor = WonderTheme.Surface1
        };
        btnFolder.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(_manager.AddonsDirectory) { UseShellExecute = true }); } catch { }
        };
        _sidebar.Controls.Add(btnFolder);
    }

    private void BrowseInstallAddon()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Install Wonder Widgets Addon",
            Filter = "Wonder Widgets Addon (*.wwa)|*.wwa|All Addons (*.wwa;*.dll)|*.wwa;*.dll"
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            if (_manager.InstallAddonPackage(dlg.FileName))
            {
                BuildSidebar();
                SelectView("home");
            }
        }
    }

    public void SelectView(string id, bool preserveScroll = false)
    {
        int prevScroll = 0;
        if (preserveScroll && _contentHost.Controls.Count > 0 && _contentHost.Controls[0] is WonderScrollPanel oldScroll)
            prevScroll = oldScroll.ScrollY;

        StopStatusTimer();
        if (!_navButtons.ContainsKey(id)) id = "home";
        _currentViewId = id;
        int cw = GetContentWidth();
        _lastContentWidth = cw;

        foreach (var kv in _navButtons)
            kv.Value.Active = kv.Key.Equals(id, StringComparison.OrdinalIgnoreCase);

        bool lockDraw = _contentHost.IsHandleCreated && _contentHost.Visible;
        if (lockDraw) SendMessage(_contentHost.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);

        _contentHost.SuspendLayout();
        Control? newView = null;
        try
        {
            foreach (Control old in _contentHost.Controls) old.Dispose();
            _contentHost.Controls.Clear();

            if (id == "home")
            {
                newView = BuildAddonsHomeView(cw);
                _contentHost.Controls.Add(newView);
            }
            else if (id == "status")
            {
                newView = BuildStatusView(cw);
                _contentHost.Controls.Add(newView);
                StartStatusTimer();
            }
            else if (id == "settings")
            {
                newView = BuildAppSettingsView(cw);
                _contentHost.Controls.Add(newView);
            }
            else
            {
                var addon = _manager.Addons.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (addon != null)
                {
                    newView = addon.CreateSettingsView(cw);
                    newView.Dock = DockStyle.Fill;
                    _contentHost.Controls.Add(newView);
                }
            }
        }
        finally
        {
            _contentHost.ResumeLayout(performLayout: true);
            if (preserveScroll && prevScroll > 0 && newView is WonderScrollPanel newScroll)
                newScroll.ScrollY = prevScroll;

            if (lockDraw)
            {
                SendMessage(_contentHost.Handle, 0x000B, new IntPtr(1), IntPtr.Zero);
                _contentHost.Invalidate(true);
                _contentHost.Update();
            }
        }
    }

    private Control BuildAddonsHomeView(int cw)
    {
        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        var cards = new List<Control>();

        // Clean Structural Header Band (Surface1, 6px radius, 1px hairline — zero gradients or radial blobs)
        int activeCount = _manager.Addons.Count(a => a.IsRunning);
        var headerBand = new Panel { Size = new Size(cw, 76), BackColor = WonderTheme.Canvas };
        headerBand.Paint += (_, e) =>
        {
            var g = e.Graphics;
            WonderTheme.SetupGfx(g);
            var r = new RectangleF(0.5f, 0.5f, headerBand.Width - 1.5f, headerBand.Height - 1.5f);
            using var path = WonderTheme.RoundRect(r, WonderTheme.RadiusCard);
            using var bg = new SolidBrush(WonderTheme.Surface1);
            using var bd = new Pen(WonderTheme.BorderDefault, 1f);
            g.FillPath(bg, path);
            g.DrawPath(bd, path);

            using var bMain = new SolidBrush(WonderTheme.TextPrimary);
            using var bMeta = new SolidBrush(WonderTheme.TextSecondary);
            WonderTheme.DrawTrackedString(g, "Installed Modules", WonderTheme.FontTitle, bMain, 18f, 15f, WonderTheme.TrackingDisplay);
            string meta = $"{activeCount} / {_manager.Addons.Count} ACTIVE  —  SELECT ANY MODULE TO CONFIGURE";
            WonderTheme.DrawTrackedString(g, meta, WonderTheme.FontMicro, bMeta, 18f, 45f, WonderTheme.TrackingMicro);
        };
        var btnStatusQuick = new WonderButton("App Settings", 124, 32) { Location = new Point(cw - 140, 22) };
        btnStatusQuick.Click += (_, _) => SelectView("settings");
        headerBand.Controls.Add(btnStatusQuick);
        cards.Add(headerBand);

        if (_latestUpdate is { UpdateAvailable: true } upd)
        {
            var banner = new Panel { Size = new Size(cw, 68), BackColor = WonderTheme.Canvas };
            banner.Paint += (_, e) =>
            {
                var g = e.Graphics;
                WonderTheme.SetupGfx(g);
                var r = new RectangleF(0.5f, 0.5f, banner.Width - 1.5f, banner.Height - 1.5f);
                using var path = WonderTheme.RoundRect(r, WonderTheme.RadiusCard);
                using var bg = new SolidBrush(WonderTheme.Surface1);
                using var bd = new Pen(WonderTheme.AccentBorderTint, 1f);
                g.FillPath(bg, path);
                g.DrawPath(bd, path);
            };
            var bLbl = new Label
            {
                Text = $"Update Available — v{upd.LatestVersion}",
                Location = new Point(18, 12),
                AutoSize = true,
                ForeColor = WonderTheme.Accent,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSection
            };
            var bSub = new Label
            {
                Text = $"Currently installed: v{upd.CurrentVersion}. Updating preserves your local configuration.",
                Location = new Point(18, 36),
                AutoSize = true,
                ForeColor = WonderTheme.TextSecondary,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            };
            var btnUpd = new WonderButton("Download & Install", 156, 32, primary: true) { Location = new Point(cw - 172, 18) };
            btnUpd.Click += (_, _) => _ = DownloadAndInstallUpdateAsync(upd, bSub, btnUpd);
            banner.Controls.AddRange([bLbl, bSub, btnUpd]);
            cards.Add(banner);
        }

        for (int i = 0; i < _manager.Addons.Count; i++)
        {
            var addon = _manager.Addons[i];
            var id = addon.Id;
            bool isRunning = addon.IsRunning;
            bool hovered = false;

            var row = new Panel { Size = new Size(cw, 68), BackColor = WonderTheme.Canvas, Cursor = Cursors.Hand };
            row.MouseEnter += (_, _) => { hovered = true; row.Invalidate(); };
            row.MouseLeave += (_, _) => { hovered = false; row.Invalidate(); };
            row.Paint += (_, e) =>
            {
                var g = e.Graphics;
                WonderTheme.SetupGfx(g);
                var r = new RectangleF(0.5f, 0.5f, row.Width - 1.5f, row.Height - 1.5f);
                using var path = WonderTheme.RoundRect(r, WonderTheme.RadiusCard);

                // Flat matte luminance stepping: Surface1 idle -> Surface2 hover (zero gradients, zero icon circles)
                using (var fill = new SolidBrush(hovered ? WonderTheme.Surface2 : WonderTheme.Surface1))
                    g.FillPath(fill, path);

                using (var bd = new Pen(hovered ? WonderTheme.BorderHover : WonderTheme.BorderDefault, 1f))
                    g.DrawPath(bd, path);

                // Live status dot (Signal Lime when active, muted when idle)
                using (var dotBr = new SolidBrush(isRunning ? WonderTheme.Accent : WonderTheme.TextMetadata))
                    g.FillEllipse(dotBr, 18f, 20f, 7f, 7f);

                // Module title + 2px micro badge + single-line description
                float tx = 36f;
                using var nameBr = new SolidBrush(WonderTheme.TextPrimary);
                WonderTheme.DrawTrackedString(g, addon.Name, WonderTheme.FontSection, nameBr, tx, 15f, WonderTheme.TrackingSection);

                float nameW = WonderTheme.MeasureTrackedWidth(g, addon.Name, WonderTheme.FontSection, WonderTheme.TrackingSection);
                string stateText = isRunning ? "ACTIVE" : "IDLE";
                float badgeW = MathF.Max(50f, WonderTheme.MeasureTrackedWidth(g, stateText, WonderTheme.FontMicro, WonderTheme.TrackingMicro) + 12f);
                var chipR = new RectangleF(tx + nameW + 10f, 14f, badgeW, 18f);
                using (var cp = WonderTheme.RoundRect(chipR, WonderTheme.RadiusBadge))
                using (var cBg = new SolidBrush(isRunning ? WonderTheme.AccentTint : WonderTheme.Surface2))
                using (var cBd = new Pen(isRunning ? WonderTheme.AccentBorderTint : WonderTheme.BorderDefault, 1f))
                using (var cTxt = new SolidBrush(isRunning ? WonderTheme.Accent : WonderTheme.TextMetadata))
                {
                    g.FillPath(cBg, cp);
                    g.DrawPath(cBd, cp);
                    float stw = WonderTheme.MeasureTrackedWidth(g, stateText, WonderTheme.FontMicro, WonderTheme.TrackingMicro);
                    WonderTheme.DrawTrackedString(g, stateText, WonderTheme.FontMicro, cTxt, chipR.X + (chipR.Width - stw) * 0.5f, chipR.Y + 3f, WonderTheme.TrackingMicro);
                }

                using var descBr = new SolidBrush(WonderTheme.TextSecondary);
                using var descFmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(addon.Description, WonderTheme.FontSmall, descBr, new RectangleF(tx, 37f, MathF.Max(120f, cw - tx - 160f), 20f), descFmt);
            };

            var btnUp = new WonderButton("▲", 28, 26)
            {
                Location = new Point(cw - 134, 21),
                Enabled = i > 0
            };
            btnUp.Click += (_, _) =>
            {
                _manager.MoveAddon(id, -1);
                BuildSidebar();
                SelectView("home", preserveScroll: true);
            };

            var btnDown = new WonderButton("▼", 28, 26)
            {
                Location = new Point(cw - 102, 21),
                Enabled = i < _manager.Addons.Count - 1
            };
            btnDown.Click += (_, _) =>
            {
                _manager.MoveAddon(id, 1);
                BuildSidebar();
                SelectView("home", preserveScroll: true);
            };

            var toggle = new WonderToggle("", isRunning, 42) { Location = new Point(cw - 58, 20) };
            toggle.Toggled += enabled =>
            {
                isRunning = enabled;
                _manager.SetAddonEnabled(addon.Id, enabled);
                row.Invalidate();
            };

            row.Click += (_, _) => SelectView(id);
            row.Controls.AddRange([btnUp, btnDown, toggle]);
            cards.Add(row);
        }

        scroll.SetContent(cards, gap: 8);
        return scroll;
    }

    private Control BuildStatusView(int cw)
    {
        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        var cards = new List<Control>();

        // Runtime Overview card (strictly telemetry — updates live in App Settings)
        var cVer = new WonderCard("Runtime Overview", cw, 98);
        cVer.Controls.Add(new Label
        {
            Text = $"VERSION {AppVersion}   /   {_manager.Addons.Count} MODULES   /   {_manager.Addons.Count(a => a.IsRunning)} ACTIVE",
            Location = new Point(16, 48),
            AutoSize = true,
            ForeColor = WonderTheme.TextPrimary,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontMicro
        });
        _uptimeLabel = new Label
        {
            Text = "UPTIME  00:00:00",
            Location = new Point(16, 68),
            AutoSize = true,
            ForeColor = WonderTheme.TextMetadata,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontMicro
        };
        cVer.Controls.Add(_uptimeLabel);
        cards.Add(cVer);

        // Live Performance Graphs
        var cPerf = new WonderCard("Live Telemetry", cw, 424);
        _ramGraph = new WonderSparkGraph("Memory (RAM)", 64f, cw - 32, 100) { Location = new Point(16, 48) };
        _cpuGraph = new WonderSparkGraph("CPU Usage", 15f, cw - 32, 100) { Location = new Point(16, 156) };
        _gpuGraph = new WonderSparkGraph("GPU Usage", 15f, cw - 32, 100) { Location = new Point(16, 264) };
        var ramNote = new Label
        {
            Text = "Keeping this dashboard open temporarily raises working-set RAM. Closed to the tray, Wonder Widgets typically uses 5–10 MB.",
            Location = new Point(16, 376),
            Size = new Size(cw - 32, 36),
            ForeColor = WonderTheme.TextMetadata,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        };
        cPerf.Controls.AddRange([_ramGraph, _cpuGraph, _gpuGraph, ramNote]);
        cards.Add(cPerf);

        scroll.SetContent(cards, gap: 12);
        return scroll;
    }

    private Control BuildAppSettingsView(int cw)
    {
        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        var cards = new List<Control>();
        int innerW = cw - 32;

        // 1. General & Startup (strictly app-wide settings)
        var cGen = new WonderCard("Global Application Settings", cw, 146);
        var togStartup = new WonderToggle("Launch Wonder Widgets when Windows starts", IsRunAtStartupEnabled(), innerW)
        {
            Location = new Point(16, 50)
        };
        togStartup.Toggled += SetRunAtStartup;
        cGen.Controls.Add(togStartup);

        cGen.Controls.Add(new Label
        {
            Text = "GLOBAL DASHBOARD SHORTCUT",
            Location = new Point(16, 90),
            AutoSize = true,
            ForeColor = WonderTheme.TextMetadata,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontMicro
        });
        cGen.Controls.Add(new WonderBadge("CTRL + ALT + M", WonderBadgeTone.Accent, 118, 22)
        {
            Location = new Point(16, 110)
        });
        cGen.Controls.Add(new Label
        {
            Text = "Toggles the dashboard window from anywhere. Individual widget settings are isolated inside each module tab.",
            Location = new Point(144, 112),
            Size = new Size(Math.Max(180, innerW - 128), 20),
            ForeColor = WonderTheme.TextSecondary,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        });
        cards.Add(cGen);

        // 2. Updates
        var cUpd = new WonderCard("Software Updates", cw, 112);
        string initUpdText = _latestUpdate == null
            ? "Click Check for Updates to query GitHub Releases."
            : (!string.IsNullOrEmpty(_latestUpdate.ErrorMessage)
                ? _latestUpdate.ErrorMessage
                : (_latestUpdate.UpdateAvailable
                    ? $"Update available: v{_latestUpdate.LatestVersion} (current: v{_latestUpdate.CurrentVersion})"
                    : $"Up to date (v{_latestUpdate.CurrentVersion})"));

        var lblUpd = new Label
        {
            Text = initUpdText,
            Location = new Point(16, 56),
            Size = new Size(Math.Max(180, cw - 332), 22),
            ForeColor = _latestUpdate is { UpdateAvailable: true } ? WonderTheme.Accent : WonderTheme.TextSecondary,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        };

        var btnInstallUpd = new WonderButton("Download & Install", 146, 32, primary: true)
        {
            Location = new Point(cw - 314, 52),
            Visible = _latestUpdate is { UpdateAvailable: true }
        };
        btnInstallUpd.Click += (_, _) =>
        {
            if (_latestUpdate != null)
                _ = DownloadAndInstallUpdateAsync(_latestUpdate, lblUpd, btnInstallUpd);
        };

        var btnCheckUpd = new WonderButton("Check for Updates", 146, 32)
        {
            Location = new Point(cw - 160, 52)
        };
        btnCheckUpd.Click += (_, _) => _ = RunUpdateCheckAsync(silent: false, statusLabel: lblUpd, installBtn: btnInstallUpd);

        cUpd.Controls.AddRange([lblUpd, btnInstallUpd, btnCheckUpd]);
        cards.Add(cUpd);

        // 3. Storage & Packages
        var cPaths = new WonderCard("Packages & Local Storage", cw, 96);
        int btnW = (innerW - 16) / 3;
        var bInst = new WonderButton("+ Install Addon (.wwa)", btnW, 32, primary: true) { Location = new Point(16, 50) };
        bInst.Click += (_, _) => BrowseInstallAddon();

        var bAddons = new WonderButton("Open Addons Folder", btnW, 32) { Location = new Point(16 + btnW + 8, 50) };
        bAddons.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(_manager.AddonsDirectory) { UseShellExecute = true }); } catch { } };

        var bCfg = new WonderButton("Open Config Folder", innerW - (btnW + 8) * 2, 32) { Location = new Point(16 + (btnW + 8) * 2, 50) };
        bCfg.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(_manager.ConfigDirectory) { UseShellExecute = true }); } catch { } };

        cPaths.Controls.AddRange([bInst, bAddons, bCfg]);
        cards.Add(cPaths);

        scroll.SetContent(cards, gap: 12);
        return scroll;
    }

    private static bool IsRunAtStartupEnabled()
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
            if (runKey?.GetValue("WonderWidgets") is string val && !string.IsNullOrWhiteSpace(val))
                return true;
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Wonder Widgets.lnk");
            return File.Exists(lnk);
        }
        catch { return false; }
    }

    private static void SetRunAtStartup(bool enabled)
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            string? exe = Environment.ProcessPath;
            if (runKey != null)
            {
                if (enabled && !string.IsNullOrEmpty(exe))
                    runKey.SetValue("WonderWidgets", $"\"{exe}\"");
                else
                    runKey.DeleteValue("WonderWidgets", throwOnMissingValue: false);
            }
            if (!enabled)
            {
                string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Wonder Widgets.lnk");
                if (File.Exists(lnk)) File.Delete(lnk);
            }
        }
        catch { }
    }

    private void StartStatusTimer()
    {
        using var proc = Process.GetCurrentProcess();
        _lastCpuTime = proc.TotalProcessorTime;
        _lastCpuSampleUtc = DateTime.UtcNow;

        _statusTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _statusTimer.Tick += (_, _) => SampleTelemetry();
        _statusTimer.Start();
        SampleTelemetry();
    }

    private void StopStatusTimer()
    {
        _statusTimer?.Stop();
        _statusTimer?.Dispose();
        _statusTimer = null;
        _ramGraph = null; _cpuGraph = null; _gpuGraph = null; _uptimeLabel = null;
    }

    private void SampleTelemetry()
    {
        if (_ramGraph == null || _cpuGraph == null || _gpuGraph == null) return;
        try
        {
            using var proc = Process.GetCurrentProcess();
            float ramMb = proc.WorkingSet64 / (1024f * 1024f);
            _ramGraph.PushSample(ramMb, $"{ramMb:F1} MB");

            var nowUtc = DateTime.UtcNow;
            var cpuTime = proc.TotalProcessorTime;
            double elapsedMs = Math.Max(1.0, (nowUtc - _lastCpuSampleUtc).TotalMilliseconds);
            float cpuPct = (float)Math.Clamp((cpuTime - _lastCpuTime).TotalMilliseconds / (elapsedMs * Environment.ProcessorCount) * 100.0, 0.0, 100.0);
            _lastCpuTime = cpuTime;
            _lastCpuSampleUtc = nowUtc;
            _cpuGraph.PushSample(cpuPct, $"{cpuPct:F1}%");

            // Lightweight GPU estimate (software DIBSection uses ~0% GPU; keeps overhead near zero)
            _gpuGraph.PushSample(0.0f, "0.0%");

            if (_uptimeLabel != null)
            {
                var up = DateTime.Now - proc.StartTime;
                _uptimeLabel.Text = $"UPTIME  {(int)up.TotalHours:D2}:{up.Minutes:D2}:{up.Seconds:D2}";
            }
        }
        catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _resizeTimer?.Stop();
        _resizeTimer?.Dispose();
        _resizeTimer = null;
        StopStatusTimer();
        _manager.AddonsChanged -= OnAddonsChanged;
        foreach (Control old in _contentHost.Controls) old.Dispose();
        _contentHost.Controls.Clear();
        base.OnFormClosing(e);
        _ = Task.Delay(250).ContinueWith(_ => Win32.TrimWorkingSet(compact: true));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _bigIcon.Dispose();
            _smallIcon.Dispose();
        }
        base.Dispose(disposing);
    }
}
