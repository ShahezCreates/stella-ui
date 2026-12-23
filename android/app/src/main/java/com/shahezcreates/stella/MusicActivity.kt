package com.shahezcreates.stella

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.ComposeShader
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.PorterDuff
import android.graphics.RectF
import android.graphics.Shader
import android.graphics.Typeface
import android.os.Bundle
import android.os.SystemClock
import android.text.TextPaint
import android.text.TextUtils
import android.text.format.DateFormat
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import java.util.Date
import java.util.Random
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin

/** Full-screen music: lyrics in time with the song, and light along the edges in the mood of the song. */
class MusicActivity : Activity() {
    private lateinit var view: MusicView
    private val songs = { view.prepare() }

    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        window.attributes = window.attributes.apply { layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES }
        view = MusicView(this)
        view.onSound = ::switchSound
        view.onClose = ::finish
        setContentView(view)
        Media.listeners += songs
    }

    override fun onDestroy() { Media.listeners -= songs; super.onDestroy() }

    override fun onWindowFocusChanged(focus: Boolean) {
        super.onWindowFocusChanged(focus)
        @Suppress("DEPRECATION")
        if (focus) window.decorView.systemUiVisibility = View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY or View.SYSTEM_UI_FLAG_FULLSCREEN or
            View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or View.SYSTEM_UI_FLAG_LAYOUT_STABLE or
            View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
    }

    override fun onResume() {
        super.onResume()
        if (Prefs(this).followSound) view.meter.start(this)
        view.running = true
    }

    override fun onPause() {
        view.running = false
        view.meter.stop()
        super.onPause()
    }

    private fun switchSound() {
        val prefs = Prefs(this)
        when {
            prefs.followSound -> { prefs.followSound = false; view.meter.stop() }
            checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED -> { prefs.followSound = true; view.meter.start(this) }
            else -> requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), 1)
        }
    }

    override fun onRequestPermissionsResult(code: Int, names: Array<out String>, results: IntArray) {
        if (results.firstOrNull() != PackageManager.PERMISSION_GRANTED) return
        Prefs(this).followSound = true
        view.meter.start(this)
    }
}

class MusicView(context: Context) : View(context) {
    /** A few shades of one mood each, never a rainbow; the same families as on Windows. */
    private class Family(val hue: Float, val lively: Boolean, vararg val c: Int)

    private val families = listOf(
        Family(250f, true, 0xFF4285F4.toInt(), 0xFF9B72CB.toInt(), 0xFFD9659E.toInt()),
        Family(140f, false, 0xFF2EA06E.toInt(), 0xFF78D28C.toInt(), 0xFF1E785A.toInt()),
        Family(335f, true, 0xFFEC70A0.toInt(), 0xFFFAA0BE.toInt(), 0xFFC84682.toInt()),
        Family(35f, true, 0xFFFFB03C.toInt(), 0xFFFF783C.toInt(), 0xFFFFD26E.toInt()),
        Family(275f, false, 0xFF8C64E6.toInt(), 0xFFB98CFF.toInt(), 0xFF6946BE.toInt()),
        Family(25f, false, 0xFFB07850.toInt(), 0xFFD6A06E.toInt(), 0xFF82563C.toInt()),
        Family(195f, false, 0xFF28AAD2.toInt(), 0xFF5AD2DC.toInt(), 0xFF286EC8.toInt()),
        Family(0f, true, 0xFFE64650.toInt(), 0xFFFF7864.toInt(), 0xFFB42846.toInt()),
    )
    private val styles = listOf("reel" to "Reel", "spotlight" to "Spotlight", "typewriter" to "Typewriter", "stack" to "Stack", "minimal" to "Minimal")

    val meter = AudioMeter()
    var onSound: (() -> Unit)? = null
    var onClose: (() -> Unit)? = null
    var running = false
        set(v) { field = v; if (v) { prepare(); invalidate() } }

