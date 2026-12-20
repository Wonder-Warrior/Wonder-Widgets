using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using WonderWidgets.SDK;

namespace WonderClockAddon;

public sealed class RainmeterClockSpec
{
    public string SkinName { get; set; } = "";
    public string SourceIni { get; set; } = "";
    public string AssetFolder { get; set; } = "";
    public bool HasSeconds { get; set; }
    public string BackgroundColorHex { get; set; } = "000000";
    public int BackgroundAlpha { get; set; } = 0;
    public int SkinPaddingL { get; set; }
    public int SkinPaddingT { get; set; }
    public int SkinPaddingR { get; set; }
    public int SkinPaddingB { get; set; }
    public List<RmMeasureSpec> Measures { get; set; } = [];
    public List<RmMeterSpec> Meters { get; set; } = [];
}

public sealed class RmSubstituteRule
{
    public string Pattern { get; set; } = "";
    public string Replacement { get; set; } = "";
}

public sealed class RmMeasureSpec
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "Time"; // "Time" | "String"
    public string Format { get; set; } = "%H:%M:%S";
    public string StaticText { get; set; } = "";
    public bool RegExpSubstitute { get; set; }
    public List<RmSubstituteRule> Substitutes { get; set; } = [];
}

public sealed class RmInlineSetting
{
    public string Setting { get; set; } = "";  // e.g. "CharacterSpacing | 2 | 2", "Shadow | 1 | 2 | 3 | 0,0,0,180", "Color | 255,255,255,255"
    public string Pattern { get; set; } = "";  // empty or ".*" = entire string, else regex pattern
}

public sealed class RmShapeSpec
{
    public string Kind { get; set; } = ""; // "Rectangle" | "Ellipse" | "Line"
    public float P1 { get; set; }
    public float P2 { get; set; }
    public float P3 { get; set; }
    public float P4 { get; set; }
    public float RadiusX { get; set; }
    public float RadiusY { get; set; }
    public string FillColorHex { get; set; } = "FFFFFF";
    public int FillAlpha { get; set; } = 255;
    public string StrokeColorHex { get; set; } = "000000";
    public int StrokeAlpha { get; set; } = 0;
    public float StrokeWidth { get; set; } = 0f;
}

public sealed class RmMeterSpec
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "String"; // "String" | "Shape" | "Image"
    public string RawX { get; set; } = "0";
    public string RawY { get; set; } = "0";
    public float W { get; set; }
    public float H { get; set; }
    public float PaddingL { get; set; }
    public float PaddingT { get; set; }
    public float PaddingR { get; set; }
    public float PaddingB { get; set; }
    public string SolidColorHex { get; set; } = "000000";
    public int SolidColorAlpha { get; set; }
    public float AngleRad { get; set; }

    // String meter properties
    public List<string> MeasureNames { get; set; } = [];
    public string Text { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string Postfix { get; set; } = "";
    public string FontFace { get; set; } = "Segoe UI";
    public float FontSize { get; set; } = 16f;
    public int FontWeight { get; set; } = 400;
    public string StringStyle { get; set; } = "Normal"; // Normal | Bold | Italic | BoldItalic
    public string StringAlign { get; set; } = "LeftTop";
    public string StringCase { get; set; } = "None"; // None | Upper | Lower | Proper
    public string FontColorHex { get; set; } = "FFFFFF";
    public int FontColorAlpha { get; set; } = 255;
    public string StringEffect { get; set; } = "None"; // None | Shadow | Border
    public string EffectColorHex { get; set; } = "000000";
    public int EffectColorAlpha { get; set; } = 180;
    public List<RmInlineSetting> InlineSettings { get; set; } = [];

    // Shape meter properties
    public List<RmShapeSpec> Shapes { get; set; } = [];

    // Image meter properties
    public string ImageFileName { get; set; } = "";
    public string ImageTintHex { get; set; } = "";
    public int ImageAlpha { get; set; } = 255;
}

/// <summary>
/// Faithful Rainmeter clock layout &amp; rendering engine.
/// Evaluates Measure=Time (full strftime + Substitute + RegExpSubstitute), exact r/R relative coordinates,
/// 9-point StringAlign anchors, InlineSetting (CharacterSpacing, Shadow, GradientColor, Color, Weight, Size, Face, Case),
/// StringEffect (Shadow/Border), rotation Angle, Meter=Shape, and Meter=Image in exact .ini Z-order.
/// </summary>
internal sealed class RainmeterClockRenderer : IDisposable
{
    private static readonly Regex SectionVarRx = new(@"\[([^\[\]\r\n]+)\]", RegexOptions.Compiled);
    private static readonly StringFormat TypoFmt = new(StringFormat.GenericTypographic)
    {
        FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces
    };

    private readonly FontLibrary _fonts;
    private readonly string _assetsRootDir;
    private readonly Dictionary<(string Face, int HalfPt, FontStyle Style), Font> _fontCache = new();
    private readonly Dictionary<string, Bitmap> _imageCache = new(StringComparer.OrdinalIgnoreCase);
    private SolidBrush? _scratchBrush;

    private SolidBrush GetScratchBrush(Color c)
    {
        _scratchBrush ??= new SolidBrush(c);
        _scratchBrush.Color = c;
        return _scratchBrush;
    }

    private sealed class ResolvedMeterLayout
    {
        public required RmMeterSpec Spec;
        public string EvaluatedText = "";
        public float AnchorX, AnchorY;
        public RectangleF Box;      // Unscaled box in Rainmeter skin coordinates
        public RectangleF ContentBox;
        public float ExtraCharSpacing;
        public (bool Has, float Dx, float Dy, float Blur, Color Col) InlineShadow;
        public (bool Has, float AngleDeg, Color C1, Color C2) InlineGradient;
        public string EffectiveFontFace = "";
        public float EffectiveFontSize;
        public FontStyle EffectiveFontStyle;
        public Color EffectiveColor;
        public string EffectiveCase = "None";
    }

