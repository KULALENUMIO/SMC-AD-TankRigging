using System;
using System.Collections.Generic;
using UnityEngine;

namespace TankRig.Cinematics
{
    /// <summary>
    /// A route for a tank to drive (道筋): points on the ground joined by a smooth curve (centripetal Catmull-Rom), each with
    /// the speed to have there, an optional stop (seconds) and an optional main-gun shot. <see cref="TankPathDriver"/>
    /// steers the tank along it with its normal controls, so the physics (suspension, sway, skid) stays real; the
    /// <see cref="TankTakeRecorder"/> records the result as a take. Edit the points with the Scene view handles.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("SMC-AD/Tank Rigging/Cinematics/Tank Path")]
    public class TankPath : MonoBehaviour
    {
        [Serializable]
        public class Point
        {
            [Tooltip("位置（この道筋のローカル）")] public Vector3 position;
            [Tooltip("ここでの速度（km/h）")] [Min(0f)] public float speedKmh = 20f;
            [Tooltip("ここで止まって待つ時間（秒）。0 = 止まらない")] [Min(0f)] public float wait;
            [Tooltip("ここで主砲を撃つ（止まるなら待ち時間の半ばで）")] public bool fire;
        }

        public List<Point> points = new List<Point>();
        [Tooltip("砲塔が狙う目標（なければ進む方向の先）")] public Transform aimTarget;
        [Tooltip("目標がないとき、進行方向の何 m 先を狙うか")] public float aimAhead = 150f;
        [Tooltip("曲線を地面に沿わせて表示する")] public bool snapToGround = true;
        public LayerMask groundMask = ~0;

        readonly List<Vector3> curve = new List<Vector3>();
        readonly List<float> dist = new List<float>();
        readonly List<float> curveSpeed = new List<float>();
        readonly List<float> pointDist = new List<float>();
        int bakedHash;

        const int Steps = 24;

        /// <summary>Length of the curve (m, on the ground plane).</summary>
        public float Length { get { Bake(); return dist.Count > 0 ? dist[dist.Count - 1] : 0f; } }
        /// <summary>Distance along the curve of each control point (m).</summary>
        public IReadOnlyList<float> PointDistances { get { Bake(); return pointDist; } }
        public IReadOnlyList<Vector3> Curve { get { Bake(); return curve; } }

        public Vector3 WorldPoint(int i) => transform.TransformPoint(points[i].position);

        int Hash()
        {
            unchecked
            {
                int h = transform.localToWorldMatrix.GetHashCode() * 31 + points.Count;
                foreach (var p in points) h = h * 31 + p.position.GetHashCode() * 7 + p.speedKmh.GetHashCode();
                return h;
            }
        }

        /// <summary>Rebuilds the sampled curve if a point or the transform changed.</summary>
        public void Bake(bool force = false)
        {
            int h = Hash();
            if (!force && h == bakedHash && curve.Count > 0) return;
            bakedHash = h;
            curve.Clear(); dist.Clear(); curveSpeed.Clear(); pointDist.Clear();
            int n = points.Count;
            if (n == 0) return;
            var w = new Vector3[n];
            for (int i = 0; i < n; i++) w[i] = WorldPoint(i);
            if (n == 1)
            {
                curve.Add(w[0]); dist.Add(0f); curveSpeed.Add(points[0].speedKmh / 3.6f); pointDist.Add(0f);
                return;
            }
            float total = 0f;
            for (int seg = 0; seg < n - 1; seg++)
            {
                Vector3 p0 = seg > 0 ? w[seg - 1] : 2f * w[0] - w[1];
                Vector3 p1 = w[seg], p2 = w[seg + 1];
                Vector3 p3 = seg + 2 < n ? w[seg + 2] : 2f * w[n - 1] - w[n - 2];
                for (int k = seg == 0 ? 0 : 1; k <= Steps; k++)
                {
                    float t = k / (float)Steps;
                    Vector3 q = CatmullRom(p0, p1, p2, p3, t);
                    if (curve.Count > 0) total += Flat(q - curve[curve.Count - 1]).magnitude;
                    curve.Add(q);
                    dist.Add(total);
                    curveSpeed.Add(Mathf.Lerp(points[seg].speedKmh, points[seg + 1].speedKmh, t) / 3.6f);
                    if (k == 0) pointDist.Add(total);
                    if (k == Steps) pointDist.Add(total);
                }
            }
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        /// <summary>Centripetal Catmull-Rom (no loops or cusps where points bunch up).</summary>
        static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t0 = 0f;
            float t1 = t0 + Mathf.Pow(Mathf.Max(1e-4f, Vector3.Distance(p0, p1)), 0.5f);
            float t2 = t1 + Mathf.Pow(Mathf.Max(1e-4f, Vector3.Distance(p1, p2)), 0.5f);
            float t3 = t2 + Mathf.Pow(Mathf.Max(1e-4f, Vector3.Distance(p2, p3)), 0.5f);
            float u = Mathf.Lerp(t1, t2, t);
            Vector3 a1 = (t1 - u) / (t1 - t0) * p0 + (u - t0) / (t1 - t0) * p1;
            Vector3 a2 = (t2 - u) / (t2 - t1) * p1 + (u - t1) / (t2 - t1) * p2;
            Vector3 a3 = (t3 - u) / (t3 - t2) * p2 + (u - t2) / (t3 - t2) * p3;
            Vector3 b1 = (t2 - u) / (t2 - t0) * a1 + (u - t0) / (t2 - t0) * a2;
            Vector3 b2 = (t3 - u) / (t3 - t1) * a2 + (u - t1) / (t3 - t1) * a3;
            return (t2 - u) / (t2 - t1) * b1 + (u - t1) / (t2 - t1) * b2;
        }

