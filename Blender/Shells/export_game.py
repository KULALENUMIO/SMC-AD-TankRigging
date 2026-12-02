# Game meshes of the two rounds for the Unity plugin (com.smcad.tankrig): one FBX with, per round, the part that
# flies on (APFSDS: the dart; HEAT-FS: the sub-calibre projectile without its insides) and the three sabot pieces
# (each with its obturator piece; piece 1 with the stencil). Every object's origin is the round's nose tip, its axis
# the round's, so the pieces sit where they belong on the round in one shared frame.
#   blender --background --factory-startup shells_120mm.blend --python export_game.py -- <out.fbx>
import bpy, sys, os
from mathutils import Matrix, Vector

OUT = sys.argv[sys.argv.index("--") + 1]
scene = bpy.context.scene
bpy.context.view_layer.update()

GROUPS = {
    # name: (root, nose length mm, parts (name prefixes))
    "APFSDS_Dart": ("APFSDS_M829A4", 924.0, ["APFSDS_SteelTip", "APFSDS_Rod", "APFSDS_Tracer", "APFSDS_Fin_"]),
    "APFSDS_Sabot_1": ("APFSDS_M829A4", 924.0, ["APFSDS_SabotPetal_1", "APFSDS_Obturator_1", "APFSDS_Marking_1"]),
    "APFSDS_Sabot_2": ("APFSDS_M829A4", 924.0, ["APFSDS_SabotPetal_2", "APFSDS_Obturator_2"]),
    "APFSDS_Sabot_3": ("APFSDS_M829A4", 924.0, ["APFSDS_SabotPetal_3", "APFSDS_Obturator_3"]),
    "HEATFS_Projectile": ("HEATFS_M830A1", 778.0, ["HEATFS_RainErosionTip", "HEATFS_Radome", "HEATFS_FrontHousing", "HEATFS_BaseHousing",
                                                   "HEATFS_Body", "HEATFS_FinAdapter", "HEATFS_Boom", "HEATFS_Tracer", "HEATFS_Fin_"]),
    "HEATFS_Sabot_1": ("HEATFS_M830A1", 778.0, ["HEATFS_SabotSegment_1", "HEATFS_Obturator_1", "HEATFS_Marking_1"]),
    "HEATFS_Sabot_2": ("HEATFS_M830A1", 778.0, ["HEATFS_SabotSegment_2", "HEATFS_Obturator_2"]),
    "HEATFS_Sabot_3": ("HEATFS_M830A1", 778.0, ["HEATFS_SabotSegment_3", "HEATFS_Obturator_3"]),
}

out_coll = bpy.data.collections.new("Game"); scene.collection.children.link(out_coll)
made = []
for gname, (rootname, L, prefixes) in GROUPS.items():
    root = bpy.data.objects[rootname]
    # the nose tip in world space: the root's origin is the tail, the nose at +Y L mm
    to_nose = Matrix.Translation(-(root.matrix_world @ Vector((0.0, L * 0.001, 0.0))))
    parts = [o for o in root.children if o.type == 'MESH' and any(o.name.startswith(p) for p in prefixes)]
    copies = []
    for o in parts:
        c = o.copy(); c.data = o.data.copy(); c.parent = None
        out_coll.objects.link(c)
        c.data.transform(to_nose @ o.matrix_world)
        c.matrix_world = Matrix.Identity(4)
        copies.append(c)
    with bpy.context.temp_override(active_object=copies[0], object=copies[0], selected_objects=copies, selected_editable_objects=copies):
        bpy.ops.object.join()
    j = copies[0]; j.name = gname; j.data.name = gname
    made.append(j)
    print(gname, len(j.data.polygons), "faces", [m.name for m in j.data.materials])

for o in list(scene.objects):
    o.select_set(o in made)
bpy.context.view_layer.objects.active = made[0]
bpy.ops.export_scene.fbx(filepath=OUT, use_selection=True, apply_unit_scale=True, apply_scale_options='FBX_SCALE_UNITS',
                         axis_forward='-Z', axis_up='Y', bake_space_transform=True, object_types={'MESH'},
                         mesh_smooth_type='FACE', use_mesh_modifiers=True, add_leaf_bones=False, bake_anim=False)
print("EXPORT OK", OUT)
