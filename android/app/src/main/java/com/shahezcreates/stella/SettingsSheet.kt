package com.shahezcreates.stella

import android.app.AlertDialog
import android.app.WallpaperManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Outline
import android.view.Gravity
import android.view.View
import android.view.ViewOutlineProvider
import android.widget.EditText
import android.widget.HorizontalScrollView
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView

/** Wallpapers, colours and the switches. Hold an empty part of the home screen to open it. */
class SettingsSheet(context: Context) : Sheet(context, 1) {
    var onLook: (() -> Unit)? = null
    var onHome: (() -> Unit)? = null
    private val prefs = Prefs(context)
    private val scroll = ScrollView(context).apply { isVerticalScrollBarEnabled = false; overScrollMode = View.OVER_SCROLL_NEVER }
    private val card = GlassCard(context)
    private val previews = HashMap<Scene.Kind, Bitmap>()

    init {
        scroll.addView(card)
        addView(scroll, LayoutParams(-1, -2, Gravity.BOTTOM))
        card.setPadding(0, px(20), 0, px(12))
    }

    fun insets(top: Int, bottom: Int) = setPadding(px(12), top + px(8), px(12), bottom + px(8))
    override fun busy() = scroll.canScrollVertically(-1)
    override fun open() { refresh(); super.open() }

    fun refresh() {
        card.removeAllViews()
        heading("Wallpaper")
        val strip = row(context).apply { setPadding(px(12), 0, px(12), 0) }
        for (k in Scene.Kind.entries) strip.addView(scene(k))
        sideways(strip)

        heading("Colours")
        val colours = row(context).apply { setPadding(px(12), 0, px(12), 0) }
        for (p in Look.presets) colours.addView(preset(p))
        sideways(colours)

        heading("Stella")
        line("Moving wallpaper", if (prefs.motion) "On" else "Off, saves battery") { prefs.motion = !prefs.motion; onLook?.invoke(); refresh() }
        line("City", prefs.city.ifEmpty { "Found from your internet address" }) { askCity() }
        line("Temperature", if (prefs.fahrenheit) "Fahrenheit" else "Celsius") {
            prefs.fahrenheit = !prefs.fahrenheit
            Weather.refresh(context, true)
            refresh()
        }
        line("Music in the notch", if (Media.allowed(context)) "Connected" else "Tap to connect") { askMusic(context) }
        line("Use on the lock screen", "Sets the scene as your phone's live wallpaper") { setLiveWallpaper() }
        line("Home screen app", if (isHome(context)) "Stella UI is your home screen" else "Tap to make Stella UI your home screen") { onHome?.invoke() }
    }

    private fun heading(s: String) = card.addView(label(context, s, 13f, medium, Look.text(170)).apply { setPadding(px(20), px(8), px(20), px(10)) })

    private fun sideways(v: View) = card.addView(HorizontalScrollView(context).apply { isHorizontalScrollBarEnabled = false; addView(v) },
        LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = px(10) })

    private fun scene(k: Scene.Kind): View {
        val chosen = prefs.scene == k.key
        val picture = previews.getOrPut(k) {
            Scene().run { prepare(360, 640, k, Weather.current); still(2) }
        }
        return column(context).apply {
            setPadding(px(6), 0, px(6), 0)
            contentDescription = k.label + if (chosen) ", chosen" else ""
            addView(ImageView(context).apply {
                setImageBitmap(picture)
                scaleType = ImageView.ScaleType.CENTER_CROP
                clipToOutline = true
                outlineProvider = object : ViewOutlineProvider() {
                    override fun getOutline(v: View, o: Outline) = o.setRoundRect(0, 0, v.width, v.height, dp(16f))
                }
            }, LinearLayout.LayoutParams(px(84), px(124)))
            addView(label(context, k.label, 12f, if (chosen) medium else android.graphics.Typeface.DEFAULT, if (chosen) Look.accent else Look.text).apply {
                gravity = Gravity.CENTER
                setPadding(0, px(7), 0, 0)
            }, LinearLayout.LayoutParams(px(84), -2))
            setOnClickListener { prefs.scene = k.key; Weather.refresh(context); onLook?.invoke(); refresh() }
        }
    }

    private fun preset(p: Look.Preset) = label(context, p.name, 14f, medium, if (prefs.theme == p.name) 0xFFFFFFFF.toInt() else Look.text).apply {
        gravity = Gravity.CENTER
        setPadding(px(18), 0, px(18), 0)
        background = Wash(dp(20f)) { if (prefs.theme == p.name) Look.accent else Look.ink(22) }
        setOnClickListener { prefs.theme = p.name; onLook?.invoke(); refresh() }
        layoutParams = LinearLayout.LayoutParams(-2, px(40)).apply { setMargins(px(4), 0, px(4), 0) }
    }

    private fun line(title: String, value: String, action: () -> Unit) {
        card.addView(column(context).apply {
            setPadding(px(20), px(11), px(20), px(11))
            background = Wash(0f) { 0 }
            addView(label(context, title, 16f))
            addView(label(context, value, 13f, colour = Look.text(160)).apply { setPadding(0, px(4), 0, 0) })
            setOnClickListener { action() }
        }, LinearLayout.LayoutParams(-1, -2))
    }

    private fun askCity() {
        val field = EditText(context).apply { setText(prefs.city); hint = "Leave empty to find it automatically"; setSingleLine() }
        val pad = LinearLayout(context).apply { setPadding(px(20), px(8), px(20), 0); addView(field, LinearLayout.LayoutParams(-1, -2)) }
        AlertDialog.Builder(context).setTitle("City for the weather").setView(pad)
            .setPositiveButton("Save") { _, _ ->
                prefs.city = field.text.toString().trim()
                Weather.refresh(context, true)
                refresh()
            }
            .setNegativeButton("Cancel", null).show()
    }

    private fun setLiveWallpaper() {
        val i = Intent(WallpaperManager.ACTION_CHANGE_LIVE_WALLPAPER)
            .putExtra(WallpaperManager.EXTRA_LIVE_WALLPAPER_COMPONENT, ComponentName(context, StellaWallpaper::class.java))
        runCatching { context.startActivity(i) }.onFailure { runCatching { context.startActivity(Intent(WallpaperManager.ACTION_LIVE_WALLPAPER_CHOOSER)) } }
    }
}

fun isHome(context: Context): Boolean {
    val i = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME)
    return context.packageManager.resolveActivity(i, android.content.pm.PackageManager.MATCH_DEFAULT_ONLY)?.activityInfo?.packageName == context.packageName
}

/** Explains the switch, then opens it. Phones hide it for apps installed from a file until that is allowed once. */
fun askMusic(context: Context) {
    AlertDialog.Builder(context).setTitle("Connect your music")
        .setMessage(
            "Android shows the playing song only to apps with notification access. Stella uses it for the song and its buttons, and doesn't read your notifications.\n\n" +
                "Turn on Stella UI in the next screen. If the switch is greyed out, open Stella UI's App info, tap the three dots, choose Allow restricted settings, and come back.",
        )
        .setPositiveButton("Open the switch") { _, _ -> runCatching { context.startActivity(Intent(android.provider.Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) } }
        .setNeutralButton("App info") { _, _ ->
            runCatching { context.startActivity(Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS, android.net.Uri.parse("package:" + context.packageName))) }
        }
        .setNegativeButton("Not now", null).show()
}
