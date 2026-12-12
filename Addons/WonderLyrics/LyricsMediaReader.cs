using System.Drawing;
using System.Runtime.InteropServices;

namespace WonderLyricsAddon;

public sealed class LyricsMediaSnapshot
{
    public bool HasSession { get; init; }
    public string SourceApp { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public bool IsPlaying { get; init; }
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }
    public DateTime LastUpdatedUtc { get; init; } = DateTime.UtcNow;
    public long CapturedStopwatchTs { get; init; } = System.Diagnostics.Stopwatch.GetTimestamp();
    public byte[]? ThumbnailBytes { get; init; }
    public string TrackKey => $"{SourceApp}|{Title}|{Artist}|{Album}";

    public TimeSpan LivePosition(int offsetMs)
    {
        double sec = Position.TotalSeconds;
        if (IsPlaying)
        {
            double baseOffset = (DateTime.UtcNow - LastUpdatedUtc).TotalSeconds;
            double hiResDelta = (System.Diagnostics.Stopwatch.GetTimestamp() - CapturedStopwatchTs) / (double)System.Diagnostics.Stopwatch.Frequency;
            // Anchor to SMTC LastUpdatedUtc at capture time, then advance smoothly via high-res Stopwatch
            double elapsedAtCapture = baseOffset - hiResDelta;
            double totalElapsed = (elapsedAtCapture is > -1 and < 3600 ? elapsedAtCapture : 0) + Math.Max(0, hiResDelta);
            if (totalElapsed is > 0 and < 3600)
                sec += totalElapsed;
        }
        sec += offsetMs / 1000.0;
        if (Duration.TotalSeconds > 1)
            sec = Math.Clamp(sec, 0, Duration.TotalSeconds);
        else
            sec = Math.Max(0, sec);
        return TimeSpan.FromSeconds(sec);
    }
}

/// <summary>
/// Zero-dependency native Windows SMTC reader via direct WinRT vtable calls (combase.dll).
/// Reads track metadata, exact timeline position + LastUpdatedUtc for 60 FPS lyric interpolation,
/// and album art for dynamic color extraction.
/// </summary>
internal sealed unsafe class LyricsMediaReader : IDisposable
{
    private static readonly Guid IID_SessionManagerStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private static readonly Guid IID_IBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    private static readonly Guid IID_IBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IID_IRandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IID_IInputStream = new("905a0fe2-bc53-11df-8c49-001e4fc686da");

    private const string RuntimeClass_SessionManager = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
    private const string RuntimeClass_Buffer = "Windows.Storage.Streams.Buffer";

    private Thread? _thread;
    private readonly ManualResetEventSlim _stopEvent = new(false);
    private volatile bool _running;
    private volatile string _sourceMode = "All Players"; // All Players | Spotify Priority | Spotify Only
    private string _cachedThumbTrackKey = "";
    private byte[]? _cachedThumbBytes;

    public event Action<LyricsMediaSnapshot>? SnapshotUpdated;

    public void SetSourceMode(string mode) => _sourceMode = mode;

    public void Start()
    {
        if (_running) return;
        _running = true;
        _stopEvent.Reset();
        _thread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "WonderLyrics-SMTC"
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        try { _stopEvent.Set(); } catch { }
        try { _thread?.Join(400); } catch { }
        _thread = null;
    }

    private void WorkerLoop()
    {
        int roHr = RoInitialize(1);
        bool roInited = roHr == 0 || roHr == 1;
        IntPtr manager = IntPtr.Zero;
        try
        {
            while (_running)
            {
                if (manager == IntPtr.Zero)
                {
                    manager = RequestSessionManager();
                    if (manager == IntPtr.Zero)
                    {
                        Thread.Sleep(1200);
                        continue;
                    }
                }

                var snap = PollSnapshot(manager);
                SnapshotUpdated?.Invoke(snap);

                // Poll frequently while playing for snappy track/seek updates; back off when paused or idle
                int waitMs = snap.IsPlaying ? 500 : (snap.HasSession ? 1800 : 2500);
                _stopEvent.Wait(waitMs);
            }
        }
        catch { }
        finally
        {
            SafeRelease(ref manager);
            if (roInited) RoUninitialize();
        }
    }

