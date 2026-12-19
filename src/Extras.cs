using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace Frost;

// ======================================================================
//  GPU load, read from the same Windows counters Task Manager uses.
//  Only sampled while Stella Center is open (reading them isn't free).
// ======================================================================
public static class GpuSampler
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string src, IntPtr user, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr c, uint fmt, ref uint size, out uint count, IntPtr buf);
    [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr q);

    static IntPtr query, counter;
    static int busy;
    public static double? Load { get; private set; }

    /// <summary>Takes one reading in the background; the value shows up in <see cref="Load"/>.</summary>
    public static void Sample()
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return;
        Task.Run(() =>
        {
            try
            {
                if (query == IntPtr.Zero)
                {
                    if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return; }
                    if (PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out counter) != 0) { PdhCloseQuery(query); query = IntPtr.Zero; return; }
                    PdhCollectQueryData(query);
                    Thread.Sleep(400);
                }
                if (PdhCollectQueryData(query) != 0) return;
                uint size = 0;
                int rc = PdhGetFormattedCounterArray(counter, 0x200 /*DOUBLE*/ | 0x8000 /*NOCAP100*/, ref size, out uint n, IntPtr.Zero);
                if (size == 0) { Load = 0; return; }
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    rc = PdhGetFormattedCounterArray(counter, 0x200 | 0x8000, ref size, out n, buf);
                    if (rc != 0) return;
                    var perType = new Dictionary<string, double>();
                    int item = IntPtr.Size + 16;   // name pointer, status (+pad), double
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr p = buf + i * item;
                        string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p)) ?? "";
                        uint status = (uint)Marshal.ReadInt32(p + IntPtr.Size);
                        if (status > 1) continue;
                        double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p + IntPtr.Size + 8));
                        int at = name.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
                        string type = at >= 0 ? name[(at + 8)..] : "other";
                        perType[type] = perType.GetValueOrDefault(type) + v;
                    }
                    Load = perType.Count == 0 ? 0 : Math.Clamp(perType.Values.Max(), 0, 100);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { }
            finally { Interlocked.Exchange(ref busy, 0); }
        });
    }
}

// ======================================================================
//  Volume for each app that's playing sound (the Windows volume mixer)
// ======================================================================
public static class AppVolumes
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr ctl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr vol);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetSession(int i, out IAudioSessionControl2 s);
    }
    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName(string n, ref Guid ctx);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string p);
        [PreserveSig] int SetIconPath(string p, ref Guid ctx);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    public class Entry { public string Key, Name; public uint Pid; public float Level; public bool Muted; }
    static readonly Dictionary<uint, string> names = new();

    static List<(Entry e, ISimpleAudioVolume v)> Sessions()
    {
        var list = new List<(Entry, ISimpleAudioVolume)>();
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (en.GetDefaultAudioEndpoint(0, 1, out var dev) != 0 || dev == null) return list;
            var iid = typeof(IAudioSessionManager2).GUID;
            if (dev.Activate(ref iid, 23, IntPtr.Zero, out var o) != 0 || o is not IAudioSessionManager2 mgr) return list;
            if (mgr.GetSessionEnumerator(out var se) != 0 || se == null) return list;
            se.GetCount(out int n);
            var seen = new HashSet<string>();
            for (int i = 0; i < n; i++)
            {
                if (se.GetSession(i, out var ctl) != 0 || ctl == null) continue;
                ctl.GetState(out int state);
                if (state == 2 /*expired*/) continue;
                ctl.GetProcessId(out uint pid);
                bool system = ctl.IsSystemSoundsSession() == 0;
                string name = system ? "System sounds" : NameOf(pid);
                if (name == null) continue;
                if (ctl is not ISimpleAudioVolume vol) continue;
                string key = system ? "system" : name.ToLowerInvariant();
                if (!seen.Add(key)) continue;
                vol.GetMasterVolume(out float lvl); vol.GetMute(out bool muted);
                list.Add((new Entry { Key = key, Name = name, Pid = pid, Level = lvl, Muted = muted }, vol));
            }
        }
        catch { }
        return list;
    }

    static string NameOf(uint pid)
    {
        if (pid == 0) return null;
        if (names.TryGetValue(pid, out var n)) return n;
        try
        {
            var p = Process.GetProcessById((int)pid);
            try { n = p.MainModule?.FileVersionInfo.FileDescription; } catch { }
            if (string.IsNullOrWhiteSpace(n)) n = p.ProcessName;
        }
        catch { n = null; }
        if (names.Count > 100) names.Clear();
        names[pid] = n;
        return n;
    }

    public static List<Entry> List() => Sessions().Select(x => x.e).OrderBy(e => e.Key == "system" ? 1 : 0).ThenBy(e => e.Name).ToList();

    public static void Set(string key, float level)
    {
        foreach (var (e, v) in Sessions()) if (e.Key == key) { var g = Guid.Empty; v.SetMasterVolume(Math.Clamp(level, 0, 1), ref g); if (level > 0) v.SetMute(false, ref g); }
    }

    public static void ToggleMute(string key)
    {
        foreach (var (e, v) in Sessions()) if (e.Key == key) { var g = Guid.Empty; v.SetMute(!e.Muted, ref g); }
    }
}

