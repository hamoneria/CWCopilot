package app.cwcopilot.mobile

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.core.net.toUri
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.cwcopilot.mobile.core.data.*
import app.cwcopilot.mobile.core.network.dto.*
import kotlinx.coroutines.delay
import java.util.Locale

private val Cyan = Color(0xFF65E8DC)
private val Amber = Color(0xFFFFC36B)
private val Red = Color(0xFFFF667A)
private val Modes = listOf("Manual", "SemiAutomatic", "QsoRobot", "AiRobot")
private data class Confirmation(val kind: String, val revision: Long, val text: String = "", val settings: StationAutomationDto? = null)

@Composable fun CWCopilotApp(viewModel: MainViewModel) {
    val state by viewModel.uiState.collectAsStateWithLifecycle()
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle, viewModel) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_START) viewModel.onVisible()
            if (event == Lifecycle.Event.ON_STOP) viewModel.onHidden()
        }
        lifecycle.addObserver(observer)
        if (lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) viewModel.onVisible()
        onDispose { lifecycle.removeObserver(observer); viewModel.onHidden() }
    }
    MaterialTheme(colorScheme = darkColorScheme(primary = Cyan, secondary = Amber,
        background = Color(0xFF09131F), surface = Color(0xFF122231), error = Red)) {
        Scaffold(topBar = {
            Surface(shadowElevation = 4.dp) {
                Row(Modifier.fillMaxWidth().statusBarsPadding().padding(12.dp),
                    verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    Column(Modifier.weight(1f)) {
                        Text("CWCopilot", style = MaterialTheme.typography.titleLarge)
                        Text(state.agent.nodeDisplayName ?: stringResource(R.string.connection_title),
                            style = MaterialTheme.typography.bodySmall)
                    }
                    Button(onClick = viewModel::stop, enabled = state.catalog.selectedNode != null && !state.agent.stopping && state.agent.health?.accessRole != "Monitor",
                        colors = ButtonDefaults.buttonColors(containerColor = Red, contentColor = Color.Black)) {
                        Text(stringResource(if (state.agent.stopping) R.string.stopping else R.string.stop_action))
                    }
                }
            }
        }) { insets ->
            Box(Modifier.fillMaxSize().padding(insets), contentAlignment = Alignment.TopCenter) {
                if (state.connectionForm.visible) ConnectionScreen(state, viewModel, Modifier.widthIn(max = 680.dp))
                else Workspace(state, viewModel, Modifier.widthIn(max = 900.dp))
            }
        }
    }
}

@Composable private fun ConnectionScreen(state: MainUiState, vm: MainViewModel, modifier: Modifier) {
    val form = state.connectionForm
    LazyColumn(modifier.fillMaxSize().imePadding().padding(18.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
        item { Text(stringResource(R.string.connection_title), style = MaterialTheme.typography.headlineSmall) }
        item { Text(stringResource(R.string.connection_description)) }
        item { Field(form.displayName, vm::updateDisplayName, R.string.node_name) }
        item { Field(form.origin, vm::updateOrigin, R.string.agent_origin) }
        item { Text(stringResource(R.string.origin_hint), style = MaterialTheme.typography.bodySmall) }
        item {
            Choice(form.accessMode, listOf("Trusted", "Password", "Token"), vm::updateAccessMode) {
                stringResource(when (it) { "Password" -> R.string.auth_password; "Token" -> R.string.auth_token; else -> R.string.auth_trusted })
            }
        }
        if (form.accessMode != "Trusted") item {
            OutlinedTextField(form.accessToken, vm::updateAccessToken, Modifier.fillMaxWidth(),
                label = { Text(stringResource(if (form.accessMode == "Password") R.string.password else R.string.access_token)) },
                supportingText = { Text(stringResource(if (form.hasSavedSecret) R.string.secret_saved else R.string.secret_private)) },
                visualTransformation = PasswordVisualTransformation(), singleLine = true)
        }
        item { CheckLine(form.trustedHttp, vm::updateTrustedHttp, R.string.trusted_http) }
        item { CheckLine(form.rustDeskCompatibility, vm::updateRustDesk, R.string.rustdesk_compatibility) }
        item { Text(stringResource(R.string.trusted_http_warning), style = MaterialTheme.typography.bodySmall, color = Amber) }
        if (form.invalid) item { Text(stringResource(R.string.connection_invalid), color = Red) }
        item {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = vm::saveConnection, enabled = !form.saving) { Text(stringResource(R.string.save_and_connect)) }
                if (state.catalog.selectedNode != null) TextButton(onClick = vm::hideConnectionForm) { Text(stringResource(R.string.cancel)) }
            }
        }
    }
}

