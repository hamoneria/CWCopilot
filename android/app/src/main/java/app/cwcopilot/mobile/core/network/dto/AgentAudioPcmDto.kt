package app.cwcopilot.mobile.core.network.dto

import kotlinx.serialization.Serializable

@Serializable data class AgentAudioPcmDto(val sequence: Long, val timestampUtc: String,
    val sampleRate: Int, val channels: Int, val pcm16: String, val discontinuity: Boolean = false)
