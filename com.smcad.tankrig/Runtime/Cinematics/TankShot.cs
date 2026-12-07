using System;
using System.Collections;
using System.IO;
using System.Threading;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.Timeline;

namespace TankRig.Cinematics
{
    /// <summary>
    /// One shot (カット) = one Timeline: the director on this object plays the takes, camera and other tracks; this holds how
    /// the shot is filmed and rendered - frame rate, the camera, resolution and where the frames go. Rendering
    /// (<see cref="Render"/>, in play mode) steps the timeline exactly one frame at a time with game time locked to the frame
    /// rate, so effects and physics run as if in real time however long a frame takes to draw, and writes a PNG per frame.
    /// </summary>
    [RequireComponent(typeof(PlayableDirector))]
    [AddComponentMenu("SMC-AD/Tank Rigging/Cinematics/Tank Shot")]
    public class TankShot : MonoBehaviour
    {
        public enum FrameRate
        {
            [InspectorName("24 fps（映画）")] F24 = 24,
            [InspectorName("25 fps（PAL・欧州の放送）")] F25 = 25,
            [InspectorName("30 fps（NTSC・ネット動画）")] F30 = 30,
            [InspectorName("48 fps（HFR 映画）")] F48 = 48,
            [InspectorName("50 fps（欧州の放送・高速）")] F50 = 50,
            [InspectorName("60 fps（ゲーム・ネット動画）")] F60 = 60,
        }

        [Tooltip("撮影のフレームレート。タイムラインのコマもこれに合わせる")] public FrameRate frameRate = FrameRate.F24;
        [Tooltip("このショットのカメラ")] public Camera shotCamera;
        [Tooltip("書き出しの解像度")] public int width = 1920, height = 1080;
        [Tooltip("書き出し先（プロジェクトのフォルダからの相対パス、または絶対パス）")] public string outputFolder = "Renders";
        [Tooltip("乱数の種（毎回同じ結果にする）")] public int seed = 12345;
        [Tooltip("書き出し前に先頭で止めて回すフレーム数（露出・TAA・雲が落ち着くまで）")] public int warmupFrames = 24;
        [Tooltip("書き出し後に動画（MP4, H.264）も作る（ffmpeg が必要）")] public bool encodeVideo = true;
        [Tooltip("動画の画質（CRF、小さいほど高画質。16 ≒ ほぼ劣化なし）")] [Range(10, 30)] public int crf = 16;
        [Tooltip("書き出す範囲（秒）。終わりが 0 以下ならタイムラインの最後まで")] public float rangeStart, rangeEnd;

        public int Fps => (int)frameRate;
        public PlayableDirector Director => GetComponent<PlayableDirector>();

        /// <summary>Raised when a render has written its last frame: the shot, the folder of PNGs (f00000.png...), frames, fps.</summary>
        public static event Action<TankShot, string, int, int> RenderFinished;
        public static TankShot Rendering { get; private set; }
        public int RenderedFrames { get; private set; }
        public int TotalFrames { get; private set; }
        public string LastOutput { get; private set; }

        void OnValidate() => SyncCamera();

        /// <summary>Hands the frame rate to the camera (shutter) and the timeline (frame grid).</summary>
        public void SyncCamera()
        {
            if (shotCamera && shotCamera.TryGetComponent<ShotCamera>(out var sc)) sc.frameRate = Fps;
            var d = GetComponent<PlayableDirector>();
            if (d && d.playableAsset is TimelineAsset tl && Math.Abs(tl.editorSettings.frameRate - Fps) > 1e-6) tl.editorSettings.frameRate = Fps;
        }

