package com.shahezcreates.stella

import android.animation.ValueAnimator
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Bitmap
import android.graphics.BitmapShader
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Shader
import android.graphics.Typeface
import android.os.BatteryManager
import android.os.SystemClock
import android.text.TextPaint
import android.text.TextUtils
import android.text.format.DateFormat
import android.view.MotionEvent
import android.view.View
import android.view.animation.OvershootInterpolator
import java.util.Date
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.roundToInt
import kotlin.math.sin

/** The notch: weather or the playing song on the left, battery and time on the right.
 *  Tap it for the player (or the weather in full); hold it for Stella Center. */
class NotchView(context: Context) : View(context) {
    var onCenter: (() -> Unit)? = null
    var onMusic: (() -> Unit)? = null
    var running = false
        set(v) { field = v; if (v) invalidate() else removeCallbacks(tick) }
    var expanded = false; private set

    private var k = 0f
    private var anim: ValueAnimator? = null
    private val tick = Runnable { invalidate() }
    private val shape = RectF()
    private val box = RectF()
    private val hits = ArrayList<Pair<RectF, () -> Unit>>()
    private var hit: (() -> Unit)? = null
    private var held = false
    private val p = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    private val type = TextPaint(Paint.ANTI_ALIAS_FLAG)
    private var battery = 100
    private var charging = false
    private var batteryAt = -60_000L

    private val hold = Runnable {
        held = true
        performHapticFeedback(android.view.HapticFeedbackConstants.LONG_PRESS)
        onCenter?.invoke()
    }

    init { contentDescription = "Notch. Tap for music and weather, hold for Stella Center" }

    override fun onMeasure(w: Int, h: Int) = setMeasuredDimension(MeasureSpec.getSize(w), dp(OPEN_H + 14).toInt())

    fun expand(open: Boolean) {
        if (open == expanded) return
        expanded = open
        anim?.cancel()
        anim = ValueAnimator.ofFloat(k, if (open) 1f else 0f).apply {
            duration = if (open) 340 else 220
            if (open) interpolator = OvershootInterpolator(0.9f)
            addUpdateListener { k = it.animatedValue as Float; invalidate() }
            start()
        }
    }

    internal fun jump(open: Boolean) { expanded = open; k = if (open) 1f else 0f; invalidate() }

