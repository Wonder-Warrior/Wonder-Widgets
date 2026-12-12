using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WonderLyricsAddon;

public sealed record LyricWord(double TimeSec, string Text);

public sealed record LyricLine(double TimeSec, string Text, LyricWord[]? Words = null);

public sealed class TrackLyrics
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public bool IsSynced { get; set; }
    public bool IsInstrumental { get; set; }
    public string StatusNote { get; set; } = "";
    public string FocusSource { get; set; } = ""; // "" | "Local" | "AI"
    public string FocusSummary { get; set; } = ""; // Human-readable summary of chosen words / AI status
    public Dictionary<string, float> FocusWords { get; set; } = new(StringComparer.Ordinal);
    public List<LyricLine> Lines { get; set; } = [];
}

/// <summary>
/// Zero-dependency synced lyrics engine backed by LRCLIB (exact /api/get + fuzzy /api/search fallback),
/// enhanced LRC word-timestamp parsing, and fast local disk caching in Config\LyricsCache\.
/// </summary>
internal sealed class LyricsProvider
{
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly Regex LrcTimestampRx = new(@"\[(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?\]", RegexOptions.Compiled);
    private static readonly Regex WordTimestampRx = new(@"<(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?>", RegexOptions.Compiled);
    private static readonly Regex NoiseSuffixRx = new(@"\s*[\(\[](?:feat\.?|ft\.?|remaster(?:ed)?|deluxe|bonus|explicit|clean|radio\s+edit|live|version|original|official|video|audio|lyric|tiktok|tik\s*tok|sped\s*up|speed\s*up|slowed|reverb|nightcore|remix|edit|extended|mix|vip)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DashRemasterRx = new(@"\s+[-–—]\s+(?:\d{4}\s+)?(?:remaster(?:ed)?|live|single|radio|acoustic|mono|stereo|tiktok|tik\s*tok|sped\s*up|speed\s*up|slowed|reverb|nightcore|remix|edit|extended|version|mix|vip).*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TempoVariantRx = new(@"\b(?:sped\s*up|speed\s*up|slowed|nightcore|tiktok|tik\s*tok)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly string _cacheDir;

    public LyricsProvider(string configDir)
    {
        _cacheDir = Path.Combine(configDir, "LyricsCache");
        try { Directory.CreateDirectory(_cacheDir); } catch { }
    }

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(7) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("WonderWidgets-Lyrics/1.0 (https://github.com/wonder-widgets)");
        return c;
    }

    public void ClearCache()
    {
        try
        {
            if (Directory.Exists(_cacheDir))
            {
                foreach (var f in Directory.GetFiles(_cacheDir, "*.json"))
                    try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    public string GetCacheFilePath(string title, string artist)
    {
        string normTitle = title.Trim().ToLowerInvariant();
        string normArtist = CleanArtist(artist).ToLowerInvariant();
        return Path.Combine(_cacheDir, HashKey($"{normArtist}|{normTitle}") + ".json");
    }

    public async Task SaveToCacheAsync(string title, string artist, TrackLyrics lyrics, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        try
        {
            string cacheFile = GetCacheFilePath(title, artist);
            await File.WriteAllTextAsync(cacheFile, JsonSerializer.Serialize(lyrics), ct).ConfigureAwait(false);
        }
        catch { }
    }

    public async Task<TrackLyrics> FetchLyricsAsync(string title, string artist, string album, double durationSec, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title))
            return new TrackLyrics { StatusNote = "No track playing" };

        string cleanTitle = CleanTrackTitle(title);
        string cleanArtist = CleanArtist(artist);
        string cacheFile = GetCacheFilePath(title, artist);

        // 1. Fast disk cache lookup (<1 ms offline!)
        if (File.Exists(cacheFile))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<TrackLyrics>(await File.ReadAllTextAsync(cacheFile, ct).ConfigureAwait(false));
                if (cached != null && (cached.Lines.Count > 0 || cached.IsInstrumental))
                    return cached;
            }
            catch { }
        }

        // 2. Exact LRCLIB /api/get lookup (keep plain fallback, but keep searching for a synced version!)
        TrackLyrics? fallbackPlain = null;
        var (exactRes, exactDur) = await TryFetchExactAsync(title, artist, album, durationSec, ct).ConfigureAwait(false);
        if (exactRes != null)
        {
            if (exactRes.IsSynced || exactRes.IsInstrumental)
                return await CacheAndReturnAsync(cacheFile, exactRes, ct).ConfigureAwait(false);
            fallbackPlain = exactRes;
        }

        // 3. Cleaned title exact lookup (strips "- TikTok", "(Sped Up)", "(Slowed + Reverb)", remaster tags, etc.)
        bool titleOrArtistCleaned = !cleanTitle.Equals(title, StringComparison.OrdinalIgnoreCase)
                                 || !cleanArtist.Equals(artist, StringComparison.OrdinalIgnoreCase);
        if (titleOrArtistCleaned)
        {
            var (cleanExact, cleanDur) = await TryFetchExactAsync(cleanTitle, cleanArtist, "", durationSec, ct).ConfigureAwait(false);
            if (cleanExact != null)
            {
                if (cleanExact.IsSynced)
                    return await CacheAndReturnAsync(cacheFile, MaybeScaleTempoVariant(cleanExact, title, cleanDur, durationSec), ct).ConfigureAwait(false);
                if (cleanExact.IsInstrumental)
                    return await CacheAndReturnAsync(cacheFile, cleanExact, ct).ConfigureAwait(false);
                fallbackPlain ??= cleanExact;
            }
        }

        // 4. Fuzzy /api/search lookup preferring synced matches closest in duration
        var (searchRes, searchDur) = await TryFetchSearchAsync(title, cleanArtist, durationSec, ct).ConfigureAwait(false);
        if (searchRes != null && searchRes.IsSynced)
            return await CacheAndReturnAsync(cacheFile, MaybeScaleTempoVariant(searchRes, title, searchDur, durationSec), ct).ConfigureAwait(false);
        if (searchRes != null) fallbackPlain ??= searchRes;

        // 5. Fuzzy search with cleaned title (upgrades TikTok / Sped Up / Remix entries that only have plain lyrics)
        if (titleOrArtistCleaned)
        {
            var (cleanSearch, cleanSearchDur) = await TryFetchSearchAsync(cleanTitle, cleanArtist, durationSec, ct).ConfigureAwait(false);
            if (cleanSearch != null && cleanSearch.IsSynced)
                return await CacheAndReturnAsync(cacheFile, MaybeScaleTempoVariant(cleanSearch, title, cleanSearchDur, durationSec), ct).ConfigureAwait(false);
            if (cleanSearch != null) fallbackPlain ??= cleanSearch;
        }

        if (fallbackPlain != null && (fallbackPlain.Lines.Count > 0 || fallbackPlain.IsInstrumental))
            return await CacheAndReturnAsync(cacheFile, fallbackPlain, ct).ConfigureAwait(false);

        return new TrackLyrics
        {
            Title = title,
            Artist = artist,
            StatusNote = "No lyrics found"
        };
    }

