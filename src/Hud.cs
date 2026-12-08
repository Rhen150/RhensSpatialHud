using System.Globalization;
using System.Numerics;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace SpatialHud;

/// <summary>
/// The flight HUD: a navball drawn as a sphere round the craft, with the engine on the left of its rim, the
/// tanks on the right, the navball's frame along the top, and the autopilot's controls along the bottom.
/// The four screen corners hold what has no direction: game time, coming events, the g-load and radiation,
/// the stages.
///
/// <para><b>How it is laid out.</b> The sphere's centre is the craft's own place on screen and its radius is
/// 1.45 times the craft's bounding radius, so it grows and shrinks with the craft as the camera moves. That
/// radius is held between a smallest and a largest size on screen, because this is the main flight display
/// and must stay readable zoomed right in or far out. When the craft is not in view at all (the map, a free
/// camera looking away) the whole instrument sits low in the middle of the screen instead.</para>
///
/// <para><b>How the sphere is projected.</b> A direction in the world goes onto the sphere as seen from the
/// camera with no perspective: its part along the camera's right and up gives the place inside the circle, and
/// its part along the line of sight says whether it is on the near or the far side. No perspective keeps the
/// outline an exact circle, which the rim instruments are drawn against.</para>
///
/// <para><b>How it reads as a real sphere.</b> The HUD is drawn over the finished picture, so nothing in it is
/// hidden by the craft on its own. Far-side marks are therefore drawn dimmed, and left out wherever the craft
/// covers them: each part's bounding box is projected to the screen as a convex shape (<c>BuildMask</c>), and a
/// far-side line, dot, marker or label whose middle falls inside one is skipped. Near-side marks are in front
/// of the craft and always drawn.</para>
///
/// <para><b>Where the values come from.</b> The same members the stock gauges read
/// (<c>Program.UpdateGauges</c>): <c>Vehicle.NavBallData</c>, <c>NavBallMarkerData</c>, <c>FlightComputer</c>,
/// <c>Orbit</c>, <c>Universe</c>. Every control sends the same input event a stock button sends
/// (<c>InputEvents.FlightComputerInputBuffer</c>), so the game applies it at the point in its frame where it
/// applies its own.</para>
///
/// Written against KSA 2026.11.16.5901.
/// </summary>
internal sealed partial class Hud
{
    // ---------- colours ----------
    private static readonly Rgb Ink = new(0xe6, 0xeb, 0xf2), Dim = new(0x8e, 0x9b, 0xb0);
    private static readonly Rgb Sky = new(0x5a, 0xa9, 0xff), Ground = new(0xc0, 0x8a, 0x4a);
    private static readonly Rgb Warn = new(0xff, 0x5d, 0x4d), Nose = new(0xff, 0x8a, 0x3c), Charge = new(0xff, 0xc8, 0x57), HoldPink = new(0xff, 0x7b, 0xea);
    // the nose's reticle: lime green when its inside face is seen, amber when its outside face is seen (the
    // owner changed them from green and red, 2026-11-28)
    private static readonly Rgb NoseIn = new(0xa6, 0xff, 0x3a), NoseOut = new(0xff, 0xb0, 0x1f);
    private static readonly Rgb Pro = new(0xd6, 0xea, 0x4b), Nml = new(0xe3, 0x6b, 0xd6), Rad = new(0x55, 0xd6, 0xf2);
    private static readonly Rgb Tgt = new(0xff, 0x7f, 0xa8), Mnv = new(0x7f, 0x9a, 0xff);
    private static readonly Rgb[] TankColours = { new(0x5f, 0xe0, 0xc8), new(0xb9, 0xa2, 0xff), new(0x9a, 0xd0, 0xff), new(0xf0, 0xa0, 0xc0), new(0xc8, 0xe0, 0x80) };

    private const float Deg = MathF.PI / 180f;
    private const double DegD = Math.PI / 180.0;
    /// <summary>The sphere's radius, in craft bounding radii.</summary>
    public const double SphereScale = 1.45;
    /// <summary>The same, when the sphere is drawn at the vehicle's own size: just clear of the hull.</summary>
    public const double VehicleSphereScale = 1.12;

    /// <summary>An area that takes a click, or (with <c>Drag</c>) a press and pull: the pull is handed over in pixels, frame by frame.</summary>
    /// <summary>
    /// A place that takes the pointer. With <paramref name="Drag"/> it is pulled and <paramref name="Act"/> is not
    /// run, unless <paramref name="Both"/> is set: then a press let go without the pointer having moved is a click
    /// (the panel bar's icons, which open and close panels and are also what the bar is moved by).
    /// </summary>
    internal readonly record struct Hit(string Id, Vector2 Min, Vector2 Max, Action Act, Action<Vector2>? Drag = null, bool Both = false);
    /// <summary>How far the pointer has gone, in pixels, in the pull now in progress.</summary>
    private float _pullDist;
    private readonly record struct Mark(string Kind, double3 Dir, Rgb Col, string Name, Enum? Opt, string? L1, string? L2);

    private readonly Pen _p = new();
    private readonly List<Hit> _hits = new();
    private readonly List<Mark> _marks = new();
    private readonly List<(Vector2 At, float Alpha, float Align, (string S, Rgb Col, float Size)[] Lines)> _late = new();

    /// <summary>The full list of attitude options is open.</summary>
    public bool MenuOpen;
    /// <summary>The settings list (the magenta button) is open. It and the attitude list are never open together.</summary>
    public bool SettingsOpen;
    /// <summary>The test scenario sets this to draw every name, as a pointer over every area at once would.</summary>
    public bool ForceNames;
    /// <summary>What the last frame drew, for the test scenario's log.</summary>
    public string Diagnostics { get; private set; } = "";
    public IReadOnlyList<Hit> Hits => _hits;

    // ---------- this frame ----------
    private Vehicle _v = null!;
    private Vector2 _vpMin, _vpMax, _c, _sR, _sU, _mouse;
    /// <summary>Where the four groups hang from: their own screen corner, or where the player dragged them (the panels layout).</summary>
    private Vector2 _aTL, _aTR, _aBL, _aBR;
    /// <summary>Airplane mode: the bank angle in degrees, right wing low positive. Not a number in rocket mode.</summary>
    private double _bank = double.NaN;
    /// <summary>The orbit panel's top left corner: the left edge half way up, or where the player dragged it.</summary>
    private Vector2 _aOrb;
    private string? _dragId;
    // Snapping the navball back on to the craft. See SnapBack.
    private Vector2 _craftAt;
    private bool _craftSeen, _snapArmed = true, _snapHold;
    private float _snapT;

    // ---------- the black behind each group ----------
    /// <summary>
    /// Every group has black behind all of it (Rhen, 2026-12-04: "a lot of them need black backgrounds fully covering
    /// the text"). The box is what the group drew last frame (the pen's bounds), with a margin, so it covers whatever
    /// the group shows. It holds still while the pointer is on the group: the names that show only under the pointer
    /// do not make it grow. How dark each is: Settings.BackingOf, set by the opacity control on the group's bar.
    /// </summary>
    private static readonly string[] PlateKeys = { "nav", "tl", "tr", "bl", "br", "orb", "fly" };
    private readonly Dictionary<string, (Vector2 Min, Vector2 Max)> _boxes = new(), _boxNow = new();
    private string? _plateKey;
    /// <summary>When the reset button was first clicked (_clock): a second click within three seconds does the reset.</summary>
    private double _resetArmedAt = -1e9;

    /// <summary>Starts a group: draws the black where the group was last frame, then measures what it draws now.</summary>
    private void Plate(string key)
    {
        PlateEnd();
        // The navball gets no black at all. A black frame round the whole ball was tried and taken off again
        // (Rhen, 2026-12-04: "lets remove the black frame from the navball"), and the boxes behind its readouts, the
        // dark disc in space and the band behind the attitude list went the next day ("remove the black background
        // from anywhere it exists on the navball"). Every other panel gets its black and, on top of it, its bar (Frame).
        if (key != "nav" && _boxes.TryGetValue(key, out var b)) Frame(key, b.Min, b.Max, new Vector2(10f, 7f) * _ts0);
        Measure(key);
    }

    /// <summary>Measures what is drawn from here as part of a group, without drawing its black again (the crew, which is drawn after the rest of its group).</summary>
    private void Measure(string key)
    {
        PlateEnd();
        _p.ResetBounds();
        _plateKey = key;
    }

    private void PlateEnd()
    {
        if (_plateKey is not { } key) return;
        _plateKey = null;
        if (_p.HasBounds) Include(key, _p.BoundsMin, _p.BoundsMax);
    }

    private void Include(string key, Vector2 min, Vector2 max)
    {
        if (_boxNow.TryGetValue(key, out var have)) { min = Vector2.Min(min, have.Min); max = Vector2.Max(max, have.Max); }
        _boxNow[key] = (min, max);
    }

    /// <summary>The frame's boxes become the ones the black is drawn from next frame.</summary>
    private void KeepBoxes()
    {
        PlateEnd();
        if (Alerts.CrewBox is { } crew && _boxNow.ContainsKey("tl")) Include("tl", crew.Min, crew.Max);
        foreach (string key in PlateKeys)
        {
            if (!_boxNow.TryGetValue(key, out var now)) { _boxes.Remove(key); continue; }
            // (a panel just collapsed, expanded or reopened is followed at once: _refresh)
            if (!_refresh.Contains(key) && _boxes.TryGetValue(key, out var old) && _dragId is null && !Settings.NamesShown && !ForceNames)
            {
                Vector2 m = new Vector2(14f, 12f) * _ts0;
                bool over = _mouse.X >= old.Min.X - m.X && _mouse.X <= old.Max.X + m.X && _mouse.Y >= old.Min.Y - m.Y && _mouse.Y <= old.Max.Y + m.Y;
                // the bar is part of the panel: the pointer on it holds the box still as well
                if (_frames.TryGetValue(key, out var f) && _mouse.X >= f.Min.X - m.X && _mouse.X <= f.Max.X + m.X && _mouse.Y >= f.Min.Y - m.Y && _mouse.Y <= f.Max.Y + m.Y) over = true;
                if (over || _zone == key || (key == "nav" && _zone is "left" or "right" or "top" or "bottom")) continue;
            }
            _boxes[key] = now;
        }
        _boxNow.Clear();
        _refresh.Clear();
    }
    /// <summary>The invisible window that takes the click is brought in front of every other window (the HUD-off button, which may be over a stock gauge).</summary>
    private bool _hitOnTop;
    /// <summary>The controls did not fit bent along the bottom of the rim and were drawn as a straight row (last frame).</summary>
    private bool _bottomStraight;
    /// <summary>The height of the game's menu bar, which the top groups and the sphere must stay under.</summary>
    private float _top;
    /// <summary>The craft's outline on screen, one convex shape per part. Far-side marks inside it are not drawn.</summary>
    private readonly List<(Vector2[] Hull, Vector2 Min, Vector2 Max)> _mask = new();
    /// <summary>Draw the outline shapes themselves. For the test scenario, to check they sit on the craft.</summary>
    public bool ShowMask;
    private float _rs, _ts, _w, _h;
    private bool _attached;
    private double3 _r, _u, _f;
    private doubleQuat _helm2Cce, _nb2Cce;
    private string _zone = "";
    private double _clock;
    // The sphere's place on screen, held steady. See Hold.
    private Vector2 _cSmooth, _cHeld;
    private float _rsHeld, _dt;
    /// <summary>The common size of text and symbols. <see cref="_ts"/> is this, except while one of the four groups is being drawn at its own size.</summary>
    private float _ts0;
    private bool _heldOk;

    // ---------- gathered a few times a second ----------
    private sealed class Tank { public string Name = ""; public Rgb Col; public float Frac; public string Amount = ""; public float Mass; public double ChangedAt = -1e9; public bool Seen; }
    private sealed class Stage { public int Number, Index; public bool Activated; public readonly List<ImTextureRef?> Icons = new(); }
    private readonly record struct Event(string Name, string Value, Rgb Col, UniverseTime At);
    private readonly Dictionary<string, Tank> _tanks = new();
    private readonly List<Tank> _tankRows = new();
    private readonly List<Stage> _stages = new();
    private readonly List<Event> _events = new();
    private readonly List<DoseTerm> _doseTerms = new();
    /// <summary>The stock Radiation panel's second number: the dose averaged over one time round the orbit, in mSv/h. NaN while the game has no average.</summary>
    private double _orbitDoseMsvH = double.NaN;
    private readonly OrbitDoseAverageCache _orbitDoseCache = new();
    /// <summary>The player opened the stock staging list from the EDIT chip. SpatialHudMod leaves it showing while this is set.</summary>
    public bool StockStaging;
    private double _doseMsvH = double.NaN, _sinceSlow = 99.0, _stageAnimAt = -1e9;
    private int _lastNext = int.MinValue;
    private bool _apListed = true;
    private Enum _lastTarget = FlightComputerAttitudeTrackTarget.Prograde;

    /// <summary>The lines the top-right group has: one for each coming event, one more for its NEXT heading when names are always shown, and never none.</summary>
    private int EventRows => Math.Max(1, _events.Count + (_events.Count > 0 && (Settings.NamesShown || ForceNames) ? 1 : 0));
    private bool Show(string zone) => Settings.NamesShown || ForceNames || _zone == zone;
    private bool Near(Vector2 p) => Settings.NamesShown || ForceNames || Vector2.Distance(p, _mouse) < 24f * _ts;
    private static float2 F(Vector2 v) => new(v.X, v.Y);
    private static Vector2 V(float2 v) => new(v.X, v.Y);

    // =====================================================================================================
    public void Draw(double dt)
    {
        Chrome.Outline = Settings.BarOutline;      // the settings list's BARS choice, for every bar drawn this frame
        _hits.Clear();
        _late.Clear();
        _marks.Clear();
        Diagnostics = "";
        _hitOnTop = false;
        _clock += Math.Clamp(dt, 0.0, 0.25);
        _dt = (float)Math.Clamp(dt, 0.0, 0.25);
        Vehicle? v = Program.ControlledVehicle;
        if (v is null || v.IsDisposed || Program.Editor is not null) return;
        if (Program.MainViewport is not { } vp || vp.GetCamera() is not { } cam) return;
        _w = vp.Size.X; _h = vp.Size.Y;
        if (_w < 480f || _h < 320f) return;
        _v = v;
        _vpMin = new Vector2(vp.Position.X, vp.Position.Y);
        _vpMax = _vpMin + new Vector2(_w, _h);
        _ts = Math.Clamp(_h / 1080f, 0.8f, 1.7f) * Settings.Scale;
        _ts0 = _ts;
        _mouse = V(ImGui.GetMousePos());
        // KSA's menu bar is an ordinary window, so ImGui's work area does not leave room for it: one frame's height does.
        _top = Math.Clamp(MathF.Max(ImGui.GetMainViewport().WorkPos.Y - _vpMin.Y, ImGui.GetFrameHeight() + 2f), 0f, 80f);

        _p.Begin(ImGui.GetBackgroundDrawList(ImGui.GetMainViewport()));
        _p.Dl.PushClipRect(F(_vpMin), F(_vpMax), false);
        try
        {
            _helm2Cce = v.GetHelm2Cce();
            _nb2Cce = doubleQuat.Concatenate(v.NavBallData.Navball2Helm, _helm2Cce);
            SetupSphere(cam, vp.Mode == CameraMode.Map);
            PlaceCorners();
            _zone = ZoneAt(_mouse);
            _navHot = NavHot();
            _frames.Clear();
            _tip = null;

            _sinceSlow += Math.Clamp(dt, 0.0, 0.25);
            if (_sinceSlow >= 0.25) { _sinceSlow = 0.0; Guard("gather", Gather); Guard("crew alert", () => _crewAlert = CrewAlert()); }

            _plateKey = null;
            if (Shown("nav"))
            {
                Guard("belts", Belts);
                // The circle round the ball: one plain line, without the dark edge the HUD's other lines have, which
                // made it read three pixels thick (Rhen, 2026-12-06: "the circle that surrounds the navball should be
                // a bit thinner").
                _p.Under = false;
                _p.Circle(_c, _rs, Ink, 0.5f, 0.6f);
                _p.Under = true;
                Guard("navball", Navball);
                Guard("engine", RimLeft);
                Guard("tanks", RimRight);
                Guard("top", RimTop);
                Guard("controls", RimBottom);
            }
            else { MenuOpen = false; SettingsOpen = false; }      // the attitude and settings lists hang on the ball
            PlateEnd();
            Guard("corners", Corners);
            Guard("crew", Crew);
            Guard("orbit", OrbitPanel);
            Guard("flight", FlightPanel);
            Guard("glance", Glance);
            Guard("buttons", Buttons);
            if (ShowMask)
                foreach (var (hull, _, _) in _mask)
                    for (int i = 0; i < hull.Length; i++) _p.Line(hull[i], hull[(i + 1) % hull.Length], Warn, 0.6f);
            // Labels that belong to points on the sphere are drawn last, over everything. Two markers close
            // together would print their numbers on top of each other, so a label that would land on one
            // already placed is moved down until it is clear.
            var placed = new List<(Vector2 Min, Vector2 Max)>();
            foreach (var l in _late)
            {
                float lw = 0f, lhh = l.Lines.Length * 16f * _ts;
                foreach (var line in l.Lines) lw = MathF.Max(lw, _p.TextWidth(line.S, line.Size * _ts));
                Vector2 at = l.At;
                for (int tries = 0; tries < 5; tries++)
                {
                    Vector2 min = new(at.X - lw * l.Align - 3f, at.Y - 8f * _ts), max = min + new Vector2(lw + 6f, lhh);
                    float below = float.NaN;
                    foreach (var r in placed)
                        if (min.X < r.Max.X && max.X > r.Min.X && min.Y < r.Max.Y && max.Y > r.Min.Y) { below = r.Max.Y + 9f * _ts; break; }
                    if (float.IsNaN(below)) { placed.Add((min, max)); break; }
                    at.Y = below;
                }
                for (int i = 0; i < l.Lines.Length; i++)
                    _p.Text(at + new Vector2(0, i * 16f * _ts), l.Lines[i].S, l.Lines[i].Col, l.Alpha, l.Lines[i].Size * _ts, l.Align);
            }
            Guard("panel menu", DrawPanelMenu);
            DrawTip();
            KeepBoxes();
        }
        finally
        {
            _p.Dl.PopClipRect();
        }
        Guard("menu", DrawMenu);
        Guard("interact", Interact);
        Diagnostics = string.Create(CultureInfo.InvariantCulture,
            $"centre {_c.X - _vpMin.X:F0},{_c.Y - _vpMin.Y:F0} radius {_rs:F0} px, {(_attached ? "on the craft" : Settings.Panels ? "a panel" : "pinned")}, view {_w:F0}x{_h:F0}, text scale {_ts:F2}, frame {v.NavBallData.Frame}, marks {_marks.Count}, mask {_mask.Count} parts, tanks {_tankRows.Count}, stages {_stages.Count}, events {_events.Count}, dose {_doseMsvH:G3} mSv/h, hits {_hits.Count}, zone '{_zone}'");
    }

    private static void Guard(string what, Action draw)
    {
        try { draw(); }
        catch (Exception e) { Log.ErrorOnce(what, e); }
    }

    // ---------- where the sphere is on screen ----------
    private void SetupSphere(Camera cam, bool map)
    {
        // Two sizes. Held to the screen: 1.45 craft radii, but never bigger than about a third of the screen's
        // height, so at flying distances it is simply that big. The vehicle's own size: just outside the hull,
        // and free to grow and shrink with the camera's distance until it would no longer fit the screen.
        bool own = Settings.VehicleScale;
        double radius = Math.Max(0.5, _v.MeanRadius) * (own ? VehicleSphereScale : SphereScale);
        double3 cEgo = cam.GetPositionEgo(_v);
        double dist = cEgo.Length();
        float rMax = own ? 0.46f * MathF.Min(_w, _h - _top) : MathF.Min(0.30f * MathF.Min(_w, _h), (_w * 0.5f - 250f * _ts) / 1.2f);
        float rMin = MathF.Min(rMax, (own ? 56f : 84f) * _ts);
        _mask.Clear();
        _attached = !Settings.Panels && !map && dist > 1e-3 && double.IsFinite(dist);

        double3 f = _attached ? cEgo / dist : cam.GetForwardEcl();
        double3 r = double3.Cross(f, cam.GetUpEcl());
        r = r.Length() < 1e-9 ? cam.GetRightEcl() : r.Normalized();
        double3 u = double3.Cross(r, f);
        _sR = new Vector2(1, 0);
        _sU = new Vector2(0, -1);
        float world = 0f;
        Vector2 c = default;
        // where the craft is on screen, whether or not the navball is round it (SnapBack needs it off the craft)
        _craftSeen = false;
        if (!map && dist > 1e-3 && double.IsFinite(dist))
        {
            Vector2 s0 = _vpMin + V(cam.EgoToScreen(cEgo, true));
            if (float.IsFinite(s0.X) && float.IsFinite(s0.Y) && s0.X >= _vpMin.X && s0.X <= _vpMax.X && s0.Y >= _vpMin.Y && s0.Y <= _vpMax.Y)
            {
                _craftAt = s0;
                _craftSeen = true;
            }
        }
        if (_attached)
        {
            // Which way "right" and "up" run on screen is measured, not assumed: two points a little to the
            // side of the craft and a little above it are projected with the game's own camera.
            Vector2 c0 = V(cam.EgoToScreen(cEgo, true));
            double step = dist * 0.02;
            Vector2 dr = V(cam.EgoToScreen(cEgo + r * step, false)) - c0, du = V(cam.EgoToScreen(cEgo + u * step, false)) - c0;
            float lr = dr.Length(), lu = du.Length();
            if (!float.IsFinite(c0.X) || !float.IsFinite(c0.Y) || !(lr > 1e-3f) || !(lu > 1e-3f)) _attached = false;
            else
            {
                _sR = dr / lr; _sU = du / lu;
                double pxPerMetre = lr / step;
                // the outline of a sphere seen from outside it is wider than its radius at that distance
                world = dist > radius * 1.02 ? (float)(pxPerMetre * radius * dist / Math.Sqrt(dist * dist - radius * radius)) : float.MaxValue;
                c = _vpMin + c0;
                if (c.X < _vpMin.X - 40f || c.X > _vpMax.X + 40f || c.Y < _vpMin.Y - 40f || c.Y > _vpMax.Y + 40f) _attached = false;
            }
        }
        if (_attached)
        {
            // the player's own scale (the blue button) on top of the size the layout gives it
            _rs = HoldRadius(Math.Clamp(Math.Clamp(world, rMin, rMax) * Settings.CraftScale, 40f * _ts, 0.46f * MathF.Min(_w, _h - _top)));
            // room for the rim's text on every side, so the instrument is never cut by the screen's edge
            float mx = _rs * 1.2f + 190f * _ts, my = _rs * 1.1f + 60f * _ts;
            c.X = mx * 2f < _w ? Math.Clamp(c.X, _vpMin.X + mx, _vpMax.X - mx) : _vpMin.X + _w * 0.5f;
            c.Y = my * 2f + _top < _h ? Math.Clamp(c.Y, _vpMin.Y + _top + my, _vpMax.Y - my) : _vpMin.Y + (_h + _top) * 0.5f;
            _c = Hold(c);
            BuildMask(cam, cEgo);
        }
        else
        {
            // Not on the craft: a panel the player placed (the second layout), or the craft is out of view and
            // the instrument sits low in the middle. Off the craft, the camera's angle means nothing to the
            // ball, so it is read the way a classic navball is: looking along the nose with the craft's top
            // up. The nose is then the middle of the ball, and a marker to its right means "turn right".
            _rs = Settings.Panels ? Math.Clamp(Settings.NavRadius * _ts, 50f, 0.45f * MathF.Min(_w, _h)) : MathF.Min(rMax, 150f * _ts) * Settings.CraftScale;
            Vector2 low = new(0.5f, 1f - (_rs * 1.15f + 70f * _ts) / _h);
            Vector2 at = Settings.Panels ? Settings.Place("nav") ?? low : low;
            _c = _vpMin + new Vector2(MathF.Round(at.X * _w), MathF.Round(at.Y * _h));
            _heldOk = false;
            _rsHeld = 0f;
            f = -double3.UnitX.Transform(_helm2Cce).Normalized();
            r = double3.UnitY.Transform(_helm2Cce).Normalized();
            u = (-double3.UnitZ).Transform(_helm2Cce).Normalized();
            _sR = new Vector2(1, 0); _sU = new Vector2(0, -1);
        }
        _f = f; _r = r; _u = u;
    }

