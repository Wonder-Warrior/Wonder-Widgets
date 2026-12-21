using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderWallpaperAddon;

public sealed class WallpaperForm : Form
{
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;

    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    // Native Windows Media Foundation MFPlay (hardware DXVA/EVR, minimal iGPU & RAM)
    [DllImport("mfplay.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFPCreateMediaPlayer(
        string? pwszURL,
        [MarshalAs(UnmanagedType.Bool)] bool fStartPlayback,
        uint creationOptions,
        IMFPMediaPlayerCallback? pCallback,
        IntPtr hWnd,
        out IMFPMediaPlayer ppMediaPlayer);

    private const int MFP_EVENT_TYPE_MEDIAITEM_SET = 6;
    private const int MFP_EVENT_TYPE_ERROR = 10;
    private const int MFP_EVENT_TYPE_PLAYBACK_ENDED = 11;
    private const uint MFP_OPTION_NO_MMCSS = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MFP_EVENT_HEADER
    {
        public int eEventType;
        public int hrEvent;
        public IntPtr pMediaPlayer;
        public int eState;
        public IntPtr pPropertyStore;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public long hVal;
    }

    [ComImport, Guid("766C8FFB-5FDB-4fea-A28D-B912996F51BD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFPMediaPlayerCallback
    {
        [PreserveSig]
        void OnMediaPlayerEvent(ref MFP_EVENT_HEADER pEventHeader);
    }

    [ComImport, Guid("A714590A-58AF-430a-85BF-44F5EC838D85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFPMediaPlayer
    {
        [PreserveSig] int Play();
        [PreserveSig] int Pause();
        [PreserveSig] int Stop();
        [PreserveSig] int FrameStep();
        [PreserveSig] int SetPosition(ref Guid guidPositionType, ref PropVariant pvPositionValue);
        [PreserveSig] int GetPosition(ref Guid guidPositionType, out PropVariant pvPositionValue);
        [PreserveSig] int GetDuration(ref Guid guidPositionType, out PropVariant pvDurationValue);
        [PreserveSig] int SetRate(float flRate);
        [PreserveSig] int GetRate(out float pflRate);
        [PreserveSig] int GetSupportedRates([MarshalAs(UnmanagedType.Bool)] bool fForwardDirection, out float pflSlowestRate, out float pflFastestRate);
        [PreserveSig] int GetState(out int peState);
        [PreserveSig] int CreateMediaItemFromURL([MarshalAs(UnmanagedType.LPWStr)] string pwszURL, [MarshalAs(UnmanagedType.Bool)] bool fSync, IntPtr dwUserData, out IntPtr ppMediaItem);
        [PreserveSig] int CreateMediaItemFromObject([MarshalAs(UnmanagedType.IUnknown)] object pIUnknownObj, [MarshalAs(UnmanagedType.Bool)] bool fSync, IntPtr dwUserData, out IntPtr ppMediaItem);
        [PreserveSig] int SetMediaItem(IntPtr pMediaItem);
        [PreserveSig] int ClearMediaItem();
        [PreserveSig] int GetMediaItem(out IntPtr ppMediaItem);
        [PreserveSig] int GetVolume(out float pflVolume);
        [PreserveSig] int SetVolume(float flVolume);
        [PreserveSig] int GetBalance(out float pflBalance);
        [PreserveSig] int SetBalance(float flBalance);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pfMute);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool fMute);
        [PreserveSig] int GetNativeVideoSize(out Size pszVideo, out Size pszARVideo);
        [PreserveSig] int GetIdealVideoSize(out Size pszMin, out Size pszMax);
        [PreserveSig] int SetVideoSourceRect(ref RECT pnrcSource);
        [PreserveSig] int GetVideoSourceRect(out RECT pnrcSource);
        [PreserveSig] int SetAspectRatioMode(uint dwAspectRatioMode);
        [PreserveSig] int GetAspectRatioMode(out uint pdwAspectRatioMode);
        [PreserveSig] int GetVideoWindow(out IntPtr phwndVideo);
        [PreserveSig] int UpdateVideo();
        [PreserveSig] int SetBorderColor(uint Clr);
        [PreserveSig] int GetBorderColor(out uint pClr);
        [PreserveSig] int InsertEffect([MarshalAs(UnmanagedType.IUnknown)] object pEffect, [MarshalAs(UnmanagedType.Bool)] bool fOptional);
        [PreserveSig] int RemoveEffect([MarshalAs(UnmanagedType.IUnknown)] object pEffect);
        [PreserveSig] int RemoveAllEffects();
        [PreserveSig] int Shutdown();
    }

    private sealed class PlayerCallback(WallpaperForm owner) : IMFPMediaPlayerCallback
    {
        public void OnMediaPlayerEvent(ref MFP_EVENT_HEADER pEventHeader)
        {
            int evt = pEventHeader.eEventType;
            if (evt == MFP_EVENT_TYPE_MEDIAITEM_SET)
            {
                try
                {
                    if (!owner.IsDisposed && owner.IsHandleCreated)
                        owner.BeginInvoke(owner.OnMediaItemReady);
                }
                catch { }
            }
            else if (evt == MFP_EVENT_TYPE_PLAYBACK_ENDED)
            {
                try
                {
                    if (!owner.IsDisposed && owner.IsHandleCreated)
                        owner.BeginInvoke(owner.LoopVideo);
                }
                catch { }
            }
            else if (evt == MFP_EVENT_TYPE_ERROR)
            {
                int hrErr = pEventHeader.hrEvent;
                try
                {
                    if (!owner.IsDisposed && owner.IsHandleCreated)
                        owner.BeginInvoke(() =>
                        {
                            if (!owner.IsDisposed && owner.IsHandleCreated)
                            {
                                ShowWindow(owner.Handle, SW_HIDE);
                                owner.ReportStatus($"Playback error (0x{hrErr:X8})");
                            }
                        });
                }
                catch { }
            }
        }
    }

    private WonderWallpaperConfig _cfg;
    private readonly Action<string>? _statusCallback;
    private readonly System.Windows.Forms.Timer _pauseCheckTimer;
    private readonly System.Windows.Forms.Timer _postPlayTrimTimer;
    private bool _pausedByFullscreen;
    private bool _lastSpanAllMonitors;
    private bool _attachedToDesktop;
    private IntPtr _attachedParent;
    private IntPtr _defViewSibling;
    private bool _syncingHomeWallpaper;

    private IMFPMediaPlayer? _player;
    private PlayerCallback? _callback;
    private bool _mediaReady;
    private string _activePlaybackPath = "";
    private string _activeBakeKey = "";

    private readonly object _bakeLock = new();
    private CancellationTokenSource? _bakeCts;
    private Process? _activeFfmpegProc;

    public WallpaperForm(WonderWallpaperConfig cfg, Action<string>? statusCallback = null)
    {
        _cfg = cfg;
        _statusCallback = statusCallback;
        _lastSpanAllMonitors = cfg.SpanAllMonitors;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;

        ApplyBounds();

        _pauseCheckTimer = new System.Windows.Forms.Timer { Interval = 1200 };
        _pauseCheckTimer.Tick += (_, _) => CheckFullscreenPause();

        _postPlayTrimTimer = new System.Windows.Forms.Timer { Interval = 2500 };
        _postPlayTrimTimer.Tick += (_, _) =>
        {
            _postPlayTrimTimer.Stop();
            Win32.TrimWorkingSet(compact: true);
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ShowWindow(Handle, SW_HIDE);
        AttachBelowEverything();
        _ = PrepareAndPlayAsync(forceSyncHome: _cfg.SyncWindowsWallpaper, forceSyncLock: _cfg.SyncLockScreen);
        _pauseCheckTimer.Start();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        try { _player?.UpdateVideo(); } catch { }
    }

    protected override void WndProc(ref Message m)
    {
        if (!_attachedToDesktop && m.Msg == WM_WINDOWPOSCHANGING)
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
            pos.hwndInsertAfter = HWND_BOTTOM;
            Marshal.StructureToPtr(pos, m.LParam, false);
        }
        base.WndProc(ref m);
    }

    private void ReportStatus(string text)
    {
        try { _statusCallback?.Invoke(text); } catch { }
    }

    /// <summary>Instant update for playback speed or mute without re-encoding.</summary>
    public void UpdatePlaybackOnly(WonderWallpaperConfig cfg)
    {
        _cfg = cfg;
        ApplyLivePlayerSettings();
    }

    /// <summary>Full config update (video changed, edits committed, toggles changed).</summary>
    public void UpdateConfig(WonderWallpaperConfig cfg, bool forceSyncHome = false, bool forceSyncLock = false)
    {
        _cfg = cfg;
        if (_lastSpanAllMonitors != cfg.SpanAllMonitors)
        {
            _lastSpanAllMonitors = cfg.SpanAllMonitors;
            ApplyBounds();
            PinToBottom();
            try { _player?.UpdateVideo(); } catch { }
        }

        ApplyLivePlayerSettings();
        _ = PrepareAndPlayAsync(forceSyncHome: forceSyncHome, forceSyncLock: forceSyncLock);
    }

    private void ApplyLivePlayerSettings()
    {
        if (_player == null || !_mediaReady) return;
        try
        {
            _player.SetMute(_cfg.VideoMuted);
            float rate = Math.Clamp(_cfg.Speed, 0.2f, 2.5f);
            if (_player.GetSupportedRates(true, out float minRate, out float maxRate) == 0 && maxRate > 0)
            {
                rate = Math.Clamp(rate, Math.Max(0.1f, minRate), maxRate);
            }
            _player.SetRate(rate);
            _player.SetAspectRatioMode(0);
            _player.UpdateVideo();
        }
        catch { }
    }

    private void OnMediaItemReady()
    {
        if (IsDisposed || _player == null) return;
        _mediaReady = true;
        if (!_attachedToDesktop) AttachBelowEverything();
        ApplyLivePlayerSettings();
        try
        {
            if (_pausedByFullscreen) _player.Pause();
            else _player.Play();
            if (IsHandleCreated)
            {
                ShowWindow(Handle, SW_SHOWNOACTIVATE);
                PinToBottom();
            }
            _player.UpdateVideo();
            _postPlayTrimTimer.Stop();
            _postPlayTrimTimer.Start();
        }
        catch { }
    }

    private void ApplyBounds()
    {
        var screenBounds = _cfg.SpanAllMonitors
            ? SystemInformation.VirtualScreen
            : (Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080));

        if (_attachedToDesktop)
        {
            var vs = SystemInformation.VirtualScreen;
            Bounds = new Rectangle(
                screenBounds.X - vs.X,
                screenBounds.Y - vs.Y,
                screenBounds.Width,
                screenBounds.Height);
        }
        else
        {
            Bounds = screenBounds;
        }
    }

    private void PinToBottom()
    {
        if (!IsHandleCreated) return;
        if (_attachedToDesktop && _defViewSibling != IntPtr.Zero && IsWindow(_defViewSibling))
        {
            // Windows 11 24H2+ Raised Desktop: keep WallpaperForm directly below SHELLDLL_DefView (icons) and above WorkerW
            SetWindowPos(Handle, _defViewSibling, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        else if (!_attachedToDesktop)
        {
            SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    private void DetachFromDesktop()
    {
        if (!IsHandleCreated) return;
        try { ShowWindow(Handle, SW_HIDE); } catch { }
        if (_attachedToDesktop)
        {
            try { SetParent(Handle, IntPtr.Zero); } catch { }
            _attachedToDesktop = false;
            _attachedParent = IntPtr.Zero;
            _defViewSibling = IntPtr.Zero;
        }
    }

    private void AttachBelowEverything()
    {
        try
        {
            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                // Case 1: Windows 11 24H2+ (Build 26100/26300+) Raised Desktop —
                // Progman hosts both SHELLDLL_DefView (icons) AND child WorkerW (DirectComposition static wallpaper).
                // Only send 0x052C if WorkerW doesn't exist yet (sending it repeatedly rebuilds Explorer's desktop tree!).
                IntPtr progmanDefView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (progmanDefView != IntPtr.Zero)
                {
                    if (FindWindowEx(progman, IntPtr.Zero, "WorkerW", null) == IntPtr.Zero)
                        SendMessageTimeout(progman, 0x052C, (IntPtr)0xD, (IntPtr)0x1, 0x0000, 1000, out _);

                    SetParent(Handle, progman);
                    _attachedToDesktop = true;
                    _attachedParent = progman;
                    _defViewSibling = progmanDefView;
                    ApplyBounds();
                    SetWindowPos(Handle, progmanDefView, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    return;
                }

                // Case 2: Classic Windows 10 / Windows 11 23H2 —
                // SHELLDLL_DefView lives inside a top-level WorkerW, and the wallpaper WorkerW is its sibling.
                SendMessageTimeout(progman, 0x052C, (IntPtr)0xD, (IntPtr)0x1, 0x0000, 1000, out _);
                SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0x0000, 1000, out _);
                IntPtr workerW = IntPtr.Zero;
                EnumWindows((topHandle, _) =>
                {
                    IntPtr shell = FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (shell != IntPtr.Zero)
                    {
                        workerW = FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);

                if (workerW == IntPtr.Zero)
                    workerW = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);

                if (workerW != IntPtr.Zero)
                {
                    SetParent(Handle, workerW);
                    _attachedToDesktop = true;
                    _attachedParent = workerW;
                    _defViewSibling = IntPtr.Zero;
                    ApplyBounds();
                    return;
                }
            }
        }
        catch { }
        _attachedToDesktop = false;
        _attachedParent = IntPtr.Zero;
        _defViewSibling = IntPtr.Zero;
        PinToBottom();
    }

    private void CancelActiveBake()
    {
        lock (_bakeLock)
        {
            if (_bakeCts != null)
            {
                try { _bakeCts.Cancel(); } catch { }
                try { _bakeCts.Dispose(); } catch { }
                _bakeCts = null;
            }
            if (_activeFfmpegProc != null)
            {
                try
                {
                    if (!_activeFfmpegProc.HasExited)
                        _activeFfmpegProc.Kill(entireProcessTree: true);
                }
                catch { }
                _activeFfmpegProc = null;
            }
        }
    }

    private async Task PrepareAndPlayAsync(bool forceSyncHome, bool forceSyncLock)
    {
        if (string.IsNullOrWhiteSpace(_cfg.VideoPath) || !File.Exists(_cfg.VideoPath))
        {
            CancelActiveBake();
            ReleasePlayer();
            ReportStatus("No video selected");
            return;
        }

        bool needsBake = _cfg.Resolution != "Native"
            || _cfg.FrameRate != "Native"
            || _cfg.Brightness != 100
            || _cfg.Contrast != 100
            || _cfg.Saturation != 100;

        string targetPath = _cfg.VideoPath;
        bool isBaked = false;
        string bakeKey = needsBake
            ? $"v3|{_cfg.VideoPath}|{_cfg.Resolution}|{_cfg.FrameRate}|{_cfg.Brightness}|{_cfg.Contrast}|{_cfg.Saturation}|{_cfg.VideoMuted}"
            : _cfg.VideoPath;

        if (needsBake)
        {
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bakeKey)))[..16];
            string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WonderWidgets", "wallpaper_cache");
            Directory.CreateDirectory(cacheDir);
            string cachedPath = Path.Combine(cacheDir, $"wp_{hash}.mp4");

            if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length > 1024)
            {
                CancelActiveBake();
                targetPath = cachedPath;
                isBaked = true;
            }
            else
            {
                // Play original while encoding if nothing is currently playing
                if (string.IsNullOrEmpty(_activePlaybackPath))
                    StartNativePlayer(_cfg.VideoPath);

                CancelActiveBake();
                CancellationToken ct;
                lock (_bakeLock)
                {
                    _bakeCts = new CancellationTokenSource();
                    ct = _bakeCts.Token;
                }

                ReportStatus("Applying edits...");
                bool ok = await BakeVideoWithFfmpegAsync(_cfg.VideoPath, cachedPath, ct);
                if (ct.IsCancellationRequested || IsDisposed) return;

                if (ok && File.Exists(cachedPath))
                {
                    targetPath = cachedPath;
                    isBaked = true;
                    PruneCache(cacheDir, keepPath: cachedPath, maxFiles: 3);
                }
                else
                {
                    if ((forceSyncHome && _cfg.SyncWindowsWallpaper) || (forceSyncLock && _cfg.SyncLockScreen))
                        TriggerWallpaperSync(_cfg.VideoPath, forceSyncHome && _cfg.SyncWindowsWallpaper, forceSyncLock && _cfg.SyncLockScreen, applyColorEdits: true);
                    ReportStatus("Edit failed (check ffmpeg)");
                    return;
                }
            }
        }
        else
        {
            CancelActiveBake();
        }

        if (IsDisposed) return;

        bool pathChanged = !string.Equals(_activePlaybackPath, targetPath, StringComparison.OrdinalIgnoreCase);
        if (pathChanged)
        {
            StartNativePlayer(targetPath);
        }

        _activeBakeKey = bakeKey;
        ReportStatus(_pausedByFullscreen
            ? "Paused (covered by app)"
            : $"Playing • {_cfg.Resolution} • {_cfg.FrameRate}");

        bool doHome = _cfg.SyncWindowsWallpaper && (pathChanged || forceSyncHome);
        bool doLock = _cfg.SyncLockScreen && (pathChanged || forceSyncLock);
        if (doHome || doLock)
        {
            TriggerWallpaperSync(targetPath, doHome, doLock, applyColorEdits: !isBaked);
        }
    }

    private void TriggerWallpaperSync(string frameSrc, bool setHome, bool setLock, bool applyColorEdits)
    {
        int brightness = _cfg.Brightness;
        int contrast = _cfg.Contrast;
        int saturation = _cfg.Saturation;
        string basePlayingStatus = _pausedByFullscreen
            ? "Paused (covered by app)"
            : $"Playing • {_cfg.Resolution} • {_cfg.FrameRate}";

        _ = Task.Run(async () =>
        {
            // 1. Decode & save frame first while live playback stays undisturbed
            string? imagePath = WindowsWallpaperSync.ExtractFirstFrameToFile(
                frameSrc,
                out string? extractErr,
                applyColorEdits: applyColorEdits,
                brightness: brightness,
                contrast: contrast,
                saturation: saturation);

            if (imagePath == null)
            {
                ReportStatus($"Wallpaper sync failed ({extractErr ?? "decode failed"})");
                return;
            }

            // 2. Before changing the Windows Desktop Wallpaper, temporarily detach on classic WorkerW
            //    so explorer.exe rebuilding WorkerW can never destroy or bury WallpaperForm.
            bool detachedForHome = false;
            if (setHome && !IsDisposed && IsHandleCreated)
            {
                var detachedEvt = new ManualResetEventSlim(false);
                try
                {
                    BeginInvoke(() =>
                    {
                        try
                        {
                            if (!IsDisposed && _attachedToDesktop && _defViewSibling == IntPtr.Zero)
                            {
                                _syncingHomeWallpaper = true;
                                DetachFromDesktop();
                                detachedForHome = true;
                            }
                        }
                        finally { detachedEvt.Set(); }
                    });
                    detachedEvt.Wait(1500);
                }
                catch { }
            }

            // 3. Apply static Home Screen and/or Lock Screen wallpaper
            var res = WindowsWallpaperSync.ApplySavedFrame(imagePath, setHomeScreen: setHome, setLockScreen: setLock);

            // 4. Wait briefly for explorer.exe to settle its desktop Z-order, then re-attach/re-layer and refresh EVR
            if (setHome)
                await Task.Delay(350);

            if (setHome && !IsDisposed && IsHandleCreated)
            {
                try
                {
                    BeginInvoke(() =>
                    {
                        _syncingHomeWallpaper = false;
                        if (IsDisposed) return;
                        if (detachedForHome || !_attachedToDesktop || _attachedParent == IntPtr.Zero || !IsWindow(_attachedParent))
                            AttachBelowEverything();
                        else
                            PinToBottom();

                        if (_mediaReady)
                        {
                            ShowWindow(Handle, SW_SHOWNOACTIVATE);
                            try
                            {
                                _player?.UpdateVideo();
                                if (!_pausedByFullscreen) _player?.Play();
                            }
                            catch { }
                        }
                    });
                }
                catch { _syncingHomeWallpaper = false; }
            }

            if (res.Error != null)
                ReportStatus($"Wallpaper sync failed ({res.Error})");
            else if (res.HomeApplied && res.LockApplied)
                ReportStatus($"{basePlayingStatus} • Synced home & lock screen");
            else if (res.HomeApplied)
                ReportStatus($"{basePlayingStatus} • Synced home screen");
            else if (res.LockApplied)
                ReportStatus($"{basePlayingStatus} • Synced lock screen");
        });
    }

    private void StartNativePlayer(string path)
    {
        if (IsDisposed || !IsHandleCreated) return;
        ReleasePlayer();

        try
        {
            _callback = new PlayerCallback(this);
            _mediaReady = false;
            int hr = MFPCreateMediaPlayer(path, !_pausedByFullscreen, MFP_OPTION_NO_MMCSS, _callback, Handle, out _player);
            if (hr == 0 && _player != null)
            {
                _activePlaybackPath = path;
            }
        }
        catch { }
    }

    private void LoopVideo()
    {
        if (_player == null || _pausedByFullscreen || !_mediaReady) return;
        try
        {
            Guid empty = Guid.Empty;
            var pv = new PropVariant { vt = 20, hVal = 0 }; // VT_I8 = 20, 0 100ns units
            _player.SetPosition(ref empty, ref pv);
            _player.Play();
        }
        catch { }
    }

    private void ReleasePlayer()
    {
        _mediaReady = false;
        if (!IsDisposed && IsHandleCreated) try { ShowWindow(Handle, SW_HIDE); } catch { }
        var player = _player;
        _player = null;
        _callback = null;
        _activePlaybackPath = "";
        if (player != null)
        {
            // Release Media Foundation player off the UI thread so a DXVA device reset during
            // sleep/hibernate can NEVER hang the WinForms message pump!
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { player.Stop(); } catch { }
                try { player.Shutdown(); } catch { }
                try { Marshal.ReleaseComObject(player); } catch { }
            });
        }
    }

