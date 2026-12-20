using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using WonderWidgets.SDK;

namespace WonderClockAddon;

internal sealed record ImportedRainmeterClock(
    string DisplayName,
    string SourceRelativePath,
    string Summary,
    WonderClockConfig Config,
    HashSet<string> RequestedFontFaces);

internal sealed record RainmeterImportOutcome(
    ImportedRainmeterClock? Selected,
    int ExtractedFontCount,
    string? ErrorMessage);

/// <summary>
/// Parses Rainmeter skin packages (.rmskin ZIP archives) and standalone .ini skins,
/// extracting ONLY the clock portion (Time / Date / Day meters + matching clock fonts)
/// while leaving every other skin, image, plugin, script, and non-clock asset untouched.
/// </summary>
internal static class RainmeterClockImporter
{
    private static readonly Regex VarRefRx = new(@"#([^#\r\n]+)#", RegexOptions.Compiled);
    private static readonly Regex SectionRefRx = new(@"\[([^\[\]\r\n]+)\]", RegexOptions.Compiled);
    private static readonly Regex SafeMathRx = new(@"^[0-9\.\+\-\*/\(\)\s]+$", RegexOptions.Compiled);

    private interface IRmSource : IDisposable
    {
        string PackageBaseName { get; }
        IEnumerable<string> EnumerateIniEntries();
        string? ReadText(string normalizedPath);
        IEnumerable<(string FileName, Func<byte[]> ReadBytes)> EnumerateFontEntries();
    }

    private sealed class ZipRmSource : IRmSource
    {
        private readonly ZipArchive _zip;
        private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

        public string PackageBaseName { get; }

        public ZipRmSource(string rmskinPath)
        {
            PackageBaseName = Path.GetFileNameWithoutExtension(rmskinPath);
            _zip = ZipFile.OpenRead(rmskinPath);
            foreach (var e in _zip.Entries)
            {
                if (string.IsNullOrEmpty(e.Name)) continue;
                string norm = NormalizePath(e.FullName);
                _entries.TryAdd(norm, e);
            }
        }

        public IEnumerable<string> EnumerateIniEntries()
        {
            foreach (var key in _entries.Keys)
            {
                if (!key.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) continue;
                if (key.Equals("RMSKIN.ini", StringComparison.OrdinalIgnoreCase)) continue;
                if (key.Contains("/@Resources/", StringComparison.OrdinalIgnoreCase)) continue;
                if (key.StartsWith("Backup/", StringComparison.OrdinalIgnoreCase)) continue;
                if (key.StartsWith("@Vault/", StringComparison.OrdinalIgnoreCase)) continue;
                yield return key;
            }
        }

        public string? ReadText(string normalizedPath)
        {
            if (!_entries.TryGetValue(NormalizePath(normalizedPath), out var entry)) return null;
            using var s = entry.Open();
            using var sr = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return sr.ReadToEnd();
        }

        public IEnumerable<(string FileName, Func<byte[]> ReadBytes)> EnumerateFontEntries()
        {
            foreach (var kv in _entries)
            {
                if (!kv.Key.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
                    && !kv.Key.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
                    continue;

                var entry = kv.Value;
                yield return (entry.Name, () =>
                {
                    using var s = entry.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    return ms.ToArray();
                });
            }
        }

        public void Dispose() => _zip.Dispose();
    }

    private sealed class DiskIniSource : IRmSource
    {
        private readonly string _iniPath;
        private readonly string _rootDir;
        private readonly string _relIni;

        public string PackageBaseName { get; }

        public DiskIniSource(string iniPath)
        {
            _iniPath = Path.GetFullPath(iniPath);
            string dir = Path.GetDirectoryName(_iniPath) ?? ".";
            _rootDir = FindSkinRootDir(dir);
            _relIni = NormalizePath(Path.GetRelativePath(_rootDir, _iniPath));
            PackageBaseName = Path.GetFileNameWithoutExtension(_iniPath);
        }

        private static string FindSkinRootDir(string startDir)
        {
            var cur = new DirectoryInfo(startDir);
            for (int depth = 0; depth < 4 && cur != null; depth++)
            {
                if (Directory.Exists(Path.Combine(cur.FullName, "@Resources")))
                    return cur.FullName;
                cur = cur.Parent;
            }
            return startDir;
        }

        public IEnumerable<string> EnumerateIniEntries() => [_relIni];

        public string? ReadText(string normalizedPath)
        {
            string full = Path.Combine(_rootDir, normalizedPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) return null;
            return File.ReadAllText(full);
        }

        public IEnumerable<(string FileName, Func<byte[]> ReadBytes)> EnumerateFontEntries()
        {
            string resDir = Path.Combine(_rootDir, "@Resources");
            if (!Directory.Exists(resDir)) yield break;
            foreach (var f in Directory.EnumerateFiles(resDir, "*.*", SearchOption.AllDirectories))
            {
                if (!f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
                    && !f.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
                    continue;
                string path = f;
                yield return (Path.GetFileName(path), () => File.ReadAllBytes(path));
            }
        }

        public void Dispose() { }
    }

    private sealed class IniDoc
    {
        public Dictionary<string, Dictionary<string, string>> Sections { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> SectionOrder { get; } = [];

        public Dictionary<string, string> GetOrCreate(string section)
        {
            if (!Sections.TryGetValue(section, out var map))
            {
                map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Sections[section] = map;
                SectionOrder.Add(section);
            }
            return map;
        }
    }

    private sealed record TimeMeasureInfo(
        string Name,
        string Format,
        bool HasTime,
        bool HasSeconds,
        bool HasAmPm,
        bool Is24h,
        bool HasDay,
        bool HasDate,
        bool HasCharacterSpacingSubstitute);

    private sealed class ParsedClockMeter
    {
        public string Role = ""; // "Time" | "Date" | "Day"
        public string SectionName = "";
        public float ResolvedY;
        public string FontFace = "";
        public int FontSize;
        public bool Bold;
        public string ColorHex = "FFFFFF";
        public int Alpha = 255;
        public string Alignment = "Center";
        public bool Uppercase;
        public bool HasEffect;
        public string EffectColorHex = "000000";
        public int CharSpacing;
        public string TimeStyle = "Plain";
        public string? DateFormat;
        public bool Is24h;
        public bool ShowSeconds;
        public bool ShowAmPm;
        public string RawFormat = "";
    }

