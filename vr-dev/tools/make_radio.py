"""Makes the crew's handheld radio (assets/VrKit/Common/Radio*.csv, *.png, *.wav; VrRadio.cs, DESIGN §17.51).

Our own model, drawn here from nothing: a plain two-way radio about the size of the ones the crews carry (66 x 138 x 34 mm
without the aerial), with a big screen, a keypad, two knobs and the talk button on its left side. No maker's name, shape or
picture is copied, so it can be given away with the program.

  python vr-dev/tools/make_radio.py [output folder]

The radio's own coordinates, metres: x right and y up as you look at its front, z away from you into it (its front is at
-z). The origin is the middle of the part the hand goes round.

  Radio.csv         the body, keys, knobs, aerial and belt clip, with the light dark
  RadioTalk.csv     the talk button (it goes in, +x)
  RadioLight.csv    the light, lit
  RadioScreen.csv   the screen: one face, its picture is RadioScreen.png until the game draws on it
  RadioTalk.wav, RadioOver.wav   the blip when you start to talk, the hiss when you stop
"""
import math, os, sys, wave
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

# ---- the sizes ----
LOW_W, TOP_W, DEPTH = 0.060, 0.066, 0.034          # the part you hold, the head with the screen, front to back
BOTTOM, WAIST, SHOULDER, TOP = -0.058, -0.004, 0.003, 0.080
CORNER, BEVEL = 0.0075, 0.0030
FRONT = -DEPTH / 2
SCREEN = (-0.0265, 0.0275, 0.0265, 0.0695)         # left, bottom, right, top
LIGHT = (0.0265, 0.0750, 0.0022)                   # x, y, radius (on the front, beside the screen's top edge)
TALK = (0.0290, 0.0150, 0.0060)                    # the talk button's middle height, half height, half depth
PRESS = 0.0016                                     # how far it goes in (VrRadio.cs has the same)
AERIAL, KNOBS = -0.0205, ((0.0020, 0.0062, 0.0125), (0.0205, 0.0070, 0.0145))   # x; x, radius, height
PX = 1024                                          # the picture's side
FW, FH = 0.068, 0.140                              # what the picture's left half shows: the front, this wide and high
FPX = int(PX * FW / FH)


class Mesh:
    def __init__(self): self.v, self.n, self.t, self.f = [], [], [], []

    def add(self, p, n, uv):
        self.v.append(tuple(p)); self.n.append(tuple(n)); self.t.append(tuple(uv)); return len(self.v) - 1

    def face(self, idx):
        """Corners the way OpenBVE wants them: clockwise from outside, so the cross product points out like the normals."""
        a, b, c = (np.array(self.v[i]) for i in idx[:3])
        out = sum(np.array(self.n[i]) for i in idx)
        self.f.append(list(idx) if np.dot(np.cross(b - a, c - a), out) >= 0 else list(reversed(idx)))


def front_uv(x, y): return ((x + FW / 2) / FW * FPX / PX, 1.0 - (y - BOTTOM + 0.001) / FH)


PLAIN = (0.80, 0.30)                               # a bit of plain plastic in the picture
def plain_uv(a, b): return (PLAIN[0] + max(-0.17, min(0.17, a * 2.0)), PLAIN[1] + max(-0.2, min(0.2, b * 2.0)))


DARK = (0.80, 0.62)                                # plain black
def dark_uv(a, b): return (DARK[0] + max(-0.05, min(0.05, a)), DARK[1] + max(-0.05, min(0.05, b)))


def outline(w, d, r, seg=5):
    """A rounded rectangle (x, z) with its normals, all the way round."""
    pts = []
    for cx, cz, a0 in ((w / 2 - r, d / 2 - r, 0), (-w / 2 + r, d / 2 - r, 90), (-w / 2 + r, -d / 2 + r, 180), (w / 2 - r, -d / 2 + r, 270)):
        for i in range(seg + 1):
            a = math.radians(a0 + 90.0 * i / seg)
            pts.append((cx + r * math.cos(a), cz + r * math.sin(a), math.cos(a), math.sin(a)))
    return pts