    public RainmeterClockRenderer(FontLibrary fonts, string presetsDir)
    {
        _fonts = fonts;
        _assetsRootDir = Path.Combine(presetsDir, "RainmeterAssets");
    }

    public void ClearCaches()
    {
        foreach (var f in _fontCache.Values) f.Dispose();
        _fontCache.Clear();
        foreach (var b in _imageCache.Values) b.Dispose();
        _imageCache.Clear();
    }

    public void Dispose()
    {
        ClearCaches();
        _scratchBrush?.Dispose();
        _scratchBrush = null;
    }

    public (int Width, int Height) MeasureSkin(RainmeterClockSpec skin, DateTime now, float scale, Graphics measureGfx)
    {
        var (_, unionBounds) = BuildLayout(skin, now, measureGfx);
        float s = Math.Clamp(scale, 0.35f, 3.0f);
        int pad = (int)MathF.Ceiling(10f * s);
        int w = Math.Clamp((int)MathF.Ceiling(unionBounds.Width * s) + pad * 2, 64, 3400);
        int h = Math.Clamp((int)MathF.Ceiling(unionBounds.Height * s) + pad * 2, 32, 1600);
        return (w, h);
    }

    public void Render(Graphics g, int w, int h, RainmeterClockSpec skin, DateTime now, float scale)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        var (items, unionBounds) = BuildLayout(skin, now, g);
        if (items.Count == 0) return;

        float s = Math.Clamp(scale, 0.35f, 3.0f);
        float offsetX = (w - unionBounds.Width * s) * 0.5f - unionBounds.X * s;
        float offsetY = (h - unionBounds.Height * s) * 0.5f - unionBounds.Y * s;

        var rootState = g.Save();
        g.TranslateTransform(offsetX, offsetY);

        // Optional [Rainmeter] BackgroundMode=2 SolidColor
        if (skin.BackgroundAlpha > 0)
        {
            using var bgBr = new SolidBrush(WonderTheme.FromHex(skin.BackgroundColorHex, skin.BackgroundAlpha));
            g.FillRectangle(bgBr, unionBounds.X * s, unionBounds.Y * s, unionBounds.Width * s, unionBounds.Height * s);
        }

        foreach (var item in items)
        {
            var m = item.Spec;
            var mState = g.Save();

            if (MathF.Abs(m.AngleRad) > 0.0005f)
            {
                g.TranslateTransform(item.AnchorX * s, item.AnchorY * s);
                g.RotateTransform(m.AngleRad * 180f / MathF.PI);
                g.TranslateTransform(-item.AnchorX * s, -item.AnchorY * s);
            }

            // Per-meter SolidColor background
            if (m.SolidColorAlpha > 0 && item.Box.Width > 0.5f && item.Box.Height > 0.5f)
            {
                using var sbr = new SolidBrush(WonderTheme.FromHex(m.SolidColorHex, m.SolidColorAlpha));
                g.FillRectangle(sbr, item.Box.X * s, item.Box.Y * s, item.Box.Width * s, item.Box.Height * s);
            }

            if (m.Kind.Equals("Shape", StringComparison.OrdinalIgnoreCase))
            {
                RenderShapeMeter(g, item, s);
            }
            else if (m.Kind.Equals("Image", StringComparison.OrdinalIgnoreCase))
            {
                RenderImageMeter(g, skin, item, s);
            }
            else
            {
                RenderStringMeter(g, item, s);
            }

            g.Restore(mState);
        }

