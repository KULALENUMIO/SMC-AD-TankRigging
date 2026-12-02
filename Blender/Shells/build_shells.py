# Two 120 mm tank rounds' projectiles, modelled from public figures (approximate where nothing is published):
#   APFSDS  - M829A4 class (US). Its published test report calls it comparable to the M829A3 in length, weight and
#             centre of gravity, so the M829A3's public figures are used: dart about 924 mm, a 25 mm rod about 670 mm
#             with a steel tip of about 100 mm, a ballistic nose, six fins, a three-petal sabot (120 deg each, long).
#   HEAT-FS - M830A1 class (US HEAT-MP-T): projectile 778 mm, 11.4 kg, an 80 mm sub-calibre body in a three-piece
#             aluminium sabot, a conical nose with the proximity switch, an aluminium boom and fins; full internals.
# Shapes measured off public-domain US Army material (M829A3 patent cross-section, M829A2 cut-away, the dimensioned
# TM 43-0001-28 drawings of the M830A1 and M829A2/A3) and museum cut-aways; see NOTES.md.
# Axis: the round points along +Y (nose at +Y), tail at y = 0. Units: metres (dimensions below in mm).
#   blender --background --python build_shells.py -- <out_dir>
import bpy, bmesh, math, sys, os
from mathutils import Vector, Matrix

OUT = sys.argv[sys.argv.index("--") + 1] if "--" in sys.argv else os.path.dirname(__file__)
MM = 0.001

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.unit_settings.system = 'METRIC'
scene.unit_settings.scale_length = 1.0

# ------------------------------------------------------------------ materials
def mat(name, color, metal, rough, coat=0.0):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*color, 1.0)
    b.inputs["Metallic"].default_value = metal
    b.inputs["Roughness"].default_value = rough
    if coat > 0 and "Coat Weight" in b.inputs: b.inputs["Coat Weight"].default_value = coat
    return m

M_DU = mat("Penetrator_DU", (0.16, 0.16, 0.17), 1.0, 0.42)          # depleted uranium: dull dark grey
M_STEEL = mat("Steel", (0.55, 0.56, 0.58), 1.0, 0.28)
M_ALU = mat("Aluminium", (0.80, 0.81, 0.83), 1.0, 0.32)
M_ALU_FIN = mat("Aluminium_Fins", (0.72, 0.70, 0.62), 1.0, 0.38)       # anodised, a little gold
M_SABOT_CF = mat("Sabot_Composite", (0.022, 0.022, 0.024), 0.0, 0.62)       # graphite / epoxy, black (US: "black with white markings")
M_NYLON = mat("Obturator_Nylon", (0.85, 0.83, 0.78), 0.0, 0.55)
M_TRACER = mat("Tracer_Pot", (0.35, 0.22, 0.12), 1.0, 0.4)
M_HEAT = mat("HEAT_Body_Black", (0.015, 0.015, 0.015), 0.0, 0.62)  # US code: HEAT is black, yellow markings
M_YELLOW = mat("Marking_Yellow", (0.85, 0.65, 0.05), 0.0, 0.5)
M_STAINLESS = mat("Stainless", (0.70, 0.70, 0.72), 1.0, 0.22)
M_STEEL_DARK = mat("Steel_Tip_Dark", (0.16, 0.16, 0.17), 1.0, 0.35)       # the tip: dark (blued / painted)
M_BRASS = mat("Brass", (0.80, 0.62, 0.32), 1.0, 0.3)
M_COPPER = mat("Copper_Liner", (0.85, 0.48, 0.32), 1.0, 0.35)
M_STENCIL_W = mat("Stencil_White", (0.82, 0.82, 0.78), 0.0, 0.6)
M_EXPLOSIVE = mat("CompA3_Fill", (0.60, 0.53, 0.38), 0.0, 0.8)                  # Composition A3: buff, waxy
M_WAVESHAPER = mat("WaveShaper_Inert", (0.30, 0.20, 0.14), 0.0, 0.6)
M_RADOME = mat("Radome_Yellow", (0.80, 0.62, 0.12), 0.0, 0.45)                   # the proximity switch's radome
M_SILICONE = mat("Seal_Silicone", (0.30, 0.31, 0.32), 0.0, 0.7)

