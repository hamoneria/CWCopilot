package app.cwcopilot.mobile.core.network

import app.cwcopilot.mobile.core.network.dto.*
import kotlinx.coroutines.flow.Flow

interface AgentTransport {
    suspend fun getHealth(): AgentHealthDto

    suspend fun getStatus(): AgentStatusDto

    fun events(): Flow<AgentEventDto>
    fun audio(): Flow<AgentAudioPcmDto> = kotlinx.coroutines.flow.emptyFlow()

    suspend fun getSession(): StationSessionDto = unsupported()
    suspend fun getSettings(): AgentSettingsDto = unsupported()
    suspend fun getLogbook(): AgentLogbookDto = unsupported()
    suspend fun updateSession(lease: String, request: UpdateSessionDto): StationSessionDto = unsupported()
    suspend fun startSession(lease: String, request: StartSessionDto): StationSessionDto = unsupported()
    suspend fun pauseSession(afterCurrentQso: Boolean): StationSessionDto = unsupported()
    suspend fun recoverSession(lease: String, revision: Long): StationSessionDto = unsupported()
    suspend fun acquireLease(clientName: String): OperatorLeaseResponseDto = unsupported()
    suspend fun renewLease(lease: String): OperatorLeaseResponseDto = unsupported()
    suspend fun releaseLease(lease: String): Unit = unsupported()
    suspend fun getHandoff(): OperatorHandoffSummaryDto? = unsupported()
    suspend fun requestHandoff(clientName: String): OperatorHandoffTicketDto = unsupported()
    suspend fun resolveHandoff(lease: String, requestId: String, approve: Boolean): OperatorHandoffSummaryDto = unsupported()
    suspend fun claimHandoff(claim: String): OperatorHandoffClaimResponseDto = unsupported()
    suspend fun startReceive(configuration: ConfigureReceiveRequestDto, lease: String? = null): AgentStatusDto = unsupported()
    suspend fun connectRadio(lease: String): AgentStatusDto = unsupported()
    suspend fun sendCw(lease: String, request: SendCwRequestDto): SendCwResponseDto = unsupported()
    suspend fun stopRadio(): StopResponseDto = unsupported()
}

private fun unsupported(): Nothing = throw AgentProtocolException("Station operation is unavailable.")

class AgentHttpException(
    val statusCode: Int,
    val code: String? = null,
) : Exception("Agent HTTP request failed with status $statusCode.")

class AgentProtocolException(message: String) : Exception(message)
