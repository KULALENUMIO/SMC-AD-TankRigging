using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TankRig.Editor
{
    // ④ ポイント, the openings a wreck's fire comes out of (TankWreck): cupolas, hatches, blow-off panels, engine grilles;
    // and the gun's flame and smoke (TankWreck.gunFire...).
    // Each is a round or square plate stuck on the hull or the turret: placed by clicking the tank's surface, slid along
    // the surface (on the block grid when snapping is on), resized by the squares on its rim.
    public partial class TankRigBuilderWindow
    {
        [SerializeField] int openingSel = -1;

        static readonly TankOpening.Kind[] OpeningKinds = { TankOpening.Kind.Cupola, TankOpening.Kind.Hatch, TankOpening.Kind.BlowOffPanel, TankOpening.Kind.EngineGrille };

        static Color OpeningColor(TankOpening.Kind k) => k switch
        {
            TankOpening.Kind.Cupola => new Color(1f, 0.75f, 0.25f),
            TankOpening.Kind.Hatch => new Color(1f, 0.55f, 0.2f),
            TankOpening.Kind.BlowOffPanel => new Color(1f, 0.3f, 0.25f),
            _ => new Color(0.75f, 0.6f, 1f),
        };

        /// <summary>Placing target for opening 'index' (-1 - kind: a new one of that kind).</summary>
        static Target OpeningTarget(int index) => new Target { kind = TargetKind.Opening, index = index };

        List<TankOpening> Openings
        {
            get
            {
                if (setup.openings == null) setup.openings = new List<TankOpening>();
                return setup.openings;
            }
        }

        string OpeningName(int i)
        {
            var o = Openings[i];
            int n = 0, same = 0;
            for (int k = 0; k < Openings.Count; k++)
                if (Openings[k] != null && Openings[k].kind == o.kind) { same++; if (k <= i) n++; }
            return TankOpening.Label(o.kind) + (same > 1 ? " " + n : "");
        }

        // ------------------------------------------------------------------ window

        void DrawOpenings()
        {
            Section("撃破の演出: 火の出る所");
            EditorGUILayout.HelpBox("撃破されたときに炎が出る所です。キューポラ・ハッチからは誘爆の炎が噴き出し、ブローオフパネルがあれば誘爆の炎は主にそこから上へ抜けます。エンジングリルは機関室の火の場所です。置いていない種類は形から推定します。\n" +
                                    "下のボタンで種類を選び、シーンビューで戦車の表面をクリックすると、その面に板が貼られます。板の中央の四角で表面に沿って移動（スナップ中はグリッドに沿う）、矢印で浮かせる、縁の小さな四角で大きさを変えます。",
                MessageType.None);
            var list = Openings;
            float block = TankRigBuilder.BlockSize(setup);
            for (int i = 0; i < list.Count; i++)
            {
                var o = list[i];
                if (o == null) continue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool sel = openingSel == i && focus.kind == TargetKind.Opening;
                    var c = GUI.color;
                    GUI.color = Color.Lerp(Color.white, OpeningColor(o.kind), 0.6f);
                    GUILayout.Label("■", GUILayout.Width(14f));
                    GUI.color = c;
                    string shape = o.shape == TankOpening.Shape.Circle ? $"円 {o.size.x / block:0.##}" : $"四角 {o.size.x / block:0.##}×{o.size.y / block:0.##}";
                    string where = o.part == TankOpening.Part.Turret ? "砲塔" : "車体";
                    GUILayout.Label($"{OpeningName(i)}（{where}、{shape} ブロック{(o.mirror ? "、左右対称" : "")}）", sel ? EditorStyles.boldLabel : EditorStyles.label);
                    if (GUILayout.Button(sel ? "● 選択中" : "選ぶ", GUILayout.Width(64f))) SelectOpening(i);
                    if (GUILayout.Button(new GUIContent("×", "この板を消す"), GUILayout.Width(22f)))
                    {
                        Undo.RecordObject(setup, "火の出る所を消す");
                        list.RemoveAt(i);
                        EditorUtility.SetDirty(setup);
                        if (openingSel == i) { openingSel = -1; if (focus.kind == TargetKind.Opening) focus = Target.Track; }
                        else if (openingSel > i) openingSel--;
                        placing = null;
                        SceneView.RepaintAll();
                        GUIUtility.ExitGUI();
                    }
                }
            }
            if (list.Count == 0) EditorGUILayout.LabelField("（まだありません。すべて形から推定します）", EditorStyles.miniLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("＋ 追加", "押してからシーンビューで戦車の表面をクリックします（Esc で中止）"));
                foreach (var k in OpeningKinds)
                {
                    var t = OpeningTarget(-1 - (int)k);
                    bool active = placing.HasValue && placing.Value.Is(t);
                    var bg = GUI.backgroundColor;
                    if (active) GUI.backgroundColor = new Color(0.4f, 1f, 0.5f);
                    if (GUILayout.Button(active ? "クリック待ち…" : TankOpening.Label(k), EditorStyles.miniButton))
                    {
                        placing = active ? (Target?)null : t;
                        SceneView.lastActiveSceneView?.Focus();
                    }
                    GUI.backgroundColor = bg;
                }
            }

            if (openingSel >= 0 && openingSel < list.Count && list[openingSel] != null && focus.kind == TargetKind.Opening) DrawOpeningDetail(openingSel);
            DrawGunFire();
        }

        /// <summary>The gun's flame and smoke when knocked out (TankWreck.gunFire...): kept in the setup, handed to the wreck
        /// at 「戦車を完成させる」 - and at once on a finished tank (in play too: the wreck reads them each frame).</summary>
        void DrawGunFire()
        {
            Section("撃破の演出: 砲身の炎と煙");
            EditorGUILayout.HelpBox("車内の弾薬に火が回ると、燃える装薬のガスが砲身を通って砲口から噴き出します。2 小規模火災: 薄い煙がちょろちょろ出て、しばらくして炎が噴き出し、落ち着いて煙に。3 大規模火災: 最初から炎が噴き出し、落ち着いて煙に。\n" +
                                    "長さと太さは 7 m の車体での値で、車体の大きさに合わせて伸び縮みします（小規模火災は長さ 0.75 倍・太さ 0.9 倍）。完成済みの戦車にはすぐ反映され、プレイ中に燃えている炎にも効きます。",
                MessageType.None);
            EditorGUI.BeginChangeCheck();
            bool on = EditorGUILayout.Toggle(new GUIContent("砲口から炎と煙を出す", "オフ: 撃破されても砲口からは何も出ない"), setup.gunFire);
            Vector2 delay = setup.gunFireDelay;
            float time = setup.gunFlameTime, len = setup.gunFlameLength, wid = setup.gunFlameWidth, sw = setup.gunSmokeWidth;
            using (new EditorGUI.DisabledScope(!on))
            {
                float a = delay.x, b = delay.y;
                EditorGUILayout.MinMaxSlider(new GUIContent($"炎が噴き出すまで {a:0}〜{b:0} 秒", "2 小規模火災で、撃破から炎が噴き出すまで（この間の乱数）。3 は撃破の直後"), ref a, ref b, 0f, 120f);
                delay = new Vector2(Mathf.Round(a), Mathf.Round(b));
                time = EditorGUILayout.Slider(new GUIContent("炎が噴いている時間（秒）", "目安。乱数で前後し、2 は短め"), time, 2f, 40f);
                len = EditorGUILayout.Slider(new GUIContent("炎の長さ（m）", "砲口から炎の先まで"), len, 1f, 20f);
                wid = EditorGUILayout.Slider(new GUIContent("炎の太さ（m）", "炎の芯の太さ。炎の上に昇る白い煙の幅もこれに付いてくる"), wid, 0.1f, 2.5f);
                sw = EditorGUILayout.Slider(new GUIContent("煙の太さ（倍）", "砲口から出る煙（炎の前の薄い煙、炎のあとの煙）の太さの倍率"), sw, 0.2f, 3f);
            }
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(setup, "砲身の炎と煙");
                setup.gunFire = on; setup.gunFireDelay = delay; setup.gunFlameTime = time;
                setup.gunFlameLength = len; setup.gunFlameWidth = wid; setup.gunSmokeWidth = sw;
                EditorUtility.SetDirty(setup);
                if (setup.TryGetComponent<TankWreck>(out var wreck))
                {
                    Undo.RecordObject(wreck, "砲身の炎と煙");
                    TankRigBuilder.ApplyGunFire(setup, wreck);
                    EditorUtility.SetDirty(wreck);
                }
            }
            if (GUILayout.Button(new GUIContent("既定に戻す", "炎が噴き出すまで 15〜35 秒、12 秒、長さ 8 m、太さ 0.6 m、煙 1 倍"), EditorStyles.miniButton, GUILayout.Width(90f)))
            {
                Undo.RecordObject(setup, "砲身の炎と煙を既定に戻す");
                setup.gunFire = true; setup.gunFireDelay = new Vector2(15f, 35f); setup.gunFlameTime = 12f;
                setup.gunFlameLength = 8f; setup.gunFlameWidth = 0.6f; setup.gunSmokeWidth = 1f;
                EditorUtility.SetDirty(setup);
                if (setup.TryGetComponent<TankWreck>(out var wreck)) { Undo.RecordObject(wreck, "砲身の炎と煙を既定に戻す"); TankRigBuilder.ApplyGunFire(setup, wreck); EditorUtility.SetDirty(wreck); }
            }
        }

        void DrawOpeningDetail(int i)
        {
            var o = Openings[i];
            float block = TankRigBuilder.BlockSize(setup);
            SubHeader(OpeningName(i));
            EditorGUI.BeginChangeCheck();
            int kind = EditorGUILayout.Popup("種類", System.Array.IndexOf(OpeningKinds, o.kind), System.Array.ConvertAll(OpeningKinds, TankOpening.Label));
            int shape = EditorGUILayout.Popup("形", (int)o.shape, new[] { "円形", "四角形" });
            Vector2 size = o.size / block;
            if (o.shape == TankOpening.Shape.Circle)
                size.x = EditorGUILayout.FloatField(new GUIContent("直径（ブロック）", $"{o.size.x:0.###} m"), size.x);
            else
            {
                size.x = EditorGUILayout.FloatField(new GUIContent("幅（ブロック）", $"左右 {o.size.x:0.###} m（板の向きで）"), size.x);
                size.y = EditorGUILayout.FloatField(new GUIContent("長さ（ブロック）", $"前後 {o.size.y:0.###} m（板の向きで）"), size.y);
            }
            bool mirror = EditorGUILayout.Toggle(new GUIContent("左右対称", "反対側の同じ位置にもある（ブローオフパネル・グリルなど）"), o.mirror);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(setup, "火の出る所の変更");
                o.kind = OpeningKinds[Mathf.Clamp(kind, 0, OpeningKinds.Length - 1)];
                o.shape = (TankOpening.Shape)shape;
                size = Vector2.Max(size, Vector2.one * 0.1f);
                o.size = o.shape == TankOpening.Shape.Circle ? new Vector2(size.x, size.x) * block : size * block;
                o.mirror = mirror;
                EditorUtility.SetDirty(setup);
                SceneView.RepaintAll();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("付いている所", "クリックした面が砲塔なら砲塔（砲塔と一緒に回り、4 では一緒に飛ぶ）"));
                EditorGUILayout.LabelField(o.part == TankOpening.Part.Turret ? "砲塔" : "車体");
                bool active = placing.HasValue && placing.Value.Is(OpeningTarget(i));
                if (GUILayout.Button(active ? "クリック待ち…" : "クリックで置き直す", GUILayout.Width(120f)))
                {
                    placing = active ? (Target?)null : OpeningTarget(i);
                    SceneView.lastActiveSceneView?.Focus();
                }
            }
        }

        void SelectOpening(int i)
        {
            openingSel = i;
            Select(OpeningTarget(i));
        }

        // ------------------------------------------------------------------ placing

        Transform OpeningAnchor(TankOpening o) => o.part == TankOpening.Part.Turret && setup.turret ? setup.turret : setup.transform;

        /// <summary>A click on the tank's surface: a new plate of a kind (index &lt; 0) or opening 'index' put there.</summary>
        void PlaceOpening(int index, MeshRaycast.Hit hit)
        {
            Undo.RecordObject(setup, "火の出る所を置く");
            var list = Openings;
            TankOpening o;
            if (index < 0)
            {
                o = TankOpening.Default((TankOpening.Kind)(-1 - index));
                list.Add(o);
                index = list.Count - 1;
            }
            else o = list[index];
            o.part = setup.turret && hit.transform && hit.transform.IsChildOf(setup.turret) ? TankOpening.Part.Turret : TankOpening.Part.Hull;
            var root = setup.transform;
            Vector3 n = hit.normal.normalized;
            // the plate's length runs along the tank (on a front / rear face: up the face)
            Vector3 fwd = Vector3.ProjectOnPlane(root.forward, n);
            if (fwd.sqrMagnitude < 0.05f) fwd = Vector3.ProjectOnPlane(root.up, n);
            Vector3 p = SnapOnPlane(hit.point, n);
            var anchor = OpeningAnchor(o);
            o.position = anchor.InverseTransformPoint(p + n * 0.01f);
            o.rotation = Quaternion.Inverse(anchor.rotation) * PlateFrame(n, fwd);
            EditorUtility.SetDirty(setup);
            SelectOpening(index);
            status = OpeningName(index) + "を置きました。中央の四角で表面に沿って動かし、縁の四角で大きさを変えられます。";
        }

        /// <summary>A frame whose up is the normal and whose forward is 'fwd' (made perpendicular to it).</summary>
        static Quaternion PlateFrame(Vector3 normal, Vector3 fwd)
        {
            Vector3 f = Vector3.ProjectOnPlane(fwd, normal);
            if (f.sqrMagnitude < 1e-6f) f = Vector3.ProjectOnPlane(Vector3.forward, normal);
            if (f.sqrMagnitude < 1e-6f) f = Vector3.ProjectOnPlane(Vector3.right, normal);
            return Quaternion.LookRotation(f.normalized, normal.normalized);
        }

        /// <summary>Snaps a point on a surface to the block grid along the surface only (not off it).</summary>
        Vector3 SnapOnPlane(Vector3 world, Vector3 normal)
        {
            float step = SnapStep;
            if (step <= 0f) return world;
            var frame = TankRigBuilder.GridFrame(setup);
            var inv = frame.inverse;
            Vector3 l = inv.MultiplyPoint3x4(world);
            int na = Dominant(inv.MultiplyVector(normal));
            Vector3 ph = TankRigBuilder.GridPhase(setup);
            for (int a = 0; a < 3; a++)
                if (a != na) l[a] = Mathf.Round((l[a] - ph[a]) / step) * step + ph[a];
            return frame.MultiplyPoint3x4(l);
        }

        /// <summary>Back onto the surface it slid over: along its normal, onto the part it belongs to.</summary>
        bool ToSurface(TankOpening o, Vector3 world, Vector3 normal, out Vector3 onSurface)
        {
            onSurface = world;
            var space = setup.model ? setup.model : setup.transform;
            var filters = new List<MeshFilter>();
            foreach (var mf in space.GetComponentsInChildren<MeshFilter>())
            {
                bool onTurret = setup.turret && mf.transform.IsChildOf(setup.turret);
                if (onTurret == (o.part == TankOpening.Part.Turret)) filters.Add(mf);
            }
            var ray = new Ray(world + normal * 0.4f, -normal);
            if (!MeshRaycast.Raycast(ray, filters, out var hit) || hit.distance > 0.9f) return false;
            onSurface = hit.point + normal * 0.01f;
            return true;
        }

        // ------------------------------------------------------------------ scene view

        void DrawOpeningHandles()
        {
            var list = setup.openings;
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var o = list[i];
                if (o == null) continue;
                bool sel = focus.kind == TargetKind.Opening && focus.index == i;
                if (o.mirror) DrawPlate(o.Mirrored(), OpeningColor(o.kind), false, null);
                DrawPlate(o, OpeningColor(o.kind), sel, OpeningName(i));
                if (!sel)
                {
                    var anchor = OpeningAnchor(o);
                    Vector3 c = anchor.TransformPoint(o.position);
                    float hs = HandleUtility.GetHandleSize(c);
                    Handles.color = OpeningColor(o.kind);
                    if (Handles.Button(c, anchor.rotation * o.rotation * Quaternion.Euler(90f, 0f, 0f), hs * 0.07f, hs * 0.09f, Handles.RectangleHandleCap))
                        SelectOpening(i);
                    continue;
                }
                EditOpening(o);
            }
        }

        void DrawPlate(TankOpening o, Color color, bool selected, string label)
        {
            var anchor = OpeningAnchor(o);
            Vector3 c = anchor.TransformPoint(o.position);
            Quaternion r = anchor.rotation * o.rotation;
            Vector3 n = r * Vector3.up, right = r * Vector3.right, fwd = r * Vector3.forward;
            Vector2 h = o.Half;
            var fill = new Color(color.r, color.g, color.b, selected ? 0.35f : label == null ? 0.08f : 0.2f);
            var line = new Color(color.r, color.g, color.b, label == null ? 0.45f : 1f);
            if (o.shape == TankOpening.Shape.Circle)
            {
                Handles.color = fill;
                Handles.DrawSolidDisc(c, n, h.x);
                Handles.color = line;
                Handles.DrawWireDisc(c, n, h.x, selected ? 3f : 1.5f);
            }
            else
            {
                var q = new[] { c - right * h.x - fwd * h.y, c - right * h.x + fwd * h.y, c + right * h.x + fwd * h.y, c + right * h.x - fwd * h.y };
                Handles.DrawSolidRectangleWithOutline(q, fill, line);
                if (selected) { Handles.color = line; Handles.DrawAAPolyLine(3f, q[0], q[1], q[2], q[3], q[0]); }
            }
            // which way the fire goes: out of the surface
            Handles.color = line;
            float hs = HandleUtility.GetHandleSize(c);
            Handles.DrawDottedLine(c, c + n * hs * 0.5f, 3f);
            if (label != null) Handles.Label(c + n * hs * 0.55f, label);
        }

        void EditOpening(TankOpening o)
        {
            var anchor = OpeningAnchor(o);
            Vector3 c = anchor.TransformPoint(o.position);
            Quaternion r = anchor.rotation * o.rotation;
            Vector3 n = r * Vector3.up, right = r * Vector3.right, fwd = r * Vector3.forward;
            float hs = HandleUtility.GetHandleSize(c);
            Color color = OpeningColor(o.kind);
            float block = TankRigBuilder.BlockSize(setup);

            if (Tools.current == Tool.Rotate)
            {
                // turn it on the surface (about its normal), or tilt it freely
                EditorGUI.BeginChangeCheck();
                Quaternion nr = view != ViewMode.Free
                    ? Handles.Disc(r, c, SceneView.currentDrawingSceneView.camera.transform.forward, hs * 0.8f, false, 0f)
                    : Handles.RotationHandle(r, c);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(setup, "火の出る所の回転");
                    o.rotation = Quaternion.Inverse(anchor.rotation) * nr;
                    EditorUtility.SetDirty(setup);
                }
                return;
            }

            // slide along the surface (snapped on it), sticking to the surface it moves over
            Handles.color = color;
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.Slider2D(c, n, right, fwd, hs * 0.12f, Handles.RectangleHandleCap, Vector2.zero);
            if (EditorGUI.EndChangeCheck())
            {
                Vector3 p = SnapOnPlane(moved, n);
                if (ToSurface(o, p, n, out var s)) p = s;
                Undo.RecordObject(setup, "火の出る所の移動");
                o.position = anchor.InverseTransformPoint(p);
                EditorUtility.SetDirty(setup);
                c = p;
            }
            // lift it off / sink it in (a raised cupola, a recessed grille)
            EditorGUI.BeginChangeCheck();
            Vector3 lifted = Handles.Slider(c, n, hs * 0.6f, Handles.ArrowHandleCap, 0f);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(setup, "火の出る所の移動");
                o.position = anchor.InverseTransformPoint(lifted);
                EditorUtility.SetDirty(setup);
            }

            // size: squares on the rim (the plate grows both ways about its centre)
            float step = SnapStep > 0f ? SnapStep : 0f;
            float Snap(float v) => step > 0f ? Mathf.Max(step, Mathf.Round(v / step) * step) : Mathf.Max(0.05f, v);
            Vector2 h = o.Half;
            Handles.color = Color.Lerp(color, Color.white, 0.4f);
            EditorGUI.BeginChangeCheck();
            Vector3 ex = Handles.Slider(c + right * h.x, right, hs * 0.06f, Handles.CubeHandleCap, 0f);
            if (EditorGUI.EndChangeCheck())
            {
                float w = Snap(2f * Vector3.Dot(ex - c, right));
                Undo.RecordObject(setup, "火の出る所の大きさ");
                o.size = o.shape == TankOpening.Shape.Circle ? new Vector2(w, w) : new Vector2(w, o.size.y);
                EditorUtility.SetDirty(setup);
                Repaint();
            }
            if (o.shape == TankOpening.Shape.Rectangle)
            {
                EditorGUI.BeginChangeCheck();
                Vector3 ez = Handles.Slider(c + fwd * h.y, fwd, hs * 0.06f, Handles.CubeHandleCap, 0f);
                if (EditorGUI.EndChangeCheck())
                {
                    float l = Snap(2f * Vector3.Dot(ez - c, fwd));
                    Undo.RecordObject(setup, "火の出る所の大きさ");
                    o.size = new Vector2(o.size.x, l);
                    EditorUtility.SetDirty(setup);
                    Repaint();
                }
            }
            string dims = o.shape == TankOpening.Shape.Circle ? $"直径 {o.size.x / block:0.##}" : $"{o.size.x / block:0.##} × {o.size.y / block:0.##}";
            Handles.Label(c - n * hs * 0.2f + right * h.x, dims + " ブロック");
        }
    }
}
