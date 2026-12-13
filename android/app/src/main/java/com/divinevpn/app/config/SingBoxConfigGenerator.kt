package com.divinevpn.app.config

import com.divinevpn.app.model.AppSettings
import com.divinevpn.app.model.ProxyProtocol
import com.divinevpn.app.model.RoutingMode
import com.divinevpn.app.model.ServerProfile
import org.json.JSONArray
import org.json.JSONObject

import java.net.URI

object SingBoxConfigGenerator {

    private val iranBypassSuffixes = listOf(
        ".ir", "aparat.com", "digikala.com", "divar.ir", "snapp.ir", "shaparak.ir",
        "cafebazaar.ir", "myket.ir", "torob.com", "sheypoor.com", "varzesh3.com",
        "filimo.com", "namava.ir", "telewebion.com", "rubika.ir", "eitaa.com",
        "bale.ai", "bankmellat.ir", "tejaratbank.ir", "parsian-bank.ir"
    )

    fun generate(
        profile: ServerProfile,
        settings: AppSettings,
        failoverBackups: List<ServerProfile> = emptyList(),
        preResolvedHosts: Map<String, List<String>> = emptyMap(),
        detectedDirectDns: String? = null
    ): String {
        val root = JSONObject()
        root.put("log", JSONObject().apply {
            put("level", "info")
            put("timestamp", true)
        })

        val finalOutbound = if (settings.routingMode == RoutingMode.DIRECT) "direct" else "proxy"

        val userSuffixes = settings.bypassDomains
            .filter { it.enabled && it.includeSubdomains && it.pattern.isNotBlank() }
            .map { it.pattern.trim().lowercase() }
            .distinct()

        val userExactDomains = settings.bypassDomains
            .filter { it.enabled && !it.includeSubdomains && it.pattern.isNotBlank() }
            .map { it.pattern.trim().lowercase() }
            .distinct()

        val combinedSuffixes = buildList {
            if (settings.routingMode == RoutingMode.BYPASS_IRAN) addAll(iranBypassSuffixes)
            addAll(userSuffixes)
        }.distinct()

        val directDnsVal = settings.directDns.trim()
        val directDnsObj = if (directDnsVal.isBlank() || directDnsVal.equals("auto", true) || directDnsVal.equals("local", true)) {
            if (!detectedDirectDns.isNullOrBlank()) {
                JSONObject().apply {
                    put("tag", "dns-direct")
                    put("type", "udp")
                    put("server", detectedDirectDns)
                }
            } else {
                JSONObject().apply {
                    put("tag", "dns-direct")
                    put("type", "local")
                }
            }
        } else {
            JSONObject().apply {
                put("tag", "dns-direct")
                put("type", "udp")
                put("server", directDnsVal)
            }
        }

        val remoteDnsRaw = settings.remoteDns.trim().ifBlank { "1.1.1.1" }
        val remoteDnsObj = when {
            remoteDnsRaw.startsWith("https://", ignoreCase = true) -> {
                val uri = runCatching { URI(remoteDnsRaw) }.getOrNull()
                JSONObject().apply {
                    put("tag", "dns-remote")
                    put("type", "https")
                    put("server", uri?.host?.ifBlank { "1.1.1.1" } ?: "1.1.1.1")
                    val path = listOfNotNull(uri?.rawPath?.takeIf { it.isNotBlank() }, uri?.rawQuery?.let { "?$it" }).joinToString("")
                    if (path.isNotBlank()) put("path", path)
                    put("detour", finalOutbound)
                }
            }
            isIpLiteral(remoteDnsRaw) -> JSONObject().apply {
                put("tag", "dns-remote")
                put("type", "tcp")
                put("server", remoteDnsRaw)
                put("detour", finalOutbound)
            }
            else -> JSONObject().apply {
                put("tag", "dns-remote")
                put("type", "https")
                put("server", remoteDnsRaw)
                put("detour", finalOutbound)
            }
        }

        // DNS
        val dnsServers = JSONArray().apply {
            if (preResolvedHosts.isNotEmpty()) {
                val preObj = JSONObject()
                preResolvedHosts.forEach { (host, ips) ->
                    if (ips.isNotEmpty()) preObj.put(host, JSONArray(ips))
                }
                if (preObj.length() > 0) {
                    put(JSONObject().apply {
                        put("tag", "dns-hosts")
                        put("type", "hosts")
                        put("predefined", preObj)
                    })
                }
            }
            put(remoteDnsObj)
            put(directDnsObj)
        }

        val dnsRules = JSONArray()
        if (combinedSuffixes.isNotEmpty()) {
            dnsRules.put(JSONObject().apply {
                put("domain_suffix", JSONArray(combinedSuffixes))
                put("server", "dns-direct")
            })
        }
        if (userExactDomains.isNotEmpty()) {
            dnsRules.put(JSONObject().apply {
                put("domain", JSONArray(userExactDomains))
                put("server", "dns-direct")
            })
        }

        root.put("dns", JSONObject().apply {
            put("servers", dnsServers)
            put("rules", dnsRules)
            put("final", if (settings.routingMode == RoutingMode.DIRECT) "dns-direct" else "dns-remote")
            put("strategy", "prefer_ipv4")
            put("cache_capacity", 4096)
        })

        // Inbounds (mixed SOCKS5/HTTP for hev-socks5-tunnel + optional Hotspot / LAN sharing)
        root.put("inbounds", JSONArray().apply {
            put(JSONObject().apply {
                put("type", "mixed")
                put("tag", "mixed-in")
                put("listen", if (settings.shareVpnOnHotspot) "0.0.0.0" else "127.0.0.1")
                put("listen_port", settings.mixedPort.takeIf { it > 0 } ?: 10808)
            })
        })

        val outbounds = JSONArray()
        val backups = failoverBackups
            .filter { it.id != profile.id && !it.protocol.isEndpointProtocol() }
            .take(15)

        if (profile.protocol.isEndpointProtocol()) {
            val ep = when (profile.protocol) {
                ProxyProtocol.WIREGUARD -> buildWireGuardEndpoint(profile)
                ProxyProtocol.OPENCONNECT -> buildOpenConnectEndpoint(profile)
                ProxyProtocol.TAILSCALE -> buildTailscaleEndpoint(profile)
                else -> buildWireGuardEndpoint(profile)
            }
            root.put("endpoints", JSONArray().apply { put(ep) })
        } else if (settings.autoFailover && backups.isNotEmpty()) {
            val tags = mutableListOf("node-primary")
            outbounds.put(buildProxyOutbound(profile, "node-primary", preResolvedHosts, settings))
            backups.forEachIndexed { idx, b ->
                val tag = "node-backup-${idx + 1}"
                tags.add(tag)
                outbounds.put(buildProxyOutbound(b, tag, preResolvedHosts, settings))
            }
            outbounds.put(JSONObject().apply {
                put("type", "selector")
                put("tag", "proxy")
                put("outbounds", JSONArray(tags))
                put("default", "node-primary")
            })
        } else {
            outbounds.put(buildProxyOutbound(profile, "proxy", preResolvedHosts, settings))
        }

        outbounds.put(JSONObject().apply {
            put("type", "direct")
            put("tag", "direct")
        })
        root.put("outbounds", outbounds)

        val routeRules = JSONArray().apply {
            put(JSONObject().apply { put("action", "sniff") })
            put(JSONObject().apply { put("protocol", "dns"); put("action", "hijack-dns") })
            put(JSONObject().apply { put("ip_is_private", true); put("outbound", "direct") })
            if (combinedSuffixes.isNotEmpty()) {
                put(JSONObject().apply {
                    put("domain_suffix", JSONArray(combinedSuffixes))
                    put("outbound", "direct")
                })
            }
            if (userExactDomains.isNotEmpty()) {
                put(JSONObject().apply {
                    put("domain", JSONArray(userExactDomains))
                    put("outbound", "direct")
                })
            }
        }

        root.put("route", JSONObject().apply {
            put("rules", routeRules)
            put("final", finalOutbound)
            put("default_domain_resolver", "dns-direct")
        })

        root.put("experimental", JSONObject().apply {
            put("clash_api", JSONObject().apply {
                put("external_controller", "127.0.0.1:${settings.clashApiPort.takeIf { it > 0 } ?: 19090}")
            })
        })

        return root.toString(2)
    }

