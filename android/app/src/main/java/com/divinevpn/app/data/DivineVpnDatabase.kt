package com.divinevpn.app.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import com.divinevpn.app.model.AppSettings
import com.divinevpn.app.model.BypassDomainRule
import com.divinevpn.app.model.ServerProfile
import com.divinevpn.app.model.SubscriptionGroup
import org.json.JSONArray
import org.json.JSONObject

class DivineVpnDatabase(context: Context) : SQLiteOpenHelper(context, "DivineVpn.db", null, 1) {

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE IF NOT EXISTS profiles (id TEXT PRIMARY KEY, sort_order INTEGER NOT NULL, json TEXT NOT NULL)")
        db.execSQL("CREATE TABLE IF NOT EXISTS subscriptions (id TEXT PRIMARY KEY, sort_order INTEGER NOT NULL, json TEXT NOT NULL)")
        db.execSQL("CREATE TABLE IF NOT EXISTS bypass_domains (id TEXT PRIMARY KEY, sort_order INTEGER NOT NULL, json TEXT NOT NULL)")
        db.execSQL("CREATE TABLE IF NOT EXISTS bypass_apps (pkg TEXT PRIMARY KEY)")
        db.execSQL("CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL)")
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) {
        onCreate(db)
    }

    fun migrateFromPrefsIfNeeded(context: Context) {
        val db = readableDatabase
        val cursor = db.rawQuery("SELECT COUNT(*) FROM settings WHERE key = 'app_settings'", null)
        val hasSettings = cursor.use { if (it.moveToFirst()) it.getInt(0) > 0 else false }
        if (hasSettings) return

        val prefs = context.getSharedPreferences("DivineVpn_prefs", Context.MODE_PRIVATE)
        val rawSettings = prefs.getString("settings", null)
        val rawProfiles = prefs.getString("profiles", null)
        val rawSubs = prefs.getString("subscriptions", null)

        if (rawSettings == null && rawProfiles == null && rawSubs == null) return

        val settings = rawSettings?.let { runCatching { AppSettings.fromJson(JSONObject(it)) }.getOrNull() } ?: AppSettings()
        val profiles = rawProfiles?.let { raw ->
            runCatching {
                val arr = JSONArray(raw)
                (0 until arr.length()).map { ServerProfile.fromJson(arr.getJSONObject(it)) }
            }.getOrNull()
        } ?: emptyList()
        val subs = rawSubs?.let { raw ->
            runCatching {
                val arr = JSONArray(raw)
                (0 until arr.length()).map { SubscriptionGroup.fromJson(arr.getJSONObject(it)) }
            }.getOrNull()
        } ?: emptyList()

        saveSettings(settings)
        saveProfiles(profiles)
        saveSubscriptions(subs)
    }

    fun loadSettings(): AppSettings {
        val db = readableDatabase
        var base = AppSettings()
        db.rawQuery("SELECT value FROM settings WHERE key = 'app_settings' LIMIT 1", null).use { c ->
            if (c.moveToFirst()) {
                base = runCatching { AppSettings.fromJson(JSONObject(c.getString(0))) }.getOrDefault(AppSettings())
            }
        }

        db.rawQuery("SELECT value FROM settings WHERE key = 'share_vpn_on_hotspot' LIMIT 1", null).use { c ->
            if (c.moveToFirst()) {
                val v = c.getString(0).trim()
                val enabled = v == "1" || v.equals("true", ignoreCase = true)
                base = base.copy(shareVpnOnHotspot = enabled)
            }
        }

        val domains = mutableListOf<BypassDomainRule>()
        db.rawQuery("SELECT json FROM bypass_domains ORDER BY sort_order ASC", null).use { c ->
            while (c.moveToNext()) {
                runCatching { BypassDomainRule.fromJson(JSONObject(c.getString(0))) }.getOrNull()?.let {
                    if (it.pattern.isNotBlank()) domains.add(it)
                }
            }
        }

        val pkgs = mutableSetOf<String>()
        db.rawQuery("SELECT pkg FROM bypass_apps", null).use { c ->
            while (c.moveToNext()) pkgs.add(c.getString(0))
        }

        return base.copy(
            bypassDomains = if (domains.isNotEmpty()) domains else base.bypassDomains,
            bypassedPackages = if (pkgs.isNotEmpty()) pkgs else base.bypassedPackages
        )
    }

    fun saveSettings(s: AppSettings) {
        val db = writableDatabase
        db.beginTransaction()
        try {
            db.insertWithOnConflict(
                "settings", null,
                ContentValues().apply {
                    put("key", "app_settings")
                    put("value", s.toJson().toString())
                },
                SQLiteDatabase.CONFLICT_REPLACE
            )

            db.insertWithOnConflict(
                "settings", null,
                ContentValues().apply {
                    put("key", "share_vpn_on_hotspot")
                    put("value", if (s.shareVpnOnHotspot) "1" else "0")
                },
                SQLiteDatabase.CONFLICT_REPLACE
            )

            db.delete("bypass_domains", null, null)
            s.bypassDomains.forEachIndexed { idx, d ->
                db.insert("bypass_domains", null, ContentValues().apply {
                    put("id", d.id)
                    put("sort_order", idx)
                    put("json", d.toJson().toString())
                })
            }

            db.delete("bypass_apps", null, null)
            s.bypassedPackages.forEach { pkg ->
                db.insert("bypass_apps", null, ContentValues().apply {
                    put("pkg", pkg)
                })
            }

            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    fun loadProfiles(): List<ServerProfile> {
        val list = mutableListOf<ServerProfile>()
        readableDatabase.rawQuery("SELECT json FROM profiles ORDER BY sort_order ASC", null).use { c ->
            while (c.moveToNext()) {
                runCatching { ServerProfile.fromJson(JSONObject(c.getString(0))) }.getOrNull()?.let { list.add(it) }
            }
        }
        return list
    }

    fun saveProfiles(list: List<ServerProfile>) {
        val db = writableDatabase
        db.beginTransaction()
        try {
            db.delete("profiles", null, null)
            list.forEachIndexed { idx, p ->
                db.insert("profiles", null, ContentValues().apply {
                    put("id", p.id)
                    put("sort_order", idx)
                    put("json", p.toJson().toString())
                })
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    fun loadSubscriptions(): List<SubscriptionGroup> {
        val list = mutableListOf<SubscriptionGroup>()
        readableDatabase.rawQuery("SELECT json FROM subscriptions ORDER BY sort_order ASC", null).use { c ->
            while (c.moveToNext()) {
                runCatching { SubscriptionGroup.fromJson(JSONObject(c.getString(0))) }.getOrNull()?.let { list.add(it) }
            }
        }
        return list
    }

    fun saveSubscriptions(list: List<SubscriptionGroup>) {
        val db = writableDatabase
        db.beginTransaction()
        try {
            db.delete("subscriptions", null, null)
            list.forEachIndexed { idx, s ->
                db.insert("subscriptions", null, ContentValues().apply {
                    put("id", s.id)
                    put("sort_order", idx)
                    put("json", s.toJson().toString())
                })
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }
}
