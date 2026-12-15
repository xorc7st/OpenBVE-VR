# Builds the door panel key (the Vapor key) in Blender from the user's photo of the WESI-CODE key, saves
# vr-dev/blender/VaporKey.blend, writes assets/VrKit/Common/VaporKey.csv for the game and a preview picture.
#   "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe" --background --factory-startup --python vapor_key_blender.py
#
# The key's own coordinates (metres), as VrKey.cs expects them: the tip's end at the origin, the shank along -z back to
# the bow; the bow is a flat plate in the x-z plane (thickness along y), its pointed end at +x. Blender is z-up and the
# game's models are left-handed (x right, y up, z forward); the points are written as they are, x y z, and every face is
# two-sided (AddFace2) so the winding doesn't matter.
#
# From the photo: a flat bow about 51 x 28 mm, 3.5 mm thick, square with rounded corners at one end and a blunt point at
# the other, a hole near the top, "WESI-CODE" raised across it; under it a round collar (rounded where it meets the bow,
# a ring at its foot), a short neck, and a hollow square socket turned 45 degrees (the end you see is a diamond).
import bpy, bmesh, math, os, sys
from mathutils import Vector, Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", ".."))
CSV = os.path.join(ROOT, "assets", "VrKit", "Common", "VaporKey.csv")
BLEND = os.path.join(ROOT, "vr-dev", "blender", "VaporKey.blend")
PREVIEW = os.path.join(ROOT, "vr-dev", "blender", "VaporKey.png")

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene

def material(name, rgb, metal=0.9, rough=0.35):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (rgb[0] / 255.0, rgb[1] / 255.0, rgb[2] / 255.0, 1.0)
    b.inputs["Metallic"].default_value = metal
    b.inputs["Roughness"].default_value = rough
    m["game_rgb"] = list(rgb)
    return m

STEEL = material("Steel", (122, 123, 128))          # the bow: worn gunmetal, lighter than the photo so it reads in a cab
SHANK = material("Shank", (104, 105, 110))
LETTERS = material("Letters", (168, 169, 174), rough=0.25)
SOCKET = material("SocketInside", (28, 28, 30), metal=0.2, rough=0.8)

def link(obj):
    scene.collection.objects.link(obj)
    return obj

# ---------- the bow ----------
T = 0.0035                      # thickness
Z0, Z1 = -0.0270, -0.0550       # bottom edge (shank side) and top edge
XL, XC, XP = -0.0210, 0.0185, 0.0300   # left end, where the point starts, the point
R = 0.0030                      # rounded corners at the square end
outline = []
# square end with rounded corners (bottom-left, then top-left), counter-clockwise seen from +y
for cx, cz, a0 in ((XL + R, Z0 - R, 90), (XL + R, Z1 + R, 180)):
    for i in range(7):
        a = math.radians(a0 + 90 * i / 6)
        outline.append((cx + R * math.cos(a), cz + R * math.sin(a)))
# along the top to the point, the point is slightly blunted
outline.append((XC, Z1))
mid = 0.5 * (Z0 + Z1)
outline.append((XP - 0.0012, mid - 0.0012))
outline.append((XP, mid - 0.0003))
outline.append((XP, mid + 0.0003))
outline.append((XP - 0.0012, mid + 0.0012))
outline.append((XC, Z0))

bm = bmesh.new()
verts = [bm.verts.new((x, -0.5 * T, z)) for (x, z) in outline]
face = bm.faces.new(verts)
ext = bmesh.ops.extrude_face_region(bm, geom=[face])
for v in [e for e in ext["geom"] if isinstance(e, bmesh.types.BMVert)]:
    v.co.y += T
bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
me = bpy.data.meshes.new("Bow")
bm.to_mesh(me)
bm.free()
bow = link(bpy.data.objects.new("Bow", me))
bow.data.materials.append(STEEL)
# the hole: a cylinder cut through
HX, HZ, HR = 0.0040, -0.0475, 0.0031
bpy.ops.mesh.primitive_cylinder_add(vertices=24, radius=HR, depth=0.02, location=(HX, 0, HZ), rotation=(math.radians(90), 0, 0))
hole = bpy.context.active_object
mod = bow.modifiers.new("Hole", "BOOLEAN")
mod.operation = "DIFFERENCE"
mod.object = hole
mod.solver = "EXACT"
bev = bow.modifiers.new("Edges", "BEVEL")
bev.width = 0.0005
bev.segments = 2
bev.limit_method = "ANGLE"
bpy.context.view_layer.objects.active = bow
for m in list(bow.modifiers):
    bpy.ops.object.modifier_apply(modifier=m.name)
bpy.data.objects.remove(hole)

