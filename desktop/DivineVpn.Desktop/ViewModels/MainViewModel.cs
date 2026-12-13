using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using DivineVpn.Core.Engine;
using DivineVpn.Core.Models;
using Avalonia.Threading;

namespace DivineVpn.Desktop.ViewModels;

public enum NavTab
{
    Overview,
    Servers,
    Bypass,
    Subscriptions,
    Logs,
    Settings
}

public sealed class ServerItemViewModel
{
    public ServerProfile Model { get; }
    public bool IsSelected { get; }

    public ServerItemViewModel(ServerProfile model, bool isSelected)
    {
        Model = model;
        IsSelected = isSelected;
    }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public string ProtocolBadge => Model.ProtocolBadge;
    public string EndpointDisplay => Model.EndpointDisplay;
    public string TransportInfo => Model.Protocol switch
    {
        ProxyProtocol.WireGuard => $"MTU {Model.WgMtu}",
        ProxyProtocol.OpenConnect => "ANYCONNECT · TLS",
        ProxyProtocol.Ssh => "SSHv2 TUNNEL",
        ProxyProtocol.Tailscale => "MESH WG",
        ProxyProtocol.ShadowTls => $"v{Model.ShadowTlsVersion} · TLS",
        _ => $"{Model.Network.ToUpperInvariant()} · {Model.Security.ToUpperInvariant()}"
    };

    public string ProtocolBadgeBg => Model.Protocol switch
    {
        ProxyProtocol.Vless when string.Equals(Model.Security, "reality", StringComparison.OrdinalIgnoreCase) => "#EEF2FF",
        ProxyProtocol.Vless => "#E0F2FE",
        ProxyProtocol.Hysteria2 => "#FEF3C7",
        ProxyProtocol.WireGuard => "#D1FAE5",
        ProxyProtocol.Trojan => "#FFE4E6",
        ProxyProtocol.Tuic => "#F3E8FF",
        ProxyProtocol.OpenConnect => "#E0E7FF",
        ProxyProtocol.Ssh => "#CCFBF1",
        ProxyProtocol.AnyTls => "#FCE7F3",
        ProxyProtocol.ShadowTls => "#F3E8FF",
        ProxyProtocol.Tailscale => "#ECFDF5",
        _ => "#F1F5F9"
    };

    public string ProtocolBadgeFg => Model.Protocol switch
    {
        ProxyProtocol.Vless when string.Equals(Model.Security, "reality", StringComparison.OrdinalIgnoreCase) => "#4338CA",
        ProxyProtocol.Vless => "#0369A1",
        ProxyProtocol.Hysteria2 => "#B45309",
        ProxyProtocol.WireGuard => "#047857",
        ProxyProtocol.Trojan => "#BE123C",
        ProxyProtocol.Tuic => "#7E22CE",
        ProxyProtocol.OpenConnect => "#3730A3",
        ProxyProtocol.Ssh => "#0F766E",
        ProxyProtocol.AnyTls => "#9D174D",
        ProxyProtocol.ShadowTls => "#6B21A8",
        ProxyProtocol.Tailscale => "#065F46",
        _ => "#334155"
    };

    public string LatencyDisplay => Model.LatencyMs switch
    {
        null => "—",
        < 0 => "Timeout",
        var ms => $"{ms} ms"
    };

    public string LatencyColor => Model.LatencyMs switch
    {
        null => "#64748B",
        < 0 => "#DC2626",
        < 180 => "#059669",
        < 450 => "#D97706",
        _ => "#DC2626"
    };

    public string LatencyBg => Model.LatencyMs switch
    {
        null => "#F8FAFC",
        < 0 => "#FEF2F2",
        < 180 => "#ECFDF5",
        < 450 => "#FFFBEB",
        _ => "#FEF2F2"
    };
}

public sealed class SubscriptionItemViewModel
{
    public SubscriptionGroup Model { get; }
    public int ServerCount { get; }

    public SubscriptionItemViewModel(SubscriptionGroup model, int serverCount)
    {
        Model = model;
        ServerCount = serverCount;
    }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public string Url => Model.Url;
    public string LastUpdatedDisplay => $"Synced {Model.LastUpdated.ToLocalTime():MMM d, HH:mm}";

    public string QuotaDisplay
    {
        get
        {
            if (Model.TotalBytes is > 0)
            {
                var used = (Model.UploadBytes ?? 0) + (Model.DownloadBytes ?? 0);
                return $"{FormatBytes(used)} / {FormatBytes(Model.TotalBytes.Value)} · {ServerCount} nodes";
            }
            return $"{ServerCount} nodes";
        }
    }

    private static string FormatBytes(long bytes)
    {
        double v = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.##} {units[i]}";
    }
}

