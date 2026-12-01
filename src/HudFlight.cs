using System.Globalization;
using System.Numerics;
using Brutal.Numerics;
using KSA;

namespace SpatialHud;

/// <summary>
/// The flight panel: three small instruments that each show only while they have something to say, stacked
/// in one panel at the right edge (key "fly", moved and scaled like the others). The owner picked them
/// from a list, 2026-11-27.
///
/// <para><b>AIR</b>, while the craft moves through an atmosphere: how far the nose is off the direction of
/// travel, the dynamic pressure against the limit the game breaks a craft at, and the Mach number. The
/// game has no heating model in this build (there is nothing on a part that gets hot), so none is shown.</para>
///
/// <para><b>LANDING</b>, while coming down within 30 km of the ground or flying low: height above the
/// ground itself (the terrain or the sea, whichever is higher, not the mean radius), vertical speed, the
/// sideways drift as an arrow on a compass, the time to the ground, and the time left before a
/// full-throttle braking burn has to start.</para>
///
/// <para><b>DOCKING</b>, within 2 km of a targeted craft: the view out of this craft's docking port. The
/// dial's own ring is this port. The target port is a second ring that grows as the gap closes and lies
/// exactly on the dial's ring at 0 m (the owner's idea: "have the target docking port scale as the crafts
/// get closer, making a full circle once at 0m distance"). Where it sits says which way to slide; a small
/// cross says which way to turn; a tick on each ring shows roll.</para>
/// </summary>
internal sealed partial class Hud
{
    /// <summary>Show all three sections whatever the craft is doing. For the test scenario's pictures.</summary>
    public bool ForceFlight;
    /// <summary>The flight panel's top left corner: near the right edge half way up, or where the player dragged it.</summary>
    private Vector2 _aFly;
    /// <summary>How tall the panel was this frame, in its own unscaled units. Zero: nothing was shown, so it has no buttons either.</summary>
    private float _flyHeight;
    private const float FlyWidth = 172f;

    private void FlightPanel()
    {
        _flyHeight = 0f;
        _ts = _ts0 * Settings.PanelScale("fly");
        try { FlightPanelBody(); }
        finally { _ts = _ts0; }
    }

    private void FlightPanelBody()
    {
        if (_v.Parent is not { } body) return;
        ref readonly StateVectors sv = ref _v.Orbit.StateVectors;
        double3 pos = sv.PositionCci, vel = sv.VelocityCci;
        double dist = pos.Length();
        if (!(dist > 1.0)) return;
        double3 up = pos / dist;
        double3 vSurf = _v.GetSurfaceVelocityCci();              // against the turning ground, in the body's inertial axes
        double speed = vSurf.Length(), vertical = double3.Dot(vel, up), radar = _v.GetRadarAltitude();
        bool flying = _v.Props.Situation is Situation.Freefall or Situation.Maneuvering;
        bool names = Show("fly");

        // in airplane mode the sphere itself carries the speed, the Mach number, the air load and the nose's angle
        bool air = ForceFlight || (!Settings.Plane && _v.PhysicsEnvironment.AtmosphericDensity > 1e-5f && speed > 3.0);
        bool land = ForceFlight || (flying && radar < 30e3 && speed > 1.0 && (vertical < -0.5 || radar < 500.0));
        Vehicle? other = _v.Target as Vehicle;
        if (other is not null && (other.IsDisposed || ReferenceEquals(other, _v))) other = null;
        bool dock = other is not null && (ForceFlight || (other.GetPositionEcl() - _v.GetPositionEcl()).Length() < 2000.0);

        float y = 0f;
        Vector2 Here() => _aFly + new Vector2(0f, y) * _ts;
        void Rule() { if (y > 0f) { _p.Line(Here() + new Vector2(0f, -15f) * _ts, Here() + new Vector2(FlyWidth, -15f) * _ts, Dim, 0.25f); } }
        if (air) { y += AirSection(Here(), body, vSurf, speed, names) + 22f; }
        if (land) { Rule(); y += LandSection(Here(), body, up, vSurf, speed, vertical, radar, dist, names) + 22f; }
        if (dock) { Rule(); y += DockSection(Here(), other!, names) + 22f; }
        _flyHeight = MathF.Max(0f, y - 22f);
    }

