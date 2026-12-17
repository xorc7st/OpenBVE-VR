"""build.py SPEC.json [--overlay OUT.png]

Builds a 3D, clickable cab panel from a photo of it, for OpenBVE VR (DESIGN §17.19):
  - a CSV model (OpenBVE's CSV object format) in the cab's own coordinates: the photo on a flat plate, raised button
    caps in chrome bezels, lamp lenses, screw heads (the key switch is modelled by the game), each cap and lens textured
    with its own patch of the photo so it looks as the photo does;
  - the lines for the train's vr.xml: an <Attach> for the model, a <Button> or <Lamp> for each item (lifted out of the
    model by the game at load, so they move and light), and a <DoorPanel> for the keyhole;
  - with --overlay, the photo with every item drawn on it (to check the picks before building).

The spec (JSON; pixels are the photo's, x right and y down from its top-left corner):
{
  "name": "R142 left door panel",
  "photo": "path/to/photo.png",            # read; copied next to the model as "texture"
  "texture": "LeftDoorPanel.png",          # the copy's file name (in the model's folder)
  "out": "path/to/LeftDoorPanel.csv",      # the model; the vr.xml lines go to the same name + ".vr.xml"
  "frame": {                               # where the photo goes in the cab
    "anchor_px": [293, 1220],              #   this photo pixel ...
    "anchor": [-1.196, 2.62, 7.0865],      #   ... lands here (cab coordinates, metres; the plate's front face)
    "right": [0, 0, 1],                    #   the photo's +x in the cab (as you look at the panel; R142 left wall: +z)
    "normal": [1, 0, 0],                   #   the way the panel faces (into the cab)
    "up": [0, 1, 0],                       #   the photo's -y (up) in the cab
    "mm_per_px": 0.3625                    #   its scale (one scale both ways, so round buttons stay round)
  },
  "plate": {                               # the panel's box: its front face, in the frame (metres from the anchor)
    "left": -0.1055, "right": 0.1055, "bottom": -0.312, "top": 0.525,
    "depth": 0.029,                        #   how far back its sides go
    "fill": [214, 214, 210],               #   colour where the plate is bigger than the photo ("auto": sampled)
    "crop_px": [0, 0, 582, 1690]           #   optional: only this part of the photo goes on the plate
  },
  "items": [
    {"kind": "lamp",    "name": "left ZONE LIGHT", "px": [136, 911], "r_px": 36, "control": 60, "light": "doorsleft", "color": [255, 50, 35]},
    {"kind": "button",  "name": "left OPEN", "px": [135.6, 1399], "r_px": 33, "bezel_px": 38, "control": 50, "action": "Door:OpenLeft"},
    {"kind": "keyhole", "name": "keyhole", "px": [293, 1220], "plate_px": [222, 1142, 361, 1287], "disc_px": [291.5, 1215], "disc_r_px": 66},
    {"kind": "screw",   "px": [540, 330], "r_px": 11}
  ],
  "button": {"height": 0.0045, "bezel": 0.006, "travel": 0.004},  # optional defaults: the cap's height, the bezel's
                                                                  # (a tube the cap sits in) and how far it's pushed
  "lamp": {"height": 0.005}
}
List the items in the order the game should test them: each OPEN followed by its own side's CLOSE (the self-test
expects the doors shut again before the next OPEN).
Button extras: "mode": "hold", "latch": "true", "lamp": "<light>" (a lit cap), "keyed": true/false (the default:
true for buttons within keyreach of a keyhole: the game decides that from the <DoorPanel> line).
"""
import argparse, json, math, os, shutil, sys
from PIL import Image, ImageDraw

SEG = 32


def v_add(a, b): return [a[i] + b[i] for i in range(3)]
def v_sub(a, b): return [a[i] - b[i] for i in range(3)]
def v_mul(a, s): return [a[i] * s for i in range(3)]
def v_cross(a, b): return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]
def v_norm(a):
    n = math.sqrt(sum(c * c for c in a))
    return [c / n for c in a]


