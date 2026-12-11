using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Net.Http;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderDiscordRpcAddon;

public sealed class DiscordRpcProfile
{
    public string Name { get; set; } = "Custom Status";
    public string ClientId { get; set; } = "";
    public string PreviewAppName { get; set; } = "Custom Activity";
    public string StatusDisplay { get; set; } = "App Name"; // App Name | Details | State
    public string ActivityType { get; set; } = "Playing"; // Playing | Listening | Watching | Competing
    public string Details { get; set; } = "Customizing my desktop";
    public string State { get; set; } = "Vibing • {time}";

    // Timestamps
    public string TimestampMode { get; set; } = "Session Elapsed"; // None | Session Elapsed | Local Clock | Custom Elapsed | Countdown
    public int CustomMinutes { get; set; } = 30; // Used for Custom Elapsed or Countdown

    // Images & Tooltips (direct https:// URLs or Discord Dev Portal asset keys)
    public string LargeImage { get; set; } = "";
    public string LargeText { get; set; } = "";
    public string SmallImage { get; set; } = "";
    public string SmallText { get; set; } = "";

    // Party
    public bool ShowParty { get; set; } = false;
    public int PartyCurrent { get; set; } = 1;
    public int PartyMax { get; set; } = 4;

    // Buttons (up to 2 clickable buttons on Discord profile)
    public bool Button1Enabled { get; set; } = false;
    public string Button1Label { get; set; } = "Visit Link";
    public string Button1Url { get; set; } = "https://github.com";

    public bool Button2Enabled { get; set; } = false;
    public string Button2Label { get; set; } = "";
    public string Button2Url { get; set; } = "";

    public DiscordRpcProfile Clone() => JsonSerializer.Deserialize<DiscordRpcProfile>(JsonSerializer.Serialize(this))!;
}

public sealed class WonderDiscordRpcConfig
{
    public bool Enabled { get; set; } = true;
    public string ActiveProfileName { get; set; } = "Custom Status";
    public DiscordRpcProfile Active { get; set; } = new();
    public List<DiscordRpcProfile> SavedProfiles { get; set; } = [];
}

