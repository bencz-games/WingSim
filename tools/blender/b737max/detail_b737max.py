"""Procedural surface detail of the Boeing 737 MAX 8, evaluated per texel on baked position maps:
structure (panel joints, fastener rows, door surrounds, access panels) as a height field for the
normal map, and in-service weathering as base-colour / roughness multipliers.

Structure (model space: nose at y = 0, +y aft, +z up, centre line x = 0; 1 in = 0.0254 m):
* Fuselage frames every 10 in (0.254 m, the 737 body-station frame pitch); stringers ~9 in apart
  (S-1 at the crown); skin lap joints at about S-4, S-10 (above the windows), S-14 (below them),
  S-19 and S-24; circumferential butt splices at the section joints (approximate stations);
  radome bulkhead and APU firewall joints.
* Passenger doors and over-wing exits from the model's own door outlines (stage 2 measured them),
  each with a door gap and a doubler fastener ring ~9 cm outside it; forward and aft cargo doors on
  the lower right side; E/E bay hatch.
* Wing and stabiliser: ribs perpendicular to the rear spar (0.56 m / 0.42 m pitch), front and rear
  spar fastener rows (15 % / 64 % chord), a mid-chord skin splice, lower-surface fuel-tank access
  panels between ribs. Fin: horizontal ribs and spar rows. Nacelle: lip and inlet/fan-cowl joints,
  fan-cowl latch line.
Weathering ("a clean airliner a few months in service"): low-frequency mottling, dirt in panel
lines, streaks aft of doors and along the belly, hydraulic stains at the gear bays and flap tracks,
exhaust soot and heat tint at the nozzles and pylon aft fairing, leading-edge erosion, the dark
anti-skid walkway on the inboard upper wing, brake dust on the wheels.
Everything is deliberately subtle: depths are tenths of a millimetre, colour changes a few percent.
"""
import math

import numpy as np

import surface_b737max as S
from common import procedural as pr

R = S.ROLE_INDEX
ZC = -0.40            # fuselage centre line height in the constant section (m)
RF = 1.95             # nominal fuselage radius for arc lengths (m)
FRAME_PITCH = 0.254   # 10 in
STRINGER_PITCH = 0.23 / RF   # rad
LAP_JOINTS = (0.49, 1.12, 1.70, 2.30, 2.80)    # |theta| from the crown (rad): ~S-4, S-10, S-14, S-19, S-24
BUTT_SPLICES = (5.85, 10.45, 14.25, 21.30, 27.65, 33.25)
RADOME_Y, APU_FIREWALL_Y = 1.25, 37.30
FIN_ROOT_Z = 1.72

# Doors on the sides: (side sign of x, y0, y1, z0, z1, corner radius). Passenger doors and exits
# follow the model's door outlines; cargo doors (right side) and their positions are approximate.
SIDE_DOORS = [
    (+1, 4.30, 5.10, -0.87, 0.83, 0.12), (-1, 4.09, 4.90, -0.90, 0.83, 0.12),     # L1 / R1
    (+1, 31.53, 32.27, -0.84, 0.83, 0.12), (-1, 31.53, 32.27, -0.84, 0.83, 0.12),  # L2 / R2
    (+1, 16.44, 17.00, -0.52, 0.52, 0.08), (+1, 17.40, 17.96, -0.52, 0.52, 0.08),  # over-wing exits
    (-1, 16.44, 17.00, -0.52, 0.52, 0.08), (-1, 17.40, 17.96, -0.52, 0.52, 0.08),
    (-1, 8.70, 9.92, -2.05, -1.15, 0.10), (-1, 25.70, 26.92, -2.00, -1.12, 0.10),  # cargo doors
]
# Belly panels: (y0, y1, x0, x1, radius) projected on the bottom.
BELLY_PANELS = [(3.15, 3.70, -0.28, 0.28, 0.05), (36.2, 37.1, -0.35, 0.35, 0.06)]

GEAR_WELLS = [  # (y0, y1, |x| max, z max): hydraulic-stain sources
    (17.6, 21.9, 2.3, -1.2), (2.0, 5.2, 0.6, -1.3)]
FLAP_TRACKS_ABS_X = (2.0, 3.96, 6.41, 8.96, 10.9)


