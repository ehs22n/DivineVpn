package com.divinevpn.app.config

import com.divinevpn.app.model.AppSettings
import com.divinevpn.app.model.ProxyProtocol
import com.divinevpn.app.model.RoutingMode
import com.divinevpn.app.model.ServerProfile
import org.json.JSONArray
import org.json.JSONObject
import java.net.InetAddress

object XrayConfigGenerator {

    fun isSupported(profile: ServerProfile): Boolean {
        if (profile.protocol in setOf(
                ProxyProtocol.VLESS,
                ProxyProtocol.VMESS,
                ProxyProtocol.TROJAN,
                ProxyProtocol.SHADOWSOCKS,
                ProxyProtocol.SOCKS,
                ProxyProtocol.HTTP,
                ProxyProtocol.WIREGUARD
            )
        ) {
            return true
        }
        if (profile.protocol == ProxyProtocol.RAW_JSON && !profile.rawOutboundJson.isNullOrBlank()) {
            return runCatching { JSONObject(profile.rawOutboundJson).has("protocol") }.getOrDefault(false)
        }
        return false
    }

    fun generate(
        profile: ServerProfile,
        settings: AppSettings,
        preResolvedHosts: Map<String, List<String>> = emptyMap(),
        detectedDirectDns: String? = null
    ): String {
        val mixedPort = settings.mixedPort.takeIf { it > 0 } ?: 10808
        val remoteDns = normalizeDns(settings.remoteDns, "1.1.1.1")
        val directDns = normalizeDirectDns(settings.directDns, detectedDirectDns)

        val listenHost = if (settings.shareVpnOnHotspot) "0.0.0.0" else "127.0.0.1"
        val inbounds = JSONArray().put(
            JSONObject()
                .put("tag", "socks-in")
                .put("listen", listenHost)
                .put("port", mixedPort)
                .put("protocol", "socks")
                .put("settings", JSONObject().put("auth", "noauth").put("udp", true))
                .put(
                    "sniffing",
                    JSONObject()
                        .put("enabled", true)
                        .put("destOverride", JSONArray().put("http").put("tls").put("quic"))
                )
        )

        if (settings.shareVpnOnHotspot) {
            inbounds.put(
                JSONObject()
                    .put("tag", "http-in")
                    .put("listen", "0.0.0.0")
                    .put("port", mixedPort + 1)
                    .put("protocol", "http")
                    .put("settings", JSONObject().put("allowTransparent", false))
                    .put(
                        "sniffing",
                        JSONObject()
                            .put("enabled", true)
                            .put("destOverride", JSONArray().put("http").put("tls").put("quic"))
                    )
            )
        }

        val outbounds = JSONArray()
            .put(buildProxyOutbound(profile, preResolvedHosts))
            .put(
                JSONObject()
                    .put("tag", "direct")
                    .put("protocol", "freedom")
                    .put("settings", JSONObject().put("domainStrategy", "UseIPv4"))
            )
            .put(
                JSONObject()
                    .put("tag", "block")
                    .put("protocol", "blackhole")
                    .put("settings", JSONObject())
            )

        val rules = JSONArray().put(
            JSONObject()
                .put("type", "field")
                .put(
                    "ip",
                    JSONArray()
                        .put("10.0.0.0/8")
                        .put("172.16.0.0/12")
                        .put("192.168.0.0/16")
                        .put("127.0.0.0/8")
                        .put("::1/128")
                        .put("fc00::/7")
                )
                .put("outboundTag", "direct")
        )

        val bypassPatterns = JSONArray()
        settings.bypassDomains
            .filter { it.enabled && it.pattern.isNotBlank() }
            .forEach { rule ->
                val pat = rule.pattern.trim().trimStart('.')
                bypassPatterns.put(if (rule.includeSubdomains) "domain:$pat" else "full:$pat")
            }
        if (bypassPatterns.length() > 0) {
            rules.put(
                JSONObject()
                    .put("type", "field")
                    .put("domain", bypassPatterns)
                    .put("outboundTag", "direct")
            )
        }

        if (settings.routingMode == RoutingMode.BYPASS_IRAN) {
            rules.put(
                JSONObject()
                    .put("type", "field")
                    .put("domain", JSONArray().put("domain:ir"))
                    .put("outboundTag", "direct")
            )
        }

        rules.put(
            JSONObject()
                .put("type", "field")
                .put("network", "tcp,udp")
                .put("outboundTag", if (settings.routingMode == RoutingMode.DIRECT) "direct" else "proxy")
        )

        val root = JSONObject()
            .put("log", JSONObject().put("loglevel", "warning"))
            .put(
                "dns",
                JSONObject().put(
                    "servers",
                    JSONArray()
                        .put(remoteDns)
                        .put(
                            JSONObject()
                                .put("address", directDns)
                                .put("domains", JSONArray().put("domain:ir"))
                        )
                )
            )
            .put("inbounds", inbounds)
            .put("outbounds", outbounds)
            .put(
                "routing",
                JSONObject()
                    .put("domainStrategy", "AsIs")
                    .put("rules", rules)
            )

        return root.toString(2)
    }

