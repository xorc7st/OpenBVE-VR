"""Makes the hand camera (assets/VrKit/Common/Camera*.csv, *.png, *.wav; VrPhoto.cs, DESIGN §17.56).

Our own model, drawn here from nothing: a plain action camera on a short grip, with a big screen on its back. No maker's name,
shape or picture is copied, so it can be given away with the program.

  python vr-dev/tools/make_camera.py [output folder]

The camera's own coordinates, metres: x right and y up as you look at its screen, z the way its lens looks. The origin is the
middle of the grip the hand goes round.

  Camera.csv          the grip, the body, the lens
  CameraButton.csv    the red shutter button on top (it goes down, -y)
  CameraScreen.csv    the screen: one face, its picture is CameraScreen.png until the game draws on it
  CameraShutter.wav   the shutter: two dry clicks
"""
import math, os, sys, wave
import numpy as np
from PIL import Image, ImageDraw, ImageFilter
from make_radio import Mesh, turned

# ---- the sizes (VrPhoto.cs has the ones it needs as well) ----
GRIP = 0.00865                                      # the grip's radius: what the fist is closed on (make_signkey.py's sleeve)
LOW, HIGH = -0.0560, 0.0520                         # the grip's ends
W, H, D = 0.100, 0.066, 0.026                       # the body: across, up, front to back
BASE = 0.0600                                       # its underside
CORNER, BEVEL = 0.0095, 0.0022
MID = BASE + H / 2                                  # the middle of the body, and of the screen
SCREEN = (0.0880, 0.0495)                           # 16:9
LENS = (0.0225, MID + 0.0040, 0.0185)               # x, y, the barrel's radius
BARREL = 0.0125                                     # how far the barrel sticks out of the front
BUTTON = (0.0310, 0.0068, 0.0026)                   # x, radius, height over the top
PX = 512

# places in the picture (u, v from the top left corner)
def plastic(a, b): return (0.25 + max(-0.23, min(0.23, a * 2.2)), 0.25 + max(-0.23, min(0.23, b * 2.2)))
def rubber(a, b): return (0.75 + max(-0.2, min(0.2, a * 3.0)), 0.125 + max(-0.1, min(0.1, b * 1.5)))
def gloss(a, b): return (0.75 + max(-0.2, min(0.2, a * 3.0)), 0.375 + max(-0.1, min(0.1, b * 1.5)))
def metal(a, b): return (0.625 + max(-0.1, min(0.1, a * 2.0)), 0.625 + max(-0.1, min(0.1, b * 2.0)))
def red(a, b): return (0.875 + max(-0.1, min(0.1, a * 4.0)), 0.625 + max(-0.1, min(0.1, b * 4.0)))


def outline(w, h, r, seg=4):
    """A rounded rectangle (x, y) with its normals, all the way round."""
    pts = []
    for cx, cy, a0 in ((w / 2 - r, h / 2 - r, 0), (-w / 2 + r, h / 2 - r, 90), (-w / 2 + r, -h / 2 + r, 180), (w / 2 - r, -h / 2 + r, 270)):
        for i in range(seg + 1):
            a = math.radians(a0 + 90.0 * i / seg)
            pts.append((cx + r * math.cos(a), cy + r * math.sin(a), math.cos(a), math.sin(a)))
    return pts


def unit(*n):
    n = np.array(n, float); return n / np.linalg.norm(n)


def body(m):
    """Rounded outlines stacked from the back to the front; the back is one flat piece of black glass."""
    z = D / 2
    levels = [(-z, BEVEL, -0.8), (-z + BEVEL * 0.3, BEVEL * 0.3, -0.45), (-z + BEVEL, 0, 0), (z - BEVEL, 0, 0), (z - BEVEL * 0.3, BEVEL * 0.3, 0.45), (z, BEVEL, 0.8)]
    rings = [[(x, MID + y, lz, unit(nx, ny, nz)) for x, y, nx, ny in outline(W - 2 * inset, H - 2 * inset, CORNER - inset * 0.6)] for lz, inset, nz in levels]
    count = len(rings[0])
    for a, b in zip(rings, rings[1:]):
        for i in range(count):
            j = (i + 1) % count
            m.face([m.add(q[:3], q[3], plastic(q[0] + q[2], q[1] - MID)) for q in (a[i], a[j], b[j], b[i])])
    for ring, nz, uv in ((rings[0], -1.0, gloss), (rings[-1], 1.0, plastic)):
        m.face([m.add(q[:3], (0, 0, nz), uv(q[0], q[1] - MID)) for q in ring])


