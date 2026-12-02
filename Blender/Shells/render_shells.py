# Renders of shells_120mm.blend: a side elevation with a 100 mm scale, a three-quarter view, and an exploded view
# (sabot petals off). GPU Cycles.
#   blender --background shells_120mm.blend --python render_shells.py -- <out_dir>
import bpy, math, sys, os
from mathutils import Vector

OUT = sys.argv[sys.argv.index("--") + 1]
scene = bpy.context.scene
MM = 0.001

# ---- renderer: Cycles on the GPU when there is one
scene.render.engine = 'CYCLES'
try:
    prefs = bpy.context.preferences.addons["cycles"].preferences
    for kind in ("OPTIX", "CUDA", "HIP", "ONEAPI"):
        try:
            prefs.compute_device_type = kind
            prefs.get_devices()
            if any(d.type == kind for d in prefs.devices):
                for d in prefs.devices: d.use = d.type == kind
                scene.cycles.device = 'GPU'
                break
        except Exception: pass
except Exception: pass
scene.cycles.samples = 96
scene.cycles.use_denoising = True
scene.render.resolution_x, scene.render.resolution_y = 1920, 1080
scene.render.film_transparent = False
scene.view_settings.exposure = -1.6   # the studio is bright: keep the black sabot and the black HEAT body dark
scene.view_settings.view_transform = 'AgX' if 'AgX' in [v.identifier for v in scene.view_settings.bl_rna.properties['view_transform'].enum_items] else 'Filmic'

# ---- studio: soft grey world, a big soft key, a fill and a rim
world = bpy.data.worlds.new("Studio"); scene.world = world
world.use_nodes = True
nt = world.node_tree
bg = next((n for n in nt.nodes if n.type == 'BACKGROUND'), None) or nt.nodes.new("ShaderNodeBackground")
wo = next((n for n in nt.nodes if n.type == 'OUTPUT_WORLD'), None) or nt.nodes.new("ShaderNodeOutputWorld")
nt.links.new(bg.outputs[0], wo.inputs[0])
bg.inputs["Color"].default_value = (0.42, 0.43, 0.45, 1.0); bg.inputs["Strength"].default_value = 0.6
def area(name, loc, rot, size, power, color=(1, 1, 1)):
    l = bpy.data.lights.new(name, 'AREA'); l.size = size; l.energy = power; l.color = color
    o = bpy.data.objects.new(name, l); scene.collection.objects.link(o)
    o.location = loc; o.rotation_euler = [math.radians(a) for a in rot]
    return o
area("Key", (0.6, 0.2, 1.2), (30, 25, 0), 1.2, 120)
area("Fill", (-0.8, 0.5, 0.6), (60, -50, 0), 1.5, 40, (0.85, 0.9, 1.0))
area("Rim", (0.1, 1.4, 0.5), (-60, 0, 0), 0.8, 60)

