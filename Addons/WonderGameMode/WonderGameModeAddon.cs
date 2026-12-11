using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderGameModeAddon;

public sealed class WonderGameModeConfig
{
    public bool Enabled { get; set; } = true;
    public bool DetectDirect3DFullscreen { get; set; } = true;
    public bool DetectBorderlessFullscreen { get; set; } = true;
    public List<string> GameApps { get; set; } = [];
    public List<string> NonGameApps { get; set; } = [];
    public List<string> KeepRunningAddonIds { get; set; } = ["wonder-streamdeck"];
}

public sealed class WonderGameModeAddon : IWidgetAddon
{
    public string Id => "wonder-gamemode";
    public string Name => "Game Mode";
    public string Description => "Automatically pauses your desktop widgets while gaming or running fullscreen apps so games get maximum performance, then resumes them seamlessly when you return.";
    public string Version => "1.0";
    public string IconGlyph => "◈";
    public bool EnabledByDefault => false;
    public bool IsRunning => _timer != null;

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private WonderGameModeConfig _cfg = new();
    private System.Windows.Forms.Timer? _timer;

    private bool _isPaused;
    private string _statusText = "Monitoring";
    private Action<string, bool>? _statusUiCallback;
    private IntPtr _cachedFgHwnd;
    private uint _cachedFgPid;
    private string _cachedFgProcName = "";

    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "WonderWidgets", "SearchHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "ApplicationFrameHost", "LockApp", "TextInputHost"
    };

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_gamemode.json");
        LoadConfig();
    }

    public void Start()
    {
        if (IsRunning) return;
        _isPaused = false;
        _statusText = _cfg.Enabled ? "Monitoring" : "Disabled";

        _timer = new System.Windows.Forms.Timer { Interval = 1500 };
        _timer.Tick += (_, _) => EvaluateForegroundApp();
        _timer.Start();
        EvaluateForegroundApp();
    }

    public void Stop()
    {
        if (_timer != null)
        {
            _timer.Stop();
            _timer.Dispose();
            _timer = null;
        }
        if (_isPaused)
        {
            _isPaused = false;
            _host?.SetTemporarySuspend(Id, null);
        }
        _statusText = "Stopped";
    }

    public void AutoCenter() { }

    public void ResetDefaults()
    {
        _cfg = new WonderGameModeConfig();
        SaveConfig();
        EvaluateForegroundApp(forceApply: true);
    }

    private List<string> GetTargetAddonIdsToPause()
    {
        var result = new List<string>();
        if (_host == null) return result;
        foreach (var (id, _, _) in _host.GetInstalledAddons())
        {
            if (id.Equals(Id, StringComparison.OrdinalIgnoreCase)) continue;
            if (_cfg.KeepRunningAddonIds.Any(x => x.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(id);
        }
        return result;
    }

    private void EvaluateForegroundApp(bool forceApply = false)
    {
        if (_host == null) return;

        bool shouldPause = false;
        string reason = _cfg.Enabled ? "Monitoring" : "Disabled";

        if (_cfg.Enabled)
        {
            IntPtr fg = GetForegroundWindow();
            string procName = "";
            if (fg != IntPtr.Zero)
            {
                GetWindowThreadProcessId(fg, out uint pid);
                if (pid != 0)
                {
                    if (fg == _cachedFgHwnd && pid == _cachedFgPid)
                    {
                        procName = _cachedFgProcName;
                    }
                    else
                    {
                        procName = QueryProcessNameFast(pid);
                        _cachedFgHwnd = fg;
                        _cachedFgPid = pid;
                        _cachedFgProcName = procName;
                    }
                }
            }

            bool isShell = string.IsNullOrEmpty(procName) || ShellProcesses.Contains(procName);
            bool isNonGame = !string.IsNullOrEmpty(procName) && _cfg.NonGameApps.Any(w => w.Equals(procName, StringComparison.OrdinalIgnoreCase));
            bool isCustomGame = !string.IsNullOrEmpty(procName) && _cfg.GameApps.Any(b => b.Equals(procName, StringComparison.OrdinalIgnoreCase));

            if (isCustomGame)
            {
                shouldPause = true;
                reason = $"Paused (Game: {procName})";
            }
            else if (!isNonGame && !isShell && fg != IntPtr.Zero)
            {
                bool d3dFull = _cfg.DetectDirect3DFullscreen
                            && SHQueryUserNotificationState(out int qState) == 0
                            && qState == 3; // QUNS_RUNNING_D3D_FULL_SCREEN

                bool coversMonitor = false;
                if (!d3dFull && _cfg.DetectBorderlessFullscreen && GetWindowRect(fg, out var r))
                {
                    bool hasCaption = (GetWindowLong(fg, -16) & 0x00C00000L) == 0x00C00000L;
                    if (!(IsZoomed(fg) && hasCaption))
                    {
                        var mon = Screen.FromHandle(fg).Bounds;
                        coversMonitor = r.Left <= mon.Left && r.Top <= mon.Top && r.Right >= mon.Right && r.Bottom >= mon.Bottom;
                    }
                }

                if (d3dFull || coversMonitor)
                {
                    shouldPause = true;
                    reason = $"Paused (Fullscreen: {procName})";
                }
            }
        }

        if (forceApply || shouldPause != _isPaused || !reason.Equals(_statusText, StringComparison.Ordinal))
        {
            _isPaused = shouldPause;
            _statusText = reason;

            if (shouldPause)
            {
                var ids = GetTargetAddonIdsToPause();
                _host.SetTemporarySuspend(Id, ids);
                if (ids.Count > 0)
                    _statusText = $"{reason} — {ids.Count} widget{(ids.Count == 1 ? "" : "s")}";
            }
            else
            {
                _host.SetTemporarySuspend(Id, null);
            }

            _statusUiCallback?.Invoke(_statusText, _isPaused);
        }
    }

    public Control CreateSettingsView(int contentWidth)
    {
        var scroll = new WonderScrollPanel();
        int cw = Math.Max(480, contentWidth);
        int innerW = cw - 36;
        int halfW = (innerW - 12) / 2;

        void RebuildCards(bool preserveScroll = false)
        {
            var cards = new List<Control>();

            // Header
            var hdr = new Panel { Size = new Size(cw, 66), BackColor = Color.Transparent };
            hdr.Controls.Add(new Label
            {
                Text = "Game Mode",
                Location = new Point(2, 0),
                AutoSize = true,
                ForeColor = WonderTheme.TextMain,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontTitle
            });
            hdr.Controls.Add(new Label
            {
                Text = "Automatically pause selected widgets while gaming or running fullscreen apps",
                Location = new Point(4, 34),
                AutoSize = true,
                ForeColor = WonderTheme.TextMuted,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            });
            var btnReset = new WonderButton("Reset Defaults", 124, 32) { Location = new Point(cw - 124, 6) };
            btnReset.Click += (_, _) => { ResetDefaults(); RebuildCards(preserveScroll: true); };
            hdr.Controls.Add(btnReset);
            cards.Add(hdr);

            // Card 1: Detection & Status
            int detH = _cfg.Enabled ? 132 : 94;
            var cDet = new WonderCard("Detection & Status", cw, detH);

            var tMaster = new WonderToggle("Pause While Gaming / Fullscreen", _cfg.Enabled, 300) { Location = new Point(18, 50) };
            tMaster.Toggled += v =>
            {
                _cfg.Enabled = v;
                SaveConfig();
                EvaluateForegroundApp(forceApply: true);
                RebuildCards(preserveScroll: true);
            };

            var lblState = new Label
            {
                Text = $"●  {_statusText}",
                Location = new Point(326, 54),
                Size = new Size(cw - 344, 22),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = _isPaused ? WonderTheme.Danger : WonderTheme.Brand400,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            };
            _statusUiCallback = (status, paused) =>
            {
                if (lblState.IsDisposed || !lblState.IsHandleCreated) return;
                try
                {
                    lblState.BeginInvoke(() =>
                    {
                        if (lblState.IsDisposed) return;
                        lblState.Text = $"●  {status}";
                        lblState.ForeColor = paused ? WonderTheme.Danger : WonderTheme.Brand400;
                    });
                }
                catch { }
            };
            cDet.Controls.AddRange([tMaster, lblState]);

            if (_cfg.Enabled)
            {
                var tD3d = new WonderToggle("Fullscreen Games", _cfg.DetectDirect3DFullscreen, halfW) { Location = new Point(18, 88) };
                tD3d.Toggled += v => { _cfg.DetectDirect3DFullscreen = v; SaveConfig(); EvaluateForegroundApp(forceApply: true); };

                var tBorderless = new WonderToggle("Borderless Fullscreen", _cfg.DetectBorderlessFullscreen, halfW) { Location = new Point(18 + halfW + 12, 88) };
                tBorderless.Toggled += v => { _cfg.DetectBorderlessFullscreen = v; SaveConfig(); EvaluateForegroundApp(forceApply: true); };

                cDet.Controls.AddRange([tD3d, tBorderless]);
            }
            cards.Add(cDet);

            if (_cfg.Enabled)
            {
                // Card 2: Widgets to Pause
                var otherAddons = (_host?.GetInstalledAddons() ?? [])
                    .Where(a => !a.Id.Equals(Id, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                int rows = Math.Max(1, (otherAddons.Count + 1) / 2);
                int wCardH = 82 + rows * 36;
                var cWidgets = new WonderCard("Widgets to Pause", cw, wCardH);
                cWidgets.Controls.Add(new Label
                {
                    Text = "Choose which widgets automatically pause when a game or fullscreen app is active:",
                    Location = new Point(18, 48),
                    AutoSize = true,
                    ForeColor = WonderTheme.TextMuted,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });

                int wy = 74;
                for (int i = 0; i < otherAddons.Count; i++)
                {
                    var (aId, aName, _) = otherAddons[i];
                    bool pauseThis = !_cfg.KeepRunningAddonIds.Any(x => x.Equals(aId, StringComparison.OrdinalIgnoreCase));
                    int col = i % 2;
                    int row = i / 2;
                    var tog = new WonderToggle(aName, pauseThis, halfW)
                    {
                        Location = new Point(18 + col * (halfW + 12), wy + row * 36)
                    };
                    tog.Toggled += v =>
                    {
                        _cfg.KeepRunningAddonIds.RemoveAll(x => x.Equals(aId, StringComparison.OrdinalIgnoreCase));
                        if (!v) _cfg.KeepRunningAddonIds.Add(aId);
                        SaveConfig();
                        EvaluateForegroundApp(forceApply: true);
                    };
                    cWidgets.Controls.Add(tog);
                }
                cards.Add(cWidgets);

                // Card 3: App Rules
                var cRules = new WonderCard("App Rules", cw, 194);

                cRules.Controls.Add(new Label
                {
                    Text = "Treat as Game (always pause when focused, even windowed):",
                    Location = new Point(18, 50),
                    AutoSize = true,
                    ForeColor = WonderTheme.TextMuted,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });
                string[] gameItems = _cfg.GameApps.Count > 0 ? [.. _cfg.GameApps] : ["(Auto fullscreen only)"];
                var ddGames = new WonderDropdown(gameItems, gameItems[0], innerW - 224, 32) { Location = new Point(18, 72) };

                cRules.Controls.Add(new Label
                {
                    Text = "Ignore / Never Pause (keep widgets running even when fullscreen):",
                    Location = new Point(18, 118),
                    AutoSize = true,
                    ForeColor = WonderTheme.TextMuted,
                    BackColor = Color.Transparent,
                    Font = WonderTheme.FontSmall
                });
                string[] nonGameItems = _cfg.NonGameApps.Count > 0 ? [.. _cfg.NonGameApps] : ["(None)"];
                var ddNonGames = new WonderDropdown(nonGameItems, nonGameItems[0], innerW - 224, 32) { Location = new Point(18, 140) };

                void RefreshDropdowns(string? selGame = null, string? selNonGame = null)
                {
                    string[] gArr = _cfg.GameApps.Count > 0 ? [.. _cfg.GameApps] : ["(Auto fullscreen only)"];
                    ddGames.SetItems(gArr, selGame ?? gArr[0]);
                    string[] ngArr = _cfg.NonGameApps.Count > 0 ? [.. _cfg.NonGameApps] : ["(None)"];
                    ddNonGames.SetItems(ngArr, selNonGame ?? ngArr[0]);
                }

                var btnAddGame = new WonderButton("+ Add", 104, 32, primary: true) { Location = new Point(cw - 232, 72) };
                btnAddGame.Click += (_, _) =>
                {
                    using var dlg = new GameAppPickerDialog("Add App to Treat as Game");
                    if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedProcess))
                    {
                        string proc = NormalizeProcName(dlg.SelectedProcess);
                        if (!string.IsNullOrEmpty(proc))
                        {
                            _cfg.NonGameApps.RemoveAll(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase));
                            if (!_cfg.GameApps.Any(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase)))
                                _cfg.GameApps.Add(proc);
                            SaveConfig();
                            EvaluateForegroundApp(forceApply: true);
                            RefreshDropdowns(selGame: proc);
                        }
                    }
                };

                var btnRemGame = new WonderButton("Remove", 100, 32, danger: true) { Location = new Point(cw - 118, 72) };
                btnRemGame.Click += (_, _) =>
                {
                    if (_cfg.GameApps.RemoveAll(x => x.Equals(ddGames.SelectedItem, StringComparison.OrdinalIgnoreCase)) > 0)
                    {
                        SaveConfig();
                        EvaluateForegroundApp(forceApply: true);
                        RefreshDropdowns();
                    }
                };

                var btnAddNonGame = new WonderButton("+ Add", 104, 32, primary: true) { Location = new Point(cw - 232, 140) };
                btnAddNonGame.Click += (_, _) =>
                {
                    using var dlg = new GameAppPickerDialog("Add App to Never Pause");
                    if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedProcess))
                    {
                        string proc = NormalizeProcName(dlg.SelectedProcess);
                        if (!string.IsNullOrEmpty(proc))
                        {
                            _cfg.GameApps.RemoveAll(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase));
                            if (!_cfg.NonGameApps.Any(x => x.Equals(proc, StringComparison.OrdinalIgnoreCase)))
                                _cfg.NonGameApps.Add(proc);
                            SaveConfig();
                            EvaluateForegroundApp(forceApply: true);
                            RefreshDropdowns(selNonGame: proc);
                        }
                    }
                };

                var btnRemNonGame = new WonderButton("Remove", 100, 32, danger: true) { Location = new Point(cw - 118, 140) };
                btnRemNonGame.Click += (_, _) =>
                {
                    if (_cfg.NonGameApps.RemoveAll(x => x.Equals(ddNonGames.SelectedItem, StringComparison.OrdinalIgnoreCase)) > 0)
                    {
                        SaveConfig();
                        EvaluateForegroundApp(forceApply: true);
                        RefreshDropdowns();
                    }
                };

                cRules.Controls.AddRange([ddGames, btnAddGame, btnRemGame, ddNonGames, btnAddNonGame, btnRemNonGame]);
                cards.Add(cRules);
            }

            scroll.SetContent(cards, gap: 14, preserveScroll: preserveScroll);
        }

        RebuildCards();
        scroll.Disposed += (_, _) => _statusUiCallback = null;
        return scroll;
    }

    private static string NormalizeProcName(string raw)
    {
        string s = raw.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        return s.Trim();
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                _cfg = JsonSerializer.Deserialize<WonderGameModeConfig>(File.ReadAllText(_cfgPath)) ?? new WonderGameModeConfig();
            }
            else if (_host != null)
            {
                // One-time migration of existing GameApps / NonGameApps from Equalizer config
                string eqPath = Path.Combine(_host.ConfigDirectory, "wonder_equalizer.json");
                if (File.Exists(eqPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(eqPath));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("PauseWhileGaming", out var pwg) && pwg.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        _cfg.Enabled = pwg.GetBoolean();
                    if (root.TryGetProperty("GameApps", out var ga) && ga.ValueKind == JsonValueKind.Array)
                        foreach (var el in ga.EnumerateArray())
                            if (el.GetString() is string s && !string.IsNullOrWhiteSpace(s)) _cfg.GameApps.Add(s);
                    if (root.TryGetProperty("NonGameApps", out var nga) && nga.ValueKind == JsonValueKind.Array)
                        foreach (var el in nga.EnumerateArray())
                            if (el.GetString() is string s && !string.IsNullOrWhiteSpace(s)) _cfg.NonGameApps.Add(s);
                    SaveConfig();
                }
            }
            _cfg.GameApps ??= [];
            _cfg.NonGameApps ??= [];
            _cfg.KeepRunningAddonIds ??= ["wonder-streamdeck"];
        }
        catch
        {
            _cfg = new WonderGameModeConfig();
        }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    private static string QueryProcessNameFast(uint pid)
    {
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return "";
        try
        {
            var sb = new System.Text.StringBuilder(260);
            int cap = sb.Capacity;
            if (QueryFullProcessImageName(hProc, 0, sb, ref cap) && cap > 0)
                return Path.GetFileNameWithoutExtension(sb.ToString(0, cap));
        }
        catch { }
        finally
        {
            CloseHandle(hProc);
        }
        return "";
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, System.Text.StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);
}

