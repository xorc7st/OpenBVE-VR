# Builds the door panel key (the Vapor key) from the user's photos of 2026-12-27: the two keys with the VAPOR diamond
# lying by the cap, and one held in a hand. Writes assets/VrKit/Common/VaporKey.csv and its picture VaporKey.png for the
# game, saves vr-dev/blender/VaporKey.blend and draws previews next to it.
#   "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe" --background --factory-startup --python vapor_key_blender.py
#
# Blender's axes here, in millimetres: X right, Y up the photo, Z at you: the key lies as in the photo, tip up, lobe to the
# right, VAPOR face up. The game's (left-handed, metres): x = X, y = Z, z = Y: the tip's end at the origin, the shank along
# -z back to the bow, the lobe at +x, the VAPOR face +y (VrKey.cs, VrKeySwitch.cs).
#
# Measured off the photo with both keys turned upright (they agree within a millimetre), the square end taken as 3/8 inch:
# a bow 55 x 33 mm and 4.2 mm thick, its edges rounded; a ring hole of 7 mm; a round collar (18 mm) on its top edge, a
# short neck, and the solid square end, turned 45 degrees (one of its corners faces you), its corners turned off at both
# ends. In the bow: a sunk diamond with a second one inside it, VAPOR raised on its floor; left of it a stamped box.
# The photos were only measured: the steel is drawn here (baked by Cycles, then grain, scratches and wear).
import bpy, math, os, sys, time
import numpy as np
from mathutils import Vector, Matrix
from mathutils.geometry import delaunay_2d_cdt

T0 = time.time()
bpy.ops.wm.read_factory_settings(use_empty=True)      # without the start-up scene: its cube and lamp got into the picture
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(ROOT, "assets", "VrKit", "Common")
SHOW = os.path.join(ROOT, "vr-dev", "blender")
S, TIP = 0.94, 18.4                 # photo millimetres to real ones; the tip's end on the photo's grid
def G(p, t): return (p * S, (t - TIP) * S)      # a point of the photo's grid (from the collar's middle: right, up)
H, RIM = 2.1, 0.85                  # half the bow's thickness; the rounding of its edges
SIDE = 9.525                        # the square end: 3/8 inch
RNG = np.random.default_rng(1911)

def unit(v):
    v = np.asarray(v, float); return v / np.linalg.norm(v)

# ---------- the bow's outline: corners with their roundings ----------
def rounded(corners, step=16.0):
    out = []; n = len(corners)
    for i in range(n):
        p, r = np.array(corners[i][0]), corners[i][1]
        a, b = unit(np.array(corners[i - 1][0]) - p), unit(np.array(corners[(i + 1) % n][0]) - p)
        half = 0.5 * math.acos(max(-1, min(1, float(a @ b)))); d = r / math.tan(half)
        c = p + unit(a + b) * r / math.sin(half); s, e = p + a * d - c, p + b * d - c
        a0, a1 = math.atan2(s[1], s[0]), math.atan2(e[1], e[0]); da = (a1 - a0 + math.pi) % (2 * math.pi) - math.pi
        k = max(2, int(math.ceil(abs(math.degrees(da)) / step)))
        out += [c + r * np.array((math.cos(a0 + da * j / k), math.sin(a0 + da * j / k))) for j in range(k + 1)]
    return np.array(out)
# anticlockwise as you look at the VAPOR face. The lobe's end is a circle: two corners far enough out give it
LOBE = np.array(G(24.3, -20.2)); LR = 6.9 * S
up_n, lo_n = unit((0.27, 0.963)), unit((0.287, -0.958))
top0, low0 = np.array(G(9.4, -8.8)), np.array(G(0.0, -35.2))
def meet(p, d, q, e):
    m = np.linalg.solve(np.array([d, -e]).T, q - p); return p + d * m[0]
up_d, lo_d = np.array((up_n[1], -up_n[0])), np.array((-lo_n[1], lo_n[0]))
u0, l0 = LOBE + up_n * LR, LOBE + lo_n * LR
notch = meet(u0, up_d, np.array(G(9.4, 0)), np.array((0.0, 1.0))); heel = meet(l0, lo_d, np.array(G(-27.4, -28.7)), unit((1.0, -0.235)))
nose = np.array([LOBE + LR * np.array((math.cos(a), math.sin(a))) for a in np.linspace(math.atan2(lo_n[1], lo_n[0]), math.atan2(up_n[1], up_n[0]), 11)])
body = rounded([(notch, 2.4), (np.array(G(9.4, 0)), 0.9), (np.array(G(-27.4, 0)), 3.9), (np.array(G(-27.4, -28.7)), 2.6), (heel, 5.0)])
# rounded() ran on the polygon notch, shoulder, left top, left bottom, heel: the lobe goes in between heel and notch
i_heel = len(body)
# (the heel's and the notch's arcs were rounded towards each other's corner; do those two again towards the lobe)
def arc(p, a, b, r, step=16.0):
    a, b = unit(a - p), unit(b - p); half = 0.5 * math.acos(float(a @ b)); d = r / math.tan(half); c = p + unit(a + b) * r / math.sin(half)
    s, e = p + a * d - c, p + b * d - c; a0, a1 = math.atan2(s[1], s[0]), math.atan2(e[1], e[0]); da = (a1 - a0 + math.pi) % (2 * math.pi) - math.pi
    k = max(3, int(math.ceil(abs(math.degrees(da)) / step))); return [c + r * np.array((math.cos(a0 + da * j / k), math.sin(a0 + da * j / k))) for j in range(k + 1)]
