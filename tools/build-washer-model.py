"""Builds the MaiDXR cabinet's detailed meshes, detail textures and baked light map.

  blender -b --factory-startup --python tools/build-washer-model.py -- [--skip-bake]

Reads the original model's node transforms from Models/WasherCab/source/nodes.json, writes
  Models/WasherCab/source/washer_cab_detailed.blend   editable source
  Models/WasherCab/source/meshes.bin / meshes.json    input of tools/import-washer-model.gd
  Models/WasherCab/WasherCab_Detail.png               2x2 tiling detail layers
  Models/WasherCab/WasherCab_Baked.png                RGB light of the LED strips, A ambient occlusion
All coordinates below are the cabinet's own, as in Godot: x right, y up, z towards the player, metres.
"""
import json
import math
import os
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Vector
from mathutils.kdtree import KDTree
from mathutils.geometry import delaunay_2d_cdt, tessellate_polygon

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODEL = os.path.join(ROOT, "Models", "WasherCab")
SOURCE = os.path.join(MODEL, "source")
SKIP_BAKE = "--skip-bake" in sys.argv

# Material ids, stored in vertex alpha. Same order as the tables in washer_cab.gdshader.
(SHELL, ART, SATIN, POWDER, SMOKE, MAT, BRUSHED, CHROME, GLOSS_BLACK, GRILLE, LED, CANOPY, GLOSS,
 RUBBER, LAMP, ART_FRAME) = range(16)


def srgb(r, g, b):
    """Vertex colours are stored as sRGB; the shader converts them where the renderer is linear."""
    return r, g, b


WHITE = srgb(1.0, 1.0, 1.0)   # same white as the artwork, so no edge shows between them
BLACK = srgb(0.15, 0.15, 0.16)
DARK = srgb(0.26, 0.26, 0.275)
RING_SMOKE = srgb(0.40, 0.37, 0.35)
SILVER = srgb(0.88, 0.88, 0.885)
METAL = srgb(0.80, 0.80, 0.81)
MILK = srgb(0.92, 0.92, 0.91)
RED = srgb(0.92, 0.27, 0.27)
ORANGE = srgb(1.0, 0.55, 0.16)
YELLOW = srgb(0.97, 0.86, 0.20)
BLUE = srgb(0.10, 0.50, 0.80)
NAVY = srgb(0.16, 0.24, 0.55)
LED_WHITE = (0.82, 0.92, 1.0)


class Frame:
    """Local axes u, v and height h of a surface in cabinet space."""

    def __init__(self, o, u, v, h):
        self.o, self.m = np.array(o, float), np.array([u, v, h], float)

    def __call__(self, p):
        return self.o + np.asarray(p, float) @ self.m

    def at(self, u, v, h=0.0):
        return Frame(self((u, v, h)), *self.m)


WORLD = Frame((0, 0, 0), (1, 0, 0), (0, 1, 0), (0, 0, 1))
TILT_S, TILT_C = 0.34202, 0.93969
FACE = {p: Frame((cx, 1.26636, 0.160700), (1, 0, 0), (0, -TILT_C, TILT_S), (0, TILT_S, TILT_C))
        for p, cx in ((1, -0.515), (2, 0.515))}
FACE_H = 0.0165        # front plane above the control ring's origin
DISPLAY_H = -0.0245    # screen and touch plane
BUTTONS = [f"Button{k + 1}" for k in range(8)]
buckets = {}           # node name -> list of (verts, faces, colour, id, uv)


def emit(node, frame, verts, faces, colour, mid, drop=None, uv=None):
    """Adds a closed part: normals face outward, faces chosen by drop(centre, normal) are left out."""
    bm = bmesh.new()
    bv = [bm.verts.new(Vector(map(float, v))) for v in verts]
    for f in faces:
        try:
            bm.faces.new([bv[i] for i in f])
        except ValueError:
            pass
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=2e-5)
    bmesh.ops.dissolve_degenerate(bm, edges=bm.edges, dist=1e-6)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    if drop:
        gone = [f for f in bm.faces if drop(f.calc_center_median(), f.normal)]
        bmesh.ops.delete(bm, geom=gone, context="FACES")
    bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 4])
    bm.verts.index_update()
    mirrored = np.linalg.det(frame.m) < 0
    local = np.array([v.co[:] for v in bm.verts])
    out_faces, out_uv = [], []
    for f in bm.faces:
        idx = [v.index for v in f.verts]
        n = [abs(c) for c in f.normal]
        axis = n.index(max(n))
        a, b = ((1, 2), (0, 2), (0, 1))[axis]
        if uv == "plane":
            a, b = 0, 1
        coords = [(local[i][a], local[i][b]) for i in idx]
        if mirrored:
            idx.reverse()
            coords.reverse()
        out_faces.append(idx)
        out_uv.append(coords)
    bm.free()
    buckets.setdefault(node, []).append((frame(local), out_faces, colour, mid, out_uv))


# --- 2D outlines -----------------------------------------------------------------------------------

def circle(r, n=64, cu=0.0, cv=0.0):
    a = np.linspace(0, 2 * math.pi, n, endpoint=False)
    return np.c_[cu + r * np.cos(a), cv + r * np.sin(a)]


def rrect(cu, cv, w, h, r, seg=5):
    r = min(r, w / 2 - 1e-5, h / 2 - 1e-5)
    pts = []
    for k, (su, sv) in enumerate(((1, 1), (-1, 1), (-1, -1), (1, -1))):
        for a in np.linspace(k * math.pi / 2, (k + 1) * math.pi / 2, seg + 1):
            pts.append((cu + su * (w / 2 - r) + r * math.cos(a), cv + sv * (h / 2 - r) + r * math.sin(a)))
    return np.array(pts)


def sector(r0, r1, a0, a1, r, seg=4, arc=10):
    """Rounded ring segment; angles in degrees, clockwise from the top of the face."""
    mid = (r0 + r1) / 2
    k = math.radians(1) * mid
    base = rrect((a0 + a1) / 2 * k, mid, (a1 - a0) * k, r1 - r0, r, seg)
    pts = []
    for i, p in enumerate(base):
        q = base[(i + 1) % len(base)]
        n = arc if abs(q[0] - p[0]) > 0.02 else 1
        pts += [p + (q - p) * t / n for t in range(n)]
    pts = np.array(pts)
    a = pts[:, 0] / mid
    return np.c_[pts[:, 1] * np.sin(a), -pts[:, 1] * np.cos(a)]


def offset(poly, d):
    """Moves an outline outward by d (inward when negative)."""
    e = np.roll(poly, -1, 0) - poly
    e /= np.linalg.norm(e, axis=1)[:, None]
    n = np.c_[e[:, 1], -e[:, 0]]
    area = np.sum(poly[:, 0] * np.roll(poly[:, 1], -1) - np.roll(poly[:, 0], -1) * poly[:, 1])
    n *= 1 if area > 0 else -1
    m = n + np.roll(n, 1, 0)
    m /= np.maximum(np.sum(m * n, axis=1), 0.35)[:, None]
    return poly + m * d


# --- 3D primitives ---------------------------------------------------------------------------------

def stack(loops):
    """Joins outlines [(points, heights)] into a tube; returns verts and faces."""
    verts, faces = [], []
    n = len(loops[0][0])
    for pts, h in loops:
        hs = np.broadcast_to(np.asarray(h, float), (n,))
        verts += [(p[0], p[1], z) for p, z in zip(pts, hs)]
    for k in range(len(loops) - 1):
        for i in range(n):
            j = (i + 1) % n
            faces.append((k * n + i, k * n + j, (k + 1) * n + j, (k + 1) * n + i))
    return verts, faces


def rounding(b, seg):
    return [(b * (1 - math.cos(t)), b * math.sin(t)) for t in np.linspace(0, math.pi / 2, seg + 1)]


def plate(node, frame, outline, h0, h1, bevel, colour, mid, holes=(), seg=3, top=None, keep_back=False,
          uv=None, hole_bevel=None):
    """A slab with rounded edges. top(u, v) is added to the height of the upper part."""
    lift = (lambda p: np.array([top(*q) for q in p])) if top else (lambda p: 0.0)
    hole_bevel = bevel if hole_bevel is None else hole_bevel
    verts, faces, caps = [], [], []

    def add(loops):
        base = len(verts)
        v, f = stack(loops)
        verts.extend(v)
        faces.extend(tuple(i + base for i in q) for q in f)
        n = len(loops[0][0])
        return list(range(base, base + n)), list(range(base + (len(loops) - 1) * n, base + len(loops) * n))

    for k, (poly, b) in enumerate([(outline, bevel)] + [(h, hole_bevel) for h in holes]):
        sign = -1 if k == 0 else 1
        loops = [(poly, h0)]
        for inset, rise in rounding(b, seg if b > 0.0011 else 1):
            q = offset(poly, sign * inset) if inset else poly
            loops.append((q, h1 - b + rise + lift(q)))
        caps.append(add(loops))
    for side in (0, 1):
        rings = [c[side] for c in caps]
        flat = [i for r in rings for i in r]
        for t in tessellate_polygon([[Vector((verts[i][0], verts[i][1], 0)) for i in r] for r in rings]):
            faces.append(tuple(flat[i] for i in t))
    drop = None if keep_back else (lambda c, n: n.z < -0.99 and c.z < h0 + 1e-5)
    emit(node, frame, verts, faces, colour, mid, drop, uv)


def lathe(node, frame, profile, seg, colour, mid, closed=False, sunk=None):
    """Turns a profile [(radius, height)] around h. A foot sunk into the surface is left open."""
    foot = profile[0][1]
    sunk = foot < 0 if sunk is None else sunk
    loops = [(circle(max(r, 1e-4), seg), h) for r, h in profile]
    if closed:
        loops.append(loops[0])
    verts, faces = stack(loops)
    if not closed:
        n = len(loops[0][0])
        faces += [tuple(range(n)), tuple(range(len(verts) - n, len(verts)))]
    emit(node, frame, verts, faces, colour, mid, (lambda c, n: n.z < -0.99 and c.z < foot + 1e-5) if sunk and not closed else None)


def box(node, frame, size, bevel, colour, mid, centre=(0, 0, 0), seg=2):
    w, d, h = size
    plate(node, frame.at(centre[0], centre[1]), rrect(0, 0, w, d, max(bevel, 0.0008), seg),
          centre[2] - h / 2, centre[2] + h / 2, min(bevel, h * 0.49), colour, mid, seg=seg, keep_back=True)


def smooth_closed(points, radius, seg=5):
    """Rounds the corners of a closed polygon; radius may be one number or one per corner."""
    pts = np.array(points, float)
    rs = np.broadcast_to(radius, (len(pts),))
    out = []
    for i, p in enumerate(pts):
        a, b = pts[i - 1] - p, pts[(i + 1) % len(pts)] - p
        la, lb = np.linalg.norm(a), np.linalg.norm(b)
        a, b = a / la, b / lb
        half = math.acos(np.clip(a @ b, -1, 1)) / 2
        if rs[i] < 1e-5 or half > 1.55:
            out.append(p)
            continue
        t = min(rs[i] / math.tan(half), la * 0.49, lb * 0.49)
        r = t * math.tan(half)
        c = p + (a + b) / np.linalg.norm(a + b) * (r / math.sin(half))
        s, e = p + a * t - c, p + b * t - c
        ang = math.acos(np.clip(s @ e / r ** 2, -1, 1))
        for k in range(seg + 1):
            f = k / seg
            out.append(c + (s * math.sin((1 - f) * ang) + e * math.sin(f * ang)) / math.sin(ang))
    return np.array(out)


