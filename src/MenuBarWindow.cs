using System.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>A thin translucent bar across the top of the main screen: Stella menu,
/// the name of the app you're using, weather, battery and the clock.</summary>
public class MenuBarWindow : LayeredWindow
{
    readonly Timer timer = new() { Interval = 500 };
    float s; int height;
    string activeApp = "Desktop";
    string lastDrawKey = "";
    bool hiddenForFullscreen;
    RectangleF logoRect, appRect, weatherRect, clockRect, islandRect;
    int appBarRegisteredHeight;
    Bitmap islandArt; string islandArtFor; double anim;
    readonly Dictionary<uint, string> appNames = new();
    // auto-hide: the bar slides away while an app window reaches the top of the screen
    readonly Timer slideTimer = new() { Interval = 15 };
    bool barShown = true, covered, fullscreenFg, menuOpen;
    DateTime edgeSince = DateTime.MaxValue, lastWanted = DateTime.Now, coverAt, slideStart;
    int slideFrom, slideTo;
    IntPtr targetApp; int hotBtn = -1;
    RectangleF closeRect, minRect, maxRect;

    public void ClearStaleFullscreen() { if (hiddenForFullscreen) { hiddenForFullscreen = false; if (App.Settings.MenuBar) Show(); } }

    public MenuBarWindow()
    {
        Text = "Stella UI Menu Bar";
        AppBarEdge = ABE_TOP;
        timer.Tick += (_, _) =>
        {
            UpdateActiveApp();
            bool playing = App.Settings.Island && !App.Settings.Notch && Theme.Current.Animations && App.Media.Current?.playing == true;
            timer.Interval = playing ? 120 : 1000;
            if (playing) anim += 0.12;
            Render(playing);
        };
        App.Media.Changed += () => Render(true);
        Theme.Changed += () => Render(true);
        MouseUp += OnMouseUp;
        MouseMove += (_, e) =>
        {
            int h = closeRect.Contains(e.Location) ? 0 : minRect.Contains(e.Location) ? 1 : maxRect.Contains(e.Location) ? 2 : -1;
            if (h != hotBtn) { hotBtn = h; Render(true); }
        };
        MouseLeave += (_, _) => { if (hotBtn != -1) { hotBtn = -1; Render(true); } };
        FullscreenAppChanged += full => { hiddenForFullscreen = full; if (full) Hide(); else if (App.Settings.MenuBar) Show(); };
        App.Weather.Updated += _ => Render(true);
        slideTimer.Tick += (_, _) =>
        {
            double k = Math.Min(1, (DateTime.Now - slideStart).TotalMilliseconds / 150.0), e = 1 - Math.Pow(1 - k, 3);
            Top = slideFrom + (int)((slideTo - slideFrom) * e);
            if (k >= 1) slideTimer.Stop();
        };
    }

    int ScreenTop => Screen.PrimaryScreen.Bounds.Top;
    bool AutoHide => App.Settings.BarAutoHide;

    /// <summary>Called every 80 ms with the mouse position: shows the bar on the desktop, when you touch the
    /// top edge, or while you use it; slides it away when an app window reaches the top of the screen.</summary>
    public void AutoHideTick(Point cursor)
    {
        if (!IsHandleCreated || !Visible) return;
        var now = DateTime.Now;
        var b = Screen.PrimaryScreen.Bounds;
        bool want = true;
        if (AutoHide)
        {
            if ((now - coverAt).TotalMilliseconds > 250) { coverAt = now; covered = ForegroundCoversTop(b, out fullscreenFg); }
            bool atEdge = cursor.Y <= b.Top + 1 && cursor.X >= b.Left && cursor.X < b.Right && !fullscreenFg;
            if (!atEdge) edgeSince = DateTime.MaxValue; else if (edgeSince == DateTime.MaxValue) edgeSince = now;
            bool dwell = atEdge && (now - edgeSince).TotalMilliseconds >= 250;
            bool overBar = barShown && b.Contains(cursor) && cursor.Y < b.Top + height + 6 * s;
            want = !covered || dwell || overBar || menuOpen || App.CenterOpen || (now - App.CenterAskedAt).TotalMilliseconds < 1500;
        }
        if (want) { lastWanted = now; if (!barShown) Slide(true); }
        else if (barShown && (now - lastWanted).TotalMilliseconds > 450) Slide(false);
    }

