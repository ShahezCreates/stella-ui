package com.shahezcreates.stella

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Rect
import android.graphics.RectF
import android.os.Bundle
import android.os.SystemClock
import android.text.TextPaint
import android.text.TextUtils
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.VelocityTracker
import android.view.View
import android.view.ViewConfiguration
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import android.view.accessibility.AccessibilityNodeProvider
import kotlin.math.abs
import kotlin.math.exp
import kotlin.math.hypot

/** The apps in the drawer. A [DrawerStyle] says where each one goes; this draws them, moves them and takes the touches.
 *  Changing the style or the search lets every icon fly from where it is to where it belongs. */
class AppField(context: Context) : View(context) {
    var onOpen: ((AppEntry, Rect) -> Unit)? = null
    var onMenu: ((AppEntry, Int, Int) -> Unit)? = null

    /** How far open the drawer is, 0 to 1. */
    var open = 1f
        set(v) { field = v; invalidate() }
    var style = DrawerStyle.HONEYCOMB
        set(v) {
            if (field == v) return
            field = v
            room.scrollX = 0f; room.scrollY = 0f
            speedX = 0f; speedY = 0f
            home()
            fly()
        }

    private val prefs = Prefs(context)
    private val room = Room(resources.displayMetrics.density)
    private var apps = emptyList<AppEntry>()
    private var spots = emptyList<Spot>()
    private val seen = HashMap<String, Spot>()      // where each app was last drawn
    private val origin = HashMap<String, Spot>()    // where each one was when the last flight began
    private var flight = 1f
    private var order = emptyList<Int>()
    private val limits = FloatArray(4)
    private var speedX = 0f
    private var speedY = 0f
    private var lastFrame = 0L
    private var page = 0

    private val icon = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    private val type = TextPaint(Paint.ANTI_ALIAS_FLAG)
    private val names = HashMap<String, String>()
    private val box = RectF()

    private val slop = ViewConfiguration.get(context).scaledTouchSlop
    private var tracker: VelocityTracker? = null
    private var downX = 0f
    private var downY = 0f
    private var lastX = 0f
    private var lastY = 0f
    private var dragging = false
    private var pressed = -1
    private var press = 0f
    private var letterAt = -1
    private var letterY = 0f
    private var letters = emptyList<Pair<String, Int>>()    // each first letter, and the first app that has it
    private val hold = Runnable {
        val i = pressed
        if (i < 0) return@Runnable
        pressed = -1
        invalidate()
        onMenu?.invoke(apps[i], spots[i].x.toInt(), spots[i].y.toInt())
    }

    init { importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_YES }

    fun show(list: List<AppEntry>) {
        if (list == apps) return
        apps = list
        spots = List(list.size) { Spot() }
        order = list.indices.toList()
        room.count = list.size
        letters = list.mapIndexed { i, a -> (a.label.firstOrNull()?.uppercaseChar()?.takeIf { it.isLetter() }?.toString() ?: "#") to i }.distinctBy { it.first }
        pressed = -1
        clamp()
        fly()
        sendAccessibilityEvent(AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED)
    }

    /** Back to the start of the list, for the next time the drawer opens. */
    fun home() {
        style.limits(room, limits)
        room.scrollX = 0f
        room.scrollY = if (style == DrawerStyle.WAVE) limits[2] else 0f
        speedX = 0f; speedY = 0f
        page = 0
        invalidate()
    }