        public string ResolveOutput()
        {
            string root = Path.GetDirectoryName(Application.dataPath);
            string baseDir = Path.IsPathRooted(outputFolder) ? outputFolder : Path.Combine(root, string.IsNullOrEmpty(outputFolder) ? "Renders" : outputFolder);
            return Path.Combine(baseDir, name, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        }

        /// <summary>Renders the shot (play mode only). Returns false if it cannot start.</summary>
        public bool Render()
        {
            if (!Application.isPlaying || Rendering) return false;
            var d = Director;
            if (!d || !d.playableAsset || !shotCamera) { Debug.LogError("[TankRig] 書き出し: タイムラインかカメラがありません", this); return false; }
            Rendering = this;
            finishing = false;
            HandDrawnFrames = 0;
            fps = Fps;
            SyncCamera();
            folder = ResolveOutput();
            Directory.CreateDirectory(folder);
            LastOutput = folder;

            double end = rangeEnd > 0f ? Math.Min(rangeEnd, d.duration) : d.duration;
            start = Math.Max(0.0, rangeStart);
            first = (int)Math.Round(start * fps);
            int last = (int)Math.Floor(end * fps + 1e-6);
            TotalFrames = Mathf.Max(1, last - first + 1);
            RenderedFrames = 0;
            frame = -Mathf.Max(0, warmupFrames);
            pending = 0;
            writeError = null;

            savedCapture = Time.captureFramerate;
            savedTarget = shotCamera.targetTexture;
            savedEnabled = shotCamera.enabled;
            savedMode = d.timeUpdateMode;
            Time.captureFramerate = fps;   // game time steps exactly 1/fps per drawn frame
            UnityEngine.Random.InitState(seed);
            rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "TankShot", antiAliasing = 1 };
            rt.Create();
            shotCamera.targetTexture = rt;
            // the camera renders in HDRP's normal loop (its motion vectors / history need that); a frame is read back at the
            // start of the next one, before the timeline moves on. If nothing drew it (batch mode), it is drawn by hand.
            shotCamera.enabled = true;
            renderedThisFrame = false;
            RenderPipelineManager.endContextRendering -= OnEndContext;
            RenderPipelineManager.endContextRendering += OnEndContext;
            if (shotCamera.TryGetComponent<ShotCamera>(out var sc)) sc.frameRate = fps;

            d.Stop();
            d.timeUpdateMode = DirectorUpdateMode.Manual;
            d.extrapolationMode = DirectorWrapMode.Hold;
            d.RebuildGraph();
            d.Play();
            d.time = start;
            d.Evaluate();
            stepper = gameObject.AddComponent<TankShotStepper>();
            stepper.shot = this;
            return true;
        }

        int fps, first, frame, pending, savedCapture;
        double start;
        string folder;
        Exception writeError;
        RenderTexture rt, savedTarget;
        bool savedEnabled;
        DirectorUpdateMode savedMode;
        TankShotStepper stepper;
        bool renderedThisFrame, finishing;
        /// <summary>Frames HDRP did not draw by itself during the last render (drawn by hand: motion blur may be off). 0 in the editor.</summary>
        public int HandDrawnFrames { get; private set; }

        void OnEndContext(ScriptableRenderContext ctx, System.Collections.Generic.List<Camera> cams)
        {
            if (Rendering == this && cams.Contains(shotCamera)) renderedThisFrame = true;
        }

        /// <summary>
        /// Start of a frame (before every other Update): write the frame drawn last time, then pose the scene for this one.
        /// </summary>
        internal void StepFrame()
        {
            if (Rendering != this || !rt || finishing) return;
            if (!renderedThisFrame) { shotCamera.Render(); HandDrawnFrames++; }   // nobody drew it (batch mode): draw the scene as the last frame left it
            renderedThisFrame = false;
            if (frame >= 0) WriteFrame(frame);
            frame++;
            if (frame >= TotalFrames) { finishing = true; StartCoroutine(Finish()); return; }
            var d = Director;
            d.time = frame < 0 ? start : (first + frame) / (double)fps;
            d.Evaluate();
        }

        void WriteFrame(int index)
        {
            string path = Path.Combine(folder, $"f{index:00000}.png");
            Interlocked.Increment(ref pending);
            int w = width, h = height;
            AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, req =>
            {
                if (req.hasError) { writeError = new Exception("GPU readback failed at " + path); Interlocked.Decrement(ref pending); return; }
                var data = req.GetData<byte>().ToArray();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        var png = ImageConversion.EncodeArrayToPNG(data, GraphicsFormat.R8G8B8A8_SRGB, (uint)w, (uint)h);
                        File.WriteAllBytes(path, png);
                    }
                    catch (Exception e) { writeError = e; }
                    finally { Interlocked.Decrement(ref pending); }
                });
            });
            RenderedFrames = index + 1;
            if (pending > 24) AsyncGPUReadback.WaitAllRequests();   // don't run away from the encoder threads (memory)
        }

        IEnumerator Finish()
        {
            Destroy(stepper);
            RenderPipelineManager.endContextRendering -= OnEndContext;
            AsyncGPUReadback.WaitAllRequests();
            while (Volatile.Read(ref pending) > 0) yield return null;
            var d = Director;
            shotCamera.targetTexture = savedTarget;
            shotCamera.enabled = savedEnabled;
            rt.Release();
            Destroy(rt);
            rt = null;
            Time.captureFramerate = savedCapture;
            d.timeUpdateMode = savedMode;
            d.Pause();
            Rendering = null;
            finishing = false;
            if (writeError != null) Debug.LogError("[TankRig] 書き出し: " + writeError.Message, this);
            Debug.Log($"[TankRig] 書き出し完了: {TotalFrames} フレーム（{fps} fps, {TotalFrames / (float)fps:0.00} 秒） → {folder}{(HandDrawnFrames > 0 ? $"（手で描いたフレーム {HandDrawnFrames}）" : "")}", this);
            RenderFinished?.Invoke(this, folder, TotalFrames, fps);
        }
    }
}
