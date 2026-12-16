using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace WonderToolbarAddon;

internal sealed record WifiNetworkInfo(
    Guid InterfaceGuid,
    string Ssid,
    string ProfileName,
    int SignalPct,
    string Band,
    bool IsSecured,
    bool IsConnected);

internal sealed record BluetoothDeviceInfo(
    ulong RawAddress,
    string Name,
    string AddressFormatted,
    string Category,
    int BatteryPct, // -1 if unavailable
    bool IsConnected,
    bool IsAuthenticated,
    bool IsRemembered);

internal sealed record AudioDeviceInfo(
    string DeviceId,
    string FriendlyName,
    bool IsDefault,
    bool IsInput);

internal sealed class AudioAppSessionInfo
{
    public uint Pid { get; init; }
    public string Name { get; init; } = "";
    public string ExePath { get; init; } = "";
    public int VolumePct { get; set; }
    public bool IsMuted { get; set; }
}

internal sealed record VirtualDesktopState(int ActiveIndex, List<string> Names);
internal sealed record KeyboardLayoutEntry(IntPtr Hkl, string ShortCode, string DisplayName, bool IsActive);
internal sealed record UserFileEntry(string Name, string FullPath, DateTime Modified, bool IsDirectory);

/// <summary>
/// Comprehensive native Win32 / CoreAudio / WLAN / Bluetooth / SetupAPI / VirtualDesktop / Keyboard /
/// Power / Brightness bridge powering every Fancy Toolbar module directly in-app with zero WMI.
/// </summary>
internal static unsafe class ToolbarNativeControls
{
    private static readonly Dictionary<string, Bitmap> _appIconCache = new(StringComparer.OrdinalIgnoreCase);
    private static Bitmap? _cachedUserAvatar;
    private static bool _userAvatarTried;

    // =========================================================================
    // 1. NATIVE WI-FI: SCAN, 2.4G/5G/6G BANDS, RADIO TOGGLE, & PASSWORD CONNECT
    // =========================================================================

    public static (List<WifiNetworkInfo> Networks, Guid PrimaryIface, bool RadioOn) GetWifiState(bool triggerScan = false)
    {
        var result = new List<WifiNetworkInfo>();
        Guid primaryIface = Guid.Empty;
        bool radioOn = true;
        IntPtr client = IntPtr.Zero;
        IntPtr ifListPtr = IntPtr.Zero;

        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero)
                return (result, primaryIface, false);
            if (WlanEnumInterfaces(client, IntPtr.Zero, out ifListPtr) != 0 || ifListPtr == IntPtr.Zero)
                return (result, primaryIface, false);

