using System.Globalization;
using System.Numerics;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace SpatialHud;

/// <summary>
/// The list behind the panel menu at the top right of the view: one entry for each panel that can be opened,
/// minimized and closed. SpatialHud puts its own eight panels in it. Another mod adds its panel with
/// <see cref="Register"/>, found by reflection so that it needs no reference to this assembly:
///
/// <code>
/// Type? menu = Type.GetType("SpatialHud.PanelMenu, SpatialHud");
/// menu?.GetMethod("Register")?.Invoke(null, new object[] { "debris", "DEBRIS", "debris", state, set, alert });
/// </code>
///
/// <para>A state is 0 open, 1 minimized, 2 closed, or below 0 while the panel has nothing to show (it is then left
/// out of the menu). An alert is 0 none, 1 caution (amber), 2 warning (red); it colors
/// the icon of a panel that is not open, so a closed panel can still say that something is wrong. The icon is a
/// name from the shared set (Icons.cs).</para>
/// </summary>
public static class PanelMenu
{
    internal sealed record Entry(string Id, string Name, string Icon, Func<int> State, Action<int> Set, Func<int> Alert);
    internal static readonly List<Entry> Entries = new();
    private static long _drawnAt = long.MinValue / 2;

    /// <summary>Adds a panel to the menu, or replaces the entry of the same id.</summary>
    public static void Register(string id, string name, string icon, Func<int> state, Action<int> set, Func<int> alert)
    {
        Entries.RemoveAll(e => e.Id == id);
        Entries.Add(new Entry(id, name, icon, state, set, alert));
    }

    /// <summary>The menu was drawn within the last half second. A mod with a button of its own for opening its panel shows that button only while this is false.</summary>
    public static bool Active => Environment.TickCount64 - _drawnAt < 500;

    internal static void Drawn() => _drawnAt = Environment.TickCount64;

    /// <summary>Whether bars have their white outline (the settings list's BARS: OUTLINE or PLAIN). Other mods' bars follow it, read by name.</summary>
    public static bool BarOutline => Settings.BarOutline;
}

/// <summary>
/// The panels' top bars, their minimized icons, the panel menu, and the navball's own bent bar. The drawing is in
/// Chrome.cs; this file places it on each of the HUD's panels and makes the controls work.
/// </summary>
internal sealed partial class Hud
{
    /// <summary>Each panel's icon (a name in Icons.cs) and the title on its bar.</summary>
    private static readonly Dictionary<string, (string Icon, string Title)> PanelInfo = new(StringComparer.Ordinal)
    {
        ["nav"] = ("navball", "NAVBALL"), ["top"] = ("strip", "AIR DATA"), ["tl"] = ("time", "TIME"), ["tr"] = ("events", "EVENTS"),
        ["bl"] = ("crew", "CREW"), ["br"] = ("stages", "STAGES"), ["orb"] = ("orbit", "ORBIT"), ["fly"] = ("info", "FLIGHT INFO"),
    };

    /// <summary>Every open panel's whole frame this frame, bar and black together; and the last one each had, which is where its minimized icon goes.</summary>
    private readonly Dictionary<string, (Vector2 Min, Vector2 Max)> _frames = new(), _lastFrames = new();
    /// <summary>Panels whose black must follow what they draw at once, pointer or no pointer: one was just collapsed, expanded or reopened.</summary>
    private readonly HashSet<string> _refresh = new();
    /// <summary>A short name for the control under the pointer, written beside the pointer at the end of the frame.</summary>
    private string? _tip;
    private bool _menuShown, _panelsListed;
    private readonly List<PanelMenu.Entry> _menuList = new();
    /// <summary>The pointer is on the navball: its bar and the six frame names show. Worked out once a frame.</summary>
    private bool _navHot;
    /// <summary>Where the navball's bar was drawn last frame, so the pointer can travel from the ball onto it.</summary>
    private Chrome.Spot _navBarBox;
    /// <summary>The bottom-left group's alert, gathered a few times a second: 0 none, 1 caution, 2 warning.</summary>
    private int _crewAlert;

    private bool Open(string key) => Settings.StateOf(key) == 0;

    private void SetState(string key, int state)
    {
        Settings.SetState(key, state);
        Settings.Save();
        _refresh.Add(key);
        Log.Info($"panel {key}: {(state == 0 ? "open" : state == 1 ? "minimized" : "closed")}");
    }

    private Vector2 AnchorOf(string key) => key switch
    {
        "tl" => _aTL, "tr" => _aTR, "bl" => _aBL, "br" => _aBR, "orb" => _aOrb, "fly" => _aFly, "top" => _aTop, _ => _c,
    };

