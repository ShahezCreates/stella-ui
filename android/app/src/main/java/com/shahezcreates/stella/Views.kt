package com.shahezcreates.stella

import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.Drawable
import android.text.TextUtils
import android.view.Gravity
import android.view.MotionEvent
import android.view.VelocityTracker
import android.view.View
import android.view.ViewConfiguration
import android.view.animation.OvershootInterpolator
import android.view.animation.PathInterpolator
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import kotlin.math.abs

val medium: Typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
val thin: Typeface = Typeface.create("sans-serif-light", Typeface.NORMAL)

fun label(context: Context, text: CharSequence, size: Float, face: Typeface = Typeface.DEFAULT, colour: Int = Look.text) = TextView(context).apply {
    this.text = text
    textSize = size
    typeface = face
    setTextColor(colour)
    includeFontPadding = false
}

fun TextView.oneLine() = apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.END }

fun column(context: Context) = LinearLayout(context).apply { orientation = LinearLayout.VERTICAL }
fun row(context: Context) = LinearLayout(context).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }

/** A rounded wash of colour behind a view, a little stronger while pressed. */
class Wash(private val radius: Float, private val colour: () -> Int) : Drawable() {
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val r = RectF()
    override fun draw(canvas: Canvas) {
        r.set(bounds)
        p.color = colour()
        canvas.drawRoundRect(r, radius, radius, p)
        if (state.contains(android.R.attr.state_pressed)) {
            p.color = Look.ink(28)
            canvas.drawRoundRect(r, radius, radius, p)
        }
    }
    override fun isStateful() = true
    override fun onStateChange(state: IntArray): Boolean { invalidateSelf(); return true }
    override fun setAlpha(alpha: Int) = Unit
    override fun setColorFilter(filter: android.graphics.ColorFilter?) = Unit
    @Deprecated("Deprecated in Java")
    override fun getOpacity() = android.graphics.PixelFormat.TRANSLUCENT
}

class GlyphView(context: Context, glyph: Glyph, private var tint: () -> Int = { Look.text }) : View(context) {
    var glyph = glyph
        set(v) { field = v; invalidate() }
    private val r = RectF()
    override fun onDraw(canvas: Canvas) {
        r.set(paddingLeft.toFloat(), paddingTop.toFloat(), (width - paddingRight).toFloat(), (height - paddingBottom).toFloat())
        glyph.draw(canvas, r, tint())
    }
}

/** A layer that slides over the home screen. It follows the finger both ways: [edge] is the side it comes from (1 bottom, -1 top). */
open class Sheet(context: Context, private val edge: Int) : FrameLayout(context) {
    var onState: ((Boolean) -> Unit)? = null
    var onProgress: ((Float) -> Unit)? = null
    var isOpen = false; private set
    var shown = 0f; private set
    protected open val openTime = 420L
    private var anim: ValueAnimator? = null
    private var downX = 0f
    private var downY = 0f
    private var from = 1f
    private var pulling = false
    private var speed: VelocityTracker? = null
    private val slop = ViewConfiguration.get(context).scaledTouchSlop

    init { visibility = GONE; isClickable = true }

    /** Called when the sheet is about to come into view. */
    protected open fun prepare() = Unit

    fun open() = settle(true)
    fun close() { if (isOpen) settle(false) }

    /** Holds the sheet part of the way, under a finger. */
    fun drag(k: Float) {
        anim?.cancel()
        begin()
        place(k.coerceIn(0f, 1f))
    }

    private fun begin() {
        if (visibility == VISIBLE) return
        prepare()
        visibility = VISIBLE
    }

    /** Lets go: carries on to fully open or fully closed. */
    fun settle(open: Boolean) {
        if (open) begin()
        val turned = open != isOpen
        isOpen = open
        if (turned) onState?.invoke(open)
        anim?.cancel()
        val to = if (open) 1f else 0f
        anim = ValueAnimator.ofFloat(shown, to).apply {
            duration = ((if (open) openTime else 260L) * (0.35f + 0.65f * abs(to - shown))).toLong()
            interpolator = if (open) OPENING else CLOSING
            addUpdateListener { place(it.animatedValue as Float) }
            start()
        }
    }

    internal fun place(k: Float) {
        shown = k
        reveal(k)
        onProgress?.invoke(k)
        if (k <= 0f && !isOpen) visibility = GONE
    }

    /** Shows the sheet [k] of the way open. */
    protected open fun reveal(k: Float) {
        val v = getChildAt(0) ?: return
        val soft = OVERSHOOT.getInterpolation(k)
        v.translationY = edge * (1 - soft) * (v.height * 0.6f + dp(40f))
        v.scaleX = 0.92f + 0.08f * soft
        v.scaleY = v.scaleX
        v.alpha = (k * 1.8f).coerceAtMost(1f)
    }

    /** Whether the content under the finger still has something of its own to do with a pull in the closing direction. */
    protected open fun busy(x: Float, y: Float): Boolean = false

    override fun onInterceptTouchEvent(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> { downX = e.x; downY = e.y; pulling = false }
            MotionEvent.ACTION_MOVE -> {
                val dy = (e.y - downY) * edge
                return dy > slop * 1.2f && dy > abs(e.x - downX) * 1.4f && !busy(downX, downY)
            }
        }
        return false
    }

    override fun onTouchEvent(e: MotionEvent): Boolean {
        val dy = (e.y - downY) * edge
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> { downX = e.x; downY = e.y; pulling = false }
            MotionEvent.ACTION_MOVE -> {
                if (!pulling && dy > slop) {
                    pulling = true
                    from = shown
                    speed = VelocityTracker.obtain()
                }
                speed?.addMovement(e)
                if (pulling) drag(from - (dy - slop) / (height * 0.55f))
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                if (pulling) {
                    val v = speed?.run { computeCurrentVelocity(1000); yVelocity * edge } ?: 0f
                    settle(if (abs(v) > dp(300f)) v < 0 else shown > 0.6f)
                } else if (e.actionMasked == MotionEvent.ACTION_UP && abs(dy) < slop && abs(e.x - downX) < slop) close()
                speed?.recycle()
                speed = null
                pulling = false
            }
        }
        return true
    }

    protected companion object {
        val OPENING = PathInterpolator(0.2f, 0.7f, 0.2f, 1f)
        val CLOSING = PathInterpolator(0.4f, 0f, 0.8f, 0.6f)
        val OVERSHOOT = OvershootInterpolator(1.1f)
    }
}

/** Where item [order] (0 to 1) is in a staggered animation that is [k] of the way: the first start early, the last finish late. */
fun stagger(k: Float, order: Float, spread: Float = 0.8f) = (k * (1 + spread) - spread * order).coerceIn(0f, 1f)

/** Ease out with a small overshoot. */
fun spring(t: Float): Float {
    val u = t - 1
    return 1 + 2.4f * u * u * u + 1.4f * u * u
}

/** A column on a pane of glass. */
class GlassCard(context: Context, private val radius: Float = 28f) : LinearLayout(context) {
    private val r = RectF()
    init { orientation = VERTICAL; setWillNotDraw(false); isClickable = true }
    override fun onDraw(canvas: Canvas) {
        r.set(0f, 0f, width.toFloat(), height.toFloat())
        Look.glass(canvas, this, r, dp(radius), if (Look.light) 225 else 215)
    }
}
