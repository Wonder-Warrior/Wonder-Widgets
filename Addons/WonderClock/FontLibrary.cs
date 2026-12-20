using System.Drawing;
using System.Drawing.Text;
using WonderWidgets.SDK;

namespace WonderClockAddon;

/// <summary>
/// Manages downloaded/local .ttf/.otf fonts in Config\Fonts\ via PrivateFontCollection,
/// supports on-demand preset font downloading, and provides a clean 24-font browser.
/// </summary>
public sealed class FontLibrary : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    // Download BOTH static Regular/Medium and Bold TTFs so GDI+ supports true FontStyle.Regular vs FontStyle.Bold!
    // (GDI+ renders variable [wght] TTFs at thin/100 weight and ignores FontStyle.Bold when only 1 weight file exists.)
    public static readonly (string Name, string RegularUrl, string BoldUrl, string FallbackUrl)[] CuratedFonts =
    [
        ("Outfit",             "https://github.com/google/fonts/raw/main/ofl/outfit/static/Outfit-Regular.ttf",                     "https://github.com/google/fonts/raw/main/ofl/outfit/static/Outfit-Bold.ttf",                     "https://github.com/google/fonts/raw/main/ofl/outfit/Outfit%5Bwght%5D.ttf"),
        ("Plus Jakarta Sans",  "https://github.com/google/fonts/raw/main/ofl/plusjakartasans/static/PlusJakartaSans-Regular.ttf",   "https://github.com/google/fonts/raw/main/ofl/plusjakartasans/static/PlusJakartaSans-Bold.ttf",   "https://github.com/google/fonts/raw/main/ofl/plusjakartasans/PlusJakartaSans%5Bwght%5D.ttf"),
        ("Inter",              "https://github.com/google/fonts/raw/main/ofl/inter/static/Inter_28pt-Regular.ttf",                  "https://github.com/google/fonts/raw/main/ofl/inter/static/Inter_28pt-Bold.ttf",                  "https://github.com/google/fonts/raw/main/ofl/inter/Inter%5Bopsz%2Cwght%5D.ttf"),
        ("Poppins",            "https://github.com/google/fonts/raw/main/ofl/poppins/Poppins-Regular.ttf",                          "https://github.com/google/fonts/raw/main/ofl/poppins/Poppins-Bold.ttf",                          "https://github.com/google/fonts/raw/main/ofl/poppins/Poppins-Medium.ttf"),
        ("Space Grotesk",      "https://github.com/google/fonts/raw/main/ofl/spacegrotesk/static/SpaceGrotesk-Regular.ttf",         "https://github.com/google/fonts/raw/main/ofl/spacegrotesk/static/SpaceGrotesk-Bold.ttf",         "https://github.com/google/fonts/raw/main/ofl/spacegrotesk/SpaceGrotesk%5Bwght%5D.ttf"),
        ("Montserrat",         "https://github.com/google/fonts/raw/main/ofl/montserrat/static/Montserrat-Regular.ttf",             "https://github.com/google/fonts/raw/main/ofl/montserrat/static/Montserrat-Bold.ttf",             "https://github.com/google/fonts/raw/main/ofl/montserrat/Montserrat%5Bwght%5D.ttf"),
        ("Quicksand",          "https://github.com/google/fonts/raw/main/ofl/quicksand/static/Quicksand-Regular.ttf",               "https://github.com/google/fonts/raw/main/ofl/quicksand/static/Quicksand-Bold.ttf",               "https://github.com/google/fonts/raw/main/ofl/quicksand/Quicksand%5Bwght%5D.ttf"),
        ("Raleway",            "https://github.com/google/fonts/raw/main/ofl/raleway/static/Raleway-Regular.ttf",                   "https://github.com/google/fonts/raw/main/ofl/raleway/static/Raleway-Bold.ttf",                   "https://github.com/google/fonts/raw/main/ofl/raleway/Raleway%5Bwght%5D.ttf"),
        ("Josefin Sans",       "https://github.com/google/fonts/raw/main/ofl/josefinsans/static/JosefinSans-Regular.ttf",           "https://github.com/google/fonts/raw/main/ofl/josefinsans/static/JosefinSans-Bold.ttf",           "https://github.com/google/fonts/raw/main/ofl/josefinsans/JosefinSans%5Bwght%5D.ttf"),
        ("Comfortaa",          "https://github.com/google/fonts/raw/main/ofl/comfortaa/static/Comfortaa-Regular.ttf",               "https://github.com/google/fonts/raw/main/ofl/comfortaa/static/Comfortaa-Bold.ttf",               "https://github.com/google/fonts/raw/main/ofl/comfortaa/Comfortaa%5Bwght%5D.ttf"),
        ("Orbitron",           "https://github.com/google/fonts/raw/main/ofl/orbitron/static/Orbitron-Regular.ttf",                 "https://github.com/google/fonts/raw/main/ofl/orbitron/static/Orbitron-Bold.ttf",                 "https://github.com/google/fonts/raw/main/ofl/orbitron/Orbitron%5Bwght%5D.ttf"),
        ("Rajdhani",           "https://github.com/google/fonts/raw/main/ofl/rajdhani/Rajdhani-Regular.ttf",                        "https://github.com/google/fonts/raw/main/ofl/rajdhani/Rajdhani-Bold.ttf",                        "https://github.com/google/fonts/raw/main/ofl/rajdhani/Rajdhani-SemiBold.ttf"),
        ("Exo 2",              "https://github.com/google/fonts/raw/main/ofl/exo2/static/Exo2-Regular.ttf",                         "https://github.com/google/fonts/raw/main/ofl/exo2/static/Exo2-Bold.ttf",                         "https://github.com/google/fonts/raw/main/ofl/exo2/Exo2%5Bwght%5D.ttf"),
        ("Audiowide",          "https://github.com/google/fonts/raw/main/ofl/audiowide/Audiowide-Regular.ttf",                      "",                                                                                               ""),
        ("Syne",               "https://github.com/google/fonts/raw/main/ofl/syne/static/Syne-Regular.ttf",                         "https://github.com/google/fonts/raw/main/ofl/syne/static/Syne-Bold.ttf",                         "https://github.com/google/fonts/raw/main/ofl/syne/Syne%5Bwght%5D.ttf"),
        ("Bebas Neue",         "https://github.com/google/fonts/raw/main/ofl/bebasneue/BebasNeue-Regular.ttf",                      "",                                                                                               ""),
        ("Oswald",             "https://github.com/google/fonts/raw/main/ofl/oswald/static/Oswald-Regular.ttf",                     "https://github.com/google/fonts/raw/main/ofl/oswald/static/Oswald-Bold.ttf",                     "https://github.com/google/fonts/raw/main/ofl/oswald/Oswald%5Bwght%5D.ttf"),
        ("Righteous",          "https://github.com/google/fonts/raw/main/ofl/righteous/Righteous-Regular.ttf",                      "",                                                                                               ""),
        ("Cinzel",             "https://github.com/google/fonts/raw/main/ofl/cinzel/static/Cinzel-Regular.ttf",                     "https://github.com/google/fonts/raw/main/ofl/cinzel/static/Cinzel-Bold.ttf",                     "https://github.com/google/fonts/raw/main/ofl/cinzel/Cinzel%5Bwght%5D.ttf"),
        ("Playfair Display",   "https://github.com/google/fonts/raw/main/ofl/playfairdisplay/static/PlayfairDisplay-Regular.ttf",   "https://github.com/google/fonts/raw/main/ofl/playfairdisplay/static/PlayfairDisplay-Bold.ttf",   "https://github.com/google/fonts/raw/main/ofl/playfairdisplay/PlayfairDisplay%5Bwght%5D.ttf"),
        ("Cormorant Garamond", "https://github.com/google/fonts/raw/main/ofl/cormorantgaramond/CormorantGaramond-Regular.ttf",      "https://github.com/google/fonts/raw/main/ofl/cormorantgaramond/CormorantGaramond-Bold.ttf",      "https://github.com/google/fonts/raw/main/ofl/cormorantgaramond/CormorantGaramond%5Bwght%5D.ttf"),
        ("JetBrains Mono",     "https://github.com/google/fonts/raw/main/ofl/jetbrainsmono/static/JetBrainsMono-Regular.ttf",       "https://github.com/google/fonts/raw/main/ofl/jetbrainsmono/static/JetBrainsMono-Bold.ttf",       "https://github.com/google/fonts/raw/main/ofl/jetbrainsmono/JetBrainsMono%5Bwght%5D.ttf"),
        ("Fira Code",          "https://github.com/google/fonts/raw/main/ofl/firacode/static/FiraCode-Regular.ttf",                 "https://github.com/google/fonts/raw/main/ofl/firacode/static/FiraCode-Bold.ttf",                 "https://github.com/google/fonts/raw/main/ofl/firacode/FiraCode%5Bwght%5D.ttf"),
        ("Silkscreen",         "https://github.com/google/fonts/raw/main/ofl/silkscreen/Silkscreen-Regular.ttf",                    "https://github.com/google/fonts/raw/main/ofl/silkscreen/Silkscreen-Bold.ttf",                    "")
    ];

    private readonly string _fontsDir;
    private readonly PrivateFontCollection _pfc = new();
    private readonly HashSet<string> _loadedFontFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FontFamily> _customFamilies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string FamilyName, FontStyle InferredStyle)> _fontAliases = new(StringComparer.OrdinalIgnoreCase);

    private static readonly (string Suffix, FontStyle Style)[] WeightSuffixes =
    [
        (" Bold Italic", FontStyle.Bold | FontStyle.Italic),
        (" BoldItalic",  FontStyle.Bold | FontStyle.Italic),
        ("-BoldItalic",  FontStyle.Bold | FontStyle.Italic),
        (" SemiBold",    FontStyle.Bold),
        (" Semibold",    FontStyle.Bold),
        (" DemiBold",    FontStyle.Bold),
        (" ExtraBold",   FontStyle.Bold),
        (" UltraBold",   FontStyle.Bold),
        (" Heavy",       FontStyle.Bold),
        (" Black",       FontStyle.Bold),
        (" Bold",        FontStyle.Bold),
        ("-Bold",        FontStyle.Bold),
        (" Italic",      FontStyle.Italic),
        ("-Italic",      FontStyle.Italic),
        (" Oblique",     FontStyle.Italic),
        (" Regular",     FontStyle.Regular),
        ("-Regular",     FontStyle.Regular),
        (" Medium",      FontStyle.Regular),
        (" Light",       FontStyle.Regular),
        (" ExtraLight",  FontStyle.Regular),
        (" Thin",        FontStyle.Regular),
        (" Hairline",    FontStyle.Regular)
    ];

    public string FontsDirectory => _fontsDir;

    public FontLibrary(string configDir)
    {
        _fontsDir = Path.Combine(configDir, "Fonts");
        Directory.CreateDirectory(_fontsDir);
        ReloadLocalFonts();
    }

    public void ReloadLocalFonts()
    {
        if (Directory.Exists(_fontsDir))
        {
            foreach (var file in Directory.GetFiles(_fontsDir, "*.ttf").Concat(Directory.GetFiles(_fontsDir, "*.otf")))
            {
                if (!_loadedFontFiles.Add(file)) continue;
                try
                {
                    _pfc.AddFontFile(file);
                    // Probe single file so filename stems like "Hero Bold" map directly to the true GDI+ family name
                    using var probe = new PrivateFontCollection();
                    probe.AddFontFile(file);
                    if (probe.Families.Length > 0)
                    {
                        string realName = probe.Families[0].Name;
                        string stem = Path.GetFileNameWithoutExtension(file).Trim();
                        FontStyle inferred = InferStyleFromName(stem);
                        _fontAliases[stem] = (realName, inferred);
                        _fontAliases[stem.Replace('-', ' ').Replace('_', ' ')] = (realName, inferred);
                        string normStem = NormalizeKey(stem);
                        if (normStem.Length >= 2) _fontAliases[normStem] = (realName, inferred);
                        string normReal = NormalizeKey(realName);
                        if (normReal.Length >= 2) _fontAliases.TryAdd(normReal, (realName, FontStyle.Regular));
                    }
                }
                catch { }
            }
        }
        _customFamilies.Clear();
        foreach (var fam in _pfc.Families)
            _customFamilies[fam.Name] = fam;
    }

    private static string NormalizeKey(string s) =>
        string.Concat(s.Where(char.IsLetterOrDigit));

    private static FontStyle InferStyleFromName(string name)
    {
        FontStyle st = FontStyle.Regular;
        if (name.Contains("Bold", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Black", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Heavy", StringComparison.OrdinalIgnoreCase))
            st |= FontStyle.Bold;
        if (name.Contains("Italic", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Oblique", StringComparison.OrdinalIgnoreCase))
            st |= FontStyle.Italic;
        return st;
    }

    private (FontFamily? Family, FontStyle EffectiveStyle) TryResolveCustom(string familyName, FontStyle requested)
    {
        if (string.IsNullOrWhiteSpace(familyName)) return (null, requested);
        string clean = familyName.Trim();

        if (_customFamilies.TryGetValue(clean, out var exact))
            return (exact, requested);

        if (_fontAliases.TryGetValue(clean, out var alias) && _customFamilies.TryGetValue(alias.FamilyName, out var aliasedFam))
            return (aliasedFam, requested | alias.InferredStyle);

        string norm = NormalizeKey(clean);
        if (norm.Length >= 2 && _fontAliases.TryGetValue(norm, out var normAlias) && _customFamilies.TryGetValue(normAlias.FamilyName, out var normFam))
            return (normFam, requested | normAlias.InferredStyle);

        // Strip Rainmeter weight/style suffixes (e.g. "Hero Bold" -> "Hero" + Bold, "Montserrat Light" -> "Montserrat")
        foreach (var (suffix, sufStyle) in WeightSuffixes)
        {
            if (clean.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && clean.Length > suffix.Length)
            {
                string baseName = clean[..^suffix.Length].Trim();
                if (_customFamilies.TryGetValue(baseName, out var strippedFam))
                    return (strippedFam, requested | sufStyle);
                string baseNorm = NormalizeKey(baseName);
                if (baseNorm.Length >= 2 && _fontAliases.TryGetValue(baseNorm, out var bAlias) && _customFamilies.TryGetValue(bAlias.FamilyName, out var bFam))
                    return (bFam, requested | sufStyle);
            }
        }

        return (null, requested);
    }

    public bool HasNativeBold(string familyName)
    {
        var (customFam, _) = TryResolveCustom(familyName, FontStyle.Bold);
        if (customFam != null)
            return customFam.IsStyleAvailable(FontStyle.Bold) && customFam.IsStyleAvailable(FontStyle.Regular);
        foreach (var fam in FontFamily.Families)
            if (fam.Name.Equals(familyName, StringComparison.OrdinalIgnoreCase))
                return fam.IsStyleAvailable(FontStyle.Bold);
        return false;
    }

    public bool IsFontAvailable(string name)
    {
        if (TryResolveCustom(name, FontStyle.Regular).Family != null) return true;
        foreach (var fam in FontFamily.Families)
            if (fam.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public string[] GetSelectableFonts()
    {
        var list = new List<string>();
        string[] featured = ["Segoe UI Variable Display Semib", "Segoe UI Variable Text Semibold", "Segoe UI Variable Display", "Segoe UI Semibold", "Segoe UI Light", "Segoe UI", "Anurati", "Quicksand", "Outfit", "Plus Jakarta Sans", "Inter", "Poppins", "Space Grotesk", "Montserrat", "Orbitron", "Rajdhani", "Cinzel", "Bebas Neue", "JetBrains Mono", "Georgia", "Consolas", "Arial"];
        foreach (var f in featured)
            if (IsFontAvailable(f) && !list.Contains(f, StringComparer.OrdinalIgnoreCase))
                list.Add(f);
        foreach (var name in _customFamilies.Keys.OrderBy(x => x))
            if (!list.Contains(name, StringComparer.OrdinalIgnoreCase))
                list.Add(name);
        foreach (var fam in FontFamily.Families.OrderBy(f => f.Name))
            if (!list.Contains(fam.Name, StringComparer.OrdinalIgnoreCase))
                list.Add(fam.Name);
        return [.. list];
    }

    public Font CreateFont(string familyName, float size, FontStyle style)
    {
        float safeSize = MathF.Max(6f, size);
        try
        {
            var (customFam, effStyle) = TryResolveCustom(familyName, style);
            if (customFam != null)
            {
                if (!customFam.IsStyleAvailable(effStyle))
                {
                    if (customFam.IsStyleAvailable(effStyle & ~FontStyle.Italic))
                        effStyle &= ~FontStyle.Italic;
                    else if (customFam.IsStyleAvailable(FontStyle.Regular))
                        effStyle = FontStyle.Regular;
                    else if (customFam.IsStyleAvailable(FontStyle.Bold))
                        effStyle = FontStyle.Bold;
                    else if (customFam.IsStyleAvailable(FontStyle.Italic))
                        effStyle = FontStyle.Italic;
                    else
                        effStyle = FontStyle.Bold | FontStyle.Italic;
                }
                return new Font(customFam, safeSize, effStyle, GraphicsUnit.Point);
            }

            string sysName = familyName;
            FontStyle sysStyle = style;
            if (!IsSystemFontInstalled(sysName))
            {
                foreach (var (suffix, sufStyle) in WeightSuffixes)
                {
                    if (sysName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && sysName.Length > suffix.Length)
                    {
                        string stripped = sysName[..^suffix.Length].Trim();
                        if (IsSystemFontInstalled(stripped))
                        {
                            sysName = stripped;
                            sysStyle |= sufStyle;
                            break;
                        }
                    }
                }
            }

            if (sysName.StartsWith("Segoe UI Variable", StringComparison.OrdinalIgnoreCase) && !IsSystemFontInstalled(sysName))
                sysName = "Segoe UI Semibold";

            return new Font(sysName, safeSize, sysStyle, GraphicsUnit.Point);
        }
        catch
        {
            return new Font("Segoe UI", safeSize, FontStyle.Regular, GraphicsUnit.Point);
        }
    }

    private static bool IsSystemFontInstalled(string name)
    {
        foreach (var fam in FontFamily.Families)
            if (fam.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public async Task<bool> EnsureFontDownloadedAsync(string fontName)
    {
        foreach (var (name, regUrl, boldUrl, fallback) in CuratedFonts)
        {
            if (name.Equals(fontName, StringComparison.OrdinalIgnoreCase))
            {
                string safe = string.Concat(name.Where(char.IsLetterOrDigit));
                bool hasReg = File.Exists(Path.Combine(_fontsDir, safe + "-Regular.ttf"));
                bool hasBold = string.IsNullOrEmpty(boldUrl) || File.Exists(Path.Combine(_fontsDir, safe + "-Bold.ttf"));
                // Automatically upgrade legacy single-file variable fonts to true Regular + Bold static pairs!
                if (IsFontAvailable(fontName) && hasReg && hasBold) return true;
                return await DownloadFontAsync(name, regUrl, boldUrl, fallback);
            }
        }
        return IsFontAvailable(fontName);
    }

    public async Task<bool> DownloadFontAsync(string name, string regularUrl, string boldUrl, string fallbackUrl = "")
    {
        string safe = string.Concat(name.Where(char.IsLetterOrDigit));
        bool gotAny = false;

        // 1. Download Regular static TTF
        if (await TrySaveFontAsync(regularUrl, Path.Combine(_fontsDir, safe + "-Regular.ttf")))
            gotAny = true;
        else if (!string.IsNullOrWhiteSpace(fallbackUrl) && await TrySaveFontAsync(fallbackUrl, Path.Combine(_fontsDir, safe + "-Regular.ttf")))
            gotAny = true;

        // 2. Download Bold static TTF (so Regular vs Bold genuinely varies!)
        if (!string.IsNullOrWhiteSpace(boldUrl) && await TrySaveFontAsync(boldUrl, Path.Combine(_fontsDir, safe + "-Bold.ttf")))
            gotAny = true;

        if (gotAny)
        {
            // Remove legacy single-file variable TTF if present so GDI+ uses the clean static Regular+Bold pair
            string legacy = Path.Combine(_fontsDir, safe + ".ttf");
            try { if (File.Exists(legacy)) File.Delete(legacy); } catch { }
            ReloadLocalFonts();
        }
        return gotAny;
    }

    private static async Task<bool> TrySaveFontAsync(string url, string dest)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        try
        {
            byte[] data = await Http.GetByteArrayAsync(url);
            if (data.Length < 4096) return false;
            await File.WriteAllBytesAsync(dest, data);
            return true;
        }
        catch { return false; }
    }

    public bool ImportLocalFont(string sourcePath)
    {
        try
        {
            string dest = Path.Combine(_fontsDir, Path.GetFileName(sourcePath));
            File.Copy(sourcePath, dest, overwrite: true);
            ReloadLocalFonts();
            return true;
        }
        catch { return false; }
    }

    public void Dispose() => _pfc.Dispose();
}

public sealed class FontDownloadForm : Form
{
    private readonly FontLibrary _lib;
    private readonly Action _onFontsUpdated;
    private readonly WonderScrollPanel _scroll;

    public FontDownloadForm(FontLibrary lib, Action onFontsUpdated)
    {
        _lib = lib;
        _onFontsUpdated = onFontsUpdated;

        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(480, 540);
        BackColor = WonderTheme.BgWindow;
        ForeColor = WonderTheme.TextMain;
        DoubleBuffered = true;
        KeyPreview = true;
        Text = "Font Library";

        var header = new Panel { Dock = DockStyle.Top, Height = 50, BackColor = WonderTheme.BgSidebar };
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
            using var tb = new SolidBrush(WonderTheme.Brand400);
            e.Graphics.DrawString("Font Library", WonderTheme.FontTitle, tb, 18, 15);
            using var div = new Pen(WonderTheme.Border, 1f);
            e.Graphics.DrawLine(div, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var btnLocal = new WonderButton("+ Local Font", 110, 30) { Location = new Point(314, 10), BackColor = WonderTheme.BgSidebar };
        btnLocal.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Title = "Add Font File", Filter = "Fonts (*.ttf;*.otf)|*.ttf;*.otf" };
            if (dlg.ShowDialog(this) == DialogResult.OK && _lib.ImportLocalFont(dlg.FileName))
            {
                _onFontsUpdated();
                RebuildList();
            }
        };
        header.Controls.Add(btnLocal);

        var btnClose = new WonderButton("✕", 34, 30, danger: true) { Location = new Point(432, 10), BackColor = WonderTheme.BgSidebar };
        btnClose.Click += (_, _) => Close();
        header.Controls.Add(btnClose);

        _scroll = new WonderScrollPanel { Dock = DockStyle.Fill };
        var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 12, 10, 12), BackColor = WonderTheme.BgWindow };
        host.Controls.Add(_scroll);

        Controls.Add(host);
        Controls.Add(header);

        RebuildList();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.EnableRoundedDarkFrame(Handle);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Close();
        base.OnKeyDown(e);
    }

    private void RebuildList()
    {
        var rows = new List<Control>();
        const int rw = 438;
        foreach (var (name, regUrl, boldUrl, fallback) in FontLibrary.CuratedFonts)
        {
            bool installed = _lib.IsFontAvailable(name);
            var card = new WonderCard("", rw, 50);

            // Show the font's own name (rendered in its own typeface once installed, no 2-word taglines!)
            var previewFont = installed
                ? _lib.CreateFont(name, 12.5f, FontStyle.Regular)
                : WonderTheme.FontTitle;

            card.Controls.Add(new Label
            {
                Text = name,
                Location = new Point(16, 13),
                Size = new Size(rw - 134, 26),
                ForeColor = WonderTheme.TextMain,
                BackColor = Color.Transparent,
                Font = previewFont
            });

            var btn = new WonderButton(installed ? "Installed" : "Download", 94, 30, primary: !installed)
            {
                Location = new Point(rw - 108, 10),
                Enabled = !installed
            };
            btn.Click += async (_, _) =>
            {
                btn.Enabled = false;
                btn.Text = "Getting...";
                btn.Invalidate();
                bool ok = await _lib.DownloadFontAsync(name, regUrl, boldUrl, fallback);
                if (!IsDisposed)
                {
                    if (ok)
                    {
                        _onFontsUpdated();
                        RebuildList();
                    }
                    else
                    {
                        btn.Text = "Retry";
                        btn.Enabled = true;
                        btn.Invalidate();
                    }
                }
            };
            card.Controls.Add(btn);
            rows.Add(card);
        }
        _scroll.SetContent(rows, gap: 8);
    }
}