    private static async Task<TrackLyrics> CacheAndReturnAsync(string cacheFile, TrackLyrics result, CancellationToken ct)
    {
        try
        {
            await File.WriteAllTextAsync(cacheFile, JsonSerializer.Serialize(result), ct).ConfigureAwait(false);
        }
        catch { }
        return result;
    }

    private static TrackLyrics MaybeScaleTempoVariant(TrackLyrics lyrics, string originalTitle, double matchedDurSec, double actualDurSec)
    {
        if (!lyrics.IsSynced || lyrics.Lines.Count == 0 || matchedDurSec <= 15 || actualDurSec <= 15)
            return lyrics;

        double ratio = actualDurSec / matchedDurSec;
        bool isTempoVariant = TempoVariantRx.IsMatch(originalTitle);
        if (!isTempoVariant || Math.Abs(1.0 - ratio) < 0.05 || ratio < 0.55 || ratio > 1.55)
            return lyrics;

        var scaledLines = new List<LyricLine>(lyrics.Lines.Count);
        foreach (var line in lyrics.Lines)
        {
            LyricWord[]? scaledWords = null;
            if (line.Words is { Length: > 0 } words)
            {
                scaledWords = new LyricWord[words.Length];
                for (int i = 0; i < words.Length; i++)
                    scaledWords[i] = new LyricWord(words[i].TimeSec * ratio, words[i].Text);
            }
            scaledLines.Add(new LyricLine(line.TimeSec * ratio, line.Text, scaledWords));
        }

        lyrics.Lines = scaledLines;
        lyrics.StatusNote = $"Synced ({scaledLines.Count} lines, {1.0 / ratio:0.00}x tempo)";
        return lyrics;
    }