# ------------------------------------------------------------------ helpers
def lathe(name, prof, mats=None, seg=48, a0=0.0, a1=360.0, coll=None, closed_ends=True, closed=False):
    """Revolve a profile [(r_mm, y_mm), ...] (in order along the outline) about +Y between angles a0..a1.
    closed: the outline is a loop (a ring section: its last point joins its first)."""
    if closed: prof = list(prof) + [prof[0]]
    bm = bmesh.new()
    full = abs(a1 - a0) >= 359.99
    n = seg if full else max(2, int(seg * abs(a1 - a0) / 360.0))
    rings = []
    for i in range(n if full else n + 1):
        a = math.radians(a0 + (a1 - a0) * i / n)
        ring = [bm.verts.new((r * MM * math.cos(a), y * MM, r * MM * math.sin(a))) for (r, y) in prof]
        rings.append(ring)
    m = len(prof)
    for i in range(len(rings) - (0 if full else 1)):
        A, B = rings[i], rings[(i + 1) % len(rings)]
        for j in range(m - 1):
            try: bm.faces.new((A[j], A[j + 1], B[j + 1], B[j]))
            except ValueError: pass
    if not full and closed_ends:
        # the cut faces of a sector (petal)
        for ring in (rings[0], rings[-1]):
            try: bm.faces.new(ring if ring is rings[-1] else list(reversed(ring)))
            except ValueError: pass
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-7)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me); bm.free()
    for p in me.polygons: p.use_smooth = True
    ob = bpy.data.objects.new(name, me)
    (coll or scene.collection).objects.link(ob)
    if mats: ob.data.materials.append(mats)
    if hasattr(me, "set_sharp_from_angle"): me.set_sharp_from_angle(angle=math.radians(35))
    return ob

def auto_smooth(ob, deg=35):
    if hasattr(ob.data, "set_sharp_from_angle"):
        for p in ob.data.polygons: p.use_smooth = True
        ob.data.set_sharp_from_angle(angle=math.radians(deg))

def fin(name, root_r, tip_r, root_y0, root_y1, tip_y0, tip_y1, t_root, t_tip, angle_deg, material, coll,
        le_bevel=6.0, te_bevel=2.0, cant=0.0, tab=None):
    """One fin blade in the plane through the axis (radial = +X, thickness = Z), lofted from a root section to a
    tip section; y0 = rear edge, y1 = leading edge. The section is a flat plate with a knife-bevelled leading edge
    (le_bevel mm long) and a blunt, lightly chamfered trailing edge. cant: degrees the blade is turned about its
    radial axis (the twist that spins the round). tab = (width, thickness): a T-tab plate along the tip (M830A1)."""
    bm = bmesh.new()
    def section(r, y0, y1, t):
        c = min(le_bevel, (y1 - y0) * 0.3); e = min(te_bevel, (y1 - y0) * 0.2)
        return [(r, y, z) for (y, z) in ((y1, 0.0), (y1 - c, t / 2), (y0 + e, t / 2), (y0, t * 0.25), (y0, -t * 0.25), (y0 + e, -t / 2), (y1 - c, -t / 2))]
    yc = (root_y0 + root_y1 + tip_y0 + tip_y1) / 4.0
    ca, sa = math.cos(math.radians(cant)), math.sin(math.radians(cant))
    def P(p):
        r, y, z = p; dy = y - yc
        return Vector((r * MM, (yc + dy * ca - z * sa) * MM, (dy * sa + z * ca) * MM))
    va = [bm.verts.new(P(p)) for p in section(root_r, root_y0, root_y1, t_root)]
    vb = [bm.verts.new(P(p)) for p in section(tip_r, tip_y0, tip_y1, t_tip)]
    n = len(va)
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new((va[i], va[j], vb[j], vb[i]))
    bm.faces.new(va); bm.faces.new(list(reversed(vb)))
    if tab:
        w, th = tab
        box = [bm.verts.new(P((r, y, z))) for r in (tip_r - 0.4, tip_r + th) for y in (tip_y0, tip_y1 - 1.5) for z in (-w / 2, w / 2)]
        box += [bm.verts.new(P((tip_r - 0.4, tip_y1, z))) for z in (-w / 2, w / 2)]   # the tab's front chamfers down to the blade
        bmesh.ops.convex_hull(bm, input=box)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    ob = bpy.data.objects.new(name, me); coll.objects.link(ob)
    ob.data.materials.append(material)
    ob.rotation_euler = (0.0, math.radians(angle_deg), 0.0)   # round the +Y axis
    return ob