    private fun buildOpenConnectEndpoint(p: ServerProfile): JSONObject {
        val port = if (p.port > 0) p.port else 443
        return JSONObject().apply {
            put("type", "openconnect")
            put("tag", "proxy")
            put("server", if (p.server.contains(":")) p.server else "${p.server}:$port")
            put("username", p.username ?: "")
            put("password", p.password ?: "")
            val sni = p.sni?.takeIf { it.isNotBlank() } ?: p.server
            if (sni.isNotBlank() || p.allowInsecure) {
                put("tls", JSONObject().apply {
                    if (sni.isNotBlank()) put("server_name", sni)
                    if (p.allowInsecure) put("insecure", true)
                })
            }
        }
    }

    private fun buildTailscaleEndpoint(p: ServerProfile): JSONObject {
        val cleanHost = p.name.lowercase().replace(Regex("[^a-z0-9-]"), "-").trim('-').ifBlank { "divinevpn" }
        return JSONObject().apply {
            put("type", "tailscale")
            put("tag", "proxy")
            put("auth_key", p.tailscaleAuthKey ?: p.password ?: "")
            put("hostname", cleanHost)
            if (p.server.isNotBlank() && !p.server.equals("tailscale", true)) {
                put("control_url", if (p.server.startsWith("http", true)) p.server else "https://${p.server}")
            }
        }
    }

