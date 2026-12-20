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

        if (!EnsureWriteAccess(targetDir))
        {
            RelaunchElevated(targetDir);
            return;
        }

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

                ExtractEntryWithRetry(entry, destPath);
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

    private static bool EnsureWriteAccess(string targetDir)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            string probe = Path.Combine(targetDir, $".ww_write_probe_{Environment.ProcessId}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static void RelaunchElevated(string targetDir)
    {
        string? selfExe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(selfExe))
            throw new UnauthorizedAccessException($"Administrator permission is required to write to '{targetDir}'.");

        var proc = Process.Start(new ProcessStartInfo(selfExe)
        {
            Arguments = $"--update \"{targetDir}\"",
            UseShellExecute = true,
            Verb = "runas"
        });
        proc?.WaitForExit();
        if (proc != null && proc.ExitCode != 0)
            throw new UnauthorizedAccessException($"Elevated update failed (exit code {proc.ExitCode}).");
        Environment.Exit(0);
    }

    private static void ExtractEntryWithRetry(ZipArchiveEntry entry, string destPath)
    {
        Exception? lastErr = null;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                if (File.Exists(destPath))
                {
                    var attrs = File.GetAttributes(destPath);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(destPath, attrs & ~FileAttributes.ReadOnly);
                }
                entry.ExtractToFile(destPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                lastErr = ex;
                if (attempt == 2) StopRunningApp();
                Thread.Sleep(250);
            }
        }
        throw lastErr ?? new IOException($"Could not write '{destPath}'.");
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
    public static readonly Color Canvas              = Color.FromArgb(12, 13, 12);         // #0C0D0C
    public static readonly Color Surface1            = Color.FromArgb(19, 21, 19);         // #131513
    public static readonly Color Surface2            = Color.FromArgb(27, 30, 27);         // #1B1E1B
    public static readonly Color BorderDefault       = Color.FromArgb(20, 240, 245, 235);  // rgba(240,245,235,0.08)
    public static readonly Color BorderHover         = Color.FromArgb(46, 240, 245, 235);  // rgba(240,245,235,0.18)
    public static readonly Color BorderDefaultOpaque = Color.FromArgb(37, 40, 37);         // #252825
    public static readonly Color BorderHoverOpaque   = Color.FromArgb(60, 64, 59);         // #3C403B
    public static readonly Color TextPrimary         = Color.FromArgb(242, 244, 240);      // #F2F4F0
    public static readonly Color TextSecondary       = Color.FromArgb(155, 160, 151);      // #9BA097
    public static readonly Color TextMetadata        = Color.FromArgb(95, 100, 92);        // #5F645C
    public static readonly Color Accent              = Color.FromArgb(180, 240, 48);       // #B4F030
    public static readonly Color AccentHover         = Color.FromArgb(160, 217, 36);       // #A0D924
    public static readonly Color AccentTint          = Color.FromArgb(26, 180, 240, 48);   // 10%
    public static readonly Color AccentBorderTint    = Color.FromArgb(77, 180, 240, 48);   // 30%
    public static readonly Color TextOnAccent        = Color.FromArgb(12, 13, 12);         // #0C0D0C
    public static readonly Color Success             = Color.FromArgb(76, 184, 106);       // #4CB86A
    public static readonly Color Danger              = Color.FromArgb(217, 75, 75);        // #D94B4B
    public static readonly Color DangerTint          = Color.FromArgb(26, 217, 75, 75);

    public const float RadiusCard    = 6f;
    public const float RadiusControl = 4f;
    public const float RadiusBadge   = 2f;
    public const int TransitionMs    = 150;

    public static readonly string UiFamily      = ResolveFont("Instrument Sans", "Inter", "Segoe UI Variable Text", "Segoe UI");
    public static readonly string DisplayFamily = ResolveFont("Instrument Sans SemiBold", "Inter SemiBold", "Segoe UI Semibold", "Segoe UI");
    public static readonly string MonoFamily    = ResolveFont("JetBrains Mono", "Cascadia Mono", "Consolas");

    private static FontStyle SemiBoldStyle(string fam) =>
        fam.Contains("Semibold", StringComparison.OrdinalIgnoreCase) ? FontStyle.Regular : FontStyle.Bold;

    public static readonly Font FontTitle   = new(DisplayFamily, 20f, SemiBoldStyle(DisplayFamily), GraphicsUnit.Pixel);
    public static readonly Font FontSection = new(DisplayFamily, 13.5f, SemiBoldStyle(DisplayFamily), GraphicsUnit.Pixel);
    public static readonly Font FontBody    = new(UiFamily, 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    public static readonly Font FontSmall   = new(UiFamily, 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    public static readonly Font FontMicro   = new(MonoFamily, 11f, FontStyle.Regular, GraphicsUnit.Pixel);

    private static string ResolveFont(params string[] candidates)
    {
        try
        {
            using var fc = new InstalledFontCollection();
            foreach (var c in candidates)
                foreach (var f in fc.Families)
                    if (string.Equals(f.Name, c, StringComparison.OrdinalIgnoreCase)) return f.Name;
        }
        catch { }
        return candidates[^1];
    }

    public static float EaseMechanical(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        if (t <= 0f) return 0f;
        if (t >= 1f) return 1f;
        float u = t;
        for (int i = 0; i < 4; i++)
        {
            float inv = 1f - u;
            float x = 0.6f * inv * inv * u + u * u * u;
            float dx = 0.6f * inv * (inv - 2f * u) + 3f * u * u;
            if (MathF.Abs(dx) < 1e-5f) break;
            u = Math.Clamp(u - (x - t) / dx, 0f, 1f);
        }
        return u * u * (3f - 2f * u);
    }

    public static Color LerpColor(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            (int)MathF.Round(a.A + (b.A - a.A) * t),
            (int)MathF.Round(a.R + (b.R - a.R) * t),
            (int)MathF.Round(a.G + (b.G - a.G) * t),
            (int)MathF.Round(a.B + (b.B - a.B) * t));
    }

    public static void DrawTracked(Graphics g, string text, Font font, Brush brush, float x, float y, float trackingEm)
    {
        if (string.IsNullOrEmpty(text)) return;
        float extraPx = font.Size * trackingEm;
        using var fmt = StringFormat.GenericTypographic;
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        float cx = x;
        for (int i = 0; i < text.Length; i++)
        {
            string ch = text.Substring(i, 1);
            g.DrawString(ch, font, brush, cx, y, fmt);
            cx += g.MeasureString(ch, font, PointF.Empty, fmt).Width + extraPx;
        }
    }

    public static float MeasureTracked(Graphics g, string text, Font font, float trackingEm)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        float extraPx = font.Size * trackingEm;
        using var fmt = StringFormat.GenericTypographic;
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        float w = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            w += g.MeasureString(text.Substring(i, 1), font, PointF.Empty, fmt).Width;
            if (i < text.Length - 1) w += extraPx;
        }
        return w;
    }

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
    private float _anim, _animFrom;
    private long _animStartMs;
    private readonly System.Windows.Forms.Timer _timer;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set { if (_checked != value) { _checked = value; StartAnim(); } }
    }

    public SetupToggle(string text, bool initial, int width)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Text = text;
        _checked = initial;
        _anim = initial ? 1f : 0f;
        Size = new Size(width, 28);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;

        _timer = new System.Windows.Forms.Timer { Interval = 16 };
        _timer.Tick += (_, _) =>
        {
            float target = _checked ? 1f : 0f;
            float t = (Environment.TickCount64 - _animStartMs) / (float)SetupTheme.TransitionMs;
            if (t >= 1f) { _anim = target; _timer.Stop(); }
            else _anim = _animFrom + (target - _animFrom) * SetupTheme.EaseMechanical(t);
            Invalidate();
        };
    }

    private void StartAnim()
    {
        _animFrom = _anim;
        _animStartMs = Environment.TickCount64;
        _timer.Start();
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnClick(EventArgs e) { if (!Enabled) return; _checked = !_checked; StartAnim(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Stop(); _timer.Dispose(); }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        SetupTheme.SetupGfx(g);

        const float tw = 38f, th = 20f;
        float py = (Height - th) * 0.5f;
        var track = new RectangleF(1f, py, tw, th);
        using var tp = SetupTheme.RoundRect(track, SetupTheme.RadiusControl);

        Color fillCol = SetupTheme.LerpColor(SetupTheme.Surface2, SetupTheme.Accent, _anim);
        Color bdCol = _anim > 0.5f ? SetupTheme.Accent : (_hover ? SetupTheme.BorderHover : SetupTheme.BorderDefault);
        using (var bg = new SolidBrush(fillCol)) g.FillPath(bg, tp);
        using (var bd = new Pen(bdCol, 1f)) g.DrawPath(bd, tp);

        const float thumbSz = 14f;
        float tx = track.X + 3f + (track.Width - thumbSz - 6f) * _anim;
        var thumbR = new RectangleF(tx, py + 3f, thumbSz, thumbSz);
        using var thP = SetupTheme.RoundRect(thumbR, SetupTheme.RadiusBadge);
        Color thCol = SetupTheme.LerpColor(_hover ? SetupTheme.TextPrimary : SetupTheme.TextSecondary, SetupTheme.TextOnAccent, _anim);
        using var thB = new SolidBrush(thCol);
        g.FillPath(thB, thP);

        using var tb = new SolidBrush(_checked || _hover ? SetupTheme.TextPrimary : SetupTheme.TextSecondary);
        using var fmt = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(Text, SetupTheme.FontBody, tb, new RectangleF(tw + 10, 0, Width - tw - 10, Height), fmt);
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
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var p = SetupTheme.RoundRect(r, SetupTheme.RadiusControl);

        if (!Enabled)
        {
            using var bg = new SolidBrush(SetupTheme.Surface2);
            using var bd = new Pen(SetupTheme.BorderDefault, 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);
        }
        else if (_primary)
        {
            using var bg = new SolidBrush(_pressed || _hover ? SetupTheme.AccentHover : SetupTheme.Accent);
            g.FillPath(bg, p);
        }
        else
        {
            using var bg = new SolidBrush(_pressed ? SetupTheme.Surface1 : SetupTheme.Surface2);
            using var bd = new Pen(_hover ? SetupTheme.BorderHover : SetupTheme.BorderDefault, 1f);
            g.FillPath(bg, p);
            g.DrawPath(bd, p);
        }

        Color fg = !Enabled ? SetupTheme.TextMetadata : (_primary ? SetupTheme.TextOnAccent : SetupTheme.TextPrimary);
        using var tb = new SolidBrush(fg);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(Text, SetupTheme.FontSection, tb, r, fmt);
    }
}

