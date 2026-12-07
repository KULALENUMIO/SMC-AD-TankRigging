using System.Linq;
using UnityEditor;
using UnityEditor.Timeline;
using UnityEngine;
using UnityEngine.Timeline;

namespace TankRig.Cinematics.Editor
{
    /// <summary>
    /// 撮影ウィンドウ: the whole filming workflow in one place, like Blender's animation workspace -
    /// 1 収録 (record a take: drive by hand or along a path), 2 ショット (a Timeline with the takes and a keyable camera),
    /// 3 書き出し (frame-exact PNG sequence at the chosen frame rate, then MP4).
    /// </summary>
    public class CinematicsWindow : EditorWindow
    {
        TankController tank;
        TankTakeRecorder.Mode mode = TankTakeRecorder.Mode.Manual;
        TankPath path;
        string takeName = "Take";
        int lockFps;
        TankTake take;
        TankShot shot;
        TankShot.FrameRate newShotFps = TankShot.FrameRate.F24;
        Vector2 scroll;

        static readonly int[] LockOptions = { 0, 30, 50, 60 };
        static readonly string[] LockLabels = { "実時間", "30 fps 固定", "50 fps 固定", "60 fps 固定" };

        [MenuItem("Tools/SMC-AD/戦車（Tank Rigging）/撮影（シネマティクス）ウィンドウ", priority = 41)]
        public static void Open() => GetWindow<CinematicsWindow>("撮影");

        void OnEnable()
        {
            tank = tank ? tank : FindFirstObjectByType<TankController>();
            shot = shot ? shot : FindFirstObjectByType<TankShot>();
        }

        void OnInspectorUpdate() { if (EditorApplication.isPlaying) Repaint(); }

        void OnSelectionChange()
        {
            var go = Selection.activeGameObject;
            if (!go) return;
            var t = go.GetComponentInParent<TankController>();
            if (t) tank = t;
            var s = go.GetComponentInParent<TankShot>();
            if (s) shot = s;
            var p = go.GetComponent<TankPath>();
            if (p) path = p;
            if (Selection.activeObject is TankTake tk) take = tk;
            Repaint();
        }

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            tank = (TankController)EditorGUILayout.ObjectField("戦車", tank, typeof(TankController), true);