    /// <summary>
    /// The sphere's centre, on whole pixels and free of shimmer. The craft's projected place wanders by a
    /// fraction of a pixel from frame to frame. Text is drawn on whole pixels (Pen.Text), so a centre that
    /// sat near a half pixel made every readout round a different way each frame and hop a pixel up and
    /// down (seen in the first tour video, 2026-11-27: the tank rows moved 1 px between frames while the
    /// camera was steady). Three steps: a real move of more than a few pixels is followed at once; smaller
    /// changes are averaged over about a tenth of a second; and the whole-pixel centre only changes when
    /// the average has moved most of a pixel away from it. Everything hung on the centre then moves as one.
    /// </summary>
    private Vector2 Hold(Vector2 c)
    {
        if (!_heldOk || Vector2.Distance(c, _cSmooth) > 6f) _cSmooth = c;
        else _cSmooth += (c - _cSmooth) * Math.Clamp(_dt * 12f, 0f, 1f);
        if (!_heldOk || MathF.Abs(_cSmooth.X - _cHeld.X) > 0.75f) _cHeld.X = MathF.Round(_cSmooth.X);
        if (!_heldOk || MathF.Abs(_cSmooth.Y - _cHeld.Y) > 0.75f) _cHeld.Y = MathF.Round(_cSmooth.Y);
        _heldOk = true;
        return _cHeld;
    }

    /// <summary>The sphere's radius on whole pixels, changed only when it has really changed. See <see cref="Hold"/>.</summary>
    private float HoldRadius(float r)
    {
        if (_rsHeld <= 0f || MathF.Abs(r - _rsHeld) > 0.75f) _rsHeld = MathF.Round(r);
        return _rsHeld;
    }

    /// <summary>
    /// The craft's outline on screen: every part's bounding box (in the vehicle's own frame) put through the
    /// game's camera, and the eight corners wrapped in a convex shape. Boxes overhang a round tank a little at
    /// the corners, so a far-side mark can vanish a few pixels early; that reads better than one showing
    /// through the hull.
    /// </summary>
    private void BuildMask(Camera cam, double3 cEgo)
    {
        double4x4 asmb2Ego = _v.GetMatrixAsmb2Ego(cEgo);
        ReadOnlySpan<Part> parts = _v.Parts.Parts;
        Span<Vector2> pts = stackalloc Vector2[8];
        for (int i = 0; i < parts.Length && _mask.Count < 500; i++)
        {
            (double3 mn, double3 mx) = parts[i].BoundingBoxVehicleAsmb;
            double sum = mn.X + mn.Y + mn.Z + mx.X + mx.Y + mx.Z;
            if (!double.IsFinite(sum) || Math.Abs(sum) > 1e7 || !(mx.X > mn.X) || !(mx.Y > mn.Y) || !(mx.Z > mn.Z)) continue;
            bool ok = true;
            Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
            for (int k = 0; k < 8 && ok; k++)
            {
                double3 corner = new((k & 1) == 0 ? mn.X : mx.X, (k & 2) == 0 ? mn.Y : mx.Y, (k & 4) == 0 ? mn.Z : mx.Z);
                Vector2 s = V(cam.EgoToScreen(corner.Transform(asmb2Ego), true));
                if (!float.IsFinite(s.X) || !float.IsFinite(s.Y)) { ok = false; break; }
                pts[k] = _vpMin + s;
                lo = Vector2.Min(lo, pts[k]); hi = Vector2.Max(hi, pts[k]);
            }
            if (!ok || hi.X - lo.X < 2f || hi.Y - lo.Y < 2f) continue;
            _mask.Add((ConvexHull(pts), lo, hi));
        }
    }

    /// <summary>The convex outline of a handful of points, anticlockwise (Andrew's monotone chain).</summary>
    private static Vector2[] ConvexHull(Span<Vector2> points)
    {
        Vector2[] p = points.ToArray();
        Array.Sort(p, (a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var hull = new Vector2[p.Length * 2];
        int n = 0;
        for (int i = 0; i < p.Length; i++) { while (n >= 2 && Cross(hull[n - 2], hull[n - 1], p[i]) <= 0f) n--; hull[n++] = p[i]; }
        for (int i = p.Length - 2, lower = n + 1; i >= 0; i--) { while (n >= lower && Cross(hull[n - 2], hull[n - 1], p[i]) <= 0f) n--; hull[n++] = p[i]; }
        return hull.AsSpan(0, Math.Max(1, n - 1)).ToArray();
    }

    private bool InMask(Vector2 q)
    {
        foreach (var (hull, lo, hi) in _mask)
        {
            if (q.X < lo.X || q.X > hi.X || q.Y < lo.Y || q.Y > hi.Y || hull.Length < 3) continue;
            bool inside = true;
            for (int i = 0; i < hull.Length && inside; i++)
            {
                Vector2 a = hull[i], b = hull[(i + 1) % hull.Length];
                if ((b.X - a.X) * (q.Y - a.Y) - (b.Y - a.Y) * (q.X - a.X) < 0f) inside = false;
            }
            if (inside) return true;
        }
        return false;
    }

    /// <summary>A mark on the far side of the sphere that the craft covers.</summary>
    private bool Hidden(Vector2 q, float depth) => _attached && depth > 0.03f && _mask.Count > 0 && InMask(q);

    /// <summary>A dashed line from the craft out to a point on the sphere. When that point is on the far side, the dashes the craft covers are left out.</summary>
    private void DashOut(Vector2 a, Vector2 b, Rgb col, float alpha, float on, float off, bool far)
    {
        if (!far || !_attached || _mask.Count == 0) { _p.Dash(a, b, col, alpha, on, off); return; }
        float len = Vector2.Distance(a, b);
        if (len < 0.5f) return;
        Vector2 dir = (b - a) / len;
        for (float s = 0f; s < len; s += on + off)
        {
            Vector2 p0 = a + dir * s, p1 = a + dir * MathF.Min(len, s + on);
            if (!InMask((p0 + p1) * 0.5f)) _p.Line(p0, p1, col, alpha);
        }
    }

    /// <summary>The four groups' anchor points: each one's own screen corner, or where the player dragged it.</summary>
    private void PlaceCorners()
    {
        float m = MathF.Max(14f, 22f * _ts);
        Vector2 At(string key, Vector2 corner) => Settings.Place(key) is { } p ? _vpMin + new Vector2(p.X * _w, p.Y * _h) : corner;
        // (each top panel's own place is low enough for its bar to clear the game's menu bar; the top-right one
        // also clears the panel menu, which has the very corner)
        _aTL = At("tl", _vpMin + new Vector2(m, _top + 45f * _ts));
        _aTR = At("tr", new Vector2(_vpMax.X - m, _vpMin.Y + _top + 80f * _ts));
        _aBL = At("bl", new Vector2(_vpMin.X + m, _vpMax.Y - m));
        // (left of the corner by enough to leave the reset button the very corner to itself)
        _aBR = At("br", new Vector2(_vpMax.X - m - 46f * _ts, _vpMax.Y - m));
        _aFly = At("fly", new Vector2(_vpMax.X - m - (FlyWidth + 6f) * _ts, _vpMin.Y + _top + (_h - _top) * 0.5f - 130f * _ts));
        _aTop = At("top", new Vector2(_vpMin.X + _w * 0.5f, _vpMin.Y + _top + 32f * _ts));
        _aOrb = At("orb", new Vector2(_vpMin.X + m, _vpMin.Y + _top + (_h - _top) * 0.5f - 172f * _ts));
    }

    // ---------- the three buttons ----------
    /// <summary>
    /// A button's picture: points, the lines between them, and the filled faces. The numbers are the owner's
    /// own drawing (Blender, 2026-11-27), unchanged: a circle of radius 1 at the origin stands for the navball,
    /// y runs up, and the three pictures sit in a row at the bottom right corner of the circle's square,
    /// which is the point (1, -1). So the same numbers give each picture's shape, its size against the
    /// navball, and its place in the row. Of his three, the settings picture is still drawn; scale and move
    /// went to the panels' bars on 2026-12-06 (git has the two drawings).
    /// </summary>
    private sealed record Glyph(float[] V, int[] E, int[][] F);

    private static readonly Glyph GlyphSettings = new(
        new[]
        {
            0.743f, -0.9876f, 0.7881f, -0.9876f, 0.743f, -0.9769f, 0.7881f, -0.9769f, 0.743f, -0.9713f, 0.7881f, -0.9713f,
            0.743f, -0.9605f, 0.7881f, -0.9605f, 0.743f, -0.9549f, 0.7881f, -0.9549f, 0.743f, -0.9442f, 0.7881f, -0.9442f,
            0.7966f, -0.9951f, 0.7345f, -0.9951f, 0.7345f, -0.9787f, 0.7966f, -0.9787f, 0.7345f, -0.9531f, 0.7966f, -0.9531f,
            0.7345f, -0.9367f, 0.7966f, -0.9367f,
        },
        new[] { 0, 2, 1, 0, 3, 1, 2, 3, 12, 13, 5, 4, 13, 14, 6, 7, 8, 10, 9, 8, 11, 9, 10, 11, 4, 6, 7, 5, 15, 12, 16, 18, 19, 17, 18, 19 },
        new[] { new[] { 0, 1, 3, 2 }, new[] { 8, 9, 11, 10 }, new[] { 4, 5, 7, 6 } });

    /// <summary>A picture drawn in a square of its own (0 to 1 each way, y up), set into the row's next place to the left: <paramref name="left"/> is that place's left edge in the owner's units.</summary>
    private static Glyph Boxed(float left, float[] uv, int[] edges, int[][] faces)
    {
        const float Size = 0.0675f;       // the width of the owner's scale picture
        var v = new float[uv.Length];
        for (int i = 0; i + 1 < uv.Length; i += 2) { v[i] = left + uv[i] * Size; v[i + 1] = -1f + uv[i + 1] * Size; }
        return new Glyph(v, edges, faces);
    }

    // The two mode buttons' pictures are the icon set's rocket and airplane now (Buttons, IconButton).
    private static readonly Rgb BtnRocket = new(0xff, 0x8a, 0x3c), BtnPlane = new(0x5f, 0xe0, 0xc8);

    /// <summary>
    /// The reset button's picture, mine (the owner asked for the button, 2026-11-28, not for a shape): a
    /// circular arrow, most of a circle with an arrowhead on its end, in a square the size of the owner's
    /// scale picture whose bottom right corner is the point (1, -1).
    /// </summary>
    private static readonly Glyph GlyphReset = MakeReset();

    // Orange-red, the colour a reset or undo usually wears, and none of the other buttons' (the owner asked for
    // "some color that makes sense for reset" and thicker lines, as white thin ones were hard to spot)
    private static readonly Rgb BtnReset = new(0xff, 0x6a, 0x2a);

    private static Glyph MakeReset()
    {
        const int N = 28;
        const float R = 0.36f, From = 100f, Sweep = 285f;
        var uv = new List<float>();
        var edges = new List<int>();
        for (int i = 0; i <= N; i++)
        {
            float t = (From + Sweep * i / N) * MathF.PI / 180f;
            uv.Add(0.5f + R * MathF.Cos(t)); uv.Add(0.5f + R * MathF.Sin(t));
            if (i > 0) { edges.Add(i - 1); edges.Add(i); }
        }
        // the arrowhead, pointing on round the circle (anticlockwise) from the arc's end
        float e = (From + Sweep) * MathF.PI / 180f;
        Vector2 end = new(0.5f + R * MathF.Cos(e), 0.5f + R * MathF.Sin(e));
        Vector2 radial = new(MathF.Cos(e), MathF.Sin(e)), along = new(-MathF.Sin(e), MathF.Cos(e));
        Vector2 tip = end + along * 0.2f, outer = end + radial * 0.15f, inner = end - radial * 0.15f;
        int h = N + 1;
        uv.AddRange(new[] { tip.X, tip.Y, outer.X, outer.Y, inner.X, inner.Y });
        return Boxed(1f - 0.0675f, uv.ToArray(), edges.ToArray(), new[] { new[] { h, h + 1, h + 2 } });
    }

    // The owner's colours for them (2026-11-27): scale blue, move yellow, settings magenta.
    private static readonly Rgb BtnBlue = new(0x5a, 0xa9, 0xff), BtnYellow = new(0xff, 0xd8, 0x4a), BtnMagenta = new(0xff, 0x5a, 0xd1);

    /// <summary>
    /// Draws one button and makes it work. <paramref name="corner"/> is where the drawing's point (1, -1)
    /// goes on screen and <paramref name="unit"/> is how many pixels the drawing's radius of 1 is. A button
    /// with <paramref name="drag"/> is pressed and pulled; one with <paramref name="act"/> is clicked. Its
    /// name shows above it while the pointer is on it.
    /// </summary>
    private void Button(string id, Glyph g, Vector2 corner, float unit, Rgb col, string name, Action? act, Action<Vector2>? drag, bool lit = false, float nameAlign = 0.5f, float width = 0f, Vector2? nameAt = null)
    {
        int n = g.V.Length / 2;
        Span<Vector2> p = stackalloc Vector2[n];
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < n; i++)
        {
            p[i] = corner + new Vector2(g.V[2 * i] - 1f, -(g.V[2 * i + 1] + 1f)) * unit;
            min = Vector2.Min(min, p[i]); max = Vector2.Max(max, p[i]);
        }
        // never a smaller target than a fingertip of pointer, however small the picture is drawn
        Vector2 mid = (min + max) * 0.5f, half = Vector2.Max((max - min) * 0.5f + new Vector2(2f, 2f) * _ts0, new Vector2(8f, 8f) * _ts0);
        bool hot = _dragId == id || (MathF.Abs(_mouse.X - mid.X) <= half.X && MathF.Abs(_mouse.Y - mid.Y) <= half.Y);
        float a = hot || lit ? 1f : 0.75f;
        foreach (int[] f in g.F)
            for (int i = 1; i + 1 < f.Length; i++) _p.Triangle(p[f[0]], p[f[i]], p[f[i + 1]], col, a, true);
        for (int i = 0; i + 1 < g.E.Length; i += 2) _p.Line(p[g.E[i]], p[g.E[i + 1]], col, a, width);
        if (hot && nameAt is { } beside) _p.Text(beside, name, col, 1f, 10f * _ts0, 1f);
        else if (hot) _p.Text(new Vector2(nameAlign >= 1f ? mid.X + half.X : mid.X, mid.Y - half.Y - 9f * _ts0), name, col, 1f, 10f * _ts0, nameAlign);
        _hits.Add(new Hit(id, mid - half, mid + half, act ?? (() => { }), drag));
    }

    /// <summary>
    /// Puts the navball back round the craft (the owner's request, 2026-11-28). While the navball is being
    /// pulled by its move button and is off the craft, a ring marks the craft. Hold the navball's middle
    /// inside that ring for two seconds and it snaps back on to the craft, which is the change back to the
    /// craft style. A second ring round the outside of the navball fills as the two seconds run, and a line
    /// of text above it counts them down.
    ///
    /// <para>A navball that has only just been pulled off the craft starts inside the ring, so it must leave
    /// the ring once before the count can start. After the snap the pull is over: the button stays put until
    /// the mouse button is let go (<see cref="_snapHold"/>), or the same pull would take it straight off again.</para>
    /// </summary>
    private void SnapBack()
    {
        const float Hold = 2f;
        if (_dragId != "btn:move") { _snapArmed = true; _snapT = 0f; return; }
        if (!Settings.Panels || !_craftSeen) { _snapT = 0f; return; }
        float zone = MathF.Max(0.45f * _rs, 60f * _ts);
        bool inside = Vector2.Distance(_c, _craftAt) < zone;
        if (!inside) { _snapArmed = true; _snapT = 0f; }
        else if (_snapArmed) _snapT += Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);      // real time, not the game's

        bool counting = _snapT > 0f;
        _p.Circle(_craftAt, zone, BtnYellow, counting ? 0.45f : 0.6f, 1.2f);
        Vector2 label = _craftAt - new Vector2(0f, zone + 12f * _ts);
        if (!counting)
        {
            _p.Text(label, "HOLD HERE TO SNAP BACK", BtnYellow, 0.8f, 10f * _ts, 0.5f);
            return;
        }
        float done = Math.Clamp(_snapT / Hold, 0f, 1f);
        // the count runs round the outside of the navball itself, from the top (the owner, 2026-11-28)
        // A heavy band, ten times the first try's width: it has to be plain at a glance that something is
        // loading over the craft (the owner, same day). A faint full band under it shows how far there is to go.
        float thick = 25f * _ts, ring = _rs * 1.03f + thick * 0.5f;
        _p.Circle(_c, ring, BtnYellow, 0.18f, thick);
        _p.Arc(_c, ring, -MathF.PI / 2f, -MathF.PI / 2f + 2f * MathF.PI * done, BtnYellow, 1f, thick);
        string left = Math.Max(0f, Hold - _snapT).ToString("F1", CultureInfo.InvariantCulture);
        _p.Text(_c - new Vector2(0f, _rs * 1.03f + thick + 22f * _ts), "SNAPPING BACK TO CRAFT  " + left, BtnYellow, 1f, 15f * _ts, 0.5f);
        if (_snapT < Hold) return;
        Settings.Panels = false;
        Settings.Save();
        _dragId = null;
        _snapHold = true;
        _snapT = 0f;
    }

    /// <summary>
    /// The three buttons at the bottom right of the navball: rocket, airplane and settings (magenta: click for
    /// the list of styles). There are no keys (the owner's choice, 2026-11-27: the game already uses them,
    /// Control and backslash opens its console).
    ///
    /// <para>Scale and move were buttons here, and at the bottom right of every group, until 2026-12-06 (Rhen:
    /// "remove all of the yellow move markers and add the scale marker and the transparency marker to the bars").
    /// A panel is now moved by pulling its bar, and scaled and faded from the bar's own controls (HudChrome.cs).
    /// Pulling the navball's bar while the navball is round the craft takes it off the craft, which is the
    /// change to the panels style, as pulling its move button was.</para>
    /// </summary>
    private void Buttons()
    {
        _ts = _ts0;
        SnapBack();
        if (Open("nav"))
        {
            // The owner's drawing is sized against the navball. Below a small navball the buttons stop shrinking.
            // The row sits a little outside the corner of the navball's square, down and to the right (the owner
            // asked for that after seeing it on the corner itself, where it crowded the end of the tank arcs).
            float unit = MathF.Max(_rs, 135f * _ts);
            Vector2 corner = _c + new Vector2(_rs, _rs) + new Vector2(0.17f, 0.15f) * unit;
            // The two modes, left of the settings button; the one in force is lit in its colour, the other grey.
            // Each has the square it always had in the owner's row; the pictures are the icon set's own since
            // 2026-12-06 (Rhen: "the new icons you made for the rocket (stages icon, but not separated pieces) and
            // the airplane look good, can we use them for the navball icons?").
            const float Size = 0.0675f;       // the width of one picture in the owner's row, in his units
            Vector2 Box(float left) => corner + new Vector2(left - 1f + Size * 0.5f, -Size * 0.5f) * unit;
            IconButton("btn:plane", "fly", Box(0.6325f), Size * unit * 1.25f, Settings.Plane ? BtnPlane : Dim, "AIRPLANE", () =>
            {
                Settings.Plane = true;
                _v.SetNavBallFrame(VehicleReferenceFrame.EnuBody);       // a wing flies against the ground
                Settings.Save();
            }, Settings.Plane);
            IconButton("btn:rocket", "rocket", Box(0.5325f), Size * unit * 1.25f, Settings.Plane ? Dim : BtnRocket, "ROCKET", () => { Settings.Plane = false; Settings.Save(); }, !Settings.Plane);
            Button("btn:settings", GlyphSettings, corner, unit, BtnMagenta, "SETTINGS", () => { SettingsOpen = !SettingsOpen; if (SettingsOpen) MenuOpen = false; }, null, SettingsOpen);
        }

        // Reset, always in the screen's bottom right corner while the HUD is on (the owner, 2026-11-28: "a
        // reset UI button, lets put it on the bottom right and it's always there when the spatial UI is
        // active"). One click puts every panel back in its own place and size, opens any that was minimized or
        // closed, and puts the navball back on the craft. It is added last, so it wins the click over anything
        // dragged on top of it.
        // three times the size of the other small buttons (the owner, 2026-11-28: "make the reset UI button 3x bigger")
        Vector2 rc = _vpMax - new Vector2(10f, 8f) * _ts0;
        // Two clicks (2026-12-04): one click wiped every place and size with no way back, and the button is big and in a
        // corner the pointer passes (Rhen: "some of the UI resets randomly"). The first click arms it for three seconds.
        bool armed = _clock - _resetArmedAt < 3.0;
        Button("btn:reset", GlyphReset, rc, 600f * _ts0, BtnReset, armed ? "CLICK AGAIN TO RESET EVERY PANEL" : "RESET UI", () =>
        {
            if (_clock - _resetArmedAt >= 3.0) { _resetArmedAt = _clock; return; }
            _resetArmedAt = -1e9;
            Settings.ResetPanels();
            Settings.Panels = false;
            _snapArmed = true;
            Settings.Save();
            Log.Info("from its button: reset every place and size, navball back on the craft");
        }, null, armed, 1f, 3f * _ts0);
    }

    /// <summary>One of the navball's two mode buttons: an icon from the shared set, with the dark edge the HUD's lines have, since it stands over the open view.</summary>
    private void IconButton(string id, string icon, Vector2 centre, float size, Rgb col, string name, Action act, bool lit)
    {
        // never a smaller target than a fingertip of pointer, however small the picture is drawn
        Vector2 half = Vector2.Max(new Vector2(size * 0.5f + 2f * _ts0), new Vector2(8f, 8f) * _ts0);
        bool hot = MathF.Abs(_mouse.X - centre.X) <= half.X && MathF.Abs(_mouse.Y - centre.Y) <= half.Y;
        Chrome.Icon(_p, icon, centre, size, col, hot || lit ? 1f : 0.75f, 0f, true, true);
        if (hot) _p.Text(new Vector2(centre.X, centre.Y - half.Y - 9f * _ts0), name, col, 1f, 10f * _ts0, 0.5f);
        _hits.Add(new Hit(id, centre - half, centre + half, act));
    }

    /// <summary>
    /// The HUD is switched off: all that is drawn is the settings button, in the screen's bottom right
    /// corner, and a click on it switches the HUD back on. Without it there would be no way back, since
    /// there are no keys.
    /// </summary>
    public void DrawOff()
    {
        _hits.Clear();
        Diagnostics = "";
        if (Program.MainViewport is not { } vp) return;
        _w = vp.Size.X; _h = vp.Size.Y;
        if (_w < 480f || _h < 320f) return;
        _vpMin = new Vector2(vp.Position.X, vp.Position.Y);
        _vpMax = _vpMin + new Vector2(_w, _h);
        _ts = Math.Clamp(_h / 1080f, 0.8f, 1.7f) * Settings.Scale;
        _ts0 = _ts;
        _mouse = V(ImGui.GetMousePos());
        // Over the stock gauges, not behind them: with the HUD off they are back, and one may sit in this
        // corner (seen 2026-11-27: the autopilot panel hid half the button). The click goes the same way,
        // see _hitOnTop.
        _p.Begin(ImGui.GetForegroundDrawList());
        _hitOnTop = true;
        float unit = 200f * _ts;
        // the settings picture is the third in the row: this puts its own right edge on the corner
        Vector2 corner = _vpMax - new Vector2(16f, 16f) * _ts + new Vector2((1f - 0.7966f) * unit, 0f);
        Button("btn:on", GlyphSettings, corner, unit, BtnMagenta, "SPATIAL HUD ON", () => { Settings.Enabled = true; Settings.Save(); Log.Info("from its button: on"); }, null, false, 1f);
        Guard("interact", Interact);
    }

    private static readonly string[] ZoneKeys = { "tl", "tr", "bl", "br", "orb", "fly" };

    private string ZoneAt(Vector2 m)
    {
        if (m.X < _vpMin.X || m.Y < _vpMin.Y || m.X > _vpMax.X || m.Y > _vpMax.Y) return "";
        bool In(Vector2 a, string key, float x0, float y0, float x1, float y1)
        {
            float s = _ts * Settings.PanelScale(key);
            return m.X >= a.X + x0 * s && m.X <= a.X + x1 * s && m.Y >= a.Y + y0 * s && m.Y <= a.Y + y1 * s;
        }
        // First what each panel really covered last frame, bar and black together. Then the wider areas round each
        // anchor, which keep a group's names showing while the pointer is on words that reach past its black (the
        // crew's details). A panel that is minimized or closed has no area.
        foreach (string key in ZoneKeys)
            if (_frames.TryGetValue(key, out var f) && m.X >= f.Min.X - 4f && m.X <= f.Max.X + 4f && m.Y >= f.Min.Y - 4f && m.Y <= f.Max.Y + 4f) return key;
        if (Open("tl") && In(_aTL, "tl", -22, -28, 330, 20)) return "tl";
        if (Open("tr") && In(_aTR, "tr", -390, -28, 22, 120)) return "tr";
        if (Open("bl") && In(_aBL, "bl", -22, -110, _crew.Count > 0 ? 520 : 330, 22)) return "bl";       // (expanded, its frame above covers the rest)
        if (Open("br") && In(_aBR, "br", -380, Settings.StagesOpen ? -175 : -40, 22, 22)) return "br";       // up over the stage details
        if (Open("orb") && In(_aOrb, "orb", -8, -14, 144, 368)) return "orb";
        if (_flyHeight > 0f && In(_aFly, "fly", -8, -16, FlyWidth + 8f, _flyHeight + 22f)) return "fly";
        if (!Open("nav")) return "";
        Vector2 d = m - _c;
        if (d.Length() > _rs * 2.4f) return "";
        if (d.X < -_rs * 0.85f) return "left";
        if (d.X > _rs * 0.85f) return "right";
        if (d.Y < -_rs * 0.85f) return "top";
        if (d.Y > _rs * 0.85f) return "bottom";
        return "";
    }

