using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using DivineVpn.Core.Models;
using YamlDotNet.Serialization;

namespace DivineVpn.Core.Parsers;

public static class ShareLinkParser
{
    public static List<ServerProfile> ParseMany(string input, string? subscriptionId = null)
        => ParseManyInternal(input, subscriptionId, allowDivineEnvelope: true);

    private static List<ServerProfile> ParseManyInternal(string input, string? subscriptionId, bool allowDivineEnvelope)
    {
        var results = new List<ServerProfile>();
        if (string.IsNullOrWhiteSpace(input))
            return results;

        var trimmed = input.Trim();

        // 0. Encrypted DivineVpn-exclusive payload (subscription or bundled links)
        if (allowDivineEnvelope && DivineCodec.IsDivinePayload(trimmed) && !trimmed.Contains('\n'))
        {
            if (!DivineCodec.TryDecrypt(trimmed, out var decrypted))
                return results;

            var innerProfiles = ParseManyInternal(decrypted, subscriptionId, allowDivineEnvelope: false);
            foreach (var p in innerProfiles)
            {
                // Keep exported/raw link locked in encrypted divine:// form
                if (!string.IsNullOrWhiteSpace(p.RawShareLink) && !DivineCodec.IsDivinePayload(p.RawShareLink))
                    p.RawShareLink = DivineCodec.Encrypt(p.RawShareLink);
            }
            return innerProfiles;
        }

        // 1. WireGuard .conf format
        if (trimmed.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) &&
            trimmed.Contains("[Peer]", StringComparison.OrdinalIgnoreCase))
        {
            var wg = ParseWireGuardConf(trimmed, subscriptionId);
            if (wg != null) results.Add(wg);
            return results;
        }