            Header("1  収録（戦車の演技）");
            mode = (TankTakeRecorder.Mode)EditorGUILayout.EnumPopup("演技の付け方", mode);
            if (mode == TankTakeRecorder.Mode.Path)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    path = (TankPath)EditorGUILayout.ObjectField("道筋", path, typeof(TankPath), true);
                    if (GUILayout.Button("新しい道筋", GUILayout.Width(90))) path = CreatePath();
                }
                EditorGUILayout.HelpBox("道筋: シーンビューで Shift+クリックで点を足し、点ごとに速度・停止・発砲を決めます。プレイすると戦車が自分で走り、終点で止まると収録も終わります。", MessageType.None);
            }
            else EditorGUILayout.HelpBox("手動運転: いつも通り WASD とマウスで運転・射撃します。F9 で収録の停止 / 再開、プレイを止めても保存されます。", MessageType.None);
            takeName = EditorGUILayout.TextField("テイク名", takeName);
            lockFps = EditorGUILayout.IntPopup("収録中の時間", lockFps, LockLabels, LockOptions);

            if (!EditorApplication.isPlaying)
            {
                using (new EditorGUI.DisabledScope(!tank || mode == TankTakeRecorder.Mode.Path && (!path || path.points.Count < 2)))
                    if (GUILayout.Button("● プレイして収録", GUILayout.Height(28)))
                        CinematicsEditor.RecordInPlayMode(tank, mode, path, takeName, lockFps);
            }
            else
            {
                var rec = tank ? tank.GetComponent<TankTakeRecorder>() : null;
                if (rec && rec.Recording)
                {
                    EditorGUILayout.LabelField($"● 収録中  {rec.RecordedSeconds:0.0} 秒  {rec.Current?.FrameCount} フレーム");
                    if (GUILayout.Button("■ 収録を止める（保存）", GUILayout.Height(24))) rec.End();
                }
                else if (rec && GUILayout.Button("● ここから収録", GUILayout.Height(24))) rec.Begin();
            }

            var takes = CinematicsEditor.AllTakes();
            if (CinematicsEditor.LastSaved && !take) take = CinematicsEditor.LastSaved;
            take = (TankTake)EditorGUILayout.ObjectField("テイク", take, typeof(TankTake), false);
            if (take) EditorGUILayout.LabelField(" ", $"{take.duration:0.0} 秒 / {take.FrameCount} フレーム / 発砲 {take.events.Count} / {take.source}");
            if (takes.Length > 0)
            {
                EditorGUILayout.LabelField("最近のテイク", EditorStyles.miniBoldLabel);
                foreach (var t in takes.Take(6))
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField(t.name, $"{t.duration:0.0} 秒  {t.source}");
                        if (GUILayout.Button("選ぶ", GUILayout.Width(44))) take = t;
                    }
            }

            Header("2  ショット（タイムライン）");
            using (new EditorGUILayout.HorizontalScope())
            {
                shot = (TankShot)EditorGUILayout.ObjectField("ショット", shot, typeof(TankShot), true);
                newShotFps = (TankShot.FrameRate)EditorGUILayout.EnumPopup(newShotFps, GUILayout.Width(150));
            }
            using (new EditorGUI.DisabledScope(EditorApplication.isPlaying))
            {
                if (GUILayout.Button(take ? "新しいショット（このテイクとカメラ）" : "新しいショット（カメラだけ）"))
                {
                    shot = CinematicsEditor.CreateShot(tank, take, newShotFps);
                    OpenTimeline(shot);
                }
                using (new EditorGUI.DisabledScope(!shot || !tank || !take))
                    if (GUILayout.Button("テイクを再生ヘッドの位置に追加"))
                    {
                        var track = CinematicsEditor.TrackFor(shot, tank);
                        double at = TimelineEditor.inspectedDirector == shot.Director ? shot.Director.time : 0.0;
                        CinematicsEditor.AddTake(shot, track, take, at);
                        OpenTimeline(shot);
                    }
            }
            if (shot)
            {
                if (GUILayout.Button("タイムラインを開く")) OpenTimeline(shot);
                EditorGUILayout.HelpBox(
                    "カメラ: タイムラインの「カメラ」トラックの ● (録画) を押し、シーンビューでカメラを動かす / ShotCamera の焦点距離・絞り・ピントを変えるとキーが打たれます（Blender の I キーと同じ感覚）。\n" +
                    "発砲・機銃・ライト: 戦車テイクのトラックを右クリック →「Add 戦車: 発砲・ライト」でマーカーを置きます。\n" +
                    "撃破: 撃つ側の主砲マーカーで 命中の結果 = 貫通 と 撃破 を選ぶ（当たった戦車が撃破される）か、撃破される側のトラックに「Add 戦車: 撃破」でマーカーを置きます。", MessageType.None);
                HitTable();
            }

            Header("3  書き出し");
            if (shot)
            {
                var so = new SerializedObject(shot);
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(so.FindProperty(nameof(TankShot.frameRate)), new GUIContent("フレームレート"));
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.PrefixLabel("解像度");
                    EditorGUILayout.PropertyField(so.FindProperty(nameof(TankShot.width)), GUIContent.none);
                    EditorGUILayout.PropertyField(so.FindProperty(nameof(TankShot.height)), GUIContent.none);
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    foreach (var (w, h, label) in new[] { (1280, 720, "720p"), (1920, 1080, "1080p"), (2560, 1440, "1440p"), (3840, 2160, "4K"), (2048, 858, "2.39:1") })
                        if (GUILayout.Button(label, EditorStyles.miniButton)) { so.FindProperty(nameof(TankShot.width)).intValue = w; so.FindProperty(nameof(TankShot.height)).intValue = h; }
                }
                EditorGUILayout.PropertyField(so.FindProperty(nameof(TankShot.outputFolder)), new GUIContent("書き出し先"));
                EditorGUILayout.PropertyField(so.FindProperty(nameof(TankShot.encodeVideo)), new GUIContent("MP4 も作る"));
                EditorGUILayout.PropertyField(so.FindProperty(nameof(TankShot.crf)), new GUIContent("MP4 の画質 (CRF)"));
                EditorGUILayout.PropertyField(so.FindProperty(nameof(TankShot.warmupFrames)), new GUIContent("先頭の慣らし"));
                EditorGUILayout.PropertyField(so.FindProperty(nameof(TankShot.seed)), new GUIContent("乱数の種"));
                if (EditorGUI.EndChangeCheck()) { so.ApplyModifiedProperties(); shot.SyncCamera(); }

                var d = shot.Director;
                EditorGUILayout.LabelField(" ", d && d.playableAsset ? $"{d.duration:0.00} 秒 = {Mathf.FloorToInt((float)d.duration * shot.Fps) + 1} フレーム" : "タイムラインがありません");
                if (TankShot.Rendering)
                {
                    var r = TankShot.Rendering;
                    EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(), r.TotalFrames > 0 ? r.RenderedFrames / (float)r.TotalFrames : 0f, $"書き出し中 {r.RenderedFrames} / {r.TotalFrames}");
                }
                else if (GUILayout.Button("▶ 書き出し（連番 PNG → MP4）", GUILayout.Height(28)))
                    CinematicsEditor.RenderInPlayMode(shot);
                if (!string.IsNullOrEmpty(shot.LastOutput) && GUILayout.Button("最後の書き出し先を開く")) EditorUtility.RevealInFinder(shot.LastOutput);
            }

            EditorGUILayout.Space();
            string ff = CinematicsEditor.FindFfmpeg();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("ffmpeg", ff ?? "見つかりません（MP4 は作られず、連番 PNG のみ）");
                if (GUILayout.Button("指定…", GUILayout.Width(54)))
                {
                    string p = EditorUtility.OpenFilePanel("ffmpeg の場所", "", Application.platform == RuntimePlatform.WindowsEditor ? "exe" : "");
                    if (!string.IsNullOrEmpty(p)) EditorPrefs.SetString(CinematicsEditor.FfmpegPref, p);
                }
            }
            EditorGUILayout.EndScrollView();
        }

        bool showHits = true;

        // the shot's main-gun shots and kills at a glance; a click puts the playhead there and opens the marker
        void HitTable()
        {
            var rows = CinematicsEditor.HitRows(shot);
            showHits = EditorGUILayout.Foldout(showHits, $"このショットの命中・撃破（{rows.Count}）", true);
            if (!showHits) return;
            if (rows.Count == 0)
            {
                EditorGUILayout.LabelField(" ", "主砲のマーカー・撃破のマーカーはまだありません", EditorStyles.miniLabel);
                return;
            }
            var red = new GUIStyle(EditorStyles.label) { normal = { textColor = new Color(0.95f, 0.4f, 0.3f) } };
            foreach (var r in rows)
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button($"{r.time:0.00} 秒", EditorStyles.miniButton, GUILayout.Width(64))) CinematicsEditor.JumpTo(shot, r.time, r.marker);
                    EditorGUILayout.LabelField(r.tank, GUILayout.Width(120));
                    EditorGUILayout.LabelField(r.text, r.kill ? red : EditorStyles.label);
                }
        }

        static void Header(string text)
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField(text, EditorStyles.boldLabel);
        }

        TankPath CreatePath()
        {
            var go = new GameObject("TankPath");
            Undo.RegisterCreatedObjectUndo(go, "道筋を作る");
            var p = go.AddComponent<TankPath>();
            Vector3 start = tank ? tank.transform.position : SceneView.lastActiveSceneView ? SceneView.lastActiveSceneView.pivot : Vector3.zero;
            Vector3 fwd = tank ? Vector3.ProjectOnPlane(tank.transform.forward, Vector3.up).normalized : Vector3.forward;
            go.transform.position = p.OnGround(start);
            go.transform.rotation = Quaternion.LookRotation(fwd);
            p.points.Add(new TankPath.Point { position = Vector3.zero, speedKmh = 15f });
            p.AddPoint(25f);
            p.AddPoint(25f);
            Selection.activeGameObject = go;
            return p;
        }

        static void OpenTimeline(TankShot s)
        {
            if (!s) return;
            Selection.activeGameObject = s.gameObject;
            EditorApplication.ExecuteMenuItem("Window/Sequencing/Timeline");
        }
    }
}
