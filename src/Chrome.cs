using System.Numerics;

namespace SpatialHud;

/// <summary>
/// What every panel wears: the top bar, its small controls, and the panel icons. Rhen, 2026-12-06: "every panel to
/// have a top bar, with the top left showing the icon of what it is, a brief descript title and a top right close
/// and minimize button", then "remove all of the yellow move markers and add the scale marker and the transparency
/// marker to the bars". So a bar reads, left to right: icon, title, an optional collapse triangle, and at the right
/// opacity, scale, minimize, close. A panel is moved by pulling its bar anywhere else.
///
/// <para>This file draws and measures only. It knows nothing of clicks: <see cref="Bar"/> hands back where each
/// control is (<see cref="BarSpots"/>) and the mod that owns the panel makes those places work. That keeps the file
/// free of anything but <see cref="Pen"/>, so DebrisSweep and ProcAeroParts carry a copy of it (and of Icons.cs)
/// with only the namespace changed, the way DebrisSweep already carries Pen.cs.</para>
///
/// <para>The drawings and sizes come from the design canvas "KSA mod panels: proposed look", board "KSA today, with
/// the top bar". The icons themselves are in Icons.cs, made by tools/make_icons.py.</para>
/// </summary>
internal static partial class Chrome
{
    // The flight panel's text colours (ProcAeroParts FlightHud), for every panel: owner, 2026-12-09, "all the spatial UI is
    // a bit dark, we should try to get them all to more closely match the flight panel". Were e6ebf2 and 8e9bb0; Dim raised again to c8cdd6 the same day ("brighten up all the text").
    public static readonly Rgb Ink = new(0xff, 0xff, 0xff), Dim = new(0xc8, 0xcd, 0xd6), Blue = new(0x5a, 0xa9, 0xff),
        Black = new(0, 0, 0), Warn = new(0xff, 0x5d, 0x4d), Caution = new(0xff, 0xc8, 0x57);

    /// <summary>The bar's height in the panel's own units (multiply by the panel's text scale).</summary>
    public const float BarHeight = 22f;
    /// <summary>How much darker the bar was than the panel's own black, as on the canvas (0.78 over 0.55). Kept for the minimized icon's callers; the bar itself goes by <see cref="BarBlack"/>.</summary>
    public const float BarDarker = 0.23f;

    /// <summary>
    /// Every bar's outline and black (Rhen, 2026-12-06: "make the navball bar designed in blender the standard for
    /// all bars ... for all of them including the navball make it a black bar that can fade in transparency with
    /// the option without the white outline"). The outline is his Blender object "NavballTopBarExample": a band
    /// that is thin in the middle, with a thicker wing at each end and a soft shoulder between. The left wing
    /// holds the icon and the title, the right wing the four controls. The bottom edge is straight and sits on the
    /// panel. The navball's own bar is the same outline bent round the ball (HudChrome.cs).
    /// <para><see cref="Outline"/> is the option: the white line round the bar, on or off. SpatialHud's settings
    /// list sets it (BARS: OUTLINE, PLAIN) and the other mods read it from there (PanelMenu.BarOutline).</para>
    /// </summary>
    public static bool Outline = true;
    /// <summary>The thin middle's height and the shoulder's length, in the panel's own units: the navball bar's 6.6 and 14.8 of 15.1, on this bar's 22.</summary>
    public const float BarThin = 9.6f, BarShoulder = 21.6f;
    /// <summary>The bar's black for a panel's opacity setting, 0 to 1: nothing at nothing, the canvas's 0.78 at the default 0.55, and no more than 0.92.</summary>
    public static float BarBlack(float level) => MathF.Min(0.92f, MathF.Max(0f, level) * 1.4f);

