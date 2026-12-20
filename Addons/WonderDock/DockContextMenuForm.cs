using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderDockAddon;

internal sealed record DockMenuEntry(
    string Label,
    Action? OnClick = null,
    bool IsSeparator = false,
    bool IsHeader = false,
    bool IsDanger = false);

/// <summary>
/// Custom Precision Matte (Lime & Obsidian) layered right-click context menu for Wonder Dock.
/// Zero native Win32 ContextMenuStrip chrome, zero idle timers, disposes cleanly on close.
/// </summary>
internal sealed class DockContextMenuForm : Form
{
    private readonly List<DockMenuEntry> _items;
    private readonly Font _font = new("Segoe UI Variable Text", 9.0f, FontStyle.Regular);
    private readonly Font _headerFont = new("Segoe UI Variable Text Semibold", 8.0f, FontStyle.Regular);
    private readonly StringFormat _leftFmt = new()
    {
        Alignment = StringAlignment.Near,
        LineAlignment = StringAlignment.Center,
        Trimming = StringTrimming.EllipsisCharacter,
        FormatFlags = StringFormatFlags.NoWrap
    };

    private int _hoveredIndex = -1;
    private int _logicalW = 212;
    private int _logicalH = 100;

    private const float Pad = 6f;
    private const float RowH = 30f;
    private const float HeaderH = 24f;
    private const float SepH = 9f;

    private float Dpi => Math.Clamp(DeviceDpi / 96f, 1f, 3f);

    public DockContextMenuForm(List<DockMenuEntry> items, Point screenPt)
    {
        _items = items;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;

        ComputeSize();
        var wa = Screen.FromPoint(screenPt).WorkingArea;
        int physW = (int)MathF.Ceiling(_logicalW * Dpi);
        int physH = (int)MathF.Ceiling(_logicalH * Dpi);
        int x = Math.Clamp(screenPt.X, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - physW - 4));
        int y = screenPt.Y - physH;
        if (y < wa.Top + 4) y = Math.Clamp(screenPt.Y, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - physH - 4));
        Bounds = new Rectangle(x, y, physW, physH);

        Deactivate += (_, _) => Close();
        MouseMove += OnMove;
        MouseLeave += (_, _) => { if (_hoveredIndex != -1) { _hoveredIndex = -1; RenderAndCommit(); } };
        MouseUp += OnClick;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00080000 /* WS_EX_LAYERED */ | 0x00000080 /* WS_EX_TOOLWINDOW */;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RenderAndCommit();
        Activate();
    }

    private void ComputeSize()
    {
        float h = Pad * 2f;
        foreach (var it in _items)
            h += it.IsSeparator ? SepH : it.IsHeader ? HeaderH : RowH;
        _logicalW = 216;
        _logicalH = (int)MathF.Ceiling(h);
    }

    private int HitTestRow(Point clientPt)
    {
        float ly = clientPt.Y / Dpi;
        float y = Pad;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            float rh = it.IsSeparator ? SepH : it.IsHeader ? HeaderH : RowH;
            if (!it.IsSeparator && !it.IsHeader && ly >= y && ly < y + rh) return i;
            y += rh;
        }
        return -1;
    }

    private void OnMove(object? sender, MouseEventArgs e)
    {
        int idx = HitTestRow(e.Location);
        if (idx != _hoveredIndex) { _hoveredIndex = idx; RenderAndCommit(); }
    }

    private void OnClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        int idx = HitTestRow(e.Location);
        if (idx >= 0 && idx < _items.Count)
        {
            var act = _items[idx].OnClick;
            Close();
            act?.Invoke();
        }
    }

    private void RenderAndCommit()
    {
        if (IsDisposed || !IsHandleCreated) return;
        float dpi = Dpi;
        int pw = Math.Max(1, (int)MathF.Ceiling(_logicalW * dpi));
        int ph = Math.Max(1, (int)MathF.Ceiling(_logicalH * dpi));
        if (Width != pw || Height != ph) Size = new Size(pw, ph);

        using var bmp = new Bitmap(pw, ph, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.Clear(Color.Transparent);
            g.ScaleTransform(dpi, dpi);

            var full = new RectangleF(0.5f, 0.5f, _logicalW - 1f, _logicalH - 1f);
            using (var gp = WonderTheme.RoundRect(full, 6f))
            {
                using var bg = new SolidBrush(Color.FromArgb(250, 19, 21, 19));
                g.FillPath(bg, gp);
                using var border = new Pen(Color.FromArgb(42, 240, 245, 235), 1f);
                g.DrawPath(border, gp);
            }

            float y = Pad;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.IsSeparator)
                {
                    using var sep = new Pen(Color.FromArgb(24, 240, 245, 235), 1f);
                    g.DrawLine(sep, Pad + 6f, y + 4.5f, _logicalW - Pad - 6f, y + 4.5f);
                    y += SepH;
                    continue;
                }

                if (it.IsHeader)
                {
                    var hr = new RectangleF(Pad + 10f, y, _logicalW - Pad * 2f - 20f, HeaderH);
                    using var hb = new SolidBrush(Color.FromArgb(255, 155, 160, 151));
                    g.DrawString(it.Label.ToUpperInvariant(), _headerFont, hb, hr, _leftFmt);
                    y += HeaderH;
                    continue;
                }

                var rr = new RectangleF(Pad, y, _logicalW - Pad * 2f, RowH);
                if (i == _hoveredIndex)
                {
                    using var hp = WonderTheme.RoundRect(rr, 4f);
                    using var hb = new SolidBrush(it.IsDanger ? Color.FromArgb(46, 217, 75, 75) : Color.FromArgb(255, 27, 30, 27));
                    g.FillPath(hb, hp);
                    using var hbd = new Pen(it.IsDanger ? Color.FromArgb(110, 217, 75, 75) : Color.FromArgb(76, 180, 240, 48), 1f);
                    g.DrawPath(hbd, hp);
                }

                Color fg = it.IsDanger
                    ? Color.FromArgb(255, 217, 75, 75)
                    : (i == _hoveredIndex ? Color.FromArgb(255, 180, 240, 48) : Color.FromArgb(255, 242, 244, 240));

                using (var tb = new SolidBrush(fg))
                    g.DrawString(it.Label, _font, tb, new RectangleF(rr.X + 10f, rr.Y, rr.Width - 20f, rr.Height), _leftFmt);

                y += RowH;
            }
        }

        CommitLayered(bmp);
    }

    private void CommitLayered(Bitmap bmp)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr oldBmp = SelectObject(memDc, hBmp);
        try
        {
            var sz = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var ptSrc = new POINT { x = 0, y = 0 };
            var ptDst = new POINT { x = Left, y = Top };
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref ptDst, ref sz, memDc, ref ptSrc, 0, ref blend, 2);
        }
        finally
        {
            SelectObject(memDc, oldBmp);
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _font.Dispose();
            _headerFont.Dispose();
            _leftFmt.Dispose();
        }
        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObj);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
}