class Frame:
    def __init__(self, f, photo_w, photo_h):
        self.apx = f['anchor_px']
        self.anchor = f['anchor']
        self.r = v_norm(f['right'])
        u = f['up']
        u = v_sub(u, v_mul(self.r, sum(u[i] * self.r[i] for i in range(3))))
        self.u = v_norm(u)
        # the plate's normal, towards the viewer: up x right in a cab model's coordinates (the game shows them with z
        # flipped, so a photo reads the right way round with its right along the model's... as find_texture.py says).
        # "normal" in the spec overrides it.
        self.n = v_norm(f['normal']) if 'normal' in f else v_norm(v_cross(self.u, self.r))
        self.s = f['mm_per_px'] / 1000.0
        self.W, self.H = photo_w, photo_h

    def ab(self, px, py):
        """photo pixel -> metres right and up of the anchor"""
        return ((px - self.apx[0]) * self.s, (self.apx[1] - py) * self.s)

    def px(self, a, b):
        return (self.apx[0] + a / self.s, self.apx[1] - b / self.s)

    def p(self, a, b, out=0.0):
        """metres right, up and out (towards the viewer) of the anchor -> cab coordinates"""
        return v_add(v_add(v_add(self.anchor, v_mul(self.r, a)), v_mul(self.u, b)), v_mul(self.n, out))

    def uv(self, px, py):
        return (px / self.W, py / self.H)


class Csv:
    def __init__(self):
        self.lines = []

    def mesh(self, verts, faces, texture=None, uvs=None, color=(255, 255, 255), emissive=None):
        """verts: [(pos, normal)], faces: [[i, ...]] (drawn both sides)"""
        L = self.lines
        L.append('CreateMeshBuilder')
        for p, n in verts:
            L.append('AddVertex, %.5f, %.5f, %.5f, %.4f, %.4f, %.4f' % (p[0], p[1], p[2], n[0], n[1], n[2]))
        for f in faces:
            L.append('AddFace2, ' + ', '.join(str(i) for i in f))
        L.append('SetColor, %d, %d, %d' % tuple(int(c) for c in color))
        if emissive is not None:
            L.append('SetEmissiveColor, %d, %d, %d' % tuple(int(c) for c in emissive))
        if texture:
            L.append('LoadTexture, ' + texture)
            for i, (u, v) in enumerate(uvs):
                L.append('SetTextureCoordinates, %d, %.5f, %.5f' % (i, u, v))
        L.append('')

    def text(self):
        return '\r\n'.join(self.lines) + '\r\n'


def sample(im, px, py, r):
    """the photo's mean colour in a ring of radius r round (px, py)"""
    tot = [0, 0, 0]; n = 0
    for k in range(24):
        a = 2 * math.pi * k / 24
        x, y = int(px + r * math.cos(a)), int(py + r * math.sin(a))
        if 0 <= x < im.width and 0 <= y < im.height:
            c = im.getpixel((x, y)); tot = [tot[i] + c[i] for i in range(3)]; n += 1
    return [t / max(1, n) for t in tot]


