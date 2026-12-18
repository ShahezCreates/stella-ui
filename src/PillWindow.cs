using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>A small "now playing" pill at the top of the screen while a full-screen app is open.</summary>
public class PillWindow : LayeredWindow
{
    readonly Timer timer = new() { Interval = 66 };
    Bitmap art; string artFor;
    float s; double t;
    public bool WantVisible;

    public PillWindow()
    {
        Text = "Stella Now Playing";
        timer.Tick += (_, _) => { t += 0.066; Render(); };
        MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) App.Media.Command("toggle"); };
        App.Media.Changed += RefreshPill;
    }

    public void RefreshPill()
    {
        var m = App.Media.Current;
        bool show = WantVisible && App.Settings.NowPlayingPill && m != null;
        if (show && !Visible)
        {
            if (!IsHandleCreated) CreateHandle();
            var scr = Screen.PrimaryScreen.Bounds;
            s = DpiScaleAt(new Point(scr.Left + scr.Width / 2, scr.Top + 10));
            Size = new Size((int)(300 * s), (int)(44 * s));
            Location = new Point(scr.Left + (scr.Width - Width) / 2, scr.Top + (int)(6 * s));
            Show();
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            timer.Start();
        }
        else if (!show && Visible) { timer.Stop(); Hide(); }
        if (Visible) Render();
    }

    void Render()
    {
        var m = App.Media.Current;
        if (m == null) return;
        if (artFor != m.art)
        {
            artFor = m.art; art?.Dispose(); art = null;
            try { if (m.art != null) art = new Bitmap(new MemoryStream(Convert.FromBase64String(m.art[(m.art.IndexOf(',') + 1)..]))); } catch { }
        }
        int W = Width, H = Height;
        using var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            var r = new RectangleF(0.5f, 0.5f, W - 1, H - 1);
            using (var p = RoundRect(r, H / 2f)) using (var b = new SolidBrush(Color.FromArgb(240, 12, 13, 18))) g.FillPath(b, p);
            using (var p = RoundRect(r, H / 2f)) using (var pen = new Pen(Color.FromArgb(50, 255, 255, 255), 1)) g.DrawPath(pen, p);
            float pad = 7 * s, a = H - pad * 2;
            var ar = new RectangleF(pad + 2 * s, pad, a, a);
            if (art != null)
            {
                using var clip = RoundRect(ar, a * .28f);
                var st = g.Save(); g.SetClip(clip); g.DrawImage(art, ar); g.Restore(st);
            }
            else using (var b = new SolidBrush(Color.FromArgb(80, 255, 255, 255))) using (var p = RoundRect(ar, a * .28f)) g.FillPath(b, p);

            float tx = ar.Right + 9 * s, barsW = 26 * s, tw = W - tx - barsW - 18 * s;
            using var f1 = UiFont(12.5f * s, FontStyle.Bold);
            using var f2 = UiFont(11f * s);
            using var w1 = new SolidBrush(Color.FromArgb(245, 255, 255, 255));
            using var w2 = new SolidBrush(Color.FromArgb(160, 255, 255, 255));
            var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(m.title, f1, w1, new RectangleF(tx, H / 2f - 15 * s, tw, 17 * s), sf);
            g.DrawString(m.artist, f2, w2, new RectangleF(tx, H / 2f + 1 * s, tw, 15 * s), sf);

            // little equaliser bars in the album's colour
            var col = Color.FromArgb(255, 150, 170, 255);
            if (m.accent is string acc) { var p = acc.Split(','); if (p.Length == 3) col = Color.FromArgb(255, int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2])); }
            using var bb = new SolidBrush(col);
            float bx = W - barsW - 14 * s, bw = 3.2f * s;
            for (int i = 0; i < 4; i++)
            {
                double hgt = m.playing ? 0.35 + 0.65 * Math.Abs(Math.Sin(t * (5 + i * 1.7) + i)) : 0.25;
                float bh = (float)(16 * s * hgt);
                using var p = RoundRect(new RectangleF(bx + i * (bw + 3 * s), H / 2f - bh / 2, bw, bh), bw / 2);
                g.FillPath(bb, p);
            }
        }
        SetBitmap(bmp, Location);
    }

    protected override void Dispose(bool disposing) { if (disposing) { timer.Dispose(); art?.Dispose(); } base.Dispose(disposing); }
}
