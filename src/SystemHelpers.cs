using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;
using static Frost.Native;

namespace Frost;

/// <summary>Hides the Windows taskbar while the dock is in use, and always puts it back.</summary>
public static class Taskbar
{
    static bool hidden;

    static int GetState()
    {
        var abd = new APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<APPBARDATA>() };
        return (int)SHAppBarMessage(ABM_GETSTATE, ref abd).ToUInt32();
    }

    static void SetAutoHide(bool on)
    {
        var abd = new APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<APPBARDATA>(), hWnd = FindWindow("Shell_TrayWnd", null) };
        int st = GetState();
        abd.lParam = new IntPtr(on ? (st | ABS_AUTOHIDE) : (st & ~ABS_AUTOHIDE));
        SHAppBarMessage(ABM_SETSTATE, ref abd);
    }

    static void ShowAll(bool show)
    {
        IntPtr main = FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) ShowWindowAsync(main, show ? SW_SHOWNA : SW_HIDE);
        IntPtr sec = IntPtr.Zero;
        while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            ShowWindowAsync(sec, show ? SW_SHOWNA : SW_HIDE);
    }

    public static void Hide()
    {
        var s = App.Settings;
        if (!hidden)
        {
            hidden = true;
            // talking to Explorer can stall for a moment, so do it off the UI thread
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    s.TaskbarWasAutoHide ??= (GetState() & ABS_AUTOHIDE) != 0;
                    s.Save();
                    SetAutoHide(true);   // the official way to hand the taskbar's space back (Windows 11 sometimes ignores it)
                }
                catch { }
            });
        }
        ShowAll(false);          // keeps it from sliding out over the dock
        FillScreen();
    }

    /// <summary>Called on a timer and whenever Windows changes the work area: Explorer sometimes
    /// shows the taskbar again, or puts its reserved strip back.</summary>
    public static void Reassert() { if (hidden) { ShowAll(false); FillScreen(); } }

    public static Rectangle WorkArea()
    {
        var r = new RECT();
        SystemParametersInfoRect(0x0030 /*SPI_GETWORKAREA*/, 0, ref r, 0);
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    static RECT? savedWorkArea;

    /// <summary>How much of the top of the screen the Stella UI bar uses (0 when the bar is off).</summary>
    public static int TopReserve;

    /// <summary>Maximised windows should fill the whole screen under the top bar: no strip where the
    /// old taskbar was, and no band kept free for the dock (the dock slides out of the way instead).
    /// Explorer sometimes puts its own work area back, so this is called again on a timer.</summary>
    static int fillBusy;
    static readonly System.Collections.Generic.Queue<DateTime> recentFills = new();
    static DateTime fillPausedUntil;

    public static void FillScreen()
    {
        var b = Screen.PrimaryScreen.Bounds; var wa = WorkArea();   // read it fresh; Screen caches it
        var want = new RECT { Left = b.Left, Top = b.Top + TopReserve, Right = b.Right, Bottom = b.Bottom };
        if (wa.Left == want.Left && wa.Top == want.Top && wa.Right == want.Right && wa.Bottom == want.Bottom) return;
        var now = DateTime.Now;
        if (now < fillPausedUntil) return;
        // If Explorer keeps putting its own area back, don't fight it in a loop: back off for a minute.
        while (recentFills.Count > 0 && (now - recentFills.Peek()).TotalSeconds > 30) recentFills.Dequeue();
        if (recentFills.Count >= 10) { fillPausedUntil = now.AddSeconds(60); recentFills.Clear(); App.Mark("work area: backing off"); return; }
        if (System.Threading.Interlocked.Exchange(ref fillBusy, 1) == 1) return;
        recentFills.Enqueue(now);
        savedWorkArea ??= new RECT { Left = wa.Left, Top = wa.Top, Right = wa.Right, Bottom = wa.Bottom };
        // Changing the work area makes Windows message every window. A busy app (a video call, a game)
        // can take seconds to answer, so do it on a worker thread and never block Stella UI itself.
        var t = new System.Threading.Thread(() =>
        {
            try { ApplyWorkArea(want, wa); }
            catch (Exception ex) { App.LogError(ex); }
            finally { System.Threading.Interlocked.Exchange(ref fillBusy, 0); }
        }) { IsBackground = true, Name = "StellaWorkArea" };
        t.Start();
    }

    static void ApplyWorkArea(RECT want, Rectangle oldWa)
    {
        // No "settings changed" broadcast: that makes Explorer recalculate and put its strip straight back.
        // Instead, stretch the maximised windows ourselves.
        SystemParametersInfoRect(0x002F /*SPI_SETWORKAREA*/, 0, ref want, 0);
        RefitMaximised(oldWa, want);
    }

    /// <summary>Stretch windows that are already maximised to the new work area.</summary>
    static void RefitMaximised(Rectangle oldWa, RECT n)
    {
        foreach (var h in AppWindows())
        {
            try
            {
                if (!IsZoomed(h) || !GetWindowRect(h, out var r)) continue;
                int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
                if (!Screen.PrimaryScreen.Bounds.Contains(cx, cy)) continue;
                // keep the invisible frame overhang the window had, apply it to the new area
                int ol = Math.Max(0, oldWa.Left - r.Left), ot = Math.Max(0, oldWa.Top - r.Top);
                int or = Math.Max(0, r.Right - oldWa.Right), ob = Math.Max(0, r.Bottom - oldWa.Bottom);
                int x = n.Left - ol, y = n.Top - ot, w = n.Right + or - x, hgt = n.Bottom + ob - y;
                if (r.Left == x && r.Top == y && r.Right - r.Left == w && r.Bottom - r.Top == hgt) continue;
                SetWindowPos(h, IntPtr.Zero, x, y, w, hgt, 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/ | 0x0200 /*NOOWNERZORDER*/ | 0x4000 /*ASYNCWINDOWPOS*/);
            }
            catch { }
        }
    }

    public static void Restore()
    {
        var s = App.Settings;
        if (savedWorkArea is RECT r)
        {
            var cur = WorkArea();
            savedWorkArea = null;
            SystemParametersInfoRect(0x002F, 0, ref r, 0);
            SendMessageTimeout((IntPtr)0xFFFF, 0x001A, (IntPtr)0x002F, IntPtr.Zero, 0x0002, 300, out _);
            RefitMaximised(cur, r);
        }
        ShowAll(true);
        if (s.TaskbarWasAutoHide != null)
        {
            SetAutoHide(s.TaskbarWasAutoHide.Value);
            s.TaskbarWasAutoHide = null;
            s.Save();
        }
        hidden = false;
    }
}