def disc(csv, fr, tex, cx_px, cy_px, r, h, base, side_color, top_tex=True, color=(255, 255, 255), emissive=None, dome=0.0):
    """A cylinder standing out of the plate: its base `base` metres out, `h` tall, radius r (metres), its top face
    textured with the photo's patch under it. dome: the top rises this much more in the middle (a lens)."""
    a0, b0 = fr.ab(cx_px, cy_px)
    # top
    verts, uvs, faces = [], [], []
    rings = 3 if dome > 0 else 1
    verts.append((fr.p(a0, b0, base + h + dome), fr.n)); uvs.append(fr.uv(cx_px, cy_px))
    for ring in range(1, rings + 1):
        t = ring / rings
        for k in range(SEG):
            ang = 2 * math.pi * k / SEG
            a, b = a0 + r * t * math.cos(ang), b0 + r * t * math.sin(ang)
            z = base + h + dome * (1 - t * t)
            nrm = fr.n if dome == 0 else v_norm(v_add(v_mul(fr.n, 1.0), v_add(v_mul(fr.r, math.cos(ang) * t * 0.6), v_mul(fr.u, math.sin(ang) * t * 0.6))))
            verts.append((fr.p(a, b, z), nrm))
            uvs.append(fr.uv(*fr.px(a, b)))
    for k in range(SEG):
        faces.append([0, 1 + k, 1 + (k + 1) % SEG])
    for ring in range(1, rings):
        o0, o1 = 1 + (ring - 1) * SEG, 1 + ring * SEG
        for k in range(SEG):
            faces.append([o0 + k, o1 + k, o1 + (k + 1) % SEG, o0 + (k + 1) % SEG])
    csv.mesh(verts, faces, tex if top_tex else None, uvs if top_tex else None, color=color, emissive=emissive)
    # side
    verts, faces = [], []
    for k in range(SEG):
        ang = 2 * math.pi * k / SEG
        a, b = a0 + r * math.cos(ang), b0 + r * math.sin(ang)
        nrm = v_norm(v_add(v_mul(fr.r, math.cos(ang)), v_mul(fr.u, math.sin(ang))))
        verts.append((fr.p(a, b, base), nrm)); verts.append((fr.p(a, b, base + h), nrm))
    for k in range(SEG):
        j = (k + 1) % SEG
        faces.append([2 * k, 2 * k + 1, 2 * j + 1, 2 * j])
    csv.mesh(verts, faces, color=side_color)


def ring(csv, fr, cx_px, cy_px, r0, r1, h, color, inner_wall=False):
    """A flat ring (a bezel) h out of the plate, with its outer wall (and its inner one: a tube the cap sits in)."""
    a0, b0 = fr.ab(cx_px, cy_px)
    verts, faces = [], []
    for k in range(SEG):
        ang = 2 * math.pi * k / SEG
        c, s = math.cos(ang), math.sin(ang)
        verts.append((fr.p(a0 + r0 * c, b0 + r0 * s, h), fr.n)); verts.append((fr.p(a0 + r1 * c, b0 + r1 * s, h), fr.n))
    for k in range(SEG):
        j = (k + 1) % SEG
        faces.append([2 * k, 2 * k + 1, 2 * j + 1, 2 * j])
    csv.mesh(verts, faces, color=color)
    verts, faces = [], []
    for k in range(SEG):
        ang = 2 * math.pi * k / SEG
        nrm = v_norm(v_add(v_mul(fr.r, math.cos(ang)), v_mul(fr.u, math.sin(ang))))
        a, b = a0 + r1 * math.cos(ang), b0 + r1 * math.sin(ang)
        verts.append((fr.p(a, b, 0.0), nrm)); verts.append((fr.p(a, b, h), nrm))
    for k in range(SEG):
        j = (k + 1) % SEG
        faces.append([2 * k, 2 * k + 1, 2 * j + 1, 2 * j])
    csv.mesh(verts, faces, color=[c * 0.8 for c in color])
    if inner_wall:
        verts, faces = [], []
        for k in range(SEG):
            ang = 2 * math.pi * k / SEG
            nrm = v_norm(v_add(v_mul(fr.r, -math.cos(ang)), v_mul(fr.u, -math.sin(ang))))
            a, b = a0 + r0 * math.cos(ang), b0 + r0 * math.sin(ang)
            verts.append((fr.p(a, b, 0.0), nrm)); verts.append((fr.p(a, b, h), nrm))
        for k in range(SEG):
            j = (k + 1) % SEG
            faces.append([2 * k, 2 * k + 1, 2 * j + 1, 2 * j])
        csv.mesh(verts, faces, color=[c * 0.55 for c in color])


