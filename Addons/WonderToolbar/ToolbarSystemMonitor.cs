using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace WonderToolbarAddon;

internal sealed class MediaSessionSnapshot
{
    public int SessionIndex { get; init; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public bool IsPlaying { get; set; }
    public double PositionSec { get; set; }
    public double DurationSec { get; set; }
    public Bitmap? Thumbnail { get; set; }
    public Bitmap? BlurredBg { get; set; }
}

internal sealed class ToolbarTelemetrySnapshot
{
    public string UserName { get; set; } = ToolbarNativeControls.GetUserDisplayName();
    public int CpuPct { get; set; }
    public int RamPct { get; set; }
    public double RamUsedGb { get; set; }
    public double RamTotalGb { get; set; }
    public int GpuPct { get; set; }
    public int DiskPct { get; set; }
    public double DiskUsedGb { get; set; }
    public double DiskTotalGb { get; set; }
    public double DownBytesPerSec { get; set; }
    public double UpBytesPerSec { get; set; }
    public bool NetConnected { get; set; }
    public bool IsWifi { get; set; }
    public string AdapterName { get; set; } = "";
    public string LocalIp { get; set; } = "";
    public bool HasBattery { get; set; }
    public int BatteryPct { get; set; }
    public bool IsCharging { get; set; }
    public int BatteryLifeSec { get; set; } = -1;
    public int VolumePct { get; set; }
    public bool IsMuted { get; set; }
    public string ActiveAppName { get; set; } = "Desktop";
    public string ActiveWindowTitle { get; set; } = "";
    public string ActiveLangShort { get; set; } = "ENG";
    public string ActiveLangFull { get; set; } = "English";
    public string MediaTitle { get; set; } = "";
    public string MediaArtist { get; set; } = "";
    public bool MediaPlaying { get; set; }
    public double MediaPosSec { get; set; }
    public double MediaDurSec { get; set; }
    public Bitmap? MediaThumb { get; set; }
    public List<MediaSessionSnapshot> MediaSessions { get; set; } = [];

    public const int HistoryLen = 32;
    public readonly byte[] CpuHistory = new byte[HistoryLen];
    public readonly byte[] RamHistory = new byte[HistoryLen];
    public readonly byte[] GpuHistory = new byte[HistoryLen];
    public int HistoryHead;
    public int HistoryCount;

    public void PushHistory(int cpu, int ram, int gpu)
    {
        CpuHistory[HistoryHead] = (byte)Math.Clamp(cpu, 0, 100);
        RamHistory[HistoryHead] = (byte)Math.Clamp(ram, 0, 100);
        GpuHistory[HistoryHead] = (byte)Math.Clamp(gpu, 0, 100);
        HistoryHead = (HistoryHead + 1) % HistoryLen;
        if (HistoryCount < HistoryLen) HistoryCount++;
    }
}

/// <summary>
/// Zero-WMI, low-overhead Windows telemetry &amp; SMTC media bridge for Fancy Toolbar.
/// Uses Win32 kernel APIs, persistent PDH counters (GPU/Disk), CoreAudio, and WinRT SMTC
/// with cached album art thumbnails and timeline seek support.
/// </summary>
internal sealed unsafe class ToolbarSystemMonitor : IDisposable
{
    private ulong _prevIdle, _prevKernel, _prevUser;
    private bool _hasCpuPrev;

    private long _prevNetDown, _prevNetUp;
    private long _prevNetTick;
    private bool _hasNetPrev;

    // Persistent PDH handles for GPU & Disk (zero WMI, throttled for low CPU)
    private IntPtr _pdhQuery;
    private IntPtr _pdhGpuCounter;
    private IntPtr _pdhDiskCounter;
    private bool _pdhInited;
    private bool _pdhCollectedOnce;
    private long _lastPdhTick;
    private long _lastDriveInfoTick;
    private long _lastNetStatusTick;

    private readonly object _audioLock = new();
    private IntPtr _audioEnum;
    private IntPtr _audioDev;
    private IntPtr _audioVol;
    private long _lastAudioInitTick;

    // Lightweight WinRT SMTC session manager + cached album art (by Title|Artist)
    private IntPtr _smtcManager;
    private bool _roInited;
    private readonly Dictionary<string, (Bitmap thumb, Bitmap blur)> _artCache = new(StringComparer.OrdinalIgnoreCase);

    public ToolbarTelemetrySnapshot Current { get; } = new();

