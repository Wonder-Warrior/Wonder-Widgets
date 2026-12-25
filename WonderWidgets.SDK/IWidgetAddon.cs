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

/// <summary>
/// Process-wide lightweight FPS throttle controlled by the Game Mode addon.
/// Zero allocation, zero locks on the hot path.
/// </summary>
public static class WidgetPerfPolicy
{
    public static volatile bool ReducedFpsMode;
    public static volatile int TargetFps = 30;

    public static void Set(bool reduced, int targetFps)
    {
        TargetFps = Math.Clamp(targetFps, 10, 60);
        ReducedFpsMode = reduced;
    }

    public static int GetTimerIntervalMs(int normalIntervalMs)
    {
        if (!ReducedFpsMode) return normalIntervalMs;
        int capMs = Math.Max(16, (int)MathF.Round(1000f / Math.Clamp(TargetFps, 10, 60)));
        return Math.Max(normalIntervalMs, capMs);
    }

    public static int GetFrameSleepMs()
    {
        if (!ReducedFpsMode) return 0;
        return Math.Max(16, (int)MathF.Round(1000f / Math.Clamp(TargetFps, 10, 60)));
    }
}
