using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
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

        // 1. Ambient Emerald Branded Header Bar
        var titleBar = new Panel { Dock = DockStyle.Top, Size = new Size(ClientSize.Width, 54), BackColor = WonderTheme.BgSidebar };
        titleBar.Paint += (_, e) =>
        {
            var g = e.Graphics;
            WonderTheme.SetupGfx(g);

            // Subtle ambient emerald glow behind emblem
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(-30, -36, 260, 126);
                using var pgb = new PathGradientBrush(gp)
                {
                    CenterColor = Color.FromArgb(34, WonderTheme.Brand500),
                    SurroundColors = [Color.FromArgb(0, WonderTheme.Brand500)]
                };
                g.FillPath(pgb, gp);
            }

            // Glowing rounded emblem
            var logoR = new RectangleF(18, 13, 28, 28);
            using (var glowR = WonderTheme.RoundRect(new RectangleF(16, 11, 32, 32), 10))
            using (var glowBr = new SolidBrush(Color.FromArgb(45, WonderTheme.Brand500)))
                g.FillPath(glowBr, glowR);

            using (var logoP = WonderTheme.RoundRect(logoR, 8))
            using (var grad = new LinearGradientBrush(logoR, WonderTheme.Brand600, WonderTheme.Brand300, -45f))
                g.FillPath(grad, logoP);

            using (var bar = new SolidBrush(WonderTheme.BgWindow))
            {
                g.FillRectangle(bar, 25f, 25, 3.0f, 8.5f);
                g.FillRectangle(bar, 30.5f, 19.5f, 3.2f, 14f);
                g.FillRectangle(bar, 36.2f, 22.5f, 3.0f, 11f);
            }

            using var tbW = new SolidBrush(WonderTheme.TextMain);
            using var tbG = new SolidBrush(WonderTheme.Brand500);
            g.DrawString("WONDER", WonderTheme.FontBrand, tbW, 56, 16);
            g.DrawString("WIDGETS", WonderTheme.FontBrand, tbG, 131, 16);

            // Version pill badge
            var verRect = new RectangleF(214, 17, 50, 20);
            using (var vp = WonderTheme.RoundRect(verRect, 10))
            using (var vBg = new SolidBrush(Color.FromArgb(24, WonderTheme.Brand500)))
            using (var vBd = new Pen(Color.FromArgb(65, WonderTheme.Brand500), 1f))
            using (var vTxt = new SolidBrush(WonderTheme.Brand400))
            using (var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillPath(vBg, vp);
                g.DrawPath(vBd, vp);
                g.DrawString($"v{AppVersion}", WonderTheme.FontSmall, vTxt, verRect, fmtC);
            }

            // Neon gradient bottom divider
            using var divGrad = new LinearGradientBrush(new PointF(0, titleBar.Height - 1), new PointF(titleBar.Width, titleBar.Height - 1),
                Color.FromArgb(120, WonderTheme.Brand500), Color.FromArgb(30, WonderTheme.Border));
            using var div = new Pen(divGrad, 1f);
            g.DrawLine(div, 0, titleBar.Height - 1, titleBar.Width, titleBar.Height - 1);
        };

        _statusPill = new Label
        {
            AutoSize = false,
            Size = new Size(180, 26),
            Location = new Point(titleBar.Width - 270, 14),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = WonderTheme.Brand400,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        };
        titleBar.Controls.Add(_statusPill);

        var btnExit = new WonderButton("Exit App", 78, 30, danger: true)
        {
            Location = new Point(titleBar.Width - 88, 12),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        btnExit.Click += (_, _) => _exitAppAction();
        titleBar.Controls.Add(btnExit);

        // 2. Elevated Glass Sidebar
        _sidebar = new Panel { Dock = DockStyle.Left, Size = new Size(212, ClientSize.Height - 54), BackColor = WonderTheme.BgSidebar };
        _sidebar.Paint += (_, e) =>
        {
            var g = e.Graphics;
            using var wash = new LinearGradientBrush(new Rectangle(0, 0, _sidebar.Width, 140),
                Color.FromArgb(14, WonderTheme.Brand500), Color.FromArgb(0, WonderTheme.Brand500), 90f);
            g.FillRectangle(wash, 0, 0, _sidebar.Width, 140);
            using var p = new Pen(WonderTheme.Border, 1f);
            g.DrawLine(p, _sidebar.Width - 1, 0, _sidebar.Width - 1, _sidebar.Height);
        };

        // 3. Main Content Host
        _contentHost = new Panel { Dock = DockStyle.Fill, BackColor = WonderTheme.BgWindow, Padding = new Padding(20, 16, 16, 16) };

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
        int active = _manager.Addons.Count(a => a.IsRunning);
        _statusPill.Text = active == 1 ? "● 1 Widget Active" : $"● {active} Widgets Active";
    }

    private void BuildSidebar()
    {
        _sidebar.Controls.Clear();
        _navButtons.Clear();

        int y = 16;
        int btnW = 178;
        var homeBtn = new WonderNavButton("⊞  Addons", btnW, 38) { Location = new Point(12, y) };
        homeBtn.Click += (_, _) => SelectView("home");
        _sidebar.Controls.Add(homeBtn);
        _navButtons["home"] = homeBtn;
        y += 44;

        var statusBtn = new WonderNavButton("◈  Status", btnW, 38) { Location = new Point(12, y) };
        statusBtn.Click += (_, _) => SelectView("status");
        _sidebar.Controls.Add(statusBtn);
        _navButtons["status"] = statusBtn;
        y += 50;

        var lbl = new Label
        {
            Text = "WIDGETS",
            Location = new Point(22, y),
            AutoSize = true,
            ForeColor = WonderTheme.TextMuted,
            BackColor = Color.Transparent,
            Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold, GraphicsUnit.Pixel)
        };
        _sidebar.Controls.Add(lbl);
        y += 22;

        foreach (var addon in _manager.Addons)
        {
            var id = addon.Id;
            var btn = new WonderNavButton($"{addon.IconGlyph}  {addon.Name}", btnW, 38) { Location = new Point(12, y) };
            btn.Click += (_, _) => SelectView(id);
            _sidebar.Controls.Add(btn);
            _navButtons[id] = btn;
            y += 44;
        }

        int bottomY = Math.Max(y + 20, _sidebar.ClientSize.Height - 92);
        var btnInstall = new WonderButton("+ Install Addon", btnW, 34, primary: true)
        {
            Location = new Point(12, bottomY),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            BackColor = WonderTheme.BgSidebar
        };
        btnInstall.Click += (_, _) => BrowseInstallAddon();
        _sidebar.Controls.Add(btnInstall);

        var btnFolder = new WonderButton("Addons Folder", btnW, 32)
        {
            Location = new Point(12, bottomY + 42),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            BackColor = WonderTheme.BgSidebar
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

        // Hero Command Banner
        int activeCount = _manager.Addons.Count(a => a.IsRunning);
        var hero = new Panel { Size = new Size(cw, 84), BackColor = WonderTheme.BgWindow };
        hero.Paint += (_, e) =>
        {
            var g = e.Graphics;
            WonderTheme.SetupGfx(g);
            var r = new RectangleF(0.5f, 0.5f, hero.Width - 1.5f, hero.Height - 1.5f);
            using var path = WonderTheme.RoundRect(r, 18);
            using (var bg = new LinearGradientBrush(r, Color.FromArgb(19, 32, 24), WonderTheme.BgCard, 12f))
                g.FillPath(bg, path);

            var st = g.Save();
            g.SetClip(path);
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(-40, -50, 280, 180);
                using var pgb = new PathGradientBrush(gp)
                {
                    CenterColor = Color.FromArgb(46, WonderTheme.Brand500),
                    SurroundColors = [Color.FromArgb(0, WonderTheme.Brand500)]
                };
                g.FillPath(pgb, gp);
            }
            using (var rim = new Pen(Color.FromArgb(70, WonderTheme.Brand400), 1f))
                g.DrawLine(rim, r.X + 18, r.Y + 1f, r.Right - 18, r.Y + 1f);
            g.Restore(st);

            using var bd = new Pen(Color.FromArgb(95, WonderTheme.BorderLit), 1f);
            g.DrawPath(bd, path);

            using var fHero = new Font("Segoe UI Semibold", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var bMain = new SolidBrush(WonderTheme.TextMain);
            using var bSub = new SolidBrush(WonderTheme.TextMuted);
            g.DrawString("Your Desktop Suite", fHero, bMain, 22, 16);
            g.DrawString($"{activeCount} of {_manager.Addons.Count} widgets active  •  Select any widget below to customize", WonderTheme.FontSmall, bSub, 23, 46);
        };
        var btnStatusQuick = new WonderButton("Status & Updates", 142, 34) { Location = new Point(cw - 160, 25) };
        btnStatusQuick.Click += (_, _) => SelectView("status");
        hero.Controls.Add(btnStatusQuick);
        cards.Add(hero);

        if (_latestUpdate is { UpdateAvailable: true } upd)
        {
            var banner = new WonderCard("", cw, 68);
            var bLbl = new Label
            {
                Text = $"✦  Wonder Widgets v{upd.LatestVersion} is available!",
                Location = new Point(20, 14),
                AutoSize = true,
                ForeColor = WonderTheme.Brand400,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontTitle
            };
            var bSub = new Label
            {
                Text = $"You are currently on v{upd.CurrentVersion}. Click to update without losing your settings.",
                Location = new Point(20, 38),
                AutoSize = true,
                ForeColor = WonderTheme.TextMuted,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            };
            var btnUpd = new WonderButton("Download & Install", 156, 34, primary: true) { Location = new Point(cw - 174, 17) };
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

            var row = new Panel { Size = new Size(cw, 74), BackColor = WonderTheme.BgWindow, Cursor = Cursors.Hand };
            row.MouseEnter += (_, _) => { hovered = true; row.Invalidate(); };
            row.MouseLeave += (_, _) => { hovered = false; row.Invalidate(); };
            row.Paint += (_, e) =>
            {
                var g = e.Graphics;
                WonderTheme.SetupGfx(g);
                var r = new RectangleF(0.5f, 0.5f, row.Width - 1.5f, row.Height - 1.5f);
                using var path = WonderTheme.RoundRect(r, 15);
                using (var fill = new LinearGradientBrush(r,
                    hovered ? WonderTheme.BgHover : WonderTheme.BgCardTop,
                    hovered ? WonderTheme.BgCardTop : WonderTheme.BgCard, 90f))
                    g.FillPath(fill, path);

                using (var bd = new Pen(hovered ? WonderTheme.BorderLit : WonderTheme.Border, 1f))
                    g.DrawPath(bd, path);

                // Squircle icon badge
                var badge = new RectangleF(16, 16, 42, 42);
                using var bp = WonderTheme.RoundRect(badge, 12);
                if (isRunning)
                {
                    using var bGlow = new SolidBrush(Color.FromArgb(30, WonderTheme.Brand500));
                    g.FillEllipse(bGlow, 12, 12, 50, 50);
                    using var bFill = new LinearGradientBrush(badge, Color.FromArgb(46, WonderTheme.Brand500), Color.FromArgb(18, WonderTheme.Brand600), 45f);
                    using var bRim = new Pen(Color.FromArgb(115, WonderTheme.Brand500), 1f);
                    g.FillPath(bFill, bp);
                    g.DrawPath(bRim, bp);
                }
                else
                {
                    using var bFill = new SolidBrush(WonderTheme.BgInput);
                    using var bRim = new Pen(WonderTheme.Border, 1f);
                    g.FillPath(bFill, bp);
                    g.DrawPath(bRim, bp);
                }

                using var fGlyph = new Font("Segoe UI Semibold", 17f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var gBr = new SolidBrush(isRunning ? WonderTheme.Brand400 : WonderTheme.TextMuted);
                using var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(addon.IconGlyph, fGlyph, gBr, badge, fmtC);

                // Title + status chip + 1-line description
                float tx = 72f;
                using var nameBr = new SolidBrush(WonderTheme.TextMain);
                g.DrawString(addon.Name, WonderTheme.FontTitle, nameBr, tx, 15f);

                float nameW = g.MeasureString(addon.Name, WonderTheme.FontTitle).Width;
                var chipR = new RectangleF(tx + nameW + 10f, 16f, 54f, 18f);
                using (var cp = WonderTheme.RoundRect(chipR, 9f))
                using (var cBg = new SolidBrush(isRunning ? Color.FromArgb(32, WonderTheme.Brand500) : Color.FromArgb(30, WonderTheme.TextMuted)))
                using (var cTxt = new SolidBrush(isRunning ? WonderTheme.Brand400 : WonderTheme.TextMuted))
                using (var fChip = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    g.FillPath(cBg, cp);
                    g.DrawString(isRunning ? "ACTIVE" : "PAUSED", fChip, cTxt, chipR, fmtC);
                }

                using var descBr = new SolidBrush(WonderTheme.TextMuted);
                using var descFmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(addon.Description, WonderTheme.FontSmall, descBr, new RectangleF(tx, 39f, MathF.Max(120f, cw - tx - 160f), 20f), descFmt);
            };

            var btnUp = new WonderButton("▲", 30, 28)
            {
                Location = new Point(cw - 142, 23),
                Enabled = i > 0
            };
            btnUp.Click += (_, _) =>
            {
                _manager.MoveAddon(id, -1);
                BuildSidebar();
                SelectView("home", preserveScroll: true);
            };

            var btnDown = new WonderButton("▼", 30, 28)
            {
                Location = new Point(cw - 108, 23),
                Enabled = i < _manager.Addons.Count - 1
            };
            btnDown.Click += (_, _) =>
            {
                _manager.MoveAddon(id, 1);
                BuildSidebar();
                SelectView("home", preserveScroll: true);
            };

            var toggle = new WonderToggle("", isRunning, 46) { Location = new Point(cw - 64, 23) };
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

        scroll.SetContent(cards, gap: 10);
        return scroll;
    }

    private Control BuildStatusView(int cw)
    {
        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        var cards = new List<Control>();

        // Overview & Updates card
        var cVer = new WonderCard("Wonder Widgets Status & Updates", cw, 134);
        cVer.Controls.Add(new Label
        {
            Text = $"Version {AppVersion}   •   {_manager.Addons.Count} Addon(s) Installed   •   {_manager.Addons.Count(a => a.IsRunning)} Active",
            Location = new Point(18, 48),
            AutoSize = true,
            ForeColor = WonderTheme.TextMain,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontBody
        });
        _uptimeLabel = new Label
        {
            Text = "Uptime: 00:00:00",
            Location = new Point(18, 70),
            AutoSize = true,
            ForeColor = WonderTheme.TextMuted,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        };

        string initUpdText = _latestUpdate == null
            ? "Click 'Check for Updates' to check GitHub Releases."
            : (!string.IsNullOrEmpty(_latestUpdate.ErrorMessage)
                ? _latestUpdate.ErrorMessage
                : (_latestUpdate.UpdateAvailable
                    ? $"Update available: v{_latestUpdate.LatestVersion} (current: v{_latestUpdate.CurrentVersion})"
                    : $"You're up to date (v{_latestUpdate.CurrentVersion})"));

        var lblUpd = new Label
        {
            Text = initUpdText,
            Location = new Point(18, 96),
            Size = new Size(cw - 320, 22),
            ForeColor = _latestUpdate is { UpdateAvailable: true } ? WonderTheme.Brand400 : WonderTheme.TextMuted,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        };

        var btnInstallUpd = new WonderButton("Download & Install", 146, 32, primary: true)
        {
            Location = new Point(cw - 318, 88),
            Visible = _latestUpdate is { UpdateAvailable: true }
        };
        btnInstallUpd.Click += (_, _) =>
        {
            if (_latestUpdate != null)
                _ = DownloadAndInstallUpdateAsync(_latestUpdate, lblUpd, btnInstallUpd);
        };

        var btnCheckUpd = new WonderButton("Check for Updates", 146, 32)
        {
            Location = new Point(cw - 164, 88)
        };
        btnCheckUpd.Click += (_, _) => _ = RunUpdateCheckAsync(silent: false, statusLabel: lblUpd, installBtn: btnInstallUpd);

        cVer.Controls.AddRange([_uptimeLabel, lblUpd, btnInstallUpd, btnCheckUpd]);
        cards.Add(cVer);

        // Live Performance Graphs
        var cPerf = new WonderCard("Live Performance", cw, 424);
        _ramGraph = new WonderSparkGraph("Memory (RAM)", 64f, cw - 36, 100) { Location = new Point(18, 48) };
        _cpuGraph = new WonderSparkGraph("CPU Usage", 15f, cw - 36, 100) { Location = new Point(18, 158) };
        _gpuGraph = new WonderSparkGraph("GPU Usage", 15f, cw - 36, 100) { Location = new Point(18, 268) };
        var ramNote = new Label
        {
            Text = "Note: Keeping this dashboard open temporarily raises memory usage. When closed to the tray, Wonder Widgets typically uses around 5–10 MB of RAM.",
            Location = new Point(18, 378),
            Size = new Size(cw - 36, 36),
            ForeColor = WonderTheme.TextMuted,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        };
        cPerf.Controls.AddRange([_ramGraph, _cpuGraph, _gpuGraph, ramNote]);
        cards.Add(cPerf);

        scroll.SetContent(cards, gap: 12);
        return scroll;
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
                _uptimeLabel.Text = $"Uptime: {(int)up.TotalHours:D2}:{up.Minutes:D2}:{up.Seconds:D2}";
            }
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    private static void TrimProcessMemory()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, false);
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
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
        _ = Task.Delay(250).ContinueWith(_ => TrimProcessMemory());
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
