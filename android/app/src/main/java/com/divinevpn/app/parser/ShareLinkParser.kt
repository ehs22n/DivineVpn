package com.divinevpn.app.parser

import com.divinevpn.app.model.ProxyProtocol
import com.divinevpn.app.model.ServerProfile
import org.json.JSONObject
import org.yaml.snakeyaml.Yaml
import java.net.URLDecoder
import java.nio.charset.StandardCharsets
import java.util.Base64

object ShareLinkParser {

    fun parseMany(input: String, subscriptionId: String? = null): List<ServerProfile> =
        parseManyInternal(input, subscriptionId, allowDivineEnvelope = true)

    private fun parseManyInternal(
        input: String,
        subscriptionId: String?,
        allowDivineEnvelope: Boolean
    ): List<ServerProfile> {
        val trimmed = input.trim()
        if (trimmed.isEmpty()) return emptyList()

        if (allowDivineEnvelope && DivineCodec.isDivinePayload(trimmed) && !trimmed.contains('\n')) {
            val decrypted = DivineCodec.tryDecrypt(trimmed) ?: return emptyList()
            return parseManyInternal(decrypted, subscriptionId, allowDivineEnvelope = false).map { p ->
                if (p.rawShareLink.isNotBlank() && !DivineCodec.isDivinePayload(p.rawShareLink)) {
                    p.copy(rawShareLink = DivineCodec.encrypt(p.rawShareLink))
                } else p
            }
        }

        if (trimmed.contains("[Interface]", ignoreCase = true) &&
            trimmed.contains("[Peer]", ignoreCase = true)
        ) {
            parseWireGuardConf(trimmed, subscriptionId)?.let { return listOf(it) }
        }

        if (trimmed.startsWith("{") || trimmed.startsWith("[")) {
            val jsonList = tryParseJsonConfig(trimmed, subscriptionId)
            if (jsonList.isNotEmpty()) return jsonList
        }

        if (trimmed.contains("proxies:", ignoreCase = true) && !trimmed.startsWith("vless://", true)) {
            val clashList = tryParseClashYaml(trimmed, subscriptionId)
            if (clashList.isNotEmpty()) return clashList
        }

        val normalized = if (!trimmed.contains("://")) {
            val dec = tryDecodeBase64(trimmed)
            if (!dec.isNullOrBlank() && dec.contains("://")) dec else trimmed
        } else trimmed

        val out = mutableListOf<ServerProfile>()
        for (rawLine in normalized.lines()) {
            val line = rawLine.trim()
            if (line.isEmpty() || line.startsWith("#") || line.startsWith("//")) continue
            parseSingleUri(line, subscriptionId)?.let { out.add(it) }
        }
        return out
    }

    fun parseSingleUri(uriText: String, subscriptionId: String? = null): ServerProfile? =
        parseSingleUriInternal(uriText, subscriptionId, allowDivineEnvelope = true)

    private fun parseSingleUriInternal(
        uriText: String,
        subscriptionId: String?,
        allowDivineEnvelope: Boolean
    ): ServerProfile? {
        val line = uriText.trim()
        val lower = line.lowercase()
        if (allowDivineEnvelope && DivineCodec.isDivinePayload(line)) {
            val decrypted = DivineCodec.tryDecrypt(line) ?: return null
            val inner = parseSingleUriInternal(decrypted, subscriptionId, allowDivineEnvelope = false) ?: return null
            return inner.copy(rawShareLink = line)
        }
        return try {
            val p = when {
                lower.startsWith("vless://") -> parseVless(line)
                lower.startsWith("vmess://") -> parseVmess(line)
                lower.startsWith("trojan://") -> parseTrojan(line)
                lower.startsWith("ss://") -> parseShadowsocks(line)
                lower.startsWith("hy2://") || lower.startsWith("hysteria2://") -> parseHysteria2(line)
                lower.startsWith("tuic://") -> parseTuic(line)
                lower.startsWith("wg://") || lower.startsWith("wireguard://") -> parseWireGuardUri(line)
                lower.startsWith("openconnect://") || lower.startsWith("anyconnect://") -> parseOpenConnectUri(line)
                lower.startsWith("ssh://") -> parseSshUri(line)
                lower.startsWith("anytls://") -> parseAnyTlsUri(line)
                lower.startsWith("shadowtls://") -> parseShadowTlsUri(line)
                lower.startsWith("tailscale://") -> parseTailscaleUri(line)
                lower.startsWith("socks://") || lower.startsWith("socks5://") -> parseSocksOrHttp(line, ProxyProtocol.SOCKS)
                lower.startsWith("http://") || lower.startsWith("https://") -> parseSocksOrHttp(line, ProxyProtocol.HTTP)
                else -> null
            }
            p?.copy(rawShareLink = line, subscriptionId = subscriptionId)
        } catch (_: Exception) {
            null
        }
    }

