using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Frost;

/// <summary>Where the "Auto" theme gets its colours: the accent comes from the wallpaper, light or dark comes
/// from Windows' own app mode. Also keeps a small, pre-blurred copy of the wallpaper so the bar, dock and
/// widgets can look like frosted glass without any live blur (no GPU work, nothing redrawn behind them).</summary>
public static class Look
{
    public static bool Light { get; private set; }
    public static Color Accent { get; private set; } = Color.FromArgb(139, 108, 255);
    public static Color Average { get; private set; } = Color.FromArgb(40, 44, 60);
    static Bitmap blurred;            // the wallpaper as it covers the primary screen, at 1/4 size, softened
    static Rectangle screen;
    static readonly object gate = new();
    static string lastKey = "";

    public static bool WindowsLight()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is int v && v == 1; }
        catch { return false; }
    }

    /// <summary>Re-reads the wallpaper and the Windows mode. Heavy part runs off the UI thread; returns true if anything changed.</summary>
    public static async Task<bool> RefreshAsync()
    {
        bool light = WindowsLight();
        string path = Wallpapers.Current();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            var t = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            if (File.Exists(t)) path = t;
        }
        var scr = Screen.PrimaryScreen.Bounds;
        long stamp = 0; try { if (File.Exists(path)) stamp = File.GetLastWriteTimeUtc(path).Ticks; } catch { }
        string key = $"{path}|{stamp}|{scr}";
        bool changed = light != Light;
        Light = light;
        if (key == lastKey) return changed;
        lastKey = key;
        var result = await Task.Run(() => Build(path, scr));
        lock (gate)
        {
            blurred?.Dispose();
            blurred = result.bmp; screen = scr;
            if (result.accent is Color a) Accent = a;
            if (result.avg is Color av) Average = av;
        }
        return true;
    }

    static (Bitmap bmp, Color? accent, Color? avg) Build(string path, Rectangle scr)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return (null, null, null);
            using var fs = File.OpenRead(path);
            using var img = Image.FromStream(fs, false, false);
            // "Fill" placement: scale to cover the screen, crop the middle
            float k = Math.Max(scr.Width / (float)img.Width, scr.Height / (float)img.Height);
            float sw = scr.Width / k, sh = scr.Height / k;
            var src = new RectangleF((img.Width - sw) / 2, (img.Height - sh) / 2, sw, sh);
            int tw = Math.Max(8, scr.Width / 20), th = Math.Max(8, scr.Height / 20);
            using var tiny = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(tiny))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(img, new Rectangle(0, 0, tw, th), src, GraphicsUnit.Pixel);
            }
            var (accent, avg) = Colours(tiny);
            var outBmp = new Bitmap(Math.Max(8, scr.Width / 4), Math.Max(8, scr.Height / 4), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(outBmp))
            using (var ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(tiny, new Rectangle(0, 0, outBmp.Width, outBmp.Height), 0, 0, tw, th, GraphicsUnit.Pixel, ia);
            }
            return (outBmp, accent, avg);
        }
        catch (Exception ex) { App.LogError(ex); return (null, null, null); }
    }

    /// <summary>The wallpaper's most striking colour (lots of it, saturated, not too dark or bright) and its average.</summary>
    static (Color? accent, Color avg) Colours(Bitmap b)
    {
        var w = new double[24]; var r = new double[24]; var gg = new double[24]; var bb = new double[24];
        double ar = 0, ag = 0, ab = 0; int n = 0;
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
            {
                var c = b.GetPixel(x, y);
                ar += c.R; ag += c.G; ab += c.B; n++;
                float sat = c.GetSaturation(), lum = c.GetBrightness();
                double weight = sat * (1 - Math.Abs(lum - 0.5) * 1.6);
                if (weight <= 0.05) continue;
                int bin = (int)(c.GetHue() / 15) % 24;
                w[bin] += weight; r[bin] += c.R * weight; gg[bin] += c.G * weight; bb[bin] += c.B * weight;
            }
        var avg = n == 0 ? Color.FromArgb(40, 44, 60) : Color.FromArgb((int)(ar / n), (int)(ag / n), (int)(ab / n));
        int best = -1; double bw = 0;
        for (int i = 0; i < 24; i++)
        {
            double s = w[i] + 0.5 * (w[(i + 23) % 24] + w[(i + 1) % 24]);   // neighbours count a little
            if (s > bw) { bw = s; best = i; }
        }
        if (best < 0 || w[best] < n * 0.01) return (null, avg);   // a grey picture: keep the default accent
        var raw = Color.FromArgb((int)(r[best] / w[best]), (int)(gg[best] / w[best]), (int)(bb[best] / w[best]));
        return (FromHsl(raw.GetHue(), Math.Max(0.55f, raw.GetSaturation()), 0.62f), avg);
    }

    public static Color FromHsl(float h, float s, float l)
    {
        float c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        float r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
        return Color.FromArgb((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
    }

    public static Color Mix(Color a, Color b, float t) =>
        Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>The accent tuned for the current mode: a bit deeper on light glass so white text on it stays readable.</summary>
    public static Color AccentFor(bool light) => light ? FromHsl(Accent.GetHue(), Math.Max(0.55f, Accent.GetSaturation()), 0.48f) : Accent;

    /// <summary>Paints the softened wallpaper that sits behind <paramref name="screenRect"/> into <paramref name="dest"/>.
    /// Returns false when there's no picture (then callers just use a solid tint).</summary>
    public static bool DrawGlass(Graphics g, RectangleF dest, Rectangle screenRect, GraphicsPath clip = null)
    {
        if (!Theme.Current.Glass) return false;
        lock (gate)
        {
            if (blurred == null || screen.Width == 0) return false;
            float kx = blurred.Width / (float)screen.Width, ky = blurred.Height / (float)screen.Height;
            var src = new RectangleF((screenRect.X - screen.X) * kx, (screenRect.Y - screen.Y) * ky, screenRect.Width * kx, screenRect.Height * ky);
            var st = g.Save();
            if (clip != null) g.SetClip(clip, CombineMode.Intersect);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using var ia = new ImageAttributes(); ia.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(blurred, Rectangle.Round(dest), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            g.Restore(st);
            return true;
        }
    }
}
