package com.shahezcreates.stella

import android.os.SystemClock
import android.service.wallpaper.WallpaperService
import android.view.MotionEvent
import android.view.SurfaceHolder

/** The same scenes as a live wallpaper, for the lock screen or for use with another launcher. */
class StellaWallpaper : WallpaperService() {
    override fun onCreateEngine(): Engine = SceneEngine()

    private inner class SceneEngine : Engine() {
        private val scene = Scene()
        private val prefs = Prefs(this@StellaWallpaper)
        private val start = SystemClock.elapsedRealtime()
        private var w = 0
        private var h = 0
        private var shown = false
        private val frame = Runnable { drawFrame() }

        override fun onCreate(holder: SurfaceHolder) {
            super.onCreate(holder)
            setTouchEventsEnabled(true)
        }

        override fun onSurfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
            w = width; h = height
            drawFrame()
        }

        override fun onVisibilityChanged(visible: Boolean) {
            shown = visible
            main.removeCallbacks(frame)
            if (visible) {
                Weather.refresh(this@StellaWallpaper)
                drawFrame()
            }
        }

        override fun onTouchEvent(event: MotionEvent) {
            if (event.actionMasked == MotionEvent.ACTION_DOWN || event.actionMasked == MotionEvent.ACTION_MOVE) {
                scene.touch(event.x, event.y)
                if (shown) { main.removeCallbacks(frame); main.post(frame) }
            }
        }

        private fun drawFrame() {
            main.removeCallbacks(frame)
            if (w == 0) return
            scene.prepare(w, h, Scene.Kind.of(prefs.scene), Weather.current)
            val holder = surfaceHolder
            val c = runCatching { holder.lockHardwareCanvas() }.getOrNull() ?: return
            try {
                scene.draw(c, (SystemClock.elapsedRealtime() - start) / 1000.0)
            } finally {
                holder.unlockCanvasAndPost(c)
            }
            // a still scene is only looked at again now and then, in case the user picked another one
            if (shown) main.postDelayed(frame, if (prefs.motion && scene.moving) 33L else 1500L)
        }

        override fun onSurfaceDestroyed(holder: SurfaceHolder) {
            shown = false
            main.removeCallbacks(frame)
        }
    }
}
