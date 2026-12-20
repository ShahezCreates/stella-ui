using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Frost.Native;
using UIA = Interop.UIAutomationClient;

namespace Frost;

/// <summary>One notification read from Windows' own banner.</summary>
public class Toast
{
    public string Key, App, Title, Body;
    public UIA.IUIAutomationElement View, Dismiss;
    public DateTime At = DateTime.Now;
}

/// <summary>Replaces Windows' notification banners with Stella's own: each one bursts out of the notch as a glass card.
/// Windows still gets every notification (they stay in Notification Center); only the banner in the corner is moved out of sight
/// while ours shows, and put back the moment Windows is done with it.</summary>
public static class Notifications
{
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);

    static Timer poll;
    static IntPtr toastWnd;
    static bool active, moved, reading;
    static Point home;
    static DateTime lastRead, lastFind;
    static readonly Dictionary<string, DateTime> seen = new();
    static UIA.IUIAutomation uia;
    static int logs;

    public static void Start()
    {
        if (poll != null) return;
        poll = new Timer { Interval = 120 };
        poll.Tick += (_, _) => { try { Tick(); } catch (Exception ex) { App.LogError(ex); } };
        poll.Start();
    }

    public static void Stop()
    {
        poll?.Stop();
        PutBack();
        NotifyStack.CloseAll();
    }

    static IntPtr Find()
    {
        if (toastWnd != IntPtr.Zero && IsWindow(toastWnd)) return toastWnd;
        if ((DateTime.Now - lastFind).TotalSeconds < 2) return IntPtr.Zero;
        lastFind = DateTime.Now;
        toastWnd = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Windows.UI.Core.CoreWindow", "New notification");
        return toastWnd;
    }

    static DateTime activeAt; static bool shownCard, giveUp;

    static void Tick()
    {
        NotifyStack.Watchdog();
        if (!App.Settings.CoolNotifications) { if (moved) PutBack(); return; }
        var h = Find();
        if (h == IntPtr.Zero) return;
        bool cloaked = DwmGetWindowAttribute(h, 14, out int c, 4) == 0 && c != 0;
        GetWindowRect(h, out var r);
        bool showing = !cloaked && r.Height > 0 && IsWindowVisible(h);
        if (showing)
        {
            if (!active) { active = true; activeAt = DateTime.Now; shownCard = false; giveUp = false; if (logs++ < 20) App.LogLine($"notifications: Windows banner at {r.Left},{r.Top} {r.Width}x{r.Height}"); }
            // safety net: if Stella could not read it within 1.5 s, let Windows show its own banner
            if (!shownCard && !giveUp && (DateTime.Now - activeAt).TotalMilliseconds > 1500)
            { giveUp = true; PutBack(); if (logs++ < 20) App.LogLine("notifications: could not read it in time, showing Windows' banner"); }
            if (!giveUp && r.Left > -3000)
            {
                if (!moved) home = new Point(r.Left, r.Top);
                moved = SetWindowPos(h, IntPtr.Zero, -4000 - r.Width, r.Top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            }
            if (!reading && (DateTime.Now - lastRead).TotalMilliseconds > 350) Read(h);
        }
        else if (active)
        {
            active = false;
            PutBack();
        }
    }

    /// <summary>Puts Windows' banner window back where Windows had it.</summary>
    static void PutBack()
    {
        if (!moved || toastWnd == IntPtr.Zero) { moved = false; return; }
        moved = false;
        try { if (IsWindow(toastWnd)) SetWindowPos(toastWnd, IntPtr.Zero, home.X, home.Y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE); } catch { }
    }

    static void Read(IntPtr h)
    {
        reading = true; lastRead = DateTime.Now;
        Task.Run(() =>
        {
            var list = new List<Toast>();
            try
            {
                uia ??= new UIA.CUIAutomation8();
                var root = uia.ElementFromHandle(h);
                var cond = uia.CreatePropertyCondition(30012 /*ClassName*/, "FlexibleToastView");
                var views = root.FindAll(UIA.TreeScope.TreeScope_Descendants, cond);
                for (int i = 0; i < (views?.Length ?? 0); i++)
                {
                    var v = views.GetElement(i);
                    var t = new Toast { View = v, Key = v.CurrentName ?? "" };
                    var kids = v.FindAll(UIA.TreeScope.TreeScope_Descendants, uia.CreateTrueCondition());
                    var extra = new List<string>();
                    for (int j = 0; j < (kids?.Length ?? 0); j++)
                    {
                        var k = kids.GetElement(j);
                        string id = k.CurrentAutomationId ?? "", name = k.CurrentName ?? "";
                        int type = k.CurrentControlType;
                        if (id == "SenderName") t.App = name;
                        else if (id == "Title") t.Title = name;
                        else if (id == "MessageText") t.Body = string.IsNullOrEmpty(t.Body) ? name : t.Body + "\n" + name;
                        else if (id == "DismissButton") t.Dismiss = k;
                        else if (type == 50020 /*Text*/ && !string.IsNullOrWhiteSpace(name)) extra.Add(name);
                    }
                    if (string.IsNullOrEmpty(t.Title) && extra.Count > 0) { t.Title = extra[0]; extra.RemoveAt(0); }
                    if (string.IsNullOrEmpty(t.Body) && extra.Count > 0) t.Body = string.Join("\n", extra);
                    if (string.IsNullOrEmpty(t.Title) && string.IsNullOrEmpty(t.Body))
                    {
                        // nothing labelled: fall back to the spoken description Windows gives the whole notification
                        var parts = t.Key.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length > 1) { t.Title = parts[1]; t.Body = string.Join(", ", parts.Skip(2)); }
                        else t.Title = t.Key;
                    }
                    t.App ??= "Notification";
                    list.Add(t);
                }
            }
            catch (Exception ex) { if (logs++ < 20) App.LogLine("notifications: could not read the banner: " + ex.Message); }
            return list;
        }).ContinueWith(task =>
        {
          try
          {
            reading = false;
            var now = DateTime.Now;
            foreach (var key in seen.Where(kv => (now - kv.Value).TotalSeconds > 30).Select(kv => kv.Key).ToList()) seen.Remove(key);
            foreach (var t in task.Result)
            {
                string key = t.Key + "|" + t.Title + "|" + t.Body;
                if (seen.ContainsKey(key)) { shownCard = true; continue; }
                seen[key] = now;
                shownCard = true;
                NotifyStack.Show(t);
            }
          }
          catch (Exception ex) { reading = false; App.LogLine("notifications: showing the card failed: " + ex); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Opens what the notification is about (as clicking Windows' banner would).</summary>
    public static void Open(Toast t)
    {
        bool done = false;
        try
        {
            if (t.View != null && t.View.GetCurrentPattern(10000 /*Invoke*/) is UIA.IUIAutomationInvokePattern ip) { ip.Invoke(); done = true; }
        }
        catch { }
        if (!done)
        {
            var app = AppCatalog.Apps.FirstOrDefault(a => string.Equals(a.name, t.App, StringComparison.OrdinalIgnoreCase));
            if (app != null) AppCatalog.Launch(app.id);
            else Switches.WinShortcut(0x4E /*N: Notification Center*/);
        }
    }

    /// <summary>Sends it to Notification Center, like the banner's own close button.</summary>
    public static void Dismiss(Toast t)
    {
        try { if (t.Dismiss != null && t.Dismiss.GetCurrentPattern(10000) is UIA.IUIAutomationInvokePattern ip) ip.Invoke(); } catch { }
    }

    static readonly Dictionary<string, Bitmap> icons = new(StringComparer.OrdinalIgnoreCase);
    public static Bitmap IconFor(string app)
    {
        if (string.IsNullOrEmpty(app)) return null;
        if (icons.TryGetValue(app, out var b)) return b;
        try
        {
            var e = AppCatalog.Apps.FirstOrDefault(a => string.Equals(a.name, app, StringComparison.OrdinalIgnoreCase))
                 ?? AppCatalog.Apps.FirstOrDefault(a => a.name != null && (a.name.StartsWith(app, StringComparison.OrdinalIgnoreCase) || app.StartsWith(a.name, StringComparison.OrdinalIgnoreCase)));
            if (e?.icon != null)
            {
                string p = Path.Combine(AppCatalog.IconFolder, e.icon);
                if (File.Exists(p)) using (var f = Image.FromFile(p)) b = new Bitmap(f);
            }
        }
        catch { }
        if (icons.Count > 60) icons.Clear();
        icons[app] = b;
        return b;
    }
}

/// <summary>The column of notification cards hanging under the notch.</summary>
public static class NotifyStack
{
    static readonly List<NotifyCard> cards = new();

    public static void Show(Toast t)
    {
        if (cards.Count >= 4) cards[^1].Leave();
        var c = new NotifyCard(t);
        cards.Insert(0, c);
        c.Closed += (_, _) => { cards.Remove(c); Layout(); };
        Layout();
        c.Arrive();
    }

    public static void Layout()
    {
        float y = 0;
        foreach (var c in cards.Where(c => !c.Leaving))
        {
            c.TargetY = y;
            y += c.CardH + c.Gap;
        }
    }

    /// <summary>Backstop: a card that has outstayed its welcome is taken down, whatever its own timer is doing.</summary>
    public static void Watchdog()
    {
        foreach (var c in cards.ToList())
        {
            if (!c.Overdue) continue;
            App.LogLine($"notifications: card overdue (frames {c.Frames}, leaving {c.Leaving}), closing it");
            cards.Remove(c);
            try { ShowWindow(c.Handle, 0); } catch { }
            try { c.Close(); c.Dispose(); } catch (Exception ex) { App.LogLine("notifications: close failed: " + ex.Message); }
            Layout();
        }
    }

    public static void CloseAll() { foreach (var c in cards.ToList()) try { c.Close(); } catch { } }
}

/// <summary>One notification: springs out of the notch, glows, and shrinks back into it when it's done.</summary>
public class NotifyCard : LayeredWindow
{
    readonly Toast t;
    readonly Timer timer = new() { Interval = 15 };
    readonly DateTime born = DateTime.Now;
    public int Frames;
    public bool Overdue => (DateTime.Now - born).TotalSeconds > (Frames < 5 ? 9 : 50);
    float s = 1, W, H; Rectangle screen;
    public float CardH, Gap, TargetY;
    float y;                       // current offset below the notch (eases towards TargetY)
    double life = 6.5, lived;      // seconds on screen (paused while you point at it)
    DateTime last = DateTime.Now, leftAt;
    public bool Leaving;
    bool hover, closeHover; Point downAt; bool dragging; float dragX;
    RectangleF closeRect, cardRect;
    readonly Bitmap icon;

    public NotifyCard(Toast toast)
    {
        t = toast;
        Text = "Stella UI Notification";
        icon = Notifications.IconFor(t.App);
        screen = Screen.PrimaryScreen.Bounds;
        s = DpiScaleAt(new Point(screen.Left + screen.Width / 2, screen.Top + 10));
        CardH = 92 * s; Gap = 10 * s;
        W = 470 * s; H = 92 * s + 60 * s * 4 + 80 * s;   // room for the stack below
        Bounds = new Rectangle(screen.Left + (int)((screen.Width - W) / 2), screen.Top, (int)W, (int)H);
        timer.Tick += (_, _) => Frame();
        MouseMove += (_, e) =>
        {
            if (dragging) { dragX = e.X - downAt.X; return; }
            bool ch = closeRect.Contains(e.Location);
            if (!hover || ch != closeHover) { hover = true; closeHover = ch; }
        };
        MouseLeave += (_, _) => { hover = false; closeHover = false; };
        MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) { downAt = e.Location; dragging = true; dragX = 0; } };
        MouseUp += OnUp;
    }

    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000; return cp; } }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }   // never steal focus
        base.WndProc(ref m);
    }

    public void Arrive()
    {
        if (!IsHandleCreated) CreateHandle();
        Show();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        timer.Start();
        App.LogLine($"notifications: card shown on thread {Environment.CurrentManagedThreadId}, ui context {System.Threading.SynchronizationContext.Current?.GetType().Name ?? "none"}");
        Frame();
    }

    public void Leave()
    {
        if (Leaving) return;
        Leaving = true; leftAt = DateTime.Now;
        NotifyStack.Layout();
    }

    void OnUp(object sender, MouseEventArgs e)
    {
        bool wasDrag = dragging && Math.Abs(dragX) > 60 * s;
        dragging = false;
        if (Leaving) return;
        if (e.Button == MouseButtons.Right || wasDrag || closeRect.Contains(e.Location)) { Notifications.Dismiss(t); Leave(); return; }
        if (Math.Abs(dragX) < 6 * s && e.Button == MouseButtons.Left) { Notifications.Open(t); Leave(); }
        dragX = 0;
    }

    static double Spring(double k) => k >= 1 ? 1 : 1 - Math.Exp(-6.5 * k) * Math.Cos(11 * k);

    void Frame()
    {
        if (Frames++ == 1) App.LogLine($"notifications: card animating on thread {Environment.CurrentManagedThreadId}");
        try { FrameCore(); }
        catch (Exception ex) { App.LogLine("notifications: card error, closing it: " + ex.Message); timer.Stop(); try { Close(); } catch { } }
    }

    void FrameCore()
    {
        var now = DateTime.Now;
        // pointing at the card pauses it, judged from where the cursor really is (a missed mouse-leave can't pin it)
        var cur = Cursor.Position;
        hover = !Leaving && cardRect.Contains(cur.X - Left, cur.Y - Top);
        if (!hover) closeHover = false;
        if (!Leaving && (now - born).TotalSeconds > 45) Leave();   // never hang around for ever
        double dt = Math.Min(0.1, (now - last).TotalSeconds); last = now;
        if (!hover && !Leaving) lived += dt;
        if (!Leaving && lived > life) Leave();
        y += (TargetY - y) * (float)Math.Min(1, dt * 14);
        if (!dragging) dragX *= 0.8f;
        double open = Math.Min(1, (now - born).TotalSeconds / 0.55);
        double leave = Leaving ? Math.Min(1, (now - leftAt).TotalSeconds / 0.32) : 0;
        if (leave >= 1) { timer.Stop(); App.LogLine($"notifications: card done after {Frames} frames"); ShowWindow(Handle, 0); Close(); return; }
        Render(open, leave, (now - born).TotalSeconds);
    }

    void Render(double open, double leave, double age)
    {
        var th = Theme.Current;
        using var bmp = new Bitmap((int)W, (int)H, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            // from the notch's pill to the full card, with a little spring; back into the pill when leaving
            double k = Spring(open) * (1 - EaseIn(leave));
            float pw = 300 * s, ph = 30 * s, cw = W - 20 * s, ch = CardH;
            float w = (float)(pw + (cw - pw) * k), h = (float)(ph + (ch - ph) * k);
            float top = (float)((34 * s + y) * Math.Min(1, k * 1.2)) ;
            var r = new RectangleF((W - w) / 2 + dragX, top, w, h);
            cardRect = r;
            float rad = Math.Min(h / 2, 24 * s);
            double alpha = Math.Min(1, open * 4) * (1 - leave) * (1 - Math.Min(1, Math.Abs(dragX) / (180 * s)));
            int A(double a) => (int)Math.Clamp(a * alpha, 0, 255);

            using var path = Round(r, rad);
            // soft shadow
            for (int i = 3; i >= 1; i--)
                using (var sp = Round(RectangleF.Inflate(new RectangleF(r.X, r.Y + 6 * s, r.Width, r.Height), i * 5 * s, i * 5 * s), rad + i * 5 * s))
                using (var sb = new SolidBrush(Color.FromArgb(A(16), 0, 0, 0))) g.FillPath(sb, sp);
            // glass
            var onScreen = new Rectangle(Left + (int)r.X, Top + (int)r.Y, Math.Max(1, (int)r.Width), Math.Max(1, (int)r.Height));
            var st = g.Save();
            bool glass = alpha > 0.95 && Look.DrawGlass(g, r, onScreen, path);
            g.Restore(st);
            var tint = th.IsLight ? Color.FromArgb(225, 250, 250, 253) : Color.FromArgb(228, 18, 18, 26);
            using (var b = new SolidBrush(Color.FromArgb(A(glass ? tint.A : 245), tint))) g.FillPath(b, path);

            // the light: a band of colour that races round the edge when it arrives, then settles to a soft rim
            double sweep = Math.Clamp((age - 0.15) / 0.9, 0, 1);
            float turn = (float)(age * 140 % 360);
            var gr = RectangleF.Inflate(r, 2, 2);
            using (var lb = new LinearGradientBrush(gr, Color.Black, Color.Black, turn))
            {
                double rim = 0.35 + 0.65 * (1 - sweep);
                lb.InterpolationColors = new ColorBlend
                {
                    Positions = new[] { 0f, 0.33f, 0.66f, 1f },
                    Colors = new[] { Color.FromArgb(A(230 * rim), 66, 133, 244), Color.FromArgb(A(230 * rim), 155, 114, 203), Color.FromArgb(A(230 * rim), 217, 101, 158), Color.FromArgb(A(230 * rim), 255, 160, 90) },
                };
                for (int i = 3; i >= 1 && sweep < 1; i--)
                    using (var gp = new Pen(lb, (1.5f + i * 4) * s) { LineJoin = LineJoin.Round })
                    {
                        var c2 = g.Save();
                        using var halo = new Pen(Color.FromArgb(A(30 * (1 - sweep) / i), 155, 114, 203), (2 + i * 6) * s);
                        g.DrawPath(halo, path);
                        g.Restore(c2);
                    }
                using var pen = new Pen(lb, 1.4f * s);
                g.DrawPath(pen, path);
            }
            // a shine that passes over the card once
            if (age > 0.25 && age < 1.1 && k > 0.8)
            {
                float p = (float)((age - 0.25) / 0.85);
                float bx = r.Left - 120 * s + (r.Width + 240 * s) * p;
                var st2 = g.Save(); g.SetClip(path);
                using (var sh = new LinearGradientBrush(new PointF(bx - 60 * s, 0), new PointF(bx + 60 * s, 0), Color.FromArgb(0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
                {
                    sh.InterpolationColors = new ColorBlend { Positions = new[] { 0f, 0.5f, 1f }, Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(A(th.IsLight ? 90 : 46), 255, 255, 255), Color.FromArgb(0, 255, 255, 255) } };
                    g.FillRectangle(sh, bx - 60 * s, r.Top, 120 * s, r.Height);
                }
                g.Restore(st2);
            }

            // content fades in once the card has room
            double ca = Math.Clamp((open - 0.35) / 0.35, 0, 1) * (1 - Math.Min(1, leave * 2.5));
            if (ca > 0.02 && r.Height > ch * 0.7f)
            {
                int CA(double a) => (int)Math.Clamp(a * ca * (1 - Math.Min(1, Math.Abs(dragX) / (180 * s))), 0, 255);
                var ink = th.IsLight ? Color.FromArgb(27, 29, 38) : Color.FromArgb(244, 246, 251);
                float pad = 16 * s, isz = 46 * s;
                var ir = new RectangleF(r.Left + pad, r.Top + (r.Height - isz) / 2, isz, isz);
                using (var ip = Round(ir, 12 * s))
                {
                    if (icon != null)
                    {
                        var st3 = g.Save(); g.SetClip(ip);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        using var ia = new ImageAttributes();
                        ia.SetColorMatrix(new ColorMatrix { Matrix33 = (float)(CA(255) / 255.0) });
                        g.DrawImage(icon, Rectangle.Round(ir), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, ia);
                        g.Restore(st3);
                    }
                    else
                    {
                        var ac = th.AccentColor;
                        using (var lb = new LinearGradientBrush(ir, Look.Mix(ac, Color.White, 0.15f), Look.Mix(ac, Color.Black, 0.2f), 45f))
                        using (var b2 = new SolidBrush(Color.FromArgb(CA(255), Color.White)))
                        {
                            g.FillPath(lb, ip);
                            using var f0 = th.MakeFont(20 * s, FontStyle.Bold);
                            var sf0 = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                            g.DrawString((t.App ?? "?").Trim().Substring(0, 1).ToUpperInvariant(), f0, b2, ir, sf0);
                        }
                    }
                }
                float tx = ir.Right + 12 * s, tw = r.Right - tx - pad - 18 * s;
                using var fApp = th.MakeFont(10.5f * s, FontStyle.Bold);
                using var fTitle = th.MakeFont(14 * s, FontStyle.Bold);
                using var fBody = th.MakeFont(12.5f * s);
                using var bApp = new SolidBrush(Color.FromArgb(CA(255), th.AccentColor));
                using var bTitle = new SolidBrush(Color.FromArgb(CA(255), ink));
                using var bBody = new SolidBrush(Color.FromArgb(CA(175), ink));
                var sf = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
                float ty = r.Top + 13 * s;
                g.DrawString((t.App ?? "").ToUpperInvariant(), fApp, bApp, new RectangleF(tx, ty, tw - 40 * s, 16 * s), sf);
                using (var bNow = new SolidBrush(Color.FromArgb(CA(120), ink)))
                    g.DrawString("now", fApp, bNow, new RectangleF(tx, ty, tw, 16 * s), new StringFormat { Alignment = StringAlignment.Far });
                ty += 17 * s;
                g.DrawString(t.Title ?? "", fTitle, bTitle, new RectangleF(tx, ty, tw, 22 * s), sf);
                ty += 21 * s;
                var sfb = new StringFormat { Trimming = StringTrimming.EllipsisWord };
                g.DrawString((t.Body ?? "").Replace("\n", "  ·  "), fBody, bBody, new RectangleF(tx, ty, tw, r.Bottom - ty - 8 * s), sfb);

                // close button and a thin line that shows how long it stays (it waits while you point at it)
                closeRect = new RectangleF(r.Right - 30 * s, r.Top + 8 * s, 22 * s, 22 * s);
                if (hover)
                {
                    using var cb = new SolidBrush(Color.FromArgb(CA(closeHover ? 90 : 45), ink));
                    g.FillEllipse(cb, closeRect);
                    using var xp = new Pen(Color.FromArgb(CA(220), ink), 1.5f * s);
                    float m = 7 * s;
                    g.DrawLine(xp, closeRect.Left + m, closeRect.Top + m, closeRect.Right - m, closeRect.Bottom - m);
                    g.DrawLine(xp, closeRect.Right - m, closeRect.Top + m, closeRect.Left + m, closeRect.Bottom - m);
                }
                float left = (float)Math.Clamp(1 - lived / life, 0, 1);
                using (var lp = new Pen(Color.FromArgb(CA(150), th.AccentColor), 2 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    if (left > 0.01f) g.DrawLine(lp, r.Left + rad, r.Bottom - 3 * s, r.Left + rad + (r.Width - rad * 2) * left, r.Bottom - 3 * s);
            }
            else closeRect = RectangleF.Empty;
        }
        SetBitmap(bmp, Location);
    }

    static double EaseIn(double k) => k * k * k;

    static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        rad = Math.Max(1, Math.Min(rad, Math.Min(r.Width, r.Height) / 2));
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
}