def cap(csv, fr, tex, cx_px, cy_px, r, h):
    """A button's cap: a disc h out of the plate, textured with the photo under it (the game lifts it out and pushes it
    in; it sits inside its bezel's tube, as on the real panel, with no wall of its own to show)."""
    a0, b0 = fr.ab(cx_px, cy_px)
    verts, uvs, faces = [(fr.p(a0, b0, h), fr.n)], [fr.uv(cx_px, cy_px)], []
    for k in range(SEG):
        ang = 2 * math.pi * k / SEG
        a, b = a0 + r * math.cos(ang), b0 + r * math.sin(ang)
        verts.append((fr.p(a, b, h), fr.n)); uvs.append(fr.uv(*fr.px(a, b)))
    for k in range(SEG):
        faces.append([0, 1 + k, 1 + (k + 1) % SEG])
    csv.mesh(verts, faces, tex, uvs)


def box_on(csv, fr, tex, x0, y0, x1, y1, base, h, side_color):
    """A raised square plate (photo pixels x0..x1, y0..y1) base..base+h out, its face textured."""
    a0, b1 = fr.ab(x0, y0); a1, b0 = fr.ab(x1, y1)
    pts = [(a0, b0), (a1, b0), (a1, b1), (a0, b1)]
    verts = [(fr.p(a, b, base + h), fr.n) for a, b in pts]
    uvs = [fr.uv(*fr.px(a, b)) for a, b in pts]
    csv.mesh(verts, [[0, 1, 2, 3]], tex, uvs)
    verts, faces = [], []
    for i in range(4):
        a, b = pts[i]; c, d = pts[(i + 1) % 4]
        mid = ((a + c) / 2 - (a0 + a1) / 2, (b + d) / 2 - (b0 + b1) / 2)
        nrm = v_norm(v_add(v_mul(fr.r, mid[0]), v_mul(fr.u, mid[1])))
        k = len(verts)
        verts += [(fr.p(a, b, base), nrm), (fr.p(c, d, base), nrm), (fr.p(c, d, base + h), nrm), (fr.p(a, b, base + h), nrm)]
        faces.append([k, k + 1, k + 2, k + 3])
    csv.mesh(verts, faces, color=side_color)


def plate(csv, fr, tex, P, fill):
    """The panel's front face: the photo where it reaches, plain `fill` round it; and its sides."""
    L, R, B, T = P['left'], P['right'], P['bottom'], P['top']
    # the photo's own rectangle in the frame, clipped to the plate
    cx0, cy0, cx1, cy1 = P.get('crop_px', [0, 0, fr.W, fr.H])
    pa0, pb1 = fr.ab(cx0, cy0); pa1, pb0 = fr.ab(cx1, cy1)
    ia0, ia1, ib0, ib1 = max(L, pa0), min(R, pa1), max(B, pb0), min(T, pb1)
    if ia1 > ia0 and ib1 > ib0:
        pts = [(ia0, ib0), (ia1, ib0), (ia1, ib1), (ia0, ib1)]
        csv.mesh([(fr.p(a, b), fr.n) for a, b in pts], [[0, 1, 2, 3]], tex, [fr.uv(*fr.px(a, b)) for a, b in pts])
        strips = [(L, B, R, ib0), (L, ib1, R, T), (L, ib0, ia0, ib1), (ia1, ib0, R, ib1)]
    else:
        strips = [(L, B, R, T)]
    for a0, b0, a1, b1 in strips:
        if a1 - a0 > 1e-5 and b1 - b0 > 1e-5:
            pts = [(a0, b0), (a1, b0), (a1, b1), (a0, b1)]
            csv.mesh([(fr.p(a, b), fr.n) for a, b in pts], [[0, 1, 2, 3]], color=fill)
    # sides, back to depth
    d = P.get('depth', 0.02)
    corners = [(L, B), (R, B), (R, T), (L, T)]
    verts, faces = [], []
    for i in range(4):
        a, b = corners[i]; c, e = corners[(i + 1) % 4]
        mid = ((a + c) / 2 - (L + R) / 2, (b + e) / 2 - (B + T) / 2)
        nrm = v_norm(v_add(v_mul(fr.r, mid[0]), v_mul(fr.u, mid[1])))
        k = len(verts)
        verts += [(fr.p(a, b, -d), nrm), (fr.p(c, e, -d), nrm), (fr.p(c, e, 0), nrm), (fr.p(a, b, 0), nrm)]
        faces.append([k, k + 1, k + 2, k + 3])
    csv.mesh(verts, faces, color=[c * 0.85 for c in fill])


