using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

namespace WonderWidgets.SDK;

/// <summary>
/// Precision Matte modal dialog for naming or renaming widget presets uniformly across all addons.
/// </summary>
public sealed class WonderPresetNameDialog : Form
{
    private readonly TextBox _tb;
    public string EnteredName => _tb.Text.Trim();

    public WonderPresetNameDialog(string title, string initialName)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(360, 148);
        BackColor = WonderTheme.Surface1;
        ForeColor = WonderTheme.TextPrimary;
        ShowInTaskbar = false;
        KeyPreview = true;

        Paint += (_, e) =>
        {
            using var p = new Pen(WonderTheme.BorderHoverOpaque, 1f);
            e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        };

        var lbl = new Label
        {
            Text = title.ToUpperInvariant(),
            Location = new Point(18, 16),
            AutoSize = true,
            ForeColor = WonderTheme.TextMuted,
            BackColor = Color.Transparent,
            Font = WonderTheme.FontMicro
        };

        var inputWrap = new Panel
        {
            Location = new Point(18, 42),
            Size = new Size(324, 34),
            BackColor = WonderTheme.Surface2
        };
        inputWrap.Paint += (_, e) =>
        {
            using var p = new Pen(WonderTheme.BorderHoverOpaque, 1f);
            e.Graphics.DrawRectangle(p, 0, 0, inputWrap.Width - 1, inputWrap.Height - 1);
        };

        _tb = new TextBox
        {
            Text = initialName,
            Location = new Point(10, 7),
            Size = new Size(304, 22),
            BackColor = WonderTheme.Surface2,
            ForeColor = WonderTheme.TextPrimary,
            BorderStyle = BorderStyle.None,
            Font = WonderTheme.FontBody
        };
        inputWrap.Controls.Add(_tb);

        var btnCancel = new WonderButton("Cancel", 84, 32) { Location = new Point(166, 96) };
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        var btnOk = new WonderButton("Confirm", 84, 32, primary: true) { Location = new Point(258, 96) };
        btnOk.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };

        Controls.AddRange([lbl, inputWrap, btnCancel, btnOk]);
        Shown += (_, _) => { _tb.Focus(); _tb.SelectAll(); };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.EnableRoundedDarkFrame(Handle);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); e.Handled = true; }
        else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }
}

