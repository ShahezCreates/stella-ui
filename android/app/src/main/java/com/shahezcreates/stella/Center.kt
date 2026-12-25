package com.shahezcreates.stella

import android.app.ActivityManager
import android.app.NotificationManager
import android.bluetooth.BluetoothManager
import android.content.Context
import android.content.Intent
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.media.AudioManager
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.Uri
import android.os.BatteryManager
import android.os.Build
import android.os.Environment
import android.os.StatFs
import android.provider.Settings
import android.view.Gravity
import android.view.View
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.SeekBar
import android.content.res.ColorStateList
import android.content.res.Configuration

/** Stella Center: quick controls, volume, brightness and how the phone is doing. Swipe down on the home screen. */
class CenterView(context: Context) : Sheet(context, -1) {
    var onSettings: (() -> Unit)? = null
    private val scroll = ScrollView(context).apply { isVerticalScrollBarEnabled = false; overScrollMode = View.OVER_SCROLL_NEVER }
    private val card = GlassCard(context)
    private val camera = context.getSystemService(CameraManager::class.java)
    private var torch = false
    private val torchWatch = object : CameraManager.TorchCallback() {
        override fun onTorchModeChanged(id: String, on: Boolean) { torch = on; if (isOpen) refresh() }
    }

    init {
        scroll.addView(card)
        addView(scroll, LayoutParams(-1, -2))
        card.setPadding(px(16), px(18), px(16), px(18))
    }

    fun insets(top: Int, bottom: Int) = setPadding(px(12), top + px(8), px(12), bottom + px(8))

    override fun onAttachedToWindow() { super.onAttachedToWindow(); runCatching { camera.registerTorchCallback(torchWatch, main) } }
    override fun onDetachedFromWindow() { super.onDetachedFromWindow(); runCatching { camera.unregisterTorchCallback(torchWatch) } }
    override fun busy(x: Float, y: Float) = scroll.canScrollVertically(1)
    override fun prepare() = refresh()

    /** The rows pop in one after another while the card comes down. */
    override fun reveal(k: Float) {
        super.reveal(k)
        for (i in 0 until card.childCount) {
            val t = stagger(k, i / card.childCount.toFloat(), 0.9f)
            card.getChildAt(i).apply { alpha = t; scaleX = 0.8f + 0.2f * spring(t); scaleY = scaleX }
        }
    }

    private fun go(action: String, data: Uri? = null) {
        val i = Intent(action, data).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        runCatching { context.startActivity(i) }.onFailure { runCatching { context.startActivity(Intent(Settings.ACTION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } }
    }

    private fun system(name: String) = Settings.System.getInt(context.contentResolver, name, 0)

    /** Runs [change] if the user lets Stella change system settings, or opens the switch for it. */
    private fun withSettings(change: () -> Unit) {
        if (Settings.System.canWrite(context)) change() else go(Settings.ACTION_MANAGE_WRITE_SETTINGS, Uri.parse("package:" + context.packageName))
    }

    fun refresh() {
        card.removeAllViews()
        val head = row(context)
        head.addView(label(context, "Stella Center", 20f, medium), LinearLayout.LayoutParams(0, -2, 1f))
        head.addView(GlyphView(context, Glyph.GEAR).apply {
            contentDescription = "Stella settings"
            setPadding(px(11), px(11), px(11), px(11))
            background = Wash(dp(21f)) { Look.ink(20) }
            setOnClickListener { onSettings?.invoke() }
        }, LinearLayout.LayoutParams(px(42), px(42)))
        card.addView(head, LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = px(14) })

        val net = context.getSystemService(ConnectivityManager::class.java)
        val wifi = net.activeNetwork?.let { net.getNetworkCapabilities(it) }?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true
        val blue = runCatching { context.getSystemService(BluetoothManager::class.java).adapter.isEnabled }.getOrDefault(false)
        val quiet = context.getSystemService(NotificationManager::class.java).currentInterruptionFilter > NotificationManager.INTERRUPTION_FILTER_ALL
        val turning = system(Settings.System.ACCELEROMETER_ROTATION) == 1
        val dark = context.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK == Configuration.UI_MODE_NIGHT_YES
        val plane = Settings.Global.getInt(context.contentResolver, Settings.Global.AIRPLANE_MODE_ON, 0) == 1
        tiles(
            Tile(Glyph.WIFI, "Wi-Fi", wifi) { go(if (Build.VERSION.SDK_INT >= 29) Settings.Panel.ACTION_WIFI else Settings.ACTION_WIFI_SETTINGS) },
            Tile(Glyph.BLUETOOTH, "Bluetooth", blue) { go(Settings.ACTION_BLUETOOTH_SETTINGS) },
            Tile(Glyph.TORCH, "Torch", torch) { flipTorch() },
            Tile(Glyph.ROTATE, "Rotate", turning) {
                withSettings { Settings.System.putInt(context.contentResolver, Settings.System.ACCELEROMETER_ROTATION, if (turning) 0 else 1); refresh() }
            },
        )
        tiles(
            Tile(Glyph.DND, "Quiet", quiet) { go(ZEN) },
            Tile(Glyph.DARK, "Dark", dark) { go(Settings.ACTION_DISPLAY_SETTINGS) },
            Tile(Glyph.PLANE, "Airplane", plane) { go(Settings.ACTION_AIRPLANE_MODE_SETTINGS) },
            Tile(Glyph.GEAR, "Settings", false) { go(Settings.ACTION_SETTINGS) },
        )

        val audio = context.getSystemService(AudioManager::class.java)
        slider(Glyph.VOLUME, "Volume", audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC), audio.getStreamVolume(AudioManager.STREAM_MUSIC)) {
            runCatching { audio.setStreamVolume(AudioManager.STREAM_MUSIC, it, 0) }
        }
        slider(Glyph.BRIGHTNESS, "Brightness", 255, system(Settings.System.SCREEN_BRIGHTNESS)) { v ->
            withSettings {
                Settings.System.putInt(context.contentResolver, Settings.System.SCREEN_BRIGHTNESS_MODE, Settings.System.SCREEN_BRIGHTNESS_MODE_MANUAL)
                Settings.System.putInt(context.contentResolver, Settings.System.SCREEN_BRIGHTNESS, v.coerceAtLeast(2))
            }
        }
        stats()
    }