A, B, C, D = np.array(G(9.4, 0)), np.array(G(-27.4, 0)), np.array(G(-27.4, -28.7)), heel
OUTLINE = np.array(list(nose) + arc(notch, u0, A, 2.4, 14) + arc(A, notch, B, 0.9, 30) + arc(B, A, C, 3.9) + arc(C, B, D, 2.6) + arc(D, C, l0, 5.0, 9))
def normals2(p):
    a, b = p - np.roll(p, 1, 0), np.roll(p, -1, 0) - p; a /= np.linalg.norm(a, axis=1)[:, None]; b /= np.linalg.norm(b, axis=1)[:, None]
    n = np.c_[(a + b)[:, 1], -(a + b)[:, 0]]; n /= np.linalg.norm(n, axis=1)[:, None]; return n / np.maximum(0.5, (n * np.c_[a[:, 1], -a[:, 0]]).sum(1))[:, None], n
MITER, NORMAL = normals2(OUTLINE)
area = 0.5 * float(np.sum(OUTLINE[:, 0] * np.roll(OUTLINE[:, 1], -1) - np.roll(OUTLINE[:, 0], -1) * OUTLINE[:, 1])); assert area > 0, area

# ---------- the triangles: corners with their own normal and picture place ----------
tris = []       # (three points, three normals, three uv in pixels, island)
def tri(p, n, uv):
    p = [np.asarray(q, float) for q in p]; n = [np.asarray(q, float) for q in n]; g = np.cross(p[1] - p[0], p[2] - p[0])
    if np.linalg.norm(g) < 1e-9: return
    if g @ (n[0] + n[1] + n[2]) < 0: p[1], p[2], n[1], n[2], uv = p[2], p[1], n[2], n[1], (uv[0], uv[2], uv[1])
    tris.append((p, n, [np.asarray(q, float) for q in uv]))
def quad(p, n, uv): tri((p[0], p[1], p[2]), (n[0], n[1], n[2]), (uv[0], uv[1], uv[2])); tri((p[0], p[2], p[3]), (n[0], n[2], n[3]), (uv[0], uv[2], uv[3]))

N, DENS = 1024, 13.4                                # the picture; its pixels per millimetre on the bow
X0, Y0 = float(OUTLINE[:, 0].min()) - 2.6, float(OUTLINE[:, 1].max()) + 2.6
X1 = float(OUTLINE[:, 0].max()) + 2.6; TALL = (Y0 - float(OUTLINE[:, 1].min()) + 2.6) * DENS
def uvf(x, y): return ((x - X0) * DENS + 6, (Y0 - y) * DENS + 6)            # the VAPOR face, pixels from the top left
def uvb(x, y): return ((X1 - x) * DENS + 6, (Y0 - y) * DENS + 10 + TALL)    # the other face, as you see it from there
FRONT, BACK = np.array((0, 0, 1.0)), np.array((0, 0, -1.0))

def fill(outer, holes, z, n, uv):
    pts = [Vector(p) for p in outer]; edges = [(i, (i + 1) % len(outer)) for i in range(len(outer))]
    for h in holes:
        k = len(pts); pts += [Vector(p) for p in h]; edges += [(k + i, k + (i + 1) % len(h)) for i in range(len(h))]
    v, _, f, _, _, _ = delaunay_2d_cdt(pts, edges, [], 0, 1e-6); v = np.array([tuple(q) for q in v])
    def inside(p, poly):
        a, b = poly, np.roll(poly, -1, 0); c = (a[:, 1] > p[1]) != (b[:, 1] > p[1])
        with np.errstate(divide="ignore", invalid="ignore"): x = (b[:, 0] - a[:, 0]) * (p[1] - a[:, 1]) / (b[:, 1] - a[:, 1]) + a[:, 0]
        return int(np.sum(c & (p[0] < x))) % 2 == 1
    for t in f:
        m = v[list(t)].mean(0)
        if inside(m, np.asarray(outer)) and not any(inside(m, np.asarray(h)) for h in holes): tri([(v[i][0], v[i][1], z) for i in t], [n] * 3, [uv(v[i][0], v[i][1]) for i in t])

# the faces
HOLE, HR, HC = np.array(G(0.2, -26.6)), 3.5, 0.45
ring = np.array([(math.cos(a), math.sin(a)) for a in np.linspace(0, 2 * math.pi, 28, endpoint=False)])
MID, LONG, SHORT = np.array(G(-0.5, -13.4)), 13.6 * S, 7.75 * S
def diamond(inset):         # its sides moved in by so much
    r = LONG * SHORT / math.hypot(LONG, SHORT); k = (r - inset) / r; return MID + k * np.array([(LONG, 0), (0, SHORT), (-LONG, 0), (0, -SHORT)])