    /// <summary>
    /// Airplane mode: speed on the left of the sphere and height on the right, just inside its rim, where a
    /// pilot's eye already is. Left: speed over the ground, the Mach number, the dynamic pressure (which
    /// turns amber and red towards the limit the game breaks a craft at). Right: height above the ground
    /// itself, the climb or sink rate, and a warning: SINK RATE when coming down fast close to the ground,
    /// otherwise the time to the ground once it is under a minute.
    /// </summary>
    private void PlaneReadouts()
    {
        if (!Settings.Plane || _v.Parent is not { } body) return;
        ref readonly StateVectors sv = ref _v.Orbit.StateVectors;
        double dist = sv.PositionCci.Length();
        if (!(dist > 1.0)) return;
        double speed = _v.GetSurfaceSpeed(), vertical = double3.Dot(sv.VelocityCci, sv.PositionCci / dist), radar = _v.GetRadarAltitude();
        ref readonly PhysicsEnvironment env = ref _v.PhysicsEnvironment;
        float s = _ts;
        Vector2 left = _c + new Vector2(-_rs * 0.88f, 0f), right = _c + new Vector2(_rs * 0.88f, 0f);

        _p.Text(left + new Vector2(0f, -10f * s), Speed(speed), Ink, 1f, 14f * s);
        float y = 8f * s;
        if (env.SpeedOfSound > 1f && env.AtmosphericDensity > 0f)
        {
            _p.Text(left + new Vector2(0f, y), "M " + (speed / env.SpeedOfSound).ToString("F2", CultureInfo.InvariantCulture), Ink, 0.95f, 11f * s);
            y += 15f * s;
            double q = _v.ComputeDynamicPressure(), limit = _v.StructuralLoad.MaxDynamicPressure;
            if (!(limit > 0.0)) limit = 200e3;
            double part = q / limit;
            _p.Text(left + new Vector2(0f, y), Pressure(q), part > 0.85 ? Warn : part > 0.6 ? Charge : Dim, 1f, 10.5f * s);
        }
        if (Near(left)) _p.Text(left + new Vector2(0f, -27f * s), "SPEED", Dim, 1f, 9f * s);

        _p.Text(right + new Vector2(0f, -10f * s), Dist(Math.Max(0.0, radar)), Ink, 1f, 14f * s, 1f);
        _p.Text(right + new Vector2(0f, 8f * s), (vertical >= 0.0 ? "+" : "-") + Speed(Math.Abs(vertical)), Math.Abs(vertical) < 0.05 ? Dim : Ink, 0.95f, 11f * s, 1f);
        if (vertical < -0.5 && radar > 0.5)
        {
            double g = body.Mu / (dist * dist), fall = (vertical + Math.Sqrt(vertical * vertical + 2.0 * g * radar)) / g;
            if (radar < 400.0 && vertical < -8.0) _p.Text(right + new Vector2(0f, 23f * s), "SINK RATE", Warn, 1f, 10.5f * s, 1f);
            else if (fall < 60.0) _p.Text(right + new Vector2(0f, 23f * s), "GROUND " + Dur(fall), Charge, 1f, 10.5f * s, 1f);
        }
        if (Near(right)) _p.Text(right + new Vector2(0f, -27f * s), "ABOVE GROUND", Dim, 1f, 9f * s, 1f);
    }

    private static string Pressure(double pascals) =>
        pascals >= 1000.0 ? (pascals / 1000.0).ToString(pascals >= 100e3 ? "F0" : "F1", CultureInfo.InvariantCulture) + " kPa" : pascals.ToString("F0", CultureInfo.InvariantCulture) + " Pa";

    private void Arrow(Vector2 from, Vector2 to, Rgb col, float alpha, float head)
    {
        _p.Line(from, to, col, alpha);
        Vector2 d = to - from;
        if (d.Length() < 1.5f) return;
        d = Vector2.Normalize(d);
        Vector2 n = new(-d.Y, d.X);
        _p.Line(to, to - d * head + n * head * 0.55f, col, alpha);
        _p.Line(to, to - d * head - n * head * 0.55f, col, alpha);
    }

