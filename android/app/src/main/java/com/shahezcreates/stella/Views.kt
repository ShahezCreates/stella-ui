package com.shahezcreates.stella

import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.Drawable
import android.os.SystemClock
import android.text.TextUtils
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.animation.DecelerateInterpolator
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

/** The living background. Draws about 30 frames a second, and only while it can be seen and something moves. */
class SceneView(context: Context) : View(context) {
    val scene = Scene()
    var onScene: (() -> Unit)? = null
    var running = false
        set(v) { field = v; if (v) invalidate() }
    private val prefs = Prefs(context)
    private val start = SystemClock.elapsedRealtime()
    private val frame = Runnable { invalidate() }

    /** Rebuilds the picture and the glass if the size, scene or weather changed; [force] also redoes the colours. */
    fun refresh(force: Boolean = false) {
        if (width == 0) return
        val rebuilt = scene.prepare(width, height, Scene.Kind.of(prefs.scene), Weather.current)
        if (rebuilt || force) {
            Look.refresh(context, scene.still(4), width, height)
            onScene?.invoke()
        }
        invalidate()
    }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) { post { refresh() } }

    override fun onDraw(canvas: Canvas) {
        scene.draw(canvas, (SystemClock.elapsedRealtime() - start) / 1000.0)
        removeCallbacks(frame)
        if (running && prefs.motion && scene.moving) postDelayed(frame, 30)
    }

    fun melt(x: Float, y: Float) {
        if (!prefs.motion) return
        scene.touch(x, y)
        if (scene.moving) invalidate()
    }
}

/** A layer that slides over the home screen and can be flicked away: [edge] is the side it comes from (1 bottom, -1 top). */
open class Sheet(context: Context, private val edge: Int) : FrameLayout(context) {
    var onState: ((Boolean) -> Unit)? = null
    var isOpen = false; private set
    protected var shown = 0f; private set
    private var anim: ValueAnimator? = null
    private var downX = 0f
    private var downY = 0f
    private val slop = ViewConfiguration.get(context).scaledTouchSlop

    init { visibility = GONE; isClickable = true }

    open fun open() {
        if (isOpen) return
        isOpen = true
        visibility = VISIBLE
        onState?.invoke(true)
        run(1f)
    }

    open fun close() {
        if (!isOpen) return
        isOpen = false
        onState?.invoke(false)
        run(0f)
    }

    private fun run(to: Float) {
        anim?.cancel()
        anim = ValueAnimator.ofFloat(shown, to).apply {
            duration = 240
            interpolator = DecelerateInterpolator(1.8f)
            addUpdateListener { place(it.animatedValue as Float) }
            start()
        }
    }

    /** Jumps straight to open or closed. */
    internal fun place(k: Float) {
        shown = k
        alpha = k
        if (childCount > 0) getChildAt(0).translationY = edge * (1 - k) * dp(70f)
        if (k == 0f && !isOpen) visibility = GONE
        invalidate()
        if (childCount > 0) getChildAt(0).invalidate()
    }

    /** Whether the content still has something to scroll to in the closing direction. */
    protected open fun busy(): Boolean = false

    override fun onInterceptTouchEvent(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> { downX = e.x; downY = e.y }
            MotionEvent.ACTION_MOVE -> {
                val dy = (e.y - downY) * edge
                return dy > slop * 1.5f && dy > abs(e.x - downX) * 1.4f && !busy()
            }
        }
        return false
    }

    override fun onTouchEvent(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> { downX = e.x; downY = e.y }
            MotionEvent.ACTION_UP -> {
                val moved = (e.y - downY) * edge
                if (moved > px(30) || (abs(e.y - downY) < slop && abs(e.x - downX) < slop)) close()
            }
        }
        return true
    }
}

/** A column on a pane of glass. */
class GlassCard(context: Context, private val radius: Float = 28f) : LinearLayout(context) {
    private val r = RectF()
    init { orientation = VERTICAL; setWillNotDraw(false); isClickable = true }
    override fun onDraw(canvas: Canvas) {
        r.set(0f, 0f, width.toFloat(), height.toFloat())
        Look.glass(canvas, this, r, dp(radius), if (Look.light) 205 else 190)
    }
}
