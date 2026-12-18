using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Frost;

/// <summary>Small line icons drawn with code (no image files, no icon fonts). Each fits a square box.</summary>
public static class Icons
{
    public const string Wifi = "wifi", Bluetooth = "bt", Mic = "mic", Moon = "moon", Speaker = "spk", Mute = "mute", Sun = "sun",
        Note = "note", Prev = "prev", Next = "next", Play = "play", Pause = "pause", Search = "search", Star = "star",
        Home = "home", Clock = "clock", Gear = "gear", Globe = "globe", Chat = "chat", Plane = "plane", Night = "night", Bell = "bell",
        Leaf = "leaf", Hotspot = "hotspot", Pin = "pin", Snip = "snip", Lock = "lock", Cast = "cast", Project = "project", Grid = "grid",
        Person = "person", Shield = "shield", Refresh = "refresh", Power = "power", Disk = "disk", Info = "info", Display = "display",
        Brush = "brush", Timer = "timer", Plus = "plus", Minus = "minus", Close = "close", Max = "max", Min = "min", Send = "send",
        Chip = "chip", Sliders = "sliders", Keyboard = "keyboard";

    public static void Draw(Graphics g, string name, RectangleF r, Color c)
    {
        float u = r.Width / 24f;
        PointF P(float x, float y) => new(r.X + x * u, r.Y + y * u);
        using var pen = new Pen(c, Math.Max(1.2f, 2f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var br = new SolidBrush(c);
        var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
        switch (name)
        {
            case Wifi:
                g.DrawArc(pen, r.X + 2 * u, r.Y + 5 * u, 20 * u, 20 * u, 225, 90);
                g.DrawArc(pen, r.X + 5.5f * u, r.Y + 9 * u, 13 * u, 13 * u, 225, 90);
                g.DrawArc(pen, r.X + 9 * u, r.Y + 13 * u, 6 * u, 6 * u, 225, 90);
                g.FillEllipse(br, r.X + 10.6f * u, r.Y + 18.6f * u, 2.8f * u, 2.8f * u);
                break;
            case Bluetooth:
                g.DrawLines(pen, new[] { P(7, 7), P(17, 16), P(12, 21), P(12, 3), P(17, 8), P(7, 17) });
                break;
            case Mic:
                using (var p = LayeredWindow.RoundRect(new RectangleF(r.X + 8.5f * u, r.Y + 2.5f * u, 7 * u, 12 * u), 3.5f * u)) g.DrawPath(pen, p);
                g.DrawArc(pen, r.X + 5 * u, r.Y + 6 * u, 14 * u, 12 * u, 0, 180);
                g.DrawLine(pen, P(12, 18), P(12, 21.5f));
                break;
            case Moon:
                using (var path = new GraphicsPath())
                {
                    path.AddArc(r.X + 3 * u, r.Y + 3 * u, 18 * u, 18 * u, 300, 300);
                    path.AddArc(r.X + 9 * u, r.Y + 1 * u, 13 * u, 13 * u, 150, -240);
                    path.CloseFigure(); g.FillPath(br, path);
                }
                break;
            case Speaker:
            case Mute:
                g.FillPolygon(br, new[] { P(3, 9), P(8, 9), P(13, 4), P(13, 20), P(8, 15), P(3, 15) });
                if (name == Speaker) { g.DrawArc(pen, r.X + 11 * u, r.Y + 8 * u, 6 * u, 8 * u, -55, 110); g.DrawArc(pen, r.X + 11 * u, r.Y + 4.5f * u, 10 * u, 15 * u, -55, 110); }
                else { g.DrawLine(pen, P(16, 9), P(21, 15)); g.DrawLine(pen, P(21, 9), P(16, 15)); }
                break;
            case Sun:
                g.FillEllipse(br, r.X + 7.5f * u, r.Y + 7.5f * u, 9 * u, 9 * u);
                for (int i = 0; i < 8; i++) { double a = Math.PI / 4 * i; g.DrawLine(pen, P(12 + (float)Math.Cos(a) * 7.5f, 12 + (float)Math.Sin(a) * 7.5f), P(12 + (float)Math.Cos(a) * 10, 12 + (float)Math.Sin(a) * 10)); }
                break;
            case Note:
                g.DrawLines(pen, new[] { P(9, 18), P(9, 4), P(19, 2), P(19, 16) });
                g.FillEllipse(br, r.X + 4 * u, r.Y + 15 * u, 6 * u, 5 * u);
                g.FillEllipse(br, r.X + 14 * u, r.Y + 13 * u, 6 * u, 5 * u);
                break;
            case Play: g.FillPolygon(br, new[] { P(7, 3), P(21, 12), P(7, 21) }); break;
            case Pause: g.FillRectangle(br, r.X + 5 * u, r.Y + 3 * u, 5 * u, 18 * u); g.FillRectangle(br, r.X + 14 * u, r.Y + 3 * u, 5 * u, 18 * u); break;
            case Next: g.FillPolygon(br, new[] { P(3, 4), P(14, 12), P(3, 20) }); g.FillRectangle(br, r.X + 16 * u, r.Y + 4 * u, 4 * u, 16 * u); break;
            case Prev: g.FillPolygon(br, new[] { P(21, 4), P(10, 12), P(21, 20) }); g.FillRectangle(br, r.X + 4 * u, r.Y + 4 * u, 4 * u, 16 * u); break;
            case Search: g.DrawEllipse(pen, r.X + 3 * u, r.Y + 3 * u, 14 * u, 14 * u); g.DrawLine(pen, P(15, 15), P(21, 21)); break;
            case Home: g.DrawLines(pen, new[] { P(3, 11), P(12, 3.5f), P(21, 11) }); g.DrawLines(pen, new[] { P(5.5f, 9.5f), P(5.5f, 20.5f), P(18.5f, 20.5f), P(18.5f, 9.5f) }); g.DrawLines(pen, new[] { P(10, 20.5f), P(10, 14.5f), P(14, 14.5f), P(14, 20.5f) }); break;
            case Clock: g.DrawEllipse(pen, r.X + 3 * u, r.Y + 3 * u, 18 * u, 18 * u); g.DrawLines(pen, new[] { P(12, 7), P(12, 12), P(15.5f, 14) }); break;
            case Timer: g.DrawEllipse(pen, r.X + 4 * u, r.Y + 5 * u, 16 * u, 16 * u); g.DrawLine(pen, P(12, 13), P(12, 9)); g.DrawLine(pen, P(10, 2.5f), P(14, 2.5f)); g.DrawLine(pen, P(18.5f, 5.5f), P(20, 7)); break;
            case Gear:
                for (int i = 0; i < 8; i++) { double a = Math.PI / 4 * i; g.DrawLine(pen, P(12 + (float)Math.Cos(a) * 7.2f, 12 + (float)Math.Sin(a) * 7.2f), P(12 + (float)Math.Cos(a) * 9.6f, 12 + (float)Math.Sin(a) * 9.6f)); }
                g.DrawEllipse(pen, r.X + 5.5f * u, r.Y + 5.5f * u, 13 * u, 13 * u); g.DrawEllipse(pen, r.X + 9.5f * u, r.Y + 9.5f * u, 5 * u, 5 * u); break;
            case Globe: g.DrawEllipse(pen, r.X + 3 * u, r.Y + 3 * u, 18 * u, 18 * u); g.DrawEllipse(pen, r.X + 8 * u, r.Y + 3 * u, 8 * u, 18 * u); g.DrawLine(pen, P(3.5f, 12), P(20.5f, 12)); break;
            case Chat:
                using (var p = LayeredWindow.RoundRect(new RectangleF(r.X + 3 * u, r.Y + 4 * u, 18 * u, 13 * u), 4 * u)) g.DrawPath(pen, p);
                g.DrawLines(pen, new[] { P(8, 17), P(7, 21), P(12, 17) });
                g.FillPolygon(br, StarPoints(r.X + 12 * u, r.Y + 10.5f * u, 4 * u, 1.1f * u)); break;
            case Plane: g.FillPolygon(br, new[] { P(12, 2), P(13.6f, 4), P(13.6f, 9.5f), P(21, 14), P(21, 16), P(13.6f, 13.5f), P(13.6f, 18.5f), P(16, 20.5f), P(16, 22), P(12, 21), P(8, 22), P(8, 20.5f), P(10.4f, 18.5f), P(10.4f, 13.5f), P(3, 16), P(3, 14), P(10.4f, 9.5f), P(10.4f, 4) }); break;
            case Night:
                g.DrawArc(pen, r.X + 4 * u, r.Y + 4 * u, 16 * u, 16 * u, 90, 180);
                g.DrawLine(pen, P(12, 4), P(12, 20));
                for (int i = 0; i < 3; i++) g.DrawLine(pen, P(15, 8 + i * 4), P(19.5f, 8 + i * 4));
                break;
            case Bell:
                using (var path = new GraphicsPath()) { path.AddArc(r.X + 6 * u, r.Y + 3 * u, 12 * u, 12 * u, 180, 180); path.AddLine(P(18, 9), P(19, 17)); path.AddLine(P(5, 17), P(6, 9)); path.CloseFigure(); g.DrawPath(pen, path); }
                g.DrawLine(pen, P(10, 20.5f), P(14, 20.5f)); break;
            case Leaf:
                using (var path = new GraphicsPath()) { path.AddBezier(P(5, 19), P(3, 9), P(10, 4), P(20, 4)); path.AddBezier(P(20, 4), P(20, 14), P(15, 20), P(5, 19)); g.DrawPath(pen, path); }
                g.DrawLine(pen, P(5, 19), P(13, 11)); break;
            case Hotspot:
                g.FillEllipse(br, r.X + 10 * u, r.Y + 10 * u, 4 * u, 4 * u);
                g.DrawArc(pen, r.X + 6.5f * u, r.Y + 6.5f * u, 11 * u, 11 * u, 135, 90); g.DrawArc(pen, r.X + 6.5f * u, r.Y + 6.5f * u, 11 * u, 11 * u, -45, 90);
                g.DrawArc(pen, r.X + 2.5f * u, r.Y + 2.5f * u, 19 * u, 19 * u, 135, 90); g.DrawArc(pen, r.X + 2.5f * u, r.Y + 2.5f * u, 19 * u, 19 * u, -45, 90); break;
            case Pin:
                using (var path = new GraphicsPath()) { path.AddArc(r.X + 5 * u, r.Y + 2.5f * u, 14 * u, 14 * u, 150, 240); path.AddLine(P(18.1f, 13), P(12, 21.5f)); path.AddLine(P(12, 21.5f), P(5.9f, 13)); g.DrawPath(pen, path); }
                g.DrawEllipse(pen, r.X + 9.5f * u, r.Y + 7 * u, 5 * u, 5 * u); break;
            case Snip:
                g.DrawLines(pen, new[] { P(3, 8), P(3, 3), P(8, 3) }); g.DrawLines(pen, new[] { P(16, 3), P(21, 3), P(21, 8) });
                g.DrawLines(pen, new[] { P(21, 16), P(21, 21), P(16, 21) }); g.DrawLines(pen, new[] { P(8, 21), P(3, 21), P(3, 16) });
                g.DrawLine(pen, P(9, 12), P(15, 12)); g.DrawLine(pen, P(12, 9), P(12, 15)); break;
            case Lock:
                using (var p = LayeredWindow.RoundRect(new RectangleF(r.X + 5 * u, r.Y + 10.5f * u, 14 * u, 10.5f * u), 2.5f * u)) g.DrawPath(pen, p);
                g.DrawArc(pen, r.X + 8 * u, r.Y + 3 * u, 8 * u, 9 * u, 180, 180); g.DrawLine(pen, P(8, 7.5f), P(8, 10.5f)); g.DrawLine(pen, P(16, 7.5f), P(16, 10.5f)); break;
            case Cast:
                g.DrawLines(pen, new[] { P(3, 9), P(3, 5), P(21, 5), P(21, 19), P(14, 19) });
                g.DrawArc(pen, r.X - 5 * u, r.Y + 11 * u, 16 * u, 16 * u, 270, 90); g.DrawArc(pen, r.X - 1 * u, r.Y + 15 * u, 8 * u, 8 * u, 270, 90);
                g.FillEllipse(br, r.X + 2 * u, r.Y + 18 * u, 2.6f * u, 2.6f * u); break;
            case Project:
            case Display:
                using (var p = LayeredWindow.RoundRect(new RectangleF(r.X + 2.5f * u, r.Y + 4 * u, (name == Project ? 13 : 19) * u, 12 * u), 2 * u)) g.DrawPath(pen, p);
                if (name == Project) using (var p = LayeredWindow.RoundRect(new RectangleF(r.X + 10 * u, r.Y + 9 * u, 11.5f * u, 9 * u), 2 * u)) { g.FillPath(br, p); }
                else { g.DrawLine(pen, P(12, 16), P(12, 20)); g.DrawLine(pen, P(8, 20.5f), P(16, 20.5f)); }
                break;
            case Grid: for (int y = 0; y < 3; y++) for (int x = 0; x < 3; x++) g.FillEllipse(br, r.X + (4.2f + x * 6.4f) * u, r.Y + (4.2f + y * 6.4f) * u, 3.2f * u, 3.2f * u); break;
            case Person: g.DrawEllipse(pen, r.X + 8 * u, r.Y + 3 * u, 8 * u, 8 * u); g.DrawArc(pen, r.X + 4 * u, r.Y + 13.5f * u, 16 * u, 14 * u, 180, 180); break;
            case Shield:
                using (var path = new GraphicsPath()) { path.AddLines(new[] { P(12, 2.5f), P(20, 5.5f), P(20, 11) }); path.AddBezier(P(20, 11), P(20, 16.5f), P(16, 19.5f), P(12, 21.5f)); path.AddBezier(P(12, 21.5f), P(8, 19.5f), P(4, 16.5f), P(4, 11)); path.AddLine(P(4, 11), P(4, 5.5f)); path.CloseFigure(); g.DrawPath(pen, path); }
                break;
            case Refresh:
                g.DrawArc(pen, r.X + 4 * u, r.Y + 4 * u, 16 * u, 16 * u, 300, 280);
                g.DrawLines(pen, new[] { P(15.5f, 3), P(19.5f, 5.3f), P(17.5f, 9.3f) }); break;
            case Power: g.DrawArc(pen, r.X + 4 * u, r.Y + 4.5f * u, 16 * u, 16 * u, -55, 290); g.DrawLine(pen, P(12, 2.5f), P(12, 11)); break;
            case Disk:
                using (var p = LayeredWindow.RoundRect(new RectangleF(r.X + 3 * u, r.Y + 6 * u, 18 * u, 12 * u), 3 * u)) g.DrawPath(pen, p);
                g.FillEllipse(br, r.X + 15.5f * u, r.Y + 10.7f * u, 2.6f * u, 2.6f * u); g.DrawLine(pen, P(6.5f, 12), P(11, 12)); break;
            case Info: g.DrawEllipse(pen, r.X + 3 * u, r.Y + 3 * u, 18 * u, 18 * u); g.DrawLine(pen, P(12, 11), P(12, 16.5f)); g.FillEllipse(br, r.X + 10.8f * u, r.Y + 6.6f * u, 2.4f * u, 2.4f * u); break;
            case Brush:
                g.DrawLine(pen, P(20, 4), P(11, 13));
                using (var path = new GraphicsPath()) { path.AddBezier(P(10, 12.5f), P(6, 12.5f), P(6, 17), P(4, 20.5f)); path.AddBezier(P(4, 20.5f), P(9, 20.5f), P(12, 18), P(11.5f, 14)); g.FillPath(br, path); }
                break;
            case Plus: g.DrawLine(pen, P(12, 5), P(12, 19)); g.DrawLine(pen, P(5, 12), P(19, 12)); break;
            case Minus: case Min: g.DrawLine(pen, P(5, 12), P(19, 12)); break;
            case Close: g.DrawLine(pen, P(6, 6), P(18, 18)); g.DrawLine(pen, P(18, 6), P(6, 18)); break;
            case Max: g.DrawLines(pen, new[] { P(13, 5), P(19, 5), P(19, 11) }); g.DrawLines(pen, new[] { P(11, 19), P(5, 19), P(5, 13) }); g.DrawLine(pen, P(19, 5), P(13.5f, 10.5f)); g.DrawLine(pen, P(5, 19), P(10.5f, 13.5f)); break;
            case Send: g.DrawLine(pen, P(12, 20), P(12, 5)); g.DrawLines(pen, new[] { P(6, 11), P(12, 4.5f), P(18, 11) }); break;
            case Chip:
                using (var p = LayeredWindow.RoundRect(new RectangleF(r.X + 6 * u, r.Y + 6 * u, 12 * u, 12 * u), 2 * u)) g.DrawPath(pen, p);
                for (int i = 0; i < 3; i++) { float k = 9 + i * 3; g.DrawLine(pen, P(k, 2.5f), P(k, 5)); g.DrawLine(pen, P(k, 19), P(k, 21.5f)); g.DrawLine(pen, P(2.5f, k), P(5, k)); g.DrawLine(pen, P(19, k), P(21.5f, k)); }
                break;
            case Sliders:
                for (int i = 0; i < 3; i++) { float x = 6 + i * 6, k = i == 1 ? 15 : 9; g.DrawLine(pen, P(x, 4), P(x, 20)); g.FillEllipse(br, r.X + (x - 2.3f) * u, r.Y + (k - 2.3f) * u, 4.6f * u, 4.6f * u); }
                break;
            case Keyboard:
                using (var p = LayeredWindow.RoundRect(new RectangleF(r.X + 2.5f * u, r.Y + 6 * u, 19 * u, 12 * u), 2.5f * u)) g.DrawPath(pen, p);
                for (int i = 0; i < 4; i++) g.FillRectangle(br, r.X + (6 + i * 3.6f) * u, r.Y + 9.3f * u, 1.8f * u, 1.8f * u);
                g.DrawLine(pen, P(8, 14.5f), P(16, 14.5f)); break;
            case Star: g.FillPolygon(br, StarPoints(r.X + 11 * u, r.Y + 13 * u, 10 * u, 2.6f * u)); g.FillPolygon(br, StarPoints(r.X + 20 * u, r.Y + 4 * u, 3.6f * u, 1 * u)); break;
        }
        g.SmoothingMode = old;
    }

    public static PointF[] StarPoints(float cx, float cy, float R, float r)
    {
        var pts = new PointF[8];
        for (int i = 0; i < 8; i++) { double a = -Math.PI / 2 + i * Math.PI / 4; float d = i % 2 == 0 ? R : r; pts[i] = new PointF(cx + (float)Math.Cos(a) * d, cy + (float)Math.Sin(a) * d); }
        return pts;
    }
}