def body(m):
    """The case: rounded outlines stacked from the bottom to the top, the head wider than what you hold."""
    levels = [(BOTTOM, LOW_W, BEVEL, -0.8), (BOTTOM + BEVEL * 0.3, LOW_W, BEVEL * 0.3, -0.45), (BOTTOM + BEVEL, LOW_W, 0, 0), (WAIST, LOW_W, 0, 0),
              (SHOULDER, TOP_W, 0, 0), (TOP - BEVEL, TOP_W, 0, 0), (TOP - BEVEL * 0.3, TOP_W, BEVEL * 0.3, 0.45), (TOP, TOP_W, BEVEL, 0.8)]
    rings = []
    for y, w, inset, ny in levels:
        ring = []
        for x, z, nx, nz in outline(w - 2 * inset, DEPTH - 2 * inset, CORNER - inset * 0.6):
            n = np.array([nx, ny, nz]); n = n / np.linalg.norm(n)
            ring.append((x, y, z, n))
        rings.append(ring)
    count = len(rings[0])
    for a, b in zip(rings, rings[1:]):
        for i in range(count):
            j = (i + 1) % count
            quad = [a[i], a[j], b[j], b[i]]
            front = all(q[3][2] < -0.70 for q in quad)     # the flat front carries the drawn picture, the rest plain plastic
            ids = [m.add(q[:3], q[3], front_uv(q[0], q[1]) if front else plain_uv(q[0] + q[2], q[1])) for q in quad]
            m.face(ids)
    for ring, ny in ((rings[0], -1.0), (rings[-1], 1.0)):  # bottom and top
        ids = [m.add(q[:3], (0, ny, 0), plain_uv(q[0], q[2])) for q in ring]
        m.face(ids if ny > 0 else list(reversed(ids)))


def box(m, x0, y0, x1, y1, z0, z1, uv, bevel=0.0006, side=None):
    """A raised key: its top (towards you, z1) a little smaller than its foot (z0), so the edges catch the light."""
    side = side or uv
    foot = [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]
    top = [(x0 + bevel, y0 + bevel), (x1 - bevel, y0 + bevel), (x1 - bevel, y1 - bevel), (x0 + bevel, y1 - bevel)]
    m.face([m.add((x, y, z1), (0, 0, -1), uv(x, y)) for x, y in top])
    for i, (nx, ny) in enumerate(((0, -1), (1, 0), (0, 1), (-1, 0))):
        j = (i + 1) % 4
        n = np.array([nx, ny, -0.6]); n = n / np.linalg.norm(n)
        m.face([m.add((*foot[i], z0), n, side(*foot[i])), m.add((*foot[j], z0), n, side(*foot[j])), m.add((*top[j], z1), n, side(*top[j])), m.add((*top[i], z1), n, side(*top[i]))])


def turned(m, x, z, profile, uv, sides=20, ridges=0, deep=0.0):
    """Something round about a line up from (x, z): (radius, height) from the bottom to the top; `ridges` for a knob's grip."""
    def ring(r, y):
        out = []
        for i in range(sides):
            a = 2 * math.pi * i / sides
            rr = r - (deep if ridges and i % 2 else 0.0) * (1.0 if r > 0.004 else 0.0)
            out.append((x + rr * math.cos(a), y, z + rr * math.sin(a), math.cos(a), math.sin(a)))
        return out
    for (r0, y0), (r1, y1) in zip(profile, profile[1:]):
        a, b = ring(r0, y0), ring(r1, y1)
        ny = (r0 - r1) / max(1e-6, math.hypot(r0 - r1, y1 - y0)); s = math.sqrt(max(0.0, 1 - ny * ny))
        for i in range(sides):
            j = (i + 1) % sides
            if ridges:                                     # flat facets, so the ridges show
                mid = 2 * math.pi * (i + 0.5) / sides + (0.55 if i % 2 else -0.55)
                ns = [(math.cos(mid) * s, ny, math.sin(mid) * s)] * 4
            else:
                ns = [(q[3] * s, ny, q[4] * s) for q in (a[i], a[j], b[j], b[i])]
            pts = [a[i], a[j], b[j], b[i]]
            if r1 < 1e-6: pts, ns = pts[:3], ns[:3]
            m.face([m.add(p[:3], n, uv(p[0] - x, p[1] - y0)) for p, n in zip(pts, ns)])
    r, y = profile[-1]
    if r > 1e-6: m.face([m.add(q[:3], (0, 1, 0), uv(q[0] - x, q[2] - z)) for q in ring(r, y)])