    private fun parseVless(raw: String): ServerProfile? {
        val parts = splitUriParts(raw) ?: return null
        val q = parts.query
        var sec = q["security"]?.lowercase() ?: "none"
        if (sec == "tls" && !q["pbk"].isNullOrBlank()) sec = "reality"
        return ServerProfile(
            name = parts.fragment.ifBlank { "VLESS ${parts.host}:${parts.port}" },
            protocol = ProxyProtocol.VLESS,
            server = parts.host,
            port = parts.port,
            uuid = urlDecode(parts.userInfo),
            flow = q["flow"]?.takeIf { it.isNotBlank() },
            network = normalizeNetwork(q["type"] ?: "tcp"),
            path = q["path"]?.takeIf { it.isNotBlank() },
            host = q["host"]?.takeIf { it.isNotBlank() },
            serviceName = (q["serviceName"] ?: q["servicename"])?.takeIf { it.isNotBlank() },
            security = sec,
            sni = (q["sni"] ?: q["peer"])?.takeIf { it.isNotBlank() },
            alpn = q["alpn"]?.takeIf { it.isNotBlank() },
            fingerprint = q["fp"]?.takeIf { it.isNotBlank() },
            allowInsecure = isTrue(q["allowInsecure"] ?: q["insecure"]),
            realityPublicKey = q["pbk"]?.takeIf { it.isNotBlank() },
            realityShortId = q["sid"]?.takeIf { it.isNotBlank() }
        )
    }

    private fun parseVmess(raw: String): ServerProfile? {
        var payload = raw.substring("vmess://".length).trim()
        var fragFallback = ""
        val hashIdx = payload.indexOf('#')
        if (hashIdx >= 0) {
            fragFallback = urlDecode(payload.substring(hashIdx + 1))
            payload = payload.substring(0, hashIdx)
        }
        val decoded = tryDecodeBase64(payload)
        if (!decoded.isNullOrBlank() && decoded.trimStart().startsWith("{")) {
            val j = JSONObject(decoded)
            val host = j.optString("add")
            val port = j.optString("port").toIntOrNull() ?: j.optInt("port", 443)
            if (host.isBlank() || port <= 0) return null
            val tls = j.optString("tls", "").lowercase()
            val reqHost = j.optString("host").takeIf { it.isNotBlank() }
            val sni = j.optString("sni").takeIf { it.isNotBlank() } ?: if (tls == "tls") reqHost else null
            return ServerProfile(
                name = j.optString("ps").ifBlank { fragFallback.ifBlank { "VMess $host:$port" } },
                protocol = ProxyProtocol.VMESS,
                server = host,
                port = port,
                uuid = j.optString("id"),
                alterId = j.optString("aid").toIntOrNull() ?: j.optInt("aid", 0),
                method = j.optString("scy", "auto").ifBlank { "auto" },
                network = normalizeNetwork(j.optString("net", "tcp")),
                path = j.optString("path").takeIf { it.isNotBlank() },
                host = reqHost,
                security = if (tls == "tls") "tls" else "none",
                sni = sni,
                alpn = j.optString("alpn").takeIf { it.isNotBlank() },
                fingerprint = j.optString("fp").takeIf { it.isNotBlank() },
                allowInsecure = j.optBoolean("allowInsecure", false) || j.optString("allowInsecure") == "1"
            )
        }
        val parts = splitUriParts(raw) ?: return null
        val q = parts.query
        return ServerProfile(
            name = parts.fragment.ifBlank { "VMess ${parts.host}:${parts.port}" },
            protocol = ProxyProtocol.VMESS,
            server = parts.host,
            port = parts.port,
            uuid = urlDecode(parts.userInfo),
            method = q["encryption"] ?: "auto",
            network = normalizeNetwork(q["type"] ?: "tcp"),
            path = q["path"],
            host = q["host"],
            serviceName = q["serviceName"],
            security = q["security"]?.lowercase() ?: "none",
            sni = q["sni"],
            alpn = q["alpn"],
            fingerprint = q["fp"],
            allowInsecure = isTrue(q["allowInsecure"])
        )
    }