STEP1, STEP2, WALL, LEDGE = 0.38, 0.36, 0.22, 2.2 * S
flat = OUTLINE - MITER * RIM
fill(flat, [HOLE + ring * (HR + HC), diamond(0)], H, FRONT, uvf)
fill(flat, [HOLE + ring * (HR + HC)], -H, BACK, uvb)
def steps(o, i, z0, z1):    # a sunk wall between two diamonds
    for k in range(4):
        a, b, c, d = o[k], o[(k + 1) % 4], i[(k + 1) % 4], i[k]; p = [(a[0], a[1], z0), (b[0], b[1], z0), (c[0], c[1], z1), (d[0], d[1], z1)]
        g = np.cross(np.array(p[1]) - p[0], np.array(p[3]) - p[0]); g = unit(g if g[2] > 0 else -g); quad(p, [g] * 4, [uvf(q[0], q[1]) for q in p])
steps(diamond(0), diamond(WALL), H, H - STEP1)
fill(diamond(WALL), [diamond(LEDGE)], H - STEP1, FRONT, uvf)
steps(diamond(LEDGE), diamond(LEDGE + WALL), H - STEP1, H - STEP1 - STEP2)
FLOOR = H - STEP1 - STEP2
fill(diamond(LEDGE + WALL), [], FLOOR, FRONT, uvf)
# the edge all round: the rounding rolled out flat in the picture, each face's half with that face
def rim(sign, uv):
    n0 = FRONT * sign; rows = []
    for a in (0.0, 30.0, 60.0, 90.0):
        t = math.radians(a); pos = OUTLINE - MITER * RIM * (1 - math.sin(t)); z = sign * (H - RIM * (1 - math.cos(t)))
        rows.append((np.c_[pos, np.full(len(pos), z)], np.c_[NORMAL * math.sin(t), np.full(len(pos), sign * math.cos(t))], flat + MITER * RIM * t))
    rows.append((np.c_[OUTLINE, np.zeros(len(OUTLINE))], np.c_[NORMAL, np.zeros(len(OUTLINE))], flat + MITER * (RIM * math.pi / 2 + H - RIM)))
    for (p, n, w), (q, m, x) in zip(rows, rows[1:]):
        for i in range(len(p)):
            j = (i + 1) % len(p); quad((p[i], p[j], q[j], q[i]), (n[i], n[j], m[j], m[i]), (uv(*w[i]), uv(*w[j]), uv(*x[j]), uv(*x[i])))
rim(1, uvf); rim(-1, uvb)
# the hole: a small bevel at each face and the wall (its picture lies in the hole)
for sign, uv in ((1, uvf), (-1, uvb)):
    for i in range(len(ring)):
        a, b = ring[i], ring[(i + 1) % len(ring)]
        o = [np.r_[HOLE + q * (HR + HC), sign * H] for q in (a, b)]; m = [np.r_[HOLE + q * HR, sign * (H - HC)] for q in (a, b)]; w = [np.r_[HOLE + q * HR, 0.0] for q in (a, b)]
        c = [unit((-q[0], -q[1], sign)) for q in (a, b)]; r = [np.r_[-q, 0.0] for q in (a, b)]
        ua, um, ui = [uv(*(HOLE + q * (HR + HC))) for q in (a, b)], [uv(*(HOLE + q * (HR - 0.15))) for q in (a, b)], [uv(*(HOLE + q * (HR - 1.8))) for q in (a, b)]
        quad((o[0], o[1], m[1], m[0]), (c[0], c[1], c[1], c[0]), (ua[0], ua[1], um[1], um[0])); quad((m[0], m[1], w[1], w[0]), (r[0], r[1], r[1], r[0]), (um[0], um[1], ui[1], ui[0]))

def smooth(points, faces, limit):       # each corner's normal: the faces round it that turn less than `limit` from its own
    p = np.asarray(points, float); g = [np.cross(p[f[1]] - p[f[0]], p[f[2]] - p[f[0]]) for f in faces]; u = [q / max(1e-12, np.linalg.norm(q)) for q in g]; at = {}
    for k, f in enumerate(faces):
        for i in f: at.setdefault(tuple(np.round(p[i], 5)), []).append(k)
    c = math.cos(math.radians(limit)); return [[unit(sum((g[m] for m in at[tuple(np.round(p[i], 5))] if u[m] @ u[k] > c), np.zeros(3)) + 1e-12 * u[k]) for i in f] for k, f in enumerate(faces)]

