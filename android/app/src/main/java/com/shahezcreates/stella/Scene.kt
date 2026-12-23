package com.shahezcreates.stella

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PorterDuff
import android.graphics.PorterDuffXfermode
import android.graphics.RadialGradient
import android.graphics.RectF
import android.graphics.Shader
import java.util.Random
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin

/** Stella's wallpapers. The landscape is drawn once into a picture; only the light parts
 *  (aurora, clouds, snow, rain, melting frost) are drawn again for every frame. */
class Scene {
    enum class Kind(val key: String, val label: String) {
        ICE("ice", "Frozen glass"), AURORA("aurora", "Aurora lake"), SNOW("snow", "Snowy night"),
        DUSK("dusk", "Mountain day"), WEATHER("weather", "Live weather");

        companion object {
            fun of(key: String) = entries.firstOrNull { it.key == key } ?: ICE
        }
    }

    private enum class Fall { NONE, SNOW, RAIN }
    private class Flake(var x: Float, var y: Float, val size: Float, val speed: Float, val sway: Float)
    private class Cloud(var x: Float, val y: Float, val scale: Float, val speed: Float)

    private var w = 0
    private var h = 0
    private var kind = Kind.ICE
    private var weather: Weather.Info? = null
    private var base: Bitmap? = null
    private var ribbon: Bitmap? = null
    private var cloud: Bitmap? = null
    private var frost: Bitmap? = null
    private var melted: Bitmap? = null      // how much of the frost is rubbed away, as alpha
    private var meltedCanvas: Canvas? = null
    private var meltedAt = -1.0             // when the glass was last touched; -1 once it has frozen over again
    private var fall = Fall.NONE
    private var flakes = emptyList<Flake>()
    private var clouds = emptyList<Cloud>()
    private var storm = false
    private var flash = 0f
    private var nextFlash = 4.0
    private var last = 0.0
    private var frozenAt = 0.0
    private val rnd = Random()
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    private val picture = Paint(Paint.FILTER_BITMAP_FLAG)
    private val warm = Paint(Paint.ANTI_ALIAS_FLAG)
    private val erase = Paint(Paint.FILTER_BITMAP_FLAG).apply { xfermode = PorterDuffXfermode(PorterDuff.Mode.DST_OUT) }
    private val mesh = FloatArray((MESH + 1) * 2 * 2)
    private val box = RectF()

    /** Builds the scene for a screen size. Returns false when nothing had to change. */
    fun prepare(width: Int, height: Int, k: Kind, info: Weather.Info?): Boolean {
        if (width <= 0 || height <= 0) return false
        val sameWeather = k != Kind.WEATHER || (info?.code == weather?.code && info?.isDay == weather?.isDay)
        if (base != null && width == w && height == h && k == kind && sameWeather) return false
        w = width; h = height; kind = k; weather = info
        build()
        return true
    }

