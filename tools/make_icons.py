#!/usr/bin/env python3
"""Turns the panel icon drawings (tools/icons.json, SVG on a 24 unit square) into src/Icons.cs.

The drawings are the ones on the design canvas "KSA mod panels: proposed look", artboard "Panel icons and menu"
(Rhen picked them, 2026-12-06). The game has no SVG, so every curve is cut into short straight pieces here, once,
and the mod draws the pieces with its own pen (Chrome.Icon).

    python tools/make_icons.py          # writes src/Icons.cs

Each icon becomes a list of shapes. A shape is one run of points that is stroked, filled, or both, in the icon's own
color ("current") or in a fixed one. Supported SVG: path (M L H V C A Z, either case), circle, ellipse with rotate().
"""
import json, math, re, os, sys

HERE = os.path.dirname(os.path.abspath(__file__))
J = json.load(open(os.path.join(HERE, "icons.json"), encoding="utf-8"))
ICONS = {k: v[1] for k, v in J["icons"].items()}
# Not on the icons artboard, added for the game:
#   rocket: the Stages rocket in one piece, the navball's rocket button (Rhen, 2026-12-06, drawn on the "KSA today" board)
#   events: the top-right group (coming events) had no icon on the canvas. A short list with a marker. Claude's, unreviewed.
#   menu:   two stacked panels, the panel menu's own mark on the "KSA today" board
ICONS["rocket"] = '<path d="M12 2.7c2.2 1.7 3.1 3.6 3.1 6v9.4H8.9V8.7c0-2.4.9-4.3 3.1-6z"/><path d="M8.9 13.7l-3.4 3v2.9l3.4-1.6M15.1 13.7l3.4 3v2.9l-3.4-1.6"/><path d="M10.9 18.1l-.9 3.3h4l-.9-3.3"/>'
ICONS["events"] = '<path d="M9.5 6.5h11M9.5 12h11M9.5 17.5h11"/><path d="M3.5 4l3.5 2.5-3.5 2.5z" fill="currentColor"/><path d="M4 12h2M4 17.5h2"/>'
ICONS["menu"] = '<path d="M4 8.5h11v9H4z"/><path d="M8 8.5v-3h11v9h-4"/>'
#   catapult: LaunchCatapult's panel (Rhen, 2026-12-09: "make the launch catapult UI consistant with the rest of the other
#             spatial UIs? it also needs an icon"). The track running flat and then pulling up, a dart leaving its end,
#             and two amber speed lines. Claude's, unreviewed.
ICONS["catapult"] = '<path d="M2 20h7.5c4.5 0 8-3.2 11-9"/><path d="M14.5 10.5L21 3.5l-1.6 7.6z" fill="currentColor" stroke="none"/><path d="M3 16h4.5M5 12.5h3.5" stroke="#FFC857"/>'

NUM = re.compile(r"[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?")

def arc_points(x0, y0, rx, ry, phi, large, sweep, x1, y1, step=math.radians(12)):
    """SVG endpoint arc to points (W3C implementation notes F.6.5)."""
    if rx == 0 or ry == 0 or (x0 == x1 and y0 == y1): return [(x1, y1)]
    rx, ry = abs(rx), abs(ry); c, s = math.cos(phi), math.sin(phi)
    dx, dy = (x0 - x1) / 2, (y0 - y1) / 2
    xp, yp = c * dx + s * dy, -s * dx + c * dy
    lam = xp * xp / (rx * rx) + yp * yp / (ry * ry)
    if lam > 1: k = math.sqrt(lam); rx *= k; ry *= k
    num = max(0.0, rx * rx * ry * ry - rx * rx * yp * yp - ry * ry * xp * xp)
    den = rx * rx * yp * yp + ry * ry * xp * xp
    co = (1 if large != sweep else -1) * math.sqrt(num / den) if den else 0.0
    cxp, cyp = co * rx * yp / ry, -co * ry * xp / rx
    cx, cy = c * cxp - s * cyp + (x0 + x1) / 2, s * cxp + c * cyp + (y0 + y1) / 2
    ang = lambda ux, uy: math.atan2(uy, ux)
    t0 = ang((xp - cxp) / rx, (yp - cyp) / ry); t1 = ang((-xp - cxp) / rx, (-yp - cyp) / ry)
    d = t1 - t0
    if sweep and d < 0: d += 2 * math.pi
    if not sweep and d > 0: d -= 2 * math.pi
    n = max(2, int(math.ceil(abs(d) / step)))
    out = []
    for i in range(1, n + 1):
        t = t0 + d * i / n; ex, ey = rx * math.cos(t), ry * math.sin(t)
        out.append((c * ex - s * ey + cx, s * ex + c * ey + cy))
    out[-1] = (x1, y1)
    return out

