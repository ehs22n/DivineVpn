package com.divinevpn.app.model

import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

enum class ProxyProtocol {
    VLESS, VMESS, TROJAN, SHADOWSOCKS, HYSTERIA2, TUIC, WIREGUARD, OPENCONNECT, SSH, ANYTLS, SHADOWTLS, TAILSCALE, SOCKS, HTTP, RAW_JSON;

    fun isEndpointProtocol(): Boolean =
        this == WIREGUARD || this == OPENCONNECT || this == TAILSCALE
}

enum class RoutingMode {
    BYPASS_IRAN, GLOBAL, DIRECT
}

enum class VpnStatus {
    DISCONNECTED, CONNECTING, CONNECTED, RECONNECTING
}

data class BypassDomainRule(
    val id: String = UUID.randomUUID().toString().replace("-", ""),
    val pattern: String,
    val includeSubdomains: Boolean = true,
    val enabled: Boolean = true,
    val note: String? = null
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("pattern", pattern)
        put("includeSubdomains", includeSubdomains)
        put("enabled", enabled)
        putOpt("note", note)
    }

    companion object {
        fun fromJson(j: JSONObject): BypassDomainRule = BypassDomainRule(
            id = j.optString("id", UUID.randomUUID().toString().replace("-", "")),
            pattern = j.optString("pattern", ""),
            includeSubdomains = j.optBoolean("includeSubdomains", true),
            enabled = j.optBoolean("enabled", true),
            note = j.optString("note").takeIf { it.isNotEmpty() }
        )
    }
}

