using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WonderSpotifyAddon;

/// <summary>
/// Zero-dependency, zero-RCW native Windows WASAPI Loopback audio capture + 4096-point Hann-windowed
/// in-place Radix-2 FFT. Uses raw COM vtable calls (CoCreateInstance + unmanaged function pointers)
/// so multiple addons in the same process can query MMDeviceEnumerator simultaneously without CLR
/// COM singleton RCW collisions. Auto-routes to active audio endpoints and sleeps cleanly on silence.
/// </summary>
internal sealed unsafe class WasapiLoopbackCapture : IDisposable
{
    // 4096-point FFT gives ~11.7 Hz resolution at 48 kHz (4x sharper bass separation -> eliminates bass plateaus!)
    private const int FftSize = 4096;
    private const int FftBins = FftSize / 2;
    private const uint CLSCTX_ALL = 0x17;
    private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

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
        IntPtr pEnum = IntPtr.Zero;
        IntPtr pCol = IntPtr.Zero;
        try
        {
            Guid clsid = CLSID_MMDeviceEnumerator;
            Guid iidEnum = IID_IMMDeviceEnumerator;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_ALL, ref iidEnum, out pEnum) != 0 || pEnum == IntPtr.Zero)
                return result;

            var fnEnum = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 3);
            if (fnEnum(pEnum, 0 /* eRender */, 1 /* DEVICE_STATE_ACTIVE */, out pCol) == 0 && pCol != IntPtr.Zero)
            {
                var fnCount = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtbl(pCol, 3);
                var fnItem = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtbl(pCol, 4);
                if (fnCount(pCol, out uint count) == 0)
                {
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr pDev = IntPtr.Zero;
                        try
                        {
                            if (fnItem(pCol, i, out pDev) == 0 && pDev != IntPtr.Zero)
                            {
                                string name = GetDeviceFriendlyName(pDev);
                                if (!string.IsNullOrWhiteSpace(name) && !result.Contains(name, StringComparer.OrdinalIgnoreCase))
                                    result.Add(name);
                            }
                        }
                        finally { SafeRelease(pDev); }
                    }
                }
            }
        }
        catch { }
        finally
        {
            SafeRelease(pCol);
            SafeRelease(pEnum);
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
        IntPtr pEnum = IntPtr.Zero;
        IntPtr pDev = IntPtr.Zero;
        IntPtr pMgr = IntPtr.Zero;
        IntPtr pSessEnum = IntPtr.Zero;
        try
        {
            Guid clsid = CLSID_MMDeviceEnumerator;
            Guid iidEnum = IID_IMMDeviceEnumerator;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_ALL, ref iidEnum, out pEnum) != 0 || pEnum == IntPtr.Zero)
                return result;

            pDev = GetDefaultEndpoint(pEnum);
            if (pDev == IntPtr.Zero) return result;

            Guid iidMgr = IID_IAudioSessionManager2;
            var fnActivate = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)GetVtbl(pDev, 3);
            if (fnActivate(pDev, ref iidMgr, CLSCTX_ALL, IntPtr.Zero, out pMgr) != 0 || pMgr == IntPtr.Zero)
                return result;

            var fnGetSessEnum = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(pMgr, 5);
            if (fnGetSessEnum(pMgr, out pSessEnum) != 0 || pSessEnum == IntPtr.Zero)
                return result;

            var fnGetCount = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)GetVtbl(pSessEnum, 3);
            var fnGetSess = (delegate* unmanaged[Stdcall]<IntPtr, int, out IntPtr, int>)GetVtbl(pSessEnum, 4);
            if (fnGetCount(pSessEnum, out int count) != 0) return result;

            for (int i = 0; i < count; i++)
            {
                IntPtr pCtrl = IntPtr.Zero;
                IntPtr pCtrl2 = IntPtr.Zero;
                try
                {
                    if (fnGetSess(pSessEnum, i, out pCtrl) != 0 || pCtrl == IntPtr.Zero) continue;
                    Guid iidCtrl2 = IID_IAudioSessionControl2;
                    if (QueryInterface(pCtrl, ref iidCtrl2, out pCtrl2) == 0 && pCtrl2 != IntPtr.Zero)
                    {
                        var fnGetPid = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtbl(pCtrl2, 14);
                        if (fnGetPid(pCtrl2, out uint pid) == 0 && pid != 0)
                        {
                            string procName = QueryProcessNameFast(pid);
                            if (!string.IsNullOrWhiteSpace(procName) &&
                                !result.Contains(procName, StringComparer.OrdinalIgnoreCase))
                                result.Add(procName);
                        }
                    }
                }
                finally
                {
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
    /// Maps current FFT spectrum into <paramref name="dest"/> logarithmically (36 Hz .. 14.5 kHz)
    /// with gentle bass/treble balance and wide-range auto-gain. Returns true if audio is active.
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

    private static IntPtr GetDefaultEndpoint(IntPtr pEnum)
    {
        if (pEnum == IntPtr.Zero) return IntPtr.Zero;
        var fnGetDefault = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 4);
        if (fnGetDefault(pEnum, 0 /* eRender */, 1 /* eMultimedia */, out IntPtr pDev) == 0 && pDev != IntPtr.Zero)
            return pDev;
        if (fnGetDefault(pEnum, 0 /* eRender */, 0 /* eConsole */, out pDev) == 0 && pDev != IntPtr.Zero)
            return pDev;
        return IntPtr.Zero;
    }

    private static string GetDeviceId(IntPtr pDevice)
    {
        if (pDevice == IntPtr.Zero) return "";
        IntPtr pStr = IntPtr.Zero;
        try
        {
            var fnGetId = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(pDevice, 5);
            if (fnGetId(pDevice, out pStr) == 0 && pStr != IntPtr.Zero)
                return Marshal.PtrToStringUni(pStr) ?? "";
        }
        catch { }
        finally { if (pStr != IntPtr.Zero) Marshal.FreeCoTaskMem(pStr); }
        return "";
    }

    private static float GetEndpointPeak(IntPtr pDevice)
    {
        if (pDevice == IntPtr.Zero) return 0f;
        IntPtr pMeter = IntPtr.Zero;
        try
        {
            Guid iidMeter = IID_IAudioMeterInformation;
            var fnActivate = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)GetVtbl(pDevice, 3);
            if (fnActivate(pDevice, ref iidMeter, CLSCTX_ALL, IntPtr.Zero, out pMeter) == 0 && pMeter != IntPtr.Zero)
            {
                var fnGetPeak = (delegate* unmanaged[Stdcall]<IntPtr, out float, int>)GetVtbl(pMeter, 3);
                if (fnGetPeak(pMeter, out float peak) == 0)
                    return peak;
            }
        }
        catch { }
        finally { SafeRelease(pMeter); }
        return 0f;
    }

    private static string GetDeviceFriendlyName(IntPtr pDevice)
    {
        if (pDevice == IntPtr.Zero) return "";
        IntPtr pStore = IntPtr.Zero;
        try
        {
            var fnOpenStore = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtbl(pDevice, 4);
            if (fnOpenStore(pDevice, 0 /* STGM_READ */, out pStore) == 0 && pStore != IntPtr.Zero)
            {
                var fnGetValue = (delegate* unmanaged[Stdcall]<IntPtr, ref PROPERTYKEY, out PROPVARIANT, int>)GetVtbl(pStore, 5);
                var key = PKEY_Device_FriendlyName;
                if (fnGetValue(pStore, ref key, out PROPVARIANT pv) == 0)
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
        finally { SafeRelease(pStore); }
        return "";
    }

    private static IntPtr SelectBestRenderDevice(IntPtr pEnum, string preferredDevice)
    {
        bool isAuto = string.IsNullOrWhiteSpace(preferredDevice)
            || preferredDevice.Equals("Auto (Active Output)", StringComparison.OrdinalIgnoreCase);

        if (!isAuto)
        {
            IntPtr pCol = IntPtr.Zero;
            try
            {
                var fnEnum = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 3);
                if (fnEnum(pEnum, 0, 1, out pCol) == 0 && pCol != IntPtr.Zero)
                {
                    var fnCount = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtbl(pCol, 3);
                    var fnItem = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtbl(pCol, 4);
                    if (fnCount(pCol, out uint cnt) == 0)
                    {
                        for (uint i = 0; i < cnt; i++)
                        {
                            if (fnItem(pCol, i, out IntPtr pDev) == 0 && pDev != IntPtr.Zero)
                            {
                                if (GetDeviceFriendlyName(pDev).Equals(preferredDevice, StringComparison.OrdinalIgnoreCase))
                                    return pDev;
                                SafeRelease(pDev);
                            }
                        }
                    }
                }
            }
            catch { }
            finally { SafeRelease(pCol); }
        }

        IntPtr pDef = GetDefaultEndpoint(pEnum);
        if (pDef != IntPtr.Zero && GetEndpointPeak(pDef) > 0.0005f)
            return pDef;

        // If default endpoint is silent, check whether another active output (e.g. Sonar Media, Voicemeeter, Headphones) is playing!
        IntPtr pLoudest = IntPtr.Zero;
        float loudestPeak = 0.0008f;
        IntPtr pAllCol = IntPtr.Zero;
        try
        {
            var fnEnum = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 3);
            if (fnEnum(pEnum, 0, 1, out pAllCol) == 0 && pAllCol != IntPtr.Zero)
            {
                var fnCount = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtbl(pAllCol, 3);
                var fnItem = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtbl(pAllCol, 4);
                if (fnCount(pAllCol, out uint cnt) == 0)
                {
                    for (uint i = 0; i < cnt; i++)
                    {
                        if (fnItem(pAllCol, i, out IntPtr pDev) != 0 || pDev == IntPtr.Zero) continue;
                        float pk = GetEndpointPeak(pDev);
                        if (pk > loudestPeak)
                        {
                            SafeRelease(pLoudest);
                            pLoudest = pDev;
                            loudestPeak = pk;
                        }
                        else
                        {
                            SafeRelease(pDev);
                        }
                    }
                }
            }
        }
        catch { }
        finally { SafeRelease(pAllCol); }

        if (pLoudest != IntPtr.Zero)
        {
            SafeRelease(pDef);
            return pLoudest;
        }
        return pDef;
    }

    private static string FindLouderActiveEndpointId(IntPtr pEnum, string currentId)
    {
        IntPtr pCol = IntPtr.Zero;
        string bestId = "";
        float bestPeak = 0.001f;
        try
        {
            var fnEnum = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 3);
            if (fnEnum(pEnum, 0, 1, out pCol) == 0 && pCol != IntPtr.Zero)
            {
                var fnCount = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtbl(pCol, 3);
                var fnItem = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtbl(pCol, 4);
                if (fnCount(pCol, out uint cnt) == 0)
                {
                    for (uint i = 0; i < cnt; i++)
                    {
                        IntPtr pDev = IntPtr.Zero;
                        try
                        {
                            if (fnItem(pCol, i, out pDev) != 0 || pDev == IntPtr.Zero) continue;
                            string id = GetDeviceId(pDev);
                            if (string.IsNullOrEmpty(id) || id.Equals(currentId, StringComparison.OrdinalIgnoreCase)) continue;
                            float pk = GetEndpointPeak(pDev);
                            if (pk > bestPeak)
                            {
                                bestPeak = pk;
                                bestId = id;
                            }
                        }
                        finally { SafeRelease(pDev); }
                    }
                }
            }
        }
        catch { }
        finally { SafeRelease(pCol); }
        return bestId;
    }

    private static bool TryInitializeLoopbackClient(IntPtr pDevice, out IntPtr pClient, out IntPtr mixFormatPtr)
    {
        pClient = IntPtr.Zero;
        mixFormatPtr = IntPtr.Zero;
        Guid iidAudioClient = IID_IAudioClient;
        var fnActivate = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)GetVtbl(pDevice, 3);

        long[] durations = [0, 300_000, 1_000_000];
        foreach (long dur in durations)
        {
            IntPtr attemptClient = IntPtr.Zero;
            IntPtr attemptFmt = IntPtr.Zero;
            try
            {
                if (fnActivate(pDevice, ref iidAudioClient, CLSCTX_ALL, IntPtr.Zero, out attemptClient) != 0 || attemptClient == IntPtr.Zero)
                    return false;

                var fnGetMixFormat = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(attemptClient, 8);
                if (fnGetMixFormat(attemptClient, out attemptFmt) != 0 || attemptFmt == IntPtr.Zero)
                {
                    SafeRelease(attemptClient);
                    return false;
                }

                var fnInit = (delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, IntPtr, IntPtr, int>)GetVtbl(attemptClient, 3);
                int hr = fnInit(attemptClient, 0 /* SHARED */, AUDCLNT_STREAMFLAGS_LOOPBACK, dur, 0, attemptFmt, IntPtr.Zero);
                if (hr == 0)
                {
                    pClient = attemptClient;
                    mixFormatPtr = attemptFmt;
                    return true;
                }
            }
            catch { }

            if (attemptFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(attemptFmt);
            SafeRelease(attemptClient);
        }

        return false;
    }

    private void CaptureLoop()
    {
        Guid clsidEnum = CLSID_MMDeviceEnumerator;
        Guid iidEnum = IID_IMMDeviceEnumerator;
        Guid iidCapture = IID_IAudioCaptureClient;

        while (_running)
        {
            IntPtr pEnum = IntPtr.Zero;
            IntPtr pDevice = IntPtr.Zero;
            IntPtr pClient = IntPtr.Zero;
            IntPtr pCapture = IntPtr.Zero;
            IntPtr mixFormatPtr = IntPtr.Zero;
            bool started = false;

            try
            {
                _deviceSwitchRequested = false;
                if (CoCreateInstance(ref clsidEnum, IntPtr.Zero, CLSCTX_ALL, ref iidEnum, out pEnum) != 0 || pEnum == IntPtr.Zero)
                {
                    Thread.Sleep(600);
                    continue;
                }

                string pref = _preferredDevice;
                bool isAuto = string.IsNullOrWhiteSpace(pref) || pref.Equals("Auto (Active Output)", StringComparison.OrdinalIgnoreCase);

                pDevice = SelectBestRenderDevice(pEnum, pref);
                if (pDevice == IntPtr.Zero)
                {
                    _activeDeviceName = "";
                    Thread.Sleep(750);
                    continue;
                }

                string activeDeviceId = GetDeviceId(pDevice);
                _activeDeviceName = GetDeviceFriendlyName(pDevice);
                string initialDefaultId = "";
                {
                    IntPtr pDefChk = GetDefaultEndpoint(pEnum);
                    if (pDefChk != IntPtr.Zero)
                    {
                        try { initialDefaultId = GetDeviceId(pDefChk); }
                        finally { SafeRelease(pDefChk); }
                    }
                }
                long lastDevCheckTick = Environment.TickCount64;

                if (!TryInitializeLoopbackClient(pDevice, out pClient, out mixFormatPtr) || pClient == IntPtr.Zero || mixFormatPtr == IntPtr.Zero)
                {
                    Thread.Sleep(750);
                    continue;
                }

                var wf = *(WAVEFORMATEX*)mixFormatPtr;
                _sampleRate = Math.Max(8000, (int)wf.nSamplesPerSec);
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

                var fnGetService = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(pClient, 14);
                if (fnGetService(pClient, ref iidCapture, out pCapture) != 0 || pCapture == IntPtr.Zero)
                {
                    Thread.Sleep(750);
                    continue;
                }

                var fnStart = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(pClient, 10);
                if (fnStart(pClient) != 0)
                {
                    Thread.Sleep(750);
                    continue;
                }
                started = true;

                var fnGetBuffer = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, out uint, out uint, out ulong, out ulong, int>)GetVtbl(pCapture, 3);
                var fnReleaseBuffer = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)GetVtbl(pCapture, 4);
                var fnGetNextPkt = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtbl(pCapture, 5);

                int silentTicks = 0;
                while (_running)
                {
                    if (_deviceSwitchRequested)
                        break;

                    long nowTick = Environment.TickCount64;
                    if (isAuto && nowTick - lastDevCheckTick >= 2000)
                    {
                        lastDevCheckTick = nowTick;
                        IntPtr pCurDef = GetDefaultEndpoint(pEnum);
                        if (pCurDef != IntPtr.Zero)
                        {
                            try
                            {
                                string curDefId = GetDeviceId(pCurDef);
                                if (!string.IsNullOrEmpty(curDefId) && !curDefId.Equals(initialDefaultId, StringComparison.OrdinalIgnoreCase))
                                    break; // Default audio output switched (e.g. speakers <-> headphones) -> reconnect!
                            }
                            finally { SafeRelease(pCurDef); }
                        }

                        // If current endpoint has no audio, auto-follow whichever active output device IS playing!
                        if (silentTicks >= 10 || !_hasAudio)
                        {
                            string louderId = FindLouderActiveEndpointId(pEnum, activeDeviceId);
                            if (!string.IsNullOrEmpty(louderId))
                                break;
                        }
                    }

                    if (nowTick - _lastSessionCheckTick >= 2000)
                    {
                        _lastSessionCheckTick = nowTick;
                        EvaluateAudioSessionFilter(pDevice);
                    }

                    if (fnGetNextPkt(pCapture, out uint packetFrames) != 0)
                        break; // Device invalidated / disconnected -> reconnect cleanly!

                    if (packetFrames == 0)
                    {
                        silentTicks++;
                        OnSilenceTick?.Invoke();
                        if (silentTicks >= 10)
                        {
                            lock (_lock)
                            {
                                for (int i = 0; i < FftBins; i++) _magnitudes[i] *= 0.72f;
                            }
                        }
                        Thread.Sleep(silentTicks >= 10 ? 120 : 18);
                        continue;
                    }

                    silentTicks = 0;
                    bool gotSamples = false;
                    bool hadNonSilent = false;
                    var monoSink = OnMonoSamples;
                    int batchCount = 0;

                    while (packetFrames > 0 && _running)
                    {
                        if (fnGetBuffer(pCapture, out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _) != 0)
                            break;

                        bool silentFlag = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0;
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

                        fnReleaseBuffer(pCapture, numFrames);
                        gotSamples = true;
                        if (fnGetNextPkt(pCapture, out packetFrames) != 0) break;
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
            }
            catch
            {
                Thread.Sleep(600);
            }
            finally
            {
                if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
                if (started && pClient != IntPtr.Zero)
                {
                    try
                    {
                        var fnStop = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(pClient, 11);
                        fnStop(pClient);
                    }
                    catch { }
                }
                SafeRelease(pCapture);
                SafeRelease(pClient);
                SafeRelease(pDevice);
                SafeRelease(pEnum);
            }
        }
    }

    private void ComputeFft()
    {
        int pos = _ringPos;
        for (int i = 0; i < FftSize; i++)
        {
            _fftRe[_bitRev[i]] = _ring[(pos + i) & (FftSize - 1)] * _window[i];
            _fftIm[i] = 0f;
        }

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

    private void EvaluateAudioSessionFilter(IntPtr pDevice)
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

        IntPtr pMgr = IntPtr.Zero;
        IntPtr pSessEnum = IntPtr.Zero;
        try
        {
            Guid iidMgr = IID_IAudioSessionManager2;
            var fnActivate = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)GetVtbl(pDevice, 3);
            if (fnActivate(pDevice, ref iidMgr, CLSCTX_ALL, IntPtr.Zero, out pMgr) != 0 || pMgr == IntPtr.Zero)
            {
                _filterAllowsAudio = true;
                return;
            }

            var fnGetSessEnum = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(pMgr, 5);
            if (fnGetSessEnum(pMgr, out pSessEnum) != 0 || pSessEnum == IntPtr.Zero)
            {
                _filterAllowsAudio = true;
                return;
            }

            var fnGetCount = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)GetVtbl(pSessEnum, 3);
            var fnGetSess = (delegate* unmanaged[Stdcall]<IntPtr, int, out IntPtr, int>)GetVtbl(pSessEnum, 4);
            if (fnGetCount(pSessEnum, out int count) != 0)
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
                IntPtr pCtrl = IntPtr.Zero;
                IntPtr pMeter = IntPtr.Zero;
                IntPtr pCtrl2 = IntPtr.Zero;
                try
                {
                    if (fnGetSess(pSessEnum, i, out pCtrl) != 0 || pCtrl == IntPtr.Zero) continue;

                    float peak = 0f;
                    Guid iidMeter = IID_IAudioMeterInformation;
                    if (QueryInterface(pCtrl, ref iidMeter, out pMeter) == 0 && pMeter != IntPtr.Zero)
                    {
                        var fnPeak = (delegate* unmanaged[Stdcall]<IntPtr, out float, int>)GetVtbl(pMeter, 3);
                        fnPeak(pMeter, out peak);
                    }
                    if (peak < 0.002f) continue;

                    string procName = "";
                    Guid iidCtrl2 = IID_IAudioSessionControl2;
                    if (QueryInterface(pCtrl, ref iidCtrl2, out pCtrl2) == 0 && pCtrl2 != IntPtr.Zero)
                    {
                        var fnGetPid = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtbl(pCtrl2, 14);
                        if (fnGetPid(pCtrl2, out uint pid) == 0 && pid != 0)
                            procName = QueryProcessNameFast(pid);
                    }
                    if (string.IsNullOrEmpty(procName)) continue;

                    bool inList = apps.Contains(procName);
                    bool allowed = mode == "Whitelist" ? inList : !inList;
                    if (allowed) { anyAllowedActive = true; firstAllowed ??= procName; }
                    else { anyBlockedActive = true; firstBlocked ??= procName; }
                }
                finally
                {
                    SafeRelease(pCtrl2);
                    SafeRelease(pMeter);
                    SafeRelease(pCtrl);
                }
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
            SafeRelease(pSessEnum);
            SafeRelease(pMgr);
        }
    }

    private static IntPtr GetVtbl(IntPtr obj, int slot) => ((IntPtr*)(*(IntPtr*)obj))[slot];

    private static int QueryInterface(IntPtr obj, ref Guid iid, out IntPtr ppv)
    {
        ppv = IntPtr.Zero;
        if (obj == IntPtr.Zero) return -1;
        var fnQi = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(obj, 0);
        return fnQi(obj, ref iid, out ppv);
    }

    private static void SafeRelease(IntPtr p)
    {
        if (p == IntPtr.Zero) return;
        try
        {
            var fnRelease = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtbl(p, 2);
            fnRelease(p);
        }
        catch { }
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

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public void Dispose() => Stop();

    private static readonly Guid CLSID_MMDeviceEnumerator        = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator         = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioClient                = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IID_IAudioCaptureClient         = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    private static readonly Guid IID_IAudioMeterInformation      = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
    private static readonly Guid IID_IAudioSessionManager2       = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid IID_IAudioSessionControl2       = new("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d");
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
}
