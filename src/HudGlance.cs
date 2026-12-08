using System.Globalization;
using System.Numerics;
using System.Reflection;
using Brutal.Numerics;
using KSA;

namespace SpatialHud;

/// <summary>
/// The glance strip, at the top centre of the screen (key "top", moved and scaled like the other groups). The
/// owner asked for it 2026-11-28: "one more 'at a glance' UI that goes in the top center in the same style as
/// the rest of our UI. it should have an atmosphere indicator (not just a dial but something to visually
/// indicate atmospheric pressure) altitude, velocity, gear and light status and altitude as height."
///
/// <para>Second layout, the same day: another session's mockup (https://claude.ai/artifact/XKZnW2WV63JPvYCRJQLgmX),
/// which the owner approved ("go ahead and build the other agents top strip redesign"). The numbers below are
/// that mockup's, in the strip's own units: 672 wide, 68 tall, drawn about its top centre.</para>
///
/// <para>Third layout, 2026-12-05. Rhen: "can you clear the speedometer and altimeter on the navball and lets just
/// leave it to the top bar to display that? lets make them a bit more prominant on the top one. ideally the
/// speedometer would show an adaptive readout for anything with horizontal wings whether or not it's about to
/// stall (yellow for close, red for stall) with a small 'stall' and something else short to indicate close to
/// stall." So the strip is the only place the speed and the height are written. Both numbers are half as big
/// again (22 against 15) with their units small beside them, and the strip is 760 wide to make the room: the
/// tape and everything right of it moved 44 to the right. What the navball's sides carried in airplane mode
/// came here with them: the Mach number and the dynamic pressure under the speed, and the seconds to the
/// ground on the rate line. The speed's colour is the stall readout (see "Speed" below).</para>
///
/// <para>Left to right:</para>
/// <list type="bullet">
/// <item><b>Gear</b> (x 36): the landing gear of the ProcAeroParts mod, which owns the only gear in the game,
/// green and down or grey and up. A click raises or lowers it. With no gear aboard, nothing is drawn. It is
/// found by name at run time, so neither mod needs the other.</item>
/// <item><b>Speed</b>, right-aligned at x 216: against the ground while inside the atmosphere or low, against
/// the body's centre above it, with a small tilted ring before it while it is the orbital speed. Under it, in
/// air, the Mach number and the dynamic pressure (Q, amber and then red towards the pressure the game breaks a
/// craft at). The stall readout: with the ProcAeroParts mod and wings aboard, the number is amber and a small
/// BUFFET stands over it while the main wing's worst strip is at 0.8 of its stall angle or more, and red with
/// STALL at the stall angle or past it (WingFlight.StallShare there, found by name, so neither mod needs the
/// other; it answers nothing on the ground, under 10 m/s, from Mach 2, or where the wings could carry next to
/// nothing). 0.8 is about 1.12 times the stall speed in level flight; ProcAeroParts' own angle-of-attack
/// limiter holds 0.88, so a pull held on the limiter reads BUFFET. Each colour lets go a little under where it
/// came on (0.76 and 0.95), so it does not flicker. BUFFET is this mod's pick for the owner's "something else
/// short": the aviation word for the shake that comes before the stall.</item>
/// <item><b>The height tape</b>, x 244 to 484 along y 31: the ground at its left end, then ten times higher
/// every 40 units, 1 m to 1000 km (x = 244 + 40 log10 h). A caret marks the craft at its height above the
/// ground under it. The air lies on the tape: specks as thick as the air is at each height (the body's own
/// pressure at that height, square root, as the first layout's air window had it) over a ground that fades
/// from sky to black, and a cyan line from the ground to the top of the atmosphere, with a tick there. A
/// body without air has a bare tape. An orange stretch from the caret shows where the craft will be in ten
/// seconds at its present climb or sink; when that reaches the ground it turns red, and the rate line
/// counts the seconds to the ground. The pressure at the craft is written under the tape's ground end.</item>
/// <item><b>One height number</b> at x 514: the altitude above the mean surface, or below 5 km of height above
/// the ground that height instead, in green, with a small ground mark before it. Under it the climb or
/// sink rate, with the seconds to the ground at that sink once they are under a minute (amber; red inside ten
/// seconds, or sinking faster than 8 m/s under 400 m).</item>
/// <item><b>Lights</b> (x 724): a bulb, yellow while the craft's lights are on. A click switches them.</item>
/// </list>
/// <para>Names and the tape's scale show only under the pointer, as everywhere else on the HUD. The 5 km
/// switch, the ten seconds and the 1000 km top are the mockup's own picks, shown to the owner and not
/// remarked on.</para>
/// </summary>
internal sealed partial class Hud
{
    private Vector2 _aTop;
    private const float GlanceWidth = 760f, GlanceHeight = 68f;
    private static readonly Rgb Bulb = new(0xff, 0xe0, 0x6a), Leaf = new(0x4d, 0xf0, 0x7a);