data class ServerProfile(
    val id: String = UUID.randomUUID().toString().replace("-", ""),
    val name: String = "Unnamed Server",
    val protocol: ProxyProtocol = ProxyProtocol.VLESS,
    val server: String = "",
    val port: Int = 443,
    val uuid: String? = null,
    val password: String? = null,
    val username: String? = null,
    val method: String? = null,
    val flow: String? = null,
    val alterId: Int = 0,
    val network: String = "tcp",
    val path: String? = null,
    val host: String? = null,
    val serviceName: String? = null,
    val headerType: String? = null,
    val security: String = "none",
    val sni: String? = null,
    val alpn: String? = null,
    val fingerprint: String? = null,
    val allowInsecure: Boolean = false,
    val realityPublicKey: String? = null,
    val realityShortId: String? = null,
    val realitySpiderX: String? = null,
    val obfs: String? = null,
    val obfsPassword: String? = null,
    val upMbps: Int? = null,
    val downMbps: Int? = null,
    val congestionControl: String? = null,
    val udpRelayMode: String? = null,
    val wgPrivateKey: String? = null,
    val wgPublicKey: String? = null,
    val wgPreSharedKey: String? = null,
    val wgAddress: String? = null,
    val wgReserved: String? = null,
    val wgMtu: Int = 1420,
    val sshPrivateKey: String? = null,
    val shadowTlsVersion: Int = 3,
    val tailscaleAuthKey: String? = null,
    val rawOutboundJson: String? = null,
    val rawShareLink: String = "",
    val subscriptionId: String? = null,
    val latencyMs: Int? = null
) {
    val protocolBadge: String
        get() = when {
            protocol == ProxyProtocol.VLESS && security.equals("reality", true) -> "VLESS-REALITY"
            protocol == ProxyProtocol.VLESS -> "VLESS"
            protocol == ProxyProtocol.VMESS -> "VMESS"
            protocol == ProxyProtocol.TROJAN -> "TROJAN"
            protocol == ProxyProtocol.SHADOWSOCKS -> "SS"
            protocol == ProxyProtocol.HYSTERIA2 -> "HY2"
            protocol == ProxyProtocol.TUIC -> "TUIC"
            protocol == ProxyProtocol.WIREGUARD -> "WG"
            protocol == ProxyProtocol.OPENCONNECT -> "OPENCONNECT"
            protocol == ProxyProtocol.SSH -> "SSH"
            protocol == ProxyProtocol.ANYTLS -> "ANYTLS"
            protocol == ProxyProtocol.SHADOWTLS -> "SHADOWTLS"
            protocol == ProxyProtocol.TAILSCALE -> "TAILSCALE"
            protocol == ProxyProtocol.SOCKS -> "SOCKS5"
            protocol == ProxyProtocol.HTTP -> "HTTP"
            else -> "JSON"
        }

    val endpointDisplay: String
        get() = if (server.isBlank()) "Custom Config" else "$server:$port"

    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("name", name)
        put("protocol", protocol.name)
        put("server", server)
        put("port", port)
        putOpt("uuid", uuid)
        putOpt("password", password)
        putOpt("username", username)
        putOpt("method", method)
        putOpt("flow", flow)
        put("alterId", alterId)
        put("network", network)
        putOpt("path", path)
        putOpt("host", host)
        putOpt("serviceName", serviceName)
        putOpt("headerType", headerType)
        put("security", security)
        putOpt("sni", sni)
        putOpt("alpn", alpn)
        putOpt("fingerprint", fingerprint)
        put("allowInsecure", allowInsecure)
        putOpt("realityPublicKey", realityPublicKey)
        putOpt("realityShortId", realityShortId)
        putOpt("realitySpiderX", realitySpiderX)
        putOpt("obfs", obfs)
        putOpt("obfsPassword", obfsPassword)
        putOpt("upMbps", upMbps)
        putOpt("downMbps", downMbps)
        putOpt("congestionControl", congestionControl)
        putOpt("udpRelayMode", udpRelayMode)
        putOpt("wgPrivateKey", wgPrivateKey)
        putOpt("wgPublicKey", wgPublicKey)
        putOpt("wgPreSharedKey", wgPreSharedKey)
        putOpt("wgAddress", wgAddress)
        putOpt("wgReserved", wgReserved)
        put("wgMtu", wgMtu)
        putOpt("sshPrivateKey", sshPrivateKey)
        put("shadowTlsVersion", shadowTlsVersion)
        putOpt("tailscaleAuthKey", tailscaleAuthKey)
        putOpt("rawOutboundJson", rawOutboundJson)
        put("rawShareLink", rawShareLink)
        putOpt("subscriptionId", subscriptionId)
        if (latencyMs != null) put("latencyMs", latencyMs)
    }

    companion object {
        fun fromJson(j: JSONObject): ServerProfile = ServerProfile(
            id = j.optString("id", UUID.randomUUID().toString().replace("-", "")),
            name = j.optString("name", "Server"),
            protocol = runCatching { ProxyProtocol.valueOf(j.optString("protocol", "VLESS")) }.getOrDefault(ProxyProtocol.VLESS),
            server = j.optString("server", ""),
            port = j.optInt("port", 443),
            uuid = j.optString("uuid").takeIf { it.isNotEmpty() },
            password = j.optString("password").takeIf { it.isNotEmpty() },
            username = j.optString("username").takeIf { it.isNotEmpty() },
            method = j.optString("method").takeIf { it.isNotEmpty() },
            flow = j.optString("flow").takeIf { it.isNotEmpty() },
            alterId = j.optInt("alterId", 0),
            network = j.optString("network", "tcp"),
            path = j.optString("path").takeIf { it.isNotEmpty() },
            host = j.optString("host").takeIf { it.isNotEmpty() },
            serviceName = j.optString("serviceName").takeIf { it.isNotEmpty() },
            headerType = j.optString("headerType").takeIf { it.isNotEmpty() },
            security = j.optString("security", "none"),
            sni = j.optString("sni").takeIf { it.isNotEmpty() },
            alpn = j.optString("alpn").takeIf { it.isNotEmpty() },
            fingerprint = j.optString("fingerprint").takeIf { it.isNotEmpty() },
            allowInsecure = j.optBoolean("allowInsecure", false),
            realityPublicKey = j.optString("realityPublicKey").takeIf { it.isNotEmpty() },
            realityShortId = j.optString("realityShortId").takeIf { it.isNotEmpty() },
            realitySpiderX = j.optString("realitySpiderX").takeIf { it.isNotEmpty() },
            obfs = j.optString("obfs").takeIf { it.isNotEmpty() },
            obfsPassword = j.optString("obfsPassword").takeIf { it.isNotEmpty() },
            upMbps = if (j.has("upMbps") && !j.isNull("upMbps")) j.getInt("upMbps") else null,
            downMbps = if (j.has("downMbps") && !j.isNull("downMbps")) j.getInt("downMbps") else null,
            congestionControl = j.optString("congestionControl").takeIf { it.isNotEmpty() },
            udpRelayMode = j.optString("udpRelayMode").takeIf { it.isNotEmpty() },
            wgPrivateKey = j.optString("wgPrivateKey").takeIf { it.isNotEmpty() },
            wgPublicKey = j.optString("wgPublicKey").takeIf { it.isNotEmpty() },
            wgPreSharedKey = j.optString("wgPreSharedKey").takeIf { it.isNotEmpty() },
            wgAddress = j.optString("wgAddress").takeIf { it.isNotEmpty() },
            wgReserved = j.optString("wgReserved").takeIf { it.isNotEmpty() },
            wgMtu = j.optInt("wgMtu", 1420),
            sshPrivateKey = j.optString("sshPrivateKey").takeIf { it.isNotEmpty() },
            shadowTlsVersion = j.optInt("shadowTlsVersion", 3),
            tailscaleAuthKey = j.optString("tailscaleAuthKey").takeIf { it.isNotEmpty() },
            rawOutboundJson = j.optString("rawOutboundJson").takeIf { it.isNotEmpty() },
            rawShareLink = j.optString("rawShareLink", ""),
            subscriptionId = j.optString("subscriptionId").takeIf { it.isNotEmpty() },
            latencyMs = if (j.has("latencyMs") && !j.isNull("latencyMs")) j.getInt("latencyMs") else null
        )
    }
}

