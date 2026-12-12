using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WonderWidgets.SDK;

/// <summary>
/// Reusable zero-allocation layered desktop widget window for any Wonder Widgets addon.
/// Supports Desktop Wallpaper parenting (SHELLDLL_DefView), Normal, or Always on Top,
/// drag-to-move when unlocked, and double-click-only to open Settings (no right-click menu).
/// </summary>
public sealed unsafe class LayeredWidgetWindow : Form
{
    private IntPtr _hdcMem;
    private IntPtr _hDib;
    private IntPtr _hOldBmp;
    private IntPtr _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;
    private int _surfW, _surfH;

    private bool _lockPosition = true;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool LockPosition
    {
        get => _lockPosition;
        set
        {
            _lockPosition = value;
            ApplyClickThrough();
        }
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string LayerMode { get; set; } = "Desktop Wallpaper";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public byte MasterOpacity { get; set; } = 255;

    public event Action<int, int>? PositionChanged;
    public event Action<Graphics, int, int>? RenderFrame;
    public event Action? DisplaySettingsChanged;

    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_DPICHANGED = 0x02E0;
    private int _lastX, _lastY, _lastW, _lastH;

    public LayeredWidgetWindow(string title, int x, int y, int w, int h)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        _lastX = x;
        _lastY = y;
        _lastW = Math.Max(32, w);
        _lastH = Math.Max(32, h);
        Location = new Point(x, y);
        Size = new Size(_lastW, _lastH);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
            if (_lockPosition) cp.ExStyle |= Win32.WS_EX_TRANSPARENT;
            return cp;
        }
    }

    private void ApplyClickThrough()
    {
        if (!IsHandleCreated || IsDisposed) return;
        nint ex = Win32.GetWindowLongPtr(Handle, Win32.GWL_EXSTYLE);
        if (_lockPosition) ex |= Win32.WS_EX_TRANSPARENT;
        else ex &= ~Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(Handle, Win32.GWL_EXSTYLE, ex);
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ApplyLayerMode(Left, Top, Width, Height);
    }

    public void ApplyLayerMode(int x, int y, int w, int h)
    {
        if (!IsHandleCreated || IsDisposed) return;

        // Use pure Win32 SetParent + SetWindowPos (never WinForms TopMost which recreates the handle!)
        if (LayerMode == "Desktop Wallpaper")
        {
            Win32.SetWindowPos(Handle, Win32.HWND_NOTOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE);
            IntPtr sv = Win32.FindDesktopShellView();
            if (sv != IntPtr.Zero)
                Win32.SetParent(Handle, sv);
            Win32.SetWindowPos(Handle, Win32.HWND_TOP, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }
        else if (LayerMode == "Always on Top")
        {
            Win32.SetParent(Handle, IntPtr.Zero);
            Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }
        else
        {
            Win32.SetParent(Handle, IntPtr.Zero);
            Win32.SetWindowPos(Handle, Win32.HWND_NOTOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            Win32.SetWindowPos(Handle, Win32.HWND_TOP, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }

        Win32.ShowWindow(Handle, Win32.SW_SHOWNOACTIVATE);
        UpdateBoundsAndRedraw(x, y, w, h);
    }

    public void UpdateBoundsAndRedraw(int x, int y, int w, int h)
    {
        if (!IsHandleCreated || IsDisposed) return;
        w = Math.Max(32, w);
        h = Math.Max(32, h);
        _lastX = x;
        _lastY = y;
        _lastW = w;
        _lastH = h;

        // Render and move+resize ATOMICALLY in one UpdateLayeredWindow call -> zero visual bounce!
        if (_surfW != w || _surfH != h || _surfaceGfx == null)
            CreateSurface(w, h);

        if (_surfaceGfx == null || _pBits == IntPtr.Zero) return;

        new Span<byte>((void*)_pBits, _surfW * _surfH * 4).Clear();
        if (MasterOpacity > 0)
            RenderFrame?.Invoke(_surfaceGfx, _surfW, _surfH);

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        var ptDst = new Win32.POINT { X = x, Y = y };
        var size = new Win32.SIZE { CX = _surfW, CY = _surfH };
        var ptSrc = new Win32.POINT { X = 0, Y = 0 };
        var blend = new Win32.BLENDFUNCTION
        {
            BlendOp = Win32.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = MasterOpacity,
            AlphaFormat = Win32.AC_SRC_ALPHA
        };
        Win32.UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref size, _hdcMem, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);

        if (MasterOpacity == 0)
            ReleaseSurface();
    }

    /// <summary>Releases the backing GDI DIB surface when hidden so DWM and process memory stay minimal.</summary>
    public void ReleaseSurface()
    {
        DisposeSurface();
        _surfW = 0;
        _surfH = 0;
    }

    public void Redraw()
    {
        if (!IsHandleCreated || IsDisposed) return;
        int w = _lastW > 0 ? _lastW : (_surfW > 0 ? _surfW : Math.Max(32, Width));
        int h = _lastH > 0 ? _lastH : (_surfH > 0 ? _surfH : Math.Max(32, Height));
        UpdateBoundsAndRedraw(_lastX, _lastY, w, h);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case Win32.WM_LBUTTONDOWN:
                if (!_lockPosition)
                {
                    Win32.ReleaseCapture();
                    Win32.PostMessage(Handle, Win32.WM_NCLBUTTONDOWN, (IntPtr)Win32.HTCAPTION, IntPtr.Zero);
                }
                return;

            case Win32.WM_EXITSIZEMOVE:
                if (Left > -10000 && Top > -10000)
                {
                    _lastX = Left;
                    _lastY = Top;
                    PositionChanged?.Invoke(Left, Top);
                }
                break;

            case WM_DISPLAYCHANGE:
            case WM_DPICHANGED:
                BeginInvoke(() => DisplaySettingsChanged?.Invoke());
                break;
        }
        base.WndProc(ref m);
    }

    private void CreateSurface(int w, int h)
    {
        DisposeSurface();
        _surfW = w;
        _surfH = h;

        var bmi = new Win32.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        _hdcMem = Win32.CreateCompatibleDC(hdcScreen);
        _hDib = Win32.CreateDIBSection(_hdcMem, ref bmi, 0, out _pBits, IntPtr.Zero, 0);
        _hOldBmp = Win32.SelectObject(_hdcMem, _hDib);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);

        _surfaceBmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _pBits);
        _surfaceGfx = Graphics.FromImage(_surfaceBmp);
        _surfaceGfx.SmoothingMode = SmoothingMode.HighQuality;
        _surfaceGfx.PixelOffsetMode = PixelOffsetMode.HighQuality;
        _surfaceGfx.InterpolationMode = InterpolationMode.HighQualityBicubic;
        _surfaceGfx.TextRenderingHint = TextRenderingHint.AntiAlias;
        _surfaceGfx.CompositingQuality = CompositingQuality.HighQuality;
    }

    private void DisposeSurface()
    {
        _surfaceGfx?.Dispose();
        _surfaceBmp?.Dispose();
        _surfaceGfx = null;
        _surfaceBmp = null;
        if (_hdcMem != IntPtr.Zero)
        {
            if (_hOldBmp != IntPtr.Zero) Win32.SelectObject(_hdcMem, _hOldBmp);
            if (_hDib != IntPtr.Zero) Win32.DeleteObject(_hDib);
            Win32.DeleteDC(_hdcMem);
            _hdcMem = IntPtr.Zero; _hDib = IntPtr.Zero; _hOldBmp = IntPtr.Zero; _pBits = IntPtr.Zero;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) DisposeSurface();
        base.Dispose(disposing);
    }
}