        // 2. JSON format (sing-box or xray config / single outbound)
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            var jsonProfiles = TryParseJsonConfig(trimmed, subscriptionId);
            if (jsonProfiles.Count > 0) return jsonProfiles;
        }

        // 3. Clash YAML format
        if (trimmed.Contains("proxies:", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
        {
            var clashProfiles = TryParseClashYaml(trimmed, subscriptionId);
            if (clashProfiles.Count > 0) return clashProfiles;
        }

        // 4. Base64-encoded subscription body (no "://" on first glance)
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            var decoded = TryDecodeBase64(trimmed);
            if (!string.IsNullOrWhiteSpace(decoded) && decoded.Contains("://", StringComparison.Ordinal))
            {
                trimmed = decoded;
            }
        }

        // 5. Line-by-line URI parsing
        var lines = trimmed.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            if (line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            var parsed = ParseSingleUri(line, subscriptionId);
            if (parsed != null)
            {
                results.Add(parsed);
            }
        }

        return results;
    }

    public static ServerProfile? ParseSingleUri(string uriText, string? subscriptionId = null)
        => ParseSingleUriInternal(uriText, subscriptionId, allowDivineEnvelope: true);

    private static ServerProfile? ParseSingleUriInternal(string uriText, string? subscriptionId, bool allowDivineEnvelope)
    {
        if (string.IsNullOrWhiteSpace(uriText))
            return null;

        var line = uriText.Trim();
        var lower = line.ToLowerInvariant();

        if (allowDivineEnvelope && DivineCodec.IsDivinePayload(line))
        {
            if (!DivineCodec.TryDecrypt(line, out var decrypted))
                return null;
            var inner = ParseSingleUriInternal(decrypted, subscriptionId, allowDivineEnvelope: false);
            if (inner != null)
            {
                inner.RawShareLink = line;
            }
            return inner;
        }

        try
        {
            ServerProfile? profile = lower switch
            {
                _ when lower.StartsWith("vless://") => ParseVless(line),
                _ when lower.StartsWith("vmess://") => ParseVmess(line),
                _ when lower.StartsWith("trojan://") => ParseTrojan(line),
                _ when lower.StartsWith("ss://") => ParseShadowsocks(line),
                _ when lower.StartsWith("hy2://") || lower.StartsWith("hysteria2://") => ParseHysteria2(line),
                _ when lower.StartsWith("tuic://") => ParseTuic(line),
                _ when lower.StartsWith("wg://") || lower.StartsWith("wireguard://") => ParseWireGuardUri(line),
                _ when lower.StartsWith("openconnect://") || lower.StartsWith("anyconnect://") => ParseOpenConnectUri(line),
                _ when lower.StartsWith("ssh://") => ParseSshUri(line),
                _ when lower.StartsWith("anytls://") => ParseAnyTlsUri(line),
                _ when lower.StartsWith("shadowtls://") => ParseShadowTlsUri(line),
                _ when lower.StartsWith("tailscale://") => ParseTailscaleUri(line),
                _ when lower.StartsWith("socks://") || lower.StartsWith("socks5://") => ParseSocksOrHttp(line, ProxyProtocol.Socks),
                _ when lower.StartsWith("http://") || lower.StartsWith("https://") => ParseSocksOrHttp(line, ProxyProtocol.Http),
                _ => null
            };

            if (profile != null)
            {
                profile.RawShareLink = line;
                profile.SubscriptionId = subscriptionId;
            }
            return profile;
        }
        catch
        {
            return null;
        }
    }

    private static ServerProfile? ParseVless(string raw)
    {
        var (userInfo, host, port, query, fragment) = SplitUriParts(raw);
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return null;

        var type = GetQuery(query, "type", "tcp").ToLowerInvariant();
        var security = GetQuery(query, "security", "none").ToLowerInvariant();
        if (security == "tls" && !string.IsNullOrEmpty(GetQuery(query, "pbk")))
            security = "reality";

        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"VLESS {host}:{port}" : fragment,
            Protocol = ProxyProtocol.Vless,
            Server = host,
            Port = port,
            Uuid = Uri.UnescapeDataString(userInfo),
            Flow = NullIfEmpty(GetQuery(query, "flow")),
            Network = NormalizeNetwork(type),
            Path = NullIfEmpty(GetQuery(query, "path")),
            Host = NullIfEmpty(GetQuery(query, "host")),
            ServiceName = NullIfEmpty(GetQuery(query, "serviceName", GetQuery(query, "servicename"))),
            HeaderType = NullIfEmpty(GetQuery(query, "headerType")),
            Security = security,
            Sni = NullIfEmpty(GetQuery(query, "sni", GetQuery(query, "peer"))),
            Alpn = NullIfEmpty(GetQuery(query, "alpn")),
            Fingerprint = NullIfEmpty(GetQuery(query, "fp")),
            AllowInsecure = IsTrue(GetQuery(query, "allowInsecure", GetQuery(query, "insecure"))),
            RealityPublicKey = NullIfEmpty(GetQuery(query, "pbk")),
            RealityShortId = NullIfEmpty(GetQuery(query, "sid")),
            RealitySpiderX = NullIfEmpty(GetQuery(query, "spx"))
        };
    }

    private static ServerProfile? ParseVmess(string raw)
    {
        var payload = raw["vmess://".Length..].Trim();
        var hashIdx = payload.IndexOf('#');
        string? fragmentFallback = null;
        if (hashIdx >= 0)
        {
            fragmentFallback = Uri.UnescapeDataString(payload[(hashIdx + 1)..]);
            payload = payload[..hashIdx];
        }

        // Standard v2rayN Base64 JSON format
        var decoded = TryDecodeBase64(payload);
        if (!string.IsNullOrWhiteSpace(decoded) && decoded.TrimStart().StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(decoded);
            var root = doc.RootElement;
            var host = GetJsonStr(root, "add");
            var port = GetJsonInt(root, "port", 443);
            if (string.IsNullOrWhiteSpace(host) || port <= 0) return null;

            var ps = GetJsonStr(root, "ps");
            var net = NormalizeNetwork(GetJsonStr(root, "net", "tcp"));
            var tls = GetJsonStr(root, "tls", "").ToLowerInvariant();
            var sni = GetJsonStr(root, "sni");
            var reqHost = GetJsonStr(root, "host");
            if (string.IsNullOrWhiteSpace(sni) && tls == "tls" && !string.IsNullOrWhiteSpace(reqHost))
                sni = reqHost;

            return new ServerProfile
            {
                Name = !string.IsNullOrWhiteSpace(ps) ? ps : (!string.IsNullOrWhiteSpace(fragmentFallback) ? fragmentFallback : $"VMess {host}:{port}"),
                Protocol = ProxyProtocol.Vmess,
                Server = host,
                Port = port,
                Uuid = GetJsonStr(root, "id"),
                AlterId = GetJsonInt(root, "aid", 0),
                Method = GetJsonStr(root, "scy", "auto"),
                Network = net,
                Path = NullIfEmpty(GetJsonStr(root, "path")),
                Host = NullIfEmpty(reqHost),
                HeaderType = NullIfEmpty(GetJsonStr(root, "type")),
                Security = tls == "tls" ? "tls" : "none",
                Sni = NullIfEmpty(sni),
                Alpn = NullIfEmpty(GetJsonStr(root, "alpn")),
                Fingerprint = NullIfEmpty(GetJsonStr(root, "fp")),
                AllowInsecure = GetJsonBool(root, "allowInsecure") || GetJsonStr(root, "allowInsecure") == "1"
            };
        }

        // Fallback URI-style vmess://uuid@host:port?...
        var (userInfo, uHost, uPort, query, fragment) = SplitUriParts(raw);
        if (string.IsNullOrWhiteSpace(uHost) || uPort <= 0) return null;

        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"VMess {uHost}:{uPort}" : fragment,
            Protocol = ProxyProtocol.Vmess,
            Server = uHost,
            Port = uPort,
            Uuid = Uri.UnescapeDataString(userInfo),
            Method = GetQuery(query, "encryption", "auto"),
            Network = NormalizeNetwork(GetQuery(query, "type", "tcp")),
            Path = NullIfEmpty(GetQuery(query, "path")),
            Host = NullIfEmpty(GetQuery(query, "host")),
            ServiceName = NullIfEmpty(GetQuery(query, "serviceName")),
            Security = GetQuery(query, "security", "none").ToLowerInvariant(),
            Sni = NullIfEmpty(GetQuery(query, "sni")),
            Alpn = NullIfEmpty(GetQuery(query, "alpn")),
            Fingerprint = NullIfEmpty(GetQuery(query, "fp")),
            AllowInsecure = IsTrue(GetQuery(query, "allowInsecure"))
        };
    }

    private static ServerProfile? ParseTrojan(string raw)
    {
        var (userInfo, host, port, query, fragment) = SplitUriParts(raw);
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return null;

        var sec = GetQuery(query, "security", "tls").ToLowerInvariant();
        if (!string.IsNullOrEmpty(GetQuery(query, "pbk"))) sec = "reality";

        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"Trojan {host}:{port}" : fragment,
            Protocol = ProxyProtocol.Trojan,
            Server = host,
            Port = port,
            Password = Uri.UnescapeDataString(userInfo),
            Network = NormalizeNetwork(GetQuery(query, "type", "tcp")),
            Path = NullIfEmpty(GetQuery(query, "path")),
            Host = NullIfEmpty(GetQuery(query, "host")),
            ServiceName = NullIfEmpty(GetQuery(query, "serviceName")),
            Security = sec == "none" ? "none" : sec,
            Sni = NullIfEmpty(GetQuery(query, "sni", GetQuery(query, "peer", host))),
            Alpn = NullIfEmpty(GetQuery(query, "alpn")),
            Fingerprint = NullIfEmpty(GetQuery(query, "fp")),
            AllowInsecure = IsTrue(GetQuery(query, "allowInsecure", GetQuery(query, "insecure"))),
            RealityPublicKey = NullIfEmpty(GetQuery(query, "pbk")),
            RealityShortId = NullIfEmpty(GetQuery(query, "sid"))
        };
    }

    private static ServerProfile? ParseShadowsocks(string raw)
    {
        var body = raw["ss://".Length..].Trim();
        var fragment = string.Empty;
        var hashIdx = body.IndexOf('#');
        if (hashIdx >= 0)
        {
            fragment = Uri.UnescapeDataString(body[(hashIdx + 1)..]);
            body = body[..hashIdx];
        }

        // Remove query string if any
        var queryStr = string.Empty;
        var qIdx = body.IndexOf('?');
        if (qIdx >= 0)
        {
            queryStr = body[(qIdx + 1)..];
            body = body[..qIdx];
        }

        string method;
        string password;
        string host;
        int port;

        if (body.Contains('@'))
        {
            // SIP002: ss://base64(method:password)@host:port or ss://method:password@host:port
            var atIdx = body.LastIndexOf('@');
            var credsPart = body[..atIdx];
            var serverPart = body[(atIdx + 1)..];

            var decodedCreds = credsPart.Contains(':') ? credsPart : (TryDecodeBase64(credsPart) ?? credsPart);
            var colonIdx = decodedCreds.IndexOf(':');
            if (colonIdx <= 0) return null;
            method = Uri.UnescapeDataString(decodedCreds[..colonIdx]);
            password = Uri.UnescapeDataString(decodedCreds[(colonIdx + 1)..]);

            if (!TrySplitHostPort(serverPart, out host, out port)) return null;
        }
        else
        {
            // Legacy: ss://base64(method:password@host:port)
            var decoded = TryDecodeBase64(body);
            if (string.IsNullOrWhiteSpace(decoded)) return null;
            var atIdx = decoded.LastIndexOf('@');
            if (atIdx <= 0) return null;

            var credsPart = decoded[..atIdx];
            var serverPart = decoded[(atIdx + 1)..];
            var colonIdx = credsPart.IndexOf(':');
            if (colonIdx <= 0) return null;

            method = credsPart[..colonIdx];
            password = credsPart[(colonIdx + 1)..];
            if (!TrySplitHostPort(serverPart, out host, out port)) return null;
        }

        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"SS {host}:{port}" : fragment,
            Protocol = ProxyProtocol.Shadowsocks,
            Server = host,
            Port = port,
            Method = method,
            Password = password
        };
    }

    private static ServerProfile? ParseHysteria2(string raw)
    {
        var normalized = raw.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase)
            ? "hysteria2://" + raw["hy2://".Length..]
            : raw;

        var (userInfo, host, port, query, fragment) = SplitUriParts(normalized);
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return null;

        int? up = int.TryParse(GetQuery(query, "upmbps", GetQuery(query, "up")), out var u) ? u : null;
        int? down = int.TryParse(GetQuery(query, "downmbps", GetQuery(query, "down")), out var d) ? d : null;

        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"Hysteria2 {host}:{port}" : fragment,
            Protocol = ProxyProtocol.Hysteria2,
            Server = host,
            Port = port,
            Password = Uri.UnescapeDataString(userInfo),
            Obfs = NullIfEmpty(GetQuery(query, "obfs")),
            ObfsPassword = NullIfEmpty(GetQuery(query, "obfs-password")),
            Security = "tls",
            Sni = NullIfEmpty(GetQuery(query, "sni", host)),
            Alpn = NullIfEmpty(GetQuery(query, "alpn")),
            AllowInsecure = IsTrue(GetQuery(query, "insecure", GetQuery(query, "allowInsecure"))),
            UpMbps = up,
            DownMbps = down
        };
    }

    private static ServerProfile? ParseTuic(string raw)
    {
        var (userInfo, host, port, query, fragment) = SplitUriParts(raw);
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return null;

        var colonIdx = userInfo.IndexOf(':');
        var uuid = colonIdx >= 0 ? Uri.UnescapeDataString(userInfo[..colonIdx]) : Uri.UnescapeDataString(userInfo);
        var pass = colonIdx >= 0 ? Uri.UnescapeDataString(userInfo[(colonIdx + 1)..]) : string.Empty;

        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"TUIC {host}:{port}" : fragment,
            Protocol = ProxyProtocol.Tuic,
            Server = host,
            Port = port,
            Uuid = uuid,
            Password = pass,
            CongestionControl = GetQuery(query, "congestion_control", "bbr"),
            UdpRelayMode = GetQuery(query, "udp_relay_mode", "native"),
            Security = "tls",
            Sni = NullIfEmpty(GetQuery(query, "sni", host)),
            Alpn = NullIfEmpty(GetQuery(query, "alpn", "h3")),
            AllowInsecure = IsTrue(GetQuery(query, "allow_insecure", GetQuery(query, "insecure")))
        };
    }

    private static ServerProfile? ParseWireGuardUri(string raw)
    {
        var normalized = raw.StartsWith("wg://", StringComparison.OrdinalIgnoreCase)
            ? "wireguard://" + raw["wg://".Length..]
            : raw;

        var (userInfo, host, port, query, fragment) = SplitUriParts(normalized);
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return null;

        var mtu = int.TryParse(GetQuery(query, "mtu"), out var m) ? m : 1420;

        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"WireGuard {host}:{port}" : fragment,
            Protocol = ProxyProtocol.WireGuard,
            Server = host,
            Port = port,
            WgPrivateKey = Uri.UnescapeDataString(userInfo),
            WgPublicKey = NullIfEmpty(GetQuery(query, "publickey", GetQuery(query, "publicKey"))),
            WgPreSharedKey = NullIfEmpty(GetQuery(query, "presharedkey", GetQuery(query, "psk"))),
            WgAddress = NullIfEmpty(GetQuery(query, "address", "10.0.0.2/32")),
            WgReserved = NullIfEmpty(GetQuery(query, "reserved")),
            WgMtu = mtu
        };
    }

    private static ServerProfile? ParseWireGuardConf(string conf, string? subscriptionId)
    {
        string? privKey = null, address = null, pubKey = null, psk = null, endpoint = null;
        int mtu = 1420;

        foreach (var rawLine in conf.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.StartsWith('#') || rawLine.StartsWith(';') || rawLine.StartsWith('[')) continue;
            var eqIdx = rawLine.IndexOf('=');
            if (eqIdx <= 0) continue;

            var key = rawLine[..eqIdx].Trim().ToLowerInvariant();
            var val = rawLine[(eqIdx + 1)..].Trim();
            switch (key)
            {
                case "privatekey": privKey = val; break;
                case "address": address = val; break;
                case "mtu": if (int.TryParse(val, out var m)) mtu = m; break;
                case "publickey": pubKey = val; break;
                case "presharedkey": psk = val; break;
                case "endpoint": endpoint = val; break;
            }
        }

        if (string.IsNullOrWhiteSpace(privKey) || string.IsNullOrWhiteSpace(pubKey) || string.IsNullOrWhiteSpace(endpoint))
            return null;

        if (!TrySplitHostPort(endpoint, out var host, out var port))
            return null;

        return new ServerProfile
        {
            Name = $"WireGuard {host}:{port}",
            Protocol = ProxyProtocol.WireGuard,
            Server = host,
            Port = port,
            WgPrivateKey = privKey,
            WgPublicKey = pubKey,
            WgPreSharedKey = psk,
            WgAddress = address ?? "10.0.0.2/32",
            WgMtu = mtu,
            RawShareLink = conf,
            SubscriptionId = subscriptionId
        };
    }

    private static ServerProfile? ParseSocksOrHttp(string raw, ProxyProtocol protocol)
    {
        var (userInfo, host, port, _, fragment) = SplitUriParts(raw);
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return null;

        string? user = null;
        string? pass = null;
        if (!string.IsNullOrWhiteSpace(userInfo))
        {
            var decoded = userInfo.Contains(':') ? userInfo : (TryDecodeBase64(userInfo) ?? userInfo);
            var idx = decoded.IndexOf(':');
            if (idx >= 0)
            {
                user = Uri.UnescapeDataString(decoded[..idx]);
                pass = Uri.UnescapeDataString(decoded[(idx + 1)..]);
            }
            else
            {
                user = Uri.UnescapeDataString(decoded);
            }
        }

        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"{protocol} {host}:{port}" : fragment,
            Protocol = protocol,
            Server = host,
            Port = port,
            Username = user,
            Password = pass,
            Security = raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "tls" : "none"
        };
    }

    private static ServerProfile? ParseOpenConnectUri(string raw)
    {
        var (userInfo, host, port, query, fragment) = SplitUriParts(raw);
        if (string.IsNullOrWhiteSpace(host)) return null;
        var effectivePort = port > 0 ? port : 443;
        var (user, pass) = SplitUserPass(userInfo);
        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"OpenConnect {host}:{effectivePort}" : fragment,
            Protocol = ProxyProtocol.OpenConnect,
            Server = host,
            Port = effectivePort,
            Username = user,
            Password = pass,
            Security = "tls",
            Sni = NullIfEmpty(GetQuery(query, "sni", host)),
            AllowInsecure = IsTrue(GetQuery(query, "insecure", GetQuery(query, "allowInsecure")))
        };
    }

    private static ServerProfile? ParseSshUri(string raw)
    {
        var (userInfo, host, port, query, fragment) = SplitUriParts(raw);
        if (string.IsNullOrWhiteSpace(host)) return null;
        var effectivePort = port > 0 ? port : 22;
        var (user, pass) = SplitUserPass(userInfo);
        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"SSH {host}:{effectivePort}" : fragment,
            Protocol = ProxyProtocol.Ssh,
            Server = host,
            Port = effectivePort,
            Username = string.IsNullOrWhiteSpace(user) ? "root" : user,
            Password = pass,
            SshPrivateKey = NullIfEmpty(GetQuery(query, "pk", GetQuery(query, "private_key")))
        };
    }

    private static ServerProfile? ParseAnyTlsUri(string raw)
    {
        var (userInfo, host, port, query, fragment) = SplitUriParts(raw);
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return null;
        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"AnyTLS {host}:{port}" : fragment,
            Protocol = ProxyProtocol.AnyTls,
            Server = host,
            Port = port,
            Password = Uri.UnescapeDataString(userInfo),
            Security = "tls",
            Sni = NullIfEmpty(GetQuery(query, "sni", GetQuery(query, "peer", host))),
            Alpn = NullIfEmpty(GetQuery(query, "alpn")),
            Fingerprint = NullIfEmpty(GetQuery(query, "fp")),
            AllowInsecure = IsTrue(GetQuery(query, "insecure", GetQuery(query, "allowInsecure")))
        };
    }

    private static ServerProfile? ParseShadowTlsUri(string raw)
    {
        var (userInfo, host, port, query, fragment) = SplitUriParts(raw);
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return null;
        var ver = int.TryParse(GetQuery(query, "version", GetQuery(query, "v", "3")), out var v) ? v : 3;
        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"ShadowTLS {host}:{port}" : fragment,
            Protocol = ProxyProtocol.ShadowTls,
            Server = host,
            Port = port,
            Password = Uri.UnescapeDataString(userInfo),
            ShadowTlsVersion = ver is >= 1 and <= 3 ? ver : 3,
            Security = "tls",
            Sni = NullIfEmpty(GetQuery(query, "sni", GetQuery(query, "peer", host))),
            Alpn = NullIfEmpty(GetQuery(query, "alpn")),
            Fingerprint = NullIfEmpty(GetQuery(query, "fp")),
            AllowInsecure = IsTrue(GetQuery(query, "insecure", GetQuery(query, "allowInsecure")))
        };
    }

    private static ServerProfile? ParseTailscaleUri(string raw)
    {
        var (userInfo, host, port, query, fragment) = SplitUriParts(raw);
        var authKey = !string.IsNullOrWhiteSpace(userInfo)
            ? Uri.UnescapeDataString(userInfo)
            : GetQuery(query, "auth_key", GetQuery(query, "authkey"));
        if (string.IsNullOrWhiteSpace(authKey)) return null;
        var effectiveHost = string.IsNullOrWhiteSpace(host) ? "tailscale" : host;
        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(fragment) ? $"Tailscale ({effectiveHost})" : fragment,
            Protocol = ProxyProtocol.Tailscale,
            Server = effectiveHost,
            Port = port > 0 ? port : 443,
            TailscaleAuthKey = authKey,
            Password = authKey
        };
    }

    private static (string? user, string? pass) SplitUserPass(string userInfo)
    {
        if (string.IsNullOrWhiteSpace(userInfo)) return (null, null);
        var decoded = userInfo.Contains(':') ? userInfo : (TryDecodeBase64(userInfo) ?? userInfo);
        var idx = decoded.IndexOf(':');
        if (idx >= 0)
        {
            return (Uri.UnescapeDataString(decoded[..idx]), Uri.UnescapeDataString(decoded[(idx + 1)..]));
        }
        return (Uri.UnescapeDataString(decoded), null);
    }

    private static List<ServerProfile> TryParseJsonConfig(string json, string? subscriptionId)
    {
        var list = new List<ServerProfile>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("outbounds", out var outbounds) &&
                outbounds.ValueKind == JsonValueKind.Array)
            {
                foreach (var ob in outbounds.EnumerateArray())
                {
                    var type = GetJsonStr(ob, "type", GetJsonStr(ob, "protocol")).ToLowerInvariant();
                    if (type is "direct" or "block" or "dns" or "selector" or "urltest" or "freedom" or "blackhole" or "")
                        continue;

                    var tag = GetJsonStr(ob, "tag", $"{type.ToUpperInvariant()} Node");
                    var server = GetJsonStr(ob, "server");
                    var port = GetJsonInt(ob, "server_port", 0);

                    list.Add(new ServerProfile
                    {
                        Name = tag,
                        Protocol = MapJsonProtocol(type),
                        Server = server,
                        Port = port,
                        RawOutboundJson = ob.GetRawText(),
                        RawShareLink = ob.GetRawText(),
                        SubscriptionId = subscriptionId
                    });
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                     doc.RootElement.TryGetProperty("type", out _))
            {
                var type = GetJsonStr(doc.RootElement, "type").ToLowerInvariant();
                var tag = GetJsonStr(doc.RootElement, "tag", $"{type.ToUpperInvariant()} Node");
                list.Add(new ServerProfile
                {
                    Name = tag,
                    Protocol = MapJsonProtocol(type),
                    Server = GetJsonStr(doc.RootElement, "server"),
                    Port = GetJsonInt(doc.RootElement, "server_port", 0),
                    RawOutboundJson = doc.RootElement.GetRawText(),
                    RawShareLink = json,
                    SubscriptionId = subscriptionId
                });
            }
        }
        catch
        {
            // Ignore malformed JSON
        }
        return list;
    }

    private static List<ServerProfile> TryParseClashYaml(string yamlText, string? subscriptionId)
    {
        var list = new List<ServerProfile>();
        try
        {
            var deserializer = new DeserializerBuilder().Build();
            var root = deserializer.Deserialize<Dictionary<object, object>>(yamlText);
            if (root == null || !root.TryGetValue("proxies", out var proxiesObj) || proxiesObj is not IList<object> proxies)
                return list;

            foreach (var item in proxies)
            {
                if (item is not IDictionary<object, object> p) continue;
                var type = GetYamlStr(p, "type").ToLowerInvariant();
                var name = GetYamlStr(p, "name", "Clash Proxy");
                var server = GetYamlStr(p, "server");
                var port = GetYamlInt(p, "port", 443);
                if (string.IsNullOrWhiteSpace(server) || port <= 0) continue;

                var profile = new ServerProfile
                {
                    Name = name,
                    Server = server,
                    Port = port,
                    SubscriptionId = subscriptionId,
                    Sni = NullIfEmpty(GetYamlStr(p, "sni", GetYamlStr(p, "servername"))),
                    AllowInsecure = GetYamlBool(p, "skip-cert-verify"),
                    Fingerprint = NullIfEmpty(GetYamlStr(p, "client-fingerprint"))
                };

                switch (type)
                {
                    case "vless":
                        profile.Protocol = ProxyProtocol.Vless;
                        profile.Uuid = GetYamlStr(p, "uuid");
                        profile.Flow = NullIfEmpty(GetYamlStr(p, "flow"));
                        profile.Network = NormalizeNetwork(GetYamlStr(p, "network", "tcp"));
                        profile.Security = GetYamlBool(p, "tls") ? "tls" : "none";
                        if (p.TryGetValue("reality-opts", out var ro) && ro is IDictionary<object, object> rDict)
                        {
                            profile.Security = "reality";
                            profile.RealityPublicKey = NullIfEmpty(GetYamlStr(rDict, "public-key"));
                            profile.RealityShortId = NullIfEmpty(GetYamlStr(rDict, "short-id"));
                        }
                        ApplyClashTransportOpts(p, profile);
                        break;

                    case "vmess":
                        profile.Protocol = ProxyProtocol.Vmess;
                        profile.Uuid = GetYamlStr(p, "uuid");
                        profile.AlterId = GetYamlInt(p, "alterId", 0);
                        profile.Method = GetYamlStr(p, "cipher", "auto");
                        profile.Network = NormalizeNetwork(GetYamlStr(p, "network", "tcp"));
                        profile.Security = GetYamlBool(p, "tls") ? "tls" : "none";
                        ApplyClashTransportOpts(p, profile);
                        break;

                    case "trojan":
                        profile.Protocol = ProxyProtocol.Trojan;
                        profile.Password = GetYamlStr(p, "password");
                        profile.Network = NormalizeNetwork(GetYamlStr(p, "network", "tcp"));
                        profile.Security = "tls";
                        ApplyClashTransportOpts(p, profile);
                        break;

                    case "ss":
                        profile.Protocol = ProxyProtocol.Shadowsocks;
                        profile.Method = GetYamlStr(p, "cipher");
                        profile.Password = GetYamlStr(p, "password");
                        break;

                    case "hysteria2":
                        profile.Protocol = ProxyProtocol.Hysteria2;
                        profile.Password = GetYamlStr(p, "password");
                        profile.Obfs = NullIfEmpty(GetYamlStr(p, "obfs"));
                        profile.ObfsPassword = NullIfEmpty(GetYamlStr(p, "obfs-password"));
                        profile.Security = "tls";
                        break;

                    case "tuic":
                        profile.Protocol = ProxyProtocol.Tuic;
                        profile.Uuid = GetYamlStr(p, "uuid");
                        profile.Password = GetYamlStr(p, "password");
                        profile.CongestionControl = NullIfEmpty(GetYamlStr(p, "congestion-controller", "bbr"));
                        profile.UdpRelayMode = NullIfEmpty(GetYamlStr(p, "udp-relay-mode", "native"));
                        profile.Security = "tls";
                        break;

                    case "wireguard":
                        profile.Protocol = ProxyProtocol.WireGuard;
                        profile.WgPrivateKey = GetYamlStr(p, "private-key");
                        profile.WgPublicKey = GetYamlStr(p, "public-key");
                        profile.WgPreSharedKey = NullIfEmpty(GetYamlStr(p, "pre-shared-key"));
                        profile.WgAddress = NullIfEmpty(GetYamlStr(p, "ip", "10.0.0.2")) is { } ipAddr
                            ? (ipAddr.Contains('/') ? ipAddr : $"{ipAddr}/32")
                            : "10.0.0.2/32";
                        break;

                    default:
                        continue;
                }

                profile.RawShareLink = JsonSerializer.Serialize(profile);
                list.Add(profile);
            }
        }
        catch
        {
            // Ignore malformed YAML
        }
        return list;
    }

    private static void ApplyClashTransportOpts(IDictionary<object, object> p, ServerProfile profile)
    {
        if (p.TryGetValue("ws-opts", out var ws) && ws is IDictionary<object, object> wsDict)
        {
            profile.Path = NullIfEmpty(GetYamlStr(wsDict, "path"));
            if (wsDict.TryGetValue("headers", out var hdrs) && hdrs is IDictionary<object, object> hDict)
                profile.Host = NullIfEmpty(GetYamlStr(hDict, "Host", GetYamlStr(hDict, "host")));
        }
        else if (p.TryGetValue("grpc-opts", out var grpc) && grpc is IDictionary<object, object> gDict)
        {
            profile.ServiceName = NullIfEmpty(GetYamlStr(gDict, "grpc-service-name"));
        }
    }

    private static ProxyProtocol MapJsonProtocol(string type) => type switch
    {
        "vless" => ProxyProtocol.Vless,
        "vmess" => ProxyProtocol.Vmess,
        "trojan" => ProxyProtocol.Trojan,
        "shadowsocks" => ProxyProtocol.Shadowsocks,
        "hysteria2" => ProxyProtocol.Hysteria2,
        "tuic" => ProxyProtocol.Tuic,
        "wireguard" => ProxyProtocol.WireGuard,
        "openconnect" => ProxyProtocol.OpenConnect,
        "ssh" => ProxyProtocol.Ssh,
        "anytls" => ProxyProtocol.AnyTls,
        "shadowtls" => ProxyProtocol.ShadowTls,
        "tailscale" => ProxyProtocol.Tailscale,
        "socks" => ProxyProtocol.Socks,
        "http" => ProxyProtocol.Http,
        _ => ProxyProtocol.RawJson
    };

    private static (string userInfo, string host, int port, Dictionary<string, string> query, string fragment) SplitUriParts(string raw)
    {
        var idx = raw.IndexOf("://", StringComparison.Ordinal);
        var rest = idx >= 0 ? raw[(idx + 3)..] : raw;

        var fragment = string.Empty;
        var hashIdx = rest.IndexOf('#');
        if (hashIdx >= 0)
        {
            fragment = Uri.UnescapeDataString(rest[(hashIdx + 1)..]);
            rest = rest[..hashIdx];
        }

        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var qIdx = rest.IndexOf('?');
        if (qIdx >= 0)
        {
            var qStr = rest[(qIdx + 1)..];
            rest = rest[..qIdx];
            foreach (var pair in qStr.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eqIdx = pair.IndexOf('=');
                if (eqIdx > 0)
                {
                    var k = Uri.UnescapeDataString(pair[..eqIdx]);
                    var v = Uri.UnescapeDataString(pair[(eqIdx + 1)..]);
                    query[k] = v;
                }
            }
        }

        var userInfo = string.Empty;
        var atIdx = rest.LastIndexOf('@');
        if (atIdx >= 0)
        {
            userInfo = rest[..atIdx];
            rest = rest[(atIdx + 1)..];
        }

        // Strip trailing slash from host:port/
        rest = rest.TrimEnd('/');
        TrySplitHostPort(rest, out var host, out var port);
        return (userInfo, host, port, query, fragment);
    }

    private static bool TrySplitHostPort(string input, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var s = input.Trim();
        if (s.StartsWith('['))
        {
            var closeIdx = s.IndexOf(']');
            if (closeIdx <= 1) return false;
            host = s[1..closeIdx];
            if (closeIdx + 1 < s.Length && s[closeIdx + 1] == ':')
            {
                return int.TryParse(s[(closeIdx + 2)..], out port);
            }
            port = 443;
            return true;
        }

        var colonIdx = s.LastIndexOf(':');
        if (colonIdx <= 0) return false;
        host = s[..colonIdx];
        return int.TryParse(s[(colonIdx + 1)..], out port);
    }

    public static string? TryDecodeBase64(string text)
    {
        try
        {
            var clean = Regex.Replace(text, @"\s+", "")
                .Replace('-', '+')
                .Replace('_', '/');
            var mod = clean.Length % 4;
            if (mod != 0) clean = clean.PadRight(clean.Length + (4 - mod), '=');
            var bytes = Convert.FromBase64String(clean);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeNetwork(string net) => net.ToLowerInvariant() switch
    {
        "websocket" or "ws" => "ws",
        "grpc" => "grpc",
        "httpupgrade" => "httpupgrade",
        "h2" or "http" => "http",
        _ => "tcp"
    };

    private static string GetQuery(Dictionary<string, string> q, string key, string fallback = "")
        => q.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val) ? val : fallback;

    private static bool IsTrue(string val)
        => val.Equals("1", StringComparison.OrdinalIgnoreCase) ||
           val.Equals("true", StringComparison.OrdinalIgnoreCase) ||
           val.Equals("yes", StringComparison.OrdinalIgnoreCase);

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string GetJsonStr(JsonElement el, string prop, string fallback = "")
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? fallback,
            JsonValueKind.Number => v.ToString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => fallback
        };
    }

    private static int GetJsonInt(JsonElement el, string prop, int fallback = 0)
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var si)) return si;
        return fallback;
    }

    private static bool GetJsonBool(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;

    private static string GetYamlStr(IDictionary<object, object> d, string key, string fallback = "")
        => d.TryGetValue(key, out var v) && v != null ? v.ToString() ?? fallback : fallback;

    private static int GetYamlInt(IDictionary<object, object> d, string key, int fallback = 0)
        => d.TryGetValue(key, out var v) && v != null && int.TryParse(v.ToString(), out var i) ? i : fallback;

    private static bool GetYamlBool(IDictionary<object, object> d, string key)
        => d.TryGetValue(key, out var v) && v != null &&
           (v.ToString()!.Equals("true", StringComparison.OrdinalIgnoreCase) || v.ToString() == "1");
}