class Geometry:
    """Planform tables measured from the model (so the structure follows the actual mesh)."""

    def __init__(self, objects):
        def verts(names):
            out = []
            for o in objects:
                if o.name in names or o.name.startswith(tuple(n for n in names if n.endswith("_"))):
                    mw = o.matrix_world
                    co = np.empty(len(o.data.vertices) * 3, dtype=np.float32)
                    o.data.vertices.foreach_get("co", co)
                    co = co.reshape(-1, 3)
                    m = np.array(mw, dtype=np.float32)
                    out.append(co @ m[:3, :3].T + m[:3, 3])
            return np.concatenate(out) if out else np.zeros((0, 3), dtype=np.float32)

        wing = verts(("wing_L", "wing_R", "slat_", "flap_L_in", "flap_L_out", "flap_R_in", "flap_R_out",
                      "aileron_", "spoiler_"))
        self.wing_x, self.wing_le, self.wing_te = self._table(np.abs(wing[:, 0]), wing[:, 1], 1.9, 17.0, 0.25)
        tail = verts(("stabilizer", "elevator_"))
        self.stab_x, self.stab_le, self.stab_te = self._table(np.abs(tail[:, 0]), tail[:, 1], 0.4, 6.9, 0.2)
        fus = verts(("fuselage", "rudder"))
        fin = fus[(np.abs(fus[:, 0]) < 0.45) & (fus[:, 2] > FIN_ROOT_Z)]
        self.fin_z, self.fin_le, self.fin_te = self._table(fin[:, 2], fin[:, 1], FIN_ROOT_Z, 8.6, 0.2)
        self.engines = {}
        for o in objects:
            if o.name.startswith("engine_"):
                t = o.matrix_world.translation
                rev = next(r for r in objects if r.name == "reverser_" + o.name[-1])
                self.engines[o.name[-1]] = (t.x, t.z, t.y, rev.matrix_world.translation.y)

    @staticmethod
    def _table(key, y, k0, k1, step):
        edges = np.arange(k0, k1 + step, step)
        ks, le, te = [], [], []
        for a, b in zip(edges[:-1], edges[1:]):
            sel = (key >= a) & (key < b)
            if sel.sum() < 4:
                continue
            ks.append(0.5 * (a + b))
            le.append(np.percentile(y[sel], 1))
            te.append(np.percentile(y[sel], 99))
        return np.array(ks), np.array(le), np.array(te)

    def chord(self, key, y, table):
        ks, le, te = table
        l = np.interp(key, ks, le)
        t = np.interp(key, ks, te)
        span = np.maximum(t - l, 0.05)
        return (y - l) / span, span


