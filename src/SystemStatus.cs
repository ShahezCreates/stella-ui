using System.Threading;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Media.Control;
using Windows.Devices.Radios;

namespace Frost;

// ======================================================================
//  Now playing: works with any app that shows in Windows' media flyout
//  (Spotify, browsers, Media Player, ...)
// ======================================================================
public class MediaInfo
{
    public string title { get; set; } = "";
    public string artist { get; set; } = "";
    public string album { get; set; } = "";
    public string app { get; set; } = "";
    public bool playing { get; set; }
    public double position { get; set; }
    public double duration { get; set; }
    public string art { get; set; }        // data: URL
    public string accent { get; set; }     // "r,g,b" picked from the album art
    public DateTime stamp { get; set; } = DateTime.UtcNow;   // when position was read
    /// <summary>Where the song is now, counting the time since Windows last told us.</summary>
    public double LivePosition => playing ? Math.Min(duration > 0 ? duration : double.MaxValue, position + (DateTime.UtcNow - stamp).TotalSeconds) : position;
}

public class MediaService
{
    GlobalSystemMediaTransportControlsSessionManager manager;
    GlobalSystemMediaTransportControlsSession session;
    readonly Control ui;
    string artKey; string artUrl; string accent;
    public MediaInfo Current { get; private set; }
    public event Action Changed;

    public MediaService(Control uiThread) { ui = uiThread; }

