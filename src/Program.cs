using System.Linq;
using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Frost;

static class Program
{
    public const string QuitEventName = "StellaUI.Desktop.TurnOff";

    [STAThread]
    static void Main(string[] args)
    {
        bool wantOn = args.Any(a => a.Equals("--on", StringComparison.OrdinalIgnoreCase));
        bool wantOff = args.Any(a => a.Equals("--off", StringComparison.OrdinalIgnoreCase));
        using var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        using var mutex = new Mutex(true, "StellaUI.Desktop.SingleInstance", out bool first);
        // Opening Stella UI while it's already running turns it off: the desktop icon works as an on/off button.
        if (!first) { if (!wantOn) quitEvent.Set(); return; }
        if (wantOff) return;
        App.QuitSignal = quitEvent;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => App.LogError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { App.LogError(e.ExceptionObject as Exception); App.EmergencyRestore(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => App.EmergencyRestore();   // the taskbar always comes back, however Stella UI ends

        // keep every "await" in startup on this UI thread (windows must be created on it)
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var ctx = new ApplicationContext();
        App.Start(ctx);
        Application.Run(ctx);
    }
}

/// <summary>Owns everything: settings, weather, wallpaper, menu bar, dock and tray icon.</summary>
public static class App
{
    public static Settings Settings { get; private set; }
    public static WeatherService Weather { get; private set; }
    public static MediaService Media { get; private set; }
    static CenterWindow center;
    static PillWindow pill;
    static readonly System.Windows.Forms.Timer edgeTimer = new() { Interval = 80 };
    static DateTime edgeSince = DateTime.MaxValue;

    public static DateTime CenterAskedAt;
    public static void ToggleCenter(string view = "home") { CenterAskedAt = DateTime.Now; center?.Toggle(view); }
    public static void OpenCenter(string view) { CenterAskedAt = DateTime.Now; center?.OpenAt(view); }
    public static bool CenterOpen => center?.IsOpen == true;
    static DrawerWindow drawer;
    public static void ToggleDrawer() { center?.HidePanel(); drawer?.Toggle(); }
    public static void AskStella() { center?.HidePanel(); if (drawer != null && drawer.IsOpen) drawer.HideDrawer(); drawer?.Toggle(true); }
    public static void RebuildDock() => dock?.Rebuild();

    static NotchWindow notch;
    static MusicWindow music;

    /// <summary>Full-screen music: hide everything else, show the music view.</summary>
    public static void ShowMusicMode()
    {
        if (music == null) return;
        if (music.IsOpen) { music.HideMusic(); return; }
        center?.HidePanel();
        if (drawer != null && drawer.IsOpen) drawer.HideDrawer();
        try { bar.Hide(); dock.Hide(); DeskWidgets.Hide(); pill.WantVisible = false; pill.RefreshPill(); } catch { }
        notch.SetMusicMode(true);
        music.ShowMusic();
    }

    /// <summary>Music view hidden (Esc): bring the desktop back; the song keeps playing.</summary>
    public static void MusicModeClosed()
    {
        ApplyChrome();
        DeskWidgets.Apply();
        notch.SetMusicMode(false);
    }

    public static bool FullscreenNow;
    static void OnFullscreen(bool full)
    {
        FullscreenNow = full;
        try { WindowFx.Apply(); } catch { }
        if (music != null && music.IsOpen) return;   // that "full-screen app" is our own music view
        notch?.SetFullscreen(full);
        Mark("fullscreen " + full);
        pill.WantVisible = full;
        if (full) { center.HidePanel(); }
        pill.RefreshPill();
    }

    // Touch the middle of the top edge of the screen to drop Stella Center down.
    static void CheckTopEdge()
    {
        // Close Stella Center when the user clicks anywhere outside it.
        if (center != null && center.IsOpen && (Native.GetAsyncKeyState(0x01) & 0x8000) != 0 && Native.GetCursorPos(out var cp)
            && !center.Bounds.Contains(cp.X, cp.Y)) center.HidePanel();
        if (Native.GetCursorPos(out var cur)) bar?.AutoHideTick(new Point(cur.X, cur.Y));
        WinKey.CatchStart();
        if (!Settings.CenterOnTopEdge || Settings.BarAutoHide || center == null || center.IsOpen || pill.WantVisible) { edgeSince = DateTime.MaxValue; return; }
        if (!Native.GetCursorPos(out var p)) return;
        var b = Screen.PrimaryScreen.Bounds;
        bool atEdge = p.Y <= b.Top + 1 && Math.Abs(p.X - (b.Left + b.Width / 2)) < b.Width * 0.18 && (Native.GetAsyncKeyState(0x01) & 0x8000) == 0;
        if (!atEdge) { edgeSince = DateTime.MaxValue; return; }
        if (edgeSince == DateTime.MaxValue) edgeSince = DateTime.Now;
        else if ((DateTime.Now - edgeSince).TotalMilliseconds > 280) { edgeSince = DateTime.MaxValue.AddDays(-1); _ = center.ShowPanel(); }
    }
    static MenuBarWindow bar;
    static DockWindow dock;
    static NotifyIcon tray;
    static ShellWatcher shell;
    static Form owner;
    static readonly System.Windows.Forms.Timer housekeeping = new() { Interval = 3000 };
    static bool quitting;
    public static bool Quitting => quitting;

    public static EventWaitHandle QuitSignal;

    public static async void Start(ApplicationContext ctx)
    {
        Settings.MigrateFromFrost();
        Settings = Settings.Load();
        if (Settings.Scene == "weather") Settings.Scene = "dusk";   // live scenes became still pictures
        Theme.Load();
        // the notch takes over from the full-width top bar (once; the bar can still be switched back on in the menu)
        if (!Settings.NotchReplacesBar) { Settings.NotchReplacesBar = true; Settings.MenuBar = false; Settings.Notch = true; Settings.Save(); }
        if (Theme.Migrated || string.IsNullOrEmpty(Settings.ThemeName)) { Settings.ThemeName = Theme.Current.Auto ? "Auto" : Settings.ThemeName; Settings.Save(); }
        Weather = new WeatherService();

        // hidden form: gives us a UI-thread handle for events that arrive on other threads
        owner = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Opacity = 0, Size = new Size(1, 1), StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        _ = owner.Handle;
        try { await Look.RefreshAsync(); } catch (Exception ex) { LogError(ex); }

        Theme.Watch(owner);
        Theme.Changed += () => { if (!bar.IsDisposed) bar.Relayout(); if (!dock.IsDisposed) dock.Rebuild(); DeskWidgets.Apply(); };
        CleanUpWebLeftovers();
        Media = new MediaService(owner);
        await Media.InitAsync();

        tray = new NotifyIcon { Icon = LoadAppIcon(), Text = "Stella UI", Visible = true };
        tray.MouseUp += (_, e) =>
        {
            var m = MenuBuilder.BuildMainMenu();
            tray.ContextMenuStrip = m;
            typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(tray, null);
        };

        // put the user's STELLA assistant in the dock, once
        try
        {
            if (!Settings.AddedStellaToDock && StellaClient.FindExe() is string stellaExe)
            {
                if (!Settings.DockItems.Any(d => string.Equals(d.Path, stellaExe, StringComparison.OrdinalIgnoreCase)))
                    Settings.DockItems.Insert(0, new DockItem { Name = "Stella", Path = stellaExe, Kind = "app" });
                Settings.AddedStellaToDock = true; Settings.Save();
            }
        }
        catch (Exception ex) { LogError(ex); }

        bar = new MenuBarWindow();
        dock = new DockWindow();
        center = new CenterWindow();
        pill = new PillWindow();
        drawer = new DrawerWindow();
        music = new MusicWindow();
        notch = new NotchWindow();
        notch.Start();
        AppCatalog.LoadCache();
        AppCatalog.ScanInBackground(owner);
        bar.FullscreenAppChanged += OnFullscreen;
        dock.FullscreenAppChanged += OnFullscreen;
        StartWatchdog();
        edgeTimer.Tick += (_, _) => CheckTopEdge();
        edgeTimer.Start();

        if (QuitSignal != null)
            new Thread(() => { try { QuitSignal.WaitOne(); owner.BeginInvoke(new Action(Quit)); } catch { } }) { IsBackground = true, Name = "StellaQuitSignal" }.Start();
        try { if (!Settings.MadeDesktopButton) { DesktopButton.Create(); Settings.MadeDesktopButton = true; Settings.Save(); } } catch (Exception ex) { LogError(ex); }

        shell = new ShellWatcher();
        shell.ExplorerRestarted += () => Reload();
        shell.HotKey += id => { if (id == 1) ToggleDrawer(); else if (id == 2) AskStella(); else if (id == 3) ShowMusicMode(); };
        shell.RegisterDrawerKey();
        WinKey.Pressed += ToggleDrawer;
        WinKey.StartCaught += () => owner.BeginInvoke(new Action(async () => { await Task.Delay(120); if (drawer != null && !drawer.IsOpen) ToggleDrawer(); }));
        WinKey.Start(owner);
        Clocks.TimerDone += () =>
        {
            System.Media.SystemSounds.Exclamation.Play();
            tray.ShowBalloonTip(6000, "Timer done", "Your Stella timer has finished.", ToolTipIcon.Info);
        };
        // the Auto theme follows the wallpaper and Windows' light/dark mode
        var lookDebounce = new System.Windows.Forms.Timer { Interval = 700 };
        lookDebounce.Tick += async (_, _) => { lookDebounce.Stop(); await RefreshLook(); };
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Desktop or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                owner.BeginInvoke(new Action(() => { lookDebounce.Stop(); lookDebounce.Start(); }));
        };
        try
        {
            int before = Switches.GetMinAnimate();
            if (Settings.OriginalMinAnimate < 0 && before >= 0) { Settings.OriginalMinAnimate = before; Settings.Save(); }
            if (!Settings.WindowEffects) Switches.EnableWindowAnimations();
            WindowFx.Start();
            try { Notifications.Start(); } catch (Exception ex) { LogLine("notifications start: " + ex.Message); }
        }
        catch (Exception ex) { LogError(ex); }
        var waDebounce = new System.Windows.Forms.Timer { Interval = 250 };
        waDebounce.Tick += (_, _) => { waDebounce.Stop(); if (Settings.HideTaskbar && Settings.Dock) Taskbar.Reassert(); };
        shell.WorkAreaChanged += () => { waDebounce.Stop(); waDebounce.Start(); };
        // hand unused memory back to Windows now and then (keeps Task Manager's number honest)
        var trim = new System.Windows.Forms.Timer { Interval = 120000 };
        trim.Tick += (_, _) => TrimMemory();
        trim.Start();
        _ = Task.Delay(20000).ContinueWith(_ => TrimMemory());
        SystemEvents.DisplaySettingsChanged += (_, _) => owner.BeginInvoke(new Action(Reload));
        housekeeping.Tick += (_, _) =>
        {
            Mark("housekeeping");
            EnsureChrome();
            DeskWidgets.KeepAlive();
            if (music == null || !music.IsOpen) notch?.KeepOnTop();
            if (!ForegroundIsFullscreen()) { bar.ClearStaleFullscreen(); dock.ClearStaleFullscreen(); }
            // never keep the Windows taskbar hidden unless our dock is really there
            if (Settings.HideTaskbar && Settings.Dock)
            {
                if (dock != null && !dock.IsDisposed && dock.IsHandleCreated) Taskbar.Reassert();
                else Taskbar.Restore();
            }
        };
        housekeeping.Start();

        ApplyChrome();
        Wallpapers.Apply(Settings.Scene);
        await RefreshLook();
        DeskWidgets.Apply();
        if (Settings.HelloOnStart) try { new HelloWindow().Play(); } catch (Exception ex) { LogError(ex); }
        await Weather.RefreshAsync();
        Updater.CheckQuietly(tray);

        if (!Settings.SeenWelcome)
        {
            Settings.SeenWelcome = true; Settings.Save();
            tray.ShowBalloonTip(8000, "Stella UI is running",
                "Press the Windows key for your apps. Click the clock for Stella Center. Ctrl+Alt+S asks Stella.", ToolTipIcon.Info);
        }
    }

    /// <summary>If the bar or dock window was ever destroyed, build it again (and say so in errors.log).</summary>
    static void EnsureChrome()
    {
        if (quitting) return;
        try
        {
            bool rebuilt = false;
            if (bar == null || bar.IsDisposed) { LogLine("Top bar window was lost; recreating it."); bar = new MenuBarWindow(); bar.FullscreenAppChanged += OnFullscreen; rebuilt = true; }
            if (dock == null || dock.IsDisposed) { LogLine("Dock window was lost; recreating it."); dock = new DockWindow(); dock.FullscreenAppChanged += OnFullscreen; rebuilt = true; }
            if (rebuilt) ApplyChrome();
        }
        catch (Exception ex) { LogError(ex); try { Taskbar.Restore(); } catch { } }
    }

    /// <summary>Is a real full-screen window (game, video, presentation) in front right now?</summary>
    static bool ForegroundIsFullscreen()
    {
        try
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            string c = Native.ClassOf(fg);
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd") return false;
            Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return false;
            if (!Native.IsWindowVisible(fg) || Native.IsIconic(fg) || Native.IsZoomed(fg) || !Native.GetWindowRect(fg, out var r)) return false;
            var b = Screen.FromHandle(fg).Bounds;
            return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom
                && (Native.GetStyle(fg) & Native.WS_CAPTION) != Native.WS_CAPTION;
        }
        catch { return false; }
    }

