using System.Runtime.InteropServices;

namespace WonderSpotifyAddon;

/// <summary>
/// Studio-grade, zero-dependency, zero-RCW native WASAPI Loopback Beat Tracker.
///
/// Architecture (inspired by Ellis 2007 / SuperFlux / HPR Percussive Separation):
/// 1. Fixed 512-sample hops (10.67 ms @ 48 kHz) eliminate WASAPI packet timing jitter.
/// 2. Online Harmonic-Percussive Separation (7-frame temporal median subtraction across
///    the 2048-pt FFT spectrum): removes sustained horizontal harmonics (vocals, sax,
///    synths, organs, guitars) leaving ONLY vertical percussive transients (kicks/drums).
/// 3. Multi-band Percussive Onset Strength (sub-kick 35-115 Hz + percussive attack 115-300 Hz
///    gated by real 4th-order 105 Hz low-pass kick body) cleanly separates drums from dense mixes.
/// 4. 4.5-second Harmonic Comb-Filter Tempo &amp; Phase Estimator (72-168 BPM) + Phase-Locked Loop:
///    locks steadily onto the song's real groove so dense multi-instrument songs (like TV Girl)
///    never go "all over the place", while never missing masked beats during a steady groove
///    and staying completely calm during drumless vocal/sax breakdowns.
/// </summary>
internal sealed unsafe class AudioBeatDetector : IDisposable
{
    private const int FftSize = 2048;
    private const int HalfFft = FftSize / 2;
    private const int HopSize = 512;          // Exact 10.67 ms hop at 48 kHz
    private const int MaxBins = 72;           // Covers up to ~1680 Hz
    private const int MedFrames = 7;          // 7-frame (~75 ms) temporal median for harmonic removal
    private const int OssRingLen = 420;       // ~4.5 seconds of onset strength for comb tempo lock

