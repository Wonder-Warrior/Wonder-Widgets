using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace WonderToolbarAddon;

internal sealed record WifiNetworkInfo(
    Guid InterfaceGuid,
    string Ssid,
    string ProfileName,
    int SignalPct,
    string Band,
    bool IsSecured,
    bool IsConnected,
    bool IsInRange = true);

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
    bool IsInput,
    bool IsDefaultCommunications = false);

internal sealed class AudioAppSessionInfo
{
    public uint Pid { get; init; }
    public List<uint> Pids { get; init; } = [];
    public string Name { get; init; } = "";
    public string ExePath { get; init; } = "";
    public int VolumePct { get; set; }
    public bool IsMuted { get; set; }
}

internal sealed record WindowsToastInfo(
    long Id,
    string AppName,
    string Title,
    string Body,
    DateTime ArrivalTime,
    string LaunchUri);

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
                                result[idx] = new WifiNetworkInfo(guid, ssid, profile, Math.Max(sig, result[idx].SignalPct), string.IsNullOrEmpty(band) ? result[idx].Band : band, secured, connected || result[idx].IsConnected, true);
                            continue;
                        }
                        result.Add(new WifiNetworkInfo(guid, ssid, profile, sig, band, secured, connected, true));
                    }
                }
                finally { if (netListPtr != IntPtr.Zero) WlanFreeMemory(netListPtr); }

                // Also merge saved Wi-Fi profiles so user can see & switch saved networks even if Windows hides nearby scan results
                IntPtr profListPtr = IntPtr.Zero;
                try
                {
                    if (WlanGetProfileList(client, in guid, IntPtr.Zero, out profListPtr) == 0 && profListPtr != IntPtr.Zero)
                    {
                        int profCount = Marshal.ReadInt32(profListPtr, 0);
                        for (int p = 0; p < profCount; p++)
                        {
                            // WLAN_PROFILE_INFO: WCHAR strProfileName[256] (512 bytes) + DWORD dwFlags (4 bytes) = 516 bytes
                            string profName = (Marshal.PtrToStringUni(IntPtr.Add(profListPtr, 8 + p * 516)) ?? "").Trim();
                            if (string.IsNullOrWhiteSpace(profName)) continue;
                            if (seen.Add(profName))
                            {
                                string band = bandBySsid.TryGetValue(profName, out var b) ? b : "";
                                result.Add(new WifiNetworkInfo(guid, profName, profName, 0, band, true, false, false));
                            }
                        }
                    }
                }
                finally { if (profListPtr != IntPtr.Zero) WlanFreeMemory(profListPtr); }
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
            int r = b.IsInRange.CompareTo(a.IsInRange);
            if (r != 0) return r;
            int p = (!string.IsNullOrEmpty(b.ProfileName)).CompareTo(!string.IsNullOrEmpty(a.ProfileName));
            if (p != 0) return p;
            return b.SignalPct.CompareTo(a.SignalPct);
        });
        return (result, primaryIface, radioOn);
    }

    private static bool QueryWifiRadioOn(IntPtr client, Guid guid)
    {
        bool? winrt = GetWinRtRadioOn(targetKind: 1 /* Wi-Fi */);
        if (winrt.HasValue) return winrt.Value;

        IntPtr dataPtr = IntPtr.Zero;
        try
        {
            // wlan_intf_opcode_radio_state = 4 (WLAN_RADIO_STATE: dwNumberOfPhys + PhyRadioState[64])
            if (WlanQueryInterface(client, in guid, 4, IntPtr.Zero, out _, out dataPtr, out _) == 0 && dataPtr != IntPtr.Zero)
            {
                int numPhys = Math.Clamp(Marshal.ReadInt32(dataPtr, 0), 0, 64);
                if (numPhys > 0)
                {
                    for (int i = 0; i < numPhys; i++)
                    {
                        int sw = Marshal.ReadInt32(dataPtr, 4 + i * 12 + 4);
                        int hw = Marshal.ReadInt32(dataPtr, 4 + i * 12 + 8);
                        if (sw == 1 && hw == 1) return true; // dot11_radio_state_on = 1
                    }
                    return false;
                }
            }
        }
        catch { }
        finally { if (dataPtr != IntPtr.Zero) WlanFreeMemory(dataPtr); }
        return true;
    }

    public static bool SetWifiRadioState(Guid guid, bool turnOn)
    {
        if (SetWinRtRadioState(targetKind: 1 /* Wi-Fi */, turnOn))
            return true;

        if (guid == Guid.Empty) return false;
        IntPtr client = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero) return false;
            bool anyOk = false;
            int sz = Marshal.SizeOf<WLAN_PHY_RADIO_STATE>();
            IntPtr ptr = Marshal.AllocHGlobal(sz);
            try
            {
                for (uint phy = 0; phy < 8; phy++)
                {
                    var state = new WLAN_PHY_RADIO_STATE
                    {
                        dwPhyIndex = phy,
                        dot11SoftwareRadioState = turnOn ? 1 : 2, // 1=on, 2=off
                        dot11HardwareRadioState = 0
                    };
                    Marshal.StructureToPtr(state, ptr, false);
                    if (WlanSetInterface(client, in guid, 4 /* wlan_intf_opcode_radio_state */, (uint)sz, ptr, IntPtr.Zero) == 0)
                        anyOk = true;
                }
            }
            finally { Marshal.FreeHGlobal(ptr); }
            return anyOk;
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

    /// <summary>Reads DEVPKEY_Bluetooth_Battery ({104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2) from BTHENUM/BTHLE PnP nodes (zero WMI).</summary>
    private static Dictionary<string, int> QueryBluetoothBatteriesByMac()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var pkeyBat = new DEVPROPKEY { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };
        byte[] buf = new byte[4];
        var idBuf = new char[512];

        foreach (string enumerator in new[] { "BTHENUM", "BTHLE" })
        {
            IntPtr hDevInfo = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, 0x00000004 /* DIGCF_ALLCLASSES */ | 0x00000002 /* DIGCF_PRESENT */);
            if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1)) continue;

            try
            {
                var devData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                for (uint idx = 0; SetupDiEnumDeviceInfo(hDevInfo, idx, ref devData); idx++)
                {
                    if (!SetupDiGetDevicePropertyW(hDevInfo, ref devData, ref pkeyBat, out _, buf, (uint)buf.Length, out uint req, 0))
                        continue;
                    if (req == 0) continue;
                    int pct = buf[0];
                    if (pct < 0 || pct > 100) continue;

                    if (SetupDiGetDeviceInstanceIdW(hDevInfo, ref devData, idBuf, (uint)idBuf.Length, out _))
                    {
                        string inst = new string(idBuf).TrimEnd('\0');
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
        }
        return map;
    }

    public static bool GetBluetoothRadioOn() => GetWinRtRadioOn(targetKind: 3 /* Bluetooth */) ?? IsBluetoothRadioPresent();
    public static bool SetBluetoothRadioOn(bool turnOn) => SetWinRtRadioState(targetKind: 3 /* Bluetooth */, turnOn);

    // =========================================================================
    // 2B. WINRT RADIOS (WI-FI & BLUETOOTH ON/OFF WITHOUT ADMIN PRIVILEGES)
    // =========================================================================

    private static bool? GetWinRtRadioOn(int targetKind)
    {
        IntPtr fact = IntPtr.Zero, op = IntPtr.Zero, vec = IntPtr.Zero;
        try
        {
            RoInitialize(1); // MTA (safe if already initialized)
            Guid iidStatics = new("5fb6a12e-67cb-46ae-aae9-65919f86eff4"); // IRadioStatics
            const string cls = "Windows.Devices.Radios.Radio";
            if (WindowsCreateString(cls, (uint)cls.Length, out IntPtr hCls) != 0) return null;
            try
            {
                if (RoGetActivationFactory(hCls, in iidStatics, out fact) != 0 || fact == IntPtr.Zero) return null;
            }
            finally { WindowsDeleteString(hCls); }

            // IRadioStatics::GetRadiosAsync (slot 6)
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)fact)[6])(fact, &op) != 0 || op == IntPtr.Zero)
                return null;
            vec = WaitWinRtPtrResult(op, getResultsSlot: 8);
            if (vec == IntPtr.Zero) return null;

            uint cnt = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)vec)[7])(vec, &cnt) != 0) return null;
            for (uint i = 0; i < cnt; i++)
            {
                IntPtr rad = IntPtr.Zero;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)vec)[6])(vec, i, &rad) != 0 || rad == IntPtr.Zero) continue;
                try
                {
                    int kind = 0, state = 0;
                    ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)rad)[11])(rad, &kind);
                    if (kind == targetKind)
                    {
                        ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)rad)[9])(rad, &state);
                        return state == 1; // RadioState.On = 1
                    }
                }
                finally { SafeComRelease(ref rad); }
            }
        }
        catch { }
        finally { SafeComRelease(ref vec); SafeComRelease(ref op); SafeComRelease(ref fact); }
        return null;
    }

    private static bool SetWinRtRadioState(int targetKind, bool turnOn)
    {
        IntPtr fact = IntPtr.Zero, op = IntPtr.Zero, vec = IntPtr.Zero;
        try
        {
            RoInitialize(1);
            Guid iidStatics = new("5fb6a12e-67cb-46ae-aae9-65919f86eff4");
            const string cls = "Windows.Devices.Radios.Radio";
            if (WindowsCreateString(cls, (uint)cls.Length, out IntPtr hCls) != 0) return false;
            try
            {
                if (RoGetActivationFactory(hCls, in iidStatics, out fact) != 0 || fact == IntPtr.Zero) return false;
            }
            finally { WindowsDeleteString(hCls); }

            // RequestAccessAsync (slot 9) first so Windows permits radio toggle
            IntPtr accOp = IntPtr.Zero;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)fact)[9])(fact, &accOp) == 0 && accOp != IntPtr.Zero)
            {
                WaitWinRtCompleted(accOp);
                SafeComRelease(ref accOp);
            }

            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)fact)[6])(fact, &op) != 0 || op == IntPtr.Zero)
                return false;
            vec = WaitWinRtPtrResult(op, getResultsSlot: 8);
            if (vec == IntPtr.Zero) return false;

            uint cnt = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)vec)[7])(vec, &cnt) != 0) return false;
            bool anyOk = false;
            for (uint i = 0; i < cnt; i++)
            {
                IntPtr rad = IntPtr.Zero;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)vec)[6])(vec, i, &rad) != 0 || rad == IntPtr.Zero) continue;
                try
                {
                    int kind = 0;
                    ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)rad)[11])(rad, &kind);
                    if (kind == targetKind)
                    {
                        // IRadio::SetStateAsync (slot 6): RadioState.On = 1, RadioState.Off = 2
                        IntPtr setOp = IntPtr.Zero;
                        if (((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)(*(IntPtr**)rad)[6])(rad, turnOn ? 1 : 2, &setOp) == 0 && setOp != IntPtr.Zero)
                        {
                            WaitWinRtCompleted(setOp);
                            SafeComRelease(ref setOp);
                            anyOk = true;
                        }
                    }
                }
                finally { SafeComRelease(ref rad); }
            }
            return anyOk;
        }
        catch { return false; }
        finally { SafeComRelease(ref vec); SafeComRelease(ref op); SafeComRelease(ref fact); }
    }

    private static void WaitWinRtCompleted(IntPtr asyncOp)
    {
        Guid iidInfo = new("00000036-0000-0000-C000-000000000046");
        if (Marshal.QueryInterface(asyncOp, in iidInfo, out IntPtr info) != 0 || info == IntPtr.Zero) return;
        try
        {
            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)info)[7];
            long deadline = Environment.TickCount64 + 1500;
            while (Environment.TickCount64 < deadline)
            {
                int st = 0;
                if (getStatus(info, &st) != 0 || st != 0) return;
                Thread.Sleep(10);
            }
        }
        finally { SafeComRelease(ref info); }
    }

    private static IntPtr WaitWinRtPtrResult(IntPtr asyncOp, int getResultsSlot)
    {
        Guid iidInfo = new("00000036-0000-0000-C000-000000000046");
        if (Marshal.QueryInterface(asyncOp, in iidInfo, out IntPtr info) != 0 || info == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)info)[7];
            long deadline = Environment.TickCount64 + 1500;
            while (Environment.TickCount64 < deadline)
            {
                int st = 0;
                if (getStatus(info, &st) != 0) return IntPtr.Zero;
                if (st == 1)
                {
                    IntPtr res = IntPtr.Zero;
                    return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)asyncOp)[getResultsSlot])(asyncOp, &res) == 0 ? res : IntPtr.Zero;
                }
                if (st != 0) return IntPtr.Zero;
                Thread.Sleep(10);
            }
            return IntPtr.Zero;
        }
        finally { SafeComRelease(ref info); }
    }

    private static void SafeComRelease(ref IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        try { Marshal.Release(ptr); } catch { }
        ptr = IntPtr.Zero;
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
    // 3. COREAUDIO OUTPUT + INPUT (MIC) DEVICES & PER-APP MIXER (RAW VTABLE, ZERO RCW COLLISIONS)
    // =========================================================================

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid CLSID_PolicyConfigClient = new("870af99c-171d-4f9e-af0d-e63df40c2bc9");
    private static readonly Guid IID_IPolicyConfig = new("f8679f50-850a-41cf-9c72-430f290290c8");
    private static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid IID_IAudioSessionControl2 = new("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d");
    private static readonly Guid IID_ISimpleAudioVolume = new("87CE5498-68D6-44E5-9215-6DA47EF883D8");

    public static List<AudioDeviceInfo> GetAudioDevices(bool inputs)
    {
        var list = new List<AudioDeviceInfo>();
        int dataFlow = inputs ? 1 /* eCapture */ : 0 /* eRender */;
        IntPtr enumerator = IntPtr.Zero, defDev = IntPtr.Zero, coll = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(in CLSID_MMDeviceEnumerator, IntPtr.Zero, 23 /* CLSCTX_ALL */, in IID_IMMDeviceEnumerator, out enumerator) != 0 || enumerator == IntPtr.Zero)
                return list;

            string defaultId = "", commId = "";
            // IMMDeviceEnumerator::GetDefaultAudioEndpoint (slot 4)
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)(*(IntPtr**)enumerator)[4])(enumerator, dataFlow, 0, &defDev) == 0 && defDev != IntPtr.Zero)
                defaultId = ReadDeviceId(defDev);
            IntPtr commDev = IntPtr.Zero;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)(*(IntPtr**)enumerator)[4])(enumerator, dataFlow, 2 /* eCommunications */, &commDev) == 0 && commDev != IntPtr.Zero)
            {
                commId = ReadDeviceId(commDev);
                SafeComRelease(ref commDev);
            }

            // IMMDeviceEnumerator::EnumAudioEndpoints (slot 3)
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, uint, IntPtr*, int>)(*(IntPtr**)enumerator)[3])(enumerator, dataFlow, 1 /* ACTIVE */, &coll) == 0 && coll != IntPtr.Zero)
            {
                uint count = 0;
                // IMMDeviceCollection::GetCount (slot 3)
                ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)coll)[3])(coll, &count);
                var itemFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)coll)[4];
                for (uint i = 0; i < count; i++)
                {
                    IntPtr dev = IntPtr.Zero;
                    if (itemFn(coll, i, &dev) != 0 || dev == IntPtr.Zero) continue;
                    try
                    {
                        string id = ReadDeviceId(dev);
                        string name = ReadFriendlyDeviceName(dev);
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                            list.Add(new AudioDeviceInfo(
                                id, name,
                                id.Equals(defaultId, StringComparison.OrdinalIgnoreCase),
                                inputs,
                                id.Equals(commId, StringComparison.OrdinalIgnoreCase)));
                    }
                    finally { SafeComRelease(ref dev); }
                }
            }
        }
        catch { }
        finally
        {
            SafeComRelease(ref coll);
            SafeComRelease(ref defDev);
            SafeComRelease(ref enumerator);
        }
        return list;
    }

    public static bool SetDefaultAudioDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        IntPtr pc = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(in CLSID_PolicyConfigClient, IntPtr.Zero, 23, in IID_IPolicyConfig, out pc) != 0 || pc == IntPtr.Zero)
                return false;
            // IPolicyConfig::SetDefaultEndpoint (slot 13)
            var setDef = (delegate* unmanaged[Stdcall]<IntPtr, char*, int, int>)(*(IntPtr**)pc)[13];
            fixed (char* pId = deviceId)
            {
                int hr = setDef(pc, pId, 0);
                setDef(pc, pId, 1);
                setDef(pc, pId, 2);
                return hr == 0;
            }
        }
        catch { return false; }
        finally { SafeComRelease(ref pc); }
    }

    public static bool SetDefaultAudioDeviceRole(string deviceId, bool communications)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        IntPtr pc = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(in CLSID_PolicyConfigClient, IntPtr.Zero, 23, in IID_IPolicyConfig, out pc) != 0 || pc == IntPtr.Zero)
                return false;
            var setDef = (delegate* unmanaged[Stdcall]<IntPtr, char*, int, int>)(*(IntPtr**)pc)[13];
            fixed (char* pId = deviceId)
            {
                if (communications) return setDef(pc, pId, 2 /* eCommunications */) == 0;
                int hr0 = setDef(pc, pId, 0 /* eConsole */);
                int hr1 = setDef(pc, pId, 1 /* eMultimedia */);
                return hr0 == 0 || hr1 == 0;
            }
        }
        catch { return false; }
        finally { SafeComRelease(ref pc); }
    }

    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public static (int Pct, bool Muted) GetMicVolumeState()
    {
        IntPtr enumerator = IntPtr.Zero, dev = IntPtr.Zero, epVol = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(in CLSID_MMDeviceEnumerator, IntPtr.Zero, 23, in IID_IMMDeviceEnumerator, out enumerator) != 0 || enumerator == IntPtr.Zero)
                return (55, false);
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)(*(IntPtr**)enumerator)[4])(enumerator, 1 /* eCapture */, 0, &dev) != 0 || dev == IntPtr.Zero)
                return (55, false);
            Guid iid = IID_IAudioEndpointVolume;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)(*(IntPtr**)dev)[3])(dev, &iid, 23, IntPtr.Zero, &epVol) != 0 || epVol == IntPtr.Zero)
                return (55, false);
            float level = 0.55f;
            int muted = 0;
            ((delegate* unmanaged[Stdcall]<IntPtr, float*, int>)(*(IntPtr**)epVol)[9])(epVol, &level);
            ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)epVol)[15])(epVol, &muted);
            return (Math.Clamp((int)Math.Round(level * 100f), 0, 100), muted != 0);
        }
        catch { return (55, false); }
        finally { SafeComRelease(ref epVol); SafeComRelease(ref dev); SafeComRelease(ref enumerator); }
    }

    public static void SetMicVolumePct(int pct)
    {
        IntPtr enumerator = IntPtr.Zero, dev = IntPtr.Zero, epVol = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(in CLSID_MMDeviceEnumerator, IntPtr.Zero, 23, in IID_IMMDeviceEnumerator, out enumerator) != 0 || enumerator == IntPtr.Zero) return;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)(*(IntPtr**)enumerator)[4])(enumerator, 1 /* eCapture */, 0, &dev) != 0 || dev == IntPtr.Zero) return;
            Guid iid = IID_IAudioEndpointVolume;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)(*(IntPtr**)dev)[3])(dev, &iid, 23, IntPtr.Zero, &epVol) != 0 || epVol == IntPtr.Zero) return;
            Guid ctx = Guid.Empty;
            ((delegate* unmanaged[Stdcall]<IntPtr, float, Guid*, int>)(*(IntPtr**)epVol)[7])(epVol, Math.Clamp(pct, 0, 100) / 100f, &ctx);
        }
        catch { }
        finally { SafeComRelease(ref epVol); SafeComRelease(ref dev); SafeComRelease(ref enumerator); }
    }

    public static void ToggleMicMute()
    {
        var (_, muted) = GetMicVolumeState();
        IntPtr enumerator = IntPtr.Zero, dev = IntPtr.Zero, epVol = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(in CLSID_MMDeviceEnumerator, IntPtr.Zero, 23, in IID_IMMDeviceEnumerator, out enumerator) != 0 || enumerator == IntPtr.Zero) return;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)(*(IntPtr**)enumerator)[4])(enumerator, 1 /* eCapture */, 0, &dev) != 0 || dev == IntPtr.Zero) return;
            Guid iid = IID_IAudioEndpointVolume;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)(*(IntPtr**)dev)[3])(dev, &iid, 23, IntPtr.Zero, &epVol) != 0 || epVol == IntPtr.Zero) return;
            Guid ctx = Guid.Empty;
            ((delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, int>)(*(IntPtr**)epVol)[14])(epVol, muted ? 0 : 1, &ctx);
        }
        catch { }
        finally { SafeComRelease(ref epVol); SafeComRelease(ref dev); SafeComRelease(ref enumerator); }
    }

    public static bool GetWindowsDarkMode()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            return Convert.ToInt32(k?.GetValue("AppsUseLightTheme", 0)) == 0;
        }
        catch { return true; }
    }

    public static bool SetWindowsDarkMode(bool dark)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize", true);
            int val = dark ? 0 : 1;
            k?.SetValue("AppsUseLightTheme", val, RegistryValueKind.DWord);
            k?.SetValue("SystemUsesLightTheme", val, RegistryValueKind.DWord);
            SendMessageTimeoutW((IntPtr)0xFFFF, 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 1000, out _);
            return true;
        }
        catch { return false; }
    }

    public static List<AudioAppSessionInfo> GetAppAudioSessions()
    {
        var list = new List<AudioAppSessionInfo>();
        IntPtr enumerator = IntPtr.Zero, dev = IntPtr.Zero, mgr = IntPtr.Zero, sessEnum = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(in CLSID_MMDeviceEnumerator, IntPtr.Zero, 23, in IID_IMMDeviceEnumerator, out enumerator) != 0 || enumerator == IntPtr.Zero)
                return list;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)(*(IntPtr**)enumerator)[4])(enumerator, 0, 0, &dev) != 0 || dev == IntPtr.Zero)
                return list;

            Guid iidMgr = IID_IAudioSessionManager2;
            // IMMDevice::Activate (slot 3)
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)(*(IntPtr**)dev)[3])(dev, &iidMgr, 23, IntPtr.Zero, &mgr) != 0 || mgr == IntPtr.Zero)
                return list;
            // IAudioSessionManager2::GetSessionEnumerator (slot 5)
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)mgr)[5])(mgr, &sessEnum) != 0 || sessEnum == IntPtr.Zero)
                return list;

            int count = 0;
            ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)sessEnum)[3])(sessEnum, &count);
            var getSess = (delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)(*(IntPtr**)sessEnum)[4];

            var byApp = new Dictionary<string, AudioAppSessionInfo>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; i++)
            {
                IntPtr ctl = IntPtr.Zero, ctl2 = IntPtr.Zero, vol = IntPtr.Zero;
                if (getSess(sessEnum, i, &ctl) != 0 || ctl == IntPtr.Zero) continue;
                try
                {
                    int state = 0;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)ctl)[3])(ctl, &state) == 0 && state == 2) continue;
                    if (Marshal.QueryInterface(ctl, in IID_IAudioSessionControl2, out ctl2) != 0 || ctl2 == IntPtr.Zero) continue;

                    uint pid = 0;
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)ctl2)[14])(ctl2, &pid);
                    bool isSys = ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(IntPtr**)ctl2)[15])(ctl2) == 0;
                    var (name, exe) = isSys ? ("System Sounds", "") : ResolveAppInfo(pid);
                    if (string.IsNullOrWhiteSpace(name) || name.Equals("WonderWidgets", StringComparison.OrdinalIgnoreCase)) continue;

                    if (Marshal.QueryInterface(ctl, in IID_ISimpleAudioVolume, out vol) == 0 && vol != IntPtr.Zero)
                    {
                        float level = 1f; int mutedInt = 0;
                        ((delegate* unmanaged[Stdcall]<IntPtr, float*, int>)(*(IntPtr**)vol)[4])(vol, &level);
                        ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)vol)[6])(vol, &mutedInt);
                        uint keyPid = isSys ? 0u : pid;
                        string groupKey = isSys ? "__system__" : name;
                        if (!byApp.TryGetValue(groupKey, out var existing))
                        {
                            byApp[groupKey] = new AudioAppSessionInfo
                            {
                                Pid = keyPid,
                                Pids = [keyPid],
                                Name = name,
                                ExePath = exe,
                                VolumePct = Math.Clamp((int)MathF.Round(level * 100f), 0, 100),
                                IsMuted = mutedInt != 0
                            };
                        }
                        else if (!existing.Pids.Contains(keyPid))
                        {
                            existing.Pids.Add(keyPid);
                        }
                    }
                }
                catch { }
                finally { SafeComRelease(ref vol); SafeComRelease(ref ctl2); SafeComRelease(ref ctl); }
            }
            list.AddRange(byApp.Values.OrderBy(a => a.Pid == 0 ? 1 : 0).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase));
        }
        catch { }
        finally
        {
            SafeComRelease(ref sessEnum);
            SafeComRelease(ref mgr);
            SafeComRelease(ref dev);
            SafeComRelease(ref enumerator);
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

    public static void SetAppSessionVolume(IReadOnlyList<uint> targetPids, int? volumePct, bool? toggleMute)
    {
        if (targetPids.Count == 0) return;
        IntPtr enumerator = IntPtr.Zero, dev = IntPtr.Zero, mgr = IntPtr.Zero, sessEnum = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(in CLSID_MMDeviceEnumerator, IntPtr.Zero, 23, in IID_IMMDeviceEnumerator, out enumerator) != 0 || enumerator == IntPtr.Zero) return;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)(*(IntPtr**)enumerator)[4])(enumerator, 0, 0, &dev) != 0 || dev == IntPtr.Zero) return;

            Guid iidMgr = IID_IAudioSessionManager2;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)(*(IntPtr**)dev)[3])(dev, &iidMgr, 23, IntPtr.Zero, &mgr) != 0 || mgr == IntPtr.Zero) return;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)mgr)[5])(mgr, &sessEnum) != 0 || sessEnum == IntPtr.Zero) return;

            int count = 0;
            ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)sessEnum)[3])(sessEnum, &count);
            var getSess = (delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)(*(IntPtr**)sessEnum)[4];
            Guid emptyCtx = Guid.Empty;

            for (int i = 0; i < count; i++)
            {
                IntPtr ctl = IntPtr.Zero, ctl2 = IntPtr.Zero, vol = IntPtr.Zero;
                if (getSess(sessEnum, i, &ctl) != 0 || ctl == IntPtr.Zero) continue;
                try
                {
                    if (Marshal.QueryInterface(ctl, in IID_IAudioSessionControl2, out ctl2) != 0 || ctl2 == IntPtr.Zero) continue;
                    if (Marshal.QueryInterface(ctl, in IID_ISimpleAudioVolume, out vol) != 0 || vol == IntPtr.Zero) continue;

                    bool isSys = ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(IntPtr**)ctl2)[15])(ctl2) == 0;
                    uint pid = 0;
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)ctl2)[14])(ctl2, &pid);
                    uint key = isSys ? 0u : pid;
                    if (!targetPids.Contains(key)) continue;

                    if (volumePct.HasValue)
                    {
                        float scalar = Math.Clamp(volumePct.Value, 0, 100) / 100f;
                        ((delegate* unmanaged[Stdcall]<IntPtr, float, Guid*, int>)(*(IntPtr**)vol)[3])(vol, scalar, &emptyCtx);
                        if (scalar > 0.01f) ((delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, int>)(*(IntPtr**)vol)[5])(vol, 0, &emptyCtx);
                    }
                    if (toggleMute == true)
                    {
                        int mutedInt = 0;
                        if (((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)vol)[6])(vol, &mutedInt) == 0)
                            ((delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, int>)(*(IntPtr**)vol)[5])(vol, mutedInt == 0 ? 1 : 0, &emptyCtx);
                    }
                }
                catch { }
                finally { SafeComRelease(ref vol); SafeComRelease(ref ctl2); SafeComRelease(ref ctl); }
            }
        }
        catch { }
        finally
        {
            SafeComRelease(ref sessEnum);
            SafeComRelease(ref mgr);
            SafeComRelease(ref dev);
            SafeComRelease(ref enumerator);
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
    // 5. REAL WINDOWS USER DISPLAY NAME, PROFILE PICTURE & INLINE USER FILES
    // =========================================================================

    private static string? _cachedDisplayName;

    /// <summary>Returns the user's real Windows Display Name (e.g. "Wonder Warrior") via secur32 GetUserNameExW(NameDisplay=3).</summary>
    public static string GetUserDisplayName()
    {
        if (_cachedDisplayName != null) return _cachedDisplayName;
        try
        {
            uint sz = 256;
            var sb = new StringBuilder(256);
            if (GetUserNameExW(3 /* NameDisplay */, sb, ref sz) && sb.Length > 0)
            {
                string disp = sb.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(disp))
                {
                    _cachedDisplayName = disp;
                    return disp;
                }
            }
        }
        catch { }
        _cachedDisplayName = Environment.UserName;
        return _cachedDisplayName;
    }

    public static Bitmap? GetUserProfileBitmap()
    {
        if (_userAvatarTried) return _cachedUserAvatar;
        _userAvatarTried = true;

        try
        {
            string? picPath = null;

            // 1. Primary: HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\<SID> (real Microsoft Account photo!)
            try
            {
                string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
                if (!string.IsNullOrWhiteSpace(sid))
                {
                    using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
                    if (key != null)
                    {
                        foreach (string valName in new[] { "Image240", "Image192", "Image448", "Image208", "Image424", "Image1080", "Image96" })
                        {
                            if (key.GetValue(valName) is string candidate && File.Exists(candidate))
                            {
                                picPath = candidate;
                                break;
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. Fallback: SHGetUserPicturePathEx
            if (picPath == null)
            {
                var sb = new StringBuilder(520);
                if (SHGetUserPicturePathEx(null, 0, null, sb, (uint)sb.Capacity, IntPtr.Zero, 0) == 0)
                {
                    string p = sb.ToString();
                    if (File.Exists(p)) picPath = p;
                }
            }

            // 3. Final fallback: Public default avatar
            if (picPath == null)
            {
                string pub = @"C:\ProgramData\Microsoft\User Account Pictures\user-192.png";
                if (File.Exists(pub)) picPath = pub;
            }

            if (picPath != null)
            {
                using var raw = new Bitmap(picPath);
                var bmp = new Bitmap(192, 192, PixelFormat.Format32bppPArgb);
                using var g = Graphics.FromImage(bmp);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.CompositingQuality = CompositingQuality.HighQuality;
                using var clip = new GraphicsPath();
                clip.AddEllipse(0, 0, 192, 192);
                g.SetClip(clip);
                g.DrawImage(raw, 0, 0, 192, 192);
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

    // =========================================================================
    // 7. NATIVE WINDOWS DISPLAY HDR (QueryDisplayConfig + DisplayConfigSetDeviceInfo)
    // =========================================================================

    public static (bool Supported, bool Enabled) GetHdrState()
    {
        try
        {
            if (GetDisplayConfigBufferSizes(2 /* QDC_ONLY_ACTIVE_PATHS */, out uint numPaths, out uint numModes) != 0 || numPaths == 0)
                return (false, false);

            IntPtr pPaths = Marshal.AllocHGlobal((int)(numPaths * 72));
            IntPtr pModes = Marshal.AllocHGlobal((int)(numModes * 64));
            IntPtr pkt = Marshal.AllocHGlobal(32);
            try
            {
                if (QueryDisplayConfig(2, ref numPaths, pPaths, ref numModes, pModes, IntPtr.Zero) != 0)
                    return (false, false);

                bool anySupported = false, anyEnabled = false;
                for (int i = 0; i < numPaths; i++)
                {
                    IntPtr path = IntPtr.Add(pPaths, i * 72);
                    long luid = Marshal.ReadInt64(path, 20);
                    int targetId = Marshal.ReadInt32(path, 28);

                    new Span<byte>((void*)pkt, 32).Clear();
                    Marshal.WriteInt32(pkt, 0, 9 /* DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO */);
                    Marshal.WriteInt32(pkt, 4, 32);
                    Marshal.WriteInt64(pkt, 8, luid);
                    Marshal.WriteInt32(pkt, 16, targetId);

                    if (DisplayConfigGetDeviceInfo(pkt) == 0)
                    {
                        uint flags = (uint)Marshal.ReadInt32(pkt, 20);
                        bool supported = (flags & 1u) != 0;
                        bool enabled = (flags & 2u) != 0;
                        if (supported) anySupported = true;
                        if (enabled) anyEnabled = true;
                    }
                }
                return (anySupported, anyEnabled);
            }
            finally
            {
                Marshal.FreeHGlobal(pkt);
                Marshal.FreeHGlobal(pPaths);
                Marshal.FreeHGlobal(pModes);
            }
        }
        catch { return (false, false); }
    }

    public static (bool Supported, bool Enabled) SetHdrEnabled(bool enable)
    {
        try
        {
            if (GetDisplayConfigBufferSizes(2, out uint numPaths, out uint numModes) != 0 || numPaths == 0)
                return (false, false);

            IntPtr pPaths = Marshal.AllocHGlobal((int)(numPaths * 72));
            IntPtr pModes = Marshal.AllocHGlobal((int)(numModes * 64));
            IntPtr getPkt = Marshal.AllocHGlobal(32);
            IntPtr setPkt = Marshal.AllocHGlobal(24);
            try
            {
                if (QueryDisplayConfig(2, ref numPaths, pPaths, ref numModes, pModes, IntPtr.Zero) != 0)
                    return (false, false);

                for (int i = 0; i < numPaths; i++)
                {
                    IntPtr path = IntPtr.Add(pPaths, i * 72);
                    long luid = Marshal.ReadInt64(path, 20);
                    int targetId = Marshal.ReadInt32(path, 28);

                    new Span<byte>((void*)getPkt, 32).Clear();
                    Marshal.WriteInt32(getPkt, 0, 9);
                    Marshal.WriteInt32(getPkt, 4, 32);
                    Marshal.WriteInt64(getPkt, 8, luid);
                    Marshal.WriteInt32(getPkt, 16, targetId);

                    if (DisplayConfigGetDeviceInfo(getPkt) != 0) continue;
                    uint flags = (uint)Marshal.ReadInt32(getPkt, 20);
                    if ((flags & 1u) == 0) continue; // not HDR-capable

                    // DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE: header(20 bytes: type=10, size=24, luid, targetId) + enableAdvancedColor(4 bytes)
                    new Span<byte>((void*)setPkt, 24).Clear();
                    Marshal.WriteInt32(setPkt, 0, 10 /* DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE */);
                    Marshal.WriteInt32(setPkt, 4, 24);
                    Marshal.WriteInt64(setPkt, 8, luid);
                    Marshal.WriteInt32(setPkt, 16, targetId);
                    Marshal.WriteInt32(setPkt, 20, enable ? 1 : 0);
                    DisplayConfigSetDeviceInfo(setPkt);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(setPkt);
                Marshal.FreeHGlobal(getPkt);
                Marshal.FreeHGlobal(pPaths);
                Marshal.FreeHGlobal(pModes);
            }
        }
        catch { }
        return GetHdrState();
    }

    // =========================================================================
    // 8. REAL WINDOWS NOTIFICATIONS (winsqlite3.dll + wpndatabase.db) & WINDOWS DND
    // =========================================================================

    public static List<WindowsToastInfo> GetRecentWindowsNotifications(int maxItems = 15)
    {
        var list = new List<WindowsToastInfo>();
        IntPtr db = IntPtr.Zero, stmt = IntPtr.Zero;
        try
        {
            string dbPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications\wpndatabase.db");
            if (!File.Exists(dbPath)) return list;

            string uri = "file:///" + dbPath.Replace('\\', '/') + "?mode=ro&immutable=1";
            if (sqlite3_open_v2(uri, out db, 0x00000001 | 0x00000040 /* READONLY | URI */, IntPtr.Zero) != 0 || db == IntPtr.Zero)
                return list;

            string sql = $"SELECT n.Id, h.PrimaryId, n.ArrivalTime, CAST(n.Payload AS TEXT) FROM Notification n LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId WHERE n.Type = 'toast' ORDER BY n.ArrivalTime DESC LIMIT {Math.Clamp(maxItems, 1, 30)};";
            if (sqlite3_prepare_v2(db, sql, -1, out stmt, IntPtr.Zero) != 0 || stmt == IntPtr.Zero)
                return list;

            while (sqlite3_step(stmt) == 100 /* SQLITE_ROW */)
            {
                long id = sqlite3_column_int64(stmt, 0);
                string rawApp = Marshal.PtrToStringUTF8(sqlite3_column_text(stmt, 1)) ?? "";
                long arrivalFt = sqlite3_column_int64(stmt, 2);
                string xml = Marshal.PtrToStringUTF8(sqlite3_column_text(stmt, 3)) ?? "";

                DateTime arrival = DateTime.Now;
                if (arrivalFt > 0) try { arrival = DateTime.FromFileTime(arrivalFt); } catch { }

                string title = "", body = "", launch = "";
                try
                {
                    if (!string.IsNullOrWhiteSpace(xml) && xml.TrimStart().StartsWith('<'))
                    {
                        var doc = XDocument.Parse(xml);
                        launch = doc.Root?.Attribute("launch")?.Value ?? "";
                        var texts = doc.Descendants("text").Select(e => e.Value.Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
                        if (texts.Count > 0) title = texts[0];
                        if (texts.Count > 1) body = string.Join(" • ", texts.Skip(1).Distinct());
                    }
                }
                catch { }

                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body)) continue;
                list.Add(new WindowsToastInfo(id, FormatNotificationAppName(rawApp), title, body, arrival, launch));
            }
        }
        catch { }
        finally
        {
            if (stmt != IntPtr.Zero) try { sqlite3_finalize(stmt); } catch { }
            if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { }
        }
        return list;
    }

    private static string FormatNotificationAppName(string primaryId)
    {
        if (string.IsNullOrWhiteSpace(primaryId)) return "Windows";
        string low = primaryId.ToLowerInvariant();
        if (low.Contains("screensketch")) return "Snipping Tool";
        if (low.Contains("visualstudiocode")) return "VS Code";
        if (low.Contains("chrome")) return "Chrome";
        if (low.Contains("msedge")) return "Edge";
        if (low.Contains("discord")) return "Discord";
        if (low.Contains("spotify")) return "Spotify";
        if (low.Contains("whatsapp")) return "WhatsApp";
        if (low.Contains("telegram")) return "Telegram";
        if (low.Contains("windows.systemtoast") || low.Contains("microsoft.windows")) return "Windows";
        string clean = primaryId.Split('!')[0];
        int us = clean.IndexOf('_');
        if (us > 0) clean = clean[..us];
        int dot = clean.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < clean.Length) clean = clean[(dot + 1)..];
        return string.IsNullOrWhiteSpace(clean) ? "App" : clean;
    }

    public static bool GetWindowsDndEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings");
            if (k?.GetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED") is int v)
                return v == 0;
        }
        catch { }
        return false;
    }

    public static bool SetWindowsDndEnabled(bool enableDnd)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings");
            k?.SetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED", enableDnd ? 0 : 1, RegistryValueKind.DWord);
            SendMessageTimeoutW(new IntPtr(0xFFFF), 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, "Policy", 2, 200, out _);
            return enableDnd;
        }
        catch { return enableDnd; }
    }

    private static string ReadDeviceId(IntPtr dev)
    {
        IntPtr pStr = IntPtr.Zero;
        try
        {
            // IMMDevice::GetId (slot 5)
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)dev)[5])(dev, &pStr) == 0 && pStr != IntPtr.Zero)
                return Marshal.PtrToStringUni(pStr) ?? "";
        }
        catch { }
        finally { if (pStr != IntPtr.Zero) Marshal.FreeCoTaskMem(pStr); }
        return "";
    }

    private static string ReadFriendlyDeviceName(IntPtr dev)
    {
        IntPtr store = IntPtr.Zero;
        try
        {
            // IMMDevice::OpenPropertyStore (slot 4)
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)dev)[4])(dev, 0, &store) != 0 || store == IntPtr.Zero)
                return "";
            var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            PROPVARIANT pv = default;
            // IPropertyStore::GetValue (slot 5)
            if (((delegate* unmanaged[Stdcall]<IntPtr, PROPERTYKEY*, PROPVARIANT*, int>)(*(IntPtr**)store)[5])(store, &key, &pv) == 0)
            {
                try { if (pv.vt == 31 && pv.ptrVal != IntPtr.Zero) return Marshal.PtrToStringUni(pv.ptrVal) ?? ""; }
                finally { PropVariantClear(ref pv); }
            }
        }
        catch { }
        finally { SafeComRelease(ref store); }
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

    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint v, IntPtr r, out uint nv, out IntPtr h);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr h, IntPtr r);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr h, IntPtr r, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanScan(IntPtr h, in Guid g, IntPtr ssid, IntPtr ie, IntPtr r);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetAvailableNetworkList(IntPtr h, in Guid g, uint f, IntPtr r, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetProfileList(IntPtr h, in Guid g, IntPtr r, out IntPtr list);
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

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string? enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInfo(IntPtr devInfo, uint idx, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDevicePropertyW(IntPtr devInfo, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint propType, byte[] buf, uint bufSize, out uint reqSize, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr devInfo, ref SP_DEVINFO_DATA data, [Out] char[] id, uint idSize, out uint reqSize);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);

    [DllImport("combase.dll")] private static extern int RoInitialize(int initType);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(string filename, out IntPtr db, int flags, IntPtr zVfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, string sql, int nByte, out IntPtr stmt, IntPtr tail);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern long sqlite3_column_int64(IntPtr stmt, int col);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, IntPtr topo);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(IntPtr reqPacket);
    [DllImport("user32.dll")] private static extern int DisplayConfigSetDeviceInfo(IntPtr setPacket);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("shell32.dll", EntryPoint = "#261", CharSet = CharSet.Unicode)] private static extern int SHGetUserPicturePathEx(string? username, uint flags, string? desiredSrcExt, StringBuilder path, uint pathLen, IntPtr srcPath, uint srcPathLen);
    [DllImport("secur32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserNameExW(int nameFormat, StringBuilder lpNameBuffer, ref uint lpnSize);

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr r, out IntPtr g);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr r, ref Guid g);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateFileW(string name, uint acc, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr inBuf, int inSz, ref DISPLAY_BRIGHTNESS outBuf, int outSz, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DeviceIoControl(IntPtr h, uint code, ref DISPLAY_BRIGHTNESS inBuf, int inSz, IntPtr outBuf, int outSz, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint acc, bool inh, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, uint f, [Out] char[] buf, ref uint sz);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, in Guid riid, out IntPtr ppv);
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
