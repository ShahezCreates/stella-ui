using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>"hello", written across the screen when Stella UI starts, then fading away.</summary>
public class HelloWindow : LayeredWindow
{
    readonly Timer timer = new() { Interval = 33 };
    readonly DateTime start = DateTime.Now;
    float s = 1;
    GraphicsPath word; RectangleF wordBounds;

    public HelloWindow()
    {
        Text = "Stella UI Hello";
        timer.Tick += (_, _) => Frame();
    }

    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x20 /*click-through*/ | 0x08000000; return cp; } }

    public void Play()
    {
        var b = Screen.PrimaryScreen.Bounds;
        s = DpiScaleAt(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2));
        int w = (int)(820 * s), h = (int)(320 * s);
        Bounds = new Rectangle(b.Left + (b.Width - w) / 2, b.Top + (b.Height - h) / 2 - (int)(30 * s), w, h);
        word = new GraphicsPath();
        FontFamily fam = null;
        foreach (var n in new[] { "Segoe Script", "Ink Free", "Segoe Print", "Segoe UI Light" })
            try { fam = new FontFamily(n); break; } catch { }
        fam ??= FontFamily.GenericSansSerif;
        word.AddString("hello", fam, (int)FontStyle.Regular, 170 * s, new PointF(0, 0), StringFormat.GenericTypographic);
        wordBounds = word.GetBounds();
        using (var m = new Matrix()) { m.Translate((w - wordBounds.Width) / 2 - wordBounds.X, (h - wordBounds.Height) / 2 - wordBounds.Y); word.Transform(m); }
        wordBounds = word.GetBounds();
        if (!IsHandleCreated) CreateHandle();
        Show();
        Frame();
        timer.Start();
    }

    void Frame()
    {
        double t = (DateTime.Now - start).TotalSeconds;
        const double write = 1.7, hold = 0.7, fade = 0.6;
        if (t > write + hold + fade) { timer.Stop(); Close(); return; }
        double reveal = Math.Clamp(t / write, 0, 1);
        reveal = 1 - Math.Pow(1 - reveal, 2);
        double alpha = t < write + hold ? 1 : 1 - (t - write - hold) / fade;
        double fill = Math.Clamp((t - write * 0.75) / 0.5, 0, 1);
        var accent = Theme.Current.AccentColor;
        using var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = wordBounds.X + (float)(wordBounds.Width * reveal) + 6 * s;
            g.SetClip(new RectangleF(0, 0, x, Height));
            int a = (int)(255 * alpha);
            for (int i = 5; i >= 1; i--)   // soft glow in the accent colour
                using (var glow = new Pen(Color.FromArgb((int)(a * 0.07), accent), (3 + i * 4) * s) { LineJoin = LineJoin.Round })
                    g.DrawPath(glow, word);
            using (var shadow = new Pen(Color.FromArgb((int)(a * 0.35), 0, 0, 0), 4 * s)) { g.TranslateTransform(2 * s, 3 * s); g.DrawPath(shadow, word); g.ResetTransform(); }
            using (var b = new SolidBrush(Color.FromArgb((int)(a * fill), 255, 255, 255))) g.FillPath(b, word);
            using (var pen = new Pen(Color.FromArgb(a, 255, 255, 255), 2.6f * s) { LineJoin = LineJoin.Round }) g.DrawPath(pen, word);
            // the "pen tip" travelling along
            if (reveal < 1) using (var tip = new SolidBrush(Color.FromArgb(a, Color.White))) g.FillEllipse(tip, x - 10 * s, wordBounds.Bottom - (float)(wordBounds.Height * (0.35 + 0.3 * Math.Sin(t * 9))) - 5 * s, 8 * s, 8 * s);
        }
        SetBitmap(bmp, Location);
    }

    protected override void OnFormClosing(FormClosingEventArgs e) { timer.Stop(); UnregisterAppBar(); }
    protected override void Dispose(bool disposing) { if (disposing) { timer.Dispose(); word?.Dispose(); } base.Dispose(disposing); }
}

/// <summary>The notch: a small black shape hanging from the middle of the top edge. It shows what's playing
/// (cover and bars that move with the real sound), grows when you point at it, and double-click gives it eyes.</summary>
public class NotchWindow : LayeredWindow
{
    readonly Timer timer = new() { Interval = 1000 };
    readonly List<(RectangleF r, Action a)> hits = new();
    float s = 1; int W, H;
    float openK, level; bool hovering; DateTime hoverSince = DateTime.MaxValue, nextBlink = DateTime.Now.AddSeconds(3), blinkUntil;
    Bitmap art; string artFor;
    string lastKey = "";
    bool hiddenForFullscreen, musicMode;
    // slides up out of the way when an app reaches the top of the screen (so it never covers tabs)
    bool covered, tucked; DateTime coverAt, edgeSince = DateTime.MaxValue, lastWanted = DateTime.Now; int topY;
    DateTime lastClick; Timer clickTimer;

