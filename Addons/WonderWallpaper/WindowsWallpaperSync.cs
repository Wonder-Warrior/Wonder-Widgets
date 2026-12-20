using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WonderWallpaperAddon;

/// <summary>
/// Zero-dependency native Windows first-frame video extractor (Media Foundation IMFSourceReader,
/// with optional ffmpeg and Windows Shell fallbacks) and Windows Home Screen + Lock Screen wallpaper applier.
/// </summary>
internal static unsafe class WindowsWallpaperSync
{
    private const uint MF_VERSION = 0x00020070;
    private const uint MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
    private const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
    private const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;

    private static readonly Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid MF_MT_MINIMUM_DISPLAY_APERTURE = new("d7388766-18fe-48c6-a177-ee894867c8c4");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_ARGB32 = new("00000015-0000-0010-8000-00aa00389b71");
    private static readonly Guid IID_IMF2DBuffer = new("7dc9d5f9-9ed9-44ec-9bbf-0600bb589fbb");

    // Windows DesktopWallpaper COM (Windows 8/10/11)
    private static readonly Guid CLSID_DesktopWallpaper = new("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD");
    private static readonly Guid IID_IDesktopWallpaper = new("B92B56A9-8B55-4E14-9A89-0199BBB6F93B");

    // Windows Shell thumbnail fallback
    private static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    // WinRT LockScreen + StorageFile (verified from System32\WinMetadata\Windows.System.winmd & Windows.Storage.winmd)
    private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private static readonly Guid IID_IStorageFileStatics = new("5984c710-daf2-43c8-8bb4-a4d3eacfd03f");
    private static readonly Guid IID_ILockScreenStatics = new("3ee9d3ad-b607-40ae-b426-7631d9821269");

    private const int SPI_SETDESKWALLPAPER = 0x0014;
    private const int SPIF_UPDATEINIFILE = 0x01;
    private const int SPIF_SENDCHANGE = 0x02;

    private static readonly object SyncGate = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct MFOffset
    {
        public short Value;
        public ushort Fract;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MFVideoArea
    {
        public MFOffset OffsetX;
        public MFOffset OffsetY;
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    public readonly record struct SyncResult(bool HomeApplied, bool LockApplied, string? Error);

    /// <summary>
    /// Extracts the first frame of <paramref name="videoPath"/> and saves it as a high-quality timestamped JPEG.
    /// </summary>
    public static string? ExtractFirstFrameToFile(
        string videoPath,
        out string? error,
        bool applyColorEdits = false,
        int brightness = 100,
        int contrast = 100,
        int saturation = 100)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
        {
            error = "Video file not found";
            return null;
        }

        lock (SyncGate)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WonderWidgets");
            Directory.CreateDirectory(dir);

            string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
            string imagePath = Path.Combine(dir, $"wallpaper_frame_{stamp}.jpg");

            using Bitmap? frame = ExtractFirstFrameBitmap(videoPath);
            if (frame == null)
            {
                error = "Could not decode first frame";
                return null;
            }

            if (applyColorEdits && (brightness != 100 || contrast != 100 || saturation != 100))
                ApplyColorAdjustmentsInPlace(frame, brightness, contrast, saturation);

            SaveJpegHighQuality(frame, imagePath, 95L);
            if (!File.Exists(imagePath) || new FileInfo(imagePath).Length < 512)
            {
                error = "Failed to write frame image";
                return null;
            }

            return imagePath;
        }
    }

    /// <summary>
    /// Applies an already-extracted image file to Home Screen and/or Lock Screen and prunes older frame files.
    /// </summary>
    public static SyncResult ApplySavedFrame(string imagePath, bool setHomeScreen, bool setLockScreen)
    {
        if (!setHomeScreen && !setLockScreen)
            return new SyncResult(false, false, null);

        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return new SyncResult(false, false, "Frame image not found");

        lock (SyncGate)
        {
            bool homeOk = false;
            bool lockOk = false;
            var errors = new List<string>();

            if (setHomeScreen)
            {
                homeOk = SetHomeScreenWallpaper(imagePath);
                if (!homeOk) errors.Add("home screen failed");
            }

            if (setLockScreen)
            {
                lockOk = SetLockScreenWallpaper(imagePath, out string? lockErr);
                if (!lockOk) errors.Add(lockErr ?? "lock screen failed");
            }

            string? dir = Path.GetDirectoryName(imagePath);
            if (!string.IsNullOrEmpty(dir))
                PruneOldFrames(dir, keepPath: imagePath);

            return new SyncResult(homeOk, lockOk, errors.Count > 0 ? string.Join(", ", errors) : null);
        }
    }