    public async Task InitAsync()
    {
        try
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            manager.CurrentSessionChanged += (_, _) => Schedule(true);
            manager.SessionsChanged += (_, _) => Schedule(true);
            Schedule(true);
        }
        catch (Exception ex) { App.LogError(ex); }
    }

    void Post(Action a) { try { if (ui.IsHandleCreated) ui.BeginInvoke(a); } catch { } }

    // The media calls below talk to other apps (browsers, players) and can stall when one of them is busy,
    // for example during a video call. They all run on a background thread, a few times a second at most,
    // so Stella UI itself never freezes.
    int pending, attachPending, running;
    void Schedule(bool attach)
    {
        if (attach) Interlocked.Exchange(ref attachPending, 1);
        Interlocked.Exchange(ref pending, 1);
        if (Interlocked.Exchange(ref running, 1) == 1) return;
        Task.Run(async () =>
        {
            try
            {
                while (Interlocked.Exchange(ref pending, 0) == 1)
                {
                    await Task.Delay(250);
                    Interlocked.Exchange(ref pending, 0);
                    try
                    {
                        if (Interlocked.Exchange(ref attachPending, 0) == 1) Attach();
                        await RefreshCoreAsync();
                    }
                    catch { }
                }
            }
            finally { Interlocked.Exchange(ref running, 0); if (Volatile.Read(ref pending) == 1) Schedule(false); }
        });
    }

    void Attach()
    {
        var s = manager?.GetCurrentSession();
        if (!ReferenceEquals(s, session))
        {
            if (session != null)
            {
                session.MediaPropertiesChanged -= OnProps;
                session.PlaybackInfoChanged -= OnPlayback;
            }
            session = s;
            if (session != null)
            {
                session.MediaPropertiesChanged += OnProps;
                session.PlaybackInfoChanged += OnPlayback;
            }
        }
    }

    void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => Schedule(false);
    void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => Schedule(false);

    public Task RefreshAsync() { Schedule(false); return Task.CompletedTask; }

    async Task RefreshCoreAsync()
    {
        MediaInfo result = null;
        var session = this.session;
        try
        {
            if (session == null) { Publish(null); return; }
            var props = await session.TryGetMediaPropertiesAsync();
            var pb = session.GetPlaybackInfo();
            var tl = session.GetTimelineProperties();
            bool playing = pb?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            double pos = tl.Position.TotalSeconds;
            if (playing && tl.LastUpdatedTime.Year > 2000) pos += (DateTimeOffset.Now - tl.LastUpdatedTime).TotalSeconds;
            double dur = (tl.EndTime - tl.StartTime).TotalSeconds;

            string key = (props?.Title ?? "") + "|" + (props?.Artist ?? "") + "|" + (props?.AlbumTitle ?? "");
            if (key != artKey)
            {
                artKey = key; artUrl = null; accent = null;
                if (props?.Thumbnail != null)
                {
                    try
                    {
                        using var ras = await props.Thumbnail.OpenReadAsync();
                        using var st = ras.AsStreamForRead();
                        using var ms = new MemoryStream(); await st.CopyToAsync(ms);
                        using var img = Image.FromStream(new MemoryStream(ms.ToArray()));
                        using var bmp = new Bitmap(img, new Size(240, (int)(240.0 * img.Height / Math.Max(1, img.Width))));
                        accent = PickAccent(bmp);
                        using var outMs = new MemoryStream(); bmp.Save(outMs, ImageFormat.Jpeg);
                        artUrl = "data:image/jpeg;base64," + Convert.ToBase64String(outMs.ToArray());
                    }
                    catch { }
                }
            }
            result = new MediaInfo
            {
                title = props?.Title ?? "", artist = props?.Artist ?? "", album = props?.AlbumTitle ?? "",
                app = AppName(session.SourceAppUserModelId), playing = playing,
                position = Math.Max(0, Math.Min(pos, dur > 0 ? dur : pos)), duration = Math.Max(0, dur),
                art = artUrl, accent = accent
            };
            if (string.IsNullOrWhiteSpace(result.title)) result = null;
        }
        catch { result = null; }
        Publish(result);
    }

    string lastPublished = "";
    void Publish(MediaInfo m)
    {
        string key = m == null ? "" : $"{m.title}|{m.artist}|{m.playing}|{m.art?.Length}|{(int)(m.position / 5)}";
        Post(() =>
        {
            Current = m;
            if (key == lastPublished) return;   // nothing a viewer would notice changed
            lastPublished = key;
            Changed?.Invoke();
        });
    }

    static string AppName(string aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return "";
        string s = aumid;
        if (s.Contains('!')) s = s[(s.LastIndexOf('!') + 1)..];
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s.ToLowerInvariant() switch
        {
            "msedge" => "Microsoft Edge", "chrome" => "Google Chrome", "firefox" or "308046b0af4a39cb" => "Firefox",
            "spotify" => "Spotify", "app" => "Media", "microsoft.zunemusic" or "microsoft.zunevideo" => "Media Player",
            _ => s.Length > 0 ? char.ToUpper(s[0]) + s[1..] : s
        };
    }

    // A lively colour from the artwork: the most saturated of the common colours.
    static string PickAccent(Bitmap src)
    {
        using var small = new Bitmap(src, new Size(24, 24));
        double bestScore = -1; Color best = Color.FromArgb(120, 140, 220);
        var buckets = new Dictionary<int, (int n, long r, long g, long b)>();
        for (int y = 0; y < 24; y++) for (int x = 0; x < 24; x++)
        {
            var c = small.GetPixel(x, y);
            int k = (c.R / 32) * 64 + (c.G / 32) * 8 + c.B / 32;
            buckets.TryGetValue(k, out var v);
            buckets[k] = (v.n + 1, v.r + c.R, v.g + c.G, v.b + c.B);
        }
        foreach (var v in buckets.Values)
        {
            var c = Color.FromArgb((int)(v.r / v.n), (int)(v.g / v.n), (int)(v.b / v.n));
            float sat = c.GetSaturation(), bri = c.GetBrightness();
            if (bri < 0.18f || bri > 0.9f) continue;
            double score = sat * Math.Sqrt(v.n) * (1 - Math.Abs(bri - 0.55));
            if (score > bestScore) { bestScore = score; best = c; }
        }
        return $"{best.R},{best.G},{best.B}";
    }

    public async void Command(string action)
    {
        if (session == null) return;
        try
        {
            switch (action)
            {
                case "toggle": await session.TryTogglePlayPauseAsync(); break;
                case "next": await session.TrySkipNextAsync(); break;
                case "prev": await session.TrySkipPreviousAsync(); break;
            }
        }
        catch { }
    }
}

// ======================================================================
//  Speaker volume and microphone mute (Windows Core Audio)
// ======================================================================
public static class AudioControl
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

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    static IAudioEndpointVolume Endpoint(int flow)
    {
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (en.GetDefaultAudioEndpoint(flow, 1 /*eMultimedia*/, out var dev) != 0 || dev == null) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            if (dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out var o) != 0) return null;
            return o as IAudioEndpointVolume;
        }
        catch { return null; }
    }

    public static (float level, bool muted)? Speaker()
    {
        var ep = Endpoint(0); if (ep == null) return null;
        ep.GetMasterVolumeLevelScalar(out float l); ep.GetMute(out bool m);
        return (l, m);
    }
    public static void SetSpeaker(float level)
    {
        var ep = Endpoint(0); if (ep == null) return; var g = Guid.Empty;
        ep.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 1), ref g);
        if (level > 0) ep.SetMute(false, ref g);
    }
    public static void ToggleSpeakerMute()
    {
        var ep = Endpoint(0); if (ep == null) return; var g = Guid.Empty;
        ep.GetMute(out bool m); ep.SetMute(!m, ref g);
    }
    public static bool? MicMuted()
    {
        var ep = Endpoint(1); if (ep == null) return null;
        ep.GetMute(out bool m); return m;
    }
    public static float? MicLevel()
    {
        var ep = Endpoint(1); if (ep == null) return null;
        ep.GetMasterVolumeLevelScalar(out float l); return l;
    }
    public static void SetMic(float level)
    {
        var ep = Endpoint(1); if (ep == null) return; var g = Guid.Empty;
        ep.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 1), ref g);
    }
    public static void ToggleMic()
    {
        var ep = Endpoint(1); if (ep == null) return; var g = Guid.Empty;
        ep.GetMute(out bool m); ep.SetMute(!m, ref g);
    }
}