    public NotchWindow()
    {
        Text = "Stella UI Notch";
        timer.Tick += (_, _) => Tick();
        MouseUp += OnUp;
        App.Media.Changed += () => Render(true);
        Theme.Changed += () => { Place(); Render(true); };
        clickTimer = new Timer { Interval = SystemInformation.DoubleClickTime };
        clickTimer.Tick += (_, _) => { clickTimer.Stop(); SingleClick(); };
    }

    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 /*no activate*/; return cp; } }

    public void Start()
    {
        if (!IsHandleCreated) CreateHandle();
        Place();
        if (App.Settings.Notch) Show();
        timer.Start();
        Render(true);
    }

    void Place()
    {
        var b = Screen.PrimaryScreen.Bounds;
        s = DpiScaleAt(new Point(b.Left + b.Width / 2, b.Top + 5));
        W = (int)(470 * s); H = (int)(158 * s);
        topY = b.Top;
        Bounds = new Rectangle(b.Left + (b.Width - W) / 2, tucked ? b.Top - (int)(40 * s) : b.Top, W, H);
    }

    bool AppCoversTop()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return covered;
        string cls = ClassOf(fg);
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
        if (!IsWindowVisible(fg) || IsIconic(fg) || !GetWindowRect(fg, out var r)) return false;
        if (!IsBrowser(pid)) return false;   // only browsers keep their tabs up there; every other app keeps the notch
        float notchL = Left + (W - 300 * s) / 2, notchR = notchL + 300 * s;
        return r.Top < topY + 34 * s && r.Bottom > topY + 34 * s && r.Right > notchL && r.Left < notchR;
    }

    static readonly Dictionary<uint, bool> browserPid = new();
    static readonly HashSet<string> browsers = new(StringComparer.OrdinalIgnoreCase)
    { "msedge", "chrome", "firefox", "brave", "opera", "opera_gx", "vivaldi", "arc", "iexplore", "browser", "zen", "floorp", "librewolf", "waterfox", "thorium", "chromium", "yandex", "comet", "dia" };
    static bool IsBrowser(uint pid)
    {
        if (browserPid.TryGetValue(pid, out bool b)) return b;
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); b = browsers.Contains(p.ProcessName); } catch { b = false; }
        if (browserPid.Count > 300) browserPid.Clear();
        browserPid[pid] = b;
        return b;
    }

    void UpdateTuck(Point cur)
    {
        if (!App.Settings.NotchAutoHide) { if (tucked) SetTucked(false); return; }
        var now = DateTime.Now;
        if ((now - coverAt).TotalMilliseconds > 250) { coverAt = now; covered = AppCoversTop(); }
        bool atEdge = cur.Y <= topY + 1 && cur.X >= Left + 40 * s && cur.X < Right - 40 * s;
        if (!atEdge) edgeSince = DateTime.MaxValue; else if (edgeSince == DateTime.MaxValue) edgeSince = now;
        bool dwell = atEdge && (now - edgeSince).TotalMilliseconds >= 200;
        bool want = !covered || dwell || (!tucked && (hovering || openK > 0.02f));
        if (want) lastWanted = now;
        if (want && tucked) SetTucked(false);
        else if (!want && !tucked && (now - lastWanted).TotalMilliseconds > 400) SetTucked(true);
    }

    void SetTucked(bool t)
    {
        tucked = t;
        int to = t ? topY - (int)(40 * s) : topY;
        if (!Theme.Current.Animations) { Top = to; return; }
        int from = Top; var st = DateTime.Now;
        var anim = new Timer { Interval = 15 };
        anim.Tick += (_, _) =>
        {
            double k = Math.Min(1, (DateTime.Now - st).TotalMilliseconds / 220);
            k = 1 - Math.Pow(1 - k, 3);
            Top = (int)(from + (to - from) * k);
            if (k >= 1 || tucked != t) { anim.Stop(); anim.Dispose(); }
        };
        anim.Start();
    }

    public void SetFullscreen(bool full) { hiddenForFullscreen = full; Apply(); }
    public void SetMusicMode(bool on) { musicMode = on; Apply(); }
    public void Apply()
    {
        bool want = App.Settings.Notch && !hiddenForFullscreen && !musicMode;
        if (want && !Visible) { Show(); SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); Render(true); }
        else if (!want && Visible) Hide();
    }

    public void KeepOnTop() { if (Visible) SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); }

    RectangleF Shape()
    {
        var m = App.Media.Current;
        bool eyes = App.Settings.NotchEyes;
        float cw = 300 * s, ch = 30 * s;
        float ow = 450 * s, oh = 146 * s;
        float k = (float)(1 - Math.Pow(1 - openK, 3));
        float w = cw + (ow - cw) * k, h = ch + (oh - ch) * k;
        return new RectangleF((W - w) / 2, 0, w, h);
    }

    void Tick()
    {
        if (!Visible) return;
        var m = App.Media.Current;
        bool eyes = App.Settings.NotchEyes;
        // open while pointed at (after a short pause so passing by doesn't pop it open)
        var shape = Shape();
        var cur = Cursor.Position;
        UpdateTuck(cur);
        var local = new PointF(cur.X - Left, cur.Y - Top);
        bool over = shape.Contains(local) || (openK > 0.5f && RectangleF.Inflate(shape, 10 * s, 10 * s).Contains(local));
        if (over) { if (hoverSince == DateTime.MaxValue) hoverSince = DateTime.Now; } else hoverSince = DateTime.MaxValue;
        hovering = over && (DateTime.Now - hoverSince).TotalMilliseconds > 220;
        float target = hovering ? 1 : 0;
        bool animating = Math.Abs(openK - target) > 0.001f;
        if (animating) openK = target > openK ? Math.Min(1, openK + 0.14f) : Math.Max(0, openK - 0.14f);
        if (m?.playing == true) { float p = AudioMeter.Peak(); level = Math.Max(p, level * 0.8f); } else level *= 0.8f;
        bool live = animating || over || (m?.playing == true) || eyes;
        timer.Interval = live ? 50 : (App.Settings.NotchAutoHide ? 120 : 1000);
        Render(false);
    }

    void Render(bool force)
    {
        if (!IsHandleCreated || !Visible) return;
        var t = Theme.Current; var m = App.Media.Current;
        bool eyes = App.Settings.NotchEyes;
        var now = DateTime.Now;
        if (eyes && now > nextBlink) { blinkUntil = now.AddMilliseconds(130); nextBlink = now.AddSeconds(2.5 + new Random().NextDouble() * 4); }
        bool blink = now < blinkUntil;
        var cur = Cursor.Position;
        string key = $"{openK:0.00}|{(int)(level * 20)}|{m?.title}|{m?.playing}|{now:HHmm}|{blink}|{(eyes ? cur.X / 40 + "," + cur.Y / 40 : "")}|{t.AccentColor.ToArgb()}|{(int)(SystemInformation.PowerStatus.BatteryLifePercent * 100)}|{SystemInformation.PowerStatus.PowerLineStatus}|{App.Weather.Current?.temp}|{t.IsLight}";
        if (!force && key == lastKey) return;
        lastKey = key;
        hits.Clear();
        using var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            var r = Shape();
            using (var path = NotchPath(r, Math.Min(r.Height * 0.45f, (14 + 10 * openK) * s)))
            {
                // the same frosted glass as the dock and widgets
                var onScreen = new Rectangle(Left + (int)r.X, Top + (int)r.Y, (int)r.Width, (int)r.Height);
                bool glass = Look.DrawGlass(g, r, onScreen, path);
                var tint = t.BarColor;
                using (var b = new SolidBrush(Color.FromArgb(glass ? Math.Min(235, tint.A + 50) : 240, tint))) g.FillPath(b, path);
                using var pen = new Pen(t.IsLight ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(40, 255, 255, 255), 1); g.DrawPath(pen, path);
            }
            var accent = AccentOf(m, t);
            float cy = 15 * s;

            // ---- compact row (always drawn; the open view adds below it) ----
            using var fsm = t.MakeFont(12.5f * s, FontStyle.Bold);
            using var txt = new SolidBrush(t.TextColor);
            var vc = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            // right: battery and the time
            {
                string clock = now.ToString("h:mm");
                var csz = g.MeasureString(clock, fsm);
                float x = r.Right - 16 * s - csz.Width;
                g.DrawString(clock, fsm, txt, new RectangleF(x, 0, csz.Width + 4 * s, 30 * s), vc);
                var power = SystemInformation.PowerStatus;
                if (power.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery && power.BatteryChargeStatus != BatteryChargeStatus.Unknown)
                {
                    int pct = (int)Math.Round(power.BatteryLifePercent * 100);
                    float bw = 20 * s, bh = 10 * s; x -= bw + 12 * s;
                    var br = new RectangleF(x, cy - bh / 2, bw, bh);
                    using (var bp = new Pen(Color.FromArgb(200, t.TextColor), Math.Max(1, s))) using (var path = RoundRect(br, 2.5f * s)) g.DrawPath(bp, path);
                    var fc = power.PowerLineStatus == PowerLineStatus.Online ? Color.FromArgb(240, 90, 200, 120) : pct <= 20 ? Color.FromArgb(240, 240, 80, 70) : Color.FromArgb(230, t.TextColor);
                    using (var fb = new SolidBrush(fc)) g.FillRectangle(fb, br.X + 2 * s, br.Y + 2 * s, (br.Width - 4 * s) * Math.Clamp(pct / 100f, 0.06f, 1), br.Height - 4 * s);
                    // the percentage shows while the notch is open (hovered)
                    if (openK > 0.3f)
                    {
                        using var fp = t.MakeFont(11.5f * s, FontStyle.Bold);
                        string ps = (power.PowerLineStatus == PowerLineStatus.Online ? "⚡" : "") + pct + "%";
                        var psz = g.MeasureString(ps, fp);
                        using var pb = new SolidBrush(Color.FromArgb((int)(255 * Math.Clamp((openK - 0.3f) / 0.4f, 0, 1)), t.TextColor));
                        g.DrawString(ps, fp, pb, new RectangleF(x - psz.Width - 4 * s, 0, psz.Width + 4 * s, 30 * s), vc);
                    }
                }
            }
            if (m == null)
            {
                // left: weather
                var w = App.Weather.Current;
                if (w != null)
                {
                    MenuBarWindow.DrawWeatherGlyph(g, w.Category, w.isDay, new RectangleF(r.X + 16 * s, cy - 8 * s, 16 * s, 16 * s));
                    g.DrawString($"{WeatherInfo.R(w.temp)}°", fsm, txt, new RectangleF(r.X + 36 * s, 0, 60 * s, 30 * s), vc);
                }
            }
            if (m != null)
            {
                var ar = new RectangleF(r.X + 14 * s, cy - 9 * s, 18 * s, 18 * s);
                DrawArt(g, m, ar, 5 * s, accent);
                // four bars that follow the real loudness
                float bx = ar.Right + 8 * s;
                using var bb = new SolidBrush(accent);
                for (int i = 0; i < 4; i++)
                {
                    double wob = m.playing ? 0.35 + 0.65 * Math.Abs(Math.Sin(now.Ticks / 1.6e6 * (1 + i * 0.37) + i)) : 0.2;
                    float bh = (float)(16 * s * Math.Clamp(0.18 + level * 1.4 * wob, 0.15, 1));
                    using var p = RoundRect(new RectangleF(bx + i * 6 * s, cy - bh / 2, 3.2f * s, bh), 1.6f * s);
                    g.FillPath(bb, p);
                }
            }
            if (eyes) DrawEyes(g, r.X + r.Width / 2, cy, accent, blink, cur);
            else if (openK < 0.3f)
                using (var dot = new SolidBrush(Color.FromArgb(70, t.TextColor))) g.FillEllipse(dot, r.X + r.Width / 2 - 3 * s, cy - 3 * s, 6 * s, 6 * s);

            // ---- open view ----
            if (openK > 0.55f)
            {
                int a = (int)(255 * Math.Clamp((openK - 0.55f) / 0.45f, 0, 1));
                var body = new RectangleF(r.X + 16 * s, r.Y + 32 * s, r.Width - 32 * s, 64 * s);
                using var f1 = t.MakeFont(14 * s, FontStyle.Bold);
                using var f2 = t.MakeFont(12 * s);
                using var w1 = new SolidBrush(Color.FromArgb(a, t.TextColor));
                using var w2 = new SolidBrush(Color.FromArgb(a * 160 / 255, t.TextColor));
                var nowrap = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                if (m != null)
                {
                    var ar = new RectangleF(body.X, body.Y + 4 * s, 56 * s, 56 * s);
                    DrawArt(g, m, ar, 10 * s, accent);
                    float tx = ar.Right + 12 * s, tw = body.Right - tx - 120 * s;
                    g.DrawString(m.title, f1, w1, new RectangleF(tx, body.Y + 8 * s, tw, 20 * s), nowrap);
                    g.DrawString(m.artist, f2, w2, new RectangleF(tx, body.Y + 28 * s, tw, 18 * s), nowrap);
                    float py = body.Y + 52 * s;
                    using (var pb = new SolidBrush(Color.FromArgb(a / 4, t.TextColor))) g.FillRectangle(pb, tx, py, tw, 3 * s);
                    if (m.duration > 0) using (var pb = new SolidBrush(Color.FromArgb(a, accent))) g.FillRectangle(pb, tx, py, (float)(tw * Math.Clamp(m.LivePosition / m.duration, 0, 1)), 3 * s);
                    float bx = body.Right - 112 * s, by = body.Y + 18 * s;
                    Btn(g, new RectangleF(bx, by, 26 * s, 26 * s), Icons.Prev, a, () => App.Media.Command("prev"));
                    Btn(g, new RectangleF(bx + 30 * s, by, 26 * s, 26 * s), m.playing ? Icons.Pause : Icons.Play, a, () => App.Media.Command("toggle"));
                    Btn(g, new RectangleF(bx + 60 * s, by, 26 * s, 26 * s), Icons.Next, a, () => App.Media.Command("next"));
                    Btn(g, new RectangleF(bx + 90 * s, by, 26 * s, 26 * s), Icons.Max, a, App.ShowMusicMode);
                }
                else
                {
                    using var big = t.MakeFont(30 * s);
                    g.DrawString(now.ToString("h:mm"), big, w1, body.X - 2 * s, body.Y);
                    g.DrawString(now.ToString("dddd, d MMMM"), f2, w2, body.X, body.Y + 42 * s);
                    var w = App.Weather.Current;
                    if (w != null)
                    {
                        MenuBarWindow.DrawWeatherGlyph(g, w.Category, w.isDay, new RectangleF(body.Right - 150 * s, body.Y + 8 * s, 26 * s, 26 * s));
                        g.DrawString($"{WeatherInfo.R(w.temp)}°  {w.Description}", f2, w1, new RectangleF(body.Right - 118 * s, body.Y + 12 * s, 118 * s, 18 * s), nowrap);
                    }
                    Btn(g, new RectangleF(body.Right - 64 * s, body.Y + 38 * s, 26 * s, 26 * s), Icons.Sliders, a, () => App.ToggleCenter());
                    Btn(g, new RectangleF(body.Right - 32 * s, body.Y + 38 * s, 26 * s, 26 * s), Icons.Grid, a, App.ToggleDrawer);
                }
                // the Center's tabs, one tap away even while music plays
                {
                    var tabs = CenterWindow.Tabs;
                    float ty = body.Bottom + 6 * s, tw = body.Width / tabs.Length, th = 32 * s;
                    using (var sep = new Pen(Color.FromArgb(a / 6, t.TextColor))) g.DrawLine(sep, body.X, ty - 3 * s, body.Right, ty - 3 * s);
                    var local = PointToClient(Cursor.Position);
                    using var ft = t.MakeFont(8f * s);
                    for (int i = 0; i < tabs.Length; i++)
                    {
                        var (tkey, label, icon) = tabs[i];
                        var cell = new RectangleF(body.X + i * tw, ty, tw, th);
                        bool hot = cell.Contains(local);
                        if (hot) using (var hb = new SolidBrush(Color.FromArgb(a / 7, t.TextColor))) using (var hp = RoundRect(RectangleF.Inflate(cell, -2 * s, 0), 7 * s)) g.FillPath(hb, hp);
                        Icons.Draw(g, icon, new RectangleF(cell.X + cell.Width / 2 - 7 * s, cell.Y + 2 * s, 14 * s, 14 * s), Color.FromArgb(hot ? a : a * 200 / 255, t.TextColor));
                        using (var lb = new SolidBrush(Color.FromArgb(hot ? a : a * 170 / 255, t.TextColor)))
                            g.DrawString(label, ft, lb, new RectangleF(cell.X, cell.Y + 17 * s, cell.Width, 14 * s), new StringFormat { Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.None });
                        string k2 = tkey; hits.Add((cell, () => App.OpenCenter(k2)));
                    }
                }
            }
        }
        SetBitmap(bmp, Location);
    }

    static Color AccentOf(MediaInfo m, Theme t)
    {
        if (m?.accent is string acc) { var p = acc.Split(','); if (p.Length == 3 && int.TryParse(p[0], out var r) && int.TryParse(p[1], out var g) && int.TryParse(p[2], out var b)) return Color.FromArgb(255, r, g, b); }
        return t.AccentColor;
    }

    void DrawArt(Graphics g, MediaInfo m, RectangleF r, float rad, Color accent)
    {
        if (artFor != m.art)
        {
            artFor = m.art; art?.Dispose(); art = null;
            try { if (m.art != null) art = new Bitmap(new MemoryStream(Convert.FromBase64String(m.art[(m.art.IndexOf(',') + 1)..]))); } catch { }
        }
        using var clip = RoundRect(r, rad);
        if (art != null) { var st = g.Save(); g.SetClip(clip, CombineMode.Intersect); g.DrawImage(art, r); g.Restore(st); }
        else using (var b = new SolidBrush(accent)) g.FillPath(b, clip);
    }

    /// <summary>Two little glowing eyes that blink and glance towards the mouse.</summary>
    void DrawEyes(Graphics g, float cx, float cy, Color c, bool blink, Point cursor)
    {
        float dx = Math.Clamp((cursor.X - (Left + cx)) / 300f, -1, 1) * 3 * s;
        float dy = Math.Clamp((cursor.Y - (Top + cy)) / 300f, -1, 1) * 2 * s;
        float ew = 6.5f * s, eh = blink ? 1.6f * s : 11 * s, gap = 9 * s;
        foreach (var side in new[] { -1, 1 })
        {
            var er = new RectangleF(cx + side * gap - ew / 2 + dx, cy - eh / 2 + dy, ew, eh);
            for (int i = 3; i >= 1; i--)
                using (var glow = new SolidBrush(Color.FromArgb(28, c))) g.FillEllipse(glow, RectangleF.Inflate(er, i * 2 * s, i * 2 * s));
            using var p = RoundRect(er, Math.Min(ew, eh) / 2);
            using var b = new SolidBrush(c); g.FillPath(b, p);
        }
    }

    void Btn(Graphics g, RectangleF r, string icon, int a, Action act)
    {
        var local = PointToClient(Cursor.Position);
        bool hot = r.Contains(local);
        var tc = Theme.Current.TextColor;
        using (var b = new SolidBrush(Color.FromArgb(hot ? a / 4 : a / 10, tc))) g.FillEllipse(b, r);
        Icons.Draw(g, icon, RectangleF.Inflate(r, -7 * s, -7 * s), Color.FromArgb(a, tc));
        hits.Add((r, act));
    }

    /// <summary>Flat along the top edge, rounded at the bottom, with small outward curves where it meets the edge.</summary>
    static GraphicsPath NotchPath(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float e = Math.Min(rad * 0.6f, 8);
        p.AddArc(r.X - 2 * e, r.Y, 2 * e, 2 * e, 270, 90);                          // left shoulder
        p.AddArc(r.X, r.Bottom - rad * 2, rad * 2, rad * 2, 180, -90);              // bottom-left
        p.AddArc(r.Right - rad * 2, r.Bottom - rad * 2, rad * 2, rad * 2, 90, -90); // bottom-right
        p.AddArc(r.Right, r.Y, 2 * e, 2 * e, 180, 90);                              // right shoulder
        p.CloseFigure();
        return p;
    }

    void OnUp(object sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { NotchMenu(e.Location); return; }
        if (e.Button != MouseButtons.Left) return;
        foreach (var (r, a) in hits.ToArray()) if (r.Contains(e.Location)) { a(); Render(true); return; }
        // tell one click from a double click
        if ((DateTime.Now - lastClick).TotalMilliseconds < SystemInformation.DoubleClickTime) { clickTimer.Stop(); lastClick = DateTime.MinValue; DoubleClick(); }
        else { lastClick = DateTime.Now; clickTimer.Start(); }
    }

    void SingleClick()
    {
        if (App.Media.Current != null) App.ShowMusicMode();
        else App.ToggleCenter();
    }

    void DoubleClick()
    {
        App.Settings.NotchEyes = !App.Settings.NotchEyes; App.Settings.Save();
        nextBlink = DateTime.Now.AddMilliseconds(600);
        Render(true);
    }

    void NotchMenu(Point at)
    {
        // One menu, the same glass Stella menu the sparkle on the old top bar opened.
        var m = MenuBuilder.BuildMainMenu();
        m.Show(this, at);
    }

    protected override void Dispose(bool disposing) { if (disposing) { timer.Dispose(); clickTimer.Dispose(); art?.Dispose(); } base.Dispose(disposing); }
}