    private val prefs = Prefs(context)
    private val start = SystemClock.elapsedRealtime()
    private var lines: List<Lyrics.Line>? = null
    private var loading = false
    private var shownFor: String? = null
    private var back: Bitmap? = null
    private var colour = Look.accent
    private var from = families[0]
    private var to = families[0]
    private var blend = 1f
    private var turnedAt = 0.0
    private var energy = 0.4f
    private val edge = FloatArray(4)       // top, right, bottom, left
    private val p = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    private val type = TextPaint(Paint.ANTI_ALIAS_FLAG)
    private val hits = ArrayList<Pair<RectF, () -> Unit>>()
    private val box = RectF()

    /** New song: its colours, its background and its lyrics. */
    fun prepare() {
        val song = Media.song
        invalidate()
        if (song?.key == shownFor && shownFor != null) return
        shownFor = song?.key
        colour = song?.colour ?: Look.accent
        back = song?.art?.let {
            val tiny = Bitmap.createScaledBitmap(it.copy(Bitmap.Config.ARGB_8888, false), 12, 12, true)
            Look.smooth(tiny, 180, 180)
        }
        turn(null)
        lines = null
        if (song == null) return
        loading = true
        Lyrics.load(song.title, song.artist, (song.duration / 1000).toInt()) {
            if (shownFor == song.key) { lines = it; loading = false; invalidate() }
        }
    }

    internal fun preview(l: List<Lyrics.Line>?) { lines = l; loading = false }

    /** Drifts to the colour family that suits the mood and lies nearest to the cover's colour. */
    private fun turn(avoid: Family?) {
        val lively = energy > 0.55f
        val hue = Look.hue(colour)
        from = to
        to = families.filter { it.lively == lively && it !== avoid }.minByOrNull { f -> abs(f.hue - hue).let { min(it, 360 - it) } }!!
        blend = 0f
        turnedAt = now()
    }

    private fun now() = (SystemClock.elapsedRealtime() - start) / 1000.0

    override fun onDraw(c: Canvas) {
        val t = now()
        hits.clear()
        background(c)
        step(t)
        for (side in 0..3) glow(c, side, t)
        clock(c)
        val song = Media.song
        val area = RectF(width * 0.07f, dp(190f), width * 0.93f, height - dp(300f))
        when {
            song == null -> {
                middle(c, "Nothing is playing", 26f, 230, area.centerY(), medium)
                val hint = if (Media.allowed(context)) "Start a song in any music app" else "Connect your music in Stella settings first"
                middle(c, hint, 15f, 160, area.centerY() + dp(32f))
            }
            lines != null -> lyrics(c, lines!!, Media.position() / 1000.0 + 0.05, area)
            else -> {
                wrapped(c, song.title, 34f, area, area.centerY() - dp(20f))
                middle(c, if (loading) "Finding the lyrics" else "No synced lyrics for this song", 14f, 150, area.centerY() + dp(60f))
            }
        }
        if (song != null) card(c, song)
        if (running) postInvalidateDelayed(if (Media.playing) 24 else 90)
    }

    private fun background(c: Canvas) {
        c.drawColor(0xFF0A0A10.toInt())
        p.color = Color.BLACK
        val b = back
        box.set(0f, 0f, width.toFloat(), height.toFloat())
        if (b != null) {
            box.inset(-(height - width) / 2f, 0f)
            c.drawBitmap(b, null, box, p)
            c.drawColor(0x9606060A.toInt())
        } else {
            p.shader = LinearGradient(0f, 0f, 0f, height.toFloat(), Look.mix(0xFF0A0A10.toInt(), colour, 0.28f), 0xFF0A0A10.toInt(), Shader.TileMode.CLAMP)
            c.drawRect(box, p)
            p.shader = null
        }
    }

    private fun step(t: Double) {
        val target = if (!Media.playing) floatArrayOf(0f, 0f, 0f, 0f)
        else if (meter.working) floatArrayOf(meter.treble, meter.middle, meter.bass, meter.middle * 0.7f + meter.bass * 0.3f)
        // without the sound itself the light simply breathes
        else FloatArray(4) { 0.42f + 0.16f * sin(t * (0.7 + it * 0.13) + it * 1.6).toFloat() }
        for (i in 0..3) edge[i] += (target[i] - edge[i]) * if (target[i] > edge[i]) 0.6f else 0.14f
        energy = energy * 0.99f + edge.max() * 0.01f
        if (blend < 1) blend = min(1f, blend + 0.012f)
        else if (Media.playing && t - turnedAt > 40) turn(to)
    }