def stencil(name, lines, size, r, s_mid, a0_deg, Lt, material, coll, spacing=1.4, rfun=None):
    """Stencilled markings: text lines wrapped onto a cylinder of radius r (mm), the lines running along the axis
    (as on US rounds), centred at s_mid mm from the tip and at angle a0 round the axis. Read with the nose to the
    right of the reader. Real geometry (thin), so it survives FBX export. rfun(s): the surface radius where it
    is not a plain cylinder."""
    bm = bmesh.new()
    nl = len(lines)
    for i, text in enumerate(lines):
        cu = bpy.data.curves.new(f"{name}_txt{i}", 'FONT')
        cu.body = text; cu.size = size; cu.align_x = 'CENTER'; cu.fill_mode = 'FRONT'
        tob = bpy.data.objects.new(f"{name}_txt{i}", cu); scene.collection.objects.link(tob)
        bpy.context.view_layer.update()
        me = bpy.data.meshes.new_from_object(tob.evaluated_get(bpy.context.evaluated_depsgraph_get()))
        off = ((nl - 1) / 2.0 - i) * size * spacing - 0.35 * size
        vmap = {}
        for v in me.vertices:
            tx, ty = v.co.x, v.co.y + off
            s = s_mid - tx
            rs = rfun(s) if rfun else r
            a = math.radians(a0_deg) + ty / rs
            vmap[v.index] = bm.verts.new(((rs + 0.25) * MM * math.cos(a), (Lt - s) * MM, (rs + 0.25) * MM * math.sin(a)))
        for p in me.polygons:
            try: bm.faces.new([vmap[k] for k in p.vertices])
            except ValueError: pass
        bpy.data.objects.remove(tob); bpy.data.curves.remove(cu); bpy.data.meshes.remove(me)
    for f in bm.faces:   # face outwards
        f.normal_update()
        c = f.calc_center_median()
        if f.normal.dot(Vector((c.x, 0.0, c.z))) < 0: f.normal_flip()
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    ob = bpy.data.objects.new(name, me); coll.objects.link(ob)
    ob.data.materials.append(material)
    return ob

def grooved(r_out, r_in, y0, y1, pitch):
    """Buttress grooves (the rod's grip on the sabot): a saw-tooth outline from y0 to y1."""
    out = []
    y = y0
    while y + pitch <= y1 + 1e-6:
        out += [(r_in, y), (r_out, y + pitch * 0.25), (r_out, y + pitch * 0.85), (r_in, y + pitch)]
        y += pitch
    return out

def new_coll(name, parent=None):
    c = bpy.data.collections.new(name)
    (parent or scene.collection).children.link(c)
    return c

def parent_all(root, objs):
    for o in objs: o.parent = root

# ================================================================== APFSDS (M829A4 class)
# Measured off the M829A3 patent cross-section (US Army, public domain; scale from the 924 mm dart) and the M829A2
# cut-away photo: a 100 mm steel tip, the 25 mm rod with buttress grooves, a long three-petal sabot - thin front
# sleeve, a front bore rider (a full-bore disc with a forward scoop face), a narrow waist, a middle bore rider with
# the obturator band, then a long taper back almost to the fins - and six swept fins (84 mm span) round a tracer.
# Positions below are s = mm back from the tip (converted to y = L - s).
cA = new_coll("APFSDS_M829A4_class")
L = 924.0
R = 12.5
def S(pts, Lt): return [(r, Lt - s) for (r, s) in pts]
rootA = bpy.data.objects.new("APFSDS_M829A4", None); cA.objects.link(rootA); rootA.empty_display_size = 0.1
parts = []
# the steel tip: a tangent ogive over 86 mm, then plain to the joint with the rod at 102 mm
Lo = 86.0
og = [(0.0, 0.0), (0.35, 0.0)]
for i in range(1, 25):
    s = Lo * i / 24
    og.append((max(0.35, R * math.sqrt(max(0.0, 1.0 - ((Lo - s) / Lo) ** 2)) * (0.985 + 0.015 * i / 24)), s))
