using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WonderSpotifyAddon;

public sealed class MediaSnapshot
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
    public byte[]? ThumbnailBytes { get; init; }
    public ulong ThumbnailHash { get; init; }
    public string TrackKey => $"{SourceApp}|{Title}|{Artist}|{Album}";
}

/// <summary>
/// Zero-dependency native Windows SMTC (GlobalSystemMediaTransportControls) reader using direct WinRT
/// vtable calls via combase.dll. Zero NuGet packages, zero 25 MB WinRT projection DLLs, ~1 MB RAM.
/// </summary>
internal sealed unsafe class SpotifyMediaReader : IDisposable
{
    // Exact IIDs verified from Windows SDK 10.0.26100.0 headers
    private static readonly Guid IID_SessionManagerStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private static readonly Guid IID_IBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    private static readonly Guid IID_IBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IID_IRandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IID_IInputStream = new("905a0fe2-bc53-11df-8c49-001e4fc686da");

    private const string RuntimeClass_SessionManager = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
    private const string RuntimeClass_Buffer = "Windows.Storage.Streams.Buffer";

    private readonly object _cmdLock = new();
    private readonly Queue<(string Cmd, long Arg)> _pendingCommands = new();
    private Thread? _thread;
    private volatile bool _running;
    private volatile string _sourceMode = "All Players"; // All Players | Spotify Priority | Spotify Only
    private string _cachedThumbTrackKey = "";
    private byte[]? _cachedThumbBytes;
    private ulong _cachedThumbHash;
    private long _trackChangedTick;
    private long _lastThumbPollTick;
    private readonly AutoResetEvent _wakeEvent = new(false);

    public event Action<MediaSnapshot>? SnapshotUpdated;

    public void SetSourceMode(string mode) => _sourceMode = mode;

    public void SendCommand(string cmd, long arg = 0)
    {
        lock (_cmdLock)
        {
            if (_pendingCommands.Count < 8)
                _pendingCommands.Enqueue((cmd, arg));
        }
        try { _wakeEvent.Set(); } catch { }
    }

