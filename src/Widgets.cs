using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>Desktop widgets: clock, weather, system and calendar cards made of frosted glass.
/// They sit under every window, ignore clicks, follow Windows' light/dark mode, and redraw once a
/// minute (system numbers every few seconds, and only while you're looking at the desktop).</summary>
public class DesktopWidget : LayeredWindow
{
    readonly Timer timer = new() { Interval = 1000 };
    readonly StatsSampler stats = new();
    string lastKey = "";
    DateTime statsAt;

    public DesktopWidget()
    {
        Text = "Stella UI Widgets";
        TopMost = false;
        timer.Tick += (_, _) => { StayDown(); Render(false); };
        App.Weather.Updated += _ => Render(true);
        Theme.Changed += () => Render(true);
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle &= ~(int)WS_EX_TOPMOST; cp.ExStyle |= 0x08000000 /*WS_EX_NOACTIVATE*/ | 0x20 /*TRANSPARENT: clicks go to the desktop*/; return cp; }
    }

    // sit just above the desktop: under every app, but over the wallpaper and icons layer
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0046 /*WM_WINDOWPOSCHANGING*/)
        {
            var wp = System.Runtime.InteropServices.Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
            if ((wp.flags & 0x0004u) == 0 /*z-order is changing*/)
            {
                var slot = DesktopSlot();
                if (slot == Handle) wp.flags |= 0x0004u; else wp.hwndInsertAfter = slot;
                System.Runtime.InteropServices.Marshal.StructureToPtr(wp, m.LParam, false);
            }
        }
        base.WndProc(ref m);
    }

    /// <summary>The window ours should go right under, so that ours ends up directly above the desktop.</summary>
    IntPtr DesktopSlot()
    {
        var desk = FindWindow("Progman", null);
        if (desk == IntPtr.Zero) return (IntPtr)1;
        // step over the desktop's own helper windows (and ours) that sit just above it
        var x = desk;
        for (int i = 0; i < 8; i++)
        {
            var prev = GetWindow(x, 3 /*GW_HWNDPREV*/);
            if (prev == IntPtr.Zero) break;
            if (prev == Handle) return Handle;           // already in place
            if (ClassOf(prev) == "WorkerW") { x = prev; continue; }
            if ((GetExStyle(prev) & 0x8) != 0) return HWND_NOTOPMOST;   // nothing normal above: top of the normal band is fine
            return prev;
        }
        return HWND_NOTOPMOST;
    }

    /// <summary>Widgets belong on the desktop: if anything lifted them above an app, push them back under every window.</summary>
    void StayDown()
    {
        if (!IsHandleCreated || !Visible) return;
        var slot = DesktopSlot();
        if (slot == Handle) return;
        SetWindowPos(Handle, slot, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200 /*NOOWNERZORDER*/);
    }

    public void Apply()
    {
        bool want = App.Settings.DesktopWidget && Theme.Current.Widget;
        if (!want) { timer.Stop(); Hide(); return; }
        if (!IsHandleCreated) CreateHandle();
        Show();
        StayDown();
        timer.Start();
        stats.Sample();
        Render(true);
    }

    static bool DesktopInFront()
    {
        string c = ClassOf(GetForegroundWindow());
        return c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd";
    }

    void Render(bool force)
    {
        if (!Visible) return;
        var now = DateTime.Now;
        if ((now - statsAt).TotalSeconds > (DesktopInFront() ? 4 : 60)) { statsAt = now; stats.Sample(); }
        var w = App.Weather.Current;
        var power = SystemInformation.PowerStatus;
        int batt = power.BatteryChargeStatus == BatteryChargeStatus.NoSystemBattery ? -1 : (int)Math.Round(power.BatteryLifePercent * 100);
        string key = $"{now:yyyyMMddHHmm}|{w?.temp}|{w?.code}|{Theme.Current.WidgetCorner}|{Theme.Current.AccentColor.ToArgb()}|{Theme.Current.IsLight}|{(int)stats.Cpu / 5}|{(int)stats.Mem}|{batt}";
        if (!force && key == lastKey) return;
        lastKey = key;

        var scr = Screen.PrimaryScreen.Bounds;
        float s = DpiScaleAt(new Point(scr.Left + 10, scr.Top + 10));
        var t = Theme.Current;
        int W = (int)(316 * s), H = (int)(486 * s), m = (int)(24 * s);
        int barH = App.Settings.MenuBar && !App.Settings.BarAutoHide ? (int)(t.BarHeight * s) : 0;
        int x = t.WidgetCorner.Contains("left") ? scr.Left + m : scr.Right - W - m;
        int y = t.WidgetCorner.Contains("bottom") ? scr.Bottom - H - (int)(100 * s) : scr.Top + barH + m + (int)(8 * s);
        Bounds = new Rectangle(x, y, W, H);

        using var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            float gap = 12 * s, col = (W - gap - 4 * s) / 2f;
            var clock = new RectangleF(2 * s, 2 * s, W - 4 * s, 104 * s);
            var weather = new RectangleF(2 * s, clock.Bottom + gap, col, 150 * s);
            var sys = new RectangleF(weather.Right + gap, clock.Bottom + gap, col, 150 * s);
            var cal = new RectangleF(2 * s, weather.Bottom + gap, W - 4 * s, H - weather.Bottom - gap - 4 * s);
            foreach (var c in new[] { clock, weather, sys, cal }) Glass(g, c, s);

            var text = t.TextColor;
            using var fg = new SolidBrush(text);
            using var soft = new SolidBrush(Color.FromArgb(165, text));
            var nowrap = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

            // clock
            using (var big = t.MakeFont(50 * s)) g.DrawString(now.ToString("h:mm"), big, fg, clock.X + 14 * s, clock.Y + 6 * s);
            using (var f = t.MakeFont(14 * s, FontStyle.Bold)) g.DrawString(now.ToString("dddd"), f, fg, new RectangleF(clock.X, clock.Y + 22 * s, clock.Width - 16 * s, 22 * s), new StringFormat(nowrap) { Alignment = StringAlignment.Far });
            using (var f = t.MakeFont(13 * s)) g.DrawString(now.ToString("d MMMM yyyy"), f, soft, new RectangleF(clock.X, clock.Y + 44 * s, clock.Width - 16 * s, 20 * s), new StringFormat(nowrap) { Alignment = StringAlignment.Far });

            // weather
            if (w != null)
            {
                using (var f = t.MakeFont(12.5f * s, FontStyle.Bold)) g.DrawString(string.IsNullOrEmpty(w.city) ? "Weather" : w.city, f, fg, new RectangleF(weather.X + 14 * s, weather.Y + 12 * s, weather.Width - 50 * s, 18 * s), nowrap);
                MenuBarWindow.DrawWeatherGlyph(g, w.Category, w.isDay, new RectangleF(weather.Right - 40 * s, weather.Y + 10 * s, 28 * s, 28 * s));
                using (var f = t.MakeFont(40 * s)) g.DrawString($"{WeatherInfo.R(w.temp)}°", f, fg, weather.X + 10 * s, weather.Y + 36 * s);
                using (var f = t.MakeFont(12 * s)) g.DrawString(w.Description, f, soft, new RectangleF(weather.X + 14 * s, weather.Bottom - 46 * s, weather.Width - 20 * s, 18 * s), nowrap);
                if (w.hi != null) using (var f = t.MakeFont(12 * s)) g.DrawString($"H {WeatherInfo.R(w.hi.Value)}°  L {WeatherInfo.R(w.lo ?? 0)}°", f, soft, new RectangleF(weather.X + 14 * s, weather.Bottom - 28 * s, weather.Width - 20 * s, 18 * s), nowrap);
            }
            else using (var f = t.MakeFont(12.5f * s)) g.DrawString("Getting the weather…", f, soft, new RectangleF(weather.X + 14 * s, weather.Y + 14 * s, weather.Width - 20 * s, 40 * s));

            // system rings
            double disk = -1;
            try { var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\"); disk = 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize; } catch { }
            var rings = new (string label, double v)[] { ("CPU", stats.Cpu), ("Memory", stats.Mem), (batt >= 0 ? "Battery" : "Disk", batt >= 0 ? batt : disk), ("Disk", batt >= 0 ? disk : -1) };
            float rw = sys.Width / 2, rh = sys.Height / 2;
            for (int i = 0; i < 4; i++)
            {
                var (label, v) = rings[i];
                if (v < 0) continue;
                float cx = sys.X + rw * (i % 2) + rw / 2, cy = sys.Y + rh * (i / 2) + rh / 2 - 6 * s, rad = 20 * s;
                using (var p = new Pen(t.Ink(t.IsLight ? 30 : 46), 4.5f * s)) g.DrawEllipse(p, cx - rad, cy - rad, rad * 2, rad * 2);
                using (var p = new Pen(label == "Battery" && v <= 20 ? Color.FromArgb(255, 240, 90, 80) : t.AccentColor, 4.5f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    if (v > 0.5) g.DrawArc(p, cx - rad, cy - rad, rad * 2, rad * 2, -90, (float)(360 * Math.Clamp(v / 100, 0, 1)));
                using (var f = t.MakeFont(11 * s, FontStyle.Bold)) g.DrawString($"{v:0}", f, fg, new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2), new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                using (var f = t.MakeFont(10.5f * s)) g.DrawString(label, f, soft, new RectangleF(cx - rw / 2, cy + rad + 3 * s, rw, 16 * s), new StringFormat { Alignment = StringAlignment.Center });
            }

            // calendar
            DrawCalendar(g, cal, s, now, fg, soft);
        }
        SetBitmap(bmp, Location);
    }

    void Glass(Graphics g, RectangleF r, float s)
    {
        var t = Theme.Current;
        using var path = RoundRect(r, 20 * s);
        // soft shadow
        for (int i = 3; i >= 1; i--)
            using (var sp = RoundRect(new RectangleF(r.X - i * 0.5f * s, r.Y + i * 0.8f * s, r.Width + i * s, r.Height + i * 0.6f * s), 20 * s))
            using (var sb = new SolidBrush(Color.FromArgb(10, 0, 0, 0))) g.FillPath(sb, sp);
        var onScreen = new Rectangle(Left + (int)r.X, Top + (int)r.Y, (int)r.Width, (int)r.Height);
        bool glass = Look.DrawGlass(g, r, onScreen, path);
        var tint = t.IsLight ? Color.FromArgb(glass ? 130 : 200, 250, 250, 252) : Color.FromArgb(glass ? 105 : 190, 14, 16, 22);
        if (!t.Auto) tint = Color.FromArgb(glass ? Math.Min(150, (int)t.PanelColor.A) : 210, t.PanelColor);
        using (var b = new SolidBrush(tint)) g.FillPath(b, path);
        using (var pen = new Pen(Color.FromArgb(t.IsLight ? 120 : 40, 255, 255, 255), 1)) g.DrawPath(pen, path);
    }

    void DrawCalendar(Graphics g, RectangleF r, float s, DateTime now, Brush fg, Brush soft)
    {
        var t = Theme.Current;
        using (var f = t.MakeFont(13.5f * s, FontStyle.Bold)) using (var ab = new SolidBrush(t.AccentColor))
            g.DrawString(now.ToString("MMMM").ToUpperInvariant(), f, ab, r.X + 16 * s, r.Y + 12 * s);
        var culture = CultureInfo.CurrentCulture;
        int firstDow = (int)culture.DateTimeFormat.FirstDayOfWeek;
        float cw = (r.Width - 24 * s) / 7, top = r.Y + 40 * s, ch = (r.Bottom - top - 10 * s) / 7;
        var cf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var head = t.MakeFont(10.5f * s, FontStyle.Bold);
        using var day = t.MakeFont(12 * s);
        for (int i = 0; i < 7; i++)
        {
            string n = culture.DateTimeFormat.AbbreviatedDayNames[(firstDow + i) % 7];
            g.DrawString(n[..Math.Min(2, n.Length)], head, soft, new RectangleF(r.X + 12 * s + i * cw, top, cw, ch), cf);
        }
        var first = new DateTime(now.Year, now.Month, 1);
        int offset = ((int)first.DayOfWeek - firstDow + 7) % 7;
        int days = DateTime.DaysInMonth(now.Year, now.Month);
        for (int d = 1; d <= days; d++)
        {
            int cell = offset + d - 1;
            var cr = new RectangleF(r.X + 12 * s + (cell % 7) * cw, top + ch * (1 + cell / 7), cw, ch);
            if (d == now.Day)
            {
                float dd = Math.Min(cw, ch) * 0.86f;
                using var ab = new SolidBrush(t.AccentColor);
                g.FillEllipse(ab, cr.X + (cw - dd) / 2, cr.Y + (ch - dd) / 2, dd, dd);
                g.DrawString(d.ToString(), day, Brushes.White, cr, cf);
            }
            else g.DrawString(d.ToString(), day, new DateTime(now.Year, now.Month, d).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? soft : fg, cr, cf);
        }
    }

    protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
}
