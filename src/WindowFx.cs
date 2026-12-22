using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>A picture of a window taken a moment ago, so it can still be animated after the real window is gone.</summary>
public sealed class Snap : IDisposable
{
    public IntPtr Hwnd; public Bitmap Bmp; public Rectangle Rect; public DateTime At;
    public void Dispose() => Bmp?.Dispose();
}

/// <summary>Mac-like window life: other apps' windows open with a glow, close by breaking into particles, are swallowed
/// by a little black hole when minimised, morph when maximised, and light up when you switch to them.
/// Windows can't bend another program's window, so every effect plays on a click-through layer on top,
/// drawn from a picture of the window (Windows' own minimise animation is switched off while this is on).</summary>
public static class WindowFx
{
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr h, int idObj, int idChild, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);

    const uint CLOAKED = 0x8017, UNCLOAKED = 0x8018;
    const uint FG = 3, MOVESTART = 0xA, MOVEEND = 0xB, MINSTART = 0x16, MINEND = 0x17, DESTROY = 0x8001, SHOW = 0x8002, HIDE = 0x8003, LOC = 0x800B;
    static WinEventProc proc;
    static readonly List<IntPtr> hooks = new();
    static IntPtr locHook; static uint locPid;
    static bool started, moving;
    static IntPtr fg;
    static Snap snap;
    static readonly Dictionary<IntPtr, (Rectangle r, bool zoomed)> known = new();
    static readonly Dictionary<IntPtr, DateTime> shownAt = new(), minimizedAt = new(), restoredAt = new();
    static DateTime lastFx = DateTime.MinValue, lastSwitch = DateTime.MinValue;
    static Timer refresh, settle, heal; static int healLogs;
    static CaptionButtons caption;
    internal static int Active;

    public static bool Effects => App.Settings.WindowEffects;

    public static void Start()
    {
        if (started) return;
        started = true;
        proc = OnEvent;
        foreach (var (a, b) in new[] { (FG, FG), (MOVESTART, MOVEEND), (MINSTART, MINEND), (DESTROY, HIDE), (CLOAKED, UNCLOAKED) })
        {
            var h = SetWinEventHook(a, b, IntPtr.Zero, proc, 0, 0, 0x2 /*OUTOFCONTEXT | SKIPOWNPROCESS*/);
            if (h != IntPtr.Zero) hooks.Add(h);
        }
        refresh = new Timer { Interval = 2500 };
        refresh.Tick += (_, _) => { if (Effects) Capture(fg, false); caption?.Resample(); };
        refresh.Start();
        // self-heal: if the buttons ever lose their window while an app is in front, put them back
        heal = new Timer { Interval = 700 };
        heal.Tick += (_, _) =>
        {
            try
            {
                if (!App.Settings.MacButtons || caption == null) return;
                var f = GetForegroundWindow();
                if (caption.Target != f && IsApp(f, true))
                {
                    if (healLogs++ < 10) App.LogLine($"window buttons: re-attached to {ClassOf(f)} (had {(caption.Target == IntPtr.Zero ? "none" : ClassOf(caption.Target))})");
                    fg = IntPtr.Zero; Focus(f, false);
                }
                else if (caption.Target == f && !caption.Visible) caption.Follow();
            }
            catch { }
        };
        heal.Start();
        settle = new Timer { Interval = 450 };
        settle.Tick += (_, _) => { settle.Stop(); if (!Effects) return; if (Active > 0 || hidden.ContainsKey(fg)) { settle.Interval = 250; settle.Start(); return; } settle.Interval = 450; Capture(fg, false); };
        caption = new CaptionButtons();
        CaptionFinder.Start();
        CaptionFinder.Found += h => { if (caption != null && caption.Target == h) caption.Follow(); };
        foreach (var w in AppWindows()) shownAt[w] = DateTime.MinValue;
        Apply();
        Focus(GetForegroundWindow(), false);
        App.LogLine($"window fx: {hooks.Count} hooks, effects {(Effects ? "on" : "off")}, mac buttons {(App.Settings.MacButtons ? "on" : "off")}");
    }

    /// <summary>Called when settings change.</summary>
    public static void Apply()
    {
        if (!started) return;
        try { Switches.SetMinAnimate(Effects ? 0 : 1); } catch { }
        if (!Effects) { snap?.Dispose(); snap = null; }
        caption?.Follow();
    }

    public static void Stop()
    {
        if (!started) return;
        started = false;
        foreach (var h in hooks) UnhookWinEvent(h);
        hooks.Clear();
        if (locHook != IntPtr.Zero) { UnhookWinEvent(locHook); locHook = IntPtr.Zero; }
        refresh?.Stop(); settle?.Stop(); heal?.Stop();
        foreach (var kv in new List<KeyValuePair<IntPtr, (long ex, DateTime at)>>(hidden)) Unhide(kv.Key, kv.Value.ex);
        try { caption?.Close(); } catch { }
        snap?.Dispose(); snap = null;
    }

    static void OnEvent(IntPtr hook, uint ev, IntPtr h, int idObj, int idChild, uint thread, uint time)
    {
        if (idObj != 0 || idChild != 0 || h == IntPtr.Zero || !started) return;
        try
        {
            var now = DateTime.Now;
            switch (ev)
            {
                case FG: Focus(h, true); break;
                case MOVESTART: if (h == fg) { moving = true; caption.Away(); } break;
                case MOVEEND: if (h == fg) { moving = false; Track(h, false); caption.Follow(); Settle(); } break;
                case MINSTART:
                    minimizedAt[h] = now;
                    if (h == fg) caption.Detach();
                    if (Effects && snap != null && snap.Hwnd == h) Play(new BlackHoleFx(Take()));
                    break;
                case MINEND:
                    restoredAt[h] = now;
                    if (Effects && IsApp(h, false)) Arrive(h, true);
                    break;
                case UNCLOAKED:
                case SHOW:
                    if (GetAncestor(h, 2) != h) break;
                    if (!IsApp(h, false)) break;
                    bool again = shownAt.TryGetValue(h, out var t) && (now - t).TotalSeconds < 1.5;
                    shownAt[h] = now;
                    if (!again && Effects && !IsIconic(h)) Arrive(h, false);
                    break;
                case CLOAKED:
                case HIDE:
                case DESTROY:
                    if (h == fg && (snap == null || snap.Hwnd != h) && closeLogs++ < 20 && ev == DESTROY)
                        App.LogLine($"window fx: {ClassOf(h)} closed with no picture to animate");
                    if (snap != null && snap.Hwnd == h)
                    {
                        bool wasMin = minimizedAt.TryGetValue(h, out var m) && (now - m).TotalMilliseconds < 1500;
                        var sn = Take();
                        if (!wasMin && Effects && (now - sn.At).TotalSeconds < 90) Play(new DisperseFx(sn)); else sn.Dispose();
                    }
                    if (h == fg) { caption.Detach(); fg = IntPtr.Zero; }
                    if (ev == DESTROY) { CaptionFinder.Forget(h); known.Remove(h); shownAt.Remove(h); minimizedAt.Remove(h); restoredAt.Remove(h); }
                    break;
                case LOC:
                    if (h == fg && !moving && !IsIconic(h)) { Track(h, true); caption.Follow(); Settle(); }
                    break;
            }
        }
        catch (Exception ex) { App.LogError(ex); }
    }

    static void Settle() { settle.Stop(); settle.Start(); }

    // ---- windows kept invisible for a moment while their opening animation plays ----
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    static readonly Dictionary<IntPtr, (long ex, DateTime at)> hidden = new();
    static Timer failsafe; static int openLogs, closeLogs;

    /// <summary>A window has just appeared (opened, or came back from the dock): hide it for a blink,
    /// take its picture, and let the picture zoom (or rise out of the black hole) onto it.</summary>
    static void Arrive(IntPtr h, bool fromDock)
    {
        if (hidden.ContainsKey(h) || Active > 4) return;
        long ex = GetExStyle(h);
        if ((ex & WS_EX_LAYERED) != 0) return;     // the app already controls its own see-through-ness: leave it alone
        var r = Bounds(h);
        if (r.IsEmpty) return;
        SetExStyle(h, ex | WS_EX_LAYERED);
        SetLayeredWindowAttributes(h, 0, 0, 2 /*LWA_ALPHA*/);
        hidden[h] = (ex, DateTime.Now);
        EnsureFailsafe();
        var wait = new Timer { Interval = fromDock ? 20 : 60 };
        int tries = 0;
        wait.Tick += (_, _) =>
        {
            try
            {
                var sn = PrintSnap(h);
                if (sn == null)
                {
                    // the app hasn't drawn itself yet: give it a little longer before giving up
                    if (++tries < 7 && IsWindow(h)) { wait.Interval = 45; return; }
                    wait.Stop(); wait.Dispose();
                    if (openLogs++ < 20) App.LogLine($"window fx: no open animation for {ClassOf(h)} (it drew nothing to animate in time)");
                    Unhide(h, ex); return;
                }
                wait.Stop(); wait.Dispose();
                if (tries > 0 && openLogs++ < 20) App.LogLine($"window fx: {ClassOf(h)} took {tries} retries to draw");
                Fx fx = fromDock ? new BlackHoleFx(sn, true) : new ZoomFx(sn);
                fx.Reveal = h; fx.RevealEx = ex;
                Play(fx);
            }
            catch (Exception e) { wait.Stop(); App.LogError(e); Unhide(h, ex); }
        };
        wait.Start();
    }

    public static void UnhideAll() { foreach (var kv in new List<KeyValuePair<IntPtr, (long ex, DateTime at)>>(hidden)) Unhide(kv.Key, kv.Value.ex); }

    internal static void Unhide(IntPtr h, long ex)
    {
        hidden.Remove(h);
        try
        {
            if (!IsWindow(h)) return;
            SetLayeredWindowAttributes(h, 0, 255, 2);
            SetExStyle(h, ex);
        }
        catch { }
    }

    static void EnsureFailsafe()
    {
        if (failsafe == null)
        {
            failsafe = new Timer { Interval = 500 };
            failsafe.Tick += (_, _) =>
            {
                var now = DateTime.Now;
                foreach (var kv in new List<KeyValuePair<IntPtr, (long ex, DateTime at)>>(hidden))
                    if ((now - kv.Value.at).TotalMilliseconds > 1800) Unhide(kv.Key, kv.Value.ex);
                if (hidden.Count == 0) failsafe.Stop();
            };
        }
        failsafe.Start();
    }

    /// <summary>Picture of a window drawn by the window itself (works while it's invisible).</summary>
    static Snap PrintSnap(IntPtr h)
    {
        if (!IsWindow(h) || !GetWindowRect(h, out var wr)) return null;
        var vb = Bounds(h);
        if (vb.IsEmpty || wr.Width <= 0 || wr.Height <= 0 || (long)wr.Width * wr.Height > 12_000_000) return null;
        using var full = new Bitmap(wr.Width, wr.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(full))
        {
            IntPtr dc = g.GetHdc();
            bool ok;
            try { ok = PrintWindow(h, dc, 2 /*PW_RENDERFULLCONTENT*/); } finally { g.ReleaseHdc(dc); }
            if (!ok) return null;
        }
        // skip it if the app drew nothing (all black), so we never zoom an empty box
        int dark = 0, n = 0;
        for (int y = 1; y < 6; y++) for (int x = 1; x < 6; x++)
        {
            var c = full.GetPixel(Math.Clamp(wr.Width * x / 6, 0, wr.Width - 1), Math.Clamp(wr.Height * y / 6, 0, wr.Height - 1));
            n++; if (c.R + c.G + c.B < 12) dark++;
        }
        if (dark == n) return null;
        var crop = Rectangle.Intersect(new Rectangle(vb.Left - wr.Left, vb.Top - wr.Top, vb.Width, vb.Height), new Rectangle(0, 0, wr.Width, wr.Height));
        if (crop.Width < 10 || crop.Height < 10) return null;
        var bmp = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp)) g.DrawImage(full, new Rectangle(0, 0, crop.Width, crop.Height), crop, GraphicsUnit.Pixel);
        return new Snap { Hwnd = h, Bmp = bmp, Rect = new Rectangle(vb.Left, vb.Top, crop.Width, crop.Height), At = DateTime.Now };
    }


    static void Focus(IntPtr h, bool fx)
    {
        if (!IsApp(h, true))
        {
            // menus, tooltips, the taskbar, the desktop: keep the buttons where they are (they turn grey, like a Mac)
            caption?.Follow();
            return;
        }
        var now = DateTime.Now;
        var prev = fg;
        fg = h;
        WatchLocation(h);
        Track(h, false);
        caption.Attach(h);
        if (prev == h) return;
        if (snap != null && snap.Hwnd != h) { snap.Dispose(); snap = null; }
        Settle();
        bool fresh = (shownAt.TryGetValue(h, out var s) && (now - s).TotalSeconds < 1) || (restoredAt.TryGetValue(h, out var r) && (now - r).TotalSeconds < 1);
        if (fx && Effects && prev != IntPtr.Zero && !fresh && (now - lastSwitch).TotalMilliseconds > 300 && (now - lastFx).TotalMilliseconds > 600)
        {
            lastSwitch = now;
            var b = Bounds(h);
            if (!b.IsEmpty) Play(new SwitchFx(b), false);
        }
    }

    static void WatchLocation(IntPtr h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == locPid && locHook != IntPtr.Zero) return;
        if (locHook != IntPtr.Zero) UnhookWinEvent(locHook);
        locHook = SetWinEventHook(LOC, LOC, IntPtr.Zero, proc, pid, 0, 0);
        locPid = pid;
    }

    static void Track(IntPtr h, bool fx)
    {
        if (IsIconic(h)) return;
        var r = Bounds(h); bool z = IsZoomed(h);
        if (r.IsEmpty) return;
        if (fx && Effects && known.TryGetValue(h, out var k) && k.zoomed != z && !k.r.IsEmpty) Play(new MorphFx(k.r, r));
        known[h] = (r, z);
    }

    static readonly HashSet<string> skipClasses = new()
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "ForegroundStaging",
        "MultitaskingViewFrame", "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "#32768", "#32770_", "NotifyIconOverflowWindow",
        "TaskListThumbnailWnd", "Shell_InputSwitchTopLevelWindow", "LockScreenControllerProxyWindow"
    };

    /// <summary>A real app window a person works in (not the desktop, the taskbar, menus or our own windows).</summary>
    public static bool IsApp(IntPtr h, bool allowOwned)
    {
        if (h == IntPtr.Zero || !IsWindow(h) || !IsWindowVisible(h) || IsCloaked(h)) return false;
        if (GetAncestor(h, 2) != h) return false;
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;
        long st = GetStyle(h), ex = GetExStyle(h);
        bool framed = (st & 0x80000 /*WS_SYSMENU*/) != 0 || (st & WS_THICKFRAME) != 0 || (st & 0x30000 /*MIN|MAX BOX*/) != 0;
        if (!framed) return false;
        if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return false;
        if (!allowOwned && GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero) return false;
        if (skipClasses.Contains(ClassOf(h))) return false;
        var r = Bounds(h);
        return r.Width >= 160 && r.Height >= 100;
    }

    /// <summary>The window's visible rectangle (without the invisible resize border Windows adds).</summary>
    public static Rectangle Bounds(IntPtr h)
    {
        RECT r;
        if (DwmGetWindowAttribute(h, 9 /*DWMWA_EXTENDED_FRAME_BOUNDS*/, out r, 16) != 0 && !GetWindowRect(h, out r)) return Rectangle.Empty;
        if (r.Width <= 0 || r.Height <= 0 || r.Left <= -30000) return Rectangle.Empty;
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    /// <summary>Takes a picture of the active window (only when it's really on top, so the picture is right).</summary>
    public static void Capture(IntPtr h, bool force)
    {
        if (h == IntPtr.Zero || (!force && Active > 0) || hidden.ContainsKey(h)) return;
        var sn = Grab(h);
        if (sn == null) return;
        snap?.Dispose();
        snap = sn;
    }

    /// <summary>A picture of the window in front, as it is on screen right now. Safe to call from any thread.</summary>
    internal static Snap Grab(IntPtr h)
    {
        try
        {
            if (h == IntPtr.Zero || GetForegroundWindow() != h || IsIconic(h) || !IsWindowVisible(h)) return null;
            var r = Bounds(h);
            r.Intersect(SystemInformation.VirtualScreen);
            if (r.Width < 40 || r.Height < 40) return null;
            double sc = Math.Min(1, Math.Sqrt(2_400_000.0 / ((double)r.Width * r.Height)));
            int bw = Math.Max(1, (int)(r.Width * sc)), bh = Math.Max(1, (int)(r.Height * sc));
            var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
            using (var full = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(full)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                using var g2 = Graphics.FromImage(bmp);
                g2.InterpolationMode = sc < 1 ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
                g2.PixelOffsetMode = PixelOffsetMode.Half;
                g2.DrawImage(full, new Rectangle(0, 0, bw, bh));
            }
            return new Snap { Hwnd = h, Bmp = bmp, Rect = r, At = DateTime.Now };
        }
        catch (Exception ex) { App.LogError(ex); return null; }
    }

    /// <summary>Alt+F4 is about to close the window in front: take its picture now (on the keyboard thread,
    /// before the app even sees the key), so the close animation has something fresh to break apart.</summary>
    public static void AboutToClose(Control ui)
    {
        if (!started || !Effects) return;
        var h = GetForegroundWindow();
        // never hold up the keyboard: take the picture on another thread while the key goes on to the app
        System.Threading.Tasks.Task.Run(() =>
        {
            if (!IsApp(h, true)) return;
            var sn = Grab(h);
            if (sn == null) return;
            try { ui.BeginInvoke(new Action(() => { if (!started || !IsWindow(h)) { sn.Dispose(); return; } snap?.Dispose(); snap = sn; })); } catch { sn.Dispose(); }
        });
    }

    static Timer tidy; static int tidyLogs;
    [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int flags);
    /// <summary>After a burst of effects, give their big picture buffers back to Windows.</summary>
    internal static void AfterEffect()
    {
        if (tidy == null) { tidy = new Timer { Interval = 2500 }; tidy.Tick += (_, _) => { tidy.Stop(); if (Active > 0) { tidy.Start(); return; } System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce; GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            if (tidyLogs++ < 30) { var pr = System.Diagnostics.Process.GetCurrentProcess(); App.LogLine($"window fx: memory {pr.PrivateMemorySize64 / 1048576} MB private, {GC.GetTotalMemory(false) / 1048576} MB managed, {GetGuiResources(pr.Handle, 0)} GDI objects, {pr.Threads.Count} threads"); } }; }
        tidy.Stop(); tidy.Start();
    }

    static Snap Take() { var s = snap; snap = null; return s; }

    static void Play(Fx fx, bool counts = true)
    {
        if (fx == null) return;
        if (Active > 5) { fx.Dispose(); return; }
        if (counts) lastFx = DateTime.Now;
        try { fx.Run(); } catch (Exception ex) { App.LogError(ex); try { fx.Dispose(); } catch { } }
    }

    // the light used by every effect (the same family as the music screen)
    internal static readonly Color[] Gem = { Color.FromArgb(66, 133, 244), Color.FromArgb(155, 114, 203), Color.FromArgb(217, 101, 158), Color.FromArgb(255, 160, 90) };
    internal static Color GemAt(double p, int a)
    {
        p = ((p % 1) + 1) % 1 * Gem.Length;
        int i = (int)p; double f = p - i;
        var c1 = Gem[i % Gem.Length]; var c2 = Gem[(i + 1) % Gem.Length];
        return Color.FromArgb(Math.Clamp(a, 0, 255), (int)(c1.R + (c2.R - c1.R) * f), (int)(c1.G + (c2.G - c1.G) * f), (int)(c1.B + (c2.B - c1.B) * f));
    }
}

