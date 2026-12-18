using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Frost;

/// <summary>The Frost menu, shared by the tray icon and the menu bar's snowflake.</summary>
public static class MenuBuilder
{
    class DarkColors : ProfessionalColorTable
    {
        static readonly Color Bg = Color.FromArgb(32, 34, 44), Hi = Color.FromArgb(62, 92, 160), Border = Color.FromArgb(70, 74, 90);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Hi;
        public override Color MenuItemSelected => Hi;
        public override Color MenuItemSelectedGradientBegin => Hi;
        public override Color MenuItemSelectedGradientEnd => Hi;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Color.FromArgb(50, 70, 120);
        public override Color CheckSelectedBackground => Color.FromArgb(70, 100, 170);
        public override Color CheckPressedBackground => Color.FromArgb(70, 100, 170);
    }

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = true; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(240, 242, 248) : Color.FromArgb(140, 146, 160);
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Color.FromArgb(220, 224, 235); base.OnRenderArrow(e); }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle; r.Inflate(-2, -2);
            using var b = new SolidBrush(Color.FromArgb(70, 100, 170)); e.Graphics.FillRectangle(b, r);
            using var p = new Pen(Color.White, 2);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(p, new[] { new Point(r.Left + 3, r.Top + r.Height / 2), new Point(r.Left + r.Width / 2 - 1, r.Bottom - 4), new Point(r.Right - 3, r.Top + 3) });
        }
    }

    public static ContextMenuStrip NewMenu()
    {
        var m = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = new Font("Segoe UI", 9.75f) };
        m.Closed += (_, _) => m.BeginInvoke(new Action(m.Dispose));
        return m;
    }

    static ToolStripMenuItem Check(string text, bool on, Action<bool> set)
    {
        var i = new ToolStripMenuItem(text) { Checked = on, CheckOnClick = true };
        i.Click += (_, _) => set(i.Checked);
        return i;
    }

    public static ContextMenuStrip BuildMainMenu()
    {
        var s = App.Settings;
        var m = NewMenu();
        var title = new ToolStripMenuItem("Stella UI") { Enabled = false, Font = new Font("Segoe UI", 9.75f, FontStyle.Bold) };
        m.Items.Add(title);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Open Stella Center", null, (_, _) => App.ToggleCenter());
        m.Items.Add("Ask Stella (Ctrl+Alt+S)", null, (_, _) => App.AskStella());
        m.Items.Add("All apps (Windows key)", null, (_, _) => App.ToggleDrawer());
        m.Items.Add("Music mode (Ctrl+Alt+M)", null, (_, _) => App.ShowMusicMode());

        ToolStripMenuItem Sub(string label)
        {
            var it = new ToolStripMenuItem(label);
            it.DropDown.Renderer = m.Renderer;
            ((ToolStripDropDownMenu)it.DropDown).ShowImageMargin = false;
            ((ToolStripDropDownMenu)it.DropDown).ShowCheckMargin = true;
            m.Items.Add(it);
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
        m.Items.Add(new ToolStripSeparator());

        m.Items.Add(Check("Notch at the top", s.Notch, v => { s.Notch = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Say hello when Stella UI starts", s.HelloOnStart, v => { s.HelloOnStart = v; App.Settings.Save(); }));
        m.Items.Add(Check("Desktop widgets", s.DesktopWidget, v => { s.DesktopWidget = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Windows key opens your apps", s.WinKeyOpensDrawer, v => { s.WinKeyOpensDrawer = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Hide the top bar while using an app", s.BarAutoHide, v => { s.BarAutoHide = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Menu bar", s.MenuBar, v => { s.MenuBar = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Dock", s.Dock, v => { s.Dock = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Hide the Windows taskbar", s.HideTaskbar, v => { s.HideTaskbar = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Open Stella Center from the top edge", s.CenterOnTopEdge, v => { s.CenterOnTopEdge = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Now-playing pill over full-screen apps", s.NowPlayingPill, v => { s.NowPlayingPill = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Hide the dock when a window covers it", s.DockAutoHide, v => { s.DockAutoHide = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Island in the middle of the top bar", s.Island, v => { s.Island = v; App.SettingsChanged(); }));
        m.Items.Add(Check("Dark mode for Windows and apps", DarkMode.IsDark(), v => { try { DarkMode.Set(v); } catch (Exception ex) { App.LogError(ex); } }));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(Check("Temperatures in °F", s.Fahrenheit, v => { s.Fahrenheit = v; App.SettingsChanged(); _ = App.Weather.RefreshAsync(); }));
        m.Items.Add("Set weather location…", null, (_, _) => App.AskLocation());
        m.Items.Add(Check("On/off button on the desktop", DesktopButton.Exists, v => { try { if (v) DesktopButton.Create(); else DesktopButton.Remove(); } catch (Exception ex) { App.LogError(ex); } }));
        m.Items.Add(Check("Start Stella UI with Windows", Startup.IsEnabled, v => Startup.Set(v)));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Windows Settings", null, (_, _) => Open("ms-settings:"));
        m.Items.Add("Task Manager", null, (_, _) => Open("taskmgr.exe"));
        m.Items.Add("Lock screen", null, (_, _) => Native.LockWorkStation());
        m.Items.Add(new ToolStripSeparator());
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
