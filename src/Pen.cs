using System.Numerics;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace SpatialHud;

/// <summary>A colour without its opacity. Every draw call gives the opacity, because most of the HUD is drawn dimmed.</summary>
internal readonly struct Rgb(byte r, byte g, byte b)
{
    public readonly byte R = r, G = g, B = b;
    public ImColor8 A(float alpha) => new(R, G, B, (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255));
    public static Rgb From(float4 c) => new((byte)Math.Clamp((int)(c.X * 255f), 0, 255), (byte)Math.Clamp((int)(c.Y * 255f), 0, 255), (byte)Math.Clamp((int)(c.Z * 255f), 0, 255));
}

/// <summary>
/// The drawing layer: thin lines, arcs, and text on one ImGui draw list, in screen pixels.
///
/// <para>Everything takes <see cref="Vector2"/> and converts at the call, so the HUD's own maths never touches
/// the engine's vector types. Angles are radians measured the way ImGui measures them: from +X, growing
/// clockwise on screen (Y is down), so 90 degrees is straight down and 270 is straight up.</para>
///
/// <para>Text always gets a dark edge. The HUD has no panels behind it, so a readout over a sunlit planet
/// or the craft's white hull would otherwise disappear.</para>
/// </summary>
internal sealed class Pen
{
    public static readonly Rgb Shadow = new(0x08, 0x0b, 0x12);

    public ImDrawListPtr Dl;
    public ImFontPtr Font;
    /// <summary>The size ImGui's current font is measured at; CalcTextSize answers in this size.</summary>
    public float FontBase = 13f;
    /// <summary>The hairline width used for almost every stroke.</summary>
    public float Hair = 1f;
    /// <summary>Multiplies every text size. The sizes in the HUD's code are the mockup's; the game's font reads smaller.</summary>
    public float TextScale = 1.25f;
    /// <summary>
    /// Draw a dark, slightly wider stroke under every line. A one-pixel pale line is lost over sunlit cloud
    /// or a white hull; over black space the dark stroke cannot be seen, so the line still looks as thin.
    /// </summary>
    public bool Under = true;

    private static float2 F(Vector2 v) => new(v.X, v.Y);

    /// <summary>
    /// The smallest box round everything drawn since <see cref="ResetBounds"/>. A group's black backing is sized
    /// from it, so the black covers every word of the group (Rhen, 2026-12-04: "a lot of them need black
    /// backgrounds fully covering the text").
    /// </summary>
    public Vector2 BoundsMin = new(float.MaxValue), BoundsMax = new(float.MinValue);
    public bool HasBounds => BoundsMax.X >= BoundsMin.X && BoundsMax.Y >= BoundsMin.Y;
    public void ResetBounds() { BoundsMin = new(float.MaxValue); BoundsMax = new(float.MinValue); }
    private void Grow(Vector2 p, float pad = 0f)
    {
        if (!Ok(p)) return;
        BoundsMin = Vector2.Min(BoundsMin, p - new Vector2(pad));
        BoundsMax = Vector2.Max(BoundsMax, p + new Vector2(pad));
    }
    private void GrowArc(Vector2 c, float radius, float a0, float a1, float pad)
    {
        for (int i = 0; i <= 12; i++)
        {
            float a = a0 + (a1 - a0) * i / 12f;
            Grow(c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius, pad);
        }
    }

    public void Begin(ImDrawListPtr dl)
    {
        ResetBounds();
        Dl = dl;
        Font = ImGui.GetFont();
        FontBase = MathF.Max(1f, ImGui.GetFontSize());
    }

    public void Line(Vector2 a, Vector2 b, Rgb col, float alpha, float width = 0f)
    {
        if (alpha <= 0.01f || !Ok(a) || !Ok(b)) return;
        float w = width > 0f ? width : Hair;
        Grow(a, w + 1f); Grow(b, w + 1f);
        if (Under) Dl.AddLine(F(a), F(b), Shadow.A(alpha * 0.55f), w + 2f);
        Dl.AddLine(F(a), F(b), col.A(alpha), w);
    }

    /// <summary>A dashed line: <paramref name="on"/> pixels drawn, <paramref name="off"/> pixels skipped.</summary>
    public void Dash(Vector2 a, Vector2 b, Rgb col, float alpha, float on, float off, float width = 0f)
    {
        if (alpha <= 0.01f || !Ok(a) || !Ok(b)) return;
        float len = Vector2.Distance(a, b);
        if (len < 0.5f) return;
        Vector2 d = (b - a) / len;
        for (float t = 0f; t < len; t += on + off)
            Line(a + d * t, a + d * MathF.Min(len, t + on), col, alpha, width);
    }

    public void Circle(Vector2 c, float radius, Rgb col, float alpha, float width = 0f, int segments = 0)
    {
        if (alpha <= 0.01f || !Ok(c)) return;
        float w = width > 0f ? width : Hair;
        Grow(c, radius + w + 1f);
        if (Under) Dl.AddCircle(F(c), radius, Shadow.A(alpha * 0.55f), segments, w + 2f);
        Dl.AddCircle(F(c), radius, col.A(alpha), segments, w);
    }