def round_z(m, x, y, profile, uv, sides=28, ribs=0.0):
    """Something round about a line along z through (x, y): (radius, z) from the back to the front."""
    for (r0, z0), (r1, z1) in zip(profile, profile[1:]):
        d = math.hypot(r1 - r0, z1 - z0) or 1.0
        nr, nz = (z1 - z0) / d, (r0 - r1) / d
        for i in range(sides):
            j = (i + 1) % sides
            pts = []
            for (r, z), q in (((r0, z0), i), ((r0, z0), j), ((r1, z1), j), ((r1, z1), i)):
                a = 2 * math.pi * q / sides; rr = r - (ribs if q % 2 else 0.0)
                side = 2 * math.pi * (i + 0.5) / sides + (0.5 if i % 2 else -0.5) if ribs else a
                pts.append(((x + rr * math.cos(a), y + rr * math.sin(a), z), (math.cos(side) * nr, math.sin(side) * nr, nz), uv(rr * math.cos(a), rr * math.sin(a))))
            if r1 < 1e-6: pts = pts[:3]
            m.face([m.add(*p) for p in pts])


def lens(m):
    x, y, r = LENS; z = D / 2
    round_z(m, x, y, [(r + 0.0022, z - 0.0005), (r + 0.0022, z + 0.0012), (r + 0.0010, z + 0.0022), (r, z + 0.0022)], metal)
    round_z(m, x, y, [(r, z + 0.0020), (r, z + BARREL - 0.0030)], rubber, 36, ribs=0.0006)
    round_z(m, x, y, [(r, z + BARREL - 0.0030), (r, z + BARREL - 0.0006), (r - 0.0008, z + BARREL), (r - 0.0030, z + BARREL), (r - 0.0052, z + BARREL - 0.0038)], metal)
    # the glass: a shallow dome with its own picture
    g, zg, sides = r - 0.0050, z + BARREL - 0.0040, 24
    def at(rr, a, h): return (x + rr * math.cos(a), y + rr * math.sin(a), zg + h)
    def glass(rr, a): return (0.25 + 0.235 * rr / g * math.cos(a), 0.75 - 0.235 * rr / g * math.sin(a))
    rings = [(g, 0.0), (g * 0.55, 0.0017), (0.0, 0.0024)]
    for (r0, h0), (r1, h1) in zip(rings, rings[1:]):
        for i in range(sides):
            a, b = 2 * math.pi * i / sides, 2 * math.pi * (i + 1) / sides
            pts = [(r0, a, h0), (r0, b, h0), (r1, b, h1), (r1, a, h1)]
            if r1 < 1e-9: pts = pts[:3]
            m.face([m.add(at(rr, an, h), unit(0.35 * rr / g * math.cos(an), 0.35 * rr / g * math.sin(an), 1.0), glass(rr, an)) for rr, an, h in pts])


def grille(m):
    """Raised ribs on the front, beside the lens."""
    z = D / 2
    for k in range(6):
        x0, x1, y = -0.0400, -0.0080, MID - 0.0200 + k * 0.0080
        h, e = 0.0011, 0.0006
        foot, top = [(x0, y), (x1, y), (x1, y + 0.0034), (x0, y + 0.0034)], [(x0 + e, y + e), (x1 - e, y + e), (x1 - e, y + 0.0034 - e), (x0 + e, y + 0.0034 - e)]
        m.face([m.add((*p, z + h), (0, 0, 1), rubber(p[0], 0.0)) for p in top])
        for i, (nx, ny) in enumerate(((0, -1), (1, 0), (0, 1), (-1, 0))):
            j = (i + 1) % 4
            n = unit(nx, ny, 0.6)
            m.face([m.add(q, n, rubber(q[0], 0.01)) for q in ((*foot[i], z), (*foot[j], z), (*top[j], z + h), (*top[i], z + h))])


