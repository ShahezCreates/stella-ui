package com.shahezcreates.stella

import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import kotlin.math.cos
import kotlin.math.min
import kotlin.math.sin

/** Small line icons, drawn rather than shipped as pictures so they take any size and colour. */
enum class Glyph {
    WIFI, BLUETOOTH, TORCH, ROTATE, DND, DARK, PLANE, GEAR, SEARCH, PLAY, PAUSE, NEXT, PREVIOUS, MUSIC, VOLUME, BRIGHTNESS, STYLE,
    SUN, MOON, PARTLY, CLOUD, RAIN, SNOW, THUNDER, FOG;

    fun draw(c: Canvas, r: RectF, colour: Int) {
        val u = min(r.width(), r.height()) / 24f
        c.save()
        c.translate(r.centerX() - 12 * u, r.centerY() - 12 * u)
        c.scale(u, u)
        line.color = colour
        solid.color = colour
        paint(c)
        c.restore()
    }

    private fun paint(c: Canvas) {
        when (this) {
            WIFI -> {
                for (k in 1..3) c.drawArc(12 - k * 4f, 18.5f - k * 4f, 12 + k * 4f, 18.5f + k * 4f, 225f, 90f, false, line)
                c.drawCircle(12f, 18.5f, 1.4f, solid)
            }
            BLUETOOTH -> shape(c, line, 6.5f, 7.5f, 17f, 16.5f, 12f, 21f, 12f, 3f, 17f, 7.5f, 6.5f, 16.5f)
            TORCH -> {
                shape(c, line, 7f, 3f, 17f, 3f, 17f, 7f, 14.5f, 11f, 14.5f, 21f, 9.5f, 21f, 9.5f, 11f, 7f, 7f, 7f, 3f)
                c.drawLine(7f, 7f, 17f, 7f, line)
                c.drawLine(12f, 13f, 12f, 15.5f, line)
            }
            ROTATE -> {
                c.drawArc(4f, 4f, 20f, 20f, 200f, 130f, false, line)
                c.drawArc(4f, 4f, 20f, 20f, 20f, 130f, false, line)
                shape(c, line, 19.8f, 3.5f, 18.9f, 8f, 14.4f, 7.2f)
                shape(c, line, 4.2f, 20.5f, 5.1f, 16f, 9.6f, 16.8f)
            }
            DND -> { c.drawCircle(12f, 12f, 8.5f, line); c.drawLine(8f, 12f, 16f, 12f, line) }
            DARK -> { c.drawCircle(12f, 12f, 8.5f, line); c.drawArc(3.5f, 3.5f, 20.5f, 20.5f, -90f, 180f, true, solid) }
            PLANE -> shape(c, solid, 12f, 2f, 13.6f, 4.5f, 13.6f, 9.3f, 21.5f, 14f, 21.5f, 16f, 13.6f, 13.6f, 13.2f, 18.3f, 15.6f, 20.2f, 15.6f, 21.7f, 12f, 20.6f, 8.4f, 21.7f, 8.4f, 20.2f, 10.8f, 18.3f, 10.4f, 13.6f, 2.5f, 16f, 2.5f, 14f, 10.4f, 9.3f, 10.4f, 4.5f)
            GEAR -> {
                c.drawCircle(12f, 12f, 3f, line)
                c.drawCircle(12f, 12f, 6.6f, line)
                rays(c, 12f, 12f, 6.8f, 9.4f, 8)
            }
            STYLE -> for (x in 0..1) for (y in 0..1) {
                val round = if (x == y) 3.8f else 1.4f
                c.drawRoundRect(3.5f + x * 9.4f, 3.5f + y * 9.4f, 11.1f + x * 9.4f, 11.1f + y * 9.4f, round, round, line)
            }
            SEARCH -> { c.drawCircle(10.5f, 10.5f, 6.5f, line); c.drawLine(15.3f, 15.3f, 20.5f, 20.5f, line) }
            PLAY -> shape(c, solid, 7f, 4f, 20f, 12f, 7f, 20f)
            PAUSE -> { c.drawRoundRect(6f, 4f, 10f, 20f, 1.2f, 1.2f, solid); c.drawRoundRect(14f, 4f, 18f, 20f, 1.2f, 1.2f, solid) }
            NEXT -> { shape(c, solid, 5f, 5f, 16f, 12f, 5f, 19f); c.drawRoundRect(16.5f, 5f, 19f, 19f, 1f, 1f, solid) }
            PREVIOUS -> { shape(c, solid, 19f, 5f, 8f, 12f, 19f, 19f); c.drawRoundRect(5f, 5f, 7.5f, 19f, 1f, 1f, solid) }
            MUSIC -> {
                shape(c, line, 9f, 17.5f, 9f, 5f, 19f, 3f, 19f, 15.5f)
                c.drawCircle(6.6f, 17.6f, 2.5f, solid)
                c.drawCircle(16.6f, 15.6f, 2.5f, solid)
            }
            VOLUME -> {
                shape(c, solid, 3.5f, 9f, 7.5f, 9f, 12f, 5f, 12f, 19f, 7.5f, 15f, 3.5f, 15f)
                c.drawArc(9f, 8f, 17f, 16f, -45f, 90f, false, line)
                c.drawArc(6f, 5f, 20f, 19f, -45f, 90f, false, line)
            }
            BRIGHTNESS, SUN -> { c.drawCircle(12f, 12f, 4f, solid); rays(c, 12f, 12f, 6.8f, 9.6f, 8) }
            MOON -> {
                val p = Path().apply { addCircle(11.5f, 12f, 8.5f, Path.Direction.CW) }
                p.op(Path().apply { addCircle(15.5f, 9.5f, 7.2f, Path.Direction.CW) }, Path.Op.DIFFERENCE)
                c.drawPath(p, solid)
            }
            PARTLY -> { c.drawCircle(16.5f, 7.5f, 3f, solid); rays(c, 16.5f, 7.5f, 4.6f, 6.3f, 8); cloud(c, 4f) }
            CLOUD -> cloud(c, 2f)
            RAIN -> { cloud(c, 0f); for (x in 0..2) c.drawLine(8.5f + x * 4, 18f, 7.3f + x * 4, 21.5f, line) }
            SNOW -> { cloud(c, 0f); for (x in 0..2) c.drawCircle(8f + x * 4, 20f - x % 2, 1.2f, solid) }
            THUNDER -> { cloud(c, 0f); shape(c, solid, 13f, 15f, 9f, 20f, 11.8f, 20f, 10.5f, 24f, 15f, 18.6f, 12.4f, 18.6f, 14f, 15f) }
            FOG -> { cloud(c, -1f); c.drawLine(5f, 18.5f, 19f, 18.5f, line); c.drawLine(7f, 21.5f, 17f, 21.5f, line) }
        }
    }

