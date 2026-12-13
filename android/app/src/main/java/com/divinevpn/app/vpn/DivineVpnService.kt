package com.divinevpn.app.vpn

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.VpnService
import android.os.Build
import android.os.ParcelFileDescriptor
import android.os.PowerManager
import androidx.core.app.NotificationCompat
import com.divinevpn.app.MainActivity
import com.divinevpn.app.R
import com.divinevpn.app.config.SingBoxConfigGenerator
import com.divinevpn.app.config.XrayConfigGenerator
import com.divinevpn.app.model.CoreEngine
import com.divinevpn.app.data.AppRepository
import com.divinevpn.app.model.ProxyProtocol
import com.divinevpn.app.model.VpnStatus
import hev.htproxy.TProxyService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.cancel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.Inet4Address
import java.net.InetAddress
import java.net.URL

class DivineVpnService : VpnService() {

    companion object {
        const val ACTION_START = "com.divinevpn.app.START_VPN"
        const val ACTION_STOP = "com.divinevpn.app.STOP_VPN"
        const val ACTION_RELOAD = "com.divinevpn.app.RELOAD_VPN"
        private const val CHANNEL_ID = "DivineVpn_tunnel"
        private const val NOTIF_ID = 1001
        private const val VPN_MTU = 8500
    }

    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val lifecycleMutex = Mutex()
    private var tunInterface: ParcelFileDescriptor? = null
    private var singBoxProcess: Process? = null
    private var monitorJob: Job? = null
    private var reconnectJob: Job? = null
    private var wakeLock: PowerManager.WakeLock? = null
    private var networkCallback: ConnectivityManager.NetworkCallback? = null

