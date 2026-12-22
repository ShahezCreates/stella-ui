using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Frost;

/// <summary>Pressing the Windows key on its own opens Stella's app drawer instead of Start.
/// Windows-key shortcuts (Win+E, Win+D, Win+Shift+S, ...) keep working as normal.
/// The keyboard hook lives on its own thread, so typing never waits on Stella UI's drawing.</summary>
public static class WinKey
{
    delegate IntPtr Proc(int code, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct KBD { public uint vk, scan, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint msg; public IntPtr w, l; public uint time; public int x, y; }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, Proc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

    static readonly IntPtr Magic = (IntPtr)0x5745_4C4C;
    static Proc proc;              // kept alive so the GC doesn't collect the callback
    static IntPtr hook;
    static uint threadId;
    static bool winDown, used;
    static Control ui;
    public static event Action Pressed;
    public static event Action StartCaught;

    public static void Start(Control uiThread)
    {
        if (hook != IntPtr.Zero || threadId != 0) return;
        ui = uiThread;
        var t = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            proc = Hook;
            hook = SetWindowsHookEx(13 /*WH_KEYBOARD_LL*/, proc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) { threadId = 0; return; }
            while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) { }
            UnhookWindowsHookEx(hook); hook = IntPtr.Zero; threadId = 0;
        }) { IsBackground = true, Name = "StellaWinKey" };
        t.Start();
    }

    public static void Stop()
    {
        if (threadId != 0) PostThreadMessage(threadId, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero);
    }

    static IntPtr Hook(int code, IntPtr w, IntPtr l)
    {
        try
        {
            // Alt+F4: grab the window's picture before it closes, for the close animation
            if (code >= 0 && w.ToInt32() == 0x104 && Marshal.ReadInt32(l) == 0x73)
                WindowFx.AboutToClose(ui);
        }
        catch { }
        try
        {
            if (code >= 0 && App.Settings?.WinKeyOpensDrawer == true)
            {
                var k = Marshal.PtrToStructure<KBD>(l);
                bool injected = (k.flags & 0x10) != 0 && k.extra == Magic;   // skip only the keys we send ourselves
                int msg = w.ToInt32();
                bool down = msg == 0x100 || msg == 0x104, up = msg == 0x101 || msg == 0x105;
                bool isWin = k.vk == 0x5B || k.vk == 0x5C;
                if (!injected)
                {
                    if (isWin && down) { if (!winDown) { winDown = true; used = false; } }
                    else if (isWin && up)
                    {
                        bool alone = winDown && !used;
                        winDown = false;
                        if (alone)
                        {
                            // Swallow this key-up and replay it behind an unused key, so Windows sees a
                            // "shortcut" and doesn't open Start. Then open the drawer.
                            Send(0xE8, false); Send(0xE8, true); Send((ushort)k.vk, true);
                            try { ui?.BeginInvoke(new Action(() => Pressed?.Invoke())); } catch { }
                            return (IntPtr)1;
                        }
                    }
                    else if (down && winDown) used = true;
                }
            }
        }
        catch { }
        return CallNextHookEx(hook, code, w, l);
    }

    static IntPtr lastFg; static bool lastWasStart; static readonly System.Collections.Generic.Dictionary<uint, string> procNames = new();
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    /// <summary>Back-up plan, checked every 80 ms: the Windows taskbar is hidden, so if Start shows up anyway
    /// it came from the Windows key. Close it and open Stella's drawer instead.</summary>
    public static void CatchStart()
    {
        if (App.Settings?.WinKeyOpensDrawer != true) return;
        IntPtr fg = GetForegroundWindow();
        if (fg == lastFg) return;
        lastFg = fg;
        bool isStart = false;
        try
        {
            GetWindowThreadProcessId(fg, out uint pid);
            if (!procNames.TryGetValue(pid, out var name))
            {
                try { name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { name = ""; }
                if (procNames.Count > 300) procNames.Clear();
                procNames[pid] = name;
            }
            isStart = name.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase);
        }
        catch { }
        if (isStart && !lastWasStart)
        {
            App.Mark("Start opened: closing it, opening the drawer");
            Send(0x1B, false); Send(0x1B, true);   // Esc closes Start
            StartCaught?.Invoke();
        }
        lastWasStart = isStart;
    }

    static void Send(ushort vk, bool up)
    {
        var i = new INPUT[1];
        i[0].type = 1; /*INPUT_KEYBOARD*/
        i[0].ki = new KEYBDINPUT { extra = Magic, wVk = vk, dwFlags = (up ? 2u : 0u) | (vk == 0x5B || vk == 0x5C ? 1u : 0u) };
        SendInput(1, i, Marshal.SizeOf<INPUT>());
    }
}