@Composable private fun Workspace(state: MainUiState, vm: MainViewModel, modifier: Modifier) {
    val agent = state.agent
    val session = agent.session
    var confirm by remember { mutableStateOf<Confirmation?>(null) }
    var journal by rememberSaveable { mutableStateOf(false) }
    var showHistory by rememberSaveable { mutableStateOf(false) }
    var frequency by rememberSaveable(agent.nodeId, session?.stationProfileId) { mutableStateOf((agent.status?.radio?.frequencyHz ?: session?.automation?.frequencyHz ?: 14060000).toString()) }
    var wpm by rememberSaveable(agent.nodeId, session?.stationProfileId) { mutableStateOf((session?.automation?.wordsPerMinute ?: 20).toString()) }
    var minutes by rememberSaveable(agent.nodeId, session?.stationProfileId) { mutableStateOf(((session?.automation?.sessionDurationSeconds ?: 3600) / 60).coerceAtLeast(1).toString()) }
    var power by rememberSaveable(agent.nodeId, session?.stationProfileId) { mutableFloatStateOf((session?.automation?.rfPowerLevel ?: 13).toFloat()) }
    var initiate by rememberSaveable(agent.nodeId, session?.stationProfileId) { mutableStateOf(session?.automation?.initiateCq ?: false) }
    val frequencyValue = frequency.toLongOrNull()?.takeIf { it > 0 }
    val wpmValue = wpm.toIntOrNull()?.takeIf { it in 6..48 }
    val durationValue = minutes.toIntOrNull()?.takeIf { it in 1..480 }
    val parametersValid = frequencyValue != null && wpmValue != null && durationValue != null
    val txAllowed = agent.canEdit && agent.safe && agent.status?.radio?.isTransmitting != true && parametersValid
    val robotMode = session?.mode in setOf("QsoRobot", "AiRobot")
    val radio = agent.status?.radio
    val radioReady = radio?.connectionState == "Connected"
    val context = LocalContext.current
    var browserUnavailable by remember { mutableStateOf(false) }

    LazyColumn(modifier.fillMaxSize().imePadding().padding(horizontal = 14.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        item {
            Spacer(Modifier.height(2.dp))
            Panel {
                Text(phaseLabel(agent.phase), style = MaterialTheme.typography.titleMedium,
                    color = if (agent.online) Cyan else Amber)
                Text(stringResource(if (agent.hasControl) R.string.control_yours else R.string.observer_mode))
                if (agent.settings?.isTraining == true) Text(stringResource(R.string.training), color = Amber)
                agent.failure?.let { Text(failureLabel(it), color = Red) }
                if (!agent.online) Button(onClick = vm::reconnect) { Text(stringResource(R.string.reconnect)) }
                if (agent.canControl) {
                    if (agent.hasControl) OutlinedButton(onClick = vm::releaseControl, enabled = !agent.busy) { Text(stringResource(R.string.release_control)) }
                    else if (agent.status?.operatorLease == null) Button(onClick = vm::takeControl, enabled = !agent.busy && agent.safe) { Text(stringResource(R.string.take_control)) }
                    else {
                        Text(stringResource(R.string.control_owner, agent.status.operatorLease.clientName))
                        OutlinedButton(onClick = vm::requestControl, enabled = !agent.busy && !agent.handoffRequested) { Text(stringResource(if (agent.handoffRequested) R.string.handoff_waiting else R.string.request_control)) }
                    }
                }
                if (agent.hasControl && agent.handoff?.state == "Pending") {
                    Text(stringResource(R.string.handoff_request, agent.handoff.requesterClientName))
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedButton(onClick = { confirm = Confirmation("handoff", session?.revision ?: 0) }) { Text(stringResource(R.string.approve)) }
                        TextButton(onClick = { vm.resolveControl(false) }) { Text(stringResource(R.string.deny)) }
                    }
                }
            }
        }
        if (agent.busy) item { LinearProgressIndicator(Modifier.fillMaxWidth()) }
        if (agent.actionFailure != null || agent.stopConfirmed) item {
            Panel {
                Text(if (agent.stopConfirmed) stringResource(R.string.stop_confirmed) else actionFailureLabel(checkNotNull(agent.actionFailure)),
                    color = if (agent.stopConfirmed) Cyan else if (agent.actionFailure == StationActionFailure.TransmittedReceiveOff) Amber else Red)
                TextButton(onClick = vm::clearNotice) { Text(stringResource(R.string.dismiss)) }
            }
        }
        if (!agent.safe || session?.errorCode != null) item {
            Panel {
                Text(stringResource(if (!agent.safe) R.string.radio_fault else if (session?.errorCode == "ai_request_limit_reached") R.string.ai_limit_reached else R.string.session_fault), color = Red)
                if (agent.canEdit && session?.errorCode in setOf("session_corrupt", "session_save_failed", "session_event_overflow")) {
                    OutlinedButton(onClick = { confirm = Confirmation("recover", session!!.revision) }) { Text(stringResource(R.string.recover)) }
                }
            }
        }
        item {
            Panel {
                Text(stringResource(R.string.radio_status), style = MaterialTheme.typography.titleMedium)
                Text(radio?.frequencyHz?.let(::formatFrequency) ?: stringResource(R.string.unknown_value), style = MaterialTheme.typography.headlineSmall)
                Text(stringResource(when {
                    !agent.online -> R.string.radio_unknown
                    !agent.safe -> R.string.radio_fault
                    radio?.isTransmitting == true -> R.string.transmitting
                    agent.status?.audio?.isMonitoring == true -> R.string.receiving
                    else -> R.string.rx_off
                }), color = if (radio?.isTransmitting == true) Red else Cyan)
                if (agent.status?.audio?.isMonitoring != true) {
                    Field(frequency, { frequency = it.filter(Char::isDigit) }, R.string.frequency_hz, enabled = agent.canControl && !agent.busy && (agent.hasControl || agent.status?.operatorLease == null))
                    Button(onClick = { frequencyValue?.let(vm::startReceive) }, enabled = agent.online && agent.safe && !agent.busy && agent.health?.accessRole != "Monitor" && frequencyValue != null && (agent.hasControl || agent.status?.operatorLease == null)) {
                        Text(stringResource(R.string.start_receive))
                    }
                    Text(stringResource(if (agent.health?.accessRole == "Monitor") R.string.monitor_rx_hint else R.string.listen_without_control), style = MaterialTheme.typography.bodySmall)
                }
                Spectrum(agent.audioVisualization)
                OutlinedButton(onClick = vm::toggleSound, enabled = agent.online && agent.status?.audio?.isMonitoring == true) {
                    Text(stringResource(if (agent.soundEnabled) R.string.sound_off_action else R.string.sound_on_action))
                }
                if (agent.soundEnabled) {
                    Text(stringResource(R.string.sound_volume, (agent.soundVolume * 100).toInt(), agent.audioDropouts), style = MaterialTheme.typography.bodySmall)
                    Slider(agent.soundVolume, vm::setSoundVolume, valueRange = 0f..1f)
                } else Text(stringResource(if (agent.soundFailed) R.string.sound_failed else R.string.sound_off_hint), style = MaterialTheme.typography.bodySmall)
                val preview = agent.reception?.signals?.firstOrNull { it.isSelected }
                if (preview != null && preview.text.isNotEmpty()) {
                    Text(preview.text, fontFamily = FontFamily.Monospace, color = if (preview.confidence >= .65) Cyan else Amber)
                    Text(stringResource(R.string.preview_quality, (preview.confidence * 100).toInt(), preview.toneFrequencyHz), style = MaterialTheme.typography.bodySmall)
                }
                agent.uncertainCw?.let { Text(stringResource(R.string.uncertain_rx, it.text), color = Amber) }
            }
        }
        if (session != null) item {
            Panel {
                Text(if (session.remoteCallsign.isNullOrBlank()) stringResource(R.string.qso_title) else stringResource(R.string.qso_with, session.remoteCallsign), style = MaterialTheme.typography.titleLarge)
                Text(stageLabel(session), color = Amber, style = MaterialTheme.typography.titleMedium)
                Countdown(agent)
                if (session.mode == "AiRobot" && session.aiRequestsRemaining != null) {
                    Text(stringResource(R.string.ai_usage, session.aiRequestsUsed, session.aiRequestsRemaining), style = MaterialTheme.typography.bodySmall)
                    Text(stringResource(if (session.aiConversationStyle == "formal") R.string.ai_formal else if (session.aiConversationStyle == "custom") R.string.ai_custom else R.string.ai_chat), style = MaterialTheme.typography.bodySmall)
                }
                if (session.phase == "profile_required") Text(stringResource(R.string.operator_required), color = Amber)
                if (session.logged) Text(stringResource(R.string.qso_logged), color = Cyan)
                else if (session.phase == "Completed" || session.runState == "Completed") Text(stringResource(R.string.qso_not_logged), color = Amber)
                if (session.history.isEmpty()) Text(stringResource(R.string.timeline_empty), color = MaterialTheme.colorScheme.onSurfaceVariant)
                session.history.takeLast(if (showHistory) 100 else 8).forEach { entry ->
                    Column(Modifier.fillMaxWidth().padding(vertical = 4.dp)) {
                        Text(stringResource(when { !entry.confirmed -> R.string.tx_unconfirmed; entry.isReceived -> R.string.rx_confirmed; else -> R.string.tx_confirmed }),
                            style = MaterialTheme.typography.labelMedium, color = if (entry.confirmed) MaterialTheme.colorScheme.onSurfaceVariant else Amber)
                        Text(entry.text, fontFamily = FontFamily.Monospace, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        if (entry.isReceived && agent.canEdit && session.mode == "SemiAutomatic") TextButton(onClick = { vm.reply(entry.sequence) }) { Text(stringResource(R.string.reply)) }
                    }
                }
                if (session.history.size > 8) TextButton(onClick = { showHistory = !showHistory }) { Text(stringResource(if (showHistory) R.string.less else R.string.full_history)) }
                if (session.transmitText != null) Text(stringResource(R.string.tx_current, session.transmitText), color = Red, fontFamily = FontFamily.Monospace)
                session.expectations.forEach { expected ->
                    Column(Modifier.padding(vertical = 4.dp)) {
                        Text(stringResource(if (expected.isReceived) R.string.expected_rx else R.string.expected_tx), color = Cyan, style = MaterialTheme.typography.labelMedium)
                        Text(expected.text, fontFamily = FontFamily.Monospace)
                    }
                }
                if (!session.decisions.isNullOrEmpty()) {
                    HorizontalDivider()
                    Text(stringResource(R.string.last_decision), style = MaterialTheme.typography.labelMedium)
                    Text(session.decisions.last().explanation, style = MaterialTheme.typography.bodySmall)
                }
            }
        } else if (agent.online) item { Text(stringResource(R.string.session_missing), color = Amber) }
        if (session != null) item {
            Panel {
                Text(stringResource(R.string.work_mode), style = MaterialTheme.typography.titleMedium)
                Choice(session.mode, Modes, vm::changeMode, enabled = agent.canControl && (agent.hasControl || agent.automationRunning) && !agent.busy) { modeLabel(it) }
                Text(stringResource(when (session.mode) { "Manual" -> R.string.mode_manual_hint; "SemiAutomatic" -> R.string.mode_semi_hint; else -> R.string.mode_robot_hint }), style = MaterialTheme.typography.bodySmall)
                if (session.mode == "AiRobot") {
                    TextButton(onClick = {
                        vm.openAiPanel { address ->
                            if (address == null) browserUnavailable = true
                            else try { context.startActivity(android.content.Intent(android.content.Intent.ACTION_VIEW, address.toUri())) }
                            catch (_: android.content.ActivityNotFoundException) { browserUnavailable = true }
                        }
                    }) { Text(stringResource(R.string.ai_settings_browser)) }
                    Text(stringResource(R.string.ai_settings_browser_hint), style = MaterialTheme.typography.bodySmall)
                    if (browserUnavailable) Text(stringResource(R.string.browser_unavailable), color = Amber)
                }
                if (agent.automationRunning) {
                    Text(stringResource(R.string.robot_server_owned), color = Cyan)
                    OutlinedButton(onClick = { vm.pauseRobot(true) }, enabled = agent.canControl && !agent.busy) { Text(stringResource(R.string.stop_after_qso)) }
                    OutlinedButton(onClick = { vm.pauseRobot(false) }, enabled = agent.canControl && !agent.busy) { Text(stringResource(R.string.pause_after_tx)) }
                }
                if (!robotMode) {
                    OutlinedTextField(agent.draft, vm::editDraft, Modifier.fillMaxWidth(), minLines = 3, maxLines = 8,
                        readOnly = !agent.canEdit, label = { Text(stringResource(R.string.tx_text)) },
                        supportingText = { Text(stringResource(if (agent.draftDirty) R.string.draft_local else R.string.draft_shared)) })
                    if (agent.draftConflict) Text(stringResource(R.string.draft_conflict), color = Amber)
                    if (agent.draftDirty) Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedButton(onClick = vm::saveDraft, enabled = agent.canEdit) { Text(stringResource(R.string.save_draft)) }
                        TextButton(onClick = vm::discardDraft) { Text(stringResource(R.string.use_server_draft)) }
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedButton(onClick = vm::prepareCq, enabled = agent.canEdit) { Text(stringResource(R.string.prepare_cq)) }
                        TextButton(onClick = { confirm = Confirmation("reset", session.revision) }, enabled = agent.canEdit) { Text(stringResource(R.string.reset_qso)) }
                    }
                }
                if (agent.hasControl && !agent.automationRunning) {
                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        Field(frequency, { frequency = it.filter(Char::isDigit) }, R.string.frequency_hz, Modifier.weight(2f))
                        Field(wpm, { wpm = it.filter(Char::isDigit) }, R.string.wpm, Modifier.weight(1f))
                    }
                    Text(stringResource(R.string.power_percent, (power * 100 / 255).toInt()))
                    Slider(power, { power = it }, valueRange = 0f..255f)
                    if (robotMode) {
                        Field(minutes, { minutes = it.filter(Char::isDigit) }, R.string.robot_minutes)
                        CheckLine(initiate, { initiate = it }, R.string.periodic_cq)
                        Text(stringResource(R.string.robot_policy_preserved), style = MaterialTheme.typography.bodySmall)
                    }
                    if (!parametersValid) Text(stringResource(R.string.invalid_radio_values), color = Red)
                }
                if (robotMode) {
                    Button(onClick = {
                        val settings = (session.automation ?: StationAutomationDto(frequencyValue!!)).copy(
                            frequencyHz = frequencyValue!!, wordsPerMinute = wpmValue!!, rfPowerLevel = power.toInt(),
                            sessionDurationSeconds = durationValue!! * 60, initiateCq = initiate)
                        confirm = Confirmation("robot", session.revision, settings = settings)
                    }, enabled = txAllowed && agent.health?.accessRole == "Robot", modifier = Modifier.fillMaxWidth()) { Text(stringResource(R.string.start_robot)) }
                } else {
                    if (!radioReady && agent.canControl) {
                        Text(stringResource(R.string.prepare_radio_before_tx), color = Amber)
                        if (agent.actionFailure == StationActionFailure.RadioPreparation) OutlinedButton(onClick = { frequencyValue?.let(vm::startReceive) }, enabled = agent.canEdit && agent.safe && frequencyValue != null) {
                            Text(stringResource(R.string.start_receive))
                        }
                    }
                    Button(onClick = {
                        confirm = Confirmation("send", session.revision, agent.draft, StationAutomationDto(frequencyValue!!, power.toInt(), wpmValue!!))
                    }, enabled = txAllowed && agent.draft.isNotBlank(), modifier = Modifier.fillMaxWidth()) { Text(stringResource(R.string.send)) }
                }
            }
        }
        item {
            Panel {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = { journal = !journal; if (journal) vm.loadLogbook() }, enabled = agent.online && !agent.busy) { Text(stringResource(R.string.logbook)) }
                    TextButton(onClick = { vm.showConnectionForm() }) { Text(stringResource(R.string.edit_connection)) }
                }
                if (journal) {
                    val entries = agent.logbook?.entries
                    Text(stringResource(R.string.logbook_count, agent.logbook?.totalCount ?: 0))
                    entries.orEmpty().forEach { entry -> Text("${entry.callsign}  ${entry.rstSent.orEmpty()}/${entry.rstReceived.orEmpty()}  ${entry.startedAtUtc}", style = MaterialTheme.typography.bodySmall) }
                    if (entries.isNullOrEmpty()) Text(stringResource(R.string.logbook_empty))
                }
                if (state.catalog.nodes.size > 1) Choice(state.catalog.selectedNodeId.orEmpty(), state.catalog.nodes.map { it.id }, vm::selectNode) { id -> state.catalog.nodes.first { it.id == id }.displayName }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TextButton(onClick = { vm.showConnectionForm(true) }) { Text(stringResource(R.string.add_station)) }
                    TextButton(onClick = { confirm = Confirmation("delete", 0) }) { Text(stringResource(R.string.delete_node)) }
                }
            }
            Spacer(Modifier.height(10.dp))
        }
    }
    confirm?.let { request ->
        val unchanged = request.kind in setOf("delete", "handoff") || request.revision == session?.revision
        AlertDialog(onDismissRequest = { confirm = null },
            title = { Text(stringResource(when (request.kind) { "robot" -> R.string.confirm_robot; "send" -> R.string.confirm_send; "recover" -> R.string.recover; "handoff" -> R.string.approve; "delete" -> R.string.delete_node; else -> R.string.reset_qso })) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(stringResource(when (request.kind) { "robot" -> R.string.confirm_robot_detail; "send" -> R.string.confirm_send_detail; "handoff" -> R.string.confirm_handoff_detail; "recover" -> R.string.confirm_recover_detail; else -> R.string.confirm_change_detail }))
                    request.settings?.let { Text("${formatFrequency(it.frequencyHz)} · ${it.wordsPerMinute} WPM · ${it.rfPowerLevel * 100 / 255}%") }
                    if (request.text.isNotEmpty()) Text(request.text, fontFamily = FontFamily.Monospace)
                    if (!unchanged) Text(stringResource(R.string.confirm_changed), color = Red)
                }
            }, confirmButton = {
                TextButton(enabled = unchanged && !agent.busy, onClick = {
                    when (request.kind) {
                        "robot" -> vm.startRobot(request.settings!!)
                        "send" -> request.settings!!.let { vm.send(request.text, it.wordsPerMinute, it.frequencyHz, it.rfPowerLevel) }
                        "reset" -> vm.resetQso()
                        "delete" -> vm.deleteSelectedNode()
                        "handoff" -> vm.resolveControl(true)
                        "recover" -> vm.recoverSession()
                    }
                    confirm = null
                }) { Text(stringResource(R.string.confirm)) }
            }, dismissButton = { TextButton(onClick = { confirm = null }) { Text(stringResource(R.string.cancel)) } })
    }
}