        int Segment(float s)
        {
            int lo = 0, hi = dist.Count - 1;
            if (s <= 0f) return 0;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (dist[mid] <= s) lo = mid; else hi = mid - 1;
            }
            return Mathf.Min(lo, dist.Count - 2);
        }

        /// <summary>Point on the curve <paramref name="s"/> m from the start (clamped; extended straight past the end).</summary>
        public Vector3 PointAt(float s)
        {
            Bake();
            if (curve.Count == 0) return transform.position;
            if (curve.Count == 1) return curve[0];
            float len = dist[dist.Count - 1];
            if (s > len)
            {
                Vector3 dir = Flat(curve[curve.Count - 1] - curve[curve.Count - 2]).normalized;
                return curve[curve.Count - 1] + dir * (s - len);
            }
            int i = Segment(s);
            float d = dist[i + 1] - dist[i];
            return Vector3.Lerp(curve[i], curve[i + 1], d > 1e-6f ? (s - dist[i]) / d : 0f);
        }

        /// <summary>Direction of the curve (on the ground plane) at <paramref name="s"/>.</summary>
        public Vector3 TangentAt(float s)
        {
            Bake();
            if (curve.Count < 2) return transform.forward;
            int i = Segment(Mathf.Clamp(s, 0f, Length));
            Vector3 t = Flat(curve[i + 1] - curve[i]);
            return t.sqrMagnitude > 1e-8f ? t.normalized : transform.forward;
        }

        /// <summary>Wanted speed (m/s) at <paramref name="s"/>, before braking for what comes next.</summary>
        public float SpeedAt(float s)
        {
            Bake();
            if (curveSpeed.Count == 0) return 0f;
            if (s >= Length) return curveSpeed[curveSpeed.Count - 1];
            int i = Segment(s);
            float d = dist[i + 1] - dist[i];
            return Mathf.Lerp(curveSpeed[i], curveSpeed[i + 1], d > 1e-6f ? (s - dist[i]) / d : 0f);
        }

        /// <summary>Closest distance along the curve to <paramref name="p"/> (ground plane), searched near <paramref name="hint"/>.</summary>
        public float Project(Vector3 p, float hint, float window = 25f)
        {
            Bake();
            if (curve.Count < 2) return 0f;
            float best = hint, bestD = float.MaxValue;
            int i0 = Segment(Mathf.Max(0f, hint - window)), i1 = Segment(hint + window) + 1;
            for (int i = i0; i < i1 && i + 1 < curve.Count; i++)
            {
                Vector3 a = Flat(curve[i]), b = Flat(curve[i + 1]), q = Flat(p);
                Vector3 ab = b - a;
                float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector3.Dot(q - a, ab) / ab.sqrMagnitude) : 0f;
                float d = (a + ab * t - q).sqrMagnitude;
                if (d < bestD) { bestD = d; best = Mathf.Lerp(dist[i], dist[i + 1], t); }
            }
            return best;
        }

        /// <summary>Ground height under a world point (for drawing and for placing the tank), or the point's own height.</summary>
        public Vector3 OnGround(Vector3 p)
        {
            if (Physics.Raycast(p + Vector3.up * 200f, Vector3.down, out var hit, 400f, groundMask, QueryTriggerInteraction.Ignore)) return hit.point;
            return p;
        }

        /// <summary>Adds a point <paramref name="ahead"/> m past the last one (or at the path's origin).</summary>
        public void AddPoint(float ahead = 15f)
        {
            var p = new Point();
            if (points.Count == 0) p.position = Vector3.zero;
            else
            {
                var last = points[points.Count - 1];
                Vector3 dir = points.Count > 1 ? (last.position - points[points.Count - 2].position) : Vector3.forward;
                dir.y = 0f;
                if (dir.sqrMagnitude < 1e-6f) dir = Vector3.forward;
                p.position = last.position + dir.normalized * ahead;
                p.speedKmh = last.speedKmh;
                var w = OnGround(transform.TransformPoint(p.position));
                p.position = transform.InverseTransformPoint(w);
            }
            points.Add(p);
            Bake(true);
        }

        void OnValidate() => bakedHash = 0;

        void OnDrawGizmos()
        {
            Bake();
            if (curve.Count < 2) return;
            for (int i = 0; i + 1 < curve.Count; i++)
            {
                float v = curveSpeed[i] * 3.6f;
                Gizmos.color = Color.Lerp(new Color(0.3f, 0.8f, 1f), new Color(1f, 0.45f, 0.2f), Mathf.InverseLerp(5f, 50f, v));
                Vector3 a = curve[i], b = curve[i + 1];
                if (snapToGround) { a = OnGround(a); b = OnGround(b); }
                Gizmos.DrawLine(a + Vector3.up * 0.15f, b + Vector3.up * 0.15f);
            }
        }
    }
}
