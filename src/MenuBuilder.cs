using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Frost;

/// <summary>The Frost menu, shared by the tray icon and the menu bar's snowflake.</summary>
public static class MenuBuilder
{
    /// <summary>Colours taken from the live theme, so the menu matches the notch, dock and Center glass.</summary>
    class GlassColors : ProfessionalColorTable
    {
        internal static Color Bg { get { var p = Theme.Current.PanelColor; var bgc = Theme.Current.IsLight ? Color.FromArgb(250, 250, 253) : Color.FromArgb(18, 19, 26); return Look.Mix(bgc, Color.FromArgb(255, p.R, p.G, p.B), 0.55f); } }
        internal static Color Hi => Look.Mix(Bg, Theme.Current.AccentColor, Theme.Current.IsLight ? 0.22f : 0.38f);
        internal static Color Line => Look.Mix(Bg, Theme.Current.IsLight ? Color.Black : Color.White, 0.12f);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hi;
        public override Color MenuItemSelected => Hi;
        public override Color MenuItemSelectedGradientBegin => Hi;
        public override Color MenuItemSelectedGradientEnd => Hi;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Bg;
    }

    static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF r, float rad)
    {
        var gp = new System.Drawing.Drawing2D.GraphicsPath(); float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        gp.AddArc(r.X, r.Y, d, d, 180, 90); gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90); gp.CloseFigure(); return gp;
    }

    /// <summary>Glass-style menu: rounded highlight, switches instead of tick boxes, dots for "pick one" lists.</summary>
    class GlassRenderer : ToolStripProfessionalRenderer
    {
        public GlassRenderer() : base(new GlassColors()) { RoundedEdges = false; }
        static Color Ink => Theme.Current.TextColor;
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var b = new SolidBrush(GlassColors.Bg); e.Graphics.FillRectangle(b, e.AffectedBounds);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            // Windows 11 rounds the popup itself and draws its own hairline; on Windows 10 draw a soft line.
            if (Environment.OSVersion.Version.Build >= 22000) return;
            using var p = new Pen(GlassColors.Line); var r = e.AffectedBounds; r.Width--; r.Height--; e.Graphics.DrawRectangle(p, r);
        }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = new RectangleF(5, 1, e.Item.Width - 10, e.Item.Height - 2);
            using var gp = Round(r, 6); using var b = new SolidBrush(GlassColors.Hi); g.FillPath(b, gp);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2; using var p = new Pen(GlassColors.Line);
            e.Graphics.DrawLine(p, 14, y, e.Item.Width - 14, y);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var t = Ink; e.TextColor = e.Item.Enabled ? t : Color.FromArgb(150, t.R, t.G, t.B);
            if (e.Item is ToolStripMenuItem { CheckOnClick: true })
            {   // leave room on the right for the switch
                var r = e.TextRectangle; e.TextRectangle = new Rectangle(r.X, r.Y, Math.Max(10, r.Width), r.Height);
            }
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Color.FromArgb(170, Ink.R, Ink.G, Ink.B); base.OnRenderArrow(e); }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            if (e.Item is ToolStripMenuItem { CheckOnClick: true }) return; // switches are drawn in Paint
            var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var c = e.ImageRectangle; float d = 7;
            using var b = new SolidBrush(Theme.Current.AccentColor);
            g.FillEllipse(b, c.X + c.Width / 2f - d / 2, c.Y + c.Height / 2f - d / 2, d, d);
        }
    }

    /// <summary>Draws an on/off switch at the right end of a setting row.</summary>
    public static void SwitchPainter(object sender, PaintEventArgs e) => DrawSwitch(sender, e);
    static void DrawSwitch(object sender, PaintEventArgs e)
    {
        if (sender is not ToolStripMenuItem it) return;
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float h = 16, w = 28, x = it.Width - w - 14, y = (it.Height - h) / 2f;
        var on = it.Checked; var t = Theme.Current;
        var track = on ? t.AccentColor : t.Ink(t.IsLight ? 40 : 60);
        using (var gp = Round(new RectangleF(x, y, w, h), h / 2)) using (var b = new SolidBrush(track)) g.FillPath(b, gp);
        float k = h - 4, kx = on ? x + w - k - 2 : x + 2;
        using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, kx, y + 2, k, k);
    }

    static void Rounded(ToolStripDropDown d)
    {
        d.Opening += (_, _) => { try { int v = 2; Native.DwmSetWindowAttribute(d.Handle, 33, ref v, 4); } catch { } };
    }

    public static ContextMenuStrip NewMenu()
    {
        var m = new ContextMenuStrip { Renderer = new GlassRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = new Font("Segoe UI", 9.75f), Padding = new Padding(0, 6, 0, 6) };
        Rounded(m);
        m.Closed += (_, _) => m.BeginInvoke(new Action(m.Dispose));
        return m;
    }

    static ToolStripMenuItem Check(string text, bool on, Action<bool> set)
    {
        var i = new ToolStripMenuItem(text + "            ") { Checked = on, CheckOnClick = true };
        i.Paint += DrawSwitch;
        i.Click += (_, _) => set(i.Checked);
        return i;
    }

    public static ContextMenuStrip BuildMainMenu()
    {
        var s = App.Settings;
        var m = NewMenu();
        var title = new ToolStripMenuItem("Stella UI") { Enabled = false, Font = new Font("Segoe UI Semibold", 10.5f) };
        m.Items.Add(title);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Open Stella Center", null, (_, _) => App.ToggleCenter());
        m.Items.Add("Ask Stella (Ctrl+Alt+S)", null, (_, _) => App.AskStella());
        m.Items.Add("All apps (Windows key)", null, (_, _) => App.ToggleDrawer());
        m.Items.Add("Music mode (Ctrl+Alt+M)", null, (_, _) => App.ShowMusicMode());
        m.Items.Add("Widgets…", null, (_, _) => DeskWidgets.OpenLibrary());

        ToolStripMenuItem Sub(string label, ToolStripItemCollection? into = null)
        {
            var it = new ToolStripMenuItem(label);
            var dd = (ToolStripDropDownMenu)it.DropDown;
            dd.Renderer = m.Renderer; dd.ShowImageMargin = false; dd.ShowCheckMargin = true; dd.Padding = new Padding(0, 6, 0, 6);
            dd.Font = m.Font; Rounded(dd);
            (into ?? m.Items).Add(it);
            return it;
        }
        var wall = Sub("Wallpaper");
        foreach (var (key, label) in Wallpapers.All)
        {
            if (key == "off") wall.DropDownItems.Add(new ToolStripSeparator());
            var it = new ToolStripMenuItem(label) { Checked = s.Scene == key };
            it.Click += (_, _) => App.SetScene(key);
            wall.DropDownItems.Add(it);
        }
        var theme = Sub("Theme");
        foreach (var name in Theme.PresetNames)
        {
            var it = new ToolStripMenuItem(name == "Auto" ? "Auto (match wallpaper and Windows mode)" : name) { Checked = (s.ThemeName ?? "Auto") == name };
            it.Click += (_, _) => App.SetTheme(name);
            theme.DropDownItems.Add(it);
        }
        theme.DropDownItems.Add(new ToolStripSeparator());
        theme.DropDownItems.Add("Edit theme file…  (colours, sizes, layout)", null, (_, _) => Theme.OpenInEditor());
        theme.DropDownItems.Add(Check("Dark mode for Windows and apps", DarkMode.IsDark(), v => { try { DarkMode.Set(v); } catch (Exception ex) { App.LogError(ex); } }));
        m.Items.Add(new ToolStripSeparator());

        var top = Sub("Notch and top of screen");
        top.DropDownItems.Add(Check("Notch at the top", s.Notch, v => { s.Notch = v; App.SettingsChanged(); }));
        top.DropDownItems.Add(Check("Slide the notch away in browsers (so tabs show)", s.NotchAutoHide, v => { s.NotchAutoHide = v; App.SettingsChanged(); }));
        top.DropDownItems.Add(Check("Eyes on the notch (double-click)", s.NotchEyes, v => { s.NotchEyes = v; s.Save(); App.SettingsChanged(); }));
        top.DropDownItems.Add(Check("Say hello when Stella UI starts", s.HelloOnStart, v => { s.HelloOnStart = v; App.Settings.Save(); }));
        top.DropDownItems.Add(Check("Open Stella Center from the top edge", s.CenterOnTopEdge, v => { s.CenterOnTopEdge = v; App.SettingsChanged(); }));
        top.DropDownItems.Add(Check("Now-playing pill over full-screen apps", s.NowPlayingPill, v => { s.NowPlayingPill = v; App.SettingsChanged(); }));
        top.DropDownItems.Add(new ToolStripSeparator());
        top.DropDownItems.Add(Check("Old top bar (instead of the notch)", s.MenuBar, v => { s.MenuBar = v; App.SettingsChanged(); }));
        top.DropDownItems.Add(Check("Hide the top bar while using an app", s.BarAutoHide, v => { s.BarAutoHide = v; App.SettingsChanged(); }));
        top.DropDownItems.Add(Check("Island in the middle of the top bar", s.Island, v => { s.Island = v; App.SettingsChanged(); }));

        var dock = Sub("Dock and taskbar");
        dock.DropDownItems.Add(Check("Dock", s.Dock, v => { s.Dock = v; App.SettingsChanged(); }));
        dock.DropDownItems.Add(Check("Hide the dock when a window covers it", s.DockAutoHide, v => { s.DockAutoHide = v; App.SettingsChanged(); }));
        dock.DropDownItems.Add(Check("Hide the Windows taskbar", s.HideTaskbar, v => { s.HideTaskbar = v; App.SettingsChanged(); }));
        dock.DropDownItems.Add(Check("Windows key opens your apps", s.WinKeyOpensDrawer, v => { s.WinKeyOpensDrawer = v; App.SettingsChanged(); }));

        var desk = Sub("Desktop and weather");
        desk.DropDownItems.Add(Check("Desktop widgets", s.DesktopWidget, v => { s.DesktopWidget = v; App.SettingsChanged(); }));
        desk.DropDownItems.Add("Widget library…  (add, remove, resize)", null, (_, _) => DeskWidgets.OpenLibrary());
        desk.DropDownItems.Add(Check("On/off button on the desktop", DesktopButton.Exists, v => { try { if (v) DesktopButton.Create(); else DesktopButton.Remove(); } catch (Exception ex) { App.LogError(ex); } }));
        desk.DropDownItems.Add(Check("Start Stella UI with Windows", Startup.IsEnabled, v => Startup.Set(v)));
        desk.DropDownItems.Add(new ToolStripSeparator());
        desk.DropDownItems.Add(Check("Temperatures in °F", s.Fahrenheit, v => { s.Fahrenheit = v; App.SettingsChanged(); _ = App.Weather.RefreshAsync(); }));
        desk.DropDownItems.Add("Set weather location…", null, (_, _) => App.AskLocation());

        var win = Sub("Windows");
        win.DropDownItems.Add(Check("Mac-style window buttons", s.MacButtons, v => { s.MacButtons = v; App.SettingsChanged(); }));
        win.DropDownItems.Add(Check("Window animations (open, close, minimise)", s.WindowEffects, v => { s.WindowEffects = v; App.SettingsChanged(); }));
        win.DropDownItems.Add(Check("Stella notifications (pop out of the notch)", s.CoolNotifications, v => { s.CoolNotifications = v; App.SettingsChanged(); }));
        win.DropDownItems.Add(new ToolStripSeparator());
        win.DropDownItems.Add("Windows Settings", null, (_, _) => Open("ms-settings:"));
        win.DropDownItems.Add("Task Manager", null, (_, _) => Open("taskmgr.exe"));
        win.DropDownItems.Add("Lock screen", null, (_, _) => Native.LockWorkStation());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add($"Check for updates  (you have {Updater.CurrentText})", null, (_, _) => _ = Updater.InstallAsync());
        m.Items.Add("Turn off Stella UI", null, (_, _) => App.Quit());
        return m;
    }

    public static ContextMenuStrip BuildWeatherMenu()
    {
        var m = NewMenu();
        var w = App.Weather.Current;
        if (w == null) m.Items.Add(App.Weather.LastError ?? "Getting the weather…").Enabled = false;
        else
        {
            string u = w.unit == "F" ? "°F" : "°C";
            m.Items.Add($"{w.city}").Enabled = false;
            m.Items.Add($"{w.Description}, {WeatherInfo.R(w.temp)}{u}").Enabled = false;
            m.Items.Add($"Feels like {WeatherInfo.R(w.feels)}{u}").Enabled = false;
            if (w.hi != null) m.Items.Add($"High {WeatherInfo.R(w.hi.Value)}°  ·  Low {WeatherInfo.R(w.lo ?? 0)}°").Enabled = false;
            m.Items.Add($"Humidity {w.humidity}%  ·  Wind {WeatherInfo.R(w.wind)} km/h").Enabled = false;
        }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Refresh now", null, async (_, _) => await App.Weather.RefreshAsync());
        m.Items.Add("Set weather location…", null, (_, _) => App.AskLocation());
        m.Items.Add("Weather data by Open-Meteo.com", null, (_, _) => Open("https://open-meteo.com/"));
        return m;
    }

    static void Open(string what) { try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); } catch { } }
}
