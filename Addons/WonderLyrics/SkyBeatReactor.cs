using System.Runtime.InteropServices;

namespace WonderLyricsAddon;

/// <summary>
/// Zero-RCW native WASAPI structural beat-drop detector.
/// Distinguishes genuine song beat drops (chorus entries, post-breakdown/buildup impacts,
/// dramatic loudness + sub-bass step changes) from ordinary continuous heavy drums using
/// a 12-second rolling mean/variance Z-score gate, sustained impact check, and a 6.5 s
/// refractory cooldown so only truly impactful drop moments trigger word focus.
/// </summary>
internal sealed unsafe class SkyBeatReactor : IDisposable
{
    private const int FftSize = 1024;
    private const int HopSize = 512;       // ~10.7 ms at 48 kHz
    private const int HistLen = 1100;      // ~12 seconds of rolling history
    private const int PreWindow = 180;     // ~1.9 s pre-drop contrast window
    private const int PostWindow = 12;     // ~130 ms sustained impact window (rejects single-kick spikes!)

    private readonly float[] _ring = new float[FftSize];
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];
    private readonly float[] _bassHist = new float[HistLen];
    private readonly float[] _rmsHist = new float[HistLen];
    private int _ringPos;

    private Thread? _thread;
    private volatile bool _running;
    private float _dropBoost;     // 0..1 active ONLY during genuine beat drops
    private long _lastDropTs;

    public float DropBoost => Volatile.Read(ref _dropBoost);
    public long LastDropTs => Volatile.Read(ref _lastDropTs);

    public SkyBeatReactor()
    {
        for (int i = 0; i < FftSize; i++)
            _window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "WonderLyrics-DropDetector",
            Priority = ThreadPriority.BelowNormal
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread = null;
        Volatile.Write(ref _dropBoost, 0f);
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
            IntPtr pEnum = IntPtr.Zero, pDev = IntPtr.Zero, pClient = IntPtr.Zero, pCap = IntPtr.Zero, mixPtr = IntPtr.Zero;
            try
            {
                if (CoCreateInstance(ref clsidEnum, IntPtr.Zero, CLSCTX_ALL, ref iidEnum, out pEnum) != 0 || pEnum == IntPtr.Zero)
                { Thread.Sleep(1000); continue; }

                var fnGetDef = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)Vtbl(pEnum, 4);
                if (fnGetDef(pEnum, 0, 0, out pDev) != 0 || pDev == IntPtr.Zero)
                { Thread.Sleep(1000); continue; }

                string activeDevId = ReadDeviceId(pDev);
                long lastDevCheck = Environment.TickCount64;

                var fnAct = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)Vtbl(pDev, 3);
                if (fnAct(pDev, ref iidAudioClient, CLSCTX_ALL, IntPtr.Zero, out pClient) != 0 || pClient == IntPtr.Zero)
                { Thread.Sleep(1000); continue; }

                var fnGetMix = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)Vtbl(pClient, 8);
                if (fnGetMix(pClient, out mixPtr) != 0 || mixPtr == IntPtr.Zero)
                { Thread.Sleep(1000); continue; }

                var wf = *(WAVEFORMATEX*)mixPtr;
                int sampleRate = Math.Max(8000, (int)wf.nSamplesPerSec);
                int channels = Math.Max(1, (int)wf.nChannels);
                int bits = wf.wBitsPerSample;
                bool isFloat = wf.wFormatTag == 3;
                if (wf.wFormatTag == 0xFFFE && wf.cbSize >= 22)
                {
                    Guid sub = *(Guid*)((byte*)mixPtr + Marshal.SizeOf<WAVEFORMATEX>() + 6);
                    isFloat = sub == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
                }

                var fnInit = (delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, IntPtr, IntPtr, int>)Vtbl(pClient, 3);
                if (fnInit(pClient, 0, AUDCLNT_STREAMFLAGS_LOOPBACK, 300_000, 0, mixPtr, IntPtr.Zero) != 0)
                { Thread.Sleep(1000); continue; }

                var fnGetSvc = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)Vtbl(pClient, 14);
                if (fnGetSvc(pClient, ref iidCapture, out pCap) != 0 || pCap == IntPtr.Zero)
                { Thread.Sleep(1000); continue; }

                var fnStart = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(pClient, 10);
                if (fnStart(pClient) != 0)
                { Thread.Sleep(1000); continue; }

                var fnNextPkt = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)Vtbl(pCap, 5);
                var fnGetBuf  = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, out uint, out uint, out ulong, out ulong, int>)Vtbl(pCap, 3);
                var fnRelBuf  = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Vtbl(pCap, 4);

                Array.Clear(_bassHist);
                Array.Clear(_rmsHist);
                int histPos = 0;
                int histFilled = 0;
                int hopCounter = 0;
                int silentTicks = 0;
                float drop = 0f;
                long lastDropMs = 0;

                while (_running)
                {
                    long nowMs = Environment.TickCount64;
                    if (nowMs - lastDevCheck >= 1500)
                    {
                        lastDevCheck = nowMs;
                        if (fnGetDef(pEnum, 0, 0, out IntPtr pCurDev) == 0 && pCurDev != IntPtr.Zero)
                        {
                            string curId = ReadDeviceId(pCurDev);
                            SafeRelease(pCurDev);
                            if (!string.IsNullOrEmpty(curId) && !curId.Equals(activeDevId, StringComparison.OrdinalIgnoreCase))
                                break;
                        }
                    }

                    if (fnNextPkt(pCap, out uint pktFrames) != 0) break;
                    if (pktFrames == 0)
                    {
                        silentTicks++;
                        drop *= 0.90f;
                        Volatile.Write(ref _dropBoost, drop);
                        Thread.Sleep(silentTicks >= 12 ? 120 : 18);
                        continue;
                    }
                    silentTicks = 0;

                    while (pktFrames > 0 && _running)
                    {
                        if (fnGetBuf(pCap, out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _) != 0) break;
                        bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero;

                        for (uint f = 0; f < numFrames; f++)
                        {
                            float mono = 0f;
                            if (!silent)
                            {
                                if (isFloat && bits == 32)
                                {
                                    float* src = (float*)dataPtr + f * channels;
                                    for (int c = 0; c < channels; c++) mono += src[c];
                                    mono /= channels;
                                }
                                else if (bits == 16)
                                {
                                    short* src = (short*)dataPtr + f * channels;
                                    for (int c = 0; c < channels; c++) mono += src[c] / 32768f;
                                    mono /= channels;
                                }
                            }
                            _ring[_ringPos] = mono;
                            _ringPos = (_ringPos + 1) & (FftSize - 1);

                            if (++hopCounter >= HopSize)
                            {
                                hopCounter = 0;
                                var (bass, rms) = ComputeEnergy(sampleRate);
                                _bassHist[histPos] = bass;
                                _rmsHist[histPos] = rms;
                                histPos = (histPos + 1) % HistLen;
                                if (histFilled < HistLen) histFilled++;

                                // Require at least ~3.5 s of musical context before firing any drop
                                // and enforce a 6.5 s refractory cooldown between drops!
                                bool ready = histFilled >= 320 && (nowMs - lastDropMs) >= 6500;
                                if (ready && rms > 0.045f && bass > 0.025f)
                                {
                                    // 1. Sustained post-impact energy (~130 ms): rejects isolated single-kick spikes
                                    float postBass = AvgBack(_bassHist, histPos, 0, PostWindow);
                                    float postRms  = AvgBack(_rmsHist,  histPos, 0, PostWindow);

                                    // 2. Pre-drop context (~1.9 s before the impact window)
                                    float preBass = AvgBack(_bassHist, histPos, PostWindow + 4, PreWindow);
                                    float preRms  = AvgBack(_rmsHist,  histPos, PostWindow + 4, PreWindow);

                                    // 3. Brief pre-drop pocket (~350 ms right before impact — classic EDM/pop drop cue!)
                                    float pocketBass = AvgBack(_bassHist, histPos, PostWindow + 2, 32);

                                    // 4. Rolling song-wide mean & std over up to 12 seconds (makes continuous heavy drums self-normalize!)
                                    ComputeMeanStd(_bassHist, histFilled, out float meanB, out float stdB);
                                    ComputeMeanStd(_rmsHist,  histFilled, out float meanR, out float stdR);

                                    float zBass = (postBass - meanB) / MathF.Max(0.004f, stdB);
                                    float zRms  = (postRms  - meanR) / MathF.Max(0.006f, stdR);
                                    float bassJump = postBass / MathF.Max(0.004f, preBass);
                                    float rmsJump  = postRms  / MathF.Max(0.008f, preRms);
                                    float pocketRatio = postBass / MathF.Max(0.003f, pocketBass);

                                    // A genuine drop requires BOTH a sustained step-change over the previous ~2 seconds
                                    // AND standing well above the track's own 12-second drum variance!
                                    bool classicDrop = bassJump >= 1.85f && rmsJump >= 1.42f && zBass >= 1.85f && zRms >= 1.25f;
                                    bool pocketDrop  = pocketRatio >= 2.60f && bassJump >= 1.50f && rmsJump >= 1.30f && zBass >= 1.50f;

                                    if (classicDrop || pocketDrop)
                                    {
                                        lastDropMs = nowMs;
                                        drop = Math.Clamp(0.65f + (zBass - 1.5f) * 0.18f, 0.70f, 1.0f);
                                        Volatile.Write(ref _lastDropTs, System.Diagnostics.Stopwatch.GetTimestamp());
                                    }
                                    else
                                    {
                                        drop *= 0.962f; // Smooth ~750 ms glow hold after a drop triggers
                                    }
                                }
                                else
                                {
                                    drop *= 0.962f;
                                }

                                Volatile.Write(ref _dropBoost, drop);
                            }
                        }

                        fnRelBuf(pCap, numFrames);
                        if (fnNextPkt(pCap, out pktFrames) != 0) break;
                    }
                }

                try { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(pClient, 11))(pClient); } catch { }
            }
            catch { Thread.Sleep(800); }
            finally
            {
                if (mixPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixPtr);
                SafeRelease(pCap);
                SafeRelease(pClient);
                SafeRelease(pDev);
                SafeRelease(pEnum);
            }
        }
    }

    private static float AvgBack(float[] ring, int head, int skip, int count)
    {
        float sum = 0f;
        for (int i = 0; i < count; i++)
        {
            int idx = (head - 1 - skip - i) % HistLen;
            if (idx < 0) idx += HistLen;
            sum += ring[idx];
        }
        return sum / Math.Max(1, count);
    }

    private static void ComputeMeanStd(float[] ring, int count, out float mean, out float std)
    {
        int n = Math.Min(count, HistLen);
        float sum = 0f;
        for (int i = 0; i < n; i++) sum += ring[i];
        mean = sum / Math.Max(1, n);
        float varSum = 0f;
        for (int i = 0; i < n; i++)
        {
            float d = ring[i] - mean;
            varSum += d * d;
        }
        std = MathF.Sqrt(varSum / Math.Max(1, n));
    }

    private (float Bass, float Rms) ComputeEnergy(int sampleRate)
    {
        int pos = _ringPos;
        float sq = 0f;
        for (int i = 0; i < FftSize; i++)
        {
            float s = _ring[(pos + i) & (FftSize - 1)];
            sq += s * s;
            _re[i] = s * _window[i];
            _im[i] = 0f;
        }
        float rms = MathF.Sqrt(sq / FftSize);

        int j = 0;
        for (int i = 1; i < FftSize; i++)
        {
            int bit = FftSize >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (_re[i], _re[j]) = (_re[j], _re[i]);
        }

        for (int len = 2; len <= FftSize; len <<= 1)
        {
            float ang = -2f * MathF.PI / len;
            float wRe = MathF.Cos(ang), wIm = MathF.Sin(ang);
            int half = len >> 1;
            for (int i = 0; i < FftSize; i += len)
            {
                float curRe = 1f, curIm = 0f;
                for (int k = 0; k < half; k++)
                {
                    int u = i + k, v = u + half;
                    float tRe = _re[v] * curRe - _im[v] * curIm;
                    float tIm = _re[v] * curIm + _im[v] * curRe;
                    _re[v] = _re[u] - tRe;
                    _im[v] = _im[u] - tIm;
                    _re[u] += tRe;
                    _im[u] += tIm;
                    float nRe = curRe * wRe - curIm * wIm;
                    curIm = curRe * wIm + curIm * wRe;
                    curRe = nRe;
                }
            }
        }

        float hzPerBin = sampleRate / (float)FftSize;
        int b0 = Math.Max(1, (int)MathF.Floor(35f / hzPerBin));
        int b1 = Math.Min(FftSize / 2 - 1, (int)MathF.Ceiling(130f / hzPerBin));
        float sum = 0f;
        for (int b = b0; b <= b1; b++)
            sum += MathF.Sqrt(_re[b] * _re[b] + _im[b] * _im[b]);
        float bass = sum / (Math.Max(1, b1 - b0 + 1) * (FftSize * 0.25f));
        return (bass, rms);
    }

    private static string ReadDeviceId(IntPtr pDev)
    {
        IntPtr pStr = IntPtr.Zero;
        try
        {
            var fnGetId = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)Vtbl(pDev, 5);
            if (fnGetId(pDev, out pStr) == 0 && pStr != IntPtr.Zero)
                return Marshal.PtrToStringUni(pStr) ?? "";
        }
        catch { }
        finally { if (pStr != IntPtr.Zero) Marshal.FreeCoTaskMem(pStr); }
        return "";
    }

    private static IntPtr Vtbl(IntPtr obj, int slot) => ((IntPtr*)(*(IntPtr*)obj))[slot];

    private static void SafeRelease(IntPtr p)
    {
        if (p == IntPtr.Zero) return;
        try { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(p, 2))(p); } catch { }
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    private static readonly Guid CLSID_MMDeviceEnumerator        = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator         = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioClient                = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IID_IAudioCaptureClient         = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00AA00389B71");

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);
}
