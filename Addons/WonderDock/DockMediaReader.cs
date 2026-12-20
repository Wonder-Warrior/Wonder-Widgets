using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WonderDockAddon;

internal sealed class DockMediaState
{
    public bool HasSession { get; init; }
    public bool IsPlaying { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public byte[]? ThumbnailBytes { get; init; }
    public ulong ThumbnailHash { get; init; }
}

/// <summary>
/// Zero-dependency native Windows SMTC reader for the Dock's Seelen UI Media Player module.
/// Runs only while the "player" module is enabled in DockModules (0% CPU/RAM when removed).
/// </summary>
internal sealed unsafe class DockMediaReader : IDisposable
{
    private static readonly Guid IID_SessionManagerStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private static readonly Guid IID_IBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    private static readonly Guid IID_IBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IID_IRandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IID_IInputStream = new("905a0fe2-bc53-11df-8c49-001e4fc686da");

    private const string RuntimeClass_SessionManager = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
    private const string RuntimeClass_Buffer = "Windows.Storage.Streams.Buffer";

    private readonly object _cmdLock = new();
    private readonly Queue<string> _commands = new();
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private volatile bool _running;

    private string _cachedKey = "";
    private byte[]? _cachedThumbBytes;
    private ulong _cachedThumbHash;
    private long _trackChangedTick;
    private long _lastThumbPollTick;

    public event Action<DockMediaState>? StateUpdated;

    public void SetEnabled(bool enabled)
    {
        if (enabled && !_running) Start();
        else if (!enabled && _running) Stop();
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(WorkerLoop) { IsBackground = true, Name = "WonderDock.SMTC" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        try { _wake.Set(); } catch { }
        _thread = null;
    }

    public void SendCommand(string cmd)
    {
        lock (_cmdLock)
        {
            if (_commands.Count < 6) _commands.Enqueue(cmd);
        }
        try { _wake.Set(); } catch { }
    }

    private void WorkerLoop()
    {
        bool roInit = RoInitialize(1) >= 0;
        IntPtr manager = IntPtr.Zero;
        try
        {
            while (_running)
            {
                if (manager == IntPtr.Zero)
                {
                    manager = RequestSessionManager();
                    if (manager == IntPtr.Zero) { _wake.WaitOne(1500); continue; }
                }

                while (true)
                {
                    string? cmd = null;
                    lock (_cmdLock) { if (_commands.Count > 0) cmd = _commands.Dequeue(); }
                    if (cmd == null) break;
                    ExecuteCommand(manager, cmd);
                }

                var snap = PollSnapshot(manager);
                StateUpdated?.Invoke(snap);

                int waitMs = snap.HasSession && snap.IsPlaying ? 650 : 1400;
                _wake.WaitOne(waitMs);
            }
        }
        catch { }
        finally
        {
            SafeRelease(ref manager);
            if (roInit) try { RoUninitialize(); } catch { }
        }
    }

    private static IntPtr RequestSessionManager()
    {
        IntPtr factory = IntPtr.Zero;
        IntPtr op = IntPtr.Zero;
        try
        {
            factory = GetActivationFactory(RuntimeClass_SessionManager, IID_SessionManagerStatics);
            if (factory == IntPtr.Zero) return IntPtr.Zero;
            var req = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(factory)[6];
            if (req(factory, &op) != 0 || op == IntPtr.Zero) return IntPtr.Zero;
            return WaitAndGetPtrResult(op, getResultsSlot: 8);
        }
        catch { return IntPtr.Zero; }
        finally { SafeRelease(ref op); SafeRelease(ref factory); }
    }

    private static IntPtr SelectSession(IntPtr manager)
    {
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
                    IntPtr playing = IntPtr.Zero;
                    IntPtr first = IntPtr.Zero;
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr s = IntPtr.Zero;
                        if (getAt(vector, i, &s) != 0 || s == IntPtr.Zero) continue;
                        if (GetPlaybackStatus(s) == 4 && playing == IntPtr.Zero) { playing = s; continue; }
                        if (first == IntPtr.Zero) { first = s; continue; }
                        SafeRelease(ref s);
                    }
                    if (playing != IntPtr.Zero) { SafeRelease(ref first); return playing; }
                    return first;
                }
            }