    private fun parseTrojan(raw: String): ServerProfile? {
        val parts = splitUriParts(raw) ?: return null
        val q = parts.query
        var sec = q["security"]?.lowercase() ?: "tls"
        if (!q["pbk"].isNullOrBlank()) sec = "reality"
        return ServerProfile(
            name = parts.fragment.ifBlank { "Trojan ${parts.host}:${parts.port}" },
            protocol = ProxyProtocol.TROJAN,
            server = parts.host,
            port = parts.port,
            password = urlDecode(parts.userInfo),
            network = normalizeNetwork(q["type"] ?: "tcp"),
            path = q["path"],
            host = q["host"],
            serviceName = q["serviceName"],
            security = sec,
            sni = (q["sni"] ?: q["peer"] ?: parts.host),
            alpn = q["alpn"],
            fingerprint = q["fp"],
            allowInsecure = isTrue(q["allowInsecure"] ?: q["insecure"]),
            realityPublicKey = q["pbk"],
            realityShortId = q["sid"]
        )
    }

    private fun parseShadowsocks(raw: String): ServerProfile? {
        var body = raw.substring("ss://".length).trim()
        var frag = ""
        val hashIdx = body.indexOf('#')
        if (hashIdx >= 0) {
            frag = urlDecode(body.substring(hashIdx + 1))
            body = body.substring(0, hashIdx)
        }
        val qIdx = body.indexOf('?')
        if (qIdx >= 0) body = body.substring(0, qIdx)

        val method: String
        val password: String
        val hostPort: Pair<String, Int>

        if (body.contains('@')) {
            val atIdx = body.lastIndexOf('@')
            val credsRaw = body.substring(0, atIdx)
            val serverRaw = body.substring(atIdx + 1)
            val creds = if (credsRaw.contains(':')) credsRaw else (tryDecodeBase64(credsRaw) ?: credsRaw)
            val cIdx = creds.indexOf(':')
            if (cIdx <= 0) return null
            method = urlDecode(creds.substring(0, cIdx))
            password = urlDecode(creds.substring(cIdx + 1))
            hostPort = splitHostPort(serverRaw) ?: return null
        } else {
            val decoded = tryDecodeBase64(body) ?: return null
            val atIdx = decoded.lastIndexOf('@')
            if (atIdx <= 0) return null
            val creds = decoded.substring(0, atIdx)
            val serverRaw = decoded.substring(atIdx + 1)
            val cIdx = creds.indexOf(':')
            if (cIdx <= 0) return null
            method = creds.substring(0, cIdx)
            password = creds.substring(cIdx + 1)
            hostPort = splitHostPort(serverRaw) ?: return null
        }

        return ServerProfile(
            name = frag.ifBlank { "SS ${hostPort.first}:${hostPort.second}" },
            protocol = ProxyProtocol.SHADOWSOCKS,
            server = hostPort.first,
            port = hostPort.second,
            method = method,
            password = password
        )
    }