// ======================================================================
// Effects
// ======================================================================

/// <summary>One effect: a click-through layer that draws frames for a short time, then goes away.
/// Frames are drawn straight into one GDI bitmap that is handed to Windows each frame, with no copying.</summary>
public abstract class Fx : LayeredWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    protected Rectangle area; protected float s = 1; protected double dur = 600;
    /// <summary>0..255: how see-through the whole layer is this frame.</summary>
    protected byte opacity = 255;
    /// <summary>A real window kept invisible while the effect plays; shown again at the end.</summary>
    public IntPtr Reveal; public long RevealEx;
    Bitmap frame; bool counted, done;
    protected IntPtr memDc; IntPtr dib, oldObj;
    [StructLayout(LayoutKind.Sequential)] protected struct BF { public byte Op, Flags, Alpha, Format; }
    [DllImport("msimg32.dll")] protected static extern bool AlphaBlend(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, BF bf);
    [DllImport("gdi32.dll")] protected static extern bool GdiFlush();
    readonly List<(IntPtr dc, IntPtr bmp, IntPtr old)> gdiPics = new();
    /// <summary>A GDI copy of a picture, so it can be stretched with AlphaBlend (far faster than GDI+ for big windows).</summary>
    protected IntPtr PicDc(Bitmap b)
    {
        var hb = b.GetHbitmap(Color.FromArgb(0));
        var dc = CreateCompatibleDC(memDc);
        gdiPics.Add((dc, hb, SelectObject(dc, hb)));
        return dc;
    }
    protected void Blend(int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, int alpha = 255)
    {
        if (w <= 0 || h <= 0 || sw <= 0 || sh <= 0) return;
        AlphaBlend(memDc, x, y, w, h, src, sx, sy, sw, sh, new BF { Op = 0, Flags = 0, Alpha = (byte)Math.Clamp(alpha, 0, 255), Format = 1 });
    }

    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x20 /*transparent to clicks*/ | 0x08000000; return cp; } }

    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    System.Threading.Thread worker; volatile bool stopping; IntPtr hwnd;
    int frames; double drawMs, pushMs; readonly System.Diagnostics.Stopwatch clock = new();
    static int fxLogs;

    public void Run()
    {
        area = Rectangle.Intersect(area, SystemInformation.VirtualScreen);
        if (area.Width < 4 || area.Height < 4) { ShowReal(); done = true; Dispose(); return; }
        var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = area.Width, biHeight = -area.Height, biPlanes = 1, biBitCount = 32 };
        IntPtr screen = GetDC(IntPtr.Zero);
        memDc = CreateCompatibleDC(screen);
        ReleaseDC(IntPtr.Zero, screen);
        dib = CreateDIBSection(memDc, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero) { ShowReal(); done = true; Dispose(); return; }
        oldObj = SelectObject(memDc, dib);
        frame = new Bitmap(area.Width, area.Height, area.Width * 4, PixelFormat.Format32bppPArgb, bits);
        Bounds = area;
        if (!IsHandleCreated) CreateHandle();
        hwnd = Handle;
        WindowFx.Active++; counted = true;
        timeBeginPeriod(1);
        clock.Start();
        if (!Render(0)) { ShowReal(); Finish(); return; }
        Show();
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        clock.Restart();
        // frames are drawn on their own thread and handed over in step with the screen's refresh,
        // so a busy moment elsewhere in Stella can't make the animation stutter
        worker = new System.Threading.Thread(Loop) { IsBackground = true, Priority = System.Threading.ThreadPriority.AboveNormal, Name = "Stella fx" };
        worker.Start();
    }

    void Loop()
    {
        bool ok = true;
        while (!stopping)
        {
            double k = clock.Elapsed.TotalMilliseconds / dur;
            if (k >= 1) break;
            if (!Render(k)) { ok = false; break; }
            if (DwmFlush() != 0) System.Threading.Thread.Sleep(8);   // wait for the next screen refresh
        }
        if (stopping) return;
        try { BeginInvoke(new Action(() => { ShowReal(); Finish(); })); } catch { }
    }

    bool Render(double k)
    {
        try
        {
            long t0 = clock.ElapsedTicks;
            using (var g = Graphics.FromImage(frame))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceOver;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.CompositingQuality = CompositingQuality.HighSpeed;
                Draw(g, Math.Clamp(k, 0, 1));
            }
            long t1 = clock.ElapsedTicks;
            Push();
            long t2 = clock.ElapsedTicks;
            if (k > 0) { frames++; drawMs += (t1 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; pushMs += (t2 - t1) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; }
            return true;
        }
        catch (Exception ex) { App.LogError(ex); return false; }
    }

    void Push()
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            var size = new SIZE(area.Width, area.Height); var src = new POINT(0, 0); var dst = new POINT(area.Left, area.Top);
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = opacity, AlphaFormat = 1 };
            UpdateLayeredWindow(hwnd, screen, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    void StopWorker()
    {
        stopping = true;
        try { if (worker != null && worker.IsAlive && worker != System.Threading.Thread.CurrentThread) worker.Join(300); } catch { }
    }

    /// <summary>Makes the real window visible again (if this effect was standing in for it).</summary>
    public void ShowReal()
    {
        if (Reveal == IntPtr.Zero) return;
        var h = Reveal; Reveal = IntPtr.Zero;
        WindowFx.Unhide(h, RevealEx);
    }

    void Finish()
    {
        if (done) return;
        done = true;
        StopWorker();
        if (frames > 0 && fxLogs++ < 40)
        {
            double secs = clock.Elapsed.TotalSeconds;
            App.LogLine($"window fx: {GetType().Name} {area.Width}x{area.Height} {frames} frames in {secs * 1000:0} ms = {frames / Math.Max(0.001, secs):0} fps, draw {drawMs / frames:0.0} ms, hand-over {pushMs / frames:0.0} ms");
        }
        if (counted) { counted = false; WindowFx.Active--; timeEndPeriod(1); }
        try { Hide(); } catch { }
        try { Close(); } catch { }
        try { if (!IsDisposed) Dispose(); } catch (Exception ex) { App.LogError(ex); }
        WindowFx.AfterEffect();
    }

    protected PointF L(float x, float y) => new(x - area.Left, y - area.Top);
    protected RectangleF L(RectangleF r) => new(r.X - area.Left, r.Y - area.Top, r.Width, r.Height);
    protected static double EaseOut(double k) => 1 - Math.Pow(1 - k, 3);
    protected static float Lerp(float a, float b, double k) => (float)(a + (b - a) * k);

    protected static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        rad = Math.Max(1, Math.Min(rad, Math.Min(r.Width, r.Height) / 2));
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>The soft light around a rectangle, in the Gemini colours, turning as it plays.</summary>
    protected void GlowFrame(Graphics g, RectangleF r, float rad, double alpha, double turn, float width)
    {
        if (alpha <= 0.01) return;
        using var path = Round(r, rad);
        var gr = RectangleF.Inflate(r, 2, 2);
        for (int i = 3; i >= 1; i--)
        {
            using var lb = new LinearGradientBrush(gr, Color.Black, Color.Black, (float)(turn * 360));
            lb.InterpolationColors = new ColorBlend { Positions = new[] { 0f, 0.33f, 0.66f, 1f }, Colors = new[] { WindowFx.GemAt(0, (int)(26 * alpha)), WindowFx.GemAt(0.33, (int)(26 * alpha)), WindowFx.GemAt(0.66, (int)(26 * alpha)), WindowFx.GemAt(0.99, (int)(26 * alpha)) } };
            using var pen = new Pen(lb, (width + i * 5) * s) { LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }
        using var lb2 = new LinearGradientBrush(gr, Color.Black, Color.Black, (float)(turn * 360));
        lb2.InterpolationColors = new ColorBlend { Positions = new[] { 0f, 0.33f, 0.66f, 1f }, Colors = new[] { WindowFx.GemAt(0, (int)(240 * alpha)), WindowFx.GemAt(0.33, (int)(240 * alpha)), WindowFx.GemAt(0.66, (int)(240 * alpha)), WindowFx.GemAt(0.99, (int)(240 * alpha)) } };
        using var pen2 = new Pen(lb2, width * s) { LineJoin = LineJoin.Round };
        g.DrawPath(pen2, path);
    }

    protected abstract void Draw(Graphics g, double k);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopWorker();
            ShowReal();
            frame?.Dispose();
            foreach (var (dc, bmp, old) in gdiPics) { SelectObject(dc, old); DeleteDC(dc); DeleteObject(bmp); }
            gdiPics.Clear();
            WindowFx.AfterEffect();
            if (counted) { counted = false; WindowFx.Active--; timeEndPeriod(1); }
            if (memDc != IntPtr.Zero) { if (oldObj != IntPtr.Zero) SelectObject(memDc, oldObj); DeleteDC(memDc); memDc = IntPtr.Zero; }
            if (dib != IntPtr.Zero) { DeleteObject(dib); dib = IntPtr.Zero; }
        }
        base.Dispose(disposing);
    }
}