public sealed class BypassDomainItemViewModel
{
    public BypassDomainRule Model { get; }
    public BypassDomainItemViewModel(BypassDomainRule model) => Model = model;

    public string Id => Model.Id;
    public string Pattern => Model.IncludeSubdomains ? $"*.{Model.Pattern} & {Model.Pattern}" : Model.Pattern;
    public string ScopeBadge => Model.IncludeSubdomains ? "DOMAIN + SUBDOMAINS" : "EXACT HOST";
    public string Note => Model.Note ?? string.Empty;
    public bool HasNote => !string.IsNullOrWhiteSpace(Model.Note);
    public bool Enabled => Model.Enabled;
}

public sealed class BypassAppItemViewModel
{
    public BypassAppRule Model { get; }
    public BypassAppItemViewModel(BypassAppRule model) => Model = model;

    public string Id => Model.Id;
    public string ProcessName => Model.ProcessName;
    public string DisplayName => Model.DisplayName;
    public string ExecutablePath => string.IsNullOrWhiteSpace(Model.ExecutablePath) ? "Process name rule" : Model.ExecutablePath!;
    public bool Enabled => Model.Enabled;
}

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IVpnEngineController _engine;
    private const int SparklineCapacity = 48;

    private NavTab _activeTab = NavTab.Overview;
    private VpnConnectionState _connState = VpnConnectionState.Disconnected;
    private VpnTelemetry _telemetry = new();

    private readonly List<double> _downSamples = Enumerable.Repeat(0.0, SparklineCapacity).ToList();
    private readonly List<double> _upSamples = Enumerable.Repeat(0.0, SparklineCapacity).ToList();
    private int _sparklineRevision;
    private long _peakDownBps;

    private string _searchQuery = string.Empty;
    private string _statusMessage = "Ready — paste a config link or select a server to connect.";
    private string _manualConfigInput = string.Empty;
    private bool _isManualImportOpen;
    private string _newSubName = string.Empty;
    private string _newSubUrl = string.Empty;

    private string _bypassDomainInput = string.Empty;
    private bool _bypassIncludeSubdomains = true;
    private string _bypassDomainNote = string.Empty;
    private string _bypassDomainError = string.Empty;

    private string _bypassProcessInput = string.Empty;
    private string _bypassAppError = string.Empty;
    private string _runningAppSearch = string.Empty;
    private bool _isBusy;
    private UpdateInfo? _availableUpdate;
    private string _updateCheckStatus = string.Empty;

    public ObservableCollection<ServerItemViewModel> VisibleServers { get; } = new();
    public ObservableCollection<SubscriptionItemViewModel> Subscriptions { get; } = new();
    public ObservableCollection<BypassDomainItemViewModel> BypassDomains { get; } = new();
    public ObservableCollection<BypassAppItemViewModel> BypassApps { get; } = new();
    public ObservableCollection<RunningAppEntry> RunningApps { get; } = new();
    public ObservableCollection<string> Logs { get; } = new();

    public MainViewModel(IVpnEngineController engine)
    {
        _engine = engine;
        _connState = _engine.ConnectionState;
        _telemetry = _engine.Telemetry;

        _engine.StateChanged += s => Dispatcher.UIThread.Post(() =>
        {
            _connState = s;
            if (s == VpnConnectionState.Disconnected)
            {
                for (int i = 0; i < _downSamples.Count; i++) { _downSamples[i] = 0; _upSamples[i] = 0; }
                _peakDownBps = 0;
                SparklineRevision++;
            }
            NotifyStateProperties();
        });

        _engine.TelemetryUpdated += t => Dispatcher.UIThread.Post(() =>
        {
            _telemetry = t;
            if (_connState == VpnConnectionState.Connected)
            {
                _downSamples.RemoveAt(0);
                _downSamples.Add(t.DownloadBps);
                _upSamples.RemoveAt(0);
                _upSamples.Add(t.UploadBps);
                if (t.DownloadBps > _peakDownBps) _peakDownBps = t.DownloadBps;
                SparklineRevision++;
            }
            NotifyTelemetryProperties();
        });

        _engine.LogReceived += line => Dispatcher.UIThread.Post(() =>
        {
            Logs.Add($"[{DateTime.Now:HH:mm:ss}] {line}");
            while (Logs.Count > 500) Logs.RemoveAt(0);
        });

        _engine.StatusMessageChanged += msg => Dispatcher.UIThread.Post(() => StatusMessage = msg);
        _engine.DataChanged += () => Dispatcher.UIThread.Post(RebuildAll);
        _engine.UpdateChecked += info => Dispatcher.UIThread.Post(() => ApplyUpdateInfo(info));

        _availableUpdate = _engine.AvailableUpdate;
        _updateCheckStatus = _availableUpdate != null
            ? $"Update v{_availableUpdate.LatestVersion} is available (current v{_engine.CurrentVersion})."
            : $"Installed version: v{_engine.CurrentVersion}";

        RebuildAll();
        RefreshRunningApps();
    }

    public NavTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (_activeTab != value)
            {
                _activeTab = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsOverviewTab));
                OnPropertyChanged(nameof(IsServersTab));
                OnPropertyChanged(nameof(IsBypassTab));
                OnPropertyChanged(nameof(IsSubscriptionsTab));
                OnPropertyChanged(nameof(IsLogsTab));
                OnPropertyChanged(nameof(IsSettingsTab));
                OnPropertyChanged(nameof(ActivePageTitle));
                OnPropertyChanged(nameof(ActivePageSubtitle));
                if (value == NavTab.Bypass) RefreshRunningApps();
            }
        }
    }

    public bool IsOverviewTab => ActiveTab == NavTab.Overview;
    public bool IsServersTab => ActiveTab == NavTab.Servers;
    public bool IsBypassTab => ActiveTab == NavTab.Bypass;
    public bool IsSubscriptionsTab => ActiveTab == NavTab.Subscriptions;
    public bool IsLogsTab => ActiveTab == NavTab.Logs;
    public bool IsSettingsTab => ActiveTab == NavTab.Settings;

    public string ActivePageTitle => ActiveTab switch
    {
        NavTab.Overview => "Tunnel Overview",
        NavTab.Servers => "Server Directory",
        NavTab.Bypass => "Bypass & Split Tunneling",
        NavTab.Subscriptions => "Subscription Feeds",
        NavTab.Logs => "Diagnostics & Config",
        NavTab.Settings => "Engine Settings",
        _ => "DivineVpn"
    };

    public string ActivePageSubtitle => ActiveTab switch
    {
        NavTab.Overview => "Real-time connection telemetry, transport mode, and routing posture",
        NavTab.Servers => "Manage VLESS, Reality, VMess, Trojan, Hysteria2, TUIC, and WireGuard nodes",
        NavTab.Bypass => "Exclude domains, subdomains, and local applications from the VPN tunnel",
        NavTab.Subscriptions => "Sync remote subscription feeds and monitor bandwidth quotas",
        NavTab.Logs => $"Inspect live {(_engine.Settings.Engine == CoreEngine.Xray ? "Xray-core" : "sing-box")} events, watchdog recovery, and active JSON config",
        NavTab.Settings => "Configure stability watchdog, failover pool, DNS resolvers, and core binary",
        _ => string.Empty
    };

    public string StatusLabel => _connState switch
    {
        VpnConnectionState.Connected => "CONNECTED",
        VpnConnectionState.Connecting => "CONNECTING…",
        VpnConnectionState.Reconnecting => "RECONNECTING…",
        _ => "STANDBY"
    };

    public string HeroHeadline => _connState switch
    {
        VpnConnectionState.Connected => $"Protected via {SelectedServerTitle}",
        VpnConnectionState.Connecting => $"Establishing tunnel to {SelectedServerTitle}…",
        VpnConnectionState.Reconnecting => $"Restoring tunnel to {SelectedServerTitle}…",
        _ => _engine.SelectedProfile != null ? $"Ready — {SelectedServerTitle}" : "No Server Configured"
    };

    public string ConnectButtonLabel => _connState switch
    {
        VpnConnectionState.Connected => "Disconnect",
        VpnConnectionState.Connecting => "Connecting…",
        VpnConnectionState.Reconnecting => "Reconnecting…",
        _ => "Connect"
    };

    public string ConnectOrbTitle => _connState switch
    {
        VpnConnectionState.Connected => "CONNECTED",
        VpnConnectionState.Connecting => "CONNECTING",
        VpnConnectionState.Reconnecting => "RECOVERING",
        _ => "CONNECT"
    };

    public string ConnectOrbSub => _connState switch
    {
        VpnConnectionState.Connected => DurationDisplay,
        VpnConnectionState.Connecting or VpnConnectionState.Reconnecting => "Please wait…",
        _ => "Tap to start"
    };

    public string ConnectOrbOuterBg => _connState switch
    {
        VpnConnectionState.Connected => "#DCFCE7",
        VpnConnectionState.Connecting or VpnConnectionState.Reconnecting => "#FEF3C7",
        _ => "#E0F2FE"
    };

    public string ConnectOrbRingColor => _connState switch
    {
        VpnConnectionState.Connected => "#059669",
        VpnConnectionState.Connecting or VpnConnectionState.Reconnecting => "#D97706",
        _ => "#0284C7"
    };

    public string StatusAccentColor => _connState switch
    {
        VpnConnectionState.Connected => "#059669",
        VpnConnectionState.Connecting or VpnConnectionState.Reconnecting => "#D97706",
        _ => "#64748B"
    };

    public string StatusPillBg => _connState switch
    {
        VpnConnectionState.Connected => "#ECFDF5",
        VpnConnectionState.Connecting or VpnConnectionState.Reconnecting => "#FFFBEB",
        _ => "#F1F5F9"
    };

    public string StatusPillBorder => _connState switch
    {
        VpnConnectionState.Connected => "#A7F3D0",
        VpnConnectionState.Connecting or VpnConnectionState.Reconnecting => "#FDE68A",
        _ => "#CBD5E1"
    };

    public string ConnectBtnBg => _connState == VpnConnectionState.Disconnected ? "#0F172A" : "#DC2626";

    public IReadOnlyList<double> DownloadSamples => _downSamples;
    public IReadOnlyList<double> UploadSamples => _upSamples;
    public int SparklineRevision
    {
        get => _sparklineRevision;
        set { _sparklineRevision = value; OnPropertyChanged(); }
    }

    public string PeakSpeedDisplay => $"Peak {FormatBytes(_peakDownBps)}/s";

    public bool TunMode
    {
        get => _engine.Settings.TunMode;
        set
        {
            if (_engine.Settings.TunMode != value)
            {
                _engine.UpdateSettings(s => s.TunMode = value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSystemProxyMode));
                OnPropertyChanged(nameof(TransportModeBadge));
            }
        }
    }

    public bool IsSystemProxyMode
    {
        get => !TunMode;
        set => TunMode = !value;
    }

    public string TransportModeBadge => TunMode ? "TUN VPN" : "SYSTEM PROXY";

    public bool RoutingIsBypassIran
    {
        get => _engine.Settings.RoutingMode == RoutingMode.BypassIran;
        set { if (value) SetRoutingMode(RoutingMode.BypassIran); }
    }

    public bool RoutingIsGlobal
    {
        get => _engine.Settings.RoutingMode == RoutingMode.Global;
        set { if (value) SetRoutingMode(RoutingMode.Global); }
    }

    public bool RoutingIsDirect
    {
        get => _engine.Settings.RoutingMode == RoutingMode.Direct;
        set { if (value) SetRoutingMode(RoutingMode.Direct); }
    }

    private void SetRoutingMode(RoutingMode mode)
    {
        if (_engine.Settings.RoutingMode == mode) return;
        _engine.UpdateSettings(s => s.RoutingMode = mode);
        OnPropertyChanged(nameof(RoutingIsBypassIran));
        OnPropertyChanged(nameof(RoutingIsGlobal));
        OnPropertyChanged(nameof(RoutingIsDirect));
    }

    public int MixedPort
    {
        get => _engine.Settings.MixedPort;
        set { _engine.UpdateSettings(s => s.MixedPort = value); OnPropertyChanged(); }
    }

    public int ClashApiPort
    {
        get => _engine.Settings.ClashApiPort;
        set { _engine.UpdateSettings(s => s.ClashApiPort = value); OnPropertyChanged(); }
    }

    public string RemoteDns
    {
        get => _engine.Settings.RemoteDns;
        set { _engine.UpdateSettings(s => s.RemoteDns = value); OnPropertyChanged(); }
    }

    public string DirectDns
    {
        get => _engine.Settings.DirectDns;
        set { _engine.UpdateSettings(s => s.DirectDns = value); OnPropertyChanged(); }
    }

    public bool MinimizeToTray
    {
        get => _engine.Settings.MinimizeToTray;
        set { _engine.UpdateSettings(s => s.MinimizeToTray = value); OnPropertyChanged(); }
    }

    public bool AutoReconnect
    {
        get => _engine.Settings.AutoReconnect;
        set { _engine.UpdateSettings(s => s.AutoReconnect = value); OnPropertyChanged(); }
    }

    public bool AutoFailover
    {
        get => _engine.Settings.AutoFailover;
        set { _engine.UpdateSettings(s => s.AutoFailover = value); OnPropertyChanged(); }
    }

    public bool KillSwitch
    {
        get => _engine.Settings.KillSwitch;
        set { _engine.UpdateSettings(s => s.KillSwitch = value); OnPropertyChanged(); }
    }

    public bool EnableTlsFragment
    {
        get => _engine.Settings.EnableTlsFragment;
        set
        {
            if (_engine.Settings.EnableTlsFragment != value)
            {
                _engine.UpdateSettings(s => s.EnableTlsFragment = value);
                OnPropertyChanged();
            }
        }
    }

    public bool EngineIsSingBox
    {
        get => _engine.Settings.Engine == CoreEngine.SingBox;
        set { if (value) SetCoreEngine(CoreEngine.SingBox); }
    }

    public bool EngineIsXray
    {
        get => _engine.Settings.Engine == CoreEngine.Xray;
        set { if (value) SetCoreEngine(CoreEngine.Xray); }
    }

    private void SetCoreEngine(CoreEngine engine)
    {
        if (_engine.Settings.Engine == engine) return;
        _engine.UpdateSettings(s => s.Engine = engine);
        OnPropertyChanged(nameof(EngineIsSingBox));
        OnPropertyChanged(nameof(EngineIsXray));
        OnPropertyChanged(nameof(CoreStatusDisplay));
        OnPropertyChanged(nameof(CoreDownloadButtonLabel));
        OnPropertyChanged(nameof(LogsSectionTitle));
        OnPropertyChanged(nameof(ConfigSectionTitle));
        OnPropertyChanged(nameof(ActivePageSubtitle));
        OnPropertyChanged(nameof(ActiveConfigJson));
    }

    public string SelectedServerTitle => _engine.SelectedProfile?.Name ?? "No Server Selected";
    public string SelectedServerSubtitle => _engine.SelectedProfile != null
        ? $"{_engine.SelectedProfile.ProtocolBadge} · {_engine.SelectedProfile.EndpointDisplay}"
        : "Import a share link, subscription, or WireGuard .conf file to get started";

    public string SelectedProtocolBadge => _engine.SelectedProfile?.ProtocolBadge ?? "NONE";
    public bool HasSelectedServer => _engine.SelectedProfile != null;

    public bool HasServers => _engine.Profiles.Count > 0;
    public bool HasNoServers => _engine.Profiles.Count == 0;
    public bool HasBypassDomains => BypassDomains.Count > 0;
    public bool HasNoBypassDomains => BypassDomains.Count == 0;
    public bool HasBypassApps => BypassApps.Count > 0;
    public bool HasNoBypassApps => BypassApps.Count == 0;
    public bool HasSubscriptions => Subscriptions.Count > 0;
    public bool HasNoSubscriptions => Subscriptions.Count == 0;

    public string ServerCountBadge => $"{_engine.Profiles.Count}";
    public string BypassCountBadge => $"{_engine.Settings.BypassDomains.Count(d => d.Enabled) + _engine.Settings.BypassApps.Count(a => a.Enabled)}";

    public string BypassSummaryText =>
        $"{_engine.Settings.BypassDomains.Count(d => d.Enabled)} domains · {_engine.Settings.BypassApps.Count(a => a.Enabled)} apps";

    public string DownloadSpeedDisplay => _connState == VpnConnectionState.Connected ? $"{FormatBytes(_telemetry.DownloadBps)}/s" : "0.0 B/s";
    public string UploadSpeedDisplay => _connState == VpnConnectionState.Connected ? $"{FormatBytes(_telemetry.UploadBps)}/s" : "0.0 B/s";
    public string TotalTrafficDisplay => FormatBytes(_telemetry.TotalDownBytes + _telemetry.TotalUpBytes);
    public string DurationDisplay => _connState == VpnConnectionState.Connected ? _telemetry.Uptime.ToString(@"hh\:mm\:ss") : "00:00:00";
    public string ActiveConnectionsDisplay => _telemetry.ActiveConnections.ToString();
    public string RealDelayDisplay => _telemetry.LatencyMs switch
    {
        null => "—",
        < 0 => "Timeout",
        var ms => $"{ms} ms"
    };
    public string ReconnectBadgeText => _telemetry.ReconnectCount > 0
        ? $"Recovered ×{_telemetry.ReconnectCount}"
        : "Watchdog Armed";

    public string CoreStatusDisplay => _engine.CoreExecutablePath is { } p
        ? $"{(_engine.Settings.Engine == CoreEngine.Xray ? "Xray v26.11.9" : "sing-box v1.14.7")} · {p}"
        : $"{(_engine.Settings.Engine == CoreEngine.Xray ? "Xray" : "sing-box")} core not present locally (auto-downloads on connect)";

    public string CoreDownloadButtonLabel => _engine.Settings.Engine == CoreEngine.Xray
        ? "Download / Reinstall Xray v26.11.9"
        : "Download / Reinstall sing-box v1.14.7";

    public string LogsSectionTitle => _engine.Settings.Engine == CoreEngine.Xray
        ? "Live Watchdog & Xray-core Event Stream"
        : "Live Watchdog & sing-box Event Stream";

    public string ConfigSectionTitle => _engine.Settings.Engine == CoreEngine.Xray
        ? "Generated Xray-core Configuration"
        : "Generated sing-box Configuration";

    public string ActiveConfigJson => _engine.ActiveConfigJson;

    public bool IsManualImportOpen { get => _isManualImportOpen; set { _isManualImportOpen = value; OnPropertyChanged(); } }
    public string SearchQuery { get => _searchQuery; set { _searchQuery = value; OnPropertyChanged(); RebuildServers(); } }
    public string StatusMessage { get => _statusMessage; set { _statusMessage = value; OnPropertyChanged(); } }
    public string ManualConfigInput { get => _manualConfigInput; set { _manualConfigInput = value; OnPropertyChanged(); } }
    public string NewSubName { get => _newSubName; set { _newSubName = value; OnPropertyChanged(); } }
    public string NewSubUrl { get => _newSubUrl; set { _newSubUrl = value; OnPropertyChanged(); } }

    public string BypassDomainInput { get => _bypassDomainInput; set { _bypassDomainInput = value; BypassDomainError = string.Empty; OnPropertyChanged(); } }
    public bool BypassIncludeSubdomains { get => _bypassIncludeSubdomains; set { _bypassIncludeSubdomains = value; OnPropertyChanged(); } }
    public string BypassDomainNote { get => _bypassDomainNote; set { _bypassDomainNote = value; OnPropertyChanged(); } }
    public string BypassDomainError { get => _bypassDomainError; set { _bypassDomainError = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasBypassDomainError)); } }
    public bool HasBypassDomainError => !string.IsNullOrWhiteSpace(BypassDomainError);

    public string BypassProcessInput { get => _bypassProcessInput; set { _bypassProcessInput = value; BypassAppError = string.Empty; OnPropertyChanged(); } }
    public string BypassAppError { get => _bypassAppError; set { _bypassAppError = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasBypassAppError)); } }
    public bool HasBypassAppError => !string.IsNullOrWhiteSpace(BypassAppError);

    public string RunningAppSearch { get => _runningAppSearch; set { _runningAppSearch = value; OnPropertyChanged(); RefreshRunningApps(); } }
    public bool IsBusy { get => _isBusy; set { _isBusy = value; OnPropertyChanged(); } }

    public string CurrentVersionDisplay => $"v{_engine.CurrentVersion}";
    public bool HasAvailableUpdate => _availableUpdate?.IsUpdateAvailable == true;
    public string UpdateBannerTitle => _availableUpdate != null
        ? $"DivineVpn v{_availableUpdate.LatestVersion} is available"
        : string.Empty;
    public string UpdateBannerSubtitle => _availableUpdate != null
        ? $"You are running v{_availableUpdate.CurrentVersion}. Click Update Now to download and apply v{_availableUpdate.LatestVersion}."
        : string.Empty;
    public string UpdateCheckStatus { get => _updateCheckStatus; set { _updateCheckStatus = value; OnPropertyChanged(); } }

    public async Task CheckForUpdatesAsync()
    {
        IsBusy = true;
        UpdateCheckStatus = "Checking GitHub releases…";
        try
        {
            var info = await _engine.CheckForUpdatesAsync();
            if (info == null)
            {
                UpdateCheckStatus = "Could not reach GitHub releases. Check your internet connection.";
            }
            else if (info.IsUpdateAvailable)
            {
                UpdateCheckStatus = $"Update v{info.LatestVersion} is available (current v{info.CurrentVersion}).";
            }
            else
            {
                UpdateCheckStatus = $"You are running the latest version (v{info.CurrentVersion}).";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> DownloadAndInstallUpdateAsync()
    {
        if (IsBusy) return false;
        IsBusy = true;
        var progress = new Progress<string>(msg => Dispatcher.UIThread.Post(() =>
        {
            UpdateCheckStatus = msg;
            StatusMessage = msg;
        }));
        try
        {
            var (shouldShutdown, message) = await _engine.DownloadAndApplyUpdateAsync(progress);
            UpdateCheckStatus = message;
            StatusMessage = message;
            return shouldShutdown;
        }
        catch (Exception ex)
        {
            var err = $"Update failed: {ex.Message}";
            UpdateCheckStatus = err;
            StatusMessage = err;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void OpenUpdateDownload() => _engine.OpenUpdatePage();

    public void DismissUpdateBanner()
    {
        _availableUpdate = null;
        OnPropertyChanged(nameof(HasAvailableUpdate));
    }

    private void ApplyUpdateInfo(UpdateInfo? info)
    {
        _availableUpdate = info?.IsUpdateAvailable == true ? info : null;
        if (_availableUpdate != null)
        {
            UpdateCheckStatus = $"Update v{_availableUpdate.LatestVersion} is available.";
        }
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(UpdateBannerTitle));
        OnPropertyChanged(nameof(UpdateBannerSubtitle));
    }

    public int SelectedServerIndex
    {
        get
        {
            var sel = _engine.SelectedProfile;
            if (sel == null) return -1;
            for (int i = 0; i < VisibleServers.Count; i++)
            {
                if (VisibleServers[i].Id == sel.Id) return i;
            }
            return -1;
        }
        set
        {
            if (value >= 0 && value < VisibleServers.Count)
            {
                var id = VisibleServers[value].Id;
                if (id != _engine.SelectedProfile?.Id)
                {
                    _ = SelectServerAsync(id);
                }
            }
        }
    }

    public Task ToggleConnectionAsync() => _engine.ToggleConnectionAsync();
    public Task SelectServerAsync(string id) => _engine.SelectServerAsync(id);
    public Task<int> PasteAndConnectAsync(string raw) => _engine.PasteAndConnectAsync(raw);
    public async Task ConnectFastestAsync()
    {
        IsBusy = true;
        try { await _engine.ConnectFastestAsync(); }
        finally { IsBusy = false; }
    }
    public int ImportText(string raw) => _engine.ImportText(raw);
    public void DeleteServer(string id) => _engine.DeleteServer(id);
    public void SortByPing() => _engine.SortServersByPing();
    public Task TestRealDelayAsync() => _engine.TestRealDelayAsync();

    public async Task PingAllServersAsync()
    {
        IsBusy = true;
        try { await _engine.PingAllServersAsync(); }
        finally { IsBusy = false; }
    }

    public async Task RemoveUnreachableServersAsync()
    {
        IsBusy = true;
        try { await _engine.RemoveUnreachableServersAsync(); }
        finally { IsBusy = false; }
    }

    public async Task AddOrUpdateSubscriptionAsync(string url, string? name = null, string? existingId = null)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        IsBusy = true;
        try
        {
            await _engine.AddOrUpdateSubscriptionAsync(url, name, existingId);
            if (existingId == null)
            {
                NewSubName = string.Empty;
                NewSubUrl = string.Empty;
            }
        }
        catch (Exception ex) { StatusMessage = $"Subscription failed: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    public async Task UpdateAllSubscriptionsAsync()
    {
        IsBusy = true;
        try { await _engine.UpdateAllSubscriptionsAsync(); }
        catch (Exception ex) { StatusMessage = $"Subscription update failed: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    public void DeleteSubscription(string id) => _engine.DeleteSubscription(id);

    public void AddDomainBypassRule(string? overrideDomain = null, bool? overrideSubdomains = null, string? overrideNote = null)
    {
        var input = overrideDomain ?? BypassDomainInput;
        var incSub = overrideSubdomains ?? BypassIncludeSubdomains;
        var note = overrideNote ?? BypassDomainNote;

        var (ok, err) = _engine.AddDomainBypass(input, incSub, note);
        if (!ok)
        {
            BypassDomainError = err ?? "Invalid domain rule.";
            return;
        }

        if (overrideDomain == null)
        {
            BypassDomainInput = string.Empty;
            BypassDomainNote = string.Empty;
        }
        BypassDomainError = string.Empty;
    }

    public void ToggleDomainBypass(string id, bool enabled) => _engine.ToggleDomainBypass(id, enabled);
    public void RemoveDomainBypass(string id) => _engine.RemoveDomainBypass(id);

    public void AddAppBypassRule(string? procName = null, string? displayName = null, string? exePath = null)
    {
        var (ok, err) = _engine.AddAppBypass(procName ?? BypassProcessInput, displayName, exePath);
        if (!ok)
        {
            BypassAppError = err ?? "Invalid process name.";
            return;
        }
        if (procName == null) BypassProcessInput = string.Empty;
        BypassAppError = string.Empty;
    }

    public void ToggleAppBypass(string id, bool enabled) => _engine.ToggleAppBypass(id, enabled);
    public void RemoveAppBypass(string id) => _engine.RemoveAppBypass(id);

    public void RefreshRunningApps()
    {
        RunningApps.Clear();
        var q = RunningAppSearch.Trim();
        foreach (var app in _engine.GetRunningApps())
        {
            if (!string.IsNullOrEmpty(q) &&
                !app.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !app.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            RunningApps.Add(app);
        }
    }

    public async Task DownloadCoreManualAsync()
    {
        IsBusy = true;
        try { await _engine.DownloadCoreAsync(); }
        catch (Exception ex) { StatusMessage = $"Core download failed: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    private void RebuildAll()
    {
        RebuildServers();

        Subscriptions.Clear();
        foreach (var sub in _engine.Subscriptions)
        {
            var count = _engine.Profiles.Count(p => p.SubscriptionId == sub.Id);
            Subscriptions.Add(new SubscriptionItemViewModel(sub, count));
        }

        BypassDomains.Clear();
        foreach (var d in _engine.Settings.BypassDomains)
            BypassDomains.Add(new BypassDomainItemViewModel(d));

        BypassApps.Clear();
        foreach (var a in _engine.Settings.BypassApps)
            BypassApps.Add(new BypassAppItemViewModel(a));

        OnPropertyChanged(nameof(SelectedServerTitle));
        OnPropertyChanged(nameof(SelectedServerSubtitle));
        OnPropertyChanged(nameof(SelectedServerIndex));
        OnPropertyChanged(nameof(SelectedProtocolBadge));
        OnPropertyChanged(nameof(HasSelectedServer));
        OnPropertyChanged(nameof(HeroHeadline));
        OnPropertyChanged(nameof(ActiveConfigJson));
        OnPropertyChanged(nameof(CoreStatusDisplay));
        OnPropertyChanged(nameof(CoreDownloadButtonLabel));
        OnPropertyChanged(nameof(LogsSectionTitle));
        OnPropertyChanged(nameof(ConfigSectionTitle));
        OnPropertyChanged(nameof(ActivePageSubtitle));
        OnPropertyChanged(nameof(EngineIsSingBox));
        OnPropertyChanged(nameof(EngineIsXray));
        OnPropertyChanged(nameof(TunMode));
        OnPropertyChanged(nameof(IsSystemProxyMode));
        OnPropertyChanged(nameof(TransportModeBadge));
        OnPropertyChanged(nameof(RoutingIsBypassIran));
        OnPropertyChanged(nameof(RoutingIsGlobal));
        OnPropertyChanged(nameof(RoutingIsDirect));
        OnPropertyChanged(nameof(MixedPort));
        OnPropertyChanged(nameof(ClashApiPort));
        OnPropertyChanged(nameof(RemoteDns));
        OnPropertyChanged(nameof(DirectDns));
        OnPropertyChanged(nameof(MinimizeToTray));
        OnPropertyChanged(nameof(AutoReconnect));
        OnPropertyChanged(nameof(AutoFailover));
        OnPropertyChanged(nameof(KillSwitch));
        OnPropertyChanged(nameof(EnableTlsFragment));
        OnPropertyChanged(nameof(HasServers));
        OnPropertyChanged(nameof(HasNoServers));
        OnPropertyChanged(nameof(HasBypassDomains));
        OnPropertyChanged(nameof(HasNoBypassDomains));
        OnPropertyChanged(nameof(HasBypassApps));
        OnPropertyChanged(nameof(HasNoBypassApps));
        OnPropertyChanged(nameof(HasSubscriptions));
        OnPropertyChanged(nameof(HasNoSubscriptions));
        OnPropertyChanged(nameof(ServerCountBadge));
        OnPropertyChanged(nameof(BypassCountBadge));
        OnPropertyChanged(nameof(BypassSummaryText));
    }

    private void RebuildServers()
    {
        VisibleServers.Clear();
        var q = SearchQuery.Trim();
        var selId = _engine.SelectedProfile?.Id;

        foreach (var p in _engine.Profiles)
        {
            if (!string.IsNullOrEmpty(q) &&
                !p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !p.Server.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !p.ProtocolBadge.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            VisibleServers.Add(new ServerItemViewModel(p, p.Id == selId));
        }
    }

    private void NotifyStateProperties()
    {
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(HeroHeadline));
        OnPropertyChanged(nameof(ConnectButtonLabel));
        OnPropertyChanged(nameof(ConnectOrbTitle));
        OnPropertyChanged(nameof(ConnectOrbSub));
        OnPropertyChanged(nameof(ConnectOrbOuterBg));
        OnPropertyChanged(nameof(ConnectOrbRingColor));
        OnPropertyChanged(nameof(StatusAccentColor));
        OnPropertyChanged(nameof(StatusPillBg));
        OnPropertyChanged(nameof(StatusPillBorder));
        OnPropertyChanged(nameof(ConnectBtnBg));
        NotifyTelemetryProperties();
    }

    private void NotifyTelemetryProperties()
    {
        OnPropertyChanged(nameof(DownloadSpeedDisplay));
        OnPropertyChanged(nameof(UploadSpeedDisplay));
        OnPropertyChanged(nameof(TotalTrafficDisplay));
        OnPropertyChanged(nameof(DurationDisplay));
        OnPropertyChanged(nameof(ConnectOrbSub));
        OnPropertyChanged(nameof(ActiveConnectionsDisplay));
        OnPropertyChanged(nameof(RealDelayDisplay));
        OnPropertyChanged(nameof(ReconnectBadgeText));
        OnPropertyChanged(nameof(PeakSpeedDisplay));
    }

    private static string FormatBytes(long bytes)
    {
        double v = bytes;
        string[] units = ["B", "KB", "MB", "GB"];
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.0} {units[i]}";
    }

    public void Dispose() => _engine.Dispose();

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}