    private async Task<bool> BakeVideoWithFfmpegAsync(string inputPath, string outputPath, CancellationToken ct)
    {
        string tempOut = outputPath + ".tmp.mp4";
        try
        {
            var filters = new List<string>();
            string extraFpsFlag = "";
            // Apply FPS reduction FIRST so scale and color filters process fewer frames
            if (_cfg.FrameRate is "60 FPS" or "30 FPS" or "24 FPS" or "15 FPS")
            {
                int fps = int.Parse(_cfg.FrameRate.Split(' ')[0]);
                filters.Add($"fps={fps}");
            }
            else
            {
                // Cap runaway 120/144fps sources to 60fps during bake so H.264 Level 4.2 DXVA never stalls
                extraFpsFlag = "-fpsmax 60";
            }

            if (_cfg.Resolution is "1080p" or "720p" or "540p")
            {
                int h = _cfg.Resolution switch { "1080p" => 1080, "720p" => 720, _ => 540 };
                filters.Add($"scale=-2:{h}");
            }

            if (_cfg.Contrast != 100)
            {
                double c = (_cfg.Contrast - 100) / 100.0;
                if (c > 0)
                {
                    double y1 = Math.Clamp(0.15 - 0.09 * c, 0.02, 0.15);
                    double y2 = Math.Clamp(0.50 + 0.18 * c, 0.50, 0.72);
                    double y3 = Math.Clamp(0.85 + 0.12 * c, 0.85, 0.98);
                    filters.Add(string.Format(CultureInfo.InvariantCulture,
                        "curves=all='0/0 0.15/{0:0.###} 0.5/{1:0.###} 0.85/{2:0.###} 1/1'", y1, y2, y3));
                }
                else
                {
                    double lift = Math.Clamp(-c * 0.24, 0.0, 0.22);
                    filters.Add(string.Format(CultureInfo.InvariantCulture,
                        "curves=all='0/{0:0.###} 0.5/0.5 1/{1:0.###}'", lift, 1.0 - lift));
                }
            }

            if (_cfg.Brightness != 100 || _cfg.Saturation != 100)
            {
                double b = Math.Clamp((_cfg.Brightness - 100) / 150.0, -0.6, 0.6);
                double s = Math.Clamp(_cfg.Saturation / 100.0, 0.0, 2.5);
                filters.Add(string.Format(CultureInfo.InvariantCulture,
                    "eq=brightness={0:0.###}:saturation={1:0.###}", b, s));
            }

            string vf = filters.Count > 0 ? $"-vf \"{string.Join(",", filters)}\"" : "";
            string audioArgs = _cfg.VideoMuted ? "-an" : "-c:a copy";
            // Low-DPB Baseline H.264 (refs=1, no B-frames) minimizes DXVA reference surface pool in RAM
            string args = $"-y -loglevel quiet -nostats -i \"{inputPath}\" {vf} {extraFpsFlag} -c:v libx264 -preset veryfast -crf 24 -maxrate 10M -bufsize 20M -profile:v baseline -level 4.2 -refs 1 -bf 0 -pix_fmt yuv420p -movflags +faststart {audioArgs} \"{tempOut}\"";

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            lock (_bakeLock)
            {
                if (ct.IsCancellationRequested) return false;
                _activeFfmpegProc = proc;
            }

            proc.Start();
            await proc.WaitForExitAsync(ct);

            lock (_bakeLock)
            {
                if (ReferenceEquals(_activeFfmpegProc, proc))
                    _activeFfmpegProc = null;
            }

            if (!ct.IsCancellationRequested && proc.ExitCode == 0 && File.Exists(tempOut) && new FileInfo(tempOut).Length > 1024)
            {
                File.Move(tempOut, outputPath, overwrite: true);
                return true;
            }
        }
        catch { }
        finally
        {
            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
        }
        return false;
    }

