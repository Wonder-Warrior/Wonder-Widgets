using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WonderStreamDeckAddon;

/// <summary>
/// Ultra-lightweight Win32 WH_KEYBOARD_LL global hook with AHK-grade reliability:
/// - Zero slow Win32 calls inside the hook callback (screen rotation cached on DisplaySettingsChanged)
/// - Ignores ONLY our own synthetic key events (tagged with MagicExtraInfo), never hardware/driver macro keys
/// - Tracks swallowed keys cleanly across KEYDOWN/SYSKEYDOWN and KEYUP/SYSKEYUP so original keys never leak
/// - Injects AHK-style #MenuMaskKey (VK 0xE8) when swallowing Alt/Win hotkeys so menus/Start never pop open
/// - Supports arbitrary keys, modifier combinations, and live key-capture mode
/// </summary>
internal sealed class GlobalKeyHook : IDisposable
{
    public static readonly UIntPtr MagicExtraInfo = (UIntPtr)0x57575344; // "WWSD"

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const int VK_NUMLOCK = 0x90;
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;
    private const int VK_LSHIFT = 0xA0;
    private const int VK_RSHIFT = 0xA1;
    private const int VK_LCONTROL = 0xA2;
    private const int VK_RCONTROL = 0xA3;
    private const int VK_LMENU = 0xA4;
    private const int VK_RMENU = 0xA5;
    private const byte VK_MENU_MASK = 0xE8; // Unassigned VK used by AHK #MenuMaskKey

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    public readonly record struct KeyEvent(
        int VkCode,
        bool Ctrl,
        bool Alt,
        bool Shift,
        bool Win,
        bool IsRepeat,
        bool NumLockOn,
        bool ScreenInverted);

    private readonly LowLevelKeyboardProc _proc;
    private readonly Func<KeyEvent, bool> _onKeyDown;
    private readonly HashSet<int> _swallowedKeys = new();
    private IntPtr _hookId;
    private volatile bool _cachedInverted;

    private Action<string?>? _captureCallback;
    private Control? _captureMarshal;

    public GlobalKeyHook(Func<KeyEvent, bool> onKeyDown)
    {
        _onKeyDown = onKeyDown;
        _proc = HookCallback;
    }

    public bool IsInstalled => _hookId != IntPtr.Zero;
    public bool IsCapturing => _captureCallback != null;
    public string LastKeySummary { get; private set; } = "";

    public void BeginCapture(Control? marshal, Action<string?> onCaptured)
    {
        _captureMarshal = marshal;
        _captureCallback = onCaptured;
    }

    public void CancelCapture()
    {
        _captureCallback = null;
        _captureMarshal = null;
    }

