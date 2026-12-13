using System.Text;
using System.Text.Json;
using DivineVpn.Core.Models;

namespace DivineVpn.Core.Parsers;

public static class ShareLinkSerializer
{
    public static string ToShareLink(ServerProfile p)
    {
        var raw = p.RawShareLink?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(raw) &&
            !raw.StartsWith("divine://", StringComparison.OrdinalIgnoreCase) &&
            (p.Protocol == ProxyProtocol.RawJson ||
             (!raw.StartsWith('{') && raw.Contains("://", StringComparison.Ordinal)) ||
             (p.Protocol == ProxyProtocol.WireGuard && raw.Contains("[Interface]", StringComparison.OrdinalIgnoreCase))))
        {
            return raw;
        }

        return p.Protocol switch
        {
            ProxyProtocol.Vless => BuildVless(p),
            ProxyProtocol.Vmess => BuildVmess(p),
            ProxyProtocol.Trojan => BuildTrojan(p),
            ProxyProtocol.Shadowsocks => BuildShadowsocks(p),
            ProxyProtocol.Hysteria2 => BuildHysteria2(p),
            ProxyProtocol.Tuic => BuildTuic(p),
            ProxyProtocol.WireGuard => BuildWireGuard(p),
            ProxyProtocol.OpenConnect => BuildOpenConnect(p),
            ProxyProtocol.Ssh => BuildSsh(p),
            ProxyProtocol.AnyTls => BuildAnyTls(p),
            ProxyProtocol.ShadowTls => BuildShadowTls(p),
            ProxyProtocol.Tailscale => BuildTailscale(p),
            ProxyProtocol.Socks => BuildSimpleProxy("socks5", p),
            ProxyProtocol.Http => BuildSimpleProxy("http", p),
            ProxyProtocol.RawJson => !string.IsNullOrWhiteSpace(p.RawOutboundJson) ? p.RawOutboundJson : p.EndpointDisplay,
            _ => p.EndpointDisplay
        };
    }

    private static string BuildOpenConnect(ServerProfile p)
    {
        var q = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(p.Sni)) q.Add(("sni", p.Sni));
        if (p.AllowInsecure) q.Add(("insecure", "1"));
        var auth = !string.IsNullOrWhiteSpace(p.Username)
            ? $"{Enc(p.Username)}:{Enc(p.Password ?? string.Empty)}"
            : Enc(p.Password ?? string.Empty);
        return $"openconnect://{auth}@{HostFmt(p.Server)}:{p.Port}{QueryStr(q)}#{Enc(p.Name)}";
    }

    private static string BuildSsh(ServerProfile p)
    {
        var q = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(p.SshPrivateKey)) q.Add(("pk", p.SshPrivateKey));
        var auth = $"{Enc(string.IsNullOrWhiteSpace(p.Username) ? "root" : p.Username)}:{Enc(p.Password ?? string.Empty)}";
        return $"ssh://{auth}@{HostFmt(p.Server)}:{p.Port}{QueryStr(q)}#{Enc(p.Name)}";
    }

    private static string BuildAnyTls(ServerProfile p)
    {
        var q = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(p.Sni)) q.Add(("sni", p.Sni));
        if (!string.IsNullOrWhiteSpace(p.Alpn)) q.Add(("alpn", p.Alpn));
        if (!string.IsNullOrWhiteSpace(p.Fingerprint)) q.Add(("fp", p.Fingerprint));
        if (p.AllowInsecure) q.Add(("insecure", "1"));
        return $"anytls://{Enc(p.Password ?? string.Empty)}@{HostFmt(p.Server)}:{p.Port}{QueryStr(q)}#{Enc(p.Name)}";
    }

    private static string BuildShadowTls(ServerProfile p)
    {
        var q = new List<(string, string)>
        {
            ("version", (p.ShadowTlsVersion is >= 1 and <= 3 ? p.ShadowTlsVersion : 3).ToString())
        };
        if (!string.IsNullOrWhiteSpace(p.Sni)) q.Add(("sni", p.Sni));
        if (!string.IsNullOrWhiteSpace(p.Alpn)) q.Add(("alpn", p.Alpn));
        if (!string.IsNullOrWhiteSpace(p.Fingerprint)) q.Add(("fp", p.Fingerprint));
        if (p.AllowInsecure) q.Add(("insecure", "1"));
        return $"shadowtls://{Enc(p.Password ?? string.Empty)}@{HostFmt(p.Server)}:{p.Port}{QueryStr(q)}#{Enc(p.Name)}";
    }

    private static string BuildTailscale(ServerProfile p)
    {
        var auth = Enc(p.TailscaleAuthKey ?? p.Password ?? string.Empty);
        var host = string.IsNullOrWhiteSpace(p.Server) ? "tailscale" : p.Server;
        return $"tailscale://{auth}@{HostFmt(host)}:{p.Port}#{Enc(p.Name)}";
    }

    private static string BuildVless(ServerProfile p)
    {
        var q = new List<(string, string)>
        {
            ("type", string.IsNullOrWhiteSpace(p.Network) ? "tcp" : p.Network),
            ("security", string.IsNullOrWhiteSpace(p.Security) ? "none" : p.Security)
        };
        if (!string.IsNullOrWhiteSpace(p.Flow)) q.Add(("flow", p.Flow));
        if (!string.IsNullOrWhiteSpace(p.Path)) q.Add(("path", p.Path));
        if (!string.IsNullOrWhiteSpace(p.Host)) q.Add(("host", p.Host));
        if (!string.IsNullOrWhiteSpace(p.ServiceName)) q.Add(("serviceName", p.ServiceName));
        if (!string.IsNullOrWhiteSpace(p.HeaderType)) q.Add(("headerType", p.HeaderType));
        if (!string.IsNullOrWhiteSpace(p.Sni)) q.Add(("sni", p.Sni));
        if (!string.IsNullOrWhiteSpace(p.Alpn)) q.Add(("alpn", p.Alpn));
        if (!string.IsNullOrWhiteSpace(p.Fingerprint)) q.Add(("fp", p.Fingerprint));
        if (p.AllowInsecure) q.Add(("allowInsecure", "1"));
        if (!string.IsNullOrWhiteSpace(p.RealityPublicKey)) q.Add(("pbk", p.RealityPublicKey));
        if (!string.IsNullOrWhiteSpace(p.RealityShortId)) q.Add(("sid", p.RealityShortId));
        if (!string.IsNullOrWhiteSpace(p.RealitySpiderX)) q.Add(("spx", p.RealitySpiderX));
        return $"vless://{Enc(p.Uuid ?? string.Empty)}@{HostFmt(p.Server)}:{p.Port}{QueryStr(q)}#{Enc(p.Name)}";
    }

    private static string BuildVmess(ServerProfile p)
    {
        var obj = new Dictionary<string, object?>
        {
            ["v"] = "2",
            ["ps"] = p.Name,
            ["add"] = p.Server,
            ["port"] = p.Port.ToString(),
            ["id"] = p.Uuid ?? string.Empty,
            ["aid"] = p.AlterId.ToString(),
            ["scy"] = string.IsNullOrWhiteSpace(p.Method) ? "auto" : p.Method,
            ["net"] = string.IsNullOrWhiteSpace(p.Network) ? "tcp" : p.Network,
            ["type"] = string.IsNullOrWhiteSpace(p.HeaderType) ? "none" : p.HeaderType,
            ["host"] = p.Host ?? string.Empty,
            ["path"] = p.Path ?? string.Empty,
            ["tls"] = string.Equals(p.Security, "tls", StringComparison.OrdinalIgnoreCase) ? "tls" : string.Empty
        };
        if (!string.IsNullOrWhiteSpace(p.Sni)) obj["sni"] = p.Sni;
        if (!string.IsNullOrWhiteSpace(p.Alpn)) obj["alpn"] = p.Alpn;
        if (!string.IsNullOrWhiteSpace(p.Fingerprint)) obj["fp"] = p.Fingerprint;
        if (p.AllowInsecure) obj["allowInsecure"] = true;

        var json = JsonSerializer.Serialize(obj);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        return $"vmess://{b64}";
    }

    private static string BuildTrojan(ServerProfile p)
    {
        var q = new List<(string, string)>
        {
            ("type", string.IsNullOrWhiteSpace(p.Network) ? "tcp" : p.Network),
            ("security", string.IsNullOrWhiteSpace(p.Security) ? "tls" : p.Security)
        };
        if (!string.IsNullOrWhiteSpace(p.Path)) q.Add(("path", p.Path));
        if (!string.IsNullOrWhiteSpace(p.Host)) q.Add(("host", p.Host));
        if (!string.IsNullOrWhiteSpace(p.ServiceName)) q.Add(("serviceName", p.ServiceName));
        if (!string.IsNullOrWhiteSpace(p.HeaderType)) q.Add(("headerType", p.HeaderType));
        if (!string.IsNullOrWhiteSpace(p.Sni)) q.Add(("sni", p.Sni));
        if (!string.IsNullOrWhiteSpace(p.Alpn)) q.Add(("alpn", p.Alpn));
        if (!string.IsNullOrWhiteSpace(p.Fingerprint)) q.Add(("fp", p.Fingerprint));
        if (p.AllowInsecure) q.Add(("allowInsecure", "1"));
        if (!string.IsNullOrWhiteSpace(p.RealityPublicKey)) q.Add(("pbk", p.RealityPublicKey));
        if (!string.IsNullOrWhiteSpace(p.RealityShortId)) q.Add(("sid", p.RealityShortId));
        if (!string.IsNullOrWhiteSpace(p.RealitySpiderX)) q.Add(("spx", p.RealitySpiderX));
        return $"trojan://{Enc(p.Password ?? string.Empty)}@{HostFmt(p.Server)}:{p.Port}{QueryStr(q)}#{Enc(p.Name)}";
    }

    private static string BuildShadowsocks(ServerProfile p)
    {
        var creds = $"{(string.IsNullOrWhiteSpace(p.Method) ? "aes-256-gcm" : p.Method)}:{p.Password ?? string.Empty}";
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(creds))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return $"ss://{b64}@{HostFmt(p.Server)}:{p.Port}#{Enc(p.Name)}";
    }

    private static string BuildHysteria2(ServerProfile p)
    {
        var q = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(p.Sni)) q.Add(("sni", p.Sni));
        if (!string.IsNullOrWhiteSpace(p.Alpn)) q.Add(("alpn", p.Alpn));
        if (!string.IsNullOrWhiteSpace(p.Obfs)) q.Add(("obfs", p.Obfs));
        if (!string.IsNullOrWhiteSpace(p.ObfsPassword)) q.Add(("obfs-password", p.ObfsPassword));
        if (p.UpMbps is > 0) q.Add(("upmbps", p.UpMbps.Value.ToString()));
        if (p.DownMbps is > 0) q.Add(("downmbps", p.DownMbps.Value.ToString()));
        if (p.AllowInsecure) q.Add(("insecure", "1"));
        return $"hy2://{Enc(p.Password ?? string.Empty)}@{HostFmt(p.Server)}:{p.Port}{QueryStr(q)}#{Enc(p.Name)}";
    }

    private static string BuildTuic(ServerProfile p)
    {
        var q = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(p.Sni)) q.Add(("sni", p.Sni));
        if (!string.IsNullOrWhiteSpace(p.Alpn)) q.Add(("alpn", p.Alpn));
        if (!string.IsNullOrWhiteSpace(p.CongestionControl)) q.Add(("congestion_control", p.CongestionControl));
        if (!string.IsNullOrWhiteSpace(p.UdpRelayMode)) q.Add(("udp_relay_mode", p.UdpRelayMode));
        if (p.AllowInsecure) q.Add(("allow_insecure", "1"));
        return $"tuic://{Enc(p.Uuid ?? string.Empty)}:{Enc(p.Password ?? string.Empty)}@{HostFmt(p.Server)}:{p.Port}{QueryStr(q)}#{Enc(p.Name)}";
    }

    private static string BuildWireGuard(ServerProfile p)
    {
        var q = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(p.WgPublicKey)) q.Add(("publickey", p.WgPublicKey));
        if (!string.IsNullOrWhiteSpace(p.WgPreSharedKey)) q.Add(("presharedkey", p.WgPreSharedKey));
        if (!string.IsNullOrWhiteSpace(p.WgAddress)) q.Add(("address", p.WgAddress));
        if (!string.IsNullOrWhiteSpace(p.WgReserved)) q.Add(("reserved", p.WgReserved));
        if (p.WgMtu > 0) q.Add(("mtu", p.WgMtu.ToString()));
        return $"wg://{Enc(p.WgPrivateKey ?? string.Empty)}@{HostFmt(p.Server)}:{p.Port}{QueryStr(q)}#{Enc(p.Name)}";
    }

    private static string BuildSimpleProxy(string scheme, ServerProfile p)
    {
        var auth = !string.IsNullOrWhiteSpace(p.Username)
            ? $"{Enc(p.Username)}:{Enc(p.Password ?? string.Empty)}@"
            : string.Empty;
        return $"{scheme}://{auth}{HostFmt(p.Server)}:{p.Port}#{Enc(p.Name)}";
    }

    private static string HostFmt(string host) =>
        host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;

    private static string QueryStr(List<(string Key, string Value)> q)
    {
        if (q.Count == 0) return string.Empty;
        return "?" + string.Join("&", q.Select(kv => $"{Enc(kv.Key)}={Enc(kv.Value)}"));
    }

    private static string Enc(string v) => Uri.EscapeDataString(v);
}