            int count = Marshal.ReadInt32(ifListPtr, 0);
            int infoSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < count; i++)
            {
                var iface = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(IntPtr.Add(ifListPtr, 8 + i * infoSize));
                Guid guid = iface.InterfaceGuid;
                if (primaryIface == Guid.Empty)
                {
                    primaryIface = guid;
                    radioOn = QueryWifiRadioOn(client, guid);
                }

                if (triggerScan && radioOn)
                    try { WlanScan(client, in guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); } catch { }

                var bandBySsid = QuerySsidBands(client, guid);

                IntPtr netListPtr = IntPtr.Zero;
                try
                {
                    if (WlanGetAvailableNetworkList(client, in guid, 0, IntPtr.Zero, out netListPtr) != 0 || netListPtr == IntPtr.Zero)
                        continue;

                    int netCount = Marshal.ReadInt32(netListPtr, 0);
                    int netSize = Marshal.SizeOf<WLAN_AVAILABLE_NETWORK>();
                    for (int n = 0; n < netCount; n++)
                    {
                        var net = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK>(IntPtr.Add(netListPtr, 8 + n * netSize));
                        if (net.dot11Ssid.uSSIDLength == 0) continue;
                        string ssid = Encoding.UTF8.GetString(net.dot11Ssid.ucSSID, 0, (int)Math.Min(32u, net.dot11Ssid.uSSIDLength)).Trim();
                        if (string.IsNullOrWhiteSpace(ssid)) continue;

                        bool connected = (net.dwFlags & 0x00000001u) != 0;
                        string profile = net.strProfileName ?? "";
                        int sig = Math.Clamp((int)net.wlanSignalQuality, 0, 100);
                        bool secured = net.bSecurityEnabled != 0;
                        string band = bandBySsid.TryGetValue(ssid, out var b) ? b : "";

                        if (!seen.Add(ssid))
                        {
                            int idx = result.FindIndex(x => x.Ssid.Equals(ssid, StringComparison.OrdinalIgnoreCase));
                            if (idx >= 0 && (connected || (!string.IsNullOrEmpty(profile) && string.IsNullOrEmpty(result[idx].ProfileName))))
                                result[idx] = new WifiNetworkInfo(guid, ssid, profile, Math.Max(sig, result[idx].SignalPct), string.IsNullOrEmpty(band) ? result[idx].Band : band, secured, connected || result[idx].IsConnected);
                            continue;
                        }
                        result.Add(new WifiNetworkInfo(guid, ssid, profile, sig, band, secured, connected));
                    }
                }
                finally { if (netListPtr != IntPtr.Zero) WlanFreeMemory(netListPtr); }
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
        return (result, primaryIface, radioOn);
    }

    private static bool QueryWifiRadioOn(IntPtr client, Guid guid)
    {
        IntPtr dataPtr = IntPtr.Zero;
        try
        {
            if (WlanQueryInterface(client, in guid, 8 /* wlan_intf_opcode_radio_state */, IntPtr.Zero, out _, out dataPtr, out _) == 0 && dataPtr != IntPtr.Zero)
            {
                int numPhys = Marshal.ReadInt32(dataPtr, 0);
                if (numPhys > 0)
                {
                    // WLAN_PHY_RADIO_STATE starts at offset 4: dwPhyIndex(4), dot11SoftwareRadioState(4), dot11HardwareRadioState(4)
                    int sw = Marshal.ReadInt32(dataPtr, 8);
                    int hw = Marshal.ReadInt32(dataPtr, 12);
                    return sw == 1 && hw == 1; // dot11_radio_state_on = 1
                }
            }
        }
        catch { }
        finally { if (dataPtr != IntPtr.Zero) WlanFreeMemory(dataPtr); }
        return true;
    }

    public static bool SetWifiRadioState(Guid guid, bool turnOn)
    {
        if (guid == Guid.Empty) return false;
        IntPtr client = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero) return false;
            var state = new WLAN_PHY_RADIO_STATE
            {
                dwPhyIndex = 0,
                dot11SoftwareRadioState = turnOn ? 1 : 2, // 1=on, 2=off
                dot11HardwareRadioState = 0
            };
            int sz = Marshal.SizeOf<WLAN_PHY_RADIO_STATE>();
            IntPtr ptr = Marshal.AllocHGlobal(sz);
            try
            {
                Marshal.StructureToPtr(state, ptr, false);
                return WlanSetInterface(client, in guid, 8 /* wlan_intf_opcode_radio_state */, (uint)sz, ptr, IntPtr.Zero) == 0;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch { return false; }
        finally { if (client != IntPtr.Zero) WlanCloseHandle(client, IntPtr.Zero); }
    }

    private static Dictionary<string, string> QuerySsidBands(IntPtr client, Guid guid)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        IntPtr bssPtr = IntPtr.Zero;
        try
        {
            if (WlanGetNetworkBssList(client, in guid, IntPtr.Zero, 1, false, IntPtr.Zero, out bssPtr) != 0 || bssPtr == IntPtr.Zero)
                return map;

            // WLAN_BSS_LIST: dwTotalSize(4), dwNumberOfItems(4), wlanBssEntries[1]
            int count = Marshal.ReadInt32(bssPtr, 4);
            int entrySize = Marshal.SizeOf<WLAN_BSS_ENTRY>();
            for (int i = 0; i < count; i++)
            {
                var entry = Marshal.PtrToStructure<WLAN_BSS_ENTRY>(IntPtr.Add(bssPtr, 8 + i * entrySize));
                if (entry.dot11Ssid.uSSIDLength == 0) continue;
                string ssid = Encoding.UTF8.GetString(entry.dot11Ssid.ucSSID, 0, (int)Math.Min(32u, entry.dot11Ssid.uSSIDLength)).Trim();
                if (string.IsNullOrWhiteSpace(ssid)) continue;
                string band = entry.ulChCenterFrequency >= 5900000 ? "6G"
                            : entry.ulChCenterFrequency >= 4900000 ? "5G" : "2.4G";
                if (!map.ContainsKey(ssid) || band == "5G" || band == "6G")
                    map[ssid] = band;
            }
        }
        catch { }
        finally { if (bssPtr != IntPtr.Zero) WlanFreeMemory(bssPtr); }
        return map;
    }

    public static bool ConnectWifiProfile(Guid interfaceGuid, string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return false;
        IntPtr client = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero) return false;
            var conn = new WLAN_CONNECTION_PARAMETERS { wlanConnectionMode = 0, strProfile = profileName, dot11BssType = 1 };
            return WlanConnect(client, in interfaceGuid, in conn, IntPtr.Zero) == 0;
        }
        catch { return false; }
        finally { if (client != IntPtr.Zero) WlanCloseHandle(client, IntPtr.Zero); }
    }

    public static bool ConnectWifiWithPassword(Guid interfaceGuid, string ssid, string password, bool isSecured)
    {
        if (interfaceGuid == Guid.Empty || string.IsNullOrWhiteSpace(ssid)) return false;
        IntPtr client = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero) return false;

            string escSsid = SecurityElement.Escape(ssid) ?? ssid;
            string escPass = SecurityElement.Escape(password) ?? password;
            string xml = isSecured
                ? $"""
                  <?xml version="1.0"?>
                  <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
                    <name>{escSsid}</name>
                    <SSIDConfig><SSID><name>{escSsid}</name></SSID></SSIDConfig>
                    <connectionType>ESS</connectionType>
                    <connectionMode>auto</connectionMode>
                    <MSM><security>
                      <authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption>
                      <sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{escPass}</keyMaterial></sharedKey>
                    </security></MSM>
                  </WLANProfile>
                  """
                : $"""
                  <?xml version="1.0"?>
                  <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
                    <name>{escSsid}</name>
                    <SSIDConfig><SSID><name>{escSsid}</name></SSID></SSIDConfig>
                    <connectionType>ESS</connectionType>
                    <connectionMode>manual</connectionMode>
                    <MSM><security><authEncryption><authentication>open</authentication><encryption>none</encryption><useOneX>false</useOneX></authEncryption></security></MSM>
                  </WLANProfile>
                  """;

            uint setRes = WlanSetProfile(client, in interfaceGuid, 0, xml, null, true, IntPtr.Zero, out _);
            if (setRes != 0) return false;
            var conn = new WLAN_CONNECTION_PARAMETERS { wlanConnectionMode = 0, strProfile = ssid, dot11BssType = 1 };
            return WlanConnect(client, in interfaceGuid, in conn, IntPtr.Zero) == 0;
        }
        catch { return false; }
        finally { if (client != IntPtr.Zero) WlanCloseHandle(client, IntPtr.Zero); }
    }

    public static bool DisconnectWifi(Guid interfaceGuid)
    {
        IntPtr client = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero) return false;
            return WlanDisconnect(client, in interfaceGuid, IntPtr.Zero) == 0;
        }
        catch { return false; }
        finally { if (client != IntPtr.Zero) WlanCloseHandle(client, IntPtr.Zero); }
    }

    // =========================================================================
    // 2. NATIVE BLUETOOTH: DEVICES, LIVE BATTERY %, CONNECT/DISCONNECT, RADIO
    // =========================================================================

    public static List<BluetoothDeviceInfo> GetBluetoothDevices()
    {
        var list = new List<BluetoothDeviceInfo>();
        var batteries = QueryBluetoothBatteriesByMac();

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
                    string addrFmt = FormatBtAddr(info.Address);
                    string addrClean = addrFmt.Replace(":", "");
                    if (string.IsNullOrEmpty(name)) name = addrFmt;
                    int bat = batteries.TryGetValue(addrClean, out int bp) ? bp : -1;

                    list.Add(new BluetoothDeviceInfo(
                        RawAddress: info.Address,
                        Name: name,
                        AddressFormatted: addrFmt,
                        Category: ClassifyBluetoothDevice(info.ulClassofDevice),
                        BatteryPct: bat,
                        IsConnected: info.fConnected != 0,
                        IsAuthenticated: info.fAuthenticated != 0,
                        IsRemembered: info.fRemembered != 0));
                }
                while (BluetoothFindNextDevice(find, ref info));
            }
            finally { BluetoothFindDeviceClose(find); }
        }
        catch { }

        list.Sort((a, b) =>
        {
            int c = b.IsConnected.CompareTo(a.IsConnected);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    /// <summary>Reads DEVPKEY_Bluetooth_Battery ({104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2) from PnP Bluetooth nodes (zero WMI).</summary>
    private static Dictionary<string, int> QueryBluetoothBatteriesByMac()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        Guid guidBth = new("e0cbf06c-cd8b-4647-bb8a-263b43f0f974"); // GUID_DEVCLASS_BLUETOOTH
        IntPtr hDevInfo = SetupDiGetClassDevsW(ref guidBth, null, IntPtr.Zero, 0x00000002 /* DIGCF_PRESENT */);
        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1)) return map;

        try
        {
            var devData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            var pkeyBat = new DEVPROPKEY { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };
            byte[] buf = new byte[4];
            var idBuf = new char[512];

            for (uint idx = 0; SetupDiEnumDeviceInfo(hDevInfo, idx, ref devData); idx++)
            {
                if (!SetupDiGetDevicePropertyW(hDevInfo, ref devData, ref pkeyBat, out uint propType, buf, (uint)buf.Length, out uint req, 0))
                    continue;
                if (req == 0) continue;
                int pct = buf[0];
                if (pct < 0 || pct > 100) continue;

                if (SetupDiGetDeviceInstanceIdW(hDevInfo, ref devData, idBuf, (uint)idBuf.Length, out _))
                {
                    string inst = new string(idBuf).TrimEnd('\0');
                    // Extract 12-hex MAC from BTHENUM\DEV_3333223856BD\... or ...&3333223856BD
                    foreach (string seg in inst.Split('\\', '_', '&'))
                    {
                        if (seg.Length == 12 && seg.All(Uri.IsHexDigit))
                            map[seg.ToUpperInvariant()] = pct;
                    }
                }
            }
        }
        catch { }
        finally { SetupDiDestroyDeviceInfoList(hDevInfo); }
        return map;
    }

    public static bool ToggleBluetoothAudioConnection(ulong rawAddress, bool connect)
    {
        try
        {
            var info = new BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>(),
                Address = rawAddress
            };
            Guid a2dpSink = new("0000110B-0000-1000-8000-00805F9B34FB");
            Guid handsFree = new("0000111E-0000-1000-8000-00805F9B34FB");
            uint flags = connect ? 1u /* BLUETOOTH_SERVICE_ENABLE */ : 0u /* BLUETOOTH_SERVICE_DISABLE */;
            uint r1 = BluetoothSetServiceState(IntPtr.Zero, ref info, ref a2dpSink, flags);
            uint r2 = BluetoothSetServiceState(IntPtr.Zero, ref info, ref handsFree, flags);
            return r1 == 0 || r2 == 0;
        }
        catch { return false; }
    }

    public static bool IsBluetoothRadioPresent()
    {
        var p = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
        IntPtr find = BluetoothFindFirstRadio(ref p, out IntPtr hRadio);
        if (find == IntPtr.Zero) return false;
        if (hRadio != IntPtr.Zero) CloseHandle(hRadio);
        BluetoothFindRadioClose(find);
        return true;
    }

    private static string FormatBtAddr(ulong addr)
    {
        byte[] b = BitConverter.GetBytes(addr);
        return $"{b[5]:X2}:{b[4]:X2}:{b[3]:X2}:{b[2]:X2}:{b[1]:X2}:{b[0]:X2}";
    }

    private static string ClassifyBluetoothDevice(uint cod) => ((cod >> 8) & 0x1Fu) switch
    {
        4 => "Audio",
        5 => "Input",
        2 => "Phone",
        1 => "Computer",
        _ => "Device"
    };

    // =========================================================================
    // 3. COREAUDIO OUTPUT + INPUT (MIC) DEVICES & PER-APP MIXER WITH APP ICONS
    // =========================================================================

    public static List<AudioDeviceInfo> GetAudioDevices(bool inputs)
    {
        var list = new List<AudioDeviceInfo>();
        int dataFlow = inputs ? 1 /* eCapture */ : 0 /* eRender */;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? defDev = null;
        IMMDeviceCollection? coll = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            string defaultId = "";
            if (enumerator.GetDefaultAudioEndpoint(dataFlow, 0, out defDev) == 0 && defDev != null)
                defDev.GetId(out defaultId);

            if (enumerator.EnumAudioEndpoints(dataFlow, 1 /* ACTIVE */, out coll) == 0 && coll != null)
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
                            list.Add(new AudioDeviceInfo(id, name, id.Equals(defaultId, StringComparison.OrdinalIgnoreCase), inputs));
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

    public static bool SetDefaultAudioDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        object? policyObj = null;
        try
        {
            policyObj = new PolicyConfigClientCom();
            if (policyObj is IPolicyConfig cfg)
            {
                int hr = cfg.SetDefaultEndpoint(deviceId, 0);
                cfg.SetDefaultEndpoint(deviceId, 1);
                cfg.SetDefaultEndpoint(deviceId, 2);
                return hr == 0;
            }
        }
        catch { }
        finally { if (policyObj != null) try { Marshal.ReleaseComObject(policyObj); } catch { } }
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
                    if (ctl.GetState(out int state) == 0 && state == 2) continue;
                    if (ctl is not IAudioSessionControl2 ctl2) continue;
                    ctl2.GetProcessId(out uint pid);
                    bool isSys = ctl2.IsSystemSoundsSession() == 0;
                    var (name, exe) = isSys ? ("System Sounds", "") : ResolveAppInfo(pid);
                    if (string.IsNullOrWhiteSpace(name) || name.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase)) continue;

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
                                ExePath = exe,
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

    public static Bitmap? GetSmallAppIcon(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return null;
        if (_appIconCache.TryGetValue(exePath, out var cached)) return cached;
        try
        {
            using var ico = Icon.ExtractAssociatedIcon(exePath);
            if (ico == null) return null;
            var bmp = new Bitmap(20, 20, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.DrawIcon(ico, new Rectangle(0, 0, 20, 20));
            if (_appIconCache.Count > 32)
            {
                var k = _appIconCache.Keys.First();
                _appIconCache[k].Dispose();
                _appIconCache.Remove(k);
            }
            _appIconCache[exePath] = bmp;
            return bmp;
        }
        catch { return null; }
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
                    if ((isSys ? 0u : pid) != targetPid) continue;
                    if (volumePct.HasValue)
                    {
                        float scalar = Math.Clamp(volumePct.Value, 0, 100) / 100f;
                        vol.SetMasterVolume(scalar, Guid.Empty);
                        if (scalar > 0.01f) vol.SetMute(false, Guid.Empty);
                    }
                    if (toggleMute == true && vol.GetMute(out bool muted) == 0)
                        vol.SetMute(!muted, Guid.Empty);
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

    // =========================================================================
    // 4. VIRTUAL DESKTOPS (WORKSPACES) & KEYBOARD LAYOUT SELECTOR
    // =========================================================================

    public static VirtualDesktopState GetVirtualDesktops()
    {
        var names = new List<string>();
        int activeIdx = 0;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops");
            if (key?.GetValue("VirtualDesktopIDs") is byte[] ids && ids.Length >= 16)
            {
                byte[]? curBytes = key.GetValue("CurrentVirtualDesktop") as byte[];
                Guid curGuid = curBytes is { Length: 16 } ? new Guid(curBytes) : Guid.Empty;
                int count = ids.Length / 16;

                for (int i = 0; i < count; i++)
                {
                    var g = new Guid(ids.AsSpan(i * 16, 16));
                    if (g == curGuid) activeIdx = i;
                    string? customName = null;
                    try
                    {
                        using var dKey = key.OpenSubKey($@"Desktops\{{{g}}}");
                        customName = dKey?.GetValue("Name") as string;
                    }
                    catch { }
                    names.Add(string.IsNullOrWhiteSpace(customName) ? $"Desktop {i + 1}" : customName);
                }
            }
        }
        catch { }

        if (names.Count == 0) names.Add("Desktop 1");
        return new VirtualDesktopState(Math.Clamp(activeIdx, 0, names.Count - 1), names);
    }

    public static void SwitchVirtualDesktop(int currentIndex, int targetIndex)
    {
        int diff = targetIndex - currentIndex;
        if (diff == 0) return;
        byte arrow = diff > 0 ? (byte)0x27 /* VK_RIGHT */ : (byte)0x25 /* VK_LEFT */;
        int steps = Math.Min(Math.Abs(diff), 8);
        for (int i = 0; i < steps; i++)
        {
            keybd_event(0x11 /* Ctrl */, 0, 0, UIntPtr.Zero);
            keybd_event(0x5B /* LWin */, 0, 0, UIntPtr.Zero);
            keybd_event(arrow, 0, 0, UIntPtr.Zero);
            keybd_event(arrow, 0, 0x0002, UIntPtr.Zero);
            keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
            keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
        }
    }

    public static void CreateVirtualDesktop()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(0x44 /* D */, 0, 0, UIntPtr.Zero);
        keybd_event(0x44, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
    }

    public static (string ShortCode, string FullName) GetActiveKeyboardLayout()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            uint tid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            IntPtr hkl = GetKeyboardLayout(tid);
            int langId = (int)((long)hkl & 0xFFFF);
            var ci = CultureInfo.GetCultureInfo(langId);
            string code = ci.ThreeLetterWindowsLanguageName;
            if (string.IsNullOrWhiteSpace(code) || code.Length > 3) code = ci.TwoLetterISOLanguageName.ToUpperInvariant();
            return (code.ToUpperInvariant(), ci.DisplayName);
        }
        catch { return ("ENG", "English"); }
    }

    public static List<KeyboardLayoutEntry> GetInstalledKeyboardLayouts()
    {
        var list = new List<KeyboardLayoutEntry>();
        try
        {
            IntPtr fg = GetForegroundWindow();
            uint tid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            IntPtr activeHkl = GetKeyboardLayout(tid);

            int count = GetKeyboardLayoutList(0, null);
            if (count <= 0) return list;
            var hkls = new IntPtr[count];
            GetKeyboardLayoutList(count, hkls);

            foreach (var hkl in hkls)
            {
                int langId = (int)((long)hkl & 0xFFFF);
                try
                {
                    var ci = CultureInfo.GetCultureInfo(langId);
                    string code = ci.ThreeLetterWindowsLanguageName;
                    if (string.IsNullOrWhiteSpace(code)) code = ci.TwoLetterISOLanguageName.ToUpperInvariant();
                    list.Add(new KeyboardLayoutEntry(hkl, code.ToUpperInvariant(), ci.DisplayName, hkl == activeHkl));
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    public static void SwitchKeyboardLayout(IntPtr hkl)
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
                PostMessage(fg, 0x0050 /* WM_INPUTLANGCHANGEREQUEST */, IntPtr.Zero, hkl);
            ActivateKeyboardLayout(hkl, 0x00000100 /* KLF_SETFORPROCESS */);
        }
        catch { }
    }

    // =========================================================================
    // 5. REAL WINDOWS USER PROFILE PICTURE & EXPANDABLE INLINE USER FILES
    // =========================================================================

    public static Bitmap? GetUserProfileBitmap()
    {
        if (_userAvatarTried) return _cachedUserAvatar;
        _userAvatarTried = true;

        try
        {
            var sb = new StringBuilder(520);
            string? picPath = null;
            if (SHGetUserPicturePathEx(null, 0, null, sb, (uint)sb.Capacity, IntPtr.Zero, 0) == 0)
            {
                string p = sb.ToString();
                if (File.Exists(p)) picPath = p;
            }
            if (picPath == null)
            {
                string pub = @"C:\ProgramData\Microsoft\User Account Pictures\user-192.png";
                if (File.Exists(pub)) picPath = pub;
            }

            if (picPath != null)
            {
                using var raw = new Bitmap(picPath);
                var bmp = new Bitmap(96, 96, PixelFormat.Format32bppPArgb);
                using var g = Graphics.FromImage(bmp);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                using var clip = new GraphicsPath();
                clip.AddEllipse(0, 0, 96, 96);
                g.SetClip(clip);
                g.DrawImage(raw, 0, 0, 96, 96);
                _cachedUserAvatar = bmp;
            }
        }
        catch { }
        return _cachedUserAvatar;
    }

    public static List<UserFileEntry> GetRecentFilesInDirectory(string dirPath, int maxItems = 12)
    {
        var list = new List<UserFileEntry>();
        if (!Directory.Exists(dirPath)) return list;
        try
        {
            var di = new DirectoryInfo(dirPath);
            foreach (var entry in di.EnumerateFileSystemInfos()
                .Where(e => !e.Name.StartsWith('.') && !e.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => e.LastWriteTime)
                .Take(maxItems))
            {
                list.Add(new UserFileEntry(entry.Name, entry.FullName, entry.LastWriteTime, (entry.Attributes & FileAttributes.Directory) != 0));
            }
        }
        catch { }
        return list;
    }

    // =========================================================================
    // 6. POWER PLAN, BRIGHTNESS, NIGHT WARMTH, & CLEANUP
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
        finally { if (ptr != IntPtr.Zero) LocalFree(ptr); }
        return "Balanced";
    }

    public static string CyclePowerPlan()
    {
        string cur = GetActivePowerPlanName();
        Guid[] order = cur switch
        {
            "Balanced"  => [GuidHighPerf, GuidPowerSaver],
            "High Perf" => [GuidPowerSaver, GuidBalanced],
            _           => [GuidBalanced, GuidHighPerf]
        };
        foreach (var target in order)
        {
            Guid g = target;
            if (PowerSetActiveScheme(IntPtr.Zero, ref g) == 0)
                return GetActivePowerPlanName();
        }
        return GetActivePowerPlanName();
    }

    public static int GetBrightnessPct()
    {
        IntPtr h = CreateFileW(@"\\.\LCD", 0x80000000u | 0x40000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h != IntPtr.Zero && h != new IntPtr(-1))
        {
            try
            {
                var db = new DISPLAY_BRIGHTNESS();
                if (DeviceIoControl(h, 0x00230498u, IntPtr.Zero, 0, ref db, Marshal.SizeOf<DISPLAY_BRIGHTNESS>(), out _, IntPtr.Zero))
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
                var db = new DISPLAY_BRIGHTNESS { ucDisplayPolicy = 3, ucACBrightness = val, ucDCBrightness = val };
                return DeviceIoControl(h, 0x0023049Cu, ref db, Marshal.SizeOf<DISPLAY_BRIGHTNESS>(), IntPtr.Zero, 0, out _, IntPtr.Zero);
            }
            catch { }
            finally { CloseHandle(h); }
        }
        return false;
    }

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
                    warm[i] = (ushort)Math.Clamp((int)(i * 256 * 1.00f), 0, 65535);
                    warm[256 + i] = (ushort)Math.Clamp((int)(i * 256 * 0.86f), 0, 65535);
                    warm[512 + i] = (ushort)Math.Clamp((int)(i * 256 * 0.66f), 0, 65535);
                }
                if (SetDeviceGammaRamp(hdc, warm)) _nightWarmthOn = true;
            }
            else RestoreNightWarmth();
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
            if (_savedRamp != null) SetDeviceGammaRamp(hdc, _savedRamp);
            else
            {
                var id = new ushort[256 * 3];
                for (int i = 0; i < 256; i++) id[i] = id[256 + i] = id[512 + i] = (ushort)(i * 256);
                SetDeviceGammaRamp(hdc, id);
            }
            _nightWarmthOn = false;
        }
        catch { }
        finally { ReleaseDC(IntPtr.Zero, hdc); }
    }

    public static void ClearTransientCaches()
    {
        foreach (var b in _appIconCache.Values) b.Dispose();
        _appIconCache.Clear();
    }

    private static string ReadFriendlyDeviceName(IMMDevice dev)
    {
        IPropertyStore? store = null;
        try
        {
            if (dev.OpenPropertyStore(0, out store) != 0 || store == null) return "";
            var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            if (store.GetValue(ref key, out PROPVARIANT pv) == 0)
            {
                try { if (pv.vt == 31 && pv.ptrVal != IntPtr.Zero) return Marshal.PtrToStringUni(pv.ptrVal) ?? ""; }
                finally { PropVariantClear(ref pv); }
            }
        }
        catch { }
        finally { if (store != null) try { Marshal.ReleaseComObject(store); } catch { } }
        return "";
    }

    private static (string Name, string ExePath) ResolveAppInfo(uint pid)
    {
        if (pid == 0) return ("", "");
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return ("", "");
        try
        {
            var buf = new char[260];
            uint len = (uint)buf.Length;
            if (QueryFullProcessImageName(h, 0, buf, ref len) && len > 0)
            {
                string exe = new string(buf, 0, (int)len);
                string proc = Path.GetFileNameWithoutExtension(exe);
                string nice = proc.ToLowerInvariant() switch
                {
                    "chrome" => "Chrome",
                    "msedge" => "Edge",
                    "spotify" => "Spotify",
                    "discord" => "Discord",
                    "code" => "VS Code",
                    "firefox" => "Firefox",
                    _ => proc.Length > 0 ? char.ToUpperInvariant(proc[0]) + proc[1..] : proc
                };
                return (nice, exe);
            }
        }
        catch { }
        finally { CloseHandle(h); }
        return ("", "");
    }

    // =========================================================================
    // NATIVE STRUCTS, COM INTERFACES & P/INVOKES
    // =========================================================================

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_INTERFACE_INFO { public Guid InterfaceGuid; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strInterfaceDescription; public int isState; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DOT11_SSID { public uint uSSIDLength; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] ucSSID; }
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
    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_RATE_SET { public uint uRateSetLength; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 126)] public ushort[] usRateSet; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_BSS_ENTRY
    {
        public DOT11_SSID dot11Ssid;
        public uint uPhyId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] dot11Bssid;
        public int dot11BssType;
        public int dot11BssPhyType;
        public int lRssi;
        public uint uLinkQuality;
        [MarshalAs(UnmanagedType.I1)] public bool bInRegDomain;
        public ushort usBeaconPeriod;
        public ulong ullTimestamp;
        public ulong ullHostTimestamp;
        public ushort usCapabilityInformation;
        public uint ulChCenterFrequency;
        public WLAN_RATE_SET wlanRateSet;
        public uint ulIeOffset;
        public uint ulIeSize;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_PHY_RADIO_STATE { public uint dwPhyIndex; public int dot11SoftwareRadioState; public int dot11HardwareRadioState; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_CONNECTION_PARAMETERS { public int wlanConnectionMode; [MarshalAs(UnmanagedType.LPWStr)] public string strProfile; public IntPtr pDot11Ssid; public IntPtr pDesiredBssidList; public int dot11BssType; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)] private struct BLUETOOTH_FIND_RADIO_PARAMS { public uint dwSize; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS { public uint dwSize; [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated, fReturnRemembered, fReturnUnknown, fReturnConnected, fIssueInquiry; public byte cTimeoutMultiplier; public IntPtr hRadio; }
    [StructLayout(LayoutKind.Sequential)] private struct SYSTEMTIME { public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO { public uint dwSize; public ulong Address; public uint ulClassofDevice; public int fConnected, fRemembered, fAuthenticated; public SYSTEMTIME stLastSeen, stLastUsed; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName; }

    [StructLayout(LayoutKind.Sequential)] private struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct DEVPROPKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAY_BRIGHTNESS { public byte ucDisplayPolicy, ucACBrightness, ucDCBrightness; }
    [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr ptrVal, ptrVal2; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumeratorCom { }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] private class PolicyConfigClientCom { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices); [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection { [PreserveSig] int GetCount(out uint pcDevices); [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface); [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties); [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId); }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore { [PreserveSig] int GetCount(out uint cProps); [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey); [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv); }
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
    private interface IAudioSessionManager2 { [PreserveSig] int GetAudioSessionControl(IntPtr g, uint f, out IntPtr sc); [PreserveSig] int GetSimpleAudioVolume(IntPtr g, uint f, out IntPtr v); [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator se); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator { [PreserveSig] int GetCount(out int c); [PreserveSig] int GetSession(int i, out IAudioSessionControl s); }
    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl { [PreserveSig] int GetState(out int st); [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string n); }
    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int st);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string n);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string v, ref Guid ctx);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string p);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string v, ref Guid ctx);
        [PreserveSig] int GetGroupingParam(out Guid p);
        [PreserveSig] int SetGroupingParam(ref Guid o, ref Guid ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume { [PreserveSig] int SetMasterVolume(float f, Guid ctx); [PreserveSig] int GetMasterVolume(out float f); [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, Guid ctx); [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m); }

    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint v, IntPtr r, out uint nv, out IntPtr h);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr h, IntPtr r);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr h, IntPtr r, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanScan(IntPtr h, in Guid g, IntPtr ssid, IntPtr ie, IntPtr r);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetAvailableNetworkList(IntPtr h, in Guid g, uint f, IntPtr r, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetNetworkBssList(IntPtr h, in Guid g, IntPtr ssid, int bssType, bool sec, IntPtr r, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(IntPtr h, in Guid g, int op, IntPtr r, out uint sz, out IntPtr data, out int vt);
    [DllImport("wlanapi.dll")] private static extern uint WlanSetInterface(IntPtr h, in Guid g, int op, uint sz, IntPtr data, IntPtr r);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)] private static extern uint WlanSetProfile(IntPtr h, in Guid g, uint f, string xml, string? sec, [MarshalAs(UnmanagedType.Bool)] bool overwrite, IntPtr r, out uint reason);
    [DllImport("wlanapi.dll")] private static extern uint WlanConnect(IntPtr h, in Guid g, in WLAN_CONNECTION_PARAMETERS p, IntPtr r);
    [DllImport("wlanapi.dll")] private static extern uint WlanDisconnect(IntPtr h, in Guid g, IntPtr r);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr p);

    [DllImport("bthprops.cpl", SetLastError = true)] private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p, out IntPtr hRadio);
    [DllImport("bthprops.cpl", SetLastError = true)] private static extern bool BluetoothFindRadioClose(IntPtr hFind);
    [DllImport("bthprops.cpl", SetLastError = true)] private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS p, ref BLUETOOTH_DEVICE_INFO d);
    [DllImport("bthprops.cpl", SetLastError = true)] private static extern bool BluetoothFindNextDevice(IntPtr h, ref BLUETOOTH_DEVICE_INFO d);
    [DllImport("bthprops.cpl", SetLastError = true)] private static extern bool BluetoothFindDeviceClose(IntPtr h);
    [DllImport("bthprops.cpl", SetLastError = true)] private static extern uint BluetoothSetServiceState(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO d, ref Guid svc, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInfo(IntPtr devInfo, uint idx, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDevicePropertyW(IntPtr devInfo, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint propType, byte[] buf, uint bufSize, out uint reqSize, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr devInfo, ref SP_DEVINFO_DATA data, [Out] char[] id, uint idSize, out uint reqSize);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);

    [DllImport("shell32.dll", EntryPoint = "#261", CharSet = CharSet.Unicode)] private static extern int SHGetUserPicturePathEx(string? username, uint flags, string? desiredSrcExt, StringBuilder path, uint pathLen, IntPtr srcPath, uint srcPathLen);

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr r, out IntPtr g);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr r, ref Guid g);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateFileW(string name, uint acc, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr inBuf, int inSz, ref DISPLAY_BRIGHTNESS outBuf, int outSz, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DeviceIoControl(IntPtr h, uint code, ref DISPLAY_BRIGHTNESS inBuf, int inSz, IntPtr outBuf, int outSz, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint acc, bool inh, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, uint f, [Out] char[] buf, ref uint sz);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint tid);
    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[]? lpList);
    [DllImport("user32.dll")] private static extern IntPtr ActivateKeyboardLayout(IntPtr hkl, uint flags);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern bool GetDeviceGammaRamp(IntPtr hDC, [Out] ushort[] lpRamp);
    [DllImport("gdi32.dll")] private static extern bool SetDeviceGammaRamp(IntPtr hDC, [In] ushort[] lpRamp);
}