    /** A clean band of light along one edge: three calm colours flowing along it, fading inwards, with a fine bright rim. */
    private fun glow(c: Canvas, side: Int, t: Double) {
        val k = min(1f, edge[side] * 1.15f).pow(0.8f)
        if (k < 0.03f) return
        val flat = side == 0 || side == 2
        val span = (if (flat) width else height).toFloat()
        val phase = side * 1.7
        val len = span * (0.5f + 0.5f * k)
        val mid = (span * (0.5 + 0.12 * sin(t * (0.16 + side * 0.03) + phase))).toFloat()
        val depth = dp(18f + 46f * k)
        val shift = ((t * 0.08 + phase * 0.3) % 1.0 * 3).toInt()
        fun tone(i: Int) = Look.mix(Look.mix(from.c[(i + shift) % 3], to.c[(i + shift) % 3], blend), colour, 0.12f)
        fun along(peak: Int): LinearGradient {
            val cs = intArrayOf(Look.alpha(tone(0), 0), Look.alpha(tone(0), peak * 4 / 5), Look.alpha(tone(1), peak), Look.alpha(tone(2), peak * 4 / 5), Look.alpha(tone(2), 0))
            val at = floatArrayOf(0f, 0.25f, 0.5f, 0.75f, 1f)
            return if (flat) LinearGradient(mid - len / 2, 0f, mid + len / 2, 0f, cs, at, Shader.TileMode.CLAMP)
            else LinearGradient(0f, mid - len / 2, 0f, mid + len / 2, cs, at, Shader.TileMode.CLAMP)
        }
        val fade = intArrayOf(Color.BLACK, Color.argb(115, 0, 0, 0), Color.argb(38, 0, 0, 0), 0)
        val stops = floatArrayOf(0f, 0.3f, 0.6f, 1f)
        val w = width.toFloat()
        val h = height.toFloat()
        val rim = dp(1.4f)
        val inwards: LinearGradient
        val line = RectF()
        when (side) {
            0 -> { inwards = LinearGradient(0f, 0f, 0f, depth, fade, stops, Shader.TileMode.CLAMP); box.set(0f, 0f, w, depth); line.set(0f, 0f, w, rim) }
            1 -> { inwards = LinearGradient(w, 0f, w - depth, 0f, fade, stops, Shader.TileMode.CLAMP); box.set(w - depth, 0f, w, h); line.set(w - rim, 0f, w, h) }
            2 -> { inwards = LinearGradient(0f, h, 0f, h - depth, fade, stops, Shader.TileMode.CLAMP); box.set(0f, h - depth, w, h); line.set(0f, h - rim, w, h) }
            else -> { inwards = LinearGradient(0f, 0f, depth, 0f, fade, stops, Shader.TileMode.CLAMP); box.set(0f, 0f, depth, h); line.set(0f, 0f, rim, h) }
        }
        p.color = Color.BLACK
        p.shader = ComposeShader(along((95 + 110 * k).toInt()), inwards, PorterDuff.Mode.DST_IN)
        c.drawRect(box, p)
        p.shader = along((150 + 100 * k).toInt())
        c.drawRect(line, p)
        p.shader = null
    }

    // ---- words ----
    private fun font(size: Float, face: Typeface, alpha: Int, colour: Int = Color.WHITE) {
        type.textSize = dp(size)
        type.typeface = face
        type.color = Look.alpha(colour, alpha)
        type.textAlign = Paint.Align.LEFT
    }

    private fun middle(c: Canvas, s: String, size: Float, alpha: Int, y: Float, face: Typeface = Typeface.DEFAULT) {
        font(size, face, alpha)
        val cut = TextUtils.ellipsize(s, type, width * 0.86f, TextUtils.TruncateAt.END).toString()
        c.drawText(cut, (width - type.measureText(cut)) / 2, y, type)
    }

