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

/// <summary>The full-screen app drawer: every installed app, a search box, a quick calculator and Ask Stella.
/// Plain Windows drawing; it only repaints when you type, scroll or move the mouse.</summary>
public class DrawerWindow : Form
{
    readonly TextBox box = new() { BorderStyle = BorderStyle.None };
    readonly Dictionary<string, Image> icons = new();
    readonly List<(RectangleF r, Action a)> hits = new();
    Bitmap bg;
    List<AppEntry> shown = new();
    int sel, hover = -1; float scroll; float s = 1;
    bool stellaMode, answering, askSel, closing;
    string beforeApp = "", lastQ = "", answerText = "", answerState = "", calcText;
    int askId;
    DateTime openedAt;
    RectangleF gridRect;
    int cols = 1; float cellW, cellH;

    public bool IsOpen => Visible;

    public DrawerWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(14, 16, 24);
        Controls.Add(box);
        // the key of the shortcut that opened the drawer (the S of Ctrl+Alt+S) shouldn't be typed into it
        box.KeyPress += (_, e) => { if ((DateTime.Now - openedAt).TotalMilliseconds < 350) e.Handled = true; };
        box.TextChanged += (_, _) => { sel = 0; scroll = 0; if (answering && box.Text.Trim() != lastQ) answering = false; Filter(); Invalidate(); };
        KeyDown += OnKey;
        MouseMove += (_, e) => { int h = HitApp(e.Location); if (h != hover) { hover = h; Invalidate(); } };
        MouseWheel += (_, e) => { scroll = Math.Max(0, scroll - e.Delta * 0.6f * s); ClampScroll(); Invalidate(); };
        MouseUp += OnClick;
        Deactivate += (_, _) =>
        {
            if (!Visible || closing) return;
            // right after opening (Windows key, hotkey) focus can bounce once; take it back instead of closing
            if ((DateTime.Now - openedAt).TotalMilliseconds < 900) { BeginInvoke(new Action(() => { if (Visible) { ForceForeground(Handle); box.Focus(); } })); return; }
            HideDrawer();
        };
        AppCatalog.Updated += () => { if (Visible) { Filter(); Invalidate(); } };
        Theme.Changed += () => { if (Visible) { Style(); Invalidate(); } };
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= (int)WS_EX_TOOLWINDOW; return cp; }
    }

    public void Toggle(bool askStella = false)
    {
        if (Visible) { HideDrawer(); return; }
        stellaMode = askStella;
        try { var fg = GetForegroundWindow(); beforeApp = fg == IntPtr.Zero ? "" : TitleOf(fg); } catch { }
        var b = Screen.PrimaryScreen.Bounds;
        s = DpiScaleAt(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2));
        bg?.Dispose();
        bg = MakeBackground(b);
        Bounds = b;
        answering = false; answerText = ""; scroll = 0; sel = 0; hover = -1;
        box.Text = "";
        Style();
        Filter();
        closing = false;
        openedAt = DateTime.Now;
        Show();
        ForceForeground(Handle);
        Activate();
        box.Focus();
        AppCatalog.ScanInBackground(this);
    }

    public void HideDrawer()
    {
        if (!Visible) return;
        closing = true;
        Hide();
        closing = false;
        StellaClient.StopSpeaking();
        bg?.Dispose(); bg = null;
        // keep icons of the first screenful only, so memory stays small while closed
        if (icons.Count > 80) { foreach (var i in icons.Values) i?.Dispose(); icons.Clear(); }
    }

    static Bitmap MakeBackground(Rectangle b)
    {
        var blurred = CenterWindow.CaptureBlurred(b, 18);
        if (blurred == null) return null;
        using (var g = Graphics.FromImage(blurred))
        using (var dim = new SolidBrush(Theme.Current.IsLight ? Color.FromArgb(120, 245, 246, 250) : Color.FromArgb(135, 8, 10, 18))) g.FillRectangle(dim, 0, 0, b.Width, b.Height);
        return blurred;
    }

    void Style()
    {
        var t = Theme.Current;
        box.Font = t.MakeFont(16 * s);
        box.ForeColor = t.TextColor;
        box.BackColor = SearchFill();
        var sr = SearchRect();
        box.SetBounds((int)(sr.X + 42 * s), (int)(sr.Y + (sr.Height - box.PreferredHeight) / 2), (int)(sr.Width - 90 * s), box.PreferredHeight);
    }

    Color SearchFill()
    {
        var t = Theme.Current;
        if (t.IsLight) return Color.FromArgb(255, 252, 252, 254);
        var p = t.PanelColor;
        return Color.FromArgb(255, Math.Min(255, p.R + 30), Math.Min(255, p.G + 30), Math.Min(255, p.B + 34));
    }

    RectangleF SearchRect()
    {
        float w = Math.Min(440 * s, Width * 0.9f), h = 42 * s;
        return new RectangleF((Width - w) / 2, Height * 0.06f, w, h);
    }

    // ---------------- search ----------------
    static int Score(AppEntry a, string q) => SmartSearch.Score(a, q);

    void Filter()
    {
        string q = box.Text.Trim().ToLowerInvariant();
        calcText = Calc.TryEval(q);
        shown = stellaMode ? new List<AppEntry>() :
            (q.Length > 0 ? AppCatalog.Apps.Concat(SmartSearch.Extras) : AppCatalog.Apps).Select(a => (a, sc: Score(a, q))).Where(x => x.sc > 0).OrderByDescending(x => q.Length > 0 ? x.sc : 0).ThenBy(x => q.Length > 0 ? "" : x.a.name, StringComparer.OrdinalIgnoreCase).Select(x => x.a).ToList();
        sel = Math.Min(sel, Math.Max(0, shown.Count - 1));
        askSel = q.Length > 0 && calcText == null && (stellaMode || shown.Count == 0);
    }

    // ---------------- keys and clicks ----------------
    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = e.SuppressKeyPress = true;
            if (answering) { answering = false; StellaClient.StopSpeaking(); Invalidate(); }
            else if (box.Text.Length > 0) box.Text = "";
            else HideDrawer();
            return;
        }
        string q = box.Text.Trim();
        if (e.KeyCode == Keys.Tab) { e.Handled = e.SuppressKeyPress = true; if (q.Length > 0) Ask(q); return; }
        if (e.KeyCode == Keys.Enter)
        {
            e.Handled = e.SuppressKeyPress = true;
            if (q.Length == 0) return;
            if (answering && q == lastQ) return;
            if (askSel || answering) Ask(q);
            else if (calcText != null) { Clipboard.SetText(calcText.TrimStart('=', ' ')); }
            else if (sel < shown.Count) Launch(shown[sel]);
            return;
        }
        if (answering || shown.Count == 0) return;
        int mv = e.KeyCode switch { Keys.Right => 1, Keys.Left => -1, Keys.Down => cols, Keys.Up => -cols, _ => 0 };
        if (mv != 0 && (e.KeyCode is Keys.Down or Keys.Up || box.SelectionStart == box.TextLength))
        {
            e.Handled = e.SuppressKeyPress = true;
            sel = Math.Clamp(sel + mv, 0, shown.Count - 1);
            EnsureVisible(sel);
            Invalidate();
        }
    }

    void OnClick(object sender, MouseEventArgs e)
    {
        foreach (var (r, a) in hits.ToArray()) if (r.Contains(e.Location)) { if (e.Button == MouseButtons.Left) a(); return; }
        int i = HitApp(e.Location);
        if (i >= 0)
        {
            if (e.Button == MouseButtons.Left) Launch(shown[i]);
            else if (e.Button == MouseButtons.Right) AppMenu(shown[i], e.Location);
            return;
        }
        if (e.Button == MouseButtons.Left && !SearchRect().Contains(e.Location) && !answering) HideDrawer();
    }

    void AppMenu(AppEntry app, Point at)
    {
        var m = MenuBuilder.NewMenu();
        m.Items.Add("Open", null, (_, _) => Launch(app));
        string path = app.id.StartsWith("run:") ? app.id[4..] : "shell:AppsFolder\\" + app.id;
        bool pinned = App.Settings.DockItems.Any(d => d.Path == path);
        var pin = new ToolStripMenuItem(pinned ? "Already in the Dock" : "Add to Dock") { Enabled = !pinned };
        pin.Click += (_, _) =>
        {
            int idx = App.Settings.DockItems.FindIndex(i => i.Kind == "folder" || i.Kind == "recycle");
            if (idx < 0) idx = App.Settings.DockItems.Count;
            App.Settings.DockItems.Insert(idx, new DockItem { Name = app.name, Path = path, IconPath = app.icon == null ? null : Path.Combine(AppCatalog.IconFolder, app.icon) });
            App.Settings.Save();
            App.RebuildDock();
        };
        m.Items.Add(pin);
        closing = true;   // the menu takes focus; don't close the drawer for that
        m.Closed += (_, _) => { closing = false; box.Focus(); };
        m.Show(this, at);
    }

    void Launch(AppEntry a) { HideDrawer(); AppCatalog.Launch(a.id); }

    int HitApp(Point p)
    {
        if (answering || !gridRect.Contains(p) || cellW <= 0) return -1;
        int c = (int)((p.X - gridRect.X) / cellW), r = (int)((p.Y - gridRect.Y + scroll) / cellH);
        if (c < 0 || c >= cols) return -1;
        int i = r * cols + c;
        return i >= 0 && i < shown.Count ? i : -1;
    }

    void EnsureVisible(int i)
    {
        float top = (i / cols) * cellH;
        if (top < scroll) scroll = top;
        else if (top + cellH > scroll + gridRect.Height) scroll = top + cellH - gridRect.Height;
    }

    void ClampScroll()
    {
        float rows = (float)Math.Ceiling(shown.Count / (double)Math.Max(1, cols));
        scroll = Math.Clamp(scroll, 0, Math.Max(0, rows * cellH - gridRect.Height));
    }

    // ---------------- Ask Stella ----------------
    async void Ask(string text)
    {
        int id = ++askId;
        lastQ = text; answering = true; answerState = "thinking"; answerText = "";
        Invalidate();
        try
        {
            var m = App.Media.Current; var w = App.Weather.Current;
            string context = $"Asked from Stella UI (the user's Windows desktop). Time: {DateTime.Now:dddd d MMMM yyyy, h:mm tt}."
                + (string.IsNullOrWhiteSpace(beforeApp) ? "" : $" Window in front: {beforeApp}.")
                + (m != null ? $" Now playing: {m.title}{(string.IsNullOrEmpty(m.artist) ? "" : " by " + m.artist)}{(m.playing ? "" : " (paused)")}." : "")
                + (w != null ? $" Weather: {WeatherInfo.R(w.temp)}° {w.Description}." : "");
            string answer = await StellaClient.AskAsync(text, context);
            if (id != askId) return;
            if (answer == null) { answerState = "offline"; Invalidate(); return; }
            answerState = "answer"; answerText = answer; Invalidate();
            if (App.Settings.StellaSpeaks) Speak(answer);
        }
        catch (Exception ex) { if (id == askId) { answerState = "error"; answerText = ex.Message; Invalidate(); } App.LogError(ex); }
    }

    async void Speak(string text) { try { await StellaClient.SpeakAsync(text); } catch (Exception ex) { App.LogError(ex); } }

    async void StartStella()
    {
        answerState = "starting"; Invalidate();
        bool ok = await StellaClient.StartAsync();
        if (ok) Ask(lastQ); else { answerState = "error"; answerText = "STELLA didn't start. Open her from the STELLA 2.0 icon on your desktop, then try again."; Invalidate(); }
    }

    // ---------------- drawing ----------------
    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; var t = Theme.Current;
        hits.Clear();
        if (bg != null) g.DrawImageUnscaled(bg, 0, 0); else g.Clear(Color.FromArgb(14, 16, 24));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;

        // search field
        var sr = SearchRect();
        using (var p = LayeredWindow.RoundRect(sr, sr.Height / 2))
        {
            using (var b = new SolidBrush(SearchFill())) g.FillPath(b, p);
            using var pen = new Pen(stellaMode ? Color.FromArgb(170, t.AccentColor) : t.Ink(40), stellaMode ? 2 * s : 1); g.DrawPath(pen, p);
        }
        Icons.Draw(g, Icons.Search, new RectangleF(sr.X + 15 * s, sr.Y + sr.Height / 2 - 9 * s, 18 * s, 18 * s), Color.FromArgb(150, t.TextColor));
        var star = new RectangleF(sr.Right - 38 * s, sr.Y + 6 * s, 30 * s, 30 * s);
        using (var b = new SolidBrush(t.AccentColor)) g.FillEllipse(b, star);
        Icons.Draw(g, Icons.Star, new RectangleF(star.X + 7 * s, star.Y + 7 * s, 16 * s, 16 * s), Color.White);
        hits.Add((star, () => { if (box.Text.Trim().Length > 0) Ask(box.Text.Trim()); else { stellaMode = true; Filter(); Invalidate(); box.Focus(); } }));
        if (box.Text.Length == 0)
            using (var ph = t.MakeFont(16 * s)) using (var pb = new SolidBrush(Color.FromArgb(110, t.TextColor)))
                g.DrawString(stellaMode ? "Ask Stella anything…" : "Search apps, settings and tools, or ask Stella", ph, pb, box.Left - 2 * s, box.Top);

        float y = sr.Bottom + 14 * s;
        using var f13 = t.MakeFont(13.5f * s);
        using var f13b = t.MakeFont(13.5f * s, FontStyle.Bold);
        using var text = new SolidBrush(t.TextColor);
        using var soft = new SolidBrush(Color.FromArgb(170, t.TextColor));

        // calculator
        if (calcText != null)
        {
            using var f = t.MakeFont(22 * s);
            var sz = g.MeasureString(calcText, f);
            var cr = new RectangleF((Width - sz.Width) / 2 - 18 * s, y, sz.Width + 36 * s, sz.Height + 14 * s);
            using (var p = LayeredWindow.RoundRect(cr, 14 * s)) using (var b = new SolidBrush(t.Ink(26))) g.FillPath(b, p);
            g.DrawString(calcText, f, text, cr.X + 18 * s, cr.Y + 7 * s);
            y = cr.Bottom + 10 * s;
        }

        string q = box.Text.Trim();
        if (answering) { DrawAnswer(g, y); DrawHint(g, "Esc goes back to apps · type a new question and press Enter"); return; }

        // Ask Stella row
        if (q.Length > 0 && calcText == null)
        {
            string label = $"Ask Stella   “{q}”";
            var sz = g.MeasureString(label, f13b);
            float w = Math.Min(sz.Width + 90 * s, sr.Width);
            var ar = new RectangleF((Width - w) / 2, y, w, 38 * s);
            using (var p = LayeredWindow.RoundRect(ar, 13 * s))
            {
                using (var b = new SolidBrush(Color.FromArgb(askSel ? 90 : 45, t.AccentColor))) g.FillPath(b, p);
                using var pen = new Pen(Color.FromArgb(askSel ? 160 : 70, t.AccentColor), 1); g.DrawPath(pen, p);
            }
            Icons.Draw(g, Icons.Star, new RectangleF(ar.X + 12 * s, ar.Y + 10 * s, 18 * s, 18 * s), Color.FromArgb(230, 255, 255, 255));
            g.DrawString(label, f13b, text, new RectangleF(ar.X + 38 * s, ar.Y + 9 * s, ar.Width - 90 * s, 22 * s), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
            string key = askSel ? "Enter" : "Tab";
            var ks = g.MeasureString(key, f13);
            var kr = new RectangleF(ar.Right - ks.Width - 22 * s, ar.Y + 8 * s, ks.Width + 12 * s, 22 * s);
            using (var p = LayeredWindow.RoundRect(kr, 6 * s)) using (var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) g.FillPath(b, p);
            g.DrawString(key, f13, soft, kr.X + 6 * s, kr.Y + 2 * s);
            hits.Add((ar, () => Ask(q)));
            y = ar.Bottom + 10 * s;
        }

        // app grid
        float gw = Math.Min(7 * 112 * s, Width * 0.92f);
        gridRect = new RectangleF((Width - gw) / 2, y + 22 * s, gw, Height - y - 22 * s - 44 * s);
        cellW = 112 * s; cellH = 100 * s;
        cols = Math.Max(1, (int)(gw / cellW)); cellW = gw / cols;
        ClampScroll();
        if (AppCatalog.Apps.Count == 0 && !stellaMode)
        {
            var nf = new StringFormat { Alignment = StringAlignment.Center };
            g.DrawString("Finding your apps… (the first time takes a few seconds)", f13, soft, new RectangleF(0, gridRect.Y + 40 * s, Width, 30 * s), nf);
        }
        else if (shown.Count == 0 && q.Length > 0 && !askSel && calcText == null)
        {
            var nf = new StringFormat { Alignment = StringAlignment.Center };
            g.DrawString("No apps match that.", f13, soft, new RectangleF(0, gridRect.Y + 40 * s, Width, 30 * s), nf);
        }
        var clip = g.Save();
        g.SetClip(gridRect);
        using var nameFont = t.MakeFont(12f * s);
        var nameFmt = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        int firstRow = (int)(scroll / cellH), lastRow = (int)((scroll + gridRect.Height) / cellH) + 1;
        for (int i = firstRow * cols; i < Math.Min(shown.Count, (lastRow + 1) * cols); i++)
        {
            var a = shown[i];
            float cx = gridRect.X + (i % cols) * cellW, cy = gridRect.Y + (i / cols) * cellH - scroll;
            var cell = new RectangleF(cx + 4 * s, cy + 2 * s, cellW - 8 * s, cellH - 4 * s);
            bool isSel = q.Length > 0 && i == sel, isHover = i == hover;
            if (isSel || isHover)
                using (var p = LayeredWindow.RoundRect(cell, 14 * s)) using (var b = new SolidBrush(t.Ink(isSel ? 30 : 16))) g.FillPath(b, p);
            float isz = 46 * s;
            var ir = new RectangleF(cx + (cellW - isz) / 2, cy + 12 * s, isz, isz);
            var img = IconFor(a);
            if (img != null) g.DrawImage(img, ir);
            else if (a.Glyph != null)
            {
                using (var p = LayeredWindow.RoundRect(ir, 14 * s)) using (var b = new SolidBrush(t.Ink(t.IsLight ? 22 : 34))) g.FillPath(b, p);
                Icons.Draw(g, a.Glyph, RectangleF.Inflate(ir, -12 * s, -12 * s), t.TextColor);
            }
            else
            {
                using (var p = LayeredWindow.RoundRect(ir, 14 * s)) using (var b = new LinearGradientBrush(ir, t.AccentColor, Color.FromArgb(255, 70, 90, 200), 45f)) g.FillPath(b, p);
                using var lf = t.MakeFont(24 * s, FontStyle.Bold);
                g.DrawString(a.name.Length > 0 ? a.name[..1].ToUpper() : "?", lf, Brushes.White, ir, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            }
            g.DrawString(a.name, nameFont, text, new RectangleF(cx + 6 * s, ir.Bottom + 6 * s, cellW - 12 * s, 32 * s), nameFmt);
        }
        g.Restore(clip);
        DrawHint(g, stellaMode ? "Type a question and press Enter · Esc closes" : "Type to search · Enter opens · Tab asks Stella · Right-click to add to the Dock · Esc closes");
    }

    void DrawHint(Graphics g, string hint)
    {
        using var f = Theme.Current.MakeFont(12 * s);
        using var b = new SolidBrush(Color.FromArgb(120, Theme.Current.TextColor));
        g.DrawString(hint, f, b, new RectangleF(0, Height - 30 * s, Width, 20 * s), new StringFormat { Alignment = StringAlignment.Center });
    }

    void DrawAnswer(Graphics g, float y)
    {
        var t = Theme.Current;
        float w = Math.Min(720 * s, Width * 0.9f);
        using var f1 = t.MakeFont(16 * s);
        using var fq = t.MakeFont(13 * s);
        using var text = new SolidBrush(t.TextColor);
        using var soft = new SolidBrush(Color.FromArgb(165, t.TextColor));
        string body = answerState switch
        {
            "thinking" => "Thinking…",
            "starting" => "Opening Stella…",
            "offline" => "Stella isn't running right now.",
            "error" => "Something went wrong talking to Stella. " + answerText,
            _ => answerText
        };
        float maxBody = Height * 0.55f;
        var measured = g.MeasureString(body, f1, (int)(w - 44 * s));
        float bodyH = Math.Min(measured.Height, maxBody);
        var card = new RectangleF((Width - w) / 2, y + 16 * s, w, 50 * s + bodyH + 62 * s);
        using (var p = LayeredWindow.RoundRect(card, 22 * s))
        {
            using (var b = new SolidBrush(Color.FromArgb(225, t.PanelColor))) g.FillPath(b, p);
            using var pen = new Pen(Color.FromArgb(80, t.AccentColor), 1); g.DrawPath(pen, p);
        }
        var badge = new RectangleF(card.X + 20 * s, card.Y + 16 * s, 26 * s, 26 * s);
        using (var p = LayeredWindow.RoundRect(badge, 9 * s)) using (var b = new SolidBrush(t.AccentColor)) g.FillPath(b, p);
        Icons.Draw(g, Icons.Star, new RectangleF(badge.X + 5 * s, badge.Y + 5 * s, 16 * s, 16 * s), Color.White);
        g.DrawString(lastQ, fq, soft, new RectangleF(badge.Right + 10 * s, badge.Y + 4 * s, card.Width - 80 * s, 20 * s), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        g.DrawString(body, f1, answerState == "answer" ? text : soft, new RectangleF(card.X + 22 * s, card.Y + 52 * s, w - 44 * s, bodyH), new StringFormat { Trimming = StringTrimming.EllipsisWord });

        // buttons
        float bx = card.X + 16 * s, by = card.Bottom - 46 * s;
        void Btn(string label, bool on, Action a, bool right = false)
        {
            using var bf = t.MakeFont(13 * s);
            var sz = g.MeasureString(label, bf);
            float bw = sz.Width + 24 * s;
            var r = right ? new RectangleF(card.Right - 16 * s - bw, by, bw, 32 * s) : new RectangleF(bx, by, bw, 32 * s);
            using (var p = LayeredWindow.RoundRect(r, 10 * s)) using (var b = new SolidBrush(on ? Color.FromArgb(150, t.AccentColor) : Color.FromArgb(28, 255, 255, 255))) g.FillPath(b, p);
            g.DrawString(label, bf, Brushes.White, r.X + 12 * s, r.Y + (32 * s - sz.Height) / 2);
            hits.Add((r, a));
            if (!right) bx = r.Right + 8 * s;
        }
        if (answerState == "offline")
        {
            if (StellaClient.FindExe() != null) Btn("Start Stella and ask", true, StartStella);
            Btn("Back to apps", false, () => { answering = false; Invalidate(); }, true);
            return;
        }
        Btn("Read aloud", false, () => { if (answerState == "answer") Speak(answerText); });
        Btn(App.Settings.StellaSpeaks ? "Voice on" : "Voice off", App.Settings.StellaSpeaks, () => { App.Settings.StellaSpeaks = !App.Settings.StellaSpeaks; App.Settings.Save(); if (!App.Settings.StellaSpeaks) StellaClient.StopSpeaking(); Invalidate(); });
        Btn("Copy", false, () => { if (answerText.Length > 0) Clipboard.SetText(answerText); });
        Btn("Open Stella", false, () => { _ = StellaClient.StartAsync(); HideDrawer(); }, true);
    }

    Image IconFor(AppEntry a)
    {
        if (a.icon == null) return null;
        if (icons.TryGetValue(a.icon, out var img)) return img;
        try
        {
            string p = Path.Combine(AppCatalog.IconFolder, a.icon);
            if (File.Exists(p)) { using var fs = File.OpenRead(p); img = new Bitmap(Image.FromStream(fs)); }
        }
        catch { img = null; }
        icons[a.icon] = img;
        return img;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideDrawer(); return; }
        base.OnFormClosing(e);
    }
}

