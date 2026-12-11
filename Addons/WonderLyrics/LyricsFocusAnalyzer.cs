using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WonderLyricsAddon;

/// <summary>
/// Pre-analyzes a song's full lyrics before playback reaches the chorus/drop to decide which
/// specific words deserve visual focus (scale pop, radiant spotlight aura, brighter contrast).
/// Supports:
/// - Gemini API (gemini-3.5-flash-lite / gemini-3.6-flash) structured JSON analysis when an API key is provided
/// - Built-in offline structural &amp; emotional lyric analyzer (chorus hooks, post-break drops, title echoes)
/// Results are cached per song alongside the lyrics JSON so each song is analyzed only once.
/// </summary>
internal static class LyricsFocusAnalyzer
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly Regex StripPunctRx = new(@"[^\p{L}\p{N}']+", RegexOptions.Compiled);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "and", "or", "but", "in", "on", "at", "to", "for", "of", "with", "by",
        "from", "as", "is", "am", "are", "was", "were", "be", "been", "being", "it", "its", "it's",
        "i", "me", "my", "mine", "we", "us", "our", "you", "your", "yours", "he", "him", "his",
        "she", "her", "hers", "they", "them", "their", "this", "that", "these", "those", "there",
        "here", "so", "if", "then", "than", "when", "where", "while", "who", "what", "which",
        "do", "does", "did", "done", "have", "has", "had", "will", "would", "could", "should",
        "can", "just", "now", "all", "not", "no", "don't", "can't", "won't", "i'm", "you're",
        "we're", "they're", "i've", "i'll", "that's", "there's", "into", "out", "up", "down",
        "about", "like", "yeah", "oh", "ooh", "uh", "ah", "na", "la", "da", "mm", "hmm", "hey",
        "gonna", "wanna", "gotta", "ain't", "got", "get", "let", "know", "make", "take", "come",
        "go", "see", "say", "said", "been", "too", "very", "more", "some", "any", "much", "back"
    };

    /// <summary>
    /// Fast offline analyzer (&lt;1 ms) that reads the entire song's lyrics beforehand to find
    /// chorus hooks, post-instrumental re-entry drops, title echoes, and punch words.
    /// </summary>
    public static Dictionary<string, float> AnalyzeLocal(TrackLyrics lyrics)
    {
        var map = new Dictionary<string, float>(StringComparer.Ordinal);
        int n = lyrics.Lines.Count;
        if (n == 0) return map;

        // 1. Normalize lines to detect repeated chorus/hook lines
        var normCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var normLines = new string[n];
        for (int i = 0; i < n; i++)
        {
            string nl = NormalizeLine(lyrics.Lines[i].Text);
            normLines[i] = nl;
            if (nl.Length >= 6)
                normCounts[nl] = normCounts.TryGetValue(nl, out int c) ? c + 1 : 1;
        }

        // Extract meaningful words from the song title
        var titleWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tw in (lyrics.Title ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string cw = CleanWord(tw);
            if (cw.Length >= 3 && !StopWords.Contains(cw))
                titleWords.Add(cw);
        }

        // 2. Score each line for structural importance (chorus repeat, post-break drop, title echo, exclamation)
        var lineScores = new List<(int Idx, float Score)>(n);
        for (int i = 0; i < n; i++)
        {
            string txt = lyrics.Lines[i].Text;
            if (string.IsNullOrWhiteSpace(txt)) continue;
            string trim = txt.Trim();
            if ((trim.StartsWith('(') && trim.EndsWith(')')) || (trim.StartsWith('[') && trim.EndsWith(']')))
                continue;

            float score = 0f;
            if (normLines[i].Length >= 6 && normCounts.TryGetValue(normLines[i], out int rep) && rep >= 2)
                score += 1.4f + MathF.Min(rep - 2, 3) * 0.25f; // Repeated hook/chorus line

            // Post-instrumental gap / breakdown re-entry (strong beat-drop likelihood!)
            if (i > 0)
            {
                double prevGap = lyrics.Lines[i].TimeSec - lyrics.Lines[i - 1].TimeSec;
                bool prevWasBlank = string.IsNullOrWhiteSpace(lyrics.Lines[i - 1].Text);
                if (prevWasBlank || prevGap >= 4.8)
                    score += 1.6f;
            }

            if (txt.Contains('!')) score += 0.9f;

            // Title word match
            foreach (var tok in txt.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (titleWords.Contains(CleanWord(tok)))
                {
                    score += 1.2f;
                    break;
                }
            }

            if (score > 0.0f)
                lineScores.Add((i, score));
            else
                lineScores.Add((i, 0.35f)); // Allow strong expressive words on regular verse lines too
        }

        // Select ~68% of lines across the entire song (no hard cap so long songs keep focus to the end)
        int maxFocusLines = Math.Max(6, (int)MathF.Ceiling(n * 0.68f));
        var chosenLines = lineScores
            .OrderByDescending(x => x.Score)
            .Take(maxFocusLines)
            .ToDictionary(x => x.Idx, x => x.Score);

        foreach (var kv in chosenLines)
        {
            int li = kv.Key;
            float lScore = kv.Value;
            string[] words = lyrics.Lines[li].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length == 0) continue;

            int parenDepth = 0;
            var scoredWords = new List<(int Wi, float Ws)>();

            for (int wi = 0; wi < words.Length; wi++)
            {
                bool isParen = TrackParen(words[wi], ref parenDepth);
                if (isParen) continue;

                string cw = CleanWord(words[wi]);
                if (cw.Length < 3 || StopWords.Contains(cw)) continue;

                float ws = MathF.Min(cw.Length, 10) * 0.14f;
                if (titleWords.Contains(cw)) ws += 1.6f;
                if (words[wi].EndsWith('!')) ws += 1.0f;
                if (wi == words.Length - 1) ws += 0.45f;
                else if (wi == 0 && words.Length <= 4) ws += 0.30f;

                scoredWords.Add((wi, ws));
            }

            if (scoredWords.Count == 0) continue;
            scoredWords.Sort((a, b) => b.Ws.CompareTo(a.Ws));

            // Pick 1 hero word on standard lines, or 2 standout words on longer / high-impact hook lines,
            // and also light up any repeated/consecutive occurrences of those same focus words on the line.
            int takeCount = (lScore >= 1.15f && words.Length >= 5 && scoredWords.Count >= 2) ? 2 : 1;
            var pickedClean = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            for (int k = 0; k < takeCount; k++)
            {
                float strength = Math.Clamp(0.70f + (lScore - 0.8f) * 0.12f - k * 0.08f, 0.68f, 0.98f);
                int wi = scoredWords[k].Wi;
                map[$"{li}:{wi}"] = strength;
                string cw = CleanWord(words[wi]);
                if (cw.Length > 0 && !pickedClean.ContainsKey(cw))
                    pickedClean[cw] = strength;
            }

            if (pickedClean.Count > 0)
            {
                int pDepth2 = 0;
                for (int wi = 0; wi < words.Length; wi++)
                {
                    bool isParen = TrackParen(words[wi], ref pDepth2);
                    if (isParen) continue;
                    string cw = CleanWord(words[wi]);
                    if (pickedClean.TryGetValue(cw, out float pStr) && !map.ContainsKey($"{li}:{wi}"))
                        map[$"{li}:{wi}"] = pStr;
                }
            }
        }

        return map;
    }

    /// <summary>
    /// Computes an intrinsic typographic weight [0.0 .. 1.0] for any word based on its lexical
    /// salience (filler/stopword vs rich content word, length, exclamation, title match, AI focus).
    /// </summary>
    public static float ComputeWordSalience(string word, bool isParen, float focusScore)
    {
        if (isParen) return 0.15f;
        string cw = CleanWord(word);
        if (cw.Length == 0) return 0.25f;

        float baseW;
        if (StopWords.Contains(cw) || cw.Length <= 2)
            baseW = 0.20f;
        else
            baseW = Math.Clamp(0.45f + (cw.Length - 3) * 0.055f, 0.45f, 0.78f);

        if (word.EndsWith('!')) baseW = MathF.Min(0.92f, baseW + 0.18f);
        if (focusScore > 0.1f)
            baseW = MathF.Max(baseW, 0.72f + focusScore * 0.28f);

        return Math.Clamp(baseW, 0.15f, 1.0f);
    }

    public static string BuildFocusPreview(TrackLyrics lyrics, string sourceLabel)
    {
        if (lyrics.FocusWords == null || lyrics.FocusWords.Count == 0)
            return $"{sourceLabel}: none";

        var picked = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in lyrics.FocusWords.OrderByDescending(x => x.Value))
        {
            var parts = kv.Key.Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[0], out int li) || !int.TryParse(parts[1], out int wi)) continue;
            if (li < 0 || li >= lyrics.Lines.Count) continue;
            var words = lyrics.Lines[li].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (wi < 0 || wi >= words.Length) continue;
            string w = CleanWord(words[wi]);
            if (w.Length > 0 && seen.Add(w))
            {
                picked.Add(w);
                if (picked.Count >= 14) break;
            }
        }

        string sample = picked.Count > 0 ? string.Join(" • ", picked) : "";
        return $"{sourceLabel} ({lyrics.FocusWords.Count} words){(sample.Length > 0 ? $": {sample}" : "")}";
    }

    public static async Task<(Dictionary<string, float>? Map, string Diagnostic)> AnalyzeWithGeminiAsync(
        TrackLyrics lyrics,
        string apiKey,
        string model,
        CancellationToken ct)
    {
        const string DefaultProxyUrl = ""; // Set to your deployed Cloudflare Worker URL (e.g. https://wonder-widgets-ai-proxy.xxx.workers.dev)
        bool hasKey = !string.IsNullOrWhiteSpace(apiKey);
        bool hasProxy = !string.IsNullOrWhiteSpace(DefaultProxyUrl);
        if ((!hasKey && !hasProxy) || lyrics.Lines.Count == 0) return (null, "No API key or proxy configured");
        string[] modelsToTry = string.IsNullOrWhiteSpace(model)
            ? ["gemini-flash-latest", "gemini-flash-lite-latest", "gemini-3.5-flash-lite", "gemini-3.6-flash", "gemini-3.8-flash"]
            : [model.Trim(), "gemini-flash-latest", "gemini-flash-lite-latest", "gemini-3.5-flash-lite", "gemini-3.6-flash", "gemini-3.8-flash"];

        var sb = new StringBuilder();
        sb.AppendLine($"Song: \"{lyrics.Title}\" by {lyrics.Artist}");
        sb.AppendLine("Indexed lyrics:");
        int maxLines = Math.Min(lyrics.Lines.Count, 300);
        for (int i = 0; i < maxLines; i++)
        {
            string t = lyrics.Lines[i].Text;
            if (!string.IsNullOrWhiteSpace(t))
                sb.AppendLine($"{i}: {t}");
        }

        string prompt =
            "You are a music typography director for a desktop lyrics visualizer. " +
            "Read the full song lyrics below and choose the most impactful, climactic, chorus-hook, emotional, or beat-drop words to visually spotlight. " +
            "Rules:\n" +
            "- Pick words from roughly 40% to 55% of lines so the song feels rich and expressive. Make sure no line feels empty (except fast placed fillers).\n" +
            "- Pick 1 to 2 standout words per chosen line, dont be afraid to choose too many words(favor vivid imagery, verbs, hooks, and emotional peaks).\n" +
            "- Never pick filler words (the, and, you, me, is, to) and never pick words inside parentheses ().\n" +
            "- Return STRICT JSON matching: {\"focus\":[{\"line\":<int line index>,\"word\":\"<exact word from that line>\",\"strength\":<0.70 to 1.00>}]}.\n\n" +
            sb;

        string lastErr = "API unavailable";
        foreach (var modelId in modelsToTry.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var payload = new
                {
                    contents = new[]
                    {
                        new { parts = new[] { new { text = prompt } } }
                    },
                    generationConfig = new
                    {
                        responseMimeType = "application/json",
                        temperature = 0.25
                    }
                };

                string url = hasKey
                    ? $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(modelId)}:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}"
                    : $"{DefaultProxyUrl.TrimEnd('/')}?model={Uri.EscapeDataString(modelId)}";
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
                };

                using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    lastErr = $"{modelId}: HTTP {(int)resp.StatusCode}";
                    continue;
                }

                string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                string? textJson = doc.RootElement
                    .GetProperty("candidates")[0]
                    .GetProperty("content")
                    .GetProperty("parts")[0]
                    .GetProperty("text")
                    .GetString();

                if (string.IsNullOrWhiteSpace(textJson)) { lastErr = "Empty response"; continue; }

                using var focusDoc = JsonDocument.Parse(textJson);
                if (!focusDoc.RootElement.TryGetProperty("focus", out var arr) || arr.ValueKind != JsonValueKind.Array)
                { lastErr = "Unexpected JSON"; continue; }

                var map = new Dictionary<string, float>(StringComparer.Ordinal);
                foreach (var item in arr.EnumerateArray())
                {
                    if (!item.TryGetProperty("line", out var lp) || lp.ValueKind != JsonValueKind.Number) continue;
                    if (!item.TryGetProperty("word", out var wp) || wp.ValueKind != JsonValueKind.String) continue;

                    int li = lp.GetInt32();
                    if (li < 0 || li >= lyrics.Lines.Count) continue;

                    string rawTarget = wp.GetString() ?? "";
                    var targetTokens = rawTarget
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(CleanWord)
                        .Where(t => !string.IsNullOrEmpty(t))
                        .ToArray();
                    if (targetTokens.Length == 0) continue;

                    float str = item.TryGetProperty("strength", out var sp) && sp.ValueKind == JsonValueKind.Number
                        ? Math.Clamp(sp.GetSingle(), 0.65f, 1.0f)
                        : 0.88f;

                    string[] words = lyrics.Lines[li].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    int parenDepth = 0;
                    for (int wi = 0; wi < words.Length; wi++)
                    {
                        bool isParen = TrackParen(words[wi], ref parenDepth);
                        if (isParen) continue;
                        string cw = CleanWord(words[wi]);
                        for (int ti = 0; ti < targetTokens.Length; ti++)
                        {
                            if (cw.Equals(targetTokens[ti], StringComparison.OrdinalIgnoreCase))
                            {
                                string key = $"{li}:{wi}";
                                if (!map.TryGetValue(key, out float prev) || str > prev)
                                    map[key] = str;
                                break;
                            }
                        }
                    }
                }

                if (map.Count > 0)
                {
                    int minDesired = Math.Max(6, lyrics.Lines.Count / 3);
                    if (map.Count < minDesired)
                    {
                        var localFallback = AnalyzeLocal(lyrics);
                        foreach (var kv in localFallback)
                            map.TryAdd(kv.Key, kv.Value);
                    }
                    return (map, $"Gemini ({modelId})");
                }
                lastErr = "No words matched";
            }
            catch (Exception ex)
            {
                lastErr = ex.GetType().Name;
            }
        }
        return (null, lastErr);
    }

    private static bool TrackParen(string token, ref int depth)
    {
        bool started = depth > 0;
        bool opens = false;
        foreach (char c in token)
        {
            if (c is '(' or '[') { depth++; opens = true; }
            else if (c is ')' or ']') { depth = Math.Max(0, depth - 1); }
        }
        return started || opens;
    }

    private static string NormalizeLine(string s) =>
        string.Join(' ', StripPunctRx.Replace(s.ToLowerInvariant(), " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string CleanWord(string s) =>
        StripPunctRx.Replace(s, "").Trim();
}