@Composable private fun Panel(content: @Composable ColumnScope.() -> Unit) {
    Card(Modifier.fillMaxWidth()) { Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp), content = content) }
}
@Composable private fun Field(value: String, onChange: (String) -> Unit, label: Int, modifier: Modifier = Modifier, enabled: Boolean = true) {
    OutlinedTextField(value, onChange, modifier.fillMaxWidth(), label = { Text(stringResource(label)) }, singleLine = true, enabled = enabled)
}
@Composable private fun CheckLine(value: Boolean, onChange: (Boolean) -> Unit, label: Int) {
    Row(verticalAlignment = Alignment.CenterVertically) { Checkbox(value, onChange); Text(stringResource(label)) }
}
@Composable private fun Choice(value: String, options: List<String>, onChange: (String) -> Unit,
    enabled: Boolean = true, label: @Composable (String) -> String) {
    var expanded by remember { mutableStateOf(false) }
    Box {
        OutlinedButton(onClick = { expanded = true }, enabled = enabled, modifier = Modifier.fillMaxWidth()) { Text(label(value) + "  ▾") }
        DropdownMenu(expanded, { expanded = false }) {
            options.forEach { option -> DropdownMenuItem(text = { Text(label(option)) }, onClick = { expanded = false; onChange(option) }) }
        }
    }
}
@Composable private fun Spectrum(frame: AgentAudioVisualizationFrameDto?) {
    val level by animateFloatAsState(targetValue = (((frame?.rmsDbfs ?: -100.0) + 100.0) / 100.0).toFloat().coerceIn(0f, 1f), label = "signal")
    LinearProgressIndicator(progress = { level }, modifier = Modifier.fillMaxWidth())
    if (frame == null) { Text(stringResource(R.string.audio_waiting), style = MaterialTheme.typography.bodySmall); return }
    Canvas(Modifier.fillMaxWidth().height(74.dp)) {
        val values = frame.spectrumDbfs
        val step = size.width / (values.size - 1).coerceAtLeast(1)
        for (i in 1 until values.size) drawLine(Cyan,
            Offset((i - 1) * step, size.height * (1f - ((values[i - 1] + 100) / 100).toFloat().coerceIn(0f, 1f))),
            Offset(i * step, size.height * (1f - ((values[i] + 100) / 100).toFloat().coerceIn(0f, 1f))), 2f)
    }
    Text(stringResource(R.string.audio_levels, frame.rmsDbfs, frame.peakDbfs), style = MaterialTheme.typography.bodySmall)
}
@Composable private fun Countdown(agent: AgentSessionState) {
    var now by remember { mutableLongStateOf(System.nanoTime()) }
    LaunchedEffect(agent.session?.deadlineUtc, agent.online) { while (agent.online && agent.session?.deadlineUtc != null) { now = System.nanoTime(); delay(250) } }
    val session = agent.session ?: return
    val seconds = StationClock.remainingSeconds(session.deadlineUtc, session.serverTimeUtc, agent.sessionUpdatedAtNanos, now) ?: return
    Text(stringResource(R.string.next_step_seconds, seconds), color = Cyan)
}
@Composable private fun modeLabel(mode: String): String = stringResource(when (mode) {
    "Manual" -> R.string.mode_manual; "SemiAutomatic" -> R.string.mode_semi; "QsoRobot" -> R.string.mode_qso; "AiRobot" -> R.string.mode_ai; else -> R.string.unknown_value
})
@Composable private fun stageLabel(session: StationSessionDto): String = stringResource(when {
    session.stage == "transmission_interrupted" -> R.string.tx_unconfirmed
    session.runState == "Faulted" -> R.string.session_fault
    session.stage.contains("transmit", ignoreCase = true) || session.stage == "awaiting_rx" -> R.string.stage_transmit
    session.stage == "ready_to_send" -> R.string.stage_ready
    session.stage == "manual_text_sent" -> R.string.stage_manual_sent
    session.stage == "awaiting_reply" -> R.string.stage_waiting_reply
    session.runState == "Pausing" -> R.string.stage_pausing
    session.runState == "Paused" && session.mode in setOf("QsoRobot", "AiRobot") -> R.string.stage_paused
    session.logged || session.runState == "Completed" -> R.string.stage_completed
    session.stage.contains("schedule", ignoreCase = true) -> R.string.stage_schedule
    session.phase.contains("Exchange") -> R.string.stage_exchange
    session.phase.contains("Closing") -> R.string.stage_closing
    session.phase.contains("CallAnswer") -> R.string.stage_call
    else -> R.string.stage_listening
})
@Composable private fun phaseLabel(phase: AgentConnectionPhase): String = stringResource(when (phase) {
    AgentConnectionPhase.Offline -> R.string.phase_offline; AgentConnectionPhase.Connecting -> R.string.phase_connecting
    AgentConnectionPhase.Online -> R.string.phase_online; AgentConnectionPhase.Reconnecting -> R.string.phase_reconnecting
    AgentConnectionPhase.Incompatible -> R.string.phase_incompatible
})
@Composable private fun failureLabel(failure: AgentConnectionFailure): String = stringResource(when (failure) {
    AgentConnectionFailure.Unauthorized -> R.string.failure_unauthorized; AgentConnectionFailure.Forbidden -> R.string.failure_forbidden
    AgentConnectionFailure.Network -> R.string.failure_network; AgentConnectionFailure.Protocol -> R.string.failure_protocol
    AgentConnectionFailure.Server -> R.string.failure_server
})
@Composable private fun actionFailureLabel(failure: StationActionFailure): String = stringResource(when (failure) {
    StationActionFailure.Rejected -> R.string.action_rejected; StationActionFailure.Conflict -> R.string.action_conflict
    StationActionFailure.Unauthorized -> R.string.failure_forbidden; StationActionFailure.Network -> R.string.failure_network
    StationActionFailure.RadioPreparation -> R.string.radio_prepare_failed
    StationActionFailure.TransmittedReceiveOff -> R.string.tx_confirmed_receive_off
    StationActionFailure.UncertainTransmit -> R.string.tx_uncertain; StationActionFailure.StopUnconfirmed -> R.string.stop_unconfirmed
})
private fun formatFrequency(value: Long): String = String.format(Locale.ROOT, "%.6f MHz", value / 1_000_000.0)
