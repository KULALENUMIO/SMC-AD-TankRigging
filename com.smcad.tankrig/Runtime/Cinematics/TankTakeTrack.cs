using System.Collections.Generic;
using System.ComponentModel;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace TankRig.Cinematics
{
    /// <summary>
    /// Timeline track that plays takes (<see cref="TankTake"/>) on a tank. Drop takes on it as clips (trim, move, cut between
    /// takes); scrubbing in edit mode poses the tank exactly as recorded, play mode / rendering also runs its effects and
    /// fires the main gun where the take did. Fire markers (<see cref="TankFireMarker"/>) add shots, machine-gun bursts and
    /// light switches on top.
    /// </summary>
    [TrackColor(0.55f, 0.62f, 0.32f)]
    [TrackClipType(typeof(TankTakeClip))]
    [TrackBindingType(typeof(TankController))]
    [DisplayName("SMC-AD/戦車テイク")]
    public class TankTakeTrack : TrackAsset
    {
        public override Playable CreateTrackMixer(PlayableGraph graph, GameObject go, int inputCount)
        {
            var mixer = ScriptPlayable<TankTakeMixer>.Create(graph, inputCount);
            var b = mixer.GetBehaviour();
            b.markers.Clear();
            foreach (var m in GetMarkers())
                if (m is TankFireMarker || m is TankKillMarker) b.markers.Add((Marker)m);
            b.markers.Sort((x, y) => x.time.CompareTo(y.time));
            b.director = go ? go.GetComponent<PlayableDirector>() : null;
            return mixer;
        }

        public override void GatherProperties(PlayableDirector director, IPropertyCollector driver)
        {
            // scrubbing in edit mode moves these: register them so leaving the preview puts the scene back as it was
            var tank = director.GetGenericBinding(this) as TankController;
            if (!tank) return;
            driver.AddFromComponent(tank.gameObject, tank.transform);
            if (tank.turret) driver.AddFromComponent(tank.turret.gameObject, tank.turret);
            if (tank.gun) driver.AddFromComponent(tank.gun.gameObject, tank.gun);
            if (tank.barrel) driver.AddFromComponent(tank.barrel.gameObject, tank.barrel);
            foreach (var t in new[] { tank.leftTrack, tank.rightTrack })
            {
                if (!t) continue;
                foreach (var w in t.wheels)
                    if (w != null && w.transform) driver.AddFromComponent(w.transform.gameObject, w.transform);
            }
            base.GatherProperties(director, driver);
        }
    }

    /// <summary>A take on a <see cref="TankTakeTrack"/>.</summary>
    [DisplayName("戦車テイク")]
    public class TankTakeClip : PlayableAsset, ITimelineClipAsset
    {
        public TankTake take;

        public ClipCaps clipCaps => ClipCaps.ClipIn;
        public override double duration => take && take.duration > 0f ? take.duration : 5.0;

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var p = ScriptPlayable<TankTakeBehaviour>.Create(graph);
            p.GetBehaviour().take = take;
            return p;
        }
    }

    public class TankTakeBehaviour : PlayableBehaviour
    {
        public TankTake take;
    }

    /// <summary>
    /// Plays the take of the clip under the playhead (no blending: overlapping clips cut to the later one), fires the
    /// take's shots and the track's markers as the playhead passes them (play mode only). Once the tank is knocked out
    /// (a kill marker, a scripted hit, or the game) it coasts to a stop along the take it was playing and stays there.
    /// </summary>
    public class TankTakeMixer : PlayableBehaviour
    {
        public readonly List<Marker> markers = new List<Marker>();
        public PlayableDirector director;

        TankController tank;
        readonly TankPose pose = new TankPose();
        double lastTime = -1;
        TankTake lastTake;
        float lastLocal;
        float burstUntil = -1f;
        // knocked out: the take it was on, where and when, and how long it takes to roll to a stop
        TankTake deadTake;
        float deadLocal, deadSince, stopTime;

        public override void ProcessFrame(Playable playable, FrameData info, object playerData)
        {
            tank = playerData as TankController;
            if (!tank) return;
            bool live = Application.isPlaying;
            double now = director ? director.time : playable.GetTime();
            if (live && tank.knockedOut && deadTake) { Coast((float)now); lastTime = now; return; }

            // the clip under the playhead: the later one where clips overlap
            int best = -1;
            for (int i = 0; i < playable.GetInputCount(); i++)
                if (playable.GetInputWeight(i) > 0f) best = i;
            if (best < 0)
            {
                lastTake = null;
                lastTime = now;
                return;   // between clips: the tank stays where the last one left it
            }
            var input = (ScriptPlayable<TankTakeBehaviour>)playable.GetInput(best);
            var take = input.GetBehaviour().take;
            if (!take || take.FrameCount == 0) return;
            float local = (float)input.GetTime();
            take.Sample(local, pose);

            float dt = live ? Time.deltaTime : 0f;
            bool forward = live && lastTime >= 0 && now > lastTime && now - lastTime < 1.0;
            if (live && burstUntil > (float)now) pose.machineGun = true;
            bool jumped = live && (lastTime < 0 || !forward && now != lastTime || take != lastTake);   // (first frame, back from a gap too)
            if (jumped) tank.ClearRecoilKick();   // jumped (or cut to another take), not played on
            tank.ApplyPose(pose, dt, live);
            if (jumped) tank.PlaybackJumped();   // the effects must not read the jump as speed

            if (forward && !tank.knockedOut)
            {
                if (take == lastTake)
                    foreach (var e in take.EventsBetween(lastLocal, local))
                        if (e.kind == TankTake.EventKind.MainGun) tank.FireMainInPlayback(0f);   // the take already rocks
                foreach (var m in markers)
                    if (m.time > lastTime && m.time <= now && !tank.knockedOut) Fire(m, (float)now);
            }
            if (live && tank.knockedOut && !deadTake)
            {
                // knocked out this frame: from here on it rolls to a stop along this take (engine dead, tracks dragging)
                deadTake = take;
                deadLocal = local;
                deadSince = (float)now;
                float brake = Mathf.Clamp(0.5f * Mathf.Min(tank.braking, tank.tractionGrip * 9.81f), 2f, 8f);
                stopTime = Mathf.Max(0.3f, Mathf.Abs(pose.speed) / brake);
            }
            lastTake = take;
            lastLocal = local;
            lastTime = now;
        }

        // the take slowed down evenly to a stop: local time = t0 + s - s^2 / 2T (its speed falls linearly to nothing in T)
        void Coast(float now)
        {
            float s = Mathf.Clamp(now - deadSince, 0f, stopTime);
            float rate = 1f - s / stopTime;
            float local = Mathf.Min(deadLocal + s - s * s / (2f * stopTime), deadTake.duration);
            deadTake.Sample(local, pose);
            pose.speed *= rate;
            pose.throttle = 0f; pose.steer = 0f; pose.machineGun = false; pose.mainHold = false; pose.secondary = false;
            tank.ApplyPose(pose, Time.deltaTime, true);
        }

        void Fire(Marker marker, float now)
        {
            if (marker is TankKillMarker k) { ScriptedHits.KillNow(tank, k.level, k.seed); return; }
            if (!(marker is TankFireMarker m)) return;
            switch (m.action)
            {
                case TankFireMarker.Action.MainGun: ScriptedHits.FireMain(tank, m.Plan, m.recoil, $"{tank.name} の {m.time:0.00} 秒のマーカー"); break;
                case TankFireMarker.Action.MachineGunBurst: burstUntil = now + Mathf.Max(0.05f, m.duration); break;
                case TankFireMarker.Action.LightsOn: tank.SetLights(true); break;
                case TankFireMarker.Action.LightsOff: tank.SetLights(false); break;
            }
        }

        public override void OnGraphStop(Playable playable)
        {
            // edit mode: the preview ended (Timeline window closed / director stopped)
            if (!Application.isPlaying && tank && tank.IsPlayingBack) tank.EndPlayback();
        }

        public override void OnPlayableDestroy(Playable playable)
        {
            // leaving the preview / play: hand the tank back (edit mode: the tracks rebuild their rest pose)
            if (tank && tank.IsPlayingBack) tank.EndPlayback();
        }
    }

    /// <summary>Something the tank does at a moment on a <see cref="TankTakeTrack"/> (play mode and rendering only).</summary>
    [DisplayName("戦車: 発砲・ライト")]
    public class TankFireMarker : Marker
    {
        public enum Action
        {
            [InspectorName("主砲を撃つ")] MainGun,
            [InspectorName("機銃の連射")] MachineGunBurst,
            [InspectorName("ライトをつける")] LightsOn,
            [InspectorName("ライトを消す")] LightsOff,
        }

        public Action action = Action.MainGun;
        [Tooltip("機銃の連射の長さ（秒）")] public float duration = 1.5f;
        [Tooltip("主砲の反動で車体が揺れる強さ（1 = 物理演算と同じ、0 = 揺れない）。テイクの姿勢に足す")] [Range(0f, 2f)] public float recoil = 1f;
        [Tooltip("この弾が最初に当たった戦車でどうなるか（自動 = ゲームの判定のまま）")] public HitResult result = HitResult.Auto;
        [Tooltip("貫通したとき、当たった戦車を撃破する")] public KillChoice kill = KillChoice.None;
        [Tooltip("当たってから撃破までの秒数")] [Min(0f)] public float killDelay = 0f;
        [Tooltip("燃え方・砲塔の飛び方の乱数の種（同じ種なら毎回同じ。0 = 毎回変わる）")] public int seed = 1;

        public HitPlan Plan => new HitPlan { result = result, kill = kill, delay = killDelay, seed = seed };
    }

    /// <summary>
    /// Knocks the track's tank out at this moment (play mode and rendering only): it stops firing, its lights go out, it rolls
    /// to a stop along its take and burns as the level says (<see cref="TankWreck"/>). For kills without a shot on screen;
    /// a fire marker's round can kill too (its 命中の結果 = 貫通 and 撃破).
    /// </summary>
    [DisplayName("戦車: 撃破")]
    public class TankKillMarker : Marker
    {
        [Tooltip("撃破のされ方")] public KillChoice level = KillChoice.LargeFire;
        [Tooltip("燃え方・砲塔の飛び方の乱数の種（同じ種なら毎回同じ。0 = 毎回変わる）")] public int seed = 1;
    }
}
