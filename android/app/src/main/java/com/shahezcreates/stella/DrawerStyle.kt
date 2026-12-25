package com.shahezcreates.stella

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt
import kotlin.math.sin
import kotlin.math.sqrt

/** Where one app is drawn: its centre, size, how much it is turned away, and how strongly its name shows. */
class Spot {
    var x = 0f
    var y = 0f
    var scale = 1f
    /** Sideways squash, for icons on a side of the cube. */
    var squash = 1f
    var alpha = 1f
    var depth = 0f
    /** Strength of the name under the icon, and of the name beside it. */
    var under = 0f
    var beside = 0f

    fun set(o: Spot) {
        x = o.x; y = o.y; scale = o.scale; squash = o.squash; alpha = o.alpha; depth = o.depth; under = o.under; beside = o.beside
    }

    fun blend(from: Spot, t: Float) {
        fun m(a: Float, b: Float) = a + (b - a) * t
        x = m(from.x, x); y = m(from.y, y); scale = m(from.scale, scale); squash = m(from.squash, squash)
        alpha = m(from.alpha, alpha); depth = m(from.depth, depth); under = m(from.under, under); beside = m(from.beside, beside)
    }
}

/** The room the apps have, in pixels. [d] is the size of a dp; [scrollX] and [scrollY] are how far it has been dragged. */
class Room(val d: Float) {
    var w = 0f
    var h = 0f
    var count = 0
    var scrollX = 0f
    var scrollY = 0f
    /** Wave: how far the letters are being pulled out, 0 to 1. */
    var letters = 0f
}

/** The ways the drawer can show the apps. Each knows where app i goes, how it enters, and how far it scrolls. */
enum class DrawerStyle(val key: String, val label: String) {
    /** A pannable honeycomb: big in the middle, shrinking towards the edges. */
    HONEYCOMB("honeycomb", "Honeycomb") {
        override fun place(i: Int, room: Room, k: Float, out: Spot) {
            val gap = COMB * room.d
            val (q, r) = cell(i)
            val rings = ring(room.count - 1).coerceIn(1, 5)
            val e = spring(stagger(k, min(1f, ring(i) / rings.toFloat()), 0.9f))
            val px = (q + r / 2f) * gap * e - room.scrollX
            val py = r * gap * e - room.scrollY
            // a fish-eye over an oval as tall as the screen
            val far = hypot(px / (room.w * 0.60f), py / (room.h * 0.56f))
            val pull = 1 / (1 + 0.10f * far.pow(3))
            out.x = room.w / 2 + px * pull
            out.y = room.h / 2 + py * pull
            out.scale = (1.08f - 0.58f * smooth(far)) * e
            out.alpha = (1.5f - far * 0.75f).coerceIn(0f, 1f) * min(1f, k * 2)
            out.under = ((0.45f - far) * 6).coerceIn(0f, 1f)
        }

        override fun limits(room: Room, out: FloatArray) {
            // far enough to bring the outer apps well into view, not so far that a corner is empty
            val reach = ring(room.count - 1) * COMB * room.d * 0.6f
            out[0] = -reach; out[1] = reach; out[2] = -reach; out[3] = reach
        }
    },

    /** A globe of apps to spin with a finger. */
    GLOBE("globe", "Globe") {
        override fun place(i: Int, room: Room, k: Float, out: Spot) {
            val e = spring(k)
            val radius = radius(room)
            val n = max(1, room.count)
            val up = if (n == 1) 0f else 1 - 2 * (i + 0.5f) / n
            val flat = sqrt(1 - up * up)
            val turn = i * GOLDEN - room.scrollX / radius + (1 - k) * 3.2f
            val x = sin(turn) * flat
            val z0 = cos(turn) * flat
            val tilt = room.scrollY / radius
            val y = -up * cos(tilt) - z0 * sin(tilt)
            val z = z0 * cos(tilt) - up * sin(tilt)
            val near = 2.6f / (2.6f - z)
            out.x = room.w / 2 + x * radius * near * 0.86f * e
            out.y = room.h / 2 + y * radius * near * 0.86f * e
            // more apps, smaller icons, so neighbours on the globe don't overlap
            val fit = min(1.15f, 3.545f * radius / sqrt(n.toFloat()) * 0.62f / (54 * room.d)).coerceAtLeast(0.55f)
            out.scale = fit * near * 0.92f * e
            out.alpha = (0.62f + 0.5f * z).coerceIn(0.12f, 1f) * min(1f, k * 1.6f)
            out.depth = z
            out.under = ((z - 0.88f) * 12).coerceIn(0f, 1f)
        }

        override fun limits(room: Room, out: FloatArray) {
            out[0] = -1e9f; out[1] = 1e9f
            out[2] = -1.2f * radius(room); out[3] = 1.2f * radius(room)
        }

        private fun radius(room: Room) = min(room.w * 0.46f, room.h * 0.40f)
    },

