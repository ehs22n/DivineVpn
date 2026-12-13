package com.divinevpn.app.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Color as AndroidColor
import android.provider.Settings
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.AltRoute
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.scale
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import com.divinevpn.app.R
import com.divinevpn.app.data.InstalledAppInfo
import com.divinevpn.app.engine.VpnEngineController
import com.divinevpn.app.model.*
import com.divinevpn.app.parser.QrCodeCodec
import com.divinevpn.app.parser.ShareLinkSerializer
import com.divinevpn.app.vpn.StartupIssue
import com.divinevpn.app.vpn.StartupIssueSeverity
import com.divinevpn.app.vpn.VpnRuntimeState

private val BgCanvas = Color(0xFFF6F8FA)
private val PanelSurface = Color(0xFFFFFFFF)
private val SubCardSurface = Color(0xFFF8FAFC)
private val TrackSurface = Color(0xFFF1F5F9)
private val BorderHairline = Color(0xFFE2E8F0)
private val InkPrimary = Color(0xFF0F172A)
private val InkSecondary = Color(0xFF475569)
private val InkMuted = Color(0xFF64748B)
private val SignalBlue = Color(0xFF0284C7)
private val SignalEmerald = Color(0xFF059669)
private val SignalAmber = Color(0xFFD97706)
private val SignalCrimson = Color(0xFFDC2626)
private val MonoStyle = TextStyle(fontFamily = FontFamily.Monospace, fontFeatureSettings = "tnum")

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MainScreen(
    controller: VpnEngineController,
    onToggleVpn: () -> Unit,
    onEnsureConnect: () -> Unit,
    isBatteryUnrestricted: () -> Boolean,
    onRequestBatteryUnrestricted: () -> Unit,
    onOpenUrl: (String) -> Unit
) {
    val context = LocalContext.current
    val uiState by controller.uiState.collectAsState()

    if (!uiState.isInitialized) {
        SplashScreenView(
            version = uiState.currentVersion,
            engineLabel = uiState.settings.engine.displayName,
            statusText = uiState.splashStatus,
            startupBlocking = uiState.startupBlocking,
            startupIssues = uiState.startupIssues,
            onRecheck = { controller.recheckStartupDiagnostics() },
            onContinueAnyway = { controller.continuePastStartupIssues() },
            onOpenVpnSettings = {
                runCatching {
                    context.startActivity(Intent(Settings.ACTION_VPN_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                }
            }
        )
        return
    }

    val vpnStatus by VpnRuntimeState.status.collectAsState()
    val activeProfileId by VpnRuntimeState.activeProfileId.collectAsState()
    val downBps by VpnRuntimeState.downloadSpeedBps.collectAsState()
    val upBps by VpnRuntimeState.uploadSpeedBps.collectAsState()
    val totalBytes by VpnRuntimeState.totalBytes.collectAsState()
    val durationSec by VpnRuntimeState.durationSec.collectAsState()
    val realDelay by VpnRuntimeState.realDelayMs.collectAsState()
    val reconnectCount by VpnRuntimeState.reconnectCount.collectAsState()
    val logs by VpnRuntimeState.logs.collectAsState()
    val lastError by VpnRuntimeState.lastError.collectAsState()

    val downHistory = remember { mutableStateListOf<Float>().apply { repeat(36) { add(0f) } } }
    val upHistory = remember { mutableStateListOf<Float>().apply { repeat(36) { add(0f) } } }

    LaunchedEffect(downBps, upBps, durationSec, vpnStatus) {
        if (vpnStatus == VpnStatus.CONNECTED) {
            downHistory.removeAt(0)
            downHistory.add(downBps.toFloat())
            upHistory.removeAt(0)
            upHistory.add(upBps.toFloat())
        } else if (vpnStatus == VpnStatus.DISCONNECTED) {
            for (i in downHistory.indices) {
                downHistory[i] = 0f
                upHistory[i] = 0f
            }
        }
    }

    var selectedTab by remember { mutableIntStateOf(0) }
    var qrProfile by remember { mutableStateOf<ServerProfile?>(null) }
    var showQrScanner by remember { mutableStateOf(false) }
    var showServerPickerSheet by remember { mutableStateOf(false) }
    var batteryOk by remember { mutableStateOf(isBatteryUnrestricted()) }

    fun pasteClipboardOnly() {
        val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        val text = cm.primaryClip?.getItemAt(0)?.coerceToText(context)?.toString()
        if (!text.isNullOrBlank()) controller.importConfigs(text)
    }

    fun pasteAndConnect() {
        val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        val text = cm.primaryClip?.getItemAt(0)?.coerceToText(context)?.toString()
        if (!text.isNullOrBlank()) {
            controller.pasteAndSelectFirst(text) { onEnsureConnect() }
        }
    }

    Scaffold(
        containerColor = BgCanvas,
        bottomBar = {
            Surface(color = PanelSurface, shadowElevation = 4.dp) {
                Column {
                    HorizontalDivider(color = BorderHairline, thickness = 1.dp)
                    NavigationBar(containerColor = PanelSurface, tonalElevation = 0.dp) {
                        val tabs = listOf(
                            "Overview" to Icons.Default.Dashboard,
                            "Servers" to Icons.Default.Dns,
                            "Bypass" to Icons.AutoMirrored.Filled.AltRoute,
                            "Subs" to Icons.Default.CloudDownload,
                            "Settings" to Icons.Default.Settings
                        )
                        tabs.forEachIndexed { idx, (label, icon) ->
                            NavigationBarItem(
                                selected = selectedTab == idx,
                                onClick = {
                                    selectedTab = idx
                                    if (idx == 2) controller.loadInstalledAppsIfEmpty()
                                    if (idx == 4) {
                                        batteryOk = isBatteryUnrestricted()
                                        controller.refreshShareIps()
                                    }
                                },
                                icon = { Icon(icon, contentDescription = label) },
                                label = {
                                    Text(
                                        label,
                                        maxLines = 1,
                                        fontSize = 11.sp,
                                        fontWeight = if (selectedTab == idx) FontWeight.SemiBold else FontWeight.Normal
                                    )
                                },
                                colors = NavigationBarItemDefaults.colors(
                                    selectedIconColor = SignalBlue,
                                    selectedTextColor = SignalBlue,
                                    unselectedIconColor = InkMuted,
                                    unselectedTextColor = InkMuted,
                                    indicatorColor = Color(0xFFEFF6FF)
                                )
                            )
                        }
                    }
                }
            }
        }
    ) { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .padding(horizontal = 16.dp, vertical = 12.dp)
        ) {
            // Top Identity Bar
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Image(
                        painter = painterResource(id = R.drawable.divine_logo),
                        contentDescription = "DivineVpn Logo",
                        modifier = Modifier.size(34.dp)
                    )
                    Spacer(Modifier.width(10.dp))
                    Column {
                        Text("DivineVpn", color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 16.5.sp)
                        Text(
                            text = uiState.settings.engine.displayName,
                            color = InkMuted,
                            fontSize = 11.sp,
                            style = MonoStyle
                        )
                    }
                }

                val isProtected = vpnStatus == VpnStatus.CONNECTED
                Surface(
                    color = if (isProtected) Color(0xFFECFDF5) else TrackSurface,
                    shape = RoundedCornerShape(8.dp),
                    border = BorderStroke(1.dp, if (isProtected) Color(0xFFA7F3D0) else BorderHairline)
                ) {
                    Row(
                        modifier = Modifier.padding(horizontal = 9.dp, vertical = 5.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        Box(
                            modifier = Modifier
                                .size(7.dp)
                                .clip(CircleShape)
                                .background(
                                    when (vpnStatus) {
                                        VpnStatus.CONNECTED -> SignalEmerald
                                        VpnStatus.CONNECTING, VpnStatus.RECONNECTING -> SignalAmber
                                        VpnStatus.DISCONNECTED -> InkMuted
                                    }
                                )
                        )
                        Text(
                            text = if (reconnectCount > 0) "RECOVERED ×$reconnectCount" else "WATCHDOG ON",
                            color = if (isProtected) SignalEmerald else InkSecondary,
                            fontSize = 10.sp,
                            fontWeight = FontWeight.Bold,
                            style = MonoStyle
                        )
                    }
                }
            }

            if (uiState.isBusy) {
                LinearProgressIndicator(
                    modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
                    color = SignalBlue,
                    trackColor = BorderHairline
                )
            }

            uiState.availableUpdate?.let { upd ->
                Surface(
                    color = Color(0xFFEFF6FF),
                    shape = RoundedCornerShape(10.dp),
                    border = BorderStroke(1.dp, Color(0xFF93C5FD)),
                    modifier = Modifier.fillMaxWidth().padding(top = 8.dp)
                ) {
                    Row(
                        modifier = Modifier.padding(horizontal = 12.dp, vertical = 9.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Icon(Icons.Default.SystemUpdate, null, tint = SignalBlue, modifier = Modifier.size(18.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                "Update v${upd.latestVersion} available",
                                color = Color(0xFF1E3A8A),
                                fontWeight = FontWeight.Bold,
                                fontSize = 12.5.sp
                            )
                            Text(
                                "Current v${upd.currentVersion}",
                                color = Color(0xFF1D4ED8),
                                fontSize = 11.sp,
                                style = MonoStyle
                            )
                        }
                        TextButton(onClick = { controller.dismissUpdateBanner() }) {
                            Text("Later", fontSize = 12.sp, color = InkSecondary)
                        }
                        Button(
                            onClick = { onOpenUrl(upd.assetDownloadUrl ?: upd.releaseUrl) },
                            colors = ButtonDefaults.buttonColors(containerColor = SignalBlue, contentColor = Color.White),
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp),
                            shape = RoundedCornerShape(7.dp)
                        ) {
                            Text("Update", fontSize = 12.sp)
                        }
                    }
                }
            }

            val feedback = lastError ?: uiState.bannerMessage
            if (!feedback.isNullOrBlank()) {
                Surface(
                    color = if (lastError != null) Color(0xFFFEF2F2) else Color(0xFFEFF6FF),
                    shape = RoundedCornerShape(8.dp),
                    border = BorderStroke(1.dp, if (lastError != null) Color(0xFFFECACA) else Color(0xFFBFDBFE)),
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(top = 8.dp)
                        .clickable { controller.clearBanner() }
                ) {
                    Text(
                        text = feedback,
                        color = if (lastError != null) SignalCrimson else SignalBlue,
                        fontSize = 12.sp,
                        modifier = Modifier.padding(10.dp)
                    )
                }
            }

            Spacer(Modifier.height(12.dp))

            val activeOverviewProfile = if (vpnStatus != VpnStatus.DISCONNECTED && !activeProfileId.isNullOrBlank()) {
                uiState.profiles.firstOrNull { it.id == activeProfileId } ?: uiState.selectedProfile
            } else {
                uiState.selectedProfile
            }

            when (selectedTab) {
                0 -> OverviewTab(
                    vpnStatus = vpnStatus,
                    selectedProfile = activeOverviewProfile,
                    serverCount = uiState.profiles.size,
                    settings = uiState.settings,
                    downBps = downBps,
                    upBps = upBps,
                    totalBytes = totalBytes,
                    durationSec = durationSec,
                    realDelay = realDelay,
                    downHistory = downHistory,
                    upHistory = upHistory,
                    batteryUnrestricted = batteryOk,
                    onToggleVpn = onToggleVpn,
                    onOpenServerPicker = { showServerPickerSheet = true },
                    onPasteAndConnect = ::pasteAndConnect,
                    onScanQr = { showQrScanner = true },
                    onConnectFastest = { controller.pingAndSelectFastest(onEnsureConnect) },
                    onTestDelay = { controller.testRealDelay() },
                    onFixBattery = {
                        onRequestBatteryUnrestricted()
                        batteryOk = isBatteryUnrestricted()
                    },
                    onOpenBypass = {
                        selectedTab = 2
                        controller.loadInstalledAppsIfEmpty()
                    },
                    onChangeRouting = { mode ->
                        controller.updateSettings { it.copy(routingMode = mode) }
                    }
                )

                1 -> ServersTab(
                    profiles = uiState.profiles,
                    selectedId = uiState.selectedProfile?.id,
                    isTunnelConnected = vpnStatus == VpnStatus.CONNECTED,
                    onSelect = { controller.selectServer(it) },
                    onDelete = { controller.deleteServer(it) },
                    onShowQr = { qrProfile = it },
                    onPasteClipboard = ::pasteClipboardOnly,
                    onScanQr = { showQrScanner = true },
                    onImportText = { controller.importConfigs(it) },
                    onPingAll = { controller.pingAllServers() },
                    onSortByPing = { controller.sortServersByPing() },
                    onRemoveFailed = { controller.removeUnreachableServers() }
                )

                2 -> BypassTab(
                    settings = uiState.settings,
                    installedApps = uiState.installedApps,
                    domainInputError = uiState.domainInputError,
                    onClearDomainError = { controller.clearDomainInputError() },
                    onAddDomain = { dom, sub, note -> controller.addDomainBypass(dom, sub, note) },
                    onToggleDomain = { id, en -> controller.toggleDomainBypass(id, en) },
                    onRemoveDomain = { id -> controller.removeDomainBypass(id) },
                    onToggleApp = { pkg -> controller.toggleAppBypass(pkg) }
                )

                3 -> SubscriptionsTab(
                    subscriptions = uiState.subscriptions,
                    profiles = uiState.profiles,
                    onAddOrUpdate = { url, name, existingId -> controller.addOrUpdateSubscription(url, name, existingId) },
                    onDelete = { controller.deleteSubscription(it) }
                )

                4 -> LogsAndSettingsTab(
                    logs = logs,
                    configPreviewJson = uiState.configPreviewJson,
                    settings = uiState.settings,
                    currentVersion = uiState.currentVersion,
                    shareLanIps = uiState.shareLanIps,
                    batteryUnrestricted = batteryOk,
                    onRequestBatteryUnrestricted = {
                        onRequestBatteryUnrestricted()
                        batteryOk = isBatteryUnrestricted()
                    },
                    onRefreshShareIps = { controller.refreshShareIps() },
                    onCheckUpdates = { controller.checkForUpdatesManual() },
                    onSaveSettings = { controller.updateSettings { _ -> it } },
                    onExportBackup = { controller.exportBackupJson() },
                    onRestoreBackup = { controller.restoreBackupJson(it) },
                    onClearLogs = { VpnRuntimeState.clearLogs() }
                )
            }
        }
    }

    if (showServerPickerSheet) {
        ModalBottomSheet(
            onDismissRequest = { showServerPickerSheet = false },
            containerColor = PanelSurface
        ) {
            Column(modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Switch Server", color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 17.sp)
                    TextButton(onClick = {
                        showServerPickerSheet = false
                        selectedTab = 1
                    }) {
                        Text("Manage All", color = SignalBlue)
                    }
                }
                Spacer(Modifier.height(6.dp))
                if (uiState.profiles.isEmpty()) {
                    Text(
                        "No servers saved yet. Tap Paste & Connect on the home screen.",
                        color = InkMuted,
                        fontSize = 13.sp,
                        modifier = Modifier.padding(vertical = 20.dp)
                    )
                } else {
                    LazyColumn(
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                        modifier = Modifier.heightIn(max = 380.dp)
                    ) {
                        items(uiState.profiles, key = { it.id }) { p ->
                            val isSel = p.id == uiState.selectedProfile?.id
                            val (pBg, pFg) = protocolColors(p)
                            Surface(
                                color = if (isSel) Color(0xFFEFF6FF) else SubCardSurface,
                                shape = RoundedCornerShape(10.dp),
                                border = BorderStroke(1.dp, if (isSel) SignalBlue else BorderHairline),
                                modifier = Modifier.fillMaxWidth().clickable {
                                    controller.selectServer(p.id)
                                    showServerPickerSheet = false
                                }
                            ) {
                                Row(modifier = Modifier.padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
                                    RadioButton(selected = isSel, onClick = {
                                        controller.selectServer(p.id)
                                        showServerPickerSheet = false
                                    })
                                    Column(modifier = Modifier.weight(1f)) {
                                        Text(p.name, color = InkPrimary, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                        Text(p.endpointDisplay, color = InkMuted, fontSize = 11.sp, style = MonoStyle)
                                    }
                                    Surface(color = pBg, shape = RoundedCornerShape(5.dp)) {
                                        Text(p.protocolBadge, color = pFg, fontSize = 10.sp, fontWeight = FontWeight.Bold, style = MonoStyle, modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp))
                                    }
                                }
                            }
                        }
                    }
                }
                Spacer(Modifier.height(20.dp))
            }
        }
    }

    qrProfile?.let { profile ->
        QrCodeDialog(profile = profile, onDismiss = { qrProfile = null })
    }

    if (showQrScanner) {
        QrScannerDialog(
            onScanned = { scanned ->
                showQrScanner = false
                controller.importScannedQr(scanned, autoSelect = true)
            },
            onDismiss = { showQrScanner = false }
        )
    }
}