# ---------- VAPOR, raised ----------
cu = bpy.data.curves.new("Vapor", "FONT"); cu.body = "VAPOR"; cu.size = 4.35; cu.space_character = 1.16; cu.align_x = "CENTER"; cu.offset = 0.085; cu.resolution_u = 3
cu.extrude = 0.17; cu.bevel_depth = 0.09; cu.bevel_resolution = 0; ob = bpy.data.objects.new("Vapor", cu); bpy.context.scene.collection.objects.link(ob)
me = ob.evaluated_get(bpy.context.evaluated_depsgraph_get()).to_mesh(); me.calc_loop_triangles(); v = np.array([tuple(q.co) for q in me.vertices]); f = [tuple(t.vertices) for t in me.loop_triangles]
v[:, 0] -= 0.5 * (v[:, 0].min() + v[:, 0].max()); v[:, 1] -= 0.5 * (v[:, 1].min() + v[:, 1].max()); WORD = (float(np.ptp(v[:, 0])), float(np.ptp(v[:, 1])))
v[:, 0] = v[:, 0] * 11.6 / WORD[0] + MID[0]; v[:, 1] = v[:, 1] * 3.0 / WORD[1] + MID[1]; v[:, 2] += FLOOR + 0.32 - v[:, 2].max()
f = [t for t in f if np.cross(v[t[1]] - v[t[0]], v[t[2]] - v[t[0]])[2] > -1e-9 and max(v[i][2] for i in t) > FLOOR + 0.01]     # not their undersides
for t, n in zip(f, smooth(v, f, 25)): tri([v[i] for i in t], n, [uvf(v[i][0], v[i][1]) for i in t])
ob.to_mesh_clear() if hasattr(ob, "to_mesh_clear") else None; bpy.data.objects.remove(ob); LETTERS = len(f)

# ---------- the collar and neck: turned ----------
CX, SEG = 808, 40           # their strip in the picture: down it once round, across it from the neck to the collar's back
prof = [(4.62, -12.0), (4.62, -14.1), (4.9, -14.65), (5.6, -14.95), (7.1, -15.2), (8.05, -15.6), (8.65, -16.2), (8.9, -17.0), (8.9, -18.7), (8.7, -19.35), (8.2, -19.8), (7.3, -20.0), (2.0, -20.0)]
along = np.r_[0, np.cumsum([min(2.6, math.dist(a, b)) for a, b in zip(prof, prof[1:])])]; pts, fs, fu = [], [], []
for (r, y) in prof: pts += [(r * math.sin(2 * math.pi * i / SEG), y, r * math.cos(2 * math.pi * i / SEG)) for i in range(SEG)]
TURN = 500.0
for k in range(len(prof) - 1):
    for i in range(SEG):
        j = (i + 1) % SEG; a, b, c, d = k * SEG + i, k * SEG + j, (k + 1) * SEG + j, (k + 1) * SEG + i
        ua, ub, y0, y1 = CX + 4 + along[k] * 12, CX + 4 + along[k + 1] * 12, 6 + TURN * i / SEG, 6 + TURN * (i + 1) / SEG
        fs += [(a, b, c), (a, c, d)]; fu += [((ua, y0), (ua, y1), (ub, y1)), ((ua, y0), (ub, y1), (ub, y0))]
COLLAR = len(tris)
for t, n, uv in zip(fs, smooth(pts, fs, 40), fu):
    m = np.mean([pts[i] for i in t], 0); n = [q if q @ (np.array((m[0], 0, m[2])) if m[1] > -19.9 else np.array((0, -1.0, 0))) > -0.2 else -q for q in n]; tri([pts[i] for i in t], n, uv)

# ---------- the square end: a corner towards you, its corners turned off at both ends ----------
RC, HALF = 0.5, SIDE / 2; sq = []           # the square, corners rounded; (x, z) with its corners on the axes
for q in range(4):
    a0 = q * math.pi / 2; c = (HALF - RC) * math.sqrt(2)
    sq += [np.array((c * math.cos(a0) + RC * math.cos(a0 + b), c * math.sin(a0) + RC * math.sin(a0 + b))) for b in np.radians((-45, -22, 0, 22, 45))]
    e, w = sq[-1], np.array((-c * math.sin(a0) + RC * math.cos(a0 + math.pi / 4), c * math.cos(a0) + RC * math.sin(a0 + math.pi / 4)))
    sq += [e + (w - e) * k / 9 for k in range(1, 9)]
sq = np.array(sq); rr = np.linalg.norm(sq, axis=1); full = rr.max()
peri = np.r_[0, np.cumsum(np.linalg.norm(np.roll(sq, -1, 0) - sq, axis=1))]; TX, TY, TLEN, M = CX, 522, 480.0, len(sq)
r0 = np.minimum(5.75, rr * (HALF - 0.3) / HALF); y1 = -np.maximum(0.3, rr - 5.75); FOOT, R3 = -12.75, 4.5; y2 = FOOT + rr - R3     # the end's edge; where its cone meets the sides; where the one at the neck does
rows = [(r0, 0 * rr), (rr, y1), (rr, y2), (0 * rr + R3, 0 * rr + FOOT)]; pts, fs, fu = [], [], []; lay = [0 * rr]
for (ra, ya), (rb, yb) in zip(rows, rows[1:]): lay.append(lay[-1] + np.hypot(rb - ra, yb - ya))
for r, y in rows: pts += [(sq[i][0] * r[i] / rr[i], y[i], sq[i][1] * r[i] / rr[i]) for i in range(M)]
for k in range(len(rows) - 1):
    for i in range(M):
        j = (i + 1) % M; a, b, c, d = k * M + i, k * M + j, (k + 1) * M + j, (k + 1) * M + i; at = lambda q, m: (TX + 4 + lay[q][m] * 12, TY + 6 + TLEN * peri[i + (m != i)] / peri[-1])
        fs += [(a, b, c), (a, c, d)]; fu += [(at(k, i), at(k, j), at(k + 1, j)), (at(k, i), at(k + 1, j), at(k + 1, i))]