og += [(R, 102.0), (0.0, 102.0)]
parts.append(lathe("APFSDS_SteelTip", S(og, L), M_STEEL_DARK, seg=48, coll=cA))
# the rod: buttress grooves (the grip of the sabot) from the tip joint back to the fins, then the fin hub and the tracer
rod = [(0.0, 102.0), (R - 0.6, 102.0), (R, 103.5)]
s = 104.0
while s + 3.2 <= 786.0:   # saw-tooth: a steep flank facing forward (it takes the push), a shallow one behind
    rod += [(R - 0.9, s), (R, s + 0.6), (R, s + 2.2), (R - 0.9, s + 3.2)]
    s += 3.2
rod += [(R, 788.0), (R, 792.0), (10.5, 796.0), (10.5, 880.0), (0.0, 880.0)]
parts.append(lathe("APFSDS_Rod", S(rod, L), M_DU, seg=40, coll=cA))
parts.append(lathe("APFSDS_Tracer", S([(0.0, 878.0), (9.5, 878.0), (9.5, 918.0), (8.5, 922.0), (6.0, 922.0), (6.0, 924.0), (0.0, 924.0)], L), M_TRACER, seg=40, coll=cA))
# six fins: root 790..920 along the hub, swept leading edge to the 84 mm span at 852, tip chord to 918
#   (US patents for these rounds put the span inside the bore; the TM drawings show a swept, knife-edged leading edge;
#    a small cant spins the round)
for k in range(6):
    parts.append(fin(f"APFSDS_Fin_{k+1}", 10.2, 42.0, L - 920.0, L - 790.0, L - 918.0, L - 852.0, 3.0, 1.4, k * 60, M_ALU_FIN, cA,
                     le_bevel=7.0, cant=1.0))
# "a front ring to prevent sabot splitting" (TM 43-0001-28) round the front sleeve, and the moulded silicone (JRTV)
# seal at the back of the sabot, round the rod
parts.append(lathe("APFSDS_FrontRing", S([(16.4, 112.0), (17.4, 112.5), (17.4, 123.5), (16.4, 124.0)], L), M_STEEL_DARK, seg=64, coll=cA, closed=True))
parts.append(lathe("APFSDS_RearSeal", S([(12.55, 776.0), (14.6, 777.5), (15.2, 786.0), (13.8, 791.0), (12.55, 791.0)], L), M_SILICONE, seg=48, coll=cA, closed=True))
# the sabot (closed outline: outside from the front back, then the inner bore forward)
sab = [(12.6, 103.0), (15.5, 102.0), (16.5, 104.0), (16.5, 127.0), (18.5, 130.5),
       # front bore rider: the scoop face dips back in the middle, the band rides the bore
       (30.0, 135.0), (46.0, 135.5), (55.0, 132.5), (59.0, 133.0), (60.0, 135.5), (60.0, 160.0), (59.0, 163.0), (57.0, 167.0),
       # down to the waist, up to the middle bore rider
       (36.0, 172.0), (31.0, 180.0), (29.0, 196.0), (28.5, 240.0), (29.0, 274.0), (31.0, 287.0), (40.0, 297.0), (52.0, 303.5), (59.0, 306.5), (60.0, 309.5),
       # middle bore rider with the obturator groove
       (60.0, 328.0), (57.6, 330.0), (57.6, 360.0), (60.0, 362.0), (60.0, 370.0), (58.0, 374.0),
       # the long taper back to the fins
       (42.0, 379.0), (40.0, 391.0), (33.0, 450.0), (25.5, 520.0), (19.5, 620.0), (15.8, 720.0), (13.6, 784.0), (12.6, 789.0)]
