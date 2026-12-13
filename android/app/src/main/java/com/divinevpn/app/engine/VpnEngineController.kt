package com.divinevpn.app.engine

import android.content.Context
import android.content.Intent
import android.os.Build
import com.divinevpn.app.BuildConfig
import com.divinevpn.app.config.SingBoxConfigGenerator
import com.divinevpn.app.config.XrayConfigGenerator
import com.divinevpn.app.model.CoreEngine
import com.divinevpn.app.data.AppRepository
import com.divinevpn.app.data.AppUpdateInfo
import com.divinevpn.app.data.BackupCodec
import com.divinevpn.app.data.InstalledAppInfo
import com.divinevpn.app.data.UpdateChecker
import com.divinevpn.app.model.*
import com.divinevpn.app.parser.BypassInputNormalizer
import com.divinevpn.app.parser.ShareLinkParser
import com.divinevpn.app.vpn.DivineVpnService
import com.divinevpn.app.vpn.StartupCheckReport
import com.divinevpn.app.vpn.StartupDiagnostics
import com.divinevpn.app.vpn.StartupIssue
import com.divinevpn.app.vpn.VpnRuntimeState
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.concurrent.Executors

data class EngineUiState(
    val isInitialized: Boolean = false,
    val splashStatus: String = "Starting DivineVpn…",
    val startupIssues: List<StartupIssue> = emptyList(),
    val startupBlocking: Boolean = false,
    val currentVersion: String = BuildConfig.VERSION_NAME,
    val availableUpdate: AppUpdateInfo? = null,
    val settings: AppSettings = AppSettings(),
    val profiles: List<ServerProfile> = emptyList(),
    val subscriptions: List<SubscriptionGroup> = emptyList(),
    val installedApps: List<InstalledAppInfo> = emptyList(),
    val isBusy: Boolean = false,
    val bannerMessage: String? = null,
    val domainInputError: String? = null,
    val configPreviewJson: String = "",
    val shareLanIps: List<String> = emptyList()
) {
    val selectedProfile: ServerProfile?
        get() = profiles.firstOrNull { it.id == settings.selectedProfileId } ?: profiles.firstOrNull()
}

class VpnEngineController(private val appContext: Context) {

    private val repo = AppRepository(appContext)
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val dbDispatcher = Executors.newSingleThreadExecutor().asCoroutineDispatcher()

    private val _uiState = MutableStateFlow(EngineUiState())
    val uiState: StateFlow<EngineUiState> = _uiState.asStateFlow()

    @Volatile
    private var hasCompletedUpdateCheck = false

    init {
        scope.launch {
            VpnRuntimeState.status.collect { status ->
                if (status == VpnStatus.CONNECTED && !hasCompletedUpdateCheck) {
                    delay(1500)
                    if (VpnRuntimeState.status.value == VpnStatus.CONNECTED && !hasCompletedUpdateCheck) {
                        val update = UpdateChecker.checkForUpdate()
                        if (update != null) {
                            hasCompletedUpdateCheck = true
                            val available = if (update.isUpdateAvailable) update else null
                            if (available != null) {
                                _uiState.value = _uiState.value.copy(
                                    availableUpdate = available,
                                    bannerMessage = "Update v${available.latestVersion} available on GitHub Releases."
                                )
                            }
                        }
                    }
                }
            }
        }
        scope.launch {
            VpnRuntimeState.failoverProfileId.collect { activeId ->
                val cur = _uiState.value
                val matched = cur.profiles.firstOrNull { it.id == activeId }
                if (matched != null && cur.settings.selectedProfileId != activeId) {
                    val candidateSettings = cur.settings.copy(selectedProfileId = activeId)
                    val (resolvedSettings, preview, _) = resolveEngineAndPreview(matched, candidateSettings)
                    _uiState.value = cur.copy(
                        settings = resolvedSettings,
                        configPreviewJson = preview,
                        bannerMessage = "Failover switched to '${matched.name}'."
                    )
                    withContext(dbDispatcher) {
                        repo.saveSettings(resolvedSettings)
                    }
                }
            }
        }
    }

