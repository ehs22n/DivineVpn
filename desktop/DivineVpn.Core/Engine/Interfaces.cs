using DivineVpn.Core.Models;
using DivineVpn.Core.Services;

namespace DivineVpn.Core.Engine;

public interface ISystemProxyAdapter
{
    void SetProxy(string host, int port, IReadOnlyList<BypassDomainRule> bypassDomains, RoutingMode routingMode = RoutingMode.BypassIran);
    void ClearProxy();
    void RecoverOrphanedProxy();
}

public interface IKillSwitchAdapter
{
    bool IsArmed { get; }
    void Arm(string? allowedServerIp, bool tunMode);
    void Disarm();
    void RecoverOrphanedLock();
}

public sealed class NullKillSwitchAdapter : IKillSwitchAdapter
{
    public static readonly NullKillSwitchAdapter Instance = new();
    public bool IsArmed { get; private set; }
    public void Arm(string? allowedServerIp, bool tunMode) => IsArmed = true;
    public void Disarm() => IsArmed = false;
    public void RecoverOrphanedLock() => IsArmed = false;
}

public interface ICoreProcessRunner : IDisposable
{
    event Action<string>? LogReceived;
    event Action<int>? Exited;

    bool IsRunning { get; }
    string? FindCoreExecutable();
    string? FindCoreExecutable(CoreEngine engine) => FindCoreExecutable();
    Task<string> DownloadCoreAsync(Action<string>? progress = null, CancellationToken ct = default);
    Task<string> DownloadCoreAsync(CoreEngine engine, Action<string>? progress = null, CancellationToken ct = default) => DownloadCoreAsync(progress, ct);
    Task<(bool Ok, string Message)> StartAsync(string corePath, string configPath, bool tunMode);
    Task<(bool Ok, string Message)> StartAsync(string corePath, string configPath, bool tunMode, CoreEngine engine) => StartAsync(corePath, configPath, tunMode);
    void Stop();
}

public interface INetworkChangeSource : IDisposable
{
    event Action? NetworkChanged;
}

public interface IProcessDiscoveryService
{
    IReadOnlyList<RunningAppEntry> GetRunningApps();
}

public interface IVpnEngineController : IDisposable
{
    event Action<VpnConnectionState>? StateChanged;
    event Action<VpnTelemetry>? TelemetryUpdated;
    event Action<string>? LogReceived;
    event Action<string>? StatusMessageChanged;
    event Action? DataChanged;
    event Action<UpdateInfo?>? UpdateChecked;

    string CurrentVersion { get; }
    UpdateInfo? AvailableUpdate { get; }
    StartupCheckReport? LastStartupCheck { get; }

    Task InitializeAsync(IProgress<string>? splashProgress = null, CancellationToken ct = default);
    StartupCheckReport RunStartupChecks();
    Task<UpdateInfo?> CheckForUpdatesAsync(CancellationToken ct = default);
    Task<(bool ShouldShutdown, string Message)> DownloadAndApplyUpdateAsync(IProgress<string>? progress = null, CancellationToken ct = default);
    void OpenUpdatePage();

    VpnConnectionState ConnectionState { get; }
    VpnTelemetry Telemetry { get; }
    AppSettings Settings { get; }
    IReadOnlyList<ServerProfile> Profiles { get; }
    IReadOnlyList<SubscriptionGroup> Subscriptions { get; }
    ServerProfile? SelectedProfile { get; }
    string ActiveConfigJson { get; }
    string? CoreExecutablePath { get; }

    Task ToggleConnectionAsync();
    Task ConnectAsync();
    Task DisconnectAsync();
    Task SelectServerAsync(string profileId);
    Task<int> PasteAndConnectAsync(string rawText);
    Task ConnectFastestAsync();
    int ImportText(string rawText);
    void DeleteServer(string profileId);
    Task<int> PingAllServersAsync();
    void SortServersByPing();
    Task<int> RemoveUnreachableServersAsync();
    Task<int> TestRealDelayAsync();

    Task AddOrUpdateSubscriptionAsync(string url, string? customName = null, string? existingId = null);
    Task UpdateAllSubscriptionsAsync();
    void DeleteSubscription(string subscriptionId);

    (bool Ok, string? Error) AddDomainBypass(string rawDomainOrUrl, bool includeSubdomains, string? note = null);
    void ToggleDomainBypass(string ruleId, bool enabled);
    void RemoveDomainBypass(string ruleId);

    (bool Ok, string? Error) AddAppBypass(string processName, string? displayName = null, string? executablePath = null);
    void ToggleAppBypass(string ruleId, bool enabled);
    void RemoveAppBypass(string ruleId);
    IReadOnlyList<RunningAppEntry> GetRunningApps();

    void UpdateSettings(Action<AppSettings> mutate);
    Task<string> DownloadCoreAsync();
}