    // ---------- the orbit panel ----------
    /// <summary>
    /// Two small dials for the orbit, one above the other (the owner's idea, 2026-11-27). The panel starts
    /// at the left edge, half way up, and is moved and scaled like the four groups (its key is "orb").
    ///
    /// <para>Inclination, above: the body seen from over its equator, looking along the line where the
    /// orbit crosses the equator going north. From there the equator is a level line and the orbit is a
    /// line through the middle, tilted by the inclination; past 90 degrees it leans the other way, which
    /// is a retrograde orbit. The craft is a dot that runs up and down the tilted line, dimmer while it is
    /// behind the body. Under it, the inclination in degrees.</para>
    ///
    /// <para>Shape, below: the orbit seen from above its own plane, the craft going round anticlockwise.
    /// The body is a green disc (the surface) with a cyan band round it (the atmosphere), the colours of
    /// the navball's backing. The orbit's line is red wherever it is inside the atmosphere or the ground.
    /// Small rings mark periapsis and apoapsis. The picture is held to the stars, not to the periapsis, so
    /// it only turns when the orbit itself changes. Under it, the period and the eccentricity; an orbit
    /// that does not close says ESCAPE.
    ///
    /// It is drawn to true scale: one length scale for the body, its atmosphere and the orbit, so an
    /// ellipse is an ellipse with the body at its focus, and an escape path is the open curve it is.
    /// Heights were stretched at first, to keep the layers apart in a low orbit. That bent every orbit
    /// into an egg and an escape into a bell, and the owner saw it at once ("it kind of looks like an egg
    /// shape to me", 2026-11-27). The price of true scale is that in a low orbit the body nearly fills
    /// the dial and the atmosphere and the orbit are thin lines close outside it; the red line still says
    /// when the orbit is inside the atmosphere, and the panel's scale button makes it all bigger.</para>
    ///
    /// <para>Everything is worked out from the craft's position and velocity about the body, in the body's
    /// own inertial axes, whose Z is its spin axis.</para>
    /// </summary>
    private void OrbitPanel()
    {
        if (!Shown("orb")) return;
        _ts = _ts0 * Settings.PanelScale("orb");
        Plate("orb");
        try { OrbitPanelBody(); }
        finally { PlateEnd(); _ts = _ts0; }
    }

    private void OrbitPanelBody()
    {
        if (_v.Parent is not { } body) return;
        ref readonly StateVectors sv = ref _v.Orbit.StateVectors;
        double3 pos = sv.PositionCci, vel = sv.VelocityCci;
        double dist = pos.Length(), mu = _v.Orbit.Mu, radius = body.MeanRadius;
        double3 h = double3.Cross(pos, vel);
        double hLen = h.Length();
        if (!(dist > 1.0) || !(hLen > 1e-3) || !(mu > 0.0) || !(radius > 1.0)) return;
        double3 hn = h / hLen, rn = pos / dist;
        float s = _ts, dial = 60f * s;
        bool names = Show("orb");

        // Two more paths for the dials, when they go round the same body: the target's, and the one the
        // planned burn leaves the craft on (the game works that one out itself, for the map's dashed line).
        (double3 P, double3 V)? tgt = null, after = null;
        try
        {
            if (_v.Target is { } target && ReferenceEquals(target.Parent, _v.Orbit.Parent)) tgt = (target.GetPositionCci(), target.GetVelocityCci());
            if (_v.BurnPlan.FindFirstExecutableBurn()?.GetPostBurnPatch()?.Orbit is { } post && ReferenceEquals(post.Parent, _v.Orbit.Parent))
                after = (post.StateVectors.PositionCci, post.StateVectors.VelocityCci);
        }
        catch (Exception e) { Log.ErrorOnce("orbit panel, other paths", e); }
        // the farthest a closed path gets from the body's centre; zero for one that does not close
        double Farthest((double3 P, double3 V) o)
        {
            double r0 = o.P.Length(), energy = o.V.LengthSquared() * 0.5 - mu / Math.Max(r0, 1.0);
            if (!(energy < 0.0)) return 0.0;
            double a = -mu / (2.0 * energy), h2 = double3.Cross(o.P, o.V).LengthSquared();
            return a * (1.0 + Math.Sqrt(Math.Max(0.0, 1.0 + 2.0 * energy * h2 / (mu * mu))));
        }

        // ----- inclination -----
        Vector2 c1 = _aOrb + new Vector2(64f, 64f) * s;
        double inc = Math.Acos(Math.Clamp(hn.Z, -1.0, 1.0));
        double3 node = new(-hn.Y, hn.X, 0.0);                       // where the orbit crosses the equator going north
        node = node.Length() > 1e-6 ? node.Normalized() : double3.UnitX;
        double3 east = double3.Cross(double3.UnitZ, node);          // to the right, seen from out along the node
        _p.Circle(c1, dial, Dim, 0.4f);
        _p.Disc(c1, dial * 0.3f, BackGround, 0.4f);
        _p.Circle(c1, dial * 0.3f, BackGround, 0.9f);
        _p.Line(c1 + new Vector2(0f, -dial * 0.3f), c1 + new Vector2(0f, -dial * 0.42f), Dim, 0.8f);    // the spin axis, north up
        _p.Line(c1 + new Vector2(0f, dial * 0.3f), c1 + new Vector2(0f, dial * 0.42f), Dim, 0.8f);
        _p.Line(c1 + new Vector2(-dial, 0f), c1 + new Vector2(dial, 0f), Dim, 0.7f);                    // the equator
        Vector2 tilt = new((float)Math.Cos(inc), -(float)Math.Sin(inc));
        _p.Line(c1 - tilt * dial, c1 + tilt * dial, Ink, 0.95f);
        // The target's own inclination as a second, thinner line, and under the dial how far apart the two
        // planes really are. The lines can lie on top of each other while the planes still differ (the same
        // tilt, crossing the equator at different places), so the number is the one to fly by.
        double apart = double.NaN;
        if (tgt is { } t1 && double3.Cross(t1.P, t1.V) is var ht && ht.Length() > 1e-3)
        {
            double3 htn = ht.Normalized();
            double incT = Math.Acos(Math.Clamp(htn.Z, -1.0, 1.0));
            Vector2 tiltT = new((float)Math.Cos(incT), -(float)Math.Sin(incT));
            _p.Line(c1 - tiltT * dial, c1 + tiltT * dial, Tgt, 0.75f);
            apart = Math.Acos(Math.Clamp(double3.Dot(hn, htn), -1.0, 1.0));
        }
        if (inc > 0.5 * DegD) _p.Arc(c1, dial * 0.64f, -(float)inc, 0f, Ink, 0.55f);
        Vector2 craft1 = c1 + new Vector2((float)double3.Dot(rn, east), -(float)rn.Z) * dial;
        bool behind = double3.Dot(rn, node) < 0.0;
        float dot = MathF.Max(1f, s * 0.9f);
        _p.Disc(craft1, 3.6f * dot, Pen.Shadow, behind ? 0.4f : 0.8f);
        _p.Disc(craft1, 2.6f * dot, Nose, behind ? 0.45f : 1f);
        if (double.IsNaN(apart)) _p.Text(c1 + new Vector2(0f, dial + 13f * s), (inc / DegD).ToString("F1", CultureInfo.InvariantCulture), Ink, 1f, 12f * s, 0.5f);
        else
        {
            _p.Text(c1 + new Vector2(-6f * s, dial + 13f * s), (inc / DegD).ToString("F1", CultureInfo.InvariantCulture), Ink, 1f, 12f * s, 1f);
            _p.Text(c1 + new Vector2(6f * s, dial + 13f * s), (apart / DegD).ToString("F1", CultureInfo.InvariantCulture), Tgt, 1f, 12f * s);
            if (names) _p.Text(c1 + new Vector2(6f * s, dial + 26f * s), "TO TARGET", Tgt, 0.9f, 8f * s);
        }
        if (names)
        {
            _p.Text(c1 + new Vector2(0f, -dial - 9f * s), "INCLINATION", Dim, 1f, 9.5f * s, 0.5f);
            _p.Text(c1 + new Vector2(dial + 3f * s, 0f), "EQ", Dim, 0.9f, 8.5f * s);
            _p.Text(c1 + new Vector2(0f, -dial * 0.42f - 7f * s), "N", Dim, 0.9f, 8.5f * s, 0.5f);
        }

        // ----- shape -----
        Vector2 c2 = c1 + new Vector2(0f, 2f * dial + 46f * s);
        double3 evec = double3.Cross(vel, h) / mu - rn;             // points at periapsis; its length is the eccentricity
        double ecc = evec.Length();
        double3 peri = ecc > 1e-6 ? evec / ecc : rn;
        double3 side = double3.Cross(hn, peri);                     // a quarter turn on from periapsis, the way the craft goes
        double semiLatus = hLen * hLen / mu;
        bool closed = ecc < 0.999;
        double rPeri = semiLatus / (1.0 + ecc), rApo = closed ? semiLatus / (1.0 - ecc) : double.PositiveInfinity;
        double top = body.GetPhysicalAtmosphere()?.Height ?? 0.0, air = radius + top;
        // What is framed: the whole orbit, and the whole body with its atmosphere. Along the line through
        // periapsis and apoapsis that runs from the farther of apoapsis and the atmosphere on one side to
        // the farther of periapsis and the atmosphere on the other, and the middle of that stretch goes on
        // the dial's middle. For an orbit clear of the atmosphere that is the ellipse's own centre, with
        // the body off to one side at its focus. An open path is framed round the body, out to four
        // periapsis radii or to the craft if it is farther.
        double lo, hi, across;
        if (closed)
        {
            lo = -Math.Max(rApo, air);
            hi = Math.Max(rPeri, air);
            across = Math.Max(Math.Sqrt(rApo * rPeri), air);        // an ellipse's half width is sqrt(apoapsis x periapsis)
        }
        else
        {
            hi = Math.Max(Math.Max(rPeri * 4.0, dist * 1.1), air * 1.5);
            lo = -hi;
            across = hi;
        }
        double reach = Math.Max((hi - lo) * 0.5, across);
        double3 centre = peri * ((lo + hi) * 0.5);                  // the place, from the body's centre, that sits on the dial's middle
        // With another path to show, the frame goes round the body and out to the farthest of them, but no
        // more than eight times what this craft's own orbit needs: a target as far off as a moon would
        // otherwise shrink the craft's orbit to a dot, and is left to run off the dial instead.
        double others = Math.Max(tgt is { } t2 ? Farthest(t2) : 0.0, after is { } a2 ? Farthest(a2) : 0.0);
        if (others > 0.0 || tgt is not null || after is not null)
        {
            double own = closed ? Math.Max(rApo, air) : hi;
            reach = Math.Min(Math.Max(own, others), own * 8.0);
            centre = double3.Zero;
        }
        float k = (float)(dial * 0.94 / reach);
        // which way is right on the picture: one direction fixed among the stars, laid into the orbit's plane
        double3 right = double3.UnitX - hn * double3.Dot(double3.UnitX, hn);
        if (right.Length() < 0.05) right = double3.UnitY - hn * double3.Dot(double3.UnitY, hn);
        right = right.Normalized();
        double3 up = double3.Cross(hn, right);
        Vector2 At(double3 place) => c2 + new Vector2((float)double3.Dot(place - centre, right), -(float)double3.Dot(place - centre, up)) * k;
        bool OnDial(Vector2 q) => Vector2.Distance(q, c2) <= dial * 1.02f;

        Vector2 cb = At(double3.Zero);
        float rGround = (float)radius * k, rAir = (float)air * k;
        _p.Disc(cb, rGround, BackGround, 0.55f);
        // the atmosphere at its true thickness, but never thinner than a line, or it would vanish in a low orbit
        if (top > 1.0)
        {
            float w = MathF.Max(rAir - rGround, 1.2f * dot);
            _p.Circle(cb, rGround + w * 0.5f, BackSky, 0.85f, w);
        }
        else _p.Circle(cb, rGround, BackGround, 0.95f);

        // Day and night. The sun's direction from the body, in the body's own axes; none if the body is the
        // star. The night side is shaded on the body as it looks from above the orbit: the dark edge of a
        // ball seen from the side is half an ellipse, as thin as the sun is far from the line of sight.
        double3 sun = double3.Zero;
        try
        {
            if (body is not StellarBody)
            {
                double3 bodyEcl = body.GetPositionEcl();
                if (Universe.NearestStar(bodyEcl) is { } star) sun = (star.GetPositionEcl() - bodyEcl).NormalizeOrZero().Transform(body.GetCce2Cci());
            }
        }
        catch (Exception e) { Log.ErrorOnce("orbit panel, sun", e); }
        bool haveSun = sun.Length() > 0.5;
        // in the body's shadow: on the far side from the sun, and within the body's radius of the line through it
        bool InShadow(double3 place)
        {
            if (!haveSun) return false;
            double along = double3.Dot(place, sun);
            return along < 0.0 && (place - sun * along).Length() < radius;
        }
        if (haveSun && rGround > 3f)
        {
            float tiltSun = (float)double3.Dot(sun, hn);             // 1: the sun is straight over the dial; -1: straight behind it
            Vector2 flat = new((float)double3.Dot(sun, right), -(float)double3.Dot(sun, up));
            if (flat.Length() < 1e-3f) { if (tiltSun < 0f) _p.Disc(cb, rGround, Pen.Shadow, 0.62f); }
            else
            {
                Vector2 toSun = Vector2.Normalize(flat), along = new(-toSun.Y, toSun.X);
                const int M = 20;
                Span<Vector2> night = stackalloc Vector2[2 * M];
                int n = 0;
                for (int i = 0; i <= M; i++)                          // the edge of the disc on the side away from the sun
                {
                    float f = MathF.PI * i / M;
                    night[n++] = cb + (toSun * -MathF.Sin(f) + along * MathF.Cos(f)) * rGround;
                }
                for (int i = M - 1; i >= 1; i--)                      // and back along the line between day and night
                {
                    float f = MathF.PI * i / M;
                    night[n++] = cb + (toSun * (-tiltSun * MathF.Sin(f)) + along * MathF.Cos(f)) * rGround;
                }
                _p.Fill(night[..n], Pen.Shadow, 0.62f);
            }
        }
        // the orbit, a short straight piece at a time; an open one stops at the dial's edge
        const int N = 144;
        double span = closed ? Math.PI : Math.Min(Math.Acos(Math.Clamp(-1.0 / Math.Max(ecc, 1.0001), -1.0, 1.0)) - 0.02, Math.PI);
        Vector2 prev = default;
        double prevR = 0.0;
        bool havePrev = false;
        for (int i = 0; i <= N; i++)
        {
            double ta = -span + 2.0 * span * i / N, denom = 1.0 + ecc * Math.Cos(ta);
            if (!(denom > 1e-6)) { havePrev = false; continue; }
            double r = semiLatus / denom;
            double3 place = (peri * Math.Cos(ta) + side * Math.Sin(ta)) * r;
            Vector2 q = At(place);
            if (!closed && !OnDial(q)) { havePrev = false; continue; }
            if (havePrev)
            {
                bool low = (r + prevR) * 0.5 < air;
                // the stretch in the body's shadow is drawn faint
                _p.Line(prev, q, low ? Warn : Ink, (low ? 1f : 0.9f) * (InShadow(place) ? 0.38f : 1f));
            }
            prev = q; prevR = r; havePrev = true;
        }
        // Another path round the same body, laid on this dial as seen from above this craft's own orbit.
        void Other((double3 P, double3 V) o, Rgb col, bool dashed, string name)
        {
            double3 h2 = double3.Cross(o.P, o.V);
            double h2Len = h2.Length(), r0 = o.P.Length();
            if (!(h2Len > 1e-3) || !(r0 > 1.0)) return;
            double3 e2 = double3.Cross(o.V, h2) / mu - o.P / r0;
            double ecc2 = e2.Length(), p2 = h2Len * h2Len / mu;
            double3 peri2 = ecc2 > 1e-6 ? e2 / ecc2 : o.P / r0, side2 = double3.Cross(h2 / h2Len, peri2);
            double span2 = ecc2 < 0.999 ? Math.PI : Math.Min(Math.Acos(Math.Clamp(-1.0 / Math.Max(ecc2, 1.0001), -1.0, 1.0)) - 0.02, Math.PI);
            const int Steps = 96;
            Vector2 a = default;
            bool have = false;
            for (int i = 0; i <= Steps; i++)
            {
                double ta = -span2 + 2.0 * span2 * i / Steps, den = 1.0 + ecc2 * Math.Cos(ta);
                if (!(den > 1e-6)) { have = false; continue; }
                Vector2 q = At((peri2 * Math.Cos(ta) + side2 * Math.Sin(ta)) * (p2 / den));
                if (!OnDial(q)) { have = false; continue; }
                if (have && (!dashed || i % 2 == 0)) _p.Line(a, q, col, 0.9f);
                a = q; have = true;
            }
            if (name.Length == 0) return;
            Vector2 now = At(o.P);
            if (!OnDial(now)) return;
            _p.Disc(now, 3.4f * dot, Pen.Shadow, 0.8f);
            _p.Disc(now, 2.4f * dot, col, 1f);
            if (names) _p.Text(now + new Vector2(0f, -9f * s), name, col, 1f, 8.5f * s, 0.5f);
        }
        if (tgt is { } t3) Other(t3, Tgt, false, "TGT");
        if (after is { } a3) Other(a3, Mnv, true, "");

        void Apsis(double3 dir, double r, string name)
        {
            Vector2 q = At(dir * r);
            if (!closed && !OnDial(q)) return;
            _p.Circle(q, 3.2f * dot, r < air ? Warn : Ink, 0.9f);
            if (names) _p.Text(q + (q - cb) * (9f * s / MathF.Max(1f, (q - cb).Length())), name, Dim, 1f, 8.5f * s, 0.5f);
        }
        Apsis(peri, rPeri, "PE");
        if (closed) Apsis(-peri, rApo, "AP");

        // ----- where along the orbit, and when: Kepler's equation -----
        double ta0 = Math.Atan2(double3.Dot(rn, side), double3.Dot(rn, peri));
        bool kepler = Math.Abs(ecc - 1.0) > 1e-3;                   // the parabola's own formula is not worth carrying
        double sma = kepler ? semiLatus / (1.0 - ecc * ecc) : 0.0, rate = kepler ? Math.Sqrt(mu / Math.Abs(sma * sma * sma)) : 0.0;
        double3 Place(double ta) => (peri * Math.Cos(ta) + side * Math.Sin(ta)) * (semiLatus / (1.0 + ecc * Math.Cos(ta)));
        Vector2 Out(Vector2 q) { Vector2 o = q - cb; return o.Length() > 0.5f ? Vector2.Normalize(o) : new Vector2(1f, 0f); }

        // The equator crossings, going north (AN) and going south (DN): where a burn changes the inclination
        // for the least fuel. A short tick across the orbit, in the colour of the normal markers.
        if (inc > 0.05 * DegD && inc < Math.PI - 0.05 * DegD)
            foreach (var (dir, name) in new[] { (node, "AN"), (-node, "DN") })
            {
                double ta = Math.Atan2(double3.Dot(dir, side), double3.Dot(dir, peri));
                if (!(1.0 + ecc * Math.Cos(ta) > 1e-6)) continue;       // an open path never gets round to it
                Vector2 q = At(Place(ta));
                if (!closed && !OnDial(q)) continue;
                Vector2 o = Out(q);
                _p.Line(q - o * 4.5f * dot, q + o * 4.5f * dot, Nml, 1f, 1.6f * dot);
                if (names) _p.Text(q + o * 12f * s, name, Nml, 1f, 8.5f * s, 0.5f);
            }

        // The next ten minutes of travel: a brighter, thicker stretch of the orbit ahead of the craft.
        if (kepler)
        {
            const double Ahead = 600.0;
            double sweep = TrueFromMean(MeanFromTrue(ta0, ecc) + rate * Ahead, ecc) - ta0;
            if (closed)
            {
                if (sweep < 0.0) sweep += 2.0 * Math.PI;
                if (rate * Ahead >= 2.0 * Math.PI) sweep = 2.0 * Math.PI;     // an orbit shorter than ten minutes
            }
            if (sweep > 0.0)
            {
                Vector2 a = At(Place(ta0));
                bool shown = true;
                for (int i = 1; i <= 24; i++)
                {
                    Vector2 b = At(Place(ta0 + sweep * i / 24));
                    shown = closed || OnDial(b);
                    if (shown) _p.Line(a, b, Nose, 1f, 2f * dot);
                    a = b;
                }
                if (names && shown) _p.Text(a + Out(a) * 12f * s, "10 MIN", Nose, 1f, 8.5f * s, 0.5f);
            }
        }

        // The way down: where the path next meets the top of the atmosphere, or the ground of a body with
        // none, and how long until then. Shown only from above that level. Drag and hills are not reckoned
        // with: inside an atmosphere the path is no longer this ellipse, so nothing is claimed there.
        string? fall = null;
        if (kepler && ecc > 1e-6)
        {
            double level = top > 1.0 ? air : radius;
            double c = (semiLatus / level - 1.0) / ecc;
            if (rPeri < level && dist > level && Math.Abs(c) <= 1.0)
            {
                double taDown = -Math.Acos(c);                          // on the way in, so before periapsis
                double wait = (MeanFromTrue(taDown, ecc) - MeanFromTrue(ta0, ecc)) / rate;
                if (closed && wait < 0.0) wait += 2.0 * Math.PI / rate;
                if (wait >= 0.0)
                {
                    Vector2 q = At(Place(taDown));
                    if (closed || OnDial(q))
                    {
                        float x = 3.6f * dot;
                        _p.Line(q + new Vector2(-x, -x), q + new Vector2(x, x), Warn, 1f, 1.6f * dot);
                        _p.Line(q + new Vector2(-x, x), q + new Vector2(x, -x), Warn, 1f, 1.6f * dot);
                    }
                    fall = (top > 1.0 ? "ENTRY " : "IMPACT ") + Dur(wait);
                }
            }
        }
        if (fall is not null) _p.Text(c2 + new Vector2(0f, dial + 45f * s), fall, Warn, 1f, 10.5f * s, 0.5f);

        // where on this orbit the planned burn starts: a small diamond in the burn's colour
        if (kepler && _v.FlightComputer.Burn is { } planned && !planned.IgnitionTime.IsEndOfTime())
        {
            double wait = (planned.IgnitionTime - Universe.GetElapsedTime()).Seconds();
            if (wait > 0.0 && (closed || wait < 1e7))
            {
                Vector2 q = At(Place(TrueFromMean(MeanFromTrue(ta0, ecc) + rate * wait, ecc)));
                if (closed || OnDial(q))
                {
                    float x = 4.2f * dot;
                    _p.Line(q + new Vector2(0f, -x), q + new Vector2(x, 0f), Mnv, 1f, 1.5f * dot);
                    _p.Line(q + new Vector2(x, 0f), q + new Vector2(0f, x), Mnv, 1f, 1.5f * dot);
                    _p.Line(q + new Vector2(0f, x), q + new Vector2(-x, 0f), Mnv, 1f, 1.5f * dot);
                    _p.Line(q + new Vector2(-x, 0f), q + new Vector2(0f, -x), Mnv, 1f, 1.5f * dot);
                    if (names) _p.Text(q + Out(q) * 13f * s, "BURN", Mnv, 1f, 8.5f * s, 0.5f);
                }
            }
        }
        // how long each time round is spent in the body's shadow, counted at equal steps of time
        if (names && haveSun && closed && kepler)
        {
            const int K = 120;
            int dark = 0;
            for (int i = 0; i < K; i++)
                if (InShadow(Place(TrueFromMean(2.0 * Math.PI * (i + 0.5) / K - Math.PI, ecc)))) dark++;
            string shade = dark == 0 ? "NO SHADOW" : "SHADOW " + Dur(2.0 * Math.PI / rate * dark / K);
            _p.Text(c2 + new Vector2(0f, dial + (fall is null ? 45f : 61f) * s), shade, Dim, 1f, 9.5f * s, 0.5f);
        }

        Vector2 craft2 = At(pos);
        _p.Disc(craft2, 3.6f * dot, Pen.Shadow, 0.8f);
        _p.Disc(craft2, 2.6f * dot, Nose, 1f);
        string line1 = closed ? Dur(2.0 * Math.PI * Math.Sqrt(Math.Pow(semiLatus / (1.0 - ecc * ecc), 3.0) / mu)) : "ESCAPE";
        _p.Text(c2 + new Vector2(0f, dial + 13f * s), line1, Ink, 1f, 12f * s, 0.5f);
        _p.Text(c2 + new Vector2(0f, dial + 29f * s), "e " + ecc.ToString(ecc < 0.1 ? "F4" : "F3", CultureInfo.InvariantCulture), Dim, 1f, 10.5f * s, 0.5f);
        if (names) _p.Text(c2 + new Vector2(0f, -dial - 13f * s), "ORBIT", Dim, 1f, 9.5f * s, 0.5f);
    }