    /// <summary>
    /// Extracts the first frame of <paramref name="videoPath"/> and applies it to Home Screen and/or Lock Screen.
    /// </summary>
    public static SyncResult ApplyFirstFrame(
        string videoPath,
        bool setHomeScreen,
        bool setLockScreen,
        bool applyColorEdits = false,
        int brightness = 100,
        int contrast = 100,
        int saturation = 100)
    {
        if (!setHomeScreen && !setLockScreen)
            return new SyncResult(false, false, null);

        string? imagePath = ExtractFirstFrameToFile(
            videoPath,
            out string? extractErr,
            applyColorEdits: applyColorEdits,
            brightness: brightness,
            contrast: contrast,
            saturation: saturation);

        if (imagePath == null)
            return new SyncResult(false, false, extractErr ?? "Could not decode first frame");

        return ApplySavedFrame(imagePath, setHomeScreen, setLockScreen);
    }

    private static Bitmap? ExtractFirstFrameBitmap(string videoPath)
    {
        // 1. Native Windows Media Foundation IMFSourceReader (zero dependencies, full resolution)
        Bitmap? bmp = ExtractWithMediaFoundation(videoPath);
        if (bmp != null) return bmp;

        // 2. Optional ffmpeg fallback (for exotic containers/codecs MF doesn't natively decode)
        bmp = ExtractWithFfmpeg(videoPath);
        if (bmp != null) return bmp;

        // 3. Windows Shell thumbnail fallback (uses any installed shell codec handler)
        return ExtractWithShellThumbnail(videoPath);
    }