/// <summary>Close: the window breaks into glowing dust that drifts up and away, sweeping from left to right.</summary>
public class DisperseFx : Fx
{
    struct P { public float x, y, xf, rel, vx, vy, ph; public Color c; }
    readonly Snap sn; readonly P[] ps; readonly float cell;

    public DisperseFx(Snap snap)
    {
        sn = snap; dur = 820;
        var r = sn.Rect;
        s = DpiScaleAt(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
        var mon = Screen.FromRectangle(r).Bounds;
        area = Rectangle.Intersect(Rectangle.FromLTRB(r.Left - (int)(60 * s), r.Top - (int)(240 * s), r.Right + (int)(240 * s), r.Bottom + (int)(40 * s)), mon);
        cell = Math.Max(4 * s, (float)Math.Sqrt((double)r.Width * r.Height / 2600));
        int cols = (int)Math.Ceiling(r.Width / cell), rows = (int)Math.Ceiling(r.Height / cell);
        ps = new P[cols * rows];
        var rnd = new Random();
        var bmp = sn.Bmp;
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride; var row = new byte[stride * bmp.Height];
            Marshal.Copy(data.Scan0, row, 0, row.Length);
            float sx = bmp.Width / (float)r.Width, sy = bmp.Height / (float)r.Height;
            int n = 0;
            for (int cy = 0; cy < rows; cy++)
                for (int cx = 0; cx < cols; cx++)
                {
                    float x = cx * cell, y = cy * cell;
                    int bx = Math.Clamp((int)((x + cell / 2) * sx), 0, bmp.Width - 1), by = Math.Clamp((int)((y + cell / 2) * sy), 0, bmp.Height - 1);
                    int o = by * stride + bx * 4;
                    float xf = x / r.Width;
                    ps[n++] = new P
                    {
                        x = x, y = y, xf = xf,
                        rel = xf * 0.5f + (float)rnd.NextDouble() * 0.14f + (y / r.Height) * 0.04f,
                        vx = (float)(40 + rnd.NextDouble() * 190) * s, vy = -(float)(60 + rnd.NextDouble() * 280) * s,
                        ph = (float)(rnd.NextDouble() * Math.PI * 2),
                        c = Color.FromArgb(row[o + 2], row[o + 1], row[o]),
                    };
                }
        }
        finally { bmp.UnlockBits(data); }
    }