def path_runs(d):
    """A path's data as runs of points: [(points, closed)]."""
    toks = re.findall(r"[MmLlHhVvCcAaZz]|" + NUM.pattern, d)
    runs, cur, i, cmd, x, y, sx, sy = [], [], 0, None, 0.0, 0.0, 0.0, 0.0
    def num():
        nonlocal i
        v = float(toks[i]); i += 1; return v
    def flag():
        # arc flags may be written without a separator ("0 0 1-14 0"): the tokenizer already split them
        return int(num())
    def end(closed):
        nonlocal cur
        if len(cur) > 1: runs.append((cur, closed))
        cur = []
    while i < len(toks):
        if re.fullmatch(r"[A-Za-z]", toks[i]): cmd = toks[i]; i += 1
        rel = cmd.islower(); c = cmd.upper()
        if c == "Z":
            end(True); x, y = sx, sy; cur = [(x, y)]; continue
        if c == "M":
            end(False); nx, ny = num(), num()
            x, y = (x + nx, y + ny) if rel else (nx, ny); sx, sy = x, y; cur = [(x, y)]
            cmd = "l" if rel else "L"; continue
        if c == "L":
            nx, ny = num(), num(); x, y = (x + nx, y + ny) if rel else (nx, ny)
        elif c == "H":
            nx = num(); x = x + nx if rel else nx
        elif c == "V":
            ny = num(); y = y + ny if rel else ny
        elif c == "C":
            p = [num() for _ in range(6)]
            if rel: p = [p[0] + x, p[1] + y, p[2] + x, p[3] + y, p[4] + x, p[5] + y]
            for k in range(1, 9):
                t = k / 8; a = (1 - t) ** 3; b = 3 * (1 - t) ** 2 * t; cc = 3 * (1 - t) * t * t; e = t ** 3
                cur.append((a * x + b * p[0] + cc * p[2] + e * p[4], a * y + b * p[1] + cc * p[3] + e * p[5]))
            x, y = p[4], p[5]; continue
        elif c == "A":
            rx, ry, rot, la, sw, nx, ny = num(), num(), num(), flag(), flag(), num(), num()
            if rel: nx, ny = nx + x, ny + y
            cur.extend(arc_points(x, y, rx, ry, math.radians(rot), la, sw, nx, ny)); x, y = nx, ny; continue
        cur.append((x, y))
    end(False)
    return runs

def circle_run(cx, cy, rx, ry, rot=0.0, about=(0, 0)):
    n = max(12, int(2 * math.pi * max(rx, ry) / 0.9)); pts = []
    c, s = math.cos(rot), math.sin(rot)
    for k in range(n):
        t = 2 * math.pi * k / n; px, py = cx + rx * math.cos(t) - about[0], cy + ry * math.sin(t) - about[1]
        pts.append((about[0] + c * px - s * py, about[1] + s * px + c * py))
    return [(pts, True)]

def attr(tag, name, default=None):
    m = re.search(r'\b' + name + r'="([^"]*)"', tag)
    return m.group(1) if m else default

def colour(v):
    if v in (None, "currentColor"): return -1
    v = v.lstrip("#"); return int(v, 16)

def shapes(svg):
    out = []
    for tag in re.findall(r"<(?:path|circle|ellipse)\b[^>]*>", svg):
        kind = tag[1:tag.index(" ")]
        fill, stroke = attr(tag, "fill", "none"), attr(tag, "stroke", "currentColor")
        width = float(attr(tag, "stroke-width", "1.5"))
        if kind == "path": runs = path_runs(attr(tag, "d"))
        elif kind == "circle": r = float(attr(tag, "r")); runs = circle_run(float(attr(tag, "cx")), float(attr(tag, "cy")), r, r)
        else:
            rot, about = 0.0, (0, 0)
            m = re.search(r"rotate\(([^)]*)\)", attr(tag, "transform", "") or "")
            if m: a = [float(v) for v in NUM.findall(m.group(1))]; rot = math.radians(a[0]); about = (a[1], a[2]) if len(a) > 2 else (0, 0)
            runs = circle_run(float(attr(tag, "cx")), float(attr(tag, "cy")), float(attr(tag, "rx")), float(attr(tag, "ry")), rot, about)
        for pts, closed in runs:
            # a closed run repeats its first point at the end when it came from "z" after a line back to the start
            if closed and len(pts) > 2 and abs(pts[0][0] - pts[-1][0]) < 1e-6 and abs(pts[0][1] - pts[-1][1]) < 1e-6: pts = pts[:-1]
            if fill != "none" and len(pts) >= 3: out.append((pts, True, colour(fill), 0.0))
            if stroke != "none": out.append((pts if not closed else pts + [pts[0]], False, colour(stroke), width))
    return out

def cs():
    L = ["// Generated by tools/make_icons.py from tools/icons.json. Do not edit by hand: change the drawing and run the script.",
         "namespace SpatialHud;", "",
         "/// <summary>The panel icons as short straight pieces on a 24 unit square, y down. See <see cref=\"Chrome.Icon\"/>.</summary>",
         "internal static partial class Chrome", "{",
         "    /// <summary>One run of points of an icon: filled, or stroked <see cref=\"Width\"/> units wide. <see cref=\"Rgb\"/> is 0xRRGGBB, or -1 for the icon's own color.</summary>",
         "    internal readonly record struct Shape(float[] P, bool Fill, int Rgb, float Width);", "",
         "    internal static readonly Dictionary<string, Shape[]> Icons = new(StringComparer.Ordinal)", "    {"]
    for name, svg in ICONS.items():
        L.append(f'        ["{name}"] = new Shape[]')
        L.append("        {")
        for pts, fill, col, width in shapes(svg):
            flat = ", ".join(f"{v:.2f}f".replace(".00f", "f") for p in pts for v in p)
            L.append(f"            new(new[] {{ {flat} }}, {'true' if fill else 'false'}, {('0x%06x' % col) if col >= 0 else '-1'}, {width:g}f),")
        L.append("        },")
    L += ["    };", "}", ""]
    return "\n".join(L)

if __name__ == "__main__":
    out = os.path.join(HERE, "..", "src", "Icons.cs")
    open(out, "w", encoding="utf-8", newline="\n").write(cs())
    print("wrote", os.path.normpath(out), "with", len(ICONS), "icons")