    private fun cloud(c: Canvas, dy: Float) {
        c.drawCircle(8f, 12f + dy, 4f, solid)
        c.drawCircle(13f, 9.5f + dy, 5.2f, solid)
        c.drawCircle(17.5f, 12.5f + dy, 3.5f, solid)
        c.drawRect(8f, 11f + dy, 17.5f, 16f + dy, solid)
    }

    private fun rays(c: Canvas, x: Float, y: Float, from: Float, to: Float, n: Int) {
        for (i in 0 until n) {
            val a = i * 6.2832f / n
            c.drawLine(x + cos(a) * from, y + sin(a) * from, x + cos(a) * to, y + sin(a) * to, line)
        }
    }

    private fun shape(c: Canvas, paint: Paint, vararg p: Float) {
        val path = Path()
        path.moveTo(p[0], p[1])
        for (i in 2 until p.size step 2) path.lineTo(p[i], p[i + 1])
        if (paint === solid) path.close()
        c.drawPath(path, paint)
    }

    companion object {
        private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            style = Paint.Style.STROKE
            strokeWidth = 1.8f
            strokeCap = Paint.Cap.ROUND
            strokeJoin = Paint.Join.ROUND
        }
        private val solid = Paint(Paint.ANTI_ALIAS_FLAG)

        fun weather(i: Weather.Info) = when (i.category) {
            "clear" -> if (i.isDay) SUN else MOON
            "partly" -> if (i.isDay) PARTLY else CLOUD
            "rain" -> RAIN
            "snow" -> SNOW
            "thunder" -> THUNDER
            "fog" -> FOG
            else -> CLOUD
        }
    }
}
