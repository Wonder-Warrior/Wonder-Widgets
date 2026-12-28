using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WonderWidgets.SDK;

public sealed record WonderMenuEntry(
    string Label,
    Action? OnClick = null,
    string? Shortcut = null,
    bool IsSeparator = false,
    bool IsHeader = false,
    bool IsDanger = false,
    Action<Graphics, RectangleF, Color>? DrawIcon = null);

/// <summary>
/// Unified Precision Matte (Lime &amp; Obsidian) layered right-click context menu shared across
/// WonderWidgets.Host and every addon. Zero native Win32 ContextMenuStrip chrome, zero idle timers.
/// </summary>
public sealed class WonderContextMenu : Form
{
    private static WonderContextMenu? _active;

    private readonly List<WonderMenuEntry> _items;
    private readonly Point _anchorPt;
    private readonly bool _hasIcons;
    private readonly Color? _outlineColor;
    private readonly Font _font;
    private readonly Font _headerFont;
    private readonly Font _hintFont;
    private readonly StringFormat _leftFmt = new()
    {
        Alignment = StringAlignment.Near,
        LineAlignment = StringAlignment.Center,
        Trimming = StringTrimming.EllipsisCharacter,
        FormatFlags = StringFormatFlags.NoWrap
    };
    private readonly StringFormat _rightFmt = new()
    {
        Alignment = StringAlignment.Far,
        LineAlignment = StringAlignment.Center,
        FormatFlags = StringFormatFlags.NoWrap
    };

    private int _hoveredIndex = -1;
    private int _logicalW = 224;
    private int _logicalH = 100;
    private bool _closed;

    private const float Pad = 6f;
    private const float RowH = 31f;
    private const float HeaderH = 24f;
    private const float SepH = 9f;

    private float Dpi => IsHandleCreated ? Math.Clamp(DeviceDpi / 96f, 1f, 3f) : 1f;