    public void Install()
    {
        if (_hookId != IntPtr.Zero) return;
        RefreshScreenOrientation();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        IntPtr hMod = curMod != null ? GetModuleHandleW(curMod.ModuleName) : IntPtr.Zero;
        _hookId = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, hMod, 0);
        if (_hookId == IntPtr.Zero)
            _hookId = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
    }

    public void Uninstall()
    {
        CancelCapture();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
        _swallowedKeys.Clear();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => RefreshScreenOrientation();

    public void RefreshScreenOrientation()
    {
        _cachedInverted = QueryScreenInverted();
    }

    public static bool IsNumLockOn() => (GetKeyState(VK_NUMLOCK) & 1) != 0;

    public static bool IsScreenInverted() => QueryScreenInverted();

    private static bool QueryScreenInverted()
    {
        try
        {
            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (EnumDisplaySettingsW(null, -1, ref dm))
                return dm.dmDisplayOrientation == 2; // DMDO_180
        }
        catch { }
        return false;
    }

    private static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static bool IsModifierVk(int vk) => vk is
        VK_SHIFT or VK_LSHIFT or VK_RSHIFT or
        VK_CONTROL or VK_LCONTROL or VK_RCONTROL or
        VK_MENU or VK_LMENU or VK_RMENU or
        VK_LWIN or VK_RWIN;

    private static void SendMenuMaskKey()
    {
        // Prevents Windows from opening the Start Menu (Win) or activating app menu bars (Alt)
        // when a Win+Key or Alt+Key shortcut is swallowed.
        keybd_event(VK_MENU_MASK, 0, 0, MagicExtraInfo);
        keybd_event(VK_MENU_MASK, 0, KEYEVENTF_KEYUP, MagicExtraInfo);
    }

    public static string FormatKeyCombo(int vk, bool ctrl, bool alt, bool shift, bool win)
    {
        string baseName = VkToName(vk);
        if (string.IsNullOrEmpty(baseName)) return "";
        var parts = new List<string>(5);
        if (ctrl)  parts.Add("Ctrl");
        if (alt)   parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (win)   parts.Add("Win");
        parts.Add(baseName);
        return string.Join("+", parts);
    }

    public static string VkToName(int vk)
    {
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x60 and <= 0x69) return $"Numpad{vk - 0x60}";
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x6F}";

        return vk switch
        {
            0x5D => "AppsKey",
            0x6A => "Numpad*",
            0x6B => "Numpad+",
            0x6D => "Numpad-",
            0x6E => "Numpad.",
            0x6F => "Numpad/",
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrintScreen",
            0x2D => "Insert",
            0x2E => "Delete",
            0x91 => "ScrollLock",
            0xA6 => "BrowserBack",
            0xA7 => "BrowserForward",
            0xA8 => "BrowserRefresh",
            0xAD => "VolumeMute",
            0xAE => "VolumeDown",
            0xAF => "VolumeUp",
            0xB0 => "MediaNext",
            0xB1 => "MediaPrev",
            0xB2 => "MediaStop",
            0xB3 => "MediaPlayPause",
            0xB4 => "LaunchMail",
            0xB5 => "LaunchMedia",
            0xB6 => "LaunchApp1",
            0xB7 => "LaunchApp2",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _    => $"VK_0x{vk:X2}"
        };
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

            // Ignore ONLY our own synthetic key injections (tagged with MagicExtraInfo),
            // so hardware macro pads / drivers / remappers still work and get swallowed cleanly.
            if (info.dwExtraInfo != MagicExtraInfo)
            {
                int vk = (int)info.vkCode;

                if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                {
                    if (_swallowedKeys.Remove(vk))
                        return (IntPtr)1;
                }
                else if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    bool ctrl  = IsKeyDown(VK_CONTROL) || IsKeyDown(VK_LCONTROL) || IsKeyDown(VK_RCONTROL);
                    bool alt   = IsKeyDown(VK_MENU)    || IsKeyDown(VK_LMENU)    || IsKeyDown(VK_RMENU);
                    bool shift = IsKeyDown(VK_SHIFT)   || IsKeyDown(VK_LSHIFT)   || IsKeyDown(VK_RSHIFT);
                    bool win   = IsKeyDown(VK_LWIN)    || IsKeyDown(VK_RWIN);

                    // 1. Live key capture mode (+ Add Key / Rebind)
                    var cap = _captureCallback;
                    if (cap != null)
                    {
                        if (IsModifierVk(vk))
                            return CallNextHookEx(_hookId, nCode, wParam, lParam);

                        var marshal = _captureMarshal;
                        _captureCallback = null;
                        _captureMarshal = null;
                        _swallowedKeys.Add(vk);
                        if (alt || win) SendMenuMaskKey();

                        string? captured = (vk == VK_ESCAPE && !ctrl && !alt && !shift && !win)
                            ? null
                            : FormatKeyCombo(vk, ctrl, alt, shift, win);

                        if (marshal != null && !marshal.IsDisposed && marshal.IsHandleCreated)
                            marshal.BeginInvoke(() => cap(captured));
                        else
                            cap(captured);

                        return (IntPtr)1;
                    }

                    // 2. Normal hotkey dispatch (zero slow Win32 calls — uses cached orientation!)
                    if (!IsModifierVk(vk))
                    {
                        bool isRepeat = _swallowedKeys.Contains(vk);
                        var ev = new KeyEvent(vk, ctrl, alt, shift, win, isRepeat, IsNumLockOn(), _cachedInverted);
                        bool swallowed = _onKeyDown(ev);
                        if (swallowed)
                        {
                            _swallowedKeys.Add(vk);
                            if (alt || win) SendMenuMaskKey();
                            LastKeySummary = $"{FormatKeyCombo(vk, ctrl, alt, shift, win)} (Swallowed)";
                            return (IntPtr)1;
                        }
                    }
                }
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose() => Uninstall();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);
}