    private static void PruneCache(string cacheDir, string keepPath, int maxFiles)
    {
        try
        {
            var files = new DirectoryInfo(cacheDir)
                .GetFiles("wp_*.mp4")
                .Where(f => !string.Equals(f.FullName, keepPath, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(Math.Max(0, maxFiles - 1))
                .ToList();
            foreach (var f in files)
            {
                try { f.Delete(); } catch { }
            }
        }
        catch { }
    }

    private void CheckFullscreenPause()
    {
        // Self-heal if Explorer restarted or rebuilt WorkerW/Progman while running
        if (!_syncingHomeWallpaper && IsHandleCreated)
        {
            // IMPORTANT: Use GetAncestor(GA_PARENT=1), NEVER GetParent()!
            // On WS_POPUP Forms, GetParent() returns the owner (IntPtr.Zero), which caused an infinite 1.2s re-attach flicker loop.
            bool parentLost = !_attachedToDesktop
                || _attachedParent == IntPtr.Zero
                || !IsWindow(_attachedParent)
                || GetAncestor(Handle, 1 /* GA_PARENT */) != _attachedParent
                || (_defViewSibling != IntPtr.Zero && !IsWindow(_defViewSibling));

            if (parentLost)
            {
                AttachBelowEverything();
                if (_mediaReady)
                {
                    ShowWindow(Handle, SW_SHOWNOACTIVATE);
                    try { _player?.UpdateVideo(); } catch { }
                }
            }
            else if (_defViewSibling != IntPtr.Zero)
            {
                // Avoid calling SetWindowPos every tick when Z-order is already directly below SHELLDLL_DefView
                if (GetWindow(Handle, 3 /* GW_HWNDPREV */) != _defViewSibling)
                    PinToBottom();
            }
            else if (!_attachedToDesktop)
            {
                PinToBottom();
            }
        }
        bool prevPaused = _pausedByFullscreen;
        if (!_cfg.PauseWhenCovered)
        {
            _pausedByFullscreen = false;
        }
        else
        {
            var monitorRect = _cfg.SpanAllMonitors
                ? SystemInformation.VirtualScreen
                : (Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080));
            _pausedByFullscreen = Win32.IsDesktopOccludedByForeground(monitorRect, Handle);
        }

        if (_player != null && _mediaReady && prevPaused != _pausedByFullscreen)
        {
            try
            {
                if (_pausedByFullscreen)
                {
                    _player.Pause();
                    ReportStatus("Paused (covered by app)");
                    Win32.TrimWorkingSet(compact: true);
                }
                else
                {
                    _player.Play();
                    ReportStatus($"Playing • {_cfg.Resolution} • {_cfg.FrameRate}");
                }
            }
            catch { }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelActiveBake();
            _postPlayTrimTimer.Stop();
            _postPlayTrimTimer.Dispose();
            _pauseCheckTimer.Stop();
            _pauseCheckTimer.Dispose();
            ReleasePlayer();
            if (_attachedToDesktop && IsHandleCreated)
            {
                try { SetParent(Handle, IntPtr.Zero); } catch { }
                _attachedToDesktop = false;
            }
        }
        base.Dispose(disposing);
    }
}