    @Volatile
    private var userRequestedStop = false
    @Volatile
    private var activeEngine: CoreEngine = CoreEngine.SING_BOX
    @Volatile
    private var activeClashPort: Int = 19090
    @Volatile
    private var activeMixedPort: Int = 10808
    @Volatile
    private var activeAutoReconnect: Boolean = true
    private var reconnectCount = 0
    private var startedAtMs = 0L

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        return when (intent?.action) {
            ACTION_STOP -> {
                userRequestedStop = true
                reconnectJob?.cancel()
                reconnectJob = null
                serviceScope.launch {
                    lifecycleMutex.withLock { stopTunnelLocked() }
                    stopSelf()
                }
                START_NOT_STICKY
            }
            ACTION_RELOAD -> {
                userRequestedStop = false
                reconnectJob?.cancel()
                reconnectJob = null
                launchStartTunnel(isReconnect = true)
                START_STICKY
            }
            else -> {
                userRequestedStop = false
                reconnectJob?.cancel()
                reconnectJob = null
                reconnectCount = 0
                VpnRuntimeState.setReconnectCount(0)
                launchStartTunnel(isReconnect = false)
                START_STICKY
            }
        }
    }

    private fun launchStartTunnel(isReconnect: Boolean) {
        val repo = AppRepository(applicationContext)
        val settings = repo.loadSettings()
        val profiles = repo.loadProfiles()
        val profile = profiles.firstOrNull { it.id == settings.selectedProfileId } ?: profiles.firstOrNull()

        if (profile == null) {
            VpnRuntimeState.setError("Select or import a server configuration first.")
            VpnRuntimeState.setStatus(VpnStatus.DISCONNECTED)
            stopSelf()
            return
        }

        createNotificationChannel()
        startForeground(
            NOTIF_ID,
            buildNotification(if (isReconnect) "Reconnecting: ${profile.name}…" else "Connecting: ${profile.name}…")
        )

        serviceScope.launch {
            lifecycleMutex.withLock {
                if (userRequestedStop) return@withLock
                startTunnelLocked(isReconnect, repo)
            }
        }
    }

    private suspend fun startTunnelLocked(isReconnect: Boolean, repo: AppRepository) {
        var settings = repo.loadSettings()
        val keepTunForKillSwitch = isReconnect && settings.killSwitch && tunInterface != null
        teardownActiveProcessesOnly(keepTunForKillSwitch = keepTunForKillSwitch)
        VpnRuntimeState.setError(null)

        val profiles = repo.loadProfiles()
        val profile = profiles.firstOrNull { it.id == settings.selectedProfileId } ?: profiles.firstOrNull()
        if (profile == null) {
            VpnRuntimeState.setError("No server selected.")
            stopTunnelLocked()
            stopSelf()
            return
        }

        if (settings.engine == CoreEngine.XRAY && !XrayConfigGenerator.isSupported(profile)) {
            settings = settings.copy(engine = CoreEngine.SING_BOX)
            repo.saveSettings(settings)
            VpnRuntimeState.appendLog("[ENGINE] Switched to sing-box (${profile.protocolBadge} is not supported by Xray-core).")
        }

        val port = settings.mixedPort.takeIf { it > 0 } ?: 10808
        activeEngine = settings.engine
        activeClashPort = settings.clashApiPort
        activeMixedPort = port
        activeAutoReconnect = settings.autoReconnect

        VpnRuntimeState.setStatus(
            if (isReconnect) VpnStatus.RECONNECTING else VpnStatus.CONNECTING,
            profile.name,
            profile.id
        )

        acquireWakeLock()
        registerNetworkCallback()

        try {
            val useXray = settings.engine == CoreEngine.XRAY
            val exeName = if (useXray) "libxray.so" else "libsing-box.so"
            val coreExe = File(applicationInfo.nativeLibraryDir, exeName)
            if (!coreExe.exists()) {
                throw IllegalStateException(
                    if (useXray) "$exeName missing in ${applicationInfo.nativeLibraryDir} (Xray supports arm64-v8a / x86_64; switch to sing-box on 32-bit ARM)."
                    else "$exeName missing in ${applicationInfo.nativeLibraryDir}"
                )
            }
            coreExe.setExecutable(true, true)

            val backups = selectDiverseBackups(profile, profiles, settings.autoFailover)
            val preResolvedHosts = resolveServerHosts(listOf(profile) + backups)
            val detectedDirectDns = findPhysicalDirectDns()

            val configFile = File(filesDir, if (useXray) "xray.json" else "sing-box.json")
            val configJson = if (useXray) {
                XrayConfigGenerator.generate(
                    profile = profile,
                    settings = settings,
                    preResolvedHosts = preResolvedHosts,
                    detectedDirectDns = detectedDirectDns
                )
            } else {
                SingBoxConfigGenerator.generate(
                    profile = profile,
                    settings = settings,
                    failoverBackups = backups,
                    preResolvedHosts = preResolvedHosts,
                    detectedDirectDns = detectedDirectDns
                )
            }
            configFile.writeText(configJson, Charsets.UTF_8)
            VpnRuntimeState.setConfigJson(configJson)

            val pb = ProcessBuilder(coreExe.absolutePath, "run", "-c", configFile.absolutePath)
            pb.redirectErrorStream(true)
            val proc = pb.start()
            singBoxProcess = proc

            serviceScope.launch {
                runCatching {
                    proc.inputStream.bufferedReader().useLines { lines ->
                        lines.forEach { line -> VpnRuntimeState.appendLog(line) }
                    }
                }
            }

            delay(450)
            if (!isProcessAlive(proc)) {
                throw IllegalStateException("${settings.engine.displayName} core exited unexpectedly. Inspect logs.")
            }

            val builder = Builder()
                .setSession("DivineVpn")
                .setMtu(VPN_MTU)
                .addAddress("172.19.0.1", 30)
                .addRoute("0.0.0.0", 0)
                .addDnsServer("1.1.1.1")
                .addDnsServer("8.8.8.8")
                .addDisallowedApplication(packageName)

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                builder.setMetered(false)
            }

            for (bypassPkg in settings.bypassedPackages) {
                if (bypassPkg != packageName) {
                    runCatching { builder.addDisallowedApplication(bypassPkg) }
                }
            }

            val previousTun = tunInterface
            val pfd = builder.establish() ?: throw IllegalStateException("VPN permission not granted.")
            tunInterface = pfd
            if (previousTun != null && previousTun !== pfd) {
                runCatching { previousTun.close() }
            }

            // Bind VPN to active underlying non-VPN network when available
            bindActivePhysicalNetwork()

            val tproxyCfg = File(filesDir, "tproxy.yml")
            tproxyCfg.writeText(
                """
                tunnel:
                  mtu: $VPN_MTU
                socks5:
                  port: $port
                  address: 127.0.0.1
                  udp: 'udp'
                misc:
                  task-stack-size: 81920
                  connect-timeout: 10000
                  read-write-timeout: 300000
                """.trimIndent(),
                Charsets.UTF_8
            )

            if (!TProxyService.TProxyStartService(tproxyCfg.absolutePath, pfd.fd)) {
                throw IllegalStateException("TProxyStartService failed to attach TUN fd.")
            }

            startedAtMs = System.currentTimeMillis()
            VpnRuntimeState.setStatus(VpnStatus.CONNECTED, profile.name, profile.id)
            if (settings.shareVpnOnHotspot) {
                val hotspotHint = if (useXray) "SOCKS5 :$port · HTTP :${port + 1}" else "HTTP + SOCKS5 :$port"
                VpnRuntimeState.appendLog("[DivineVpn] Connected (${profile.name}) — Hotspot / LAN VPN Share listening on 0.0.0.0 ($hotspotHint).")
                updateNotification("Connected: ${profile.name} · Hotspot :$port")
            } else {
                VpnRuntimeState.appendLog("[DivineVpn] Connected (${profile.name}) — resilient DNS + 5m socket keepalive active.")
                updateNotification("Connected: ${profile.name}")
            }

            startWatchdogAndMonitoring(
                engine = settings.engine,
                mixedPort = port,
                clashPort = settings.clashApiPort,
                autoReconnect = settings.autoReconnect,
                autoFailover = settings.autoFailover,
                killSwitch = settings.killSwitch,
                activeProfileId = profile.id
            )
        } catch (e: Exception) {
            VpnRuntimeState.appendLog("[ERROR] ${e.message}")
            if (!userRequestedStop && settings.autoReconnect && reconnectCount < 6) {
                scheduleAutoReconnect("Startup error: ${e.message}")
            } else if (!userRequestedStop && settings.killSwitch) {
                engageKillSwitchHoldLocked("Startup failed: ${e.message}")
            } else {
                VpnRuntimeState.setError(e.message)
                stopTunnelLocked()
                stopSelf()
            }
        }
    }

    private fun startWatchdogAndMonitoring(
        engine: CoreEngine,
        mixedPort: Int,
        clashPort: Int,
        autoReconnect: Boolean,
        autoFailover: Boolean,
        killSwitch: Boolean,
        activeProfileId: String
    ) {
        monitorJob?.cancel()
        monitorJob = serviceScope.launch {
            var prevTx = 0L
            var prevRx = 0L
            var ticks = 0
            var consecutiveProbeFails = 0

            suspend fun probeDelay(): Int =
                if (engine == CoreEngine.XRAY) querySocksDelay(mixedPort)
                else queryClashDelay(clashPort)

            delay(1500)
            var initDelay = probeDelay()
            if (initDelay <= 0) {
                delay(1200)
                if (!userRequestedStop && isActive) {
                    initDelay = probeDelay()
                }
            }
            if (initDelay > 0) {
                VpnRuntimeState.setDelay(initDelay)
            } else if (!userRequestedStop && autoReconnect && autoFailover) {
                VpnRuntimeState.appendLog("[WATCHDOG] Active pool unresponsive on current network; probing all servers for fastest node…")
                rotateToFastestReachableProfile(activeProfileId)
                scheduleAutoReconnect("Primary unreachable on current network")
                return@launch
            }

            while (isActive && !userRequestedStop) {
                val proc = singBoxProcess
                if (proc == null || !isProcessAlive(proc)) {
                    VpnRuntimeState.appendLog("[WATCHDOG] ${engine.displayName} process stopped unexpectedly.")
                    if (autoReconnect) {
                        scheduleAutoReconnect("Core exited unexpectedly")
                    } else if (killSwitch) {
                        lifecycleMutex.withLock {
                            engageKillSwitchHoldLocked("Core exited unexpectedly")
                        }
                    } else {
                        lifecycleMutex.withLock { stopTunnelLocked() }
                        stopSelf()
                    }
                    return@launch
                }

                val stats = runCatching { TProxyService.TProxyGetStats() }.getOrNull()
                if (stats != null && stats.size >= 4) {
                    val txBytes = stats[1]
                    val rxBytes = stats[3]
                    val upBps = if (prevTx > 0) (txBytes - prevTx).coerceAtLeast(0L) else 0L
                    val downBps = if (prevRx > 0) (rxBytes - prevRx).coerceAtLeast(0L) else 0L
                    prevTx = txBytes
                    prevRx = rxBytes
                    val elapsedSec = ((System.currentTimeMillis() - startedAtMs) / 1000L).coerceAtLeast(0L)
                    VpnRuntimeState.setTraffic(downBps, upBps, txBytes + rxBytes, elapsedSec)
                }

                ticks++
                if (ticks % 12 == 0) {
                    var probe = probeDelay()
                    if (probe <= 0) {
                        delay(1200)
                        if (userRequestedStop || !isActive) return@launch
                        probe = probeDelay()
                    }

                    if (probe > 0) {
                        consecutiveProbeFails = 0
                        VpnRuntimeState.setDelay(probe)
                    } else {
                        consecutiveProbeFails++
                        VpnRuntimeState.appendLog("[WATCHDOG] Health check failed ($consecutiveProbeFails/2); flushing stale sockets…")
                        if (engine == CoreEngine.SING_BOX) flushClashConnections(clashPort)
                        if (consecutiveProbeFails >= 2 && autoReconnect) {
                            if (reconnectCount >= 2 && autoFailover) {
                                rotateBackupProfile()
                            }
                            scheduleAutoReconnect("Tunnel stalled")
                            return@launch
                        }
                    }
                }
                delay(1000)
            }
        }
    }

    private fun scheduleAutoReconnect(reason: String) {
        if (userRequestedStop) return
        reconnectCount++
        VpnRuntimeState.setReconnectCount(reconnectCount)
        val backoffMs = (1000L shl (reconnectCount - 1).coerceAtMost(3)).coerceAtMost(10000L)
        VpnRuntimeState.appendLog("[WATCHDOG] Reconnecting in ${backoffMs}ms ($reason)…")
        reconnectJob?.cancel()
        reconnectJob = serviceScope.launch {
            delay(backoffMs)
            if (!userRequestedStop) {
                lifecycleMutex.withLock {
                    if (!userRequestedStop) {
                        startTunnelLocked(isReconnect = true, AppRepository(applicationContext))
                    }
                }
            }
        }
    }

    private fun rotateBackupProfile() {
        val repo = AppRepository(applicationContext)
        val settings = repo.loadSettings()
        val profiles = repo.loadProfiles()
        val next = profiles
            .filter { it.id != settings.selectedProfileId }
            .sortedBy { val ms = it.latencyMs ?: -1; if (ms > 0) ms else if (it.latencyMs == null) Int.MAX_VALUE - 1 else Int.MAX_VALUE }
            .firstOrNull() ?: return
        repo.saveSettings(settings.copy(selectedProfileId = next.id))
        VpnRuntimeState.notifyFailover(next.name, next.id)
        VpnRuntimeState.appendLog("[WATCHDOG] Failover switched to ${next.name}")
    }

    private suspend fun rotateToFastestReachableProfile(failedId: String) {
        val repo = AppRepository(applicationContext)
        val settings = repo.loadSettings()
        val profiles = repo.loadProfiles()
        if (profiles.size <= 1) return

        val latencyMap = repo.pingAll(profiles)
        val updated = profiles.map { it.copy(latencyMs = latencyMap[it.id]) }
        repo.saveProfiles(updated)

        val fastest = updated
            .filter { it.id != failedId && (it.latencyMs ?: -1) > 0 }
            .minByOrNull { it.latencyMs!! }
            ?: updated.firstOrNull { it.id != failedId }
            ?: return

        repo.saveSettings(settings.copy(selectedProfileId = fastest.id))
        VpnRuntimeState.notifyFailover(fastest.name, fastest.id)
        VpnRuntimeState.appendLog("[WATCHDOG] Selected fastest reachable node: ${fastest.name} (${fastest.latencyMs} ms)")
    }

    private fun findPhysicalNetwork(): Network? {
        val cm = getSystemService(ConnectivityManager::class.java) ?: return null
        val active = cm.activeNetwork
        if (active != null) {
            val caps = cm.getNetworkCapabilities(active)
            if (caps != null && !caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) {
                return active
            }
        }
        return cm.allNetworks.firstOrNull { net ->
            val caps = cm.getNetworkCapabilities(net)
            caps != null &&
                caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
                !caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
        }
    }

    private fun findPhysicalDirectDns(): String? {
        val cm = getSystemService(ConnectivityManager::class.java) ?: return null
        val net = findPhysicalNetwork() ?: return null
        val lp = cm.getLinkProperties(net) ?: return null
        val ip4 = lp.dnsServers
            .firstOrNull { it is Inet4Address && !it.isLoopbackAddress && !it.isLinkLocalAddress }
            ?.hostAddress
        if (!ip4.isNullOrBlank()) return ip4
        return "223.5.5.5"
    }

    private suspend fun resolveServerHosts(profiles: List<com.divinevpn.app.model.ServerProfile>): Map<String, List<String>> =
        coroutineScope {
            val net = findPhysicalNetwork()
            val v4Regex = Regex("^\\d{1,3}(\\.\\d{1,3}){3}$")
            val hosts = profiles
                .map { it.server.trim() }
                .filter { it.isNotBlank() && !v4Regex.matches(it) && !it.contains(':') }
                .distinct()
            if (hosts.isEmpty()) return@coroutineScope emptyMap()

            hosts.map { host ->
                async(Dispatchers.IO) {
                    val ips = withTimeoutOrNull(1800L) {
                        runCatching {
                            val addrs = if (net != null) net.getAllByName(host) else InetAddress.getAllByName(host)
                            val ipv4 = addrs.filterIsInstance<Inet4Address>()
                                .filter { !it.isLoopbackAddress }
                                .mapNotNull { it.hostAddress }
                                .distinct()
                            ipv4.ifEmpty {
                                addrs.filter { !it.isLoopbackAddress }.mapNotNull { it.hostAddress }.distinct()
                            }
                        }.getOrDefault(emptyList())
                    }.orEmpty()
                    host to ips
                }
            }.awaitAll().filter { it.second.isNotEmpty() }.toMap()
        }

    private fun bindActivePhysicalNetwork() {
        val net = findPhysicalNetwork() ?: return
        runCatching { setUnderlyingNetworks(arrayOf(net)) }
    }

    private fun registerNetworkCallback() {
        if (networkCallback != null) return
        val cm = getSystemService(ConnectivityManager::class.java) ?: return
        val req = NetworkRequest.Builder()
            .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
            .build()
        val cb = object : ConnectivityManager.NetworkCallback() {
            private var lastSwitchMs = 0L
            override fun onAvailable(network: Network) {
                runCatching { setUnderlyingNetworks(arrayOf(network)) }
                val now = System.currentTimeMillis()
                if (!userRequestedStop && VpnRuntimeState.status.value == VpnStatus.CONNECTED && now - lastSwitchMs > 3000) {
                    lastSwitchMs = now
                    VpnRuntimeState.appendLog("[WATCHDOG] Network handoff detected; refreshing underlying sockets…")
                    serviceScope.launch {
                        val engine = activeEngine
                        val clashPort = activeClashPort
                        val mixedPort = activeMixedPort
                        val autoReconnect = activeAutoReconnect
                        if (engine == CoreEngine.SING_BOX) {
                            flushClashConnections(clashPort)
                        }
                        delay(1000)
                        if (!userRequestedStop && VpnRuntimeState.status.value == VpnStatus.CONNECTED) {
                            val d = if (engine == CoreEngine.XRAY) {
                                querySocksDelay(mixedPort)
                            } else {
                                queryClashDelay(clashPort)
                            }
                            if (d > 0) {
                                VpnRuntimeState.setDelay(d)
                                VpnRuntimeState.appendLog("[WATCHDOG] Network handoff healthy ($d ms).")
                            } else if (autoReconnect) {
                                scheduleAutoReconnect("Network switch recovery")
                            }
                        }
                    }
                }
            }

            override fun onLost(network: Network) {
                if (!userRequestedStop && VpnRuntimeState.status.value == VpnStatus.CONNECTED) {
                    VpnRuntimeState.appendLog("[WATCHDOG] Active network lost; awaiting fallback interface…")
                }
            }
        }
        runCatching {
            cm.registerNetworkCallback(req, cb)
            networkCallback = cb
        }
    }

    private fun unregisterNetworkCallback() {
        val cb = networkCallback ?: return
        networkCallback = null
        val cm = getSystemService(ConnectivityManager::class.java)
        runCatching { cm?.unregisterNetworkCallback(cb) }
    }

    private fun acquireWakeLock() {
        if (wakeLock?.isHeld == true) return
        val pm = getSystemService(PowerManager::class.java) ?: return
        wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "DivineVpn::TunnelLock").apply {
            setReferenceCounted(false)
            acquire(12 * 60 * 60 * 1000L)
        }
    }

    private fun releaseWakeLock() {
        runCatching {
            if (wakeLock?.isHeld == true) wakeLock?.release()
        }
        wakeLock = null
    }

    private fun flushClashConnections(clashPort: Int) {
        runCatching {
            val conn = (URL("http://127.0.0.1:$clashPort/connections").openConnection() as HttpURLConnection).apply {
                requestMethod = "DELETE"
                connectTimeout = 2000
                readTimeout = 2000
            }
            conn.responseCode
            conn.disconnect()
        }
    }

    private fun querySocksDelay(socksPort: Int): Int = runCatching {
        val start = System.currentTimeMillis()
        val proxy = java.net.Proxy(java.net.Proxy.Type.SOCKS, java.net.InetSocketAddress("127.0.0.1", socksPort))
        val conn = (URL("http://connectivitycheck.gstatic.com/generate_204").openConnection(proxy) as HttpURLConnection).apply {
            connectTimeout = 4000
            readTimeout = 5000
        }
        try {
            if (conn.responseCode == 204 || conn.responseCode == 200) {
                (System.currentTimeMillis() - start).coerceAtLeast(1L).toInt()
            } else -1
        } finally {
            conn.disconnect()
        }
    }.getOrDefault(-1)

    private fun queryClashDelay(clashPort: Int): Int {
        var conn: HttpURLConnection? = null
        return try {
            conn = (URL("http://127.0.0.1:$clashPort/proxies/proxy/delay?timeout=5000&url=http://connectivitycheck.gstatic.com/generate_204").openConnection() as HttpURLConnection).apply {
                connectTimeout = 3500
                readTimeout = 5500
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

    private fun engageKillSwitchHoldLocked(reason: String) {
        teardownActiveProcessesOnly(keepTunForKillSwitch = true)
        VpnRuntimeState.setTraffic(0L, 0L, 0L, 0L)
        VpnRuntimeState.setDelay(null)
        VpnRuntimeState.setStatus(VpnStatus.RECONNECTING)
        VpnRuntimeState.setError("Kill Switch active ($reason) — internet blocked. Tap Disconnect to restore.")
        VpnRuntimeState.appendLog("[KILL SWITCH] Internet blocked ($reason). Waiting for explicit Disconnect.")
        updateNotification("Kill Switch Active — Internet blocked")
    }

    private fun teardownActiveProcessesOnly(keepTunForKillSwitch: Boolean = false) {
        monitorJob?.cancel()
        monitorJob = null
        runCatching {
            if (TProxyService.TProxyIsRunning()) TProxyService.TProxyStopService()
        }
        runCatching { singBoxProcess?.destroy() }
        singBoxProcess = null
        if (!keepTunForKillSwitch) {
            runCatching { tunInterface?.close() }
            tunInterface = null
        }
    }

    private fun stopTunnelLocked() {
        teardownActiveProcessesOnly()
        unregisterNetworkCallback()
        releaseWakeLock()

        VpnRuntimeState.setTraffic(0L, 0L, 0L, 0L)
        VpnRuntimeState.setDelay(null)
        VpnRuntimeState.setStatus(VpnStatus.DISCONNECTED, "", null)
        stopForeground(STOP_FOREGROUND_REMOVE)
    }

    private fun isProcessAlive(p: Process): Boolean {
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            p.isAlive
        } else {
            try {
                p.exitValue()
                false
            } catch (_: IllegalThreadStateException) {
                true
            }
        }
    }

    private fun selectDiverseBackups(
        primary: com.divinevpn.app.model.ServerProfile,
        all: List<com.divinevpn.app.model.ServerProfile>,
        enabled: Boolean
    ): List<com.divinevpn.app.model.ServerProfile> {
        if (!enabled) return emptyList()
        val candidates = all
            .filter { it.id != primary.id && !it.protocol.isEndpointProtocol() }
            .sortedBy { val ms = it.latencyMs ?: -1; if (ms > 0) ms else if (it.latencyMs == null) Int.MAX_VALUE - 1 else Int.MAX_VALUE }
        val picked = mutableListOf<com.divinevpn.app.model.ServerProfile>()
        for (group in candidates.groupBy { it.protocolBadge to it.port }.values) {
            picked.add(group.first())
            if (picked.size >= 15) return picked
        }
        for (c in candidates) {
            if (picked.none { it.id == c.id }) picked.add(c)
            if (picked.size >= 15) break
        }
        return picked
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val mgr = getSystemService(NotificationManager::class.java)
            if (mgr.getNotificationChannel(CHANNEL_ID) == null) {
                mgr.createNotificationChannel(NotificationChannel(CHANNEL_ID, "DivineVpn Tunnel", NotificationManager.IMPORTANCE_LOW))
            }
        }
    }

    private fun updateNotification(text: String) {
        val mgr = getSystemService(NotificationManager::class.java)
        mgr.notify(NOTIF_ID, buildNotification(text))
    }

    private val notifLargeIcon: Bitmap by lazy {
        BitmapFactory.decodeResource(resources, R.drawable.ic_notif_logo)
    }

    private fun buildNotification(contentText: String): Notification {
        val openIntent = PendingIntent.getActivity(
            this, 0, Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )
        val stopIntent = PendingIntent.getService(
            this, 1, Intent(this, DivineVpnService::class.java).apply { action = ACTION_STOP },
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_stat_divine)
            .setLargeIcon(notifLargeIcon)
            .setColor(0xFF595C62.toInt())
            .setContentTitle("DivineVpn")
            .setContentText(contentText)
            .setContentIntent(openIntent)
            .setOngoing(true)
            .addAction(0, "Disconnect", stopIntent)
            .build()
    }

    override fun onRevoke() {
        userRequestedStop = true
        serviceScope.launch {
            lifecycleMutex.withLock { stopTunnelLocked() }
            stopSelf()
        }
        super.onRevoke()
    }

    override fun onDestroy() {
        userRequestedStop = true
        teardownActiveProcessesOnly()
        unregisterNetworkCallback()
        releaseWakeLock()
        serviceScope.cancel()
        super.onDestroy()
    }
}