    private fun build() {
        val info = weather
        val category = if (kind == Kind.WEATHER) info?.category ?: "partly" else ""
        val day = when (kind) {
            Kind.ICE, Kind.DUSK -> true
            Kind.WEATHER -> info?.isDay ?: true
            else -> false
        }
        val grey = category in setOf("cloudy", "fog", "rain", "thunder", "snow")
        val sky = when {
            kind == Kind.AURORA -> intArrayOf(0xFF07061A.toInt(), 0xFF0A1A38.toInt(), 0xFF10304E.toInt())
            day && grey -> intArrayOf(0xFF5B6B7E.toInt(), 0xFF8594A5.toInt(), 0xFFB4BEC8.toInt())
            day -> intArrayOf(0xFF2A66B8.toInt(), 0xFF6A9EDC.toInt(), 0xFFC4DBF0.toInt())
            grey -> intArrayOf(0xFF090C14.toInt(), 0xFF141B28.toInt(), 0xFF232D3C.toInt())
            else -> intArrayOf(0xFF050716.toInt(), 0xFF0D1633.toInt(), 0xFF22325A.toInt())
        }
        val b = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        val c = Canvas(b)
        val still = Random(7)
        paint.color = Color.BLACK   // a see-through colour left over from a frame would thin out the gradients
        paint.shader = LinearGradient(0f, 0f, 0f, h * 0.75f, sky, null, Shader.TileMode.CLAMP)
        c.drawRect(0f, 0f, w.toFloat(), h.toFloat(), paint)
        paint.shader = null
        if (!day) stars(c, still, if (grey) 40 else 220)
        if (!grey) orb(c, day)
        mountains(c, still, day, sky[2])
        base = b

        ribbon = if (kind == Kind.AURORA) makeRibbon() else null
        cloud = if (kind == Kind.DUSK || kind == Kind.SNOW || (kind == Kind.WEATHER && category != "clear")) makeCloud(day, grey) else null
        val cloudCount = when {
            cloud == null -> 0
            grey -> 9
            else -> 4
        }
        clouds = List(cloudCount) {
            Cloud(rnd.nextFloat() * 1.4f - 0.2f, 0.04f + 0.30f * (it + rnd.nextFloat()) / cloudCount, 0.5f + rnd.nextFloat() * 0.6f, 0.004f + rnd.nextFloat() * 0.006f)
        }
        fall = when {
            kind == Kind.SNOW || category == "snow" -> Fall.SNOW
            category == "rain" || category == "thunder" -> Fall.RAIN
            else -> Fall.NONE
        }
        storm = category == "thunder"
        flakes = when (fall) {
            Fall.NONE -> emptyList()
            Fall.SNOW -> List(130) { Flake(rnd.nextFloat(), rnd.nextFloat(), 0.0012f + rnd.nextFloat().pow(2) * 0.0055f, 0.03f + rnd.nextFloat() * 0.06f, rnd.nextFloat() * 6.28f) }
            Fall.RAIN -> List(110) { Flake(rnd.nextFloat(), rnd.nextFloat(), 0.014f + rnd.nextFloat() * 0.02f, 0.9f + rnd.nextFloat() * 0.5f, 0f) }
        }
        meltedAt = -1.0
        if (kind == Kind.ICE) {
            val f = makeFrost()
            frost = f
            melted = Bitmap.createBitmap(f.width, f.height, Bitmap.Config.ARGB_8888).also { meltedCanvas = Canvas(it) }
        } else {
            frost = null; melted = null; meltedCanvas = null
        }
    }

    /** False when the next frame would look exactly like the last one. */
    val moving get() = kind != Kind.ICE || meltedAt >= 0

    private fun stars(c: Canvas, r: Random, n: Int) {
        repeat(n) {
            paint.color = Color.argb(70 + r.nextInt(170), 255, 255, 255)
            c.drawCircle(r.nextFloat() * w, r.nextFloat() * h * 0.62f, w * (0.0007f + r.nextFloat() * 0.0016f), paint)
        }
    }

    private fun orb(c: Canvas, day: Boolean) {
        paint.color = Color.BLACK
        val x = w * 0.83f
        val y = h * 0.135f
        val r = w * 0.055f
        val tone = if (day) 0xFFF1D6 else 0xDCE6FF
        paint.shader = RadialGradient(x, y, r * 7, intArrayOf(Look.alpha(tone, if (day) 130 else 60), Look.alpha(tone, 0)), null, Shader.TileMode.CLAMP)
        c.drawCircle(x, y, r * 7, paint)
        paint.shader = null
        paint.color = Look.alpha(tone, 255)
        c.drawCircle(x, y, r, paint)
    }

