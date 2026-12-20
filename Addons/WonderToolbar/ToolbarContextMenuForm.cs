using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

internal sealed record ContextMenuEntry(
    string Label,
    string? IconName = null,
    string? Shortcut = null,
    Action? OnClick = null,
    bool IsSeparator = false,
    bool IsDanger = false);

/// <summary>
/// Custom dark-glass right-click context menu matching Seelen UI's exact tokens:
/// 6px inner padding, 32px row height, 10px border radius, 1px subtle border,
/// rounded hover highlight pill, left vector icon, label, right-aligned shortcut hint, and thin dividers.
/// </summary>
internal sealed class ToolbarContextMenuForm : Form
{
    private readonly WonderToolbarConfig _cfg;
    private readonly List<ContextMenuEntry> _items;
    private readonly Font _font = new("Segoe UI Variable Text", 9.0f, FontStyle.Regular);
    private readonly Font _hintFont = new("Segoe UI Variable Text", 8.0f, FontStyle.Regular);
    private readonly StringFormat _leftFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    private readonly StringFormat _rightFmt = new() { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

    private int _hoveredIndex = -1;
    private int _logicalW = 220;
    private int _logicalH = 120;

    private float Dpi => Math.Clamp(DeviceDpi / 96f, 1f, 3f);

    public ToolbarContextMenuForm(WonderToolbarConfig cfg, List<ContextMenuEntry> items, Point screenPt)
    {
        _cfg = cfg;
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
        int y = Math.Clamp(screenPt.Y, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - physH - 4));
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
        float h = SeelenMetrics.ContextMenuPad * 2f;
        foreach (var it in _items)
            h += it.IsSeparator ? 9f : SeelenMetrics.ContextMenuRowH;
        _logicalW = 224;
        _logicalH = (int)MathF.Ceiling(h);
    }

    private int HitTestRow(Point clientPt)
    {
        float ly = clientPt.Y / Dpi;
        float y = SeelenMetrics.ContextMenuPad;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            float rh = it.IsSeparator ? 9f : SeelenMetrics.ContextMenuRowH;
            if (!it.IsSeparator && ly >= y && ly < y + rh) return i;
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

            float pad = SeelenMetrics.ContextMenuPad;
            float y = pad;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.IsSeparator)
                {
                    using var sep = new Pen(Color.FromArgb(24, 240, 245, 235), 1f);
                    g.DrawLine(sep, pad + 6f, y + 4.5f, _logicalW - pad - 6f, y + 4.5f);
                    y += 9f;
                    continue;
                }

                var rr = new RectangleF(pad, y, _logicalW - pad * 2f, SeelenMetrics.ContextMenuRowH);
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
                float textX = rr.X + 10f;
                if (!string.IsNullOrEmpty(it.IconName))
                {
                    ToolbarSvgIcons.Draw(g, it.IconName, rr.X + 16f, rr.Y + rr.Height * 0.5f, 14f, fg);
                    textX = rr.X + 32f;
                }

                using (var tb = new SolidBrush(fg))
                    g.DrawString(it.Label, _font, tb, new RectangleF(textX, rr.Y, rr.Right - textX - 54f, rr.Height), _leftFmt);

                if (!string.IsNullOrEmpty(it.Shortcut))
                {
                    using var sb = new SolidBrush(Color.FromArgb(255, 155, 160, 151));
                    g.DrawString(it.Shortcut, _hintFont, sb, new RectangleF(rr.Right - 58f, rr.Y, 50f, rr.Height), _rightFmt);
                }

                y += SeelenMetrics.ContextMenuRowH;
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
        if (disposing) { _font.Dispose(); _hintFont.Dispose(); _leftFmt.Dispose(); _rightFmt.Dispose(); }
        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
}
