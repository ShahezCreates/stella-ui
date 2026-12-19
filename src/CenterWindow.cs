using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>Stella Center: a glass panel under the top bar with tabs (Home, AI, Clock, Settings, Volume, Browser, Claude).
/// Drawn natively with one-colour line icons. It only redraws while open: once a second, or when you touch it.</summary>
public class CenterWindow : LayeredWindow
{
    internal static readonly (string key, string label, string icon)[] Tabs =
    {
        ("home", "Home", Icons.Home), ("ai", "AI", Icons.Star), ("clock", "Clock", Icons.Clock), ("settings", "Settings", Icons.Gear),
        ("volume", "Volume", Icons.Speaker), ("apps", "Apps", Icons.Grid), ("browser", "Browser", Icons.Globe), ("claude", "Claude", Icons.Chat),
    };

    readonly Timer stateTimer = new() { Interval = 1000 };
    readonly Timer anim = new() { Interval = 15 };
    readonly StatsSampler stats = new();
    readonly List<(RectangleF r, Action a)> hits = new();
    readonly List<(RectangleF r, Action<float> set)> sliders = new();
    int dragSlider = -1, hotHit = -1;
    Bitmap glass, art; string artFor;
    float s = 1; int targetY; DateTime animStart, lastHidden, shownAt;
    bool closing, animIn;
    PointF mouse = new(-1, -1);
    string tab = "home";
    readonly Dictionary<string, string> input = new() { ["ai"] = "", ["browser"] = "", ["claude"] = "", ["wifi"] = "" };
    // Wi-Fi and Bluetooth lists
    List<WifiNetworks.Net> nets; List<BluetoothDevices.Dev> btDevs; bool listLoading; string listMsg; int listScroll;
    WifiNetworks.Net pwFor; string busyName;
    List<RunningApps.App> running; DateTime runningAt; string confirmKey; DateTime confirmAt; bool runningLoading;

    bool? wifiOn, btOn, micMuted, airplane, night, saver; string netName; DateTime radiosAt;
    (float level, bool muted)? speaker; int? brightness; float? micLevel;
    List<AppVolumes.Entry> appVols = new();
    readonly double[] cpuHist = new double[40];

    // Ask Stella, in the AI tab
    string aiQ = "", aiAnswer = "", aiState = ""; int aiId; bool? stellaOnline;

    public bool IsOpen => Visible;

    public CenterWindow()
    {
        Text = "Stella Center";
        stateTimer.Tick += async (_, _) => await RefreshState(false);
        anim.Tick += (_, _) => Animate();
        MouseDown += OnDown;
        MouseMove += (_, e) => { mouse = e.Location; if (dragSlider >= 0) Drag(e.X); else if (HitIndex(e.Location) != hotHit) { hotHit = HitIndex(e.Location); Render(); } };
        MouseUp += OnUp;
        MouseLeave += (_, _) => { mouse = new PointF(-1, -1); hotHit = -1; Render(); };
        MouseWheel += (_, e) => { if (tab == "home" || tab == "volume") Nudge(e.Delta); else if (tab is "wifi" or "bt" or "apps") { listScroll = Math.Max(0, listScroll + (e.Delta > 0 ? -1 : 1)); Render(); } };
        KeyPreview = true;
        KeyDown += OnKeyDown;
        KeyPress += OnKeyPress;
        Deactivate += (_, _) =>
        {
            if (!Visible || closing) return;
            // right after opening, focus can bounce for a moment; don't treat that as "clicked away"
            if ((DateTime.Now - shownAt).TotalMilliseconds < 700) { BeginInvoke(new Action(() => { if (Visible) { ForceForeground(Handle); } })); return; }
            HidePanel();
        };
        App.Media.Changed += () => { if (Visible) Render(); };
        Theme.Changed += () => { if (Visible) Render(); };
        Clocks.TimerDone += () => { if (Visible) Render(); };
    }

    protected override bool ShowWithoutActivation => false;

    /// <summary>Open on a tab, or switch to it if already open.</summary>
    public async void OpenAt(string view)
    {
        if (Visible) { if (Tabs.Any(t => t.key == view)) { Switch(view); Render(); } return; }
        await ShowPanel(view);
    }

    public async void Toggle(string view = "home")
    {
        if (Visible) { HidePanel(); return; }
        if ((DateTime.Now - lastHidden).TotalMilliseconds < 300) return;   // the click that closed it
        await ShowPanel(view);
    }

    public async Task ShowPanel(string view = "home")
    {
        if (Visible) return;
        tab = Tabs.Any(t => t.key == view) ? view : "home";
        var scr = Screen.PrimaryScreen.Bounds;
        s = DpiScaleAt(new Point(scr.Left + scr.Width / 2, scr.Top + 10));
        int w = (int)(780 * s), h = (int)(510 * s);
        int top = scr.Top + (App.Settings.MenuBar ? (int)(Theme.Current.BarHeight * s) : App.Settings.Notch ? (int)(30 * s) : 0) + (int)(8 * s);
        int left = scr.Left + (scr.Width - w) / 2;
        glass?.Dispose(); glass = CaptureBlurred(new Rectangle(left, top, w, h));
        if (!IsHandleCreated) CreateHandle();
        targetY = top;
        Bounds = new Rectangle(left, Theme.Current.Animations ? top - (int)(12 * s) : top, w, h);
        closing = false;
        stats.Sample(); GpuSampler.Sample();
        // show straight away with what we know; the slower readings (radios, brightness) fill in a moment later
        shownAt = DateTime.Now;
        Render();
        Show();
        ForceForeground(Handle);
        Activate();
        if (Theme.Current.Animations) { animIn = true; animStart = DateTime.Now; anim.Start(); }
        stateTimer.Start();
        OnTabShown();
        await RefreshState(true);
    }

    public void HidePanel()
    {
        if (!Visible || closing) return;
        closing = true;
        stateTimer.Stop();
        if (Theme.Current.Animations) { animIn = false; animStart = DateTime.Now; anim.Start(); }
        else Finish();
    }

    void Finish() { Hide(); closing = false; lastHidden = DateTime.Now; glass?.Dispose(); glass = null; }

    void Animate()
    {
        double t = Math.Min(1, (DateTime.Now - animStart).TotalMilliseconds / 150.0);
        double e = 1 - Math.Pow(1 - t, 3);
        int dy = (int)(12 * s);
        Top = animIn ? targetY - (int)(dy * (1 - e)) : targetY - (int)(dy * e);
        Render();
        if (t >= 1) { anim.Stop(); if (!animIn) Finish(); }
    }

