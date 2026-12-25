package com.shahezcreates.stella

import android.animation.ValueAnimator
import android.app.Activity
import android.app.WallpaperManager
import android.app.role.RoleManager
import android.content.Context
import android.content.Intent
import android.content.res.Configuration
import android.graphics.Canvas
import android.graphics.Paint
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.provider.Settings
import android.text.format.DateFormat
import android.view.GestureDetector
import android.view.Gravity
import android.view.MotionEvent
import android.view.VelocityTracker
import android.view.View
import android.view.ViewConfiguration
import android.view.WindowInsets
import android.view.WindowManager
import android.view.animation.PathInterpolator
import android.widget.FrameLayout
import java.util.Date
import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToInt

/** Stella UI's home screen. */
class HomeActivity : Activity() {
    private lateinit var root: HomeRoot
    private lateinit var prefs: Prefs
    private val songs = { root.notch.invalidate() }
    private val apps = { root.dock.refresh(); root.drawer.refresh() }
    private val sky = { root.face.invalidate(); root.notch.invalidate() }
    private val wallpaper = WallpaperManager.OnColorsChangedListener { _, _ -> root.recolour() }
    private var away = false
    private var blur = 0

    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        prefs = Prefs(this)
        @Suppress("DEPRECATION")
        window.decorView.systemUiVisibility = View.SYSTEM_UI_FLAG_LAYOUT_STABLE or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
        if (Build.VERSION.SDK_INT >= 29) window.isNavigationBarContrastEnforced = false
        root = HomeRoot(this)
        setContentView(root)
        root.notch.onMusic = { startActivity(Intent(this, MusicActivity::class.java)) }
        root.settings.onHome = { becomeHome() }
        Media.listeners += songs
        Apps.listeners += apps
        Weather.listeners += sky
        prefs.store.registerOnSharedPreferenceChangeListener(root.dockWatch)
        WallpaperManager.getInstance(this).addOnColorsChangedListener(wallpaper, main)
        root.onDepth = ::deepen
        Apps.start(this)
        if (!prefs.welcomed) root.welcome { becomeHome() }
    }

    override fun onDestroy() {
        Media.listeners -= songs
        Apps.listeners -= apps
        Weather.listeners -= sky
        WallpaperManager.getInstance(this).removeOnColorsChangedListener(wallpaper)
        prefs.store.unregisterOnSharedPreferenceChangeListener(root.dockWatch)
        super.onDestroy()
    }

    override fun onResume() {
        super.onResume()
        Media.start(this)
        Weather.refresh(this)
        root.awake(true)
        if (away) root.arrive()
        away = false
    }

    override fun onStop() {
        away = true
        super.onStop()
    }

    /** Blurs the wallpaper as a sheet opens, on phones that can (Android 12 and newer, and not in battery saver). */
    private fun deepen(k: Float) {
        if (Build.VERSION.SDK_INT < 31) return
        val radius = if (windowManager.isCrossWindowBlurEnabled) (k * 6).roundToInt() * px(5) else 0
        if (radius == blur) return
        blur = radius
        if (radius > 0) window.addFlags(WindowManager.LayoutParams.FLAG_BLUR_BEHIND) else window.clearFlags(WindowManager.LayoutParams.FLAG_BLUR_BEHIND)
        window.attributes = window.attributes.apply { blurBehindRadius = radius }
    }

    override fun onPause() {
        root.awake(false)
        super.onPause()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        root.closeAll()   // the home button, pressed while already home
    }

    override fun onConfigurationChanged(c: Configuration) {
        super.onConfigurationChanged(c)
        root.post { root.recolour() }
    }

    // A home screen has nowhere to go back to: back only closes what's open on top of it.
    @Deprecated("Deprecated in Java")
    override fun onBackPressed() { root.closeAll() }

    private fun becomeHome() {
        val ask = if (Build.VERSION.SDK_INT >= 29) getSystemService(RoleManager::class.java) else null
        val i = if (Build.VERSION.SDK_INT >= 29 && ask != null && ask.isRoleAvailable(RoleManager.ROLE_HOME) && !ask.isRoleHeld(RoleManager.ROLE_HOME))
            ask.createRequestRoleIntent(RoleManager.ROLE_HOME) else Intent(Settings.ACTION_HOME_SETTINGS)
        @Suppress("DEPRECATION")
        runCatching { startActivityForResult(i, 1) }
    }
}