def make_body():
    m = Mesh()
    # the grip: rubber with grooves round it, a cap at its foot, a collar under the body
    r = GRIP; profile = [(r + 0.0012, LOW), (r + 0.0012, LOW + 0.0045), (r, LOW + 0.0058)]
    y = LOW + 0.0100
    while y < HIGH - 0.0080:
        profile += [(r, y), (r - 0.0006, y + 0.0007), (r - 0.0006, y + 0.0015), (r, y + 0.0022)]
        y += 0.0110
    profile.append((r, HIGH))
    turned(m, 0.0, 0.0, [(0.0, LOW - 0.0012), (r - 0.0002, LOW - 0.0012), (r + 0.0012, LOW)], rubber, 18)
    turned(m, 0.0, 0.0, profile, rubber, 18)
    turned(m, 0.0, 0.0, [(r, HIGH - 0.0005), (0.0118, HIGH + 0.0006), (0.0118, BASE + 0.0002)], metal, 18)
    body(m); lens(m); grille(m)
    x, r, h = BUTTON; top = BASE + H                         # the button's collar
    turned(m, x, 0.0, [(r + 0.0022, top - 0.0004), (r + 0.0022, top + 0.0007), (r + 0.0014, top + 0.0011), (r + 0.0004, top + 0.0011)], metal, 18)
    return m


def make_button():
    m = Mesh(); x, r, h = BUTTON; top = BASE + H
    turned(m, x, 0.0, [(r, top - 0.0030), (r, top + h - 0.0006), (r - 0.0008, top + h)], red, 18)
    return m


def make_screen():
    """The face the live picture goes on. The graphics card draws a picture from its bottom row up, so the bottom of the face has
    v = 0, not 1 as a picture out of a file would need (the one it starts with is the same both ways up)."""
    m = Mesh(); w, h = SCREEN[0] / 2, SCREEN[1] / 2; z = -D / 2 - 0.0003
    m.face([m.add(p, (0, 0, -1), uv) for p, uv in (((-w, MID - h, z), (0, 0)), ((w, MID - h, z), (1, 0)), ((w, MID + h, z), (1, 1)), ((-w, MID + h, z), (0, 1)))])
    return m


# ---- the pictures ----