/// <summary>
/// Unified preset persistence and Precision Matte Dashboard UI builder for all Wonder Widgets addons.
/// Supports built-in presets, custom saved presets, hiding deleted built-ins (.hidden.json),
/// Save, Save As, Rename, Delete, Import, and Export with identical UX across every widget.
/// </summary>
public sealed class WidgetPresetStore<TConfig> where TConfig : class
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _presetsDir;
    private readonly string _ext;
    private readonly string[] _legacyExts;
    private readonly string _filterLabel;
    private readonly Dictionary<string, Func<TConfig>> _builtIns;
    private readonly Func<TConfig, string> _getName;
    private readonly Action<TConfig, string> _setName;
    private readonly string _fallbackDefault;

    public string PresetsDirectory => _presetsDir;

    public WidgetPresetStore(
        string presetsDir,
        string extension,
        string filterLabel,
        Dictionary<string, Func<TConfig>> builtInPresets,
        Func<TConfig, string> getPresetName,
        Action<TConfig, string> setPresetName,
        string fallbackDefaultName,
        string[]? legacyExtensions = null)
    {
        _presetsDir = presetsDir;
        _ext = extension.StartsWith('.') ? extension : "." + extension;
        _legacyExts = legacyExtensions ?? [];
        _filterLabel = filterLabel;
        _builtIns = builtInPresets;
        _getName = getPresetName;
        _setName = setPresetName;
        _fallbackDefault = fallbackDefaultName;
        try { Directory.CreateDirectory(_presetsDir); } catch { }
    }

    public static string SanitizeName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Trim();
    }

    private HashSet<string> LoadHidden()
    {
        try
        {
            string p = Path.Combine(_presetsDir, ".hidden.json");
            if (File.Exists(p))
            {
                var arr = JsonSerializer.Deserialize<string[]>(File.ReadAllText(p));
                if (arr != null) return new HashSet<string>(arr, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveHidden(HashSet<string> hidden)
    {
        try
        {
            Directory.CreateDirectory(_presetsDir);
            File.WriteAllText(Path.Combine(_presetsDir, ".hidden.json"),
                JsonSerializer.Serialize(hidden.ToArray(), JsonOpts));
        }
        catch { }
    }

    public string[] GetAllNames()
    {
        var hidden = LoadHidden();
        var names = new List<string>();
        foreach (var k in _builtIns.Keys)
            if (!hidden.Contains(k)) names.Add(k);

        if (Directory.Exists(_presetsDir))
        {
            var patterns = new List<string> { "*" + _ext };
            foreach (var le in _legacyExts) patterns.Add("*" + le);
            foreach (var pat in patterns)
            {
                try
                {
                    foreach (var f in Directory.GetFiles(_presetsDir, pat))
                    {
                        string n = Path.GetFileName(f);
                        if (n.EndsWith(_ext, StringComparison.OrdinalIgnoreCase))
                            n = n[..^_ext.Length];
                        else
                        {
                            foreach (var le in _legacyExts)
                                if (n.EndsWith(le, StringComparison.OrdinalIgnoreCase))
                                    { n = n[..^le.Length]; break; }
                        }
                        if (!string.IsNullOrWhiteSpace(n) && !names.Contains(n, StringComparer.OrdinalIgnoreCase))
                            names.Add(n);
                    }
                }
                catch { }
            }
        }

        if (names.Count == 0) names.Add(_fallbackDefault);
        return [.. names];
    }

    public TConfig? Load(string name, out bool isBuiltIn)
    {
        isBuiltIn = false;
        string? customPath = FindCustomFile(name);
        if (customPath != null)
        {
            try { return JsonSerializer.Deserialize<TConfig>(File.ReadAllText(customPath)); }
            catch { }
        }
        if (_builtIns.TryGetValue(name, out var factory))
        {
            isBuiltIn = true;
            return factory();
        }
        return null;
    }

    private string? FindCustomFile(string name)
    {
        string primary = Path.Combine(_presetsDir, name + _ext);
        if (File.Exists(primary)) return primary;
        foreach (var le in _legacyExts)
        {
            string p = Path.Combine(_presetsDir, name + le);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public string Save(TConfig current, string name)
    {
        string clean = SanitizeName(name);
        if (string.IsNullOrWhiteSpace(clean)) clean = "Custom";
        Directory.CreateDirectory(_presetsDir);
        var copy = JsonSerializer.Deserialize<TConfig>(JsonSerializer.Serialize(current)) ?? current;
        _setName(copy, clean);
        File.WriteAllText(Path.Combine(_presetsDir, clean + _ext), JsonSerializer.Serialize(copy, JsonOpts));
        var hidden = LoadHidden();
        if (hidden.Remove(clean)) SaveHidden(hidden);
        _setName(current, clean);
        return clean;
    }

    public void Delete(string name)
    {
        try
        {
            string p = Path.Combine(_presetsDir, name + _ext);
            if (File.Exists(p)) File.Delete(p);
            foreach (var le in _legacyExts)
            {
                string lp = Path.Combine(_presetsDir, name + le);
                if (File.Exists(lp)) File.Delete(lp);
            }
        }
        catch { }

        if (_builtIns.ContainsKey(name))
        {
            var hidden = LoadHidden();
            hidden.Add(name);
            SaveHidden(hidden);
        }
    }

    public string? ImportInteractive(IWin32Window? owner = null)
    {
        using var dlg = new OpenFileDialog
        {
            Title = $"Import {_filterLabel}",
            Filter = $"{_filterLabel} (*{_ext})|*{_ext}|All JSON (*{_ext};*.json)|*{_ext};*.json"
        };
        if (dlg.ShowDialog(owner) != DialogResult.OK) return null;
        try
        {
            var imp = JsonSerializer.Deserialize<TConfig>(File.ReadAllText(dlg.FileName));
            if (imp == null) return null;
            string name = SanitizeName(Path.GetFileNameWithoutExtension(dlg.FileName));
            if (string.IsNullOrWhiteSpace(name)) name = "Imported";
            return Save(imp, name);
        }
        catch { return null; }
    }

    public void ExportInteractive(TConfig current, IWin32Window? owner = null)
    {
        string cur = SanitizeName(_getName(current));
        if (string.IsNullOrWhiteSpace(cur)) cur = "Preset";
        using var dlg = new SaveFileDialog
        {
            Title = $"Export {_filterLabel}",
            Filter = $"{_filterLabel} (*{_ext})|*{_ext}",
            FileName = $"{cur}{_ext}"
        };
        if (dlg.ShowDialog(owner) == DialogResult.OK)
        {
            try { File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(current, JsonOpts)); }
            catch { }
        }
    }

    /// <summary>
    /// Builds the uniform Preset Dropdown + Action Row (Save, Save As, Rename, Delete, Import, Export)
    /// for inclusion at the top of any widget's settings schema.
    /// </summary>
    public List<SettingItem> BuildSettingItems(
        string dropdownLabel,
        Func<TConfig> getCurrent,
        Action<string> onLoadPreset,
        Action? onPersistCurrent = null,
        bool rebuildOnSelect = true,
        SettingAction? customImportAction = null,
        SettingAction[]? extraActions = null)
    {
        var names = GetAllNames();
        string cur = _getName(getCurrent());
        if (string.IsNullOrWhiteSpace(cur) || !names.Contains(cur, StringComparer.OrdinalIgnoreCase))
            cur = names[0];

        var actions = new List<SettingAction>
        {
            new("Save", () =>
            {
                var cfg = getCurrent();
                string n = string.IsNullOrWhiteSpace(_getName(cfg)) ? "Custom" : _getName(cfg);
                Save(cfg, n);
                onPersistCurrent?.Invoke();
            }, Primary: true, RebuildOnClick: true),

            new("Save As", () =>
            {
                var cfg = getCurrent();
                using var dlg = new WonderPresetNameDialog("Save Preset As", _getName(cfg));
                if (dlg.ShowDialog(Form.ActiveForm) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
                {
                    Save(cfg, dlg.EnteredName);
                    onPersistCurrent?.Invoke();
                }
            }, RebuildOnClick: true),

            new("Rename", () =>
            {
                var cfg = getCurrent();
                string oldName = _getName(cfg);
                using var dlg = new WonderPresetNameDialog("Rename Preset", oldName);
                if (dlg.ShowDialog(Form.ActiveForm) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.EnteredName))
                {
                    string newName = SanitizeName(dlg.EnteredName);
                    if (!string.IsNullOrWhiteSpace(newName) && !newName.Equals(oldName, StringComparison.OrdinalIgnoreCase))
                    {
                        Save(cfg, newName);
                        Delete(oldName);
                        onPersistCurrent?.Invoke();
                    }
                }
            }, RebuildOnClick: true),

            new("Delete", () =>
            {
                string toDelete = _getName(getCurrent());
                Delete(toDelete);
                var remaining = GetAllNames();
                string next = remaining.FirstOrDefault(x => !x.Equals(toDelete, StringComparison.OrdinalIgnoreCase)) ?? _fallbackDefault;
                onLoadPreset(next);
            }, Danger: true, RebuildOnClick: true),

            customImportAction ?? new SettingAction("Import", () =>
            {
                string? imported = ImportInteractive(Form.ActiveForm);
                if (!string.IsNullOrEmpty(imported))
                    onLoadPreset(imported);
            }, RebuildOnClick: true),

            new("Export", () => ExportInteractive(getCurrent(), Form.ActiveForm))
        };

        if (extraActions != null)
            actions.AddRange(extraActions);

        return
        [
            new DropdownItem(dropdownLabel, names, cur, onLoadPreset, Span: SettingSpan.Full, RebuildOnChange: rebuildOnSelect),
            new ActionRowItem(null, [.. actions])
        ];
    }
}