    fun initializeAsync() {
        if (_uiState.value.isInitialized) return
        scope.launch {
            _uiState.value = _uiState.value.copy(splashStatus = "Opening SQLite database…")
            withContext(Dispatchers.IO) { repo.ensureMigrated() }

            _uiState.value = _uiState.value.copy(splashStatus = "Loading servers, hotspot share & settings from SQLite…")
            val (rawSettings, p, sub) = withContext(dbDispatcher) {
                Triple(repo.loadSettings(), repo.loadProfiles(), repo.loadSubscriptions())
            }
            val lanIps = withContext(Dispatchers.IO) { repo.detectShareIps() }
            val sel = p.firstOrNull { it.id == rawSettings.selectedProfileId } ?: p.firstOrNull()
            val (s, preview, compatNotice) = resolveEngineAndPreview(sel, rawSettings)
            if (s != rawSettings) {
                withContext(dbDispatcher) { repo.saveSettings(s) }
            }

            _uiState.value = _uiState.value.copy(
                settings = s,
                profiles = p,
                subscriptions = sub,
                configPreviewJson = preview,
                shareLanIps = lanIps,
                splashStatus = "Checking active VPNs & network status…"
            )

            val startupReport: StartupCheckReport = withContext(Dispatchers.IO) {
                StartupDiagnostics.inspect(appContext)
            }

            _uiState.value = _uiState.value.copy(splashStatus = "Checking GitHub releases for updates…")
            val update = UpdateChecker.checkForUpdate()
            if (update != null) hasCompletedUpdateCheck = true
            val available = if (update?.isUpdateAvailable == true) update else null

            if (startupReport.shouldPauseSplash) {
                _uiState.value = _uiState.value.copy(
                    isInitialized = false,
                    availableUpdate = available,
                    startupIssues = startupReport.issues,
                    startupBlocking = true,
                    splashStatus = if (startupReport.hasBlockingErrors)
                        "Conflicting VPN detected — disable other VPNs and tap Re-check."
                    else
                        "Network check found issues — review below or continue."
                )
                return@launch
            }

            delay(250)
            _uiState.value = _uiState.value.copy(
                isInitialized = true,
                startupIssues = startupReport.issues,
                startupBlocking = false,
                availableUpdate = available,
                splashStatus = "Ready",
                bannerMessage = compatNotice ?: available?.let { "Update v${it.latestVersion} available on GitHub Releases." }
            )
        }
    }

    fun recheckStartupDiagnostics() {
        scope.launch {
            _uiState.value = _uiState.value.copy(
                startupBlocking = false,
                splashStatus = "Re-checking active VPNs & network status…"
            )
            val report = withContext(Dispatchers.IO) { StartupDiagnostics.inspect(appContext) }
            if (report.shouldPauseSplash) {
                _uiState.value = _uiState.value.copy(
                    startupIssues = report.issues,
                    startupBlocking = true,
                    splashStatus = if (report.hasBlockingErrors)
                        "Conflicting VPN still active — disable it and tap Re-check."
                    else
                        "Network issue still detected — review below or continue."
                )
            } else {
                _uiState.value = _uiState.value.copy(
                    isInitialized = true,
                    startupIssues = report.issues,
                    startupBlocking = false,
                    splashStatus = "Ready"
                )
            }
        }
    }

    fun continuePastStartupIssues() {
        val summary = _uiState.value.startupIssues.joinToString(" | ") { it.title }
        _uiState.value = _uiState.value.copy(
            isInitialized = true,
            startupBlocking = false,
            splashStatus = "Ready",
            bannerMessage = summary.takeIf { it.isNotBlank() }?.let { "Warning: $it" }
        )
    }

    fun checkForUpdatesManual() {
        scope.launch {
            _uiState.value = _uiState.value.copy(isBusy = true, bannerMessage = "Checking GitHub releases…")
            val update = UpdateChecker.checkForUpdate()
            if (update != null) hasCompletedUpdateCheck = true
            val available = if (update?.isUpdateAvailable == true) update else null
            _uiState.value = _uiState.value.copy(
                isBusy = false,
                availableUpdate = available,
                bannerMessage = when {
                    available != null -> "New version v${available.latestVersion} available (current v${available.currentVersion})."
                    update != null -> "You are up to date (v${update.currentVersion})."
                    else -> "Could not reach GitHub releases. Check connection and try again."
                }
            )
        }
    }

    fun dismissUpdateBanner() {
        _uiState.value = _uiState.value.copy(availableUpdate = null)
    }

    fun clearBanner() {
        _uiState.value = _uiState.value.copy(bannerMessage = null)
        VpnRuntimeState.setError(null)
    }