# ---------- the letters, raised on both faces ----------
LX, LZ = 0.0010, -0.0372
def letters_front():
    cu = bpy.data.curves.new("Letters", "FONT")
    cu.body = "WESI-CODE"
    cu.size = 0.0052
    cu.extrude = 0.0
    cu.align_x = "CENTER"
    cu.align_y = "CENTER"
    cu.resolution_u = 2
    ob = link(bpy.data.objects.new("Letters", cu))
    # text lies in its local x-y plane: turned onto the bow's +y face, facing out, its top away from the shank (-z). Seen
    # in the game (left-handed, so mirrored from Blender's view) it reads the right way round: checked in the preview,
    # which shows the game's view.
    ob.rotation_euler = (math.radians(-90), 0, 0)
    ob.scale = (-1.0, 1.0, 1.0)
    ob.location = (LX, 0.5 * T, LZ)
    bpy.context.view_layer.objects.active = ob
    ob.select_set(True)
    bpy.ops.object.convert(target="MESH")
    ob = bpy.context.active_object
    sol = ob.modifiers.new("Raise", "SOLIDIFY")
    sol.thickness = 0.00025
    sol.offset = 1.0
    bpy.ops.object.modifier_apply(modifier=sol.name)
    ob.data.materials.clear()
    ob.data.materials.append(LETTERS)
    ob.select_set(False)
    bpy.ops.object.select_all(action="DESELECT")
    ob.select_set(True)
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    ob.select_set(False)
    return ob
front = letters_front()
# the back face's letters: the front's, turned half round the line down the middle of the word (so they read the right
# way round from that side)
back = link(bpy.data.objects.new("LettersBack", front.data.copy()))
bm = bmesh.new()
bm.from_mesh(back.data)
bmesh.ops.transform(bm, matrix=Matrix.Translation((LX, 0, 0)) @ Matrix.Rotation(math.pi, 4, "Z") @ Matrix.Translation((-LX, 0, 0)), verts=bm.verts[:])
bm.to_mesh(back.data)
bm.free()

# ---------- the shank: a turned profile (radius by z) ----------
profile = [
    (-0.0089, 0.0000),   # (centre, hidden in the socket's back)
    (-0.0089, 0.0033),
    (-0.0120, 0.0033),   # the neck
    (-0.0122, 0.0041),
    (-0.0131, 0.0041),   # a ring
    (-0.0133, 0.0036),
    (-0.0137, 0.0036),   # a groove
    (-0.0139, 0.0040),
    (-0.0146, 0.0047),   # the collar's rounded foot
    (-0.0156, 0.0053),
    (-0.0170, 0.0056),
    (-0.0285, 0.0056),   # full width up into the bow (1.5 mm in)
    (-0.0285, 0.0000),
]
SEG = 32
bm = bmesh.new()
rings = []
for (z, r) in profile:
    ring = []
    for i in range(SEG):
        a = 2 * math.pi * i / SEG
        ring.append(bm.verts.new((r * math.cos(a), r * math.sin(a), z)))
    rings.append(ring)
for k in range(len(rings) - 1):
    for i in range(SEG):
        j = (i + 1) % SEG
        a, b, c, d = rings[k][i], rings[k][j], rings[k + 1][j], rings[k + 1][i]
        if a.co == b.co and d.co == c.co:
            continue
        if a.co == b.co:
            bm.faces.new((a, c, d))
        elif d.co == c.co:
            bm.faces.new((a, b, d))
        else:
            bm.faces.new((a, b, c, d))
bmesh.ops.remove_doubles(bm, verts=bm.verts[:], dist=1e-7)
bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
me = bpy.data.meshes.new("Shank")
bm.to_mesh(me)
bm.free()
shank = link(bpy.data.objects.new("Shank", me))
shank.data.materials.append(SHANK)
for p in shank.data.polygons:
    p.use_smooth = True

# ---------- the socket: a square tube with a diamond hole (a square turned 45 degrees), as the photo's end ----------
OUT, DIAMOND, DEPTH, HOLE = 0.0041, 0.0029, 0.0090, 0.0060   # outside half width; the hole's corner radius; length; depth
def ring(radius, z, turn):
    return [Vector((radius * math.cos(math.radians(turn + 90 * i)), radius * math.sin(math.radians(turn + 90 * i)), z)) for i in range(4)]
bm = bmesh.new()
o0 = [bm.verts.new(p) for p in ring(OUT * math.sqrt(2), 0.0, 45)]      # outside corners, at 45, 135, ...
o1 = [bm.verts.new(p) for p in ring(OUT * math.sqrt(2), -DEPTH, 45)]
d0 = [bm.verts.new(p) for p in ring(DIAMOND, 0.0, 0)]                  # the hole's corners, at 0, 90, ...
for i in range(4):
    j = (i + 1) % 4
    bm.faces.new((o0[i], o0[j], o1[j], o1[i]))      # outside
    bm.faces.new((d0[i], o0[i], d0[j]))              # the end face, between the square and the diamond
    bm.faces.new((o0[i], o0[j], d0[j]))
bm.faces.new(list(reversed(o1)))                     # the back, against the neck
me = bpy.data.meshes.new("Socket")
bm.to_mesh(me)
bm.free()
socket = link(bpy.data.objects.new("Socket", me))
socket.data.materials.append(SHANK)
bm = bmesh.new()
d0 = [bm.verts.new(p) for p in ring(DIAMOND, 0.0, 0)]
d1 = [bm.verts.new(p) for p in ring(DIAMOND, -HOLE, 0)]
for i in range(4):
    j = (i + 1) % 4
    bm.faces.new((d0[i], d1[i], d1[j], d0[j]))      # the hole's walls