def fmt(v):
    return ','.join(('%.4f' % c).rstrip('0').rstrip('.') if abs(c) > 1e-9 else '0' for c in v)


def build(spec, overlay=None):
    im = Image.open(spec['photo']).convert('RGB')
    fr = Frame(spec['frame'], im.width, im.height)
    out = spec['out']
    tex = spec.get('texture') or os.path.basename(spec['photo'])
    bdef = {'height': 0.0045, 'bezel': 0.006, 'travel': 0.004}; bdef.update(spec.get('button', {}))
    ldef = {'height': 0.005}; ldef.update(spec.get('lamp', {}))
    P = spec['plate']
    fill = P.get('fill', 'auto')
    if fill == 'auto':
        fill = sample(im, im.width / 2, im.height * 0.25, im.width * 0.35)
    csv = Csv()
    csv.lines += ['; ' + spec.get('name', 'panel') + ': made by vr-dev/tools/panel_from_photo/build.py from ' + os.path.basename(spec['photo']) + '.',
                  '; Cab coordinates (attach at 0,0,0). The buttons and lamps are lifted out by the game (vr.xml from=/at=).', '']
    plate(csv, fr, tex, P, fill)
    xml = ['<!-- ' + spec.get('name', 'panel') + ' (made from the photo ' + os.path.basename(spec['photo']) + ' by vr-dev/tools/panel_from_photo/build.py) -->',
           '<Attach object="%s" position="0,0,0" />' % os.path.basename(out)]
    push = v_mul(fr.n, -1)
    report = []
    for it in spec['items']:
        k = it['kind']
        cx, cy = it['px']
        a, b = fr.ab(cx, cy)
        if k == 'button':
            r = it['r_px'] * fr.s
            rb = it.get('bezel_px', it['r_px'] * 1.15) * fr.s
            h = it.get('height', bdef['height'])
            # a chrome bezel tube standing out of the plate, the cap sunk a little inside it
            ring(csv, fr, cx, cy, r * 1.07, rb, max(bdef['bezel'], h + 0.001), [196, 198, 202], inner_wall=True)
            cap(csv, fr, tex, cx, cy, r, h)
            at = fr.p(a, b, h)
            attrs = 'control="%d" name="%s" from="%s" at="%s" radius="%.4f" push="%s" travel="%.4f" action="%s"' % (
                it['control'], it['name'], os.path.basename(out), fmt(at), r * 1.03, fmt(push), it.get('travel', bdef['travel']), it.get('action', 'None'))
            for extra in ('mode', 'latch', 'lamp'):
                if extra in it: attrs += ' %s="%s"' % (extra, it[extra])
            xml.append('<Button %s />' % attrs)
            report.append((it['name'], at))
        elif k == 'lamp':
            r = it['r_px'] * fr.s
            h = it.get('height', ldef['height'])
            side = [c * 0.6 for c in sample(im, cx, cy, it['r_px'] * 0.8)]
            disc(csv, fr, tex, cx, cy, r, h * 0.6, 0.0, side, dome=h * 0.4)
            at = fr.p(a, b, h)
            col = it.get('color', [255, 60, 40])
            xml.append('<Lamp control="%d" name="%s" from="%s" at="%s" radius="%.4f" push="%s" light="%s" color="%d,%d,%d" />' % (
                it['control'], it['name'], os.path.basename(out), fmt(at), r * 1.05, fmt(push), it.get('light', ''), col[0], col[1], col[2]))
            report.append((it['name'], at))
        elif k == 'keyhole':
            # the game models the key switch on every keyhole (VrKeySwitch, DESIGN §17.26): here only with "model": true,
            # the old photo-textured plate and disc
            if it.get('model'):
                x0, y0, x1, y1 = it['plate_px']
                box_on(csv, fr, tex, x0, y0, x1, y1, 0.0, 0.003, [150, 150, 150])
                dx, dy = it.get('disc_px', it['px'])
                dr = it.get('disc_r_px', min(x1 - x0, y1 - y0) * 0.45) * fr.s
                disc(csv, fr, tex, dx, dy, dr, 0.004, 0.003, [140, 140, 140])
            hole = fr.p(a, b, 0.007 if it.get('model') else 0.0)
            xml.append('<DoorPanel name="%s" keyhole="%s" keypart="%s" keyin="%s" keyreach="%.2f" />' % (
                it.get('name', 'door panel'), fmt(hole), os.path.basename(out), fmt(push), it.get('reach', 0.2)))
            report.append(('keyhole', hole))
        elif k == 'screw':
            r = it.get('r_px', 10) * fr.s
            disc(csv, fr, tex, cx, cy, r, 0.0015, 0.0, [120, 120, 120], dome=0.001)
        else:
            print('unknown kind', k)
    os.makedirs(os.path.dirname(out) or '.', exist_ok=True)
    with open(out, 'w', encoding='utf-8', newline='') as f:
        f.write(csv.text())
    dst = os.path.join(os.path.dirname(out), tex)
    if os.path.abspath(dst) != os.path.abspath(spec['photo']):
        shutil.copyfile(spec['photo'], dst)
    with open(out + '.vr.xml', 'w', encoding='utf-8') as f:
        f.write('\n'.join(xml) + '\n')
    print('wrote', out, '(%d lines)' % len(csv.lines), 'and', out + '.vr.xml')
    for name, p in report:
        print('  %-22s %s' % (name, fmt(p)))
    if overlay:
        draw_overlay(spec, im, overlay)