    private fun fly() {
        origin.clear()
        // nothing to fly from while the drawer is closed
        if (open > 0.1f && prefs.motion) for ((id, s) in seen) origin[id] = Spot().apply { set(s) }
        flight = if (origin.isEmpty()) 1f else 0f
        invalidate()
    }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) {
        room.w = w.toFloat()
        room.h = h.toFloat()
        names.clear()
        if (oldw == 0) home() else { clamp(); fly() }
    }

    private fun clamp() {
        style.limits(room, limits)
        room.scrollX = room.scrollX.coerceIn(limits[0], limits[1])
        room.scrollY = room.scrollY.coerceIn(limits[2], limits[3])
    }

    /** Whether a downward drag starting here moves the apps, rather than closing the drawer. */
    fun wantsPull(x: Float): Boolean = when (style) {
        DrawerStyle.GLOBE -> true
        DrawerStyle.CUBE -> false
        DrawerStyle.WAVE -> letterAt >= 0 || x > width - dp(44f) || room.scrollY > limits[2] + 1
        else -> { style.limits(room, limits); room.scrollY > limits[2] + 1 }
    }

    // ---- movement ----

    /** Moves everything on by one frame. Returns whether another frame is needed. */
    private fun step(): Boolean {
        val now = SystemClock.uptimeMillis()
        val dt = ((now - lastFrame) / 1000f).coerceIn(0.001f, 0.034f)
        lastFrame = now
        var more = false
        if (flight < 1) { flight = (flight + dt / 0.55f).coerceAtMost(1f); more = true }
        val out = if (letterAt >= 0) 1f else 0f
        if (room.letters != out) {
            room.letters += (out - room.letters) * (1 - exp(-dt * 16))
            if (abs(room.letters - out) < 0.01f) room.letters = out
            more = true
        }
        val down = if (pressed >= 0) 1f else 0f
        if (press != down) { press += (down - press) * (1 - exp(-dt * 24)); if (abs(press - down) < 0.02f) press = down; more = true }
        if (dragging) return more
        style.limits(room, limits)
        if (style == DrawerStyle.CUBE) {
            val gap = page * room.w - room.scrollX
            if (abs(gap) > 0.5f) { room.scrollX += gap * (1 - exp(-dt * 11)); more = true } else room.scrollX = page * room.w
            return more
        }
        if (style == DrawerStyle.GLOBE && prefs.motion && open > 0) { room.scrollX -= dp(14f) * dt; more = true }
        val slow = exp(-dt * if (style == DrawerStyle.GLOBE) 1.6f else 2.6f)
        room.scrollX += speedX * dt; speedX *= slow
        room.scrollY += speedY * dt; speedY *= slow
        val backX = room.scrollX.coerceIn(limits[0], limits[1]) - room.scrollX
        val backY = room.scrollY.coerceIn(limits[2], limits[3]) - room.scrollY
        val firm = 1 - exp(-dt * 13)
        if (backX != 0f) { speedX *= 0.8f; room.scrollX += if (abs(backX) < 0.5f) backX else backX * firm; more = true }
        if (backY != 0f) { speedY *= 0.8f; room.scrollY += if (abs(backY) < 0.5f) backY else backY * firm; more = true }
        if (hypot(speedX, speedY) > 6) more = true else { speedX = 0f; speedY = 0f }
        return more
    }

    override fun onDraw(c: Canvas) {
        val more = step()
        paint(c)
        if (more) postInvalidateOnAnimation()
    }

    private fun paint(c: Canvas) {
        val ease = 1 - (1 - flight) * (1 - flight) * (1 - flight)
        for (i in apps.indices) {
            val s = spots[i]
            s.squash = 1f; s.depth = 0f; s.under = 0f; s.beside = 0f
            style.place(i, room, open, s)
            if (flight < 1) {
                val from = origin[apps[i].id]
                if (from != null) s.blend(from, ease) else { s.alpha *= ease; s.scale *= 0.4f + 0.6f * ease }
            }
            // icons dissolve before they reach the search bar
            s.alpha *= ((s.y - dp(6f)) / dp(26f)).coerceIn(0f, 1f)
        }
        if (style == DrawerStyle.GLOBE || flight < 1) order = apps.indices.sortedBy { spots[it].depth }
        seen.clear()
        for (i in order) {
            seen[apps[i].id] = spots[i]
            app(c, i)
        }
        if (style == DrawerStyle.WAVE) alphabet(c)
        if (style == DrawerStyle.CUBE) dots(c)
    }

    private fun app(c: Canvas, i: Int) {
        val s = spots[i]
        val half = dp(27f) * s.scale * if (i == pressed) 1 - 0.14f * press else 1f
        if (s.alpha < 0.02f || half < 1 || s.y < -half * 3 || s.y > height + half * 3 || s.x < -half * 3 || s.x > width + half * 3) return
        icon.alpha = (s.alpha * 255).toInt()
        box.set(s.x - half * s.squash, s.y - half, s.x + half * s.squash, s.y + half)
        val lift = if (s.under > 0) dp(10f) * s.scale * s.under else 0f
        box.offset(0f, -lift)
        c.drawBitmap(apps[i].picture, null, box, icon)
        if (s.under > 0.02f) {
            type.textSize = dp(12f)
            type.color = Look.text((255 * s.under * s.alpha).toInt())
            val name = name(i, dp(if (style == DrawerStyle.HONEYCOMB || style == DrawerStyle.GLOBE) 68f else 82f))
            c.save()
            c.translate(s.x, box.bottom + dp(15f) * s.scale)
            c.scale(s.squash * s.scale.coerceIn(0.6f, 1f), s.scale.coerceIn(0.6f, 1f))
            c.drawText(name, -type.measureText(name) / 2, 0f, type)
            c.restore()
        }
        if (s.beside > 0.02f) {
            type.textSize = dp(17f) * s.scale.coerceIn(0.5f, 1f)
            type.color = Look.text((255 * s.beside * s.alpha).toInt())
            c.drawText(TextUtils.ellipsize(apps[i].label, type, width - s.x - dp(110f), TextUtils.TruncateAt.END).toString(), s.x + half + dp(16f), s.y + type.textSize * 0.36f, type)
        }
    }

    private fun name(i: Int, room: Float): String = names.getOrPut(apps[i].id + room) {
        TextUtils.ellipsize(apps[i].label, type, room, TextUtils.TruncateAt.END).toString()
    }

    /** The letters down the right edge; near the finger they swell out to the left. */
    private fun alphabet(c: Canvas) {
        if (letters.size < 2) return
        val tall = letterHeight()
        val top = (height - tall * letters.size) / 2
        val fade = ((open - 0.5f) * 2).coerceIn(0f, 1f) * flight
        letters.forEachIndexed { i, (l, _) ->
            val y = top + tall * (i + 0.5f)
            val near = (y - letterY) / dp(62f)
            val swell = exp(-near * near) * room.letters
            type.textSize = dp(12f + 26f * swell)
            type.color = if (i == letterAt) Look.alpha(Look.accent, (255 * fade).toInt()) else Look.text(((130 + 125 * swell) * fade).toInt())
            c.drawText(l, width - dp(20f) - swell * dp(72f) - type.measureText(l) / 2, y + type.textSize * 0.36f, type)
        }
    }

    private fun letterHeight() = (height * 0.92f / letters.size).coerceAtMost(dp(24f))

    private fun dots(c: Canvas) {
        val pages = style.pages(room)
        if (pages < 2) return
        val gap = dp(16f)
        for (i in 0 until pages) {
            val on = (1 - abs(room.scrollX / room.w - i)).coerceIn(0f, 1f)
            icon.color = Look.text(((70 + 185 * on) * open).toInt())
            val x = width / 2f + (i - (pages - 1) / 2f) * gap
            val y = height - dp(8f)
            c.drawRoundRect(x - dp(3f + 3 * on), y - dp(3f), x + dp(3f + 3 * on), y + dp(3f), dp(3f), dp(3f), icon)
        }
    }

    /** A small still picture of a style, for the settings. */
    fun picture(k: DrawerStyle, list: List<AppEntry>, w: Int, h: Int, scale: Float): Bitmap {
        val full = AppField(context)
        full.style = k
        full.show(list)
        full.layout(0, 0, (w * scale).toInt(), (h * scale).toInt())
        full.flight = 1f
        val b = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        val c = Canvas(b)
        c.scale(1 / scale, 1 / scale)
        full.paint(c)
        return b
    }

    // ---- touch ----
    private fun find(x: Float, y: Float): Int = order.lastOrNull { i ->
        val s = spots[i]
        if (style == DrawerStyle.WAVE) abs(y - s.y) < dp(31f) && x > s.x - dp(40f)
        else s.alpha > 0.3f && abs(x - s.x) < dp(34f) * s.scale && abs(y - s.y) < dp(if (s.under > 0.5f) 44f else 32f) * s.scale
    } ?: -1

    private fun toLetter(y: Float) {
        letterY = y
        val tall = letterHeight()
        val i = ((y - (height - tall * letters.size) / 2) / tall).toInt().coerceIn(0, letters.lastIndex)
        if (i != letterAt) {
            letterAt = i
            performHapticFeedback(HapticFeedbackConstants.CLOCK_TICK)
        }
        style.limits(room, limits)
        room.scrollY = ((letters[i].second + 0.5f) * dp(62f) - height * 0.4f).coerceIn(limits[2], limits[3])
        invalidate()
    }

    override fun onTouchEvent(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                downX = e.x; downY = e.y; lastX = e.x; lastY = e.y
                val moving = hypot(speedX, speedY) > dp(60f)
                speedX = 0f; speedY = 0f
                dragging = false
                tracker = VelocityTracker.obtain()
                if (style == DrawerStyle.WAVE && letters.size > 1 && e.x > width - dp(40f)) {
                    dragging = true
                    toLetter(e.y)
                } else if (!moving) {   // the first touch on spinning apps only stops them
                    pressed = find(e.x, e.y)
                    if (pressed >= 0) postDelayed(hold, ViewConfiguration.getLongPressTimeout().toLong())
                }
            }
            MotionEvent.ACTION_MOVE -> {
                if (letterAt >= 0) { toLetter(e.y); return true }
                if (!dragging && hypot(e.x - downX, e.y - downY) > slop) {
                    dragging = true
                    pressed = -1
                    removeCallbacks(hold)
                }
                if (dragging) {
                    style.limits(room, limits)
                    val stiff = { v: Float, a: Float, b: Float -> if (v < a || v > b) 0.35f else 1f }
                    if (limits[0] < limits[1]) room.scrollX -= (e.x - lastX) * stiff(room.scrollX, limits[0], limits[1])
                    if (style != DrawerStyle.CUBE) room.scrollY -= (e.y - lastY) * stiff(room.scrollY, limits[2], limits[3])
                }
                lastX = e.x; lastY = e.y
            }
            MotionEvent.ACTION_UP -> {
                tracker?.addMovement(e)
                tracker?.computeCurrentVelocity(1000, dp(5000f))
                val vx = -(tracker?.xVelocity ?: 0f)
                val vy = -(tracker?.yVelocity ?: 0f)
                if (dragging && letterAt < 0) {
                    if (style == DrawerStyle.CUBE) {
                        val aim = DrawerStyle.page(room.scrollX + vx * 0.2f, room.w)
                        page = aim.coerceIn(page - 1, page + 1).coerceIn(0, style.pages(room) - 1)
                    } else {
                        speedX = if (limits[0] < limits[1]) vx else 0f
                        speedY = vy
                    }
                }
                if (pressed >= 0) performClick()
                release()
            }
            MotionEvent.ACTION_CANCEL -> release()
        }
        if (e.actionMasked != MotionEvent.ACTION_UP) tracker?.addMovement(e)
        invalidate()
        return true
    }

    private fun release() {
        removeCallbacks(hold)
        tracker?.recycle()
        tracker = null
        dragging = false
        pressed = -1
        letterAt = -1
    }

    override fun performClick(): Boolean {
        super.performClick()
        if (pressed in apps.indices) tap(pressed)
        return true
    }

    private fun bounds(i: Int): Rect {
        val s = spots[i]
        val half = dp(27f) * s.scale
        return Rect((s.x - half).toInt(), (s.y - half).toInt(), (s.x + half).toInt(), (s.y + half).toInt())
    }

    private fun tap(i: Int) { onOpen?.invoke(apps[i], bounds(i)) }

    // ---- screen readers: every app is a button of its own ----
    private var focus = -1

    override fun getAccessibilityNodeProvider(): AccessibilityNodeProvider = provider

    private val provider = object : AccessibilityNodeProvider() {
        @Suppress("DEPRECATION")
        override fun createAccessibilityNodeInfo(id: Int): AccessibilityNodeInfo? {
            if (id == HOST_VIEW_ID) return AccessibilityNodeInfo.obtain(this@AppField).also { n ->
                onInitializeAccessibilityNodeInfo(n)
                apps.indices.forEach { n.addChild(this@AppField, it) }
            }
            if (id !in apps.indices) return null
            return AccessibilityNodeInfo.obtain(this@AppField, id).apply {
                packageName = context.packageName
                className = "android.widget.Button"
                contentDescription = apps[id].label
                setParent(this@AppField)
                val r = bounds(id)
                val at = IntArray(2)
                getLocationOnScreen(at)
                setBoundsInParent(r)
                setBoundsInScreen(Rect(r).apply { offset(at[0], at[1]) })
                isEnabled = true
                isClickable = true
                isFocusable = true
                isVisibleToUser = r.intersects(0, 0, width, height)
                isAccessibilityFocused = focus == id
                addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_CLICK)
                addAction(if (focus == id) AccessibilityNodeInfo.AccessibilityAction.ACTION_CLEAR_ACCESSIBILITY_FOCUS else AccessibilityNodeInfo.AccessibilityAction.ACTION_ACCESSIBILITY_FOCUS)
            }
        }

        override fun performAction(id: Int, action: Int, args: Bundle?): Boolean {
            if (id !in apps.indices) return performAccessibilityAction(action, args)
            when (action) {
                AccessibilityNodeInfo.ACTION_CLICK -> tap(id)
                AccessibilityNodeInfo.ACTION_ACCESSIBILITY_FOCUS -> { focus = id; tell(id, AccessibilityEvent.TYPE_VIEW_ACCESSIBILITY_FOCUSED) }
                AccessibilityNodeInfo.ACTION_CLEAR_ACCESSIBILITY_FOCUS -> { focus = -1; tell(id, AccessibilityEvent.TYPE_VIEW_ACCESSIBILITY_FOCUS_CLEARED) }
                else -> return false
            }
            return true
        }
    }

    override fun dispatchHoverEvent(e: MotionEvent): Boolean {
        val i = find(e.x, e.y)
        if (i >= 0 && e.actionMasked != MotionEvent.ACTION_HOVER_EXIT) { tell(i, AccessibilityEvent.TYPE_VIEW_HOVER_ENTER); return true }
        return super.dispatchHoverEvent(e)
    }

    @Suppress("DEPRECATION")
    private fun tell(id: Int, kind: Int) {
        if (!context.getSystemService(android.view.accessibility.AccessibilityManager::class.java).isEnabled) return
        val event = AccessibilityEvent.obtain(kind)
        event.packageName = context.packageName
        event.className = "android.widget.Button"
        event.contentDescription = apps[id].label
        event.setSource(this, id)
        parent?.requestSendAccessibilityEvent(this, event)
    }
}
