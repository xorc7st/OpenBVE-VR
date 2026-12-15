# Makes assets/VrKit/Common/VaporKey.csv: the door panel key (step 10b conductor mode), as in the user's photos.
# Key coordinates (metres): the tip's end at the origin, the shank along -z back to the bow; the bow is a flat plate in the
# x-z plane (4 mm thick in y), pointed at +x. Every face is two-sided (AddFace2) so a mirrored placement still draws.
import math, os
out = []
pending = []
def flush():
    # SetColor colours the faces already added to the mesh builder, so it goes after them
    if pending:
        out.append('SetColor, %d, %d, %d' % pending.pop())
def mesh(color):
    flush()
    out.append('CreateMeshBuilder')
    pending.append(color)
def v(x, y, z):
    out.append('AddVertex, %.5f, %.5f, %.5f' % (x, y, z))
def face(*i):
    out.append('AddFace2, ' + ', '.join(str(k) for k in i))

steel = (110, 112, 118)
dark = (25, 25, 28)

# the bow: an extruded pentagon
bow = [(-0.020, -0.030), (0.016, -0.030), (0.029, -0.045), (0.016, -0.060), (-0.020, -0.060)]
mesh(steel)
t = 0.002
for (x, z) in bow: v(x, -t, z)
for (x, z) in bow: v(x, t, z)
n = len(bow)
face(*range(n))
face(*range(n, 2 * n))
for i in range(n):
    j = (i + 1) % n
    face(i, j, n + j, n + i)

# the hole through the bow: a dark disc on each face
mesh(dark)
cx, cz, r, seg = 0.004, -0.041, 0.004, 16
# (vertices are numbered per mesh builder)
k = 0
for s in (-1, 1):
    v(cx, s * (t + 0.0002), cz)
    for a in range(seg):
        ang = 2 * math.pi * a / seg
        v(cx + r * math.cos(ang), s * (t + 0.0002), cz + r * math.sin(ang))
    for a in range(seg):
        face(k, k + 1 + a, k + 1 + (a + 1) % seg)
    k += seg + 1

def cylinder(z0, z1, r0, r1, seg=16, color=steel, caps=True):
    mesh(color)
    for a in range(seg):
        ang = 2 * math.pi * a / seg
        v(r0 * math.cos(ang), r0 * math.sin(ang), z0)
    for a in range(seg):
        ang = 2 * math.pi * a / seg
        v(r1 * math.cos(ang), r1 * math.sin(ang), z1)
    for a in range(seg):
        b = (a + 1) % seg
        face(a, b, seg + b, seg + a)
    if caps:
        face(*range(seg))
        face(*range(seg, 2 * seg))

# the shank: a rounded boss off the bow, a collar groove, then the neck
cylinder(-0.031, -0.024, 0.0055, 0.0055)
cylinder(-0.024, -0.020, 0.0055, 0.0040)
cylinder(-0.020, -0.017, 0.0048, 0.0048)
cylinder(-0.017, -0.010, 0.0042, 0.0042)

# the tip: a square tube 6 mm across, turned 45 degrees about the shank, with a square socket in its end
mesh(steel)
h = 0.003            # half the outer side
hi = 0.0017          # half the socket's side
z0, z1 = -0.010, 0.0
def sq(half, z):
    # a square turned 45 degrees: corners on the axes
    d = half * math.sqrt(2)
    return [(d, 0, z), (0, d, z), (-d, 0, z), (0, -d, z)]
for p in sq(h, z0) + sq(h, z1): v(*p)
for a in range(4):
    b = (a + 1) % 4
    face(a, b, 4 + b, 4 + a)
face(0, 1, 2, 3)
# the end face round the socket (a frame between the outer and inner squares)
for p in sq(hi, z1): v(*p)      # 8..11
for a in range(4):
    b = (a + 1) % 4
    face(4 + a, 4 + b, 8 + b, 8 + a)
# the socket, dark
mesh(dark)
for p in sq(hi, z1 + 0.0002) + sq(hi, z1 - 0.006): v(*p)
for a in range(4):
    b = (a + 1) % 4
    face(a, b, 4 + b, 4 + a)
face(4, 5, 6, 7)

flush()
here = os.path.dirname(os.path.abspath(__file__))
target = os.path.join(here, '..', '..', 'assets', 'VrKit', 'Common', 'VaporKey.csv')
with open(target, 'w', newline='\r\n') as f:
    f.write('; OpenBVE VR: the door panel ("Vapor") key, made by vr-dev/tools/make_vapor_key.py. Tip end at the origin, shank along -z.\n')
    f.write('\n'.join(out) + '\n')
print(sum(1 for l in out if l.startswith('AddFace')), 'faces')
