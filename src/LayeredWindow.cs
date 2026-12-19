using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static Frost.Native;

namespace Frost;

/// <summary>A borderless always-on-top window drawn with per-pixel transparency.
/// Fully transparent pixels let clicks through to whatever is underneath.</summary>
public class LayeredWindow : Form
{
    uint appBarMsg;
    bool appBarRegistered;
    public uint AppBarEdge = ABE_TOP;
    public int AppBarThickness;
    public event Action<bool> FullscreenAppChanged;

    public LayeredWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST);
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    public void SetBitmap(Bitmap bmp, Point screenPos)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(screenDc), hBmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hBmp = bmp.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(memDc, hBmp);
            var size = new SIZE(bmp.Width, bmp.Height);
            var src = new POINT(0, 0);
            var dst = new POINT(screenPos.X, screenPos.Y);
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
            if (hBmp != IntPtr.Zero) { SelectObject(memDc, old); DeleteObject(hBmp); }
            DeleteDC(memDc);
        }
    }

    // ---------- App bar: reserve a strip of the screen so maximised windows don't cover us ----------
    public void RegisterAppBar()
    {
        if (appBarRegistered || AppBarThickness <= 0) return;
        appBarMsg = RegisterWindowMessage("StellaAppBarMessage");
        var abd = new APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<APPBARDATA>(), hWnd = Handle, uCallbackMessage = appBarMsg };
        SHAppBarMessage(ABM_NEW, ref abd);
        appBarRegistered = true;
        PositionAppBar();
    }

    public void PositionAppBar()
    {
        if (!appBarRegistered) return;
        var b = Screen.PrimaryScreen.Bounds;
        var abd = new APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<APPBARDATA>(), hWnd = Handle, uEdge = AppBarEdge };
        abd.rc = new RECT { Left = b.Left, Right = b.Right, Top = b.Top, Bottom = b.Bottom };
        if (AppBarEdge == ABE_TOP) abd.rc.Bottom = b.Top + AppBarThickness; else abd.rc.Top = b.Bottom - AppBarThickness;
        SHAppBarMessage(ABM_QUERYPOS, ref abd);
        if (AppBarEdge == ABE_TOP) abd.rc.Bottom = abd.rc.Top + AppBarThickness; else abd.rc.Top = abd.rc.Bottom - AppBarThickness;
        SHAppBarMessage(ABM_SETPOS, ref abd);
    }

    public void UnregisterAppBar()
    {
        if (!appBarRegistered) return;
        var abd = new APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<APPBARDATA>(), hWnd = Handle };
        SHAppBarMessage(ABM_REMOVE, ref abd);
        appBarRegistered = false;
    }

    protected override void WndProc(ref Message m)
    {
        // a "close" from anywhere else (Alt+F4, another app, Task Manager's end-task button) is ignored; Stella UI closes its own windows when it quits
        if (m.Msg == 0x0010 /*WM_CLOSE*/ && !App.Quitting && GetType() != typeof(HelloWindow)) { m.Result = IntPtr.Zero; return; }
        if (appBarRegistered && m.Msg == appBarMsg)
        {
            switch (m.WParam.ToInt32())
            {
                case ABN_POSCHANGED: PositionAppBar(); if (App.Settings.HideTaskbar && App.Settings.Dock) BeginInvoke(new Action(Taskbar.Reassert)); break;
                case ABN_FULLSCREENAPP:
                    bool full = m.LParam != IntPtr.Zero;
                    // Windows also reports the desktop itself as "full screen" when it gets focus; ignore that.
                    if (full) { var fgw = GetForegroundWindow(); string c = ClassOf(fgw); if (c == "Progman" || c == "WorkerW") break; if (IsZoomed(fgw)) full = false; /* a maximised app is not full screen */ }
                    FullscreenAppChanged?.Invoke(full);
                    break;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 (or another app sending "close") must never take the bar or dock away; only Stella UI's own Quit closes them
        if (!App.Quitting && e.CloseReason is CloseReason.UserClosing or CloseReason.None) { e.Cancel = true; App.Mark($"blocked a close of {Text} ({e.CloseReason})"); return; }
        UnregisterAppBar(); base.OnFormClosing(e);
    }

    // ---------- drawing helpers ----------
    public static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new GraphicsPath(); float d = rad * 2;
        if (rad <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    public static Font UiFont(float px, FontStyle style = FontStyle.Regular)
    {
        foreach (var name in new[] { "Segoe UI Variable Text", "Segoe UI" })
        {
            try { var f = new Font(name, px, style, GraphicsUnit.Pixel); if (f.Name == name) return f; f.Dispose(); } catch { }
        }
        return new Font(FontFamily.GenericSansSerif, px, style, GraphicsUnit.Pixel);
    }
}