    fun selectServer(profileId: String) {
        val cur = _uiState.value
        val target = cur.profiles.firstOrNull { it.id == profileId } ?: return
        val status = VpnRuntimeState.status.value
        val isActive = status == VpnStatus.CONNECTED || status == VpnStatus.CONNECTING || status == VpnStatus.RECONNECTING
        if (isActive) {
            VpnRuntimeState.setStatus(status, target.name, target.id)
        }
        val baseBanner = if (isActive) "Selected '${target.name}' — reconnecting…" else "Selected '${target.name}'."
        mutateState(
            newSettings = cur.settings.copy(selectedProfileId = profileId),
            banner = baseBanner,
            reloadAfterSave = true
        )
    }

    fun deleteServer(profileId: String) {
        val cur = _uiState.value
        val rem = cur.profiles.filterNot { it.id == profileId }
        val sel = if (cur.settings.selectedProfileId == profileId) rem.firstOrNull()?.id else cur.settings.selectedProfileId
        mutateState(newSettings = cur.settings.copy(selectedProfileId = sel), newProfiles = rem)
    }

    fun importConfigs(rawText: String): Int {
        val parsed = ShareLinkParser.parseMany(rawText)
        if (parsed.isEmpty()) {
            _uiState.value = _uiState.value.copy(bannerMessage = "No valid VPN configs found in input.")
            return 0
        }
        val cur = _uiState.value
        val merged = parsed + cur.profiles
        val nextSel = cur.settings.selectedProfileId ?: parsed.first().id
        mutateState(
            newSettings = cur.settings.copy(selectedProfileId = nextSel),
            newProfiles = merged,
            banner = "Imported ${parsed.size} server configuration(s)."
        )
        return parsed.size
    }

    fun importScannedQr(rawText: String, autoSelect: Boolean = true): Int {
        val trimmed = rawText.trim()
        if (trimmed.isEmpty()) return 0

        if ((trimmed.startsWith("http://", true) || trimmed.startsWith("https://", true)) && !trimmed.contains("@")) {
            val afterScheme = trimmed.substringAfter("://")
            val slashIdx = afterScheme.indexOf('/')
            val hasSubPath = slashIdx > 0 && afterScheme.substring(slashIdx + 1).isNotBlank()
            if (hasSubPath || trimmed.contains("?")) {
                addOrUpdateSubscription(trimmed, "QR Subscription", null)
                return 1
            }
        }

        val parsed = ShareLinkParser.parseMany(trimmed)
        if (parsed.isEmpty()) {
            _uiState.value = _uiState.value.copy(bannerMessage = "QR code does not contain a valid VPN config.")
            return 0
        }
        val cur = _uiState.value
        val merged = parsed + cur.profiles
        val nextSel = if (autoSelect) parsed.first().id else (cur.settings.selectedProfileId ?: parsed.first().id)
        mutateState(
            newSettings = cur.settings.copy(selectedProfileId = nextSel),
            newProfiles = merged,
            banner = "Scanned '${parsed.first().name}' (${parsed.size} config(s)). Ready to connect.",
            reloadAfterSave = true
        )
        return parsed.size
    }

    fun pasteAndSelectFirst(rawText: String, onReadyToConnect: () -> Unit) {
        val parsed = ShareLinkParser.parseMany(rawText)
        if (parsed.isEmpty()) {
            _uiState.value = _uiState.value.copy(bannerMessage = "No valid VPN configs found in clipboard.")
            return
        }
        val cur = _uiState.value
        val merged = parsed + cur.profiles
        mutateState(
            newSettings = cur.settings.copy(selectedProfileId = parsed.first().id),
            newProfiles = merged,
            banner = "Selected '${parsed.first().name}' — connecting…",
            onSaved = onReadyToConnect
        )
    }

    fun pingAndSelectFastest(onReadyToConnect: () -> Unit) {
        val cur = _uiState.value
        if (cur.profiles.isEmpty()) {
            _uiState.value = cur.copy(bannerMessage = "Import a config or subscription first.")
            return
        }
        scope.launch {
            _uiState.value = _uiState.value.copy(isBusy = true, bannerMessage = "Finding fastest server…")
            val map = repo.pingAll(cur.profiles)
            val updated = _uiState.value.profiles.map { it.copy(latencyMs = map[it.id]) }
            val fastest = updated.minByOrNull { val ms = it.latencyMs ?: -1; if (ms > 0) ms else Int.MAX_VALUE }
            if (fastest != null) {
                mutateState(
                    newSettings = _uiState.value.settings.copy(selectedProfileId = fastest.id),
                    newProfiles = updated,
                    banner = "Fastest node: ${fastest.name}",
                    onSaved = onReadyToConnect
                )
            } else {
                onReadyToConnect()
            }
            _uiState.value = _uiState.value.copy(isBusy = false)
        }
    }