    protected override void Draw(Graphics g, double k)
    {
        var r = sn.Rect;
        float ox = r.Left - area.Left, oy = r.Top - area.Top;
        double T = k * 1.18;
        float front = (float)(r.Width * (T / 0.5));
        if (front < r.Width)
        {
            int fx0 = (int)Math.Max(0, front);
            if (sn.Bmp.Width == r.Width && sn.Bmp.Height == r.Height)
                g.DrawImage(sn.Bmp, new Rectangle((int)ox + fx0, (int)oy, r.Width - fx0, r.Height), new Rectangle(fx0, 0, r.Width - fx0, r.Height), GraphicsUnit.Pixel);
            else
            {
                g.SetClip(new RectangleF(ox + fx0, oy, r.Width - fx0, r.Height));
                g.DrawImage(sn.Bmp, new Rectangle((int)ox, (int)oy, r.Width, r.Height));
                g.ResetClip();
            }
        }
        g.SmoothingMode = SmoothingMode.None;
        using var b = new SolidBrush(Color.White);
        for (int i = 0; i < ps.Length; i++)
        {
            ref var p = ref ps[i];
            if (p.xf * 0.5 > T) continue;
            if (T < p.rel)
            {
                b.Color = p.c;
                g.FillRectangle(b, ox + p.x, oy + p.y, cell + 0.6f, cell + 0.6f);
                continue;
            }
            double u = Math.Min(1, (T - p.rel) / 0.55);
            if (u >= 1) continue;
            double e = 1 - (1 - u) * (1 - u);
            float x = ox + p.x + (float)(p.vx * e + Math.Sin(p.ph + u * 5) * 14 * s * u);
            float y = oy + p.y + (float)(p.vy * e);
            float sz = cell * (float)(1 - 0.7 * u);
            double glow = 0.55 * Math.Sin(Math.PI * Math.Min(1, u * 1.6));
            var hot = WindowFx.GemAt(p.xf + u * 0.3, 255);
            int a = (int)(255 * Math.Pow(1 - u, 1.3));
            b.Color = Color.FromArgb(a, (int)(p.c.R + (hot.R - p.c.R) * glow), (int)(p.c.G + (hot.G - p.c.G) * glow), (int)(p.c.B + (hot.B - p.c.B) * glow));
            g.FillRectangle(b, x, y, sz, sz);
        }
    }

    protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) sn?.Dispose(); }
}

/// <summary>Minimise: a small black hole opens near the bottom and the window is pulled down into it, twisting as it goes.
/// Played backwards when the window comes back from the dock.</summary>
public class BlackHoleFx : Fx
{
    readonly Snap sn; readonly PointF hole; readonly bool back; readonly ImageAttributes wrap = new();
    const int N = 80;
    IntPtr picDc, inkDc;

    public BlackHoleFx(Snap snap, bool reverse = false)
    {
        sn = snap; back = reverse; dur = reverse ? 400 : 470;
        var r = sn.Rect;
        var mon = Screen.FromRectangle(r).Bounds;
        s = DpiScaleAt(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
        hole = new PointF(Math.Clamp(r.Left + r.Width / 2f, mon.Left + 90 * s, mon.Right - 90 * s), mon.Bottom - 48 * s);
        area = Rectangle.Intersect(Rectangle.FromLTRB((int)Math.Min(r.Left, hole.X - 170 * s), Math.Min(r.Top, (int)(hole.Y - 120 * s)), (int)Math.Max(r.Right, hole.X + 170 * s), mon.Bottom), mon);
        wrap.SetWrapMode(WrapMode.TileFlipXY);
    }

    protected override void Draw(Graphics g, double k)
    {
        if (back) k = 1 - k;
        var r = sn.Rect; var bmp = sn.Bmp;
        float ox = r.Left - area.Left, oy = r.Top - area.Top, W = r.Width, H = r.Height;
        float hx = hole.X - area.Left, hy = hole.Y - area.Top;
        double env = k < 0.18 ? EaseOut(k / 0.18) : k > 0.86 ? 1 - EaseOut((k - 0.86) / 0.14) : 1;
        if (back) env = Math.Min(env, k < 0.5 ? k / 0.5 : 1);
        float R = (float)(28 * s * env * (1 + 0.06 * Math.Sin(k * 40)));

        if (R > 0.5f)
        {
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(hx - R * 4, hy - R * 1.8f, R * 8, R * 3.6f);
                using var pb = new PathGradientBrush(gp) { CenterColor = Color.FromArgb((int)(150 * env), 150, 110, 255), SurroundColors = new[] { Color.FromArgb(0, 150, 110, 255) } };
                g.FillPath(pb, gp);
            }
            Disc(g, hx, hy, R, k, env, 180, 180);
        }

        // the window, cut into strips, falling and narrowing towards the hole
        float[] ys = new float[N + 1], cs = new float[N + 1], ws = new float[N + 1]; double[] es = new double[N + 1];
        for (int j = 0; j <= N; j++)
        {
            double v = j / (double)N;
            double p = Math.Clamp(k * 1.55 - (1 - v) * 0.55, 0, 1);
            double e = p * p * (1.6 - 0.6 * p);
            es[j] = e;
            ys[j] = Lerp(oy + (float)v * H, hy, e);
            cs[j] = Lerp(ox + W / 2, hx, e) + (float)(Math.Sin(e * Math.PI) * Math.Sin(v * 6 + k * 9) * 26 * s);
            ws[j] = Lerp(W, 2 * s, Math.Pow(e, 0.75));
        }
        // strips are stretched by GDI, and darkened by blending a black pixel over them
        g.Flush(FlushIntention.Sync);
        if (picDc == IntPtr.Zero) { picDc = PicDc(bmp); using var px = new Bitmap(1, 1, PixelFormat.Format32bppPArgb); px.SetPixel(0, 0, Color.FromArgb(255, 4, 2, 10)); inkDc = PicDc(px); }
        double srcH = bmp.Height / (double)N;
        for (int i = 0; i < N; i++)
        {
            double e = (es[i] + es[i + 1]) / 2;
            if (e > 0.985) continue;
            int top = (int)Math.Floor(ys[i]), bot = (int)Math.Ceiling(Math.Max(ys[i + 1], ys[i] + 1));
            float c = (cs[i] + cs[i + 1]) / 2, w = (ws[i] + ws[i + 1]) / 2;
            int x = (int)Math.Round(c - w / 2), wi = Math.Max(1, (int)Math.Round(w));
            int sy = (int)Math.Round(i * srcH), sh = Math.Max(1, (int)Math.Round((i + 1) * srcH) - sy);
            Blend(x, top, wi, bot - top, picDc, 0, sy, bmp.Width, sh);
            if (e >= 0.02) Blend(x, top, wi, bot - top, inkDc, 0, 0, 1, 1, (int)(215 * e));
        }
        GdiFlush();

        if (R > 0.5f)
        {
            using (var core = new SolidBrush(Color.FromArgb((int)(255 * env), 3, 2, 8))) g.FillEllipse(core, hx - R, hy - R, R * 2, R * 2);
            using (var rim = new Pen(Color.FromArgb((int)(220 * env), 255, 214, 170), 1.6f * s)) g.DrawEllipse(rim, hx - R * 1.06f, hy - R * 1.06f, R * 2.12f, R * 2.12f);
            Disc(g, hx, hy, R, k, env, 0, 180);
        }
        if (!back && k > 0.86)
        {
            double q = (k - 0.86) / 0.14;
            float rr = (float)(18 * s * (1 + 3 * q));
            using var flash = new Pen(Color.FromArgb((int)(200 * (1 - q)), 255, 235, 210), (float)(3 * s * (1 - q) + 0.5));
            g.DrawEllipse(flash, hx - rr, hy - rr * 0.45f, rr * 2, rr * 0.9f);
        }
    }

