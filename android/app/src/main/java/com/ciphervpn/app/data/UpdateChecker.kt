package com.ciphervpn.app.data

import android.os.Build
import com.ciphervpn.app.BuildConfig
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

data class AppUpdateInfo(
    val currentVersion: String,
    val latestVersion: String,
    val tagName: String,
    val releaseUrl: String,
    val assetDownloadUrl: String?,
    val releaseNotes: String,
    val isUpdateAvailable: Boolean
)

object UpdateChecker {
    private const val LATEST_API = "https://api.github.com/repos/ehs22n/CipherVpn/releases/latest"
    private const val RELEASES_PAGE = "https://github.com/ehs22n/CipherVpn/releases/latest"

    suspend fun checkForUpdate(): AppUpdateInfo? = withContext(Dispatchers.IO) {
        val current = BuildConfig.VERSION_NAME.trim().trimStart('v', 'V')
        try {
            val conn = (URL(LATEST_API).openConnection() as HttpURLConnection).apply {
                connectTimeout = 4500
                readTimeout = 4500
                setRequestProperty("User-Agent", "cipherVPN-Android/${current}")
                setRequestProperty("Accept", "application/vnd.github+json")
            }
            if (conn.responseCode !in 200..299) return@withContext null

            val body = conn.inputStream.bufferedReader().readText()
            val root = JSONObject(body)
            val tagName = root.optString("tag_name", "").trim()
            val remote = tagName.trimStart('v', 'V')
            if (remote.isEmpty()) return@withContext null

            val htmlUrl = root.optString("html_url", RELEASES_PAGE)
            val notes = root.optString("body", "")

            val primaryAbi = Build.SUPPORTED_ABIS.firstOrNull() ?: "arm64-v8a"
            var matchedApkUrl: String? = null
            val assets = root.optJSONArray("assets")
            if (assets != null) {
                for (i in 0 until assets.length()) {
                    val a = assets.getJSONObject(i)
                    val name = a.optString("name", "")
                    val dl = a.optString("browser_download_url", "")
                    if (name.endsWith(".apk", true) && name.contains(primaryAbi, true) && dl.isNotBlank()) {
                        matchedApkUrl = dl
                        break
                    }
                }
            }

            AppUpdateInfo(
                currentVersion = current,
                latestVersion = remote,
                tagName = tagName,
                releaseUrl = htmlUrl,
                assetDownloadUrl = matchedApkUrl,
                releaseNotes = notes,
                isUpdateAvailable = compareSemVer(current, remote) < 0
            )
        } catch (_: Exception) {
            null
        }
    }

    fun compareSemVer(current: String, remote: String): Int {
        val cParts = current.substringBefore('-').split('.').map { it.toIntOrNull() ?: 0 }
        val rParts = remote.substringBefore('-').split('.').map { it.toIntOrNull() ?: 0 }
        val maxLen = maxOf(cParts.size, rParts.size, 3)
        for (i in 0 until maxLen) {
            val c = cParts.getOrElse(i) { 0 }
            val r = rParts.getOrElse(i) { 0 }
            if (c != r) return c.compareTo(r)
        }
        return 0
    }
}
