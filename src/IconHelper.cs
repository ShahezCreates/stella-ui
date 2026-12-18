using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Frost;

/// <summary>Gets large (up to 256px) icons for files, folders and shortcuts from the Windows shell.</summary>
public static class IconHelper
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHSTOCKICONINFO
    {
        public uint cbSize; public IntPtr hIcon; public int iSysImageIndex; public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO psfi, uint cb, uint flags);
    [DllImport("shell32.dll")] static extern int SHGetStockIconInfo(uint siid, uint flags, ref SHSTOCKICONINFO psii);
    [DllImport("shell32.dll", EntryPoint = "#727")] static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
        [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        [PreserveSig] int Draw(IntPtr pimldp);
        [PreserveSig] int Remove(int i);
        [PreserveSig] int GetIcon(int i, int flags, ref IntPtr picon);
    }

    const uint SHGFI_SYSICONINDEX = 0x4000;
    const int SHIL_EXTRALARGE = 2, SHIL_JUMBO = 4;

    public static Bitmap Load(DockItem item)
    {
        try
        {
            if (item.Kind == "recycle") return FromIndex(StockIndex(31 /*SIID_RECYCLER*/));
            if (item.IconPath != null && item.IconPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && File.Exists(item.IconPath))
                using (var f = new Bitmap(item.IconPath)) return new Bitmap(f);
            string src = !string.IsNullOrEmpty(item.IconPath) && (File.Exists(item.IconPath) || Directory.Exists(item.IconPath)) ? item.IconPath : item.Path;
            var info = new SHFILEINFO();
            SHGetFileInfo(src, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_SYSICONINDEX);
            return FromIndex(info.iIcon);
        }
        catch { return null; }
    }

    static int StockIndex(uint siid)
    {
        var s = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
        SHGetStockIconInfo(siid, 0x4000 /*SHGSI_SYSICONINDEX*/, ref s);
        return s.iSysImageIndex;
    }

    public static Bitmap FromSystemIndex(int index) => FromIndex(index);

    static Bitmap FromIndex(int index)
    {
        var jumbo = FromList(SHIL_JUMBO, index);
        if (jumbo != null)
        {
            // Apps that only ship small icons come back as a little icon in the corner of a
            // 256px square; use the 48px version for those instead.
            var used = ContentBounds(jumbo);
            if (used.Width > 64 || used.Height > 64) return jumbo;
            jumbo.Dispose();
        }
        return FromList(SHIL_EXTRALARGE, index);
    }

    static Bitmap FromList(int list, int index)
    {
        var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
        if (SHGetImageList(list, ref iid, out var il) != 0 || il == null) return null;
        IntPtr hIcon = IntPtr.Zero;
        il.GetIcon(index, 0x1 /*ILD_TRANSPARENT*/, ref hIcon);
        if (hIcon == IntPtr.Zero) return null;
        try { return IconToArgb(hIcon); } finally { Native.DestroyIcon(hIcon); }
    }

    // Icon.ToBitmap() loses alpha for some icons; read the colour bitmap directly instead.
    static Bitmap IconToArgb(IntPtr hIcon)
    {
        using var ico = Icon.FromHandle(hIcon);
        var bmp = ico.ToBitmap();
        if (bmp.PixelFormat != PixelFormat.Format32bppArgb)
        {
            var b2 = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b2)) g.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);
            bmp.Dispose(); bmp = b2;
        }
        return bmp;
    }

    static Rectangle ContentBounds(Bitmap b)
    {
        int minX = b.Width, minY = b.Height, maxX = -1, maxY = -1;
        var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[data.Stride];
            for (int y = 0; y < b.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (int x = 0; x < b.Width; x++)
                    if (row[x * 4 + 3] > 8) { if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y; }
            }
        }
        finally { b.UnlockBits(data); }
        return maxX < 0 ? Rectangle.Empty : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
    }

    /// <summary>Crops away transparent margins so every dock icon fills its square nicely.</summary>
    public static Bitmap Trim(Bitmap b)
    {
        var r = ContentBounds(b);
        if (r.IsEmpty) return b;
        int side = Math.Max(r.Width, r.Height);
        var outB = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(outB))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(b, new Rectangle((side - r.Width) / 2, (side - r.Height) / 2, r.Width, r.Height), r, GraphicsUnit.Pixel);
        }
        return outB;
    }

    // ---------- shortcut (.lnk) target ----------
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
    }
    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
    }

    public static string ResolveShortcut(string lnk)
    {
        try
        {
            var link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(lnk, 0);
            var sb = new StringBuilder(520);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            return sb.ToString();
        }
        catch { return null; }
    }
}