/** Everything on the home screen, and the swipes between its parts. */
class HomeRoot(context: Context) : FrameLayout(context) {
    val face = FaceView(context)
    val dock = DockView(context)
    val notch = NotchView(context)
    val drawer = DrawerView(context)
    val center = CenterView(context)
    val settings = SettingsSheet(context, drawer)
    /** Told how far a sheet is open, so the wallpaper behind the window can blur along. */
    var onDepth: ((Float) -> Unit)? = null
    private val sheets = listOf(drawer, center, settings)
    private var hello: WelcomeView? = null
    private var awake = false
    private var downX = 0f
    private var downY = 0f
    private var pulled: Sheet? = null
    private var speed: VelocityTracker? = null
    private var arrival: ValueAnimator? = null
    private val slop = ViewConfiguration.get(context).scaledTouchSlop

    val dockWatch = android.content.SharedPreferences.OnSharedPreferenceChangeListener { _, key -> if (key == "dock") dock.refresh() }

    private val taps = GestureDetector(context, object : GestureDetector.SimpleOnGestureListener() {
        override fun onDown(e: MotionEvent) = true
        override fun onSingleTapUp(e: MotionEvent): Boolean { notch.expand(false); return true }
        override fun onLongPress(e: MotionEvent) {
            if (pulled != null) return
            performHapticFeedback(android.view.HapticFeedbackConstants.LONG_PRESS)
            settings.open()
        }
    })

    init {
        addView(face, LayoutParams(-1, -1))
        addView(dock, LayoutParams(-1, -2, Gravity.BOTTOM))
        addView(notch, LayoutParams(-1, -2, Gravity.TOP))
        sheets.forEach { s ->
            addView(s, LayoutParams(-1, -1))
            s.onState = { turned() }
            s.onProgress = { recede() }
        }
        center.onSettings = { center.close(); settings.open() }
        notch.onCenter = { notch.expand(false); center.open() }
        settings.onLook = ::recolour
        setOnApplyWindowInsetsListener { _, i ->
            @Suppress("DEPRECATION")
            val top = i.systemWindowInsetTop
            // while the keyboard is up it counts as a bottom inset: the apps make room for it, the dock doesn't ride on it
            @Suppress("DEPRECATION")
            val full = i.systemWindowInsetBottom
            val bottom = if (Build.VERSION.SDK_INT >= 30) i.getInsets(WindowInsets.Type.navigationBars()).bottom else @Suppress("DEPRECATION") i.stableInsetBottom
            val keys = if (Build.VERSION.SDK_INT >= 30) i.getInsets(WindowInsets.Type.ime()).bottom else full
            place(top, bottom, maxOf(bottom, keys))
            i
        }
        recolour()
    }

    fun place(top: Int, bottom: Int, underApps: Int = bottom) {
        (notch.layoutParams as LayoutParams).topMargin = top
        (dock.layoutParams as LayoutParams).setMargins(px(16), 0, px(16), bottom + px(12))
        face.inset = top
        drawer.insets(top, underApps)
        center.insets(top, bottom)
        settings.insets(top, bottom)
        requestLayout()
    }

    fun recolour() {
        Look.refresh(context)
        dock.invalidate(); notch.invalidate(); face.invalidate()
        drawer.recolour()
        if (center.isOpen) center.refresh()
        if (settings.isOpen) settings.refresh()
        statusIcons()
    }

