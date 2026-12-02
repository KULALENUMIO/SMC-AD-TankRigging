using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace TankRig
{
    /// <summary>
    /// A plain turret ring: a matt, dark metal cylinder on the turret's rotation axis between the hull roof and the
    /// turret. Sizes are in Scrap Mechanic blocks (<see cref="TankRigSetup.blockSize"/>, 0.25 m).
    /// When the ring is taller than the gap between the hull roof and the turret, the turret is lifted by the
    /// difference so the ring stands on the roof and the turret on the ring (<see cref="liftTurret"/>); a ring that fits
    /// the gap hangs from the turret's bottom. The lift is kept in <see cref="AppliedLift"/> and taken back when the
    /// ring is turned off or removed. The cylinder itself is not saved with the scene (made again on load) and stays
    /// with the hull when the turret turns.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("SMC-AD/Tank Rigging/Turret Ring")]
    public class TurretRing : MonoBehaviour
    {
        [Tooltip("高さ（ブロック）")] [Min(0.01f)] public float heightBlocks = 0.2f;
        [Tooltip("直径（ブロック）")] [Range(1f, 20f)] public float diameterBlocks = 5f;
        [Tooltip("リングが砲塔と車体の隙間より高いとき、その分だけ砲塔を持ち上げる")] public bool liftTurret = true;
        [Tooltip("車体側の調整（ブロック）: リングの下端が載る高さ。マイナスでリングが車体に沈み、そのぶん砲塔も下がる（出っ張った部品に載って浮いて見えるとき）。リングが車体に載っている（持ち上げている）ときに効く")]
        [UnityEngine.Serialization.FormerlySerializedAs("liftOffsetBlocks")]
        [Range(-1f, 1f)] public float hullOffsetBlocks;
        [Tooltip("砲塔側の調整（ブロック）: リングの上端が当たる高さ。プラスでリングの上端が砲塔に食い込み、そのぶん砲塔が下がる（砲塔の底から出っ張った部品にリングが当たっているとき）。マイナスで上端が下がる")]
        [Range(-1f, 1f)] public float turretOffsetBlocks;
        [Tooltip("マテリアル（空なら黒っぽい非光沢の金属を作る）")] public Material material;

        // measured in the editor (the model's meshes are usually not readable in play mode / builds) and kept:
        // distances along the axis from the turret's pivot without the lift
        [SerializeField, HideInInspector] float measuredBottom;   // the turret's underside within the ring
        [SerializeField, HideInInspector] float measuredRoof;     // the hull roof under the ring (NaN: none found)
        [SerializeField, HideInInspector] float measuredRadius;
        [SerializeField, HideInInspector] Transform measuredTurret;
        [SerializeField, HideInInspector] Transform liftedTurret;
        [SerializeField, HideInInspector] float appliedLift;       // how far the turret is moved up along its axis now

        GameObject ring;
        Mesh mesh;
        Material fallback;

        /// <summary>The cylinder made by the last <see cref="Rebuild"/> (null when there is no turret).</summary>
        public Transform Ring => ring ? ring.transform : null;
        /// <summary>How far the turret is lifted now (m, along its axis).</summary>
        public float AppliedLift => liftedTurret ? appliedLift : 0f;
        /// <summary>Gap between the hull roof and the turret's bottom without the lift (m; NaN when no roof was found).</summary>
        public float Gap => measuredBottom - measuredRoof;

        void OnEnable() => Rebuild();

        void OnDisable()
        {
            Clear();
            if (!enabled) RemoveLift();   // turned off (not a scene / script reload)
        }

        void OnValidate()
        {
#if UNITY_EDITOR
            // objects can't be made or destroyed inside OnValidate: rebuild right after it
            UnityEditor.EditorApplication.delayCall += () => { if (this && isActiveAndEnabled) Rebuild(); };
#endif
        }

        void OnDestroy()
        {
            if (fallback) { if (Application.isPlaying) Destroy(fallback); else DestroyImmediate(fallback); }
#if UNITY_EDITOR
            // component removed in the editor: put the turret back (not when entering play mode or closing the scene)
            if (!Application.isPlaying && !UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode && gameObject.scene.isLoaded)
                RemoveLift();
#endif
        }

        void Clear()
        {
            if (ring) { if (Application.isPlaying) Destroy(ring); else DestroyImmediate(ring); }
            if (mesh) { if (Application.isPlaying) Destroy(mesh); else DestroyImmediate(mesh); }
            ring = null;
            mesh = null;
        }

        /// <summary>The turret and its rotation axis (world, pointing up): from the tank controller, else the builder's setup.</summary>
        bool Turret(out Transform turret, out Vector3 up, out float block)
        {
            turret = null;
            Vector3 axisLocal = Vector3.up;
            block = 0.25f;
            var setup = GetComponent<TankRigSetup>();
            if (setup) block = Mathf.Max(0.01f, setup.blockSize);
            var tank = GetComponent<TankController>();
            if (tank && tank.turret) { turret = tank.turret; axisLocal = tank.turretAxisLocal; }
            else if (setup && setup.turret) { turret = setup.turret; axisLocal = setup.turretAxisLocal; }
            up = Vector3.up;
            if (!turret) return false;
            up = turret.TransformDirection(axisLocal).normalized;
            if (up.sqrMagnitude < 0.5f) up = transform.up;
            if (Vector3.Dot(up, transform.up) < 0f) up = -up;   // the axis may be stored either way round
            return true;
        }

        /// <summary>Move the turret back down by the lift this ring gave it.</summary>
        public void RemoveLift()
        {
            if (liftedTurret && Mathf.Abs(appliedLift) > 1e-6f && Turret(out var turret, out var up, out _) && turret == liftedTurret)
            {
#if UNITY_EDITOR
                if (!Application.isPlaying) UnityEditor.Undo.RecordObject(turret, "ターレットリング");
#endif
                turret.position -= up * appliedLift;
            }
            appliedLift = 0f;
            liftedTurret = null;
            MarkDirty();
        }

        void MarkDirty()
        {
#if UNITY_EDITOR
            if (!Application.isPlaying) UnityEditor.EditorUtility.SetDirty(this);
#endif
        }

        /// <summary>Measure (in the editor), lift the turret as needed and make the cylinder again.</summary>
        public void Rebuild()
        {
            Clear();
            if (!Turret(out var turret, out var up, out float block)) return;
            if (liftedTurret && liftedTurret != turret) RemoveLift();   // the turret was changed: give the old one back

            float h = heightBlocks * block, r = diameterBlocks * block * 0.5f;
            float lifted = liftedTurret == turret ? appliedLift : 0f;
            Vector3 pivot0 = turret.position - up * lifted;   // where the pivot is without the lift

            if (!Application.isPlaying || measuredTurret != turret)
            {
                float bottom = Application.isPlaying ? float.NaN : MeasureBottom(turret, up, r);
                if (float.IsNaN(bottom)) bottom = BoundsBottom(turret, up, r);
                float roof = Application.isPlaying ? float.NaN : MeasureRoof(turret, pivot0, up, r, bottom);
                if (measuredTurret != turret || !Same(measuredBottom, bottom) || !Same(measuredRoof, roof) || !Same(measuredRadius, r))
                {
                    measuredTurret = turret;
                    measuredBottom = bottom;
                    measuredRoof = roof;
                    measuredRadius = r;
                    MarkDirty();
                }
            }

            // stand the turret on the ring when the ring is taller than the gap
            // where the ring's top meets the turret and its bottom meets the hull, each with its hand offset
            float bottomAt = measuredBottom + turretOffsetBlocks * block;
            float roofAt = measuredRoof + hullOffsetBlocks * block;
            float gap = bottomAt - roofAt;
            float lift = liftTurret && !float.IsNaN(gap) ? Mathf.Max(0f, h - gap) : 0f;
            if (!Same(lift, lifted))
            {
#if UNITY_EDITOR
                if (!Application.isPlaying) UnityEditor.Undo.RecordObject(turret, "ターレットリング");
#endif
                turret.position = pivot0 + up * lift;
                liftedTurret = lift > 0f ? turret : null;
                appliedLift = lift;
                MarkDirty();
            }

            // the ring: its top at the turret's bottom
            Vector3 top = pivot0 + up * (bottomAt + lift);
            Vector3 fwd = Vector3.ProjectOnPlane(transform.forward, up);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(transform.right, up);
            mesh = Cylinder(r, h);
            ring = new GameObject("Turret Ring") { hideFlags = HideFlags.DontSave | HideFlags.NotEditable };
            ring.transform.SetParent(turret.parent ? turret.parent : transform, false);
            ring.transform.SetPositionAndRotation(top, Quaternion.LookRotation(fwd, up));
            // object space must be metres: undo any scale of the parents
            ring.transform.localScale = Vector3.one;
            var ls = ring.transform.lossyScale;
            ring.transform.localScale = new Vector3(1f / Mathf.Max(1e-4f, ls.x), 1f / Mathf.Max(1e-4f, ls.y), 1f / Mathf.Max(1e-4f, ls.z));
            ring.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = ring.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material ? material : Fallback();
            mr.shadowCastingMode = ShadowCastingMode.On;
        }

        static bool Same(float a, float b) => (float.IsNaN(a) && float.IsNaN(b)) || Mathf.Abs(a - b) < 1e-4f;

        // ------------------------------------------------------------------ measuring

        static IEnumerable<MeshFilter> Meshes(IEnumerable<MeshFilter> all)
        {
            foreach (var mf in all)
            {
                if (!mf.sharedMesh || (mf.gameObject.hideFlags & HideFlags.DontSave) != 0) continue;
                if (mf.TryGetComponent<Renderer>(out var r) && !r.enabled) continue;
                yield return mf;
            }
        }

        static IEnumerable<MeshFilter> TurretMeshes(Transform turret) => Meshes(turret.GetComponentsInChildren<MeshFilter>());

        /// <summary>The other meshes of the tank (hull, wheels, decorations…): everything under the turret's parent's root model but the turret.</summary>
        IEnumerable<MeshFilter> HullMeshes(Transform turret)
        {
            foreach (var mf in Meshes(GetComponentsInChildren<MeshFilter>()))
                if (!mf.transform.IsChildOf(turret)) yield return mf;
        }

        /// <summary>
        /// Rays along the axis (centre and eight circles of 24, even by area, out to the ring's radius; only the band
        /// from <paramref name="inner"/> x radius outwards when inner > 0) against temporary colliders of
        /// <paramref name="meshes"/>; returns the hit offsets from <paramref name="pivot"/> along <paramref name="up"/>.
        /// Ray i starts at pivot + up * from and runs along up * dir.
        /// </summary>
        static List<float> Rays(IEnumerable<MeshFilter> meshes, Vector3 pivot, Vector3 up, float radius, float from, float dir, float length)
            => Rays(meshes, pivot, up, radius, 0f, from, dir, length, null);

        /// <summary>The ring rests on the hull under its rim: from this part of the radius outwards.</summary>
        public const float RimFraction = 0.8f;

        /// <summary>Debug: the last roof measurement's highest hits (mesh, distance from the axis, height).</summary>
        public static string LastRoofInfo;

        static List<float> Rays(IEnumerable<MeshFilter> meshes, Vector3 pivot, Vector3 up, float radius, float inner, float from, float dir, float length, List<string> names)
        {
            var result = new List<float>();
            var source = new Dictionary<Collider, string>();
            var temp = new List<GameObject>();
            var mine = new HashSet<Collider>();
            bool backfaces = Physics.queriesHitBackfaces;
            try
            {
                foreach (var mf in meshes)
                {
                    var go = new GameObject("TurretRing probe") { hideFlags = HideFlags.HideAndDontSave };
                    go.transform.SetPositionAndRotation(mf.transform.position, mf.transform.rotation);
                    go.transform.localScale = mf.transform.lossyScale;
                    var mc = go.AddComponent<MeshCollider>();
                    mc.sharedMesh = mf.sharedMesh;
                    temp.Add(go);
                    mine.Add(mc);
                    source[mc] = mf.name;
                }
                Physics.SyncTransforms();
                Physics.queriesHitBackfaces = true;   // mirrored models have their faces the other way round
                Vector3 a = Vector3.Cross(up, Mathf.Abs(up.x) < 0.9f ? Vector3.right : Vector3.forward).normalized, b = Vector3.Cross(up, a);
                var hits = new RaycastHit[64];
                void Ray(Vector3 o)
                {
                    o += up * from;
                    int n = Physics.RaycastNonAlloc(o, up * dir, hits, length, ~0, QueryTriggerInteraction.Collide);
                    float first = float.PositiveInfinity;
                    Collider which = null;
                    for (int i = 0; i < n; i++)
                        if (mine.Contains(hits[i].collider) && hits[i].distance < first) { first = hits[i].distance; which = hits[i].collider; }
                    if (float.IsInfinity(first)) return;
                    result.Add(from + dir * first);
                    names?.Add($"{source[which]} r {Vector3.ProjectOnPlane(o - pivot, up).magnitude:0.00}");
                }
                if (inner <= 0f) Ray(pivot);
                // circles spaced evenly by area between inner and 1 (x radius)
                const int Circles = 8;
                for (int c = 0; c < Circles; c++)
                    for (int k = 0; k < 24; k++)
                    {
                        float f = Mathf.Sqrt(inner * inner + (c + 0.5f) / Circles * (1f - inner * inner)), ang = k * Mathf.PI / 12f + c;
                        Ray(pivot + (a * Mathf.Cos(ang) + b * Mathf.Sin(ang)) * radius * f);
                    }
            }
            finally
            {
                Physics.queriesHitBackfaces = backfaces;
                foreach (var go in temp) DestroyImmediate(go);
            }
            return result;
        }

        /// <summary>The turret's underside within the ring: the lowest hit of rays up from below. Things hanging off the
        /// turret further out (barrel, chains, cloth, skirts) don't count. NaN when nothing was hit.</summary>
        static float MeasureBottom(Transform turret, Vector3 up, float radius)
        {
            var hits = Rays(TurretMeshes(turret), turret.position, up, radius, -6f, 1f, 12f);
            float low = float.NaN;
            foreach (float d in hits) if (float.IsNaN(low) || d < low) low = d;
            return low;
        }

        /// <summary>The hull roof under the ring (with the turret where it would be without the lift): the highest point
        /// under the ring's rim (outer 20 % of the radius) = what the ring rests on where it shows. Things inside the
        /// footprint (the bearing in the middle, bolts) end up hidden inside the ring. NaN when nothing was hit.</summary>
        float MeasureRoof(Transform turret, Vector3 pivot0, Vector3 up, float radius, float bottom)
        {
            var names = new List<string>();
            var hits = Rays(HullMeshes(turret), pivot0, up, radius, RimFraction, bottom - 0.002f, -1f, 3f, names);
            if (hits.Count == 0) { LastRoofInfo = "no hits"; return float.NaN; }
            float high = float.NaN;
            foreach (float d in hits) if (float.IsNaN(high) || d > high) high = d;
            var order = new List<int>();
            for (int i = 0; i < hits.Count; i++) order.Add(i);
            order.Sort((x, y) => hits[y].CompareTo(hits[x]));
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < Mathf.Min(6, order.Count); i++) sb.Append($"{names[order[i]]} h {hits[order[i]] * 100f:0.0} cm; ");
            LastRoofInfo = $"{hits.Count} hits, rest {high * 100f:0.0} cm, highest: {sb}";
            return high;
        }

        /// <summary>Without colliders: the lowest corner of the boxes of the turret meshes that reach over the ring.</summary>
        static float BoundsBottom(Transform turret, Vector3 up, float radius)
        {
            float low = float.NaN;
            foreach (var mf in TurretMeshes(turret))
            {
                var b = mf.sharedMesh.bounds;
                var rb = mf.TryGetComponent<Renderer>(out var r) ? r.bounds : new Bounds(mf.transform.position, Vector3.zero);
                if (Vector3.ProjectOnPlane(rb.center - turret.position, up).magnitude > radius + rb.extents.magnitude) continue;
                for (int i = 0; i < 8; i++)
                {
                    var c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    float d = Vector3.Dot(mf.transform.TransformPoint(c) - turret.position, up);
                    if (float.IsNaN(low) || d < low) low = d;
                }
            }
            return float.IsNaN(low) ? 0f : low;
        }

        // ------------------------------------------------------------------ look

        Material Fallback()
        {
            if (fallback) return fallback;
            var sh = Shader.Find("HDRP/Lit");
            if (!sh) return null;
            fallback = new Material(sh) { name = "Turret Ring", hideFlags = HideFlags.DontSave };
            Look(fallback);
            return fallback;
        }

        /// <summary>The ring's look on an HDRP/Lit material: dark grey metal, matt.</summary>
        public static void Look(Material m)
        {
            var c = new Color(0.075f, 0.075f, 0.08f, 1f);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.85f);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.22f);
        }

        // ------------------------------------------------------------------ mesh (metres, y = axis, top at 0)

        const int Segments = 96;

        static Mesh Cylinder(float r, float h)
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var uv = new List<Vector2>();
            var t = new List<int>();
            float circ = 2f * Mathf.PI * r;
            // side: smooth normals, one seam
            for (int i = 0; i <= Segments; i++)
            {
                float a = i * 2f * Mathf.PI / Segments;
                var d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                v.Add(d * r); n.Add(d); uv.Add(new Vector2(circ * i / Segments, 0f));
                v.Add(d * r - Vector3.up * h); n.Add(d); uv.Add(new Vector2(circ * i / Segments, -h));
            }
            for (int i = 0; i < Segments; i++)
            {
                int a = i * 2, b = a + 1, c = a + 2, d = a + 3;
                // clockwise seen from outside (Unity front face)
                t.Add(a); t.Add(c); t.Add(b);
                t.Add(b); t.Add(c); t.Add(d);
            }
            // caps
            foreach (float y in new[] { 0f, -h })
            {
                var nrm = y == 0f ? Vector3.up : Vector3.down;
                int centre = v.Count;
                v.Add(new Vector3(0f, y, 0f)); n.Add(nrm); uv.Add(Vector2.zero);
                for (int i = 0; i <= Segments; i++)
                {
                    float a = i * 2f * Mathf.PI / Segments;
                    var p = new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r);
                    v.Add(p); n.Add(nrm); uv.Add(new Vector2(p.x, p.z));
                }
                for (int i = 0; i < Segments; i++)
                {
                    int a = centre + 1 + i, b = a + 1;
                    if (y == 0f) { t.Add(centre); t.Add(b); t.Add(a); }
                    else { t.Add(centre); t.Add(a); t.Add(b); }
                }
            }
            var m = new Mesh { name = "Turret Ring", hideFlags = HideFlags.DontSave };
            m.SetVertices(v);
            m.SetNormals(n);
            m.SetUVs(0, uv);
            m.SetTriangles(t, 0);
            m.RecalculateTangents();
            m.RecalculateBounds();
            return m;
        }
    }
}