    private IntPtr RequestSessionManager()
    {
        IntPtr factory = GetActivationFactory(RuntimeClass_SessionManager, IID_SessionManagerStatics);
        if (factory == IntPtr.Zero) return IntPtr.Zero;
        IntPtr asyncOp = IntPtr.Zero;
        try
        {
            var requestAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(factory)[6];
            if (requestAsync(factory, &asyncOp) != 0 || asyncOp == IntPtr.Zero)
                return IntPtr.Zero;
            return WaitAndGetPtrResult(asyncOp, getResultsSlot: 8);
        }
        finally
        {
            SafeRelease(ref asyncOp);
            SafeRelease(ref factory);
        }
    }

    private IntPtr SelectSession(IntPtr manager)
    {
        string mode = _sourceMode;
        IntPtr vector = IntPtr.Zero;
        try
        {
            var getSessions = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(manager)[7];
            if (getSessions(manager, &vector) == 0 && vector != IntPtr.Zero)
            {
                var getSize = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(vector)[7];
                var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(vector)[6];

                uint count = 0;
                if (getSize(vector, &count) == 0 && count > 0)
                {
                    IntPtr spotifyPlaying = IntPtr.Zero, spotifyAny = IntPtr.Zero;
                    IntPtr otherPlaying = IntPtr.Zero, otherAny = IntPtr.Zero;

                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr s = IntPtr.Zero;
                        if (getAt(vector, i, &s) != 0 || s == IntPtr.Zero) continue;

                        string appId = ReadHStringProp(s, 6);
                        bool isSpotify = appId.Contains("spotify", StringComparison.OrdinalIgnoreCase);
                        bool isPlaying = GetPlaybackStatus(s) == 4;

                        if (isSpotify)
                        {
                            if (isPlaying && spotifyPlaying == IntPtr.Zero) { spotifyPlaying = s; continue; }
                            if (spotifyAny == IntPtr.Zero) { spotifyAny = s; continue; }
                        }
                        else if (mode != "Spotify Only")
                        {
                            if (isPlaying && otherPlaying == IntPtr.Zero) { otherPlaying = s; continue; }
                            if (otherAny == IntPtr.Zero) { otherAny = s; continue; }
                        }
                        SafeRelease(ref s);
                    }

                    IntPtr chosen = mode switch
                    {
                        "Spotify Only"     => TakeFirst(ref spotifyPlaying, ref spotifyAny),
                        "Spotify Priority" => TakeFirst(ref spotifyPlaying, ref spotifyAny, ref otherPlaying, ref otherAny),
                        _                  => TakeFirst(ref spotifyPlaying, ref otherPlaying, ref spotifyAny, ref otherAny)
                    };

                    SafeRelease(ref spotifyPlaying);
                    SafeRelease(ref spotifyAny);
                    SafeRelease(ref otherPlaying);
                    SafeRelease(ref otherAny);
                    if (chosen != IntPtr.Zero) return chosen;
                }
            }

            if (mode == "All Players")
            {
                IntPtr cur = IntPtr.Zero;
                var getCurrent = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(manager)[6];
                if (getCurrent(manager, &cur) == 0 && cur != IntPtr.Zero)
                    return cur;
            }
            return IntPtr.Zero;
        }
        finally
        {
            SafeRelease(ref vector);
        }
    }

    private static IntPtr TakeFirst(ref IntPtr a, ref IntPtr b)
    {
        if (a != IntPtr.Zero) { IntPtr r = a; a = IntPtr.Zero; return r; }
        if (b != IntPtr.Zero) { IntPtr r = b; b = IntPtr.Zero; return r; }
        return IntPtr.Zero;
    }

    private static IntPtr TakeFirst(ref IntPtr a, ref IntPtr b, ref IntPtr c, ref IntPtr d)
    {
        if (a != IntPtr.Zero) { IntPtr r = a; a = IntPtr.Zero; return r; }
        if (b != IntPtr.Zero) { IntPtr r = b; b = IntPtr.Zero; return r; }
        if (c != IntPtr.Zero) { IntPtr r = c; c = IntPtr.Zero; return r; }
        if (d != IntPtr.Zero) { IntPtr r = d; d = IntPtr.Zero; return r; }
        return IntPtr.Zero;
    }

    private LyricsMediaSnapshot PollSnapshot(IntPtr manager)
    {
        IntPtr session = SelectSession(manager);
        if (session == IntPtr.Zero)
            return new LyricsMediaSnapshot { HasSession = false };

        IntPtr mediaPropsOp = IntPtr.Zero, mediaProps = IntPtr.Zero, timeline = IntPtr.Zero, thumbRef = IntPtr.Zero;
        try
        {
            string appId = ReadHStringProp(session, 6);
            bool isPlaying = GetPlaybackStatus(session) == 4;

            string title = "", artist = "", album = "";
            var getMediaAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[7];
            if (getMediaAsync(session, &mediaPropsOp) == 0 && mediaPropsOp != IntPtr.Zero)
            {
                mediaProps = WaitAndGetPtrResult(mediaPropsOp, getResultsSlot: 8);
                if (mediaProps != IntPtr.Zero)
                {
                    title = ReadHStringProp(mediaProps, 6);
                    artist = ReadHStringProp(mediaProps, 9);
                    if (string.IsNullOrWhiteSpace(artist)) artist = ReadHStringProp(mediaProps, 8);
                    album = ReadHStringProp(mediaProps, 10);
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(mediaProps)[15])(mediaProps, &thumbRef);
                }
            }

            TimeSpan pos = TimeSpan.Zero, dur = TimeSpan.Zero;
            DateTime updatedUtc = DateTime.UtcNow;
            var getTimeline = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[8];
            if (getTimeline(session, &timeline) == 0 && timeline != IntPtr.Zero)
            {
                long startTicks = 0, endTicks = 0, posTicks = 0, updFileTime = 0;
                ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Vtbl(timeline)[6])(timeline, &startTicks);
                ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Vtbl(timeline)[7])(timeline, &endTicks);
                ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Vtbl(timeline)[10])(timeline, &posTicks);
                ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Vtbl(timeline)[11])(timeline, &updFileTime);

                if (endTicks > startTicks) dur = TimeSpan.FromTicks(endTicks - startTicks);
                if (posTicks >= startTicks) pos = TimeSpan.FromTicks(posTicks - startTicks);
                if (updFileTime > 0)
                {
                    try { updatedUtc = DateTime.FromFileTimeUtc(updFileTime); } catch { }
                }
            }

            string trackKey = $"{appId}|{title}|{artist}|{album}";
            byte[]? thumbBytes = _cachedThumbBytes;
            if (!trackKey.Equals(_cachedThumbTrackKey, StringComparison.Ordinal))
            {
                thumbBytes = thumbRef != IntPtr.Zero ? ReadThumbnailBytes(thumbRef) : null;
                if (thumbBytes != null && thumbBytes.Length <= 64) thumbBytes = null;
                _cachedThumbTrackKey = trackKey;
                _cachedThumbBytes = thumbBytes;
            }

            return new LyricsMediaSnapshot
            {
                HasSession = !string.IsNullOrWhiteSpace(title) || isPlaying,
                SourceApp = FormatAppName(appId),
                Title = title,
                Artist = artist,
                Album = album,
                IsPlaying = isPlaying,
                Position = pos,
                Duration = dur,
                LastUpdatedUtc = updatedUtc,
                ThumbnailBytes = thumbBytes
            };
        }
        finally
        {
            SafeRelease(ref thumbRef);
            SafeRelease(ref timeline);
            SafeRelease(ref mediaProps);
            SafeRelease(ref mediaPropsOp);
            SafeRelease(ref session);
        }
    }

    private static int GetPlaybackStatus(IntPtr session)
    {
        IntPtr info = IntPtr.Zero;
        try
        {
            var getInfo = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[9];
            if (getInfo(session, &info) != 0 || info == IntPtr.Zero) return 0;
            int status = 0;
            ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(info)[7])(info, &status);
            return status;
        }
        finally { SafeRelease(ref info); }
    }

    private static byte[]? ReadThumbnailBytes(IntPtr thumbRef)
    {
        IntPtr openOp = IntPtr.Zero, streamWithType = IntPtr.Zero, ras = IntPtr.Zero;
        IntPtr inputStream = IntPtr.Zero, bufFactory = IntPtr.Zero, buffer = IntPtr.Zero;
        IntPtr readOp = IntPtr.Zero, resultBuf = IntPtr.Zero, byteAccess = IntPtr.Zero;
        try
        {
            var openRead = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(thumbRef)[6];
            if (openRead(thumbRef, &openOp) != 0 || openOp == IntPtr.Zero) return null;
            streamWithType = WaitAndGetPtrResult(openOp, getResultsSlot: 8);
            if (streamWithType == IntPtr.Zero) return null;

            if (Marshal.QueryInterface(streamWithType, in IID_IRandomAccessStream, out ras) != 0 || ras == IntPtr.Zero) return null;
            ulong streamSize = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, ulong*, int>)Vtbl(ras)[6])(ras, &streamSize) != 0 || streamSize == 0 || streamSize > 8 * 1024 * 1024) return null;

            uint cap = (uint)streamSize;
            if (Marshal.QueryInterface(streamWithType, in IID_IInputStream, out inputStream) != 0 || inputStream == IntPtr.Zero) return null;
            bufFactory = GetActivationFactory(RuntimeClass_Buffer, IID_IBufferFactory);
            if (bufFactory == IntPtr.Zero) return null;

            var createBuf = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(bufFactory)[6];
            if (createBuf(bufFactory, cap, &buffer) != 0 || buffer == IntPtr.Zero) return null;

            var readAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, IntPtr*, int>)Vtbl(inputStream)[6];
            if (readAsync(inputStream, buffer, cap, 0, &readOp) != 0 || readOp == IntPtr.Zero) return null;

            resultBuf = WaitAndGetPtrResult(readOp, getResultsSlot: 10);
            if (resultBuf == IntPtr.Zero) return null;

            uint len = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(resultBuf)[7])(resultBuf, &len) != 0 || len == 0) return null;
            if (Marshal.QueryInterface(resultBuf, in IID_IBufferByteAccess, out byteAccess) != 0 || byteAccess == IntPtr.Zero) return null;

            byte* pData = null;
            if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, int>)Vtbl(byteAccess)[3])(byteAccess, &pData) != 0 || pData == null) return null;

            byte[] bytes = new byte[len];
            Marshal.Copy((IntPtr)pData, bytes, 0, (int)len);
            return bytes;
        }
        catch { return null; }
        finally
        {
            SafeRelease(ref byteAccess); SafeRelease(ref resultBuf); SafeRelease(ref readOp);
            SafeRelease(ref buffer); SafeRelease(ref bufFactory); SafeRelease(ref inputStream);
            SafeRelease(ref ras); SafeRelease(ref streamWithType); SafeRelease(ref openOp);
        }
    }

    private static IntPtr WaitAndGetPtrResult(IntPtr asyncOp, int getResultsSlot, int timeoutMs = 2000)
    {
        if (!WaitAsyncCompletion(asyncOp, timeoutMs)) return IntPtr.Zero;
        IntPtr result = IntPtr.Zero;
        var getResults = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(asyncOp)[getResultsSlot];
        return getResults(asyncOp, &result) == 0 ? result : IntPtr.Zero;
    }

    private static bool WaitAsyncCompletion(IntPtr asyncOp, int timeoutMs = 2000)
    {
        IntPtr info = IntPtr.Zero;
        try
        {
            if (Marshal.QueryInterface(asyncOp, in IID_IAsyncInfo, out info) != 0 || info == IntPtr.Zero) return false;
            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(info)[7];
            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                int status = 0;
                if (getStatus(info, &status) != 0) return false;
                if (status == 1) return true;
                if (status != 0) return false;
                Thread.Sleep(5);
            }
            return false;
        }
        finally { SafeRelease(ref info); }
    }

    private static string ReadHStringProp(IntPtr obj, int slot)
    {
        IntPtr hstr = IntPtr.Zero;
        try
        {
            var getter = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(obj)[slot];
            if (getter(obj, &hstr) != 0 || hstr == IntPtr.Zero) return "";
            IntPtr raw = WindowsGetStringRawBuffer(hstr, out uint len);
            return raw != IntPtr.Zero && len > 0 ? Marshal.PtrToStringUni(raw, (int)len) : "";
        }
        finally { if (hstr != IntPtr.Zero) WindowsDeleteString(hstr); }
    }

    private static IntPtr GetActivationFactory(string className, Guid iid)
    {
        IntPtr hstr = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(className, (uint)className.Length, out hstr) != 0) return IntPtr.Zero;
            return RoGetActivationFactory(hstr, in iid, out IntPtr factory) == 0 ? factory : IntPtr.Zero;
        }
        finally { if (hstr != IntPtr.Zero) WindowsDeleteString(hstr); }
    }

    private static nint* Vtbl(IntPtr obj) => *(nint**)obj;

    private static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr != IntPtr.Zero) { Marshal.Release(ptr); ptr = IntPtr.Zero; }
    }

    private static string FormatAppName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Media";
        string low = raw.ToLowerInvariant();
        if (low.Contains("spotify")) return "Spotify";
        if (low.Contains("applemusic") || low.Contains("itunes")) return "Apple Music";
        if (low.Contains("cinhimbnkkaeohfgghhklpknlkffjgod") || low.Contains("ytmusic") || low.Contains("youtubemusic")) return "YouTube Music";
        if (low.Contains("chrome")) return "Chrome";
        if (low.Contains("msedge")) return "Edge";
        if (low.Contains("firefox")) return "Firefox";
        if (low.Contains("tidal")) return "TIDAL";
        if (low.Contains("vlc")) return "VLC";
        int bang = raw.IndexOf('!');
        if (bang > 0) raw = raw[..bang];
        if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) raw = raw[..^4];
        return raw;
    }

    public static Color ExtractVibrantAccent(byte[] thumbBytes, Color fallback)
    {
        try
        {
            using var ms = new MemoryStream(thumbBytes);
            using var raw = new Bitmap(ms);
            using var small = new Bitmap(raw, 24, 24);
            double bestScore = -1;
            Color best = fallback;

            for (int y = 0; y < 24; y++)
            {
                for (int x = 0; x < 24; x++)
                {
                    Color c = small.GetPixel(x, y);
                    float max = MathF.Max(c.R, MathF.Max(c.G, c.B)) / 255f;
                    float min = MathF.Min(c.R, MathF.Min(c.G, c.B)) / 255f;
                    float sat = max > 0.01f ? (max - min) / max : 0f;
                    float lum = (max + min) * 0.5f;
                    if (sat < 0.25f || lum < 0.24f || lum > 0.88f) continue;
                    double score = sat * 2.2 + (1.0 - Math.Abs(lum - 0.58)) * 1.4;
                    if (score > bestScore) { bestScore = score; best = c; }
                }
            }
            return best;
        }
        catch { return fallback; }
    }

    public void Dispose()
    {
        Stop();
        _stopEvent.Dispose();
    }

    [DllImport("combase.dll")] private static extern int RoInitialize(int initType);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}
