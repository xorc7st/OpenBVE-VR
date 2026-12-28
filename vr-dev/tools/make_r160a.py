"""Makes the models of the R160A's kit (assets/VrKit/R160A Alstom FIND System/, DESIGN §17.58): MasterController.*, BackWall.*.

That train's cab only has it painted on its photos, pulled back to EMERGENCY. This is our own model of it, drawn from nothing: a
black grip lying fore and aft on a chrome stem, about 10 cm long and 27 mm thick, the size the photos show. No picture of the
train's makers is copied.

  python vr-dev/tools/make_r160a.py [output folder]

BackWall is the panel left of the cab's door, behind you: that cab has a plain black block there, never seen from a desktop seat.

Metres, as it stands in COAST: y up, z forwards, the origin is the shaft it turns on. The real one's shaft is 10 cm under the slot;
the cab's model has a flat plate there where the real console falls away behind, so here it's 20 cm under it (the grip would go
into the plate at EMERGENCY otherwise). The angles are the ones that take the stem to the photo's own marks along the slot.
"""
import math, os, sys
import numpy as np
from PIL import Image, ImageFilter
from make_radio import Mesh, write_csv

DEPTH, HIGH = 0.200, 0.060                  # from the shaft up to the slot's plate; from there up to the grip's middle
R = DEPTH + HIGH
GRIP, LONG = 0.0135, 0.105                  # the grip's radius and length
STEM = (0.0033, 0.0062)                     # the stem's half widths: across, along
FOOT = 0.182                                # where the stem starts (never seen: under the plate)
# the marks on the console, by how far along the slot they are from COAST (m)
ALONG = {"P3": 0.0617, "P1": 0.0118, "B1": -0.0118, "B5": -0.0731, "EMER": -0.0941}
SIDES = 28


def black(turn, along): return (0.02 + 0.46 * (turn % 1.0), 0.03 + 0.44 * along)
def chrome(turn, along): return (0.52 + 0.46 * (turn % 1.0), 0.03 + 0.94 * along)
def end(a, b): return (0.25 + 0.2 * a, 0.75 + 0.2 * b)


def around(m, profile, uv, middle):
    """Something round about a line along z at the height `middle`: (radius, z) from the back to the front."""
    z0, z1 = profile[0][1], profile[-1][1]
    for (ra, za), (rb, zb) in zip(profile, profile[1:]):
        d = math.hypot(rb - ra, zb - za) or 1.0
        nr, nz = (zb - za) / d, (ra - rb) / d
        for i in range(SIDES):
            pts = []
            for r, z, q in ((ra, za, i), (ra, za, i + 1), (rb, zb, i + 1), (rb, zb, i)):
                a = 2 * math.pi * q / SIDES
                n = (math.sin(a) * nr, math.cos(a) * nr, nz)
                pts.append(((r * math.sin(a), middle + r * math.cos(a), z), n, uv(q / SIDES - (1e-6 if q == SIDES else 0), (z - z0) / ((z1 - z0) or 1.0))))
            if rb < 1e-6: pts = pts[:3]
            if ra < 1e-6: pts = [pts[0], pts[2], pts[3]]
            m.face([m.add(*p) for p in pts])


def disc(m, r, z, middle, nz, size=1.0):
    m.face([m.add((r * math.sin(a), middle + r * math.cos(a), z), (0, 0, nz), end(size * math.sin(a), size * math.cos(a))) for a in (2 * math.pi * i / SIDES for i in range(SIDES))])


def lever():
    m = Mesh()
    b, f = -LONG / 2, LONG / 2
    # the grip: a little thinner towards its ends, the back one rounded over, the front one an open tube
    around(m, [(0.0098, b), (0.0112, b + 0.0010), (0.0122, b + 0.0180), (GRIP, b + 0.0215), (GRIP, f - 0.0260), (0.0126, f - 0.0225), (0.0120, f - 0.0012), (0.0112, f)], black, R)
    disc(m, 0.0098, b, R, -1.0)
    around(m, [(0.0112, f), (0.0080, f)], lambda t, a: (0.02 + 0.46 * t, 0.485), R)                       # its rim
    m2 = Mesh()                                                                                          # and inside it
    around(m2, [(0.0080, f), (0.0076, f - 0.0100)], lambda t, a: (0.02 + 0.46 * t, 0.47), R)
    base = len(m.v)
    m.v += m2.v; m.n += [(-n[0], -n[1], 0.0) for n in m2.n]; m.t += [(0.03, 0.97)] * len(m2.t)
    m.f += [[base + i for i in reversed(q)] for q in m2.f]
    m.face([m.add((0.0077 * math.sin(a), R + 0.0077 * math.cos(a), f - 0.0095), (0, 0, 1), (0.03, 0.97)) for a in (2 * math.pi * i / SIDES for i in range(SIDES))])
    # the stem: a flat bar with round edges, wider where it goes into the grip
    levels = [(FOOT, 1.25), (DEPTH + 0.012, 1.15), (DEPTH + 0.026, 1.0), (R - GRIP - 0.0050, 1.0), (R - GRIP + 0.0030, 1.45)]
    n = 16
    for (ya, sa), (yb, sb) in zip(levels, levels[1:]):
        for i in range(n):
            pts = []
            for y, s, q in ((ya, sa, i), (ya, sa, i + 1), (yb, sb, i + 1), (yb, sb, i)):
                a = 2 * math.pi * q / n
                nx, nz = math.sin(a) / STEM[0], math.cos(a) / STEM[1]; l = math.hypot(nx, nz)
                pts.append(((STEM[0] * s * math.sin(a), y, STEM[1] * s * math.cos(a)), (nx / l, 0.0, nz / l), chrome(q / n - (1e-6 if q == n else 0), (y - FOOT) / (R - FOOT))))
            m.face([m.add(*p) for p in pts])
    return m