    private fun parseHysteria2(raw: String): ServerProfile? {
        val norm = if (raw.startsWith("hy2://", true)) "hysteria2://" + raw.substring(6) else raw
        val parts = splitUriParts(norm) ?: return null
        val q = parts.query
        return ServerProfile(
            name = parts.fragment.ifBlank { "Hysteria2 ${parts.host}:${parts.port}" },
            protocol = ProxyProtocol.HYSTERIA2,
            server = parts.host,
            port = parts.port,
            password = urlDecode(parts.userInfo),
            obfs = q["obfs"],
            obfsPassword = q["obfs-password"],
            security = "tls",
            sni = q["sni"] ?: parts.host,
            alpn = q["alpn"],
            allowInsecure = isTrue(q["insecure"] ?: q["allowInsecure"]),
            upMbps = (q["upmbps"] ?: q["up"])?.toIntOrNull(),
            downMbps = (q["downmbps"] ?: q["down"])?.toIntOrNull()
        )
    }

    private fun parseTuic(raw: String): ServerProfile? {
        val parts = splitUriParts(raw) ?: return null
        val q = parts.query
        val cIdx = parts.userInfo.indexOf(':')
        val uuid = if (cIdx >= 0) urlDecode(parts.userInfo.substring(0, cIdx)) else urlDecode(parts.userInfo)
        val pass = if (cIdx >= 0) urlDecode(parts.userInfo.substring(cIdx + 1)) else ""
        return ServerProfile(
            name = parts.fragment.ifBlank { "TUIC ${parts.host}:${parts.port}" },
            protocol = ProxyProtocol.TUIC,
            server = parts.host,
            port = parts.port,
            uuid = uuid,
            password = pass,
            congestionControl = q["congestion_control"] ?: "bbr",
            udpRelayMode = q["udp_relay_mode"] ?: "native",
            security = "tls",
            sni = q["sni"] ?: parts.host,
            alpn = q["alpn"] ?: "h3",
            allowInsecure = isTrue(q["allow_insecure"] ?: q["insecure"])
        )
    }

    private fun parseWireGuardUri(raw: String): ServerProfile? {
        val norm = if (raw.startsWith("wg://", true)) "wireguard://" + raw.substring(5) else raw
        val parts = splitUriParts(norm) ?: return null
        val q = parts.query
        return ServerProfile(
            name = parts.fragment.ifBlank { "WireGuard ${parts.host}:${parts.port}" },
            protocol = ProxyProtocol.WIREGUARD,
            server = parts.host,
            port = parts.port,
            wgPrivateKey = urlDecode(parts.userInfo),
            wgPublicKey = q["publickey"] ?: q["publicKey"],
            wgPreSharedKey = q["presharedkey"] ?: q["psk"],
            wgAddress = q["address"] ?: "10.0.0.2/32",
            wgReserved = q["reserved"],
            wgMtu = q["mtu"]?.toIntOrNull() ?: 1420
        )
    }

    private fun parseWireGuardConf(conf: String, subscriptionId: String?): ServerProfile? {
        var priv: String? = null
        var pub: String? = null
        var psk: String? = null
        var addr: String? = null
        var endpoint: String? = null
        var mtu = 1420
        for (raw in conf.lines()) {
            val l = raw.trim()
            if (l.isEmpty() || l.startsWith("#") || l.startsWith(";") || l.startsWith("[")) continue
            val eq = l.indexOf('=')
            if (eq <= 0) continue
            val k = l.substring(0, eq).trim().lowercase()
            val v = l.substring(eq + 1).trim()
            when (k) {
                "privatekey" -> priv = v
                "publickey" -> pub = v
                "presharedkey" -> psk = v
                "address" -> addr = v
                "endpoint" -> endpoint = v
                "mtu" -> v.toIntOrNull()?.let { mtu = it }
            }
        }
        if (priv.isNullOrBlank() || pub.isNullOrBlank() || endpoint.isNullOrBlank()) return null
        val hp = splitHostPort(endpoint) ?: return null
        return ServerProfile(
            name = "WireGuard ${hp.first}:${hp.second}",
            protocol = ProxyProtocol.WIREGUARD,
            server = hp.first,
            port = hp.second,
            wgPrivateKey = priv,
            wgPublicKey = pub,
            wgPreSharedKey = psk,
            wgAddress = addr ?: "10.0.0.2/32",
            wgMtu = mtu,
            rawShareLink = conf,
            subscriptionId = subscriptionId
        )
    }