    /** Breaks words into centred rows and hands back each word's place. */
    private fun rows(words: List<String>, room: Float): List<List<Int>> {
        val gap = type.measureText(" ")
        val out = mutableListOf(mutableListOf<Int>())
        var used = 0f
        words.forEachIndexed { i, w ->
            val l = type.measureText(w)
            if (used > 0 && used + gap + l > room) { out += mutableListOf<Int>(); used = 0f }
            out.last() += i
            used += l + if (used > 0) gap else 0f
        }
        return out
    }

    private fun wrapped(c: Canvas, s: String, size: Float, area: RectF, y: Float) = block(c, s.split(' '), size, area, y, medium) { 245 }

    private fun block(c: Canvas, words: List<String>, size: Float, area: RectF, y: Float, face: Typeface, alpha: (Int) -> Int) {
        // one very long word gets a smaller size instead of running off the screen
        font(size, face, 255)
        val widest = words.maxOf { type.measureText(it) }
        val fit = if (widest > area.width()) size * area.width() / widest else size
        font(fit, face, 255)
        val rows = rows(words, area.width())
        val tall = dp(fit) * 1.28f
        val gap = type.measureText(" ")
        var by = y - (rows.size - 1) * tall / 2 + dp(fit) * 0.35f
        for (r in rows) {
            var x = area.centerX() - (r.sumOf { type.measureText(words[it]).toDouble() }.toFloat() + gap * (r.size - 1)) / 2
            for (i in r) {
                type.alpha = alpha(i)
                c.drawText(words[i], x, by, type)
                x += type.measureText(words[i]) + gap
            }
            by += tall
        }
    }

    private fun lyrics(c: Canvas, all: List<Lyrics.Line>, pos: Double, area: RectF) {
        val i = all.indexOfLast { it.time <= pos }
        val words = all.getOrNull(i)?.words.orEmpty()
        if (words.isEmpty()) return middle(c, "♪", 40f, 150, area.centerY())
        val end = min(all.getOrNull(i + 1)?.time ?: (all[i].time + 5), all[i].time + 7)
        val sung = ((pos - all[i].time) / max(0.1, end - all[i].time)).coerceIn(0.0, 1.0).toFloat() * words.size
        val shown = (sung.toInt() + 1).coerceIn(1, words.size)
        val before = all.getOrNull(i - 1)?.text.orEmpty()
        val after = all.getOrNull(i + 1)?.text.orEmpty()
        when (prefs.lyricStyle) {
            "spotlight" -> {
                middle(c, before, 16f, 90, area.top + dp(14f))
                block(c, words, 38f, area, area.centerY(), medium) { (70 + 185 * (sung - it).coerceIn(0f, 1f)).toInt() }
                middle(c, after, 16f, 65, area.bottom - dp(6f))
            }
            "typewriter" -> typed(c, words.take(shown), before, area)
            "stack" -> stack(c, words, shown, area)
            "minimal" -> block(c, words, 23f, area, area.centerY(), Typeface.DEFAULT) { (240 * ((sung - it) * 2).coerceIn(0f, 1f)).toInt() }
            else -> reel(c, words, shown, sung, i, area)
        }
    }

