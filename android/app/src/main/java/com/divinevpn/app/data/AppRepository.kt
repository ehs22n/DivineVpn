package com.divinevpn.app.data

import android.content.Context
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import com.divinevpn.app.model.AppSettings
import com.divinevpn.app.model.ServerProfile
import com.divinevpn.app.model.SubscriptionGroup
import com.divinevpn.app.parser.ShareLinkParser
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Socket
import java.net.URL
import java.net.URLDecoder

data class InstalledAppInfo(
    val packageName: String,
    val label: String,
    val isSystem: Boolean
)

data class SubscriptionResult(
    val group: SubscriptionGroup,
    val profiles: List<ServerProfile>
)

class AppRepository(private val context: Context) {

    private val db = DivineVpnDatabase(context)

    fun ensureMigrated() {
        db.migrateFromPrefsIfNeeded(context)
    }

    fun loadSettings(): AppSettings = db.loadSettings()

    fun saveSettings(s: AppSettings) = db.saveSettings(s)

    fun loadProfiles(): List<ServerProfile> = db.loadProfiles()

    fun saveProfiles(list: List<ServerProfile>) = db.saveProfiles(list)

    fun loadSubscriptions(): List<SubscriptionGroup> = db.loadSubscriptions()

    fun saveSubscriptions(list: List<SubscriptionGroup>) = db.saveSubscriptions(list)

    suspend fun fetchSubscription(url: String, customName: String? = null, existingId: String? = null): SubscriptionResult =
        withContext(Dispatchers.IO) {
            val cleanUrl = url.trim()
            val parsedUrl = URL(cleanUrl)
            val conn = try {
                openSubscriptionConnection(cleanUrl, hostHeader = null).also {
                    val c = it.responseCode
                    if (c !in 200..299) throw IllegalStateException("HTTP $c")
                }
            } catch (primaryEx: Exception) {
                if (!parsedUrl.protocol.equals("https", true)) throw primaryEx
                val ip = runCatching {
                    java.net.InetAddress.getAllByName(parsedUrl.host)
                        .firstOrNull { it is Inet4Address }?.hostAddress
                        ?: java.net.InetAddress.getByName(parsedUrl.host).hostAddress
                }.getOrNull() ?: throw primaryEx
                if (ip == parsedUrl.host) throw primaryEx
                val ipUrl = URL(parsedUrl.protocol, ip, parsedUrl.port, parsedUrl.file).toString()
                openSubscriptionConnection(ipUrl, hostHeader = null).also {
                    val c = it.responseCode
                    if (c !in 200..299) throw IllegalStateException("HTTP $c")
                }
            }
            val body = conn.inputStream.bufferedReader().readText()

            val headerTitle = conn.getHeaderField("profile-title")?.let { raw ->
                if (raw.startsWith("base64:", true)) {
                    ShareLinkParser.tryDecodeBase64(raw.substring(7)) ?: raw
                } else {
                    runCatching { URLDecoder.decode(raw, "UTF-8") }.getOrDefault(raw)
                }
            }
            val userInfo = conn.getHeaderField("subscription-userinfo") ?: ""
            val groupId = existingId ?: java.util.UUID.randomUUID().toString().replace("-", "")
            val group = SubscriptionGroup(
                id = groupId,
                name = customName?.takeIf { it.isNotBlank() } ?: headerTitle ?: parsedUrl.host,
                url = cleanUrl,
                lastUpdatedMs = System.currentTimeMillis(),
                uploadBytes = parseInfo(userInfo, "upload"),
                downloadBytes = parseInfo(userInfo, "download"),
                totalBytes = parseInfo(userInfo, "total")
            )
            val parsed = ShareLinkParser.parseMany(body, groupId)
            SubscriptionResult(group, parsed)
        }

    private fun openSubscriptionConnection(targetUrl: String, hostHeader: String?): HttpURLConnection =
        (URL(targetUrl).openConnection() as HttpURLConnection).apply {
            connectTimeout = 15000
            readTimeout = 20000
            setRequestProperty("User-Agent", "sing-box/1.14.7 DivineVpn-Android/1.0")
            if (!hostHeader.isNullOrBlank()) {
                setRequestProperty("Host", hostHeader)
            }
        }

    suspend fun tcpPing(host: String, port: Int, timeoutMs: Int = 3000): Int = withContext(Dispatchers.IO) {
        if (host.isBlank() || port <= 0) return@withContext -1
        try {
            val start = System.currentTimeMillis()
            Socket().use { s ->
                s.connect(InetSocketAddress(host, port), timeoutMs)
            }
            (System.currentTimeMillis() - start).coerceAtLeast(1L).toInt()
        } catch (_: Exception) {
            -1
        }
    }