            IntPtr cur = IntPtr.Zero;
            var getCurrent = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(manager)[6];
            if (getCurrent(manager, &cur) == 0 && cur != IntPtr.Zero) return cur;
            return IntPtr.Zero;
        }
        finally { SafeRelease(ref vector); }
    }

    private static void ExecuteCommand(IntPtr manager, string cmd)
    {
        IntPtr session = SelectSession(manager);
        if (session == IntPtr.Zero)
        {
            byte vk = cmd switch { "prev" => 0xB1, "next" => 0xB0, _ => 0xB3 };
            DockWindowTracker.SendMediaKey(vk);
            return;
        }
        IntPtr op = IntPtr.Zero;
        try
        {
            int slot = cmd switch { "next" => 16, "prev" => 17, _ => 20 };
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[slot];
            if (fn(session, &op) == 0 && op != IntPtr.Zero)
                WaitAsyncCompletion(op, 600);
        }
        finally { SafeRelease(ref op); SafeRelease(ref session); }
    }

    private DockMediaState PollSnapshot(IntPtr manager)
    {
        IntPtr session = SelectSession(manager);
        if (session == IntPtr.Zero)
            return new DockMediaState { HasSession = false };

        IntPtr mediaPropsOp = IntPtr.Zero;
        IntPtr mediaProps = IntPtr.Zero;
        IntPtr thumbRef = IntPtr.Zero;
        try
        {
            bool isPlaying = GetPlaybackStatus(session) == 4;
            string title = "", artist = "";
            var getMediaAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[7];
            if (getMediaAsync(session, &mediaPropsOp) == 0 && mediaPropsOp != IntPtr.Zero)
            {
                mediaProps = WaitAndGetPtrResult(mediaPropsOp, getResultsSlot: 8);
                if (mediaProps != IntPtr.Zero)
                {
                    title = ReadHStringProp(mediaProps, 6);
                    artist = ReadHStringProp(mediaProps, 9);
                    if (string.IsNullOrWhiteSpace(artist)) artist = ReadHStringProp(mediaProps, 8);
                    var getThumb = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(mediaProps)[15];
                    getThumb(mediaProps, &thumbRef);
                }
            }

            string key = $"{title}|{artist}";
            long now = Environment.TickCount64;
            bool changed = !key.Equals(_cachedKey, StringComparison.Ordinal);
            if (changed)
            {
                _cachedKey = key;
                _trackChangedTick = now;
                _lastThumbPollTick = 0;
            }

            byte[]? thumbBytes = _cachedThumbBytes;
            ulong thumbHash = _cachedThumbHash;
            bool inWindow = (now - _trackChangedTick) < 8000 && (now - _lastThumbPollTick) >= 500;
            if (changed || thumbBytes == null || inWindow)
            {
                _lastThumbPollTick = now;
                if (thumbRef != IntPtr.Zero)
                {
                    var fresh = ReadThumbnailBytes(thumbRef);
                    if (fresh != null && fresh.Length > 64)
                    {
                        ulong h = ComputeFastHash(fresh);
                        if (h != _cachedThumbHash || _cachedThumbBytes == null)
                        {
                            thumbBytes = fresh;
                            thumbHash = h;
                            _cachedThumbBytes = fresh;
                            _cachedThumbHash = h;
                        }
                    }
                    else if (changed) { _cachedThumbBytes = null; _cachedThumbHash = 0; thumbBytes = null; thumbHash = 0; }
                }
                else if (changed) { _cachedThumbBytes = null; _cachedThumbHash = 0; thumbBytes = null; thumbHash = 0; }
            }

            return new DockMediaState
            {
                HasSession = !string.IsNullOrWhiteSpace(title),
                IsPlaying = isPlaying,
                Title = title,
                Artist = artist,
                ThumbnailBytes = thumbBytes,
                ThumbnailHash = thumbHash
            };
        }
        finally
        {
            SafeRelease(ref thumbRef);
            SafeRelease(ref mediaProps);
            SafeRelease(ref mediaPropsOp);
            SafeRelease(ref session);
        }
    }

    public static (Bitmap? Cover, Bitmap? AmbientBackdrop) DecodeArtAndBackdrop(byte[]? bytes)
    {
        if (bytes == null || bytes.Length <= 64) return (null, null);
        try
        {
            using var ms = new MemoryStream(bytes);
            using var raw = new Bitmap(ms);

            // 1. Crisp 96px cover thumbnail
            var cover = new Bitmap(96, 96, PixelFormat.Format32bppPArgb);
            using (var cg = Graphics.FromImage(cover))
            {
                cg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                cg.SmoothingMode = SmoothingMode.AntiAlias;
                float srcR = raw.Width / (float)Math.Max(1, raw.Height);
                float sx, sy, sw, sh;
                if (srcR > 1f) { sh = raw.Height; sw = sh; sx = (raw.Width - sw) * 0.5f; sy = 0; }
                else { sw = raw.Width; sh = sw; sx = 0; sy = (raw.Height - sh) * 0.5f; }
                cg.DrawImage(raw, new RectangleF(0, 0, 96, 96), new RectangleF(sx, sy, sw, sh), GraphicsUnit.Pixel);
            }

            // 2. Ultra-soft ambient blurred backdrop (downsample to 14x8 -> cheap GPU-like smooth blur when stretched!)
            var tiny = new Bitmap(14, 8, PixelFormat.Format32bppPArgb);
            using (var tg = Graphics.FromImage(tiny))
            {
                tg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                tg.DrawImage(raw, 0, 0, 14, 8);
                using var dim = new SolidBrush(Color.FromArgb(115, 16, 18, 16));
                tg.FillRectangle(dim, 0, 0, 14, 8);
            }
            return (cover, tiny);
        }
        catch { return (null, null); }
    }

    private static int GetPlaybackStatus(IntPtr session)
    {
        IntPtr info = IntPtr.Zero;
        try
        {
            var getInfo = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[9];
            if (getInfo(session, &info) != 0 || info == IntPtr.Zero) return 0;
            int status = 0;
            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(info)[7];
            return getStatus(info, &status) == 0 ? status : 0;
        }
        finally { SafeRelease(ref info); }
    }

    private static byte[]? ReadThumbnailBytes(IntPtr thumbRef)
    {
        IntPtr openOp = IntPtr.Zero, streamWithType = IntPtr.Zero, ras = IntPtr.Zero, inputStream = IntPtr.Zero;
        IntPtr bufFactory = IntPtr.Zero, buffer = IntPtr.Zero, readOp = IntPtr.Zero, resultBuf = IntPtr.Zero, byteAccess = IntPtr.Zero;
        try
        {
            var openRead = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(thumbRef)[6];
            if (openRead(thumbRef, &openOp) != 0 || openOp == IntPtr.Zero) return null;
            streamWithType = WaitAndGetPtrResult(openOp, 8);
            if (streamWithType == IntPtr.Zero) return null;
            if (Marshal.QueryInterface(streamWithType, in IID_IRandomAccessStream, out ras) != 0 || ras == IntPtr.Zero) return null;
            ulong sz = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, ulong*, int>)Vtbl(ras)[6])(ras, &sz) != 0 || sz == 0 || sz > 8 * 1024 * 1024) return null;
            if (Marshal.QueryInterface(streamWithType, in IID_IInputStream, out inputStream) != 0 || inputStream == IntPtr.Zero) return null;
            bufFactory = GetActivationFactory(RuntimeClass_Buffer, IID_IBufferFactory);
            if (bufFactory == IntPtr.Zero) return null;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(bufFactory)[6])(bufFactory, (uint)sz, &buffer) != 0 || buffer == IntPtr.Zero) return null;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, IntPtr*, int>)Vtbl(inputStream)[6])(inputStream, buffer, (uint)sz, 0, &readOp) != 0 || readOp == IntPtr.Zero) return null;
            resultBuf = WaitAndGetPtrResult(readOp, 10);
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

    private static ulong ComputeFastHash(byte[] data)
    {
        ulong h = 14695981039346656037UL;
        int step = Math.Max(1, data.Length / 256);
        for (int i = 0; i < data.Length; i += step) { h ^= data[i]; h *= 1099511628211UL; }
        return h ^ (ulong)data.Length;
    }

    private static IntPtr WaitAndGetPtrResult(IntPtr asyncOp, int getResultsSlot, int timeoutMs = 1500)
    {
        if (!WaitAsyncCompletion(asyncOp, timeoutMs)) return IntPtr.Zero;
        IntPtr result = IntPtr.Zero;
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(asyncOp)[getResultsSlot])(asyncOp, &result) == 0 ? result : IntPtr.Zero;
    }

    private static bool WaitAsyncCompletion(IntPtr asyncOp, int timeoutMs = 1500)
    {
        IntPtr asyncInfo = IntPtr.Zero;
        try
        {
            if (Marshal.QueryInterface(asyncOp, in IID_IAsyncInfo, out asyncInfo) != 0 || asyncInfo == IntPtr.Zero) return false;
            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(asyncInfo)[7];
            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                int st = 0;
                if (getStatus(asyncInfo, &st) != 0) return false;
                if (st == 1) return true;
                if (st != 0) return false;
                Thread.Sleep(8);
            }
            return false;
        }
        finally { SafeRelease(ref asyncInfo); }
    }

    private static string ReadHStringProp(IntPtr obj, int slot)
    {
        IntPtr hs = IntPtr.Zero;
        try
        {
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(obj)[slot])(obj, &hs) != 0 || hs == IntPtr.Zero) return "";
            uint len = 0;
            char* p = WindowsGetStringRawBuffer(hs, &len);
            return p != null && len > 0 ? new string(p, 0, (int)len) : "";
        }
        finally { if (hs != IntPtr.Zero) WindowsDeleteString(hs); }
    }

    private static IntPtr GetActivationFactory(string className, Guid iid)
    {
        IntPtr hs = IntPtr.Zero;
        try
        {
            fixed (char* p = className)
            {
                if (WindowsCreateString(p, (uint)className.Length, &hs) != 0) return IntPtr.Zero;
            }
            IntPtr factory = IntPtr.Zero;
            return RoGetActivationFactory(hs, in iid, &factory) == 0 ? factory : IntPtr.Zero;
        }
        finally { if (hs != IntPtr.Zero) WindowsDeleteString(hs); }
    }

    private static IntPtr* Vtbl(IntPtr obj) => *(IntPtr**)obj;
    private static void SafeRelease(ref IntPtr ptr) { if (ptr != IntPtr.Zero) { Marshal.Release(ptr); ptr = IntPtr.Zero; } }

    public void Dispose()
    {
        Stop();
        _wake.Dispose();
    }

    [DllImport("combase.dll")] private static extern int RoInitialize(int initType);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, IntPtr* factory);
    [DllImport("combase.dll")] private static extern int WindowsCreateString(char* sourceString, uint length, IntPtr* hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern char* WindowsGetStringRawBuffer(IntPtr hstring, uint* length);
}
