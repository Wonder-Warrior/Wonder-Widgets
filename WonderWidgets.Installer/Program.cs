using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WonderWidgets.Installer;

internal static class Program
{
    public static string InstallerVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "2.4.2";
        }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (args.Length >= 1 && args[0].Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
        {
            string targetDir = args.Length >= 2 && !string.IsNullOrWhiteSpace(args[1])
                ? args[1].Trim('"')
                : DefaultInstallDir();
            RunUninstall(targetDir);
            return;
        }

        if (args.Length >= 1 && args[0].Equals("--update", StringComparison.OrdinalIgnoreCase))
        {
            string targetDir = args.Length >= 2 && !string.IsNullOrWhiteSpace(args[1])
                ? args[1].Trim('"')
                : DefaultInstallDir();
            RunSilentUpdate(targetDir);
            return;
        }

        Application.Run(new InstallerForm());
    }

    public static string DefaultInstallDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WonderWidgets");

    private static void RunSilentUpdate(string targetDir)
    {
        try
        {
            InstallEngine.Install(targetDir, createDesktopShortcut: false, createStartMenu: true, runAtStartup: null, progress: null);
            string exe = Path.Combine(targetDir, "WonderWidgets.exe");
            if (File.Exists(exe))
                Process.Start(new ProcessStartInfo("explorer.exe", exe) { WorkingDirectory = targetDir });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Update failed:\n{ex.Message}", "Wonder Widgets Updater", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void RunUninstall(string targetDir)
    {
        var res = MessageBox.Show(
            $"Uninstall Wonder Widgets from:\n{targetDir}\n\nYour settings in Config\\ will be removed unless you cancel.",
            "Uninstall Wonder Widgets",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (res != DialogResult.Yes) return;

        InstallEngine.StopRunningApp();
        InstallEngine.RemoveShortcutsAndRegistry();

        try
        {
            string cmd = $"/C ping 127.0.0.1 -n 3 > nul & rmdir /S /Q \"{targetDir}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", cmd)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch { }

        MessageBox.Show("Wonder Widgets has been uninstalled.", "Wonder Widgets", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}

internal static class InstallEngine
{
    private const string PayloadResourceName = "WonderWidgets.Installer.payload.zip";
    private const string UninstallRegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WonderWidgets";
    private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void StopRunningApp()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("WonderWidgets"))
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
        Thread.Sleep(350);
    }

    public static void Install(
        string targetDir,
        bool createDesktopShortcut,
        bool createStartMenu,
        bool? runAtStartup,
        Action<int, string>? progress)
    {
        progress?.Invoke(10, "Closing running Wonder Widgets...");
        StopRunningApp();

        Directory.CreateDirectory(targetDir);

        // Remove legacy standalone Equalizer.wwa (now merged into Music & Equalizer)
        try
        {
            string legacyEq = Path.Combine(targetDir, "Addons", "Equalizer.wwa");
            if (File.Exists(legacyEq)) File.Delete(legacyEq);
        }
        catch { }

        progress?.Invoke(22, "Extracting Wonder Widgets & addons...");
        using Stream? resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
        if (resStream == null)
            throw new InvalidOperationException("Embedded installer payload (payload.zip) is missing. Build using scripts/release.ps1.");

        using (var archive = new ZipArchive(resStream, ZipArchiveMode.Read))
        {
            int total = Math.Max(1, archive.Entries.Count);
            int idx = 0;
            foreach (var entry in archive.Entries)
            {
                idx++;
                if (string.IsNullOrEmpty(entry.Name)) continue;

                string norm = entry.FullName.Replace('/', '\\');
                if (norm.StartsWith("Config\\", StringComparison.OrdinalIgnoreCase)) continue;

                string destPath = Path.Combine(targetDir, norm);
                string? dir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                entry.ExtractToFile(destPath, overwrite: true);
                int pct = 22 + (int)(idx * 60.0 / total);
                progress?.Invoke(pct, $"Installing {entry.Name}...");
            }
        }

        progress?.Invoke(86, "Registering application...");
        string? selfExe = Environment.ProcessPath;
        string uninstallerPath = Path.Combine(targetDir, "Uninstall.exe");
        if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe) && !selfExe.Equals(uninstallerPath, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Copy(selfExe, uninstallerPath, overwrite: true); } catch { }
        }

        string appExe = Path.Combine(targetDir, "WonderWidgets.exe");

        progress?.Invoke(92, "Creating shortcuts...");
        if (createDesktopShortcut)
        {
            string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Wonder Widgets.lnk");
            CreateShortcut(desk, appExe, targetDir, "Wonder Widgets — Modular Desktop Widgets");
        }

        if (createStartMenu)
        {
            string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Wonder Widgets");
            Directory.CreateDirectory(smDir);
            CreateShortcut(Path.Combine(smDir, "Wonder Widgets.lnk"), appExe, targetDir, "Wonder Widgets — Modular Desktop Widgets");
            if (File.Exists(uninstallerPath))
                CreateShortcut(Path.Combine(smDir, "Uninstall Wonder Widgets.lnk"), uninstallerPath, targetDir, "Uninstall Wonder Widgets", $"--uninstall \"{targetDir}\"");
        }

        if (runAtStartup.HasValue)
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunRegKey, writable: true);
            if (runKey != null)
            {
                if (runAtStartup.Value) runKey.SetValue("WonderWidgets", $"\"{appExe}\"");
                else runKey.DeleteValue("WonderWidgets", throwOnMissingValue: false);
            }
        }

        using (var uKey = Registry.CurrentUser.CreateSubKey(UninstallRegKey))
        {
            uKey.SetValue("DisplayName", "Wonder Widgets");
            uKey.SetValue("DisplayVersion", Program.InstallerVersion);
            uKey.SetValue("Publisher", "Wonder-Warrior");
            uKey.SetValue("InstallLocation", targetDir);
            uKey.SetValue("DisplayIcon", appExe);
            uKey.SetValue("UninstallString", $"\"{uninstallerPath}\" --uninstall \"{targetDir}\"");
            uKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
            uKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        progress?.Invoke(100, "Wonder Widgets is ready!");
    }

    public static void RemoveShortcutsAndRegistry()
    {
        try
        {
            string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Wonder Widgets.lnk");
            if (File.Exists(desk)) File.Delete(desk);
        }
        catch { }

        try
        {
            string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Wonder Widgets");
            if (Directory.Exists(smDir)) Directory.Delete(smDir, recursive: true);
        }
        catch { }

        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunRegKey, writable: true);
            runKey?.DeleteValue("WonderWidgets", throwOnMissingValue: false);
        }
        catch { }

        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegKey, throwOnMissingSubKey: false); } catch { }
    }

    private static void CreateShortcut(string lnkPath, string targetPath, string workDir, string description, string args = "")
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return;
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workDir;
            shortcut.Description = description;
            if (!string.IsNullOrEmpty(args)) shortcut.Arguments = args;
            shortcut.IconLocation = targetPath + ",0";
            shortcut.Save();
        }
        catch { }
    }
}

