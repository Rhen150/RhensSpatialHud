# Rhen's Spatial Hud

By Rhen (GitHub [Rhen150](https://github.com/Rhen150)). The mod's id in KSA and StarMap is `SpatialHud`.

A flight display for Kitten Space Agency drawn in space round the craft, in place of the stock gauge
panels. A prototype, written against KSA 2026.11.16.5901 and loaded by StarMap.

The design came out of three rounds of HTML mockups (2026-11-27). This mod is the last of them made to
work in the game.

## What it shows

- **The sphere.** A navball drawn as a sphere round the craft: the horizon ring, a lattice of angle
  points (a dot every 10 degrees, a small cross every 30), and the markers: velocity, normal, radial,
  the target, the planned burn. Marks on the far side are dimmed, and left out where the craft covers
  them, so it reads as a real sphere with the craft inside it. The prograde mark is the exception: it is
  never left out, and is drawn over the craft where the craft would cover it.
- **The nose mark.** A reticle lies flat against the sphere where the nose meets it, laid out along the
  craft's own right and top, so its tick shows roll and it foreshortens like a real object as the craft
  turns. It is lime green when its inside face is seen (the pilot's view) and amber when it is seen from the
  front, where left and right are swapped. It is never hidden or dimmed. Under the pointer it also gives
  the roll angle and the pitch, yaw and roll rates in degrees a second, the numbers the stock Pitch Yaw
  Roll panel carried.
- **The markers are the autopilot's buttons.** A click on one holds that direction. A bracket marks the
  held one and a dashed arc shows how far the nose still has to turn.
- **Left of the rim.** The throttle arc: white while the engine runs, red while it is shut down, grey
  when nothing can give thrust. The percent and TWR ride the end of the arc. Outside it, a blue arc
  counts down the last five minutes to the planned burn. Under the pointer, above the countdown: the time
  to the burn's middle (MARK IN), its length, the delta-v still to do, and DELETE BURN, as on the stock
  Burn Control.
- **Right of the rim.** One arc and one number per propellant, biggest first, and the batteries. Above
  them, the delta-v. A tank that is not changing dims; one under 15 percent turns red. Only five arcs fit;
  with more substances than that the batteries still keep the fifth. Under the pointer, the total
  propellant mass under the rows.
- **Top of the rim.** The navball's frame as a bent word. With the pointer there, all six frames fan
  out and can be clicked.
- **Bottom of the rim.** MANUAL, RATE, the last held target, RCS, AUTO BURN (when a burn is planned),
  and ALL. ALL fans every attitude option the stock panels have out in rings of bent words that follow
  the rim, below the sphere, or above it where the screen has no room below. The option in force is
  underlined, one that cannot be used now is faint, and the one under the pointer shows its plain name.
  Each group has a colour, and its options a light tint of it: the frames take their markers' colours,
  and the groups with no marker (STAR, ROLL, PROFILE, THRUST, LAYOUT, SPHERE) a pastel each.
- **The corners.** Game time and time warp (a click on the time switches to mission time, T+, the stock
  UT/MET button); the coming events (apoapsis, periapsis, closest approach, and ESCAPE or ENCOUNTER with
  the body the path goes to next) with a triangle that warps to each; the g-load and radiation; the stages as a strip of the game's own
  symbols, where a click fires the next one. Under the pointer, for the stage the pointer is on (or the
  next): its delta-v, thrust to weight and Isp, the ATM or VAC switch for its figures, and the craft's
  total delta-v; RES opens the stock Resource Groups window, and EDIT opens the stock staging list for
  dragging stages into a new order (a second click closes it).
- **The g-load bar** (bottom left) shows the g-force now, with marks at 1 g, at the throttle limiter
  (nine tenths of the structural limit), at the structural limit itself, and a caret at the peak the
  structure has just carried. The game has no separate limit for the crew. Under it, radiation in
  mSv/h, coloured by how bad it is, and under the pointer the dose averaged over one orbit.
- **The glance strip** (top centre, key `top`, moved and scaled like the groups). Gear at the left
  (ProcAeroParts' gear, found by name, so neither mod needs the other; a click raises or lowers it; not
  drawn without gear), then the speed, then a sideways height tape: the ground at its left end, ten times
  higher every tick up to 1000 km, a caret at the height above the ground, the air on the tape as specks
  as thick as the air at each height with a cyan line to the top of the atmosphere, and an orange stretch
  to where the craft will be in ten seconds (red, with the seconds to the ground, when it reaches it).
  Then one height: above the ground in green below 5 km, else the altitude, with the climb or sink rate
  under it. The bulb at the right switches the lights.
- **The game's top-of-screen messages** in the HUD's look while it is on: the Crew Clock, moved to the
  left edge, small and dim until a kitten is close to harm (every crewed craft's next life support or
  radiation event, the most urgent at rest, all of them under the pointer;
  a click opens the stock Life Support window or switches to that craft) and the alerts under it
  (paused, warp, life support, load, the ten-second messages). Each alert still decides for itself when
  it shows; only the drawing is replaced (`src/Alerts.cs`, two Harmony patches).
- **Reset UI** (a thick orange-red circular arrow in the screen's very bottom right corner, there whenever the HUD
  is on). One click puts every panel and group back in its own place and size and the navball back on
  the craft. The bottom-right group sits a little left of the corner to leave it room.

- **The crew** (bottom left, above the g-load bar). Each kitten's live face camera, cut to a circle. The
  game has two face cameras, so two kittens show at a time. A portrait's ring takes a colour, and a line
  of text appears under it, only for a kitten in trouble. On a spacewalk the suit's time left always
  shows. With the pointer there: the name, the acute and lifetime radiation doses with the net rate, what is
  coming in and the time to radiation sickness, and EVA and MOVE (with the reason when EVA is refused),
  which do what the stock buttons do. With more than two aboard, two small arrows step along the crew. Life support is here too: under the
  pointer, how long the air, water, food and CO2 scrubber last, each coloured as it runs short; at rest,
  only a line naming the one that is short, and nothing while all is well.

Names and buttons stay hidden until the pointer is over their area.

## Using it

There are no keys (the owner's choice, 2026-11-27: the game uses them already, Control and backslash
opens its console). Three buttons sit in a row at the bottom right of the navball. Their shapes, sizes
and places are the owner's own drawing, sized against the navball.

| Button | Does |
| --- | --- |
| Scale, blue | Press and pull away from the navball to make it bigger, towards it for smaller. |
| Move, yellow | Press and pull to move the navball. Pulled while the navball is round the craft, it takes the navball off the craft, which is the change to the panels style. |
| Settings, magenta | Click for a list along the rim: STYLE (CRAFT, PANELS, RESET), SPHERE (STEADY, VEHICLE), NAMES (HOVER, ALWAYS) and HUD OFF. |

| Airplane, teal | Click for airplane mode. Lit while it is on. |
| Rocket, orange | Click for rocket mode, the usual one. Lit while it is on. |

The two mode pictures are the mod's own, kept simple; the other three are the owner's drawings.

**Two modes.** *Rocket*: the sphere carries the orbit's markers, as described above. *Airplane*: the
sphere becomes a flying instrument. The navball goes to the surface frame; every marker but the flight
path (where the craft is really going) and the target is hidden, and the flight path carries the angle
between it and the nose (AOA). A pitch ladder runs beside the nose, a rung every ten degrees; the compass
round the horizon is numbered in tens of degrees; the nose's readout gains the bank angle and which wing
is low. Just inside the rim, on the left: speed over the ground, Mach and dynamic pressure; on the right:
height above the ground, climb or sink rate, and a warning (SINK RATE when coming down fast close to the
ground, otherwise the time to the ground once under a minute). Off the craft the ball also has the
classic bank scale at its top. The flight panel's AIR section steps aside in this mode, since the sphere
carries it; LANDING, with the braking burn countdown a rocket needs, shows in both modes.

With the HUD off, the settings button alone stays in the screen's bottom right corner, and a click on it
switches the HUD back on.

**Two styles.** The style says where the navball is. *On the craft*: the sphere is round the craft.
*Panels*: the navball is a panel of its own, moved and scaled with its buttons. Off the craft the ball is
read like a classic navball: looking along the nose, with the craft's top up. Left of its three buttons
there is then a small part-filled circle that sets how dark the disc behind the navball is, from clear to
solid; press and pull it right or up for darker. The disc is coloured like a classic navball. The
ground is green, and it is the body as the craft sees it: half the ball on the ground, and a smaller
patch round straight down the higher the craft is. The sky is cyan at the ground and fades to black by
the top of the atmosphere.

**The four groups** start in the screen's corners. In both styles each has its own scale and move
buttons at its bottom right, the same two pictures. A group's scale button changes the size its text and
symbols are drawn at. RESET in the settings list puts every place and size back.

**The orbit panel** starts at the left edge, half way up, and has the same scale and move buttons.
It is two small dials. *Inclination*: the body seen from over its equator, so the equator is a level
line and the orbit is a line tilted by the inclination (leaning the other way past 90 degrees, a
retrograde orbit). The craft is a dot that runs up and down the tilted line. *Orbit*: the orbit seen from
above its own plane, round a green disc for the surface inside a cyan band for the atmosphere. The line
is red wherever it is inside the atmosphere or the ground, and small rings mark periapsis and apoapsis.
It is drawn to true scale, so an ellipse is an ellipse with the body at its focus and an escape path is
an open curve. In a low orbit that means the body nearly fills the dial, with the atmosphere and the orbit
as thin lines just outside it; the panel's scale button makes it all bigger. Under the
dials: the inclination in degrees, the period, and the eccentricity.

Also on the orbit dial: the night side of the body shaded, and the stretch of the orbit in its shadow
drawn faint (under the pointer, how long each time round is spent there); two magenta ticks, AN and DN,
where the orbit crosses the equator; a thick orange stretch for the next ten minutes of travel; a red
cross where the path next meets the top of the atmosphere (or the ground of a body with none), with the
time until then as ENTRY or IMPACT. With a target round the same body, its orbit and place are drawn in
the target's colour, a second line on the inclination dial shows its tilt, and a second number says how
far apart the two orbit planes are. With a burn planned, a diamond marks where it starts and the orbit it
leads to is dashed in the burn's colour.

**The flight panel** sits near the right edge and has the same scale and move buttons. It is three
sections, each shown only while it has something to say. *AIR*, moving through an atmosphere: how far the
nose is off the direction of travel, the dynamic pressure on a bar that ends at the pressure the game
breaks a craft at, and the Mach number. This build of the game has no heating, so none is shown.
*LANDING*, coming down within 30 km of the ground or flying low: height above the ground itself, vertical
speed, sideways drift as an arrow on a compass, time to the ground, and the time left before a
full-throttle braking burn must start. *DOCKING*, within 2 km of a targeted craft: the view out of this
craft's docking port. The dial's ring is this port; the target port is a second ring that grows as the gap
closes and lies on the dial's ring at 0 m. Where it sits says which way to slide, a small cross says which
way to turn (green inside the 10 degrees the game will latch at), and a tick on each ring shows roll.
"This port" is the one chosen with the game's Control From Here, or else the craft's first free port; the
target port is the one on the part targeted through the game's own menu.

**Warp to the burn.** With a burn planned, WARP appears beside AUTO BURN on the bottom of the rim. It does
what the stock button did: time runs fast until three seconds before ignition, and a second click stops it.

**Power.** The charge row beside the sphere also says how long the charge lasts at the present drain, or
how fast it is charging.

**Two sphere sizes** (the first layout only). *Steady*: about a third of the screen's height, so the
rim's instruments are always the same size. *The vehicle's size*: just outside the hull, so it grows
and shrinks on screen with the camera's distance, up to what fits the screen.

Settings are in `%USERPROFILE%\Documents\My Games\Kitten Space Agency\SpatialHud\settings.txt` and are
read again whenever the file changes. `names_shown = true` shows every name all the time, `scale`
changes the size of text and symbols, `craft_scale` (0.5 to 2) is the size of the sphere round the craft,
`nav_backing` (0 to 1) is how dark the disc behind the detached navball is, and `size_tl`, `size_tr`, `size_bl` and `size_br` (0.6 to 2.2) are the four
groups' own sizes. The log is
`%USERPROFILE%\Documents\My Games\Kitten Space Agency\logs\SpatialHud.log`.

## What it leaves alone

While it is on, these stock gauges are switched off, and switched back on when it goes off: Navball,
Engine Control, Telemetry, Radiation, Autopilot Settings, Altitude, Resources, Game Time, Attitude
Indicators, Rendezvous Control, Burn Control, Sequences, Crew Portraits. The burn editor stays as it is by the owner's
choice (2026-11-27): it is already on the trajectory, and stock UI that is already spatial is not to be
replaced. The spacewalk controls are not replaced yet.

The game refreshes the stages' delta-v only while its Engine Control or staging panel is switched on. While
the HUD is on, the game's pointer to the Engine Control panel is set to the burn editor's panel, which is
always on, so the delta-v stays live; the real one is put back when the HUD goes off
(`SpatialHudMod.StandInForEngineControl`). A HUD layout saved in the game while this
mod is on would record those gauges as switched off.

## Not done yet

- Spacewalk controls, and anything for a kitten on EVA.
- Its own typeface. It uses the game's font, which has no degree sign or multiplication sign.
- Throttle, RCS translation and the like stay on the keyboard, as in the stock game.

## Building and testing

    cd %USERPROFILE%\Documents\1d_personal_projects\KSA_Modding\SpatialHud
    bash tools/deploy.sh            # build and copy into the game's mods folder
    bash tools/deploy.sh --enable   # and switch it on in the game's manifest
    bash tools/test_ksa.sh          # the unattended in-game check: one launch, twelve pictures
    bash tools/film_ksa.sh          # a 90-second video of a scripted tour, into film/

The check (`src/Scenario.cs`) spawns `CatapultTestRocket` from the vehicle library, puts it in a low
orbit, sets a target, and walks through both layouts and both sphere sizes, taking a picture at each
step into `My Games\Kitten Space Agency\exports\screenshots`. It refuses to start while KSA is running,
and it closes only the game it started.

The film script plays a scripted tour with captions (`Film` in `src/Scenario.cs`) and records the game's
window alone with ffmpeg's `gfxcapture`, by window handle: nothing else on the screen is in the video.

SpatialHud stays off for a launch in which another mod's test is starting (it looks for
`*_scenario.txt` in the logs folder before the mods load), so it does not appear in their pictures.

## Files

| File | Holds |
| --- | --- |
| `src/Hud.cs` | The display: layout, the sphere's projection, every readout and control, the orbit panel. |
| `src/HudFlight.cs` | The flight panel: the air, landing and docking sections. |
| `src/Pen.cs` | Drawing: thin lines with a dark edge, arcs, text, text bent along a circle. |
| `src/SpatialHudMod.cs` | The mod's entry: drawing each frame, hiding the stock gauges, staying out of other tests. |
| `src/Log.cs` | The log and the settings file. |
| `src/Scenario.cs` | The unattended in-game check. |
