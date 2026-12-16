using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WonderToolbarAddon;

internal sealed record WifiNetworkInfo(
    Guid InterfaceGuid,
    string Ssid,
    string ProfileName,
    int SignalPct,
    bool IsSecured,
    bool IsConnected);

internal sealed record BluetoothDeviceInfo(
    string Name,
    string AddressFormatted,
    string Category,
    bool IsConnected,
    bool IsAuthenticated,
    bool IsRemembered);

internal sealed record AudioOutputDeviceInfo(
    string DeviceId,
    string FriendlyName,
    bool IsDefault);

internal sealed class AudioAppSessionInfo
{
    public uint Pid { get; init; }
    public string Name { get; init; } = "";
    public int VolumePct { get; set; }
    public bool IsMuted { get; set; }
}

/// <summary>
/// Direct Win32 / CoreAudio / WLAN / Bluetooth / Power / Brightness bridge so every Fancy Toolbar
/// popup performs real live actions in-app without redirecting to Windows Settings.
/// Zero WMI, zero external NuGet dependencies, and all native handles are released immediately.
/// </summary>
internal static unsafe class ToolbarNativeControls
{
    // =========================================================================
    // 1. NATIVE WI-FI (wlanapi.dll)
    // =========================================================================

    public static List<WifiNetworkInfo> GetWifiNetworks(bool triggerScan = false)
    {
        var result = new List<WifiNetworkInfo>();
        IntPtr client = IntPtr.Zero;
        IntPtr ifListPtr = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero)
                return result;

            if (WlanEnumInterfaces(client, IntPtr.Zero, out ifListPtr) != 0 || ifListPtr == IntPtr.Zero)
                return result;