    private class Tile(val glyph: Glyph, val name: String, val on: Boolean, val action: () -> Unit)

    private fun tiles(vararg list: Tile) {
        val line = row(context)
        list.forEachIndexed { i, t ->
            val ink = if (t.on) 0xFFFFFFFF.toInt() else Look.text
            val v = column(context).apply {
                gravity = Gravity.CENTER
                background = Wash(dp(20f)) { if (t.on) Look.accent else Look.ink(20) }
                contentDescription = t.name + if (t.on) ", on" else ""
                addView(GlyphView(context, t.glyph) { ink }, LinearLayout.LayoutParams(px(24), px(24)))
                addView(label(context, t.name, 12f, medium, ink).oneLine().apply { setPadding(0, px(8), 0, 0) }, LinearLayout.LayoutParams(-2, -2))
                setOnClickListener { t.action() }
            }
            line.addView(v, LinearLayout.LayoutParams(0, px(78), 1f).apply { if (i > 0) marginStart = px(8) })
        }
        card.addView(line, LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = px(8) })
    }

    private fun slider(glyph: Glyph, name: String, most: Int, now: Int, change: (Int) -> Unit) {
        val line = row(context).apply { background = Wash(dp(20f)) { Look.ink(20) }; setPadding(px(16), 0, px(8), 0) }
        line.addView(GlyphView(context, glyph), LinearLayout.LayoutParams(px(22), px(22)))
        line.addView(SeekBar(context).apply {
            max = most
            progress = now
            contentDescription = name
            progressTintList = ColorStateList.valueOf(Look.accent)
            thumbTintList = ColorStateList.valueOf(Look.accent)
            progressBackgroundTintList = ColorStateList.valueOf(Look.text(140))
            setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
                override fun onProgressChanged(bar: SeekBar, v: Int, byUser: Boolean) { if (byUser) change(v) }
                override fun onStartTrackingTouch(bar: SeekBar) = Unit
                override fun onStopTrackingTouch(bar: SeekBar) = Unit
            })
        }, LinearLayout.LayoutParams(0, px(52), 1f))
        card.addView(line, LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = px(8) })
    }

    private fun stats() {
        val battery = context.getSystemService(BatteryManager::class.java).getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY).coerceIn(0, 100)
        val mem = ActivityManager.MemoryInfo().also { context.getSystemService(ActivityManager::class.java).getMemoryInfo(it) }
        val disk = StatFs(Environment.getDataDirectory().path)
        val line = row(context)
        val used = if (mem.totalMem > 0) ((mem.totalMem - mem.availMem) * 100 / mem.totalMem).toInt() else 0
        val full = if (disk.totalBytes > 0) ((disk.totalBytes - disk.availableBytes) * 100 / disk.totalBytes).toInt() else 0
        listOf("Battery" to battery, "Memory" to used, "Storage" to full).forEachIndexed { i, (name, v) ->
            val box = column(context).apply {
                background = Wash(dp(20f)) { Look.ink(20) }
                setPadding(px(14), px(12), px(14), px(12))
                addView(label(context, "$v%", 20f, thin))
                addView(label(context, name, 12f, colour = Look.text(170)).apply { setPadding(0, px(4), 0, 0) })
            }
            line.addView(box, LinearLayout.LayoutParams(0, -2, 1f).apply { if (i > 0) marginStart = px(8) })
        }
        card.addView(line, LinearLayout.LayoutParams(-1, -2))
    }

    private fun flipTorch() {
        runCatching {
            val id = camera.cameraIdList.first { camera.getCameraCharacteristics(it).get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true }
            camera.setTorchMode(id, !torch)
        }
    }

    private companion object {
        const val ZEN = "android.settings.ZEN_MODE_SETTINGS"
    }
}
