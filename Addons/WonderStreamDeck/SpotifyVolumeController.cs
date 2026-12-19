using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderStreamDeckAddon;

/// <summary>
/// Audio &amp; Input controller supporting:
/// 1. Local Windows Audio Session volume for Spotify.exe (default, zero-RCW WASAPI ISimpleAudioVolume).
/// 2. Spotify Web API (optional OAuth refresh token + 55 ms debounced GET/PUT /v1/me/player/volume).
/// 3. Windows System Master Volume &amp; Mute (zero-RCW WASAPI IAudioEndpointVolume).
/// 4. Global Media Keys (Play/Pause, Next, Previous) and custom keyboard shortcuts (SendInput).
/// </summary>
internal sealed class SpotifyVolumeController : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    private string _mode = "Local App Mixer"; // Local App Mixer | Spotify API
    private string _clientId = "";
    private string _clientSecret = "";
    private string _refreshToken = "";
    private string _accessToken = "";
    private bool _usePkce;

    private int _currentVol = -1;
    private int _lastNonZeroVol = 50;
    private readonly System.Windows.Forms.Timer _flushTimer;
    private readonly SemaphoreSlim _apiLock = new(1, 1);

    public SpotifyVolumeController()
    {
        _flushTimer = new System.Windows.Forms.Timer { Interval = 55 };
        _flushTimer.Tick += (_, _) =>
        {
            _flushTimer.Stop();
            int targetVol = _currentVol;
            if (targetVol >= 0)
                _ = FlushSpotifyApiAsync(targetVol);
        };
    }

    public void Configure(string mode, string clientId, string clientSecret, string refreshToken, bool usePkce = false)
    {
        bool credsChanged = !_clientId.Equals(clientId, StringComparison.Ordinal)
                         || !_clientSecret.Equals(clientSecret, StringComparison.Ordinal)
                         || !_refreshToken.Equals(refreshToken, StringComparison.Ordinal)
                         || _usePkce != usePkce;
        _mode = string.IsNullOrWhiteSpace(mode) ? "Local App Mixer" : mode;
        _clientId = clientId.Trim();
        _clientSecret = clientSecret.Trim();
        _refreshToken = refreshToken.Trim();
        _usePkce = usePkce;
        if (credsChanged)
        {
            _accessToken = "";
            _currentVol = -1;
        }
        // Pre-seed real Spotify Web API volume in background when API mode is active
        if (_mode == "Spotify API" && HasApiCredentials && _currentVol < 0)
            _ = FetchApiVolumeInBackgroundAsync();
    }

    // --- Spotify Volume & Mute ---

    public (int Percent, bool IsMuted) AdjustVolume(int delta)
    {
        if (_mode == "Local App Mixer" || !HasApiCredentials)
            return AdjustLocalSpotifySession(delta);

        if (_currentVol < 0)
        {
            _currentVol = TryReadLocalSpotifyVolume(out int localPct) ? localPct : 50;
            _ = FetchApiVolumeInBackgroundAsync();
        }

        _currentVol = Math.Clamp(_currentVol + delta, 0, 100);
        if (_currentVol > 0) _lastNonZeroVol = _currentVol;
        QueueApiFlush();
        return (_currentVol, _currentVol == 0);
    }

    public (int Percent, bool IsMuted) ToggleMute()
    {
        if (_mode == "Local App Mixer" || !HasApiCredentials)
            return ToggleLocalSpotifyMute();

        if (_currentVol < 0)
            _currentVol = TryReadLocalSpotifyVolume(out int localPct) ? localPct : 50;

        if (_currentVol > 0)
        {
            _lastNonZeroVol = _currentVol;
            _currentVol = 0;
            QueueApiFlush();
            return (0, true);
        }
        else
        {
            _currentVol = _lastNonZeroVol > 0 ? _lastNonZeroVol : 50;
            QueueApiFlush();
            return (_currentVol, false);
        }
    }

    // --- System Master Volume & Mute (Zero-RCW WASAPI IAudioEndpointVolume) ---

    public static (int Percent, bool IsMuted) AdjustSystemVolume(int delta)
    {
        int cur = TryReadSystemVolume(out int pct, out _) ? pct : 50;
        int next = Math.Clamp(cur + delta, 0, 100);
        SetSystemVolume(next, next == 0);
        return (next, next == 0);
    }

    public static (int Percent, bool IsMuted) ToggleSystemMute()
    {
        TryReadSystemVolume(out int cur, out bool muted);
        bool nextMute = !muted;
        SetSystemVolume(cur, nextMute);
        return (nextMute ? 0 : cur, nextMute);
    }

    // --- Media Keys & Keyboard Shortcuts ---

    public static void SendMediaKey(byte vk)
    {
        keybd_event(vk, 0, 0, GlobalKeyHook.MagicExtraInfo);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, GlobalKeyHook.MagicExtraInfo);
    }

    /// <summary>
    /// Parses and sends a shortcut string such as "Ctrl+Shift+M", "Win+D", "Alt+F4", "Ctrl+Alt+S", or "F12".
    /// </summary>
    public static void SendShortcut(string combo)
    {
        if (string.IsNullOrWhiteSpace(combo)) return;
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var mods = new List<byte>();
        byte mainKey = 0;

        foreach (var raw in parts)
        {
            string tok = raw.ToUpperInvariant();
            switch (tok)
            {
                case "CTRL": case "CONTROL": mods.Add(0x11); break;
                case "SHIFT":                mods.Add(0x10); break;
                case "ALT":                  mods.Add(0x12); break;
                case "WIN": case "LWIN":     mods.Add(0x5B); break;
                default:
                    mainKey = ParseKeyToken(tok);
                    break;
            }
        }

        if (mainKey == 0 && mods.Count == 0) return;

        foreach (var m in mods) keybd_event(m, 0, 0, GlobalKeyHook.MagicExtraInfo);
        if (mainKey != 0)
        {
            keybd_event(mainKey, 0, 0, GlobalKeyHook.MagicExtraInfo);
            keybd_event(mainKey, 0, KEYEVENTF_KEYUP, GlobalKeyHook.MagicExtraInfo);
        }
        for (int i = mods.Count - 1; i >= 0; i--)
            keybd_event(mods[i], 0, KEYEVENTF_KEYUP, GlobalKeyHook.MagicExtraInfo);
    }

    private static byte ParseKeyToken(string tok)
    {
        if (tok.Length == 1)
        {
            char c = tok[0];
            if (c is >= 'A' and <= 'Z') return (byte)c;
            if (c is >= '0' and <= '9') return (byte)c;
        }
        if (tok.StartsWith('F') && int.TryParse(tok[1..], out int fn) && fn is >= 1 and <= 24)
            return (byte)(0x70 + fn - 1);

        return tok switch
        {
            "ENTER" or "RETURN" => 0x0D,
            "ESC" or "ESCAPE"   => 0x1B,
            "SPACE"             => 0x20,
            "TAB"               => 0x09,
            "BACKSPACE" or "BS" => 0x08,
            "DEL" or "DELETE"   => 0x2E,
            "INS" or "INSERT"   => 0x2D,
            "HOME"              => 0x24,
            "END"               => 0x23,
            "PGUP" or "PAGEUP"  => 0x21,
            "PGDN" or "PAGEDOWN"=> 0x22,
            "UP"                => 0x26,
            "DOWN"              => 0x28,
            "LEFT"              => 0x25,
            "RIGHT"             => 0x27,
            "PRTSC" or "PRINTSCREEN" => 0x2C,
            "MUTE"              => 0xAD,
            "VOLUP"             => 0xAF,
            "VOLDOWN"           => 0xAE,
            "PLAY" or "PLAYPAUSE" => 0xB3,
            "NEXT"              => 0xB0,
            "PREV"              => 0xB1,
            _                   => 0
        };
    }

    // --- Spotify Web API ---

    private bool HasApiCredentials =>
        !string.IsNullOrWhiteSpace(_clientId) &&
        (_usePkce || !string.IsNullOrWhiteSpace(_clientSecret)) &&
        !string.IsNullOrWhiteSpace(_refreshToken);

    private void QueueApiFlush()
    {
        _flushTimer.Stop();
        _flushTimer.Start();
    }

    private async Task FetchApiVolumeInBackgroundAsync()
    {
        await _apiLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (string.IsNullOrEmpty(_accessToken) && !await RefreshAccessTokenAsync().ConfigureAwait(false))
                return;
            var (status, body) = await SendApiAsync(HttpMethod.Get, "https://api.spotify.com/v1/me/player").ConfigureAwait(false);
            if (status == HttpStatusCode.Unauthorized && await RefreshAccessTokenAsync().ConfigureAwait(false))
                (status, body) = await SendApiAsync(HttpMethod.Get, "https://api.spotify.com/v1/me/player").ConfigureAwait(false);
            if (status == HttpStatusCode.OK && !string.IsNullOrEmpty(body))
            {
                var m = Regex.Match(body, "\"volume_percent\"\\s*:\\s*(\\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int vol))
                {
                    if (_currentVol < 0) _currentVol = Math.Clamp(vol, 0, 100);
                }
            }
        }
        catch { }
        finally { _apiLock.Release(); }
    }

    private async Task FlushSpotifyApiAsync(int targetVol)
    {
        await _apiLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (string.IsNullOrEmpty(_accessToken) && !await RefreshAccessTokenAsync().ConfigureAwait(false))
            {
                SetLocalSpotifyVolume(targetVol, targetVol == 0);
                return;
            }

            string url = $"https://api.spotify.com/v1/me/player/volume?volume_percent={Math.Clamp(targetVol, 0, 100)}";
            var (status, _) = await SendApiAsync(HttpMethod.Put, url).ConfigureAwait(false);
            if (status == HttpStatusCode.Unauthorized && await RefreshAccessTokenAsync().ConfigureAwait(false))
                (status, _) = await SendApiAsync(HttpMethod.Put, url).ConfigureAwait(false);

            if ((int)status < 200 || (int)status >= 300)
                SetLocalSpotifyVolume(targetVol, targetVol == 0);
        }
        catch
        {
            SetLocalSpotifyVolume(targetVol, targetVol == 0);
        }
        finally { _apiLock.Release(); }
    }

    private async Task<(HttpStatusCode Status, string Body)> SendApiAsync(HttpMethod method, string url)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        if (method == HttpMethod.Put)
            req.Content = new ByteArrayContent([]);
        using var resp = await Http.SendAsync(req).ConfigureAwait(false);
        string body = method == HttpMethod.Get ? await resp.Content.ReadAsStringAsync().ConfigureAwait(false) : "";
        return (resp.StatusCode, body);
    }

    private async Task<bool> RefreshAccessTokenAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token");
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = _refreshToken
            };
            if (_usePkce)
            {
                form["client_id"] = _clientId;
            }
            else
            {
                string basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_clientId}:{_clientSecret}"));
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
            }
            req.Content = new FormUrlEncodedContent(form);
            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            var m = Regex.Match(json, "\"access_token\"\\s*:\\s*\"([^\"]+)\"");
            if (m.Success)
            {
                _accessToken = m.Groups[1].Value;
                return true;
            }
        }
        catch { }
        return false;
    }

    // --- Zero-RCW Local WASAPI ISimpleAudioVolume for Spotify.exe ---

    private (int Percent, bool IsMuted) AdjustLocalSpotifySession(int delta)
    {
        int cur = TryReadLocalSpotifyVolume(out int pct) ? pct : (_currentVol >= 0 ? _currentVol : 50);
        int next = Math.Clamp(cur + delta, 0, 100);
        _currentVol = next;
        if (next > 0) _lastNonZeroVol = next;
        SetLocalSpotifyVolume(next, next == 0);
        return (next, next == 0);
    }

    private (int Percent, bool IsMuted) ToggleLocalSpotifyMute()
    {
        int cur = TryReadLocalSpotifyVolume(out int pct) ? pct : (_currentVol >= 0 ? _currentVol : 50);
        bool muted = TryReadLocalSpotifyMute(out bool m) && m;
        if (!muted && cur > 0)
        {
            _lastNonZeroVol = cur;
            _currentVol = 0;
            SetLocalSpotifyVolume(cur, true);
            return (0, true);
        }
        else
        {
            int next = cur > 0 ? cur : (_lastNonZeroVol > 0 ? _lastNonZeroVol : 50);
            _currentVol = next;
            SetLocalSpotifyVolume(next, false);
            return (next, false);
        }
    }

    private static unsafe bool TryReadLocalSpotifyVolume(out int percent)
    {
        percent = 50;
        bool found = false;
        int pctOut = 50;
        ForEachSpotifySimpleVolume(pVol =>
        {
            var fnGetMaster = (delegate* unmanaged[Stdcall]<IntPtr, out float, int>)GetVtbl(pVol, 4);
            if (fnGetMaster(pVol, out float level) == 0)
            {
                pctOut = Math.Clamp((int)MathF.Round(level * 100f), 0, 100);
                found = true;
            }
        });
        percent = pctOut;
        return found;
    }

    private static unsafe bool TryReadLocalSpotifyMute(out bool isMuted)
    {
        isMuted = false;
        bool found = false;
        bool mOut = false;
        ForEachSpotifySimpleVolume(pVol =>
        {
            var fnGetMute = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)GetVtbl(pVol, 6);
            if (fnGetMute(pVol, out int m) == 0)
            {
                mOut = m != 0;
                found = true;
            }
        });
        isMuted = mOut;
        return found;
    }

    private static unsafe void SetLocalSpotifyVolume(int percent, bool mute)
    {
        float level = Math.Clamp(percent / 100f, 0f, 1f);
        Guid ctx = Guid.Empty;
        ForEachSpotifySimpleVolume(pVol =>
        {
            var fnSetMaster = (delegate* unmanaged[Stdcall]<IntPtr, float, ref Guid, int>)GetVtbl(pVol, 3);
            var fnSetMute   = (delegate* unmanaged[Stdcall]<IntPtr, int, ref Guid, int>)GetVtbl(pVol, 5);
            fnSetMaster(pVol, level, ref ctx);
            fnSetMute(pVol, mute ? 1 : 0, ref ctx);
        });
    }

    private static unsafe void ForEachSpotifySimpleVolume(Action<IntPtr> action)
    {
        const uint CLSCTX_ALL = 0x17;
        Guid clsidEnum = CLSID_MMDeviceEnumerator;
        Guid iidEnum = IID_IMMDeviceEnumerator;
        Guid iidMgr = IID_IAudioSessionManager2;
        Guid iidCtrl2 = IID_IAudioSessionControl2;
        Guid iidVol = IID_ISimpleAudioVolume;

        IntPtr pEnum = IntPtr.Zero, pDev = IntPtr.Zero, pMgr = IntPtr.Zero, pSessEnum = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(ref clsidEnum, IntPtr.Zero, CLSCTX_ALL, ref iidEnum, out pEnum) != 0 || pEnum == IntPtr.Zero) return;
            var fnGetDef = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 4);
            if (fnGetDef(pEnum, 0, 0, out pDev) != 0 || pDev == IntPtr.Zero) return;
            var fnAct = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)GetVtbl(pDev, 3);
            if (fnAct(pDev, ref iidMgr, CLSCTX_ALL, IntPtr.Zero, out pMgr) != 0 || pMgr == IntPtr.Zero) return;
            var fnGetEnum = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(pMgr, 5);
            if (fnGetEnum(pMgr, out pSessEnum) != 0 || pSessEnum == IntPtr.Zero) return;

            var fnGetCount = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)GetVtbl(pSessEnum, 3);
            var fnGetSess  = (delegate* unmanaged[Stdcall]<IntPtr, int, out IntPtr, int>)GetVtbl(pSessEnum, 4);
            if (fnGetCount(pSessEnum, out int count) != 0) return;

            for (int i = 0; i < count; i++)
            {
                IntPtr pCtrl = IntPtr.Zero, pCtrl2 = IntPtr.Zero, pVol = IntPtr.Zero;
                try
                {
                    if (fnGetSess(pSessEnum, i, out pCtrl) != 0 || pCtrl == IntPtr.Zero) continue;
                    var fnQI = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(pCtrl, 0);
                    if (fnQI(pCtrl, ref iidCtrl2, out pCtrl2) != 0 || pCtrl2 == IntPtr.Zero) continue;
                    var fnGetPid = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtbl(pCtrl2, 14);
                    if (fnGetPid(pCtrl2, out uint pid) != 0 || pid == 0) continue;

                    string procName = "";
                    try { using var p = Process.GetProcessById((int)pid); procName = p.ProcessName; } catch { }
                    if (!procName.Equals("Spotify", StringComparison.OrdinalIgnoreCase)) continue;

                    if (fnQI(pCtrl, ref iidVol, out pVol) == 0 && pVol != IntPtr.Zero)
                        action(pVol);
                }
                finally
                {
                    SafeRelease(pVol);
                    SafeRelease(pCtrl2);
                    SafeRelease(pCtrl);
                }
            }
        }
        catch { }
        finally
        {
            SafeRelease(pSessEnum);
            SafeRelease(pMgr);
            SafeRelease(pDev);
            SafeRelease(pEnum);
        }
    }

    // --- Zero-RCW WASAPI IAudioEndpointVolume for Windows System Master Volume ---
    // IAudioEndpointVolume vtable slots:
    //  0..2 IUnknown, 3 Register, 4 Unregister, 5 GetChannelCount, 6 SetMasterVolumeLevel,
    //  7 SetMasterVolumeLevelScalar(float level, Guid* ctx), 8 GetMasterVolumeLevel,
    //  9 GetMasterVolumeLevelScalar(float* level), 10..13 ChannelVol, 14 SetMute(BOOL, Guid* ctx), 15 GetMute(BOOL*)

    private static unsafe bool TryReadSystemVolume(out int percent, out bool isMuted)
    {
        percent = 50;
        isMuted = false;
        const uint CLSCTX_ALL = 0x17;
        Guid clsidEnum = CLSID_MMDeviceEnumerator;
        Guid iidEnum = IID_IMMDeviceEnumerator;
        Guid iidEp = IID_IAudioEndpointVolume;
        IntPtr pEnum = IntPtr.Zero, pDev = IntPtr.Zero, pEp = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(ref clsidEnum, IntPtr.Zero, CLSCTX_ALL, ref iidEnum, out pEnum) != 0 || pEnum == IntPtr.Zero) return false;
            var fnGetDef = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 4);
            if (fnGetDef(pEnum, 0, 0, out pDev) != 0 || pDev == IntPtr.Zero) return false;
            var fnAct = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)GetVtbl(pDev, 3);
            if (fnAct(pDev, ref iidEp, CLSCTX_ALL, IntPtr.Zero, out pEp) != 0 || pEp == IntPtr.Zero) return false;

            var fnGetScalar = (delegate* unmanaged[Stdcall]<IntPtr, out float, int>)GetVtbl(pEp, 9);
            var fnGetMute   = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)GetVtbl(pEp, 15);
            if (fnGetScalar(pEp, out float lv) == 0)
                percent = Math.Clamp((int)MathF.Round(lv * 100f), 0, 100);
            if (fnGetMute(pEp, out int m) == 0)
                isMuted = m != 0;
            return true;
        }
        catch { return false; }
        finally
        {
            SafeRelease(pEp);
            SafeRelease(pDev);
            SafeRelease(pEnum);
        }
    }

    private static unsafe void SetSystemVolume(int percent, bool mute)
    {
        const uint CLSCTX_ALL = 0x17;
        Guid clsidEnum = CLSID_MMDeviceEnumerator;
        Guid iidEnum = IID_IMMDeviceEnumerator;
        Guid iidEp = IID_IAudioEndpointVolume;
        Guid ctx = Guid.Empty;
        IntPtr pEnum = IntPtr.Zero, pDev = IntPtr.Zero, pEp = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(ref clsidEnum, IntPtr.Zero, CLSCTX_ALL, ref iidEnum, out pEnum) != 0 || pEnum == IntPtr.Zero) return;
            var fnGetDef = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 4);
            if (fnGetDef(pEnum, 0, 0, out pDev) != 0 || pDev == IntPtr.Zero) return;
            var fnAct = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)GetVtbl(pDev, 3);
            if (fnAct(pDev, ref iidEp, CLSCTX_ALL, IntPtr.Zero, out pEp) != 0 || pEp == IntPtr.Zero) return;

            var fnSetScalar = (delegate* unmanaged[Stdcall]<IntPtr, float, ref Guid, int>)GetVtbl(pEp, 7);
            var fnSetMute   = (delegate* unmanaged[Stdcall]<IntPtr, int, ref Guid, int>)GetVtbl(pEp, 14);
            fnSetScalar(pEp, Math.Clamp(percent / 100f, 0f, 1f), ref ctx);
            fnSetMute(pEp, mute ? 1 : 0, ref ctx);
        }
        catch { }
        finally
        {
            SafeRelease(pEp);
            SafeRelease(pDev);
            SafeRelease(pEnum);
        }
    }

    private static unsafe IntPtr GetVtbl(IntPtr obj, int slot) => ((IntPtr*)(*(IntPtr*)obj))[slot];

    private static unsafe void SafeRelease(IntPtr p)
    {
        if (p == IntPtr.Zero) return;
        try { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtbl(p, 2))(p); } catch { }
    }

    public void Dispose()
    {
        _flushTimer.Stop();
        _flushTimer.Dispose();
        _apiLock.Dispose();
    }

    private const uint KEYEVENTF_KEYUP = 0x0002;
    public const byte VK_MEDIA_NEXT_TRACK = 0xB0;
    public const byte VK_MEDIA_PREV_TRACK = 0xB1;
    public const byte VK_MEDIA_PLAY_PAUSE = 0xB3;

    private static readonly Guid CLSID_MMDeviceEnumerator  = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator   = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid IID_IAudioSessionControl2 = new("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d");
    private static readonly Guid IID_ISimpleAudioVolume    = new("87CE5498-68D6-44E5-9215-6DA47EF883D8");
    private static readonly Guid IID_IAudioEndpointVolume  = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