    public void Refresh(
        bool wantCpu, bool wantRam, bool wantGpu, bool wantDisk,
        bool wantNetSpeed, bool wantNetStatus, bool wantBattery,
        bool wantVolume, bool wantActiveApp, bool wantMedia, bool wantKeyboard = false)
    {
        if (wantCpu) SampleCpu();
        if (wantRam) SampleRam();
        if (wantGpu || wantDisk) SampleGpuAndDisk(wantGpu, wantDisk);
        if (wantCpu || wantRam || wantGpu) Current.PushHistory(Current.CpuPct, Current.RamPct, Current.GpuPct);
        if (wantNetStatus || wantNetSpeed) SampleNetwork(wantNetSpeed);
        if (wantBattery) SampleBattery();
        if (wantVolume) SampleVolume();
        if (wantActiveApp) SampleActiveApp();
        if (wantKeyboard) SampleKeyboardLayout();
        if (wantMedia) SampleMediaSmtc();
    }

    private void SampleCpu()
    {
        if (!GetSystemTimes(out FILETIME idleFt, out FILETIME kernFt, out FILETIME userFt)) return;
        ulong idle = ToUInt64(idleFt);
        ulong kern = ToUInt64(kernFt);
        ulong user = ToUInt64(userFt);

        if (_hasCpuPrev)
        {
            ulong dIdle = idle - _prevIdle;
            ulong dTotal = (kern - _prevKernel) + (user - _prevUser);
            if (dTotal > 0)
                Current.CpuPct = Math.Clamp((int)Math.Round((1.0 - dIdle / (double)dTotal) * 100.0), 0, 100);
        }
        _prevIdle = idle; _prevKernel = kern; _prevUser = user;
        _hasCpuPrev = true;
    }

    private void SampleRam()
    {
        var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref ms))
        {
            Current.RamPct = (int)Math.Clamp(ms.dwMemoryLoad, 0u, 100u);
            Current.RamTotalGb = ms.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            Current.RamUsedGb = (ms.ullTotalPhys - ms.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
        }
    }