    private fun buildWireGuardEndpoint(p: ServerProfile): JSONObject {
        val addresses = JSONArray()
        (p.wgAddress ?: "10.0.0.2/32").split(",").map { it.trim() }.filter { it.isNotEmpty() }.forEach {
            addresses.put(if (it.contains("/")) it else "$it/32")
        }
        if (addresses.length() == 0) addresses.put("10.0.0.2/32")

        val peer = JSONObject().apply {
            put("address", p.server)
            put("port", p.port)
            put("public_key", p.wgPublicKey ?: "")
            put("allowed_ips", JSONArray(listOf("0.0.0.0/0", "::/0")))
            if (!p.wgPreSharedKey.isNullOrBlank()) put("pre_shared_key", p.wgPreSharedKey)
            if (!p.wgReserved.isNullOrBlank()) {
                val r = p.wgReserved.split(",").mapNotNull { it.trim().toIntOrNull() }
                if (r.size == 3) put("reserved", JSONArray(r))
            }
        }

        return JSONObject().apply {
            put("type", "wireguard")
            put("tag", "proxy")
            put("address", addresses)
            put("private_key", p.wgPrivateKey ?: "")
            put("mtu", p.wgMtu.takeIf { it > 0 } ?: 1420)
            put("peers", JSONArray().apply { put(peer) })
        }
    }

