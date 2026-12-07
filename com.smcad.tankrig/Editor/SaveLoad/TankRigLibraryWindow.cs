using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace TankRig.Editor.SaveLoad
{
    /// <summary>
    /// Tools > SMC-AD > 戦車（Tank Rigging） > 戦車の保存・読み込み: save the selected tank into the project, write it to a tank
    /// file (.smctank) for another project or person, read a tank file back, and place the saved tanks into the scene.
    /// </summary>
    public class TankRigLibraryWindow : EditorWindow
    {
        [MenuItem("Tools/SMC-AD/戦車（Tank Rigging）/戦車の保存・読み込み", priority = 42)]
        public static void Open()
        {
            var w = GetWindow<TankRigLibraryWindow>("戦車の保存・読み込み");
            w.minSize = new Vector2(360f, 360f);
            w.Show();
        }

        [MenuItem("Tools/SMC-AD/戦車（Tank Rigging）/選択中の戦車を保存", priority = 43)]
        static void SaveSelectedMenu() => SaveWithMessage(Selection.activeGameObject);

        [MenuItem("Tools/SMC-AD/戦車（Tank Rigging）/選択中の戦車を保存", true)]
        static bool SaveSelectedValidate() => TankRigLibrary.TankRootOf(Selection.activeGameObject) && !EditorUtility.IsPersistent(Selection.activeGameObject);

        [MenuItem("Tools/SMC-AD/戦車（Tank Rigging）/選択中の戦車をファイルに書き出す…", priority = 44)]
        static void ExportSelectedMenu() => ExportWithDialog(Selection.activeGameObject);

        [MenuItem("Tools/SMC-AD/戦車（Tank Rigging）/選択中の戦車をファイルに書き出す…", true)]
        static bool ExportSelectedValidate() => TankRigLibrary.TankRootOf(Selection.activeGameObject);

        [MenuItem("Tools/SMC-AD/戦車（Tank Rigging）/戦車をファイルから読み込む…", priority = 45)]
        static void ImportMenu() => ImportWithDialog();

        Vector2 scroll;
        List<TankRigLibrary.SavedTank> saved;
        bool overwriteAssets;
        static string status;
        static MessageType statusType = MessageType.Info;

        void OnEnable()
        {
            Selection.selectionChanged += Repaint;
            EditorApplication.projectChanged += Reload;
            Reload();
        }

        void OnDisable()
        {
            Selection.selectionChanged -= Repaint;
            EditorApplication.projectChanged -= Reload;
        }

        void Reload()
        {
            saved = null;
            Repaint();
        }

        void OnGUI()
        {
            bool playing = EditorApplication.isPlayingOrWillChangePlaymode;
            if (playing) EditorGUILayout.HelpBox("プレイ中は保存・読み込みできません。■ で止めてから操作してください。", MessageType.Warning);
            using (new EditorGUI.DisabledScope(playing))
            {
                // ---- the selected tank
                EditorGUILayout.Space(4f);
                EditorGUILayout.LabelField("選択中の戦車", EditorStyles.boldLabel);
                var root = TankRigLibrary.TankRootOf(Selection.activeGameObject);
                bool inScene = root && !EditorUtility.IsPersistent(root);
                using (new EditorGUI.DisabledScope(true)) EditorGUILayout.ObjectField(root, typeof(GameObject), true);
                if (!root) EditorGUILayout.LabelField("シーンかプロジェクトで戦車を選ぶと、保存・書き出しができます。", EditorStyles.wordWrappedMiniLabel);
                else if (inScene)
                {
                    string savedAs = TankRigLibrary.SavedPathOf(root);
                    EditorGUILayout.LabelField(savedAs != null ? "保存先: " + savedAs : "まだプロジェクトに保存していません。", EditorStyles.wordWrappedMiniLabel);
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!inScene))
                        if (GUILayout.Button(new GUIContent("プロジェクトに保存", "Assets/TankRig/Saved/<名前>/ にプレハブと設定（.tank.json）を保存します。保存済みなら同じプレハブを更新します"), GUILayout.Height(26f)))
                            SaveWithMessage(root);
                    using (new EditorGUI.DisabledScope(!root))
                        if (GUILayout.Button(new GUIContent("ファイルに書き出す…", "戦車とモデル・マテリアルなど使っているアセットを 1 つのファイル（.smctank）にまとめます。シーンの戦車はプロジェクトにも保存します"), GUILayout.Height(26f)))
                            ExportWithDialog(root);
                }

                // ---- reading a file
                EditorGUILayout.Space(8f);
                EditorGUILayout.LabelField("ファイルから読み込む", EditorStyles.boldLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent("ファイルを選んで読み込む…", "戦車のファイル（.smctank）をプロジェクトに取り込み、シーンに置きます"), GUILayout.Height(26f)))
                        ImportWithDialog(overwriteAssets);
                    overwriteAssets = GUILayout.Toggle(overwriteAssets, new GUIContent("アセットも上書き", "プロジェクトに同じアセット（同じ GUID）があって内容が違うとき、ファイルの方で上書きします。オフならプロジェクトの方を使います（戦車のプレハブと設定はいつも更新）"), GUILayout.Width(110f));
                }

                // ---- the library
                EditorGUILayout.Space(8f);
                if (saved == null) saved = TankRigLibrary.List();
                EditorGUILayout.LabelField($"保存した戦車（{saved.Count}）　{TankRigLibrary.Folder}", EditorStyles.boldLabel);
                scroll = EditorGUILayout.BeginScrollView(scroll);
                if (saved.Count == 0) EditorGUILayout.LabelField("まだありません。", EditorStyles.miniLabel);
                foreach (var t in saved) DrawSaved(t);
                EditorGUILayout.EndScrollView();
            }
            if (!string.IsNullOrEmpty(status))
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.HelpBox(status, statusType);
                    if (GUILayout.Button(new GUIContent("×", "このメッセージを消す"), GUILayout.Width(22f))) status = null;
                }
        }

        void DrawSaved(TankRigLibrary.SavedTank t)
        {
            if (!t.prefab) return;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                var preview = AssetPreview.GetAssetPreview(t.prefab) ?? AssetPreview.GetMiniThumbnail(t.prefab);
                if (AssetPreview.IsLoadingAssetPreview(t.prefab.GetInstanceID())) Repaint();
                GUILayout.Label(preview, GUILayout.Width(64f), GUILayout.Height(64f));
                using (new EditorGUILayout.VerticalScope())
                {
                    EditorGUILayout.LabelField(t.name, EditorStyles.boldLabel);
                    EditorGUILayout.LabelField(Describe(t.prefab), EditorStyles.wordWrappedMiniLabel);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button(new GUIContent("シーンに置く", "シーンビューの中心の地面に置きます"))) TankRigLibrary.Place(t.prefab);
                        if (GUILayout.Button(new GUIContent("書き出す…", "このプレハブをファイル（.smctank）に書き出します"))) ExportWithDialog(t.prefab);
                        if (GUILayout.Button(new GUIContent("選択", "プロジェクトでこのプレハブを選びます"), GUILayout.Width(44f))) { Selection.activeObject = t.prefab; EditorGUIUtility.PingObject(t.prefab); }
                    }
                }
            }
        }

        /// <summary>One line about a tank: wheels, weight, speed, weapons.</summary>
        public static string Describe(GameObject tank)
        {
            var s = tank ? tank.GetComponent<TankRigSetup>() : null;
            var c = tank ? tank.GetComponent<TankController>() : null;
            if (!s) return c ? "完成済み" : "";
            var parts = new List<string>();
            if (s.trackAsset) parts.Add(s.trackAsset.name.Replace("TankTrack_", "").Replace("W", " 輪"));
            parts.Add($"{s.massTons:0.#} t");
            parts.Add($"最高 {s.maxSpeedKmh:0} km/h");
            int mg = s.machineGuns?.Count ?? 0, st = s.secondaryTurrets?.Count ?? 0;
            if (mg > 0) parts.Add($"機銃 {mg}");
            if (st > 0) parts.Add($"副砲塔 {st}");
            parts.Add(c ? "完成済み" : "組み立て中");
            return string.Join("・", parts);
        }

        static void SetStatus(string text, MessageType type = MessageType.Info)
        {
            status = text;
            statusType = type;
            foreach (var w in Resources.FindObjectsOfTypeAll<TankRigLibraryWindow>()) w.Reload();
        }

        // ------------------------------------------------------------------ actions (also used by the builder window and the menu)

        public static string SaveWithMessage(GameObject go)
        {
            string path = TankRigLibrary.Save(go, out string error);
            if (path == null) { SetStatus(error, MessageType.Error); EditorUtility.DisplayDialog("戦車の保存", error, "OK"); return null; }
            SetStatus($"保存しました: {path}（設定の写し: {Path.GetFileName(TankRigLibrary.SettingsPathOf(path))}）");
            return path;
        }

        public static void ExportWithDialog(GameObject go)
        {
            var root = TankRigLibrary.TankRootOf(go) ?? go;
            if (!root) return;
            string dir = EditorPrefs.GetString("TankRig.Library.LastDir", "");
            string file = EditorUtility.SaveFilePanel("戦車をファイルに書き出す", dir, TankRigLibrary.SafeName(root.name), TankRigPackage.Extension);
            if (string.IsNullOrEmpty(file)) return;
            EditorPrefs.SetString("TankRig.Library.LastDir", Path.GetDirectoryName(file));
            TankRigPackage.ExportReport r;
            try
            {
                EditorUtility.DisplayProgressBar("戦車の書き出し", "まとめています…", 0.5f);
                r = TankRigPackage.Export(root, file, out string error);
                if (r == null) { SetStatus(error, MessageType.Error); EditorUtility.DisplayDialog("戦車の書き出し", error, "OK"); return; }
            }
            finally { EditorUtility.ClearProgressBar(); }
            string text = $"書き出しました: {file}\nプレハブ {r.prefabPath}、アセット {r.assets} 個、{r.bytes / 1048576.0:0.0} MB（圧縮前）。";
            if (r.warnings.Count > 0) text += "\n" + string.Join("\n", r.warnings);
            SetStatus(text, r.warnings.Count > 0 ? MessageType.Warning : MessageType.Info);
            EditorUtility.RevealInFinder(file);
        }

        public static void ImportWithDialog(bool overwriteAssets = false)
        {
            string dir = EditorPrefs.GetString("TankRig.Library.LastDir", "");
            string file = EditorUtility.OpenFilePanel("戦車のファイルを読み込む", dir, TankRigPackage.Extension);
            if (string.IsNullOrEmpty(file)) return;
            EditorPrefs.SetString("TankRig.Library.LastDir", Path.GetDirectoryName(file));
            var info = TankRigPackage.Inspect(file);
            if (!info.CanImport)
            {
                string e = string.Join("\n", info.errors);
                SetStatus(e, MessageType.Error);
                EditorUtility.DisplayDialog("戦車の読み込み", "読み込めません。\n\n" + e, "OK");
                return;
            }
            var opts = new TankRigPackage.ImportOptions { overwriteAssets = overwriteAssets };
            var plan = TankRigPackage.Plan(info, opts);
            string msg = Summary(info, plan);
            if (!EditorUtility.DisplayDialog("戦車の読み込み", msg, "読み込んでシーンに置く", "やめる")) return;
            TankRigPackage.ImportResult r;
            try
            {
                EditorUtility.DisplayProgressBar("戦車の読み込み", "アセットを取り込んでいます…", 0.5f);
                r = TankRigPackage.Import(info, opts, out string error);
                if (r == null || error != null) { SetStatus(error, MessageType.Error); EditorUtility.DisplayDialog("戦車の読み込み", error, "OK"); return; }
            }
            finally { EditorUtility.ClearProgressBar(); }
            string text = $"読み込みました: {r.prefabPath}（新しく入れた {r.added}、更新 {r.updated}、プロジェクトのものを使った {r.kept + r.shared}、別の場所に入れた {r.moved}）。";
            if (r.restored.Count > 0) text += $"\nプレハブで失われていた設定 {r.restored.Count} 項目を設定ファイルから戻しました（コンソールに一覧）。";
            if (r.warnings.Count > 0) text += "\n" + string.Join("\n", r.warnings);
            SetStatus(text, r.warnings.Count > 0 ? MessageType.Warning : MessageType.Info);
            if (r.placed) SceneView.lastActiveSceneView?.FrameSelected();
        }

        /// <summary>What the confirmation dialog says about a file before it is read in.</summary>
        public static string Summary(TankRigPackage.TankFile info, List<TankRigPackage.PlannedFile> plan)
        {
            var m = info.manifest;
            var g = m.O("generator");
            var s = m.O("summary");
            var lines = new List<string> { $"「{info.Name}」" };
            if (s != null)
            {
                var d = new List<string>();
                if (s.Str("wheels") is string w) d.Add(w.Replace("TankTrack_", "").Replace("W", " 輪"));
                if (s["massTons"] is double t) d.Add($"{t:0.#} t");
                if (s["maxSpeedKmh"] is double v) d.Add($"最高 {v:0} km/h");
                if (s.Int("machineGuns") > 0) d.Add($"機銃 {s.Int("machineGuns")}");
                if (s.Int("secondaryTurrets") > 0) d.Add($"副砲塔 {s.Int("secondaryTurrets")}");
                d.Add(s.Bool("completed") ? "完成済み" : "組み立て中");
                lines.Add(string.Join("・", d));
            }
            lines.Add($"作成: {m.Str("created")}（{g?.Str("tool")} {g?.Str("version")}、Unity {g?.Str("unity")}）");
            lines.Add("");
            int n(TankRigPackage.FileAction a) => plan.Count(p => p.action == a);
            lines.Add($"新しく入れる: {n(TankRigPackage.FileAction.New)}　更新する: {n(TankRigPackage.FileAction.Update)}　プロジェクトのものを使う: {n(TankRigPackage.FileAction.Keep) + n(TankRigPackage.FileAction.SameFile)}　別の場所に入れる: {n(TankRigPackage.FileAction.Moved)}");
            var main = plan.FirstOrDefault(p => p.entry == info.Main);
            if (main != null) lines.Add("戦車のプレハブ: " + main.target);
            if (info.warnings.Count > 0) { lines.Add(""); lines.AddRange(info.warnings.Select(x => "⚠ " + x)); }
            return string.Join("\n", lines);
        }
    }
}
