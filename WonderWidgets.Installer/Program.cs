using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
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
            return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "2.4.0";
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
            // Schedule folder cleanup after this process exits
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

        progress?.Invoke(25, "Extracting Wonder Widgets & addons...");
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

                // Never overwrite user's personal Config\ folder on update!
                string norm = entry.FullName.Replace('/', '\\');
                if (norm.StartsWith("Config\\", StringComparison.OrdinalIgnoreCase)) continue;

                string destPath = Path.Combine(targetDir, norm);
                string? dir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                entry.ExtractToFile(destPath, overwrite: true);
                int pct = 25 + (int)(idx * 55.0 / total);
                progress?.Invoke(pct, $"Installing {entry.Name}...");
            }
        }

        // Copy this installer as Uninstall.exe inside install folder so Add/Remove Programs can run it cleanly
        progress?.Invoke(84, "Registering application...");
        string? selfExe = Environment.ProcessPath;
        string uninstallerPath = Path.Combine(targetDir, "Uninstall.exe");
        if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe) && !selfExe.Equals(uninstallerPath, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Copy(selfExe, uninstallerPath, overwrite: true); } catch { }
        }

        string appExe = Path.Combine(targetDir, "WonderWidgets.exe");

        progress?.Invoke(90, "Creating shortcuts...");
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

        // Register in Windows Installed Apps (per-user, no UAC needed)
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

        progress?.Invoke(100, "Installation complete!");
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

internal sealed class InstallerForm : Form
{
    private static readonly Color BgWindow = Color.FromArgb(11, 15, 13);
    private static readonly Color BgCard = Color.FromArgb(18, 25, 21);
    private static readonly Color BgInput = Color.FromArgb(14, 20, 17);
    private static readonly Color Brand = Color.FromArgb(59, 255, 83);
    private static readonly Color TextMain = Color.FromArgb(240, 246, 242);
    private static readonly Color TextMuted = Color.FromArgb(142, 162, 150);
    private static readonly Color BorderCol = Color.FromArgb(38, 54, 44);

    private readonly TextBox _pathBox;
    private readonly CheckBox _chkDesktop;
    private readonly CheckBox _chkStartMenu;
    private readonly CheckBox _chkStartup;
    private readonly CheckBox _chkLaunch;
    private readonly Label _statusLbl;
    private readonly Panel _progressTrack;
    private readonly Button _btnInstall;
    private readonly Button _btnBrowse;
    private int _progressPct;
    private bool _installed;

    public InstallerForm()
    {
        Text = $"Wonder Widgets Setup v{Program.InstallerVersion}";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(540, 440);
        BackColor = BgWindow;
        ForeColor = TextMain;
        DoubleBuffered = true;

        try
        {
            using var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WonderWidgets.Installer.app.ico");
            if (iconStream != null) Icon = new Icon(iconStream);
        }
        catch { }

        // Title
        Controls.Add(new Label
        {
            Text = "✦  Wonder Widgets",
            Location = new Point(28, 24),
            AutoSize = true,
            ForeColor = Brand,
            Font = new Font("Segoe UI Semibold", 18f, FontStyle.Bold)
        });
        Controls.Add(new Label
        {
            Text = $"Version {Program.InstallerVersion}  •  Modular Desktop Widgets Suite",
            Location = new Point(30, 58),
            AutoSize = true,
            ForeColor = TextMuted,
            Font = new Font("Segoe UI", 9.5f)
        });

        // Install directory card
        var card = new Panel
        {
            Location = new Point(28, 92),
            Size = new Size(468, 214),
            BackColor = BgCard
        };
        card.Paint += (_, e) =>
        {
            using var p = new Pen(BorderCol, 1f);
            e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1);
        };

        card.Controls.Add(new Label
        {
            Text = "Install Location (no admin privileges required)",
            Location = new Point(16, 14),
            AutoSize = true,
            ForeColor = TextMuted,
            Font = new Font("Segoe UI", 8.5f)
        });