@Composable
private fun OverviewTab(
    vpnStatus: VpnStatus,
    selectedProfile: ServerProfile?,
    serverCount: Int,
    settings: AppSettings,
    downBps: Long,
    upBps: Long,
    totalBytes: Long,
    durationSec: Long,
    realDelay: Int?,
    downHistory: List<Float>,
    upHistory: List<Float>,
    batteryUnrestricted: Boolean,
    onToggleVpn: () -> Unit,
    onOpenServerPicker: () -> Unit,
    onPasteAndConnect: () -> Unit,
    onScanQr: () -> Unit,
    onConnectFastest: () -> Unit,
    onTestDelay: () -> Unit,
    onFixBattery: () -> Unit,
    onOpenBypass: () -> Unit,
    onChangeRouting: (RoutingMode) -> Unit
) {
    val ringColor by animateColorAsState(
        when (vpnStatus) {
            VpnStatus.CONNECTED -> SignalEmerald
            VpnStatus.CONNECTING, VpnStatus.RECONNECTING -> SignalAmber
            VpnStatus.DISCONNECTED -> SignalBlue
        },
        label = "ringColor"
    )
    val haloColor by animateColorAsState(
        when (vpnStatus) {
            VpnStatus.CONNECTED -> Color(0xFFDCFCE7)
            VpnStatus.CONNECTING, VpnStatus.RECONNECTING -> Color(0xFFFEF3C7)
            VpnStatus.DISCONNECTED -> Color(0xFFE0F2FE)
        },
        label = "haloColor"
    )

    val infiniteTransition = rememberInfiniteTransition(label = "pulse")
    val pulseScale by infiniteTransition.animateFloat(
        initialValue = 1.0f,
        targetValue = if (vpnStatus == VpnStatus.CONNECTING || vpnStatus == VpnStatus.RECONNECTING) 1.08f
        else if (vpnStatus == VpnStatus.CONNECTED) 1.03f else 1.0f,
        animationSpec = infiniteRepeatable(
            animation = tween(1200, easing = FastOutSlowInEasing),
            repeatMode = RepeatMode.Reverse
        ),
        label = "pulseScale"
    )

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        // Optional Battery Optimization Advisory on Android
        if (!batteryUnrestricted) {
            Surface(
                color = Color(0xFFFFFBEB),
                shape = RoundedCornerShape(10.dp),
                border = BorderStroke(1.dp, Color(0xFFFDE68A)),
                modifier = Modifier.fillMaxWidth().clickable { onFixBattery() }
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 9.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Icon(Icons.Default.BatteryAlert, null, tint = SignalAmber, modifier = Modifier.size(18.dp))
                    Text(
                        "Tap to allow unrestricted background battery so Android keeps VPN alive.",
                        color = Color(0xFF92400E),
                        fontSize = 11.5.sp,
                        modifier = Modifier.weight(1f)
                    )
                }
            }
        }

        // Centerpiece Tactile Connect Hub Card
        Surface(
            color = PanelSurface,
            shape = RoundedCornerShape(18.dp),
            border = BorderStroke(1.dp, BorderHairline),
            shadowElevation = 2.dp,
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(
                modifier = Modifier.padding(horizontal = 18.dp, vertical = 20.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(14.dp)
            ) {
                // Concentric Hardware Connect Orb
                Box(
                    modifier = Modifier.size(184.dp),
                    contentAlignment = Alignment.Center
                ) {
                    // Ambient outer halo
                    Box(
                        modifier = Modifier
                            .size(176.dp)
                            .scale(pulseScale)
                            .clip(CircleShape)
                            .background(haloColor)
                    )
                    // Elevated main tactile disc
                    Surface(
                        color = PanelSurface,
                        shape = CircleShape,
                        border = BorderStroke(3.5.dp, ringColor),
                        shadowElevation = 6.dp,
                        modifier = Modifier
                            .size(148.dp)
                            .clip(CircleShape)
                            .clickable { onToggleVpn() }
                    ) {
                        Column(
                            modifier = Modifier.fillMaxSize(),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.Center
                        ) {
                            Icon(
                                imageVector = if (vpnStatus == VpnStatus.CONNECTED) Icons.Default.VerifiedUser else Icons.Default.Shield,
                                contentDescription = "Toggle VPN",
                                tint = ringColor,
                                modifier = Modifier.size(34.dp)
                            )
                            Spacer(Modifier.height(6.dp))
                            Text(
                                text = when (vpnStatus) {
                                    VpnStatus.CONNECTED -> "CONNECTED"
                                    VpnStatus.CONNECTING -> "CONNECTING"
                                    VpnStatus.RECONNECTING -> "RECOVERING"
                                    VpnStatus.DISCONNECTED -> "CONNECT"
                                },
                                color = InkPrimary,
                                fontWeight = FontWeight.Bold,
                                fontSize = 13.5.sp,
                                style = MonoStyle
                            )
                            Spacer(Modifier.height(2.dp))
                            Text(
                                text = when (vpnStatus) {
                                    VpnStatus.CONNECTED -> formatDuration(durationSec)
                                    VpnStatus.CONNECTING, VpnStatus.RECONNECTING -> "Please wait…"
                                    VpnStatus.DISCONNECTED -> "Tap to start"
                                },
                                color = InkMuted,
                                fontSize = 11.sp,
                                style = MonoStyle
                            )
                        }
                    }
                }

                // Inline Quick Server Picker Card
                Surface(
                    color = SubCardSurface,
                    shape = RoundedCornerShape(12.dp),
                    border = BorderStroke(1.dp, BorderHairline),
                    modifier = Modifier.fillMaxWidth().clickable { onOpenServerPicker() }
                ) {
                    Row(
                        modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                Text(
                                    text = selectedProfile?.name ?: "Select or Paste a Server",
                                    color = InkPrimary,
                                    fontWeight = FontWeight.SemiBold,
                                    fontSize = 14.sp,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                    modifier = Modifier.weight(1f, fill = false)
                                )
                                if (selectedProfile != null) {
                                    val (pBg, pFg) = protocolColors(selectedProfile)
                                    Surface(color = pBg, shape = RoundedCornerShape(5.dp)) {
                                        Text(
                                            selectedProfile.protocolBadge,
                                            color = pFg,
                                            fontSize = 9.5.sp,
                                            fontWeight = FontWeight.Bold,
                                            style = MonoStyle,
                                            modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                                        )
                                    }
                                }
                            }
                            Text(
                                text = selectedProfile?.endpointDisplay ?: "$serverCount server(s) available",
                                color = InkMuted,
                                fontSize = 11.5.sp,
                                style = MonoStyle
                            )
                        }
                        Icon(Icons.Default.ExpandMore, "Switch Server", tint = InkSecondary)
                    }
                }

                // 1-Tap Action Strip
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Button(
                        onClick = onPasteAndConnect,
                        colors = ButtonDefaults.buttonColors(containerColor = SignalBlue, contentColor = Color.White),
                        shape = RoundedCornerShape(9.dp),
                        contentPadding = PaddingValues(horizontal = 8.dp, vertical = 9.dp),
                        modifier = Modifier.weight(1f)
                    ) {
                        Icon(Icons.Default.ContentPasteGo, null, modifier = Modifier.size(15.dp))
                        Spacer(Modifier.width(4.dp))
                        Text("Paste", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
                    }
                    OutlinedButton(
                        onClick = onScanQr,
                        border = BorderStroke(1.dp, SignalBlue),
                        shape = RoundedCornerShape(9.dp),
                        contentPadding = PaddingValues(horizontal = 8.dp, vertical = 9.dp),
                        modifier = Modifier.weight(1f)
                    ) {
                        Icon(Icons.Default.QrCodeScanner, null, tint = SignalBlue, modifier = Modifier.size(15.dp))
                        Spacer(Modifier.width(4.dp))
                        Text("Scan QR", color = SignalBlue, fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
                    }
                    OutlinedButton(
                        onClick = onConnectFastest,
                        border = BorderStroke(1.dp, BorderHairline),
                        shape = RoundedCornerShape(9.dp),
                        contentPadding = PaddingValues(horizontal = 8.dp, vertical = 9.dp)
                    ) {
                        Icon(Icons.Default.Bolt, null, tint = SignalEmerald, modifier = Modifier.size(15.dp))
                        Spacer(Modifier.width(3.dp))
                        Text("Fast", color = InkPrimary, fontSize = 11.5.sp, maxLines = 1)
                    }
                    OutlinedButton(
                        onClick = onTestDelay,
                        border = BorderStroke(1.dp, BorderHairline),
                        shape = RoundedCornerShape(9.dp),
                        contentPadding = PaddingValues(horizontal = 8.dp, vertical = 9.dp)
                    ) {
                        Icon(Icons.Default.Speed, null, tint = SignalAmber, modifier = Modifier.size(15.dp))
                        Spacer(Modifier.width(3.dp))
                        Text(
                            realDelay?.let { if (it > 0) "${it}ms" else "Fail" } ?: "Ping",
                            color = InkPrimary,
                            fontSize = 11.5.sp,
                            style = MonoStyle,
                            maxLines = 1
                        )
                    }
                }
            }
        }

        // Live Throughput Sparkline + 4-Column Divided Readout Strip
        Surface(
            color = PanelSurface,
            shape = RoundedCornerShape(14.dp),
            border = BorderStroke(1.dp, BorderHairline),
            shadowElevation = 1.dp,
            modifier = Modifier.fillMaxWidth()
        ) {
            Column {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, top = 12.dp, bottom = 4.dp),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Live Throughput", color = InkPrimary, fontWeight = FontWeight.SemiBold, fontSize = 13.sp)
                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                            Box(Modifier.size(7.dp).clip(CircleShape).background(SignalEmerald))
                            Text("Down", color = InkMuted, fontSize = 11.sp)
                        }
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                            Box(Modifier.size(7.dp).clip(CircleShape).background(SignalBlue))
                            Text("Up", color = InkMuted, fontSize = 11.sp)
                        }
                    }
                }

                TrafficSparklineCanvas(
                    downSamples = downHistory,
                    upSamples = upHistory,
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(72.dp)
                        .padding(horizontal = 16.dp, vertical = 4.dp)
                )

                HorizontalDivider(color = BorderHairline, thickness = 1.dp)

                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .background(SubCardSurface)
                        .padding(vertical = 11.dp, horizontal = 8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    DividedMetric(Modifier.weight(1f), "DOWN", "${formatBytes(downBps)}/s", SignalEmerald)
                    VerticalDivider(Modifier.height(28.dp), color = BorderHairline)
                    DividedMetric(Modifier.weight(1f), "UP", "${formatBytes(upBps)}/s", SignalBlue)
                    VerticalDivider(Modifier.height(28.dp), color = BorderHairline)
                    DividedMetric(Modifier.weight(1f), "DATA", formatBytes(totalBytes), InkPrimary)
                    VerticalDivider(Modifier.height(28.dp), color = BorderHairline)
                    DividedMetric(
                        Modifier.weight(1f),
                        "DELAY",
                        realDelay?.let { if (it > 0) "$it ms" else "Timeout" } ?: "—",
                        SignalAmber
                    )
                }
            }
        }

        // Segmented Routing Policy + Bypass Summary
        Surface(
            color = PanelSurface,
            shape = RoundedCornerShape(14.dp),
            border = BorderStroke(1.dp, BorderHairline),
            shadowElevation = 1.dp,
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(9.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Routing Policy", color = InkPrimary, fontWeight = FontWeight.SemiBold, fontSize = 13.sp)
                    Text(
                        text = "${settings.bypassDomains.count { it.enabled }} sites · ${settings.bypassedPackages.size} apps →",
                        color = SignalBlue,
                        fontSize = 11.5.sp,
                        fontWeight = FontWeight.Medium,
                        style = MonoStyle,
                        modifier = Modifier.clickable { onOpenBypass() }
                    )
                }

                Surface(color = TrackSurface, shape = RoundedCornerShape(9.dp), border = BorderStroke(1.dp, BorderHairline)) {
                    Row(modifier = Modifier.fillMaxWidth().padding(3.dp)) {
                        listOf(
                            RoutingMode.BYPASS_IRAN to "Bypass Iran",
                            RoutingMode.GLOBAL to "Global",
                            RoutingMode.DIRECT to "Direct"
                        ).forEach { (mode, label) ->
                            val active = settings.routingMode == mode
                            Surface(
                                color = if (active) PanelSurface else Color.Transparent,
                                shape = RoundedCornerShape(7.dp),
                                shadowElevation = if (active) 1.dp else 0.dp,
                                modifier = Modifier
                                    .weight(1f)
                                    .clickable { onChangeRouting(mode) }
                            ) {
                                Box(modifier = Modifier.padding(vertical = 8.dp), contentAlignment = Alignment.Center) {
                                    Text(
                                        text = label,
                                        color = if (active) InkPrimary else InkSecondary,
                                        fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                                        fontSize = 12.sp
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun TrafficSparklineCanvas(
    downSamples: List<Float>,
    upSamples: List<Float>,
    modifier: Modifier = Modifier
) {
    Canvas(modifier = modifier) {
        val w = size.width
        val h = size.height
        if (w <= 4f || h <= 4f) return@Canvas

        for (i in 1..2) {
            val y = h * (i / 3f)
            drawLine(BorderHairline, Offset(0f, y), Offset(w, y), strokeWidth = 1f)
        }

        val maxVal = maxOf(
            1024f,
            (downSamples.maxOrNull() ?: 0f),
            (upSamples.maxOrNull() ?: 0f)
        ) * 1.15f

        fun drawSeries(samples: List<Float>, strokeColor: Color, alpha: Float) {
            if (samples.size < 2) return
            val stepX = w / (samples.size - 1).coerceAtLeast(1)
            val linePath = Path()
            val fillPath = Path()
            samples.forEachIndexed { idx, v ->
                val x = idx * stepX
                val norm = (v / maxVal).coerceIn(0f, 1f)
                val y = h - 4f - norm * (h - 10f)
                if (idx == 0) {
                    linePath.moveTo(x, y)
                    fillPath.moveTo(x, h)
                    fillPath.lineTo(x, y)
                } else {
                    linePath.lineTo(x, y)
                    fillPath.lineTo(x, y)
                }
                if (idx == samples.lastIndex) {
                    fillPath.lineTo(x, h)
                    fillPath.close()
                }
            }
            drawPath(
                path = fillPath,
                brush = Brush.verticalGradient(listOf(strokeColor.copy(alpha = alpha), Color.Transparent))
            )
            drawPath(
                path = linePath,
                color = strokeColor,
                style = Stroke(width = 4f, cap = StrokeCap.Round, join = StrokeJoin.Round)
            )
        }

        drawSeries(upSamples, SignalBlue, 0.14f)
        drawSeries(downSamples, SignalEmerald, 0.20f)
    }
}

@Composable
private fun DividedMetric(modifier: Modifier, label: String, value: String, color: Color) {
    Column(modifier = modifier.padding(horizontal = 6.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Text(label, color = InkMuted, fontSize = 9.5.sp, fontWeight = FontWeight.Bold)
        Spacer(Modifier.height(2.dp))
        Text(value, color = color, fontWeight = FontWeight.Bold, fontSize = 12.sp, style = MonoStyle, maxLines = 1)
    }
}

@Composable
private fun ServersTab(
    profiles: List<ServerProfile>,
    selectedId: String?,
    isTunnelConnected: Boolean,
    onSelect: (String) -> Unit,
    onDelete: (String) -> Unit,
    onShowQr: (ServerProfile) -> Unit,
    onPasteClipboard: () -> Unit,
    onScanQr: () -> Unit,
    onImportText: (String) -> Unit,
    onPingAll: () -> Unit,
    onSortByPing: () -> Unit,
    onRemoveFailed: () -> Unit
) {
    var manualOpen by remember { mutableStateOf(false) }
    var manualInput by remember { mutableStateOf("") }
    var search by remember { mutableStateOf("") }
    val failedCount = profiles.count { it.latencyMs != null && it.latencyMs <= 0 }

    Column(modifier = Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            Button(
                onClick = onPasteClipboard,
                colors = ButtonDefaults.buttonColors(containerColor = InkPrimary, contentColor = Color.White),
                shape = RoundedCornerShape(8.dp),
                modifier = Modifier.weight(1f)
            ) {
                Text("Paste", fontSize = 12.sp, maxLines = 1)
            }
            OutlinedButton(
                onClick = onScanQr,
                border = BorderStroke(1.dp, SignalBlue),
                shape = RoundedCornerShape(8.dp),
                modifier = Modifier.weight(1f)
            ) {
                Icon(Icons.Default.QrCodeScanner, null, tint = SignalBlue, modifier = Modifier.size(15.dp))
                Spacer(Modifier.width(4.dp))
                Text("Scan QR", color = SignalBlue, fontSize = 12.sp, maxLines = 1)
            }
            OutlinedButton(onClick = { manualOpen = !manualOpen }, border = BorderStroke(1.dp, BorderHairline), shape = RoundedCornerShape(8.dp)) {
                Text(if (manualOpen) "Close" else "Manual", color = InkPrimary, fontSize = 12.sp, maxLines = 1)
            }
        }

        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            OutlinedButton(onClick = onPingAll, border = BorderStroke(1.dp, BorderHairline), shape = RoundedCornerShape(8.dp)) {
                Text("Ping All", color = InkPrimary, fontSize = 12.sp, maxLines = 1)
            }
            OutlinedButton(
                onClick = onSortByPing,
                border = BorderStroke(1.dp, BorderHairline),
                shape = RoundedCornerShape(8.dp)
            ) {
                Text("Sort", color = InkPrimary, fontSize = 12.sp, maxLines = 1)
            }
            OutlinedButton(
                onClick = onRemoveFailed,
                enabled = profiles.isNotEmpty(),
                border = BorderStroke(1.dp, if (failedCount > 0) SignalCrimson else BorderHairline),
                shape = RoundedCornerShape(8.dp),
                modifier = Modifier.weight(1f)
            ) {
                Text(
                    text = if (failedCount > 0) "Remove Failed ($failedCount)" else "Remove Failed",
                    color = if (failedCount > 0) SignalCrimson else InkPrimary,
                    fontSize = 12.sp,
                    maxLines = 1
                )
            }
        }

        if (manualOpen) {
            Surface(color = PanelSurface, shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, BorderHairline)) {
                Row(modifier = Modifier.padding(10.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(
                        value = manualInput,
                        onValueChange = { manualInput = it },
                        placeholder = { Text("vless://, vmess://, trojan://, hy2://, wg://…", fontSize = 12.sp) },
                        singleLine = true,
                        modifier = Modifier.weight(1f)
                    )
                    Button(
                        onClick = {
                            if (manualInput.isNotBlank()) {
                                onImportText(manualInput)
                                manualInput = ""
                                manualOpen = false
                            }
                        },
                        shape = RoundedCornerShape(8.dp)
                    ) { Text("Add") }
                }
            }
        }

        OutlinedTextField(
            value = search,
            onValueChange = { search = it },
            placeholder = { Text("Search servers, hosts, or protocols…", fontSize = 12.sp) },
            singleLine = true,
            modifier = Modifier.fillMaxWidth()
        )

        val filtered = profiles.filter {
            search.isBlank() ||
                it.name.contains(search, true) ||
                it.server.contains(search, true) ||
                it.protocolBadge.contains(search, true)
        }

        if (filtered.isEmpty()) {
            Surface(color = PanelSurface, shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, BorderHairline)) {
                Column(modifier = Modifier.fillMaxWidth().padding(24.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                    Text("No Servers Imported", color = InkPrimary, fontWeight = FontWeight.SemiBold, fontSize = 15.sp)
                    Spacer(Modifier.height(4.dp))
                    Text("Paste a share link from your clipboard or add a subscription.", color = InkMuted, fontSize = 12.5.sp)
                }
            }
        } else {
            LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.weight(1f)) {
                items(filtered, key = { it.id }) { p ->
                    val isSel = p.id == selectedId
                    val (pBg, pFg) = protocolColors(p)
                    Surface(
                        color = PanelSurface,
                        shape = RoundedCornerShape(12.dp),
                        border = BorderStroke(if (isSel) 1.5.dp else 1.dp, if (isSel) SignalBlue else BorderHairline),
                        shadowElevation = 1.dp,
                        modifier = Modifier.fillMaxWidth().clickable { onSelect(p.id) }
                    ) {
                        Row(modifier = Modifier.padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
                            RadioButton(selected = isSel, onClick = { onSelect(p.id) })
                            Column(modifier = Modifier.weight(1f)) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Text(
                                        p.name,
                                        color = InkPrimary,
                                        fontWeight = FontWeight.SemiBold,
                                        fontSize = 14.sp,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                        modifier = Modifier.weight(1f, fill = false)
                                    )
                                    Spacer(Modifier.width(6.dp))
                                    Surface(color = pBg, shape = RoundedCornerShape(5.dp)) {
                                        Text(
                                            p.protocolBadge,
                                            color = pFg,
                                            fontSize = 10.sp,
                                            fontWeight = FontWeight.Bold,
                                            style = MonoStyle,
                                            modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                                        )
                                    }
                                    if (isSel) {
                                        Spacer(Modifier.width(6.dp))
                                        Surface(
                                            color = if (isTunnelConnected) Color(0xFFECFDF5) else Color(0xFFEFF6FF),
                                            shape = RoundedCornerShape(5.dp)
                                        ) {
                                            Text(
                                                text = if (isTunnelConnected) "Active" else "Selected",
                                                color = if (isTunnelConnected) SignalEmerald else SignalBlue,
                                                fontSize = 10.sp,
                                                fontWeight = FontWeight.Bold,
                                                style = MonoStyle,
                                                modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                                            )
                                        }
                                    }
                                }
                                Text(p.endpointDisplay, color = InkMuted, fontSize = 11.5.sp, style = MonoStyle)
                            }
                            p.latencyMs?.let { ms ->
                                Surface(
                                    color = when {
                                        ms <= 0 -> Color(0xFFFEF2F2)
                                        ms < 200 -> Color(0xFFECFDF5)
                                        else -> Color(0xFFFFFBEB)
                                    },
                                    shape = RoundedCornerShape(6.dp),
                                    modifier = Modifier.padding(horizontal = 4.dp)
                                ) {
                                    Text(
                                        text = if (ms > 0) "$ms ms" else "Timeout",
                                        color = when {
                                            ms <= 0 -> SignalCrimson
                                            ms < 200 -> SignalEmerald
                                            else -> SignalAmber
                                        },
                                        fontSize = 11.sp,
                                        fontWeight = FontWeight.Bold,
                                        style = MonoStyle,
                                        modifier = Modifier.padding(horizontal = 7.dp, vertical = 3.dp)
                                    )
                                }
                            }
                            IconButton(onClick = { onShowQr(p) }) {
                                Icon(Icons.Default.QrCode, "Show QR Code", tint = InkSecondary)
                            }
                            IconButton(onClick = { onDelete(p.id) }) {
                                Icon(Icons.Default.Delete, "Delete Server", tint = SignalCrimson)
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun BypassTab(
    settings: AppSettings,
    installedApps: List<InstalledAppInfo>,
    domainInputError: String?,
    onClearDomainError: () -> Unit,
    onAddDomain: (String, Boolean, String?) -> Boolean,
    onToggleDomain: (String, Boolean) -> Unit,
    onRemoveDomain: (String) -> Unit,
    onToggleApp: (String) -> Unit
) {
    var subTab by remember { mutableIntStateOf(0) }
    var domainInput by remember { mutableStateOf("") }
    var includeSubdomains by remember { mutableStateOf(true) }
    var domainNote by remember { mutableStateOf("") }
    var appSearch by remember { mutableStateOf("") }

    Column(modifier = Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Surface(color = TrackSurface, shape = RoundedCornerShape(9.dp), border = BorderStroke(1.dp, BorderHairline)) {
            Row(modifier = Modifier.fillMaxWidth().padding(3.dp)) {
                listOf(
                    0 to "Sites & Subdomains (${settings.bypassDomains.size})",
                    1 to "Apps (${settings.bypassedPackages.size})"
                ).forEach { (idx, label) ->
                    val active = subTab == idx
                    Surface(
                        color = if (active) PanelSurface else Color.Transparent,
                        shape = RoundedCornerShape(7.dp),
                        shadowElevation = if (active) 1.dp else 0.dp,
                        modifier = Modifier.weight(1f).clickable { subTab = idx }
                    ) {
                        Box(modifier = Modifier.padding(vertical = 8.dp), contentAlignment = Alignment.Center) {
                            Text(label, color = if (active) InkPrimary else InkSecondary, fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal, fontSize = 12.sp)
                        }
                    }
                }
            }
        }

        if (subTab == 0) {
            Surface(color = PanelSurface, shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, BorderHairline), shadowElevation = 1.dp) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    OutlinedTextField(
                        value = domainInput,
                        onValueChange = { domainInput = it; onClearDomainError() },
                        placeholder = { Text("Domain or URL (e.g. bank.ir, https://sub.site.com)…", fontSize = 12.sp) },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                    Row(
                        modifier = Modifier.fillMaxWidth().clickable { includeSubdomains = !includeSubdomains },
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text("Include all subdomains (*.domain)", color = InkPrimary, fontSize = 13.sp)
                        Switch(checked = includeSubdomains, onCheckedChange = { includeSubdomains = it })
                    }
                    OutlinedTextField(
                        value = domainNote,
                        onValueChange = { domainNote = it },
                        placeholder = { Text("Label (optional)…", fontSize = 12.sp) },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                    if (!domainInputError.isNullOrBlank()) {
                        Text(domainInputError, color = SignalCrimson, fontSize = 12.sp)
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                        OutlinedButton(
                            onClick = { onAddDomain("ir", true, "Iran TLD") },
                            border = BorderStroke(1.dp, BorderHairline),
                            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp)
                        ) { Text("+ .ir", fontSize = 11.sp, color = SignalBlue) }
                        OutlinedButton(
                            onClick = { onAddDomain("local", true, "Local network") },
                            border = BorderStroke(1.dp, BorderHairline),
                            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp)
                        ) { Text("+ local", fontSize = 11.sp, color = SignalBlue) }
                        Spacer(Modifier.weight(1f))
                        Button(
                            onClick = {
                                if (onAddDomain(domainInput, includeSubdomains, domainNote)) {
                                    domainInput = ""
                                    domainNote = ""
                                }
                            },
                            colors = ButtonDefaults.buttonColors(containerColor = SignalBlue, contentColor = Color.White),
                            shape = RoundedCornerShape(8.dp)
                        ) { Text("Add Rule") }
                    }
                }
            }

            if (settings.bypassDomains.isEmpty()) {
                Text("No domain bypass rules configured yet.", color = InkMuted, fontSize = 12.5.sp)
            } else {
                LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.weight(1f)) {
                    items(settings.bypassDomains, key = { it.id }) { rule ->
                        Surface(
                            color = PanelSurface,
                            shape = RoundedCornerShape(10.dp),
                            border = BorderStroke(1.dp, BorderHairline),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Row(modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                                Switch(
                                    checked = rule.enabled,
                                    onCheckedChange = { onToggleDomain(rule.id, it) }
                                )
                                Spacer(Modifier.width(10.dp))
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(
                                        text = if (rule.includeSubdomains) "*.${rule.pattern} & ${rule.pattern}" else rule.pattern,
                                        color = InkPrimary,
                                        fontWeight = FontWeight.SemiBold,
                                        fontSize = 13.sp,
                                        style = MonoStyle
                                    )
                                    Text(
                                        text = buildString {
                                            append(if (rule.includeSubdomains) "DOMAIN + SUBDOMAINS" else "EXACT HOST")
                                            if (!rule.note.isNullOrBlank()) append(" · ${rule.note}")
                                        },
                                        color = SignalBlue,
                                        fontSize = 10.5.sp
                                    )
                                }
                                IconButton(onClick = { onRemoveDomain(rule.id) }) {
                                    Icon(Icons.Default.Delete, "Remove Domain Rule", tint = SignalCrimson)
                                }
                            }
                        }
                    }
                }
            }
        } else {
            Text(
                text = "Enabled apps bypass the VPN tunnel completely (ideal for local banking or streaming apps).",
                color = InkMuted,
                fontSize = 12.sp
            )
            OutlinedTextField(
                value = appSearch,
                onValueChange = { appSearch = it },
                placeholder = { Text("Search installed apps…", fontSize = 12.sp) },
                singleLine = true,
                modifier = Modifier.fillMaxWidth()
            )
            val filtered = installedApps.filter {
                appSearch.isBlank() || it.label.contains(appSearch, true) || it.packageName.contains(appSearch, true)
            }
            LazyColumn(verticalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.weight(1f)) {
                items(filtered, key = { it.packageName }) { app ->
                    val checked = settings.bypassedPackages.contains(app.packageName)
                    Surface(
                        color = PanelSurface,
                        shape = RoundedCornerShape(10.dp),
                        border = BorderStroke(1.dp, if (checked) SignalBlue else BorderHairline),
                        modifier = Modifier.fillMaxWidth().clickable { onToggleApp(app.packageName) }
                    ) {
                        Row(modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(app.label, color = InkPrimary, fontSize = 14.sp, fontWeight = FontWeight.Medium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Text(app.packageName, color = InkMuted, fontSize = 11.sp, style = MonoStyle, maxLines = 1)
                            }
                            Switch(checked = checked, onCheckedChange = { onToggleApp(app.packageName) })
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun SubscriptionsTab(
    subscriptions: List<SubscriptionGroup>,
    profiles: List<ServerProfile>,
    onAddOrUpdate: (String, String?, String?) -> Unit,
    onDelete: (String) -> Unit
) {
    var name by remember { mutableStateOf("") }
    var url by remember { mutableStateOf("") }

    Column(modifier = Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Surface(color = PanelSurface, shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, BorderHairline), shadowElevation = 1.dp) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = name,
                    onValueChange = { name = it },
                    placeholder = { Text("Label (optional)…", fontSize = 12.sp) },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                OutlinedTextField(
                    value = url,
                    onValueChange = { url = it },
                    placeholder = { Text("https://example.com/sub/…", fontSize = 12.sp) },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                Button(
                    onClick = {
                        if (url.isNotBlank()) {
                            onAddOrUpdate(url, name, null)
                            url = ""
                            name = ""
                        }
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = SignalBlue, contentColor = Color.White),
                    shape = RoundedCornerShape(8.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text("Add & Sync Subscription")
                }
            }
        }

        LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.weight(1f)) {
            items(subscriptions, key = { it.id }) { sub ->
                val count = profiles.count { it.subscriptionId == sub.id }
                Surface(
                    color = PanelSurface,
                    shape = RoundedCornerShape(10.dp),
                    border = BorderStroke(1.dp, BorderHairline),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Row(modifier = Modifier.padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(sub.name, color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 15.sp)
                            Text(sub.url, color = InkMuted, fontSize = 11.sp, style = MonoStyle, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text("$count servers", color = SignalBlue, fontSize = 12.sp, style = MonoStyle)
                        }
                        IconButton(onClick = { onAddOrUpdate(sub.url, sub.name, sub.id) }) {
                            Icon(Icons.Default.Refresh, "Refresh Subscription", tint = SignalBlue)
                        }
                        IconButton(onClick = { onDelete(sub.id) }) {
                            Icon(Icons.Default.Delete, "Delete Subscription", tint = SignalCrimson)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun LogsAndSettingsTab(
    logs: List<String>,
    configPreviewJson: String,
    settings: AppSettings,
    currentVersion: String,
    shareLanIps: List<String>,
    batteryUnrestricted: Boolean,
    onRequestBatteryUnrestricted: () -> Unit,
    onRefreshShareIps: () -> Unit,
    onCheckUpdates: () -> Unit,
    onSaveSettings: (AppSettings) -> Unit,
    onExportBackup: () -> String,
    onRestoreBackup: (String) -> Boolean,
    onClearLogs: () -> Unit
) {
    val context = LocalContext.current
    var remoteDns by remember(settings.remoteDns) { mutableStateOf(settings.remoteDns) }
    var directDns by remember(settings.directDns) { mutableStateOf(settings.directDns) }
    var mixedPortText by remember(settings.mixedPort) { mutableStateOf(settings.mixedPort.toString()) }
    var autoReconnect by remember(settings.autoReconnect) { mutableStateOf(settings.autoReconnect) }
    var autoFailover by remember(settings.autoFailover) { mutableStateOf(settings.autoFailover) }
    var killSwitch by remember(settings.killSwitch) { mutableStateOf(settings.killSwitch) }
    var enableTlsFragment by remember(settings.enableTlsFragment) { mutableStateOf(settings.enableTlsFragment) }
    val primaryHost = shareLanIps.firstOrNull() ?: "192.168.43.1"
    val effectivePort = mixedPortText.toIntOrNull()?.takeIf { it in 1024..65535 } ?: settings.mixedPort

    LazyColumn(modifier = Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        item {
            Surface(color = PanelSurface, shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, BorderHairline), shadowElevation = 1.dp) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("VPN Core Engine", color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 14.sp)
                    Text(
                        "Switch between sing-box (all protocols) and Xray-core (native VLESS/Reality/XHTTP/VMess)",
                        color = InkMuted,
                        fontSize = 11.5.sp
                    )
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        listOf(CoreEngine.SING_BOX to "sing-box", CoreEngine.XRAY to "Xray-core").forEach { (eng, label) ->
                            val selected = settings.engine == eng
                            OutlinedButton(
                                onClick = {
                                    onSaveSettings(
                                        settings.copy(
                                            engine = eng,
                                            remoteDns = remoteDns,
                                            directDns = directDns,
                                            mixedPort = effectivePort,
                                            autoReconnect = autoReconnect,
                                            autoFailover = autoFailover,
                                            killSwitch = killSwitch,
                                            enableTlsFragment = enableTlsFragment
                                        )
                                    )
                                },
                                modifier = Modifier.weight(1f),
                                colors = ButtonDefaults.outlinedButtonColors(
                                    containerColor = if (selected) SignalBlue else PanelSurface,
                                    contentColor = if (selected) Color.White else InkPrimary
                                ),
                                border = BorderStroke(1.dp, if (selected) SignalBlue else BorderHairline)
                            ) {
                                Text(label, fontWeight = FontWeight.SemiBold, fontSize = 12.5.sp)
                            }
                        }
                    }
                }
            }
        }
        item {
            Surface(color = PanelSurface, shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, BorderHairline), shadowElevation = 1.dp) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column {
                            Text("Resilience & Updates", color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 14.sp)
                            Text("Installed v$currentVersion", color = InkMuted, fontSize = 11.sp, style = MonoStyle)
                        }
                        OutlinedButton(onClick = onCheckUpdates, border = BorderStroke(1.dp, BorderHairline)) {
                            Text("Check Updates", fontSize = 12.sp, color = SignalBlue)
                        }
                    }
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                        Text("Auto-Reconnect Watchdog", color = InkPrimary, fontSize = 13.sp)
                        Switch(
                            checked = autoReconnect,
                            onCheckedChange = {
                                autoReconnect = it
                                onSaveSettings(
                                    settings.copy(
                                        remoteDns = remoteDns,
                                        directDns = directDns,
                                        mixedPort = effectivePort,
                                        autoReconnect = it,
                                        autoFailover = autoFailover,
                                        killSwitch = killSwitch,
                                        enableTlsFragment = enableTlsFragment
                                    )
                                )
                            }
                        )
                    }
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                        Text("Multi-Node Failover Pool", color = InkPrimary, fontSize = 13.sp)
                        Switch(
                            checked = autoFailover,
                            onCheckedChange = {
                                autoFailover = it
                                onSaveSettings(
                                    settings.copy(
                                        remoteDns = remoteDns,
                                        directDns = directDns,
                                        mixedPort = effectivePort,
                                        autoReconnect = autoReconnect,
                                        autoFailover = it,
                                        killSwitch = killSwitch,
                                        enableTlsFragment = enableTlsFragment
                                    )
                                )
                            }
                        )
                    }
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f).padding(end = 8.dp)) {
                            Text("Kill Switch", color = InkPrimary, fontSize = 13.sp, fontWeight = FontWeight.Medium)
                            Text(
                                "Block all internet if VPN drops unexpectedly until Disconnect",
                                color = InkMuted,
                                fontSize = 11.sp
                            )
                        }
                        Switch(
                            checked = killSwitch,
                            onCheckedChange = {
                                killSwitch = it
                                onSaveSettings(
                                    settings.copy(
                                        remoteDns = remoteDns,
                                        directDns = directDns,
                                        mixedPort = effectivePort,
                                        autoReconnect = autoReconnect,
                                        autoFailover = autoFailover,
                                        killSwitch = it,
                                        enableTlsFragment = enableTlsFragment
                                    )
                                )
                            }
                        )
                    }
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f).padding(end = 8.dp)) {
                            Text("TLS Fragment (DPI Bypass)", color = InkPrimary, fontSize = 13.sp, fontWeight = FontWeight.Medium)
                            Text(
                                "Split TLS ClientHello packets (sing-box only); enable if standard TLS is blocked",
                                color = InkMuted,
                                fontSize = 11.sp
                            )
                        }
                        Switch(
                            checked = enableTlsFragment,
                            onCheckedChange = {
                                enableTlsFragment = it
                                onSaveSettings(
                                    settings.copy(
                                        remoteDns = remoteDns,
                                        directDns = directDns,
                                        mixedPort = effectivePort,
                                        autoReconnect = autoReconnect,
                                        autoFailover = autoFailover,
                                        killSwitch = killSwitch,
                                        enableTlsFragment = it
                                    )
                                )
                            }
                        )
                    }
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text("OS Always-On & Block Mode", color = InkPrimary, fontSize = 12.5.sp)
                            Text("Optional system-level block without VPN", color = InkMuted, fontSize = 11.sp)
                        }
                        OutlinedButton(
                            onClick = {
                                runCatching {
                                    context.startActivity(Intent("android.settings.VPN_SETTINGS").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                                }
                            },
                            border = BorderStroke(1.dp, BorderHairline)
                        ) {
                            Text("VPN Settings", fontSize = 11.5.sp, color = SignalBlue)
                        }
                    }
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text("Background Keep-Alive", color = InkPrimary, fontSize = 13.sp)
                            Text(
                                if (batteryUnrestricted) "Unrestricted (Doze exempt)" else "Restricted — tap to exempt",
                                color = if (batteryUnrestricted) SignalEmerald else SignalAmber,
                                fontSize = 11.sp
                            )
                        }
                        if (!batteryUnrestricted) {
                            OutlinedButton(onClick = onRequestBatteryUnrestricted, border = BorderStroke(1.dp, BorderHairline)) {
                                Text("Allow", fontSize = 12.sp, color = SignalBlue)
                            }
                        }
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedTextField(
                            value = remoteDns,
                            onValueChange = { remoteDns = it },
                            label = { Text("Remote DoH") },
                            singleLine = true,
                            modifier = Modifier.weight(1f)
                        )
                        OutlinedTextField(
                            value = directDns,
                            onValueChange = { directDns = it },
                            label = { Text("Direct DNS") },
                            singleLine = true,
                            modifier = Modifier.weight(1f)
                        )
                    }
                    Button(
                        onClick = {
                            onSaveSettings(
                                settings.copy(
                                    remoteDns = remoteDns,
                                    directDns = directDns,
                                    mixedPort = effectivePort,
                                    autoReconnect = autoReconnect,
                                    autoFailover = autoFailover,
                                    killSwitch = killSwitch,
                                    enableTlsFragment = enableTlsFragment
                                )
                            )
                        },
                        colors = ButtonDefaults.buttonColors(containerColor = InkPrimary, contentColor = Color.White),
                        shape = RoundedCornerShape(8.dp)
                    ) {
                        Text("Save Settings")
                    }
                }
            }
        }

        item {
            Surface(color = PanelSurface, shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, BorderHairline), shadowElevation = 1.dp) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text("Hotspot & LAN VPN Share", color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 14.sp)
                            Text("Let devices on your Hotspot or Wi-Fi use this VPN", color = InkMuted, fontSize = 11.5.sp)
                        }
                        Switch(
                            checked = settings.shareVpnOnHotspot,
                            onCheckedChange = { enabled ->
                                onSaveSettings(settings.copy(shareVpnOnHotspot = enabled, mixedPort = effectivePort))
                                onRefreshShareIps()
                            }
                        )
                    }

                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                        OutlinedTextField(
                            value = mixedPortText,
                            onValueChange = { mixedPortText = it.filter { ch -> ch.isDigit() } },
                            label = { Text("HTTP / SOCKS5 Port") },
                            singleLine = true,
                            modifier = Modifier.weight(1f)
                        )
                        OutlinedButton(
                            onClick = {
                                onSaveSettings(settings.copy(mixedPort = effectivePort))
                                onRefreshShareIps()
                            },
                            border = BorderStroke(1.dp, BorderHairline),
                            shape = RoundedCornerShape(8.dp)
                        ) {
                            Text("Apply Port", color = InkPrimary, fontSize = 12.sp)
                        }
                    }

                    Surface(color = SubCardSurface, shape = RoundedCornerShape(10.dp), border = BorderStroke(1.dp, BorderHairline)) {
                        Column(modifier = Modifier.fillMaxWidth().padding(12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.SpaceBetween,
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Text(
                                    text = when {
                                        settings.shareVpnOnHotspot && settings.engine == CoreEngine.XRAY ->
                                            "SOCKS5 :$effectivePort · HTTP :${effectivePort + 1} ($primaryHost)"
                                        settings.shareVpnOnHotspot ->
                                            "Proxy Active: $primaryHost:$effectivePort"
                                        settings.engine == CoreEngine.XRAY ->
                                            "Preview: $primaryHost:$effectivePort (HTTP :${effectivePort + 1})"
                                        else ->
                                            "Proxy Preview: $primaryHost:$effectivePort"
                                    },
                                    color = if (settings.shareVpnOnHotspot) SignalEmerald else InkSecondary,
                                    fontWeight = FontWeight.Bold,
                                    fontSize = 12.5.sp,
                                    style = MonoStyle
                                )
                                Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                                    TextButton(onClick = onRefreshShareIps) {
                                        Text("Refresh IP", fontSize = 11.5.sp, color = SignalBlue)
                                    }
                                    TextButton(onClick = {
                                        val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                                        cm.setPrimaryClip(ClipData.newPlainText("DivineVpn Hotspot Proxy", "$primaryHost:$effectivePort"))
                                    }) {
                                        Text("Copy", fontSize = 11.5.sp, color = SignalBlue)
                                    }
                                }
                            }
                            if (shareLanIps.size > 1) {
                                Text("Detected IPs: ${shareLanIps.joinToString(", ")}", color = InkMuted, fontSize = 11.sp, style = MonoStyle)
                            }
                            Text(
                                text = "Turn on Mobile Hotspot, connect your other phone or laptop, and set its Wi-Fi Manual Proxy (HTTP or SOCKS5) to Host $primaryHost and Port $effectivePort.",
                                color = InkMuted,
                                fontSize = 11.5.sp
                            )
                        }
                    }
                }
            }
        }

        item {
            Surface(color = PanelSurface, shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, BorderHairline), shadowElevation = 1.dp) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Backup & In-Place Updates", color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 14.sp)
                    Text(
                        "Consistent signing enabled (v1.1.2+) so future updates install without losing settings. Export backup JSON anytime before switching devices.",
                        color = InkMuted,
                        fontSize = 11.5.sp
                    )
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                        OutlinedButton(
                            onClick = {
                                val json = onExportBackup()
                                val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                                cm.setPrimaryClip(ClipData.newPlainText("DivineVpn Backup", json))
                            },
                            border = BorderStroke(1.dp, BorderHairline),
                            shape = RoundedCornerShape(8.dp),
                            modifier = Modifier.weight(1f)
                        ) {
                            Text("Copy Backup", color = InkPrimary, fontSize = 12.sp, maxLines = 1)
                        }
                        OutlinedButton(
                            onClick = {
                                val json = onExportBackup()
                                val send = Intent(Intent.ACTION_SEND).apply {
                                    type = "text/plain"
                                    putExtra(Intent.EXTRA_TEXT, json)
                                }
                                runCatching { context.startActivity(Intent.createChooser(send, "Save DivineVpn Backup")) }
                            },
                            border = BorderStroke(1.dp, SignalBlue),
                            shape = RoundedCornerShape(8.dp),
                            modifier = Modifier.weight(1f)
                        ) {
                            Text("Share File/Text", color = SignalBlue, fontSize = 12.sp, maxLines = 1)
                        }
                    }
                    OutlinedButton(
                        onClick = {
                            val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                            val text = cm.primaryClip?.getItemAt(0)?.coerceToText(context)?.toString().orEmpty()
                            onRestoreBackup(text)
                        },
                        border = BorderStroke(1.dp, SignalEmerald),
                        shape = RoundedCornerShape(8.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text("Restore Backup from Clipboard", color = SignalEmerald, fontSize = 12.sp)
                    }
                }
            }
        }

        item {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text("Live Watchdog & ${settings.engine.displayName} Logs", color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 13.5.sp)
                TextButton(onClick = onClearLogs) { Text("Clear", color = SignalBlue) }
            }
        }

        item {
            Surface(
                color = SubCardSurface,
                shape = RoundedCornerShape(10.dp),
                border = BorderStroke(1.dp, BorderHairline),
                modifier = Modifier.fillMaxWidth().height(260.dp)
            ) {
                LazyColumn(modifier = Modifier.padding(10.dp)) {
                    items(logs) { line ->
                        Text(line, color = InkSecondary, style = MonoStyle, fontSize = 11.sp)
                    }
                    if (logs.isEmpty() && configPreviewJson.isNotEmpty()) {
                        item {
                            Text(configPreviewJson, color = SignalBlue, style = MonoStyle, fontSize = 11.sp)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun QrCodeDialog(profile: ServerProfile, onDismiss: () -> Unit) {
    val context = LocalContext.current
    val shareText = remember(profile) { ShareLinkSerializer.toShareLink(profile) }
    val bmp = remember(shareText) {
        runCatching {
            val matrix = QrCodeCodec.encodeMatrix(shareText, 512)
            val bitmap = Bitmap.createBitmap(512, 512, Bitmap.Config.RGB_565)
            for (x in 0 until 512) {
                for (y in 0 until 512) {
                    bitmap.setPixel(x, y, if (matrix[x, y]) AndroidColor.BLACK else AndroidColor.WHITE)
                }
            }
            bitmap.asImageBitmap()
        }.getOrNull()
    }

    Dialog(onDismissRequest = onDismiss) {
        Surface(color = PanelSurface, shape = RoundedCornerShape(16.dp), border = BorderStroke(1.dp, BorderHairline)) {
            Column(modifier = Modifier.padding(20.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                Text(profile.name, color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 16.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(4.dp))
                Text("${profile.protocolBadge} · ${profile.endpointDisplay}", color = InkMuted, fontSize = 11.5.sp, style = MonoStyle)
                Spacer(Modifier.height(12.dp))
                Surface(color = Color.White, shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, BorderHairline)) {
                    if (bmp != null) {
                        Image(bitmap = bmp, contentDescription = "Server QR Code", modifier = Modifier.padding(10.dp).size(220.dp))
                    } else {
                        Box(modifier = Modifier.size(220.dp).padding(16.dp), contentAlignment = Alignment.Center) {
                            Text("Config is too large for a single QR code. Use Copy Link.", color = InkSecondary, fontSize = 12.sp)
                        }
                    }
                }
                Spacer(Modifier.height(8.dp))
                Text("Scan with another DivineVpn phone to import immediately", color = InkMuted, fontSize = 11.sp)
                Spacer(Modifier.height(12.dp))
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Button(onClick = {
                        val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                        cm.setPrimaryClip(ClipData.newPlainText("DivineVpn Config", shareText))
                        onDismiss()
                    }) {
                        Text("Copy Link")
                    }
                    OutlinedButton(onClick = {
                        val shareIntent = Intent(Intent.ACTION_SEND).apply {
                            type = "text/plain"
                            putExtra(Intent.EXTRA_TEXT, shareText)
                        }
                        runCatching {
                            context.startActivity(Intent.createChooser(shareIntent, "Share Config"))
                        }
                    }) {
                        Text("Share", color = SignalBlue)
                    }
                    OutlinedButton(onClick = onDismiss) {
                        Text("Close", color = InkPrimary)
                    }
                }
            }
        }
    }
}

@Composable
private fun SplashScreenView(
    version: String,
    engineLabel: String,
    statusText: String,
    startupBlocking: Boolean,
    startupIssues: List<StartupIssue>,
    onRecheck: () -> Unit,
    onContinueAnyway: () -> Unit,
    onOpenVpnSettings: () -> Unit
) {
    Surface(color = BgCanvas, modifier = Modifier.fillMaxSize()) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(28.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.Center
        ) {
            Image(
                painter = painterResource(id = R.drawable.divine_logo),
                contentDescription = "DivineVpn Logo",
                modifier = Modifier.size(84.dp)
            )
            Spacer(Modifier.height(18.dp))
            Text("DivineVpn", color = InkPrimary, fontWeight = FontWeight.Bold, fontSize = 24.sp)
            Spacer(Modifier.height(4.dp))
            Text("v$version · $engineLabel", color = InkMuted, fontSize = 12.sp, style = MonoStyle)
            Spacer(Modifier.height(24.dp))
            if (!startupBlocking) {
                LinearProgressIndicator(
                    modifier = Modifier.width(220.dp),
                    color = SignalBlue,
                    trackColor = BorderHairline
                )
                Spacer(Modifier.height(12.dp))
            }
            Text(statusText, color = InkSecondary, fontSize = 12.sp, style = MonoStyle)

            if (startupBlocking && startupIssues.isNotEmpty()) {
                val hasError = startupIssues.any { it.severity == StartupIssueSeverity.ERROR }
                Spacer(Modifier.height(20.dp))
                Surface(
                    color = if (hasError) Color(0xFFFEF2F2) else Color(0xFFFFFBEB),
                    border = BorderStroke(1.dp, if (hasError) Color(0xFFFCA5A5) else Color(0xFFFCD34D)),
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        Text(
                            if (hasError) "VPN Conflict / Startup Error" else "Environment Warning",
                            color = if (hasError) Color(0xFF991B1B) else Color(0xFF92400E),
                            fontWeight = FontWeight.Bold,
                            fontSize = 14.sp
                        )
                        startupIssues.forEach { issue ->
                            val isErr = issue.severity == StartupIssueSeverity.ERROR
                            Surface(
                                color = Color.White,
                                border = BorderStroke(1.dp, if (isErr) Color(0xFFFECACA) else Color(0xFFFDE68A)),
                                shape = RoundedCornerShape(8.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Column(modifier = Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                    Text(
                                        "${if (isErr) "[ERROR]" else "[WARN]"} ${issue.title}",
                                        color = if (isErr) Color(0xFFB91C1C) else Color(0xFFB45309),
                                        fontWeight = FontWeight.SemiBold,
                                        fontSize = 12.5.sp
                                    )
                                    Text(issue.detail, color = InkSecondary, fontSize = 11.5.sp)
                                }
                            }
                        }

                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Button(
                                onClick = onRecheck,
                                colors = ButtonDefaults.buttonColors(containerColor = SignalBlue),
                                modifier = Modifier.weight(1f)
                            ) {
                                Text("Re-check", maxLines = 1, overflow = TextOverflow.Ellipsis)
                            }
                            if (startupIssues.any { it.code == "EXTERNAL_VPN_ACTIVE" }) {
                                OutlinedButton(
                                    onClick = onOpenVpnSettings,
                                    modifier = Modifier.weight(1f)
                                ) {
                                    Text("VPN Settings", maxLines = 1, overflow = TextOverflow.Ellipsis)
                                }
                            }
                        }
                        TextButton(
                            onClick = onContinueAnyway,
                            modifier = Modifier.align(Alignment.End)
                        ) {
                            Text("Continue Anyway", color = InkSecondary)
                        }
                    }
                }
            }
        }
    }
}

private fun protocolColors(p: ServerProfile): Pair<Color, Color> = when {
    p.protocol == ProxyProtocol.VLESS && p.security.equals("reality", true) -> Color(0xFFEEF2FF) to Color(0xFF4338CA)
    p.protocol == ProxyProtocol.VLESS -> Color(0xFFE0F2FE) to Color(0xFF0369A1)
    p.protocol == ProxyProtocol.HYSTERIA2 -> Color(0xFFFEF3C7) to Color(0xFFB45309)
    p.protocol == ProxyProtocol.WIREGUARD -> Color(0xFFD1FAE5) to Color(0xFF047857)
    p.protocol == ProxyProtocol.TROJAN -> Color(0xFFFFE4E6) to Color(0xFFBE123C)
    p.protocol == ProxyProtocol.TUIC -> Color(0xFFF3E8FF) to Color(0xFF7E22CE)
    p.protocol == ProxyProtocol.OPENCONNECT -> Color(0xFFE0E7FF) to Color(0xFF3730A3)
    p.protocol == ProxyProtocol.SSH -> Color(0xFFCCFBF1) to Color(0xFF0F766E)
    p.protocol == ProxyProtocol.ANYTLS -> Color(0xFFFCE7F3) to Color(0xFF9D174D)
    p.protocol == ProxyProtocol.SHADOWTLS -> Color(0xFFF3E8FF) to Color(0xFF6B21A8)
    p.protocol == ProxyProtocol.TAILSCALE -> Color(0xFFECFDF5) to Color(0xFF065F46)
    else -> Color(0xFFF1F5F9) to Color(0xFF334155)
}

private fun formatBytes(bytes: Long): String {
    var v = bytes.toDouble()
    val units = arrayOf("B", "KB", "MB", "GB")
    var i = 0
    while (v >= 1024.0 && i < units.lastIndex) {
        v /= 1024.0
        i++
    }
    return "%.1f %s".format(v, units[i])
}

private fun formatDuration(sec: Long): String {
    val h = sec / 3600
    val m = (sec % 3600) / 60
    val s = sec % 60
    return "%02d:%02d:%02d".format(h, m, s)
}
