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
    public string SourceName { get; set; } = "";
    public string StatusNote { get; set; } = "";
    public string FocusSource { get; set; } = ""; // "" | "Local" | "AI"
    public string FocusSummary { get; set; } = ""; // Human-readable summary of chosen words / AI status
    public Dictionary<string, float> FocusWords { get; set; } = new(StringComparer.Ordinal);
    public List<LyricLine> Lines { get; set; } = [];
}

/// <summary>
/// Multi-provider synced lyrics engine prioritizing LyricsPlus (word-synced),
/// then LRCLIB (exact + fuzzy search), then NetEase and Lyrics.ovh, with disk caching in Config\LyricsCache\.
/// </summary>
internal sealed class LyricsProvider
{
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly Regex LrcTimestampRx = new(@"\[(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?\]", RegexOptions.Compiled);
    private static readonly Regex WordTimestampRx = new(@"<(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?>", RegexOptions.Compiled);
    private static readonly Regex NoiseSuffixRx = new(@"\s*[\(\[](?:feat\.?|ft\.?|remaster(?:ed)?|deluxe|bonus|explicit|clean|radio\s+edit|live|version|original|official|video|audio|lyric|tiktok|tik\s*tok|sped\s*up|speed\s*up|slowed|reverb|nightcore|remix|edit|extended|mix|vip)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DashRemasterRx = new(@"\s+[-–—]\s+(?:\d{4}\s+)?(?:remaster(?:ed)?|live|single|radio|acoustic|mono|stereo|tiktok|tik\s*tok|sped\s*up|speed\s*up|slowed|reverb|nightcore|remix|edit|extended|version|mix|vip).*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TempoVariantRx = new(@"\b(?:sped\s*up|speed\s*up|slowed|nightcore)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UnwantedVariantRx = new(@"\b(?:remix|mashup|bootleg|acoustic|live|karaoke|cover|parody|8d|nightcore|slowed|sped\s*up|speed\s*up)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NetEaseCreditRx = new(@"^\s*(?:作词|作曲|编曲|制作人|混音|母带|录音|吉他|贝斯|鼓|和声|监制|词|曲)\s*[:：]", RegexOptions.Compiled);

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

    public string GetCacheFilePath(string title, string artist, string providerMode = "Auto (Best Synced)")
    {
        string normTitle = title.Trim().ToLowerInvariant();
        string normArtist = CleanArtist(artist).ToLowerInvariant();
        string normProv = string.IsNullOrWhiteSpace(providerMode) ? "auto" : providerMode.Trim().ToLowerInvariant();
        return Path.Combine(_cacheDir, HashKey($"{normProv}|{normArtist}|{normTitle}") + ".json");
    }

    public async Task SaveToCacheAsync(string title, string artist, TrackLyrics lyrics, string providerMode = "Auto (Best Synced)", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        try
        {
            string cacheFile = GetCacheFilePath(title, artist, providerMode);
            await File.WriteAllTextAsync(cacheFile, JsonSerializer.Serialize(lyrics), ct).ConfigureAwait(false);
        }
        catch { }
    }

    public async Task<TrackLyrics> FetchLyricsAsync(
        string title,
        string artist,
        string album,
        double durationSec,
        CancellationToken ct,
        string providerMode = "Auto (Best Synced)")
    {
        if (string.IsNullOrWhiteSpace(title))
            return new TrackLyrics { StatusNote = "No track playing" };

        string cleanTitle = CleanTrackTitle(title);
        string cleanArtist = CleanArtist(artist);
        string mode = string.IsNullOrWhiteSpace(providerMode) || providerMode == "Spotify (sp_dc)"
            ? "Auto (Best Synced)"
            : providerMode.Trim();
        string cacheFile = GetCacheFilePath(title, artist, mode);

        // 1. Fast disk cache lookup (<1 ms offline!)
        if (File.Exists(cacheFile))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<TrackLyrics>(await File.ReadAllTextAsync(cacheFile, ct).ConfigureAwait(false));
                if (cached != null
                    && (cached.Lines.Count > 0 || cached.IsInstrumental)
                    && !string.IsNullOrWhiteSpace(cached.SourceName))
                {
                    return cached;
                }
            }
            catch { }
        }

        TrackLyrics? fallbackPlain = null;

        // Auto priority: LyricsPlus -> LRCLIB -> NetEase -> Lyrics.ovh -> plain fallback.
        // Run LyricsPlus and LRCLIB concurrently so an LRCLIB fallback is ready immediately if LyricsPlus misses or times out.
        if (mode == "Auto (Best Synced)")
        {
            using var lrcCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var lpTask = TryFetchLyricsPlusAsync(title, cleanTitle, cleanArtist, album, durationSec, timeoutMs: 6000, ct);
            var lrcTask = FetchLrclibAsync(title, artist, album, cleanTitle, cleanArtist, durationSec, lrcCts.Token);

            var lpRes = await lpTask.ConfigureAwait(false);
            if (lpRes != null && lpRes.IsSynced)
            {
                lrcCts.Cancel();
                return await CacheAndReturnAsync(cacheFile, lpRes, ct).ConfigureAwait(false);
            }
            if (lpRes != null) fallbackPlain ??= lpRes;

            var (lrclibRes, lrclibPlain) = await lrcTask.ConfigureAwait(false);
            if (lrclibRes != null && (lrclibRes.IsSynced || lrclibRes.IsInstrumental))
                return await CacheAndReturnAsync(cacheFile, lrclibRes, ct).ConfigureAwait(false);
            fallbackPlain ??= lrclibPlain;

            var neRes = await TryFetchNetEaseAsync(title, cleanTitle, cleanArtist, durationSec, ct).ConfigureAwait(false);
            if (neRes != null && neRes.IsSynced)
                return await CacheAndReturnAsync(cacheFile, neRes, ct).ConfigureAwait(false);
            if (neRes != null) fallbackPlain ??= neRes;

            var ovhRes = await TryFetchLyricsOvhAsync(title, cleanArtist, ct).ConfigureAwait(false);
            if (ovhRes != null)
                return await CacheAndReturnAsync(cacheFile, ovhRes, ct).ConfigureAwait(false);

            if (fallbackPlain != null && (fallbackPlain.Lines.Count > 0 || fallbackPlain.IsInstrumental))
                return await CacheAndReturnAsync(cacheFile, fallbackPlain, ct).ConfigureAwait(false);

            return new TrackLyrics { Title = title, Artist = artist, StatusNote = "No lyrics found" };
        }

        // Explicit provider: LyricsPlus only
        if (mode == "LyricsPlus (Word-Synced)")
        {
            var lpRes = await TryFetchLyricsPlusAsync(title, cleanTitle, cleanArtist, album, durationSec, timeoutMs: 8000, ct).ConfigureAwait(false);
            if (lpRes != null && lpRes.Lines.Count > 0)
                return await CacheAndReturnAsync(cacheFile, lpRes, ct).ConfigureAwait(false);
            return new TrackLyrics { Title = title, Artist = artist, StatusNote = "No lyrics found (LyricsPlus)" };
        }

        // Explicit provider: NetEase only
        if (mode == "NetEase")
        {
            var neRes = await TryFetchNetEaseAsync(title, cleanTitle, cleanArtist, durationSec, ct).ConfigureAwait(false);
            if (neRes != null && neRes.Lines.Count > 0)
                return await CacheAndReturnAsync(cacheFile, neRes, ct).ConfigureAwait(false);
            return new TrackLyrics { Title = title, Artist = artist, StatusNote = "No lyrics found (NetEase)" };
        }

        if (mode == "Lyrics.ovh")
        {
            var ovhRes = await TryFetchLyricsOvhAsync(title, cleanArtist, ct).ConfigureAwait(false);
            if (ovhRes != null)
                return await CacheAndReturnAsync(cacheFile, ovhRes, ct).ConfigureAwait(false);
            return new TrackLyrics { Title = title, Artist = artist, StatusNote = "No lyrics found (Lyrics.ovh)" };
        }

        // Explicit provider: LRCLIB only
        var (explicitLrc, explicitLrcPlain) = await FetchLrclibAsync(title, artist, album, cleanTitle, cleanArtist, durationSec, ct).ConfigureAwait(false);
        if (explicitLrc != null && (explicitLrc.IsSynced || explicitLrc.IsInstrumental))
            return await CacheAndReturnAsync(cacheFile, explicitLrc, ct).ConfigureAwait(false);
        if (explicitLrcPlain != null && (explicitLrcPlain.Lines.Count > 0 || explicitLrcPlain.IsInstrumental))
            return await CacheAndReturnAsync(cacheFile, explicitLrcPlain, ct).ConfigureAwait(false);

        return new TrackLyrics
        {
            Title = title,
            Artist = artist,
            StatusNote = "No lyrics found (LRCLIB)"
        };
    }

