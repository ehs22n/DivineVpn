using System.Net.NetworkInformation;
using DivineVpn.Core.Config;
using DivineVpn.Core.Models;
using DivineVpn.Core.Parsers;
using DivineVpn.Core.Services;

namespace DivineVpn.Core.Engine;

public sealed class VpnEngineController : IVpnEngineController
{
    private readonly StorageService _storage;
    private readonly SubscriptionService _subscriptionService = new();
    private readonly ClashApiClient _clashApi = new();
    private readonly UpdateCheckService _updateChecker = new();
    private readonly ISystemProxyAdapter _proxyAdapter;
    private readonly ICoreProcessRunner _coreRunner;
    private readonly INetworkChangeSource _networkChangeSource;
    private readonly IProcessDiscoveryService _processDiscovery;
    private readonly IKillSwitchAdapter _killSwitchAdapter;

    private AppStateData _state = new();
    private UpdateInfo? _availableUpdate;
    private VpnConnectionState _connectionState = VpnConnectionState.Disconnected;
    private VpnTelemetry _telemetry = new();
    private string _activeConfigJson = string.Empty;

    private bool _userRequestedDisconnect;
    private bool _isStartingOrReconnecting;
    private bool _updateCheckCompleted;
    private int _reconnectAttempts;
    private int _consecutiveHealthFailures;
    private int _activeMixedPort;
    private int _activeClashPort;
    private DateTime _connectedAtUtc;
    private DateTime _lastWatchdogTickUtc;
    private DateTime _lastHealthProbeUtc;
    private long _lastTotalUp;
    private long _lastTotalDown;
    private long _connectionGeneration;
    private int _watchdogRunning;
    private int _reconnectPending;
    private CancellationTokenSource? _sessionCts;

    private int ActiveClashPort => _activeClashPort > 0 ? _activeClashPort : _state.Settings.ClashApiPort;

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Timer _watchdogTimer;
    private DateTime _lastNetworkChangeEventUtc = DateTime.MinValue;

    public event Action<VpnConnectionState>? StateChanged;
    public event Action<VpnTelemetry>? TelemetryUpdated;
    public event Action<string>? LogReceived;
    public event Action<string>? StatusMessageChanged;
    public event Action? DataChanged;
    public event Action<UpdateInfo?>? UpdateChecked;

    public VpnEngineController(
        StorageService storage,
        ISystemProxyAdapter proxyAdapter,
        ICoreProcessRunner coreRunner,
        INetworkChangeSource networkChangeSource,
        IProcessDiscoveryService processDiscovery,
        bool deferInitialLoad = false,
        IKillSwitchAdapter? killSwitchAdapter = null)
    {
        _storage = storage;
        _proxyAdapter = proxyAdapter;
        _coreRunner = coreRunner;
        _networkChangeSource = networkChangeSource;
        _processDiscovery = processDiscovery;
        _killSwitchAdapter = killSwitchAdapter ?? NullKillSwitchAdapter.Instance;

        _coreRunner.LogReceived += line => LogReceived?.Invoke(line);
        _coreRunner.Exited += OnCoreProcessExited;
        _networkChangeSource.NetworkChanged += OnNetworkChanged;

        _watchdogTimer = new Timer(OnWatchdogTick, null, Timeout.Infinite, Timeout.Infinite);

        if (!deferInitialLoad)
        {
            _proxyAdapter.RecoverOrphanedProxy();
            _killSwitchAdapter.RecoverOrphanedLock();
            _state = _storage.Load();
            if (EnsureCompatibleEngineForProfile(SelectedProfile, notifyIfSwitched: false))
            {
                _storage.Save(_state);
            }
            RefreshPreviewConfig();
        }
    }

    public string CurrentVersion => UpdateCheckService.GetCurrentAppVersion();
    public UpdateInfo? AvailableUpdate => _availableUpdate;
    public StartupCheckReport? LastStartupCheck { get; private set; }

    public async Task InitializeAsync(IProgress<string>? splashProgress = null, CancellationToken ct = default)
    {
        splashProgress?.Report("Checking system proxy state…");
        await Task.Run(() =>
        {
            _proxyAdapter.RecoverOrphanedProxy();
            _killSwitchAdapter.RecoverOrphanedLock();
        }, ct);

        splashProgress?.Report("Loading SQLite database, servers & bypass rules…");
        _state = await Task.Run(() => _storage.Load(), ct);
        if (EnsureCompatibleEngineForProfile(SelectedProfile, notifyIfSwitched: true))
        {
            await Task.Run(() => _storage.Save(_state), ct);
        }
        RefreshPreviewConfig();
        DataChanged?.Invoke();

        splashProgress?.Report($"Preparing embedded {(_state.Settings.Engine == CoreEngine.Xray ? "Xray" : "sing-box")} core…");
        await Task.Run(() => _ = _coreRunner.FindCoreExecutable(_state.Settings.Engine), ct);

        splashProgress?.Report("Checking active VPNs, proxy & network health…");
        LastStartupCheck = await Task.Run(() => StartupDiagnosticsService.RunChecks(_state.Settings, _coreRunner), ct);

        splashProgress?.Report("Checking GitHub releases for updates…");
        await CheckForUpdatesAsync(ct);

        splashProgress?.Report("Ready");
    }

    public StartupCheckReport RunStartupChecks()
    {
        LastStartupCheck = StartupDiagnosticsService.RunChecks(_state.Settings, _coreRunner);
        return LastStartupCheck;
    }

