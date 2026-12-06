package com.divinevpn.app

import com.divinevpn.app.model.AppSettings
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class KillSwitchSettingsTest {

    @Test
    fun killSwitchDefaultsToFalseAndRoundTripsThroughJson() {
        val defaults = AppSettings()
        assertFalse(defaults.killSwitch)

        val enabled = defaults.copy(killSwitch = true)
        val restored = AppSettings.fromJson(enabled.toJson())
        assertTrue(restored.killSwitch)
    }
}
