using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>The dock doubles as the taskbar: pinned apps, then any other open apps, with live
/// window previews on hover. Icons swell under the mouse; dots mark running apps.</summary>
public class DockWindow : LayeredWindow
{
    class Slot
    {
        public DockItem Item;            // null for an unpinned open app
        public string Name;
        public Bitmap Icon; public bool Running; public float Scale = 1;
        public float Bounce; public float X, Size; public bool Separator, Drawer;
        public string ProcName;          // lower-case process name
        public string ExeKey;            // lower-case full exe path, when known
        public List<IntPtr> Windows = new();
    }

    readonly List<Slot> slots = new();
    readonly Timer anim = new() { Interval = 15 };
    readonly Timer running = new() { Interval = 1000 };
    readonly Dictionary<string, Bitmap> iconCache = new(StringComparer.OrdinalIgnoreCase);
    readonly PreviewWindow preview = new();
    float s;
    int baseIcon, maxIcon, pad, gap, margin, labelH;
    float hover, mouseX = -1;
    int hoverIndex = -1, previewIndex = -1;
    DateTime hoverSince = DateTime.MaxValue, leftAt = DateTime.MaxValue;
    bool dirty = true, hiddenForFullscreen;
    Rectangle plateRect;
    Point winPos; Size winSize;
    string openSignature = "";

    /// <summary>Windows sometimes says "a full-screen app opened" and never says it closed. If nothing
    /// full-screen is actually in front, come back.</summary>
    public void ClearStaleFullscreen() { if (hiddenForFullscreen) { hiddenForFullscreen = false; if (App.Settings.Dock) Show(); App.Mark("dock: stale full-screen cleared"); } }

    public DockWindow()
    {
        Text = "Stella UI Dock";
        AllowDrop = true;
        AppBarEdge = ABE_BOTTOM;
        anim.Tick += (_, _) => { TrackFront(); Tick(); };
        running.Tick += (_, _) => { TrackFront(); RefreshRunning(); };
        FullscreenAppChanged += full => { hiddenForFullscreen = full; if (full) { Hide(); preview.HidePreview(); } else if (App.Settings.Dock) Show(); };
        MouseUp += OnMouseUp;
        DragEnter += (_, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        DragDrop += OnDrop;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Rebuild();
        anim.Start(); running.Start();
    }

    Bitmap IconFor(DockItem item, string key)
    {
        if (iconCache.TryGetValue(key, out var b)) return b;
        var raw = IconHelper.Load(item);
        Bitmap icon = null;
        if (raw != null) { icon = Prescale(IconHelper.Trim(raw), maxIcon); if (!ReferenceEquals(icon, raw)) raw.Dispose(); }
        iconCache[key] = icon;
        return icon;
    }

    public void Rebuild()
    {
        var b = Screen.PrimaryScreen.Bounds;
        float ns = DpiScaleAt(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2));
        if (ns != s) { foreach (var i in iconCache.Values) i?.Dispose(); iconCache.Clear(); }
        s = ns;
        var th = Theme.Current;
        baseIcon = (int)(Math.Clamp(th.DockIcon, 28, 96) * s);
        maxIcon = th.DockMagnify ? Math.Max(baseIcon, (int)(Math.Clamp(th.DockMagnifyTo, 28, 140) * s)) : baseIcon; pad = (int)(7 * s); gap = (int)(7 * s); margin = (int)(8 * s); labelH = (int)(38 * s);
        openSignature = "";
        slots.Clear();
        slots.Add(new Slot { Drawer = true, Name = "Apps" });
        foreach (var item in App.Settings.DockItems.Where(i => i.Kind != "folder" && i.Kind != "recycle")) slots.Add(MakePinned(item));
        AddOpenApps(OpenWindowGroups());
        var tail = App.Settings.DockItems.Where(i => i.Kind == "folder" || i.Kind == "recycle").ToList();
        if (tail.Count > 0) { slots.Add(new Slot { Separator = true }); foreach (var item in tail) slots.Add(MakePinned(item)); }
        ResizeWindow();
        RefreshRunning();
        dirty = true;
    }

