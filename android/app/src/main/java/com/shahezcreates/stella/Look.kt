package com.shahezcreates.stella

import android.content.Context
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.BitmapShader
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Shader
import android.view.View
import kotlin.math.abs
import kotlin.math.max

/** Colours and the frosted glass. As on Windows, the glass is a small softened copy of the wallpaper,
 *  so no live blur runs behind the panels. */
object Look {
    class Preset(val name: String, val accent: Int?, val panel: Int?)

    val presets = listOf(
        Preset("Auto", null, null),
        Preset("Midnight", 0xFF8B6CFF.toInt(), 0xFF141621.toInt()),
        Preset("Ocean", 0xFF2EC5FF.toInt(), 0xFF0A2A44.toInt()),
        Preset("Rose", 0xFFFF6B9A.toInt(), 0xFF1E1519.toInt()),
        Preset("Forest", 0xFF4CC38A.toInt(), 0xFF101A15.toInt()),
        Preset("Light", 0xFF5B5BF0.toInt(), 0xFFF7F8FC.toInt()),
    )

    var light = false; private set
    var accent = 0xFF8B6CFF.toInt(); private set
    var panel = 0xFF10121A.toInt(); private set
    private var backdrop: Bitmap? = null
    private var shader: BitmapShader? = null
    private var screenW = 1f
    private var screenH = 1f
    private val matrix = Matrix()
    private val at = IntArray(2)
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE }

    val text get() = if (light) 0xFF1B1D26.toInt() else 0xFFF4F6FB.toInt()

    /** Text colour at part strength. */
    fun text(alpha: Int) = alpha(text, alpha)

    /** Washes and empty tracks: white on dark glass, black on light glass. */
    fun ink(alpha: Int) = if (light) Color.argb(alpha, 0, 0, 0) else Color.argb(alpha, 255, 255, 255)

    fun alpha(c: Int, a: Int) = (c and 0xFFFFFF) or (a.coerceIn(0, 255) shl 24)

    fun mix(a: Int, b: Int, t: Float): Int {
        fun m(s: Int) = ((a ushr s and 255) + ((b ushr s and 255) - (a ushr s and 255)) * t).toInt() shl s
        return m(24) or m(16) or m(8) or m(0)
    }

    fun hue(c: Int) = FloatArray(3).also { Color.colorToHSV(c, it) }[0]

    /** Takes a small picture of the wallpaper and works out the glass and the colours from it. */
    fun refresh(context: Context, small: Bitmap, w: Int, h: Int) {
        screenW = w.toFloat()
        screenH = h.toFloat()
        val tiny = Bitmap.createScaledBitmap(small, max(8, small.width / 5), max(8, small.height / 5), true)
        val soft = smooth(Bitmap.createScaledBitmap(tiny, max(8, tiny.width / 2), max(8, tiny.height / 2), true), max(8, w / 6), max(8, h / 6))
        backdrop = soft
        shader = BitmapShader(soft, Shader.TileMode.CLAMP, Shader.TileMode.CLAMP)
        val (found, average) = colours(tiny)
        val preset = presets.firstOrNull { it.name == Prefs(context).theme } ?: presets[0]
        val night = context.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK == Configuration.UI_MODE_NIGHT_YES
        light = if (preset.panel != null) preset.name == "Light" else !night
        panel = preset.panel ?: if (light) mix(0xFFF6F7FB.toInt(), average, 0.10f) else mix(0xFF10121A.toInt(), average, 0.22f)
        accent = preset.accent ?: hsl(hue(found), 0.62f, if (light) 0.48f else 0.66f)
    }

    /** Enlarges a small picture in steps, which rounds off the squares a single stretch would leave. */
    fun smooth(b: Bitmap, w: Int, h: Int): Bitmap {
        var s = b
        while (s.width * 2 < w && s.height * 2 < h) s = Bitmap.createScaledBitmap(s, s.width * 2, s.height * 2, true)
        return Bitmap.createScaledBitmap(s, w, h, true)
    }

    /** The most striking colour in a picture (plenty of it, saturated, not too dark) and its average. */
    fun colours(b: Bitmap): Pair<Int, Int> {
        val px = IntArray(b.width * b.height)
        b.getPixels(px, 0, b.width, 0, 0, b.width, b.height)
        val weight = FloatArray(24)
        val sum = Array(24) { FloatArray(3) }
        var r = 0L; var g = 0L; var bl = 0L
        val hsv = FloatArray(3)
        for (c in px) {
            r += Color.red(c); g += Color.green(c); bl += Color.blue(c)
            Color.colorToHSV(c, hsv)
            val w = hsv[1] * (1 - abs(hsv[2] - 0.75f))
            if (w < 0.08f) continue
            val i = (hsv[0] / 15).toInt() % 24
            weight[i] += w
            sum[i][0] += Color.red(c) * w; sum[i][1] += Color.green(c) * w; sum[i][2] += Color.blue(c) * w
        }
        val n = px.size
        val average = Color.rgb((r / n).toInt(), (g / n).toInt(), (bl / n).toInt())
        val best = weight.indices.maxByOrNull { weight[it] }!!
        if (weight[best] < n * 0.01f) return 0xFF8B6CFF.toInt() to average
        val w = weight[best]
        return Color.rgb((sum[best][0] / w).toInt(), (sum[best][1] / w).toInt(), (sum[best][2] / w).toInt()) to average
    }

    fun hsl(h: Float, s: Float, l: Float): Int {
        val c = (1 - abs(2 * l - 1)) * s
        val v = l + c / 2
        return Color.HSVToColor(floatArrayOf(h, if (v == 0f) 0f else 2 * (1 - l / v), v))
    }

    /** Draws a pane of glass inside [view], showing the softened wallpaper that sits behind it. */
    fun glass(canvas: Canvas, view: View, r: RectF, radius: Float, tint: Int = if (light) 170 else 150) {
        val s = shader
        val b = backdrop
        if (s != null && b != null) {
            view.getLocationInWindow(at)
            matrix.setScale(screenW / b.width, screenH / b.height)
            matrix.postTranslate(-at[0].toFloat(), -at[1].toFloat())
            s.setLocalMatrix(matrix)
            fill.shader = s
            fill.color = Color.BLACK
            canvas.drawRoundRect(r, radius, radius, fill)
            fill.shader = null
        }
        fill.color = alpha(panel, if (b == null) 240 else tint)
        canvas.drawRoundRect(r, radius, radius, fill)
        line.strokeWidth = view.dp(1f)
        line.color = if (light) Color.argb(150, 255, 255, 255) else Color.argb(38, 255, 255, 255)
        canvas.drawRoundRect(r, radius, radius, line)
    }
}