bm.faces.new(d1)                                     # its bottom
me = bpy.data.meshes.new("SocketHole")
bm.to_mesh(me)
bm.free()
hole = link(bpy.data.objects.new("SocketHole", me))
hole.data.materials.append(SOCKET)

# ---------- write the game's model ----------
dg = bpy.context.evaluated_depsgraph_get()
lines = ["; The door panel key (the Vapor key), made in Blender by vr-dev/tools/vapor_key_blender.py from the user's photo.",
         "; Metres; the tip's end at the origin, the shank along -z, the bow in the x-z plane pointed at +x."]
tris_total = 0
for ob in [o for o in scene.objects if o.type == "MESH"]:
    ev = ob.evaluated_get(dg)
    me = ev.to_mesh()
    me.transform(ob.matrix_world)
    me.calc_loop_triangles()
    normals = me.corner_normals
    by_mat = {}
    for t in me.loop_triangles:
        by_mat.setdefault(t.material_index, []).append(t)
    for mi, tris in by_mat.items():
        mat = me.materials[mi] if mi < len(me.materials) else STEEL
        rgb = mat.get("game_rgb", [128, 128, 128])
        lines.append("CreateMeshBuilder")
        index = {}
        verts_out = []
        faces_out = []
        for t in tris:
            ids = []
            for li in t.loops:
                co = me.vertices[me.loops[li].vertex_index].co
                n = normals[li].vector
                key = (round(co.x, 6), round(co.y, 6), round(co.z, 6), round(n.x, 3), round(n.y, 3), round(n.z, 3))
                if key not in index:
                    index[key] = len(verts_out)
                    verts_out.append(key)
                ids.append(index[key])
            faces_out.append(ids)
        for k in verts_out:
            lines.append("AddVertex, %.6f, %.6f, %.6f, %.3f, %.3f, %.3f" % k)
        for f in faces_out:
            lines.append("AddFace2, %d, %d, %d" % (f[0], f[1], f[2]))
        lines.append("SetColor, %d, %d, %d" % tuple(rgb))
        tris_total += len(faces_out)
    ev.to_mesh_clear()
os.makedirs(os.path.dirname(CSV), exist_ok=True)
with open(CSV, "w", newline="\r\n") as f:
    f.write("\n".join(lines) + "\n")

# ---------- save, and previews as the game shows it (mirrored in x: its space is left-handed) ----------
os.makedirs(os.path.dirname(BLEND), exist_ok=True)
bpy.ops.wm.save_as_mainfile(filepath=BLEND)
mirror = bpy.data.objects.new("GameView", None)
link(mirror)
for ob in [o for o in scene.objects if o.type == "MESH"]:
    ob.parent = mirror
mirror.scale = (-1.0, 1.0, 1.0)
def look(cam, at, frm, up=Vector((0.0, 0.0, -1.0))):
    """Points the camera from `frm` at `at`, with `up` (default: away from the tip, so the key stands shank down)."""
    cam.location = frm
    f = (Vector(at) - Vector(frm)).normalized()
    r = f.cross(up).normalized()
    u = r.cross(f)
    cam.rotation_euler = Matrix((r, u, -f)).transposed().to_euler()

cam = bpy.data.objects.new("Camera", bpy.data.cameras.new("Camera"))
link(cam)
look(cam, (0.004, 0.0, -0.032), (0.06, 0.16, -0.05))
cam.data.lens = 85
cam.data.clip_start = 0.001
scene.camera = cam
for loc, energy in (((0.2, 0.3, 0.2), 30.0), ((-0.2, 0.2, -0.3), 12.0), ((0.0, -0.3, 0.1), 8.0)):
    l = bpy.data.objects.new("Light", bpy.data.lights.new("Light", "POINT"))
    l.data.energy = energy
    l.location = loc
    link(l)
world = bpy.data.worlds.new("World")
world.use_nodes = True
world.node_tree.nodes["Background"].inputs[0].default_value = (0.55, 0.45, 0.35, 1)
world.node_tree.nodes["Background"].inputs[1].default_value = 0.6
scene.world = world
scene.render.engine = "BLENDER_EEVEE"
scene.render.resolution_x = 900
scene.render.resolution_y = 700
scene.render.filepath = PREVIEW
bpy.ops.render.render(write_still=True)
# looking into the tip, and the back face
look(cam, (0, 0, -0.006), (0.035, 0.03, 0.03))
scene.render.filepath = PREVIEW.replace(".png", "-tip.png")
bpy.ops.render.render(write_still=True)
look(cam, (0.004, 0.0, -0.032), (-0.06, -0.16, -0.05))
scene.render.filepath = PREVIEW.replace(".png", "-back.png")
bpy.ops.render.render(write_still=True)
print("VAPORKEY: %d triangles -> %s" % (tris_total, CSV))