    public static RainmeterImportOutcome ImportInteractive(string filePath, FontLibrary? fonts, IWin32Window? owner)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new(null, 0, "Selected file does not exist.");

        try
        {
            bool isZip = filePath.EndsWith(".rmskin", StringComparison.OrdinalIgnoreCase)
                      || filePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

            using IRmSource source = isZip ? new ZipRmSource(filePath) : new DiskIniSource(filePath);
            var candidates = DiscoverClockSkins(source);
            if (candidates.Count == 0)
            {
                return new(null, 0, "No Rainmeter clock skin (Measure=Time + String meters) was found in this package.");
            }

            ImportedRainmeterClock chosen;
            if (candidates.Count == 1)
            {
                chosen = candidates[0];
            }
            else
            {
                using var picker = new RainmeterClockPickerDialog(source.PackageBaseName, candidates);
                if (picker.ShowDialog(owner) != DialogResult.OK || picker.SelectedClock == null)
                    return new(null, 0, null); // User cancelled
                chosen = picker.SelectedClock;
            }

            int extractedFonts = 0;
            if (fonts != null && chosen.RequestedFontFaces.Count > 0)
            {
                extractedFonts = ExtractMatchingClockFonts(source, chosen.RequestedFontFaces, fonts);
                if (extractedFonts > 0)
                    fonts.ReloadLocalFonts();
            }

            return new(chosen, extractedFonts, null);
        }
        catch (Exception ex)
        {
            return new(null, 0, $"Could not parse Rainmeter clock: {ex.Message}");
        }
    }

    private static List<ImportedRainmeterClock> DiscoverClockSkins(IRmSource source)
    {
        var results = new List<(ImportedRainmeterClock Clock, int Score)>();

        foreach (var iniPath in source.EnumerateIniEntries())
        {
            var doc = LoadIniWithIncludes(source, iniPath);
            if (doc == null) continue;

            var parsed = TryExtractClockFromIni(doc, iniPath, source.PackageBaseName, out int score);
            if (parsed != null)
                results.Add((parsed, score));
        }

        return results
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Clock.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(r => r.Clock)
            .ToList();
    }

    private static IniDoc? LoadIniWithIncludes(IRmSource source, string iniPath)
    {
        string? raw = source.ReadText(iniPath);
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string rootConfig = ResolveRootConfigPath(iniPath);
        string resourcesPath = string.IsNullOrEmpty(rootConfig) ? "@Resources/" : $"{rootConfig}/@Resources/";
        var doc = new IniDoc();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ParseInto(source, iniPath, rootConfig, resourcesPath, doc, visited, depth: 0);
        return doc;
    }

    private static void ParseInto(
        IRmSource source,
        string filePath,
        string rootConfig,
        string resourcesPath,
        IniDoc target,
        HashSet<string> visited,
        int depth)
    {
        string norm = NormalizePath(filePath);
        if (depth > 6 || !visited.Add(norm)) return;

        string? content = source.ReadText(norm);
        if (string.IsNullOrWhiteSpace(content)) return;

        string curDir = GetParentDir(norm);
        string? currentSection = null;
        var pendingIncludes = new List<string>();

        using var sr = new StringReader(content);
        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';')) continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length > 2)
            {
                currentSection = trimmed[1..^1].Trim();
                target.GetOrCreate(currentSection);
                continue;
            }

            if (currentSection == null) continue;
            int eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;

            string key = trimmed[..eq].Trim();
            string val = trimmed[(eq + 1)..].Trim();

