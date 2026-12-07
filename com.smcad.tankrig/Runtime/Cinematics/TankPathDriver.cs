using UnityEngine;

namespace TankRig.Cinematics
{
    /// <summary>
    /// Autopilot: drives a <see cref="TankController"/> along a <see cref="TankPath"/> through its normal controls
    /// (externalInput: throttle and steer), so the physics does the rest exactly as if someone drove. Pure-pursuit steering,
    /// speeds from the path's points, braking ahead of stops, waits and shots at the points that ask for them.
    /// </summary>
    [DefaultExecutionOrder(-50)]   // before the controller reads its input
    [AddComponentMenu("SMC-AD/Tank Rigging/Cinematics/Tank Path Driver")]
    public class TankPathDriver : MonoBehaviour
    {
        public TankController tank;
        public TankPath path;
        [Tooltip("走り出す前に待つ時間（秒）。置いた戦車が落ち着くまで")] public float startDelay = 1f;
        [Tooltip("先読み距離（m）。速度に応じて伸びる")] public float lookAhead = 5f;
        [Tooltip("止まる点の手前で減速するときの減速度（m/s²）")] public float brakeDecel = 2.5f;
        [Tooltip("開始時に道筋の始点へ戦車を置く")] public bool placeAtStart = true;

        public bool Running { get; private set; }
        public bool Finished { get; private set; }
        /// <summary>Distance along the path the tank has got to (m).</summary>
        public float Progress => s;

        float s, startTimer, waitTimer;
        int nextPoint;   // the first control point not yet passed / served
        bool firedHere;

        public void Begin()
        {
            if (!tank) tank = GetComponent<TankController>();
            if (!tank || !path || path.points.Count < 2) { Debug.LogWarning("[TankRig] 道筋の運転: 戦車か道筋（点 2 つ以上）がありません", this); return; }
            path.Bake(true);
            if (placeAtStart)
            {
                Vector3 start = path.OnGround(path.PointAt(0f));
                Vector3 dir = path.TangentAt(0f);
                tank.Teleport(start + Vector3.up * (0.05f - tank.groundOffset), Quaternion.LookRotation(dir).eulerAngles.y);
            }
            tank.useExternalInput = true;
            tank.externalInput = default;
            s = 0f;
            startTimer = startDelay;
            waitTimer = -1f;
            nextPoint = 1;
            firedHere = false;
            Running = true;
            Finished = false;
        }

        public void Stop()
        {
            Running = false;
            if (tank) tank.externalInput = default;
        }

        void Update()
        {
            if (!Running || !tank || !path) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            var input = new TankInputState();
            Vector3 pos = tank.transform.position;
            s = path.Project(pos, s);
            float len = path.Length;
            var pd = path.PointDistances;

            if (startTimer > 0f) { startTimer -= dt; Aim(); tank.externalInput = input; return; }

            // the next point that wants a stop (a wait, or the end)
            float stopAt = len;
            for (int i = nextPoint; i < path.points.Count && i < pd.Count; i++)
                if (path.points[i].wait > 0f || i == path.points.Count - 1) { stopAt = pd[i]; break; }

            // a point being served: shots on the move, waits
            if (nextPoint < path.points.Count && nextPoint < pd.Count)
            {
                var pt = path.points[nextPoint];
                float at = pd[nextPoint];
                if (pt.wait > 0f || nextPoint == path.points.Count - 1)
                {
                    if (s >= at - 0.8f && Mathf.Abs(tank.Speed) < 0.4f)
                    {
                        if (waitTimer < 0f) waitTimer = pt.wait;
                        waitTimer -= dt;
                        if (pt.fire && !firedHere && waitTimer <= pt.wait * 0.5f) { input.fireMain = true; firedHere = true; }
                        if (waitTimer <= 0f)
                        {
                            if (nextPoint == path.points.Count - 1) { Finished = true; Running = false; tank.externalInput = input; return; }
                            NextPoint();
                        }
                        Aim();
                        tank.externalInput = input;   // standing: no throttle = brakes on
                        return;
                    }
                }
                else if (s >= at)
                {
                    if (pt.fire) input.fireMain = true;
                    NextPoint();
                }
            }

            // speed: what the path asks for, but slow enough to stop where it has to
            float v = Mathf.Abs(tank.Speed);
            float want = path.SpeedAt(s);
            float toStop = Mathf.Max(0f, stopAt - s - 0.5f);
            want = Mathf.Min(want, Mathf.Sqrt(2f * brakeDecel * toStop));
            if (toStop <= 0.05f) want = 0f;

            // pure pursuit towards a point ahead on the curve
            float ld = Mathf.Clamp(lookAhead + 0.8f * v, 3f, 30f);
            Vector3 target = path.PointAt(Mathf.Min(s + ld, len + 2f));
            Vector3 local = tank.transform.InverseTransformPoint(target);
            // behind the tank: turn as hard as it can towards it
            float alpha = Mathf.Clamp(Mathf.Atan2(local.x, local.z), -Mathf.PI * 0.5f, Mathf.PI * 0.5f);
            float dist = Mathf.Max(1f, new Vector2(local.x, local.z).magnitude);
            float turnRate = tank.turnRate * Mathf.Lerp(1f, 0.65f, v / Mathf.Max(0.1f, tank.maxForwardSpeed));
            float yawRate = 2f * Mathf.Max(v, 1.5f) * Mathf.Sin(alpha) / dist * Mathf.Rad2Deg;
            input.steer = Mathf.Clamp(yawRate / Mathf.Max(1f, turnRate), -1f, 1f);
            // a sharp turn: slow down until the hull points the right way
            float facing = Mathf.Cos(Mathf.Clamp(alpha, -1.4f, 1.4f));
            want *= Mathf.Clamp01((facing - 0.5f) * 2f + 0.15f);
            input.throttle = want > 0.05f ? Mathf.Clamp(want / Mathf.Max(0.1f, tank.maxForwardSpeed) + 0.08f * (want - tank.Speed) / Mathf.Max(0.1f, tank.maxForwardSpeed), 0.02f, 1f) : 0f;
            Aim();
            tank.externalInput = input;
        }

        void NextPoint()
        {
            nextPoint++;
            waitTimer = -1f;
            firedHere = false;
        }

        void Aim()
        {
            if (path.aimTarget) tank.externalAimPoint = path.aimTarget.position;
            else
            {
                float a = Mathf.Min(s + 20f, path.Length);
                Vector3 dir = path.TangentAt(a);
                tank.externalAimPoint = path.PointAt(a) + dir * path.aimAhead + Vector3.up * 2f;
            }
        }
    }
}
