# Builds a road-wheel set "TankTrack_<N>W" (collection Unity_<N>W) from the 6-wheel set, following the same layout rules
# as the shipped 6W / 7W sets, and exports it as FBX with the plugin's export settings.
#
#   blender -b TankTrack.blend --python Blender/build_wheelset.py -- --wheels 5 [--export DIR] [--save]
#
# Layout (metres, Blender: X along the hull, Y = axle, Z up; all wheels share the UT_* meshes):
#   end wheels (sprocket / idler)  x = +-N/2, z 0.28
#   road wheels                    1.0 apart, centred; the outermost two 0.039 inward; z -0.206
#   return rollers                 N-1 of them, 1.0 apart, centred; z 0.394
#   frame                          the 6W frame beam with its ends moved by (N-6)/2
import sys, os, bpy

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
def arg(name, default=None):
    return argv[argv.index(name) + 1] if name in argv else default

N = int(arg("--wheels", "5"))
EXPORT = arg("--export")
SAVE = "--save" in argv
SRC = "TankTrack_6W"
NAME = f"TankTrack_{N}W"

src_root = bpy.data.objects[SRC]
def src(part):
    return bpy.data.objects[f"{SRC}_{part}"]

# ---- (re)create the collection
parent_coll = bpy.data.collections["Unity"]
coll = bpy.data.collections.get(f"Unity_{N}W")
if coll:
    for o in list(coll.objects):
        data = o.data
        bpy.data.objects.remove(o, do_unlink=True)
        if data and data.users == 0 and data.name.startswith(NAME):
            bpy.data.meshes.remove(data)
else:
    coll = bpy.data.collections.new(f"Unity_{N}W")
    parent_coll.children.link(coll)

root = bpy.data.objects.new(NAME, None)
root.empty_display_type = src_root.empty_display_type
root.empty_display_size = src_root.empty_display_size
root.location = (0.0, 1.5 * (N - 5) - 1.5 if N < 6 else 1.5 * (N - 5), 0.0)   # side by side with 6W (1.5) / 7W (3.0), view only
root.rotation_euler = src_root.rotation_euler
coll.objects.link(root)

def add(name, mesh, like, x):
    o = bpy.data.objects.new(f"{NAME}_{name}", mesh)
    o.parent = root
    o.location = (x, like.location.y, like.location.z)
    o.rotation_euler = like.rotation_euler
    o.scale = like.scale
    coll.objects.link(o)
    return o

half = N / 2.0
add("EndWheel_1", src("EndWheel_1").data, src("EndWheel_1"), -half)
add("EndWheel_2", src("EndWheel_2").data, src("EndWheel_2"), half)

xs = [i - (N - 1) / 2.0 for i in range(N)]
xs[0] += 0.039; xs[-1] -= 0.039
for i, x in enumerate(xs):
    add(f"RoadWheel_{i + 1:02d}", src("RoadWheel_01").data, src("RoadWheel_01"), round(x, 4))

for i in range(N - 1):
    add(f"ReturnRoller_{i + 1:02d}", src("ReturnRoller_01").data, src("ReturnRoller_01"), i - (N - 2) / 2.0)

frame_mesh = src("Frame").data.copy()
frame_mesh.name = f"{NAME}_Frame"
d = (N - 6) / 2.0
for v in frame_mesh.vertices:
    if v.co.x > 0: v.co.x += d
    elif v.co.x < 0: v.co.x -= d
add("Frame", frame_mesh, src("Frame"), 0.0)

print(f"[wheelset] {NAME}: end wheels +-{half}, road wheels {[round(x, 3) for x in xs]}, return rollers {N - 1}, frame x +-{max(v.co.x for v in frame_mesh.vertices):.3f}")


def export(root_name, folder):
    """FBX like the shipped ones: object at the origin, FBX_SCALE_ALL, -Z forward / Y up, bake space transform, embedded textures."""
    r = bpy.data.objects[root_name]
    saved = r.location.copy()
    r.location = (0.0, 0.0, 0.0)
    bpy.ops.object.select_all(action="DESELECT")
    for o in [r] + list(r.children_recursive):
        o.hide_set(False); o.hide_viewport = False
        o.select_set(True)
    bpy.context.view_layer.objects.active = r
    path = os.path.join(folder, root_name + ".fbx")
    bpy.ops.export_scene.fbx(filepath=path, use_selection=True, apply_scale_options="FBX_SCALE_ALL", axis_forward="-Z", axis_up="Y",
                             bake_space_transform=True, object_types={"EMPTY", "MESH"}, use_mesh_modifiers=True, mesh_smooth_type="FACE",
                             path_mode="COPY", embed_textures=True, add_leaf_bones=False, bake_anim=False)
    r.location = saved
    print(f"[wheelset] exported {path} ({os.path.getsize(path)} bytes)")


if EXPORT:
    os.makedirs(EXPORT, exist_ok=True)
    export(NAME, EXPORT)
    if "--also-6w" in argv:
        export(SRC, EXPORT)   # to compare the settings with the shipped TankTrack_6W.fbx
if SAVE:
    bpy.ops.wm.save_mainfile()
    print("[wheelset] saved", bpy.data.filepath)