    /** Dark status bar icons where what's behind them is light. */
    private fun statusIcons() {
        @Suppress("DEPRECATION")
        systemUiVisibility = if (if (drawer.isOpen) Look.light else Look.brightBehind) SYSTEM_UI_FLAG_LIGHT_STATUS_BAR else 0
    }

    private fun turned() {
        if (sheets.any { it.isOpen }) notch.expand(false)
        statusIcons()
        motion()
    }

    /** The home screen's own parts sink back as a sheet comes in, and return as it leaves. */
    private fun recede() = stand(1 - sheets.maxOf { it.shown }.coerceIn(0f, 1f))

    /** [t] is how much of the home screen is there: 1 all of it, 0 none. */
    private fun stand(t: Float) {
        onDepth?.invoke(1 - t)
        val k = if (hello != null) 0f else t
        face.alpha = ((k - 0.35f) / 0.65f).coerceIn(0f, 1f)
        face.scaleX = 0.86f + 0.14f * k
        face.scaleY = face.scaleX
        notch.alpha = ((k - 0.4f) / 0.6f).coerceIn(0f, 1f)
        notch.translationY = -(1 - k) * dp(60f)
        dock.arrive(k)
    }

    /** Coming back from an app: clock, notch and dock spring into place. */
    fun arrive() {
        arrival?.cancel()
        if (hello != null || sheets.any { it.visibility == VISIBLE } || !Prefs(context).motion) return
        arrival = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 520
            interpolator = PathInterpolator(0.2f, 0.7f, 0.2f, 1f)
            addUpdateListener { if (sheets.all { s -> s.shown == 0f }) stand(it.animatedValue as Float) }
            start()
        }
    }

    fun awake(on: Boolean) { awake = on; motion() }

    private fun motion() {
        val clear = awake && sheets.none { it.isOpen }
        notch.running = clear
        face.running = clear
    }

    fun closeAll() {
        sheets.forEach { it.close() }
        notch.expand(false)
    }

    fun welcome(home: () -> Unit) {
        val w = WelcomeView(context, home) {
            Prefs(context).welcomed = true
            hello?.let { v -> v.animate().alpha(0f).setDuration(250).withEndAction { removeView(v) }.start() }
            hello = null
            arrive()
        }
        hello = w
        addView(w, LayoutParams(-1, -1))
        stand(1f)
    }

    override fun onInterceptTouchEvent(e: MotionEvent): Boolean {
        if (hello != null || sheets.any { it.isOpen }) return false
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> { downX = e.x; downY = e.y; pulled = null }
            MotionEvent.ACTION_MOVE -> return abs(e.y - downY) > slop && abs(e.y - downY) > abs(e.x - downX)
        }
        return false
    }

    /** A swipe up pulls the drawer in under the finger, a swipe down Stella Center. */
    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (hello != null || (pulled == null && sheets.any { it.isOpen })) return true
        taps.onTouchEvent(e)
        val dy = e.y - downY
        when (e.actionMasked) {
            MotionEvent.ACTION_MOVE -> {
                if (pulled == null && abs(dy) > slop && abs(dy) > abs(e.x - downX)) {
                    pulled = if (dy < 0) drawer else center
                    arrival?.cancel()
                    notch.expand(false)
                    speed = VelocityTracker.obtain()
                }
                speed?.addMovement(e)
                pulled?.drag((if (pulled === drawer) -dy else dy) / (height * 0.5f))
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                pulled?.let { s ->
                    val v = speed?.run { computeCurrentVelocity(1000); if (s === drawer) -yVelocity else yVelocity } ?: 0f
                    s.settle(if (abs(v) > dp(250f)) v > 0 else s.shown > 0.35f)
                }
                speed?.recycle()
                speed = null
                pulled = null
            }
        }
        return true
    }
}

