package app.cwcopilot.mobile.core.network

import app.cwcopilot.mobile.core.model.AgentActivity
import app.cwcopilot.mobile.core.model.toWireValue
import app.cwcopilot.mobile.core.network.dto.AgentErrorDto
import app.cwcopilot.mobile.core.network.dto.AgentEventDto
import app.cwcopilot.mobile.core.network.dto.AgentHardwareDiscoveryDto
import app.cwcopilot.mobile.core.network.dto.AgentHealthDto
import app.cwcopilot.mobile.core.network.dto.AgentLogbookDto
import app.cwcopilot.mobile.core.network.dto.AgentSettingsDto
import app.cwcopilot.mobile.core.network.dto.AgentStationProfilesDto
import app.cwcopilot.mobile.core.network.dto.AgentStatusDto
import app.cwcopilot.mobile.core.network.dto.OperatorHandoffSummaryDto
import app.cwcopilot.mobile.core.network.dto.OperatorLeaseResponseDto
import app.cwcopilot.mobile.core.network.dto.QsoRobotArmStatusDto
import kotlinx.serialization.json.Json
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AgentContractFixtureTest {
    private val json: Json = AgentJson.format

    @Test fun optionalReceptionResultKeepsCompatibilityWithOlderServers() {
        val legacy = """{"accepted":true,"characterCount":1,"wordsPerMinute":20,"radioStateRestored":true,"completedAtUtc":"2026-01-02T00:00:00Z"}"""
        assertNull(json.decodeFromString<app.cwcopilot.mobile.core.network.dto.SendCwResponseDto>(legacy).receptionReady)
        val current = legacy.dropLast(1) + ",\"receptionReady\":false}"
        val response = json.decodeFromString<app.cwcopilot.mobile.core.network.dto.SendCwResponseDto>(current)
        assertTrue(response.accepted)
        assertEquals(false, response.receptionReady)
    }

    @Test
    fun canonicalStationSessionFixtureIncludesHistoryDraftAndFutureExchanges() {
        val session = decode<app.cwcopilot.mobile.core.network.dto.StationSessionDto>("station-session.json")
        assertEquals(42L, session.revision)
        assertEquals("SemiAutomatic", session.mode)
        assertEquals("XX1TEST", session.remoteCallsign)
        assertEquals("579", session.receivedRst)
        assertTrue(session.history.single().confirmed)
        assertEquals(2, session.expectations.size)
        assertEquals(14_060_000L, session.automation?.frequencyHz)
        assertEquals("synthetic_decision", session.decisions?.single()?.code)
        assertEquals(2, session.aiRequestsUsed)
        assertEquals(18, session.aiRequestsRemaining)
        assertEquals("chat", session.aiConversationStyle)
    }

    @Test
    fun healthFixtureMatchesProtocolVersionAndRole() {
        val health = decode<AgentHealthDto>("health-viewer.json")

        assertEquals("1.0", health.protocolVersion)
        assertEquals("Viewer", health.accessRole)
    }

    @Test
    fun allStatusFixturesDecode() {
        val names = listOf(
            "status-offline.json",
            "status-rx.json",
            "status-tx.json",
            "status-radio-error.json",
            "status-audio-error.json",
        )

        val statuses = names.map { decode<AgentStatusDto>(it) }

        assertEquals(names.size, statuses.size)
        assertTrue(statuses.zipWithNext().all { (first, second) -> second.revision > first.revision })
        assertNull(statuses.first().operatorLease)
        assertTrue(statuses[2].radio.isTransmitting)
    }

    @Test
    fun unknownEnumAndAdditionalFieldDoNotBreakStatus() {
        val status = decode<AgentStatusDto>("status-unknown-enum-extra-field.json")
        val activity = status.activity.toWireValue<AgentActivity>()

        assertEquals("FutureActivity", activity.raw)
        assertNull(activity.known)
    }

    @Test
    fun structuredEventFixturesDecodeWithoutParsingMessages() {
        val cw = decode<AgentEventDto>("event-cw-decoded.json")
        val audio = decode<AgentEventDto>("event-audio-visualization.json")
        val logged = decode<AgentEventDto>("event-qso-logged.json")
        val unknown = decode<AgentEventDto>("event-unknown-extra-field.json")

        assertEquals("XX1TEST", logged.loggedQso?.callsign)
        assertEquals("CQ CQ DE XX1TEST", cw.decodedCw?.text)
        assertEquals(4, audio.audioVisualization?.spectrumDbfs?.size)
        assertEquals("FutureEvent", unknown.type)
        assertEquals("future.event", unknown.code)
    }

    @Test
    fun settingsStationsDiscoveryLogbookAndArmFixturesDecode() {
        val settings = decode<AgentSettingsDto>("settings.json")
        val stations = decode<AgentStationProfilesDto>("stations.json")
        val discovery = decode<AgentHardwareDiscoveryDto>("hardware-discovery.json")
        val logbook = decode<AgentLogbookDto>("logbook.json")
        val arm = decode<QsoRobotArmStatusDto>("robot-arm.json")

        assertEquals("XX0TEST", settings.operator?.callsign)
        assertEquals(stations.activeProfileId, stations.profiles.single().id)
        assertTrue(discovery.audioInputs.single().isDefault)
        assertEquals("XX1TEST", logbook.entries.single().callsign)
        assertEquals(2, arm.remainingMessages)
    }

    @Test
    fun leaseAndAllHandoffStatesDecode() {
        val lease = decode<OperatorLeaseResponseDto>("lease-response.json")
        val states = listOf("pending", "approved", "denied", "expired").map { state ->
            decode<OperatorHandoffSummaryDto>("handoff-$state.json").state
        }

        assertEquals("Android synthetic client", lease.clientName)
        assertEquals(listOf("Pending", "Approved", "Denied", "Expired"), states)
    }

    @Test
    fun allDocumentedErrorShapesDecodeWithoutDependingOnMessageText() {
        val names = listOf(
            "error-400.json",
            "error-401.json",
            "error-403.json",
            "error-409-lease.json",
            "error-409-takeover.json",
            "error-503.json",
            "error-504.json",
        )

        val errors = names.map { decode<AgentErrorDto>(it) }

        assertTrue(errors.all { it.error != null })
        assertEquals("Android synthetic client", errors[3].currentLease?.clientName)
        assertTrue(errors[4].message != null)
    }

    private inline fun <reified T> decode(fileName: String): T =
        json.decodeFromString(readFixture(fileName))

    private fun readFixture(fileName: String): String =
        checkNotNull(javaClass.classLoader?.getResource(fileName)) {
            "Missing shared contract fixture: $fileName"
        }.readText()
}