    private fun mountains(c: Canvas, r: Random, day: Boolean, haze: Int) {
        paint.color = Color.BLACK
        val near = if (day) 0xFF22362F.toInt() else 0xFF04070E.toInt()
        val lake = kind == Kind.AURORA
        val floor = h * if (lake) 0.80f else 1f
        for (layer in 0..2) {
            val p = Path()
            val top = h * (0.57f + layer * 0.085f)
            val tall = h * (0.075f - layer * 0.012f)
            val a = r.nextFloat() * 6; val b = r.nextFloat() * 6; val d = r.nextFloat() * 6
            p.moveTo(0f, floor)
            var x = 0f
            while (x <= w + 8) {
                val u = x / w
                val y = top - tall * (sin(u * 5.2f + a) * 0.55f + sin(u * 11.7f + b) * 0.28f + sin(u * 31f + d) * 0.07f)
                p.lineTo(x, min(y, floor))
                x += 8f
            }
            p.lineTo(w.toFloat(), floor)
            p.close()
            val tone = Look.mix(haze, near, 0.35f + layer * 0.25f)
            paint.shader = LinearGradient(0f, top - tall, 0f, top + h * 0.2f, tone, Look.mix(tone, haze, if (day) 0.25f else 0.08f), Shader.TileMode.CLAMP)
            c.drawPath(p, paint)
            paint.shader = null
        }
        if (lake) {
            paint.shader = LinearGradient(0f, floor, 0f, h.toFloat(), 0xFF143A4C.toInt(), 0xFF050B18.toInt(), Shader.TileMode.CLAMP)
            c.drawRect(0f, floor, w.toFloat(), h.toFloat(), paint)
            paint.shader = null
        }
        trees(c, r, near)
    }

    private fun trees(c: Canvas, r: Random, tone: Int) {
        paint.color = tone
        val p = Path()
        var x = -w * 0.02f
        while (x < w * 1.02f) {
            val tall = h * (0.045f + r.nextFloat() * 0.055f)
            val foot = h * (0.955f + 0.012f * sin(x / w * 9f))
            val half = tall * 0.21f
            for (tier in 0..3) {
                val y = foot - tall + tall * tier * 0.2f
                val spread = half * (0.4f + tier * 0.2f)
                p.moveTo(x, y)
                p.lineTo(x + spread, y + tall * 0.34f)
                p.lineTo(x - spread, y + tall * 0.34f)
                p.close()
            }
            x += half * (0.9f + r.nextFloat() * 1.1f)
        }
        c.drawPath(p, paint)
        c.drawRect(0f, h * 0.93f, w.toFloat(), h.toFloat(), paint)
    }

    /** One curtain of light: faint and violet at the top, bright green at its lower edge. */
    private fun makeRibbon(): Bitmap {
        val b = Bitmap.createBitmap(128, 256, Bitmap.Config.ARGB_8888)
        val c = Canvas(b)
        val p = Paint()
        val r = Random(5)
        for (x in 0 until 128) {
            val k = 0.55f + 0.3f * sin(x * 0.21f) + 0.15f * r.nextFloat()
            val side = sin(PI.toFloat() * x / 127f).coerceAtLeast(0f).pow(0.5f)
            fun a(v: Int) = (v * k * side).toInt()
            p.shader = LinearGradient(0f, 0f, 0f, 256f,
                intArrayOf(Look.alpha(0x8A5BE8, 0), Look.alpha(0x8A5BE8, a(70)), Look.alpha(0x3BD9A0, a(150)), Look.alpha(0x9CFFDD, a(220)), Look.alpha(0x9CFFDD, 0)),
                floatArrayOf(0f, 0.35f, 0.7f, 0.9f, 1f), Shader.TileMode.CLAMP)
            c.drawRect(x.toFloat(), 0f, x + 1f, 256f, p)
        }
        return b
    }

    private fun makeCloud(day: Boolean, grey: Boolean): Bitmap {
        val b = Bitmap.createBitmap(420, 200, Bitmap.Config.ARGB_8888)
        val c = Canvas(b)
        val p = Paint(Paint.ANTI_ALIAS_FLAG)
        val r = Random(3)
        val tone = when { day && grey -> 0xDFE4EA; day -> 0xFFFFFF; else -> 0x4A5266 }
        repeat(46) {
            val u = r.nextFloat()
            val x = 60 + 300 * u
            val lift = sin(PI.toFloat() * u)
            val y = 130 - lift * 60 * r.nextFloat()
            val size = 26 + 34 * lift
            p.shader = RadialGradient(x, y, size, Look.alpha(tone, 46), Look.alpha(tone, 0), Shader.TileMode.CLAMP)
            c.drawCircle(x, y, size, p)
        }
        return b
    }