    /// <summary>The bottom of the strip on screen, so the game's crew clock and alerts start below it.</summary>
    public float GlanceBottom { get; private set; }

    private void Glance()
    {
        if (!Shown("top")) { GlanceBottom = _vpMin.Y + _top; return; }
        _ts = _ts0 * Settings.PanelScale("top");
        try { GlanceBody(); }
        finally { _ts = _ts0; }
    }

    private void GlanceBody()
    {
        float s = _ts;
        Vector2 o = _aTop - new Vector2(GlanceWidth * 0.5f * s, 0f);           // the strip's top left
        Vector2 end = o + new Vector2(GlanceWidth, GlanceHeight) * s;
        GlanceBottom = end.Y;
        // the black behind the strip (Settings.TopBacking, the opacity control on its bar), and the bar on top of it
        Frame("top", o, end, new Vector2(10f, 6f) * s);
        Vector2 P(float x, float y) => o + new Vector2(x, y) * s;
        bool names = Settings.NamesShown || ForceNames
            || (_mouse.X >= o.X - 8f && _mouse.X <= end.X + 8f && _mouse.Y >= o.Y - 6f && _mouse.Y <= end.Y + 6f);

        var body = _v.Parent;
        ref readonly StateVectors sv = ref _v.Orbit.StateVectors;
        double dist = sv.PositionCci.Length();
        double radius = body?.MeanRadius ?? 0.0;
        double altitude = radius > 1.0 ? dist - radius : 0.0;
        PhysicalAtmosphere? air = body?.GetPhysicalAtmosphere();
        double top = air?.Height ?? 0.0;
        double radar = _v.GetRadarAltitude();
        if (!double.IsFinite(radar) || radar > 1e9) radar = altitude;
        double groundAlt = altitude - radar;                                    // the ground under the craft, above the mean surface
        double vertical = dist > 1.0 ? double3.Dot(sv.VelocityCci, sv.PositionCci / dist) : 0.0;
        ref readonly PhysicsEnvironment env = ref _v.PhysicsEnvironment;

        // the columns: the gear, the speed's right edge, the tape, the height's left edge, the lights
        const float GearX = 36f, SpeedX = 216f, X0 = 244f, X1 = 484f, Ty = 31f, HeightX = 514f, LightX = 724f;
        // a big number with its unit small beside it ("123 m/s", "12.3 km"), centred on at.Y; the width drawn
        float Big(Vector2 at, string text, Rgb col, float align)
        {
            int cut = text.LastIndexOf(' ');
            string number = cut > 0 ? text[..cut] : text, unit = cut > 0 ? text[(cut + 1)..] : "";
            float nw = _p.TextWidth(number, 22f * s), uw = _p.TextWidth(unit, 11f * s), gap = unit.Length > 0 ? 4f * s : 0f;
            Vector2 left = at - new Vector2((nw + gap + uw) * align, 0f);
            _p.Text(left, number, col, 1f, 22f * s);
            if (unit.Length > 0) _p.Text(left + new Vector2(nw + gap, 4.5f * s), unit, col, 0.85f, 11f * s);
            return nw + gap + uw;
        }
        // the tape's own scale: x for a height above the ground
        static float Tx(double h) => X0 + 40f * (float)Math.Clamp(Math.Log10(Math.Max(1.0, h)), 0.0, 6.0);

        // --- the air on the tape: a fading ground, specks, and the cyan line to the top of the atmosphere
        if (air is not null && top > 1.0)
        {
            float xTop = Tx(top - groundAlt);
            const int Steps = 24;
            for (int i = 0; i < Steps; i++)
            {
                float xa = X0 + 1f + (xTop - X0 - 1f) * i / Steps, xb = X0 + 1f + (xTop - X0 - 1f) * (i + 1) / Steps;
                double h = Math.Pow(10.0, ((xa + xb) * 0.5 - X0) / 40.0) + groundAlt;
                double thin = Math.Clamp(h / top, 0.0, 1.0);
                thin = thin * thin * (3.0 - 2.0 * thin);
                _p.RectFilled(P(xa, 17f), P(xb, Ty), Mix(BackSky, BackSpace, (float)thin), 0.55f);
            }
            for (float x = X0 + 2f; x < xTop; x += 2f)
            {
                double h = Math.Pow(10.0, (x - X0) / 40.0) + groundAlt;
                double atm = air.ComputePressureAtAltitude(Math.Max(0.0, h)) / 101325.0;
                float chance = 0.25f * (float)Math.Clamp(Math.Sqrt(Math.Max(0.0, atm)), 0.0, 1.6);
                for (float y = 17.5f; y < Ty - 1.5f; y += 2f)
                {
                    uint hash = (uint)(x * 73856093f) ^ (uint)(y * 19349663f);
                    hash = (hash ^ (hash >> 13)) * 0x5bd1e995u;
                    hash ^= hash >> 15;
                    if ((hash & 0xffff) / 65535f >= chance) continue;
                    Vector2 q = P(x + (hash >> 16 & 7) * 0.2f, y);
                    _p.RectFilled(q, q + new Vector2(1.3f, 1.3f) * s, Ink, 0.9f);
                }
            }
            _p.Line(P(X0 + 1f, Ty), P(MathF.Min(xTop, X1), Ty), BackSky, 1f, 2f);
            if (xTop <= X1) _p.Line(P(xTop, 26f), P(xTop, 36f), BackSky, 1f);
        }

        // --- the tape: hairline, a tick each decade, the ground
        _p.Line(P(X0, Ty), P(X1, Ty), Dim, 1f);
        for (int k = 1; k <= 6; k++) _p.Line(P(X0 + 40f * k, 27.5f), P(X0 + 40f * k, 34.5f), Dim, 1f);
        _p.Line(P(X0, 13f), P(X0, 37f), Leaf, 1f, 2f);

        // --- ten seconds ahead, then the caret
        float xc = Tx(radar);
        double ahead = radar + vertical * 10.0;
        bool hits = ahead <= 0.0 && vertical < 0.0;
        float xe = hits ? X0 + 2f : Tx(ahead);
        if (MathF.Abs(xe - xc) > 1f)
        {
            Rgb sc = hits ? Warn : Nose;
            _p.Line(P(xc, Ty), P(xe, Ty), sc, 1f, 2.6f);
            float dir = MathF.Sign(xe - xc);
            _p.Line(P(xe - dir * 4f, 27f), P(xe, Ty), sc, 1f, 1.4f);
            _p.Line(P(xe, Ty), P(xe - dir * 4f, 35f), sc, 1f, 1.4f);
        }
        _p.Triangle(P(xc - 4f, 8f), P(xc + 4f, 8f), P(xc, 15f), Ink, 1f, true);
        _p.Line(P(xc, 15f), P(xc, Ty), Ink, 1f);

        // --- speed, left of the tape, and the stall readout in its colour
        bool low = top > 1.0 ? altitude < top * 1.1 : altitude < 30000.0;
        double speed = low ? _v.GetSurfaceSpeed() : sv.VelocityCci.Length();
        double share = low ? StallShare() : double.NaN;
        if (double.IsNaN(share)) _stall = 0;
        else if (share >= 1.0 || (_stall == 2 && share >= 0.95)) _stall = 2;
        else if (share >= 0.8 || (_stall >= 1 && share >= 0.76)) _stall = 1;
        else _stall = 0;
        Rgb speedCol = _stall == 2 ? Warn : _stall == 1 ? Charge : Ink;
        float sw = Big(P(SpeedX, 25f), Speed(speed), speedCol, 1f);
        if (_stall != 0) _p.Text(P(SpeedX, 7f), _stall == 2 ? "STALL" : "BUFFET", speedCol, 1f, 9.5f * s, 1f);
        if (!low)
        {
            // a small tilted ring with a dot on it: the speed is the orbital one
            Vector2 c = P(SpeedX, 25f) - new Vector2(sw + 14f * s, 0f);
            const int N = 20;
            Vector2 prev = default;
            for (int i = 0; i <= N; i++)
            {
                float t = i * MathF.Tau / N, ca = MathF.Cos(-20f * Deg), sa = MathF.Sin(-20f * Deg);
                Vector2 e = new(7f * MathF.Cos(t), 3.8f * MathF.Sin(t));
                Vector2 p = c + new Vector2(e.X * ca - e.Y * sa, e.X * sa + e.Y * ca) * s;
                if (i > 0) _p.Line(prev, p, Ink, 1f);
                prev = p;
            }
            _p.Disc(c + new Vector2(6f, -3.2f) * s, 1.6f * s, Ink, 1f);
        }
        // under it, in air: the Mach number, and left of that the dynamic pressure against the game's breaking limit
        bool inAir = low && env.SpeedOfSound > 1f && env.AtmosphericDensity > 0f;
        if (inAir)
        {
            float mw = _p.Text(P(SpeedX, 47f), "M " + (speed / env.SpeedOfSound).ToString("F2", CultureInfo.InvariantCulture), Dim, 1f, 10f * s, 1f);
            double q = _v.ComputeDynamicPressure(), limit = _v.StructuralLoad.MaxDynamicPressure;
            if (!(limit > 0.0)) limit = 200e3;
            double part = q / limit;
            _p.Text(P(SpeedX, 47f) - new Vector2(mw + 10f * s, 0f), "Q " + Pressure(q).ToUpperInvariant(), part > 0.85 ? Warn : part > 0.6 ? Charge : Dim, 1f, 10f * s, 1f);
        }

        // --- one height number: height above the ground when low, else altitude
        bool agl = radar < 5000.0;
        if (agl)
        {
            _p.Line(P(HeightX - 19f, 30f), P(HeightX - 7f, 30f), Leaf, 1f, 1.2f);
            for (int k = 0; k < 3; k++) _p.Line(P(HeightX - 16f + 4f * k, 32.5f), P(HeightX - 17.5f + 4f * k, 35.5f), Leaf, 1f, 1.2f);
        }
        Big(P(HeightX, 25f), Dist(agl ? radar : altitude), agl ? Leaf : Ink, 0f);

        // --- second line: the pressure here, and the climb or sink with the seconds to the ground
        double here = env.AtmosphericPressure / 101325.0;
        string pressure = here < 1e-6 ? "VACUUM" : here < 0.01 ? string.Create(CultureInfo.InvariantCulture, $"{env.AtmosphericPressure:0} PA") : string.Create(CultureInfo.InvariantCulture, $"{here:0.00} ATM");
        _p.Text(P(X0, 47f), pressure, Dim, 1f, 10f * s);
        string rate = Math.Abs(vertical) < 0.5 ? "LEVEL"
            : string.Create(CultureInfo.InvariantCulture, $"{(vertical >= 0 ? "CLIMB" : "SINK")} {Math.Abs(vertical):0} M/S");
        double toGround = vertical < -0.5 && radar > 0.5 ? radar / -vertical : double.PositiveInfinity;
        bool sinking = radar < 400.0 && vertical < -8.0;          // the navball's old SINK RATE warning
        if (toGround < 60.0) rate += string.Create(CultureInfo.InvariantCulture, $" · {toGround:0} S");
        _p.Text(P(HeightX, 47f), rate, hits || sinking ? Warn : toGround < 60.0 ? Charge : Dim, 1f, 10f * s);

        // --- gear (ProcAeroParts), far left
        int gear = GearState(out bool up);
        if (gear != 0)
        {
            Rgb col = up ? Dim : Leaf;
            if (up)
            {
                _p.Line(P(GearX - 8f, 16f), P(GearX + 8f, 16f), col, 1f, 1.6f);
                _p.Circle(P(GearX, 24f), 6f * s, col, 1f, 1.6f);
            }
            else
            {
                _p.Line(P(GearX, 12f), P(GearX, 21f), col, 1f, 1.6f);
                _p.Circle(P(GearX, 27f), 6f * s, col, 1f, 1.6f);
            }
            _hits.Add(new Hit("glance:gear", P(GearX - 14f, 8f), P(GearX + 14f, 36f), () => SetGear(!up), null));
        }

        // --- lights, far right
        bool on = _v.LightsOn;
        Rgb lc = on ? Bulb : Dim;
        _p.Circle(P(LightX, 21f), 5.5f * s, lc, 1f, 1.4f);
        _p.Line(P(LightX - 2.5f, 28f), P(LightX + 2.5f, 28f), lc, 1f, 1.4f);
        if (on)
            for (int k = 0; k < 5; k++)
            {
                float ang = (200f + 35f * k) * Deg;
                Vector2 d = new(MathF.Cos(ang), MathF.Sin(ang));
                _p.Line(P(LightX, 21f) + d * 8f * s, P(LightX, 21f) + d * 11f * s, lc, 1f);
            }
        _hits.Add(new Hit("glance:lights", P(LightX - 14f, 7f), P(LightX + 14f, 34f), () => _v.ToggleLights(), null));

        // --- names and the tape's scale, under the pointer only
        if (names)
        {
            if (gear != 0) _p.Text(P(GearX, 61f), up ? "GEAR UP" : "GEAR DOWN", Dim, 1f, 9f * s, 0.5f);
            _p.Text(P(SpeedX, 61f), low ? (inAir ? "DYNAMIC PRESSURE   MACH   SURFACE SPEED" : "SURFACE SPEED") : "ORBITAL SPEED", Dim, 1f, 9f * s, 1f);
            string[] ticks = { "10m", "100m", "1km", "10km", "100km" };
            for (int k = 0; k < ticks.Length; k++) _p.Text(P(X0 + 40f * (k + 1), 61f), ticks[k], Dim, 1f, 9f * s, 0.5f);
            _p.Text(P(HeightX, 61f), agl ? "ABOVE GROUND" : "ALTITUDE", Dim, 1f, 9f * s);
            _p.Text(P(LightX, 61f), on ? "LIGHTS ON" : "LIGHTS OFF", Dim, 1f, 9f * s, 0.5f);
        }
    }