def pbsdf(m):
    m.use_nodes = True
    nt = m.node_tree
    b = next((n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED'), None)
    if not b:
        b = nt.nodes.new("ShaderNodeBsdfPrincipled")
        out = next((n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL'), None) or nt.nodes.new("ShaderNodeOutputMaterial")
        nt.links.new(b.outputs[0], out.inputs[0])
    return b

# a floor far below for a soft contact feel (holdout-free, just grey)
bpy.ops.mesh.primitive_plane_add(size=6, location=(0.1, 0.45, -0.09))
floor = bpy.context.object
fm = bpy.data.materials.new("Floor")
pbsdf(fm).inputs["Base Color"].default_value = (0.36, 0.37, 0.39, 1)
pbsdf(fm).inputs["Roughness"].default_value = 0.8
floor.data.materials.append(fm)

# a 100 mm scale: 10 alternating bars, 1 m in all, under the rounds
bk = bpy.data.materials.new("ScaleBlack"); pbsdf(bk).inputs["Base Color"].default_value = (0.02, 0.02, 0.02, 1)
wh = bpy.data.materials.new("ScaleWhite"); pbsdf(wh).inputs["Base Color"].default_value = (0.9, 0.9, 0.9, 1)
scale = []
for i in range(10):
    bpy.ops.mesh.primitive_cube_add(size=1, location=(0.125, (i + 0.5) * 0.1, -0.085))
    b = bpy.context.object; b.scale = (0.012, 0.1, 0.004)
    b.data.materials.append(bk if i % 2 == 0 else wh); scale.append(b)

rootA = bpy.data.objects["APFSDS_M829A4"]; rootH = bpy.data.objects["HEATFS_M830A1"]

def camera(name, loc, look, lens=50, ortho=None):
    c = bpy.data.cameras.new(name)
    if ortho: c.type = 'ORTHO'; c.ortho_scale = ortho
    else: c.lens = lens
    o = bpy.data.objects.new(name, c); scene.collection.objects.link(o)
    o.location = loc
    d = Vector(look) - Vector(loc)
    o.rotation_euler = d.to_track_quat('-Z', 'Y').to_euler()
    scene.camera = o
    return o

def render(name):
    scene.render.filepath = os.path.join(OUT, name + ".png")
    bpy.ops.render.render(write_still=True)

# 1: side elevation (orthographic, from +Z looking down at the XY plane the rounds lie in): both rounds and the scale
cs = camera("CamSide", (0.125, 0.47, 1.5), (0.125, 0.47, 0.0), ortho=1.12)
cs.rotation_euler = (0.0, 0.0, math.radians(90))   # straight down, the rounds' axis across the picture (nose to the left)
render("shells_side")

# 2: three-quarter view of both
for b in scale: b.hide_render = True
camera("Cam34", (0.75, -0.35, 0.42), (0.12, 0.45, 0.0), lens=50)
render("shells_34")

# close-ups: the APFSDS sabot's front and the tip, its fins, and the HEAT-FS nose
camera("CamA_front", (0.34, 0.56, 0.24), (0.0, 0.80, 0.0), lens=85); render("detail_apfsds_front")
camera("CamA_fins", (0.30, -0.18, 0.20), (0.0, 0.08, 0.0), lens=85); render("detail_apfsds_fins")
camera("CamH_nose", (0.60, 0.40, 0.26), (0.25, 0.62, 0.0), lens=85); render("detail_heat_nose")

# half sections (like the patent / TM cut-away drawings): everything above z = 0 cut away, seen from above
bpy.ops.mesh.primitive_cube_add(size=1, location=(0.125, 0.45, 0.5))
cutter = bpy.context.object; cutter.name = "SectionCutter"; cutter.scale = (2.0, 3.0, 1.0); cutter.hide_render = True
cut = []
for root in (rootA, rootH):
    for o in root.children:
        if o.type != 'MESH': continue
        if "Marking" in o.name: o.hide_render = True; continue
        m = o.modifiers.new("Section", 'BOOLEAN'); m.operation = 'DIFFERENCE'; m.object = cutter; m.solver = 'EXACT'
        m.use_self = "Fin" in o.name
        cut.append(o)
def top_cam(name, cx, cy, ortho):
    c = camera(name, (cx, cy, 1.5), (cx, cy, 0.0), ortho=ortho)
    c.rotation_euler = (0.0, 0.0, math.radians(90))
for b in scale: b.hide_render = False
top_cam("CamSection", 0.125, 0.47, 1.12); render("shells_section")
for b in scale: b.hide_render = True
top_cam("CamSecH", 0.25, 0.778 - 0.29, 0.40); render("detail_heat_section")
top_cam("CamSecA", 0.0, 0.924 - 0.24, 0.40); render("detail_apfsds_section")
for o in cut: o.modifiers.remove(o.modifiers["Section"])
for root in (rootA, rootH):
    for o in root.children:
        if "Marking" in o.name: o.hide_render = False
bpy.data.objects.remove(cutter)

# 3: exploded: the sabot petals off, out and a little forward (as they leave the muzzle)
from mathutils import Matrix
def explode(prefix, root):
    bpy.context.view_layer.update()
    moves = {}
    # each petal (sabot) first, then its obturator piece rides with it (same move)
    for o in sorted(root.children, key=lambda x: 0 if "Sabot" in x.name else 1):
        if "Obturator" in o.name or "Marking" in o.name:
            k = int(o.name[-1]) - 1
            if k in moves: o.matrix_world = moves[k] @ o.matrix_world
            continue
        if "Sabot" in o.name:
            k = int(o.name[-1]) - 1
            a = math.radians(60 + 120 * k)
            out = Vector((math.cos(a), 0.0, math.sin(a)))
            # about the petal's own middle: out from the axis, a little forward, its front tipped outwards
            mw = o.matrix_world.copy()
            cs_ = [mw @ Vector(c) for c in o.bound_box]
            c = sum(cs_, Vector()) / 8.0
            axis = Vector((0, 1, 0)).cross(out).normalized()
            R = Matrix.Rotation(math.radians(18), 4, axis)
            move = Matrix.Translation(out * 0.06 + Vector((0, 0.04, 0))) @ Matrix.Translation(c) @ R @ Matrix.Translation(-c)
            moves[k] = move
            o.matrix_world = move @ mw
explode("A", rootA); explode("H", rootH)
camera("CamExploded", (0.85, -0.25, 0.55), (0.12, 0.45, 0.0), lens=45)
render("shells_exploded")
print("RENDER OK")
