using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using Obj = TankRig.Editor.SaveLoad.TankRigJson.Obj;

namespace TankRig.Editor.SaveLoad
{
    /// <summary>
    /// The tank file (<c>.smctank</c>): a ZIP that carries one rigged tank to another project or person.
    /// <list type="bullet">
    /// <item><c>manifest.json</c> — what the file is (format name and version, the oldest reader that can open it), what made it,
    /// the packages it needs, a summary of the tank, and every file in it with its role, GUID and SHA-256.</item>
    /// <item><c>assets/&lt;project path&gt;</c> (+ <c>.meta</c>) — the tank's prefab and every asset it uses (model, materials,
    /// textures, track models, collision mesh...), with their .meta so the GUIDs and import settings stay the same.</item>
    /// <item><c>assets/.../name.tank.json</c> — the tank's settings as readable JSON (<see cref="TankRigSnapshot"/>), the spare copy.</item>
    /// <item><c>thumbnail.png</c> — a picture of the tank (optional).</item>
    /// </list>
    /// The rules that keep old and new files readable are in Documentation~/SaveFormat.md.
    /// </summary>
    public static class TankRigPackage
    {
        public const string Extension = "smctank";
        public const string FormatName = "smc-tankrig";
        /// <summary>The version this code writes.</summary>
        public const int FormatVersion = 1;
        /// <summary>The newest "minReaderVersion" this code can read (raise it only when a file of a newer version would be read wrong).</summary>
        public const int ReaderVersion = 1;
        public const string ImportedFolder = "Assets/TankRig/Imported";

        public static class Roles
        {
            public const string Prefab = "prefab", Settings = "settings", Asset = "asset", Thumbnail = "thumbnail";
            public static readonly string[] Known = { Prefab, Settings, Asset, Thumbnail };
        }

        static readonly string[] ScriptExtensions = { ".cs", ".dll", ".asmdef", ".asmref", ".rsp" };

        // ------------------------------------------------------------------ export

        public class ExportReport
        {
            public string file, prefabPath;
            public int assets;
            public long bytes;
            public List<string> packages = new List<string>();
            public List<string> warnings = new List<string>();
            public bool thumbnail;
        }

        /// <summary>
        /// Saves the scene tank <paramref name="root"/> into the project (<see cref="TankRigLibrary.Save"/>) and writes it with
        /// everything it uses to <paramref name="file"/>. A prefab of the project can be given directly.
        /// </summary>
        public static ExportReport Export(GameObject root, string file, out string error)
        {
            error = null;
            string prefabPath;
            GameObject tank;
            if (root && EditorUtility.IsPersistent(root))
            {
                prefabPath = AssetDatabase.GetAssetPath(root);
                tank = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                if (!tank || !(tank.GetComponent<TankRigSetup>() || tank.GetComponent<TankController>()))
                { error = "戦車のプレハブではありません。"; return null; }
                // the settings copy next to the prefab, if it has none yet
                if (!File.Exists(TankRigLibrary.SettingsPathOf(prefabPath)))
                {
                    File.WriteAllText(TankRigLibrary.SettingsPathOf(prefabPath), TankRigJson.Write(TankRigSnapshot.Capture(tank.transform)), new UTF8Encoding(false));
                    AssetDatabase.ImportAsset(TankRigLibrary.SettingsPathOf(prefabPath), ImportAssetOptions.ForceSynchronousImport);
                }
            }
            else
            {
                prefabPath = TankRigLibrary.Save(root, out error);
                if (prefabPath == null) return null;
                tank = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            }
            string settingsPath = TankRigLibrary.SettingsPathOf(prefabPath);
            var report = new ExportReport { file = file, prefabPath = prefabPath };

            // what goes in: the prefab, its settings, and every asset of the project it uses
            var paths = new List<string> { prefabPath };
            if (File.Exists(settingsPath)) paths.Add(settingsPath);
            var packages = new SortedDictionary<string, string>();
            foreach (var dep in AssetDatabase.GetDependencies(prefabPath, true))
            {
                if (dep == prefabPath) continue;
                if (dep.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(dep);
                    if (info != null) packages[info.name] = info.version;
                    continue;
                }
                if (!dep.StartsWith("Assets/", StringComparison.Ordinal)) continue;
                if (ScriptExtensions.Contains(Path.GetExtension(dep).ToLowerInvariant()))
                {
                    report.warnings.Add($"スクリプト {dep} は入れていません（読み込む側のプロジェクトにも必要です）。");
                    continue;
                }
                if (!paths.Contains(dep)) paths.Add(dep);
            }
            var self = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(TankRigPackage).Assembly);
            if (self != null) packages[self.name] = self.version;
            report.packages = packages.Select(kv => $"{kv.Key} {kv.Value}").ToList();

