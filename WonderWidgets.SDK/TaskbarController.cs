using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WonderWidgets.SDK;

/// <summary>
/// Process-wide, owner-ref-counted Windows taskbar hider. When hidden it also switches the taskbar
/// app-bar to auto-hide and expands every monitor's work area to its full bounds, so maximized
/// windows fill the entire screen instead of leaving an empty strip where the taskbar used to be.
/// </summary>
public static class TaskbarController
{
    private static readonly object _lock = new();
    private static readonly HashSet<string> _owners = new(StringComparer.OrdinalIgnoreCase);
    private static bool _hidden;
    private static int _originalState = -1;

    static TaskbarController()
    {
        // Never leave the user without a taskbar / with a stretched work area if the app exits
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            lock (_lock)
            {
                if (!_hidden) return;
                try { Apply(false); } catch { }
                _hidden = false;
                _owners.Clear();
            }
        };
    }

    public static void SetHidden(string owner, bool hide)
    {
        lock (_lock)
        {
            if (hide) _owners.Add(owner); else _owners.Remove(owner);
            bool want = _owners.Count > 0;
            if (want == _hidden) return;
            try { Apply(want); } catch { }
            _hidden = want;
        }
    }

    private static void Apply(bool hide)
    {
        IntPtr tray = FindWindow("Shell_TrayWnd", null);

        if (tray != IntPtr.Zero)
        {
            var abd = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
            if (hide)
            {
                if (_originalState < 0)
                    _originalState = (int)SHAppBarMessage(ABM_GETSTATE, ref abd);
                abd.lParam = (IntPtr)ABS_AUTOHIDE;
            }
            else
            {
                abd.lParam = (IntPtr)(_originalState < 0 ? ABS_ALWAYSONTOP : _originalState);
                _originalState = -1;
            }
            SHAppBarMessage(ABM_SETSTATE, ref abd);
        }

        int cmd = hide ? SW_HIDE : SW_SHOW;
        if (tray != IntPtr.Zero) ShowWindow(tray, cmd);
        IntPtr sec = IntPtr.Zero;
        while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            ShowWindow(sec, cmd);

        if (hide)
        {
            // Reclaim the strip Explorer reserved for the taskbar on every monitor
            foreach (var scr in Screen.AllScreens)
            {
                var b = scr.Bounds;
                var rc = new RECT { Left = b.Left, Top = b.Top, Right = b.Right, Bottom = b.Bottom };
                SystemParametersInfo(SPI_SETWORKAREA, 0, ref rc, SPIF_SENDCHANGE);
            }
        }
        else
        {
            // Explorer recomputes the reserved work area once the app-bar state is restored
            var rc = new RECT();
            SystemParametersInfo(SPI_SETWORKAREA, 0, ref rc, SPIF_SENDCHANGE);
        }
    }

    private const uint ABM_GETSTATE = 0x4;
    private const uint ABM_SETSTATE = 0xA;
    private const int ABS_AUTOHIDE = 0x1;
    private const int ABS_ALWAYSONTOP = 0x2;
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const uint SPI_SETWORKAREA = 0x002F;
    private const uint SPIF_SENDCHANGE = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")] private static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfo(uint action, uint param, ref RECT rc, uint winIni);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
}