    void Slide(bool show)
    {
        barShown = show;
        int target = show ? ScreenTop : ScreenTop - height - 2;
        if (show) Render(true);
        if (!Theme.Current.Animations) { slideTimer.Stop(); Top = target; return; }
        slideFrom = Top; slideTo = target; slideStart = DateTime.Now; slideTimer.Start();
    }

    bool ForegroundCoversTop(Rectangle b, out bool fullscreen)
    {
        fullscreen = false;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return covered;   // our own panel or drawer: keep things as they are
        string cls = ClassOf(fg);
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
        if (!IsWindowVisible(fg) || IsIconic(fg) || !GetWindowRect(fg, out var r)) return false;
        fullscreen = r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom && (Native.GetStyle(fg) & WS_CAPTION) != WS_CAPTION;
        return r.Top < b.Top + height && r.Bottom > b.Top && r.Right > b.Left && r.Left < b.Right;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Relayout();
        timer.Start();
    }

    public void Relayout()
    {
        var b = Screen.PrimaryScreen.Bounds;
        s = DpiScaleAt(new Point(b.Left + 10, b.Top + 10));
        height = (int)Math.Round(Math.Clamp(Theme.Current.BarHeight, 22, 48) * s);
        if (appBarRegisteredHeight != height && Visible && !AutoHide) { UnregisterAppBar(); RegisterAppBar(); }
        appBarRegisteredHeight = height;
        Bounds = new Rectangle(b.Left, barShown ? b.Top : b.Top - height - 2, b.Width, height);
        AppBarThickness = height;
        Taskbar.TopReserve = App.Settings.MenuBar && !AutoHide ? height : 0;
        Render(true);
    }