KEYS = [("1", "2", "3"), ("4", "5", "6"), ("7", "8", "9"), ("*", "0", "#")]
SMALL = {"2": "ABC", "3": "DEF", "4": "GHI", "5": "JKL", "6": "MNO", "7": "PQRS", "8": "TUV", "9": "WXYZ"}
KEY_W, KEY_H = 0.0135, 0.0068
def key_at(col, row): return (col - 1) * 0.0165, -0.0225 - row * 0.0086


SOFT = [(-0.0165, "MENU"), (0.0, "\u25b2"), (0.0165, "\u25bc")]
SOFT_Y = 0.0205


def light(m, grow, uv, z):
    """The light's little dome on the front."""
    x, y, r = LIGHT; r += grow; sides = 14
    rings = [(r, 0.0), (r * 0.72, r * 0.45), (0.0, r * 0.62)]
    for (r0, h0), (r1, h1) in zip(rings, rings[1:]):
        for i in range(sides):
            a, b = 2 * math.pi * i / sides, 2 * math.pi * (i + 1) / sides
            pts = [(r0, a, h0), (r0, b, h0), (r1, b, h1), (r1, a, h1)]
            if r1 < 1e-9: pts = pts[:3]
            ids = []
            for rr, an, h in pts:
                n = np.array([math.cos(an) * rr / r, math.sin(an) * rr / r, -(0.35 + h / r)]); n = n / np.linalg.norm(n)
                ids.append(m.add((x + rr * math.cos(an), y + rr * math.sin(an), z - h), n, uv(0, 0)))
            m.face(ids)


def make_body():
    m = Mesh()
    body(m)
    l, b, r, t = SCREEN; e = 0.0026; z = FRONT                 # the screen's raised frame, four bars with bevelled edges
    for x0, y0, x1, y1 in ((l - e, t, r + e, t + e), (l - e, b - e, r + e, b), (l - e, b, l, t), (r, b, r + e, t)):
        box(m, x0, y0, x1, y1, z, z - 0.0012, front_uv, 0.0004, dark_uv)
    for row, names in enumerate(KEYS):
        for col, _ in enumerate(names):
            x, y = key_at(col, row)
            box(m, x - KEY_W / 2, y - KEY_H / 2, x + KEY_W / 2, y + KEY_H / 2, z, z - 0.0011, front_uv, 0.0007, dark_uv)
    for x, _ in SOFT:
        box(m, x - KEY_W / 2, SOFT_Y - 0.0026, x + KEY_W / 2, SOFT_Y + 0.0026, z, z - 0.0009, front_uv, 0.0006, dark_uv)
    # aerial: a stubby foot and a rubber whip; two ridged knobs
    turned(m, AERIAL, 0.0, [(0.0072, TOP - 0.001), (0.0072, TOP + 0.007), (0.0056, TOP + 0.010)], dark_uv, 18)
    turned(m, AERIAL, 0.0, [(0.0048, TOP + 0.009), (0.0044, TOP + 0.050), (0.0036, TOP + 0.098), (0.0030, TOP + 0.1015), (0.0016, TOP + 0.1035), (0.0, TOP + 0.104)], dark_uv, 14)
    for x, r, h in KNOBS:
        turned(m, x, 0.0, [(r * 0.86, TOP - 0.001), (r * 0.86, TOP + 0.0018)], dark_uv, 18)
        turned(m, x, 0.0, [(r, TOP + 0.0018), (r, TOP + h - 0.0012), (r * 0.86, TOP + h)], dark_uv, 24, ridges=1, deep=0.0007)
        # the white mark on the knob's top, towards you
        w = 0.0006
        m.face([m.add((x + a, TOP + h + 0.0001, c), (0, 1, 0), (0.80, 0.80)) for a, c in ((-w, -r * 0.78), (w, -r * 0.78), (w, -r * 0.25), (-w, -r * 0.25))])
    # the rim round the talk button, a small side key over it, and the belt clip on the back
    x = -TOP_W / 2
    y, hy, hz = TALK
    side_box(m, x - 0.0010, x + 0.002, y - hy - 0.0016, y + hy + 0.0016, hz + 0.0016, 0.0005)
    side_box(m, x - 0.0014, x + 0.002, y + hy + 0.0036, y + hy + 0.0096, 0.0042, 0.0006)
    back = DEPTH / 2
    block(m, -0.0100, 0.0560, back - 0.001, 0.0100, 0.0700, back + 0.0052)
    block(m, -0.0095, 0.0300, back + 0.0032, 0.0095, 0.0700, back + 0.0054)
    light(m, 0.0, lambda a, b: (0.80, 0.90), FRONT)
    return m


