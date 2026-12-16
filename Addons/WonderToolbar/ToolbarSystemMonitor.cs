using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace WonderToolbarAddon;

internal sealed class ToolbarTelemetrySnapshot
{
    public string UserName { get; set; } = Environment.UserName;
    public int CpuPct { get; set; }
    public int RamPct { get; set; }
    public double RamUsedGb { get; set; }
    public double RamTotalGb { get; set; }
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
    public string MediaTitle { get; set; } = "";
    public string MediaArtist { get; set; } = "";
    public bool MediaPlaying { get; set; }

    // Fixed-size ring history for live performance sparkline graphs (zero allocations)
    public const int HistoryLen = 32;
    public readonly byte[] CpuHistory = new byte[HistoryLen];
    public readonly byte[] RamHistory = new byte[HistoryLen];
    public int HistoryHead;
    public int HistoryCount;

    public void PushHistory(int cpu, int ram)
    {
        CpuHistory[HistoryHead] = (byte)Math.Clamp(cpu, 0, 100);
        RamHistory[HistoryHead] = (byte)Math.Clamp(ram, 0, 100);
        HistoryHead = (HistoryHead + 1) % HistoryLen;
        if (HistoryCount < HistoryLen) HistoryCount++;
    }
}

/// <summary>
/// Zero-WMI, low-overhead Windows telemetry &amp; quick-action bridge for Fancy Toolbar.
/// Uses direct Win32 APIs (GetSystemTimes, GlobalMemoryStatusEx, GetSystemPowerStatus,
/// NetworkInterface, and CoreAudio IAudioEndpointVolume).
/// </summary>
internal sealed unsafe class ToolbarSystemMonitor : IDisposable
{
    private ulong _prevIdle, _prevKernel, _prevUser;
    private bool _hasCpuPrev;

    private long _prevNetDown, _prevNetUp;
    private long _prevNetTick;
    private bool _hasNetPrev;

    private IMMDeviceEnumerator? _audioEnum;
    private IMMDevice? _audioDev;
    private IAudioEndpointVolume? _audioVol;
    private long _lastAudioInitTick;

    // Optional lightweight WinRT SMTC session manager (only initialized when ShowMediaPill is enabled)
    private IntPtr _smtcManager;
    private bool _roInited;

    public ToolbarTelemetrySnapshot Current { get; } = new();

