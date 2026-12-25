using System.Runtime;
using System.Runtime.InteropServices;

namespace WonderWidgets.SDK;

public static class Win32
{
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_LAYERED     = 0x00080000;
    public const int WS_EX_TOOLWINDOW  = 0x00000080;
    public const int WS_EX_NOACTIVATE  = 0x08000000;
    public const int GWL_EXSTYLE       = -20;
    public const int GCLP_HICON        = -14;
    public const int GCLP_HICONSM      = -34;

    public const int WM_LBUTTONDOWN     = 0x0201;
    public const int WM_LBUTTONDBLCLK   = 0x0203;
    public const int WM_NCLBUTTONDOWN   = 0x00A1;
    public const int WM_NCLBUTTONDBLCLK = 0x00A3;
    public const int WM_EXITSIZEMOVE    = 0x0232;
    public const int WM_HOTKEY          = 0x0312;
    public const int HTCAPTION          = 2;

    public const uint ULW_ALPHA    = 0x02;
    public const byte AC_SRC_OVER  = 0x00;
    public const byte AC_SRC_ALPHA = 0x01;

    public const uint MOD_ALT      = 0x0001;
    public const uint MOD_CONTROL  = 0x0002;
    public const uint MOD_NOREPEAT = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int CX, CY; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UPDATELAYEREDWINDOWINFO
    {
        public uint cbSize;
        public IntPtr hdcDst;
        public POINT* pptDst;
        public SIZE* psize;
        public IntPtr hdcSrc;
        public POINT* pptSrc;
        public uint crKey;
        public BLENDFUNCTION* pblend;
        public uint dwFlags;
        public RECT* prcDirty;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
    public static extern nint SetClassLongPtr(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    public static readonly IntPtr HWND_TOP       = IntPtr.Zero;
    public static readonly IntPtr HWND_TOPMOST   = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const int  SW_SHOWNOACTIVATE = 4;

    [DllImport("user32.dll")]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    /// <summary>
    /// GPU-composited DWM layered window transform: updates position and global alpha without redrawing or re-uploading pixels.
    /// </summary>
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true, EntryPoint = "UpdateLayeredWindow")]
    public static extern bool UpdateLayeredWindowPositionAndAlpha(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, IntPtr psize,
        IntPtr hdcSrc, IntPtr pprSrc, int crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd, ref UPDATELAYEREDWINDOWINFO pULWInfo);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern unsafe int GetClassName(IntPtr hWnd, char* lpClassName, int nMaxCount);

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    public static extern bool SetProcessWorkingSetSizeEx(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32EmptyWorkingSet(IntPtr hProcess);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    public static IntPtr FindDesktopShellView()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return IntPtr.Zero;
        IntPtr shellView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (shellView != IntPtr.Zero) return shellView;

        EnumWindows((hwnd, _) =>
        {
            IntPtr sv = FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (sv != IntPtr.Zero) { shellView = sv; return false; }
            return true;
        }, IntPtr.Zero);
        if (shellView != IntPtr.Zero) return shellView;

        SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out IntPtr workerw);
        shellView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (shellView == IntPtr.Zero && workerw != IntPtr.Zero)
            shellView = FindWindowEx(workerw, IntPtr.Zero, "SHELLDLL_DefView", null);
        return shellView;
    }

    public static void EnableRoundedDarkFrame(IntPtr hwnd)
    {
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));       // DWMWA_USE_IMMERSIVE_DARK_MODE
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));      // DWMWA_WINDOW_CORNER_PREFERENCE
            int border = 0x001E2822;                                      // DWMWA_BORDER_COLOR (0x00BBGGRR)
            DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
            int caption = 0x000D110E;                                     // DWMWA_CAPTION_COLOR matching BgSidebar
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
            int text = 0x00EAEFE8;                                        // DWMWA_TEXT_COLOR crisp light title
            DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));
        }
        catch { }
    }

    /// <summary>
    /// Fast zero-allocation check returning true when an opaque, visible foreground window
    /// from another process completely covers the given desktop widget rectangle.
    /// Allows Desktop Wallpaper widgets to enter 0% CPU / 0% GPU sleep while invisible.
    /// </summary>
    public static unsafe bool IsDesktopOccludedByForeground(System.Drawing.Rectangle widgetBounds, IntPtr selfHwnd = default)
    {
        if (widgetBounds.Width <= 0 || widgetBounds.Height <= 0) return false;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == selfHwnd) return false;
        if (!IsWindowVisible(fg) || IsIconic(fg)) return false;

        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return false;

        // Ignore layered / potentially translucent windows so transparent terminals never hide widgets
        nint exStyle = GetWindowLongPtr(fg, GWL_EXSTYLE);
        if ((exStyle & WS_EX_LAYERED) != 0) return false;

        // Ignore cloaked UWP / virtual-desktop-hidden windows
        if (DwmGetWindowAttribute(fg, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        // Ignore Windows desktop & taskbar shell classes
        char* clsBuf = stackalloc char[64];
        int len = GetClassName(fg, clsBuf, 64);
        if (len > 0)
        {
            ReadOnlySpan<char> cls = new(clsBuf, len);
            if (cls.Equals("Progman", StringComparison.OrdinalIgnoreCase)
                || cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase)
                || cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
                || cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase)
                || cls.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (DwmGetWindowAttribute(fg, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out RECT r, Marshal.SizeOf<RECT>()) != 0)
        {
            if (!GetWindowRect(fg, out r)) return false;
        }

        // Fast path: maximized window covering the widget's monitor or frame enclosing the widget
        if (r.Left <= widgetBounds.Left + 2
            && r.Top <= widgetBounds.Top + 2
            && r.Right >= widgetBounds.Right - 2
            && r.Bottom >= widgetBounds.Bottom - 2)
            return true;

        if (IsZoomed(fg))
        {
            var fgScr = System.Windows.Forms.Screen.FromHandle(fg).Bounds;
            if (fgScr.IntersectsWith(widgetBounds)
                && r.Right - r.Left >= fgScr.Width - 24
                && r.Bottom - r.Top >= fgScr.Height - 96)
            {
                // Ensure the widget lies inside the maximized window's actual client/work area
                return r.Left <= widgetBounds.Left + 4 && r.Top <= widgetBounds.Top + 4
                    && r.Right >= widgetBounds.Right - 4 && r.Bottom >= widgetBounds.Bottom - 4;
            }
        }

        return false;
    }

    public static void TrimWorkingSet(bool compact = false)
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, compact ? GCCollectionMode.Aggressive : GCCollectionMode.Optimized, blocking: compact, compacting: true);
            if (compact)
                GC.WaitForPendingFinalizers();
            IntPtr proc = GetCurrentProcess();
            SetProcessWorkingSetSizeEx(proc, new IntPtr(-1), new IntPtr(-1), 0);
            K32EmptyWorkingSet(proc);
        }
        catch { }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManagerCom { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
            uint options,
            out uint processId);
    }

    /// <summary>
    /// Properly launches or wakes a Microsoft Store / MSIX packaged app (e.g. Spotify, WhatsApp, Xbox)
    /// via Windows' native IApplicationActivationManager (with explorer shell:AppsFolder fallback).
    /// Unlike direct Process.Start on WindowsApps EXEs (which fails with Access Denied) or raw
    /// ShowWindow on hidden CEF windows (which hangs Spotify), this triggers the app's official
    /// single-instance activation handler cleanly.
    /// </summary>
    public static bool TryActivateStoreApp(string aumidOrShellUri, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(aumidOrShellUri)) return false;
        string aumid = aumidOrShellUri.Trim();
        const string prefix = "shell:AppsFolder\\";
        if (aumid.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            aumid = aumid[prefix.Length..].Trim();
        if (string.IsNullOrWhiteSpace(aumid)) return false;

        try { AllowSetForegroundWindow(0xFFFFFFFF); } catch { }

        IApplicationActivationManager? mgr = null;
        try
        {
            mgr = (IApplicationActivationManager)new ApplicationActivationManagerCom();
            int hr = mgr.ActivateApplication(aumid, string.IsNullOrEmpty(arguments) ? null : arguments, 0 /* AO_NONE */, out _);
            if (hr == 0) return true;
        }
        catch { }
        finally
        {
            if (mgr != null) try { Marshal.ReleaseComObject(mgr); } catch { }
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"{prefix}{aumid}")
            {
                UseShellExecute = false
            });
            return true;
        }
        catch { return false; }
    }
}