    private int AlertOf(string key) => key switch { "tl" => Alerts.CrewLevel, "bl" => _crewAlert, _ => 0 };

    private void ListPanels()
    {
        if (_panelsListed) return;
        _panelsListed = true;
        foreach (string key in new[] { "nav", "top", "tl", "tr", "bl", "br", "orb", "fly" })
        {
            string k = key;
            PanelMenu.Register("spatialhud:" + k, PanelInfo[k].Title, PanelInfo[k].Icon, () => Settings.StateOf(k), s => SetState(k, s), () => AlertOf(k));
        }
    }

    /// <summary>
    /// A panel's black and its bar, drawn round the box the panel filled (<paramref name="boxMin"/> to
    /// <paramref name="boxMax"/>, <paramref name="pad"/> wider each way). A panel narrower than its bar's controls
    /// need is widened to them: to the left for the two groups that hang from their right edge, both ways for the
    /// top strip, to the right for the rest.
    /// </summary>
    private void Frame(string key, Vector2 boxMin, Vector2 boxMax, Vector2 pad)
    {
        float s = _ts0 * Settings.PanelScale(key);
        var (icon, title) = PanelInfo[key];
        bool? expanded = key == "br" ? Settings.StagesOpen : key == "bl" ? Settings.CrewOpen : null;
        Vector2 lo = boxMin - pad, hi = boxMax + pad;
        float more = Chrome.BarMinWidth(_p, title, expanded is not null, s) - (hi.X - lo.X);
        if (more > 0f)
        {
            if (key is "tr" or "br") lo.X -= more;
            else if (key == "top") { lo.X -= more * 0.5f; hi.X += more * 0.5f; }
            else hi.X += more;
        }
        lo = new Vector2(MathF.Round(lo.X), MathF.Round(lo.Y));
        hi = new Vector2(MathF.Round(hi.X), MathF.Round(hi.Y));
        float level = Settings.BackingOf(key);
        _p.RectFilled(lo, hi, Black, level);

        Vector2 barMin = new(lo.X, lo.Y - MathF.Round(Chrome.BarHeight * s));
        // Never above the view: a panel left at the very top (a place saved before there were bars) keeps a bar that
        // can be reached, lying over its own top edge, so it can still be pulled down.
        barMin.Y = MathF.Max(barMin.Y, MathF.Round(_vpMin.Y + _top));
        string? held = _dragId == "btn:fade:" + key ? "fade" : _dragId == "btn:scale:" + key ? "scale" : null;
        Chrome.BarSpots b = Chrome.Bar(_p, barMin, hi.X - lo.X, s, icon, title, expanded, level, _mouse, held);
        // The whole bar moves the panel; the controls are added after it, so they win the click where they are.
        _hits.Add(new Hit("btn:move:" + key, b.Bar.Min, b.Bar.Max, () => { }, d =>
        {
            Vector2 to = AnchorOf(key) + d - _vpMin;
            Settings.SetPlace(key, new Vector2(to.X / _w, to.Y / _h));
        }));
        if (b.HasToggle)
            _hits.Add(new Hit("bar:toggle:" + key, b.Toggle.Min, b.Toggle.Max, () =>
            {
                if (key == "bl") { Settings.CrewOpen = !Settings.CrewOpen; _seatPick = null; }
                else Settings.StagesOpen = !Settings.StagesOpen;
                Settings.Save();
                _refresh.Add(key);
            }));
        _hits.Add(new Hit("btn:fade:" + key, b.Fade.Min, b.Fade.Max, () => { }, d => Settings.SetBacking(key, Settings.BackingOf(key) + (d.X - d.Y) * 0.006f)));
        _hits.Add(new Hit("btn:scale:" + key, b.Scale.Min, b.Scale.Max, () => { }, d => Settings.SetPanelScale(key, Settings.PanelScale(key) + (d.X + d.Y) * 0.004f)));
        _hits.Add(new Hit("bar:min:" + key, b.Minimize.Min, b.Minimize.Max, () => SetState(key, 1)));
        _hits.Add(new Hit("bar:close:" + key, b.Close.Min, b.Close.Max, () => SetState(key, 2)));
        if (_dragId is null && Chrome.Tip(b, _mouse, level, expanded) is { } tip) _tip = tip;
        _frames[key] = (barMin, hi);
        _lastFrames[key] = (barMin, hi);
    }

