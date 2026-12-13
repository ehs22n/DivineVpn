package com.divinevpn.app.parser

import com.divinevpn.app.model.ProxyProtocol
import com.divinevpn.app.model.ServerProfile
import org.json.JSONObject
import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import java.util.Base64

object ShareLinkSerializer {

    fun toShareLink(p: ServerProfile): String {
        val raw = p.rawShareLink.trim()
        if (raw.isNotBlank() &&
            !raw.startsWith("divine://", ignoreCase = true) &&
            (p.protocol == ProxyProtocol.RAW_JSON ||
                (!raw.startsWith("{") && raw.contains("://")) ||
                (p.protocol == ProxyProtocol.WIREGUARD && raw.contains("[Interface]", ignoreCase = true)))
        ) {
            return raw
        }

        return when (p.protocol) {
            ProxyProtocol.VLESS -> buildVless(p)
            ProxyProtocol.VMESS -> buildVmess(p)
            ProxyProtocol.TROJAN -> buildTrojan(p)
            ProxyProtocol.SHADOWSOCKS -> buildShadowsocks(p)
            ProxyProtocol.HYSTERIA2 -> buildHysteria2(p)
            ProxyProtocol.TUIC -> buildTuic(p)
            ProxyProtocol.WIREGUARD -> buildWireGuard(p)
            ProxyProtocol.OPENCONNECT -> buildOpenConnect(p)
            ProxyProtocol.SSH -> buildSsh(p)
            ProxyProtocol.ANYTLS -> buildAnyTls(p)
            ProxyProtocol.SHADOWTLS -> buildShadowTls(p)
            ProxyProtocol.TAILSCALE -> buildTailscale(p)
            ProxyProtocol.SOCKS -> buildSimpleProxy("socks5", p)
            ProxyProtocol.HTTP -> buildSimpleProxy("http", p)
            ProxyProtocol.RAW_JSON -> p.rawOutboundJson?.takeIf { it.isNotBlank() } ?: p.endpointDisplay
        }
    }

    private fun buildOpenConnect(p: ServerProfile): String {
        val q = linkedMapOf<String, String>()
        p.sni?.takeIf { it.isNotBlank() }?.let { q["sni"] = it }
        if (p.allowInsecure) q["insecure"] = "1"
        val auth = if (!p.username.isNullOrBlank()) "${enc(p.username)}:${enc(p.password.orEmpty())}" else enc(p.password.orEmpty())
        return "openconnect://$auth@${hostFmt(p.server)}:${p.port}${queryStr(q)}#${enc(p.name)}"
    }

    private fun buildSsh(p: ServerProfile): String {
        val q = linkedMapOf<String, String>()
        p.sshPrivateKey?.takeIf { it.isNotBlank() }?.let { q["pk"] = it }
        val auth = "${enc(p.username ?: "root")}:${enc(p.password.orEmpty())}"
        return "ssh://$auth@${hostFmt(p.server)}:${p.port}${queryStr(q)}#${enc(p.name)}"
    }

    private fun buildAnyTls(p: ServerProfile): String {
        val q = linkedMapOf<String, String>()
        p.sni?.takeIf { it.isNotBlank() }?.let { q["sni"] = it }
        p.alpn?.takeIf { it.isNotBlank() }?.let { q["alpn"] = it }
        p.fingerprint?.takeIf { it.isNotBlank() }?.let { q["fp"] = it }
        if (p.allowInsecure) q["insecure"] = "1"
        return "anytls://${enc(p.password.orEmpty())}@${hostFmt(p.server)}:${p.port}${queryStr(q)}#${enc(p.name)}"
    }

    private fun buildShadowTls(p: ServerProfile): String {
        val q = linkedMapOf<String, String>()
        q["version"] = (if (p.shadowTlsVersion in 1..3) p.shadowTlsVersion else 3).toString()
        p.sni?.takeIf { it.isNotBlank() }?.let { q["sni"] = it }
        p.alpn?.takeIf { it.isNotBlank() }?.let { q["alpn"] = it }
        p.fingerprint?.takeIf { it.isNotBlank() }?.let { q["fp"] = it }
        if (p.allowInsecure) q["insecure"] = "1"
        return "shadowtls://${enc(p.password.orEmpty())}@${hostFmt(p.server)}:${p.port}${queryStr(q)}#${enc(p.name)}"
    }

