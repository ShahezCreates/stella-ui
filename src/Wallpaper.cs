using System;
using System.IO;
using System.Text;
using static Frost.Native;

namespace Frost;

/// <summary>Stella UI uses your own Windows wallpaper. Older versions came with their own pictures:
/// if one of those is still on the desktop, your own wallpaper is put back and the old pictures are deleted.</summary>
public static class Wallpapers
{
    static string Folder => Path.Combine(Settings.Folder, "walls");

    public static string Current()
    {
        var sb = new StringBuilder(520);
        return SystemParametersInfo(0x0073 /*SPI_GETDESKWALLPAPER*/, (uint)sb.Capacity, sb, 0) ? sb.ToString() : "";
    }

    public static void RestoreOwn()
    {
        try
        {
            string now = Current();
            if (now.StartsWith(Folder, StringComparison.OrdinalIgnoreCase))
            {
                var own = App.Settings.OriginalWallpaper;
                if (!string.IsNullOrEmpty(own) && File.Exists(own))
                    SystemParametersInfoStr(0x0014 /*SPI_SETDESKWALLPAPER*/, 0, own, 0x1 | 0x2 /*UPDATEINIFILE | SENDCHANGE*/);
                else App.LogLine("wallpaper: your original wallpaper wasn't found, so the old Stella picture stays until you pick one in Windows settings");
            }
            if (Directory.Exists(Folder) && !Current().StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) { Directory.Delete(Folder, true); App.LogLine("wallpaper: removed the old Stella wallpapers"); }
        }
        catch (Exception ex) { App.LogError(ex); }
    }
}