    public static WonderContextMenu ShowMenu(List<WonderMenuEntry> items, Point screenPt, Action? onClosed = null, Color? outlineColor = null)
    {
        try { _active?.Close(); } catch { }
        var menu = new WonderContextMenu(items, screenPt, outlineColor);
        _active = menu;
        menu.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_active, menu)) _active = null;
            onClosed?.Invoke();
            menu.Dispose();
        };
        menu.Show();
        return menu;
    }

    public WonderContextMenu(List<WonderMenuEntry> items, Point screenPt, Color? outlineColor = null)
    {
        _items = items;
        _anchorPt = screenPt;
        _hasIcons = items.Any(it => it.DrawIcon != null);
        _outlineColor = outlineColor;

        _font = CreateUiFont("Instrument Sans", "Segoe UI Variable Text", 12.5f, FontStyle.Regular);
        _headerFont = CreateUiFont("JetBrains Mono", "Consolas", 10.5f, FontStyle.Regular);
        _hintFont = CreateUiFont("JetBrains Mono", "Consolas", 10f, FontStyle.Regular);

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;

        ComputeSize();
        PositionNear(screenPt);

        Deactivate += (_, _) => SafeClose();
        MouseMove += OnMove;
        MouseLeave += (_, _) => { if (_hoveredIndex != -1) { _hoveredIndex = -1; RenderAndCommit(); } };
        MouseUp += OnMouseUpHandler;
        KeyDown += OnKeyDownHandler;
    }

    private static Font CreateUiFont(string primary, string fallback, float px, FontStyle style)
    {
        try
        {
            using var probe = new FontFamily(primary);
            return new Font(primary, px, style, GraphicsUnit.Pixel);
        }
        catch
        {
            try { return new Font(fallback, px, style, GraphicsUnit.Pixel); }
            catch { return new Font("Segoe UI", px, style, GraphicsUnit.Pixel); }
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | 0x00000008 /* WS_EX_TOPMOST */;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Re-clamp with exact per-monitor DPI now that the window handle exists
        PositionNear(_anchorPt);
        RenderAndCommit();
        SetForegroundWindow(Handle);
        Activate();
    }

    private void ComputeSize()
    {
        float h = Pad * 2f;
        int maxLabelChars = 16;
        bool hasShortcut = false;
        foreach (var it in _items)
        {
            h += it.IsSeparator ? SepH : it.IsHeader ? HeaderH : RowH;
            if (!it.IsSeparator && it.Label.Length > maxLabelChars) maxLabelChars = it.Label.Length;
            if (!string.IsNullOrEmpty(it.Shortcut)) hasShortcut = true;
        }
        int baseW = 196 + Math.Clamp((maxLabelChars - 16) * 6, 0, 72) + (_hasIcons ? 22 : 0) + (hasShortcut ? 44 : 0);
        _logicalW = Math.Clamp(baseW, 212, 310);
        _logicalH = (int)MathF.Ceiling(h);
    }

    private void PositionNear(Point screenPt)
    {
        float dpi = Dpi;
        var scr = Screen.FromPoint(screenPt).Bounds;
        int physW = (int)MathF.Ceiling(_logicalW * dpi);
        int physH = (int)MathF.Ceiling(_logicalH * dpi);

        int x = screenPt.X;
        if (x + physW > scr.Right - 6) x = screenPt.X - physW;
        x = Math.Clamp(x, scr.Left + 6, Math.Max(scr.Left + 6, scr.Right - physW - 6));

        int y = screenPt.Y;
        if (y + physH > scr.Bottom - 6) y = screenPt.Y - physH;
        y = Math.Clamp(y, scr.Top + 6, Math.Max(scr.Top + 6, scr.Bottom - physH - 6));

        Bounds = new Rectangle(x, y, physW, physH);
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
        if (idx != _hoveredIndex)
        {
            _hoveredIndex = idx;
            Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
            RenderAndCommit();
        }
    }

    private void OnMouseUpHandler(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        int idx = HitTestRow(e.Location);
        if (idx >= 0 && idx < _items.Count)
            InvokeAndClose(idx);
    }

    private void OnKeyDownHandler(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            SafeClose();
            return;
        }
        if (e.KeyCode is Keys.Down or Keys.Up)
        {
            int dir = e.KeyCode == Keys.Down ? 1 : -1;
            int count = _items.Count;
            if (count == 0) return;
            int idx = _hoveredIndex;
            for (int step = 0; step < count; step++)
            {
                idx = (idx + dir + count) % count;
                if (!_items[idx].IsSeparator && !_items[idx].IsHeader)
                {
                    _hoveredIndex = idx;
                    RenderAndCommit();
                    break;
                }
            }
            return;
        }
        if (e.KeyCode == Keys.Enter && _hoveredIndex >= 0 && _hoveredIndex < _items.Count)
            InvokeAndClose(_hoveredIndex);
    }

    private void InvokeAndClose(int idx)
    {
        var act = _items[idx].OnClick;
        SafeClose();
        act?.Invoke();
    }

    private void SafeClose()
    {
        if (_closed || IsDisposed) return;
        _closed = true;
        try { Close(); } catch { }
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
            using (var gp = WonderTheme.RoundRect(full, WonderTheme.RadiusCard))
            {
                using var bg = new SolidBrush(Color.FromArgb(250, 19, 21, 19)); // Surface 1 (#131513)
                g.FillPath(bg, gp);
                using var border = new Pen(_outlineColor.HasValue
                    ? Color.FromArgb(46, _outlineColor.Value)
                    : Color.FromArgb(46, 240, 245, 235), 1f);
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
                    using var hb = new SolidBrush(Color.FromArgb(255, 155, 160, 151)); // TextSecondary
                    g.DrawString(it.Label.ToUpperInvariant(), _headerFont, hb, hr, _leftFmt);
                    y += HeaderH;
                    continue;
                }

                var rr = new RectangleF(Pad, y, _logicalW - Pad * 2f, RowH);
                bool hovered = i == _hoveredIndex;
                if (hovered)
                {
                    using var hp = WonderTheme.RoundRect(rr, WonderTheme.RadiusControl);
                    using var hb = new SolidBrush(it.IsDanger
                        ? Color.FromArgb(42, 217, 75, 75)
                        : Color.FromArgb(255, 27, 30, 27)); // Surface 2 (#1B1E1B)
                    g.FillPath(hb, hp);
                    using var hbd = new Pen(it.IsDanger
                        ? Color.FromArgb(110, 217, 75, 75)
                        : _outlineColor.HasValue
                            ? Color.FromArgb(76, _outlineColor.Value)
                            : Color.FromArgb(76, 180, 240, 48), 1f);
                    g.DrawPath(hbd, hp);
                }

                Color fg = it.IsDanger
                    ? Color.FromArgb(255, 217, 75, 75)
                    : (hovered ? (_outlineColor ?? Color.FromArgb(255, 180, 240, 48)) : Color.FromArgb(255, 242, 244, 240));

                float textX = rr.X + 10f;
                if (_hasIcons)
                {
                    if (it.DrawIcon != null)
                    {
                        var ir = new RectangleF(rr.X + 9f, rr.Y + (rr.Height - 14f) * 0.5f, 14f, 14f);
                        it.DrawIcon(g, ir, fg);
                    }
                    textX = rr.X + 31f;
                }

                float rightReserve = !string.IsNullOrEmpty(it.Shortcut) ? 68f : 10f;
                using (var tb = new SolidBrush(fg))
                    g.DrawString(it.Label, _font, tb, new RectangleF(textX, rr.Y, MathF.Max(20f, rr.Right - textX - rightReserve), rr.Height), _leftFmt);

                if (!string.IsNullOrEmpty(it.Shortcut))
                {
                    using var sb = new SolidBrush(hovered ? Color.FromArgb(255, 155, 160, 151) : Color.FromArgb(255, 95, 100, 92));
                    g.DrawString(it.Shortcut.ToUpperInvariant(), _hintFont, sb, new RectangleF(rr.Right - 76f, rr.Y, 66f, rr.Height), _rightFmt);
                }

                y += RowH;
            }
        }

        CommitLayered(bmp);
    }

    private void CommitLayered(Bitmap bmp)
    {
        IntPtr screenDc = Win32.GetDC(IntPtr.Zero);
        IntPtr memDc = Win32.CreateCompatibleDC(screenDc);
        IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr oldBmp = Win32.SelectObject(memDc, hBmp);
        try
        {
            var sz = new Win32.SIZE { CX = bmp.Width, CY = bmp.Height };
            var ptSrc = new Win32.POINT { X = 0, Y = 0 };
            var ptDst = new Win32.POINT { X = Left, Y = Top };
            var blend = new Win32.BLENDFUNCTION { BlendOp = Win32.AC_SRC_OVER, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = Win32.AC_SRC_ALPHA };
            Win32.UpdateLayeredWindow(Handle, screenDc, ref ptDst, ref sz, memDc, ref ptSrc, 0, ref blend, Win32.ULW_ALPHA);
        }
        finally
        {
            Win32.SelectObject(memDc, oldBmp);
            Win32.DeleteObject(hBmp);
            Win32.DeleteDC(memDc);
            Win32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _font.Dispose();
            _headerFont.Dispose();
            _hintFont.Dispose();
            _leftFmt.Dispose();
            _rightFmt.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
}
