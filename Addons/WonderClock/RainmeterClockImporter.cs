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
    HashSet<string> RequestedFontFaces,
    List<(string SourceRelativePath, string DestFileName)> RequestedImages);

internal sealed record RainmeterImportOutcome(
    ImportedRainmeterClock? Selected,
    int ExtractedFontCount,
    string? ErrorMessage);

/// <summary>
/// Parses Rainmeter skin packages (.rmskin ZIP archives) and standalone .ini skins,
/// extracting ONLY the clock skin into a verbatim RainmeterClockSpec (+ matching clock fonts &amp; clock images)
/// while leaving every other widget, skin, plugin, script, and non-clock asset in the package untouched.
/// </summary>
internal static class RainmeterClockImporter
{
    private static readonly Regex VarRefRx = new(@"#([^#\r\n]+)#", RegexOptions.Compiled);
    private static readonly Regex SectionRefRx = new(@"\[([^\[\]\r\n]+)\]", RegexOptions.Compiled);
    private static readonly Regex SafeMathRx = new(@"^[0-9\.\+\-\*/\(\)\s]+$", RegexOptions.Compiled);
    private static readonly Regex SubPairRx = new(@"""((?:""""|[^""])*)""\s*:\s*""((?:""""|[^""])*)""", RegexOptions.Compiled);

    private interface IRmSource : IDisposable
    {
        string PackageBaseName { get; }
        IEnumerable<string> EnumerateIniEntries();
        string? ReadText(string normalizedPath);
        byte[]? ReadBytes(string normalizedPath);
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
                _entries.TryAdd(NormalizePath(e.FullName), e);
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

        public byte[]? ReadBytes(string normalizedPath)
        {
            if (!_entries.TryGetValue(NormalizePath(normalizedPath), out var entry)) return null;
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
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
            return File.Exists(full) ? File.ReadAllText(full) : null;
        }