EX, EY, ED = 742, 56, 6.4       # the end's own face: in the empty corner over the lobe
def uve(p): return (EX + (p[0] + p[2]) * 0.7071 * 8.2, EY + (p[2] - p[0]) * 0.7071 * 8.2)
for i in range(1, M - 1): fs.append((0, i, i + 1)); fu.append(tuple(uve(pts[t]) for t in (0, i, i + 1)))
END = len(tris)
for t, n, uv in zip(fs, smooth(pts, fs, 24), fu):
    m = np.mean([pts[i] for i in t], 0); out = np.array((0, 1.0, 0)) if min(pts[i][1] for i in t) > -1e-6 else np.array((m[0], 0, m[2])); n = [q if q @ out > -0.2 else -q for q in n]; tri([pts[i] for i in t], n, uv)
print("VAPORKEY: %d triangles (letters %d, collar %d, end %d), word %.1f x %.1f at size 4.35, bow %.1f x %.1f mm, picture rows used %.0f" % (len(tris), LETTERS, END - COLLAR, len(tris) - END, *WORD, *np.ptp(OUTLINE, 0), 2 * TALL + 10))

# ---------- bake the steel ----------
sc = bpy.context.scene; sc.render.engine = "CYCLES"; sc.cycles.samples = 40; sc.cycles.use_denoising = False
me = bpy.data.meshes.new("VaporKey"); P = np.array([q for t in tris for q in t[0]]); NN = np.array([q for t in tris for q in t[1]]); UV = np.array([q for t in tris for q in t[2]])
me.from_pydata([tuple(p) for p in P], [], [(3 * i, 3 * i + 1, 3 * i + 2) for i in range(len(tris))]); me.validate(); layer = me.uv_layers.new(name="UV")
layer.data.foreach_set("uv", np.c_[UV[:, 0] / N, 1 - UV[:, 1] / N].ravel()); me.polygons.foreach_set("use_smooth", [True] * len(me.polygons)); me.normals_split_custom_set([tuple(n) for n in NN])
key = bpy.data.objects.new("VaporKey", me); sc.collection.objects.link(key)
mat = bpy.data.materials.new("Steel"); mat.use_nodes = True; nt = mat.node_tree; b = nt.nodes["Principled BSDF"]
b.inputs["Base Color"].default_value = (0.62, 0.62, 0.62, 1); b.inputs["Metallic"].default_value = 1.0; b.inputs["Roughness"].default_value = 0.24
bv = nt.nodes.new("ShaderNodeBevel"); bv.samples = 8; bv.inputs["Radius"].default_value = 0.13; nt.links.new(bv.outputs["Normal"], b.inputs["Normal"])
img = bpy.data.images.new("Bake", N, N, float_buffer=True); img.colorspace_settings.name = "Non-Color"; ti = nt.nodes.new("ShaderNodeTexImage"); ti.image = img; nt.nodes.active = ti; ti.select = True; me.materials.append(mat)
# a room round it: light from the tip's side, and bands that run along the rounded edges as they do on real steel
w = bpy.data.worlds.new("Room"); w.use_nodes = True; sc.world = w; wt = w.node_tree; bg = wt.nodes["Background"]; tc = wt.nodes.new("ShaderNodeTexCoord")
def node(kind, **k):
    n = wt.nodes.new(kind)
    for a, x in k.items(): setattr(n, a, x)
    return n
