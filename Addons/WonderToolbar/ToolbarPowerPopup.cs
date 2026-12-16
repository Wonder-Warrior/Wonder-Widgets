using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

/// <summary>
/// Seelen-style dark glass user profile and system power menu popup.
/// </summary>
internal sealed class ToolbarPowerPopup : Form
{
    private sealed record PowerAction(string Id, string Label, string Subtitle, bool Danger, Action Execute);

    private readonly WonderToolbarConfig _cfg;
    private readonly Action _onClosed;
    private readonly List<PowerAction> _actions;
    private readonly Rectangle[] _rowRects;
    private int _hoveredIdx = -1;

    private readonly Font _userFont = new("Segoe UI Semibold", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _subFont = new("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _itemFont = new("Segoe UI Semibold", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _avatarFont = new("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);

    private const int PopupW = 232;
    private const int HeaderH = 66;
    private const int RowH = 36;
    private const int Pad = 10;

    public ToolbarPowerPopup(WonderToolbarConfig cfg, Point anchorScreenPt, bool openUpward, Action onClosed)
    {
        _cfg = cfg;
        _onClosed = onClosed;

        _actions =
        [
            new("lock",    "Lock",         "Win+L",      false, () => LockWorkStation()),
            new("sleep",   "Sleep",        "Low power",  false, () => SetSuspendState(false, false, false)),
            new("taskmgr", "Task Manager", "Processes",  false, () => TryStart("taskmgr.exe", "")),
            new("signout", "Sign Out",     "End session", false, () => ExitWindowsEx(0, 0)),
            new("restart", "Restart",      "Reboot PC",  false, () => TryStart("shutdown.exe", "/r /t 0")),
            new("shut",    "Shut Down",    "Power off",  true,  () => TryStart("shutdown.exe", "/s /t 0"))
        ];
        _rowRects = new Rectangle[_actions.Count];

        int totalH = HeaderH + 10 + _actions.Count * RowH + Pad;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(PopupW, totalH);
        BackColor = Color.FromArgb(16, 19, 24);
        KeyPreview = true;

        var scr = Screen.PrimaryScreen!.Bounds;
        int x = Math.Clamp(anchorScreenPt.X - PopupW / 2, scr.Left + 8, scr.Right - PopupW - 8);
        int y = openUpward
            ? Math.Max(scr.Top + 8, anchorScreenPt.Y - totalH - 6)
            : Math.Min(scr.Bottom - totalH - 8, anchorScreenPt.Y + 6);
        Location = new Point(x, y);

        using var regionPath = WonderTheme.RoundRect(new RectangleF(0, 0, PopupW, totalH), 14f);
        Region = new Region(regionPath);

        for (int i = 0; i < _actions.Count; i++)
            _rowRects[i] = new Rectangle(Pad, HeaderH + 6 + i * RowH, PopupW - Pad * 2, RowH - 4);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            Close();
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!IsDisposed) Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _onClosed();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int next = -1;
        for (int i = 0; i < _rowRects.Length; i++)
        {
            if (_rowRects[i].Contains(e.Location)) { next = i; break; }
        }
        if (next != _hoveredIdx)
        {
            _hoveredIdx = next;
            Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredIdx != -1)
        {
            _hoveredIdx = -1;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        for (int i = 0; i < _rowRects.Length; i++)
        {
            if (_rowRects[i].Contains(e.Location))
            {
                var action = _actions[i].Execute;
                Close();
                try { action(); } catch { }
                return;
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        Color bg = WonderTheme.FromHex(_cfg.BgColor, 255);
        Color border = WonderTheme.FromHex(_cfg.BorderColor, 255);
        Color text = WonderTheme.FromHex(_cfg.TextColor, 255);
        Color muted = WonderTheme.FromHex(_cfg.MutedColor, 255);
        Color accent = WonderTheme.FromHex(_cfg.AccentColor, 255);

        var full = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var bgPath = WonderTheme.RoundRect(full, 13.5f);
        using (var bgBrush = new LinearGradientBrush(full,
            Color.FromArgb(255, Math.Min(255, bg.R + 10), Math.Min(255, bg.G + 12), Math.Min(255, bg.B + 15)),
            Color.FromArgb(255, bg.R, bg.G, bg.B), 90f))
        {
            g.FillPath(bgBrush, bgPath);
        }
        using (var bdPen = new Pen(Color.FromArgb(165, border), 1.2f))
            g.DrawPath(bdPen, bgPath);

        // User Header
        string user = Environment.UserName;
        string initial = string.IsNullOrWhiteSpace(user) ? "U" : user[..1].ToUpperInvariant();
        var avRect = new RectangleF(14, 15, 36, 36);
        using (var avBrush = new SolidBrush(Color.FromArgb(38, accent)))
            g.FillEllipse(avBrush, avRect);
        using (var avPen = new Pen(Color.FromArgb(160, accent), 1.4f))
            g.DrawEllipse(avPen, avRect);
        using (var avTxt = new SolidBrush(accent))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(initial, _avatarFont, avTxt, avRect, sf);

        using (var tb = new SolidBrush(text))
            g.DrawString(user, _userFont, tb, 58, 16);

        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string upText = up.Days > 0
            ? $"Up {up.Days}d {up.Hours}h {up.Minutes}m"
            : $"Up {up.Hours}h {up.Minutes}m";
        using (var mb = new SolidBrush(muted))
            g.DrawString(upText, _subFont, mb, 58, 36);

        // Separator line
        using (var sepPen = new Pen(Color.FromArgb(90, border), 1f))
            g.DrawLine(sepPen, 12, HeaderH, Width - 12, HeaderH);

        // Action rows
        using var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        using var leftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };

        for (int i = 0; i < _actions.Count; i++)
        {
            var act = _actions[i];
            var r = _rowRects[i];
            bool hov = i == _hoveredIdx;

            if (hov)
            {
                Color hovFill = act.Danger ? Color.FromArgb(55, 240, 72, 72) : Color.FromArgb(38, accent);
                Color hovBorder = act.Danger ? Color.FromArgb(140, 248, 113, 113) : Color.FromArgb(115, accent);
                using var hp = WonderTheme.RoundRect(r, 8f);
                using var hb = new SolidBrush(hovFill);
                using var hpen = new Pen(hovBorder, 1f);
                g.FillPath(hb, hp);
                g.DrawPath(hpen, hp);
            }

            Color iconCol = act.Danger
                ? (hov ? Color.FromArgb(255, 252, 165, 165) : Color.FromArgb(230, 248, 113, 113))
                : (hov ? accent : muted);
            DrawActionGlyph(g, act.Id, new RectangleF(r.X + 10, r.Y + (r.Height - 14) / 2f, 14, 14), iconCol);

            Color lblCol = act.Danger && hov ? Color.FromArgb(255, 254, 202, 202) : text;
            using (var lb = new SolidBrush(lblCol))
                g.DrawString(act.Label, _itemFont, lb, new RectangleF(r.X + 32, r.Y, r.Width - 96, r.Height), leftFmt);

            using (var sb = new SolidBrush(Color.FromArgb(170, muted)))
                g.DrawString(act.Subtitle, _subFont, sb, new RectangleF(r.X + 8, r.Y, r.Width - 18, r.Height), rightFmt);
        }
    }

    private static void DrawActionGlyph(Graphics g, string id, RectangleF r, Color color)
    {
        using var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;

        switch (id)
        {
            case "lock":
                g.DrawArc(pen, cx - 3.5f, r.Y + 1f, 7f, 7f, 180, 180);
                g.DrawRectangle(pen, cx - 5f, r.Y + 5.5f, 10f, 7.5f);
                break;
            case "sleep":
                g.DrawArc(pen, r.X + 2f, r.Y + 1.5f, 10f, 10f, 30, 230);
                g.DrawArc(pen, r.X + 4.5f, r.Y + 1.5f, 7.5f, 7.5f, 65, 165);
                break;
            case "taskmgr":
                g.DrawRectangle(pen, r.X + 1f, r.Y + 2f, 12f, 10f);
                g.DrawLines(pen,
                [
                    new PointF(r.X + 2.5f, cy + 1f),
                    new PointF(r.X + 5.2f, cy + 1f),
                    new PointF(r.X + 6.8f, cy - 2.5f),
                    new PointF(r.X + 8.6f, cy + 2.5f),
                    new PointF(r.X + 10.2f, cy),
                    new PointF(r.X + 11.8f, cy)
                ]);
                break;
            case "signout":
                g.DrawLines(pen,
                [
                    new PointF(r.X + 7f, r.Y + 1.5f),
                    new PointF(r.X + 2f, r.Y + 1.5f),
                    new PointF(r.X + 2f, r.Bottom - 1.5f),
                    new PointF(r.X + 7f, r.Bottom - 1.5f)
                ]);
                g.DrawLine(pen, r.X + 5.5f, cy, r.Right - 1.5f, cy);
                g.DrawLine(pen, r.Right - 4f, cy - 2.8f, r.Right - 1.5f, cy);
                g.DrawLine(pen, r.Right - 4f, cy + 2.8f, r.Right - 1.5f, cy);
                break;
            case "restart":
                g.DrawArc(pen, r.X + 1.5f, r.Y + 1.5f, 11f, 11f, 35, 290);
                g.DrawLine(pen, r.Right - 2.5f, r.Y + 2f, r.Right - 1.5f, r.Y + 5.5f);
                g.DrawLine(pen, r.Right - 5f, r.Y + 5f, r.Right - 1.5f, r.Y + 5.5f);
                break;
            case "shut":
                g.DrawArc(pen, r.X + 1.5f, r.Y + 2f, 11f, 11f, -55, 290);
                g.DrawLine(pen, cx, r.Y + 0.8f, cx, cy + 0.5f);
                break;
        }
    }

    private static void TryStart(string file, string args)
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, CreateNoWindow = true }); }
        catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _userFont.Dispose();
            _subFont.Dispose();
            _itemFont.Dispose();
            _avatarFont.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("user32.dll")] private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