    private fun buildProxyOutbound(profile: ServerProfile, preResolvedHosts: Map<String, List<String>>): JSONObject {
        if (profile.protocol == ProxyProtocol.RAW_JSON && !profile.rawOutboundJson.isNullOrBlank()) {
            runCatching {
                val parsed = JSONObject(profile.rawOutboundJson)
                parsed.put("tag", "proxy")
                return parsed
            }
        }

        val server = profile.server.trim()
        val resolvedAddress = preResolvedHosts[server]?.firstOrNull()?.takeIf { it.isNotBlank() } ?: server
        val outbound = JSONObject().put("tag", "proxy")

        when (profile.protocol) {
            ProxyProtocol.VLESS -> {
                outbound.put("protocol", "vless")
                val user = JSONObject()
                    .put("id", profile.uuid ?: "")
                    .put("encryption", "none")
                if (!profile.flow.isNullOrBlank()) user.put("flow", profile.flow)
                outbound.put(
                    "settings",
                    JSONObject().put(
                        "vnext",
                        JSONArray().put(
                            JSONObject()
                                .put("address", resolvedAddress)
                                .put("port", profile.port)
                                .put("users", JSONArray().put(user))
                        )
                    )
                )
                outbound.put("streamSettings", buildStreamSettings(profile, server))
            }

            ProxyProtocol.VMESS -> {
                outbound.put("protocol", "vmess")
                val user = JSONObject()
                    .put("id", profile.uuid ?: "")
                    .put("alterId", profile.alterId)
                    .put("security", profile.method?.takeIf { it.isNotBlank() } ?: "auto")
                outbound.put(
                    "settings",
                    JSONObject().put(
                        "vnext",
                        JSONArray().put(
                            JSONObject()
                                .put("address", resolvedAddress)
                                .put("port", profile.port)
                                .put("users", JSONArray().put(user))
                        )
                    )
                )
                outbound.put("streamSettings", buildStreamSettings(profile, server))
            }

            ProxyProtocol.TROJAN -> {
                outbound.put("protocol", "trojan")
                outbound.put(
                    "settings",
                    JSONObject().put(
                        "servers",
                        JSONArray().put(
                            JSONObject()
                                .put("address", resolvedAddress)
                                .put("port", profile.port)
                                .put("password", profile.password ?: "")
                        )
                    )
                )
                outbound.put("streamSettings", buildStreamSettings(profile, server))
            }

            ProxyProtocol.SHADOWSOCKS -> {
                outbound.put("protocol", "shadowsocks")
                outbound.put(
                    "settings",
                    JSONObject().put(
                        "servers",
                        JSONArray().put(
                            JSONObject()
                                .put("address", resolvedAddress)
                                .put("port", profile.port)
                                .put("method", profile.method?.takeIf { it.isNotBlank() } ?: "aes-256-gcm")
                                .put("password", profile.password ?: "")
                        )
                    )
                )
            }

            ProxyProtocol.SOCKS -> {
                outbound.put("protocol", "socks")
                val srv = JSONObject().put("address", resolvedAddress).put("port", profile.port)
                if (!profile.username.isNullOrBlank()) {
                    srv.put(
                        "users",
                        JSONArray().put(
                            JSONObject().put("user", profile.username).put("pass", profile.password ?: "")
                        )
                    )
                }
                outbound.put("settings", JSONObject().put("servers", JSONArray().put(srv)))
            }

            ProxyProtocol.HTTP -> {
                outbound.put("protocol", "http")
                val srv = JSONObject().put("address", resolvedAddress).put("port", profile.port)
                if (!profile.username.isNullOrBlank()) {
                    srv.put(
                        "users",
                        JSONArray().put(
                            JSONObject().put("user", profile.username).put("pass", profile.password ?: "")
                        )
                    )
                }
                outbound.put("settings", JSONObject().put("servers", JSONArray().put(srv)))
            }

            ProxyProtocol.WIREGUARD -> {
                outbound.put("protocol", "wireguard")
                val addresses = JSONArray()
                (profile.wgAddress ?: "10.0.0.2/32")
                    .split(',')
                    .map { it.trim() }
                    .filter { it.isNotEmpty() }
                    .forEach { addresses.put(it) }
                val peer = JSONObject()
                    .put("publicKey", profile.wgPublicKey ?: "")
                    .put("endpoint", "$resolvedAddress:${profile.port}")
                if (!profile.wgPreSharedKey.isNullOrBlank()) {
                    peer.put("preSharedKey", profile.wgPreSharedKey)
                }
                val wg = JSONObject()
                    .put("secretKey", profile.wgPrivateKey ?: "")
                    .put("address", addresses)
                    .put("peers", JSONArray().put(peer))
                    .put("mtu", if (profile.wgMtu > 0) profile.wgMtu else 1420)
                if (!profile.wgReserved.isNullOrBlank()) {
                    val res = JSONArray()
                    profile.wgReserved.split(',').mapNotNull { it.trim().toIntOrNull() }.forEach { res.put(it) }
                    if (res.length() > 0) wg.put("reserved", res)
                }
                outbound.put("settings", wg)
            }

            else -> throw IllegalStateException("Protocol ${profile.protocol.name} is not supported by Xray; switch to sing-box.")
        }

        return outbound
    }