    public void Refresh(bool wantCpu, bool wantRam, bool wantNetSpeed, bool wantNetStatus, bool wantBattery, bool wantVolume, bool wantActiveApp, bool wantMedia)
    {
        if (wantCpu) SampleCpu();
        if (wantRam) SampleRam();
        if (wantCpu || wantRam) Current.PushHistory(Current.CpuPct, Current.RamPct);
        if (wantNetStatus || wantNetSpeed) SampleNetwork(wantNetSpeed);
        if (wantBattery) SampleBattery();
        if (wantVolume) SampleVolume();
        if (wantActiveApp) SampleActiveApp();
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
        _prevIdle = idle;
        _prevKernel = kern;
        _prevUser = user;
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
                _prevNetDown = totalRx;
                _prevNetUp = totalTx;
                _prevNetTick = now;
                _hasNetPrev = true;
            }
        }
        catch { }
    }

    private void EnsureAudioEndpoint()
    {
        if (_audioVol != null) return;
        long now = Environment.TickCount64;
        if (now - _lastAudioInitTick < 3000) return;
        _lastAudioInitTick = now;

        ReleaseAudio();
        try
        {
            _audioEnum = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (_audioEnum.GetDefaultAudioEndpoint(0 /* eRender */, 0 /* eConsole */, out _audioDev) == 0 && _audioDev != null)
            {
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                if (_audioDev.Activate(ref iid, 0x17, IntPtr.Zero, out object volObj) == 0)
                    _audioVol = (IAudioEndpointVolume)volObj;
            }
        }
        catch { ReleaseAudio(); }
    }

    private void ReleaseAudio()
    {
        if (_audioVol != null) { try { Marshal.ReleaseComObject(_audioVol); } catch { } _audioVol = null; }
        if (_audioDev != null) { try { Marshal.ReleaseComObject(_audioDev); } catch { } _audioDev = null; }
        if (_audioEnum != null) { try { Marshal.ReleaseComObject(_audioEnum); } catch { } _audioEnum = null; }
    }

    private void SampleVolume()
    {
        EnsureAudioEndpoint();
        if (_audioVol == null) return;
        try
        {
            if (_audioVol.GetMasterVolumeLevelScalar(out float level) == 0 &&
                _audioVol.GetMute(out bool muted) == 0)
            {
                Current.VolumePct = Math.Clamp((int)MathF.Round(level * 100f), 0, 100);
                Current.IsMuted = muted;
            }
            else
            {
                ReleaseAudio(); // Default output device changed; re-acquire next tick
            }
        }
        catch { ReleaseAudio(); }
    }

    public void SetVolumePct(int pct)
    {
        EnsureAudioEndpoint();
        if (_audioVol == null) return;
        try
        {
            int clamped = Math.Clamp(pct, 0, 100);
            _audioVol.SetMasterVolumeLevelScalar(clamped / 100f, Guid.Empty);
            if (clamped > 0) _audioVol.SetMute(false, Guid.Empty);
            Current.VolumePct = clamped;
            Current.IsMuted = clamped == 0;
        }
        catch { ReleaseAudio(); }
    }

    public void AdjustVolume(int deltaPct)
    {
        EnsureAudioEndpoint();
        if (_audioVol == null) return;
        try
        {
            if (_audioVol.GetMasterVolumeLevelScalar(out float cur) == 0)
            {
                float next = Math.Clamp(cur + deltaPct / 100f, 0f, 1f);
                _audioVol.SetMasterVolumeLevelScalar(next, Guid.Empty);
                if (next > 0.01f) _audioVol.SetMute(false, Guid.Empty);
                Current.VolumePct = Math.Clamp((int)MathF.Round(next * 100f), 0, 100);
                Current.IsMuted = false;
            }
        }
        catch { ReleaseAudio(); }
    }

    public void ToggleMute()
    {
        EnsureAudioEndpoint();
        if (_audioVol == null) return;
        try
        {
            if (_audioVol.GetMute(out bool muted) == 0)
            {
                _audioVol.SetMute(!muted, Guid.Empty);
                Current.IsMuted = !muted;
            }
        }
        catch { ReleaseAudio(); }
    }

    private void SampleActiveApp()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) { Current.ActiveAppName = "Desktop"; return; }

        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0) { Current.ActiveAppName = "Desktop"; return; }

        string proc = QueryProcessNameFast(pid);
        if (string.IsNullOrEmpty(proc) ||
            proc.Equals("explorer", StringComparison.OrdinalIgnoreCase))
        {
            string cls = GetClassNameStr(fg);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd")
            {
                Current.ActiveAppName = "Desktop";
                return;
            }
            Current.ActiveAppName = "File Explorer";
            return;
        }
        if (proc.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase))
            return; // Keep previous app name when interacting with widgets

        Current.ActiveAppName = proc switch
        {
            "Code" or "code" => "VS Code",
            "chrome" => "Chrome",
            "msedge" => "Edge",
            "WindowsTerminal" => "Terminal",
            _ => char.ToUpperInvariant(proc[0]) + proc[1..]
        };
    }

    private void SampleMediaSmtc()
    {
        try
        {
            if (_smtcManager == IntPtr.Zero)
            {
                if (!_roInited)
                {
                    int hr = RoInitialize(0); // STA
                    _roInited = hr == 0 || hr == 1;
                }
                _smtcManager = RequestSmtcManager();
                if (_smtcManager == IntPtr.Zero) return;
            }

            var getCurrent = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(_smtcManager)[6];
            IntPtr session = IntPtr.Zero;
            if (getCurrent(_smtcManager, &session) != 0 || session == IntPtr.Zero)
            {
                Current.MediaTitle = "";
                Current.MediaPlaying = false;
                return;
            }

            try
            {
                var getPlayback = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(session)[9];
                IntPtr pbInfo = IntPtr.Zero;
                if (getPlayback(session, &pbInfo) == 0 && pbInfo != IntPtr.Zero)
                {
                    try
                    {
                        var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(pbInfo)[9];
                        int status = 0;
                        if (getStatus(pbInfo, &status) == 0)
                            Current.MediaPlaying = status == 4; // Playing
                    }
                    finally { SafeRelease(ref pbInfo); }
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
                                    Current.MediaTitle = HStringToManaged(hTitle);
                                    WindowsDeleteString(hTitle);
                                }
                                var getArtist = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(props)[9];
                                IntPtr hArtist = IntPtr.Zero;
                                if (getArtist(props, &hArtist) == 0 && hArtist != IntPtr.Zero)
                                {
                                    Current.MediaArtist = HStringToManaged(hArtist);
                                    WindowsDeleteString(hArtist);
                                }
                            }
                            finally { SafeRelease(ref props); }
                        }
                    }
                    finally { SafeRelease(ref asyncOp); }
                }
            }
            finally { SafeRelease(ref session); }
        }
        catch { }
    }

    public static void SendMediaPrev()
    {
        keybd_event(0xB1 /* VK_MEDIA_PREV_TRACK */, 0, 0, UIntPtr.Zero);
        keybd_event(0xB1, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendMediaPlayPause()
    {
        keybd_event(0xB3 /* VK_MEDIA_PLAY_PAUSE */, 0, 0, UIntPtr.Zero);
        keybd_event(0xB3, 0, 0x0002, UIntPtr.Zero);
    }

    public static void SendMediaNext()
    {
        keybd_event(0xB0 /* VK_MEDIA_NEXT_TRACK */, 0, 0, UIntPtr.Zero);
        keybd_event(0xB0, 0, 0x0002, UIntPtr.Zero);
    }

    public static void TriggerScreenshotSnip()
    {
        keybd_event(0x5B /* LWin */, 0, 0, UIntPtr.Zero);
        keybd_event(0x10 /* Shift */, 0, 0, UIntPtr.Zero);
        keybd_event(0x53 /* S */, 0, 0, UIntPtr.Zero);
        keybd_event(0x53, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x10, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    public static void OpenQuickSettings() => SendWinCombo(0x41 /* A */);
    public static void OpenNotificationsAndCalendar() => SendWinCombo(0x4E /* N */);

    public static void OpenBluetoothSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
    }

    public static void OpenNetworkSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:network") { UseShellExecute = true }); } catch { }
    }

    private static void SendWinCombo(byte vk)
    {
        keybd_event(0x5B /* LWin */, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    public bool IsAnyWindowOverlappingEdge(IntPtr ignoreSelfHwnd, System.Drawing.Rectangle edgeBand)
    {
        bool overlaps = false;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == ignoreSelfHwnd || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            if (DwmGetWindowAttribute(hwnd, 14 /* CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
            if ((ex & (0x00000080L | 0x08000000L)) != 0) return true;

            string cls = GetClassNameStr(hwnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            string proc = pid != 0 ? QueryProcessNameFast(pid) : "";
            if (proc.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase)) return true;

            if (DwmGetWindowAttribute(hwnd, 9 /* EXTENDED_FRAME_BOUNDS */, out RECT rc, Marshal.SizeOf<RECT>()) != 0)
            {
                if (!GetWindowRect(hwnd, out rc)) return true;
            }
            var wr = System.Drawing.Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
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
        SafeRelease(ref _smtcManager);
        if (_roInited)
        {
            try { RoUninitialize(); } catch { }
            _roInited = false;
        }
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

    private static string GetClassNameStr(IntPtr hwnd)
    {
        var sb = new StringBuilder(64);
        GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    private static IntPtr* Vtbl(IntPtr obj) => *(IntPtr**)obj;

    private static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        try { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(ptr)[2])(ptr); } catch { }
        ptr = IntPtr.Zero;
    }

    private static IntPtr RequestSmtcManager()
    {
        Guid iidStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
        const string cls = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
        if (WindowsCreateString(cls, (uint)cls.Length, out IntPtr hCls) != 0) return IntPtr.Zero;
        IntPtr factory = IntPtr.Zero, asyncOp = IntPtr.Zero;
        try
        {
            if (RoGetActivationFactory(hCls, in iidStatics, out factory) != 0 || factory == IntPtr.Zero)
                return IntPtr.Zero;
            var req = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(factory)[6];
            if (req(factory, &asyncOp) != 0 || asyncOp == IntPtr.Zero) return IntPtr.Zero;
            return WaitAndGetPtr(asyncOp, 8);
        }
        finally
        {
            SafeRelease(ref asyncOp);
            SafeRelease(ref factory);
            WindowsDeleteString(hCls);
        }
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
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumeratorCom { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr hObject);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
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