    // ---------- the stall readout of ProcAeroParts, found by name ----------
    private static bool _stallLooked;
    private static MethodInfo? _stallShare;
    /// <summary>The speed's colour now: 0 plain, 1 near the stall (BUFFET), 2 stalled (STALL).</summary>
    private int _stall;

    /// <summary>
    /// How near its stall this craft's main wing is, 1 being the stall: ProcAeroParts' WingFlight.StallShare(vehicle).
    /// Not a number without that mod, without wings, or while that mod has nothing to say (on the ground, too slow).
    /// </summary>
    private double StallShare()
    {
        if (!_stallLooked)
        {
            _stallLooked = true;
            try
            {
                Type? t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ProcAeroParts.Ksa.WingFlight", false)).FirstOrDefault(x => x is not null);
                _stallShare = t?.GetMethod("StallShare", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, new[] { typeof(Vehicle) });
                Log.Info(_stallShare is not null ? "glance: ProcAeroParts stall readout found" : "glance: no ProcAeroParts stall readout in this game");
            }
            catch (Exception e) { Log.Error($"glance: looking for ProcAeroParts' stall readout: {e.Message}"); }
        }
        if (_stallShare is null) return double.NaN;
        try { return _stallShare.Invoke(null, new object[] { _v }) is double share ? share : double.NaN; }
        catch (Exception e) { Log.ErrorOnce("glance stall", e); return double.NaN; }
    }