    fun pingAllServers() {
        val cur = _uiState.value
        if (cur.profiles.isEmpty()) return
        scope.launch {
            _uiState.value = _uiState.value.copy(isBusy = true, bannerMessage = "Testing server latencies…")
            val map = repo.pingAll(cur.profiles)
            val updated = _uiState.value.profiles.map { it.copy(latencyMs = map[it.id]) }
            mutateState(newProfiles = updated, banner = "Latency check completed.")
            _uiState.value = _uiState.value.copy(isBusy = false)
        }
    }

    fun sortServersByPing() {
        val sorted = _uiState.value.profiles.sortedBy {
            val ms = it.latencyMs ?: -1
            if (ms > 0) ms else Int.MAX_VALUE
        }
        mutateState(newProfiles = sorted, banner = "Sorted servers by lowest latency.")
    }

    fun removeUnreachableServers() {
        val cur = _uiState.value
        if (cur.profiles.isEmpty()) return

        val failedCount = cur.profiles.count { it.latencyMs != null && it.latencyMs <= 0 }
        if (failedCount > 0) {
            val kept = cur.profiles.filterNot { it.latencyMs != null && it.latencyMs <= 0 }
            val sel = if (kept.any { it.id == cur.settings.selectedProfileId }) cur.settings.selectedProfileId else kept.firstOrNull()?.id
            mutateState(
                newSettings = cur.settings.copy(selectedProfileId = sel),
                newProfiles = kept,
                banner = "Removed $failedCount unreachable server(s)."
            )
            return
        }

        val hasUntested = cur.profiles.any { it.latencyMs == null }
        if (!hasUntested) {
            _uiState.value = cur.copy(bannerMessage = "All ${cur.profiles.size} server(s) responded to ping — none removed.")
            return
        }

        scope.launch {
            _uiState.value = _uiState.value.copy(isBusy = true, bannerMessage = "Testing server latencies before removing unreachable…")
            val map = repo.pingAll(cur.profiles)
            val updatedAll = _uiState.value.profiles.map { it.copy(latencyMs = map[it.id]) }
            val kept = updatedAll.filter { (it.latencyMs ?: -1) > 0 }
            val removed = updatedAll.size - kept.size
            val sel = if (kept.any { it.id == _uiState.value.settings.selectedProfileId }) {
                _uiState.value.settings.selectedProfileId
            } else {
                kept.firstOrNull()?.id
            }
            mutateState(
                newSettings = _uiState.value.settings.copy(selectedProfileId = sel),
                newProfiles = kept,
                banner = if (removed > 0) "Removed $removed unreachable server(s)." else "All ${kept.size} server(s) responded to ping."
            )
            _uiState.value = _uiState.value.copy(isBusy = false)
        }
    }

    fun refreshShareIps() {
        scope.launch {
            val ips = withContext(Dispatchers.IO) { repo.detectShareIps() }
            _uiState.value = _uiState.value.copy(shareLanIps = ips)
        }
    }

    fun testRealDelay() {
        val cur = _uiState.value
        val sel = cur.selectedProfile ?: return
        scope.launch {
            if (VpnRuntimeState.status.value == VpnStatus.CONNECTED) {
                val ms = if (cur.settings.engine == CoreEngine.XRAY) {
                    repo.testSocksDelay(cur.settings.mixedPort)
                } else {
                    repo.testClashDelay(cur.settings.clashApiPort)
                }
                VpnRuntimeState.setDelay(if (ms > 0) ms else -1)
            } else {
                val ms = repo.tcpPing(sel.server, sel.port)
                VpnRuntimeState.setDelay(ms)
            }
        }
    }