def side_box(m, x_out, x_in, y0, y1, hz, bevel):
    """A raised pad on the left side (its top at x_out, facing -x)."""
    foot = [(y0, -hz), (y1, -hz), (y1, hz), (y0, hz)]
    top = [(y0 + bevel, -hz + bevel), (y1 - bevel, -hz + bevel), (y1 - bevel, hz - bevel), (y0 + bevel, hz - bevel)]
    m.face([m.add((x_out, y, z), (-1, 0, 0), dark_uv(z, y - y0)) for y, z in top])
    for i, (ny, nz) in enumerate(((0, -1), (1, 0), (0, 1), (-1, 0))):
        j = (i + 1) % 4
        n = np.array([-0.6, ny, nz]); n = n / np.linalg.norm(n)
        m.face([m.add((x_in, *foot[i]), n, dark_uv(0, 0)), m.add((x_in, *foot[j]), n, dark_uv(0, 0.02)), m.add((x_out, *top[j]), n, dark_uv(0.02, 0.02)), m.add((x_out, *top[i]), n, dark_uv(0.02, 0))])


def block(m, x0, y0, z0, x1, y1, z1):
    c = [(x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0), (x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)]
    for ids, n in (((0, 1, 2, 3), (0, 0, -1)), ((4, 5, 6, 7), (0, 0, 1)), ((0, 1, 5, 4), (0, -1, 0)), ((3, 2, 6, 7), (0, 1, 0)), ((0, 3, 7, 4), (-1, 0, 0)), ((1, 2, 6, 5), (1, 0, 0))):
        m.face([m.add(c[i], n, dark_uv(c[i][0], c[i][1] * 0.3)) for i in ids])


def make_talk():
    """The talk button: a rubber pad with rounded ends and three ribs, on the left side."""
    m = Mesh()
    y, hy, hz = TALK; x = -TOP_W / 2
    out, base, sides = x - 0.0034, x + 0.0010, 7
    ends = []
    for cy, a0 in ((y + hy - hz, 0.0), (y - hy + hz, 180.0)):   # a pill, seen from the side: round at the top and the bottom
        for i in range(sides + 1):
            a = math.radians(a0 + 180.0 * i / sides)
            ends.append((cy + hz * math.sin(a), hz * math.cos(a), math.sin(a), math.cos(a)))
    n = len(ends)
    levels = [(base, 0.0, 0.0), (out + 0.0010, 0.0, -0.5), (out, 0.0010, -0.9)]
    for (xa, ia, na), (xb, ib, nb) in zip(levels, levels[1:]):
        for i in range(n):
            j = (i + 1) % n
            ids = []
            for xx, ins, nn, q in ((xa, ia, na, ends[i]), (xa, ia, na, ends[j]), (xb, ib, nb, ends[j]), (xb, ib, nb, ends[i])):
                v = np.array([nn, q[2], q[3]]); v = v / np.linalg.norm(v)
                ids.append(m.add((xx, q[0] - q[2] * ins, q[1] - q[3] * ins), v, (0.80, 0.72)))
            m.face(ids)
    m.face([m.add((out, q[0] - q[2] * 0.0010, q[1] - q[3] * 0.0010), (-1, 0, 0), (0.80, 0.72)) for q in ends])
    for k in (-1, 0, 1):
        side_rib(m, out, y + k * 0.0042, hz * 0.62)
    return m


def side_rib(m, x, y, hz):
    h, w = 0.0005, 0.0007
    pts = [(x, y - w), (x - h, y), (x, y + w)]
    for (xa, ya), (xb, yb), ny in ((pts[0], pts[1], -0.8), (pts[1], pts[2], 0.8)):
        n = np.array([-0.6, ny, 0]); n = n / np.linalg.norm(n)
        m.face([m.add(p, n, (0.80, 0.72)) for p in ((xa, ya, -hz), (xa, ya, hz), (xb, yb, hz), (xb, yb, -hz))])


def make_light():
    m = Mesh(); light(m, 0.0002, lambda a, b: (0.80, 0.955), FRONT - 0.0001); return m


