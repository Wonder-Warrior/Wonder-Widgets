using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace WonderToolbarAddon;

/// <summary>
/// Native GDI+ SVG path parser and vector icon renderer matching the exact react-icons
/// identifiers used in Seelen UI's Network, Media, and Quick Settings popups.
/// Supports M/m, L/l, H/h, V/v, C/c, S/s, Q/q, A/a, Z/z commands with cached GraphicsPath geometry.
/// </summary>
internal static class ToolbarSvgIcons
{
    private readonly struct SvgIconDef
    {
        public readonly float ViewBox;
        public readonly bool StrokeOnly;
        public readonly float StrokeWidth;
        public readonly string[] Paths;

        public SvgIconDef(float viewBox, bool strokeOnly, float strokeWidth, params string[] paths)
        {
            ViewBox = viewBox;
            StrokeOnly = strokeOnly;
            StrokeWidth = strokeWidth;
            Paths = paths;
        }
    }

    private static readonly ConcurrentDictionary<string, GraphicsPath> _cache = new();

    private static readonly Dictionary<string, SvgIconDef> _defs = new(StringComparer.Ordinal)
    {
        // Ionicons 5: IoWifiSharp (viewBox 0 0 512 512)
        ["IoWifiSharp"] = new(512f, false, 0f,
            "M256 368a40 40 0 1 0 40 40 40 40 0 0 0-40-40z",
            "M332.69 320a108 108 0 0 0-153.38 0l-30.17-30.17a150.67 150.67 0 0 1 213.72 0z",
            "M393 259.69a193.33 193.33 0 0 0-274 0l-30.17-30.17a236 236 0 0 1 334.34 0z",
            "M453.37 199.31a278.67 278.67 0 0 0-394.74 0L28.46 169.14a321.33 321.33 0 0 1 455.08 0z"),

        // Ionicons 5: IoBluetooth (viewBox 0 0 512 512)
        ["IoBluetooth"] = new(512f, false, 0f,
            "M276 256l92.28-76.9a20 20 0 0 0 1.4-29.53L269.4 49.29A20 20 0 0 0 235.25 63.4v147.8l-76.45-63.7a20 20 0 1 0-25.6 30.72L227.6 256l-94.4 77.78a20 20 0 1 0 25.6 30.72l76.45-63.7v147.8a20 20 0 0 0 34.15 14.11l100.28-100.28a20 20 0 0 0-1.4-29.53zM275.25 111.7l50.6 50.6-50.6 42.16zm0 288.6v-92.76l50.6 42.16z"),

        // Material Design: MdWifiTethering (viewBox 0 0 24 24)
        ["MdWifiTethering"] = new(24f, false, 0f,
            "M12 11a2 2 0 1 0 2 2 2 2 0 0 0-2-2z",
            "M12 7a6 6 0 0 0-4.24 10.24l1.42-1.42a4 4 0 1 1 5.64 0l1.42 1.42A6 6 0 0 0 12 7z",
            "M12 3a10 10 0 0 0-7.07 17.07l1.41-1.41a8 8 0 1 1 11.32 0l1.41 1.41A10 10 0 0 0 12 3z"),

        // Tabler: TbHdr (viewBox 0 0 24 24)
        ["TbHdr"] = new(24f, true, 2.0f,
            "M3 16V8 M7 8v8 M3 12h4 M10 8v8h2a2 2 0 0 0 2-2v-4a2 2 0 0 0-2-2h-2z M17 12h2a2 2 0 1 0 0-4h-2v8 M21 16l-2-4"),

        // Ionicons 5: IoMoon (viewBox 0 0 512 512)
        ["IoMoon"] = new(512f, false, 0f,
            "M264 480A232 232 0 0 1 32 248c0-94 54-178.28 137.61-214.67a16 16 0 0 1 21.06 21.06C181.07 76.43 176 104.66 176 136c0 110.28 89.72 200 200 200 31.34 0 59.57-5.07 81.61-14.67a16 16 0 0 1 21.06 21.06C442.28 426 358 480 264 480z"),

        // Ionicons 5: IoSunny (viewBox 0 0 512 512)
        ["IoSunny"] = new(512f, false, 0f,
            "M256 144a112 112 0 1 0 112 112 112.13 112.13 0 0 0-112-112z",
            "M256 48a16 16 0 0 1 16 16v32a16 16 0 0 1-32 0V64a16 16 0 0 1 16-16z",
            "M256 400a16 16 0 0 1 16 16v32a16 16 0 0 1-32 0v-32a16 16 0 0 1 16-16z",
            "M448 240a16 16 0 0 1 0 32h-32a16 16 0 0 1 0-32z",
            "M96 240a16 16 0 0 1 0 32H64a16 16 0 0 1 0-32z",
            "M403.08 108.92a16 16 0 0 1 0 22.63l-22.63 22.63a16 16 0 0 1-22.63-22.63l22.63-22.63a16 16 0 0 1 22.63 0z",
            "M154.18 357.82a16 16 0 0 1 0 22.63l-22.63 22.63a16 16 0 0 1-22.63-22.63l22.63-22.63a16 16 0 0 1 22.63 0z",
            "M403.08 403.08a16 16 0 0 1-22.63 0l-22.63-22.63a16 16 0 0 1 22.63-22.63l22.63 22.63a16 16 0 0 1 0 22.63z",
            "M154.18 154.18a16 16 0 0 1-22.63 0l-22.63-22.63a16 16 0 0 1 22.63-22.63l22.63 22.63a16 16 0 0 1 0 22.63z"),

        // Ionicons 5: IoEye (viewBox 0 0 512 512)
        ["IoEye"] = new(512f, false, 0f,
            "M255.66 112c-77.94 0-157.89 45.11-220.83 135.33a16 16 0 0 0-.27 17.77C82.92 340.8 161.8 400 255.66 400c92.84 0 173.34-59.38 221.79-135.25a16.14 16.14 0 0 0 0-17.47C428.89 172.28 347.8 112 255.66 112zm.34 232a88 88 0 1 1 88-88 88.1 88.1 0 0 1-88 88z",
            "M256 208a48 48 0 1 0 48 48 48.05 48.05 0 0 0-48-48z"),

        // Ionicons 5: IoVolumeHighOutline (viewBox 0 0 512 512)
        ["IoVolumeHighOutline"] = new(512f, true, 34f,
            "M126 192H56a8 8 0 0 0-8 8v112a8 8 0 0 0 8 8h69.65a15.93 15.93 0 0 1 10.14 3.54l91.47 74.89A8 8 0 0 0 240 392V120a8 8 0 0 0-12.74-6.43l-91.47 74.89A15 15 0 0 1 126 192z",
            "M320 320c9.74-19.38 16-40.84 16-64 0-23.48-6-44.42-16-64",
            "M368 368c19.48-33.92 32-64.06 32-112s-12-77.74-32-112",
            "M416 416c30-46 48-91.43 48-160s-18-113-48-160"),

        // Ionicons 5: IoVolumeMuteOutline (viewBox 0 0 512 512)
        ["IoVolumeMuteOutline"] = new(512f, true, 34f,
            "M189.65 192H120a8 8 0 0 0-8 8v112a8 8 0 0 0 8 8h69.65a16 16 0 0 1 10.14 3.63l91.47 75a8 8 0 0 0 12.74-6.46V119.83a8 8 0 0 0-12.74-6.44l-91.47 75a16 16 0 0 1-10.14 3.61z",
            "M416 208l-96 96 M320 208l96 96"),

        // Ionicons 5: IoMicOutline (viewBox 0 0 512 512)
        ["IoMicOutline"] = new(512f, true, 34f,
            "M192 128a64 64 0 0 1 128 0v128a64 64 0 0 1-128 0z",
            "M384 208v32c0 70.4-57.6 128-128 128h0c-70.4 0-128-57.6-128-128v-32",
            "M256 368v80 M192 448h128"),

        // Ionicons 5: IoMicOffOutline (viewBox 0 0 512 512)
        ["IoMicOffOutline"] = new(512f, true, 34f,
            "M192 128a64 64 0 0 1 128 0v128a64 64 0 0 1-128 0z",
            "M384 208v32c0 70.4-57.6 128-128 128h0c-70.4 0-128-57.6-128-128v-32",
            "M256 368v80 M192 448h128 M80 80l352 352"),

        // Ionicons 5: IoMusicalNotes (viewBox 0 0 512 512)
        ["IoMusicalNotes"] = new(512f, false, 0f,
            "M421.84 37.37a25.86 25.86 0 0 0-22.6-4.46L199.92 86.49A32.3 32.3 0 0 0 176 118v226c0 6.74-4.36 12.56-11.11 14.83l-.12.05-52 18C92.88 383.53 80 402 80 423.91a55.54 55.54 0 0 0 23.23 45.63A54.78 54.78 0 0 0 135.34 480a55.82 55.82 0 0 0 17.75-2.93l.38-.13 21.84-7.94A47.84 47.84 0 0 0 208 423.91v-212c0-7.29 4.77-13.21 12.16-15.07l.21-.06L395.1 150.14a4 4 0 0 1 4.9 3.87v135.94c0 6.75-4.25 12.57-11.1 14.84l-.12.05-52 18c-19.89 6.65-32.78 25.12-32.78 47a55.54 55.54 0 0 0 23.23 45.63A54.78 54.78 0 0 0 359.34 426a55.82 55.82 0 0 0 17.75-2.93l.38-.13 21.84-7.94A47.84 47.84 0 0 0 432 369.91V58a25.94 25.94 0 0 0-10.16-20.63z"),

        // Ionicons 5: IoCall (viewBox 0 0 512 512)
        ["IoCall"] = new(512f, false, 0f,
            "M391 480c-19.52 0-46.94-7.06-88-30-49.93-28-88.55-53.85-138.21-103.38C116.91 298.77 93.61 267.79 61 208.45c-36.84-67-30.56-102.12-23.54-117.13C45.82 73.38 58.16 62.65 74.11 52a176.3 176.3 0 0 1 28.64-15.2c1-.43 1.93-.84 2.76-1.21 4.95-2.23 12.45-5.6 21.95-2 6.34 2.38 12 7.25 20.86 16 18.17 17.92 43 57.83 52.16 77.43 6.15 13.21 10.22 21.93 10.23 31.71 0 11.45-5.76 20.28-12.75 29.81-1.31 1.79-2.61 3.5-3.87 5.16-7.61 10-9.28 12.89-8.18 18.05 2.23 10.37 18.86 41.24 46.19 68.51s57.31 42.85 67.72 45.07c5.38 1.15 8.33-.59 18.65-8.47 1.48-1.13 3-2.3 4.59-3.47 10.66-7.93 19.08-13.54 30.26-13.54h.06c9.73 0 18.06 4.22 31.86 11.18 18 9.08 59.11 33.59 77.14 51.78 8.77 8.84 13.66 14.48 16.05 20.81 3.6 9.53.21 17-2 22-.37.83-.78 1.74-1.21 2.75a176.49 176.49 0 0 1-15.29 28.58c-10.63 15.9-21.4 28.21-39.38 36.58A67.42 67.42 0 0 1 391 480z"),

        // Remix Icon: RiEqualizerLine (viewBox 0 0 24 24)
        ["RiEqualizerLine"] = new(24f, false, 0f,
            "M6.17 18a3 3 0 0 1 5.66 0H22v2H11.83a3 3 0 0 1-5.66 0H2v-2h4.17zm6-7a3 3 0 0 1 5.66 0H22v2h-4.17a3 3 0 0 1-5.66 0H2v-2h10.17zm-6-7a3 3 0 0 1 5.66 0H22v2H11.83a3 3 0 0 1-5.66 0H2V4h4.17z"),

        // Remix Icon: RiSettings4Fill (viewBox 0 0 24 24)
        ["RiSettings4Fill"] = new(24f, false, 0f,
            "M12 1l9.5 5.5v11L12 23l-9.5-5.5v-11L12 1zm0 14a3 3 0 1 0 0-6 3 3 0 0 0 0 6z"),

        // Ionicons 5: IoPower (viewBox 0 0 512 512)
        ["IoPower"] = new(512f, true, 40f,
            "M378 108a191.41 191.41 0 0 1 70 148c0 106-86 192-192 192S64 362 64 256a192 192 0 0 1 69-148",
            "M256 64v192"),

        // Tabler: TbNetwork (viewBox 0 0 24 24)
        ["TbNetwork"] = new(24f, true, 1.9f,
            "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18z",
            "M3.6 9h16.8 M3.6 15h16.8",
            "M11.5 3a17 17 0 0 0 0 18 M12.5 3a17 17 0 0 1 0 18"),

        // Ionicons 5: IoCopyOutline (viewBox 0 0 512 512)
        ["IoCopyOutline"] = new(512f, true, 36f,
            "M128 128h256a40 40 0 0 1 40 40v256a40 40 0 0 1-40 40H168a40 40 0 0 1-40-40V168a40 40 0 0 1 40-40z",
            "M383.5 128l.5-24a56.16 56.16 0 0 0-56-56H112a64.19 64.19 0 0 0-64 64v216a56.16 56.16 0 0 0 56 56h24"),

        // Ionicons 5: IoCheckmark (viewBox 0 0 512 512)
        ["IoCheckmark"] = new(512f, true, 44f,
            "M416 128L192 384l-96-96"),

        // Ionicons 5: IoChevronForward (viewBox 0 0 512 512)
        ["IoChevronForward"] = new(512f, true, 44f,
            "M184 112l144 144-144 144"),

        // Ionicons 5: IoChevronDown (viewBox 0 0 512 512)
        ["IoChevronDown"] = new(512f, true, 44f,
            "M112 184l144 144 144-144"),

        // Ionicons 5: IoArrowBack (viewBox 0 0 512 512)
        ["IoArrowBack"] = new(512f, true, 44f,
            "M244 400L100 256l144-144 M120 256h292"),

        // Tabler: TbRefresh (viewBox 0 0 24 24)
        ["TbRefresh"] = new(24f, true, 2.0f,
            "M20 11A8.1 8.1 0 0 0 4.5 9M4 5v4h4",
            "M4 13a8.1 8.1 0 0 0 15.5 2m.5 4v-4h-4"),

        // Phosphor: PiPasswordFill (viewBox 0 0 256 256) - clean lock/key badge
        ["PiPasswordFill"] = new(24f, true, 2.0f,
            "M7 11V7a5 5 0 0 1 10 0v4 M5 11h14a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-6a2 2 0 0 1 2-2z"),

        // Ionicons 5: IoPlay / IoPause / IoPlaySkipBack / IoPlaySkipForward (viewBox 0 0 512 512)
        ["IoPlay"] = new(512f, false, 0f,
            "M133 440a35.37 35.37 0 0 1-17.5-4.67c-12-6.8-19.46-20-19.46-34.33V111c0-14.37 7.46-27.53 19.46-34.33a35.13 35.13 0 0 1 35.77.45l247.85 148.36a36 36 0 0 1 0 61l-247.89 148.4A35.5 35.5 0 0 1 133 440z"),
        ["IoPause"] = new(512f, false, 0f,
            "M208 432h-48a16 16 0 0 1-16-16V96a16 16 0 0 1 16-16h48a16 16 0 0 1 16 16v320a16 16 0 0 1-16 16z",
            "M352 432h-48a16 16 0 0 1-16-16V96a16 16 0 0 1 16-16h48a16 16 0 0 1 16 16v320a16 16 0 0 1-16 16z"),
        ["IoPlaySkipBack"] = new(512f, false, 0f,
            "M112 64a16 16 0 0 1 16 16v136.43L360.77 77.11a35.13 35.13 0 0 1 35.77-.44c12 6.8 19.46 20 19.46 34.33v290c0 14.37-7.46 27.53-19.46 34.33a35.14 35.14 0 0 1-35.77-.45L128 295.57V432a16 16 0 0 1-32 0V80a16 16 0 0 1 16-16z"),
        ["IoPlaySkipForward"] = new(512f, false, 0f,
            "M400 64a16 16 0 0 0-16 16v136.43L151.23 77.11a35.13 35.13 0 0 0-35.77-.44C103.46 83.47 96 96.63 96 111v290c0 14.37 7.46 27.53 19.46 34.33a35.14 35.14 0 0 0 35.77-.45L384 295.57V432a16 16 0 0 0 32 0V80a16 16 0 0 0-16-16z"),
    };