    fun addOrUpdateSubscription(url: String, customName: String?, existingId: String?) {
        if (url.isBlank()) return
        scope.launch {
            _uiState.value = _uiState.value.copy(isBusy = true, bannerMessage = "Fetching subscription…")
            try {
                val res = repo.fetchSubscription(url, customName, existingId)
                val cur = _uiState.value
                val prevSelected = cur.selectedProfile
                val newSubs = listOf(res.group) + cur.subscriptions.filterNot { it.id == res.group.id }
                val newProfiles = cur.profiles.filterNot { it.subscriptionId == res.group.id } + res.profiles
                val sel = if (prevSelected != null) {
                    if (newProfiles.any { it.id == prevSelected.id }) {
                        prevSelected.id
                    } else {
                        val matched = res.profiles.firstOrNull {
                            it.name.equals(prevSelected.name, ignoreCase = true) &&
                                it.server.equals(prevSelected.server, ignoreCase = true) &&
                                it.port == prevSelected.port &&
                                it.protocol == prevSelected.protocol
                        } ?: res.profiles.firstOrNull {
                            it.server.equals(prevSelected.server, ignoreCase = true) &&
                                it.port == prevSelected.port &&
                                it.protocol == prevSelected.protocol
                        }
                        matched?.id ?: res.profiles.firstOrNull()?.id ?: newProfiles.firstOrNull()?.id
                    }
                } else {
                    res.profiles.firstOrNull()?.id
                }
                mutateState(
                    newSettings = cur.settings.copy(selectedProfileId = sel),
                    newProfiles = newProfiles,
                    newSubs = newSubs,
                    banner = "Updated '${res.group.name}' (${res.profiles.size} servers)."
                )
            } catch (e: Exception) {
                _uiState.value = _uiState.value.copy(bannerMessage = "Subscription failed: ${e.message}")
            } finally {
                _uiState.value = _uiState.value.copy(isBusy = false)
            }
        }
    }

    fun deleteSubscription(subId: String) {
        val cur = _uiState.value
        val remProfiles = cur.profiles.filterNot { it.subscriptionId == subId }
        val sel = if (remProfiles.any { it.id == cur.settings.selectedProfileId }) cur.settings.selectedProfileId else remProfiles.firstOrNull()?.id
        mutateState(
            newSettings = cur.settings.copy(selectedProfileId = sel),
            newProfiles = remProfiles,
            newSubs = cur.subscriptions.filterNot { it.id == subId }
        )
    }

    fun addDomainBypass(rawDomain: String, includeSubdomains: Boolean, note: String? = null): Boolean {
        val norm = BypassInputNormalizer.normalizeDomain(rawDomain, includeSubdomains)
        if (!norm.valid) {
            _uiState.value = _uiState.value.copy(domainInputError = norm.error)
            return false
        }
        val cur = _uiState.value
        if (cur.settings.bypassDomains.any { it.pattern.equals(norm.pattern, true) }) {
            _uiState.value = _uiState.value.copy(domainInputError = "'${norm.pattern}' is already in the bypass list.")
            return false
        }
        val next = listOf(
            BypassDomainRule(
                pattern = norm.pattern,
                includeSubdomains = norm.includeSubdomains,
                enabled = true,
                note = note?.takeIf { it.isNotBlank() }?.trim()
            )
        ) + cur.settings.bypassDomains
        _uiState.value = _uiState.value.copy(domainInputError = null)
        mutateState(
            newSettings = cur.settings.copy(bypassDomains = next),
            banner = "Added bypass for ${norm.pattern}${if (norm.includeSubdomains) " (+ subdomains)" else ""}.",
            reloadAfterSave = true
        )
        return true
    }

    fun clearDomainInputError() {
        if (_uiState.value.domainInputError != null) {
            _uiState.value = _uiState.value.copy(domainInputError = null)
        }
    }

    fun toggleDomainBypass(ruleId: String, enabled: Boolean) {
        val cur = _uiState.value
        val next = cur.settings.bypassDomains.map { if (it.id == ruleId) it.copy(enabled = enabled) else it }
        mutateState(newSettings = cur.settings.copy(bypassDomains = next), reloadAfterSave = true)
    }

    fun removeDomainBypass(ruleId: String) {
        val cur = _uiState.value
        val next = cur.settings.bypassDomains.filterNot { it.id == ruleId }
        mutateState(newSettings = cur.settings.copy(bypassDomains = next), reloadAfterSave = true)
    }

    fun loadInstalledAppsIfEmpty() {
        if (_uiState.value.installedApps.isNotEmpty()) return
        scope.launch {
            val apps = repo.loadInstalledApps()
            _uiState.value = _uiState.value.copy(installedApps = apps)
        }
    }