    private static async Task<TrackLyrics?> TryFetchLyricsPlusAsync(
        string originalTitle, string cleanTitle, string cleanArtist, string album, double durationSec, int timeoutMs, CancellationToken ct)
    {
        // Try exact title first (works well for TikTok/custom edits), then cleaned title if needed
        var (res, timedOut) = await QueryLyricsPlusOnceAsync(originalTitle, cleanArtist, album, durationSec, originalTitle, timeoutMs, ct).ConfigureAwait(false);
        if (res != null && res.IsSynced) return res;
        if (timedOut) return res;

        if (!cleanTitle.Equals(originalTitle, StringComparison.OrdinalIgnoreCase))
        {
            var (cleanRes, _) = await QueryLyricsPlusOnceAsync(cleanTitle, cleanArtist, "", durationSec, originalTitle, timeoutMs, ct).ConfigureAwait(false);
            if (cleanRes != null && cleanRes.IsSynced) return cleanRes;
            return res ?? cleanRes;
        }
        return res;
    }

    private static async Task<(TrackLyrics? Lyrics, bool TimedOut)> QueryLyricsPlusOnceAsync(
        string queryTitle, string artist, string album, double durationSec, string displayTitle, int timeoutMs, CancellationToken ct)
    {
        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        reqCts.CancelAfter(timeoutMs);
        try
        {
            var sb = new StringBuilder("https://lyricsplus.binimum.org/v2/lyrics/get?title=");
            sb.Append(Uri.EscapeDataString(queryTitle));
            if (!string.IsNullOrWhiteSpace(artist))
                sb.Append("&artist=").Append(Uri.EscapeDataString(artist));
            if (!string.IsNullOrWhiteSpace(album))
                sb.Append("&album=").Append(Uri.EscapeDataString(album));
            if (durationSec is > 10 and < 3600)
                sb.Append("&duration=").Append((int)Math.Round(durationSec));

            using var resp = await Http.GetAsync(sb.ToString(), reqCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (null, false);
            string json = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("lyrics", out var lyricsEl) || lyricsEl.ValueKind != JsonValueKind.Array)
                return (null, false);

            string subSource = "";
            if (doc.RootElement.TryGetProperty("metadata", out var metaEl) && metaEl.ValueKind == JsonValueKind.Object &&
                metaEl.TryGetProperty("source", out var srcEl) && srcEl.ValueKind == JsonValueKind.String)
                subSource = (srcEl.GetString() ?? "").Trim();

            string typeStr = doc.RootElement.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String
                ? (tEl.GetString() ?? "") : "";
            bool hasWordSync = typeStr.Equals("Word", StringComparison.OrdinalIgnoreCase);

            var lines = new List<LyricLine>();
            bool anyTimed = false;
            foreach (var item in lyricsEl.EnumerateArray())
            {
                string text = item.TryGetProperty("text", out var txEl) && txEl.ValueKind == JsonValueKind.String
                    ? (txEl.GetString() ?? "").Trim() : "";
                double timeSec = item.TryGetProperty("time", out var tmEl) && tmEl.ValueKind == JsonValueKind.Number
                    ? tmEl.GetDouble() / 1000.0 : 0;
                if (timeSec > 0) anyTimed = true;

                LyricWord[]? words = null;
                if (item.TryGetProperty("syllabus", out var sylEl) && sylEl.ValueKind == JsonValueKind.Array && sylEl.GetArrayLength() > 0)
                {
                    var merged = new List<LyricWord>();
                    var curWord = new StringBuilder();
                    double curWordStart = timeSec;
                    bool hasStart = false;

                    foreach (var syl in sylEl.EnumerateArray())
                    {
                        string st = syl.TryGetProperty("text", out var stEl) && stEl.ValueKind == JsonValueKind.String
                            ? (stEl.GetString() ?? "") : "";
                        double sTime = syl.TryGetProperty("time", out var stmEl) && stmEl.ValueKind == JsonValueKind.Number
                            ? stmEl.GetDouble() / 1000.0 : curWordStart;

                        if (st.Length == 0) continue;
                        if (!hasStart && !string.IsNullOrWhiteSpace(st))
                        {
                            curWordStart = sTime;
                            hasStart = true;
                        }

                        curWord.Append(st);
                        if (char.IsWhiteSpace(st[^1]))
                        {
                            string wText = curWord.ToString().Trim();
                            if (wText.Length > 0)
                                merged.Add(new LyricWord(curWordStart, wText));
                            curWord.Clear();
                            hasStart = false;
                        }
                    }

                    if (curWord.Length > 0)
                    {
                        string wText = curWord.ToString().Trim();
                        if (wText.Length > 0)
                            merged.Add(new LyricWord(curWordStart, wText));
                    }

                    if (merged.Count > 0)
                    {
                        words = merged.ToArray();
                        hasWordSync = true;
                    }
                }

                lines.Add(new LyricLine(timeSec, text, words));
            }

            if (lines.Count == 0) return (null, false);
            bool isSynced = anyTimed || lines.Count == 1;
            string sourceName = FormatLyricsPlusSource(subSource);
            return (new TrackLyrics
            {
                Title = displayTitle,
                Artist = artist,
                IsSynced = isSynced,
                SourceName = sourceName,
                StatusNote = hasWordSync
                    ? $"{sourceName} • Word-Synced, {lines.Count} lines"
                    : (isSynced ? $"{sourceName} • Synced, {lines.Count} lines" : $"{sourceName} • Unsynced, {lines.Count} lines"),
                Lines = lines
            }, false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, true);
        }
        catch
        {
            return (null, false);
        }
    }