    private fun parseSocksOrHttp(raw: String, protocol: ProxyProtocol): ServerProfile? {
        val parts = splitUriParts(raw) ?: return null
        var user: String? = null
        var pass: String? = null
        if (parts.userInfo.isNotBlank()) {
            val dec = if (parts.userInfo.contains(':')) parts.userInfo else (tryDecodeBase64(parts.userInfo) ?: parts.userInfo)
            val idx = dec.indexOf(':')
            if (idx >= 0) {
                user = urlDecode(dec.substring(0, idx))
                pass = urlDecode(dec.substring(idx + 1))
            } else {
                user = urlDecode(dec)
            }
        }
        return ServerProfile(
            name = parts.fragment.ifBlank { "${protocol.name} ${parts.host}:${parts.port}" },
            protocol = protocol,
            server = parts.host,
            port = parts.port,
            username = user,
            password = pass,
            security = if (raw.startsWith("https://", true)) "tls" else "none"
        )
    }

    private fun parseOpenConnectUri(raw: String): ServerProfile? {
        val parts = splitUriParts(raw, defaultPort = 443) ?: return null
        val port = if (parts.port > 0) parts.port else 443
        val (user, pass) = splitUserPass(parts.userInfo)
        return ServerProfile(
            name = parts.fragment.ifBlank { "OpenConnect ${parts.host}:$port" },
            protocol = ProxyProtocol.OPENCONNECT,
            server = parts.host,
            port = port,
            username = user,
            password = pass,
            security = "tls",
            sni = parts.query["sni"]?.takeIf { it.isNotBlank() } ?: parts.host,
            allowInsecure = isTrue(parts.query["insecure"] ?: parts.query["allowInsecure"])
        )
    }

    private fun parseSshUri(raw: String): ServerProfile? {
        val parts = splitUriParts(raw, defaultPort = 22) ?: return null
        val port = if (parts.port > 0) parts.port else 22
        val (user, pass) = splitUserPass(parts.userInfo)
        return ServerProfile(
            name = parts.fragment.ifBlank { "SSH ${parts.host}:$port" },
            protocol = ProxyProtocol.SSH,
            server = parts.host,
            port = port,
            username = user?.ifBlank { "root" } ?: "root",
            password = pass,
            sshPrivateKey = (parts.query["pk"] ?: parts.query["private_key"])?.takeIf { it.isNotBlank() }
        )
    }

    private fun parseAnyTlsUri(raw: String): ServerProfile? {
        val parts = splitUriParts(raw) ?: return null
        return ServerProfile(
            name = parts.fragment.ifBlank { "AnyTLS ${parts.host}:${parts.port}" },
            protocol = ProxyProtocol.ANYTLS,
            server = parts.host,
            port = parts.port,
            password = urlDecode(parts.userInfo),
            security = "tls",
            sni = (parts.query["sni"] ?: parts.query["peer"])?.takeIf { it.isNotBlank() } ?: parts.host,
            alpn = parts.query["alpn"]?.takeIf { it.isNotBlank() },
            fingerprint = parts.query["fp"]?.takeIf { it.isNotBlank() },
            allowInsecure = isTrue(parts.query["insecure"] ?: parts.query["allowInsecure"])
        )
    }

    private fun parseShadowTlsUri(raw: String): ServerProfile? {
        val parts = splitUriParts(raw) ?: return null
        val ver = (parts.query["version"] ?: parts.query["v"])?.toIntOrNull()?.takeIf { it in 1..3 } ?: 3
        return ServerProfile(
            name = parts.fragment.ifBlank { "ShadowTLS ${parts.host}:${parts.port}" },
            protocol = ProxyProtocol.SHADOWTLS,
            server = parts.host,
            port = parts.port,
            password = urlDecode(parts.userInfo),
            shadowTlsVersion = ver,
            security = "tls",
            sni = (parts.query["sni"] ?: parts.query["peer"])?.takeIf { it.isNotBlank() } ?: parts.host,
            alpn = parts.query["alpn"]?.takeIf { it.isNotBlank() },
            fingerprint = parts.query["fp"]?.takeIf { it.isNotBlank() },
            allowInsecure = isTrue(parts.query["insecure"] ?: parts.query["allowInsecure"])
        )
    }