    private readonly float[] _ring = new float[FftSize];
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];
    private readonly int[] _bitRev = new int[FftSize];
    private readonly float[] _twiddleRe = new float[FftSize];
    private readonly float[] _twiddleIm = new float[FftSize];

    // Per-bin 7-frame temporal history for online harmonic-percussive separation
    private readonly float[] _specHist = new float[MaxBins * MedFrames];
    private readonly float[] _prevPerc = new float[MaxBins];

    // 4.5-second onset & kick energy rings for autocorrelation tempo + phase alignment
    private readonly float[] _ossRing = new float[OssRingLen];
    private readonly float[] _kickRing = new float[OssRingLen];
    private readonly float[] _tempoBelief = new float[96]; // Smooth long-term BPM belief (no 3:2 jumping!)
    private readonly float[] _localHist = new float[120];
    private readonly float[] _localSort = new float[120];

    private int _ringPos;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _externalMode;
    private volatile bool _hasAudio;

    // Persistent DSP state shared by standalone CaptureLoop and external shared-WASAPI feed
    private int _dspSampleRate;
    private float _b0, _b1, _b2, _a1, _a2;
    private float _x1A, _x2A, _y1A, _y2A;
    private float _x1B, _x2B, _y1B, _y2B;
    private int _subMin, _subMax, _punchMin, _punchMax, _harmMin, _harmMax;
    private float _hopSec, _hopMs;
    private int _hopAccum;
    private double _hopFullSq, _hopSubSq;
    private int _specFrameIdx, _ossPos, _ossCount, _locPos, _locCount, _hopsSinceTempo;
    private int _silentPackets, _quietHops;
    private float _prevSubRms, _songKickRef, _songOssRef, _envBass, _envPulse;
    private float _periodHops, _confidence, _phaseHops, _beatWinBestOss, _beatWinBestKick;
    private bool _beatFiredInCycle;
    private float _ossPrev2, _ossPrev1;
    private long _localLastBeatTick;

    private float _sensitivity = 1.0f;
    private float _bassLevel;        // 0..1 smoothed kick/bass envelope
    private float _beatPulse;        // 0..1 crisp beat impulse decaying smoothly
    private float _lastBeatStrength; // 0.60..1.0 normalized strength of last beat
    private float _estimatedBpm;     // live locked BPM (diagnostic / telemetry)
    private float _lockConfidence;   // 0..1 groove lock confidence
    private int _beatCounter;
    private long _lastBeatTick;

    public bool IsRunning => _running;
    public bool IsExternalMode => _externalMode;
    public bool HasActiveAudio => _hasAudio;
    public float BassLevel => Volatile.Read(ref _bassLevel);
    public float BeatPulse => Volatile.Read(ref _beatPulse);
    public float LastBeatStrength => Volatile.Read(ref _lastBeatStrength);
    public float EstimatedBpm => Volatile.Read(ref _estimatedBpm);
    public float LockConfidence => Volatile.Read(ref _lockConfidence);
    public int BeatCounter => Volatile.Read(ref _beatCounter);
    public long LastBeatTick => Volatile.Read(ref _lastBeatTick);

    public float Sensitivity
    {
        get => Volatile.Read(ref _sensitivity);
        set => Volatile.Write(ref _sensitivity, Math.Clamp(value, 0.35f, 2.50f));
    }

    public AudioBeatDetector()
    {
        for (int i = 0; i < FftSize; i++)
            _window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));

        int j = 0;
        for (int i = 0; i < FftSize; i++)
        {
            _bitRev[i] = j;
            int bit = HalfFft;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
        }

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
        if (_running && !_externalMode) return;
        _externalMode = false;
        _running = true;
        _thread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "WonderMusic-PLLGroove",
            Priority = ThreadPriority.AboveNormal
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>Starts beat detection without opening a second WASAPI stream; fed via FeedMonoSamples.</summary>
    public void StartExternal()
    {
        if (_running && _externalMode) return;
        _running = false;
        _thread = null;
        _externalMode = true;
        _running = true;
        _dspSampleRate = 0;
    }

    public void Stop()
    {
        _running = false;
        _externalMode = false;
        _thread = null;
        _hasAudio = false;
        _dspSampleRate = 0;
        Volatile.Write(ref _bassLevel, 0f);
        Volatile.Write(ref _beatPulse, 0f);
        Volatile.Write(ref _estimatedBpm, 0f);
        Volatile.Write(ref _lockConfidence, 0f);
    }

    public void FeedMonoSamples(float[] samples, int count, int sampleRate)
    {
        if (!_running || !_externalMode || count <= 0) return;
        if (_dspSampleRate != sampleRate)
            InitDsp(sampleRate);
        _silentPackets = 0;
        for (int i = 0; i < count; i++)
            ProcessMonoSample(samples[i]);
    }

    public void OnExternalSilenceTick()
    {
        if (!_running || !_externalMode) return;
        HandleSilencePacket();
    }

    private void InitDsp(int sampleRate)
    {
        sampleRate = Math.Max(8000, sampleRate);
        _dspSampleRate = sampleRate;

        // 4th-order 105 Hz Linkwitz-Riley low-pass biquad (steep 24 dB/oct sub-kick isolation)
        float fc = 105f;
        float omega = 2f * MathF.PI * fc / sampleRate;
        float sn = MathF.Sin(omega);
        float cs = MathF.Cos(omega);
        float alpha = sn / (2f * 0.70710678f);
        float a0 = 1f + alpha;
        _b0 = ((1f - cs) * 0.5f) / a0;
        _b1 = (1f - cs) / a0;
        _b2 = _b0;
        _a1 = (-2f * cs) / a0;
        _a2 = (1f - alpha) / a0;

        _x1A = _x2A = _y1A = _y2A = 0f;
        _x1B = _x2B = _y1B = _y2B = 0f;

        float binHz = sampleRate / (float)FftSize;
        _subMin   = Math.Max(1, (int)MathF.Floor(32f / binHz));
        _subMax   = Math.Clamp((int)MathF.Ceiling(115f / binHz), _subMin + 1, 8);
        _punchMin = _subMax + 1;
        _punchMax = Math.Clamp((int)MathF.Ceiling(240f / binHz), _punchMin, 14);
        _harmMin  = Math.Clamp((int)MathF.Floor(280f / binHz), _punchMax + 1, MaxBins - 10);
        _harmMax  = Math.Clamp((int)MathF.Ceiling(1600f / binHz), _harmMin + 4, MaxBins - 1);

        Array.Clear(_ring);
        Array.Clear(_specHist);
        Array.Clear(_prevPerc);
        Array.Clear(_ossRing);
        Array.Clear(_kickRing);
        Array.Clear(_tempoBelief);
        Array.Clear(_localHist);
        _ringPos = 0;

        _hopSec = HopSize / (float)sampleRate;
        _hopMs = _hopSec * 1000f;
        _hopAccum = 0;
        _hopFullSq = 0;
        _hopSubSq = 0;

        _specFrameIdx = 0;
        _ossPos = 0; _ossCount = 0;
        _locPos = 0; _locCount = 0;
        _hopsSinceTempo = 0;
        _silentPackets = 0;
        _quietHops = 0;

        _prevSubRms = 0f;
        _songKickRef = 0.012f;
        _songOssRef = 0.015f;
        _envBass = 0f;
        _envPulse = 0f;

        _periodHops = 0f;
        _confidence = 0f;
        _phaseHops = 0f;
        _beatWinBestOss = 0f;
        _beatWinBestKick = 0f;
        _beatFiredInCycle = false;
        _ossPrev2 = 0f;
        _ossPrev1 = 0f;
        _localLastBeatTick = 0;
    }

    private void HandleSilencePacket()
    {
        _silentPackets++;
        _envBass *= 0.88f;
        _envPulse *= 0.84f;
        if (_envBass < 0.004f) _envBass = 0f;
        if (_envPulse < 0.004f) _envPulse = 0f;
        if (_silentPackets >= 12)
        {
            _hasAudio = false;
            _confidence *= 0.85f;
            Volatile.Write(ref _lockConfidence, _confidence);
        }
        Volatile.Write(ref _bassLevel, _envBass);
        Volatile.Write(ref _beatPulse, _envPulse);
    }

    private static float Median7(float a0, float a1, float a2, float a3, float a4, float a5, float a6)
    {
        static void Sort2(ref float x, ref float y) { if (x > y) (x, y) = (y, x); }
        Sort2(ref a0, ref a6); Sort2(ref a2, ref a3); Sort2(ref a4, ref a5);
        Sort2(ref a0, ref a2); Sort2(ref a1, ref a4); Sort2(ref a3, ref a6);
        Sort2(ref a0, ref a1); Sort2(ref a2, ref a5); Sort2(ref a3, ref a4);
        Sort2(ref a1, ref a2); Sort2(ref a4, ref a6);
        Sort2(ref a2, ref a3); Sort2(ref a4, ref a5);
        Sort2(ref a1, ref a2); Sort2(ref a3, ref a4); Sort2(ref a5, ref a6);
        return a3;
    }

    private void ProcessMonoSample(float mono)
    {
        float yA = _b0 * mono + _b1 * _x1A + _b2 * _x2A - _a1 * _y1A - _a2 * _y2A;
        _x2A = _x1A; _x1A = mono; _y2A = _y1A; _y1A = yA;

        float yB = _b0 * yA + _b1 * _x1B + _b2 * _x2B - _a1 * _y1B - _a2 * _y2B;
        _x2B = _x1B; _x1B = yA; _y2B = _y1B; _y1B = yB;

        _hopFullSq += mono * mono;
        _hopSubSq  += yB * yB;

        _ring[_ringPos] = mono;
        _ringPos = (_ringPos + 1) & (FftSize - 1);
        _hopAccum++;

        if (_hopAccum < HopSize) return;

        float fullRms = MathF.Sqrt((float)(_hopFullSq / _hopAccum));
        float subRms  = MathF.Sqrt((float)(_hopSubSq / _hopAccum));
        _hopAccum = 0;
        _hopFullSq = 0;
        _hopSubSq = 0;

        bool audioNow = fullRms > 0.0005f;
        _hasAudio = audioNow;
        if (!audioNow)
        {
            _quietHops++;
            if (_quietHops > 60)
            {
                _confidence = 0f;
                _periodHops = 0f;
                _ossCount = 0;
                Array.Clear(_tempoBelief);
                Volatile.Write(ref _estimatedBpm, 0f);
                Volatile.Write(ref _lockConfidence, 0f);
            }
            _envBass *= 0.88f;
            _envPulse *= 0.85f;
            Volatile.Write(ref _bassLevel, _envBass);
            Volatile.Write(ref _beatPulse, _envPulse);
            return;
        }
        _quietHops = 0;

        ComputeFft();

        int frameSlot = _specFrameIdx % MedFrames;
        _specFrameIdx++;

        float percSubFlux = 0f;
        float percPunchFlux = 0f;
        float harmMidFlux = 0f;

        for (int k = _subMin; k <= _harmMax; k++)
        {
            float mag = MathF.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]) / (FftSize * 0.25f);
            int baseOff = k * MedFrames;
            _specHist[baseOff + frameSlot] = mag;

            float harmonicEst = Median7(
                _specHist[baseOff],     _specHist[baseOff + 1], _specHist[baseOff + 2],
                _specHist[baseOff + 3], _specHist[baseOff + 4], _specHist[baseOff + 5], _specHist[baseOff + 6]);

            float perc = MathF.Max(0f, mag - harmonicEst * 1.12f);
            float rise = MathF.Max(0f, perc - _prevPerc[k]);
            _prevPerc[k] = perc;

            if (k <= _subMax) percSubFlux += rise;
            else if (k <= _punchMax) percPunchFlux += rise;
            else if (k >= _harmMin) harmMidFlux += rise;
        }

        percSubFlux   /= Math.Max(1, _subMax - _subMin + 1);
        percPunchFlux /= Math.Max(1, _punchMax - _punchMin + 1);
        harmMidFlux   /= Math.Max(1, _harmMax - _harmMin + 1);

        float subRise = MathF.Max(0f, subRms - _prevSubRms);
        _prevSubRms = subRms;

        float subShare = subRms / MathF.Max(0.001f, fullRms);
        float drumRatio = (percSubFlux * 1.6f + percPunchFlux * 0.6f) / MathF.Max(0.0004f, harmMidFlux * 2.4f);
        float purity = Math.Clamp(drumRatio, 0f, 1.4f);
        if (subShare < 0.16f) purity *= (subShare / 0.16f) * (subShare / 0.16f);

        float oss = (subRise * 0.55f + percSubFlux * 0.35f + percPunchFlux * 0.10f) * purity;

        if (subRms > _songKickRef) _songKickRef = _songKickRef * 0.72f + subRms * 0.28f;
        else _songKickRef = MathF.Max(0.003f, _songKickRef * MathF.Exp(-_hopSec / 7.5f));

        if (oss > _songOssRef) _songOssRef = _songOssRef * 0.78f + oss * 0.22f;
        else _songOssRef = MathF.Max(0.002f, _songOssRef * MathF.Exp(-_hopSec / 6.5f));

        float normBass = Math.Clamp(subRms / MathF.Max(0.004f, _songKickRef), 0f, 1.25f);
        if (normBass > _envBass) _envBass = _envBass * 0.28f + MathF.Min(1f, normBass) * 0.72f;
        else _envBass *= MathF.Exp(-_hopSec * 7.0f);

        _ossRing[_ossPos] = oss;
        _kickRing[_ossPos] = subRms;
        _ossPos = (_ossPos + 1) % OssRingLen;
        if (_ossCount < OssRingLen) _ossCount++;

        _localHist[_locPos] = oss;
        _locPos = (_locPos + 1) % _localHist.Length;
        if (_locCount < _localHist.Length) _locCount++;

        _hopsSinceTempo++;
        if (_ossCount >= 160 && _hopsSinceTempo >= 32)
        {
            _hopsSinceTempo = 0;
            UpdateTempoAndPhase(_ossPos, _ossCount, _hopMs, ref _periodHops, ref _confidence, ref _phaseHops);
            Volatile.Write(ref _estimatedBpm, _periodHops > 0f ? 60000f / (_periodHops * _hopMs) : 0f);
            Volatile.Write(ref _lockConfidence, _confidence);
        }

        float sens = Volatile.Read(ref _sensitivity);
        long nowTick = Environment.TickCount64;
        long sinceLast = nowTick - _localLastBeatTick;
        bool fired = false;
        float firedStrength = 0f;

        if (_confidence >= 0.28f && _periodHops >= 32f && _periodHops <= 86f)
        {
            float prevPhase = _phaseHops;
            _phaseHops = (_phaseHops + 1f) % _periodHops;

            float halfP = _periodHops * 0.5f;
            if (prevPhase < halfP && _phaseHops >= halfP)
            {
                _beatFiredInCycle = false;
                _beatWinBestOss = 0f;
                _beatWinBestKick = 0f;
            }

            float signedOff = _phaseHops <= halfP ? _phaseHops : (_phaseHops - _periodHops);
            float winHalf = MathF.Max(4.0f, _periodHops * 0.16f);

            if (MathF.Abs(signedOff) <= winHalf)
            {
                if (oss > _beatWinBestOss) _beatWinBestOss = oss;
                if (subRms > _beatWinBestKick) _beatWinBestKick = subRms;

                float locMeanOss = 0f;
                for (int i = 0; i < _locCount; i++) locMeanOss += _localHist[i];
                locMeanOss /= Math.Max(1, _locCount);

                bool isCrest = _ossPrev1 > 0.0008f && _ossPrev1 >= _ossPrev2 && _ossPrev1 >= oss;
                bool pastCenter = signedOff >= 0.5f && signedOff <= 3.0f;

                float minKickRatio = Math.Clamp(0.36f / MathF.Sqrt(sens), 0.14f, 0.65f);
                float minOssMult   = Math.Clamp(0.95f / sens, 0.30f, 2.20f);
                float minSongOss   = Math.Clamp(0.24f / sens, 0.07f, 0.50f);

                bool hasImpact = _beatWinBestKick >= _songKickRef * minKickRatio
                              && _beatWinBestOss  >= MathF.Max(_songOssRef * minSongOss, MathF.Max(0.0012f, locMeanOss * minOssMult))
                              && subShare >= Math.Clamp(0.14f / MathF.Sqrt(sens), 0.06f, 0.28f);

                if (!_beatFiredInCycle && hasImpact && (isCrest || pastCenter) && sinceLast >= (long)(_periodHops * _hopMs * 0.68f))
                {
                    fired = true;
                    _beatFiredInCycle = true;

                    if (isCrest)
                        _phaseHops = (_phaseHops - signedOff * 0.30f + _periodHops) % _periodHops;

                    float impactRatio = _beatWinBestKick / MathF.Max(0.004f, _songKickRef);
                    firedStrength = Math.Clamp(0.58f + (impactRatio - 0.30f) * 0.65f, 0.60f, 1.0f);
                }
            }
            else if (sens >= 1.35f && sinceLast >= 180)
            {
                float distHalf = MathF.Abs(_phaseHops - halfP);
                if (distHalf <= winHalf * 0.65f
                    && _ossPrev1 >= _ossPrev2 && _ossPrev1 > oss
                    && _ossPrev1 >= _songOssRef * (0.72f / sens)
                    && subRms >= _songKickRef * 0.58f)
                {
                    fired = true;
                    firedStrength = 0.76f;
                }
            }
        }
        else if (_locCount >= 24)
        {
            bool isPeak = _ossPrev1 > 0.002f && _ossPrev1 >= _ossPrev2 && _ossPrev1 > oss;
            if (isPeak && sinceLast >= 240)
            {
                float sum = 0f;
                for (int i = 0; i < _locCount; i++) { _localSort[i] = _localHist[i]; sum += _localHist[i]; }
                Array.Sort(_localSort, 0, _locCount);
                float med = _localSort[_locCount / 2];
                float p80 = _localSort[(int)(_locCount * 0.80f)];
                float mean = sum / _locCount;
                float thresh = MathF.Max(med + MathF.Max(0.0012f, p80 - med) * (2.7f / sens), mean * (2.1f / MathF.Pow(sens, 0.6f)) + 0.0025f);

                if (_ossPrev1 > thresh
                    && subRms >= _songKickRef * Math.Clamp(0.46f / MathF.Sqrt(sens), 0.18f, 0.70f)
                    && subShare >= 0.20f)
                {
                    fired = true;
                    firedStrength = Math.Clamp(0.62f + (_ossPrev1 - thresh) / MathF.Max(0.002f, thresh) * 0.35f, 0.62f, 1.0f);
                }
            }
        }

        if (fired)
        {
            _localLastBeatTick = nowTick;
            _envPulse = MathF.Max(_envPulse, firedStrength);
            Volatile.Write(ref _lastBeatStrength, firedStrength);
            Volatile.Write(ref _lastBeatTick, nowTick);
            Interlocked.Increment(ref _beatCounter);
        }
        else
        {
            _envPulse *= MathF.Exp(-_hopSec * 5.8f);
        }

        _ossPrev2 = _ossPrev1;
        _ossPrev1 = oss;

        Volatile.Write(ref _bassLevel, Math.Clamp(_envBass, 0f, 1f));
        Volatile.Write(ref _beatPulse, Math.Clamp(_envPulse, 0f, 1f));
    }

    private void CaptureLoop()
    {
        const uint CLSCTX_ALL = 0x17;
        const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

        Guid clsidEnum = CLSID_MMDeviceEnumerator;
        Guid iidEnum = IID_IMMDeviceEnumerator;
        Guid iidAudioClient = IID_IAudioClient;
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
                if (CoCreateInstance(ref clsidEnum, IntPtr.Zero, CLSCTX_ALL, ref iidEnum, out pEnum) != 0 || pEnum == IntPtr.Zero)
                {
                    Thread.Sleep(500);
                    continue;
                }

                var fnGetDefault = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 4);
                if (fnGetDefault(pEnum, 0, 0, out pDevice) != 0 || pDevice == IntPtr.Zero)
                {
                    Thread.Sleep(500);
                    continue;
                }
                string activeDeviceId = GetDeviceId(pDevice);

                var fnActivate = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)GetVtbl(pDevice, 3);
                if (fnActivate(pDevice, ref iidAudioClient, CLSCTX_ALL, IntPtr.Zero, out pClient) != 0 || pClient == IntPtr.Zero)
                {
                    Thread.Sleep(500);
                    continue;
                }

                var fnGetMixFormat = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(pClient, 8);
                if (fnGetMixFormat(pClient, out mixFormatPtr) != 0 || mixFormatPtr == IntPtr.Zero)
                {
                    Thread.Sleep(500);
                    continue;
                }

                var wf = *(WAVEFORMATEX*)mixFormatPtr;
                int channels = Math.Max(1, (int)wf.nChannels);
                int sampleRate = Math.Max(8000, (int)wf.nSamplesPerSec);
                int bitsPerSample = wf.wBitsPerSample;
                bool isFloat = wf.wFormatTag == 3;
                if (wf.wFormatTag == 0xFFFE && wf.cbSize >= 22)
                {
                    Guid subFormat = *(Guid*)((byte*)mixFormatPtr + Marshal.SizeOf<WAVEFORMATEX>() + 6);
                    isFloat = subFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
                }

                var fnInit = (delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, IntPtr, IntPtr, int>)GetVtbl(pClient, 3);
                if (fnInit(pClient, 0, AUDCLNT_STREAMFLAGS_LOOPBACK, 300_000, 0, mixFormatPtr, IntPtr.Zero) != 0)
                {
                    Thread.Sleep(500);
                    continue;
                }

                var fnGetService = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(pClient, 14);
                if (fnGetService(pClient, ref iidCapture, out pCapture) != 0 || pCapture == IntPtr.Zero)
                {
                    Thread.Sleep(500);
                    continue;
                }

                var fnStart = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(pClient, 10);
                if (fnStart(pClient) != 0)
                {
                    Thread.Sleep(500);
                    continue;
                }
                started = true;

                var fnGetBuffer = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, out uint, out uint, out ulong, out ulong, int>)GetVtbl(pCapture, 3);
                var fnReleaseBuffer = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)GetVtbl(pCapture, 4);
                var fnGetNextPkt = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtbl(pCapture, 5);

                InitDsp(sampleRate);
                long lastDevCheckTick = Environment.TickCount64;

                while (_running && !_externalMode)
                {
                    long chkTick = Environment.TickCount64;
                    if (chkTick - lastDevCheckTick >= 3000)
                    {
                        lastDevCheckTick = chkTick;
                        string curDefId = GetDefaultDeviceId(pEnum);
                        if (!string.IsNullOrEmpty(curDefId) && !curDefId.Equals(activeDeviceId, StringComparison.OrdinalIgnoreCase))
                            break;
                    }

                    if (fnGetNextPkt(pCapture, out uint packetFrames) != 0) break;

                    if (packetFrames == 0)
                    {
                        HandleSilencePacket();
                        Thread.Sleep(_silentPackets >= 12 ? 120 : 18);
                        continue;
                    }

                    _silentPackets = 0;

                    while (_running && !_externalMode && packetFrames > 0)
                    {
                        if (fnGetBuffer(pCapture, out IntPtr dataPtr, out uint frames, out uint flags, out _, out _) != 0)
                            break;

                        bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero;
                        float invCh = 1f / channels;
                        float inv16 = 1f / (32768f * channels);

                        for (uint f = 0; f < frames; f++)
                        {
                            float mono = 0f;
                            if (!silent)
                            {
                                if (isFloat && bitsPerSample == 32)
                                {
                                    float* src = (float*)dataPtr;
                                    int idx = (int)(f * channels);
                                    for (int c = 0; c < channels; c++) mono += src[idx + c];
                                    mono *= invCh;
                                }
                                else if (bitsPerSample == 16)
                                {
                                    short* src = (short*)dataPtr;
                                    int idx = (int)(f * channels);
                                    for (int c = 0; c < channels; c++) mono += src[idx + c];
                                    mono *= inv16;
                                }
                            }
                            ProcessMonoSample(mono);
                        }

                        fnReleaseBuffer(pCapture, frames);
                        if (fnGetNextPkt(pCapture, out packetFrames) != 0) break;
                    }
                }
            }
            catch
            {
                Thread.Sleep(500);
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

    /// <summary>
    /// Harmonic Comb-Filter Tempo &amp; Phase estimator over the last 4.5 seconds of percussive OSS.
    /// Sums correlation at lag, 2*lag, and 3*lag with a human tempo prior (~112 BPM) so dense
    /// multi-instrument mixes cleanly lock onto the real drum beat period AND phase!
    /// </summary>
    private void UpdateTempoAndPhase(int head, int count, float hopMs, ref float periodHops, ref float confidence, ref float phaseHops)
    {
        // Search 72 .. 168 BPM -> period ~357 ms .. 833 ms (lags ~33 .. 78)
        int minLag = Math.Max(28, (int)MathF.Round(357f / hopMs));
        int maxLag = Math.Min(Math.Min(count / 2 - 4, _tempoBelief.Length - 1), (int)MathF.Round(833f / hopMs));
        if (maxLag <= minLag + 2) return;

        // Compute mean OSS over the window -> zero-mean autocorrelation removes DC floor so true BPM towers above noise!
        int winN = Math.Min(count, 320);
        float ossMean = 0f;
        for (int i = 0; i < winN; i++)
            ossMean += _ossRing[(head - 1 - i + OssRingLen) % OssRingLen];
        ossMean /= Math.Max(1, winN);

        float bestScore = 0f;
        float sumScore = 0f;
        int bestLag = minLag;
        int evals = 0;

        for (int lag = minLag; lag <= maxLag; lag++)
        {
            float c1 = 0f, c2 = 0f, c3 = 0f;
            int n1 = Math.Min(count - lag, 260);
            for (int i = 0; i < n1; i++)
            {
                int a = (head - 1 - i + OssRingLen) % OssRingLen;
                int b = (a - lag + OssRingLen) % OssRingLen;
                c1 += (_ossRing[a] - ossMean) * (_ossRing[b] - ossMean);
            }
            c1 = MathF.Max(0f, c1 / Math.Max(1, n1));

            int lag2 = lag * 2;
            if (count > lag2 + 20)
            {
                int n2 = Math.Min(count - lag2, 200);
                for (int i = 0; i < n2; i++)
                {
                    int a = (head - 1 - i + OssRingLen) % OssRingLen;
                    int b = (a - lag2 + OssRingLen) % OssRingLen;
                    c2 += (_ossRing[a] - ossMean) * (_ossRing[b] - ossMean);
                }
                c2 = MathF.Max(0f, c2 / Math.Max(1, n2));
            }

            int lag3 = lag * 3;
            if (count > lag3 + 20)
            {
                int n3 = Math.Min(count - lag3, 140);
                for (int i = 0; i < n3; i++)
                {
                    int a = (head - 1 - i + OssRingLen) % OssRingLen;
                    int b = (a - lag3 + OssRingLen) % OssRingLen;
                    c3 += (_ossRing[a] - ossMean) * (_ossRing[b] - ossMean);
                }
                c3 = MathF.Max(0f, c3 / Math.Max(1, n3));
            }

            float comb = c1 * 0.55f + c2 * 0.30f + c3 * 0.15f;

            // Gentle log-normal human tempo prior centered around 114 BPM
            float bpm = 60000f / (lag * hopMs);
            float logDist = MathF.Log2(bpm / 114f);
            float prior = MathF.Exp(-0.5f * (logDist * logDist) / (0.55f * 0.55f));
            float rawScore = comb * (0.40f + 0.60f * prior);

            // Exponentially integrate into persistent _tempoBelief histogram -> eliminates 3:2 / 2:3 jumping!
            _tempoBelief[lag] = _tempoBelief[lag] * 0.72f + rawScore * 0.28f;
            float score = _tempoBelief[lag];

            sumScore += score;
            evals++;
            if (score > bestScore)
            {
                bestScore = score;
                bestLag = lag;
            }
        }

        float avgScore = sumScore / Math.Max(1, evals);
        if (avgScore <= 1e-9f || bestScore < avgScore * 1.45f)
        {
            confidence *= 0.85f;
            return;
        }

        float newConf = Math.Clamp((bestScore / avgScore - 1.35f) * 0.40f, 0f, 1f);
        confidence = confidence * 0.60f + newConf * 0.40f;

        bool tempoChanged = periodHops <= 0f || MathF.Abs(bestLag - periodHops) / periodHops > 0.14f;
        periodHops = tempoChanged ? bestLag : (periodHops * 0.82f + bestLag * 0.18f);

        // Align beat phase: slide a 4-beat comb across [0 .. bestLag) to find exact drum downbeat phase!
        int pInt = Math.Max(28, (int)MathF.Round(periodHops));
        int bestOffset = 0;
        float bestPhaseScore = -1f;
        int numBeats = Math.Min(5, (count - 2) / pInt);
        if (numBeats >= 2)
        {
            for (int off = 0; off < pInt; off++)
            {
                float ps = 0f;
                for (int b = 0; b < numBeats; b++)
                {
                    int back = off + b * pInt;
                    if (back >= count) break;
                    int idx = (head - 1 - back + OssRingLen) % OssRingLen;
                    // Small 3-hop triangle kernel around each comb tooth for robust alignment
                    int idxL = (idx - 1 + OssRingLen) % OssRingLen;
                    int idxR = (idx + 1) % OssRingLen;
                    float tooth = (_ossRing[idx] * 0.6f + _ossRing[idxL] * 0.2f + _ossRing[idxR] * 0.2f)
                                * (0.4f + 0.6f * (_kickRing[idx] > 0f ? 1f : 0f));
                    ps += tooth * (1f - b * 0.12f); // slight recency bias
                }
                if (ps > bestPhaseScore)
                {
                    bestPhaseScore = ps;
                    bestOffset = off;
                }
            }

            // `bestOffset` is how many hops ago the last beat grid tooth occurred -> that IS the true current phase!
            float targetPhase = bestOffset % periodHops;
            if (tempoChanged)
            {
                phaseHops = targetPhase;
            }
            else
            {
                // Shortest circular delta on [0 .. periodHops)
                float delta = targetPhase - phaseHops;
                if (delta > periodHops * 0.5f) delta -= periodHops;
                if (delta < -periodHops * 0.5f) delta += periodHops;
                phaseHops = (phaseHops + delta * 0.30f + periodHops) % periodHops;
            }
        }
    }

    private static IntPtr GetVtbl(IntPtr obj, int slot) => ((IntPtr*)(*(IntPtr*)obj))[slot];

    private static string GetDeviceId(IntPtr pDevice)
    {
        if (pDevice == IntPtr.Zero) return "";
        IntPtr pStr = IntPtr.Zero;
        try
        {
            // IMMDevice::GetId (slot 5)
            var fnGetId = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(pDevice, 5);
            if (fnGetId(pDevice, out pStr) == 0 && pStr != IntPtr.Zero)
                return Marshal.PtrToStringUni(pStr) ?? "";
        }
        catch { }
        finally
        {
            if (pStr != IntPtr.Zero) Marshal.FreeCoTaskMem(pStr);
        }
        return "";
    }

    private static string GetDefaultDeviceId(IntPtr pEnum)
    {
        if (pEnum == IntPtr.Zero) return "";
        IntPtr pDev = IntPtr.Zero;
        try
        {
            var fnGetDefault = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)GetVtbl(pEnum, 4);
            if (fnGetDefault(pEnum, 0, 0, out pDev) == 0 && pDev != IntPtr.Zero)
                return GetDeviceId(pDev);
        }
        catch { }
        finally
        {
            SafeRelease(pDev);
        }
        return "";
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

    private void ComputeFft()
    {
        int pos = _ringPos;
        for (int i = 0; i < FftSize; i++)
        {
            _re[_bitRev[i]] = _ring[(pos + i) & (FftSize - 1)] * _window[i];
            _im[i] = 0f;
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
                    float tRe = _re[v] * wRe - _im[v] * wIm;
                    float tIm = _re[v] * wIm + _im[v] * wRe;
                    _re[v] = _re[u] - tRe;
                    _im[v] = _im[u] - tIm;
                    _re[u] += tRe;
                    _im[u] += tIm;
                }
            }
        }
    }

    public void Dispose() => Stop();

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator  = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioClient         = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IID_IAudioCaptureClient  = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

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