    // ---------------------------------------------------------------- AIR
    private float AirSection(Vector2 at, IParentBody body, double3 vSurf, double speed, bool names)
    {
        float s = _ts, r = 20f * s;
        ref readonly PhysicsEnvironment env = ref _v.PhysicsEnvironment;
        Vector2 c = at + new Vector2(24f, 26f) * s;

        // How far the nose is off the way the craft is going through the air, whatever the direction of the
        // difference: one angle, drawn as the nose's line lifted off the line of travel.
        double off = 0.0;
        if (speed > 0.5)
        {
            double3 travel = vSurf.Transform(body.GetCci2Cce()) / speed;
            double3 nose = double3.UnitX.Transform(_helm2Cce).Normalized();
            off = Math.Acos(Math.Clamp(double3.Dot(nose, travel), -1.0, 1.0));
        }
        _p.Circle(c, r, Dim, 0.4f);
        Arrow(c - new Vector2(r, 0f), c + new Vector2(r, 0f), Pro, 0.9f, 4.5f * s);               // the way it is going
        Vector2 noseDir = new((float)Math.Cos(off), -(float)Math.Sin(off));
        _p.Line(c, c + noseDir * r, Nose, 1f, 1.6f * MathF.Max(1f, s * 0.9f));                      // where the nose points
        if (off > 1.0 * DegD) _p.Arc(c, r * 0.6f, -(float)off, 0f, Nose, 0.6f);
        Rgb offCol = off > 20.0 * DegD ? Warn : Ink;
        _p.Text(c + new Vector2(0f, r + 11f * s), (off / DegD).ToString("F1", CultureInfo.InvariantCulture), offCol, 1f, 11.5f * s, 0.5f);
        if (names) _p.Text(at + new Vector2(0f, -6f * s), "AIR     NOSE OFF TRAVEL", Dim, 1f, 9f * s);

        // Dynamic pressure, on a bar whose far end is where the game breaks the craft up.
        float x0 = 56f * s, len = FlyWidth * s - x0 - 4f * s;
        double q = _v.ComputeDynamicPressure(), limit = _v.StructuralLoad.MaxDynamicPressure;
        if (!(limit > 0.0)) limit = 200e3;
        float frac = (float)Math.Clamp(q / limit, 0.0, 1.0);
        Rgb qCol = frac > 0.85f ? Warn : frac > 0.6f ? Charge : Ink;
        Vector2 b0 = at + new Vector2(x0, 26f * s);
        _p.Text(at + new Vector2(x0, 11f * s), Pressure(q), qCol, 1f, 12f * s);
        _p.Line(b0, b0 + new Vector2(len, 0f), Dim, 0.5f);
        if (frac > 0.002f) _p.Line(b0, b0 + new Vector2(len * frac, 0f), qCol, 1f, 2.2f * MathF.Max(1f, s * 0.9f));
        _p.Line(b0 + new Vector2(len, -4f * s), b0 + new Vector2(len, 4f * s), Warn, 0.9f);
        if (names)
        {
            _p.Text(at + new Vector2(FlyWidth * s - 4f * s, 11f * s), "AIR LOAD", Dim, 1f, 9f * s, 1f);
            _p.Text(b0 + new Vector2(len, 11f * s), "LIMIT " + Pressure(limit), Dim, 1f, 8.5f * s, 1f);
        }
        if (env.SpeedOfSound > 1f && env.AtmosphericDensity > 0f)
            _p.Text(at + new Vector2(x0, 46f * s), "M " + (speed / env.SpeedOfSound).ToString("F2", CultureInfo.InvariantCulture), Ink, 1f, 12f * s);
        return 66f;
    }

