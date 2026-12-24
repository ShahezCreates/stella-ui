using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Frost;

public class DockItem
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";       // what gets launched (exe, shortcut, folder or URI)
    public string IconPath { get; set; }         // optional: file to take the icon from
    public string Kind { get; set; } = "app";    // app | explorer | recycle
}

public class Settings
{
    public string Scene { get; set; } = "ice";   // ice | weather | aurora | off
    public bool DesktopWidget { get; set; } = true;
    public bool MenuBar { get; set; } = true;
    public bool Dock { get; set; } = true;
    public bool HideTaskbar { get; set; } = true;
    public bool Fahrenheit { get; set; } = false;
    public string City { get; set; } = "";       // empty = detect from IP address
    public bool PauseWhenCovered { get; set; } = true;
    public bool SeenWelcome { get; set; }
    public bool NowPlayingPill { get; set; } = true;
    public bool CenterOnTopEdge { get; set; } = true;
    public List<DockItem> DockItems { get; set; }

    // remembered so the real taskbar can always be put back the way it was
    public bool? TaskbarWasAutoHide { get; set; }
    public bool DarkMode { get; set; }
    public bool RestoreThemeOnQuit { get; set; } = false;
    public int OriginalLightApps { get; set; } = -1;
    public int OriginalLightSystem { get; set; } = -1;
    public bool Island { get; set; } = true;
    public bool DockAutoHide { get; set; } = true;
    public bool MadeDesktopButton { get; set; }
    public string OriginalWallpaper { get; set; }
    public string ThemeName { get; set; }
    public string StellaPath { get; set; }
    public bool StellaSpeaks { get; set; } = true;
    public bool AddedStellaToDock { get; set; }
    public bool WinKeyOpensDrawer { get; set; } = true;
    public bool BarAutoHide { get; set; } = true;
    public int OriginalMinAnimate { get; set; } = -1;
    public List<string> WorldClocks { get; set; }
    public bool Notch { get; set; } = true;
    public bool NotchEyes { get; set; }
    public bool NotchAutoHide { get; set; } = true;
    public bool MacButtons { get; set; } = false;
    public bool MacButtonsReset { get; set; }
    public bool WindowEffects { get; set; } = true;
    public bool CoolNotifications { get; set; } = true;
    public bool HelloOnStart { get; set; } = true;
    public bool NotchReplacesBar { get; set; }
    public List<WidgetSpec> Widgets { get; set; }
    public DateTime LastUpdateCheck { get; set; }
    public string LyricStyle { get; set; } = "vibe";
    public bool VibeIntroduced { get; set; }

    public static string Folder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StellaUI");
    /// <summary>Carry settings over from the old Frost name, so pinned apps and choices survive the rename.</summary>
    public static void MigrateFromFrost()
    {
        try
        {
            var old = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Frost", "settings.json");
            if (File.Exists(old) && !File.Exists(FilePath)) { Directory.CreateDirectory(Folder); File.Copy(old, FilePath); }
        }
        catch { }
    }
    static string FilePath => System.IO.Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        Settings s = null;
        try { if (File.Exists(FilePath)) s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)); }
        catch { }
        s ??= new Settings();
        if (s.DockItems == null || s.DockItems.Count == 0) s.DockItems = DefaultDock();
        // 0.7.7: back to Windows' own window buttons (the Mac ones stay available in the menu)
        if (!s.VibeIntroduced) { s.LyricStyle = "vibe"; s.VibeIntroduced = true; s.Save(); }
        if (!s.MacButtonsReset) { s.MacButtons = false; s.MacButtonsReset = true; s.Save(); }
        return s;
    }

    public void Save()
    {
        try { Directory.CreateDirectory(Folder); File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json)); }
        catch { }
    }

    static List<DockItem> DefaultDock()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);

        var list = new List<DockItem>
        {
            new() { Name = "File Explorer", Path = System.IO.Path.Combine(win, "explorer.exe"), Kind = "explorer" }
        };
        void Add(string name, params string[] candidates)
        {
            foreach (var c in candidates) if (!string.IsNullOrEmpty(c) && File.Exists(c)) { list.Add(new DockItem { Name = name, Path = c }); return; }
        }
        Add("Microsoft Edge", System.IO.Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"), System.IO.Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
        Add("Google Chrome", System.IO.Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"), System.IO.Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"), System.IO.Path.Combine(local, @"Google\Chrome\Application\chrome.exe"));
        Add("Firefox", System.IO.Path.Combine(pf, @"Mozilla Firefox\firefox.exe"));
        Add("Visual Studio Code", System.IO.Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"), System.IO.Path.Combine(pf, @"Microsoft VS Code\Code.exe"));
        Add("Spotify", System.IO.Path.Combine(roaming, @"Spotify\Spotify.exe"));
        Add("Steam", System.IO.Path.Combine(pf86, @"Steam\steam.exe"));
        Add("Notepad", System.IO.Path.Combine(sys, "notepad.exe"));
        Add("Calculator", System.IO.Path.Combine(sys, "calc.exe"));
        list.Add(new DockItem { Name = "Settings", Path = "ms-settings:", IconPath = System.IO.Path.Combine(win, @"ImmersiveControlPanel\SystemSettings.exe") });
        list.Add(new DockItem { Name = "Downloads", Path = System.IO.Path.Combine(user, "Downloads"), Kind = "folder" });
        list.Add(new DockItem { Name = "Recycle Bin", Path = "shell:RecycleBinFolder", Kind = "recycle" });
        return list;
    }
}
