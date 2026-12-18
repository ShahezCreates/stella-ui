using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>Stella UI's wallpapers are still pictures, set the normal Windows way:
/// they look the part and cost nothing while you work.</summary>
public static class Wallpapers
{
    public static readonly (string key, string label)[] All =
    {
        ("ice", "Frozen glass"), ("aurora", "Aurora lake"), ("snow", "Snowy night"), ("dusk", "Mountain day"), ("off", "My own wallpaper"),
    };

    static string Folder => Path.Combine(Settings.Folder, "walls");

    public static string Current()
    {
        var sb = new StringBuilder(520);
        return SystemParametersInfo(0x0073 /*SPI_GETDESKWALLPAPER*/, (uint)sb.Capacity, sb, 0) ? sb.ToString() : "";
    }

    public static void Apply(string key)
    {
        try
        {
            var s = App.Settings;
            string now = Current();
            // remember the user's own picture the first time we replace it
            if (string.IsNullOrEmpty(s.OriginalWallpaper) && !now.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) { s.OriginalWallpaper = now; s.Save(); }
            string path;
            if (key == "off") path = s.OriginalWallpaper ?? now;
            else
            {
                Directory.CreateDirectory(Folder);
                path = Path.Combine(Folder, key + ".jpg");
                using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream("Frost.walls." + key + ".jpg"))
                {
                    if (src == null) return;
                    if (!File.Exists(path) || new FileInfo(path).Length != src.Length) { using var dst = File.Create(path); src.CopyTo(dst); }
                }
            }
            if (!string.IsNullOrEmpty(path) && path != now)
                SystemParametersInfoStr(0x0014 /*SPI_SETDESKWALLPAPER*/, 0, path, 0x1 | 0x2 /*UPDATEINIFILE | SENDCHANGE*/);
        }
        catch (Exception ex) { App.LogError(ex); }
    }
}