    private void EnsurePdh()
    {
        if (_pdhInited) return;
        _pdhInited = true;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) == 0 && _pdhQuery != IntPtr.Zero)
            {
                PdhAddEnglishCounterW(_pdhQuery, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _pdhGpuCounter);
                PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\% Disk Time", IntPtr.Zero, out _pdhDiskCounter);
                PdhCollectQueryData(_pdhQuery);
            }
        }
        catch { }
    }

    private void SampleGpuAndDisk(bool wantGpu, bool wantDisk)
    {
        long now = Environment.TickCount64;
        if (now - _lastPdhTick >= 5000)
        {
            _lastPdhTick = now;
            EnsurePdh();
            if (_pdhQuery != IntPtr.Zero)
            {
                try
                {
                    if (PdhCollectQueryData(_pdhQuery) == 0 && _pdhCollectedOnce)
                    {
                        if (wantGpu && _pdhGpuCounter != IntPtr.Zero)
                            Current.GpuPct = Math.Clamp((int)Math.Round(ReadPdhCounterSum(_pdhGpuCounter)), 0, 100);

                        if (wantDisk && _pdhDiskCounter != IntPtr.Zero)
                        {
                            if (PdhGetFormattedCounterValue(_pdhDiskCounter, 0x00000200 /* PDH_FMT_DOUBLE */, out _, out PDH_FMT_COUNTERVALUE val) == 0)
                                Current.DiskPct = Math.Clamp((int)Math.Round(val.doubleValue), 0, 100);
                        }
                    }
                    _pdhCollectedOnce = true;
                }
                catch { }
            }
        }

        if (wantDisk && now - _lastDriveInfoTick >= 15000)
        {
            _lastDriveInfoTick = now;
            try
            {
                var sysDrive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                if (sysDrive.IsReady)
                {
                    Current.DiskTotalGb = sysDrive.TotalSize / (1024.0 * 1024.0 * 1024.0);
                    Current.DiskUsedGb = (sysDrive.TotalSize - sysDrive.AvailableFreeSpace) / (1024.0 * 1024.0 * 1024.0);
                }
            }
            catch { }
        }
    }

    private static double ReadPdhCounterSum(IntPtr counter)
    {
        uint bufSize = 0, itemCount = 0;
        uint st = PdhGetFormattedCounterArrayW(counter, 0x00000200 /* PDH_FMT_DOUBLE */, ref bufSize, ref itemCount, IntPtr.Zero);
        if (st != 0x800007D2 /* PDH_MORE_DATA */ || bufSize == 0 || itemCount == 0) return 0;

        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, 0x00000200, ref bufSize, ref itemCount, buf) != 0)
                return 0;
            double sum = 0;
            int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            for (int i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(IntPtr.Add(buf, i * itemSize));
                if (item.FmtValue.CStatus == 0 && item.FmtValue.doubleValue > 0 && item.FmtValue.doubleValue <= 100)
                    sum += item.FmtValue.doubleValue;
            }
            return Math.Min(100.0, sum);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private void SampleBattery()
    {
        if (GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps))
        {
            Current.HasBattery = (sps.BatteryFlag & 128) == 0 && sps.BatteryLifePercent <= 100;
            Current.BatteryPct = Current.HasBattery ? sps.BatteryLifePercent : 100;
            Current.IsCharging = sps.ACLineStatus == 1;
            Current.BatteryLifeSec = sps.BatteryLifeTime == uint.MaxValue ? -1 : (int)Math.Min(int.MaxValue, sps.BatteryLifeTime);
        }
    }

    private void SampleNetwork(bool calcSpeed)
    {
        long nowCheck = Environment.TickCount64;
        if (!calcSpeed && _lastNetStatusTick != 0 && nowCheck - _lastNetStatusTick < 6000)
            return;
        _lastNetStatusTick = nowCheck;
        try
        {
            bool connected = false;
            bool wifi = false;
            long totalRx = 0, totalTx = 0;
            string activeAdapter = "";
            string activeIp = "";

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                string desc = nic.Description ?? "";
                if (desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase)) continue;

                connected = true;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    wifi = true;

                if (string.IsNullOrEmpty(activeAdapter))
                {
                    activeAdapter = nic.Name;
                    foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        {
                            activeIp = ua.Address.ToString();
                            break;
                        }
                    }
                }

                if (calcSpeed)
                {
                    var stats = nic.GetIPStatistics();
                    totalRx += stats.BytesReceived;
                    totalTx += stats.BytesSent;
                }
            }

            Current.NetConnected = connected;
            Current.IsWifi = wifi;
            Current.AdapterName = activeAdapter;
            Current.LocalIp = activeIp;

            if (calcSpeed)
            {
                long now = Environment.TickCount64;
                if (_hasNetPrev && now > _prevNetTick)
                {
                    double dt = (now - _prevNetTick) / 1000.0;
                    Current.DownBytesPerSec = Math.Max(0, (totalRx - _prevNetDown) / dt);
                    Current.UpBytesPerSec = Math.Max(0, (totalTx - _prevNetUp) / dt);
                }
                _prevNetDown = totalRx; _prevNetUp = totalTx; _prevNetTick = now;
                _hasNetPrev = true;
            }
        }
        catch { }
    }

    private void EnsureAudioEndpoint()
    {
        if (_audioVol != IntPtr.Zero) return;
        long now = Environment.TickCount64;
        if (now - _lastAudioInitTick < 3000) return;
        _lastAudioInitTick = now;

        ReleaseAudio();
        try
        {
            Guid clsid = CLSID_MMDeviceEnumerator;
            Guid iidEnum = IID_IMMDeviceEnumerator;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, 0x17, ref iidEnum, out _audioEnum) != 0 || _audioEnum == IntPtr.Zero)
            {
                ReleaseAudio();
                return;
            }
            var fnGetDefault = (delegate* unmanaged[Stdcall]<IntPtr, int, int, out IntPtr, int>)Vtbl(_audioEnum)[4];
            if ((fnGetDefault(_audioEnum, 0, 1, out _audioDev) == 0 && _audioDev != IntPtr.Zero) ||
                (fnGetDefault(_audioEnum, 0, 0, out _audioDev) == 0 && _audioDev != IntPtr.Zero))
            {
                Guid iidVol = IID_IAudioEndpointVolume;
                var fnActivate = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, uint, IntPtr, out IntPtr, int>)Vtbl(_audioDev)[3];
                if (fnActivate(_audioDev, ref iidVol, 0x17, IntPtr.Zero, out _audioVol) != 0 || _audioVol == IntPtr.Zero)
                    ReleaseAudio();
            }
            else
            {
                ReleaseAudio();
            }
        }
        catch { ReleaseAudio(); }
    }

    public void ResetAudioEndpoint()
    {
        lock (_audioLock)
        {
            ReleaseAudio();
            _lastAudioInitTick = 0;
        }
        SampleVolume();
    }

    private void ReleaseAudio()
    {
        SafeRelease(ref _audioVol);
        SafeRelease(ref _audioDev);
        SafeRelease(ref _audioEnum);
    }

    private void SampleVolume()
    {
        lock (_audioLock)
        {
            EnsureAudioEndpoint();
            if (_audioVol == IntPtr.Zero) return;
            try
            {
                var fnGetScalar = (delegate* unmanaged[Stdcall]<IntPtr, out float, int>)Vtbl(_audioVol)[9];
                var fnGetMute = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)Vtbl(_audioVol)[15];
                if (fnGetScalar(_audioVol, out float level) == 0 &&
                    fnGetMute(_audioVol, out int muted) == 0)
                {
                    Current.VolumePct = Math.Clamp((int)MathF.Round(level * 100f), 0, 100);
                    Current.IsMuted = muted != 0;
                }
                else ReleaseAudio();
            }
            catch { ReleaseAudio(); }
        }
    }

    public void SetVolumePct(int pct)
    {
        lock (_audioLock)
        {
            EnsureAudioEndpoint();
            if (_audioVol == IntPtr.Zero) return;
            try
            {
                int clamped = Math.Clamp(pct, 0, 100);
                Guid ctx = Guid.Empty;
                var fnSetScalar = (delegate* unmanaged[Stdcall]<IntPtr, float, ref Guid, int>)Vtbl(_audioVol)[7];
                var fnSetMute = (delegate* unmanaged[Stdcall]<IntPtr, int, ref Guid, int>)Vtbl(_audioVol)[14];
                fnSetScalar(_audioVol, clamped / 100f, ref ctx);
                if (clamped > 0) fnSetMute(_audioVol, 0, ref ctx);
                Current.VolumePct = clamped;
                Current.IsMuted = clamped == 0;
            }
            catch { ReleaseAudio(); }
        }
    }

    public void AdjustVolume(int deltaPct)
    {
        lock (_audioLock)
        {
            EnsureAudioEndpoint();
            if (_audioVol == IntPtr.Zero) return;
            try
            {
                var fnGetScalar = (delegate* unmanaged[Stdcall]<IntPtr, out float, int>)Vtbl(_audioVol)[9];
                if (fnGetScalar(_audioVol, out float cur) == 0)
                {
                    float next = Math.Clamp(cur + deltaPct / 100f, 0f, 1f);
                    Guid ctx = Guid.Empty;
                    var fnSetScalar = (delegate* unmanaged[Stdcall]<IntPtr, float, ref Guid, int>)Vtbl(_audioVol)[7];
                    var fnSetMute = (delegate* unmanaged[Stdcall]<IntPtr, int, ref Guid, int>)Vtbl(_audioVol)[14];
                    fnSetScalar(_audioVol, next, ref ctx);
                    if (next > 0.01f) fnSetMute(_audioVol, 0, ref ctx);
                    Current.VolumePct = Math.Clamp((int)MathF.Round(next * 100f), 0, 100);
                    Current.IsMuted = false;
                }
            }
            catch { ReleaseAudio(); }
        }
    }

    public void ToggleMute()
    {
        lock (_audioLock)
        {
            EnsureAudioEndpoint();
            if (_audioVol == IntPtr.Zero) return;
            try
            {
                var fnGetMute = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)Vtbl(_audioVol)[15];
                if (fnGetMute(_audioVol, out int muted) == 0)
                {
                    Guid ctx = Guid.Empty;
                    var fnSetMute = (delegate* unmanaged[Stdcall]<IntPtr, int, ref Guid, int>)Vtbl(_audioVol)[14];
                    int nextMute = muted == 0 ? 1 : 0;
                    fnSetMute(_audioVol, nextMute, ref ctx);
                    Current.IsMuted = nextMute != 0;
                }
            }
            catch { ReleaseAudio(); }
        }
    }

    private void SampleActiveApp()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) { Current.ActiveAppName = "Desktop"; Current.ActiveWindowTitle = ""; return; }

        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0) { Current.ActiveAppName = "Desktop"; Current.ActiveWindowTitle = ""; return; }

        string proc = QueryProcessNameFast(pid);
        if (proc.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase))
            return;

        string title = GetWindowTitleStr(fg);
        if (string.IsNullOrEmpty(proc) || proc.Equals("explorer", StringComparison.OrdinalIgnoreCase))
        {
            string cls = GetClassNameStr(fg);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd")
            {
                Current.ActiveAppName = "Desktop";
                Current.ActiveWindowTitle = "";
                return;
            }
            Current.ActiveAppName = "File Explorer";
            Current.ActiveWindowTitle = title;
            return;
        }

        Current.ActiveAppName = proc switch
        {
            "Code" or "code" => "VS Code",
            "chrome" => "Chrome",
            "msedge" => "Edge",
            "WindowsTerminal" => "Terminal",
            _ => char.ToUpperInvariant(proc[0]) + proc[1..]
        };
        Current.ActiveWindowTitle = title;
    }

    private void SampleKeyboardLayout()
    {
        var (shortCode, fullName) = ToolbarNativeControls.GetActiveKeyboardLayout();
        Current.ActiveLangShort = shortCode;
        Current.ActiveLangFull = fullName;
    }

    private void EnsureSmtc()
    {
        if (_smtcManager != IntPtr.Zero) return;
        if (!_roInited)
        {
            int hr = RoInitialize(0);
            _roInited = hr == 0 || hr == 1;
        }
        _smtcManager = RequestSmtcManager();
    }

    private void SampleMediaSmtc()
    {
        try
        {
            EnsureSmtc();
            if (_smtcManager == IntPtr.Zero) return;

            var list = new List<MediaSessionSnapshot>();
            var getSessions = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(_smtcManager)[7];
            IntPtr vec = IntPtr.Zero;
            if (getSessions(_smtcManager, &vec) == 0 && vec != IntPtr.Zero)
            {
                try
                {
                    var getSize = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(vec)[7];
                    uint cnt = 0;
                    if (getSize(vec, &cnt) == 0 && cnt > 0)
                    {
                        var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(vec)[6];
                        uint cap = Math.Min(cnt, 4u);
                        for (uint i = 0; i < cap; i++)
                        {
                            IntPtr sess = IntPtr.Zero;
                            if (getAt(vec, i, &sess) == 0 && sess != IntPtr.Zero)
                            {
                                try
                                {
                                    var snap = ReadSessionSnapshot(sess, (int)i);
                                    if (snap != null) list.Add(snap);
                                }
                                finally { SafeRelease(ref sess); }
                            }
                        }
                    }
                }
                finally { SafeRelease(ref vec); }
            }

            Current.MediaSessions = list;
            var primary = list.FirstOrDefault(x => x.IsPlaying) ?? list.FirstOrDefault();
            if (primary != null)
            {
                Current.MediaTitle = primary.Title;
                Current.MediaArtist = primary.Artist;
                Current.MediaPlaying = primary.IsPlaying;
                Current.MediaPosSec = primary.PositionSec;
                Current.MediaDurSec = primary.DurationSec;
                Current.MediaThumb = primary.Thumbnail;
            }
            else
            {
                Current.MediaTitle = "";
                Current.MediaArtist = "";
                Current.MediaPlaying = false;
                Current.MediaPosSec = 0;
                Current.MediaDurSec = 0;
                Current.MediaThumb = null;
            }
        }
        catch { }
    }

    private MediaSessionSnapshot? ReadSessionSnapshot(IntPtr session, int idx)
    {
        var snap = new MediaSessionSnapshot { SessionIndex = idx };

        var getPlayback = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[9];
        IntPtr pbInfo = IntPtr.Zero;
        if (getPlayback(session, &pbInfo) == 0 && pbInfo != IntPtr.Zero)
        {
            try
            {
                // IGlobalSystemMediaTransportControlsSessionPlaybackInfo::get_PlaybackStatus (slot 7)
                var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(pbInfo)[7];
                int status = 0;
                if (getStatus(pbInfo, &status) == 0) snap.IsPlaying = status == 4;
            }
            finally { SafeRelease(ref pbInfo); }
        }

        // Timeline properties (slot 8 -> 6=StartTime, 7=EndTime, 10=Position, 11=LastUpdatedTime)
        var getTimeline = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[8];
        IntPtr tl = IntPtr.Zero;
        if (getTimeline(session, &tl) == 0 && tl != IntPtr.Zero)
        {
            try
            {
                long startTicks = 0, endTicks = 0, posTicks = 0, updFileTime = 0;
                ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Vtbl(tl)[6])(tl, &startTicks);
                ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Vtbl(tl)[7])(tl, &endTicks);
                ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Vtbl(tl)[10])(tl, &posTicks);
                ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Vtbl(tl)[11])(tl, &updFileTime);

                double durSec = endTicks > startTicks ? (endTicks - startTicks) / 10_000_000.0 : 0;
                double posSec = posTicks >= startTicks ? (posTicks - startTicks) / 10_000_000.0 : 0;
                if (snap.IsPlaying && updFileTime > 0)
                {
                    try
                    {
                        double elapsed = (DateTime.UtcNow - DateTime.FromFileTimeUtc(updFileTime)).TotalSeconds;
                        if (elapsed > 0 && elapsed < 3600) posSec += elapsed;
                    }
                    catch { }
                }
                snap.DurationSec = Math.Max(0, durSec);
                snap.PositionSec = snap.DurationSec > 0 ? Math.Clamp(posSec, 0, snap.DurationSec) : Math.Max(0, posSec);
            }
            finally { SafeRelease(ref tl); }
        }

        var tryGetProps = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[7];
        IntPtr asyncOp = IntPtr.Zero;
        if (tryGetProps(session, &asyncOp) == 0 && asyncOp != IntPtr.Zero)
        {
            try
            {
                IntPtr props = WaitAndGetPtr(asyncOp, 8);
                if (props != IntPtr.Zero)
                {
                    try
                    {
                        var getTitle = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(props)[6];
                        IntPtr hTitle = IntPtr.Zero;
                        if (getTitle(props, &hTitle) == 0 && hTitle != IntPtr.Zero)
                        {
                            snap.Title = HStringToManaged(hTitle);
                            WindowsDeleteString(hTitle);
                        }
                        var getArtist = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(props)[9];
                        IntPtr hArtist = IntPtr.Zero;
                        if (getArtist(props, &hArtist) == 0 && hArtist != IntPtr.Zero)
                        {
                            snap.Artist = HStringToManaged(hArtist);
                            WindowsDeleteString(hArtist);
                        }

                        if (!string.IsNullOrWhiteSpace(snap.Title))
                        {
                            string artKey = $"{snap.Title}|{snap.Artist}";
                            if (_artCache.TryGetValue(artKey, out var cached))
                            {
                                snap.Thumbnail = cached.thumb;
                                snap.BlurredBg = cached.blur;
                            }
                            else
                            {
                                var getThumb = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(props)[15];
                                IntPtr thumbRef = IntPtr.Zero;
                                if (getThumb(props, &thumbRef) == 0 && thumbRef != IntPtr.Zero)
                                {
                                    try
                                    {
                                        var loaded = LoadThumbnailBitmaps(thumbRef);
                                        if (loaded.HasValue)
                                        {
                                            if (_artCache.Count > 12)
                                            {
                                                var firstKey = _artCache.Keys.First();
                                                _artCache[firstKey].thumb.Dispose();
                                                _artCache[firstKey].blur.Dispose();
                                                _artCache.Remove(firstKey);
                                            }
                                            _artCache[artKey] = loaded.Value;
                                            snap.Thumbnail = loaded.Value.thumb;
                                            snap.BlurredBg = loaded.Value.blur;
                                        }
                                    }
                                    finally { SafeRelease(ref thumbRef); }
                                }
                            }
                        }
                    }
                    finally { SafeRelease(ref props); }
                }
            }
            finally { SafeRelease(ref asyncOp); }
        }

        return string.IsNullOrWhiteSpace(snap.Title) ? null : snap;
    }

    private static (Bitmap thumb, Bitmap blur)? LoadThumbnailBitmaps(IntPtr streamRef)
    {
        IntPtr openOp = IntPtr.Zero, streamWithType = IntPtr.Zero, ras = IntPtr.Zero, inputStream = IntPtr.Zero;
        IntPtr bufFactory = IntPtr.Zero, buffer = IntPtr.Zero, readOp = IntPtr.Zero, resultBuf = IntPtr.Zero, byteAccess = IntPtr.Zero;
        try
        {
            // IRandomAccessStreamReference::OpenReadAsync (slot 6)
            var openRead = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(streamRef)[6];
            if (openRead(streamRef, &openOp) != 0 || openOp == IntPtr.Zero) return null;

            streamWithType = WaitAndGetPtr(openOp, 8);
            if (streamWithType == IntPtr.Zero) return null;

            Guid iidRas = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
            if (Marshal.QueryInterface(streamWithType, in iidRas, out ras) != 0 || ras == IntPtr.Zero) return null;

            // IRandomAccessStream::get_Size (slot 6)
            ulong sz = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, ulong*, int>)Vtbl(ras)[6])(ras, &sz) != 0 || sz == 0 || sz > 8 * 1024 * 1024)
                return null;

            uint cap = (uint)sz;
            Guid iidIn = new("905a0fe2-bc53-11df-8c49-001e4fc686da");
            if (Marshal.QueryInterface(streamWithType, in iidIn, out inputStream) != 0 || inputStream == IntPtr.Zero) return null;

            Guid iidBufFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
            const string bufCls = "Windows.Storage.Streams.Buffer";
            if (WindowsCreateString(bufCls, (uint)bufCls.Length, out IntPtr hCls) != 0) return null;
            try
            {
                if (RoGetActivationFactory(hCls, in iidBufFactory, out bufFactory) != 0 || bufFactory == IntPtr.Zero) return null;
            }
            finally { WindowsDeleteString(hCls); }

            // IBufferFactory::Create (slot 6)
            var createBuf = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(bufFactory)[6];
            if (createBuf(bufFactory, cap, &buffer) != 0 || buffer == IntPtr.Zero) return null;

            // IInputStream::ReadAsync(IBuffer*, uint count, InputStreamOptions=0, out IAsyncOperationWithProgress*) (slot 6)
            var readAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, IntPtr*, int>)Vtbl(inputStream)[6];
            if (readAsync(inputStream, buffer, cap, 0, &readOp) != 0 || readOp == IntPtr.Zero) return null;

            resultBuf = WaitAndGetPtr(readOp, 10);
            if (resultBuf == IntPtr.Zero) return null;

            // IBuffer::get_Length (slot 7)
            uint len = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(resultBuf)[7])(resultBuf, &len) != 0 || len == 0)
                return null;

            Guid iidByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
            if (Marshal.QueryInterface(resultBuf, in iidByteAccess, out byteAccess) != 0 || byteAccess == IntPtr.Zero)
                return null;

            // IBufferByteAccess::Buffer (slot 3 — inherits IUnknown directly)
            byte* pData = null;
            if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, int>)Vtbl(byteAccess)[3])(byteAccess, &pData) != 0 || pData == null)
                return null;

            byte[] bytes = new byte[len];
            Marshal.Copy((IntPtr)pData, bytes, 0, (int)len);

            using var ms = new MemoryStream(bytes);
            using var raw = new Bitmap(ms);

            var thumb = new Bitmap(96, 96, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(thumb))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.DrawImage(raw, 0, 0, 96, 96);
            }

            // Tiny downsampled ambient blur sprite (24x12 -> smooth GPU/bicubic blur when stretched)
            var blur = new Bitmap(24, 12, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(blur))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(raw, 0, 0, 24, 12);
            }
            return (thumb, blur);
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

    public void ControlSession(int sessionIndex, string action, double? seekSec = null)
    {
        try
        {
            EnsureSmtc();
            if (_smtcManager == IntPtr.Zero) return;
            var getSessions = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(_smtcManager)[7];
            IntPtr vec = IntPtr.Zero;
            if (getSessions(_smtcManager, &vec) != 0 || vec == IntPtr.Zero) return;
            try
            {
                var getSize = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(vec)[7];
                uint cnt = 0;
                if (getSize(vec, &cnt) != 0 || sessionIndex < 0 || sessionIndex >= cnt) return;
                var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(vec)[6];
                IntPtr sess = IntPtr.Zero;
                if (getAt(vec, (uint)sessionIndex, &sess) != 0 || sess == IntPtr.Zero) return;
                try
                {
                    // Verified IGlobalSystemMediaTransportControlsSession vtable slots:
                    // 16 = TrySkipNextAsync, 17 = TrySkipPreviousAsync, 20 = TryTogglePlayPauseAsync, 24 = TryChangePlaybackPositionAsync
                    IntPtr op = IntPtr.Zero;
                    if (action == "playpause")
                    {
                        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(sess)[20];
                        if (fn(sess, &op) == 0 && op != IntPtr.Zero) WaitAsyncCompleted(op);
                    }
                    else if (action == "next")
                    {
                        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(sess)[16];
                        if (fn(sess, &op) == 0 && op != IntPtr.Zero) WaitAsyncCompleted(op);
                    }
                    else if (action == "prev")
                    {
                        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(sess)[17];
                        if (fn(sess, &op) == 0 && op != IntPtr.Zero) WaitAsyncCompleted(op);
                    }
                    else if (action == "seek" && seekSec.HasValue)
                    {
                        long ticks = (long)(Math.Max(0, seekSec.Value) * 10_000_000.0);
                        var fn = (delegate* unmanaged[Stdcall]<IntPtr, long, IntPtr*, int>)Vtbl(sess)[24];
                        if (fn(sess, ticks, &op) == 0 && op != IntPtr.Zero) WaitAsyncCompleted(op);
                    }
                    SafeRelease(ref op);
                }
                finally { SafeRelease(ref sess); }
            }
            finally { SafeRelease(ref vec); }
        }
        catch { }
    }

    public static void SendMediaPrev() { keybd_event(0xB1, 0, 0, UIntPtr.Zero); keybd_event(0xB1, 0, 0x0002, UIntPtr.Zero); }
    public static void SendMediaPlayPause() { keybd_event(0xB3, 0, 0, UIntPtr.Zero); keybd_event(0xB3, 0, 0x0002, UIntPtr.Zero); }
    public static void SendMediaNext() { keybd_event(0xB0, 0, 0, UIntPtr.Zero); keybd_event(0xB0, 0, 0x0002, UIntPtr.Zero); }
    public static void OpenQuickSettings() => SendWinCombo(0x41);
    public static void OpenNotificationsAndCalendar() => SendWinCombo(0x4E);

    public static void TriggerScreenshotSnip()
    {
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(0x10, 0, 0, UIntPtr.Zero);
        keybd_event(0x53, 0, 0, UIntPtr.Zero);
        keybd_event(0x53, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x10, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    private static void SendWinCombo(byte vk)
    {
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    public bool IsAnyWindowOverlappingEdge(IntPtr ignoreSelfHwnd, Rectangle edgeBand)
    {
        bool overlaps = false;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == ignoreSelfHwnd || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
            if ((ex & (0x00000080L | 0x08000000L)) != 0) return true;
            string cls = GetClassNameStr(hwnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            string proc = pid != 0 ? QueryProcessNameFast(pid) : "";
            if (proc.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase)) return true;
            if (DwmGetWindowAttribute(hwnd, 9, out RECT rc, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(hwnd, out rc)) return true;
            var wr = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            if (wr.Width < 120 || wr.Height < 80) return true;
            if (wr.IntersectsWith(edgeBand)) { overlaps = true; return false; }
            return true;
        }, IntPtr.Zero);
        return overlaps;
    }

    public static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec < 1024) return $"{bytesPerSec:0} B/s";
        if (bytesPerSec < 1024 * 1024) return $"{bytesPerSec / 1024.0:0.#} KB/s";
        return $"{bytesPerSec / (1024.0 * 1024.0):0.0} MB/s";
    }

    public void Dispose()
    {
        ReleaseAudio();
        if (_pdhQuery != IntPtr.Zero) { try { PdhCloseQuery(_pdhQuery); } catch { } _pdhQuery = IntPtr.Zero; }
        foreach (var (_, pair) in _artCache) { pair.thumb.Dispose(); pair.blur.Dispose(); }
        _artCache.Clear();
        SafeRelease(ref _smtcManager);
        if (_roInited) { try { RoUninitialize(); } catch { } _roInited = false; }
    }

    private static string QueryProcessNameFast(uint pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var buf = new char[260];
            uint len = (uint)buf.Length;
            if (QueryFullProcessImageName(h, 0, buf, ref len) && len > 0)
                return Path.GetFileNameWithoutExtension(new string(buf, 0, (int)len));
        }
        catch { }
        finally { CloseHandle(h); }
        return "";
    }

    private static string GetClassNameStr(IntPtr hwnd) { var sb = new StringBuilder(64); GetClassNameW(hwnd, sb, sb.Capacity); return sb.ToString(); }
    private static string GetWindowTitleStr(IntPtr hwnd) { int n = GetWindowTextLengthW(hwnd); if (n <= 0) return ""; var sb = new StringBuilder(Math.Min(n + 1, 140)); GetWindowTextW(hwnd, sb, sb.Capacity); return sb.ToString(); }
    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;
    private static IntPtr* Vtbl(IntPtr obj) => *(IntPtr**)obj;
    private static void SafeRelease(ref IntPtr ptr) { if (ptr == IntPtr.Zero) return; try { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(ptr)[2])(ptr); } catch { } ptr = IntPtr.Zero; }

    private static IntPtr RequestSmtcManager()
    {
        Guid iidStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
        const string cls = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
        if (WindowsCreateString(cls, (uint)cls.Length, out IntPtr hCls) != 0) return IntPtr.Zero;
        IntPtr factory = IntPtr.Zero, asyncOp = IntPtr.Zero;
        try
        {
            if (RoGetActivationFactory(hCls, in iidStatics, out factory) != 0 || factory == IntPtr.Zero) return IntPtr.Zero;
            var req = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(factory)[6];
            if (req(factory, &asyncOp) != 0 || asyncOp == IntPtr.Zero) return IntPtr.Zero;
            return WaitAndGetPtr(asyncOp, 8);
        }
        finally { SafeRelease(ref asyncOp); SafeRelease(ref factory); WindowsDeleteString(hCls); }
    }

    private static void WaitAsyncCompleted(IntPtr asyncOp)
    {
        Guid iidInfo = new("00000036-0000-0000-C000-000000000046");
        var qi = (delegate* unmanaged[Stdcall]<IntPtr, in Guid, out IntPtr, int>)Vtbl(asyncOp)[0];
        if (qi(asyncOp, in iidInfo, out IntPtr info) != 0 || info == IntPtr.Zero) return;
        try
        {
            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(info)[7];
            long deadline = Environment.TickCount64 + 600;
            while (Environment.TickCount64 < deadline)
            {
                int st = 0;
                if (getStatus(info, &st) != 0 || st != 0) return;
                Thread.Sleep(5);
            }
        }
        finally { SafeRelease(ref info); }
    }

    private static IntPtr WaitAndGetPtr(IntPtr asyncOp, int getResultsSlot)
    {
        Guid iidInfo = new("00000036-0000-0000-C000-000000000046");
        var qi = (delegate* unmanaged[Stdcall]<IntPtr, in Guid, out IntPtr, int>)Vtbl(asyncOp)[0];
        if (qi(asyncOp, in iidInfo, out IntPtr info) != 0 || info == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(info)[7];
            long deadline = Environment.TickCount64 + 600;
            while (Environment.TickCount64 < deadline)
            {
                int st = 0;
                if (getStatus(info, &st) != 0) return IntPtr.Zero;
                if (st == 1)
                {
                    IntPtr res = IntPtr.Zero;
                    var getRes = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(asyncOp)[getResultsSlot];
                    return getRes(asyncOp, &res) == 0 ? res : IntPtr.Zero;
                }
                if (st != 0) return IntPtr.Zero;
                Thread.Sleep(5);
            }
            return IntPtr.Zero;
        }
        finally { SafeRelease(ref info); }
    }

    private static string HStringToManaged(IntPtr hs)
    {
        IntPtr buf = WindowsGetStringRawBuffer(hs, out uint len);
        return buf == IntPtr.Zero || len == 0 ? "" : Marshal.PtrToStringUni(buf, (int)len) ?? "";
    }

    [StructLayout(LayoutKind.Sequential)] private struct FILETIME { public uint dwLowDateTime, dwHighDateTime; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }
    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double doubleValue; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM { public IntPtr szName; public PDH_FMT_COUNTERVALUE FmtValue; }

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator  = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr hObject);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr hQuery);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat, out uint lpdwType, out PDH_FMT_COUNTERVALUE pValue);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, IntPtr ItemBuffer);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr hQuery);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
    [DllImport("combase.dll")] private static extern int RoInitialize(int initType);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}