        _pathBox = new TextBox
        {
            Text = Program.DefaultInstallDir(),
            Location = new Point(16, 36),
            Size = new Size(344, 28),
            BackColor = BgInput,
            ForeColor = TextMain,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 9.5f)
        };

        _btnBrowse = new Button
        {
            Text = "Browse...",
            Location = new Point(368, 35),
            Size = new Size(84, 28),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(26, 36, 30),
            ForeColor = TextMain,
            Cursor = Cursors.Hand
        };
        _btnBrowse.FlatAppearance.BorderColor = BorderCol;
        _btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _pathBox.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                _pathBox.Text = dlg.SelectedPath;
        };

        _chkDesktop = MakeCheck("Create Desktop shortcut", 16, 78, true);
        _chkStartMenu = MakeCheck("Create Start Menu shortcut", 16, 108, true);
        _chkStartup = MakeCheck("Start Wonder Widgets with Windows", 16, 138, true);
        _chkLaunch = MakeCheck("Launch Wonder Widgets after installation", 16, 168, true);

        card.Controls.AddRange([_pathBox, _btnBrowse, _chkDesktop, _chkStartMenu, _chkStartup, _chkLaunch]);
        Controls.Add(card);

        // Status + Progress bar
        _statusLbl = new Label
        {
            Text = "Ready to install Clock, Music, Lyrics, Equalizer, Stream Deck, Game Mode & Discord RPC.",
            Location = new Point(28, 318),
            Size = new Size(468, 20),
            ForeColor = TextMuted,
            Font = new Font("Segoe UI", 8.5f)
        };
        Controls.Add(_statusLbl);

        _progressTrack = new Panel
        {
            Location = new Point(28, 342),
            Size = new Size(468, 8),
            BackColor = Color.FromArgb(24, 34, 28)
        };
        _progressTrack.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (_progressPct > 0)
            {
                int w = (int)(_progressTrack.Width * Math.Clamp(_progressPct, 0, 100) / 100f);
                using var br = new SolidBrush(Brand);
                e.Graphics.FillRectangle(br, 0, 0, w, _progressTrack.Height);
            }
        };
        Controls.Add(_progressTrack);

        _btnInstall = new Button
        {
            Text = "Install Wonder Widgets",
            Location = new Point(316, 362),
            Size = new Size(180, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = Brand,
            ForeColor = Color.FromArgb(9, 14, 11),
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        _btnInstall.FlatAppearance.BorderSize = 0;
        _btnInstall.Click += OnInstallClick;
        Controls.Add(_btnInstall);
    }

    private static CheckBox MakeCheck(string text, int x, int y, bool isChecked) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        Checked = isChecked,
        ForeColor = TextMain,
        BackColor = Color.Transparent,
        Font = new Font("Segoe UI", 9.5f)
    };

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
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

        _btnInstall.Enabled = false;
        _btnBrowse.Enabled = false;
        _pathBox.Enabled = false;

        bool desk = _chkDesktop.Checked;
        bool sm = _chkStartMenu.Checked;
        bool startup = _chkStartup.Checked;
        bool launch = _chkLaunch.Checked;

        try
        {
            await Task.Run(() =>
            {
                InstallEngine.Install(target, desk, sm, startup, (pct, msg) =>
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke(() =>
                    {
                        _progressPct = pct;
                        _statusLbl.Text = msg;
                        _progressTrack.Invalidate();
                    });
                });
            });

            _installed = true;
            _statusLbl.ForeColor = Brand;
            _btnInstall.Text = "Finish";
            _btnInstall.Enabled = true;

            if (launch)
            {
                string exe = Path.Combine(target, "WonderWidgets.exe");
                if (File.Exists(exe))
                    Process.Start(new ProcessStartInfo("explorer.exe", exe) { WorkingDirectory = target });
                Close();
            }
        }
        catch (Exception ex)
        {
            _statusLbl.ForeColor = Color.FromArgb(248, 113, 113);
            _statusLbl.Text = $"Install failed: {ex.Message}";
            _btnInstall.Enabled = true;
            _btnBrowse.Enabled = true;
            _pathBox.Enabled = true;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