    /// <summary>
    /// A minimized panel: its icon alone, where the panel's bar began (Rhen's canvas, 2026-12-06: "minimize leaves the
    /// icon where the panel was. a click on it opens the panel again"). A panel that has not been drawn since the
    /// game started has no remembered place, so its icon goes to the panel's anchor.
    /// </summary>
    private void Mini(string key)
    {
        float s = _ts0 * Settings.PanelScale(key), side = MathF.Round(Chrome.MiniSide * s);
        Vector2 min;
        if (key == "nav") min = _c - new Vector2(_rs * 0.74f + side);
        else if (_lastFrames.TryGetValue(key, out var f)) min = f.Min;
        else
        {
            Vector2 a = AnchorOf(key), pad = new Vector2(10f, 7f) * _ts0;
            min = key switch
            {
                "tr" => a + new Vector2(pad.X - side, -pad.Y - side),
                "bl" => a + new Vector2(-pad.X, -side),
                "br" => a + new Vector2(pad.X - side, -side),
                "top" => a + new Vector2(-side * 0.5f, 0f),
                _ => a + new Vector2(-pad.X, -pad.Y - side),
            };
        }
        min = Vector2.Clamp(min, _vpMin + new Vector2(2f, _top + 2f), _vpMax - new Vector2(side + 2f));
        min = new Vector2(MathF.Round(min.X), MathF.Round(min.Y));
        Chrome.Spot spot = Chrome.Mini(_p, min, s, PanelInfo[key].Icon, AlertOf(key), Settings.BackingOf(key), _mouse);
        _hits.Add(new Hit("bar:open:" + key, spot.Min, spot.Max, () => SetState(key, 0)));
        if (spot.Has(_mouse)) _tip = PanelInfo[key].Title;
    }

    /// <summary>Draws the minimized icon of a panel that is minimized, and says whether the panel itself is to be drawn.</summary>
    private bool Shown(string key)
    {
        int state = Settings.StateOf(key);
        if (state == 1) Mini(key);
        return state == 0;
    }