internal static class SetupTheme
{
    public static readonly Color BgWindow  = Color.FromArgb(6, 9, 8);
    public static readonly Color BgCardTop = Color.FromArgb(20, 29, 24);
    public static readonly Color BgCard    = Color.FromArgb(14, 20, 17);
    public static readonly Color BgInput   = Color.FromArgb(18, 26, 22);
    public static readonly Color BgHover   = Color.FromArgb(28, 42, 34);
    public static readonly Color Border    = Color.FromArgb(35, 58, 46);
    public static readonly Color BorderLit = Color.FromArgb(62, 118, 84);
    public static readonly Color Brand600  = Color.FromArgb(22, 186, 68);
    public static readonly Color Brand500  = Color.FromArgb(59, 255, 108);
    public static readonly Color Brand400  = Color.FromArgb(110, 255, 148);
    public static readonly Color Brand300  = Color.FromArgb(172, 255, 194);
    public static readonly Color TextMain  = Color.FromArgb(236, 250, 240);
    public static readonly Color TextMuted = Color.FromArgb(124, 158, 138);
    public static readonly Color Danger    = Color.FromArgb(244, 78, 98);

    public static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float radius = MathF.Min(rad, MathF.Min(r.Width * 0.5f, r.Height * 0.5f));
        if (radius < 0.8f) { p.AddRectangle(r); return p; }
        float d = radius * 2f;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void SetupGfx(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    }
}