            if (key.StartsWith("@Include", StringComparison.OrdinalIgnoreCase))
            {
                pendingIncludes.Add(val);
            }
            else
            {
                target.GetOrCreate(currentSection)[key] = val;
            }
        }

        // Resolve @Include directives (relative to current file, #@#, or root config)
        var varsSnapshot = BuildVariablesMap(target, curDir, rootConfig, resourcesPath);
        foreach (var rawInc in pendingIncludes)
        {
            string expanded = ExpandVariables(rawInc, varsSnapshot).Replace('\\', '/').Trim();
            if (string.IsNullOrEmpty(expanded)) continue;

            string candidate = expanded.Contains('/')
                ? (expanded.StartsWith("Skins/", StringComparison.OrdinalIgnoreCase) || source.ReadText(expanded) != null
                    ? expanded
                    : CombineNormalized(curDir, expanded))
                : CombineNormalized(curDir, expanded);

            if (source.ReadText(candidate) != null)
                ParseInto(source, candidate, rootConfig, resourcesPath, target, visited, depth + 1);
            else if (source.ReadText(expanded) != null)
                ParseInto(source, expanded, rootConfig, resourcesPath, target, visited, depth + 1);
        }
    }

    private static ImportedRainmeterClock? TryExtractClockFromIni(
        IniDoc doc,
        string iniPath,
        string packageBaseName,
        out int score)
    {
        score = 0;
        string curDir = GetParentDir(iniPath);
        string rootConfig = ResolveRootConfigPath(iniPath);
        string resourcesPath = string.IsNullOrEmpty(rootConfig) ? "@Resources/" : $"{rootConfig}/@Resources/";
        var vars = BuildVariablesMap(doc, curDir, rootConfig, resourcesPath);

        // 1. Find ONLY Measure=Time sections
        var timeMeasures = new Dictionary<string, TimeMeasureInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var secName in doc.SectionOrder)
        {
            var sec = doc.Sections[secName];
            if (!sec.TryGetValue("Measure", out var mType)) continue;
            if (!ExpandVariables(mType, vars).Equals("Time", StringComparison.OrdinalIgnoreCase)) continue;

            string fmt = sec.TryGetValue("Format", out var rawFmt) ? ExpandVariables(rawFmt, vars) : "%H:%M:%S";
            bool hasSpaceSub = sec.TryGetValue("Substitute", out var subVal)
                && subVal.Contains("\" \"", StringComparison.Ordinal)
                || (subVal != null && Regex.IsMatch(subVal, @"""[A-Za-z]"":""[A-Za-z]\s+"""));
            timeMeasures[secName] = AnalyzeTimeFormat(secName, fmt, hasSpaceSub);
        }

        if (timeMeasures.Count == 0) return null;

        // 2. Walk String meters in section order (so Rainmeter relative Y=r / R resolves accurately)
        var clockMeters = new List<ParsedClockMeter>();
        float lastY = 0f;
        float lastH = 24f;

        foreach (var secName in doc.SectionOrder)
        {
            if (secName.Equals("Rainmeter", StringComparison.OrdinalIgnoreCase)
                || secName.Equals("Metadata", StringComparison.OrdinalIgnoreCase)
                || secName.Equals("Variables", StringComparison.OrdinalIgnoreCase))
                continue;

            var merged = ResolveMeterWithStyles(doc, secName, vars);
            if (!merged.TryGetValue("Meter", out var meterType)
                || !meterType.Equals("String", StringComparison.OrdinalIgnoreCase))
                continue;

            // Update Rainmeter relative Y cursor even for skipped non-clock meters
            float y = ResolvePositionY(merged.GetValueOrDefault("Y"), lastY, lastH);
            int fontSize = Math.Clamp((int)Math.Round(TryEvalDouble(merged.GetValueOrDefault("FontSize"), 18)), 8, 160);
            float estH = Math.Max(fontSize * 1.35f, (float)TryEvalDouble(merged.GetValueOrDefault("H"), fontSize * 1.35f));
            lastY = y;
            lastH = estH;

            if (merged.TryGetValue("Hidden", out var hid) && TryEvalDouble(hid, 0) >= 0.5)
                continue;

            // Collect all Time measures referenced by this String meter
            var boundTimes = FindBoundTimeMeasures(merged, timeMeasures);
            if (boundTimes.Count == 0) continue;

            var parsed = ParseClockMeter(secName, merged, boundTimes, y, fontSize);
            if (parsed != null)
                clockMeters.Add(parsed);
        }

        if (clockMeters.Count == 0) return null;

        var timeMeters = clockMeters.Where(m => m.Role == "Time").ToList();
        var dateMeters = clockMeters.Where(m => m.Role == "Date").ToList();
        var dayMeters = clockMeters.Where(m => m.Role == "Day").ToList();

        bool pathMentionsClock = iniPath.Contains("clock", StringComparison.OrdinalIgnoreCase)
                              || iniPath.Contains("time", StringComparison.OrdinalIgnoreCase)
                              || iniPath.Contains("date", StringComparison.OrdinalIgnoreCase);

        // Require an actual Time meter (or a dedicated clock/date skin with Day+Date)
        if (timeMeters.Count == 0 && !(dayMeters.Count > 0 && dateMeters.Count > 0 && pathMentionsClock))
            return null;

        // 3. Synthesize WonderClockConfig from ONLY the clock meters
        var cfg = new WonderClockConfig
        {
            PresetPlacement = "Center",
            LayerMode = "Desktop Wallpaper",
            LockPosition = true,
            ShowTime = timeMeters.Count > 0,
            ShowDate = dateMeters.Count > 0,
            ShowDay = dayMeters.Count > 0,
            TextGlow = false,
            BackdropStyle = "None"
        };

        var primaryTime = PickDominantMeter(timeMeters);
        var primaryDate = PickDominantMeter(dateMeters);
        var primaryDay = PickDominantMeter(dayMeters);

        // Merge split Hour / Minute / AM-PM meters cleanly
        if (timeMeters.Count > 0)
        {
            cfg.TimeFormat = timeMeters.Any(m => m.Is24h) ? "24h" : "12h";
            cfg.ShowSeconds = timeMeters.Any(m => m.ShowSeconds);
            cfg.ShowAmPm = timeMeters.Any(m => m.ShowAmPm);
            cfg.TimeStyle = timeMeters.Select(m => m.TimeStyle).FirstOrDefault(s => s != "Plain") ?? "Plain";
        }

        if (primaryTime != null)
        {
            if (!string.IsNullOrWhiteSpace(primaryTime.FontFace)) cfg.FontTime = primaryTime.FontFace;
            cfg.SizeTime = Math.Clamp(primaryTime.FontSize, 10, 96);
            cfg.BoldTime = primaryTime.Bold;
            cfg.ColorTime = primaryTime.ColorHex;
        }
        if (primaryDate != null)
        {
            if (!string.IsNullOrWhiteSpace(primaryDate.FontFace)) cfg.FontDate = primaryDate.FontFace;
            cfg.SizeDate = Math.Clamp(primaryDate.FontSize, 10, 44);
            cfg.BoldDate = primaryDate.Bold;
            cfg.ColorDate = primaryDate.ColorHex;
            if (!string.IsNullOrWhiteSpace(primaryDate.DateFormat))
                cfg.DateFormat = primaryDate.DateFormat;
        }
        if (primaryDay != null)
        {
            if (!string.IsNullOrWhiteSpace(primaryDay.FontFace)) cfg.FontDay = primaryDay.FontFace;
            cfg.SizeDay = Math.Clamp(primaryDay.FontSize, 12, 72);
            cfg.BoldDay = primaryDay.Bold;
            cfg.ColorDay = primaryDay.ColorHex;
            cfg.DaySpacing = Math.Clamp(primaryDay.CharSpacing, 0, 6);
        }

        // Fallback shared font/color for hidden lines so toggling them later matches the skin aesthetic
        var fallback = primaryTime ?? primaryDay ?? primaryDate!;
        if (primaryTime == null) { cfg.FontTime = fallback.FontFace is "" ? cfg.FontTime : fallback.FontFace; cfg.ColorTime = fallback.ColorHex; }
        if (primaryDate == null) { cfg.FontDate = fallback.FontFace is "" ? cfg.FontDate : fallback.FontFace; cfg.ColorDate = fallback.ColorHex; }
        if (primaryDay == null) { cfg.FontDay = fallback.FontFace is "" ? cfg.FontDay : fallback.FontFace; cfg.ColorDay = fallback.ColorHex; }

        cfg.Alignment = fallback.Alignment;
        cfg.Uppercase = clockMeters.Any(m => m.Uppercase);
        cfg.Opacity = Math.Clamp((int)Math.Round(clockMeters.Average(m => m.Alpha)), 40, 255);

        // Text shadow / glow
        var effMeter = clockMeters.FirstOrDefault(m => m.HasEffect);
        if (effMeter != null)
        {
            cfg.TextGlow = true;
            cfg.GlowColor = effMeter.EffectColorHex;
        }
        else
        {
            // Keep subtle shadow for readability if colors are bright
            cfg.TextGlow = true;
            cfg.GlowColor = "000000";
        }

        // LineOrder strictly from resolved vertical Y positions!
        var orderedRoles = new List<(string Role, float Y)>();
        if (primaryTime != null) orderedRoles.Add(("Time", primaryTime.ResolvedY));
        if (primaryDate != null) orderedRoles.Add(("Date", primaryDate.ResolvedY));
        if (primaryDay != null) orderedRoles.Add(("Day", primaryDay.ResolvedY));
        orderedRoles.Sort((a, b) => a.Y.CompareTo(b.Y));

        var lineOrder = orderedRoles.Select(r => r.Role).ToList();
        foreach (var r in new[] { "Time", "Date", "Day" })
            if (!lineOrder.Contains(r)) lineOrder.Add(r);
        cfg.LineOrder = [.. lineOrder];

        // Estimate clean line spacing from adjacent vertical gaps
        if (orderedRoles.Count >= 2)
        {
            float firstFontH = (orderedRoles[0].Role == "Time" ? cfg.SizeTime : orderedRoles[0].Role == "Day" ? cfg.SizeDay : cfg.SizeDate) * 1.35f;
            float dy = orderedRoles[1].Y - orderedRoles[0].Y - firstFontH;
            cfg.LineSpacing = Math.Clamp((int)Math.Round(dy), 0, 20);
        }

        // Optional visible SolidColor card background from [Rainmeter]
        if (doc.Sections.TryGetValue("Rainmeter", out var rmSec)
            && rmSec.TryGetValue("BackgroundMode", out var bgMode)
            && ExpandVariables(bgMode, vars).Trim() == "2"
            && rmSec.TryGetValue("SolidColor", out var solidRaw))
        {
            var (hex, alpha) = ParseRainmeterColor(ExpandVariables(solidRaw, vars));
            if (alpha >= 20)
            {
                cfg.BackdropStyle = "Dark Card";
                cfg.BackdropColor = hex;
                cfg.BackdropOpacity = Math.Clamp(alpha, 30, 235);
            }
        }

        string displayName = BuildClockDisplayName(iniPath, packageBaseName);
        cfg.PresetName = displayName;

        var usedFonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in clockMeters)
            if (!string.IsNullOrWhiteSpace(m.FontFace))
                usedFonts.Add(m.FontFace);

        // Score clock completeness so the main clock floats to the top
        score = 10;
        if (cfg.ShowTime) score += 25;
        if (cfg.ShowDate) score += 10;
        if (cfg.ShowDay) score += 10;
        if (pathMentionsClock) score += 20;
        if (iniPath.Contains("variant", StringComparison.OrdinalIgnoreCase)
            || iniPath.Contains("alt", StringComparison.OrdinalIgnoreCase)) score -= 3;
        if (iniPath.Contains("setting", StringComparison.OrdinalIgnoreCase)
            || iniPath.Contains("config", StringComparison.OrdinalIgnoreCase)
            || iniPath.Contains("welcome", StringComparison.OrdinalIgnoreCase)) score -= 40;

        string activeParts = string.Join(" · ", orderedRoles.Select(r => r.Role.ToUpperInvariant()));
        string fontList = usedFonts.Count > 0 ? string.Join(", ", usedFonts.Take(2)) : "Segoe UI";
        string summary = $"{activeParts}  —  {fontList} ({cfg.TimeFormat})";

        return new ImportedRainmeterClock(displayName, iniPath, summary, cfg, usedFonts);
    }

    private static ParsedClockMeter? PickDominantMeter(List<ParsedClockMeter> meters)
    {
        if (meters.Count == 0) return null;
        return meters.OrderByDescending(m => m.FontSize).ThenBy(m => m.ResolvedY).First();
    }

    private static List<TimeMeasureInfo> FindBoundTimeMeasures(
        Dictionary<string, string> meter,
        Dictionary<string, TimeMeasureInfo> timeMeasures)
    {
        var list = new List<TimeMeasureInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            string clean = name.Trim();
            if (timeMeasures.TryGetValue(clean, out var tm) && seen.Add(clean))
                list.Add(tm);
        }

        // MeasureName, MeasureName2, MeasureName3...
        foreach (var kv in meter)
        {
            if (kv.Key.StartsWith("MeasureName", StringComparison.OrdinalIgnoreCase))
                TryAdd(kv.Value);
        }

        // Dynamic section variables inside Text=[MeasureTime]
        if (meter.TryGetValue("Text", out var text))
        {
            foreach (Match m in SectionRefRx.Matches(text))
            {
                string sec = m.Groups[1].Value.Split(':')[0].Trim();
                TryAdd(sec);
            }
        }

        return list;
    }

    private static ParsedClockMeter? ParseClockMeter(
        string sectionName,
        Dictionary<string, string> props,
        List<TimeMeasureInfo> boundTimes,
        float y,
        int fontSize)
    {
        bool anyTime = boundTimes.Any(t => t.HasTime);
        bool anyDate = boundTimes.Any(t => t.HasDate);
        bool anyDay = boundTimes.Any(t => t.HasDay);

        string role;
        if (anyTime) role = "Time";
        else if (anyDate) role = "Date";
        else if (anyDay) role = "Day";
        else return null;

        string fontFace = CleanFontFace(props.GetValueOrDefault("FontFace") ?? "");
        string strStyle = props.GetValueOrDefault("StringStyle") ?? "";
        int weight = (int)Math.Round(TryEvalDouble(props.GetValueOrDefault("FontWeight"), 400));
        bool bold = strStyle.Contains("Bold", StringComparison.OrdinalIgnoreCase) || weight >= 600;

        int charSpacing = boundTimes.Any(t => t.HasCharacterSpacingSubstitute) ? 2 : 0;

        // Inspect Rainmeter InlineSetting keys (Weight, CharacterSpacing, Case, Color, Size, Face)
        foreach (var kv in props)
        {
            if (!kv.Key.StartsWith("InlineSetting", StringComparison.OrdinalIgnoreCase)) continue;
            string v = kv.Value;
            if (v.StartsWith("Weight", StringComparison.OrdinalIgnoreCase))
            {
                var parts = v.Split('|');
                if (parts.Length >= 2 && TryEvalDouble(parts[1], 400) >= 600) bold = true;
            }
            else if (v.StartsWith("CharacterSpacing", StringComparison.OrdinalIgnoreCase))
            {
                var parts = v.Split('|');
                if (parts.Length >= 2)
                {
                    double sp = TryEvalDouble(parts[1], 0);
                    if (sp >= 4) charSpacing = Math.Clamp((int)Math.Round(sp / 4.0), 1, 5);
                }
            }
            else if (v.StartsWith("Face", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(fontFace))
            {
                var parts = v.Split('|');
                if (parts.Length >= 2) fontFace = CleanFontFace(parts[1]);
            }
        }

        // Anurati (iconic Mond Rainmeter font) conventionally uses spaced letters on Day
        if (role == "Day" && charSpacing == 0 && fontFace.Equals("Anurati", StringComparison.OrdinalIgnoreCase))
            charSpacing = 2;

        var (colorHex, alpha) = props.TryGetValue("FontColor", out var rawCol)
            ? ParseRainmeterColor(rawCol)
            : ("FFFFFF", 255);

        string rawAlign = props.GetValueOrDefault("StringAlign") ?? "Left";
        string align = rawAlign.StartsWith("Center", StringComparison.OrdinalIgnoreCase) ? "Center"
            : (rawAlign.StartsWith("Right", StringComparison.OrdinalIgnoreCase) ? "Right" : "Left");

        bool upper = (props.GetValueOrDefault("StringCase") ?? "").Equals("Upper", StringComparison.OrdinalIgnoreCase);

        string effect = props.GetValueOrDefault("StringEffect") ?? "None";
        bool hasEffect = !effect.Equals("None", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(effect);
        var (effHex, _) = props.TryGetValue("FontEffectColor", out var rawEffCol)
            ? ParseRainmeterColor(rawEffCol)
            : ("000000", 255);

        string rawText = props.GetValueOrDefault("Text") ?? "";
        string combinedFmt = string.Join(" ", boundTimes.Select(t => t.Format));
        string timeStyle = role == "Time" ? DetectTimeStyle(rawText, combinedFmt) : "Plain";
        string? dateFmt = role == "Date" ? MapDateFormat(combinedFmt, rawText) : null;

        return new ParsedClockMeter
        {
            Role = role,
            SectionName = sectionName,
            ResolvedY = y,
            FontFace = fontFace,
            FontSize = fontSize,
            Bold = bold,
            ColorHex = colorHex,
            Alpha = alpha,
            Alignment = align,
            Uppercase = upper,
            HasEffect = hasEffect,
            EffectColorHex = effHex,
            CharSpacing = charSpacing,
            TimeStyle = timeStyle,
            DateFormat = dateFmt,
            Is24h = boundTimes.Any(t => t.Is24h),
            ShowSeconds = boundTimes.Any(t => t.HasSeconds),
            ShowAmPm = boundTimes.Any(t => t.HasAmPm),
            RawFormat = combinedFmt
        };
    }

    private static TimeMeasureInfo AnalyzeTimeFormat(string name, string fmt, bool hasSpaceSub)
    {
        bool has24 = fmt.Contains("%H", StringComparison.Ordinal)
                  || fmt.Contains("%#H", StringComparison.Ordinal)
                  || fmt.Contains("%k", StringComparison.Ordinal)
                  || fmt.Contains("%R", StringComparison.Ordinal)
                  || fmt.Contains("%T", StringComparison.Ordinal);
        bool has12 = fmt.Contains("%I", StringComparison.Ordinal)
                  || fmt.Contains("%#I", StringComparison.Ordinal)
                  || fmt.Contains("%l", StringComparison.Ordinal)
                  || fmt.Contains("%r", StringComparison.Ordinal);
        bool hasMin = fmt.Contains("%M", StringComparison.Ordinal) || fmt.Contains("%#M", StringComparison.Ordinal);
        bool hasSec = fmt.Contains("%S", StringComparison.Ordinal) || fmt.Contains("%#S", StringComparison.Ordinal)
                   || fmt.Contains("%T", StringComparison.Ordinal) || fmt.Contains("%r", StringComparison.Ordinal)
                   || fmt.Contains("%X", StringComparison.Ordinal);
        bool hasAmPm = fmt.Contains("%p", StringComparison.OrdinalIgnoreCase) || fmt.Contains("%r", StringComparison.Ordinal);

        bool hasTime = has24 || has12 || hasMin || hasSec || hasAmPm || fmt.Contains("%X", StringComparison.Ordinal);
        bool hasDay = fmt.Contains("%A", StringComparison.Ordinal) || fmt.Contains("%a", StringComparison.Ordinal);
        bool hasDate = fmt.Contains("%d", StringComparison.Ordinal) || fmt.Contains("%#d", StringComparison.Ordinal)
                    || fmt.Contains("%e", StringComparison.Ordinal) || fmt.Contains("%m", StringComparison.Ordinal)
                    || fmt.Contains("%#m", StringComparison.Ordinal) || fmt.Contains("%B", StringComparison.Ordinal)
                    || fmt.Contains("%b", StringComparison.Ordinal) || fmt.Contains("%Y", StringComparison.Ordinal)
                    || fmt.Contains("%y", StringComparison.Ordinal) || fmt.Contains("%x", StringComparison.Ordinal)
                    || fmt.Contains("%D", StringComparison.Ordinal) || fmt.Contains("%F", StringComparison.Ordinal);

        return new TimeMeasureInfo(name, fmt, hasTime, hasSec, hasAmPm, has24 && !has12, hasDay, hasDate, hasSpaceSub);
    }

    private static string DetectTimeStyle(string text, string fmt)
    {
        string probe = !string.IsNullOrWhiteSpace(text) ? text.Trim() : fmt.Trim();
        if (probe.StartsWith("- ") && probe.EndsWith(" -")) return "- Time -";
        if (probe.StartsWith("—") && probe.EndsWith("—")) return "— Time —";
        if (probe.StartsWith('[') && probe.EndsWith(']')) return "[ Time ]";
        if (probe.StartsWith('•') && probe.EndsWith('•')) return "• Time •";
        if (probe.StartsWith('|') && probe.EndsWith('|')) return "| Time |";
        if (probe.StartsWith('<') && probe.EndsWith('>')) return "< Time >";
        if (probe.StartsWith('«') && probe.EndsWith('»')) return "« Time »";
        if (probe.StartsWith("//") && probe.EndsWith("//")) return "// Time //";
        if (probe.StartsWith("::") && probe.EndsWith("::")) return ":: Time ::";
        return "Plain";
    }

    private static string MapDateFormat(string fmt, string text)
    {
        string combined = $"{fmt} {text}";
        bool hasFullDay = combined.Contains("%A", StringComparison.Ordinal);
        bool hasShortDay = combined.Contains("%a", StringComparison.Ordinal);
        bool hasFullMonth = combined.Contains("%B", StringComparison.Ordinal);
        bool hasShortMonth = combined.Contains("%b", StringComparison.Ordinal);
        bool hasNumMonth = combined.Contains("%m", StringComparison.Ordinal) || combined.Contains("%#m", StringComparison.Ordinal);
        bool hasYear = combined.Contains("%Y", StringComparison.Ordinal) || combined.Contains("%y", StringComparison.Ordinal);

        if (hasFullDay && hasFullMonth) return "Wednesday, November 25";
        if (hasFullDay && hasShortMonth) return "Tuesday, Nov 24";
        if (hasShortDay && (hasShortMonth || hasFullMonth)) return "Tue, Nov 24";

        int idxDay = FindFirst(combined, "%d", "%#d", "%e");
        int idxMonth = FindFirst(combined, "%B", "%b", "%m", "%#m");
        int idxYear = FindFirst(combined, "%Y", "%y");

        if (hasFullMonth)
            return (idxDay >= 0 && idxMonth >= 0 && idxDay < idxMonth) ? "24 November, 2026" : "November 24, 2026";
        if (hasShortMonth)
            return (idxDay >= 0 && idxMonth >= 0 && idxDay < idxMonth) ? "24 Nov 2026" : "Nov 24, 2026";

        if (hasNumMonth)
        {
            if (combined.Contains('-')) return "2026-11-24";
            if (combined.Contains('.')) return "24.11.2026";
            if (idxYear >= 0 && idxMonth >= 0 && idxYear < idxMonth) return "2026-11-24";
            if (idxMonth >= 0 && idxDay >= 0 && idxMonth < idxDay) return "11 / 24 / 2026";
            return "24 / 11 / 2026";
        }

        return hasYear ? "November 24, 2026" : "Wednesday, November 25";
    }

    private static int FindFirst(string text, params string[] needles)
    {
        int best = -1;
        foreach (var n in needles)
        {
            int idx = text.IndexOf(n, StringComparison.Ordinal);
            if (idx >= 0 && (best < 0 || idx < best)) best = idx;
        }
        return best;
    }

    private static Dictionary<string, string> ResolveMeterWithStyles(
        IniDoc doc,
        string sectionName,
        Dictionary<string, string> vars)
    {
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!doc.Sections.TryGetValue(sectionName, out var own)) return merged;

        if (own.TryGetValue("MeterStyle", out var styleRaw))
        {
            string expandedStyles = ExpandVariables(styleRaw, vars);
            foreach (var st in expandedStyles.Split(['|', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (doc.Sections.TryGetValue(st, out var styleSec))
                {
                    foreach (var kv in styleSec)
                        merged[kv.Key] = ExpandVariables(kv.Value, vars);
                }
            }
        }

        foreach (var kv in own)
            merged[kv.Key] = ExpandVariables(kv.Value, vars);

        return merged;
    }

    private static Dictionary<string, string> BuildVariablesMap(
        IniDoc doc,
        string currentDir,
        string rootConfig,
        string resourcesPath)
    {
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["@"] = resourcesPath,
            ["CURRENTPATH"] = string.IsNullOrEmpty(currentDir) ? "" : currentDir + "/",
            ["ROOTCONFIGPATH"] = string.IsNullOrEmpty(rootConfig) ? "" : rootConfig + "/",
            ["WORKAREAWIDTH"] = (Screen.PrimaryScreen?.WorkingArea.Width ?? 1920).ToString(CultureInfo.InvariantCulture),
            ["WORKAREAHEIGHT"] = (Screen.PrimaryScreen?.WorkingArea.Height ?? 1080).ToString(CultureInfo.InvariantCulture),
            ["SCREENAREAWIDTH"] = (Screen.PrimaryScreen?.Bounds.Width ?? 1920).ToString(CultureInfo.InvariantCulture),
            ["SCREENAREAHEIGHT"] = (Screen.PrimaryScreen?.Bounds.Height ?? 1080).ToString(CultureInfo.InvariantCulture)
        };

        if (doc.Sections.TryGetValue("Variables", out var varSec))
        {
            foreach (var kv in varSec)
                vars[kv.Key] = kv.Value;
        }
        return vars;
    }

    private static string ExpandVariables(string input, Dictionary<string, string> vars)
    {
        if (string.IsNullOrEmpty(input) || !input.Contains('#')) return input;
        string current = input;
        for (int pass = 0; pass < 4; pass++)
        {
            bool changed = false;
            string next = VarRefRx.Replace(current, m =>
            {
                string key = m.Groups[1].Value;
                if (vars.TryGetValue(key, out var replacement))
                {
                    changed = true;
                    return replacement;
                }
                return m.Value;
            });
            current = next;
            if (!changed) break;
        }
        return current;
    }

    private static float ResolvePositionY(string? rawY, float lastY, float lastH)
    {
        if (string.IsNullOrWhiteSpace(rawY)) return lastY;
        string s = rawY.Trim();
        if (s.EndsWith('R'))
            return lastY + lastH + (float)TryEvalDouble(s[..^1], 0);
        if (s.EndsWith('r'))
            return lastY + (float)TryEvalDouble(s[..^1], 0);
        return (float)TryEvalDouble(s, lastY);
    }

    private static double TryEvalDouble(string? raw, double fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string s = raw.Trim();
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double direct))
            return direct;

        if (!SafeMathRx.IsMatch(s)) return fallback;
        try
        {
            int pos = 0;
            double val = ParseExpr(s, ref pos);
            return double.IsFinite(val) ? val : fallback;
        }
        catch { return fallback; }
    }

    private static double ParseExpr(string s, ref int pos)
    {
        double left = ParseTerm(s, ref pos);
        while (pos < s.Length)
        {
            SkipWs(s, ref pos);
            if (pos >= s.Length) break;
            char op = s[pos];
            if (op is '+' or '-')
            {
                pos++;
                double right = ParseTerm(s, ref pos);
                left = op == '+' ? left + right : left - right;
            }
            else break;
        }
        return left;
    }

    private static double ParseTerm(string s, ref int pos)
    {
        double left = ParseFactor(s, ref pos);
        while (pos < s.Length)
        {
            SkipWs(s, ref pos);
            if (pos >= s.Length) break;
            char op = s[pos];
            if (op is '*' or '/')
            {
                pos++;
                double right = ParseFactor(s, ref pos);
                left = op == '*' ? left * right : (Math.Abs(right) > 1e-9 ? left / right : left);
            }
            else break;
        }
        return left;
    }

    private static double ParseFactor(string s, ref int pos)
    {
        SkipWs(s, ref pos);
        if (pos >= s.Length) return 0;
        if (s[pos] == '+') { pos++; return ParseFactor(s, ref pos); }
        if (s[pos] == '-') { pos++; return -ParseFactor(s, ref pos); }
        if (s[pos] == '(')
        {
            pos++;
            double v = ParseExpr(s, ref pos);
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == ')') pos++;
            return v;
        }
        int start = pos;
        while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.')) pos++;
        return double.TryParse(s[start..pos], NumberStyles.Float, CultureInfo.InvariantCulture, out double num) ? num : 0;
    }

    private static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
    }

    private static (string Hex, int Alpha) ParseRainmeterColor(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return ("FFFFFF", 255);
        string s = raw.Trim();

        if (s.Contains(','))
        {
            var parts = s.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length >= 3)
            {
                int r = Math.Clamp((int)Math.Round(TryEvalDouble(parts[0], 255)), 0, 255);
                int g = Math.Clamp((int)Math.Round(TryEvalDouble(parts[1], 255)), 0, 255);
                int b = Math.Clamp((int)Math.Round(TryEvalDouble(parts[2], 255)), 0, 255);
                int a = parts.Length >= 4 ? Math.Clamp((int)Math.Round(TryEvalDouble(parts[3], 255)), 0, 255) : 255;
                return ($"{r:X2}{g:X2}{b:X2}", a);
            }
        }

        string hex = s.TrimStart('#');
        if (hex.Length == 8
            && byte.TryParse(hex[..2], NumberStyles.HexNumber, null, out byte hr)
            && byte.TryParse(hex[2..4], NumberStyles.HexNumber, null, out byte hg)
            && byte.TryParse(hex[4..6], NumberStyles.HexNumber, null, out byte hb)
            && byte.TryParse(hex[6..8], NumberStyles.HexNumber, null, out byte ha))
        {
            return ($"{hr:X2}{hg:X2}{hb:X2}", ha);
        }
        if (hex.Length == 6
            && byte.TryParse(hex[..2], NumberStyles.HexNumber, null, out hr)
            && byte.TryParse(hex[2..4], NumberStyles.HexNumber, null, out hg)
            && byte.TryParse(hex[4..6], NumberStyles.HexNumber, null, out hb))
        {
            return ($"{hr:X2}{hg:X2}{hb:X2}", 255);
        }

        return ("FFFFFF", 255);
    }

    private static string CleanFontFace(string raw)
    {
        string s = raw.Trim().Trim('"', '\'');
        if (s.Contains('#')) return "";
        return s;
    }

    /// <summary>
    /// Extracts ONLY font files from the Rainmeter package whose family name matches one of
    /// the clock's FontFaces (leaving every other package asset and unused font untouched).
    /// </summary>
    private static int ExtractMatchingClockFonts(IRmSource source, HashSet<string> requestedFaces, FontLibrary fonts)
    {
        int copied = 0;
        var normRequested = requestedFaces
            .Select(NormalizeFontKey)
            .Where(k => k.Length >= 2)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (fileName, readBytes) in source.EnumerateFontEntries())
        {
            try
            {
                byte[] data = readBytes();
                if (data.Length < 1024) continue;

                string? embeddedFamily = TryInspectFontFamilyName(data);
                string fileKey = NormalizeFontKey(Path.GetFileNameWithoutExtension(fileName));

                bool matches = false;
                if (!string.IsNullOrWhiteSpace(embeddedFamily))
                {
                    string famKey = NormalizeFontKey(embeddedFamily);
                    matches = requestedFaces.Contains(embeddedFamily)
                           || normRequested.Any(req => famKey.Equals(req, StringComparison.OrdinalIgnoreCase)
                                                    || famKey.StartsWith(req, StringComparison.OrdinalIgnoreCase)
                                                    || req.StartsWith(famKey, StringComparison.OrdinalIgnoreCase));
                }
                if (!matches && fileKey.Length >= 3)
                {
                    matches = normRequested.Any(req => fileKey.Contains(req, StringComparison.OrdinalIgnoreCase)
                                                    || req.Contains(fileKey, StringComparison.OrdinalIgnoreCase));
                }

                if (!matches) continue;

                string dest = Path.Combine(fonts.FontsDirectory, Path.GetFileName(fileName));
                File.WriteAllBytes(dest, data);
                copied++;
            }
            catch { }
        }
        return copied;
    }

    private static string? TryInspectFontFamilyName(byte[] fontBytes)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            ptr = Marshal.AllocCoTaskMem(fontBytes.Length);
            Marshal.Copy(fontBytes, 0, ptr, fontBytes.Length);
            using var pfc = new PrivateFontCollection();
            pfc.AddMemoryFont(ptr, fontBytes.Length);
            return pfc.Families.Length > 0 ? pfc.Families[0].Name : null;
        }
        catch { return null; }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
        }
    }

    private static string NormalizeFontKey(string s) =>
        string.Concat(s.Where(char.IsLetterOrDigit));

    private static string BuildClockDisplayName(string iniPath, string packageBaseName)
    {
        string file = Path.GetFileNameWithoutExtension(iniPath);
        string[] segs = NormalizePath(iniPath).Split('/', StringSplitOptions.RemoveEmptyEntries);
        string root = segs.Length >= 2 && segs[0].Equals("Skins", StringComparison.OrdinalIgnoreCase)
            ? segs[1]
            : packageBaseName;

        string cleanRoot = CleanName(root);
        string cleanFile = CleanName(file);
        if (cleanFile.Equals(cleanRoot, StringComparison.OrdinalIgnoreCase)
            || cleanFile.Equals("Clock", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(cleanRoot) ? "Rainmeter Clock" : $"{cleanRoot} (RM)";

        return $"{cleanRoot} - {cleanFile}";
    }

    private static string CleanName(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            s = s.Replace(c, ' ');
        return Regex.Replace(s.Trim(), @"\s+", " ");
    }

    private static string NormalizePath(string p) => p.Replace('\\', '/').TrimStart('/');

    private static string GetParentDir(string normalizedPath)
    {
        int slash = normalizedPath.LastIndexOf('/');
        return slash > 0 ? normalizedPath[..slash] : "";
    }

    private static string ResolveRootConfigPath(string normalizedIniPath)
    {
        string[] segs = normalizedIniPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length >= 2 && segs[0].Equals("Skins", StringComparison.OrdinalIgnoreCase))
            return $"{segs[0]}/{segs[1]}";
        return "";
    }

    private static string CombineNormalized(string baseDir, string rel)
    {
        string combined = string.IsNullOrEmpty(baseDir) ? rel : $"{baseDir}/{rel}";
        var stack = new List<string>();
        foreach (var part in combined.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == ".." && stack.Count > 0) stack.RemoveAt(stack.Count - 1);
            else if (part != "..") stack.Add(part);
        }
        return string.Join('/', stack);
    }
}

