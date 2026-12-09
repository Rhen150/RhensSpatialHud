using System.Numerics;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace SpatialHud;

/// <summary>
/// The game's alerts at the top of the screen, in the HUD's own look while the HUD is on (the owner,
/// 2026-11-28: the life support warning "shows up in the top center that is still the default UI for KSA
/// ... I think we should do something about that").
///
/// <para>The game draws every alert of the top of the screen (paused, time warp, no engines, out of
/// propellant, life support low or out, g-load and air load, wreckage, and the ten-second messages such as
/// "food runs out in ...") through one method, <c>Alert.DrawCenteredAlertText</c>. Each alert still decides
/// for itself whether it shows, in what order, and for how long. Only that one method is replaced here, so
/// none of that logic is copied and an alert the game adds later is restyled too. The life support alert
/// lays its click (which opens the stock Life Support window) over the place and size this method hands
/// back, so the click lands on the restyled text.</para>
///
/// <para>The look: capitals at the HUD's text size, with the HUD's dark edge in place of the game's drop
/// shadow, a short hairline either side, and the HUD's colours for the game's three tones (a warning in
/// amber, an ordinary message in the HUD's white, a muted one dimmed). A colour the game passes that is none
/// of the three (the cyan of a "subordinate" message) is kept as it is.</para>
/// </summary>
internal static class Alerts
{
    /// <summary>The HUD was drawn in the last frame. Off, the game's own alerts are left alone.</summary>
    public static bool Active;

    private static readonly Pen P = new() { Under = true };
    private static readonly Rgb Amber = new(0xff, 0xc8, 0x57), Ink = new(0xff, 0xff, 0xff), Dim = new(0xc8, 0xcd, 0xd6);

    public static void Patch(Harmony h)
    {
        try
        {
            h.CreateClassProcessor(typeof(DrawPatch)).Patch();
            Log.Info("alerts: the game's top-of-screen alerts are drawn in the HUD's look while it is on");
            h.CreateClassProcessor(typeof(CrewPatch)).Patch();
            Log.Info("alerts: the crew clock is drawn in the HUD's look while it is on");
        }
        catch (Exception e) { Log.Error($"alerts: could not take over the alert text, the game's own look stays ({e.Message})"); }
    }

    [HarmonyPatch(typeof(Alert), "DrawCenteredAlertText",
        new[] { typeof(float), typeof(ReadOnlySpan<char>), typeof(uint), typeof(float), typeof(float2), typeof(float2) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out, ArgumentType.Out })]
    private static class DrawPatch
    {
        private static bool Prefix(float cursorY, ReadOnlySpan<char> text, uint colorRgb, float fadeAlpha, ref float2 screenPosition, ref float2 textSize)
        {
            if (!Active) return true;
            try
            {
                Draw(cursorY, text.ToString(), colorRgb, fadeAlpha, out screenPosition, out textSize);
                return false;
            }
            catch (Exception e)
            {
                Log.ErrorOnce("alert text", e);
                return true;
            }
        }
    }

    private static void Draw(float cursorY, string text, uint colorRgb, float alpha, out float2 pos, out float2 size)
    {
        ImGuiViewportPtr vp = ImGui.GetMainViewport();
        float ts = Math.Clamp(vp.Size.Y / 1080f, 0.8f, 1.7f) * Settings.Scale;
        P.Begin(ImGui.GetForegroundDrawList());
        Rgb col = Tone(colorRgb);
        string s = text.ToUpperInvariant();
        const float Size = 12f;
        float w = P.TextWidth(s, Size * ts), hgt = Size * ts * P.TextScale;
        // the game steps each alert down by its own line height from 150 pixels; scaled with the HUD's text
        Vector2 at = new(vp.Pos.X + vp.Size.X * 0.5f, vp.Pos.Y + cursorY * ts + PushDown);
        P.Text(at, s, col, alpha, Size * ts, 0.5f);
        float gap = 10f * ts, len = 34f * ts;
        P.Line(at + new Vector2(-w * 0.5f - gap - len, 0f), at + new Vector2(-w * 0.5f - gap, 0f), col, alpha * 0.7f);
        P.Line(at + new Vector2(w * 0.5f + gap, 0f), at + new Vector2(w * 0.5f + gap + len, 0f), col, alpha * 0.7f);
        pos = new float2(at.X - w * 0.5f, at.Y - hgt * 0.5f);
        size = new float2(w, hgt);
    }