internal sealed class InstallerForm : Form
{
    private static readonly string[] ModuleTags =
    [
        "CLOCK", "MUSIC & EQ", "LYRICS", "STREAM DECK", "GAME MODE",
        "DISCORD RPC", "WALLPAPER", "DOCK", "TOOLBAR"
    ];

    private readonly TextBox _pathBox;
    private readonly SetupToggle _tDesktop;
    private readonly SetupToggle _tStartMenu;
    private readonly SetupToggle _tStartup;
    private readonly SetupToggle _tLaunch;
    private readonly SetupButton _btnBrowse;
    private readonly SetupButton _btnInstall;
    private readonly System.Windows.Forms.Timer _progressTimer;

    private float _targetProgress;
    private float _visualProgress;
    private string _statusText = "Ready to install all 9 modular desktop widgets.";
    private bool _installing;
    private bool _installed;
    private bool _failed;
    private bool _hoverClose;
    private bool _hoverMin;
    private bool _pathFocused;

    public InstallerForm()
    {
        Text = $"Wonder Widgets Setup v{Program.InstallerVersion}";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(640, 520);
        BackColor = SetupTheme.Canvas;
        ForeColor = SetupTheme.TextPrimary;
        DoubleBuffered = true;

        try
        {
            using var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WonderWidgets.Installer.app.ico");
            if (iconStream != null) Icon = new Icon(iconStream);
        }
        catch { }

        // Flat Surface2 path input with 4px radius & hairline focus ring
        var pathHost = new Panel
        {
            Location = new Point(44, 236),
            Size = new Size(444, 34),
            BackColor = SetupTheme.Surface1
        };
        pathHost.Paint += (_, e) =>
        {
            SetupTheme.SetupGfx(e.Graphics);
            var r = new RectangleF(0.5f, 0.5f, pathHost.Width - 1.5f, pathHost.Height - 1.5f);
            using var p = SetupTheme.RoundRect(r, SetupTheme.RadiusControl);
            using var bg = new SolidBrush(SetupTheme.Surface2);
            using var pen = new Pen(_pathFocused ? SetupTheme.AccentBorderTint : SetupTheme.BorderDefault, 1f);
            e.Graphics.FillPath(bg, p);
            e.Graphics.DrawPath(pen, p);
        };
        _pathBox = new TextBox
        {
            Text = Program.DefaultInstallDir(),
            BorderStyle = BorderStyle.None,
            BackColor = SetupTheme.Surface2,
            ForeColor = SetupTheme.TextPrimary,
            Font = SetupTheme.FontBody,
            Location = new Point(10, 8),
            Size = new Size(424, 18)
        };
        _pathBox.GotFocus += (_, _) => { _pathFocused = true; pathHost.Invalidate(); };
        _pathBox.LostFocus += (_, _) => { _pathFocused = false; pathHost.Invalidate(); };
        pathHost.Controls.Add(_pathBox);
        Controls.Add(pathHost);

        _btnBrowse = new SetupButton("Browse", 98, 34) { Location = new Point(498, 236) };
        _btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _pathBox.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                _pathBox.Text = dlg.SelectedPath;
        };
        Controls.Add(_btnBrowse);

