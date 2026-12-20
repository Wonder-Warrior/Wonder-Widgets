using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderDockAddon;

/// <summary>
/// Hardware-accelerated live window preview popup using DWM thumbnails (DwmRegisterThumbnail).
/// Renders real-time GPU-composited previews of running windows with zero CPU/RAM bitmap capture.
/// </summary>
internal sealed class DockPreviewPopup : Form
{
    private sealed class PreviewSlot
    {
        public IntPtr SourceHwnd;
        public IntPtr ThumbHandle;
        public string Title = "";
        public Rectangle CardRect;
        public Rectangle ThumbRect;
        public Rectangle CloseRect;
    }

    private readonly Action<IntPtr> _onActivateWindow;
    private readonly Action<IntPtr> _onCloseWindow;

    private WonderDockConfig _cfg = new();
    private string _currentItemKey = "";
    private readonly List<PreviewSlot> _slots = [];
    private int _hoveredSlot = -1;
    private int _hoveredClose = -1;

    private readonly Font _titleFont = new("Segoe UI Semibold", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly StringFormat _leftFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };

    private const int CardW = 224;
    private const int HeaderH = 26;
    private const int ThumbH = 128;
    private const int CardH = HeaderH + ThumbH + 8;
    private const int OuterPad = 8;
    private const int CardGap = 8;

    public bool IsCursorInside => Visible && !IsDisposed && Rectangle.Inflate(Bounds, 6, 12).Contains(Cursor.Position);
    public string CurrentItemKey => _currentItemKey;

    public DockPreviewPopup(Action<IntPtr> onActivateWindow, Action<IntPtr> onCloseWindow)
    {
        _onActivateWindow = onActivateWindow;
        _onCloseWindow = onCloseWindow;

        Text = "Wonder Widgets - Window Preview";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(14, 20, 16);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | 0x00000008 /* WS_EX_TOPMOST */;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDwmFrameStyle();
    }

