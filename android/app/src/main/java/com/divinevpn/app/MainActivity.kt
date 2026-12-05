package com.divinevpn.app

import android.Manifest
import android.annotation.SuppressLint
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.lightColorScheme
import androidx.core.content.ContextCompat
import com.divinevpn.app.engine.VpnEngineController
import com.divinevpn.app.model.VpnStatus
import com.divinevpn.app.ui.MainScreen
import com.divinevpn.app.vpn.DivineVpnService
import com.divinevpn.app.vpn.VpnRuntimeState

class MainActivity : ComponentActivity() {

    private lateinit var engineController: VpnEngineController

    private val vpnPrepareLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) { result ->
        if (result.resultCode == RESULT_OK) {
            startVpnService()
        }
    }

    private val notificationPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { _ -> }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        engineController = VpnEngineController(applicationContext)
        engineController.initializeAsync()

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
        }

        setContent {
            MaterialTheme(colorScheme = lightColorScheme()) {
                MainScreen(
                    controller = engineController,
                    onToggleVpn = ::toggleVpn,
                    onEnsureConnect = ::ensureConnectVpn,
                    isBatteryUnrestricted = ::isBatteryUnrestricted,
                    onRequestBatteryUnrestricted = ::requestBatteryUnrestricted,
                    onOpenUrl = ::openExternalUrl
                )
            }
        }
    }

    private fun toggleVpn() {
        if (VpnRuntimeState.status.value != VpnStatus.DISCONNECTED) {
            startService(Intent(this, DivineVpnService::class.java).apply {
                action = DivineVpnService.ACTION_STOP
            })
            return
        }
        ensureConnectVpn()
    }

    private fun ensureConnectVpn() {
        val prepareIntent = VpnService.prepare(this)
        if (prepareIntent != null) {
            vpnPrepareLauncher.launch(prepareIntent)
        } else {
            startVpnService()
        }
    }

    private fun startVpnService() {
        val intent = Intent(this, DivineVpnService::class.java).apply {
            action = DivineVpnService.ACTION_START
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            startForegroundService(intent)
        } else {
            startService(intent)
        }
    }

    private fun isBatteryUnrestricted(): Boolean {
        val pm = getSystemService(PowerManager::class.java) ?: return true
        return pm.isIgnoringBatteryOptimizations(packageName)
    }

    private fun openExternalUrl(url: String) {
        runCatching {
            startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)))
        }
    }

    @SuppressLint("BatteryLife")
    private fun requestBatteryUnrestricted() {
        if (isBatteryUnrestricted()) return
        runCatching {
            val intent = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS).apply {
                data = Uri.parse("package:$packageName")
            }
            startActivity(intent)
        }
    }
}