    /** Sung words become points joined by thin lines; the word being sung is big, with a ring. */
    private fun reel(c: Canvas, words: List<String>, shown: Int, sung: Float, seed: Int, area: RectF) {
        val r = Random(seed * 7919L + words.size)
        val n = words.size
        val pts = List(n) { i ->
            // down the screen and swinging from side to side, since a phone is tall
            val u = if (n == 1) 0.4f else i / (n - 1f)
            val x = area.centerX() + (sin(i * 1.9 + seed) * area.width() * 0.33).toFloat() + (r.nextFloat() - 0.5f) * area.width() * 0.1f
            x to area.top + dp(20f) + u * (area.height() - dp(110f))
        }
        p.strokeWidth = dp(1.1f)
        p.color = Color.argb(120, 255, 255, 255)
        for (i in 1 until shown) c.drawLine(pts[i - 1].first, pts[i - 1].second, pts[i].first, pts[i].second, p)
        for (i in 0 until shown) {
            val (x, y) = pts[i]
            p.color = Color.argb(230, 255, 255, 255)
            c.drawCircle(x, y, dp(2.6f), p)
            val now = i == shown - 1
            val age = if (now) ((sung - i) * 3).coerceIn(0f, 1f) else 1f
            font(if (now) 46f else 15f, if (now) medium else Typeface.DEFAULT, if (now) (76 + 179 * age).toInt() else 185)
            if (type.measureText(words[i]) > area.width()) type.textSize *= area.width() / type.measureText(words[i])
            val w = type.measureText(words[i])
            if (now) {
                val ring = dp(14f + 4 * (1 - age))
                p.style = Paint.Style.STROKE
                p.color = Color.argb((55 + 200 * age).toInt(), 255, 255, 255)
                c.drawCircle(x, y, ring, p)
                p.style = Paint.Style.FILL
                c.drawLine(x - ring * 1.6f, y, x + ring * 1.6f, y, p)
                c.drawLine(x, y - ring * 1.6f, x, y + ring * 1.6f, p)
                c.drawText(words[i], (x - w / 2).coerceIn(area.left, max(area.left, area.right - w)), y + dp(66f), type)
            } else {
                c.drawText(words[i], (x + dp(8f)).coerceAtMost(area.right - w), y - dp(8f), type)
            }
        }
    }

    private fun typed(c: Canvas, words: List<String>, before: String, area: RectF) {
        font(15f, Typeface.MONOSPACE, 90)
        val top = area.top + area.height() * 0.28f
        c.drawText(TextUtils.ellipsize(before, type, area.width(), TextUtils.TruncateAt.END).toString(), area.left, top, type)
        p.color = Look.alpha(to.c[1], 190)
        c.drawRect(area.left, top + dp(16f), area.left + dp(34f), top + dp(19f), p)
        font(32f, Typeface.MONOSPACE, 245)
        val rows = rows(words, area.width())
        rows.forEachIndexed { n, r ->
            val cursor = if (n == rows.lastIndex && SystemClock.elapsedRealtime() % 1000 < 550) "▍" else ""
            c.drawText(r.joinToString(" ") { words[it] } + cursor, area.left, top + dp(62f + 44f * n), type)
        }
    }

    /** One word per row, the newest on a highlight, like a story sticker. */
    private fun stack(c: Canvas, words: List<String>, shown: Int, area: RectF) {
        var y = area.top + area.height() * 0.1f
        for (i in max(0, shown - 5) until shown) {
            val now = i == shown - 1
            val word = words[i].uppercase()
            font(if (now) 54f else if (i % 2 == 0) 32f else 40f, Typeface.DEFAULT_BOLD, if (now) 255 else 200, if (now) 0xFF0F0F14.toInt() else Color.WHITE)
            val room = area.width() - dp(28f)
            if (type.measureText(word) > room) type.textSize *= room / type.measureText(word)
            val w = type.measureText(word)
            val tall = type.textSize * 1.2f
            if (now) {
                p.color = Look.mix(Look.mix(from.c[1], to.c[1], blend), Color.WHITE, 0.25f)
                c.drawRoundRect(area.centerX() - w / 2 - dp(14f), y, area.centerX() + w / 2 + dp(14f), y + tall, dp(12f), dp(12f), p)
            }
            c.drawText(word, area.centerX() - w / 2, y + tall / 2 - (type.ascent() + type.descent()) / 2, type)
            y += tall + dp(8f)
        }
    }

    // ---- the frame around them ----
    private fun clock(c: Canvas) {
        val now = Date()
        middle(c, DateFormat.format("EEEE  ·  d MMMM", now).toString(), 14f, 160, dp(70f), medium)
        middle(c, DateFormat.format(if (DateFormat.is24HourFormat(context)) "HH:mm" else "h:mm", now).toString(), 64f, 240, dp(134f), thin)
    }

