using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WonderSpotifyAddon;

/// <summary>
/// Zero-dependency native Windows WASAPI Loopback audio capture + 1024-point Hann-windowed
/// in-place Radix-2 FFT. Auto-reconnects on audio device changes and sleeps cleanly on silence.
/// </summary>
internal sealed class WasapiLoopbackCapture : IDisposable
{
    // 4096-point FFT gives ~11.7 Hz resolution at 48 kHz (4x sharper bass separation -> eliminates bass plateaus!)
    private const int FftSize = 4096;
    private const int FftBins = FftSize / 2;

    private readonly float[] _ring = new float[FftSize];
    private int _ringPos;
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _fftRe = new float[FftSize];
    private readonly float[] _fftIm = new float[FftSize];
    private readonly float[] _magnitudes = new float[FftBins];
    private readonly int[] _bitRev = new int[FftSize];
    private readonly float[] _twiddleRe = new float[FftSize];
    private readonly float[] _twiddleIm = new float[FftSize];
    private readonly float[] _monoBatch = new float[4096];
    private readonly object _lock = new();

    private Thread? _thread;
    private volatile bool _running;
    private volatile int _sampleRate = 48000;
    private volatile bool _hasAudio;
    private float _autoGain = 1.0f;
    private int _quietFrames = 100;
    private long _lastFftTick;

    // Audio Output Device selection ("Auto (Active Output)" or a specific friendly device name)
    private volatile string _preferredDevice = "Auto (Active Output)";
    private volatile bool _deviceSwitchRequested;
    private volatile string _activeDeviceName = "";

    /// <summary>Optional zero-allocation PCM sink for sharing this loopback capture with beat detection.</summary>
    public Action<float[], int, int>? OnMonoSamples;
    public Action? OnSilenceTick;

    // Audio Source Filter (All Apps | Whitelist | Blacklist)
    private volatile string _filterMode = "All Apps";
    private HashSet<string> _filterApps = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _filterAllowsAudio = true;
    private volatile string _activeSourceSummary = "All Apps";
    private long _lastSessionCheckTick;

    public bool IsCapturing => _running;
    public bool HasActiveAudio => _hasAudio && _filterAllowsAudio;
    public string ActiveSourceSummary => _activeSourceSummary;
    public string ActiveDeviceName => _activeDeviceName;

    public void SetPreferredDevice(string? deviceName)
    {
        string normalized = string.IsNullOrWhiteSpace(deviceName) ? "Auto (Active Output)" : deviceName.Trim();
        if (!string.Equals(_preferredDevice, normalized, StringComparison.OrdinalIgnoreCase))
        {
            _preferredDevice = normalized;
            _deviceSwitchRequested = true;
        }
    }