def picture():
    """Left: the black plastic, once round (the top is at the edges, where the cab's lamps catch it). Right: the chrome."""
    px = 256; rng = np.random.default_rng(160)
    im = np.zeros((px, px, 3), float)
    u = (np.arange(px) + 0.5) / px
    t = np.clip((u - 0.02) / 0.46, 0, 1)
    shine = 17 + 62 * np.exp(-((t - 0.90) / 0.030) ** 2) + 18 * np.exp(-((t - 0.90) / 0.10) ** 2) + 14 * np.exp(-((t - 0.30) / 0.06) ** 2)
    im[:, :128] = shine[:128][None, :, None] * np.array([1.0, 1.0, 1.02])
    im[128:, :128] = 30                                             # its back end, and the dark inside of its front one
    im[236:, :24] = 4
    c = np.clip((u - 0.52) / 0.46, 0, 1)
    steel = 118 + 70 * np.cos(2 * np.pi * (c * 2 - 0.15)) + 42 * np.cos(2 * np.pi * (c * 5 + 0.2))
    im[:, 128:] = steel[128:][None, :, None] * np.array([1.0, 0.985, 0.95])
    im += rng.normal(0, 1.6, (px, px, 1))
    return Image.fromarray(np.clip(im, 0, 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(0.6))


WALL = (-1.152, -0.2485, 1.045, 3.205, 7.3265, 7.2255)     # left, right, bottom, top, front, and how far back its side goes (the cab part's)


def back_wall():
    m = Mesh(); l, r, b, t, f, k = WALL
    m.face([m.add(p, (0, 0, 1), uv) for p, uv in (((l, b, f), (0.9, 1.0)), ((l, t, f), (0.9, 0.0)), ((r, t, f), (0.0, 0.0)), ((r, b, f), (0.0, 1.0)))])
    m.face([m.add(p, (1, 0, 0), uv) for p, uv in (((r, b, f), (0.9, 1.0)), ((r, t, f), (0.9, 0.0)), ((r, t, k), (1.0, 0.0)), ((r, b, k), (1.0, 1.0)))])
    return m


def wall_picture():
    """Grey painted steel, as the cab's other walls: a locker's door above, a plain sheet below, screws, a kick plate."""
    w, h = 480, 1024; px = h / (WALL[3] - WALL[2]); wide = 0.9 * w
    rng = np.random.default_rng(161)
    y, x = np.mgrid[0:h, 0:w].astype(float)
    light = 150 + 14 * np.exp(-((y - 260) / 420) ** 2) - 22 * (y / h) ** 2 + 5 * np.sin(x / wide * np.pi)
    def seam(x0, y0, x1, y1, r=16):
        """A sheet's edge with round corners: a dark line, lit along its lower side."""
        nonlocal light
        dx, dy = np.maximum(np.maximum(x0 + r - x, x - x1 + r), 0), np.maximum(np.maximum(y0 + r - y, y - y1 + r), 0)
        inside = np.minimum(np.minimum(x - x0, x1 - x), np.minimum(y - y0, y1 - y))
        d = np.where((dx > 0) & (dy > 0), r - np.hypot(dx, dy), inside)
        light = light - 88 * np.exp(-(d / 1.5) ** 2) + 20 * np.exp(-((d - 3.2) / 1.4) ** 2)
        return d > 0
    def screw(cx, cy, r=5.0):
        nonlocal light
        d = np.hypot(x - cx, y - cy)
        light = np.where(d < r, 118 + 5.5 * (cy - y) + 4 * (cx - x), light) - 46 * np.exp(-((d - r - 0.6) / 1.1) ** 2)
        light = light - 70 * ((np.abs(y - cy) < 0.9) & (d < r * 0.62) | (np.abs(x - cx) < 0.9) & (d < r * 0.62))
    seam(26, 60, wide - 26, 470)
    for cy in (110, 265, 420):                                     # its hinges, and the square lock across from them
        light = np.where((np.abs(x - (wide - 24)) < 7) & (np.abs(y - cy) < 26), 128 + 14 * np.sin(y * 0.9), light)
    lock = seam(44, 246, 78, 282, 4)
    light = np.where(lock & (np.hypot(x - 61, y - 264) < 5), 24, light)
    seam(12, 500, wide - 12, 842, 6)
    for cx in (28, wide / 2, wide - 28):
        for cy in (516, 826): screw(cx, cy)
    kick = y > 856
    light = np.where(kick, 112 + 12 * np.sin(y * 0.7) * 0.3 + rng.normal(0, 3.2, (h, 1)), light)
    light = light - 60 * np.exp(-((y - 856) / 1.6) ** 2)
    for cx in (28, wide / 2, wide - 28): screw(cx, 878, 4.2)
    light = light + rng.normal(0, 1.9, (h, w)) - 16 * np.exp(-((h - y) / 26) ** 2)
    im = light[:, :, None] * np.where(kick[:, :, None], np.array([[[0.97, 0.95, 0.90]]]), np.array([[[0.955, 0.945, 0.88]]]))
    return Image.fromarray(np.clip(im, 0, 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(0.5))


def main(out):
    path = os.path.join(out, "BackWall.csv")
    write_csv(path, back_wall(), "BackWall.png", "The R160A's cab: the panel left of the door behind you.")
    text = open(path, newline="").read().replace("; Made by vr-dev/tools/make_radio.py; metres, seen from its front: x right, y up, z into it.", "; Made by vr-dev/tools/make_r160a.py; metres, the cab part's own places.")
    open(path, "w", newline="").write(text)
    wall_picture().save(os.path.join(out, "BackWall.png"), optimize=True)
    angle = {k: math.atan2(v, DEPTH) for k, v in ALONG.items()}
    power, brake = (angle["P3"] - angle["P1"]) / 2, (angle["B5"] - angle["B1"]) / 4
    n = write_csv(os.path.join(out, "MasterController.csv"), lever(), "MasterController.png", "The R160A's master controller: the grip on its stem.")
    path = os.path.join(out, "MasterController.csv")
    text = open(path, newline="").read().replace("; Made by vr-dev/tools/make_radio.py; metres, seen from its front: x right, y up, z into it.", "; Made by vr-dev/tools/make_r160a.py; metres, as it stands in COAST: y up, z forwards, the origin is its shaft.")
    open(path, "w", newline="").write(text)
    picture().save(os.path.join(out, "MasterController.png"), optimize=True)
    lines = ["; OpenBVE VR kit: the R160A's master controller (made by vr-dev/tools/make_r160a.py). The cab only has it painted.",
             "; Its shaft is the origin; forwards is power: MAX PWR, MIN PWR, COAST, MIN BRK .. FS BRK, EMER at the photo's own marks.", "[Object]", "States = MasterController.csv",
             "; The grip lies fore and aft; a hand turns it across, to the left, before it moves (vr.xml's <Handle turn=\"40\">).",
             "RotateXDirection = 0, 1, 0", "RotateXFunction = 0 - 1.5708 * vrstate[40]", "RotateYDirection = 1, 0, 0",
             "RotateYFunction = if[emergencyBrake == 1, 0 - %.4f, if[brakeNotch > 0, 0 - %.4f - (brakeNotch - 1) * %.4f, if[powerNotch > 0, %.4f + (powerNotch - 1) * %.4f, 0]]]" % (-angle["EMER"], -angle["B1"], -brake, angle["P1"], power),
             "RotateYDamping = 24, 0.8"]
    with open(os.path.join(out, "MasterController.animated"), "w", newline="\r\n") as f: f.write("\n".join(lines) + "\n")
    # the lowest the grip comes over the plate, back in EMERGENCY
    a = -angle["EMER"]; low = R * math.cos(a) - LONG / 2 * math.sin(a) - 0.0112 * math.cos(a) - DEPTH
    print("%s faces; %s; %.0f mm over the plate at its lowest" % (n, ", ".join("%s %.1f deg" % (k, math.degrees(v)) for k, v in angle.items()), low * 1000))


if __name__ == "__main__":
    here = os.path.dirname(os.path.abspath(__file__))
    main(sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "..", "..", "assets", "VrKit", "R160A Alstom FIND System"))
