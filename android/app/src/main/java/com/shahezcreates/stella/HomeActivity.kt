package com.shahezcreates.stella

import android.app.Activity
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
import android.view.View
import android.view.ViewConfiguration
import android.view.WindowInsets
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
    private val sky = { root.scene.refresh(); root.face.invalidate(); root.notch.invalidate() }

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
        Apps.start(this)
        if (!prefs.welcomed) root.welcome { becomeHome() }
    }

    override fun onDestroy() {
        Media.listeners -= songs
        Apps.listeners -= apps
        Weather.listeners -= sky
        prefs.store.unregisterOnSharedPreferenceChangeListener(root.dockWatch)
        super.onDestroy()
    }

    override fun onResume() {
        super.onResume()
        Media.start(this)
        Weather.refresh(this)
        root.awake(true)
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
        root.post { root.scene.refresh(true) }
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
    val scene = SceneView(context)
    val face = FaceView(context)
    val dock = DockView(context)
    val notch = NotchView(context)
    val drawer = DrawerView(context)
    val center = CenterView(context)
    val settings = SettingsSheet(context)
    private val sheets = listOf(drawer, center, settings)
    private var hello: WelcomeView? = null
    private var awake = false
    private var downX = 0f
    private var downY = 0f
    private val slop = ViewConfiguration.get(context).scaledTouchSlop

    val dockWatch = android.content.SharedPreferences.OnSharedPreferenceChangeListener { _, key -> if (key == "dock") dock.refresh() }

    private val taps = GestureDetector(context, object : GestureDetector.SimpleOnGestureListener() {
        override fun onDown(e: MotionEvent) = true
        override fun onSingleTapUp(e: MotionEvent): Boolean { notch.expand(false); return true }
        override fun onLongPress(e: MotionEvent) {
            performHapticFeedback(android.view.HapticFeedbackConstants.LONG_PRESS)
            settings.open()
        }
    })

    init {
        addView(scene, LayoutParams(-1, -1))
        addView(face, LayoutParams(-1, -1))
        addView(dock, LayoutParams(-1, -2, Gravity.BOTTOM))
        addView(notch, LayoutParams(-1, -2, Gravity.TOP))
        sheets.forEach { s ->
            addView(s, LayoutParams(-1, -1))
            s.onState = { arrange() }
        }
        center.onSettings = { center.close(); settings.open() }
        notch.onCenter = { notch.expand(false); center.open() }
        settings.onLook = { scene.refresh(true) }
        scene.onScene = ::recolour
        setOnApplyWindowInsetsListener { _, i ->
            @Suppress("DEPRECATION")
            val top = i.systemWindowInsetTop
            // while the keyboard is up it counts as a bottom inset; the dock shouldn't ride on it
            val bottom = if (Build.VERSION.SDK_INT >= 30) i.getInsets(WindowInsets.Type.navigationBars()).bottom else @Suppress("DEPRECATION") i.stableInsetBottom
            place(top, bottom)
            i
        }
    }

    fun place(top: Int, bottom: Int) {
        (notch.layoutParams as LayoutParams).topMargin = top
        (dock.layoutParams as LayoutParams).setMargins(px(16), 0, px(16), bottom + px(12))
        face.inset = top
        drawer.insets(top, bottom)
        center.insets(top, bottom)
        settings.insets(top, bottom)
        requestLayout()
    }

    private fun recolour() {
        dock.invalidate(); notch.invalidate(); face.invalidate()
        drawer.recolour()
        if (center.isOpen) center.refresh()
        if (settings.isOpen) settings.refresh()
    }

    /** The home screen's own parts step aside while a sheet is open. */
    private fun arrange() {
        val clear = sheets.none { it.isOpen } && hello == null
        for (v in listOf(face, dock, notch)) v.animate().alpha(if (clear) 1f else 0f).setDuration(180).start()
        if (!clear) notch.expand(false)
        // the drawer covers the status bar with light glass in light mode, where white icons would vanish
        @Suppress("DEPRECATION")
        systemUiVisibility = if (drawer.isOpen && Look.light) SYSTEM_UI_FLAG_LIGHT_STATUS_BAR else 0
        motion()
    }

    fun awake(on: Boolean) { awake = on; motion() }

    private fun motion() {
        val clear = sheets.none { it.isOpen }
        scene.running = awake && clear
        notch.running = awake && clear
        face.running = awake && clear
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
            arrange()
        }
        hello = w
        addView(w, LayoutParams(-1, -1))
        listOf(face, dock, notch).forEach { it.alpha = 0f }
    }

    override fun onInterceptTouchEvent(e: MotionEvent): Boolean {
        if (hello != null || sheets.any { it.isOpen }) return false
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> { downX = e.x; downY = e.y; scene.melt(e.x, e.y) }
            MotionEvent.ACTION_MOVE -> return abs(e.y - downY) > slop || abs(e.x - downX) > slop
        }
        return false
    }

    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (hello != null || sheets.any { it.isOpen }) return true
        taps.onTouchEvent(e)
        when (e.actionMasked) {
            MotionEvent.ACTION_MOVE -> {
                for (i in 0 until e.historySize) scene.melt(e.getHistoricalX(i), e.getHistoricalY(i))
                scene.melt(e.x, e.y)
            }
            MotionEvent.ACTION_UP -> {
                val dy = e.y - downY
                // only a quick, mostly straight flick opens something; slow strokes are for the ice
                val quick = e.eventTime - e.downTime < 450
                if (quick && abs(dy) > px(56) && abs(dy) > abs(e.x - downX) * 1.5f) if (dy < 0) drawer.open() else center.open()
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
        p.color = 0xFFFFFFFF.toInt()
        p.setShadowLayer(dp(14f), 0f, dp(1f), 0x8C000000.toInt())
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
        box.addView(label(context, "Swipe up for your apps, down for Stella Center.\nHold the screen to change the wallpaper.", 15f, colour = 0xE6FFFFFF.toInt()).apply {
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
        c.drawColor(0x99060810.toInt())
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
