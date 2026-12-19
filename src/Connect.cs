using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Frost;

/// <summary>Nearby Wi-Fi networks and connecting to them, using Windows' own netsh (no extra drivers or permissions).</summary>
public static class WifiNetworks
{
    public class Net { public string Ssid = ""; public int Signal; public string Auth = ""; public bool Saved, Connected; public bool Open => Auth.StartsWith("Open", StringComparison.OrdinalIgnoreCase); }

    /// <summary>Set when Windows hides the network list from apps (Windows 11 needs location access for that).</summary>
    public static bool NeedsLocation;

    static string Run(string args, int timeoutMs = 8000)
    {
        try
        {
            var psi = new ProcessStartInfo("netsh.exe", args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            using var p = Process.Start(psi);
            var outTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return ""; }
            return outTask.Result;
        }
        catch { return ""; }
    }

    static string Value(string line) { int i = line.IndexOf(':'); return i < 0 ? "" : line[(i + 1)..].Trim(); }

    public static async Task<List<Net>> ListAsync(bool rescan)
    {
        return await Task.Run(() =>
        {
            if (rescan) { Run("wlan scan", 4000); System.Threading.Thread.Sleep(1500); }
            var saved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in Run("wlan show profiles").Split('\n'))
                if (line.Contains("All User Profile") || line.Contains("User Profile")) { var v = Value(line); if (v.Length > 0) saved.Add(v); }
            string current = null;
            foreach (var line in Run("wlan show interfaces").Split('\n'))
            {
                var tl = line.Trim();
                if (Regex.IsMatch(tl, @"^SSID\s*:")) { current = Value(tl); break; }
            }
            var text = Run("wlan show networks mode=bssid");
            NeedsLocation = text.IndexOf("location", StringComparison.OrdinalIgnoreCase) >= 0 && !text.Contains("SSID 1");
            var list = new List<Net>(); Net cur = null;
            foreach (var raw in text.Split('\n'))
            {
                var l = raw.Trim();
                if (Regex.IsMatch(l, @"^SSID \d+\s*:")) { cur = new Net { Ssid = Value(l) }; if (cur.Ssid.Length > 0) list.Add(cur); else cur = null; }
                else if (cur != null && l.StartsWith("Authentication")) cur.Auth = Value(l);
                else if (cur != null && l.StartsWith("Signal")) { if (int.TryParse(Value(l).TrimEnd('%'), out int sg)) cur.Signal = Math.Max(cur.Signal, sg); }
            }
            foreach (var n in list) { n.Saved = saved.Contains(n.Ssid); n.Connected = current != null && n.Ssid == current; }
            if (current != null && !list.Any(n => n.Connected)) list.Add(new Net { Ssid = current, Connected = true, Saved = true, Signal = 80, Auth = "" });
            return list.GroupBy(n => n.Ssid).Select(g => g.OrderByDescending(x => x.Signal).First())
                .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Saved).ThenByDescending(n => n.Signal).ToList();
        });
    }

    /// <summary>Connect: saved and open networks straight away; a secured new one needs its password.</summary>
    public static async Task<bool> ConnectAsync(Net n, string password = null)
    {
        return await Task.Run(() =>
        {
            if (!n.Saved)
            {
                string auth = n.Auth.Contains("WPA3", StringComparison.OrdinalIgnoreCase) ? "WPA3SAE" : n.Auth.Contains("WPA2", StringComparison.OrdinalIgnoreCase) || n.Auth.Contains("WPA", StringComparison.OrdinalIgnoreCase) ? "WPA2PSK" : "open";
                if (auth != "open" && string.IsNullOrEmpty(password)) return false;
                string ssid = SecurityElement.Escape(n.Ssid);
                string sec = auth == "open"
                    ? "<authEncryption><authentication>open</authentication><encryption>none</encryption><useOneX>false</useOneX></authEncryption>"
                    : $"<authEncryption><authentication>{auth}</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption><sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{SecurityElement.Escape(password)}</keyMaterial></sharedKey>";
                string xml = $"<?xml version=\"1.0\"?><WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\"><name>{ssid}</name><SSIDConfig><SSID><name>{ssid}</name></SSID></SSIDConfig><connectionType>ESS</connectionType><connectionMode>auto</connectionMode><MSM><security>{sec}</security></MSM></WLANProfile>";
                string file = Path.Combine(Path.GetTempPath(), "stella-wifi-" + Guid.NewGuid().ToString("N") + ".xml");
                try { File.WriteAllText(file, xml); Run($"wlan add profile filename=\"{file}\" user=current"); }
                finally { try { File.Delete(file); } catch { } }   // the password never stays on disk
            }
            var o = Run($"wlan connect name=\"{n.Ssid.Replace("\"", "")}\" ssid=\"{n.Ssid.Replace("\"", "")}\"");
            if (o.IndexOf("success", StringComparison.OrdinalIgnoreCase) < 0) return false;
            for (int i = 0; i < 16; i++)
            {
                System.Threading.Thread.Sleep(500);
                foreach (var line in Run("wlan show interfaces").Split('\n'))
                    if (Regex.IsMatch(line.Trim(), @"^SSID\s*:") && Value(line) == n.Ssid) return true;
            }
            return false;
        });
    }

    public static void Forget(string ssid) => Task.Run(() => Run($"wlan delete profile name=\"{ssid.Replace("\"", "")}\""));
}