    // ---------- the crew clock ----------
    /// <summary>
    /// The game's Crew Clock, in the HUD's look: the next life support or radiation event of every crewed
    /// craft in the system, the player's own and everyone else's, most urgent first (the owner saw it as "the
    /// life support UI that shows up in the top center ... when someone else is running out"). The game
    /// shows it in a boxed window at the top centre. Here it is small dim lines at the left edge: at rest only
    /// the most urgent, with a count of the rest; under the pointer all of them, up to eight (the owner's rule
    /// for detail, 2026-11-28: "should only show up with a mouse over highlight"). A click on a line does what
    /// the game's does: the player's own craft opens the stock Life Support window, another craft is switched
    /// to, and a "BACK TO" line returns. The game's own switch for the clock (its menu and key) still hides it.
    /// </summary>
    [HarmonyPatch(typeof(CrewClock), nameof(CrewClock.Draw))]
    private static class CrewPatch
    {
        private static bool Prefix()
        {
            if (!Active) { PushDown = 0f; return true; }
            try { DrawCrew(); return false; }
            catch (Exception e) { Log.ErrorOnce("crew clock", e); PushDown = 0f; return true; }
        }
    }

    /// <summary>How far the crew clock's lines reach below the first alert's place, so the alerts move down out of their way.</summary>
    public static float PushDown;
    /// <summary>The bottom of the HUD's glance strip on screen: the crew clock starts below it.</summary>
    public static float Floor;

    /// <summary>
    /// Where the crew clock's first line starts and the text scale it is drawn at: under the HUD's top-left group, at
    /// that group's size (Hud.CornersBody sets both each frame). Zero scale: the HUD has not drawn yet, and the clock
    /// keeps its old place at the left edge.
    /// </summary>
    public static Vector2 CrewAt;
    public static float CrewScale;
    /// <summary>The box round the crew clock's lines this frame, for the top-left group's black; null when it shows nothing.</summary>
    public static (Vector2 Min, Vector2 Max)? CrewBox;
    /// <summary>The time panel is minimized or closed: the crew clock, which is that panel's alert line, is not drawn (Hud.CornersBody sets it each frame).</summary>
    public static bool CrewHidden;
    /// <summary>The worst of the crew clock's lines, drawn or not: 0 none, 1 caution (amber), 2 warning (a kitten incapacitated or dying, red). It colors the icon of a time panel that is not open.</summary>
    public static int CrewLevel;

    private static readonly List<CrewEvent> Events = new();
    private static Vector2 _crewMin, _crewMax;
    private static readonly Rgb Warn = new(0xff, 0x5d, 0x4d);