    private fun buildTailscale(p: ServerProfile): String {
        val auth = enc(p.tailscaleAuthKey ?: p.password.orEmpty())
        val host = p.server.ifBlank { "tailscale" }
        return "tailscale://$auth@${hostFmt(host)}:${p.port}#${enc(p.name)}"
    }

    private fun buildVless(p: ServerProfile): String {
        val q = linkedMapOf<String, String>()
        q["type"] = p.network.ifBlank { "tcp" }
        q["security"] = p.security.ifBlank { "none" }
        p.flow?.takeIf { it.isNotBlank() }?.let { q["flow"] = it }
        p.path?.takeIf { it.isNotBlank() }?.let { q["path"] = it }
        p.host?.takeIf { it.isNotBlank() }?.let { q["host"] = it }
        p.serviceName?.takeIf { it.isNotBlank() }?.let { q["serviceName"] = it }
        p.headerType?.takeIf { it.isNotBlank() }?.let { q["headerType"] = it }
        p.sni?.takeIf { it.isNotBlank() }?.let { q["sni"] = it }
        p.alpn?.takeIf { it.isNotBlank() }?.let { q["alpn"] = it }
        p.fingerprint?.takeIf { it.isNotBlank() }?.let { q["fp"] = it }
        if (p.allowInsecure) q["allowInsecure"] = "1"
        p.realityPublicKey?.takeIf { it.isNotBlank() }?.let { q["pbk"] = it }
        p.realityShortId?.takeIf { it.isNotBlank() }?.let { q["sid"] = it }
        p.realitySpiderX?.takeIf { it.isNotBlank() }?.let { q["spx"] = it }
        return "vless://${enc(p.uuid.orEmpty())}@${hostFmt(p.server)}:${p.port}${queryStr(q)}#${enc(p.name)}"
    }

    private fun buildVmess(p: ServerProfile): String {
        val j = JSONObject().apply {
            put("v", "2")
            put("ps", p.name)
            put("add", p.server)
            put("port", p.port.toString())
            put("id", p.uuid.orEmpty())
            put("aid", p.alterId.toString())
            put("scy", p.method ?: "auto")
            put("net", p.network.ifBlank { "tcp" })
            put("type", p.headerType?.takeIf { it.isNotBlank() } ?: "none")
            put("host", p.host.orEmpty())
            put("path", p.path.orEmpty())
            put("tls", if (p.security.equals("tls", true)) "tls" else "")
            p.sni?.takeIf { it.isNotBlank() }?.let { put("sni", it) }
            p.alpn?.takeIf { it.isNotBlank() }?.let { put("alpn", it) }
            p.fingerprint?.takeIf { it.isNotBlank() }?.let { put("fp", it) }
            if (p.allowInsecure) put("allowInsecure", true)
        }
        val b64 = Base64.getEncoder().encodeToString(j.toString().toByteArray(StandardCharsets.UTF_8))
        return "vmess://$b64"
    }

    private fun buildTrojan(p: ServerProfile): String {
        val q = linkedMapOf<String, String>()
        q["type"] = p.network.ifBlank { "tcp" }
        q["security"] = p.security.ifBlank { "tls" }
        p.path?.takeIf { it.isNotBlank() }?.let { q["path"] = it }
        p.host?.takeIf { it.isNotBlank() }?.let { q["host"] = it }
        p.serviceName?.takeIf { it.isNotBlank() }?.let { q["serviceName"] = it }
        p.headerType?.takeIf { it.isNotBlank() }?.let { q["headerType"] = it }
        p.sni?.takeIf { it.isNotBlank() }?.let { q["sni"] = it }
        p.alpn?.takeIf { it.isNotBlank() }?.let { q["alpn"] = it }
        p.fingerprint?.takeIf { it.isNotBlank() }?.let { q["fp"] = it }
        if (p.allowInsecure) q["allowInsecure"] = "1"
        p.realityPublicKey?.takeIf { it.isNotBlank() }?.let { q["pbk"] = it }
        p.realityShortId?.takeIf { it.isNotBlank() }?.let { q["sid"] = it }
        p.realitySpiderX?.takeIf { it.isNotBlank() }?.let { q["spx"] = it }
        return "trojan://${enc(p.password.orEmpty())}@${hostFmt(p.server)}:${p.port}${queryStr(q)}#${enc(p.name)}"
    }