        public byte[]? ReadBytes(string normalizedPath)
        {
            string full = Path.Combine(_rootDir, normalizedPath.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(full) ? File.ReadAllBytes(full) : null;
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

    public static RainmeterImportOutcome ImportInteractive(string filePath, FontLibrary? fonts, string presetsDir, IWin32Window? owner)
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
                return new(null, 0, "No Rainmeter clock skin (Measure=Time + String meters) was found in this package.");

            ImportedRainmeterClock chosen;
            if (candidates.Count == 1)
            {
                chosen = candidates[0];
            }
            else
            {
                using var picker = new RainmeterClockPickerDialog(source.PackageBaseName, candidates);
                if (picker.ShowDialog(owner) != DialogResult.OK || picker.SelectedClock == null)
                    return new(null, 0, null);
                chosen = picker.SelectedClock;
            }

            // Extract ONLY fonts actually used by this clock skin
            int extractedFonts = 0;
            if (fonts != null && chosen.RequestedFontFaces.Count > 0)
            {
                extractedFonts = ExtractMatchingClockFonts(source, chosen.RequestedFontFaces, fonts);
                if (extractedFonts > 0)
                    fonts.ReloadLocalFonts();
            }

            // Extract ONLY image files directly referenced by this clock skin (if any)
            if (chosen.RequestedImages.Count > 0 && chosen.Config.RainmeterSkin != null)
            {
                string assetFolder = chosen.Config.RainmeterSkin.AssetFolder;
                string assetDir = Path.Combine(presetsDir, "RainmeterAssets", assetFolder);
                Directory.CreateDirectory(assetDir);
                foreach (var (srcPath, destName) in chosen.RequestedImages)
                {
                    try
                    {
                        byte[]? bytes = source.ReadBytes(srcPath);
                        if (bytes is { Length: > 0 })
                            File.WriteAllBytes(Path.Combine(assetDir, destName), bytes);
                    }
                    catch { }
                }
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

            var parsed = TryExtractClockFromIni(source, doc, iniPath, source.PackageBaseName, out int score);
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
                pendingIncludes.Add(val);
            else
                target.GetOrCreate(currentSection)[key] = val;
        }

        var varsSnapshot = BuildVariablesMap(target, curDir, rootConfig, resourcesPath);
        foreach (var rawInc in pendingIncludes)
        {
            string expanded = ExpandVariables(rawInc, varsSnapshot).Replace('\\', '/').Trim();
            if (string.IsNullOrEmpty(expanded)) continue;

            string candidate = expanded.StartsWith("Skins/", StringComparison.OrdinalIgnoreCase) || source.ReadText(expanded) != null
                ? expanded
                : CombineNormalized(curDir, expanded);

            if (source.ReadText(candidate) != null)
                ParseInto(source, candidate, rootConfig, resourcesPath, target, visited, depth + 1);
            else if (source.ReadText(expanded) != null)
                ParseInto(source, expanded, rootConfig, resourcesPath, target, visited, depth + 1);
        }
    }

    private static ImportedRainmeterClock? TryExtractClockFromIni(
        IRmSource source,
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

        // 1. Classify ALL Measure sections: keep Time measures & String measures, track non-clock measures to exclude
        var validMeasures = new Dictionary<string, RmMeasureSpec>(StringComparer.OrdinalIgnoreCase);
        var timeMeasureNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nonClockMeasureNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasSeconds = false;
        bool hasClockTimeToken = false;

        foreach (var secName in doc.SectionOrder)
        {
            var sec = doc.Sections[secName];
            if (!sec.TryGetValue("Measure", out var mTypeRaw)) continue;
            string mType = ExpandVariables(mTypeRaw, vars).Trim();

            if (mType.Equals("Time", StringComparison.OrdinalIgnoreCase))
            {
                string fmt = sec.TryGetValue("Format", out var rawFmt) ? StripOuterQuotes(ExpandVariables(rawFmt, vars)) : "%H:%M:%S";
                if (fmt.Contains("%S", StringComparison.Ordinal) || fmt.Contains("%#S", StringComparison.Ordinal)
                    || fmt.Contains("%T", StringComparison.Ordinal) || fmt.Contains("%r", StringComparison.Ordinal)
                    || fmt.Contains("%X", StringComparison.Ordinal))
                    hasSeconds = true;

                if (fmt.Contains("%H", StringComparison.Ordinal) || fmt.Contains("%I", StringComparison.Ordinal)
                    || fmt.Contains("%#I", StringComparison.Ordinal) || fmt.Contains("%#H", StringComparison.Ordinal)
                    || fmt.Contains("%M", StringComparison.Ordinal) || fmt.Contains("%R", StringComparison.Ordinal)
                    || fmt.Contains("%T", StringComparison.Ordinal) || fmt.Contains("%r", StringComparison.Ordinal)
                    || fmt.Contains("%X", StringComparison.Ordinal))
                    hasClockTimeToken = true;

                var spec = new RmMeasureSpec
                {
                    Name = secName,
                    Kind = "Time",
                    Format = fmt,
                    RegExpSubstitute = sec.TryGetValue("RegExpSubstitute", out var rxSub) && TryEvalDoublePublic(ExpandVariables(rxSub, vars), 0) >= 0.5,
                    Substitutes = sec.TryGetValue("Substitute", out var subRaw) ? ParseSubstitutes(ExpandVariables(subRaw, vars)) : []
                };
                validMeasures[secName] = spec;
                timeMeasureNames.Add(secName);
            }
            else if (mType.Equals("String", StringComparison.OrdinalIgnoreCase))
            {
                string st = sec.TryGetValue("String", out var rawSt) ? ExpandVariables(rawSt, vars) : "";
                validMeasures[secName] = new RmMeasureSpec
                {
                    Name = secName,
                    Kind = "String",
                    StaticText = st,
                    RegExpSubstitute = sec.TryGetValue("RegExpSubstitute", out var rxSub) && TryEvalDoublePublic(ExpandVariables(rxSub, vars), 0) >= 0.5,
                    Substitutes = sec.TryGetValue("Substitute", out var subRaw) ? ParseSubstitutes(ExpandVariables(subRaw, vars)) : []
                };
            }
            else
            {
                nonClockMeasureNames.Add(secName);
            }
        }

        if (timeMeasureNames.Count == 0) return null;

        // 1b. Detect meters hidden via [Rainmeter] OnRefreshAction or hover-toggle MouseOverAction / MouseLeaveAction
        var hiddenMeters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hiddenGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScanHideActions(string? actionText)
        {
            if (string.IsNullOrWhiteSpace(actionText)) return;
            foreach (Match hm in Regex.Matches(actionText, @"\[!HideMeter\s+""?([^\""\]\s]+)""?\s*\]", RegexOptions.IgnoreCase))
                hiddenMeters.Add(hm.Groups[1].Value.Trim());
            foreach (Match hg in Regex.Matches(actionText, @"\[!HideMeterGroup\s+""?([^\""\]\s]+)""?\s*\]", RegexOptions.IgnoreCase))
                hiddenGroups.Add(hg.Groups[1].Value.Trim());
            foreach (Match sm in Regex.Matches(actionText, @"\[!ShowMeter\s+""?([^\""\]\s]+)""?\s*\]", RegexOptions.IgnoreCase))
                hiddenMeters.Remove(sm.Groups[1].Value.Trim());
        }

        if (doc.Sections.TryGetValue("Rainmeter", out var rmHeaderSec))
        {
            if (rmHeaderSec.TryGetValue("OnRefreshAction", out var ora))
                ScanHideActions(ExpandVariables(ora, vars));
            if (rmHeaderSec.TryGetValue("MouseLeaveAction", out var mla))
                ScanHideActions(ExpandVariables(mla, vars));
        }

        // Also scan meter-level MouseLeaveAction (restores default visibility -> anything it hides is hover-only!)
        foreach (var secName in doc.SectionOrder)
        {
            var sec = doc.Sections[secName];
            if (sec.TryGetValue("MouseLeaveAction", out var mla))
                ScanHideActions(ExpandVariables(mla, vars));
        }

        // Also evaluate simple static Measure=Calc / IfCondition / IfTrueAction / IfFalseAction hide directives
        foreach (var secName in doc.SectionOrder)
        {
            var sec = doc.Sections[secName];
            if (!sec.TryGetValue("IfCondition", out var condRaw)) continue;
            string cond = ExpandVariables(condRaw, vars).Trim();
            if (TryEvalSimpleCondition(cond, out bool condResult))
            {
                if (condResult && sec.TryGetValue("IfTrueAction", out var ta))
                    ScanHideActions(ExpandVariables(ta, vars));
                else if (!condResult && sec.TryGetValue("IfFalseAction", out var fa))
                    ScanHideActions(ExpandVariables(fa, vars));
            }
        }

        // 2. Collect ALL clock meters in exact .ini Z-order (excluding hidden meters & meters bound to non-clock measures)
        var displayName = BuildClockDisplayName(iniPath, packageBaseName);
        string assetFolder = SanitizeFolderName(displayName);
        var meters = new List<RmMeterSpec>();
        var usedFonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var requestedImages = new List<(string SourcePath, string DestFileName)>();
        int boundTimeMeterCount = 0;

        foreach (var secName in doc.SectionOrder)
        {
            if (secName.Equals("Rainmeter", StringComparison.OrdinalIgnoreCase)
                || secName.Equals("Metadata", StringComparison.OrdinalIgnoreCase)
                || secName.Equals("Variables", StringComparison.OrdinalIgnoreCase))
                continue;

            var merged = ResolveMeterWithStyles(doc, secName, vars);
            if (!merged.TryGetValue("Meter", out var meterTypeRaw)) continue;
            string meterType = meterTypeRaw.Trim();

            if (merged.TryGetValue("Hidden", out var hid) && TryEvalDoublePublic(hid, 0) >= 0.5)
                continue;
            if (hiddenMeters.Contains(secName))
                continue;
            if (merged.TryGetValue("Group", out var grpRaw)
                && grpRaw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Any(g => hiddenGroups.Contains(g)))
                continue;

            // Skip any meter referencing a non-clock measure (CPU, RAM, Weather, Media, Plugin, etc.)
            var referencedMeasures = ExtractReferencedMeasures(merged);
            if (referencedMeasures.Any(rm => nonClockMeasureNames.Contains(rm)))
                continue;

            if (meterType.Equals("String", StringComparison.OrdinalIgnoreCase))
            {
                bool bindsTime = referencedMeasures.Any(rm => timeMeasureNames.Contains(rm));
                string rawText = merged.GetValueOrDefault("Text") ?? "";
                bool hasStaticText = !string.IsNullOrWhiteSpace(rawText) && !SectionRefRx.IsMatch(rawText);

                // Keep clock-bound strings AND short decorative static separators/labels inside clock skins
                if (!bindsTime && !(hasStaticText && rawText.Length <= 24))
                    continue;

                if (bindsTime) boundTimeMeterCount++;

                var mSpec = BuildStringMeterSpec(secName, merged);
                meters.Add(mSpec);
                if (!string.IsNullOrWhiteSpace(mSpec.FontFace))
                    usedFonts.Add(mSpec.FontFace);
                foreach (var ins in mSpec.InlineSettings)
                {
                    if (ins.Setting.StartsWith("Face", StringComparison.OrdinalIgnoreCase))
                    {
                        var p = ins.Setting.Split('|', StringSplitOptions.TrimEntries);
                        if (p.Length >= 2 && !string.IsNullOrWhiteSpace(p[1]))
                            usedFonts.Add(p[1].Trim('"', '\''));
                    }
                }
            }
            else if (meterType.Equals("Shape", StringComparison.OrdinalIgnoreCase))
            {
                var shSpec = BuildShapeMeterSpec(secName, merged);
                if (shSpec != null) meters.Add(shSpec);
            }
            else if (meterType.Equals("Image", StringComparison.OrdinalIgnoreCase))
            {
                var imgSpec = BuildImageMeterSpec(secName, merged, curDir, source, requestedImages);
                if (imgSpec != null) meters.Add(imgSpec);
            }
        }

        if (boundTimeMeterCount == 0) return null;

        bool pathMentionsClock = iniPath.Contains("clock", StringComparison.OrdinalIgnoreCase)
                              || iniPath.Contains("time", StringComparison.OrdinalIgnoreCase)
                              || iniPath.Contains("date", StringComparison.OrdinalIgnoreCase);

        if (!hasClockTimeToken && !pathMentionsClock)
            return null;

        // 3. Build verbatim RainmeterClockSpec
        var rmSpec = new RainmeterClockSpec
        {
            SkinName = displayName,
            SourceIni = iniPath,
            AssetFolder = requestedImages.Count > 0 ? assetFolder : "",
            HasSeconds = hasSeconds,
            Measures = [.. validMeasures.Values],
            Meters = meters
        };

        if (doc.Sections.TryGetValue("Rainmeter", out var rmSec)
            && rmSec.TryGetValue("BackgroundMode", out var bgMode)
            && ExpandVariables(bgMode, vars).Trim() == "2"
            && rmSec.TryGetValue("SolidColor", out var solidRaw))
        {
            var (hex, alpha) = ParseColorPublic(ExpandVariables(solidRaw, vars));
            if (alpha > 1)
            {
                rmSpec.BackgroundColorHex = hex;
                rmSpec.BackgroundAlpha = alpha;
            }
        }

        var cfg = new WonderClockConfig
        {
            PresetName = displayName,
            PresetPlacement = "Center",
            LayerMode = "Desktop Wallpaper",
            LockPosition = true,
            Scale = 1.00f,
            Opacity = 255,
            ShowSeconds = hasSeconds,
            RainmeterSkin = rmSpec
        };

        score = 10 + boundTimeMeterCount * 12;
        if (hasClockTimeToken) score += 25;
        if (pathMentionsClock) score += 20;
        if (iniPath.Contains("setting", StringComparison.OrdinalIgnoreCase)
            || iniPath.Contains("config", StringComparison.OrdinalIgnoreCase)
            || iniPath.Contains("welcome", StringComparison.OrdinalIgnoreCase))
            score -= 50;

        string fontSummary = usedFonts.Count > 0 ? string.Join(", ", usedFonts.Take(3)) : "Segoe UI";
        string summary = $"{meters.Count} meter{(meters.Count == 1 ? "" : "s")}  —  {fontSummary}";
        return new ImportedRainmeterClock(displayName, iniPath, summary, cfg, usedFonts, requestedImages);
    }

    private static RmMeterSpec BuildStringMeterSpec(string name, Dictionary<string, string> p)
    {
        var (fgHex, fgAlpha) = p.TryGetValue("FontColor", out var fc) ? ParseColorPublic(fc) : ("FFFFFF", 255);
        var (effHex, effAlpha) = p.TryGetValue("FontEffectColor", out var fec) ? ParseColorPublic(fec) : ("000000", 180);
        var (solHex, solAlpha) = p.TryGetValue("SolidColor", out var sc) ? ParseColorPublic(sc) : ("000000", 0);
        var (padL, padT, padR, padB) = ParsePadding(p.GetValueOrDefault("Padding"));

        // Collect MeasureName, MeasureName2, MeasureName3... in exact Rainmeter index order!
        var mNames = new List<(int Idx, string Val)>();
        foreach (var kv in p)
        {
            if (kv.Key.Equals("MeasureName", StringComparison.OrdinalIgnoreCase))
                mNames.Add((1, kv.Value.Trim()));
            else if (kv.Key.StartsWith("MeasureName", StringComparison.OrdinalIgnoreCase)
                     && int.TryParse(kv.Key["MeasureName".Length..], out int mIdx))
                mNames.Add((mIdx, kv.Value.Trim()));
        }
        mNames.Sort((a, b) => a.Idx.CompareTo(b.Idx));

        // Collect InlineSetting / InlineSettingN paired with InlinePattern / InlinePatternN!
        var inlineSettings = new List<(int Idx, RmInlineSetting Item)>();
        foreach (var kv in p)
        {
            if (!kv.Key.StartsWith("InlineSetting", StringComparison.OrdinalIgnoreCase)) continue;
            string suffix = kv.Key["InlineSetting".Length..];
            int idx = string.IsNullOrEmpty(suffix) ? 1 : (int.TryParse(suffix, out int n) ? n : 99);
            string patternKey = "InlinePattern" + suffix;
            string pattern = p.GetValueOrDefault(patternKey) ?? "";
            inlineSettings.Add((idx, new RmInlineSetting { Setting = kv.Value.Trim(), Pattern = pattern.Trim() }));
        }
        inlineSettings.Sort((a, b) => a.Idx.CompareTo(b.Idx));

        return new RmMeterSpec
        {
            Name = name,
            Kind = "String",
            RawX = p.GetValueOrDefault("X") ?? "0",
            RawY = p.GetValueOrDefault("Y") ?? "0",
            W = (float)TryEvalDoublePublic(p.GetValueOrDefault("W"), 0),
            H = (float)TryEvalDoublePublic(p.GetValueOrDefault("H"), 0),
            PaddingL = padL, PaddingT = padT, PaddingR = padR, PaddingB = padB,
            SolidColorHex = solHex, SolidColorAlpha = solAlpha,
            AngleRad = (float)TryEvalDoublePublic(p.GetValueOrDefault("Angle"), 0),
            MeasureNames = [.. mNames.Select(x => x.Val)],
            Text = StripOuterQuotes(p.GetValueOrDefault("Text") ?? ""),
            Prefix = StripOuterQuotes(p.GetValueOrDefault("Prefix") ?? ""),
            Postfix = StripOuterQuotes(p.GetValueOrDefault("Postfix") ?? ""),
            FontFace = CleanFontFace(p.GetValueOrDefault("FontFace") ?? "Segoe UI"),
            FontSize = Math.Clamp((float)TryEvalDoublePublic(p.GetValueOrDefault("FontSize"), 16), 6f, 240f),
            FontWeight = (int)Math.Round(TryEvalDoublePublic(p.GetValueOrDefault("FontWeight"), 400)),
            StringStyle = p.GetValueOrDefault("StringStyle") ?? "Normal",
            StringAlign = p.GetValueOrDefault("StringAlign") ?? "LeftTop",
            StringCase = p.GetValueOrDefault("StringCase") ?? "None",
            FontColorHex = fgHex, FontColorAlpha = fgAlpha,
            StringEffect = p.GetValueOrDefault("StringEffect") ?? "None",
            EffectColorHex = effHex, EffectColorAlpha = effAlpha,
            InlineSettings = [.. inlineSettings.Select(x => x.Item)]
        };
    }

    private static RmMeterSpec? BuildShapeMeterSpec(string name, Dictionary<string, string> p)
    {
        var shapes = new List<(int Idx, RmShapeSpec Spec)>();
        foreach (var kv in p)
        {
            if (!kv.Key.StartsWith("Shape", StringComparison.OrdinalIgnoreCase)) continue;
            string suffix = kv.Key["Shape".Length..];
            if (suffix.Length > 0 && !int.TryParse(suffix, out _)) continue;
            int idx = string.IsNullOrEmpty(suffix) ? 1 : int.Parse(suffix);

            var parsed = ParseShapeDefinition(kv.Value, p);
            if (parsed != null) shapes.Add((idx, parsed));
        }

        if (shapes.Count == 0) return null;
        shapes.Sort((a, b) => a.Idx.CompareTo(b.Idx));
        var (solHex, solAlpha) = p.TryGetValue("SolidColor", out var sc) ? ParseColorPublic(sc) : ("000000", 0);

        return new RmMeterSpec
        {
            Name = name,
            Kind = "Shape",
            RawX = p.GetValueOrDefault("X") ?? "0",
            RawY = p.GetValueOrDefault("Y") ?? "0",
            W = (float)TryEvalDoublePublic(p.GetValueOrDefault("W"), 0),
            H = (float)TryEvalDoublePublic(p.GetValueOrDefault("H"), 0),
            SolidColorHex = solHex, SolidColorAlpha = solAlpha,
            Shapes = [.. shapes.Select(s => s.Spec)]
        };
    }

    private static RmShapeSpec? ParseShapeDefinition(string raw, Dictionary<string, string> meterProps)
    {
        var tokens = new List<string>(raw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (tokens.Count == 0) return null;

        // Expand any "Extend ModName" references
        for (int i = 1; i < tokens.Count; i++)
        {
            if (tokens[i].StartsWith("Extend ", StringComparison.OrdinalIgnoreCase))
            {
                string extKey = tokens[i][7..].Trim();
                if (meterProps.TryGetValue(extKey, out var extVal))
                    tokens.AddRange(extVal.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
        }

        string geom = tokens[0];
        int spIdx = geom.IndexOf(' ');
        if (spIdx <= 0) return null;
        string shapeType = geom[..spIdx].Trim();
        var args = geom[(spIdx + 1)..].Split(',', StringSplitOptions.TrimEntries);

        var spec = new RmShapeSpec
        {
            FillColorHex = "FFFFFF",
            FillAlpha = 255,
            StrokeColorHex = "000000",
            StrokeAlpha = 255,
            StrokeWidth = 1f
        };

        if (shapeType.Equals("Rectangle", StringComparison.OrdinalIgnoreCase) && args.Length >= 4)
        {
            spec.Kind = "Rectangle";
            spec.P1 = (float)TryEvalDoublePublic(args[0], 0);
            spec.P2 = (float)TryEvalDoublePublic(args[1], 0);
            spec.P3 = (float)TryEvalDoublePublic(args[2], 0);
            spec.P4 = (float)TryEvalDoublePublic(args[3], 0);
            if (args.Length >= 5) spec.RadiusX = (float)TryEvalDoublePublic(args[4], 0);
            if (args.Length >= 6) spec.RadiusY = (float)TryEvalDoublePublic(args[5], spec.RadiusX);
        }
        else if (shapeType.Equals("Ellipse", StringComparison.OrdinalIgnoreCase) && args.Length >= 3)
        {
            spec.Kind = "Ellipse";
            spec.P1 = (float)TryEvalDoublePublic(args[0], 0);
            spec.P2 = (float)TryEvalDoublePublic(args[1], 0);
            spec.P3 = (float)TryEvalDoublePublic(args[2], 0);
            spec.P4 = args.Length >= 4 ? (float)TryEvalDoublePublic(args[3], spec.P3) : spec.P3;
        }
        else if (shapeType.Equals("Line", StringComparison.OrdinalIgnoreCase) && args.Length >= 4)
        {
            spec.Kind = "Line";
            spec.FillAlpha = 0;
            spec.P1 = (float)TryEvalDoublePublic(args[0], 0);
            spec.P2 = (float)TryEvalDoublePublic(args[1], 0);
            spec.P3 = (float)TryEvalDoublePublic(args[2], 0);
            spec.P4 = (float)TryEvalDoublePublic(args[3], 0);
        }
        else
        {
            return null;
        }

        for (int i = 1; i < tokens.Count; i++)
        {
            string mod = tokens[i];
            if (mod.StartsWith("Fill Color ", StringComparison.OrdinalIgnoreCase))
            {
                var (hx, al) = ParseColorPublic(mod[11..]);
                spec.FillColorHex = hx;
                spec.FillAlpha = al;
            }
            else if (mod.StartsWith("Stroke Color ", StringComparison.OrdinalIgnoreCase))
            {
                var (hx, al) = ParseColorPublic(mod[13..]);
                spec.StrokeColorHex = hx;
                spec.StrokeAlpha = al;
            }
            else if (mod.StartsWith("StrokeWidth ", StringComparison.OrdinalIgnoreCase))
            {
                spec.StrokeWidth = MathF.Max(0f, (float)TryEvalDoublePublic(mod[12..], 0));
            }
        }

        return spec;
    }

    private static RmMeterSpec? BuildImageMeterSpec(
        string name,
        Dictionary<string, string> p,
        string curDir,
        IRmSource source,
        List<(string SourcePath, string DestFileName)> requestedImages)
    {
        var (solHex, solAlpha) = p.TryGetValue("SolidColor", out var sc) ? ParseColorPublic(sc) : ("000000", 0);
        float w = (float)TryEvalDoublePublic(p.GetValueOrDefault("W"), 0);
        float h = (float)TryEvalDoublePublic(p.GetValueOrDefault("H"), 0);
        string rawImg = (p.GetValueOrDefault("ImageName") ?? "").Replace('\\', '/').Trim();
        string destImgName = "";

        if (!string.IsNullOrWhiteSpace(rawImg))
        {
            string resolved = rawImg.StartsWith("Skins/", StringComparison.OrdinalIgnoreCase) || source.ReadBytes(rawImg) != null
                ? NormalizePath(rawImg)
                : CombineNormalized(curDir, rawImg);

            if (source.ReadBytes(resolved) != null)
            {
                destImgName = Path.GetFileName(resolved);
                if (!requestedImages.Any(x => x.DestFileName.Equals(destImgName, StringComparison.OrdinalIgnoreCase)))
                    requestedImages.Add((resolved, destImgName));
            }
        }

        // Ignore invisible 0-alpha transparent hit-box images (common Rainmeter drag helpers!)
        if (string.IsNullOrEmpty(destImgName) && (solAlpha <= 2 || w <= 0.5f || h <= 0.5f))
            return null;

        string tintHex = "";
        int imgAlpha = (int)Math.Clamp(TryEvalDoublePublic(p.GetValueOrDefault("ImageAlpha"), 255), 0, 255);
        if (p.TryGetValue("ImageTint", out var tintRaw) && !string.IsNullOrWhiteSpace(tintRaw))
        {
            var (tx, ta) = ParseColorPublic(tintRaw);
            tintHex = tx;
            if (ta < 255) imgAlpha = Math.Min(imgAlpha, ta);
        }

        return new RmMeterSpec
        {
            Name = name,
            Kind = "Image",
            RawX = p.GetValueOrDefault("X") ?? "0",
            RawY = p.GetValueOrDefault("Y") ?? "0",
            W = w,
            H = h,
            SolidColorHex = solHex,
            SolidColorAlpha = solAlpha,
            ImageFileName = destImgName,
            ImageTintHex = tintHex,
            ImageAlpha = imgAlpha
        };
    }

    private static List<string> ExtractReferencedMeasures(Dictionary<string, string> meter)
    {
        var list = new List<string>();
        foreach (var kv in meter)
        {
            if (kv.Key.StartsWith("MeasureName", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                list.Add(kv.Value.Trim());
        }
        if (meter.TryGetValue("Text", out var text))
        {
            foreach (Match m in SectionRefRx.Matches(text))
                list.Add(m.Groups[1].Value.Split(':')[0].Trim());
        }
        return list;
    }

    private static List<RmSubstituteRule> ParseSubstitutes(string raw)
    {
        var list = new List<RmSubstituteRule>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        foreach (Match m in SubPairRx.Matches(raw))
        {
            list.Add(new RmSubstituteRule
            {
                Pattern = m.Groups[1].Value.Replace("\"\"", "\""),
                Replacement = m.Groups[2].Value.Replace("\"\"", "\"")
            });
        }
        return list;
    }

    private static (float L, float T, float R, float B) ParsePadding(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (0, 0, 0, 0);
        var parts = raw.Split(',', StringSplitOptions.TrimEntries);
        float l = parts.Length >= 1 ? (float)TryEvalDoublePublic(parts[0], 0) : 0;
        float t = parts.Length >= 2 ? (float)TryEvalDoublePublic(parts[1], 0) : 0;
        float r = parts.Length >= 3 ? (float)TryEvalDoublePublic(parts[2], 0) : 0;
        float b = parts.Length >= 4 ? (float)TryEvalDoublePublic(parts[3], 0) : 0;
        return (MathF.Max(0, l), MathF.Max(0, t), MathF.Max(0, r), MathF.Max(0, b));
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
            ["CRLF"] = "\n",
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

    internal static double TryEvalDoublePublic(string? raw, double fallback)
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

    internal static (string Hex, int Alpha) ParseColorPublic(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return ("FFFFFF", 255);
        string s = raw.Trim();

        if (s.Contains(','))
        {
            var parts = s.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length >= 3)
            {
                int r = Math.Clamp((int)Math.Round(TryEvalDoublePublic(parts[0], 255)), 0, 255);
                int g = Math.Clamp((int)Math.Round(TryEvalDoublePublic(parts[1], 255)), 0, 255);
                int b = Math.Clamp((int)Math.Round(TryEvalDoublePublic(parts[2], 255)), 0, 255);
                int a = parts.Length >= 4 ? Math.Clamp((int)Math.Round(TryEvalDoublePublic(parts[3], 255)), 0, 255) : 255;
                return ($"{r:X2}{g:X2}{b:X2}", a);
            }
        }

        string hex = s.TrimStart('#');
        if (hex.Length == 8
            && byte.TryParse(hex[..2], NumberStyles.HexNumber, null, out byte hr)
            && byte.TryParse(hex[2..4], NumberStyles.HexNumber, null, out byte hg)
            && byte.TryParse(hex[4..6], NumberStyles.HexNumber, null, out byte hb)
            && byte.TryParse(hex[6..8], NumberStyles.HexNumber, null, out byte ha))
            return ($"{hr:X2}{hg:X2}{hb:X2}", ha);

        if (hex.Length == 6
            && byte.TryParse(hex[..2], NumberStyles.HexNumber, null, out hr)
            && byte.TryParse(hex[2..4], NumberStyles.HexNumber, null, out hg)
            && byte.TryParse(hex[4..6], NumberStyles.HexNumber, null, out hb))
            return ($"{hr:X2}{hg:X2}{hb:X2}", 255);

        return ("FFFFFF", 255);
    }

    internal static string StripOuterQuotes(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        string t = s.Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"')
            return t[1..^1];
        return s;
    }

    private static bool TryEvalSimpleCondition(string cond, out bool result)
    {
        result = false;
        if (string.IsNullOrWhiteSpace(cond)) return false;
        string s = cond.Trim();
        if (s.StartsWith('(') && s.EndsWith(')')) s = s[1..^1].Trim();
        foreach (var op in new[] { "==", "<>", "!=", ">=", "<=", "=", ">", "<" })
        {
            int idx = s.IndexOf(op, StringComparison.Ordinal);
            if (idx <= 0) continue;
            string lhs = s[..idx].Trim().Trim('"');
            string rhs = s[(idx + op.Length)..].Trim().Trim('"');
            double l = TryEvalDoublePublic(lhs, double.NaN);
            double r = TryEvalDoublePublic(rhs, double.NaN);
            if (double.IsNaN(l) || double.IsNaN(r))
            {
                if (op is "=" or "==") { result = lhs.Equals(rhs, StringComparison.OrdinalIgnoreCase); return true; }
                if (op is "<>" or "!=") { result = !lhs.Equals(rhs, StringComparison.OrdinalIgnoreCase); return true; }
                return false;
            }
            result = op switch
            {
                "=" or "=="  => Math.Abs(l - r) < 1e-6,
                "<>" or "!=" => Math.Abs(l - r) >= 1e-6,
                ">="         => l >= r,
                "<="         => l <= r,
                ">"          => l > r,
                "<"          => l < r,
                _            => false
            };
            return true;
        }
        return false;
    }

    private static string CleanFontFace(string raw)
    {
        string s = raw.Trim().Trim('"', '\'');
        return s.Contains('#') ? "Segoe UI" : (string.IsNullOrWhiteSpace(s) ? "Segoe UI" : s);
    }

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
                File.WriteAllBytes(Path.Combine(fonts.FontsDirectory, Path.GetFileName(fileName)), data);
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

    private static string NormalizeFontKey(string s) => string.Concat(s.Where(char.IsLetterOrDigit));

    private static string SanitizeFolderName(string s)
    {
        string clean = string.Concat(s.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        return string.IsNullOrWhiteSpace(clean) ? "rm_clock" : clean;
    }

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
