using System.Text.Json.Serialization;

namespace DivineVpn.Core.Models;

public enum ProxyProtocol
{
    Vless,
    Vmess,
    Trojan,
    Shadowsocks,
    Hysteria2,
    Tuic,
    WireGuard,
    OpenConnect,
    Ssh,
    AnyTls,
    ShadowTls,
    Tailscale,
    Socks,
    Http,
    RawJson
}

public static class ProxyProtocolExtensions
{
    public static bool IsEndpointProtocol(this ProxyProtocol p) =>
        p is ProxyProtocol.WireGuard or ProxyProtocol.OpenConnect or ProxyProtocol.Tailscale;
}

public enum RoutingMode
{
    BypassIran,
    Global,
    Direct
}

public enum CoreEngine
{
    SingBox,
    Xray
}

public enum VpnConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting
}

public sealed class BypassDomainRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Pattern { get; set; } = string.Empty;
    public bool IncludeSubdomains { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public string? Note { get; set; }
}

public sealed class BypassAppRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProcessName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? ExecutablePath { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed class RunningAppEntry
{
    public string ProcessName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? ExecutablePath { get; set; }
}

public sealed class VpnTelemetry
{
    public long DownloadBps { get; set; }
    public long UploadBps { get; set; }
    public long TotalDownBytes { get; set; }
    public long TotalUpBytes { get; set; }
    public int ActiveConnections { get; set; }
    public int? LatencyMs { get; set; }
    public TimeSpan Uptime { get; set; }
    public int ReconnectCount { get; set; }
    public string ActiveServerName { get; set; } = string.Empty;
    public string ActiveServerProtocol { get; set; } = string.Empty;
}

public sealed class ServerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Unnamed Server";
    public ProxyProtocol Protocol { get; set; } = ProxyProtocol.Vless;

    public string Server { get; set; } = string.Empty;
    public int Port { get; set; } = 443;

    public string? Uuid { get; set; }
    public string? Password { get; set; }
    public string? Username { get; set; }
    public string? Method { get; set; }
    public string? Flow { get; set; }
    public int AlterId { get; set; }

    // Transport
    public string Network { get; set; } = "tcp";
    public string? Path { get; set; }
    public string? Host { get; set; }
    public string? ServiceName { get; set; }
    public string? HeaderType { get; set; }

    // TLS / Reality
    public string Security { get; set; } = "none";
    public string? Sni { get; set; }
    public string? Alpn { get; set; }
    public string? Fingerprint { get; set; }
    public bool AllowInsecure { get; set; }
    public string? RealityPublicKey { get; set; }
    public string? RealityShortId { get; set; }
    public string? RealitySpiderX { get; set; }

    // Hysteria2
    public string? Obfs { get; set; }
    public string? ObfsPassword { get; set; }
    public int? UpMbps { get; set; }
    public int? DownMbps { get; set; }

    // TUIC
    public string? CongestionControl { get; set; }
    public string? UdpRelayMode { get; set; }

    // WireGuard
    public string? WgPrivateKey { get; set; }
    public string? WgPublicKey { get; set; }
    public string? WgPreSharedKey { get; set; }
    public string? WgAddress { get; set; }
    public string? WgReserved { get; set; }
    public int WgMtu { get; set; } = 1420;

    // Extended protocols (SSH, ShadowTLS, Tailscale)
    public string? SshPrivateKey { get; set; }
    public int ShadowTlsVersion { get; set; } = 3;
    public string? TailscaleAuthKey { get; set; }

    // Raw outbound JSON fallback
    public string? RawOutboundJson { get; set; }
    public string RawShareLink { get; set; } = string.Empty;

    public string? SubscriptionId { get; set; }
    public int? LatencyMs { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public string ProtocolBadge => Protocol switch
    {
        ProxyProtocol.Vless when string.Equals(Security, "reality", StringComparison.OrdinalIgnoreCase) => "VLESS-REALITY",
        ProxyProtocol.Vless => "VLESS",
        ProxyProtocol.Vmess => "VMESS",
        ProxyProtocol.Trojan => "TROJAN",
        ProxyProtocol.Shadowsocks => "SS",
        ProxyProtocol.Hysteria2 => "HY2",
        ProxyProtocol.Tuic => "TUIC",
        ProxyProtocol.WireGuard => "WG",
        ProxyProtocol.OpenConnect => "OPENCONNECT",
        ProxyProtocol.Ssh => "SSH",
        ProxyProtocol.AnyTls => "ANYTLS",
        ProxyProtocol.ShadowTls => "SHADOWTLS",
        ProxyProtocol.Tailscale => "TAILSCALE",
        ProxyProtocol.Socks => "SOCKS5",
        ProxyProtocol.Http => "HTTP",
        _ => "JSON"
    };

    [JsonIgnore]
    public string EndpointDisplay => string.IsNullOrWhiteSpace(Server) ? "Custom Config" : $"{Server}:{Port}";
}

public sealed class SubscriptionGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Subscription";
    public string Url { get; set; } = string.Empty;
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
    public long? UploadBytes { get; set; }
    public long? DownloadBytes { get; set; }
    public long? TotalBytes { get; set; }
    public long? ExpireTimestamp { get; set; }
}

public sealed class AppSettings
{
    public CoreEngine Engine { get; set; } = CoreEngine.SingBox;
    public bool TunMode { get; set; } = false;
    public RoutingMode RoutingMode { get; set; } = RoutingMode.BypassIran;
    public int MixedPort { get; set; } = 10808;
    public int ClashApiPort { get; set; } = 19090;
    public string RemoteDns { get; set; } = "1.1.1.1";
    public string DirectDns { get; set; } = "auto";
    public string? SelectedProfileId { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoReconnect { get; set; } = true;
    public bool AutoFailover { get; set; } = true;
    public bool KillSwitch { get; set; } = false;
    public bool EnableTlsFragment { get; set; } = false;
    public List<BypassDomainRule> BypassDomains { get; set; } = new();
    public List<BypassAppRule> BypassApps { get; set; } = new();
}

public sealed class UpdateInfo
{
    public string CurrentVersion { get; set; } = "1.0.0";
    public string LatestVersion { get; set; } = string.Empty;
    public string TagName { get; set; } = string.Empty;
    public string ReleaseUrl { get; set; } = string.Empty;
    public string? AssetDownloadUrl { get; set; }
    public string? AssetName { get; set; }
    public string ReleaseNotes { get; set; } = string.Empty;
    public bool IsUpdateAvailable { get; set; }
}

public sealed class AppStateData
{
    public AppSettings Settings { get; set; } = new();
    public List<ServerProfile> Profiles { get; set; } = new();
    public List<SubscriptionGroup> Subscriptions { get; set; } = new();
}