    /// <summary>
    /// The bar's outline between <paramref name="min"/> and <paramref name="max"/>, filled black and, with
    /// <see cref="Outline"/>, lined. The left wing ends at <paramref name="a"/> and the right one begins at
    /// <paramref name="b"/>. With no room between them for two shoulders the bar is a plain box.
    /// </summary>
    public static void BarShape(Pen p, Vector2 min, Vector2 max, float a, float b, float s, float level)
    {
        float black = BarBlack(level), sh = BarShoulder * s, room = b - a;
        if (room < 2f * sh + 6f * s) sh = (room - 6f * s) * 0.5f;
        Span<Vector2> pts = stackalloc Vector2[24];
        int n = 0;
        if (sh < 6f * s)
        {
            pts[n++] = min; pts[n++] = new Vector2(max.X, min.Y); pts[n++] = max; pts[n++] = new Vector2(min.X, max.Y);
            if (black > 0.004f) p.RectFilled(min, max, Black, black);
        }
        else
        {
            float yt = MathF.Round(max.Y - BarThin * s);
            // a cubic that leaves and arrives level: the two middle points sit half way along, each at its own end's height
            void Shoulder(Span<Vector2> o, float x0, float y0, float x1, float y1)
            {
                float xm = (x0 + x1) * 0.5f;
                for (int i = 1; i < 8; i++)
                {
                    float t = i / 8f, p0 = (1 - t) * (1 - t) * (1 - t), p1 = 3 * (1 - t) * (1 - t) * t, p2 = 3 * (1 - t) * t * t, p3 = t * t * t;
                    o[n++] = new Vector2(p0 * x0 + p1 * xm + p2 * xm + p3 * x1, p0 * y0 + p1 * y0 + p2 * y1 + p3 * y1);
                }
            }
            pts[n++] = min; pts[n++] = new Vector2(a, min.Y);
            Shoulder(pts, a, min.Y, a + sh, yt);
            pts[n++] = new Vector2(a + sh, yt); pts[n++] = new Vector2(b - sh, yt);
            Shoulder(pts, b - sh, yt, b, min.Y);
            pts[n++] = new Vector2(b, min.Y); pts[n++] = new Vector2(max.X, min.Y);
            pts[n++] = max; pts[n++] = new Vector2(min.X, max.Y);
            if (black > 0.004f) p.Fill(pts[..n], Black, black);
        }
        if (Outline) for (int i = 0; i < n; i++) p.Line(pts[i], pts[(i + 1) % n], Ink, 0.9f);
    }

    public readonly record struct Spot(Vector2 Min, Vector2 Max)
    {
        public bool Has(Vector2 m) => m.X >= Min.X && m.X <= Max.X && m.Y >= Min.Y && m.Y <= Max.Y;
        public Vector2 Mid => (Min + Max) * 0.5f;
    }

    /// <summary>Where a drawn bar's parts are on screen. <see cref="Toggle"/> is empty for a panel that does not collapse.</summary>
    public readonly record struct BarSpots(Spot Bar, Spot Toggle, Spot Fade, Spot Scale, Spot Minimize, Spot Close, bool HasToggle);

    public enum Ctl { Fade, Scale, Minimize, Close, Collapse, Expand }

    /// <summary>
    /// One panel icon, centred on <paramref name="centre"/> and <paramref name="size"/> pixels across. Parts that
    /// have a color of their own in the drawing keep it unless <paramref name="mono"/> is set (an icon in an
    /// alert color is all that color). <paramref name="turn"/> turns it, in radians, clockwise on screen.
    /// <paramref name="edged"/> gives every line the pen's dark edge.
    /// </summary>
    public static void Icon(Pen p, string id, Vector2 centre, float size, Rgb col, float alpha, float turn = 0f, bool mono = false, bool edged = false)
    {
        if (alpha <= 0.01f || !Icons.TryGetValue(id, out Shape[]? shapes)) return;
        float k = size / 24f, c = MathF.Cos(turn), s = MathF.Sin(turn);
        bool under = p.Under;
        // On a bar's black a dark edge under every short piece only thickens the drawing. Over the open view
        // (the navball's buttons) the edge is what keeps a thin line readable, so the caller asks for it.
        p.Under = edged;
        Span<Vector2> pts = stackalloc Vector2[128];
        foreach (Shape sh in shapes)
        {
            int n = Math.Min(sh.P.Length / 2, pts.Length);
            for (int i = 0; i < n; i++)
            {
                float x = (sh.P[2 * i] - 12f) * k, y = (sh.P[2 * i + 1] - 12f) * k;
                pts[i] = centre + new Vector2(x * c - y * s, x * s + y * c);
            }
            Rgb ink = mono || sh.Rgb < 0 ? col : new Rgb((byte)(sh.Rgb >> 16), (byte)(sh.Rgb >> 8), (byte)sh.Rgb);
            if (sh.Fill) p.Fill(pts[..n], ink, alpha);
            else
            {
                float w = MathF.Max(1f, sh.Width * k);
                for (int i = 0; i + 1 < n; i++) p.Line(pts[i], pts[i + 1], ink, alpha, w);
            }
        }
        p.Under = under;
    }

