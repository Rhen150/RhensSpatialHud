using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace SpatialHud;

/// <summary>
/// The unattended in-game check, run by tools/test_ksa.sh. It starts only when the script has left a request
/// file (logs/spatialhud_scenario.txt), so a normal game never runs it.
///
/// <para>One launch covers everything a picture can settle: the craft as the game starts it, then the same
/// craft put into a low orbit (so the orbit markers, apoapsis and periapsis exist), with a target set, a
/// direction held, every name shown, the full attitude list open, the surface frame, and the camera pulled
/// far out and pushed close in (the sphere's smallest and largest size on screen). Each step takes one
/// screenshot with the game's own command and writes what the HUD drew to the log.</para>
///
/// <para>The log lines the script looks for: "SCENARIO PASS ..." or "SCENARIO FAIL ...", then "SCENARIO END".</para>
/// </summary>
internal static class Scenario
{
    private static readonly string RequestPath = Path.Combine(Log.UserDir, "logs", "spatialhud_scenario.txt");
    private static readonly Stopwatch Clock = new();
    private static readonly MethodInfo? ScreenshotMethod = typeof(Program).GetMethod("Screenshot", BindingFlags.NonPublic | BindingFlags.Static);

    private static bool _active;
    private static int _step;
    private static double _stepAt, _shotAt = -10;
    private static bool _shotAsked;
    private static bool _groundShot;
    private static int _shots;
    private static double _az = 0.6, _el = -0.25, _dist = 3.0;
    private static bool _aim;

    public static void Load()
    {
        try
        {
            if (!File.Exists(RequestPath)) return;
            // "film" in the request asks for the tour (tools/film_ksa.sh) in place of the check
            string request = File.ReadAllText(RequestPath);
            _film = request.Contains("film", StringComparison.OrdinalIgnoreCase);
            // "play" asks for a craft in orbit and nothing more (tools/play_ksa.sh): the game is then the player's
            _play = request.Contains("play", StringComparison.OrdinalIgnoreCase);
            File.Delete(RequestPath);
            _active = true;
            Clock.Restart();
            Log.Info("SCENARIO REQUEST");
        }
        catch (Exception e) { Log.Error($"scenario request: {e.Message}"); }
    }

    private static void Next(double t) { _step++; _stepAt = t; _shotAsked = false; }

    private static void Finish(bool pass, string why)
    {
        Log.Info($"SCENARIO {(pass ? "PASS" : "FAIL")} {why}");
        Log.Info("SCENARIO END");
        _active = false;
    }

    /// <summary>Asks for one screenshot (with the UI on it), once per step, and says when it is safe to move on.</summary>
    private static bool Shot(double t, Hud hud, string label, double settle = 2.2)
    {
        if (t - _stepAt < settle) return false;
        if (!_shotAsked)
        {
            if (Program.Instance.IsScreenshotCaptureActive || t - _shotAt < 1.3) return false;   // one a second at most, or the file names collide
            ScreenshotMethod?.Invoke(null, new object[] { 1, "ui" });
            _shotAsked = true;
            _shotAt = t;
            _shots++;
            Log.Info($"SHOT {_shots} {label}: {hud.Diagnostics}");
            return false;
        }
        return t - _shotAt > 1.3 && !Program.Instance.IsScreenshotCaptureActive;
    }