    private static async Task<(TrackLyrics? Lyrics, double DurationSec)> TryFetchExactAsync(string title, string artist, string album, double durationSec, CancellationToken ct)
    {
        try
        {
            var sb = new StringBuilder("https://lrclib.net/api/get?track_name=");
            sb.Append(Uri.EscapeDataString(title));
            if (!string.IsNullOrWhiteSpace(artist))
                sb.Append("&artist_name=").Append(Uri.EscapeDataString(artist));
            if (!string.IsNullOrWhiteSpace(album))
                sb.Append("&album_name=").Append(Uri.EscapeDataString(album));
            if (durationSec is > 10 and < 3600)
                sb.Append("&duration=").Append((int)Math.Round(durationSec));

            using var resp = await Http.GetAsync(sb.ToString(), ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (null, 0);
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            double itemDur = doc.RootElement.TryGetProperty("duration", out var dp) && dp.ValueKind == JsonValueKind.Number ? dp.GetDouble() : 0;
            return (ParseLrclibItem(doc.RootElement, title, artist), itemDur);
        }
        catch { return (null, 0); }
    }

    private static async Task<(TrackLyrics? Lyrics, double DurationSec)> TryFetchSearchAsync(string title, string artist, double durationSec, CancellationToken ct)
    {
        try
        {
            string q = string.IsNullOrWhiteSpace(artist) ? title : $"{artist} {title}";
            string url = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(q)}";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (null, 0);
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return (null, 0);

            TrackLyrics? bestSynced = null;
            double bestSyncedDur = 0;
            double bestSyncedScore = double.MaxValue;
            TrackLyrics? bestPlain = null;
            double bestPlainDur = 0;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var parsed = ParseLrclibItem(item, title, artist);
                if (parsed == null) continue;

                double itemDur = item.TryGetProperty("duration", out var dp) && dp.ValueKind == JsonValueKind.Number ? dp.GetDouble() : 0;
                double durDiff = (durationSec > 10 && itemDur > 10) ? Math.Abs(itemDur - durationSec) : 0;

                if (parsed.IsSynced && parsed.Lines.Count > 0)
                {
                    if (durDiff < bestSyncedScore)
                    {
                        bestSyncedScore = durDiff;
                        bestSynced = parsed;
                        bestSyncedDur = itemDur;
                    }
                }
                else if (bestPlain == null && (parsed.Lines.Count > 0 || parsed.IsInstrumental))
                {
                    bestPlain = parsed;
                    bestPlainDur = itemDur;
                }
            }

            return bestSynced != null ? (bestSynced, bestSyncedDur) : (bestPlain, bestPlainDur);
        }
        catch { return (null, 0); }
    }

    private static TrackLyrics? ParseLrclibItem(JsonElement el, string fallbackTitle, string fallbackArtist)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;

        bool instrumental = el.TryGetProperty("instrumental", out var ip) && ip.ValueKind == JsonValueKind.True;
        string synced = el.TryGetProperty("syncedLyrics", out var sp) && sp.ValueKind == JsonValueKind.String ? (sp.GetString() ?? "") : "";
        string plain = el.TryGetProperty("plainLyrics", out var pp) && pp.ValueKind == JsonValueKind.String ? (pp.GetString() ?? "") : "";

        if (!string.IsNullOrWhiteSpace(synced))
        {
            var lines = ParseLrc(synced);
            if (lines.Count > 0)
            {
                return new TrackLyrics
                {
                    Title = fallbackTitle,
                    Artist = fallbackArtist,
                    IsSynced = true,
                    StatusNote = $"Synced ({lines.Count} lines)",
                    Lines = lines
                };
            }
        }

        if (instrumental)
        {
            return new TrackLyrics
            {
                Title = fallbackTitle,
                Artist = fallbackArtist,
                IsInstrumental = true,
                StatusNote = "Instrumental",
                Lines = [new LyricLine(0, "♪  Instrumental  ♪")]
            };
        }

        if (!string.IsNullOrWhiteSpace(plain))
        {
            var lines = plain.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .Select((l, idx) => new LyricLine(idx * 3.0, l))
                .ToList();
            if (lines.Count > 0)
            {
                return new TrackLyrics
                {
                    Title = fallbackTitle,
                    Artist = fallbackArtist,
                    IsSynced = false,
                    StatusNote = $"Unsynced ({lines.Count} lines)",
                    Lines = lines
                };
            }
        }

        return null;
    }

    public static List<LyricLine> ParseLrc(string lrc)
    {
        var result = new List<LyricLine>();
        foreach (var rawLine in lrc.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var matches = LrcTimestampRx.Matches(rawLine);
            if (matches.Count == 0) continue;

            string content = LrcTimestampRx.Replace(rawLine, "").Trim();

            // Check for enhanced LRC word timestamps: <00:12.34>Word
            LyricWord[]? words = null;
            if (WordTimestampRx.IsMatch(content))
            {
                var wordList = new List<LyricWord>();
                var wm = WordTimestampRx.Matches(content);
                for (int i = 0; i < wm.Count; i++)
                {
                    double wt = ParseTimestamp(wm[i]);
                    int start = wm[i].Index + wm[i].Length;
                    int end = (i + 1 < wm.Count) ? wm[i + 1].Index : content.Length;
                    string seg = content[start..end];
                    if (!string.IsNullOrEmpty(seg))
                        wordList.Add(new LyricWord(wt, seg));
                }
                if (wordList.Count > 0)
                {
                    words = [.. wordList];
                    content = string.Concat(wordList.Select(w => w.Text)).Trim();
                }
            }

            foreach (Match m in matches)
            {
                double ts = ParseTimestamp(m);
                // Keep empty timestamped lines only as instrumental break markers if non-duplicate
                result.Add(new LyricLine(ts, content, words));
            }
        }

        result.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));

        // Collapse consecutive blank lines while preserving intentional instrumental breaks
        var cleaned = new List<LyricLine>(result.Count);
        foreach (var ln in result)
        {
            if (string.IsNullOrWhiteSpace(ln.Text))
            {
                if (cleaned.Count > 0 && !string.IsNullOrWhiteSpace(cleaned[^1].Text))
                    cleaned.Add(new LyricLine(ln.TimeSec, ""));
            }
            else
            {
                cleaned.Add(ln);
            }
        }
        return cleaned;
    }

    private static double ParseTimestamp(Match m)
    {
        int min = int.Parse(m.Groups[1].Value);
        int sec = int.Parse(m.Groups[2].Value);
        double frac = 0;
        if (m.Groups[3].Success)
        {
            string f = m.Groups[3].Value;
            frac = f.Length switch
            {
                1 => int.Parse(f) / 10.0,
                2 => int.Parse(f) / 100.0,
                _ => int.Parse(f[..3]) / 1000.0
            };
        }
        return min * 60.0 + sec + frac;
    }

    public static TrackLyrics CreateDemoLyrics() => new()
    {
        Title = "Midnight Drive",
        Artist = "Demo Track",
        IsSynced = true,
        StatusNote = "Preview",
        Lines =
        [
            new LyricLine(0.0,  "City lights blur across the midnight glass"),
            new LyricLine(3.2,  "Every echo lingers as the skyline drifts past"),
            new LyricLine(6.4,  "Turn the volume up and let the melody glow"),
            new LyricLine(9.6,  "Watch the quiet rhythm move in stereo"),
            new LyricLine(12.8, "Drifting through the silence of the evening sky"),
            new LyricLine(16.0, "Holding on to starlight as the hours go by"),
            new LyricLine(19.2, ""),
            new LyricLine(21.5, "Softly in the distance all the shadows fade"),
            new LyricLine(24.8, "Still awake and listening to the song we played")
        ]
    };

    private static string CleanTrackTitle(string s)
    {
        string c = NoiseSuffixRx.Replace(s, "");
        c = DashRemasterRx.Replace(c, "");
        return c.Trim();
    }

    private static string CleanArtist(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        // Spotify sometimes joins artists as "Artist A, Artist B" or "Artist A • Album"
        int sep = s.IndexOfAny([',', ';', '•', '—']);
        return (sep > 0 ? s[..sep] : s).Trim();
    }

    private static string HashKey(string s)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(hash)[..20];
    }
}
