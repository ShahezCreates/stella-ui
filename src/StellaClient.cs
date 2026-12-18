using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Frost;

/// <summary>Talks to the user's own assistant, STELLA, through the bridge it runs on this PC
/// (http://127.0.0.1:8791 while STELLA is open): ask a question, hear the answer in her voice.</summary>
public static class StellaClient
{
    const string Base = "http://127.0.0.1:8791";
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(90) };
    static Windows.Media.Playback.MediaPlayer player;

    public static async Task<bool> IsRunningAsync()
    {
        try
        {
            using var cts = new System.Threading.CancellationTokenSource(1500);
            using var r = await http.GetAsync(Base + "/health", cts.Token);
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>Asks STELLA. Returns null if she isn't running.</summary>
    public static async Task<string> AskAsync(string message, string context)
    {
        if (!await IsRunningAsync()) return null;
        var body = JsonSerializer.Serialize(new { message, context });
        using var r = await http.PostAsync(Base + "/ask", new StringContent(body, Encoding.UTF8, "application/json"));
        string text = await r.Content.ReadAsStringAsync();
        if (!r.IsSuccessStatusCode)
        {
            // older bridges might not take a context: try once more with only the message
            using var r2 = await http.PostAsync(Base + "/ask", new StringContent(JsonSerializer.Serialize(new { message }), Encoding.UTF8, "application/json"));
            text = await r2.Content.ReadAsStringAsync();
            if (!r2.IsSuccessStatusCode) throw new Exception($"STELLA answered with an error ({(int)r2.StatusCode}).");
        }
        return ReadAnswer(text);
    }

    static string ReadAnswer(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String) return root.GetString();
            foreach (var key in new[] { "answer", "reply", "text", "message", "content" })
                if (root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString();
            if (root.TryGetProperty("error", out var e)) throw new Exception(e.ToString());
        }
        catch (JsonException) { return json; }
        return json;
    }

    /// <summary>Plays the text in STELLA's own voice.</summary>
    public static async Task SpeakAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (text.Length > 1500) text = text[..1500];
        using var r = await http.PostAsync(Base + "/speak", new StringContent(JsonSerializer.Serialize(new { text }), Encoding.UTF8, "application/json"));
        r.EnsureSuccessStatusCode();
        string type = r.Content.Headers.ContentType?.MediaType ?? "audio/mpeg";
        byte[] audio = await r.Content.ReadAsByteArrayAsync();
        if (type.Contains("json"))
        {
            // some bridges wrap the audio in JSON: {audio: "<base64 or data URL>", mime: "..."}
            using var doc = JsonDocument.Parse(audio);
            var root = doc.RootElement;
            string b64 = null;
            foreach (var key in new[] { "audio", "data", "base64", "audioContent" })
                if (root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String) { b64 = v.GetString(); break; }
            if (b64 == null) return;
            if (b64.StartsWith("data:")) { type = b64[5..b64.IndexOf(';')]; b64 = b64[(b64.IndexOf(',') + 1)..]; }
            else if (root.TryGetProperty("mime", out var m) && m.ValueKind == JsonValueKind.String) type = m.GetString();
            audio = Convert.FromBase64String(b64);
        }
        var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var w = ras.AsStreamForWrite()) { await w.WriteAsync(audio); await w.FlushAsync(); }
        ras.Seek(0);
        player?.Dispose();
        player = new Windows.Media.Playback.MediaPlayer { Source = Windows.Media.Core.MediaSource.CreateFromStream(ras, type) };
        player.Play();
    }

    public static void StopSpeaking() { try { player?.Pause(); } catch { } }

    /// <summary>Where STELLA's app is installed (setting, then the usual build folder, then the desktop shortcut).</summary>
    public static string FindExe()
    {
        var s = App.Settings.StellaPath;
        if (!string.IsNullOrEmpty(s) && File.Exists(s)) return s;
        var guess = @"D:\Windows CodeBase\Stella\src-tauri\target\release\stella-desktop.exe";
        if (File.Exists(guess)) return guess;
        foreach (var desk in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) })
        {
            try
            {
                foreach (var lnk in Directory.GetFiles(desk, "*.lnk").Where(f => Path.GetFileName(f).Contains("STELLA", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).Contains("Stella UI", StringComparison.OrdinalIgnoreCase)))
                {
                    var t = IconHelper.ResolveShortcut(lnk);
                    if (t != null && t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(t)) return t;
                }
            }
            catch { }
        }
        return null;
    }

    /// <summary>Opens STELLA and waits (up to 25 s) until she answers.</summary>
    public static async Task<bool> StartAsync()
    {
        if (await IsRunningAsync()) return true;
        var exe = FindExe();
        if (exe == null) return false;
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) }); } catch (Exception ex) { App.LogError(ex); return false; }
        for (int i = 0; i < 25; i++) { await Task.Delay(1000); if (await IsRunningAsync()) return true; }
        return false;
    }
}