    /// <summary>
    /// The panel bar, top right (Rhen, 2026-12-06: "a menu on the top right to open and close them", and later the same
    /// day "add the bar that shows all tabs for all UI to collapse and expand them"). It is a row of icons, one for each
    /// panel of every mod that has registered one, with the menu's own mark at its right end. A line under an icon
    /// means its panel is open, a dot means minimized, a dim icon with neither means closed. A click opens a panel that
    /// is not open and closes one that is. An icon in amber or red belongs to a panel that is not open and has a
    /// caution or a warning.
    ///
    /// <para>The row is there all the time. Until this change it opened only while the pointer was on the mark, which
    /// made it a thing that changes size under the pointer (not wanted on any panel) and easy to miss at the far
    /// corner of a wide screen. A click on the mark folds the row away to the mark alone, and a second click brings
    /// it back (Settings.MenuBar, <c>panel_bar</c> in the settings file); folded, the mark takes the color of the
    /// worst alert among the panels that are not open.</para>
    ///
    /// <para>The bar is moved by pulling it, anywhere on it, as every panel is moved by its bar: a press let go without
    /// moving is the click, a press and pull moves the bar (Hit.Both). Its place is its top right corner
    /// (<c>place_menu</c>), so folding and unfolding leave the mark where it is.</para>
    ///
    /// <para>The order is the canvas's: the flight panel's tabs first (ProcAeroParts), then this mod's own panels,
    /// then any other mod's (DebrisSweep).</para>
    /// </summary>
    private void DrawPanelMenu()
    {
        ListPanels();
        PanelMenu.Drawn();
        float s = _ts0, side = MathF.Round(28f * s), m = MathF.Max(14f, 22f * s), pitch = MathF.Round(26f * s);
        Vector2 corner = new(_vpMax.X - m, _vpMin.Y + _top + 6f * s);
        if (Settings.Place("menu") is { } pl) corner = _vpMin + new Vector2(pl.X * _w, pl.Y * _h);
        corner = Vector2.Clamp(corner, new Vector2(_vpMin.X + side + 2f, _vpMin.Y + _top + 2f), new Vector2(_vpMax.X - 2f, _vpMax.Y - side - 2f));
        Vector2 max = new(MathF.Round(corner.X), MathF.Round(corner.Y) + side);
        Chrome.Spot box = new(max - new Vector2(side), max);
        void Move(Vector2 d)
        {
            Vector2 to = corner + d - _vpMin;
            Settings.SetPlace("menu", new Vector2(to.X / _w, to.Y / _h));
        }
        // a panel whose state is below 0 has nothing to show now (the wheels tab of a craft with no gear): not listed
        List<PanelMenu.Entry> list = _menuList;
        list.Clear();
        static int Rank(string id) => id.StartsWith("procaero:", StringComparison.Ordinal) ? 0 : id.StartsWith("spatialhud:", StringComparison.Ordinal) ? 1 : 2;
        for (int rank = 0; rank < 3; rank++)
            foreach (PanelMenu.Entry e in PanelMenu.Entries)
            {
                if (Rank(e.Id) != rank) continue;
                try { if (e.State() >= 0) list.Add(e); }
                catch (Exception ex) { Log.ErrorOnce("panel menu " + e.Id, ex); }
            }
        Chrome.Spot row = new(new Vector2(box.Min.X - list.Count * pitch - 10f * s, box.Min.Y), max);
        // (ForceNames: the test scenario's pictures show the row whatever the player chose)
        bool open = Settings.MenuBar || ForceNames;
        _menuShown = open;

        int worst = 0;
        foreach (PanelMenu.Entry e in list)
        {
            try { if (e.State() != 0) worst = Math.Max(worst, e.Alert()); }
            catch (Exception ex) { Log.ErrorOnce("panel menu " + e.Id, ex); }
        }
        _p.RectFilled(open ? row.Min : box.Min, max, Black, 0.55f);
        bool under = _p.Under;
        _p.Under = false;
        bool onMark = box.Has(_mouse);
        Chrome.Icon(_p, "menu", box.Mid, 17f * s, !open && worst >= 2 ? Warn : !open && worst == 1 ? Charge : onMark || open ? Ink : Dim, 1f, 0f, true);
        // (the strip left of the first icon and the gaps are the bar's too: added first, so the icons and the mark win where they are)
        if (open) _hits.Add(new Hit("menu:move", row.Min, max, () => { }, Move));
        _hits.Add(new Hit("menu:bar", box.Min, box.Max, () => { Settings.MenuBar = !Settings.MenuBar; Settings.Save(); Log.Info("panel bar: " + (Settings.MenuBar ? "shown" : "folded")); }, Move, true));
        if (onMark && _dragId is null) _tip = Settings.MenuBar ? "COLLAPSE" : "EXPAND";
        if (open)
        {
            _p.Line(new Vector2(box.Min.X - 3f * s, box.Min.Y + 5f * s), new Vector2(box.Min.X - 3f * s, box.Max.Y - 5f * s), Ink, 0.24f);
            for (int i = 0; i < list.Count; i++)
            {
                PanelMenu.Entry e = list[i];
                int state = 0, alert = 0;
                try { state = e.State(); alert = state != 0 ? e.Alert() : 0; }
                catch (Exception ex) { Log.ErrorOnce("panel menu " + e.Id, ex); }
                Vector2 c = new(row.Min.X + 6f * s + pitch * (i + 0.5f), box.Mid.Y - 2f * s);
                Chrome.Spot spot = new(new Vector2(c.X - pitch * 0.5f, box.Min.Y), new Vector2(c.X + pitch * 0.5f, box.Max.Y));
                bool hot = spot.Has(_mouse);
                Chrome.Icon(_p, e.Icon, c, 16f * s, alert >= 2 ? Warn : alert == 1 ? Charge : Ink, state == 2 && alert == 0 && !hot ? 0.45f : 1f, 0f, alert > 0);
                float uy = MathF.Round(c.Y + 11f * s);
                if (state == 0) _p.Line(new Vector2(c.X - 7f * s, uy), new Vector2(c.X + 7f * s, uy), Ink, 1f);
                else if (state == 1) _p.RectFilled(new Vector2(c.X - 1.5f * s, uy - 1.5f * s), new Vector2(c.X + 1.5f * s, uy + 1.5f * s), Ink, 1f);
                int now = state;
                _hits.Add(new Hit("menu:panel:" + e.Id, spot.Min, spot.Max, () => e.Set(now == 0 ? 2 : 0), Move, true));
                if (hot && _dragId is null) _tip = e.Name;
            }
        }
        _p.Under = under;
    }

    /// <summary>The name of the control under the pointer, beside the pointer. Drawn last, so it is over everything.</summary>
    private void DrawTip()
    {
        if (_tip is not { } tip) return;
        float w = _p.TextWidth(tip, 10f * _ts0);
        Vector2 at = _mouse + new Vector2(14f, 20f) * _ts0;
        if (at.X + w > _vpMax.X - 6f) at.X = _mouse.X - 14f * _ts0 - w;
        if (at.Y > _vpMax.Y - 10f * _ts0) at.Y = _mouse.Y - 16f * _ts0;
        _p.Text(at, tip, Ink, 1f, 10f * _ts0);
    }