    /// <summary>
    /// One of the bar's small controls, <paramref name="size"/> pixels across. Opacity is a circle filled from the
    /// bottom as far as the panel's black is dark; scale is the blue corner triangle the HUD has always used;
    /// minimize is a low line; close is a cross; collapse and expand are a triangle pointing up or down.
    /// </summary>
    public static void Control(Pen p, Ctl kind, Vector2 centre, float size, bool hot, float level = 0.5f, float turn = 0f)
    {
        float k = size / 24f, c = MathF.Cos(turn), s = MathF.Sin(turn);
        Vector2 T(float x, float y) => centre + new Vector2(x * c - y * s, x * s + y * c) * k;
        Rgb col = hot ? Ink : Dim;
        float a = hot ? 1f : 0.9f, w = MathF.Max(1f, 1.5f * k);
        bool under = p.Under;
        p.Under = false;
        switch (kind)
        {
            case Ctl.Fade:
            {
                level = Math.Clamp(level, 0f, 1f);
                if (level > 0.02f)
                {
                    // the part of the circle below the chord at height 8 - 16 level (y runs down)
                    float q = Math.Clamp(1f - 2f * level, -1f, 1f), t0 = MathF.Asin(q), t1 = MathF.PI - t0;
                    const int N = 18;
                    Span<Vector2> seg = stackalloc Vector2[N + 1];
                    for (int i = 0; i <= N; i++)
                    {
                        float t = t0 + (t1 - t0) * i / N;
                        seg[i] = T(8f * MathF.Cos(t), 8f * MathF.Sin(t));
                    }
                    p.Fill(seg, col, a * 0.85f);
                }
                p.Circle(centre, 8f * k, col, a, w);
                break;
            }
            case Ctl.Scale:
                p.Triangle(T(-8f, 8f), T(8f, 8f), T(8f, -8f), Blue, hot ? 1f : 0.85f, true);
                break;
            case Ctl.Minimize:
                p.Line(T(-7f, 6.5f), T(7f, 6.5f), col, a, w);
                break;
            case Ctl.Close:
                p.Line(T(-6f, -6f), T(6f, 6f), col, a, w);
                p.Line(T(6f, -6f), T(-6f, 6f), col, a, w);
                break;
            case Ctl.Collapse:
                p.Triangle(T(-6.5f, 4.5f), T(0f, -4.5f), T(6.5f, 4.5f), Ink, hot ? 1f : 0.85f, true);
                break;
            case Ctl.Expand:
                p.Triangle(T(-6.5f, -4.5f), T(0f, 4.5f), T(6.5f, -4.5f), Ink, hot ? 1f : 0.85f, true);
                break;
        }
        p.Under = under;
    }

    /// <summary>The narrowest a bar can be and still hold its icon, its title and its controls. A panel narrower than this is widened to it.</summary>
    public static float BarMinWidth(Pen p, string title, bool toggle, float s) =>
        (9f + 13f + 7f) * s + p.TextWidth(title, TitleSize * s) + (toggle ? 21f * s : 0f) + 10f * s + 4f * Pitch * s + 4f * s;

    private const float TitleSize = 9f, Pitch = 18f, CtlSize = 11f;

