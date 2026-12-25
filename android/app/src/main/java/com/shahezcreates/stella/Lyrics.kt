package com.shahezcreates.stella

import android.net.Uri
import org.json.JSONArray
import org.json.JSONObject

/** Time-synced lyrics from LRCLIB, the same free service the Windows app uses. */
object Lyrics {
    class Line(val time: Double, val text: String) {
        val words = text.split(' ').filter { it.isNotEmpty() }
    }

    private val cache = HashMap<String, List<Line>?>()
    private val stamp = Regex("""\[(\d+):(\d+(?:\.\d+)?)]""")
    private val extras = Regex("""\s*[(\[].*?[)\]]|\s+-\s+.*$""")

    fun load(title: String, artist: String, seconds: Int, done: (List<Line>?) -> Unit) {
        val key = "$title|$artist".lowercase()
        if (cache.containsKey(key)) return done(cache[key])
        var reached = false
        background({
            val who = "&artist_name=" + Uri.encode(artist)
            val exact = Net.get("https://lrclib.net/api/get?track_name=" + Uri.encode(title) + who + if (seconds > 0) "&duration=$seconds" else "")
            var found = exact?.let { synced(JSONObject(it)) }
            if (found == null) {
                // looser: "Song - Remastered" or "Song (feat. X)"
                val list = Net.get("https://lrclib.net/api/search?track_name=" + Uri.encode(title.replace(extras, "").trim()) + who)
                if (list != null) {
                    val all = JSONArray(list)
                    found = (0 until all.length()).firstNotNullOfOrNull { synced(all.getJSONObject(it)) }
                }
            }
            reached = true
            found
        }) {
            if (reached) cache[key] = it   // a dropped connection isn't remembered as "no lyrics"
            done(it)
        }
    }

    private fun synced(o: JSONObject) = if (o.isNull("syncedLyrics")) null else parse(o.getString("syncedLyrics"))

    fun parse(lrc: String): List<Line>? = lrc.lines().flatMap { raw ->
        val marks = stamp.findAll(raw).toList()
        val text = raw.replace(stamp, "").trim()
        marks.map { Line(it.groupValues[1].toInt() * 60 + it.groupValues[2].toDouble(), text) }
    }.sortedBy { it.time }.ifEmpty { null }
}