    private static void DrawCrew()
    {
        PushDown = 0f;
        CrewBox = null;
        CrewLevel = 0;
        if (!CrewClock.IsShown || !CrewClock.HasHazards || Universe.CurrentSystem is not { } sys) return;
        Events.Clear();
        foreach (Astronomical a in sys.All.AsSpan())
            if (a is Vehicle { NextCrewEvent: { } ev }) Events.Add(ev);
        Events.Sort(CrewCountdown.Comparison);
        foreach (CrewEvent ev in Events) CrewLevel = Math.Max(CrewLevel, (int)ev.Stage >= 2 ? 2 : ev.Stage == CrewStage.Low ? 0 : 1);
        if (CrewHidden) { _crewMin = _crewMax = Vector2.Zero; return; }
        Vehicle? back = CrewClock.FindReturnVessel();
        if (Events.Count == 0 && back is null) { _crewMin = _crewMax = Vector2.Zero; return; }

        ImGuiViewportPtr vp = ImGui.GetMainViewport();
        float ts = CrewScale > 0f ? CrewScale : Math.Clamp(vp.Size.Y / 1080f, 0.8f, 1.7f) * Settings.Scale;
        float2 mp = ImGui.GetMousePos();
        Vector2 mouse = new(mp.X, mp.Y), pad = new(12f * ts, 6f * ts);
        bool open = Events.Count > 1 && mouse.X >= _crewMin.X - pad.X && mouse.X <= _crewMax.X + pad.X && mouse.Y >= _crewMin.Y - pad.Y && mouse.Y <= _crewMax.Y + pad.Y;
        int rows = Math.Min(open ? 8 : 1, Events.Count);

        P.Begin(ImGui.GetForegroundDrawList());
        // Small and quiet under the HUD's top-left group, wherever that group is (CrewAt; it had a fixed place at the
        // left edge, and the group dragged there was drawn over it, 2026-12-04). The owner, 2026-11-28:
        // "can we move that somewhere to the side that isn't used and make it much less important for now?
        // eventually we should make a life support tab"). Only a kitten close to harm (stage 2 and worse:
        // incapacitated or dying) is drawn in full red; the rest are dimmed.
        const float Size = 9.5f;
        float lh = 14f * ts, x0 = vp.Pos.X + MathF.Max(14f, 22f * ts) + 14f * ts, y = vp.Pos.Y + vp.Size.Y * 0.22f;
        if (CrewScale > 0f) { x0 = CrewAt.X; y = CrewAt.Y; }
        var spots = new List<(Vector2 Min, Vector2 Max, Action Act)>();
        for (int i = 0; i < rows; i++)
        {
            CrewEvent ev = Events[i];
            string s = Line(ev).ToUpperInvariant();
            bool grave = (int)ev.Stage >= 2;
            Rgb col = grave ? Warn : ev.Stage == CrewStage.Low ? Dim : Amber;
            float alpha = grave ? 1f : 0.7f;
            float w = P.TextWidth(s, Size * ts);
            string more = !open && Events.Count > 1 ? $"+{Events.Count - 1}" : "";
            float mw = more.Length > 0 ? P.TextWidth(more, Size * ts) + 8f * ts : 0f;
            P.Text(new Vector2(x0, y), s, col, alpha, Size * ts);
            if (more.Length > 0) P.Text(new Vector2(x0 + w + 8f * ts, y), more, Dim, 0.7f, Size * ts);
            // the game's warning triangle, as a small outline
            float tr = 3.5f * ts;
            Vector2 tc = new(x0 - 9f * ts, y + 0.5f);
            P.Triangle(tc + new Vector2(0f, -tr), tc + new Vector2(tr, tr * 0.8f), tc + new Vector2(-tr, tr * 0.8f), col, alpha, false);
            spots.Add((new Vector2(x0 - 14f * ts, y - lh * 0.5f), new Vector2(x0 + w + mw, y + lh * 0.5f), () => CrewClock.Activate(in ev)));
            y += lh;
        }
        if (back is not null && !back.IsDisposed)
        {
            string s = "BACK TO " + (back is KittenEva ? back.Id + " (EVA)" : back.Id).ToUpperInvariant();
            float w = P.TextWidth(s, Size * ts);
            P.Text(new Vector2(x0 + 5f * ts, y), s, Ink, 0.85f, Size * ts);
            P.Rect(new Vector2(x0, y - lh * 0.45f), new Vector2(x0 + w + 10f * ts, y + lh * 0.45f), Ink, 0.6f);
            Vehicle to = back;
            spots.Add((new Vector2(x0, y - lh * 0.5f), new Vector2(x0 + w + 10f * ts, y + lh * 0.5f), () => Universe.FollowInHoveredViewport(to)));
            y += lh;
        }
        if (spots.Count == 0) return;
        _crewMin = spots[0].Min; _crewMax = spots[0].Max;
        foreach (var sp in spots) { _crewMin = Vector2.Min(_crewMin, sp.Min); _crewMax = Vector2.Max(_crewMax, sp.Max); }
        CrewBox = (_crewMin, _crewMax);
        PushDown = 0f;          // off the top centre now: the alerts keep their own place

        // the clicks: one window with no look of its own over the lines, one invisible button a line
        Vector2 size = _crewMax - _crewMin;
        ImGui.SetNextWindowPos(new float2(_crewMin.X, _crewMin.Y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(size.X, size.Y), ImGuiCond.Always);
        ImGui.SetNextWindowViewport(vp.ID);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new float2(1f, 1f));
        if (ImGui.Begin("##SpatialHudCrewClock", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollWithMouse
            | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking))
        {
            for (int i = 0; i < spots.Count; i++)
            {
                ImGui.SetCursorScreenPos(new float2(spots[i].Min.X, spots[i].Min.Y));
                Vector2 s = spots[i].Max - spots[i].Min;
                if (ImGui.InvisibleButton($"##crew{i}", new float2(MathF.Max(1f, s.X), MathF.Max(1f, s.Y)))) spots[i].Act();
                if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
        }
        ImGui.End();
        ImGui.PopStyleVar(3);
    }

    /// <summary>One event in the game's own words: "Hunter low in 4d 23h · Air · CatapultTestRocket".</summary>
    private static string Line(in CrewEvent e)
    {
        bool sick = e.Hazard == CrewHazard.Radiation && (int)e.Stage < 3;
        string s = e.Kitten.Name + (sick ? " gets radiation sickness in " : CrewCountdown.GetVerb(e.Stage)) + Hud.Dur(e.Remaining.Seconds());
        if (!sick) s += " · " + CrewCountdown.GetTitle(e.Hazard);
        if (e.Vessel is { } v) s += " · " + (v is KittenEva ? "EVA" : v.Id);
        return s;
    }

    /// <summary>The HUD's colour for one of the game's alert tones; ImGui packs a colour as alpha, blue, green, red.</summary>
    private static Rgb Tone(uint c)
    {
        uint rgb = c & 0xFFFFFFu;
        if (rgb == (ConsoleStyle.PendingU32 & 0xFFFFFFu)) return Amber;
        if (rgb == (ConsoleStyle.TextPrimaryU32 & 0xFFFFFFu)) return Ink;
        if (rgb == (ConsoleStyle.TextLabelU32 & 0xFFFFFFu)) return Dim;
        return new Rgb((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));
    }
}