    public static List<string> GetActiveOutputDeviceNames()
    {
        var result = new List<string>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (enumerator.EnumAudioEndpoints(0 /* eRender */, 1 /* DEVICE_STATE_ACTIVE */, out collection) == 0 && collection != null)
            {
                if (collection.GetCount(out uint count) == 0)
                {
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice? dev = null;
                        try
                        {
                            if (collection.Item(i, out dev) == 0 && dev != null)
                            {
                                string name = GetDeviceFriendlyName(dev);
                                if (!string.IsNullOrWhiteSpace(name) && !result.Contains(name, StringComparer.OrdinalIgnoreCase))
                                    result.Add(name);
                            }
                        }
                        finally { if (dev != null) Marshal.ReleaseComObject(dev); }
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (collection != null) Marshal.ReleaseComObject(collection);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    public void SetAudioFilter(string mode, IEnumerable<string> apps)
    {
        lock (_lock)
        {
            _filterMode = mode;
            _filterApps = new HashSet<string>(apps, StringComparer.OrdinalIgnoreCase);
            _lastSessionCheckTick = 0;

            if (mode == "All Apps")
            {
                _filterAllowsAudio = true;
                _activeSourceSummary = "All Apps";
            }
            else if (mode == "Whitelist" && _filterApps.Count == 0)
            {
                _filterAllowsAudio = false;
                _activeSourceSummary = "Whitelist (no apps allowed)";
            }
            else if (mode == "Blacklist" && _filterApps.Count == 0)
            {
                _filterAllowsAudio = true;
                _activeSourceSummary = "Blacklist (none blocked)";
            }
        }
    }

    public static List<string> GetActiveAudioAppNames()
    {
        var result = new List<string>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null) return result;
            Guid iidMgr = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iidMgr, 0x17, IntPtr.Zero, out object mgrObj) != 0) return result;
            mgr = (IAudioSessionManager2)mgrObj;
            if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null) return result;
            if (sessionEnum.GetCount(out int count) != 0) return result;

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                    if (ctrl is IAudioSessionControl2 ctrl2 && ctrl2.GetProcessId(out uint pid) == 0 && pid != 0)
                    {
                        try
                        {
                            using var p = Process.GetProcessById((int)pid);
                            if (!string.IsNullOrWhiteSpace(p.ProcessName) &&
                                !result.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase))
                                result.Add(p.ProcessName);
                        }
                        catch { }
                    }
                }
                finally { if (ctrl != null) Marshal.ReleaseComObject(ctrl); }
            }
        }
        catch { }
        finally
        {
            if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
            if (mgr != null) Marshal.ReleaseComObject(mgr);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    public WasapiLoopbackCapture()
    {
        for (int i = 0; i < FftSize; i++)
            _window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));

        int j = 0;
        for (int i = 0; i < FftSize; i++)
        {
            _bitRev[i] = j;
            int bit = FftSize >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
        }

        // Precompute twiddle factors packed per stage: stage half = 1, 2, 4, ..., FftSize/2 -> offset = half
        for (int len = 2; len <= FftSize; len <<= 1)
        {
            int half = len >> 1;
            float ang = -2f * MathF.PI / len;
            for (int k = 0; k < half; k++)
            {
                _twiddleRe[half + k] = MathF.Cos(ang * k);
                _twiddleIm[half + k] = MathF.Sin(ang * k);
            }
        }
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "WonderEqualizer-WASAPI",
            Priority = ThreadPriority.AboveNormal
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread = null;
        _hasAudio = false;
        OnMonoSamples = null;
        OnSilenceTick = null;
    }

    /// <summary>
    /// Maps current FFT spectrum into <paramref name="dest"/> logarithmically (32 Hz .. 14 kHz)
    /// with gentle bass/treble balance and soft auto-gain. Returns true if audio is active.
    /// </summary>
    public bool SampleBands(float[] dest, float sensitivity)
    {
        int n = dest.Length;
        if (n <= 0) return false;

        lock (_lock)
        {
            if (!_filterAllowsAudio)
            {
                Array.Clear(dest, 0, n);
                _hasAudio = false;
                return false;
            }

            int sr = Math.Max(8000, _sampleRate);
            float binHz = sr / (float)FftSize;
            float minHz = 36f;
            float maxHz = MathF.Min(14500f, sr * 0.45f);
            float logRatio = MathF.Log(maxHz / minHz);

            float framePeak = 0f;
            for (int i = 0; i < n; i++)
            {
                float f0 = minHz * MathF.Exp(logRatio * i / n);
                float f1 = minHz * MathF.Exp(logRatio * (i + 1) / n);
                float exactB0 = f0 / binHz;
                float exactB1 = f1 / binHz;

                float mag;
                if (exactB1 - exactB0 < 1.25f)
                {
                    // Sub-bin fractional interpolation -> completely eliminates flat bass plateaus!
                    float centerBin = Math.Clamp((exactB0 + exactB1) * 0.5f, 1f, FftBins - 2f);
                    int lo = (int)MathF.Floor(centerBin);
                    float frac = centerBin - lo;
                    mag = _magnitudes[lo] * (1f - frac) + _magnitudes[lo + 1] * frac;
                }
                else
                {
                    int b0 = Math.Clamp((int)MathF.Floor(exactB0), 1, FftBins - 1);
                    int b1 = Math.Clamp((int)MathF.Ceiling(exactB1), b0, FftBins - 1);
                    float sumSq = 0f;
                    float peak = 0f;
                    int cnt = b1 - b0 + 1;
                    for (int b = b0; b <= b1; b++)
                    {
                        float m = _magnitudes[b];
                        sumSq += m * m;
                        if (m > peak) peak = m;
                    }
                    // Blend RMS + peak for organic, lively response without harsh spikes
                    mag = MathF.Sqrt(sumSq / cnt) * 0.55f + peak * 0.45f;
                }

                // Perceptual tilt: gentle bass tame + subtle treble boost so all bands feel alive
                float t = i / (float)Math.Max(1, n - 1);
                float tilt = 0.72f + t * 1.15f;
                float val = MathF.Sqrt(mag * tilt) * 2.55f;
                dest[i] = val;
                if (val > framePeak) framePeak = val;
            }

            // Wide-range automatic gain control so low Windows volume (3-10%), quiet lo-fi,
            // and loud EDM all drive full, lively spectrum bars without dropping out
            if (framePeak > 0.0035f)
            {
                float targetGain = Math.Clamp(0.92f / MathF.Max(0.045f, framePeak), 0.45f, 8.5f);
                float rate = targetGain > _autoGain ? 0.12f : 0.05f;
                _autoGain = _autoGain + (targetGain - _autoGain) * rate;
                _quietFrames = 0;
                _hasAudio = true;
            }
            else
            {
                _quietFrames++;
                _autoGain = _autoGain * 0.985f + 1.0f * 0.015f;
                if (_quietFrames > 14)
                    _hasAudio = false;
            }

            float g = _autoGain * Math.Clamp(sensitivity, 0.3f, 3.5f);
            for (int i = 0; i < n; i++)
                dest[i] = Math.Clamp(dest[i] * g, 0f, 1f);

            return _hasAudio;
        }
    }

    private static float GetEndpointPeak(IMMDevice device)
    {
        object? meterObj = null;
        try
        {
            Guid iidMeter = typeof(IAudioMeterInformation).GUID;
            if (device.Activate(ref iidMeter, 0x17, IntPtr.Zero, out meterObj) == 0 && meterObj is IAudioMeterInformation meter)
            {
                if (meter.GetPeakValue(out float peak) == 0)
                    return peak;
            }
        }
        catch { }
        finally { if (meterObj != null) Marshal.ReleaseComObject(meterObj); }
        return 0f;
    }

    private static string GetDeviceFriendlyName(IMMDevice device)
    {
        IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(0 /* STGM_READ */, out store) == 0 && store != null)
            {
                var key = PKEY_Device_FriendlyName;
                if (store.GetValue(ref key, out PROPVARIANT pv) == 0)
                {
                    try
                    {
                        if (pv.vt == 31 /* VT_LPWSTR */ && pv.val1 != IntPtr.Zero)
                            return Marshal.PtrToStringUni(pv.val1) ?? "";
                    }
                    finally { PropVariantClear(ref pv); }
                }
            }
        }
        catch { }
        finally { if (store != null) Marshal.ReleaseComObject(store); }
        return "";
    }

    private static IMMDevice? SelectBestRenderDevice(IMMDeviceEnumerator enumerator, string preferredDevice, out bool matchedExplicit)
    {
        matchedExplicit = false;
        bool isAuto = string.IsNullOrWhiteSpace(preferredDevice)
            || preferredDevice.Equals("Auto (Active Output)", StringComparison.OrdinalIgnoreCase);

        if (!isAuto)
        {
            IMMDeviceCollection? col = null;
            try
            {
                if (enumerator.EnumAudioEndpoints(0, 1, out col) == 0 && col != null && col.GetCount(out uint cnt) == 0)
                {
                    for (uint i = 0; i < cnt; i++)
                    {
                        IMMDevice? d = null;
                        if (col.Item(i, out d) == 0 && d != null)
                        {
                            if (GetDeviceFriendlyName(d).Equals(preferredDevice, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedExplicit = true;
                                return d;
                            }
                            Marshal.ReleaseComObject(d);
                        }
                    }
                }
            }
            catch { }
            finally { if (col != null) Marshal.ReleaseComObject(col); }
        }

        // Start with default eMultimedia -> eConsole endpoint
        IMMDevice? defDev = null;
        if ((enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out defDev) != 0 || defDev == null) &&
            (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 0 /* eConsole */, out defDev) != 0 || defDev == null))
        {
            defDev = null;
        }

        if (defDev != null && GetEndpointPeak(defDev) > 0.0005f)
            return defDev;

        // If default endpoint is silent, check whether another active output (e.g. Sonar Media, Voicemeeter, Headphones) is playing!
        IMMDevice? loudest = null;
        float loudestPeak = 0.0008f;
        IMMDeviceCollection? allCol = null;
        try
        {
            if (enumerator.EnumAudioEndpoints(0, 1, out allCol) == 0 && allCol != null && allCol.GetCount(out uint cnt) == 0)
            {
                for (uint i = 0; i < cnt; i++)
                {
                    IMMDevice? d = null;
                    if (allCol.Item(i, out d) != 0 || d == null) continue;
                    float pk = GetEndpointPeak(d);
                    if (pk > loudestPeak)
                    {
                        if (loudest != null) Marshal.ReleaseComObject(loudest);
                        loudest = d;
                        loudestPeak = pk;
                    }
                    else
                    {
                        Marshal.ReleaseComObject(d);
                    }
                }
            }
        }
        catch { }
        finally { if (allCol != null) Marshal.ReleaseComObject(allCol); }

        if (loudest != null)
        {
            if (defDev != null) Marshal.ReleaseComObject(defDev);
            return loudest;
        }
        return defDev;
    }

    private static string FindLouderActiveEndpointId(IMMDeviceEnumerator enumerator, string currentId)
    {
        IMMDeviceCollection? col = null;
        string bestId = "";
        float bestPeak = 0.001f;
        try
        {
            if (enumerator.EnumAudioEndpoints(0, 1, out col) == 0 && col != null && col.GetCount(out uint cnt) == 0)
            {
                for (uint i = 0; i < cnt; i++)
                {
                    IMMDevice? d = null;
                    try
                    {
                        if (col.Item(i, out d) != 0 || d == null) continue;
                        string id = d.GetId(out string rawId) == 0 ? (rawId ?? "") : "";
                        if (string.IsNullOrEmpty(id) || id.Equals(currentId, StringComparison.OrdinalIgnoreCase)) continue;
                        float pk = GetEndpointPeak(d);
                        if (pk > bestPeak)
                        {
                            bestPeak = pk;
                            bestId = id;
                        }
                    }
                    finally { if (d != null) Marshal.ReleaseComObject(d); }
                }
            }
        }
        catch { }
        finally { if (col != null) Marshal.ReleaseComObject(col); }
        return bestId;
    }

    private static bool TryInitializeLoopbackClient(IMMDevice device, out IAudioClient? client, out IntPtr mixFormatPtr)
    {
        client = null;
        mixFormatPtr = IntPtr.Zero;
        const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        Guid iidAudioClient = typeof(IAudioClient).GUID;

        long[] durations = [0, 300_000, 1_000_000];
        foreach (long dur in durations)
        {
            IAudioClient? attemptClient = null;
            IntPtr attemptFmt = IntPtr.Zero;
            try
            {
                if (device.Activate(ref iidAudioClient, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out object clientObj) != 0)
                    return false;
                attemptClient = (IAudioClient)clientObj;

                if (attemptClient.GetMixFormat(out attemptFmt) != 0 || attemptFmt == IntPtr.Zero)
                {
                    Marshal.ReleaseComObject(attemptClient);
                    return false;
                }

                long useDur = dur;
                if (dur == 0 && attemptClient.GetDevicePeriod(out long defPeriod, out _) == 0 && defPeriod > 0)
                    useDur = 0; // Prefer 0 first (Windows chooses native shared period)

                int hr = attemptClient.Initialize(0 /* SHARED */, AUDCLNT_STREAMFLAGS_LOOPBACK, useDur, 0, attemptFmt, IntPtr.Zero);
                if (hr == 0)
                {
                    client = attemptClient;
                    mixFormatPtr = attemptFmt;
                    return true;
                }
            }
            catch { }

            if (attemptFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(attemptFmt);
            if (attemptClient != null) Marshal.ReleaseComObject(attemptClient);
        }

        return false;
    }

    private unsafe void CaptureLoop()
    {
        while (_running)
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioClient? client = null;
            IAudioCaptureClient? capture = null;
            IntPtr mixFormatPtr = IntPtr.Zero;

            try
            {
                _deviceSwitchRequested = false;
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                string pref = _preferredDevice;
                bool isAuto = string.IsNullOrWhiteSpace(pref) || pref.Equals("Auto (Active Output)", StringComparison.OrdinalIgnoreCase);

                device = SelectBestRenderDevice(enumerator, pref, out _);
                if (device == null)
                {
                    _activeDeviceName = "";
                    Thread.Sleep(750);
                    continue;
                }
                string activeDeviceId = device.GetId(out string devId) == 0 ? (devId ?? "") : "";
                _activeDeviceName = GetDeviceFriendlyName(device);
                string initialDefaultId = "";
                {
                    IMMDevice? defChk = null;
                    if ((enumerator.GetDefaultAudioEndpoint(0, 1, out defChk) == 0 && defChk != null) ||
                        (enumerator.GetDefaultAudioEndpoint(0, 0, out defChk) == 0 && defChk != null))
                    {
                        try { initialDefaultId = defChk.GetId(out string cid) == 0 ? (cid ?? "") : ""; }
                        finally { Marshal.ReleaseComObject(defChk); }
                    }
                }
                long lastDevCheckTick = Environment.TickCount64;

                if (!TryInitializeLoopbackClient(device, out client, out mixFormatPtr) || client == null || mixFormatPtr == IntPtr.Zero)
                {
                    Thread.Sleep(750);
                    continue;
                }

                var wf = *(WAVEFORMATEX*)mixFormatPtr;
                _sampleRate = (int)wf.nSamplesPerSec;
                int channels = Math.Max(1, (int)wf.nChannels);
                int bitsPerSample = wf.wBitsPerSample;
                bool isFloat = wf.wFormatTag == 3; // WAVE_FORMAT_IEEE_FLOAT
                if (wf.wFormatTag == 0xFFFE && wf.cbSize >= 22) // WAVE_FORMAT_EXTENSIBLE
                {
                    Guid subFormat = *(Guid*)((byte*)mixFormatPtr + Marshal.SizeOf<WAVEFORMATEX>() + 6);
                    isFloat = subFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
                }

                // Multi-channel headsets (5.1/7.1) play stereo music on FL+FR with 4-6 silent surround channels;
                // dividing by sqrt(channels) preserves full signal strength instead of attenuating by -12 dB!
                float chNorm = channels > 2 ? (1f / MathF.Sqrt(channels)) : (1f / channels);

                Guid iidCapture = typeof(IAudioCaptureClient).GUID;
                if (client.GetService(ref iidCapture, out object capObj) != 0)
                {
                    Thread.Sleep(750);
                    continue;
                }
                capture = (IAudioCaptureClient)capObj;

                if (client.Start() != 0)
                {
                    Thread.Sleep(750);
                    continue;
                }

                int silentTicks = 0;
                while (_running)
                {
                    if (_deviceSwitchRequested)
                        break;

                    long nowTick = Environment.TickCount64;
                    if (isAuto && nowTick - lastDevCheckTick >= 2000)
                    {
                        lastDevCheckTick = nowTick;
                        IMMDevice? curDev = null;
                        if ((enumerator.GetDefaultAudioEndpoint(0, 1, out curDev) == 0 && curDev != null) ||
                            (enumerator.GetDefaultAudioEndpoint(0, 0, out curDev) == 0 && curDev != null))
                        {
                            try
                            {
                                string curDefId = curDev.GetId(out string cid) == 0 ? (cid ?? "") : "";
                                if (!string.IsNullOrEmpty(curDefId) && !curDefId.Equals(initialDefaultId, StringComparison.OrdinalIgnoreCase))
                                    break; // Windows default audio output switched (e.g. speakers <-> headphones) -> reconnect!
                            }
                            finally { Marshal.ReleaseComObject(curDev); }
                        }

                        // If current endpoint has no audio, auto-follow whichever active output device IS playing!
                        if (silentTicks >= 10 || !_hasAudio)
                        {
                            string louderId = FindLouderActiveEndpointId(enumerator, activeDeviceId);
                            if (!string.IsNullOrEmpty(louderId))
                                break;
                        }
                    }

                    if (nowTick - _lastSessionCheckTick >= 2000)
                    {
                        _lastSessionCheckTick = nowTick;
                        EvaluateAudioSessionFilter(device);
                    }

                    int pktHr = capture.GetNextPacketSize(out uint packetFrames);
                    if (pktHr != 0) break; // Device invalidated / disconnected -> reconnect cleanly!

                    if (packetFrames == 0)
                    {
                        silentTicks++;
                        OnSilenceTick?.Invoke();
                        if (silentTicks >= 10)
                        {
                            // Decay magnitudes smoothly to zero when WASAPI sends no packets (digital silence)
                            lock (_lock)
                            {
                                for (int i = 0; i < FftBins; i++) _magnitudes[i] *= 0.72f;
                            }
                        }
                        Thread.Sleep(silentTicks >= 10 ? 40 : 14);
                        continue;
                    }

                    silentTicks = 0;
                    bool gotSamples = false;
                    bool hadNonSilent = false;
                    var monoSink = OnMonoSamples;
                    int batchCount = 0;

                    while (packetFrames > 0 && _running)
                    {
                        int getHr = capture.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _);
                        if (getHr != 0) break;

                        bool silentFlag = (flags & 0x2) != 0; // AUDCLNT_BUFFERFLAGS_SILENT
                        if (silentFlag || dataPtr == IntPtr.Zero)
                        {
                            for (int f = 0; f < numFrames; f++)
                            {
                                _ring[_ringPos] = 0f;
                                _ringPos = (_ringPos + 1) & (FftSize - 1);
                                if (monoSink != null)
                                {
                                    _monoBatch[batchCount++] = 0f;
                                    if (batchCount == _monoBatch.Length)
                                    {
                                        monoSink(_monoBatch, batchCount, _sampleRate);
                                        batchCount = 0;
                                    }
                                }
                            }
                        }
                        else if (isFloat && bitsPerSample == 32)
                        {
                            hadNonSilent = true;
                            float* src = (float*)dataPtr;
                            float invCh = chNorm;
                            for (int f = 0; f < numFrames; f++)
                            {
                                float mono = 0f;
                                int baseIdx = f * channels;
                                for (int c = 0; c < channels; c++) mono += src[baseIdx + c];
                                mono *= invCh;
                                _ring[_ringPos] = mono;
                                _ringPos = (_ringPos + 1) & (FftSize - 1);
                                if (monoSink != null)
                                {
                                    _monoBatch[batchCount++] = mono;
                                    if (batchCount == _monoBatch.Length)
                                    {
                                        monoSink(_monoBatch, batchCount, _sampleRate);
                                        batchCount = 0;
                                    }
                                }
                            }
                        }
                        else if (!isFloat && bitsPerSample == 32)
                        {
                            hadNonSilent = true;
                            int* src = (int*)dataPtr;
                            float invCh = chNorm / 2147483648f;
                            for (int f = 0; f < numFrames; f++)
                            {
                                float mono = 0f;
                                int baseIdx = f * channels;
                                for (int c = 0; c < channels; c++) mono += src[baseIdx + c];
                                mono *= invCh;
                                _ring[_ringPos] = mono;
                                _ringPos = (_ringPos + 1) & (FftSize - 1);
                                if (monoSink != null)
                                {
                                    _monoBatch[batchCount++] = mono;
                                    if (batchCount == _monoBatch.Length)
                                    {
                                        monoSink(_monoBatch, batchCount, _sampleRate);
                                        batchCount = 0;
                                    }
                                }
                            }
                        }
                        else if (bitsPerSample == 24)
                        {
                            hadNonSilent = true;
                            byte* src = (byte*)dataPtr;
                            float invCh = chNorm / 8388608f;
                            for (int f = 0; f < numFrames; f++)
                            {
                                float mono = 0f;
                                int baseByte = f * channels * 3;
                                for (int c = 0; c < channels; c++)
                                {
                                    int o = baseByte + c * 3;
                                    int sample = (src[o] | (src[o + 1] << 8) | ((sbyte)src[o + 2] << 16));
                                    mono += sample;
                                }
                                mono *= invCh;
                                _ring[_ringPos] = mono;
                                _ringPos = (_ringPos + 1) & (FftSize - 1);
                                if (monoSink != null)
                                {
                                    _monoBatch[batchCount++] = mono;
                                    if (batchCount == _monoBatch.Length)
                                    {
                                        monoSink(_monoBatch, batchCount, _sampleRate);
                                        batchCount = 0;
                                    }
                                }
                            }
                        }
                        else if (bitsPerSample == 16)
                        {
                            hadNonSilent = true;
                            short* src = (short*)dataPtr;
                            float invCh = chNorm / 32768f;
                            for (int f = 0; f < numFrames; f++)
                            {
                                float mono = 0f;
                                int baseIdx = f * channels;
                                for (int c = 0; c < channels; c++) mono += src[baseIdx + c];
                                mono *= invCh;
                                _ring[_ringPos] = mono;
                                _ringPos = (_ringPos + 1) & (FftSize - 1);
                                if (monoSink != null)
                                {
                                    _monoBatch[batchCount++] = mono;
                                    if (batchCount == _monoBatch.Length)
                                    {
                                        monoSink(_monoBatch, batchCount, _sampleRate);
                                        batchCount = 0;
                                    }
                                }
                            }
                        }
                        else if (bitsPerSample == 8)
                        {
                            hadNonSilent = true;
                            byte* src = (byte*)dataPtr;
                            float invCh = chNorm / 128f;
                            for (int f = 0; f < numFrames; f++)
                            {
                                float mono = 0f;
                                int baseIdx = f * channels;
                                for (int c = 0; c < channels; c++) mono += src[baseIdx + c] - 128;
                                mono *= invCh;
                                _ring[_ringPos] = mono;
                                _ringPos = (_ringPos + 1) & (FftSize - 1);
                                if (monoSink != null)
                                {
                                    _monoBatch[batchCount++] = mono;
                                    if (batchCount == _monoBatch.Length)
                                    {
                                        monoSink(_monoBatch, batchCount, _sampleRate);
                                        batchCount = 0;
                                    }
                                }
                            }
                        }

                        capture.ReleaseBuffer(numFrames);
                        gotSamples = true;
                        if (capture.GetNextPacketSize(out packetFrames) != 0) break;
                    }

                    if (monoSink != null && batchCount > 0)
                        monoSink(_monoBatch, batchCount, _sampleRate);

                    if (gotSamples && hadNonSilent)
                    {
                        long fftTick = Environment.TickCount64;
                        if (fftTick - _lastFftTick >= 25)
                        {
                            _lastFftTick = fftTick;
                            ComputeFft();
                        }
                    }
                    else if (gotSamples && !hadNonSilent)
                    {
                        lock (_lock)
                        {
                            for (int i = 0; i < FftBins; i++) _magnitudes[i] *= 0.72f;
                        }
                    }
                }

                try { client.Stop(); } catch { }
            }
            catch
            {
                Thread.Sleep(600);
            }
            finally
            {
                if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
                if (capture != null) Marshal.ReleaseComObject(capture);
                if (client != null) Marshal.ReleaseComObject(client);
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    private void ComputeFft()
    {
        // Copy ring buffer in bit-reversed order with Hann window (single pass!)
        int pos = _ringPos;
        for (int i = 0; i < FftSize; i++)
        {
            _fftRe[_bitRev[i]] = _ring[(pos + i) & (FftSize - 1)] * _window[i];
            _fftIm[i] = 0f;
        }

        // Iterative Cooley-Tukey Radix-2 FFT using precomputed twiddle tables (zero trig calls & zero allocations)
        for (int len = 2; len <= FftSize; len <<= 1)
        {
            int half = len >> 1;
            for (int i = 0; i < FftSize; i += len)
            {
                for (int k = 0; k < half; k++)
                {
                    int u = i + k;
                    int v = u + half;
                    float wRe = _twiddleRe[half + k];
                    float wIm = _twiddleIm[half + k];
                    float tRe = _fftRe[v] * wRe - _fftIm[v] * wIm;
                    float tIm = _fftRe[v] * wIm + _fftIm[v] * wRe;
                    _fftRe[v] = _fftRe[u] - tRe;
                    _fftIm[v] = _fftIm[u] - tIm;
                    _fftRe[u] += tRe;
                    _fftIm[u] += tIm;
                }
            }
        }

        const float invN = 2f / FftSize;
        lock (_lock)
        {
            for (int i = 0; i < FftBins; i++)
            {
                float re = _fftRe[i];
                float im = _fftIm[i];
                _magnitudes[i] = MathF.Sqrt(re * re + im * im) * invN;
            }
        }
    }

    private void EvaluateAudioSessionFilter(IMMDevice device)
    {
        string mode;
        HashSet<string> apps;
        lock (_lock)
        {
            mode = _filterMode;
            apps = _filterApps;
        }

        if (mode == "All Apps")
        {
            _filterAllowsAudio = true;
            _activeSourceSummary = "All Apps";
            return;
        }
        if (mode == "Whitelist" && apps.Count == 0)
        {
            _filterAllowsAudio = false;
            _activeSourceSummary = "Whitelist (no apps allowed)";
            return;
        }
        if (mode == "Blacklist" && apps.Count == 0)
        {
            _filterAllowsAudio = true;
            _activeSourceSummary = "Blacklist (none blocked)";
            return;
        }

        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;
        try
        {
            Guid iidMgr = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iidMgr, 0x17, IntPtr.Zero, out object mgrObj) != 0)
            {
                _filterAllowsAudio = true;
                return;
            }
            mgr = (IAudioSessionManager2)mgrObj;
            if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null)
            {
                _filterAllowsAudio = true;
                return;
            }
            if (sessionEnum.GetCount(out int count) != 0)
            {
                _filterAllowsAudio = true;
                return;
            }

            bool anyAllowedActive = false;
            bool anyBlockedActive = false;
            string? firstAllowed = null;
            string? firstBlocked = null;

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                    float peak = 0f;
                    if (ctrl is IAudioMeterInformation meter)
                        meter.GetPeakValue(out peak);
                    if (peak < 0.002f) continue;

                    string procName = "";
                    if (ctrl is IAudioSessionControl2 ctrl2 && ctrl2.GetProcessId(out uint pid) == 0 && pid != 0)
                        procName = QueryProcessNameFast(pid);
                    if (string.IsNullOrEmpty(procName)) continue;

                    bool inList = apps.Contains(procName);
                    bool allowed = mode == "Whitelist" ? inList : !inList;
                    if (allowed) { anyAllowedActive = true; firstAllowed ??= procName; }
                    else { anyBlockedActive = true; firstBlocked ??= procName; }
                }
                finally { if (ctrl != null) Marshal.ReleaseComObject(ctrl); }
            }

            if (mode == "Whitelist")
            {
                _filterAllowsAudio = anyAllowedActive;
                _activeSourceSummary = anyAllowedActive
                    ? $"Listening: {firstAllowed}"
                    : (anyBlockedActive ? $"Ignored: {firstBlocked}" : "Waiting for whitelisted app...");
            }
            else // Blacklist
            {
                _filterAllowsAudio = anyAllowedActive || !anyBlockedActive;
                _activeSourceSummary = !anyAllowedActive && anyBlockedActive
                    ? $"Blocked: {firstBlocked}"
                    : (anyAllowedActive ? $"Listening: {firstAllowed}" : "All non-blacklisted apps");
            }
        }
        catch
        {
            _filterAllowsAudio = true;
        }
        finally
        {
            if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
            if (mgr != null) Marshal.ReleaseComObject(mgr);
        }
    }

    private static string QueryProcessNameFast(uint pid)
    {
        IntPtr hProc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (hProc == IntPtr.Zero) return "";
        try
        {
            var buf = new char[260];
            uint len = (uint)buf.Length;
            if (QueryFullProcessImageName(hProc, 0, buf, ref len) && len > 0)
            {
                string full = new string(buf, 0, (int)len);
                return Path.GetFileNameWithoutExtension(full);
            }
        }
        catch { }
        finally { CloseHandle(hProc); }
        return "";
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    public void Dispose() => Stop();

    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        pid = 14
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr val1;
        public IntPtr val2;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int sessionCount, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr newNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr newNotifications);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl vtable slots
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr newNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr newNotifications);
        // IAudioSessionControl2 vtable slots
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int GetProcessId(out uint retVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