    private fun buildProxyOutbound(
        p: ServerProfile,
        tag: String,
        preResolvedHosts: Map<String, List<String>>,
        settings: AppSettings
    ): JSONObject {
        if (p.protocol == ProxyProtocol.RAW_JSON && !p.rawOutboundJson.isNullOrBlank()) {
            return JSONObject(p.rawOutboundJson).apply { put("tag", tag) }
        }

        val hasPreResolved = preResolvedHosts[p.server.trim()]?.isNotEmpty() == true

        return JSONObject().apply {
            put("tag", tag)
            when (p.protocol) {
                ProxyProtocol.VLESS -> {
                    val secLower = p.security.lowercase()
                    val netLower = p.network.lowercase()
                    put("type", "vless")
                    put("server", p.server)
                    put("server_port", p.port)
                    put("uuid", p.uuid ?: "")
                    if (!p.flow.isNullOrBlank() &&
                        (netLower == "tcp" || netLower.isBlank()) &&
                        (secLower == "tls" || secLower == "reality")
                    ) {
                        put("flow", p.flow)
                    }
                    attachDialStability(this, hasPreResolved)
                    attachTransport(this, p)
                    attachTls(this, p, settings.enableTlsFragment, false)
                }
                ProxyProtocol.VMESS -> {
                    put("type", "vmess")
                    put("server", p.server)
                    put("server_port", p.port)
                    put("uuid", p.uuid ?: "")
                    put("security", p.method?.ifBlank { "auto" } ?: "auto")
                    if (p.alterId > 0) put("alter_id", p.alterId)
                    attachDialStability(this, hasPreResolved)
                    attachTransport(this, p)
                    attachTls(this, p, settings.enableTlsFragment, false)
                }
                ProxyProtocol.TROJAN -> {
                    put("type", "trojan")
                    put("server", p.server)
                    put("server_port", p.port)
                    put("password", p.password ?: "")
                    attachDialStability(this, hasPreResolved)
                    attachTransport(this, p)
                    attachTls(this, p, settings.enableTlsFragment, false)
                }
                ProxyProtocol.SHADOWSOCKS -> {
                    put("type", "shadowsocks")
                    put("server", p.server)
                    put("server_port", p.port)
                    put("method", p.method?.ifBlank { "aes-256-gcm" } ?: "aes-256-gcm")
                    put("password", p.password ?: "")
                    attachDialStability(this, hasPreResolved)
                }
                ProxyProtocol.HYSTERIA2 -> {
                    put("type", "hysteria2")
                    put("server", p.server)
                    put("server_port", p.port)
                    put("password", p.password ?: "")
                    if ((p.upMbps ?: 0) > 0) put("up_mbps", p.upMbps)
                    if ((p.downMbps ?: 0) > 0) put("down_mbps", p.downMbps)
                    if (!p.obfs.isNullOrBlank()) {
                        put("obfs", JSONObject().apply {
                            put("type", p.obfs)
                            if (!p.obfsPassword.isNullOrBlank()) put("password", p.obfsPassword)
                        })
                    }
                    attachDialStability(this, hasPreResolved)
                    attachTls(this, p, settings.enableTlsFragment, true)
                }
                ProxyProtocol.TUIC -> {
                    put("type", "tuic")
                    put("server", p.server)
                    put("server_port", p.port)
                    put("uuid", p.uuid ?: "")
                    put("password", p.password ?: "")
                    put("congestion_control", p.congestionControl ?: "bbr")
                    put("udp_relay_mode", p.udpRelayMode ?: "native")
                    put("heartbeat", "10s")
                    put("zero_rtt_handshake", false)
                    attachDialStability(this, hasPreResolved)
                    attachTls(this, p, settings.enableTlsFragment, true)
                }
                ProxyProtocol.SOCKS -> {
                    put("type", "socks")
                    put("server", p.server)
                    put("server_port", p.port)
                    if (!p.username.isNullOrBlank()) put("username", p.username)
                    if (!p.password.isNullOrBlank()) put("password", p.password)
                    attachDialStability(this, hasPreResolved)
                }
                ProxyProtocol.HTTP -> {
                    put("type", "http")
                    put("server", p.server)
                    put("server_port", p.port)
                    if (!p.username.isNullOrBlank()) put("username", p.username)
                    if (!p.password.isNullOrBlank()) put("password", p.password)
                    attachDialStability(this, hasPreResolved)
                    attachTls(this, p, settings.enableTlsFragment, false)
                }
                ProxyProtocol.SSH -> {
                    put("type", "ssh")
                    put("server", p.server)
                    put("server_port", if (p.port > 0) p.port else 22)
                    put("user", p.username?.ifBlank { "root" } ?: "root")
                    if (!p.password.isNullOrBlank()) put("password", p.password)
                    if (!p.sshPrivateKey.isNullOrBlank()) put("private_key", p.sshPrivateKey)
                    attachDialStability(this, hasPreResolved)
                }
                ProxyProtocol.ANYTLS -> {
                    put("type", "anytls")
                    put("server", p.server)
                    put("server_port", if (p.port > 0) p.port else 443)
                    put("password", p.password ?: "")
                    put("connect_timeout", "8s")
                    if (hasPreResolved) put("domain_resolver", "dns-hosts")
                    attachTls(this, p, settings.enableTlsFragment, true)
                }
                ProxyProtocol.SHADOWTLS -> {
                    put("type", "shadowtls")
                    put("server", p.server)
                    put("server_port", if (p.port > 0) p.port else 443)
                    put("version", if (p.shadowTlsVersion in 1..3) p.shadowTlsVersion else 3)
                    put("password", p.password ?: "")
                    attachDialStability(this, hasPreResolved)
                    attachTls(this, p, settings.enableTlsFragment, true)
                }
                else -> put("type", "direct")
            }
        }
    }