/// <summary>A tiny, safe calculator for the search box: numbers, + - * / % ^ and brackets.</summary>
public static class Calc
{
    public static string TryEval(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Replace(",", "").Replace("x", "*").Replace("×", "*").Replace("÷", "/");
        if (!System.Text.RegularExpressions.Regex.IsMatch(s, @"^[\d\s+\-*/%^().]+$") || !System.Text.RegularExpressions.Regex.IsMatch(s, @"\d\s*[+\-*/%^]\s*[\d(]")) return null;
        var toks = System.Text.RegularExpressions.Regex.Matches(s, @"\d*\.?\d+|[+\-*/%^()]").Select(m => m.Value).ToList();
        int i = 0;
        string Peek() => i < toks.Count ? toks[i] : null;
        string Next() => i < toks.Count ? toks[i++] : null;
        double Prim()
        {
            var k = Next();
            if (k == "(") { var v = Expr(); if (Next() != ")") throw new FormatException(); return v; }
            if (k == "-") return -Prim();
            if (k == "+") return Prim();
            return double.Parse(k ?? throw new FormatException(), System.Globalization.CultureInfo.InvariantCulture);
        }
        double Pow() { var v = Prim(); while (Peek() == "^") { Next(); v = Math.Pow(v, Prim()); } return v; }
        double Term() { var v = Pow(); while (Peek() is "*" or "/" or "%") { var o = Next(); var r = Pow(); v = o == "*" ? v * r : o == "/" ? v / r : v % r; } return v; }
        double Expr() { var v = Term(); while (Peek() is "+" or "-") { var o = Next(); var r = Term(); v = o == "+" ? v + r : v - r; } return v; }
        try
        {
            var v = Expr();
            if (i != toks.Count || double.IsNaN(v) || double.IsInfinity(v)) return null;
            return "= " + Math.Round(v, 10).ToString("#,0.##########", System.Globalization.CultureInfo.CurrentCulture);
        }
        catch { return null; }
    }
}