// ======================================================================
//  Small system switches for Stella Center's Home tab
// ======================================================================
public static class Switches
{
    // ---- Night light: Windows keeps its on/off state in a small binary value ----
    const string NightKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    public static bool? NightLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(NightKey);
            if (k?.GetValue("Data") is byte[] d && d.Length > 18) return d[18] == 0x15;
        }
        catch { }
        return null;
    }

    /// <summary>Flips night light. Returns false if the stored value isn't in the shape we know (then open Settings instead).</summary>
    public static bool ToggleNightLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(NightKey, true);
            if (k?.GetValue("Data") is not byte[] d || d.Length < 25) return false;
            bool on = d[18] == 0x15;
            List<byte> n = d.ToList();
            if (on) { if (n[23] != 0x10 || n[24] != 0x00) return false; n.RemoveRange(23, 2); n[18] = 0x13; }
            else { if (d[18] != 0x13) return false; n.InsertRange(23, new byte[] { 0x10, 0x00 }); n[18] = 0x15; }
            for (int i = 10; i < 15; i++) { if (n[i] != 0xFF) { n[i]++; break; } }   // newer timestamp, so Windows applies it
            k.SetValue("Data", n.ToArray(), RegistryValueKind.Binary);
            return true;
        }
        catch { return false; }
    }

    // ---- Battery saver: read-only (Windows doesn't let apps switch it) ----
    [StructLayout(LayoutKind.Sequential)] struct SYSTEM_POWER_STATUS { public byte AC, Flag, Percent, SaverStatus; public int Life, Full; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
    public static bool? BatterySaver() => GetSystemPowerStatus(out var s) && s.Flag != 128 ? s.SaverStatus == 1 : null;

    // ---- Airplane mode: every radio off, or back on ----
    public static async Task<bool?> AirplaneAsync()
    {
        try
        {
            var all = await Radio.GetRadiosAsync();
            if (all.Count == 0) return null;
            return all.All(r => r.State != RadioState.On);
        }
        catch { return null; }
    }

    public static async Task<bool> SetAirplaneAsync(bool on)
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return false;
            foreach (var r in await Radio.GetRadiosAsync())
                if (await r.SetStateAsync(on ? RadioState.Off : RadioState.On) != RadioAccessStatus.Allowed) return false;
            return true;
        }
        catch { return false; }
    }

    // ---- Windows' own minimise / maximise animations ----
    [StructLayout(LayoutKind.Sequential)] struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiAnim(uint a, uint p, ref ANIMATIONINFO v, uint ini);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiBool(uint a, uint p, IntPtr v, uint ini);

    /// <summary>Makes sure windows animate when they open, close, minimise and maximise (it's often switched off for speed).
    /// Returns what it was before, so it can be put back.</summary>
    public static int EnableWindowAnimations()
    {
        try
        {
            var ai = new ANIMATIONINFO { cbSize = 8 };
            SpiAnim(0x0048 /*SPI_GETANIMATION*/, 8, ref ai, 0);
            int before = ai.iMinAnimate;
            if (before == 0) { ai.iMinAnimate = 1; SpiAnim(0x0049 /*SPI_SETANIMATION*/, 8, ref ai, 0x1 | 0x2); }
            return before;
        }
        catch { return -1; }
    }

    public static int GetMinAnimate()
    {
        try { var ai = new ANIMATIONINFO { cbSize = 8 }; return SpiAnim(0x0048, 8, ref ai, 0) ? ai.iMinAnimate : -1; } catch { return -1; }
    }

    /// <summary>Turns Windows' own minimise / maximise / open / close animations on (1) or off (0).</summary>
    public static void SetMinAnimate(int v)
    {
        if (v < 0) return;
        try
        {
            var ai = new ANIMATIONINFO { cbSize = 8 };
            SpiAnim(0x0048, 8, ref ai, 0);
            if (ai.iMinAnimate == v) return;
            ai.iMinAnimate = v; SpiAnim(0x0049, 8, ref ai, 0x1 | 0x2);
        }
        catch { }
    }

    public static void RestoreWindowAnimations(int before)
    {
        if (before != 0) return;   // we only ever switch it on
        try { var ai = new ANIMATIONINFO { cbSize = 8, iMinAnimate = 0 }; SpiAnim(0x0049, 8, ref ai, 0x1 | 0x2); } catch { }
    }

    public static void Open(string target) { try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { } }

    /// <summary>Presses a Windows-key shortcut (Win+K casts, Win+P projects) for the user.</summary>
    public static void WinShortcut(byte key)
    {
        Native.keybd_event(0x5B, 0, 1, UIntPtr.Zero); Native.keybd_event(key, 0, 0, UIntPtr.Zero);
        Native.keybd_event(key, 0, 2, UIntPtr.Zero); Native.keybd_event(0x5B, 0, 1 | 2, UIntPtr.Zero);
    }
}

