using System.IO;
using UnityEditor;
using UnityEngine;

namespace TankRig.Editor
{
    /// <summary>Turret ring: the plain cylinder (<see cref="TurretRing"/>) and the interior (<see cref="TurretRingInterior"/>).</summary>
    public static class TankRigTurretRingSetup
    {
        [MenuItem("Tools/SMC-AD/戦車（Tank Rigging）/ターレットリング内装を付ける", priority = 62)]
        static void Add()
        {
            var tank = Selection.activeGameObject ? Selection.activeGameObject.GetComponentInParent<TankController>() : null;
            if (!tank) tank = Object.FindFirstObjectByType<TankController>();
            if (!tank || !tank.turret)
            {
                EditorUtility.DisplayDialog("ターレットリング内装", "砲塔のある戦車（Tank Controller）が見つかりません。先に「戦車を完成させる」を押してください。", "OK");
                return;
            }
            if (!tank.TryGetComponent<TurretRingInterior>(out var ring)) ring = Undo.AddComponent<TurretRingInterior>(tank.gameObject);
            Undo.RecordObject(ring, "ターレットリング内装");
            ring.tank = tank;
            ring.Rebuild();
            Selection.activeGameObject = tank.gameObject;
            Debug.Log($"[TankRig] {tank.name} にターレットリング内装を付けました（普段は非表示。「表示」のチェックか Show(車体側, 砲塔側) で出ます）。", tank);
        }

        // ------------------------------------------------------------------ plain ring

        /// <summary>Turn the plain ring on or off for a tank (the component stays, so the sizes are kept).</summary>
        public static TurretRing SetRing(GameObject tank, bool on)
        {
            tank.TryGetComponent<TurretRing>(out var ring);
            if (!on)
            {
                if (ring && ring.enabled)
                {
                    Undo.RecordObject(ring, "ターレットリング");
                    ring.enabled = false;   // OnDisable puts the turret back down
                }
                return ring;
            }
            if (!ring) ring = Undo.AddComponent<TurretRing>(tank);
            Undo.RecordObject(ring, "ターレットリング");
            ring.enabled = true;
            if (!ring.material) ring.material = RingMaterial();
            ring.Rebuild();
            return ring;
        }

        /// <summary>Assets/TankRig/Generated/TankRig_TurretRing.mat (HDRP/Lit, dark matt metal), made once and then kept.</summary>
        public static Material RingMaterial()
        {
            string path = TankFxFactory.Folder + "/TankRig_TurretRing.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m) return m;
            var sh = Shader.Find("HDRP/Lit");
            if (!sh) return null;
            Directory.CreateDirectory(TankFxFactory.Folder);
            m = new Material(sh) { name = "TankRig_TurretRing" };
            TurretRing.Look(m);
            UnityEngine.Rendering.HighDefinition.HDMaterial.ValidateMaterial(m);
            AssetDatabase.CreateAsset(m, path);
            AssetDatabase.SaveAssets();
            return m;
        }

        /// <summary>Builder window block: on/off, height and diameter in blocks.</summary>
        public static void DrawRingControls(TankRigSetup setup)
        {
            if (!setup) return;
            using (new EditorGUI.DisabledScope(!setup.turret))
            {
                setup.TryGetComponent<TurretRing>(out var ring);
                bool on = ring && ring.enabled;
                EditorGUI.BeginChangeCheck();
                bool want = EditorGUILayout.Toggle(new GUIContent("ターレットリングを付ける", "砲塔の回転軸を中心に、砲塔の下へ黒っぽい金属の円柱を付けます"), on);
                if (EditorGUI.EndChangeCheck())
                {
                    ring = SetRing(setup.gameObject, want);
                    on = want;
                }
                if (!on || !ring) return;
                using (new EditorGUI.IndentLevelScope())
                {
                    EditorGUI.BeginChangeCheck();
                    float h = EditorGUILayout.Slider(new GUIContent("高さ（ブロック）", "車体の屋根から砲塔の底までの高さ。隙間より高いと砲塔をその分持ち上げる"), ring.heightBlocks, 0.05f, 2f);
                    float d = EditorGUILayout.Slider(new GUIContent("直径（ブロック）"), ring.diameterBlocks, 1f, 20f);
                    bool lift = EditorGUILayout.Toggle(new GUIContent("砲塔を持ち上げる", "リングが砲塔と車体の隙間より高いとき、その分だけ砲塔を持ち上げる（外すと元の高さに戻り、リングは車体に埋まる）"), ring.liftTurret);
                    float hullOff = ring.hullOffsetBlocks;
                    using (new EditorGUI.DisabledScope(!lift))
                        hullOff = EditorGUILayout.Slider(new GUIContent("車体側の調整（ブロック）", "リングの下端が車体に載る高さ。マイナスでリングが車体に沈み、そのぶん砲塔も下がる（出っ張った部品に載って、横から見て浮いているとき）。リングが車体に載っている（持ち上げている）ときに効く"), hullOff, -1f, 1f);
                    float turretOff = EditorGUILayout.Slider(new GUIContent("砲塔側の調整（ブロック）", "リングの上端が砲塔に当たる高さ。プラスでリングの上端が砲塔に食い込み、そのぶん砲塔が下がる（砲塔の底から出っ張った部品に当たっているとき）。マイナスで上端が下がる"), ring.turretOffsetBlocks, -1f, 1f);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(ring, "ターレットリング");
                        ring.heightBlocks = h;
                        ring.diameterBlocks = d;
                        ring.liftTurret = lift;
                        ring.hullOffsetBlocks = hullOff;
                        ring.turretOffsetBlocks = turretOff;
                        ring.Rebuild();
                        SceneView.RepaintAll();
                    }
                    float block = Mathf.Max(0.01f, setup.blockSize);
                    string gap = float.IsNaN(ring.Gap) ? "車体の屋根が見つかりません" : $"隙間 {ring.Gap / block:0.##} ブロック（{ring.Gap * 100f:0.#} cm）";
                    EditorGUILayout.LabelField(" ", ring.AppliedLift > 0f
                        ? $"{gap}、砲塔を {ring.AppliedLift / block:0.##} ブロック（{ring.AppliedLift * 100f:0.#} cm）持ち上げ中"
                        : gap, EditorStyles.miniLabel);
                }
            }
        }
    }
}
