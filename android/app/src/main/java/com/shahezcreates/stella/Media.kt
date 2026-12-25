package com.shahezcreates.stella

import android.content.ComponentName
import android.content.Context
import android.graphics.Bitmap
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.SystemClock
import android.provider.Settings
import android.service.notification.NotificationListenerService

/** Exists so Android lets Stella see what's playing. It doesn't read notifications. */
class MediaListener : NotificationListenerService() {
    override fun onListenerConnected() = Media.start(this)
}

/** The song playing on the phone, whichever app plays it. */
object Media {
    class Song(val title: String, val artist: String, val art: Bitmap?, val duration: Long) {
        val key = "$title|$artist"
        /** The cover's main colour, or null without a cover. */
        val colour: Int? = art?.let { Look.colours(Bitmap.createScaledBitmap(it.copy(Bitmap.Config.ARGB_8888, false), 32, 32, true)).first }
    }

    var song: Song? = null; private set
    var playing = false; private set
    val listeners = mutableSetOf<() -> Unit>()
    private var controller: MediaController? = null
    private var manager: MediaSessionManager? = null
    private var sessions = emptyList<MediaController>()

    private val watch = object : MediaController.Callback() {
        override fun onMetadataChanged(metadata: MediaMetadata?) = update()
        override fun onPlaybackStateChanged(state: PlaybackState?) = pick()
        override fun onSessionDestroyed() = pick()
    }
    private val changed = MediaSessionManager.OnActiveSessionsChangedListener { follow(it.orEmpty()) }

    fun allowed(context: Context): Boolean =
        Settings.Secure.getString(context.contentResolver, "enabled_notification_listeners").orEmpty()
            .split(':').any { ComponentName.unflattenFromString(it)?.packageName == context.packageName }

    fun start(context: Context) {
        if (manager != null || !allowed(context)) return
        val m = context.applicationContext.getSystemService(MediaSessionManager::class.java)
        val me = ComponentName(context, MediaListener::class.java)
        try {
            m.addOnActiveSessionsChangedListener(changed, me, main)
            manager = m
            main.post { follow(m.getActiveSessions(me)) }
        } catch (_: SecurityException) {
            // access was switched off in between; the next start tries again
        }
    }

    private fun follow(list: List<MediaController>) {
        sessions.forEach { it.unregisterCallback(watch) }
        sessions = list
        sessions.forEach { it.registerCallback(watch, main) }
        pick()
    }

    /** Follows whichever app is playing; when none is, stays with the one shown last. */
    private fun pick() {
        controller = sessions.firstOrNull { it.playbackState?.state == PlaybackState.STATE_PLAYING }
            ?: sessions.firstOrNull { it.sessionToken == controller?.sessionToken }
            ?: sessions.firstOrNull()
        update()
    }

    private fun update() {
        val m = controller?.metadata
        val title = m?.getString(MediaMetadata.METADATA_KEY_TITLE).orEmpty()
        song = if (m == null || title.isEmpty()) null else Song(
            title,
            m.getString(MediaMetadata.METADATA_KEY_ARTIST) ?: m.getString(MediaMetadata.METADATA_KEY_ALBUM_ARTIST).orEmpty(),
            m.getBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART) ?: m.getBitmap(MediaMetadata.METADATA_KEY_ART),
            m.getLong(MediaMetadata.METADATA_KEY_DURATION),
        )
        playing = controller?.playbackState?.state == PlaybackState.STATE_PLAYING
        listeners.toList().forEach { it() }
    }

    /** Where the song is right now, in milliseconds. */
    fun position(): Long {
        val s = controller?.playbackState ?: return 0
        if (s.state != PlaybackState.STATE_PLAYING) return s.position
        return s.position + ((SystemClock.elapsedRealtime() - s.lastPositionUpdateTime) * s.playbackSpeed).toLong()
    }

    fun toggle() { controller?.transportControls?.run { if (playing) pause() else play() } }
    fun next() { controller?.transportControls?.skipToNext() }
    fun previous() { controller?.transportControls?.skipToPrevious() }
    fun seek(ms: Long) { controller?.transportControls?.seekTo(ms) }

    /** Shows a made-up song, for test renders. */
    internal fun preview(s: Song?, isPlaying: Boolean) {
        song = s
        playing = isPlaying
        listeners.toList().forEach { it() }
    }
}