    private fun attachDialStability(ob: JSONObject, hasPreResolved: Boolean) {
        ob.put("connect_timeout", "8s")
        ob.put("tcp_fast_open", false)
        ob.put("udp_fragment", true)
        if (hasPreResolved) {
            ob.put("domain_resolver", "dns-hosts")
        }
    }

    private fun isIpLiteral(value: String): Boolean {
        val v4 = Regex("^\\d{1,3}(\\.\\d{1,3}){3}$")
        return v4.matches(value) || value.contains(':')
    }

    private fun attachTransport(ob: JSONObject, p: ServerProfile) {
        val net = p.network.lowercase()
        if (net == "tcp" || net.isBlank()) return
        val tr = JSONObject()
        when (net) {
            "ws" -> {
                tr.put("type", "ws")
                if (!p.path.isNullOrBlank()) tr.put("path", p.path)
                if (!p.host.isNullOrBlank()) tr.put("headers", JSONObject().apply { put("Host", p.host) })
            }
            "httpupgrade" -> {
                tr.put("type", "httpupgrade")
                if (!p.path.isNullOrBlank()) tr.put("path", p.path)
                if (!p.host.isNullOrBlank()) tr.put("host", p.host)
            }
            "grpc" -> {
                tr.put("type", "grpc")
                tr.put("service_name", p.serviceName ?: p.path ?: "grpc")
                tr.put("idle_timeout", "15s")
                tr.put("ping_timeout", "15s")
                tr.put("permit_without_stream", true)
            }
            "http" -> {
                tr.put("type", "http")
                if (!p.path.isNullOrBlank()) tr.put("path", p.path)
                if (!p.host.isNullOrBlank()) tr.put("host", JSONArray(listOf(p.host)))
            }
            else -> return
        }
        ob.put("transport", tr)
    }

    private fun attachTls(ob: JSONObject, p: ServerProfile, enableTlsFragment: Boolean, forceTls: Boolean) {
        val sec = p.security.lowercase()
        if (!forceTls && sec == "none") return
        val tls = JSONObject().apply { put("enabled", true) }
        val sni = p.sni?.takeIf { it.isNotBlank() } ?: p.host?.takeIf { it.isNotBlank() } ?: p.server
        if (sni.isNotBlank()) tls.put("server_name", sni)
        if (p.allowInsecure && sec != "reality") tls.put("insecure", true)
        if (!p.alpn.isNullOrBlank()) {
            tls.put("alpn", JSONArray(p.alpn.split(",").map { it.trim() }.filter { it.isNotEmpty() }))
        }
        val fp = p.fingerprint?.takeIf { it.isNotBlank() } ?: if (sec == "reality") "chrome" else null
        if (!fp.isNullOrBlank()) {
            tls.put("utls", JSONObject().apply {
                put("enabled", true)
                put("fingerprint", fp)
            })
        }
        if (sec == "reality") {
            tls.put("reality", JSONObject().apply {
                put("enabled", true)
                put("public_key", p.realityPublicKey ?: "")
                if (!p.realityShortId.isNullOrBlank()) put("short_id", p.realityShortId)
            })
        } else if (enableTlsFragment && p.protocol != ProxyProtocol.HYSTERIA2 && p.protocol != ProxyProtocol.TUIC) {
            tls.put("fragment", true)
            tls.put("fragment_fallback_delay", "300ms")
        }
        ob.put("tls", tls)
    }
}