    Slot MakePinned(DockItem item)
    {
        string target = item.Path;
        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) target = IconHelper.ResolveShortcut(target) ?? target;
        bool exe = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        return new Slot
        {
            Item = item, Name = item.Name, Icon = IconFor(item, item.IconPath ?? item.Path),
            ProcName = exe && item.Kind != "explorer" ? Path.GetFileNameWithoutExtension(target).ToLowerInvariant() : null,
            ExeKey = exe && item.Kind != "explorer" ? target.ToLowerInvariant() : null
        };
    }

    void ResizeWindow()
    {
        var b = Screen.PrimaryScreen.Bounds;
        int n = slots.Count;
        int w = (int)(n * (baseIcon + gap) + 4 * (maxIcon - baseIcon) + pad * 2 + 240 * s);
        int h = maxIcon + pad * 2 + margin + labelH + (int)(24 * s);
        winSize = new Size(Math.Min(w, b.Width), h);
        winPos = new Point(b.Left + (b.Width - winSize.Width) / 2, b.Bottom - h);
        Bounds = new Rectangle(winPos, winSize);
        AppBarThickness = baseIcon + pad * 2 + margin;
    }

    static Bitmap Prescale(Bitmap src, int size)
    {
        var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(b);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, 0, 0, size, size);
        src.Dispose();
        return b;
    }

    // ---------- open windows ----------
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder sb, ref uint size);
    readonly Dictionary<uint, string> exeOfPid = new();

    string ExeOf(uint pid)
    {
        if (exeOfPid.TryGetValue(pid, out var p)) return p;
        p = null;
        IntPtr h = OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
        if (h != IntPtr.Zero)
        {
            var sb = new StringBuilder(1024); uint n = (uint)sb.Capacity;
            if (QueryFullProcessImageName(h, 0, sb, ref n)) p = sb.ToString();
            CloseHandle(h);
        }
        if (exeOfPid.Count > 500) exeOfPid.Clear();
        exeOfPid[pid] = p;
        return p;
    }

    /// <summary>Open windows grouped by the program that owns them, in z-order (most recent first).</summary>
    List<(string key, string exe, List<IntPtr> wins)> OpenWindowGroups()
    {
        var groups = new List<(string key, string exe, List<IntPtr> wins)>();
        foreach (var h in AppWindows())
        {
            string key, exe;
            if (ClassOf(h) == "CabinetWClass") { key = "explorer"; exe = null; }
            else
            {
                GetWindowThreadProcessId(h, out uint pid);
                exe = ExeOf(pid);
                // Store apps run inside a frame host; the real app is a child window.
                if (exe != null && exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                {
                    IntPtr core = FindWindowEx(h, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                    if (core != IntPtr.Zero) { GetWindowThreadProcessId(core, out uint cp); exe = ExeOf(cp) ?? exe; }
                }
                key = (exe ?? "pid:" + pid).ToLowerInvariant();
            }
            int gi = groups.FindIndex(g => g.key == key);
            if (gi < 0) groups.Add((key, exe, new List<IntPtr> { h })); else groups[gi].wins.Add(h);
        }
        return groups;
    }

    void AddOpenApps(List<(string key, string exe, List<IntPtr> wins)> groups)
    {
        int insertAt = slots.FindIndex(x => x.Separator);
        if (insertAt < 0) insertAt = slots.Count;
        foreach (var g in groups)
        {
            if (slots.Any(x => Matches(x, g.key))) continue;
            string name = g.exe == null ? "App" : Path.GetFileNameWithoutExtension(g.exe);
            try { if (g.exe != null) { var d = FileVersionInfo.GetVersionInfo(g.exe).FileDescription; if (!string.IsNullOrWhiteSpace(d)) name = d.Trim(); } } catch { }
            var item = new DockItem { Name = name, Path = g.exe ?? "" };
            slots.Insert(insertAt++, new Slot
            {
                Name = name, Icon = g.exe != null ? IconFor(item, g.exe) : null,
                ExeKey = g.key, ProcName = g.exe != null ? Path.GetFileNameWithoutExtension(g.exe).ToLowerInvariant() : null
            });
        }
    }

    static bool Matches(Slot x, string key) =>
        !x.Separator && !x.Drawer && (key == "explorer" ? x.Item?.Kind == "explorer" : x.ExeKey == key || (x.ProcName != null && key.EndsWith("\\" + x.ProcName + ".exe")));

    void RefreshRunning()
    {
        var groups = OpenWindowGroups();
        string sig = string.Join("|", groups.Select(g => g.key).OrderBy(k => k));
        bool hasUnpinned = groups.Any(g => !slots.Any(x => x.Item != null && Matches(x, g.key)));
        bool staleUnpinned = slots.Any(x => x.Item == null && !x.Drawer && !x.Separator && !groups.Any(g => g.key == x.ExeKey));
        if (sig != openSignature && (hasUnpinned || staleUnpinned))
        {
            // the set of open apps changed: rebuild the unpinned part of the dock
            slots.RemoveAll(x => x.Item == null && !x.Drawer && !x.Separator);
            AddOpenApps(groups);
            ResizeWindow();
        }
        openSignature = sig;

        HashSet<string> names = null;
        foreach (var sl in slots)
        {
            if (sl.Separator || sl.Drawer) continue;
            var g = groups.FirstOrDefault(x => Matches(sl, x.key));
            sl.Windows = g.wins ?? new List<IntPtr>();
            bool r = sl.Windows.Count > 0;
            if (!r && sl.ProcName != null)
            {
                names ??= ProcessNames();
                r = names.Contains(sl.ProcName);
            }
            if (r != sl.Running) { sl.Running = r; }
        }
        dirty = true;
    }

    // listing every process is slow, so do it at most every 5 seconds
    static HashSet<string> procCache; static DateTime procAt;
    static HashSet<string> ProcessNames()
    {
        if (procCache == null || (DateTime.Now - procAt).TotalSeconds > 15)
        {
            var set = new HashSet<string>();
            foreach (var p in Process.GetProcesses()) { try { set.Add(p.ProcessName.ToLowerInvariant()); } catch { } finally { p.Dispose(); } }
            procCache = set; procAt = DateTime.Now;
        }
        return procCache;
    }

    // ---------- animation and drawing ----------
    void Tick()
    {
        if (!Visible) return;
        GetCursorPos(out var p);
        var local = new Point(p.X - winPos.X, p.Y - winPos.Y);
        var hot = new Rectangle(plateRect.X - (int)(10 * s), plateRect.Y - (maxIcon - baseIcon), plateRect.Width + (int)(20 * s), plateRect.Height + (maxIcon - baseIcon) + margin + 2);
        bool over = plateRect.Width > 0 && hot.Contains(local);
        UpdateSlide(new Point(p.X, p.Y), over);
        // run at full speed only while something moves; otherwise check the mouse ten times a second
        bool animating = over || hover > 0 || (slide > 0 && slide < 1) || preview.Visible || slots.Any(x => x.Bounce > 0) || p.Y >= Screen.PrimaryScreen.Bounds.Bottom - 3;
        anim.Interval = animating ? 15 : 150;
        if (slide > 0.5f) over = false;
        bool overPreview = preview.Visible && preview.Bounds.Contains(p.X, p.Y);
        float target = over || overPreview ? 1 : 0;
        float prevHover = hover;
        hover += (target - hover) * 0.25f;
        if (Math.Abs(hover - target) < 0.01f) hover = target;
        float mx = over ? local.X : mouseX;
        if (Math.Abs(mx - mouseX) > 0.5f || hover != prevHover) { mouseX = mx; dirty = true; }
        foreach (var sl in slots) if (sl.Bounce > 0) { sl.Bounce = Math.Max(0, sl.Bounce - 0.015f); dirty = true; }
        if (dirty) { Render(); dirty = false; }

        // live window previews
        int hi = over ? hoverIndex : -1;
        if (hi >= 0 && slots[hi].Windows.Count > 0)
        {
            leftAt = DateTime.MaxValue;
            if (hi != previewIndex)
            {
                if (preview.Visible) ShowPreview(hi);
                else if (hoverSince == DateTime.MaxValue) hoverSince = DateTime.Now;
                else if ((DateTime.Now - hoverSince).TotalMilliseconds > 450) ShowPreview(hi);
            }
        }
        else
        {
            hoverSince = DateTime.MaxValue;
            if (preview.Visible && !overPreview && (hi < 0 || slots[hi].Windows.Count == 0))
            {
                if (leftAt == DateTime.MaxValue) leftAt = DateTime.Now;
                else if ((DateTime.Now - leftAt).TotalMilliseconds > 350) { preview.HidePreview(); previewIndex = -1; leftAt = DateTime.MaxValue; }
            }
        }
    }

    void ShowPreview(int i)
    {
        previewIndex = i; hoverSince = DateTime.MaxValue;
        var sl = slots[i];
        var anchor = new Point(winPos.X + (int)(sl.X + sl.Size / 2), winPos.Y + plateRect.Y - (maxIcon - baseIcon) - (int)(6 * s));
        preview.ShowFor(sl.Windows, anchor, s);
    }

    void DoLayout()
    {
        float total = 0;
        foreach (var sl in slots) total += sl.Separator ? gap * 2 : baseIcon + gap;
        total -= gap;
        float x = (winSize.Width - total) / 2f;
        var centers = new float[slots.Count];
        for (int i = 0; i < slots.Count; i++)
        {
            float wdt = slots[i].Separator ? gap * 2 : baseIcon;
            centers[i] = x + wdt / 2; x += wdt + gap;
        }
        float range = baseIcon * 2.6f, mag = maxIcon / (float)baseIcon - 1;
        float grownTotal = 0;
        for (int i = 0; i < slots.Count; i++)
        {
            var sl = slots[i];
            float d = Math.Abs(mouseX - centers[i]);
            float k = d < range ? (float)((Math.Cos(Math.PI * d / range) + 1) / 2) : 0;
            sl.Scale = sl.Separator ? 1 : 1 + mag * k * hover;
            sl.Size = sl.Separator ? gap * 2 : baseIcon * sl.Scale;
            grownTotal += sl.Size + gap;
        }
        grownTotal -= gap;
        float left;
        if (hover > 0 && mouseX >= 0)
        {
            float baseLeft = (winSize.Width - total) / 2f;
            float frac = Math.Clamp((mouseX - baseLeft) / Math.Max(1, total), 0, 1);
            left = (winSize.Width - total) / 2f - (grownTotal - total) * frac;
        }
        else left = (winSize.Width - grownTotal) / 2f;
        x = left;
        foreach (var sl in slots) { sl.X = x; x += sl.Size + gap; }
        hoverIndex = -1;
        if (hover > 0.5f)
            for (int i = 0; i < slots.Count; i++)
                if (!slots[i].Separator && mouseX >= slots[i].X - gap / 2f && mouseX < slots[i].X + slots[i].Size + gap / 2f) hoverIndex = i;
    }

    void DrawDrawerIcon(Graphics g, RectangleF r)
    {
        // a plain glass tile with a dot grid: no bright colours, matches the theme
        var th = Theme.Current;
        using (var path = RoundRect(r, r.Width * .24f))
        {
            using (var br = new SolidBrush(th.IsLight ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(70, 255, 255, 255))) g.FillPath(br, path);
            using var pen = new Pen(th.Ink(40), Math.Max(1, s)); g.DrawPath(pen, path);
        }
        using var dot = new SolidBrush(th.TextColor);
        float cell = r.Width / 5.2f, d = cell * .62f;
        for (int y = 0; y < 3; y++) for (int x = 0; x < 3; x++)
            g.FillEllipse(dot, r.X + r.Width / 2 + (x - 1) * cell * 1.25f - d / 2, r.Y + r.Height / 2 + (y - 1) * cell * 1.25f - d / 2, d, d);
    }

    void Render()
    {
        DoLayout();
        using var bmp = new Bitmap(winSize.Width, winSize.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            float plateH = baseIcon + pad * 2;
            float plateBottom = winSize.Height - margin;
            float first = slots.Count > 0 ? slots[0].X : 0, last = slots.Count > 0 ? slots[^1].X + slots[^1].Size : 0;
            var plate = new RectangleF(first - pad * 1.3f, plateBottom - plateH, last - first + pad * 2.6f, plateH);
            plateRect = Rectangle.Round(plate);

            var th = Theme.Current;
            for (int i = 4; i >= 1; i--)
                using (var sp = RoundRect(new RectangleF(plate.X - i * s, plate.Y - i * s + 3 * s, plate.Width + i * 2 * s, plate.Height + i * 2 * s), 18 * s + i * s))
                using (var sb = new SolidBrush(Color.FromArgb(8, 0, 0, 0))) g.FillPath(sb, sp);
            using (var path = RoundRect(plate, Math.Max(4, th.Corner + 2) * s))
            {
                var dc = th.DockColor;
                var onScreen = new Rectangle(winPos.X + (int)plate.X, winPos.Y + (int)plate.Y, (int)plate.Width, (int)plate.Height);
                bool glass = Look.DrawGlass(g, plate, onScreen, path);
                using (var fill = new SolidBrush(glass ? dc : Color.FromArgb(Math.Max((int)dc.A, 205), dc))) g.FillPath(fill, path);
                using var pen = new Pen(th.IsLight ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(46, 255, 255, 255), Math.Max(1, s));
                g.DrawPath(pen, path);
            }

            IntPtr fg = GetForegroundWindow();
            for (int i = 0; i < slots.Count; i++)
            {
                var sl = slots[i];
                if (sl.Separator)
                {
                    using var sepPen = new Pen(th.Ink(50), Math.Max(1, s));
                    float cx = sl.X + sl.Size / 2;
                    g.DrawLine(sepPen, cx, plate.Y + pad * 1.2f, cx, plate.Bottom - pad * 1.2f);
                    continue;
                }
                float bounce = sl.Bounce > 0 ? (float)Math.Abs(Math.Sin(sl.Bounce * Math.PI * 3)) * 22 * s : 0;
                var r = new RectangleF(sl.X, plate.Bottom - pad - sl.Size - bounce, sl.Size, sl.Size);
                if (sl.Drawer) DrawDrawerIcon(g, RectangleF.Inflate(r, -sl.Size * .06f, -sl.Size * .06f));
                else if (sl.Icon != null) g.DrawImage(sl.Icon, r);
                else
                {
                    using var ph = RoundRect(r, sl.Size * .22f); using var br = new SolidBrush(Color.FromArgb(200, 90, 110, 150)); g.FillPath(br, ph);
                    using var f = UiFont(sl.Size * .42f, FontStyle.Bold); using var tb = new SolidBrush(Color.White);
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(sl.Name.Length > 0 ? sl.Name[..1].ToUpper() : "?", f, tb, r, sf);
                }
                if (sl.Running)
                {
                    // a wider pill marks the app you're using; extra dots show how many windows are open
                    bool active = sl.Windows.Contains(fg);
                    float d = 4.5f * s, y = plate.Bottom - pad / 2f - d / 2 + 1;
                    using var dot = new SolidBrush(Color.FromArgb(active ? 255 : 190, th.TextColor));
                    if (active) { using var pp = RoundRect(new RectangleF(sl.X + sl.Size / 2 - 7 * s, y, 14 * s, d), d / 2); g.FillPath(dot, pp); }
                    else g.FillEllipse(dot, sl.X + sl.Size / 2 - d / 2, y, d, d);
                }
            }

            if (hoverIndex >= 0 && !preview.Visible && Theme.Current.DockLabels)
            {
                var sl = slots[hoverIndex];
                using var f = UiFont(13.5f * s);
                var sz = g.MeasureString(sl.Name, f);
                float lw = sz.Width + 22 * s, lh = sz.Height + 8 * s;
                float lx = Math.Clamp(sl.X + sl.Size / 2 - lw / 2, 2, winSize.Width - lw - 2);
                float ly = plate.Bottom - pad - sl.Size - lh - 10 * s;
                var lr = new RectangleF(lx, ly, lw, lh);
                using var lp = RoundRect(lr, 8 * s);
                using var lb = new SolidBrush(th.IsLight ? Color.FromArgb(235, 248, 248, 250) : Color.FromArgb(225, 28, 30, 38));
                g.FillPath(lb, lp);
                using var lpen = new Pen(th.Ink(40), Math.Max(1, s)); g.DrawPath(lpen, lp);
                using var tb = new SolidBrush(th.TextColor);
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(sl.Name, f, tb, lr, sf);
            }
        }
        SetBitmap(bmp, new Point(winPos.X, winPos.Y + (int)(slide * (Height - plateRect.Y + 4))));
    }

    // ---------- clicks ----------
    int SlotAt(Point local)
    {
        for (int i = 0; i < slots.Count; i++)
        {
            var sl = slots[i]; if (sl.Separator) continue;
            if (local.X >= sl.X - gap / 2f && local.X < sl.X + sl.Size + gap / 2f && local.Y >= plateRect.Y - (sl.Size - baseIcon) - 4 * s) return i;
        }
        return -1;
    }

    IntPtr beforeClick; static int clickLogs;
    void TrackFront()
    {
        var f = GetForegroundWindow();
        if (f == IntPtr.Zero) return;
        GetWindowThreadProcessId(f, out uint p);
        if (p != (uint)Environment.ProcessId) beforeClick = f;
    }   // the window that was in front the moment the dock was clicked
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21 /*WM_MOUSEACTIVATE*/ || m.Msg == 0x201 /*WM_LBUTTONDOWN*/)
        {
            var f = GetForegroundWindow();
            GetWindowThreadProcessId(f, out uint p);
            if (p != (uint)Environment.ProcessId) beforeClick = f;
        }
        base.WndProc(ref m);
    }

    void OnMouseUp(object sender, MouseEventArgs e)
    {
        int i = SlotAt(e.Location);
        if (clickLogs < 30 && e.Button == MouseButtons.Left) { clickLogs++; App.LogLine($"dock click: at {e.Location} slot {i}" + (i >= 0 ? $" {slots[i].Name} running {slots[i].Running} windows {slots[i].Windows.Count} front {ClassOf(GetForegroundWindow())}" : "")); }
        if (i < 0) return;
        var sl = slots[i];
        preview.HidePreview(); previewIndex = -1;
        if (e.Button == MouseButtons.Left) Activate(sl);
        else if (e.Button == MouseButtons.Right) ShowItemMenu(sl, e.Location);
        else if (e.Button == MouseButtons.Middle && sl.Item != null) Launch(sl);
    }

    void Activate(Slot sl)
    {
        if (sl.Drawer) { App.ToggleDrawer(); return; }
        if (sl.Windows.Count > 0)
        {
            // clicking the dock can make the dock itself the active window, so look at the app that was in front before
            IntPtr fg = GetForegroundWindow();
            GetWindowThreadProcessId(fg, out uint fgPid);
            if (fg == IntPtr.Zero || fgPid == (uint)Environment.ProcessId) fg = beforeClick;
            int at = sl.Windows.IndexOf(fg);
            if (at < 0 && fg != IntPtr.Zero) at = sl.Windows.IndexOf(GetAncestor(fg, 3 /*GA_ROOTOWNER*/));
            if (clickLogs++ < 30) App.LogLine($"dock click: {sl.Item?.Name ?? "?"} now-front {ClassOf(GetForegroundWindow())} before {ClassOf(beforeClick)} using {ClassOf(fg)} 0x{fg.ToInt64():X} windows [{string.Join(",", sl.Windows.Select(w => "0x" + w.ToInt64().ToString("X") + (IsIconic(w) ? " min" : "")))}] match {at}");
            // the app is already in front: clicking it again tucks it away, like the Windows taskbar
            if (at >= 0 && !IsIconic(sl.Windows[at])) { ShowWindow(sl.Windows[at], SW_MINIMIZE); return; }
            // cycle through this app's windows, most recently used first
            IntPtr win = at >= 0 ? sl.Windows[(at + 1) % sl.Windows.Count] : sl.Windows[0];
            if (IsIconic(win)) ShowWindow(win, SW_RESTORE);
            SetForegroundWindow(win);
            return;
        }
        if (sl.Item == null) return;
        Launch(sl);
    }

    void Launch(Slot sl)
    {
        var item = sl.Item;
        sl.Bounce = Theme.Current.Animations ? 1 : 0;
        try
        {
            if (item.Kind == "recycle") Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true });
            else if (item.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) Process.Start("explorer.exe", item.Path);
            else Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show($"Couldn't open {item.Name}.\n\n{ex.Message}", "Stella UI", MessageBoxButtons.OK, MessageBoxIcon.Warning); sl.Bounce = 0; }
    }

    void ShowItemMenu(Slot sl, Point at)
    {
        var m = MenuBuilder.NewMenu();
        if (sl.Drawer)
        {
            m.Items.Add("Open apps", null, (_, _) => App.ToggleDrawer());
            m.Items.Add("Refresh app list", null, (_, _) => AppCatalog.ScanInBackground(this, true));
        }
        else
        {
            foreach (var w in sl.Windows.Take(8))
            {
                string t = TitleOf(w); if (t.Length > 48) t = t[..48] + "…";
                var h = w;
                m.Items.Add(t, null, (_, _) => { if (IsIconic(h)) ShowWindow(h, SW_RESTORE); SetForegroundWindow(h); });
            }
            if (sl.Windows.Count > 0) m.Items.Add(new ToolStripSeparator());
            if (sl.Item != null) m.Items.Add(sl.Windows.Count > 0 ? "New window" : "Open", null, (_, _) => Launch(sl));
            if (sl.Item != null && sl.Item.Kind == "app" && (File.Exists(sl.Item.Path) || Directory.Exists(sl.Item.Path)))
                m.Items.Add("Show in folder", null, (_, _) => Process.Start("explorer.exe", $"/select,\"{sl.Item.Path}\""));
            if (sl.Item == null && sl.ExeKey != null && File.Exists(sl.ExeKey))
                m.Items.Add("Keep in Dock", null, (_, _) => Pin(sl));
            if (sl.Windows.Count > 0)
                m.Items.Add(sl.Windows.Count == 1 ? "Close window" : $"Close {sl.Windows.Count} windows", null, (_, _) => { foreach (var w in sl.Windows) PostMessage(w, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero); });
            if (sl.Windows.Count > 0)
                m.Items.Add("End task", null, (_, _) => { var wins = sl.Windows.ToList(); System.Threading.Tasks.Task.Run(() => RunningApps.EndTask(wins)); });
            if (sl.Item != null && sl.Item.Kind != "recycle")
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Remove from Dock", null, (_, _) => { App.Settings.DockItems.Remove(sl.Item); App.Settings.Save(); Rebuild(); });
            }
        }
        SetForegroundWindow(Handle);
        menuOpen = true; m.Closed += (_, _) => menuOpen = false;
        m.Show(this, at);
    }

    void Pin(Slot sl)
    {
        string exe = sl.ExeKey;
        var real = Directory.Exists(Path.GetDirectoryName(exe) ?? "") ? Directory.GetFiles(Path.GetDirectoryName(exe), Path.GetFileName(exe)).FirstOrDefault() ?? exe : exe;
        int insertAt = App.Settings.DockItems.FindIndex(i => i.Kind == "folder" || i.Kind == "recycle");
        if (insertAt < 0) insertAt = App.Settings.DockItems.Count;
        App.Settings.DockItems.Insert(insertAt, new DockItem { Name = sl.Name, Path = real });
        App.Settings.Save();
        Rebuild();
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        int insertAt = App.Settings.DockItems.FindIndex(i => i.Kind == "folder" || i.Kind == "recycle");
        if (insertAt < 0) insertAt = App.Settings.DockItems.Count;
        foreach (var f in files)
        {
            if (App.Settings.DockItems.Any(i => string.Equals(i.Path, f, StringComparison.OrdinalIgnoreCase))) continue;
            string name = Path.GetFileNameWithoutExtension(f);
            try { if (f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { var d = FileVersionInfo.GetVersionInfo(f).FileDescription; if (!string.IsNullOrWhiteSpace(d)) name = d.Trim(); } } catch { }
            bool dir = Directory.Exists(f);
            var item = new DockItem { Name = name, Path = f, Kind = dir ? "folder" : "app" };
            if (dir) App.Settings.DockItems.Add(item); else App.Settings.DockItems.Insert(insertAt++, item);
        }
        App.Settings.Save();
        Rebuild();
    }

    public void ShowDock()
    {
        if (!IsHandleCreated) CreateHandle();
        if (!hiddenForFullscreen) Show();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        dirty = true;
    }

    public void HideDock() { UnregisterAppBar(); Hide(); preview.HidePreview(); }

    // ---------- auto-hide: the dock doesn't take space from windows, it slides away when one covers it ----------
    float slide;               // 0 = fully shown, 1 = tucked below the screen
    DateTime nextOverlapCheck, revealUntil;
    bool covered;

    Rectangle PlateOnScreen => new(winPos.X + plateRect.X, winPos.Y + plateRect.Y, plateRect.Width, plateRect.Height);

    bool WindowCoversDock()
    {
        var plate = PlateOnScreen;
        if (plate.Width <= 0) return false;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return covered;   // our own menus and previews: keep the current state
        string cls = ClassOf(fg);
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") return false;
        if (!IsWindowVisible(fg) || IsIconic(fg) || !GetWindowRect(fg, out var r)) return false;
        var wr = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        return wr.IntersectsWith(plate);
    }

    void UpdateSlide(Point cursor, bool overDock)
    {
        if (!App.Settings.DockAutoHide) { if (slide != 0) { slide = 0; dirty = true; } return; }
        if (DateTime.Now >= nextOverlapCheck) { covered = WindowCoversDock(); nextOverlapCheck = DateTime.Now.AddMilliseconds(150); }
        var scr = Screen.PrimaryScreen.Bounds;
        var plate = PlateOnScreen;
        bool atEdge = cursor.Y >= scr.Bottom - 2 && cursor.X >= plate.Left - 40 * s && cursor.X <= plate.Right + 40 * s;
        if (atEdge || (overDock && slide < 0.5f) || preview.Visible || menuOpen) revealUntil = DateTime.Now.AddMilliseconds(500);
        float target = covered && DateTime.Now > revealUntil ? 1 : 0;
        // coming up over an app: jump above it, even apps that pin themselves "always on top"
        if (target == 0 && slide >= 0.99f) SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        if (slide != target)
        {
            slide = Theme.Current.Animations ? slide + (target - slide) * 0.22f : target;
            if (Math.Abs(target - slide) < 0.01f) slide = target;
            dirty = true;
        }
    }
    bool menuOpen;

    protected override void Dispose(bool disposing)
    {
        if (disposing) { anim.Dispose(); running.Dispose(); preview.Dispose(); foreach (var i in iconCache.Values) i?.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Live thumbnails of an app's windows, shown above its dock icon.</summary>
public class PreviewWindow : Form
{
    class Cell { public IntPtr Win, Thumb; public Rectangle Box, Close; public string Title; }
    readonly List<Cell> cells = new();
    float s = 1; int hot = -1; bool hotClose;

    public PreviewWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.FromArgb(30, 32, 42);
        DoubleBuffered = true;
        MouseMove += (_, e) => { int h = -1; bool c = false; for (int i = 0; i < cells.Count; i++) if (cells[i].Box.Contains(e.Location)) { h = i; c = cells[i].Close.Contains(e.Location); } if (h != hot || c != hotClose) { hot = h; hotClose = c; Invalidate(); } };
        MouseLeave += (_, _) => { hot = -1; Invalidate(); };
        MouseUp += OnClick;
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= (int)(WS_EX_TOOLWINDOW | WS_EX_TOPMOST); return cp; }
    }
    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int v = 2; DwmSetWindowAttribute(Handle, 33, ref v, 4);
        int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4);
    }

    public void ShowFor(List<IntPtr> windows, Point anchor, float scale)
    {
        Clear();
        s = scale;
        int n = Math.Min(windows.Count, 6);
        int cw = (int)(232 * s), ch = (int)(172 * s), padding = (int)(10 * s), titleH = (int)(26 * s);
        int w = padding + n * (cw + padding), h = ch + padding * 2;
        var scr = Screen.PrimaryScreen.Bounds;
        int x = Math.Clamp(anchor.X - w / 2, scr.Left + 6, scr.Right - w - 6);
        int y = anchor.Y - h;
        if (!IsHandleCreated) CreateHandle();
        Bounds = new Rectangle(x, y, w, h);
        for (int i = 0; i < n; i++)
        {
            var box = new Rectangle(padding + i * (cw + padding), padding, cw, ch);
            var cell = new Cell { Win = windows[i], Box = box, Title = TitleOf(windows[i]), Close = new Rectangle(box.Right - (int)(26 * s), box.Top + (int)(3 * s), (int)(22 * s), (int)(20 * s)) };
            if (DwmRegisterThumbnail(Handle, windows[i], out var th) == 0)
            {
                cell.Thumb = th;
                DwmQueryThumbnailSourceSize(th, out var src);
                var area = new Rectangle(box.X + (int)(6 * s), box.Y + titleH, box.Width - (int)(12 * s), box.Height - titleH - (int)(6 * s));
                double k = Math.Min(area.Width / (double)Math.Max(1, src.cx), area.Height / (double)Math.Max(1, src.cy));
                int tw = (int)(src.cx * k), tht = (int)(src.cy * k);
                var dest = new RECT { Left = area.X + (area.Width - tw) / 2, Top = area.Y + (area.Height - tht) / 2 };
                dest.Right = dest.Left + tw; dest.Bottom = dest.Top + tht;
                var props = new DWM_THUMBNAIL_PROPERTIES { dwFlags = 0x1 | 0x4 | 0x8 | 0x10, rcDestination = dest, opacity = 255, fVisible = true, fSourceClientAreaOnly = false };
                DwmUpdateThumbnailProperties(th, ref props);
            }
            cells.Add(cell);
        }
        hot = -1;
        Show();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Invalidate();
    }

    void Clear()
    {
        foreach (var c in cells) if (c.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(c.Thumb);
        cells.Clear();
    }

    public void HidePreview() { if (!Visible) return; Clear(); Hide(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var font = LayeredWindow.UiFont(12.5f * s);
        for (int i = 0; i < cells.Count; i++)
        {
            var c = cells[i];
            if (i == hot) using (var p = LayeredWindow.RoundRect(c.Box, 10 * s)) using (var b = new SolidBrush(Color.FromArgb(52, 56, 72))) g.FillPath(b, p);
            var tr = new RectangleF(c.Box.X + 8 * s, c.Box.Y + 4 * s, c.Box.Width - 40 * s, 20 * s);
            TextRenderer.DrawText(g, c.Title, font, Rectangle.Round(tr), Color.FromArgb(235, 238, 245), TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (i == hot)
            {
                if (hotClose) using (var p = LayeredWindow.RoundRect(c.Close, 5 * s)) using (var b = new SolidBrush(Color.FromArgb(220, 196, 43, 28))) g.FillPath(b, p);
                using var pen = new Pen(Color.White, 1.4f * s);
                float cx = c.Close.X + c.Close.Width / 2f, cy = c.Close.Y + c.Close.Height / 2f, k = 4 * s;
                g.DrawLine(pen, cx - k, cy - k, cx + k, cy + k); g.DrawLine(pen, cx - k, cy + k, cx + k, cy - k);
            }
        }
    }

    void OnClick(object sender, MouseEventArgs e)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            var c = cells[i];
            if (!c.Box.Contains(e.Location)) continue;
            if (e.Button == MouseButtons.Middle || c.Close.Contains(e.Location)) { PostMessage(c.Win, 0x0010, IntPtr.Zero, IntPtr.Zero); HidePreview(); return; }
            HidePreview();
            if (IsIconic(c.Win)) ShowWindow(c.Win, SW_RESTORE);
            ForceForeground(c.Win);
            return;
        }
    }

    protected override void Dispose(bool disposing) { if (disposing) Clear(); base.Dispose(disposing); }
}