internal sealed class SetupToggle : Control
{
    private bool _checked, _hover;
    private float _anim;
    private readonly System.Windows.Forms.Timer _timer;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Checked { get => _checked; set { _checked = value; _timer.Start(); Invalidate(); } }

    public SetupToggle(string text, bool initial, int width)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Text = text;
        _checked = initial;
        _anim = initial ? 1f : 0f;
        Size = new Size(width, 30);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;

        _timer = new System.Windows.Forms.Timer { Interval = 16 };
        _timer.Tick += (_, _) =>
        {
            float target = _checked ? 1f : 0f;
            _anim += (target - _anim) * 0.32f;
            if (MathF.Abs(target - _anim) < 0.02f) { _anim = target; _timer.Stop(); }
            Invalidate();
        };
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnClick(EventArgs e) { if (!Enabled) return; _checked = !_checked; _timer.Start(); Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Stop(); _timer.Dispose(); }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        SetupTheme.SetupGfx(g);

        const float pw = 40f, ph = 22f;
        float py = (Height - ph) * 0.5f;
        var pill = new RectangleF(1, py, pw, ph);
        using var pp = SetupTheme.RoundRect(pill, ph * 0.5f);

        if (_anim > 0.05f)
        {
            using var gp = SetupTheme.RoundRect(new RectangleF(0, py - 1f, pw + 2f, ph + 2f), (ph + 2f) * 0.5f);
            using var gb = new SolidBrush(Color.FromArgb((int)(42 * _anim), SetupTheme.Brand500));
            g.FillPath(gb, gp);
        }

        using (var bg = new SolidBrush(_hover ? SetupTheme.BgHover : SetupTheme.BgInput))
            g.FillPath(bg, pp);

        if (_anim > 0.01f)
        {
            using var grad = new LinearGradientBrush(pill,
                Color.FromArgb((int)(255 * _anim), SetupTheme.Brand600),
                Color.FromArgb((int)(255 * _anim), SetupTheme.Brand500), 0f);
            g.FillPath(grad, pp);
        }

        using (var bd = new Pen(_anim > 0.5f ? Color.FromArgb(135, SetupTheme.Brand300) : (_hover ? SetupTheme.BorderLit : SetupTheme.Border), 1f))
            g.DrawPath(bd, pp);

        float td = 16f;
        float tx = pill.X + 3f + (pill.Width - td - 6f) * _anim;
        using var th = new SolidBrush(_anim > 0.5f ? Color.FromArgb(245, 255, 248) : Color.FromArgb(155, 185, 168));
        g.FillEllipse(th, tx, py + 3f, td, td);

        using var f = new Font("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var tb = new SolidBrush(_checked || _hover ? SetupTheme.TextMain : SetupTheme.TextMuted);
        using var fmt = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(Text, f, tb, new RectangleF(pw + 11, 0, Width - pw - 11, Height), fmt);
    }
}

internal sealed class SetupButton : Control
{
    private readonly bool _primary;
    private bool _hover, _pressed;

    public SetupButton(string text, int width, int height, bool primary = false)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Text = text;
        _primary = primary;
        Size = new Size(width, height);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        SetupTheme.SetupGfx(g);
        float yo = _pressed ? 1f : 0f;
        var r = new RectangleF(0.5f, 0.5f + yo, Width - 1.5f, Height - 1.5f - yo);
        using var p = SetupTheme.RoundRect(r, 11);

        if (_primary)
        {
            if (_hover && Enabled)
            {
                using var gp = SetupTheme.RoundRect(new RectangleF(0, 0, Width, Height), 12);
                using var gb = new SolidBrush(Color.FromArgb(45, SetupTheme.Brand500));
                g.FillPath(gb, gp);
            }
            using var grad = new LinearGradientBrush(r,
                _pressed ? SetupTheme.Brand600 : (_hover ? SetupTheme.Brand500 : SetupTheme.Brand600),
                _pressed ? SetupTheme.Brand500 : (_hover ? SetupTheme.Brand300 : SetupTheme.Brand400), 15f);
            g.FillPath(grad, p);
            using var hi = new Pen(Color.FromArgb(135, 255, 255, 255), 1f);
            g.DrawLine(hi, r.X + 12, r.Y + 1f, r.Right - 12, r.Y + 1f);
        }
        else
        {
            using var bg = new SolidBrush(_hover ? SetupTheme.BgHover : SetupTheme.BgInput);
            using var bd = new Pen(_hover ? SetupTheme.BorderLit : SetupTheme.Border, 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);
        }