sep = node("ShaderNodeSeparateXYZ"); wt.links.new(tc.outputs["Generated"], sep.inputs[0]); ab = node("ShaderNodeMath", operation="ABSOLUTE"); wt.links.new(sep.outputs[2], ab.inputs[0])
rp = node("ShaderNodeValToRGB"); cr = rp.color_ramp; cr.elements[0].position = 0.0; cr.elements[0].color = (0.62,) * 3 + (1,); cr.elements[1].position = 1.0; cr.elements[1].color = (0.72,) * 3 + (1,)
for at, x in ((0.16, 0.24), (0.32, 0.10), (0.47, 0.85), (0.62, 2.1), (0.76, 1.55), (0.90, 0.74)): cr.elements.new(at).color = (x, x, x, 1)
wt.links.new(ab.outputs[0], rp.inputs[0]); dt = node("ShaderNodeVectorMath", operation="DOT_PRODUCT"); dt.inputs[1].default_value = (-0.26, 0.80, 0.0); wt.links.new(tc.outputs["Generated"], dt.inputs[0])
ad = node("ShaderNodeMath", operation="ADD"); ad.inputs[1].default_value = 1.0; wt.links.new(dt.outputs["Value"], ad.inputs[0]); ml = node("ShaderNodeVectorMath", operation="SCALE"); wt.links.new(rp.outputs[0], ml.inputs[0]); wt.links.new(ad.outputs[0], ml.inputs["Scale"]); wt.links.new(ml.outputs[0], bg.inputs[0]); bg.inputs[1].default_value = 1.0
for o in bpy.context.selected_objects: o.select_set(False)
key.select_set(True); bpy.context.view_layer.objects.active = key; sc.render.bake.margin = 5; sc.render.bake.use_clear = True
bpy.ops.object.bake(type="COMBINED"); lum = np.array(img.pixels[:], dtype=np.float32).reshape(N, N, 4)[::-1, :, :3].mean(2)      # rows from the top
print("VAPORKEY: baked in %.0f s, light %.2f to %.2f, bow %.2f" % (time.time() - T0, lum[lum > 0].min(), lum.max(), np.median(lum[20:400, 60:760])))