# ----------------------------------------------------------------------------------------------
# Height fields (m). `ctx` holds per-texel constants (masks from the texel's own position/normal);
# `p` may be displaced by half a texel (finite differences), so only geometry-continuous terms use it.
# ----------------------------------------------------------------------------------------------
def _fuselage_h(p, ctx, g):
    x, y, z = p[:, 0], p[:, 1], p[:, 2]
    h = np.zeros(len(p), dtype=np.float32)
    theta = np.arctan2(x, z - ZC)
    t_arc = RF * theta
    body = ctx["body"]
    if body.any():
        doors_sd = np.full(len(p), 9.0, dtype=np.float32)
        for side, y0, y1, z0, z1, rad in SIDE_DOORS:
            on = ctx["side"] == side
            sd = np.where(on, pr.rounded_box_sdf(y, z, y0, y1, z0, z1, rad), 9.0)
            doors_sd = np.minimum(doors_sd, sd)
        for y0, y1, x0, x1, rad in BELLY_PANELS:
            sd = np.where(ctx["belly"], pr.rounded_box_sdf(y, x, y0, y1, x0, x1, rad), 9.0)
            doors_sd = np.minimum(doors_sd, sd)
        open_skin = pr.smoothstep(0.03, 0.06, doors_sd)  # no frame/stringer rows on the doors
        on_barrel = (y > RADOME_Y + 0.05) & (y < APU_FIREWALL_Y - 0.05)
        # frames and stringers
        d_fr = pr.nearest_offset(y, FRAME_PITCH, FRAME_PITCH / 2)
        h += pr.rivet_row(d_fr, t_arc, 0.028, 0.0045, 0.00009) * open_skin * on_barrel
        d_st = RF * pr.nearest_offset(np.abs(theta), STRINGER_PITCH)
        h += pr.rivet_row(d_st, y, 0.032, 0.0045, 0.00005) * open_skin * on_barrel
        # lap joints (longitudinal) with a double fastener row
        for th in LAP_JOINTS:
            d = RF * (np.abs(theta) - th)
            h += (pr.groove(d, 0.0045, 0.00035) + pr.rivet_row(d - 0.02, y, 0.026, 0.004, 0.0001)
                  + pr.rivet_row(d + 0.02, y, 0.026, 0.004, 0.0001)) * on_barrel
        # circumferential splices
        for ys in BUTT_SPLICES:
            d = y - ys
            h += (pr.groove(d, 0.0045, 0.0004) + pr.rivet_row(d - 0.025, t_arc, 0.026, 0.004, 0.0001)
                  + pr.rivet_row(d + 0.025, t_arc, 0.026, 0.004, 0.0001))
        for ys in (RADOME_Y, APU_FIREWALL_Y):
            h += pr.groove(y - ys, 0.005, 0.0006)
        # door gaps and doubler rings
        h += pr.groove(doors_sd, 0.0045, 0.0008)
        h += pr.rivet_row(doors_sd - 0.09, t_arc + y, 0.03, 0.0045, 0.00011)
        h *= body
    fin = ctx["fin"]
    if fin.any():
        c, span = g.chord(z, y, (g.fin_z, g.fin_le, g.fin_te))
        box = (c > 0.10) & (c < 0.70)
        d_rib = pr.nearest_offset(z, 0.48, 0.24)
        hf = pr.rivet_row(d_rib, y, 0.03, 0.0045, 0.0001) * box
        for cs in (0.15, 0.66):
            hf += pr.rivet_row((c - cs) * span, z, 0.028, 0.0045, 0.00011)
        h += hf * fin
    rud = ctx["rudder"]
    if rud.any():
        h += pr.rivet_row(pr.nearest_offset(z, 0.48, 0.24), y, 0.03, 0.0045, 0.00008) * rud
    return h


def _wing_h(p, ctx, g):
    x, y, z = p[:, 0], p[:, 1], p[:, 2]
    ax = np.abs(x)
    h = np.zeros(len(p), dtype=np.float32)
    for mask, table, sweep, pitch, key_max in (
            (ctx["wing"], (g.wing_x, g.wing_le, g.wing_te), math.radians(25.0), 0.56, 16.8),
            (ctx["stab"], (g.stab_x, g.stab_le, g.stab_te), math.radians(30.0), 0.42, 6.6)):
        if not mask.any():
            continue
        c, span = g.chord(ax, y, table)
        r = ax * math.cos(sweep) + y * math.sin(sweep)
        inboard = ax < key_max
        box = (c > 0.13) & (c < 0.67) & inboard
        d_rib = pr.nearest_offset(r, pitch, pitch / 2)
        hw = pr.rivet_row(d_rib, ax, 0.03, 0.0045, 0.0001) * box
        for cs in (0.15, 0.64):
            hw += pr.rivet_row((c - cs) * span, ax, 0.026, 0.0045, 0.00012) * inboard
            hw += pr.rivet_row((c - cs) * span - 0.025, ax, 0.026, 0.0045, 0.00009) * inboard
        hw += pr.groove((c - 0.40) * span, 0.0045, 0.0003) * inboard * (ax < key_max * 0.72)
        if mask is ctx["wing"]:
            lower = ctx["lower"]
            bay = np.floor(r / pitch)
            odd = (bay % 2 == 1) & (ax > 2.6) & (ax < 12.8)
            sd = pr.ellipse_sdf(r, (c - 0.42) * span, (bay + 0.5) * pitch, 0.0, 0.20, 0.12)
            panel = pr.groove(sd, 0.0045, 0.0006) + pr.rivet_row(sd + 0.025, r + y, 0.03, 0.004, 0.0001)
            hw += panel * odd * lower
        h += hw * mask
    mov = ctx["movable"]
    if mov.any():
        r = ax * math.cos(math.radians(25.0)) + y * math.sin(math.radians(25.0))
        h += pr.rivet_row(pr.nearest_offset(r, 0.56, 0.28), ax, 0.03, 0.0045, 0.00007) * mov
    return h