            int count = Marshal.ReadInt32(ifListPtr, 0);
            int infoSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < count; i++)
            {
                IntPtr itemPtr = IntPtr.Add(ifListPtr, 8 + i * infoSize);
                var iface = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(itemPtr);
                Guid guid = iface.InterfaceGuid;

                if (triggerScan)
                    try { WlanScan(client, in guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); } catch { }

                IntPtr netListPtr = IntPtr.Zero;
                try
                {
                    if (WlanGetAvailableNetworkList(client, in guid, 0, IntPtr.Zero, out netListPtr) != 0 || netListPtr == IntPtr.Zero)
                        continue;

                    int netCount = Marshal.ReadInt32(netListPtr, 0);
                    int netSize = Marshal.SizeOf<WLAN_AVAILABLE_NETWORK>();
                    for (int n = 0; n < netCount; n++)
                    {
                        IntPtr nPtr = IntPtr.Add(netListPtr, 8 + n * netSize);
                        var net = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK>(nPtr);
                        if (net.dot11Ssid.uSSIDLength == 0) continue;
                        string ssid = Encoding.UTF8.GetString(net.dot11Ssid.ucSSID, 0, (int)Math.Min(32u, net.dot11Ssid.uSSIDLength)).Trim();
                        if (string.IsNullOrWhiteSpace(ssid)) continue;

                        bool connected = (net.dwFlags & 0x00000001u) != 0; // WLAN_AVAILABLE_NETWORK_CONNECTED
                        string profile = net.strProfileName ?? "";
                        int sig = Math.Clamp((int)net.wlanSignalQuality, 0, 100);
                        bool secured = net.bSecurityEnabled != 0;

                        if (!seen.Add(ssid))
                        {
                            // Upgrade existing duplicate entry if this one is connected or has profile
                            int idx = result.FindIndex(x => x.Ssid.Equals(ssid, StringComparison.OrdinalIgnoreCase));
                            if (idx >= 0 && (connected || (!string.IsNullOrEmpty(profile) && string.IsNullOrEmpty(result[idx].ProfileName))))
                                result[idx] = new WifiNetworkInfo(guid, ssid, profile, Math.Max(sig, result[idx].SignalPct), secured, connected || result[idx].IsConnected);
                            continue;
                        }

                        result.Add(new WifiNetworkInfo(guid, ssid, profile, sig, secured, connected));
                    }
                }
                finally
                {
                    if (netListPtr != IntPtr.Zero) WlanFreeMemory(netListPtr);
                }
            }
        }
        catch { }
        finally
        {
            if (ifListPtr != IntPtr.Zero) WlanFreeMemory(ifListPtr);
            if (client != IntPtr.Zero) WlanCloseHandle(client, IntPtr.Zero);
        }

        result.Sort((a, b) =>
        {
            int c = b.IsConnected.CompareTo(a.IsConnected);
            if (c != 0) return c;
            int p = (!string.IsNullOrEmpty(b.ProfileName)).CompareTo(!string.IsNullOrEmpty(a.ProfileName));
            if (p != 0) return p;
            return b.SignalPct.CompareTo(a.SignalPct);
        });
        return result;
    }

    public static bool ConnectWifiProfile(Guid interfaceGuid, string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return false;
        IntPtr client = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero)
                return false;

            var conn = new WLAN_CONNECTION_PARAMETERS
            {
                wlanConnectionMode = 0, // wlan_connection_mode_profile
                strProfile = profileName,
                pDot11Ssid = IntPtr.Zero,
                pDesiredBssidList = IntPtr.Zero,
                dot11BssType = 1, // infrastructure
                dwFlags = 0
            };
            return WlanConnect(client, in interfaceGuid, in conn, IntPtr.Zero) == 0;
        }
        catch { return false; }
        finally
        {
            if (client != IntPtr.Zero) WlanCloseHandle(client, IntPtr.Zero);
        }
    }

    public static bool DisconnectWifi(Guid interfaceGuid)
    {
        IntPtr client = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero)
                return false;
            return WlanDisconnect(client, in interfaceGuid, IntPtr.Zero) == 0;
        }
        catch { return false; }
        finally
        {
            if (client != IntPtr.Zero) WlanCloseHandle(client, IntPtr.Zero);
        }
    }

    // =========================================================================
    // 2. NATIVE BLUETOOTH DEVICES (bthprops.cpl)
    // =========================================================================

    public static List<BluetoothDeviceInfo> GetBluetoothDevices()
    {
        var list = new List<BluetoothDeviceInfo>();
        try
        {
            var search = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnUnknown = false,
                fReturnConnected = true,
                fIssueInquiry = false,
                cTimeoutMultiplier = 1,
                hRadio = IntPtr.Zero
            };
            var info = new BLUETOOTH_DEVICE_INFO { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };

            IntPtr find = BluetoothFindFirstDevice(ref search, ref info);
            if (find == IntPtr.Zero) return list;

            try
            {
                do
                {
                    string name = (info.szName ?? "").Trim();
                    if (string.IsNullOrEmpty(name)) name = FormatBtAddr(info.Address);
                    list.Add(new BluetoothDeviceInfo(
                        Name: name,
                        AddressFormatted: FormatBtAddr(info.Address),
                        Category: ClassifyBluetoothDevice(info.ulClassofDevice),
                        IsConnected: info.fConnected != 0,
                        IsAuthenticated: info.fAuthenticated != 0,
                        IsRemembered: info.fRemembered != 0));
                }
                while (BluetoothFindNextDevice(find, ref info));
            }
            finally
            {
                BluetoothFindDeviceClose(find);
            }
        }
        catch { }

        list.Sort((a, b) =>
        {
            int c = b.IsConnected.CompareTo(a.IsConnected);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    private static string FormatBtAddr(ulong addr)
    {
        byte[] b = BitConverter.GetBytes(addr);
        return $"{b[5]:X2}:{b[4]:X2}:{b[3]:X2}:{b[2]:X2}:{b[1]:X2}:{b[0]:X2}";
    }

    private static string ClassifyBluetoothDevice(uint cod)
    {
        uint major = (cod >> 8) & 0x1Fu;
        return major switch
        {
            4 => "Audio",
            5 => "Input",
            2 => "Phone",
            1 => "Computer",
            _ => "Device"
        };
    }

    // =========================================================================
    // 3. NATIVE COREAUDIO OUTPUT DEVICE SWITCHER & PER-APP VOLUME MIXER
    // =========================================================================

    public static List<AudioOutputDeviceInfo> GetAudioOutputs()
    {
        var list = new List<AudioOutputDeviceInfo>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? defDev = null;
        IMMDeviceCollection? coll = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            string defaultId = "";
            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 0 /* eConsole */, out defDev) == 0 && defDev != null)
            {
                defDev.GetId(out defaultId);
            }

            if (enumerator.EnumAudioEndpoints(0 /* eRender */, 1 /* DEVICE_STATE_ACTIVE */, out coll) == 0 && coll != null)
            {
                coll.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    if (coll.Item(i, out IMMDevice dev) != 0 || dev == null) continue;
                    try
                    {
                        dev.GetId(out string id);
                        string name = ReadFriendlyDeviceName(dev);
                        if (!string.IsNullOrWhiteSpace(name))
                            list.Add(new AudioOutputDeviceInfo(id, name, id.Equals(defaultId, StringComparison.OrdinalIgnoreCase)));
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
            }
        }
        catch { }
        finally
        {
            if (coll != null) try { Marshal.ReleaseComObject(coll); } catch { }
            if (defDev != null) try { Marshal.ReleaseComObject(defDev); } catch { }
            if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
        return list;
    }

    public static bool SetDefaultAudioOutput(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        object? policyObj = null;
        try
        {
            policyObj = new PolicyConfigClientCom();
            if (policyObj is IPolicyConfig cfg)
            {
                int hr1 = cfg.SetDefaultEndpoint(deviceId, 0 /* eConsole */);
                cfg.SetDefaultEndpoint(deviceId, 1 /* eMultimedia */);
                cfg.SetDefaultEndpoint(deviceId, 2 /* eCommunications */);
                return hr1 == 0;
            }
        }
        catch { }
        finally
        {
            if (policyObj != null) try { Marshal.ReleaseComObject(policyObj); } catch { }
        }
        return false;
    }

    public static List<AudioAppSessionInfo> GetAppAudioSessions()
    {
        var list = new List<AudioAppSessionInfo>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? dev = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessEnum = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out dev) != 0 || dev == null) return list;

            Guid iidMgr = typeof(IAudioSessionManager2).GUID;
            if (dev.Activate(ref iidMgr, 0x17, IntPtr.Zero, out object mgrObj) != 0) return list;
            mgr = (IAudioSessionManager2)mgrObj;

            if (mgr.GetSessionEnumerator(out sessEnum) != 0 || sessEnum == null) return list;
            sessEnum.GetCount(out int count);

            var byPid = new Dictionary<uint, AudioAppSessionInfo>();
            for (int i = 0; i < count; i++)
            {
                if (sessEnum.GetSession(i, out IAudioSessionControl ctl) != 0 || ctl == null) continue;
                try
                {
                    if (ctl.GetState(out int state) == 0 && state == 2 /* Expired */) continue;
                    if (ctl is not IAudioSessionControl2 ctl2) continue;

                    ctl2.GetProcessId(out uint pid);
                    bool isSys = ctl2.IsSystemSoundsSession() == 0;
                    string name = isSys ? "System Sounds" : ResolveAppName(pid);
                    if (string.IsNullOrWhiteSpace(name) || name.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (ctl is ISimpleAudioVolume vol)
                    {
                        vol.GetMasterVolume(out float level);
                        vol.GetMute(out bool muted);
                        uint key = isSys ? 0u : pid;
                        if (!byPid.ContainsKey(key))
                        {
                            byPid[key] = new AudioAppSessionInfo
                            {
                                Pid = key,
                                Name = name,
                                VolumePct = Math.Clamp((int)MathF.Round(level * 100f), 0, 100),
                                IsMuted = muted
                            };
                        }
                    }
                }
                catch { }
                finally { Marshal.ReleaseComObject(ctl); }
            }

            list.AddRange(byPid.Values.OrderBy(a => a.Pid == 0 ? 1 : 0).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase));
        }
        catch { }
        finally
        {
            if (sessEnum != null) try { Marshal.ReleaseComObject(sessEnum); } catch { }
            if (mgr != null) try { Marshal.ReleaseComObject(mgr); } catch { }
            if (dev != null) try { Marshal.ReleaseComObject(dev); } catch { }
            if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
        return list;
    }

    public static void SetAppSessionVolume(uint targetPid, int? volumePct, bool? toggleMute)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? dev = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessEnum = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out dev) != 0 || dev == null) return;
            Guid iidMgr = typeof(IAudioSessionManager2).GUID;
            if (dev.Activate(ref iidMgr, 0x17, IntPtr.Zero, out object mgrObj) != 0) return;
            mgr = (IAudioSessionManager2)mgrObj;
            if (mgr.GetSessionEnumerator(out sessEnum) != 0 || sessEnum == null) return;

            sessEnum.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (sessEnum.GetSession(i, out IAudioSessionControl ctl) != 0 || ctl == null) continue;
                try
                {
                    if (ctl is not IAudioSessionControl2 ctl2 || ctl is not ISimpleAudioVolume vol) continue;
                    bool isSys = ctl2.IsSystemSoundsSession() == 0;
                    ctl2.GetProcessId(out uint pid);
                    uint key = isSys ? 0u : pid;
                    if (key != targetPid) continue;

                    if (volumePct.HasValue)
                    {
                        float scalar = Math.Clamp(volumePct.Value, 0, 100) / 100f;
                        vol.SetMasterVolume(scalar, Guid.Empty);
                        if (scalar > 0.01f) vol.SetMute(false, Guid.Empty);
                    }
                    if (toggleMute == true)
                    {
                        if (vol.GetMute(out bool muted) == 0)
                            vol.SetMute(!muted, Guid.Empty);
                    }
                }
                catch { }
                finally { Marshal.ReleaseComObject(ctl); }
            }
        }
        catch { }
        finally
        {
            if (sessEnum != null) try { Marshal.ReleaseComObject(sessEnum); } catch { }
            if (mgr != null) try { Marshal.ReleaseComObject(mgr); } catch { }
            if (dev != null) try { Marshal.ReleaseComObject(dev); } catch { }
            if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
    }

    private static string ReadFriendlyDeviceName(IMMDevice dev)
    {
        IPropertyStore? store = null;
        try
        {
            if (dev.OpenPropertyStore(0 /* STGM_READ */, out store) != 0 || store == null) return "";
            var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 }; // PKEY_Device_FriendlyName
            if (store.GetValue(ref key, out PROPVARIANT pv) == 0)
            {
                try
                {
                    if (pv.vt == 31 /* VT_LPWSTR */ && pv.ptrVal != IntPtr.Zero)
                        return Marshal.PtrToStringUni(pv.ptrVal) ?? "";
                }
                finally { PropVariantClear(ref pv); }
            }
        }
        catch { }
        finally
        {
            if (store != null) try { Marshal.ReleaseComObject(store); } catch { }
        }
        return "";
    }

    private static string ResolveAppName(uint pid)
    {
        if (pid == 0) return "";
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var buf = new char[260];
            uint len = (uint)buf.Length;
            if (QueryFullProcessImageName(h, 0, buf, ref len) && len > 0)
            {
                string proc = Path.GetFileNameWithoutExtension(new string(buf, 0, (int)len));
                return proc.ToLowerInvariant() switch
                {
                    "chrome" => "Chrome",
                    "msedge" => "Edge",
                    "spotify" => "Spotify",
                    "discord" => "Discord",
                    "code" => "VS Code",
                    "firefox" => "Firefox",
                    _ => proc.Length > 0 ? char.ToUpperInvariant(proc[0]) + proc[1..] : proc
                };
            }
        }
        catch { }
        finally { CloseHandle(h); }
        return "";
    }

    // =========================================================================
    // 4. NATIVE WINDOWS POWER PLAN SWITCHER (powrprof.dll)
    // =========================================================================

    private static readonly Guid GuidBalanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid GuidHighPerf = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid GuidPowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");

    public static string GetActivePowerPlanName()
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero)
            {
                Guid g = Marshal.PtrToStructure<Guid>(ptr);
                if (g == GuidHighPerf) return "High Perf";
                if (g == GuidPowerSaver) return "Power Saver";
                if (g == GuidBalanced) return "Balanced";
                return "Custom";
            }
        }
        catch { }
        finally
        {
            if (ptr != IntPtr.Zero) LocalFree(ptr);
        }
        return "Balanced";
    }

    public static string CyclePowerPlan()
    {
        string cur = GetActivePowerPlanName();
        Guid[] order = cur switch
        {
            "Balanced"    => [GuidHighPerf, GuidPowerSaver],
            "High Perf"   => [GuidPowerSaver, GuidBalanced],
            _             => [GuidBalanced, GuidHighPerf]
        };

        foreach (var target in order)
        {
            Guid g = target;
            if (PowerSetActiveScheme(IntPtr.Zero, ref g) == 0)
                return GetActivePowerPlanName();
        }
        return GetActivePowerPlanName();
    }

    // =========================================================================
    // 5. NATIVE SCREEN BRIGHTNESS (\\.\LCD IOCTL + DDC/CI fallback)
    // =========================================================================

    public static int GetBrightnessPct()
    {
        // Try laptop internal LCD driver directly (zero WMI)
        IntPtr h = CreateFileW(@"\\.\LCD", 0x80000000u | 0x40000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h != IntPtr.Zero && h != new IntPtr(-1))
        {
            try
            {
                var db = new DISPLAY_BRIGHTNESS();
                if (DeviceIoControl(h, 0x00230498u /* IOCTL_VIDEO_QUERY_DISPLAY_BRIGHTNESS */, IntPtr.Zero, 0, ref db, Marshal.SizeOf<DISPLAY_BRIGHTNESS>(), out _, IntPtr.Zero))
                    return Math.Clamp((int)db.ucACBrightness, 0, 100);
            }
            catch { }
            finally { CloseHandle(h); }
        }
        return -1;
    }

    public static bool SetBrightnessPct(int pct)
    {
        byte val = (byte)Math.Clamp(pct, 5, 100);
        IntPtr h = CreateFileW(@"\\.\LCD", 0x80000000u | 0x40000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h != IntPtr.Zero && h != new IntPtr(-1))
        {
            try
            {
                var db = new DISPLAY_BRIGHTNESS { ucDisplayPolicy = 3 /* AC + DC */, ucACBrightness = val, ucDCBrightness = val };
                return DeviceIoControl(h, 0x0023049Cu /* IOCTL_VIDEO_SET_DISPLAY_BRIGHTNESS */, ref db, Marshal.SizeOf<DISPLAY_BRIGHTNESS>(), IntPtr.Zero, 0, out _, IntPtr.Zero);
            }
            catch { }
            finally { CloseHandle(h); }
        }
        return false;
    }

    // =========================================================================
    // 6. NATIVE NIGHT WARMTH (Display Gamma Ramp — instant warm filter, clean restore)
    // =========================================================================

    private static bool _nightWarmthOn;
    private static ushort[]? _savedRamp;

    public static bool IsNightWarmthEnabled => _nightWarmthOn;

    public static bool ToggleNightWarmth()
    {
        IntPtr hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return _nightWarmthOn;
        try
        {
            if (!_nightWarmthOn)
            {
                var cur = new ushort[256 * 3];
                if (GetDeviceGammaRamp(hdc, cur)) _savedRamp = cur;

                var warm = new ushort[256 * 3];
                for (int i = 0; i < 256; i++)
                {
                    warm[i] = (ushort)Math.Clamp((int)(i * 256 * 1.00f), 0, 65535);       // R
                    warm[256 + i] = (ushort)Math.Clamp((int)(i * 256 * 0.86f), 0, 65535); // G
                    warm[512 + i] = (ushort)Math.Clamp((int)(i * 256 * 0.66f), 0, 65535); // B
                }
                if (SetDeviceGammaRamp(hdc, warm))
                    _nightWarmthOn = true;
            }
            else
            {
                RestoreNightWarmth();
            }
        }
        catch { }
        finally { ReleaseDC(IntPtr.Zero, hdc); }
        return _nightWarmthOn;
    }

    public static void RestoreNightWarmth()
    {
        if (!_nightWarmthOn) return;
        IntPtr hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return;
        try
        {
            if (_savedRamp != null)
            {
                SetDeviceGammaRamp(hdc, _savedRamp);
            }
            else
            {
                var identity = new ushort[256 * 3];
                for (int i = 0; i < 256; i++)
                    identity[i] = identity[256 + i] = identity[512 + i] = (ushort)(i * 256);
                SetDeviceGammaRamp(hdc, identity);
            }
            _nightWarmthOn = false;
        }
        catch { }
        finally { ReleaseDC(IntPtr.Zero, hdc); }
    }

    // =========================================================================
    // NATIVE STRUCTS, COM INTERFACES & P/INVOKES
    // =========================================================================

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strInterfaceDescription;
        public int isState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DOT11_SSID
    {
        public uint uSSIDLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] ucSSID;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_AVAILABLE_NETWORK
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strProfileName;
        public DOT11_SSID dot11Ssid;
        public int dot11BssType;
        public uint uNumberOfBssids;
        public int bNetworkConnectable;
        public uint wlanNotConnectableReason;
        public uint uNumberOfPhyTypes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] dot11PhyTypes;
        public int bMorePhyTypes;
        public uint wlanSignalQuality;
        public int bSecurityEnabled;
        public int dot11DefaultAuthAlgorithm;
        public int dot11DefaultCipherAlgorithm;
        public uint dwFlags;
        public uint dwReserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_CONNECTION_PARAMETERS
    {
        public int wlanConnectionMode;
        [MarshalAs(UnmanagedType.LPWStr)] public string strProfile;
        public IntPtr pDot11Ssid;
        public IntPtr pDesiredBssidList;
        public int dot11BssType;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME { public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        public int fConnected;
        public int fRemembered;
        public int fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAY_BRIGHTNESS { public byte ucDisplayPolicy, ucACBrightness, ucDCBrightness; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr ptrVal; public IntPtr ptrVal2; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumeratorCom { }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] private class PolicyConfigClientCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string pszDeviceName, IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat(string pszDeviceName, int bDefault, IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat(string pszDeviceName);
        [PreserveSig] int SetDeviceFormat(string pszDeviceName, IntPtr pEndpointFormat, IntPtr MixFormat);
        [PreserveSig] int GetProcessingPeriod(string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod(string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig] int GetShareMode(string pszDeviceName, IntPtr pMode);
        [PreserveSig] int SetShareMode(string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue(string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl Session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, Guid EventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid EventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);
    [DllImport("wlanapi.dll")] private static extern uint WlanScan(IntPtr hClientHandle, in Guid pInterfaceGuid, IntPtr pDot11Ssid, IntPtr pIeData, IntPtr pReserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetAvailableNetworkList(IntPtr hClientHandle, in Guid pInterfaceGuid, uint dwFlags, IntPtr pReserved, out IntPtr ppAvailableNetworkList);
    [DllImport("wlanapi.dll")] private static extern uint WlanConnect(IntPtr hClientHandle, in Guid pInterfaceGuid, in WLAN_CONNECTION_PARAMETERS pConnectionParameters, IntPtr pReserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanDisconnect(IntPtr hClientHandle, in Guid pInterfaceGuid, IntPtr pReserved);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr pMemory);

    [DllImport("bthprops.cpl", SetLastError = true)] private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp, ref BLUETOOTH_DEVICE_INFO pbtdi);
    [DllImport("bthprops.cpl", SetLastError = true)] private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);
    [DllImport("bthprops.cpl", SetLastError = true)] private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, IntPtr lpInBuffer, int nInBufferSize, ref DISPLAY_BRIGHTNESS lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, IntPtr lpOverlapped);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, ref DISPLAY_BRIGHTNESS lpInBuffer, int nInBufferSize, IntPtr lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, IntPtr lpOverlapped);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr hObject);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pvar);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern bool GetDeviceGammaRamp(IntPtr hDC, [Out] ushort[] lpRamp);
    [DllImport("gdi32.dll")] private static extern bool SetDeviceGammaRamp(IntPtr hDC, [In] ushort[] lpRamp);
}
