using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>Full-screen music: the screen behind is blurred (not removed), the edges glow in the album's colours
/// where the sound is loudest, and the lyrics flow word by word along curves from any direction.
/// Esc hides it; the song keeps playing. It only draws while it's on screen.</summary>
public class MusicWindow : Form
{
    readonly Timer frame = new() { Interval = 33 };
    readonly Timer resync = new() { Interval = 4000 };
    Bitmap bg; string bgFor;
    Color c1 = Color.FromArgb(120, 140, 255), c2 = Color.FromArgb(255, 120, 200);
    float s = 1, level, avg, flash;
    Bitmap screenBlur;                       // the real screen, blurred, captured just before opening
    // per-edge loudness, auto-gained so quiet songs move as much as loud ones
    float eL, eR, eT, eB, slow, gainMax = 0.2f, energy;
    readonly Random jitter = new();
    List<Lyrics.Line> lines; string linesFor; bool loadingLyrics;
    DateTime start = DateTime.Now, mouseMovedAt = DateTime.Now;
    Point lastMouse;
    bool cursorHidden;

    public bool IsOpen => Visible;

    public MusicWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.Black;
        KeyPreview = true;
        Text = "Stella Music";
        frame.Tick += (_, _) => { Step(); Invalidate(); };
        resync.Tick += (_, _) => _ = App.Media.RefreshAsync();
        KeyDown += OnKey;
        MouseMove += (_, e) => { if (e.Location != lastMouse) { lastMouse = e.Location; mouseMovedAt = DateTime.Now; if (cursorHidden) { Cursor.Show(); cursorHidden = false; } } };
        MouseDoubleClick += (_, _) => HideMusic();
        Deactivate += (_, _) => { if (Visible && (DateTime.Now - start).TotalMilliseconds > 800) HideMusic(); };
        App.Media.Changed += () => { if (Visible) Prepare(); };
    }

    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= (int)WS_EX_TOOLWINDOW; return cp; } }

    public void ShowMusic()
    {
        if (Visible) { Activate(); return; }
        var b = Screen.PrimaryScreen.Bounds;
        s = DpiScaleAt(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2));
        Bounds = b;
        start = DateTime.Now;
        screenBlur?.Dispose(); screenBlur = BlurScreen(b);
        Prepare();
        Show();
        ForceForeground(Handle);
        Activate();
        frame.Start(); resync.Start();
        _ = App.Media.RefreshAsync();
    }

    public void HideMusic()
    {
        if (!Visible) return;
        frame.Stop(); resync.Stop();
        if (cursorHidden) { Cursor.Show(); cursorHidden = false; }
        Hide();
        bg?.Dispose(); bg = null; bgFor = null;
        screenBlur?.Dispose(); screenBlur = null;
        layouts.Clear();
        App.MusicModeClosed();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Escape: HideMusic(); break;
            case Keys.Space: App.Media.Command("toggle"); break;
            case Keys.Right: App.Media.Command("next"); break;
            case Keys.Left: App.Media.Command("prev"); break;
            default: return;
        }
        e.Handled = e.SuppressKeyPress = true;
    }

    /// <summary>New song: build the blurred cover background, pick its colours, fetch its lyrics.</summary>
    async void Prepare()
    {
        var m = App.Media.Current;
        string key = m == null ? "" : m.title + "|" + m.artist;
        if (key != bgFor)
        {
            bgFor = key;
            bg?.Dispose(); bg = MakeBackground(m);
        }
        if (m != null && key != linesFor && !loadingLyrics)
        {
            linesFor = key; lines = null; loadingLyrics = true;
            try { lines = await Lyrics.GetAsync(m.title, m.artist, m.duration); } catch { lines = null; }
            loadingLyrics = false;
            if (App.Media.Current != null && App.Media.Current.title + "|" + App.Media.Current.artist != linesFor) Prepare();
        }
    }

    /// <summary>A soft, heavily blurred copy of the screen as it is right now.</summary>
    static Bitmap BlurScreen(Rectangle r)
    {
        try
        {
            using var full = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(full)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            // two shrinks then one smooth stretch: a wide, even blur for very little work
            using var mid = new Bitmap(Math.Max(1, r.Width / 6), Math.Max(1, r.Height / 6));
            using (var g = Graphics.FromImage(mid)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(full, 0, 0, mid.Width, mid.Height); }
            using var tiny = new Bitmap(Math.Max(1, r.Width / 28), Math.Max(1, r.Height / 28));
            using (var g = Graphics.FromImage(tiny)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(mid, 0, 0, tiny.Width, tiny.Height); }
            var outBmp = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(outBmp))
            {
                using var ia = new ImageAttributes(); ia.SetWrapMode(WrapMode.TileFlipXY);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(tiny, new Rectangle(0, 0, r.Width, r.Height), 0, 0, tiny.Width, tiny.Height, GraphicsUnit.Pixel, ia);
            }
            return outBmp;
        }
        catch { return null; }
    }

    Bitmap MakeBackground(MediaInfo m)
    {
        int W = Math.Max(1, Width), H = Math.Max(1, Height);
        var outBmp = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(outBmp);
        if (m?.accent is string acc && acc.Split(',') is { Length: 3 } p && int.TryParse(p[0], out var r) && int.TryParse(p[1], out var gg) && int.TryParse(p[2], out var bb))
        {
            c1 = Color.FromArgb(r, gg, bb);
            c2 = Look.FromHsl((c1.GetHue() + 45) % 360, Math.Max(0.6f, c1.GetSaturation()), 0.6f);
        }
        else { c1 = Theme.Current.AccentColor; c2 = Look.FromHsl((c1.GetHue() + 45) % 360, 0.7f, 0.6f); }
        // your screen, blurred, stays behind everything
        if (screenBlur != null) g.DrawImageUnscaled(screenBlur, 0, 0);
        else g.Clear(Color.Black);
        // a light dim and a hint of the album colour so the lyrics stay readable
        using (var dim = new SolidBrush(Color.FromArgb(105, 6, 6, 10))) g.FillRectangle(dim, 0, 0, W, H);
        using (var tint = new SolidBrush(Color.FromArgb(28, c1))) g.FillRectangle(tint, 0, 0, W, H);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(-W * 0.25f, -H * 0.35f, W * 1.5f, H * 1.7f);
            using var pb = new PathGradientBrush(path) { CenterColor = Color.FromArgb(0, 0, 0, 0), SurroundColors = new[] { Color.FromArgb(120, 0, 0, 0) } };
            g.FillRectangle(pb, 0, 0, W, H);
        }
        return outBmp;
    }

    void Step()
    {
        var m = App.Media.Current;
        bool on = m?.playing == true;
        var (l, r, rear) = on ? AudioMeter.Channels() : (0f, 0f, 0f);
        float p = Math.Max(l, r);
        // auto-gain: follow the song's own loudest moments so every song uses the full range
        gainMax = Math.Max(p, gainMax * 0.997f); float gn = 1f / Math.Max(0.06f, gainMax);
        float nl = Math.Clamp(l * gn, 0, 1), nr = Math.Clamp(r * gn, 0, 1), np = Math.Max(nl, nr);
        slow = slow * 0.9f + np * 0.1f;                       // the sustained body of the sound
        float punch = Math.Clamp((np - slow) * 2.6f, 0, 1);   // hits and transients above it
        float bal = nl + nr < 0.02f ? 0 : (nl - nr) / (nl + nr);   // -1 left .. +1 right
        // each edge follows its own source; fast attack, quick release, so it feels sensitive
        static float Env(float cur, float target) => target > cur ? cur + (target - cur) * 0.85f : cur * 0.80f + target * 0.20f;
        eL = Env(eL, Math.Clamp(nl * (1 + Math.Max(0, bal) * -0.8f + Math.Max(0, -bal) * 0.6f), 0, 1));
        eR = Env(eR, Math.Clamp(nr * (1 + Math.Max(0, -bal) * -0.8f + Math.Max(0, bal) * 0.6f), 0, 1));
        eT = Env(eT, punch);
        eB = Env(eB, Math.Clamp(Math.Max(slow * 1.1f, rear * gn), 0, 1));
        level = Math.Max(np, level * 0.8f);
        avg = avg * 0.95f + np * 0.05f;
        energy = energy * 0.985f + np * 0.015f;               // a few seconds of loudness: soft or neon
        if (np > 0.35f && np > avg * 1.35f) flash = 1;   // a beat
        else flash *= 0.82f;
        if (!cursorHidden && (DateTime.Now - mouseMovedAt).TotalSeconds > 2.5) { Cursor.Hide(); cursorHidden = true; }
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        int W = Width, H = Height;
        if (bg != null) g.DrawImageUnscaled(bg, 0, 0); else g.Clear(Color.Black);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        double t = (DateTime.Now - start).TotalSeconds;
        var m = App.Media.Current;

        // ---- glowing edges: each side follows where the sound is, soft or neon with the song's intensity ----
        float neon = Math.Clamp((energy - 0.38f) / 0.3f, 0, 1);
        Color Tone(Color c, float heat)
        {
            float h = c.GetHue(), sat = 0.45f + 0.55f * Math.Max(neon, heat * 0.6f), lum = 0.72f - 0.16f * Math.Max(neon, heat * 0.5f);
            return Look.FromHsl(h, Math.Min(1, sat), lum);
        }
        Color Edge(double phase, float heat) => Tone(Look.Mix(c1, c2, (float)((Math.Sin(t * 0.9 + phase) + 1) / 2)), heat);
        void Side(int side, float k, double phase)
        {
            if (k < 0.015f) return;
            var c = Edge(phase, k);
            bool horiz = side == 0 || side == 2;   // top or bottom
            float len = horiz ? W : H;
            float depth = (30 + 260 * k + 60 * flash * k) * s;
            int a0 = (int)Math.Clamp(40 + 215 * k, 0, 255);
            // a band along the edge
            RectangleF band = side switch { 0 => new(0, 0, W, depth), 2 => new(0, H - depth, W, depth), 1 => new(W - depth, 0, depth, H), _ => new(0, 0, depth, H) };
            using (var lb = new LinearGradientBrush(RectangleF.Inflate(band, 1, 1), Color.FromArgb(side is 0 or 3 ? a0 * 2 / 3 : 0, c), Color.FromArgb(side is 0 or 3 ? 0 : a0 * 2 / 3, c), horiz ? LinearGradientMode.Vertical : LinearGradientMode.Horizontal))
                g.FillRectangle(lb, band);
            // a brighter hot spot that wanders along the edge, bigger when it's louder
            float along = (float)((Math.Sin(t * (0.6 + side * 0.17) + phase * 2.1) + 1) / 2) * 0.7f + 0.15f;
            float spot = len * (0.25f + 0.45f * k), sd = depth * 1.6f;
            RectangleF er = side switch
            {
                0 => new(W * along - spot / 2, -sd / 2, spot, sd),
                2 => new(W * along - spot / 2, H - sd / 2, spot, sd),
                1 => new(W - sd / 2, H * along - spot / 2, sd, spot),
                _ => new(-sd / 2, H * along - spot / 2, sd, spot),
            };
            using var gp = new GraphicsPath(); gp.AddEllipse(er);
            using var pb = new PathGradientBrush(gp) { CenterColor = Color.FromArgb(Math.Min(255, a0 + 20), Look.Mix(c, Color.White, 0.15f * neon)), SurroundColors = new[] { Color.FromArgb(0, c) } };
            g.FillEllipse(pb, er);
            // a thin bright rim when it's hot (the neon look)
            if (k > 0.45f)
            {
                using var rim = new Pen(Color.FromArgb((int)(255 * (k - 0.45f) / 0.55f * (0.4f + 0.6f * neon)), Look.Mix(c, Color.White, 0.35f)), (1.5f + 3 * k) * s);
                switch (side) { case 0: g.DrawLine(rim, 0, 1, W, 1); break; case 2: g.DrawLine(rim, 0, H - 2, W, H - 2); break; case 1: g.DrawLine(rim, W - 2, 0, W - 2, H); break; default: g.DrawLine(rim, 1, 0, 1, H); break; }
            }
        }
        Side(3, eL, 1); Side(1, eR, 3); Side(0, eT, 0); Side(2, eB, 2);

        // ---- clock at the top ----
        using (var fc = Theme.Current.MakeFont(30 * s)) using (var fb = new SolidBrush(Color.FromArgb(150, 255, 255, 255)))
            g.DrawString(DateTime.Now.ToString("h:mm"), fc, fb, new RectangleF(0, 40 * s, W, 40 * s), new StringFormat { Alignment = StringAlignment.Center });
        using (var fd = Theme.Current.MakeFont(12 * s)) using (var fb = new SolidBrush(Color.FromArgb(110, 255, 255, 255)))
            g.DrawString(DateTime.Now.ToString("ddd d MMM"), fd, fb, new RectangleF(0, 26 * s, W, 20 * s), new StringFormat { Alignment = StringAlignment.Center });

        if (m == null)
        {
            Center(g, "Nothing is playing", 34, 255, H / 2f - 30 * s, true);
            Center(g, "Start a song in Spotify. Esc to go back.", 15, 150, H / 2f + 20 * s, false);
            return;
        }

        // ---- lyrics as a constellation ----
        double pos = m.LivePosition + 0.25;   // a quarter second early reads better
        if (lines != null) DrawLyrics(g, pos, W, H);
        else
        {
            Center(g, m.title, 46, 255, H / 2f - 50 * s, true);
            Center(g, m.artist, 20, 190, H / 2f + 10 * s, false);
            Center(g, loadingLyrics ? "Finding the lyrics…" : "No synced lyrics found for this song", 13, 120, H / 2f + 46 * s, false);
        }

        // ---- song, progress and keys at the bottom ----
        float by = H - 74 * s;
        Center(g, string.IsNullOrEmpty(m.artist) ? m.title : $"{m.title}  ·  {m.artist}", 15, 220, by, true);
        float pw = Math.Min(520 * s, W * 0.5f), px = (W - pw) / 2, py = by + 30 * s;
        using (var b = new SolidBrush(Color.FromArgb(50, 255, 255, 255))) g.FillRectangle(b, px, py, pw, 3 * s);
        if (m.duration > 0) using (var b = new SolidBrush(Color.FromArgb(230, Edge(0, 0.5f)))) g.FillRectangle(b, px, py, (float)(pw * Math.Clamp(m.LivePosition / m.duration, 0, 1)), 3 * s);
        Center(g, (m.playing ? "" : "Paused  ·  ") + "Space play/pause  ·  ← → previous/next  ·  Esc hide (music keeps playing)", 11.5f, 110, py + 12 * s, false);
    }

    void Center(Graphics g, string text, float px, int alpha, float y, bool bold)
    {
        using var f = Theme.Current.MakeFont(px * s, bold ? FontStyle.Bold : FontStyle.Regular);
        using var b = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));
        g.DrawString(text, f, b, new RectangleF(40 * s, y, Width - 80 * s, px * s * 1.6f), new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
    }

    // ---- lyrics flowing along curves ----
    class Layout { public string[] Words; public PointF[] Pos; public float[] Angle, Size; public PointF[] Curve; }
    readonly Dictionary<int, Layout> layouts = new();

    static PointF Bez(PointF a, PointF b, PointF c, PointF d, float u)
    {
        float v = 1 - u;
        return new PointF(v * v * v * a.X + 3 * v * v * u * b.X + 3 * v * u * u * c.X + u * u * u * d.X,
                          v * v * v * a.Y + 3 * v * v * u * b.Y + 3 * v * u * u * c.Y + u * u * u * d.Y);
    }

    /// <summary>Each line gets its own curve: it can come in from any side, climb, dive or swing in an S,
    /// and every word has its own size. Words always read left to right along the curve.</summary>
    Layout MakeLayout(Graphics g, int idx, int W, int H)
    {
        var words = lines[idx].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int n = words.Length;
        var rnd = new Random(idx * 7919 + n * 31 + (linesFor?.Length ?? 0));
        // a start and end anywhere in the middle area, at a random angle (steep is fine)
        float mx = W * 0.1f, my = H * 0.17f;
        PointF Rand(float x0, float x1, float y0, float y1) => new(x0 + (float)rnd.NextDouble() * (x1 - x0), y0 + (float)rnd.NextDouble() * (y1 - y0));
        PointF p0, p3;
        switch (rnd.Next(4))
        {
            case 0: p0 = Rand(mx, W * 0.3f, my, H - my); p3 = Rand(W * 0.7f, W - mx, my, H - my); break;            // across
            case 1: p0 = Rand(mx, W * 0.45f, my, H * 0.35f); p3 = Rand(W * 0.55f, W - mx, H * 0.6f, H - my); break; // diving
            case 2: p0 = Rand(mx, W * 0.45f, H * 0.6f, H - my); p3 = Rand(W * 0.55f, W - mx, my, H * 0.35f); break; // climbing
            default: p0 = Rand(W * 0.3f, W * 0.45f, my, H * 0.3f); p3 = Rand(W * 0.55f, W * 0.7f, H * 0.7f, H - my); break; // falling
        }
        var p1 = Rand(mx, W - mx, my, H - my); var p2 = Rand(mx, W - mx, my, H - my);
        if (p0.X > p3.X) (p0, p3, p1, p2) = (p3, p0, p2, p1);
        // sample the curve
        const int N = 240;
        var pts = new PointF[N + 1]; var acc = new float[N + 1];
        for (int i = 0; i <= N; i++) { pts[i] = Bez(p0, p1, p2, p3, i / (float)N); if (i > 0) acc[i] = acc[i - 1] + (float)Math.Sqrt(Math.Pow(pts[i].X - pts[i - 1].X, 2) + Math.Pow(pts[i].Y - pts[i - 1].Y, 2)); }
        float L = acc[N];
        // sizes: a mix of small and big words; long words lean bigger
        var size = new float[n]; var wid = new float[n];
        for (int i = 0; i < n; i++)
        {
            double r = rnd.NextDouble();
            float px = (float)(r < 0.35 ? 22 + r * 30 : r < 0.8 ? 34 + r * 18 : 58 + r * 26);
            if (words[i].Length >= 7) px *= 1.15f;
            size[i] = px * s;
        }
        float gap = 16 * s, total;
        float Measure()
        {
            float sum = 0;
            for (int i = 0; i < n; i++) { using var f = Theme.Current.MakeFont(size[i], FontStyle.Bold); wid[i] = g.MeasureString(words[i], f).Width * 0.9f; sum += wid[i] + (i > 0 ? gap : 0); }
            return sum;
        }
        total = Measure();
        if (total > L * 0.94f) { float k = L * 0.94f / total; for (int i = 0; i < n; i++) size[i] = Math.Max(14 * s, size[i] * k); gap *= k; total = Measure(); }
        float d = Math.Max(0, (L - total) / 2);
        var lay = new Layout { Words = words, Pos = new PointF[n], Angle = new float[n], Size = size, Curve = pts };
        int j = 0;
        for (int i = 0; i < n; i++)
        {
            float centre = d + wid[i] / 2;
            while (j < N && acc[j + 1] < centre) j++;
            int a = Math.Max(0, j - 2), b = Math.Min(N, j + 3);
            lay.Pos[i] = pts[Math.Min(N, j)];
            float ang = (float)(Math.Atan2(pts[b].Y - pts[a].Y, pts[b].X - pts[a].X) * 180 / Math.PI);
            lay.Angle[i] = Math.Clamp(ang, -75, 75);
            d += wid[i] + gap;
        }
        return lay;
    }

    void DrawLyrics(Graphics g, double pos, int W, int H)
    {
        int idx = -1;
        for (int i = 0; i < lines.Count; i++) { if (lines[i].Time <= pos) idx = i; else break; }
        if (idx < 0) { Center(g, "♪", 40, 160, H / 2f - 30 * s, false); return; }
        // the line before drifts away and fades behind the current one
        if (idx > 0) DrawLine(g, idx - 1, double.MaxValue, Math.Max(0, 1 - (pos - lines[idx].Time) / 0.9) * 0.4, W, H);
        double end = idx + 1 < lines.Count ? lines[idx + 1].Time : lines[idx].Time + 5;
        double lineLen = Math.Min(end - lines[idx].Time, 7);
        double progress = lineLen <= 0 ? 1 : (pos - lines[idx].Time) / lineLen;
        DrawLine(g, idx, progress, 1, W, H);
        foreach (var k in layouts.Keys.Where(k => k < idx - 1 || k > idx + 1).ToList()) layouts.Remove(k);
    }

    void DrawLine(Graphics g, int idx, double progress, double fade, int W, int H)
    {
        string text = lines[idx].Text;
        if (string.IsNullOrWhiteSpace(text)) { if (fade >= 1) Center(g, "♪", 40, 160, H / 2f - 30 * s, false); return; }
        if (!layouts.TryGetValue(idx, out var lay)) layouts[idx] = lay = MakeLayout(g, idx, W, H);
        int n = lay.Words.Length;
        bool done = progress >= double.MaxValue / 2;
        double wordsF = done ? n : Math.Clamp(progress * n, 0, n);
        int shown = done ? n : Math.Clamp((int)Math.Floor(wordsF) + 1, 1, n);
        int a = (int)(255 * fade);
        if (a <= 2) return;
        // the faint path the words travel on
        if (lay.Curve != null)
            using (var path = new Pen(Color.FromArgb(a / 9, 255, 255, 255), 1.2f * s)) g.DrawCurve(path, lay.Curve.Where((_, i) => i % 12 == 0).ToArray());
        float drift = done ? (float)(1 - fade) * 40 * s : 0;
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        for (int i = 0; i < n; i++)
        {
            bool sung = i < shown, current = !done && i == shown - 1;
            float age = current ? (float)Math.Clamp(wordsF - i, 0, 1) : 1;
            float pop = current ? 1 + 0.35f * (1 - age) + 0.12f * flash : 1;
            int wa = sung ? (current ? a : a * 215 / 255) : a * 45 / 255;
            var st = g.Save();
            g.TranslateTransform(lay.Pos[i].X, lay.Pos[i].Y - drift);
            g.RotateTransform(lay.Angle[i]);
            g.ScaleTransform(pop, pop);
            using var f = Theme.Current.MakeFont(lay.Size[i], FontStyle.Bold);
            if (current)
                for (int k = 4; k >= 1; k--)
                    using (var glow = new SolidBrush(Color.FromArgb(a / 7, c1))) g.DrawString(lay.Words[i], f, glow, new RectangleF(-600 * s + k * 1.5f * s, -100 * s + k * s, 1200 * s, 200 * s), sf);
            var col = current ? Look.Mix(Color.White, c1, 0.18f) : Color.White;
            using (var wb = new SolidBrush(Color.FromArgb(wa, col))) g.DrawString(lay.Words[i], f, wb, new RectangleF(-600 * s, -100 * s, 1200 * s, 200 * s), sf);
            g.Restore(st);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideMusic(); return; }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing) { if (disposing) { frame.Dispose(); resync.Dispose(); bg?.Dispose(); screenBlur?.Dispose(); } base.Dispose(disposing); }
}
