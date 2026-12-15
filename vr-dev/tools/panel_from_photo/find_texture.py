"""find_texture.py MODEL TEXTURE [W H]

Where a picture (a texture) sits in a cab model (B3D or CSV), for placing a 3D panel built from it (build.py): every
flat face that shows it, with the photo's frame on that face worked out from its texture coordinates:
  top-left   the 3D point where the photo's top-left corner (u, v = 0, 0) would be
  right      the photo's +x (its u) in the model, and how many metres the whole width is
  down       the photo's +y (its v), and the whole height
  facing     up x right: the side the photo reads the right way round from (towards the cab, for a panel on a wall)
With W H (the photo's size in pixels), also mm per pixel each way: if they differ, the model stretches the photo.
Faces in the same plane with the same frame are listed once."""
import sys, math
sys.path.insert(0, __import__('os').path.dirname(__file__))
from b3dmesh import meshes

def sub(a, b): return [a[i] - b[i] for i in range(3)]
def cross(a, b): return [a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0]]
def norm(a): return math.sqrt(sum(c*c for c in a))
def fmt(v): return '(' + ', '.join('%.4f' % c for c in v) + ')'

def solve3(m, r):
    # Cramer's rule, 3x3
    def det(a): return a[0][0]*(a[1][1]*a[2][2]-a[1][2]*a[2][1]) - a[0][1]*(a[1][0]*a[2][2]-a[1][2]*a[2][0]) + a[0][2]*(a[1][0]*a[2][1]-a[1][1]*a[2][0])
    d = det(m)
    if abs(d) < 1e-12: return None
    out = []
    for c in range(3):
        mc = [row[:] for row in m]
        for i in range(3): mc[i][c] = r[i]
        out.append(det(mc) / d)
    return out

def main():
    path, tex = sys.argv[1], sys.argv[2].lower()
    W = float(sys.argv[3]) if len(sys.argv) > 4 else None
    H = float(sys.argv[4]) if len(sys.argv) > 4 else None
    seen = []
    for mi, m in enumerate(meshes(path)):
        if not m['tex'] or tex not in m['tex'].lower().replace('\\', '/'): continue
        for f in m['f']:
            if len(f) < 3 or any(i not in m['uv'] or i >= len(m['v']) for i in f[:3]): continue
            P = [m['v'][i] for i in f[:3]]; T = [m['uv'][i] for i in f[:3]]
            # textures repeat: a face mapped with v from -1 to 0 shows the photo as 0 to 1 does (OpenBVE: v 0 at the top)
            du = -math.floor(min(m['uv'][i][0] for i in f if i in m['uv']) + 1e-6)
            dv = -math.floor(min(m['uv'][i][1] for i in f if i in m['uv']) + 1e-6)
            T = [(t[0] + du, t[1] + dv) for t in T]
            # P = O + U*u + V*v for the three corners: solve per coordinate
            mat = [[1, T[k][0], T[k][1]] for k in range(3)]
            sol = [solve3(mat, [P[k][c] for k in range(3)]) for c in range(3)]
            if any(s is None for s in sol): continue
            O = [sol[c][0] for c in range(3)]; U = [sol[c][1] for c in range(3)]; V = [sol[c][2] for c in range(3)]
            n = cross([-x for x in V], U); nn = norm(n)
            if nn < 1e-12 or norm(U) > 3 or norm(V) > 3: continue  # a sliver or an edge: no picture on it
            n = [x / nn for x in n]
            key = tuple(round(x, 3) for x in O + U + V)
            if key in seen: continue
            seen.append(key)
            xs = [m['v'][i] for i in f]
            print('mesh %d face %s' % (mi, f))
            print('  corners  ' + ' '.join(fmt(p) for p in xs))
            print('  uv       ' + ' '.join('(%.3f, %.3f)' % m['uv'][i] for i in f if i in m['uv']))
            print('  top-left %s  right %s (%.4f m wide)  down %s (%.4f m high)' % (fmt(O), fmt([x / norm(U) for x in U]), norm(U), fmt([x / norm(V) for x in V]), norm(V)))
            print('  facing (up x right) %s' % fmt(n))
            if W:
                print('  mm per px: across %.4f, down %.4f' % (norm(U) / W * 1000, norm(V) / H * 1000))

if __name__ == '__main__':
    main()
