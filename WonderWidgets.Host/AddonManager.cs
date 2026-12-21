using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using WonderWidgets.SDK;

namespace WonderWidgets.Host;

public sealed class HostState
{
    public Dictionary<string, bool> EnabledAddons { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> AddonOrder { get; set; } = [];
}

public sealed class AddonManager : IWidgetHost, IDisposable
{
    private readonly List<IWidgetAddon> _addons = [];
    private readonly Dictionary<string, HashSet<string>> _suspendBySource = new(StringComparer.OrdinalIgnoreCase);
    private bool _discovering;
    private readonly HostState _state;
    private readonly string _statePath;
    private readonly string _extractCacheDir;
    private readonly Action<string?> _openDashboardAction;

    public string ConfigDirectory { get; }
    public string AddonsDirectory { get; }
    public IReadOnlyList<IWidgetAddon> Addons => _addons;

    public event Action? AddonsChanged;

    public AddonManager(Action<string?> openDashboardAction)
    {
        _openDashboardAction = openDashboardAction;
        ConfigDirectory = Path.Combine(AppContext.BaseDirectory, "Config");
        AddonsDirectory = Path.Combine(AppContext.BaseDirectory, "Addons");
        _extractCacheDir = Path.Combine(ConfigDirectory, ".addon_cache");
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(AddonsDirectory);

        _statePath = Path.Combine(ConfigDirectory, "host.json");
        _state = LoadState();
    }

    public void DiscoverAndStartAll()
    {
        if (!Directory.Exists(AddonsDirectory)) return;

        _discovering = true;
        try
        {
            // 1. Load single-file .wwa packages (Wonder Widgets Addon bundles)
            foreach (var pkg in Directory.GetFiles(AddonsDirectory, "*.wwa"))
                LoadPackageFile(pkg);

            // 2. Also load loose .dll addons in Addons\
            foreach (var dll in Directory.GetFiles(AddonsDirectory, "*.dll"))
                LoadAssemblyFile(dll);

            ApplySavedOrder();
            SaveState();
            Win32.TrimWorkingSet();
        }
        finally
        {
            _discovering = false;
        }
    }

    private void ApplySavedOrder()
    {
        if (_state.AddonOrder == null || _state.AddonOrder.Count == 0)
        {
            _state.AddonOrder = _addons.Select(a => a.Id).ToList();
            return;
        }

        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _state.AddonOrder.Count; i++)
            rank.TryAdd(_state.AddonOrder[i], i);

