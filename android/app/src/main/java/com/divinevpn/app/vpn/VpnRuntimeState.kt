package com.divinevpn.app.vpn

import com.divinevpn.app.model.VpnStatus
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow

object VpnRuntimeState {
    private val _status = MutableStateFlow(VpnStatus.DISCONNECTED)
    val status: StateFlow<VpnStatus> = _status.asStateFlow()

    private val _activeServerName = MutableStateFlow("")
    val activeServerName: StateFlow<String> = _activeServerName.asStateFlow()

    private val _activeProfileId = MutableStateFlow<String?>(null)
    val activeProfileId: StateFlow<String?> = _activeProfileId.asStateFlow()

    private val _failoverProfileId = MutableSharedFlow<String>(extraBufferCapacity = 8)
    val failoverProfileId: SharedFlow<String> = _failoverProfileId.asSharedFlow()

    private val _downloadSpeedBps = MutableStateFlow(0L)
    val downloadSpeedBps: StateFlow<Long> = _downloadSpeedBps.asStateFlow()

    private val _uploadSpeedBps = MutableStateFlow(0L)
    val uploadSpeedBps: StateFlow<Long> = _uploadSpeedBps.asStateFlow()

    private val _totalBytes = MutableStateFlow(0L)
    val totalBytes: StateFlow<Long> = _totalBytes.asStateFlow()

    private val _durationSec = MutableStateFlow(0L)
    val durationSec: StateFlow<Long> = _durationSec.asStateFlow()

    private val _realDelayMs = MutableStateFlow<Int?>(null)
    val realDelayMs: StateFlow<Int?> = _realDelayMs.asStateFlow()

    private val _reconnectCount = MutableStateFlow(0)
    val reconnectCount: StateFlow<Int> = _reconnectCount.asStateFlow()

    private val _logs = MutableStateFlow<List<String>>(emptyList())
    val logs: StateFlow<List<String>> = _logs.asStateFlow()

    private val _activeConfigJson = MutableStateFlow("")
    val activeConfigJson: StateFlow<String> = _activeConfigJson.asStateFlow()

    private val _lastError = MutableStateFlow<String?>(null)
    val lastError: StateFlow<String?> = _lastError.asStateFlow()

    fun setStatus(
        s: VpnStatus,
        serverName: String = _activeServerName.value,
        profileId: String? = _activeProfileId.value
    ) {
        _status.value = s
        _activeServerName.value = serverName
        _activeProfileId.value = profileId
    }

    fun notifyFailover(serverName: String, profileId: String) {
        _activeServerName.value = serverName
        _activeProfileId.value = profileId
        _failoverProfileId.tryEmit(profileId)
    }

    fun setTraffic(downBps: Long, upBps: Long, total: Long, duration: Long) {
        _downloadSpeedBps.value = downBps
        _uploadSpeedBps.value = upBps
        _totalBytes.value = total
        _durationSec.value = duration
    }

    fun setDelay(ms: Int?) {
        _realDelayMs.value = ms
    }

    fun setReconnectCount(count: Int) {
        _reconnectCount.value = count
    }

    fun setConfigJson(json: String) {
        _activeConfigJson.value = json
    }

    fun setError(err: String?) {
        _lastError.value = err
    }

    fun appendLog(line: String) {
        val current = _logs.value.toMutableList()
        current.add(line)
        _logs.value = if (current.size > 300) current.takeLast(300) else current
    }

    fun clearLogs() {
        _logs.value = emptyList()
    }
}
