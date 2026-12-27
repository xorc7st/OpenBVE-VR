"""Makes the key that winds the older trains' roll signs, and the R32's front sign knob (assets/VrKit/Common/SignKey.csv,
SignKey.png, SignKnob.csv, SignTick.wav; VrRollsign.cs, VrFrontSign.cs, DESIGN §17.53).

The key is the crews' own kind: a quarter-inch six-sided bar bent twice into a crank, with a loose steel sleeve on the end
that the hand holds (the owner's photo of one, 2026-12-27; the sizes are measured off it, by the bar's quarter inch). Both
models and the steel's picture are drawn here from nothing: the photo isn't used.

  python vr-dev/tools/make_signkey.py [output folder]

SignKey.csv, metres: z points into the winding hole. The origin is on the shank, where the sign box's front is when the key
is in; its end goes TIP further in. The arm goes along -y, OUT in front of the box; the middle of the sleeve is at
(0, -ARM, -HOLD): VrRollsign.cs has the same numbers.

SignKnob.csv, metres: the knob on the R32 cab's Luminator dial, seen from the front it faces (0, 0, -1), its white line up
(+y). The origin is on the dial.
"""
import math, os, random, struct, sys, wave
import numpy as np
from PIL import Image, ImageFilter

FLATS, BEND = 0.00635, 0.0095                      # the bar across its flats; the bends' radius, to its middle
ARM, SHANK, TIP = 0.050, 0.065, 0.012              # the crank's arm; the shank from the arm to its end; how far that goes in
OUT = SHANK - TIP
SLEEVE = (0.00865, 0.0187, 0.0575)                 # the sleeve: its radius, how far it is from the arm, its length
HOLD = OUT + SLEEVE[1] + SLEEVE[2] / 2
STEEL, BLACK, WHITE = (255, 255, 255), (30, 28, 27), (232, 232, 226)


class Mesh:
    def __init__(self, colour, picture=None): self.c, self.picture, self.v, self.n, self.t, self.f = colour, picture, [], [], [], []

    def add(self, p, n, uv=(0.0, 0.0)):
        k = math.sqrt(sum(x * x for x in n)) or 1.0
        self.v.append(tuple(p)); self.n.append(tuple(x / k for x in n)); self.t.append(uv); return len(self.v) - 1

    def face(self, idx):
        """Corners the way OpenBVE wants them: clockwise from outside, so the cross product points out like the normals."""
        a, b, c = (self.v[i] for i in idx[:3])
        u, w = [b[i] - a[i] for i in range(3)], [c[i] - a[i] for i in range(3)]
        x = (u[1] * w[2] - u[2] * w[1], u[2] * w[0] - u[0] * w[2], u[0] * w[1] - u[1] * w[0])
        out = [sum(self.n[i][k] for i in idx) for k in range(3)]
        self.f.append(list(idx) if sum(x[k] * out[k] for k in range(3)) >= 0 else list(reversed(idx)))


def turned(m, x, y, profile, sides=20, first=True, last=True, turn=0.0, flat=False):
    """Something round about a line along z through (x, y): (radius, z) one after another; its ends closed."""
    def ring(r, z): return [(x + r * math.cos(turn + 2 * math.pi * i / sides), y + r * math.sin(turn + 2 * math.pi * i / sides), z) for i in range(sides)]
    slopes = []
    for (r0, z0), (r1, z1) in zip(profile, profile[1:]):
        d = math.hypot(r1 - r0, z1 - z0) or 1.0
        s = 1.0 if z1 < z0 else -1.0
        slopes.append((s * (z0 - z1) / d, s * (r1 - r0) / d))   # the side's normal: outwards, along z
    for k, ((r0, z0), (r1, z1)) in enumerate(zip(profile, profile[1:])):
        def smooth(a, b):
            if a[0] * b[0] + a[1] * b[1] < 0.75: return a
            return (a[0] + b[0], a[1] + b[1])
        n0 = slopes[k] if k == 0 or flat else smooth(slopes[k], slopes[k - 1])
        n1 = slopes[k] if k == len(slopes) - 1 or flat else smooth(slopes[k], slopes[k + 1])
        a, b = ring(r0, z0), ring(r1, z1)
        for i in range(sides):
            j = (i + 1) % sides
            if flat:
                mid = turn + 2 * math.pi * (i + 0.5) / sides; cs = [(math.cos(mid), math.sin(mid))] * 4
            else:
                cs = [(math.cos(turn + 2 * math.pi * q / sides), math.sin(turn + 2 * math.pi * q / sides)) for q in (i, j, j, i)]
            pts = [(a[i], n0, cs[0]), (a[j], n0, cs[1]), (b[j], n1, cs[2]), (b[i], n1, cs[3])]
            if r1 < 1e-6: pts = pts[:3]
            if r0 < 1e-6: pts = pts[1:]
            m.face([m.add(p, (c[0] * n[0], c[1] * n[0], n[1])) for p, n, c in pts])
    for (r, z), on in ((profile[0], first), (profile[-1], last)):
        if r < 1e-6 or not on: continue
        up = 1.0 if (z > profile[-1][1] if (r, z) == profile[0] else z > profile[0][1]) else -1.0
        m.face([m.add(p, (0, 0, up)) for p in ring(r, z)])


