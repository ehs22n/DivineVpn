package com.divinevpn.app.data

import com.divinevpn.app.model.AppSettings
import com.divinevpn.app.model.ServerProfile
import com.divinevpn.app.model.SubscriptionGroup
import org.json.JSONArray
import org.json.JSONObject

data class BackupBundle(
    val settings: AppSettings,
    val profiles: List<ServerProfile>,
    val subscriptions: List<SubscriptionGroup>
)

object BackupCodec {

    fun exportJson(
        settings: AppSettings,
        profiles: List<ServerProfile>,
        subscriptions: List<SubscriptionGroup>
    ): String {
        val root = JSONObject().apply {
            put("app", "DivineVpn")
            put("schemaVersion", 1)
            put("exportedAtMs", System.currentTimeMillis())
            put("settings", settings.toJson())
            put("profiles", JSONArray().apply { profiles.forEach { put(it.toJson()) } })
            put("subscriptions", JSONArray().apply { subscriptions.forEach { put(it.toJson()) } })
        }
        return root.toString(2)
    }

    fun importJson(raw: String): BackupBundle? {
        val trimmed = raw.trim()
        if (!trimmed.startsWith("{")) return null

        return runCatching {
            val root = JSONObject(trimmed)
            if (!root.has("settings") && !root.has("profiles")) return null

            val settings = root.optJSONObject("settings")?.let { AppSettings.fromJson(it) } ?: AppSettings()

            val profiles = mutableListOf<ServerProfile>()
            val profArr = root.optJSONArray("profiles")
            if (profArr != null) {
                for (i in 0 until profArr.length()) {
                    val obj = profArr.optJSONObject(i) ?: continue
                    profiles.add(ServerProfile.fromJson(obj))
                }
            }

            val subs = mutableListOf<SubscriptionGroup>()
            val subArr = root.optJSONArray("subscriptions")
            if (subArr != null) {
                for (i in 0 until subArr.length()) {
                    val obj = subArr.optJSONObject(i) ?: continue
                    subs.add(SubscriptionGroup.fromJson(obj))
                }
            }

            BackupBundle(settings = settings, profiles = profiles, subscriptions = subs)
        }.getOrNull()
    }
}