    // ---------- the heading hold of ProcAeroParts, found by name ----------
    private static bool _holdLooked;
    private static FieldInfo? _holdOn, _holdHeading, _holdClimb;
    private static MethodInfo? _holdFlies;

    /// <summary>
    /// True while ProcAeroParts' heading hold flies this craft, with the heading (degrees from north, east +) and the
    /// climb (degrees of its path above the horizon) it is asked for: HeadingHold.Heading, HeadingDeg, ClimbDeg, and
    /// CommandFor(vehicle), which answers only for the craft the hold is flying. False without that mod.
    /// </summary>
    private bool HoldWanted(out double headingDeg, out double climbDeg)
    {
        headingDeg = climbDeg = 0.0;
        if (!_holdLooked)
        {
            _holdLooked = true;
            try
            {
                Type? t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ProcAeroParts.Ksa.HeadingHold", false)).FirstOrDefault(x => x is not null);
                const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                _holdOn = t?.GetField("Heading", F);
                _holdHeading = t?.GetField("HeadingDeg", F);
                _holdClimb = t?.GetField("ClimbDeg", F);
                _holdFlies = t?.GetMethod("CommandFor", F, new[] { typeof(Vehicle) });
                Log.Info(_holdFlies is not null ? "navball: ProcAeroParts heading hold found" : "navball: no ProcAeroParts heading hold in this game");
            }
            catch (Exception e) { Log.Error($"navball: looking for ProcAeroParts' heading hold: {e.Message}"); }
        }
        if (_holdOn is null || _holdHeading is null || _holdClimb is null || _holdFlies is null) return false;
        try
        {
            if (_holdOn.GetValue(null) is not true || _holdFlies.Invoke(null, new object[] { _v }) is null) return false;
            headingDeg = Convert.ToDouble(_holdHeading.GetValue(null), CultureInfo.InvariantCulture);
            climbDeg = Convert.ToDouble(_holdClimb.GetValue(null), CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception e)
        {
            Log.Error($"navball: reading ProcAeroParts' heading hold: {e.Message}");
            _holdFlies = null;
            return false;
        }
    }

    // ---------- the gear of ProcAeroParts, found by name ----------
    private static bool _gearLooked;
    private static MethodInfo? _gearList, _gearAnyUp, _gearSet;

    /// <summary>Whether the craft has any ProcAeroParts gear (1) or none (0), and whether any of it is up.</summary>
    private int GearState(out bool up)
    {
        up = false;
        if (!_gearLooked)
        {
            _gearLooked = true;
            try
            {
                Type? t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ProcAeroParts.Ksa.GearParts", false)).FirstOrDefault(x => x is not null);
                const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                _gearList = t?.GetMethod("Gear", F, new[] { typeof(Vehicle) });
                _gearAnyUp = t?.GetMethod("AnyUp", F, new[] { typeof(Vehicle) });
                _gearSet = t?.GetMethod("Set", F, new[] { typeof(Vehicle), typeof(bool) });
                Log.Info(_gearList is not null ? "glance: ProcAeroParts gear found" : "glance: no ProcAeroParts gear in this game");
            }
            catch (Exception e) { Log.Error($"glance: looking for ProcAeroParts gear: {e.Message}"); }
        }
        if (_gearList is null || _gearAnyUp is null) return 0;
        try
        {
            if (_gearList.Invoke(null, new object[] { _v }) is not System.Collections.IEnumerable list || !list.GetEnumerator().MoveNext()) return 0;
            up = _gearAnyUp.Invoke(null, new object[] { _v }) is true;
            return 1;
        }
        catch (Exception e) { Log.ErrorOnce("glance gear", e); return 0; }
    }

    private void SetGear(bool up)
    {
        try { _gearSet?.Invoke(null, new object[] { _v, up }); }
        catch (Exception e) { Log.ErrorOnce("glance gear set", e); }
    }
}
