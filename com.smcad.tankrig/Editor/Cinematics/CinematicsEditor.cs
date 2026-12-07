using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Timeline;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.Timeline;
using Debug = UnityEngine.Debug;

namespace TankRig.Cinematics.Editor
{
    /// <summary>Editor glue for the cinematics: saves finished takes, starts renders, runs ffmpeg, creates shots.</summary>
    [InitializeOnLoad]
    public static class CinematicsEditor
    {
        public const string TakeFolder = "Assets/Cinematics/Takes";
        public const string ShotFolder = "Assets/Cinematics/Shots";
        const string RenderKey = "TankRig.Cinematics.RenderShot";
        const string RecordKey = "TankRig.Cinematics.Record";
        public const string FfmpegPref = "TankRig.Cinematics.Ffmpeg";

        static CinematicsEditor()
        {
            TankTakeRecorder.TakeFinished -= SaveTake;
            TankTakeRecorder.TakeFinished += SaveTake;
            TankShot.RenderFinished -= OnRenderFinished;
            TankShot.RenderFinished += OnRenderFinished;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        // ------------------------------------------------------------------ takes

        /// <summary>The last take saved in this editor session.</summary>
        public static TankTake LastSaved { get; private set; }

        static void SaveTake(TankTakeRecorder rec, TankTake take)
        {
            if (!take || take.FrameCount < 2) return;
            Directory.CreateDirectory(TakeFolder);
            string baseName = string.IsNullOrWhiteSpace(rec.takeName) ? "Take" : rec.takeName.Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) baseName = baseName.Replace(c, '_');
            string path = AssetDatabase.GenerateUniqueAssetPath($"{TakeFolder}/{baseName}_{DateTime.Now:MMdd_HHmmss}.asset");
            take.name = Path.GetFileNameWithoutExtension(path);
            AssetDatabase.CreateAsset(take, path);
            AssetDatabase.SaveAssets();
            LastSaved = take;
            Debug.Log($"[TankRig] テイクを保存: {path}（{take.duration:0.0} 秒）", take);
        }

        public static TankTake[] AllTakes() =>
            AssetDatabase.FindAssets("t:" + nameof(TankTake))
                .Select(g => AssetDatabase.LoadAssetAtPath<TankTake>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(t => t).OrderByDescending(t => File.GetLastWriteTimeUtc(AssetDatabase.GetAssetPath(t))).ToArray();

        /// <summary>Puts a recorder on the tank and enters play mode; it starts recording at once.</summary>
        public static void RecordInPlayMode(TankController tank, TankTakeRecorder.Mode mode, TankPath path, string takeName, int lockFrameRate)
        {
            if (!tank) return;
            var rec = tank.GetComponent<TankTakeRecorder>();
            if (!rec) rec = Undo.AddComponent<TankTakeRecorder>(tank.gameObject);
            Undo.RecordObject(rec, "収録の設定");
            rec.tank = tank;
            rec.mode = mode;
            rec.path = path;
            rec.takeName = takeName;
            rec.lockFrameRate = lockFrameRate;
            rec.recordOnPlay = true;
            // other shots must not drive the tank while it is being recorded
            SessionState.SetString(RecordKey, tank.name);
            EditorApplication.isPlaying = true;
        }

        // ------------------------------------------------------------------ rendering

        public static void RenderInPlayMode(TankShot shot)
        {
            if (!shot) return;
            SessionState.SetString(RenderKey, shot.name);
            if (EditorApplication.isPlaying) StartPendingRender();
            else EditorApplication.isPlaying = true;
        }

        static void OnPlayMode(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.EnteredPlayMode)
            {
                string rec = SessionState.GetString(RecordKey, "");
                if (rec.Length > 0)
                {
                    SessionState.EraseString(RecordKey);
                    // while recording, shots in the scene keep their hands off the tank
                    foreach (var d in UnityEngine.Object.FindObjectsByType<PlayableDirector>(FindObjectsSortMode.None))
                        if (d.GetComponent<TankShot>()) d.Stop();
                }
                StartPendingRender();
            }
            else if (s == PlayModeStateChange.ExitingPlayMode)
            {
                SessionState.EraseString(RenderKey);
                // stop any recorder now (saves its take) rather than in OnDisable half-way through the teardown
                foreach (var r in UnityEngine.Object.FindObjectsByType<TankTakeRecorder>(FindObjectsSortMode.None))
                    if (r.Recording) r.End();
            }
        }

        static void StartPendingRender()
        {
            string name = SessionState.GetString(RenderKey, "");
            if (name.Length == 0) return;
            SessionState.EraseString(RenderKey);
            var shot = UnityEngine.Object.FindObjectsByType<TankShot>(FindObjectsSortMode.None).FirstOrDefault(x => x.name == name);
            if (!shot) { Debug.LogError("[TankRig] 書き出し: ショット " + name + " が見つかりません"); return; }
            // recorders would record the playback: off while rendering
            foreach (var r in UnityEngine.Object.FindObjectsByType<TankTakeRecorder>(FindObjectsSortMode.None)) { r.recordOnPlay = false; if (r.Recording) r.End(); }
            shot.Render();
        }

