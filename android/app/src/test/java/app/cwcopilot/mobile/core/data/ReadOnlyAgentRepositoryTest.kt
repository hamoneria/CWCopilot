package app.cwcopilot.mobile.core.data

import app.cwcopilot.mobile.core.network.AgentTransport
import app.cwcopilot.mobile.core.network.AgentTransportProvider
import app.cwcopilot.mobile.core.network.dto.AgentAudioStatusDto
import app.cwcopilot.mobile.core.network.dto.AgentDecodedCwMessageDto
import app.cwcopilot.mobile.core.network.dto.AgentEventDto
import app.cwcopilot.mobile.core.network.dto.AgentHealthDto
import app.cwcopilot.mobile.core.network.dto.AgentRadioStatusDto
import app.cwcopilot.mobile.core.network.dto.AgentStatusDto
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class AgentSessionRepositoryTest {
    @Test
    fun sequenceGapAndNewerRevisionTriggerFullStatusResync() = runTest {
        val transport = FakeTransport(
            events = listOf(
                event(sequence = 1, statusRevision = 1, type = "FutureEvent"),
                event(
                    sequence = 3,
                    statusRevision = 2,
                    type = "CwDecoded",
                    decoded = AgentDecodedCwMessageDto(
                        text = "CQ CQ DE XX1TEST",
                        toneFrequencyHz = 700.0,
                        wordsPerMinute = 18.0,
                        envelopeContrastDb = 12.0,
                        radioFrequencyHz = 7_030_000,
                    ),
                ),
            ),
        )
        val repository = AgentSessionRepository(
            scope = backgroundScope,
            transportProvider = AgentTransportProvider { _, _, _ -> transport },
            backoffPolicy = ReconnectBackoffPolicy(kotlin.random.Random(1)),
        )

        repository.start(node(), null, "android-synthetic-instance")
        runCurrent()

        val state = repository.state.value
        assertEquals(AgentConnectionPhase.Online, state.phase)
        assertEquals(2, transport.statusCalls)
        assertEquals(1, state.statusResyncCount)
        assertEquals("CQ CQ DE XX1TEST", state.receivedCw.single().text)
        assertEquals(3L, state.lastEventSequence)

        repository.stop()
        assertEquals(AgentConnectionPhase.Offline, repository.state.value.phase)
        assertNull(repository.state.value.lastEventSequence)
    }

    @Test
    fun incompatibleProtocolStopsBeforeStatusAndEvents() = runTest {
        val transport = FakeTransport(
            protocolVersion = "2.0",
            events = emptyList(),
        )
        val repository = AgentSessionRepository(
            scope = backgroundScope,
            transportProvider = AgentTransportProvider { _, _, _ -> transport },
        )

        repository.start(node(), null, "android-synthetic-instance")
        runCurrent()

        assertEquals(AgentConnectionPhase.Incompatible, repository.state.value.phase)
        assertEquals(0, transport.statusCalls)
        assertEquals(0, transport.eventSubscriptions)
    }

    @Test
    fun backoffIsBoundedAndIncludesSmallJitter() {
        val policy = ReconnectBackoffPolicy(kotlin.random.Random(2))

        assertTrue(policy.delayMillis(1) in 900..1_100)
        assertTrue(policy.delayMillis(2) in 1_800..2_200)
        assertTrue(policy.delayMillis(99) in 27_000..33_000)
    }

    private class FakeTransport(
        private val protocolVersion: String = "1.0",
        private val events: List<AgentEventDto>,
    ) : AgentTransport {
        var statusCalls = 0
        var eventSubscriptions = 0

        override suspend fun getHealth(): AgentHealthDto =
            AgentHealthDto(
                protocolVersion = protocolVersion,
                serviceVersion = "simulation-1.0",
                status = "SIMULATION",
                startedAtUtc = Timestamp,
                timestampUtc = Timestamp,
                accessRole = "Viewer",
            )

        override suspend fun getStatus(): AgentStatusDto {
            statusCalls++
            return status(revision = statusCalls.toLong())
        }

        override fun events(): Flow<AgentEventDto> = flow {
            eventSubscriptions++
            events.forEach { emit(it) }
            awaitCancellation()
        }
    }

    private companion object {
        const val Timestamp = "2026-01-02T03:04:05+00:00"

        fun node() = ConnectionNode(
            id = "synthetic-node",
            displayName = "Synthetic node",
            origin = "https://agent.example.invalid:7310",
            trustedHttp = false,
        )

        fun status(revision: Long) = AgentStatusDto(
            protocolVersion = "1.0",
            revision = revision,
            timestampUtc = Timestamp,
            runMode = "Manual",
            activity = "Receiving",
            radio = AgentRadioStatusDto(
                model = "SIMULATION",
                connectionState = "Connected",
                frequencyHz = 7_030_000,
                mode = "Cw",
                isTransmitting = false,
                transmitInterlockEnabled = true,
            ),
            audio = AgentAudioStatusDto(
                connectionState = "Connected",
                inputDisplayName = "Synthetic audio",
                isMonitoring = true,
            ),
        )

        fun event(
            sequence: Long,
            statusRevision: Long,
            type: String,
            decoded: AgentDecodedCwMessageDto? = null,
        ) = AgentEventDto(
            sequence = sequence,
            timestampUtc = Timestamp,
            type = type,
            message = "Synthetic event.",
            statusRevision = statusRevision,
            decodedCw = decoded,
            code = if (decoded == null) "future.event" else "cw.decoded",
        )
    }
}