        g.Restore(rootState);
    }

    private (List<ResolvedMeterLayout> Items, RectangleF UnionBounds) BuildLayout(RainmeterClockSpec skin, DateTime now, Graphics g)
    {
        var measureVals = EvaluateMeasures(skin, now);
        var items = new List<ResolvedMeterLayout>(skin.Meters.Count);
        var layoutByName = new Dictionary<string, RectangleF>(StringComparer.OrdinalIgnoreCase);

        float prevAnchorX = 0f, prevAnchorY = 0f;
        RectangleF prevBox = RectangleF.Empty;
        bool hasPrev = false;

        RectangleF union = RectangleF.Empty;
        static void Expand(ref RectangleF u, RectangleF r)
        {
            if (r.Width <= 0f || r.Height <= 0f) return;
            u = u.IsEmpty ? r : RectangleF.Union(u, r);
        }

        foreach (var m in skin.Meters)
        {
            float ax = ResolveCoord(ExpandMeterRefs(m.RawX, layoutByName), hasPrev ? prevAnchorX : 0f, hasPrev ? prevBox.Right : 0f);
            float ay = ResolveCoord(ExpandMeterRefs(m.RawY, layoutByName), hasPrev ? prevAnchorY : 0f, hasPrev ? prevBox.Bottom : 0f);

            var layout = new ResolvedMeterLayout
            {
                Spec = m,
                AnchorX = ax,
                AnchorY = ay,
                EffectiveFontFace = string.IsNullOrWhiteSpace(m.FontFace) ? "Segoe UI" : m.FontFace,
                EffectiveFontSize = MathF.Max(6f, m.FontSize),
                EffectiveFontStyle = BuildBaseFontStyle(m),
                EffectiveColor = WonderTheme.FromHex(m.FontColorHex, Math.Clamp(m.FontColorAlpha, 0, 255)),
                EffectiveCase = m.StringCase ?? "None"
            };

            if (m.Kind.Equals("String", StringComparison.OrdinalIgnoreCase))
            {
                ApplyWholeStringInlineSettings(layout);

                string text = EvaluateMeterText(m, measureVals);
                text = ApplyStringCase(text, layout.EffectiveCase);
                layout.EvaluatedText = text;

                // Guard against Rainmeter hover-toggle / alternate-format meters (e.g. MeterDate + MeterTime12Hr at exact 0r, 0r)
                // that occupy the exact same anchor & font size on top of the previous String meter.
                if (hasPrev && items.Count > 0 && items[^1].Spec.Kind.Equals("String", StringComparison.OrdinalIgnoreCase)
                    && MathF.Abs(ax - prevAnchorX) < 1.5f && MathF.Abs(ay - prevAnchorY) < 1.5f
                    && MathF.Abs(layout.EffectiveFontSize - items[^1].EffectiveFontSize) < 2f
                    && layout.EffectiveFontFace.Equals(items[^1].EffectiveFontFace, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(m.StringAlign, items[^1].Spec.StringAlign, StringComparison.OrdinalIgnoreCase))
                {
                    // Keep the primary clock/time meter cleanly instead of overlapping two identical-anchor strings!
                    bool currIsTime = m.Name.Contains("Time", StringComparison.OrdinalIgnoreCase);
                    bool prevIsTime = items[^1].Spec.Name.Contains("Time", StringComparison.OrdinalIgnoreCase);
                    if (currIsTime && !prevIsTime)
                    {
                        items.RemoveAt(items.Count - 1);
                    }
                    else
                    {
                        continue;
                    }
                }

                var font = GetCachedFont(layout.EffectiveFontFace, layout.EffectiveFontSize, layout.EffectiveFontStyle);
                SizeF textSz = MeasureMultiLineText(g, text, font, layout.ExtraCharSpacing);
                float contentW = m.W > 0.5f ? MathF.Max(m.W, textSz.Width) : textSz.Width;
                float contentH = m.H > 0.5f ? MathF.Max(m.H, textSz.Height) : textSz.Height;
                float totalW = contentW + m.PaddingL + m.PaddingR;
                float totalH = contentH + m.PaddingT + m.PaddingB;

                var (hAlign, vAlign) = ParseStringAlign(m.StringAlign);
                float boxX = hAlign switch
                {
                    StringAlignment.Center => ax - totalW * 0.5f,
                    StringAlignment.Far    => ax - totalW,
                    _                      => ax
                };
                float boxY = vAlign switch
                {
                    StringAlignment.Center => ay - totalH * 0.5f,
                    StringAlignment.Far    => ay - totalH,
                    _                      => ay
                };

                layout.Box = new RectangleF(boxX, boxY, totalW, totalH);
                layout.ContentBox = new RectangleF(boxX + m.PaddingL, boxY + m.PaddingT, contentW, contentH);

                // Generous overhang & shadow safety margin for display/script fonts (e.g. Tuesday Night, Electroharmonix, Anurati)
                float overhangX = MathF.Max(10f, layout.EffectiveFontSize * 0.35f);
                float overhangY = MathF.Max(6f, layout.EffectiveFontSize * 0.18f);
                if (layout.InlineShadow.Has)
                {
                    overhangX += MathF.Abs(layout.InlineShadow.Dx) + layout.InlineShadow.Blur + 4f;
                    overhangY += MathF.Abs(layout.InlineShadow.Dy) + layout.InlineShadow.Blur + 4f;
                }
                var visualRect = RectangleF.Inflate(layout.Box, overhangX, overhangY);
                if (MathF.Abs(m.AngleRad) > 0.0005f)
                    visualRect = ComputeRotatedBounds(visualRect, ax, ay, m.AngleRad);
                Expand(ref union, visualRect);
            }
            else if (m.Kind.Equals("Shape", StringComparison.OrdinalIgnoreCase))
            {
                RectangleF shapeLocal = RectangleF.Empty;
                foreach (var sh in m.Shapes)
                {
                    float sw = MathF.Max(1f, sh.StrokeWidth);
                    RectangleF sr = sh.Kind switch
                    {
                        "Line" => new RectangleF(MathF.Min(sh.P1, sh.P3) - sw, MathF.Min(sh.P2, sh.P4) - sw,
                            MathF.Max(2f, MathF.Abs(sh.P3 - sh.P1) + sw * 2f), MathF.Max(2f, MathF.Abs(sh.P4 - sh.P2) + sw * 2f)),
                        "Ellipse" => new RectangleF(sh.P1 - sh.P3 - sw, sh.P2 - sh.P4 - sw, (sh.P3 + sw) * 2f, (sh.P4 + sw) * 2f),
                        _ => new RectangleF(sh.P1 - sw, sh.P2 - sw, sh.P3 + sw * 2f, sh.P4 + sw * 2f)
                    };
                    Expand(ref shapeLocal, sr);
                }
                float w = m.W > 0.5f ? m.W : (shapeLocal.IsEmpty ? 0f : shapeLocal.Right);
                float h = m.H > 0.5f ? m.H : (shapeLocal.IsEmpty ? 0f : shapeLocal.Bottom);
                layout.Box = new RectangleF(ax, ay, MathF.Max(1f, w), MathF.Max(1f, h));
                layout.ContentBox = layout.Box;
                var visual = shapeLocal.IsEmpty
                    ? layout.Box
                    : new RectangleF(ax + shapeLocal.X, ay + shapeLocal.Y, shapeLocal.Width, shapeLocal.Height);
                Expand(ref union, visual);
            }
            else // Image
            {
                float w = m.W;
                float h = m.H;
                if ((w <= 0.5f || h <= 0.5f) && !string.IsNullOrWhiteSpace(m.ImageFileName))
                {
                    var bmp = LoadCachedImage(skin, m.ImageFileName);
                    if (bmp != null)
                    {
                        if (w <= 0.5f && h <= 0.5f) { w = bmp.Width; h = bmp.Height; }
                        else if (w <= 0.5f) w = bmp.Width * (h / MathF.Max(1f, bmp.Height));
                        else if (h <= 0.5f) h = bmp.Height * (w / MathF.Max(1f, bmp.Width));
                    }
                }
                layout.Box = new RectangleF(ax, ay, MathF.Max(1f, w), MathF.Max(1f, h));
                layout.ContentBox = layout.Box;
                if (w > 0.5f && h > 0.5f)
                    Expand(ref union, layout.Box);
            }

            items.Add(layout);
            if (!string.IsNullOrWhiteSpace(m.Name))
                layoutByName[m.Name] = layout.Box;
            prevAnchorX = ax;
            prevAnchorY = ay;
            prevBox = layout.Box;
            hasPrev = true;
        }

        if (union.IsEmpty)
            union = new RectangleF(0, 0, 200, 80);

        return (items, union);
    }

    private void RenderStringMeter(Graphics g, ResolvedMeterLayout item, float scale)
    {
        if (string.IsNullOrEmpty(item.EvaluatedText)) return;
        var m = item.Spec;
        var font = GetCachedFont(item.EffectiveFontFace, item.EffectiveFontSize * scale, item.EffectiveFontStyle);
        float extraSpace = item.ExtraCharSpacing * scale;
        var (hAlign, _) = ParseStringAlign(m.StringAlign);

        string[] lines = item.EvaluatedText.Replace("\r\n", "\n").Split('\n');
        float lineH = g.MeasureString("Ag", font, 4000, TypoFmt).Height;
        float startY = item.ContentBox.Y * scale;

        // Collect pattern-scoped inline overrides (Color / Weight / Italic / Size / Face)
        var patternRules = m.InlineSettings.Where(s => !IsWholeStringPattern(s.Pattern)).ToList();

        for (int li = 0; li < lines.Length; li++)
        {
            string line = lines[li];
            float y = startY + li * lineH;
            if (string.IsNullOrEmpty(line)) continue;

            float lineW = MeasureSingleLineWidth(g, line, font, extraSpace);
            float boxLeft = item.ContentBox.X * scale;
            float boxW = item.ContentBox.Width * scale;
            float x = hAlign switch
            {
                StringAlignment.Center => boxLeft + (boxW - lineW) * 0.5f,
                StringAlignment.Far    => boxLeft + boxW - lineW,
                _                      => boxLeft
            };

            // 1. InlineSetting=Shadow
            if (item.InlineShadow.Has && item.InlineShadow.Col.A > 0)
            {
                float sdx = item.InlineShadow.Dx * scale;
                float sdy = item.InlineShadow.Dy * scale;
                float blur = item.InlineShadow.Blur * scale;
                if (blur >= 1.5f)
                {
                    int softA = Math.Clamp((int)(item.InlineShadow.Col.A * 0.45f), 8, 180);
                    Color softCol = Color.FromArgb(softA, item.InlineShadow.Col);
                    float r = MathF.Min(blur * 0.5f, 3.5f);
                    DrawLineText(g, line, font, x + sdx - r, y + sdy, extraSpace, softCol, null, null);
                    DrawLineText(g, line, font, x + sdx + r, y + sdy, extraSpace, softCol, null, null);
                    DrawLineText(g, line, font, x + sdx, y + sdy + r, extraSpace, softCol, null, null);
                }
                DrawLineText(g, line, font, x + sdx, y + sdy, extraSpace, item.InlineShadow.Col, null, null);
            }

            // 2. Legacy StringEffect=Shadow | Border
            if (m.StringEffect.Equals("Shadow", StringComparison.OrdinalIgnoreCase))
            {
                Color effCol = WonderTheme.FromHex(m.EffectColorHex, Math.Clamp(m.EffectColorAlpha, 0, 255));
                DrawLineText(g, line, font, x + 1.2f * scale, y + 1.4f * scale, extraSpace, effCol, null, null);
            }
            else if (m.StringEffect.Equals("Border", StringComparison.OrdinalIgnoreCase))
            {
                Color effCol = WonderTheme.FromHex(m.EffectColorHex, Math.Clamp(m.EffectColorAlpha, 0, 255));
                float d = MathF.Max(1f, 1.1f * scale);
                DrawLineText(g, line, font, x - d, y, extraSpace, effCol, null, null);
                DrawLineText(g, line, font, x + d, y, extraSpace, effCol, null, null);
                DrawLineText(g, line, font, x, y - d, extraSpace, effCol, null, null);
                DrawLineText(g, line, font, x, y + d, extraSpace, effCol, null, null);
            }

            // 3. Main text pass (supports GradientColor, CharacterSpacing, and pattern-matched InlineSettings!)
            Brush? gradBrush = null;
            try
            {
                if (item.InlineGradient.Has && lineW > 2f && lineH > 2f)
                {
                    gradBrush = new LinearGradientBrush(
                        new RectangleF(x, y, MathF.Max(4f, lineW), MathF.Max(4f, lineH)),
                        item.InlineGradient.C1,
                        item.InlineGradient.C2,
                        item.InlineGradient.AngleDeg);
                }

                if (patternRules.Count > 0)
                    DrawStyledRuns(g, line, item, font, x, y, extraSpace, scale, patternRules);
                else
                    DrawLineText(g, line, font, x, y, extraSpace, item.EffectiveColor, gradBrush, null);

                // Faux-bold only when requested weight >= 600 and the font lacks native Bold
                if (item.EffectiveFontStyle.HasFlag(FontStyle.Bold) && !_fonts.HasNativeBold(item.EffectiveFontFace))
                {
                    float off = Math.Clamp(font.Size * 0.025f, 0.45f, 1.25f);
                    DrawLineText(g, line, font, x + off, y, extraSpace, item.EffectiveColor, gradBrush, null);
                }
            }
            finally
            {
                gradBrush?.Dispose();
            }
        }
    }

    private void DrawStyledRuns(
        Graphics g,
        string line,
        ResolvedMeterLayout item,
        Font baseFont,
        float startX,
        float y,
        float extraSpace,
        float scale,
        List<RmInlineSetting> patternRules)
    {
        int len = line.Length;
        var charColors = new Color[len];
        var charSizes = new float[len];
        var charStyles = new FontStyle[len];
        var charFaces = new string[len];
        for (int i = 0; i < len; i++)
        {
            charColors[i] = item.EffectiveColor;
            charSizes[i] = item.EffectiveFontSize;
            charStyles[i] = item.EffectiveFontStyle;
            charFaces[i] = item.EffectiveFontFace;
        }

        foreach (var rule in patternRules)
        {
            if (string.IsNullOrWhiteSpace(rule.Pattern)) continue;
            MatchCollection matches;
            try { matches = Regex.Matches(line, rule.Pattern); }
            catch { continue; }

            var parts = rule.Setting.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length == 0) continue;
            string kind = parts[0];

            foreach (Match mt in matches)
            {
                for (int idx = mt.Index; idx < mt.Index + mt.Length && idx < len; idx++)
                {
                    if (kind.Equals("Color", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
                    {
                        var (hx, al) = RainmeterClockImporter.ParseColorPublic(parts[1]);
                        charColors[idx] = WonderTheme.FromHex(hx, al);
                    }
                    else if (kind.Equals("Size", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2
                             && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float sz))
                    {
                        charSizes[idx] = MathF.Max(6f, sz);
                    }
                    else if (kind.Equals("Weight", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2
                             && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float wt))
                    {
                        if (wt >= 600) charStyles[idx] |= FontStyle.Bold;
                        else charStyles[idx] &= ~FontStyle.Bold;
                    }
                    else if (kind.Equals("Face", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
                    {
                        charFaces[idx] = parts[1].Trim('"', '\'');
                    }
                    else if (kind.Equals("Oblique", StringComparison.OrdinalIgnoreCase) || kind.Equals("Italic", StringComparison.OrdinalIgnoreCase))
                    {
                        charStyles[idx] |= FontStyle.Italic;
                    }
                }
            }
        }

        float cx = startX;
        int iRun = 0;
        while (iRun < len)
        {
            int end = iRun + 1;
            while (end < len
                   && charColors[end] == charColors[iRun]
                   && MathF.Abs(charSizes[end] - charSizes[iRun]) < 0.05f
                   && charStyles[end] == charStyles[iRun]
                   && charFaces[end].Equals(charFaces[iRun], StringComparison.OrdinalIgnoreCase))
                end++;

            string seg = line[iRun..end];
            var segFont = (charFaces[iRun].Equals(item.EffectiveFontFace, StringComparison.OrdinalIgnoreCase)
                           && MathF.Abs(charSizes[iRun] - item.EffectiveFontSize) < 0.05f
                           && charStyles[iRun] == item.EffectiveFontStyle)
                ? baseFont
                : GetCachedFont(charFaces[iRun], charSizes[iRun] * scale, charStyles[iRun]);

            DrawLineText(g, seg, segFont, cx, y, extraSpace, charColors[iRun], null, null);
            cx += MeasureSingleLineWidth(g, seg, segFont, extraSpace);
            if (extraSpace > 0.01f && end < len) cx += extraSpace;
            iRun = end;
        }
    }

    private void DrawLineText(
        Graphics g,
        string text,
        Font font,
        float x,
        float y,
        float extraCharSpace,
        Color color,
        Brush? overrideBrush,
        StringFormat? customFmt)
    {
        var fmt = customFmt ?? TypoFmt;
        Brush br = overrideBrush ?? GetScratchBrush(color);
        if (MathF.Abs(extraCharSpace) < 0.1f || text.Length <= 1)
        {
            g.DrawString(text, font, br, x, y, fmt);
            return;
        }

        float cx = x;
        for (int i = 0; i < text.Length; i++)
        {
            string ch = text[i].ToString();
            g.DrawString(ch, font, br, cx, y, fmt);
            float cw = g.MeasureString(ch, font, 4000, fmt).Width;
            cx += cw + extraCharSpace;
        }
    }

    private static SizeF MeasureMultiLineText(Graphics g, string text, Font font, float extraCharSpace)
    {
        float lineH = g.MeasureString("Ag", font, 4000, TypoFmt).Height;
        if (string.IsNullOrEmpty(text)) return new SizeF(4f, lineH);
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        float maxW = 0f;
        for (int i = 0; i < lines.Length; i++)
        {
            float w = MeasureSingleLineWidth(g, lines[i], font, extraCharSpace);
            if (w > maxW) maxW = w;
        }
        return new SizeF(MathF.Max(2f, maxW), MathF.Max(lineH, lines.Length * lineH));
    }

    private static float MeasureSingleLineWidth(Graphics g, string text, Font font, float extraCharSpace)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        if (MathF.Abs(extraCharSpace) < 0.1f || text.Length <= 1)
            return g.MeasureString(text, font, 4000, TypoFmt).Width;

        float total = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            total += g.MeasureString(text[i].ToString(), font, 4000, TypoFmt).Width;
            if (i < text.Length - 1) total += extraCharSpace;
        }
        return total;
    }

    private static void RenderShapeMeter(Graphics g, ResolvedMeterLayout item, float s)
    {
        float ox = item.AnchorX * s;
        float oy = item.AnchorY * s;

        foreach (var sh in item.Spec.Shapes)
        {
            if (sh.Kind.Equals("Line", StringComparison.OrdinalIgnoreCase))
            {
                float sw = MathF.Max(1f, sh.StrokeWidth * s);
                int a = sh.StrokeAlpha > 0 ? sh.StrokeAlpha : sh.FillAlpha;
                string hex = sh.StrokeAlpha > 0 ? sh.StrokeColorHex : sh.FillColorHex;
                if (a <= 0) continue;
                using var pen = new Pen(WonderTheme.FromHex(hex, a), sw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, ox + sh.P1 * s, oy + sh.P2 * s, ox + sh.P3 * s, oy + sh.P4 * s);
            }
            else if (sh.Kind.Equals("Ellipse", StringComparison.OrdinalIgnoreCase))
            {
                var r = new RectangleF(ox + (sh.P1 - sh.P3) * s, oy + (sh.P2 - sh.P4) * s, sh.P3 * 2f * s, sh.P4 * 2f * s);
                if (sh.FillAlpha > 0)
                {
                    using var br = new SolidBrush(WonderTheme.FromHex(sh.FillColorHex, sh.FillAlpha));
                    g.FillEllipse(br, r);
                }
                if (sh.StrokeWidth > 0.05f && sh.StrokeAlpha > 0)
                {
                    using var pen = new Pen(WonderTheme.FromHex(sh.StrokeColorHex, sh.StrokeAlpha), sh.StrokeWidth * s);
                    g.DrawEllipse(pen, r);
                }
            }
            else // Rectangle
            {
                var r = new RectangleF(ox + sh.P1 * s, oy + sh.P2 * s, sh.P3 * s, sh.P4 * s);
                float rad = MathF.Max(sh.RadiusX, sh.RadiusY) * s;
                if (rad > 0.5f)
                {
                    using var path = WonderTheme.RoundRect(r, rad);
                    if (sh.FillAlpha > 0)
                    {
                        using var br = new SolidBrush(WonderTheme.FromHex(sh.FillColorHex, sh.FillAlpha));
                        g.FillPath(br, path);
                    }
                    if (sh.StrokeWidth > 0.05f && sh.StrokeAlpha > 0)
                    {
                        using var pen = new Pen(WonderTheme.FromHex(sh.StrokeColorHex, sh.StrokeAlpha), sh.StrokeWidth * s);
                        g.DrawPath(pen, path);
                    }
                }
                else
                {
                    if (sh.FillAlpha > 0)
                    {
                        using var br = new SolidBrush(WonderTheme.FromHex(sh.FillColorHex, sh.FillAlpha));
                        g.FillRectangle(br, r);
                    }
                    if (sh.StrokeWidth > 0.05f && sh.StrokeAlpha > 0)
                    {
                        using var pen = new Pen(WonderTheme.FromHex(sh.StrokeColorHex, sh.StrokeAlpha), sh.StrokeWidth * s);
                        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                    }
                }
            }
        }
    }

    private void RenderImageMeter(Graphics g, RainmeterClockSpec skin, ResolvedMeterLayout item, float s)
    {
        var m = item.Spec;
        if (string.IsNullOrWhiteSpace(m.ImageFileName)) return;
        var bmp = LoadCachedImage(skin, m.ImageFileName);
        if (bmp == null) return;

        var dest = new RectangleF(item.Box.X * s, item.Box.Y * s, item.Box.Width * s, item.Box.Height * s);
        if (dest.Width < 1f || dest.Height < 1f) return;

        bool needsAttr = m.ImageAlpha < 255 || !string.IsNullOrWhiteSpace(m.ImageTintHex);
        if (!needsAttr)
        {
            g.DrawImage(bmp, dest);
            return;
        }

        using var attr = new ImageAttributes();
        var cm = new ColorMatrix();
        if (!string.IsNullOrWhiteSpace(m.ImageTintHex))
        {
            var tint = WonderTheme.FromHex(m.ImageTintHex, 255);
            cm.Matrix00 = tint.R / 255f;
            cm.Matrix11 = tint.G / 255f;
            cm.Matrix22 = tint.B / 255f;
        }
        cm.Matrix33 = Math.Clamp(m.ImageAlpha, 0, 255) / 255f;
        attr.SetColorMatrix(cm);
        PointF[] pts = [new(dest.Left, dest.Top), new(dest.Right, dest.Top), new(dest.Left, dest.Bottom)];
        g.DrawImage(bmp, pts, new RectangleF(0, 0, bmp.Width, bmp.Height), GraphicsUnit.Pixel, attr);
    }

    private Bitmap? LoadCachedImage(RainmeterClockSpec skin, string fileName)
    {
        if (string.IsNullOrWhiteSpace(skin.AssetFolder) || string.IsNullOrWhiteSpace(fileName)) return null;
        string full = Path.Combine(_assetsRootDir, skin.AssetFolder, fileName);
        if (_imageCache.TryGetValue(full, out var cached)) return cached;
        if (!File.Exists(full)) return null;
        try
        {
            using var raw = new Bitmap(full);
            var copy = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppPArgb);
            using (var gg = Graphics.FromImage(copy)) gg.DrawImage(raw, 0, 0, raw.Width, raw.Height);
            _imageCache[full] = copy;
            return copy;
        }
        catch { return null; }
    }

    private Font GetCachedFont(string face, float sizePt, FontStyle style)
    {
        int halfPt = Math.Clamp((int)MathF.Round(sizePt * 2f), 12, 480);
        var key = (face, halfPt, style);
        if (_fontCache.TryGetValue(key, out var f)) return f;
        if (_fontCache.Count > 24)
        {
            foreach (var old in _fontCache.Values) old.Dispose();
            _fontCache.Clear();
        }
        f = _fonts.CreateFont(face, halfPt * 0.5f, style);
        _fontCache[key] = f;
        return f;
    }

    private static void ApplyWholeStringInlineSettings(ResolvedMeterLayout layout)
    {
        foreach (var ins in layout.Spec.InlineSettings)
        {
            if (!IsWholeStringPattern(ins.Pattern)) continue;
            var parts = ins.Setting.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length == 0) continue;
            string kind = parts[0];

            if (kind.Equals("CharacterSpacing", StringComparison.OrdinalIgnoreCase))
            {
                float left = parts.Length >= 2 ? (float)RainmeterClockImporter.TryEvalDoublePublic(parts[1], 0) : 0f;
                float right = parts.Length >= 3 ? (float)RainmeterClockImporter.TryEvalDoublePublic(parts[2], 0) : 0f;
                layout.ExtraCharSpacing = Math.Clamp(left + right, -10f, 80f);
            }
            else if (kind.Equals("Shadow", StringComparison.OrdinalIgnoreCase) && parts.Length >= 5)
            {
                float dx = (float)RainmeterClockImporter.TryEvalDoublePublic(parts[1], 0);
                float dy = (float)RainmeterClockImporter.TryEvalDoublePublic(parts[2], 0);
                float blur = (float)RainmeterClockImporter.TryEvalDoublePublic(parts[3], 0);
                var (hx, al) = RainmeterClockImporter.ParseColorPublic(parts[4]);
                layout.InlineShadow = (true, dx, dy, blur, WonderTheme.FromHex(hx, al));
            }
            else if (kind.Equals("Color", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
            {
                var (hx, al) = RainmeterClockImporter.ParseColorPublic(parts[1]);
                layout.EffectiveColor = WonderTheme.FromHex(hx, al);
            }
            else if (kind.Equals("GradientColor", StringComparison.OrdinalIgnoreCase) && parts.Length >= 4)
            {
                float ang = (float)RainmeterClockImporter.TryEvalDoublePublic(parts[1], 0);
                var (h1, a1) = RainmeterClockImporter.ParseColorPublic(parts[2].Split(';')[0]);
                var (h2, a2) = RainmeterClockImporter.ParseColorPublic(parts[^1].Split(';')[0]);
                layout.InlineGradient = (true, ang, WonderTheme.FromHex(h1, a1), WonderTheme.FromHex(h2, a2));
            }
            else if (kind.Equals("Weight", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
            {
                double wt = RainmeterClockImporter.TryEvalDoublePublic(parts[1], 400);
                if (wt >= 600) layout.EffectiveFontStyle |= FontStyle.Bold;
                else layout.EffectiveFontStyle &= ~FontStyle.Bold;
            }
            else if (kind.Equals("Size", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
            {
                float sz = (float)RainmeterClockImporter.TryEvalDoublePublic(parts[1], layout.EffectiveFontSize);
                layout.EffectiveFontSize = MathF.Max(6f, sz);
            }
            else if (kind.Equals("Face", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
            {
                layout.EffectiveFontFace = parts[1].Trim('"', '\'');
            }
            else if (kind.Equals("Oblique", StringComparison.OrdinalIgnoreCase) || kind.Equals("Italic", StringComparison.OrdinalIgnoreCase))
            {
                layout.EffectiveFontStyle |= FontStyle.Italic;
            }
            else if (kind.Equals("Case", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
            {
                layout.EffectiveCase = parts[1];
            }
        }
    }

    private static bool IsWholeStringPattern(string? pattern) =>
        string.IsNullOrWhiteSpace(pattern) || pattern is ".*" or "^.*$" or ".+";

    private static FontStyle BuildBaseFontStyle(RmMeterSpec m)
    {
        FontStyle st = FontStyle.Regular;
        if (m.FontWeight >= 600 || m.StringStyle.Contains("Bold", StringComparison.OrdinalIgnoreCase))
            st |= FontStyle.Bold;
        if (m.StringStyle.Contains("Italic", StringComparison.OrdinalIgnoreCase)
            || m.StringStyle.Contains("Oblique", StringComparison.OrdinalIgnoreCase))
            st |= FontStyle.Italic;
        return st;
    }

    private static (StringAlignment H, StringAlignment V) ParseStringAlign(string raw)
    {
        string s = raw ?? "LeftTop";
        StringAlignment h = s.StartsWith("Center", StringComparison.OrdinalIgnoreCase) ? StringAlignment.Center
            : (s.StartsWith("Right", StringComparison.OrdinalIgnoreCase) ? StringAlignment.Far : StringAlignment.Near);
        StringAlignment v = s.EndsWith("Center", StringComparison.OrdinalIgnoreCase) && s.Length > 6 ? StringAlignment.Center
            : (s.EndsWith("Bottom", StringComparison.OrdinalIgnoreCase) ? StringAlignment.Far : StringAlignment.Near);
        return (h, v);
    }

    private static string ExpandMeterRefs(string raw, Dictionary<string, RectangleF> layoutByName)
    {
        if (string.IsNullOrEmpty(raw) || !raw.Contains('[')) return raw;
        return SectionVarRx.Replace(raw, mt =>
        {
            var parts = mt.Groups[1].Value.Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !layoutByName.TryGetValue(parts[0], out var box))
                return mt.Value;
            float val = parts[1].ToUpperInvariant() switch
            {
                "X"  => box.X,
                "Y"  => box.Y,
                "W"  => box.Width,
                "H"  => box.Height,
                "XW" => box.Right,
                "YH" => box.Bottom,
                _    => 0f
            };
            return val.ToString("0.###", CultureInfo.InvariantCulture);
        });
    }

    private static float ResolveCoord(string raw, float prevAnchor, float prevEdge)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0f;
        string s = raw.Trim();
        if (s.EndsWith('R'))
            return prevEdge + (float)RainmeterClockImporter.TryEvalDoublePublic(s[..^1], 0);
        if (s.EndsWith('r'))
            return prevAnchor + (float)RainmeterClockImporter.TryEvalDoublePublic(s[..^1], 0);
        return (float)RainmeterClockImporter.TryEvalDoublePublic(s, 0);
    }

    private static RectangleF ComputeRotatedBounds(RectangleF r, float pivotX, float pivotY, float angleRad)
    {
        float cos = MathF.Cos(angleRad), sin = MathF.Sin(angleRad);
        ReadOnlySpan<PointF> corners = [new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom)];
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var pt in corners)
        {
            float dx = pt.X - pivotX, dy = pt.Y - pivotY;
            float rx = pivotX + dx * cos - dy * sin;
            float ry = pivotY + dx * sin + dy * cos;
            if (rx < minX) minX = rx;
            if (ry < minY) minY = ry;
            if (rx > maxX) maxX = rx;
            if (ry > maxY) maxY = ry;
        }
        return new RectangleF(minX, minY, MathF.Max(1f, maxX - minX), MathF.Max(1f, maxY - minY));
    }

    private static Dictionary<string, string> EvaluateMeasures(RainmeterClockSpec skin, DateTime now)
    {
        var vals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ms in skin.Measures)
        {
            string val = ms.Kind.Equals("String", StringComparison.OrdinalIgnoreCase)
                ? RainmeterClockImporter.StripOuterQuotes(ms.StaticText)
                : FormatStrftime(now, RainmeterClockImporter.StripOuterQuotes(ms.Format));

            if (ms.Substitutes.Count > 0)
            {
                foreach (var rule in ms.Substitutes)
                {
                    if (string.IsNullOrEmpty(rule.Pattern)) continue;
                    if (ms.RegExpSubstitute)
                    {
                        try { val = Regex.Replace(val, rule.Pattern, rule.Replacement); } catch { }
                    }
                    else
                    {
                        val = val.Replace(rule.Pattern, rule.Replacement, StringComparison.Ordinal);
                    }
                }
            }
            vals[ms.Name] = val;
        }
        return vals;
    }

    private static string EvaluateMeterText(RmMeterSpec m, Dictionary<string, string> measureVals)
    {
        string body;
        if (string.IsNullOrEmpty(m.Text))
        {
            body = m.MeasureNames.Count > 0 && measureVals.TryGetValue(m.MeasureNames[0], out var firstVal)
                ? firstVal
                : "";
        }
        else
        {
            body = RainmeterClockImporter.StripOuterQuotes(m.Text);
            // Replace %1, %2, ... (highest index first so %10 doesn't collide with %1)
            for (int i = m.MeasureNames.Count; i >= 1; i--)
            {
                string mv = measureVals.TryGetValue(m.MeasureNames[i - 1], out var v) ? v : "";
                body = body.Replace($"%{i}", mv, StringComparison.Ordinal);
            }
            // Replace dynamic [MeasureName] section variables
            body = SectionVarRx.Replace(body, mt =>
            {
                string key = mt.Groups[1].Value.Split(':')[0].Trim();
                return measureVals.TryGetValue(key, out var v) ? v : mt.Value;
            });
        }

        return $"{RainmeterClockImporter.StripOuterQuotes(m.Prefix)}{body}{RainmeterClockImporter.StripOuterQuotes(m.Postfix)}".Replace("#CRLF#", "\n", StringComparison.OrdinalIgnoreCase);
    }

    private static string ApplyStringCase(string s, string mode)
    {
        if (string.IsNullOrEmpty(s)) return s;
        return mode.ToLowerInvariant() switch
        {
            "upper"  => s.ToUpperInvariant(),
            "lower"  => s.ToLowerInvariant(),
            "proper" => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s.ToLower()),
            _        => s
        };
    }

    internal static string FormatStrftime(DateTime dt, string format)
    {
        if (string.IsNullOrEmpty(format)) return dt.ToString("HH:mm:ss");
        var sb = new StringBuilder(format.Length + 16);
        int i = 0;
        while (i < format.Length)
        {
            if (format[i] != '%' || i + 1 >= format.Length)
            {
                sb.Append(format[i++]);
                continue;
            }

            i++; // skip '%'
            bool noPad = false;
            if (format[i] is '#' or '-' or '_' && i + 1 < format.Length)
            {
                noPad = format[i] is '#' or '-';
                i++;
            }

            char code = format[i++];
            switch (code)
            {
                case '%': sb.Append('%'); break;
                case 'H': sb.Append(noPad ? dt.ToString("H") : dt.ToString("HH")); break;
                case 'k': sb.Append(dt.ToString("H")); break;
                case 'I': sb.Append(noPad ? dt.ToString("h") : dt.ToString("hh")); break;
                case 'l': sb.Append(dt.ToString("h")); break;
                case 'M': sb.Append(noPad ? dt.ToString("m") : dt.ToString("mm")); break;
                case 'S': sb.Append(noPad ? dt.ToString("s") : dt.ToString("ss")); break;
                case 'p': sb.Append(dt.ToString("tt")); break;
                case 'P': sb.Append(dt.ToString("tt").ToLowerInvariant()); break;
                case 'A': sb.Append(dt.ToString("dddd")); break;
                case 'a': sb.Append(dt.ToString("ddd")); break;
                case 'B': sb.Append(dt.ToString("MMMM")); break;
                case 'b':
                case 'h': sb.Append(dt.ToString("MMM")); break;
                case 'm': sb.Append(noPad ? dt.ToString("%M") : dt.ToString("MM")); break;
                case 'd': sb.Append(noPad ? dt.ToString("%d") : dt.ToString("dd")); break;
                case 'e': sb.Append(dt.ToString("%d")); break;
                case 'Y': sb.Append(dt.ToString("yyyy")); break;
                case 'y': sb.Append(dt.ToString("yy")); break;
                case 'w': sb.Append(((int)dt.DayOfWeek).ToString(CultureInfo.InvariantCulture)); break;
                case 'u': sb.Append((dt.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)dt.DayOfWeek).ToString(CultureInfo.InvariantCulture)); break;
                case 'j': sb.Append(dt.DayOfYear.ToString("000", CultureInfo.InvariantCulture)); break;
                case 'R': sb.Append(dt.ToString("HH:mm")); break;
                case 'T':
                case 'X': sb.Append(dt.ToString("HH:mm:ss")); break;
                case 'r': sb.Append(dt.ToString("hh:mm:ss tt")); break;
                case 'D': sb.Append(dt.ToString("MM/dd/yy")); break;
                case 'F': sb.Append(dt.ToString("yyyy-MM-dd")); break;
                case 'x': sb.Append(dt.ToShortDateString()); break;
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                default:
                    sb.Append('%').Append(code);
                    break;
            }
        }
        return sb.ToString();
    }
}
