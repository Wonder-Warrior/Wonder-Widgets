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
    private long _lastFftTick;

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

            // Soft automatic gain control so quiet lo-fi and loud EDM both look great
            if (framePeak > 0.015f)
            {
                float targetGain = Math.Clamp(0.88f / MathF.Max(0.18f, framePeak), 0.55f, 2.6f);
                _autoGain = _autoGain * 0.94f + targetGain * 0.06f;
                _hasAudio = true;
            }
            else
            {
                _autoGain = _autoGain * 0.98f + 1.0f * 0.02f;
                _hasAudio = false;
            }

            float g = _autoGain * Math.Clamp(sensitivity, 0.3f, 3.5f);
            for (int i = 0; i < n; i++)
                dest[i] = Math.Clamp(dest[i] * g, 0f, 1f);

            return _hasAudio;
        }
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
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                // Prefer eMultimedia (1) which music/browsers target, fall back to eConsole (0)
                if ((enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device) != 0 || device == null) &&
                    (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 0 /* eConsole */, out device) != 0 || device == null))
                {
                    Thread.Sleep(750);
                    continue;
                }
                string activeDeviceId = device.GetId(out string devId) == 0 ? (devId ?? "") : "";
                long lastDevCheckTick = Environment.TickCount64;

                Guid iidAudioClient = typeof(IAudioClient).GUID;
                if (device.Activate(ref iidAudioClient, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out object clientObj) != 0)
                {
                    Thread.Sleep(750);
                    continue;
                }
                client = (IAudioClient)clientObj;

                if (client.GetMixFormat(out mixFormatPtr) != 0 || mixFormatPtr == IntPtr.Zero)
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

                // Try default device period (0) first for maximum driver compatibility, then 30ms / 100ms
                const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
                int hr = client.Initialize(0 /* SHARED */, AUDCLNT_STREAMFLAGS_LOOPBACK, 0, 0, mixFormatPtr, IntPtr.Zero);
                if (hr != 0)
                    hr = client.Initialize(0 /* SHARED */, AUDCLNT_STREAMFLAGS_LOOPBACK, 300_000, 0, mixFormatPtr, IntPtr.Zero);
                if (hr != 0)
                    hr = client.Initialize(0 /* SHARED */, AUDCLNT_STREAMFLAGS_LOOPBACK, 1_000_000, 0, mixFormatPtr, IntPtr.Zero);
                if (hr != 0)
                {
                    Thread.Sleep(750);
                    continue;
                }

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
                    long nowTick = Environment.TickCount64;
                    if (nowTick - lastDevCheckTick >= 3000)
                    {
                        lastDevCheckTick = nowTick;
                        IMMDevice? curDev = null;
                        if ((enumerator.GetDefaultAudioEndpoint(0, 1, out curDev) == 0 && curDev != null) ||
                            (enumerator.GetDefaultAudioEndpoint(0, 0, out curDev) == 0 && curDev != null))
                        {
                            try
                            {
                                string curId = curDev.GetId(out string cid) == 0 ? (cid ?? "") : "";
                                if (!string.IsNullOrEmpty(curId) && !curId.Equals(activeDeviceId, StringComparison.OrdinalIgnoreCase))
                                    break; // Default audio output switched (e.g. speakers <-> headphones) -> reconnect!
                            }
                            finally { Marshal.ReleaseComObject(curDev); }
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
                            float invCh = 1f / channels;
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
                            float invCh = 1f / (2147483648f * channels);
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
                            float invCh = 1f / (8388608f * channels);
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
                            float invCh = 1f / (32768f * channels);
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

    public void Dispose() => Stop();

    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");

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
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);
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
