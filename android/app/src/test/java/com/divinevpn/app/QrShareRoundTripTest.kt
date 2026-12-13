package com.divinevpn.app

import com.divinevpn.app.config.SingBoxConfigGenerator
import com.divinevpn.app.data.BackupCodec
import com.divinevpn.app.model.AppSettings
import com.divinevpn.app.model.BypassDomainRule
import com.divinevpn.app.model.ProxyProtocol
import com.divinevpn.app.model.ServerProfile
import com.divinevpn.app.model.SubscriptionGroup
import com.divinevpn.app.parser.QrCodeCodec
import com.divinevpn.app.parser.ShareLinkParser
import com.divinevpn.app.parser.ShareLinkSerializer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class QrShareRoundTripTest {

    @Test
    fun qrEncodeDecodeRgbAndPaddedYuvRoundTrip() {
        val sampleUri = "vless://11111111-1111-1111-1111-111111111111@vpn.example.com:443?type=tcp&security=reality&sni=google.com&pbk=TESTPUBKEY123&sid=ab12#Phone1-Node"
        val size = 256
        val matrix = QrCodeCodec.encodeMatrix(sampleUri, size)

        val rgbPixels = IntArray(size * size)
        val stride = size + 32 // Simulate Android CameraX hardware row padding
        val yData = ByteArray(stride * size)

        for (y in 0 until size) {
            for (x in 0 until size) {
                val black = matrix[x, y]
                rgbPixels[y * size + x] = if (black) 0xFF000000.toInt() else 0xFFFFFFFF.toInt()
                yData[y * stride + x] = if (black) 16 else 235.toByte()
            }
        }

        val decodedRgb = QrCodeCodec.decodeFromRgbPixels(rgbPixels, size, size)
        assertEquals(sampleUri, decodedRgb)

        val decodedYuv = QrCodeCodec.decodeFromYuv(yData, stride, size, size)
        assertEquals(sampleUri, decodedYuv)

        val parsed = ShareLinkParser.parseMany(decodedYuv!!)
        assertEquals(1, parsed.size)
        assertEquals("Phone1-Node", parsed[0].name)
        assertEquals(ProxyProtocol.VLESS, parsed[0].protocol)
        assertEquals("reality", parsed[0].security)
        assertEquals("TESTPUBKEY123", parsed[0].realityPublicKey)
    }

    @Test
    fun serializerProducesScannableShareLinksWhenRawShareLinkBlank() {
        val profiles = listOf(
            ServerProfile(
                name = "VLESS-NoRaw",
                protocol = ProxyProtocol.VLESS,
                server = "edge.example.com",
                port = 443,
                uuid = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
                security = "reality",
                sni = "cdn.example.com",
                realityPublicKey = "PUBKEY999",
                realityShortId = "aa"
            ),
            ServerProfile(
                name = "VMess-NoRaw",
                protocol = ProxyProtocol.VMESS,
                server = "vm.example.com",
                port = 8443,
                uuid = "11111111-2222-3333-4444-555555555555",
                network = "ws",
                path = "/ws",
                security = "tls",
                sni = "vm.example.com"
            ),
            ServerProfile(
                name = "Trojan-NoRaw",
                protocol = ProxyProtocol.TROJAN,
                server = "tr.example.com",
                port = 443,
                password = "secret-password",
                sni = "tr.example.com"
            ),
            ServerProfile(
                name = "SS-NoRaw",
                protocol = ProxyProtocol.SHADOWSOCKS,
                server = "ss.example.com",
                port = 8388,
                method = "aes-256-gcm",
                password = "sspass"
            ),
            ServerProfile(
                name = "HY2-NoRaw",
                protocol = ProxyProtocol.HYSTERIA2,
                server = "hy2.example.com",
                port = 443,
                password = "hypass",
                sni = "hy2.example.com"
            ),
            ServerProfile(
                name = "WG-NoRaw",
                protocol = ProxyProtocol.WIREGUARD,
                server = "wg.example.com",
                port = 51820,
                wgPrivateKey = "PRIV==",
                wgPublicKey = "PUB==",
                wgAddress = "10.0.0.2/32"
            )
        )

        for (orig in profiles) {
            val serialized = ShareLinkSerializer.toShareLink(orig)
            assertTrue("Expected URI for ${orig.name}", serialized.contains("://"))

            val matrix = QrCodeCodec.encodeMatrix(serialized, 240)
            val pixels = IntArray(240 * 240) { i ->
                if (matrix[i % 240, i / 240]) 0xFF000000.toInt() else 0xFFFFFFFF.toInt()
            }
            val qrDecoded = QrCodeCodec.decodeFromRgbPixels(pixels, 240, 240)
            assertEquals(serialized, qrDecoded)

            val reparsed = ShareLinkParser.parseMany(qrDecoded!!)
            assertEquals(1, reparsed.size)
            assertEquals(orig.protocol, reparsed[0].protocol)
            assertEquals(orig.server, reparsed[0].server)
            assertEquals(orig.port, reparsed[0].port)
            assertNotNull(reparsed[0].rawShareLink)
        }
    }

    @Test
    fun appSettingsHotspotSharePersistsInJson() {
        val defaults = AppSettings()
        assertFalse(defaults.enableTlsFragment)

        val original = AppSettings(
            mixedPort = 10888,
            enableTlsFragment = true,
            shareVpnOnHotspot = true,
            bypassDomains = listOf(BypassDomainRule(pattern = "example.ir", includeSubdomains = true)),
            bypassedPackages = setOf("com.example.bank")
        )
        val roundTripped = AppSettings.fromJson(original.toJson())
        assertTrue(roundTripped.shareVpnOnHotspot)
        assertTrue(roundTripped.enableTlsFragment)
        assertEquals(10888, roundTripped.mixedPort)
        assertEquals(1, roundTripped.bypassDomains.size)
        assertTrue(roundTripped.bypassedPackages.contains("com.example.bank"))
    }

    @Test
    fun androidConfigGeneratesPreResolvedHostsAndOptionalTlsFragment() {
        val links = """
            vless://a3276a28-2be5-4d29-a20b-24bdde72e75d@185.79.158.169:9090?encryption=none&security=reality&type=tcp&sni=www.jetbrains.com&fp=chrome&pbk=KcG0J5yvtAz1PesJQhEEOYvwXTByLW3eYDUdNbEgC2k&sid=6479e7998e395eb9#Germany-Reality
            vless://a3276a28-2be5-4d29-a20b-24bdde72e75d@static.224.138.28.2.clients.your-server.de:8443?encryption=none&security=tls&type=tcp&flow=xtls-rprx-vision&sni=static.241.103.99.91.clients.your-server.de&fp=chrome&alpn=h2%2Chttp%2F1.1#Germany-Direct
        """.trimIndent()
        val profiles = ShareLinkParser.parseMany(links)
        assertEquals(2, profiles.size)

        val json = SingBoxConfigGenerator.generate(
            profile = profiles[1],
            settings = AppSettings(autoFailover = true, enableTlsFragment = true),
            failoverBackups = profiles,
            preResolvedHosts = mapOf("static.224.138.28.2.clients.your-server.de" to listOf("2.28.138.224")),
            detectedDirectDns = "5.200.200.200"
        )

        assertTrue(json.contains("\"dns-hosts\""))
        assertTrue(json.contains("\"domain_resolver\": \"dns-hosts\""))
        assertTrue(json.contains("\"fragment\": true"))
        assertTrue(json.contains("\"tcp_fast_open\": false"))
        assertTrue(json.contains("\"5.200.200.200\""))
        assertTrue(json.contains("\"selector\""))
        assertTrue(json.contains("\"node-primary\""))
        assertFalse(json.contains("\"urltest\""))

        val defaultJson = SingBoxConfigGenerator.generate(
            profile = profiles[1],
            settings = AppSettings(autoFailover = true),
            failoverBackups = profiles
        )
        assertFalse(defaultJson.contains("\"fragment\": true"))
    }

    @Test
    fun backupCodecExportsAndRestoresAllState() {
        val settings = AppSettings(
            mixedPort = 10999,
            shareVpnOnHotspot = true,
            bypassDomains = listOf(BypassDomainRule(pattern = "bank.ir", includeSubdomains = true)),
            bypassedPackages = setOf("com.bank.app")
        )
        val profiles = listOf(
            ServerProfile(
                id = "srv1",
                name = "Germany-Node",
                protocol = ProxyProtocol.VLESS,
                server = "185.79.158.169",
                port = 9090,
                uuid = "a3276a28-2be5-4d29-a20b-24bdde72e75d",
                security = "reality",
                sni = "www.jetbrains.com"
            )
        )
        val subs = listOf(
            SubscriptionGroup(id = "sub1", name = "MainSub", url = "https://example.com/sub")
        )

        val json = BackupCodec.exportJson(settings, profiles, subs)
        val restored = BackupCodec.importJson(json)
        assertNotNull(restored)
        assertEquals(10999, restored!!.settings.mixedPort)
        assertTrue(restored.settings.shareVpnOnHotspot)
        assertEquals(1, restored.settings.bypassDomains.size)
        assertTrue(restored.settings.bypassedPackages.contains("com.bank.app"))
        assertEquals(1, restored.profiles.size)
        assertEquals("Germany-Node", restored.profiles[0].name)
        assertEquals(1, restored.subscriptions.size)
        assertEquals("MainSub", restored.subscriptions[0].name)
    }
}