    fun toggleAppBypass(packageName: String) {
        val cur = _uiState.value
        val next = if (cur.settings.bypassedPackages.contains(packageName)) {
            cur.settings.bypassedPackages - packageName
        } else {
            cur.settings.bypassedPackages + packageName
        }
        mutateState(newSettings = cur.settings.copy(bypassedPackages = next), reloadAfterSave = true)
    }

    fun updateSettings(transform: (AppSettings) -> AppSettings) {
        val next = transform(_uiState.value.settings)
        mutateState(newSettings = next, banner = "Settings saved.", reloadAfterSave = true)
    }

    fun exportBackupJson(): String {
        val cur = _uiState.value
        _uiState.value = cur.copy(bannerMessage = "Backup JSON generated (${cur.profiles.size} server(s)).")
        return BackupCodec.exportJson(cur.settings, cur.profiles, cur.subscriptions)
    }

    fun restoreBackupJson(raw: String): Boolean {
        val bundle = BackupCodec.importJson(raw)
        if (bundle == null) {
            _uiState.value = _uiState.value.copy(bannerMessage = "Clipboard does not contain a valid DivineVpn backup JSON.")
            return false
        }
        val sel = bundle.profiles.firstOrNull { it.id == bundle.settings.selectedProfileId }?.id
            ?: bundle.profiles.firstOrNull()?.id
        mutateState(
            newSettings = bundle.settings.copy(selectedProfileId = sel),
            newProfiles = bundle.profiles,
            newSubs = bundle.subscriptions,
            banner = "Restored ${bundle.profiles.size} server(s), ${bundle.subscriptions.size} subscription(s) & settings to SQLite.",
            reloadAfterSave = true
        )
        return true
    }

    private fun reloadIfActive() {
        val st = VpnRuntimeState.status.value
        if (st == VpnStatus.CONNECTED || st == VpnStatus.CONNECTING || st == VpnStatus.RECONNECTING) {
            val intent = Intent(appContext, DivineVpnService::class.java).apply {
                action = DivineVpnService.ACTION_RELOAD
            }
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                appContext.startForegroundService(intent)
            } else {
                appContext.startService(intent)
            }
        }
    }

    private fun resolveEngineAndPreview(
        profile: ServerProfile?,
        settings: AppSettings
    ): Triple<AppSettings, String, String?> {
        if (profile == null) return Triple(settings, "", null)
        if (settings.engine == CoreEngine.XRAY) {
            if (XrayConfigGenerator.isSupported(profile)) {
                val attempt = runCatching { XrayConfigGenerator.generate(profile, settings) }
                if (attempt.isSuccess) {
                    return Triple(settings, attempt.getOrThrow(), null)
                }
            }
            val fallbackSettings = settings.copy(engine = CoreEngine.SING_BOX)
            val fallbackPreview = SingBoxConfigGenerator.generate(profile, fallbackSettings)
            val notice = "Switched to sing-box (${profile.protocolBadge} is not supported by Xray-core)."
            return Triple(fallbackSettings, fallbackPreview, notice)
        }
        return Triple(settings, SingBoxConfigGenerator.generate(profile, settings), null)
    }

    private fun mutateState(
        newSettings: AppSettings = _uiState.value.settings,
        newProfiles: List<ServerProfile> = _uiState.value.profiles,
        newSubs: List<SubscriptionGroup> = _uiState.value.subscriptions,
        banner: String? = null,
        reloadAfterSave: Boolean = false,
        onSaved: (() -> Unit)? = null
    ) {
        val prev = _uiState.value
        val sel = newProfiles.firstOrNull { it.id == newSettings.selectedProfileId } ?: newProfiles.firstOrNull()
        val (resolvedSettings, preview, compatNotice) = resolveEngineAndPreview(sel, newSettings)
        val effectiveBanner = compatNotice ?: banner

        _uiState.value = prev.copy(
            settings = resolvedSettings,
            profiles = newProfiles,
            subscriptions = newSubs,
            bannerMessage = effectiveBanner,
            configPreviewJson = preview
        )

        val saveSettings = resolvedSettings != prev.settings
        val saveProfiles = newProfiles !== prev.profiles
        val saveSubs = newSubs !== prev.subscriptions

        scope.launch {
            withContext(dbDispatcher) {
                if (saveSettings) repo.saveSettings(resolvedSettings)
                if (saveProfiles) repo.saveProfiles(newProfiles)
                if (saveSubs) repo.saveSubscriptions(newSubs)
            }
            if (reloadAfterSave) {
                reloadIfActive()
            }
            onSaved?.invoke()
        }
    }
}