    void Disc(Graphics g, float hx, float hy, float R, double k, double env, float start, float sweep)
    {
        var st = g.Save();
        g.TranslateTransform(hx, hy); g.RotateTransform(-8);
        var ell = new RectangleF(-R * 2.5f, -R * 0.55f, R * 5, R * 1.1f);
        for (int i = 0; i < 3; i++)
        {
            var c = i == 0 ? Color.FromArgb((int)(200 * env), 255, 170, 90) : i == 1 ? Color.FromArgb((int)(170 * env), 217, 101, 158) : Color.FromArgb((int)(150 * env), 120, 140, 255);
            using var pen = new Pen(c, (3.2f - i) * s) { DashStyle = DashStyle.Custom, DashPattern = new[] { 6f, 2f + i } };
            pen.DashOffset = (float)(k * 40 + i * 3);
            var e2 = RectangleF.Inflate(ell, i * 3 * s, i * s);
            g.DrawArc(pen, e2, start, sweep);
        }
        g.Restore(st);
    }

    protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) { sn?.Dispose(); wrap.Dispose(); } }
}

/// <summary>Open: the new window grows smoothly from a little smaller to its full size while fading in,
/// with a soft shadow under it, like a Mac (the real window stays invisible until the picture lands on it).</summary>
public class ZoomFx : Fx
{
    readonly Snap sn;
    public ZoomFx(Snap snap)
    {
        sn = snap; dur = 250;
        var r = sn.Rect;
        s = DpiScaleAt(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
        area = Rectangle.Intersect(Rectangle.Inflate(r, (int)(30 * s), (int)(30 * s)), Screen.FromRectangle(r).Bounds);
        opacity = 0;
    }

    IntPtr picDc;

    protected override void Draw(Graphics g, double k)
    {
        var r = sn.Rect;
        // a fast start and a long soft landing, with the slightest overshoot
        double e = 1 - Math.Pow(1 - k, 4);
        double sc = 0.84 + 0.16 * e + 0.012 * Math.Sin(Math.PI * Math.Clamp((k - 0.45) / 0.55, 0, 1));
        if (k > 0.93) sc = 1;   // land pixel-exact
        int w = (int)Math.Round(r.Width * sc), h = (int)Math.Round(r.Height * sc);
        float cx = r.Left + r.Width / 2f - area.Left, cy = r.Top + r.Height / 2f - area.Top + (float)(14 * s * (1 - e));
        var dst = new Rectangle((int)(cx - w / 2f), (int)(cy - h / 2f), w, h);
        // shadow round the edge only (never fill under the picture: that's most of the cost on a big window)
        var mon = Screen.FromRectangle(r).Bounds;
        if (r.Width < mon.Width - 8 || r.Height < mon.Height - 8)
        {
            g.SetClip(dst, CombineMode.Exclude);
            for (int i = 3; i >= 1; i--)
            {
                using var sp = Round(RectangleF.Inflate(new RectangleF(dst.X, dst.Y + 6 * s, dst.Width, dst.Height), i * 6 * s, i * 6 * s), (10 + i * 6) * s);
                using var sb = new SolidBrush(Color.FromArgb(18, 0, 0, 0));
                g.FillPath(sb, sp);
            }
            g.ResetClip();
        }
        g.Flush(FlushIntention.Sync);
        // the picture itself is scaled by GDI (many times faster than GDI+ for a full-screen window)
        if (picDc == IntPtr.Zero) picDc = PicDc(sn.Bmp);
        Blend(dst.X, dst.Y, dst.Width, dst.Height, picDc, 0, 0, sn.Bmp.Width, sn.Bmp.Height);
        GdiFlush();
        opacity = (byte)Math.Clamp(255 * Math.Min(1, k / 0.55), 0, 255);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            base.Dispose(disposing);   // stops the drawing thread first
            sn?.Dispose();
            return;
        }
        base.Dispose(disposing);
    }
}

/// <summary>Maximise / restore: a glowing glass outline morphs from the old size to the new one.</summary>
public class MorphFx : Fx
{
    readonly Rectangle a, b;
    public MorphFx(Rectangle from, Rectangle to)
    {
        a = from; b = to; dur = 330;
        s = DpiScaleAt(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2));
        area = Rectangle.Intersect(Rectangle.Inflate(Rectangle.Union(a, b), (int)(40 * s), (int)(40 * s)), Screen.FromRectangle(b).Bounds);
    }

    protected override void Draw(Graphics g, double k)
    {
        double e = EaseOut(k);
        var rr = L(new RectangleF(Lerp(a.Left, b.Left, e), Lerp(a.Top, b.Top, e), Lerp(a.Width, b.Width, e), Lerp(a.Height, b.Height, e)));
        double al = 1 - k * k;
        using (var path = Round(rr, 10 * s))
        using (var fill = new SolidBrush(Color.FromArgb((int)(50 * al), 255, 255, 255)))
            g.FillPath(fill, path);
        GlowFrame(g, rr, 10 * s, al, 0.3 + k * 0.6, 2.4f);
    }
}