    /// <summary>
    /// Kepler's equation: from the angle past periapsis (true anomaly) to the mean anomaly, which is the
    /// time since periapsis times the mean motion. For a closed orbit (e below 1) and an open one (e above 1).
    /// </summary>
    private static double MeanFromTrue(double ta, double e)
    {
        if (e < 1.0)
        {
            double ea = 2.0 * Math.Atan2(Math.Sqrt(1.0 - e) * Math.Sin(ta * 0.5), Math.Sqrt(1.0 + e) * Math.Cos(ta * 0.5));
            return ea - e * Math.Sin(ea);
        }
        double x = Math.Clamp(Math.Sqrt((e - 1.0) / (e + 1.0)) * Math.Tan(ta * 0.5), -0.999999999, 0.999999999);
        double f = 2.0 * Math.Atanh(x);
        return e * Math.Sinh(f) - f;
    }

    /// <summary>The other way: from the mean anomaly back to the angle past periapsis, by Newton's method. A closed orbit's answer is between minus pi and pi.</summary>
    private static double TrueFromMean(double m, double e)
    {
        if (e < 1.0)
        {
            m = Math.IEEERemainder(m, 2.0 * Math.PI);
            double ea = e > 0.8 ? (m < 0.0 ? -Math.PI : Math.PI) : m;
            for (int i = 0; i < 40; i++)
            {
                double d = (ea - e * Math.Sin(ea) - m) / (1.0 - e * Math.Cos(ea));
                ea -= d;
                if (Math.Abs(d) < 1e-12) break;
            }
            return 2.0 * Math.Atan2(Math.Sqrt(1.0 + e) * Math.Sin(ea * 0.5), Math.Sqrt(1.0 - e) * Math.Cos(ea * 0.5));
        }
        double f = Math.Asinh(m / e);
        for (int i = 0; i < 40; i++)
        {
            double d = (e * Math.Sinh(f) - f - m) / (e * Math.Cosh(f) - 1.0);
            f -= d;
            if (Math.Abs(d) < 1e-12) break;
        }
        return 2.0 * Math.Atan(Math.Sqrt((e + 1.0) / (e - 1.0)) * Math.Tanh(f * 0.5));
    }

    // ---------- the disc behind the navball when it is off the craft ----------
    // The owner's colours (2026-11-27): the ground green, the sky cyan "that turns to black". The black went on 2026-12-05.
    private static readonly Rgb BackGround = new(0x3a, 0xa3, 0x55), BackSky = new(0x3c, 0xc8, 0xe6),
        BackSpace = new(0x04, 0x06, 0x0a);         // only the top strip's height tape still fades to it (HudGlance.cs)

    /// <summary>
    /// The backing of the navball panel, coloured like a classic navball. The sky is cyan at the ground and
    /// fades out by the top of the atmosphere (nothing at all round a body with none). It faded to black until
    /// 2026-12-05, when Rhen asked: "can you remove the black background from anywhere it exists on the
    /// navball?" So there is no dark disc any more, in space or where the craft has no body. The ground is
    /// green, and it is the body itself as the craft sees it: the part of the ball within the body's
    /// apparent radius of straight down, asin(R / distance). On the ground that is half the ball, with its
    /// edge on the horizon; the higher the craft, the smaller the green patch, as the owner asked ("the
    /// ground gets smaller as it gets further away from the body it's orbiting"). How solid both are is the
    /// backing setting, as before.
    ///
    /// <para>The ball is drawn as seen from far off, so a point at view coordinates (x, y) on its near side
    /// has z = sqrt(1 - x^2 - y^2) towards the viewer. With the down direction turned so its on-screen part
    /// lies along one axis (a), the green region on each chord across that axis (b) is one stretch of a:
    /// writing a = A sin(t) with A the chord's half length, the test "within the cap" is
    /// sin(t + tilt) >= cos(cap) / A, where tilt is how far down points towards the viewer. The two ends of
    /// each stretch, taken over all chords, are the region's outline. It is a crescent when the body is
    /// mostly behind the ball, so it is filled as one shape that need not be convex.</para>
    /// </summary>
    /// <remarks>
    /// Not called since 2026-12-06: Rhen asked for a thin belt for the sky and one for the ground "instead of covering
    /// the entire sphere" (<see cref="Belts"/>). Kept, as the green patch the size of the body was his own idea and
    /// the way it is worked out took some finding.
    /// </remarks>
    private void Backing()
    {
        float alpha = Settings.NavBacking, rr = _rs * 1.02f;
        if (alpha <= 0.01f) return;
        if (_v.Parent is not { } body) return;
        double3 pos = _v.Orbit.StateVectors.PositionCci;
        double dist = pos.Length(), radius = body.MeanRadius;
        if (!(dist > 1.0) || !(radius > 1.0)) return;

        double top = body.GetPhysicalAtmosphere()?.Height ?? 0.0;
        double thin = top > 1.0 ? Math.Clamp((dist - radius) / top, 0.0, 1.0) : 1.0;
        thin = thin * thin * (3.0 - 2.0 * thin);
        if (thin < 0.99) _p.Disc(_c, rr, BackSky, alpha * (float)(1.0 - thin));

        double3 down = (-pos / dist).Transform(body.GetCci2Cce());
        double sinCap = Math.Clamp(radius / dist, 0.0, 1.0), cosCap = Math.Sqrt(1.0 - sinCap * sinCap);
        double dx = double3.Dot(down, _r), dy = double3.Dot(down, _u), dz = -double3.Dot(down, _f);   // dz: towards the viewer
        double s = Math.Sqrt(dx * dx + dy * dy);
        double nx = s > 1e-9 ? dx / s : 1.0, ny = s > 1e-9 ? dy / s : 0.0;
        double tilt = Math.Atan2(dz, s), cosTilt = Math.Cos(tilt);
        // the widest chord that still holds any green
        double reach = tilt >= 0.0 ? sinCap : cosCap < cosTilt ? Math.Sqrt(1.0 - cosCap * cosCap / (cosTilt * cosTilt)) : 0.0;
        if (reach < 1e-4) return;

        const int N = 48;
        Span<Vector2> near = stackalloc Vector2[N + 1], far = stackalloc Vector2[N + 1];
        const double Half = Math.PI / 2.0;
        for (int i = 0; i <= N; i++)
        {
            // chords closer together towards the two tips, where the outline turns fastest
            double b = reach * Math.Sin(-Half + Math.PI * i / N);
            double a2 = Math.Max(0.0, 1.0 - b * b), bigA = Math.Sqrt(a2);
            double q = bigA > 1e-9 ? Math.Clamp(cosCap / bigA, 0.0, 1.0) : 1.0, t0 = Math.Asin(q);
            double lo = Math.Clamp(t0 - tilt, -Half, Half), hi = Math.Clamp(Math.PI - t0 - tilt, -Half, Half);
            if (hi < lo) hi = lo;
            double a0 = bigA * Math.Sin(lo), a1 = bigA * Math.Sin(hi);
            Vector2 At(double a) => _c + (_sR * (float)(nx * a - ny * b) + _sU * (float)(ny * a + nx * b)) * rr;
            near[i] = At(a0);
            far[i] = At(a1);
        }
        // one outline: out along the near ends, back along the far ends; the two tips are single points
        Span<Vector2> outline = stackalloc Vector2[2 * N];
        int n = 0;
        for (int i = 0; i <= N; i++) outline[n++] = near[i];
        for (int i = N - 1; i >= 1; i--) outline[n++] = far[i];
        _p.Fill(outline[..n], BackGround, alpha);
    }

    // ---------- sphere projection ----------
    /// <summary>A world direction (ecliptic axes, unit length) to its place on the sphere. Depth above zero is the far side.</summary>
    private Vector2 Pt(double3 dir, out float depth, float k = 1f)
    {
        depth = (float)double3.Dot(dir, _f);
        return _c + (_sR * (float)double3.Dot(dir, _r) + _sU * (float)double3.Dot(dir, _u)) * (_rs * k);
    }

    private static float Fade(float depth, float floor)
    {
        float x = Math.Clamp(depth / 0.5f, 0f, 1f);
        x = x * x * (3f - 2f * x);
        return 1f - (1f - floor) * x;
    }

    private void Seg(double3 a, double3 b, Rgb col, float alpha, float floor = 0.2f, float width = 0f)
    {
        Vector2 pa = Pt(a, out float da), pb = Pt(b, out float db);
        if (Hidden((pa + pb) * 0.5f, (da + db) * 0.5f)) return;
        _p.Line(pa, pb, col, alpha * Fade((da + db) * 0.5f, floor), width);
    }

    /// <summary>A direction given in the navball's frame: heading clockwise from the frame's forward axis, elevation above its horizon.</summary>
    private double3 Nav(double headingDeg, double elevationDeg)
    {
        double h = headingDeg * DegD, e = elevationDeg * DegD;
        // every navball frame is laid out like a craft's body: X forward, Y right, Z down
        return new double3(Math.Cos(e) * Math.Cos(h), Math.Cos(e) * Math.Sin(h), -Math.Sin(e)).Transform(_nb2Cce);
    }

    private static double3 Slerp(double3 a, double3 b, double angle, double t)
    {
        double s = Math.Sin(angle);
        return s < 1e-6 ? a : a * (Math.Sin((1.0 - t) * angle) / s) + b * (Math.Sin(t * angle) / s);
    }

