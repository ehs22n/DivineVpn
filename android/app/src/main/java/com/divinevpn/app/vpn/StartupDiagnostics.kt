package com.divinevpn.app.vpn

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.Build
import android.os.PowerManager
import com.divinevpn.app.model.VpnStatus
import java.net.NetworkInterface

enum class StartupIssueSeverity {
    WARNING,
    ERROR
}

data class StartupIssue(
    val code: String,
    val severity: StartupIssueSeverity,
    val title: String,
    val detail: String
)

data class StartupCheckReport(
    val issues: List<StartupIssue> = emptyList()
) {
    val hasBlockingErrors: Boolean
        get() = issues.any { it.severity == StartupIssueSeverity.ERROR }

    val shouldPauseSplash: Boolean
        get() = issues.any { it.severity == StartupIssueSeverity.ERROR || it.code == "NO_INTERNET" }
}

/**
 * Inspects Android VPN transport state, active tunnel interfaces, internet connectivity,
 * and battery exemption during the Splash screen before entering the main UI.
 */
object StartupDiagnostics {

    private val VPN_IFACE_PREFIXES = listOf("tun", "ppp", "wg", "utun", "clash", "sing")

    fun isVpnInterfaceName(name: String?): Boolean {
        val lower = name?.trim()?.lowercase() ?: return false
        return VPN_IFACE_PREFIXES.any { lower.startsWith(it) }
    }

    @Suppress("DEPRECATION")
    fun inspect(context: Context): StartupCheckReport {
        val issues = mutableListOf<StartupIssue>()
        val divineDisconnected = VpnRuntimeState.status.value == VpnStatus.DISCONNECTED

        val cm = context.getSystemService(ConnectivityManager::class.java)
        var hasInternet = false
        var externalVpnDetected = false

        if (cm != null) {
            val active = cm.activeNetwork
            val activeCaps = active?.let { cm.getNetworkCapabilities(it) }
            hasInternet = activeCaps?.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) == true

            if (divineDisconnected) {
                for (net in cm.allNetworks) {
                    val caps = cm.getNetworkCapabilities(net) ?: continue
                    if (caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) {
                        externalVpnDetected = true
                        break
                    }
                }
            }
        }

        if (divineDisconnected && !externalVpnDetected) {
            runCatching {
                val ifaces = NetworkInterface.getNetworkInterfaces()
                while (ifaces != null && ifaces.hasMoreElements()) {
                    val iface = ifaces.nextElement()
                    if (!iface.isUp || iface.isLoopback) continue
                    if (isVpnInterfaceName(iface.name) && iface.inetAddresses.hasMoreElements()) {
                        externalVpnDetected = true
                        break
                    }
                }
            }
        }

        if (externalVpnDetected) {
            issues.add(
                StartupIssue(
                    code = "EXTERNAL_VPN_ACTIVE",
                    severity = StartupIssueSeverity.ERROR,
                    title = "Another VPN is currently active",
                    detail = "Android allows only one active VPN at a time and another VPN will hijack ping & routing. Turn it off in VPN Settings before continuing."
                )
            )
        }

        if (!hasInternet) {
            issues.add(
                StartupIssue(
                    code = "NO_INTERNET",
                    severity = StartupIssueSeverity.WARNING,
                    title = "No internet connection detected",
                    detail = "Enable Wi-Fi or Mobile Data, then tap Re-check."
                )
            )
        }

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            val pm = context.getSystemService(PowerManager::class.java)
            if (pm != null && !pm.isIgnoringBatteryOptimizations(context.packageName) && issues.isNotEmpty()) {
                issues.add(
                    StartupIssue(
                        code = "BATTERY_OPTIMIZED",
                        severity = StartupIssueSeverity.WARNING,
                        title = "Battery optimization is enabled",
                        detail = "Unrestricted battery is recommended in Settings so Android does not kill the VPN tunnel in the background."
                    )
                )
            }
        }

        return StartupCheckReport(issues = issues)
    }
}