            var entries = new List<object>();
            string tmp = file + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    foreach (var p in paths)
                    {
                        if (!File.Exists(p)) { report.warnings.Add($"{p} がディスクにないので入れていません。"); continue; }
                        byte[] data = File.ReadAllBytes(p);
                        byte[] meta = File.Exists(p + ".meta") ? File.ReadAllBytes(p + ".meta") : null;
                        string entry = "assets/" + p;
                        Add(zip, entry, data);
                        if (meta != null) Add(zip, entry + ".meta", meta);
                        string role = p == prefabPath ? Roles.Prefab : p == settingsPath ? Roles.Settings : Roles.Asset;
                        var e = new Obj
                        {
                            ["file"] = entry,
                            ["role"] = role,
                            ["path"] = p,
                            ["guid"] = AssetDatabase.AssetPathToGUID(p),
                            ["type"] = AssetDatabase.GetMainAssetTypeAtPath(p)?.Name,
                            ["size"] = data.LongLength,
                            ["sha256"] = Hash(data),
                        };
                        if (meta != null) e["metaSha256"] = Hash(meta);
                        if (role == Roles.Prefab) { e["main"] = true; e["required"] = true; }
                        entries.Add(e);
                        report.bytes += data.LongLength;
                        if (role == Roles.Asset) report.assets++;
                    }

                    byte[] png = Thumbnail.Render(tank);
                    if (png != null)
                    {
                        Add(zip, "thumbnail.png", png);
                        entries.Add(new Obj { ["file"] = "thumbnail.png", ["role"] = Roles.Thumbnail, ["size"] = png.LongLength, ["sha256"] = Hash(png) });
                        report.thumbnail = true;
                    }

                    var manifest = new Obj
                    {
                        ["format"] = FormatName,
                        ["formatVersion"] = FormatVersion,
                        ["minReaderVersion"] = 1,
                        ["name"] = tank.name,
                        ["created"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                        ["generator"] = new Obj
                        {
                            ["tool"] = "SMC-AD Tank Rigging for Unity",
                            ["package"] = self?.name ?? "com.smcad.tankrig",
                            ["version"] = self?.version ?? "",
                            ["unity"] = Application.unityVersion,
                            ["renderPipeline"] = "HDRP",
                        },
                        ["requires"] = new Obj
                        {
                            ["packages"] = packages.Select(kv => (object)new Obj { ["name"] = kv.Key, ["version"] = kv.Value }).ToList(),
                        },
                        ["summary"] = Summary(tank),
                        ["entries"] = entries,
                        // later additions go here under their own name (for example "cinematics"): readers skip what they do not know
                        ["extensions"] = new Obj(),
                    };
                    Add(zip, "manifest.json", Encoding.UTF8.GetBytes(TankRigJson.Write(manifest)));
                }
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
            catch (Exception ex)
            {
                if (File.Exists(tmp)) File.Delete(tmp);
                error = "書き出せませんでした: " + ex.Message;
                return null;
            }
            return report;
        }

        static void Add(ZipArchive zip, string name, byte[] data)
        {
            var e = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
            using (var s = e.Open()) s.Write(data, 0, data.Length);
        }