        /// <summary>Set by tests / batch runs: keep play mode after a render.</summary>
        public static bool StayInPlayModeAfterRender;

        static void OnRenderFinished(TankShot shot, string folder, int frames, int fps)
        {
            if (shot.encodeVideo)
            {
                string mp4 = Encode(folder, fps, shot.crf, shot.name);
                if (mp4 != null) EditorUtility.RevealInFinder(mp4);
            }
            if (!StayInPlayModeAfterRender) EditorApplication.isPlaying = false;
        }

        public static string FindFfmpeg()
        {
            string pref = EditorPrefs.GetString(FfmpegPref, "");
            if (pref.Length > 0 && File.Exists(pref)) return pref;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try
                {
                    string p = Path.Combine(dir.Trim('"'), Application.platform == RuntimePlatform.WindowsEditor ? "ffmpeg.exe" : "ffmpeg");
                    if (File.Exists(p)) return p;
                }
                catch (ArgumentException) { }
            }
            // winget installs it per user without touching the PATH of already running programs
            string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(winget))
            {
                var hit = Directory.GetDirectories(winget, "*FFmpeg*").SelectMany(d => Directory.GetFiles(d, "ffmpeg.exe", SearchOption.AllDirectories)).FirstOrDefault();
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>Encodes f00000.png... in <paramref name="folder"/> to an MP4 (H.264, yuv420p) next to it. Null if ffmpeg is missing or fails.</summary>
        public static string Encode(string folder, int fps, int crf, string name)
        {
            string ff = FindFfmpeg();
            if (ff == null)
            {
                Debug.LogWarning("[TankRig] ffmpeg が見つからないので動画は作りませんでした（連番 PNG はあります）。撮影ウィンドウで ffmpeg の場所を指定できます: " + folder);
                return null;
            }
            string mp4 = Path.Combine(folder, name + ".mp4");
            var psi = new ProcessStartInfo(ff,
                $"-y -hide_banner -loglevel error -framerate {fps} -i \"{Path.Combine(folder, "f%05d.png")}\" -c:v libx264 -preset slow -crf {crf} -pix_fmt yuv420p -movflags +faststart \"{mp4}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            };
            try
            {
                using (var p = Process.Start(psi))
                {
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    if (p.ExitCode != 0) { Debug.LogError("[TankRig] ffmpeg: " + err); return null; }
                }
            }
            catch (Exception e) { Debug.LogError("[TankRig] ffmpeg を起動できません: " + e.Message); return null; }
            Debug.Log("[TankRig] 動画を書き出しました: " + mp4);
            return mp4;
        }

        // ------------------------------------------------------------------ shots

        /// <summary>
        /// Creates a shot: a director with a new Timeline (Assets/Cinematics/Shots), a TankShot, and a ShotCamera looking at the
        /// tank, plus a take track bound to the tank (with <paramref name="take"/> on it, if given) and an animation track for
        /// the camera, ready to key.
        /// </summary>
        public static TankShot CreateShot(TankController tank, TankTake take, TankShot.FrameRate fps)
        {
            Directory.CreateDirectory(ShotFolder);
            int n = 1;
            while (GameObject.Find($"Shot_{n:00}") || File.Exists($"{ShotFolder}/Shot_{n:00}.playable")) n++;
            string shotName = $"Shot_{n:00}";

            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            timeline.editorSettings.frameRate = (int)fps;
            AssetDatabase.CreateAsset(timeline, $"{ShotFolder}/{shotName}.playable");

            var go = new GameObject(shotName);
            Undo.RegisterCreatedObjectUndo(go, "ショットを作る");
            var director = go.AddComponent<PlayableDirector>();
            director.playableAsset = timeline;
            director.playOnAwake = true;
            director.timeUpdateMode = DirectorUpdateMode.GameTime;
            director.extrapolationMode = DirectorWrapMode.Hold;
            var shot = go.AddComponent<TankShot>();
            shot.frameRate = fps;

            // camera: a three-quarter view of the tank (or of the scene view's centre)
            var camGo = new GameObject("ShotCamera");
            camGo.transform.SetParent(go.transform, false);
            var cam = camGo.AddComponent<Camera>();
            camGo.AddComponent<HDAdditionalCameraData>();
            camGo.AddComponent<Animator>();
            var sc = camGo.AddComponent<ShotCamera>();
            sc.frameRate = (int)fps;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 20000f;
            Vector3 target = tank ? tank.transform.position + Vector3.up * 1.5f : SceneView.lastActiveSceneView ? SceneView.lastActiveSceneView.pivot : Vector3.zero;
            Vector3 fwd = tank ? tank.transform.forward : Vector3.forward;
            Vector3 right = tank ? tank.transform.right : Vector3.right;
            camGo.transform.position = target + fwd * 14f + right * 9f + Vector3.up * 0.3f;
            camGo.transform.rotation = Quaternion.LookRotation(target - camGo.transform.position);
            sc.focalLength = 50f;
            sc.aperture = 4f;
            if (tank) sc.focusTarget = tank.transform;
            shot.shotCamera = cam;

            if (tank)
            {
                var track = timeline.CreateTrack<TankTakeTrack>(null, tank.name);
                director.SetGenericBinding(track, tank);
                if (take) AddTake(shot, track, take, 0.0);
            }
            var camTrack = timeline.CreateTrack<AnimationTrack>(null, "カメラ");
            director.SetGenericBinding(camTrack, camGo.GetComponent<Animator>());
            AssetDatabase.SaveAssets();
            shot.SyncCamera();
            Selection.activeGameObject = go;
            return shot;
        }

        /// <summary>The take track bound to <paramref name="tank"/> in the shot's timeline (made if missing).</summary>
        public static TankTakeTrack TrackFor(TankShot shot, TankController tank)
        {
            var director = shot.Director;
            var timeline = director.playableAsset as TimelineAsset;
            if (!timeline) return null;
            foreach (var t in timeline.GetOutputTracks())
                if (t is TankTakeTrack tt && director.GetGenericBinding(tt) as TankController == tank) return tt;
            var track = timeline.CreateTrack<TankTakeTrack>(null, tank.name);
            director.SetGenericBinding(track, tank);
            return track;
        }

        /// <summary>Puts a take on the track at <paramref name="start"/> seconds.</summary>
        public static TimelineClip AddTake(TankShot shot, TankTakeTrack track, TankTake take, double start)
        {
            var clip = track.CreateClip<TankTakeClip>();
            ((TankTakeClip)clip.asset).take = take;
            clip.displayName = take.name;
            clip.start = start;
            clip.duration = take.duration;
            EditorUtility.SetDirty(track);
            EditorUtility.SetDirty(track.timelineAsset);
            AssetDatabase.SaveAssets();
            if (TimelineEditor.inspectedDirector == shot.Director) TimelineEditor.Refresh(RefreshReason.ContentsAddedOrRemoved);
            return clip;
        }

        // ------------------------------------------------------------------ hits and kills

        /// <summary>An enum value's display name (its InspectorName, as the inspector shows it).</summary>
        public static string Label(Enum value)
        {
            var f = value.GetType().GetField(value.ToString());
            var a = f != null ? (InspectorNameAttribute)Attribute.GetCustomAttribute(f, typeof(InspectorNameAttribute)) : null;
            return a != null ? a.displayName : value.ToString();
        }

        /// <summary>What a fire marker does, in a line.</summary>
        public static string Describe(TankFireMarker m)
        {
            switch (m.action)
            {
                case TankFireMarker.Action.MainGun:
                    string s = "主砲";
                    if (m.result != HitResult.Auto) s += " → " + Label(m.result);
                    if (m.Plan.Kills) s += $" → 撃破: {Label(m.kill)}" + (m.killDelay > 0f ? $"（{m.killDelay:0.##} 秒後）" : "");
                    if (m.result == HitResult.Auto) s += "（命中の結果は自動）";
                    return s;
                case TankFireMarker.Action.MachineGunBurst: return $"機銃 {m.duration:0.##} 秒";
                default: return Label(m.action);
            }
        }

        /// <summary>What a kill marker does, in a line.</summary>
        public static string Describe(TankKillMarker k) => "撃破: " + Label(k.level);

        /// <summary>One row of a shot's hits and kills: a main-gun fire marker or a kill marker.</summary>
        public struct HitRow { public double time; public string tank; public string text; public Marker marker; public bool kill; }

        /// <summary>The shot's main-gun fire markers and kill markers in time order.</summary>
        public static System.Collections.Generic.List<HitRow> HitRows(TankShot shot)
        {
            var rows = new System.Collections.Generic.List<HitRow>();
            var d = shot ? shot.Director : null;
            if (!d || !(d.playableAsset is TimelineAsset tl)) return rows;
            foreach (var track in tl.GetOutputTracks().OfType<TankTakeTrack>())
            {
                var tank = d.GetGenericBinding(track) as TankController;
                string who = tank ? tank.name : $"（{track.name}: 戦車が結び付いていない）";
                foreach (var m in track.GetMarkers())
                {
                    if (m is TankFireMarker f && f.action == TankFireMarker.Action.MainGun)
                        rows.Add(new HitRow { time = f.time, tank = who, text = Describe(f), marker = f, kill = f.Plan.Kills });
                    else if (m is TankKillMarker k)
                        rows.Add(new HitRow { time = k.time, tank = who, text = Describe(k), marker = k, kill = true });
                }
            }
            rows.Sort((a, b) => a.time.CompareTo(b.time));
            return rows;
        }

        /// <summary>Puts the shot's playhead on <paramref name="time"/> and selects <paramref name="marker"/>.</summary>
        public static void JumpTo(TankShot shot, double time, UnityEngine.Object marker)
        {
            var d = shot.Director;
            if (!d) return;
            d.time = time;
            if (!Application.isPlaying) d.Evaluate();
            if (marker) Selection.activeObject = marker;
            TimelineEditor.Refresh(RefreshReason.WindowNeedsRedraw);
        }
    }
}