public sealed class WonderDiscordRpcAddon : IWidgetAddon
{
    public string Id => "wonder-discordrpc";
    public string Name => "Discord RPC";
    public string Description => "Display a fully customizable Discord Rich Presence status with custom activity type, details, state, images, tooltips, party size, timers, clickable buttons, and saved profiles.";
    public string Version => "1.0";
    public string IconGlyph => "✦";
    public bool EnabledByDefault => false;
    public bool IsRunning => _timer != null;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    private static readonly Dictionary<string, Func<DiscordRpcProfile>> StarterTemplates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Custom Status"] = () => new DiscordRpcProfile
        {
            Name = "Custom Status",
            ActivityType = "Playing",
            Details = "Customizing my desktop",
            State = "Vibing • {time}",
            TimestampMode = "Session Elapsed"
        },
        ["Coding / Building"] = () => new DiscordRpcProfile
        {
            Name = "Coding / Building",
            ActivityType = "Playing",
            Details = "Building something cool",
            State = "In the zone • {day}",
            TimestampMode = "Session Elapsed",
            ShowParty = false
        },
        ["Listening / Chill"] = () => new DiscordRpcProfile
        {
            Name = "Listening / Chill",
            ActivityType = "Listening",
            Details = "Late night playlist",
            State = "Chilling • {time}",
            TimestampMode = "Session Elapsed"
        },
        ["Watching"] = () => new DiscordRpcProfile
        {
            Name = "Watching",
            ActivityType = "Watching",
            Details = "Movie night",
            State = "Episode 1",
            TimestampMode = "Countdown",
            CustomMinutes = 45,
            ShowParty = true,
            PartyCurrent = 2,
            PartyMax = 4
        },
        ["Competing"] = () => new DiscordRpcProfile
        {
            Name = "Competing",
            ActivityType = "Competing",
            Details = "Ranked match",
            State = "In Queue",
            TimestampMode = "Session Elapsed",
            ShowParty = true,
            PartyCurrent = 1,
            PartyMax = 5
        }
    };

    private IWidgetHost? _host;
    private string _cfgPath = "";
    private WonderDiscordRpcConfig _cfg = new();

    private readonly DiscordIpcClient _ipc = new();
    private System.Windows.Forms.Timer? _timer;
    private long _sessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private long _countdownEndUnix = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds();
    private long _lastReconnectAttemptTick;
    private long _lastDynamicPushTick;
    private long _pendingPushTick;
    private bool _hasPendingPush;
    private string _lastAppliedClientId = "";

    private Action<bool, string>? _statusUiCallback;
    private Action? _previewRedrawCallback;

    // Async image thumbnail cache for live preview card
    private string _cachedLargeUrl = "";
    private Bitmap? _cachedLargeBmp;
    private string _cachedSmallUrl = "";
    private Bitmap? _cachedSmallBmp;

    public void Initialize(IWidgetHost host)
    {
        _host = host;
        _cfgPath = Path.Combine(host.ConfigDirectory, "wonder_discordrpc.json");
        LoadConfig();
        _ipc.StatusChanged += (connected, msg) => _statusUiCallback?.Invoke(connected, msg);
    }

    public void Start()
    {
        if (IsRunning) return;
        _sessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _countdownEndUnix = DateTimeOffset.UtcNow.AddMinutes(Math.Clamp(_cfg.Active.CustomMinutes, 1, 720)).ToUnixTimeSeconds();
        _lastReconnectAttemptTick = 0;

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += OnTick;
        _timer.Start();

        if (_cfg.Enabled && !string.IsNullOrWhiteSpace(_cfg.Active.ClientId))
            SchedulePush(immediate: true);
    }

    public void Stop()
    {
        if (_timer != null)
        {
            _timer.Stop();
            _timer.Dispose();
            _timer = null;
        }
        if (_ipc.IsConnected)
            _ipc.ClearActivity();
        _ipc.Disconnect("Stopped");
    }

    public void AutoCenter() { }

    public void ResetDefaults()
    {
        string keepClientId = _cfg.Active.ClientId;
        var keepSaved = _cfg.SavedProfiles;
        _cfg = new WonderDiscordRpcConfig
        {
            Enabled = true,
            ActiveProfileName = "Custom Status",
            Active = StarterTemplates["Custom Status"](),
            SavedProfiles = keepSaved
        };
        _cfg.Active.ClientId = keepClientId;
        ResetTimerAnchor();
        SaveConfig();
        SchedulePush(immediate: true);
    }

    private void ResetTimerAnchor()
    {
        _sessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _countdownEndUnix = DateTimeOffset.UtcNow.AddMinutes(Math.Clamp(_cfg.Active.CustomMinutes, 1, 720)).ToUnixTimeSeconds();
    }

    private void SchedulePush(bool immediate = false)
    {
        _hasPendingPush = true;
        _pendingPushTick = immediate ? 0 : Environment.TickCount64 + 450;
        if (_timer != null && _timer.Interval != 250) _timer.Interval = 250;
        _previewRedrawCallback?.Invoke();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;

        // Refresh preview timer smoothly every second if open
        if (_previewRedrawCallback != null && (now % 1000) < 260)
            _previewRedrawCallback.Invoke();

        // Throttle timer when idle and no dashboard preview or pending push needs fast ticks
        if (_timer != null)
        {
            int wantInterval = (_hasPendingPush || _previewRedrawCallback != null) ? 250 : 2000;
            if (_timer.Interval != wantInterval)
                _timer.Interval = wantInterval;
        }

        if (!_cfg.Enabled)
        {
            if (_ipc.IsConnected)
            {
                _ipc.ClearActivity();
                _ipc.Disconnect("Presence paused");
            }
            _hasPendingPush = false;
            return;
        }

        string clientId = (_cfg.Active.ClientId ?? "").Trim();
        if (string.IsNullOrEmpty(clientId))
        {
            if (_ipc.IsConnected) _ipc.Disconnect("Enter a Discord Application ID");
            _hasPendingPush = false;
            return;
        }

        // Auto-reconnect every 5 seconds if Discord isn't connected yet
        if (!_ipc.IsConnected)
        {
            if (now - _lastReconnectAttemptTick >= 5000 || (_hasPendingPush && now >= _pendingPushTick))
            {
                _lastReconnectAttemptTick = now;
                _hasPendingPush = false;
                Task.Run(() =>
                {
                    if (_ipc.Connect(clientId))
                    {
                        _lastAppliedClientId = clientId;
                        _ipc.SetActivity(BuildActivityPayload(_cfg.Active));
                    }
                });
            }
            return;
        }

        // Client ID changed -> reconnect with new app ID
        if (!clientId.Equals(_lastAppliedClientId, StringComparison.Ordinal))
        {
            _hasPendingPush = false;
            _lastAppliedClientId = clientId;
            Task.Run(() =>
            {
                if (_ipc.Connect(clientId))
                    _ipc.SetActivity(BuildActivityPayload(_cfg.Active));
            });
            return;
        }

        // Debounced live update push
        if (_hasPendingPush && now >= _pendingPushTick)
        {
            _hasPendingPush = false;
            _lastDynamicPushTick = now;
            var payload = BuildActivityPayload(_cfg.Active);
            Task.Run(() => _ipc.SetActivity(payload));
            return;
        }

        // Periodic refresh if user uses dynamic tokens ({time}, {date}, {day})
        bool hasTokens = ContainsDynamicToken(_cfg.Active.Details) || ContainsDynamicToken(_cfg.Active.State)
                      || ContainsDynamicToken(_cfg.Active.LargeText) || ContainsDynamicToken(_cfg.Active.SmallText);
        if (hasTokens && now - _lastDynamicPushTick >= 15_000)
        {
            _lastDynamicPushTick = now;
            var payload = BuildActivityPayload(_cfg.Active);
            Task.Run(() => _ipc.SetActivity(payload));
        }
    }

    private static bool ContainsDynamicToken(string? s) =>
        !string.IsNullOrEmpty(s) && (s.Contains("{time}", StringComparison.OrdinalIgnoreCase)
            || s.Contains("{date}", StringComparison.OrdinalIgnoreCase)
            || s.Contains("{day}", StringComparison.OrdinalIgnoreCase));

    private static string ExpandTokens(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var now = DateTime.Now;
        return raw
            .Replace("{time}", now.ToString("h:mm tt"), StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", now.ToString("MMM d, yyyy"), StringComparison.OrdinalIgnoreCase)
            .Replace("{day}", now.ToString("dddd"), StringComparison.OrdinalIgnoreCase);
    }

    private static string? CleanRpcText(string? raw, int maxLen = 128)
    {
        string s = ExpandTokens(raw).Trim();
        if (s.Length == 0) return null;
        if (s.Length == 1) s += " "; // Discord requires >= 2 chars for details/state/tooltip
        return s.Length > maxLen ? s[..maxLen] : s;
    }

    private static int MapActivityType(string mode) => mode switch
    {
        "Listening" => 2,
        "Watching"  => 3,
        "Competing" => 5,
        _           => 0
    };

    private DiscordActivityPayload BuildActivityPayload(DiscordRpcProfile p)
    {
        int? displayType = p.StatusDisplay switch
        {
            "State"   => 1,
            "Details" => 2,
            _         => 0
        };

        var act = new DiscordActivityPayload
        {
            Type = MapActivityType(p.ActivityType),
            Name = CleanRpcText(p.PreviewAppName),
            StatusDisplayType = displayType,
            Details = CleanRpcText(p.Details),
            State = CleanRpcText(p.State)
        };

        // Timestamps
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        switch (p.TimestampMode)
        {
            case "Session Elapsed":
                act.Timestamps = new DiscordTimestamps { Start = _sessionStartUnix };
                break;
            case "Local Clock":
                var todayStart = new DateTimeOffset(DateTime.Today, DateTimeOffset.Now.Offset).ToUnixTimeSeconds();
                act.Timestamps = new DiscordTimestamps { Start = todayStart };
                break;
            case "Custom Elapsed":
                act.Timestamps = new DiscordTimestamps { Start = nowUnix - Math.Clamp(p.CustomMinutes, 0, 720) * 60L };
                break;
            case "Countdown":
                act.Timestamps = new DiscordTimestamps { Start = nowUnix, End = Math.Max(nowUnix + 5, _countdownEndUnix) };
                break;
        }

        // Assets (Images & Tooltips)
        string? lImg = string.IsNullOrWhiteSpace(p.LargeImage) ? null : p.LargeImage.Trim();
        string? lTxt = CleanRpcText(p.LargeText);
        string? sImg = string.IsNullOrWhiteSpace(p.SmallImage) ? null : p.SmallImage.Trim();
        string? sTxt = CleanRpcText(p.SmallText);
        if (lImg != null || lTxt != null || sImg != null || sTxt != null)
        {
            act.Assets = new DiscordAssets
            {
                LargeImage = lImg,
                LargeText = lImg != null ? lTxt : null,
                SmallImage = sImg,
                SmallText = sImg != null ? sTxt : null
            };
        }

        // Party Size
        if (p.ShowParty)
        {
            int max = Math.Clamp(p.PartyMax, 1, 99);
            int cur = Math.Clamp(p.PartyCurrent, 1, max);
            act.Party = new DiscordParty { Id = "wonder-rpc-party", Size = [cur, max] };
        }

        // Buttons (Discord requires valid http:// or https:// URLs and 1..32 char labels)
        var buttons = new List<DiscordButton>();
        if (p.Button1Enabled && IsValidHttpUrl(p.Button1Url) && !string.IsNullOrWhiteSpace(p.Button1Label))
            buttons.Add(new DiscordButton { Label = Truncate(p.Button1Label.Trim(), 32), Url = p.Button1Url.Trim() });
        if (p.Button2Enabled && IsValidHttpUrl(p.Button2Url) && !string.IsNullOrWhiteSpace(p.Button2Label))
            buttons.Add(new DiscordButton { Label = Truncate(p.Button2Label.Trim(), 32), Url = p.Button2Url.Trim() });
        if (buttons.Count > 0)
            act.Buttons = buttons;

        return act;
    }

    private static bool IsValidHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase));
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private void RequestPreviewImageLoad(string? url, bool isLarge)
    {
        string trimmed = (url ?? "").Trim();
        if (isLarge)
        {
            if (trimmed.Equals(_cachedLargeUrl, StringComparison.Ordinal)) return;
            _cachedLargeUrl = trimmed;
            _cachedLargeBmp?.Dispose();
            _cachedLargeBmp = null;
        }
        else
        {
            if (trimmed.Equals(_cachedSmallUrl, StringComparison.Ordinal)) return;
            _cachedSmallUrl = trimmed;
            _cachedSmallBmp?.Dispose();
            _cachedSmallBmp = null;
        }

        if (!IsValidHttpUrl(trimmed)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                byte[] bytes = await Http.GetByteArrayAsync(trimmed).ConfigureAwait(false);
                using var ms = new MemoryStream(bytes);
                using var raw = new Bitmap(ms);
                var copy = new Bitmap(raw);
                if (isLarge)
                {
                    if (_cachedLargeUrl == trimmed) { _cachedLargeBmp?.Dispose(); _cachedLargeBmp = copy; }
                    else copy.Dispose();
                }
                else
                {
                    if (_cachedSmallUrl == trimmed) { _cachedSmallBmp?.Dispose(); _cachedSmallBmp = copy; }
                    else copy.Dispose();
                }
                _previewRedrawCallback?.Invoke();
            }
            catch { }
        });
    }

    // =========================================================================
    // SETTINGS UI
    // =========================================================================
    public Control CreateSettingsView(int contentWidth)
    {
        var scroll = new WonderScrollPanel();
        int cw = Math.Max(520, contentWidth);
        int innerW = cw - 36;
        int halfW = (innerW - 12) / 2;

        List<string> GetAllProfileNames()
        {
            var names = new List<string>(StarterTemplates.Keys);
            foreach (var sp in _cfg.SavedProfiles)
                if (!names.Contains(sp.Name, StringComparer.OrdinalIgnoreCase))
                    names.Add(sp.Name);
            return names;
        }

        void LoadProfileByName(string name)
        {
            string keepClientId = _cfg.Active.ClientId;
            string keepAppName = _cfg.Active.PreviewAppName;
            DiscordRpcProfile? found = _cfg.SavedProfiles.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Clone();
            if (found == null && StarterTemplates.TryGetValue(name, out var factory))
                found = factory();
            if (found == null) return;

            if (string.IsNullOrWhiteSpace(found.ClientId)) found.ClientId = keepClientId;
            if (string.IsNullOrWhiteSpace(found.PreviewAppName) || found.PreviewAppName == "Custom Activity")
                found.PreviewAppName = keepAppName;

            _cfg.ActiveProfileName = found.Name;
            _cfg.Active = found;
            ResetTimerAnchor();
            SaveConfig();
            SchedulePush(immediate: true);
        }

        void SaveCurrentProfileAs(string name)
        {
            string clean = name.Trim();
            if (string.IsNullOrEmpty(clean)) return;
            _cfg.Active.Name = clean;
            _cfg.ActiveProfileName = clean;
            _cfg.SavedProfiles.RemoveAll(x => x.Name.Equals(clean, StringComparison.OrdinalIgnoreCase));
            _cfg.SavedProfiles.Add(_cfg.Active.Clone());
            SaveConfig();
        }

        void RebuildCards(bool preserveScroll = false)
        {
            var cards = new List<Control>();
            var p = _cfg.Active;
            RequestPreviewImageLoad(p.LargeImage, isLarge: true);
            RequestPreviewImageLoad(p.SmallImage, isLarge: false);

            // Header
            var hdr = new Panel { Size = new Size(cw, 66), BackColor = Color.Transparent };
            hdr.Controls.Add(new Label
            {
                Text = "Discord RPC",
                Location = new Point(2, 0),
                AutoSize = true,
                ForeColor = WonderTheme.TextMain,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontTitle
            });
            hdr.Controls.Add(new Label
            {
                Text = "Customize every detail of your Discord Rich Presence status in real time",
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

            // Card 1: Live Discord Profile Preview
            var previewCard = new WonderCard("Live Discord Preview", cw, 198);
            var previewPanel = new DoubleBufferedPanel
            {
                Location = new Point(18, 46),
                Size = new Size(innerW, 136),
                BackColor = Color.Transparent
            };
            previewPanel.Paint += (_, e) => PaintDiscordPreview(e.Graphics, previewPanel.ClientRectangle);
            _previewRedrawCallback = () =>
            {
                if (previewPanel.IsDisposed || !previewPanel.IsHandleCreated) return;
                try { previewPanel.BeginInvoke(() => { if (!previewPanel.IsDisposed) previewPanel.Invalidate(); }); }
                catch { }
            };
            previewCard.Controls.Add(previewPanel);
            cards.Add(previewCard);

            // Card 2: Connection & Profiles
            var cConn = new WonderCard("Connection & Profiles", cw, 224);

            var tEnabled = new WonderToggle("Enable Custom Presence", _cfg.Enabled, 230) { Location = new Point(18, 48) };
            tEnabled.Toggled += v =>
            {
                _cfg.Enabled = v;
                SaveConfig();
                SchedulePush(immediate: true);
            };

            var lblStatus = new Label
            {
                Text = $"●  {_ipc.StatusMessage}",
                Location = new Point(256, 52),
                Size = new Size(cw - 378, 22),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = _ipc.IsConnected ? WonderTheme.Brand400 : WonderTheme.TextMuted,
                BackColor = Color.Transparent,
                Font = WonderTheme.FontSmall
            };
            _statusUiCallback = (connected, msg) =>
            {
                if (lblStatus.IsDisposed || !lblStatus.IsHandleCreated) return;
                try
                {
                    lblStatus.BeginInvoke(() =>
                    {
                        if (lblStatus.IsDisposed) return;
                        lblStatus.Text = $"●  {msg}";
                        lblStatus.ForeColor = connected ? WonderTheme.Brand400 : (msg.StartsWith("Discord error") ? WonderTheme.Danger : WonderTheme.TextMuted);
                    });
                }
                catch { }
            };

            var btnReconnect = new WonderButton("Reconnect", 96, 30) { Location = new Point(cw - 114, 46) };
            btnReconnect.Click += (_, _) =>
            {
                _lastAppliedClientId = "";
                _lastReconnectAttemptTick = 0;
                SchedulePush(immediate: true);
            };
            cConn.Controls.AddRange([tEnabled, lblStatus, btnReconnect]);

            // Application ID + Dev Portal link
            cConn.Controls.Add(MakeFieldLabel("Discord Application ID (your app's name appears as the status title)", 18, 86));
            var tbClientId = MakeDarkTextBox(p.ClientId, innerW - 186, v =>
            {
                p.ClientId = v.Trim();
                SaveConfig();
                SchedulePush();
            });
            tbClientId.Location = new Point(18, 106);

            var btnPortal = new WonderButton("Discord Dev Portal ↗", 174, 32) { Location = new Point(cw - 192, 106) };
            btnPortal.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("https://discord.com/developers/applications") { UseShellExecute = true }); }
                catch { }
            };
            cConn.Controls.AddRange([tbClientId, btnPortal]);

            // Profiles row
            cConn.Controls.Add(MakeFieldLabel("Saved Profile / Template", 18, 148));
            var profileNames = GetAllProfileNames();
            string selProf = profileNames.Contains(_cfg.ActiveProfileName, StringComparer.OrdinalIgnoreCase)
                ? _cfg.ActiveProfileName : profileNames[0];
            var ddProf = new WonderDropdown([.. profileNames], selProf, innerW - 310, 32) { Location = new Point(18, 168) };
            ddProf.SelectionChanged += name =>
            {
                LoadProfileByName(name);
                RebuildCards(preserveScroll: true);
            };

            var btnSaveProf = new WonderButton("Save", 86, 32, primary: true) { Location = new Point(cw - 306, 168) };
            btnSaveProf.Click += (_, _) =>
            {
                SaveCurrentProfileAs(string.IsNullOrWhiteSpace(_cfg.ActiveProfileName) ? "Custom Status" : _cfg.ActiveProfileName);
                ddProf.SetItems([.. GetAllProfileNames()], _cfg.ActiveProfileName);
            };

            var btnSaveAs = new WonderButton("Save As", 92, 32) { Location = new Point(cw - 212, 168) };
            btnSaveAs.Click += (_, _) =>
            {
                using var dlg = new RpcProfileNameDialog("Save Status Profile As", _cfg.ActiveProfileName);
                if (dlg.ShowDialog(scroll.FindForm()) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
                {
                    SaveCurrentProfileAs(dlg.EnteredName);
                    ddProf.SetItems([.. GetAllProfileNames()], _cfg.ActiveProfileName);
                }
            };

            var btnDelProf = new WonderButton("Delete", 94, 32, danger: true) { Location = new Point(cw - 112, 168) };
            btnDelProf.Click += (_, _) =>
            {
                if (_cfg.SavedProfiles.RemoveAll(x => x.Name.Equals(_cfg.ActiveProfileName, StringComparison.OrdinalIgnoreCase)) > 0)
                {
                    SaveConfig();
                    LoadProfileByName("Custom Status");
                    RebuildCards(preserveScroll: true);
                }
            };
            cConn.Controls.AddRange([ddProf, btnSaveProf, btnSaveAs, btnDelProf]);
            cards.Add(cConn);

            // Card 3: Activity, Text & Party
            int txtH = p.ShowParty ? 372 : 310;
            var cText = new WonderCard("Activity, Text & Party", cw, txtH);

            cText.Controls.Add(MakeFieldLabel("Activity Type", 18, 48));
            var pType = new WonderPillSelector(["Playing", "Listening", "Watching", "Competing"], p.ActivityType, innerW, 32) { Location = new Point(18, 68) };
            pType.SelectionChanged += v => { p.ActivityType = v; SaveConfig(); SchedulePush(); };
            cText.Controls.Add(pType);

            cText.Controls.Add(MakeFieldLabel("Details (Line 1 — supports {time}, {date}, {day})", 18, 110));
            cText.Controls.Add(MakeFieldLabel("State (Line 2)", 18 + halfW + 12, 110));
            var tbDetails = MakeDarkTextBox(p.Details, halfW, v => { p.Details = v; SaveConfig(); SchedulePush(); });
            tbDetails.Location = new Point(18, 130);
            var tbState = MakeDarkTextBox(p.State, halfW, v => { p.State = v; SaveConfig(); SchedulePush(); });
            tbState.Location = new Point(18 + halfW + 12, 130);
            cText.Controls.AddRange([tbDetails, tbState]);

            cText.Controls.Add(MakeFieldLabel("Activity Title", 18, 172));
            cText.Controls.Add(MakeFieldLabel("Member List Display", 18 + halfW + 12, 172));
            var tbAppName = MakeDarkTextBox(p.PreviewAppName, halfW, v => { p.PreviewAppName = v; SaveConfig(); SchedulePush(); });
            tbAppName.Location = new Point(18, 192);

            var pDisp = new WonderPillSelector(["App Name", "Details", "State"], string.IsNullOrWhiteSpace(p.StatusDisplay) ? "App Name" : p.StatusDisplay, halfW, 32)
            {
                Location = new Point(18 + halfW + 12, 192)
            };
            pDisp.SelectionChanged += v => { p.StatusDisplay = v; SaveConfig(); SchedulePush(); };
            cText.Controls.AddRange([tbAppName, pDisp]);

            var tParty = new WonderToggle("Show Party Size  (e.g. 1 of 4)", p.ShowParty, halfW) { Location = new Point(18, 240) };
            tParty.Toggled += v => { p.ShowParty = v; SaveConfig(); SchedulePush(); RebuildCards(preserveScroll: true); };
            cText.Controls.Add(tParty);

            if (p.ShowParty)
            {
                var sCur = new WonderSlider("Party Current", 1, 99, p.PartyCurrent, "", 0, halfW) { Location = new Point(18, 286) };
                sCur.ValueChanged += v => { p.PartyCurrent = (int)v; if (p.PartyCurrent > p.PartyMax) p.PartyMax = p.PartyCurrent; SchedulePush(); };
                sCur.ValueCommitted += _ => SaveConfig();

                var sMax = new WonderSlider("Party Max", 1, 99, p.PartyMax, "", 0, halfW) { Location = new Point(18 + halfW + 12, 286) };
                sMax.ValueChanged += v => { p.PartyMax = (int)v; if (p.PartyCurrent > p.PartyMax) p.PartyCurrent = p.PartyMax; SchedulePush(); };
                sMax.ValueCommitted += _ => SaveConfig();

                cText.Controls.AddRange([sCur, sMax]);
            }
            cards.Add(cText);

            // Card 4: Timestamps
            bool showMinutes = p.TimestampMode is "Custom Elapsed" or "Countdown";
            int tsH = showMinutes ? 168 : 112;
            var cTs = new WonderCard("Timestamps", cw, tsH);

            cTs.Controls.Add(MakeFieldLabel("Timestamp Mode", 18, 48));
            var pTs = new WonderPillSelector(["None", "Session Elapsed", "Local Clock", "Custom Elapsed", "Countdown"], p.TimestampMode, innerW - 116, 32)
            {
                Location = new Point(18, 68)
            };
            pTs.SelectionChanged += v =>
            {
                p.TimestampMode = v;
                ResetTimerAnchor();
                SaveConfig();
                SchedulePush(immediate: true);
                RebuildCards(preserveScroll: true);
            };
            var btnResetTs = new WonderButton("Reset Timer", 106, 32) { Location = new Point(cw - 124, 68) };
            btnResetTs.Click += (_, _) => { ResetTimerAnchor(); SchedulePush(immediate: true); };
            cTs.Controls.AddRange([pTs, btnResetTs]);

            if (showMinutes)
            {
                string label = p.TimestampMode == "Countdown" ? "Countdown Duration" : "Started Ago";
                var sMins = new WonderSlider(label, p.TimestampMode == "Countdown" ? 1 : 0, 720, p.CustomMinutes, " min", 0, innerW)
                {
                    Location = new Point(18, 108)
                };
                sMins.ValueChanged += v => { p.CustomMinutes = (int)v; ResetTimerAnchor(); SchedulePush(); };
                sMins.ValueCommitted += _ => SaveConfig();
                cTs.Controls.Add(sMins);
            }
            cards.Add(cTs);

            // Card 5: Images & Tooltips
            var cImg = new WonderCard("Images & Tooltips", cw, 194);
            cImg.Controls.Add(MakeFieldLabel("Large Image (URL or asset key)", 18, 48));
            cImg.Controls.Add(MakeFieldLabel("Large Image Hover Tooltip", 18 + halfW + 12, 48));
            var tbLImg = MakeDarkTextBox(p.LargeImage, halfW, v => { p.LargeImage = v.Trim(); RequestPreviewImageLoad(p.LargeImage, true); SaveConfig(); SchedulePush(); });
            tbLImg.Location = new Point(18, 68);
            var tbLTxt = MakeDarkTextBox(p.LargeText, halfW, v => { p.LargeText = v; SaveConfig(); SchedulePush(); });
            tbLTxt.Location = new Point(18 + halfW + 12, 68);

            cImg.Controls.Add(MakeFieldLabel("Small Badge Image (URL or asset key)", 18, 114));
            cImg.Controls.Add(MakeFieldLabel("Small Badge Hover Tooltip", 18 + halfW + 12, 114));
            var tbSImg = MakeDarkTextBox(p.SmallImage, halfW, v => { p.SmallImage = v.Trim(); RequestPreviewImageLoad(p.SmallImage, false); SaveConfig(); SchedulePush(); });
            tbSImg.Location = new Point(18, 134);
            var tbSTxt = MakeDarkTextBox(p.SmallText, halfW, v => { p.SmallText = v; SaveConfig(); SchedulePush(); });
            tbSTxt.Location = new Point(18 + halfW + 12, 134);

            cImg.Controls.AddRange([tbLImg, tbLTxt, tbSImg, tbSTxt]);
            cards.Add(cImg);

            // Card 6: Clickable Profile Buttons (up to 2)
            var cBtn = new WonderCard("Profile Buttons (up to 2)", cw, 224);

            var tB1 = new WonderToggle("Button 1", p.Button1Enabled, 112) { Location = new Point(18, 52) };
            tB1.Toggled += v => { p.Button1Enabled = v; SaveConfig(); SchedulePush(); };
            cBtn.Controls.Add(MakeFieldLabel("Label (max 32 chars)", 138, 48));
            cBtn.Controls.Add(MakeFieldLabel("URL (https://...)", 138 + (innerW - 132) / 2 + 12, 48));
            int bFieldW = (innerW - 132) / 2;
            var tbB1Lbl = MakeDarkTextBox(p.Button1Label, bFieldW, v => { p.Button1Label = v; SaveConfig(); SchedulePush(); });
            tbB1Lbl.Location = new Point(138, 68);
            var tbB1Url = MakeDarkTextBox(p.Button1Url, bFieldW, v => { p.Button1Url = v.Trim(); SaveConfig(); SchedulePush(); });
            tbB1Url.Location = new Point(138 + bFieldW + 12, 68);

            var tB2 = new WonderToggle("Button 2", p.Button2Enabled, 112) { Location = new Point(18, 130) };
            tB2.Toggled += v => { p.Button2Enabled = v; SaveConfig(); SchedulePush(); };
            cBtn.Controls.Add(MakeFieldLabel("Label (max 32 chars)", 138, 126));
            cBtn.Controls.Add(MakeFieldLabel("URL (https://...)", 138 + bFieldW + 12, 126));
            var tbB2Lbl = MakeDarkTextBox(p.Button2Label, bFieldW, v => { p.Button2Label = v; SaveConfig(); SchedulePush(); });
            tbB2Lbl.Location = new Point(138, 146);
            var tbB2Url = MakeDarkTextBox(p.Button2Url, bFieldW, v => { p.Button2Url = v.Trim(); SaveConfig(); SchedulePush(); });
            tbB2Url.Location = new Point(138 + bFieldW + 12, 146);

            cBtn.Controls.AddRange([tB1, tbB1Lbl, tbB1Url, tB2, tbB2Lbl, tbB2Url]);
            cards.Add(cBtn);

            scroll.SetContent(cards, gap: 12, preserveScroll: preserveScroll);
        }

        RebuildCards();
        scroll.Disposed += (_, _) =>
        {
            _statusUiCallback = null;
            _previewRedrawCallback = null;
        };
        return scroll;
    }

    private void PaintDiscordPreview(Graphics g, Rectangle bounds)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        var p = _cfg.Active;
        var cardRect = new RectangleF(0, 0, bounds.Width - 1, bounds.Height - 1);
        using (var bgPath = WonderTheme.RoundRect(cardRect, 12f))
        {
            using var bgBr = new SolidBrush(Color.FromArgb(24, 25, 29));
            using var bdPen = new Pen(Color.FromArgb(46, 49, 58), 1f);
            g.FillPath(bgBr, bgPath);
            g.DrawPath(bdPen, bgPath);
        }

        string headerVerb = p.ActivityType switch
        {
            "Listening" => "LISTENING TO",
            "Watching"  => "WATCHING",
            "Competing" => "COMPETING IN",
            _           => "PLAYING"
        };
        string appTitle = string.IsNullOrWhiteSpace(p.PreviewAppName) ? "Custom Activity" : p.PreviewAppName.Trim();

        using var fHdr = new Font("Segoe UI Semibold", 8.0f, FontStyle.Bold);
        using var fTitle = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold);
        using var fBody = new Font("Segoe UI", 9.0f, FontStyle.Regular);
        using var fBtn = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold);

        using var brMuted = new SolidBrush(Color.FromArgb(181, 186, 193));
        using var brWhite = new SolidBrush(Color.FromArgb(242, 243, 245));
        using var brAccent = new SolidBrush(Color.FromArgb(88, 101, 242));

        g.DrawString(headerVerb, fHdr, brMuted, 14f, 11f);

        // Large image box (78x78)
        var imgRect = new RectangleF(14f, 32f, 78f, 78f);
        using (var imgPath = WonderTheme.RoundRect(imgRect, 10f))
        {
            if (_cachedLargeBmp != null)
            {
                var st = g.Save();
                g.SetClip(imgPath);
                g.DrawImage(_cachedLargeBmp, imgRect);
                g.Restore(st);
            }
            else
            {
                using var grad = new LinearGradientBrush(imgRect, Color.FromArgb(88, 101, 242), Color.FromArgb(59, 165, 93), 45f);
                g.FillPath(grad, imgPath);
                using var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                using var fGlyph = new Font("Segoe UI Semibold", 22f, FontStyle.Bold);
                g.DrawString("✦", fGlyph, brWhite, imgRect, fmtC);
            }
        }

        // Optional Small Badge (26x26 bottom-right of large image)
        if (!string.IsNullOrWhiteSpace(p.SmallImage))
        {
            var badgeRect = new RectangleF(imgRect.Right - 22f, imgRect.Bottom - 22f, 26f, 26f);
            using var ringBr = new SolidBrush(Color.FromArgb(24, 25, 29));
            g.FillEllipse(ringBr, badgeRect.X - 3f, badgeRect.Y - 3f, badgeRect.Width + 6f, badgeRect.Height + 6f);
            using var bp = new GraphicsPath();
            bp.AddEllipse(badgeRect);
            if (_cachedSmallBmp != null)
            {
                var st = g.Save();
                g.SetClip(bp);
                g.DrawImage(_cachedSmallBmp, badgeRect);
                g.Restore(st);
            }
            else
            {
                g.FillPath(brAccent, bp);
            }
        }

        // Text column
        float tx = 106f;
        float rightReserved = (p.Button1Enabled || p.Button2Enabled) ? 168f : 16f;
        float textW = MathF.Max(120f, bounds.Width - tx - rightReserved);
        using var trimFmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        float ty = 32f;
        g.DrawString(appTitle, fTitle, brWhite, new RectangleF(tx, ty, textW, 20f), trimFmt);
        ty += 20f;

        string det = ExpandTokens(p.Details).Trim();
        if (!string.IsNullOrEmpty(det))
        {
            g.DrawString(det, fBody, brMuted, new RectangleF(tx, ty, textW, 18f), trimFmt);
            ty += 18f;
        }

        string stTxt = ExpandTokens(p.State).Trim();
        if (p.ShowParty)
        {
            int max = Math.Clamp(p.PartyMax, 1, 99);
            int cur = Math.Clamp(p.PartyCurrent, 1, max);
            stTxt = string.IsNullOrEmpty(stTxt) ? $"({cur} of {max})" : $"{stTxt} ({cur} of {max})";
        }
        if (!string.IsNullOrEmpty(stTxt))
        {
            g.DrawString(stTxt, fBody, brMuted, new RectangleF(tx, ty, textW, 18f), trimFmt);
            ty += 18f;
        }

        string tsLabel = FormatPreviewTimestamp(p);
        if (!string.IsNullOrEmpty(tsLabel))
            g.DrawString(tsLabel, fBody, brMuted, new RectangleF(tx, ty, textW, 18f), trimFmt);

        // Buttons column on right
        float bx = bounds.Width - 154f;
        float by = 36f;
        using var btnFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        if (p.Button1Enabled && !string.IsNullOrWhiteSpace(p.Button1Label))
        {
            var r1 = new RectangleF(bx, by, 140f, 30f);
            using var bp1 = WonderTheme.RoundRect(r1, 5f);
            using var bBr = new SolidBrush(Color.FromArgb(62, 66, 75));
            g.FillPath(bBr, bp1);
            g.DrawString(p.Button1Label.Trim(), fBtn, brWhite, r1, btnFmt);
            by += 38f;
        }
        if (p.Button2Enabled && !string.IsNullOrWhiteSpace(p.Button2Label))
        {
            var r2 = new RectangleF(bx, by, 140f, 30f);
            using var bp2 = WonderTheme.RoundRect(r2, 5f);
            using var bBr = new SolidBrush(Color.FromArgb(62, 66, 75));
            g.FillPath(bBr, bp2);
            g.DrawString(p.Button2Label.Trim(), fBtn, brWhite, r2, btnFmt);
        }
    }

    private string FormatPreviewTimestamp(DiscordRpcProfile p)
    {
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        switch (p.TimestampMode)
        {
            case "Session Elapsed":
                return FormatSpan(TimeSpan.FromSeconds(Math.Max(0, nowUnix - _sessionStartUnix))) + " elapsed";
            case "Local Clock":
                return FormatSpan(DateTime.Now.TimeOfDay) + " elapsed";
            case "Custom Elapsed":
                return FormatSpan(TimeSpan.FromMinutes(Math.Clamp(p.CustomMinutes, 0, 720))) + " elapsed";
            case "Countdown":
                return FormatSpan(TimeSpan.FromSeconds(Math.Max(0, _countdownEndUnix - nowUnix))) + " left";
            default:
                return "";
        }
    }

    private static string FormatSpan(TimeSpan ts) =>
        ts.TotalHours >= 1 ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes:D2}:{ts.Seconds:D2}";

    private static Label MakeFieldLabel(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        ForeColor = WonderTheme.TextMuted,
        BackColor = Color.Transparent,
        Font = WonderTheme.FontSmall
    };

    private static Panel MakeDarkTextBox(string initial, int width, Action<string> onChanged)
    {
        var host = new Panel { Size = new Size(width, 32), BackColor = WonderTheme.BgInput };
        host.Paint += (_, e) =>
        {
            using var pen = new Pen(WonderTheme.Border, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, host.Width - 1, host.Height - 1);
        };
        var tb = new TextBox
        {
            Text = initial,
            BorderStyle = BorderStyle.None,
            BackColor = WonderTheme.BgInput,
            ForeColor = WonderTheme.TextMain,
            Font = WonderTheme.FontBody,
            Location = new Point(10, 7),
            Size = new Size(width - 20, 20)
        };
        tb.TextChanged += (_, _) => onChanged(tb.Text);
        host.Controls.Add(tb);
        return host;
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
                _cfg = JsonSerializer.Deserialize<WonderDiscordRpcConfig>(File.ReadAllText(_cfgPath)) ?? new WonderDiscordRpcConfig();
            _cfg.Active ??= StarterTemplates["Custom Status"]();
            _cfg.SavedProfiles ??= [];
        }
        catch
        {
            _cfg = new WonderDiscordRpcConfig();
        }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        _ipc.Dispose();
        _cachedLargeBmp?.Dispose();
        _cachedSmallBmp?.Dispose();
    }
}

