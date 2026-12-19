using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using static Frost.Native;

namespace Frost;

/// <summary>The apps that are running, open in a window or quietly in the background, with how much
/// memory and CPU each uses, so they can be switched to or closed without Task Manager.
/// Windows' own parts (and Stella UI itself) are left out so nothing important can be closed by accident.</summary>
public static class RunningApps
{
    public class App
    {
        public string Key = "", Name = "", Path;
        public List<int> Pids = new();
        public List<IntPtr> Windows = new();
        public double MemMB, Cpu;
        public bool Background => Windows.Count == 0;
    }

    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "svchost", "csrss", "dwm", "winlogon", "wininit", "lsass", "services", "smss", "System", "Idle", "Registry",
        "RuntimeBroker", "SearchHost", "SearchApp", "SearchIndexer", "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost",
        "ctfmon", "sihost", "taskhostw", "fontdrvhost", "conhost", "dllhost", "smartscreen", "SecurityHealthSystray", "SecurityHealthService",
        "LockApp", "ApplicationFrameHost", "audiodg", "msedgewebview2", "WidgetService", "Widgets", "backgroundTaskHost", "UserOOBEBroker",
        "dasHost", "spoolsv", "WmiPrvSE", "SystemSettingsBroker", "CrossDeviceResume", "PhoneExperienceHost", "MoUsoCoreWorker",
        "StellaUI", "Taskmgr", "powershell", "pwsh", "cmd", "git", "ShellHost", "unsecapp", "AggregatorHost", "NisSrv", "MsMpEng",
    };

    static readonly Dictionary<int, (TimeSpan cpu, DateTime at)> lastCpu = new();
    static readonly Dictionary<string, Bitmap> icons = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);

    public static List<App> List()
    {
        int session = Process.GetCurrentProcess().SessionId;
        var winsByPid = new Dictionary<int, List<IntPtr>>();
        foreach (var h in AppWindows()) { GetWindowThreadProcessId(h, out uint pid); if (!winsByPid.TryGetValue((int)pid, out var l)) winsByPid[(int)pid] = l = new(); l.Add(h); }
        var groups = new Dictionary<string, App>(StringComparer.OrdinalIgnoreCase);
        var now = DateTime.UtcNow; var seen = new HashSet<int>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.SessionId != session || Skip.Contains(p.ProcessName)) continue;
                string path = null;
                try { path = p.MainModule?.FileName; } catch { }
                if (path == null) continue;                                    // can't see it: it belongs to the system or an admin
                if (path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase) && !winsByPid.ContainsKey(p.Id)) continue;
                seen.Add(p.Id);
                if (!groups.TryGetValue(p.ProcessName, out var a)) groups[p.ProcessName] = a = new App { Key = p.ProcessName, Path = path, Name = NameOf(path, p.ProcessName) };
                a.Pids.Add(p.Id);
                a.MemMB += p.WorkingSet64 / 1048576.0;
                if (winsByPid.TryGetValue(p.Id, out var w)) a.Windows.AddRange(w);
                var cpu = p.TotalProcessorTime;
                if (lastCpu.TryGetValue(p.Id, out var last))
                {
                    double secs = (now - last.at).TotalSeconds;
                    if (secs > 0.2) a.Cpu += (cpu - last.cpu).TotalSeconds / secs / Environment.ProcessorCount * 100;
                }
                lastCpu[p.Id] = (cpu, now);
            }
            catch { }
            finally { p.Dispose(); }
        }
        foreach (var dead in lastCpu.Keys.Where(k => !seen.Contains(k)).ToList()) lastCpu.Remove(dead);
        return groups.Values.Where(a => a.MemMB > 1)
            .OrderBy(a => a.Background).ThenByDescending(a => a.MemMB).ToList();
    }

    static string NameOf(string path, string fallback)
    {
        if (names.TryGetValue(path, out var n)) return n;
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            n = !string.IsNullOrWhiteSpace(v.FileDescription) && v.FileDescription.Length < 40 ? v.FileDescription.Trim() : !string.IsNullOrWhiteSpace(v.ProductName) ? v.ProductName.Trim() : fallback;
        }
        catch { n = fallback; }
        return names[path] = n;
    }

    public static Bitmap IconOf(App a)
    {
        if (a.Path == null) return null;
        if (icons.TryGetValue(a.Path, out var b)) return b;
        try { using var ic = Icon.ExtractAssociatedIcon(a.Path); b = ic?.ToBitmap(); } catch { b = null; }
        if (icons.Count > 120) { foreach (var x in icons.Values) x?.Dispose(); icons.Clear(); }
        return icons[a.Path] = b;
    }

    public static void SwitchTo(App a)
    {
        var h = a.Windows.FirstOrDefault();
        if (h == IntPtr.Zero) return;
        if (IsIconic(h)) ShowWindow(h, 9 /*SW_RESTORE*/);
        ForceForeground(h);
    }

    /// <summary>Ask its windows to close (it can still ask to save). Background apps have no window, so they're ended.</summary>
    public static void Close(App a)
    {
        if (a.Windows.Count > 0) { foreach (var h in a.Windows) PostMessage(h, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero); return; }
        Kill(a);
    }

    /// <summary>Like Windows' "End task": stops the app and everything it started, straight away.</summary>
    public static void Kill(App a)
    {
        foreach (var id in a.Pids)
            try { using var p = Process.GetProcessById(id); p.Kill(true); } catch { }
    }

    /// <summary>End task for whatever app owns these windows (used by the Dock).</summary>
    public static void EndTask(IEnumerable<IntPtr> windows)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in windows)
        {
            GetWindowThreadProcessId(h, out uint pid);
            try { using var p = Process.GetProcessById((int)pid); if (p.Id != Environment.ProcessId && !Skip.Contains(p.ProcessName)) names.Add(p.ProcessName); } catch { }
        }
        foreach (var n in names)
            foreach (var p in Process.GetProcessesByName(n))
                try { if (p.SessionId == Process.GetCurrentProcess().SessionId) p.Kill(true); } catch { } finally { p.Dispose(); }
    }
}
