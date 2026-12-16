using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

/// <summary>
/// Per-pixel alpha, click-through rich tooltip for Fancy Toolbar modules.
/// Supports crisp text tooltips (Volume %, Battery time, CPU/RAM/GPU/Disk details, Network/IP)
/// as well as album-art media preview cards. Releases its DIB surface when hidden.
/// </summary>
internal sealed unsafe class ToolbarTooltipPopup : Form
{
    private IntPtr _hdcMem, _hDib, _hOldBmp, _pBits;
    private Bitmap? _surfaceBmp;
    private Graphics? _surfaceGfx;
    private int _surfW, _surfH;

    private string _currentKey = "";
    private Font _titleFont = ToolbarFonts.Create("Segoe UI Variable Text", 12f, semibold: true);
    private Font _subFont = ToolbarFonts.Create("Segoe UI Variable Text", 10.5f);
    private string _cachedFontFamily = "Segoe UI Variable Text";
    private readonly StringFormat _leftFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };

    public ToolbarTooltipPopup()
    {
        Text = "Wonder Widgets - Toolbar Tooltip";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TRANSPARENT | 0x00000008 /* WS_EX_TOPMOST */;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    public void ShowTooltip(
        string key,
        string title,
        string? subtitle,
        Bitmap? thumbnail,
        Point anchorScreenPt,
        Rectangle screenBounds,
        bool openUpward,
        WonderToolbarConfig cfg)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(title)) { HideTooltip(); return; }

        string fam = string.IsNullOrWhiteSpace(cfg.FontFamily) ? "Segoe UI Variable Text" : cfg.FontFamily;
        if (!fam.Equals(_cachedFontFamily, StringComparison.OrdinalIgnoreCase))
        {
            _titleFont.Dispose(); _subFont.Dispose();
            _titleFont = ToolbarFonts.Create(fam, 12f, semibold: true);
            _subFont = ToolbarFonts.Create(fam, 10.5f);
            _cachedFontFamily = fam;
            _currentKey = "";
        }

        string fullKey = $"{key}|{title}|{subtitle}|{thumbnail != null}|{anchorScreenPt.X / 4}";
        if (Visible && fullKey == _currentKey) return;
        _currentKey = fullKey;

        bool hasThumb = thumbnail != null;
        int cardW, cardH;
        using (var tmp = new Bitmap(1, 1))
        using (var mg = Graphics.FromImage(tmp))
        {
            float tw = mg.MeasureString(title, _titleFont, 300, StringFormat.GenericTypographic).Width;
            float sw = string.IsNullOrWhiteSpace(subtitle) ? 0f : mg.MeasureString(subtitle, _subFont, 300, StringFormat.GenericTypographic).Width;
            float textMax = MathF.Max(tw, sw);

            if (hasThumb)
            {
                cardW = Math.Clamp((int)MathF.Ceiling(textMax) + 88, 190, 290);
                cardH = 74;
            }
            else
            {
                cardW = Math.Clamp((int)MathF.Ceiling(textMax) + 22, 64, 300);
                cardH = string.IsNullOrWhiteSpace(subtitle) ? 28 : 44;
            }
        }

        const int pad = 10;
        int w = cardW + pad * 2;
        int h = cardH + pad * 2;

        int x = Math.Clamp(anchorScreenPt.X - w / 2, screenBounds.Left + 4, screenBounds.Right - w - 4);
        int y = openUpward
            ? Math.Max(screenBounds.Top + 4, anchorScreenPt.Y - h + 4)
            : Math.Min(screenBounds.Bottom - h - 4, anchorScreenPt.Y - 4);

        if (_surfW != w || _surfH != h || _surfaceGfx == null)
            CreateSurface(w, h);

        Location = new Point(x, y);
        Size = new Size(w, h);
        if (!Visible)
        {
            Show();
            Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }

        new Span<byte>((void*)_pBits, _surfW * _surfH * 4).Clear();
        var g = _surfaceGfx!;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        var cardR = new RectangleF(pad, pad, cardW, cardH);
        Color bg = WonderTheme.FromHex(cfg.BgColor, 255);
        Color textCol = WonderTheme.FromHex(cfg.TextColor, 255);
        Color mutedCol = WonderTheme.FromHex(cfg.MutedColor, 255);

        // Soft shadow
        for (int s = 3; s >= 1; s--)
        {
            float sp = s * 2.2f;
            using var spath = WonderTheme.RoundRect(new RectangleF(cardR.X - sp * 0.6f, cardR.Y + sp * 0.5f, cardR.Width + sp * 1.2f, cardR.Height + sp * 0.7f), 8f + sp * 0.3f);
            using var sbr = new SolidBrush(Color.FromArgb(Math.Clamp(22 - s * 5, 4, 22), 0, 0, 0));
            g.FillPath(sbr, spath);
        }

        using (var path = WonderTheme.RoundRect(cardR, 8f))
        {
            using var br = new SolidBrush(Color.FromArgb(246, Math.Min(255, bg.R + 6), Math.Min(255, bg.G + 8), Math.Min(255, bg.B + 7)));
            g.FillPath(br, path);
            using var rim = new Pen(Color.FromArgb(24, 255, 255, 255), 1f);
            g.DrawPath(rim, path);
        }

        if (hasThumb && thumbnail != null)
        {
            var artR = new RectangleF(cardR.X + 8f, cardR.Y + 8f, 58f, 58f);
            using (var artPath = WonderTheme.RoundRect(artR, 6f))
            {
                var old = g.Clip;
                g.SetClip(artPath);
                g.DrawImage(thumbnail, artR);
                g.Clip = old;
            }

            using (var tb = new SolidBrush(textCol))
                g.DrawString(title, _titleFont, tb, new RectangleF(artR.Right + 10f, cardR.Y + 14f, cardR.Width - 82f, 20f), _leftFmt);
            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                using var sb = new SolidBrush(mutedCol);
                g.DrawString(subtitle, _subFont, sb, new RectangleF(artR.Right + 10f, cardR.Y + 36f, cardR.Width - 82f, 18f), _leftFmt);
            }
        }
        else if (string.IsNullOrWhiteSpace(subtitle))
        {
            using var tb = new SolidBrush(textCol);
            g.DrawString(title, _titleFont, tb, new RectangleF(cardR.X + 10f, cardR.Y, cardR.Width - 20f, cardR.Height), _leftFmt);
        }
        else
        {
            using (var tb = new SolidBrush(textCol))
                g.DrawString(title, _titleFont, tb, new RectangleF(cardR.X + 10f, cardR.Y + 5f, cardR.Width - 20f, 18f), _leftFmt);
            using (var sb = new SolidBrush(mutedCol))
                g.DrawString(subtitle, _subFont, sb, new RectangleF(cardR.X + 10f, cardR.Y + 23f, cardR.Width - 20f, 16f), _leftFmt);
        }

        IntPtr hdcScreen = Win32.GetDC(IntPtr.Zero);
        var ptDst = new Win32.POINT { X = Left, Y = Top };
        var size = new Win32.SIZE { CX = _surfW, CY = _surfH };
        var ptSrc = new Win32.POINT { X = 0, Y = 0 };
        var blend = new Win32.BLENDFUNCTION { BlendOp = Win32.AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = Win32.AC_SRC_ALPHA };
        Win32.UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref size, _hdcMem, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
        Win32.ReleaseDC(IntPtr.Zero, hdcScreen);
    }

    public void HideTooltip()
    {
        _currentKey = "";
        if (Visible && !IsDisposed) Hide();
        DisposeSurface();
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
    }

    private void DisposeSurface()
    {
        _surfaceGfx?.Dispose(); _surfaceGfx = null;
        _surfaceBmp?.Dispose(); _surfaceBmp = null;
        if (_hdcMem != IntPtr.Zero)
        {
            if (_hOldBmp != IntPtr.Zero) Win32.SelectObject(_hdcMem, _hOldBmp);
            if (_hDib != IntPtr.Zero) Win32.DeleteObject(_hDib);
            Win32.DeleteDC(_hdcMem);
            _hdcMem = _hDib = _hOldBmp = _pBits = IntPtr.Zero;
        }
        _surfW = _surfH = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont.Dispose();
            _subFont.Dispose();
            _leftFmt.Dispose();
            DisposeSurface();
        }
        base.Dispose(disposing);
    }
}