    /** Frost for the glass: soft cloudy noise, thicker towards the edges, with fine crystal needles. */
    private fun makeFrost(): Bitmap {
        val fw = max(1, w / 3)
        val fh = max(1, h / 3)
        val out = Bitmap.createBitmap(fw, fh, Bitmap.Config.ARGB_8888)
        val c = Canvas(out)
        val r = Random(21)
        for ((cells, strength) in listOf(5 to 150, 14 to 90, 46 to 60)) {
            val nw = cells + 1
            val nh = max(2, cells * fh / fw) + 1
            val noise = IntArray(nw * nh) { Color.argb((r.nextFloat().pow(1.4f) * strength).toInt(), 238, 246, 255) }
            c.drawBitmap(Look.smooth(Bitmap.createBitmap(noise, nw, nh, Bitmap.Config.ARGB_8888), fw, fh), 0f, 0f, null)
        }
        val p = Paint(Paint.ANTI_ALIAS_FLAG)
        p.shader = RadialGradient(fw / 2f, fh / 2f, fh * 0.62f, intArrayOf(Color.argb(0, 245, 250, 255), Color.argb(20, 245, 250, 255), Color.argb(190, 245, 250, 255)), floatArrayOf(0f, 0.45f, 1f), Shader.TileMode.CLAMP)
        c.drawRect(0f, 0f, fw.toFloat(), fh.toFloat(), p)
        p.shader = null
        p.strokeCap = Paint.Cap.ROUND
        repeat(9) {
            val x = r.nextFloat() * fw
            val y = r.nextFloat() * fh
            val turn = r.nextFloat() * 6.28f
            val size = fw * (0.06f + 0.12f * r.nextFloat())
            for (arm in 0..5) needle(c, p, x, y, turn + arm * 1.047f, size, true)
        }
        return out
    }

    /** One arm of an ice crystal, with a few shorter needles growing off it. */
    private fun needle(c: Canvas, p: Paint, x: Float, y: Float, angle: Float, length: Float, branches: Boolean) {
        val dx = cos(angle) * length
        val dy = sin(angle) * length
        p.color = Color.argb(if (branches) 105 else 80, 255, 255, 255)
        p.strokeWidth = if (branches) 0.9f else 0.7f
        c.drawLine(x, y, x + dx, y + dy, p)
        if (!branches) return
        for (i in 1..4) {
            val k = 0.2f + i * 0.17f
            for (side in intArrayOf(-1, 1)) needle(c, p, x + dx * k, y + dy * k, angle + side * 1.047f, length * 0.42f * (1.1f - k), false)
        }
    }

    /** Melts the frost under a finger. */
    fun touch(x: Float, y: Float) {
        val c = meltedCanvas ?: return
        val r = w * 0.085f / 3
        val cx = x / 3
        val cy = y / 3
        warm.shader = RadialGradient(cx, cy, r, intArrayOf(Color.argb(150, 0, 0, 0), Color.argb(100, 0, 0, 0), 0), floatArrayOf(0f, 0.6f, 1f), Shader.TileMode.CLAMP)
        c.drawCircle(cx, cy, r, warm)
        meltedAt = last
    }

    /** Draws one frame, [t] seconds into the animation. */
    fun draw(c: Canvas, t: Double) {
        val b = base ?: return
        val dt = (t - last).coerceIn(0.0, 0.1).toFloat()
        last = t
        c.drawBitmap(b, 0f, 0f, null)
        aurora(c, t)
        val cl = cloud
        if (cl != null) for (k in clouds) {
            k.x += k.speed * dt
            if (k.x > 1.2f) k.x = -0.9f * k.scale - 0.1f
            val width = w * 0.95f * k.scale
            box.set(k.x * w, k.y * h, k.x * w + width, k.y * h + width * 200 / 420)
            c.drawBitmap(cl, null, box, picture)
        }
        falling(c, t, dt)
        lightning(c, t)
        glass(c, t)
    }