public static class Startup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool IsEnabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("StellaUI") != null; }
    }
    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key, true) ?? Registry.CurrentUser.CreateSubKey(Key);
        k.DeleteValue("Frost", false);   // old name
        if (on) k.SetValue("StellaUI", $"\"{Environment.ProcessPath}\""); else k.DeleteValue("StellaUI", false);
    }
}

/// <summary>Listens for Explorer restarting (it rebuilds the desktop) so Stella UI can re-attach.</summary>
public class ShellWatcher : NativeWindow, IDisposable
{
    readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    public event Action ExplorerRestarted;
    public event Action<int> HotKey;
    public event Action WorkAreaChanged;
    public ShellWatcher() { CreateHandle(new CreateParams { Caption = "StellaShellWatcher" }); }
    /// <summary>Alt+Space opens the app drawer. If another app already owns it, fall back to Ctrl+Alt+Space.</summary>
    public void RegisterDrawerKey()
    {
        const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000;
        if (!Native.RegisterHotKey(Handle, 1, MOD_ALT | MOD_NOREPEAT, 0x20))
            Native.RegisterHotKey(Handle, 1, MOD_ALT | MOD_CONTROL | MOD_NOREPEAT, 0x20);
        // Ctrl+Alt+S: ask Stella from anywhere
        Native.RegisterHotKey(Handle, 2, MOD_ALT | MOD_CONTROL | MOD_NOREPEAT, 0x53);
        // Ctrl+Alt+M: full-screen music mode
        Native.RegisterHotKey(Handle, 3, MOD_ALT | MOD_CONTROL | MOD_NOREPEAT, 0x4D);
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == taskbarCreated) ExplorerRestarted?.Invoke();
        if (m.Msg == 0x0312) HotKey?.Invoke((int)m.WParam);
        if (m.Msg == 0x001A && (long)m.WParam == 0x002F) WorkAreaChanged?.Invoke();
        base.WndProc(ref m);
    }
    public void Dispose() { try { Native.UnregisterHotKey(Handle, 1); Native.UnregisterHotKey(Handle, 2); Native.UnregisterHotKey(Handle, 3); } catch { } DestroyHandle(); }
}

