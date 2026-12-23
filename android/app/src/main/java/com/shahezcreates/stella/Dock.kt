package com.shahezcreates.stella

import android.content.Context
import android.graphics.Canvas
import android.graphics.RectF
import android.view.Gravity
import android.view.Menu
import android.view.View
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.PopupMenu

class DockView(context: Context) : LinearLayout(context) {
    private val r = RectF()

    init {
        orientation = HORIZONTAL
        gravity = Gravity.CENTER
        setWillNotDraw(false)
        setPadding(px(10), px(10), px(10), px(10))
    }

    fun refresh() {
        removeAllViews()
        for (a in Apps.dock(context).take(MAX)) {
            val icon = ImageView(context).apply {
                setImageDrawable(a.icon)
                contentDescription = a.label
                setPadding(px(7), px(4), px(7), px(4))
                setOnClickListener { press(this); Apps.open(this, a) }
                setOnLongClickListener { appMenu(this, a); true }
            }
            addView(icon, LayoutParams(0, px(58), 1f))
        }
        visibility = if (childCount == 0) INVISIBLE else VISIBLE
    }

    private fun press(v: View) {
        v.animate().scaleX(0.86f).scaleY(0.86f).setDuration(70).withEndAction { v.animate().scaleX(1f).scaleY(1f).setDuration(160).start() }.start()
    }

    /** Rises from below [k] of the way, the icons one after another. */
    fun arrive(k: Float) {
        alpha = (k * 1.6f).coerceIn(0f, 1f)
        translationY = (1 - k) * dp(110f)
        for (i in 0 until childCount) {
            val t = stagger(k, i / childCount.toFloat(), 0.7f)
            getChildAt(i).apply { translationY = (1 - spring(t)) * dp(46f); scaleX = 0.5f + 0.5f * spring(t); scaleY = scaleX }
        }
    }

    override fun onDraw(canvas: Canvas) {
        r.set(0f, 0f, width.toFloat(), height.toFloat())
        Look.glass(canvas, this, r, dp(30f))
    }

    companion object {
        const val MAX = 5
    }
}

/** Hold an app anywhere: put it in the dock or take it out, see its details, uninstall it. */
fun appMenu(from: View, a: AppEntry) {
    val context = from.context
    val prefs = Prefs(context)
    val ids = Apps.dock(context).map { it.id }
    val inDock = a.id in ids
    from.performHapticFeedback(android.view.HapticFeedbackConstants.LONG_PRESS)
    PopupMenu(context, from, Gravity.CENTER_HORIZONTAL).apply {
        if (inDock) {
            menu.add(Menu.NONE, 1, 0, "Remove from dock")
            if (ids.first() != a.id) menu.add(Menu.NONE, 2, 1, "Move left")
            if (ids.last() != a.id) menu.add(Menu.NONE, 3, 2, "Move right")
        } else {
            menu.add(Menu.NONE, 4, 0, if (ids.size < DockView.MAX) "Add to dock" else "Add to dock (replaces the last app)")
        }
        menu.add(Menu.NONE, 5, 3, "App info")
        menu.add(Menu.NONE, 6, 4, "Uninstall")
        setOnMenuItemClickListener { item ->
            val at = ids.indexOf(a.id)
            fun swap(to: Int) = ids.toMutableList().also { it[at] = it[to]; it[to] = a.id }
            when (item.itemId) {
                1 -> prefs.dock = ids - a.id
                2 -> prefs.dock = swap(at - 1)
                3 -> prefs.dock = swap(at + 1)
                4 -> prefs.dock = ids.take(DockView.MAX - 1) + a.id
                5 -> Apps.details(context, a)
                6 -> Apps.uninstall(context, a)
            }
            true
        }
        show()
    }
}

