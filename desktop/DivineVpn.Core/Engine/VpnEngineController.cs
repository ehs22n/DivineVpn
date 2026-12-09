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
    private long _lastTotalUp;
    private long _lastTotalDown;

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
        RefreshPreviewConfig();
        DataChanged?.Invoke();

        splashProgress?.Report("Preparing embedded sing-box core…");
        await Task.Run(() => _ = _coreRunner.FindCoreExecutable(), ct);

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
        _state.Settings.SelectedProfileId = profileId;
        SaveAndNotify();
        RefreshPreviewConfig();

        if (_connectionState is VpnConnectionState.Connected or VpnConnectionState.Reconnecting)
        {
            _userRequestedDisconnect = false;
            await StartCoreInternalAsync(isReconnect: false);
        }
    }

    public async Task<int> PasteAndConnectAsync(string rawText)
    {
        var count = ImportText(rawText);
        if (count > 0 && _state.Profiles.Count > 0)
        {
            _state.Settings.SelectedProfileId = _state.Profiles[0].Id;
            SaveAndNotify();
            RefreshPreviewConfig();
            _userRequestedDisconnect = false;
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
            SaveAndNotify();
            RefreshPreviewConfig();
            _userRequestedDisconnect = false;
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

    private Task<int> ProbeActiveTunnelDelayAsync(int timeoutMs = 5000)
    {
        if (_state.Settings.Engine == CoreEngine.Xray)
        {
            var port = _activeMixedPort > 0 ? _activeMixedPort : (_state.Settings.MixedPort > 0 ? _state.Settings.MixedPort : 10808);
            return PingService.TestHttpProxyDelayAsync(port, timeoutMs);
        }
        return _clashApi.TestProxyDelayAsync(ActiveClashPort, timeoutMs: timeoutMs);
    }

    public async Task AddOrUpdateSubscriptionAsync(string url, string? customName = null, string? existingId = null)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        StatusMessageChanged?.Invoke("Fetching subscription…");
        var result = await _subscriptionService.FetchAsync(url, existingId, customName);
        _state.Subscriptions.RemoveAll(s => s.Id == result.Group.Id);
        _state.Subscriptions.Insert(0, result.Group);

        _state.Profiles.RemoveAll(p => p.SubscriptionId == result.Group.Id);
        _state.Profiles.AddRange(result.Profiles);

        if (SelectedProfile == null && result.Profiles.Count > 0)
        {
            _state.Settings.SelectedProfileId = result.Profiles[0].Id;
        }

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
        mutate(_state.Settings);
        SaveAndNotify();
        RefreshPreviewConfig();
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

        bool needProxyFallbackRetry = false;

        await _lifecycleLock.WaitAsync();
        try
        {
            if (_userRequestedDisconnect) return;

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
                corePath = await _coreRunner.DownloadCoreAsync(activeEngine, msg => LogReceived?.Invoke($"[CORE] {msg}"));
                DataChanged?.Invoke();
            }

            // Pick diverse healthy backup profiles for native sing-box urltest auto-failover
            var backups = SelectDiverseBackups(profile);
            var candidateNodes = new List<ServerProfile> { profile };
            candidateNodes.AddRange(backups);

            // Resolve server hostnames via OS native DNS & detect active physical DNS so sing-box never stalls
            var resolvedHosts = await NetworkDiagnosticsService.ResolveServerHostsAsync(candidateNodes, timeoutMs: 1500);
            var detectedDns = NetworkDiagnosticsService.GetPhysicalDnsServer();

            _activeMixedPort = NetworkDiagnosticsService.FindAvailablePort(_state.Settings.MixedPort > 0 ? _state.Settings.MixedPort : 10808);
            _activeClashPort = NetworkDiagnosticsService.FindAvailablePort(_state.Settings.ClashApiPort > 0 ? _state.Settings.ClashApiPort : 19090);
            if (_activeClashPort == _activeMixedPort)
            {
                _activeClashPort = NetworkDiagnosticsService.FindAvailablePort(_activeMixedPort + 1);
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
                for (int i = 0; i < 12 && !ready && !_userRequestedDisconnect; i++)
                {
                    await Task.Delay(200);
                    ready = await _clashApi.IsReadyAsync(_activeClashPort);
                }
                if (!ready && !_coreRunner.IsRunning && !_userRequestedDisconnect)
                {
                    LogReceived?.Invoke("[WATCHDOG] Elevated TUN exited during startup; falling back to System Proxy mode…");
                    needProxyFallbackRetry = true;
                    return;
                }
            }

            if (!effectiveTunMode)
            {
                _proxyAdapter.SetProxy("127.0.0.1", _activeMixedPort, _state.Settings.BypassDomains);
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
                await Task.Delay(1500);
                if (_userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;
                var d = await ProbeActiveTunnelDelayAsync(timeoutMs: 5000);
                if (d <= 0 && !_userRequestedDisconnect && _connectionState == VpnConnectionState.Connected)
                {
                    await Task.Delay(1200);
                    if (_userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;
                    d = await ProbeActiveTunnelDelayAsync(timeoutMs: 5000);
                }
                if (d > 0)
                {
                    _telemetry.LatencyMs = d;
                    TelemetryUpdated?.Invoke(_telemetry);
                    if (!_updateCheckCompleted)
                    {
                        await CheckForUpdatesAsync();
                    }
                }
                else if (_state.Settings.AutoReconnect && _state.Settings.AutoFailover && _state.Profiles.Count > 1)
                {
                    LogReceived?.Invoke("[WATCHDOG] Active pool unresponsive; scanning servers for fastest reachable node…");
                    await PingService.PingAllAsync(_state.Profiles);
                    var fastestAlive = _state.Profiles
                        .Where(p => p.Id != profile.Id && p.LatencyMs is > 0)
                        .OrderBy(p => p.LatencyMs!.Value)
                        .FirstOrDefault();
                    if (fastestAlive != null)
                    {
                        _state.Settings.SelectedProfileId = fastestAlive.Id;
                        SaveAndNotify();
                    }
                    await TriggerAutoReconnectAsync("Primary unreachable on current network");
                }
            });
        }
        catch (Exception ex)
        {
            if (!forceProxyFallback && _state.Settings.TunMode)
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

        if (needProxyFallbackRetry && !_userRequestedDisconnect)
        {
            await StartCoreInternalAsync(isReconnect: true, forceProxyFallback: true);
        }
    }

    private void OnCoreProcessExited(int exitCode)
    {
        if (_userRequestedDisconnect || _isStartingOrReconnecting) return;

        LogReceived?.Invoke($"[WATCHDOG] sing-box exited unexpectedly (code {exitCode}).");
        if (_state.Settings.AutoReconnect)
        {
            _ = TriggerAutoReconnectAsync("Core process stopped unexpectedly");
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
            StatusMessageChanged?.Invoke($"sing-box exited (code {exitCode}).");
        }
    }

    private void EngageKillSwitchHold(bool tunMode, string reason)
    {
        if (!tunMode && _activeMixedPort > 0)
        {
            _proxyAdapter.SetProxy("127.0.0.1", _activeMixedPort, _state.Settings.BypassDomains);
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

        LogReceived?.Invoke("[WATCHDOG] Network interface change detected; flushing stale sockets…");
        _ = Task.Run(async () =>
        {
            var clashPort = ActiveClashPort;
            await _clashApi.CloseAllConnectionsAsync(clashPort);
            await Task.Delay(900);
            if (_userRequestedDisconnect || _connectionState == VpnConnectionState.Disconnected) return;
            var delay = await _clashApi.TestProxyDelayAsync(clashPort, timeoutMs: 3500);
            if (delay <= 0 && _state.Settings.AutoReconnect)
            {
                await TriggerAutoReconnectAsync("Network interface switched");
            }
            else if (delay > 0)
            {
                _telemetry.LatencyMs = delay;
                TelemetryUpdated?.Invoke(_telemetry);
                LogReceived?.Invoke($"[WATCHDOG] Soft recovery succeeded ({delay} ms).");
            }
        });
    }

    private async void OnWatchdogTick(object? state)
    {
        if (_userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;

        var now = DateTime.UtcNow;
        var drift = (now - _lastWatchdogTickUtc).TotalSeconds;
        _lastWatchdogTickUtc = now;

        var clashPort = ActiveClashPort;
        var isXray = _state.Settings.Engine == CoreEngine.Xray;

        // Detect OS sleep/hibernate wake-up: try soft socket flush first
        if (drift > 12 && _state.Settings.AutoReconnect)
        {
            LogReceived?.Invoke($"[WATCHDOG] System wake detected ({drift:0}s pause); refreshing tunnel sockets…");
            if (!isXray) await _clashApi.CloseAllConnectionsAsync(clashPort);
            await Task.Delay(800);
            var wakeProbe = await ProbeActiveTunnelDelayAsync(timeoutMs: 3500);
            if (wakeProbe <= 0)
            {
                await TriggerAutoReconnectAsync("System resumed from sleep");
            }
            return;
        }

        // Poll traffic stats from Clash API (sing-box) or update uptime (xray)
        if (!isXray)
        {
            var snap = await _clashApi.GetTrafficSnapshotAsync(clashPort);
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
        var uptimeSec = (int)(now - _connectedAtUtc).TotalSeconds;
        if (uptimeSec > 5 && uptimeSec % 12 == 0)
        {
            var probe = await ProbeActiveTunnelDelayAsync(timeoutMs: 4000);
            if (probe <= 0)
            {
                await Task.Delay(1200);
                if (_userRequestedDisconnect || _connectionState != VpnConnectionState.Connected) return;
                probe = await ProbeActiveTunnelDelayAsync(timeoutMs: 4000);
            }

            if (probe > 0)
            {
                _consecutiveHealthFailures = 0;
                _telemetry.LatencyMs = probe;
                TelemetryUpdated?.Invoke(_telemetry);
            }
            else
            {
                _consecutiveHealthFailures++;
                LogReceived?.Invoke($"[WATCHDOG] Health probe failed ({_consecutiveHealthFailures}/2); flushing stale sockets…");
                await _clashApi.CloseAllConnectionsAsync(clashPort);
                if (_consecutiveHealthFailures >= 2 && _state.Settings.AutoReconnect)
                {
                    await TriggerAutoReconnectAsync("Tunnel health check stalled");
                }
            }
        }
    }

    private async Task TriggerAutoReconnectAsync(string reason)
    {
        if (_userRequestedDisconnect || _isStartingOrReconnecting) return;

        _reconnectAttempts++;
        var backoffMs = Math.Min(10000, 1000 * (int)Math.Pow(2, Math.Min(3, _reconnectAttempts - 1)));
        LogReceived?.Invoke($"[WATCHDOG] Reconnecting ({reason}) in {backoffMs}ms…");
        SetConnectionState(VpnConnectionState.Reconnecting);
        StatusMessageChanged?.Invoke($"Connection interrupted ({reason}). Reconnecting…");

        await Task.Delay(backoffMs);
        if (_userRequestedDisconnect) return;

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
                SaveAndNotify();
            }
        }

        await StartCoreInternalAsync(isReconnect: true);
    }

    private void ApplyBypassChangesIfConnected()
    {
        if (_connectionState != VpnConnectionState.Connected) return;
        _ = Task.Run(async () =>
        {
            _userRequestedDisconnect = false;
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

    private void RefreshPreviewConfig()
    {
        if (SelectedProfile == null)
        {
            _activeConfigJson = string.Empty;
            return;
        }
        _activeConfigJson = _state.Settings.Engine == CoreEngine.Xray
            ? XrayConfigGenerator.Generate(SelectedProfile, _state.Settings)
            : SingBoxConfigGenerator.Generate(SelectedProfile, _state.Settings, SelectDiverseBackups(SelectedProfile));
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
        _watchdogTimer.Dispose();
        _networkChangeSource.Dispose();
        _coreRunner.Dispose();
        _proxyAdapter.ClearProxy();
        _killSwitchAdapter.Disarm();
        _lifecycleLock.Dispose();
    }
}