    /// <summary>
    /// Draws a bar whose top left corner is <paramref name="min"/>, <paramref name="width"/> pixels wide, at the
    /// panel's text scale <paramref name="s"/>. <paramref name="expanded"/> is null for a panel that does not
    /// collapse. <paramref name="level"/> is the panel's own black, 0 to 1, shown in the opacity control.
    /// <paramref name="held"/> names a control being pulled ("fade", "scale"), which stays lit while the pointer runs ahead of it.
    /// </summary>
    public static BarSpots Bar(Pen p, Vector2 min, float width, float s, string icon, string title, bool? expanded, float level, Vector2 mouse, string? held = null)
    {
        float bh = MathF.Round(BarHeight * s);
        Vector2 max = min + new Vector2(width, bh);
        float cy = min.Y + bh * 0.5f;
        // the wings: the left one to the end of the title (and the collapse triangle), the right one from the first control
        float wingA = min.X + 29f * s + p.TextWidth(title, TitleSize * s) + 5f * s + (expanded is null ? 0f : 18f * s) + 2f * s;
        float wingB = max.X - (4f + 4f * Pitch) * s - 2f * s;
        BarShape(p, min, max, wingA, wingB, s, level);
        // On the bar's black a dark edge under every short piece only thickens the drawing. On a bar faded most of the
        // way out the edge is what keeps the title and the controls readable over the view.
        bool under = p.Under;
        p.Under = BarBlack(level) < 0.45f;

        float x = min.X + 9f * s;
        Icon(p, icon, new Vector2(x + 6.5f * s, cy), 13f * s, Ink, 1f);
        x += 20f * s;
        x += p.Text(new Vector2(x, cy), title, Ink, 0.95f, TitleSize * s) + 5f * s;

        Vector2 half = new(Pitch * 0.5f * s, bh * 0.5f);
        Spot At(float cx) => new(new Vector2(cx, cy) - half, new Vector2(cx, cy) + half);
        Spot toggle = default;
        if (expanded is { } open)
        {
            toggle = At(x + 8f * s);
            Control(p, open ? Ctl.Collapse : Ctl.Expand, toggle.Mid, CtlSize * s, toggle.Has(mouse));
        }
        float xr = max.X - (4f + Pitch * 0.5f) * s;
        Spot close = At(xr), mini = At(xr - Pitch * s), scale = At(xr - 2f * Pitch * s), fade = At(xr - 3f * Pitch * s);
        Control(p, Ctl.Close, close.Mid, CtlSize * s, close.Has(mouse));
        Control(p, Ctl.Minimize, mini.Mid, CtlSize * s, mini.Has(mouse));
        Control(p, Ctl.Scale, scale.Mid, CtlSize * s, held == "scale" || scale.Has(mouse));
        Control(p, Ctl.Fade, fade.Mid, CtlSize * s, held == "fade" || fade.Has(mouse), level);
        p.Under = under;
        return new BarSpots(new Spot(min, max), toggle, fade, scale, mini, close, expanded is not null);
    }

    /// <summary>The short name of the control under the pointer, for a line of text beside it; null when the pointer is on none.</summary>
    public static string? Tip(in BarSpots b, Vector2 m, float level, bool? expanded)
    {
        if (!b.Bar.Has(m)) return null;
        if (b.Close.Has(m)) return "CLOSE";
        if (b.Minimize.Has(m)) return "MINIMIZE";
        if (b.Scale.Has(m)) return "SCALE";
        if (b.Fade.Has(m)) return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"OPACITY {MathF.Round(level * 100f):0}%");
        if (b.HasToggle && b.Toggle.Has(m)) return expanded == true ? "COLLAPSE" : "EXPAND";
        return null;
    }

    /// <summary>A minimized panel: its icon in a small black square where the panel's bar began. <paramref name="alert"/> 1 is caution (amber), 2 is warning (red).</summary>
    public static Spot Mini(Pen p, Vector2 min, float s, string icon, int alert, float level, Vector2 mouse)
    {
        float side = MathF.Round(MiniSide * s);
        Spot spot = new(min, min + new Vector2(side));
        bool hot = spot.Has(mouse);
        p.RectFilled(spot.Min, spot.Max, Black, MathF.Max(0.55f, level));
        Icon(p, icon, spot.Mid, 16f * s, alert >= 2 ? Warn : alert == 1 ? Caution : Ink, hot || alert > 0 ? 1f : 0.85f, 0f, alert > 0);
        return spot;
    }

    public const float MiniSide = 26f;
}
