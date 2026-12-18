using System;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace Frost;

/// <summary>Everything about how Stella UI looks, in one text file the user can edit:
/// %LOCALAPPDATA%\StellaUI\theme.json. Saving the file applies it straight away.</summary>
public class Theme
{
    /// <summary>Bumped when defaults change, so old files get the new sizes once.</summary>
    public int Version { get; set; }
    /// <summary>true: colours come from the wallpaper, light or dark follows Windows. The colours below are then ignored.</summary>
    public bool Auto { get; set; } = true;
    /// <summary>Frosted-glass look: a softened copy of the wallpaper behind the bar, dock, widgets and panels.</summary>
    public bool Glass { get; set; } = true;

    // ---- colours (hex, #RRGGBB or #AARRGGBB), used when Auto is false ----
    public string Accent { get; set; } = "#8B6CFF";
    public string Text { get; set; } = "#F4F6FB";
    public string Panel { get; set; } = "#E6141621";     // panels: Stella Center, app drawer cards, menus
    public string Bar { get; set; } = "#C01A1C26";       // top bar background
    public string Dock { get; set; } = "#B01E2030";      // dock plate

    // ---- shapes and type ----
    public string Font { get; set; } = "Segoe UI Variable Text";
    public float FontSize { get; set; } = 13.5f;
    public int Corner { get; set; } = 16;

    // ---- top bar ----
    public int BarHeight { get; set; } = 30;
    public string[] BarLeft { get; set; } = { "logo", "app" };
    public string[] BarCenter { get; set; } = { "island" };
    public string[] BarRight { get; set; } = { "weather", "battery", "clock" };
    public string ClockFormat { get; set; } = "ddd d MMM   h:mm tt";

    // ---- dock ----
    public int DockIcon { get; set; } = 40;
    public bool DockMagnify { get; set; } = true;
    public int DockMagnifyTo { get; set; } = 56;
    public bool DockLabels { get; set; } = true;

    // ---- desktop widget ----
    public bool Widget { get; set; } = true;
    public string WidgetCorner { get; set; } = "top-right";   // top-left, top-right, bottom-left, bottom-right

    // ---- motion ----
    public bool Animations { get; set; } = true;

    [JsonIgnore] public bool IsLight => Auto ? Look.Light : Parse(Panel, Color.Black).GetBrightness() > 0.6f;
    [JsonIgnore] public Color AccentColor => Auto ? Look.AccentFor(Look.Light) : Parse(Accent, Color.FromArgb(139, 108, 255));
    [JsonIgnore] public Color TextColor => Auto ? (Look.Light ? Color.FromArgb(255, 27, 29, 38) : Color.FromArgb(255, 244, 246, 251)) : Parse(Text, Color.White);
    [JsonIgnore] public Color PanelColor => Auto ? Tint(Look.Light ? 182 : 176) : Parse(Panel, Color.FromArgb(230, 20, 22, 33));
    [JsonIgnore] public Color BarColor => Auto ? Tint(Look.Light ? 150 : 140) : Parse(Bar, Color.FromArgb(192, 26, 28, 38));
    [JsonIgnore] public Color DockColor => Auto ? Tint(Look.Light ? 140 : 128) : Parse(Dock, Color.FromArgb(176, 30, 32, 48));
    /// <summary>Lines, hover washes and empty tracks: white on dark glass, black on light glass.</summary>
    public Color Ink(int alpha) => IsLight ? Color.FromArgb(alpha, 0, 0, 0) : Color.FromArgb(alpha, 255, 255, 255);

    static Color Tint(int alpha)
    {
        var baseC = Look.Light ? Color.FromArgb(246, 247, 251) : Color.FromArgb(16, 18, 26);
        var c = Look.Mix(baseC, Look.Average, Look.Light ? 0.10f : 0.22f);
        return Color.FromArgb(alpha, c.R, c.G, c.B);
    }