    // ---------- the navball's bar ----------
    /// <summary>
    /// Whether the pointer is on the navball. Rhen, 2026-12-06: "only for the navball it should disappear when the
    /// mouse isn't on it." On the navball means on the ball, on the ring of readouts round it, or on the bar itself
    /// (where it was last frame), and not on another panel that lies over the ball. A pull on one of the bar's own
    /// controls keeps it, as the pointer may run ahead of the control.
    /// </summary>
    private bool NavHot()
    {
        if (!Open("nav")) return false;
        if (Settings.NamesShown || ForceNames) return true;
        if (_dragId is "btn:move" or "btn:scale" or "btn:fade") return true;
        if (_zone is not ("" or "left" or "right" or "top" or "bottom")) return false;
        if (Vector2.Distance(_mouse, _c) <= _rs * 1.045f + 54f * _ts0) return true;
        Vector2 m = new Vector2(8f, 8f) * _ts0;
        return _navBarBox.Max.X > _navBarBox.Min.X && new Chrome.Spot(_navBarBox.Min - m, _navBarBox.Max + m).Has(_mouse);
    }

    private void NavMove(Vector2 d)
    {
        if (!Settings.Panels)
        {
            // off the craft: it keeps the size it had there
            Settings.NavRadius = Math.Clamp(_rs / _ts0, 60f, 360f);
            Settings.Panels = true;
            _snapArmed = false;       // it has to leave the craft before it can snap back to it
        }
        Vector2 at = _c + d - _vpMin;
        Settings.SetPlace("nav", new Vector2(at.X / _w, at.Y / _h));
    }

    private void NavScale(Vector2 d)
    {
        // right or down makes it bigger, as on every other bar
        float pull = (d.X + d.Y) * 0.5f;
        if (Settings.Panels) Settings.NavRadius = Math.Clamp(Settings.NavRadius + pull / _ts0, 60f, 360f);
        else Settings.CraftScale += pull * Settings.CraftScale / MathF.Max(_rs, 1f);
    }

    private void NavFade(Vector2 d) => Settings.NavBacking = Math.Clamp(Settings.NavBacking + (d.X - d.Y) * 0.006f, 0f, 1f);

    /// <summary>The bar's sizes, in the HUD's text units: the thin middle, the wing at each end, the wing's shortest length, the shoulder between.</summary>
    private const float NavBarThin = 6.6f, NavBarWing = 15.1f, NavBarWingLen = 63f, NavBarShoulder = 14.8f, NavBarClear = 10f;
    /// <summary>
    /// How much bigger the navball's bar is drawn than those sizes: its thickness, its wings, its title, its icon and
    /// its four controls, all alike. Rhen, 2026-12-07: "make the top bar on the navball about 30% bigger". Where the
    /// bar sits is not scaled: its inner edge keeps the same gap to the frame names, and it still ends 32 degrees
    /// either side of the top, so the extra goes outward and into the thin middle's length.
    /// </summary>
    private const float NavBarSize = 1.3f;

    private void NavBarControls(Func<float, (Vector2 At, float Turn)> fromLeft, Func<float, (Vector2 At, float Turn)> fromRight)
    {
        float ts = _ts0 * NavBarSize;
        bool under = _p.Under;
        var (iconAt, iconTurn) = fromLeft(9f * ts);
        Chrome.Icon(_p, "navball", iconAt, 10.5f * ts, Ink, 1f, iconTurn);
        Vector2 half = new Vector2(6.25f, 7f) * ts;
        var ctl = new (Chrome.Ctl Kind, string Id, string Tip, Action? Act, Action<Vector2>? Drag)[]
        {
            (Chrome.Ctl.Close, "bar:close:nav", "CLOSE", () => SetState("nav", 2), null),
            (Chrome.Ctl.Minimize, "bar:min:nav", "MINIMIZE", () => SetState("nav", 1), null),
            (Chrome.Ctl.Scale, "btn:scale", "SCALE", null, NavScale),
            (Chrome.Ctl.Fade, "btn:fade", string.Create(CultureInfo.InvariantCulture, $"OPACITY {MathF.Round(Settings.NavBacking * 100f):0}%"), null, NavFade),
        };
        for (int k = 0; k < ctl.Length; k++)
        {
            var (at, turn) = fromRight((8.5f + 12.5f * k) * ts);
            Chrome.Spot spot = new(at - half, at + half);
            bool hot = _dragId == ctl[k].Id || (_dragId is null && spot.Has(_mouse));
            Chrome.Control(_p, ctl[k].Kind, at, 9.5f * ts, hot, Settings.NavBacking, turn);
            _hits.Add(new Hit(ctl[k].Id, spot.Min, spot.Max, ctl[k].Act ?? (() => { }), ctl[k].Drag));
            if (hot && _dragId is null) _tip = ctl[k].Tip;
        }
        _p.Under = under;
    }