    private fun aurora(c: Canvas, t: Double) {
        val tex = ribbon ?: return
        for (n in 0..2) {
            val phase = t * (0.10 + n * 0.035) + n * 2.1
            val span = w * 1.5f
            val x0 = -w * 0.25f + (sin(phase * 0.6) * w * 0.12).toFloat()
            for (i in 0..MESH) {
                val u = i / MESH.toFloat()
                val x = x0 + span * u
                val foot = h * (0.30f + n * 0.09f) + (h * 0.045 * sin(u * 6.5 + phase * 2) + h * 0.018 * sin(u * 15 - phase * 3)).toFloat()
                val tall = h * (0.26f - n * 0.03f) * (0.85f + 0.25f * sin(u * 9 + phase * 2.4).toFloat())
                mesh[i * 2] = x + w * 0.03f
                mesh[i * 2 + 1] = foot - tall
                mesh[(MESH + 1 + i) * 2] = x
                mesh[(MESH + 1 + i) * 2 + 1] = foot
            }
            picture.alpha = (185 + 50 * sin(phase * 3.1 + n)).toInt()
            c.drawBitmapMesh(tex, MESH, 1, mesh, 0, null, 0, picture)
        }
        picture.alpha = 255
    }

    private fun falling(c: Canvas, t: Double, dt: Float) {
        if (fall == Fall.NONE) return
        val snow = fall == Fall.SNOW
        if (!snow) { paint.color = Color.argb(95, 210, 225, 245); paint.strokeWidth = w * 0.0022f }
        for (f in flakes) {
            f.y += f.speed * dt
            if (f.y > 1.03f) { f.y = -0.03f; f.x = rnd.nextFloat() }
            if (snow) {
                val x = f.x * w + sin(t * 0.8 + f.sway).toFloat() * w * 0.02f
                paint.color = Color.argb((110 + f.size * 22000).toInt().coerceAtMost(235), 255, 255, 255)
                c.drawCircle(x, f.y * h, f.size * w, paint)
            } else {
                c.drawLine(f.x * w, f.y * h, f.x * w - f.size * h * 0.12f, (f.y + f.size) * h, paint)
            }
        }
    }

    private fun lightning(c: Canvas, t: Double) {
        if (!storm) return
        if (t > nextFlash) { flash = 1f; nextFlash = t + 5 + rnd.nextFloat() * 9 }
        if (flash < 0.03f) return
        c.drawColor(Color.argb((flash * 110).toInt(), 225, 232, 255))
        flash *= 0.84f
    }

    private fun glass(c: Canvas, t: Double) {
        val f = frost ?: return
        val m = melted ?: return
        box.set(0f, 0f, w.toFloat(), h.toFloat())
        if (meltedAt < 0) {
            c.drawBitmap(f, null, box, picture)
            return
        }
        // the frost grows back slowly, and is back within half a minute
        if (t - frozenAt > 0.3 || t < frozenAt) {
            frozenAt = t
            meltedCanvas?.drawColor(Color.argb(14, 0, 0, 0), PorterDuff.Mode.DST_OUT)
            if (t - meltedAt > REFREEZE || t < meltedAt) {
                meltedAt = -1.0
                m.eraseColor(0)
            }
        }
        val layer = c.saveLayer(box, null)
        c.drawBitmap(f, null, box, picture)
        c.drawBitmap(m, null, box, erase)
        c.restoreToCount(layer)
    }

    /** A small still of the scene, for the glass panels and for previews. */
    fun still(scale: Int): Bitmap {
        val b = Bitmap.createBitmap(max(1, w / scale), max(1, h / scale), Bitmap.Config.ARGB_8888)
        val c = Canvas(b)
        c.scale(1f / scale, 1f / scale)
        draw(c, last)
        return b
    }

    private companion object {
        const val MESH = 48
        const val REFREEZE = 26.0
    }
}
