using System.Drawing;
using System.Drawing.Drawing2D;
using WonderWidgets.SDK;

namespace WonderLyricsAddon;

public sealed class SkyRectZone
{
    // Normalized [0..1] coordinates relative to the Sky canvas
    public float X { get; set; }
    public float Y { get; set; }
    public float W { get; set; }
    public float H { get; set; }
    public bool IsBlock { get; set; } // false = Allow (green), true = Block (red)
}

/// <summary>
/// Live, translucent on-screen zone editor positioned directly over the user's Sky area
/// so you can see your actual wallpaper, Clock, and Music widgets while dragging green (Allow)
/// and red (Block) boxes like a snipping tool.
/// </summary>
internal sealed class SkyZoneOverlayEditor : Form
{
    private readonly List<SkyRectZone> _zones;
    private readonly Action<List<SkyRectZone>> _onDone;
    private bool _blockMode = true; // Default to Block (red) so you can immediately block Clock/Music/subject, or switch to Allow (green)
    private bool _dragging;
    private Point _dragStart, _dragCur;
    private int _hoverIdx = -1;

    private readonly WonderButton _btnAllow;
    private readonly WonderButton _btnBlock;

    public SkyZoneOverlayEditor(Rectangle skyScreenBounds, List<SkyRectZone> existingZones, Action<List<SkyRectZone>> onDone)
    {
        _zones = existingZones.Select(z => new SkyRectZone { X = z.X, Y = z.Y, W = z.W, H = z.H, IsBlock = z.IsBlock }).ToList();
        _onDone = onDone;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = skyScreenBounds;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(10, 14, 12);
        Opacity = 0.72;
        DoubleBuffered = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;

        // Floating sleek toolbar at top-center
        var bar = new Panel
        {
            Size = new Size(560, 56),
            BackColor = Color.FromArgb(14, 19, 16),
            Cursor = Cursors.Default
        };
        bar.Location = new Point(Math.Max(8, (Width - bar.Width) / 2), 14);
        bar.Paint += (_, e) =>
        {
            WonderTheme.SetupGfx(e.Graphics);
            using var p = WonderTheme.RoundRect(new RectangleF(0.5f, 0.5f, bar.Width - 1.5f, bar.Height - 1.5f), 12);
            using var bd = new Pen(WonderTheme.Brand500, 1.3f);
            e.Graphics.DrawPath(bd, p);
        };

        _btnAllow = new WonderButton("+ Allow Area", 114, 30, primary: false) { Location = new Point(12, 13) };
        _btnAllow.Click += (_, _) => SetMode(block: false);

        _btnBlock = new WonderButton("+ Exclude Area", 118, 30, danger: true) { Location = new Point(134, 13) };
        _btnBlock.Click += (_, _) => SetMode(block: true);

        var btnUndo = new WonderButton("Undo", 64, 30) { Location = new Point(260, 13) };
        btnUndo.Click += (_, _) => { if (_zones.Count > 0) { _zones.RemoveAt(_zones.Count - 1); Invalidate(); } };

        var btnClear = new WonderButton("Clear", 64, 30) { Location = new Point(332, 13) };
        btnClear.Click += (_, _) => { _zones.Clear(); Invalidate(); };

        var btnDone = new WonderButton("Done", 140, 30, primary: true) { Location = new Point(406, 13) };
        btnDone.Click += (_, _) => FinishAndClose();

        bar.Controls.AddRange([_btnAllow, _btnBlock, btnUndo, btnClear, btnDone]);
        Controls.Add(bar);

        SetMode(block: true);
    }

    private void SetMode(bool block)
    {
        _blockMode = block;
        _btnAllow.Text = block ? "+ Allow Area" : "● Allow Area";
        _btnBlock.Text = block ? "● Exclude Area" : "+ Exclude Area";
        Invalidate();
    }