    /** A list bent into a curve, with letters along the edge that swell under the finger. */
    WAVE("wave", "Wave list") {
        override fun place(i: Int, room: Room, k: Float, out: Spot) {
            val tall = 62 * room.d
            val y = tall * (i + 0.5f) - room.scrollY
            val from = (y / room.h - 0.5f) * 2
            val t = 1 - (1 - stagger(k, (y / room.h).coerceIn(0f, 1f))).pow(3)
            val bend = (1 - cos((from * 0.95f).coerceIn(-1.4f, 1.4f))) * 78 * room.d
            out.x = 52 * room.d + bend + (1 - t) * room.w * 0.8f
            out.y = y
            out.scale = (0.94f - 0.30f * smooth(abs(from))) * (0.5f + 0.5f * t)
            out.alpha = (1.35f - abs(from) * 0.75f).coerceIn(0f, 1f) * t * (1 - 0.35f * room.letters)
            out.beside = 1f
        }

        override fun limits(room: Room, out: FloatArray) {
            // the first and last apps can come to the middle of the curve's straight part
            val pad = room.h * 0.12f
            out[0] = 0f; out[1] = 0f; out[2] = -pad
            out[3] = max(-pad, room.count * 62 * room.d - room.h + pad)
        }
    },

    /** Pages on the sides of a turning cube. */
    CUBE("cube", "Cube") {
        override fun place(i: Int, room: Room, k: Float, out: Spot) {
            val rows = rows(room)
            val page = i / (COLUMNS * rows)
            val inPage = i % (COLUMNS * rows)
            val side = page - room.scrollX / room.w + (1 - k).pow(2) * 1.1f
            val angle = (side * PI / 2).toFloat().coerceIn(-1.65f, 1.65f)
            val half = room.w / 2
            val lx = (inPage % COLUMNS + 0.5f) * room.w / COLUMNS - half
            val ly = (inPage / COLUMNS + 0.5f) * room.h * 0.94f / rows - room.h / 2
            val back = half - half * cos(angle) + lx * sin(angle)
            val near = 2.4f * room.w / (2.4f * room.w + back)
            out.x = half + (lx * cos(angle) + half * sin(angle)) * near
            out.y = room.h / 2 + ly * near
            out.scale = near
            out.squash = cos(angle).coerceAtLeast(0f)
            out.alpha = (cos(angle) * 1.5f).coerceIn(0f, 1f) * min(1f, k * 2)
            out.under = 1f
        }

        override fun limits(room: Room, out: FloatArray) {
            out[0] = 0f; out[1] = (pages(room) - 1) * room.w; out[2] = 0f; out[3] = 0f
        }

        override fun pages(room: Room) = max(1, ceil(room.count / (COLUMNS * rows(room)).toFloat()).toInt())

        private fun rows(room: Room) = (room.h / (104 * room.d)).toInt().coerceIn(2, 6)
    },

    /** The familiar grid, with its rows springing up from below. */
    GRID("grid", "Grid") {
        override fun place(i: Int, room: Room, k: Float, out: Spot) {
            val tall = 98 * room.d
            val across = across(room)
            val col = i % across
            val y = tall * (i / across + 0.5f) - room.scrollY
            val order = (y / room.h).coerceIn(0f, 1f) * 0.8f + abs(col - (across - 1) / 2f) / across * 0.4f
            val e = spring(stagger(k, order.coerceAtMost(1f)))
            out.x = (col + 0.5f) * room.w / across
            out.y = y + (1 - e) * 260 * room.d
            // rows sink away slightly as they leave the screen
            val gone = max(-y, y - room.h) / tall + 0.5f
            out.scale = (1 - 0.35f * smooth(gone)) * (0.4f + 0.6f * e)
            out.alpha = min(1f, stagger(k, order.coerceAtMost(1f)) * 1.8f)
            out.under = 1f
        }

        override fun limits(room: Room, out: FloatArray) {
            out[0] = 0f; out[1] = 0f; out[2] = 0f
            out[3] = max(0f, ceil(room.count / across(room).toFloat()) * 98 * room.d - room.h)
        }

        private fun across(room: Room) = if (room.w > 600 * room.d) 7 else COLUMNS
    };

    /** Puts app [i] in its place, with the drawer [k] of the way open. Every field that differs from a fresh [Spot] is set. */
    abstract fun place(i: Int, room: Room, k: Float, out: Spot)

    /** The scroll range: left, right, top, bottom. */
    abstract fun limits(room: Room, out: FloatArray)
    open fun pages(room: Room) = 1

    val next get() = entries[(ordinal + 1) % entries.size]

    companion object {
        const val COLUMNS = 4
        private const val COMB = 82f
        private const val GOLDEN = 2.3999632f

        fun of(key: String) = entries.firstOrNull { it.key == key } ?: HONEYCOMB

        private fun smooth(t: Float) = t.coerceIn(0f, 1f).let { it * it * (3 - 2 * it) }

        /** Which ring around the middle cell the i-th honeycomb cell is in. */
        fun ring(i: Int) = if (i <= 0) 0 else ceil((sqrt(12f * i + 9) - 3) / 6 - 1e-4f).toInt()

        private val steps = arrayOf(-1 to 1, -1 to 0, 0 to -1, 1 to -1, 1 to 0, 0 to 1)

        /** The i-th honeycomb cell, counted in a spiral from the middle, in slanted coordinates. */
        fun cell(i: Int): Pair<Int, Int> {
            val ring = ring(i)
            if (ring == 0) return 0 to 0
            var left = i - (3 * ring * (ring - 1) + 1)
            var q = ring
            var r = 0
            for ((dq, dr) in steps) {
                val go = min(left, ring)
                q += dq * go
                r += dr * go
                left -= go
                if (left == 0) break
            }
            return q to r
        }

        /** The nearest page to a scroll position. */
        fun page(scroll: Float, width: Float) = if (width <= 0) 0 else (scroll / width).roundToInt()
    }
}