    public void Disc(Vector2 c, float radius, Rgb col, float alpha)
    {
        if (alpha <= 0.01f || !Ok(c)) return;
        Grow(c, radius);
        Dl.AddCircleFilled(F(c), radius, col.A(alpha));
    }

    public void Rect(Vector2 min, Vector2 max, Rgb col, float alpha, float width = 0f)
    {
        if (alpha <= 0.01f) return;
        Grow(min); Grow(max);
        Dl.AddRect(F(min), F(max), col.A(alpha), 0f, ImDrawFlags.None, width > 0f ? width : Hair);
    }

    public void RectFilled(Vector2 min, Vector2 max, Rgb col, float alpha, float rounding = 0f)
    {
        if (alpha <= 0.01f) return;
        Grow(min); Grow(max);
        Dl.AddRectFilled(F(min), F(max), col.A(alpha), rounding);
    }

    public void Triangle(Vector2 a, Vector2 b, Vector2 c, Rgb col, float alpha, bool filled, float width = 0f)
    {
        if (alpha <= 0.01f) return;
        Grow(a); Grow(b); Grow(c);
        if (filled) Dl.AddTriangleFilled(F(a), F(b), F(c), col.A(alpha));
        else Dl.AddTriangle(F(a), F(b), F(c), col.A(alpha), width > 0f ? width : Hair);
    }

    /// <summary>An arc of a circle from <paramref name="a0"/> to <paramref name="a1"/> (either direction).</summary>
    public void Arc(Vector2 c, float radius, float a0, float a1, Rgb col, float alpha, float width = 0f)
    {
        if (alpha <= 0.01f || radius <= 0.5f || MathF.Abs(a1 - a0) < 1e-4f) return;
        int segs = Math.Clamp((int)(MathF.Abs(a1 - a0) * radius / 6f), 4, 160);
        float w = width > 0f ? width : Hair;
        GrowArc(c, radius, a0, a1, w + 1f);
        if (Under)
        {
            Dl.PathClear();
            Dl.PathArcTo(F(c), radius, MathF.Min(a0, a1), MathF.Max(a0, a1), segs);
            Dl.PathStroke(Shadow.A(alpha * 0.55f), ImDrawFlags.None, w + 2f);
        }
        Dl.PathClear();
        Dl.PathArcTo(F(c), radius, MathF.Min(a0, a1), MathF.Max(a0, a1), segs);
        Dl.PathStroke(col.A(alpha), ImDrawFlags.None, w);
    }

    /// <summary>A filled band along an arc: the arc stroked as wide as the band is deep. The dark ground under the attitude list.</summary>
    public void Band(Vector2 c, float radius, float a0, float a1, float thickness, Rgb col, float alpha)
    {
        if (alpha <= 0.01f || radius <= thickness * 0.5f + 1f || MathF.Abs(a1 - a0) < 1e-4f) return;
        int segs = Math.Clamp((int)(MathF.Abs(a1 - a0) * (radius + thickness * 0.5f) / 5f), 8, 240);
        GrowArc(c, radius, a0, a1, thickness * 0.5f);
        Dl.PathClear();
        Dl.PathArcTo(F(c), radius, MathF.Min(a0, a1), MathF.Max(a0, a1), segs);
        Dl.PathStroke(col.A(alpha), ImDrawFlags.None, thickness);
    }

    /// <summary>A filled shape through the given points, which need not be convex (a crescent, say). One shape, so no seams show through when it is part clear.</summary>
    public void Fill(ReadOnlySpan<Vector2> pts, Rgb col, float alpha)
    {
        if (alpha <= 0.01f || pts.Length < 3) return;
        Span<float2> f = stackalloc float2[pts.Length];
        for (int i = 0; i < pts.Length; i++)
        {
            if (!Ok(pts[i])) return;
            f[i] = F(pts[i]);
        }
        foreach (Vector2 q in pts) Grow(q);
        Dl.AddConcavePolyFilled(f, col.A(alpha));
    }

    /// <summary>A closed outline through the given points.</summary>
    public void Poly(ReadOnlySpan<Vector2> pts, Rgb col, float alpha, float width = 0f)
    {
        for (int i = 0; i < pts.Length; i++) Line(pts[i], pts[(i + 1) % pts.Length], col, alpha, width);
    }

    /// <summary>The width of text at a size given in the HUD's own units (before <see cref="TextScale"/>).</summary>
    public float TextWidth(string s, float size) => s.Length == 0 ? 0f : ImGui.CalcTextSize(s).X * size * TextScale / FontBase;

    /// <summary>
    /// One line of text. <paramref name="align"/> is 0 for left, 0.5 for centred, 1 for right; the text is
    /// centred vertically on <paramref name="at"/>. Returns the width drawn.
    /// </summary>
    /// <summary>How much brighter every text is drawn than its caller asks (see Text).</summary>
    public const float TextLift = 1.3f;