    public static Color Parse(string hex, Color fallback)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            hex = hex.Trim().TrimStart('#');
            uint v = Convert.ToUInt32(hex, 16);
            if (hex.Length == 6) return Color.FromArgb(255, (int)(v >> 16) & 255, (int)(v >> 8) & 255, (int)v & 255);
            if (hex.Length == 8) return Color.FromArgb((int)(v >> 24) & 255, (int)(v >> 16) & 255, (int)(v >> 8) & 255, (int)v & 255);
        }
        catch { }
        return fallback;
    }

    public Font MakeFont(float px, FontStyle style = FontStyle.Regular)
    {
        foreach (var name in new[] { Font, "Segoe UI Variable Text", "Segoe UI" })
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            try { var f = new Font(name, px, style, GraphicsUnit.Pixel); if (f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return f; f.Dispose(); } catch { }
        }
        return new Font(FontFamily.GenericSansSerif, px, style, GraphicsUnit.Pixel);
    }

    // ---------- loading, saving and watching the file ----------
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, PropertyNameCaseInsensitive = true };
    public static string FilePath => Path.Combine(Settings.Folder, "theme.json");
    public static Theme Current { get; private set; } = new();
    public static event Action Changed;
    static FileSystemWatcher watcher;
    static System.Windows.Forms.Timer debounce;

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath)) Current = JsonSerializer.Deserialize<Theme>(File.ReadAllText(FilePath), Json) ?? new Theme();
            else { Current.Version = CurrentVersion; Save(Current); }
            if (Current.Version < CurrentVersion)
            {
                // version 2: smaller dock icons and the automatic, wallpaper-matched glass look by default
                Current.Version = CurrentVersion; Current.Auto = true; Current.Glass = true;
                Current.DockIcon = 40; Current.DockMagnifyTo = 56; Migrated = true;
                Save(Current);
            }
        }
        catch (Exception ex) { App.LogError(ex); }   // a typo in the file keeps the last good theme
    }

    public const int CurrentVersion = 2;
    public static bool Migrated;
    /// <summary>Tell everything to redraw (after the wallpaper or Windows' light/dark mode changed).</summary>
    public static void RaiseChanged() => Changed?.Invoke();

    public static void Save(Theme t)
    {
        try { Directory.CreateDirectory(Settings.Folder); File.WriteAllText(FilePath, JsonSerializer.Serialize(t, Json)); } catch { }
    }

    public static void Watch(Control ui)
    {
        debounce = new System.Windows.Forms.Timer { Interval = 300 };
        debounce.Tick += (_, _) => { debounce.Stop(); Load(); Changed?.Invoke(); };
        try
        {
            watcher = new FileSystemWatcher(Settings.Folder, "theme.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
            FileSystemEventHandler h = (_, _) => { try { ui.BeginInvoke(new Action(() => { debounce.Stop(); debounce.Start(); })); } catch { } };
            watcher.Changed += h; watcher.Created += h;
            watcher.Renamed += (_, _) => h(null, null);
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { App.LogError(ex); }
    }

    public static void OpenInEditor()
    {
        try { if (!File.Exists(FilePath)) Save(Current); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{FilePath}\"") { UseShellExecute = true }); } catch { }
    }

    /// <summary>A few ready-made looks, picked from the star menu.</summary>
    public static Theme Preset(string name)
    {
        var t = name switch
        {
            "Auto" => new Theme(),
            "Midnight" => new Theme { Auto = false },
            "Ocean" => new Theme { Auto = false, Accent = "#2EC5FF", Bar = "#B40A3350", Dock = "#A80C3A5C", Panel = "#D80A2A44" },
            "Rose" => new Theme { Auto = false, Accent = "#FF6B9A", Bar = "#B4241A22", Dock = "#A82A1C26", Panel = "#D81E1519" },
            "Forest" => new Theme { Auto = false, Accent = "#4CC38A", Bar = "#B4121E18", Dock = "#A8142620", Panel = "#D8101A15" },
            "Light" => new Theme { Auto = false, Accent = "#5B5BF0", Text = "#1B1D26", Bar = "#C8F4F5FA", Dock = "#B8F0F1F7", Panel = "#E2F7F8FC" },
            "Minimal" => new Theme { BarRight = new[] { "clock" }, BarCenter = new string[0], BarLeft = new[] { "logo" }, DockMagnify = false, DockLabels = false, Widget = false, Animations = false },
            _ => new Theme()
        };
        t.Version = CurrentVersion;
        return t;
    }
    public static readonly string[] PresetNames = { "Auto", "Midnight", "Ocean", "Rose", "Forest", "Light", "Minimal" };
}