/// <summary>Switching windows: two comets of light race round the edge of the window you switched to.</summary>
public class SwitchFx : Fx
{
    readonly Rectangle r;
    public SwitchFx(Rectangle rect)
    {
        r = rect; dur = 520;
        s = DpiScaleAt(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
        area = Rectangle.Intersect(Rectangle.Inflate(r, (int)(36 * s), (int)(36 * s)), Screen.FromRectangle(r).Bounds);
    }

    PointF At(RectangleF q, double p)
    {
        p = ((p % 1) + 1) % 1;
        double L = 2 * (q.Width + q.Height), d = p * L;
        if (d < q.Width) return new PointF(q.Left + (float)d, q.Top); d -= q.Width;
        if (d < q.Height) return new PointF(q.Right, q.Top + (float)d); d -= q.Height;
        if (d < q.Width) return new PointF(q.Right - (float)d, q.Bottom); d -= q.Width;
        return new PointF(q.Left, q.Bottom - (float)d);
    }

    protected override void Draw(Graphics g, double k)
    {
        var q = L(new RectangleF(r.Left, r.Top, r.Width, r.Height));
        double fade = k > 0.7 ? 1 - (k - 0.7) / 0.3 : Math.Min(1, k / 0.08);
        GlowFrame(g, q, 9 * s, 0.55 * Math.Sin(Math.PI * k), k * 0.8, 1.6f);
        double e = EaseOut(k);
        const int seg = 16; const double tail = 0.16;
        for (int c = 0; c < 2; c++)
        {
            double head = (c == 0 ? 0.0 : 0.5) + e * 0.55;
            for (int j = seg - 1; j >= 0; j--)
            {
                double f = j / (double)seg;
                var p1 = At(q, head - f * tail); var p2 = At(q, head - (f + 1.0 / seg) * tail);
                int a = (int)(255 * (1 - f) * fade);
                if (a <= 2) continue;
                var col = WindowFx.GemAt(c * 0.5 + f * 0.6, a);
                using (var glow = new Pen(Color.FromArgb(a / 5, col), (float)(12 * s * (1 - f) + 2)) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(glow, p1, p2);
                using (var pen = new Pen(col, (float)(3.4 * s * (1 - f) + 0.6)) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(pen, p1, p2);
            }
            var hp = At(q, head);
            using var dot = new SolidBrush(Color.FromArgb((int)(240 * fade), 255, 255, 255));
            g.FillEllipse(dot, hp.X - 2.6f * s, hp.Y - 2.6f * s, 5.2f * s, 5.2f * s);
        }
    }
}

// ======================================================================
// Mac-style window buttons
// ======================================================================

/// <summary>Covers the active window's own minimise / maximise / close buttons with round Mac-style ones
/// (red closes, yellow minimises, green zooms). The empty part still drags the window.</summary>
public class CaptionButtons : LayeredWindow
{
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();

    IntPtr target; Rectangle area; Color bg = Color.FromArgb(32, 32, 32); float s = 1;
    int hover = -1, down = -1, ticks; bool inside, active = true, coverFull; int count = 3; bool canMin = true, canMax = true;
    readonly Timer watch = new() { Interval = 400 };
    static readonly HashSet<string> logged = new();

    public CaptionButtons()
    {
        Text = "Stella UI Window Buttons";
        watch.Tick += (_, _) =>
        {
            if (target == IntPtr.Zero) { watch.Stop(); return; }
            if (!IsWindow(target) || IsIconic(target) || !IsWindowVisible(target)) { Away(); return; }
            if (++ticks % 3 == 0 || coverFull) Resample();
            bool act = IsActive();
            if (!Visible) Follow(); else if (act != active) { active = act; Render(); }
        };
        MouseMove += (_, e) => { int h = HitIndex(e.Location); if (!inside || h != hover) { inside = true; hover = h; Render(); } };
        MouseLeave += (_, _) => { inside = false; hover = -1; down = -1; Render(); };
        MouseDown += OnDown;
        MouseUp += OnUp;
        MouseDoubleClick += (_, e) => { if (HitIndex(e.Location) < 0 && target != IntPtr.Zero) PostMessage(target, 0x0112, (IntPtr)(IsZoomed(target) ? 0xF120 : 0xF030), IntPtr.Zero); };
    }

    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000; return cp; } }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21 /*WM_MOUSEACTIVATE*/) { m.Result = (IntPtr)3 /*MA_NOACTIVATE*/; return; }
        base.WndProc(ref m);
    }

    public IntPtr Target => target;
    public void Attach(IntPtr h) { target = h; Follow(); watch.Start(); }
    public void Detach() { target = IntPtr.Zero; watch.Stop(); if (Visible) Hide(); }
    public void Away() { if (Visible) Hide(); }

    /// <summary>The app is in front if its window, or one of its own popups or menus, has the focus.</summary>
    bool IsActive()
    {
        IntPtr f = GetForegroundWindow();
        if (f == target) return true;
        if (f == IntPtr.Zero) return false;
        GetWindowThreadProcessId(f, out uint a); GetWindowThreadProcessId(target, out uint b);
        return a == b;
    }

    public void Follow()
    {
        if (target == IntPtr.Zero || !App.Settings.MacButtons || !IsWindow(target) || IsIconic(target) || !IsWindowVisible(target)) { Away(); return; }
        var a = ButtonArea(target);
        if (a.IsEmpty) { Away(); return; }
        bool moved = a != area;
        area = a;
        active = IsActive();
        if (!IsHandleCreated) CreateHandle();
        if (moved || !Visible || sampledFor != target) Sample();
        Render();
        if (!Visible) Show();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    Rectangle ButtonArea(IntPtr h)
    {
        var vb = WindowFx.Bounds(h);
        if (vb.IsEmpty) return Rectangle.Empty;
        var mon = Screen.FromHandle(h).Bounds;
        long st = Native.GetStyle(h);
        if (App.FullscreenNow && GetForegroundWindow() == h) return Rectangle.Empty;   // Windows says an app is full screen
        // a resizable window exactly the size of the screen isn't maximised (those hang over the edge): it's full screen
        if ((st & WS_THICKFRAME) != 0 && GetWindowRect(h, out var fr) && fr.Left == mon.Left && fr.Top == mon.Top && fr.Right == mon.Right && fr.Bottom == mon.Bottom) return Rectangle.Empty;
        if (vb.Left <= mon.Left && vb.Top <= mon.Top && vb.Right >= mon.Right && vb.Bottom >= mon.Bottom && (st & WS_CAPTION) != WS_CAPTION && (st & 0x01000000 /*WS_MAXIMIZE*/) == 0 && !IsZoomed(h)) return Rectangle.Empty;   // real fullscreen (videos, games, F11), not just maximised
        uint dpi = 0; try { dpi = GetDpiForWindow(h); } catch { }
        s = dpi > 0 ? dpi / 96f : DpiScaleAt(new Point(vb.Right - 40, vb.Top + 10));
        canMin = (st & 0x20000) != 0; canMax = (st & 0x10000) != 0;
        int tol = (int)(3 * s);
        bool coversScreen = vb.Left <= mon.Left + tol && vb.Top <= mon.Top + tol && vb.Right >= mon.Right - tol && vb.Bottom >= mon.Bottom - tol;
        coverFull = coversScreen;
        // first choice: ask the app where its buttons really are
        var found = CaptionFinder.Get(h, vb, IsZoomed(h), s, coversScreen ? 0.35 : 3);   // full-screen apps slide their bar in and out: look often
        if (found.Known && !found.Buttons.IsEmpty)
        {
            var fb = found.Buttons;
            // if the app only told us about some of its buttons (say just Close), widen to all three, same size each
            int expect = canMin || canMax ? 3 : 1;
            if (found.Count < expect && fb.Width < 120 * s)
            {
                int one = Math.Max(fb.Width / Math.Max(1, found.Count), (int)(40 * s));
                fb = Rectangle.FromLTRB(Math.Min(fb.Left, fb.Right - one * expect), fb.Top, fb.Right, fb.Bottom);
            }
            var ua = Rectangle.Intersect(Rectangle.Inflate(fb, (int)Math.Ceiling(2 * s), (int)Math.Ceiling(1 * s)), vb);
            if (vb.Right - ua.Right <= 8 * s) ua = Rectangle.FromLTRB(ua.Left, ua.Top, vb.Right, ua.Bottom);
            if (ua.Top - vb.Top <= 6 * s) ua = Rectangle.FromLTRB(ua.Left, vb.Top, ua.Right, ua.Bottom);
            btnH = ua.Height;
            count = expect == 3 || ua.Width >= 90 * s ? 3 : 1;
            LogArea(h, "asked the app", vb, ua);
            return ua;
        }
        // the app has no visible buttons (or we're still asking) and fills the screen: it's full screen, stay away
        if (coversScreen && !(found.Known && found.Count < 0)) return Rectangle.Empty;
        // this app does tell us about its buttons, and right now it has none showing (a full-screen bar slid away): stay hidden
        if (found.Known && found.EverFound && found.Count == 0) return Rectangle.Empty;
        Rectangle a = Rectangle.Empty; string how = "fallback";
        if (DwmGetWindowAttribute(h, 5 /*DWMWA_CAPTION_BUTTON_BOUNDS*/, out RECT cb, 16) == 0 && cb.Width > 30 * s && cb.Height > 12 * s && cb.Height < 80 * s && GetWindowRect(h, out var wr))
        {
            a = Rectangle.Intersect(new Rectangle(wr.Left + cb.Left, wr.Top + cb.Top, cb.Width, cb.Height), vb);
            how = "dwm";
        }
        if (a.Width < 30 * s || a.Height < 12 * s)
        {
            int n = canMin || canMax ? 3 : 1;
            // apps built on Chrome (Claude, Discord, VS Code, Edge) use taller buttons than Windows' own
            bool chromium = ClassOf(h).StartsWith("Chrome_WidgetWin");
            int bw = (int)Math.Round((chromium ? 50 : 46) * s) * n, bh = (int)Math.Round((chromium ? 44 : IsZoomed(h) ? 30 : 32) * s);
            a = new Rectangle(vb.Right - bw, vb.Top, bw, bh);
            how = "fallback";
        }
        // cover the whole height of the title strip (some apps' own buttons are taller than Windows' standard ones)
        btnH = Math.Max(1, a.Bottom - vb.Top);
        int strip = StripHeight(h, vb, a);
        bool chrome = ClassOf(h).StartsWith("Chrome_WidgetWin");
        int want = strip > 0 ? Math.Min(strip, (int)(50 * s)) : chrome ? (int)(44 * s) : a.Bottom - vb.Top;
        a = Rectangle.FromLTRB(a.Left - (int)(4 * s), vb.Top, vb.Right - (int)(3 * s), Math.Max(a.Bottom, vb.Top + want));
        count = a.Width >= 90 * s ? 3 : 1;
        LogArea(h, how, vb, a);
        return a;
    }

    void LogArea(IntPtr h, string how, Rectangle vb, Rectangle a)
    {
        string cls = ClassOf(h);
        if (logged.Count < 60 && logged.Add(cls + how + IsZoomed(h) + a.Size))
            App.LogLine($"window buttons: {cls} ({how}, {(IsZoomed(h) ? "maximised" : "normal")}) window {vb} buttons {a} dpi {s:0.00}");
    }

    int btnH = 30;
    IntPtr sampledFor;
    /// <summary>How tall the title strip is, found by looking down a column just left of the buttons until the colour changes.</summary>
    int StripHeight(IntPtr h, Rectangle vb, Rectangle a)
    {
        int max = (int)(72 * s);
        int found = -1;
        // look down the window's last pixel column (we leave it uncovered: there the app's own close button is
        // just title-bar colour) and a few columns left of the buttons; the deepest run of title-bar colour wins
        foreach (int x in new[] { vb.Right - (int)(3 * s), a.Left - (int)(8 * s), a.Left - (int)(40 * s) })
        {
            try
            {
                using var col = new Bitmap(1, max, PixelFormat.Format32bppRgb);
                using (var g = Graphics.FromImage(col)) g.CopyFromScreen(x, vb.Top, 0, 0, new Size(1, max));
                var refc = col.GetPixel(0, Math.Min(max - 1, (int)(4 * s)));
                int y = (int)(4 * s);
                for (; y < max; y++)
                {
                    var c = col.GetPixel(0, y);
                    if (Math.Abs(c.R - refc.R) + Math.Abs(c.G - refc.G) + Math.Abs(c.B - refc.B) > 30) break;
                }
                if (y < max) found = Math.Max(found, y);
            }
            catch { }
        }
        return found < 0 ? -1 : Math.Min(found, max);
    }

    /// <summary>Picks up the title bar's colour just left of the buttons, so the cover blends in.</summary>
    void Sample()
    {
        if (target == IntPtr.Zero || area.IsEmpty) return;
        IntPtr dc = GetDC(IntPtr.Zero);
        try
        {
            // a few points just left of the buttons, along the title strip; the colour seen most wins
            var votes = new Dictionary<uint, int>();
            foreach (int dx in new[] { 6, 14, 24 })
                foreach (int dy in new[] { 4, 10, 18 })
                {
                    int x = area.Left - (int)(dx * s), y = area.Top + Math.Min(area.Height - 2, (int)(dy * s));
                    uint c = GetPixel(dc, x, y);
                    if (c == 0xFFFFFFFF) continue;
                    c &= 0xF8F8F8;   // ignore tiny differences
                    votes[c] = votes.TryGetValue(c, out var n) ? n + 1 : 1;
                }
            uint best = 0; int most = 0;
            foreach (var kv in votes) if (kv.Value > most) { most = kv.Value; best = kv.Key; }
            if (most > 0)
            {
                // use the exact pixel nearest the buttons that matches the winning colour
                uint exact = GetPixel(dc, area.Left - (int)(6 * s), area.Top + Math.Min(area.Height - 2, (int)(10 * s)));
                uint c = (exact & 0xF8F8F8) == best ? exact : best;
                bg = Color.FromArgb((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF));
            }
            sampledFor = target;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    public void Resample() { if (target == IntPtr.Zero) return; var a = ButtonArea(target); if (a.IsEmpty) { Away(); return; } if (!Visible || a != area) { Follow(); return; } var old = bg; Sample(); if (old != bg) Render(); }

    RectangleF Circle(int i)
    {
        float d = 12.5f * s, gap = 8 * s;
        float total = count == 3 ? d * 3 + gap * 2 : d;
        float x0 = (area.Width - total) / 2f, cy = area.Height / 2f;
        return new RectangleF(x0 + i * (d + gap), cy - d / 2, d, d);
    }

    int HitIndex(Point p)
    {
        for (int i = 0; i < count; i++)
        {
            var c = Circle(i); c.Inflate(4 * s, area.Height);
            if (c.Contains(p)) return i;
        }
        return -1;
    }

    void Render()
    {
        if (area.Width <= 0 || area.Height <= 0 || !IsHandleCreated) return;
        using var bmp = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Color.FromArgb(255, bg))) g.FillRectangle(b, 0, 0, area.Width, area.Height);
            bool light = bg.GetBrightness() > 0.55f;
            Color[] fill = { Color.FromArgb(255, 95, 87), Color.FromArgb(254, 188, 46), Color.FromArgb(40, 200, 64) };
            Color[] ink = { Color.FromArgb(110, 10, 6), Color.FromArgb(140, 80, 0), Color.FromArgb(0, 95, 10) };
            for (int i = 0; i < count; i++)
            {
                int kind = count == 1 ? 0 : i;
                bool enabled = kind == 0 || (kind == 1 ? canMin : canMax);
                var c = Circle(i);
                var f = enabled && (active || inside) ? fill[kind] : (light ? Color.FromArgb(205, 205, 205) : Color.FromArgb(85, 85, 90));
                if (down == i) f = ControlPaint.Dark(f, 0.15f);
                using (var b = new SolidBrush(f)) g.FillEllipse(b, c);
                using (var p = new Pen(Color.FromArgb(light ? 45 : 70, 0, 0, 0), 0.8f * s)) g.DrawEllipse(p, c);
                if (inside && hover >= 0 && enabled)
                {
                    using var pen = new Pen(ink[kind], 1.35f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    float m = c.Width * 0.3f, cx = c.X + c.Width / 2, cy = c.Y + c.Height / 2;
                    if (kind == 0) { g.DrawLine(pen, c.X + m, c.Y + m, c.Right - m, c.Bottom - m); g.DrawLine(pen, c.Right - m, c.Y + m, c.X + m, c.Bottom - m); }
                    else if (kind == 1) g.DrawLine(pen, c.X + m * 0.85f, cy, c.Right - m * 0.85f, cy);
                    else
                    {
                        using var ib = new SolidBrush(ink[kind]);
                        float q = c.Width * 0.27f;
                        g.FillPolygon(ib, new[] { new PointF(cx - q, cy - q), new PointF(cx + q * 0.45f, cy - q), new PointF(cx - q, cy + q * 0.45f) });
                        g.FillPolygon(ib, new[] { new PointF(cx + q, cy + q), new PointF(cx - q * 0.45f, cy + q), new PointF(cx + q, cy - q * 0.45f) });
                    }
                }
            }
        }
        SetBitmap(bmp, area.Location);
    }

    void OnDown(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || target == IntPtr.Zero) return;
        down = HitIndex(e.Location);
        if (down >= 0) { Render(); return; }
        // empty part: behave like the title bar and drag the window
        ReleaseCapture();
        var p = Cursor.Position;
        PostMessage(target, 0xA1 /*WM_NCLBUTTONDOWN*/, (IntPtr)2 /*HTCAPTION*/, (IntPtr)((p.Y << 16) | (p.X & 0xFFFF)));
    }

    void OnUp(object sender, MouseEventArgs e)
    {
        int was = down; down = -1;
        if (was < 0 || target == IntPtr.Zero) { Render(); return; }
        if (HitIndex(e.Location) != was) { Render(); return; }
        var h = target;
        int kind = count == 1 ? 0 : was;
        if (kind == 1 && !canMin || kind == 2 && !canMax) { Render(); return; }
        if (kind != 2 && WindowFx.Effects) WindowFx.Capture(h, true);   // a fresh picture for the animation
        switch (kind)
        {
            case 0: PostMessage(h, 0x0112, (IntPtr)0xF060 /*SC_CLOSE*/, IntPtr.Zero); break;
            case 1: PostMessage(h, 0x0112, (IntPtr)0xF020 /*SC_MINIMIZE*/, IntPtr.Zero); break;
            case 2: PostMessage(h, 0x0112, (IntPtr)(IsZoomed(h) ? 0xF120 /*SC_RESTORE*/ : 0xF030 /*SC_MAXIMIZE*/), IntPtr.Zero); break;
        }
        hover = -1; inside = false;
        Render();
    }

    protected override void Dispose(bool disposing) { if (disposing) watch.Dispose(); base.Dispose(disposing); }
}