    public static void Tick(Hud hud, double dt)
    {
        if (!_active) return;
        double t = Clock.Elapsed.TotalSeconds;
        try
        {
            if (t > 300.0) { Finish(false, $"timed out at step {_step}"); return; }
            Vehicle? v = Program.ControlledVehicle;
            if (_aim && Program.GetOrbitController()?.View is { } view) { view.Azimuth = _az; view.Elevation = _el; view.DistancePower = _dist; }
            switch (_step)
            {
                case 0:   // the world, and a craft to fly
                    if (Universe.CurrentSystem is null || t < 12.0) return;
                    if (v is null)
                    {
                        // The owner's game starts with no craft in the system at all (seen twice, 2026-11-27), so
                        // one is put on the ground from the vehicle library, the way the other mods' tests do it.
                        // The game's own create event takes control of it and points both cameras at it.
                        if (!_spawnAsked) { _spawnAsked = true; Spawn(); return; }
                        if (t > 100.0) Finish(false, "the spawned craft never appeared");
                        return;
                    }
                    if (_seenAt < 0) { _seenAt = t; return; }
                    if (t - _seenAt < 6.0) return;   // let it settle on the ground
                    SeatPilot(v);
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"START craft '{v.Id}' {v.Props.Situation}, altitude {v.NavBallData.Altitude:F0} m, round '{v.Parent?.Id}', radius {v.MeanRadius:F2} m, frame {v.NavBallData.Frame}, camera mode {Program.MainViewport?.Mode}"));
                    foreach (Astronomical a in Universe.CurrentSystem.All.AsSpan())
                        if (a is Vehicle other) Log.Info(string.Create(CultureInfo.InvariantCulture, $"  vehicle '{other.Id}' {other.Props.Situation}, altitude {other.GetBarometricAltitude():F0} m, round '{other.Parent?.Id}'"));
                    foreach (GaugeCanvas c in GaugeCanvas.AllCanvases) Log.Info($"  gauge '{c.Id}' enabled {c.Enabled} always {c.AlwaysEnabled}");
                    _aim = true;
                    Next(t);
                    return;
                case 1:   // as the game starts it
                    if (_film || _play) { Next(t); return; }
                    if (!_groundShot)
                    {
                        // the panel's backing on the ground: half green, half cyan, the edge on the horizon
                        Settings.Panels = true;
                        if (Shot(t, hud, "on the ground, navball as a panel")) { Settings.Panels = false; _groundShot = true; _stepAt = t; _shotAsked = false; }
                        return;
                    }
                    if (Shot(t, hud, "as started")) Next(t);
                    return;
                case 2:   // into a low orbit, a little eccentric so apoapsis and periapsis differ
                    if (v is null) { Finish(false, "craft lost"); return; }
                    if (v.Parent is { } body && (v.Props.Situation is not (Situation.Freefall or Situation.Maneuvering) || v.Orbit.PeriapsisAltitude < 120e3))
                    {
                        double3 pos = v.Orbit.StateVectors.PositionCci;
                        double3 up = pos.Length() > 1.0 ? pos.Normalized() : double3.UnitX;
                        double r = body.MeanRadius + 260e3, speed = Math.Sqrt(6.6743e-11 * body.Mass / r) * 1.012;
                        double3 east = double3.Cross(double3.UnitZ, up);
                        east = east.Length() < 1e-6 ? double3.UnitY : east.Normalized();
                        Orbit orbit = Orbit.CreateFromStateCci(body, Universe.GetElapsedTime(), up * r, east * speed, v.Orbit.OrbitLineColor);
                        InputEvents.TeleportInputBuffer.Add(new InputEvents.TeleportInputData { Vehicle = v, Orbit = orbit });
                        Log.Info(string.Create(CultureInfo.InvariantCulture, $"TELEPORT to a {r - body.MeanRadius:F0} m orbit at {speed:F0} m/s"));
                    }
                    else Log.Info("already in orbit");
                    Next(t);
                    return;
                case 3:   // a target, if the system has another craft
                    if (t - _stepAt < 4.0 || v is null) return;
                    if (_play)
                    {
                        // Hands off: the camera is let go, nothing is clicked, and this never runs again.
                        _aim = false;
                        _active = false;
                        Log.Info(string.Create(CultureInfo.InvariantCulture, $"SCENARIO HANDOFF craft '{v.Id}' {v.Props.Situation}, altitude {v.NavBallData.Altitude:F0} m; the game is the player's"));
                        return;
                    }
                    foreach (Astronomical a in Universe.CurrentSystem!.All.AsSpan())
                        if (a is Vehicle other && !ReferenceEquals(other, v) && !other.IsDisposed)
                        {
                            InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData { Vehicle = v, Target = other });
                            Log.Info($"TARGET '{other.Id}'");
                            break;
                        }
                    Next(t);
                    return;
                case 4:
                    if (_film) { Film(hud, v, t, dt); return; }
                    if (Shot(t, hud, "in orbit")) { Describe(v); Next(t); }
                    return;
                case 5:   // hold prograde through the marker, as a click on it would
                    Log.Info($"CLICK mark:pro -> {hud.Click("mark:pro")}, ctl:RCS -> {hud.Click("ctl:RCS")}");
                    _az = 2.4; _el = 0.35;
                    Next(t);
                    return;
                case 6:
                    if (Shot(t, hud, "holding prograde, camera moved", 4.0)) { Describe(v); Next(t); }
                    return;
                case 7:
                    hud.ForceNames = true;
                    Next(t);
                    return;
                case 8:
                    if (Shot(t, hud, "every name shown")) Next(t);
                    return;
                case 9:
                    Log.Info($"CLICK ctl:ALL -> {hud.Click("ctl:ALL")}, frame:SURF -> {hud.Click("frame:SURF")}");
                    Next(t);
                    return;
                case 10:
                    if (Shot(t, hud, "attitude list open, surface frame")) { Describe(v); hud.MenuOpen = false; hud.ForceNames = false; Next(t); }
                    return;
                case 11:  // fire the next stage through the strip, as a click on it would
                    Log.Info($"CLICK stage:strip -> {hud.Click("stage:strip")}");
                    Next(t);
                    return;
                case 12:
                    if (Shot(t, hud, "after firing a stage", 3.5)) { Describe(v); Next(t); }
                    return;
                case 13:
                    _dist = 14.0;
                    Next(t);
                    return;
                case 14:
                    if (Shot(t, hud, "camera far out", 3.0)) { _dist = 0.7; Next(t); }
                    return;
                case 15:
                    if (Shot(t, hud, "camera close in", 3.0)) Next(t);
                    return;
                case 16:  // the sphere at the vehicle's own size, with the craft's outline shapes drawn to check them
                    _dist = 3.0;
                    Settings.VehicleScale = true;
                    hud.ShowMask = true;
                    Next(t);
                    return;
                case 17:
                    if (Shot(t, hud, "sphere at the vehicle's size, outline shapes shown", 3.0)) { hud.ShowMask = false; _dist = 6.0; _az = 0.9; _el = -0.3; Next(t); }
                    return;
                case 18:
                    if (Shot(t, hud, "sphere at the vehicle's size, camera farther", 3.0)) { Settings.VehicleScale = false; Next(t); }
                    return;
                case 19:  // the second layout: five panels, where they sit by default
                    _dist = 3.0;
                    Settings.Panels = true;
                    hud.ForceNames = true;
                    Next(t);
                    return;
                case 20:
                    if (Shot(t, hud, "panels layout, default places", 3.0)) Next(t);
                    return;
                case 21:  // every grip pulled, as a press and pull on it would
                    Log.Info($"DRAG nav -> {hud.DragBy("btn:move", new System.Numerics.Vector2(-520, -330))}, size -> {hud.DragBy("btn:scale", new System.Numerics.Vector2(70, 0))}, tl -> {hud.DragBy("btn:move:tl", new System.Numerics.Vector2(300, 200))}, tr -> {hud.DragBy("btn:move:tr", new System.Numerics.Vector2(-400, 500))}, bl -> {hud.DragBy("btn:move:bl", new System.Numerics.Vector2(700, -150))}, br -> {hud.DragBy("btn:move:br", new System.Numerics.Vector2(-250, -420))}, fade -> {hud.DragBy("btn:fade", new System.Numerics.Vector2(-75, 0))}, size of bl -> {hud.DragBy("btn:scale:bl", new System.Numerics.Vector2(110, 0))}, size of tr -> {hud.DragBy("btn:scale:tr", new System.Numerics.Vector2(-60, 0))}");
                    hud.ForceNames = false;
                    Next(t);
                    return;
                case 22:
                    if (Shot(t, hud, "panels layout, every panel moved")) Next(t);
                    return;
                case 23:  // the three buttons on the craft: the settings list first
                    Settings.Panels = false;
                    Settings.ResetPanels();
                    Next(t);
                    return;
                case 24:
                    if (t - _stepAt < 1.0) return;
                    Log.Info($"CLICK btn:settings -> {hud.Click("btn:settings")}");
                    Next(t);
                    return;
                case 25:
                    if (!Shot(t, hud, "settings list open, on the craft")) return;
                    hud.SettingsOpen = false;
                    Log.Info($"DRAG btn:scale on the craft -> {hud.DragBy("btn:scale", new System.Numerics.Vector2(70, 70))}, scale now {Settings.CraftScale:F2}, group tl moved -> {hud.DragBy("btn:move:tl", new System.Numerics.Vector2(120, 160))}, group br scaled -> {hud.DragBy("btn:scale:br", new System.Numerics.Vector2(-90, 0))}, group bl scaled -> {hud.DragBy("btn:scale:bl", new System.Numerics.Vector2(100, 0))}");
                    Next(t);
                    return;
                case 26:
                    if (!Shot(t, hud, "sphere made bigger on the craft")) return;
                    Log.Info($"DRAG btn:move on the craft -> {hud.DragBy("btn:move", new System.Numerics.Vector2(-420, -160))}, panels now {Settings.Panels}");
                    Next(t);
                    return;
                case 27:
                    if (!Shot(t, hud, "navball pulled off the craft")) return;
                    Settings.Panels = false;
                    Settings.ResetPanels();
                    Settings.Enabled = false;
                    Next(t);
                    return;
                case 28:
                    if (!Shot(t, hud, "HUD off, only its button")) return;
                    Log.Info($"CLICK btn:on -> {hud.Click("btn:on")}, enabled now {Settings.Enabled}");
                    Settings.Enabled = true;
                    Next(t);
                    return;
                case 29:  // the target in an orbit of its own, a burn planned ten minutes on, and every flight section shown
                    if (v is null) { Next(t); return; }
                    if (OtherVehicle(v) is { } tv) Reorbit(tv, 700e3, 1500e3);
                    PlanBurn(v);
                    hud.ForceFlight = true;
                    hud.ForceNames = true;
                    Next(t);
                    return;
                case 30:
                    if (!Shot(t, hud, "target orbit, planned burn, flight panel forced", 5.0)) return;
                    // the gap fixes of 2026-11-28: the delta-v stand-in, the RES and EDIT chips, the mission clock
                    if (v is not null)
                    {
                        Log.Info(string.Create(CultureInfo.InvariantCulture, $"  engine gauge counts as open {Program.EngineControlGaugeOpen}, dV {v.NavBallData.DeltaV:F1} m/s, total {v.Parts.PerformanceSequences.TotalDeltaV:F1} m/s"));
                        Log.Info($"  CLICK stage:res -> {hud.Click("stage:res")}, resource groups open {ResourceGroupsPanel.IsOpen}; again -> {hud.Click("stage:res")}, open {ResourceGroupsPanel.IsOpen}");
                        bool ut = Program.DisplayGameTime;
                        Log.Info($"  CLICK time:mode -> {hud.Click("time:mode")}, universe time {ut} -> {Program.DisplayGameTime}");
                        Program.DisplayGameTime = ut;
                        Log.Info($"  CLICK stage:edit -> {hud.Click("stage:edit")}, stock staging {hud.StockStaging}");
                    }
                    if (v is not null) Log.Info(string.Create(CultureInfo.InvariantCulture, $"  burn loaded {v.FlightComputer.Burn is not null}, plan has {v.BurnPlan.BurnCount}, game time {Universe.GetElapsedTime().Seconds():F0} s, CLICK ctl:WARP -> {hud.Click("ctl:WARP")}"));
                    Next(t);
                    return;
                case 31:  // the warp runs to three seconds before ignition and stops by itself
                    if (t - _stepAt < 6.0) return;
                    Log.Info($"  stock staging canvas enabled {Program.SequenceCanvas?.Enabled}, CLICK stage:edit -> {hud.Click("stage:edit")}, stock staging {hud.StockStaging}");
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"  after the warp: game time {Universe.GetElapsedTime().Seconds():F0} s, still warping {Universe.IsAutoWarpActive}"));
                    if (Universe.IsAutoWarpActive) Universe.AutoWarpStop(true);
                    hud.ForceFlight = false;
                    Settings.SetPlace("tl", new System.Numerics.Vector2(0.4f, 0.4f));
                    Settings.SetPanelScale("br", 1.6f);
                    Settings.Panels = true;
                    Log.Info($"CLICK btn:reset -> {hud.Click("btn:reset") && hud.Click("btn:reset")}, tl place {(Settings.Place("tl") is null ? "default" : "moved")}, br size {Settings.PanelScale("br"):F1}, panels {Settings.Panels}");
                    // a life support message as the game raises one, for the next pictures to show in the HUD's look
                    TimedAlert.CreateWarning("Test kitten: Oxygen runs out in 1h 20m.", 12.0);
                    Log.Info($"CLICK btn:plane -> {hud.Click("btn:plane")}, airplane now {Settings.Plane}");
                    Next(t);
                    return;
                case 32:  // airplane mode on the sphere round the craft, then on the navball as a panel
                    if (!Shot(t, hud, "airplane mode, on the craft", 3.0)) return;
                    Settings.Panels = true;
                    Next(t);
                    return;
                case 33:
                    if (!Shot(t, hud, "airplane mode, navball as a panel", 3.0)) return;
                    Settings.Panels = false;
                    Log.Info($"CLICK btn:rocket -> {hud.Click("btn:rocket")}, airplane now {Settings.Plane}");
                    hud.ForceNames = false;
                    if (v is not null) Reorbit(v, 260e3, 35786e3);
                    Next(t);
                    return;
                case 34:
                    if (!Shot(t, hud, "orbit panel, 260 km by 35786 km", 4.0)) return;
                    if (v is not null) Reorbit(v, 260e3, double.PositiveInfinity);
                    Next(t);
                    return;
                case 35:
                    if (Shot(t, hud, "orbit panel, escaping", 4.0)) Next(t);
                    return;
                case 36:  // the bars (2026-12-06): minimize, close and the panel menu, by the same clicks the pointer makes
                    hud.ForceNames = false;
                    if (t - _stepAt < 1.0) return;
                    Log.Info($"CLICK bar:min:tl -> {hud.Click("bar:min:tl")}, bar:min:bl -> {hud.Click("bar:min:bl")}, bar:min:orb -> {hud.Click("bar:min:orb")}, bar:close:tr -> {hud.Click("bar:close:tr")}, " +
                        $"states tl {Settings.StateOf("tl")} bl {Settings.StateOf("bl")} orb {Settings.StateOf("orb")} tr {Settings.StateOf("tr")}");
                    Next(t);
                    return;
                case 37:
                    hud.ForceNames = true;      // the menu's row of icons shows, as under the pointer
                    if (!Shot(t, hud, "three panels minimized, one closed, the panel menu open")) return;
                    hud.ForceNames = false;
                    Next(t);
                    return;
                case 38:
                    if (!Shot(t, hud, "the same at rest: minimized icons, the menu shut")) return;
                    hud.ForceNames = true;
                    Next(t);
                    return;
                case 39:
                    if (t - _stepAt < 0.6) return;
                    Log.Info($"CLICK bar:open:tl -> {hud.Click("bar:open:tl")}, bar:open:bl -> {hud.Click("bar:open:bl")}, menu:panel:spatialhud:tr -> {hud.Click("menu:panel:spatialhud:tr")}, menu:panel:spatialhud:orb -> {hud.Click("menu:panel:spatialhud:orb")}, " +
                        $"states tl {Settings.StateOf("tl")} bl {Settings.StateOf("bl")} orb {Settings.StateOf("orb")} tr {Settings.StateOf("tr")}");
                    hud.ForceNames = false;
                    Next(t);
                    return;
                case 40:
                    if (Shot(t, hud, "every panel open again")) Next(t);
                    return;
                default:
                    _aim = false;
                    // nothing the test changed is saved: the owner's layout and places are as they were
                    Settings.Panels = false;
                    Settings.Plane = false;
                    Settings.VehicleScale = false;
                    Settings.ResetPanels();
                    Finish(true, $"took {_shots} pictures");
                    return;
            }
        }
        catch (Exception e)
        {
            Finish(false, $"step {_step}: {e}");
        }
    }

    private static Vehicle? OtherVehicle(Vehicle v)
    {
        foreach (Astronomical a in Universe.CurrentSystem!.All.AsSpan())
            if (a is Vehicle other && !ReferenceEquals(other, v) && !other.IsDisposed) return other;
        return null;
    }

    /// <summary>Plans a burn ten minutes ahead, 150 m/s along the way the craft is going, the way the map's own menu does it.</summary>
    private static void PlanBurn(Vehicle v)
    {
        try
        {
            UniverseTime at = Universe.GetElapsedTime() + 600.0;
            UniverseTime sincePe = v.Orbit.GetTimeSincePeriapsisThisOrbit(at);
            TrueAnomaly ta = v.Orbit.GetTrueAnomaly(sincePe);
            var point = new OrbitPointCce(v.Orbit.GetPositionCce(ta), sincePe, new UniverseTime(600.0), ta);
            if (v.FlightPlan.Patches.Count == 0) { Log.Info("PLAN BURN: the craft has no flight plan to hang it on"); return; }
            Burn burn = Burn.Create(point, at.Seconds(), new double3(150.0, 0.0, 0.0), v.FlightPlan.Patches[0], v);
            InputEvents.BurnUpdateBuffer.Add(new InputEvents.BurnUpdateData { FlightComputer = v.FlightComputer, Burn = burn, AddBurn = true });
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"PLAN BURN 150 m/s prograde at game time {at.Seconds():F0} s"));
        }
        catch (Exception e) { Log.Error($"plan burn: {e.Message}"); }
    }

    /// <summary>Puts the craft at the periapsis of an orbit with the given heights, where it is now over the ground. An endless apoapsis is an escape.</summary>
    private static void Reorbit(Vehicle v, double periapsisAlt, double apoapsisAlt)
    {
        if (v.Parent is not { } body) return;
        double3 pos = v.Orbit.StateVectors.PositionCci;
        double3 up = pos.Length() > 1.0 ? pos.Normalized() : double3.UnitX;
        double3 east = double3.Cross(double3.UnitZ, up);
        east = east.Length() < 1e-6 ? double3.UnitY : east.Normalized();
        double mu = 6.6743e-11 * body.Mass, rp = body.MeanRadius + periapsisAlt;
        double speed = double.IsInfinity(apoapsisAlt) ? 1.15 * Math.Sqrt(2.0 * mu / rp) : Math.Sqrt(mu * (2.0 / rp - 2.0 / (rp + body.MeanRadius + apoapsisAlt)));
        Orbit orbit = Orbit.CreateFromStateCci(body, Universe.GetElapsedTime(), up * rp, east * speed, v.Orbit.OrbitLineColor);
        InputEvents.TeleportInputBuffer.Add(new InputEvents.TeleportInputData { Vehicle = v, Orbit = orbit });
        Log.Info(string.Create(CultureInfo.InvariantCulture, $"TELEPORT to periapsis {periapsisAlt:F0} m, apoapsis {apoapsisAlt:F0} m, at {speed:F0} m/s"));
    }

    // ---------- the tour, for a video ----------
    private static bool _film, _play;
    private static double _filmStart = -1, _filmClock;
    private static int _filmNext;
    private static string _caption = "";
    private static bool _captionHigh;
    private static List<(double At, string Caption, Action<Hud, Vehicle> Do)>? _script;

    /// <summary>
    /// A scripted walk through the HUD, about eighty seconds long, for tools/film_ksa.sh to record. Nothing is
    /// photographed: the script records the game's window while this plays. The camera circles the craft the
    /// whole time, each step puts a one-line caption at the bottom of the view, and the controls are worked
    /// the way a click would work them. "FILM START" in the log tells the script when to begin recording.
    /// </summary>
    private static void Film(Hud hud, Vehicle? v, double t, double dt)
    {
        if (v is null) { Finish(false, "craft lost"); return; }
        if (t - _stepAt < 5.0) return;                      // the teleport and the target have settled
        if (_filmStart < 0)
        {
            _filmStart = t;
            _script = BuildScript();
            Log.Info("FILM START");
        }
        _filmClock = t - _filmStart;
        double ft = _filmClock;

        // the camera: a slow circle, with a gentle rise and fall
        _az = 0.6 + 0.085 * ft;
        _el = -0.22 + 0.16 * Math.Sin(ft * 0.11);

        while (_script is not null && _filmNext < _script.Count && ft >= _script[_filmNext].At)
        {
            var step = _script[_filmNext++];
            if (step.Caption.Length > 0) _caption = step.Caption;
            try { step.Do(hud, v); }
            catch (Exception e) { Log.Error($"film step at {step.At}: {e.Message}"); }
        }

        // the sphere at the vehicle's own size: pull the camera out and back, so the sphere is seen to follow
        if (ft is >= 56.0 and < 66.0) { double k = (ft - 56.0) / 10.0; _dist = 3.0 + 4.5 * Math.Sin(k * Math.PI); }
        // the panels: each grip pulled a little every frame, as a hand on the mouse would
        float pull = (float)Math.Clamp(dt, 0.0, 0.05);
        if (ft is >= 70.0 and < 72.5) hud.DragBy("btn:move", new System.Numerics.Vector2(-190f, -110f) * pull);
        if (ft is >= 72.5 and < 74.0) hud.DragBy("btn:scale", new System.Numerics.Vector2(46f, 0f) * pull);
        if (ft is >= 74.0 and < 75.5) hud.DragBy("btn:move:tr", new System.Numerics.Vector2(-220f, 240f) * pull);
        if (ft is >= 75.5 and < 76.5) hud.DragBy("btn:move:bl", new System.Numerics.Vector2(390f, -180f) * pull);
        if (ft is >= 76.5 and < 77.5) hud.DragBy("btn:scale:bl", new System.Numerics.Vector2(110f, 0f) * pull);
        if (ft is >= 77.5 and < 79.0) hud.DragBy("btn:fade", new System.Numerics.Vector2(-52f, 0f) * pull);

        _captionHigh = hud.MenuOpen;      // the attitude list fans out where the caption sits
        DrawCaption();
        if (ft >= 86.0)
        {
            _aim = false;
            _caption = "";
            Settings.Panels = false;
            Settings.VehicleScale = false;
            Settings.ResetPanels();
            hud.ForceNames = false;
            hud.MenuOpen = false;
            Finish(true, "the tour played to its end");
        }
    }

    private static void Input(Vehicle v, Enum value, bool toggle = false) =>
        InputEvents.FlightComputerInputBuffer.Add(new InputEvents.FlightComputerInputData { Vehicle = v, Toggle = toggle, EnumValue = value, Sound = null });

    private static List<(double, string, Action<Hud, Vehicle>)> BuildScript() => new()
    {
        (0.0, "SpatialHud: the navball is a sphere around the craft", (h, v) => { _dist = 3.0; }),
        (6.0, "Click a marker to hold that direction", (h, v) => { }),
        (8.0, "", (h, v) => Log.Info($"film: hold prograde -> {h.Click("mark:pro")}")),
        (16.0, "Names and buttons appear under the pointer", (h, v) => h.ForceNames = true),
        (23.0, "The navball's frame, along the top: SURF", (h, v) => { h.ForceNames = false; v.SetNavBallFrame(VehicleReferenceFrame.EnuBody); }),
        (26.0, "The navball's frame, along the top: ORBT", (h, v) => v.SetNavBallFrame(VehicleReferenceFrame.Lvlh)),
        (29.0, "The navball's frame, along the top: OVEL", (h, v) => v.SetNavBallFrame(VehicleReferenceFrame.VlfBody)),
        (32.0, "Stages use the game's own symbols. Click the strip to fire the next", (h, v) => { }),
        (34.0, "", (h, v) => Log.Info($"film: stage -> {h.Click("stage:strip")}")),
        (37.0, "Throttle: red while the engine is shut down", (h, v) => { }),
        (40.0, "White while it runs. Thrust, g-load and tanks follow", (h, v) => Input(v, VehicleEngine.MainIgnite)),
        (48.0, "Shut down again", (h, v) => Input(v, VehicleEngine.MainShutdown)),
        (50.0, "ALL fans every attitude option out along the rim", (h, v) => h.MenuOpen = true),
        (56.0, "SETTINGS: the sphere at the vehicle's own size", (h, v) => { h.MenuOpen = false; Settings.VehicleScale = true; }),
        (66.0, "SETTINGS: the second style, five movable panels", (h, v) => { Settings.VehicleScale = false; _dist = 3.0; Settings.Panels = true; }),
        (70.0, "Grips move each panel, set its size, and fade the navball's backing", (h, v) => { }),
        (79.0, "Back on the craft", (h, v) => { Settings.Panels = false; Settings.ResetPanels(); }),
    };

    /// <summary>One line of text low in the middle of the view, on a dark plate.</summary>
    private static void DrawCaption()
    {
        if (_caption.Length == 0 || Program.MainViewport is not { } vp) return;
        float s = Math.Clamp(vp.Size.Y / 1080f, 0.8f, 1.7f), size = 24f * s;
        float w = ImGui.CalcTextSize(_caption).X * size / MathF.Max(1f, ImGui.GetFontSize());
        float x = vp.Position.X + vp.Size.X * 0.5f - w * 0.5f, y = _captionHigh ? vp.Position.Y + 150f * s : vp.Position.Y + vp.Size.Y - 64f * s;
        ImDrawListPtr dl = ImGui.GetForegroundDrawList(ImGui.GetMainViewport());
        dl.AddRectFilled(new float2(x - 16f, y - 9f), new float2(x + w + 16f, y + size + 9f), new ImColor8(8, 11, 18, 215), 4f);
        dl.AddText(ImGui.GetFont(), size, new float2(x, y), new ImColor8(230, 235, 242, 255), _caption);
    }

    private static bool _spawnAsked;
    private static double _seenAt = -1;

    /// <summary>Puts a craft from the vehicle library on the ground at Kennedy (ProcAeroParts' SpawnCraft, which is proven).</summary>
    private static void Spawn()
    {
        VehicleSaves.Refresh();
        var ids = new List<string>();
        foreach (VehicleSave s in VehicleSaves.AsSpan()) ids.Add(s.Id);
        Log.Info($"vehicle library ({ids.Count}): {string.Join(", ", ids)}");
        VehicleSave? save = null;
        // the stock rocket first: stages, engines, tanks and a capsule, and no other mod's parts
        foreach (string want in new[] { "Rocket", "CatapultTestRocket", "Catapult_Spaceplane_1", "SpacePlaneTest_004" })
            foreach (VehicleSave s in VehicleSaves.AsSpan())
                if (save is null && s.Id == want) save = s;
        if (save is null) foreach (VehicleSave s in VehicleSaves.AsSpan()) { save = s; break; }
        if (save is null) { Finish(false, "the vehicle library is empty"); return; }
        PartTree tree = save.Load(Program.MainViewport) ?? throw new InvalidOperationException($"craft '{save.Id}' failed to load");
        Celestial home = (Celestial)Universe.CurrentSystem!.HomeBody!;
        OffsetMassProperties mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
        (double3 min, double3 max) = tree.ComputeBoundingBoxAsmb();
        min = new double3(min.X - 0.6, min.Y, min.Z);     // vehicle +X is up: half a metre of air under it
        Vehicle.InitialKinematicState ks = Vehicle.GetInitialKinematicStateForLocation(
            home, Universe.GetNextSimStep().NextTime, 28.6150, -80.6945, min, max, double3.Unpack(in mp.Offset), new byte4(255, 200, 0, 255));
        InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
        {
            System = Universe.CurrentSystem,
            Parent = ks.Orbit.Parent,
            Id = save.Id,
            Body2Cce = ks.Body2Cce,
            BodyRates = ks.BodyRates,
            Orbit = ks.Orbit,
            Root = tree.Root,
        });
        Log.Info($"SPAWN asked for '{save.Id}', {tree.Parts.Length} parts");
    }

    /// <summary>Seats one free kitten, the way the game seats its starting crews. A craft from the library comes with every seat empty.</summary>
    private static void SeatPilot(Vehicle v)
    {
        try
        {
            foreach (KittenRosterEntryData kitten in Universe.KittenRoster.Kittens)
            {
                if (kitten.AssignedToVehicle || kitten.Retired || kitten.Kia) continue;
                v.MarkLaunched();
                CrewSeatResult seated = v.AddCrewToFirstAvailableSeat(kitten.NameHash);
                if (seated == CrewSeatResult.Seated) kitten.StartMission(v.Id);
                Log.Info($"PILOT {kitten.Name}: {seated}");
                return;
            }
            Log.Info("PILOT not seated: no free kitten in the roster");
        }
        catch (Exception e) { Log.Info($"PILOT not seated: {e.Message}"); }
    }

    private static void Describe(Vehicle? v)
    {
        if (v is null) return;
        FlightComputer fc = v.FlightComputer;
        Log.Info(string.Create(CultureInfo.InvariantCulture,
            $"  state: {v.Props.Situation}, frame {v.NavBallData.Frame}, attitude {fc.AttitudeMode}/{fc.AttitudeTrackTarget}, holding prograde {v.IsSet(FlightComputerAttitudeTrackTarget.Prograde, false)}, rcs {fc.RCSMode}, burn mode {fc.BurnMode}, throttle {v.GetManualThrottle():F2}, engine on {v.IsSet(VehicleEngine.MainIgnite, false)}, any engine {v.IsAnyEngineActive()}, dV {v.NavBallData.DeltaV:F0}, speed {v.NavBallData.Speed:F0}, alt {v.NavBallData.Altitude:F0}, ap {v.Orbit.ApoapsisAltitude:F0}, pe {v.Orbit.PeriapsisAltitude:F0}, target '{v.Target?.Id}', angles {v.NavBallData.AttitudeAngles.X},{v.NavBallData.AttitudeAngles.Y},{v.NavBallData.AttitudeAngles.Z}"));
    }
}