    private static Bitmap? ExtractWithMediaFoundation(string videoPath)
    {
        bool mfStarted = false;
        IntPtr attrs = IntPtr.Zero;
        IntPtr reader = IntPtr.Zero;
        IntPtr reqType = IntPtr.Zero;
        IntPtr curType = IntPtr.Zero;
        IntPtr sample = IntPtr.Zero;
        IntPtr mediaBuf = IntPtr.Zero;
        IntPtr buf2d = IntPtr.Zero;

        try
        {
            int hr = MFStartup(MF_VERSION, 0);
            if (hr < 0) return null;
            mfStarted = true;

            hr = MFCreateAttributes(out attrs, 1);
            if (hr < 0 || attrs == IntPtr.Zero) return null;

            Guid keyEnableVp = MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING;
            var setUint32 = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Vtbl(attrs)[21];
            setUint32(attrs, &keyEnableVp, 1u);

            hr = MFCreateSourceReaderFromURL(videoPath, attrs, out reader);
            if (hr < 0 || reader == IntPtr.Zero) return null;

            var setStreamSel = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Vtbl(reader)[4];
            setStreamSel(reader, MF_SOURCE_READER_ALL_STREAMS, 0);
            hr = setStreamSel(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, 1);
            if (hr < 0) return null;

            hr = MFCreateMediaType(out reqType);
            if (hr < 0 || reqType == IntPtr.Zero) return null;

            Guid keyMajor = MF_MT_MAJOR_TYPE;
            Guid valVideo = MFMediaType_Video;
            Guid keySub = MF_MT_SUBTYPE;
            Guid valRgb32 = MFVideoFormat_RGB32;
            var setGuid = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Vtbl(reqType)[24];
            setGuid(reqType, &keyMajor, &valVideo);
            setGuid(reqType, &keySub, &valRgb32);

            var setCurrentType = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint*, IntPtr, int>)Vtbl(reader)[7];
            hr = setCurrentType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, null, reqType);
            if (hr < 0)
            {
                Guid valArgb32 = MFVideoFormat_ARGB32;
                setGuid(reqType, &keySub, &valArgb32);
                hr = setCurrentType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, null, reqType);
                if (hr < 0) return null;
            }

            var readSample = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Vtbl(reader)[9];
            for (int attempt = 0; attempt < 24; attempt++)
            {
                uint actualStream = 0;
                uint flags = 0;
                long ts = 0;
                IntPtr s = IntPtr.Zero;
                hr = readSample(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &actualStream, &flags, &ts, &s);
                if (hr < 0) return null;
                if (s != IntPtr.Zero)
                {
                    sample = s;
                    break;
                }
                if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0) return null;
            }
            if (sample == IntPtr.Zero) return null;

            // Read actual decoded output media type (after any format/size negotiation)
            var getCurrentType = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(reader)[6];
            hr = getCurrentType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, &curType);
            if (hr < 0 || curType == IntPtr.Zero) return null;

            Guid keySize = MF_MT_FRAME_SIZE;
            ulong packedSize = 0;
            var getUint64 = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Vtbl(curType)[8];
            if (getUint64(curType, &keySize, &packedSize) < 0) return null;

            int width = (int)(packedSize >> 32);
            int height = (int)(packedSize & 0xFFFFFFFF);
            if (width <= 0 || height <= 0 || width > 16384 || height > 16384) return null;

            Guid keyStride = MF_MT_DEFAULT_STRIDE;
            uint rawStride = 0;
            var getUint32 = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Vtbl(curType)[7];
            int defaultStride = getUint32(curType, &keyStride, &rawStride) == 0 ? unchecked((int)rawStride) : width * 4;
            if (defaultStride == 0) defaultStride = width * 4;

            // Respect minimum display aperture (avoids 8px green/black macroblock padding on 1080p H.264)
            int cropX = 0, cropY = 0, cropW = width, cropH = height;
            Guid keyAperture = MF_MT_MINIMUM_DISPLAY_APERTURE;
            MFVideoArea area = default;
            uint blobRead = 0;
            var getBlob = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, byte*, uint, uint*, int>)Vtbl(curType)[15];
            if (getBlob(curType, &keyAperture, (byte*)&area, (uint)sizeof(MFVideoArea), &blobRead) == 0
                && blobRead == sizeof(MFVideoArea)
                && area.Width > 0 && area.Height > 0
                && area.OffsetX.Value >= 0 && area.OffsetY.Value >= 0
                && area.OffsetX.Value + area.Width <= width
                && area.OffsetY.Value + area.Height <= height)
            {
                cropX = area.OffsetX.Value;
                cropY = area.OffsetY.Value;
                cropW = area.Width;
                cropH = area.Height;
            }

            // Convert sample to contiguous buffer
            var toContiguous = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(sample)[41];
            hr = toContiguous(sample, &mediaBuf);
            if (hr < 0 || mediaBuf == IntPtr.Zero) return null;

            Guid iid2d = IID_IMF2DBuffer;
            bool has2d = Marshal.QueryInterface(mediaBuf, in iid2d, out buf2d) == 0 && buf2d != IntPtr.Zero;

            byte* scanline0 = null;
            int pitch = 0;
            bool locked2d = false;
            bool locked1d = false;

            try
            {
                if (has2d)
                {
                    var lock2d = (delegate* unmanaged[Stdcall]<IntPtr, byte**, int*, int>)Vtbl(buf2d)[3];
                    if (lock2d(buf2d, &scanline0, &pitch) == 0 && scanline0 != null)
                        locked2d = true;
                }

                if (!locked2d)
                {
                    byte* rawBuf = null;
                    uint maxLen = 0, curLen = 0;
                    var lock1d = (delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Vtbl(mediaBuf)[3];
                    if (lock1d(mediaBuf, &rawBuf, &maxLen, &curLen) < 0 || rawBuf == null)
                        return null;
                    locked1d = true;

                    int absStride = Math.Abs(defaultStride);
                    if ((long)absStride * height > curLen)
                        return null;

                    pitch = defaultStride;
                    scanline0 = defaultStride < 0
                        ? rawBuf + (nint)(height - 1) * absStride
                        : rawBuf;
                }

                var bmp = new Bitmap(cropW, cropH, PixelFormat.Format32bppRgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, cropW, cropH), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    int rowBytes = cropW * 4;
                    byte* dstBase = (byte*)bd.Scan0;
                    for (int y = 0; y < cropH; y++)
                    {
                        byte* srcRow = scanline0 + (nint)(cropY + y) * pitch + (nint)cropX * 4;
                        byte* dstRow = dstBase + (nint)y * bd.Stride;
                        Buffer.MemoryCopy(srcRow, dstRow, Math.Abs(bd.Stride), rowBytes);
                    }
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }

                return bmp;
            }
            finally
            {
                if (locked2d)
                {
                    var unlock2d = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(buf2d)[4];
                    unlock2d(buf2d);
                }
                if (locked1d)
                {
                    var unlock1d = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(mediaBuf)[4];
                    unlock1d(mediaBuf);
                }
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            SafeRelease(ref buf2d);
            SafeRelease(ref mediaBuf);
            SafeRelease(ref sample);
            SafeRelease(ref curType);
            SafeRelease(ref reqType);
            SafeRelease(ref reader);
            SafeRelease(ref attrs);
            if (mfStarted)
            {
                try { MFShutdown(); } catch { }
            }
        }
    }

    private static Bitmap? ExtractWithFfmpeg(string videoPath)
    {
        string tempPng = Path.Combine(Path.GetTempPath(), $"ww_frame_{Guid.NewGuid():N}.png");
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = $"-y -loglevel quiet -nostats -i \"{videoPath}\" -vframes 1 \"{tempPng}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            if (!proc.WaitForExit(10000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            if (proc.ExitCode == 0 && File.Exists(tempPng))
            {
                using var loaded = new Bitmap(tempPng);
                return new Bitmap(loaded);
            }
        }
        catch { }
        finally
        {
            try { if (File.Exists(tempPng)) File.Delete(tempPng); } catch { }
        }
        return null;
    }

    private static Bitmap? ExtractWithShellThumbnail(string videoPath)
    {
        int coHr = CoInitializeEx(IntPtr.Zero, 0);
        bool coInited = coHr == 0 || coHr == 1;
        IntPtr factory = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            Guid iid = IID_IShellItemImageFactory;
            int hr = SHCreateItemFromParsingName(videoPath, IntPtr.Zero, in iid, out factory);
            if (hr < 0 || factory == IntPtr.Zero) return null;

            var scr = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            var sz = new SIZE { cx = Math.Max(1920, scr.Width), cy = Math.Max(1080, scr.Height) };
            // IShellItemImageFactory::GetImage is vtable slot 3 (after IUnknown)
            // SIIGBF_BIGGERSIZEOK (0x01) | SIIGBF_THUMBNAILONLY (0x08)
            var getImage = (delegate* unmanaged[Stdcall]<IntPtr, SIZE, int, IntPtr*, int>)Vtbl(factory)[3];
            hr = getImage(factory, sz, 0x09, &hBitmap);
            if (hr < 0 || hBitmap == IntPtr.Zero) return null;

            using var tmp = Image.FromHbitmap(hBitmap);
            return new Bitmap(tmp);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            SafeRelease(ref factory);
            if (coInited) CoUninitialize();
        }
    }

    private static void ApplyColorAdjustmentsInPlace(Bitmap bmp, int brightness, int contrast, int saturation)
    {
        float bOff = Math.Clamp((brightness - 100) / 150f, -0.6f, 0.6f);
        float cVal = Math.Clamp(contrast / 100f, 0.4f, 2.0f);
        float sVal = Math.Clamp(saturation / 100f, 0f, 2.5f);

        BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppRgb);
        try
        {
            byte* basePtr = (byte*)bd.Scan0;
            int w = bmp.Width;
            int h = bmp.Height;
            for (int y = 0; y < h; y++)
            {
                byte* row = basePtr + (nint)y * bd.Stride;
                for (int x = 0; x < w; x++)
                {
                    int idx = x * 4;
                    float b = row[idx] / 255f;
                    float g = row[idx + 1] / 255f;
                    float r = row[idx + 2] / 255f;

                    r = (r - 0.5f) * cVal + 0.5f + bOff;
                    g = (g - 0.5f) * cVal + 0.5f + bOff;
                    b = (b - 0.5f) * cVal + 0.5f + bOff;

                    float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    r = lum + (r - lum) * sVal;
                    g = lum + (g - lum) * sVal;
                    b = lum + (b - lum) * sVal;

                    row[idx] = (byte)Math.Clamp((int)MathF.Round(b * 255f), 0, 255);
                    row[idx + 1] = (byte)Math.Clamp((int)MathF.Round(g * 255f), 0, 255);
                    row[idx + 2] = (byte)Math.Clamp((int)MathF.Round(r * 255f), 0, 255);
                }
            }
        }
        finally
        {
            bmp.UnlockBits(bd);
        }
    }

    private static void SaveJpegHighQuality(Bitmap bmp, string path, long quality)
    {
        var jpegCodec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        if (jpegCodec != null)
        {
            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            bmp.Save(path, jpegCodec, encParams);
        }
        else
        {
            bmp.Save(path, ImageFormat.Jpeg);
        }
    }

    private static bool SetHomeScreenWallpaper(string imagePath)
    {
        // Primary: IDesktopWallpaper::SetWallpaper(null, imagePath) — properly handles Windows 11 Desktop Spotlight & multi-monitor
        int coHr = CoInitializeEx(IntPtr.Zero, 0);
        bool coInited = coHr == 0 || coHr == 1;
        IntPtr desktopWp = IntPtr.Zero;
        try
        {
            Guid clsid = CLSID_DesktopWallpaper;
            Guid iid = IID_IDesktopWallpaper;
            int hr = CoCreateInstance(in clsid, IntPtr.Zero, 0x17 /* CLSCTX_ALL */, in iid, out desktopWp);
            if (hr == 0 && desktopWp != IntPtr.Zero)
            {
                fixed (char* pPath = imagePath)
                {
                    // IDesktopWallpaper::SetWallpaper is vtable slot 3 (first method after IUnknown)
                    var setWallpaper = (delegate* unmanaged[Stdcall]<IntPtr, char*, char*, int>)Vtbl(desktopWp)[3];
                    hr = setWallpaper(desktopWp, null, pPath);
                    if (hr == 0) return true;
                }
            }
        }
        catch { }
        finally
        {
            SafeRelease(ref desktopWp);
            if (coInited) CoUninitialize();
        }

        // Fallback: classic Win32 SystemParametersInfo
        try
        {
            return SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, imagePath, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }
        catch
        {
            return false;
        }
    }

    private static bool SetLockScreenWallpaper(string imagePath, out string? error)
    {
        error = null;
        bool result = false;
        string? threadErr = null;

        // Run on a clean MTA thread so RoInitialize(RO_INIT_MULTITHREADED) never hits RPC_E_CHANGED_MODE
        var t = new Thread(() =>
        {
            int roHr = RoInitialize(1); // RO_INIT_MULTITHREADED
            bool roInited = roHr == 0 || roHr == 1;

            IntPtr storageFactory = IntPtr.Zero;
            IntPtr getFileOp = IntPtr.Zero;
            IntPtr storageFile = IntPtr.Zero;
            IntPtr lockFactory = IntPtr.Zero;
            IntPtr setLockAction = IntPtr.Zero;
            IntPtr hPath = IntPtr.Zero;

            try
            {
                storageFactory = GetActivationFactory("Windows.Storage.StorageFile", IID_IStorageFileStatics);
                if (storageFactory == IntPtr.Zero)
                {
                    threadErr = "StorageFile API unavailable";
                    return;
                }

                if (WindowsCreateString(imagePath, (uint)imagePath.Length, out hPath) != 0 || hPath == IntPtr.Zero)
                {
                    threadErr = "HSTRING allocation failed";
                    return;
                }

                // IStorageFileStatics::GetFileFromPathAsync (slot 6)
                var getFileAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtbl(storageFactory)[6];
                int hr = getFileAsync(storageFactory, hPath, &getFileOp);
                if (hr < 0 || getFileOp == IntPtr.Zero)
                {
                    threadErr = $"GetFileFromPathAsync failed (0x{hr:X8})";
                    return;
                }

                if (!WaitAsync(getFileOp, 10000, out int fileErrHr))
                {
                    threadErr = $"StorageFile load failed (0x{fileErrHr:X8})";
                    return;
                }

                // IAsyncOperation<StorageFile>::GetResults (slot 8)
                var getFileResults = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(getFileOp)[8];
                hr = getFileResults(getFileOp, &storageFile);
                if (hr < 0 || storageFile == IntPtr.Zero)
                {
                    threadErr = $"StorageFile GetResults failed (0x{hr:X8})";
                    return;
                }

                lockFactory = GetActivationFactory("Windows.System.UserProfile.LockScreen", IID_ILockScreenStatics);
                if (lockFactory == IntPtr.Zero)
                {
                    threadErr = "LockScreen API unavailable";
                    return;
                }

                // ILockScreenStatics::SetImageFileAsync (slot 8)
                var setImageAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtbl(lockFactory)[8];
                hr = setImageAsync(lockFactory, storageFile, &setLockAction);
                if (hr < 0 || setLockAction == IntPtr.Zero)
                {
                    threadErr = $"SetImageFileAsync failed (0x{hr:X8})";
                    return;
                }

                if (!WaitAsync(setLockAction, 10000, out int lockErrHr))
                {
                    threadErr = $"LockScreen apply failed (0x{lockErrHr:X8})";
                    return;
                }

                // IAsyncAction::GetResults (slot 8)
                var getActionResults = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(setLockAction)[8];
                hr = getActionResults(setLockAction);
                if (hr < 0)
                {
                    threadErr = $"LockScreen GetResults failed (0x{hr:X8})";
                    return;
                }

                result = true;
            }
            catch (Exception ex)
            {
                threadErr = ex.Message;
            }
            finally
            {
                if (hPath != IntPtr.Zero) WindowsDeleteString(hPath);
                SafeRelease(ref setLockAction);
                SafeRelease(ref lockFactory);
                SafeRelease(ref storageFile);
                SafeRelease(ref getFileOp);
                SafeRelease(ref storageFactory);
                if (roInited) RoUninitialize();
            }
        })
        { IsBackground = true, Name = "WonderWallpaper-LockScreen" };

        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        t.Join(15000);

        error = threadErr;
        return result;
    }

    private static bool WaitAsync(IntPtr asyncObj, int timeoutMs, out int errorHr)
    {
        errorHr = 0;
        IntPtr info = IntPtr.Zero;
        try
        {
            Guid iid = IID_IAsyncInfo;
            if (Marshal.QueryInterface(asyncObj, in iid, out info) != 0 || info == IntPtr.Zero)
                return false;

            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(info)[7];
            var getErr = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(info)[8];
            long deadline = Environment.TickCount64 + timeoutMs;

            while (Environment.TickCount64 < deadline)
            {
                int status = 0;
                if (getStatus(info, &status) != 0) return false;
                if (status == 1) return true; // Completed
                if (status != 0)
                {
                    int err = 0;
                    getErr(info, &err);
                    errorHr = err;
                    return false;
                }
                Thread.Sleep(10);
            }
            return false;
        }
        finally
        {
            SafeRelease(ref info);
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

    private static void PruneOldFrames(string dir, string keepPath)
    {
        try
        {
            var oldLegacy = Path.Combine(dir, "live_wallpaper_frame.bmp");
            if (File.Exists(oldLegacy))
                try { File.Delete(oldLegacy); } catch { }

            var files = new DirectoryInfo(dir)
                .GetFiles("wallpaper_frame_*.jpg")
                .Where(f => !string.Equals(f.FullName, keepPath, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(1) // keep latest 2 so Explorer/LockScreen never hits a race on the just-replaced file
                .ToList();

            foreach (var f in files)
            {
                try { f.Delete(); } catch { }
            }
        }
        catch { }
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

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint Version, uint dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateAttributes(out IntPtr ppMFAttributes, uint cInitialSize);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IntPtr ppMFType);

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateSourceReaderFromURL(string pwszURL, IntPtr pAttributes, out IntPtr ppSourceReader);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, in Guid riid, out IntPtr ppv);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, in Guid riid, out IntPtr ppv);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern void RoUninitialize();

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);
}