def bar(m, x0, x1, y0, y1, z0, z1, w1=None):
    """A flat bar along y from y0 to y1, its half width x1 at y0 and w1 at y1."""
    w0, w1 = x1, w1 or x1
    c = [(-w0, y0, z0), (w0, y0, z0), (w1, y1, z0), (-w1, y1, z0), (-w0, y0, z1), (w0, y0, z1), (w1, y1, z1), (-w1, y1, z1)]
    lo, hi = (-1, 1) if z0 < z1 else (1, -1)
    for ids, n in (((0, 1, 2, 3), (0, 0, lo)), ((4, 5, 6, 7), (0, 0, hi)), ((0, 3, 7, 4), (-1, 0, 0)), ((1, 2, 6, 5), (1, 0, 0))):
        m.face([m.add(c[i], n) for i in ids])


def key():
    """The bar: rings of six corners along its middle line, bent twice; then the sleeve round its other end."""
    steel = Mesh(STEEL, "SignKey.png")
    end = -OUT - SLEEVE[1] - SLEEVE[2] + 0.004
    line = [((0.0, TIP), 0.86), ((0.0, TIP - 0.0008), 1.0), ((0.0, -OUT + BEND), 1.0)]      # (y, z) and how thick; its end is ground off
    for i in range(1, 9):
        a = math.radians(90.0 * i / 8)
        line.append(((-BEND * (1 - math.cos(a)), -OUT + BEND * (1 - math.sin(a))), 1.0))
    line.append(((-ARM + BEND, -OUT), 1.0))
    for i in range(1, 9):
        a = math.radians(90.0 * i / 8)
        line.append(((-ARM + BEND * (1 - math.sin(a)), -OUT - BEND * (1 - math.cos(a))), 1.0))
    line.append(((-ARM, end), 1.0))
    r = FLATS / math.sqrt(3.0)                                                                # to a corner
    rings, ways, far = [], [], [0.0]
    for k, ((y, z), thick) in enumerate(line):
        (y0, z0), (y1, z1) = line[max(0, k - 1)][0], line[min(len(line) - 1, k + 1)][0]
        d = math.hypot(y1 - y0, z1 - z0); ty, tz = (y1 - y0) / d, (z1 - z0) / d               # along the bar
        ny, nz = tz, -ty                                                                      # across it, in the bends' plane
        rings.append([(r * thick * math.cos(math.radians(60 * i)), y + r * thick * math.sin(math.radians(60 * i)) * ny, z + r * thick * math.sin(math.radians(60 * i)) * nz) for i in range(6)])
        ways.append((ny, nz))
        if k: far.append(far[-1] + math.hypot(y - y0, z - z0))
    for k in range(len(rings) - 1):
        for i in range(6):
            j, a = (i + 1) % 6, math.radians(30 + 60 * i)                                     # each flat its own normal, smooth round the bends
            n = [(math.cos(a), math.sin(a) * w[0], math.sin(a) * w[1]) for w in (ways[k], ways[k + 1])]
            u, v = [0.02 + f / 0.20 for f in (far[k], far[k + 1])], [0.54 + 0.07 * i, 0.54 + 0.07 * (i + 1)]
            steel.face([steel.add(rings[k][i], n[0], (u[0], v[0])), steel.add(rings[k][j], n[0], (u[0], v[1])), steel.add(rings[k + 1][j], n[1], (u[1], v[1])), steel.add(rings[k + 1][i], n[1], (u[1], v[0]))])
    steel.face([steel.add(p, (0, 0, 1), (0.10 + p[0] * 5, 0.75 + p[1] * 5)) for p in rings[0]])
    # the sleeve: a thick tube, its edges broken, the bar's end a little inside it
    sides, (R, gap, long) = 28, SLEEVE
    z0, z1, e, hole = -OUT - gap, -OUT - gap - long, 0.0005, 0.0046
    profile = [(hole, z0 - 0.002, 0, 0.0), (hole, z0, 1, 0.02), (R - e, z0, 1, 0.05), (R, z0 - e, 0, 0.06), (R, z1 + e, 0, 0.44), (R - e, z1, -1, 0.45), (hole, z1, -1, 0.48), (hole, z1 + 0.0045, 0, 0.49)]
    for (ra, za, na, va), (rb, zb, nb, vb) in zip(profile, profile[1:]):
        for i in range(sides):
            p = [2 * math.pi * q / sides for q in (i, i + 1)]
            flat = (0.0, 1.0) if na == nb == 1 else (0.0, -1.0) if na == nb == -1 else None   # an end's ring; else the side, or an edge
            inside = ra == rb == hole
            cs = []
            for (rr, zz, vv), q in (((ra, za, va), 0), ((ra, za, va), 1), ((rb, zb, vb), 1), ((rb, zb, vb), 0)):
                c, s_ = math.cos(p[q]), math.sin(p[q])
                n = (0, 0, flat[1]) if flat else (-c, -s_, 0) if inside else (c, s_, 0) if ra == rb else (c, s_, 1 if na == 1 or nb == 1 else -1)
                cs.append(steel.add((rr * c, -ARM + rr * s_, zz), n, ((i + q) / sides, vv)))
            steel.face(cs)
    steel.face([steel.add((hole * math.cos(2 * math.pi * i / 12), -ARM + hole * math.sin(2 * math.pi * i / 12), z1 + 0.0045), (0, 0, -1), (0.3 + 0.03 * math.cos(2 * math.pi * i / 12), 0.75 + 0.03 * math.sin(2 * math.pi * i / 12))) for i in range(12)])
    return [steel]


