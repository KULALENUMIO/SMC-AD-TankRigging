using System;
using System.Collections.Generic;
using UnityEngine;

namespace TankRig.Cinematics
{
    /// <summary>
    /// A recorded performance of one tank ("take"): the hull, turret, gun, suspension and belts at every recorded frame,
    /// what the driver did, and when the main gun fired. Recorded in play mode (<see cref="TankTakeRecorder"/>, by hand or
    /// along a <see cref="TankPath"/>), played back on a Timeline (<see cref="TankTakeTrack"/>) - like baked physics in
    /// Blender: scrubbing shows exactly what was recorded, rendering repeats it frame for frame.
    /// </summary>
    [CreateAssetMenu(menuName = "SMC-AD/Tank Rigging/Tank Take", fileName = "TankTake")]
    public class TankTake : ScriptableObject
    {
        [Serializable]
        public struct Frame
        {
            public float time;
            public Vector3 position;
            public Quaternion rotation, turret, gun;
            public Vector3 aimPoint;
            public float speed, throttle, steer;
            public bool machineGun, mainHold, secondary, lights;
        }

        public enum EventKind { MainGun }

        [Serializable]
        public struct Event
        {
            public float time;
            public EventKind kind;
        }

        [Tooltip("収録した戦車の名前（目安）")] public string tankName;
        [Tooltip("収録方法")] public string source;
        [Tooltip("長さ（秒）")] public float duration;
        [Tooltip("左右の履帯の転輪（アーム）の数")] public int leftArms, rightArms;
        [HideInInspector] public List<Frame> frames = new List<Frame>();
        /// <summary>Per frame: left arm angles, left belt offset, left belt distance, then the same for the right track.</summary>
        [HideInInspector] public List<float> tracks = new List<float>();
        public List<Event> events = new List<Event>();

        public int Stride => leftArms + 2 + rightArms + 2;
        public int FrameCount => frames.Count;

        public void Clear(int left, int right)
        {
            leftArms = left;
            rightArms = right;
            frames.Clear();
            tracks.Clear();
            events.Clear();
            duration = 0f;
        }

        public void Add(float time, TankPose p)
        {
            frames.Add(new Frame
            {
                time = time, position = p.position, rotation = p.rotation, turret = p.turret, gun = p.gun, aimPoint = p.aimPoint,
                speed = p.speed, throttle = p.throttle, steer = p.steer,
                machineGun = p.machineGun, mainHold = p.mainHold, secondary = p.secondary, lights = p.lights,
            });
            for (int i = 0; i < leftArms; i++) tracks.Add(i < p.leftArms.Length ? p.leftArms[i] : 0f);
            tracks.Add(p.leftOffset);
            tracks.Add(p.leftDistance);
            for (int i = 0; i < rightArms; i++) tracks.Add(i < p.rightArms.Length ? p.rightArms[i] : 0f);
            tracks.Add(p.rightOffset);
            tracks.Add(p.rightDistance);
            duration = Mathf.Max(duration, time);
        }

        /// <summary>Index of the last frame at or before <paramref name="t"/>.</summary>
        public int FrameAt(float t)
        {
            int lo = 0, hi = frames.Count - 1;
            if (hi < 0) return -1;
            if (t <= frames[0].time) return 0;
            if (t >= frames[hi].time) return hi;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (frames[mid].time <= t) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        /// <summary>The pose at time <paramref name="t"/> (seconds from the start of the take), interpolated between the recorded frames.</summary>
        public bool Sample(float t, TankPose p)
        {
            if (frames.Count == 0) return false;
            p.Resize(leftArms, rightArms);
            int i = FrameAt(t);
            int j = Mathf.Min(i + 1, frames.Count - 1);
            var a = frames[i];
            var b = frames[j];
            float span = b.time - a.time;
            float k = span > 1e-6f ? Mathf.Clamp01((t - a.time) / span) : 0f;
            p.position = Vector3.LerpUnclamped(a.position, b.position, k);
            p.rotation = Quaternion.Slerp(a.rotation, b.rotation, k);
            p.turret = Quaternion.Slerp(a.turret, b.turret, k);
            p.gun = Quaternion.Slerp(a.gun, b.gun, k);
            p.aimPoint = Vector3.LerpUnclamped(a.aimPoint, b.aimPoint, k);
            p.speed = Mathf.Lerp(a.speed, b.speed, k);
            p.throttle = Mathf.Lerp(a.throttle, b.throttle, k);
            p.steer = Mathf.Lerp(a.steer, b.steer, k);
            p.machineGun = a.machineGun;   // held buttons: as they were at the frame before
            p.mainHold = a.mainHold;
            p.secondary = a.secondary;
            p.lights = a.lights;

            int sa = i * Stride, sb = j * Stride, o = 0;
            Side(p.leftArms, ref p.leftOffset, ref p.leftDistance, sa, sb, k, ref o);
            Side(p.rightArms, ref p.rightOffset, ref p.rightDistance, sa, sb, k, ref o);
            return true;
        }

        void Side(float[] armsOut, ref float offset, ref float distance, int sa, int sb, float k, ref int o)
        {
            for (int n = 0; n < armsOut.Length; n++, o++) armsOut[n] = Mathf.Lerp(tracks[sa + o], tracks[sb + o], k);
            float offA = tracks[sa + o], distA = tracks[sa + o + 1], distB = tracks[sb + o + 1];
            o += 2;
            distance = Mathf.Lerp(distA, distB, k);
            // the links run back round the belt as the belt runs on (TankTrack: offset -= distance), so the offset in
            // between follows the distance instead of lerping across the wrap
            offset = offA - (distance - distA);
        }

        /// <summary>Main-gun shots in (<paramref name="from"/>, <paramref name="to"/>] (seconds into the take).</summary>
        public IEnumerable<Event> EventsBetween(float from, float to)
        {
            foreach (var e in events)
                if (e.time > from && e.time <= to) yield return e;
        }
    }
}
