package com.shahezcreates.stella

import android.content.Context
import android.net.Uri
import android.os.SystemClock
import org.json.JSONObject
import java.util.Locale

/** Live weather from Open-Meteo (free, no key). The place is the city in settings,
 *  or an estimate from the phone's internet address; the location permission is never used. */
object Weather {
    class Info(
        val temp: Double, val feels: Double, val code: Int, val isDay: Boolean,
        val wind: Double, val humidity: Int, val hi: Double?, val lo: Double?, val city: String,
    ) {
        val category = when (code) {
            0 -> "clear"
            1, 2 -> "partly"
            45, 48 -> "fog"
            in 51..67, in 80..82 -> "rain"
            in 71..77, 85, 86 -> "snow"
            in 95..99 -> "thunder"
            else -> "cloudy"
        }
        val description = when (code) {
            0 -> "Clear"; 1 -> "Mostly clear"; 2 -> "Partly cloudy"; 3 -> "Overcast"
            45, 48 -> "Fog"; 51, 53, 55 -> "Drizzle"; 56, 57 -> "Freezing drizzle"
            61 -> "Light rain"; 63 -> "Rain"; 65 -> "Heavy rain"; 66, 67 -> "Freezing rain"
            71 -> "Light snow"; 73 -> "Snow"; 75 -> "Heavy snow"; 77 -> "Snow grains"
            80, 81 -> "Rain showers"; 82 -> "Heavy showers"; 85, 86 -> "Snow showers"
            95 -> "Thunderstorm"; 96, 99 -> "Thunderstorm with hail"; else -> "Unknown"
        }
    }

    private class Place(val lat: Double, val lon: Double, val city: String)

    var current: Info? = null
    val listeners = mutableSetOf<() -> Unit>()
    private var place: Place? = null
    private var placeFor: String? = null
    private var fetchedAt = -EVERY
    private var fetching = false

    /** Fetches again if the last answer is over 15 minutes old, or straight away when [force]d. */
    fun refresh(context: Context, force: Boolean = false) {
        val now = SystemClock.elapsedRealtime()
        if (fetching || (!force && now - fetchedAt < EVERY)) return
        val prefs = Prefs(context)
        val want = prefs.city.trim()
        val fahrenheit = prefs.fahrenheit
        val known = place.takeIf { placeFor == want }
        fetching = true
        background({
            val p = known ?: (if (want.isEmpty()) locate() else geocode(want)) ?: return@background null
            p to fetch(p, fahrenheit)
        }) { r ->
            fetching = false
            // after a failure, wait a minute before trying again
            fetchedAt = if (r?.second != null) now else now - EVERY + 60_000
            if (r != null) {
                place = r.first
                placeFor = want
                r.second?.let { current = it }
                listeners.toList().forEach { it() }
            }
        }
    }

    private fun fetch(p: Place, fahrenheit: Boolean): Info? {
        val url = String.format(Locale.US, "https://api.open-meteo.com/v1/forecast?latitude=%.3f&longitude=%.3f", p.lat, p.lon) +
            "&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m,relative_humidity_2m" +
            "&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1" +
            if (fahrenheit) "&temperature_unit=fahrenheit" else ""
        return parse(Net.get(url) ?: return null, p.city)
    }

    fun parse(json: String, city: String): Info {
        val root = JSONObject(json)
        val c = root.getJSONObject("current")
        val d = root.optJSONObject("daily")
        fun day(name: String) = d?.optJSONArray(name)?.optDouble(0)?.takeIf { !it.isNaN() }
        return Info(
            c.getDouble("temperature_2m"), c.getDouble("apparent_temperature"), c.getInt("weather_code"), c.getInt("is_day") == 1,
            c.getDouble("wind_speed_10m"), c.optInt("relative_humidity_2m"), day("temperature_2m_max"), day("temperature_2m_min"), city,
        )
    }

    private fun geocode(name: String): Place? {
        val r = JSONObject(Net.get("https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name=" + Uri.encode(name)) ?: return null)
            .optJSONArray("results")?.optJSONObject(0) ?: return null
        return Place(r.getDouble("latitude"), r.getDouble("longitude"), r.getString("name"))
    }

    private fun locate(): Place? {
        val r = JSONObject(Net.get("https://get.geojs.io/v1/ip/geo.json") ?: return null)
        return Place(r.getString("latitude").toDouble(), r.getString("longitude").toDouble(), r.optString("city"))
    }

    private const val EVERY = 15 * 60_000L
}