/** The big clock, the date and the weather. */
class FaceView(context: Context) : View(context) {
    var inset = 0
    var running = false
        set(v) { field = v; if (v) invalidate() else removeCallbacks(tick) }
    private val tick = Runnable { invalidate() }
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)

    override fun onDraw(c: Canvas) {
        val now = Date()
        val x = width / 2f
        val y = inset + (height - inset) * 0.17f + dp(40f)
        p.textAlign = Paint.Align.CENTER
        p.color = if (Look.brightBehind) 0xFF1B1D26.toInt() else 0xFFFFFFFF.toInt()
        if (Look.brightBehind) p.clearShadowLayer() else p.setShadowLayer(dp(14f), 0f, dp(1f), 0x73000000)
        p.typeface = medium
        p.textSize = dp(17f)
        c.drawText(DateFormat.format(DateFormat.getBestDateTimePattern(Locale.getDefault(), "EEEEdMMMM"), now).toString(), x, y, p)
        p.typeface = thin
        p.textSize = dp(94f)
        c.drawText(DateFormat.format(if (DateFormat.is24HourFormat(context)) "HH:mm" else "h:mm", now).toString(), x, y + dp(92f), p)
        Weather.current?.let {
            p.typeface = medium
            p.textSize = dp(16f)
            c.drawText("${it.temp.roundToInt()}°  ${it.description}" + if (it.city.isEmpty()) "" else "  ·  ${it.city}", x, y + dp(126f), p)
        }
        removeCallbacks(tick)
        if (running) postDelayed(tick, 60_000 - System.currentTimeMillis() % 60_000 + 20)
    }
}

/** First start: "hello", written across the screen, then the two things worth setting up. */
class WelcomeView(context: Context, home: () -> Unit, done: () -> Unit) : FrameLayout(context) {
    private val start = SystemClock.elapsedRealtime()
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    internal var skip = false

    init {
        setWillNotDraw(false)
        isClickable = true
        val box = column(context).apply { gravity = Gravity.CENTER_HORIZONTAL }
        fun button(text: String, strong: Boolean, action: () -> Unit) = box.addView(label(context, text, 16f, medium, 0xFFFFFFFF.toInt()).apply {
            gravity = Gravity.CENTER
            background = Wash(dp(26f)) { if (strong) Look.accent else 0x40FFFFFF }
            setOnClickListener { action() }
        }, android.widget.LinearLayout.LayoutParams(px(270), px(52)).apply { bottomMargin = px(12) })
        box.addView(label(context, "Swipe up for your apps, down for Stella Center.\nHold the screen to change how it looks.", 15f, colour = 0xE6FFFFFF.toInt()).apply {
            gravity = Gravity.CENTER
            setLineSpacing(dp(4f), 1f)
            setPadding(0, 0, 0, px(26))
        }, android.widget.LinearLayout.LayoutParams(px(320), -2))
        button("Make this my home screen", true, home)
        button("Connect my music", false) { askMusic(context) }
        button("Start using Stella", false, done)
        addView(box, LayoutParams(-2, -2, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL).apply { bottomMargin = px(90) })
        box.alpha = 0f
        box.animate().alpha(1f).setStartDelay(1700).setDuration(500).start()
    }

    override fun onDraw(c: Canvas) {
        c.drawColor(0xB3060810.toInt())
        val t = if (skip) 9f else (SystemClock.elapsedRealtime() - start) / 1000f
        val k = 1 - (1 - (t / 1.7f).coerceIn(0f, 1f)).let { it * it }
        p.typeface = android.graphics.Typeface.create("cursive", android.graphics.Typeface.NORMAL)
        p.textSize = dp(108f)
        p.color = 0xFFFFFFFF.toInt()
        p.setShadowLayer(dp(22f), 0f, 0f, Look.accent)
        val w = p.measureText("hello")
        val x = (width - w) / 2
        c.save()
        c.clipRect(0f, 0f, x + (w + dp(20f)) * k, height.toFloat())
        c.drawText("hello", x, height * 0.38f, p)
        c.restore()
        if (k < 1) postInvalidateOnAnimation()
    }
}