def make_screen():
    m = Mesh(); l, b, r, t = SCREEN; z = FRONT - 0.0002
    m.face([m.add(p, (0, 0, -1), uv) for p, uv in (((l, b, z), (0, 1)), ((r, b, z), (1, 1)), ((r, t, z), (1, 0)), ((l, t, z), (0, 0)))])
    return m


# ---- the pictures ----

def font(size, bold=False):
    for name in (("arialbd.ttf", "DejaVuSans-Bold.ttf") if bold else ("arial.ttf", "DejaVuSans.ttf")):
        try: return ImageFont.truetype(name, size)
        except OSError: pass
    return ImageFont.load_default()


def picture():
    k = 2; s = PX * k                                           # drawn twice as big, then made smaller, for smooth edges
    rng = np.random.default_rng(7)
    im = Image.new("RGB", (s, s), (44, 45, 48)); d = ImageDraw.Draw(im)
    def P(x, y): u, v = front_uv(x, y); return u * s, v * s
    def rect(x0, y0, x1, y1, fill, r=0.0):
        a, b = P(x0, y1), P(x1, y0); d.rounded_rectangle([a[0], a[1], b[0], b[1]], radius=r / FW * FPX * k, fill=fill)
    def text(x, y, t, size, fill, bold=False):
        f = font(int(size / FW * FPX * k), bold); a = P(x, y); d.text(a, t, font=f, fill=fill, anchor="mm")
    white, grey = (222, 224, 226), (150, 153, 158)
    rect(-0.0305, 0.0245, 0.0305, 0.0730, (26, 27, 29), 0.003)  # a darker field behind the screen and its frame
    l, b, r, t = SCREEN; e = 0.0026
    rect(l - e, b - e, r + e, t + e, (17, 17, 19), 0.0008)
    rect(l, b, r, t, (8, 12, 10))
    text(0.0195, 0.0751, "TX", 0.0026, grey, True)
    rect(-0.0270, -0.0158, 0.0270, 0.0152, (38, 39, 42), 0.002) # the speaker: rows of holes
    for iy in range(8):
        for ix in range(15 if iy % 2 == 0 else 14):
            x, y = (ix - (7 if iy % 2 == 0 else 6.5)) * 0.0034, 0.0124 - iy * 0.0036
            a = P(x, y); q = 0.00098 / FW * FPX * k
            d.ellipse([a[0] - q, a[1] - q, a[0] + q, a[1] + q], fill=(10, 10, 11))
    rect(-0.0275, -0.0535, 0.0275, -0.0178, (35, 36, 39), 0.002)
    for row, names in enumerate(KEYS):
        for col, name in enumerate(names):
            x, y = key_at(col, row)
            rect(x - KEY_W / 2, y - KEY_H / 2, x + KEY_W / 2, y + KEY_H / 2, (62, 64, 69), 0.0012)
            sm = SMALL.get(name)
            text(x - (0.0024 if sm else 0), y - (0.0008 if name == "*" else 0), name, 0.0052, white, True)
            if sm: text(x + 0.0026, y - 0.0003, sm, 0.0022, grey, True)
    for x, name in SOFT:
        rect(x - KEY_W / 2, SOFT_Y - 0.0026, x + KEY_W / 2, SOFT_Y + 0.0026, (62, 64, 69), 0.001)
        text(x, SOFT_Y, name, 0.0028 if len(name) > 1 else 0.0034, white, True)
    # the rest of the picture: plain plastic (left as it is), black rubber, the talk button's red-brown, white, the light dark and lit
    x0 = FPX * k + 8
    d.rectangle([x0, int(0.55 * s), s, int(0.69 * s)], fill=(24, 24, 26))
    d.rectangle([x0, int(0.69 * s), s, int(0.76 * s)], fill=(58, 60, 64))
    d.rectangle([x0, int(0.76 * s), s, int(0.85 * s)], fill=(225, 226, 228))
    d.rectangle([x0, int(0.85 * s), s, int(0.93 * s)], fill=(70, 14, 12))
    d.rectangle([x0, int(0.93 * s), s, s], fill=(255, 60, 40))
    im = im.resize((PX, PX), Image.LANCZOS)
    a = np.asarray(im).astype(np.float32)                       # the grain of moulded plastic, on the dark parts only
    grain = np.asarray(Image.fromarray((rng.random((PX, PX)) * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(0.7))).astype(np.float32) - 127.5
    dark = (a.max(axis=2) < 72) & (a.max(axis=2) > 30)
    a += (grain * 0.10 * dark)[:, :, None]
    return Image.fromarray(np.clip(a, 0, 255).astype(np.uint8))


def standby():
    """What the screen shows until the game draws on it."""
    w, h = 424, 336; im = Image.new("RGB", (w, h), (9, 20, 17)); d = ImageDraw.Draw(im)
    d.text((w / 2, h / 2), "RADIO", font=font(76, True), fill=(150, 235, 200), anchor="mm")
    return im


# ---- the sounds ----
RATE = 44100

def write_wav(path, a):
    with wave.open(path, "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes((np.clip(a, -1, 1) * 32767 * 0.8).astype(np.int16).tobytes())


def small_speaker(a):
    """As it comes out of a small speaker: nothing below 400 Hz or above 3600."""
    f = np.fft.rfft(a, len(a) * 2); hz = np.fft.rfftfreq(len(a) * 2, 1 / RATE)
    f *= np.clip((hz - 250) / 250, 0, 1) * np.clip((4200 - hz) / 900, 0, 1)
    return np.fft.irfft(f)[:len(a)]


def sounds(folder):
    t = np.arange(int(RATE * 0.16)) / RATE                      # you start to talk: a short double blip
    blip = np.zeros_like(t)
    for start, hz in ((0.012, 1180.0), (0.078, 1180.0)):
        x = t - start; on = (x > 0) & (x < 0.045)
        blip[on] += np.sin(2 * np.pi * hz * x[on]) * np.minimum(1, np.minimum(x[on] / 0.004, (0.045 - x[on]) / 0.006))
    write_wav(os.path.join(folder, "RadioTalk.wav"), small_speaker(blip) * 0.45)
    t = np.arange(int(RATE * 0.26)) / RATE                      # you stop: the hiss of the open channel, cut off
    noise = np.random.default_rng(11).standard_normal(len(t))
    env = np.minimum(1, t / 0.006) * np.where(t < 0.15, 1.0, np.exp(-(t - 0.15) / 0.012))
    hiss = small_speaker(noise * env); hiss /= np.max(np.abs(hiss)) + 1e-9
    write_wav(os.path.join(folder, "RadioOver.wav"), hiss * 0.5)


def write_csv(path, m, picture, about, glow=None):
    lines = ["; " + about, "; Made by vr-dev/tools/make_radio.py; metres, seen from its front: x right, y up, z into it.", "CreateMeshBuilder"]
    lines += ["AddVertex, %.6f, %.6f, %.6f, %.3f, %.3f, %.3f" % (*v, *n) for v, n in zip(m.v, m.n)]
    lines += ["AddFace, " + ", ".join(str(i) for i in f) for f in m.f]
    if glow: lines.append("SetEmissiveColor, %d, %d, %d" % glow)
    lines.append("LoadTexture, " + picture)
    lines += ["SetTextureCoordinates, %d, %.5f, %.5f" % (i, *uv) for i, uv in enumerate(m.t)]
    with open(path, "w", newline="\r\n") as f: f.write("\n".join(lines) + "\n")
    return sum(len(f) - 2 for f in m.f)


def parts(): return {"Radio": make_body(), "RadioTalk": make_talk(), "RadioLight": make_light(), "RadioScreen": make_screen()}


if __name__ == "__main__":
    here = os.path.dirname(os.path.abspath(__file__))
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "..", "..", "assets", "VrKit", "Common")
    p = parts()
    n = [write_csv(os.path.join(out, "Radio.csv"), p["Radio"], "Radio.png", "The crew's radio: body, keys, knobs, aerial, clip."),
         write_csv(os.path.join(out, "RadioTalk.csv"), p["RadioTalk"], "Radio.png", "The crew's radio: the talk button."),
         write_csv(os.path.join(out, "RadioLight.csv"), p["RadioLight"], "Radio.png", "The crew's radio: the light, lit.", (255, 40, 20)),
         write_csv(os.path.join(out, "RadioScreen.csv"), p["RadioScreen"], "RadioScreen.png", "The crew's radio: the screen.", (255, 255, 255))]
    picture().save(os.path.join(out, "Radio.png"), optimize=True)
    standby().save(os.path.join(out, "RadioScreen.png"), optimize=True)
    sounds(out)
    print("radio:", n, "triangles")
