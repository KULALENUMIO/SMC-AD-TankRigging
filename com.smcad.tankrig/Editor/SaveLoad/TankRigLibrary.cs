using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace TankRig.Editor.SaveLoad
{
    /// <summary>
    /// The tanks saved in this project: one folder per tank under Assets/TankRig/Saved with the tank as a prefab
    /// (<c>name.prefab</c>, the tank itself) and its settings as JSON (<c>name.tank.json</c>, readable, and the spare copy
    /// <see cref="TankRigSnapshot.Restore"/> can put back). The scene's tank stays connected to the prefab, so saving it
    /// again updates the same prefab.
    /// </summary>
    public static class TankRigLibrary
    {
        public const string Folder = "Assets/TankRig/Saved";
        public const string SettingsSuffix = ".tank.json";

        /// <summary>A tank saved in the project.</summary>
        public class SavedTank
        {
            public string name, prefabPath, settingsPath;
            public GameObject prefab;
        }

        /// <summary>The tank <paramref name="go"/> belongs to (its root: the object with the Tank Rig Setup or Tank Controller).</summary>
        public static GameObject TankRootOf(GameObject go)
        {
            if (!go) return null;
            var s = go.GetComponentInParent<TankRigSetup>(true);
            if (s) return s.gameObject;
            var c = go.GetComponentInParent<TankController>(true);
            return c ? c.gameObject : null;
        }

        public static string SafeName(string name)
        {
            var bad = Path.GetInvalidFileNameChars();
            string s = new string((name ?? "").Select(ch => bad.Contains(ch) || ch == '#' ? '_' : ch).ToArray()).Trim().TrimEnd('.');
            return string.IsNullOrEmpty(s) ? "Tank" : s;
        }

        /// <summary>The prefab this scene tank is saved as (null when it is not saved yet).</summary>
        public static string SavedPathOf(GameObject root)
        {
            if (!root || EditorUtility.IsPersistent(root)) return null;
            if (!PrefabUtility.IsOutermostPrefabInstanceRoot(root)) return null;
            string path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
            return !string.IsNullOrEmpty(path) && path.EndsWith(".prefab") && path.StartsWith("Assets/") ? path : null;
        }

        /// <summary>
        /// Saves the scene tank <paramref name="root"/> into the project (a new folder the first time, the same prefab after
        /// that) and writes its settings next to it. Returns the prefab path, or null with <paramref name="error"/>.
        /// </summary>
        public static string Save(GameObject root, out string error)
        {
            error = null;
            root = TankRootOf(root);
            if (!root) { error = "戦車（Tank Rig Setup か Tank Controller の付いたもの）を選んでください。"; return null; }
            if (EditorApplication.isPlayingOrWillChangePlaymode) { error = "プレイ中は保存できません。■ で止めてから保存してください。"; return null; }
            if (EditorUtility.IsPersistent(root)) { error = "シーンに置いた戦車を選んでください（プロジェクトのプレハブはそのまま書き出せます）。"; return null; }
            if (PrefabUtility.IsPartOfPrefabInstance(root) && !PrefabUtility.IsOutermostPrefabInstanceRoot(root))
            { error = "この戦車は別のプレハブの中にあります。外のプレハブを開いて保存するか、プレハブを解除してください。"; return null; }

            string path = SavedPathOf(root);
            if (path != null)
            {
                // already saved: put the scene's changes into the same prefab
                PrefabUtility.ApplyPrefabInstance(root, InteractionMode.UserAction);
            }
            else
            {
                if (PrefabUtility.IsPartOfPrefabInstance(root))
                    PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.OutermostRoot, InteractionMode.UserAction);
                string name = SafeName(root.name);
                string folder = UniqueFolder(Folder + "/" + name);
                Directory.CreateDirectory(folder);
                path = folder + "/" + name + ".prefab";
                PrefabUtility.SaveAsPrefabAssetAndConnect(root, path, InteractionMode.UserAction, out bool ok);
                if (!ok) { error = "プレハブを保存できませんでした（コンソールを見てください）。"; return null; }
            }
            WriteSettings(root.transform, SettingsPathOf(path));
            AssetDatabase.SaveAssets();
            return path;
        }

        public static string SettingsPathOf(string prefabPath) =>
            Path.ChangeExtension(prefabPath, null).Replace('\\', '/') + SettingsSuffix;

        static void WriteSettings(Transform root, string path)
        {
            var doc = TankRigSnapshot.Capture(root);
            File.WriteAllText(path, TankRigJson.Write(doc), new System.Text.UTF8Encoding(false));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }

        public static string UniqueFolder(string folder)
        {
            if (!AssetDatabase.IsValidFolder(folder) && !Directory.Exists(folder)) return folder;
            for (int i = 2; ; i++)
            {
                string f = folder + " " + i;
                if (!AssetDatabase.IsValidFolder(f) && !Directory.Exists(f)) return f;
            }
        }

        /// <summary>Every tank saved under <see cref="Folder"/> (also imported ones), by name.</summary>
        public static List<SavedTank> List()
        {
            var list = new List<SavedTank>();
            if (!AssetDatabase.IsValidFolder(Folder)) return list;
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { Folder }))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (!go || !(go.GetComponent<TankRigSetup>() || go.GetComponent<TankController>())) continue;
                string sp = SettingsPathOf(p);
                list.Add(new SavedTank { name = go.name, prefabPath = p, prefab = go, settingsPath = File.Exists(sp) ? sp : null });
            }
            return list.OrderBy(t => t.name, System.StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Puts a saved tank into the open scene (in front of the scene view camera, on the ground) and selects it.</summary>
        public static GameObject Place(GameObject prefab, Vector3? position = null)
        {
            if (!prefab) return null;
            var scene = EditorSceneManager.GetActiveScene();
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            Undo.RegisterCreatedObjectUndo(go, "戦車を置く");
            go.transform.position = position ?? DropPoint();
            Selection.activeGameObject = go;
            return go;
        }

        /// <summary>Where a placed tank goes: the ground at the scene view's pivot (the world origin without a scene view).</summary>
        public static Vector3 DropPoint()
        {
            var sv = SceneView.lastActiveSceneView;
            if (!sv) return Vector3.zero;
            Vector3 p = sv.pivot;
            if (Physics.Raycast(p + Vector3.up * 500f, Vector3.down, out var hit, 2000f, ~0, QueryTriggerInteraction.Ignore)) p = hit.point;
            return p;
        }

        /// <summary>The settings saved next to a prefab (null when there are none or they cannot be read).</summary>
        public static TankRigJson.Obj ReadSettings(string prefabPath)
        {
            string sp = SettingsPathOf(prefabPath);
            if (!File.Exists(sp)) return null;
            try { return TankRigJson.ParseObject(File.ReadAllText(sp)); }
            catch (System.Exception e) { Debug.LogWarning($"[戦車の保存] {sp} を読めませんでした: {e.Message}"); return null; }
        }
    }
}
