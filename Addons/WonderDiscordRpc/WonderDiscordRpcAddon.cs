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

        return WidgetSettingsRenderer.Render(() =>
        {
            if (!_cfg.Enabled) { _cfg.Enabled = true; SaveConfig(); SchedulePush(immediate: true); }

            var p = _cfg.Active;
            RequestPreviewImageLoad(p.LargeImage, isLarge: true);
            RequestPreviewImageLoad(p.SmallImage, isLarge: false);

            var profileNames = GetAllProfileNames();
            string selProf = profileNames.Contains(_cfg.ActiveProfileName, StringComparer.OrdinalIgnoreCase)
                ? _cfg.ActiveProfileName : profileNames[0];

            var behavior = new List<SettingItem>
            {
                new DropdownItem("Timestamp Mode", ["None", "Session Elapsed", "Local Clock", "Custom Elapsed", "Countdown"], p.TimestampMode,
                    v =>
                    {
                        p.TimestampMode = v;
                        ResetTimerAnchor();
                        SaveConfig();
                        SchedulePush(immediate: true);
                    },
                    Span: SettingSpan.Half, RebuildOnChange: true),
                new ActionRowItem("Timer Control",
                [
                    new SettingAction("Reset Timer", () => { ResetTimerAnchor(); SchedulePush(immediate: true); })
                ], Span: SettingSpan.Half)
            };

            if (p.TimestampMode is "Custom Elapsed" or "Countdown")
            {
                string label = p.TimestampMode == "Countdown" ? "Countdown Duration" : "Started Ago";
                behavior.Add(new SliderItem(label, p.TimestampMode == "Countdown" ? 1 : 0, 720, p.CustomMinutes, " min", 0,
                    v => { p.CustomMinutes = (int)v; ResetTimerAnchor(); SchedulePush(); },
                    _ => SaveConfig(),
                    Span: SettingSpan.Full));
            }

            behavior.Add(new ToggleItem("Show Party Size (e.g. 1 of 4)", p.ShowParty,
                v => { p.ShowParty = v; SaveConfig(); SchedulePush(); },
                Span: SettingSpan.Full, RebuildOnChange: true));

            if (p.ShowParty)
            {
                behavior.Add(new StepperItem("Party Current", 1, 99, p.PartyCurrent, 1, "",
                    v => { p.PartyCurrent = v; if (p.PartyCurrent > p.PartyMax) p.PartyMax = p.PartyCurrent; SaveConfig(); SchedulePush(); },
                    Span: SettingSpan.Half));
                behavior.Add(new StepperItem("Party Max", 1, 99, p.PartyMax, 1, "",
                    v => { p.PartyMax = v; if (p.PartyCurrent > p.PartyMax) p.PartyCurrent = p.PartyMax; SaveConfig(); SchedulePush(); },
                    Span: SettingSpan.Half));
            }

            behavior.Add(new ToggleItem("Button 1", p.Button1Enabled,
                v => { p.Button1Enabled = v; SaveConfig(); SchedulePush(); },
                Span: SettingSpan.Full, RebuildOnChange: true));
            if (p.Button1Enabled)
            {
                behavior.Add(new TextItem("Button 1 Label", p.Button1Label, v => { p.Button1Label = v; SaveConfig(); SchedulePush(); }, Span: SettingSpan.Half));
                behavior.Add(new TextItem("Button 1 URL (https://...)", p.Button1Url, v => { p.Button1Url = v.Trim(); SaveConfig(); SchedulePush(); }, Mono: true, Span: SettingSpan.Half));
            }

            behavior.Add(new ToggleItem("Button 2", p.Button2Enabled,
                v => { p.Button2Enabled = v; SaveConfig(); SchedulePush(); },
                Span: SettingSpan.Full, RebuildOnChange: true));
            if (p.Button2Enabled)
            {
                behavior.Add(new TextItem("Button 2 Label", p.Button2Label, v => { p.Button2Label = v; SaveConfig(); SchedulePush(); }, Span: SettingSpan.Half));
                behavior.Add(new TextItem("Button 2 URL (https://...)", p.Button2Url, v => { p.Button2Url = v.Trim(); SaveConfig(); SchedulePush(); }, Mono: true, Span: SettingSpan.Half));
            }

            return new WidgetSettingsSchema
            {
                Title = Name,
                Version = Version,
                Description = "Customize your Discord Rich Presence status with live profile preview.",
                InitialStatusText = $"STATUS: {_ipc.StatusMessage.ToUpperInvariant()}",
                BindStatusUpdater = cb => _statusUiCallback = cb == null ? null : (_, msg) => cb($"STATUS: {msg.ToUpperInvariant()}"),
                OnResetDefaults = ResetDefaults,

                Appearance =
                [
                    new CustomSlotItem("Live Discord Preview", w =>
                    {
                        var previewPanel = new DoubleBufferedPanel { Size = new Size(w, 136), BackColor = Color.Transparent };
                        previewPanel.Paint += (_, e) => PaintDiscordPreview(e.Graphics, previewPanel.ClientRectangle);
                        _previewRedrawCallback = () =>
                        {
                            if (previewPanel.IsDisposed || !previewPanel.IsHandleCreated) return;
                            try { previewPanel.BeginInvoke(() => { if (!previewPanel.IsDisposed) previewPanel.Invalidate(); }); }
                            catch { }
                        };
                        previewPanel.Disposed += (_, _) => _previewRedrawCallback = null;
                        return previewPanel;
                    }),
                    new SegmentedItem("Activity Type", ["Playing", "Listening", "Watching", "Competing"], p.ActivityType,
                        v => { p.ActivityType = v; SaveConfig(); SchedulePush(); },
                        Span: SettingSpan.Full),
                    new TextItem("Details (supports {time}, {date}, {day})", p.Details, v => { p.Details = v; SaveConfig(); SchedulePush(); }, Span: SettingSpan.Half),
                    new TextItem("State (Line 2)", p.State, v => { p.State = v; SaveConfig(); SchedulePush(); }, Span: SettingSpan.Half),
                    new TextItem("Activity Title", p.PreviewAppName, v => { p.PreviewAppName = v; SaveConfig(); SchedulePush(); }, Span: SettingSpan.Half),
                    new SegmentedItem("Member List Display", ["App Name", "Details", "State"],
                        string.IsNullOrWhiteSpace(p.StatusDisplay) ? "App Name" : p.StatusDisplay,
                        v => { p.StatusDisplay = v; SaveConfig(); SchedulePush(); },
                        Span: SettingSpan.Half),
                    new TextItem("Large Image (URL or asset key)", p.LargeImage, v => { p.LargeImage = v.Trim(); RequestPreviewImageLoad(p.LargeImage, true); SaveConfig(); SchedulePush(); }, Span: SettingSpan.Half),
                    new TextItem("Large Image Tooltip", p.LargeText, v => { p.LargeText = v; SaveConfig(); SchedulePush(); }, Span: SettingSpan.Half),
                    new TextItem("Small Badge Image", p.SmallImage, v => { p.SmallImage = v.Trim(); RequestPreviewImageLoad(p.SmallImage, false); SaveConfig(); SchedulePush(); }, Span: SettingSpan.Half),
                    new TextItem("Small Badge Tooltip", p.SmallText, v => { p.SmallText = v; SaveConfig(); SchedulePush(); }, Span: SettingSpan.Half)
                ],

                Behavior = behavior,

                DataSource =
                [
                    new TextItem("Discord Application ID", p.ClientId, v => { p.ClientId = v.Trim(); SaveConfig(); SchedulePush(); }, Mono: true, Span: SettingSpan.Half),
                    new ActionRowItem("Connection",
                    [
                        new SettingAction("Reconnect", () => { _lastAppliedClientId = ""; _lastReconnectAttemptTick = 0; SchedulePush(immediate: true); }, Primary: true),
                        new SettingAction("Dev Portal", () => { try { Process.Start(new ProcessStartInfo("https://discord.com/developers/applications") { UseShellExecute = true }); } catch { } })
                    ], Span: SettingSpan.Half),
                    new DropdownItem("Saved Profile / Template", [.. profileNames], selProf,
                        name => LoadProfileByName(name),
                        Span: SettingSpan.Full, RebuildOnChange: true),
                    new ActionRowItem(null,
                    [
                        new SettingAction("Save", () => SaveCurrentProfileAs(string.IsNullOrWhiteSpace(_cfg.ActiveProfileName) ? "Custom Status" : _cfg.ActiveProfileName), Primary: true, RebuildOnClick: true),
                        new SettingAction("Save As", () =>
                        {
                            using var dlg = new RpcProfileNameDialog("Save Status Profile As", _cfg.ActiveProfileName);
                            if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
                                SaveCurrentProfileAs(dlg.EnteredName);
                        }, RebuildOnClick: true),
                        new SettingAction("Delete", () =>
                        {
                            if (_cfg.SavedProfiles.RemoveAll(x => x.Name.Equals(_cfg.ActiveProfileName, StringComparison.OrdinalIgnoreCase)) > 0)
                            {
                                SaveConfig();
                                LoadProfileByName("Custom Status");
                            }
                        }, Danger: true, RebuildOnClick: true)
                    ])
                ]
            };
        }, contentWidth);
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

    private static Panel MakeDarkTextBox(string initial, int width, Action<string> onChanged) =>
        new WonderTextBox(initial, width, onChanged, height: 32);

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
