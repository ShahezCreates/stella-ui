package com.shahezcreates.stella

import android.content.Context
import android.content.SharedPreferences
import android.os.Handler
import android.os.Looper
import android.view.View
import java.net.HttpURLConnection
import java.net.URL
import java.util.concurrent.Executors

val main = Handler(Looper.getMainLooper())
private val pool = Executors.newFixedThreadPool(3)

/** Runs [work] off the main thread, then hands its result (null if it failed) to [done] on the main thread. */
fun <T> background(work: () -> T?, done: (T?) -> Unit) {
    pool.execute {
        val r = runCatching(work).getOrNull()
        main.post { done(r) }
    }
}

fun Context.dp(v: Float) = v * resources.displayMetrics.density
fun Context.px(v: Int) = (v * resources.displayMetrics.density + 0.5f).toInt()
fun View.dp(v: Float) = context.dp(v)
fun View.px(v: Int) = context.px(v)

object Net {
    /** The body of a page, or null for any answer other than 200. */
    fun get(url: String): String? {
        val c = URL(url).openConnection() as HttpURLConnection
        c.connectTimeout = 12_000
        c.readTimeout = 12_000
        c.setRequestProperty("User-Agent", "StellaUI-Android/0.2 (https://github.com/ShahezCreates/stella-ui)")
        return try {
            if (c.responseCode == 200) c.inputStream.bufferedReader().use { it.readText() } else null
        } finally {
            c.disconnect()
        }
    }
}

/** Everything the user can choose, kept in one preferences file. */
class Prefs(context: Context) {
    val store: SharedPreferences = context.applicationContext.getSharedPreferences("stella", Context.MODE_PRIVATE)

    /** How the app drawer lays out the apps; see [DrawerStyle]. */
    var drawer: DrawerStyle
        get() = DrawerStyle.of(store.getString("drawer", "")!!)
        set(v) = store.edit().putString("drawer", v.key).apply()
    var theme: String
        get() = store.getString("theme", "Auto")!!
        set(v) = store.edit().putString("theme", v).apply()
    var city: String
        get() = store.getString("city", "")!!
        set(v) = store.edit().putString("city", v).apply()
    var fahrenheit: Boolean
        get() = store.getBoolean("fahrenheit", false)
        set(v) = store.edit().putBoolean("fahrenheit", v).apply()
    var motion: Boolean
        get() = store.getBoolean("motion", true)
        set(v) = store.edit().putBoolean("motion", v).apply()
    var lyricStyle: String
        get() = store.getString("lyricStyle", "reel")!!
        set(v) = store.edit().putString("lyricStyle", v).apply()
    var followSound: Boolean
        get() = store.getBoolean("followSound", false)
        set(v) = store.edit().putBoolean("followSound", v).apply()
    var welcomed: Boolean
        get() = store.getBoolean("welcomed", false)
        set(v) = store.edit().putBoolean("welcomed", v).apply()

    /** Dock apps as flattened component names, in order; null until the first dock is chosen. */
    var dock: List<String>?
        get() = store.getString("dock", null)?.split('\n')?.filter { it.isNotEmpty() }
        set(v) = store.edit().putString("dock", v?.joinToString("\n")).apply()
}