def _engine_h(p, ctx, g):
    x, y, z = p[:, 0], p[:, 1], p[:, 2]
    h = np.zeros(len(p), dtype=np.float32)
    for side, (ax, az, y0, yrev) in g.engines.items():
        on = ctx["cowl"] & (ctx["eside"] == (1 if side == "L" else -1))
        if not on.any():
            continue
        th = np.arctan2(x - ax, z - az)
        rr = np.hypot(x - ax, z - az)
        arc = rr * th
        he = pr.groove(y - (y0 + 0.34), 0.0045, 0.0005)
        he += pr.rivet_row(y - (y0 + 0.34) - 0.02, arc, 0.028, 0.004, 0.0001)
        he += pr.groove(y - (y0 + 1.06), 0.0045, 0.0007)
        latch = (y > y0 + 1.06) & (y < yrev)
        he += pr.groove(rr * (np.abs(th) - math.pi), 0.0045, 0.0007) * latch
        for k in range(3):  # latch access panels along the bottom
            yc = y0 + 1.35 + k * ((yrev - y0 - 1.6) / 2.0)
            sd = pr.rounded_box_sdf(y, rr * (math.pi - np.abs(th)), yc - 0.11, yc + 0.11, 0.03, 0.17, 0.02)
            he += pr.groove(sd, 0.004, 0.0004)
        h += he * on
    return h


# Overall gain on the structure heights: the profiles above use real depths (0.1-0.8 mm); at texel
# sizes of 0.6-0.9 cm the reconstruction filter flattens them, so they are exaggerated to read at
# the glancing sun angles where panel lines are seen on real aircraft.
DETAIL_GAIN = 4.0
def _gained(fn):
    def height(p, ctx, g):
        return DETAIL_GAIN * fn(p, ctx, g)
    return height


HEIGHT = {"fuselage": _gained(_fuselage_h), "wing": _gained(_wing_h), "engine": _gained(_engine_h)}


def _tone(ids, seed):
    """A per-panel random value in [0, 1] from an integer panel id."""
    z = np.zeros_like(ids)
    return pr._hash3(ids.astype(np.int64) + (1 << 20), z + (1 << 20), z + (1 << 20), seed)


def _part_matcher(part, part_names):
    """is_part(*prefixes) -> per-texel bool for the texels whose object name starts with a prefix."""
    def is_part(*prefixes):
        ids = [i for i, nm in enumerate(part_names) if nm and nm.startswith(prefixes)]
        return np.isin(part, ids)
    return is_part


# ----------------------------------------------------------------------------------------------
# Per-texel context
# ----------------------------------------------------------------------------------------------
def context(atlas, p, n, role, part, part_names):
    x, y, z = p[:, 0], p[:, 1], p[:, 2]
    is_part = _part_matcher(part, part_names)
    paintish = np.isin(role, [R["paint_gloss"], R["paint_grey"], R["paint_satin"], R["aluminium_bare"],
                              R["aluminium_polished"], R["aluminium_satin"]])
    ctx = {"side": np.where(x >= 0, 1, -1), "lower": n[:, 2] < 0.0}
    if atlas == "fuselage":
        fus = is_part("fuselage")
        ctx["fin"] = fus & (z > FIN_ROOT_Z) & (np.abs(x) < 0.6) & paintish
        body = fus & ~ctx["fin"] & np.isin(role, [R["paint_gloss"], R["paint_grey"]])
        body &= ~((np.abs(n[:, 0]) > 0.85) & (z > FIN_ROOT_Z - 0.4))
        ctx["body"] = body & (np.abs(n[:, 0]) + np.abs(n[:, 2]) > 0.3)
        ctx["side"] = np.where((np.abs(n[:, 0]) > 0.25) & (x > 0), 1, np.where(np.abs(n[:, 0]) > 0.25, -1, 0))
        ctx["belly"] = n[:, 2] < -0.7
        ctx["rudder"] = is_part("rudder") & paintish
    elif atlas == "wing":
        ctx["wing"] = is_part("wing_L", "wing_R") & paintish & (np.abs(x) < 16.9)
        ctx["stab"] = is_part("stabilizer") & paintish
        ctx["movable"] = is_part("slat_", "flap_L", "flap_R", "aileron_", "spoiler_", "elevator_") & paintish
    elif atlas == "engine":
        ctx["cowl"] = is_part("engine_") & np.isin(role, [R["paint_gloss"], R["aluminium_polished"]])
        ctx["eside"] = ctx["side"]
    return ctx


