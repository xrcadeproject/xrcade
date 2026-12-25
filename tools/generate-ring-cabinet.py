"""Builds the WACVR cabinet model from its original low-detail version.

Run from the repository root:
  blender -b --factory-startup --python tools/generate-ring-cabinet.py [-- --skip-bake]

Reads  Scenes/Ring/Source/original/ (model) and Models/textures/ (artwork, never changed).
Writes Scenes/Ring/Models/ring_cab.gltf + .bin, the generated textures beside the artwork,
       Scenes/Ring/ring_solid_*.tres (collision) and Scenes/Ring/Source/ring_cab.blend.

Blender space: X right, -Y towards the player, Z up. "Ring space": axis is Y, -Y towards the player.
"""
import json
import math
import os
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector
from mathutils.geometry import delaunay_2d_cdt

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
RING = os.path.join(ROOT, "Scenes", "Ring")
SOURCE = os.path.join(RING, "Source")
MODELS = os.path.join(RING, "Models")
TEXTURES = os.path.join(MODELS, "textures")

# Hand collision lies this far behind the front of the touch cells (metres), so that a hand ball
# resting on it is inside the cell.
SOLID_DEPTH = 0.0020

# Trim sheet strips: name -> (v start, v height). U tiles; one repeat is SHEET_M metres.
SHEET_M = 0.512
STRIPS = {
    "white": (0.0, 0.421875), "black": (0.5, 0.125), "powder": (0.625, 0.125),
    "metal": (0.75, 0.125), "rubber": (0.875, 0.0625), "gloss": (0.9375, 0.0625),
}
# Perforated sheet: the pattern starts at this pixel row and repeats after PERF_ROW millimetres.
PERF_START = 879
PERF_ROW = 32.5
WHITE = (0.70, 0.70, 0.71)
BLACK = (0.022, 0.022, 0.025)
CHARCOAL = (0.045, 0.045, 0.05)
STEEL = (0.78, 0.78, 0.79)
DARK_STEEL = (0.36, 0.36, 0.38)
RUBBER = (0.018, 0.018, 0.018)
GAP = (0.004, 0.004, 0.004)


# ---------------------------------------------------------------- mesh building

class Builder:
    """Collects parts with trim-sheet UVs and a base colour per corner into one mesh."""

    def __init__(self):
        self.bm = bmesh.new()
        self.uv = self.bm.loops.layers.uv.new("UVMap")
        self.col = self.bm.loops.layers.float_color.new("Color")

    def _strip_v(self, strip, offset, span):
        start, height = STRIPS[strip]
        pad = 6 / 2048
        usable = (height - 2 * pad) * SHEET_M
        scale = min(1.0, usable / max(span, 1e-6))
        return start + pad + offset * scale / SHEET_M

    def _paint(self, face, color):
        for loop in face.loops:
            loop[self.col] = (*color, 1.0)

    def lathe(self, profile, matrix, strip, color, segments=24, angles=None, displace=None, closed=True):
        """Revolves (radius, height) points around local Y. The visible side is left of the path
        when radius is drawn right and height up."""
        ts = angles if angles is not None else [i * math.tau / segments for i in range(segments)]
        n = len(ts)
        lengths = [0.0]
        for a, b in zip(profile, profile[1:]):
            lengths.append(lengths[-1] + math.dist(a[:2], b[:2]))
        radius = max(p[0] for p in profile)
        repeats = max(1, round(math.tau * radius / SHEET_M)) if radius > 0.1 else math.tau * radius / SHEET_M
        grid = []
        for i, (r, h) in enumerate(profile):
            row = []
            for t in ts:
                rr, hh = (r, h) if displace is None else displace(i, t, r, h)
                row.append(self.bm.verts.new(matrix @ Vector((rr * math.sin(t), hh, rr * math.cos(t)))))
            grid.append(row)
        faces = []
        for i in range(len(profile) - 1):
            for j in range(n if closed else n - 1):
                k = (j + 1) % n
                quad = [grid[i][j], grid[i][k], grid[i + 1][k], grid[i + 1][j]]
                t0, t1 = ts[j], ts[k] if k else math.tau + ts[0]
                try:
                    face = self.bm.faces.new(quad)
                except ValueError:
                    continue
                us = [t0, t1, t1, t0]
                vs = [lengths[i], lengths[i], lengths[i + 1], lengths[i + 1]]
                for loop, u, v in zip(face.loops, us, vs):
                    loop[self.uv].uv = (u / math.tau * repeats, self._strip_v(strip, v, lengths[-1]))
                self._paint(face, color)
                faces.append(face)
        return faces

    def cap(self, radius, height, matrix, strip, color, segments=24, flip=False):
        vs = [self.bm.verts.new(matrix @ Vector((radius * math.sin(i * math.tau / segments), height,
                                                  radius * math.cos(i * math.tau / segments)))) for i in range(segments)]
        face = self.bm.faces.new(vs if not flip else vs[::-1])
        self.box_uv([face], strip, color)
        return face

    def box_uv(self, faces, strip, color):
        """Planar UVs along the dominant axis of each face, inside one strip."""
        for face in faces:
            face.normal_update()
        verts = [v.co for f in faces for v in f.verts]
        low = [min(c[a] for c in verts) for a in range(3)]
        high = [max(c[a] for c in verts) for a in range(3)]
        for face in faces:
            n = face.normal
            axis = max(range(3), key=lambda a: abs(n[a]))
            ua, va = [(1, 2), (0, 2), (0, 1)][axis]
            if strip != "white" and high[va] - low[va] > high[ua] - low[ua]:
                ua, va = va, ua
            for loop in face.loops:
                c = loop.vert.co
                loop[self.uv].uv = ((c[ua] - low[ua]) / SHEET_M, self._strip_v(strip, c[va] - low[va], high[va] - low[va]))
            self._paint(face, color)

    def prism(self, outline, height, matrix, strip, color, bevel=0.0, segments=2, base=0.0, bottom=False):
        """Extrudes a counter-clockwise XZ outline along +Y (outwards) with a rounded top edge."""
        rings = [(0.0, base)]
        if bevel > 0:
            for s in range(segments + 1):
                a = s / segments * math.pi / 2
                rings.append((bevel * (1 - math.cos(a)), height - bevel + bevel * math.sin(a)))
        else:
            rings.append((0.0, height))
        loops = []
        for inset, y in rings:
            loops.append([self.bm.verts.new(matrix @ Vector((x, y, z))) for x, z in inset_outline(outline, inset)])
        faces = []
        n = len(outline)
        for a, b in zip(loops, loops[1:]):
            for i in range(n):
                j = (i + 1) % n
                faces.append(self.bm.faces.new([a[i], b[i], b[j], a[j]]))
        faces.append(self.bm.faces.new(loops[-1][::-1]))
        if bottom:
            faces.append(self.bm.faces.new(loops[0]))
        self.box_uv(faces, strip, color)
        return faces

    def frame(self, outline, width, height, matrix, strip, color, bevel=0.0008, inner_floor=0.0):
        """A raised frame following an outline; width goes inwards, the inner wall ends at inner_floor."""
        path = [(0.0, 0.0), (0.0, height - bevel), (bevel, height), (width - bevel, height),
                (width, height - bevel), (width, inner_floor)]
        loops = [[self.bm.verts.new(matrix @ Vector((x, y, z))) for x, z in inset_outline(outline, inset)] for inset, y in path]
        faces = []
        n = len(outline)
        for a, b in zip(loops, loops[1:]):
            for i in range(n):
                j = (i + 1) % n
                faces.append(self.bm.faces.new([a[i], b[i], b[j], a[j]]))
        self.box_uv(faces, strip, color)
        return faces

    def ribbon(self, points, normals, width, height, strip, color):
        """A low strip along a polyline lying on a surface: panel gaps and trims."""
        rows = []
        for i, (p, n) in enumerate(zip(points, normals)):
            t = (points[min(i + 1, len(points) - 1)] - points[max(i - 1, 0)]).normalized()
            s = t.cross(n).normalized() * (width / 2)
            rows.append([self.bm.verts.new(p - s - n * 0.001), self.bm.verts.new(p - s * 0.8 + n * height),
                         self.bm.verts.new(p + s * 0.8 + n * height), self.bm.verts.new(p + s - n * 0.001)])
        faces = []
        for a, b in zip(rows, rows[1:]):
            for i in range(3):
                faces.append(self.bm.faces.new([a[i], a[i + 1], b[i + 1], b[i]]))
        self.box_uv(faces, strip, color)
        return faces

    def finish(self, name, material, sharp_deg=40):
        bmesh.ops.dissolve_degenerate(self.bm, dist=1e-6, edges=self.bm.edges)
        for f in self.bm.faces:
            f.smooth = True
        self.bm.normal_update()
        for e in self.bm.edges:
            e.smooth = len(e.link_faces) == 2 and e.calc_face_angle(0) < math.radians(sharp_deg)
        mesh = bpy.data.meshes.new(name)
        self.bm.to_mesh(mesh)
        self.bm.free()
        mesh.materials.append(material)
        obj = bpy.data.objects.new(name, mesh)
        bpy.context.scene.collection.objects.link(obj)
        weighted_normals(obj)
        return obj


def inset_outline(outline, inset):
    if inset == 0:
        return outline
    out = []
    n = len(outline)
    for i in range(n):
        p0, p1, p2 = (Vector(outline[(i + d) % n]) for d in (-1, 0, 1))
        d1, d2 = (p1 - p0).normalized(), (p2 - p1).normalized()
        n1, n2 = Vector((-d1.y, d1.x)), Vector((-d2.y, d2.x))
        m = (n1 + n2)
        m = m / max(m.length_squared / 2, 1e-6)
        out.append(tuple(p1 + m * inset))
    return out


def rounded_rect(w, d, r, steps=4):
    pts = []
    for cx, cz, a0 in ((w / 2 - r, d / 2 - r, 0), (-w / 2 + r, d / 2 - r, 90), (-w / 2 + r, -d / 2 + r, 180), (w / 2 - r, -d / 2 + r, 270)):
        for s in range(steps + 1):
            a = math.radians(a0 + 90 * s / steps)
            pts.append((cx + r * math.cos(a), cz + r * math.sin(a)))
    return pts


def weighted_normals(obj):
    mod = obj.modifiers.new("WeightedNormal", "WEIGHTED_NORMAL")
    mod.keep_sharp = True
    mod.weight = 80
    apply_modifiers(obj)


def apply_modifiers(obj):
    graph = bpy.context.evaluated_depsgraph_get()
    mesh = bpy.data.meshes.new_from_object(obj.evaluated_get(graph), preserve_all_data_layers=True, depsgraph=graph)
    obj.modifiers.clear()
    old = obj.data
    name = old.name
    obj.data = mesh
    bpy.data.meshes.remove(old)
    mesh.name = name


def frame_at(point, normal, up=Vector((0, 0, 1))):
    """Local Y = surface normal (outwards), local Z = up along the surface, local X = left for the viewer."""
    y = normal.normalized()
    z = (up - y * up.dot(y)).normalized()
    x = y.cross(z)
    return Matrix((( x.x, y.x, z.x, point.x), (x.y, y.y, z.y, point.y), (x.z, y.z, z.z, point.z), (0, 0, 0, 1)))


# ---------------------------------------------------------------- textures

def tile_noise(h, w, low, high, seed):
    """Tileable band-passed noise, zero mean, unit deviation. Frequencies in cycles per tile width."""
    rng = np.random.default_rng(seed)
    spectrum = np.fft.fft2(rng.standard_normal((h, w)))
    fy = np.fft.fftfreq(h)[:, None] * w
    fx = np.fft.fftfreq(w)[None, :] * w
    f = np.hypot(fx, fy)
    band = np.exp(-(f / high) ** 2) * (1 - np.exp(-(f / max(low, 1e-3)) ** 2))
    out = np.real(np.fft.ifft2(spectrum * band))
    return ((out - out.mean()) / out.std()).astype(np.float32)


def height_to_normal(height, strength):
    dx = (np.roll(height, -1, 1) - np.roll(height, 1, 1)) * strength
    dy = (np.roll(height, -1, 0) - np.roll(height, 1, 0)) * strength
    n = np.stack([-dx, -dy, np.ones_like(height)], -1)
    return n / np.linalg.norm(n, axis=-1, keepdims=True) * 0.5 + 0.5


def scratches(h, w, count, max_len, seed):
    rng = np.random.default_rng(seed)
    out = np.zeros((h, w), np.float32)
    for _ in range(count):
        length = int(rng.uniform(0.15, 1.0) * max_len)
        a = rng.uniform(0, math.pi)
        t = np.arange(length)
        bend = rng.uniform(-0.0015, 0.0015) * t * t
        x = (rng.uniform(0, w) + t * math.cos(a) - bend * math.sin(a)).astype(int) % w
        y = (rng.uniform(0, h) + t * math.sin(a) + bend * math.cos(a)).astype(int) % h
        out[y, x] = np.maximum(out[y, x], rng.uniform(0.2, 1.0) * np.sin(np.pi * t / max(length, 1)))
    return out


def save_png(name, rgb, folder=TEXTURES):
    h, w = rgb.shape[:2]
    image = bpy.data.images.new(name, w, h, alpha=False)
    image.colorspace_settings.name = "Non-Color"
    px = np.ones((h, w, 4), np.float32)
    px[..., :3] = np.clip(rgb, 0, 1)
    image.pixels.foreach_set(px.ravel())
    image.filepath_raw = os.path.join(folder, name + ".png")
    image.file_format = "PNG"
    image.save()


def load_pixels(path):
    image = bpy.data.images.load(path, check_existing=True)
    image.colorspace_settings.name = "Non-Color"
    px = np.empty(image.size[0] * image.size[1] * 4, np.float32)
    image.pixels.foreach_get(px)
    return px.reshape(image.size[1], image.size[0], 4)


def generate_trim_sheet():
    size = 2048
    normal = np.empty((size, size, 3), np.float32)
    orm = np.ones((size, size, 3), np.float32)
    recipes = {
        # grain low, grain high, grain strength, roughness, smudge, metallic, scratches
        "white": (110, 420, 0.016, 0.30, 0.035, 0.0, 26),
        "black": (300, 700, 0.055, 0.52, 0.04, 0.0, 10),
        "powder": (160, 420, 0.16, 0.62, 0.03, 0.0, 6),
        "metal": (0, 0, 0.03, 0.30, 0.05, 1.0, 14),
        "rubber": (200, 600, 0.20, 0.86, 0.03, 0.0, 0),
        "gloss": (8, 40, 0.002, 0.09, 0.012, 0.0, 3),
    }
    for i, (strip, (low, high, grain, rough, smudge, metal, lines)) in enumerate(recipes.items()):
        v0, vh = STRIPS[strip]
        y0, h = round(v0 * size), round(vh * size)
        if strip == "metal":
            # Brushed along U: noise that hardly changes in that direction.
            line = np.random.default_rng(50).standard_normal((h, size))
            spectrum = np.fft.fft(line, axis=1) * np.exp(-(np.fft.fftfreq(size)[None, :] * size / 14) ** 2)
            height = np.real(np.fft.ifft(spectrum, axis=1)).astype(np.float32)
            height /= height.std()
        else:
            height = tile_noise(h, size, low, high, 10 + i)
        marks = scratches(h, size, lines, 260, 30 + i)
        clouds = tile_noise(h, size, 2, 14, 70 + i)
        normal[y0:y0 + h] = height_to_normal(height - marks * 1.5, grain)
        orm[y0:y0 + h, :, 0] = 1
        orm[y0:y0 + h, :, 1] = np.clip(rough + smudge * clouds + 0.012 * height + 0.14 * marks, 0.04, 1)
        orm[y0:y0 + h, :, 2] = metal
    perforation(normal, orm)
    save_png("ring_parts_normal", normal)
    save_png("ring_parts_orm", orm)
    grain = tile_noise(512, 512, 24, 110, 90) + 0.35 * tile_noise(512, 512, 110, 220, 91)
    save_png("ring_grain_normal", height_to_normal(grain, 0.045))