def picture():
    rng = np.random.default_rng(21); k = 2; s = PX * k
    im = Image.new("RGB", (s, s), (40, 41, 44)); d = ImageDraw.Draw(im); q = s // 4
    d.rectangle([2 * q, 0, s, q], fill=(23, 23, 25))              # rubber
    d.rectangle([2 * q, q, s, 2 * q], fill=(9, 9, 11))            # black glass
    d.rectangle([2 * q, 2 * q, 3 * q, 3 * q], fill=(104, 106, 111))   # metal
    d.rectangle([3 * q, 2 * q, s, 3 * q], fill=(205, 34, 22))     # the red button
    c, r = (q, 3 * q), int(0.245 * s)                             # the lens: rings of dark glass, a blue and a violet gleam
    d.rectangle([0, 2 * q, 2 * q, s], fill=(12, 12, 14))
    for f, col in ((1.0, (14, 14, 17)), (0.90, (20, 21, 27)), (0.78, (9, 10, 16)), (0.62, (16, 18, 34)), (0.50, (9, 10, 20)), (0.34, (4, 4, 8))):
        d.ellipse([c[0] - r * f, c[1] - r * f, c[0] + r * f, c[1] + r * f], fill=col)
    gleam = Image.new("RGB", (s, s), 0); g = ImageDraw.Draw(gleam)
    g.ellipse([c[0] - r * 0.62, c[1] - r * 0.66, c[0] - r * 0.02, c[1] - r * 0.20], fill=(74, 96, 150))
    g.ellipse([c[0] + r * 0.14, c[1] + r * 0.22, c[0] + r * 0.50, c[1] + r * 0.50], fill=(92, 46, 110))
    g.ellipse([c[0] - r * 0.40, c[1] - r * 0.50, c[0] - r * 0.24, c[1] - r * 0.36], fill=(225, 232, 245))
    im = Image.fromarray(np.clip(np.asarray(im).astype(np.int16) + np.asarray(gleam.filter(ImageFilter.GaussianBlur(r * 0.05))).astype(np.int16), 0, 255).astype(np.uint8))
    a = np.asarray(im.resize((PX, PX), Image.LANCZOS)).astype(np.float32)
    grain = np.asarray(Image.fromarray((rng.random((PX, PX)) * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(0.8))).astype(np.float32) - 127.5
    rough = np.zeros((PX, PX), np.float32); rough[:PX // 2, :PX // 2] = 0.11; rough[:PX // 4, PX // 2:] = 0.05; rough[PX // 2:3 * PX // 4, PX // 2:3 * PX // 4] = 0.06
    return Image.fromarray(np.clip(a + (grain * rough)[:, :, None], 0, 255).astype(np.uint8))


def standby():
    """What the screen shows until the game draws on it: a dark picture with a frame's corners."""
    w, h = 384, 216; im = Image.new("RGB", (w, h), (12, 13, 16)); d = ImageDraw.Draw(im)
    for x, y, sx, sy in ((24, 20, 1, 1), (w - 25, 20, -1, 1), (24, h - 21, 1, -1), (w - 25, h - 21, -1, -1)):
        d.line([(x, y), (x + sx * 34, y)], fill=(190, 194, 200), width=3); d.line([(x, y), (x, y + sy * 26)], fill=(190, 194, 200), width=3)
    return im


# ---- the shutter ----
RATE = 44100

def shutter(path):
    """Two dry clicks, the second one softer, with a little of the works between them."""
    rng = np.random.default_rng(3); t = np.arange(int(RATE * 0.19)) / RATE; out = np.zeros_like(t)
    def click(at, loud, tones):
        x = t - at; on = x >= 0; e = np.where(on, x, 0.0)
        noise = np.convolve(rng.standard_normal(len(t)), np.ones(5) / 5, "same")
        part = noise * np.exp(-e / 0.0035) * 1.3
        for hz, fall, a in tones: part += np.sin(2 * np.pi * hz * e) * np.exp(-e / fall) * a
        out[:] += np.where(on, part * np.minimum(1.0, e / 0.0003), 0.0) * loud
    click(0.004, 1.0, ((1850, 0.0050, 0.7), (640, 0.0110, 0.6), (3900, 0.0022, 0.5)))
    click(0.082, 0.62, ((1500, 0.0055, 0.7), (520, 0.0120, 0.6), (3300, 0.0025, 0.4)))
    works = np.convolve(rng.standard_normal(len(t)), np.ones(9) / 9, "same") * np.where((t > 0.018) & (t < 0.080), 0.10, 0.0)
    out += works
    out *= np.minimum(1.0, (t[-1] - t) / 0.01)
    with wave.open(path, "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes((out / np.max(np.abs(out)) * 0.62 * 32767).astype(np.int16).tobytes())


def write_csv(path, m, picture, about, glow=None):
    lines = ["; " + about, "; Made by vr-dev/tools/make_camera.py; metres: x right, y up as you look at its screen, z the way the lens looks.", "CreateMeshBuilder"]
    lines += ["AddVertex, %.6f, %.6f, %.6f, %.3f, %.3f, %.3f" % (*v, *n) for v, n in zip(m.v, m.n)]
    lines += ["AddFace, " + ", ".join(str(i) for i in f) for f in m.f]
    if glow: lines.append("SetEmissiveColor, %d, %d, %d" % glow)
    lines.append("LoadTexture, " + picture)
    lines += ["SetTextureCoordinates, %d, %.5f, %.5f" % (i, *uv) for i, uv in enumerate(m.t)]
    with open(path, "w", newline="\r\n") as f: f.write("\n".join(lines) + "\n")
    return sum(len(f) - 2 for f in m.f)


if __name__ == "__main__":
    here = os.path.dirname(os.path.abspath(__file__))
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "..", "..", "assets", "VrKit", "Common")
    n = [write_csv(os.path.join(out, "Camera.csv"), make_body(), "Camera.png", "The hand camera: grip, body, lens."),
         write_csv(os.path.join(out, "CameraButton.csv"), make_button(), "Camera.png", "The hand camera: the shutter button."),
         write_csv(os.path.join(out, "CameraScreen.csv"), make_screen(), "CameraScreen.png", "The hand camera: the screen.", (255, 255, 255))]
    picture().save(os.path.join(out, "Camera.png"), optimize=True)
    standby().save(os.path.join(out, "CameraScreen.png"), optimize=True)
    shutter(os.path.join(out, "CameraShutter.wav"))
    print("camera:", n, "triangles")