/// <summary>Bluetooth devices: paired ones with whether they're connected, plus ones nearby that can be paired.</summary>
public static class BluetoothDevices
{
    public class Dev { public string Id = "", Name = ""; public bool Paired, Connected, Le; }
    const string IsConnected = "System.Devices.Aep.IsConnected", IsPresent = "System.Devices.Aep.IsPresent";

    public static async Task<List<Dev>> ListAsync()
    {
        var list = new List<Dev>();
        async Task Add(string selector, bool paired, bool le)
        {
            try
            {
                var found = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(selector, new[] { IsConnected, IsPresent }, Windows.Devices.Enumeration.DeviceInformationKind.AssociationEndpoint);
                foreach (var d in found)
                {
                    if (string.IsNullOrWhiteSpace(d.Name) || list.Any(x => x.Name == d.Name)) continue;
                    bool con = d.Properties.TryGetValue(IsConnected, out var c) && c is bool b && b;
                    if (!paired && !(d.Properties.TryGetValue(IsPresent, out var pr) && pr is bool pb && pb)) continue;   // only nearby ones
                    list.Add(new Dev { Id = d.Id, Name = d.Name, Paired = paired, Connected = con, Le = le });
                }
            }
            catch { }
        }
        await Add(Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromPairingState(true), true, false);
        await Add(Windows.Devices.Bluetooth.BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), true, true);
        await Add(Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromPairingState(false), false, false);
        return list.OrderByDescending(d => d.Connected).ThenByDescending(d => d.Paired).ThenBy(d => d.Name).ToList();
    }

    /// <summary>Pair a nearby device right here. Returns a short result to show.</summary>
    public static async Task<string> PairAsync(Dev d)
    {
        try
        {
            var info = await Windows.Devices.Enumeration.DeviceInformation.CreateFromIdAsync(d.Id);
            var custom = info.Pairing.Custom;
            custom.PairingRequested += (_, e) => e.Accept();   // "just works" and confirm-only pairing
            var r = await custom.PairAsync(Windows.Devices.Enumeration.DevicePairingKinds.ConfirmOnly | Windows.Devices.Enumeration.DevicePairingKinds.ConfirmPinMatch);
            return r.Status == Windows.Devices.Enumeration.DevicePairingResultStatus.Paired || r.Status == Windows.Devices.Enumeration.DevicePairingResultStatus.AlreadyPaired ? "Paired" : "Couldn't pair (" + r.Status + ")";
        }
        catch (Exception ex) { return "Couldn't pair: " + ex.Message; }
    }

    public static async Task<string> UnpairAsync(Dev d)
    {
        try
        {
            var info = await Windows.Devices.Enumeration.DeviceInformation.CreateFromIdAsync(d.Id);
            var r = await info.Pairing.UnpairAsync();
            return r.Status == Windows.Devices.Enumeration.DeviceUnpairingResultStatus.Unpaired ? "Removed" : "Couldn't remove";
        }
        catch { return "Couldn't remove"; }
    }
}