    public static void Draw(Graphics g, string iconName, float cx, float cy, float size, Color color, bool flipX = false)
    {
        if (!_defs.TryGetValue(iconName, out var def)) return;
        var basePath = _cache.GetOrAdd(iconName, _ => BuildCombinedPath(def));
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = size / def.ViewBox;
            g.TranslateTransform(cx, cy);
            if (flipX) g.ScaleTransform(-scale, scale);
            else g.ScaleTransform(scale, scale);
            g.TranslateTransform(-def.ViewBox / 2f, -def.ViewBox / 2f);

            if (def.StrokeOnly)
            {
                using var pen = new Pen(color, def.StrokeWidth)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawPath(pen, basePath);
            }
            else
            {
                using var br = new SolidBrush(color);
                g.FillPath(br, basePath);
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    private static GraphicsPath BuildCombinedPath(SvgIconDef def)
    {
        var path = new GraphicsPath(FillMode.Winding);
        foreach (var d in def.Paths)
            ParsePathData(d, path);
        return path;
    }

    private static void ParsePathData(string d, GraphicsPath path)
    {
        int i = 0, len = d.Length;
        float cx = 0, cy = 0, sx = 0, sy = 0, lastCtrlX = 0, lastCtrlY = 0;
        char cmd = '\0', prevCmd = '\0';

        while (i < len)
        {
            SkipWs(d, ref i);
            if (i >= len) break;
            if (char.IsLetter(d[i])) { cmd = d[i++]; }
            else if (cmd == 'M') cmd = 'L';
            else if (cmd == 'm') cmd = 'l';

            switch (cmd)
            {
                case 'M':
                case 'm':
                {
                    float x = ReadNum(d, ref i), y = ReadNum(d, ref i);
                    if (cmd == 'm') { x += cx; y += cy; }
                    path.StartFigure();
                    cx = sx = x; cy = sy = y;
                    break;
                }
                case 'L':
                case 'l':
                {
                    float x = ReadNum(d, ref i), y = ReadNum(d, ref i);
                    if (cmd == 'l') { x += cx; y += cy; }
                    path.AddLine(cx, cy, x, y);
                    cx = x; cy = y;
                    break;
                }
                case 'H':
                case 'h':
                {
                    float x = ReadNum(d, ref i);
                    if (cmd == 'h') x += cx;
                    path.AddLine(cx, cy, x, cy);
                    cx = x;
                    break;
                }
                case 'V':
                case 'v':
                {
                    float y = ReadNum(d, ref i);
                    if (cmd == 'v') y += cy;
                    path.AddLine(cx, cy, cx, y);
                    cy = y;
                    break;
                }
                case 'C':
                case 'c':
                {
                    float x1 = ReadNum(d, ref i), y1 = ReadNum(d, ref i);
                    float x2 = ReadNum(d, ref i), y2 = ReadNum(d, ref i);
                    float x = ReadNum(d, ref i), y = ReadNum(d, ref i);
                    if (cmd == 'c') { x1 += cx; y1 += cy; x2 += cx; y2 += cy; x += cx; y += cy; }
                    path.AddBezier(cx, cy, x1, y1, x2, y2, x, y);
                    lastCtrlX = x2; lastCtrlY = y2; cx = x; cy = y;
                    break;
                }
                case 'S':
                case 's':
                {
                    float x1 = (prevCmd is 'C' or 'c' or 'S' or 's') ? 2 * cx - lastCtrlX : cx;
                    float y1 = (prevCmd is 'C' or 'c' or 'S' or 's') ? 2 * cy - lastCtrlY : cy;
                    float x2 = ReadNum(d, ref i), y2 = ReadNum(d, ref i);
                    float x = ReadNum(d, ref i), y = ReadNum(d, ref i);
                    if (cmd == 's') { x2 += cx; y2 += cy; x += cx; y += cy; }
                    path.AddBezier(cx, cy, x1, y1, x2, y2, x, y);
                    lastCtrlX = x2; lastCtrlY = y2; cx = x; cy = y;
                    break;
                }
                case 'Q':
                case 'q':
                {
                    float qx = ReadNum(d, ref i), qy = ReadNum(d, ref i);
                    float x = ReadNum(d, ref i), y = ReadNum(d, ref i);
                    if (cmd == 'q') { qx += cx; qy += cy; x += cx; y += cy; }
                    float c1x = cx + 2f / 3f * (qx - cx), c1y = cy + 2f / 3f * (qy - cy);
                    float c2x = x + 2f / 3f * (qx - x), c2y = y + 2f / 3f * (qy - y);
                    path.AddBezier(cx, cy, c1x, c1y, c2x, c2y, x, y);
                    lastCtrlX = qx; lastCtrlY = qy; cx = x; cy = y;
                    break;
                }
                case 'A':
                case 'a':
                {
                    float rx = ReadNum(d, ref i), ry = ReadNum(d, ref i);
                    float rot = ReadNum(d, ref i);
                    bool largeArc = ReadFlag(d, ref i);
                    bool sweep = ReadFlag(d, ref i);
                    float x = ReadNum(d, ref i), y = ReadNum(d, ref i);
                    if (cmd == 'a') { x += cx; y += cy; }
                    AddSvgArc(path, cx, cy, rx, ry, rot, largeArc, sweep, x, y);
                    cx = x; cy = y;
                    break;
                }
                case 'Z':
                case 'z':
                    path.CloseFigure();
                    cx = sx; cy = sy;
                    break;
                default:
                    i++;
                    break;
            }
            prevCmd = cmd;
        }
    }

    private static void AddSvgArc(GraphicsPath path, float x1, float y1, float rx, float ry,
        float xAxisRotDeg, bool largeArc, bool sweep, float x2, float y2)
    {
        if (MathF.Abs(x1 - x2) < 1e-4f && MathF.Abs(y1 - y2) < 1e-4f) return;
        rx = MathF.Abs(rx); ry = MathF.Abs(ry);
        if (rx < 1e-4f || ry < 1e-4f) { path.AddLine(x1, y1, x2, y2); return; }

        double phi = xAxisRotDeg * Math.PI / 180.0;
        double cosPhi = Math.Cos(phi), sinPhi = Math.Sin(phi);
        double dx2 = (x1 - x2) / 2.0, dy2 = (y1 - y2) / 2.0;
        double x1p = cosPhi * dx2 + sinPhi * dy2;
        double y1p = -sinPhi * dx2 + cosPhi * dy2;

        double rxSq = rx * rx, rySq = ry * ry, x1pSq = x1p * x1p, y1pSq = y1p * y1p;
        double lambda = x1pSq / rxSq + y1pSq / rySq;
        if (lambda > 1.0) { double s = Math.Sqrt(lambda); rx *= (float)s; ry *= (float)s; rxSq = rx * rx; rySq = ry * ry; }

        double num = Math.Max(0.0, rxSq * rySq - rxSq * y1pSq - rySq * x1pSq);
        double den = rxSq * y1pSq + rySq * x1pSq;
        double coef = (largeArc == sweep ? -1.0 : 1.0) * Math.Sqrt(den > 1e-12 ? num / den : 0.0);
        double cxp = coef * (rx * y1p / ry);
        double cyp = coef * -(ry * x1p / rx);

        double cx = cosPhi * cxp - sinPhi * cyp + (x1 + x2) / 2.0;
        double cy = sinPhi * cxp + cosPhi * cyp + (y1 + y2) / 2.0;

        static double VecAngle(double ux, double uy, double vx, double vy)
        {
            double dot = ux * vx + uy * vy;
            double len = Math.Sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy));
            double ang = Math.Acos(Math.Clamp(dot / Math.Max(len, 1e-12), -1.0, 1.0));
            return (ux * vy - uy * vx) < 0 ? -ang : ang;
        }

        double theta1 = VecAngle(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        double dTheta = VecAngle((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);
        if (!sweep && dTheta > 0) dTheta -= 2 * Math.PI;
        else if (sweep && dTheta < 0) dTheta += 2 * Math.PI;

        int segs = Math.Max(1, (int)Math.Ceiling(Math.Abs(dTheta) / (Math.PI / 2.0)));
        double delta = dTheta / segs;
        double t = (4.0 / 3.0) * Math.Tan(delta / 4.0);

        for (int s = 0; s < segs; s++)
        {
            double a1 = theta1 + s * delta;
            double a2 = a1 + delta;
            double cos1 = Math.Cos(a1), sin1 = Math.Sin(a1);
            double cos2 = Math.Cos(a2), sin2 = Math.Sin(a2);

            double p1x = cos1, p1y = sin1;
            double q1x = p1x - t * sin1, q1y = p1y + t * cos1;
            double p2x = cos2, p2y = sin2;
            double q2x = p2x + t * sin2, q2y = p2y - t * cos2;

            PointF Map(double ux, double uy) => new(
                (float)(cx + cosPhi * rx * ux - sinPhi * ry * uy),
                (float)(cy + sinPhi * rx * ux + cosPhi * ry * uy));

            var bp0 = Map(p1x, p1y);
            var bp1 = Map(q1x, q1y);
            var bp2 = Map(q2x, q2y);
            var bp3 = Map(p2x, p2y);
            path.AddBezier(bp0, bp1, bp2, bp3);
        }
    }

    private static void SkipWs(string s, ref int i)
    {
        while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ',')) i++;
    }

    private static bool ReadFlag(string s, ref int i)
    {
        SkipWs(s, ref i);
        if (i < s.Length && (s[i] == '0' || s[i] == '1')) return s[i++] == '1';
        return false;
    }

    private static float ReadNum(string s, ref int i)
    {
        SkipWs(s, ref i);
        int start = i;
        if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
        bool dot = false;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsDigit(c)) i++;
            else if (c == '.' && !dot) { dot = true; i++; }
            else if ((c == 'e' || c == 'E') && i > start)
            {
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            }
            else break;
        }
        return float.TryParse(s.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;
    }
}