    private fun buildStreamSettings(profile: ServerProfile, originalServer: String): JSONObject {
        var net = profile.network.trim().lowercase()
        if (net == "splithttp" || net == "xhttp") net = "xhttp"
        if (net.isEmpty()) net = "tcp"

        val stream = JSONObject().put("network", net)
        val sec = profile.security.trim().lowercase()
        val effectiveSni = profile.sni?.takeIf { it.isNotBlank() }?.trim()
            ?: profile.host?.takeIf { it.isNotBlank() }?.trim()
            ?: originalServer

        when (sec) {
            "reality" -> {
                stream.put("security", "reality")
                val reality = JSONObject()
                    .put("serverName", effectiveSni)
                    .put("fingerprint", profile.fingerprint?.takeIf { it.isNotBlank() }?.trim() ?: "chrome")
                    .put("publicKey", profile.realityPublicKey ?: "")
                    .put("shortId", profile.realityShortId ?: "")
                if (!profile.realitySpiderX.isNullOrBlank()) {
                    reality.put("spiderX", profile.realitySpiderX.trim())
                }
                stream.put("realitySettings", reality)
            }

            "tls", "xtls" -> {
                stream.put("security", "tls")
                val tls = JSONObject()
                    .put("serverName", effectiveSni)
                    .put("allowInsecure", profile.allowInsecure)
                if (!profile.fingerprint.isNullOrBlank()) tls.put("fingerprint", profile.fingerprint.trim())
                if (!profile.alpn.isNullOrBlank()) {
                    val alpnArr = JSONArray()
                    profile.alpn.split(',').map { it.trim() }.filter { it.isNotEmpty() }.forEach { alpnArr.put(it) }
                    if (alpnArr.length() > 0) tls.put("alpn", alpnArr)
                }
                stream.put("tlsSettings", tls)
            }

            else -> stream.put("security", "none")
        }

        when (net) {
            "ws" -> {
                val ws = JSONObject().put("path", profile.path?.takeIf { it.isNotBlank() } ?: "/")
                if (!profile.host.isNullOrBlank()) {
                    ws.put("headers", JSONObject().put("Host", profile.host.trim()))
                }
                stream.put("wsSettings", ws)
            }

            "httpupgrade" -> {
                val hu = JSONObject().put("path", profile.path?.takeIf { it.isNotBlank() } ?: "/")
                if (!profile.host.isNullOrBlank()) hu.put("host", profile.host.trim())
                stream.put("httpupgradeSettings", hu)
            }

            "xhttp" -> {
                val xh = JSONObject().put("path", profile.path?.takeIf { it.isNotBlank() } ?: "/")
                if (!profile.host.isNullOrBlank()) xh.put("host", profile.host.trim())
                stream.put("xhttpSettings", xh)
            }

            "grpc" -> {
                stream.put("grpcSettings", JSONObject().put("serviceName", profile.serviceName ?: ""))
            }

            "tcp" -> {
                if (profile.headerType.equals("http", ignoreCase = true)) {
                    val reqHeaders = JSONObject()
                    if (!profile.host.isNullOrBlank()) {
                        reqHeaders.put("Host", JSONArray().put(profile.host.trim()))
                    }
                    stream.put(
                        "tcpSettings",
                        JSONObject().put(
                            "header",
                            JSONObject()
                                .put("type", "http")
                                .put(
                                    "request",
                                    JSONObject()
                                        .put("path", JSONArray().put(profile.path?.takeIf { it.isNotBlank() } ?: "/"))
                                        .put("headers", reqHeaders)
                                )
                        )
                    )
                }
            }
        }

        return stream
    }

    private fun normalizeDns(dns: String?, fallback: String): String {
        val raw = dns?.trim().orEmpty()
        if (raw.isEmpty()) return fallback
        if (raw.startsWith("https://", true) || raw.startsWith("tls://", true)) return raw
        val isIp = runCatching { InetAddress.getByName(raw).hostAddress == raw }.getOrDefault(false)
        return if (isIp) raw else fallback
    }

    private fun normalizeDirectDns(directDns: String?, detectedDns: String?): String {
        val raw = directDns?.trim().orEmpty()
        if (raw.isEmpty() || raw.equals("auto", true)) {
            if (!detectedDns.isNullOrBlank()) return detectedDns
            return "localhost"
        }
        return normalizeDns(raw, "localhost")
    }
}