    /// <summary>
    /// The navball's bar bent over the six frame names. The outline is Rhen's own (his Blender object
    /// "NavballTopBarExample", 2026-12-06): a band that is thin in the middle and has a thicker wing at each end,
    /// with a soft shoulder between. Its inner edge clears the names' line (<paramref name="ra"/>, the radius they
    /// are bent on) by <see cref="NavBarClear"/>. It reaches 32 degrees either side of the top, inside the gap
    /// the side arcs leave (they stop 35 degrees out). The icon and the title are on the left wing; opacity,
    /// scale, minimize and close on the right one. Pulling the bar anywhere else moves the navball.
    /// </summary>
    private void NavBarBent(float ra)
    {
        float ts = _ts0 * NavBarSize, size = 8.5f * ts;
        float ri = ra + NavBarClear * _ts0, rt = ri + NavBarThin * ts, rw = ri + NavBarWing * ts, rm = (ri + rw) * 0.5f;
        float te = 32f * Deg;
        float title = _p.BentSpan("NAVBALL", rm, size) * rm;
        float wing = MathF.Max(NavBarWingLen * ts, 17f * ts + title + 5f * ts) / rm, sh = NavBarShoulder * ts / rm;
        float tb = te - wing, ta = MathF.Max(tb - sh, 1f * Deg);
        if (tb < ta + 1f * Deg) tb = ta + 1f * Deg;
        // th is the angle from the top of the ball, clockwise
        Vector2 P(float th, float rho) => _c + new Vector2(MathF.Sin(th), -MathF.Cos(th)) * rho;

        Span<Vector2> pts = stackalloc Vector2[112];
        int n = 0;
        void Arc(Span<Vector2> o, float rho, float t0, float t1, int steps) { for (int i = 0; i <= steps; i++) o[n++] = P(t0 + (t1 - t0) * i / steps, rho); }
        void Shoulder(Span<Vector2> o, float t0, float r0, float t1, float r1)
        {
            // a cubic that leaves and arrives along the arcs: the two middle points sit half way, each at its own end's radius
            float tm = (t0 + t1) * 0.5f;
            for (int i = 1; i < 8; i++)
            {
                float t = i / 8f, a = (1 - t) * (1 - t) * (1 - t), b = 3 * (1 - t) * (1 - t) * t, c = 3 * (1 - t) * t * t, e = t * t * t;
                o[n++] = P(a * t0 + b * tm + c * tm + e * t1, a * r0 + b * r0 + c * r1 + e * r1);
            }
        }
        Arc(pts, rw, -te, -tb, 8);
        Shoulder(pts, -tb, rw, -ta, rt);
        Arc(pts, rt, -ta, ta, 14);
        Shoulder(pts, ta, rt, tb, rw);
        Arc(pts, rw, tb, te, 8);
        Arc(pts, ri, te, -te, 40);
        // black, as dark as the navball's opacity control sets it, and the white line only if bars have one (Chrome.Outline)
        if (Chrome.BarBlack(Settings.NavBacking) > 0.004f) _p.Fill(pts[..n], Chrome.Black, Chrome.BarBlack(Settings.NavBacking));
        if (Chrome.Outline) _p.Poly(pts[..n], Ink, 0.9f);

        // moving: the bar in pieces, each a small upright box, so the space under the arch stays the names'
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
        const int Pieces = 16;
        for (int i = 0; i < Pieces; i++)
        {
            float th = -te + 2f * te * (i + 0.5f) / Pieces;
            float thick = MathF.Abs(th) > ta ? rw - ri : rt - ri;
            Vector2 mid = P(th, ri + thick * 0.5f), half = new(te * rm / Pieces + 2f, thick * 0.5f + 3f * ts);
            _hits.Add(new Hit("btn:move", mid - half, mid + half, () => { }, NavMove));
            lo = Vector2.Min(lo, mid - half); hi = Vector2.Max(hi, mid + half);
        }
        _navBarBox = new Chrome.Spot(lo, hi);

        _p.BentText(_c, rm, (-te + (17f * ts + title * 0.5f) / rm) - 90f * Deg, "NAVBALL", Ink, 1f, size, false);
        NavBarControls(d => (P(-te + d / rm, rm), -te + d / rm), d => (P(te - d / rm, rm), te - d / rm));
    }

