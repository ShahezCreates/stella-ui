using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>One widget on the desktop, as saved in settings.</summary>
public class WidgetSpec
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Type { get; set; } = "clock";
    public int X { get; set; } = -1;   // physical pixels on the primary screen
    public int Y { get; set; } = -1;
    public int W { get; set; } = 160;  // logical size (before display scaling)
    public int H { get; set; } = 160;
    public Dictionary<string, string> Opt { get; set; } = new();
    public bool On(string key, bool def = false) => Opt.TryGetValue(key, out var v) ? v == "1" : def;
    public void Set(string key, bool v) => Opt[key] = v ? "1" : "0";
}

/// <summary>Every kind of widget the library offers.</summary>
public static class WidgetKinds
{
    public record Kind(string Type, string Name, string About, string Icon, Size[] Sizes, Size Min);
    static readonly Size S = new(160, 160), M = new(336, 160), L = new(336, 336), Tall = new(160, 336);
    public static readonly Kind[] All =
    {
        new("clock", "Clock", "Big time and date. Digital or a clock face.", Icons.Clock, new[] { S, M, L }, new Size(130, 90)),
        new("weather", "Weather", "Temperature, sky and today's high and low.", Icons.Sun, new[] { S, M, L }, new Size(130, 110)),
        new("system", "System", "CPU, memory, battery and disk at a glance.", Icons.Chip, new[] { S, M, L }, new Size(140, 130)),
        new("calendar", "Calendar", "This month, with today marked.", Icons.Grid, new[] { S, new Size(336, 220), L }, new Size(130, 130)),
        new("music", "Now playing", "What's playing, with play, pause and skip.", Icons.Note, new[] { S, M, L }, new Size(140, 130)),
        new("battery", "Battery", "Charge level and whether it's plugged in.", Icons.Power, new[] { S, M }, new Size(120, 110)),
        new("notes", "Notes", "A sticky note. Click it to write.", Icons.Brush, new[] { S, M, L, Tall }, new Size(130, 100)),
        new("world", "World clocks", "The time in other cities.", Icons.Globe, new[] { S, M, L }, new Size(140, 120)),
    };
    public static Kind Of(string type) => All.FirstOrDefault(k => k.Type == type) ?? All[0];
    public static readonly (string city, string zone)[] Cities =
        { ("London", "GMT Standard Time"), ("New York", "Eastern Standard Time"), ("Dubai", "Arabian Standard Time"), ("Tokyo", "Tokyo Standard Time"), ("Sydney", "AUS Eastern Standard Time"), ("Paris", "Romance Standard Time") };
}

/// <summary>Keeps the desktop widgets: creates one small window for each, on the desktop itself
/// (under every app, never covering them), redraws them only when what they show changes.</summary>
public static class DeskWidgets
{
    static readonly List<WidgetHost> hosts = new();
    static readonly Timer tick = new() { Interval = 1000 };
    internal static readonly StatsSampler Stats = new();
    static DateTime statsAt;
    static bool hidden;

    static DeskWidgets()
    {
        tick.Tick += (_, _) =>
        {
            if ((DateTime.Now - statsAt).TotalSeconds > 4) { statsAt = DateTime.Now; try { Stats.Sample(); } catch { } }
            if (EditMode && (DateTime.Now - EditTouched).TotalSeconds > 30) SetEdit(false);   // forgot to press Done
            foreach (var h in hosts.ToArray()) { h.StayDown(); h.Render(false); }
        };
        Theme.Changed += () => { foreach (var h in hosts.ToArray()) h.Render(true); };
        App.Weather.Updated += _ => { foreach (var h in hosts.ToArray()) h.Render(true); };
    }

    public static List<WidgetSpec> Specs
    {
        get
        {
            var s = App.Settings;
            if (s.Widgets == null) { s.Widgets = Defaults(); s.Save(); }
            return s.Widgets;
        }
    }

    /// <summary>The first set: the same four as before, top right, but now each one is its own widget.</summary>
    static List<WidgetSpec> Defaults()
    {
        var scr = Screen.PrimaryScreen.Bounds;
        float sc = DpiScaleAt(new Point(scr.Left + 10, scr.Top + 10));
        int right = scr.Right - (int)(24 * sc), top = scr.Top + (int)(52 * sc), gap = (int)(14 * sc);
        int wM = (int)(336 * sc), wS = (int)(160 * sc), hS = (int)(160 * sc);
        return new List<WidgetSpec>
        {
            new() { Type = "clock", X = right - wM, Y = top, W = 336, H = 160 },
            new() { Type = "weather", X = right - wM, Y = top + hS + gap, W = 160, H = 160 },
            new() { Type = "system", X = right - wS, Y = top + hS + gap, W = 160, H = 160 },
            new() { Type = "calendar", X = right - wM, Y = top + (hS + gap) * 2, W = 336, H = 220 },
        };
    }

    public static bool Enabled => App.Settings.DesktopWidget && Theme.Current.Widget;

    public static void Apply()
    {
        hidden = false;
        if (!Enabled) { foreach (var h in hosts.ToArray()) Drop(h); tick.Stop(); return; }
        // drop widgets that were removed, or whose window died with Explorer
        foreach (var h in hosts.ToArray())
            if (!Specs.Contains(h.Spec) || h.IsDisposed || !h.IsHandleCreated || !IsWindow(h.Handle) || !h.ParentAlive) Drop(h);
        foreach (var sp in Specs)
            if (!hosts.Any(h => h.Spec == sp))
            {
                try { var h = new WidgetHost(sp); h.Place(); hosts.Add(h); }
                catch (Exception ex) { App.LogError(ex); }
            }
        foreach (var h in hosts) { try { h.ShowWidget(); } catch (Exception ex) { App.LogError(ex); } }
        Stats.Sample(); statsAt = DateTime.Now;
        tick.Start();
        HookDesktopClicks();
        if (!logged) { logged = true; App.LogLine($"widgets: {hosts.Count} shown ({hosts.Count(h => h.IsHandleCreated && IsWindow(h.Handle) && IsWindowVisible(h.Handle))} visible)"); }
    }

    static bool logged;

    /// <summary>Widgets stay put. Hold one for 2 seconds to edit: then they can be moved, resized, changed or removed.</summary>
    public static bool EditMode { get; private set; }
    public static DateTime EditTouched;
    public static void SetEdit(bool on)
    {
        if (EditMode == on) return;
        EditMode = on; EditTouched = DateTime.Now;
        foreach (var h in hosts.ToArray()) h.Render(true);
        if (!on) Save();
    }
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    static WinEventProc hookProc; static IntPtr hook;
    /// <summary>When you click the desktop, Windows lifts it; put the widgets straight back on top of it so they never blink away.</summary>
    static void HookDesktopClicks()
    {
        if (hook != IntPtr.Zero) return;
        hookProc = (_, ev, hwnd, _, _, _, _) =>
        {
            string c = ClassOf(hwnd);
            if (c == "Progman" || c == "WorkerW" || c == "SHELLDLL_DefView" || c == "SysListView32") { foreach (var h in hosts.ToArray()) h.StayDown(); if (EditMode && (DateTime.Now - EditTouched).TotalMilliseconds > 600) SetEdit(false); }
        };
        hook = SetWinEventHook(3 /*EVENT_SYSTEM_FOREGROUND*/, 3, IntPtr.Zero, hookProc, 0, 0, 0 /*OUTOFCONTEXT*/);
    }