    private fun parseTailscaleUri(raw: String): ServerProfile? {
        val parts = splitUriParts(raw, defaultPort = 443) ?: return null
        val authKey = parts.userInfo.takeIf { it.isNotBlank() }?.let { urlDecode(it) }
            ?: (parts.query["auth_key"] ?: parts.query["authkey"])?.takeIf { it.isNotBlank() }
            ?: return null
        val effectiveHost = parts.host.ifBlank { "tailscale" }
        val effectivePort = if (parts.port > 0) parts.port else 443
        return ServerProfile(
            name = parts.fragment.ifBlank { "Tailscale ($effectiveHost)" },
            protocol = ProxyProtocol.TAILSCALE,
            server = effectiveHost,
            port = effectivePort,
            tailscaleAuthKey = authKey,
            password = authKey
        )
    }

    private fun splitUserPass(userInfo: String): Pair<String?, String?> {
        if (userInfo.isBlank()) return null to null
        val dec = if (userInfo.contains(':')) userInfo else (tryDecodeBase64(userInfo) ?: userInfo)
        val idx = dec.indexOf(':')
        return if (idx >= 0) {
            urlDecode(dec.substring(0, idx)) to urlDecode(dec.substring(idx + 1))
        } else {
            urlDecode(dec) to null
        }
    }

    private fun tryParseJsonConfig(json: String, subscriptionId: String?): List<ServerProfile> {
        val list = mutableListOf<ServerProfile>()
        try {
            val root = JSONObject(json)
            if (root.has("outbounds")) {
                val arr = root.getJSONArray("outbounds")
                for (i in 0 until arr.length()) {
                    val ob = arr.getJSONObject(i)
                    val type = ob.optString("type", ob.optString("protocol")).lowercase()
                    if (type in setOf("", "direct", "block", "dns", "selector", "urltest", "freedom", "blackhole")) continue
                    list.add(
                        ServerProfile(
                            name = ob.optString("tag", "${type.uppercase()} Node"),
                            protocol = mapJsonProtocol(type),
                            server = ob.optString("server"),
                            port = ob.optInt("server_port", 0),
                            rawOutboundJson = ob.toString(),
                            rawShareLink = ob.toString(),
                            subscriptionId = subscriptionId
                        )
                    )
                }
            } else if (root.has("type")) {
                val type = root.optString("type").lowercase()
                list.add(
                    ServerProfile(
                        name = root.optString("tag", "${type.uppercase()} Node"),
                        protocol = mapJsonProtocol(type),
                        server = root.optString("server"),
                        port = root.optInt("server_port", 0),
                        rawOutboundJson = root.toString(),
                        rawShareLink = json,
                        subscriptionId = subscriptionId
                    )
                )
            }
        } catch (_: Exception) { }
        return list
    }