    // =====================================================================================================
    private void Navball()
    {
        ref readonly NavBallData nb = ref _v.NavBallData;
        ref readonly NavBallMarkerData md = ref _v.NavBallMarkerData;
        bool surface = nb.Frame == VehicleReferenceFrame.EnuBody;

        // the horizon, with a tick every ten degrees
        for (int a = 0; a < 360; a += 4) Seg(Nav(a, 0), Nav(a + 4, 0), Ink, 0.85f);
        for (int a = 0; a < 360; a += 10) { double k = a % 30 == 0 ? 2.6 : 1.2; Seg(Nav(a, -k), Nav(a, k), Ink, 0.8f); }
        // compass letters only mean something against the ground
        if (surface)
            foreach (var (h, s) in new[] { (270, "N"), (0, "E"), (90, "S"), (180, "W") })
            {
                Vector2 q = Pt(Nav(h, 7), out float d);
                if (!Hidden(q, d)) _p.Text(q, s, Ink, Fade(d, 0.25f), 12f * _ts, 0.5f);
            }
        else if (Settings.NamesShown || ForceNames)
            for (int a = 0; a < 360; a += 30)
            {
                Vector2 q = Pt(Nav(a, 7), out float d);
                if (!Hidden(q, d)) _p.Text(q, a.ToString("000", CultureInfo.InvariantCulture), Dim, Fade(d, 0.25f), 9.5f * _ts, 0.5f);
            }

        // No lattice of dots and crosses over the sphere since 2026-12-06 (Rhen: "lets remove the white dots/crosses
        // that cover the entire sphere surface"). The sky and the ground are two thin belts along the horizon (Belts).

        _bank = double.NaN;
        if (Settings.Plane)
        {
            // Airplane mode. Where the nose is in the navball's frame (heading from its forward axis, pitch
            // above its horizon), then a pitch ladder beside it: a rung every ten degrees, split in the
            // middle to leave the nose's own mark clear, with a short foot at each end towards the horizon.
            double3 nf = double3.UnitX.Transform(_helm2Cce).Normalized().Transform(_nb2Cce.Inverse());
            double hd = Math.Atan2(nf.Y, nf.X) / DegD, el = Math.Asin(Math.Clamp(-nf.Z, -1.0, 1.0)) / DegD;
            for (int rung = -80; rung <= 80; rung += 10)
            {
                if (rung == 0 || Math.Abs(rung - el) > 36.0) continue;
                double wide = 1.0 / Math.Cos(rung * DegD), outer = 7.5 * wide, inner = 2.6 * wide, foot = Math.Sign(rung) * 1.6;
                Rgb col = rung > 0 ? Sky : Ground;
                Seg(Nav(hd - outer, rung), Nav(hd - inner, rung), col, 0.95f, 0.2f, 1.3f);
                Seg(Nav(hd + inner, rung), Nav(hd + outer, rung), col, 0.95f, 0.2f, 1.3f);
                Seg(Nav(hd - outer, rung), Nav(hd - outer, rung - foot), col, 0.95f, 0.2f, 1.3f);
                Seg(Nav(hd + outer, rung), Nav(hd + outer, rung - foot), col, 0.95f, 0.2f, 1.3f);
                Vector2 q = Pt(Nav(hd + outer + 3.2 * wide, rung), out float d);
                if (!Hidden(q, d)) _p.Text(q, Math.Abs(rung).ToString(CultureInfo.InvariantCulture), col, Fade(d, 0.25f), 9.5f * _ts, 0.5f);
            }
            // the compass between the four letters, in tens of degrees as on a runway
            if (surface)
                for (int a = 0; a < 360; a += 30)
                {
                    int bearing = (a + 90) % 360;
                    if (bearing % 90 == 0) continue;
                    Vector2 q = Pt(Nav(a, 7), out float d);
                    if (!Hidden(q, d)) _p.Text(q, (bearing / 10).ToString("00", CultureInfo.InvariantCulture), Dim, Fade(d, 0.25f), 10f * _ts, 0.5f);
                }
            // Bank: how far the right wing is below level, from the craft's own axes against straight down.
            if (_v.Parent is { } ground)
            {
                double3 down = (-_v.Orbit.StateVectors.PositionCci).Transform(ground.GetCci2Cce());
                if (down.Length() > 1.0)
                {
                    down = down.Normalized();
                    _bank = Math.Atan2(double3.Dot(double3.UnitY.Transform(_helm2Cce), down), double3.Dot(double3.UnitZ.Transform(_helm2Cce), down)) / DegD;
                    // Off the craft the ball is seen along the nose with the craft's top up, so it can carry the
                    // classic scale: marks fixed at the top, and a pointer that stays under the sky.
                    if (!_attached && Math.Abs(el) < 80.0)
                    {
                        foreach (int tick in new[] { -60, -45, -30, -20, -10, 0, 10, 20, 30, 45, 60 })
                        {
                            float at = (-90f + tick) * Deg;
                            _p.Line(OnRim(at, _rs * 0.955f), OnRim(at, _rs * (tick % 30 == 0 ? 0.885f : 0.915f)), Ink, 0.85f);
                        }
                        float sky = (-90f - (float)_bank) * Deg;
                        Vector2 tip = OnRim(sky, _rs * 0.875f);
                        _p.Triangle(tip, OnRim(sky - 2.6f * Deg, _rs * 0.815f), OnRim(sky + 2.6f * Deg, _rs * 0.815f), Nose, 1f, true);
                    }
                }
            }
        }

        // straight down: a dashed line. It carried the altitude at its end until 2026-12-05, when Rhen had the speed
        // and the height taken off the navball ("lets just leave it to the top bar to display that", HudGlance.cs).
        if (_v.Parent is { } parent)
        {
            double3 down = (-_v.Orbit.StateVectors.PositionCci).Transform(parent.GetCci2Cce());
            if (down.Length() > 1.0)
            {
                down = down.Normalized();
                Vector2 q = Pt(down, out float d);
                DashOut(_c, q, Ink, 0.7f * Fade(d, 0.35f), 2f, 4f, d > 0f);
            }
        }

        // What ProcAeroParts' heading hold is asked for (its HEADING mode): a diamond at the heading and climb wanted.
        // The hold's keys turn those two numbers and not the craft, and nothing on the ball moved with them (Rhen,
        // 2026-12-04: "for heading the pitch adjustment isn't intuitive as to what it's doing"). Now the keys move the
        // diamond and the craft's path, the flight path mark, follows it there.
        if (surface && HoldWanted(out double wantHeading, out double wantClimb))
        {
            // Drawn at full strength wherever it is on the ball, over the craft too, in a colour nothing else on
            // the ball has, and with its numbers always beside it. The first mark was an 8 px outline in the
            // markers' yellow that faded to 15% on the ball's far side and hid behind the craft. In a chase view
            // the far side is where the nose points, so the mark was there and could not be seen (Rhen,
            // 2026-12-04: "can you add a navball indicator with where the heading is supposed to be?").
            Vector2 q = Pt(Nav(wantHeading - 90.0, wantClimb), out _);      // the ball's forward axis is east: north is 270
            float k = 13f * _ts;
            Span<Vector2> diamond = stackalloc Vector2[] { q + new Vector2(0f, -k), q + new Vector2(k, 0f), q + new Vector2(0f, k), q + new Vector2(-k, 0f), q + new Vector2(0f, -k) };
            _p.Fill(diamond[..4], HoldPink, 0.28f);
            _p.Poly(diamond, HoldPink, 1f, 2.5f);
            _p.Line(q + new Vector2(k, 0f), q + new Vector2(2.1f * k, 0f), HoldPink, 1f, 2.5f);
            _p.Line(q + new Vector2(-k, 0f), q + new Vector2(-2.1f * k, 0f), HoldPink, 1f, 2.5f);
            _p.Disc(q, 2.2f * _ts, HoldPink, 1f);
            _late.Add((q + new Vector2(0f, k + 12f * _ts), 1f, 0.5f, new[]
            {
                ("HOLD", HoldPink, 10f),
                (string.Create(CultureInfo.InvariantCulture, $"{wantHeading:000}  CLIMB {wantClimb:+0;-0;0}"), HoldPink, 12f),
            }));
        }

        // the markers. A click on one asks the autopilot to hold it, exactly as the stock button would.
        double3 H(double3 helm) => helm.Transform(_helm2Cce).Normalized();
        bool dock = nb.Frame == VehicleReferenceFrame.Dock;
        if (md.VelocityValid)
        {
            Enum? fwd = surface ? FlightComputerAttitudeTrackTarget.Forward : dock ? null : FlightComputerAttitudeTrackTarget.Prograde;
            Enum? back = surface ? FlightComputerAttitudeTrackTarget.Backward : dock ? FlightComputerAttitudeTrackTarget.Antivel : FlightComputerAttitudeTrackTarget.Retrograde;
            _marks.Add(new Mark("pro", H(md.VelocityDirHelm), Pro, surface ? "FWD" : dock ? "REL VEL" : "PROGDE", fwd, dock ? Speed(nb.Speed) : null, null));
            _marks.Add(new Mark("ret", H(-md.VelocityDirHelm), Pro, surface ? "BACK" : dock ? "ANTIVEL" : "RETRO", back, null, null));
        }
        if (md.NormalValid)
        {
            _marks.Add(new Mark("nml", H(md.NormalDirHelm), Nml, "NORMAL", FlightComputerAttitudeTrackTarget.Normal, null, null));
            _marks.Add(new Mark("anml", H(-md.NormalDirHelm), Nml, "ANTINML", FlightComputerAttitudeTrackTarget.AntiNormal, null, null));
        }
        if (md.RadialValid)
        {
            _marks.Add(new Mark("rout", H(md.RadialOutDirHelm), Rad, "OUT", FlightComputerAttitudeTrackTarget.Outward, null, null));
            _marks.Add(new Mark("rin", H(-md.RadialOutDirHelm), Rad, "IN", FlightComputerAttitudeTrackTarget.Inward, null, null));
        }
        if (md.TargetValid && _v.Target is { } target)
        {
            double range = (target.GetPositionEcl() - _v.GetPositionEcl()).Length(), closing = (target.GetVelocityEcl() - _v.GetVelocityEcl()).Length();
            _marks.Add(new Mark("tgt", H(md.TargetDirHelm), Tgt, "TOWARD", FlightComputerAttitudeTrackTarget.Toward, Dist(range), Speed(closing)));
        }
        if (md.BurnValid && _v.FlightComputer.Burn is { } burn)
            _marks.Add(new Mark("mnv", H(md.BurnDirHelm), Mnv, "BURN", FlightComputerAttitudeTrackTarget.PositiveDv,
                Speed(burn.DeltaVToGoCci.Length()), burn.BurnDuration > 0f ? Dur(burn.BurnDuration) + " burn" : null));

        double3 nose = double3.UnitX.Transform(_helm2Cce).Normalized();
        if (Settings.Plane)
        {
            // The orbit's markers mean nothing to a wing. What stays is where the craft is really going, which
            // against the ground is the flight path, with the angle between it and the nose; and the target.
            _marks.RemoveAll(m => m.Kind is not ("pro" or "tgt"));
            int path = _marks.FindIndex(m => m.Kind == "pro");
            if (path >= 0)
            {
                double aoa = Math.Acos(Math.Clamp(double3.Dot(_marks[path].Dir.Normalized(), nose), -1.0, 1.0)) / DegD;
                // (no speed under it: the speed is on the glance strip)
                _marks[path] = _marks[path] with { Name = "FLIGHT PATH", L1 = null, L2 = "AOA " + aoa.ToString("F1", CultureInfo.InvariantCulture) };
            }
        }
        Mark? held = null;
        foreach (Mark m in _marks)
        {
            Vector2 q = Pt(m.Dir, out float d);
            // The prograde mark never disappears (the owner's choice, 2026-11-27): it is drawn over the craft
            // when the craft would cover it, and dims less than the others on the far side so it still reads there.
            bool always = m.Kind == "pro";
            float a = Fade(d, always ? 0.6f : 0.32f);
            bool hover = Near(q), isHeld = m.Opt is not null && _v.IsSet(m.Opt, false);
            if (isHeld) { held = m; _lastTarget = m.Opt!; }
            if (!always && Hidden(q, d)) continue;
            Icon(q, m.Kind, m.Col, a);
            if (m.Opt is { } opt && !_v.IsFlightComputerDisabled(opt))
                _hits.Add(new Hit("mark:" + m.Kind, q - new Vector2(17f, 17f) * _ts, q + new Vector2(17f, 17f) * _ts, () => { _lastTarget = opt; Send(opt); }));
            var lines = new List<(string, Rgb, float)>();
            if (hover) lines.Add((m.Name, m.Col, 10.5f));
            if (m.L1 is not null) lines.Add((m.L1, Ink, 11.5f));
            if (m.L2 is not null) lines.Add((m.L2, Dim, 11f));
            if (lines.Count > 0)
            {
                bool low = q.Y > _c.Y + 0.5f * _rs, right = q.X > _c.X + 0.5f * _rs;
                float dx = (isHeld ? 19f : 13f) * _ts * (right ? -1f : 1f);
                float dy = low ? -(9f + (lines.Count - 1) * 16f) * _ts : 9f * _ts;
                _late.Add((q + new Vector2(dx, dy), a, right ? 1f : 0f, lines.ToArray()));
            }
            if (isHeld)
            {
                float k = 12f * _ts, c = 4.5f * _ts;
                foreach (var (sx, sy) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                {
                    _p.Line(q + new Vector2(sx * (k - c), sy * k), q + new Vector2(sx * k, sy * k), Ink, a);
                    _p.Line(q + new Vector2(sx * k, sy * k), q + new Vector2(sx * k, sy * (k - c)), Ink, a);
                }
                if (hover) _late.Add((q + new Vector2(0, -k - 9f * _ts), a, 0.5f, new[] { ("HOLD", Ink, 10f) }));
            }
        }

        // how far the nose still has to turn to reach the held direction
        if (held is { } hm)
        {
            double angle = Math.Acos(Math.Clamp(double3.Dot(nose, hm.Dir), -1.0, 1.0));
            if (angle > 2.0 * DegD)
            {
                double u0 = Math.Min(0.4, 5.0 * DegD / angle);
                int n = Math.Max(4, (int)Math.Ceiling(angle / (3.0 * DegD)));
                for (int i = 0; i < n; i += 2)
                    Seg(Slerp(nose, hm.Dir, angle, u0 + (1 - 2 * u0) * i / n), Slerp(nose, hm.Dir, angle, u0 + (1 - 2 * u0) * (i + 1) / n), Ink, 0.8f, 0.3f);
                Vector2 q = Pt(Slerp(nose, hm.Dir, angle, 0.5), out float d);
                _late.Add((q + new Vector2(0, -10f * _ts), Fade(d, 0.6f), 0.5f, new[] { ((angle / DegD).ToString("F1", CultureInfo.InvariantCulture), Ink, 11f) }));
            }
        }

        // The nose: a line out from the craft, and a reticle whose tick follows the craft's top, so it shows roll.
        // The reticle is a real flat shape in space (the owner's choice, 2026-11-28): it lies against the sphere
        // where the nose meets it, laid out along the craft's own right and top, and goes through the same
        // projection as everything else on the sphere. It therefore foreshortens as the nose swings towards
        // the rim, and reads mirrored when the camera is in front of the craft. Its colour says which face is
        // seen: green for the inside face (the pilot's view, right is right), red for the outside face
        // (mirrored). It is never hidden and never dimmed; over the craft it is simply drawn on top.
        {
            Vector2 q = Pt(nose, out float d);
            double3 right = double3.UnitY.Transform(_helm2Cce).Normalized();
            double3 top = (-double3.UnitZ).Transform(_helm2Cce).Normalized();
            // Which face: on screen (y down) the craft's right and top turn one way seen from inside, the other
            // way seen from outside. Off the craft the ball is always read from inside.
            Vector2 sr = Pt(right, out _) - _c, st = Pt(top, out _) - _c;
            bool inside = sr.X * st.Y - sr.Y * st.X <= 0f;
            Rgb col = inside ? NoseIn : NoseOut;
            const float a = 1f;
            DashOut(_c + (q - _c) * 0.35f, q, col, 0.6f, 2f, 4f, d > 0f);
            // half the reticle's width: a share of the sphere, and never less than 30 units of the interface
            float half = MathF.Max(0.11f * _rs, 30f * _ts);
            double unit = half / 17.0 / _rs;      // the shape below is drawn 17 wide each side
            Vector2 P2(float x, float y) => Pt(nose + (right * x + top * y) * unit, out _);
            _p.Line(P2(-17, 0), P2(-6, 0), col, a, 1.4f);
            _p.Line(P2(-6, 0), P2(0, -5), col, a, 1.4f);
            _p.Line(P2(0, -5), P2(6, 0), col, a, 1.4f);
            _p.Line(P2(6, 0), P2(17, 0), col, a, 1.4f);
            _p.Line(P2(0, 9), P2(0, 15), col, a, 1.4f);
            _p.Disc(q, 2.2f, col, a);             // the nose's own point, so the mark still reads edge on
            // pitch and yaw rate: a short line from the reticle to a dot, in the reticle's own plane
            double3 rates = nb.AttitudeRates / DegD;
            Vector2 rate = new((float)Math.Clamp(rates.Z * 4.0, -16, 16), (float)Math.Clamp(rates.Y * 4.0, -16, 16));
            if (rate.Length() > 1.2f) { _p.Line(q, P2(rate.X, rate.Y), col, a); _p.Disc(P2(rate.X, rate.Y), 2f, col, a); }
            // Roll rate, as a twist (the owner's idea, 2026-11-28: "a partial circle with arrows, one on either
            // side"): an arc starts beyond each wing tip and grows the way the craft is rolling, ending in an
            // arrowhead. Its length is geared like the dot above: at this radius, ten degrees of arc to the
            // degree per second. It does not stop at a quarter turn (the owner, 2026-11-28: "keep going as the
            // craft rotates faster ... start to make a spiral"): each arc winds outwards as it goes, six units
            // to the full turn, so the two arms never touch however far they run. Three turns is the most
            // drawn, which is a roll of 108 degrees per second. It lies in the reticle's plane, so it turns with it.
            float sweep = (float)Math.Clamp(rates.X * 10.0, -1080.0, 1080.0);   // above zero: the right wing goes down
            if (MathF.Abs(sweep) > 3f)
            {
                const float R = 22f, Wind = 6f / 360f, Head = 2.8f, Barb = 1.6f;      // small heads, the standard hairline (the owner, 2026-11-28)
                foreach (float start in new[] { 0f, 180f })
                {
                    // angles run from the craft's right towards its top, so a roll to the right runs them down
                    float end = start - sweep;
                    int n = Math.Max(2, (int)MathF.Ceiling(MathF.Abs(sweep) / 8f));
                    Vector2 prev = P2(R * MathF.Cos(start * Deg), R * MathF.Sin(start * Deg));
                    float rEnd = R + MathF.Abs(sweep) * Wind;
                    for (int i = 1; i <= n; i++)
                    {
                        float ang = (start + (end - start) * i / n) * Deg, rad = R + (rEnd - R) * i / n;
                        Vector2 cur = P2(rad * MathF.Cos(ang), rad * MathF.Sin(ang));
                        _p.Line(prev, cur, col, a);
                        prev = cur;
                    }
                    float e = end * Deg, way = -MathF.Sign(sweep);
                    Vector2 radial = new(MathF.Cos(e), MathF.Sin(e)), along = new Vector2(-radial.Y, radial.X) * way;
                    Vector2 tip = radial * rEnd, back = tip - along * Head;
                    _p.Line(P2(tip.X, tip.Y), P2(back.X + radial.X * Barb, back.Y + radial.Y * Barb), col, a);
                    _p.Line(P2(tip.X, tip.Y), P2(back.X - radial.X * Barb, back.Y - radial.Y * Barb), col, a);
                }
            }
            // the frame's own heading and pitch sit here, so no row of three numbers is needed
            // Heading and pitch of the nose in the navball's own frame (X forward, Y right, Z down). Against the
            // ground the frame's forward is east, so a quarter turn makes the heading a compass bearing.
            double3 nf = nose.Transform(_nb2Cce.Inverse());
            double heading = Math.Atan2(nf.Y, nf.X) / DegD + (surface ? 90.0 : 0.0);
            heading = ((Math.Round(heading) % 360.0) + 360.0) % 360.0;
            double pitch = Math.Round(Math.Asin(Math.Clamp(-nf.Z, -1.0, 1.0)) / DegD);
            string att = string.Create(CultureInfo.InvariantCulture, $"{heading:000} {(pitch < 0 ? "-" : "+")}{Math.Abs(pitch):00}");
            // in airplane mode the bank goes with them: degrees, and which wing is low
            if (!double.IsNaN(_bank))
            {
                double b = Math.Round(Math.Abs(_bank));
                att += string.Create(CultureInfo.InvariantCulture, $"  {b:00}{(b < 0.5 ? "" : _bank > 0 ? "R" : "L")}");
            }
            bool hover = Near(q);
            var lines = new List<(string, Rgb, float)>();
            if (hover) lines.Add((inside ? "NOSE" : "NOSE, SEEN FROM THE FRONT", col, 10.5f));
            lines.Add((att, col, 11.5f));
            if (hover)
            {
                // What the stock Pitch Yaw Roll and Navball panels carry as digits: the roll angle in the
                // navball's frame (NavBallData.AttitudeAngles, X is roll), and the turn rates in degrees a second.
                lines.Add((string.Create(CultureInfo.InvariantCulture, $"ROLL {nb.AttitudeAngles.X}"), Dim, 10.5f));
                lines.Add((string.Create(CultureInfo.InvariantCulture, $"RATE  P {rates.Y:+0.0;-0.0;0.0}  Y {rates.Z:+0.0;-0.0;0.0}  R {rates.X:+0.0;-0.0;0.0}  PER S"), Dim, 10f));
            }
            // Off the craft in airplane mode the nose is always the ball's middle, and these numbers beside it ran into the
            // speed at the ball's left side (Rhen, 2026-12-04: "there's overlapping text"). There they stand at the top
            // of the ball, under the bank scale.
            if (Settings.Plane && !_attached) _late.Add((_c + new Vector2(0f, -_rs * 0.66f), a, 0.5f, lines.ToArray()));
            else _late.Add((q + new Vector2(-half * 1.4f - 4f * _ts, -(10f + (lines.Count - 1) * 13f) * _ts), a, 1f, lines.ToArray()));
        }
    }

    private void Icon(Vector2 c, string kind, Rgb col, float a)
    {
        float r = 6f * _ts;
        void L(float x1, float y1, float x2, float y2) => _p.Line(c + new Vector2(x1, y1) * r, c + new Vector2(x2, y2) * r, col, a, 1.1f);
        switch (kind)
        {
            case "pro": _p.Circle(c, r, col, a, 1.1f); _p.Disc(c, 1.3f, col, a); L(0, -1, 0, -1.8f); L(-1, 0, -1.8f, 0); L(1, 0, 1.8f, 0); break;
            case "ret": _p.Circle(c, r, col, a, 1.1f); L(-0.7f, -0.7f, 0.7f, 0.7f); L(-0.7f, 0.7f, 0.7f, -0.7f); break;
            case "nml": _p.Triangle(c + new Vector2(0, -1.2f) * r, c + new Vector2(1.05f, 0.75f) * r, c + new Vector2(-1.05f, 0.75f) * r, col, a, false, 1.1f); _p.Disc(c, 1.3f, col, a); break;
            case "anml": _p.Triangle(c + new Vector2(0, 1.2f) * r, c + new Vector2(1.05f, -0.75f) * r, c + new Vector2(-1.05f, -0.75f) * r, col, a, false, 1.1f); _p.Disc(c, 1.3f, col, a); break;
            case "rout": _p.Circle(c, r * 0.7f, col, a, 1.1f); foreach (var (x, y) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) }) L(x * 0.5f, y * 0.5f, x * 1.05f, y * 1.05f); break;
            case "rin": _p.Circle(c, r, col, a, 1.1f); foreach (var (x, y) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) }) L(x * 0.7f, y * 0.7f, x * 0.25f, y * 0.25f); break;
            case "tgt": for (int i = 0; i < 8; i += 2) _p.Arc(c, r * 1.15f, i * MathF.PI / 4f, (i + 1) * MathF.PI / 4f, col, a, 1.1f); _p.Disc(c, 1.3f, col, a); break;
            case "mnv": L(0, -1.3f, 1.1f, 0); L(1.1f, 0, 0, 1.3f); L(0, 1.3f, -1.1f, 0); L(-1.1f, 0, 0, -1.3f); break;
        }
    }

    private void Send(Enum value, bool toggle = false)
    {
        InputEvents.FlightComputerInputBuffer.Add(new InputEvents.FlightComputerInputData { Vehicle = _v, Toggle = toggle, EnumValue = value, Sound = null });
    }

    // ---------- rim helpers ----------
    private Vector2 OnRim(float angle, float radius) => _c + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;

    /// <summary>A gauge arc: a faint track for the whole range and a heavier stroke for the value.</summary>
    private void Gauge(float radius, float a0, float sweep, float value, Rgb col, bool dotEnd, bool on)
    {
        value = Math.Clamp(value, 0f, 1f);
        _p.Arc(_c, radius, a0, a0 + sweep, col, on ? 0.45f : 0.3f);
        if (value > 0f) _p.Arc(_c, radius, a0, a0 + sweep * value, col, on ? 1f : 0.5f, on ? 2.2f : 1.2f);
        if (dotEnd) _p.Disc(OnRim(a0 + sweep * value, radius), on ? 2.8f : 2.2f, col, on ? 1f : 0.5f);
    }

    private void Ticks(float rIn, float rOut, float a0, float sweep, ReadOnlySpan<float> at, float alpha)
    {
        foreach (float q in at) _p.Line(OnRim(a0 + sweep * q, rIn), OnRim(a0 + sweep * q, rOut), Dim, alpha);
    }

    private float Button(Vector2 right, string s, bool on, string id, Action act)
    {
        float w = _p.TextWidth(s, 10.5f * _ts) + 12f * _ts, hh = 20f * _ts;
        Vector2 min = new(MathF.Round(right.X - w), MathF.Round(right.Y - hh / 2)), max = min + new Vector2(MathF.Round(w), MathF.Round(hh));
        _p.Rect(min, max, on ? Ink : Dim, on ? 0.95f : 0.55f);
        _p.Text((min + max) * 0.5f, s, on ? Ink : Dim, 1f, 10.5f * _ts, 0.5f);
        _hits.Add(new Hit(id, min, max, act));
        return w;
    }

    // =====================================================================================================
    /// <summary>Left of the rim: the throttle arc, and outside it the countdown to the planned burn.</summary>
    private void RimLeft()
    {
        float r0 = _rs * 1.08f, gap = 7f * _ts, a0 = 125f * Deg, sweep = 110f * Deg;
        float throttle = _v.GetManualThrottle();
        double twr = _v.NavBallData.ThrustWeightRatio, dv = _v.NavBallData.DeltaV;
        bool engineOn = _v.IsSet(VehicleEngine.MainIgnite, false), anyEngine = _v.IsAnyEngineActive();
        // white while the engine runs, red while it is shut down, grey when nothing can give thrust
        string state = !anyEngine || dv <= 0.5 ? "none" : engineOn ? "on" : "off";
        Rgb col = state == "on" ? Ink : state == "off" ? Warn : Dim;
        Gauge(r0, a0, sweep, throttle, col, true, state != "none");

        BurnTarget? burn = _v.FlightComputer.Burn;
        float outer = r0 + (burn is not null ? gap : 0f);
        if (burn is not null)
        {
            // the burn countdown fills over the last five minutes; its readout stays at the top end of the arc
            double toIgnition = burn.IgnitionTime.Seconds() - Universe.GetElapsedSeconds();
            Gauge(outer, a0, sweep, (float)(1.0 - toIgnition / 300.0), Mnv, false, true);
            Vector2 e = OnRim(235f * Deg, outer) + new Vector2(-4f, -20f) * _ts;
            float wt = _p.Text(e, toIgnition > 0 ? Dur(toIgnition) : burn.IsUnderway ? "BURNING" : "NOW", Mnv, 1f, 12f * _ts, 1f);
            Icon(e + new Vector2(-wt - 11f * _ts, 0), "mnv", Mnv, 1f);
            if (Show("left"))
            {
                _p.Text(e + new Vector2(-wt - 24f * _ts, 0), "BURN IN", Dim, 1f, 10.5f * _ts, 1f);
                // What the stock Burn Control adds, upwards from the countdown: TIME TO MARK (the burn's middle,
                // the moment the map's burn marker stands for), the burn's length and what is left to do, and its
                // DELETE button (FlightComputerAction.DeleteNextBurn, the same door).
                double toMark = burn.ImpulsiveInstant.Seconds() - Universe.GetElapsedSeconds();
                float ly = e.Y - 18f * _ts;
                var rows = new List<(string Key, string Val)> { ("TO GO", Speed(burn.DeltaVToGoCci.Length())) };
                if (burn.BurnDuration > 0f) rows.Add(("BURN TIME", Dur(burn.BurnDuration)));
                rows.Add(("MARK IN", toMark > 0 ? Dur(toMark) : "PASSED"));
                foreach (var (key, val) in rows)
                {
                    float vw = _p.Text(new Vector2(e.X, ly), val, Ink, 1f, 11.5f * _ts, 1f);
                    _p.Text(new Vector2(e.X - vw - 7f * _ts, ly), key, Dim, 1f, 10f * _ts, 1f);
                    ly -= 17f * _ts;
                }
                Button(new Vector2(e.X, ly - 6f * _ts), "DELETE BURN", false, "burn:delete", () => Send(FlightComputerAction.DeleteNextBurn, true));
            }
        }
        Ticks(outer + 3f, outer + 6f, a0, sweep, stackalloc[] { 0.25f, 0.5f, 0.75f }, 0.7f);
        Ticks(r0 - 4f, outer + (burn is not null ? 4f : 8f), a0, sweep, stackalloc[] { 0f, 1f }, 0.8f);

        // the throttle readout rides the end of its arc, but stops short of the top so the burn readout keeps its place
        float av = MathF.Min(125f + 110f * Math.Clamp(throttle, 0f, 1f), 224f) * Deg;
        Vector2 l = OnRim(av, outer + 13f * _ts);
        string why = state == "on" ? "THROTTLE" : state == "off" ? "ENGINE SHUT DOWN" : !anyEngine ? "NO ACTIVE ENGINE" : "NO FUEL FOR THIS STAGE";
        if (Show("left")) _p.Text(l + new Vector2(0, -27f * _ts), why, state == "off" ? Warn : Dim, 1f, 10.5f * _ts, 1f);
        _p.Text(l + new Vector2(0, -6f * _ts), $"{MathF.Round(throttle * 100f):0}%", col, 1f, 16f * _ts, 1f);
        if (state == "on" && twr > 0.005)
        {
            float wv = _p.Text(l + new Vector2(0, 13f * _ts), twr.ToString("F2", CultureInfo.InvariantCulture), Ink, 1f, 12f * _ts, 1f);
            _p.Text(l + new Vector2(-wv - 6f * _ts, 13f * _ts), "TWR", Dim, 1f, 10.5f * _ts, 1f);
        }
        if (Show("left"))
        {
            Vector2 b = _bottomStraight ? new Vector2(_c.X - 6f * _ts, _c.Y + _rs * 1.045f + 54f * _ts) : OnRim(a0, r0) + new Vector2(-8f * _ts, 40f * _ts);
            b.X -= Button(b, "SHUTDN", !engineOn, "eng:off", () => Send(VehicleEngine.MainShutdown)) + 4f;
            Button(b, "IGNITE", engineOn, "eng:on", () => Send(VehicleEngine.MainIgnite));
        }
    }

    /// <summary>Right of the rim: one arc and one number per stored substance, and the batteries.</summary>
    private void RimRight()
    {
        float r0 = _rs * 1.08f, gap = 7f * _ts, a0 = 55f * Deg, sweep = -110f * Deg;
        int n = Math.Min(_tankRows.Count, 5);
        for (int i = 0; i < n; i++)
        {
            Tank t = _tankRows[i];
            bool low = t.Frac < 0.15f, on = low || _clock - t.ChangedAt < 2.5 || Show("right");
            Gauge(r0 + gap * i, a0, sweep, t.Frac, low ? Warn : t.Col, false, on);
        }
        float outer = r0 + gap * Math.Max(0, n - 1);
        Ticks(r0 - 4f, outer + 4f, a0, sweep, stackalloc[] { 0f, 1f }, 0.8f);
        Ticks(outer + 3f, outer + 6f, a0, sweep, stackalloc[] { 0.25f, 0.5f, 0.75f }, 0.7f);

        float x = _c.X + outer + 18f * _ts, lh = 21f * _ts;
        float y0 = _c.Y - (n * 0.5f) * lh;
        // What the propellant aboard buys, first: it is the number a pilot plans with. The stage now burning,
        // or the whole craft's while nothing burns (the game's own "TOTAL dV").
        double active = _v.NavBallData.DeltaV;
        string dvText = Speed(active > 0.5 ? active : _v.Parts.PerformanceSequences.TotalDeltaV);
        _p.Text(new Vector2(x, y0 - lh * 0.5f), dvText, Ink, 1f, 12f * _ts);
        _p.Text(new Vector2(x + _p.TextWidth(dvText, 12f * _ts) + 7f * _ts, y0 - lh * 0.5f), active > 0.5 ? "dV" : "dV TOTAL", Dim, 1f, 10.5f * _ts);
        for (int i = 0; i < n; i++)
        {
            Tank t = _tankRows[i];
            float y = y0 + (i + 0.5f) * lh;
            bool low = t.Frac < 0.15f, on = low || _clock - t.ChangedAt < 2.5 || Show("right");
            Rgb c = low ? Warn : t.Col;
            _p.Line(new Vector2(x, y - 4f * _ts), new Vector2(x, y + 4f * _ts), c, on ? 1f : 0.5f, on ? 2.2f : 1.2f);
            _p.Text(new Vector2(x + 7f * _ts, y), t.Amount, low ? Warn : on ? Ink : Dim, 1f, 12f * _ts);
            if (Show("right")) _p.Text(new Vector2(x + 100f * _ts, y), $"{t.Name.ToUpperInvariant()} {MathF.Round(t.Frac * 100f):0}%", c, 1f, 10.5f * _ts);
        }
        if (Show("right") && _v.PropellantMass > 0f)
        {
            float y = y0 + (n + 0.5f) * lh;
            float wm = _p.Text(new Vector2(x + 7f * _ts, y), Mass(_v.PropellantMass), Ink, 1f, 12f * _ts);
            _p.Text(new Vector2(x + 14f * _ts + wm, y), "PROPELLANT IN ALL", Dim, 1f, 10.5f * _ts);
        }
    }

    /// <summary>Top of the rim: the roll rate on a short arc, and the navball's frame as a bent word.</summary>
    private void RimTop()
    {
        float rr = _rs * 1.045f, c0 = -90f * Deg;
        _p.Arc(_c, rr, c0 - 12f * Deg, c0 + 12f * Deg, Dim, 0.5f);
        Ticks(rr, rr + 4f, c0 - 12f * Deg, 24f * Deg, stackalloc[] { 0f, 0.5f, 1f }, 0.7f);
        // the caret moves a degree of arc for each degree per second of roll, out to the arc's ends
        float roll = (float)Math.Clamp(_v.NavBallData.AttitudeRates.X / DegD, -12.0, 12.0);
        float ca = c0 + roll * Deg;
        _p.Triangle(OnRim(ca, rr + 2f), OnRim(ca - 1.3f * Deg, rr + 9f), OnRim(ca + 1.3f * Deg, rr + 9f), Nose, 1f, true);

        float ra = rr + 25f * _ts, size = 11f * _ts;
        VehicleReferenceFrame active = _v.NavBallData.Frame;
        // The six names, and the navball's bar on top of them, show while the pointer is on the navball (NavHot).
        if (_navHot)
        {
            float ga = MathF.Max(3f * Deg, 11f * _ts / ra), total = -ga;
            foreach (var m in Frames) total += _p.BentSpan(m.Short, ra, size) + ga;
            if (total > 60f * Deg)
            {
                float wTotal = -12f * _ts;
                foreach (var m in Frames) wTotal += _p.TextWidth(m.Short, size) + 12f * _ts;
                float x = _c.X - wTotal / 2f, y = _c.Y - rr - 32f * _ts;
                NavBarStraight(x, x + wTotal, y);       // before the names, so a name wins the click where the two meet
                foreach (var m in Frames)
                {
                    bool on = m.Frame == active, off = (m.Frame == VehicleReferenceFrame.Dock && _v.Target is null) || (m.Frame == VehicleReferenceFrame.BurnBody && _v.FlightComputer.Burn is null);
                    float wd = _p.Text(new Vector2(x, y), m.Short, on ? Ink : Dim, off ? 0.35f : 1f, size);
                    if (on) _p.Line(new Vector2(x, y + 11f * _ts), new Vector2(x + wd, y + 11f * _ts), Ink, 1f);
                    VehicleReferenceFrame f = m.Frame;
                    if (!off) _hits.Add(new Hit("frame:" + m.Short, new Vector2(x - 4f, y - 11f * _ts), new Vector2(x + wd + 4f, y + 12f * _ts), () => _v.SetNavBallFrame(f)));
                    x += wd + 12f * _ts;
                }
                return;
            }
            float a = c0 - total / 2f;
            NavBarBent(ra);
            foreach (var m in Frames)
            {
                float span = _p.BentSpan(m.Short, ra, size);
                bool on = m.Frame == active, off = (m.Frame == VehicleReferenceFrame.Dock && _v.Target is null) || (m.Frame == VehicleReferenceFrame.BurnBody && _v.FlightComputer.Burn is null);
                _p.BentText(_c, ra, a + span / 2f, m.Short, on ? Ink : Dim, off ? 0.35f : 1f, size, false);
                if (on) _p.Arc(_c, ra - 11f * _ts, a, a + span, Ink, 1f);
                if (!off)
                {
                    Vector2 mid = OnRim(a + span / 2f, ra);
                    VehicleReferenceFrame f = m.Frame;
                    _hits.Add(new Hit("frame:" + m.Short, mid - new Vector2(span * ra * 0.5f + 3f, 12f * _ts), mid + new Vector2(span * ra * 0.5f + 3f, 12f * _ts), () => _v.SetNavBallFrame(f)));
                }
                a += span + ga;
            }
        }
        else
        {
            string s = "?";
            foreach (var m in Frames) if (m.Frame == active) s = m.Short;
            _p.BentText(_c, ra, c0, s, Ink, 0.85f, size, false);
        }
    }

    private static readonly (string Short, string Name, VehicleReferenceFrame Frame)[] Frames =
    {
        ("STAR", "Fixed to the stars", VehicleReferenceFrame.EclBody),
        ("SURF", "Surface", VehicleReferenceFrame.EnuBody),
        ("ORBT", "Orbital horizon", VehicleReferenceFrame.Lvlh),
        ("OVEL", "Orbital velocity", VehicleReferenceFrame.VlfBody),
        ("TGT", "Target", VehicleReferenceFrame.Dock),
        ("BURN", "Planned burn", VehicleReferenceFrame.BurnBody),
    };

    /// <summary>Bottom of the rim: the controls a pilot reaches for most, bent along the gap between the arcs.</summary>
    private void RimBottom()
    {
        float ra = _rs * 1.045f + 25f * _ts, size = 11f * _ts;
        FlightComputer fc = _v.FlightComputer;
        bool manual = fc.AttitudeMode == FlightComputerAttitudeMode.Manual;
        bool rate = !manual && _v.IsSet(_v.NavBallData.Frame, false);
        bool tracking = !manual && fc.AttitudeTrackTarget is not FlightComputerAttitudeTrackTarget.None and not FlightComputerAttitudeTrackTarget.Custom && _v.IsSet(fc.AttitudeTrackTarget, false);
        if (tracking) _lastTarget = fc.AttitudeTrackTarget;
        bool rcs = fc.RCSMode == FlightComputerRCSMode.Enabled, auto = fc.BurnMode == FlightComputerBurnMode.Auto;

        var items = new List<(string T, bool On, bool Off, string Id, Action? Act)>
        {
            ("MANUAL", manual, false, "ctl:MANUAL", () => Send(FlightComputerAttitudeMode.Manual)),
            ("RATE", rate, _v.IsFlightComputerDisabled(_v.NavBallData.Frame), "ctl:RATE", () => Send(_v.NavBallData.Frame)),
            (ShortOf(_lastTarget), tracking, _v.IsFlightComputerDisabled(_lastTarget), "ctl:TARGET", () => Send(_lastTarget)),
            ("", false, false, "", null),
            ("RCS", rcs, false, "ctl:RCS", () => Send(FlightComputerRCSMode.Enabled, true)),
        };
        if (fc.Burn is not null) items.Add(("AUTO BURN", auto, _v.IsFlightComputerDisabled(FlightComputerBurnMode.Auto), "ctl:AUTO", () => Send(FlightComputerBurnMode.Auto, true)));
        if (fc.Burn is not null)
        {
            // What the stock Burn Control's warp button does, through the same door: time runs fast until three
            // seconds before ignition, and a second press stops it. Lit while that warp is running.
            Enum warp = FlightComputerAction.WarpToNextBurn;
            items.Add(("WARP", _v.IsSet(warp, false), _v.IsFlightComputerDisabled(warp), "ctl:WARP", () => Send(warp, true)));
        }
        items.Add(("", false, false, "", null));
        items.Add(("ALL", MenuOpen, false, "ctl:ALL", () => { MenuOpen = !MenuOpen; if (MenuOpen) SettingsOpen = false; }));

        float ga = MathF.Max(2.4f * Deg, 9f * _ts / ra), total = -ga;
        var spans = new float[items.Count];
        for (int i = 0; i < items.Count; i++) { spans[i] = items[i].T.Length == 0 ? Deg : _p.BentSpan(items[i].T, ra, size); total += spans[i] + ga; }

        _bottomStraight = total > 66f * Deg;
        if (!_bottomStraight)
        {
            float a = 90f * Deg + total / 2f;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                float mid = a - spans[i] / 2f;
                if (it.T.Length == 0) _p.Line(OnRim(mid, ra - 4f * _ts), OnRim(mid, ra + 4f * _ts), Dim, 0.5f);
                else
                {
                    _p.BentText(_c, ra, mid, it.T, it.On ? Ink : Dim, it.Off ? 0.35f : 1f, size, true);
                    if (it.On) _p.Arc(_c, ra + 11f * _ts, a - spans[i], a, Ink, 1f);
                    if (!it.Off && it.Act is not null)
                    {
                        Vector2 m = OnRim(mid, ra);
                        float half = spans[i] * ra * 0.5f + 3f;
                        _hits.Add(new Hit(it.Id, m - new Vector2(half, 12f * _ts), m + new Vector2(half, 12f * _ts), it.Act));
                    }
                }
                a -= spans[i] + ga;
            }
        }
        else
        {
            // too long for the gap at this size: a straight row under the sphere
            float wTotal = -14f * _ts;
            foreach (var it in items) wTotal += (it.T.Length == 0 ? 1f : _p.TextWidth(it.T, size)) + 14f * _ts;
            float x = _c.X - wTotal / 2f, y = _c.Y + _rs * 1.045f + 26f * _ts;
            foreach (var it in items)
            {
                if (it.T.Length == 0) { _p.Line(new Vector2(x, y - 5f * _ts), new Vector2(x, y + 5f * _ts), Dim, 0.5f); x += 1f + 14f * _ts; continue; }
                float wd = _p.Text(new Vector2(x, y), it.T, it.On ? Ink : Dim, it.Off ? 0.35f : 1f, size);
                if (it.On) _p.Line(new Vector2(x, y + 11f * _ts), new Vector2(x + wd, y + 11f * _ts), Ink, 1f);
                if (!it.Off && it.Act is not null) _hits.Add(new Hit(it.Id, new Vector2(x - 4f, y - 10f * _ts), new Vector2(x + wd + 4f, y + 11f * _ts), it.Act));
                x += wd + 14f * _ts;
            }
        }
    }

    private static string ShortOf(Enum target)
    {
        foreach (var g in Att) foreach (var it in g.Items) if (Equals(it.Opt, target)) return it.Short;
        return target.ToString().ToUpperInvariant();
    }

    // =====================================================================================================
    private void Corners()
    {
        // each group is drawn at its own size (the panels layout's size grips); everything else at the common one
        try { CornersBody(); }
        finally { PlateEnd(); _ts = _ts0; }
    }

    private void CornersBody()
    {
        float lh = 21f * _ts, g = 0f;   // once the room each group left for its grip; the buttons are at its bottom right now
        double now = Universe.GetElapsedSeconds();

        _ts = _ts0 * Settings.PanelScale("tl"); lh = 21f * _ts;
        // The game's crew clock (Alerts.DrawCrew) is this panel's alert line: it follows the warp on the same row. It
        // is not drawn while the panel is minimized or closed; its level then colors the panel's icon.
        Alerts.CrewHidden = !Open("tl");
        if (Shown("tl"))
        {
            Plate("tl");
            // One row (Rhen, 2026-12-06: "for the time menu lets also make that much much shorter and default on the top
            // left"): the game time, a clock with the warp multiplier, a divider, the crew's alert line. Nothing is
            // added under the pointer, so nothing on the row moves.
            // Universe time, or the time since this craft's launch (the stock UT/MET button, the same switch:
            // Program.DisplayGameTime). A click on the time switches between them. Mission time reads "T+".
            bool met = !Program.DisplayGameTime;
            UniverseTime t = met ? Universe.GetElapsedTime() - _v.LaunchGameTime : Universe.GetElapsedTime();
            string ut = string.Create(CultureInfo.InvariantCulture, $"{(met ? "T+ " : "")}Y{(int)t.Years} D{(int)t.Days % 365:000} {(int)t.Hours % 24:00}:{(int)t.Minutes % 60:00}:{(int)t.Seconds() % 60:00}");
            Vector2 at = _aTL;
            float x = at.X + _p.Text(at, ut, Ink, 1f, 12f * _ts);
            Vector2 tMin = at - new Vector2(4f, 10f * _ts), tMax = new(x + 4f, at.Y + 10f * _ts);
            _hits.Add(new Hit("time:mode", tMin, tMax, () => Program.DisplayGameTime = !Program.DisplayGameTime));
            if (_mouse.X >= tMin.X && _mouse.X <= tMax.X && _mouse.Y >= tMin.Y && _mouse.Y <= tMax.Y) _tip = met ? "CLICK FOR UNIVERSE TIME" : "CLICK FOR MISSION TIME";
            x += 17f * _ts;
            double speed = Universe.GetSimulationSpeed();
            bool fast = speed > 1.0001 || speed < 0.9999;
            float wr = 5f * _ts;
            Vector2 cc = new(x, at.Y);
            _p.Circle(cc, wr, fast ? Ink : Dim, fast ? 1f : 0.7f);
            _p.Line(cc, cc + new Vector2(0, -wr * 0.62f), fast ? Ink : Dim, fast ? 1f : 0.7f);
            _p.Line(cc, cc + new Vector2(wr * 0.5f, wr * 0.3f), fast ? Ink : Dim, fast ? 1f : 0.7f);
            string mult = speed >= 10 ? speed.ToString("N0", CultureInfo.InvariantCulture) + "x" : speed.ToString("0.##", CultureInfo.InvariantCulture) + "x";
            x = cc.X + wr + 5f * _ts;
            x += _p.Text(new Vector2(x, at.Y), mult, fast ? Ink : Dim, 1f, 12f * _ts) + 12f * _ts;
            // the divider, only while the crew clock has a line to show after it (its box of the frame before)
            if (Alerts.CrewBox is not null) _p.Line(new Vector2(x, at.Y - 9f * _ts), new Vector2(x, at.Y + 9f * _ts), Ink, 0.25f);
            Alerts.CrewAt = new Vector2(x + 21f * _ts, at.Y);
            Alerts.CrewScale = _ts;
        }

        _ts = _ts0 * Settings.PanelScale("tr"); lh = 21f * _ts;
        // top right: the coming events, in time order. The triangle (or WARP) warps to that moment.
        if (Shown("tr"))
        {
            Plate("tr");
            // Nothing here moves when the pointer comes onto the group. It used to gain a NEXT heading, which pushed the
            // rows down onto the group's buttons, and a WARP button in the triangle's place, which pushed each row to the
            // left (Rhen, 2026-12-04: "when mousing over it there's a lot of overlapping parts"). The heading is there
            // only with names always shown, and then always, with a line of its own (EventRows).
            float xr = _aTR.X - g, y = _aTR.Y;
            bool named = Settings.NamesShown || ForceNames;
            if (named && _events.Count > 0) { _p.Text(new Vector2(xr, y), "NEXT", Dim, 1f, 10.5f * _ts, 1f); y += lh; }
            foreach (Event e in _events)
            {
                double dt = e.At.Seconds() - now;
                if (dt < 0) continue;
                float x = xr;
                bool warping = Universe.IsAutoWarpActive && Universe.AutoWarpTime == e.At;
                UniverseTime when = e.At;
                Action act = () => InputEvents.AutoWarpBuffer.Add(new InputEvents.AutoWarpData { StopWarp = Universe.IsAutoWarpActive && Universe.AutoWarpTime == when, WarpToTime = when });
                bool canWarp = dt > 60.0 && _v.Props.Situation != Situation.Landed;
                if (named) x -= (canWarp ? Button(new Vector2(x, y), "WARP", warping, "warp:" + e.Name, act) : 0f) + 8f * _ts;
                else
                {
                    if (canWarp)
                    {
                        _p.Triangle(new Vector2(x - 6f * _ts, y - 4.5f * _ts), new Vector2(x, y), new Vector2(x - 6f * _ts, y + 4.5f * _ts), warping ? Ink : Dim, warping ? 1f : 0.7f, warping);
                        _hits.Add(new Hit("warp:" + e.Name, new Vector2(x - 12f * _ts, y - 9f * _ts), new Vector2(x + 4f, y + 9f * _ts), act));
                    }
                    x -= 14f * _ts;
                }
                _p.Text(new Vector2(x, y), Dur(dt), Ink, 1f, 12f * _ts, 1f);
                _p.Text(new Vector2(x - 98f * _ts, y), e.Value, Dim, 1f, 12f * _ts, 1f);
                _p.Text(new Vector2(x - 190f * _ts, y), e.Name, e.Col, 1f, 10.5f * _ts, 1f);
                y += lh;
            }
        }

        _ts = _ts0 * Settings.PanelScale("bl"); lh = 21f * _ts;
        // Bottom left, the crew panel: two meters, one above the other, and the face cameras right of them (CrewBody).
        // Rhen, 2026-12-06: "for the crew tab lets make it much shorter by moving the cat preview camera to the right
        // of the status bar", and "can we make the radiation and g meter follow the same pattern as the g meter? that
        // is mSv/h is the headline number but also a bar that shows details about exposure on the scale just like the
        // g meter scale graphic". So each meter is a headline number with its unit, then a bar with its limits marked
        // and numbered under it. The limits' names show over the marks while the panel is expanded (the triangle after
        // its title: Rhen, 2026-12-06, "the crew UI needs a dropdown"). Until then they showed under the pointer.
        if (Shown("bl"))
        {
            Plate("bl");
            bool named = Settings.CrewOpen || ForceNames;      // (ForceNames: the test scenario's pictures show everything)
            float x0 = _aBL.X, bx = x0 + MeterX * _ts, len = MeterLen * _ts;
            void Mark(float x, float y, Rgb c, float tall, string num, string name, float nameShift = 0f)
            {
                _p.Line(new Vector2(x, y - tall * _ts), new Vector2(x, y + tall * _ts), c, 1f, 1.2f);
                _p.Text(new Vector2(x, y + (tall + 8f) * _ts), num, c, 1f, 9.5f * _ts, 0.5f);
                if (named && name.Length > 0) _p.Text(new Vector2(x + nameShift * 3f * _ts, y - (tall + 9f) * _ts), name, c, 1f, 9.5f * _ts, 0.5f - nameShift * 0.5f);
            }
            void Caret(float x, float y) => _p.Triangle(new Vector2(x, y - 3f * _ts), new Vector2(x - 3.5f * _ts, y - 9f * _ts), new Vector2(x + 3.5f * _ts, y - 9f * _ts), Ink, 0.9f, true);

            // The g-load. Now: the flight computer's measured acceleration. The marks: 1 g for scale; the throttle
            // limiter, which holds an automatic burn to nine tenths of the structural limit
            // (FlightComputer.SolveGLoadThrottleCap); the structural limit itself, past which the craft breaks up
            // (VehicleStructuralLimits, 5 to 50 g by size); and a caret at the peak the structure has just carried.
            // The game has no separate limit for the crew.
            {
                double gNow = _v.FlightComputer.TotalAcceleration / 9.80665;
                StructuralLoad load = _v.StructuralLoad;
                double max = load.MaxGLoad > 0.0 ? load.MaxGLoad : _v.FlightComputer.MaxGLoad;
                if (max > 0.0 && double.IsFinite(gNow))
                {
                    double limiter = 0.9 * max, peak = load.PeakGLoad, top = max * 1.08;
                    Rgb col = gNow >= max * 0.97 ? Warn : gNow >= limiter ? Nose : Ink;
                    float y = _aBL.Y - MeterGY * _ts;
                    float wn = _p.Text(new Vector2(x0, y), gNow.ToString(gNow < 10 ? "F1" : "F0", CultureInfo.InvariantCulture), col, 1f, 12f * _ts);
                    _p.Text(new Vector2(x0 + wn + 4f * _ts, y), "g", Dim, 1f, 10.5f * _ts);
                    float X(double v) => bx + (float)Math.Clamp(v / top, 0.0, 1.0) * len;
                    _p.Line(new Vector2(bx, y), new Vector2(bx + len, y), Dim, 0.6f);
                    if (gNow > 0.01) _p.Line(new Vector2(bx, y), new Vector2(X(gNow), y), col, 1f, 2.2f);
                    _p.Line(new Vector2(bx, y - 4f * _ts), new Vector2(bx, y + 4f * _ts), Dim, 0.8f);
                    Mark(X(1.0), y, Dim, 3f, "1", "");
                    Mark(X(limiter), y, Nose, 5f, limiter.ToString("F0", CultureInfo.InvariantCulture), "LIMITER", -1f);
                    Mark(X(max), y, Warn, 6f, max.ToString("F0", CultureInfo.InvariantCulture), "MAX", 1f);
                    if (peak > 0.05 && double.IsFinite(peak))
                    {
                        Caret(X(peak), y);
                        if (named) _p.Text(new Vector2(x0, y + 16f * _ts), "PEAK " + peak.ToString("F1", CultureInfo.InvariantCulture), Dim, 1f, 9.5f * _ts);
                    }
                }
            }

            // Radiation, the same way. Now: the dose rate at the craft. The bar is a scale of tens, 0.01 to 100 mSv/h,
            // as the rate runs over four of them. The marks are where the level changes: 0.1 raised, 1 high, 10 severe
            // (the levels the trefoil's color used to show). The caret is the average over one orbit, the stock
            // Radiation panel's second number.
            if (double.IsFinite(_doseMsvH))
            {
                int lvl = _doseMsvH < 0.1 ? 0 : _doseMsvH < 1 ? 1 : _doseMsvH < 10 ? 2 : 3;
                Rgb col = lvl switch { 0 => Ink, 1 => Charge, 2 => Nose, _ => Warn };
                float y = _aBL.Y - MeterRadY * _ts;
                string dose = _doseMsvH < 1 ? _doseMsvH.ToString("F2", CultureInfo.InvariantCulture) : _doseMsvH < 10 ? _doseMsvH.ToString("F1", CultureInfo.InvariantCulture) : _doseMsvH.ToString("F0", CultureInfo.InvariantCulture);
                float wn = _p.Text(new Vector2(x0, y), dose, col, 1f, 12f * _ts);
                _p.Text(new Vector2(x0 + wn + 4f * _ts, y), "mSv/h", Dim, 1f, 10.5f * _ts);
                float X(double v) => bx + (float)Math.Clamp((Math.Log10(Math.Max(v, 1e-6)) + 2.0) / 4.0, 0.0, 1.0) * len;
                _p.Line(new Vector2(bx, y), new Vector2(bx + len, y), Dim, 0.6f);
                if (_doseMsvH > 0.01) _p.Line(new Vector2(bx, y), new Vector2(X(_doseMsvH), y), col, 1f, 2.2f);
                _p.Line(new Vector2(bx, y - 4f * _ts), new Vector2(bx, y + 4f * _ts), Dim, 0.8f);
                Mark(X(0.1), y, Charge, 5f, "0.1", "RAISED");
                Mark(X(1.0), y, Nose, 5f, "1", "HIGH");
                Mark(X(10.0), y, Warn, 6f, "10", "SEVERE");
                if (double.IsFinite(_orbitDoseMsvH) && _orbitDoseMsvH > 0.0)
                {
                    Caret(X(_orbitDoseMsvH), y);
                    if (named) _p.Text(new Vector2(x0, y + 16f * _ts), "ORBIT AVG " + DoseRateText(_orbitDoseMsvH), Dim, 1f, 9.5f * _ts);
                }
            }
        }

        _ts = _ts0 * Settings.PanelScale("br"); lh = 21f * _ts;
        // Bottom right: the stages as a strip of KSA's own symbols. The next one is white and bracketed. The strip is
        // all there is while the panel is collapsed. Expanded (the triangle after its title: Rhen, 2026-12-06, "for the
        // debris and the stages markers lets make them expandable menus with an up pointing triangle to collapse and a
        // down triangle to expand"), it also has each stage's number, SEQUENCE and STAGE, and the figures of the stage
        // under the pointer or else the next (StageDetail). Until then those showed under the pointer.
        if (Shown("br") && _stages.Count > 0)
        {
            Plate("br");
            bool named = Settings.StagesOpen || ForceNames;      // (ForceNames: the test scenario's pictures show everything)
            float ic = 17f * _ts, ig = 2f * _ts, gg = 15f * _ts, width = MathF.Min(260f * _ts, _w * 0.3f);
            float xr = _aBR.X - g, x0 = xr - width, yb = _aBR.Y - ic / 2f - 1f;
            float Wd(Stage s) => Math.Max(1, s.Icons.Count) * ic + (Math.Max(1, s.Icons.Count) - 1) * ig;
            int next = _stages.FindIndex(s => !s.Activated);
            if (next < 0) next = _stages.Count;
            float anim = (float)Math.Clamp(1.0 - (_clock - _stageAnimAt) / 0.32, 0.0, 1.0);
            anim = anim * anim * (3f - 2f * anim);
            float x = x0 + 46f * _ts;                      // the next stage always starts here
            Stage? pointed = null;
            for (int i = next - 1; i >= 0; i--) x -= Wd(_stages[i]) + gg;
            if (next > 0) x += anim * (Wd(_stages[next - 1]) + gg);
            for (int i = 0; i < _stages.Count; i++)
            {
                Stage s = _stages[i];
                float wg = Wd(s);
                bool isNext = i == next;
                float a = (i < next ? 0.25f : isNext ? 1f : 0.6f) * MathF.Min(Math.Clamp((x + wg - x0) / (30f * _ts), 0f, 1f), Math.Clamp((xr - (x + wg / 2f)) / (26f * _ts), 0f, 1f));
                if (a > 0.02f)
                {
                    for (int j = 0; j < Math.Max(1, s.Icons.Count); j++)
                    {
                        Vector2 min = new(x + j * (ic + ig), yb - ic / 2f);
                        if (j < s.Icons.Count && s.Icons[j] is { } tex) _p.Image(tex, min, min + new Vector2(ic, ic), isNext ? Ink : Dim, a);
                        else _p.Circle(min + new Vector2(ic, ic) / 2f, ic * 0.22f, isNext ? Ink : Dim, a);   // an action with no symbol of its own
                    }
                    if (isNext)
                    {
                        Vector2 b0 = new(x - 5f * _ts, yb - ic / 2f - 5f * _ts), b1 = new(x + wg + 5f * _ts, yb + ic / 2f + 5f * _ts);
                        float c = 4f * _ts;
                        foreach (var (px, py, sx, sy) in new[] { (b0.X, b0.Y, 1, 1), (b1.X, b0.Y, -1, 1), (b0.X, b1.Y, 1, -1), (b1.X, b1.Y, -1, -1) })
                        {
                            _p.Line(new Vector2(px + sx * c, py), new Vector2(px, py), Ink, a);
                            _p.Line(new Vector2(px, py), new Vector2(px, py + sy * c), Ink, a);
                        }
                    }
                    if (named) _p.Text(new Vector2(x + wg / 2f, yb - ic / 2f - 14f * _ts), s.Number.ToString(CultureInfo.InvariantCulture), isNext ? Ink : Dim, a, 10f * _ts, 0.5f);
                    if (_mouse.X >= x - gg / 2f && _mouse.X <= x + wg + gg / 2f && MathF.Abs(_mouse.Y - yb) <= ic) pointed = s;
                }
                x += wg + gg;
            }
            // firing a stage goes the way the game's own key does: as a queued input, applied where the game applies its own
            Action fire = () => InputEvents.VehicleInputBuffer.Add(new InputEvents.VehicleInputData { Vehicle = _v, Action = InputAction.CameraUp, KeyAction = Brutal.GlfwApi.GlfwKeyAction.Release });
            Vector2 by = new(xr, yb - ic / 2f - 38f * _ts);
            if (next < _stages.Count)
            {
                _hits.Add(new Hit("stage:strip", new Vector2(x0, yb - ic), new Vector2(xr, yb + ic), fire));
                if (named)
                {
                    float bw = Button(by, "STAGE", true, "stage:fire", fire);
                    _p.Text(by + new Vector2(-bw - 8f * _ts, 0), "SEQUENCE", Dim, 1f, 10.5f * _ts, 1f);
                }
            }
            if (named) StageDetail(pointed ?? (next < _stages.Count ? _stages[next] : _stages[^1]), xr, by.Y - 26f * _ts);
        }
    }

    /// <summary>
    /// While the stages panel is expanded (under the pointer only until 2026-12-06; the owner, 2026-11-28: "resource
    /// group windows or stage details should only show up with a mouse over highlight", and then the panel got its
    /// collapse triangle): what the stock staging list says of one stage, the one under the
    /// pointer or else the next. Its delta-v, thrust to weight and Isp; the air or vacuum figures, switched with
    /// the stock list's own change (SequenceOp.SetEnvironment); the craft's total delta-v; and two chips.
    /// RES opens the stock Resource Groups window, which in flight only the stock staging list could open.
    /// EDIT opens the stock staging list itself, for what only it does: dragging stages and parts into a new
    /// order. The rows run upwards from <paramref name="y"/>, right-aligned on <paramref name="xr"/>.
    /// </summary>
    private void StageDetail(Stage s, float xr, float y)
    {
        PartTree parts = _v.Parts;
        ReadOnlySpan<Sequence> seqs = parts.SequenceList.Sequences;
        ReadOnlySpan<SequencePerformance> perf = parts.PerformanceSequences.PerformanceSequences;
        int i = s.Index < seqs.Length && seqs[s.Index].Number == s.Number ? s.Index : -1;
        for (int k = 0; i < 0 && k < seqs.Length; k++) if (seqs[k].Number == s.Number) i = k;

        float bx = xr;
        bx -= Button(new Vector2(bx, y), "EDIT", StockStaging, "stage:edit", () => StockStaging = !StockStaging) + 6f * _ts;
        Button(new Vector2(bx, y), "RES", ResourceGroupsPanel.IsOpen, "stage:res", ResourceGroupsPanel.Toggle);
        y -= 24f * _ts;
        float tw = _p.Text(new Vector2(xr, y), Speed(parts.PerformanceSequences.TotalDeltaV), Ink, 1f, 11.5f * _ts, 1f);
        _p.Text(new Vector2(xr - tw - 7f * _ts, y), "TOTAL dV", Dim, 1f, 10f * _ts, 1f);
        if (i < 0 || i >= perf.Length) return;

        SequencePerformance p = perf[i];
        y -= 18f * _ts;
        float x = xr;
        void Pair(string key, string val)
        {
            x -= _p.Text(new Vector2(x, y), val, Ink, 1f, 11.5f * _ts, 1f) + 5f * _ts;
            x -= _p.Text(new Vector2(x, y), key, Dim, 1f, 10f * _ts, 1f) + 12f * _ts;
        }
        if (p.Isp > 0f) Pair("ISP", p.Isp.ToString("F0", CultureInfo.InvariantCulture) + " s");
        if (p.Twr > 0f) Pair("TWR", p.Twr.ToString("F2", CultureInfo.InvariantCulture));
        Pair("dV", Speed(p.DeltaV));
        y -= 24f * _ts;
        Sequence seq = seqs[i];
        bool atm = seq.Environment == PerformanceEnvironment.Atmospheric;
        float ew = Button(new Vector2(xr, y), atm ? "ATM" : "VAC", true, "stage:env", () =>
            InputEvents.SequenceChangeBuffer.Add(new InputEvents.SequenceChangeData
            {
                Operation = InputEvents.SequenceOp.SetEnvironment, PartTree = parts, SequenceList = parts.SequenceList, Sequence = seq,
                Environment = atm ? PerformanceEnvironment.Vacuum : PerformanceEnvironment.Atmospheric,
            }));
        _p.Text(new Vector2(xr - ew - 8f * _ts, y), "STAGE " + s.Number.ToString(CultureInfo.InvariantCulture), Ink, 1f, 10.5f * _ts, 1f);
    }

    // =====================================================================================================
    /// <summary>What does not need reading sixty times a second: tanks, stages, coming events, the radiation dose.</summary>
    private void Gather()
    {
        PartTree parts = _v.Parts;

        // tanks: one row per substance, as the stock resources panel sums them, then the batteries
        foreach (Tank t in _tanks.Values) { t.Seen = false; }
        var mass = new Dictionary<string, (float Mass, float Stored, float Capacity, Rgb? Col)>();
        var order = new List<string>();
        // Not the crew's air, water, food and scrubbers: the stock panel lists those apart as life support, and
        // a flight display has room for what the engines and thrusters burn.
        var life = new HashSet<Mole>();
        foreach (KSA.Tank tank in parts.Tanks.Modules)
            if (tank.RoleAffinity.IsLifeSupportOnly())
                foreach (Mole mole in tank.Moles) life.Add(mole);
        foreach (Habitat habitat in parts.Modules.Get<Habitat>()) { life.Add(habitat.Food); life.Add(habitat.Canisters); }
        foreach (var ms in parts.Moles.ModulesAndStates)
        {
            if (life.Contains(ms.Module)) continue;
            SubstancePhase phase = ms.Module.SubstancePhase;
            string name = phase.Name;
            float m = ms.State.Mass;
            if (!mass.TryGetValue(name, out var sum)) { order.Add(name); sum = (0f, 0f, 0f, phase.Substance.UiColor is { } uc ? Rgb.From(uc) : null); }
            mass[name] = (sum.Mass + m, sum.Stored + ms.Module.GetStoredVolume(m), sum.Capacity + ms.Module.ContainerVolume, sum.Col);
        }
        _tankRows.Clear();
        order.Sort((a, b) => mass[b].Mass.CompareTo(mass[a].Mass));     // the biggest first: only five arcs fit
        for (int i = 0; i < order.Count; i++)
        {
            var sum = mass[order[i]];
            if (sum.Capacity <= 0f) continue;
            Tank t = TankFor(order[i], sum.Col ?? TankColours[i % TankColours.Length]);
            Update(t, sum.Mass, Math.Clamp(sum.Stored / sum.Capacity, 0f, 1f), Mass(sum.Mass));
        }
        float charge = 0f, capacity = 0f;
        bool battery = false;
        foreach (var bs in parts.Batteries.ModulesAndStates) { battery = true; charge += bs.State.Charge.Value(); capacity += bs.Module.MaximumCapacity.Value(); }
        if (battery && capacity > 0f)
        {
            Tank t = TankFor("Charge", Charge);
            // What is coming in (panels, generators) against what is going out, as the game's own parts report
            // it. Draining: how long the charge lasts at this rate. Charging: how fast.
            float supply = 0f, draw = 0f;
            foreach (var st in parts.SolarPanels.States) if (float.IsFinite(st.Produced.Value())) supply += st.Produced.Value();
            foreach (var st in parts.Generators.States) if (float.IsFinite(st.Produced.Value())) supply += st.Produced.Value();
            foreach (var st in parts.PowerConsumers.States) if (float.IsFinite(st.Consumed.Value())) draw += st.Consumed.Value();
            float net = supply - draw;
            string note = net < -0.5f ? "  " + Dur(charge / -net) + " left"
                : net > 0.5f && charge < capacity * 0.995f ? "  +" + (net >= 1000f ? (net / 1000f).ToString("F1", CultureInfo.InvariantCulture) + " kW" : net.ToString("F0", CultureInfo.InvariantCulture) + " W")
                : "";
            Update(t, charge, Math.Clamp(charge / capacity, 0f, 1f), (charge >= 3.6e6f ? (charge / 3.6e6f).ToString(charge >= 3.6e7f ? "F0" : "F1", CultureInfo.InvariantCulture) + " kWh" : (charge / 3600f).ToString("F0", CultureInfo.InvariantCulture) + " Wh") + note);
        }
        // Only five arcs fit. With more substances than that, the batteries still take the fifth, so the charge
        // never drops out of sight behind a minor propellant.
        int ci = _tankRows.FindIndex(t => t.Name == "Charge");
        if (ci > 4) { Tank ct = _tankRows[ci]; _tankRows.RemoveAt(ci); _tankRows.Insert(4, ct); }
        foreach (string gone in _tanks.Where(kv => !kv.Value.Seen).Select(kv => kv.Key).ToList()) _tanks.Remove(gone);

        // stages
        _stages.Clear();
        ReadOnlySpan<Sequence> sequences = parts.SequenceList.Sequences;
        for (int i = 0; i < sequences.Length; i++)
        {
            Sequence seq = sequences[i];
            if (seq.Parts.IsEmpty) continue;
            var stage = new Stage { Number = seq.Number, Index = i, Activated = seq.Activated };
            ReadOnlySpan<Part> sp = seq.Parts;
            for (int k = 0; k < sp.Length && stage.Icons.Count < 6; k++)
                foreach (ISequenced module in sp[k].GetSubtreeSequencedModules())
                {
                    if (module.Sequence != seq.Number || stage.Icons.Count >= 6) continue;
                    stage.Icons.Add(IconFor(module, sp[k]));
                }
            _stages.Add(stage);
        }
        int nextNow = parts.SequenceList.GetNextSequenceNumber();
        if (_lastNext != int.MinValue && nextNow != _lastNext) _stageAnimAt = _clock;
        _lastNext = nextNow;

        // coming events
        _events.Clear();
        UniverseTime nowT = Universe.GetElapsedTime();
        // A craft whose path meets the ground (an aircraft, a rocket before it has an orbit) has an apoapsis too, and
        // in level flight it is the craft's own height: its time jumped between "now" and a whole turn away with
        // every small rise and fall, the line came and went, and the group's black with it (Rhen, 2026-12-04: "it keeps
        // flickering for aircraft that are moving slow"). So on such a path the apoapsis is listed only while it is
        // ahead (under half a turn off; past it the next one is under the ground) and well above the craft: on at
        // 1.5 km above, off at 1 km, so it cannot flutter about one height. An orbit clear of the ground always lists it.
        if (_v.Orbit.PeriapsisAltitude > 0.0) _apListed = true;
        else
        {
            // (both from the body's middle. NavBallData.Altitude is the height over the ground under the craft: against
            // it the apoapsis of a craft standing on a runway 3.6 km up was "3.6 km above", and the line still came and went.)
            double above = _v.Orbit.Apoapsis - _v.Orbit.StateVectors.PositionCci.Length();
            bool ahead = _v.NextApoapsisTime.Seconds() - nowT.Seconds() < 0.5 * _v.Orbit.Period;
            if (!ahead || above < 1000.0) _apListed = false; else if (above > 1500.0) _apListed = true;
        }
        if (_apListed && _v.Orbit.ApoapsisAltitude > 1.0 && !_v.NextApoapsisTime.IsEndOfTime()) _events.Add(new Event("AP", Dist(_v.Orbit.ApoapsisAltitude), Pro, _v.NextApoapsisTime));
        bool impact = _v.FlightPlan.FirstPatch?.EndTransition == PatchTransition.Impact;
        if (_v.Orbit.PeriapsisAltitude > 1.0 && !impact && !_v.NextPeriapsisTime.IsEndOfTime()) _events.Add(new Event("PE", Dist(_v.Orbit.PeriapsisAltitude), Pro, _v.NextPeriapsisTime));
        if (_v.Target is { } target && _v.FlightPlan.TryFindNextClosestApproach(target, nowT) is { } ca) _events.Add(new Event("CA", Dist(ca.ClosestDistance), Tgt, ca.GameTime));
        // The next change of body (the stock Game Time panel's third warp button, WarpToEvent.NextPatchEvent):
        // leaving this body's sphere of influence, or entering another's. The value is the body the path goes to.
        if (!_v.NextPatchEventTime.IsEndOfTime() && _v.FlightPlan.Patches.Count > 0)
        {
            bool escape = _v.FlightPlan.Patches[0].EndTransition == PatchTransition.Escape;
            string to = _v.FlightPlan.Patches.Count > 1 && _v.FlightPlan.Patches[1].Orbit.Parent is Astronomical next ? next.Id.ToUpperInvariant() : "";
            _events.Add(new Event(escape ? "ESCAPE" : "ENCOUNTER", to, Rad, _v.NextPatchEventTime));
        }
        _events.Sort((a, b) => a.At.CompareTo(b.At));

        // radiation, summed the way the stock dose gauge sums it
        if (_v.Parent is { } parent)
        {
            double3 posEcl = _v.GetPositionEcl();
            DoseRates rates = Radiation.ComputeDoseRates(parent, _v.GetPositionCci(), posEcl);
            SievertsPerSecond total = rates.Total + ParticleEvents.ComputeDoseRate(posEcl, parent, rates.StarExposure, Universe.GetElapsedSeconds(), _doseTerms);
            _doseMsvH = total / new SievertsPerSecond(1.0) * 3.6e6;
            // and averaged over one time round the orbit, the stock panel's ORBIT AVERAGE (Program.UpdateGauges)
            try
            {
                OrbitDose od = Radiation.ComputeOrbitDoseRates(_v, _orbitDoseCache);
                _orbitDoseMsvH = od.Status == OrbitDoseStatus.Averaged
                    ? (od.Rates.Total + ParticleEvents.ComputeDoseRate(posEcl, null, od.Rates.StarExposure, Universe.GetElapsedSeconds(), _doseTerms)) / new SievertsPerSecond(1.0) * 3.6e6
                    : double.NaN;
            }
            catch (Exception e) { _orbitDoseMsvH = double.NaN; Log.ErrorOnce("orbit dose", e); }
        }
    }

    private Tank TankFor(string name, Rgb col)
    {
        if (!_tanks.TryGetValue(name, out Tank? t)) _tanks[name] = t = new Tank { Name = name, Mass = float.NaN };
        t.Col = col; t.Seen = true;
        _tankRows.Add(t);
        return t;
    }

    private void Update(Tank t, float mass, float frac, string amount)
    {
        // a tank whose level is moving is drawn bright for a few seconds; a steady one dims
        if (!float.IsNaN(t.Mass) && MathF.Abs(mass - t.Mass) > MathF.Max(1e-4f, MathF.Abs(t.Mass) * 2e-5f)) t.ChangedAt = _clock;
        t.Mass = mass; t.Frac = frac; t.Amount = amount;
    }

    /// <summary>The symbol the stock staging list gives an action (SequenceList.GetActionIcon, which is private).</summary>
    private static ImTextureRef? IconFor(ISequenced module, Part part)
    {
        TextureReference? tex = module switch
        {
            EngineController engine => engine.Rockets.Any(r => r is SolidRocket) ? StagingIcons.SolidEngine : StagingIcons.LiquidEngine,
            Decoupler => part.Template.HasEditorTag(EditorTag.Radial) ? StagingIcons.DecoupleV : StagingIcons.DecoupleH,
            _ => null,
        };
        return tex?.ImguiTextureRef;
    }

    // =====================================================================================================
    // ---------- the crew ----------
    /// <summary>Which two kittens the game's two face cameras are on. Private in the game, so read by name; without it the first two are assumed.</summary>
    private static readonly System.Reflection.FieldInfo? CrewScroll =
        typeof(CrewPortraitPanel).GetField("_scrollOffset", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
    private readonly List<(KittenRosterEntryData Kitten, IVASeat? Seat, KittenEva? Eva)> _crew = new();
    /// <summary>The crew panel's two meters, in its own units from its bottom left corner: where each bar starts, how long it is, and how far up the g-load's and the radiation's lines are.</summary>
    private const float MeterX = 102f, MeterLen = 203f, MeterGY = 76f, MeterRadY = 29f;
    private int _crewSel;
    private static readonly Rgb Black = new(0, 0, 0);
    private KittenRosterEntryData? _seatPick;

    /// <summary>
    /// The crew, in place of the stock Crew Portraits panel: each kitten's live face camera cut to a circle,
    /// right of the g-load and radiation meters they share (bottom left; above them until 2026-12-06). The game goes on running the two face cameras
    /// whether or not its own panel is shown (CrewPortraitPanel.Update, from Program), so the HUD only draws
    /// their pictures. At rest a portrait has a thin ring and nothing else; the ring takes a colour, and a line
    /// of text appears under it, only for a kitten in trouble (or on a spacewalk, where the suit's time left
    /// always shows). Expanded (the triangle after CREW on the bar; under the pointer until 2026-12-06): the name,
    /// the radiation doses, the life support, and EVA and MOVE, which do what the stock buttons do. The owner asked for the kitten camera to be kept (2026-11-27).
    /// </summary>
    private void Crew()
    {
        if (!Open("bl")) { _crew.Clear(); _seatPick = null; return; }
        _ts = _ts0 * Settings.PanelScale("bl");      // the crew belongs to the bottom-left group, and is its size
        Measure("bl");                                // and shares its black, drawn before the g-load bar (CornersBody)
        try { CrewBody(); }
        finally { PlateEnd(); _ts = _ts0; }
    }

    private void CrewBody()
    {
        _crew.Clear();
        if (_v is KittenEva walker)
        {
            if (Universe.KittenRoster.Find(walker.Id) is { } w) _crew.Add((w, null, walker));
        }
        else
            foreach (IVASeat s in _v.Crew)
                if (s.AssignedKittenHash != default && Universe.KittenRoster.Find(s.AssignedKittenHash) is { } k) _crew.Add((k, s, null));
        if (_crew.Count == 0) { _seatPick = null; return; }

        bool cams = GameSettings.ShowCrewPortraitCameras(), named = Settings.CrewOpen || ForceNames;
        int scroll = 0;
        try { if (CrewScroll?.GetValue(null) is int so) scroll = Math.Clamp(so, 0, Math.Max(0, _crew.Count - 2)); }
        catch { /* the game renamed it: the first two are shown */ }
        int shown = Math.Min(2, _crew.Count);
        float d = 64f * _ts, r = d * 0.5f, gap = 14f * _ts, lh = 16f * _ts;
        // right of the two meters (CornersBody) and centred on their height: Rhen, 2026-12-06, "moving the cat preview
        // camera to the right of the status bar". Until then the portraits stood above the meters.
        float x0 = _aBL.X + (MeterX + MeterLen + 33f) * _ts, yc = _aBL.Y - 50f * _ts;
        // What the expanded panel adds is a block of its own above the meters and the portraits, from the panel's left
        // edge, with a thin line under it. The block has one height whatever is in it (the name, five lines of dose,
        // then EVA and MOVE, with why EVA is refused beside them), so the panel does not change size as its words do.
        // It was right of the portraits and above them while it showed only under the pointer, which left the black
        // an empty corner once it had to cover it.
        float yHover = _aBL.Y - 247f * _ts, xd = _aBL.X, xCol = xd + 190f * _ts;
        UniverseTime now = Universe.GetElapsedTime();
        _crewSel = Math.Clamp(_crewSel, scroll, scroll + shown - 1);
        // (the bottom-left group's black is under the portraits and their status lines: Plate, Settings.CrewBacking)

        for (int i = 0; i < shown; i++)
        {
            var (kitten, seat, eva) = _crew[scroll + i];
            Vector2 c = new(MathF.Round(x0 + r + i * (d + gap)), MathF.Round(yc));
            if (Vector2.Distance(_mouse, c) < r + 6f * _ts) _crewSel = scroll + i;
            if (cams) _p.ImageRound(Program.GetCrewPortraitViewport(i).ImGuiTexture, c, r);
            else { _p.Disc(c, r, Pen.Shadow, 0.6f); Head(c, r * 0.5f, Ink); }

            string status = ConditionText(kitten, now, out ConditionLine line);
            Rgb ring = Dim;
            bool marked = true;
            if (kitten.Kia || line.Status == ConditionLineStatus.Dead) { status = "LOST"; ring = Warn; }
            else if (line.Status == ConditionLineStatus.Shown && (eva is null || (int)line.Rung > 1)) ring = (int)line.Rung >= 3 ? Warn : Charge;
            else if (eva is not null)
            {
                LifeSupportForecast f = eva.LifeSupportForecast;
                status = SuitText(f);
                ring = f.Level switch { LifeSupportLevel.Ok => Sky, LifeSupportLevel.Low => Charge, _ => Warn };
            }
            else { status = ""; marked = false; }
            _p.Circle(c, r + 2.5f * _ts, ring, marked ? 1f : 0.55f, marked ? 1.6f : 0f);
            // over the meters, one line each, from the panel's left edge: only a kitten in trouble (or on a spacewalk) has one
            if (status.Length > 0) _p.Text(new Vector2(_aBL.X, _aBL.Y - (MeterGY + 28f) * _ts - i * 12f * _ts), status.ToUpperInvariant(), ring, 1f, 9.5f * _ts);
            if (named && shown > 1 && scroll + i == _crewSel)
            {
                float b = r + 7f * _ts, q = 6f * _ts;
                foreach (var (sx, sy) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
                {
                    Vector2 corner = c + new Vector2(sx * b, sy * b);
                    _p.Line(corner, corner - new Vector2(sx * q, 0), Ink, 0.9f);
                    _p.Line(corner, corner - new Vector2(0, sy * q), Ink, 0.9f);
                }
            }
        }

        // Life support, for the craft the kittens are in: how long the air, the water, the food and the
        // scrubber last. At rest it is silent unless one is running short, then it names that one and its
        // time on a line under the portraits. Expanded, all four show, beside the name.
        LifeSupportForecast supply = default;
        bool life = false;
        if (_v is not KittenEva && Universe.Rules.LifeSupport) { supply = _v.LifeSupportForecast; life = supply.Kittens > 0; }
        static Rgb LevelColour(LifeSupportLevel level) => level switch { LifeSupportLevel.Ok => Ink, LifeSupportLevel.Low => Charge, _ => Warn };
        static string Lasting(UniverseTime left)
        {
            double seconds = LifeSupportForecast.ToSeconds(left);
            return double.IsPositiveInfinity(seconds) ? "" : seconds <= 0.0 ? "OUT" : Dur(seconds);
        }
        if (life && !named && supply.Level != LifeSupportLevel.Ok)
            _p.Text(new Vector2(_aBL.X, _aBL.Y - (MeterGY + 28f) * _ts - shown * 12f * _ts), (supply.LimitName + " " + Lasting(supply.LevelRemaining)).ToUpperInvariant(), LevelColour(supply.Level), 1f, 9.5f * _ts);

        float xr = x0 + shown * (d + gap) + 4f * _ts;
        if (!named)
        {
            if (_crew.Count > shown) _p.Text(new Vector2(xr, yc), "+" + (_crew.Count - shown).ToString(CultureInfo.InvariantCulture), Dim, 1f, 11f * _ts);
            _seatPick = null;
            return;
        }

        // expanded: the kitten the pointer was last on
        {
            _p.Line(new Vector2(xd, _aBL.Y - 131f * _ts), new Vector2(x0 + shown * (d + gap) - gap + 4f * _ts, _aBL.Y - 131f * _ts), Ink, 0.24f);
            var (kitten, seat, _) = _crew[_crewSel];
            float y = yHover;
            _p.Text(new Vector2(xd, y), kitten.Name.ToUpperInvariant(), Ink, 1f, 11f * _ts);
            y += lh;
            if (Universe.Rules.Radiation)
            {
                Sieverts acute = kitten.GetAcuteDose(now);
                _p.Text(new Vector2(xd, y), "ACUTE " + DoseText(acute), DoseColour(acute), 1f, 10.5f * _ts);
                y += lh;
                // the stock tooltip's detail (CrewPortraitPanel.DrawAcuteDose): what is coming in less what heals,
                // and how long until the next threshold at that rate
                double inMsvH = kitten.DoseRate / new SievertsPerSecond(1.0) * 3.6e6;
                double netMsvH = (kitten.DoseRate - kitten.GetAcuteDoseHealingRate(now)) / new SievertsPerSecond(1.0) * 3.6e6;
                _p.Text(new Vector2(xd, y), "NET " + (netMsvH >= 0 ? "+" : "") + DoseRateText(netMsvH), Dim, 1f, 9.5f * _ts);
                y += lh;
                _p.Text(new Vector2(xd, y), "TAKING IN " + DoseRateText(inMsvH), Dim, 1f, 9.5f * _ts);
                y += lh;
                Sieverts next = kitten.NextAcuteDoseThreshold;
                double toNext = Radiation.ComputeTimeToAcuteDose(acute, kitten.DoseRate, kitten.AcuteDoseHalfLife, next);
                if (double.IsFinite(toNext) && toNext > 0)
                {
                    _p.Text(new Vector2(xd, y), (next < Radiation.LETHAL_ACUTE_DOSE ? "SICK IN " : "LETHAL IN ") + Dur(toNext), next < Radiation.LETHAL_ACUTE_DOSE ? Charge : Warn, 1f, 10f * _ts);
                    y += lh;
                }
                _p.Text(new Vector2(xd, y), "LIFETIME " + DoseText(kitten.LifetimeDose), DoseColour(kitten.LifetimeDose), 1f, 10.5f * _ts);
                y += lh;
            }
            if (life && _seatPick is null)
            {
                float lx = xCol, ly = yHover + lh;
                _p.Text(new Vector2(lx, ly - lh), "LIFE SUPPORT", Dim, 1f, 9f * _ts);
                foreach (var (what, left) in new[] { ("AIR", supply.AirRemaining), ("WATER", supply.WaterRemaining), ("FOOD", supply.FoodRemaining), ("CO2", supply.ScrubberRemaining) })
                {
                    string lasts = Lasting(left);
                    if (lasts.Length == 0) continue;                 // the craft carries none of it to run out of
                    _p.Text(new Vector2(lx, ly), what, Dim, 1f, 9.5f * _ts);
                    _p.Text(new Vector2(lx + 46f * _ts, ly), lasts, LevelColour(supply.GetSupplyLevel(left)), 1f, 10.5f * _ts);
                    ly += lh;
                }
            }
            if (seat is not null)
            {
                Vehicle craft = _v;
                var hash = seat.AssignedKittenHash;
                EvaCheck evaCheck = craft.CheckEva(kitten, seat);
                bool ready = evaCheck == EvaCheck.Ready;
                List<IVASeat> free = Vehicle.FindEmptySeatsInZone(craft.Parts, seat);
                bool canMove = free.Count > 0 && !kitten.Condition.IsIncapacitated(now);
                bool picking = canMove && ReferenceEquals(_seatPick, kitten);
                y += 5f * _ts;
                float bx = xd;
                bx += Chip(new Vector2(bx, y), "EVA", ready, false, "crew:eva", () => EVADoor.PerformEvaForSeat(craft, seat)) + 6f * _ts;
                bx += Chip(new Vector2(bx, y), "MOVE", canMove, picking, "crew:move", () => _seatPick = ReferenceEquals(_seatPick, kitten) ? null : kitten) + 14f * _ts;
                // why the EVA chip is faint, in the stock tooltip's words (EvaSuit.GetRefusalTooltip)
                if (!ready)
                    _p.Text(new Vector2(bx, y), evaCheck == EvaCheck.NoSuitSupply ? "NO EVA: NO AIR OR CO2 CANISTERS FOR THE SUIT" : "NO EVA: TOO UNWELL", Charge, 1f, 9.5f * _ts);
                if (picking)
                {
                    // the free seats, in the second column, where the life support was
                    float sy = yHover, sx = xCol;
                    _p.Text(new Vector2(sx, sy), "MOVE TO", Dim, 1f, 9.5f * _ts);
                    for (int j = 0; j < free.Count && j < 5; j++)
                    {
                        sy += lh;
                        IVASeat to = free[j];
                        float wn = _p.Text(new Vector2(sx, sy), SeatName(craft.Parts, to).ToUpperInvariant(), Ink, 0.85f, 10.5f * _ts);
                        _hits.Add(new Hit("crew:seat:" + j.ToString(CultureInfo.InvariantCulture), new Vector2(sx - 3f, sy - 8f * _ts), new Vector2(sx + wn + 3f, sy + 8f * _ts),
                            () => { Vehicle.MoveCrew(craft.Parts, hash, to); _seatPick = null; }));
                    }
                }
            }
            if (_crew.Count > shown)
            {
                // more kittens than the game has face cameras: step the two cameras along the crew
                float ay = yc - r - 16f * _ts, ax = x0;
                int max = _crew.Count - shown, at = scroll;
                ax += Chip(new Vector2(ax, ay), "<", at > 0, false, "crew:prev", () => CrewScroll?.SetValue(null, at - 1)) + 4f * _ts;
                ax += Chip(new Vector2(ax, ay), ">", at < max, false, "crew:next", () => CrewScroll?.SetValue(null, at + 1)) + 8f * _ts;
                _p.Text(new Vector2(ax, ay), string.Create(CultureInfo.InvariantCulture, $"{at + 1}-{at + shown} OF {_crew.Count}"), Dim, 1f, 9.5f * _ts);
            }
        }
    }

    /// <summary>A small outlined word that can be clicked, drawn from its left edge. Faint, and not clickable, when it cannot be used now.</summary>
    private float Chip(Vector2 left, string s, bool enabled, bool on, string id, Action act)
    {
        float w = MathF.Round(_p.TextWidth(s, 10.5f * _ts) + 12f * _ts), hh = MathF.Round(20f * _ts);
        Vector2 min = new(MathF.Round(left.X), MathF.Round(left.Y - hh / 2)), max = min + new Vector2(w, hh);
        _p.Rect(min, max, on ? Ink : Dim, !enabled ? 0.25f : on ? 0.95f : 0.55f);
        _p.Text((min + max) * 0.5f, s, on ? Ink : Dim, enabled ? 1f : 0.4f, 10.5f * _ts, 0.5f);
        if (enabled) _hits.Add(new Hit(id, min, max, act));
        return w;
    }

    /// <summary>A kitten's head in outline, for when the game's face cameras are switched off in its settings.</summary>
    private void Head(Vector2 c, float r, Rgb col)
    {
        _p.Circle(c, r, col, 0.9f);
        foreach (float sx in new[] { -1f, 1f })
        {
            Vector2 tip = c + new Vector2(sx * 0.8f * r, -1.5f * r);
            _p.Line(c + new Vector2(sx * 0.93f * r, -0.38f * r), tip, col, 0.9f);
            _p.Line(tip, c + new Vector2(sx * 0.22f * r, -0.98f * r), col, 0.9f);
        }
    }

    // The game writes these into a span on the stack, which a lambda may not hold, so each is its own small method.
    private static string ConditionText(KittenRosterEntryData kitten, UniverseTime now, out ConditionLine line)
    {
        Span<char> buffer = stackalloc char[160];
        var sb = new Core.SpanBuilder(buffer);
        line = KittenConditionUi.Format(kitten, now, ref sb);
        return sb.Written.ToString();
    }

    private static string SuitText(LifeSupportForecast forecast)
    {
        if (forecast.Outside == OutsideAir.Breathable) return "Outside air";
        Span<char> buffer = stackalloc char[96];
        var sb = new Core.SpanBuilder(buffer);
        sb.Append("Suit ".AsSpan());
        LifeSupportForecast.AppendSpan(ref sb, forecast.LevelRemaining);
        return sb.Written.ToString();
    }

    private static string DoseRateText(double mSvH) =>
        (Math.Abs(mSvH) < 1 ? mSvH.ToString("F2", CultureInfo.InvariantCulture) : Math.Abs(mSvH) < 10 ? mSvH.ToString("F1", CultureInfo.InvariantCulture) : mSvH.ToString("F0", CultureInfo.InvariantCulture)) + " mSv/h";

    private static string DoseText(Sieverts dose)
    {
        Span<char> buffer = stackalloc char[64];
        return RadiationDoseReference.ToNearest(dose, buffer).ToString();
    }

    private static string SeatName(PartTree tree, IVASeat seat)
    {
        Span<char> buffer = stackalloc char[128];
        var sb = new Core.SpanBuilder(buffer);
        SeatPicker.AppendSeatName(tree, seat, ref sb);
        return sb.Written.ToString();
    }

    /// <summary>Grey well under the dose that brings radiation sickness, amber on the way to it, red past it.</summary>
    private static Rgb DoseColour(Sieverts dose)
    {
        double v = dose.Value(), sick = Radiation.RADIATION_SICKNESS_DOSE.Value();
        return v < 0.25 * sick ? Dim : v < sick ? Charge : Warn;
    }

    // =====================================================================================================
    private static readonly (string Short, string Name, VehicleReferenceFrame Frame, (string Short, string Name, Enum Opt)[] Items)[] Att =
    {
        ("STAR", "Fixed to the stars", VehicleReferenceFrame.EclBody, Array.Empty<(string, string, Enum)>()),
        ("SURF", "Surface", VehicleReferenceFrame.EnuBody, new (string, string, Enum)[]
        {
            ("FWD", "Surface forward", FlightComputerAttitudeTrackTarget.Forward), ("BACK", "Surface backward", FlightComputerAttitudeTrackTarget.Backward),
            ("UP", "Surface upward", FlightComputerAttitudeTrackTarget.Up), ("DOWN", "Surface downward", FlightComputerAttitudeTrackTarget.Down),
        }),
        ("ORBT", "Orbital horizon", VehicleReferenceFrame.Lvlh, new (string, string, Enum)[]
        {
            ("AHEAD", "Horizon ahead", FlightComputerAttitudeTrackTarget.Ahead), ("BEHIND", "Horizon behind", FlightComputerAttitudeTrackTarget.Behind),
            ("RAD OUT", "Radial outward", FlightComputerAttitudeTrackTarget.RadialOut), ("RAD IN", "Radial inward", FlightComputerAttitudeTrackTarget.RadialIn),
        }),
        ("OVEL", "Orbital velocity", VehicleReferenceFrame.VlfBody, new (string, string, Enum)[]
        {
            ("PROGDE", "Prograde", FlightComputerAttitudeTrackTarget.Prograde), ("RETRO", "Retrograde", FlightComputerAttitudeTrackTarget.Retrograde),
            ("NORMAL", "Orbit normal", FlightComputerAttitudeTrackTarget.Normal), ("ANTINML", "Orbit anti-normal", FlightComputerAttitudeTrackTarget.AntiNormal),
            ("OUT", "Velocity outward", FlightComputerAttitudeTrackTarget.Outward), ("IN", "Velocity inward", FlightComputerAttitudeTrackTarget.Inward),
        }),
        ("TGT", "Target", VehicleReferenceFrame.Dock, new (string, string, Enum)[]
        {
            ("TOWARD", "Toward the target", FlightComputerAttitudeTrackTarget.Toward), ("AWAY", "Away from the target", FlightComputerAttitudeTrackTarget.Away),
            ("ANTIVEL", "Against relative velocity", FlightComputerAttitudeTrackTarget.Antivel), ("ALIGN", "Align with the target", FlightComputerAttitudeTrackTarget.Align),
        }),
        ("BURN", "Planned burn", VehicleReferenceFrame.BurnBody, new (string, string, Enum)[]
        {
            ("POS", "Burn direction", FlightComputerAttitudeTrackTarget.PositiveDv), ("NEG", "Against burn direction", FlightComputerAttitudeTrackTarget.NegativeDv),
        }),
    };

    private static readonly (string Name, (string Short, string Name, Enum Opt)[] Items)[] Sets =
    {
        ("ROLL", new (string, string, Enum)[] { ("ANY", "Stop the roll only", FlightComputerRollMode.Decoupled), ("NORM", "Top follows the target", FlightComputerRollMode.Up), ("INVERT", "Top opposite the target", FlightComputerRollMode.Down) }),
        ("PROFILE", new (string, string, Enum)[] { ("STRICT", "Fast, accurate, thirsty", FlightComputerAttitudeProfile.Strict), ("BALNCE", "Balanced", FlightComputerAttitudeProfile.Balanced), ("RELAX", "Slow, loose, frugal", FlightComputerAttitudeProfile.Relaxed) }),
        ("MANUAL THRUST", new (string, string, Enum)[] { ("DIRECT", "Continuous RCS thrust", FlightComputerManualThrustMode.Direct), ("PULSE", "Fine RCS pulses", FlightComputerManualThrustMode.Pulse) }),
    };

    private readonly record struct MenuItem(string Id, string Short, string Name, bool On, bool Off, Action Act);

    // The attitude list's groups that have no marker colour of their own (the owner asked for pastels, 2026-11-27).
    private static readonly Rgb PastelGold = new(0xf2, 0xd9, 0xa0), PastelPeach = new(0xf5, 0xb8, 0xa0), PastelMint = new(0xa8, 0xe6, 0xc8);
    private static readonly Rgb PastelLavender = new(0xc9, 0xb8, 0xf5), PastelTeal = new(0x9f, 0xdc, 0xdc), PastelRose = new(0xf0, 0xb6, 0xd0);
    private static Rgb Mix(Rgb a, Rgb b, float k) => new((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));

    /// <summary>
    /// Every attitude option the stock panels have, as rings of bent words that follow the sphere's rim. The
    /// rings fan out below the sphere, or above it where there is no room below. Each group is a dim title
    /// and its options; the option in force is underlined, one that cannot be used now is faint, and the one
    /// under the pointer shows its plain name beside the pointer. Drawn with the HUD's own pen, not as a
    /// window, so it looks like the rest of the display (the owner's request, 2026-11-27: it "should also
    /// match the arc of the sphere with all of the options").
    /// </summary>
    private void DrawMenu()
    {
        if (!MenuOpen && !SettingsOpen) return;
        bool settings = !MenuOpen;
        float size = 10.5f * _ts, small = 9f * _ts, step = 22f * _ts, gapItem = 10f * _ts, gapGroup = 26f * _ts;
        float r0 = _rs * 1.045f + 25f * _ts + step * 1.45f, half = 38f * Deg;
        float Len(string s, float sz) => _p.BentSpan(s, 1f, sz);

        // ----- what is in it -----
        var groups = new List<(string Title, Rgb Col, List<MenuItem> Rows)>();
        MenuItem Opt(string id, string shortName, string name, Enum opt) => new("menu:" + id, shortName, name, _v.IsSet(opt, false), _v.IsFlightComputerDisabled(opt),
            () => { if (opt is FlightComputerAttitudeTrackTarget) _lastTarget = opt; Send(opt); });
        MenuItem Choice(string id, string shortName, string name, bool on, Action act) => new("menu:" + id, shortName, name, on, false, act);
        if (!settings) groups.Add(("", Dim, new List<MenuItem> { Opt("MANUAL", "MANUAL", "Autopilot off", FlightComputerAttitudeMode.Manual) }));
        if (!settings) foreach (var g in Att)
        {
            var rows = new List<MenuItem>();
            foreach (var it in g.Items) rows.Add(Opt(g.Short + it.Short, it.Short, it.Name, it.Opt));
            rows.Add(Opt(g.Short + "RATE", "RATE", $"Hold rotation rate, {g.Name.ToLowerInvariant()}", g.Frame));
            Rgb col = g.Frame switch { VehicleReferenceFrame.VlfBody => Pro, VehicleReferenceFrame.Dock => Tgt, VehicleReferenceFrame.BurnBody => Mnv, VehicleReferenceFrame.EnuBody or VehicleReferenceFrame.Lvlh => Sky, _ => PastelGold };
            groups.Add((g.Short, col, rows));
        }
        if (!settings) foreach (var s in Sets)
        {
            var rows = new List<MenuItem>();
            foreach (var it in s.Items) rows.Add(Opt(s.Name + it.Short, it.Short, it.Name, it.Opt));
            groups.Add((s.Name == "MANUAL THRUST" ? "THRUST" : s.Name, s.Name switch { "ROLL" => PastelPeach, "PROFILE" => PastelMint, _ => PastelLavender }, rows));
        }
        if (settings)
        {
            // What the keys used to do, and the only way to these now (no keys, the owner's choice 2026-11-27).
            groups.Add(("STYLE", PastelTeal, new List<MenuItem>
            {
                Choice("layoutCraft", "CRAFT", "The navball round the craft", !Settings.Panels, () => { Settings.Panels = false; Settings.Save(); }),
                Choice("layoutPanels", "PANELS", "The navball as a panel of its own", Settings.Panels, () => { Settings.Panels = true; Settings.Save(); }),
                Choice("layoutReset", "RESET", "Every place and size back as it was", false, () => { Settings.ResetPanels(); Settings.Save(); }),
            }));
            groups.Add(("SPHERE", PastelRose, new List<MenuItem>
            {
                Choice("sphereScreen", "STEADY", "Sphere at a steady size", !Settings.VehicleScale, () => { Settings.VehicleScale = false; Settings.Save(); }),
                Choice("sphereVehicle", "VEHICLE", "Sphere at the vehicle's size", Settings.VehicleScale, () => { Settings.VehicleScale = true; Settings.Save(); }),
            }));
            groups.Add(("NAMES", PastelMint, new List<MenuItem>
            {
                Choice("namesHover", "HOVER", "Names only under the pointer", !Settings.NamesShown, () => { Settings.NamesShown = false; Settings.Save(); }),
                Choice("namesAlways", "ALWAYS", "Every name all the time", Settings.NamesShown, () => { Settings.NamesShown = true; Settings.Save(); }),
            }));
            groups.Add(("BARS", PastelLavender, new List<MenuItem>
            {
                Choice("barsOutline", "OUTLINE", "A white line round every bar", Settings.BarOutline, () => { Settings.BarOutline = true; Settings.Save(); }),
                Choice("barsPlain", "PLAIN", "Black bars with no line", !Settings.BarOutline, () => { Settings.BarOutline = false; Settings.Save(); }),
            }));
            groups.Add(("HUD", PastelPeach, new List<MenuItem>
            {
                Choice("hudOff", "OFF", "Back to the stock gauges. The button stays in the screen's corner", false, () => { SettingsOpen = false; Settings.Enabled = false; Settings.Save(); Log.Info("from its button: off"); }),
            }));
        }
        groups.Add(("", Dim, new List<MenuItem> { Choice("close", "CLOSE", "Close this list", false, () => { MenuOpen = false; SettingsOpen = false; }) }));

        // ----- which ring each group goes on: a ring holds what fits in its arc, and outer rings are longer -----
        float GroupLen((string Title, Rgb Col, List<MenuItem> Rows) g)
        {
            float w = g.Title.Length > 0 ? Len(g.Title, small) + gapItem : 0f;
            for (int i = 0; i < g.Rows.Count; i++) w += Len(g.Rows[i].Short, size) + (i > 0 ? gapItem : 0f);
            return w;
        }
        var rings = new List<(List<int> Groups, float Length)>();
        {
            var cur = new List<int>();
            float used = 0f;
            for (int i = 0; i < groups.Count; i++)
            {
                float w = GroupLen(groups[i]), cap = 2f * half * (r0 + rings.Count * step);
                if (cur.Count > 0 && used + gapGroup + w > cap) { rings.Add((cur, used)); cur = new List<int>(); used = 0f; }
                used += (cur.Count > 0 ? gapGroup : 0f) + w;
                cur.Add(i);
            }
            if (cur.Count > 0) rings.Add((cur, used));
        }

        // ----- below the sphere, or above it where the screen has no room below -----
        float rLast = r0 + (rings.Count - 1) * step, reach = rLast + 14f * _ts;
        bool below = _c.Y + reach <= _vpMax.Y - 4f || _c.Y - reach < _vpMin.Y + _top + 4f;
        float ac = below ? 90f * Deg : -90f * Deg, dir = below ? -1f : 1f;
        float widest = 0f;
        for (int k = 0; k < rings.Count; k++) widest = MathF.Max(widest, rings[k].Length / (r0 + k * step));
        float pad = 16f * _ts / r0, edge = widest * 0.5f + pad;
        // no dark band behind the list since 2026-12-05 (Rhen: no black background anywhere on the navball); the two arcs stay
        _p.Arc(_c, r0 - 13f * _ts, ac - edge, ac + edge, Dim, 0.35f);
        _p.Arc(_c, rLast + 13f * _ts, ac - edge, ac + edge, Dim, 0.35f);

        Vector2 dm = _mouse - _c;
        float rm = dm.Length(), am = MathF.Atan2(dm.Y, dm.X);
        string? hoverName = null;
        for (int k = 0; k < rings.Count; k++)
        {
            float r = r0 + k * step;
            float a = ac - dir * rings[k].Length / r * 0.5f;      // the ring's left end; words then run left to right
            bool firstGroup = true;
            foreach (int gi in rings[k].Groups)
            {
                var g = groups[gi];
                if (!firstGroup)
                {
                    float am0 = a + dir * gapGroup * 0.5f / r;
                    _p.Line(OnRim(am0, r - 5f * _ts), OnRim(am0, r + 5f * _ts), Dim, 0.45f);
                    a += dir * gapGroup / r;
                }
                firstGroup = false;
                if (g.Title.Length > 0)
                {
                    float sp = Len(g.Title, small) / r;
                    _p.BentText(_c, r, a + dir * sp * 0.5f, g.Title, g.Col, 0.9f, small, below);
                    a += dir * (sp + gapItem / r);
                }
                for (int i = 0; i < g.Rows.Count; i++)
                {
                    MenuItem it = g.Rows[i];
                    float sp = Len(it.Short, size) / r, mid = a + dir * sp * 0.5f;
                    float lo = MathF.Min(a, a + dir * sp) - gapItem * 0.5f / r, hi = MathF.Max(a, a + dir * sp) + gapItem * 0.5f / r;
                    bool over = !it.Off && MathF.Abs(rm - r) <= step * 0.5f && am >= lo && am <= hi;
                    Rgb tint = g.Title.Length > 0 ? Mix(Ink, g.Col, 0.5f) : Ink;
                    _p.BentText(_c, r, mid, it.Short, it.Off ? Dim : tint, it.Off ? 0.35f : it.On || over ? 1f : 0.8f, size, below);
                    if (it.On) _p.Arc(_c, r + (below ? 9.5f : -9.5f) * _ts, a, a + dir * sp, tint, 1f);
                    if (over) hoverName = it.Name;
                    if (!it.Off)
                    {
                        // Only the word under the pointer gets an area the pointer can be in: words on
                        // neighbouring rings are too close for upright boxes round tilted text to keep apart.
                        Vector2 m = OnRim(mid, r);
                        _hits.Add(over ? new Hit(it.Id, _mouse - new Vector2(9f, 9f), _mouse + new Vector2(9f, 9f), it.Act) : new Hit(it.Id, m, m, it.Act));
                    }
                    a += dir * (sp + (i < g.Rows.Count - 1 ? gapItem / r : 0f));
                }
            }
        }
        if (hoverName is not null) _p.Text(_mouse + new Vector2(16f, below ? -20f : 24f) * _ts, hoverName, Ink, 1f, 11f * _ts);
    }

    /// <summary>
    /// Clicks. The HUD is drawn straight onto the screen, which takes no input, so the area under the pointer
    /// gets a small invisible ImGui window with one button in it. ImGui then owns the click, and the game does
    /// not also treat it as a drag of the camera.
    /// </summary>
    private void Interact()
    {
        bool down = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        // a pull that ended in a snap back to the craft: nothing more happens until the mouse button is let go
        if (_snapHold) { if (down) return; _snapHold = false; }
        Hit? over = null;
        if (_dragId is not null)
        {
            // a pull in progress keeps its grip even when the pointer gets ahead of it
            if (!down) { _dragId = null; Settings.Save(); }
            else foreach (Hit h in _hits) if (h.Id == _dragId) over = h;
            if (down && over is null) _dragId = null;
        }
        if (over is null)
            foreach (Hit h in _hits)
                if (_mouse.X >= h.Min.X && _mouse.X <= h.Max.X && _mouse.Y >= h.Min.Y && _mouse.Y <= h.Max.Y) over = h;
        if (over is not { } hit) return;
        bool pulling = _dragId is not null;
        Vector2 min = pulling ? _mouse - new Vector2(28f, 28f) : hit.Min;
        Vector2 size = pulling ? new Vector2(56f, 56f) : Vector2.Max(hit.Max - hit.Min, new Vector2(4f, 4f));
        ImGui.SetNextWindowPos(F(min), ImGuiCond.Always);
        ImGui.SetNextWindowSize(F(size), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new float2(1f, 1f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoDocking;
        if (ImGui.Begin("##SpatialHudHit", flags))
        {
            if (_hitOnTop) ImGui.SetWindowFocus();
            bool clicked = ImGui.InvisibleButton("##hit", F(size));
            if (hit.Drag is null) { if (clicked) hit.Act(); }
            else if (ImGui.IsItemActive())
            {
                if (_dragId != hit.Id) _pullDist = 0f;
                _dragId = hit.Id;
                Vector2 d = V(ImGui.GetIO().MouseDelta);
                _pullDist += d.Length();
                // (a place that is also clicked does not move for the first few pixels, so a click does not nudge it)
                if (d != Vector2.Zero && (!hit.Both || _pullDist > 5f)) hit.Drag(d);
            }
            else if (hit.Both && clicked && _pullDist <= 5f) hit.Act();
            if (ImGui.IsItemHovered() || pulling) ImGui.SetMouseCursor(hit.Drag is null ? ImGuiMouseCursor.Hand : ImGuiMouseCursor.ResizeAll);
        }
        ImGui.End();
        ImGui.PopStyleVar(3);
    }

    /// <summary>Pulls a grip by its id, as a press and pull on it would. For the test scenario, which has no mouse.</summary>
    public bool DragBy(string id, Vector2 pixels)
    {
        foreach (Hit h in _hits)
            if (h.Id == id && h.Drag is not null) { h.Drag(pixels); return true; }
        // the navball's bar is drawn only while the pointer is on the navball, and a test has no pointer
        if (!Open("nav")) return false;
        switch (id)
        {
            case "btn:move": NavMove(pixels); return true;
            case "btn:scale": NavScale(pixels); return true;
            case "btn:fade": NavFade(pixels); return true;
        }
        return false;
    }

    /// <summary>Runs a control by its id, as a click on it would. For the test scenario, which has no mouse.</summary>
    public bool Click(string id)
    {
        foreach (Hit h in _hits)
            if (h.Id == id) { h.Act(); return true; }
        return false;
    }

    // ---------- number formats: three meaningful digits, the two largest units of time ----------
    private static string Sig3(double v) => v >= 100 ? v.ToString("F0", CultureInfo.InvariantCulture) : v >= 10 ? v.ToString("F1", CultureInfo.InvariantCulture) : v.ToString("F2", CultureInfo.InvariantCulture);

    internal static string Dist(double metres)
    {
        double a = Math.Abs(metres);
        string sign = metres < 0 ? "-" : "";
        if (a < 1000) return sign + a.ToString("F0", CultureInfo.InvariantCulture) + " m";
        if (a < 1e6) return sign + Sig3(a / 1e3) + " km";
        if (a < 1e9) return sign + Sig3(a / 1e6) + " Mm";
        if (a < 1e11) return sign + Sig3(a / 1e9) + " Gm";
        return sign + Sig3(a / 1.495978707e11) + " AU";
    }

    internal static string Speed(double metresPerSecond)
    {
        double a = Math.Abs(metresPerSecond);
        return a < 1000 ? a.ToString(a < 100 ? "F1" : "F0", CultureInfo.InvariantCulture) + " m/s" : Sig3(a / 1e3) + " km/s";
    }

    internal static string Mass(double kilograms) => kilograms < 1000 ? kilograms.ToString(kilograms < 10 ? "F1" : "F0", CultureInfo.InvariantCulture) + " kg" : Sig3(kilograms / 1e3) + " t";

    internal static string Dur(double seconds)
    {
        if (!double.IsFinite(seconds)) return "--";
        long t = (long)Math.Max(0, Math.Round(seconds));
        if (t < 60) return $"{t}s";
        if (t < 3600) return $"{t / 60}m {t % 60:00}s";
        if (t < 86400) return $"{t / 3600}h {t % 3600 / 60:00}m";
        if (t < 86400L * 365) return $"{t / 86400}d {t % 86400 / 3600:00}h";
        return $"{t / (86400L * 365)}y {t % (86400L * 365) / 86400:000}d";
    }
}
