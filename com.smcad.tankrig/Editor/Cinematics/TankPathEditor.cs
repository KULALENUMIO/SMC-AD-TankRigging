using UnityEditor;
using UnityEngine;

namespace TankRig.Cinematics.Editor
{
    /// <summary>Scene view editing of a <see cref="TankPath"/>: drag the points (they stay on the ground), Shift+click on the
    /// ground to add a point at the end, Ctrl+click a point to delete it. Labels show the speed, stops and shots.</summary>
    [CustomEditor(typeof(TankPath))]
    public class TankPathEditor : UnityEditor.Editor
    {
        int selected = -1;

        public override void OnInspectorGUI()
        {
            var path = (TankPath)target;
            EditorGUILayout.HelpBox("シーンビュー: 点をドラッグで移動（地面に沿う）/ Shift+クリックで終わりに点を追加 / Ctrl+クリックで点を削除", MessageType.Info);
            DrawDefaultInspector();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"長さ {path.Length:0.0} m　点 {path.points.Count}");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("点を追加（終わりに）"))
                {
                    Undo.RecordObject(path, "道筋の点を追加");
                    path.AddPoint();
                    selected = path.points.Count - 1;
                    SceneView.RepaintAll();
                }
                using (new EditorGUI.DisabledScope(path.points.Count == 0))
                    if (GUILayout.Button("最後の点を消す"))
                    {
                        Undo.RecordObject(path, "道筋の点を削除");
                        path.points.RemoveAt(path.points.Count - 1);
                        path.Bake(true);
                        SceneView.RepaintAll();
                    }
            }
            if (GUILayout.Button("すべての点を地面に下ろす"))
            {
                Undo.RecordObject(path, "道筋を地面に");
                foreach (var p in path.points) p.position = path.transform.InverseTransformPoint(path.OnGround(path.transform.TransformPoint(p.position)));
                path.Bake(true);
            }
        }

        void OnSceneGUI()
        {
            var path = (TankPath)target;
            var e = Event.current;

            // Shift+click on the ground: new point at the end
            if (e.type == EventType.MouseDown && e.button == 0 && e.shift && !e.alt)
            {
                var ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                if (Physics.Raycast(ray, out var hit, 20000f, path.groundMask, QueryTriggerInteraction.Ignore))
                {
                    Undo.RecordObject(path, "道筋の点を追加");
                    var p = new TankPath.Point { position = path.transform.InverseTransformPoint(hit.point) };
                    if (path.points.Count > 0) p.speedKmh = path.points[path.points.Count - 1].speedKmh;
                    path.points.Add(p);
                    path.Bake(true);
                    selected = path.points.Count - 1;
                    e.Use();
                }
            }

            var pd = path.PointDistances;
            for (int i = 0; i < path.points.Count; i++)
            {
                var pt = path.points[i];
                Vector3 w = path.transform.TransformPoint(pt.position);
                float size = HandleUtility.GetHandleSize(w) * 0.12f;
                Handles.color = pt.wait > 0f || i == path.points.Count - 1 ? new Color(1f, 0.35f, 0.25f) : i == 0 ? new Color(0.3f, 1f, 0.4f) : new Color(1f, 0.85f, 0.2f);
                if (Handles.Button(w, Quaternion.identity, size, size * 1.3f, Handles.SphereHandleCap))
                {
                    if (e.control || e.command)
                    {
                        Undo.RecordObject(path, "道筋の点を削除");
                        path.points.RemoveAt(i);
                        path.Bake(true);
                        selected = -1;
                        GUIUtility.ExitGUI();
                    }
                    selected = i;
                }
                string label = $"{i + 1}  {pt.speedKmh:0} km/h";
                if (pt.wait > 0f) label += $"  停止 {pt.wait:0.#} 秒";
                if (pt.fire) label += "  発砲";
                if (i < pd.Count && i > 0) label += $"\n{pd[i]:0} m";
                Handles.Label(w + Vector3.up * size * 4f, label, EditorStyles.whiteBoldLabel);

                if (i == selected)
                {
                    EditorGUI.BeginChangeCheck();
                    Vector3 moved = Handles.PositionHandle(w, Quaternion.identity);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(path, "道筋の点を移動");
                        if (path.snapToGround && Mathf.Abs(moved.y - w.y) < 1e-4f) moved = path.OnGround(moved);
                        pt.position = path.transform.InverseTransformPoint(moved);
                        path.Bake(true);
                    }
                }
            }
        }
    }
}