internal sealed class DoubleBufferedPanel : Panel
{
    public DoubleBufferedPanel() => DoubleBuffered = true;
}

internal sealed class RpcProfileNameDialog : Form
{
    private readonly TextBox _input;
    public string EnteredName => _input.Text.Trim();

    public RpcProfileNameDialog(string title, string initial)
    {
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(360, 152);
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

        var boxHost = new Panel { Location = new Point(18, 48), Size = new Size(324, 36), BackColor = WonderTheme.BgInput };
        boxHost.Paint += (_, e) =>
        {
            using var p = new Pen(WonderTheme.Border, 1f);
            e.Graphics.DrawRectangle(p, 0, 0, boxHost.Width - 1, boxHost.Height - 1);
        };
        _input = new TextBox
        {
            Text = initial,
            BorderStyle = BorderStyle.None,
            BackColor = WonderTheme.BgInput,
            ForeColor = WonderTheme.TextMain,
            Font = WonderTheme.FontBody,
            Location = new Point(10, 9),
            Size = new Size(304, 20)
        };
        boxHost.Controls.Add(_input);
        Controls.Add(boxHost);

        var btnCancel = new WonderButton("Cancel", 104, 32) { Location = new Point(126, 102) };
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        var btnOk = new WonderButton("Save", 104, 32, primary: true) { Location = new Point(238, 102) };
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
        _input.SelectAll();
        _input.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); }
        else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        base.OnKeyDown(e);
    }
}
