using System;
using System.Collections.Generic;
using System.Linq;

namespace Frost;

/// <summary>Search that behaves like Windows search: short forms, partial and slightly misspelt names,
/// Settings pages and built-in tools (cmd, PowerShell, Control Panel…), not just exact app names.</summary>
public static class SmartSearch
{
    // name, what it runs, glyph, extra words people type for it
    static readonly (string name, string run, string glyph, string words)[] Builtins =
    {
        ("Command Prompt", "cmd.exe", Icons.Keyboard, "cmd terminal console dos command line prompt"),
        ("PowerShell", "powershell.exe", Icons.Keyboard, "ps pwsh shell terminal console"),
        ("Windows Terminal", "wt.exe", Icons.Keyboard, "wt terminal console"),
        ("Run", "shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}", Icons.Send, "run dialog win r"),
        ("Control Panel", "control.exe", Icons.Sliders, "cp control panel"),
        ("Task Manager", "taskmgr.exe", Icons.Chip, "tm taskmgr processes kill end task performance"),
        ("File Explorer", "explorer.exe", Icons.Grid, "files folders explorer fe my computer this pc"),
        ("This PC", "shell:MyComputerFolder", Icons.Disk, "my computer drives disks c drive"),
        ("Downloads", "shell:Downloads", Icons.Disk, "dl downloads folder"),
        ("Documents", "shell:Personal", Icons.Disk, "docs documents folder"),
        ("Recycle Bin", "shell:RecycleBinFolder", Icons.Close, "trash bin deleted"),
        ("Registry Editor", "regedit.exe", Icons.Gear, "regedit registry"),
        ("Device Manager", "devmgmt.msc", Icons.Chip, "devmgmt devices drivers hardware dm"),
        ("Disk Management", "diskmgmt.msc", Icons.Disk, "diskmgmt partitions drives format"),
        ("Services", "services.msc", Icons.Gear, "services msc"),
        ("Event Viewer", "eventvwr.msc", Icons.Info, "eventvwr logs events errors"),
        ("System Information", "msinfo32.exe", Icons.Info, "msinfo specs system info hardware"),
        ("Snipping Tool", "ms-screenclip:", Icons.Snip, "snip screenshot screen capture print screen ss"),
        ("Calculator", "calc.exe", Icons.Grid, "calc calculator"),
        ("Notepad", "notepad.exe", Icons.Brush, "np notepad text editor"),
        ("Paint", "mspaint.exe", Icons.Brush, "paint mspaint draw"),
        ("Character Map", "charmap.exe", Icons.Keyboard, "charmap symbols special characters"),
        ("On-Screen Keyboard", "osk.exe", Icons.Keyboard, "osk keyboard"),
        ("Remote Desktop", "mstsc.exe", Icons.Display, "rdp mstsc remote"),
        ("Disk Cleanup", "cleanmgr.exe", Icons.Disk, "cleanmgr clean junk temp free space"),
        ("System Configuration", "msconfig.exe", Icons.Gear, "msconfig boot startup"),
        ("Resource Monitor", "resmon.exe", Icons.Chip, "resmon resources"),
        ("DirectX Diagnostic", "dxdiag.exe", Icons.Chip, "dxdiag gpu graphics directx"),
        // ---- Settings pages ----
        ("Settings", "ms-settings:", Icons.Gear, "settings preferences options"),
        ("Wi-Fi settings", "ms-settings:network-wifi", Icons.Wifi, "wifi wi-fi wireless internet network wlan"),
        ("Network & internet", "ms-settings:network", Icons.Globe, "network internet ethernet proxy vpn ip"),
        ("VPN settings", "ms-settings:network-vpn", Icons.Shield, "vpn"),
        ("Mobile hotspot", "ms-settings:network-mobilehotspot", Icons.Hotspot, "hotspot tethering share internet"),
        ("Airplane mode", "ms-settings:network-airplanemode", Icons.Plane, "airplane flight mode"),
        ("Bluetooth & devices", "ms-settings:bluetooth", Icons.Bluetooth, "bluetooth bt devices pair headphones earbuds airpods mouse"),
        ("Printers & scanners", "ms-settings:printers", Icons.Project, "printer scanner print"),
        ("Mouse settings", "ms-settings:mousetouchpad", Icons.Pin, "mouse cursor pointer scroll"),
        ("Touchpad settings", "ms-settings:devices-touchpad", Icons.Pin, "touchpad trackpad gestures"),
        ("Display settings", "ms-settings:display", Icons.Display, "display screen resolution scale monitor brightness hdr refresh rate"),
        ("Night light", "ms-settings:nightlight", Icons.Night, "night light blue light"),
        ("Sound settings", "ms-settings:sound", Icons.Speaker, "sound audio volume speakers output input microphone mic"),
        ("Notifications", "ms-settings:notifications", Icons.Bell, "notifications focus do not disturb dnd"),
        ("Power & battery", "ms-settings:powersleep", Icons.Power, "power battery sleep saver energy"),
        ("Battery saver", "ms-settings:batterysaver", Icons.Leaf, "battery saver"),
        ("Storage", "ms-settings:storagesense", Icons.Disk, "storage disk space cleanup"),
        ("Clipboard settings", "ms-settings:clipboard", Icons.Grid, "clipboard history copy paste"),
        ("About this PC", "ms-settings:about", Icons.Info, "about pc specs rename computer name ram processor"),
        ("Personalisation", "ms-settings:personalization", Icons.Brush, "personalize personalization theme wallpaper background colors colours"),
        ("Background", "ms-settings:personalization-background", Icons.Brush, "wallpaper background"),
        ("Colours", "ms-settings:colors", Icons.Brush, "colors colours accent dark mode light mode"),
        ("Lock screen settings", "ms-settings:lockscreen", Icons.Lock, "lock screen"),
        ("Taskbar settings", "ms-settings:taskbar", Icons.Grid, "taskbar"),
        ("Fonts", "ms-settings:fonts", Icons.Keyboard, "fonts"),
        ("Installed apps", "ms-settings:appsfeatures", Icons.Grid, "apps uninstall remove programs installed add remove"),
        ("Default apps", "ms-settings:defaultapps", Icons.Grid, "default apps browser"),
        ("Startup apps", "ms-settings:startupapps", Icons.Power, "startup apps boot"),
        ("Accounts", "ms-settings:yourinfo", Icons.Person, "account profile user microsoft"),
        ("Sign-in options", "ms-settings:signinoptions", Icons.Lock, "password pin sign in windows hello fingerprint face"),
        ("Date & time", "ms-settings:dateandtime", Icons.Clock, "date time clock timezone time zone"),
        ("Language & region", "ms-settings:regionlanguage", Icons.Globe, "language region keyboard layout"),
        ("Typing settings", "ms-settings:typing", Icons.Keyboard, "typing autocorrect"),
        ("Gaming", "ms-settings:gaming-gamebar", Icons.Display, "game bar gaming xbox"),
        ("Accessibility", "ms-settings:easeofaccess", Icons.Person, "accessibility ease of access narrator magnifier"),
        ("Privacy & security", "ms-settings:privacy", Icons.Shield, "privacy security permissions"),
        ("Location settings", "ms-settings:privacy-location", Icons.Pin, "location gps"),
        ("Camera settings", "ms-settings:privacy-webcam", Icons.Display, "camera webcam"),
        ("Windows Security", "windowsdefender:", Icons.Shield, "defender antivirus virus security firewall"),
        ("Windows Update", "ms-settings:windowsupdate", Icons.Refresh, "update updates windows update upgrade"),
        ("Recovery", "ms-settings:recovery", Icons.Refresh, "recovery reset restore"),
        ("Activation", "ms-settings:activation", Icons.Shield, "activation product key"),
        ("Multitasking", "ms-settings:multitasking", Icons.Grid, "snap multitasking virtual desktops"),
        ("Projecting / second screen", "ms-settings:project", Icons.Project, "project second screen extend duplicate"),
    };