    @Suppress("UNCHECKED_CAST")
    private fun tryParseClashYaml(yamlText: String, subscriptionId: String?): List<ServerProfile> {
        val list = mutableListOf<ServerProfile>()
        try {
            val root = Yaml().load<Map<String, Any?>>(yamlText) ?: return list
            val proxies = root["proxies"] as? List<Map<String, Any?>> ?: return list
            for (p in proxies) {
                val type = p["type"]?.toString()?.lowercase() ?: continue
                val name = p["name"]?.toString() ?: "Clash Proxy"
                val server = p["server"]?.toString() ?: continue
                val port = p["port"]?.toString()?.toIntOrNull() ?: continue
                val sni = (p["sni"] ?: p["servername"])?.toString()
                val insecure = p["skip-cert-verify"]?.toString()?.equals("true", true) == true
                val fp = p["client-fingerprint"]?.toString()
                val wsOpts = p["ws-opts"] as? Map<String, Any?>
                val wsHeaders = wsOpts?.get("headers") as? Map<String, Any?>
                val grpcOpts = p["grpc-opts"] as? Map<String, Any?>

                val profile = when (type) {
                    "vless" -> {
                        val reality = p["reality-opts"] as? Map<String, Any?>
                        ServerProfile(
                            name = name, protocol = ProxyProtocol.VLESS, server = server, port = port,
                            uuid = p["uuid"]?.toString(), flow = p["flow"]?.toString(),
                            network = normalizeNetwork(p["network"]?.toString() ?: "tcp"),
                            path = wsOpts?.get("path")?.toString(),
                            host = (wsHeaders?.get("Host") ?: wsHeaders?.get("host"))?.toString(),
                            serviceName = grpcOpts?.get("grpc-service-name")?.toString(),
                            security = if (reality != null) "reality" else if (p["tls"]?.toString() == "true") "tls" else "none",
                            sni = sni, allowInsecure = insecure, fingerprint = fp,
                            realityPublicKey = reality?.get("public-key")?.toString(),
                            realityShortId = reality?.get("short-id")?.toString(),
                            subscriptionId = subscriptionId
                        )
                    }
                    "vmess" -> ServerProfile(
                        name = name, protocol = ProxyProtocol.VMESS, server = server, port = port,
                        uuid = p["uuid"]?.toString(), alterId = p["alterId"]?.toString()?.toIntOrNull() ?: 0,
                        method = p["cipher"]?.toString() ?: "auto",
                        network = normalizeNetwork(p["network"]?.toString() ?: "tcp"),
                        path = wsOpts?.get("path")?.toString(),
                        host = (wsHeaders?.get("Host") ?: wsHeaders?.get("host"))?.toString(),
                        security = if (p["tls"]?.toString() == "true") "tls" else "none",
                        sni = sni, allowInsecure = insecure, fingerprint = fp, subscriptionId = subscriptionId
                    )
                    "trojan" -> ServerProfile(
                        name = name, protocol = ProxyProtocol.TROJAN, server = server, port = port,
                        password = p["password"]?.toString(),
                        network = normalizeNetwork(p["network"]?.toString() ?: "tcp"),
                        path = wsOpts?.get("path")?.toString(),
                        serviceName = grpcOpts?.get("grpc-service-name")?.toString(),
                        security = "tls", sni = sni ?: server, allowInsecure = insecure,
                        fingerprint = fp, subscriptionId = subscriptionId
                    )
                    "ss" -> ServerProfile(
                        name = name, protocol = ProxyProtocol.SHADOWSOCKS, server = server, port = port,
                        method = p["cipher"]?.toString(), password = p["password"]?.toString(),
                        subscriptionId = subscriptionId
                    )
                    "hysteria2" -> ServerProfile(
                        name = name, protocol = ProxyProtocol.HYSTERIA2, server = server, port = port,
                        password = p["password"]?.toString(), obfs = p["obfs"]?.toString(),
                        obfsPassword = p["obfs-password"]?.toString(), security = "tls",
                        sni = sni ?: server, allowInsecure = insecure, subscriptionId = subscriptionId
                    )
                    "tuic" -> ServerProfile(
                        name = name, protocol = ProxyProtocol.TUIC, server = server, port = port,
                        uuid = p["uuid"]?.toString(), password = p["password"]?.toString(),
                        congestionControl = p["congestion-controller"]?.toString() ?: "bbr",
                        udpRelayMode = p["udp-relay-mode"]?.toString() ?: "native",
                        security = "tls", sni = sni ?: server, allowInsecure = insecure, subscriptionId = subscriptionId
                    )
                    else -> null
                }
                if (profile != null) list.add(profile)
            }
        } catch (_: Exception) { }
        return list
    }