public static class Prompt
{
    public static string Ask(string title, string text, string initial)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(380, 140), TopMost = true, Font = new Font("Segoe UI", 9.75f),
            BackColor = Color.FromArgb(32, 34, 44), ForeColor = Color.FromArgb(240, 242, 248), AutoScaleMode = AutoScaleMode.Dpi
        };
        var lbl = new Label { Text = text, Left = 16, Top = 14, Width = 348, Height = 36 };
        var box = new TextBox { Text = initial, Left = 16, Top = 54, Width = 348, BackColor = Color.FromArgb(48, 52, 66), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        var ok = new Button { Text = "Save", Left = 196, Top = 96, Width = 80, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(62, 92, 160) };
        var cancel = new Button { Text = "Cancel", Left = 284, Top = 96, Width = 80, DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat };
        f.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        return f.ShowDialog() == DialogResult.OK ? box.Text.Trim() : null;
    }
}

/// <summary>Switches Windows itself (apps, Explorer, Start) to dark mode and puts it back on quit.</summary>
public static class DarkMode
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public static bool IsDark()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
        return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }
    public static void Set(bool dark)
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
        if (dark && App.Settings.OriginalLightApps < 0)
        {
            App.Settings.OriginalLightApps = k.GetValue("AppsUseLightTheme") is int a ? a : 1;
            App.Settings.OriginalLightSystem = k.GetValue("SystemUsesLightTheme") is int b ? b : 1;
        }
        k.SetValue("AppsUseLightTheme", dark ? 0 : Math.Max(1, App.Settings.OriginalLightApps), Microsoft.Win32.RegistryValueKind.DWord);
        k.SetValue("SystemUsesLightTheme", dark ? 0 : Math.Max(0, App.Settings.OriginalLightSystem < 0 ? 1 : App.Settings.OriginalLightSystem), Microsoft.Win32.RegistryValueKind.DWord);
        App.Settings.DarkMode = dark;
        App.Settings.Save();
        Broadcast();
    }
    /// <summary>On quit, put back whatever the user had before Stella UI turned dark mode on.</summary>
    public static void Restore()
    {
        if (!App.Settings.DarkMode || App.Settings.OriginalLightApps < 0 || !App.Settings.RestoreThemeOnQuit) return;
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
        k.SetValue("AppsUseLightTheme", App.Settings.OriginalLightApps, Microsoft.Win32.RegistryValueKind.DWord);
        k.SetValue("SystemUsesLightTheme", App.Settings.OriginalLightSystem, Microsoft.Win32.RegistryValueKind.DWord);
        Broadcast();
    }
    static void Broadcast()
    {
        // tell running apps the theme changed
        Native.SendMessageTimeout((IntPtr)0xFFFF, 0x001A, IntPtr.Zero, "ImmersiveColorSet", 2, 500, out _);
    }
}

/// <summary>A "Stella UI" icon on the desktop. Double-click it to turn Stella UI on, double-click again to turn it off.</summary>
public static class DesktopButton
{
    public static string PathOnDesktop => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Stella UI.lnk");
    public static bool Exists => System.IO.File.Exists(PathOnDesktop);
    public static void Create()
    {
        var t = Type.GetTypeFromProgID("WScript.Shell");
        if (t == null) return;
        dynamic sh = Activator.CreateInstance(t);
        dynamic lnk = sh.CreateShortcut(PathOnDesktop);
        lnk.TargetPath = Environment.ProcessPath;
        lnk.WorkingDirectory = System.IO.Path.GetDirectoryName(Environment.ProcessPath);
        lnk.IconLocation = Environment.ProcessPath + ",0";
        lnk.Description = "Turn Stella UI on or off";
        lnk.Save();
        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(lnk);
        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sh);
    }
    public static void Remove() { try { System.IO.File.Delete(PathOnDesktop); } catch { } }
}