def steel_picture(path, size=256):
    """Worn steel: the sleeve in the upper half (round it, along it), the bar in the lower one (along it)."""
    rng = np.random.default_rng(12)
    def noise(blur, stretch=(1, 1)):
        a = rng.random((size // stretch[1], size // stretch[0])) * 255
        im = Image.fromarray(np.tile(a, (3, 3)).astype(np.uint8)).filter(ImageFilter.GaussianBlur(blur))
        n = np.asarray(im.crop((im.size[0] // 3, im.size[1] // 3, 2 * im.size[0] // 3, 2 * im.size[1] // 3)).resize((size, size), Image.BICUBIC)).astype(float)
        return (n - n.mean()) / (n.std() + 1e-6)
    fine, spots, clouds, along = noise(0.6), noise(1.6), noise(7.0), noise(0.8, (8, 1))
    a = np.zeros((size, size, 3))
    top = np.arange(size)[:, None] < size // 2
    sleeve = 158 + 7 * fine + 9 * spots + 9 * clouds
    bar = 104 + 6 * fine + 5 * spots + 7 * clouds + 6 * along
    grey = np.where(top, sleeve, bar)
    for k, tint in enumerate((1.02, 1.0, 0.955)): a[:, :, k] = grey * tint                      # (a little warm: old steel)
    Image.fromarray(np.clip(a, 0, 255).astype(np.uint8)).save(path, optimize=True)


def knob():
    black, white = Mesh(BLACK), Mesh(WHITE)
    # a skirt with a sloping edge, and the part you turn, with flutes
    turned(black, 0, 0, [(0.0362, 0.0), (0.0362, -0.0020), (0.0330, -0.0052), (0.0250, -0.0062)], 40, first=False, last=True)
    sides, r0, r1 = 36, 0.0236, 0.0222
    rings = [[((r - (0.0011 if i % 2 else 0.0)) * math.cos(2 * math.pi * i / sides), (r - (0.0011 if i % 2 else 0.0)) * math.sin(2 * math.pi * i / sides), z) for i in range(sides)]
             for r, z in ((r0, -0.0060), (r1, -0.0225), (r1 - 0.0022, -0.0245))]
    for a, b in zip(rings, rings[1:]):
        for i in range(sides):
            j = (i + 1) % sides
            mid = 2 * math.pi * (i + 0.5) / sides + (0.5 if i % 2 else -0.5)
            nz = -0.1 if a is rings[0] else -0.8
            black.face([black.add(p, (math.cos(mid), math.sin(mid), nz)) for p in (a[i], a[j], b[j], b[i])])
    black.face([black.add(p, (0, 0, -1)) for p in rings[-1]])
    # the white line: on the skirt's slope, and across the top of the part you turn
    w = 0.0011
    white.face([white.add(p, (0, 0.35, -1)) for p in ((-w, 0.0252, -0.00645), (w, 0.0252, -0.00645), (w, 0.0330, -0.00545), (-w, 0.0330, -0.00545))])
    white.face([white.add(p, (0, 0.71, -0.71)) for p in ((-w, 0.0330, -0.00545), (w, 0.0330, -0.00545), (w, 0.0364, -0.0021), (-w, 0.0364, -0.0021))])
    white.face([white.add(p, (0, 0, -1)) for p in ((-w, 0.0060, -0.0247), (w, 0.0060, -0.0247), (w, 0.0190, -0.0247), (-w, 0.0190, -0.0247))])
    return [black, white]


def write_csv(path, meshes, about):
    lines = ["; " + about, "; Made by vr-dev/tools/make_signkey.py (DESIGN 17.53); metres."]
    for m in meshes:
        lines.append("CreateMeshBuilder")
        lines += ["AddVertex, %.6f, %.6f, %.6f, %.3f, %.3f, %.3f" % (*v, *n) for v, n in zip(m.v, m.n)]
        lines += ["AddFace, " + ", ".join(str(i) for i in f) for f in m.f]
        lines.append("SetColor, %d, %d, %d" % m.c)
        if m.picture:
            lines.append("LoadTexture, " + m.picture)
            lines += ["SetTextureCoordinates, %d, %.4f, %.4f" % (i, *t) for i, t in enumerate(m.t)]
    with open(path, "w", newline="\r\n") as f: f.write("\n".join(lines) + "\n")
    return sum(len(f) - 2 for m in meshes for f in m.f)


def tick(path):
    """The roll's ratchet: a short dry click (22050 Hz, 16 bits)."""
    rate, rng = 22050, random.Random(5); low = 0.0; out = []
    for i in range(int(rate * 0.045)):
        t = i / rate
        low += (rng.uniform(-1, 1) - low) * 0.45
        ring = math.sin(2 * math.pi * 2350 * t) * math.exp(-t / 0.0035) * 0.5 + math.sin(2 * math.pi * 910 * t) * math.exp(-t / 0.008) * 0.35
        out.append(min(1.0, t / 0.0004) * (low * math.exp(-t / 0.0045) * 0.9 + ring))
    top = max(abs(x) for x in out)
    with wave.open(path, "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(rate); w.writeframes(b"".join(struct.pack("<h", int(x / top * 26000)) for x in out))


if __name__ == "__main__":
    here = os.path.dirname(os.path.abspath(__file__))
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "..", "..", "assets", "VrKit", "Common")
    print("sign key:", write_csv(os.path.join(out, "SignKey.csv"), key(), "The crank that winds the roll signs."), "triangles; knob:",
          write_csv(os.path.join(out, "SignKnob.csv"), knob(), "The front sign's knob (R32)."), "triangles")
    steel_picture(os.path.join(out, "SignKey.png"))
    tick(os.path.join(out, "SignTick.wav"))
