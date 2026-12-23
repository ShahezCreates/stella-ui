package com.shahezcreates.stella

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.media.audiofx.Visualizer
import kotlin.math.hypot
import kotlin.math.max

/** How loud the phone's sound is right now, split into bass, middle and treble.
 *  Android files this under the microphone permission, but it listens to the music, not the room. */
class AudioMeter {
    var bass = 0f; private set
    var middle = 0f; private set
    var treble = 0f; private set
    var working = false; private set
    private var v: Visualizer? = null
    private val gain = floatArrayOf(8f, 8f, 8f)

    fun start(context: Context) {
        if (v != null || context.checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) return
        v = runCatching {
            Visualizer(0).apply {
                captureSize = 256.coerceIn(Visualizer.getCaptureSizeRange()[0], Visualizer.getCaptureSizeRange()[1])
                setDataCaptureListener(object : Visualizer.OnDataCaptureListener {
                    override fun onWaveFormDataCapture(v: Visualizer, wave: ByteArray, rate: Int) = Unit
                    override fun onFftDataCapture(v: Visualizer, fft: ByteArray, rate: Int) = read(fft)
                }, Visualizer.getMaxCaptureRate(), false, true)
                enabled = true
            }
        }.getOrNull()   // some phones refuse; the glow then breathes on its own
    }

    fun stop() {
        runCatching { v?.enabled = false; v?.release() }
        v = null
        working = false
    }

    internal fun read(fft: ByteArray) {
        val bins = fft.size / 2
        fun band(from: Int, to: Int, i: Int): Float {
            var sum = 0f
            for (n in from until to) sum += hypot(fft[n * 2].toFloat(), fft[n * 2 + 1].toFloat())
            val raw = sum / (to - from)
            // follow the song's own loudest moments, so quiet songs move as much as loud ones
            gain[i] = max(max(raw, gain[i] * 0.995f), 3f)
            return raw / gain[i]
        }
        bass = band(1, 4, 0)
        middle = band(4, bins / 6, 1)
        treble = band(bins / 6, bins / 2, 2)
        if (bass + middle + treble > 0.05f) working = true
    }
}