    /// <summary>
    /// The same bar unrolled, for a navball too small to bend the frame names round: the game then sets them in a
    /// straight row, and the bar sits on top of the row from <paramref name="xl"/> to <paramref name="xr"/>.
    /// <paramref name="y"/> is the row's centre line.
    /// </summary>
    private void NavBarStraight(float xl, float xr, float y)
    {
        float ts = _ts0 * NavBarSize, size = 8.5f * ts;
        float title = _p.TextWidth("NAVBALL", size);
        float wing = MathF.Max(NavBarWingLen * ts, 17f * ts + title + 5f * ts), sh = NavBarShoulder * ts;
        float need = 2f * (wing + sh) + 12f * ts, mid = (xl + xr) * 0.5f;
        if (xr - xl < need) { xl = mid - need * 0.5f; xr = mid + need * 0.5f; }
        xl = MathF.Round(xl); xr = MathF.Round(xr);
        float yb = MathF.Round(y - 11f * _ts0), yt = yb - NavBarThin * ts, yw = yb - NavBarWing * ts, a = xl + wing, b = xr - wing;

        Span<Vector2> pts = stackalloc Vector2[24];
        int n = 0;
        void Shoulder(Span<Vector2> o, float x0, float y0, float x1, float y1)
        {
            float xm = (x0 + x1) * 0.5f;
            for (int i = 1; i < 8; i++)
            {
                float t = i / 8f, p0 = (1 - t) * (1 - t) * (1 - t), p1 = 3 * (1 - t) * (1 - t) * t, p2 = 3 * (1 - t) * t * t, p3 = t * t * t;
                o[n++] = new Vector2(p0 * x0 + p1 * xm + p2 * xm + p3 * x1, p0 * y0 + p1 * y0 + p2 * y1 + p3 * y1);
            }
        }
        pts[n++] = new Vector2(xl, yw); pts[n++] = new Vector2(a, yw);
        Shoulder(pts, a, yw, a + sh, yt);
        pts[n++] = new Vector2(a + sh, yt); pts[n++] = new Vector2(b - sh, yt);
        Shoulder(pts, b - sh, yt, b, yw);
        pts[n++] = new Vector2(b, yw); pts[n++] = new Vector2(xr, yw);
        pts[n++] = new Vector2(xr, yb); pts[n++] = new Vector2(xl, yb);
        if (Chrome.BarBlack(Settings.NavBacking) > 0.004f) _p.Fill(pts[..n], Chrome.Black, Chrome.BarBlack(Settings.NavBacking));
        if (Chrome.Outline) _p.Poly(pts[..n], Ink, 0.9f);

        _hits.Add(new Hit("btn:move", new Vector2(xl, yw - 2f), new Vector2(xr, yb), () => { }, NavMove));
        _navBarBox = new Chrome.Spot(new Vector2(xl, yw), new Vector2(xr, yb));
        float ym = (yw + yb) * 0.5f;
        _p.Text(new Vector2(xl + 17f * ts, ym), "NAVBALL", Ink, 1f, size);
        NavBarControls(d => (new Vector2(xl + d, ym), 0f), d => (new Vector2(xr - d, ym), 0f));
    }

    // ---------- the sky and the ground on the ball ----------
    /// <summary>How many degrees of the ball each belt covers, up from the horizon for the sky and down from it for the ground.</summary>
    private const double BeltDeg = 4.0;

    /// <summary>
    /// The sky and the ground as two thin belts along the navball's horizon: cyan from the horizon up to
    /// <see cref="BeltDeg"/> degrees, green from it down to the same. Rhen, 2026-12-06: "lets use a relatively thin
    /// belt to indicate the sky instead of covering the entire sphere, same with the ground", and then "lets make the
    /// belts a bit thinner". They take the place of three things: the cyan disc behind the whole ball, the green
    /// patch the size of the body (<see cref="Backing"/>, no longer called), and the lattice of blue and brown dots
    /// that covered the sphere. Only the near side of the ball is painted, so the belts never show through the
    /// craft. How solid they are follows the navball's opacity control; at its usual 0.55 they are as on the canvas.
    /// </summary>
    private void Belts()
    {
        float k = Math.Clamp(Settings.NavBacking / 0.55f, 0f, 1.6f);
        if (k <= 0.02f) return;
        Belt(0.0, BeltDeg, BackSky, MathF.Min(1f, 0.42f * k));
        Belt(-BeltDeg, 0.0, BackGround, MathF.Min(1f, 0.6f * k));
    }