for k in range(3):
    parts.append(lathe(f"APFSDS_SabotPetal_{k+1}", S(sab, L), M_SABOT_CF, seg=120, a0=k * 120 + 0.35, a1=(k + 1) * 120 - 0.35, coll=cA, closed=True))
for k in range(3):
    parts.append(lathe(f"APFSDS_Obturator_{k+1}", S([(57.5, 330.0), (61.0, 331.5), (61.0, 358.5), (57.5, 360.0)], L), M_NYLON, seg=120,
                       a0=k * 120 + 0.35, a1=(k + 1) * 120 - 0.35, coll=cA, closed=True))   # nylon, a little over bore size
# white stencil on the waist (the TM drawing of the M829A3 cartridge places "120MM, APFSDS-T, M829A3" there)
def waist_r(s):   # the waist's outline between 196 and 274 (see sab)
    pts = [(196.0, 29.0), (240.0, 28.5), (274.0, 29.0)]
    for (s0, r0), (s1, r1) in zip(pts, pts[1:]):
        if s <= s1: return r0 + (r1 - r0) * max(0.0, (s - s0) / (s1 - s0))
    return pts[-1][1]
parts.append(stencil("APFSDS_Marking_1", ["120MM APFSDS-T M829A4", "LOT XX00X000-000"], 5.0, 28.6, 236.0, 90.0, L, M_STENCIL_W, cA, rfun=waist_r))
parent_all(rootA, parts)

# ================================================================== HEAT-FS (M830A1 class)
# Measured off the TM 43-0001-28 drawing of the M830A1 (US Army; dimensioned: projectile 778 mm, body 80 mm, sabot
# 296 mm x 120 mm) and its text: a sub-calibre steel body with a conical nose - the M74 proximity switch (rain-
# erosion tip, radome, front housing, base housing) on the frontal impact switch (FISA) cone - a cylinder with 19
# grooves that the sabot grips, a tapered tail to an aluminium fin adapter, a boom and six fins with bevelled leading
# edges, T-tabs on the tips and a twist for spin, a tracer in the fin. Three-piece aluminium sabot (painted black,
# yellow markings) held by a nylon obturator. Inside (from the text, laid out like the DM12 cut-away in the Munster
# tank museum, scaled to the 80 mm body): copper liner, Composition A3 fill, wave shaper, booster and the M774 base
# element.
cH = new_coll("HEATFS_M830A1_class")
LH = 778.0
rootH = bpy.data.objects.new("HEATFS_M830A1", None); cH.objects.link(rootH); rootH.empty_display_size = 0.1
hp = []
# nose: the cone runs straight from the tip (r 5.5) to the body (r 40 at 158 mm); r(s) = 5.5 + 0.218 s
hp.append(lathe("HEATFS_RainErosionTip", S([(0.0, 0.0), (2.0, 0.2), (3.6, 1.2), (4.6, 3.0), (5.3, 5.6), (5.4, 6.0), (0.0, 6.0)], LH), M_STAINLESS, seg=40, coll=cH))
hp.append(lathe("HEATFS_Radome", S([(0.0, 6.0), (5.5, 6.0), (14.0, 40.0), (0.0, 40.0)], LH), M_RADOME, seg=48, coll=cH))
hp.append(lathe("HEATFS_FrontHousing", S([(0.0, 40.0), (14.2, 40.0), (16.8, 52.0), (0.0, 52.0)], LH), M_HEAT, seg=48, coll=cH))
hp.append(lathe("HEATFS_BaseHousing", S([(0.0, 52.0), (17.0, 52.0), (18.6, 53.0), (18.6, 57.6), (18.1, 58.0), (0.0, 58.0)], LH), M_STAINLESS, seg=48, coll=cH))
# the body: a steel shell (closed outline: outside front to back, then the inside back to front). The FISA cone in
# front of the liner is hollow (the stand-off).
body = [(15.0, 58.0), (18.1, 58.0), (39.9, 158.0), (40.0, 160.0), (40.0, 275.0)]
for i in range(19):   # 19 grooves, 8 mm pitch
    x = 275.0 + 8.0 * i
    body += [(40.0, x), (39.0, x + 0.8), (39.0, x + 3.2), (40.0, x + 4.0)]
