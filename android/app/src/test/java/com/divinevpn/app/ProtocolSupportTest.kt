package com.divinevpn.app

import com.divinevpn.app.config.SingBoxConfigGenerator
import com.divinevpn.app.config.XrayConfigGenerator
import com.divinevpn.app.model.AppSettings
import com.divinevpn.app.model.CoreEngine
import com.divinevpn.app.model.ProxyProtocol
import com.divinevpn.app.model.ServerProfile
import com.divinevpn.app.parser.ShareLinkParser
import com.divinevpn.app.parser.ShareLinkSerializer
import com.divinevpn.app.vpn.StartupCheckReport
import com.divinevpn.app.vpn.StartupDiagnostics
import com.divinevpn.app.vpn.StartupIssue
import com.divinevpn.app.vpn.StartupIssueSeverity
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ProtocolSupportTest {

    @Test
    fun extendedProtocolsParseSerializeAndGenerateConfig() {
        val raw = """
            openconnect://alice:secret@oc.example.com:443?sni=oc.example.com#OC-Node
            ssh://root:pass123@ssh.example.com:2222#SSH-Node
            anytls://anypass@any.example.com:443?sni=any.example.com&fp=chrome#AnyTLS-Node
            shadowtls://stpass@st.example.com:443?version=3&sni=st.example.com#ShadowTLS-Node
            tailscale://tskey-auth-abc123@control.example.com#TS-Node
        """.trimIndent()

        val parsed = ShareLinkParser.parseMany(raw)
        assertEquals(5, parsed.size)
        assertEquals(ProxyProtocol.OPENCONNECT, parsed[0].protocol)
        assertEquals(ProxyProtocol.SSH, parsed[1].protocol)
        assertEquals(ProxyProtocol.ANYTLS, parsed[2].protocol)
        assertEquals(ProxyProtocol.SHADOWTLS, parsed[3].protocol)
        assertEquals(ProxyProtocol.TAILSCALE, parsed[4].protocol)

        val settings = AppSettings(autoFailover = false)
        for (p in parsed) {
            val noRaw = p.copy(rawShareLink = "")
            val serialized = ShareLinkSerializer.toShareLink(noRaw)
            val reParsed = ShareLinkParser.parseMany(serialized)
            assertEquals(1, reParsed.size)
            assertEquals(p.protocol, reParsed[0].protocol)

            val cfg = JSONObject(SingBoxConfigGenerator.generate(p, settings))
            if (p.protocol.isEndpointProtocol()) {
                assertTrue(cfg.has("endpoints"))
                assertEquals(1, cfg.getJSONArray("endpoints").length())
            } else {
                assertTrue(cfg.has("outbounds"))
                assertTrue(cfg.getJSONArray("outbounds").length() >= 2)
            }
        }
    }

    @Test
    fun plaintextParsingPreservesXhttpSanitizesLegacyDivineAndGeneratesXrayConfig() {
        val raw = """
            vless://11111111-2222-3333-4444-555555555555@xh.example.com:443?type=xhttp&path=%2Fxh&host=cdn.example.com&security=reality&sni=www.microsoft.com&fp=chrome&pbk=PUBKEY&sid=abcd&spx=%2Fspx#XHTTP-Node
            vless://11111111-2222-3333-4444-555555555555@sh.example.com:443?type=splithttp&path=%2Fsh&host=cdn.example.com&security=tls&sni=cdn.example.com#SplitHTTP-Node
            vless://11111111-2222-3333-4444-555555555555@http.example.com:80?type=tcp&headerType=http&host=dl.example.com&path=%2Fdl&security=none#HTTP-Header-Node
        """.trimIndent()

        val parsed = ShareLinkParser.parseMany(raw)
        assertEquals(3, parsed.size)
        assertEquals("xhttp", parsed[0].NetworkOrDefault())
        assertEquals("xhttp", parsed[1].network)
        assertEquals("/spx", parsed[0].realitySpiderX)
        assertEquals("http", parsed[2].headerType)
        assertTrue(parsed.none { it.rawShareLink.startsWith("divine://", ignoreCase = true) })

        val xrayJson = XrayConfigGenerator.generate(
            profile = parsed[0],
            settings = AppSettings(engine = CoreEngine.XRAY, shareVpnOnHotspot = true)
        )
        val xrayRoot = JSONObject(xrayJson)
        assertEquals("AsIs", xrayRoot.getJSONObject("routing").getString("domainStrategy"))
        assertEquals(2, xrayRoot.getJSONArray("inbounds").length())
        assertEquals("http", xrayRoot.getJSONArray("inbounds").getJSONObject(1).getString("protocol"))
        val stream = xrayRoot.getJSONArray("outbounds").getJSONObject(0).getJSONObject("streamSettings")
        assertEquals("xhttp", stream.getString("network"))
        assertTrue(stream.has("xhttpSettings"))
        assertEquals("/spx", stream.getJSONObject("realitySettings").getString("spiderX"))

        val xrayHttpHeaderJson = XrayConfigGenerator.generate(
            profile = parsed[2],
            settings = AppSettings(engine = CoreEngine.XRAY)
        )
        val tcpHeader = JSONObject(xrayHttpHeaderJson)
            .getJSONArray("outbounds").getJSONObject(0)
            .getJSONObject("streamSettings")
            .getJSONObject("tcpSettings")
            .getJSONObject("header")
        assertEquals("http", tcpHeader.getString("type"))

        assertTrue(XrayConfigGenerator.isSupported(parsed[0]))
        assertFalse(XrayConfigGenerator.isSupported(ServerProfile(protocol = ProxyProtocol.HYSTERIA2)))
        assertFalse(XrayConfigGenerator.isSupported(ServerProfile(protocol = ProxyProtocol.TUIC)))
        assertFalse(XrayConfigGenerator.isSupported(ServerProfile(protocol = ProxyProtocol.ANYTLS)))

        val legacy = parsed[0].copy(rawShareLink = "divine://v1.LEGACY_ENCRYPTED_PAYLOAD")
        val sanitized = ShareLinkSerializer.toShareLink(legacy)
        assertTrue(sanitized.startsWith("vless://"))
        assertFalse(sanitized.startsWith("divine://", ignoreCase = true))
        val reparsed = ShareLinkParser.parseMany(sanitized)
        assertEquals(1, reparsed.size)
        assertEquals("xhttp", reparsed[0].network)
        assertEquals("/spx", reparsed[0].realitySpiderX)

        // JSON rawShareLink on non-RAW_JSON profile must synthesize standard URI
        val jsonRaw = parsed[0].copy(rawShareLink = "{\"path\":\"https://example.com\"}")
        assertTrue(ShareLinkSerializer.toShareLink(jsonRaw).startsWith("vless://"))

        // SingBoxConfigGenerator filters endpoint protocols (OpenConnect, Tailscale, WireGuard) from failoverBackups
        val oc = parsed[0].copy(id = "oc-1", protocol = ProxyProtocol.OPENCONNECT)
        val ts = parsed[0].copy(id = "ts-1", protocol = ProxyProtocol.TAILSCALE)
        val sbJson = SingBoxConfigGenerator.generate(
            profile = parsed[0],
            settings = AppSettings(autoFailover = true),
            failoverBackups = listOf(oc, ts)
        )
        assertFalse(sbJson.contains("\"node-backup-1\""))
    }

    private fun ServerProfile.NetworkOrDefault(): String = network

    @Test
    fun startupDiagnosticsIdentifiesVpnInterfacesAndBlockingReports() {
        assertTrue(StartupDiagnostics.isVpnInterfaceName("tun0"))
        assertTrue(StartupDiagnostics.isVpnInterfaceName("wg0"))
        assertTrue(StartupDiagnostics.isVpnInterfaceName("ppp0"))
        assertTrue(!StartupDiagnostics.isVpnInterfaceName("wlan0"))
        assertTrue(!StartupDiagnostics.isVpnInterfaceName("eth0"))

        val errReport = StartupCheckReport(
            listOf(StartupIssue("EXTERNAL_VPN_ACTIVE", StartupIssueSeverity.ERROR, "Conflict", "Other VPN"))
        )
        assertTrue(errReport.hasBlockingErrors)
        assertTrue(errReport.shouldPauseSplash)

        val batteryOnly = StartupCheckReport(
            listOf(StartupIssue("BATTERY_OPTIMIZED", StartupIssueSeverity.WARNING, "Battery", "Optimize"))
        )
        assertTrue(!batteryOnly.hasBlockingErrors)
        assertTrue(!batteryOnly.shouldPauseSplash)
    }
}