    private static string FormatLyricsPlusSource(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "LyricsPlus";
        string trimmed = raw.Trim();
        string pretty = trimmed.ToLowerInvariant() switch
        {
            "apple" or "applemusic" or "apple_music" => "Apple Music",
            "musixmatch" or "musixmatch-word" => "Musixmatch",
            "spotify" => "Spotify",
            "lyricsplus" or "lyrics-plus" => "LyricsPlus",
            _ => trimmed
        };
        return pretty.Equals("LyricsPlus", StringComparison.OrdinalIgnoreCase)
            ? "LyricsPlus"
            : $"LyricsPlus ({pretty})";
    }

    private static async Task<(TrackLyrics? SyncedOrInst, TrackLyrics? PlainFallback)> FetchLrclibAsync(
        string title, string artist, string album, string cleanTitle, string cleanArtist, double durationSec, CancellationToken ct)
    {
        bool titleOrArtistCleaned = !cleanTitle.Equals(title, StringComparison.OrdinalIgnoreCase)
                                 || !cleanArtist.Equals(artist, StringComparison.OrdinalIgnoreCase);

        var exactTask = TryFetchExactAsync(title, artist, album, durationSec, ct);
        var cleanExactTask = titleOrArtistCleaned
            ? TryFetchExactAsync(cleanTitle, cleanArtist, "", durationSec, ct)
            : Task.FromResult<(TrackLyrics?, double)>((null, 0));

        await Task.WhenAll(exactTask, cleanExactTask).ConfigureAwait(false);
        var (exactRes, _) = exactTask.Result;
        var (cleanExact, cleanDur) = cleanExactTask.Result;

        if (exactRes != null && (exactRes.IsSynced || exactRes.IsInstrumental))
            return (exactRes, null);

        if (cleanExact != null && cleanExact.IsSynced)
            return (MaybeScaleTempoVariant(cleanExact, title, cleanDur, durationSec), null);

        TrackLyrics? fallbackPlain = exactRes ?? cleanExact;
        string expectedOpening = ExtractOpeningSignature(fallbackPlain);

        var searchTask = TryFetchSearchAsync(cleanTitle, cleanArtist, durationSec, title, expectedOpening, ct);
        var origSearchTask = titleOrArtistCleaned
            ? TryFetchSearchAsync(title, cleanArtist, durationSec, title, expectedOpening, ct)
            : Task.FromResult<(TrackLyrics?, double)>((null, 0));

        await Task.WhenAll(searchTask, origSearchTask).ConfigureAwait(false);
        var (origSearch, origSearchDur) = origSearchTask.Result;
        var (cleanSearch, cleanSearchDur) = searchTask.Result;

        if (origSearch != null && origSearch.IsSynced)
            return (MaybeScaleTempoVariant(origSearch, title, origSearchDur, durationSec), null);

        if (cleanSearch != null && cleanSearch.IsSynced)
            return (MaybeScaleTempoVariant(cleanSearch, title, cleanSearchDur, durationSec), null);

        fallbackPlain ??= origSearch ?? cleanSearch;
        return (null, fallbackPlain);
    }