    private fun buildShadowsocks(p: ServerProfile): String {
        val creds = "${p.method ?: "aes-256-gcm"}:${p.password.orEmpty()}"
        val b64 = Base64.getUrlEncoder().withoutPadding().encodeToString(creds.toByteArray(StandardCharsets.UTF_8))
        return "ss://$b64@${hostFmt(p.server)}:${p.port}#${enc(p.name)}"
    }

    private fun buildHysteria2(p: ServerProfile): String {
        val q = linkedMapOf<String, String>()
        p.sni?.takeIf { it.isNotBlank() }?.let { q["sni"] = it }
        p.alpn?.takeIf { it.isNotBlank() }?.let { q["alpn"] = it }
        p.obfs?.takeIf { it.isNotBlank() }?.let { q["obfs"] = it }
        p.obfsPassword?.takeIf { it.isNotBlank() }?.let { q["obfs-password"] = it }
        p.upMbps?.let { q["upmbps"] = it.toString() }
        p.downMbps?.let { q["downmbps"] = it.toString() }
        if (p.allowInsecure) q["insecure"] = "1"
        return "hy2://${enc(p.password.orEmpty())}@${hostFmt(p.server)}:${p.port}${queryStr(q)}#${enc(p.name)}"
    }

    private fun buildTuic(p: ServerProfile): String {
        val q = linkedMapOf<String, String>()
        p.sni?.takeIf { it.isNotBlank() }?.let { q["sni"] = it }
        p.alpn?.takeIf { it.isNotBlank() }?.let { q["alpn"] = it }
        p.congestionControl?.takeIf { it.isNotBlank() }?.let { q["congestion_control"] = it }
        p.udpRelayMode?.takeIf { it.isNotBlank() }?.let { q["udp_relay_mode"] = it }
        if (p.allowInsecure) q["allow_insecure"] = "1"
        return "tuic://${enc(p.uuid.orEmpty())}:${enc(p.password.orEmpty())}@${hostFmt(p.server)}:${p.port}${queryStr(q)}#${enc(p.name)}"
    }

    private fun buildWireGuard(p: ServerProfile): String {
        val q = linkedMapOf<String, String>()
        p.wgPublicKey?.takeIf { it.isNotBlank() }?.let { q["publickey"] = it }
        p.wgPreSharedKey?.takeIf { it.isNotBlank() }?.let { q["presharedkey"] = it }
        p.wgAddress?.takeIf { it.isNotBlank() }?.let { q["address"] = it }
        p.wgReserved?.takeIf { it.isNotBlank() }?.let { q["reserved"] = it }
        if (p.wgMtu > 0) q["mtu"] = p.wgMtu.toString()
        return "wg://${enc(p.wgPrivateKey.orEmpty())}@${hostFmt(p.server)}:${p.port}${queryStr(q)}#${enc(p.name)}"
    }

    private fun buildSimpleProxy(scheme: String, p: ServerProfile): String {
        val auth = if (!p.username.isNullOrBlank()) {
            "${enc(p.username)}:${enc(p.password.orEmpty())}@"
        } else ""
        return "$scheme://$auth${hostFmt(p.server)}:${p.port}#${enc(p.name)}"
    }

    private fun hostFmt(host: String): String =
        if (host.contains(':') && !host.startsWith("[")) "[$host]" else host

    private fun queryStr(q: Map<String, String>): String {
        if (q.isEmpty()) return ""
        return "?" + q.entries.joinToString("&") { (k, v) -> "${enc(k)}=${enc(v)}" }
    }

    private fun enc(v: String): String =
        URLEncoder.encode(v, StandardCharsets.UTF_8.name()).replace("+", "%20")
}