    // ---------------------------------------------------------------- LANDING
    private float LandSection(Vector2 at, IParentBody body, double3 up, double3 vSurf, double speed, double vertical, double radar, double dist, bool names)
    {
        float s = _ts, r = 20f * s;
        Vector2 c = at + new Vector2(24f, 28f) * s;

        // Sideways drift on a compass, north up: the arrow is the way the craft is sliding over the ground.
        // Its full length is 10 m/s below a kilometre and 100 m/s above, since the last metres need the detail.
        double3 east = double3.Cross(double3.UnitZ, up);
        east = east.Length() > 1e-6 ? east.Normalized() : double3.UnitY;
        double3 north = double3.Cross(up, east);
        double3 flat = vSurf - up * double3.Dot(vSurf, up);
        double drift = flat.Length(), full = radar < 1000.0 ? 10.0 : 100.0;
        _p.Circle(c, r, Dim, 0.4f);
        _p.Line(c + new Vector2(0f, -r), c + new Vector2(0f, -r - 4f * s), Dim, 0.9f);
        if (drift > 0.05)
        {
            Vector2 dir = Vector2.Normalize(new Vector2((float)double3.Dot(flat, east), -(float)double3.Dot(flat, north)));
            Arrow(c, c + dir * (r * (float)Math.Min(1.0, drift / full)), drift > full ? Warn : Pro, 1f, 4.5f * s);
        }
        _p.Disc(c, 1.6f * MathF.Max(1f, s), Ink, 0.9f);
        _p.Text(c + new Vector2(0f, r + 11f * s), Speed(drift), Ink, 1f, 10.5f * s, 0.5f);
        if (names)
        {
            _p.Text(at + new Vector2(0f, -6f * s), "LANDING     DRIFT", Dim, 1f, 9f * s);
            _p.Text(c + new Vector2(0f, -r - 9f * s), "N", Dim, 0.9f, 8f * s, 0.5f);
        }

        float x0 = 56f * s, xr = FlyWidth * s - 4f * s;
        void Row(float yy, string value, Rgb col, string name, float size = 11.5f)
        {
            _p.Text(at + new Vector2(x0, yy * s), value, col, 1f, size * s);
            if (names) _p.Text(at + new Vector2(xr, yy * s), name, Dim, 1f, 8.5f * s, 1f);
        }
        Row(11f, Dist(Math.Max(0.0, radar)), Ink, "ABOVE GROUND", 13f);
        Row(28f, (vertical >= 0.0 ? "+" : "-") + Speed(Math.Abs(vertical)), vertical < -0.05 ? Ink : Dim, "VERTICAL");

        // The fall from here under gravity alone, and the braking burn: with full thrust the craft sheds its
        // whole speed over speed squared over twice (thrust per mass less gravity). When that length is all
        // the height left, the burn has to start. No air, no slope, no spool-up: it is the latest moment.
        double g = body.Mu / (dist * dist);
        if (vertical < -0.05 && radar > 0.5)
        {
            double fall = (vertical + Math.Sqrt(vertical * vertical + 2.0 * g * radar)) / g;
            Row(44f, Dur(fall), Dim, "TO GROUND", 11f);
            float thrust = _v.FlightComputer.ActiveEnginePerformanceMax.Thrust, mass = _v.TotalMass;
            double push = mass > 0f ? thrust / mass : 0.0;
            if (push > g * 1.02)
            {
                double stop = speed * speed / (2.0 * (push - g)), spare = (radar - stop) / -vertical;
                if (spare <= 0.0) Row(60f, "BURN NOW", Warn, "", 12f);
                else Row(60f, Dur(spare), spare < 10.0 ? Warn : Charge, "TO BURN", 11.5f);
            }
            else Row(60f, thrust > 0f ? "TOO WEAK" : "NO ENGINE", thrust > 0f ? Warn : Dim, "BRAKING", 10.5f);
        }
        return 72f;
    }

    // ---------------------------------------------------------------- DOCKING
    /// <summary>A docking port's place and axes in ecliptic axes, or the craft's own middle and helm when it has none to offer.</summary>
    private readonly record struct PortFrame(double3 Position, double3 Out, double3 Y, double3 Z, bool IsPort);

    private static PortFrame FrameOf(Vehicle v, Part.Connector? connector)
    {
        if (connector is null)
        {
            doubleQuat helm = v.GetHelm2Cce();
            return new PortFrame(v.GetPositionEcl(), double3.UnitX.Transform(helm), double3.UnitY.Transform(helm), double3.UnitZ.Transform(helm), false);
        }
        // the stock docking camera's arithmetic (DockingPort.OnDrawUi): a port's own +X points out of it
        doubleQuat body = v.GetBodyFixed2Ecl();
        doubleQuat port = doubleQuat.Concatenate(connector.Asmb2VehicleAsmb, body);
        double3 place = v.GetPositionEcl() + (connector.PositionVehicleAsmb - v.CenterOfMassAsmb).Transform(body);
        return new PortFrame(place, double3.UnitX.Transform(port), double3.UnitY.Transform(port), double3.UnitZ.Transform(port), true);
    }

    /// <summary>This craft's port: the one the player chose with "Control From Here", or else its first free one.</summary>
    private Part.Connector? MyPort()
    {
        Span<DockingPort> ports = _v.Parts.DockingPorts.Modules;
        if (_v.ControlConnector is { } chosen)
            foreach (DockingPort p in ports)
                if (ReferenceEquals(p.Connector, chosen)) return chosen;
        foreach (DockingPort p in ports)
            if (!p.Docked) return p.Connector;
        return null;
    }