    public void SeekTo(TimeSpan position) => SendCommand("seek", Math.Max(0L, position.Ticks));

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "WonderSpotify-SMTC"
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        try { _wakeEvent.Set(); } catch { }
        try { _thread?.Join(600); } catch { }
        _thread = null;
    }

    private void WorkerLoop()
    {
        int roHr = RoInitialize(1); // RO_INIT_MULTITHREADED
        bool roInited = roHr == 0 || roHr == 1; // S_OK or S_FALSE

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

                // Process any queued Play/Pause/Next/Prev/Seek commands immediately
                while (true)
                {
                    (string Cmd, long Arg)? item = null;
                    lock (_cmdLock)
                    {
                        if (_pendingCommands.Count > 0) item = _pendingCommands.Dequeue();
                    }
                    if (item == null) break;
                    ExecuteCommand(manager, item.Value.Cmd, item.Value.Arg);
                }

                var snap = PollSnapshot(manager);
                SnapshotUpdated?.Invoke(snap);

                int waitMs = snap.IsPlaying ? 800 : (snap.HasSession ? 2000 : 2500);
                if (_running) _wakeEvent.WaitOne(waitMs);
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
            // IGlobalSystemMediaTransportControlsSessionManagerStatics::RequestAsync (slot 6)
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
            // IGlobalSystemMediaTransportControlsSessionManager::GetSessions (slot 7)
            var getSessions = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(manager)[7];
            if (getSessions(manager, &vector) == 0 && vector != IntPtr.Zero)
            {
                // IVectorView::get_Size (slot 7), GetAt (slot 6)
                var getSize = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(vector)[7];
                var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(vector)[6];

                uint count = 0;
                if (getSize(vector, &count) == 0 && count > 0)
                {
                    IntPtr spotifyPlaying = IntPtr.Zero;
                    IntPtr spotifyAny = IntPtr.Zero;
                    IntPtr otherPlaying = IntPtr.Zero;
                    IntPtr otherAny = IntPtr.Zero;

                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr s = IntPtr.Zero;
                        if (getAt(vector, i, &s) != 0 || s == IntPtr.Zero) continue;

                        string appId = GetSourceAppId(s);
                        bool isSpotify = appId.Contains("spotify", StringComparison.OrdinalIgnoreCase);
                        bool isPlaying = GetPlaybackStatus(s) == 4; // GlobalSystemMediaTransportControlsSessionPlaybackStatus_Playing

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

                    IntPtr chosen = IntPtr.Zero;
                    if (mode == "Spotify Only")
                        chosen = TakeFirst(ref spotifyPlaying, ref spotifyAny);
                    else if (mode == "Spotify Priority")
                        chosen = TakeFirst(ref spotifyPlaying, ref spotifyAny, ref otherPlaying, ref otherAny);
                    else // Any Media Player (prefer currently playing, fallback to current session)
                        chosen = TakeFirst(ref spotifyPlaying, ref otherPlaying, ref spotifyAny, ref otherAny);

                    SafeRelease(ref spotifyPlaying);
                    SafeRelease(ref spotifyAny);
                    SafeRelease(ref otherPlaying);
                    SafeRelease(ref otherAny);
                    if (chosen != IntPtr.Zero) return chosen;
                }
            }

            if (mode == "All Players")
            {
                // Fallback to GetCurrentSession (slot 6)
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

    private void ExecuteCommand(IntPtr manager, string cmd, long arg)
    {
        IntPtr session = SelectSession(manager);
        if (session == IntPtr.Zero) return;
        IntPtr asyncOp = IntPtr.Zero;
        try
        {
            if (cmd == "seek")
            {
                // IGlobalSystemMediaTransportControlsSession::TryChangePlaybackPositionAsync (slot 24)
                var seekFn = (delegate* unmanaged[Stdcall]<IntPtr, long, IntPtr*, int>)Vtbl(session)[24];
                if (seekFn(session, arg, &asyncOp) == 0 && asyncOp != IntPtr.Zero)
                    WaitAsyncCompletion(asyncOp, timeoutMs: 800);
                return;
            }

            // Verified IGlobalSystemMediaTransportControlsSession vtable slots:
            // 16 = TrySkipNextAsync, 17 = TrySkipPreviousAsync, 20 = TryTogglePlayPauseAsync
            int slot = cmd switch
            {
                "next" => 16,
                "prev" => 17,
                _      => 20
            };
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[slot];
            if (fn(session, &asyncOp) == 0 && asyncOp != IntPtr.Zero)
                WaitAsyncCompletion(asyncOp, timeoutMs: 800);
        }
        finally
        {
            SafeRelease(ref asyncOp);
            SafeRelease(ref session);
        }
    }

    private MediaSnapshot PollSnapshot(IntPtr manager)
    {
        IntPtr session = SelectSession(manager);
        if (session == IntPtr.Zero)
            return new MediaSnapshot { HasSession = false };

        IntPtr mediaPropsOp = IntPtr.Zero;
        IntPtr mediaProps = IntPtr.Zero;
        IntPtr timeline = IntPtr.Zero;
        IntPtr thumbRef = IntPtr.Zero;

        try
        {
            string appId = GetSourceAppId(session);
            bool isPlaying = GetPlaybackStatus(session) == 4;

            // TryGetMediaPropertiesAsync (slot 7)
            string title = "", artist = "", album = "";
            var getMediaAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[7];
            if (getMediaAsync(session, &mediaPropsOp) == 0 && mediaPropsOp != IntPtr.Zero)
            {
                mediaProps = WaitAndGetPtrResult(mediaPropsOp, getResultsSlot: 8);
                if (mediaProps != IntPtr.Zero)
                {
                    // IGlobalSystemMediaTransportControlsSessionMediaProperties:
                    // 6=Title, 7=Subtitle, 8=AlbumArtist, 9=Artist, 10=AlbumTitle, 15=Thumbnail
                    title = ReadHStringProp(mediaProps, 6);
                    artist = ReadHStringProp(mediaProps, 9);
                    if (string.IsNullOrWhiteSpace(artist)) artist = ReadHStringProp(mediaProps, 8);
                    album = ReadHStringProp(mediaProps, 10);

                    var getThumb = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(mediaProps)[15];
                    getThumb(mediaProps, &thumbRef);
                }
            }

            // GetTimelineProperties (slot 8)
            TimeSpan pos = TimeSpan.Zero, dur = TimeSpan.Zero;
            DateTime updatedUtc = DateTime.UtcNow;
            var getTimeline = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[8];
            if (getTimeline(session, &timeline) == 0 && timeline != IntPtr.Zero)
            {
                // IGlobalSystemMediaTransportControlsSessionTimelineProperties:
                // 6=StartTime, 7=EndTime, 10=Position, 11=LastUpdatedTime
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

            // Cache thumbnail bytes per track key, AND keep re-checking for 8s after a track change
            // (browsers like Brave/Chrome often expose the browser icon or previous song's cover first,
            // then swap in the real album art 0.5–4 seconds later without changing the track title).
            string trackKey = $"{appId}|{title}|{artist}|{album}";
            long nowTick = Environment.TickCount64;
            bool trackChanged = !trackKey.Equals(_cachedThumbTrackKey, StringComparison.Ordinal);
            if (trackChanged)
            {
                _cachedThumbTrackKey = trackKey;
                _trackChangedTick = nowTick;
                _lastThumbPollTick = 0;
            }

            byte[]? thumbBytes = _cachedThumbBytes;
            ulong thumbHash = _cachedThumbHash;
            bool inSettleWindow = (nowTick - _trackChangedTick) < 8000 && (nowTick - _lastThumbPollTick) >= 450;
            bool shouldReadThumb = trackChanged || thumbBytes == null || inSettleWindow;
            if (shouldReadThumb)
            {
                _lastThumbPollTick = nowTick;
                if (thumbRef != IntPtr.Zero)
                {
                    var fresh = ReadThumbnailBytes(thumbRef);
                    if (fresh != null && fresh.Length > 64)
                    {
                        ulong hash = ComputeFastHash(fresh);
                        if (hash != _cachedThumbHash || _cachedThumbBytes == null)
                        {
                            thumbBytes = fresh;
                            thumbHash = hash;
                            _cachedThumbBytes = fresh;
                            _cachedThumbHash = hash;
                        }
                    }
                    else if (trackChanged)
                    {
                        _cachedThumbBytes = null;
                        _cachedThumbHash = 0;
                        thumbBytes = null;
                        thumbHash = 0;
                    }
                }
                else if (trackChanged)
                {
                    _cachedThumbBytes = null;
                    _cachedThumbHash = 0;
                    thumbBytes = null;
                    thumbHash = 0;
                }
            }

            return new MediaSnapshot
            {
                HasSession = !string.IsNullOrWhiteSpace(title) || isPlaying,
                SourceApp = FormatAppName(appId),
                Title = string.IsNullOrWhiteSpace(title) ? "Nothing Playing" : title,
                Artist = artist,
                Album = album,
                IsPlaying = isPlaying,
                Position = pos,
                Duration = dur,
                LastUpdatedUtc = updatedUtc,
                ThumbnailBytes = thumbBytes,
                ThumbnailHash = thumbHash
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

    private static string GetSourceAppId(IntPtr session) => ReadHStringProp(session, 6);

    private static int GetPlaybackStatus(IntPtr session)
    {
        IntPtr info = IntPtr.Zero;
        try
        {
            // GetPlaybackInfo (slot 9) -> get_PlaybackStatus (slot 7)
            var getInfo = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[9];
            if (getInfo(session, &info) != 0 || info == IntPtr.Zero) return 0;
            int status = 0;
            ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(info)[7])(info, &status);
            return status;
        }
        finally
        {
            SafeRelease(ref info);
        }
    }

    private static ulong ComputeFastHash(byte[] data)
    {
        ulong h = 14695981039346656037UL;
        int step = Math.Max(1, data.Length / 256);
        for (int i = 0; i < data.Length; i += step)
        {
            h ^= data[i];
            h *= 1099511628211UL;
        }
        h ^= (ulong)data.Length;
        return h;
    }

    private static byte[]? ReadThumbnailBytes(IntPtr thumbRef)
    {
        IntPtr openOp = IntPtr.Zero;
        IntPtr streamWithType = IntPtr.Zero;
        IntPtr ras = IntPtr.Zero;
        IntPtr inputStream = IntPtr.Zero;
        IntPtr bufFactory = IntPtr.Zero;
        IntPtr buffer = IntPtr.Zero;
        IntPtr readOp = IntPtr.Zero;
        IntPtr resultBuf = IntPtr.Zero;
        IntPtr byteAccess = IntPtr.Zero;

        try
        {
            // IRandomAccessStreamReference::OpenReadAsync (slot 6)
            var openRead = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(thumbRef)[6];
            if (openRead(thumbRef, &openOp) != 0 || openOp == IntPtr.Zero) return null;

            streamWithType = WaitAndGetPtrResult(openOp, getResultsSlot: 8);
            if (streamWithType == IntPtr.Zero) return null;

            if (Marshal.QueryInterface(streamWithType, in IID_IRandomAccessStream, out ras) != 0 || ras == IntPtr.Zero)
                return null;

            // IRandomAccessStream::get_Size (slot 6)
            ulong streamSize = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, ulong*, int>)Vtbl(ras)[6])(ras, &streamSize) != 0 || streamSize == 0 || streamSize > 8 * 1024 * 1024)
                return null;

            uint cap = (uint)streamSize;
            if (Marshal.QueryInterface(streamWithType, in IID_IInputStream, out inputStream) != 0 || inputStream == IntPtr.Zero)
                return null;

            bufFactory = GetActivationFactory(RuntimeClass_Buffer, IID_IBufferFactory);
            if (bufFactory == IntPtr.Zero) return null;

            // IBufferFactory::Create (slot 6)
            var createBuf = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(bufFactory)[6];
            if (createBuf(bufFactory, cap, &buffer) != 0 || buffer == IntPtr.Zero) return null;

            // IInputStream::ReadAsync(IBuffer*, uint count, InputStreamOptions=0, out IAsyncOperationWithProgress*) (slot 6)
            var readAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, IntPtr*, int>)Vtbl(inputStream)[6];
            if (readAsync(inputStream, buffer, cap, 0, &readOp) != 0 || readOp == IntPtr.Zero) return null;

            resultBuf = WaitAndGetPtrResult(readOp, getResultsSlot: 10);
            if (resultBuf == IntPtr.Zero) return null;

            // IBuffer::get_Length (slot 7)
            uint len = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(resultBuf)[7])(resultBuf, &len) != 0 || len == 0)
                return null;

            if (Marshal.QueryInterface(resultBuf, in IID_IBufferByteAccess, out byteAccess) != 0 || byteAccess == IntPtr.Zero)
                return null;

            // IBufferByteAccess::Buffer (slot 3 — inherits IUnknown directly!)
            byte* pData = null;
            if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, int>)Vtbl(byteAccess)[3])(byteAccess, &pData) != 0 || pData == null)
                return null;

            byte[] bytes = new byte[len];
            Marshal.Copy((IntPtr)pData, bytes, 0, (int)len);
            return bytes;
        }
        catch { return null; }
        finally
        {
            SafeRelease(ref byteAccess);
            SafeRelease(ref resultBuf);
            SafeRelease(ref readOp);
            SafeRelease(ref buffer);
            SafeRelease(ref bufFactory);
            SafeRelease(ref inputStream);
            SafeRelease(ref ras);
            SafeRelease(ref streamWithType);
            SafeRelease(ref openOp);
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
            if (Marshal.QueryInterface(asyncOp, in IID_IAsyncInfo, out info) != 0 || info == IntPtr.Zero)
                return false;

            // IAsyncInfo::get_Status (slot 7): 0=Started, 1=Completed, 2=Canceled, 3=Error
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
        finally
        {
            SafeRelease(ref info);
        }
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
        finally
        {
            if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
        }
    }

    private static IntPtr GetActivationFactory(string className, Guid iid)
    {
        IntPtr hstr = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(className, (uint)className.Length, out hstr) != 0)
                return IntPtr.Zero;
            return RoGetActivationFactory(hstr, in iid, out IntPtr factory) == 0 ? factory : IntPtr.Zero;
        }
        finally
        {
            if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
        }
    }

    private static nint* Vtbl(IntPtr obj) => *(nint**)obj;

    private static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            Marshal.Release(ptr);
            ptr = IntPtr.Zero;
        }
    }

    private static string FormatAppName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Media";
        string low = raw.ToLowerInvariant();
        if (low.Contains("spotify")) return "Spotify";
        if (low.Contains("applemusic") || low.Contains("itunes")) return "Apple Music";
        if (low.Contains("cinhimbnkkaeohfgghhklpknlkffjgod") || low.Contains("ytmusic") || low.Contains("youtubemusic")) return "YouTube Music";
        if (low.Contains("agimnkijcamfeangaknmldooml")) return "YouTube";
        if (low.Contains("chrome._crx_")) return "Web App";
        if (low.Contains("chrome")) return "Chrome";
        if (low.Contains("msedge")) return "Edge";
        if (low.Contains("firefox")) return "Firefox";
        if (low.Contains("brave")) return "Brave";
        if (low.Contains("opera")) return "Opera";
        if (low.Contains("tidal")) return "TIDAL";
        if (low.Contains("vlc")) return "VLC";
        if (low.Contains("foobar")) return "foobar2000";
        if (low.Contains("musicbee")) return "MusicBee";
        if (low.Contains("zune") || low.Contains("mediaplayer")) return "Media Player";
        int bang = raw.IndexOf('!');
        if (bang > 0) raw = raw[..bang];
        if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) raw = raw[..^4];
        return raw;
    }

    /// <summary>
    /// Extracts a vibrant, readable accent color from album cover art (ignoring near-black/gray/white pixels).
    /// </summary>
    public static Color ExtractVibrantAccent(Bitmap bmp, Color fallback)
    {
        try
        {
            using var small = new Bitmap(bmp, 24, 24);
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

                    if (sat < 0.25f || lum < 0.22f || lum > 0.88f) continue;
                    double score = sat * 2.2 + (1.0 - Math.Abs(lum - 0.56)) * 1.4;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = c;
                    }
                }
            }
            return best;
        }
        catch { return fallback; }
    }

    public void Dispose()
    {
        Stop();
        _wakeEvent.Dispose();
    }

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll")]
    private static extern void RoUninitialize();

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}