// ======================================================================
//  The Clock tab's timer and stopwatch. They keep running when the panel closes.
// ======================================================================
public static class Clocks
{
    public static TimeSpan TimerLeft, TimerSet;
    public static bool TimerRunning;
    static DateTime timerEnds;
    public static TimeSpan Stopwatch => swRunning ? swBank + (DateTime.Now - swStart) : swBank;
    public static bool StopwatchRunning => swRunning;
    static bool swRunning; static DateTime swStart; static TimeSpan swBank;
    static System.Windows.Forms.Timer tick;
    public static event Action TimerDone;

    static void EnsureTick()
    {
        if (tick != null) return;
        tick = new System.Windows.Forms.Timer { Interval = 500 };
        tick.Tick += (_, _) =>
        {
            if (TimerRunning)
            {
                TimerLeft = timerEnds - DateTime.Now;
                if (TimerLeft <= TimeSpan.Zero) { TimerLeft = TimeSpan.Zero; TimerRunning = false; TimerDone?.Invoke(); }
            }
            if (!TimerRunning && !swRunning) tick.Stop();
        };
    }

    public static void AddMinutes(int m)
    {
        if (TimerRunning) { timerEnds = timerEnds.AddMinutes(m); TimerLeft = timerEnds - DateTime.Now; }
        else { TimerLeft += TimeSpan.FromMinutes(m); if (TimerLeft > TimeSpan.FromHours(10)) TimerLeft = TimeSpan.FromHours(10); }
        TimerSet = TimerLeft;
    }

    public static void StartPauseTimer()
    {
        EnsureTick();
        if (TimerRunning) { TimerRunning = false; TimerLeft = timerEnds - DateTime.Now; return; }
        if (TimerLeft <= TimeSpan.Zero) return;
        timerEnds = DateTime.Now + TimerLeft; TimerRunning = true; tick.Start();
    }

    public static void ResetTimer() { TimerRunning = false; TimerLeft = TimeSpan.Zero; }

    public static void StartStopStopwatch()
    {
        EnsureTick();
        if (swRunning) { swBank += DateTime.Now - swStart; swRunning = false; }
        else { swStart = DateTime.Now; swRunning = true; tick.Start(); }
    }

    public static void ResetStopwatch() { swRunning = false; swBank = TimeSpan.Zero; }
}

