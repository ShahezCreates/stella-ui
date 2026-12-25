package com.shahezcreates.stella

import android.content.Context
import android.graphics.Canvas
import android.text.Editable
import android.text.InputType
import android.text.TextWatcher
import android.view.Gravity
import android.view.View
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import android.widget.LinearLayout

/** All apps and search. Swipe up on the home screen to open it, pull down to close. */
class DrawerView(context: Context) : Sheet(context, 1) {
    override val openTime = 620L
    private val prefs = Prefs(context)
    private val search = EditText(context)
    private val empty = label(context, "No app with that name", 15f)
    private val styleName = label(context, "", 14f, medium)
    private val anchor = View(context)
    private val field = AppField(context)
    private val bar = row(context)

    init {
        setWillNotDraw(false)
        search.apply {
            hint = "Search apps"
            textSize = 16f
            background = null
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
            imeOptions = EditorInfo.IME_ACTION_GO or EditorInfo.IME_FLAG_NO_EXTRACT_UI
            setPadding(px(10), 0, px(8), 0)
            addTextChangedListener(object : TextWatcher {
                override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) = Unit
                override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) = Unit
                override fun afterTextChanged(s: Editable?) { refresh(); field.home() }
            })
            setOnEditorActionListener { v, _, _ -> Apps.find(text.toString()).firstOrNull()?.let { Apps.open(v, it); leave() }; true }
        }
        bar.apply {
            background = Wash(dp(24f)) { Look.ink(28) }
            addView(GlyphView(context, Glyph.SEARCH) { Look.text(150) }, LinearLayout.LayoutParams(px(20), px(20)).apply { marginStart = px(16) })
            addView(search, LinearLayout.LayoutParams(0, px(48), 1f))
            addView(GlyphView(context, Glyph.STYLE).apply {
                contentDescription = "Change how the apps are shown"
                setPadding(px(13), px(13), px(13), px(13))
                background = Wash(dp(24f)) { 0 }
                setOnClickListener { nextStyle(this) }
            }, LinearLayout.LayoutParams(px(48), px(48)))
        }
        empty.gravity = Gravity.CENTER
        empty.visibility = GONE
        field.onOpen = { a, r -> Apps.open(field, a, r); leave() }
        field.onMenu = { a, x, y ->
            anchor.translationX = x.toFloat()
            anchor.translationY = field.top + y.toFloat()
            appMenu(anchor, a)
        }
        styleName.apply {
            gravity = Gravity.CENTER
            alpha = 0f
            setPadding(px(18), px(10), px(18), px(10))
            background = Wash(dp(20f)) { Look.alpha(Look.panel, 235) }
        }
        addView(column(context).apply {
            clipChildren = false
            addView(bar, LinearLayout.LayoutParams(-1, px(48)).apply { setMargins(px(18), px(14), px(18), px(10)) })
            addView(empty, LinearLayout.LayoutParams(-1, px(80)))
            addView(field, LinearLayout.LayoutParams(-1, 0, 1f))
        }, LayoutParams(-1, -1))
        addView(anchor, LayoutParams(1, 1))
        addView(styleName, LayoutParams(-2, -2, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL).apply { bottomMargin = px(34) })
    }

    private fun nextStyle(button: View) {
        prefs.drawer = prefs.drawer.next
        button.animate().rotationBy(90f).setDuration(350).start()
        restyle()
        styleName.text = prefs.drawer.label
        styleName.animate().cancel()
        styleName.alpha = 1f
        styleName.animate().alpha(0f).setStartDelay(1100).setDuration(350).start()
    }

    fun restyle() { field.style = prefs.drawer }

    fun refresh() {
        val found = Apps.find(search.text.toString())
        empty.visibility = if (found.isEmpty() && search.text.isNotBlank()) VISIBLE else GONE
        field.show(found)
    }

    fun recolour() {
        search.setTextColor(Look.text)
        search.setHintTextColor(Look.text(140))
        empty.setTextColor(Look.text(170))
        styleName.setTextColor(Look.text)
        bar.invalidate()
        field.invalidate()
        invalidate()
    }

    fun insets(top: Int, bottom: Int) = setPadding(0, top, 0, bottom)

    override fun prepare() {
        restyle()
        search.setText("")
        field.home()
        field.open = 0f
    }

    override fun reveal(k: Float) {
        field.open = k
        bar.alpha = (k * 2).coerceAtMost(1f)
        bar.translationY = -(1 - OVERSHOOT.getInterpolation(k)) * dp(60f)
        if (!isOpen) hideKeyboard()
        invalidate()
    }

    private fun hideKeyboard() {
        if (!search.hasFocus()) return
        context.getSystemService(InputMethodManager::class.java).hideSoftInputFromWindow(windowToken, 0)
        search.clearFocus()
    }

    /** Closes once the opened app has covered the screen. */
    private fun leave() { postDelayed({ close() }, 350) }

    override fun busy(x: Float, y: Float) = y > field.top + paddingTop && field.wantsPull(x)

    override fun onDraw(canvas: Canvas) {
        canvas.drawColor(Look.alpha(Look.panel, ((if (Look.light) 205 else 190) * shown).toInt()))
    }

    /** Small pictures of the styles, for the settings. */
    fun picture(k: DrawerStyle, w: Int, h: Int) = field.picture(k, Apps.all.take(40), w, h, 3.9f)
}