    /// <summary>A soft copy of what's behind the panel: shrink it a lot, then stretch it back. Cheap frosted glass.</summary>
    public static Bitmap CaptureBlurred(Rectangle r, int factor = 14)
    {
        try
        {
            using var full = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(full)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            using var tiny = new Bitmap(Math.Max(1, r.Width / factor), Math.Max(1, r.Height / factor));
            using (var g = Graphics.FromImage(tiny)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(full, 0, 0, tiny.Width, tiny.Height); }
            var outBmp = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(outBmp)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.Half; g.DrawImage(tiny, new Rectangle(0, 0, r.Width, r.Height)); }
            return outBmp;
        }
        catch { return null; }
    }

    async Task RefreshState(bool first)
    {
        // the stopwatch ticks smoothly only while you look at it
        stateTimer.Interval = tab == "clock" && Clocks.StopwatchRunning ? 100 : 1000;
        if (stateTimer.Interval == 100 && !first) { Render(); if (DateTime.Now.Millisecond > 100) return; }
        if (!first) stats.Sample();
        if (tab == "home") GpuSampler.Sample();
        Array.Copy(cpuHist, 1, cpuHist, 0, cpuHist.Length - 1); cpuHist[^1] = stats.Cpu;
        speaker = AudioControl.Speaker();
        micMuted = AudioControl.MicMuted();
        micLevel = AudioControl.MicLevel();
        if (tab == "volume") appVols = AppVolumes.List();
        if (tab == "apps" && (DateTime.Now - runningAt).TotalSeconds > 2) LoadRunning();
        if (first || (DateTime.Now - radiosAt).TotalSeconds > 4)
        {
            radiosAt = DateTime.Now;
            night = Switches.NightLight(); saver = Switches.BatterySaver();
            brightness = await Task.Run(() => Brightness.Get());
            try { (wifiOn, btOn) = await Radios.StatesAsync(); airplane = await Switches.AirplaneAsync(); netName = await Task.Run(() => Radios.WifiName()); } catch { }
        }
        if (Visible) Render();
    }

    void OnTabShown()
    {
        if (tab == "ai" && stellaOnline != true) _ = CheckStella();
        if (tab == "volume") { appVols = AppVolumes.List(); }
        if (tab == "wifi") { listScroll = 0; pwFor = null; input["wifi"] = ""; LoadWifi(true); }
        if (tab == "bt") { listScroll = 0; LoadBt(); }
        if (tab == "apps") { listScroll = 0; LoadRunning(); }
        stateTimer.Interval = tab == "clock" && Clocks.StopwatchRunning ? 100 : 1000;
        Render();
    }

    async Task CheckStella() { try { stellaOnline = await StellaClient.IsRunningAsync(); } catch { stellaOnline = false; } if (Visible) Render(); }

    // ---------------- input ----------------
    int HitIndex(PointF p) { for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].r.Contains(p)) return i; return -1; }

    void OnDown(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        for (int i = 0; i < sliders.Count; i++) if (sliders[i].r.Contains(e.Location)) { dragSlider = i; Drag(e.X); return; }
    }

    void Drag(int x)
    {
        if (dragSlider < 0 || dragSlider >= sliders.Count) return;
        var (r, set) = sliders[dragSlider];
        float v = Math.Clamp((x - r.X - 8 * s) / (r.Width - 16 * s), 0, 1);
        set(v);
        Render();
    }

    void Nudge(int delta)
    {
        if (speaker == null) return;
        float v = Math.Clamp(speaker.Value.level + (delta > 0 ? 0.04f : -0.04f), 0, 1);
        AudioControl.SetSpeaker(v); speaker = (v, false); Render();
    }

    void OnUp(object sender, MouseEventArgs e)
    {
        if (dragSlider >= 0) { dragSlider = -1; return; }
        if (e.Button != MouseButtons.Left) return;
        int i = HitIndex(e.Location);
        if (i >= 0) hits[i].a();
    }

    bool Typing => input.ContainsKey(tab) && (tab != "wifi" || pwFor != null);

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { e.Handled = true; if (Typing && input[tab].Length > 0) { input[tab] = ""; Render(); } else HidePanel(); return; }
        if (!Typing) return;
        if (e.Control && e.KeyCode == Keys.V)
        {
            try { if (Clipboard.ContainsText()) { input[tab] += Clipboard.GetText().Replace("\r", " ").Replace("\n", " "); Render(); } } catch { }
            e.Handled = e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; Submit(); }
    }

    void OnKeyPress(object sender, KeyPressEventArgs e)
    {
        if (!Typing) return;
        if (e.KeyChar == '\b') { if (input[tab].Length > 0) input[tab] = input[tab][..^1]; }
        else if (!char.IsControl(e.KeyChar)) input[tab] += e.KeyChar;
        else return;
        e.Handled = true;
        Render();
    }

    void Switch(string key) { tab = key; hotHit = -1; OnTabShown(); }

    void Submit()
    {
        string q = input[tab].Trim();
        if (q.Length == 0) return;
        switch (tab)
        {
            case "ai": AskStella(q); break;
            case "browser":
                bool url = !q.Contains(' ') && q.Contains('.');
                Open(url ? (q.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? q : "https://" + q) : "https://www.google.com/search?q=" + Uri.EscapeDataString(q));
                input[tab] = "";
                break;
            case "claude": Open("https://claude.ai/new?q=" + Uri.EscapeDataString(q)); input[tab] = ""; break;
            case "wifi": if (pwFor != null) { var n = pwFor; string pw = input["wifi"]; input["wifi"] = ""; pwFor = null; JoinWifi(n, pw); } break;
        }
    }

    async void AskStella(string q)
    {
        int id = ++aiId;
        aiQ = q; aiAnswer = ""; aiState = "thinking"; input["ai"] = ""; Render();
        try
        {
            var w = App.Weather.Current; var m = App.Media.Current;
            string context = $"Asked from Stella Center on the user's Windows desktop. Time: {DateTime.Now:dddd d MMMM yyyy, h:mm tt}."
                + (w != null ? $" Weather: {WeatherInfo.R(w.temp)}° {w.Description}." : "")
                + (m != null ? $" Now playing: {m.title}{(string.IsNullOrEmpty(m.artist) ? "" : " by " + m.artist)}." : "");
            if (q.Contains("copied", StringComparison.OrdinalIgnoreCase) || q.Contains("clipboard", StringComparison.OrdinalIgnoreCase))
                try { if (Clipboard.ContainsText()) context += " Clipboard text: " + Clipboard.GetText()[..Math.Min(4000, Clipboard.GetText().Length)]; } catch { }
            string answer = await StellaClient.AskAsync(q, context);
            if (id != aiId) return;
            if (answer == null) { aiState = "offline"; stellaOnline = false; }
            else { aiState = "answer"; aiAnswer = answer; stellaOnline = true; if (App.Settings.StellaSpeaks) _ = StellaClient.SpeakAsync(answer); }
        }
        catch (Exception ex) { if (id == aiId) { aiState = "error"; aiAnswer = ex.Message; } }
        if (Visible) Render();
    }

    async void ToggleRadio(Windows.Devices.Radios.RadioKind kind, string settingsPage)
    {
        bool ok = false;
        try { ok = await Radios.ToggleAsync(kind); } catch { }
        if (!ok) Open(settingsPage);
        radiosAt = DateTime.MinValue; await RefreshState(false);
    }

    async void ToggleAirplane()
    {
        bool ok = await Switches.SetAirplaneAsync(airplane != true);
        if (!ok) Open("ms-settings:network-airplanemode");
        radiosAt = DateTime.MinValue; await RefreshState(false);
    }

    void Open(string target)
    {
        HidePanel();
        Switches.Open(target);
    }

    // ---------------- drawing ----------------
    void Render()
    {
        if (!IsHandleCreated) return;
        var t = Theme.Current;
        int W = Width, H = Height;
        hits.Clear(); sliders.Clear();
        using var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            var panel = new RectangleF(0.5f, 0.5f, W - 1, H - 1);
            float rad = t.Corner * s;
            using (var path = RoundRect(panel, rad))
            {
                if (glass != null) { var st = g.Save(); g.SetClip(path); g.DrawImage(glass, 0, 0); g.Restore(st); }
                var pc = t.PanelColor;
                using (var b = new SolidBrush(Color.FromArgb(glass != null ? Math.Min((int)pc.A, t.IsLight ? 200 : 196) : 245, pc))) g.FillPath(b, path);
                using (var glow = new LinearGradientBrush(new RectangleF(0, 0, W, H), Color.FromArgb(28, t.AccentColor), Color.FromArgb(0, t.AccentColor), LinearGradientMode.ForwardDiagonal)) g.FillPath(glow, path);
                using (var pen = new Pen(t.Ink(40), 1)) g.DrawPath(pen, path);
            }

            float pad = 14 * s;
            DrawTabs(g, new RectangleF(pad, pad, W - pad * 2, 34 * s));
            var body = new RectangleF(pad, pad + 34 * s + 12 * s, W - pad * 2, H - pad * 2 - 46 * s);
            switch (tab)
            {
                case "home": DrawHome(g, body); break;
                case "ai": DrawAi(g, body); break;
                case "clock": DrawClockTab(g, body); break;
                case "settings": DrawSettings(g, body); break;
                case "volume": DrawVolume(g, body); break;
                case "browser": DrawBrowser(g, body); break;
                case "claude": DrawClaude(g, body); break;
                case "wifi": DrawWifi(g, body); break;
                case "bt": DrawBt(g, body); break;
                case "apps": DrawApps(g, body); break;
            }
        }
        SetBitmap(bmp, Location);
    }

    void DrawTabs(Graphics g, RectangleF r)
    {
        var t = Theme.Current;
        using var f = t.MakeFont(12.5f * s, FontStyle.Bold);
        float x = r.X;
        foreach (var (key, label, icon) in Tabs)
        {
            var sz = g.MeasureString(label, f);
            var pr = new RectangleF(x, r.Y, sz.Width + 44 * s, r.Height);
            bool on = key == tab, hot = !on && pr.Contains(mouse);
            using (var p = RoundRect(pr, r.Height / 2))
            {
                if (on) using (var b = new SolidBrush(t.AccentColor)) g.FillPath(b, p);
                else if (hot) using (var b = new SolidBrush(t.Ink(22))) g.FillPath(b, p);
            }
            var fg = on ? Color.White : Color.FromArgb(210, t.TextColor);
            Icons.Draw(g, icon, new RectangleF(pr.X + 12 * s, pr.Y + r.Height / 2 - 8 * s, 16 * s, 16 * s), fg);
            using (var b = new SolidBrush(fg)) g.DrawString(label, f, b, pr.X + 32 * s, pr.Y + (r.Height - sz.Height) / 2);
            string k = key;
            hits.Add((pr, () => Switch(k)));
            x = pr.Right + 6 * s;
        }
    }

    // ---------------- shared pieces ----------------
    void Card(Graphics g, RectangleF r, bool hot = false, bool on = false)
    {
        var t = Theme.Current;
        using var p = RoundRect(r, Math.Max(6, t.Corner - 4) * s);
        Color c = on ? Color.FromArgb(hot ? 245 : 225, t.AccentColor) : t.Ink(hot ? (t.IsLight ? 22 : 34) : (t.IsLight ? 12 : 20));
        using (var b = new SolidBrush(c)) g.FillPath(b, p);
        using var pen = new Pen(hot ? t.Ink(70) : t.Ink(on ? 0 : 22), 1); g.DrawPath(pen, p);
    }

    bool Hot(RectangleF r) => r.Contains(mouse);

    static readonly StringFormat NoWrap = new() { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    static readonly StringFormat Center = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

    void Txt(Graphics g, string text, float px, RectangleF r, int alpha = 255, bool bold = false, StringFormat fmt = null, Color? col = null)
    {
        var t = Theme.Current;
        using var f = t.MakeFont(px * s, bold ? FontStyle.Bold : FontStyle.Regular);
        using var b = new SolidBrush(Color.FromArgb(alpha, col ?? t.TextColor));
        g.DrawString(text, f, b, r, fmt ?? NoWrap);
    }

    /// <summary>A square tile: one-colour icon over a short label. Lit in the accent colour when on.</summary>
    void IconTile(Graphics g, RectangleF r, string icon, string label, bool on, Action click, string sub = null)
    {
        var t = Theme.Current;
        bool hot = Hot(r);
        Card(g, r, hot, on);
        var fg = on ? Color.White : t.TextColor;
        float isz = 20 * s;
        float iy = r.Y + (sub == null ? r.Height * 0.22f : r.Height * 0.16f);
        Icons.Draw(g, icon, new RectangleF(r.X + (r.Width - isz) / 2, iy, isz, isz), fg);
        Txt(g, label, 11.5f, new RectangleF(r.X + 4 * s, iy + isz + 5 * s, r.Width - 8 * s, 16 * s), 235, false, Center, fg);
        if (sub != null) Txt(g, sub, 10f, new RectangleF(r.X + 4 * s, iy + isz + 20 * s, r.Width - 8 * s, 14 * s), 165, false, Center, fg);
        hits.Add((r, click));
    }

    /// <summary>A wide row button: icon, label, optional detail on the right.</summary>
    void RowButton(Graphics g, RectangleF r, string icon, string label, Action click, string detail = null)
    {
        var t = Theme.Current;
        Card(g, r, Hot(r));
        Icons.Draw(g, icon, new RectangleF(r.X + 12 * s, r.Y + r.Height / 2 - 9 * s, 18 * s, 18 * s), t.TextColor);
        Txt(g, label, 12.5f, new RectangleF(r.X + 40 * s, r.Y, r.Width - 48 * s, r.Height), 240, true, new StringFormat(NoWrap) { LineAlignment = StringAlignment.Center });
        if (detail != null) Txt(g, detail, 11.5f, new RectangleF(r.X, r.Y, r.Width - 12 * s, r.Height), 150, false, new StringFormat(NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center });
        hits.Add((r, click));
    }

    void Chip(Graphics g, ref float x, float y, string label, bool on, Action click)
    {
        var t = Theme.Current;
        using var f = t.MakeFont(12 * s);
        var sz = g.MeasureString(label, f);
        var r = new RectangleF(x, y, sz.Width + 22 * s, 28 * s);
        using (var p = RoundRect(r, 14 * s))
        {
            using (var b = new SolidBrush(on ? t.AccentColor : t.Ink(Hot(r) ? 30 : 16))) g.FillPath(b, p);
            if (!on) using (var pen = new Pen(t.Ink(28), 1)) g.DrawPath(pen, p);
        }
        using (var b = new SolidBrush(on ? Color.White : t.TextColor)) g.DrawString(label, f, b, r.X + 11 * s, r.Y + (r.Height - sz.Height) / 2);
        hits.Add((r, click));
        x = r.Right + 6 * s;
    }

    RectangleF Slider(Graphics g, RectangleF row, string icon, float value, bool enabled, Action iconClick, Action<float> set)
    {
        var t = Theme.Current;
        var ic = new RectangleF(row.X, row.Y + row.Height / 2 - 9 * s, 18 * s, 18 * s);
        Icons.Draw(g, icon, ic, Color.FromArgb(enabled ? 230 : 90, t.TextColor));
        if (iconClick != null) hits.Add((RectangleF.Inflate(ic, 6 * s, 6 * s), iconClick));
        float x = ic.Right + 12 * s, w = row.Right - x;
        var track = new RectangleF(x, row.Y + row.Height / 2 - 3.5f * s, w, 7 * s);
        using (var p = RoundRect(track, 3.5f * s)) using (var b = new SolidBrush(t.Ink(t.IsLight ? 30 : 40))) g.FillPath(b, p);
        if (enabled)
        {
            var fill = new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * value), track.Height);
            using (var p = RoundRect(fill, 3.5f * s)) using (var b = new SolidBrush(t.AccentColor)) g.FillPath(b, p);
            float kx = track.X + track.Width * value;
            using var kb = new SolidBrush(Color.White);
            using var kp = new Pen(Color.FromArgb(40, 0, 0, 0), 1);
            g.FillEllipse(kb, kx - 7.5f * s, track.Y + track.Height / 2 - 7.5f * s, 15 * s, 15 * s);
            g.DrawEllipse(kp, kx - 7.5f * s, track.Y + track.Height / 2 - 7.5f * s, 15 * s, 15 * s);
            var hit = new RectangleF(track.X - 8 * s, row.Y, track.Width + 16 * s, row.Height);
            if (set != null) sliders.Add((hit, set));
            return hit;
        }
        return RectangleF.Empty;
    }

    void InputBox(Graphics g, RectangleF r, string placeholder, string key)
    {
        var t = Theme.Current;
        using (var p = RoundRect(r, r.Height / 2))
        {
            using (var b = new SolidBrush(t.Ink(t.IsLight ? 14 : 24))) g.FillPath(b, p);
            using var pen = new Pen(Color.FromArgb(150, t.AccentColor), 1.4f * s); g.DrawPath(pen, p);
        }
        Icons.Draw(g, key == "ai" ? Icons.Star : key == "claude" ? Icons.Chat : key == "wifi" ? Icons.Lock : Icons.Search, new RectangleF(r.X + 14 * s, r.Y + r.Height / 2 - 9 * s, 18 * s, 18 * s), Color.FromArgb(200, t.TextColor));
        string v = key == "wifi" ? new string('•', input[key].Length) : input[key];
        var tr = new RectangleF(r.X + 42 * s, r.Y, r.Width - 92 * s, r.Height);
        var fmt = new StringFormat(NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.None };
        if (v.Length == 0) Txt(g, placeholder, 14, tr, 120, false, fmt);
        else
        {
            using var f = t.MakeFont(14 * s);
            string shownText = v;
            while (shownText.Length > 1 && g.MeasureString(shownText, f).Width > tr.Width - 6 * s) shownText = shownText[1..];   // keep the end in view
            Txt(g, shownText, 14, tr, 255, false, fmt);
            float cw = g.MeasureString(shownText, f).Width;
            using var cp = new Pen(t.AccentColor, 1.6f * s);
            g.DrawLine(cp, tr.X + cw - 2 * s, r.Y + r.Height * 0.28f, tr.X + cw - 2 * s, r.Bottom - r.Height * 0.28f);
        }
        var send = new RectangleF(r.Right - 42 * s, r.Y + 5 * s, 36 * s, r.Height - 10 * s);
        using (var p = RoundRect(send, send.Height / 2)) using (var b = new SolidBrush(v.Length > 0 ? t.AccentColor : t.Ink(20))) g.FillPath(b, p);
        Icons.Draw(g, Icons.Send, new RectangleF(send.X + send.Width / 2 - 8 * s, send.Y + send.Height / 2 - 8 * s, 16 * s, 16 * s), v.Length > 0 ? Color.White : Color.FromArgb(140, t.TextColor));
        hits.Add((send, Submit));
    }

    void Heading(Graphics g, string text, float x, float y, float w) => Txt(g, text.ToUpperInvariant(), 10.5f, new RectangleF(x + 2 * s, y, w, 16 * s), 140, true);

    // ---------------- Home ----------------
    void DrawHome(Graphics g, RectangleF r)
    {
        float gap = 10 * s;
        float leftW = r.Width * 0.6f;
        DrawMedia(g, new RectangleF(r.X, r.Y, leftW, 112 * s));
        DrawClockCard(g, new RectangleF(r.X + leftW + gap, r.Y, r.Width - leftW - gap, 112 * s));

        float ty = r.Y + 112 * s + gap, th = 66 * s, tw = (r.Width - gap * 6) / 7;
        bool dark = DarkMode.IsDark();
        var tiles = new (string icon, string label, bool on, Action a, string sub)[]
        {
            (Icons.Wifi, "Wi-Fi", wifiOn == true, () => ToggleRadio(Windows.Devices.Radios.RadioKind.WiFi, "ms-settings:network-wifi"), wifiOn == true ? (netName ?? "On") : "Off"),
            (Icons.Bluetooth, "Bluetooth", btOn == true, () => ToggleRadio(Windows.Devices.Radios.RadioKind.Bluetooth, "ms-settings:bluetooth"), btOn == true ? "On" : "Off"),
            (Icons.Plane, "Airplane", airplane == true, ToggleAirplane, airplane == true ? "On" : "Off"),
            (Icons.Mic, "Microphone", micMuted == false, () => { AudioControl.ToggleMic(); micMuted = AudioControl.MicMuted(); Render(); }, micMuted == null ? "None" : micMuted.Value ? "Muted" : "On"),
            (speaker?.muted == true ? Icons.Mute : Icons.Speaker, "Sound", speaker?.muted == false, () => { AudioControl.ToggleSpeakerMute(); speaker = AudioControl.Speaker(); Render(); }, speaker?.muted == true ? "Muted" : "On"),
            (Icons.Moon, "Dark mode", dark, () => { try { DarkMode.Set(!DarkMode.IsDark()); } catch { } Render(); }, dark ? "On" : "Off"),
            (Icons.Night, "Night light", night == true, () => { if (!Switches.ToggleNightLight()) Open("ms-settings:nightlight"); else { night = Switches.NightLight(); Render(); } }, night == null ? "Settings" : night.Value ? "On" : "Off"),
            (Icons.Bell, "Focus", false, () => Open("ms-settings:notifications"), "Settings"),
            (Icons.Leaf, "Saver", saver == true, () => Open("ms-settings:batterysaver"), saver == true ? "On" : "Off"),
            (Icons.Hotspot, "Hotspot", false, () => Open("ms-settings:network-mobilehotspot"), "Settings"),
            (Icons.Pin, "Location", false, () => Open("ms-settings:privacy-location"), "Settings"),
            (Icons.Cast, "Cast", false, () => { HidePanel(); Switches.WinShortcut(0x4B); }, "Win+K"),
            (Icons.Snip, "Screenshot", false, () => { HidePanel(); Task.Delay(250).ContinueWith(_ => Switches.Open("ms-screenclip:")); }, "Snip"),
            (Icons.Lock, "Lock", false, () => { HidePanel(); LockWorkStation(); }, "Now"),
        };
        for (int i = 0; i < tiles.Length; i++)
        {
            var (icon, label, on, a, sub) = tiles[i];
            IconTile(g, new RectangleF(r.X + (tw + gap) * (i % 7), ty + (th + gap) * (i / 7), tw, th), icon, label, on, a, sub);
        }
        // the little arrow on Wi-Fi and Bluetooth opens their lists right here
        for (int i = 0; i < 2; i++)
        {
            var tr = new RectangleF(r.X + (tw + gap) * i, ty, tw, th);
            var cr = new RectangleF(tr.Right - 24 * s, tr.Y + 4 * s, 20 * s, 20 * s);
            bool lit = i == 0 ? wifiOn == true : btOn == true;
            var fg = lit ? Color.White : Theme.Current.TextColor;
            using (var b = new SolidBrush(Color.FromArgb(Hot(cr) ? 70 : 34, fg))) g.FillEllipse(b, cr);
            using (var p = new Pen(fg, 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLines(p, new[] { new PointF(cr.X + 8.5f * s, cr.Y + 6 * s), new PointF(cr.X + 12.5f * s, cr.Y + 10 * s), new PointF(cr.X + 8.5f * s, cr.Y + 14 * s) });
            string k = i == 0 ? "wifi" : "bt";
            hits.Add((RectangleF.Inflate(cr, 3 * s, 3 * s), () => Switch(k)));
        }

        float sy = ty + (th + gap) * 2;
        var sl = new RectangleF(r.X, sy, leftW, r.Bottom - sy);
        Card(g, sl);
        float rowH = sl.Height / 2;
        Slider(g, new RectangleF(sl.X + 14 * s, sl.Y, sl.Width - 28 * s, rowH), speaker?.muted == true ? Icons.Mute : Icons.Speaker,
            speaker == null ? 0 : speaker.Value.level, speaker != null, () => { AudioControl.ToggleSpeakerMute(); speaker = AudioControl.Speaker(); Render(); },
            v => { AudioControl.SetSpeaker(v); speaker = (v, false); });
        Slider(g, new RectangleF(sl.X + 14 * s, sl.Y + rowH, sl.Width - 28 * s, rowH), Icons.Sun,
            (brightness ?? 0) / 100f, brightness != null, null, v => { brightness = (int)(v * 100); int b = brightness.Value; _ = Task.Run(() => Brightness.Set(b)); });

        DrawStats(g, new RectangleF(r.X + leftW + gap, sy, r.Width - leftW - gap, r.Bottom - sy));
    }

    void DrawMedia(Graphics g, RectangleF r)
    {
        var t = Theme.Current; var m = App.Media.Current;
        Card(g, r);
        float a = r.Height - 24 * s;
        var ar = new RectangleF(r.X + 12 * s, r.Y + 12 * s, a, a);
        if (m != null && artFor != m.art)
        {
            artFor = m.art; art?.Dispose(); art = null;
            try { if (m.art != null) art = new Bitmap(new MemoryStream(Convert.FromBase64String(m.art[(m.art.IndexOf(',') + 1)..]))); } catch { }
        }
        using (var clip = RoundRect(ar, 10 * s))
        {
            if (m != null && art != null) { var st = g.Save(); g.SetClip(clip); g.DrawImage(art, ar); g.Restore(st); }
            else
            {
                using (var b = new SolidBrush(t.Ink(t.IsLight ? 16 : 26))) g.FillPath(b, clip);
                Icons.Draw(g, Icons.Note, new RectangleF(ar.X + a * .3f, ar.Y + a * .3f, a * .4f, a * .4f), Color.FromArgb(200, t.TextColor));
            }
        }
        float tx = ar.Right + 14 * s, tw = r.Right - tx - 12 * s;
        if (m == null)
        {
            Txt(g, "Nothing playing", 15, new RectangleF(tx, r.Y + 18 * s, tw, 22 * s), 255, true);
            using var f3 = t.MakeFont(11.5f * s); using var b2 = new SolidBrush(Color.FromArgb(160, t.TextColor));
            g.DrawString("Play something in Spotify, a browser or any player and it shows up here.", f3, b2, new RectangleF(tx, r.Y + 44 * s, tw, 50 * s));
            return;
        }
        Txt(g, m.title, 14.5f, new RectangleF(tx, r.Y + 12 * s, tw, 22 * s), 255, true);
        Txt(g, string.IsNullOrEmpty(m.artist) ? m.app : m.artist, 12, new RectangleF(tx, r.Y + 34 * s, tw, 18 * s), 170);
        float py = r.Y + 58 * s;
        using (var b = new SolidBrush(t.Ink(40))) g.FillRectangle(b, tx, py, tw, 3 * s);
        if (m.duration > 0) using (var b = new SolidBrush(t.AccentColor)) g.FillRectangle(b, tx, py, (float)(tw * Math.Clamp(m.position / m.duration, 0, 1)), 3 * s);
        float by = r.Bottom - 42 * s, bs = 30 * s, cx = tx + tw / 2;
        void Btn(float x, string icon, string action, bool main)
        {
            var br = new RectangleF(x - bs / 2, by, bs, bs);
            if (main || Hot(br)) using (var b = new SolidBrush(main ? Color.FromArgb(Hot(br) ? 255 : 235, t.TextColor) : t.Ink(26))) g.FillEllipse(b, br);
            var inner = new RectangleF(br.X + bs * .3f, br.Y + bs * .3f, bs * .4f, bs * .4f);
            Icons.Draw(g, icon, inner, main ? (t.IsLight ? Color.White : Color.FromArgb(255, 20, 22, 30)) : t.TextColor);
            hits.Add((br, () => App.Media.Command(action)));
        }
        Btn(cx - 46 * s, Icons.Prev, "prev", false);
        Btn(cx, m.playing ? Icons.Pause : Icons.Play, "toggle", true);
        Btn(cx + 46 * s, Icons.Next, "next", false);
    }

    void DrawClockCard(Graphics g, RectangleF r)
    {
        var t = Theme.Current; var now = DateTime.Now; var w = App.Weather.Current;
        Card(g, r);
        Txt(g, now.ToString("h:mm"), 38, new RectangleF(r.X + 12 * s, r.Y + 6 * s, r.Width, 50 * s));
        Txt(g, now.ToString("dddd, d MMMM"), 12.5f, new RectangleF(r.X + 15 * s, r.Y + 56 * s, r.Width - 20 * s, 18 * s), 175, true);
        if (w != null)
        {
            MenuBarWindow.DrawWeatherGlyph(g, w.Category, w.isDay, new RectangleF(r.X + 14 * s, r.Y + 80 * s, 22 * s, 22 * s));
            Txt(g, $"{WeatherInfo.R(w.temp)}°  {w.Description}" + (string.IsNullOrEmpty(w.city) ? "" : $"  ·  {w.city}"), 12, new RectangleF(r.X + 42 * s, r.Y + 82 * s, r.Width - 50 * s, 18 * s), 220);
        }
        hits.Add((r, () => Switch("clock")));
    }

    void DrawStats(Graphics g, RectangleF r)
    {
        var t = Theme.Current;
        Card(g, r);
        float rowH = (r.Height - 12 * s) / 4, x = r.X + 14 * s, w = r.Width - 28 * s;
        void Row(int i, string icon, string label, string val, double frac)
        {
            float y = r.Y + 6 * s + i * rowH;
            Icons.Draw(g, icon, new RectangleF(x, y + rowH / 2 - 9 * s, 14 * s, 14 * s), Color.FromArgb(180, t.TextColor));
            Txt(g, label, 11.5f, new RectangleF(x + 20 * s, y + rowH / 2 - 12 * s, 90 * s, 16 * s), 170);
            Txt(g, val, 11.5f, new RectangleF(x, y + rowH / 2 - 12 * s, w, 16 * s), 255, true, new StringFormat(NoWrap) { Alignment = StringAlignment.Far });
            if (frac < 0) return;
            var bar = new RectangleF(x + 20 * s, y + rowH / 2 + 5 * s, w - 20 * s, 3.5f * s);
            using (var b = new SolidBrush(t.Ink(28))) g.FillRectangle(b, bar);
            using (var b = new SolidBrush(t.AccentColor)) g.FillRectangle(b, bar.X, bar.Y, (float)(bar.Width * Math.Clamp(frac, 0, 1)), bar.Height);
        }
        var gpu = GpuSampler.Load;
        Row(0, Icons.Chip, "Processor", $"{stats.Cpu:0}%", stats.Cpu / 100);
        Row(1, Icons.Display, "Graphics", gpu == null ? "…" : $"{gpu:0}%", (gpu ?? 0) / 100);
        Row(2, Icons.Sliders, "Memory", $"{stats.MemUsedGb:0.0} / {stats.MemTotalGb:0} GB", stats.Mem / 100);
        Row(3, Icons.Wifi, "Network", stats.Down >= 1024 * 1024 ? $"↓ {stats.Down / 1048576:0.0} MB/s" : $"↓ {stats.Down / 1024:0} KB/s", -1);
        hits.Add((r, () => Open("taskmgr.exe")));
    }

    // ---------------- AI ----------------
    void DrawAi(Graphics g, RectangleF r)
    {
        var t = Theme.Current;
        string status = stellaOnline == null ? "Checking Stella…" : stellaOnline.Value ? "Stella is ready" : "Stella isn't running";
        Txt(g, "Ask Stella", 17, new RectangleF(r.X + 2 * s, r.Y, r.Width / 2, 26 * s), 255, true);
        Txt(g, status, 11.5f, new RectangleF(r.X, r.Y + 4 * s, r.Width, 20 * s), 160, false, new StringFormat(NoWrap) { Alignment = StringAlignment.Far });
        InputBox(g, new RectangleF(r.X, r.Y + 34 * s, r.Width, 46 * s), "Type a question and press Enter", "ai");
        float x = r.X, y = r.Y + 90 * s;
        foreach (var q in new[] { "Summarise what I copied", "Plan my day", "What should I wear today?", "Explain something simply", "Give me a quick fact" })
        { string qq = q; Chip(g, ref x, y, q, false, () => AskStella(qq)); }

        var card = new RectangleF(r.X, y + 40 * s, r.Width, r.Bottom - y - 40 * s - 44 * s);
        Card(g, card);
        if (aiState == "")
        {
            Txt(g, "Answers show up here. Stella knows the time, the weather and what's playing.", 12.5f, RectangleF.Inflate(card, -16 * s, -16 * s), 150, false, new StringFormat());
        }
        else
        {
            Txt(g, aiQ, 12, new RectangleF(card.X + 16 * s, card.Y + 12 * s, card.Width - 32 * s, 18 * s), 150, true);
            string body = aiState switch
            {
                "thinking" => "Thinking…",
                "offline" => "Stella isn't running right now. Start her with the button below, then ask again.",
                "error" => "Something went wrong talking to Stella. " + aiAnswer,
                _ => aiAnswer
            };
            Txt(g, body, 13.5f, new RectangleF(card.X + 16 * s, card.Y + 36 * s, card.Width - 32 * s, card.Height - 46 * s), 255, false, new StringFormat { Trimming = StringTrimming.EllipsisWord });
        }
        float bx = r.X, by = r.Bottom - 34 * s;
        Chip(g, ref bx, by, "Copy answer", false, () => { try { if (aiAnswer.Length > 0) Clipboard.SetText(aiAnswer); } catch { } });
        Chip(g, ref bx, by, "Read aloud", false, () => { if (aiState == "answer") _ = StellaClient.SpeakAsync(aiAnswer); });
        Chip(g, ref bx, by, App.Settings.StellaSpeaks ? "Voice on" : "Voice off", App.Settings.StellaSpeaks, () => { App.Settings.StellaSpeaks = !App.Settings.StellaSpeaks; App.Settings.Save(); if (!App.Settings.StellaSpeaks) StellaClient.StopSpeaking(); Render(); });
        Chip(g, ref bx, by, stellaOnline == false ? "Start Stella" : "Open Stella", stellaOnline == false, async () => { await StellaClient.StartAsync(); await CheckStella(); });
    }

    // ---------------- Clock ----------------
    static readonly (string city, string zone)[] DefaultCities =
        { ("London", "GMT Standard Time"), ("New York", "Eastern Standard Time"), ("Dubai", "Arabian Standard Time"), ("Tokyo", "Tokyo Standard Time") };

    void DrawClockTab(Graphics g, RectangleF r)
    {
        var t = Theme.Current; var now = DateTime.Now;
        float gap = 10 * s, leftW = r.Width * 0.5f - gap / 2;
        var left = new RectangleF(r.X, r.Y, leftW, r.Height);
        Card(g, left);
        Txt(g, now.ToString("h:mm"), 54, new RectangleF(left.X + 14 * s, left.Y + 6 * s, left.Width, 70 * s));
        float bigW; using (var bf = t.MakeFont(54 * s)) bigW = g.MeasureString(now.ToString("h:mm"), bf).Width;
        Txt(g, now.ToString(":ss  tt"), 16, new RectangleF(left.X + 20 * s + bigW - 10 * s, left.Y + 44 * s, 120 * s, 24 * s), 160);
        Txt(g, now.ToString("dddd, d MMMM yyyy"), 13, new RectangleF(left.X + 18 * s, left.Y + 80 * s, left.Width - 30 * s, 20 * s), 190, true);
        Heading(g, "World clocks", left.X + 16 * s, left.Y + 116 * s, left.Width);
        float y = left.Y + 138 * s;
        foreach (var (city, zone) in DefaultCities)
        {
            DateTime there; try { there = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(zone)); } catch { continue; }
            var diff = there - now; string sign = diff >= TimeSpan.Zero ? "+" : "−"; diff = diff.Duration();
            string rel = (there.Date - now.Date).Days switch { 0 => "Today", 1 => "Tomorrow", -1 => "Yesterday", _ => there.ToString("ddd") };
            var row = new RectangleF(left.X + 12 * s, y, left.Width - 24 * s, 50 * s);
            using (var p = RoundRect(row, 10 * s)) using (var b = new SolidBrush(t.Ink(t.IsLight ? 8 : 14))) g.FillPath(b, p);
            Txt(g, city, 13, new RectangleF(row.X + 12 * s, row.Y + 7 * s, row.Width / 2, 18 * s), 255, true);
            Txt(g, $"{rel}, {sign}{(int)diff.TotalHours}h{(diff.Minutes != 0 ? $" {diff.Minutes}m" : "")}", 11, new RectangleF(row.X + 12 * s, row.Y + 27 * s, row.Width / 2 + 40 * s, 16 * s), 150);
            Txt(g, there.ToString("h:mm tt"), 18, new RectangleF(row.X, row.Y, row.Width - 12 * s, row.Height), 255, false, new StringFormat(NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center });
            y += 56 * s;
        }

        float rx = r.X + leftW + gap, rw = r.Width - leftW - gap, half = (r.Height - gap) / 2;
        var timer = new RectangleF(rx, r.Y, rw, half);
        Card(g, timer);
        Heading(g, "Timer", timer.X + 14 * s, timer.Y + 12 * s, rw);
        var left2 = Clocks.TimerLeft;
        Txt(g, left2.TotalHours >= 1 ? left2.ToString(@"h\:mm\:ss") : left2.ToString(@"mm\:ss"), 40, new RectangleF(timer.X + 12 * s, timer.Y + 30 * s, rw, 54 * s), Clocks.TimerRunning ? 255 : 210);
        float x = timer.X + 14 * s;
        foreach (var m in new[] { 1, 5, 10, 25 }) { int mm = m; Chip(g, ref x, timer.Y + 92 * s, $"+{m} min", false, () => { Clocks.AddMinutes(mm); Render(); }); }
        x = timer.X + 14 * s;
        Chip(g, ref x, timer.Bottom - 40 * s, Clocks.TimerRunning ? "Pause" : "Start", true, () => { Clocks.StartPauseTimer(); Render(); });
        Chip(g, ref x, timer.Bottom - 40 * s, "Reset", false, () => { Clocks.ResetTimer(); Render(); });

        var sw = new RectangleF(rx, r.Y + half + gap, rw, half);
        Card(g, sw);
        Heading(g, "Stopwatch", sw.X + 14 * s, sw.Y + 12 * s, rw);
        var e = Clocks.Stopwatch;
        Txt(g, $"{(int)e.TotalMinutes:00}:{e.Seconds:00}.{e.Milliseconds / 100}", 40, new RectangleF(sw.X + 12 * s, sw.Y + 30 * s, rw, 54 * s), Clocks.StopwatchRunning ? 255 : 210);
        x = sw.X + 14 * s;
        Chip(g, ref x, sw.Bottom - 40 * s, Clocks.StopwatchRunning ? "Stop" : "Start", true, () => { Clocks.StartStopStopwatch(); stateTimer.Interval = Clocks.StopwatchRunning ? 100 : 1000; Render(); });
        Chip(g, ref x, sw.Bottom - 40 * s, "Reset", false, () => { Clocks.ResetStopwatch(); Render(); });
    }

    // ---------------- Settings ----------------
    void DrawSettings(Graphics g, RectangleF r)
    {
        var st = App.Settings; var t = Theme.Current;
        Heading(g, "Windows settings", r.X, r.Y, r.Width);
        var pages = new (string icon, string label, string uri)[]
        {
            (Icons.Display, "Display", "ms-settings:display"), (Icons.Speaker, "Sound", "ms-settings:sound"), (Icons.Wifi, "Network", "ms-settings:network"),
            (Icons.Bluetooth, "Devices", "ms-settings:bluetooth"), (Icons.Brush, "Personalise", "ms-settings:personalization"), (Icons.Grid, "Apps", "ms-settings:appsfeatures"),
            (Icons.Person, "Accounts", "ms-settings:yourinfo"), (Icons.Shield, "Privacy", "ms-settings:privacy"), (Icons.Refresh, "Update", "ms-settings:windowsupdate"),
            (Icons.Power, "Power", "ms-settings:powersleep"), (Icons.Disk, "Storage", "ms-settings:storagesense"), (Icons.Info, "About", "ms-settings:about"),
        };
        float gap = 8 * s, tw = (r.Width - gap * 5) / 6, th = 58 * s, y = r.Y + 20 * s;
        for (int i = 0; i < pages.Length; i++)
        {
            var (icon, label, uri) = pages[i];
            IconTile(g, new RectangleF(r.X + (tw + gap) * (i % 6), y + (th + gap) * (i / 6), tw, th), icon, label, false, () => Open(uri));
        }
        y += (th + gap) * 2 + 8 * s;

        Heading(g, "Stella UI look", r.X, y, r.Width); y += 20 * s;
        float x = r.X;
        foreach (var name in Theme.PresetNames) { string n = name; Chip(g, ref x, y, name == "Auto" ? "Auto (match wallpaper)" : name, (st.ThemeName ?? "Auto") == name, () => { App.SetTheme(n); Render(); }); }
        y += 36 * s; x = r.X;
        foreach (var (key, label) in Wallpapers.All) { string k = key; Chip(g, ref x, y, label, st.Scene == key, () => { App.SetScene(k); Render(); }); }
        y += 44 * s;

        Heading(g, "Behaviour", r.X, y, r.Width); y += 20 * s; x = r.X;
        void Toggle(string label, bool on, Action<bool> set) { Chip(g, ref x, y, (on ? "✓  " : "") + label, on, () => { set(!on); App.SettingsChanged(); Render(); }); }
        Toggle("Windows key opens apps", st.WinKeyOpensDrawer, v => st.WinKeyOpensDrawer = v);
        Toggle("Hide top bar in apps", st.BarAutoHide, v => st.BarAutoHide = v);
        Toggle("Desktop widgets", st.DesktopWidget, v => st.DesktopWidget = v);
        Toggle("Hide Windows taskbar", st.HideTaskbar, v => st.HideTaskbar = v);
        Chip(g, ref x, y, "Widget library", false, () => { HidePanel(); DeskWidgets.OpenLibrary(); });
        y += 36 * s; x = r.X;
        Toggle("Glass", t.Glass, v => { t.Glass = v; Theme.Save(t); });
        Toggle("Animations", t.Animations, v => { t.Animations = v; Theme.Save(t); });
        Toggle("Dock magnify", t.DockMagnify, v => { t.DockMagnify = v; Theme.Save(t); });
        Chip(g, ref x, y, "Edit theme file", false, () => { HidePanel(); Theme.OpenInEditor(); });
        Chip(g, ref x, y, "Turn off Stella UI", false, () => { HidePanel(); App.Quit(); });
    }

    // ---------------- Volume ----------------
    // ---------------- Wi-Fi and Bluetooth lists ----------------
    async void LoadWifi(bool rescan)
    {
        listLoading = true; Render();
        try { nets = await WifiNetworks.ListAsync(rescan); listMsg = null; } catch { listMsg = "Couldn't read the networks."; }
        listLoading = false; if (Visible) Render();
    }

    async void LoadBt()
    {
        listLoading = true; Render();
        try { btDevs = await BluetoothDevices.ListAsync(); listMsg = null; } catch { listMsg = "Couldn't read Bluetooth devices."; }
        listLoading = false; if (Visible) Render();
    }

    async void JoinWifi(WifiNetworks.Net n, string password = null)
    {
        busyName = n.Ssid; listMsg = "Connecting to " + n.Ssid + "…"; Render();
        bool ok = await WifiNetworks.ConnectAsync(n, password);
        busyName = null;
        listMsg = ok ? "Connected to " + n.Ssid : n.Saved || n.Open ? "Couldn't connect to " + n.Ssid : "Couldn't connect. Check the password and try again.";
        if (!ok && !n.Saved && !n.Open) WifiNetworks.Forget(n.Ssid);   // don't keep a wrong password
        radiosAt = DateTime.MinValue; await RefreshState(false);
        LoadWifi(false);
    }

    void ListHeader(Graphics g, RectangleF r, string title, bool? on, Action toggle, Action refresh, string settingsUri)
    {
        float x = r.X;
        Chip(g, ref x, r.Y, "‹  Back", false, () => Switch("home"));
        Txt(g, title, 17, new RectangleF(x + 8 * s, r.Y - 1 * s, 220 * s, 30 * s), 255, true, new StringFormat(NoWrap) { LineAlignment = StringAlignment.Center });
        // on/off switch on the right
        var t = Theme.Current;
        var sw = new RectangleF(r.Right - 52 * s, r.Y + 4 * s, 44 * s, 22 * s);
        using (var p = RoundRect(sw, sw.Height / 2)) using (var b = new SolidBrush(on == true ? t.AccentColor : t.Ink(t.IsLight ? 40 : 60))) g.FillPath(b, p);
        float k = sw.Height - 6 * s; float kx = on == true ? sw.Right - k - 3 * s : sw.X + 3 * s;
        using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, kx, sw.Y + 3 * s, k, k);
        hits.Add((sw, toggle));
        float rx = sw.X - 10 * s - 92 * s;
        Chip(g, ref rx, r.Y, listLoading ? "Searching…" : "Refresh", false, refresh);
        float bx = r.X; float by = r.Bottom - 30 * s;
        Chip(g, ref bx, by, "More settings", false, () => Open(settingsUri));
    }

    void DrawWifi(Graphics g, RectangleF r)
    {
        ListHeader(g, r, "Wi-Fi", wifiOn, () => ToggleRadio(Windows.Devices.Radios.RadioKind.WiFi, "ms-settings:network-wifi"), () => LoadWifi(true), "ms-settings:network-wifi");
        float y = r.Y + 40 * s;
        if (pwFor != null)
        {
            Txt(g, "Password for " + pwFor.Ssid, 12, new RectangleF(r.X + 4 * s, y, r.Width, 18 * s), 200, true);
            InputBox(g, new RectangleF(r.X, y + 20 * s, r.Width, 40 * s), "Type the password and press Enter", "wifi");
            y += 70 * s;
        }
        if (listMsg != null) { Txt(g, listMsg, 12, new RectangleF(r.X + 4 * s, y, r.Width, 18 * s), 190); y += 24 * s; }
        var list = new RectangleF(r.X, y, r.Width, r.Bottom - y - 40 * s);
        Card(g, list);
        if (wifiOn == false) { Txt(g, "Wi-Fi is off. Turn it on with the switch above.", 12.5f, new RectangleF(list.X + 16 * s, list.Y + 14 * s, list.Width, 20 * s), 160); return; }
        if (nets == null || nets.Count == 0)
        {
            string msg = listLoading ? "Looking for networks…" : WifiNetworks.NeedsLocation ? "Windows hides nearby networks until location is allowed for desktop apps. Click here to allow it." : "No networks found. Try Refresh.";
            var mr = new RectangleF(list.X + 16 * s, list.Y + 12 * s, list.Width - 32 * s, 40 * s);
            Txt(g, msg, 12.5f, mr, 170, false, new StringFormat());
            if (WifiNetworks.NeedsLocation) hits.Add((mr, () => Open("ms-settings:privacy-location")));
            return;
        }
        float rowH = 42 * s; int max = Math.Max(1, (int)((list.Height - 8 * s) / rowH));
        listScroll = Math.Min(listScroll, Math.Max(0, nets.Count - max));
        for (int i = 0; i < Math.Min(max, nets.Count - listScroll); i++)
        {
            var n = nets[i + listScroll];
            var row = new RectangleF(list.X + 6 * s, list.Y + 4 * s + i * rowH, list.Width - 12 * s, rowH - 4 * s);
            string detail = busyName == n.Ssid ? "Connecting…" : n.Connected ? "Connected · tap to disconnect" : n.Saved ? "Saved" : n.Open ? "Open" : "Secured";
            detail += n.Signal > 0 ? $"   {n.Signal}%" : "";
            var net = n;
            RowButton(g, row, Icons.Wifi, n.Ssid, () =>
            {
                if (net.Connected) { _ = System.Threading.Tasks.Task.Run(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netsh.exe", "wlan disconnect") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(4000)).ContinueWith(_ => BeginInvoke(new Action(() => LoadWifi(false)))); listMsg = "Disconnected"; }
                else if (net.Saved || net.Open) JoinWifi(net);
                else { pwFor = net; input["wifi"] = ""; listMsg = null; }
                Render();
            }, detail);
            if (n.Connected) using (var b = new SolidBrush(Theme.Current.AccentColor)) g.FillEllipse(b, row.X + 4 * s, row.Y + row.Height / 2 - 3 * s, 6 * s, 6 * s);
        }
        if (nets.Count > max) Txt(g, $"Scroll for more ({nets.Count} networks)", 10.5f, new RectangleF(list.X, list.Bottom - 2 * s, list.Width - 8 * s, 16 * s), 130, false, new StringFormat(NoWrap) { Alignment = StringAlignment.Far });
    }

    void DrawBt(Graphics g, RectangleF r)
    {
        ListHeader(g, r, "Bluetooth", btOn, () => ToggleRadio(Windows.Devices.Radios.RadioKind.Bluetooth, "ms-settings:bluetooth"), LoadBt, "ms-settings:bluetooth");
        float y = r.Y + 40 * s;
        if (listMsg != null) { Txt(g, listMsg, 12, new RectangleF(r.X + 4 * s, y, r.Width, 18 * s), 190); y += 24 * s; }
        var list = new RectangleF(r.X, y, r.Width, r.Bottom - y - 40 * s);
        Card(g, list);
        if (btOn == false) { Txt(g, "Bluetooth is off. Turn it on with the switch above.", 12.5f, new RectangleF(list.X + 16 * s, list.Y + 14 * s, list.Width, 20 * s), 160); return; }
        if (btDevs == null || btDevs.Count == 0) { Txt(g, listLoading ? "Looking for devices…" : "No devices found. Put your device in pairing mode and press Refresh.", 12.5f, new RectangleF(list.X + 16 * s, list.Y + 14 * s, list.Width - 32 * s, 40 * s), 170, false, new StringFormat()); return; }
        float rowH = 42 * s; int max = Math.Max(1, (int)((list.Height - 8 * s) / rowH));
        listScroll = Math.Min(listScroll, Math.Max(0, btDevs.Count - max));
        for (int i = 0; i < Math.Min(max, btDevs.Count - listScroll); i++)
        {
            var d = btDevs[i + listScroll];
            var row = new RectangleF(list.X + 6 * s, list.Y + 4 * s + i * rowH, list.Width - 12 * s, rowH - 4 * s);
            string detail = busyName == d.Name ? "Pairing…" : d.Connected ? "Connected" : d.Paired ? "Paired · not connected" : "Nearby · tap to pair";
            var dev = d;
            RowButton(g, row, Icons.Bluetooth, d.Name, async () =>
            {
                if (!dev.Paired)
                {
                    busyName = dev.Name; listMsg = "Pairing with " + dev.Name + "…"; Render();
                    listMsg = await BluetoothDevices.PairAsync(dev); busyName = null; LoadBt();
                }
                else
                {
                    // Windows doesn't let other apps connect paired headphones and speakers, so hand over to its own page
                    listMsg = dev.Connected ? dev.Name + " is connected" : "Windows connects paired devices itself: opening Bluetooth settings";
                    if (!dev.Connected) Open("ms-settings:bluetooth");
                    Render();
                }
            }, detail);
            if (d.Connected) using (var b = new SolidBrush(Theme.Current.AccentColor)) g.FillEllipse(b, row.X + 4 * s, row.Y + row.Height / 2 - 3 * s, 6 * s, 6 * s);
        }
        if (btDevs.Count > max) Txt(g, $"Scroll for more ({btDevs.Count} devices)", 10.5f, new RectangleF(list.X, list.Bottom - 2 * s, list.Width - 8 * s, 16 * s), 130, false, new StringFormat(NoWrap) { Alignment = StringAlignment.Far });
    }

    // ---------------- running apps ----------------
    async void LoadRunning()
    {
        if (runningLoading) return;
        runningLoading = true; runningAt = DateTime.Now;
        try { running = await System.Threading.Tasks.Task.Run(RunningApps.List); } catch { }
        runningLoading = false;
        if (Visible && tab == "apps") Render();
    }

    void SmallBtn(Graphics g, RectangleF r, string label, bool danger, Action click)
    {
        var t = Theme.Current; bool hot = Hot(r);
        var c = danger ? Color.FromArgb(255, 235, 80, 75) : t.AccentColor;
        using (var p = RoundRect(r, r.Height / 2)) using (var b = new SolidBrush(hot ? c : Color.FromArgb(danger ? 60 : 50, c))) g.FillPath(b, p);
        Txt(g, label, 11, r, 255, true, Center, hot ? Color.White : t.TextColor);
        hits.Add((r, click));
    }

    void DrawApps(Graphics g, RectangleF r)
    {
        var t = Theme.Current;
        if (running == null) { Txt(g, "Looking at what's running…", 13, new RectangleF(r.X + 4 * s, r.Y + 4 * s, r.Width, 20 * s), 170); return; }
        int open = running.Count(a => !a.Background), bg = running.Count - open;
        double mem = running.Sum(a => a.MemMB);
        Txt(g, $"{open} open  ·  {bg} in the background  ·  {mem / 1024:0.0} GB in use", 12.5f, new RectangleF(r.X + 4 * s, r.Y, r.Width - 200 * s, 22 * s), 200, true, new StringFormat(NoWrap) { LineAlignment = StringAlignment.Center });
        float cx = r.Right - 130 * s;
        Chip(g, ref cx, r.Y - 3 * s, "Task Manager", false, () => Open("taskmgr.exe"));
        var list = new RectangleF(r.X, r.Y + 28 * s, r.Width, r.Bottom - r.Y - 28 * s);
        Card(g, list);
        // rows: a heading row before each group
        var rows = new List<(string head, RunningApps.App app)>();
        if (open > 0) rows.Add(("Open apps", null));
        rows.AddRange(running.Where(a => !a.Background).Select(a => ((string)null, a)));
        if (bg > 0) rows.Add(("Running in the background", null));
        rows.AddRange(running.Where(a => a.Background).Select(a => ((string)null, a)));
        float rowH = 40 * s; int max = Math.Max(1, (int)((list.Height - 8 * s) / rowH));
        listScroll = Math.Min(listScroll, Math.Max(0, rows.Count - max));
        if (confirmKey != null && (DateTime.Now - confirmAt).TotalSeconds > 4) confirmKey = null;
        for (int i = 0; i < Math.Min(max, rows.Count - listScroll); i++)
        {
            var (head, a) = rows[i + listScroll];
            var row = new RectangleF(list.X + 10 * s, list.Y + 4 * s + i * rowH, list.Width - 20 * s, rowH);
            if (head != null) { Heading(g, head, row.X, row.Y + rowH / 2 - 4 * s, row.Width); continue; }
            var ic = RunningApps.IconOf(a);
            var ir = new RectangleF(row.X + 2 * s, row.Y + rowH / 2 - 11 * s, 22 * s, 22 * s);
            if (ic != null) g.DrawImage(ic, ir); else Icons.Draw(g, Icons.Grid, ir, t.TextColor);
            Txt(g, a.Name, 12.5f, new RectangleF(row.X + 34 * s, row.Y, row.Width - 330 * s, rowH), 240, true, new StringFormat(NoWrap) { LineAlignment = StringAlignment.Center });
            string detail = $"{(a.MemMB >= 1024 ? $"{a.MemMB / 1024:0.0} GB" : $"{a.MemMB:0} MB")}  ·  {a.Cpu:0}% CPU" + (a.Pids.Count > 1 ? $"  ·  {a.Pids.Count} parts" : "");
            Txt(g, detail, 11, new RectangleF(row.Right - 300 * s, row.Y, 140 * s, rowH), 160, false, new StringFormat(NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center });
            var app = a;
            float by = row.Y + rowH / 2 - 12 * s;
            if (!a.Background) SmallBtn(g, new RectangleF(row.Right - 150 * s, by, 64 * s, 24 * s), "Switch", false, () => { HidePanel(); RunningApps.SwitchTo(app); });
            bool confirming = confirmKey == a.Key;
            string closeLabel = confirming ? (a.Background ? "Sure? End" : "Sure? Force") : a.Background ? "End" : "Close";
            SmallBtn(g, new RectangleF(row.Right - 80 * s, by, 78 * s, 24 * s), closeLabel, true, () =>
            {
                if (!app.Background && !confirming)
                {
                    // ask nicely first; a second tap within a few seconds forces it
                    RunningApps.Close(app); confirmKey = app.Key; confirmAt = DateTime.Now;
                }
                else if (app.Background && !confirming) { confirmKey = app.Key; confirmAt = DateTime.Now; }
                else { RunningApps.Kill(app); confirmKey = null; }
                Render();
                System.Threading.Tasks.Task.Delay(900).ContinueWith(_ => BeginInvoke(new Action(LoadRunning)));
            });
        }
        if (rows.Count > max) Txt(g, "Scroll for more", 10.5f, new RectangleF(list.X, list.Bottom - 2 * s, list.Width - 8 * s, 16 * s), 130, false, new StringFormat(NoWrap) { Alignment = StringAlignment.Far });
    }

    void DrawVolume(Graphics g, RectangleF r)
    {
        var t = Theme.Current;
        var top = new RectangleF(r.X, r.Y, r.Width, 118 * s);
        Card(g, top);
        Heading(g, "Speakers", top.X + 14 * s, top.Y + 10 * s, 200 * s);
        Txt(g, speaker == null ? "" : speaker.Value.muted ? "Muted" : $"{speaker.Value.level * 100:0}%", 12, new RectangleF(top.X, top.Y + 8 * s, top.Width - 16 * s, 18 * s), 200, true, new StringFormat(NoWrap) { Alignment = StringAlignment.Far });
        Slider(g, new RectangleF(top.X + 14 * s, top.Y + 26 * s, top.Width - 28 * s, 30 * s), speaker?.muted == true ? Icons.Mute : Icons.Speaker,
            speaker?.level ?? 0, speaker != null, () => { AudioControl.ToggleSpeakerMute(); speaker = AudioControl.Speaker(); Render(); }, v => { AudioControl.SetSpeaker(v); speaker = (v, false); });
        Heading(g, "Microphone", top.X + 14 * s, top.Y + 62 * s, 200 * s);
        Txt(g, micMuted == true ? "Muted" : micLevel == null ? "None" : $"{micLevel * 100:0}%", 12, new RectangleF(top.X, top.Y + 60 * s, top.Width - 16 * s, 18 * s), 200, true, new StringFormat(NoWrap) { Alignment = StringAlignment.Far });
        Slider(g, new RectangleF(top.X + 14 * s, top.Y + 80 * s, top.Width - 28 * s, 30 * s), Icons.Mic, micLevel ?? 0, micLevel != null,
            () => { AudioControl.ToggleMic(); micMuted = AudioControl.MicMuted(); Render(); }, v => { AudioControl.SetMic(v); micLevel = v; });

        float y = top.Bottom + 12 * s;
        Heading(g, "Apps", r.X, y, r.Width); y += 20 * s;
        var list = new RectangleF(r.X, y, r.Width, r.Bottom - y - 44 * s);
        Card(g, list);
        if (appVols.Count == 0) Txt(g, "No apps are making sound right now.", 12.5f, new RectangleF(list.X + 16 * s, list.Y + 14 * s, list.Width, 20 * s), 150);
        float rowH = 40 * s; int max = (int)(list.Height / rowH);
        for (int i = 0; i < Math.Min(max, appVols.Count); i++)
        {
            var a = appVols[i]; string key = a.Key;
            var row = new RectangleF(list.X + 14 * s, list.Y + 4 * s + i * rowH, list.Width - 28 * s, rowH);
            Txt(g, a.Name, 12.5f, new RectangleF(row.X, row.Y, 170 * s, row.Height), 240, true, new StringFormat(NoWrap) { LineAlignment = StringAlignment.Center });
            Slider(g, new RectangleF(row.X + 180 * s, row.Y, row.Width - 230 * s, row.Height), a.Muted ? Icons.Mute : Icons.Speaker, a.Level, true,
                () => { AppVolumes.ToggleMute(key); appVols = AppVolumes.List(); Render(); }, v => { AppVolumes.Set(key, v); a.Level = v; a.Muted = false; });
            Txt(g, a.Muted ? "Muted" : $"{a.Level * 100:0}%", 11.5f, new RectangleF(row.X, row.Y, row.Width, row.Height), 170, false, new StringFormat(NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center });
        }
        float x = r.X;
        Chip(g, ref x, r.Bottom - 32 * s, "Sound settings", false, () => Open("ms-settings:sound"));
        Chip(g, ref x, r.Bottom - 32 * s, "Volume mixer", false, () => Open("ms-settings:apps-volume"));
        Chip(g, ref x, r.Bottom - 32 * s, "Output device", false, () => Open("ms-settings:sound-devices"));
    }

    // ---------------- Browser ----------------
    void DrawBrowser(Graphics g, RectangleF r)
    {
        Txt(g, "Browser", 17, new RectangleF(r.X + 2 * s, r.Y, r.Width, 26 * s), 255, true);
        InputBox(g, new RectangleF(r.X, r.Y + 34 * s, r.Width, 46 * s), "Search the web or type an address", "browser");
        Heading(g, "Quick links", r.X, r.Y + 96 * s, r.Width);
        var sites = new (string label, string url)[]
        {
            ("New tab", "https://www.google.com"), ("YouTube", "https://www.youtube.com"), ("Gmail", "https://mail.google.com"), ("Maps", "https://maps.google.com"),
            ("GitHub", "https://github.com"), ("News", "https://news.google.com"), ("Translate", "https://translate.google.com"), ("Drive", "https://drive.google.com"),
            ("Wikipedia", "https://www.wikipedia.org"), ("Weather", "https://www.google.com/search?q=weather"), ("Music", "https://music.youtube.com"), ("Calendar", "https://calendar.google.com"),
        };
        float gap = 8 * s, tw = (r.Width - gap * 5) / 6, th = 76 * s, y = r.Y + 118 * s;
        for (int i = 0; i < sites.Length; i++)
        {
            var (label, url) = sites[i];
            var tr = new RectangleF(r.X + (tw + gap) * (i % 6), y + (th + gap) * (i / 6), tw, th);
            LetterTile(g, tr, label, () => Open(url));
        }
    }

    /// <summary>A tile with a one-colour letter badge (no brand logos), for websites.</summary>
    void LetterTile(Graphics g, RectangleF r, string label, Action click)
    {
        var t = Theme.Current;
        Card(g, r, Hot(r));
        float d = 30 * s;
        var badge = new RectangleF(r.X + (r.Width - d) / 2, r.Y + 12 * s, d, d);
        using (var pen = new Pen(Color.FromArgb(200, t.TextColor), 1.6f * s)) g.DrawEllipse(pen, badge);
        if (label == "New tab") Icons.Draw(g, Icons.Plus, RectangleF.Inflate(badge, -7 * s, -7 * s), t.TextColor);
        else Txt(g, label[..1], 14, badge, 255, true, Center);
        Txt(g, label, 11.5f, new RectangleF(r.X + 4 * s, badge.Bottom + 7 * s, r.Width - 8 * s, 16 * s), 230, false, Center);
        hits.Add((r, click));
    }

    // ---------------- Claude ----------------
    void DrawClaude(Graphics g, RectangleF r)
    {
        Txt(g, "Claude", 17, new RectangleF(r.X + 2 * s, r.Y, r.Width, 26 * s), 255, true);
        Txt(g, "Opens in the Claude app or claude.ai", 11.5f, new RectangleF(r.X, r.Y + 4 * s, r.Width, 20 * s), 150, false, new StringFormat(NoWrap) { Alignment = StringAlignment.Far });
        InputBox(g, new RectangleF(r.X, r.Y + 34 * s, r.Width, 46 * s), "Start a new chat with Claude…", "claude");
        var app = AppCatalog.Apps.FirstOrDefault(a => a.name.Equals("Claude", StringComparison.OrdinalIgnoreCase))
               ?? AppCatalog.Apps.FirstOrDefault(a => a.name.StartsWith("Claude", StringComparison.OrdinalIgnoreCase) && !a.name.Contains("Code", StringComparison.OrdinalIgnoreCase));
        float y = r.Y + 96 * s, h = 46 * s, gap = 8 * s, half = (r.Width - gap) / 2;
        RowButton(g, new RectangleF(r.X, y, half, h), Icons.Chat, "Open Claude", () => { if (app != null) { HidePanel(); AppCatalog.Launch(app.id); } else Open("https://claude.ai"); }, app != null ? "Desktop app" : "claude.ai");
        RowButton(g, new RectangleF(r.X + half + gap, y, half, h), Icons.Plus, "New chat", () => Open("https://claude.ai/new"));
        y += h + gap;
        RowButton(g, new RectangleF(r.X, y, half, h), Icons.Clock, "Recent chats", () => Open("https://claude.ai/recents"));
        RowButton(g, new RectangleF(r.X + half + gap, y, half, h), Icons.Grid, "Projects", () => Open("https://claude.ai/projects"));
        y += h + gap;
        RowButton(g, new RectangleF(r.X, y, half, h), Icons.Keyboard, "Claude Code", () => Open("https://claude.ai/code"));
        RowButton(g, new RectangleF(r.X + half + gap, y, half, h), Icons.Info, "Help", () => Open("https://support.claude.com"));
        y += h + 16 * s;
        var tip = new RectangleF(r.X, y, r.Width, r.Bottom - y);
        Card(g, tip);
        Txt(g, "Tip: type here and press Enter to open a new Claude chat with your message already filled in. For your own assistant, use the AI tab (Stella).",
            12.5f, RectangleF.Inflate(tip, -16 * s, -14 * s), 160, false, new StringFormat());
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HidePanel(); return; }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing) { if (disposing) { stateTimer.Dispose(); anim.Dispose(); glass?.Dispose(); art?.Dispose(); } base.Dispose(disposing); }
}
