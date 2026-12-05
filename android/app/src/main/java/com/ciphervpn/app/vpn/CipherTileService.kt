package com.ciphervpn.app.vpn

import android.content.Intent
import android.net.VpnService
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import com.ciphervpn.app.MainActivity
import com.ciphervpn.app.model.VpnStatus

class CipherTileService : TileService() {

    override fun onStartListening() {
        super.onStartListening()
        val state = VpnRuntimeState.status.value
        qsTile?.let { tile ->
            tile.state = when (state) {
                VpnStatus.CONNECTED, VpnStatus.CONNECTING, VpnStatus.RECONNECTING -> Tile.STATE_ACTIVE
                VpnStatus.DISCONNECTED -> Tile.STATE_INACTIVE
            }
            tile.label = if (state == VpnStatus.CONNECTED) {
                VpnRuntimeState.activeServerName.value.ifBlank { "cipherVPN" }
            } else {
                "cipherVPN"
            }
            tile.updateTile()
        }
    }

    override fun onClick() {
        super.onClick()
        if (VpnRuntimeState.status.value != VpnStatus.DISCONNECTED) {
            startService(Intent(this, CipherVpnService::class.java).apply {
                action = CipherVpnService.ACTION_STOP
            })
            qsTile?.apply { state = Tile.STATE_INACTIVE; updateTile() }
        } else {
            val prepare = VpnService.prepare(this)
            if (prepare != null) {
                val activityIntent = Intent(this, MainActivity::class.java).apply {
                    addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                    val pi = android.app.PendingIntent.getActivity(
                        this, 0, activityIntent,
                        android.app.PendingIntent.FLAG_IMMUTABLE
                    )
                    startActivityAndCollapse(pi)
                } else {
                    @Suppress("DEPRECATION")
                    startActivityAndCollapse(activityIntent)
                }
            } else {
                val svcIntent = Intent(this, CipherVpnService::class.java).apply {
                    action = CipherVpnService.ACTION_START
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                    startForegroundService(svcIntent)
                } else {
                    startService(svcIntent)
                }
                qsTile?.apply { state = Tile.STATE_ACTIVE; updateTile() }
            }
        }
    }
}