        using var f = new Font("Segoe UI Semibold", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var tb = new SolidBrush(!Enabled ? SetupTheme.TextMuted : (_primary ? SetupTheme.BgWindow : SetupTheme.TextMain));
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(Text, f, tb, r, fmt);
    }
}

internal sealed class InstallerForm : Form
{
    private static readonly (string Glyph, string Name)[] AddonChips =
    [
        ("◷", "Clock"),
        ("♫", "Music & EQ"),
        ("♪", "Lyrics"),
        ("⌘", "Stream Deck"),
        ("◈", "Game Mode"),
        ("✦", "Discord RPC")
    ];

    private readonly TextBox _pathBox;
    private readonly SetupToggle _tDesktop;
    private readonly SetupToggle _tStartMenu;
    private readonly SetupToggle _tStartup;
    private readonly SetupToggle _tLaunch;
    private readonly SetupButton _btnBrowse;
    private readonly SetupButton _btnInstall;
    private readonly System.Windows.Forms.Timer _animTimer;

    private float _phase;
    private float _targetProgress;
    private float _visualProgress;
    private string _statusText = "Ready to install all 6 modular desktop widgets.";
    private bool _installing;
    private bool _installed;
    private bool _failed;
    private bool _hoverClose;
    private bool _hoverMin;

    public InstallerForm()
    {
        Text = $"Wonder Widgets Setup v{Program.InstallerVersion}";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(640, 530);
        BackColor = SetupTheme.BgWindow;
        ForeColor = SetupTheme.TextMain;
        DoubleBuffered = true;

        try
        {
            using var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WonderWidgets.Installer.app.ico");
            if (iconStream != null) Icon = new Icon(iconStream);
        }
        catch { }

        // Path input inside custom rounded dark container
        var pathHost = new Panel
        {
            Location = new Point(44, 240),
            Size = new Size(444, 36),
            BackColor = SetupTheme.BgInput
        };
        pathHost.Paint += (_, e) =>
        {
            SetupTheme.SetupGfx(e.Graphics);
            using var p = SetupTheme.RoundRect(new RectangleF(0.5f, 0.5f, pathHost.Width - 1.5f, pathHost.Height - 1.5f), 10);
            using var pen = new Pen(SetupTheme.BorderLit, 1f);
            e.Graphics.DrawPath(pen, p);
        };
        _pathBox = new TextBox
        {
            Text = Program.DefaultInstallDir(),
            BorderStyle = BorderStyle.None,
            BackColor = SetupTheme.BgInput,
            ForeColor = SetupTheme.TextMain,
            Font = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel),
            Location = new Point(12, 9),
            Size = new Size(420, 20)
        };
        pathHost.Controls.Add(_pathBox);
        Controls.Add(pathHost);