    private fun card(c: Canvas, song: Media.Song) {
        val r = RectF(dp(20f), height - dp(226f), width - dp(20f), height - dp(48f))
        p.color = 0x960C0C12.toInt()
        c.drawRoundRect(r, dp(28f), dp(28f), p)
        val left = r.left + dp(20f)
        val right = r.right - dp(20f)
        font(18f, medium, 245)
        c.drawText(TextUtils.ellipsize(song.title, type, right - left, TextUtils.TruncateAt.END).toString(), left, r.top + dp(34f), type)
        font(14f, Typeface.DEFAULT, 170)
        c.drawText(TextUtils.ellipsize(song.artist, type, right - left, TextUtils.TruncateAt.END).toString(), left, r.top + dp(56f), type)
        // progress; tap it to jump
        val y = r.top + dp(76f)
        val done = if (song.duration > 0) (Media.position().toFloat() / song.duration).coerceIn(0f, 1f) else 0f
        p.color = 0x38FFFFFF
        c.drawRoundRect(left, y, right, y + dp(4f), dp(2f), dp(2f), p)
        p.color = Look.mix(from.c[1], to.c[1], blend)
        c.drawRoundRect(left, y, left + (right - left) * done, y + dp(4f), dp(2f), dp(2f), p)
        if (song.duration > 0) hits += RectF(left, y - dp(12f), right, y + dp(16f)) to { Media.seek(((touchX - left) / (right - left)).coerceIn(0f, 1f).times(song.duration).toLong()) }
        // buttons
        val by = r.top + dp(112f)
        button(c, Glyph.PREVIOUS, r.centerX() - dp(72f), by, 24f) { Media.previous() }
        button(c, if (Media.playing) Glyph.PAUSE else Glyph.PLAY, r.centerX(), by, 32f) { Media.toggle() }
        button(c, Glyph.NEXT, r.centerX() + dp(72f), by, 24f) { Media.next() }
        // style and sound
        val at = styles.indexOfFirst { it.first == prefs.lyricStyle }.coerceAtLeast(0)
        chip(c, "Lyrics: ${styles[at].second}", r.left + dp(16f), r.bottom - dp(24f), false, false) { prefs.lyricStyle = styles[(at + 1) % styles.size].first }
        chip(c, "Glow follows sound", r.right - dp(16f), r.bottom - dp(24f), true, prefs.followSound) { onSound?.invoke() }
    }

    private fun button(c: Canvas, g: Glyph, x: Float, y: Float, size: Float, action: () -> Unit) {
        val s = dp(size) / 2
        g.draw(c, RectF(x - s, y - s, x + s, y + s), 0xF2FFFFFF.toInt())
        hits += RectF(x - dp(30f), y - dp(24f), x + dp(30f), y + dp(24f)) to action
    }

    private fun chip(c: Canvas, s: String, x: Float, y: Float, fromRight: Boolean, on: Boolean, action: () -> Unit) {
        font(13f, medium, if (on) 255 else 200, if (on) 0xFF0F0F14.toInt() else Color.WHITE)
        val w = type.measureText(s) + dp(24f)
        val r = if (fromRight) RectF(x - w, y - dp(15f), x, y + dp(15f)) else RectF(x, y - dp(15f), x + w, y + dp(15f))
        p.color = if (on) 0xE6FFFFFF.toInt() else 0x26FFFFFF
        c.drawRoundRect(r, dp(15f), dp(15f), p)
        c.drawText(s, r.left + dp(12f), y - (type.ascent() + type.descent()) / 2, type)
        hits += RectF(r.left, r.top - dp(6f), r.right, r.bottom + dp(8f)) to action
    }

    private var touchX = 0f
    private var downY = 0f

    override fun onTouchEvent(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> downY = e.y
            MotionEvent.ACTION_UP -> {
                touchX = e.x
                if (e.y - downY > dp(110f)) onClose?.invoke()
                else hits.lastOrNull { it.first.contains(e.x, e.y) }?.second?.invoke()
                invalidate()
            }
        }
        return true
    }
}