    static Icon LoadAppIcon()
    {
        try { return Icon.ExtractAssociatedIcon(Environment.ProcessPath) ?? SystemIcons.Application; }
        catch { return SystemIcons.Application; }
    }

    static void OpenUrl(string url) { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }

    /// <summary>Shows or hides the menu bar, dock and taskbar to match settings.</summary>
    static void ApplyChrome()
    {
        if (Settings.MenuBar) bar.ShowBar(); else bar.HideBar();
        if (Settings.Dock) dock.ShowDock(); else dock.HideDock();
        if (Settings.Dock && Settings.HideTaskbar) Taskbar.Hide(); else Taskbar.Restore();
    }

    public static void SettingsChanged()
    {
        Settings.Save();
        ApplyChrome();
        DeskWidgets.Apply();
        notch?.Apply();
        WindowFx.Apply();
    }

    public static void SetScene(string scene)
    {
        Settings.Scene = scene;
        Settings.Save();
        Wallpapers.Apply(scene);
        _ = RefreshLook();
    }

    /// <summary>Re-reads the wallpaper colours and light/dark mode; redraws everything if they changed.</summary>
    static async Task RefreshLook()
    {
        try { if (await Look.RefreshAsync() && Theme.Current.Auto) Theme.RaiseChanged(); }
        catch (Exception ex) { LogError(ex); }
    }

