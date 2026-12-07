using System;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace TankRig.Cinematics
{
    /// <summary>
    /// Records a tank's performance in play mode into a <see cref="TankTake"/>: drive it yourself (手動運転, keyboard and
    /// mouse as usual) or let it drive a <see cref="TankPath"/> (道筋). F9 starts / stops by hand; a path take stops by
    /// itself at the end of the path. In the editor the take is saved as an asset (Assets/Cinematics/Takes) when it ends
    /// or play mode is left.
    /// </summary>
    [DefaultExecutionOrder(10000)]   // after the controller, the tracks and the physics interpolation: the pose as drawn
    [AddComponentMenu("SMC-AD/Tank Rigging/Cinematics/Tank Take Recorder")]
    public class TankTakeRecorder : MonoBehaviour
    {
        public enum Mode
        {
            [InspectorName("手動運転")] Manual,
            [InspectorName("道筋を走る")] Path,
        }

        public TankController tank;
        public Mode mode = Mode.Manual;
        [Tooltip("道筋（Mode = 道筋を走る）")] public TankPath path;
        [Tooltip("テイクの名前（保存するファイル名の頭）")] public string takeName = "Take";
        [Tooltip("プレイ開始と同時に収録する")] public bool recordOnPlay = true;
        [Tooltip("収録中はこのフレームレートで時間を刻む（0 = 実時間）。重い場面でもコマ落ちしないが、遅い PC では運転がスローになる")]
        public int lockFrameRate;
        [Tooltip("道筋の終わりに着いてから収録を止めるまで（秒）")] public float tail = 1.5f;
        [Tooltip("収録の長さの上限（秒）")] public float maxDuration = 300f;

        /// <summary>Raised when a take ends (the editor saves it as an asset).</summary>
        public static event Action<TankTakeRecorder, TankTake> TakeFinished;

        public bool Recording { get; private set; }
        public TankTake Current => take;
        public TankTake Last { get; private set; }
        public float RecordedSeconds => Recording ? Time.time - t0 : 0f;

        TankTake take;
        readonly TankPose pose = new TankPose();
        float t0, tailTimer;
        TankPathDriver driver;
        int savedCapture;

        void Reset() => tank = GetComponent<TankController>();

        void Start()
        {
            if (!tank) tank = GetComponent<TankController>();
            if (recordOnPlay) Begin();
        }

        void OnEnable()
        {
            if (tank) tank.GunFired += OnGunFired;
        }

        void OnDisable()
        {
            if (tank) tank.GunFired -= OnGunFired;
            if (Recording) End();
        }

        public void Begin()
        {
            if (!tank) tank = GetComponent<TankController>();
            if (!tank) { Debug.LogWarning("[TankRig] 収録: TankController がありません", this); return; }
            tank.GunFired -= OnGunFired;
            tank.GunFired += OnGunFired;
            take = ScriptableObject.CreateInstance<TankTake>();
            take.name = takeName;
            take.tankName = tank.name;
            take.source = mode == Mode.Path && path ? "道筋: " + path.name : "手動運転";
            take.Clear(tank.leftTrack ? tank.leftTrack.ArmCount : 0, tank.rightTrack ? tank.rightTrack.ArmCount : 0);
            savedCapture = Time.captureFramerate;
            if (lockFrameRate > 0) Time.captureFramerate = lockFrameRate;
            driver = null;
            if (mode == Mode.Path)
            {
                driver = tank.GetComponent<TankPathDriver>();
                if (!driver) driver = tank.gameObject.AddComponent<TankPathDriver>();
                driver.tank = tank;
                driver.path = path;
                driver.Begin();
                if (!driver.Running) { Destroy(take); take = null; return; }
            }
            else tank.useExternalInput = false;
            t0 = Time.time;
            tailTimer = tail;
            Recording = true;
            Debug.Log($"[TankRig] 収録開始: {take.source}（F9 で停止）", this);
        }

        public void End()
        {
            if (!Recording) return;
            Recording = false;
            if (driver) { driver.Stop(); tank.useExternalInput = false; }
            if (lockFrameRate > 0) Time.captureFramerate = savedCapture;
            Last = take;
            Debug.Log($"[TankRig] 収録終了: {take.duration:0.0} 秒, {take.FrameCount} フレーム, 発砲 {take.events.Count}", this);
            TakeFinished?.Invoke(this, take);
            take = null;
        }

        void OnGunFired(TankController t, TankController.GunShot shot)
        {
            if (!Recording || shot.secondary != null) return;
            take.events.Add(new TankTake.Event { time = Time.time - t0, kind = TankTake.EventKind.MainGun });
        }

        void Update()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb != null && kb.f9Key.wasPressedThisFrame)
            {
                if (Recording) End(); else Begin();
            }
#endif
        }

        void LateUpdate()
        {
            if (!Recording) return;
            float t = Time.time - t0;
            tank.CapturePose(pose);
            take.Add(t, pose);
            if (driver && driver.Finished)
            {
                tailTimer -= Time.deltaTime;
                if (tailTimer <= 0f) End();
            }
            if (t >= maxDuration) End();
        }
    }
}