        public static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
        }

        /// <summary>What the file says about the tank, readable without importing it.</summary>
        static Obj Summary(GameObject tank)
        {
            var o = new Obj();
            var s = tank.GetComponent<TankRigSetup>();
            var c = tank.GetComponent<TankController>();
            o["completed"] = c != null;
            if (s)
            {
                o["model"] = s.model ? s.model.name : null;
                o["wheels"] = s.trackAsset ? s.trackAsset.name : null;
                o["trackLink"] = s.linkAsset ? s.linkAsset.name : null;
                o["massTons"] = s.massTons;
                o["maxSpeedKmh"] = s.maxSpeedKmh;
                o["machineGuns"] = s.machineGuns?.Count ?? 0;
                o["secondaryTurrets"] = s.secondaryTurrets?.Count ?? 0;
                o["physicsDrive"] = s.physicsDrive;
            }
            return o;
        }

        // ------------------------------------------------------------------ read

        /// <summary>A tank file opened for reading: its manifest and what the checks found.</summary>
        public class TankFile
        {
            public string file;
            public Obj manifest;
            public List<Obj> entries = new List<Obj>();
            public Obj settings;
            public byte[] thumbnail;
            public List<string> errors = new List<string>();
            public List<string> warnings = new List<string>();
            public bool CanImport => errors.Count == 0;
            public string Name => manifest?.Str("name") ?? Path.GetFileNameWithoutExtension(file);
            public Obj Main => entries.FirstOrDefault(e => e.Str("role") == Roles.Prefab && e.Bool("main", true));
        }

        /// <summary>Opens <paramref name="file"/> and checks it (format, versions, damaged files, missing packages) without changing the project.</summary>
        public static TankFile Inspect(string file)
        {
            var info = new TankFile { file = file };
            try
            {
                using (var zip = ZipFile(file))
                {
                    var me = zip.GetEntry("manifest.json");
                    if (me == null) { info.errors.Add("戦車のファイルではありません（manifest.json がありません）。"); return info; }
                    info.manifest = TankRigJson.ParseObject(Encoding.UTF8.GetString(Read(me)));
                    var m = info.manifest;
                    if (m.Str("format") != FormatName) { info.errors.Add($"戦車のファイルではありません（形式 {m.Str("format") ?? "なし"}）。"); return info; }
                    int fv = m.Int("formatVersion", 1), minReader = m.Int("minReaderVersion", fv);
                    if (minReader > ReaderVersion)
                    { info.errors.Add($"新しい版のツールで作られたファイルです（形式 {fv}、読むには {minReader} 以降が必要。この版は {ReaderVersion} まで）。SMC-AD Tank Rigging を更新してください。"); return info; }
                    if (fv > FormatVersion)
                        info.warnings.Add($"新しい版（形式 {fv}）のファイルです。この版（{FormatVersion}）が知らない情報は読み飛ばします。");

                    foreach (var e in (m.A("entries") ?? new List<object>()).OfType<Obj>())
                    {
                        string role = e.Str("role"), name = e.Str("file");
                        if (!Roles.Known.Contains(role))
                        {
                            if (e.Bool("required")) info.errors.Add($"この版が知らない必須の中身があります（{role}: {name}）。ツールを更新してください。");
                            continue; // an addition of a later version: skipped
                        }
                        var ze = name != null ? zip.GetEntry(name) : null;
                        if (ze == null) { info.errors.Add($"ファイルが欠けています: {name}"); continue; }
                        byte[] data = Read(ze);
                        if (e.Str("sha256") is string sum && sum != Hash(data)) { info.errors.Add($"ファイルが壊れています（チェックサムが合いません）: {name}"); continue; }
                        if (role != Roles.Thumbnail)
                        {
                            var mz = zip.GetEntry(name + ".meta");
                            if (mz == null) { info.errors.Add($".meta が欠けています: {name}"); continue; }
                            if (e.Str("metaSha256") is string ms && ms != Hash(Read(mz))) { info.errors.Add($"ファイルが壊れています（チェックサムが合いません）: {name}.meta"); continue; }
                            if (string.IsNullOrEmpty(e.Str("guid")) || string.IsNullOrEmpty(e.Str("path"))) { info.errors.Add($"GUID かパスがありません: {name}"); continue; }
                        }
                        if (role == Roles.Thumbnail) info.thumbnail = data;
                        if (role == Roles.Settings)
                            try { info.settings = TankRigJson.ParseObject(Encoding.UTF8.GetString(data)); }
                            catch (Exception ex) { info.warnings.Add($"設定（{name}）を読めませんでした: {ex.Message}（戦車そのものは読み込めます）"); }
                        info.entries.Add(e);
                    }
                    if (info.Main == null) info.errors.Add("戦車のプレハブが入っていません。");

                    foreach (var p in (m.O("requires")?.A("packages") ?? new List<object>()).OfType<Obj>())
                    {
                        string pn = p.Str("name");
                        if (string.IsNullOrEmpty(pn)) continue;
                        var installed = UnityEditor.PackageManager.PackageInfo.FindForPackageName(pn);
                        if (installed == null) info.warnings.Add($"パッケージ {pn}（{p.Str("version")}）が入っていません。部品が「Missing Script」になります。先に入れてください。");
                        else if (pn == "com.smcad.tankrig" && NewerThan(p.Str("version"), installed.version))
                            info.warnings.Add($"このファイルは新しい {pn} {p.Str("version")} で作られています（いま {installed.version}）。新しい設定は読み飛ばされます。");
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is TankRigJson.ParseException || ex is UnauthorizedAccessException)
            {
                info.errors.Add("ファイルを開けませんでした: " + ex.Message);
            }
            return info;
        }

        static ZipArchive ZipFile(string file) => new ZipArchive(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read), ZipArchiveMode.Read);

        static byte[] Read(ZipArchiveEntry e)
        {
            using (var s = e.Open())
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        /// <summary>"0.11.0-alpha" newer than "0.10.0-alpha" (the numbers only).</summary>
        public static bool NewerThan(string a, string b)
        {
            int[] Parse(string v) => (v ?? "").Split('-')[0].Split('.').Select(x => int.TryParse(x, out int n) ? n : 0).ToArray();
            var x1 = Parse(a); var x2 = Parse(b);
            for (int i = 0; i < Math.Max(x1.Length, x2.Length); i++)
            {
                int p = i < x1.Length ? x1[i] : 0, q = i < x2.Length ? x2[i] : 0;
                if (p != q) return p > q;
            }
            return false;
        }

        // ------------------------------------------------------------------ import

        public class ImportOptions
        {
            /// <summary>Put the tank into the open scene after importing.</summary>
            public bool placeInScene = true;
            public Vector3? position;
            /// <summary>Assets the project already has (same GUID) with other contents: overwrite them with the file's (the tank's own prefab and settings are always updated).</summary>
            public bool overwriteAssets;
        }

        public enum FileAction { New, Update, Keep, SameFile, Moved }

        public class PlannedFile
        {
            public Obj entry;
            public FileAction action;
            public string target;      // where it is written (or the project's file it is replaced by)
            public string projectGuid; // SameFile: the project's GUID used instead of the file's
        }

        public class ImportResult
        {
            public string prefabPath;
            public GameObject placed;
            public int added, updated, kept, shared, moved;
            public List<string> warnings = new List<string>();
            public List<TankRigSnapshot.Difference> restored = new List<TankRigSnapshot.Difference>();
            public int missingScripts;
        }

        /// <summary>
        /// What importing would do with each file: add it where it was (New), update the project's copy (Update: the tank's own
        /// prefab and settings, or every asset with <see cref="ImportOptions.overwriteAssets"/>), use the project's copy (Keep,
        /// or SameFile when the project has the same file under another GUID), or add it under Imported/ because its place is
        /// taken by another file (Moved).
        /// </summary>
        public static List<PlannedFile> Plan(TankFile info, ImportOptions options)
        {
            var plan = new List<PlannedFile>();
            if (info == null || !info.CanImport) return plan;
            string movedRoot = ImportedFolder + "/" + TankRigLibrary.SafeName(info.Name);
            bool yamlOnly = true;
            using (var zip = ZipFile(info.file))
            {
                foreach (var e in info.entries)
                {
                    string role = e.Str("role");
                    if (role == Roles.Thumbnail) continue;
                    string guid = e.Str("guid"), path = e.Str("path");
                    byte[] data = Read(zip.GetEntry(e.Str("file")));
                    if (IsSerializedAsset(path) && !IsYaml(data)) yamlOnly = false;
                    var pf = new PlannedFile { entry = e, target = path };
                    string existing = AssetDatabase.GUIDToAssetPath(guid);
                    if (!string.IsNullOrEmpty(existing) && File.Exists(existing))
                    {
                        pf.target = existing;
                        bool same = Hash(File.ReadAllBytes(existing)) == e.Str("sha256");
                        bool own = role == Roles.Prefab || role == Roles.Settings;
                        pf.action = same ? FileAction.Keep : own || options.overwriteAssets ? FileAction.Update : FileAction.Keep;
                    }
                    else if (File.Exists(path))
                    {
                        string theirs = AssetDatabase.AssetPathToGUID(path);
                        if (Hash(File.ReadAllBytes(path)) == e.Str("sha256") && !string.IsNullOrEmpty(theirs) && role == Roles.Asset)
                        { pf.action = FileAction.SameFile; pf.projectGuid = theirs; }
                        else { pf.action = FileAction.Moved; pf.target = movedRoot + "/" + path.Substring("Assets/".Length); }
                    }
                    else pf.action = FileAction.New;
                    plan.Add(pf);
                }
            }
            // a file the project already has under another GUID is shared by pointing the tank's files at that GUID, which
            // needs them as text (YAML); with binary serialization it is copied under Imported/ instead
            if (!yamlOnly)
                foreach (var pf in plan.Where(p => p.action == FileAction.SameFile))
                {
                    pf.action = FileAction.Moved;
                    pf.target = movedRoot + "/" + pf.entry.Str("path").Substring("Assets/".Length);
                    pf.projectGuid = null;
                }
            // the tank itself goes to the library (Assets/TankRig/Saved/<name> 2/...) when its place is taken by another tank
            var prefab = plan.FirstOrDefault(p => p.entry.Str("role") == Roles.Prefab && p.entry.Bool("main", true));
            if (prefab != null && prefab.action == FileAction.Moved)
            {
                string name = Path.GetFileName(prefab.entry.Str("path"));
                prefab.target = TankRigLibrary.UniqueFolder(TankRigLibrary.Folder + "/" + TankRigLibrary.SafeName(Path.GetFileNameWithoutExtension(name))) + "/" + name;
            }
            var settings = plan.FirstOrDefault(p => p.entry.Str("role") == Roles.Settings);
            if (prefab != null && settings != null && (settings.action == FileAction.New || settings.action == FileAction.Moved))
            {
                settings.action = File.Exists(TankRigLibrary.SettingsPathOf(prefab.target)) ? FileAction.Update : settings.action;
                settings.target = TankRigLibrary.SettingsPathOf(prefab.target);
            }
            // moved files must not land on each other either
            foreach (var pf in plan.Where(p => p.action == FileAction.Moved && p != prefab && p != settings))
                if (File.Exists(pf.target)) pf.target = UniquePath(pf.target);
            return plan;
        }

        static string UniquePath(string path)
        {
            string dir = Path.GetDirectoryName(path).Replace('\\', '/'), name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                string p = $"{dir}/{name} {i}{ext}";
                if (!File.Exists(p)) return p;
            }
        }

        static readonly string[] SerializedExtensions = { ".prefab", ".mat", ".asset", ".controller", ".overrideController", ".anim", ".playable", ".physicMaterial", ".physicsMaterial", ".mask", ".lighting", ".renderTexture", ".cubemap", ".flare", ".guiskin", ".fontsettings", ".signal", ".terrainlayer", ".brush", ".mixer", ".spriteatlas" };
        static bool IsSerializedAsset(string path) => SerializedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        static bool IsYaml(byte[] data) => data.Length >= 5 && data[0] == '%' && data[1] == 'Y' && data[2] == 'A' && data[3] == 'M' && data[4] == 'L';
        static bool IsText(string path, byte[] data) =>
            path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || IsYaml(data);

        /// <summary>Copies the tank file's assets into the project as <see cref="Plan"/> says, then (optionally) puts the tank into the open scene.</summary>
        public static ImportResult Import(TankFile info, ImportOptions options, out string error)
        {
            error = null;
            options = options ?? new ImportOptions();
            if (info == null || !info.CanImport) { error = info?.errors.FirstOrDefault() ?? "ファイルがありません。"; return null; }
            if (EditorApplication.isPlayingOrWillChangePlaymode) { error = "プレイ中は読み込めません。■ で止めてから読み込んでください。"; return null; }
            var plan = Plan(info, options);
            var result = new ImportResult();
            result.warnings.AddRange(info.warnings);

            // GUIDs of the file that become the project's own (same file already there under another GUID)
            var remap = plan.Where(p => p.action == FileAction.SameFile).ToDictionary(p => p.entry.Str("guid"), p => p.projectGuid);
            try
            {
                AssetDatabase.StartAssetEditing();
                using (var zip = ZipFile(info.file))
                {
                    foreach (var pf in plan)
                    {
                        switch (pf.action)
                        {
                            case FileAction.Keep: result.kept++; continue;
                            case FileAction.SameFile: result.shared++; continue;
                            case FileAction.Update: result.updated++; break;
                            case FileAction.Moved: result.moved++; break;
                            default: result.added++; break;
                        }
                        string name = pf.entry.Str("file");
                        Directory.CreateDirectory(Path.GetDirectoryName(pf.target));
                        File.WriteAllBytes(pf.target, Remap(pf.target, Read(zip.GetEntry(name)), remap));
                        File.WriteAllBytes(pf.target + ".meta", Remap(pf.target + ".meta", Read(zip.GetEntry(name + ".meta")), remap));
                    }
                }
            }
            catch (Exception ex)
            {
                error = "読み込みの途中で失敗しました: " + ex.Message;
                return null;
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }

            var main = plan.FirstOrDefault(p => p.entry == info.Main);
            result.prefabPath = main?.target;
            var prefab = result.prefabPath != null ? AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath) : null;
            if (!prefab) { error = "プレハブを読み込めませんでした: " + result.prefabPath; return result; }
            if (result.moved > 0)
                result.warnings.Add($"{result.moved} 個のファイルは、同じ場所に別のファイルがあったので {ImportedFolder}/{TankRigLibrary.SafeName(info.Name)} に入れました。");
            int differing = plan.Count(p => p.action == FileAction.Keep && p.target != null && File.Exists(p.target) && Hash(File.ReadAllBytes(p.target)) != p.entry.Str("sha256"));
            if (differing > 0)
                result.warnings.Add($"{differing} 個のアセットはプロジェクトに同じもの（同じ GUID）があり、内容が違うのでプロジェクトの方を使いました（上書きするには「アセットも上書き」）。");

            if (options.placeInScene)
            {
                result.placed = TankRigLibrary.Place(prefab, options.position);
                // the spare copy: values the prefab lost (a field the prefab could not read back, say) come from the settings
                if (info.settings != null)
                {
                    result.restored = TankRigSnapshot.Restore(result.placed.transform, info.settings);
                    foreach (var d in result.restored) Debug.Log($"[戦車の読み込み] 設定ファイルから戻しました: {d}");
                }
                foreach (var t in result.placed.GetComponentsInChildren<Transform>(true))
                    result.missingScripts += GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
                if (result.missingScripts > 0)
                    result.warnings.Add($"読み込めない部品（Missing Script）が {result.missingScripts} 個あります。必要なパッケージが入っているか確かめてください。");
            }
            return result;
        }

        static byte[] Remap(string path, byte[] data, Dictionary<string, string> remap)
        {
            if (remap.Count == 0 || !IsText(path, data)) return data;
            string s = Encoding.UTF8.GetString(data);
            bool changed = false;
            foreach (var kv in remap)
                if (s.Contains(kv.Key)) { s = s.Replace(kv.Key, kv.Value); changed = true; }
            return changed ? Encoding.UTF8.GetBytes(s) : data;
        }

        // ------------------------------------------------------------------ thumbnail

        static class Thumbnail
        {
            /// <summary>A 3/4 front view of the tank in the open scene's lighting (null if it cannot be drawn here).</summary>
            public static byte[] Render(GameObject prefab)
            {
                GameObject inst = null, camGo = null;
                RenderTexture rt = null;
                Texture2D tex = null;
                try
                {
                    inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                    inst.hideFlags = HideFlags.HideAndDontSave;
                    // high above everything else in the scene (under the ground it would sit in the terrain's shade)
                    inst.transform.SetPositionAndRotation(new Vector3(0f, 3000f, 0f), Quaternion.identity);
                    var rs = inst.GetComponentsInChildren<Renderer>(true)
                        .Where(r => r.enabled && !(r is ParticleSystemRenderer) && !(r is TrailRenderer) && !(r is LineRenderer)).ToList();
                    if (rs.Count == 0) return null;
                    var b = rs[0].bounds;
                    foreach (var r in rs) b.Encapsulate(r.bounds);
                    camGo = new GameObject("Tank thumbnail camera") { hideFlags = HideFlags.HideAndDontSave };
                    var cam = camGo.AddComponent<Camera>();
                    cam.fieldOfView = 30f;
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = new Color(0.32f, 0.36f, 0.4f, 1f);
                    var hd = camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
                    hd.clearColorMode = UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.ClearColorMode.Color;
                    hd.backgroundColorHDR = new Color(0.32f, 0.36f, 0.4f, 1f);
                    float radius = b.extents.magnitude;
                    // the hull fills the picture (the radius counts antennas and the barrel, so it frames loosely)
                    float dist = radius / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 0.72f;
                    var dir = (Quaternion.Euler(22f, -140f, 0f) * Vector3.forward).normalized;
                    camGo.transform.position = b.center - dir * dist;
                    camGo.transform.rotation = Quaternion.LookRotation(dir);
                    cam.nearClipPlane = Mathf.Max(0.05f, dist - radius * 2f);
                    cam.farClipPlane = dist + radius * 2f;
                    rt = new RenderTexture(384, 256, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    cam.targetTexture = rt;
                    // a few frames so the pipeline's exposure and history settle
                    for (int i = 0; i < 4; i++) cam.Render();
                    var prev = RenderTexture.active;
                    RenderTexture.active = rt;
                    tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                    tex.Apply();
                    RenderTexture.active = prev;
                    cam.targetTexture = null;
                    // nothing drawn (a pipeline that does not render here): no picture
                    var px = tex.GetPixels32();
                    var first = px[0];
                    if (px.All(p => p.r == first.r && p.g == first.g && p.b == first.b)) return null;
                    return tex.EncodeToPNG();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[戦車の書き出し] 見本の絵を描けませんでした（ファイルには影響しません）: " + ex.Message);
                    return null;
                }
                finally
                {
                    if (tex) UnityEngine.Object.DestroyImmediate(tex);
                    if (rt) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                    if (camGo) UnityEngine.Object.DestroyImmediate(camGo);
                    if (inst) UnityEngine.Object.DestroyImmediate(inst);
                }
            }
        }
    }
}