    static List<AppEntry> extras;
    public static List<AppEntry> Extras => extras ??= Builtins.Select(b => new AppEntry { name = b.name, id = "run:" + b.run, Glyph = b.glyph, Keywords = b.words }).ToList();

    // common short forms for apps people install
    static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vs"] = "visual studio", ["vsc"] = "visual studio code", ["vscode"] = "visual studio code", ["code"] = "visual studio code",
        ["ps"] = "powershell", ["wa"] = "whatsapp", ["insta"] = "instagram", ["yt"] = "youtube", ["fb"] = "facebook",
        ["word"] = "word", ["ppt"] = "powerpoint", ["xl"] = "excel", ["xls"] = "excel", ["ms"] = "microsoft",
        ["chrome"] = "google chrome", ["gc"] = "google chrome", ["ff"] = "firefox", ["edge"] = "microsoft edge",
        ["obs"] = "obs studio", ["ae"] = "after effects", ["pr"] = "premiere", ["psd"] = "photoshop", ["ai"] = "illustrator",
        ["tg"] = "telegram", ["dc"] = "discord", ["sp"] = "spotify", ["np"] = "notepad", ["calc"] = "calculator",
    };

    /// <summary>How well a name (plus its extra words) matches what was typed. 0 means no match.</summary>
    public static int Score(AppEntry a, string q)
    {
        if (q.Length == 0) return 1;
        string n = a.name.ToLowerInvariant();
        int best = ScoreText(n, q);
        if (Aliases.TryGetValue(q, out var full)) { if (n.Contains(full)) best = Math.Max(best, 950 - n.Length); }
        if (!string.IsNullOrEmpty(a.Keywords))
            foreach (var w in a.Keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (w == q) best = Math.Max(best, 900);
                else if (w.StartsWith(q)) best = Math.Max(best, 520);
                else if (q.Length >= 4 && w.Length >= 4 && Near(w, q)) best = Math.Max(best, 260);
            }
        // multi-word queries: every word must hit somewhere
        if (best == 0 && q.Contains(' '))
        {
            var parts = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string hay = n + " " + (a.Keywords ?? "");
            if (parts.All(p => hay.Contains(p))) best = 400;
        }
        if (a.id?.StartsWith("run:") == true && best > 0) best -= 30;   // real apps first when both match
        return best;
    }

    static int ScoreText(string n, string q)
    {
        if (n == q) return 1100;
        if (n.StartsWith(q)) return 1000 - n.Length;
        var words = n.Split(new[] { ' ', '-', '_', '.', '&', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return 0;
        if (words.Any(w => w.StartsWith(q))) return 700 - n.Length;
        string initials = string.Concat(words.Select(w => w[0]));
        if (initials.StartsWith(q) && q.Length >= 2) return 650;
        if (n.Contains(q)) return 450;
        // letters in order, like "ntpd" for notepad or "gchr" for google chrome
        if (q.Length >= 3 && Subsequence(n.Replace(" ", ""), q)) return 300 - (n.Length - q.Length);
        // one typo, like "spotfy" or "chorme"
        if (q.Length >= 4 && words.Any(w => w.Length >= 4 && Near(w.Length > q.Length + 1 ? w[..(q.Length + 1)] : w, q))) return 220;
        return 0;
    }

    static bool Subsequence(string n, string q) { int j = 0; foreach (char c in n) if (j < q.Length && c == q[j]) j++; return j == q.Length; }

    /// <summary>Within one edit (or a swapped pair) of each other.</summary>
    static bool Near(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        int la = a.Length, lb = b.Length;
        var d = new int[la + 1, lb + 1];
        for (int i = 0; i <= la; i++) d[i, 0] = i;
        for (int j = 0; j <= lb; j++) d[0, j] = j;
        for (int i = 1; i <= la; i++)
            for (int j = 1; j <= lb; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[la, lb] <= 1;
    }

    public static void Run(string target)
    {
        try
        {
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) System.Diagnostics.Process.Start("explorer.exe", target);
            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex) { App.LogError(ex); }
    }
}