// ======================================================================
//  Screen brightness (built-in laptop screens; external monitors don't
//  expose this to Windows, so the slider hides itself there)
// ======================================================================
public static class Brightness
{
    public static int? Get()
    {
        try
        {
            using var s = new System.Management.ManagementObjectSearcher(@"root\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (System.Management.ManagementObject o in s.Get()) return Convert.ToInt32(o["CurrentBrightness"]);
        }
        catch { }
        return null;
    }
    public static void Set(int pct)
    {
        try
        {
            using var s = new System.Management.ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (System.Management.ManagementObject o in s.Get())
                o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)Math.Clamp(pct, 0, 100) });
        }
        catch { }
    }
}

// ======================================================================
//  Wi-Fi and Bluetooth radios
// ======================================================================
public static class Radios
{
    static bool accessAsked; static bool allowed;

    static async Task<bool> EnsureAccess()
    {
        if (!accessAsked)
        {
            accessAsked = true;
            try { allowed = await Radio.RequestAccessAsync() == RadioAccessStatus.Allowed; } catch { allowed = false; }
        }
        return allowed;
    }

    public static async Task<(bool? wifi, bool? bt)> StatesAsync()
    {
        bool? wifi = null, bt = null;
        try
        {
            foreach (var r in await Radio.GetRadiosAsync())
            {
                if (r.Kind == RadioKind.WiFi) wifi = (wifi ?? false) || r.State == RadioState.On;
                if (r.Kind == RadioKind.Bluetooth) bt = (bt ?? false) || r.State == RadioState.On;
            }
        }
        catch { }
        return (wifi, bt);
    }

    /// <summary>Turns a radio on/off. Returns false if Windows didn't allow it (then we open Settings).</summary>
    public static async Task<bool> ToggleAsync(RadioKind kind)
    {
        try
        {
            if (!await EnsureAccess()) return false;
            bool any = false;
            foreach (var r in await Radio.GetRadiosAsync())
            {
                if (r.Kind != kind) continue;
                any = true;
                var res = await r.SetStateAsync(r.State == RadioState.On ? RadioState.Off : RadioState.On);
                if (res != RadioAccessStatus.Allowed) return false;
            }
            return any;
        }
        catch { return false; }
    }

    public static string WifiName()
    {
        try
        {
            var p = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (p == null) return null;
            if (p.IsWlanConnectionProfile) return p.ProfileName;
            if (p.IsWwanConnectionProfile) return "Mobile";
            return "Ethernet";
        }
        catch { return null; }
    }
}

// ======================================================================
//  CPU, memory and network speed
// ======================================================================
public class StatsSampler
{
    [StructLayout(LayoutKind.Sequential)] struct FILETIME { public uint lo, hi; public ulong V => ((ulong)hi << 32) | lo; }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    [StructLayout(LayoutKind.Sequential)]
    class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>(); public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);

    ulong lastIdle, lastTotal; long lastRx = -1, lastTx; DateTime lastNet;
    public double Cpu, Mem, Down, Up; public double MemUsedGb, MemTotalGb;

    public void Sample()
    {
        if (GetSystemTimes(out var idle, out var k, out var u))
        {
            ulong total = k.V + u.V, id = idle.V;
            if (lastTotal != 0 && total > lastTotal) Cpu = Math.Clamp(100.0 * (1 - (double)(id - lastIdle) / (total - lastTotal)), 0, 100);
            lastIdle = id; lastTotal = total;
        }
        var m = new MEMORYSTATUSEX();
        if (GlobalMemoryStatusEx(m)) { Mem = m.dwMemoryLoad; MemTotalGb = m.ullTotalPhys / 1073741824.0; MemUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0; }
        try
        {
            long rx = 0, tx = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var st = ni.GetIPStatistics(); rx += st.BytesReceived; tx += st.BytesSent;
            }
            var now = DateTime.UtcNow;
            if (lastRx >= 0) { double secs = Math.Max(0.2, (now - lastNet).TotalSeconds); Down = Math.Max(0, (rx - lastRx) / secs); Up = Math.Max(0, (tx - lastTx) / secs); }
            lastRx = rx; lastTx = tx; lastNet = now;
        }
        catch { }
    }
}
