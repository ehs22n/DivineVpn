package com.divinevpn.app

import com.divinevpn.app.config.SingBoxConfigGenerator
import com.divinevpn.app.model.AppSettings
import com.divinevpn.app.model.ProxyProtocol
import com.divinevpn.app.parser.DivineCodec
import com.divinevpn.app.parser.ShareLinkParser
import com.divinevpn.app.parser.ShareLinkSerializer
import com.divinevpn.app.vpn.StartupCheckReport
import com.divinevpn.app.vpn.StartupDiagnostics
import com.divinevpn.app.vpn.StartupIssue
import com.divinevpn.app.vpn.StartupIssueSeverity
import org.json.JSONObject
import org.junit.Assert.assertEquals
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
    fun divinePayloadEncryptsDecryptsAndRejectsTampering() {
        val raw = """
            vless://11111111-2222-3333-4444-555555555555@vpn.example.com:443?flow=xtls-rprx-vision&security=reality&sni=cdn.jsdelivr.net&fp=chrome&pbk=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&sid=abcd#Reality-Node
            vless://11111111-2222-3333-4444-555555555555@cdn.example.com:443?type=ws&path=/ws&host=cdn.example.com&security=tls&sni=cdn.example.com#WS-CDN
        """.trimIndent()

        val encrypted = DivineCodec.encrypt(raw)
        assertTrue(encrypted.startsWith(DivineCodec.PREFIX))
        assertTrue(!encrypted.contains("vless://", ignoreCase = true))

        val parsed = ShareLinkParser.parseMany(encrypted, "sub-1")
        assertEquals(2, parsed.size)
        assertEquals("Reality-Node", parsed[0].name)
        assertEquals("WS-CDN", parsed[1].name)
        assertTrue(parsed.all { it.rawShareLink.startsWith(DivineCodec.PREFIX) })

        val tampered = encrypted.dropLast(4) + if (encrypted.endsWith("AAAA")) "BBBB" else "AAAA"
        assertEquals(null, DivineCodec.tryDecrypt(tampered))
        assertTrue(ShareLinkParser.parseMany(tampered).isEmpty())
    }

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