def draw_overlay(spec, im, path):
    im = im.copy()
    d = ImageDraw.Draw(im)
    for it in spec['items']:
        cx, cy = it['px']
        col = {'button': (0, 255, 0), 'lamp': (255, 255, 0), 'keyhole': (0, 200, 255), 'screw': (255, 0, 255)}.get(it['kind'], (255, 255, 255))
        if it['kind'] == 'keyhole':
            x0, y0, x1, y1 = it['plate_px']
            d.rectangle([x0, y0, x1, y1], outline=col, width=2)
            dx, dy = it.get('disc_px', it['px']); dr = it.get('disc_r_px', 40)
            d.ellipse([dx - dr, dy - dr, dx + dr, dy + dr], outline=col, width=2)
            d.line([cx - 8, cy, cx + 8, cy], fill=(255, 0, 0), width=2); d.line([cx, cy - 8, cx, cy + 8], fill=(255, 0, 0), width=2)
            continue
        r = it.get('r_px', 10)
        d.ellipse([cx - r, cy - r, cx + r, cy + r], outline=col, width=2)
        if 'bezel_px' in it:
            rb = it['bezel_px']; d.ellipse([cx - rb, cy - rb, cx + rb, cy + rb], outline=(0, 120, 0), width=1)
        d.line([cx - 4, cy, cx + 4, cy], fill=col); d.line([cx, cy - 4, cx, cy + 4], fill=col)
        if it.get('name'):
            d.text((cx - r, cy + r + 2), it['name'], fill=col)
    im.save(path)
    print('overlay', path)


if __name__ == '__main__':
    ap = argparse.ArgumentParser()
    ap.add_argument('spec'); ap.add_argument('--overlay')
    ap.add_argument('--overlay-only', action='store_true')
    a = ap.parse_args()
    spec = json.load(open(a.spec, encoding='utf-8'))
    if a.overlay_only:
        draw_overlay(spec, Image.open(spec['photo']).convert('RGB'), a.overlay)
    else:
        build(spec, a.overlay)
