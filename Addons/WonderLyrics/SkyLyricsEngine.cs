using System.Drawing;
using System.Drawing.Drawing2D;
using WonderWidgets.SDK;

namespace WonderLyricsAddon;

internal sealed record TimedSkyWord(
    int LineIndex,
    int WordIndex,
    string Text,
    double AppearSec,
    double EndSec,
    float CenterX,
    float CenterY,
    float BaseW,
    float BaseH,
    float AngleDeg,
    float ScaleFactor,
    float FloatPhase,
    bool IsParenthetical);

internal sealed class SkyLyricsEngine : IDisposable
{
    private static readonly StringFormat SharedCenterFmt = new()
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
        FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip
    };

    private int _cachedLayoutHash;
    private readonly Dictionary<int, List<TimedSkyWord>> _lineCache = new();
    private readonly Dictionary<(string Fam, int HalfPx, FontStyle Style), Font> _fontCache = new();
    private readonly Dictionary<(int Line, int Word), float> _wordDropFocus = new();
    private readonly Dictionary<(int Line, int Word), (float Opacity, float Scale, float Focus, bool IsNewest)> _lastRenderedState = new();

    private Font GetCachedFont(string family, float sizePx, FontStyle style, Func<string, float, FontStyle, Font> factory)
    {
        int halfPx = Math.Clamp((int)MathF.Round(sizePx * 2f), 16, 180);
        var key = (family, halfPx, style);
        if (_fontCache.TryGetValue(key, out var f)) return f;
        if (_fontCache.Count > 64) ClearFontCache();
        f = factory(family, halfPx * 0.5f, style);
        _fontCache[key] = f;
        return f;
    }

    private void ClearFontCache()
    {
        foreach (var f in _fontCache.Values) f.Dispose();
        _fontCache.Clear();
    }

    public void Dispose() => ClearFontCache();

    public void InvalidateLayout()
    {
        _lineCache.Clear();
        _wordDropFocus.Clear();
        _lastRenderedState.Clear();
        _cachedLayoutHash = 0;
    }

    public List<TimedSkyWord> GetOrBuildLineWords(
        Graphics g,
        TrackLyrics lyrics,
        int lineIdx,
        double durSec,
        RectangleF skyRect,
        WonderLyricsConfig cfg,
        Func<string, float, FontStyle, Font> fontFactory)
    {
        int zoneHash = 0;
        if (cfg.SkyZones != null)
        {
            foreach (var z in cfg.SkyZones)
                zoneHash = HashCode.Combine(zoneHash, z.X, z.Y, z.W, z.H, z.IsBlock);
        }

        int layoutHash = HashCode.Combine(
            lyrics.Title,
            lyrics.Lines.Count,
            lyrics.FocusWords?.Count ?? 0,
            (int)MathF.Round(skyRect.Width),
            (int)MathF.Round(skyRect.Height),
            cfg.ActiveFontSize,
            cfg.FontFamily,
            HashCode.Combine(cfg.SkyMaxRotation, cfg.SkySpread, cfg.SkyFlow, cfg.SkySizeVariety, cfg.SkyWordTiming, (int)MathF.Round(cfg.SkyWordPace * 100f), cfg.Uppercase, zoneHash));

        if (layoutHash != _cachedLayoutHash)
        {
            _lineCache.Clear();
            _wordDropFocus.Clear();
            _lastRenderedState.Clear();
            _cachedLayoutHash = layoutHash;
        }

        if (_lineCache.TryGetValue(lineIdx, out var cached))
            return cached;

        var built = BuildLineWords(g, lyrics, lineIdx, durSec, skyRect, cfg, fontFactory);
        _lineCache[lineIdx] = built;
        return built;
    }

    private static (double Start, double End) GetEffectiveLineWindow(TrackLyrics lyrics, int lineIdx, double durSec)
    {
        int n = lyrics.Lines.Count;
        if (n <= 0 || lineIdx < 0 || lineIdx >= n) return (0, 3.0);

        if (!lyrics.IsSynced && durSec > 1.0)
        {
            double lineDur = durSec / n;
            double s = lineIdx * lineDur;
            return (s, (lineIdx + 1) * lineDur);
        }

        double lineStart = lyrics.Lines[lineIdx].TimeSec;
        double rawNext = (lineIdx + 1 < n)
            ? lyrics.Lines[lineIdx + 1].TimeSec
            : (durSec > lineStart + 0.5 ? durSec : lineStart + 4.0);
        return (lineStart, Math.Max(lineStart + 0.4, rawNext));
    }

    private List<TimedSkyWord> BuildLineWords(
        Graphics g,
        TrackLyrics lyrics,
        int lineIdx,
        double durSec,
        RectangleF skyRect,
        WonderLyricsConfig cfg,
        Func<string, float, FontStyle, Font> fontFactory)
    {
        var result = new List<TimedSkyWord>();
        if (lineIdx < 0 || lineIdx >= lyrics.Lines.Count) return result;

        var line = lyrics.Lines[lineIdx];
        if (string.IsNullOrWhiteSpace(line.Text)) return result;

        var (lineStart, rawNext) = GetEffectiveLineWindow(lyrics, lineIdx, durSec);
        double rawGap = Math.Max(0.4, rawNext - lineStart);

        var timedTokens = new List<(string Text, double Start, double End, bool IsParen)>();

        if (line.Words is { Length: > 0 } enhWords)
        {
            int parenDepth = 0;
            for (int i = 0; i < enhWords.Length; i++)
            {
                string t = enhWords[i].Text.Trim();
                if (string.IsNullOrEmpty(t)) continue;
                bool isParen = ComputeParenToken(t, ref parenDepth);
                double ws = enhWords[i].TimeSec;
                double we = (i + 1 < enhWords.Length) ? enhWords[i + 1].TimeSec : Math.Min(rawNext, ws + 0.55);
                timedTokens.Add((t, ws, Math.Max(ws + 0.15, we), isParen));
            }
        }
        else
        {
            string[] rawWords = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (rawWords.Length == 0) return result;

            float pace = Math.Clamp(cfg.SkyWordPace, 0.55f, 1.80f);
            double naturalMax = Math.Max(1.1, rawWords.Length * 0.50) / pace;
            double vocalSpan = Math.Min(rawGap * 0.85, naturalMax);
            vocalSpan = Math.Max(Math.Min(rawGap * 0.92, rawWords.Length * 0.14), vocalSpan);

            double[] weights = new double[rawWords.Length];
            double totalW = 0;
            for (int i = 0; i < rawWords.Length; i++)
            {
                double w = cfg.SkyWordTiming == "Even Split" ? 1.0 : EstimateWordWeight(rawWords[i]);
                weights[i] = w;
                totalW += w;
            }
            if (totalW <= 0) totalW = rawWords.Length;

            int parenDepth = 0;
            double cursor = lineStart;
            for (int i = 0; i < rawWords.Length; i++)
            {
                bool isParen = ComputeParenToken(rawWords[i], ref parenDepth);
                double slice = vocalSpan * (weights[i] / totalW);
                timedTokens.Add((rawWords[i], cursor, cursor + slice, isParen));
                cursor += slice;
            }
        }

        if (timedTokens.Count == 0) return result;

        int seed = HashCode.Combine(lineIdx * 7919, line.Text.GetHashCode(StringComparison.Ordinal), 0x51A7);
        var rng = new Random(seed);

        float spreadNorm = cfg.SkySpread switch
        {
            "Compact"  => 0.64f,
            "Wide Sky" => 0.92f,
            _          => 0.80f
        };

        float insetX = skyRect.Width * (1f - spreadNorm) * 0.5f;
        float insetY = skyRect.Height * (1f - spreadNorm) * 0.5f;
        var area = new RectangleF(
            skyRect.X + insetX,
            skyRect.Y + insetY,
            MathF.Max(120f, skyRect.Width - insetX * 2f),
            MathF.Max(70f, skyRect.Height - insetY * 2f));

        var placedBoxes = new List<RectangleF>(timedTokens.Count);
        float maxRot = Math.Clamp(cfg.SkyMaxRotation, 0, 25);
        float sizeVar = Math.Clamp(cfg.SkySizeVariety / 100f, 0f, 0.40f);
        string fam = cfg.ActiveWeight == "SemiBold" && cfg.FontFamily.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase)
            ? "Segoe UI Semibold" : cfg.FontFamily;

        int count = timedTokens.Count;
        bool gentleFlow = cfg.SkyFlow == "Gentle Flow";
        var zones = cfg.SkyZones;
        bool hasZones = zones != null && zones.Count > 0;
        bool hasAllowZones = hasZones && zones!.Any(z => !z.IsBlock);
        var allowList = hasAllowZones ? zones!.Where(z => !z.IsBlock).ToList() : null;

        // Center horizontal word span within the sky bounds
        float spanFrac = count <= 1 ? 0f : Math.Clamp(0.30f + count * 0.085f, 0.36f, 0.88f);
        // Gentle alternating center bias (±5%) so lines feel alive yet evenly balanced across left & right
        float centerBias = ((lineIdx % 2 == 0) ? -1f : 1f) * (0.02f + (float)rng.NextDouble() * 0.04f);
        float spanCenter = area.Left + area.Width * (0.50f + centerBias);
        float spanW = area.Width * spanFrac;
        float spanLeft = Math.Clamp(spanCenter - spanW * 0.5f, area.Left, area.Right - spanW);
        float spanRight = Math.Min(area.Right, spanLeft + spanW);

        // Gentle vertical arc phase & alternating vertical center so lines float across upper, mid, and lower sky evenly
        float baseBandY = area.Top + area.Height * (0.30f + ((lineIdx * 37) % 100) / 100f * 0.40f);
        float waveAmp = area.Height * (gentleFlow ? 0.22f : 0.34f);
        float waveFreq = gentleFlow ? 1.15f : 1.75f;
        float wavePhase = (float)(rng.NextDouble() * Math.PI * 2.0);
        float prevX = spanLeft;
        float prevY = baseBandY;

        for (int i = 0; i < count; i++)
        {
            bool isParen = timedTokens[i].IsParen;
            string disp = cfg.Uppercase ? timedTokens[i].Text.ToUpperInvariant() : timedTokens[i].Text;

            // Word-weight driven sizing: light connectors render smaller, heavy/emotional/focused words render larger
            float focusHint = (lyrics.FocusWords != null && lyrics.FocusWords.TryGetValue($"{lineIdx}:{i}", out float fh)) ? fh : 0f;
            float salience = LyricsFocusAnalyzer.ComputeWordSalience(timedTokens[i].Text, isParen, focusHint);
            float weightDelta = (salience - 0.50f) * 2f; // -0.70 .. +1.00
            float scaleFac = isParen
                ? 0.74f
                : Math.Clamp(1f + weightDelta * MathF.Max(0.14f, sizeVar * 1.15f), 0.72f, 1.44f);

            // Subtle tasteful rotation that complements the reading direction
            float angleSign = (i % 2 == 0 ? 1f : -1f);
            float angle = angleSign * (0.25f + (float)rng.NextDouble() * 0.75f) * maxRot * (isParen ? 1.15f : 1f);
            float floatPhase = (float)(rng.NextDouble() * Math.PI * 2.0);

            FontStyle fStyle = (isParen
                ? FontStyle.Italic
                : ((cfg.ActiveWeight == "Bold" ? FontStyle.Bold : FontStyle.Regular) | (cfg.Italic ? FontStyle.Italic : 0)));

            var f = GetCachedFont(fam, cfg.ActiveFontSize * scaleFac, fStyle, fontFactory);
            SizeF sz = g.MeasureString(disp, f, 2000, SharedCenterFmt);

            float rad = MathF.Abs(angle) * MathF.PI / 180f;
            float rotW = sz.Width * MathF.Cos(rad) + sz.Height * MathF.Sin(rad) + 18f;
            float rotH = sz.Width * MathF.Sin(rad) + sz.Height * MathF.Cos(rad) + 14f;

            float minX = area.Left + rotW * 0.5f;
            float maxX = MathF.Max(minX, area.Right - rotW * 0.5f);
            float minY = area.Top + rotH * 0.5f;
            float maxY = MathF.Max(minY, area.Bottom - rotH * 0.5f);

            // Natural left-to-right eye slot centered across the sky
            float t = count <= 1 ? 0.5f : i / (float)(count - 1);
            float slotX = count <= 1 ? spanCenter : (spanLeft + t * (spanRight - spanLeft));
            // Keep parenthetical words tucked slightly softer above/below the main arc
            float parenOffsetY = isParen ? ((i % 2 == 0 ? 1f : -1f) * MathF.Min(38f, area.Height * 0.14f)) : 0f;
            float slotY = baseBandY + MathF.Sin(t * MathF.PI * waveFreq + wavePhase) * waveAmp + parenOffsetY;

            float bestX = Math.Clamp(slotX, minX, maxX);
            float bestY = Math.Clamp(slotY, minY, maxY);
            float bestPenalty = float.MaxValue;

            int maxAttempts = hasZones ? 64 : 36;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                float cx, cy;
                if (hasAllowZones && allowList != null && attempt < 42)
                {
                    var az = allowList[rng.Next(allowList.Count)];
                    float ax1 = skyRect.X + az.X * skyRect.Width + rotW * 0.5f;
                    float ax2 = skyRect.X + (az.X + az.W) * skyRect.Width - rotW * 0.5f;
                    float ay1 = skyRect.Y + az.Y * skyRect.Height + rotH * 0.5f;
                    float ay2 = skyRect.Y + (az.Y + az.H) * skyRect.Height - rotH * 0.5f;
                    if (ax2 < ax1) { float mid = skyRect.X + (az.X + az.W * 0.5f) * skyRect.Width; ax1 = ax2 = mid; }
                    if (ay2 < ay1) { float mid = skyRect.Y + (az.Y + az.H * 0.5f) * skyRect.Height; ay1 = ay2 = mid; }
                    // Prefer left-to-right order inside the allow box too!
                    float biasT = Math.Clamp(t + ((float)rng.NextDouble() * 2f - 1f) * 0.18f, 0f, 1f);
                    cx = Math.Clamp(ax1 + biasT * (ax2 - ax1), minX, maxX);
                    cy = Math.Clamp(ay1 + (float)rng.NextDouble() * (ay2 - ay1), minY, maxY);
                }
                else if (attempt < 28)
                {
                    float jx = ((float)rng.NextDouble() * 2f - 1f) * (gentleFlow ? area.Width * 0.045f : area.Width * 0.11f);
                    float jy = ((float)rng.NextDouble() * 2f - 1f) * (gentleFlow ? area.Height * 0.14f : area.Height * 0.26f);
                    cx = Math.Clamp(slotX + jx, minX, maxX);
                    cy = Math.Clamp(slotY + jy, minY, maxY);
                }
                else
                {
                    cx = minX + (float)rng.NextDouble() * (maxX - minX);
                    cy = minY + (float)rng.NextDouble() * (maxY - minY);
                }

                var cand = new RectangleF(cx - rotW * 0.5f, cy - rotH * 0.5f, rotW, rotH);
                float penalty = ComputeOverlapPenalty(cand, placedBoxes);
                if (hasZones)
                    penalty += ComputeZonePenalty(cand, skyRect, zones!, hasAllowZones);

                // Strong eye-tracking preference: avoid backtracking right-to-left over the previous word!
                if (i > 0 && cx < prevX + 12f)
                    penalty += (prevX + 12f - cx) * 4.5f;

                // Keep vertical jumps smooth so eye tracking feels effortless
                if (i > 0)
                {
                    float dyAbs = MathF.Abs(cy - prevY);
                    float maxNiceDy = area.Height * (gentleFlow ? 0.34f : 0.48f);
                    if (dyAbs > maxNiceDy)
                        penalty += (dyAbs - maxNiceDy) * 2.0f;
                }

                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    bestX = cx;
                    bestY = cy;
                    if (penalty <= 1f) break;
                }
            }

            placedBoxes.Add(new RectangleF(bestX - rotW * 0.5f, bestY - rotH * 0.5f, rotW, rotH));
            result.Add(new TimedSkyWord(
                lineIdx, i, disp,
                timedTokens[i].Start, timedTokens[i].End,
                bestX, bestY, sz.Width, sz.Height, angle, scaleFac, floatPhase, isParen));
            prevX = bestX;
            prevY = bestY;
        }

        return result;
    }

    private static bool ComputeParenToken(string token, ref int depth)
    {
        bool startedInside = depth > 0;
        bool opens = false;
        foreach (char c in token)
        {
            if (c is '(' or '[') { depth++; opens = true; }
            else if (c is ')' or ']') { depth = Math.Max(0, depth - 1); }
        }
        return startedInside || opens;
    }

    private static float ComputeZonePenalty(RectangleF cand, RectangleF skyRect, List<SkyRectZone> zones, bool hasAllowZones)
    {
        if (skyRect.Width <= 1f || skyRect.Height <= 1f) return 0f;
        float pen = 0f;

        for (int i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            if (!z.IsBlock) continue;
            var br = new RectangleF(skyRect.X + z.X * skyRect.Width, skyRect.Y + z.Y * skyRect.Height, z.W * skyRect.Width, z.H * skyRect.Height);
            if (cand.IntersectsWith(br))
                pen += 100000f;
        }

        if (hasAllowZones)
        {
            var center = new PointF(cand.X + cand.Width * 0.5f, cand.Y + cand.Height * 0.5f);
            bool insideAllow = false;
            for (int i = 0; i < zones.Count; i++)
            {
                var z = zones[i];
                if (z.IsBlock) continue;
                var ar = new RectangleF(skyRect.X + z.X * skyRect.Width, skyRect.Y + z.Y * skyRect.Height, z.W * skyRect.Width, z.H * skyRect.Height);
                if (ar.Contains(center)) { insideAllow = true; break; }
            }
            if (!insideAllow) pen += 100000f;
        }

        return pen;
    }

    private static float ComputeOverlapPenalty(RectangleF cand, List<RectangleF> placed)
    {
        float pen = 0f;
        for (int i = 0; i < placed.Count; i++)
        {
            var r = placed[i];
            float ox = MathF.Min(cand.Right, r.Right) - MathF.Max(cand.Left, r.Left);
            float oy = MathF.Min(cand.Bottom, r.Bottom) - MathF.Max(cand.Top, r.Top);
            if (ox > 0 && oy > 0)
                pen += ox * oy + 650f;
        }
        return pen;
    }

    private static double EstimateWordWeight(string word)
    {
        if (string.IsNullOrEmpty(word)) return 0.5;
        int vowels = 0;
        bool prevV = false;
        foreach (char ch in word.ToLowerInvariant())
        {
            bool isV = ch is 'a' or 'e' or 'i' or 'o' or 'u' or 'y';
            if (isV && !prevV) vowels++;
            prevV = isV;
        }
        double syl = Math.Max(1, vowels);
        double w = 0.55 + syl * 0.55 + Math.Min(word.Length, 12) * 0.04;
        char last = word[^1];
        if (last is ',' or ';' or ':') w += 0.45;
        else if (last is '.' or '!' or '?' or '—') w += 0.70;
        return w;
    }

    public void RenderSky(
        Graphics g,
        TrackLyrics lyrics,
        int activeIdx,
        double posSec,
        double durSec,
        float dropBoost,
        RectangleF skyRect,
        WonderLyricsConfig cfg,
        Color activeColor,
        Color gradColor,
        Color inactiveBase,
        Color glowColor,
        Color accent,
        Func<string, float, FontStyle, Font> fontFactory)
    {
        if (!cfg.LockPosition || cfg.SkyShowGuide)
        {
            using var guideP = WonderTheme.RoundRect(skyRect, 14f);
            using var guidePen = new Pen(Color.FromArgb(cfg.LockPosition ? 55 : 120, accent), 1.3f) { DashStyle = DashStyle.Dash };
            g.DrawPath(guidePen, guideP);

            if (cfg.SkyZones != null)
            {
                foreach (var z in cfg.SkyZones)
                {
                    var zr = new RectangleF(skyRect.X + z.X * skyRect.Width, skyRect.Y + z.Y * skyRect.Height, z.W * skyRect.Width, z.H * skyRect.Height);
                    Color c = z.IsBlock ? Color.FromArgb(239, 68, 68) : Color.FromArgb(59, 255, 83);
                    using var zp = WonderTheme.RoundRect(zr, 8f);
                    using var zbr = new SolidBrush(Color.FromArgb(40, c));
                    using var zpen = new Pen(Color.FromArgb(115, c), 1.2f) { DashStyle = DashStyle.Dash };
                    g.FillPath(zbr, zp);
                    g.DrawPath(zpen, zp);
                }
            }
        }

        bool explicitInstrumental = (activeIdx < 0 && lyrics.Lines.Count > 0 && lyrics.Lines[0].TimeSec > posSec + 0.3)
                                 || (activeIdx >= 0 && activeIdx < lyrics.Lines.Count && string.IsNullOrWhiteSpace(lyrics.Lines[activeIdx].Text));

        bool inLongGap = false;
        double gapStartSec = 0, gapEndSec = 0;
        if (!explicitInstrumental && activeIdx >= 0 && activeIdx < lyrics.Lines.Count)
        {
            var (curStart, nextStart) = GetEffectiveLineWindow(lyrics, activeIdx, durSec);
            var curLine = lyrics.Lines[activeIdx];
            double vocalEnd;
            if (curLine.Words is { Length: > 0 } wArr)
            {
                vocalEnd = wArr[^1].TimeSec + 1.2;
            }
            else
            {
                int wc = curLine.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                vocalEnd = curStart + Math.Min((nextStart - curStart) * 0.65, Math.Max(2.0, wc * 0.50));
            }

            if (nextStart - vocalEnd >= 4.5)
            {
                gapStartSec = vocalEnd + 1.0;
                gapEndSec = nextStart;
                if (posSec >= gapStartSec && posSec < gapEndSec)
                    inLongGap = true;
            }
        }

        void DrawMusicSymbol(float fadeMul)
        {
            if (fadeMul <= 0.02f) return;
            float pulse = 0.58f + 0.42f * MathF.Sin((float)(posSec * 2.8));
            int a = Math.Clamp((int)(pulse * fadeMul * 210f), 0, 225);
            if (a < 6) return;
            var f = GetCachedFont(cfg.FontFamily, MathF.Max(20f, cfg.ActiveFontSize * 0.88f), FontStyle.Regular, fontFactory);
            using var br = new SolidBrush(Color.FromArgb(a, activeColor));
            var align = cfg.InstrumentalDotsPosition switch
            {
                "Top Left" or "Bottom Left" => StringAlignment.Near,
                "Top Right" or "Bottom Right" => StringAlignment.Far,
                _ => StringAlignment.Center
            };
            var lineAlign = cfg.InstrumentalDotsPosition switch
            {
                "Top" or "Top Left" or "Top Right" => StringAlignment.Near,
                "Bottom" or "Bottom Left" or "Bottom Right" => StringAlignment.Far,
                _ => StringAlignment.Center
            };
            using var fmt = new StringFormat { Alignment = align, LineAlignment = lineAlign, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip };
            var padRect = new RectangleF(skyRect.X + 24f, skyRect.Y + 24f, MathF.Max(40f, skyRect.Width - 48f), MathF.Max(40f, skyRect.Height - 48f));
            g.DrawString("♪   •   ♪", f, br, padRect, fmt);
        }

        if (explicitInstrumental)
        {
            if (cfg.ShowInstrumentalDots)
            {
                float fadeOut = 1f;
                if (activeIdx < 0 && lyrics.Lines.Count > 0)
                    fadeOut = Math.Clamp((float)((lyrics.Lines[0].TimeSec - posSec) / 0.45), 0f, 1f);
                else if (activeIdx >= 0 && activeIdx + 1 < lyrics.Lines.Count)
                    fadeOut = Math.Clamp((float)((lyrics.Lines[activeIdx + 1].TimeSec - posSec) / 0.45), 0f, 1f);
                DrawMusicSymbol(fadeOut);
            }
            return;
        }

        if (inLongGap)
        {
            // Smoothly fade in the music playing symbol and fade it back out right before the next line arrives
            float symIn = Math.Clamp((float)((posSec - gapStartSec) / 0.55), 0f, 1f);
            float symOut = Math.Clamp((float)((gapEndSec - posSec) / 0.45), 0f, 1f);
            DrawMusicSymbol(symIn * symOut);

            // Let the finished line dissolve smoothly over the first 0.85s of the gap, then stay clean
            double sinceGap = posSec - gapStartSec;
            if (sinceGap >= 0.85)
                return;
        }

        if (activeIdx < 0) return;

        bool useLyricFocus = cfg.FocusMode is "AI + Local" or "Local Lyrics";
        bool useAudioDrop  = cfg.FocusMode is "AI + Local" or "Audio Drop";

        // 1. Silky staggered cosine-eased wave dissolve of the previous line (skip if it already dissolved during an instrumental gap)
        if (activeIdx > 0 && cfg.SkyTransition != "Clear Per Line")
        {
            int prevLineIdx = activeIdx - 1;
            var (prevStart, activeStart) = GetEffectiveLineWindow(lyrics, prevLineIdx, durSec);
            var prevLine = lyrics.Lines[prevLineIdx];
            double prevVocalEnd = prevLine.Words is { Length: > 0 } pw
                ? pw[^1].TimeSec + 1.2
                : prevStart + Math.Min((activeStart - prevStart) * 0.65, Math.Max(2.0, prevLine.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length * 0.50));
            bool prevClearedByGap = string.IsNullOrWhiteSpace(prevLine.Text) || (activeStart - prevVocalEnd >= 4.5);

            double sinceNewLine = Math.Max(0.0, posSec - activeStart);
            double trailDur = cfg.SkyTransition == "Constellation Trail" ? 2.00 : 1.15;
            var prevWords = prevClearedByGap ? [] : GetOrBuildLineWords(g, lyrics, prevLineIdx, durSec, skyRect, cfg, fontFactory);
            double maxStagger = Math.Min(0.32, prevWords.Count * 0.048);

            if (!prevClearedByGap && prevWords.Count > 0 && sinceNewLine < trailDur + maxStagger)
            {
                float[] prevAlphas = new float[prevWords.Count];
                float[] prevDrifts = new float[prevWords.Count];
                float[] prevSmooths = new float[prevWords.Count];
                float baseStart = cfg.SkyTransition == "Constellation Trail" ? 0.68f : 0.78f;

                for (int i = 0; i < prevWords.Count; i++)
                {
                    double wordDelay = prevWords.Count > 1 ? (i / (float)(prevWords.Count - 1)) * maxStagger : 0;
                    double localT = Math.Clamp((sinceNewLine - wordDelay) / trailDur, 0.0, 1.0);
                    float smooth = 0.5f * (1f + MathF.Cos((float)(Math.PI * localT)));
                    prevSmooths[i] = smooth;
                    float startOp = _lastRenderedState.TryGetValue((prevLineIdx, i), out var snapOp)
                        ? snapOp.Opacity
                        : (baseStart * (prevWords[i].IsParenthetical ? 0.46f : 1f));
                    prevAlphas[i] = startOp * smooth;
                    prevDrifts[i] = (float)(Math.Max(0.0, sinceNewLine - wordDelay * 0.5) * 16.0);
                }

                if (cfg.SkyGuideLine && prevWords.Count >= 2)
                {
                    for (int i = 1; i < prevWords.Count; i++)
                    {
                        float linkA = MathF.Min(prevAlphas[i - 1], prevAlphas[i]) * 0.30f;
                        if (linkA > 0.03f)
                        {
                            DrawWordGuideArc(g, prevWords[i - 1], prevWords[i], posSec, 1f, linkA,
                                isNewest: false, extraYPrev: -prevDrifts[i - 1], extraYCurr: -prevDrifts[i], cfg, activeColor, gradColor, glowColor);
                        }
                    }
                }

                for (int i = 0; i < prevWords.Count; i++)
                {
                    if (prevAlphas[i] <= 0.015f) continue;

                    // Continue seamlessly from the word's exact last rendered (opacity, scale, focus)
                    // so all effects (aura, gradient, glow, starburst, ghost) fade out in lockstep with the font!
                    bool hasSnap = _lastRenderedState.TryGetValue((prevLineIdx, i), out var snap);
                    float prevFocus;
                    float keepScale;
                    bool prevNewest;

                    if (hasSnap)
                    {
                        prevFocus = snap.Focus;
                        keepScale = snap.Scale * (0.94f + 0.06f * prevSmooths[i]);
                        prevNewest = snap.IsNewest;
                    }
                    else
                    {
                        prevFocus = 0f;
                        if (!prevWords[i].IsParenthetical && cfg.FocusMode != "Off")
                        {
                            if (useLyricFocus && lyrics.FocusWords != null && lyrics.FocusWords.TryGetValue($"{prevLineIdx}:{i}", out float lf))
                                prevFocus = MathF.Max(prevFocus, lf * 0.85f);
                            if (useAudioDrop && _wordDropFocus.TryGetValue((prevLineIdx, i), out float af))
                                prevFocus = MathF.Max(prevFocus, af * 0.70f);
                        }
                        keepScale = (0.94f + 0.06f * prevSmooths[i]) + prevFocus * 0.09f * prevSmooths[i];
                        prevNewest = false;
                    }

                    DrawSkyWord(g, prevWords[i], posSec, wordAge: Math.Max(0.35, posSec - prevWords[i].AppearSec),
                        isNewest: prevNewest, opacity: prevAlphas[i],
                        extraScale: keepScale, extraY: -prevDrifts[i], dropFocus: prevFocus,
                        cfg, activeColor, gradColor, inactiveBase, glowColor, fontFactory);
                }
            }
        }

        var words = GetOrBuildLineWords(g, lyrics, activeIdx, durSec, skyRect, cfg, fontFactory);
        int newestIdx = -1;
        for (int i = 0; i < words.Count; i++)
        {
            if (posSec >= words[i].AppearSec)
                newestIdx = i;
        }

        // Latch live audio drop focus if Audio Drop is active
        if (useAudioDrop && newestIdx >= 0 && !words[newestIdx].IsParenthetical && dropBoost >= 0.58f)
        {
            var key = (activeIdx, newestIdx);
            if (!_wordDropFocus.TryGetValue(key, out float prevF) || dropBoost > prevF)
                _wordDropFocus[key] = dropBoost;
        }

        // 2. Smooth edge-to-edge guide arcs connecting words
        if (cfg.SkyGuideLine && newestIdx >= 1)
        {
            for (int i = 1; i <= newestIdx; i++)
            {
                var prev = words[i - 1];
                var curr = words[i];
                double age = posSec - curr.AppearSec;
                if (age < 0) continue;

                float tIn = Math.Clamp((float)(age / 0.26), 0f, 1f);
                float ease = 1f - MathF.Pow(1f - tIn, 3f);
                bool isNewestLink = i == newestIdx;
                float parenMul = (prev.IsParenthetical || curr.IsParenthetical) ? 0.42f : 1.0f;
                float linkAlpha = (isNewestLink ? 0.78f : Math.Clamp(0.26f - (newestIdx - i) * 0.035f, 0.08f, 0.26f)) * parenMul;
                if (inLongGap)
                    linkAlpha *= 0.5f * (1f + MathF.Cos((float)(Math.PI * Math.Clamp((posSec - gapStartSec) / 0.85, 0.0, 1.0))));

                DrawWordGuideArc(g, prev, curr, posSec, ease, linkAlpha, isNewestLink && !curr.IsParenthetical,
                    extraYPrev: 0f, extraYCurr: (1f - ease) * 6f, cfg, activeColor, gradColor, glowColor);
            }
        }

        // 3. Render active words (focused words keep their full effects until the line disappears)
        float gapWordFade = inLongGap
            ? 0.5f * (1f + MathF.Cos((float)(Math.PI * Math.Clamp((posSec - gapStartSec) / 0.85, 0.0, 1.0))))
            : 1f;
        float GetWordFocusScore(int wordIdx, bool isNew)
        {
            if (words[wordIdx].IsParenthetical || cfg.FocusMode == "Off") return 0f;
            float lyricScore = 0f;
            if (useLyricFocus && lyrics.FocusWords != null && lyrics.FocusWords.TryGetValue($"{activeIdx}:{wordIdx}", out float lf))
                lyricScore = lf;

            float audioScore = 0f;
            if (useAudioDrop)
            {
                if (_wordDropFocus.TryGetValue((activeIdx, wordIdx), out float af))
                    audioScore = MathF.Max(audioScore, af);
                if (isNew && dropBoost >= 0.50f)
                    audioScore = MathF.Max(audioScore, dropBoost);
            }
            return Math.Clamp(MathF.Max(lyricScore, audioScore), 0f, 1f);
        }

        float activeDropSpotlight = newestIdx >= 0 ? GetWordFocusScore(newestIdx, isNew: true) : 0f;

        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            double age = posSec - w.AppearSec;
            if (age < 0) continue;

            float tIn = Math.Clamp((float)(age / 0.26), 0f, 1f);
            float ease = 1f - MathF.Pow(1f - tIn, 3f);
            bool isNewest = i == newestIdx;

            float wordDrop = GetWordFocusScore(i, isNewest);
            bool isFocused = wordDrop > 0.35f && !w.IsParenthetical;

            float baseOpacity;
            if (w.IsParenthetical)
            {
                // Faint, whispered look for words in parentheses
                baseOpacity = isNewest ? 0.50f : 0.34f;
            }
            else if (isNewest || isFocused)
            {
                baseOpacity = 1.0f;
            }
            else
            {
                float settle = cfg.DimPastLines ? (0.64f + 0.22f * Math.Clamp(1f - (newestIdx - i) * 0.12f, 0f, 1f)) : 0.88f;
                // Slightly dim older non-focused words when a focused word takes center stage
                if (activeDropSpotlight > 0.5f)
                    settle *= (1f - activeDropSpotlight * 0.22f);
                baseOpacity = Math.Clamp(settle, 0.38f, 0.92f);
            }

            float finalOpacity = baseOpacity * ease * gapWordFade;
            float dropScaleBonus = wordDrop * 0.22f;
            float popScale;
            if (wordDrop > 0.45f && cfg.FocusEffect is "Kinetic Pop" or "Ghost Pop")
            {
                // Elastic overshoot spring settle on focused words
                float spring = tIn < 1f ? (1f + MathF.Sin(tIn * MathF.PI) * (cfg.FocusEffect == "Ghost Pop" ? 0.16f : 0.22f) * wordDrop) : 1f;
                popScale = (0.78f + 0.22f * ease) * spring + dropScaleBonus * 0.7f;
            }
            else
            {
                popScale = (0.88f + 0.12f * ease) + dropScaleBonus * ease;
            }
            float riseY = (1f - ease) * 6f;

            _lastRenderedState[(activeIdx, i)] = (finalOpacity, popScale, wordDrop, isNewest);
            DrawSkyWord(g, w, posSec, age, isNewest, finalOpacity, popScale, riseY, wordDrop,
                cfg, activeColor, gradColor, inactiveBase, glowColor, fontFactory);
        }
    }

    private static void GetWordOffset(TimedSkyWord w, double posSec, WonderLyricsConfig cfg, out float dx, out float dy, out float dRot)
    {
        if (!cfg.SkyFloatMotion) { dx = 0f; dy = 0f; dRot = 0f; return; }
        float ph = w.FloatPhase + (float)(posSec * 1.1);
        dy = MathF.Sin(ph) * 3.0f;
        dx = MathF.Cos(ph * 0.7f) * 1.5f;
        dRot = MathF.Sin(ph * 0.55f) * 0.7f;
    }

    private static PointF EdgePoint(TimedSkyWord w, float cx, float cy, float targetX, float targetY)
    {
        float dx = targetX - cx;
        float dy = targetY - cy;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist < 1f) return new PointF(cx, cy);
        float ux = dx / dist;
        float uy = dy / dist;

        float rx = w.BaseW * 0.50f + 12f;
        float ry = w.BaseH * 0.50f + 8f;
        float denom = MathF.Sqrt((ux * ux) / (rx * rx) + (uy * uy) / (ry * ry));
        float edgeDist = denom > 0.0001f ? MathF.Min(dist * 0.42f, 1f / denom) : 14f;
        return new PointF(cx + ux * edgeDist, cy + uy * edgeDist);
    }

    private static void DrawWordGuideArc(
        Graphics g,
        TimedSkyWord prev,
        TimedSkyWord curr,
        double posSec,
        float progress,
        float alpha,
        bool isNewest,
        float extraYPrev,
        float extraYCurr,
        WonderLyricsConfig cfg,
        Color activeColor,
        Color gradColor,
        Color glowColor)
    {
        if (progress <= 0.02f || alpha <= 0.03f) return;

        GetWordOffset(prev, posSec, cfg, out float pxOff, out float pyOff, out _);
        GetWordOffset(curr, posSec, cfg, out float cxOff, out float cyOff, out _);

        float x0c = prev.CenterX + pxOff, y0c = prev.CenterY + pyOff + extraYPrev;
        float x2c = curr.CenterX + cxOff, y2c = curr.CenterY + cyOff + extraYCurr;

        var p0 = EdgePoint(prev, x0c, y0c, x2c, y2c);
        var p2 = EdgePoint(curr, x2c, y2c, x0c, y0c);

        float dx = p2.X - p0.X;
        float dy = p2.Y - p0.Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist < 14f) return;

        float midX = (p0.X + p2.X) * 0.5f;
        float midY = (p0.Y + p2.Y) * 0.5f;
        float bow = MathF.Min(24f, dist * 0.14f) * (curr.WordIndex % 2 == 0 ? 1f : -1f);
        float nx = -dy / dist;
        float ny = dx / dist;
        var ctrl = new PointF(midX + nx * bow, midY + ny * bow);

        const int segs = 16;
        var pts = new PointF[segs + 1];
        for (int i = 0; i <= segs; i++)
        {
            float t = progress * (i / (float)segs);
            float u = 1f - t;
            pts[i] = new PointF(
                u * u * p0.X + 2f * u * t * ctrl.X + t * t * p2.X,
                u * u * p0.Y + 2f * u * t * ctrl.Y + t * t * p2.Y);
        }

        var tip = pts[^1];
        int glowA = Math.Clamp((int)(alpha * 50f), 6, 70);
        int coreA = Math.Clamp((int)(alpha * 195f), 14, 215);

        using (var gPen = new Pen(Color.FromArgb(glowA, glowColor), isNewest ? 3.8f : 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(gPen, pts);

        if (MathF.Abs(tip.X - p0.X) + MathF.Abs(tip.Y - p0.Y) > 2f)
        {
            using var gradBr = new LinearGradientBrush(p0, tip,
                Color.FromArgb(Math.Clamp(coreA / 5, 6, 48), activeColor),
                Color.FromArgb(coreA, isNewest ? gradColor : activeColor));
            using var cPen = new Pen(gradBr, isNewest ? 1.5f : 1.05f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(cPen, pts);
        }

        if (isNewest)
        {
            using var haloBr = new SolidBrush(Color.FromArgb(Math.Clamp(glowA + 25, 14, 95), glowColor));
            g.FillEllipse(haloBr, tip.X - 4.6f, tip.Y - 4.6f, 9.2f, 9.2f);
            using var tipBr = new SolidBrush(Color.FromArgb(coreA, activeColor));
            g.FillEllipse(tipBr, tip.X - 2.2f, tip.Y - 2.2f, 4.4f, 4.4f);
        }
    }

    private void DrawSkyWord(
        Graphics g,
        TimedSkyWord w,
        double posSec,
        double wordAge,
        bool isNewest,
        float opacity,
        float extraScale,
        float extraY,
        float dropFocus,
        WonderLyricsConfig cfg,
        Color activeColor,
        Color gradColor,
        Color inactiveBase,
        Color glowColor,
        Func<string, float, FontStyle, Font> fontFactory)
    {
        if (opacity <= 0.015f) return;

        GetWordOffset(w, posSec, cfg, out float floatX, out float floatY, out float floatRot);

        FontStyle fStyle = w.IsParenthetical
            ? FontStyle.Italic
            : ((cfg.ActiveWeight == "Bold" ? FontStyle.Bold : FontStyle.Regular) | (cfg.Italic ? FontStyle.Italic : 0));
        string fam = cfg.ActiveWeight == "SemiBold" && cfg.FontFamily.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase) && !w.IsParenthetical
            ? "Segoe UI Semibold" : cfg.FontFamily;

        var font = GetCachedFont(fam, cfg.ActiveFontSize * w.ScaleFactor, fStyle, fontFactory);

        var st = g.Save();
        g.TranslateTransform(w.CenterX + floatX, w.CenterY + floatY + extraY);
        g.RotateTransform(w.AngleDeg + floatRot);
        if (MathF.Abs(extraScale - 1f) > 0.001f)
            g.ScaleTransform(extraScale, extraScale);

        float rw = w.BaseW + 24f;
        float rh = w.BaseH + 12f;
        var drawRect = new RectangleF(-rw * 0.5f, -rh * 0.5f, rw, rh);

        int alpha255 = Math.Clamp((int)MathF.Round(opacity * 255f), 0, 255);

        // Focused Word Special Effects!
        if (dropFocus > 0.35f && !w.IsParenthetical)
        {
            string fx = string.IsNullOrWhiteSpace(cfg.FocusEffect) ? "Halo Bloom" : cfg.FocusEffect;

            // Soft radial spotlight aura (fades all the way down to 0 with opacity)
            float pulseMod = fx == "Neon Pulse" ? (0.85f + 0.15f * MathF.Sin((float)(posSec * 6.5))) : 1f;
            int auraAlpha = Math.Clamp((int)(dropFocus * opacity * (fx == "Neon Pulse" ? 105f : 78f) * pulseMod), 0, 115);
            if (auraAlpha > 1)
            {
                float auraScale = 1f + dropFocus * (fx == "Neon Pulse" ? 0.50f : 0.36f);
                float aw = w.BaseW * auraScale + 36f;
                float ah = w.BaseH * auraScale + 24f;
                var auraRect = new RectangleF(-aw * 0.5f, -ah * 0.5f, aw, ah);
                using var ap = new GraphicsPath();
                ap.AddEllipse(auraRect);
                using var pgb = new PathGradientBrush(ap)
                {
                    CenterColor = Color.FromArgb(auraAlpha, glowColor),
                    SurroundColors = [Color.FromArgb(0, glowColor)]
                };
                g.FillPath(pgb, ap);
            }

            if (fx == "Ghost Pop" && wordAge is >= 0 and < 0.78)
            {
                // Clean expanding translucent ghost echo when a focused word lands
                float t = (float)(wordAge / 0.78);
                float eased = 1f - MathF.Pow(1f - t, 1.8f);
                float sc = 1f + eased * 0.26f;
                int ga = Math.Clamp((int)(145f * MathF.Pow(1f - t, 1.45f) * opacity * dropFocus), 0, 185);
                if (ga > 2)
                {
                    var stG = g.Save();
                    g.ScaleTransform(sc, sc);
                    using var gBr = new SolidBrush(Color.FromArgb(ga, gradColor));
                    g.DrawString(w.Text, font, gBr, drawRect, SharedCenterFmt);
                    g.Restore(stG);
                }
            }
            else if (fx == "Echo Ripple" && wordAge is >= 0 and < 0.85)
            {
                float rt = (float)(wordAge / 0.85);
                float rScale = 1.0f + rt * 0.38f;
                int rA = Math.Clamp((int)((1f - rt) * (1f - rt) * opacity * 145f * dropFocus), 0, 160);
                if (rA > 6)
                {
                    var stEcho = g.Save();
                    g.ScaleTransform(rScale, rScale);
                    using var eBr = new SolidBrush(Color.FromArgb(rA, gradColor));
                    g.DrawString(w.Text, font, eBr, drawRect, SharedCenterFmt);
                    g.Restore(stEcho);
                }
            }
            else if (fx == "Starburst")
            {
                float halfW = w.BaseW * 0.5f + 10f;
                float halfH = w.BaseH * 0.5f + 6f;
                ReadOnlySpan<(float ox, float oy, float sz, float phase)> stars =
                [
                    (-halfW,       -halfH * 0.8f, 6.5f, 0.0f),
                    ( halfW,       -halfH * 0.6f, 5.5f, 1.4f),
                    ( halfW * 0.7f, halfH * 0.9f, 7.0f, 2.7f),
                    (-halfW * 0.6f, halfH * 0.8f, 4.8f, 4.1f)
                ];
                foreach (var (ox, oy, ssz, ph) in stars)
                {
                    float tw = 0.55f + 0.45f * MathF.Sin((float)(posSec * 5.0) + ph + w.FloatPhase);
                    int sA = Math.Clamp((int)(tw * opacity * dropFocus * 220f), 0, 230);
                    DrawFourPointStar(g, ox, oy, ssz * tw, Color.FromArgb(sA, activeColor));
                }
            }
            else if (fx == "Kinetic Pop")
            {
                float lineW = w.BaseW * Math.Clamp((float)(wordAge / 0.25), 0.15f, 1f);
                float lineY = w.BaseH * 0.48f + 3f;
                int uA = Math.Clamp((int)(opacity * dropFocus * 195f), 0, 210);
                using var uPen = new Pen(Color.FromArgb(uA, gradColor), 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(uPen, -lineW * 0.5f, lineY, lineW * 0.5f, lineY);
            }
        }

        if (cfg.TextShadow)
        {
            int shA = Math.Clamp((int)(alpha255 * (w.IsParenthetical ? 0.32f : 0.52f)), 0, 165);
            using var shBr = new SolidBrush(Color.FromArgb(shA, 0, 0, 0));
            g.DrawString(w.Text, font, shBr, new RectangleF(drawRect.X + 1.4f, drawRect.Y + 1.8f, drawRect.Width, drawRect.Height), SharedCenterFmt);
        }

        if (cfg.TextGlow)
        {
            float baseGlowMul = w.IsParenthetical ? 0.35f : ((isNewest || dropFocus > 0.35f) ? 1.20f : 0.60f) + dropFocus * 0.85f;
            float gs = Math.Clamp(cfg.GlowStrength, 0.2f, 2.0f) * baseGlowMul;
            int gA = Math.Clamp((int)(32 * gs * opacity), 0, 98);
            if (gA > 1)
            {
                using var gBr = new SolidBrush(Color.FromArgb(gA, glowColor));
                float off = 1.5f * MathF.Min(2.4f, gs);
                g.DrawString(w.Text, font, gBr, new RectangleF(drawRect.X - off, drawRect.Y - off * 0.5f, drawRect.Width, drawRect.Height), SharedCenterFmt);
                g.DrawString(w.Text, font, gBr, new RectangleF(drawRect.X + off, drawRect.Y + off * 0.5f, drawRect.Width, drawRect.Height), SharedCenterFmt);
            }
        }

        if (w.IsParenthetical)
        {
            using var pBr = new SolidBrush(Color.FromArgb(alpha255, inactiveBase));
            g.DrawString(w.Text, font, pBr, drawRect, SharedCenterFmt);
        }
        else if ((cfg.HighlightStyle == "Gradient Fill" || (isNewest && cfg.HighlightStyle == "Karaoke Fill") || dropFocus > 0.35f)
                 && drawRect.Width >= 1f && drawRect.Height >= 1f)
        {
            using var gradBr = new LinearGradientBrush(drawRect,
                Color.FromArgb(alpha255, activeColor),
                Color.FromArgb(alpha255, gradColor), 0f);
            g.DrawString(w.Text, font, gradBr, drawRect, SharedCenterFmt);
        }
        else
        {
            Color col = isNewest ? activeColor : (cfg.DimPastLines ? Blend(activeColor, inactiveBase, 0.32f) : activeColor);
            using var br = new SolidBrush(Color.FromArgb(alpha255, col));
            g.DrawString(w.Text, font, br, drawRect, SharedCenterFmt);
        }

        g.Restore(st);
    }

    private static void DrawFourPointStar(Graphics g, float cx, float cy, float r, Color c)
    {
        if (r < 1.2f || c.A < 8) return;
        float inner = r * 0.24f;
        PointF[] pts =
        [
            new(cx, cy - r), new(cx + inner, cy - inner),
            new(cx + r, cy), new(cx + inner, cy + inner),
            new(cx, cy + r), new(cx - inner, cy + inner),
            new(cx - r, cy), new(cx - inner, cy - inner)
        ];
        using var br = new SolidBrush(c);
        g.FillPolygon(br, pts);
    }

    private static Color Blend(Color a, Color b, float t) => Color.FromArgb(255,
        Math.Clamp((int)MathF.Round(a.R * (1f - t) + b.R * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.G * (1f - t) + b.G * t), 0, 255),
        Math.Clamp((int)MathF.Round(a.B * (1f - t) + b.B * t), 0, 255));
}