    static void Drop(WidgetHost h) { hosts.Remove(h); try { h.Close(); h.Dispose(); } catch { } }

    /// <summary>Hidden for music mode; Apply brings them back.</summary>
    public static void Hide() { hidden = true; foreach (var h in hosts) h.HideWidget(); }
    public static void Close() { tick.Stop(); foreach (var h in hosts.ToArray()) Drop(h); }

    /// <summary>Called now and then: widgets live inside the desktop window, so if Explorer restarts they need rebuilding.</summary>
    public static void KeepAlive()
    {
        if (hidden || !Enabled) return;
        if (hosts.Any(h => h.IsDisposed || !h.IsHandleCreated || !IsWindow(h.Handle) || !h.ParentAlive) || hosts.Count != Specs.Count) Apply();
    }

    public static void Add(string type)
    {
        var k = WidgetKinds.Of(type);
        var scr = Screen.PrimaryScreen.WorkingArea;
        float sc = DpiScaleAt(new Point(scr.Left + 10, scr.Top + 10));
        var size = k.Sizes[0];
        // find a free spot, scanning from the top left
        int w = (int)(size.Width * sc), hgt = (int)(size.Height * sc), step = (int)(20 * sc);
        Point spot = new(scr.Left + (int)(40 * sc), scr.Top + (int)(60 * sc));
        var taken = Specs.Select(sp => new Rectangle(sp.X, sp.Y, (int)(sp.W * sc), (int)(sp.H * sc))).ToList();
        bool found = false;
        for (int y = scr.Top + (int)(60 * sc); y < scr.Bottom - hgt && !found; y += step)
            for (int x = scr.Left + (int)(110 * sc); x < scr.Right - w && !found; x += step)
            {
                var r = new Rectangle(x, y, w, hgt); r.Inflate(step / 2, step / 2);
                if (!taken.Any(t => t.IntersectsWith(r))) { spot = new Point(x, y); found = true; }
            }
        var spec = new WidgetSpec { Type = type, X = spot.X, Y = spot.Y, W = size.Width, H = size.Height };
        if (type == "clock") spec.Set("date", true);
        Specs.Add(spec);
        App.Settings.Save();
        if (!App.Settings.DesktopWidget) { App.Settings.DesktopWidget = true; App.Settings.Save(); }
        Apply();
    }

    public static void Remove(WidgetSpec sp) { Specs.Remove(sp); App.Settings.Save(); Apply(); }
    public static void Save() => App.Settings.Save();

    static WidgetLibrary library;
    public static void OpenLibrary()
    {
        if (library == null || library.IsDisposed) library = new WidgetLibrary();
        library.ShowLibrary();
    }

    public static void Reset() { App.Settings.Widgets = Defaults(); App.Settings.Save(); foreach (var h in hosts.ToArray()) Drop(h); Apply(); }
}

/// <summary>The window of one widget. It is a child of the desktop window, so it sits on the wallpaper,
/// under every app, and doesn't flicker when you click the desktop. Drag to move, drag the corner to resize,
/// right-click for options.</summary>
public class WidgetHost : LayeredWindow
{
    public readonly WidgetSpec Spec;
    IntPtr desk;
    float s = 1;
    string lastKey = "";
    bool hover, down, dragging, resizing, shownW;
    Point downAt, startPos; Size startSize;
    readonly List<(RectangleF r, Action a)> hits = new();
    readonly Timer hold = new() { Interval = 2000 };
    bool heldIntoEdit;
    const int Pad = 8;   // room for the soft shadow, in logical px

    public WidgetHost(WidgetSpec spec)
    {
        Spec = spec;
        Text = "Stella UI Widget";
        TopMost = false;
        desk = DesktopParent();
        MouseDown += OnDown; MouseMove += OnMove; MouseUp += OnUp;
        hold.Tick += (_, _) =>
        {
            hold.Stop();
            if (down && !dragging) { heldIntoEdit = true; DeskWidgets.SetEdit(true); }
        };
        MouseLeave += (_, _) => { if (!down) { hover = false; Render(true); } };
    }

    public bool ParentAlive => desk == IntPtr.Zero || IsWindow(desk);

    /// <summary>The desktop window that holds the icons (Progman, or the WorkerW that some setups use).</summary>
    static IntPtr DesktopParent() => IntPtr.Zero;   // top-level windows kept just above the desktop (child-of-desktop windows didn't appear on some PCs)

    /// <summary>The window ours should go right under, so that it ends up just above the desktop (and next to the other widgets).</summary>
    internal static IntPtr DesktopSlot(IntPtr self)
    {
        var deskWin = FindWindow("Progman", null);
        if (deskWin == IntPtr.Zero) return HWND_BOTTOM;
        var x = deskWin;
        for (int i = 0; i < 40; i++)
        {
            var prev = GetWindow(x, 3 /*GW_HWNDPREV*/);
            if (prev == IntPtr.Zero) break;
            if (prev == self) return self;
            string c = ClassOf(prev);
            GetWindowThreadProcessId(prev, out uint pid);
            bool ours = pid == (uint)Environment.ProcessId && GetWindowTextLength(prev) > 0 && TitleOf(prev).StartsWith("Stella UI Widget");
            if (c == "WorkerW" || ours) { x = prev; continue; }
            if ((GetExStyle(prev) & 0x8) != 0) return HWND_NOTOPMOST;
            return prev;
        }
        return HWND_NOTOPMOST;
    }

    static string TitleOf(IntPtr h) { var sb = new System.Text.StringBuilder(64); GetWindowText(h, sb, 64); return sb.ToString(); }