    private static async Task<TrackLyrics?> TryFetchNetEaseAsync(string originalTitle, string cleanTitle, string cleanArtist, double durationSec, CancellationToken ct)
    {
        try
        {
            string query = string.IsNullOrWhiteSpace(cleanArtist) ? cleanTitle : $"{cleanArtist} {cleanTitle}";
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://music.163.com/api/search/get")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["s"] = query,
                    ["type"] = "1",
                    ["limit"] = "5"
                })
            };
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            req.Headers.TryAddWithoutValidation("Cookie", "appver=1.5.0.75771");

            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var resEl) ||
                !resEl.TryGetProperty("songs", out var songsEl) ||
                songsEl.ValueKind != JsonValueKind.Array)
                return null;

            var candidates = new List<(long Id, double DurSec, double Penalty)>();
            foreach (var s in songsEl.EnumerateArray())
            {
                if (!s.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number) continue;
                string sName = s.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? (nEl.GetString() ?? "") : "";
                string sArtists = "";
                if (s.TryGetProperty("artists", out var aEl) && aEl.ValueKind == JsonValueKind.Array)
                    sArtists = string.Join(" ", aEl.EnumerateArray().Select(x => x.TryGetProperty("name", out var an) ? (an.GetString() ?? "") : ""));

                // Reject unrelated tracks (e.g. fallback charts when query doesn't match)
                if (!MatchesTrackTitle(sName, cleanTitle)) continue;
                double artistPenalty = (!string.IsNullOrWhiteSpace(cleanArtist) && !MatchesArtist(sArtists, cleanArtist)) ? 60.0 : 0.0;
                double variantPenalty = UnwantedVariantPenalty(sName, originalTitle);

                double dur = s.TryGetProperty("duration", out var dEl) && dEl.ValueKind == JsonValueKind.Number ? dEl.GetDouble() / 1000.0 : 0;
                double durDiff = (durationSec > 10 && dur > 10) ? Math.Abs(dur - durationSec) : 0;
                candidates.Add((idEl.GetInt64(), dur, durDiff + artistPenalty + variantPenalty));
            }
            if (candidates.Count == 0) return null;

            candidates.Sort((a, b) => a.Penalty.CompareTo(b.Penalty));

            foreach (var (id, dur, _) in candidates.Take(4))
            {
                using var lreq = new HttpRequestMessage(HttpMethod.Get, $"https://music.163.com/api/song/lyric?id={id}&lv=1&tv=-1");
                lreq.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
                lreq.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
                using var lresp = await Http.SendAsync(lreq, ct).ConfigureAwait(false);
                if (!lresp.IsSuccessStatusCode) continue;
                string ljson = await lresp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var ldoc = JsonDocument.Parse(ljson);
                if (!ldoc.RootElement.TryGetProperty("lrc", out var lrcObj) ||
                    !lrcObj.TryGetProperty("lyric", out var lrcStrEl) ||
                    lrcStrEl.ValueKind != JsonValueKind.String)
                    continue;

                string rawLrc = lrcStrEl.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(rawLrc)) continue;

                var parsed = ParseLrc(rawLrc)
                    .Where(l => !NetEaseCreditRx.IsMatch(l.Text))
                    .ToList();
                if (parsed.Count < 3) continue;

                var track = new TrackLyrics
                {
                    Title = originalTitle,
                    Artist = cleanArtist,
                    IsSynced = true,
                    SourceName = "NetEase",
                    StatusNote = $"NetEase • Synced, {parsed.Count} lines",
                    Lines = parsed
                };
                return MaybeScaleTempoVariant(track, originalTitle, dur, durationSec);
            }
        }
        catch { }
        return null;
    }

    private static async Task<TrackLyrics?> TryFetchLyricsOvhAsync(string title, string artist, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
            return null;

        try
        {
            string url = $"https://api.lyrics.ovh/v1/{Uri.EscapeDataString(artist)}/{Uri.EscapeDataString(title)}";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("lyrics", out var lyricsEl)
                || lyricsEl.ValueKind != JsonValueKind.String)
                return null;

            string lyricsText = lyricsEl.GetString() ?? "";
            var lines = lyricsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .Select((line, index) => new LyricLine(index * 3.0, line))
                .ToList();
            if (lines.Count == 0) return null;

            return new TrackLyrics
            {
                Title = title,
                Artist = artist,
                IsSynced = false,
                SourceName = "Lyrics.ovh",
                StatusNote = $"Lyrics.ovh • Unsynced, {lines.Count} lines",
                Lines = lines
            };
        }
        catch
        {
            return null;
        }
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
        lyrics.StatusNote = $"{lyrics.StatusNote} ({1.0 / ratio:0.00}x tempo)";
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

    private static async Task<(TrackLyrics? Lyrics, double DurationSec)> TryFetchSearchAsync(
        string title, string artist, double durationSec, string originalTitle, string expectedOpening, CancellationToken ct)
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
                string itemTrack = item.TryGetProperty("trackName", out var tn) && tn.ValueKind == JsonValueKind.String ? (tn.GetString() ?? "") : "";
                string itemArtist = item.TryGetProperty("artistName", out var an) && an.ValueKind == JsonValueKind.String ? (an.GetString() ?? "") : "";
                double matchPenalty = (MatchesTrackTitle(itemTrack, title) ? 0 : 120)
                    + (string.IsNullOrWhiteSpace(artist) || MatchesArtist(itemArtist, artist) ? 0 : 80)
                    + UnwantedVariantPenalty(itemTrack, originalTitle)
                    + OpeningMismatchPenalty(parsed, expectedOpening);
                double score = durDiff + matchPenalty;

                if (parsed.IsSynced && parsed.Lines.Count > 0)
                {
                    if (score < bestSyncedScore)
                    {
                        bestSyncedScore = score;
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
                bool hasWordTimes = lines.Any(l => l.Words is { Length: > 0 });
                return new TrackLyrics
                {
                    Title = fallbackTitle,
                    Artist = fallbackArtist,
                    IsSynced = true,
                    SourceName = "LRCLIB",
                    StatusNote = hasWordTimes
                        ? $"LRCLIB • Word-Synced, {lines.Count} lines"
                        : $"LRCLIB • Synced, {lines.Count} lines",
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
                SourceName = "LRCLIB",
                StatusNote = "LRCLIB • Instrumental",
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
                    SourceName = "LRCLIB",
                    StatusNote = $"LRCLIB • Unsynced, {lines.Count} lines",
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
        SourceName = "Preview Demo",
        StatusNote = "Preview Demo • Synced",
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

    private static double UnwantedVariantPenalty(string candidateTrack, string originalTitle)
    {
        if (string.IsNullOrWhiteSpace(candidateTrack)) return 0;
        var m = UnwantedVariantRx.Matches(candidateTrack);
        if (m.Count == 0) return 0;
        string origLower = originalTitle.ToLowerInvariant();
        foreach (Match hit in m)
        {
            if (!origLower.Contains(hit.Value.ToLowerInvariant(), StringComparison.Ordinal))
                return 90.0;
        }
        return 0;
    }

    private static string ExtractOpeningSignature(TrackLyrics? lyrics)
    {
        if (lyrics == null || lyrics.Lines.Count == 0) return "";
        var sb = new StringBuilder();
        int taken = 0;
        foreach (var l in lyrics.Lines)
        {
            if (string.IsNullOrWhiteSpace(l.Text)) continue;
            sb.Append(' ').Append(l.Text);
            if (++taken >= 3) break;
        }
        return NormalizeForMatch(sb.ToString());
    }

    private static double OpeningMismatchPenalty(TrackLyrics candidate, string expectedOpening)
    {
        if (string.IsNullOrWhiteSpace(expectedOpening)) return 0;
        string candOpening = ExtractOpeningSignature(candidate);
        if (string.IsNullOrWhiteSpace(candOpening)) return 0;
        var expWords = expectedOpening.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3).Distinct().ToList();
        if (expWords.Count < 3) return 0;
        int overlap = expWords.Count(w => candOpening.Contains(w, StringComparison.Ordinal));
        return overlap >= 2 ? 0 : 200.0;
    }

    private static bool MatchesTrackTitle(string candidate, string query)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(query)) return false;
        string cNorm = NormalizeForMatch(CleanTrackTitle(candidate));
        string qNorm = NormalizeForMatch(CleanTrackTitle(query));
        if (cNorm.Contains(qNorm, StringComparison.Ordinal) || qNorm.Contains(cNorm, StringComparison.Ordinal))
            return true;
        var qTokens = qNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (qTokens.Length == 0) return false;
        int hits = qTokens.Count(t => t.Length >= 2 && cNorm.Contains(t, StringComparison.Ordinal));
        return hits >= Math.Max(1, (int)Math.Ceiling(qTokens.Length * 0.6));
    }

    private static bool MatchesArtist(string candidate, string query)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(query)) return true;
        string cNorm = NormalizeForMatch(candidate);
        string qNorm = NormalizeForMatch(query);
        if (cNorm.Contains(qNorm, StringComparison.Ordinal) || qNorm.Contains(cNorm, StringComparison.Ordinal))
            return true;
        var qTokens = qNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return qTokens.Any(t => t.Length >= 3 && cNorm.Contains(t, StringComparison.Ordinal));
    }

    private static string NormalizeForMatch(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s.ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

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
