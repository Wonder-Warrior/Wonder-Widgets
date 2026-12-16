using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderToolbarAddon;

internal sealed record StartAppEntry(string Name, string ShortcutPath, Bitmap? Icon);

/// <summary>
/// Custom dark-glass Start Menu popup with instant .lnk search, 32x32 pinned & all-apps grid,
/// real Windows user avatar/name, working Power actions, and standalone Win-key WH_KEYBOARD_LL hook.
/// </summary>
internal sealed class ToolbarStartMenuForm : Form
{
    private readonly WonderToolbarConfig _cfg;
    private readonly Action _onOpenPowerModal;
    private readonly List<StartAppEntry> _allApps = [];
    private readonly List<StartAppEntry> _filtered = [];
    private readonly List<FlyoutHitBox> _hits = [];

    private readonly Font _titleFont = new("Segoe UI Variable Text", 10.0f, FontStyle.Bold);
    private readonly Font _itemFont = new("Segoe UI Variable Text", 8.2f, FontStyle.Regular);
    private readonly Font _secFont = new("Segoe UI Variable Text", 7.8f, FontStyle.Bold);
    private readonly StringFormat _leftFmt = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    private readonly StringFormat _centerFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

    private string _query = "";
    private string? _hoveredId;
    private float _scrollY;
    private float _maxScrollY;
    private Bitmap? _avatar;
    private readonly string _displayName = ToolbarNativeControls.GetUserDisplayName();

    private const int LogicalW = 460;
    private const int LogicalH = 520;
    private float Dpi => Math.Clamp(DeviceDpi / 96f, 1f, 3f);