# ---------- wear: grain, scratches, stamps, dirt ----------
def blur(a, s):
    k = np.exp(-0.5 * (np.arange(-int(3 * s) - 1, int(3 * s) + 2) / s) ** 2); k /= k.sum(); f = lambda q: np.convolve(np.pad(q, len(k) // 2, mode="edge"), k, "valid")
    return np.apply_along_axis(f, 1, np.apply_along_axis(f, 0, a))
def noise(s):
    q = blur(RNG.normal(size=(N, N)), s); return q / q.std()
yy, xx = np.mgrid[0:N, 0:N].astype(float); xx += 0.5; yy += 0.5
relief, tone = np.zeros((N, N)), np.ones((N, N)); face = xx < CX - 4            # both faces of the bow; the rest are the turned parts
def streaks(along, across):                     # what a belt leaves: noise drawn out one way
    k = np.exp(-0.5 * (np.arange(-3 * along, 3 * along + 1) / along) ** 2); q = blur(RNG.normal(size=(N, N)), across); q = np.apply_along_axis(lambda r: np.convolve(np.pad(r, len(k) // 2, mode="reflect"), k / k.sum(), "valid"), 1, q); return q / q.std()
relief += 0.0011 * noise(0.55); tone *= 1 + 0.022 * noise(0.5) + 0.030 * streaks(26, 0.55) + 0.020 * streaks(70, 1.3) + 0.022 * noise(7) + 0.050 * noise(44)
def line(x0, y0, x1, y1, wide, deep, bright, bend=0.0):
    n = int(max(abs(x1 - x0), abs(y1 - y0)) * 1.5) + 2; t = np.linspace(0, 1, n); px, py = x0 + (x1 - x0) * t - (y1 - y0) * bend * t * (1 - t), y0 + (y1 - y0) * t + (x1 - x0) * bend * t * (1 - t); fade = np.minimum(1, 6 * np.minimum(t, 1 - t) + 0.15)
    a0, a1, c0, c1 = max(0, int(py.min()) - 4), min(N, int(py.max()) + 5), max(0, int(px.min()) - 4), min(N, int(px.max()) + 5)
    if a1 <= a0 or c1 <= c0: return
    gx, gy = xx[a0:a1, c0:c1], yy[a0:a1, c0:c1]; m = np.zeros(gx.shape)
    for i in range(0, n - 1, 12):
        j = min(n - 1, i + 12); dx, dy = px[j] - px[i], py[j] - py[i]; L = dx * dx + dy * dy + 1e-9; u = np.clip(((gx - px[i]) * dx + (gy - py[i]) * dy) / L, 0, 1); d = np.hypot(gx - px[i] - u * dx, gy - py[i] - u * dy); m = np.maximum(m, np.exp(-0.5 * (d / wide) ** 2) * fade[min(n - 1, (i + j) // 2)])
    relief[a0:a1, c0:c1] -= deep * m; tone[a0:a1, c0:c1] *= 1 + bright * m
for k in range(620):            # hairlines from years on a ring with other keys, mostly along the bow
    a = RNG.normal(0.15, 0.55) if k % 3 else RNG.uniform(0, math.pi); L = RNG.gamma(2.0, 2.6) * DENS; x, y = RNG.uniform(0, CX), RNG.uniform(0, N); g = RNG.random() ** 3
    line(x, y, x + L * math.cos(a), y + L * math.sin(a), RNG.uniform(0.32, 0.55), 0.002 + 0.016 * g, 0.05 + 0.34 * g, RNG.normal(0, 0.12))
for k in range(60):             # small dings
    x, y, r = RNG.uniform(0, CX), RNG.uniform(0, N), RNG.uniform(0.6, 1.7); a0, c0 = int(max(0, y - 8)), int(max(0, x - 8)); q = np.exp(-0.5 * (np.hypot(xx[a0:a0 + 16, c0:c0 + 16] - x, yy[a0:a0 + 16, c0:c0 + 16] - y) / r) ** 2); relief[a0:a0 + 16, c0:c0 + 16] -= RNG.uniform(0.01, 0.045) * q
box = [uvf(*G(p, t)) for p, t in ((-23.25, -4.6), (-16.3, -4.6), (-16.3, -23.7), (-23.25, -23.7))]      # the stamped box
for i in range(4): line(*box[i], *box[(i + 1) % 4], 1.9, 0.085, -0.10)
cx, cy = uvb(*G(4.0, -16.0)); d = np.hypot(xx - cx, yy - cy); relief -= 0.05 * np.exp(-0.5 * ((d - 3.1 * DENS) / 1.5) ** 2) * (yy > TALL + 8)    # the round mark on the other face
gy, gx = np.gradient(relief * DENS); lit = 1 + 1.15 * np.clip(0.30 * gx + 0.95 * gy, -0.55, 0.55)       # light from the tip's side: up the picture
hidden = lum < 0.03                             # inside the collar and the neck, and round the pieces
val = np.clip(lum, 0.0, 1.9) * tone * lit
# what a flat of steel mirrors: a soft light band across it, darker towards the back edge
for on, uv, way in ((face & (yy < TALL + 8), uvf, 1.0), (face & (yy >= TALL + 8), uvb, -1.0)):
    mx, my = uv(*G(-6.0 * way, -9.0)); u, v = (xx - mx) / DENS, (yy - my) / DENS; across = u * 0.80 + v * 0.60
    val = np.where(on, val * (0.86 + 0.46 * np.exp(-(across / 9.5) ** 2) + 0.20 * np.exp(-((across - 25.0) / 6.0) ** 2) - 0.006 * v), val)
def inside4(q, x, y): c = MID; r = LONG * SHORT / math.hypot(LONG, SHORT); return (np.abs(x - c[0]) / LONG + np.abs(y - c[1]) / SHORT) * r < r - q
fx, fy = (xx - 6) / DENS + X0, Y0 - (yy - 6) / DENS; front = face & (yy < TALL + 8)
val = np.where(front & inside4(0.1, fx, fy), val * 0.88, val); val = np.where(front & inside4(LEDGE + 0.1, fx, fy), val * 0.66, val)      # dirt in the diamonds
letters = np.zeros((N, N), bool)
for t in tris[:COLLAR]:
    if min(q[2] for q in t[0]) > FLOOR + 0.30 and max(q[2] for q in t[0]) < FLOOR + 0.34 and t[1][0][2] > 0.99:
        q = np.array(t[2]); a0, a1, c0, c1 = int(q[:, 1].min()), int(q[:, 1].max()) + 2, int(q[:, 0].min()), int(q[:, 0].max()) + 2; X, Y = xx[a0:a1, c0:c1], yy[a0:a1, c0:c1]; s = [(q[(i + 1) % 3][0] - q[i][0]) * (Y - q[i][1]) - (q[(i + 1) % 3][1] - q[i][1]) * (X - q[i][0]) for i in range(3)]; letters[a0:a1, c0:c1] |= (s[0] >= -.3) & (s[1] >= -.3) & (s[2] >= -.3) | (s[0] <= .3) & (s[1] <= .3) & (s[2] <= .3)
val = np.where(letters, val * 2.05, val)                                        # their tops rubbed bright
for uv, on in ((uvf, front), (uvb, face & ~front)):
    hx, hy = uv(*HOLE); d = np.hypot(xx - hx, yy - hy) / DENS; val = np.where(on, val * (1 - 0.16 * np.exp(-np.maximum(0, d - HR - HC) / 1.6)) * np.where(d < HR - 0.2, 0.42, 1.0), val)
strip = (xx >= CX - 4) & (yy < 515); val = np.where(strip, val * (0.90 + 0.05 * np.sin(xx * 2.1 + 0.6 * noise(3)) + 0.03 * noise(0.9)), val)       # the collar: turning marks round it
bar = (xx >= CX - 4) & (yy >= 515); corner = np.zeros((N, N)); 
for q in range(4):
    for y in (TY + 6 + TLEN * peri[13 * q + 2] / peri[-1], TY + 6 + TLEN * (peri[13 * q + 2] / peri[-1] + 1)): corner = np.maximum(corner, np.exp(-0.5 * ((yy - y) / 2.6) ** 2))
val = np.where(bar, val * (0.50 + 0.022 * noise(0.8) + 0.03 * noise(6) + 0.02 * streaks(20, 0.7)) * (1 + 0.9 * corner * (0.8 + 0.2 * noise(5))), val)        # the square end: darker, its corners rubbed bright
end = (np.abs(xx - EX) < 48) & (np.abs(yy - EY) < 48); val = np.where(end, val * 0.72 * (1 + 0.05 * noise(1.2)), val)
val *= 0.29 / np.median(val[40:400, 90:300]); val = np.clip(val, 0.0, None); val = np.where(val > 0.5, 0.5 + 0.42 * np.tanh((val - 0.5) / 0.42), val)     # the bow's own grey (linear light)
warm = np.clip(1.0 - val / 0.5, 0, 1)                                           # steel: neutral where it shines, a little brown where it's dull
rgb = np.stack([val * (1.0 + 0.045 * warm), val, val * (0.975 - 0.085 * warm)], 2); srgb = np.where(rgb <= 0.0031308, 12.92 * rgb, 1.055 * np.power(np.clip(rgb, 1e-6, 1), 1 / 2.4) - 0.055); srgb = np.clip(srgb, 0, 1)
srgb[hidden] = (0.50, 0.495, 0.48)
png = bpy.data.images.new("VaporKey", N, N); png.colorspace_settings.name = "sRGB"; png.pixels = np.dstack([srgb[::-1], np.ones((N, N))]).astype(np.float32).ravel(); png.filepath_raw = os.path.join(OUT, "VaporKey.png"); png.file_format = "PNG"; png.save()

# ---------- the game's model ----------
lines = ["; The door panel key (the Vapor key), made by vr-dev/tools/vapor_key_blender.py from the user's photos.", "; Metres; the tip's end at the origin, the shank along -z, the bow in the x-z plane, its lobe at +x, VAPOR on +y.", "CreateMeshBuilder"]
index, verts, faces = {}, [], []
for p, n, uv in tris:
    ids = []
    for a, b_, c in zip(p, n, uv):
        k = (round(a[0] / 1000, 6), round(a[2] / 1000, 6), round(a[1] / 1000, 6), round(b_[0], 3), round(b_[2], 3), round(b_[1], 3), round(c[0] / N, 5), round(c[1] / N, 5))
        if k not in index: index[k] = len(verts); verts.append(k)
        ids.append(index[k])
    if len(set(ids)) == 3: faces.append(ids)
lines += ["AddVertex,%.6f,%.6f,%.6f,%.3f,%.3f,%.3f" % k[:6] for k in verts] + ["AddFace,%d,%d,%d" % (f[0], f[2], f[1]) for f in faces] + ["LoadTexture,VaporKey.png"] + ["SetTextureCoordinates,%d,%.5f,%.5f" % (i, k[6], k[7]) for i, k in enumerate(verts)]
with open(os.path.join(OUT, "VaporKey.csv"), "w", newline="\r\n") as f: f.write("\n".join(lines) + "\n")
print("VAPORKEY: %d corners, %d faces written" % (len(verts), len(faces)))

# ---------- previews, lit as plainly as the game does ----------
nt.links.remove(b.inputs["Normal"].links[0]); ti.image = png; nt.links.new(ti.outputs[0], b.inputs["Base Color"]); b.inputs["Metallic"].default_value = 0.0; b.inputs["Roughness"].default_value = 1.0
for k in ("Specular IOR Level", "Specular"):
    if k in b.inputs: b.inputs[k].default_value = 0.0
for l in list(bg.inputs[0].links): wt.links.remove(l)
bg.inputs[0].default_value = (0.80, 0.80, 0.80, 1); sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 1.3; sun.rotation_euler = (math.radians(-38), math.radians(-25), 0); sc.collection.objects.link(sun)
cam = bpy.data.objects.new("Camera", bpy.data.cameras.new("Camera")); sc.collection.objects.link(cam); sc.camera = cam; cam.data.lens = 85; cam.data.clip_start = 1; cam.data.clip_end = 5000; sc.view_settings.view_transform = "Standard"
sc.cycles.samples = 24; sc.render.resolution_x, sc.render.resolution_y = 900, 760
def shot(name, at, frm, up):
    f = (Vector(at) - Vector(frm)).normalized(); r = f.cross(Vector(up)).normalized(); u = r.cross(f); cam.location = frm; cam.rotation_euler = Matrix((r, u, -f)).transposed().to_euler(); sc.render.filepath = os.path.join(SHOW, name); bpy.ops.render.render(write_still=True)
shot("VaporKey.png", (1.5, -26, 0), (1.5, -40, 165), (0, 1, 0)); shot("VaporKey-back.png", (1.5, -26, 0), (-18, -50, -160), (0, 1, 0)); shot("VaporKey-tip.png", (0, -14, 0), (52, 62, 78), (-0.3, 0.2, 1))
# only the scene, and no folder of this PC (a saved main file names a few, and the repo is public)
sc.render.filepath = "-" * 1000; sc.render.filepath = "//"
for i in bpy.data.images:
    if i.filepath_raw: i.filepath_raw = "//../../assets/VrKit/Common/" + os.path.basename(i.filepath_raw)
bpy.data.libraries.write(os.path.join(SHOW, "VaporKey.blend"), {sc}, path_remap="NONE", compress=True)
print("VAPORKEY: done in %.0f s" % (time.time() - T0))
