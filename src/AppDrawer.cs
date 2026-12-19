using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

public class AppEntry
{
    public string name { get; set; }
    public string id { get; set; }      // parsing name inside shell:AppsFolder
    public string icon { get; set; }    // file name under web/icons
    [System.Text.Json.Serialization.JsonIgnore] public string Glyph { get; set; }     // line icon for Settings pages and tools
    [System.Text.Json.Serialization.JsonIgnore] public string Keywords { get; set; }  // other words that find it
}

/// <summary>Every app Windows knows about (the same list as Start's "All apps"),
/// including Store apps, with icons saved for the drawer.</summary>
public static class AppCatalog
{
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attrs);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }
    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out IShellItem item, out uint fetched);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem item);
    [DllImport("shell32.dll")] static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object obj, out IntPtr pidl);
    [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);
    [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(IntPtr pidl, uint attr, ref SHFILEINFO psfi, uint cb, uint flags);

    public static string IconFolder => Path.Combine(Settings.Folder, "icons");
    static string CacheFile => Path.Combine(Settings.Folder, "apps.json");
    public static List<AppEntry> Apps { get; private set; } = new();
    static DateTime scannedAt = DateTime.MinValue;
    static bool scanning;
    public static event Action Updated;

    public static void LoadCache()
    {
        try { if (File.Exists(CacheFile)) Apps = JsonSerializer.Deserialize<List<AppEntry>>(File.ReadAllText(CacheFile)) ?? new(); } catch { }
    }

    /// <summary>Re-reads the app list on a background thread (shell objects need an STA thread).</summary>
    public static void ScanInBackground(Control ui, bool force = false)
    {
        if (scanning || (!force && (DateTime.Now - scannedAt).TotalMinutes < 10)) return;
        scanning = true;
        var t = new Thread(() =>
        {
            List<AppEntry> list = null;
            try
            {
                // names first (fast), so the drawer fills right away; icons follow
                list = Scan(withIcons: false);
                if (list.Count == 0) list = ScanViaShellApp();
                var quick = list;
                if (quick.Count > 0 && Apps.Count == 0)
                    ui.BeginInvoke(new Action(() => { Apps = quick; Updated?.Invoke(); }));
                var full = Scan(withIcons: true);
                if (full.Count > 0) list = full;
                else foreach (var a in list) a.icon = IconForId(a.id);
                App.Mark($"apps found: {list.Count}");
            }
            catch (Exception ex) { App.LogError(ex); }
            try
            {
                ui.BeginInvoke(new Action(() =>
                {
                    scanning = false; scannedAt = DateTime.Now;
                    if (list != null && list.Count > 0)
                    {
                        Apps = list;
                        try { File.WriteAllText(CacheFile, JsonSerializer.Serialize(list)); } catch { }
                        Updated?.Invoke();
                    }
                }));
            }
            catch { scanning = false; }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    static List<AppEntry> Scan(bool withIcons)
    {
        Directory.CreateDirectory(IconFolder);
        var result = new List<AppEntry>();
        var iidItem = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref iidItem, out var folder) != 0 || folder == null) return result;
        var bhid = new Guid("94f60519-2850-4924-aa5a-d15e84868039");
        var iidEnum = typeof(IEnumShellItems).GUID;
        if (folder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out var pEnum) != 0) return result;
        var en = (IEnumShellItems)Marshal.GetObjectForIUnknown(pEnum);
        Marshal.Release(pEnum);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (en.Next(1, out var item, out uint got) == 0 && got == 1)
        {
            try
            {
                string name = Str(item, 0 /*SIGDN_NORMALDISPLAY*/);
                string id = Str(item, 0x80018001 /*SIGDN_PARENTRELATIVEPARSING*/);
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                string low = name.ToLowerInvariant();
                if (low.StartsWith("uninstall") || low.Contains("readme") || low.EndsWith(" help") || low.Contains("release notes") || id.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(name)) continue;
                string iconFile = Hash(id) + ".png";
                string iconPath = Path.Combine(IconFolder, iconFile);
                if (withIcons && !File.Exists(iconPath)) SaveIcon(item, iconPath);
                result.Add(new AppEntry { name = name, id = id, icon = File.Exists(iconPath) ? iconFile : null });
            }
            catch { }
            finally { Marshal.ReleaseComObject(item); }
        }
        return result.OrderBy(a => a.name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Second way to list apps, through the Shell's scripting object, in case the first finds nothing.</summary>
    static List<AppEntry> ScanViaShellApp()
    {
        var result = new List<AppEntry>();
        try
        {
            var t = Type.GetTypeFromProgID("Shell.Application");
            dynamic sh = Activator.CreateInstance(t);
            dynamic folder = sh.NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}");
            if (folder == null) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (dynamic it in folder.Items())
            {
                try
                {
                    string name = it.Name, id = it.Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id) || !seen.Add(name)) continue;
                    string low = name.ToLowerInvariant();
                    if (low.StartsWith("uninstall") || low.Contains("readme") || low.EndsWith(" help")) continue;
                    result.Add(new AppEntry { name = name, id = id });
                }
                catch { }
            }
        }
        catch (Exception ex) { App.LogError(ex); }
        return result.OrderBy(a => a.name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string IconForId(string id)
    {
        try
        {
            string iconFile = Hash(id) + ".png", iconPath = Path.Combine(IconFolder, iconFile);
            if (!File.Exists(iconPath))
            {
                var iid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName("shell:AppsFolder\\" + id, IntPtr.Zero, ref iid, out var item) == 0 && item != null)
                {
                    try { SaveIcon(item, iconPath); } finally { Marshal.ReleaseComObject(item); }
                }
            }
            return File.Exists(iconPath) ? iconFile : null;
        }
        catch { return null; }
    }

    static string Str(IShellItem item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out var p) != 0 || p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); } finally { CoTaskMemFree(p); }
    }

    static void SaveIcon(IShellItem item, string path)
    {
        if (SHGetIDListFromObject(item, out var pidl) != 0) return;
        try
        {
            var info = new SHFILEINFO();
            SHGetFileInfo(pidl, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x4000 /*SYSICONINDEX*/ | 0x8 /*PIDL*/);
            using var bmp = IconHelper.FromSystemIndex(info.iIcon);
            if (bmp == null) return;
            using var trimmed = IconHelper.Trim(new Bitmap(bmp));
            using var outB = new Bitmap(96, 96, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(outB)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(trimmed, 0, 0, 96, 96); }
            outB.Save(path, ImageFormat.Png);
        }
        finally { ILFree(pidl); }
    }

    static string Hash(string s)
    {
        var h = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(h, 0, 8).ToLowerInvariant();
    }

    public static void Launch(string id)
    {
        if (id.StartsWith("run:")) { SmartSearch.Run(id[4..]); return; }
        try { System.Diagnostics.Process.Start("explorer.exe", "shell:AppsFolder\\" + id); }
        catch (Exception ex) { App.LogError(ex); }
    }
}

/// <summary>Full-screen app drawer with search, over a blurred copy of the screen.</summary>