// ======================================================================
//  How loud the speakers are right now (Windows' own peak meter, the one
//  behind the volume flyout). Costs next to nothing to read.
// ======================================================================
public static class AudioMeter
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
        [PreserveSig] int GetMeteringChannelCount(out int count);
        [PreserveSig] int GetChannelsPeakValues(int count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] peaks);
    }

    static IAudioMeterInformation meter;
    static DateTime gotAt;

    /// <summary>0..1, the loudest sample since the last call.</summary>
    public static float Peak()
    {
        try
        {
            if (meter == null || (DateTime.Now - gotAt).TotalSeconds > 20)   // re-read now and then: the output device can change
            {
                gotAt = DateTime.Now;
                var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (en.GetDefaultAudioEndpoint(0, 1, out var dev) != 0 || dev == null) return 0;
                var iid = typeof(IAudioMeterInformation).GUID;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out var o) != 0) return 0;
                meter = o as IAudioMeterInformation;
            }
            if (meter == null || meter.GetPeakValue(out float p) != 0) return 0;
            return Math.Clamp(p, 0, 1);
        }
        catch { meter = null; return 0; }
    }

    static float[] chan = new float[8];
    /// <summary>Per-speaker loudness. Stereo gives left and right; with 5.1/7.1 output (e.g. spatial sound on)
    /// the rear and side speakers come through too. Falls back to the mono peak.</summary>
    public static (float left, float right, float rear) Channels()
    {
        float mono = Peak();
        try
        {
            if (meter == null || meter.GetMeteringChannelCount(out int n) != 0 || n < 2) return (mono, mono, 0);
            if (chan.Length < n) chan = new float[n];
            if (meter.GetChannelsPeakValues(n, chan) != 0) return (mono, mono, 0);
            float l = chan[0], r = chan[1], rear = 0;
            if (n >= 6) rear = Math.Max(chan[4], chan[5]);
            if (n >= 8) { l = Math.Max(l, chan[6] * 0.8f); r = Math.Max(r, chan[7] * 0.8f); rear = Math.Max(rear, Math.Max(chan[6], chan[7]) * 0.6f); }
            return (Math.Clamp(l, 0, 1), Math.Clamp(r, 0, 1), Math.Clamp(rear, 0, 1));
        }
        catch { return (mono, mono, 0); }
    }
}

// ======================================================================
//  Time-synced lyrics from LRCLIB (free, no account): https://lrclib.net
// ======================================================================
public static class Lyrics
{
    public class Line { public double Time; public string Text = ""; }
    static readonly System.Net.Http.HttpClient http = MakeClient();
    static readonly Dictionary<string, List<Line>> cache = new();

    static System.Net.Http.HttpClient MakeClient()
    {
        var h = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("StellaUI/0.5 (https://github.com/ShahezCreates/stella-ui)");
        return h;
    }

    /// <summary>Synced lines for a song, or null if none are known. Results are remembered for the session.</summary>
    public static async Task<List<Line>> GetAsync(string title, string artist, double duration)
    {
        string key = $"{title}|{artist}".ToLowerInvariant();
        lock (cache) if (cache.TryGetValue(key, out var hit)) return hit;
        List<Line> result = null;
        try
        {
            string q = $"track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}" + (duration > 0 ? $"&duration={(int)Math.Round(duration)}" : "");
            result = await Fetch("https://lrclib.net/api/get?" + q, false);
            if (result == null)
            {
                // looser search: titles like "Song - Remastered" or "Song (feat. X)"
                string t = System.Text.RegularExpressions.Regex.Replace(title, @"\s*[\(\[].*?[\)\]]|\s+-\s+.*$", "").Trim();
                result = await Fetch($"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(t)}&artist_name={Uri.EscapeDataString(artist)}", true);
            }
        }
        catch { }
        lock (cache) cache[key] = result;
        return result;
    }

    static async Task<List<Line>> Fetch(string url, bool list)
    {
        try
        {
            var resp = await http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (list)
            {
                if (root.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
                foreach (var item in root.EnumerateArray())
                    if (item.TryGetProperty("syncedLyrics", out var sl) && sl.ValueKind == System.Text.Json.JsonValueKind.String) return Parse(sl.GetString());
                return null;
            }
            return root.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String ? Parse(s.GetString()) : null;
        }
        catch { return null; }
    }

    public static List<Line> Parse(string lrc)
    {
        var lines = new List<Line>();
        if (string.IsNullOrWhiteSpace(lrc)) return null;
        foreach (var raw in lrc.Split('\n'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(raw, @"^\[(\d+):(\d+(?:\.\d+)?)\](.*)$");
            if (!m.Success) continue;
            double t = int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            lines.Add(new Line { Time = t, Text = m.Groups[3].Value.Trim() });
        }
        return lines.Count > 0 ? lines : null;
    }
}