    suspend fun pingAll(profiles: List<ServerProfile>): Map<String, Int> = coroutineScope {
        profiles.map { p ->
            async { p.id to tcpPing(p.server, p.port) }
        }.awaitAll().toMap()
    }

    suspend fun testClashDelay(clashPort: Int): Int = withContext(Dispatchers.IO) {
        var conn: HttpURLConnection? = null
        try {
            conn = (URL("http://127.0.0.1:$clashPort/proxies/proxy/delay?timeout=5000&url=http://connectivitycheck.gstatic.com/generate_204").openConnection() as HttpURLConnection).apply {
                connectTimeout = 4000
                readTimeout = 6000
            }
            if (conn.responseCode == 200) {
                JSONObject(conn.inputStream.bufferedReader().readText()).optInt("delay", -1)
            } else -1
        } catch (_: Exception) {
            -1
        } finally {
            runCatching { conn?.disconnect() }
        }
    }

    suspend fun testSocksDelay(socksPort: Int, timeoutMs: Int = 5000): Int = withContext(Dispatchers.IO) {
        if (socksPort <= 0) return@withContext -1
        var conn: HttpURLConnection? = null
        try {
            val start = System.currentTimeMillis()
            val proxy = java.net.Proxy(java.net.Proxy.Type.SOCKS, InetSocketAddress("127.0.0.1", socksPort))
            conn = (URL("http://connectivitycheck.gstatic.com/generate_204").openConnection(proxy) as HttpURLConnection).apply {
                connectTimeout = timeoutMs.coerceAtLeast(1500)
                readTimeout = timeoutMs.coerceAtLeast(1500)
            }
            if (conn.responseCode == 204 || conn.responseCode == 200) {
                (System.currentTimeMillis() - start).coerceAtLeast(1L).toInt()
            } else -1
        } catch (_: Exception) {
            -1
        } finally {
            runCatching { conn?.disconnect() }
        }
    }

    fun detectShareIps(): List<String> {
        val candidates = mutableListOf<Pair<Int, String>>()
        runCatching {
            val ifaces = NetworkInterface.getNetworkInterfaces() ?: return emptyList()
            while (ifaces.hasMoreElements()) {
                val iface = ifaces.nextElement()
                if (!iface.isUp || iface.isLoopback) continue
                val n = iface.name.lowercase()
                if (n.startsWith("tun") || n.startsWith("dummy") || n.startsWith("rmnet") || n.startsWith("ccmni")) {
                    continue
                }
                val addrs = iface.inetAddresses
                while (addrs.hasMoreElements()) {
                    val addr = addrs.nextElement()
                    if (addr is Inet4Address && !addr.isLoopbackAddress && !addr.isLinkLocalAddress) {
                        val ip = addr.hostAddress ?: continue
                        val priority = when {
                            n.startsWith("ap") || n.startsWith("swlan") || n.startsWith("softap") -> 0
                            ip.startsWith("192.168.43.") || ip.startsWith("192.168.49.") -> 1
                            n.startsWith("rndis") || n.startsWith("usb") -> 2
                            n.startsWith("wlan") || n.startsWith("eth") -> 3
                            else -> 4
                        }
                        candidates.add(priority to ip)
                    }
                }
            }
        }
        return candidates
            .sortedBy { it.first }
            .map { it.second }
            .distinct()
    }

    suspend fun loadInstalledApps(): List<InstalledAppInfo> = withContext(Dispatchers.IO) {
        val pm = context.packageManager
        val apps = if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.TIRAMISU) {
            pm.getInstalledApplications(PackageManager.ApplicationInfoFlags.of(0L))
        } else {
            @Suppress("DEPRECATION")
            pm.getInstalledApplications(0)
        }
        apps.filter { it.packageName != context.packageName }
            .map { info ->
                InstalledAppInfo(
                    packageName = info.packageName,
                    label = pm.getApplicationLabel(info).toString(),
                    isSystem = (info.flags and ApplicationInfo.FLAG_SYSTEM) != 0
                )
            }
            .sortedWith(compareBy<InstalledAppInfo> { it.isSystem }.thenBy { it.label.lowercase() })
    }

    private fun parseInfo(raw: String, key: String): Long? {
        for (part in raw.split(";")) {
            val eq = part.indexOf('=')
            if (eq > 0 && part.substring(0, eq).trim().equals(key, true)) {
                return part.substring(eq + 1).trim().toLongOrNull()
            }
        }
        return null
    }
}
