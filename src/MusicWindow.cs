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
    readonly Timer frame = new() { Interval = 22 };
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
        MouseDoubleClick += (_, e) => { if (!hits.Any(h => RectangleF.Inflate(h.r, 20, 20).Contains(e.Location)) && e.Y < Height - 200 * s) HideMusic(); };
        MouseUp += (_, e) => { if (e.Button != MouseButtons.Left) return; foreach (var (r, a) in hits.ToArray()) if (r.Contains(e.Location)) { a(); Invalidate(); return; } };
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

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Tab) { NextStyle(1); return true; }
        if (keyData == (Keys.Tab | Keys.Shift)) { NextStyle(-1); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Escape: HideMusic(); break;
            case Keys.Space: App.Media.Command("toggle"); break;
            case Keys.Right: App.Media.Command("next"); break;
            case Keys.Left: App.Media.Command("prev"); break;
            case Keys.Tab: NextStyle(e.Shift ? -1 : 1); break;
            case >= Keys.D1 and <= Keys.D7: SetStyle(Styles[e.KeyCode - Keys.D1].key); break;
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

    // ---------------- drawing ----------------
    readonly List<(RectangleF r, Action a)> hits = new();
    static readonly (string key, string name)[] Styles =
        { ("vibe", "Vibe"), ("reel", "Reel"), ("spotlight", "Spotlight"), ("typewriter", "Typewriter"), ("stack", "Stack"), ("flow", "Flow"), ("minimal", "Minimal") };
    string Style { get { var k = App.Settings.LyricStyle; return Styles.Any(x => x.key == k) ? k : "reel"; } }
    void SetStyle(string k) { App.Settings.LyricStyle = k; App.Settings.Save(); layouts.Clear(); Invalidate(); }
    void NextStyle(int dir) { int i = Array.FindIndex(Styles, x => x.key == Style); SetStyle(Styles[(i + dir + Styles.Length) % Styles.Length].key); }

    static string clockFamily;
    Font ClockFont(float px)
    {
        if (clockFamily == null)
        {
            clockFamily = "Segoe UI Light";
            foreach (var f in new[] { "Bahnschrift Light", "Bahnschrift SemiLight", "Segoe UI Variable Display Light" })
                try { using var ff = new FontFamily(f); clockFamily = f; break; } catch { }
        }
        return new Font(clockFamily, px * s, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        int W = Width, H = Height;
        if (bg != null) g.DrawImageUnscaled(bg, 0, 0); else g.Clear(Color.Black);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        double t = (DateTime.Now - start).TotalSeconds;
        var m = App.Media.Current;
        hits.Clear();

        DrawEdges(g, W, H, t);
        DrawClock(g, W);

        if (m == null)
        {
            Center(g, "Nothing is playing", 30, 230, H / 2f - 30 * s, true);
            Center(g, "Start a song in Spotify. Esc to go back.", 14, 140, H / 2f + 14 * s, false);
            return;
        }

        var lyr = new RectangleF(W * 0.08f, 170 * s, W * 0.84f, H - 170 * s - 230 * s);
        double pos = m.LivePosition + 0.05;
        if (lines != null) DrawLyrics(g, pos, lyr);
        else
        {
            Center(g, m.title, 40, 245, lyr.Y + lyr.Height / 2 - 40 * s, true);
            Center(g, loadingLyrics ? "Finding the lyrics…" : "No synced lyrics for this song", 13, 130, lyr.Y + lyr.Height / 2 + 14 * s, false);
        }
        DrawCard(g, W, H, m, t);
    }

    // ---- light at the edges, like the Gemini ads: a clean band of light hugging the edge, three calm colours
    //      flowing along it, brighter and longer where the sound is (left / right / punch on top / body at the bottom) ----
    // colour families: always a few shades of one mood, never a rainbow
    static readonly (string name, float hue, bool lively, Color[] c)[] Families =
    {
        ("gemini",  250, true,  new[] { Color.FromArgb(66, 133, 244), Color.FromArgb(155, 114, 203), Color.FromArgb(217, 101, 158) }),
        ("emerald", 140, false, new[] { Color.FromArgb(46, 160, 110), Color.FromArgb(120, 210, 140), Color.FromArgb(30, 120, 90) }),
        ("rose",    335, true,  new[] { Color.FromArgb(236, 112, 160), Color.FromArgb(250, 160, 190), Color.FromArgb(200, 70, 130) }),
        ("sunset",   35, true,  new[] { Color.FromArgb(255, 176, 60), Color.FromArgb(255, 120, 60), Color.FromArgb(255, 210, 110) }),
        ("violet",  275, false, new[] { Color.FromArgb(140, 100, 230), Color.FromArgb(185, 140, 255), Color.FromArgb(105, 70, 190) }),
        ("earth",    25, false, new[] { Color.FromArgb(176, 120, 80), Color.FromArgb(214, 160, 110), Color.FromArgb(130, 86, 60) }),
        ("ocean",   195, false, new[] { Color.FromArgb(40, 170, 210), Color.FromArgb(90, 210, 220), Color.FromArgb(40, 110, 200) }),
        ("crimson",   0, true,  new[] { Color.FromArgb(230, 70, 80), Color.FromArgb(255, 120, 100), Color.FromArgb(180, 40, 70) }),
    };
    int famCur = -1, famNext = -1; float famK = 1; double famAt; string famSong; float famEnergy;

    /// <summary>Picks the colour family that suits the song right now: calm parts get calm families
    /// (greens, ocean, violet, earth), intense parts lively ones (Gemini, rose, sunset, crimson), nearest to the album's colour.</summary>
    int PickFamily(bool lively, int avoid)
    {
        float hue = c1.GetHue(), sat = c1.GetSaturation();
        int best = 0; float bestD = float.MaxValue;
        for (int i = 0; i < Families.Length; i++)
        {
            if (Families[i].lively != lively || i == avoid) continue;
            float d = Math.Abs(Families[i].hue - hue); d = Math.Min(d, 360 - d);
            if (sat < 0.15f) d = (i * 37 + (famSong?.Length ?? 0) * 11) % 180;   // grey artwork: vary by song
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    void UpdateFamily(double t)
    {
        var m = App.Media.Current;
        string song = m?.title + "|" + m?.artist;
        bool lively = energy > 0.42f;
        if (famCur < 0 || song != famSong)
        {
            famSong = song;
            int f = PickFamily(lively, -1);
            if (famCur < 0) { famCur = f; famK = 1; } else if (f != famCur) { famNext = f; famK = 0; }
            famAt = t; famEnergy = energy;
        }
        else if (famK >= 1 && t - famAt > 12)
        {
            // the mood moved (a drop, a quiet bridge), or it's been a while: drift to another family of that mood
            bool moodChanged = Math.Abs(energy - famEnergy) > 0.18f && (energy > 0.42f) != Families[famCur].lively;
            if (moodChanged || t - famAt > 40)
            {
                int f = PickFamily(lively, famCur);
                if (f != famCur) { famNext = f; famK = 0; }
                famAt = t; famEnergy = energy;
            }
        }
        if (famK < 1 && famNext >= 0)
        {
            famK = Math.Min(1, famK + 0.012f);   // about two seconds of cross-fade
            if (famK >= 1) { famCur = famNext; famNext = -1; }
        }
    }

    void DrawEdges(Graphics g, int W, int H, double t)
    {
        float neon = Math.Clamp((energy - 0.35f) / 0.35f, 0, 1);
        UpdateFamily(t);
        // the three colours of the current family (cross-fading into the next one), with a hint of the album's colour
        Color P(int i, float k)
        {
            var c = Families[famCur].c[i];
            if (famNext >= 0) c = Look.Mix(c, Families[famNext].c[i], famK);
            c = Look.Mix(c, c1, 0.12f);
            return Look.Mix(c, Color.White, 0.10f * neon * k);
        }
        void Edge(int side, float raw, double phase)
        {
            float k = (float)Math.Pow(Math.Clamp(raw * 1.15f, 0, 1), 0.8);
            if (k < 0.03f) return;
            bool horiz = side is 0 or 2;
            float span = horiz ? W : H;
            float len = span * (0.40f + 0.50f * k);
            float centre = (float)(span * (0.5 + 0.16 * Math.Sin(t * (0.16 + side * 0.03) + phase)));
            float depth = (22 + 80 * k) * s;
            float peak = 60 + 95 * k + 25 * neon * k;          // medium: never a wash of colour
            // which way the colours run along this edge drifts slowly
            float flow = (float)((t * 0.08 + phase * 0.3) % 1.0);
            int i0 = (int)(flow * 3) % 3;
            var c0 = P(i0, k); var cm = P((i0 + 1) % 3, k); var c2 = P((i0 + 2) % 3, k);
            PointF a, b;
            switch (side)
            {
                case 0: a = new(centre - len / 2, 0); b = new(centre + len / 2, 0); break;
                case 2: a = new(centre - len / 2, H); b = new(centre + len / 2, H); break;
                case 1: a = new(W, centre - len / 2); b = new(W, centre + len / 2); break;
                default: a = new(0, centre - len / 2); b = new(0, centre + len / 2); break;
            }
            ColorBlend Blend(float alpha) => new()
            {
                Positions = new[] { 0f, 0.25f, 0.5f, 0.75f, 1f },
                Colors = new[] { Color.FromArgb(0, c0), Color.FromArgb((int)(alpha * 0.8f), c0), Color.FromArgb((int)alpha, cm), Color.FromArgb((int)(alpha * 0.8f), c2), Color.FromArgb(0, c2) },
            };
            // the band: thin slices from the edge inwards, each fainter, so it fades smoothly into the screen
            const int slices = 12;
            float sl = depth / slices;
            for (int j = slices - 1; j >= 0; j--)
            {
                float f = j / (float)slices;
                float al = peak * (float)Math.Pow(1 - f, 2.2);
                if (al < 2) continue;
                using var br = new LinearGradientBrush(a, b, Color.Black, Color.Black) { InterpolationColors = Blend(al) };
                float off = j * sl;
                RectangleF r = side switch
                {
                    0 => new RectangleF(a.X, off, len, sl + 1),
                    2 => new RectangleF(a.X, H - off - sl - 1, len, sl + 1),
                    1 => new RectangleF(W - off - sl - 1, a.Y, sl + 1, len),
                    _ => new RectangleF(off, a.Y, sl + 1, len),
                };
                g.FillRectangle(br, r);
            }
            // a fine bright line right on the edge
            using (var br = new LinearGradientBrush(a, b, Color.Black, Color.Black) { InterpolationColors = Blend(Math.Min(255, 150 + 100 * k)) })
            using (var pen = new Pen(br, 2.2f * s))
                g.DrawLine(pen, a, b);
        }
        Edge(3, eL, 0.0); Edge(1, eR, 2.1); Edge(0, eT, 4.2); Edge(2, eB, 1.3);
    }

    void DrawClock(Graphics g, int W)
    {
        var now = DateTime.Now;
        using (var fd = Theme.Current.MakeFont(11.5f * s, FontStyle.Bold)) using (var b = new SolidBrush(Color.FromArgb(150, 255, 255, 255)))
            g.DrawString(Spaced(now.ToString("dddd  ·  d MMMM").ToUpperInvariant()), fd, b, new RectangleF(0, 38 * s, W, 20 * s), new StringFormat { Alignment = StringAlignment.Center });
        using var fc = ClockFont(92);
        string time = now.ToString("h:mm");
        using (var glow = new SolidBrush(Color.FromArgb(28, c1))) g.DrawString(time, fc, glow, new RectangleF(2 * s, 54 * s, W, 110 * s), new StringFormat { Alignment = StringAlignment.Center });
        using (var b = new SolidBrush(Color.FromArgb(240, 255, 255, 255))) g.DrawString(time, fc, b, new RectangleF(0, 52 * s, W, 110 * s), new StringFormat { Alignment = StringAlignment.Center });
    }
    static string Spaced(string x) => string.Join("\u200A", x.ToCharArray());

    // ---- the music card at the bottom, and the lyric style switcher above it ----
    Bitmap cardArt; string cardArtFor;
    void DrawCard(Graphics g, int W, int H, MediaInfo m, double t)
    {
        float cw = Math.Min(720 * s, W * 0.56f), ch = 104 * s;
        var card = new RectangleF((W - cw) / 2, H - ch - 34 * s, cw, ch);
        using (var path = LayeredWindow.RoundRect(card, 26 * s))
        {
            using (var b = new SolidBrush(Color.FromArgb(150, 12, 12, 18))) g.FillPath(b, path);
            using (var b = new LinearGradientBrush(card, Color.FromArgb(40, c1), Color.FromArgb(10, c2), LinearGradientMode.Horizontal)) g.FillPath(b, path);
            using var pen = new Pen(Color.FromArgb(38, 255, 255, 255), 1); g.DrawPath(pen, path);
        }
        // album art
        var ar = new RectangleF(card.X + 12 * s, card.Y + 12 * s, ch - 24 * s, ch - 24 * s);
        if (cardArtFor != m.art)
        {
            cardArtFor = m.art; cardArt?.Dispose(); cardArt = null;
            try { if (m.art != null) cardArt = new Bitmap(new MemoryStream(Convert.FromBase64String(m.art[(m.art.IndexOf(',') + 1)..]))); } catch { }
        }
        using (var clip = LayeredWindow.RoundRect(ar, 16 * s))
        {
            if (cardArt != null) { var st = g.Save(); g.SetClip(clip, CombineMode.Intersect); g.DrawImage(cardArt, ar); g.Restore(st); }
            else using (var b = new LinearGradientBrush(ar, c1, c2, 45f)) g.FillPath(b, clip);
        }
        // text and progress
        float tx = ar.Right + 16 * s, bw = 34 * s, controlsW = bw * 3 + 20 * s, tw = card.Right - tx - controlsW - 22 * s;
        var nowrap = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using (var f = Theme.Current.MakeFont(16 * s, FontStyle.Bold)) using (var b = new SolidBrush(Color.White)) g.DrawString(m.title, f, b, new RectangleF(tx, card.Y + 16 * s, tw, 24 * s), nowrap);
        using (var f = Theme.Current.MakeFont(12.5f * s)) using (var b = new SolidBrush(Color.FromArgb(170, 255, 255, 255))) g.DrawString(m.artist, f, b, new RectangleF(tx, card.Y + 40 * s, tw, 20 * s), nowrap);
        float py = card.Y + 72 * s;
        using (var b = new SolidBrush(Color.FromArgb(45, 255, 255, 255))) using (var p = LayeredWindow.RoundRect(new RectangleF(tx, py, tw, 4 * s), 2 * s)) g.FillPath(b, p);
        if (m.duration > 0)
        {
            float frac = (float)Math.Clamp(m.LivePosition / m.duration, 0, 1);
            using (var b = new LinearGradientBrush(new RectangleF(tx, py, tw, 4 * s), Look.Mix(c1, Color.White, 0.3f), Look.Mix(c2, Color.White, 0.3f), LinearGradientMode.Horizontal))
            using (var p = LayeredWindow.RoundRect(new RectangleF(tx, py, Math.Max(4 * s, tw * frac), 4 * s), 2 * s)) g.FillPath(b, p);
            using var f = Theme.Current.MakeFont(10.5f * s); using var tb = new SolidBrush(Color.FromArgb(140, 255, 255, 255));
            static string T(double sec) => $"{(int)(sec / 60)}:{(int)(sec % 60):00}";
            g.DrawString(T(m.LivePosition), f, tb, tx, py + 7 * s);
            g.DrawString(T(m.duration), f, tb, new RectangleF(tx, py + 7 * s, tw, 16 * s), new StringFormat { Alignment = StringAlignment.Far });
        }
        // controls
        float bx = card.Right - controlsW - 14 * s, by = card.Y + (ch - bw) / 2;
        void Btn(int i, string icon, string cmd, bool main)
        {
            var r = new RectangleF(bx + i * (bw + 10 * s), by, bw, bw);
            using (var b = new SolidBrush(main ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(r.Contains(lastMouse) ? 50 : 22, 255, 255, 255))) g.FillEllipse(b, r);
            Icons.Draw(g, icon, RectangleF.Inflate(r, -bw * 0.3f, -bw * 0.3f), main ? Color.FromArgb(255, 18, 18, 24) : Color.White);
            hits.Add((r, () => App.Media.Command(cmd)));
        }
        Btn(0, Icons.Prev, "prev", false); Btn(1, m.playing ? Icons.Pause : Icons.Play, "toggle", true); Btn(2, Icons.Next, "next", false);

        // lyric styles, like the options on a story
        using var cf = Theme.Current.MakeFont(11.5f * s, FontStyle.Bold);
        float totalW = 0; var widths = Styles.Select(st => g.MeasureString(st.name, cf).Width + 26 * s).ToArray();
        totalW = widths.Sum() + 8 * s * (Styles.Length - 1);
        float x = (W - totalW) / 2, y = card.Y - 42 * s;
        for (int i = 0; i < Styles.Length; i++)
        {
            var (key, name) = Styles[i];
            var r = new RectangleF(x, y, widths[i], 28 * s);
            bool on = key == Style, hot = r.Contains(lastMouse);
            using (var p = LayeredWindow.RoundRect(r, 14 * s))
            {
                using (var b = new SolidBrush(on ? Color.FromArgb(240, 255, 255, 255) : Color.FromArgb(hot ? 60 : 30, 255, 255, 255))) g.FillPath(b, p);
                if (!on) using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255), 1)) g.DrawPath(pen, p);
            }
            using (var b = new SolidBrush(on ? Color.FromArgb(255, 18, 18, 24) : Color.FromArgb(220, 255, 255, 255)))
                g.DrawString(name, cf, b, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            string k = key; hits.Add((r, () => SetStyle(k)));
            x += widths[i] + 8 * s;
        }
        using (var f = Theme.Current.MakeFont(10 * s)) using (var b = new SolidBrush(Color.FromArgb(80, 255, 255, 255)))
            g.DrawString("Esc hide (music keeps playing)  ·  Space play/pause  ·  ← → skip  ·  Tab or 1–6 lyric style", f, b, new RectangleF(0, H - 24 * s, W, 16 * s), new StringFormat { Alignment = StringAlignment.Center });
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

    static readonly StringFormat Tight = MakeTight();
    static StringFormat MakeTight() { var f = (StringFormat)StringFormat.GenericTypographic.Clone(); f.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces; return f; }

    /// <summary>Each line gets its own straight path at a random angle and place, and every word its own size.
    /// Words are spaced by their real measured width plus a gap, so they never touch.</summary>
    Layout MakeLayout(Graphics g, int idx, int W, int H)
    {
        var words = lines[idx].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int n = words.Length;
        var rnd = new Random(idx * 7919 + n * 31 + (linesFor?.Length ?? 0));
        var size = new float[n]; var wid = new float[n]; var hgt = new float[n];
        for (int i = 0; i < n; i++)
        {
            double r = rnd.NextDouble();
            float px = (float)(r < 0.35 ? 24 + r * 28 : r < 0.8 ? 36 + r * 16 : 56 + r * 22);
            if (words[i].Length >= 7) px *= 1.12f;
            size[i] = px * s;
        }
        float GapOf(int i) => 14 * s + size[i] * 0.14f;   // room for the sung word's small pop
        float Measure()
        {
            float sum = 0;
            for (int i = 0; i < n; i++)
            {
                using var f = Theme.Current.MakeFont(size[i], FontStyle.Bold);
                var sz = g.MeasureString(words[i], f, PointF.Empty, Tight);
                wid[i] = sz.Width; hgt[i] = sz.Height;
                sum += wid[i] + (i > 0 ? Math.Max(GapOf(i - 1), GapOf(i)) : 0);
            }
            return sum;
        }
        // a straight path: mostly gentle tilts, sometimes steep
        double pick = rnd.NextDouble();
        float ang = (float)(pick < 0.5 ? (rnd.NextDouble() - 0.5) * 30 : (rnd.NextDouble() < 0.5 ? -1 : 1) * (18 + rnd.NextDouble() * 22));
        double rad = ang * Math.PI / 180; float cos = (float)Math.Cos(rad), sin = (float)Math.Sin(rad);
        // longest it can be and stay inside the safe area
        float safeW = W * 0.8f, safeH = H * 0.56f;
        float maxLen = Math.Min(safeW / Math.Max(0.01f, Math.Abs(cos)), safeH / Math.Max(0.01f, Math.Abs(sin)));
        float total = Measure();
        if (total > maxLen) { float k = maxLen / total; for (int i = 0; i < n; i++) size[i] = Math.Max(16 * s, size[i] * k); total = Measure(); }
        // centre somewhere that keeps the whole line on screen
        float hx = Math.Abs(cos) * total / 2, hy = Math.Abs(sin) * total / 2;
        float cxMin = W * 0.1f + hx, cxMax = W * 0.9f - hx, cyMin = H * 0.2f + hy, cyMax = H * 0.76f - hy;
        float cx = cxMin < cxMax ? cxMin + (float)rnd.NextDouble() * (cxMax - cxMin) : W / 2f;
        float cy = cyMin < cyMax ? cyMin + (float)rnd.NextDouble() * (cyMax - cyMin) : H * 0.48f;
        var lay = new Layout { Words = words, Pos = new PointF[n], Angle = new float[n], Size = size };
        float d = -total / 2;
        for (int i = 0; i < n; i++)
        {
            float c = d + wid[i] / 2;
            lay.Pos[i] = new PointF(cx + cos * c, cy + sin * c);
            lay.Angle[i] = ang;
            d += wid[i] + (i + 1 < n ? Math.Max(GapOf(i), GapOf(i + 1)) : 0);
        }
        return lay;
    }

    // ---- lyrics: the line being sung, and how far into it we are ----
    (int idx, double wordsF, string[] words) Now(double pos)
    {
        int idx = -1;
        for (int i = 0; i < lines.Count; i++) { if (lines[i].Time <= pos) idx = i; else break; }
        if (idx < 0) return (-1, 0, null);
        var words = lines[idx].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double end = idx + 1 < lines.Count ? lines[idx + 1].Time : lines[idx].Time + 5;
        double len = Math.Min(end - lines[idx].Time, 7);
        double prog = len <= 0 ? 1 : Math.Clamp((pos - lines[idx].Time) / len, 0, 1);
        return (idx, prog * words.Length, words);
    }

    string LineText(int i) => i >= 0 && i < lines.Count ? lines[i].Text : "";

    void DrawLyrics(Graphics g, double pos, RectangleF area)
    {
        var (idx, wf, words) = Now(pos);
        if (idx < 0 || words.Length == 0) { Center(g, "♪", 40, 150, area.Y + area.Height / 2 - 30 * s, false); return; }
        int shown = Math.Clamp((int)Math.Floor(wf) + 1, 1, words.Length);
        switch (Style)
        {
            case "spotlight": Spotlight(g, area, idx, words, wf); break;
            case "typewriter": Typewriter(g, area, idx, words, shown); break;
            case "stack": Stack(g, area, words, shown, wf); break;
            case "flow": DrawLine(g, idx, wf / Math.Max(1, words.Length), 1, (int)area.Width, (int)area.Height, area); break;
            case "minimal": Minimal(g, area, words, shown, wf); break;
            case "vibe": Vibe(g, area, idx, words, wf); break;
            default: Reel(g, area, idx, words, shown, wf); break;
        }
        foreach (var k in layouts.Keys.Where(k => k < idx - 1 || k > idx + 1).ToList()) layouts.Remove(k);
    }

    // ---- Vibe: one word at a time, huge, punching in on the beat, with the words just sung stacked small above it
    //      and streaks of light rushing out from the middle, faster and brighter the harder the song hits ----
    struct Streak { public float a, d, v, len; }
    readonly Streak[] streaks = new Streak[70];
    bool streaksReady; DateTime lastVibe = DateTime.Now;
    int vibeLine = -1, vibeWord = -1; DateTime vibeAt = DateTime.Now; string vibeOld; PointF vibeOldAt; float vibeOldSize;
    static string vibeFamily;
    Font VibeFont(float px)
    {
        if (vibeFamily == null)
        {
            vibeFamily = "";
            foreach (var f in new[] { "Segoe UI Black", "Arial Black", "Segoe UI Variable Display" })
                try { using var ff = new FontFamily(f); vibeFamily = f; break; } catch { }
        }
        if (vibeFamily == "") return Theme.Current.MakeFont(px, FontStyle.Bold);
        return new Font(vibeFamily, px, vibeFamily == "Segoe UI Variable Display" ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    }

    void Vibe(Graphics g, RectangleF area, int idx, string[] words, double wf)
    {
        var now = DateTime.Now;
        float dt = (float)Math.Min(0.1, (now - lastVibe).TotalSeconds); lastVibe = now;
        float cx = area.X + area.Width / 2, cy = area.Y + area.Height * 0.56f;

        // which word is being sung: longer words get a little more time
        int n = words.Length;
        double prog = wf / Math.Max(1, n), tot = words.Sum(w => w.Length + 2.0), acc = 0; int cur = n - 1;
        for (int i = 0; i < n; i++) { acc += (words[i].Length + 2.0) / tot; if (prog < acc) { cur = i; break; } }

        // light streaks rushing outwards
        var rnd = jitter;
        float maxD = (float)Math.Sqrt(Width * Width + Height * Height) / 2;
        if (!streaksReady)
        {
            for (int i = 0; i < streaks.Length; i++) streaks[i] = new Streak { a = (float)(rnd.NextDouble() * Math.PI * 2), d = (float)(rnd.NextDouble() * maxD), v = 0.6f + (float)rnd.NextDouble(), len = 0.5f + (float)rnd.NextDouble() };
            streaksReady = true;
        }
        float drive = 0.25f + level * 1.4f + flash * 1.6f;
        using (var pen = new Pen(Color.White, 1.3f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            for (int i = 0; i < streaks.Length; i++)
            {
                ref var st = ref streaks[i];
                st.d += st.v * drive * 520 * s * dt * (0.35f + st.d / maxD);
                if (st.d > maxD) { st.d = 60 * s + (float)rnd.NextDouble() * 140 * s; st.a = (float)(rnd.NextDouble() * Math.PI * 2); st.v = 0.6f + (float)rnd.NextDouble(); }
                float near = st.d / maxD, L = (10 + 70 * st.len * drive) * s * (0.3f + near);
                float ca = (float)Math.Cos(st.a), sa = (float)Math.Sin(st.a) * 0.62f;
                int alpha = (int)Math.Clamp((40 + 160 * Math.Min(1, drive * 0.6f)) * Math.Min(1, near * 3), 0, 230);
                if (alpha < 6) continue;
                pen.Color = Color.FromArgb(alpha, 255, 255, 255);
                g.DrawLine(pen, cx + ca * st.d, cy + sa * st.d, cx + ca * (st.d + L), cy + sa * (st.d + L));
            }

        // a new word: the old one is thrown off with a blur trail
        if (idx != vibeLine || cur != vibeWord)
        {
            if (vibeWord >= 0) { vibeOld = vibeLineWords != null && vibeWord < vibeLineWords.Length ? vibeLineWords[vibeWord] : null; vibeOldAt = new PointF(cx, cy); vibeOldSize = bigPx; }
            vibeLine = idx; vibeWord = cur; vibeAt = now; vibeLineWords = words;
        }
        double age = (now - vibeAt).TotalSeconds;

        // the words just sung, small, stacked above
        using (var f1 = VibeFont(30 * s)) using (var f2 = VibeFont(22 * s))
        {
            for (int k = 1; k <= 2 && cur - k >= 0; k++)
            {
                var f = k == 1 ? f1 : f2;
                string w = words[cur - k];
                var sz = g.MeasureString(w, f, PointF.Empty, Tight);
                float side = ((cur - k) % 2 == 0 ? -1 : 1) * (18 + 26 * k) * s;
                float y = cy - (60 + 40 * k) * s * (bigPx / (110 * s)) - (float)(Math.Min(1, age * 6) * 6 * s);
                using var b = new SolidBrush(Color.FromArgb(k == 1 ? 200 : 110, 255, 255, 255));
                g.DrawString(w, f, b, cx - sz.Width / 2 + side, y - sz.Height / 2, Tight);
            }
        }

        // the outgoing word: falls and stretches away, smeared
        if (vibeOld != null && age < 0.22)
        {
            float k = (float)(age / 0.22);
            using var f = VibeFont(vibeOldSize * (1 + 0.15f * k));
            var sz = g.MeasureString(vibeOld, f, PointF.Empty, Tight);
            for (int j = 0; j < 6; j++)
            {
                float off = (k * 90 + j * 9 * (1 + k * 2)) * s;
                using var b = new SolidBrush(Color.FromArgb((int)(120 * (1 - k) * (1 - j / 6f)), 255, 255, 255));
                g.DrawString(vibeOld, f, b, vibeOldAt.X - sz.Width / 2, vibeOldAt.Y - sz.Height / 2 + off, Tight);
            }
        }

        // the word being sung: big, punching in, kicked by the beat
        string word = words[cur];
        float fit = area.Width * 0.8f;
        bigPx = 118 * s;
        using (var probe = VibeFont(bigPx)) { float w0 = g.MeasureString(word, probe, PointF.Empty, Tight).Width; if (w0 > fit) bigPx *= fit / w0; }
        float pop = (float)Math.Clamp(age / 0.16, 0, 1);
        float scale = 1.32f - 0.32f * (float)(1 - Math.Pow(1 - pop, 3)) + flash * 0.06f;
        using (var f = VibeFont(bigPx * scale))
        {
            var sz = g.MeasureString(word, f, PointF.Empty, Tight);
            float x = cx - sz.Width / 2, y = cy - sz.Height / 2 - (1 - pop) * 26 * s;
            // arrival smear, then a soft glow
            if (pop < 1)
                for (int j = 1; j <= 4; j++)
                    using (var b = new SolidBrush(Color.FromArgb((int)(70 * (1 - pop) / j), 255, 255, 255)))
                        g.DrawString(word, f, b, x, y - j * 12 * s * (1 - pop), Tight);
            using (var glow = new SolidBrush(Color.FromArgb((int)(40 + 50 * flash), c1)))
            { g.DrawString(word, f, glow, x - 3 * s, y + 3 * s, Tight); g.DrawString(word, f, glow, x + 3 * s, y - 2 * s, Tight); }
            using var wb = new SolidBrush(Color.FromArgb((int)(255 * Math.Min(1, 0.35 + pop)), 255, 255, 255));
            g.DrawString(word, f, wb, x, y, Tight);
        }
    }
    string[] vibeLineWords; float bigPx = 118;

    /// <summary>The reel look: a constellation. Each sung word becomes a star scattered over the screen, joined to the
    /// one before by a thin line drawn as it's sung; two lines of the song build one constellation, then it starts afresh.</summary>
    void Reel(Graphics g, RectangleF area, int idx, string[] words, int shown, double wf)
    {
        int page = idx / 2, first = page * 2;
        // every word of this page, in order, with where it sits
        var all = new List<string>(); int curAt;
        if (idx > first) all.AddRange(LineText(first).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        int offset = all.Count;
        all.AddRange(words);
        int n = words.Length;
        double prog = wf / Math.Max(1, n), tot = words.Sum(w => w.Length + 2.0), acc = 0; int cur = n - 1;
        for (int i = 0; i < n; i++) { acc += (words[i].Length + 2.0) / tot; if (prog < acc) { cur = i; break; } }
        curAt = offset + cur;
        double into = 0; { double a0 = 0; for (int i = 0; i < cur; i++) a0 += (words[i].Length + 2.0) / tot; double span = (words[cur].Length + 2.0) / tot; into = Math.Clamp((prog - a0) / Math.Max(1e-6, span), 0, 1); }

        // scattered positions, the same every frame for this page, kept apart from each other
        if (reelPage != page || reelPts == null || reelPts.Length < all.Count)
        {
            var rnd = new Random(page * 7919 + 17);
            var pts = new List<PointF>();
            float x0 = area.X + area.Width * 0.06f, x1 = area.Right - area.Width * 0.06f, y0 = area.Y + area.Height * 0.12f, y1 = area.Bottom - area.Height * 0.12f;
            float minD = Math.Min(area.Width, area.Height) * 0.11f;
            for (int i = 0; i < Math.Max(all.Count, 40); i++)
            {
                PointF best = default; float bestD = -1;
                for (int tries = 0; tries < 24; tries++)
                {
                    var c = new PointF(x0 + (float)rnd.NextDouble() * (x1 - x0), y0 + (float)rnd.NextDouble() * (y1 - y0));
                    float d = pts.Count == 0 ? 9999 : pts.Min(q => (float)Math.Sqrt((q.X - c.X) * (q.X - c.X) + (q.Y - c.Y) * (q.Y - c.Y)));
                    if (d > bestD) { bestD = d; best = c; }
                    if (d > minD * 1.6f) break;
                }
                pts.Add(best);
            }
            reelPts = pts.ToArray(); reelPage = page;
        }
        var P = reelPts;

        // the lines: each one is drawn out towards the next star as that word is sung
        using (var pen = new Pen(Color.FromArgb(150, 255, 255, 255), 1.0f * s))
            for (int i = 1; i <= curAt; i++)
            {
                var a1 = P[i - 1]; var b1 = P[i];
                float k = i == curAt ? (float)Math.Min(1, into * 3.5) : 1;
                var e = new PointF(a1.X + (b1.X - a1.X) * k, a1.Y + (b1.Y - a1.Y) * k);
                pen.Color = Color.FromArgb(i > curAt - 6 ? 170 : 115, 255, 255, 255);
                g.DrawLine(pen, a1, e);
            }

        using var small = Theme.Current.MakeFont(13 * s);
        using var big = Theme.Current.MakeFont(30 * s, FontStyle.Bold);
        for (int i = 0; i <= curAt; i++)
        {
            var p = P[i]; bool now = i == curAt;
            float pop = now ? (float)Math.Min(1, into * 4) : 1;
            float r = (now ? 9f + 3f * flash : 4.2f) * s * (now ? 0.6f + 0.4f * pop : 1);
            Sparkle(g, p, r, now ? 255 : 215, now);
            string w = all[i];
            var f = now ? big : small;
            var sz = g.MeasureString(w, f, PointF.Empty, Tight);
            float tx = p.X - sz.Width / 2, ty = p.Y + (now ? 12 : 7) * s;
            if (i % 3 == 1 && !now) ty = p.Y - sz.Height - 7 * s;
            tx = Math.Clamp(tx, area.X, area.Right - sz.Width);
            if (now)
                using (var glow = new SolidBrush(Color.FromArgb((int)(60 * pop), c1))) g.DrawString(w, f, glow, tx + 1.5f * s, ty + 1.5f * s, Tight);
            using var wb = new SolidBrush(Color.FromArgb(now ? (int)(110 + 145 * pop) : 175, 255, 255, 255));
            g.DrawString(w, f, wb, tx, ty, Tight);
        }
    }
    int reelPage = -1; PointF[] reelPts;

    /// <summary>A four-pointed star of light.</summary>
    void Sparkle(Graphics g, PointF c, float r, int alpha, bool glow)
    {
        if (glow)
            using (var gb = new SolidBrush(Color.FromArgb(alpha / 6, 255, 255, 255))) g.FillEllipse(gb, c.X - r * 1.4f, c.Y - r * 1.4f, r * 2.8f, r * 2.8f);
        float w = r * 0.28f;
        var pts = new[] { new PointF(c.X, c.Y - r), new PointF(c.X + w, c.Y - w), new PointF(c.X + r, c.Y), new PointF(c.X + w, c.Y + w),
                          new PointF(c.X, c.Y + r), new PointF(c.X - w, c.Y + w), new PointF(c.X - r, c.Y), new PointF(c.X - w, c.Y - w) };
        using var b = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));
        g.FillPolygon(b, pts);
    }

    /// <summary>Centre stage: the whole line, big, lighting up word by word; the lines around it are soft.</summary>
    void Spotlight(Graphics g, RectangleF area, int idx, string[] words, double wf)
    {
        using var big = Theme.Current.MakeFont(46 * s, FontStyle.Bold);
        using var side = Theme.Current.MakeFont(20 * s);
        float maxW = area.Width * 0.8f, gap = 14 * s;
        var widths = words.Select(w => g.MeasureString(w, big, PointF.Empty, Tight).Width).ToArray();
        var rows = new List<List<int>> { new() }; float rw = 0;
        for (int i = 0; i < words.Length; i++)
        {
            if (rw > 0 && rw + gap + widths[i] > maxW) { rows.Add(new()); rw = 0; }
            rows[^1].Add(i); rw += (rw > 0 ? gap : 0) + widths[i];
        }
        float lh = 62 * s, total = rows.Count * lh, y = area.Y + (area.Height - total) / 2;
        using (var pb = new SolidBrush(Color.FromArgb(80, 255, 255, 255)))
            g.DrawString(LineText(idx - 1), side, pb, new RectangleF(area.X, y - 50 * s, area.Width, 30 * s), new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        foreach (var row in rows)
        {
            float w = row.Sum(i => widths[i]) + gap * (row.Count - 1), x = area.X + (area.Width - w) / 2;
            foreach (var i in row)
            {
                float lit = (float)Math.Clamp(wf - i, 0, 1);
                using var b = new SolidBrush(Color.FromArgb((int)(70 + 185 * lit), 255, 255, 255));
                g.DrawString(words[i], big, b, x, y, Tight);
                x += widths[i] + gap;
            }
            y += lh;
        }
        using (var nb = new SolidBrush(Color.FromArgb(55, 255, 255, 255)))
            g.DrawString(LineText(idx + 1), side, nb, new RectangleF(area.X, y + 16 * s, area.Width, 30 * s), new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
    }

    /// <summary>Typed out as it's sung, with a blinking cursor.</summary>
    void Typewriter(Graphics g, RectangleF area, int idx, string[] words, int shown)
    {
        Font F(float px) { try { return new Font("Consolas", px * s, FontStyle.Regular, GraphicsUnit.Pixel); } catch { return Theme.Current.MakeFont(px * s); } }
        using var f = F(40); using var fp = F(18);
        float x = area.X + area.Width * 0.06f, y = area.Y + area.Height * 0.42f;
        using (var pb = new SolidBrush(Color.FromArgb(85, 255, 255, 255))) g.DrawString(LineText(idx - 1), fp, pb, new RectangleF(x, y - 40 * s, area.Width * 0.88f, 26 * s), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        string text = string.Join(" ", words.Take(shown));
        bool blink = DateTime.Now.Millisecond < 550;
        var box = new RectangleF(x, y, area.Width * 0.88f, area.Height * 0.55f);
        using (var b = new SolidBrush(Color.FromArgb(245, 255, 255, 255))) g.DrawString(text + (blink ? "▍" : " "), f, b, box);
        using (var ab = new SolidBrush(Color.FromArgb(160, c1))) g.FillRectangle(ab, x, y - 8 * s, 34 * s, 3 * s);
    }

    /// <summary>Stacked words, one per row, the newest on a colour highlight, like a story sticker.</summary>
    void Stack(Graphics g, RectangleF area, string[] words, int shown, double wf)
    {
        int from = Math.Max(0, shown - 5);
        float y = area.Y + area.Height * 0.12f, cx = area.X + area.Width / 2;
        for (int i = from; i < shown; i++)
        {
            bool cur = i == shown - 1;
            float px = cur ? 64 : (i % 2 == 0 ? 34 : 42);
            using var f = Theme.Current.MakeFont(px * s, FontStyle.Bold);
            string w = words[i].ToUpperInvariant();
            var sz = g.MeasureString(w, f, PointF.Empty, Tight);
            var r = new RectangleF(cx - sz.Width / 2 - 14 * s, y, sz.Width + 28 * s, sz.Height + 8 * s);
            if (cur)
            {
                float age = (float)Math.Clamp((wf - i) * 3, 0, 1);
                using var p = LayeredWindow.RoundRect(r, 10 * s);
                using var hb = new SolidBrush(Color.FromArgb((int)(230 * Math.Max(0.4f, age)), Look.Mix(c1, Color.White, 0.1f)));
                g.FillPath(hb, p);
            }
            using (var b = new SolidBrush(cur ? Color.FromArgb(255, 15, 15, 20) : Color.FromArgb(200, 255, 255, 255)))
                g.DrawString(w, f, b, r, new StringFormat(Tight) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            y += r.Height + 6 * s;
        }
    }

    /// <summary>Quiet: just the line, small, fading in word by word.</summary>
    void Minimal(Graphics g, RectangleF area, string[] words, int shown, double wf)
    {
        using var f = Theme.Current.MakeFont(26 * s);
        float gap = 9 * s;
        var widths = words.Select(w => g.MeasureString(w, f, PointF.Empty, Tight).Width).ToArray();
        float total = widths.Sum() + gap * (words.Length - 1), x = area.X + (area.Width - Math.Min(total, area.Width)) / 2, y = area.Y + area.Height / 2 - 16 * s;
        for (int i = 0; i < shown; i++)
        {
            float age = (float)Math.Clamp((wf - i) * 2, 0, 1);
            using var b = new SolidBrush(Color.FromArgb((int)(240 * Math.Max(0.15f, age)), 255, 255, 255));
            g.DrawString(words[i], f, b, x, y + (1 - age) * 8 * s, Tight);
            x += widths[i] + gap;
        }
    }

    void DrawLine(Graphics g, int idx, double progress, double fade, int W, int H, RectangleF area)
    {
        string text = lines[idx].Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!layouts.TryGetValue(idx, out var lay)) layouts[idx] = lay = MakeLayout(g, idx, (int)area.Width, (int)area.Height);
        int n = lay.Words.Length;
        double wordsF = Math.Clamp(progress * n, 0, n);
        int shown = Math.Clamp((int)Math.Floor(wordsF) + 1, 1, n);
        var st0 = g.Save();
        g.TranslateTransform(area.X, area.Y);
        for (int i = 0; i < shown; i++)
        {
            bool current = i == shown - 1;
            float age = current ? (float)Math.Clamp((wordsF - i) * 3, 0, 1) : 1;
            int wa = (int)((current ? 255 : 225) * (0.25f + 0.75f * age));
            var st = g.Save();
            g.TranslateTransform(lay.Pos[i].X, lay.Pos[i].Y);
            g.RotateTransform(lay.Angle[i]);
            using var f = Theme.Current.MakeFont(lay.Size[i], FontStyle.Bold);
            var box = new RectangleF(-800 * s, -150 * s, 1600 * s, 300 * s);
            var sf = (StringFormat)Tight.Clone(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
            using (var wb = new SolidBrush(Color.FromArgb(wa, current ? Look.Mix(Color.White, c1, 0.18f) : Color.White))) g.DrawString(lay.Words[i], f, wb, box, sf);
            sf.Dispose();
            g.Restore(st);
        }
        g.Restore(st0);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideMusic(); return; }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing) { if (disposing) { frame.Dispose(); resync.Dispose(); bg?.Dispose(); screenBlur?.Dispose(); } base.Dispose(disposing); }
}
