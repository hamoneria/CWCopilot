package app.cwcopilot.mobile.core.data

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack

interface StationPcmSink {
    fun play(bytes: ByteArray, volume: Float): Boolean
    fun reset()
}

class StationPcmPlayback : StationPcmSink {
    private var track: AudioTrack? = null
    @Synchronized override fun play(bytes: ByteArray, volume: Float): Boolean {
        val output = track ?: AudioTrack.Builder()
            .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build())
            .setAudioFormat(AudioFormat.Builder().setSampleRate(16000).setChannelMask(AudioFormat.CHANNEL_OUT_MONO).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
            .setBufferSizeInBytes(maxOf(9600, AudioTrack.getMinBufferSize(16000, AudioFormat.CHANNEL_OUT_MONO, AudioFormat.ENCODING_PCM_16BIT)))
            .setTransferMode(AudioTrack.MODE_STREAM).build().also { it.play(); track = it }
        output.setVolume(volume.coerceIn(0f,1f))
        return output.write(bytes, 0, bytes.size, AudioTrack.WRITE_NON_BLOCKING) == bytes.size
    }
    @Synchronized override fun reset() { val previous = track; track = null; if (previous != null) try { previous.pause(); previous.flush() } finally { previous.release() } }
}