        // 2x2 Mechanical Toggles
        _tDesktop   = new SetupToggle("Create Desktop shortcut", true, 260)    { Location = new Point(44, 294) };
        _tStartMenu = new SetupToggle("Create Start Menu shortcut", true, 260) { Location = new Point(324, 294) };
        _tStartup   = new SetupToggle("Start with Windows", true, 260)         { Location = new Point(44, 332) };
        _tLaunch    = new SetupToggle("Launch after installation", true, 260)  { Location = new Point(324, 332) };
        Controls.AddRange([_tDesktop, _tStartMenu, _tStartup, _tLaunch]);

        _btnInstall = new SetupButton("Install Wonder Widgets", 216, 38, primary: true) { Location = new Point(396, 456) };
        _btnInstall.Click += OnInstallClick;
        Controls.Add(_btnInstall);

        _progressTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _progressTimer.Tick += (_, _) =>
        {
            if (MathF.Abs(_targetProgress - _visualProgress) > 0.2f)
                _visualProgress += (_targetProgress - _visualProgress) * 0.22f;
            else
            {
                _visualProgress = _targetProgress;
                if (!_installing) _progressTimer.Stop();
            }
            Invalidate(new Rectangle(0, 96, Width, 96));
            Invalidate(new Rectangle(0, 392, Width, 56));
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x02000000;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        int corner = 3; // DWMWCP_ROUNDSMALL (tight Precision Matte corner)
        DwmSetWindowAttribute(Handle, 33, ref corner, sizeof(int));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _progressTimer.Stop(); _progressTimer.Dispose(); }
        base.Dispose(disposing);
    }

    private Rectangle CloseBtnRect => new(Width - 40, 12, 28, 28);
    private Rectangle MinBtnRect => new(Width - 72, 12, 28, 28);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool hc = CloseBtnRect.Contains(e.Location);
        bool hm = MinBtnRect.Contains(e.Location);
        if (hc != _hoverClose || hm != _hoverMin)
        {
            _hoverClose = hc;
            _hoverMin = hm;
            Cursor = (hc || hm) ? Cursors.Hand : Cursors.Default;
            Invalidate(new Rectangle(Width - 84, 0, 84, 48));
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
                SendMessage(Handle, 0x00A1, 2, 0);
                return;
            }
        }
        base.OnMouseDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        SetupTheme.SetupGfx(g);

        // Top header band (Surface1 + 1px hairline bottom border — zero aurora blobs, zero gradients)
        using (var hdrBg = new SolidBrush(SetupTheme.Surface1))
            g.FillRectangle(hdrBg, 1, 1, Width - 2, 88);
        using (var hdrDiv = new Pen(SetupTheme.BorderDefault, 1f))
            g.DrawLine(hdrDiv, 1, 89, Width - 2, 89);

        // Window controls (— and ×)
        using (var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            if (_hoverMin)
            {
                using var mp = SetupTheme.RoundRect(MinBtnRect, SetupTheme.RadiusControl);
                using var mb = new SolidBrush(SetupTheme.Surface2);
                g.FillPath(mb, mp);
            }
            using (var mTxt = new SolidBrush(_hoverMin ? SetupTheme.TextPrimary : SetupTheme.TextSecondary))
                g.DrawString("—", SetupTheme.FontBody, mTxt, MinBtnRect, fmtC);

            if (_hoverClose)
            {
                using var cp = SetupTheme.RoundRect(CloseBtnRect, SetupTheme.RadiusControl);
                using var cb = new SolidBrush(SetupTheme.DangerTint);
                g.FillPath(cb, cp);
            }
            using (var cTxt = new SolidBrush(_hoverClose ? SetupTheme.Danger : SetupTheme.TextSecondary))
                g.DrawString("×", SetupTheme.FontTitle, cTxt, CloseBtnRect, fmtC);
        }

        // Crisp 4px-radius flat Signal Lime emblem with dark #0C0D0C bars
        var emblem = new RectangleF(28, 22, 40, 40);
        using (var ep = SetupTheme.RoundRect(emblem, SetupTheme.RadiusControl))
        using (var eBg = new SolidBrush(SetupTheme.Accent))
            g.FillPath(eBg, ep);
        using (var barBr = new SolidBrush(SetupTheme.TextOnAccent))
        {
            g.FillRectangle(barBr, 37.5f, 39.5f, 4.0f, 12.5f);
            g.FillRectangle(barBr, 45.5f, 31.5f, 4.0f, 20.5f);
            g.FillRectangle(barBr, 53.5f, 35.5f, 4.0f, 16.5f);
        }

        using (var bPri = new SolidBrush(SetupTheme.TextPrimary))
        using (var bSec = new SolidBrush(SetupTheme.TextSecondary))
        using (var bMeta = new SolidBrush(SetupTheme.TextMetadata))
        {
            SetupTheme.DrawTracked(g, "Wonder Widgets", SetupTheme.FontTitle, bPri, 80f, 21f, -0.025f);
            float titleW = SetupTheme.MeasureTracked(g, "Wonder Widgets", SetupTheme.FontTitle, -0.025f);

            // 2px micro version badge
            string verStr = $"V{Program.InstallerVersion}";
            float vw = MathF.Max(48f, SetupTheme.MeasureTracked(g, verStr, SetupTheme.FontMicro, 0.08f) + 12f);
            var vp = new RectangleF(80f + titleW + 12f, 23f, vw, 20f);
            using var vPath = SetupTheme.RoundRect(vp, SetupTheme.RadiusBadge);
            using var vBg = new SolidBrush(SetupTheme.Surface2);
            using var vBd = new Pen(SetupTheme.BorderDefault, 1f);
            g.FillPath(vBg, vPath);
            g.DrawPath(vBd, vPath);
            float vtw = SetupTheme.MeasureTracked(g, verStr, SetupTheme.FontMicro, 0.08f);
            SetupTheme.DrawTracked(g, verStr, SetupTheme.FontMicro, bSec, vp.X + (vp.Width - vtw) * 0.5f, vp.Y + 4f, 0.08f);

            SetupTheme.DrawTracked(g, "MODULAR DESKTOP SUITE  /  NO ADMIN REQUIRED", SetupTheme.FontMicro, bMeta, 80f, 49f, 0.08f);
        }

        // Included module micro tags (2px radius, JetBrains Mono uppercase)
        float chipX = 28f;
        float chipY = 104f;
        int litCount = _installed ? ModuleTags.Length : (_installing ? (int)MathF.Ceiling((_visualProgress / 100f) * ModuleTags.Length) : 0);
        for (int i = 0; i < ModuleTags.Length; i++)
        {
            string label = ModuleTags[i];
            float tw = SetupTheme.MeasureTracked(g, label, SetupTheme.FontMicro, 0.08f);
            float cw = tw + 14f;
            if (chipX + cw > Width - 28f)
            {
                chipX = 28f;
                chipY += 28f;
            }
            bool lit = (_installing || _installed) && i < litCount;
            var cr = new RectangleF(chipX, chipY, cw, 22f);
            using var cp = SetupTheme.RoundRect(cr, SetupTheme.RadiusBadge);
            using var cBg = new SolidBrush(lit ? SetupTheme.AccentTint : SetupTheme.Surface1);
            using var cBd = new Pen(lit ? SetupTheme.AccentBorderTint : SetupTheme.BorderDefault, 1f);
            using var cTxt = new SolidBrush(lit ? SetupTheme.Accent : SetupTheme.TextSecondary);
            g.FillPath(cBg, cp);
            g.DrawPath(cBd, cp);
            SetupTheme.DrawTracked(g, label, SetupTheme.FontMicro, cTxt, cr.X + 7f, cr.Y + 5f, 0.08f);
            chipX += cw + 6f;
        }

        // Flat Surface1 configuration card (6px radius, 1px hairline border)
        var cardR = new RectangleF(28, 192, Width - 56, 186);
        using (var cardP = SetupTheme.RoundRect(cardR, SetupTheme.RadiusCard))
        using (var fill = new SolidBrush(SetupTheme.Surface1))
        using (var bd = new Pen(SetupTheme.BorderDefault, 1f))
        {
            g.FillPath(fill, cardP);
            g.DrawPath(bd, cardP);
        }

        using (var bMeta = new SolidBrush(SetupTheme.TextMetadata))
            SetupTheme.DrawTracked(g, "INSTALL LOCATION", SetupTheme.FontMicro, bMeta, 44f, 212f, 0.08f);

        // Status & flat 4px progress bar (zero glow, zero gradient, zero shimmer)
        using (var bSt = new SolidBrush(_failed ? SetupTheme.Danger : (_installed ? SetupTheme.Success : SetupTheme.TextSecondary)))
        using (var bPct = new SolidBrush(SetupTheme.Accent))
        using (var rFmt = new StringFormat { Alignment = StringAlignment.Far })
        {
            g.DrawString(_statusText, SetupTheme.FontSmall, bSt, new RectangleF(28, 398, Width - 120, 20));
            if (_installing || _installed)
                g.DrawString($"{(int)MathF.Round(_visualProgress)}%", SetupTheme.FontMicro, bPct, new RectangleF(Width - 100, 399, 72, 20), rFmt);
        }

        var trackR = new RectangleF(28, 424, Width - 56, 4);
        using (var tp = SetupTheme.RoundRect(trackR, SetupTheme.RadiusBadge))
        using (var tBg = new SolidBrush(SetupTheme.Surface2))
        {
            g.FillPath(tBg, tp);
            if (_visualProgress > 0.5f)
            {
                float fw = MathF.Max(4f, trackR.Width * Math.Clamp(_visualProgress, 0f, 100f) / 100f);
                var fillR = new RectangleF(trackR.X, trackR.Y, fw, trackR.Height);
                using var fp = SetupTheme.RoundRect(fillR, SetupTheme.RadiusBadge);
                using var fBr = new SolidBrush(_failed ? SetupTheme.Danger : SetupTheme.Accent);
                g.FillPath(fBr, fp);
            }
        }

        // Bottom left footer note
        using (var bMeta = new SolidBrush(SetupTheme.TextMetadata))
            g.DrawString("Your existing Config\\ settings are preserved across updates.", SetupTheme.FontSmall, bMeta, 28, 468);

        // Outer window 1px hairline border
        using (var frameP = SetupTheme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), SetupTheme.RadiusCard))
        using (var framePen = new Pen(SetupTheme.BorderHover, 1f))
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
        _progressTimer.Start();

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