    public ToolbarStartMenuForm(WonderToolbarConfig cfg, Action onOpenPowerModal, Point anchorScreenPt)
    {
        _cfg = cfg;
        _onOpenPowerModal = onOpenPowerModal;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;

        var wa = Screen.FromPoint(anchorScreenPt).WorkingArea;
        int pw = (int)MathF.Ceiling(LogicalW * Dpi);
        int ph = (int)MathF.Ceiling(LogicalH * Dpi);
        int x = Math.Clamp(anchorScreenPt.X, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - pw - 8));
        int y = Math.Clamp(anchorScreenPt.Y, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - ph - 8));
        Bounds = new Rectangle(x, y, pw, ph);

        Deactivate += (_, _) => Close();
        MouseMove += OnMove;
        MouseUp += OnClick;
        MouseWheel += (_, e) => { _scrollY = Math.Clamp(_scrollY - e.Delta * 0.45f, 0f, _maxScrollY); RenderAndCommit(); };
        KeyDown += OnKeyDownHandler;
        KeyPress += OnKeyPressHandler;

        LoadAppsAsync();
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

    private void LoadAppsAsync()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var av = ToolbarNativeControls.GetUserProfileBitmap();
            var apps = new List<StartAppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] roots =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
            ];

            foreach (var r in roots)
            {
                if (!Directory.Exists(r)) continue;
                try
                {
                    foreach (var lnk in Directory.EnumerateFiles(r, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileNameWithoutExtension(lnk);
                        if (string.IsNullOrWhiteSpace(name) || name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!seen.Add(name)) continue;
                        Bitmap? ico = null;
                        try
                        {
                            using var sysIco = Icon.ExtractAssociatedIcon(lnk);
                            if (sysIco != null) ico = new Bitmap(sysIco.ToBitmap(), 32, 32);
                        }
                        catch { }
                        apps.Add(new StartAppEntry(name, lnk, ico));
                        if (apps.Count >= 120) break;
                    }
                }
                catch { }
            }

            apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            try
            {
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke(() => { _avatar = av; _allApps.Clear(); _allApps.AddRange(apps); ApplyFilter(); RenderAndCommit(); });
            }
            catch { }
        });
    }

    private void ApplyFilter()
    {
        _filtered.Clear();
        string q = _query.Trim();
        foreach (var a in _allApps)
        {
            if (string.IsNullOrEmpty(q) || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                _filtered.Add(a);
        }
        _scrollY = 0;
    }

    private void OnKeyDownHandler(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
        else if (e.KeyCode == Keys.Back && _query.Length > 0) { _query = _query[..^1]; ApplyFilter(); RenderAndCommit(); e.Handled = true; }
        else if (e.KeyCode == Keys.Enter && _filtered.Count > 0) { Launch(_filtered[0]); e.Handled = true; }
    }

    private void OnKeyPressHandler(object? sender, KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar))
        {
            _query += e.KeyChar;
            ApplyFilter();
            RenderAndCommit();
            e.Handled = true;
        }
    }

    private void Launch(StartAppEntry app)
    {
        Close();
        try { Process.Start(new ProcessStartInfo(app.ShortcutPath) { UseShellExecute = true }); } catch { }
    }

    private void OnMove(object? sender, MouseEventArgs e)
    {
        var lp = new PointF(e.X / Dpi, e.Y / Dpi);
        string? hit = null;
        for (int i = _hits.Count - 1; i >= 0; i--)
            if (_hits[i].Bounds.Contains(lp)) { hit = _hits[i].Id; break; }
        if (hit != _hoveredId) { _hoveredId = hit; RenderAndCommit(); }
    }

    private void OnClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var lp = new PointF(e.X / Dpi, e.Y / Dpi);
        for (int i = _hits.Count - 1; i >= 0; i--)
        {
            if (_hits[i].Bounds.Contains(lp)) { _hits[i].OnClick?.Invoke(); return; }
        }
    }

    private void RenderAndCommit()
    {
        if (IsDisposed || !IsHandleCreated) return;
        float dpi = Dpi;
        int pw = Math.Max(1, (int)MathF.Ceiling(LogicalW * dpi));
        int ph = Math.Max(1, (int)MathF.Ceiling(LogicalH * dpi));
        if (Width != pw || Height != ph) Size = new Size(pw, ph);

        _hits.Clear();
        using var bmp = new Bitmap(pw, ph, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.Clear(Color.Transparent);
            g.ScaleTransform(dpi, dpi);

            var pal = new FlyoutPalette(_cfg, 1f);
            var full = new RectangleF(0.5f, 0.5f, LogicalW - 1f, LogicalH - 1f);
            using (var gp = WonderTheme.RoundRect(full, SeelenMetrics.RadiusL))
            {
                using var bg = new SolidBrush(pal.Bg); g.FillPath(bg, gp);
                using var bd = new Pen(Color.FromArgb(46, 255, 255, 255), 1f); g.DrawPath(bd, gp);
            }

            float pad = SeelenMetrics.SpaceM;
            float w = LogicalW - pad * 2f;

            // 1) Top Search Bar
            var searchR = new RectangleF(pad, pad, w, 36f);
            using (var sp = WonderTheme.RoundRect(searchR, SeelenMetrics.RadiusM))
            {
                using var sb = new SolidBrush(pal.BgLight); g.FillPath(sb, sp);
                using var sbd = new Pen(Color.FromArgb(40, 255, 255, 255), 1f); g.DrawPath(sbd, sp);
            }
            string searchTxt = string.IsNullOrEmpty(_query) ? "Search apps..." : _query;
            using (var tb = new SolidBrush(string.IsNullOrEmpty(_query) ? pal.FgMuted : pal.Fg))
                g.DrawString(searchTxt, _titleFont, tb, new RectangleF(searchR.X + 12f, searchR.Y, searchR.Width - 24f, searchR.Height), _leftFmt);

            // 2) Section Header
            float y = searchR.Bottom + SeelenMetrics.SpaceS;
            using (var hb = new SolidBrush(pal.FgSec))
                g.DrawString(string.IsNullOrEmpty(_query) ? "ALL APPS" : $"RESULTS ({_filtered.Count})", _secFont, hb, pad + 2f, y);
            y += 18f;

            // 3) Scrollable 5-column App Grid (32x32 icons)
            var gridR = new RectangleF(pad, y, w, LogicalH - y - 58f);
            var prevClip = g.Clip; g.SetClip(gridR);
            const int cols = 5;
            float cellW = gridR.Width / cols;
            const float cellH = 74f;
            int rows = (_filtered.Count + cols - 1) / cols;
            float totalH = rows * cellH;
            _maxScrollY = MathF.Max(0f, totalH - gridR.Height);

            for (int i = 0; i < _filtered.Count; i++)
            {
                int col = i % cols, row = i / cols;
                var cr = new RectangleF(gridR.X + col * cellW + 2f, gridR.Y + row * cellH - _scrollY, cellW - 4f, cellH - 4f);
                if (cr.Bottom < gridR.Top || cr.Top > gridR.Bottom) continue;

                string id = $"app:{i}";
                if (_hoveredId == id)
                {
                    using var hp = WonderTheme.RoundRect(cr, SeelenMetrics.RadiusS);
                    using var hb = new SolidBrush(pal.Hover); g.FillPath(hb, hp);
                }

                var app = _filtered[i];
                var icoR = new RectangleF(cr.X + (cr.Width - 32f) * 0.5f, cr.Y + 8f, 32f, 32f);
                if (app.Icon != null) g.DrawImage(app.Icon, icoR);
                else ToolbarSvgIcons.Draw(g, "RiSettings4Fill", icoR.X + 16f, icoR.Y + 16f, 22f, pal.Accent);

                using (var nb = new SolidBrush(pal.Fg))
                    g.DrawString(app.Name, _itemFont, nb, new RectangleF(cr.X + 2f, cr.Y + 44f, cr.Width - 4f, 22f), _centerFmt);

                var hitR = RectangleF.Intersect(cr, gridR);
                if (hitR.Height > 4f)
                    _hits.Add(new FlyoutHitBox { Id = id, Bounds = hitR, OnClick = () => Launch(app) });
            }
            g.Clip = prevClip;

            // 4) Bottom User + Power Bar
            float by = LogicalH - 50f;
            using (var sep = new Pen(Color.FromArgb(35, 255, 255, 255), 1f)) g.DrawLine(sep, pad, by, LogicalW - pad, by);

            var avR = new RectangleF(pad, by + 10f, 30f, 30f);
            if (_avatar != null)
            {
                using var cp = new GraphicsPath(); cp.AddEllipse(avR);
                var old = g.Clip; g.SetClip(cp, CombineMode.Intersect); g.DrawImage(_avatar, avR); g.Clip = old;
            }
            else
            {
                using var ab = new SolidBrush(pal.Accent); g.FillEllipse(ab, avR);
            }
            using (var ub = new SolidBrush(pal.Fg))
                g.DrawString(_displayName, _titleFont, ub, new RectangleF(avR.Right + 10f, by + 10f, 220f, 30f), _leftFmt);

            var pwrR = new RectangleF(LogicalW - pad - 32f, by + 10f, 32f, 30f);
            if (_hoveredId == "start-pwr")
            {
                using var hp = WonderTheme.RoundRect(pwrR, SeelenMetrics.RadiusS);
                using var hb = new SolidBrush(pal.Hover); g.FillPath(hb, hp);
            }
            ToolbarSvgIcons.Draw(g, "IoPower", pwrR.X + 16f, pwrR.Y + 15f, 16f, pal.Fg);
            _hits.Add(new FlyoutHitBox { Id = "start-pwr", Bounds = pwrR, OnClick = () => { Close(); _onOpenPowerModal(); } });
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
            _titleFont.Dispose(); _itemFont.Dispose(); _secFont.Dispose();
            _leftFmt.Dispose(); _centerFmt.Dispose();
            foreach (var a in _allApps) a.Icon?.Dispose();
            _avatar?.Dispose();
        }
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

/// <summary>
/// Clean low-level keyboard hook (WH_KEYBOARD_LL) that intercepts standalone VK_LWIN / VK_RWIN
/// press+release without interfering with Win+E, Win+R, Win+Shift+S, Win+Tab, or any other Win chord.
/// </summary>
internal sealed class WinKeyInterceptor : IDisposable
{
    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    private readonly LowLevelKeyboardProc _proc;
    private readonly Action _onStandaloneWinKey;
    private IntPtr _hookId;
    private bool _winDown;
    private bool _otherKeyPressed;

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;

    public WinKeyInterceptor(Action onStandaloneWinKey)
    {
        _onStandaloneWinKey = onStandaloneWinKey;
        _proc = HookCallback;
        _hookId = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int vk = Marshal.ReadInt32(lParam);
            int msg = wParam.ToInt32();
            bool isWin = vk == VK_LWIN || vk == VK_RWIN;

            if (isWin && msg == WM_KEYDOWN)
            {
                if (!_winDown) { _winDown = true; _otherKeyPressed = false; }
            }
            else if (isWin && msg == WM_KEYUP)
            {
                bool standalone = _winDown && !_otherKeyPressed;
                _winDown = false;
                _otherKeyPressed = false;
                if (standalone)
                {
                    _onStandaloneWinKey();
                    return (IntPtr)1; // suppress default Windows Start Menu only on standalone Win tap
                }
            }
            else if (_winDown && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN))
            {
                _otherKeyPressed = true;
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hookId != IntPtr.Zero) { UnhookWindowsHookEx(_hookId); _hookId = IntPtr.Zero; }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
}
