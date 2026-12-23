package com.shahezcreates.stella

import android.content.Context
import android.graphics.Canvas
import android.graphics.RectF
import android.text.Editable
import android.text.InputType
import android.text.TextWatcher
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.BaseAdapter
import android.widget.EditText
import android.widget.GridView
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView

/** All apps and search. Swipe up on the home screen to open it, pull down to close. */
class DrawerView(context: Context) : Sheet(context, 1) {
    private val r = RectF()
    private val search = EditText(context)
    private val glass = GlyphView(context, Glyph.SEARCH) { Look.text(150) }
    private val empty = label(context, "No app with that name", 15f)
    private var found = emptyList<AppEntry>()

    private val grid = GridView(context).apply {
        numColumns = 4
        verticalSpacing = px(14)
        stretchMode = GridView.STRETCH_COLUMN_WIDTH
        selector = android.graphics.drawable.ColorDrawable(0)
        clipToPadding = false
        isVerticalScrollBarEnabled = false
        overScrollMode = View.OVER_SCROLL_NEVER
    }

    private val adapter = object : BaseAdapter() {
        override fun getCount() = found.size
        override fun getItem(i: Int) = found[i]
        override fun getItemId(i: Int) = i.toLong()
        override fun getView(i: Int, old: View?, parent: ViewGroup): View {
            val cell = old as LinearLayout? ?: column(context).apply {
                gravity = Gravity.CENTER_HORIZONTAL
                addView(ImageView(context), LinearLayout.LayoutParams(px(54), px(54)))
                addView(label(context, "", 12f).oneLine().apply { gravity = Gravity.CENTER; setPadding(px(4), px(7), px(4), 0) }, LinearLayout.LayoutParams(-1, -2))
            }
            val a = found[i]
            (cell.getChildAt(0) as ImageView).setImageDrawable(a.icon)
            (cell.getChildAt(1) as TextView).apply { text = a.label; setTextColor(Look.text) }
            cell.setOnClickListener { launch(cell.getChildAt(0), a) }
            cell.setOnLongClickListener { appMenu(cell, a); true }
            return cell
        }
    }

    init {
        setWillNotDraw(false)
        search.apply {
            hint = "Search apps"
            textSize = 16f
            background = null
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
            imeOptions = EditorInfo.IME_ACTION_GO or EditorInfo.IME_FLAG_NO_EXTRACT_UI
            setPadding(px(10), 0, px(16), 0)
            addTextChangedListener(object : TextWatcher {
                override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) = Unit
                override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) = Unit
                override fun afterTextChanged(s: Editable?) { refresh(); grid.setSelection(0) }
            })
            setOnEditorActionListener { v, _, _ -> found.firstOrNull()?.let { launch(v, it) }; true }
        }
        val bar = row(context).apply {
            background = Wash(dp(24f)) { Look.ink(24) }
            addView(glass, LinearLayout.LayoutParams(px(20), px(20)).apply { marginStart = px(16) })
            addView(search, LinearLayout.LayoutParams(0, px(48), 1f))
        }
        empty.gravity = Gravity.CENTER
        grid.adapter = adapter
        addView(column(context).apply {
            addView(bar, LinearLayout.LayoutParams(-1, px(48)).apply { setMargins(px(18), px(14), px(18), px(16)) })
            addView(empty, LinearLayout.LayoutParams(-1, px(80)))
            addView(grid, LinearLayout.LayoutParams(-1, 0, 1f).apply { setMargins(px(10), 0, px(10), 0) })
        }, LayoutParams(-1, -1))
    }

    fun refresh() {
        found = Apps.find(search.text.toString())
        empty.visibility = if (found.isEmpty() && search.text.isNotBlank()) VISIBLE else GONE
        adapter.notifyDataSetChanged()
    }

    fun recolour() {
        search.setTextColor(Look.text)
        search.setHintTextColor(Look.text(130))
        empty.setTextColor(Look.text(170))
        adapter.notifyDataSetChanged()
        invalidate()
    }

    fun insets(top: Int, bottom: Int) {
        setPadding(0, top, 0, 0)
        grid.setPadding(0, 0, 0, bottom + px(20))
    }

    override fun open() {
        if (!isOpen) { search.setText(""); grid.setSelection(0) }
        super.open()
    }

    override fun close() {
        context.getSystemService(InputMethodManager::class.java).hideSoftInputFromWindow(windowToken, 0)
        search.clearFocus()
        super.close()
    }

    private fun launch(from: View, a: AppEntry) {
        Apps.open(from, a)
        postDelayed({ close() }, 350)
    }

    override fun busy() = grid.canScrollVertically(-1)

    override fun onDraw(canvas: Canvas) {
        r.set(0f, 0f, width.toFloat(), height.toFloat())
        Look.glass(canvas, this, r, 0f, if (Look.light) 190 else 165)
    }
}