data class SubscriptionGroup(
    val id: String = UUID.randomUUID().toString().replace("-", ""),
    val name: String = "Subscription",
    val url: String = "",
    val lastUpdatedMs: Long = System.currentTimeMillis(),
    val uploadBytes: Long? = null,
    val downloadBytes: Long? = null,
    val totalBytes: Long? = null
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("name", name)
        put("url", url)
        put("lastUpdatedMs", lastUpdatedMs)
        if (uploadBytes != null) put("uploadBytes", uploadBytes)
        if (downloadBytes != null) put("downloadBytes", downloadBytes)
        if (totalBytes != null) put("totalBytes", totalBytes)
    }

    companion object {
        fun fromJson(j: JSONObject): SubscriptionGroup = SubscriptionGroup(
            id = j.optString("id", UUID.randomUUID().toString().replace("-", "")),
            name = j.optString("name", "Subscription"),
            url = j.optString("url", ""),
            lastUpdatedMs = j.optLong("lastUpdatedMs", System.currentTimeMillis()),
            uploadBytes = if (j.has("uploadBytes") && !j.isNull("uploadBytes")) j.getLong("uploadBytes") else null,
            downloadBytes = if (j.has("downloadBytes") && !j.isNull("downloadBytes")) j.getLong("downloadBytes") else null,
            totalBytes = if (j.has("totalBytes") && !j.isNull("totalBytes")) j.getLong("totalBytes") else null
        )
    }
}

enum class CoreEngine(val displayName: String) {
    SING_BOX("sing-box"),
    XRAY("Xray-core")
}

data class AppSettings(
    val engine: CoreEngine = CoreEngine.SING_BOX,
    val routingMode: RoutingMode = RoutingMode.BYPASS_IRAN,
    val mixedPort: Int = 10808,
    val clashApiPort: Int = 19090,
    val remoteDns: String = "1.1.1.1",
    val directDns: String = "auto",
    val selectedProfileId: String? = null,
    val autoReconnect: Boolean = true,
    val autoFailover: Boolean = true,
    val killSwitch: Boolean = false,
    val enableTlsFragment: Boolean = false,
    val shareVpnOnHotspot: Boolean = false,
    val bypassDomains: List<BypassDomainRule> = emptyList(),
    val bypassedPackages: Set<String> = emptySet()
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("engine", engine.name)
        put("routingMode", routingMode.name)
        put("mixedPort", mixedPort)
        put("clashApiPort", clashApiPort)
        put("remoteDns", remoteDns)
        put("directDns", directDns)
        putOpt("selectedProfileId", selectedProfileId)
        put("autoReconnect", autoReconnect)
        put("autoFailover", autoFailover)
        put("killSwitch", killSwitch)
        put("enableTlsFragment", enableTlsFragment)
        put("shareVpnOnHotspot", shareVpnOnHotspot)
        put("bypassDomains", JSONArray().apply { bypassDomains.forEach { put(it.toJson()) } })
        put("bypassedPackages", JSONArray(bypassedPackages.toList()))
    }

    companion object {
        fun fromJson(j: JSONObject): AppSettings {
            val pkgs = mutableSetOf<String>()
            val pkgArr = j.optJSONArray("bypassedPackages")
            if (pkgArr != null) {
                for (i in 0 until pkgArr.length()) pkgs.add(pkgArr.getString(i))
            }

            val domains = mutableListOf<BypassDomainRule>()
            val domArr = j.optJSONArray("bypassDomains")
            if (domArr != null) {
                for (i in 0 until domArr.length()) {
                    val rule = BypassDomainRule.fromJson(domArr.getJSONObject(i))
                    if (rule.pattern.isNotBlank()) domains.add(rule)
                }
            }

            return AppSettings(
                engine = runCatching { CoreEngine.valueOf(j.optString("engine", "SING_BOX")) }.getOrDefault(CoreEngine.SING_BOX),
                routingMode = runCatching { RoutingMode.valueOf(j.optString("routingMode", "BYPASS_IRAN")) }.getOrDefault(RoutingMode.BYPASS_IRAN),
                mixedPort = j.optInt("mixedPort", 10808),
                clashApiPort = j.optInt("clashApiPort", 19090),
                remoteDns = j.optString("remoteDns", "1.1.1.1"),
                directDns = j.optString("directDns", "auto"),
                selectedProfileId = j.optString("selectedProfileId").takeIf { it.isNotEmpty() },
                autoReconnect = j.optBoolean("autoReconnect", true),
                autoFailover = j.optBoolean("autoFailover", true),
                killSwitch = j.optBoolean("killSwitch", false),
                enableTlsFragment = j.optBoolean("enableTlsFragment", false),
                shareVpnOnHotspot = j.optBoolean("shareVpnOnHotspot", false),
                bypassDomains = domains,
                bypassedPackages = pkgs
            )
        }
    }
}
