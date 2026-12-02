// The 120 mm rounds' models (Resources/TankRigFX/Shells/Shells120.fbx, made in Blender from public US Army drawings:
// an M829A4-class APFSDS and an M830A1-class HEAT-MP-T). Per round: the part that flies on (APFSDS: the dart;
// HEAT-FS: the sub-calibre projectile) and its three sabot pieces, all with the origin at the nose tip in one frame.
// The meshes are turned here so the nose points along +Z; materials are HDRP Lit, made from the model's material names.
using System.Collections.Generic;
using TankRig.Sights;
using UnityEngine;

namespace TankRig.FX
{
    public static class ShellModels
    {
        public class Piece
        {
            public Mesh mesh;
            public Material[] materials;
            public Matrix4x4 align;     // mesh space -> round space (nose at the origin, +Z forward)
            public Vector3 centre;      // the piece's middle in round space (a sabot piece tumbles about it)
        }
        public class Model
        {
            public Piece flier;                      // the part that flies on
            public Piece[] sabot = new Piece[0];     // the three pieces
            public float length;                     // nose to tail (m)
        }

        static bool loaded;
        static Model apfsds, heat;
        static readonly Dictionary<string, Material> mats = new Dictionary<string, Material>();

        /// <summary>The model for a kind of shell (null when the models are missing).</summary>
        public static Model For(ShellKind kind)
        {
            Load();
            return kind == ShellKind.APFSDS ? apfsds : kind == ShellKind.HEATFS || kind == ShellKind.HE ? heat : null;
        }

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            var go = Resources.Load<GameObject>("TankRigFX/Shells/Shells120");
            if (!go) { Debug.LogWarning("[TankRig] Shells120 model not found: shells are drawn without models"); return; }
            apfsds = Make(go, "APFSDS_Dart", "APFSDS_Sabot_");
            heat = Make(go, "HEATFS_Projectile", "HEATFS_Sabot_");
        }

        static Model Make(GameObject root, string flierName, string sabotPrefix)
        {
            var fl = Find(root.transform, flierName);
            if (!fl) return null;
            // the nose is the origin and the round lies off to one side of it along one axis: that axis, the other way, is forward
            var mf = fl.GetComponent<MeshFilter>();
            Vector3 c = Matrix4x4.TRS(Vector3.zero, fl.rotation, fl.lossyScale).MultiplyPoint3x4(mf.sharedMesh.bounds.center);   // (after the importer's node transform)
            int ax = Mathf.Abs(c.x) > Mathf.Abs(c.y) ? (Mathf.Abs(c.x) > Mathf.Abs(c.z) ? 0 : 2) : (Mathf.Abs(c.y) > Mathf.Abs(c.z) ? 1 : 2);
            Vector3 nose = Vector3.zero; nose[ax] = -Mathf.Sign(c[ax]);
            var m = new Model { length = 2f * Mathf.Abs(c[ax]) };   // the nose is at the origin: the middle is half way
            Quaternion turn = Quaternion.FromToRotation(nose, Vector3.forward);
            m.flier = MakePiece(fl, turn);
            var list = new List<Piece>();
            for (int i = 1; i <= 3; i++) { var t = Find(root.transform, sabotPrefix + i); if (t) list.Add(MakePiece(t, turn)); }
            m.sabot = list.ToArray();
            return m;
        }

        static Piece MakePiece(Transform t, Quaternion turn)
        {
            var mf = t.GetComponent<MeshFilter>(); var mr = t.GetComponent<MeshRenderer>();
            // the importer's transform of the node (scale, axis conversion) and then the turn to +Z
            var align = Matrix4x4.Rotate(turn) * Matrix4x4.TRS(Vector3.zero, t.rotation, t.lossyScale);
            var src = mr ? mr.sharedMaterials : new Material[0];
            var ms = new Material[mf.sharedMesh.subMeshCount];
            for (int i = 0; i < ms.Length; i++) ms[i] = MaterialFor(i < src.Length && src[i] ? src[i] : null);
            return new Piece { mesh = mf.sharedMesh, materials = ms, align = align, centre = align.MultiplyPoint3x4(mf.sharedMesh.bounds.center) };
        }

        static Transform Find(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform c in t) { var r = Find(c, name); if (r) return r; }
            return null;
        }

        // the look of each part (linear albedo, metallic, roughness), as in the Blender file
        static readonly Dictionary<string, (Color c, float metal, float rough)> Looks = new Dictionary<string, (Color, float, float)>
        {
            { "Penetrator_DU",    (new Color(0.16f, 0.16f, 0.17f), 1f, 0.42f) },
            { "Steel_Tip_Dark",   (new Color(0.16f, 0.16f, 0.17f), 1f, 0.35f) },
            { "Aluminium_Fins",   (new Color(0.72f, 0.70f, 0.62f), 1f, 0.38f) },
            { "Aluminium",        (new Color(0.80f, 0.81f, 0.83f), 1f, 0.32f) },
            { "Tracer_Pot",       (new Color(0.35f, 0.22f, 0.12f), 1f, 0.40f) },
            { "Sabot_Composite",  (new Color(0.022f, 0.022f, 0.024f), 0f, 0.62f) },
            { "Obturator_Nylon",  (new Color(0.85f, 0.83f, 0.78f), 0f, 0.55f) },
            { "Stencil_White",    (new Color(0.82f, 0.82f, 0.78f), 0f, 0.60f) },
            { "Stainless",        (new Color(0.70f, 0.70f, 0.72f), 1f, 0.22f) },
            { "HEAT_Body_Black",  (new Color(0.015f, 0.015f, 0.015f), 0f, 0.62f) },
            { "Radome_Yellow",    (new Color(0.80f, 0.62f, 0.12f), 0f, 0.45f) },
            { "Marking_Yellow",   (new Color(0.85f, 0.65f, 0.05f), 0f, 0.50f) },
        };

        static Material MaterialFor(Material src)
        {
            string key = src ? src.name.Replace(" (Instance)", "") : "";
            if (mats.TryGetValue(key, out var m) && m) return m;
            var sh = Shader.Find("HDRP/Lit");
            if (!sh) return mats[key] = src;
            m = new Material(sh) { name = "Shell " + key, hideFlags = HideFlags.DontSave };
            if (Looks.TryGetValue(key, out var look))
            {
                m.SetColor("_BaseColor", look.c.gamma);   // (a colour property: sRGB)
                m.SetFloat("_Metallic", look.metal);
                m.SetFloat("_Smoothness", 1f - look.rough);
            }
            else if (src && src.HasProperty("_BaseColor")) m.SetColor("_BaseColor", src.GetColor("_BaseColor"));
            return mats[key] = m;
        }
    }
}