        _addons.Sort((a, b) =>
        {
            int ra = rank.TryGetValue(a.Id, out int ia) ? ia : int.MaxValue;
            int rb = rank.TryGetValue(b.Id, out int ib) ? ib : int.MaxValue;
            int cmp = ra.CompareTo(rb);
            return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        _state.AddonOrder = _addons.Select(a => a.Id).ToList();
    }

    public void MoveAddon(string addonId, int delta)
    {
        int idx = _addons.FindIndex(a => a.Id.Equals(addonId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;
        int next = idx + delta;
        if (next < 0 || next >= _addons.Count) return;

        (_addons[idx], _addons[next]) = (_addons[next], _addons[idx]);
        _state.AddonOrder = _addons.Select(a => a.Id).ToList();
        SaveState();
        AddonsChanged?.Invoke();
    }

    public bool InstallAddonPackage(string sourcePath)
    {
        try
        {
            var dest = Path.Combine(AddonsDirectory, Path.GetFileName(sourcePath));
            File.Copy(sourcePath, dest, overwrite: true);

            if (dest.EndsWith(".wwa", StringComparison.OrdinalIgnoreCase))
                LoadPackageFile(dest);
            else if (dest.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                LoadAssemblyFile(dest);

            SaveState();
            AddonsChanged?.Invoke();
            return true;
        }
        catch { return false; }
    }

    private void LoadPackageFile(string pkgPath)
    {
        try
        {
            string name = Path.GetFileNameWithoutExtension(pkgPath);
            string targetDir = Path.Combine(_extractCacheDir, name);
            var fi = new FileInfo(pkgPath);
            string stamp = $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";
            string stampPath = Path.Combine(targetDir, ".wwa_stamp");

            bool cacheValid = Directory.Exists(targetDir) &&
                              File.Exists(stampPath) &&
                              File.ReadAllText(stampPath) == stamp &&
                              Directory.GetFiles(targetDir, "*.dll").Length > 0;

            if (!cacheValid)
            {
                if (Directory.Exists(targetDir))
                    try { Directory.Delete(targetDir, true); } catch { }
                Directory.CreateDirectory(targetDir);
                ZipFile.ExtractToDirectory(pkgPath, targetDir, overwriteFiles: true);
                try { File.WriteAllText(stampPath, stamp); } catch { }
            }

            foreach (var dll in Directory.GetFiles(targetDir, "*.dll"))
                LoadAssemblyFile(dll);
        }
        catch { }
    }

    private void LoadAssemblyFile(string dllPath)
    {
        var fileName = Path.GetFileName(dllPath);
        if (fileName.Equals("WonderWidgets.SDK.dll", StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            var asm = Assembly.LoadFrom(dllPath);
            foreach (var type in asm.GetExportedTypes())
            {
                if (type.IsAbstract || !typeof(IWidgetAddon).IsAssignableFrom(type))
                    continue;

                if (Activator.CreateInstance(type) is IWidgetAddon addon)
                {
                    if (_addons.Any(a => a.Id.Equals(addon.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        addon.Dispose();
                        continue;
                    }

                    addon.Initialize(this);
                    _addons.Add(addon);

                    bool shouldRun = _state.EnabledAddons.TryGetValue(addon.Id, out bool saved)
                        ? saved
                        : addon.EnabledByDefault;

                    _state.EnabledAddons[addon.Id] = shouldRun;
                    if (shouldRun) addon.Start();
                }
            }
        }
        catch { }
    }

    public void SetAddonEnabled(string addonId, bool enabled)
    {
        var addon = _addons.FirstOrDefault(a => a.Id.Equals(addonId, StringComparison.OrdinalIgnoreCase));
        if (addon == null) return;

        _state.EnabledAddons[addon.Id] = enabled;
        bool isSuspended = IsAddonSuspended(addon);
        if (enabled && !isSuspended && !addon.IsRunning) addon.Start();
        else if (!enabled && addon.IsRunning) addon.Stop();

        SaveState();
        AddonsChanged?.Invoke();
        Win32.TrimWorkingSet();
    }

    private bool IsAddonSuspended(IWidgetAddon addon)
    {
        foreach (var kv in _suspendBySource)
        {
            if (kv.Value.Contains(addon.Id))
                return true;
        }
        return false;
    }

    public IReadOnlyList<(string Id, string Name, bool IsEnabled)> GetInstalledAddons()
    {
        var list = new List<(string Id, string Name, bool IsEnabled)>(_addons.Count);
        foreach (var a in _addons)
        {
            bool enabled = _state.EnabledAddons.TryGetValue(a.Id, out bool saved) ? saved : a.EnabledByDefault;
            list.Add((a.Id, a.Name, enabled));
        }
        return list;
    }

    public void SetTemporarySuspend(string sourceKey, IReadOnlyCollection<string>? addonIdsToSuspend)
    {
        if (string.IsNullOrWhiteSpace(sourceKey)) return;

        if (addonIdsToSuspend == null || addonIdsToSuspend.Count == 0)
        {
            // If this source wasn't even suspending anything (e.g., initial Display-ON broadcast), no-op!
            if (!_suspendBySource.Remove(sourceKey))
                return;
        }
        else
        {
            _suspendBySource[sourceKey] = new HashSet<string>(addonIdsToSuspend, StringComparer.OrdinalIgnoreCase);
        }

        if (_discovering) return;

        bool changed = false;
        foreach (var addon in _addons)
        {
            bool userEnabled = _state.EnabledAddons.TryGetValue(addon.Id, out bool saved) ? saved : addon.EnabledByDefault;
            if (!userEnabled) continue;

            bool shouldSuspend = IsAddonSuspended(addon);
            if (shouldSuspend && addon.IsRunning)
            {
                try { addon.Stop(); } catch { }
                changed = true;
            }
            else if (!shouldSuspend && !addon.IsRunning)
            {
                try { addon.Start(); } catch { }
                changed = true;
            }
        }

        if (changed)
            Win32.TrimWorkingSet();
    }

    public void OpenDashboard(string? selectAddonId = null) => _openDashboardAction(selectAddonId);
    public void NotifyAddonStateChanged(string addonId)
    {
        // Re-evaluate suspension in case a widget changed its local PauseInGameMode policy
        if (_suspendBySource.Count > 0)
        {
            var addon = _addons.FirstOrDefault(a => a.Id.Equals(addonId, StringComparison.OrdinalIgnoreCase));
            if (addon != null)
            {
                bool userEnabled = _state.EnabledAddons.TryGetValue(addon.Id, out bool saved) ? saved : addon.EnabledByDefault;
                if (userEnabled)
                {
                    bool shouldSuspend = IsAddonSuspended(addon);
                    if (shouldSuspend && addon.IsRunning) { try { addon.Stop(); } catch { } }
                    else if (!shouldSuspend && !addon.IsRunning) { try { addon.Start(); } catch { } }
                }
            }
        }
        AddonsChanged?.Invoke();
    }
    public void RequestMemoryTrim() => Win32.TrimWorkingSet();

    private HostState LoadState()
    {
        try
        {
            if (File.Exists(_statePath))
                return JsonSerializer.Deserialize<HostState>(File.ReadAllText(_statePath)) ?? new HostState();
        }
        catch { }
        return new HostState();
    }

    private void SaveState()
    {
        try
        {
            File.WriteAllText(_statePath, JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void Dispose()
    {
        foreach (var a in _addons)
        {
            try { a.Stop(); a.Dispose(); } catch { }
        }
        _addons.Clear();
    }
}
