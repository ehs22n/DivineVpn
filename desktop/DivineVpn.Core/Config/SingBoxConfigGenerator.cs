using System.Text.Json;
using System.Text.Json.Nodes;
using DivineVpn.Core.Models;

namespace DivineVpn.Core.Config;

public static class SingBoxConfigGenerator
{
    private static readonly string[] IranBypassSuffixes =
    [
        ".ir",
        "aparat.com",
        "digikala.com",
        "divar.ir",
        "snapp.ir",
        "shaparak.ir",
        "cafebazaar.ir",
        "myket.ir",
        "torob.com",
        "sheypoor.com",
        "varzesh3.com",
        "filimo.com",
        "namava.ir",
        "telewebion.com",
        "rubika.ir",
        "eitaa.com",
        "bale.ai",
        "bankmellat.ir",
        "tejaratbank.ir",
        "parsian-bank.ir"
    ];

    public static string Generate(
        ServerProfile profile,
        AppSettings settings,
        IEnumerable<ServerProfile>? failoverBackups = null,
        bool androidMode = false)
    {
        var root = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["level"] = "info",
                ["timestamp"] = true
            }
        };

        var finalOutbound = settings.RoutingMode == RoutingMode.Direct ? "direct" : "proxy";

        // Collect user domain bypasses (active only)
        var userSuffixes = settings.BypassDomains
            .Where(d => d.Enabled && d.IncludeSubdomains && !string.IsNullOrWhiteSpace(d.Pattern))
            .Select(d => d.Pattern.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();

        var userExactDomains = settings.BypassDomains
            .Where(d => d.Enabled && !d.IncludeSubdomains && !string.IsNullOrWhiteSpace(d.Pattern))
            .Select(d => d.Pattern.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();

        var directDnsVal = settings.DirectDns?.Trim() ?? "auto";
        var directDnsObj = string.IsNullOrWhiteSpace(directDnsVal) ||
                           directDnsVal.Equals("auto", StringComparison.OrdinalIgnoreCase) ||
                           directDnsVal.Equals("local", StringComparison.OrdinalIgnoreCase)
            ? new JsonObject { ["tag"] = "dns-direct", ["type"] = "local" }
            : new JsonObject { ["tag"] = "dns-direct", ["type"] = "udp", ["server"] = directDnsVal };

        // DNS configuration
        var dnsServers = new JsonArray
        {
            new JsonObject
            {
                ["tag"] = "dns-remote",
                ["type"] = "https",
                ["server"] = string.IsNullOrWhiteSpace(settings.RemoteDns) ? "1.1.1.1" : settings.RemoteDns.Trim(),
                ["detour"] = finalOutbound
            },
            directDnsObj
        };

        var dnsRules = new JsonArray();
        var combinedDnsSuffixes = new List<string>();
        if (settings.RoutingMode == RoutingMode.BypassIran)
            combinedDnsSuffixes.AddRange(IranBypassSuffixes);
        combinedDnsSuffixes.AddRange(userSuffixes);

        if (combinedDnsSuffixes.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var s in combinedDnsSuffixes.Distinct()) arr.Add(s);
            dnsRules.Add(new JsonObject
            {
                ["domain_suffix"] = arr,
                ["server"] = "dns-direct"
            });
        }

        if (userExactDomains.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var d in userExactDomains) arr.Add(d);
            dnsRules.Add(new JsonObject
            {
                ["domain"] = arr,
                ["server"] = "dns-direct"
            });
        }

        root["dns"] = new JsonObject
        {
            ["servers"] = dnsServers,
            ["rules"] = dnsRules,
            ["final"] = settings.RoutingMode == RoutingMode.Direct ? "dns-direct" : "dns-remote",
            ["strategy"] = "prefer_ipv4",
            ["cache_capacity"] = 4096
        };

        // Inbounds
        var inbounds = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = "mixed-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = settings.MixedPort > 0 ? settings.MixedPort : 10808
            }
        };

        if (settings.TunMode && !androidMode)
        {
            inbounds.Add(new JsonObject
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["address"] = new JsonArray { "172.19.0.1/30" },
                ["mtu"] = 9000,
                ["auto_route"] = true,
                ["strict_route"] = true,
                ["stack"] = "mixed"
            });
        }

        root["inbounds"] = inbounds;

        // Endpoints & Outbounds
        var outbounds = new JsonArray();
        var backups = (failoverBackups ?? Enumerable.Empty<ServerProfile>())
            .Where(b => b.Id != profile.Id && b.Protocol != ProxyProtocol.WireGuard)
            .Take(6)
            .ToList();

        if (profile.Protocol == ProxyProtocol.WireGuard)
        {
            root["endpoints"] = new JsonArray
            {
                BuildWireGuardEndpoint(profile, "proxy")
            };
        }
        else if (settings.AutoFailover && backups.Count > 0)
        {
            var tags = new JsonArray { "node-primary" };
            outbounds.Add(BuildProxyOutbound(profile, "node-primary"));

            for (int i = 0; i < backups.Count; i++)
            {
                var tag = $"node-backup-{i + 1}";
                tags.Add(tag);
                outbounds.Add(BuildProxyOutbound(backups[i], tag));
            }

            outbounds.Add(new JsonObject
            {
                ["type"] = "urltest",
                ["tag"] = "proxy",
                ["outbounds"] = tags,
                ["url"] = "https://www.gstatic.com/generate_204",
                ["interval"] = "20s",
                ["tolerance"] = 100,
                ["idle_timeout"] = "30m"
            });
        }
        else
        {
            outbounds.Add(BuildProxyOutbound(profile, "proxy"));
        }

        outbounds.Add(new JsonObject
        {
            ["type"] = "direct",
            ["tag"] = "direct"
        });

        root["outbounds"] = outbounds;

        // Route Rules
        var routeRules = new JsonArray
        {
            new JsonObject { ["action"] = "sniff" },
            new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" }
        };

        // Per-App Bypass (Desktop TUN mode uses kernel socket process matching)
        if (!androidMode)
        {
            var procNames = settings.BypassApps
                .Where(a => a.Enabled && !string.IsNullOrWhiteSpace(a.ProcessName))
                .Select(a => a.ProcessName.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var procPaths = settings.BypassApps
                .Where(a => a.Enabled && !string.IsNullOrWhiteSpace(a.ExecutablePath))
                .Select(a => a.ExecutablePath!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (procNames.Count > 0)
            {
                var arr = new JsonArray();
                foreach (var n in procNames) arr.Add(n);
                routeRules.Add(new JsonObject
                {
                    ["process_name"] = arr,
                    ["outbound"] = "direct"
                });
            }

            if (procPaths.Count > 0)
            {
                var arr = new JsonArray();
                foreach (var pp in procPaths) arr.Add(pp);
                routeRules.Add(new JsonObject
                {
                    ["process_path"] = arr,
                    ["outbound"] = "direct"
                });
            }
        }

        // Domain & Subdomain Bypass Rules
        if (combinedDnsSuffixes.Count > 0)
        {
            var suffixes = new JsonArray();
            foreach (var s in combinedDnsSuffixes.Distinct()) suffixes.Add(s);
            routeRules.Add(new JsonObject
            {
                ["domain_suffix"] = suffixes,
                ["outbound"] = "direct"
            });
        }

        if (userExactDomains.Count > 0)
        {
            var domains = new JsonArray();
            foreach (var d in userExactDomains) domains.Add(d);
            routeRules.Add(new JsonObject
            {
                ["domain"] = domains,
                ["outbound"] = "direct"
            });
        }

        var routeObj = new JsonObject
        {
            ["rules"] = routeRules,
            ["final"] = finalOutbound,
            ["default_domain_resolver"] = "dns-direct"
        };

        if (!androidMode)
        {
            routeObj["auto_detect_interface"] = true;
        }

        root["route"] = routeObj;

        root["experimental"] = new JsonObject
        {
            ["clash_api"] = new JsonObject
            {
                ["external_controller"] = $"127.0.0.1:{(settings.ClashApiPort > 0 ? settings.ClashApiPort : 19090)}"
            }
        };

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonObject BuildWireGuardEndpoint(ServerProfile p, string tag)
    {
        var addresses = new JsonArray();
        foreach (var addr in (p.WgAddress ?? "10.0.0.2/32").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            addresses.Add(addr.Contains('/') ? addr : $"{addr}/32");
        }
        if (addresses.Count == 0) addresses.Add("10.0.0.2/32");

        var peer = new JsonObject
        {
            ["address"] = p.Server,
            ["port"] = p.Port,
            ["public_key"] = p.WgPublicKey ?? string.Empty,
            ["allowed_ips"] = new JsonArray { "0.0.0.0/0", "::/0" }
        };

        if (!string.IsNullOrWhiteSpace(p.WgPreSharedKey))
            peer["pre_shared_key"] = p.WgPreSharedKey;

        if (!string.IsNullOrWhiteSpace(p.WgReserved))
        {
            var reservedParts = p.WgReserved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (reservedParts.Length == 3 &&
                int.TryParse(reservedParts[0], out var r0) &&
                int.TryParse(reservedParts[1], out var r1) &&
                int.TryParse(reservedParts[2], out var r2))
            {
                peer["reserved"] = new JsonArray { r0, r1, r2 };
            }
        }

        return new JsonObject
        {
            ["type"] = "wireguard",
            ["tag"] = tag,
            ["address"] = addresses,
            ["private_key"] = p.WgPrivateKey ?? string.Empty,
            ["mtu"] = p.WgMtu > 0 ? p.WgMtu : 1420,
            ["peers"] = new JsonArray { peer }
        };
    }

    private static JsonObject BuildProxyOutbound(ServerProfile p, string tag)
    {
        if (p.Protocol == ProxyProtocol.RawJson && !string.IsNullOrWhiteSpace(p.RawOutboundJson))
        {
            var node = JsonNode.Parse(p.RawOutboundJson)?.AsObject();
            if (node != null)
            {
                node["tag"] = tag;
                return node;
            }
        }

        var ob = new JsonObject();
        switch (p.Protocol)
        {
            case ProxyProtocol.Vless:
                ob["type"] = "vless";
                ob["tag"] = tag;
                ob["server"] = p.Server;
                ob["server_port"] = p.Port;
                ob["uuid"] = p.Uuid ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(p.Flow))
                    ob["flow"] = p.Flow;
                AttachDialStability(ob);
                AttachTransport(ob, p);
                AttachTls(ob, p);
                break;

            case ProxyProtocol.Vmess:
                ob["type"] = "vmess";
                ob["tag"] = tag;
                ob["server"] = p.Server;
                ob["server_port"] = p.Port;
                ob["uuid"] = p.Uuid ?? string.Empty;
                ob["security"] = string.IsNullOrWhiteSpace(p.Method) ? "auto" : p.Method;
                if (p.AlterId > 0) ob["alter_id"] = p.AlterId;
                AttachDialStability(ob);
                AttachTransport(ob, p);
                AttachTls(ob, p);
                break;

            case ProxyProtocol.Trojan:
                ob["type"] = "trojan";
                ob["tag"] = tag;
                ob["server"] = p.Server;
                ob["server_port"] = p.Port;
                ob["password"] = p.Password ?? string.Empty;
                AttachDialStability(ob);
                AttachTransport(ob, p);
                AttachTls(ob, p);
                break;

            case ProxyProtocol.Shadowsocks:
                ob["type"] = "shadowsocks";
                ob["tag"] = tag;
                ob["server"] = p.Server;
                ob["server_port"] = p.Port;
                ob["method"] = string.IsNullOrWhiteSpace(p.Method) ? "aes-256-gcm" : p.Method;
                ob["password"] = p.Password ?? string.Empty;
                AttachDialStability(ob);
                break;

            case ProxyProtocol.Hysteria2:
                ob["type"] = "hysteria2";
                ob["tag"] = tag;
                ob["server"] = p.Server;
                ob["server_port"] = p.Port;
                ob["password"] = p.Password ?? string.Empty;
                if (p.UpMbps is > 0) ob["up_mbps"] = p.UpMbps.Value;
                if (p.DownMbps is > 0) ob["down_mbps"] = p.DownMbps.Value;
                if (!string.IsNullOrWhiteSpace(p.Obfs))
                {
                    var obfsObj = new JsonObject { ["type"] = p.Obfs };
                    if (!string.IsNullOrWhiteSpace(p.ObfsPassword))
                        obfsObj["password"] = p.ObfsPassword;
                    ob["obfs"] = obfsObj;
                }
                AttachDialStability(ob);
                AttachTls(ob, p, forceTls: true);
                break;

            case ProxyProtocol.Tuic:
                ob["type"] = "tuic";
                ob["tag"] = tag;
                ob["server"] = p.Server;
                ob["server_port"] = p.Port;
                ob["uuid"] = p.Uuid ?? string.Empty;
                ob["password"] = p.Password ?? string.Empty;
                ob["congestion_control"] = string.IsNullOrWhiteSpace(p.CongestionControl) ? "bbr" : p.CongestionControl;
                ob["udp_relay_mode"] = string.IsNullOrWhiteSpace(p.UdpRelayMode) ? "native" : p.UdpRelayMode;
                ob["heartbeat"] = "10s";
                ob["zero_rtt_handshake"] = false;
                AttachDialStability(ob);
                AttachTls(ob, p, forceTls: true);
                break;

            case ProxyProtocol.Socks:
                ob["type"] = "socks";
                ob["tag"] = tag;
                ob["server"] = p.Server;
                ob["server_port"] = p.Port;
                if (!string.IsNullOrWhiteSpace(p.Username)) ob["username"] = p.Username;
                if (!string.IsNullOrWhiteSpace(p.Password)) ob["password"] = p.Password;
                AttachDialStability(ob);
                break;

            case ProxyProtocol.Http:
                ob["type"] = "http";
                ob["tag"] = tag;
                ob["server"] = p.Server;
                ob["server_port"] = p.Port;
                if (!string.IsNullOrWhiteSpace(p.Username)) ob["username"] = p.Username;
                if (!string.IsNullOrWhiteSpace(p.Password)) ob["password"] = p.Password;
                AttachDialStability(ob);
                AttachTls(ob, p);
                break;

            default:
                ob["type"] = "direct";
                ob["tag"] = tag;
                break;
        }

        return ob;
    }

    private static void AttachDialStability(JsonObject ob)
    {
        ob["connect_timeout"] = "8s";
        ob["udp_fragment"] = true;
    }

    private static void AttachTransport(JsonObject ob, ServerProfile p)
    {
        var net = (p.Network ?? "tcp").ToLowerInvariant();
        if (net is "tcp" or "") return;

        var tr = new JsonObject();
        switch (net)
        {
            case "ws":
                tr["type"] = "ws";
                if (!string.IsNullOrWhiteSpace(p.Path)) tr["path"] = p.Path;
                if (!string.IsNullOrWhiteSpace(p.Host))
                    tr["headers"] = new JsonObject { ["Host"] = p.Host };
                break;

            case "httpupgrade":
                tr["type"] = "httpupgrade";
                if (!string.IsNullOrWhiteSpace(p.Path)) tr["path"] = p.Path;
                if (!string.IsNullOrWhiteSpace(p.Host)) tr["host"] = p.Host;
                break;

            case "grpc":
                tr["type"] = "grpc";
                tr["service_name"] = string.IsNullOrWhiteSpace(p.ServiceName) ? (p.Path ?? "grpc") : p.ServiceName;
                tr["idle_timeout"] = "15s";
                tr["ping_timeout"] = "15s";
                tr["permit_without_stream"] = true;
                break;

            case "http":
                tr["type"] = "http";
                if (!string.IsNullOrWhiteSpace(p.Path)) tr["path"] = p.Path;
                if (!string.IsNullOrWhiteSpace(p.Host))
                    tr["host"] = new JsonArray { p.Host };
                break;

            default:
                return;
        }

        ob["transport"] = tr;
    }

    private static void AttachTls(JsonObject ob, ServerProfile p, bool forceTls = false)
    {
        var sec = (p.Security ?? "none").ToLowerInvariant();
        if (!forceTls && sec == "none") return;

        var tls = new JsonObject { ["enabled"] = true };

        var sni = !string.IsNullOrWhiteSpace(p.Sni) ? p.Sni : (!string.IsNullOrWhiteSpace(p.Host) ? p.Host : p.Server);
        if (!string.IsNullOrWhiteSpace(sni))
            tls["server_name"] = sni;

        if (p.AllowInsecure && sec != "reality")
            tls["insecure"] = true;

        if (!string.IsNullOrWhiteSpace(p.Alpn))
        {
            var alpnArr = new JsonArray();
            foreach (var item in p.Alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                alpnArr.Add(item);
            if (alpnArr.Count > 0) tls["alpn"] = alpnArr;
        }

        var fp = !string.IsNullOrWhiteSpace(p.Fingerprint) ? p.Fingerprint : (sec == "reality" ? "chrome" : null);
        if (!string.IsNullOrWhiteSpace(fp))
        {
            tls["utls"] = new JsonObject
            {
                ["enabled"] = true,
                ["fingerprint"] = fp
            };
        }

        if (sec == "reality")
        {
            var reality = new JsonObject
            {
                ["enabled"] = true,
                ["public_key"] = p.RealityPublicKey ?? string.Empty
            };
            if (!string.IsNullOrWhiteSpace(p.RealityShortId))
                reality["short_id"] = p.RealityShortId;
            tls["reality"] = reality;
        }

        ob["tls"] = tls;
    }
}
