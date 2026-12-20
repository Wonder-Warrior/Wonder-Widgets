namespace WonderWidgets.SDK;

public interface IWidgetHost
{
    string ConfigDirectory { get; }
    void OpenDashboard(string? selectAddonId = null);
    void NotifyAddonStateChanged(string addonId);
    void RequestMemoryTrim();
    IReadOnlyList<(string Id, string Name, bool IsEnabled)> GetInstalledAddons();
    void SetTemporarySuspend(string sourceKey, IReadOnlyCollection<string>? addonIdsToSuspend);
}

public interface IWidgetAddon : IDisposable
{
    string Id { get; }
    string Name { get; }
    string Description { get; }
    string Version { get; }
    string IconGlyph { get; }
    bool EnabledByDefault { get; }
    bool IsRunning { get; }
    bool PauseInGameMode => true;

    void Initialize(IWidgetHost host);
    void Start();
    void Stop();
    void AutoCenter();
    void ResetDefaults();
    Control CreateSettingsView(int contentWidth);
}