    /// <summary>
    /// One belt of the ball between two elevations in the navball's frame, near side only.
    ///
    /// <para>Drawn as a strip of small four-sided pieces with ImGui's edge smoothing off. Each stretch was one concave
    /// shape at first (Pen.Fill), which came out right on the detached navball and wrong round the craft: there the
    /// belt is seen nearly edge on, ImGui's ear clipping gave up on the thin crescent and filled from its first point,
    /// and half the horizon's ellipse went green (the first test in the game, 2026-12-06). A strip cannot go wrong
    /// that way. The smoothing is off because a smoothed piece has a soft rim one pixel wide, and where two part-clear
    /// pieces meet the two rims would show as a line across the belt.</para>
    /// </summary>
    private void Belt(double e0, double e1, Rgb col, float alpha)
    {
        if (alpha <= 0.01f) return;
        const int N = 120;       // a point every three degrees of heading
        Span<Vector2> a = stackalloc Vector2[N], b = stackalloc Vector2[N];
        Span<float> depth = stackalloc float[N];
        for (int i = 0; i < N; i++)
        {
            a[i] = Pt(Nav(i * 360.0 / N, e0), out float d0);
            b[i] = Pt(Nav(i * 360.0 / N, e1), out float d1);
            depth[i] = (d0 + d1) * 0.5f;
            if (!float.IsFinite(a[i].X + a[i].Y + b[i].X + b[i].Y)) return;
        }
        ImColor8 ink = col.A(alpha);
        ImDrawListFlags flags = _p.Dl.Flags;
        _p.Dl.Flags = flags & ~ImDrawListFlags.AntiAliasedFill;
        try
        {
            for (int i = 0; i < N; i++)
            {
                int j = (i + 1) % N;
                bool ni = depth[i] <= 0f, nj = depth[j] <= 0f;
                if (!ni && !nj) continue;
                Vector2 a0 = a[i], b0 = b[i], a1 = a[j], b1 = b[j];
                if (ni != nj)
                {
                    // the belt goes round to the far side within this piece: stop where it does
                    float t = depth[i] / (depth[i] - depth[j]);
                    Vector2 am = Vector2.Lerp(a[i], a[j], t), bm = Vector2.Lerp(b[i], b[j], t);
                    if (ni) { a1 = am; b1 = bm; } else { a0 = am; b0 = bm; }
                }
                _p.Dl.AddTriangleFilled(F(a0), F(a1), F(b1), ink);
                _p.Dl.AddTriangleFilled(F(a0), F(b1), F(b0), ink);
            }
        }
        finally { _p.Dl.Flags = flags; }
    }

    // ---------- the crew's alert, for the icon of a crew panel that is not open ----------
    /// <summary>
    /// What the crew panel would be showing in amber or red, worked out without drawing it: the g-load against the
    /// limiter and the structural limit, the radiation level, each kitten's condition, and the life support.
    /// </summary>
    private int CrewAlert()
    {
        int level = 0;
        double gNow = _v.FlightComputer.TotalAcceleration / 9.80665;
        StructuralLoad load = _v.StructuralLoad;
        double max = load.MaxGLoad > 0.0 ? load.MaxGLoad : _v.FlightComputer.MaxGLoad;
        if (max > 0.0 && double.IsFinite(gNow)) level = gNow >= max * 0.97 ? 2 : gNow >= 0.9 * max ? 1 : 0;
        if (double.IsFinite(_doseMsvH)) level = Math.Max(level, _doseMsvH >= 10 ? 2 : _doseMsvH >= 0.1 ? 1 : 0);
        UniverseTime now = Universe.GetElapsedTime();
        void Kitten(KittenRosterEntryData k, bool walking)
        {
            ConditionText(k, now, out ConditionLine line);
            if (k.Kia || line.Status == ConditionLineStatus.Dead) level = 2;
            else if (line.Status == ConditionLineStatus.Shown && (!walking || (int)line.Rung > 1)) level = Math.Max(level, (int)line.Rung >= 3 ? 2 : 1);
        }
        if (_v is KittenEva walker)
        {
            if (Universe.KittenRoster.Find(walker.Id) is { } w) Kitten(w, true);
            LifeSupportLevel suit = walker.LifeSupportForecast.Level;
            if (suit != LifeSupportLevel.Ok) level = Math.Max(level, suit == LifeSupportLevel.Low ? 1 : 2);
        }
        else
        {
            foreach (IVASeat seat in _v.Crew)
                if (seat.AssignedKittenHash != default && Universe.KittenRoster.Find(seat.AssignedKittenHash) is { } k) Kitten(k, false);
            if (Universe.Rules.LifeSupport)
            {
                LifeSupportForecast supply = _v.LifeSupportForecast;
                if (supply.Kittens > 0 && supply.Level != LifeSupportLevel.Ok) level = Math.Max(level, supply.Level == LifeSupportLevel.Low ? 1 : 2);
            }
        }
        return level;
    }
}