def perforation(normal, orm):
    """5 mm holes in staggered rows. Red in the ORM sheet darkens the colour: 1 is plain material."""
    size = orm.shape[0]
    pad = 15
    rows = round(PERF_ROW * size / SHEET_M / 1000)
    y, x = np.mgrid[-pad:rows + pad, 0:size].astype(np.float32) * (SHEET_M * 1000 / size)
    pitch_x, pitch_y = SHEET_M * 1000 / 92, 6.5
    distance = np.full(y.shape, 99.0, np.float32)
    for shift in (0, 1):
        dx = (x - shift * pitch_x + pitch_x) % (2 * pitch_x) - pitch_x
        dy = (y - (shift * 0.5 + 0.5) * pitch_y + pitch_y / 2) % pitch_y - pitch_y / 2
        distance = np.minimum(distance, np.hypot(dx, dy))
    solid = np.clip((distance - 2.5) / 0.35 + 0.5, 0, 1)
    block = slice(PERF_START - pad, PERF_START + rows + pad)
    normal[block] = height_to_normal(solid, 0.6)
    orm[block, :, 0] = 0.03 + 0.97 * solid
    orm[block, :, 1] = 0.9 - 0.4 * solid
    orm[block, :, 2] = 0


def rasterize(mesh, matrix, size):
    """World position per texel of the first UV map."""
    pos = np.zeros((size, size, 3), np.float32)
    hit = np.zeros((size, size), bool)
    mesh.calc_loop_triangles()
    uv = mesh.uv_layers[0].data
    for tri in mesh.loop_triangles:
        q = np.array([uv[l].uv[:] for l in tri.loops]) * size
        p = np.array([(matrix @ mesh.vertices[v].co)[:] for v in tri.vertices])
        lo = np.maximum(np.floor(q.min(0)).astype(int) - 1, 0)
        hi = np.minimum(np.ceil(q.max(0)).astype(int) + 1, size - 1)
        a, b = q[1] - q[0], q[2] - q[0]
        det = a[0] * b[1] - a[1] * b[0]
        if abs(det) < 1e-9 or (hi < lo).any():
            continue
        xs, ys = np.meshgrid(np.arange(lo[0], hi[0] + 1), np.arange(lo[1], hi[1] + 1))
        cx, cy = xs + 0.5 - q[0][0], ys + 0.5 - q[0][1]
        s = (cx * b[1] - cy * b[0]) / det
        t = (a[0] * cy - a[1] * cx) / det
        k = (s >= -0.02) & (t >= -0.02) & (s + t <= 1.02)
        pos[ys[k], xs[k]] = p[0] + s[k][:, None] * (p[1] - p[0]) + t[k][:, None] * (p[2] - p[0])
        hit[ys[k], xs[k]] = True
    return pos, hit


def art_box(x0, y0, x1, y1, size=2048):
    """Artwork region, given in 1932 px picture coordinates from the top left."""
    k = size / 1932
    return slice(int(size - y1 * k), int(size - y0 * k)), slice(int(x0 * k), int(x1 * k))