internal sealed class GameAppPickerDialog : Form
{
    private readonly TextBox _input;
    public string SelectedProcess => _input.Text.Trim();

    public GameAppPickerDialog(string title)
    {
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(420, 420);
        BackColor = WonderTheme.BgWindow;
        ForeColor = WonderTheme.TextMain;
        DoubleBuffered = true;
        KeyPreview = true;
        Text = title;

        Controls.Add(new Label
        {
            Text = title,
            Location = new Point(18, 16),
            AutoSize = true,
            ForeColor = WonderTheme.Brand400,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontTitle
        });

        Controls.Add(new Label
        {
            Text = "Pick a running app below or type a process name (e.g. cs2, chrome):",
            Location = new Point(18, 42),
            Size = new Size(384, 20),
            ForeColor = WonderTheme.TextMuted,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontSmall
        });

        var boxHost = new Panel { Location = new Point(18, 66), Size = new Size(384, 34), BackColor = WonderTheme.BgInput };
        boxHost.Paint += (_, e) =>
        {
            using var p = new Pen(WonderTheme.Border, 1f);
            e.Graphics.DrawRectangle(p, 0, 0, boxHost.Width - 1, boxHost.Height - 1);
        };
        _input = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = WonderTheme.BgInput,
            ForeColor = WonderTheme.TextMain,
            Font = WonderTheme.FontBody,
            Location = new Point(10, 8),
            Size = new Size(364, 20)
        };
        boxHost.Controls.Add(_input);
        Controls.Add(boxHost);

        var scroll = new WonderScrollPanel { Location = new Point(18, 110), Size = new Size(384, 250) };
        var running = new List<string>();
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.ProcessName) &&
                        !p.ProcessName.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase) &&
                        !running.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase))
                    {
                        running.Add(p.ProcessName);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            running.Sort(StringComparer.OrdinalIgnoreCase);
        }
        catch { }

        var rows = new List<Control>();
        foreach (var proc in running)
        {
            var btn = new WonderButton(proc, 366, 32);
            btn.Click += (_, _) => { _input.Text = proc; DialogResult = DialogResult.OK; Close(); };
            rows.Add(btn);
        }
        scroll.SetContent(rows, gap: 6);
        Controls.Add(scroll);

        var btnCancel = new WonderButton("Cancel", 104, 32) { Location = new Point(186, 372) };
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        var btnOk = new WonderButton("Add App", 104, 32, primary: true) { Location = new Point(298, 372) };
        btnOk.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        Controls.AddRange([btnCancel, btnOk]);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.EnableRoundedDarkFrame(Handle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _input.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); }
        else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        base.OnKeyDown(e);
    }
}