    public void StayDown()
    {
        if (!IsHandleCreated || !shownW) return;
        var slot = DesktopSlot(Handle);
        if (slot == Handle) return;
        SetWindowPos(Handle, slot, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle &= ~(int)WS_EX_TOPMOST;
            cp.ExStyle |= 0x08000000;   // NOACTIVATE
            if (desk != IntPtr.Zero)
            {
                cp.Parent = desk;
                cp.Style = unchecked((int)0x40000000) /*WS_CHILD*/ | 0x04000000 /*CLIPSIBLINGS*/;
            }
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021 /*WM_MOUSEACTIVATE*/) { m.Result = (IntPtr)3; /*MA_NOACTIVATE*/ return; }
        if (m.Msg == 0x0046 /*WM_WINDOWPOSCHANGING*/ && desk == IntPtr.Zero)
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
            if ((wp.flags & 0x0004u) == 0)
            {
                var slot = DesktopSlot(Handle);
                if (slot == Handle) wp.flags |= 0x0004u; else wp.hwndInsertAfter = slot;
                Marshal.StructureToPtr(wp, m.LParam, false);
            }
        }
        base.WndProc(ref m);
    }

    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref POINT p);

    Point ToParent(Point screen) { if (desk == IntPtr.Zero) return screen; var p = new POINT(screen.X, screen.Y); ScreenToClient(desk, ref p); return new Point(p.X, p.Y); }
    Point ToScreen(Point client) { if (desk == IntPtr.Zero) return client; var p = new POINT(client.X, client.Y); ClientToScreen(desk, ref p); return new Point(p.X, p.Y); }

    /// <summary>Where it sits on screen (outer box, including the shadow margin).</summary>
    Rectangle ScreenBox()
    {
        int pad = (int)(Pad * s);
        return new Rectangle(Spec.X - pad, Spec.Y - pad, (int)(Spec.W * s) + pad * 2, (int)(Spec.H * s) + pad * 2);
    }

    public void Place()
    {
        var scr = Screen.PrimaryScreen.Bounds;
        s = DpiScaleAt(new Point(scr.Left + 10, scr.Top + 10));
        var k = WidgetKinds.Of(Spec.Type);
        Spec.W = Math.Max(k.Min.Width, Spec.W); Spec.H = Math.Max(k.Min.Height, Spec.H);
        // keep it on screen
        var area = Screen.PrimaryScreen.Bounds;
        if (Spec.X < 0 || Spec.Y < 0) { Spec.X = area.Left + 60; Spec.Y = area.Top + 80; }
        Spec.X = Math.Clamp(Spec.X, area.Left, Math.Max(area.Left, area.Right - (int)(Spec.W * s)));
        Spec.Y = Math.Clamp(Spec.Y, area.Top, Math.Max(area.Top, area.Bottom - (int)(Spec.H * s)));
        if (!IsHandleCreated) CreateHandle();
        var b = ScreenBox(); var at = ToParent(b.Location);
        Bounds = new Rectangle(at, b.Size);
    }

    public void ShowWidget()
    {
        if (!IsHandleCreated) CreateHandle();
        shownW = true;
        ShowWindow(Handle, 4 /*SW_SHOWNOACTIVATE*/);
        if (desk == IntPtr.Zero) StayDown();
        else SetWindowPos(Handle, IntPtr.Zero /*top among the desktop's children: over the icons layer*/, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Render(true);
    }

    public void HideWidget() { shownW = false; if (IsHandleCreated) ShowWindow(Handle, 0); }

    // ---------------- mouse ----------------
    RectangleF Card => new(Pad * s, Pad * s, Spec.W * s, Spec.H * s);
    RectangleF Grip { get { var c = Card; return new RectangleF(c.Right - 22 * s, c.Bottom - 22 * s, 22 * s, 22 * s); } }

    void OnDown(object sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { ShowMenu(e.Location); return; }
        if (e.Button != MouseButtons.Left) return;
        down = true; dragging = false; heldIntoEdit = false;
        resizing = DeskWidgets.EditMode && Grip.Contains(e.Location);
        if (!DeskWidgets.EditMode) { hold.Stop(); hold.Start(); }
        DeskWidgets.EditTouched = DateTime.Now;
        downAt = Cursor.Position; startPos = new Point(Spec.X, Spec.Y); startSize = new Size(Spec.W, Spec.H);
        Capture = true;
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (!down)
        {
            if (!hover) { hover = true; Render(true); }
            else Render(false);
            Cursor = DeskWidgets.EditMode ? (Grip.Contains(e.Location) ? Cursors.SizeNWSE : Cursors.SizeAll) : Cursors.Default;
            return;
        }
        var d = new Point(Cursor.Position.X - downAt.X, Cursor.Position.Y - downAt.Y);
        if (!DeskWidgets.EditMode) { if (Math.Abs(d.X) + Math.Abs(d.Y) > 12) hold.Stop(); return; }   // locked: no moving
        if (!dragging && Math.Abs(d.X) + Math.Abs(d.Y) < 5) return;
        DeskWidgets.EditTouched = DateTime.Now;
        dragging = true;
        if (resizing)
        {
            var k = WidgetKinds.Of(Spec.Type);
            Spec.W = Math.Clamp(startSize.Width + (int)(d.X / s), k.Min.Width, 700);
            Spec.H = Math.Clamp(startSize.Height + (int)(d.Y / s), k.Min.Height, 700);
        }
        else { Spec.X = startPos.X + d.X; Spec.Y = startPos.Y + d.Y; }
        var b = ScreenBox();
        Bounds = new Rectangle(ToParent(b.Location), b.Size);
        Render(true);
    }

    void OnUp(object sender, MouseEventArgs e)
    {
        if (!down) return;
        down = false; Capture = false; hold.Stop();
        if (heldIntoEdit) { heldIntoEdit = false; return; }   // that press just switched editing on
        if (dragging)
        {
            // snap to a soft 8px grid so rows line up
            int g = (int)(8 * s);
            Spec.X = (int)Math.Round(Spec.X / (double)g) * g; Spec.Y = (int)Math.Round(Spec.Y / (double)g) * g;
            if (resizing) { Spec.W = (int)Math.Round(Spec.W / 8.0) * 8; Spec.H = (int)Math.Round(Spec.H / 8.0) * 8; }
            Place(); DeskWidgets.Save(); dragging = false; Render(true);
            return;
        }
        foreach (var (r, a) in hits.ToArray()) if (r.Contains(e.Location)) { a(); Render(true); return; }
        if (DeskWidgets.EditMode) return;   // in edit mode a tap doesn't open things
        Click();
    }

    void Click()
    {
        switch (Spec.Type)
        {
            case "clock": case "world": App.OpenCenter("clock"); break;
            case "weather": SmartSearch.Run("msnweather:"); break;
            case "system": App.OpenCenter("apps"); break;
            case "battery": SmartSearch.Run("ms-settings:batterysaver"); break;
            case "calendar": SmartSearch.Run("outlookcal:"); break;
            case "music": App.ShowMusicMode(); break;
            case "notes": EditNote(); break;
        }
    }

    void EditNote()
    {
        Spec.Opt.TryGetValue("text", out var text);
        var t = Theme.Current;
        using var f = new Form
        {
            Text = "Note", FormBorderStyle = FormBorderStyle.FixedToolWindow, StartPosition = FormStartPosition.Manual, ShowInTaskbar = false, TopMost = true,
            ClientSize = new Size((int)(320 * s), (int)(220 * s)), BackColor = t.IsLight ? Color.FromArgb(248, 248, 252) : Color.FromArgb(28, 30, 38),
        };
        f.Location = new Point(Math.Max(0, Spec.X), Math.Max(0, Spec.Y));
        var box = new TextBox { Multiline = true, Dock = DockStyle.Fill, Text = text ?? "", BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 11f), ScrollBars = ScrollBars.Vertical, AcceptsReturn = true,
            BackColor = f.BackColor, ForeColor = t.IsLight ? Color.FromArgb(25, 27, 35) : Color.FromArgb(240, 242, 248) };
        f.Padding = new Padding((int)(10 * s)); f.Controls.Add(box);
        f.Shown += (_, _) => { ForceForeground(f.Handle); box.Focus(); box.SelectionStart = box.TextLength; };
        f.ShowDialog();
        Spec.Opt["text"] = box.Text; DeskWidgets.Save(); Render(true);
    }

    void ShowMenu(Point at)
    {
        var m = MenuBuilder.NewMenu();
        var k = WidgetKinds.Of(Spec.Type);
        var title = new ToolStripMenuItem(k.Name) { Enabled = false, Font = new Font("Segoe UI Semibold", 10f) };
        m.Items.Add(title);
        m.Items.Add(new ToolStripSeparator());
        string[] names = { "Small", "Medium", "Large", "Tall" };
        for (int i = 0; i < k.Sizes.Length; i++)
        {
            var sz = k.Sizes[i];
            var it = new ToolStripMenuItem(names[Math.Min(i, names.Length - 1)] + " size") { Checked = Spec.W == sz.Width && Spec.H == sz.Height };
            it.Click += (_, _) => { Spec.W = sz.Width; Spec.H = sz.Height; Place(); DeskWidgets.Save(); Render(true); };
            m.Items.Add(it);
        }
        m.Items.Add(new ToolStripSeparator());
        void Opt(string label, string key, bool def = false)
        {
            var it = new ToolStripMenuItem(label + "            ") { Checked = Spec.On(key, def), CheckOnClick = true };
            it.Paint += MenuBuilder.SwitchPainter;
            it.Click += (_, _) => { Spec.Set(key, it.Checked); DeskWidgets.Save(); Render(true); };
            m.Items.Add(it);
        }
        switch (Spec.Type)
        {
            case "clock": Opt("Clock face (analog)", "analog"); Opt("24-hour time", "h24"); Opt("Show seconds", "sec"); Opt("Show the date", "date", true); break;
            case "weather": Opt("Show high and low", "hilo", true); Opt("Show the city", "city", true); break;
            case "system": Opt("Bars instead of rings", "bars"); break;
            case "calendar": Opt("Week starts on Monday", "mon", CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek == DayOfWeek.Monday); break;
            case "music": Opt("Show album art", "art", true); break;
            case "world": Opt("24-hour time", "h24"); break;
            case "notes": m.Items.Add("Edit note…", null, (_, _) => EditNote()); break;
        }
        Opt("Solid card (less see-through)", "solid");
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(DeskWidgets.EditMode ? "Done editing" : "Edit widgets (or hold a widget for 2 s)", null, (_, _) => DeskWidgets.SetEdit(!DeskWidgets.EditMode));
        m.Items.Add("Widget library…", null, (_, _) => DeskWidgets.OpenLibrary());
        m.Items.Add("Remove this widget", null, (_, _) => BeginInvoke(new Action(() => DeskWidgets.Remove(Spec))));
        m.Show(this, at);
    }

    // ---------------- drawing ----------------
    public void Render(bool force)
    {
        if (!IsHandleCreated || !shownW || IsDisposed) return;
        var now = DateTime.Now; var t = Theme.Current;
        string state = WidgetArt.StateKey(Spec, now);
        bool edit = DeskWidgets.EditMode;
        string key = $"{state}|{Spec.W}x{Spec.H}|{hover}|{edit}|{t.AccentColor.ToArgb()}|{t.IsLight}|{string.Join(",", Spec.Opt.Select(o => o.Key + o.Value))}";
        if (!force && key == lastKey) return;
        lastKey = key;
        var box = ScreenBox();
        using var bmp = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            var r = Card;
            WidgetArt.Glass(g, r, new Rectangle(Spec.X, Spec.Y, (int)r.Width, (int)r.Height), s, Spec.On("solid"));
            hits.Clear();
            WidgetArt.Draw(g, Spec, r, s, now, edit ? null : hits);
            if (edit)
            {
                hits.Clear();
                // editing: a dashed outline, a resize corner, and buttons to remove, change and finish
                using (var dash = new Pen(Color.FromArgb(210, t.AccentColor), 2f * s) { DashStyle = DashStyle.Dash })
                using (var op = LayeredWindow.RoundRect(RectangleF.Inflate(r, -1.5f * s, -1.5f * s), 21 * s)) g.DrawPath(dash, op);
                using var p = new Pen(t.TextColor, 2f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                var gr = Grip;
                using (var gb = new SolidBrush(Color.FromArgb(200, t.AccentColor))) g.FillEllipse(gb, RectangleF.Inflate(gr, -1 * s, -1 * s));
                using (var wp = new Pen(Color.White, 1.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(wp, gr.Right - 7 * s, gr.Bottom - 14 * s, gr.Right - 14 * s, gr.Bottom - 7 * s);
                    g.DrawLine(wp, gr.Right - 7 * s, gr.Bottom - 9 * s, gr.Right - 9 * s, gr.Bottom - 7 * s);
                }
                void Badge(RectangleF br, string icon, Color c, Action act)
                {
                    using (var b = new SolidBrush(c)) g.FillEllipse(b, br);
                    Icons.Draw(g, icon, RectangleF.Inflate(br, -6 * s, -6 * s), Color.White);
                    hits.Add((RectangleF.Inflate(br, 3 * s, 3 * s), act));
                }
                float bd = 24 * s;
                Badge(new RectangleF(r.X + 6 * s, r.Y + 6 * s, bd, bd), Icons.Minus, Color.FromArgb(235, 90, 92, 104), () => BeginInvoke(new Action(() => DeskWidgets.Remove(Spec))));
                Badge(new RectangleF(r.Right - bd - 6 * s, r.Y + 6 * s, bd, bd), Icons.Sliders, Color.FromArgb(235, t.AccentColor), () => BeginInvoke(new Action(() => ShowMenu(Point.Round(new PointF(r.Right - 20 * s, r.Y + 34 * s))))));
                var done = new RectangleF(r.X + r.Width / 2 - 34 * s, r.Bottom - 34 * s, 68 * s, 26 * s);
                using (var dp = LayeredWindow.RoundRect(done, 13 * s)) using (var db = new SolidBrush(t.AccentColor)) g.FillPath(db, dp);
                using (var df = t.MakeFont(11.5f * s, FontStyle.Bold)) g.DrawString("Done", df, Brushes.White, done, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                hits.Add((done, () => DeskWidgets.SetEdit(false)));
            }
        }
        SetBitmap(bmp, ToParent(box.Location));
    }
}

/// <summary>How each widget looks. Shared by the desktop and the library's previews.</summary>
public static class WidgetArt
{
    public static string StateKey(WidgetSpec sp, DateTime now)
    {
        var st = DeskWidgets.Stats;
        switch (sp.Type)
        {
            case "clock": return sp.On("sec") || sp.On("analog") ? now.ToString("HHmmss") : now.ToString("yyyyMMddHHmm");
            case "world": return now.ToString("yyyyMMddHHmm");
            case "weather": var w = App.Weather.Current; return $"{w?.temp}|{w?.code}|{w?.city}";
            case "system": return $"{(int)st.Cpu / 3}|{(int)st.Mem}|{Battery().pct}|{DiskPct():0}";
            case "battery": var b = Battery(); return $"{b.pct}|{b.plugged}";
            case "calendar": return now.ToString("yyyyMMdd");
            case "music": var m = App.Media.Current; return $"{m?.title}|{m?.playing}|{m?.art?.Length}|{(m == null || m.duration <= 0 ? 0 : (int)(m.LivePosition / m.duration * 60))}";
            case "notes": return sp.Opt.TryGetValue("text", out var x) ? x : "";
        }
        return "";
    }

    public static (int pct, bool plugged) Battery()
    {
        var p = SystemInformation.PowerStatus;
        if (p.BatteryChargeStatus == BatteryChargeStatus.NoSystemBattery) return (-1, true);
        return ((int)Math.Round(p.BatteryLifePercent * 100), p.PowerLineStatus == PowerLineStatus.Online);
    }

    static double diskPct = -1; static DateTime diskAt;
    public static double DiskPct()
    {
        if ((DateTime.Now - diskAt).TotalSeconds > 60)
        {
            diskAt = DateTime.Now;
            try { var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\"); diskPct = 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize; } catch { }
        }
        return diskPct;
    }

    public static void Glass(Graphics g, RectangleF r, Rectangle onScreen, float s, bool solid)
    {
        var t = Theme.Current;
        float rad = 22 * s;
        using var path = LayeredWindow.RoundRect(r, rad);
        for (int i = 4; i >= 1; i--)
            using (var sp = LayeredWindow.RoundRect(new RectangleF(r.X - i * 0.6f * s, r.Y + i * 1f * s, r.Width + i * 1.2f * s, r.Height + i * 0.8f * s), rad))
            using (var sb = new SolidBrush(Color.FromArgb(9, 0, 0, 0))) g.FillPath(sb, sp);
        bool glass = Look.DrawGlass(g, r, onScreen, path);
        int a = solid ? 215 : glass ? (t.IsLight ? 135 : 112) : 200;
        var tint = t.IsLight ? Color.FromArgb(a, 250, 250, 252) : Color.FromArgb(a, 14, 16, 22);
        if (!t.Auto) tint = Color.FromArgb(solid ? 225 : glass ? Math.Min(150, (int)t.PanelColor.A) : 210, t.PanelColor);
        using (var b = new SolidBrush(tint)) g.FillPath(b, path);
        using (var pen = new Pen(Color.FromArgb(t.IsLight ? 120 : 42, 255, 255, 255), 1)) g.DrawPath(pen, path);
    }

    static readonly StringFormat NoWrap = new() { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    static readonly StringFormat Mid = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

    public static void Draw(Graphics g, WidgetSpec sp, RectangleF r, float s, DateTime now, List<(RectangleF r, Action a)> hits)
    {
        var t = Theme.Current;
        using var fg = new SolidBrush(t.TextColor);
        using var soft = new SolidBrush(Color.FromArgb(165, t.TextColor));
        using var acc = new SolidBrush(t.AccentColor);
        var inner = RectangleF.Inflate(r, -16 * s, -14 * s);
        bool wide = r.Width > r.Height * 1.4f, big = r.Height >= 260 * s;
        // a size that fills the card nicely whatever the user resized it to
        float k = Math.Min(r.Width / (wide ? 336 * s : 160 * s), r.Height / (big ? 336 * s : 160 * s));
        k = Math.Clamp(k, 0.75f, 1.6f);
        Font F(float px, bool bold = false) => t.MakeFont(px * s * k, bold ? FontStyle.Bold : FontStyle.Regular);
        switch (sp.Type)
        {
            case "clock":
            {
                bool h24 = sp.On("h24"), sec = sp.On("sec"), date = sp.On("date", true);
                if (sp.On("analog"))
                {
                    float d = Math.Min(inner.Width, inner.Height - (date && wide ? 0 : 0));
                    var face = new RectangleF(wide ? inner.X : inner.X + (inner.Width - d) / 2, inner.Y + (inner.Height - d) / 2, d, d);
                    DrawFace(g, face, now, sec, t, s);
                    if (wide)
                    {
                        var tr = new RectangleF(face.Right + 18 * s, inner.Y, inner.Right - face.Right - 18 * s, inner.Height);
                        using var f1 = F(16, true); using var f2 = F(13);
                        g.DrawString(now.ToString("dddd"), f1, fg, new RectangleF(tr.X, tr.Y + tr.Height / 2 - 26 * s * k, tr.Width, 24 * s * k), NoWrap);
                        if (date) g.DrawString(now.ToString("d MMMM"), f2, soft, new RectangleF(tr.X, tr.Y + tr.Height / 2, tr.Width, 22 * s * k), NoWrap);
                    }
                }
                else
                {
                    string time = now.ToString(h24 ? "HH:mm" : "h:mm");
                    float px = wide ? 56 : big ? 64 : 40;
                    using var ft = F(px);
                    var tsz = g.MeasureString(time, ft);
                    float ty = date ? inner.Y + (wide ? inner.Height / 2 - tsz.Height / 2 - 4 * s : 0) : inner.Y + (inner.Height - tsz.Height) / 2;
                    g.DrawString(time, ft, fg, inner.X - 4 * s, ty);
                    if (sec) using (var fs = F(px * 0.32f)) g.DrawString(now.ToString(":ss") + (h24 ? "" : " " + now.ToString("tt")), fs, soft, inner.X + tsz.Width - 8 * s, ty + tsz.Height * 0.56f);
                    else if (!h24) using (var fs = F(px * 0.3f)) g.DrawString(now.ToString("tt"), fs, soft, inner.X + tsz.Width - 8 * s, ty + tsz.Height * 0.58f);
                    if (date)
                    {
                        using var f1 = F(15, true); using var f2 = F(13);
                        if (wide)
                        {
                            var far = new StringFormat(NoWrap) { Alignment = StringAlignment.Far };
                            g.DrawString(now.ToString("dddd"), f1, fg, new RectangleF(inner.X, inner.Y + inner.Height / 2 - 24 * s * k, inner.Width, 22 * s * k), far);
                            g.DrawString(now.ToString("d MMMM yyyy"), f2, soft, new RectangleF(inner.X, inner.Y + inner.Height / 2, inner.Width, 20 * s * k), far);
                        }
                        else
                        {
                            g.DrawString(now.ToString("dddd"), f1, fg, new RectangleF(inner.X, inner.Bottom - 42 * s * k, inner.Width, 22 * s * k), NoWrap);
                            g.DrawString(now.ToString("d MMMM"), f2, soft, new RectangleF(inner.X, inner.Bottom - 20 * s * k, inner.Width, 20 * s * k), NoWrap);
                        }
                    }
                }
                break;
            }
            case "weather":
            {
                var w = App.Weather.Current;
                using var f1 = F(13, true); using var f2 = F(12.5f);
                if (w == null) { g.DrawString("Getting the weather…", f2, soft, inner); break; }
                if (sp.On("city", true)) g.DrawString(string.IsNullOrEmpty(w.city) ? "Weather" : w.city, f1, fg, new RectangleF(inner.X, inner.Y, inner.Width - 40 * s, 20 * s * k), NoWrap);
                float gl = (wide ? 52 : big ? 64 : 30) * s * k;
                MenuBarWindow.DrawWeatherGlyph(g, w.Category, w.isDay, new RectangleF(inner.Right - gl, wide ? inner.Y + (inner.Height - gl) / 2 : inner.Y - 2 * s, gl, gl));
                using var ft = F(wide ? 48 : big ? 64 : 40);
                g.DrawString($"{WeatherInfo.R(w.temp)}°", ft, fg, inner.X - 4 * s, inner.Y + 20 * s * k);
                g.DrawString(w.Description, f2, soft, new RectangleF(inner.X, inner.Bottom - (sp.On("hilo", true) && w.hi != null ? 40 : 20) * s * k, inner.Width - (wide ? gl : 0), 20 * s * k), NoWrap);
                if (sp.On("hilo", true) && w.hi != null) g.DrawString($"H {WeatherInfo.R(w.hi.Value)}°   L {WeatherInfo.R(w.lo ?? 0)}°", f2, soft, new RectangleF(inner.X, inner.Bottom - 20 * s * k, inner.Width, 20 * s * k), NoWrap);
                break;
            }
            case "system":
            {
                var st = DeskWidgets.Stats; var b = Battery(); double disk = DiskPct();
                var items = new List<(string label, double v, bool warn)> { ("CPU", st.Cpu, st.Cpu > 85), ("Memory", st.Mem, st.Mem > 88) };
                if (b.pct >= 0) items.Add(("Battery", b.pct, b.pct <= 20 && !b.plugged));
                if (disk >= 0) items.Add(("Disk", disk, disk > 92));
                if (sp.On("bars"))
                {
                    float rowH = Math.Min(40 * s * k, inner.Height / items.Count);
                    using var f1 = F(11.5f, true); using var f2 = F(11.5f);
                    for (int i = 0; i < items.Count; i++)
                    {
                        var (label, v, warn) = items[i];
                        float y = inner.Y + i * rowH;
                        g.DrawString(label, f1, fg, inner.X, y);
                        g.DrawString($"{v:0}%", f2, soft, new RectangleF(inner.X, y, inner.Width, 18 * s * k), new StringFormat(NoWrap) { Alignment = StringAlignment.Far });
                        var track = new RectangleF(inner.X, y + 20 * s * k, inner.Width, 6 * s);
                        using (var p = LayeredWindow.RoundRect(track, 3 * s)) using (var tb = new SolidBrush(t.Ink(t.IsLight ? 28 : 40))) g.FillPath(tb, p);
                        var fill = new RectangleF(track.X, track.Y, Math.Max(6 * s, track.Width * (float)Math.Clamp(v / 100, 0, 1)), track.Height);
                        using (var p = LayeredWindow.RoundRect(fill, 3 * s)) using (var fb = new SolidBrush(warn ? Color.FromArgb(255, 240, 90, 80) : t.AccentColor)) g.FillPath(fb, p);
                    }
                    break;
                }
                int cols = wide ? Math.Min(4, items.Count) : 2, rows = (int)Math.Ceiling(items.Count / (double)cols);
                float cw = inner.Width / cols, ch = inner.Height / rows;
                float rad = Math.Min(cw, ch - 18 * s * k) * 0.36f;
                using var fv = F(11, true); using var fl = F(10.5f);
                for (int i = 0; i < items.Count; i++)
                {
                    var (label, v, warn) = items[i];
                    float cx = inner.X + cw * (i % cols) + cw / 2, cy = inner.Y + ch * (i / cols) + ch / 2 - 8 * s * k;
                    using (var p = new Pen(t.Ink(t.IsLight ? 30 : 46), 4.5f * s)) g.DrawEllipse(p, cx - rad, cy - rad, rad * 2, rad * 2);
                    using (var p = new Pen(warn ? Color.FromArgb(255, 240, 90, 80) : t.AccentColor, 4.5f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        if (v > 0.5) g.DrawArc(p, cx - rad, cy - rad, rad * 2, rad * 2, -90, (float)(360 * Math.Clamp(v / 100, 0, 1)));
                    g.DrawString($"{v:0}", fv, fg, new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2), Mid);
                    g.DrawString(label, fl, soft, new RectangleF(cx - cw / 2, cy + rad + 3 * s, cw, 16 * s * k), new StringFormat { Alignment = StringAlignment.Center });
                }
                break;
            }
            case "battery":
            {
                var b = Battery();
                if (b.pct < 0) { using var f = F(13); g.DrawString("No battery: plugged in", f, soft, inner); break; }
                float rad = Math.Min(inner.Height, wide ? inner.Height : inner.Width) * 0.36f;
                float cx = wide ? inner.X + rad + 6 * s : inner.X + inner.Width / 2, cy = inner.Y + inner.Height / 2 - (wide ? 0 : 10 * s);
                var col = b.plugged ? Color.FromArgb(255, 80, 200, 120) : b.pct <= 20 ? Color.FromArgb(255, 240, 90, 80) : t.AccentColor;
                using (var p = new Pen(t.Ink(t.IsLight ? 30 : 46), 7 * s)) g.DrawEllipse(p, cx - rad, cy - rad, rad * 2, rad * 2);
                using (var p = new Pen(col, 7 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, cx - rad, cy - rad, rad * 2, rad * 2, -90, 360 * b.pct / 100f);
                using (var f = F(wide ? 22 : 20, true)) g.DrawString($"{b.pct}%", f, fg, new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2), Mid);
                string status = b.plugged ? (b.pct >= 100 ? "Fully charged" : "Charging") : "On battery";
                var left = SystemInformation.PowerStatus.BatteryLifeRemaining;
                string more = !b.plugged && left > 0 ? $"About {left / 3600}h {left % 3600 / 60}m left" : "";
                using var f1 = F(14, true); using var f2 = F(12);
                if (wide)
                {
                    float tx = cx + rad + 22 * s;
                    g.DrawString(status, f1, fg, new RectangleF(tx, cy - 22 * s * k, inner.Right - tx, 22 * s * k), NoWrap);
                    g.DrawString(more, f2, soft, new RectangleF(tx, cy + 2 * s, inner.Right - tx, 20 * s * k), NoWrap);
                }
                else g.DrawString(status, f2, soft, new RectangleF(inner.X, inner.Bottom - 18 * s * k, inner.Width, 18 * s * k), new StringFormat(NoWrap) { Alignment = StringAlignment.Center });
                break;
            }
            case "calendar":
            {
                if (!wide && !big && r.Height < 200 * s)
                {
                    // small: the day, big
                    using var f1 = F(13, true); using var fd = F(54); using var f2 = F(12.5f);
                    g.DrawString(now.ToString("dddd").ToUpperInvariant(), f1, acc, inner.X, inner.Y);
                    g.DrawString(now.Day.ToString(), fd, fg, inner.X - 4 * s, inner.Y + 18 * s * k);
                    g.DrawString(now.ToString("MMMM yyyy"), f2, soft, new RectangleF(inner.X, inner.Bottom - 18 * s * k, inner.Width, 18 * s * k), NoWrap);
                    break;
                }
                DrawMonth(g, r, s, now, sp.On("mon", CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek == DayOfWeek.Monday), fg, soft, t);
                break;
            }
            case "music":
            {
                var m = App.Media.Current;
                using var f1 = F(13.5f, true); using var f2 = F(12);
                if (m == null)
                {
                    Icons.Draw(g, Icons.Note, new RectangleF(inner.X, inner.Y, 26 * s * k, 26 * s * k), Color.FromArgb(200, t.TextColor));
                    g.DrawString("Nothing playing", f1, fg, new RectangleF(inner.X, inner.Y + 36 * s * k, inner.Width, 20 * s * k), NoWrap);
                    g.DrawString("Play something in Spotify or any player.", f2, soft, new RectangleF(inner.X, inner.Y + 58 * s * k, inner.Width, 40 * s * k));
                    break;
                }
                bool art = sp.On("art", true);
                float a = art ? (wide ? inner.Height : Math.Min(inner.Width, inner.Height) * (big ? 0.62f : 0.42f)) : 0;
                var ar = new RectangleF(inner.X, inner.Y, a, a);
                if (art) DrawArt(g, m, ar, 12 * s);
                float tx = wide ? ar.Right + 14 * s : inner.X, ty = wide ? inner.Y + 4 * s : ar.Bottom + 8 * s;
                float tw = inner.Right - tx;
                g.DrawString(m.title, f1, fg, new RectangleF(tx, ty, tw, 20 * s * k), NoWrap);
                g.DrawString(m.artist, f2, soft, new RectangleF(tx, ty + 20 * s * k, tw, 18 * s * k), NoWrap);
                float py = wide ? ty + 46 * s * k : ty + 42 * s * k;
                if (m.duration > 0 && (wide || big))
                {
                    using (var tb = new SolidBrush(t.Ink(t.IsLight ? 28 : 40))) g.FillRectangle(tb, tx, py, tw, 3 * s);
                    g.FillRectangle(acc, tx, py, tw * (float)Math.Clamp(m.LivePosition / m.duration, 0, 1), 3 * s);
                }
                float bs = 28 * s * k, by = wide ? inner.Bottom - bs : inner.Bottom - bs;
                float bx = wide ? tx : inner.X + (inner.Width - bs * 3 - 16 * s) / 2;
                if (!wide && !big && art) { bx = ar.Right + 6 * s; by = ar.Y + (a - bs) / 2; bs = Math.Min(bs, (inner.Right - bx - 8 * s) / 3); }
                void B(int i, string icon, string cmd)
                {
                    var br = new RectangleF(bx + i * (bs + 8 * s), by, bs, bs);
                    using (var hb = new SolidBrush(t.Ink(t.IsLight ? 16 : 26))) g.FillEllipse(hb, br);
                    Icons.Draw(g, icon, RectangleF.Inflate(br, -bs * 0.28f, -bs * 0.28f), t.TextColor);
                    hits?.Add((br, () => App.Media.Command(cmd)));
                }
                B(0, Icons.Prev, "prev"); B(1, m.playing ? Icons.Pause : Icons.Play, "toggle"); B(2, Icons.Next, "next");
                break;
            }
            case "notes":
            {
                sp.Opt.TryGetValue("text", out var text);
                using var f1 = F(12.5f, true); using var f2 = F(13);
                using (var yb = new SolidBrush(Color.FromArgb(255, 250, 204, 80))) g.FillEllipse(yb, inner.X, inner.Y + 4 * s, 8 * s, 8 * s);
                g.DrawString("Note", f1, fg, inner.X + 14 * s, inner.Y);
                var body = new RectangleF(inner.X, inner.Y + 24 * s * k, inner.Width, inner.Bottom - inner.Y - 24 * s * k);
                if (string.IsNullOrWhiteSpace(text)) g.DrawString("Click to write a note…", f2, soft, body);
                else g.DrawString(text, f2, fg, body, new StringFormat { Trimming = StringTrimming.EllipsisWord });
                break;
            }
            case "world":
            {
                bool h24 = sp.On("h24");
                var cities = WidgetKinds.Cities;
                int n = wide ? Math.Min(4, cities.Length) : big ? 6 : 3;
                using var f1 = F(12.5f, true); using var f2 = F(11); using var ft = F(wide ? 20 : 15);
                if (wide)
                {
                    float cw = inner.Width / n;
                    for (int i = 0; i < n; i++)
                    {
                        var (city, zone) = cities[i];
                        DateTime there; try { there = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(zone)); } catch { continue; }
                        var c = new RectangleF(inner.X + i * cw, inner.Y, cw, inner.Height);
                        float d = Math.Min(cw - 14 * s, inner.Height - 46 * s * k);
                        DrawFace(g, new RectangleF(c.X + (cw - d) / 2, c.Y, d, d), there, false, t, s);
                        g.DrawString(city, f1, fg, new RectangleF(c.X, c.Y + d + 6 * s, cw, 18 * s * k), new StringFormat(NoWrap) { Alignment = StringAlignment.Center });
                        g.DrawString(there.ToString(h24 ? "HH:mm" : "h:mm tt"), f2, soft, new RectangleF(c.X, c.Y + d + 24 * s * k, cw, 16 * s * k), new StringFormat(NoWrap) { Alignment = StringAlignment.Center });
                    }
                    break;
                }
                float rowH = inner.Height / n;
                for (int i = 0; i < n; i++)
                {
                    var (city, zone) = cities[i];
                    DateTime there; try { there = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(zone)); } catch { continue; }
                    float y = inner.Y + i * rowH;
                    var diff = there - now; string sign = diff >= TimeSpan.Zero ? "+" : "−"; diff = diff.Duration();
                    g.DrawString(city, f1, fg, new RectangleF(inner.X, y + rowH / 2 - 17 * s * k, inner.Width * 0.6f, 18 * s * k), NoWrap);
                    g.DrawString($"{sign}{(int)diff.TotalHours}h{(diff.Minutes != 0 ? $" {diff.Minutes}m" : "")}", f2, soft, new RectangleF(inner.X, y + rowH / 2 + 1 * s, inner.Width * 0.6f, 16 * s * k), NoWrap);
                    g.DrawString(there.ToString(h24 ? "HH:mm" : "h:mm"), ft, fg, new RectangleF(inner.X, y, inner.Width, rowH), new StringFormat(NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center });
                }
                break;
            }
        }
    }

    static void DrawFace(Graphics g, RectangleF r, DateTime now, bool sec, Theme t, float s)
    {
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, rad = r.Width / 2;
        using (var b = new SolidBrush(t.Ink(t.IsLight ? 12 : 18))) g.FillEllipse(b, r);
        for (int i = 0; i < 12; i++)
        {
            double a = i * Math.PI / 6;
            float l = i % 3 == 0 ? 0.16f : 0.08f;
            using var p = new Pen(Color.FromArgb(i % 3 == 0 ? 220 : 130, t.TextColor), (i % 3 == 0 ? 2.2f : 1.4f) * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(p, cx + (float)Math.Sin(a) * rad * (0.9f - l), cy - (float)Math.Cos(a) * rad * (0.9f - l), cx + (float)Math.Sin(a) * rad * 0.9f, cy - (float)Math.Cos(a) * rad * 0.9f);
        }
        void Hand(double frac, float len, float w, Color c)
        {
            double a = frac * Math.PI * 2;
            using var p = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(p, cx, cy, cx + (float)Math.Sin(a) * rad * len, cy - (float)Math.Cos(a) * rad * len);
        }
        Hand((now.Hour % 12 + now.Minute / 60.0) / 12, 0.5f, 3.6f * s, t.TextColor);
        Hand((now.Minute + now.Second / 60.0) / 60, 0.74f, 2.6f * s, t.TextColor);
        if (sec) Hand(now.Second / 60.0, 0.8f, 1.2f * s, t.AccentColor);
        using (var b = new SolidBrush(t.AccentColor)) g.FillEllipse(b, cx - 3.5f * s, cy - 3.5f * s, 7 * s, 7 * s);
    }

    static void DrawMonth(Graphics g, RectangleF r, float s, DateTime now, bool monday, Brush fg, Brush soft, Theme t)
    {
        using (var f = t.MakeFont(13.5f * s, FontStyle.Bold)) using (var ab = new SolidBrush(t.AccentColor))
            g.DrawString(now.ToString("MMMM").ToUpperInvariant(), f, ab, r.X + 16 * s, r.Y + 12 * s);
        var culture = CultureInfo.CurrentCulture;
        int firstDow = monday ? 1 : 0;
        float cw = (r.Width - 24 * s) / 7, top = r.Y + 38 * s, ch = (r.Bottom - top - 10 * s) / 7;
        var cf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        float px = Math.Clamp(Math.Min(cw, ch) * 0.42f, 9 * s, 16 * s);
        using var head = t.MakeFont(px * 0.9f, FontStyle.Bold);
        using var day = t.MakeFont(px);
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

    static string artFor; static Bitmap art;
    static void DrawArt(Graphics g, MediaInfo m, RectangleF r, float rad)
    {
        if (artFor != m.art)
        {
            artFor = m.art; art?.Dispose(); art = null;
            try { if (m.art != null) art = new Bitmap(new MemoryStream(Convert.FromBase64String(m.art[(m.art.IndexOf(',') + 1)..]))); } catch { }
        }
        using var clip = LayeredWindow.RoundRect(r, rad);
        if (art != null) { var st = g.Save(); g.SetClip(clip, CombineMode.Intersect); g.DrawImage(art, r); g.Restore(st); }
        else using (var b = new SolidBrush(Theme.Current.AccentColor)) g.FillPath(b, clip);
    }
}

/// <summary>The widget library: every widget with a live preview. Click one to put it on the desktop.</summary>
public class WidgetLibrary : Form
{
    float s = 1;
    PointF mouse = new(-1, -1);
    readonly List<(RectangleF r, Action a)> hits = new();
    readonly Timer refresh = new() { Interval = 1000 };

    public WidgetLibrary()
    {
        Text = "Stella UI · Widget library";
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = true; TopMost = true;
        DoubleBuffered = true; KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
        MouseMove += (_, e) => { mouse = e.Location; Invalidate(); };
        MouseUp += (_, e) => { if (e.Button != MouseButtons.Left) return; foreach (var (r, a) in hits.ToArray()) if (r.Contains(e.Location)) { a(); return; } };
        MouseDown += (_, e) => { if (e.Button == MouseButtons.Left && e.Y < 56 * s && !hits.Any(h => h.r.Contains(e.Location))) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } };
        refresh.Tick += (_, _) => Invalidate();
        Deactivate += (_, _) => refresh.Stop();
        Activated += (_, _) => refresh.Start();
    }

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    public void ShowLibrary()
    {
        var scr = Screen.PrimaryScreen.WorkingArea;
        s = DpiScaleAt(new Point(scr.Left + scr.Width / 2, scr.Top + scr.Height / 2));
        int w = (int)(900 * s), h = (int)(640 * s);
        Bounds = new Rectangle(scr.Left + (scr.Width - w) / 2, scr.Top + (scr.Height - h) / 2, w, h);
        if (!Visible) Show();
        try { int v = 2; DwmSetWindowAttribute(Handle, 33, ref v, 4); int dark = Theme.Current.IsLight ? 0 : 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        ForceForeground(Handle); Activate();
        refresh.Start();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; var t = Theme.Current;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var bg = t.IsLight ? Color.FromArgb(244, 245, 250) : Color.FromArgb(22, 24, 31);
        g.Clear(Look.Mix(bg, t.AccentColor, 0.04f));
        hits.Clear();
        using var fg = new SolidBrush(t.TextColor);
        using var soft = new SolidBrush(Color.FromArgb(160, t.TextColor));
        using (var f = t.MakeFont(20 * s, FontStyle.Bold)) g.DrawString("Widget library", f, fg, 26 * s, 18 * s);
        using (var f = t.MakeFont(12 * s)) g.DrawString("Click a widget to add it. On the desktop, hold any widget for 2 seconds to move, resize, change or remove widgets; press Done when finished.", f, soft, new RectangleF(28 * s, 52 * s, Width - 56 * s, 20 * s));
        // close button
        var cr = new RectangleF(Width - 46 * s, 16 * s, 30 * s, 30 * s);
        using (var b = new SolidBrush(t.Ink(cr.Contains(mouse) ? 40 : 18))) g.FillEllipse(b, cr);
        Icons.Draw(g, Icons.Close, RectangleF.Inflate(cr, -9 * s, -9 * s), t.TextColor);
        hits.Add((cr, Hide));

        var kinds = WidgetKinds.All;
        int cols = 4; float gap = 18 * s, x0 = 26 * s, y0 = 88 * s;
        float cw = (Width - x0 * 2 - gap * (cols - 1)) / cols, ch = (Height - y0 - 70 * s - gap) / 2;
        var now = DateTime.Now;
        for (int i = 0; i < kinds.Length; i++)
        {
            var k = kinds[i];
            var cell = new RectangleF(x0 + (i % cols) * (cw + gap), y0 + (i / cols) * (ch + gap), cw, ch);
            bool hot = cell.Contains(mouse);
            using (var p = LayeredWindow.RoundRect(cell, 18 * s)) using (var b = new SolidBrush(t.Ink(hot ? (t.IsLight ? 20 : 30) : (t.IsLight ? 9 : 14)))) g.FillPath(b, p);
            // live preview, small size
            float ps = s * 0.82f;
            var sz = k.Sizes[0];
            var pr = new RectangleF(cell.X + (cell.Width - sz.Width * ps) / 2, cell.Y + 14 * s, sz.Width * ps, sz.Height * ps);
            var spec = new WidgetSpec { Type = k.Type, W = sz.Width, H = sz.Height };
            if (k.Type == "clock") spec.Set("date", true);
            using (var p = LayeredWindow.RoundRect(pr, 20 * ps)) using (var b = new SolidBrush(t.IsLight ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(235, 34, 37, 47))) g.FillPath(b, p);
            var st = g.Save(); using (var clip = LayeredWindow.RoundRect(pr, 20 * ps)) g.SetClip(clip);
            WidgetArt.Draw(g, spec, pr, ps, now, null);
            g.Restore(st);
            using (var f = t.MakeFont(13.5f * s, FontStyle.Bold)) g.DrawString(k.Name, f, fg, new RectangleF(cell.X + 14 * s, pr.Bottom + 12 * s, cell.Width - 28 * s, 20 * s));
            using (var f = t.MakeFont(11 * s)) g.DrawString(k.About, f, soft, new RectangleF(cell.X + 14 * s, pr.Bottom + 34 * s, cell.Width - 28 * s, 34 * s));
            var add = new RectangleF(cell.X + 14 * s, cell.Bottom - 40 * s, cell.Width - 28 * s, 28 * s);
            using (var p = LayeredWindow.RoundRect(add, 14 * s)) using (var b = new SolidBrush(hot ? t.AccentColor : Color.FromArgb(50, t.AccentColor))) g.FillPath(b, p);
            using (var f = t.MakeFont(12 * s, FontStyle.Bold)) using (var b = new SolidBrush(hot ? Color.White : t.TextColor))
                g.DrawString("+  Add to desktop", f, b, add, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            string type = k.Type;
            hits.Add((cell, () => DeskWidgets.Add(type)));
        }
        // bottom row
        var reset = new RectangleF(x0, Height - 50 * s, 190 * s, 30 * s);
        using (var p = LayeredWindow.RoundRect(reset, 15 * s)) using (var b = new SolidBrush(t.Ink(reset.Contains(mouse) ? 34 : 16))) g.FillPath(b, p);
        using (var f = t.MakeFont(12 * s)) g.DrawString("Reset to the default widgets", f, fg, reset, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
        hits.Add((reset, DeskWidgets.Reset));
        using (var f = t.MakeFont(11.5f * s)) g.DrawString($"{DeskWidgets.Specs.Count} on your desktop", f, soft, new RectangleF(reset.Right + 16 * s, reset.Y, 300 * s, reset.Height), new StringFormat { LineAlignment = StringAlignment.Center });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        base.OnFormClosing(e);
    }
}