def generate_body_orm(body, ao):
    size = 2048
    art = load_pixels(os.path.join(TEXTURES, "ring_cab_diffuse.png"))[..., :3]
    old = load_pixels(os.path.join(TEXTURES, "ring_cab_metallic_roughness.png"))
    luminance = art.mean(-1)
    # The artwork file holds metallic in RGB and smoothness in alpha, which glTF would misread.
    metal = np.where(old[..., 0] > 0.45, 1.0, 0.0).astype(np.float32)
    rough = np.where(luminance > 0.42, 0.36, 0.56).astype(np.float32)
    rough = np.where(metal > 0, 0.42, rough)
    console = np.zeros((size, size), bool)
    console[art_box(520, 580, 735, 1290)] = True
    rough = np.where(console & (luminance < 0.42), 0.42, rough)
    sheet = np.zeros((size, size), bool)
    sheet[art_box(0, 0, 885, 385)] = True
    rough = np.where(sheet, 0.34, rough)

    pos, hit = rasterize(body.data, body.matrix_world, size)
    z = np.where(hit, pos[..., 2], 1.0)
    clouds = tile_noise(size, size, 3, 24, 101)
    fine = tile_noise(size, size, 60, 400, 102)
    lines = scratches(size, size, 170, 150, 103)
    scuffs = scratches(size, size, 900, 90, 104) * np.clip((0.34 - z) / 0.25, 0, 1)
    rough = rough + np.where(sheet, 0.02, 0.045) * clouds + 0.012 * fine + 0.12 * lines + 0.22 * scuffs
    save_png("ring_cab_orm", np.stack([np.ones_like(rough), np.clip(rough, 0.05, 1), metal], -1))
    # Baked light has its own UV set, because sheets may share artwork.
    small = ao.reshape(size // 2, 2, size // 2, 2).mean((1, 3))
    save_png("ring_cab_ao", np.repeat(small[..., None], 3, -1))


# ---------------------------------------------------------------- baking

def bake_ao(body, painted):
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 48
    scene.cycles.device = "CPU"
    scene.world = scene.world or bpy.data.worlds.new("World")
    scene.world.light_settings.distance = 0.45
    scene.render.bake.margin = 8

    image = bpy.data.images.new("bake", 2048, 2048, float_buffer=True)
    image.colorspace_settings.name = "Non-Color"
    material = body.data.materials[0]
    material.use_nodes = True
    node = material.node_tree.nodes.new("ShaderNodeTexImage")
    node.image = image
    for other in material.node_tree.nodes:
        other.select = False
    node.select = True
    material.node_tree.nodes.active = node
    select_only(body)
    bpy.ops.object.bake(type="AO", target="IMAGE_TEXTURES", use_clear=True)
    px = np.empty(2048 * 2048 * 4, np.float32)
    image.pixels.foreach_get(px)
    ao = px.reshape(2048, 2048, 4)[..., 0]
    material.node_tree.nodes.remove(node)

    for obj, floor in painted:
        mesh = obj.data
        base = np.empty(len(mesh.loops) * 4, np.float32)
        mesh.color_attributes["Color"].data.foreach_get("color", base)
        baked = mesh.color_attributes.new("AO", "FLOAT_COLOR", "CORNER")
        mesh.color_attributes.active_color = baked
        select_only(obj)
        bpy.ops.object.bake(type="AO", target="VERTEX_COLORS")
        mesh = obj.data
        shade = np.empty(len(mesh.loops) * 4, np.float32)
        mesh.color_attributes["AO"].data.foreach_get("color", shade)
        shade = shade.reshape(-1, 4)[:, :1]
        color = base.reshape(-1, 4)
        color[:, :3] *= floor + (1 - floor) * np.clip(shade, 0, 1)
        mesh.color_attributes.remove(mesh.color_attributes["AO"])
        mesh.color_attributes["Color"].data.foreach_set("color", color.ravel())
        mesh.color_attributes.active_color = mesh.color_attributes["Color"]
    return ao


def select_only(obj):
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj


# ---------------------------------------------------------------- the ring

def cone_line(ring_inv, prefix="Light"):
    """Visible surface of the LED or touch cells in ring space: (radius, height) of both ends per row."""
    ends = []
    for first in (1, 31, 61, 91):
        obj = bpy.data.objects[f"{prefix}_{first:03d}"]
        pts = [ring_inv @ obj.matrix_world @ v.co for v in obj.data.vertices]
        rh = sorted({(round(math.hypot(p.x, p.z), 4), round(p.y, 4)) for p in pts})
        # The visible side faces the axis and the player; the cone's slope is 27 to 30 degrees.
        facing = lambda c: -0.875 * c[0] - 0.484 * c[1]
        visible = [c for c in rh if facing(c) > max(map(facing, rh)) - 0.003]
        front, back = max(visible, key=lambda c: c[1]), min(visible, key=lambda c: c[1])
        ends.append((front, back))
    return ends


SEAMS = [k * math.tau / 12 for k in range(12)]

# The ring in the maker's drawing (metres). Height 0 is the front face of the mounting plate, negative is towards the player.
RING_FRAME = Matrix.Translation((0, 0.08686, 1.26232)) @ Matrix.Rotation(math.radians(-15), 4, "X")
CELL_START, CELL_END = Vector((0.2972, -0.0032)), Vector((0.4250, -0.2246))
SCREEN_HEIGHT, SCREEN_WIDTH = 0.0024, 0.604
BEZEL = [(0.4313, -0.2170), (0.4313, -0.2202), (0.4322, -0.2215), (0.4340, -0.2226), (0.4396, -0.2249), (0.4456, -0.2273),
         (0.4505, -0.2292), (0.4522, -0.2300), (0.4536, -0.2303), (0.4572, -0.2292), (0.4612, -0.2278), (0.4650, -0.2262),
         (0.4692, -0.2242), (0.4736, -0.2218), (0.4778, -0.2192), (0.4812, -0.2168), (0.4844, -0.2141), (0.4874, -0.2111),
         (0.4901, -0.2079), (0.4928, -0.2043), (0.4949, -0.2037), (0.4960, -0.2029), (0.4964, -0.2020), (0.4978, -0.1940),
         (0.4988, -0.1859), (0.4996, -0.1778), (0.5002, -0.1672), (0.5005, -0.1593), (0.5003, -0.1584), (0.4994, -0.1581)]
COVER_TOP, COVER_BOTTOM = Vector((0.4999, -0.1561)), Vector((0.4133, 0.0))
SEAM_STEPS = [(0.0, 0.0030), (0.04, 0.0030), (0.05, 0.0010), (0.12, 0.0003), (0.25, 0.0)]  # degrees from the joint, depth
SCREW_ANGLE, SCREW_HEIGHT, RECESS_RADIUS, RECESS_FLOOR = 4.39, -0.1175, 0.0094, 0.4746


def ring_angles(steps):
    side = [d for d, _ in SEAM_STEPS]
    return [s + math.radians(d) for s in SEAMS for d in side + steps + [30 - d for d in side[:0:-1]]]


def seam_displace(profile):
    normals = []
    for i in range(len(profile)):
        a, b = Vector(profile[max(i - 1, 0)]), Vector(profile[min(i + 1, len(profile) - 1)])
        t = (b - a).normalized()
        normals.append((t.y, -t.x))

    def displace(i, t, r, h):
        d = math.degrees(min(abs((t - s + math.pi) % math.tau - math.pi) for s in SEAMS))
        depth = next((depth for angle, depth in SEAM_STEPS if abs(d - angle) < 0.002), 0.0)
        nr, nh = normals[i]
        return r - nr * depth, h - nh * depth
    return displace


def shade_seams(b, faces, frame):
    inv = frame.inverted()
    for face in faces:
        c = inv @ face.calc_center_median()
        t = math.atan2(c.x, c.z)
        if min(abs((t - s + math.pi) % math.tau - math.pi) for s in SEAMS) < math.radians(0.048):
            b._paint(face, GAP)


def fit_ring_frame(corners, guess):
    """Frame and cone line of cells from their front corners: corners[row] = (inner end points, outer end points)."""
    def circle(points):
        p = np.array([(guess.inverted() @ q)[:] for q in points])
        plane = np.linalg.lstsq(np.c_[p[:, 0], p[:, 2], np.ones(len(p))], p[:, 1], rcond=None)[0]
        x, _, z, k = np.linalg.lstsq(np.c_[2 * p[:, 0], np.zeros(len(p)), 2 * p[:, 2], np.ones(len(p))],
                                     p[:, 0] ** 2 + p[:, 2] ** 2, rcond=None)[0]
        return guess @ Vector((x, plane[0] * x + plane[1] * z + plane[2], z)), math.sqrt(k + x * x + z * z)

    inner, r0 = circle(corners[0][0])
    outer, r1 = circle(corners[3][1])
    axis = (inner - outer).normalized()
    side = axis.cross(guess.to_3x3() @ Vector((0, 0, 1))).normalized()
    up = side.cross(axis)
    frame = Matrix(((side.x, axis.x, up.x, inner.x), (side.y, axis.y, up.y, inner.y), (side.z, axis.z, up.z, inner.z), (0, 0, 0, 1)))
    return frame, Vector((r0, 0.0)), Vector((r1, -(inner - outer).length))


def front_corners(obj, frame, line):
    """The four corners of a cell on the visible surface, as (point, along the cone, behind the surface)."""
    start, end = line
    along = (end - start).normalized()
    behind = Vector((-along.y, along.x))
    found = {}
    for v in obj.data.vertices:
        world = obj.matrix_world @ v.co
        p = frame.inverted() @ world
        q = Vector((math.hypot(p.x, p.z), p.y)) - start
        found[tuple(round(c, 4) for c in world)] = (world, q.dot(along), q.dot(behind))
    return sorted(found.values(), key=lambda c: c[2])[:4]


def move_ring(objects):
    """Moves the cells, their covers, the air wall and the screen onto the ring of the drawing.

    Every point keeps its angle and its distance behind the cell surface; only the position along the
    cone is stretched. The old cell groups each had a slightly different axis, which is fitted out."""
    old = objects["ButtonCovers"].matrix_world.normalized()
    old_line = [Vector(p) for p in (cone_line(old.inverted())[0][0], cone_line(old.inverted())[3][1])]
    new_along = (CELL_END - CELL_START).normalized()
    new_behind = Vector((-new_along.y, new_along.x))

    def mapper(frame, line, lift):
        start, end = line
        along = (end - start).normalized()
        behind = Vector((-along.y, along.x))
        stretch = (CELL_END - CELL_START).length / (end - start).length
        inverse = frame.inverted()

        def move(world):
            p = inverse @ world
            r = math.hypot(p.x, p.z)
            q = Vector((r, p.y)) - start
            to = CELL_START + new_along * q.dot(along) * stretch + new_behind * (q.dot(behind) + lift)
            return RING_FRAME @ Vector((p.x * to.x / r, to.y, p.z * to.x / r))
        turn = math.atan2(new_along.x, -new_along.y) - math.atan2(along.x, -along.y)
        return move, turn

    def move_mesh(obj, move, matrix):
        points = [move(obj.matrix_world @ v.co) for v in obj.data.vertices]
        obj.matrix_world = matrix
        inverse = matrix.inverted()
        for v, p in zip(obj.data.vertices, points):
            v.co = inverse @ p
        for name in [a.name for a in obj.data.attributes if a.name == "custom_normal"]:
            obj.data.attributes.remove(obj.data.attributes[name])
        obj.data.update()

    surface = {}
    for group, prefix in (("Lights", "Light"), ("TouchHitbox", "Touch")):
        root = objects[group]
        cells = [objects[f"{prefix}_{i:03d}"] for i in range(1, 241)]
        rows = [([], []) for _ in range(4)]
        lift = []
        for i, cell in enumerate(cells):
            corners = front_corners(cell, old, old_line)
            lift += [c[2] for c in corners]
            corners.sort(key=lambda c: c[1])
            rows[i % 120 // 30][0].extend(c[0] for c in corners[:2])
            rows[i % 120 // 30][1].extend(c[0] for c in corners[2:])
        frame, *line = fit_ring_frame(rows, old)
        off = [c[2] for cell in cells for c in front_corners(cell, frame, line)]
        surface[group] = float(np.mean(lift))
        lift = surface[group] - surface["Lights"]
        print(group, "axis", (frame.translation - old.translation)[:], "old line", line[0][:], line[1][:],
              "corners off the cone, own frame %.5f..%.5f" % (min(off), max(off)), "lift", lift)
        move, turn = mapper(frame, line, lift)
        matrices = {}
        for cell in cells:
            place = cell.matrix_world.copy()
            local = frame.inverted() @ place.translation
            angle = math.atan2(local.x, local.z)
            spin = Matrix.Rotation(angle, 4, "Y")
            rotation = RING_FRAME @ spin @ Matrix.Rotation(turn, 4, "X") @ spin.inverted() @ frame.inverted() @ place
            rotation.translation = move(place.translation)
            matrices[cell] = rotation
        targets = {cell: [move(cell.matrix_world @ v.co) for v in cell.data.vertices] for cell in cells}
        root.matrix_world = RING_FRAME @ frame.inverted() @ root.matrix_world
        bpy.context.view_layer.update()
        for cell in cells:
            cell.matrix_world = matrices[cell]
            inverse = matrices[cell].inverted()
            for v, p in zip(cell.data.vertices, targets[cell]):
                v.co = inverse @ p
            for name in [a.name for a in cell.data.attributes if a.name == "custom_normal"]:
                cell.data.attributes.remove(cell.data.attributes[name])
            cell.data.update()
    bpy.context.view_layer.update()

    move, _ = mapper(old, old_line, 0.0)
    for name in ("ButtonCovers", "ButtonCoversExtend"):
        scale = Matrix.Diagonal((*objects[name].matrix_world.to_scale(), 1))
        move_mesh(objects[name], move, RING_FRAME @ scale)

    screen = objects["Screen"]
    size = SCREEN_WIDTH / screen.dimensions.x
    points = [old.inverted() @ screen.matrix_world @ v.co for v in screen.data.vertices]
    middle = sum(p.z for p in points) / len(points) * size
    screen.matrix_world = RING_FRAME @ Matrix.Translation((0, SCREEN_HEIGHT, middle))
    for v, p in zip(screen.data.vertices, points):
        v.co = (p.x * size, 0, p.z * size - middle)
    screen.data.update()
    bpy.context.view_layer.update()


def build_ring(frame, material, cone):
    b = Builder()
    start, direction = cone
    inward = Vector((direction.y, -direction.x))
    length = (CELL_END - CELL_START).length

    def on_cone(t, lift):
        p = start + direction * t + inward * lift
        return p.x, p.y

    # Black edge between glass and panels.
    b.lathe([(0.3010, 0.0022), (0.2950, 0.0020), (0.2945, 0.0016), (0.2946, 0.0010), (0.2958, -0.0008), (0.2965, -0.0030), (0.2970, -0.0038), (0.2990, -0.0044)],
            frame, "gloss", BLACK, segments=120)
    # Dark ground behind the cells and below the bezel: the gaps between them must not show the room.
    b.lathe([on_cone(0.0, -0.0064), on_cone(length, -0.0064), (0.4325, -0.2150)], frame, "black", GAP, segments=60)

    even = [3, 6, 9, 12, 15, 18, 21, 24, 27]
    shade_seams(b, b.lathe(BEZEL, frame, "white", WHITE, angles=ring_angles(even), displace=seam_displace(BEZEL)), frame)
    b.lathe([(0.4984, -0.1586), (0.4980, -0.1556)], frame, "black", GAP, segments=96)
    build_outer_cover(b, frame)

    # Joints between the twelve touch units, just above their clear covers. Within a unit the light is unbroken.
    for angle in SEAMS:
        t = Vector((math.cos(angle), 0, -math.sin(angle)))
        radial = Vector((math.sin(angle), 0, math.cos(angle)))
        rows = []
        for s in (0.0004, length):
            rows.append([])
            for w, lift in ((-0.0024, 0.0), (-0.0020, 0.0012), (0.0020, 0.0012), (0.0024, 0.0)):
                r, h = on_cone(s, lift)
                rows[-1].append(b.bm.verts.new(frame @ (radial * r + Vector((0, h, 0)) + t * w)))
        b.box_uv([b.bm.faces.new([rows[0][i], rows[0][i + 1], rows[1][i + 1], rows[1][i]]) for i in range(3)], "black", GAP)
    build_ring_mount(b, frame)
    return b.finish("Ring", material)


def build_outer_cover(b, frame):
    """The twelve rear covers, each with two sunk screws."""
    slope = (COVER_BOTTOM - COVER_TOP).normalized()
    outward = Vector((slope.y, -slope.x))
    at = lambda h: tuple(COVER_TOP + (COVER_BOTTOM - COVER_TOP) * ((h - COVER_TOP.y) / (COVER_BOTTOM.y - COVER_TOP.y)))
    half = 0.0125
    middle = Vector(at(SCREW_HEIGHT))
    top, bottom = tuple(middle - slope * half), tuple(middle + slope * half)
    profile = [tuple(COVER_TOP - outward * 0.0012), tuple(COVER_TOP - outward * 0.0003 + slope * 0.0002), tuple(COVER_TOP + slope * 0.0010),
               top, tuple(middle), bottom, tuple(COVER_BOTTOM)]
    steps = [2.75, SCREW_ANGLE, 5.75, 9, 12, 15, 18, 21, 24.25, 30 - SCREW_ANGLE, 27.25]
    faces = b.lathe(profile, frame, "white", WHITE, angles=ring_angles(steps), displace=seam_displace(profile))
    shade_seams(b, faces, frame)
    inverse = frame.inverted()
    holes = [s + math.radians(a) for s in SEAMS for a in (SCREW_ANGLE, 30 - SCREW_ANGLE)]
    doomed = []
    for face in faces:
        c = inverse @ face.calc_center_median()
        if not top[1] < c.y < bottom[1]:
            continue
        t = math.atan2(c.x, c.z)
        if min(abs((t - a + math.pi) % math.tau - math.pi) for a in holes) < math.radians(1.4):
            doomed.append(face)
    verts = {v for face in faces for v in face.verts}
    bmesh.ops.delete(b.bm, geom=doomed, context="FACES")
    near = list(v for v in verts if v.is_valid)
    points = [(inverse @ v.co, v) for v in near]

    def vertex(angle, r, h):
        p = Vector((r * math.sin(angle), h, r * math.cos(angle)))
        return min(points, key=lambda q: (q[0] - p).length_squared)[1]

    d = math.radians(1.5)
    for a in holes:
        border = [vertex(a + x * d, *p) for x, p in ((1, middle), (1, top), (0, top), (-1, top), (-1, middle), (-1, bottom), (0, bottom), (1, bottom))]
        radial, tangent = Vector((math.sin(a), 0, math.cos(a))), Vector((math.cos(a), 0, -math.sin(a)))
        # Drilled straight at the axis into a sloped cover: deep towards the player, running out at the rear.
        rings = []
        for r, lift in ((RECESS_RADIUS + 0.0004, -0.0001), (RECESS_RADIUS, -0.0006), (RECESS_RADIUS - 0.0002, None)):
            rings.append([])
            for i in range(16):
                t = i * math.tau / 16
                x, h = math.cos(t) * r, SCREW_HEIGHT - math.sin(t) * r
                surface = math.sqrt(at(h)[0] ** 2 - x * x)
                reach = surface + lift if lift is not None else min(RECESS_FLOOR, surface - 0.0007)
                rings[-1].append(b.bm.verts.new(frame @ (radial * reach + tangent * x + Vector((0, h, 0)))))
        made = []
        for i in range(8):
            j = (i + 1) % 8
            mouth = rings[0]
            made += [[border[i], border[j], mouth[2 * i + 1]], [border[i], mouth[2 * i + 1], mouth[2 * i]], [border[j], mouth[(2 * i + 2) % 16], mouth[2 * i + 1]]]
        made += [[p[i], p[(i + 1) % 16], q[(i + 1) % 16], q[i]] for p, q in zip(rings, rings[1:]) for i in range(16)]
        new = [b.bm.faces.new(f) for f in made]
        middle_vert = b.bm.verts.new(frame @ (radial * RECESS_FLOOR + Vector((0, SCREW_HEIGHT, 0))))
        floor = [b.bm.faces.new([rings[-1][i], rings[-1][(i + 1) % 16], middle_vert]) for i in range(16)]
        for f in new + floor:
            f.normal_update()
        axis = frame.to_3x3() @ radial
        for f in new[:24] + floor:
            if f.normal.dot(axis) < 0:
                f.normal_flip()
        for f in new[24:]:
            to_hole = middle_vert.co - f.calc_center_median()
            if f.normal.dot(to_hole - axis * to_hole.dot(axis)) < 0:
                f.normal_flip()
        b.box_uv(new, "white", WHITE)
        b.box_uv(floor, "white", tuple(c * 0.6 for c in WHITE))
        add_screw(b, frame @ (radial * RECESS_FLOOR + Vector((0, SCREW_HEIGHT, 0))), frame.to_3x3() @ radial, 0.0046, CHARCOAL, "black")


# Carry handle, half of it: outer and inner edge as (along the plate, height, half width), from its foot to its middle.
HANDLE = [((0.0975, 0.0, 0.0050), (0.0596, 0.0, 0.0124)), ((0.0972, 0.0050, 0.0050), (0.0596, 0.0019, 0.0124)),
          ((0.0959, 0.0078, 0.0062), (0.0590, 0.0070, 0.0124)), ((0.0859, 0.0220, 0.0120), (0.0545, 0.0170, 0.0124)),
          ((0.0750, 0.0330, 0.0124), (0.0460, 0.0250, 0.0124)), ((0.0665, 0.0400, 0.0124), (0.0370, 0.0290, 0.0124)),
          ((0.0568, 0.0450, 0.0124), (0.0272, 0.0300, 0.0124))]


def build_ring_mount(b, frame):
    """The plate that carries the ring, with its handles and the light rail."""
    low, high, half, flange, hole = -0.6634, 0.5720, 0.4010, 0.0378, 0.2995
    cut = 0.012
    outline = [(half, low + cut), (half - cut, low), (-half + cut, low), (-half, low + cut), (-half, high - cut), (-half + cut, high), (half - cut, high), (half, high - cut)]
    rim = []
    angles = sorted({i * math.tau / 60 for i in range(60)} | {math.atan2(x, z) % math.tau for x, z in outline})
    for t in angles:
        dx, dz = math.sin(t), math.cos(t)
        reach = []
        for (x0, z0), (x1, z1) in zip(outline, outline[1:] + outline[:1]):
            det = dx * (z0 - z1) - dz * (x0 - x1)
            if abs(det) < 1e-9:
                continue
            k = (x0 * (z0 - z1) - z0 * (x0 - x1)) / det
            s = (dx * z0 - dz * x0) / det
            if k > 0 and -1e-6 <= s <= 1 + 1e-6:
                reach.append(k)
        rim.append((dx * min(reach), dz * min(reach)))
    rows = [[(hole * math.sin(t), 0.0060, hole * math.cos(t)) for t in angles], [(hole * math.sin(t), 0.0, hole * math.cos(t)) for t in angles],
            [(x * (1 - 0.0025 / half), 0.0, z * (1 - 0.0025 / half)) for x, z in rim], [(x, 0.0025, z) for x, z in rim], [(x, flange if z > low + cut * 1.01 else 0.0026, z) for x, z in rim]]
    rows = [[b.bm.verts.new(frame @ Vector(p)) for p in row] for row in rows]
    n = len(angles)
    strips = [[b.bm.faces.new([p[i], p[(i + 1) % n], q[(i + 1) % n], q[i]]) for i in range(n)] for p, q in zip(rows, rows[1:])]
    face = strips.pop(1)
    b.box_uv([f for strip in strips for f in strip], "powder", BLACK)
    # The front face is far wider than the sheet strip: cut it into bands of the strip width, or the grain is stretched.
    band = STRIPS["powder"][1] * SHEET_M
    up = (frame.to_3x3() @ Vector((0, 0, 1))).normalized()
    for k in range(1, math.ceil((high - low) / band)):
        cut_at = frame @ Vector((0, 0, low + k * band))
        geometry = face + list({e for f in face for e in f.edges}) + list({v for f in face for v in f.verts})
        result = bmesh.ops.bisect_plane(b.bm, geom=geometry, plane_co=cut_at, plane_no=up)
        face = [g for g in result["geom"] if isinstance(g, bmesh.types.BMFace)]
    origin = frame @ Vector((0, 0, low))
    bands = {}
    for f in face:
        bands.setdefault(int((f.calc_center_median() - origin).dot(up) / band), []).append(f)
    for faces in bands.values():
        b.box_uv(faces, "powder", BLACK)

    for x, z in ((-0.3602, 0.3402), (0.3602, 0.3402), (-0.3577, -0.4752), (0.3577, -0.4752)):
        loops = []
        for outer, inner in [(o, i) for o, i in HANDLE] + [((-o[0], *o[1:]), (-i[0], *i[1:])) for o, i in HANDLE[::-1]]:
            side = Vector((outer[0] - inner[0], outer[1] - inner[1])).normalized() * 0.0030
            section = [(outer[2] - 0.0030, outer[0], outer[1]), (outer[2], outer[0] - side.x, outer[1] - side.y), (inner[2], inner[0], inner[1]),
                       (-inner[2], inner[0], inner[1]), (-outer[2], outer[0] - side.x, outer[1] - side.y), (-outer[2] + 0.0030, outer[0], outer[1])]
            loops.append([b.bm.verts.new(frame @ Vector((x + w, -max(h, -0.0), z + u))) for w, u, h in section])
        b.box_uv([b.bm.faces.new([p[i], q[i], q[(i + 1) % 6], p[(i + 1) % 6]]) for p, q in zip(loops, loops[1:]) for i in range(6)], "black", CHARCOAL)

    def block(x0, x1, z0, z1, height, strip, color, bevel=0.001):
        m = frame @ Matrix.Translation(((x0 + x1) / 2, 0, (z0 + z1) / 2)) @ Matrix.Rotation(math.pi, 4, "Z")
        b.prism(rounded_rect(x1 - x0, z1 - z0, 0.0015, 1), height, m, strip, color, bevel=bevel, segments=1)

    rail = 0.5305
    block(-0.3150, 0.3150, rail - 0.0110, rail + 0.0110, 0.0100, "metal", STEEL)
    block(-0.2990, 0.2990, rail - 0.0035, rail + 0.0035, 0.0130, "white", WHITE)


def add_screw(b, point, normal, radius, color, strip="metal"):
    m = frame_at(point, normal, Vector((0.3, 0.2, 1)))
    h = radius * 0.5
    b.lathe([(radius * 1.12, -0.0005), (radius * 1.12, 0.0002), (radius, h * 0.55), (radius * 0.8, h * 0.92), (radius * 0.52, h)],
            m, strip, color, segments=12)
    b.lathe([(radius * 0.5, h), (radius * 0.46, h * 0.15), (0.00001, h * 0.1)], m, strip, GAP, segments=6)


# ---------------------------------------------------------------- the body
# All sizes in this part are millimetres in Godot axes (x right, y up, z towards the player),
# taken from the maker's drawing. Artwork positions are pixels of the 1932 px picture, from the top left.

ART = 1932
SIDE_X = 400.4         # half width of the housing
REAR = -338.4          # rear plane
BOTTOM = 80.5
TOP = 1815.5
BASE_FRONT = 182.0     # front of the housing below the panel; the door starts here
BASE_TOP = 620.5
LEAN = math.radians(15)
STEEL_WHITE = (0.604, 0.604, 0.604)   # the white of the artwork


def mm(x, y, z):
    return Vector((x, -z, y)) / 1000


def direction(x, y, z):
    return Vector((x, -z, y)).normalized()


def lerp_nodes(value, nodes):
    """Piecewise linear lookup in (key, result) pairs with rising keys; continues past the ends."""
    i = 0
    while i < len(nodes) - 2 and value > nodes[i + 1][0]:
        i += 1
    (a, ra), (b, rb) = nodes[i], nodes[i + 1]
    return ra + (value - a) * (rb - ra) / (b - a)


def signed_area(points):
    return sum(a[0] * b[1] - b[0] * a[1] for a, b in zip(points, points[1:] + points[:1])) / 2


def inside(point, polygon):
    x, y = point
    hit = False
    for (ax, ay), (bx, by) in zip(polygon, polygon[1:] + polygon[:1]):
        if (ay > y) != (by > y) and x < (bx - ax) * (y - ay) / (by - ay) + ax:
            hit = not hit
    return hit


def segment_distance(p, a, b):
    d = b - a
    t = max(0.0, min(1.0, (p - a).dot(d) / max(d.length_squared, 1e-9)))
    return (p - a - d * t).length


def round_corners(points, radii, steps=4):
    """Replaces the corners of a polygon by arcs; radii is one number or one per corner."""
    out = []
    n = len(points)
    for i in range(n):
        r = radii if isinstance(radii, (int, float)) else radii[i]
        p = Vector(points[i])
        if r <= 0:
            out.append(tuple(p))
            continue
        a, b = (Vector(points[i - 1]) - p).normalized(), (Vector(points[(i + 1) % n]) - p).normalized()
        half = a.angle(b) / 2
        reach = r / math.tan(half)
        centre = p + (a + b).normalized() * (r / math.sin(half))
        start, end = p + a * reach - centre, p + b * reach - centre
        turn = start.angle_signed(end)
        for k in range(steps + 1):
            t = -turn * k / steps
            c, s = math.cos(t), math.sin(t)
            out.append((centre.x + start.x * c - start.y * s, centre.y + start.x * s + start.y * c))
    return out


def rect(x0, y0, x1, y1, r=0.0, steps=3):
    points = [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]
    return round_corners(points, r, steps) if r > 0 else points


class Skin:
    """Sheet metal and acrylic that carry the artwork: UV 1 = artwork, UV 2 = own place for baked AO."""

    def __init__(self):
        self.bm = bmesh.new()
        self.uv = self.bm.loops.layers.uv.new("UVMap")
        self.light = self.bm.loops.layers.uv.new("Lightmap")
        self.islands = []
        self.flat = set()

    def sheet(self, outline, place, art, holes=(), lines=(), patches=(), step=0.0, thickness=1.6, bevel=0.5):
        """A sheet from an outline in its own 2D frame. place(u, v, depth) gives the point,
        art(u, v) the artwork pixel. lines are folds and artwork breaks, step adds a grid.
        patches are (polygon, art) areas that show another part of the artwork."""
        if signed_area(outline) < 0:
            outline = outline[::-1]
        holes = [h if signed_area(h) > 0 else h[::-1] for h in holes]
        face_outline = inset_outline(outline, bevel)
        face_holes = [inset_outline(h, -bevel) for h in holes]
        points, edges = [], []
        for loop in [face_outline, *face_holes]:
            first = len(points)
            points += [Vector(p) for p in loop]
            edges += [(first + i, first + (i + 1) % len(loop)) for i in range(len(loop))]
        for line in [*lines, *([*polygon, polygon[0]] for polygon, _ in patches)]:
            first = len(points)
            points += [Vector(p) for p in line]
            edges += [(first + i, first + i + 1) for i in range(len(line) - 1)]
        us, vs = [p[0] for p in outline], [p[1] for p in outline]
        if step:
            walls = [(points[a], points[b]) for a, b in edges]
            nu, nv = max(1, round((max(us) - min(us)) / step)), max(1, round((max(vs) - min(vs)) / step))
            for i in range(nu + 1):
                for k in range(nv + 1):
                    p = Vector((min(us) + (max(us) - min(us)) * (i + (k % 2) * 0.5 - 0.25) / nu, min(vs) + (max(vs) - min(vs)) * k / nv))
                    if inside(p, face_outline) and all(segment_distance(p, a, b) > step * 0.38 for a, b in walls):
                        points.append(p)
        co, _, tris, *_ = delaunay_2d_cdt(points, edges, [], 0, 1e-4)
        front = []
        for tri in tris:
            c = sum((co[i] for i in tri), Vector((0, 0))) / 3
            if inside(c, face_outline) and not any(inside(c, h) for h in face_holes):
                front.append(tri)
        verts = {}

        def vert(p, depth):
            key = (round(p[0], 3), round(p[1], 3), round(depth, 3))
            if key not in verts:
                verts[key] = self.bm.verts.new(place(p[0], p[1], depth))
            return verts[key]

        quads = []
        for loop, face_loop, sign in [(outline, face_outline, 1)] + [(h, f, -1) for h, f in zip(holes, face_holes)]:
            n = len(loop)
            rows = [[(p, 0.0) for p in face_loop], [(p, bevel) for p in loop], [(p, thickness) for p in loop]]
            for a, b in zip(rows, rows[1:]):
                for i in range(n):
                    j = (i + 1) % n
                    corner = [a[i], b[i], b[j], a[j]]
                    quads.append(corner if sign > 0 else corner[::-1])
        cells = [[(tuple(co[i]), 0.0) for i in tri] for tri in front] + quads
        p, q, r = (place(*co[i], 0.0) for i in front[0])
        middle = sum((co[i] for i in front[0]), Vector((0, 0))) / 3
        outwards = place(*middle, 0.0) - place(*middle, 1.0)
        flip = (q - p).cross(r - p).dot(outwards) < 0
        island = (len(self.islands), min(us), min(vs), max(us) - min(us), max(vs) - min(vs))
        made = []
        for index, cell in enumerate(cells):
            corners = [(vert(p, d), p, d) for p, d in cell]
            if len({v for v, _, _ in corners}) < 3:
                continue
            if flip:
                corners = corners[::-1]
            try:
                face = self.bm.faces.new([v for v, _, _ in corners])
            except ValueError:
                continue
            source = art
            if index < len(front):
                middle = sum((co[i] for i in front[index]), Vector((0, 0))) / 3
                source = next((other for polygon, other in patches if inside(middle, polygon)), art)
            for loop, (_, p, d) in zip(face.loops, corners):
                x, y = source(p[0], p[1])
                loop[self.uv].uv = ((x + d * 0.4) / ART, 1 - (y + d * 0.4) / ART)
                loop[self.light].uv = (p[0] - island[1], p[1] - island[2])
            made.append(face)
            if index < len(front):
                self.flat.add(face)
        self.islands.append((made, island[3], island[4]))

    def pack(self, size=2048, margin=10):
        """Shelf packing of all sheets into UV 2."""
        order = sorted(range(len(self.islands)), key=lambda i: -min(self.islands[i][1:]))
        scale = 1.2
        while True:
            x = y = shelf = 0
            spots = {}
            for i in order:
                _, w, h = self.islands[i]
                turned = h > w
                w, h = (h, w) if turned else (w, h)
                w, h = w * scale + 2 * margin, h * scale + 2 * margin
                if x + w > size:
                    x, y, shelf = 0, y + shelf, 0
                spots[i] = (x + margin, y + margin, turned)
                x, shelf = x + w, max(shelf, h)
                if w > size:
                    y = size * 9
            if y + shelf <= size:
                break
            scale *= 0.97
        for i, (faces, _, _) in enumerate(self.islands):
            x, y, turned = spots[i]
            for face in faces:
                for loop in face.loops:
                    u, v = loop[self.light].uv
                    u, v = (v, u) if turned else (u, v)
                    loop[self.light].uv = ((x + u * scale) / size, (y + v * scale) / size)
        print(f"AO map: {1 / scale:.2f} mm per texel")

    def finish(self, obj):
        self.pack()
        for f in self.bm.faces:
            f.smooth = True
        self.bm.normal_update()
        for e in self.bm.edges:
            fold = len(e.link_faces) == 2 and all(f in self.flat for f in e.link_faces)
            e.smooth = len(e.link_faces) == 2 and e.calc_face_angle(0) < math.radians(20 if fold else 50)
        material = obj.data.materials[0]
        mesh = bpy.data.meshes.new("Body")
        self.bm.to_mesh(mesh)
        self.bm.free()
        mesh.materials.append(material)
        obj.data = mesh
        weighted_normals(obj)


# ---- where the artwork lies

def white_art(u, v):
    return 1450 + u * 0.05, 760 + v * 0.05


def dark_art(u, v):
    return 200 + u * 0.05, 980 + v * 0.01


SIDE_ROWS = ((80.5, 1286), (621, 1072), (738, 992), (783, 965), (1815.5, 502))
SIDE_COLUMNS = ((REAR, 1258), (-314, 1248), (-210, 1191), (-104, 1155), (0, 1099), (182, 1018))
SIDE_EDGE = ((500, 1232), (590, 1206), (670, 1181), (750, 1164), (870, 1127), (950, 1106), (1030, 1085), (1062, 1076), (1070, 1017), (1290, 1017))


def side_art(z, y):
    """The painted carry handles fall into the real ones."""
    row = lerp_nodes(y, SIDE_ROWS)
    return max(lerp_nodes(z, SIDE_COLUMNS), lerp_nodes(row, SIDE_EDGE)), row


def back_art(x, y):
    return 1465 - x * 0.48, lerp_nodes(y, SIDE_ROWS)


def door_border(y):
    return 190.5 + (y - 88.9) * 0.2124


def door_art(x, y):
    """Painted triangles on the real cut-outs; the painted screws at the top are left out. Both halves use the
    left half of the picture: the right one has a painted lock where the real machine has none."""
    column = lerp_nodes(y, ((84.5, 7), (142, 45.5), (298.5, 156.5), (598, 301), (616.8, 302.5)))
    edge = lerp_nodes(column, ((5, 139.5), (60, 145), (150, 162.5), (250, 181.5), (308, 193)))
    border = door_border(y)
    x = abs(x)
    if x >= border:
        return column, 987 - lerp_nodes(x, ((border, edge), (SIDE_X, 296)))
    d = lerp_nodes(x, ((0, 0), (192.3, 125), (max(border, 193), edge))) if border > 194 else x / border * edge
    return column, 987 - d


def lower_front_art(x, y):
    """White band under the panel. The painted screws in the middle have no counterpart, so the plain part is used."""
    row = max(270.0, 346 - (y - 621.7) * 0.93)
    border, edge = 304.4 + (y - 625.7) * 0.2126, 258 + (345 - row) * 0.2
    d = lerp_nodes(abs(x), ((0, 63), (border, edge), (SIDE_X + 0.5, 374)))
    return 1439.5 - d, row


POP_ART_SCALE = (0.77, 0.735)   # mm per pixel: the logo stays above the control ring


def pop_drop(x):
    """How far the upper edge of the painted panel lies below its middle, in pixels."""
    return lerp_nodes(abs(x), ((0, 10), (60, 14), (120, 19), (180, 28), (240, 39), (300, 56), (357, 78)))


def pop_frame(row):
    return min(368.0, 391 - (row - 72) * 0.434)   # half width of the printed field, just outside its frame


def pop_art(x, y):
    row = 7 + (2000 - y) / math.cos(LEAN) / POP_ART_SCALE[1]
    d, side = abs(x) / POP_ART_SCALE[0], 1 if x > 0 else -1
    row = max(row, pop_drop(min(d, 357)))
    row = min(row, 332 + (row - 332) * 0.02) if row > 332 else row
    limit = pop_frame(row)
    if d > limit:
        # The plain dark rest of the picture is stretched to the edge, past its painted windows and screws.
        out = (d - limit) / (404 / POP_ART_SCALE[0] - limit)
        d = limit + (max(limit, 415) - limit) * out
        row = max(row, pop_drop(d) + 16 * min(1.0, out * 12))
        row += (min(row, 235) - row) * min(1.0, out * 2.5)
    return 442 + side * d, row


def pop_back_art(x, y):
    return 1071 - x * 0.364, min(150, 18 + (2000 - y) * 0.41)


# The control panel: plane coordinates (x, s), s = way down the slope from the upper edge.
PANEL_TOP = (957.7, 3.7)   # y, z
PANEL_DOWN = (-0.6815, 0.7318)
PANEL_OUT = (0.7318, 0.6815)


def panel_s(y):
    return (PANEL_TOP[0] - y) / -PANEL_DOWN[0]


def panel_point(x, s, lift=0.0):
    return mm(x, PANEL_TOP[0] + s * PANEL_DOWN[0] + lift * PANEL_OUT[0], PANEL_TOP[1] + s * PANEL_DOWN[1] + lift * PANEL_OUT[1])


def panel_natural(column, d):
    """Best smooth fit of the painted panel to the real one: pixel (column, distance from the middle) to (x, s)."""
    c, d = (column - 637) / 100, d / 100
    return (d * (125.49 + 0.11 * c - 0.974 * d * d),
            297.3 + 84.15 * c - 1.17 * d * d + 6.5 * c * c + 1.48 * c * d * d + 0.11 * d ** 4)


def panel_anchors():
    """(artwork column, artwork row, x, s). Every painted feature sits undistorted on its real part,
    the plain pattern between them takes up the differences."""
    out = []
    for side in (-1, 1):
        def both(column, d, x, s):
            if side > 0 or d:
                out.append((column, 942 - side * d, side * x, s))

        # Lit line along the edge, straight between its corners.
        path = ((726, 0, 0, 376), (706.5, 143.5, 174, 362.3), (690, 266, 321, 350.7), (687, 287, 340.5, 349.2), (617, 342, 390.8, 278), (340, 342, 390.8, 0))
        for a, b in zip(path, path[1:]):
            for k in range(6):
                both(*(p + (q - p) * k / 6 for p, q in zip(a, b)))
        both(*path[-1])
        # Straight V line.
        for k in range(13):
            column, d = 701 - 29 * k / 12, 205 * k / 12
            x, _ = panel_natural(column, d)
            both(column, d, x, 357 - 24 * x / 249)
        # Line along the ring; its ends pass beside the card reader. Then the edge of the white side fields.
        for column, d, x, s in ((525, 224, 290, 196), (546, 235, 303, 213.5), (567.5, 246, 316, 231), (589, 257, 329, 248.5), (610, 268, 342, 266),
                                (585, 272, 347, 250), (698, 266, 321, 357)):
            both(column, d, x, s)
        for column, d, lift in ((587, 0, 7), (586, 60, 7), (580, 100, 6), (555, 172, 4)):
            x, s = panel_natural(column, d)
            both(column, d, x, s - lift)

    def box(c0, r0, c1, r1, x, s, across, along):
        for k in (-0.5, -0.25, 0, 0.25, 0.5):
            for m in (-0.5, -0.25, 0, 0.25, 0.5):
                out.append(((c0 + c1) / 2 + (c1 - c0) * k, (r0 + r1) / 2 + (r1 - r0) * m, x + (r0 - r1) * across * m, s + (c1 - c0) * along * k))

    box(603, 976, 672, 908, 0, panel_s(753.4), 1.12, 1.06)       # frame of the volume plate
    box(628, 866, 660, 757, 159, 301.5, 1.20, 1.0)               # lettering
    box(595, 723, 658, 693, 282.1, panel_s(771.4), 1.20, 1.0)    # coin frame
    box(576, 1188.5, 652, 1147, -281.4, panel_s(767), 1.20, 1.0)  # card field
    box(621, 1140, 633, 1093, -209, 287, 1.20, 1.0)              # arrows
    for k in range(9):
        out.append((640.5 + 4.5 * k / 8, 1143 - 163 * k / 8, -244 + 196 * k / 8, 307 + 1.8 * k / 8))
    return out


def volume_art(x, v):
    """The painted plate lies in the picture upside down."""
    column = 637.9 + (v + panel_s(751.8)) * 0.72
    return min(660, max(616, column)), min(964, max(921, 930.8 + (x + 11.7) / 1.12))


# Painted screws: position in the picture and the way to a clean place that looks the same.
PAINTED_SCREWS = (((465, 623), (11.3, 15.1)), ((621, 622), (13.2, 21.7)), ((686, 764), (3.8, 25.5)), ((711, 942), (-5.7, 43.4)),
                  ((686, 1120), (3.8, -25.5)), ((465, 1261), (11.3, -15.1)), ((621, 1262), (9.4, -20.8)))


def panel_patches(art):
    out = [(rounded_rect(63, 63, 5, 3), volume_art)]
    out[0] = ([(x, y - panel_s(753.4)) for x, y in out[0][0]], volume_art)
    for (column, row), (dc, dr) in PAINTED_SCREWS:
        x, s = panel_natural(column, abs(942 - row))
        x = math.copysign(x, 942 - row)
        for _ in range(30):   # where does the smooth map put this pixel?
            c, r = art(x, s)
            x, s = x + (r - row) * 1.0, s + (column - c) * 0.8
        polygon = [(x + 11 * math.cos(k * math.tau / 10), -s + 9.5 * math.sin(k * math.tau / 10)) for k in range(10)]
        out.append((polygon, lambda u, v, dc=dc, dr=dr: tuple(p + q for p, q in zip(art(u, -v), (dc, dr)))))
    return out


def panel_folds():
    """Mesh lines along the painted lines and boxes, so that they stay straight."""
    out = []
    for x, s, w, h in ((159, 301.5, 131, 33), (282.1, panel_s(771.4), 37, 64), (-281.4, panel_s(767), 51, 77), (-209, 287, 57, 13), (0, panel_s(753.4), 77, 74)):
        out.append([(x + px, py - s) for px, py in rect(-w / 2, -h / 2, w / 2, h / 2)] + [(x - w / 2, -h / 2 - s)])
    for lift in (-6, 6):
        out.append([(x, lift - 357 + 24 * abs(x) / 249) for x in range(-250, 251, 25)])
        out.append([(-244 + 24.5 * k, lift / 2 - 307 - 0.225 * k) for k in range(9)])
    return out


class ThinPlate:
    """Smooth 2D map through given point pairs."""

    def __init__(self, source, target):
        self.source = np.array(source, float) / 100
        n = len(source)
        k = self._kernel(self.source)
        p = np.hstack([np.ones((n, 1)), self.source])
        system = np.block([[k, p], [p.T, np.zeros((3, 3))]])
        self.weights = np.linalg.solve(system, np.vstack([np.array(target, float), np.zeros((3, 2))]))

    def _kernel(self, q):
        r = ((q[:, None, :] - self.source[None]) ** 2).sum(-1)
        return 0.5 * r * np.log(np.maximum(r, 1e-12))

    def __call__(self, x, y):
        q = np.array([[x, y]], float) / 100
        return tuple((np.hstack([self._kernel(q), [[1.0]], q]) @ self.weights)[0])


# ---- the sheets

def fold(plan):
    """Sheet folded around a plan (x, z) polyline: (length along it, x at a length, point at a length)."""
    lengths = [0.0]
    for a, b in zip(plan, plan[1:]):
        lengths.append(lengths[-1] + math.dist(a, b))

    def at(u, depth=0.0):
        i = 0
        while i < len(plan) - 2 and u > lengths[i + 1]:
            i += 1
        a, b = Vector(plan[i]), Vector(plan[i + 1])
        t = (b - a).normalized()
        # Mitred: points on a fold move along the mean of both normals.
        n = Vector((-t.y, t.x))
        for k, other in ((i, i - 1), (i + 1, i + 1)):
            if abs(u - lengths[k]) < 0.01 and 0 <= other < len(plan) - 1:
                m = (n + (lambda d: Vector((-d.y, d.x)))((Vector(plan[other + 1]) - Vector(plan[other])).normalized()))
                n = m / (m.length_squared / 2)
        p = a + t * (u - lengths[i]) - n * depth
        return p.x, p.y

    return lengths, at


DOOR_PLAN = [(-400.4, 182.2), (-400.4, 205), (-343.5, 264.4), (-337, 265.3), (0, 282.3), (337, 265.3), (343.5, 264.4), (400.4, 205), (400.4, 182.2)]
BOX_PLAN = [(-400.4, 1.0), (-400.4, 204.3), (-345, 259.6), (-333, 264.4), (0, 281.4), (333, 264.4), (345, 259.6), (400.4, 204.3), (400.4, 1.0)]


def vent_triangles():
    """The 4 rows of triangles in the door, from the drawing."""
    out = []
    for y_low, y_high, upright_at_zero, tips in ((263.8, 298.5, 0, 1), (223.2, 257.8, 1, 1), (182.6, 217.3, 0, 0), (142.0, 176.6, 1, -1)):
        for k in range(-7, 8):
            upright = (k % 2 == 1) != bool(upright_at_zero)
            c = k * 25.14
            limit = {1: 7, 0: 6, -1: 5}[tips]
            if abs(k) > limit:
                continue
            half, low, high = 20.0, y_low, y_high
            if abs(k) >= 6 and tips >= 0:   # the outer ones are clipped a little
                c = math.copysign(173.6 if abs(k) == 7 else 150.6, k)
                half = 19.1
                low, high = (low, high - 1.5) if upright else (low + 1.5, high)
            out.append([(c - half, low), (c + half, low), (c, high)] if upright else [(c - half, high), (c, low), (c + half, high)])
    return out


HANDLES = ((-314.0, -210.2), (-104.0, -0.2))
BACK_VENTS = ((-300.2, 1523.6, 300.1, 1723.7), (-180.1, 543.1, 180.0, 643.2))
RING_CENTRE = (1306.0, 487.0)   # y and half height of the control ring as seen from the front


def pop_z(x, y):
    """The top panel leans to the player and is bowed: 21 mm forward in the middle."""
    return -62.2 + (y - 1875.4) * math.tan(LEAN) + 20.8 * (1 - (x / 404) ** 2)


def pop_outline():
    side = [(403.3, 1622), (403.3, 1697.5), (402, 1701), (398, 1706.2), (332, 1706.8), (325, 1709.5), (321.8, 1715), (320.8, 1722),
            (320.8, 1790), (321.8, 1797), (325, 1803), (332, 1806.3), (397.5, 1807.3), (401.8, 1809.2), (403.3, 1813), (403.4, 1875.1),
            (402.6, 1884.1), (400.1, 1892.6), (396.1, 1900.4), (390.6, 1907.3), (384, 1913.1), (376.1, 1917.8)]
    arch = [(366, 1922.6), (320, 1941.2), (267, 1959.8), (208, 1975.8), (146, 1988.2), (82, 1996.3), (28, 1999.6)]
    # The lower edge follows the control ring, hidden behind its rim.
    low = []
    for x in (28, 90, 150, 205, 255, 300, 340):
        rim = RING_CENTRE[0] + RING_CENTRE[1] * math.sqrt(1 - (x / 500.2) ** 2)
        low.append((x, rim - 3 - 30 * (x / 370) ** 2))
    low += [(362, 1622)]
    right = low + side + arch
    return right + [(-x, y) for x, y in reversed(right)]


def panel_outline():
    right = [(156, 806.5), (159.5, 808), (378.9, 957.7), (394.3, 957.7), (395.3, 956.7), (395.3, 770.9), (394.2, 767.6), (391.5, 764.9), (344.2, 718.7),
             (339, 715.2), (332.2, 714.0), (2.7, 698.7)]
    points = right + [(-x, y) for x, y in reversed(right)]
    return [(x, -panel_s(y)) for x, y in points]


def build_body(obj):
    skin = Skin()
    slope = lambda y, front: -217.1 + (1602.3 - y) * math.tan(LEAN) + front   # rear edge of the ring's mounting plate

    # Side walls with the openings of the carry handles.
    side = [(REAR, BOTTOM), (BASE_FRONT, BOTTOM), (BASE_FRONT, BASE_TOP), (slope(BASE_TOP, 0), BASE_TOP), (slope(TOP, 0), TOP), (REAR, TOP)]
    handles = [rect(z0, 737.9, z1, 783.0, 8, 3) for z0, z1 in HANDLES]
    for s in (-1, 1):
        skin.sheet(side, lambda z, y, d, s=s: mm(s * (SIDE_X - d), y, z), side_art, holes=handles, step=130, thickness=12, bevel=0.8)
    # Top, rear posts, bottom and the closed inside.
    skin.sheet(rect(-SIDE_X + 0.8, REAR + 0.5, SIDE_X - 0.8, slope(TOP, 0)), lambda x, z, d: mm(x, TOP - d, z), white_art, bevel=0.3, thickness=2)
    skin.sheet(rect(-SIDE_X + 0.5, BOTTOM, SIDE_X - 0.5, TOP), lambda x, y, d: mm(x, y, REAR + 2.2 + d), back_art, bevel=0.4)
    skin.sheet(rect(-SIDE_X + 1, REAR + 3, SIDE_X - 1, BASE_FRONT), lambda x, z, d: mm(x, BOTTOM + 0.3 + d, z), dark_art, bevel=0.3)
    skin.sheet(rect(-SIDE_X + 1, BOTTOM + 1, SIDE_X - 1, BASE_TOP), lambda x, y, d: mm(x, y, BASE_FRONT - 1 - d), dark_art, bevel=0.3)
    skin.sheet(rect(-SIDE_X + 1, slope(BASE_TOP, -30), SIDE_X - 1, BASE_FRONT), lambda x, z, d: mm(x, BASE_TOP - 0.5 - d, z), dark_art, bevel=0.3)
    skin.sheet(rect(-SIDE_X + 2, BASE_TOP - 5, SIDE_X - 2, TOP - 3), lambda x, y, d: mm(x, y, slope(y, -34) - d), dark_art, bevel=0.3)

    # Rear plates.
    back = lambda x, y, d: mm(x, y, REAR + d)
    skin.sheet(rect(-398.8, 1453.2, 398.8, TOP - 0.5, 2, 2), back, back_art, holes=[rect(*BACK_VENTS[0])], bevel=0.6, thickness=2.2)
    skin.sheet(rect(-368.1, 719.2, 368.1, 1450.6, 1.5, 2), lambda x, y, d: mm(x, y, REAR + 0.9 + d), back_art, bevel=0.6, thickness=1.3)
    skin.sheet(rect(-398.8, 81.8, 398.8, 716.3, 2, 2), back, back_art, holes=[rect(*BACK_VENTS[1])], bevel=0.6, thickness=2.2)

    # Front door.
    lengths, at = fold(DOOR_PLAN)
    half = lengths[-1] / 2
    along = lambda x: half + x / math.cos(math.atan2(17, 337))
    door = [[(along(x), y) for x, y in t] for t in vent_triangles()] + [[(along(x), y) for x, y in rect(263, 516, 296, 556.5)]]
    breaks = [[(u, 85.5), (u, 615.8)] for u in lengths[1:-1] if abs(u - half) > 1]
    breaks += [[(along(a), 598), (along(b), 598)] for a, b in ((-342, 0), (0, 342))]
    breaks += [[(half, 85.5), (half, 142.5)]] + [[(half, a), (half, b)] for a, b in ((176.2, 183.4), (217.0, 223.8), (257.4, 264.6), (298.1, 598), (598, 615.8))]
    for s in (-1, 1):
        breaks.append([(along(s * door_border(y)), y) for y in (85.5, 142, 200, 298.5, 330, 450, 512)])
        breaks.append([(along(s * door_border(y)), y) for y in (558, 598, 615.8)])

    def door_place(u, y, d):
        x, z = at(u, d)
        return mm(x, y, z)

    skin.sheet(rect(0, 84.5, lengths[-1], 616.8), door_place, lambda u, y: door_art(at(u)[0] if 24 < u < lengths[-1] - 24 else math.copysign(400, u - half), y),
               holes=door, lines=breaks, step=55, thickness=2.0, bevel=0.5)

    # Lower part of the control panel: one folded sheet, its upper edge follows the slope.
    lengths, box_at = fold(BOX_PLAN)
    base_y = lambda z: 952.7 - 0.9313 * (z + 1.2)
    rear_z = lambda y: 2.5 + (941 - y) * math.tan(LEAN)
    total = lengths[-1]
    left = [(rear_z(y) - BOX_PLAN[0][1], y) for y in (948, 621.7)]
    outline = left + [(total - u, y) for u, y in reversed(left)] + [(u, base_y(box_at(u)[1])) for u in reversed(lengths[1:-1])]

    def box_place(u, y, d):
        x, z = box_at(u, d)
        return mm(x, y, z)

    def box_art(u, y):
        return lower_front_art(box_at(u)[0], y)

    folds = [[(u, 622.5), (u, base_y(box_at(u)[1]) - 1.5)] for u in lengths[1:-1]]
    for s in (-1, 1):
        folds.append([(total / 2 + s * (304.4 + (y - 625.7) * 0.2126), y) for y in (622.5, 700.5)])
    skin.sheet(outline, box_place, box_art, lines=folds, step=60, thickness=2.0, bevel=0.5)

    # Control panel: acrylic sheet with the artwork on a white steel base.
    anchors = panel_anchors()
    art_map = ThinPlate([(x, s) for _, _, x, s in anchors], [(c, r) for c, r, _, _ in anchors])
    panel = panel_outline()
    skin.sheet(panel, lambda x, v, d: panel_point(x, -v, -d), lambda x, v: art_map(x, -v), lines=panel_folds(), patches=panel_patches(art_map), step=13, thickness=5.0, bevel=0.6)
    base = [(x * SIDE_X / 395.3, v - (7 if abs(x) < 345 and v < -300 else 0)) for x, v in panel]
    skin.sheet(base, lambda x, v, d: panel_point(x, -v, -5.2 - d), white_art, thickness=2.0, bevel=0.3)

    # Top panel: one printed sheet, bowed.
    pop = pop_outline()
    frame = []
    for s in (-1, 1):
        line = []
        for row in (76, 125, 200, 270, 331):
            line.append((s * pop_frame(row) * POP_ART_SCALE[0], 2000 - (row - 7) * POP_ART_SCALE[1] * math.cos(LEAN)))
        frame.append(line)
    skin.sheet(pop, lambda x, y, d: mm(x, y, pop_z(x, y) - d), pop_art, lines=frame, step=34, thickness=2.0, bevel=0.4)
    skin.sheet(pop, lambda x, y, d: mm(x, y, pop_z(x, y) - 2.0 + d), pop_back_art, step=60, thickness=0.3, bevel=0.1)
    skin.finish(obj)
    # The painted relief must not shade the baked light.
    links = obj.data.materials[0].node_tree.links
    for link in [link for link in links if link.to_socket.name == "Normal"]:
        links.remove(link)


# ---- fittings

def plate(b, points, normal, height, strip, color, bevel=0.0, base=0.0, segments=1):
    """Extrudes a polygon of points (mm, in one plane) along the normal; height and base in mm."""
    points = [mm(*p) for p in points]
    m = frame_at(points[0], direction(*normal), Vector((0, 0, 1)) if abs(normal[1]) < 0.9 else Vector((0, -1, 0)))
    inv = m.inverted()
    flat = [(q.x, q.z) for q in (inv @ p for p in points)]
    if signed_area(flat) < 0:
        flat = flat[::-1]
    return b.prism(flat, height / 1000, m, strip, color, bevel=bevel / 1000, base=base / 1000, segments=segments)


def fitting(x, y, z, normal, up=(0, 1, 0)):
    return frame_at(mm(x, y, z), direction(*normal), Vector((up[0], -up[2], up[1])))


def cap_screw(b, m, radius, color, sides=10):
    """Low round head with a recess; radius in mm."""
    r = radius / 1000
    b.lathe([(r, -0.0004), (r, r * 0.22), (r * 0.80, r * 0.52), (r * 0.42, r * 0.58)], m, "metal", color, segments=sides)
    b.lathe([(r * 0.42, r * 0.58), (0.00001, r * 0.10)], m, "metal", GAP, segments=6)


def small_box(b, m, w, h, height, strip, color, r=0.0, bevel=0.0, base=0.0):
    b.prism(rounded_rect(w / 1000, h / 1000, max(r, 0.05) / 1000, 3 if r > 1 else 1), height / 1000, m, strip, color, bevel=bevel / 1000, base=base / 1000, segments=1)


def perforated(b, corner, across, width, height, color, up=(0, 1, 0)):
    """Perforated sheet: rows as high as the pattern strip of the trim sheet."""
    corner, across, up = Vector(corner), Vector(across), Vector(up)
    normal = across.cross(up)
    v0 = PERF_START / 2048
    y = 0.0
    while y < height - 0.01:
        h = min(PERF_ROW, height - y)
        points = [corner + across * u + up * v for u, v in ((0, y), (width, y), (width, y + h), (0, y + h))]
        face = b.bm.faces.new([b.bm.verts.new(mm(*p)) for p in points])
        for loop, (u, v) in zip(face.loops, ((0, 0), (width, 0), (width, h), (0, h))):
            loop[b.uv].uv = (u / 1000 / SHEET_M, v0 + v / 1000 / SHEET_M)
        b._paint(face, color)
        face.normal_update()
        if face.normal.dot(direction(*normal)) < 0:
            face.normal_flip()
        y += h


def mesh_dome(b, m, half_width, half_height, corner, bulge):
    """Fine punched sheet, domed, with rounded corners."""
    fine = 2.5   # holes this much smaller than in the ventilation sheets
    row = PERF_ROW / 1000 / fine
    count = math.ceil(2 * half_height / row)
    columns = 8

    def edge(z):
        inside_corner = max(0.0, abs(z) - (half_height - corner))
        return half_width - corner + math.sqrt(max(0.0, corner ** 2 - inside_corner ** 2))

    def point(k, z):
        x = edge(z) * (k / columns * 2 - 1)
        dome = (1 - (x / half_width) ** 2) * (1 - (z / half_height) ** 2)
        return m @ Vector((x, bulge * dome ** 0.6, z)), x

    v0 = PERF_START / 2048
    for i in range(count):
        z0 = -half_height + i * row
        steps = [0.0, 1.0] if 0 < i < count - 1 else [0.0, 0.25, 0.6, 1.0]
        for t0, t1 in zip(steps, steps[1:]):
            low, high = z0 + t0 * row, min(z0 + t1 * row, half_height)
            if high - low < 1e-5:
                continue
            for k in range(columns):
                corners = [(point(kk, z), z) for kk, z in ((k + 1, low), (k, low), (k, high), (k + 1, high))]
                face = b.bm.faces.new([b.bm.verts.new(p) for (p, _), _ in corners])
                for loop, ((_, x), z) in zip(face.loops, corners):
                    loop[b.uv].uv = (x * fine / SHEET_M, v0 + (z - z0) * fine / SHEET_M)
                b._paint(face, DARK_STEEL)


def build_details(material):
    b = Builder()
    for side in (-1, 1):
        build_side(b, side)
        build_speaker(b, side)
        for z in (-293.2, 137.8):
            build_foot(b, side * 362.7, z)
        for wheel_z, plate_z in ((-290.4, -268.9), (92.0, 112.8)):
            build_caster(b, side * 257.6, wheel_z, plate_z)
    build_camera_bracket(b)
    build_control_panel(b)
    build_front_door(b)
    build_back(b)
    return b.finish("Details", material)


SIDE_SCREWS = ((-320.7, 1808), (-305.4, 95.8), (-253.4, 1521.1), (-243.7, 701.9), (-219.7, 1395.4), (-190.3, 95.8), (-186.1, 1269.8),
               (-152.4, 1144.2), (-133.7, 701.9), (-118.7, 1018.6), (-88.1, 134.1), (-88.1, 264.1), (-88.1, 394.2), (-88.1, 524.2),
               (-88.1, 654.3), (-75.3, 95.8), (-23.6, 701.9), (-8, 134.1), (-8, 264.1), (-8, 394.2), (-8, 524.2), (-8, 654.3),
               (25.4, 329.1), (39.8, 95.8), (97.1, 612.8), (125.4, 329.1), (133.4, 383.7), (133.4, 473.7), (133.4, 563.8),
               (147.1, 612.8), (154.8, 95.8), (172.7, 596))


def build_side(b, side):
    normal = (side, 0, 0)
    for z, y in SIDE_SCREWS:
        cap_screw(b, fitting(side * SIDE_X, y, z, normal), 3.25, DARK_STEEL)
    for x, z in ((384, -310), (368, -330), (332, -331)):
        cap_screw(b, fitting(side * x, TOP, z, (0, 1, 0), (0, 0, -1)), 3.25, DARK_STEEL)
    for z0, z1 in HANDLES:
        # Flush pull: thin flange, deep pocket and a lip that hangs over its upper edge.
        m = fitting(side * SIDE_X, 760.45, (z0 + z1) / 2, normal)
        outline = rounded_rect(0.1038, 0.0451, 0.008, 4)
        b.frame(outline, 0.0045, 0.0022, m, "powder", BLACK, bevel=0.0012, inner_floor=-0.030)
        b.prism(inset_outline(outline, 0.004), -0.029, m, "powder", GAP, base=-0.031)
        lip = m @ Matrix.Translation((0, -0.0035, 0.0140)) @ Matrix.Rotation(math.radians(24), 4, "X")
        b.prism(rounded_rect(0.092, 0.013, 0.002, 1), 0.0022, lip, "powder", CHARCOAL, bevel=0.0008, segments=1)


def ring_frame(z, y, forward, up):
    """Point in the leaning frame of the control ring, from (z, y)."""
    c, s = math.cos(LEAN), math.sin(LEAN)
    return z + forward * c - up * s, y + forward * s + up * c


def build_speaker(b, side):
    out = (side, 0, 0)
    x = side * 402.8
    # Side plate, its folded front edge and the hood in front of the mounting plate.
    outline = [(-269.4, 1808.9), (-105, 1852.9), (-103, 1853), (-71.9, 1844.5), (-69.7, 1840.7), (-128.5, 1622.8), (-131.3, 1622.1), (-213.5, 1600.1), (-217.1, 1602.3), (-272.4, 1808.4)]
    plate(b, [(x, y, z) for z, y in outline], out, 1.6, "powder", CHARCOAL, bevel=0.4)
    lean_out = (0, -math.sin(LEAN), math.cos(LEAN))
    front = lambda y: -77.4 + (y - 1817.3) * math.tan(LEAN)
    for y0, y1 in ((1624, 1843.5),):
        plate(b, [(side * u, y, front(y) - 2.0) for u, y in ((383, y0), (403, y0), (403, y1), (386, y1), (383, y1 - 3))], lean_out, 1.6, "powder", CHARCOAL, base=0.0)
    hood = [(-173, 1835), ring_frame(-173, 1835, -64, 0), ring_frame(-173, 1835, -64, -100), ring_frame(-173, 1835, 0, -100)]
    plate(b, [(side * 307.6, y, z) for z, y in hood], out, 94.6, "powder", CHARCOAL, bevel=0.5)

    # Loudspeaker box: runs back at a right angle to the top panel; slots on top and on the inner side.
    centre_y = 1756.8
    m = fitting(side * 352, centre_y, front(centre_y) - 1.0, lean_out)
    w, h = 0.0420, 0.0560
    deep = 0.0045
    top = [-side * (c - 0.352) for c in (0.3792, 0.3632, 0.3472, 0.3312)]
    inner = -side   # local x points to the viewer's left
    slots = [0.034, 0.018, 0.002, -0.014, -0.030]
    right = [(w, -h + 0.012), (w, h - 0.014), (w - 0.004, h - 0.004), (w - 0.013, h)]
    left = [(-w + 0.013, h), (-w + 0.004, h - 0.004), (-w, h - 0.014), (-w, -h + 0.012)]
    if inner < 0:
        extra = [q for c in slots for q in ((-w, c + 0.002), (-w + deep, c + 0.002), (-w + deep, c - 0.002), (-w, c - 0.002))]
        left = left[:-1] + extra + left[-1:]
        order = right + _slots_down(top, h, deep) + left
    else:
        extra = [q for c in reversed(slots) for q in ((w, c - 0.002), (w - deep, c - 0.002), (w - deep, c + 0.002), (w, c + 0.002))]
        right = right[:1] + extra + right[1:]
        order = right + _slots_down(top, h, deep) + left
    order += [(-w + 0.004, -h + 0.004), (-w + 0.013, -h), (w - 0.013, -h), (w - 0.004, -h + 0.004)]
    b.prism(order, -0.014, m, "powder", CHARCOAL, base=-0.095)
    face = rounded_rect(2 * w, 2 * h, 0.012, 4)
    b.prism(face, 0.0, m, "powder", BLACK, bevel=0.004, base=-0.0142, segments=2)
    b.prism(rounded_rect(0.077, 0.1045, 0.0105, 4), 0.0012, m @ Matrix.Translation((-side * 0.0035, 0, 0.0015)), "powder", CHARCOAL, bevel=0.0008, segments=1)
    mesh_dome(b, m @ Matrix.Translation((-side * 0.0035, 0.0009, 0.0015)), 0.0365, 0.0502, 0.0092, 0.0045)

    # Fixing screws of the side plate, black.
    for z, y, r in ((-251.2, 1798.2, 4.7), (-205.6, 1628.1, 4.7), (-200.7, 1753.6, 3.2), (-185.2, 1811.6, 3.2)):
        cap_screw(b, fitting(side * 404.4, y, z, out), r, BLACK if r > 4 else CHARCOAL, 12)
    # Top panel screws with their washers.
    for y in (1654.0, 1823.1):
        z = pop_z(393, y)
        p = fitting(side * 393, y, z, lean_out)
        b.lathe([(0.0080, -0.0005), (0.0080, 0.0010), (0.0074, 0.0015), (0.0040, 0.0015)], p, "powder", BLACK, segments=20)
        cap_screw(b, p @ Matrix.Translation((0, 0.0014, 0)), 4.7, CHARCOAL, 12)


def _slots_down(centres, top, deep):
    out = []
    for c in sorted(centres, reverse=True):
        out += [(c + 0.002, top), (c + 0.002, top - deep), (c - 0.002, top - deep), (c - 0.002, top)]
    return out


def build_camera_bracket(b):
    out = (1, 0, 0)
    tab = [(-199.7, 1691.8), (-184.0, 1696.0), (-171.0, 1647.7), (-186.8, 1643.5), (-190.6, 1644.1), (-192.9, 1647.1), (-203.3, 1685.7), (-202.6, 1689.7)]
    plate(b, [(404.4, y, z) for z, y in tab], out, 1.6, "powder", CHARCOAL, bevel=0.3)
    along = (0, math.sin(LEAN), math.cos(LEAN))
    wall = [(404.4, 1696.0, -185.6), (445.3, 1696.0, -185.6), (445.3, 1647.7, -172.7), (404.4, 1647.7, -172.7)]
    plate(b, wall, along, 1.6, "powder", CHARCOAL, bevel=0.3)
    plate(b, [(443.7, y, z) for z, y in ((-185.2, 1695.7), (-145.4, 1706.4), (-144.2, 1705.7), (-131.3, 1658.4), (-132.5, 1658.1), (-172.3, 1647.4))],
          out, 1.6, "powder", CHARCOAL, bevel=0.3)
    lip = round_corners([(445.3, 0), (406.5, 0), (406.5, 50), (445.3, 50)], [0, 4, 4, 0], 2)
    plate(b, [(x, 1706.7 - v * math.cos(LEAN), -145.8 + v * math.sin(LEAN)) for x, v in lip], along, 1.6, "powder", CHARCOAL, bevel=0.3)
    for z, y in ((-192.9, 1685.9), (-183.9, 1652.1)):
        cap_screw(b, fitting(406.0, y, z, out), 4.7, BLACK, 12)


def build_control_panel(b):
    up, out = (0, 0.6815, -0.7318), (0, PANEL_OUT[0], PANEL_OUT[1])

    def on(x, y):
        s = panel_s(y)
        return frame_at(panel_point(x, s), direction(*out), Vector((0, 0.7318, 0.6815)))

    for x, y in ((378, 882), (378, 767), (226, 717), (0, 706.3), (-226, 717), (-378, 767), (-378, 882)):
        cap_screw(b, on(x, y), 4.0, STEEL, 14)
    # Card reader window: black border around the printed field.
    b.frame(rounded_rect(0.065, 0.0938, 0.0015, 2), 0.0055, 0.0006, on(-281.4, 767), "gloss", BLACK, bevel=0.0003)
    # Display window and the blank window on the right, both flush.
    small_box(b, on(-136.2, 756.4), 71.9, 14.2, 0.35, "gloss", BLACK, r=0.8, bevel=0.2, base=-0.5)
    small_box(b, on(205.2, 774.9), 116, 34.8, 0.35, "gloss", BLACK, r=2.0, bevel=0.2, base=-0.5)
    # Volume and headphone plate, let into the panel: only its joint shows around the printed field.
    b.frame(rounded_rect(0.0632, 0.0632, 0.0055, 4), 0.0008, 0.00025, on(0, 753.4), "rubber", GAP, bevel=0.0001)
    # Two volume buttons and the headphone jack.
    for y, flip in ((758.6, 1), (745.0, -1)):
        shape = [(0.0062, -0.0042 * flip), (0.0, 0.0050 * flip), (-0.0062, -0.0042 * flip)]
        shape = round_corners(shape if signed_area(shape) > 0 else shape[::-1], 0.0012, 2)
        b.prism(shape, 0.0022, on(-11.8, y), "white", WHITE, bevel=0.0005, base=-0.0005, segments=1)
    b.lathe([(0.0042, -0.0003), (0.0040, 0.0010), (0.0026, 0.0012), (0.0019, 0.0006), (0.00001, 0.0004)], on(12.0, 747.2), "metal", STEEL, segments=16)
    b.lathe([(0.0018, 0.0009), (0.00001, 0.0008)], on(12.0, 747.2), "rubber", GAP, segments=10)
    # Coin entry: rounded block with a deep slot, and the return lever above it.
    coin = on(282.1, 770.4)
    outer = rounded_rect(0.0220, 0.0425, 0.0040, 4)
    b.frame(outer, 0.0050, 0.0060, coin, "metal", DARK_STEEL, bevel=0.0022, inner_floor=0.0020)
    b.prism(inset_outline(outer, 0.0048), 0.0022, coin, "powder", CHARCOAL, base=0.001)
    small_box(b, coin, 3.2, 26, 2.6, "rubber", GAP, base=2.0)
    small_box(b, coin @ Matrix.Translation((0.0027, 0, 0)), 1.2, 28, 4.4, "metal", STEEL, bevel=0.3, base=2.0)
    small_box(b, coin @ Matrix.Translation((-0.0027, 0, 0)), 1.2, 28, 4.4, "metal", STEEL, bevel=0.3, base=2.0)
    lever = frame_at(panel_point(296.7, 234.2), direction(*out), Vector((0, 0.7318, 0.6815)))
    b.lathe([(0.0068, -0.0005), (0.0068, 0.0012), (0.0060, 0.0020), (0.0046, 0.0020)], lever, "powder", BLACK, segments=20)
    b.prism(rounded_rect(0.0090, 0.0090, 0.0044, 4), 0.0186, lever, "metal", STEEL, bevel=0.0022, segments=2)

    # Light strip and rubber lip along the edge that faces the ring.
    edge = [(-348.5, 936.9), (-159.5, 808), (-156, 806.5), (156, 806.5), (159.5, 808), (348.5, 936.9)]
    path = [Vector((x, -panel_s(y))) for x, y in edge]

    def offset(distance):
        rows = []
        for i, p in enumerate(path):
            before = (p - path[i - 1]).normalized() if i else (path[1] - p).normalized()
            after = (path[i + 1] - p).normalized() if i < len(path) - 1 else before
            n1, n2 = Vector((-before.y, before.x)), Vector((-after.y, after.x))
            m = (n1 + n2)
            rows.append(p + m / (m.length_squared / 2) * distance)
        return rows

    def strip(section, name, color, lamp=False):
        rows = [[b.bm.verts.new(panel_point(p.x, -p.y, lift)) for p in offset(d)] for d, lift in section]
        faces = [b.bm.faces.new([r0[i], r0[i + 1], r1[i + 1], r1[i]]) for r0, r1 in zip(rows, rows[1:]) for i in range(len(path) - 1)]
        for face in faces:
            face.normal_update()
        if faces[2].normal.dot(direction(*out)) < 0 or (abs(faces[2].normal.dot(direction(*out))) < 0.1 and lamp is None):
            for face in faces:
                face.normal_flip()
        b.box_uv(faces, name, color)
        if lamp:
            for face in faces:
                for loop in face.loops:
                    loop[b.col] = (*color, 0.0)

    strip(((0.1, -2.2), (4.2, -1.6)), "white", (0.92, 0.95, 1.0), lamp=True)
    strip(((4.0, -4.0), (4.2, 0.4), (5.0, 1.4), (8.4, 1.2), (9.4, 0.2), (9.6, -7.0)), "rubber", RUBBER)
    # The base sheet is folded down behind the rubber.
    for i in range(len(path) - 1):
        p, q = offset(9.0)[i], offset(9.0)[i + 1]
        if (q - p).length < 10:
            continue
        verts = [b.bm.verts.new(panel_point(c.x, -c.y, lift)) for c, lift in ((p, -5), (q, -5), (q, -70), (p, -70))]
        face = b.bm.faces.new(verts)
        face.normal_update()
        if face.normal.z < 0 or face.normal.y < 0:
            face.normal_flip()
        b.box_uv([face], "powder", CHARCOAL)

    # Side screws and the key slot in the white band.
    for side in (-1, 1):
        cap_screw(b, fitting(side * SIDE_X, 672.7, 83, (side, 0, 0)), 4.7, BLACK, 12)
    slot_z = 264.4 + (333 - 281.5) * 17 / 333
    small_box(b, fitting(-281.5, 661.5, slot_z, (-0.051, 0, 1)), 4.6, 20, 0.25, "rubber", GAP, r=2.2, base=-0.5)
    # Dark seam between door and panel.
    seam = [(-396, 100), (-396, 203), (-341, 261), (0, 277.5), (341, 261), (396, 203), (396, 100)]
    plate(b, [(x, 615.0, z) for x, z in seam], (0, 1, 0), 7.5, "rubber", GAP)


def door_z(x):
    return 282.3 - abs(x) * 17 / 337


def build_front_door(b):
    tilt = 17 / 337
    normal = lambda x: (math.copysign(tilt, x), 0, 1)
    for x in (45.9, 170.8, 295.7):
        for s in (-1, 1):
            for y in (606.6, 94.5):
                if y > 100 or x < 200:   # the lower outer ones are under the white stickers
                    cap_screw(b, fitting(s * x, y, door_z(x), normal(s)), 3.25, DARK_STEEL)
    for y in (501, 545):
        cap_screw(b, fitting(247.5, y, door_z(247.5), normal(1)), 2.8, CHARCOAL)
    # Perforated sheet behind the triangles.
    for s in (-1, 1):
        x0, x1 = (-200, 0) if s < 0 else (0, 200)
        a, c = Vector((x0, 139, door_z(x0) - 3.2)), Vector((x1, 139, door_z(x1) - 3.2))
        perforated(b, a, (c - a).normalized(), (c - a).length, 162.5, (0.05, 0.05, 0.055))
    # Coin return: cup, swinging flap and frame.
    m = fitting(279.5, 536.2, door_z(279.5), normal(1))
    b.frame(rounded_rect(0.0350, 0.0425, 0.0010, 1), 0.0022, 0.0012, m, "powder", BLACK, bevel=0.0005, inner_floor=-0.022)
    b.prism(rounded_rect(0.0310, 0.0385, 0.0005, 1), -0.0215, m, "powder", GAP, base=-0.023)
    flap = m @ Matrix.Translation((0, -0.0040, 0.0172)) @ Matrix.Rotation(math.radians(-13), 4, "X")
    shape = [(0.0148, 0.0), (-0.0148, 0.0), (-0.0148, -0.0200), (-0.0100, -0.0200), (-0.0100, -0.0145), (0.0100, -0.0145), (0.0100, -0.0200), (0.0148, -0.0200)]
    b.prism(shape if signed_area(shape) > 0 else shape[::-1], 0.0018, flap, "gloss", CHARCOAL)
    b.prism(rounded_rect(0.0300, 0.0030, 0.0008, 1), 0.0004, m @ Matrix.Translation((0, 0, -0.0170)), "powder", CHARCOAL, base=-0.020)
    # Cylinder lock.
    m = fitting(302.7, 348.1, door_z(302.7), normal(1))
    b.lathe([(0.0130, -0.0005), (0.0130, 0.0012), (0.0112, 0.0062), (0.0100, 0.0070), (0.0086, 0.0070), (0.0080, 0.0058), (0.0052, 0.0058)],
            m, "metal", STEEL, segments=28)
    b.lathe([(0.0052, 0.0058), (0.0046, 0.0066), (0.00001, 0.0066)], m, "metal", DARK_STEEL, segments=20)
    b.prism(rounded_rect(0.0016, 0.0072, 0.0004, 1), 0.0068, m, "rubber", GAP, base=0.006)


def build_back(b):
    away = (0, 0, -1)

    def on(x, y, z=REAR):
        return fitting(x, y, z, away)

    screws = [(s * 384.2, y) for s in (-1, 1) for y in (97.9, 127.9, 238, 348, 458, 568, 678, 1482.4, 1582.4, 1682.5, 1782.5)]
    screws += [(-192.1, 97.9), (0, 97.9), (192.1, 97.9)] + [(x, 701.9) for x in (-325.2, -195.1, -65.1, 65.1, 195.1, 325.2)]
    for x, y in screws:
        cap_screw(b, on(x, y), 3.25, DARK_STEEL)
    for x in (-300.2, 300.2):
        cap_screw(b, on(x, 1423.5, REAR + 0.9), 4.7, DARK_STEEL, 12)
    for x0, y0, x1, y1 in BACK_VENTS:
        perforated(b, (x1, y0, REAR + 0.1), (-1, 0, 0), x1 - x0, y1 - y0, STEEL_WHITE)
    # Dark joints around the middle panel.
    m = on(0, 1084.9, REAR + 2.1)
    b.frame(rounded_rect(0.7404, 0.7356, 0.001, 1), 0.0030, 0.0002, m, "rubber", GAP, bevel=0.0001)
    # Cover of the network sockets with its notches.
    cover = [(-367.7, 553), (-362.7, 548.1), (-337.7, 548.1), (-332.7, 553.1), (-332.7, 558.1), (-330.5, 563.5), (-325.2, 565.7), (-319.9, 563.5), (-317.7, 558.1),
             (-317.7, 553.1), (-312.7, 548.1), (-287.7, 548.1), (-282.7, 553.1), (-282.7, 663.2), (-287.7, 668.2), (-316.2, 668.2), (-321.2, 663.2), (-322.2, 659),
             (-325.2, 657.7), (-328.2, 659), (-329.2, 663.2), (-334.2, 668.2), (-362.7, 668.2), (-367.7, 663.2)]
    plate(b, [(x, y, REAR) for x, y in cover], away, 1.6, "white", STEEL_WHITE, bevel=0.4)
    plate(b, [(x, y, REAR) for x, y in rect(-336, 546, -314, 567) ], away, 0.2, "rubber", GAP)
    plate(b, [(x, y, REAR) for x, y in rect(-331.5, 656, -319, 669) ], away, 0.2, "rubber", GAP)
    for x in (-357.7, -292.7):
        for y in (575.7, 608.2, 640.7):
            cap_screw(b, on(x, y, REAR - 1.6), 4.7, STEEL, 12)
    # Power inlet.
    flange = [(276, 138.6), (285.2, 146.9), (288.2, 148.1), (308.9, 148.1), (311.9, 146.9), (321.2, 138.6), (322.5, 135.6), (321.2, 132.5), (311.9, 124.3), (308.9, 123.1),
              (288.2, 123.1), (285.2, 124.3), (276, 132.5), (274.6, 135.6)]
    plate(b, [(x, y, REAR) for x, y in flange], away, 3.2, "black", CHARCOAL, bevel=0.6)
    socket = [(286.2, 129.3), (310.9, 129.3), (310.9, 138.1), (305.1, 143.8), (292, 143.8), (286.2, 138.1)]
    m = on(298.6, 136.2, REAR - 3.2)
    local = [(q.x, q.z) for q in (m.inverted() @ mm(x, y, REAR - 3.2) for x, y in socket)]
    local = local if signed_area(local) > 0 else local[::-1]
    b.frame(inset_outline(local, -0.0025), 0.0025, 0.0026, m, "black", BLACK, bevel=0.0006)
    b.prism(local, 0.0003, m, "rubber", GAP)
    for x, y in ((-6.5, -1.5), (0, 2.5), (6.5, -1.5)):
        small_box(b, m @ Matrix.Translation((x / 1000, 0, y / 1000)), 1.9, 5.2, 2.0, "metal", STEEL)
    for x in (278.6, 318.6):
        cap_screw(b, on(x, 135.6, REAR - 3.2), 2.8, STEEL)


def build_foot(b, x, z):
    m = Matrix.Translation(mm(x, 0, z)) @ Matrix.Rotation(math.pi / 2, 4, "X")
    k = [(37.0, 41.0), (37.5, 41.4), (37.5, 42.6), (37.0, 43.0), (31.0, 43.2), (28.9, 44.4), (24.0, 51.2), (19.0, 57.2), (15.4, 59.0), (9.0, 59.4)]
    b.lathe([(0.00001, 0.0410)] + [(r / 1000, y / 1000) for r, y in k], m, "metal", STEEL, segments=28)
    for low, high, r in ((59.0, 69.4, 15.8), (69.8, 81.0, 14.0)):
        b.lathe([(0.004, low / 1000), (r / 1000 * 0.93, low / 1000), (r / 1000, low / 1000 + 0.0008), (r / 1000, high / 1000 - 0.0008), (r / 1000 * 0.93, high / 1000), (0.004, high / 1000)],
                m, "metal", STEEL, segments=6)


def build_caster(b, x, wheel_z, plate_z):
    upright = Matrix.Rotation(math.pi / 2, 4, "X")
    top = Matrix.Translation(mm(x, 0, plate_z)) @ upright
    b.prism(rounded_rect(0.070, 0.095, 0.006, 2), 0.0805, top, "metal", STEEL, base=0.0793, bottom=True)
    for bx in (-28, 28):
        for bz in (-38, 38):
            b.lathe([(0.00001, 0.0730), (0.0052, 0.0730), (0.0060, 0.0737), (0.0060, 0.0769), (0.0066, 0.0770), (0.0066, 0.0795)],
                    top @ Matrix.Translation((bx / 1000, 0, bz / 1000)), "metal", STEEL, segments=6)
    # Pressed seat of the plate.
    b.lathe([(0.0200, 0.0748), (0.0288, 0.0750), (0.0332, 0.0795)], top, "metal", STEEL, segments=24)
    # The fork trails 21 mm; casters are drawn turned by 15 degrees.
    turn = Matrix.Rotation(math.radians(-15), 4, "Z")
    axle = Vector((x / 1000 + 0.0053, -wheel_z / 1000, 0.0327))
    m = Matrix.Translation(axle) @ turn          # x along the axle, y backwards, z up
    # Head of the fork: round in front, narrower and open behind, with a short skirt.
    bow = [(23.2, -11.0)] + [(31.0 * math.cos(q), 21.3 + 31.0 * math.sin(q)) for q in (i * math.pi / 14 for i in range(15))] + [(-23.2, -11.0)]
    b.prism([(p[0] / 1000, p[1] / 1000) for p in bow], 0.0413, m @ upright, "metal", STEEL, bevel=0.0048, base=0.0363, bottom=True)
    ring = [[b.bm.verts.new(m @ Vector((k * px / 1000, -(21.3 + k * (py - 21.3)) / 1000, z / 1000))) for px, py in bow[1:-1]] for k, z in ((1, 36.3), (1, 32.1), (0.94, 32.1), (0.94, 36.3))]
    skirt = [b.bm.faces.new((low[i], high[i], high[i + 1], low[i + 1])) for low, high in zip(ring, ring[1:]) for i in range(len(bow) - 3)]
    b.box_uv(skirt, "metal", STEEL)
    # Cheeks as (height above the axle, front edge, rear edge, distance of the outer face): close at the axle, wide at the head.
    cheek = [(-8.4, 3.6, -3.4, 21.4), (-6.6, 7.0, -7.6, 21.4), (-2.6, 9.6, -9.7, 21.4), (5.4, 13.2, -9.8, 21.6), (8.4, 15.0, -9.8, 23.4), (11.4, 16.8, -9.8, 26.4),
             (15.4, 19.4, -9.8, 28.9), (20.4, 22.2, -9.8, 30.4), (27.0, 26.6, -9.8, 30.9), (36.4, 34.0, -9.8, 30.9)]
    for s in (-1, 1):
        # local Y outwards along the axle, local Z up
        side = m @ Matrix(((0, s, 0, s * 0.0195), (-s, 0, 0, 0), (0, 0, 1, 0), (0, 0, 0, 1)))
        # The sheet stays under the head's edge.
        out = lambda a, f: min(a, (math.sqrt(31.0 ** 2 - (f - 21.3) ** 2) if f > 21.3 else 23.2 + (f + 11.0) * 7.8 / 32.3) - 0.1)
        rows = []
        for z, front, rear, a in cheek:
            across = [front + (rear - front) * i / 4 for i in range(5)]
            rows.append([[b.bm.verts.new(m @ Vector((s * (out(a, f) - d) / 1000, -f / 1000, z / 1000))) for f in across] for d in (0.0, 1.9)])
        quads = []
        for low, high in zip(rows, rows[1:]):
            quads += [(low[0][i], low[0][i + 1], high[0][i + 1], high[0][i]) for i in range(4)]
            quads += [(low[1][i + 1], low[1][i], high[1][i], high[1][i + 1]) for i in range(4)]
            quads += [(low[1][0], low[0][0], high[0][0], high[1][0]), (low[0][4], low[1][4], high[1][4], high[0][4])]
        quads += [(rows[0][0][i + 1], rows[0][0][i], rows[0][1][i], rows[0][1][i + 1]) for i in range(4)]
        faces = [b.bm.faces.new(q if s > 0 else q[::-1]) for q in quads]
        for face in faces:
            face.smooth = True
        b.box_uv(faces, "metal", STEEL)
        b.lathe([(0.0068, 0.0015), (0.0068, 0.0068), (0.0058, 0.0076), (0.0044, 0.0076), (0.0042, 0.0098), (0.0034, 0.0108), (0.00001, 0.0108)] if s > 0 else
                [(0.0068, 0.0015), (0.0062, 0.0038), (0.0040, 0.0048), (0.00001, 0.0050)], side, "metal", DARK_STEEL, segments=6 if s > 0 else 12)
    wheel = m @ Matrix(((0, 1, 0, 0), (-1, 0, 0, 0), (0, 0, 1, 0), (0, 0, 0, 1)))
    tyre = [(0.0275, -0.0160), (0.0297, -0.0155), (0.0315, -0.0130), (0.0324, -0.0080), (0.0327, 0.0), (0.0324, 0.0080), (0.0315, 0.0130), (0.0297, 0.0155), (0.0275, 0.0160)]
    b.lathe(tyre, wheel, "rubber", RUBBER, segments=28)
    grey = (0.16, 0.16, 0.165)
    for s in (-1, 1):
        face = wheel if s > 0 else wheel @ Matrix.Rotation(math.pi, 4, "X")
        b.lathe([(0.0277, 0.0160), (0.0262, 0.0152), (0.0256, 0.0040), (0.0088, 0.0040), (0.0088, 0.0170), (0.00001, 0.0170)], face, "powder", grey, segments=20)
        for i in range(6):
            spoke = face @ Matrix.Rotation(i * math.tau / 6 + SPOKE_TURN * s, 4, "Y") @ Matrix.Translation((0, 0, 0.0172))
            b.prism(rounded_rect(0.0032, 0.0178, 0.0002, 1), 0.0125, spoke, "powder", grey, base=0.0040)


SPOKE_TURN = math.radians(9)


# ---- collision

def body_solid():
    """A few closed shapes: housing, door, control panel, top panel."""
    tris = []

    def extrude(polygon, low, high):
        for i in range(1, len(polygon) - 1):
            tris.append(tuple(low(p) for p in (polygon[0], polygon[i + 1], polygon[i])))
            tris.append(tuple(high(p) for p in (polygon[0], polygon[i], polygon[i + 1])))
        for p, q in zip(polygon, polygon[1:] + polygon[:1]):
            tris.append((low(p), low(q), high(q)))
            tris.append((low(p), high(q), high(p)))

    # Two convex parts, because the caps are fans.
    base = [(REAR, 0.0), (BASE_FRONT, 0.0), (BASE_FRONT, BASE_TOP), (REAR, BASE_TOP)]
    tower = [(REAR, BASE_TOP), (46.0, BASE_TOP), (-274.2, TOP), (REAR, TOP)]
    for polygon in (base, tower):
        extrude(polygon, lambda p: mm(-SIDE_X, p[1], p[0]), lambda p: mm(SIDE_X, p[1], p[0]))
    extrude(DOOR_PLAN, lambda p: mm(p[0], 84.5, p[1]), lambda p: mm(p[0], 618, p[1]))
    # The panel is one cut-out sheet; below it the box follows the same plan as the door.
    rim = [(x, 618.0, z) for x, z in BOX_PLAN[1:-1]]
    for (x0, y0, z0), (x1, y1, z1) in zip(rim, rim[1:]):
        tops = [mm(x, 957.7 - 0.9313 * (z - 3.7), z) for x, z in ((x0, z0), (x1, z1))]
        tris += [(mm(x0, y0, z0), mm(x1, y1, z1), tops[1]), (mm(x0, y0, z0), tops[1], tops[0])]
    for s in (-1, 1):
        quad = [mm(s * SIDE_X, 618, 88), mm(s * SIDE_X, 618, 204.3), mm(s * SIDE_X, 957.7 - 0.9313 * 200.6, 204.3), mm(s * SIDE_X, 955, 2)]
        tris += [(quad[0], quad[1], quad[2]), (quad[0], quad[2], quad[3])]
    sheet = [Vector(p) for p in panel_outline()]
    _collision_sheet(tris, sheet, lambda p: panel_point(p.x, -p.y))
    _collision_sheet(tris, [Vector(p) for p in pop_outline()], lambda p: mm(p.x, p.y, pop_z(p.x, p.y)))
    return tris


def _collision_sheet(tris, outline, place):
    edges = [(i, (i + 1) % len(outline)) for i in range(len(outline))]
    co, _, faces, *_ = delaunay_2d_cdt(outline, edges, [], 0, 1e-4)
    polygon = [tuple(p) for p in outline]
    for f in faces:
        if inside(sum((co[i] for i in f), Vector((0, 0))) / 3, polygon):
            tris.append(tuple(place(co[i]) for i in f))


# ---------------------------------------------------------------- panels over the LEDs

def fit_cover(obj, frame, cone):
    """Keeps the panel faces over the LED cells and drops the wide lips; sits just above the cells."""
    start, direction = cone
    inward = Vector((-abs(direction.y), -abs(direction.x)))
    inv = frame.inverted() @ obj.matrix_world
    back = inv.inverted()
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    doomed = []
    for f in bm.faces:
        rh = [((inv @ v.co).xz.length, (inv @ v.co).y) for v in f.verts]
        t = [(Vector(p) - start).dot(direction) for p in rh]
        d = [(Vector(p) - start).dot(inward) for p in rh]
        if max(d) - min(d) > 0.002:
            doomed.append(f)
    bmesh.ops.delete(bm, geom=doomed, context="FACES")
    for v in bm.verts:
        p = inv @ v.co
        r = p.xz.length
        q = Vector((r, p.y))
        t = min(max((q - start).dot(direction), 0.0), (CELL_END - CELL_START).length)
        target = start + direction * t + inward * 0.0008
        k = target.x / r
        v.co = back @ Vector((p.x * k, target.y, p.z * k))
    for f in bm.faces:
        f.smooth = True
        f.normal_update()
        c = inv @ f.calc_center_median()
        n = inv.to_3x3() @ f.normal
        if n.x * c.x + n.z * c.z > 0:
            f.normal_flip()
    bm.normal_update()
    bm.to_mesh(obj.data)
    bm.free()
    for name in [a.name for a in obj.data.attributes if a.name == "custom_normal"]:
        obj.data.attributes.remove(obj.data.attributes[name])


# ---------------------------------------------------------------- output

def write_shape(name, triangles):
    """A ConcavePolygonShape3D resource; triangles in Blender space, clockwise front faces for Godot."""
    numbers = []
    for tri in triangles:
        for p in (tri[0], tri[2], tri[1]):
            numbers += [f"{p[0]:.5g}", f"{p[2]:.5g}", f"{-p[1]:.5g}"]
    with open(os.path.join(RING, name + ".tres"), "w", newline="\n") as f:
        f.write('[gd_resource type="ConcavePolygonShape3D" format=3]\n\n[resource]\n'
                f'data = PackedVector3Array({", ".join(numbers)})\nbackface_collision = true\n')
    print(f"{name}: {len(triangles)} triangles")


def lathe_triangles(profile, frame, segments, phase=0.0):
    tris = []
    # A profile point may carry its own frame as third item.
    ring = lambda p, i: (p[2] if len(p) > 2 else frame) @ Vector((p[0] * math.sin(phase + i * math.tau / segments), p[1], p[0] * math.cos(phase + i * math.tau / segments)))
    for a, b in zip(profile, profile[1:]):
        for i in range(segments):
            p, q, r, s = ring(a, i), ring(a, i + 1), ring(b, i + 1), ring(b, i)
            tris += [(p, q, r), (p, r, s)]
    return tris


def write_collision(body, frame, screen, air_wall):
    touch = bpy.data.objects["TouchHitbox"].matrix_world.normalized()
    ends = cone_line(touch.inverted(), "Touch")
    first, last = Vector(ends[0][0]), Vector(ends[3][1])
    print("touch surface", ends)
    direction = (last - first).normalized()
    outward = Vector((abs(direction.y), abs(direction.x))) * SOLID_DEPTH
    a = (*(first + outward), touch)
    c = (*(last + outward), touch)
    write_shape("ring_solid_ring", lathe_triangles(
        [(0.2966, -0.0018), a, c, (0.4317, -0.2206), (0.4530, -0.2305), (0.4778, -0.2192), (0.4940, -0.2038), (0.5004, -0.1600), (0.4133, 0.0)],
        frame, 60))
    height = (frame.inverted() @ screen.matrix_world.translation).y
    disc = [frame @ Vector((0.30 * math.sin(i * math.tau / 24), height, 0.30 * math.cos(i * math.tau / 24))) for i in range(24)]
    centre = frame @ Vector((0, height, 0))
    write_shape("ring_solid_screen", [(centre, disc[(i + 1) % 24], disc[i]) for i in range(24)])
    write_shape("ring_solid_body", body_solid())
    mesh = air_wall.data
    mesh.calc_loop_triangles()
    write_shape("ring_air_wall", [tuple(air_wall.matrix_world @ mesh.vertices[i].co for i in t.vertices) for t in mesh.loop_triangles])


# Export materials for other viewers; Godot replaces them by the ones in Scenes/Ring.
MATERIALS = {
    "RingButtonCover": {"alphaMode": "BLEND", "pbrMetallicRoughness": {"baseColorTexture": "ring_button_cover", "baseColorFactor": [1, 1, 1, 0.55], "metallicFactor": 0, "roughnessFactor": 0.16}},
    "RingCab": {"emissiveFactor": [1, 1, 1], "emissiveTexture": "ring_cab_emission", "normalTexture": "ring_cab_normal", "occlusionTexture": ("ring_cab_ao", 1),
                "pbrMetallicRoughness": {"baseColorTexture": "ring_cab_diffuse", "metallicRoughnessTexture": "ring_cab_orm"}},
    "RingParts": {"normalTexture": "ring_parts_normal", "pbrMetallicRoughness": {"metallicRoughnessTexture": "ring_parts_orm"}},
}


def export(path):
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLTF_SEPARATE", export_image_format="NONE", export_yup=True,
                              export_apply=False, export_animations=False, export_vertex_color="NAME", export_vertex_color_name="Color",
                              export_all_vertex_colors=False, use_visible=False, export_extras=False)
    with open(path, encoding="utf-8") as f:
        data = json.load(f)
    images = []

    def texture(name):
        name, uv_set = name if isinstance(name, tuple) else (name, 0)
        if name not in images:
            images.append(name)
        return {"index": images.index(name), **({"texCoord": uv_set} if uv_set else {})}

    def resolve(value):
        if isinstance(value, dict):
            return {k: texture(v) if k.endswith("Texture") else resolve(v) for k, v in value.items()}
        return value

    for m in data["materials"]:
        if m["name"] in MATERIALS:
            name = m["name"]
            m.clear()
            m.update({"name": name, **resolve(MATERIALS[name])})
    data["images"] = [{"mimeType": "image/png", "name": n, "uri": f"textures/{n}.png"} for n in images]
    data["textures"] = [{"sampler": 0, "source": i} for i in range(len(images))]
    data["samplers"] = [{"magFilter": 9729, "minFilter": 9987}]
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, separators=(",", ":"))


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=os.path.join(SOURCE, "original", "ring_cab.gltf"))
    objects = bpy.data.objects
    body, screen, cover = objects["Body"], objects["Screen"], objects["ButtonCovers"]
    move_ring(objects)
    frame = cover.matrix_world.normalized()
    ends = cone_line(frame.inverted())
    start = Vector(ends[0][0])
    direction = (Vector(ends[3][1]) - start).normalized()
    print("cell surface", ends, "direction", direction[:])
    cone = (start, direction)

    build_body(body)
    # Placeholder boxes of the old model; the keys behind them stay in the scene.
    for name in ("Test", "Service", "CardReader", "Coin"):
        bpy.data.objects.remove(objects[name])
    write_collision(body, frame, screen, objects["ButtonCoversExtend"])
    bpy.data.objects.remove(objects["ButtonCoversExtend"])

    parts = bpy.data.materials.new("RingParts")
    parts.use_backface_culling = True
    details = build_details(parts)
    details.parent = body
    shell = build_ring(frame, parts, cone)
    old = objects["Ring"]
    old.data = shell.data
    old.data.name = "Ring"
    bpy.data.objects.remove(shell)
    fit_cover(cover, frame, cone)

    for group in ("TouchHitbox",):
        for child in objects[group].children:
            child.hide_render = True
    cover.hide_render = True
    generate_trim_sheet()
    if "--skip-bake" in sys.argv:  # quick look at a shape: keeps the committed textures, no ambient occlusion on the parts
        print("bake skipped")
    else:
        body.data.uv_layers.active_index = 1
        ao = bake_ao(body, [(details, 0.6), (old, 0.25)])  # small parts have buried corners: keep them lighter
        body.data.uv_layers.active_index = 0
        generate_body_orm(body, ao)

    for obj in (body, details, old, cover):
        obj.data.calc_loop_triangles()
        print(obj.name, "triangles", len(obj.data.loop_triangles))
    export(os.path.join(MODELS, "ring_cab.gltf"))
    for image in list(bpy.data.images):
        bpy.data.images.remove(image)
    # Scene data only: a normal save also stores window state with paths of this computer.
    bpy.data.libraries.write(os.path.join(SOURCE, "ring_cab.blend"), {bpy.context.scene}, compress=True)


main()