    public async Task<UpdateInfo?> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var info = await _updateChecker.CheckForUpdateAsync(CurrentVersion, ct);
        if (info != null) _updateCheckCompleted = true;
        _availableUpdate = info?.IsUpdateAvailable == true ? info : null;
        UpdateChecked?.Invoke(info);
        if (_availableUpdate != null)
        {
            StatusMessageChanged?.Invoke($"Update available: v{_availableUpdate.LatestVersion} (current v{CurrentVersion})");
        }
        return info;
    }

    public async Task<(bool ShouldShutdown, string Message)> DownloadAndApplyUpdateAsync(
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var target = _availableUpdate;
        if (target == null || !target.IsUpdateAvailable)
        {
            target = await CheckForUpdatesAsync(ct);
        }

        if (target == null || !target.IsUpdateAvailable)
        {
            return (false, $"You are running the latest version (v{CurrentVersion}).");
        }

        if (!OperatingSystem.IsWindows() ||
            string.IsNullOrWhiteSpace(target.AssetDownloadUrl) ||
            (!target.AssetDownloadUrl.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
             !target.AssetDownloadUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
        {
            OpenUpdatePage();
            return (false, $"Opened GitHub Releases for v{target.LatestVersion} in browser.");
        }

        var scriptPath = await _updateChecker.DownloadAndPrepareWindowsUpdateAsync(
            target,
            AppContext.BaseDirectory,
            progress,
            ct);

        if (string.IsNullOrWhiteSpace(scriptPath))
        {
            OpenUpdatePage();
            return (false, $"Opened GitHub Releases for v{target.LatestVersion}.");
        }

        if (_connectionState != VpnConnectionState.Disconnected)
        {
            progress?.Report("Disconnecting tunnel before installing update…");
            await DisconnectAsync();
            await Task.Delay(500, ct);
        }

        progress?.Report($"Installing v{target.LatestVersion} and restarting…");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c \"\"{scriptPath}\"\"")
        {
            UseShellExecute = true,
            CreateNoWindow = true,
            WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
        });

        return (true, $"Installing DivineVpn v{target.LatestVersion}…");
    }

    public void OpenUpdatePage()
    {
        var url = _availableUpdate?.AssetDownloadUrl ?? _availableUpdate?.ReleaseUrl ?? "https://github.com/ehs22n/DivineVpn/releases/latest";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    public VpnConnectionState ConnectionState => _connectionState;
    public VpnTelemetry Telemetry => _telemetry;
    public AppSettings Settings => _state.Settings;
    public IReadOnlyList<ServerProfile> Profiles => _state.Profiles;
    public IReadOnlyList<SubscriptionGroup> Subscriptions => _state.Subscriptions;
    public ServerProfile? SelectedProfile =>
        _state.Profiles.FirstOrDefault(p => p.Id == _state.Settings.SelectedProfileId)
        ?? _state.Profiles.FirstOrDefault();
    public string ActiveConfigJson => _activeConfigJson;
    public string? CoreExecutablePath => _coreRunner.FindCoreExecutable(_state.Settings.Engine);

    public async Task ToggleConnectionAsync()
    {
        if (_connectionState == VpnConnectionState.Disconnected)
            await ConnectAsync();
        else
            await DisconnectAsync();
    }

    public async Task ConnectAsync()
    {
        _userRequestedDisconnect = false;
        _reconnectAttempts = 0;
        _consecutiveHealthFailures = 0;
        await StartCoreInternalAsync(isReconnect: false);
    }

    public async Task DisconnectAsync()
    {
        _userRequestedDisconnect = true;
        CancelActiveSession();
        _watchdogTimer.Change(Timeout.Infinite, Timeout.Infinite);

        await _lifecycleLock.WaitAsync();
        try
        {
            _coreRunner.Stop();
            _proxyAdapter.ClearProxy();
            _killSwitchAdapter.Disarm();
            SetConnectionState(VpnConnectionState.Disconnected);
            _telemetry = new VpnTelemetry();
            TelemetryUpdated?.Invoke(_telemetry);
            StatusMessageChanged?.Invoke("Disconnected. System traffic restored.");
            LogReceived?.Invoke("[ENGINE] Disconnected cleanly.");
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task SelectServerAsync(string profileId)
    {
        var target = _state.Profiles.FirstOrDefault(p => p.Id == profileId);
        if (target == null) return;

        bool switchedEngine = EnsureCompatibleEngineForProfile(target, notifyIfSwitched: true);
        _state.Settings.SelectedProfileId = profileId;
        SaveAndNotify();
        RefreshPreviewConfig();
        if (!switchedEngine)
        {
            StatusMessageChanged?.Invoke($"Selected {target.Name}");
        }

        if (_connectionState is VpnConnectionState.Connected or VpnConnectionState.Connecting or VpnConnectionState.Reconnecting)
        {
            _userRequestedDisconnect = false;
            _reconnectAttempts = 0;
            _consecutiveHealthFailures = 0;
            CancelActiveSession();
            await StartCoreInternalAsync(isReconnect: false);
        }
    }

    public async Task<int> PasteAndConnectAsync(string rawText)
    {
        var count = ImportText(rawText);
        if (count > 0 && _state.Profiles.Count > 0)
        {
            _state.Settings.SelectedProfileId = _state.Profiles[0].Id;
            EnsureCompatibleEngineForProfile(SelectedProfile, notifyIfSwitched: true);
            SaveAndNotify();
            RefreshPreviewConfig();
            _userRequestedDisconnect = false;
            _reconnectAttempts = 0;
            _consecutiveHealthFailures = 0;
            CancelActiveSession();
            await StartCoreInternalAsync(isReconnect: false);
        }
        return count;
    }

    public async Task ConnectFastestAsync()
    {
        if (_state.Profiles.Count == 0)
        {
            StatusMessageChanged?.Invoke("No servers available. Import a config or subscription first.");
            return;
        }

        await PingAllServersAsync();
        var fastest = _state.Profiles
            .OrderBy(p => p.LatencyMs is > 0 ? p.LatencyMs.Value : int.MaxValue)
            .FirstOrDefault();
        if (fastest != null)
        {
            _state.Settings.SelectedProfileId = fastest.Id;
            EnsureCompatibleEngineForProfile(fastest, notifyIfSwitched: true);
            SaveAndNotify();
            RefreshPreviewConfig();
            _userRequestedDisconnect = false;
            _reconnectAttempts = 0;
            _consecutiveHealthFailures = 0;
            CancelActiveSession();
            await StartCoreInternalAsync(isReconnect: false);
        }
    }

    public int ImportText(string rawText)
    {
        var parsed = ShareLinkParser.ParseMany(rawText);
        if (parsed.Count == 0)
        {
            StatusMessageChanged?.Invoke("No valid VPN configs found in input.");
            return 0;
        }

        for (int i = parsed.Count - 1; i >= 0; i--)
        {
            _state.Profiles.Insert(0, parsed[i]);
        }

        if (SelectedProfile == null)
        {
            _state.Settings.SelectedProfileId = parsed[0].Id;
        }

        EnsureCompatibleEngineForProfile(SelectedProfile, notifyIfSwitched: true);
        SaveAndNotify();
        RefreshPreviewConfig();
        StatusMessageChanged?.Invoke($"Imported {parsed.Count} server configuration(s).");
        return parsed.Count;
    }

    public void DeleteServer(string profileId)
    {
        _state.Profiles.RemoveAll(p => p.Id == profileId);
        if (_state.Settings.SelectedProfileId == profileId)
        {
            _state.Settings.SelectedProfileId = _state.Profiles.FirstOrDefault()?.Id;
        }
        EnsureCompatibleEngineForProfile(SelectedProfile, notifyIfSwitched: true);
        SaveAndNotify();
        RefreshPreviewConfig();
    }

    public async Task<int> PingAllServersAsync()
    {
        if (_state.Profiles.Count == 0) return 0;
        StatusMessageChanged?.Invoke("Testing TCP latency across all servers…");
        int reachable = 0;
        await PingService.PingAllAsync(_state.Profiles, (_, ms) =>
        {
            if (ms > 0) Interlocked.Increment(ref reachable);
        });
        SaveAndNotify();
        StatusMessageChanged?.Invoke($"Latency check complete: {reachable}/{_state.Profiles.Count} reachable.");
        return reachable;
    }

    public void SortServersByPing()
    {
        _state.Profiles = _state.Profiles
            .OrderBy(p => p.LatencyMs is > 0 ? p.LatencyMs.Value : int.MaxValue)
            .ToList();
        SaveAndNotify();
        StatusMessageChanged?.Invoke("Sorted servers by lowest latency.");
    }

    public async Task<int> RemoveUnreachableServersAsync()
    {
        if (_state.Profiles.Count == 0) return 0;

        if (!_state.Profiles.Any(p => p.LatencyMs is <= 0) &&
            _state.Profiles.Any(p => p.LatencyMs == null))
        {
            await PingAllServersAsync();
        }

        int removed = _state.Profiles.RemoveAll(p => p.LatencyMs is <= 0);
        if (removed > 0)
        {
            if (!_state.Profiles.Any(p => p.Id == _state.Settings.SelectedProfileId))
            {
                _state.Settings.SelectedProfileId = _state.Profiles.FirstOrDefault()?.Id;
            }
            EnsureCompatibleEngineForProfile(SelectedProfile, notifyIfSwitched: true);
            SaveAndNotify();
            RefreshPreviewConfig();
            StatusMessageChanged?.Invoke($"Removed {removed} unreachable server(s).");
        }
        else
        {
            StatusMessageChanged?.Invoke($"All {_state.Profiles.Count} server(s) are reachable — none removed.");
        }
        return removed;
    }

    public async Task<int> TestRealDelayAsync()
    {
        if (_connectionState == VpnConnectionState.Connected)
        {
            var ms = await ProbeActiveTunnelDelayAsync();
            if (ms > 0 && SelectedProfile != null)
            {
                SelectedProfile.LatencyMs = ms;
                SaveAndNotify();
            }
            _telemetry.LatencyMs = ms;
            TelemetryUpdated?.Invoke(_telemetry);
            StatusMessageChanged?.Invoke(ms > 0 ? $"Tunnel latency: {ms} ms" : "Tunnel delay check timed out.");
            return ms;
        }

        if (SelectedProfile != null)
        {
            var tcp = await PingService.TcpPingAsync(SelectedProfile.Server, SelectedProfile.Port);
            SelectedProfile.LatencyMs = tcp;
            SaveAndNotify();
            _telemetry.LatencyMs = tcp;
            TelemetryUpdated?.Invoke(_telemetry);
            return tcp;
        }

        return -1;
    }

    private Task<int> ProbeActiveTunnelDelayAsync(int timeoutMs = 5000, CancellationToken ct = default)
    {
        if (_state.Settings.Engine == CoreEngine.Xray)
        {
            var port = _activeMixedPort > 0 ? _activeMixedPort : (_state.Settings.MixedPort > 0 ? _state.Settings.MixedPort : 10808);
            return PingService.TestHttpProxyDelayAsync(port, timeoutMs, ct);
        }
        return _clashApi.TestProxyDelayAsync(ActiveClashPort, timeoutMs: timeoutMs, ct: ct);
    }

    public async Task AddOrUpdateSubscriptionAsync(string url, string? customName = null, string? existingId = null)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        StatusMessageChanged?.Invoke("Fetching subscription…");
        var result = await _subscriptionService.FetchAsync(url, existingId, customName);
        var prevSelected = SelectedProfile;
        _state.Subscriptions.RemoveAll(s => s.Id == result.Group.Id);
        _state.Subscriptions.Insert(0, result.Group);

        _state.Profiles.RemoveAll(p => p.SubscriptionId == result.Group.Id);
        _state.Profiles.AddRange(result.Profiles);

        if (prevSelected != null)
        {
            if (_state.Profiles.All(p => p.Id != prevSelected.Id))
            {
                var matched = result.Profiles.FirstOrDefault(p =>
                        string.Equals(p.Name, prevSelected.Name, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(p.Server, prevSelected.Server, StringComparison.OrdinalIgnoreCase) &&
                        p.Port == prevSelected.Port &&
                        p.Protocol == prevSelected.Protocol)
                    ?? result.Profiles.FirstOrDefault(p =>
                        string.Equals(p.Server, prevSelected.Server, StringComparison.OrdinalIgnoreCase) &&
                        p.Port == prevSelected.Port &&
                        p.Protocol == prevSelected.Protocol);
                _state.Settings.SelectedProfileId = (matched ?? result.Profiles.FirstOrDefault() ?? _state.Profiles.FirstOrDefault())?.Id;
            }
        }
        else if (result.Profiles.Count > 0)
        {
            _state.Settings.SelectedProfileId = result.Profiles[0].Id;
        }

        EnsureCompatibleEngineForProfile(SelectedProfile, notifyIfSwitched: true);
        SaveAndNotify();
        RefreshPreviewConfig();
        StatusMessageChanged?.Invoke($"Updated '{result.Group.Name}' ({result.Profiles.Count} servers).");
    }

    public async Task UpdateAllSubscriptionsAsync()
    {
        var copy = _state.Subscriptions.ToList();
        foreach (var sub in copy)
        {
            await AddOrUpdateSubscriptionAsync(sub.Url, sub.Name, sub.Id);
        }
    }

    public void DeleteSubscription(string subscriptionId)
    {
        _state.Subscriptions.RemoveAll(s => s.Id == subscriptionId);
        _state.Profiles.RemoveAll(p => p.SubscriptionId == subscriptionId);
        if (_state.Profiles.All(p => p.Id != _state.Settings.SelectedProfileId))
        {
            _state.Settings.SelectedProfileId = _state.Profiles.FirstOrDefault()?.Id;
        }
        EnsureCompatibleEngineForProfile(SelectedProfile, notifyIfSwitched: true);
        SaveAndNotify();
        RefreshPreviewConfig();
    }

    public (bool Ok, string? Error) AddDomainBypass(string rawDomainOrUrl, bool includeSubdomains, string? note = null)
    {
        var (valid, pattern, suggestedSubs, err) = BypassInputNormalizer.NormalizeDomain(rawDomainOrUrl, includeSubdomains);
        if (!valid) return (false, err);

        if (_state.Settings.BypassDomains.Any(d => d.Pattern.Equals(pattern, StringComparison.OrdinalIgnoreCase)))
            return (false, $"'{pattern}' is already in the bypass list.");

        _state.Settings.BypassDomains.Insert(0, new BypassDomainRule
        {
            Pattern = pattern,
            IncludeSubdomains = suggestedSubs,
            Enabled = true,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()
        });

        SaveAndNotify();
        RefreshPreviewConfig();
        ApplyBypassChangesIfConnected();
        StatusMessageChanged?.Invoke($"Added bypass rule for {pattern}{(suggestedSubs ? " (+ subdomains)" : "")}.");
        return (true, null);
    }

    public void ToggleDomainBypass(string ruleId, bool enabled)
    {
        var rule = _state.Settings.BypassDomains.FirstOrDefault(d => d.Id == ruleId);
        if (rule == null) return;
        rule.Enabled = enabled;
        SaveAndNotify();
        RefreshPreviewConfig();
        ApplyBypassChangesIfConnected();
    }

    public void RemoveDomainBypass(string ruleId)
    {
        _state.Settings.BypassDomains.RemoveAll(d => d.Id == ruleId);
        SaveAndNotify();
        RefreshPreviewConfig();
        ApplyBypassChangesIfConnected();
    }

    public (bool Ok, string? Error) AddAppBypass(string processName, string? displayName = null, string? executablePath = null)
    {
        var normalized = BypassInputNormalizer.NormalizeProcessName(processName);
        if (string.IsNullOrWhiteSpace(normalized))
            return (false, "Enter a valid process or executable name (e.g., steam.exe).");

        if (_state.Settings.BypassApps.Any(a => a.ProcessName.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
            return (false, $"'{normalized}' is already bypassed.");

        _state.Settings.BypassApps.Insert(0, new BypassAppRule
        {
            ProcessName = normalized,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? normalized : displayName.Trim(),
            ExecutablePath = string.IsNullOrWhiteSpace(executablePath) ? null : executablePath.Trim(),
            Enabled = true
        });

        SaveAndNotify();
        RefreshPreviewConfig();
        ApplyBypassChangesIfConnected();
        StatusMessageChanged?.Invoke($"Added app bypass for {normalized}.");
        return (true, null);
    }

    public void ToggleAppBypass(string ruleId, bool enabled)
    {
        var rule = _state.Settings.BypassApps.FirstOrDefault(a => a.Id == ruleId);
        if (rule == null) return;
        rule.Enabled = enabled;
        SaveAndNotify();
        RefreshPreviewConfig();
        ApplyBypassChangesIfConnected();
    }

    public void RemoveAppBypass(string ruleId)
    {
        _state.Settings.BypassApps.RemoveAll(a => a.Id == ruleId);
        SaveAndNotify();
        RefreshPreviewConfig();
        ApplyBypassChangesIfConnected();
    }

    public IReadOnlyList<RunningAppEntry> GetRunningApps() => _processDiscovery.GetRunningApps();

    public void UpdateSettings(Action<AppSettings> mutate)
    {
        var prevEngine = _state.Settings.Engine;
        var prevTun = _state.Settings.TunMode;
        var prevRouting = _state.Settings.RoutingMode;
        var prevRemoteDns = _state.Settings.RemoteDns;
        var prevDirectDns = _state.Settings.DirectDns;
        var prevAutoFailover = _state.Settings.AutoFailover;
        var prevTlsFragment = _state.Settings.EnableTlsFragment;
        var prevMixedPort = _state.Settings.MixedPort;
        var prevClashPort = _state.Settings.ClashApiPort;

        mutate(_state.Settings);
        EnsureCompatibleEngineForProfile(SelectedProfile, notifyIfSwitched: true);
        SaveAndNotify();
        RefreshPreviewConfig();

        bool requiresReload =
            prevEngine != _state.Settings.Engine ||
            prevTun != _state.Settings.TunMode ||
            prevRouting != _state.Settings.RoutingMode ||
            !string.Equals(prevRemoteDns, _state.Settings.RemoteDns, StringComparison.Ordinal) ||
            !string.Equals(prevDirectDns, _state.Settings.DirectDns, StringComparison.Ordinal) ||
            prevAutoFailover != _state.Settings.AutoFailover ||
            prevTlsFragment != _state.Settings.EnableTlsFragment ||
            prevMixedPort != _state.Settings.MixedPort ||
            prevClashPort != _state.Settings.ClashApiPort;

        if (requiresReload && _connectionState != VpnConnectionState.Disconnected)
        {
            _userRequestedDisconnect = false;
            CancelActiveSession();
            _ = Task.Run(() => StartCoreInternalAsync(isReconnect: true));
        }
    }

    public async Task<string> DownloadCoreAsync()
    {
        var engine = _state.Settings.Engine;
        var label = engine == CoreEngine.Xray ? "Xray" : "sing-box";
        StatusMessageChanged?.Invoke($"Downloading {label} core…");
        var path = await _coreRunner.DownloadCoreAsync(engine, msg => LogReceived?.Invoke($"[CORE] {msg}"));
        StatusMessageChanged?.Invoke($"{label} core installed at {path}");
        DataChanged?.Invoke();
        return path;
    }

    private async Task StartCoreInternalAsync(bool isReconnect, bool forceProxyFallback = false)
    {
        var profile = SelectedProfile;
        if (profile == null)
        {
            StatusMessageChanged?.Invoke("Select or import a server configuration before connecting.");
            return;
        }

        if (EnsureCompatibleEngineForProfile(profile, notifyIfSwitched: true))
        {
            SaveAndNotify();
            RefreshPreviewConfig();
        }

        bool needProxyFallbackRetry = false;
        var (gen, sessionToken) = BeginNewSession();

        await _lifecycleLock.WaitAsync();
        try
        {
            if (_userRequestedDisconnect || sessionToken.IsCancellationRequested) return;

            _isStartingOrReconnecting = true;
            SetConnectionState(isReconnect ? VpnConnectionState.Reconnecting : VpnConnectionState.Connecting);
            StatusMessageChanged?.Invoke(isReconnect
                ? $"Reconnecting to {profile.Name} (attempt #{_reconnectAttempts})…"
                : $"Connecting to {profile.Name}…");

            _coreRunner.Stop();

            var activeEngine = _state.Settings.Engine;
            var engineLabel = activeEngine == CoreEngine.Xray ? "Xray" : "sing-box";
            var corePath = _coreRunner.FindCoreExecutable(activeEngine);
            if (corePath == null)
            {
                LogReceived?.Invoke($"[ENGINE] {engineLabel} core missing; downloading…");
                corePath = await _coreRunner.DownloadCoreAsync(activeEngine, msg => LogReceived?.Invoke($"[CORE] {msg}"), sessionToken);
                DataChanged?.Invoke();
            }

            // Pick diverse healthy backup profiles for failover pool
            var backups = SelectDiverseBackups(profile);
            var candidateNodes = new List<ServerProfile> { profile };
            candidateNodes.AddRange(backups);

            // Resolve server hostnames via OS native DNS & detect active physical DNS so core never stalls
            var resolvedHosts = await NetworkDiagnosticsService.ResolveServerHostsAsync(candidateNodes, timeoutMs: 1500, ct: sessionToken);
            var detectedDns = NetworkDiagnosticsService.GetPhysicalDnsServer();

            var preferredMixedPort = _state.Settings.MixedPort > 0 ? _state.Settings.MixedPort : 10808;
            _activeMixedPort = activeEngine == CoreEngine.Xray
                ? NetworkDiagnosticsService.FindAvailablePortPair(preferredMixedPort)
                : NetworkDiagnosticsService.FindAvailablePort(preferredMixedPort);

            _activeClashPort = NetworkDiagnosticsService.FindAvailablePort(_state.Settings.ClashApiPort > 0 ? _state.Settings.ClashApiPort : 19090);
            if (_activeClashPort == _activeMixedPort || (activeEngine == CoreEngine.Xray && _activeClashPort == _activeMixedPort + 1))
            {
                _activeClashPort = NetworkDiagnosticsService.FindAvailablePort(_activeMixedPort + 2);
            }

            bool effectiveTunMode = activeEngine == CoreEngine.SingBox && !forceProxyFallback && _state.Settings.TunMode;
            if (activeEngine == CoreEngine.Xray && _state.Settings.TunMode)
            {
                LogReceived?.Invoke($"[ENGINE] Xray uses System Proxy mode on desktop; routing via 127.0.0.1:{_activeMixedPort}.");
            }

            var runtimeSettings = new AppSettings
            {
                Engine = activeEngine,
                TunMode = effectiveTunMode,
                RoutingMode = _state.Settings.RoutingMode,
                MixedPort = _activeMixedPort,
                ClashApiPort = _activeClashPort,
                RemoteDns = _state.Settings.RemoteDns,
                DirectDns = _state.Settings.DirectDns,
                SelectedProfileId = _state.Settings.SelectedProfileId,
                MinimizeToTray = _state.Settings.MinimizeToTray,
                AutoReconnect = _state.Settings.AutoReconnect,
                AutoFailover = _state.Settings.AutoFailover,
                KillSwitch = _state.Settings.KillSwitch,
                EnableTlsFragment = _state.Settings.EnableTlsFragment,
                BypassDomains = _state.Settings.BypassDomains,
                BypassApps = _state.Settings.BypassApps
            };

            var json = activeEngine == CoreEngine.Xray
                ? XrayConfigGenerator.Generate(
                    profile,
                    runtimeSettings,
                    androidMode: false,
                    preResolvedHosts: resolvedHosts,
                    detectedDirectDns: detectedDns)
                : SingBoxConfigGenerator.Generate(
                    profile,
                    runtimeSettings,
                    backups,
                    androidMode: false,
                    preResolvedHosts: resolvedHosts,
                    detectedDirectDns: detectedDns);
            _activeConfigJson = json;
            _storage.WriteActiveConfig(json);

            var (ok, msg) = await _coreRunner.StartAsync(corePath, _storage.ActiveConfigPath, effectiveTunMode, activeEngine);
            if (_userRequestedDisconnect || sessionToken.IsCancellationRequested)
            {
                _coreRunner.Stop();
                return;
            }
            if (!ok)
            {
                if (effectiveTunMode)
                {
                    LogReceived?.Invoke($"[WATCHDOG] TUN startup failed ({msg}); switching to System Proxy fallback…");
                    needProxyFallbackRetry = true;
                    return;
                }
                if (isReconnect && _state.Settings.KillSwitch && !_userRequestedDisconnect)
                {
                    EngageKillSwitchHold(effectiveTunMode, msg);
                    return;
                }
                _proxyAdapter.ClearProxy();
                _killSwitchAdapter.Disarm();
                SetConnectionState(VpnConnectionState.Disconnected);
                StatusMessageChanged?.Invoke(msg);
                LogReceived?.Invoke($"[ERROR] {msg}");
                return;
            }

            // Confirm Clash API comes online when TUN mode was requested (handles UAC/Wintun failures)
            if (effectiveTunMode)
            {
                bool ready = false;
                for (int i = 0; i < 12 && !ready && !_userRequestedDisconnect && !sessionToken.IsCancellationRequested; i++)
                {
                    await Task.Delay(200, sessionToken);
                    ready = await _clashApi.IsReadyAsync(_activeClashPort, sessionToken);
                }
                if (!ready && !_coreRunner.IsRunning && !_userRequestedDisconnect && !sessionToken.IsCancellationRequested)
                {
                    LogReceived?.Invoke("[WATCHDOG] Elevated TUN exited during startup; falling back to System Proxy mode…");
                    needProxyFallbackRetry = true;
                    return;
                }
            }

            if (!effectiveTunMode)
            {
                _proxyAdapter.SetProxy("127.0.0.1", _activeMixedPort, _state.Settings.BypassDomains, _state.Settings.RoutingMode);
                if (_state.Settings.KillSwitch)
                {
                    _killSwitchAdapter.Arm(resolvedHosts.Values.SelectMany(v => v).FirstOrDefault(), tunMode: false);
                }
                LogReceived?.Invoke($"[ENGINE] System proxy active on 127.0.0.1:{_activeMixedPort}");
            }
            else
            {
                _proxyAdapter.ClearProxy();
                if (_state.Settings.KillSwitch)
                {
                    _killSwitchAdapter.Arm(resolvedHosts.Values.SelectMany(v => v).FirstOrDefault(), tunMode: true);
                }
                LogReceived?.Invoke("[ENGINE] TUN VPN tunnel active.");
            }

            _connectedAtUtc = DateTime.UtcNow;
            _lastWatchdogTickUtc = DateTime.UtcNow;
            _lastHealthProbeUtc = DateTime.UtcNow;
            _lastTotalUp = 0;
            _lastTotalDown = 0;
            _consecutiveHealthFailures = 0;

            _telemetry = new VpnTelemetry
            {
                ActiveServerName = profile.Name,
                ActiveServerProtocol = profile.ProtocolBadge,
                ReconnectCount = _reconnectAttempts
            };

            SetConnectionState(VpnConnectionState.Connected);
            TelemetryUpdated?.Invoke(_telemetry);
            StatusMessageChanged?.Invoke($"Connected to {profile.Name} ({(effectiveTunMode ? "TUN VPN" : "System Proxy")} · {engineLabel})");

            // Start 1-second telemetry & watchdog loop
            _watchdogTimer.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

            // Post-connect verification: if primary stalls right after connect, auto-rotate to fastest reachable node
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1500, sessionToken);
                    if (sessionToken.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != gen ||
                        _userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;

                    var d = await ProbeActiveTunnelDelayAsync(timeoutMs: 5000, ct: sessionToken);
                    if (d <= 0 && !sessionToken.IsCancellationRequested && Interlocked.Read(ref _connectionGeneration) == gen &&
                        !_userRequestedDisconnect && _connectionState == VpnConnectionState.Connected)
                    {
                        await Task.Delay(1200, sessionToken);
                        if (sessionToken.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != gen ||
                            _userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;
                        d = await ProbeActiveTunnelDelayAsync(timeoutMs: 5000, ct: sessionToken);
                    }

                    if (sessionToken.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != gen ||
                        _userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;

                    if (d > 0)
                    {
                        _telemetry.LatencyMs = d;
                        TelemetryUpdated?.Invoke(_telemetry);
                        if (!_updateCheckCompleted)
                        {
                            await CheckForUpdatesAsync(sessionToken);
                        }
                    }
                    else if (_state.Settings.AutoReconnect && _state.Settings.AutoFailover && _state.Profiles.Count > 1)
                    {
                        LogReceived?.Invoke("[WATCHDOG] Active pool unresponsive; scanning servers for fastest reachable node…");
                        await PingService.PingAllAsync(_state.Profiles, ct: sessionToken);
                        if (sessionToken.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != gen ||
                            _userRequestedDisconnect) return;

                        var fastestAlive = _state.Profiles
                            .Where(p => p.Id != profile.Id && p.LatencyMs is > 0)
                            .OrderBy(p => p.LatencyMs!.Value)
                            .FirstOrDefault();
                        if (fastestAlive != null)
                        {
                            _state.Settings.SelectedProfileId = fastestAlive.Id;
                            EnsureCompatibleEngineForProfile(fastestAlive, notifyIfSwitched: true);
                            SaveAndNotify();
                            RefreshPreviewConfig();
                        }
                        await TriggerAutoReconnectAsync("Primary unreachable on current network", gen, sessionToken);
                    }
                }
                catch (OperationCanceledException) { }
            }, sessionToken);
        }
        catch (OperationCanceledException)
        {
            if (_userRequestedDisconnect) _coreRunner.Stop();
            LogReceived?.Invoke("[ENGINE] Previous connection attempt superseded.");
        }
        catch (Exception ex)
        {
            if (!forceProxyFallback && _state.Settings.TunMode && _state.Settings.Engine == CoreEngine.SingBox)
            {
                LogReceived?.Invoke($"[WATCHDOG] TUN initialization error ({ex.Message}); retrying via System Proxy…");
                needProxyFallbackRetry = true;
                return;
            }
            _coreRunner.Stop();
            if (isReconnect && _state.Settings.KillSwitch && !_userRequestedDisconnect)
            {
                EngageKillSwitchHold(_state.Settings.TunMode, ex.Message);
                return;
            }
            _proxyAdapter.ClearProxy();
            _killSwitchAdapter.Disarm();
            SetConnectionState(VpnConnectionState.Disconnected);
            StatusMessageChanged?.Invoke($"Connection error: {ex.Message}");
            LogReceived?.Invoke($"[ERROR] {ex.Message}");
        }
        finally
        {
            _isStartingOrReconnecting = false;
            _lifecycleLock.Release();
        }

        if (needProxyFallbackRetry && !_userRequestedDisconnect && !sessionToken.IsCancellationRequested)
        {
            await StartCoreInternalAsync(isReconnect: true, forceProxyFallback: true);
        }
    }

    private void OnCoreProcessExited(int exitCode)
    {
        if (_userRequestedDisconnect || _isStartingOrReconnecting) return;

        var gen = Interlocked.Read(ref _connectionGeneration);
        var sessionCt = _sessionCts?.Token ?? CancellationToken.None;
        var engineLabel = _state.Settings.Engine == CoreEngine.Xray ? "Xray" : "sing-box";
        LogReceived?.Invoke($"[WATCHDOG] {engineLabel} exited unexpectedly (code {exitCode}).");
        if (_state.Settings.AutoReconnect)
        {
            _ = TriggerAutoReconnectAsync("Core process stopped unexpectedly", gen, sessionCt);
        }
        else if (_state.Settings.KillSwitch)
        {
            _watchdogTimer.Change(Timeout.Infinite, Timeout.Infinite);
            EngageKillSwitchHold(_state.Settings.TunMode, $"core exited (code {exitCode})");
        }
        else
        {
            _watchdogTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _proxyAdapter.ClearProxy();
            _killSwitchAdapter.Disarm();
            SetConnectionState(VpnConnectionState.Disconnected);
            StatusMessageChanged?.Invoke($"{engineLabel} exited (code {exitCode}).");
        }
    }

    private void EngageKillSwitchHold(bool tunMode, string reason)
    {
        if (!tunMode && _activeMixedPort > 0)
        {
            _proxyAdapter.SetProxy("127.0.0.1", _activeMixedPort, _state.Settings.BypassDomains, _state.Settings.RoutingMode);
        }
        _killSwitchAdapter.Arm(null, tunMode);
        SetConnectionState(VpnConnectionState.Reconnecting);
        StatusMessageChanged?.Invoke("Kill Switch active — internet blocked. Click Disconnect to restore.");
        LogReceived?.Invoke($"[KILL SWITCH] Internet blocked ({reason}). Waiting for explicit Disconnect.");
    }

    private void OnNetworkChanged()
    {
        if (_userRequestedDisconnect || _connectionState == VpnConnectionState.Disconnected) return;
        if ((DateTime.UtcNow - _lastNetworkChangeEventUtc).TotalSeconds < 4) return;
        _lastNetworkChangeEventUtc = DateTime.UtcNow;

        var gen = Interlocked.Read(ref _connectionGeneration);
        var sessionCt = _sessionCts?.Token ?? CancellationToken.None;
        LogReceived?.Invoke("[WATCHDOG] Network interface change detected; refreshing tunnel sockets…");
        _ = Task.Run(async () =>
        {
            try
            {
                var isXray = _state.Settings.Engine == CoreEngine.Xray;
                var clashPort = ActiveClashPort;
                if (!isXray) await _clashApi.CloseAllConnectionsAsync(clashPort, sessionCt);
                await Task.Delay(900, sessionCt);
                if (sessionCt.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != gen ||
                    _userRequestedDisconnect || _connectionState == VpnConnectionState.Disconnected) return;
                var delay = await ProbeActiveTunnelDelayAsync(timeoutMs: 3500, ct: sessionCt);
                if (sessionCt.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != gen ||
                    _userRequestedDisconnect || _connectionState == VpnConnectionState.Disconnected) return;
                if (delay <= 0 && _state.Settings.AutoReconnect)
                {
                    await TriggerAutoReconnectAsync("Network interface switched", gen, sessionCt);
                }
                else if (delay > 0)
                {
                    _telemetry.LatencyMs = delay;
                    TelemetryUpdated?.Invoke(_telemetry);
                    LogReceived?.Invoke($"[WATCHDOG] Soft recovery succeeded ({delay} ms).");
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private async void OnWatchdogTick(object? state)
    {
        if (Interlocked.CompareExchange(ref _watchdogRunning, 1, 0) != 0) return;
        try
        {
            if (_userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;

            var gen = Interlocked.Read(ref _connectionGeneration);
            var sessionCt = _sessionCts?.Token ?? CancellationToken.None;
            var now = DateTime.UtcNow;
            var drift = (now - _lastWatchdogTickUtc).TotalSeconds;
            _lastWatchdogTickUtc = now;

            var clashPort = ActiveClashPort;
            var isXray = _state.Settings.Engine == CoreEngine.Xray;

            // Detect OS sleep/hibernate wake-up: try soft socket flush first
            if (drift > 12 && _state.Settings.AutoReconnect)
            {
                LogReceived?.Invoke($"[WATCHDOG] System wake detected ({drift:0}s pause); refreshing tunnel sockets…");
                if (!isXray) await _clashApi.CloseAllConnectionsAsync(clashPort, sessionCt);
                await Task.Delay(800, sessionCt);
                if (sessionCt.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != gen ||
                    _userRequestedDisconnect) return;
                var wakeProbe = await ProbeActiveTunnelDelayAsync(timeoutMs: 3500, ct: sessionCt);
                if (wakeProbe <= 0 && !sessionCt.IsCancellationRequested &&
                    Interlocked.Read(ref _connectionGeneration) == gen && !_userRequestedDisconnect)
                {
                    await TriggerAutoReconnectAsync("System resumed from sleep", gen, sessionCt);
                }
                return;
            }

            // Poll traffic stats from Clash API (sing-box) or update uptime (xray)
            if (!isXray)
            {
                var snap = await _clashApi.GetTrafficSnapshotAsync(clashPort, sessionCt);
                if (snap != null)
                {
                    var upDiff = _lastTotalUp > 0 ? Math.Max(0, snap.TotalUpBytes - _lastTotalUp) : 0;
                    var downDiff = _lastTotalDown > 0 ? Math.Max(0, snap.TotalDownBytes - _lastTotalDown) : 0;
                    _lastTotalUp = snap.TotalUpBytes;
                    _lastTotalDown = snap.TotalDownBytes;

                    _telemetry.UploadBps = upDiff;
                    _telemetry.DownloadBps = downDiff;
                    _telemetry.TotalUpBytes = snap.TotalUpBytes;
                    _telemetry.TotalDownBytes = snap.TotalDownBytes;
                    _telemetry.ActiveConnections = snap.ActiveConnections;
                    _telemetry.Uptime = now - _connectedAtUtc;
                    _telemetry.ReconnectCount = _reconnectAttempts;
                    TelemetryUpdated?.Invoke(_telemetry);
                }
            }
            else
            {
                _telemetry.Uptime = now - _connectedAtUtc;
                _telemetry.ReconnectCount = _reconnectAttempts;
                TelemetryUpdated?.Invoke(_telemetry);
            }

            // Every 12 seconds, run dual-stage health probe so transient packet loss never drops VPN
            if ((now - _connectedAtUtc).TotalSeconds > 5 && (now - _lastHealthProbeUtc).TotalSeconds >= 12)
            {
                _lastHealthProbeUtc = now;
                var probe = await ProbeActiveTunnelDelayAsync(timeoutMs: 4000, ct: sessionCt);
                if (probe <= 0 && !sessionCt.IsCancellationRequested && Interlocked.Read(ref _connectionGeneration) == gen)
                {
                    await Task.Delay(1200, sessionCt);
                    if (sessionCt.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != gen ||
                        _userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;
                    probe = await ProbeActiveTunnelDelayAsync(timeoutMs: 4000, ct: sessionCt);
                }

                if (sessionCt.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != gen ||
                    _userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;

                if (probe > 0)
                {
                    _consecutiveHealthFailures = 0;
                    _telemetry.LatencyMs = probe;
                    TelemetryUpdated?.Invoke(_telemetry);
                }
                else
                {
                    _consecutiveHealthFailures++;
                    if (_consecutiveHealthFailures < 2)
                    {
                        LogReceived?.Invoke($"[WATCHDOG] Health probe missed ({_consecutiveHealthFailures}/2); retrying next cycle without interrupting active connections.");
                    }
                    else
                    {
                        LogReceived?.Invoke($"[WATCHDOG] Health probe failed ({_consecutiveHealthFailures}/2); flushing stale sockets…");
                        if (!isXray) await _clashApi.CloseAllConnectionsAsync(clashPort, sessionCt);
                        if (_state.Settings.AutoReconnect)
                        {
                            await TriggerAutoReconnectAsync("Tunnel health check stalled", gen, sessionCt);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogReceived?.Invoke($"[WATCHDOG] Tick error: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _watchdogRunning, 0);
        }
    }

    private async Task TriggerAutoReconnectAsync(string reason, long expectedGen, CancellationToken sessionCt)
    {
        if (_userRequestedDisconnect || _isStartingOrReconnecting ||
            sessionCt.IsCancellationRequested || Interlocked.Read(ref _connectionGeneration) != expectedGen)
            return;

        if (Interlocked.CompareExchange(ref _reconnectPending, 1, 0) != 0) return;
        try
        {
            _reconnectAttempts++;
            var backoffMs = Math.Min(10000, 1000 * (int)Math.Pow(2, Math.Min(3, _reconnectAttempts - 1)));
            LogReceived?.Invoke($"[WATCHDOG] Reconnecting ({reason}) in {backoffMs}ms…");
            SetConnectionState(VpnConnectionState.Reconnecting);
            StatusMessageChanged?.Invoke($"Connection interrupted ({reason}). Reconnecting…");

            try
            {
                await Task.Delay(backoffMs, sessionCt);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_userRequestedDisconnect || sessionCt.IsCancellationRequested ||
                Interlocked.Read(ref _connectionGeneration) != expectedGen)
                return;

            // If repeated reconnects fail and AutoFailover is enabled, rotate to fastest reachable backup
            if (_reconnectAttempts >= 3 && _state.Settings.AutoFailover && _state.Profiles.Count > 1)
            {
                var backup = _state.Profiles
                    .Where(p => p.Id != SelectedProfile?.Id)
                    .OrderBy(p => p.LatencyMs is > 0 ? p.LatencyMs.Value : int.MaxValue)
                    .FirstOrDefault();
                if (backup != null)
                {
                    LogReceived?.Invoke($"[WATCHDOG] Rotating to backup server: {backup.Name}");
                    _state.Settings.SelectedProfileId = backup.Id;
                    EnsureCompatibleEngineForProfile(backup, notifyIfSwitched: true);
                    SaveAndNotify();
                    RefreshPreviewConfig();
                }
            }

            await StartCoreInternalAsync(isReconnect: true);
        }
        finally
        {
            Interlocked.Exchange(ref _reconnectPending, 0);
        }
    }

    private void ApplyBypassChangesIfConnected()
    {
        if (_connectionState != VpnConnectionState.Connected) return;
        _ = Task.Run(async () =>
        {
            _userRequestedDisconnect = false;
            CancelActiveSession();
            await StartCoreInternalAsync(isReconnect: true);
        });
    }

    private List<ServerProfile> SelectDiverseBackups(ServerProfile primary)
    {
        if (!_state.Settings.AutoFailover) return [];
        var candidates = _state.Profiles
            .Where(p => p.Id != primary.Id && !p.Protocol.IsEndpointProtocol())
            .OrderBy(p => p.LatencyMs is > 0 ? p.LatencyMs.Value : (p.LatencyMs == null ? int.MaxValue - 1 : int.MaxValue))
            .ToList();

        // Pick one of each distinct (ProtocolBadge, Port) pair first so Reality 9090, TLS 8443, etc. all participate
        var picked = new List<ServerProfile>();
        foreach (var group in candidates.GroupBy(c => (c.ProtocolBadge, c.Port)))
        {
            picked.Add(group.First());
            if (picked.Count >= 15) return picked;
        }
        foreach (var c in candidates)
        {
            if (picked.All(x => x.Id != c.Id)) picked.Add(c);
            if (picked.Count >= 15) break;
        }
        return picked;
    }

    private (long Generation, CancellationToken Token) BeginNewSession()
    {
        var gen = Interlocked.Increment(ref _connectionGeneration);
        var nextCts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _sessionCts, nextCts);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
        return (gen, nextCts.Token);
    }

    private void CancelActiveSession()
    {
        Interlocked.Increment(ref _connectionGeneration);
        var prev = Interlocked.Exchange(ref _sessionCts, null);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
    }

    private bool EnsureCompatibleEngineForProfile(ServerProfile? profile, bool notifyIfSwitched)
    {
        if (profile == null || _state.Settings.Engine != CoreEngine.Xray)
            return false;

        if (XrayConfigGenerator.IsSupported(profile))
        {
            try
            {
                _ = XrayConfigGenerator.Generate(profile, _state.Settings);
                return false;
            }
            catch { }
        }

        _state.Settings.Engine = CoreEngine.SingBox;
        if (notifyIfSwitched)
        {
            var notice = $"Switched core engine to sing-box ({profile.ProtocolBadge} is not supported by Xray-core).";
            StatusMessageChanged?.Invoke(notice);
            LogReceived?.Invoke($"[ENGINE] {notice}");
        }
        return true;
    }

    private void RefreshPreviewConfig()
    {
        if (SelectedProfile == null)
        {
            _activeConfigJson = string.Empty;
            return;
        }
        if (_state.Settings.Engine == CoreEngine.Xray)
        {
            try
            {
                if (XrayConfigGenerator.IsSupported(SelectedProfile))
                {
                    _activeConfigJson = XrayConfigGenerator.Generate(SelectedProfile, _state.Settings);
                    return;
                }
            }
            catch { }

            _state.Settings.Engine = CoreEngine.SingBox;
        }
        _activeConfigJson = SingBoxConfigGenerator.Generate(SelectedProfile, _state.Settings, SelectDiverseBackups(SelectedProfile));
    }

    private void SetConnectionState(VpnConnectionState next)
    {
        _connectionState = next;
        StateChanged?.Invoke(next);
    }

    private void SaveAndNotify()
    {
        _storage.Save(_state);
        DataChanged?.Invoke();
    }

    public void Dispose()
    {
        _userRequestedDisconnect = true;
        CancelActiveSession();
        _watchdogTimer.Dispose();
        _networkChangeSource.Dispose();
        _coreRunner.Dispose();
        _proxyAdapter.ClearProxy();
        _killSwitchAdapter.Disarm();
        _lifecycleLock.Dispose();
    }
}