    private void ApplyDwmFrameStyle()
    {
        if (!IsHandleCreated) return;
        try
        {
            int roundPref = 2; // DWMWCP_ROUND (hardware anti-aliased Win11 corners + drop shadow)
            DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref roundPref, sizeof(int));

            Color bd = WonderTheme.FromHex(_cfg.BorderColor, 255);
            int colorRef = bd.R | (bd.G << 8) | (bd.B << 16);
            DwmSetWindowAttribute(Handle, 34 /* DWMWA_BORDER_COLOR */, ref colorRef, sizeof(int));
        }
        catch { }
    }

    public void ShowForItem(DockItemModel item, Point anchorScreenPt, WonderDockConfig cfg)
    {
        if (IsDisposed) return;
        if (!item.IsRunning || item.Windows.Count == 0)
        {
            HidePreview();
            return;
        }

        _cfg = cfg;
        Color bg = WonderTheme.FromHex(cfg.BgColor, 255);
        if (BackColor != bg) BackColor = bg;

        var validHwnds = item.Windows.Where(h => h != IntPtr.Zero && IsWindow(h)).Take(4).ToList();
        if (validHwnds.Count == 0)
        {
            HidePreview();
            return;
        }

        bool sameItem = Visible && _currentItemKey == item.Key &&
                        _slots.Count == validHwnds.Count &&
                        _slots.Select(s => s.SourceHwnd).SequenceEqual(validHwnds);

        int totalW = OuterPad * 2 + validHwnds.Count * CardW + (validHwnds.Count - 1) * CardGap;
        int totalH = OuterPad * 2 + CardH;

        var scr = Screen.PrimaryScreen!.Bounds;
        int x = Math.Clamp(anchorScreenPt.X - totalW / 2, scr.Left + 8, scr.Right - totalW - 8);
        int y = cfg.Position switch
        {
            "Top"   => Math.Min(scr.Bottom - totalH - 8, anchorScreenPt.Y + 8),
            "Left"  => Math.Clamp(anchorScreenPt.Y - totalH / 2, scr.Top + 8, scr.Bottom - totalH - 8),
            "Right" => Math.Clamp(anchorScreenPt.Y - totalH / 2, scr.Top + 8, scr.Bottom - totalH - 8),
            _       => Math.Max(scr.Top + 8, anchorScreenPt.Y - totalH - 8)
        };
        if (cfg.Position == "Left") x = Math.Min(scr.Right - totalW - 8, anchorScreenPt.X + 8);
        else if (cfg.Position == "Right") x = Math.Max(scr.Left + 8, anchorScreenPt.X - totalW - 8);

        if (sameItem)
        {
            if (Math.Abs(Left - x) > 2 || Math.Abs(Top - y) > 2)
                Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, x, y, totalW, totalH, Win32.SWP_NOACTIVATE);
            return;
        }

        UnregisterThumbnails();
        _currentItemKey = item.Key;
        _hoveredSlot = -1;
        _hoveredClose = -1;

        Size = new Size(totalW, totalH);
        Location = new Point(x, y);
        if (!Visible)
        {
            Show();
            Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, x, y, totalW, totalH, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }
        else
        {
            Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, x, y, totalW, totalH, Win32.SWP_NOACTIVATE);
        }
        ApplyDwmFrameStyle();

        for (int i = 0; i < validHwnds.Count; i++)
        {
            IntPtr hwnd = validHwnds[i];
            int cx = OuterPad + i * (CardW + CardGap);
            int cy = OuterPad;
            var cardR = new Rectangle(cx, cy, CardW, CardH);
            var thumbArea = new Rectangle(cx + 4, cy + HeaderH + 2, CardW - 8, ThumbH);
            var closeR = new Rectangle(cardR.Right - 22, cy + 4, 18, 18);

            string title = GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) title = item.DisplayName;

            IntPtr thumb = IntPtr.Zero;
            if (DwmRegisterThumbnail(Handle, hwnd, out thumb) == 0 && thumb != IntPtr.Zero)
            {
                Rectangle fitted = FitThumbnailRect(thumb, thumbArea);
                var props = new DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
                    rcDestination = new Win32.RECT { Left = fitted.Left, Top = fitted.Top, Right = fitted.Right, Bottom = fitted.Bottom },
                    opacity = 255,
                    fVisible = true,
                    fSourceClientAreaOnly = false
                };
                DwmUpdateThumbnailProperties(thumb, ref props);
            }

            _slots.Add(new PreviewSlot
            {
                SourceHwnd = hwnd,
                ThumbHandle = thumb,
                Title = title,
                CardRect = cardR,
                ThumbRect = thumbArea,
                CloseRect = closeR
            });
        }

        Invalidate();
    }

    public void HidePreview()
    {
        UnregisterThumbnails();
        _currentItemKey = "";
        _hoveredSlot = -1;
        _hoveredClose = -1;
        if (Visible && !IsDisposed) Hide();
    }

    private void UnregisterThumbnails()
    {
        foreach (var s in _slots)
        {
            if (s.ThumbHandle != IntPtr.Zero)
            {
                try { DwmUnregisterThumbnail(s.ThumbHandle); } catch { }
                s.ThumbHandle = IntPtr.Zero;
            }
        }
        _slots.Clear();
    }

    private static Rectangle FitThumbnailRect(IntPtr thumb, Rectangle area)
    {
        if (DwmQueryThumbnailSourceSize(thumb, out PSIZE src) != 0 || src.x <= 0 || src.y <= 0)
            return area;

        float scale = MathF.Min(area.Width / (float)src.x, area.Height / (float)src.y);
        int w = Math.Max(16, (int)MathF.Round(src.x * scale));
        int h = Math.Max(16, (int)MathF.Round(src.y * scale));
        int x = area.X + (area.Width - w) / 2;
        int y = area.Y + (area.Height - h) / 2;
        return new Rectangle(x, y, w, h);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int nextSlot = -1, nextClose = -1;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (_slots[i].CardRect.Contains(e.Location))
            {
                nextSlot = i;
                if (_slots[i].CloseRect.Contains(e.Location))
                    nextClose = i;
                break;
            }
        }

        if (nextSlot != _hoveredSlot || nextClose != _hoveredClose)
        {
            _hoveredSlot = nextSlot;
            _hoveredClose = nextClose;
            Cursor = nextSlot >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredSlot != -1 || _hoveredClose != -1)
        {
            _hoveredSlot = -1;
            _hoveredClose = -1;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        for (int i = 0; i < _slots.Count; i++)
        {
            var s = _slots[i];
            if (s.CloseRect.Contains(e.Location))
            {
                IntPtr hwnd = s.SourceHwnd;
                HidePreview();
                _onCloseWindow(hwnd);
                return;
            }
            if (s.CardRect.Contains(e.Location))
            {
                IntPtr hwnd = s.SourceHwnd;
                HidePreview();
                _onActivateWindow(hwnd);
                return;
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        Color bg = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color accent = WonderTheme.FromHex(_cfg.AccentColor, 255);
        Color text = Color.FromArgb(242, 248, 244);
        Color muted = Color.FromArgb(165, 185, 172);

        g.Clear(bg);

        for (int i = 0; i < _slots.Count; i++)
        {
            var s = _slots[i];
            bool hov = i == _hoveredSlot;
            bool closeHov = i == _hoveredClose;

            // Subtle Fluent card background
            using (var cp = WonderTheme.RoundRect(s.CardRect, 8f))
            {
                using var cb = new SolidBrush(Color.FromArgb(hov ? 26 : 12, hov ? accent : Color.White));
                g.FillPath(cb, cp);
                if (hov)
                {
                    using var pen = new Pen(Color.FromArgb(110, accent), 1f);
                    g.DrawPath(pen, cp);
                }
            }

            // Window title
            var titleR = new RectangleF(s.CardRect.X + 8, s.CardRect.Y + 3, s.CardRect.Width - 34, HeaderH - 4);
            using (var tb = new SolidBrush(hov ? text : muted))
                g.DrawString(s.Title, _titleFont, tb, titleR, _leftFmt);

            // Close button (×)
            if (hov || closeHov)
            {
                using var xp = WonderTheme.RoundRect(s.CloseRect, 5f);
                if (closeHov)
                {
                    using var xb = new SolidBrush(Color.FromArgb(200, 232, 65, 65));
                    g.FillPath(xb, xp);
                }
                using var xpen = new Pen(closeHov ? Color.White : muted, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                int cx = s.CloseRect.X + s.CloseRect.Width / 2;
                int cy = s.CloseRect.Y + s.CloseRect.Height / 2;
                g.DrawLine(xpen, cx - 3.5f, cy - 3.5f, cx + 3.5f, cy + 3.5f);
                g.DrawLine(xpen, cx + 3.5f, cy - 3.5f, cx - 3.5f, cy + 3.5f);
            }
        }
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        int len = GetWindowTextLengthW(hwnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UnregisterThumbnails();
            _titleFont.Dispose();
            _leftFmt.Dispose();
        }
        base.Dispose(disposing);
    }

    private const uint DWM_TNP_RECTDESTINATION = 0x00000001;
    private const uint DWM_TNP_OPACITY = 0x00000004;
    private const uint DWM_TNP_VISIBLE = 0x00000008;
    private const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;

    [StructLayout(LayoutKind.Sequential)] private struct PSIZE { public int x, y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public Win32.RECT rcDestination;
        public Win32.RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out PSIZE size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
}