    void UpdateActiveApp()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return;
        string cls = ClassOf(fg);
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") { activeApp = "Desktop"; targetApp = IntPtr.Zero; return; }
        targetApp = fg;
        if (cls == "CabinetWClass") { activeApp = "File Explorer"; return; }
        if (!appNames.TryGetValue(pid, out var name))
        {
            name = null;
            try
            {
                var p = Process.GetProcessById((int)pid);
                try { name = p.MainModule?.FileVersionInfo.FileDescription; } catch { }
                if (string.IsNullOrWhiteSpace(name)) name = p.ProcessName;
                if (p.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) name = TitleOf(fg);
            }
            catch { }
            name = string.IsNullOrWhiteSpace(name) ? TitleOf(fg) : name.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (name.Length > 40) name = name[..40] + "…";
            if (appNames.Count > 200) appNames.Clear();
            appNames[pid] = name;
        }
        activeApp = name;
    }

    void Render(bool force)
    {
        if (!IsHandleCreated || !Visible && !force) return;
        var t = Theme.Current;
        var now = DateTime.Now;
        var w = App.Weather.Current;
        var power = SystemInformation.PowerStatus;
        bool hasBattery = power.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery && power.BatteryChargeStatus != BatteryChargeStatus.Unknown;
        string clock; try { clock = now.ToString(t.ClockFormat); } catch { clock = now.ToString("ddd d MMM   h:mm tt"); }
        string temp = w == null ? "" : $"{WeatherInfo.R(w.temp)}°";
        string key = $"{clock}|{temp}|{w?.code}|{activeApp}|{(hasBattery ? (int)(power.BatteryLifePercent * 100) : -1)}|{power.PowerLineStatus}|{Width}|{covered}";
        if (!force && key == lastDrawKey) return;
        lastDrawKey = key;

        int W = Width, H = height;
        logoRect = appRect = weatherRect = clockRect = islandRect = RectangleF.Empty;
        using var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var bc = t.BarColor;
            bool glass = Look.DrawGlass(g, new RectangleF(0, 0, W, H), new Rectangle(Left, ScreenTop, W, H));
            using (var bg = new SolidBrush(glass ? bc : Color.FromArgb(Math.Max((int)bc.A, 200), bc))) g.FillRectangle(bg, 0, 0, W, H);
            using (var line = new Pen(t.Ink(t.IsLight ? 22 : 36), 1)) g.DrawLine(line, 0, H - 1, W, H - 1);
            closeRect = minRect = maxRect = RectangleF.Empty;

            using var font = t.MakeFont(t.FontSize * s);
            using var bold = t.MakeFont(t.FontSize * s, FontStyle.Bold);
            using var fg = new SolidBrush(t.TextColor);
            float cy = H / 2f, gap = 16 * s;

            // measure (width) and draw (at x) each module
            float Module(string name, float x, bool draw)
            {
                switch (name)
                {
                    case "logo":
                        if (draw) { logoRect = new RectangleF(x - 6 * s, 0, 28 * s, H); DrawStar(g, x + 8 * s, cy, 8.5f * s); }
                        return 18 * s;
                    case "app":
                    {
                        var sz = g.MeasureString(activeApp, bold);
                        if (draw) { appRect = new RectangleF(x - 6 * s, 0, sz.Width + 12 * s, H); g.DrawString(activeApp, bold, fg, x, cy - sz.Height / 2); }
                        return sz.Width;
                    }
                    case "clock":
                    {
                        var sz = g.MeasureString(clock, font);
                        if (draw) { clockRect = new RectangleF(x - 6 * s, 0, sz.Width + 12 * s, H); g.DrawString(clock, font, fg, x, cy - sz.Height / 2); }
                        return sz.Width;
                    }
                    case "battery":
                    {
                        if (!hasBattery) return -1;
                        int pct = (int)WeatherInfo.R(power.BatteryLifePercent * 100);
                        string ps = pct + "%";
                        var pss = g.MeasureString(ps, font);
                        float bw = 24 * s, bh = 11.5f * s, total = pss.Width + 4 * s + bw + 3 * s;
                        if (draw)
                        {
                            g.DrawString(ps, font, fg, x, cy - pss.Height / 2);
                            var br = new RectangleF(x + pss.Width + 4 * s, cy - bh / 2, bw, bh);
                            var tc = t.TextColor;
                            using (var bp = new Pen(Color.FromArgb(200, tc), Math.Max(1, s)))
                            using (var path = RoundRect(br, 3 * s)) g.DrawPath(bp, path);
                            using (var nub = new SolidBrush(Color.FromArgb(200, tc))) g.FillRectangle(nub, br.Right + 1, cy - 2.5f * s, 2 * s, 5 * s);
                            var fill = new RectangleF(br.X + 2 * s, br.Y + 2 * s, (br.Width - 4 * s) * Math.Clamp(pct / 100f, 0.05f, 1), br.Height - 4 * s);
                            var fc = power.PowerLineStatus == PowerLineStatus.Online ? Color.FromArgb(240, 120, 220, 140) : pct <= 20 ? Color.FromArgb(240, 255, 90, 80) : Color.FromArgb(235, tc);
                            using (var fb = new SolidBrush(fc)) using (var fp = RoundRect(fill, 1.5f * s)) g.FillPath(fb, fp);
                        }
                        return total;
                    }
                    case "weather":
                    {
                        if (w == null) return -1;
                        var ts = g.MeasureString(temp, font);
                        float iconSize = 18 * s, total = iconSize + 5 * s + ts.Width;
                        if (draw)
                        {
                            DrawWeatherGlyph(g, w.Category, w.isDay, new RectangleF(x, cy - iconSize / 2, iconSize, iconSize));
                            g.DrawString(temp, font, fg, x + iconSize + 5 * s, cy - ts.Height / 2);
                            weatherRect = new RectangleF(x - 6 * s, 0, total + 12 * s, H);
                        }
                        return total;
                    }
                }
                return -1;
            }

            float lx = 14 * s;
            bool controls = AutoHide && covered && targetApp != IntPtr.Zero && IsWindow(targetApp);
            foreach (var name in t.BarLeft ?? new string[0])
            {
                float mw = Module(name, lx, true); if (mw >= 0) lx += mw + gap;
                if (name == "logo" && controls) { lx = DrawWindowButtons(g, lx, cy); controls = false; }
            }
            if (controls) lx = DrawWindowButtons(g, lx, cy);
            float rx = W - 14 * s;
            foreach (var name in (t.BarRight ?? new string[0]).Reverse())
            {
                float mw = Module(name, 0, false);
                if (mw < 0) continue;
                rx -= mw; Module(name, rx, true); rx -= gap + 2 * s;
            }
            bool island = App.Settings.Island && !App.Settings.Notch && (t.BarCenter ?? new string[0]).Contains("island");
            if (island) DrawIsland(g, W, H, lx, rx);
        }
        SetBitmap(bmp, Location);
    }

    /// <summary>Close, minimise and maximise for the app under the bar (shown when the bar slides in over an app).
    /// Plain one-colour outline buttons; filled when you point at them.</summary>
    float DrawWindowButtons(Graphics g, float x, float cy)
    {
        var t = Theme.Current;
        float d = 15 * s, gp = 8 * s;
        Point mp = PointToClient(Cursor.Position);
        (string icon, RectangleF r)[] btns =
        {
            (Icons.Close, new RectangleF(x, cy - d / 2, d, d)),
            (Icons.Min, new RectangleF(x + d + gp, cy - d / 2, d, d)),
            (Icons.Max, new RectangleF(x + (d + gp) * 2, cy - d / 2, d, d)),
        };
        closeRect = btns[0].r; minRect = btns[1].r; maxRect = btns[2].r;
        foreach (var (icon, r) in btns)
        {
            bool hot = RectangleF.Inflate(r, 3 * s, 3 * s).Contains(mp);
            using (var b = new SolidBrush(hot ? (icon == Icons.Close ? Color.FromArgb(235, 232, 72, 72) : t.AccentColor) : t.Ink(t.IsLight ? 18 : 30))) g.FillEllipse(b, r);
            using (var p = new Pen(t.Ink(t.IsLight ? 70 : 90), 1)) g.DrawEllipse(p, r);
            Icons.Draw(g, icon, RectangleF.Inflate(r, -3.4f * s, -3.4f * s), hot ? Color.White : Color.FromArgb(210, t.TextColor));
        }
        return x + (d + gp) * 3 + 8 * s;
    }

    /// <summary>The glass island in the middle of the bar: what's playing, with bars in the album's colour,
    /// or a small resting pill. Clicking it opens Stella Center.</summary>
    void DrawIsland(Graphics g, int W, int H, float leftLimit, float rightLimit)
    {
        var m = App.Media.Current;
        float ih = H - 6 * s;
        float iw = m == null ? 120 * s : 300 * s;
        float room = Math.Min(W / 2f - leftLimit, rightLimit - W / 2f) * 2 - 20 * s;
        if (room < 90 * s) { islandRect = RectangleF.Empty; return; }
        iw = Math.Min(iw, room);
        var r = new RectangleF((W - iw) / 2f, (H - ih) / 2f, iw, ih);
        islandRect = r;
        var col = Color.FromArgb(255, 150, 175, 255);
        if (m?.accent is string acc) { var p = acc.Split(','); if (p.Length == 3 && int.TryParse(p[0], out var cr) && int.TryParse(p[1], out var cg) && int.TryParse(p[2], out var cb)) col = Color.FromArgb(255, cr, cg, cb); }
        using (var path = RoundRect(r, ih / 2f))
        {
            using (var b = new SolidBrush(Color.FromArgb(235, 8, 9, 13))) g.FillPath(b, path);
            using (var glow = new LinearGradientBrush(r, Color.FromArgb(m?.playing == true ? 70 : 26, col), Color.FromArgb(0, col), LinearGradientMode.Horizontal)) g.FillPath(glow, path);
            using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255), 1)) g.DrawPath(pen, path);
        }
        if (m == null)
        {
            // resting: three soft dots
            using var b = new SolidBrush(Color.FromArgb(150, 255, 255, 255));
            for (int i = -1; i <= 1; i++) g.FillEllipse(b, r.X + r.Width / 2 + i * 9 * s - 2.2f * s, r.Y + r.Height / 2 - 2.2f * s, 4.4f * s, 4.4f * s);
            return;
        }
        if (islandArtFor != m.art)
        {
            islandArtFor = m.art; islandArt?.Dispose(); islandArt = null;
            try { if (m.art != null) islandArt = new Bitmap(new System.IO.MemoryStream(Convert.FromBase64String(m.art[(m.art.IndexOf(',') + 1)..]))); } catch { }
        }
        float pad = 3 * s, a = ih - pad * 2;
        var ar = new RectangleF(r.X + pad + 2 * s, r.Y + pad, a, a);
        if (islandArt != null)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            using var clip = RoundRect(ar, a / 2f);
            var st = g.Save(); g.SetClip(clip); g.DrawImage(islandArt, ar); g.Restore(st);
        }
        else using (var b = new SolidBrush(Color.FromArgb(200, col))) g.FillEllipse(b, ar);

        float barsW = 22 * s, tx = ar.Right + 8 * s, tw = r.Right - tx - barsW - 16 * s;
        using var f = UiFont(12f * s);
        using var w1 = new SolidBrush(Color.FromArgb(240, 255, 255, 255));
        var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        string label = string.IsNullOrEmpty(m.artist) ? m.title : $"{m.title}  ·  {m.artist}";
        if (tw > 20 * s) g.DrawString(label, f, w1, new RectangleF(tx, r.Y, tw, r.Height), sf);

        using var bb = new SolidBrush(col);
        float bx = r.Right - barsW - 10 * s, bw = 2.8f * s;
        for (int i = 0; i < 4; i++)
        {
            double hgt = m.playing ? 0.3 + 0.7 * Math.Abs(Math.Sin(anim * (5 + i * 1.7) + i)) : 0.22;
            float bh = (float)(14 * s * hgt);
            using var p = RoundRect(new RectangleF(bx + i * (bw + 2.6f * s), r.Y + r.Height / 2 - bh / 2, bw, bh), bw / 2);
            g.FillPath(bb, p);
        }
    }

    /// <summary>Stella UI's mark: a four-pointed star with a small one beside it.</summary>
    void DrawStar(Graphics g, float cx, float cy, float r)
    {
        PointF[] Star(float x, float y, float R, float rr)
        {
            var pts = new PointF[8];
            for (int i = 0; i < 8; i++) { double a = -Math.PI / 2 + i * Math.PI / 4; float d = i % 2 == 0 ? R : rr; pts[i] = new PointF(x + (float)Math.Cos(a) * d, y + (float)Math.Sin(a) * d); }
            return pts;
        }
        using var b = new SolidBrush(Theme.Current.TextColor);
        g.FillPolygon(b, Star(cx - 1 * s, cy + 1 * s, r, r * 0.24f));
        g.FillPolygon(b, Star(cx + r * 0.85f, cy - r * 0.7f, r * 0.33f, r * 0.09f));
    }

    void DrawSnowflake(Graphics g, float cx, float cy, float r)
    {
        using var pen = new Pen(Color.FromArgb(245, 255, 255, 255), 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        for (int i = 0; i < 6; i++)
        {
            double a = Math.PI / 3 * i - Math.PI / 2;
            float ex = cx + (float)Math.Cos(a) * r, ey = cy + (float)Math.Sin(a) * r;
            g.DrawLine(pen, cx, cy, ex, ey);
            float mx = cx + (float)Math.Cos(a) * r * .6f, my = cy + (float)Math.Sin(a) * r * .6f;
            foreach (var side in new[] { -0.75, 0.75 })
                g.DrawLine(pen, mx, my, mx + (float)Math.Cos(a + side) * r * .38f, my + (float)Math.Sin(a + side) * r * .38f);
        }
    }

    public static void DrawWeatherGlyph(Graphics g, string cat, bool day, RectangleF r)
    {
        float u = r.Width / 20f;
        var sun = Color.FromArgb(255, 255, 210, 100);
        void Sun(float cx, float cy, float rad)
        {
            using var b = new SolidBrush(sun); g.FillEllipse(b, cx - rad, cy - rad, rad * 2, rad * 2);
            using var p = new Pen(sun, 1.4f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            for (int i = 0; i < 8; i++) { double a = Math.PI / 4 * i; g.DrawLine(p, cx + (float)Math.Cos(a) * rad * 1.45f, cy + (float)Math.Sin(a) * rad * 1.45f, cx + (float)Math.Cos(a) * rad * 1.95f, cy + (float)Math.Sin(a) * rad * 1.95f); }
        }
        void Moon(float cx, float cy, float rad)
        {
            using var path = new GraphicsPath(); path.AddEllipse(cx - rad, cy - rad, rad * 2, rad * 2);
            using var cut = new GraphicsPath(); cut.AddEllipse(cx - rad * .35f, cy - rad * 1.35f, rad * 2, rad * 2);
            using var region = new Region(path); region.Exclude(cut);
            using var b = new SolidBrush(Color.FromArgb(255, 235, 238, 255)); g.FillRegion(b, region);
        }
        void Cloud(float ox, float oy, Color c)
        {
            using var b = new SolidBrush(c);
            g.FillEllipse(b, r.X + (3 + ox) * u, r.Y + (8 + oy) * u, 8 * u, 7 * u);
            g.FillEllipse(b, r.X + (7 + ox) * u, r.Y + (4 + oy) * u, 9 * u, 9 * u);
            g.FillEllipse(b, r.X + (11 + ox) * u, r.Y + (8 + oy) * u, 7 * u, 7 * u);
            g.FillRectangle(b, r.X + (6 + ox) * u, r.Y + (10 + oy) * u, 9 * u, 5 * u);
        }
        var white = Color.FromArgb(245, 255, 255, 255);
        switch (cat)
        {
            case "clear": if (day) Sun(r.X + 10 * u, r.Y + 10 * u, 4.2f * u); else Moon(r.X + 10 * u, r.Y + 10 * u, 6.5f * u); break;
            case "partly": if (day) Sun(r.X + 7 * u, r.Y + 7 * u, 3.2f * u); else Moon(r.X + 7 * u, r.Y + 7 * u, 4.5f * u); Cloud(1, 2, white); break;
            case "fog":
                using (var p = new Pen(white, 1.6f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    for (int i = 0; i < 3; i++) g.DrawLine(p, r.X + (3 + i % 2 * 2) * u, r.Y + (6 + i * 4) * u, r.X + (16 + i % 2 * 2) * u, r.Y + (6 + i * 4) * u);
                break;
            case "rain":
                Cloud(0, -2, white);
                using (var p = new Pen(Color.FromArgb(255, 140, 205, 255), 1.5f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    for (int i = 0; i < 3; i++) g.DrawLine(p, r.X + (6 + i * 4) * u, r.Y + 15 * u, r.X + (5 + i * 4) * u, r.Y + 18.5f * u);
                break;
            case "snow":
                Cloud(0, -2, white);
                using (var b = new SolidBrush(white)) for (int i = 0; i < 3; i++) g.FillEllipse(b, r.X + (5 + i * 4) * u, r.Y + (15.5f + (i % 2)) * u, 2.2f * u, 2.2f * u);
                break;
            case "thunder":
                Cloud(0, -3, Color.FromArgb(240, 215, 222, 235));
                using (var b = new SolidBrush(sun))
                    g.FillPolygon(b, new[] { new PointF(r.X + 10 * u, r.Y + 11 * u), new PointF(r.X + 7 * u, r.Y + 16 * u), new PointF(r.X + 9.5f * u, r.Y + 16 * u), new PointF(r.X + 8.5f * u, r.Y + 20 * u), new PointF(r.X + 13 * u, r.Y + 14 * u), new PointF(r.X + 10.5f * u, r.Y + 14 * u), new PointF(r.X + 12 * u, r.Y + 11 * u) });
                break;
            default: Cloud(0, 0, white); break;
        }
    }

    void OnMouseUp(object sender, MouseEventArgs e)
    {
        var p = new PointF(e.X, e.Y);
        RectangleF Pad(RectangleF r) => RectangleF.Inflate(r, 4 * s, 6 * s);
        if (!closeRect.IsEmpty && targetApp != IntPtr.Zero)
        {
            uint cmd = Pad(closeRect).Contains(p) ? 0xF060u /*SC_CLOSE*/ : Pad(minRect).Contains(p) ? 0xF020u /*SC_MINIMIZE*/
                : Pad(maxRect).Contains(p) ? (IsZoomed(targetApp) ? 0xF120u /*SC_RESTORE*/ : 0xF030u /*SC_MAXIMIZE*/) : 0;
            if (cmd != 0) { PostMessage(targetApp, 0x0112 /*WM_SYSCOMMAND*/, (IntPtr)cmd, IntPtr.Zero); coverAt = DateTime.MinValue; return; }
        }
        SetForegroundWindow(Handle);
        void ShowMenu(ContextMenuStrip m, float x) { menuOpen = true; m.Closed += (_, _) => menuOpen = false; m.Show(this, new Point((int)x, height)); }
        if (logoRect.Contains(p) || appRect.Contains(p))
            ShowMenu(MenuBuilder.BuildMainMenu(), logoRect.X);
        else if (!weatherRect.IsEmpty && weatherRect.Contains(p))
            ShowMenu(MenuBuilder.BuildWeatherMenu(), weatherRect.X);
        else if (clockRect.Contains(p))
            App.ToggleCenter();
        else if (!islandRect.IsEmpty && islandRect.Contains(p))
        {
            if (e.Button == MouseButtons.Right && App.Media.Current != null) App.Media.Command("toggle");
            else App.ToggleCenter(App.Media.Current != null ? "media" : "home");
        }
    }

    static void Launch(string uri) { try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { } }

    public void ShowBar()
    {
        if (!IsHandleCreated) CreateHandle();
        if (!hiddenForFullscreen) Show();
        if (AutoHide) { UnregisterAppBar(); Taskbar.TopReserve = 0; }
        else { RegisterAppBar(); Taskbar.TopReserve = height; if (!barShown) Slide(true); }
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Render(true);
    }

    public void HideBar() { UnregisterAppBar(); Hide(); Taskbar.TopReserve = 0; }

    protected override void Dispose(bool disposing) { if (disposing) { timer.Dispose(); slideTimer.Dispose(); islandArt?.Dispose(); } base.Dispose(disposing); }
}