    private float DockSection(Vector2 at, Vehicle other, bool names)
    {
        float s = _ts, dial = 44f * s;
        Vector2 c = at + new Vector2(50f, 52f) * s;
        Part.Connector? theirs = null;
        if (_v.TargetPart is { } part)
        {
            Span<DockingPort> span = part.SubtreeModules.Get<DockingPort>();
            if (span.Length > 0) theirs = span[0].Connector;        // the game's own choice: the first port on the targeted part
        }
        PortFrame mine = FrameOf(_v, MyPort()), tgt = FrameOf(other, theirs);

        double3 gap = tgt.Position - mine.Position;
        double far = gap.Length();
        // Looking out of this port with its -Z up, as the stock docking camera does: its +Y is then to the right.
        Vector2 Seen(double3 d) => new((float)double3.Dot(d, mine.Y), (float)double3.Dot(d, mine.Z));
        // A ring the size of a port (1 m across in the stock parts), seen from 5 m behind this port's face:
        // it is the dial's own size at 0 m, a fifth of it at 20 m, a twentieth at 95 m.
        const double PortRadius = 0.5, Eye = 5.0;
        float shrink = (float)(Eye / (Eye + far));
        Vector2 offset = Seen(gap) * (float)(dial / PortRadius) * shrink;
        bool off = offset.Length() > dial * 1.2f;
        if (off) offset = Vector2.Normalize(offset) * dial * 1.2f;

        float dot = MathF.Max(1f, s * 0.9f);
        _p.Circle(c, dial, Ink, 0.85f);                                                           // this port
        _p.Line(c + new Vector2(0f, -dial), c + new Vector2(0f, -dial - 5f * s), Ink, 0.9f);    // its top
        _p.Line(c + new Vector2(-4f * s, 0f), c + new Vector2(4f * s, 0f), Dim, 0.7f);
        _p.Line(c + new Vector2(0f, -4f * s), c + new Vector2(0f, 4f * s), Dim, 0.7f);

        Vector2 tc = c + offset;
        float tr = MathF.Max(2.5f * dot, dial * shrink);
        _p.Circle(tc, tr, Tgt, off ? 0.5f : 1f, 1.6f * dot);
        double angle = double.NaN;
        bool lined = false;
        if (tgt.IsPort)
        {
            // Roll: the two tops agree when this port's Z lies along the target port's Z (the ALIGN button's own rule).
            Vector2 top = Seen(-tgt.Z);
            top = new Vector2(-top.X, top.Y);
            if (top.Length() > 0.05f) { top = Vector2.Normalize(top); _p.Line(tc + top * tr, tc + top * (tr + 5f * s), Tgt, 1f, 1.6f * dot); }
            // Turn: where the target port faces, against where this one looks. Ten degrees is half the dial,
            // which is also as far off as the game will still latch.
            double3 facing = -tgt.Out;
            angle = Math.Acos(Math.Clamp(double3.Dot(facing, mine.Out), -1.0, 1.0));
            Vector2 lean = Seen(facing) * (dial * 0.5f / (float)Math.Sin(10.0 * DegD));
            if (lean.Length() > dial) lean = Vector2.Normalize(lean) * dial;
            Vector2 pc = c + lean;
            Rgb pcol = angle < 10.0 * DegD ? Pro : Warn;
            _p.Line(pc + new Vector2(-5f, -5f) * s, pc + new Vector2(5f, 5f) * s, pcol, 1f, 1.4f * dot);
            _p.Line(pc + new Vector2(-5f, 5f) * s, pc + new Vector2(5f, -5f) * s, pcol, 1f, 1.4f * dot);
            double3 across = gap - tgt.Out * double3.Dot(gap, tgt.Out);
            lined = mine.IsPort && angle < 10.0 * DegD && across.Length() < 0.5;
        }

        // closing speed along the line between the two, craft to craft as the stock readout has it
        double closing = far > 1e-3 ? -double3.Dot(other.GetVelocityEcl() - _v.GetVelocityEcl(), gap / far) : 0.0;
        float x0 = 106f * s, xr = FlyWidth * s - 2f * s;
        void Row(float yy, string value, Rgb col, string name, float size = 11.5f)
        {
            _p.Text(at + new Vector2(x0, yy * s), value, col, 1f, size * s);
            if (names) _p.Text(at + new Vector2(xr, (yy + 13f) * s), name, Dim, 1f, 8f * s, 1f);
        }
        Row(12f, Dist(far), Ink, "GAP", 13f);
        Row(40f, (closing >= 0.0 ? "+" : "-") + Speed(Math.Abs(closing)), closing > 2.0 && far < 50.0 ? Warn : Ink, "CLOSING");
        if (!double.IsNaN(angle)) Row(68f, (angle / DegD).ToString("F1", CultureInfo.InvariantCulture), angle < 10.0 * DegD ? Ink : Warn, "ANGLE");
        if (lined) _p.Text(c + new Vector2(0f, dial + 13f * s), "LINED UP", Pro, 1f, 10.5f * s, 0.5f);
        else if (!tgt.IsPort || !mine.IsPort)
            _p.Text(c + new Vector2(0f, dial + 13f * s), !tgt.IsPort ? "NO PORT TARGETED" : "NO PORT HERE", Dim, 1f, 9f * s, 0.5f);
        if (names) _p.Text(at + new Vector2(0f, -6f * s), "DOCKING", Dim, 1f, 9f * s);
        return 112f;
    }
}