# ----------------------------------------------------------------------------------------------
# Weathering: colour multiplier (linear RGB) and roughness multiplier
# ----------------------------------------------------------------------------------------------
# Weathering amounts below are relative; WEATHER_GAIN scales the diffuse dirt terms (absolute ones
# such as soot, brake dust and the walkway pass gain=1). Tuned on Cycles renders against photos of
# in-service 737s: panel lines read at a few metres, belly film and door streaks at apron distance.
WEATHER_GAIN = 3.0


def _tint(mult, amount, color, gain=WEATHER_GAIN):
    """mult *= lerp(1, color, gain * amount), amount clamped to [0, 1] per texel."""
    a = np.clip(gain * np.asarray(amount, dtype=np.float32), 0.0, 1.0)[:, None]
    return mult * (1.0 - a + a * np.asarray(color, dtype=np.float32)[None, :])


def weathering(atlas, p, n, role, part, part_names, h, g):
    x, y, z = p[:, 0], p[:, 1], p[:, 2]
    cnt = len(p)
    is_part = _part_matcher(part, part_names)
    mult = np.ones((cnt, 3), dtype=np.float32)
    rough = np.ones(cnt, dtype=np.float32)

    # Global low-frequency mottling and roughness variation.
    mott = pr.fbm(p, (0.9, 0.9, 0.9), 4, seed=11)
    mult = _tint(mult, 0.10 * pr.smoothstep(0.3, 0.75, mott), (0.9, 0.88, 0.85))
    rough *= 0.88 + 0.26 * pr.fbm(p, (2.5, 2.5, 2.5), 4, seed=12)

    # Dirt trapped in panel lines and around fasteners (from the structure height field).
    grooves = np.clip(-h / (0.0004 * DETAIL_GAIN), 0, 1)
    rivets = np.clip(h / (0.0001 * DETAIL_GAIN), 0, 1)
    mult = _tint(mult, 0.20 * grooves + 0.035 * rivets, (0.55, 0.52, 0.48))
    rough *= 1.0 + 0.25 * grooves

    # Streaks: noise stretched along the airflow (+y), a little downward on the sides.
    q = p + np.stack([np.zeros(cnt), np.zeros(cnt), 0.08 * y], axis=1).astype(np.float32)
    streak = pr.smoothstep(0.5, 0.8, pr.fbm(q, (7.0, 0.18, 7.0), 4, seed=21))
    fine_streak = pr.smoothstep(0.45, 0.85, pr.fbm(q, (22.0, 0.5, 22.0), 3, seed=22))

    lower = n[:, 2]
    if atlas == "fuselage":
        fus = is_part("fuselage")
        # Skin panels between splices and lap joints were painted/repaired at slightly different
        # times: a +-1 % tone and +-8 % gloss difference per panel.
        seg_y = np.searchsorted(np.array(BUTT_SPLICES), y)
        th = np.abs(np.arctan2(x, z - ZC))
        seg_t = np.searchsorted(np.array(LAP_JOINTS), th) * 2 + (x > 0)
        pid = seg_y * 32 + seg_t + 1000 * (z > FIN_ROOT_Z)
        tone = _tone(pid, 61)
        mult = _tint(mult, (0.02 * tone) * fus, (0.86, 0.86, 0.84))
        rough *= 1.0 + 0.16 * (_tone(pid, 62) - 0.5) * fus
        belly = pr.smoothstep(-0.25, -0.85, lower) * pr.smoothstep(15.0, 30.0, y) * fus
        belly_amt = belly * (0.14 + 0.16 * streak + 0.06 * fine_streak)
        mult = _tint(mult, belly_amt, (0.72, 0.68, 0.62))
        rough *= 1.0 + 0.35 * belly
        # streaks aft of door gaps and below the window belt
        src = np.zeros(cnt, dtype=np.float32)
        for side, y0, y1, z0, z1, _ in SIDE_DOORS:
            dy = y - y1
            on = (np.sign(x) == side) & (z > z0 - 0.1) & (z < z1 + 0.1)
            src = np.maximum(src, on * pr.smoothstep(-0.05, 0.05, dy) * np.exp(-np.maximum(dy, 0) / 1.6))
        win = pr.smoothstep(0.35, 0.0, np.abs(z - (-0.15))) * pr.smoothstep(5.0, 6.0, y) * pr.smoothstep(31.5, 30.5, y)
        src = np.maximum(src, 0.35 * win)
        mult = _tint(mult, src * (0.08 + 0.15 * fine_streak) * fus, (0.70, 0.67, 0.62))
        # gear wells: hydraulic fluid stains (darker, glossier)
        for y0, y1, xmax, zmax in GEAR_WELLS:
            near = (pr.smoothstep(y0 - 0.3, y0 + 0.3, y) * pr.smoothstep(y1 + 3.5, y1, y)
                    * pr.smoothstep(xmax + 0.4, xmax - 0.2, np.abs(x)) * pr.smoothstep(zmax + 0.4, zmax - 0.2, z))
            blot = pr.smoothstep(0.55, 0.75, pr.fbm(p, (3.0, 0.8, 3.0), 4, seed=31))
            amt = near * (0.04 + 0.10 * blot + 0.06 * streak)
            mult = _tint(mult, amt, (0.55, 0.48, 0.38))
            rough *= 1.0 - 0.35 * amt
        # APU exhaust soot on the tail cone tip
        apu = pr.smoothstep(38.6, 39.45, y) * fus
        mult = _tint(mult, apu * (0.5 + 0.3 * fine_streak), (0.18, 0.17, 0.16), gain=1.0)
        rough *= 1.0 + 0.4 * apu
        # paint erosion on the fin and nose leading edges (stagnation)
        fwd = pr.smoothstep(0.55, 0.95, -n[:, 1])
        fin_le = fwd * (z > FIN_ROOT_Z)
        rough *= 1.0 + 0.30 * fin_le + 0.15 * fwd * (y < 2.0)
        mult = _tint(mult, 0.04 * fin_le, (0.8, 0.8, 0.8))

    elif atlas == "wing":
        ax = np.abs(x)
        c, span = g.chord(ax, y, (g.wing_x, g.wing_le, g.wing_te))
        r_rib = ax * math.cos(math.radians(25.0)) + y * math.sin(math.radians(25.0))
        pid = (np.floor(r_rib / 1.68).astype(np.int64) * 4 + (c > 0.40) * 2 + (x > 0)
               + 100 * (lower < 0) + 1000 * np.round(np.clip(part, 0, 255)))
        mult = _tint(mult, 0.025 * _tone(pid, 63), (0.85, 0.86, 0.87))
        rough *= 1.0 + 0.16 * (_tone(pid, 64) - 0.5)
        wingish = is_part("wing_L", "wing_R", "slat_", "flap_", "aileron_", "spoiler_", "krueger_")
        # anti-skid walkway, inboard upper surface, over-wing exits to the flaps
        walk = (is_part("wing_L", "wing_R") * (lower > 0.6)
                * pr.smoothstep(1.95, 2.05, ax) * pr.smoothstep(3.40, 3.30, ax)
                * pr.smoothstep(16.2, 16.35, y) * pr.smoothstep(19.75, 19.6, y))
        mult = _tint(mult, 0.55 * walk, (0.30, 0.31, 0.32), gain=1.0)
        rough *= 1.0 + 0.6 * walk
        # leading-edge erosion (slat noses, paint on fixed leading edges)
        fwd = pr.smoothstep(0.5, 0.95, -n[:, 1])
        pits = pr.fbm(p, (40.0, 40.0, 40.0), 3, seed=41)
        bare = np.isin(role, [R["aluminium_bare"]])
        rough *= 1.0 + bare * (0.35 * pits) + fwd * ~bare * 0.30
        mult = _tint(mult, bare * 0.08 * pits + fwd * ~bare * 0.03, (0.8, 0.8, 0.8))
        # flap tracks and the trailing edge underside: grease and hydraulic streaks
        tracks = np.zeros(cnt, dtype=np.float32)
        for tx in FLAP_TRACKS_ABS_X:
            tracks = np.maximum(tracks, pr.smoothstep(0.45, 0.1, np.abs(ax - tx)))
        aft = pr.smoothstep(0.55, 0.85, c) * wingish
        stain = (tracks * aft * (0.5 + 0.5 * streak) * (lower < 0.2)
                 + is_part("flap_fairing") * (0.2 + 0.3 * streak) * pr.smoothstep(0.3, -0.6, lower))
        mult = _tint(mult, 0.12 * stain, (0.50, 0.45, 0.36))
        rough *= 1.0 - 0.25 * stain
        # general underside grime and upper-surface streaking from the spoiler/flap gaps
        mult = _tint(mult, wingish * (lower < -0.3) * (0.05 + 0.06 * streak), (0.75, 0.72, 0.66))
        mult = _tint(mult, wingish * (lower > 0.3) * pr.smoothstep(0.6, 0.95, c) * 0.06 * fine_streak,
                     (0.7, 0.68, 0.64))
        # stabiliser leading-edge erosion is covered above (bare role); elevator hinge grime
        elev = is_part("elevator_")
        mult = _tint(mult, elev * 0.05 * streak, (0.7, 0.68, 0.64))

    elif atlas == "engine":
        cowl = np.isin(role, [R["paint_gloss"]])
        for side, (ax_, az, y0, yrev) in g.engines.items():
            on = np.sign(x - 0.0) == (1 if side == "L" else -1)
            # exhaust soot on the nozzle/plug and the aft core cowl
            soot = on * np.isin(role, [R["exhaust_metal"]]) * (0.35 + 0.45 * streak + 0.2 * fine_streak)
            soot_core = on * np.isin(role, [R["paint_satin"]]) * pr.smoothstep(y0 + 3.0, y0 + 4.0, y)
            mult = _tint(mult, 0.55 * soot, (0.30, 0.27, 0.24), gain=1.0)
            mult = _tint(mult, soot_core * (0.25 + 0.25 * streak), (0.35, 0.33, 0.32), gain=1.0)
            rough *= 1.0 + 0.25 * soot + 0.3 * soot_core
            # pylon aft fairing heat tint (above the core exhaust)
            heat = on * cowl * pr.smoothstep(y0 + 3.6, y0 + 4.6, y) * pr.smoothstep(0.35, 0.7, z - az)
            mult = _tint(mult, heat * (0.25 + 0.2 * streak), (0.62, 0.52, 0.42), gain=1.0)
            rough *= 1.0 + 0.3 * heat
            # inlet lip: rain/sand erosion, a slightly rougher, duller band at the highlight
            lip = on * np.isin(role, [R["aluminium_polished"]])
            pits = pr.fbm(p, (60.0, 60.0, 60.0), 3, seed=51)
            rough *= 1.0 + lip * (0.5 * pits + 0.3 * pr.smoothstep(0.6, 0.95, -n[:, 1]))
            # fan-cowl underside grime streaking aft from the latches
            mult = _tint(mult, on * cowl * pr.smoothstep(-0.3, -0.85, lower) * (0.05 + 0.08 * streak),
                         (0.72, 0.69, 0.64))
            # inlet cowl and fan cowls are separate panels: slightly different tone and gloss
            inlet = on * cowl * (y < y0 + 1.06)
            mult = _tint(mult, 0.015 * inlet, (0.85, 0.85, 0.85))
            rough *= 1.0 - 0.08 * inlet
        liner = np.isin(role, [R["engine_liner"]])
        rough *= 1.0 + 0.2 * liner * mott

    elif atlas == "gear":
        wheel = is_part("wheel_")
        hub = wheel & np.isin(role, [R["paint_satin"], R["brake_metal"]])
        mult = _tint(mult, hub * (0.25 + 0.25 * mott), (0.42, 0.37, 0.32), gain=1.0)   # brake dust
        rough *= 1.0 + 0.3 * hub
        tyre = np.isin(role, [R["rubber"]])
        rough *= 1.0 + 0.1 * tyre * mott
        strut = is_part("gear_", "strut_lower_", "door_strut_")
        mult = _tint(mult, strut * (0.08 + 0.12 * streak), (0.6, 0.55, 0.46))
        chrome = np.isin(role, [R["chrome"]])
        rough *= 1.0 + chrome * (0.8 * fine_streak)                          # hydraulic film

    return np.clip(mult, 0.0, 1.0), rough
