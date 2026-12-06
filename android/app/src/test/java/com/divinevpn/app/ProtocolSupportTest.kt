package com.divinevpn.app

import com.divinevpn.app.config.SingBoxConfigGenerator
import com.divinevpn.app.model.AppSettings
import com.divinevpn.app.model.ProxyProtocol
import com.divinevpn.app.parser.ShareLinkParser
import com.divinevpn.app.parser.ShareLinkSerializer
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
}
