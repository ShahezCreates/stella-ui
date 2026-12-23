package com.shahezcreates.stella

import android.app.AlertDialog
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

/** Drawer styles, colours and the switches. Hold an empty part of the home screen to open it. */
class SettingsSheet(context: Context, private val drawer: DrawerView) : Sheet(context, 1) {
    var onLook: (() -> Unit)? = null
    var onHome: (() -> Unit)? = null
    private val prefs = Prefs(context)
    private val scroll = ScrollView(context).apply { isVerticalScrollBarEnabled = false; overScrollMode = View.OVER_SCROLL_NEVER }
    private val card = GlassCard(context)
    private var stripX = 0
    private val pictures = HashMap<DrawerStyle, Bitmap>()

    init {
        scroll.addView(card)
        addView(scroll, LayoutParams(-1, -2, Gravity.BOTTOM))
        card.setPadding(0, px(20), 0, px(12))
    }

    fun insets(top: Int, bottom: Int) = setPadding(px(12), top + px(8), px(12), bottom + px(8))
    override fun busy(x: Float, y: Float) = scroll.canScrollVertically(-1)
    override fun prepare() { pictures.clear(); refresh() }

    fun refresh() {
        card.removeAllViews()
        heading("App drawer")
        val strip = row(context).apply { setPadding(px(12), 0, px(12), 0) }
        for (k in DrawerStyle.entries) strip.addView(style(k))
        sideways(strip, true)

        heading("Colours")
        val colours = row(context).apply { setPadding(px(12), 0, px(12), 0) }
        for (p in Look.presets) colours.addView(preset(p))
        sideways(colours)

        heading("Stella")
        line("Extra motion", if (prefs.motion) "On" else "Off, saves a little battery") { prefs.motion = !prefs.motion; refresh() }
        line("City", prefs.city.ifEmpty { "Found from your internet address" }) { askCity() }
        line("Temperature", if (prefs.fahrenheit) "Fahrenheit" else "Celsius") {
            prefs.fahrenheit = !prefs.fahrenheit
            Weather.refresh(context, true)
            refresh()
        }
        line("Music in the notch", if (Media.allowed(context)) "Connected" else "Tap to connect") { askMusic(context) }
        line("Home screen app", if (isHome(context)) "Stella UI is your home screen" else "Tap to make Stella UI your home screen") { onHome?.invoke() }
    }

    private fun heading(s: String) = card.addView(label(context, s, 13f, medium, Look.text(170)).apply { setPadding(px(20), px(8), px(20), px(10)) })

    private fun sideways(v: View, keep: Boolean = false) = card.addView(
        HorizontalScrollView(context).apply {
            isHorizontalScrollBarEnabled = false
            addView(v)
            if (keep) {   // stay where the user had scrolled to when a choice redraws the sheet
                val x = stripX
                post { scrollTo(x, 0); setOnScrollChangeListener { _, now, _, _, _ -> stripX = now } }
            }
        },
        LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = px(10) })

    private fun style(k: DrawerStyle): View {
        val chosen = prefs.drawer == k
        return column(context).apply {
            setPadding(px(6), 0, px(6), 0)
            contentDescription = k.label + if (chosen) ", chosen" else ""
            addView(ImageView(context).apply {
                setImageBitmap(pictures.getOrPut(k) { drawer.picture(k, px(96), px(140)) })
                background = Wash(dp(18f)) { if (prefs.drawer == k) Look.alpha(Look.accent, 90) else Look.ink(22) }
                clipToOutline = true
                outlineProvider = object : ViewOutlineProvider() {
                    override fun getOutline(v: View, o: Outline) = o.setRoundRect(0, 0, v.width, v.height, dp(18f))
                }
            }, LinearLayout.LayoutParams(px(96), px(140)))
            addView(label(context, k.label, 12f, if (chosen) medium else android.graphics.Typeface.DEFAULT, if (chosen) Look.accent else Look.text).apply {
                gravity = Gravity.CENTER
                setPadding(0, px(7), 0, 0)
            }, LinearLayout.LayoutParams(px(96), -2))
            setOnClickListener { prefs.drawer = k; drawer.restyle(); refresh() }
        }
    }

    private fun preset(p: Look.Preset) = label(context, p.name, 14f, medium, if (prefs.theme == p.name) 0xFFFFFFFF.toInt() else Look.text).apply {
        gravity = Gravity.CENTER
        setPadding(px(18), 0, px(18), 0)
        background = Wash(dp(20f)) { if (prefs.theme == p.name) Look.accent else Look.ink(22) }
        setOnClickListener { prefs.theme = p.name; pictures.clear(); onLook?.invoke(); refresh() }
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
