using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using UIA = Interop.UIAutomationClient;

namespace Frost;

/// <summary>Finds where an app's own minimise / maximise / close buttons really are, by asking the app
/// (through UI Automation, the same thing screen readers use). Works for apps that draw their own title bar
/// (Edge, Chrome, Claude, ChatGPT, Store apps) as well as normal ones. Runs on its own thread so a slow app can't freeze us.</summary>
public static class CaptionFinder
{
    public struct Result { public bool Known, EverFound; public Rectangle Buttons; public int Count; public DateTime At; public Size Size; public bool Zoomed; }

    static readonly ConcurrentDictionary<IntPtr, Result> results = new();
    static readonly BlockingCollection<(IntPtr h, Rectangle vb, bool zoomed, float s)> queue = new(8);
    static readonly ConcurrentDictionary<IntPtr, bool> pending = new();
    static Thread worker; static int logs;
    static SynchronizationContext ui;
    public static event Action<IntPtr> Found;

    public static void Start()
    {
        if (worker != null) return;
        ui = SynchronizationContext.Current;
        worker = new Thread(Work) { IsBackground = true, Name = "Stella caption finder" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    /// <summary>What we know about this window's buttons. Asks again in the background when the window changed or the answer is old.</summary>
    public static Result Get(IntPtr h, Rectangle vb, bool zoomed, float s, double maxAge = 3)
    {
        results.TryGetValue(h, out var r);
        bool stale = !r.Known || r.Size != vb.Size || r.Zoomed != zoomed || (DateTime.Now - r.At).TotalSeconds > maxAge;
        if (stale && worker != null && pending.TryAdd(h, true))
            if (!queue.TryAdd((h, vb, zoomed, s))) pending.TryRemove(h, out _);
        if (r.Known && (r.Size != vb.Size || r.Zoomed != zoomed)) r.Known = false;   // the old answer is for another size
        return r;
    }

    public static void Forget(IntPtr h) => results.TryRemove(h, out _);

    static void Work()
    {
        UIA.IUIAutomation auto = null;
        try { auto = new UIA.CUIAutomation8(); } catch { try { auto = new UIA.CUIAutomation(); } catch (Exception ex) { App.LogError(ex); return; } }
        UIA.IUIAutomationTreeWalker walker = auto.ControlViewWalker;   // what's really shown (hidden bars drop out of it)
        foreach (var job in queue.GetConsumingEnumerable())
        {
            var res = new Result { At = DateTime.Now, Size = job.vb.Size, Zoomed = job.zoomed };
            try
            {
                res.Buttons = Search(auto, walker, job.h, job.vb, job.s, out res.Count);
                res.Known = true;
            }
            catch { res.Known = true; res.Buttons = Rectangle.Empty; res.Count = -1; }
            results.TryGetValue(job.h, out var before);
            if (logs < 40 && (before.Buttons != res.Buttons || !before.Known)) { logs++; App.LogLine($"caption finder: {Native.ClassOf(job.h)} -> {(res.Buttons.IsEmpty ? "no buttons showing" : res.Count + " buttons " + res.Buttons)}"); }
            res.EverFound = before.EverFound || (res.Known && !res.Buttons.IsEmpty);
            results[job.h] = res;
            pending.TryRemove(job.h, out _);
            var h = job.h;
            ui?.Post(_ => { try { Found?.Invoke(h); } catch { } }, null);
        }
    }

    static Rectangle Search(UIA.IUIAutomation auto, UIA.IUIAutomationTreeWalker walker, IntPtr h, Rectangle vb, float s, out int count)
    {
        count = 0;
        var root = auto.ElementFromHandle(h);
        if (root == null) return Rectangle.Empty;
        // only look in the top-right corner of the window, where caption buttons live
        var roi = new Rectangle(vb.Right - (int)(400 * s), vb.Top, (int)(400 * s), (int)(100 * s));
        var q = new Queue<(UIA.IUIAutomationElement e, int depth)>();
        q.Enqueue((root, 0));
        Rectangle union = Rectangle.Empty; bool close = false, fullscreen = false;
        int visited = 0;
        while (q.Count > 0 && visited < 1500)
        {
            var (e, depth) = q.Dequeue();
            if (depth >= 10) continue;
            UIA.IUIAutomationElement c = null;
            try { c = walker.GetFirstChildElement(e); } catch { }
            while (c != null && visited < 1500)
            {
                visited++;
                Rectangle r = Rectangle.Empty;
                try { var b = c.CurrentBoundingRectangle; r = Rectangle.FromLTRB(b.left, b.top, b.right, b.bottom); } catch { }
                bool empty = r.Width <= 0 || r.Height <= 0;
                if (!empty && r.IntersectsWith(roi))
                {
                    int type = 0; string name = "", id = "";
                    try { type = c.CurrentControlType; } catch { }
                    try { name = (c.CurrentName ?? "").ToLowerInvariant(); } catch { }
                    try { id = (c.CurrentAutomationId ?? "").ToLowerInvariant(); } catch { }
                    bool off = false; try { off = c.CurrentIsOffscreen != 0; } catch { }
                    if (type == 50000 /*Button*/ && !off && r.Top >= vb.Top - 2 && r.Bottom > vb.Top + 6 * s && r.Top - vb.Top < 24 * s && r.Height < 90 * s && r.Width < 120 * s)
                    {
                        string k = name + "|" + id;
                        fullscreen = k.Contains("full screen") || k.Contains("fullscreen");   // Edge's "Exit full screen" sits where Restore would
                        bool isClose = k.Contains("close") || k.Contains("schließen") || k.Contains("fermer") || k.Contains("cerrar");
                        bool isOther = fullscreen || k.Contains("minimi") || k.Contains("maximi") || k.Contains("restore") || k.Contains("wiederher") || k.Contains("réduire") || k.Contains("agrandir");
                        if (isClose || isOther)
                        {
                            union = union.IsEmpty ? r : Rectangle.Union(union, r);
                            count++;
                            close |= isClose;
                        }
                    }
                    if (type != 50030 /*Document: web pages, never caption buttons*/) q.Enqueue((c, depth + 1));
                }
                else if (empty && depth < 5) q.Enqueue((c, depth + 1));
                try { c = walker.GetNextSiblingElement(c); } catch { c = null; }
            }
        }
        // a real set of caption buttons includes Close and reaches (nearly) the right edge of the window
        if (!close || union.Right < vb.Right - 40 * s) { count = 0; return Rectangle.Empty; }
        return union;
    }
}