def loft_x(node, profile, x0, x1, r0, r1, colour, mid, seg=5, shrink=None, drop=None, tag=None, inset_profile=None):
    """Extrudes a closed (y, z) profile along x with rounded ends of radius r0 and r1.

    inset_profile(d) is needed when an end radius exceeds a corner radius: a plain offset folds there.
    """
    loops = []
    sides = [(x0 + i, inset_at) for inset_at, i in reversed([(b, a) for a, b in _end(r0, seg)])]
    sides += [(x1 - i, inset_at) for inset_at, i in [(b, a) for a, b in _end(r1, seg)]]
    verts, faces = [], []
    n = len(profile)
    cx = (x0 + x1) / 2
    for x, inset in sides:
        q = profile if inset <= 1e-7 else inset_profile(inset) if inset_profile else offset(profile, -inset)
        s = 1.0 if shrink is None else np.array([shrink(y) for y in profile[:, 0]])
        xs = cx + (x - cx) * s
        verts += [(a, b[0], b[1]) for a, b in zip(np.broadcast_to(xs, (n,)), q)]
        loops.append(None)
    for k in range(len(sides) - 1):
        for i in range(n):
            j = (i + 1) % n
            if tag and tag(k, len(sides) // 2 - 1, i):
                continue
            faces.append((k * n + i, k * n + j, (k + 1) * n + j, (k + 1) * n + i))
    for base in (0, (len(sides) - 1) * n):
        for t in tessellate_polygon([[Vector((verts[base + i][1], verts[base + i][2], 0)) for i in range(n)]]):
            faces.append(tuple(base + i for i in t))
    if node is None:
        return verts, faces
    emit(node, WORLD, verts, faces, colour, mid, drop)


def _end(r, seg):
    """(distance from the end, inset of the profile), end face last."""
    if r <= 0:
        return [(0.0, 0.0)]
    return [(r * (1 - math.sin(t)), r * (1 - math.cos(t))) for t in np.linspace(0, math.pi / 2, seg + 1)]


def tube(node, path, half, corner, colour, mid, bend=0.03, seg=5):
    """A rounded square bar bent along a path."""
    pts = [np.array(p, float) for p in path]
    line = [(pts[0], None)]
    for a, p, b in zip(pts, pts[1:], pts[2:]):
        u, w = (a - p) / np.linalg.norm(a - p), (b - p) / np.linalg.norm(b - p)
        for t in np.linspace(0, 1, seg + 1):
            line.append(((1 - t) ** 2 * (p + u * bend) + 2 * t * (1 - t) * p + t ** 2 * (p + w * bend), None))
    line.append((pts[-1], None))
    line = [p for p, _ in line]
    section = rrect(0, 0, 2 * half, 2 * half, corner, 3)
    verts, faces, n = [], [], len(section)
    side = np.cross(pts[1] - pts[0], pts[2] - pts[1])
    side /= np.linalg.norm(side)
    for i, p in enumerate(line):
        d = line[min(i + 1, len(line) - 1)] - line[max(i - 1, 0)]
        d /= np.linalg.norm(d)
        w = np.cross(d, side)
        verts += [p + side * s[0] + w * s[1] for s in section]
    for k in range(len(line) - 1):
        faces += [(k * n + i, k * n + (i + 1) % n, (k + 1) * n + (i + 1) % n, (k + 1) * n + i) for i in range(n)]
    faces += [tuple(range(n)), tuple(range(len(verts) - n, len(verts)))]
    emit(node, WORLD, verts, faces, colour, mid)


def screw(node, frame, u, v, h, r=0.0045, colour=METAL, mid=CHROME, washer=0.0):
    """Button head screw with a hex socket, on a washer when its radius is given."""
    n = 12
    hexa = np.array([(math.cos(a), math.sin(a)) for a in np.linspace(0, 2 * math.pi, n, endpoint=False)])
    hexa *= (0.42 * r / np.cos((np.arange(n) % 2) * math.pi / 6) * math.cos(math.pi / 6))[:, None]
    if washer:
        k = 0.0009
        lathe(node, frame.at(u, v, h), [(washer, 0.0), (washer - 0.0013, k), (r * 0.9, k)], 14, colour, mid)
        h += k
    loops = [(circle(r, n), 0), (circle(r * 0.92, n), r * 0.33), (circle(r * 0.60, n), r * 0.55),
             (hexa, r * 0.55), (hexa * 0.95, r * 0.12)]
    verts, faces = stack(loops)
    faces.append(tuple(range(len(verts) - n, len(verts))))
    emit(node, frame.at(u, v, h), verts, faces, colour, mid)


# --- Shapes shared by the visible model and the collision shape ------------------------------------
# All tables are (height y, value) in metres, taken from the maker's 1:10 front, side and plan views.

def table(*pairs):
    ys, vs = zip(*sorted(pairs))
    return lambda y: float(np.interp(y, ys, vs))


def plane_z(y):
    """The flat front the control ring sits on."""
    return FACE[1].o[2] + (FACE[1].o[1] - y) * TILT_S / TILT_C + FACE_H / TILT_C


RIM_Z = table((0.5553, 0.2773), (0.5831, 0.2867), (0.6095, 0.2941), (0.6356, 0.3001), (0.6616, 0.3048), (0.6873, 0.3083), (0.7128, 0.3106),
              (0.7381, 0.3117), (0.7633, 0.3118), (0.7883, 0.3108), (0.8133, 0.3089), (0.8381, 0.3061), (0.8629, 0.3025), (0.9124, 0.2929),
              (0.9619, 0.2808), (1.0116, 0.2666), (1.0616, 0.2507), (1.1378, 0.2246), (1.3446, 0.1498), (1.6924, 0.0231), (2.0, -0.0890))
CREST_Z = table((0.5553, 0.2784), (0.5760, 0.2879), (0.5971, 0.2964), (0.6190, 0.3038), (0.6410, 0.3100), (0.6600, 0.3148), (0.6800, 0.3190),
                (0.7100, 0.3233), (0.7400, 0.3257), (0.7700, 0.3263), (0.8000, 0.3253), (0.8300, 0.3226), (0.8600, 0.3182), (0.8840, 0.3130),
                (0.8980, 0.3093), (0.9180, 0.3036), (0.9400, 0.2968), (1.0, 0.2750), (2.0, -0.0890))
SIDE_Z = table((0.5840, 0.2756), (0.6000, 0.2804), (0.6500, 0.2924), (0.7000, 0.2993), (0.7600, 0.3014), (0.8000, 0.2994), (0.8500, 0.2936),
               (0.9000, 0.2846), (0.9500, 0.2729), (1.0000, 0.2590), (1.0500, 0.2434), (1.1000, 0.2267), (1.2000, 0.1919), (1.3000, 0.1554),
               (1.5000, 0.0828), (1.6500, 0.0283), (2.0, -0.0990))
RIM_X = table((0.6000, 0.4016), (0.6500, 0.4006), (0.7600, 0.3997), (0.9000, 0.3993), (1.1000, 0.3998), (1.3000, 0.4009), (1.6500, 0.4030), (2.0, 0.4040))
SIDE_X = table((0.3540, 0.4207), (0.5840, 0.4123), (0.6000, 0.4119), (0.6500, 0.4112), (0.7600, 0.4100), (0.9000, 0.4097), (1.1000, 0.4102),
               (1.3000, 0.4113), (1.6500, 0.4131), (2.0, 0.4138))
FOLD_Z = table((0.3620, 0.0880), (1.6100, -0.1900), (2.0, -0.1900))   # line where the white shell meets the black side panel
BACK_X = 0.4209
CORNER_RIM = [(0.4018, 0.6040), (0.3995, 0.5900), (0.3965, 0.5815), (0.3925, 0.5745), (0.3875, 0.5690), (0.3815, 0.5645), (0.3745, 0.5612),
              (0.3635, 0.5583), (0.3500, 0.5562), (0.3300, 0.5553)]
CORNER_SIDE = [(0.4123, 0.5840), (0.4091, 0.5621), (0.4059, 0.5537), (0.4017, 0.5466), (0.3965, 0.5406), (0.3905, 0.5357), (0.3837, 0.5317),
               (0.3721, 0.5274), (0.3592, 0.5246), (0.3404, 0.5229)]
SHELL_FOOT, SHELL_TOP = 0.3540, 1.9365


def front_z(x, y):
    """Front of a shell at the distance x from its middle: flat at the ring, arched across the belly."""
    plane = plane_z(y)
    rim, crest = min(RIM_Z(y), plane), min(CREST_Z(y), plane)
    z = rim + (crest - rim) * (1 - (x / 0.4) ** 2)
    # The seat of the control ring stays flat.
    t = min(max((math.hypot(x, face_v(y)) - 0.3775) / 0.050, 0.0), 1.0)
    return plane + (z - plane) * t * t * (3 - 2 * t)


def slope_side(x, y):
    return min(max((abs(x) - 0.335) / (SIDE_X(y) - 0.335), 0.0), 1.0)


def slope_z(x, y):
    """Flat lower slope that rounds back at its sides."""
    return 0.1130 + (y - 0.3540) * 0.8376 - 0.030 * (1 - math.sqrt(1 - slope_side(x, y) ** 2))


def pocket_top(x):
    """Upper edge of the recess with the three foot screws."""
    q = (abs(x) - 0.300) / 0.052
    return 0.4080 if q <= 0 else SHELL_FOOT if q >= 1 else SHELL_FOOT + 0.054 * math.sqrt(1 - q * q)


POCKET_Z = 0.1165


# The control ring, measured in the maker's square on view, two axonometric views of its parts and a side view.
# Covers and button frames have the same section, so the ring reads as one body cut by radial seams.
COVER_HALF, FRAME_HALF, OPENING_HALF = 12.65, 9.50, 7.70     # degrees
COVER_R0, COVER_R1, STRIP_R1 = 0.2625, 0.3456, 0.3534
COVER_SECTION = ([0.2625, 0.2675, 0.2720, 0.2877, 0.2952, 0.3456], [-0.0236, -0.0200, -0.0193, -0.0108, -0.0090, -0.0090])
STRIP_H = FACE_H - 0.0210      # ledge along the outer edge


def spacer_top(r):
    """Height of the ring's clear covers above the ring's origin."""
    return FACE_H + float(np.interp(r, *COVER_SECTION))


# Button cap: edge of the crowned top, upper and lower end of the walls, each as (r inside, r outside, half angle, corner).
CAP_TOP, CAP_RIM, CAP_FOOT = (0.2740, 0.3400, 6.80, 0.0028), (0.2725, 0.3440, 7.25, 0.0036), (0.2717, 0.3458, 7.36, 0.0040)
# Height along the middle, one smooth curve through the measured points so the clear surface has no creases.
BUTTON_CROWN = np.polyfit(np.array([0.2739, 0.2814, 0.2844, 0.2875, 0.2908, 0.2941, 0.2976, 0.3010, 0.3048, 0.3086, 0.3124, 0.3163, 0.3203, 0.3244,
                                    0.3285, 0.3400]) - 0.307,
                          np.array([-1.8, 3.6, 5.9, 7.9, 9.8, 11.5, 13.1, 14.5, 15.8, 17.0, 18.0, 19.0, 19.9, 20.7, 21.5, 23.4]) * 0.001 - 0.0165, 4)
# Rise towards the sides per degree squared: hollow at the hinge, domed at the outer edge.
BUTTON_SIDES = np.polyfit([0.2740 - 0.307, 0.3400 - 0.307], [0.000078, -0.000112], 1)


def button_top(r, t):
    """Button cap: r from the middle of the ring, t degrees from the middle of the button."""
    return FACE_H + float(np.polyval(BUTTON_CROWN, r - 0.307) + np.polyval(BUTTON_SIDES, r - 0.307) * t * t)


def crown_normals(points, normals):
    """Exact normals for the crowned part of player 1's buttons; the rounded rim keeps its own."""
    f = FACE[1]
    rel = (points - f.o) @ np.linalg.inv(f.m)
    r, angle = np.hypot(rel[:, 0], rel[:, 1]), np.degrees(np.arctan2(rel[:, 0], -rel[:, 1]))
    t = angle % 45 - 22.5
    top = np.abs(rel[:, 2] - np.array([button_top(*q) for q in zip(r, t)])) < 2e-5
    radial = np.c_[rel[:, 0], rel[:, 1]] / r[:, None]
    rise = np.polyval(np.polyder(BUTTON_CROWN), r - 0.307) + BUTTON_SIDES[0] * t * t
    turn = 2 * np.polyval(BUTTON_SIDES, r - 0.307) * t * math.degrees(1) / r
    slope = radial * rise[:, None] + np.c_[-radial[:, 1], radial[:, 0]] * turn[:, None]
    exact = np.c_[-slope, np.ones(len(r))] @ f.m
    exact /= np.linalg.norm(exact, axis=1)[:, None]
    return np.where(top[:, None], exact, normals)


def cover_normals(points, normals):
    """Even normals on the ring's covers and frames: flat stays flat, the slope stays straight, the bend between them is round."""
    for f in FACE.values():
        rel = (points - f.o) @ np.linalg.inv(f.m)
        r = np.hypot(rel[:, 0], rel[:, 1])
        on = (r > 0.2715) & (r < COVER_R1) & (np.abs(rel[:, 2] - np.interp(r, COVER_SECTION[0], COVER_SECTION[1]) - FACE_H) < 2e-5) & (normals @ f.m[2] > 0.7)
        slope = np.where(r < 0.2885, (COVER_SECTION[1][3] - COVER_SECTION[1][2]) / (COVER_SECTION[0][3] - COVER_SECTION[0][2]), 0.0)
        exact = np.c_[-slope * rel[:, 0] / r, -slope * rel[:, 1] / r, np.ones(len(r))] @ f.m
        exact /= np.linalg.norm(exact, axis=1)[:, None]
        normals = np.where(on[:, None], exact, normals)
    return normals


SEAM_X = 0.0775
COLUMN_Z = lambda y: 0.0686 + (1.4400 - y) * TILT_S / TILT_C     # face of the centre column's sloped panels
COLUMN_PROFILE = [(1.9450, COLUMN_Z(1.9450) - 0.0030), (1.1200, COLUMN_Z(1.1200) - 0.0030), (1.1190, 0.1830), (0.9985, 0.1830), (0.9980, 0.2370),
                  (0.5265, 0.2370), (0.3655, 0.1022), (0.3520, 0.0990), (0.3520, -0.1000), (1.9450, -0.1800)]
BASE_PROFILE = [(0.3515, 0.0984), (0.3515, 0.2302), (0.3383, 0.2662), (0.1043, 0.3160), (0.0656, 0.2778), (0.0656, 0.2318), (0.0656, 0.0984)]
LAMP_Y, LAMP_Z = 1.7955, -0.1910


def side_panel():
    """Outline (z, y) of the black side wall: straight back, round head behind the lamp, slanted front."""
    a = np.radians(np.linspace(180, -90, 28))
    head = np.c_[LAMP_Z + 0.1520 * np.cos(a), LAMP_Y + 0.1520 * np.sin(a)]
    return np.vstack([[(-0.3500, 0.0730), (-0.3500, 1.70)], head[1:], [(-0.1900, 1.6130), (0.0870, 0.3640), (0.0935, 0.3550), (0.1005, 0.3500),
                      (0.1100, 0.3490), (0.1100, 0.3430), (0.1196, 0.3171), (0.1735, 0.3171), (0.2268, 0.0690), (0.2240, 0.0641), (-0.3400, 0.0641)]])


# Section (z, y) of the light box: lit face, rolled front edge, kink and rear fold.
FACE_BACK, FACE_FRONT = (-0.1160, 1.9530), (0.1465, 2.1741)
CANOPY_FACE = Frame((0, FACE_BACK[1], FACE_BACK[0]), (1, 0, 0), (0, 0.6442, 0.7649), (0, -0.7649, 0.6442))
CANOPY_LENGTH = 0.3432
CANOPY_REAR = [(-0.0420, 2.0560), (-0.0546, 2.0834), (-0.1626, 2.1524), (-0.1692, 2.1564), (-0.1772, 2.1591), (-0.1880, 2.1603), (-0.1991, 2.1597),
               (-0.2065, 2.1577), (-0.3340, 2.1112), (-0.3340, 1.9540), (-0.1420, 1.9540)]


def canopy_top(v):
    """Thickness of the tray above its lit face."""
    z, y = CANOPY_FACE((0, v, 0))[[2, 1]]
    # Where the upper sheet's line meets the normal of the face.
    slope = (2.1942 - 2.0836) / (0.0978 + 0.0546)
    rise = 2.0836 + (z + 0.0546) * slope - y
    return min(rise / (0.7649 * slope + 0.6442), 0.0300 + 0.15 * v)


def shell_outline():
    """Half of the shell's edge from top to bottom centre: (x, y) on the front, (x, y, z) at the side, kind."""
    rows = [(RIM_X(y), y, SIDE_X(y), y, SIDE_Z(y)) for y in
            (SHELL_TOP, 1.85, 1.702, 1.55, 1.40, 1.25, 1.12, 1.06, 1.01, 0.96, 0.91, 0.86, 0.81, 0.76, 0.71, 0.67)]
    rows.append((0.4011, 0.6300, SIDE_X(0.6150), 0.6150, SIDE_Z(0.6150)))
    pairs = list(zip(CORNER_RIM, CORNER_SIDE)) + [((x, 0.5553), (x, 0.5229)) for x in (0.325, 0.312, 0.300, 0.24, 0.16, 0.08, 0.0)]
    return rows, [(a, b, c, d, slope_z(c, d)) for (a, b), (c, d) in pairs]


def fillet(row, sign, seg):
    """Curve from the front's edge line to the side, tangent to both."""
    ax, ay, bx, by, bz = row
    a, b = np.array((ax, ay, front_z(ax, ay))), np.array((bx, by, bz))
    n = np.array((bx - ax, by - ay))
    n /= np.linalg.norm(n)
    e = 1e-4
    t0 = np.array((n[0], n[1], (front_z(ax + n[0] * e, ay + n[1] * e) - a[2]) / e))
    down = abs(n[1])
    t1 = np.array((0, -0.7666 * down, -0.6421 * down - (1 - down)))
    k = 0.40 * np.linalg.norm(b - a)
    c, d = a + t0 / np.linalg.norm(t0) * k, b - t1 / np.linalg.norm(t1) * k
    return [((1 - t) ** 3 * a + 3 * t * (1 - t) ** 2 * c + 3 * t * t * (1 - t) * d + t ** 3 * b) * (sign, 1, 1) for t in np.linspace(0, 1, seg + 1)]


ARCH = 0.0370


def ring_hole(n=112):
    """Outline (x, y) of the round opening with the arch of the headphone recess; also where the arch starts."""
    a0 = math.asin(ARCH / RING_HOLE)
    turn = np.linspace(-a0, a0 - 2 * math.pi, n)     # from the left end of the arch over the top to its right end
    round_part = RING_HOLE * np.c_[np.sin(turn), np.cos(turn)]
    ys = [0.915, 0.900, 0.885, 0.872, 0.860]
    arch = [(ARCH, y) for y in ys] + [(ARCH * math.cos(t), 0.860 - ARCH * math.sin(t)) for t in np.linspace(0, math.pi, 17)[1:-1]] + [(-ARCH, y) for y in ys[::-1]]
    return round_part, np.array(arch)


RING_HOLE = 0.3773
BEZEL_R = 0.2615         # half the display's width: closes the gap beside it


def face_y(v, h=FACE_H):
    return FACE[1].o[1] - TILT_C * v + TILT_S * h


def face_v(y, h=FACE_H):
    return (FACE[1].o[1] + TILT_S * h - y) / TILT_C


# --- The cabinet -----------------------------------------------------------------------------------

def weld(v):
    """Points closer than 0.02 mm become one. Rounding alone parts neighbours that straddle a step."""
    tree = KDTree(len(v))
    for i, c in enumerate(v):
        tree.insert(c, i)
    tree.balance()
    owner = np.arange(len(v))
    for i, c in enumerate(v):
        if owner[i] == i:
            for _, j, _ in tree.find_range(c, 2e-5):
                if j > i and owner[j] == j:
                    owner[j] = i
    first, back = np.unique(owner, return_inverse=True)
    return v[first], back.ravel()


def stitch(v, faces):
    """Adds the points that lie on a face's open edge to that face: no hairline opens where rows of two parts differ."""
    count = {}
    for f in faces:
        for a, b in zip(f, f[1:] + f[:1]):
            count[min(a, b), max(a, b)] = count.get((min(a, b), max(a, b)), 0) + 1
    rim = np.array(sorted({i for e, n in count.items() if n == 1 for i in e}))
    out = []
    for f in faces:
        g = []
        for a, b in zip(f, f[1:] + f[:1]):
            g.append(a)
            if a != b and count[min(a, b), max(a, b)] == 1:
                d = v[b] - v[a]
                s = (v[rim] - v[a]) @ d / (d @ d)
                on = (np.linalg.norm(v[rim] - v[a] - s[:, None] * d, axis=1) < 3e-5) & (s > 1e-4) & (s < 1 - 1e-4)
                g += [int(i) for _, i in sorted(zip(s[on], rim[on])) if i not in f]
        out.append(tuple(g))
    return out


def patch(node, verts, faces, toward, colour, mid):
    """Adds an open surface; every face is turned to look along toward(centre)."""
    v = np.array(verts, float)
    v, back = weld(v)
    out, uvs = [], []
    for f in faces:
        f = [int(back[i]) for i in f]
        f = [i for k, i in enumerate(f) if i != f[k - 1]]
        if len(set(f)) < 3:
            continue
        p = v[f]
        n = sum(np.cross(p[k] - p[0], p[k + 1] - p[0]) for k in range(1, len(p) - 1))
        if np.linalg.norm(n) < 1e-10:
            continue
        if toward and n @ np.asarray(toward(p.mean(0)), float) < 0:
            f, p = f[::-1], p[::-1]
        axis = int(np.argmax(np.abs(n)))
        a, b = ((1, 2), (0, 2), (0, 1))[axis]
        out.append(f)
        uvs.append([(q[a], q[b]) for q in p])
    buckets.setdefault(node, []).append((v, out, colour, mid, uvs))


def inside(poly, p):
    x, y = poly[:, 0], poly[:, 1]
    x2, y2 = np.roll(x, -1), np.roll(y, -1)
    hit = ((y > p[1]) != (y2 > p[1]))
    with np.errstate(divide="ignore", invalid="ignore"):
        return bool(np.sum(hit & (p[0] < (x2 - x) * (p[1] - y) / (y2 - y) + x)) % 2)


def stadium(half_length, r, seg=8):
    a = np.linspace(-math.pi / 2, math.pi / 2, seg + 1)
    right = np.c_[half_length + r * np.cos(a), r * np.sin(a)]
    return np.vstack([right, -right])


def lamp_slots():
    """The four slanted lamps around the ring: centre and direction in face axes."""
    for a in (45, 135, 225, 315):
        c, s = math.cos(math.radians(a)), math.sin(math.radians(a))
        yield np.array((0.4397 * c, 0.4397 * s)), np.array(((c, s), (-s, c)))


def shell_surface(fine=True):
    """Front, edge, lower slope and side walls of one shell around x = 0. Returns [(verts, faces, toward)]."""
    sides, bottom = shell_outline()
    if not fine:
        sides, bottom = sides[2:-1:3] + sides[-1:], bottom[::3] + bottom[-1:]
        sides = [(RIM_X(SHELL_TOP), SHELL_TOP, SIDE_X(SHELL_TOP), SHELL_TOP, SIDE_Z(SHELL_TOP))] + sides
    seg = 5 if fine else 1
    parts = []
    half = sides + bottom
    rows = [fillet(r, -1, seg) for r in half] + [fillet(r, 1, seg) for r in half[-2::-1]]
    n = seg + 1
    away = lambda c: (c[0] * 2, (c[1] - 1.1) * 0.3, 1.0)

    def grid(lines):
        m = len(lines[0])
        return [p for r in lines for p in r], [(i * m + j, i * m + j + 1, (i + 1) * m + j + 1, (i + 1) * m + j)
                                               for i in range(len(lines) - 1) for j in range(m - 1)]

    parts.append((*grid(rows), away))
    # Side walls behind the edge.
    for s in (-1, 1):
        lines = [[(s * r[2], r[3], r[4]), (s * BACK_X, r[3], FOLD_Z(r[3]) - 0.014)] for r in sides]
        lines += [[(s * SIDE_X(y), y, slope_z(SIDE_X(y), y)), (s * BACK_X, y, FOLD_Z(y) - 0.014)] for y in (0.584, 0.53, 0.47, 0.41, SHELL_FOOT)]
        parts.append((*grid(lines), lambda c, s=s: (s, 0, 0)))
    # Lower slope with the screw recess.
    columns = []
    xs = [(-r[2], r[3]) for r in bottom] + [(r[2], r[3]) for r in bottom[-2::-1]]
    for x, y0 in xs:
        q = slope_side(x, y0)
        at = lambda y: math.copysign(0.335 + q * (SIDE_X(y) - 0.335), x) if q > 0 else x
        top = pocket_top(x)
        d = top - SHELL_FOOT
        line = [(at(y), y, slope_z(at(y), y)) for y in np.linspace(y0, top, 4 if fine else 2)]
        for f, z in ((0.10, 0.0010), (0.17, 0.0035), (0.24, 0.012), (0.30, 0.024), (0.40, 0.034), (0.55, 1.0), (1.0, 1.0)):
            y = top - f * d
            surface = slope_z(at(y), y)
            line.append((at(y), y, min(surface, max(surface - z, POCKET_Z))))
        columns.append(line)
    parts.append((*grid(columns), lambda c: (c[0], -0.3, 1)))
    # Front with its openings, triangulated around a grid where it is curved.
    round_part, arch = ring_hole(112 if fine else 40)
    if not fine:
        arch = arch[[0, 4, 8, 12, 16, 20, -1]]
    hole_uv = lambda q: np.array([(u, face_y(v)) for u, v in q])
    hole = np.vstack([hole_uv(round_part), arch])
    edge = [(-r[0], r[1]) for r in half if r[1] <= 1.7021] + [(r[0], r[1]) for r in half[-2::-1] if r[1] <= 1.7021]
    edge += [(0.310, 1.702), (0.310, 1.669), (-0.310, 1.669), (-0.310, 1.702)]     # room for the upper screen
    loops, slots = [np.array(edge), hole], []
    if fine:
        for centre, axes in lamp_slots():
            slots.append((centre, axes))
            loops.append(hole_uv(centre + stadium(0.0275, 0.0134) @ axes))
    points = [tuple(p) for l in loops for p in l]
    if fine:
        dense = [np.vstack([l + (np.roll(l, -1, 0) - l) * t for t in (0, 0.33, 0.67)]) for l in loops]
        for y in np.r_[np.arange(0.580, 1.05, 0.036), (1.10, 1.16)]:
            for x in np.linspace(-0.36, 0.36, 15):
                if inside(loops[0], (x, y)) and not any(inside(l, (x, y)) for l in loops[1:]) and \
                        min(np.hypot(*(d - (x, y)).T).min() for d in dense) > 0.016:
                    points.append((x, y))
    edges, start = [], 0
    for l in loops:
        edges += [(start + i, start + (i + 1) % len(l)) for i in range(len(l))]
        start += len(l)
    v2, _, f2, *_ = delaunay_2d_cdt([Vector(p) for p in points], edges, [], 0, 1e-6)
    v2 = [(p.x, p.y) for p in v2]
    keep = []
    for f in f2:
        c = np.mean([v2[i] for i in f], axis=0)
        if inside(loops[0], c) and not any(inside(l, c) for l in loops[1:]):
            keep.append(tuple(f))
    parts.append(([(x, y, front_z(x, y)) for x, y in v2], keep, lambda c: (0, 0, 1)))
    # Rolled lip of the ring's opening.
    normal = np.array((0, TILT_S, TILT_C))
    f0 = Frame((0, *FACE[1].o[1:]), *FACE[1].m)
    lip = [(RING_HOLE, 0.0), (0.3765, -0.0002), (0.3745, -0.0010), (0.3726, -0.0021), (0.3690, -0.0048), (0.3650, -0.0084), (0.3610, -0.0125),
           (0.3583, -0.0165), (0.3575, -0.0200), (0.3575, -0.0360)]
    if not fine:
        lip = [lip[0], (0.3575, -0.0194)]
    unit = round_part / RING_HOLE
    lines = [[(p[0], face_y(p[1]), front_z(p[0], face_y(p[1]))) for p in round_part]]
    lines += [[tuple(f0((u[0] * r, u[1] * r, FACE_H + h))) for u in unit] for r, h in lip[1:]]
    parts.append((*grid(lines), lambda c: f0.o - c + normal * 0.25))
    if fine:
        # The recess below cuts the lip open: close the notch behind the headphone unit.
        depth = -0.0203
        back = [f0((x, r, FACE_H + depth)) for x, r in ((-0.046, 0.342), (0.046, 0.342), (0.046, 0.400), (-0.046, 0.400))]
        parts.append(([tuple(c) for c in back], [(0, 1, 2, 3)], lambda c: normal))
        for s in (-1, 1):
            u = np.array((s * ARCH, math.sqrt(RING_HOLE ** 2 - ARCH ** 2))) / RING_HOLE
            wall = [(r, h) for r, h in lip if h > depth] + [(0.3575, depth), (RING_HOLE, depth)]
            parts.append(([tuple(f0((u[0] * r, u[1] * r, FACE_H + h))) for r, h in wall], [tuple(range(len(wall)))], lambda c, s=s: (-s, 0, 0)))
    # Dished recess below it, from the ends of the round part down.
    if fine:
        first, last = hole_uv(round_part[-1:])[0], hole_uv(round_part[:1])[0]
        arch = np.vstack([[first], arch, [last]]) if first[0] > 0 else np.vstack([[last], arch, [first]])
    inward = offset(np.vstack([arch, [(0, 1.2)]]), -1)[:-1] - arch
    inward[0], inward[-1] = (-1, 0), (1, 0)
    floor = table((0.829, 0.0026), (0.845, 0.0060), (0.865, 0.0150), (0.885, 0.0200), (0.940, 0.0200))
    lines = []
    for t in (0, 0.12, 0.35, 0.7, 1) if fine else (0, 1):
        q = arch + inward * 0.0070 * t
        lines.append([tuple(np.array((x, y, front_z(x, y))) - normal * floor(y) * t ** 1.6) for x, y in q])
    parts.append((*grid(lines), lambda c: (-c[0] * 8, 0.6, 1)))
    if fine:
        # The recess wall leans inward, the notch wall above it does not: cap the wedge between them.
        v = math.sqrt(RING_HOLE ** 2 - ARCH ** 2)
        for i in (0, -1):
            slope = [l[i] for l in lines]
            corner = tuple(f0((math.copysign(ARCH, slope[0][0]), v, FACE_H + depth)))
            parts.append((slope + [corner], [tuple(range(len(slope) + 1))], lambda c: f0.o - c))
    last = lines[-1]
    m = len(last)
    ribs = [[last[i], tuple((np.array(last[i]) + last[m - 1 - i]) / 2), last[m - 1 - i]] for i in range(m // 2 + 1)]
    parts.append((*grid(ribs), lambda c: normal))
    if fine:
        lens = []
        for centre, axes in slots:
            lines = []
            for r, h in ((0.0134, 0.0), (0.0124, -0.0002), (0.0106, -0.0012), (0.0088, -0.0026), (0.0073, -0.0032)):
                q = hole_uv(centre + stadium(0.0275, r) @ axes)
                lines.append([tuple(np.array((x, y, front_z(x, y))) + normal * h) for x, y in np.vstack([q, q[:1]])])
            parts.append((*grid(lines), lambda c: normal))
            lens.append(lines[-1][:-1])
        return parts, lens
    return parts, []


def build_body(p):
    node, f = f"Body P{p}", FACE[p]
    cx = f.o[0]
    outer = 1 if p == 2 else -1
    parts, lens = shell_surface()
    # One surface: shared points keep the shading smooth from the front to the sides.
    verts, faces, looks = [], [], []
    for v, q, toward in parts:
        base = len(verts)
        verts += [tuple(c) for c in v]
        faces += [tuple(i + base for i in t) for t in q]
        looks += [toward] * len(q)
    verts, back = weld(np.array(verts))
    faces = stitch(verts, [[int(back[i]) for i in q] for q in faces])
    turned = []
    for q, toward in zip(faces, looks):
        c = [np.array(verts[i]) for i in q]
        n = sum(np.cross(c[k] - c[0], c[k + 1] - c[0]) for k in range(1, len(c) - 1))
        turned.append(q if n @ np.asarray(toward(np.mean(c, axis=0)), float) >= 0 else q[::-1])
    patch(node, [(x + cx, y, z) for x, y, z in verts], turned, None, WHITE, SHELL)
    for loop in lens:
        patch(node, [(x + cx, y, z) for x, y, z in loop], [tuple(range(len(loop)))], lambda c: f.m[2], LENS_WHITE, LED)

    # Cover sheet of the upper screen, 5.5 mm proud, with the stepped lower edge.
    left = [(-0.3581, 1.6921), (-0.3505, 1.6904), (-0.3405, 1.6851), (-0.3221, 1.6674), (-0.3173, 1.6642), (-0.3115, 1.6613), (-0.3052, 1.6604)]
    outline = [(-0.4103, 1.9418), (0.4100, 1.9418), (0.4100, 1.6921)] + [(-x, y) for x, y in left] + left[::-1] + [(-0.4103, 1.6921)]
    outline = np.array([(x, face_v(y)) for x, y in outline])
    outline = smooth_closed(outline, [0.003, 0.003, 0.003] + [0] * 14 + [0.003], 3)
    COVER_PLATE[:] = [offset(outline, -0.0012)]
    frame_edge = offset(SCREEN_FRAME, 0.0020)
    top = FACE_H + 0.0055
    dots = [px(q[0] - (p - 1), q[1]) for q in PRINTED_SCREWS]
    plate(node, f, outline, FACE_H, top, 0.0020, (0, 0, 0), ART, holes=[frame_edge] + [circle(0.0062, 20, *d) for d in dots[:4] + dots[5:]], uv="plane", seg=3, hole_bevel=0)
    # The artwork shows its own screws a little beside the real ones: cover them with the print next to them.
    for d, pixel, away in zip(dots, PRINTED_SCREWS, CLEAN_PRINT):
        shift = np.subtract(px(pixel[0] + away[0], pixel[1] + away[1]), px(*pixel))
        if pixel == EDGE_SCREW:
            profile = ((-0.4030, top), (-0.4084, top), (-0.4099, top - 0.0005), (-0.4105, top - 0.0020))
            for a, b in zip(profile, profile[1:]):          # separate strips keep the flat part's normal straight
                corners = [(x, d[1] + s * 0.0048, h + 0.0001) for x, h in (a, b) for s in (-1, 1)]
                patch(node, [tuple(f(k)) for k in corners], [(0, 1, 3, 2)], lambda c: f.m[2] - f.m[0] * 0.5, (0, 0, 0), ART)
                v, q, c, m, _ = buckets[node].pop()
                flat = (v - f.o) @ np.linalg.inv(f.m)
                buckets[node].append((v, q, c, m, [[(flat[i, 0] + shift[0], flat[i, 1] + shift[1]) for i in t] for t in q]))
            continue
        else:
            v, q, c, m, uv = _disc(f, d, 0.0062, top)
        buckets[node].append((v, q, c, m, [[(a + shift[0], b + shift[1]) for a, b in t] for t in uv]))
    # Edge of the printed sheet around its window.
    inward = lambda c: f((*SCREEN_CENTRE, 0.1)) - c
    v, q = stack([(frame_edge, top), (offset(SCREEN_FRAME, 0.0006), top - 0.0007), (SCREEN_FRAME, top - 0.0015)])
    patch(node, [tuple(f(c)) for c in v], q, inward, (1, 1, 1), ART_FRAME)
    v, q, colour, mid, _ = buckets[node].pop()
    flat = (v - f.o) @ np.linalg.inv(f.m)
    buckets[node].append((v, q, colour, mid, [[tuple(flat[i, :2]) for i in t] for t in q]))
    # Black pocket behind the window, down to the monitor and its bezel.
    v, q = stack([(SCREEN_FRAME, top - 0.0015), (SCREEN_FRAME, DISPLAY_H + BEZEL_H)])
    patch(node, [tuple(f(c)) for c in v], q, inward, PIT_BLACK, POWDER)
    v, q = stack([(SCREEN_FRAME, DISPLAY_H + BEZEL_H), (offset(TOP_PICTURE, 0.0010), DISPLAY_H + BEZEL_H), (TOP_PICTURE, DISPLAY_H + BEZEL_H - 0.0006), (TOP_PICTURE, DISPLAY_H)])
    patch(node, [tuple(f(c)) for c in v], q, inward, PIT_BLACK, SATIN)
    for x, y in ((-0.3865, 1.9300), (-0.1300, 1.9300), (0.1300, 1.9300), (0.3868, 1.9300), (-0.3870, 1.7084), (-0.1300, 1.6738), (0.1300, 1.6738), (0.3868, 1.7084)):
        screw(node, f, x, face_v(y, top), top, 0.0050, METAL, washer=0.0069)
    # Lid between the cover sheet and the light box.
    loft_x(node, smooth_closed([(1.9433, -0.0726), (1.9330, -0.0715), (1.9330, -0.1330), (1.9433, -0.1330)], [0.004, 0.001, 0, 0], 3),
           cx - 0.4125, cx + 0.4125, 0.001, 0.001, BLACK, POWDER, 1)

    # Light tape in the gap around the control ring. Its flanks run down into the ring and the shell's lip.
    lathe(node, f, [(0.3512, -0.0200), (0.3520, -0.0085), (0.3532, -0.0075), (0.3574, -0.0075), (0.3594, -0.0190)], 112, LED_WHITE, LED, closed=True)
    # Headphone socket: upright name face, tilted jack face below it, round bottom.
    front = table((0.9360, plane_z(0.9360) - 0.0050), (0.8935, 0.3078), (0.8700, 0.2958))
    kink = 0.8935
    curve = [(0.0296 * math.cos(t), 0.8905 - 0.0222 * math.sin(t)) for t in np.linspace(0, math.pi, 17)]
    block = np.array([(-0.0296, kink), (-0.0296, 0.9360), (0.0296, 0.9360), (0.0296, kink)] + curve)
    loops = []
    for inset, drop, back in ((0, 0, True), (0, 0.0022, False), (0.0007, 0.0007, False), (0.0032, 0, False)):
        q = offset(block, inset if inset else 0.0) if inset else block
        q = q if inset == 0 or np.abs(q[:, 0]).max() < 0.0296 else offset(block, -inset)
        q = np.where(np.isclose(block, kink) & np.array((False, True)), kink, q)
        loops.append([(cx + x, y, 0.2650 if back else front(y) - drop) for x, y in q])
    n = len(block)
    verts = [c for l in loops for c in l]
    faces = [(i * n + k, i * n + (k + 1) % n, (i + 1) * n + (k + 1) % n, (i + 1) * n + k) for i in range(3) for k in range(n)]
    last = 3 * n
    faces += [tuple(last + k for k in range(4)), tuple(last + k for k in [0, 3] + list(range(4, n)))]
    patch(node, verts, faces, lambda c: ((c[0] - cx) * 3, (c[1] - 0.900) * 2, (c[2] - 0.285) * 4), BLACK, GLOSS_BLACK)
    face = side_frame(0.9300, front(0.9300), 0.8935, 0.3078, cx)
    arc = [(0.0077 * math.cos(t), 0.0010 - 0.0077 * math.sin(t)) for t in np.linspace(0, math.pi, 13)]
    inner = [(0.0060 * math.cos(t), 0.0010 - 0.0060 * math.sin(t)) for t in np.linspace(math.pi, 0, 13)]
    plate(node, face.at(0, 0.0020), np.array(arc + inner), -0.0004, 0.0004, 0.0002, SILVER, SATIN, seg=1)
    for u in (-0.0067, 0.0067):
        plate(node, face.at(0, 0.0020), rrect(u, 0.0050, 0.0036, 0.0086, 0.0014, 3), -0.0004, 0.0005, 0.0002, SILVER, SATIN, seg=1)
    socket = side_frame(0.8935, 0.3078, 0.8720, 0.2968, cx)
    lathe(node, socket, [(0.0052, -0.001), (0.0052, 0.0008), (0.0044, 0.0012), (0.0034, 0.0012), (0.0032, -0.0006)], 24, METAL, CHROME)
    lathe(node, socket, [(0.0033, -0.0006), (0.0033, 0.0002)], 16, (0.02, 0.02, 0.02), RUBBER)
    # Foot screws.
    foot = Frame((cx, 0.3665, POCKET_Z), (1, 0, 0), (0, 1, 0), (0, 0, 1))
    for u in (-0.300, 0.0, 0.300):
        screw(node, foot, u, 0, 0, 0.0050, METAL, washer=0.0077)


LENS_WHITE = (0.60, 0.68, 0.74)
PRINTED_SCREWS = ((394, 1540), (748, 1540), (394, 1874), (748, 1874), (1096, 1591), (46, 1591))
EDGE_SCREW = (1096, 1591)                  # half cut by the sheet's edge
CLEAN_PRINT = ((-18.5, 0), (19, 2), (-18, 0), (-15, -2.5), (3, 15), (-17, 0))      # way from each of them to plain print


def px(x, y):
    """Position on the face of a pixel of the body artwork (1932 px wide view)."""
    return (0.29245 - x / 1932) / 0.67384, (1 - y / 1932 - 0.476) / 0.65044


def _frame():
    c0, c1 = px(183, 1556), px(949, 1860)
    return rrect((c0[0] + c1[0]) / 2, (c0[1] + c1[1]) / 2, abs(c0[0] - c1[0]), abs(c0[1] - c1[1]), 0.029, 8)


SCREEN_FRAME = _frame()                                              # outer edge of the printed frame
SCREEN_CENTRE = tuple(np.mean(SCREEN_FRAME, axis=0))
# Both pictures are parts of one monitor, 46.5 mm behind the front. The upper one is 1080 x 450 of the 1080 x 1920 pixels
# whose play field fills the ring: 523 x 217.9 mm, its middle 1155 pixels above the play field's. The window is the whole
# printed frame: a smaller one hides the picture's edges from the player's eye height.
TOP_PICTURE = rrect(0.0, -0.559808, 0.5230, 0.217917, 0.0003, 8)
BEZEL_H = 0.0025
PIT_BLACK = srgb(0.07, 0.07, 0.075)
COVER_PLATE = []       # outline of the clear plate that lies over the printed sheet, set by build_body
PLATE_H = FACE_H + 0.0055 + 0.0006


def _disc(frame, centre, r, h):
    q = circle(r, 20, *centre)
    v = np.array([frame((a, b, h)) for a, b in q])
    n = np.cross(v[1] - v[0], v[2] - v[0])
    order = list(range(20)) if n @ frame.m[2] > 0 else list(range(20))[::-1]
    return v, [order], (0, 0, 0), ART, [[tuple(q[i]) for i in order]]


def ring_piece(node, f, a0, a1, radii, height, colour, mid, bevel=0.0010, columns=5, dents=()):
    """A piece of the ring from a0 to a1 degrees, clockwise from the top. dents lowers areas (half angle, r0, r1, depth)."""
    mid_a, half = (a0 + a1) / 2, math.radians(a1 - a0) / 2
    rm = sum(radii) / len(radii) if len(radii) else 0.3
    b = bevel / rm
    turn = [(-half, bevel), (-half + 0.3 * b, 0.3 * bevel), (-half + b, 0.0)]
    inner = list(np.linspace(-half + b, half - b, columns)[1:-1])
    rows = [(r, 0.0) for r in radii]
    rows = [(radii[0], bevel), (radii[0] + 0.3 * bevel, 0.3 * bevel)] + [(r, 0) for r in radii if radii[0] + bevel <= r <= radii[-1] - bevel] + \
           [(radii[-1] - 0.3 * bevel, 0.3 * bevel), (radii[-1], bevel)]
    rows.insert(2, (radii[0] + bevel, 0.0))
    rows.insert(-2, (radii[-1] - bevel, 0.0))
    for ha, r0, r1, _ in dents:
        w = math.radians(ha)
        inner = [a for a in inner if abs(abs(a) - w) > 0.006] + [s * (w + d) for s in (-1, 1) for d in (-0.0014, 0.0014)]
        rows = [q for q in rows if not (r0 - 0.0012 < q[0] < r0 + 0.0012 or r1 - 0.0012 < q[0] < r1 + 0.0012)]
        rows += [(r + d, 0.0) for r in (r0, r1) for d in (-0.0004, 0.0004)]
    turn += [(a, 0.0) for a in inner] + [(-a, d) for a, d in turn]
    turn.sort()
    rows = sorted(set(rows))
    radii = sorted(radii)
    verts = []
    skirt = -0.030
    lines = [(rows[0][0], None)] + rows + [(rows[-1][0], None)]
    cols = [(turn[0][0], None)] + turn + [(turn[-1][0], None)]
    for r, dr in lines:
        for a, da in cols:
            if dr is None or da is None:
                h = skirt
            else:
                h = height(r) - max(dr, da)
                for ha, r0, r1, depth in dents:
                    if abs(a) < math.radians(ha) and r0 < r < r1:
                        h -= depth
            t = a + math.radians(mid_a)
            verts.append((r * math.sin(t), -r * math.cos(t), h))
    m = len(cols)
    faces = [(i * m + j, i * m + j + 1, (i + 1) * m + j + 1, (i + 1) * m + j) for i in range(len(lines) - 1) for j in range(m - 1)]
    middle = f((0.305 * math.sin(math.radians(mid_a)), -0.305 * math.cos(math.radians(mid_a)), -0.02))
    patch(node, [tuple(f(v)) for v in verts], faces, lambda c: c - middle, colour, mid)


def turned(points, a):
    """(degrees from the direction a, radius) to face coordinates, clockwise from the top."""
    q = np.asarray(points, float)
    t = np.radians(q[:, 0] + a)
    return np.c_[q[:, 1] * np.sin(t), -q[:, 1] * np.cos(t)]


def walk(corners, columns, radii=()):
    """Closed outline through (degrees, radius) corners: arcs split into columns, radial edges at the given radii."""
    out = []
    for (a0, r0), (a1, r1) in zip(corners, corners[1:] + corners[:1]):
        out.append((a0, r0))
        if abs(r1 - r0) < 1e-6:
            n = max(1, round(columns * abs(a1 - a0) / 25))
            out += [(a0 + (a1 - a0) * k / n, r0) for k in range(1, n)]
        else:
            cuts = [r for r in radii if min(r0, r1) + 1e-4 < r < max(r0, r1) - 1e-4]
            out += [(a0 + (a1 - a0) * (r - r0) / (r1 - r0), r) for r in sorted(cuts, reverse=r1 < r0)]
    return out


def relief(node, f, a, outline, creases, height, colour, mid, bevel, foot, pits=()):
    """A moulded part that follows height(r): rounded edge, walls down to foot(r), pits = [(outline, depth, colour)].

    outline is a list of (degrees from a, radius). creases are the radii at which the section bends.
    """
    edge = turned(outline, a)
    radius = np.array([r for _, r in outline])
    flat = offset(edge, -bevel)
    verts, faces = [], []
    n = len(edge)
    lift = lambda q: np.array([height(r) for r in np.hypot(q[:, 0], q[:, 1])])
    for inset, drop in ((bevel, 0.0), (0.3 * bevel, 0.3 * bevel), (0.0, bevel), (0.0, None)):
        q = offset(edge, -inset) if inset else edge
        low = np.array([foot(r) for r in radius])
        h = low if drop is None else np.maximum(lift(q) - drop, low)
        verts += [(x, y, z) for (x, y), z in zip(q, h)]
    faces += [(k * n + i, k * n + (i + 1) % n, (k + 1) * n + (i + 1) % n, (k + 1) * n + i) for k in range(3) for i in range(n)]
    loops = [flat] + [turned(o, a) if isinstance(o, list) else o for o, _, _ in pits]
    points, lines = [], []
    for loop in loops:
        base = len(points)
        points += [tuple(q) for q in loop]
        lines += [(base + i, base + (i + 1) % len(loop)) for i in range(len(loop))]
    for crease in creases:
        ends = [i for i, (_, r) in enumerate(outline) if abs(r - crease) < 1e-5]
        ends.sort(key=lambda i: outline[i][0])
        for i, j in zip(ends[::2], ends[1::2]):
            span = outline[j][0] - outline[i][0]
            m = max(1, round(span / 3.2))
            base = len(points)
            middle = [(outline[i][0] + span * k / m, crease) for k in range(1, m)]
            if middle:
                points += [tuple(q) for q in turned(middle, a)]
            chain = [i] + list(range(base, base + m - 1)) + [j]
            lines += list(zip(chain, chain[1:]))
    v2, _, f2, _, _, _ = delaunay_2d_cdt([Vector(q) for q in points], lines, [], 0, 1e-6)
    v2 = np.array([q[:] for q in v2])
    base = len(verts)
    verts += [(x, y, z) for (x, y), z in zip(v2, lift(v2))]
    for t in f2:
        c = v2[list(t)].mean(0)
        if inside(flat, c) and not any(inside(l, c) for l in loops[1:]):
            faces.append(tuple(base + i for i in t))
    up = f((0, 0, 1)) - f((0, 0, 0))
    v3 = np.array([f(v) for v in verts])
    sides = np.roll(edge, -1, 0) - edge
    sides = np.c_[sides[:, 1], -sides[:, 0]] / np.linalg.norm(sides, axis=1)[:, None]
    area = np.sum(edge[:, 0] * np.roll(edge[:, 1], -1) - np.roll(edge[:, 0], -1) * edge[:, 1])
    middles = (edge + np.roll(edge, -1, 0)) / 2

    def toward(c):
        """Every wall looks away from the part, along the normal of its own piece of the outline."""
        at = ((c - f.o) @ np.linalg.inv(f.m))[:2]
        out = sides[int(np.argmin(np.sum((middles - at) ** 2, axis=1)))] * (1 if area > 0 else -1)
        return f.m[0] * out[0] + f.m[1] * out[1] + up * 0.05

    patch(node, v3[:4 * n], faces[:3 * n], toward, colour, mid)
    top = [tuple(i - base for i in t) for t in faces[3 * n:]]
    patch(node, v3[base:], top, lambda c: up, colour, mid)
    for loop, (_, depth, paint) in zip(loops[1:], pits):
        m, h = len(loop), lift(loop)
        ring = [(x, y, z) for (x, y), z in zip(loop, h)] + [(x, y, z - depth) for (x, y), z in zip(loop, h)]
        centre = f((*loop.mean(0), h.mean()))
        wall = [(i, (i + 1) % m, m + (i + 1) % m, m + i) for i in range(m)]
        patch(node, [f(v) for v in ring], wall, lambda c, o=centre: (o - c) + up * 0.0005, paint, mid)
        patch(node, [f(v) for v in ring[m:]], [tuple(t) for t in tessellate_polygon([[Vector((x, y, 0)) for x, y in loop]])], lambda c: up, paint, mid)


def build_controls(p):
    ring, well, f = f"Ring P{p}", f"Buttons Base P{p}", FACE[p]
    creases = COVER_SECTION[0][1:-1]
    # The outer wall ends on the ledge, the inner one goes on down to the screen.
    foot = lambda r: STRIP_H - 0.0004 if r > 0.33 else -0.0200
    ledge = lambda r: STRIP_H
    for k in range(8):
        a = 45 * k
        cover = walk([(-COVER_HALF, COVER_R1), (COVER_HALF, COVER_R1), (COVER_HALF, COVER_R0), (-COVER_HALF, COVER_R0)], 8, creases)
        holes = [(turned([(s * 9.97, 0.3086)], a)[0] + circle(0.0066, 14), 0.0042, DARK) for s in (-1, 1)]
        plaque = smooth_closed([q for q in turned(walk([(-10.8, 0.3417), (10.8, 0.3417), (10.8, 0.3293), (-10.8, 0.3293)], 9), a)],
                               [{0: 0.0015, 8: 0.0015, 9: 0.0040, 17: 0.0040}.get(i, 0.0) for i in range(18)], 3)
        relief(ring, f, a, cover, creases, spacer_top, RING_SMOKE, SMOKE, 0.0010, foot, holes + [(plaque, 0.0005, RING_SMOKE)])
        for s in (-1, 1):
            u, v = turned([(s * 9.97, 0.3086)], a)[0]
            screw(ring, f, u, v, spacer_top(0.3086) - 0.0042, 0.0037, DARK, washer=0.0051)
        ring_piece(ring, f, a - 0.42, a + 0.42, [0.2632, *creases, 0.3023], lambda r: spacer_top(r) + 0.0010, RING_SMOKE, SMOKE, 0.0007, 2)
        ends = walk([(-COVER_HALF, STRIP_R1), (COVER_HALF, STRIP_R1), (COVER_HALF, 0.3425), (-COVER_HALF, 0.3425)], 10)
        relief(ring, f, a, ends, (), ledge, RING_SMOKE, SMOKE, 0.0012, lambda r: -0.0120)
        # Frame of the button next to it: two rails and a sill at the hinge, open towards the lights.
        b = a + 22.5
        o, i = FRAME_HALF, OPENING_HALF
        corner = [(-i + 0.12, 0.2722), (-i + 0.42, 0.2712), (-i + 0.90, 0.2708)]
        sill = [(-x, r) for x, r in corner[::-1]]
        frame = walk([(-o, COVER_R1), (-i, COVER_R1), *corner, *sill, (i, COVER_R1), (o, COVER_R1), (o, COVER_R0), (-o, COVER_R0)], 8, creases)
        relief(ring, f, b, frame, creases, spacer_top, RING_SMOKE, SMOKE, 0.0010, foot)
        ends = walk([(-o, STRIP_R1), (o, STRIP_R1), (o, 0.3425), (i, 0.3425), (i, 0.3466), (-i, 0.3466), (-i, 0.3425), (-o, 0.3425)], 10)
        relief(ring, f, b, ends, (), ledge, RING_SMOKE, SMOKE, 0.0012, lambda r: -0.0120)
    # Black border between the ring and the screen.
    lathe(ring, f, [(BEZEL_R, DISPLAY_H + 0.0008), (0.2616, DISPLAY_H + 0.0020), (0.2619, DISPLAY_H + 0.0040), (0.2622, -0.0100), (0.2622, -0.0300),
                    (BEZEL_R, -0.0300)], 96, BLACK, GLOSS_BLACK, closed=True)
    # Base plate below the seams.
    lathe(well, f, [(0.262, -0.036), (0.3850, -0.036), (0.3850, -0.031), (0.262, -0.031)], 96, BLACK, POWDER, closed=True)


def ring_button(p, k):
    """Clear cap: a wedge that climbs from its hinge at the screen to a high wall at the lights."""
    f = FACE[p]
    a = 22.5 + 45 * k
    shape = lambda c: sector(c[0], c[1], a - c[2], a + c[2], c[3], 3, 7)
    polar = lambda q: (np.hypot(q[:, 0], q[:, 1]), (np.degrees(np.arctan2(q[:, 0], -q[:, 1])) - a + 180) % 360 - 180)
    lift = lambda q: np.array([button_top(r, t) for r, t in zip(*polar(q))])
    top, rim, foot = shape(CAP_TOP), shape(CAP_RIM), shape(CAP_FOOT)
    drop = 0.0012 + 0.0007 * np.clip((polar(rim)[0] - 0.334) / 0.010, 0, 1)
    loops = [(foot, -0.0120)]
    for turn in np.radians((90, 60, 30, 0)):
        q = top + (rim - top) * math.sin(turn)
        loops.append((q, lift(q) - drop * (1 - math.cos(turn))))
    # Shrinking copies of the outline towards the middle carry the curved surface.
    r, t = polar(top)
    for s in (0.84, 0.62, 0.38, 0.15):
        rs, ts = 0.3075 + (r - 0.3075) * s, np.radians(a + t * s)
        q = np.c_[rs * np.sin(ts), -rs * np.cos(ts)]
        loops.append((q, lift(q)))
    verts, faces = stack(loops)
    n = len(top)
    last = list(range(len(verts) - n, len(verts)))
    faces += [tuple(last[i] for i in t) for t in tessellate_polygon([[Vector((verts[i][0], verts[i][1], 0)) for i in last]])]
    faces.append(tuple(range(n)))
    name = f"Button{k + 1}"
    emit(name, f, verts, faces, (1, 1, 1), LAMP, lambda c, nn: nn.z < -0.99 and c.z < -0.0119)
    v, fs, col, mid, _ = buckets[name].pop()
    rel = (v - f.o) @ np.linalg.inv(f.m)
    ang = (np.degrees(np.arctan2(rel[:, 0], -rel[:, 1])) - a + 180) % 360 - 180
    # Position across the button (-1..1) and distance from the outer edge in metres, for washer_button.gdshader.
    uvs = np.c_[ang / CAP_RIM[2], CAP_RIM[1] - np.hypot(rel[:, 0], rel[:, 1])]
    buckets[name].append((v, fs, col, mid, [[tuple(uvs[i]) for i in q] for q in fs]))


def side_frame(y0, z0, y1, z1, x=0.0):
    """Frame on a surface that runs down from (y0, z0) to (y1, z1): v points down, origin in the middle."""
    d = np.array([0, y1 - y0, z1 - z0], float)
    d /= np.linalg.norm(d)
    n = np.array([0, -d[2], d[1]])
    if n[2] < 0:
        n = -n
    return Frame((x, (y0 + y1) / 2, (z0 + z1) / 2), (1, 0, 0), d, n)


def build_side_box():
    prof = smooth_closed(COLUMN_PROFILE, [0.003, 0, 0, 0.001, 0.002, 0.004, 0.003, 0, 0, 0.003], 2)
    loft_x("Side Box Side", prof, -0.0776, 0.0776, 0.0010, 0.0010, SILVER, SATIN, 1)
    # Edge strips on both sides, set back from the column's face, over a dark gap.
    strip = [(1.6923, -0.0300), (0.9527, 0.2374), (0.9527, 0.1500), (1.6923, -0.1200)]
    for s in (-1, 1):
        a, b = sorted((s * 0.0792, s * 0.0930))
        loft_x("Side Box Side", smooth_closed(strip, [0.004, 0.002, 0, 0], 2), a, b, 0.0012, 0.0012, SILVER, SATIN, 2)
        for y in (1.681, 1.440, 1.200, 0.958):
            z = COLUMN_Z(y) - 0.030
            lathe("Side Box Side", Frame((s * 0.0929, y, z), (0, 0, -s), (0, 1, 0), (s, 0, 0)), [(0.0042, -0.0005), (0.0040, 0.0012), (0.0026, 0.0026), (0.0008, 0.0030)], 12, METAL, CHROME)
        a, b = sorted((s * 0.0770, s * 0.1010))
        gap = [(1.9400, COLUMN_Z(1.94) - 0.030), (0.9500, 0.2150), (0.5265, 0.2150), (0.3800, 0.0900), (0.3525, 0.0800), (0.3525, 0.0), (1.9400, -0.16)]
        loft_x("Side Box Side", np.array(gap), a, b, 0, 0, (0.05, 0.05, 0.055), POWDER, 1)
    n = "Side Box Front"
    slope = Frame((0, 1.44, 0.0686 - 0.0030), (1, 0, 0), (0, -TILT_C, TILT_S), (0, TILT_S, TILT_C))
    at = lambda y: (slope.o[1] - y) / TILT_C
    fixings = {1.9210: 1, 1.7780: 1, 1.6085: 1, 1.4395: 1, 1.3870: 1, 1.1806: 0, 1.1433: 1}

    def sheet(frame, x0, y0, x1, y1, h=0.0028, r=0.0028, holes=()):
        """Bent sheet panel between the heights y0 and y1 (front view)."""
        v0, v1 = sorted((y0, y1))
        plate(n, frame, rrect((x0 + x1) / 2, (v0 + v1) / 2, x1 - x0, v1 - v0, r, 3), -0.0005, h, 0.0022, SILVER, SATIN, seg=3, holes=holes, hole_bevel=0.0004)

    for y0, y1 in ((1.9430, 1.8056), (1.8020, 1.4115), (1.4068, 1.1225)):
        sheet(slope, -0.0762, at(y0), 0.0762, at(y1))
    for y, socket in fixings.items():
        for u in (-0.0535, 0.0535):
            if socket:
                screw(n, slope, u, at(y), 0.0028, 0.0048, METAL, washer=0.0067)
            else:
                lathe(n, slope.at(u, at(y), 0.0028), [(0.0068, -0.001), (0.0066, 0.0010), (0.0050, 0.0022), (0.0008, 0.0028)], 18, METAL, CHROME)
    # Card reader: black glass with a white field and the small display above it.
    reader = slope.at(0, at(1.2380), 0.0028)
    plate(n, reader, rrect(0, 0, 0.0740, 0.1400, 0.0040, 4), -0.001, 0.0016, 0.0008, BLACK, GLOSS_BLACK, seg=2)
    plate(n, reader, rrect(0, 0.0170, 0.0520, 0.0820, 0.0050, 5), 0.0012, 0.0019, 0.0002, WHITE, LAMP, seg=1)
    for u in (-0.0160, 0.0160):
        plate(n, reader, rrect(u, -0.0500, 0.0200, 0.0160, 0.0025, 3), 0.0012, 0.0019, 0.0002, WHITE, LAMP, seg=1)
    # Upright notice panel, card shelf and the lower box.
    front = lambda z: Frame((0, 0, z), (1, 0, 0), (0, 1, 0), (0, 0, 1))
    wall = front(0.1835)
    sheet(wall, -0.0762, 1.0145, 0.0762, 1.1192)
    for y in (1.1010, 1.0437):
        for u in (-0.0535, 0.0535):
            screw(n, wall, u, y, 0.0028, 0.0048, METAL, washer=0.0067)
    for y in (1.0880, 1.0620):
        plate(n, wall, rrect(0, y, 0.0860, 0.0200, 0.0015, 3), 0.002, 0.0031, 0.0002, WHITE, SATIN, seg=1)
        plate(n, wall, rrect(0, y + 0.0070, 0.0840, 0.0045, 0.0008, 2), 0.002, 0.0034, 0.0002, YELLOW, SATIN, seg=1)
    up = Frame((0, 0, 0), (1, 0, 0), (0, 0, -1), (0, 1, 0))
    shelf = lambda x, z, w, d, h0, h1, b, colour, r=0.002: plate(n, up, rrect(x, -z, w, d, r, 3), h0, h1, b, colour, SATIN, seg=2)
    shelf(0, 0.2115, 0.1530, 0.0525, 0.9990, 1.0040, 0.0012, DARK)
    for x, w in ((-0.0730, 0.0062), (0, 0.0060), (0.0730, 0.0062)):
        shelf(x, 0.2030, w, 0.0310, 1.0030, 1.0127, 0.0012, DARK)
    shelf(0, 0.1885, 0.1522, 0.0060, 1.0030, 1.0127, 0.0010, DARK)
    for x in (-0.0365, 0.0365):
        plate(n, up, np.array([(x - 0.0042, -0.2120), (x + 0.0042, -0.2120), (x, -0.2080)]), 1.003, 1.0043, 0.0001, SILVER, SATIN, seg=1)
    box_z = front(0.2365)
    sheet(box_z, -0.0762, 0.9775, 0.0762, 0.9985, 0.0020, 0.0015)
    sheet(box_z, -0.0762, 0.9548, 0.0762, 0.9750, 0.0020, 0.0015)
    for u in (-0.0575, 0.0575):
        lathe(n, box_z.at(u, 0.9848, 0.0020), [(0.0046, -0.001), (0.0046, 0.0003), (0.0020, 0.0005)], 16, (0.05, 0.05, 0.055), RUBBER)
    # Face of the lower box with the coin door in its opening.
    door_hole = rrect(0, 0.78405, 0.1274, 0.2908, 0.0010, 1)
    sheet(box_z, -0.0774, 0.5272, 0.0774, 0.9530, 0.0020, 0.0010, holes=[door_hole])
    well_v, well_q = stack([(door_hole, 0.0020), (door_hole, -0.0030)])
    emit(n, box_z, well_v, well_q, (0.06, 0.06, 0.065), POWDER)
    plate(n, box_z, offset(door_hole, 0.001), -0.0045, -0.0030, 0.0001, (0.04, 0.04, 0.045), RUBBER, seg=1)
    door = box_z.at(0, 0, 0.0022)
    plate(n, door, rrect(0, 0.7843, 0.1228, 0.2802, 0.0012, 2), -0.004, 0.0, 0.0010, SILVER, SATIN, seg=2)
    key_lock(n, door.at(0.0002, 0.8948), 0.0110)
    coin = door.at(-0.00995, 0.7978)
    plate(n, coin, rrect(0, 0, 0.0635, 0.1320, 0.0030, 4), -0.0005, 0.0022, 0.0010, BLACK, POWDER, seg=2,
          holes=[rrect(0.0001, 0.0484, 0.0084, 0.0325, 0.0015, 3), rrect(0.0002, -0.0418, 0.0326, 0.0315, 0.0015, 3)], hole_bevel=0.0004)
    for u, v in ((-0.0261, 0.0602), (0.0262, 0.0602), (-0.0261, -0.0597), (0.0262, -0.0597)):
        lathe(n, coin.at(u, v, 0.0022), [(0.0035, -0.0005), (0.0034, 0.0008), (0.0024, 0.0017), (0.0006, 0.0020)], 14, METAL, CHROME)
    plate(n, coin, rrect(0, 0, 0.0600, 0.1290, 0.0020, 2), -0.0006, 0.0002, 0.0001, (0.05, 0.05, 0.055), GLOSS_BLACK, seg=1)
    for u in (-0.0022, 0.0024):                                    # cheeks of the coin slot
        plate(n, coin, rrect(u, 0.0484, 0.0030, 0.0310, 0.0010, 2), 0.0, 0.0034, 0.0008, METAL, CHROME, seg=2)
    plate(n, coin, rrect(-0.0104, 0.0155, 0.0254, 0.0149, 0.0008, 2), 0.002, 0.0026, 0.0002, SILVER, SATIN, seg=1)
    reject = np.array([(0.0087, 0.0406), (0.0263, 0.0375), (0.0263, 0.0280), (0.0245, 0.0270), (0.0245, 0.0142), (0.0263, 0.0130), (0.0263, 0.0032), (0.0087, 0.0003)])
    plate(n, coin, reject, 0.002, 0.0066, 0.0010, BLACK, POWDER, seg=2)
    plate(n, coin, rrect(0.0195, 0.0205, 0.0098, 0.0178, 0.0008, 2), 0.004, 0.0100, 0.0010, RED, GLOSS, seg=2)
    cup = coin.at(0.0002, -0.0418)
    plate(n, cup, rrect(0, 0.0078, 0.0322, 0.0150, 0.0010, 2), 0.0, 0.0016, 0.0004, DARK, SATIN, seg=1)
    plate(n, cup, rrect(0.0002, 0.0045, 0.0200, 0.0050, 0.0008, 2), 0.001, 0.0030, 0.0008, METAL, CHROME, seg=1)
    small = lambda frame, u, v, h: lathe(n, frame.at(u, v, h), [(0.0032, -0.0005), (0.0031, 0.0007), (0.0020, 0.0014), (0.0006, 0.0016)], 12, METAL, CHROME)
    for y in (0.9350, 0.7347, 0.5340):
        for u in (-0.0702, 0.0702):
            small(box_z, u, y, 0.0020)
    for u in (-0.0560, 0.0560):
        small(box_z, u, 0.5900, 0.0020)
    for u in (-0.0498, 0.0498):
        lathe(n, box_z.at(u, 0.5777, 0.0020), [(0.0047, -0.001), (0.0046, 0.0010), (0.0032, 0.0020), (0.0006, 0.0023)], 16, METAL, CHROME)
    kick = side_frame(0.5258, 0.2365, 0.3655, 0.1022)
    length = math.hypot(0.5258 - 0.3655, 0.2365 - 0.1022)
    sheet(kick, -0.0774, -length / 2 + 0.0008, 0.0774, length / 2, 0.0020, 0.0010)
    for y in (0.5155, 0.3775):
        for u in (-0.0702, 0.0702):
            small(kick, u, (0.44565 - y) / 0.7666, 0.0020)

    # Player camera: rounded white box that looks down at the players, on a black bracket.
    d = np.array((0, -0.0620, -0.0514))
    d /= np.linalg.norm(d)
    cam = Frame((0, 1.8350, 0.0102), (1, 0, 0), d, (0, d[2], -d[1]))
    base, face = rrect(0, 0, 0.1400, 0.0980, 0.0200, 6), rrect(0, 0, 0.1355, 0.0955, 0.0195, 6)
    loops = [(base, -0.0240), (base, -0.0200), (rrect(0, 0, 0.1395, 0.0976, 0.0200, 6), -0.0130), (face, -0.0050)]
    loops += [(offset(face, -i), -0.0050 + r) for i, r in rounding(0.0050, 4)[1:]]
    verts, faces = stack(loops)
    outline = loops[-1][0]
    ring_r = 0.0432
    k = len(verts)
    centre = (0, 0.0013)
    verts += [(a, b, 0.0) for a, b in np.vstack([outline, circle(ring_r, 48, *centre)])]
    for t in tessellate_polygon([[Vector((a, b, 0)) for a, b in outline], [Vector((a, b, 0)) for a, b in circle(ring_r, 48, *centre)]]):
        faces.append(tuple(k + i for i in t))
    faces.append(tuple(range(len(outline))))
    emit(n, cam, verts, faces, WHITE, GLOSS)
    lens = cam.at(*centre)
    lathe(n, lens, [(0.0432, 0.0), (0.0426, 0.0012), (0.0412, 0.0016), (0.0405, 0.0010), (0.0398, -0.0020), (0.0318, -0.0070), (0.0310, -0.0078), (0.0310, -0.0100), (0.0432, -0.0100)], 48, (0.72, 0.74, 0.76), GLOSS, closed=True)
    lathe(n, lens, [(0.0312, -0.0100), (0.0312, -0.0062), (0.0300, -0.0056), (0.0296, -0.0066), (0.0226, -0.0072), (0.0222, -0.0040), (0.0205, -0.0034), (0.0194, -0.0044),
                    (0.0160, -0.0090), (0.0156, -0.0100)], 40, BLACK, GLOSS_BLACK)
    lathe(n, lens, [(0.0158, -0.0110), (0.0150, -0.0072), (0.0110, -0.0050), (0.0060, -0.0038), (0.0008, -0.0034)], 28, NAVY, GLOSS_BLACK)
    lathe(n, cam.at(0.0530, -0.0370), [(0.0032, -0.001), (0.0032, 0.0004), (0.0026, 0.0007), (0.0006, 0.0007)], 14, RED, GLOSS)
    # Its housing sits behind the upper quarter of the plate only.
    side = [(0.0500 + 0.0200 * math.sin(a), -0.0320 - 0.0200 * math.cos(a)) for a in np.linspace(0, math.pi / 2, 7)] + [(0.0700, -0.0332)]
    housing = np.array(side + [(-u, v) for u, v in side[::-1]])
    behind = Frame(cam.o, cam.m[0], cam.m[1], -cam.m[2])
    plate(n, behind, housing, 0.0085, 0.0495, 0.0015, WHITE, GLOSS, seg=2)
    lathe(n, behind.at(0, -0.0367, 0.0495), [(0.0044, -0.0005), (0.0042, 0.0018), (0.0028, 0.0032), (0.0006, 0.0036)], 14, METAL, CHROME)
    loft_x(n, np.array([(1.9005, -0.0470), (1.8890, -0.0180), (1.8885, -0.0100), (1.8780, -0.0105), (1.8380, -0.0880)]), -0.0360, 0.0360, 0.001, 0.001, BLACK, POWDER, 1)

    # Blank name plate in front of the speaker panel.
    sign = front(-0.0125)
    plate(n, sign, rrect(0, 1.9745, 0.2820, 0.1050, 0.0300, 8), 0.0, 0.0030, 0.0008, SILVER, SATIN, seg=2)
    plate(n, sign, rrect(0, 2.0290, 0.0440, 0.0150, 0.0030, 3), 0.0, 0.0012, 0.0003, SILVER, SATIN, seg=1)
    for u in (-0.0148, 0.0148):
        screw(n, sign, u, 2.0312, 0.0012, 0.0042, METAL)

    # Both player buttons. Only the first one is a node of its own.
    tri = np.array([(-0.0168, 1.3420), (-0.0168, 1.3657), (-0.0205, 1.3683), (-0.0500, 1.3560), (-0.0518, 1.3530), (-0.0500, 1.3502), (-0.0205, 1.3378)])
    tri = np.array([(x, at(y)) for x, y in tri])
    for name, s, colour in (("Select", 1, BLUE), (n, -1, RED)):
        o = tri * (s, 1)
        plate(name, slope, smooth_closed(offset(o, -0.0004), 0.0022, 3), 0.0005, 0.0068, 0.0020, colour, LAMP, seg=4)
        plate(n, slope, smooth_closed(offset(o, 0.0028), 0.0030, 3), 0.0005, 0.0040, 0.0008, METAL, SATIN, holes=[smooth_closed(offset(o, 0.0003), 0.0022, 3)], seg=2)


def key_lock(n, frame, r):
    k = r / 0.0110
    lathe(n, frame, [(r, -0.001), (r, 0.0012 * k), (r - 0.0009, 0.0024 * k), (0.0086 * k, 0.0026 * k), (0.0080 * k, 0.0016 * k)], 28, METAL, CHROME)
    lathe(n, frame, [(0.0066 * k, -0.0005), (0.0064 * k, 0.0024 * k), (0.0006, 0.0024 * k)], 24, METAL, CHROME)
    box(n, frame.at(0, 0, 0.0024 * k), (0.0020 * k, 0.0124 * k, 0.0008), 0.0002, (0.03, 0.03, 0.03), RUBBER)


def build_base():
    n = "Base"
    # Bent cover over the lower front, one sheet per unit; the seam lies beside the centre column.
    prof = smooth_closed(BASE_PROFILE, [0, 0.003, 0.003, 0.003, 0.003, 0.001, 0], 3)
    for x0, x1 in ((-0.9534, SEAM_X - 0.0008), (SEAM_X + 0.0008, 0.9534)):
        loft_x(n, prof, x0, x1, 0.0010, 0.0010, BLACK, GLOSS_BLACK, 2, drop=lambda c, normal: normal.z < -0.9)
    front = side_frame(0.3383, 0.2662, 0.1043, 0.3160)
    down = lambda y: (y - front.o[1]) / front.m[1][1]
    dark = (0.045, 0.045, 0.05)
    for cx in (-0.5148, 0.5148):
        speaker = front.at(cx, down(0.2263))
        lathe(n, speaker, [(0.0952, -0.0005), (0.0951, 0.0006), (0.0944, 0.0008), (0.0941, 0.0002), (0.0941, -0.0005)], 56, BLACK, POWDER, closed=True)
        plate(n, speaker, circle(0.0941, 56), -0.0005, 0.0003, 0.0001, BLACK, GRILLE, seg=1)
        # The slots sit lower and start on the other side at the left unit.
        rows, shift = ((0.2301, 0.2239, 0.2181, 0.2124), 0) if cx > 0 else ((0.2067, 0.2009, 0.1949, 0.1891), 1)
        for row, y in enumerate(rows):
            for x in (-0.0290, -0.0050, 0.0190):
                plate(n, speaker, stadium(0.0089, 0.0013, 4) + (x + 0.0119 * ((row + shift + 1) % 2), down(y) - down(0.2263)), 0.0, 0.0006, 0.0001, dark, RUBBER, seg=1)
    # Cash door in its own recess.
    hole = rrect(-0.0535, down(0.2243), 0.2195, 0.2196, 0.0015, 2)
    plate(n, front, hole, -0.001, 0.0002, 0.0001, (0.025, 0.025, 0.03), RUBBER, seg=1)
    plate(n, front, rrect(-0.0536, down(0.2260), 0.2116, 0.2120, 0.0015, 2), 0.0, 0.0010, 0.0008, BLACK, GLOSS_BLACK, seg=2)
    key_lock(n, front.at(-0.1277, down(0.2262), 0.0010), 0.0112)

    def rivet(frame, x, v, h=0.0, r=0.0032):
        lathe(n, frame.at(x, v, h), [(r, -0.0004), (r * 0.96, r * 0.22), (r * 0.62, r * 0.44), (r * 0.1, r * 0.5)], 8, DARK, CHROME)

    upper, lower = side_frame(0.3515, 0.2302, 0.3383, 0.2662), Frame((0, 0.08495, 0.2969), (1, 0, 0), (0, -0.7118, -0.7024), (0, -0.7024, 0.7118))
    edges = (-0.9468, 0.0690, 0.0848, 0.9468)
    for x in edges:
        for y in (0.3240, 0.2240 if x in edges[:2] else 0.2215, 0.1246 if x in edges[:2] else 0.1183):
            rivet(front, x, down(y))
        rivet(upper, x, -0.0125)
        rivet(lower, x, (0.08495 - 0.0923) / 0.7118)
        rivet(lower, x, (0.08495 - 0.0735) / 0.7118)
    for x in (-0.1550, -0.0533, 0.0480):
        rivet(upper, x, 0.0100)
        rivet(front, x, down(0.1105))
    for y in (0.3240, 0.2240, 0.1246):
        rivet(front, -0.1724, down(y))
    # Folded lower edge with the holes for lifting bolts.
    for x in (-0.9170, -0.5970, -0.2770, 0.0430, 0.1100, 0.3800, 0.6500, 0.9210):
        lathe(n, lower.at(x, (0.08495 - 0.0744) / 0.7118), [(0.0047, -0.0004), (0.0047, 0.0002), (0.0010, 0.0003)], 14, dark, RUBBER)
    # Top plate behind the fold, floor of the cabinet.
    plate(n, Frame((0, 0.3500, 0.0), (1, 0, 0), (0, 0, -1), (0, 1, 0)), rrect(0, -0.03, 1.87, 0.17, 0.002, 1), -0.002, 0.0, 0.0002, BLACK, POWDER, seg=1)
    plate(n, Frame((0, 0.0641, 0.0), (1, 0, 0), (0, 0, 1), (0, -1, 0)), rrect(0, -0.0605, 1.88, 0.5750, 0.002, 1), -0.002, 0.0, 0.0002, BLACK, POWDER, seg=1)

    # Black side walls with a recessed handle each.
    wall = side_panel()
    grip = rrect(-0.1398, 0.5997, 0.1100, 0.0592, 0.0045, 4)
    for s in (-1, 1):
        f = Frame((0, 0, 0), (0, 0, 1), (0, 1, 0), (s, 0, 0))
        plate(n, f, wall, 0.9372, 0.9527, 0.0010, BLACK, POWDER, holes=[offset(grip, -0.004)], seg=2, keep_back=True)
        opening = smooth_closed([(-0.1870, 0.5820), (-0.0930, 0.5820), (-0.0930, 0.6210), (-0.1870, 0.6210)], 0.0070, 4)
        plate(n, f, grip, 0.9520, 0.9556, 0.0012, BLACK, SATIN, holes=[opening], seg=2)
        back = offset(opening, -0.0040)
        v, q = stack([(opening, 0.9545), (opening, 0.9450), (back, 0.9200)])
        emit(n, f, v, q + [tuple(range(2 * len(opening), 3 * len(opening)))], dark, POWDER, lambda c, m: False)
        plate(n, f, smooth_closed([(-0.1830, 0.6060), (-0.0970, 0.6060), (-0.0950, 0.6140), (-0.1000, 0.6205), (-0.1800, 0.6205), (-0.1850, 0.6140)], 0.002, 2), 0.9350, 0.9530, 0.0020, BLACK, SATIN, seg=3)
        # Plate with a slot next to the lamp.
        tab = smooth_closed([(-0.0600, 1.8780), (-0.0128, 1.8888), (-0.0090, 1.8885), (0.0084, 1.8449), (0.0070, 1.8400), (-0.0370, 1.8178), (-0.0700, 1.8300)], [0, 0.003, 0.004, 0.003, 0.004, 0, 0], 3)
        c, a = np.array((-0.0110, 1.8612)), np.array((0.0128, -0.0330))
        a /= np.linalg.norm(a)
        slot = c + stadium(0.0136, 0.0032, 5) @ np.array((a, (-a[1], a[0])))
        plate(n, f, tab, 0.9330, 0.9358, 0.0005, BLACK, POWDER, holes=[slot], seg=1, keep_back=True)
    build_back(n)
    build_feet(n)


REAR_Z = -0.3403       # rear sheets; the side walls stand out behind them


def build_back(n):
    """Rear of both units. x is the cabinet's own, h stands out to the rear."""
    rear = Frame((0, 0, REAR_Z), (-1, 0, 0), (0, 1, 0), (0, 0, -1))
    dark = (0.045, 0.045, 0.05)
    turned = lambda outline: np.asarray(outline, float) * (-1, 1)
    slab = lambda x0, x1, y0, y1, r=0.001, seg=1: turned(rrect((x0 + x1) / 2, (y0 + y1) / 2, x1 - x0, y1 - y0, r, seg))
    put = lambda x, y, h=0.0: rear.at(-x, y, h)

    def bolt(x, y, h):
        """Low round head on its flange."""
        lathe(n, put(x, y, h), [(0.0080, -0.0004), (0.0080, 0.0016), (0.0077, 0.0019), (0.0047, 0.0019), (0.0043, 0.0027), (0.0004, 0.0028)], 10, METAL, CHROME)

    # Sheets of both units with the two narrow edge strips between them.
    inlet = slab(-0.7568, -0.6195, 0.1502, 0.2520, 0.0012)
    for x0, x1, holes in ((-0.9372, 0.0624, [inlet]), (0.0628, 0.0774, ()), (0.0778, 0.0924, ()), (0.0928, 0.9372, ())):
        plate(n, rear, slab(x0, x1, 0.0673, 1.8600), -0.006, 0.0, 0.0004, BLACK, POWDER, seg=1, holes=holes)
    plate(n, rear, slab(0.0600, 0.0950, 0.0690, 1.7900), -0.0075, -0.0030, 0.0002, dark, RUBBER, seg=1)
    # Raised sheet across the top, cut out around the wall brackets.
    cut = [(-0.7630, 1.7855), (-0.7578, 1.7905), (-0.7578, 1.8040), (-0.6998, 1.8040), (-0.6998, 1.7905), (-0.6950, 1.7855)]
    lower = cut + [(-x, y) for x, y in cut[::-1]]
    top = [(-0.9080, 1.7855)] + lower + [(0.9080, 1.7855), (0.9150, 1.7925), (0.9075, 2.0850), (0.9040, 2.0948), (0.8950, 2.1028),
                                         (-0.8950, 2.1028), (-0.9040, 2.0948), (-0.9075, 2.0850), (-0.9150, 1.7925)]
    plate(n, rear, turned(top), -0.006, 0.0029, 0.0006, BLACK, POWDER, seg=1)
    # Sheet behind it that closes the light box.
    plate(n, rear, np.array([(-0.9242, 1.8580), (0.9242, 1.8580), (0.9184, 2.0870), (-0.9184, 2.0870)]), -0.0062, -0.0048, 0.0004, BLACK, POWDER, seg=1)
    for x, y in ((0.8852, 1.7983), (0.2946, 1.7983), (0.8852, 2.0885)):
        for s in (-1, 1):
            bolt(s * x, y, 0.0029)
    # Doors, held at their upper corners. Those of player 1 have a finger notch, the others a lock.
    for y0, y1 in ((0.2902, 0.8404), (1.0686, 1.6192)):
        door = [(-0.7973, y0), (-0.0002, y0), (-0.0002, y1), (-0.3745, y1), (-0.3765, y1 - 0.0050), (-0.3815, y1 - 0.0070), (-0.4185, y1 - 0.0070),
                (-0.4235, y1 - 0.0050), (-0.4255, y1), (-0.7973, y1)]
        plate(n, rear, turned(door), -0.0005, 0.0014, 0.0010, BLACK, POWDER, seg=1)
        plate(n, rear, slab(0.1475, 0.7978, y0, y1), -0.0005, 0.0014, 0.0010, BLACK, POWDER, seg=1)
        for x in (-0.7872, -0.0136, 0.1578, 0.7840):
            bolt(x, y1 - 0.0106, 0.0014)
        lock = put(0.4709, y1 - 0.0288, 0.0014)
        lathe(n, lock, [(0.0110, -0.0004), (0.0110, 0.0026), (0.0090, 0.0044), (0.0062, 0.0050), (0.0060, 0.0066), (0.0052, 0.0070), (0.0004, 0.0070)], 16, METAL, CHROME)
        box(n, lock.at(0, 0, 0.0070), (0.0016, 0.0074, 0.0006), 0.0001, dark, RUBBER, seg=1)
    # Louvred vents: a raised frame that steps down to its four screws.
    for cx, cy in ((-0.5154, 1.7133), (-0.1002, 0.2083), (0.5151, 1.7133), (0.8360, 0.2083)):
        w, d = 0.0802, 0.0702
        plate(n, rear, slab(cx - w, cx + w, cy - d, cy + d, 0.0080, 3), -0.0005, 0.0030, 0.0008, BLACK, SATIN, seg=1)
        corner = [(-w + 0.0004, d - 0.0205), (-w + 0.0100, d - 0.0205), (-w + 0.0152, d - 0.0174), (-w + 0.0184, d - 0.0110), (-w + 0.0184, d - 0.0004)]
        frame = corner + [(-x, y) for x, y in corner[::-1]] + [(-x, -y) for x, y in corner] + [(x, -y) for x, y in corner[::-1]]
        slots = []
        for i in range(11):
            half = 0.0552 if i in (0, 10) else 0.0591
            y = cy + (i - 5) * 0.0110
            slots.append(np.array([(-cx - half, y - 0.0045), (-cx + half, y - 0.0045), (-cx + half, y + 0.0045), (-cx - half, y + 0.0045)]))
        plate(n, rear, turned(np.array(frame) + (cx, cy)), 0.0020, 0.0080, 0.0040, BLACK, SATIN, seg=2, holes=slots, hole_bevel=0.0)
        plate(n, rear, slab(cx - 0.0610, cx + 0.0610, cy - 0.0610, cy + 0.0610), 0.0020, 0.0032, 0.0001, (0.02, 0.02, 0.02), RUBBER, seg=1)
        for sx in (-1, 1):
            for sy in (-1, 1):
                lathe(n, put(cx + sx * 0.0720, cy + sy * 0.0600, 0.0030), [(0.0047, -0.0004), (0.0044, 0.0016), (0.0024, 0.0027), (0.0004, 0.0029)], 8, METAL, CHROME)
    # Blank warning plates.
    mark = np.array([(-0.0172, -0.0060), (0.0172, -0.0060), (0, 0.0238)])
    for cx, cy in ((-0.3992, 1.6761), (-0.3992, 0.8973), (0.3978, 1.6756), (0.4720, 0.8973)):
        plate(n, rear, slab(cx - 0.0304, cx + 0.0304, cy - 0.0459, cy + 0.0459, 0.0010), -0.0005, 0.0005, 0.0001, SILVER, SATIN, seg=1)
        plate(n, put(cx, cy), smooth_closed(mark, 0.002, 2), 0.0, 0.0008, 0.0001, YELLOW, SATIN, seg=1)
    # Squares that show where a jack may stand.
    for cx in (-0.6280, -0.2482, 0.3246, 0.7046):
        plate(n, rear, slab(cx - 0.0140, cx + 0.0140, 0.0698, 0.0977, 0.0010), -0.0005, 0.0004, 0.0001, SILVER, SATIN, seg=1)
        plate(n, put(cx, 0.0837), np.array([(-0.0120, 0.0122), (0.0120, 0.0122), (0.0120, -0.0030), (0, -0.0120), (-0.0120, -0.0030)]), 0.0, 0.0006, 0.0001, dark, RUBBER, seg=1)
    # Wall brackets: a channel between two flanges, the upper one hooked over the raised sheet.
    for s in (-1, 1):
        f = Frame((s * 0.7300, 1.7685, 0), (0, 0, -1), (0, 1, 0), (s, 0, 0))
        back, out, half, sheet = -REAR_Z, 0.3772, 0.0224, 0.0022
        channel = np.array([(back, -half), (out, -half), (out, half), (back, half), (back, half - sheet), (out - sheet, half - sheet), (out - sheet, sheet - half), (back, sheet - half)])
        plate(n, f, channel, -0.0277, 0.0277, 0.0003, METAL, SATIN, seg=1, keep_back=True)
        hook = np.array([(back, half - 0.0010), (back + 0.0012, half - 0.0010), (back + 0.0012, 0.0350), (back + 0.0070, 0.0370), (back + 0.0070, 0.0470),
                         (back + 0.0052, 0.0470), (back + 0.0052, 0.0386), (back, 0.0368)])
        plate(n, f, hook, -0.0277, 0.0277, 0.0002, METAL, SATIN, seg=1, keep_back=True)
        plate(n, rear, slab(s * 0.7300 - 0.0277, s * 0.7300 + 0.0277, 1.7315, 1.7475, 0.0030, 2), -0.0005, 0.0012, 0.0003, METAL, SATIN, seg=1)
        for x in (-0.0202, 0.0202):
            for y in (1.7382, 1.7978):
                lathe(n, put(s * 0.7300 + x, y, 0.0012), [(0.0045, -0.0004), (0.0043, 0.0012), (0.0026, 0.0022), (0.0004, 0.0024)], 10, METAL, CHROME)
    # Deep recess with the mains inlet.
    plate(n, rear, slab(-0.7780, -0.5987, 0.1299, 0.2740, 0.0030, 2), -0.0005, 0.0010, 0.0004, METAL, SATIN, seg=1, holes=[inlet])
    floor = 0.0490
    k = len(inlet)
    v, q = stack([(inlet, 0.0005), (inlet, -floor)])
    middle = np.append(inlet.mean(0), -floor / 2)
    patch(n, [tuple(rear(c)) for c in v], q, lambda c: rear(middle) - np.array(c), BLACK, POWDER)
    patch(n, [tuple(rear((c[0], c[1], -floor))) for c in inlet], [tuple(range(k))], lambda c: rear.m[2], BLACK, POWDER)
    for x in (-0.7673, -0.6076):
        for y in (0.1612, 0.2411):
            lathe(n, put(x, y, 0.0010), [(0.0049, -0.0004), (0.0047, 0.0010), (0.0030, 0.0020), (0.0004, 0.0022)], 10, METAL, CHROME)
    unit = rear.at(0, 0, -floor)
    plate(n, unit, slab(-0.7490, -0.6612, 0.1525, 0.2500, 0.0030, 2), -0.0005, 0.0015, 0.0004, METAL, SATIN, seg=1)
    plate(n, unit, slab(-0.7270, -0.6874, 0.1764, 0.2030, 0.0015, 2), 0.0, 0.0022, 0.0005, BLACK, POWDER, seg=1)
    socket = [(-0.7130, 0.1938), (-0.7130, 0.1840), (-0.7075, 0.1785), (-0.6945, 0.1785), (-0.6890, 0.1840), (-0.6890, 0.1938)]
    plate(n, unit, turned(socket), 0.0, 0.0025, 0.0002, (0.02, 0.02, 0.02), RUBBER, seg=1)
    for x in (-0.7065, -0.7010, -0.6955):
        box(n, unit.at(-x, 0.1870, 0.0032), (0.0016, 0.0046, 0.0016), 0.0002, METAL, CHROME, seg=1)
    for x, y in ((-0.6758, 0.1757), (-0.7008, 0.1593)):
        lathe(n, unit.at(-x, y, 0.0015), [(0.0050, -0.0004), (0.0050, 0.0008), (0.0037, 0.0010), (0.0037, 0.0022), (0.0025, 0.0024), (0.0024, 0.0038), (0.0004, 0.0040)], 10, METAL, CHROME)
    lathe(n, unit.at(0.6797, 0.1983, 0.0015), [(0.0034, -0.0004), (0.0032, 0.0008), (0.0004, 0.0012)], 10, METAL, CHROME)
    # Lid over the network sockets, hung on two keyholes.
    keys = []
    for x in (0.5876, 0.6878):
        a = np.radians(np.linspace(-58, 238, 11))
        keys.append(turned(np.vstack([np.c_[x + 0.0047 * np.cos(a), 0.1760 + 0.0047 * np.sin(a)], [(x - 0.0026, 0.1500), (x, 0.1478), (x + 0.0026, 0.1500)]])))
    plate(n, rear, slab(0.5770, 0.6985, 0.1360, 0.1925, 0.0030, 2), -0.0005, 0.0013, 0.0004, METAL, SATIN, seg=1, holes=keys)
    # Bars that join the units and the cabinet's neighbours, each on two hexagon bolts.
    for x in (-0.9264, 0.0110, 0.1030, 0.8866):
        plate(n, rear, turned(stadium(0.0200, 0.0087, 5) + (x + 0.0200, 0.0927)), -0.0005, 0.0015, 0.0004, METAL, SATIN, seg=1)
        for u in (0.0, 0.0400):
            f = put(x + u, 0.0930, 0.0015)
            lathe(n, f, [(0.0080, -0.0004), (0.0080, 0.0012), (0.0063, 0.0014), (0.0063, 0.0026), (0.0050, 0.0027)], 12, METAL, CHROME)
            plate(n, f, circle(0.0058, 6), 0.0024, 0.0068, 0.0004, METAL, CHROME, seg=1)


def build_feet(n):
    up = lambda x, z: Frame((x, 0.0, z), (1, 0, 0), (0, 0, -1), (0, 1, 0))
    nut = np.array([(0.0120, 0.00693), (0.0, 0.01386), (-0.0120, 0.00693), (-0.0120, -0.00693), (0.0, -0.01386), (0.0120, -0.00693)])
    for x in (-0.9065, 0.0318, 0.1238, 0.9068):
        for z in (-0.3000, 0.1905):
            f = up(x, z)
            lathe(n, f, [(0.0168, 0.0020), (0.0228, 0.0042), (0.0228, 0.0070), (0.0120, 0.0070)] if z > 0 else [(0.0110, 0.0), (0.0195, 0.0022), (0.0228, 0.0042), (0.0228, 0.0070), (0.0120, 0.0070)], 18, METAL, CHROME)
            for h in (0.0070, 0.0540):
                plate(n, f, nut, h, h + 0.0100, 0.0012, METAL, CHROME, seg=1, keep_back=True)
            lathe(n, f, [(0.0081, 0.0060), (0.0081, 0.0640)], 14, METAL, BRUSHED)
    # Fixed casters. Fork as (height above the axle, edge behind, edge in front, distance of its outer face from the wheel's middle).
    fork = [(-0.0095, -0.0050, 0.0050, 0.0186), (-0.0065, -0.0087, 0.0088, 0.0186), (-0.0022, -0.0106, 0.0137, 0.0188), (0.0030, -0.0108, 0.0179, 0.0208),
            (0.0080, -0.0100, 0.0218, 0.0233), (0.0130, -0.0078, 0.0258, 0.0248), (0.0184, -0.0048, 0.0300, 0.0252)]
    tyre = [(0.0095, 0.0150), (0.0106, 0.0088), (0.0286, 0.0088), (0.0302, 0.0122), (0.0347, 0.0118), (0.0374, 0.0080)]
    for x in (-0.8388, -0.0360, 0.1912, 0.8390):
        for z in (-0.2607, 0.0945):
            f = Frame((x, 0.0457, z), (0, 0, 1), (0, 1, 0), (1, 0, 0))
            lathe(n, f, [(r, -h) for r, h in tyre] + [(r, h) for r, h in tyre[::-1]], 16, (0.10, 0.10, 0.10), RUBBER)
            for s in (-1, 1):
                for a in (45, 135, 225, 315):
                    u, v = 0.0205 * math.cos(math.radians(a)), 0.0205 * math.sin(math.radians(a))
                    patch(n, [tuple(f((c[0], c[1], s * 0.0090))) for c in circle(0.0054, 8, u, v)], [tuple(range(8))], lambda c: s * f.m[2], (0.03, 0.03, 0.03), RUBBER)
                verts = [(e, y, s * (h - d)) for y, e0, e1, h in fork for e, d in ((e0, 0), (e1, 0), (e1, 0.0020), (e0, 0.0020))]
                faces = [(4 * i + j, 4 * i + (j + 1) % 4, 4 * i + 4 + (j + 1) % 4, 4 * i + 4 + j) for i in range(len(fork) - 1) for j in range(4)]
                emit(n, f, verts, faces + [(0, 1, 2, 3), tuple(range(len(verts) - 4, len(verts)))], METAL, SATIN)
                side = Frame(f.o, f.m[0], f.m[1], s * f.m[2])
                head = 0.0262 if s < 0 else 0.0228
                plate(n, side, circle(0.0082, 6), 0.0170, head, 0.0010, METAL, CHROME, seg=1)
                if s < 0:
                    lathe(n, side, [(0.0042, 0.0250), (0.0042, 0.0285), (0.0036, 0.0290), (0.0004, 0.0290)], 8, METAL, CHROME)


def build_top():
    n = "Cap"
    f = CANOPY_FACE
    z_of = lambda y: f.o[2] + (y - f.o[1]) / 0.6442 * 0.7649 if y else 0
    at = lambda y: (y - f.o[1]) / 0.6442
    # Lit tray: flat face, thin lip in front, rolled upper sheet.
    half = 0.9252
    outline = smooth_closed([(-half, 0.0010), (half, 0.0010), (half, CANOPY_LENGTH), (-half, CANOPY_LENGTH)], [0.002, 0.002, 0.1010, 0.1010], 12)
    # Both sides carry the same heights, so the flat faces are plain strips from side to side.
    right = outline[outline[:, 0] > 0]
    right = right[np.argsort(right[:, 1], kind="stable")]
    long_edge = int(np.argmax(np.diff(right[:, 1])))
    extra = np.linspace(right[long_edge, 1], right[long_edge + 1, 1], 8)[1:-1]
    right = np.vstack([right[:long_edge + 1], np.c_[np.full(6, half), extra], right[long_edge + 1:]])
    outline = np.vstack([right, right[::-1] * (-1, 1)])
    lip = [(outline, -0.0018), (offset(outline, 0.0002), 0.0004), (offset(outline, -0.0008), 0.0026), (offset(outline, -0.0024), 0.0030)]
    b = 0.0230
    top = lambda q: np.array([canopy_top(v) for v in q[:, 1]])
    wall = offset(outline, -0.0016)
    loops = lip + [(wall, 0.0036)]
    thin = top(wall)
    for i, r in rounding(b, 7):
        q = offset(wall, -i)
        h = np.minimum(top(q), top(wall) + 0.0)
        # The roll begins as far below the upper sheet as it is wide, but never under the lip.
        loops.append((q, np.maximum(h - b + r, 0.0036 + 0.004 * r / b)))
    verts, faces = stack(loops)
    k = len(outline)
    start = len(verts) - k
    for base in (0, start):
        faces += [(base + i, base + i + 1, base + k - 2 - i, base + k - 1 - i) for i in range(k // 2 - 1)]
    mirrored = Frame(f.o, f.m[0], f.m[1], -f.m[2])     # the tray lies above its lit face
    emit(n, mirrored, verts, faces, MILK, CANOPY)
    # Rear fold of the same sheet.
    rear = [(y, z) for z, y in CANOPY_REAR]
    loft_x(n, smooth_closed(rear, [0.001, 0.002] + [0] * 6 + [0.006, 0, 0], 2), -0.9232, 0.9232, 0.0200, 0.0200, MILK, CANOPY, 5,
           inset_profile=lambda d: smooth_closed([(max(min(y - (d if i < 9 else 0), 9), 1.954), z + (d if i in (8, 9) else 0)) for i, (y, z) in enumerate(rear)], [0.001, 0.002] + [0] * 6 + [0.006, 0, 0], 2))
    # Screwed strip along the kink.
    ridge = [(2.0852, -0.0560), (2.0915, -0.0450), (2.1085, -0.0588), (2.1096, -0.0630), (2.1085, -0.0663), (2.0990, -0.0795)]
    loft_x(n, smooth_closed(ridge, [0, 0.001, 0.003, 0, 0.003, 0], 2), -0.8150, 0.8150, 0.0020, 0.0020, DARK, POWDER, 2)
    strip = side_frame(2.1085, -0.0663, 2.0990, -0.0795)
    strip = Frame(strip.o, strip.m[0], strip.m[1], strip.m[2] if strip.m[2][1] > 0 else -strip.m[2])
    for x in (-0.7600, -0.4560, -0.1520, 0.1520, 0.4560, 0.7600):
        lathe(n, strip.at(x, 0), [(0.0068, -0.001), (0.0066, 0.0010), (0.0046, 0.0024), (0.0008, 0.0030)], 14, METAL, CHROME)

    # Black speaker panel under the tray, with raised rims at its ends and top.
    front = mirrored = Frame(f.o + 0.0018 * f.m[2], f.m[0], f.m[1], f.m[2])
    # The panel leans, so a face that stands h in front of it is seen lower than its foot.
    up = lambda y, h: at(y + 0.7649 * (h + 0.0018))
    plate(n, front, np.array([(-0.9200, at(1.9530)), (0.9200, at(1.9530)), (0.9200, up(1.9588, 0.0010)), (-0.9200, up(1.9588, 0.0010))]), -0.001, 0.0010, 0.0005, BLACK, POWDER, seg=1)
    plate(n, front, np.array([(-0.8400, at(1.9532)), (0.8400, at(1.9532)), (0.8400, up(1.9654, 0.0024)), (-0.8400, up(1.9654, 0.0024))]), -0.001, 0.0024, 0.0005, BLACK, POWDER, seg=1)
    for x in (-0.8315, 0.8315):
        for y, h in ((1.9592, 0.0024), (1.9738, 0.0035)):
            lathe(n, front.at(x, up(y, h), h), [(0.0033, -0.0005), (0.0031, 0.0008), (0.0008, 0.0015)], 12, METAL, CHROME)

    def arch(x0, x1, rx, ry, h, d=0.0):
        """Flat at the bottom, elliptic at both ends, cut off by the upper rim."""
        rx, ry, top = rx + d, ry + d, 2.0392 + min(d, 0.0)
        a = np.linspace(-math.pi / 2, math.asin((top - 2.0180) / ry), 13)
        right = [(x1 + d - rx + rx * math.cos(q), up(2.0180 + ry * math.sin(q), h)) for q in a]
        return np.array(right + [(x0 + x1 - x, v) for x, v in right[::-1]])

    # One shallow recess on each side for two speakers.
    recesses = [(s, arch(*sorted((s * 0.2650, s * 0.7640)), 0.0575, 0.0485, 0.0035)) for s in (-1, 1)]
    face = smooth_closed([(-0.8400, up(1.9656, 0.0035)), (0.8400, up(1.9656, 0.0035)), (0.8400, up(2.0075, 0.0035)), (0.7885, up(2.0410, 0.0035)),
                          (-0.7885, up(2.0410, 0.0035)), (-0.8400, up(2.0075, 0.0035))], 0.0015, 2)
    plate(n, front, face, -0.001, 0.0035, 0.0008, BLACK, GLOSS_BLACK, holes=[g[1] for g in recesses], seg=2, hole_bevel=0.0008)
    for s, outer in recesses:
        x0, x1 = sorted((s * 0.2650, s * 0.7640))
        v, q = stack([(offset(outer, 0.0010), 0.0026), (arch(x0, x1, 0.0575, 0.0485, 0.0010, -0.0060), 0.0008)])
        patch(n, [tuple(front(c)) for c in v], q, lambda c: front.m[2], BLACK, GLOSS_BLACK)
        plate(n, front, arch(x0, x1, 0.0575, 0.0485, 0.0008, -0.0055), -0.0015, 0.0008, 0.0001, BLACK, GLOSS_BLACK, seg=1)
        for x in (s * 0.3502, s * 0.6788):
            plate(n, front, arch(x - 0.0742, x + 0.0742, 0.0430, 0.0395, 0.0014), 0.0, 0.0014, 0.0004, BLACK, POWDER, seg=1)
            plate(n, front, arch(x - 0.0720, x + 0.0720, 0.0408, 0.0373, 0.0016), 0.0005, 0.0016, 0.0001, BLACK, GRILLE, seg=1)
    rim = lambda y: up(y, 0.0048)
    rim_in = [(-0.8395, at(1.9583)), (-0.8395, rim(2.0062)), (-0.7868, rim(2.0387)), (0.7868, rim(2.0387)), (0.8395, rim(2.0062)), (0.8395, at(1.9583))]
    rim_out = [(0.8518, at(1.9583)), (0.8518, rim(2.0110)), (0.7955, rim(2.0472)), (-0.7955, rim(2.0472)), (-0.8518, rim(2.0110)), (-0.8518, at(1.9583))]
    plate(n, front, np.array(rim_in + rim_out), -0.001, 0.0048, 0.0010, BLACK, POWDER, seg=2)
    # Flat flange at the bottom of the box, down to the monitor covers.
    plate(n, Frame((0, 1.9520, 0), (1, 0, 0), (0, 0, -1), (0, 1, 0)), rrect(0, 0.1430, 1.8490, 0.0610, 0.001, 1), -0.0012, 0.0010, 0.0004, BLACK, POWDER, seg=1, keep_back=True)
    loft_x(n, np.array([(1.9510, -0.1330), (1.9510, -0.3330), (1.8400, -0.3330), (1.8400, -0.2000)]), -0.9232, 0.9232, 0, 0, BLACK, POWDER, 1)
    build_arms("HF top")
    build_lamps("HF")


ARM_AXIS = np.array((-0.3420, 0.9397))     # (z, y): the arms lean back


def build_arms(n):
    for s in (-1, 1):
        a, b = ARM_AXIS
        # u outward, v up along the arm, h across the band.
        f = Frame((0, LAMP_Y, LAMP_Z), (s, 0, 0), (0, b, a), (0, -a, b))
        reach, tip = 0.9965, 0.8226
        turn = np.linspace(0, math.pi / 2, 15)
        outer = [(0.8970 + 0.0995 * math.cos(t), 0.2790 + 0.1050 * math.sin(t) ** 1.04) for t in turn]
        inner = [(0.8979 + 0.0710 * math.cos(t), 0.2780 + 0.0780 * math.sin(t) ** 1.15) for t in turn[::-1]]
        outline = np.array([(reach, 0.0850)] + outer + [(tip, 0.3867), (tip, 0.3685), (tip + 0.0184, 0.3590)] + inner + [(0.9689, 0.0850)])
        plate(n, f, outline, -0.0472, 0.0468, 0.0055, DARK, POWDER, seg=3, keep_back=True)
        # The band widens evenly from the foot of the bend to its tip.
        verts = buckets[n][-1][0]
        rel = (verts - f.o) @ np.linalg.inv(f.m)
        bend = np.where(rel[:, 0] > 0.8970, 0.63 * np.clip(np.arctan2(rel[:, 1] - 0.2790, np.maximum(rel[:, 0] - 0.8970, 1e-9)) / (math.pi / 2), 0, 1), 0.63 + 0.37 * (0.8970 - rel[:, 0]) / 0.0744)
        verts += np.outer(np.where(rel[:, 2] > 0, 0.0058, -0.0042) * bend, f.m[2])
        # Ledge between the side wall and the arm, with the bolt that holds the arm.
        ledge = [(0.9372, 0.1500), (0.9690, 0.1500), (0.9690, 0.1760), (0.9670, 0.1690), (0.9620, 0.1645), (0.9560, 0.1635), (0.9372, 0.1630)]
        plate(n, f, np.array(ledge), -0.0410, 0.0420, 0.0010, DARK, POWDER, seg=1, keep_back=True)
        lathe(n, Frame(f((0.9570, 0.1632, 0.0075)), f.m[2], f.m[0], f.m[1]), [(0.0062, -0.001), (0.0060, 0.0016), (0.0034, 0.0030), (0.0004, 0.0032)], 10, METAL, CHROME)
        # Clamp pocket at the foot of the arm, with a slot that the screw sits in.
        g = Frame(f((reach, 0.1262, 0.0)), f.m[2], f.m[1], f.m[0])
        pocket = [(-0.0160, 0.0265), (-0.0240, 0.0035), (-0.0200, -0.0070), (-0.0120, -0.0165), (0.0, -0.0195), (0.0120, -0.0165), (0.0195, -0.0105), (0.0262, -0.0050), (0.0262, 0.0035), (0.0180, 0.0265)]
        plate(n, g, smooth_closed(pocket, [0.003, 0.004, 0.006, 0.012, 0.012, 0.012, 0.006, 0.004, 0.004, 0.003], 2), -0.0005, 0.0006, 0.0003, BLACK, RUBBER, seg=1)
        slot = np.vstack([[(0.0102, 0.0262)], np.c_[0.0102 * np.cos(t := np.linspace(0, -math.pi, 11)), 0.0102 * np.sin(t)], [(-0.0102, 0.0262)]])
        plate(n, g, slot, 0.0004, 0.0012, 0.0003, DARK, POWDER, seg=1)
        lathe(n, g.at(0, 0, 0.0012), [(0.0070, -0.0004), (0.0068, 0.0012), (0.0046, 0.0022), (0.0025, 0.0022), (0.0022, 0.0012), (0.0004, 0.0012)], 16, METAL, CHROME)


def build_lamps(n):
    # Stepped cover: coloured bands, the arm's black ring, then a shallow white dome held by three clamps.
    for s in (-1, 1):
        f = Frame((0, LAMP_Y, LAMP_Z), (0, 0, -s), (0, 1, 0), (s, 0, 0))
        lathe(n, f, [(0.1500, 0.9372), (0.1575, 0.9372), (0.1580, 0.9380), (0.1562, 0.9685), (0.1540, 0.9716), (0.1356, 0.9897), (0.1340, 0.9907), (0.1318, 0.9908), (0.1300, 0.9908)], 64, RED, LAMP, sunk=True)
        lathe(n, f, [(0.1319, 0.9880), (0.1319, 0.9914), (0.1311, 0.9922), (0.1235, 0.9922), (0.1220, 0.9918)], 56, ORANGE, LAMP, sunk=True)
        lathe(n, f, [(0.1236, 0.9880), (0.1230, 0.9908), (0.1220, 0.9914), (0.1125, 0.9914), (0.1115, 0.9908)], 56, YELLOW, LAMP, sunk=True)
        lathe(n, f, [(0.1117, 0.9880), (0.1117, 0.9918), (0.1108, 0.9925), (0.1035, 0.9925), (0.1027, 0.9918), (0.0970, 0.9908)], 56, BLACK, GLOSS_BLACK, sunk=True)
        dome = [(0.0980, 0.9890), (0.0977, 0.9962), (0.0955, 0.9973)] + [(r, 1.0105 - 0.0139 * (r / 0.0985) ** 1.8) for r in (0.0793, 0.0550, 0.0300, 0.0004)]
        lathe(n, f, dome, 56, WHITE, LAMP, sunk=True)
        for z, y in ((-0.1630, 1.7170), (-0.2742, 1.8102), (-0.1375, 1.8603)):
            u, v = -s * (z - LAMP_Z), y - LAMP_Y
            r = math.hypot(u, v)
            c = Frame(f((u, v, 0)), (f.m[0] * u + f.m[1] * v) / r, (f.m[1] * u - f.m[0] * v) / r, f.m[2])
            # The clamps lean outwards with the dome.
            lean = 0.185
            c = Frame(c.at(0, 0, 1.0022).o, math.cos(lean) * c.m[0] - math.sin(lean) * c.m[2], c.m[1], math.cos(lean) * c.m[2] + math.sin(lean) * c.m[0])
            shape = lambda w: np.vstack([[(0.0183, w + 0.0024), (0.0135, w + 0.0002)], np.c_[-w * np.sin(t := np.linspace(0, math.pi, 13)), w * np.cos(t)], [(0.0135, -w - 0.0002), (0.0183, -w - 0.0024)]])
            plate(n, c, shape(0.0195), -0.0090, 0.0, 0.0008, BLACK, GLOSS_BLACK, seg=3, holes=[offset(shape(0.0145), 0.0)[:]], hole_bevel=0.0010)
            plate(n, c, shape(0.0147), -0.0080, -0.0010, 0.0002, BLACK, POWDER, seg=1)
            lathe(n, c.at(0, 0, -0.0010), [(0.0048, -0.001), (0.0046, 0.0012), (0.0030, 0.0024), (0.0006, 0.0028)], 14, METAL, CHROME)


MAT_FRONT, MAT_BACK = 0.9641, 0.1680


def build_floor():
    depth = MAT_FRONT - MAT_BACK
    n, f = "GroundPlate", Frame((0, 0, (MAT_FRONT + MAT_BACK) / 2), (1, 0, 0), (0, 0, -1), (0, 1, 0))
    shape = lambda d: smooth_closed([(-0.9526 + d, depth / 2 - d), (0.9526 - d, depth / 2 - d), (0.9526 - d, -depth / 2 + d), (-0.9526 + d, -depth / 2 + d)],
                                    [0.004, 0.004, 0.038 - d, 0.038 - d], 9)
    plate(n, f, shape(0), 0.0, 0.0020, 0.0010, BLACK, RUBBER, seg=2)
    plate(n, f, shape(0.0040), 0.0012, 0.0022, 0.0002, RED, MAT_CLOTH, seg=1)


MAT_CLOTH = SATIN


# --- Collision -------------------------------------------------------------------------------------

def build_solid():
    """Low-poly surfaces the player's hands stop at. Returns triangles in cabinet space."""
    tris = []

    def add(verts, faces, frame=WORLD):
        v = [frame(p) for p in verts]
        for q in faces:
            for k in range(1, len(q) - 1):
                tris.append((v[q[0]], v[q[k]], v[q[k + 1]]))

    def fill(rings, h, frame):
        flat = [(c[0], c[1], h) for r in rings for c in r]
        add(flat, tessellate_polygon([[Vector((c[0], c[1], 0)) for c in r] for r in rings]), frame)

    for p, f in FACE.items():
        cx = f.o[0]
        for verts, faces, _ in shell_surface(False)[0]:
            add(np.array(verts) + (cx, 0, 0), faces)
        cover = np.array([(-0.4103, face_v(1.9418)), (0.41, face_v(1.9418)), (0.41, face_v(1.69)), (0.31, face_v(1.662)), (-0.31, face_v(1.662)), (-0.41, face_v(1.69))])
        fill([cover], PLATE_H, f)
        add([(cx - 0.0282, 0.936, 0.294), (cx + 0.0282, 0.936, 0.294), (cx + 0.0282, 0.8935, 0.3078), (cx - 0.0282, 0.8935, 0.3078), (cx + 0.0282, 0.866, 0.292), (cx - 0.0282, 0.866, 0.292)],
            [(0, 1, 2, 3), (3, 2, 4, 5)])
        # Glass a little behind the picture: a resting hand then reaches into the touch sensors.
        glass = circle(0.2622, 40)
        fill([glass], DISPLAY_H - GLASS_RECESS, f)
        for k in range(8):
            a0 = 45 * k
            for lo, hi, height in ((a0 - 14.6, a0 + 14.6, spacer_top), (a0 + 14.6, a0 + 30.4, lambda r: button_top(min(max(r, 0.274), 0.344), 0) - BUTTON_TRAVEL)):
                grid = [[(r * math.sin(math.radians(a)), -r * math.cos(math.radians(a)), height(r)) for r in (0.2622, 0.2876, 0.3575)]
                        for a in np.linspace(lo, hi, 4)]
                v = [c for row in grid for c in row]
                add(v, [(3 * i + j, 3 * i + j + 1, 3 * i + j + 4, 3 * i + j + 3) for i in range(3) for j in range(2)], f)
                rim = [(c[0], c[1], h) for row in grid for c in (row[0],) for h in (c[2], DISPLAY_H - GLASS_RECESS)]
                add(rim, [(2 * i, 2 * i + 1, 2 * i + 3, 2 * i + 2) for i in range(3)], f)
                for row in (grid[0], grid[-1]):
                    low = [(c[0], c[1], -0.034) for c in row]
                    add(row + low, [(0, 1, 4, 3), (1, 2, 5, 4)], f)
    add(*loft_x(None, np.array(COLUMN_PROFILE), -0.0776, 0.0776, 0, 0, None, None, 1))
    add(*loft_x(None, np.array(BASE_PROFILE), -0.9534, 0.9534, 0, 0, None, None, 1))
    wall = side_panel()[[0, 1, 5, 9, 13, 17, 21, 27, 28, 29, 32, 35, 37]]
    inner = wall.copy()
    inner[inner[:, 0] < REAR_Z, 0] = REAR_Z - 0.0014
    for x0, x1, outline in ((-0.9527, -0.9372, wall), (-0.9372, 0.9372, inner), (0.9372, 0.9527, wall)):
        add(*loft_x(None, outline[:, ::-1], x0, x1, 0, 0, None, None, 1))
    add(*loft_x(None, np.array([(1.9530, -0.1160), (2.1741, 0.1465), (2.1910, 0.1301), (2.1980, 0.1080), (2.0834, -0.0546), (2.1600, -0.1880), (2.1112, -0.3340), (1.9530, -0.3340)]),
                -0.9252, 0.9252, 0, 0, None, None, 1))
    for s in (-1, 1):
        f = Frame((0, LAMP_Y, LAMP_Z), (0, 0, -s), (0, 1, 0), (s, 0, 0))
        v, q = stack([(circle(0.158, 16), 0.937), (circle(0.156, 16), 0.966), (circle(0.131, 16), 0.992), (circle(0.06, 16), 1.007)])
        add(v, q + [tuple(range(48, 64))], f)
    t = np.array(tris)
    area = np.linalg.norm(np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]), axis=1)
    return t[area > 1e-8]


GLASS_RECESS = 0.005
BUTTON_TRAVEL = 0.020


# --- Textures --------------------------------------------------------------------------------------

def noise(n, low, high, seed, stretch=(1, 1)):
    """Tiling noise with wavelengths between n/high and n/low pixels, normalised to unit deviation."""
    rng = np.random.default_rng(seed)
    fy, fx = np.meshgrid(np.fft.fftfreq(n) * n * stretch[1], np.fft.fftfreq(n) * n * stretch[0], indexing="ij")
    k = np.hypot(fx, fy)
    band = np.exp(-((np.log(np.maximum(k, 0.3)) - math.log(math.sqrt(low * high))) / (0.5 * math.log(high / low) + 0.05)) ** 2)
    out = np.fft.ifft2(np.fft.fft2(rng.standard_normal((n, n))) * band).real
    out -= out.mean()
    return out / out.std()


def write_detail():
    n = 1024
    y, x = np.mgrid[0:n, 0:n] / n
    layers = []

    def layer(height, strength, rough, tone):
        gx = (np.roll(height, -1, 1) - np.roll(height, 1, 1)) * strength
        gy = (np.roll(height, -1, 0) - np.roll(height, 1, 0)) * strength
        l = np.sqrt(gx ** 2 + gy ** 2 + 1)
        layers.append(np.clip(np.dstack([0.5 - 0.5 * gx / l, 0.5 + 0.5 * gy / l, rough, tone]), 0, 1))

    def scratches(count, seed):
        rng = np.random.default_rng(seed)
        out = np.zeros((n, n))
        for _ in range(count):
            px0, py0, a, length = rng.uniform(0, n), rng.uniform(0, n), rng.uniform(0, math.pi), rng.uniform(30, 220)
            t = np.arange(0, length, 0.5)
            bend = rng.uniform(-0.0012, 0.0012)
            xs = (px0 + t * np.cos(a + bend * t)).astype(int) % n
            ys = (py0 + t * np.sin(a + bend * t)).astype(int) % n
            out[ys, xs] = np.maximum(out[ys, xs], rng.uniform(0.25, 1) * np.sin(np.pi * t / length))
        return out

    smudge = noise(n, 1.5, 9, 1)
    grain = noise(n, 90, 260, 2)
    fine = scratches(130, 3)
    layer(grain * 0.16 + noise(n, 14, 50, 4) * 0.12 - fine * 0.7, 0.35, 0.5 + 0.022 * smudge + 0.03 * grain + 0.10 * fine, 0.97 - 0.02 * fine + 0.008 * smudge)
    streak = noise(n, 60, 400, 5, (0.02, 1)) * 0.7 + noise(n, 8, 60, 6, (0.02, 1)) * 0.5
    layer(streak * 0.5 - fine, 0.22, 0.5 + 0.07 * streak + 0.05 * smudge, 0.90 + 0.05 * streak)
    # Tread: raised lozenges in alternating directions, eight per tile.
    c = 8
    u, v = x * c, y * c
    cell = (np.floor(u) + np.floor(v)) % 2
    du, dv = u % 1 - 0.5, v % 1 - 0.5
    a = np.where(cell == 0, (du + dv), (du - dv)) * 0.7071
    b = np.where(cell == 0, (du - dv), (du + dv)) * 0.7071
    d = 1 - np.sqrt((a / 0.43) ** 2 + (b / 0.125) ** 2)
    lozenge = np.clip(d * 3.0, 0, 1)
    lozenge = lozenge * lozenge * (3 - 2 * lozenge)
    layer(lozenge * 9 + noise(n, 60, 250, 7) * 0.25, 0.30, 0.56 - 0.14 * lozenge + 0.05 * smudge, 0.80 + 0.17 * lozenge + 0.022 * smudge)
    # Punched sheet: staggered round holes, eight columns per tile.
    row = np.floor(v)
    hu, hv = (u + 0.5 * (row % 2)) % 1 - 0.5, v % 1 - 0.5
    hole = np.clip((0.33 - np.hypot(hu, hv)) * 14 + 0.5, 0, 1)
    layer(-hole * 5 + grain * 0.1, 0.35, 0.5 + 0.4 * hole + 0.03 * smudge, 1 - 0.96 * hole)
    top, bottom = np.hstack(layers[:2]), np.hstack(layers[2:])
    save_png(np.vstack([top, bottom]), os.path.join(MODEL, "WasherCab_Detail.png"))


def save_png(pixels, path):
    h, w = pixels.shape[:2]
    img = bpy.data.images.new("out", w, h, alpha=True, float_buffer=False)
    img.alpha_mode = "CHANNEL_PACKED"
    img.colorspace_settings.name = "Non-Color"
    img.pixels.foreach_set(np.flipud(np.clip(pixels, 0, 1)).astype(np.float32).ravel())
    img.filepath_raw, img.file_format = path, "PNG"
    img.save()
    bpy.data.images.remove(img)


# --- Assembly --------------------------------------------------------------------------------------

def to_blender(v):
    v = np.asarray(v)
    return np.c_[v[:, 0], -v[:, 2], v[:, 1]]


def make_object(names, label):
    verts, faces, cols, uvs, owner = [], [], [], [], []
    base = 0
    for k, name in enumerate(names):
        for v, fs, colour, mid, uv in buckets[name]:
            verts.append(v)
            # The low bits tell the shader which player's side light a lamp belongs to.
            code = mid * 16 + (8 if name != "HF" or mid != LAMP else 12 if np.mean(np.asarray(v)[:, 0]) > 0 else 4)
            for q, c in zip(fs, uv):
                faces.append([i + base for i in q])
                cols.append((*colour, code / 255))
                uvs.extend(c)
                owner.append(k)
            base += len(v)
    me = bpy.data.meshes.new(label)
    me.from_pydata(to_blender(np.vstack(verts)).tolist(), [], faces)
    me.uv_layers.new(name="Detail").data.foreach_set("uv", np.array(uvs, np.float32).ravel())
    counts = [len(q) for q in faces]
    attr = me.color_attributes.new("Surface", "FLOAT_COLOR", "CORNER")
    attr.data.foreach_set("color", np.repeat(np.array(cols, np.float32), counts, axis=0).ravel())
    me.attributes.new("node", "INT", "FACE").data.foreach_set("value", owner)
    ob = bpy.data.objects.new(label, me)
    bpy.context.collection.objects.link(ob)
    bpy.context.view_layer.objects.active = ob
    bpy.ops.object.select_all(action="DESELECT")
    ob.select_set(True)
    bpy.ops.object.shade_smooth()
    me.set_sharp_from_angle(angle=math.radians(42))
    weighted = ob.modifiers.new("normals", "WEIGHTED_NORMAL")
    weighted.keep_sharp = True
    weighted.weight = 60
    ob.modifiers.new("triangles", "TRIANGULATE").keep_custom_normals = True
    for m in list(ob.modifiers):
        bpy.ops.object.modifier_apply(modifier=m.name)
    return ob


def unroll_rings(ob, names):
    """Gives the round parts next to the light ring straight strips in the baked map.

    Automatic unwrapping cuts them into pieces, and the light changes so fast there that every cut shows.
    """
    rows, pad, size = (32, 40), 8, 2048
    band = 2 * (sum(rows) + 2 * pad) / size
    me = ob.data
    nl = len(me.loops)
    uv = _get(me.uv_layers["Baked"].data, "uv", nl, 2, np.float32)
    uv[:, 1] *= 1 - band - pad / size
    co = np.empty(len(me.vertices) * 3, np.float32)
    me.vertices.foreach_get("co", co)
    co = co.reshape(-1, 3)
    world = np.c_[co[:, 0], co[:, 2], -co[:, 1]]
    owner = np.empty(len(me.polygons), np.int32)
    me.attributes["node"].data.foreach_get("value", owner)
    ids = np.floor(_get(me.color_attributes["Surface"].data, "color", nl, 4, np.float32)[:, 3] * 255 / 16)
    top = 1 - band
    for p in (1, 2):
        rel = (world - FACE[p].o) @ np.linalg.inv(FACE[p].m)
        radius, h = np.hypot(rel[:, 0], rel[:, 1]), rel[:, 2]
        turn = np.arctan2(rel[:, 0], rel[:, 1]) / (2 * math.pi) % 1.0
        lip = (RING_HOLE - radius + FACE_H - h) / 0.0560
        # The ledge's part under the covers is squeezed in after their walls, or its darkness would land on them.
        trim = (np.maximum(radius - COVER_R1, 0) + spacer_top(0.33) - h) / 0.0290
        for node, mid, r0, r1, along, row in ((f"Body P{p}", SHELL, 0.3573, RING_HOLE + 1e-4, lip, rows[0]),
                                              (f"Ring P{p}", SMOKE, 0.3420, 0.3536, trim, rows[1])):
            for face in np.nonzero(owner == names.index(node))[0]:
                poly = me.polygons[face]
                loops = np.array(poly.loop_indices)
                vs = np.array(poly.vertices)
                inside = radius[vs].min() > r0 and radius[vs].max() < r1 and h[vs].min() > -0.037 and np.hypot(rel[vs, 0], np.minimum(rel[vs, 1], 0)).max() < 0.4
                # The ledge's hidden wall behind a button would land on the ledge itself.
                hidden = mid == SMOKE and radius[vs].max() < 0.3490 and h[vs].min() < STRIP_H - 0.0005
                if ids[loops[0]] != mid or not inside or hidden:
                    continue
                t = turn[vs]
                if t.max() - t.min() > 0.5:
                    t = np.where(t < 0.5, t + 1, t)
                uv[loops, 0] = 0.004 + 0.992 * t
                uv[loops, 1] = top + (pad / 2 + np.clip(along[vs], 0, 1) * row) / size
            top += (row + pad) / size
    me.uv_layers["Baked"].data.foreach_set("uv", uv.ravel())


def bake(ob, occluders):
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.use_denoising = False
    try:
        prefs = bpy.context.preferences.addons["cycles"].preferences
        for kind in ("OPTIX", "CUDA"):
            prefs.compute_device_type = kind
            prefs.get_devices()
            if any(d.type == kind for d in prefs.devices):
                for d in prefs.devices:
                    d.use = d.type == kind
                scene.cycles.device = "GPU"
                break
    except Exception as e:
        print("GPU bake not available:", e)
    world = bpy.data.worlds.new("bake")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs[0].default_value = (0, 0, 0, 1)
    scene.world = world
    bpy.ops.mesh.primitive_plane_add(size=6)
    occluders.append(bpy.context.object)

    mat = bpy.data.materials.new("bake")
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    col = nt.nodes.new("ShaderNodeAttribute")
    col.attribute_name = "Surface"
    rebuild = nt.nodes.new("ShaderNodeMath")     # alpha * 255 / 16 -> id
    rebuild.operation = "MULTIPLY"
    rebuild.inputs[1].default_value = 255 / 16
    nt.links.new(col.outputs["Alpha"], rebuild.inputs[0])
    is_led = nt.nodes.new("ShaderNodeMath")
    is_led.operation = "COMPARE"
    is_led.inputs[1].default_value, is_led.inputs[2].default_value = LED + 0.5, 0.45
    nt.links.new(rebuild.outputs[0], is_led.inputs[0])
    diffuse, glow, mix, out = (nt.nodes.new(t) for t in ("ShaderNodeBsdfDiffuse", "ShaderNodeEmission", "ShaderNodeMixShader", "ShaderNodeOutputMaterial"))
    diffuse.inputs[0].default_value = (0.7, 0.7, 0.7, 1)
    glow.inputs[1].default_value = 6.0
    nt.links.new(col.outputs["Color"], glow.inputs[0])
    nt.links.new(is_led.outputs[0], mix.inputs[0])
    nt.links.new(diffuse.outputs[0], mix.inputs[1])
    nt.links.new(glow.outputs[0], mix.inputs[2])
    nt.links.new(mix.outputs[0], out.inputs[0])
    target = nt.nodes.new("ShaderNodeTexImage")
    nt.nodes.active = target
    ob.data.materials.append(mat)
    plain = bpy.data.materials.new("occluder")
    for o in occluders:
        o.data.materials.append(plain)

    bpy.ops.object.select_all(action="DESELECT")
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    ob.data.uv_layers["Baked"].active = True
    size, result = 2048, {}
    for kind, samples in (("AO", 192), ("DIFFUSE", 512)):
        img = bpy.data.images.new("bake_" + kind, size, size, float_buffer=True)
        img.colorspace_settings.name = "Non-Color"
        target.image = img
        scene.cycles.samples = samples
        world.light_settings.distance = 0.45
        extra = {"pass_filter": {"DIRECT", "INDIRECT"}} if kind == "DIFFUSE" else {}
        bpy.ops.object.bake(type=kind, margin=6, margin_type="EXTEND", use_clear=True, **extra)
        buf = np.empty(size * size * 4, np.float32)
        img.pixels.foreach_get(buf)
        result[kind] = np.flipud(buf.reshape(size, size, 4)[:, :, :3])
        print("baked", kind, "mean", result[kind].mean(), "max", result[kind].max())
    light = result["DIFFUSE"]
    soft = sum(np.roll(light, (a, b), (0, 1)) for a in (-1, 0, 1) for b in (-1, 0, 1)) / 9
    # Square root keeps the faint outer part of the glow free of steps in 8 bit; the shader squares it.
    encoded = np.sqrt(np.clip(soft / 2.0, 0, 1))
    save_png(np.dstack([encoded, result["AO"][:, :, :1]]), os.path.join(MODEL, "WasherCab_Baked.png"))
    for o in occluders[-1:]:
        bpy.data.objects.remove(o)


def export(ob, names, nodes, blobs, index):
    me = ob.data
    me.calc_tangents(uvmap="Detail")
    nl = len(me.loops)
    get = lambda src, key, width, dtype=np.float32: _get(src, key, nl, width, dtype)
    vi = get(me.loops, "vertex_index", 1, np.int32).ravel()
    co = np.empty(len(me.vertices) * 3, np.float32)
    me.vertices.foreach_get("co", co)
    co = co.reshape(-1, 3)[vi]
    nrm, tan, sign = get(me.loops, "normal", 3), get(me.loops, "tangent", 3), get(me.loops, "bitangent_sign", 1)
    uv = get(me.uv_layers["Detail"].data, "uv", 2)
    uv2 = get(me.uv_layers["Baked"].data, "uv", 2) if "Baked" in me.uv_layers else np.zeros_like(uv)
    col = get(me.color_attributes["Surface"].data, "color", 4)
    godot = lambda v: np.c_[v[:, 0], v[:, 2], -v[:, 1]]
    co, nrm, tan = godot(co), godot(nrm), godot(tan)
    if names is BUTTONS:
        nrm = crown_normals(co, nrm)
    else:
        smoke = np.floor(col[:, 3] * 255 / 16) == SMOKE
        nrm = np.where(smoke[:, None], cover_normals(co, nrm), nrm)
    owner = np.empty(len(me.polygons), np.int32)
    me.attributes["node"].data.foreach_get("value", owner)
    owner = np.repeat(owner, 3)
    assert nl == len(owner)
    for k, name in enumerate(names):
        for target in ([name] if name in nodes else [f"{name} P{p}" for p in (1,)]):
            m = np.array(nodes[target]["matrix"])
            inv = np.linalg.inv(m)
            s = owner == k
            v = co[s] @ inv[:3, :3].T + inv[:3, 3]
            n = nrm[s] @ m[:3, :3]
            t = tan[s] @ inv[:3, :3].T
            n /= np.maximum(np.linalg.norm(n, axis=1), 1e-9)[:, None]
            t /= np.maximum(np.linalg.norm(t, axis=1), 1e-9)[:, None]
            second = uv2[s]
            if name in BUTTONS:
                # Metres along object x and z from the axis of the ring. The importer flips the second value back.
                from_axis = (v - inv[:3, :3] @ FACE[1].o - inv[:3, 3]) * np.linalg.norm(m[:3, 0])
                second = np.c_[from_axis[:, 0], 1.0 - from_axis[:, 2]]
            a = np.c_[v, n, t, sign[s], uv[s], second, col[s]].astype(np.float32)
            uniq, idx = np.unique(np.round(a, 5), axis=0, return_inverse=True)
            # Godot front faces are clockwise.
            idx = idx.reshape(-1, 3)[:, [0, 2, 1]].ravel()
            index.append({"node": target, "vertices": len(uniq), "indices": len(idx), "offset": sum(map(len, blobs))})
            blobs += [uniq.astype("<f4").tobytes(), idx.astype("<i4").tobytes()]
            print(f"{target:18s} {len(idx) // 3:6d} triangles {len(uniq):6d} vertices")


def _get(src, key, n, width, dtype):
    buf = np.empty(n * width, dtype)
    src.foreach_get(key, buf)
    return buf.reshape(n, width)


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    with open(os.path.join(SOURCE, "nodes.json"), encoding="utf-8") as fh:
        nodes = json.load(fh)
    for p in (1, 2):
        build_body(p)
        build_controls(p)
    build_side_box()
    build_base()
    build_top()
    build_floor()
    static = list(buckets)
    for k in range(8):
        ring_button(1, k)
    # The second player's buttons share these meshes; their copies only block light in the bake.
    cabinet, lens = make_object(static, "Cabinet"), make_object(BUTTONS, "Buttons")

    bpy.ops.object.select_all(action="DESELECT")
    cabinet.select_set(True)
    bpy.context.view_layer.objects.active = cabinet
    layer = cabinet.data.uv_layers.new(name="Baked")
    layer.active = True
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=0.0009, area_weight=0.0, correct_aspect=True, scale_to_bounds=False)
    bpy.ops.object.mode_set(mode="OBJECT")
    unroll_rings(cabinet, static)

    write_detail()
    if not SKIP_BAKE:
        copy = lens.copy()
        copy.data = lens.data.copy()
        copy.location.x += FACE[2].o[0] - FACE[1].o[0]
        bpy.context.collection.objects.link(copy)
        bake(cabinet, [lens, copy])
        bpy.data.objects.remove(copy)

    blobs, index = [], []
    export(cabinet, static, nodes, blobs, index)
    export(lens, BUTTONS, nodes, blobs, index)
    solid = build_solid()
    # Shape space of the "Solid" body, which sits at the cabinet's origin.
    index.append({"node": "Solid", "vertices": solid.size // 3, "indices": 0, "offset": sum(map(len, blobs))})
    blobs.append(solid.astype("<f4").tobytes())
    # Triangles of both clear plates, x right and y up on the face, origin between the rings' middles.
    outline = [Vector((u, -v, 0)) for u, v in COVER_PLATE[0]]
    plate_points = np.array([outline[i][:] for t in tessellate_polygon([outline]) for i in t], "<f4")
    plate_points = np.vstack([plate_points + (f.o[0], 0, 0) for f in FACE.values()]).astype("<f4")
    index.append({"node": "Top Glass", "vertices": len(plate_points), "indices": 0, "offset": sum(map(len, blobs))})
    blobs.append(plate_points.tobytes())
    print("Solid", len(solid), "triangles; total visual", sum(i["indices"] for i in index) // 3 + sum(i["indices"] for i in index if i["node"] in {b + " P1" for b in BUTTONS}) // 3)
    with open(os.path.join(SOURCE, "meshes.bin"), "wb") as fh:
        fh.write(b"".join(blobs))
    with open(os.path.join(SOURCE, "meshes.json"), "w", encoding="utf-8") as fh:
        json.dump(index, fh, indent=1)
    bpy.ops.outliner.orphans_purge(do_recursive=True)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(SOURCE, "washer_cab_detailed.blend"), compress=True)


main()