    static void TrimMemory()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, false);
            Native.SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    public static void SetTheme(string preset)
    {
        Settings.ThemeName = preset; Settings.Save();
        Theme.Save(Theme.Preset(preset));   // the file watcher picks it up and applies it
    }

    /// <summary>The web-based version kept a browser cache here; it isn't needed any more.</summary>
    static void CleanUpWebLeftovers()
    {
        foreach (var d in new[] { "WebView2" })
        {
            var path = System.IO.Path.Combine(Settings.Folder, d);
            System.Threading.Tasks.Task.Run(() => { try { if (System.IO.Directory.Exists(path)) System.IO.Directory.Delete(path, true); } catch { } });
        }
    }

    public static void AskLocation()
    {
        var city = Prompt.Ask("Weather location", "Type a city for the weather (for example \"London\").\nLeave it empty to detect it automatically.", Settings.City);
        if (city == null) return;
        Settings.City = city;
        Settings.Save();
        _ = Weather.RefreshAsync();
    }

    static bool reloading;
    static async void Reload()
    {
        if (quitting || reloading) return;
        reloading = true;
        try
        {
            await Task.Delay(1500);   // let Explorer finish rebuilding the desktop
            bar.HideBar(); dock.HideDock();
            bar.Relayout(); dock.Rebuild();
            ApplyChrome();
            DeskWidgets.Apply();
        }
        catch (Exception ex) { LogError(ex); }
        finally { reloading = false; }
    }

    public static void Quit()
    {
        if (quitting) return;
        quitting = true;
        housekeeping.Stop();
        edgeTimer.Stop();
        try { WinKey.Stop(); } catch { }
        try { WindowFx.Stop(); } catch { }
        try { Notifications.Stop(); } catch { }
        try { Switches.SetMinAnimate(Settings.OriginalMinAnimate); Settings.OriginalMinAnimate = -1; } catch { }
        try { music?.HideMusic(); music?.Close(); notch?.Close(); } catch { }
        try { center.Dispose(); pill.Close(); drawer.HideDrawer(); drawer.Close(); } catch { }
        try { DarkMode.Restore(); } catch { }
        try { DeskWidgets.Close(); } catch { }
        try { bar.HideBar(); bar.Close(); } catch { }
        try { dock.HideDock(); dock.Close(); } catch { }
        try { Taskbar.Restore(); } catch { }
        try { tray.Visible = false; tray.Dispose(); } catch { }
        try { shell.Dispose(); } catch { }
        Settings.Save();
        Application.Exit();
    }

    /// <summary>Last-chance cleanup if something crashes: give the user their taskbar back.</summary>
    public static void EmergencyRestore()
    {
        try { WindowFx.UnhideAll(); } catch { }
        try { Notifications.Stop(); } catch { }
        try { if (Settings != null && Settings.OriginalMinAnimate >= 0) Switches.SetMinAnimate(Settings.OriginalMinAnimate); } catch { }
        try { Taskbar.Restore(); } catch { }
        try { DarkMode.Restore(); } catch { }

    }

    public static readonly bool DebugMode = System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "frost-debug.txt"))
        || System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Environment.ProcessPath) ?? "", "frost-debug.txt"));

    static volatile string lastMark = "start";
    static long uiBeat;
    /// <summary>Breadcrumb: the last thing the app was doing, reported if it ever freezes.</summary>
    public static void Mark(string what) { lastMark = what; if (DebugMode) Debug(what); }

    /// <summary>Watches the UI thread. If it stops answering for 3 seconds, writes what it was doing to errors.log.</summary>
    static void StartWatchdog()
    {
        var beat = new System.Windows.Forms.Timer { Interval = 500 };
        beat.Tick += (_, _) => Interlocked.Exchange(ref uiBeat, Environment.TickCount64);
        beat.Start();
        Interlocked.Exchange(ref uiBeat, Environment.TickCount64);
        new Thread(() =>
        {
            bool reported = false;
            while (!quitting)
            {
                Thread.Sleep(1000);
                long gap = Environment.TickCount64 - Interlocked.Read(ref uiBeat);
                if (gap > 3000 && !reported)
                {
                    reported = true;
                    try
                    {
                        System.IO.Directory.CreateDirectory(Settings.Folder);
                        System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Folder, "errors.log"), $"{DateTime.Now:u} UI thread blocked for {gap} ms. Last step: {lastMark}\n");
                    }
                    catch { }
                }
                else if (gap < 1500) reported = false;
            }
        }) { IsBackground = true, Name = "StellaWatchdog" }.Start();
    }

    public static void Debug(string line)
    {
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Environment.ProcessPath) ?? ".", "frost-debug.log"), $"{DateTime.Now:HH:mm:ss.fff} {line}\n"); } catch { }
    }

    public static void LogLine(string text)
    {
        try { System.IO.Directory.CreateDirectory(Settings.Folder); System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Folder, "errors.log"), $"{DateTime.Now:u} {text}\n"); } catch { }
    }

    public static void LogError(Exception ex)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Settings.Folder);
            System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Folder, "errors.log"), $"{DateTime.Now:u} {ex}\n\n");
        }
        catch { }
    }
}
