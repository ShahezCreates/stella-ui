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

/// <summary>Full-screen music: everything else on the desktop goes away, the edges of the screen glow in the
/// album's colours and pulse with the beat, and the lyrics appear word by word as a constellation.
/// Esc hides it; the song keeps playing. It only draws while it's on screen.</summary>
public class MusicWindow : Form
{
    readonly Timer frame = new() { Interval = 33 };
    readonly Timer resync = new() { Interval = 4000 };
    Bitmap bg; string bgFor;
    Color c1 = Color.FromArgb(120, 140, 255), c2 = Color.FromArgb(255, 120, 200);
    float s = 1, level, avg, flash;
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

    Bitmap MakeBackground(MediaInfo m)
    {
        int W = Math.Max(1, Width), H = Math.Max(1, Height);
        var outBmp = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(outBmp);
        Bitmap art = null;
        try { if (m?.art != null) art = new Bitmap(new MemoryStream(Convert.FromBase64String(m.art[(m.art.IndexOf(',') + 1)..]))); } catch { }
        if (m?.accent is string acc && acc.Split(',') is { Length: 3 } p && int.TryParse(p[0], out var r) && int.TryParse(p[1], out var gg) && int.TryParse(p[2], out var bb))
        {
            c1 = Color.FromArgb(r, gg, bb);
            c2 = Look.FromHsl((c1.GetHue() + 45) % 360, Math.Max(0.6f, c1.GetSaturation()), 0.6f);
        }
        else { c1 = Theme.Current.AccentColor; c2 = Look.FromHsl((c1.GetHue() + 45) % 360, 0.7f, 0.6f); }
        if (art != null)
        {
            using var tiny = new Bitmap(24, 14);
            using (var tg = Graphics.FromImage(tiny)) { tg.InterpolationMode = InterpolationMode.HighQualityBilinear; tg.DrawImage(art, new Rectangle(0, 0, 24, 14), new Rectangle(0, art.Height / 6, art.Width, art.Height * 2 / 3), GraphicsUnit.Pixel); }
            using var ia = new ImageAttributes(); ia.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(tiny, new Rectangle(0, 0, W, H), 0, 0, 24, 14, GraphicsUnit.Pixel, ia);
            art.Dispose();
        }
        else using (var lg = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.FromArgb(255, c1.R / 4, c1.G / 4, c1.B / 4), Color.Black, 60f)) g.FillRectangle(lg, 0, 0, W, H);
        using (var dim = new SolidBrush(Color.FromArgb(185, 4, 4, 8))) g.FillRectangle(dim, 0, 0, W, H);
        // vignette
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(-W * 0.25f, -H * 0.35f, W * 1.5f, H * 1.7f);
            using var pb = new PathGradientBrush(path) { CenterColor = Color.FromArgb(0, 0, 0, 0), SurroundColors = new[] { Color.FromArgb(200, 0, 0, 0) } };
            g.FillRectangle(pb, 0, 0, W, H);
        }
        return outBmp;
    }

    void Step()
    {
        var m = App.Media.Current;
        float p = m?.playing == true ? AudioMeter.Peak() : 0;
        level = Math.Max(p, level * 0.84f);
        avg = avg * 0.95f + p * 0.05f;
        if (p > 0.12f && p > avg * 1.45f) flash = 1;   // a beat
        else flash *= 0.86f;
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

        // ---- glowing edges, in the album's colours, pulsing with the sound ----
        float k = Math.Clamp(level * 0.8f + flash * 0.5f, 0, 1);
        float th = (50 + 170 * k) * s;
        int alpha = (int)(60 + 190 * k);
        Color Edge(double phase) => Look.Mix(c1, c2, (float)((Math.Sin(t * 0.7 + phase) + 1) / 2));
        void Glow(RectangleF r, Color c, LinearGradientMode mode, bool flip)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            var a = Color.FromArgb(alpha, c); var z = Color.FromArgb(0, c);
            using var b = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1), flip ? z : a, flip ? a : z, mode);
            g.FillRectangle(b, r);
        }
        Glow(new RectangleF(0, 0, W, th), Edge(0), LinearGradientMode.Vertical, false);
        Glow(new RectangleF(0, H - th, W, th), Edge(2), LinearGradientMode.Vertical, true);
        Glow(new RectangleF(0, 0, th, H), Edge(1), LinearGradientMode.Horizontal, false);
        Glow(new RectangleF(W - th, 0, th, H), Edge(3), LinearGradientMode.Horizontal, true);
        using (var line = new Pen(Color.FromArgb((int)(120 + 135 * k), Look.Mix(Edge(0), Color.White, 0.5f)), (2 + 3 * k) * s))
            g.DrawRectangle(line, 1, 1, W - 3, H - 3);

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
        if (m.duration > 0) using (var b = new SolidBrush(Color.FromArgb(230, Edge(0)))) g.FillRectangle(b, px, py, (float)(pw * Math.Clamp(m.LivePosition / m.duration, 0, 1)), 3 * s);
        Center(g, (m.playing ? "" : "Paused  ·  ") + "Space play/pause  ·  ← → previous/next  ·  Esc hide (music keeps playing)", 11.5f, 110, py + 12 * s, false);
    }

    void Center(Graphics g, string text, float px, int alpha, float y, bool bold)
    {
        using var f = Theme.Current.MakeFont(px * s, bold ? FontStyle.Bold : FontStyle.Regular);
        using var b = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));
        g.DrawString(text, f, b, new RectangleF(40 * s, y, Width - 80 * s, px * s * 1.6f), new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
    }

    void DrawLyrics(Graphics g, double pos, int W, int H)
    {
        int idx = -1;
        for (int i = 0; i < lines.Count; i++) { if (lines[i].Time <= pos) idx = i; else break; }
        if (idx < 0) { Center(g, "♪", 40, 160, H / 2f - 30 * s, false); return; }
        // the line before fades out behind the current one
        if (idx > 0) DrawLine(g, idx - 1, double.MaxValue, Math.Max(0, 1 - (pos - lines[idx].Time) / 0.8) * 0.35, W, H);
        double end = idx + 1 < lines.Count ? lines[idx + 1].Time : lines[idx].Time + 5;
        double lineLen = Math.Min(end - lines[idx].Time, 7);
        double progress = lineLen <= 0 ? 1 : (pos - lines[idx].Time) / lineLen;
        DrawLine(g, idx, progress, 1, W, H);
    }

    void DrawLine(Graphics g, int idx, double progress, double fade, int W, int H)
    {
        string text = lines[idx].Text;
        if (string.IsNullOrWhiteSpace(text)) { if (fade >= 1) Center(g, "♪", 40, 160, H / 2f - 30 * s, false); return; }
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int n = words.Length;
        int shown = progress >= double.MaxValue / 2 ? n : Math.Clamp((int)Math.Floor(progress * n) + 1, 1, n);
        // where each word sits: a gentle path across the middle of the screen, a little different every line
        var rnd = new Random(idx * 7919 + n);
        var pts = new PointF[n];
        float left = W * 0.16f, right = W * 0.84f, mid = H * 0.5f;
        for (int i = 0; i < n; i++)
        {
            float x = n == 1 ? W / 2f : left + (right - left) * i / (n - 1);
            x += (float)(rnd.NextDouble() - 0.5) * (right - left) / Math.Max(2, n) * 0.6f;
            float y = mid + (float)(Math.Sin(i * 1.3 + idx) * H * 0.12 + (rnd.NextDouble() - 0.5) * H * 0.1);
            pts[i] = new PointF(x, y);
        }
        int a = (int)(255 * fade);
        if (a <= 2) return;
        using (var pen = new Pen(Color.FromArgb(a * 150 / 255, 255, 255, 255), 1.3f * s))
            for (int i = 1; i < shown; i++) g.DrawLine(pen, pts[i - 1], pts[i]);
        using var small = Theme.Current.MakeFont(15 * s);
        using var big = Theme.Current.MakeFont((44 + 10 * flash) * s, FontStyle.Bold);
        using var dot = new SolidBrush(Color.FromArgb(a, 255, 255, 255));
        for (int i = 0; i < shown; i++)
        {
            var p = pts[i];
            g.FillEllipse(dot, p.X - 3 * s, p.Y - 3 * s, 6 * s, 6 * s);
            bool current = i == shown - 1 && fade >= 1 && progress < double.MaxValue / 2;
            if (current)
            {
                // ring and cross marking the word being sung
                float rr = 16 * s;
                using (var ring = new Pen(Color.FromArgb(a, 255, 255, 255), 1.6f * s)) { g.DrawEllipse(ring, p.X - rr, p.Y - rr, rr * 2, rr * 2); g.DrawLine(ring, p.X - rr * 1.5f, p.Y, p.X + rr * 1.5f, p.Y); g.DrawLine(ring, p.X, p.Y - rr * 1.5f, p.X, p.Y + rr * 1.5f); }
                var sz = g.MeasureString(words[i], big);
                float tx = Math.Clamp(p.X - sz.Width / 2, 20 * s, W - sz.Width - 20 * s), ty = p.Y + 20 * s;
                for (int k = 3; k >= 1; k--)
                    using (var glow = new SolidBrush(Color.FromArgb(a / 10, c1))) g.DrawString(words[i], big, glow, tx - k * 1.5f * s, ty - k * s);
                using var wb = new SolidBrush(Color.FromArgb(a, 255, 255, 255));
                g.DrawString(words[i], big, wb, tx, ty);
            }
            else
            {
                using var wb = new SolidBrush(Color.FromArgb(a * 190 / 255, 255, 255, 255));
                g.DrawString(words[i], small, wb, p.X + 6 * s, p.Y - 22 * s);
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideMusic(); return; }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing) { if (disposing) { frame.Dispose(); resync.Dispose(); bg?.Dispose(); } base.Dispose(disposing); }
}