/// <summary>
/// Precision Matte picker shown only when a Rainmeter .rmskin package contains multiple clock .ini variants.
/// Lists ONLY the detected clock skins (every other widget in the package is excluded).
/// </summary>
internal sealed class RainmeterClockPickerDialog : Form
{
    public ImportedRainmeterClock? SelectedClock { get; private set; }

    public RainmeterClockPickerDialog(string packageName, List<ImportedRainmeterClock> clocks)
    {
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(480, Math.Clamp(150 + clocks.Count * 66, 240, 480));
        BackColor = WonderTheme.Canvas;
        ForeColor = WonderTheme.TextPrimary;
        DoubleBuffered = true;
        KeyPreview = true;
        Text = "Select Rainmeter Clock";

        var header = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = WonderTheme.Surface1 };
        header.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                Win32.ReleaseCapture();
                Win32.SendMessage(Handle, Win32.WM_NCLBUTTONDOWN, (IntPtr)Win32.HTCAPTION, IntPtr.Zero);
            }
        };
        header.Paint += (_, e) =>
        {
            WonderTheme.SetupGfx(e.Graphics);
            using var brPri = new SolidBrush(WonderTheme.TextPrimary);
            using var brMeta = new SolidBrush(WonderTheme.TextMetadata);
            e.Graphics.DrawString($"Import Clock from {packageName}", WonderTheme.FontSection, brPri, 16, 10);
            e.Graphics.DrawString($"{clocks.Count} CLOCK SKIN{(clocks.Count == 1 ? "" : "S")} DETECTED (OTHER WIDGETS IGNORED)", WonderTheme.FontMicro, brMeta, 16, 33);
            using var div = new Pen(WonderTheme.BorderDefault, 1f);
            e.Graphics.DrawLine(div, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var btnClose = new WonderButton("✕", 32, 28, danger: true) { Location = new Point(Width - 46, 14), BackColor = WonderTheme.Surface1 };
        btnClose.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        header.Controls.Add(btnClose);

        var scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 12, 10, 12), BackColor = WonderTheme.Canvas };
        body.Controls.Add(scroll);

        var rows = new List<Control>(clocks.Count);
        const int rw = 440;
        foreach (var item in clocks)
        {
            var captured = item;
            var card = new Panel { Size = new Size(rw, 58), BackColor = WonderTheme.Canvas };
            card.Paint += (_, e) =>
            {
                WonderTheme.SetupGfx(e.Graphics);
                var r = new RectangleF(0.5f, 0.5f, card.Width - 1.5f, card.Height - 1.5f);
                using var p = WonderTheme.RoundRect(r, WonderTheme.RadiusCard);
                using var bg = new SolidBrush(WonderTheme.Surface1);
                using var bd = new Pen(WonderTheme.BorderDefault, 1f);
                e.Graphics.FillPath(bg, p);
                e.Graphics.DrawPath(bd, p);
            };

            card.Controls.Add(new Label
            {
                Text = captured.DisplayName,
                Location = new Point(14, 10),
                Size = new Size(rw - 118, 20),
                ForeColor = WonderTheme.TextPrimary,
                BackColor = WonderTheme.Surface1,
                Font = WonderTheme.FontSection
            });
            card.Controls.Add(new Label
            {
                Text = captured.Summary,
                Location = new Point(14, 32),
                Size = new Size(rw - 118, 18),
                ForeColor = WonderTheme.TextSecondary,
                BackColor = WonderTheme.Surface1,
                Font = WonderTheme.FontMicro
            });

            var btnAdd = new WonderButton("Import", 84, 30, primary: true)
            {
                Location = new Point(rw - 96, 14),
                BackColor = WonderTheme.Surface1
            };
            btnAdd.Click += (_, _) =>
            {
                SelectedClock = captured;
                DialogResult = DialogResult.OK;
                Close();
            };
            card.Controls.Add(btnAdd);
            rows.Add(card);
        }

        scroll.SetContent(rows, gap: 8);
        Controls.Add(body);
        Controls.Add(header);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.EnableRoundedDarkFrame(Handle);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        base.OnKeyDown(e);
    }
}