body += [(40.0, 431.0), (18.5, 482.0), (18.5, 485.0), (0.0, 485.0),
         (0.0, 476.0), (13.2, 476.0), (13.2, 410.0), (37.0, 410.0), (37.0, 168.0), (15.0, 61.0)]
hp.append(lathe("HEATFS_Body", S(body, LH), M_HEAT, seg=72, coll=cH, closed=True))
# the shaped charge: copper liner (half-angle about 27 deg, like the DM12 cut-away), the fill behind it with the
# wave shaper inside, the booster and the base element
hp.append(lathe("HEATFS_Liner", S([(0.0, 240.0), (36.9, 168.5), (36.9, 171.0), (0.0, 242.6)], LH), M_COPPER, seg=72, coll=cH, closed=True))
dome = [(22.0 * math.cos(t), 331.0 - 24.0 * math.sin(t)) for t in [math.pi / 2 * i / 10 for i in range(11)]]   # (22,331) .. (0,307)
fill = [(0.0, 242.6), (36.9, 171.0), (37.0, 171.0), (37.0, 410.0), (13.2, 410.0), (13.2, 394.0), (0.0, 394.0)]
expl = lathe("HEATFS_Explosive", S(fill, LH), M_EXPLOSIVE, seg=72, coll=cH, closed=True)
wave = lathe("HEATFS_WaveShaper", S(list(reversed(dome)) + [(0.0, 331.0)], LH), M_WAVESHAPER, seg=72, coll=cH, closed=True)
# the fill wraps the wave shaper: cut its shape out of the fill (a cavity drawn into a lathe outline would come out
# as a second shell facing the wrong way)
bo = expl.modifiers.new("Cavity", 'BOOLEAN'); bo.operation = 'DIFFERENCE'; bo.object = wave; bo.solver = 'EXACT'
bpy.context.view_layer.update()
me_cut = bpy.data.meshes.new_from_object(expl.evaluated_get(bpy.context.evaluated_depsgraph_get()))
expl.modifiers.remove(bo); old = expl.data; expl.data = me_cut; bpy.data.meshes.remove(old)
hp += [expl, wave]
hp.append(lathe("HEATFS_Booster", S([(0.0, 394.0), (13.2, 394.0), (13.2, 410.0), (0.0, 410.0)], LH), M_BRASS, seg=40, coll=cH, closed=True))
hp.append(lathe("HEATFS_BaseElement", S([(0.0, 410.0), (13.2, 410.0), (13.2, 476.0), (0.0, 476.0)], LH), M_STEEL, seg=40, coll=cH, closed=True))
# tail: fin adapter, boom, tracer
hp.append(lathe("HEATFS_FinAdapter", S([(0.0, 485.0), (18.5, 485.0), (18.2, 500.0), (17.2, 522.0), (16.8, 524.0), (0.0, 524.0)], LH), M_ALU, seg=48, coll=cH))
hp.append(lathe("HEATFS_Boom", S([(0.0, 524.0), (16.8, 524.0), (16.5, 527.0), (16.5, 768.0), (15.5, 772.0), (11.0, 773.0), (0.0, 773.0)], LH), M_ALU, seg=48, coll=cH))
hp.append(lathe("HEATFS_Tracer", S([(0.0, 772.0), (10.5, 772.0), (10.5, 777.0), (8.0, 778.0), (0.0, 778.0)], LH), M_TRACER, seg=32, coll=cH))
# six fins: root 619..776 on the boom, leading edge swept to the tip at 668, span 96 mm over the T-tabs
for k in range(6):
    hp.append(fin(f"HEATFS_Fin_{k+1}", 16.0, 46.4, LH - 776.0, LH - 619.0, LH - 776.0, LH - 668.0, 3.0, 2.0, k * 60, M_ALU_FIN, cH,
                  le_bevel=6.0, cant=1.5, tab=(14.0, 1.6)))
