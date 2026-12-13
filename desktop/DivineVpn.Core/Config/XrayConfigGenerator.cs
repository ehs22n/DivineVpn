using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DivineVpn.Core.Models;

namespace DivineVpn.Core.Config;

public static class XrayConfigGenerator
{
    public static bool IsSupported(ServerProfile profile)
    {
        if (profile.Protocol is ProxyProtocol.Vless or ProxyProtocol.Vmess or ProxyProtocol.Trojan
            or ProxyProtocol.Shadowsocks or ProxyProtocol.Socks or ProxyProtocol.Http or ProxyProtocol.WireGuard)
        {
            return true;
        }
        if (profile.Protocol == ProxyProtocol.RawJson && !string.IsNullOrWhiteSpace(profile.RawOutboundJson))
        {
            try
            {
                var node = JsonNode.Parse(profile.RawOutboundJson)?.AsObject();
                return node != null && node.ContainsKey("protocol");
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    public static string Generate(
        ServerProfile profile,
        AppSettings settings,
        bool androidMode = false,
        IReadOnlyDictionary<string, string[]>? preResolvedHosts = null,
        string? detectedDirectDns = null)
    {
        var mixedPort = settings.MixedPort > 0 ? settings.MixedPort : 10808;
        var remoteDns = NormalizeDns(settings.RemoteDns, "1.1.1.1");
        var directDns = NormalizeDirectDns(settings.DirectDns, detectedDirectDns);

        var inbounds = new JsonArray();
        if (androidMode)
        {
            inbounds.Add(new JsonObject
            {
                ["tag"] = "socks-in",
                ["listen"] = "127.0.0.1",
                ["port"] = mixedPort,
                ["protocol"] = "socks",
                ["settings"] = new JsonObject
                {
                    ["auth"] = "noauth",
                    ["udp"] = true
                },
                ["sniffing"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["destOverride"] = new JsonArray("http", "tls", "quic")
                }
            });
        }
        else
        {
            inbounds.Add(new JsonObject
            {
                ["tag"] = "http-in",
                ["listen"] = "127.0.0.1",
                ["port"] = mixedPort,
                ["protocol"] = "http",
                ["settings"] = new JsonObject
                {
                    ["allowTransparent"] = false
                },
                ["sniffing"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["destOverride"] = new JsonArray("http", "tls", "quic")
                }
            });

            inbounds.Add(new JsonObject
            {
                ["tag"] = "socks-in",
                ["listen"] = "127.0.0.1",
                ["port"] = mixedPort + 1,
                ["protocol"] = "socks",
                ["settings"] = new JsonObject
                {
                    ["auth"] = "noauth",
                    ["udp"] = true
                },
                ["sniffing"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["destOverride"] = new JsonArray("http", "tls", "quic")
                }
            });
        }

        var outbounds = new JsonArray
        {
            BuildProxyOutbound(profile, preResolvedHosts),
            new JsonObject
            {
                ["tag"] = "direct",
                ["protocol"] = "freedom",
                ["settings"] = new JsonObject
                {
                    ["domainStrategy"] = "UseIPv4"
                }
            },
            new JsonObject
            {
                ["tag"] = "block",
                ["protocol"] = "blackhole",
                ["settings"] = new JsonObject()
            }
        };

        var rules = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "field",
                ["ip"] = new JsonArray("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "127.0.0.0/8", "::1/128", "fc00::/7"),
                ["outboundTag"] = "direct"
            }
        };

        var bypassPatterns = new JsonArray();
        foreach (var rule in settings.BypassDomains.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Pattern)))
        {
            var pat = rule.Pattern.Trim().TrimStart('.');
            bypassPatterns.Add(rule.IncludeSubdomains ? $"domain:{pat}" : $"full:{pat}");
        }
        if (bypassPatterns.Count > 0)
        {
            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["domain"] = bypassPatterns,
                ["outboundTag"] = "direct"
            });
        }

        if (settings.RoutingMode == RoutingMode.BypassIran)
        {
            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["domain"] = new JsonArray("domain:ir"),
                ["outboundTag"] = "direct"
            });
        }

        rules.Add(new JsonObject
        {
            ["type"] = "field",
            ["network"] = "tcp,udp",
            ["outboundTag"] = settings.RoutingMode == RoutingMode.Direct ? "direct" : "proxy"
        });

        var root = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["loglevel"] = "warning"
            },
            ["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray
                {
                    remoteDns,
                    new JsonObject
                    {
                        ["address"] = directDns,
                        ["domains"] = new JsonArray("domain:ir")
                    }
                }
            },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["routing"] = new JsonObject
            {
                ["domainStrategy"] = "AsIs",
                ["rules"] = rules
            }
        };

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonObject BuildProxyOutbound(
        ServerProfile profile,
        IReadOnlyDictionary<string, string[]>? preResolvedHosts)
    {
        if (profile.Protocol == ProxyProtocol.RawJson && !string.IsNullOrWhiteSpace(profile.RawOutboundJson))
        {
            try
            {
                var parsed = JsonNode.Parse(profile.RawOutboundJson)?.AsObject();
                if (parsed != null)
                {
                    parsed["tag"] = "proxy";
                    return parsed;
                }
            }
            catch { }
        }

        var server = profile.Server.Trim();
        var resolvedAddress = server;
        if (preResolvedHosts != null &&
            preResolvedHosts.TryGetValue(server, out var ips) &&
            ips.Length > 0 &&
            !string.IsNullOrWhiteSpace(ips[0]))
        {
            resolvedAddress = ips[0];
        }

        var outbound = new JsonObject { ["tag"] = "proxy" };
        switch (profile.Protocol)
        {
            case ProxyProtocol.Vless:
                outbound["protocol"] = "vless";
                var vlessUser = new JsonObject
                {
                    ["id"] = profile.Uuid ?? string.Empty,
                    ["encryption"] = "none"
                };
                if (!string.IsNullOrWhiteSpace(profile.Flow))
                {
                    vlessUser["flow"] = profile.Flow;
                }
                outbound["settings"] = new JsonObject
                {
                    ["vnext"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["address"] = resolvedAddress,
                            ["port"] = profile.Port,
                            ["users"] = new JsonArray { vlessUser }
                        }
                    }
                };
                outbound["streamSettings"] = BuildStreamSettings(profile, server);
                break;

            case ProxyProtocol.Vmess:
                outbound["protocol"] = "vmess";
                outbound["settings"] = new JsonObject
                {
                    ["vnext"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["address"] = resolvedAddress,
                            ["port"] = profile.Port,
                            ["users"] = new JsonArray
                            {
                                new JsonObject
                                {
                                    ["id"] = profile.Uuid ?? string.Empty,
                                    ["alterId"] = profile.AlterId,
                                    ["security"] = string.IsNullOrWhiteSpace(profile.Method) ? "auto" : profile.Method
                                }
                            }
                        }
                    }
                };
                outbound["streamSettings"] = BuildStreamSettings(profile, server);
                break;

            case ProxyProtocol.Trojan:
                outbound["protocol"] = "trojan";
                outbound["settings"] = new JsonObject
                {
                    ["servers"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["address"] = resolvedAddress,
                            ["port"] = profile.Port,
                            ["password"] = profile.Password ?? string.Empty
                        }
                    }
                };
                outbound["streamSettings"] = BuildStreamSettings(profile, server);
                break;

            case ProxyProtocol.Shadowsocks:
                outbound["protocol"] = "shadowsocks";
                outbound["settings"] = new JsonObject
                {
                    ["servers"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["address"] = resolvedAddress,
                            ["port"] = profile.Port,
                            ["method"] = string.IsNullOrWhiteSpace(profile.Method) ? "aes-256-gcm" : profile.Method,
                            ["password"] = profile.Password ?? string.Empty
                        }
                    }
                };
                break;

            case ProxyProtocol.Socks:
                outbound["protocol"] = "socks";
                var socksServer = new JsonObject
                {
                    ["address"] = resolvedAddress,
                    ["port"] = profile.Port
                };
                if (!string.IsNullOrWhiteSpace(profile.Username))
                {
                    socksServer["users"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["user"] = profile.Username,
                            ["pass"] = profile.Password ?? string.Empty
                        }
                    };
                }
                outbound["settings"] = new JsonObject
                {
                    ["servers"] = new JsonArray { socksServer }
                };
                break;

            case ProxyProtocol.Http:
                outbound["protocol"] = "http";
                var httpServer = new JsonObject
                {
                    ["address"] = resolvedAddress,
                    ["port"] = profile.Port
                };
                if (!string.IsNullOrWhiteSpace(profile.Username))
                {
                    httpServer["users"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["user"] = profile.Username,
                            ["pass"] = profile.Password ?? string.Empty
                        }
                    };
                }
                outbound["settings"] = new JsonObject
                {
                    ["servers"] = new JsonArray { httpServer }
                };
                break;

            case ProxyProtocol.WireGuard:
                outbound["protocol"] = "wireguard";
                var addrList = (profile.WgAddress ?? "10.0.0.2/32")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var addresses = new JsonArray();
                foreach (var a in addrList) addresses.Add(a);
                var peer = new JsonObject
                {
                    ["publicKey"] = profile.WgPublicKey ?? string.Empty,
                    ["endpoint"] = $"{resolvedAddress}:{profile.Port}"
                };
                if (!string.IsNullOrWhiteSpace(profile.WgPreSharedKey))
                {
                    peer["preSharedKey"] = profile.WgPreSharedKey;
                }
                var wgSettings = new JsonObject
                {
                    ["secretKey"] = profile.WgPrivateKey ?? string.Empty,
                    ["address"] = addresses,
                    ["peers"] = new JsonArray { peer },
                    ["mtu"] = profile.WgMtu > 0 ? profile.WgMtu : 1420
                };
                if (!string.IsNullOrWhiteSpace(profile.WgReserved))
                {
                    var parts = profile.WgReserved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var resArr = new JsonArray();
                    foreach (var p in parts)
                    {
                        if (int.TryParse(p, out var num)) resArr.Add(num);
                    }
                    if (resArr.Count > 0) wgSettings["reserved"] = resArr;
                }
                outbound["settings"] = wgSettings;
                break;

            default:
                throw new NotSupportedException($"Protocol {profile.Protocol} is not supported by Xray engine; switch to sing-box.");
        }

        return outbound;
    }

    private static JsonObject BuildStreamSettings(ServerProfile profile, string originalServer)
    {
        var net = (profile.Network ?? "tcp").Trim().ToLowerInvariant();
        if (net is "splithttp" or "xhttp") net = "xhttp";
        if (string.IsNullOrEmpty(net)) net = "tcp";

        var stream = new JsonObject
        {
            ["network"] = net
        };

        var sec = (profile.Security ?? "none").Trim().ToLowerInvariant();
        var effectiveSni = !string.IsNullOrWhiteSpace(profile.Sni)
            ? profile.Sni.Trim()
            : (!string.IsNullOrWhiteSpace(profile.Host) ? profile.Host.Trim() : originalServer);

        if (sec == "reality")
        {
            stream["security"] = "reality";
            var reality = new JsonObject
            {
                ["serverName"] = effectiveSni,
                ["fingerprint"] = string.IsNullOrWhiteSpace(profile.Fingerprint) ? "chrome" : profile.Fingerprint.Trim(),
                ["publicKey"] = profile.RealityPublicKey ?? string.Empty,
                ["shortId"] = profile.RealityShortId ?? string.Empty
            };
            if (!string.IsNullOrWhiteSpace(profile.RealitySpiderX))
            {
                reality["spiderX"] = profile.RealitySpiderX.Trim();
            }
            stream["realitySettings"] = reality;
        }
        else if (sec is "tls" or "xtls")
        {
            stream["security"] = "tls";
            var tls = new JsonObject
            {
                ["serverName"] = effectiveSni,
                ["allowInsecure"] = profile.AllowInsecure
            };
            if (!string.IsNullOrWhiteSpace(profile.Fingerprint))
            {
                tls["fingerprint"] = profile.Fingerprint.Trim();
            }
            if (!string.IsNullOrWhiteSpace(profile.Alpn))
            {
                var alpnArr = new JsonArray();
                foreach (var a in profile.Alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    alpnArr.Add(a);
                }
                if (alpnArr.Count > 0) tls["alpn"] = alpnArr;
            }
            stream["tlsSettings"] = tls;
        }
        else
        {
            stream["security"] = "none";
        }

        switch (net)
        {
            case "ws":
                var ws = new JsonObject
                {
                    ["path"] = string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path
                };
                if (!string.IsNullOrWhiteSpace(profile.Host))
                {
                    ws["headers"] = new JsonObject { ["Host"] = profile.Host.Trim() };
                }
                stream["wsSettings"] = ws;
                break;

            case "httpupgrade":
                var hu = new JsonObject
                {
                    ["path"] = string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path
                };
                if (!string.IsNullOrWhiteSpace(profile.Host))
                {
                    hu["host"] = profile.Host.Trim();
                }
                stream["httpupgradeSettings"] = hu;
                break;

            case "xhttp":
                var xh = new JsonObject
                {
                    ["path"] = string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path
                };
                if (!string.IsNullOrWhiteSpace(profile.Host))
                {
                    xh["host"] = profile.Host.Trim();
                }
                stream["xhttpSettings"] = xh;
                break;

            case "grpc":
                stream["grpcSettings"] = new JsonObject
                {
                    ["serviceName"] = profile.ServiceName ?? string.Empty
                };
                break;

            case "tcp":
                if (string.Equals(profile.HeaderType, "http", StringComparison.OrdinalIgnoreCase))
                {
                    var reqHeaders = new JsonObject();
                    if (!string.IsNullOrWhiteSpace(profile.Host))
                    {
                        reqHeaders["Host"] = new JsonArray(profile.Host.Trim());
                    }
                    stream["tcpSettings"] = new JsonObject
                    {
                        ["header"] = new JsonObject
                        {
                            ["type"] = "http",
                            ["request"] = new JsonObject
                            {
                                ["path"] = new JsonArray(string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path),
                                ["headers"] = reqHeaders
                            }
                        }
                    };
                }
                break;
        }

        return stream;
    }

    private static string NormalizeDns(string? dns, string fallback)
    {
        var raw = (dns ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw)) return fallback;
        if (raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("tls://", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(raw, out _))
        {
            return raw;
        }
        return fallback;
    }

    private static string NormalizeDirectDns(string? directDns, string? detectedDns)
    {
        var raw = (directDns ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw) || string.Equals(raw, "auto", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(detectedDns) && IPAddress.TryParse(detectedDns, out _))
                return detectedDns;
            return "localhost";
        }
        return NormalizeDns(raw, "localhost");
    }
}
