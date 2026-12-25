package com.shahezcreates.stella

import android.app.ActivityOptions
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.LauncherActivityInfo
import android.content.pm.LauncherApps
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Rect
import android.graphics.drawable.Drawable
import android.net.Uri
import android.os.Process
import android.os.UserHandle
import android.provider.MediaStore
import android.view.View
import java.text.Collator

class AppEntry(val label: String, val component: ComponentName, val user: UserHandle, val icon: Drawable) {
    /** The main profile's apps go by component alone; work-profile copies are kept apart. */
    val id = component.flattenToShortString() + if (user == Process.myUserHandle()) "" else "#" + user.hashCode()

    /** The icon as a plain picture, which the drawer can move and scale cheaply. */
    val picture: Bitmap by lazy {
        Bitmap.createBitmap(PICTURE, PICTURE, Bitmap.Config.ARGB_8888).also {
            val old = icon.copyBounds()
            icon.setBounds(0, 0, PICTURE, PICTURE)
            icon.draw(Canvas(it))
            icon.bounds = old
            it.prepareToDraw()
        }
    }

    private companion object {
        const val PICTURE = 176
    }
}

/** The installed apps, kept up to date as apps come and go. */
object Apps {
    var all = emptyList<AppEntry>(); private set
    val listeners = mutableSetOf<() -> Unit>()
    private var watching = false

    fun start(context: Context) {
        val app = context.applicationContext
        if (!watching) {
            watching = true
            app.getSystemService(LauncherApps::class.java).registerCallback(object : LauncherApps.Callback() {
                override fun onPackageRemoved(packageName: String?, user: UserHandle?) = load(app)
                override fun onPackageAdded(packageName: String?, user: UserHandle?) = load(app)
                override fun onPackageChanged(packageName: String?, user: UserHandle?) = load(app)
                override fun onPackagesAvailable(packageNames: Array<out String>?, user: UserHandle?, replacing: Boolean) = load(app)
                override fun onPackagesUnavailable(packageNames: Array<out String>?, user: UserHandle?, replacing: Boolean) = load(app)
            }, main)
        }
        load(app)
    }

    private fun load(context: Context) {
        background({
            val launcher = context.getSystemService(LauncherApps::class.java)
            val density = context.resources.displayMetrics.densityDpi
            val order = Collator.getInstance()
            launcher.profiles.flatMap { user -> launcher.getActivityList(null, user).map { it to user } }
                .filter { (a, _) -> a.componentName.packageName != context.packageName }
                .map { (a, user) -> entry(a, user, density) }
                .sortedWith { a, b -> order.compare(a.label, b.label) }
                .onEach { it.picture }
        }) { list -> if (list != null) set(list) }
    }

    private fun entry(a: LauncherActivityInfo, user: UserHandle, density: Int) =
        AppEntry(a.label.toString(), a.componentName, user, a.getBadgedIcon(density))

    internal fun set(list: List<AppEntry>) {
        all = list
        listeners.toList().forEach { it() }
    }

    fun find(query: String): List<AppEntry> {
        val q = query.trim()
        if (q.isEmpty()) return all
        // names that start with the text first, then words inside the name, then anywhere
        return all.mapNotNull { a ->
            val at = a.label.indexOf(q, ignoreCase = true)
            when {
                at < 0 -> null
                at == 0 -> 0 to a
                !a.label[at - 1].isLetterOrDigit() -> 1 to a
                else -> 2 to a
            }
        }.sortedBy { it.first }.map { it.second }
    }

    /** Opens an app, growing it out of [icon]: the place of its icon inside [from]. */
    fun open(from: View, a: AppEntry, icon: Rect = Rect(0, 0, from.width, from.height)) {
        val at = IntArray(2)
        from.getLocationOnScreen(at)
        val bounds = Rect(icon).apply { offset(at[0], at[1]) }
        val grow = ActivityOptions.makeClipRevealAnimation(from, icon.left, icon.top, icon.width(), icon.height()).toBundle()
        runCatching { from.context.getSystemService(LauncherApps::class.java).startMainActivity(a.component, a.user, bounds, grow) }
    }

    fun details(context: Context, a: AppEntry) {
        runCatching { context.getSystemService(LauncherApps::class.java).startAppDetailsActivity(a.component, a.user, null, null) }
    }

    fun uninstall(context: Context, a: AppEntry) {
        val i = Intent(Intent.ACTION_DELETE, Uri.fromParts("package", a.component.packageName, null)).putExtra(Intent.EXTRA_USER, a.user)
        runCatching { context.startActivity(i) }
    }

    /** The dock: the user's choice, or at first the phone, messages, browser and camera apps. */
    fun dock(context: Context): List<AppEntry> {
        val saved = Prefs(context).dock
        if (saved != null) return saved.mapNotNull { id -> all.firstOrNull { it.id == id } }
        val pm = context.packageManager
        val usual = listOf(
            Intent(Intent.ACTION_DIAL),
            Intent(Intent.ACTION_SENDTO, Uri.parse("smsto:")),
            Intent(Intent.ACTION_VIEW, Uri.parse("https://example.com")),
            Intent(MediaStore.INTENT_ACTION_STILL_IMAGE_CAMERA),
        ).mapNotNull { i -> pm.resolveActivity(i, 0)?.activityInfo?.packageName }
        return usual.mapNotNull { p -> all.firstOrNull { it.component.packageName == p } }.distinct()
            .ifEmpty { all.take(4) }
    }
}