# the sabot: full-bore front band with a dished front face, a narrower marked band, a ring, the rear band and the
# obturator; inside it grips the body's grooves and the tail taper. 296 mm long (162..461 from the tip).
hs = [(40.3, 164.5), (47.0, 168.0), (54.0, 167.0), (58.6, 162.5), (59.4, 162.0), (60.0, 163.0), (60.0, 174.0), (59.3, 175.0), (59.3, 177.0),
      (60.0, 178.0), (60.0, 232.5), (58.5, 235.0), (49.5, 237.5), (49.5, 343.0), (52.0, 346.0), (60.3, 356.0), (60.3, 366.0), (59.5, 367.5),
      (59.5, 432.0), (58.0, 433.0), (58.0, 459.5), (59.0, 460.5), (58.5, 461.0),
      (27.6, 461.0), (40.2, 430.5), (40.2, 427.0)]
for i in reversed(range(19)):   # ridges into the body's grooves
    x = 275.0 + 8.0 * i
    hs += [(40.1, x + 3.9), (39.15, x + 3.3), (39.15, x + 0.7), (40.1, x + 0.1)]
hs += [(40.2, 166.0)]
for k in range(3):
    hp.append(lathe(f"HEATFS_SabotSegment_{k+1}", S(hs, LH), M_HEAT, seg=120, a0=k * 120 + 0.35, a1=(k + 1) * 120 - 0.35, coll=cH, closed=True))
for k in range(3):   # the nylon obturator, a little over bore size
    hp.append(lathe(f"HEATFS_Obturator_{k+1}", S([(58.0, 433.5), (61.5, 435.0), (61.5, 459.0), (58.0, 459.5)], LH), M_NYLON, seg=120,
                    a0=k * 120 + 0.35, a1=(k + 1) * 120 - 0.35, coll=cH, closed=True))
# yellow stencil on the marked band ("black with yellow markings")
hp.append(stencil("HEATFS_Marking_1", ["CTG 120MM HEAT-MP-T", "M830A1", "LOT XX00X000-000"], 6.5, 49.5, 290.0, 90.0, LH, M_YELLOW, cH))
parent_all(rootH, hp)

for o in list(cA.objects) + list(cH.objects):
    if o.type == 'MESH': auto_smooth(o, 35)

# side by side: the HEAT-FS 0.25 m to the side
rootH.location = (0.25, 0.0, 0.0)

bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, "shells_120mm.blend"))

# one FBX per round (Unity: the round points along +Z after the axis conversion)
for root, coll, name in ((rootA, cA, "APFSDS_M829A4_class"), (rootH, cH, "HEATFS_M830A1_class")):
    loc = root.location.copy(); root.location = (0, 0, 0)
    bpy.ops.object.select_all(action='DESELECT')
    for o in coll.objects: o.select_set(True)
    bpy.context.view_layer.objects.active = root
    bpy.ops.export_scene.fbx(filepath=os.path.join(OUT, name + ".fbx"), use_selection=True, apply_unit_scale=True,
                             axis_forward='Y', axis_up='Z', object_types={'EMPTY', 'MESH'}, mesh_smooth_type='FACE')
    root.location = loc

# report: sizes
def bbox(objs):
    lo = Vector((1e9,) * 3); hi = Vector((-1e9,) * 3)
    for o in objs:
        if o.type != 'MESH': continue
        for c in o.bound_box:
            w = o.matrix_world @ Vector(c)
            lo = Vector(map(min, lo, w)); hi = Vector(map(max, hi, w))
    return lo, hi
bpy.context.view_layer.update()
with open(os.path.join(OUT, "build_report.txt"), "w", encoding="utf-8") as f:
    for coll in (cA, cH):
        lo, hi = bbox(coll.objects)
        f.write(f"{coll.name}: length {(hi.y - lo.y) * 1000:.1f} mm, max diameter {(hi.x - lo.x) * 1000:.1f} mm, "
                f"{sum(len(o.data.polygons) for o in coll.objects if o.type == 'MESH')} faces, {len(coll.objects)} objects\n")
print("BUILD OK")
