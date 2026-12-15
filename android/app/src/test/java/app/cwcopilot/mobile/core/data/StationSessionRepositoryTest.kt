package app.cwcopilot.mobile.core.data

import app.cwcopilot.mobile.core.network.*
import app.cwcopilot.mobile.core.network.dto.*
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.*
import kotlinx.coroutines.test.*
import org.junit.Assert.*
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class StationSessionRepositoryTest {
    @Test fun savedDraftDoesNotLeakIntoAnotherStationProfileAtTheSameAddress() = runTest {
        val fake = Fake()
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent()
        repo.editDraft("XX1TEST OLD STATION")
        fake.snapshot = fake.snapshot.copy(stationProfileId = "second-station", revision = 1, draftText = "XX2TEST NEW STATION")
        advanceTimeBy(751); runCurrent()
        assertEquals("XX2TEST NEW STATION", repo.state.value.draft)
        assertFalse(repo.state.value.draftDirty)
        fake.snapshot = fake.snapshot.copy(stationProfileId = "synthetic-station", revision = 2, draftText = "")
        advanceTimeBy(751); runCurrent()
        assertEquals("XX1TEST OLD STATION", repo.state.value.draft)
        assertTrue(repo.state.value.draftDirty)
    }

    @Test fun switchingModePausesServerAutomationBeforeTakingControlWithoutStartingAnotherTransmission() = runTest {
        val fake = Fake()
        fake.snapshot = fake.snapshot.copy(mode = "QsoRobot", runState = "Running")
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent()
        repo.changeMode("SemiAutomatic"); runCurrent()
        assertEquals(1, fake.pauseCalls)
        assertTrue(repo.state.value.hasControl)
        assertEquals("SemiAutomatic", repo.state.value.session?.mode)
        assertEquals(0, fake.sendCalls)
    }
    @Test fun backgroundReleasesManualControlWithoutStoppingServerAutomation() = runTest {
        val fake = Fake()
        fake.snapshot = fake.snapshot.copy(mode = "QsoRobot", runState = "Running")
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent()
        repo.takeControl(); runCurrent()
        assertTrue(repo.state.value.hasControl)
        repo.stop(); runCurrent()
        assertEquals(1, fake.releaseCalls)
        assertEquals(0, fake.stopCalls)
        assertEquals(0, fake.pauseCalls)
        assertFalse(repo.state.value.hasControl)
        assertEquals("Running", fake.snapshot.runState)
    }
    @Test fun manualSendConnectsConfiguredRadioOnceBeforeItsSingleTransmission() = runTest {
        val fake = Fake().apply { connected = false }
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent(); repo.takeControl(); runCurrent()
        repo.sendCw("XX0TEST K", 20, 14060000, 13); runCurrent()
        assertEquals(1, fake.connectCalls); assertEquals(1, fake.sendCalls)
        assertNull(repo.state.value.actionFailure)
        assertEquals("Connected", repo.state.value.status?.radio?.connectionState)
    }
    @Test fun failedRadioPreparationDoesNotSendOrReportAnUncertainTransmission() = runTest {
        val fake = Fake().apply { connected = false; failConnect = true }
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent(); repo.takeControl(); runCurrent()
        repo.sendCw("XX0TEST K", 20, 14060000, 13); runCurrent()
        assertEquals(1, fake.connectCalls); assertEquals(0, fake.sendCalls)
        assertEquals(StationActionFailure.RadioPreparation, repo.state.value.actionFailure)
    }
    @Test fun confirmedTransmissionWithAudioOffIsShownWithoutRetry() = runTest {
        val fake = Fake().apply { receptionReady = false }
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent(); repo.takeControl(); runCurrent()
        repo.sendCw("XX0TEST K", 20, 14060000, 13); runCurrent()
        assertEquals(StationActionFailure.TransmittedReceiveOff, repo.state.value.actionFailure)
        assertEquals(1, fake.sendCalls)
    }
    @Test fun confirmedAudioOffResultSurvivesFailureOfFollowingStatusRefresh() = runTest {
        val fake = Fake().apply { receptionReady = false; failStatusAfterTransmit = true }
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent(); repo.takeControl(); runCurrent()
        repo.sendCw("XX0TEST K", 20, 14060000, 13); runCurrent()
        assertEquals(StationActionFailure.TransmittedReceiveOff, repo.state.value.actionFailure)
        assertEquals(1, fake.sendCalls)
        assertFalse(repo.state.value.busy)
    }
    @Test fun serverReceivePreparationFailureExplicitlyMeansNoTransmission() = runTest {
        val fake = Fake().apply { sendFailure = AgentHttpException(409, "receive_not_ready") }
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent(); repo.takeControl(); runCurrent()
        repo.sendCw("XX0TEST K", 20, 14060000, 13); runCurrent()
        assertEquals(StationActionFailure.RadioPreparation, repo.state.value.actionFailure)
        assertEquals(1, fake.sendCalls)
    }
    @Test fun stopDuringRadioPreparationPreventsTheTransmission() = runTest {
        val fake = Fake().apply { connected = false; blockConnect = true }
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent(); repo.takeControl(); runCurrent()
        repo.sendCw("XX0TEST K", 20, 14060000, 13); runCurrent(); repo.stopRadio(); runCurrent()
        advanceTimeBy(5000); runCurrent()
        assertEquals(1, fake.connectCalls); assertEquals(0, fake.sendCalls); assertEquals(1, fake.stopCalls)
    }
    @Test fun stopDoesNotWaitForAnUnfinishedTransmissionAndNeverRetriesIt() = runTest {
        val fake = Fake()
        fake.blockTransmit = true
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent()
        repo.takeControl(); runCurrent()
        repo.sendCw("XX1TEST DE XX0TEST K", 20, 14060000, 13); runCurrent()
        assertTrue(repo.state.value.busy)
        assertEquals(1, fake.sendCalls)
        repo.stopRadio(); runCurrent()
        assertEquals(1, fake.stopCalls)
        assertTrue(repo.state.value.stopConfirmed)
        advanceTimeBy(5000); runCurrent()
        assertEquals(1, fake.sendCalls)
    }
    @Test fun draftSurvivesServerConflictNodeSwitchAndRepositoryRestart() = runTest {
        val fake = Fake()
        val store = MemorySessionDraftStore()
        val repo = repository(fake, backgroundScope, store)
        repo.start(Node, null, "synthetic-client"); runCurrent()
        repo.editDraft("XX1TEST DE XX0TEST LOCAL K")
        fake.snapshot = fake.snapshot.copy(revision = 2, draftText = "XX1TEST DE XX0TEST SERVER K")
        advanceTimeBy(751); runCurrent()
        assertTrue(repo.state.value.draftConflict)
        assertEquals("XX1TEST DE XX0TEST LOCAL K", repo.state.value.draft)
        repo.start(Node.copy(id = "second"), null, "synthetic-client"); runCurrent()
        repo.stop()
        val reopened = repository(fake, backgroundScope, store)
        reopened.start(Node, null, "synthetic-client"); runCurrent()
        assertEquals("XX1TEST DE XX0TEST LOCAL K", reopened.state.value.draft)
        reopened.discardDraft()
        assertEquals(fake.snapshot.draftText, reopened.state.value.draft)
        assertNull(store.read(Node.id))
    }
    @Test fun rejectedRevisionDoesNotRetryOrLoseEditedDraft() = runTest {
        val fake = Fake()
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent()
        repo.takeControl(); runCurrent()
        repo.editDraft("XX0TEST LOCAL")
        fake.rejectUpdate = true
        repo.saveDraft(); runCurrent()
        assertEquals(1, fake.updateCalls)
        assertEquals(StationActionFailure.Conflict, repo.state.value.actionFailure)
        assertEquals("XX0TEST LOCAL", repo.state.value.draft)
        assertTrue(repo.state.value.draftDirty)
    }
    @Test fun lowConfidenceAndWarningPayloadNeverBecomeConfirmedCw() = runTest {
        val fake = Fake()
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent()
        val cw = AgentDecodedCwMessageDto("XX1TEST", 700.0, 20.0, 12.0, confidence = .4)
        fake.events.emit(AgentEventDto(1, Time, "CwDecoded", "Synthetic", 1, decodedCw = cw))
        fake.events.emit(AgentEventDto(2, Time, "Warning", "Synthetic", 1, decodedCw = cw.copy(confidence = 1.0), uncertainCw = cw))
        runCurrent()
        assertTrue(repo.state.value.receivedCw.isEmpty())
        assertEquals("XX1TEST", repo.state.value.uncertainCw?.text)
        assertEquals(0, fake.sendCalls)
    }
    @Test fun reconnectStartsObserverAndResyncsCanonicalServerHistory() = runTest {
        val fake = Fake()
        val repo = repository(fake, backgroundScope)
        repo.start(Node, null, "synthetic-client"); runCurrent()
        repo.takeControl(); runCurrent()
        fake.snapshot = fake.snapshot.copy(revision = 4, history = listOf(StationExchangeDto(1, Time, true, "XX1TEST DE XX0TEST", true, 14060000)))
        repo.start(Node, null, "synthetic-client"); runCurrent()
        assertFalse(repo.state.value.hasControl)
        assertEquals(4L, repo.state.value.session?.revision)
        assertEquals(1, repo.state.value.session?.history?.size)
    }
    @Test fun countdownUsesServerTimeAndMonotonicElapsedInsteadOfPhoneWallClock() {
        assertEquals(5000L, StationClock.parseMillis("2026-01-02T00:00:05Z")!! - StationClock.parseMillis("2026-01-02T03:00:00+03:00")!!)
        assertEquals(3L, StationClock.remainingSeconds("2026-01-02T00:00:05Z", "2026-01-02T00:00:00.0000000+00:00", 10, 2_000_000_010))
        assertEquals(0L, StationClock.remainingSeconds("2026-01-02T00:00:05Z", "2026-01-02T00:00:00Z", 0, 10_000_000_000))
        assertNull(StationClock.parseMillis("invalid"))
    }
    @Test fun passwordEncodingIsStableAndDoesNotTrimMeaningfulSpaces() {
        assertEquals(64, StationPassword.encode("synthetic-password").length)
        assertEquals(StationPassword.encode("synthetic-password"), StationPassword.encode("synthetic-password"))
        assertNotEquals(StationPassword.encode("synthetic-password"), StationPassword.encode(" synthetic-password"))
        assertTrue(StationPassword.encode("synthetic-password").matches(Regex("[A-F0-9]{64}")))
    }
    private fun repository(fake: Fake, scope: CoroutineScope, store: SessionDraftStore = MemorySessionDraftStore()) =
        AgentSessionRepository(scope, AgentTransportProvider { _, _, _ -> fake }, draftStore = store)
    private class Fake : AgentTransport {
        val events = MutableSharedFlow<AgentEventDto>(extraBufferCapacity = 8)
        var snapshot = StationSessionDto("synthetic-station", 1, "SemiAutomatic", "Idle", "Listening", "listening", serverTimeUtc = Time)
        var sendCalls = 0; var stopCalls = 0; var pauseCalls = 0; var releaseCalls = 0; var updateCalls = 0
        var blockTransmit = false; var rejectUpdate = false
        var connected = true; var connectCalls = 0; var failConnect = false; var blockConnect = false
        var receptionReady: Boolean? = null; var failStatusAfterTransmit = false; var sendFailure: AgentHttpException? = null
        override suspend fun getHealth() = AgentHealthDto("1.0", "synthetic", "Healthy", Time, Time, "Robot", listOf("station-session", "simulation"))
        override suspend fun getStatus(): AgentStatusDto {
            if (sendCalls > 0 && failStatusAfterTransmit) throw java.io.IOException("Synthetic refresh failure")
            return AgentStatusDto("1.0", 1, Time, "Manual", "Receiving",
                AgentRadioStatusDto("Training", if (connected) "Connected" else "Disconnected", 14060000, "Cw", false, true), AgentAudioStatusDto("Connected", "Training", receptionReady != false))
        }
        override suspend fun connectRadio(lease: String): AgentStatusDto {
            connectCalls++
            if (blockConnect) awaitCancellation()
            if (failConnect) throw java.io.IOException("Synthetic radio preparation failure")
            connected = true; return getStatus()
        }
        override suspend fun getSession() = snapshot
        override suspend fun getSettings() = AgentSettingsDto(hardware = AgentHardwareSettingsDto(baudRate = 19200, hasSavedAudioInput = true), isTraining = true)
        override fun events(): Flow<AgentEventDto> = events
        override suspend fun getHandoff(): OperatorHandoffSummaryDto? = null
        override suspend fun acquireLease(clientName: String) = OperatorLeaseResponseDto("synthetic-lease", clientName, "2026-01-02T00:01:00Z")
        override suspend fun renewLease(lease: String) = acquireLease("Synthetic client")
        override suspend fun releaseLease(lease: String) { releaseCalls++ }
        override suspend fun updateSession(lease: String, request: UpdateSessionDto): StationSessionDto {
            updateCalls++
            if (rejectUpdate) throw AgentHttpException(409, "session_revision_conflict")
            snapshot = snapshot.copy(revision = snapshot.revision + 1, mode = request.mode, draftText = request.draftText ?: snapshot.draftText)
            return snapshot
        }
        override suspend fun sendCw(lease: String, request: SendCwRequestDto): SendCwResponseDto {
            sendCalls++; if (blockTransmit) awaitCancellation()
            sendFailure?.let { throw it }
            return SendCwResponseDto(true, request.text.length, request.wordsPerMinute, true, Time, receptionReady)
        }
        override suspend fun stopRadio(): StopResponseDto { stopCalls++; return StopResponseDto(true, 2, Time) }
        override suspend fun pauseSession(afterCurrentQso: Boolean): StationSessionDto {
            pauseCalls++; snapshot = snapshot.copy(runState = "Paused", revision = snapshot.revision + 1); return snapshot
        }
    }
    companion object {
        private const val Time = "2026-01-02T00:00:00Z"
        private val Node = ConnectionNode("synthetic-node", "Training", "https://station.example.invalid", false)
    }
}