    private void FinishAndClose()
    {
        _onDone(_zones);
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Escape or Keys.Enter)
        {
            FinishAndClose();
            return;
        }
        if (e.KeyCode == Keys.Z && e.Control && _zones.Count > 0)
        {
            _zones.RemoveAt(_zones.Count - 1);
            Invalidate();
        }
        base.OnKeyDown(e);
    }

    private RectangleF ZoneToPixels(SkyRectZone z) =>
        new(z.X * Width, z.Y * Height, z.W * Width, z.H * Height);

    private int HitTestZone(Point pt)
    {
        for (int i = _zones.Count - 1; i >= 0; i--)
        {
            if (ZoneToPixels(_zones[i]).Contains(pt))
                return i;
        }
        return -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            int hit = HitTestZone(e.Location);
            if (hit >= 0)
            {
                _zones.RemoveAt(hit);
                _hoverIdx = -1;
                Invalidate();
            }
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            _dragging = true;
            _dragStart = e.Location;
            _dragCur = e.Location;
            Capture = true;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            _dragCur = e.Location;
            Invalidate();
        }
        else
        {
            int hit = HitTestZone(e.Location);
            if (hit != _hoverIdx) { _hoverIdx = hit; Invalidate(); }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging && e.Button == MouseButtons.Left)
        {
            _dragging = false;
            Capture = false;

            int x1 = Math.Clamp(Math.Min(_dragStart.X, e.X), 0, Width);
            int y1 = Math.Clamp(Math.Min(_dragStart.Y, e.Y), 0, Height);
            int x2 = Math.Clamp(Math.Max(_dragStart.X, e.X), 0, Width);
            int y2 = Math.Clamp(Math.Max(_dragStart.Y, e.Y), 0, Height);

            if (x2 - x1 >= 20 && y2 - y1 >= 20 && Width > 0 && Height > 0)
            {
                _zones.Add(new SkyRectZone
                {
                    X = x1 / (float)Width,
                    Y = y1 / (float)Height,
                    W = (x2 - x1) / (float)Width,
                    H = (y2 - y1) / (float)Height,
                    IsBlock = _blockMode
                });
            }
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        WonderTheme.SetupGfx(g);

        // Outer sky border
        using (var bd = new Pen(WonderTheme.Brand500, 2f) { DashStyle = DashStyle.Dash })
            g.DrawRectangle(bd, 1, 1, Width - 3, Height - 3);

        // Subtle instruction at bottom
        using (var hintBr = new SolidBrush(Color.FromArgb(215, 235, 245, 238)))
        using (var fmtC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            string modeHint = _blockMode
                ? "Drag to mark an excluded area  •  Right-click an area to remove  •  Enter or Esc when done"
                : "Drag to mark an allowed area  •  Right-click an area to remove  •  Enter or Esc when done";
            g.DrawString(modeHint, WonderTheme.FontBody, hintBr, new RectangleF(16, Height - 38, Width - 32, 26), fmtC);
        }

        // Draw existing zones
        for (int i = 0; i < _zones.Count; i++)
        {
            var z = _zones[i];
            var r = ZoneToPixels(z);
            bool hov = i == _hoverIdx;
            DrawZoneBox(g, r, z.IsBlock, hov ? "RIGHT-CLICK TO DELETE" : (z.IsBlock ? "BLOCKED" : "ALLOWED"), hov);
        }

        // Draw active drag preview
        if (_dragging)
        {
            int x1 = Math.Min(_dragStart.X, _dragCur.X);
            int y1 = Math.Min(_dragStart.Y, _dragCur.Y);
            int w = Math.Abs(_dragCur.X - _dragStart.X);
            int h = Math.Abs(_dragCur.Y - _dragStart.Y);
            if (w >= 4 && h >= 4)
                DrawZoneBox(g, new RectangleF(x1, y1, w, h), _blockMode, _blockMode ? "BLOCK" : "ALLOW", highlight: true);
        }
    }

    private static void DrawZoneBox(Graphics g, RectangleF r, bool isBlock, string label, bool highlight)
    {
        Color baseC = isBlock ? Color.FromArgb(239, 68, 68) : Color.FromArgb(59, 255, 83);
        using var path = WonderTheme.RoundRect(r, 10f);
        using var fill = new SolidBrush(Color.FromArgb(highlight ? 85 : 58, baseC));
        using var pen = new Pen(Color.FromArgb(highlight ? 255 : 210, baseC), highlight ? 2.2f : 1.6f);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);

        using var txtBr = new SolidBrush(Color.FromArgb(240, 255, 255, 255));
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(label, WonderTheme.FontSection, txtBr, r, fmt);
    }
}