    public float Text(Vector2 at, string s, Rgb col, float alpha, float size, float align = 0f)
    {
        // Every text a third brighter than asked, capped at full: owner, 2026-12-09, "can you brighten up all the text in
        // all of the UIs?". Multiplied, not lifted, so a text faded to nothing stays nothing.
        alpha = MathF.Min(1f, alpha * TextLift);
        if (s.Length == 0 || alpha <= 0.01f || !Ok(at)) return 0f;
        float w = TextWidth(s, size);
        size *= TextScale;
        // whole pixels: text drawn between pixels is soft
        Vector2 p = new(MathF.Round(at.X - w * align), MathF.Round(at.Y - size * 0.5f));
        Grow(p - Vector2.One); Grow(p + new Vector2(w, size) + Vector2.One);
        ImColor8 edge = Shadow.A(alpha * 0.85f);
        Dl.AddText(Font, size, F(p + new Vector2(1, 1)), edge, s);
        Dl.AddText(Font, size, F(p + new Vector2(-1, 1)), edge, s);
        Dl.AddText(Font, size, F(p + new Vector2(1, -1)), edge, s);
        Dl.AddText(Font, size, F(p + new Vector2(-1, -1)), edge, s);
        Dl.AddText(Font, size, F(p), col.A(alpha), s);
        return w;
    }

    /// <summary>The angle a word covers when bent round a circle of the given radius.</summary>
    public float BentSpan(string s, float radius, float size, float spacing = 1.2f)
    {
        float total = -spacing;
        foreach (char ch in s) total += TextWidth(ch.ToString(), size) + spacing;
        return MathF.Max(0f, total) / radius;
    }

    /// <summary>
    /// A word bent along a circle, centred on <paramref name="angle"/>. Each letter is drawn upright and then
    /// its vertices are turned about the letter's own centre, which is the only way to rotate text in ImGui.
    /// Along the top of a circle the word runs clockwise; along the bottom it runs the other way, so it still
    /// reads left to right. Meant for fixed, short words near the top or bottom, where letters stay close to
    /// upright; a changing number set this way jitters.
    /// </summary>
    public void BentText(Vector2 centre, float radius, float angle, string s, Rgb col, float alpha, float size, bool bottom, float spacing = 1.2f)
    {
        if (s.Length == 0 || alpha <= 0.01f) return;
        float dir = bottom ? -1f : 1f;
        float a = angle - dir * BentSpan(s, radius, size, spacing) * 0.5f;
        float px = size * TextScale;
        ImColor8 edge = Shadow.A(alpha * 0.85f), ink = col.A(alpha);
        foreach (char ch in s)
        {
            string one = ch.ToString();
            float cw = TextWidth(one, size);
            float am = a + dir * cw * 0.5f / radius;
            Vector2 mid = centre + new Vector2(MathF.Cos(am), MathF.Sin(am)) * radius;
            Vector2 p = new(mid.X - cw * 0.5f, mid.Y - px * 0.5f);
            Grow(mid, px * 0.75f);
            int first = Dl.VtxBuffer.Count;
            Dl.AddText(Font, px, F(p + new Vector2(1, 1)), edge, one);
            Dl.AddText(Font, px, F(p + new Vector2(-1, 1)), edge, one);
            Dl.AddText(Font, px, F(p + new Vector2(1, -1)), edge, one);
            Dl.AddText(Font, px, F(p + new Vector2(-1, -1)), edge, one);
            Dl.AddText(Font, px, F(p), ink, one);
            Rotate(first, Dl.VtxBuffer.Count, mid, am + dir * MathF.PI * 0.5f);
            a += dir * (cw + spacing) / radius;
        }
    }

    private void Rotate(int first, int end, Vector2 pivot, float angle)
    {
        if (end <= first) return;
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        Span<ImDrawVert> verts = Dl.VtxBuffer.Span;
        for (int i = first; i < end && i < verts.Length; i++)
        {
            float x = verts[i].pos.X - pivot.X, y = verts[i].pos.Y - pivot.Y;
            verts[i].pos = new float2(pivot.X + x * c - y * s, pivot.Y + x * s + y * c);
        }
    }

    /// <summary>A texture drawn tinted. KSA's staging symbols are white on clear, so the tint is their colour.</summary>
    public void Image(ImTextureRef tex, Vector2 min, Vector2 max, Rgb col, float alpha)
    {
        if (alpha <= 0.01f) return;
        Grow(min); Grow(max);
        Dl.AddImage(tex, F(min), F(max), null, null, col.A(alpha));
    }

    /// <summary>A texture cut to a circle. The crew's live face cameras.</summary>
    public void ImageRound(ImTextureRef tex, Vector2 centre, float radius)
    {
        float2 min = F(centre - new Vector2(radius, radius)), max = F(centre + new Vector2(radius, radius)), uv0 = new(0f, 0f), uv1 = new(1f, 1f);
        Grow(centre, radius);
        Dl.AddImageRounded(tex, in min, in max, in uv0, in uv1, new ImColor8(255, 255, 255, 255), radius, ImDrawFlags.RoundCornersAll);
    }

    private static bool Ok(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
}