        _btnBrowse = new SetupButton("Browse", 98, 36) { Location = new Point(498, 240) };
        _btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _pathBox.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                _pathBox.Text = dlg.SelectedPath;
        };
        Controls.Add(_btnBrowse);

        // 2x2 Animated Toggle Switches
        _tDesktop   = new SetupToggle("Create Desktop shortcut", true, 260)      { Location = new Point(44, 298) };
        _tStartMenu = new SetupToggle("Create Start Menu shortcut", true, 260)   { Location = new Point(324, 298) };
        _tStartup   = new SetupToggle("Start with Windows", true, 260)           { Location = new Point(44, 338) };
        _tLaunch    = new SetupToggle("Launch after installation", true, 260)    { Location = new Point(324, 338) };
        Controls.AddRange([_tDesktop, _tStartMenu, _tStartup, _tLaunch]);

        _btnInstall = new SetupButton("Install Wonder Widgets", 220, 40, primary: true) { Location = new Point(392, 464) };
        _btnInstall.Click += OnInstallClick;
        Controls.Add(_btnInstall);

        _animTimer = new System.Windows.Forms.Timer { Interval = 24 };
        _animTimer.Tick += (_, _) =>
        {
            _phase = (_phase + 0.035f) % (MathF.PI * 2f);
            if (MathF.Abs(_targetProgress - _visualProgress) > 0.1f)
                _visualProgress += (_targetProgress - _visualProgress) * 0.18f;
            else
                _visualProgress = _targetProgress;
            Invalidate(new Rectangle(0, 0, Width, 200));
            Invalidate(new Rectangle(0, 392, Width, 66));
        };
        _animTimer.Start();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        int corner = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(Handle, 33, ref corner, sizeof(int));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _animTimer.Stop(); _animTimer.Dispose(); }
        base.Dispose(disposing);
    }

    private Rectangle CloseBtnRect => new(Width - 44, 12, 30, 28);
    private Rectangle MinBtnRect => new(Width - 78, 12, 30, 28);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool hc = CloseBtnRect.Contains(e.Location);
        bool hm = MinBtnRect.Contains(e.Location);
        if (hc != _hoverClose || hm != _hoverMin)
        {
            _hoverClose = hc;
            _hoverMin = hm;
            Cursor = (hc || hm) ? Cursors.Hand : Cursors.Default;
            Invalidate(new Rectangle(Width - 90, 0, 90, 48));
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (CloseBtnRect.Contains(e.Location))
            {
                if (!_installing) Close();
                return;
            }
            if (MinBtnRect.Contains(e.Location))
            {
                WindowState = FormWindowState.Minimized;
                return;
            }
            if (e.Y < 180)
            {
                ReleaseCapture();
                SendMessage(Handle, 0x00A1, 2, 0); // HT_CAPTION drag
                return;
            }
        }
        base.OnMouseDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        SetupTheme.SetupGfx(g);

        // 1. Animated Emerald Aurora Hero Glow
        float driftX = MathF.Sin(_phase) * 42f;
        float driftY = MathF.Cos(_phase * 0.7f) * 14f;
        using (var gp = new GraphicsPath())
        {
            gp.AddEllipse(80f + driftX, -90f + driftY, 480f, 240f);
            using var pgb = new PathGradientBrush(gp)
            {
                CenterColor = Color.FromArgb(46, SetupTheme.Brand500),
                SurroundColors = [Color.FromArgb(0, SetupTheme.Brand500)]
            };
            g.FillPath(pgb, gp);
        }

        // Window controls (— and ×)
        using (var fWin = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            if (_hoverMin)
            {
                using var mp = SetupTheme.RoundRect(MinBtnRect, 8);
                using var mb = new SolidBrush(SetupTheme.BgHover);
                g.FillPath(mb, mp);
            }
            using (var mTxt = new SolidBrush(_hoverMin ? SetupTheme.TextMain : SetupTheme.TextMuted))
                g.DrawString("—", fWin, mTxt, MinBtnRect, fmtC);

            if (_hoverClose)
            {
                using var cp = SetupTheme.RoundRect(CloseBtnRect, 8);
                using var cb = new SolidBrush(Color.FromArgb(65, SetupTheme.Danger));
                g.FillPath(cb, cp);
            }
            using (var cTxt = new SolidBrush(_hoverClose ? SetupTheme.Danger : SetupTheme.TextMuted))
                g.DrawString("✕", fWin, cTxt, CloseBtnRect, fmtC);
        }

        // 2. Branded Hero Header
        var emblem = new RectangleF(28, 28, 46, 46);
        using (var eg = SetupTheme.RoundRect(new RectangleF(24, 24, 54, 54), 16))
        using (var egb = new SolidBrush(Color.FromArgb(42, SetupTheme.Brand500)))
            g.FillPath(egb, eg);
        using (var ep = SetupTheme.RoundRect(emblem, 13))
        using (var eGrad = new LinearGradientBrush(emblem, SetupTheme.Brand600, SetupTheme.Brand300, -45f))
            g.FillPath(eGrad, ep);
        using (var barBr = new SolidBrush(SetupTheme.BgWindow))
        {
            g.FillRectangle(barBr, 40f, 48f, 4.5f, 14f);
            g.FillRectangle(barBr, 48.5f, 39f, 5.0f, 23f);
            g.FillRectangle(barBr, 57.5f, 44f, 4.5f, 18f);
        }

        using (var fHero = new Font("Segoe UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fSub = new Font("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var bMain = new SolidBrush(SetupTheme.TextMain))
        using (var bBrand = new SolidBrush(SetupTheme.Brand500))
        using (var bMuted = new SolidBrush(SetupTheme.TextMuted))
        {
            g.DrawString("WONDER", fHero, bMain, 88, 28);
            g.DrawString("WIDGETS", fHero, bBrand, 192, 28);
            g.DrawString("Modular Desktop Widgets Suite  •  No Admin Required", fSub, bMuted, 89, 58);

            // Version pill
            var vp = new RectangleF(302, 32, 56, 22);
            using var vPath = SetupTheme.RoundRect(vp, 11);
            using var vBg = new SolidBrush(Color.FromArgb(26, SetupTheme.Brand500));
            using var vBd = new Pen(Color.FromArgb(80, SetupTheme.Brand500), 1f);
            using var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var fVer = new Font("Segoe UI Semibold", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
            g.FillPath(vBg, vPath);
            g.DrawPath(vBd, vPath);
            g.DrawString($"v{Program.InstallerVersion}", fVer, bBrand, vp, fmtC);
        }

        // 3. Interactive Addon Chips Row (light up sequentially during install!)
        float chipX = 28f;
        float chipY = 102f;
        using (var fChip = new Font("Segoe UI Semibold", 11f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            int litCount = _installed ? AddonChips.Length : (_installing ? (int)MathF.Ceiling((_visualProgress / 100f) * AddonChips.Length) : AddonChips.Length);
            for (int i = 0; i < AddonChips.Length; i++)
            {
                string label = $"{AddonChips[i].Glyph}  {AddonChips[i].Name}";
                float cw = g.MeasureString(label, fChip).Width + 16f;
                if (chipX + cw > Width - 28f)
                {
                    chipX = 28f;
                    chipY += 32f;
                }
                bool active = i < litCount;
                var cr = new RectangleF(chipX, chipY, cw, 25f);
                using var cp = SetupTheme.RoundRect(cr, 12.5f);
                using var cBg = new SolidBrush(active ? Color.FromArgb(_installing || _installed ? 38 : 20, SetupTheme.Brand500) : SetupTheme.BgCard);
                using var cBd = new Pen(active ? Color.FromArgb(_installing || _installed ? 120 : 60, SetupTheme.Brand500) : SetupTheme.Border, 1f);
                using var cTxt = new SolidBrush(active ? SetupTheme.Brand300 : SetupTheme.TextMuted);
                g.FillPath(cBg, cp);
                g.DrawPath(cBd, cp);
                g.DrawString(label, fChip, cTxt, cr, fmtC);
                chipX += cw + 8f;
            }
        }

        // 4. Main Settings Glass Card
        var cardR = new RectangleF(28, 196, Width - 56, 190);
        using (var cardP = SetupTheme.RoundRect(cardR, 16))
        {
            using (var fill = new LinearGradientBrush(cardR, SetupTheme.BgCardTop, SetupTheme.BgCard, 90f))
                g.FillPath(fill, cardP);
            using (var rim = new Pen(Color.FromArgb(45, SetupTheme.Brand300), 1f))
                g.DrawLine(rim, cardR.X + 16, cardR.Y + 1f, cardR.Right - 16, cardR.Y + 1f);
            using (var bd = new Pen(SetupTheme.Border, 1f))
                g.DrawPath(bd, cardP);
        }

        using (var fLbl = new Font("Segoe UI Semibold", 11.5f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var bMuted = new SolidBrush(SetupTheme.TextMuted))
            g.DrawString("INSTALL LOCATION", fLbl, bMuted, 44, 216);

        // 5. Luminous Shimmer Progress Bar + Live Status
        using (var fSt = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var fPct = new Font("Consolas", 12f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var bSt = new SolidBrush(_failed ? SetupTheme.Danger : (_installed ? SetupTheme.Brand400 : SetupTheme.TextMuted)))
        using (var bPct = new SolidBrush(SetupTheme.Brand400))
        using (var rFmt = new StringFormat { Alignment = StringAlignment.Far })
        {
            g.DrawString(_statusText, fSt, bSt, new RectangleF(28, 404, Width - 120, 20));
            if (_installing || _installed)
                g.DrawString($"{(int)MathF.Round(_visualProgress)}%", fPct, bPct, new RectangleF(Width - 100, 404, 72, 20), rFmt);
        }

        var trackR = new RectangleF(28, 430, Width - 56, 10);
        using (var tp = SetupTheme.RoundRect(trackR, 5))
        using (var tBg = new SolidBrush(SetupTheme.BgInput))
        using (var tBd = new Pen(SetupTheme.Border, 1f))
        {
            g.FillPath(tBg, tp);
            g.DrawPath(tBd, tp);

            if (_visualProgress > 0.5f)
            {
                float fw = MathF.Max(10f, trackR.Width * Math.Clamp(_visualProgress, 0f, 100f) / 100f);
                var fillR = new RectangleF(trackR.X, trackR.Y, fw, trackR.Height);
                using var fp = SetupTheme.RoundRect(fillR, 5);
                using var fGlow = new SolidBrush(Color.FromArgb(42, SetupTheme.Brand500));
                g.FillRectangle(fGlow, fillR.X, fillR.Y - 2f, fillR.Width, fillR.Height + 4f);
                using var fGrad = new LinearGradientBrush(trackR, SetupTheme.Brand600, SetupTheme.Brand300, 0f);
                g.FillPath(fGrad, fp);

                // Shimmer sweep while installing
                if (_installing)
                {
                    var st = g.Save();
                    g.SetClip(fp);
                    float sweepX = trackR.X + ((_phase / (MathF.PI * 2f)) * (fw + 120f)) - 60f;
                    var swR = new RectangleF(sweepX, trackR.Y, 60f, trackR.Height);
                    using var swBr = new LinearGradientBrush(swR, Color.FromArgb(0, 255, 255, 255), Color.FromArgb(145, 255, 255, 255), 0f);
                    g.FillRectangle(swBr, swR);
                    g.Restore(st);
                }
            }
        }

        // Bottom left subtle footer note
        using (var fFoot = new Font("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var bMuted = new SolidBrush(SetupTheme.TextMuted))
            g.DrawString("Your existing Config\\ settings are always preserved.", fFoot, bMuted, 28, 478);

        // Outer window subtle emerald hairline frame
        using (var frameP = SetupTheme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12))
        using (var framePen = new Pen(Color.FromArgb(90, SetupTheme.BorderLit), 1f))
            g.DrawPath(framePen, frameP);
    }

    private async void OnInstallClick(object? sender, EventArgs e)
    {
        if (_installed)
        {
            Close();
            return;
        }

        string target = _pathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(target)) return;

        _installing = true;
        _failed = false;
        _btnInstall.Enabled = false;
        _btnBrowse.Enabled = false;
        _pathBox.Enabled = false;
        _tDesktop.Enabled = false;
        _tStartMenu.Enabled = false;
        _tStartup.Enabled = false;
        _tLaunch.Enabled = false;

        bool desk = _tDesktop.Checked;
        bool sm = _tStartMenu.Checked;
        bool startup = _tStartup.Checked;
        bool launch = _tLaunch.Checked;

        try
        {
            await Task.Run(() =>
            {
                InstallEngine.Install(target, desk, sm, startup, (pct, msg) =>
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke(() =>
                    {
                        _targetProgress = pct;
                        _statusText = msg;
                        Invalidate();
                    });
                });
            });

            _installing = false;
            _installed = true;
            _targetProgress = 100f;
            _visualProgress = 100f;
            _btnInstall.Text = "Finish";
            _btnInstall.Enabled = true;
            Invalidate();

            if (launch)
            {
                await Task.Delay(450);
                string exe = Path.Combine(target, "WonderWidgets.exe");
                if (File.Exists(exe))
                    Process.Start(new ProcessStartInfo("explorer.exe", exe) { WorkingDirectory = target });
                Close();
            }
        }
        catch (Exception ex)
        {
            _installing = false;
            _failed = true;
            _statusText = $"Install failed: {ex.Message}";
            _btnInstall.Enabled = true;
            _btnBrowse.Enabled = true;
            _pathBox.Enabled = true;
            _tDesktop.Enabled = true;
            _tStartMenu.Enabled = true;
            _tStartup.Enabled = true;
            _tLaunch.Enabled = true;
            Invalidate();
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
}