    private fun mapJsonProtocol(type: String): ProxyProtocol = when (type) {
        "vless" -> ProxyProtocol.VLESS
        "vmess" -> ProxyProtocol.VMESS
        "trojan" -> ProxyProtocol.TROJAN
        "shadowsocks" -> ProxyProtocol.SHADOWSOCKS
        "hysteria2" -> ProxyProtocol.HYSTERIA2
        "tuic" -> ProxyProtocol.TUIC
        "wireguard" -> ProxyProtocol.WIREGUARD
        "openconnect" -> ProxyProtocol.OPENCONNECT
        "ssh" -> ProxyProtocol.SSH
        "anytls" -> ProxyProtocol.ANYTLS
        "shadowtls" -> ProxyProtocol.SHADOWTLS
        "tailscale" -> ProxyProtocol.TAILSCALE
        "socks" -> ProxyProtocol.SOCKS
        "http" -> ProxyProtocol.HTTP
        else -> ProxyProtocol.RAW_JSON
    }

    private data class UriParts(
        val userInfo: String,
        val host: String,
        val port: Int,
        val query: Map<String, String>,
        val fragment: String
    )

    private fun splitUriParts(raw: String, defaultPort: Int? = null): UriParts? {
        val idx = raw.indexOf("://")
        var rest = if (idx >= 0) raw.substring(idx + 3) else raw
        var fragment = ""
        val hashIdx = rest.indexOf('#')
        if (hashIdx >= 0) {
            fragment = urlDecode(rest.substring(hashIdx + 1))
            rest = rest.substring(0, hashIdx)
        }
        val query = mutableMapOf<String, String>()
        val qIdx = rest.indexOf('?')
        if (qIdx >= 0) {
            val qStr = rest.substring(qIdx + 1)
            rest = rest.substring(0, qIdx)
            for (pair in qStr.split('&')) {
                val eq = pair.indexOf('=')
                if (eq > 0) {
                    query[urlDecode(pair.substring(0, eq))] = urlDecode(pair.substring(eq + 1))
                }
            }
        }
        var userInfo = ""
        val atIdx = rest.lastIndexOf('@')
        if (atIdx >= 0) {
            userInfo = rest.substring(0, atIdx)
            rest = rest.substring(atIdx + 1)
        }
        rest = rest.trimEnd('/')
        val hp = splitHostPort(rest, defaultPort) ?: return null
        return UriParts(userInfo, hp.first, hp.second, query, fragment)
    }

    private fun splitHostPort(input: String, defaultPort: Int? = null): Pair<String, Int>? {
        val s = input.trim()
        if (s.startsWith("[")) {
            val close = s.indexOf(']')
            if (close <= 1) return null
            val h = s.substring(1, close)
            val p = if (close + 1 < s.length && s[close + 1] == ':') s.substring(close + 2).toIntOrNull() ?: return null else (defaultPort ?: 443)
            return h to p
        }
        val colon = s.lastIndexOf(':')
        if (colon <= 0) {
            return if (defaultPort != null && s.isNotEmpty()) s to defaultPort else null
        }
        val h = s.substring(0, colon)
        val p = s.substring(colon + 1).toIntOrNull() ?: return null
        return h to p
    }

    fun tryDecodeBase64(text: String): String? = try {
        var clean = text.replace("\\s+".toRegex(), "").replace('-', '+').replace('_', '/')
        val mod = clean.length % 4
        if (mod != 0) clean += "=".repeat(4 - mod)
        String(Base64.getDecoder().decode(clean), StandardCharsets.UTF_8)
    } catch (_: Exception) {
        null
    }

    private fun urlDecode(s: String): String = try {
        URLDecoder.decode(s, "UTF-8")
    } catch (_: Exception) {
        s
    }

    private fun normalizeNetwork(net: String): String = when (net.lowercase()) {
        "websocket", "ws" -> "ws"
        "grpc" -> "grpc"
        "httpupgrade" -> "httpupgrade"
        "h2", "http" -> "http"
        else -> "tcp"
    }

    private fun isTrue(v: String?): Boolean =
        v != null && (v == "1" || v.equals("true", true) || v.equals("yes", true))
}
