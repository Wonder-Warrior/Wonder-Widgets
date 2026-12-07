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
    private static readonly Regex NoiseSuffixRx = new(@"\s*[\(\[](?:feat\.?|ft\.?|remaster(?:ed)?|deluxe|bonus|explicit|clean|radio\s+edit|live|version|original|official|video|audio|lyric)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DashRemasterRx = new(@"\s+-\s+(?:\d{4}\s+)?(?:remaster(?:ed)?|live|single|radio|acoustic|mono|stereo).*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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
        string cleanTitle = CleanTrackTitle(title);
        string cleanArtist = CleanArtist(artist);
        return Path.Combine(_cacheDir, HashKey($"{cleanArtist.ToLowerInvariant()}|{cleanTitle.ToLowerInvariant()}") + ".json");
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

        // 2. Exact LRCLIB /api/get lookup
        TrackLyrics? result = await TryFetchExactAsync(title, artist, album, durationSec, ct).ConfigureAwait(false);

        // 3. Cleaned title exact lookup if needed
        if (result == null && (!cleanTitle.Equals(title, StringComparison.OrdinalIgnoreCase) || !cleanArtist.Equals(artist, StringComparison.OrdinalIgnoreCase)))
            result = await TryFetchExactAsync(cleanTitle, cleanArtist, "", durationSec, ct).ConfigureAwait(false);

        // 4. Fuzzy /api/search lookup (picks best synced match closest to duration!)
        result ??= await TryFetchSearchAsync(cleanTitle, cleanArtist, durationSec, ct).ConfigureAwait(false);

        if (result != null && (result.Lines.Count > 0 || result.IsInstrumental))
        {
            try
            {
                await File.WriteAllTextAsync(cacheFile, JsonSerializer.Serialize(result), ct).ConfigureAwait(false);
            }
            catch { }
            return result;
        }

        return new TrackLyrics
        {
            Title = title,
            Artist = artist,
            StatusNote = "No lyrics found"
        };
    }

    private static async Task<TrackLyrics?> TryFetchExactAsync(string title, string artist, string album, double durationSec, CancellationToken ct)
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
            if (!resp.IsSuccessStatusCode) return null;
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return ParseLrclibItem(doc.RootElement, title, artist);
        }
        catch { return null; }
    }

    private static async Task<TrackLyrics?> TryFetchSearchAsync(string title, string artist, double durationSec, CancellationToken ct)
    {
        try
        {
            string q = string.IsNullOrWhiteSpace(artist) ? title : $"{artist} {title}";
            string url = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(q)}";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

            TrackLyrics? bestSynced = null;
            double bestSyncedScore = double.MaxValue;
            TrackLyrics? bestPlain = null;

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
                    }
                }
                else if (bestPlain == null && (parsed.Lines.Count > 0 || parsed.IsInstrumental))
                {
                    bestPlain = parsed;
                }
            }

            return bestSynced ?? bestPlain;
        }
        catch { return null; }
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