    private fun readBattery() {
        val now = SystemClock.elapsedRealtime()
        if (now - batteryAt < 15_000) return
        batteryAt = now
        val i = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED)) ?: return
        battery = i.getIntExtra(BatteryManager.EXTRA_LEVEL, 100) * 100 / max(1, i.getIntExtra(BatteryManager.EXTRA_SCALE, 100))
        charging = i.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) != 0
    }

    override fun onDraw(canvas: Canvas) {
        readBattery()
        hits.clear()
        val song = Media.song
        val accent = song?.colour?.let { Look.hsl(Look.hue(it), 0.7f, if (Look.light) 0.45f else 0.66f) } ?: Look.accent
        val closedW = minOf(dp(290f), width - dp(48f))
        val w = closedW + (width - dp(28f) - closedW) * k
        val hgt = dp(CLOSED_H) + dp(OPEN_H - CLOSED_H) * k
        shape.set((width - w) / 2, dp(5f), (width + w) / 2, dp(5f) + hgt)
        Look.glass(canvas, this, shape, dp(17f + 13f * k), if (Look.light) 205 else 195)

        val cy = shape.top + dp(CLOSED_H / 2)
        right(canvas, shape.right - dp(16f), cy)
        if (song != null) bars(canvas, song, shape.left + dp(9f), cy, accent) else weather(canvas, shape.left + dp(14f), cy)
        if (k > 0.5f) {
            val a = ((k - 0.5f) * 510).toInt().coerceIn(0, 255)
            if (song != null) player(canvas, song, a, accent) else details(canvas, a)
        }
        removeCallbacks(tick)
        if (running) postDelayed(tick, if (Media.playing) 66 else 1000)
    }

    private fun write(c: Canvas, s: String, x: Float, cy: Float, size: Float, colour: Int, face: Typeface = medium, room: Float = 0f) {
        type.textSize = dp(size)
        type.typeface = face
        type.color = colour
        val shown = if (room > 0) TextUtils.ellipsize(s, type, room, TextUtils.TruncateAt.END).toString() else s
        c.drawText(shown, x, cy - (type.ascent() + type.descent()) / 2, type)
    }

    private fun right(c: Canvas, edge: Float, cy: Float) {
        val time = DateFormat.getTimeFormat(context).format(Date())
        type.textSize = dp(13.5f)
        type.typeface = medium
        var x = edge - type.measureText(time)
        write(c, time, x, cy, 13.5f, Look.text)
        x -= dp(32f)
        p.style = Paint.Style.STROKE
        p.strokeWidth = dp(1.2f)
        p.color = Look.text(190)
        box.set(x, cy - dp(5f), x + dp(21f), cy + dp(5f))
        c.drawRoundRect(box, dp(2.8f), dp(2.8f), p)
        p.style = Paint.Style.FILL
        p.color = when { charging -> 0xFF4FC276.toInt(); battery <= 20 -> 0xFFF05046.toInt(); else -> Look.text(230) }
        box.inset(dp(2.2f), dp(2.2f))
        box.right = box.left + box.width() * max(0.08f, battery / 100f)
        c.drawRoundRect(box, dp(1.2f), dp(1.2f), p)
        if (k > 0.4f) {
            type.textSize = dp(12f)
            write(c, "$battery%", x - dp(7f) - type.measureText("$battery%"), cy, 12f, Look.text(((k - 0.4f) * 400).toInt().coerceIn(0, 200)))
        }
    }

    private fun weather(c: Canvas, x: Float, cy: Float) {
        val i = Weather.current ?: return write(c, "Stella", x + dp(4f), cy, 13.5f, Look.text)
        box.set(x, cy - dp(9f), x + dp(18f), cy + dp(9f))
        Glyph.weather(i).draw(c, box, Look.text)
        write(c, "${i.temp.roundToInt()}°", x + dp(25f), cy, 13.5f, Look.text)
    }

    private fun art(c: Canvas, song: Media.Song, r: RectF, radius: Float, accent: Int) {
        val b: Bitmap? = song.art
        if (b == null) {
            p.color = accent
            c.drawRoundRect(r, radius, radius, p)
            val g = RectF(r)
            g.inset(r.width() * 0.24f, r.width() * 0.24f)
            Glyph.MUSIC.draw(c, g, Color.WHITE)
            return
        }
        val s = BitmapShader(b, Shader.TileMode.CLAMP, Shader.TileMode.CLAMP)
        val scale = max(r.width() / b.width, r.height() / b.height)
        s.setLocalMatrix(Matrix().apply { setScale(scale, scale); postTranslate(r.centerX() - b.width * scale / 2, r.centerY() - b.height * scale / 2) })
        p.color = Color.BLACK
        p.shader = s
        c.drawRoundRect(r, radius, radius, p)
        p.shader = null
    }

    private fun bars(c: Canvas, song: Media.Song, x: Float, cy: Float, accent: Int) {
        val size = dp(20f)
        box.set(x, cy - size / 2, x + size, cy + size / 2)
        if (k < 0.5f) art(c, song, box, dp(7f), accent)
        val t = SystemClock.elapsedRealtime() / 1000.0
        p.color = accent
        for (i in 0..3) {
            val tall = if (Media.playing) 0.25f + 0.7f * abs(sin(t * (3.1 + i * 1.3) + i * 1.7)).toFloat() else 0.2f
            val bx = x + (if (k < 0.5f) size + dp(9f) else dp(7f)) + i * dp(6f)
            c.drawRoundRect(bx, cy - dp(8f) * tall, bx + dp(3.2f), cy + dp(8f) * tall, dp(1.6f), dp(1.6f), p)
        }
    }

    private fun player(c: Canvas, song: Media.Song, a: Int, accent: Int) {
        val layer = c.saveLayerAlpha(shape, a)
        val left = shape.left + dp(16f)
        val top = shape.top + dp(42f)
        val cover = RectF(left, top, left + dp(62f), top + dp(62f))
        art(c, song, cover, dp(14f), accent)
        val tx = cover.right + dp(14f)
        val room = shape.right - dp(16f) - tx
        write(c, song.title, tx, top + dp(12f), 16f, Look.text, medium, room)
        write(c, song.artist, tx, top + dp(33f), 13f, Look.text(170), Typeface.DEFAULT, room)
        // progress
        val y = top + dp(54f)
        p.color = Look.ink(38)
        c.drawRoundRect(tx, y, shape.right - dp(18f), y + dp(4f), dp(2f), dp(2f), p)
        if (song.duration > 0) {
            p.color = accent
            val done = (Media.position().toFloat() / song.duration).coerceIn(0f, 1f)
            c.drawRoundRect(tx, y, tx + (shape.right - dp(18f) - tx) * done, y + dp(4f), dp(2f), dp(2f), p)
        }
        // controls
        val by = shape.bottom - dp(27f)
        val cx = shape.centerX()
        button(c, Glyph.PREVIOUS, cx - dp(64f), by, 20f) { Media.previous() }
        button(c, if (Media.playing) Glyph.PAUSE else Glyph.PLAY, cx, by, 26f) { Media.toggle() }
        button(c, Glyph.NEXT, cx + dp(64f), by, 20f) { Media.next() }
        button(c, Glyph.MUSIC, shape.right - dp(34f), by, 20f, accent) { onMusic?.invoke() }
        c.restoreToCount(layer)
    }

    private fun button(c: Canvas, g: Glyph, x: Float, y: Float, size: Float, colour: Int = Look.text, action: () -> Unit) {
        val s = dp(size) / 2
        g.draw(c, RectF(x - s, y - s, x + s, y + s), colour)
        val t = dp(26f)
        hits += RectF(x - t, y - t, x + t, y + t) to action
    }

    private fun details(c: Canvas, a: Int) {
        val layer = c.saveLayerAlpha(shape, a)
        val i = Weather.current
        val left = shape.left + dp(20f)
        val y = shape.top + dp(74f)
        if (i == null) {
            write(c, "No weather yet", left, y, 17f, Look.text)
            write(c, "Check the connection, or set your city in Stella settings", left, y + dp(26f), 13f, Look.text(170), Typeface.DEFAULT, shape.width() - dp(40f))
        } else {
            box.set(left, y - dp(24f), left + dp(48f), y + dp(24f))
            Glyph.weather(i).draw(c, box, Look.accent)
            write(c, "${i.temp.roundToInt()}°", left + dp(62f), y, 42f, Look.text, thin)
            type.textSize = dp(42f)
            type.typeface = thin
            val tx = left + dp(76f) + type.measureText("${i.temp.roundToInt()}°")
            val room = shape.right - dp(16f) - tx
            write(c, i.description, tx, y - dp(11f), 15f, Look.text, medium, room)
            write(c, i.city, tx, y + dp(11f), 13f, Look.text(170), Typeface.DEFAULT, room)
            val range = if (i.hi != null && i.lo != null) "High ${i.hi.roundToInt()}°   Low ${i.lo.roundToInt()}°   " else ""
            write(c, range + "Feels ${i.feels.roundToInt()}°   Humidity ${i.humidity}%", left, shape.bottom - dp(26f), 13f, Look.text(190), Typeface.DEFAULT, shape.width() - dp(40f))
        }
        c.restoreToCount(layer)
    }

    override fun onTouchEvent(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                if (!shape.contains(e.x, e.y)) return false
                held = false
                hit = hits.firstOrNull { it.first.contains(e.x, e.y) }?.second
                postDelayed(hold, 450)
            }
            MotionEvent.ACTION_CANCEL -> removeCallbacks(hold)
            MotionEvent.ACTION_UP -> {
                removeCallbacks(hold)
                if (!held) performClick()
            }
        }
        return true
    }

    override fun performClick(): Boolean {
        super.performClick()
        val action = hit
        hit = null
        if (action != null) action() else expand(!expanded)
        invalidate()
        return true
    }

    private companion object {
        const val CLOSED_H = 34f
        const val OPEN_H = 158f
    }
}

