using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Frost;

/// <summary>Updates itself from GitHub: checks the published version, downloads the new StellaUI.exe next to
/// this one, then swaps it in and restarts. No git and no installer needed.</summary>
public static class Updater
{
    const string VersionUrl = "https://raw.githubusercontent.com/ShahezCreates/stella-ui/dist/version.txt";
    const string ExeUrl = "https://github.com/ShahezCreates/stella-ui/raw/dist/StellaUI.exe";

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
    public static string CurrentText => $"{Current.Major}.{Current.Minor}.{Current.Build}";

    static HttpClient Client()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("StellaUI/" + CurrentText);
        return h;
    }

    /// <summary>The newest published version, or null if GitHub can't be reached.</summary>
    public static async Task<Version> LatestAsync()
    {
        try
        {
            using var h = Client(); h.Timeout = TimeSpan.FromSeconds(15);
            var text = (await h.GetStringAsync(VersionUrl + "?t=" + DateTime.UtcNow.Ticks)).Trim();
            return Version.TryParse(text, out var v) ? v : null;
        }
        catch { return null; }
    }

    /// <summary>Run once a day after start: if a newer version is out, say so (click the note to install).</summary>
    public static async void CheckQuietly(NotifyIcon tray)
    {
        try
        {
            if ((DateTime.Now - App.Settings.LastUpdateCheck).TotalHours < 20) return;
            App.Settings.LastUpdateCheck = DateTime.Now; App.Settings.Save();
            var latest = await LatestAsync();
            if (latest == null || latest <= Current) return;
            void Clicked(object s, EventArgs e) { tray.BalloonTipClicked -= Clicked; _ = InstallAsync(true); }
            tray.BalloonTipClicked += Clicked;
            tray.ShowBalloonTip(10000, "Stella UI update ready", $"Version {latest.Major}.{latest.Minor}.{latest.Build} is out. Click here to install it (takes a few seconds).", ToolTipIcon.Info);
        }
        catch (Exception ex) { App.LogError(ex); }
    }

    /// <summary>From the menu: check, and install if there's something newer.</summary>
    public static async Task InstallAsync(bool alreadyKnown = false)
    {
        var latest = await LatestAsync();
        if (latest == null) { MessageBox.Show("Couldn't reach GitHub. Check your internet and try again.", "Stella UI"); return; }
        if (latest <= Current) { MessageBox.Show($"You have the newest version ({CurrentText}).", "Stella UI"); return; }
        string exe = Environment.ProcessPath;
        string dir = Path.GetDirectoryName(exe);
        string fresh = Path.Combine(dir, "StellaUI.new.exe");
        try
        {
            using var h = Client();
            using (var resp = await h.GetAsync(ExeUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(fresh);
                await resp.Content.CopyToAsync(fs);
            }
            if (new FileInfo(fresh).Length < 5_000_000) throw new IOException("The download looks incomplete.");
        }
        catch (Exception ex)
        {
            try { File.Delete(fresh); } catch { }
            App.LogError(ex);
            MessageBox.Show("The update didn't download: " + ex.Message, "Stella UI");
            return;
        }
        // a tiny script waits for us to close, swaps the file, and starts the new one
        string cmd = Path.Combine(Path.GetTempPath(), "stella-update.cmd");
        File.WriteAllText(cmd,
            "@echo off\r\n" +
            $"set pid={Environment.ProcessId}\r\n" +
            ":wait\r\n" +
            "tasklist /FI \"PID eq %pid%\" | find \"%pid%\" >nul && (timeout /t 1 /nobreak >nul & goto wait)\r\n" +
            $"move /y \"{fresh}\" \"{exe}\" >nul\r\n" +
            $"start \"\" \"{exe}\"\r\n" +
            "del \"%~f0\"\r\n");
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{cmd}\"") { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        App.Quit();
    }
}
