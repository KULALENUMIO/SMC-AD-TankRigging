// Every round in flight - main-gun shells, autocannon and machine-gun rounds - flown for real: muzzle velocity, drag
// (the speed falls off exponentially with the distance flown, as AmmoType / RoundSpec describe it) and gravity. Each
// frame a round moves on and the stretch it covered is ray-cast, so it lands when its speed says it does. Shallow hits
// may ricochet. The renderer for tracers and shells reads Rounds; the impact goes to the firing tank and to Impact.
//
// The flight is on the CPU on purpose: the hits are Unity physics queries (CPU) anyway, and a few hundred rounds cost
// about 0.1 ms. Drawing them is the GPU's work (the flash pass).
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TankRig
{
    /// <summary>Which weapon a round came from.</summary>
    public enum RoundSource { MainGun, Secondary, MachineGun }

    /// <summary>Where and how a round landed.</summary>
    public struct RoundImpact
    {
        public Vector3 point, normal;
        public Collider collider;
        public Vector3 velocity;       // at the moment of the hit
        public float speed;
        public float angle;            // degrees between the path and the surface (0 = grazing)
        public bool ricochet;          // it bounced off (and flies on)
        public float distance;         // flown so far (m)
        public float time;             // since it was fired (s)
        public RoundSource source;
        public TankController owner;
        public RoundSpec round;        // machine guns and secondary guns
        public Sights.AmmoType ammo;   // the main gun
        public bool tracer;
    }

    /// <summary>A round to fire.</summary>
    public struct RoundLaunch
    {
        public Vector3 position, direction;
        public float speed;            // muzzle velocity (m/s)
        public float dragK;            // per metre (see RoundSpec.DragFromLoss)
        public float maxDistance;      // it is dropped after this (m)
        public RoundSource source;
        public TankController owner;
        public Transform ignore;       // its own tank's colliders
        public int mask;
        public RoundSpec round;
        public Sights.AmmoType ammo;
        public bool tracer;
        public Vector3 inheritVelocity;   // the firing tank's own motion
    }

    /// <summary>A round in flight (read-only for renderers).</summary>
    public struct Round
    {
        public Vector3 position, velocity;
        public Vector3 start;            // where it was fired from
        public Vector3 lastPosition;     // last frame (a renderer can draw the stretch between)
        public float distance, age;
        public bool tracer;
        public int bounces;
        public uint id;
        internal RoundLaunch launch;
        public RoundSource Source => launch.source;
        public RoundSpec Spec => launch.round;
        public Sights.AmmoType Ammo => launch.ammo;
        public TankController Owner => launch.owner;
    }

    [DefaultExecutionOrder(50)]   // after the tanks moved and fired this frame
    [AddComponentMenu("")]
    public class TankBallistics : MonoBehaviour
    {
        public const int MaxRounds = 4096;
        const float Gravity = 9.81f;

        static TankBallistics instance;
        readonly List<Round> rounds = new List<Round>(256);
        uint nextId = 1;

        /// <summary>Every landing (and ricochet) of every round.</summary>
        public static event Action<RoundImpact> Impact;
        /// <summary>A round was fired (renderers can start its streak at the muzzle this frame).</summary>
        public static event Action<Round> Fired;

        public static IReadOnlyList<Round> Rounds => instance ? instance.rounds : (IReadOnlyList<Round>)Array.Empty<Round>();
        public static int Count => instance ? instance.rounds.Count : 0;

        static TankBallistics Instance
        {
            get
            {
                if (instance) return instance;
                var go = new GameObject("Tank Rig Ballistics") { hideFlags = HideFlags.HideAndDontSave };
                instance = go.AddComponent<TankBallistics>();
                return instance;
            }
        }

        void OnDestroy() { if (instance == this) instance = null; }

        // a new scene starts with nothing in the air; leaving play mode (the editor) removes the hidden object
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            instance = null; pending.Clear();
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged -= OnSceneChanged;
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged += OnSceneChanged;
            Application.quitting -= OnQuit;
            Application.quitting += OnQuit;
        }
        static void OnSceneChanged(UnityEngine.SceneManagement.Scene a, UnityEngine.SceneManagement.Scene b) => Clear();
        static void OnQuit() { if (instance) Destroy(instance.gameObject); instance = null; }

        /// <summary>Fire a round. Returns its id (0 when there are too many in the air).</summary>
        public static uint Fire(in RoundLaunch l)
        {
            if (!Application.isPlaying) return 0;
            var b = Instance;
            if (b.rounds.Count >= MaxRounds) return 0;
            var r = new Round
            {
                position = l.position, lastPosition = l.position, start = l.position,
                velocity = l.direction.normalized * Mathf.Max(1f, l.speed) + l.inheritVelocity,
                tracer = l.tracer, id = b.nextId++, launch = l,
            };
            b.rounds.Add(r);
            Fired?.Invoke(r);
            return r.id;
        }

        /// <summary>Removes every round (scene changes, tests).</summary>
        public static void Clear() { if (instance) instance.rounds.Clear(); }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            for (int i = rounds.Count - 1; i >= 0; i--)
            {
                var r = rounds[i];
                if (Step(ref r, dt)) rounds[i] = r;
                else rounds.RemoveAt(i);
            }
            // the impacts are announced after the step (a handler may fire, clear or throw without breaking the list)
            if (pending.Count == 0) return;
            raising.Clear(); raising.AddRange(pending); pending.Clear();
            foreach (var imp in raising)
            {
                try { if (imp.owner) imp.owner.OnRoundImpact(imp); } catch (Exception e) { Debug.LogException(e); }
                try { Impact?.Invoke(imp); } catch (Exception e) { Debug.LogException(e); }
            }
        }
        static readonly List<RoundImpact> pending = new List<RoundImpact>(), raising = new List<RoundImpact>();

        /// <summary>Moves a round on by dt. False when it is gone (landed or out of range).</summary>
        static bool Step(ref Round r, float dt)
        {
            r.lastPosition = r.position;
            // quadratic drag, dv/dt = -k |v| v (the speed falls off as e^-ks over the distance): exact for the speed over
            // the step, then gravity; the position from the mean velocity of the step
            Vector3 v0 = r.velocity;
            float s0 = v0.magnitude;
            float k = r.launch.dragK;
            Vector3 v1 = k > 0f ? v0 / (1f + k * s0 * dt) : v0;
            v1 += Vector3.down * (Gravity * dt);
            Vector3 move = (v0 + v1) * (0.5f * dt);
            float len = move.magnitude;
            if (len > 1e-5f && TankPhysics.Raycast(r.position, move / len, len, r.launch.mask, r.launch.ignore, out var hit))
            {
                float f = hit.distance / len;
                Vector3 vHit = Vector3.Lerp(v0, v1, f);
                r.age += dt * f;
                r.distance += hit.distance;
                r.position = hit.point;
                float speed = vHit.magnitude;
                float angle = 90f - Vector3.Angle(-vHit, hit.normal);   // 0 = grazing, 90 = straight in
                bool bounce = r.bounces < 2 && Ricochets(r, angle, hit.collider);
                var imp = new RoundImpact
                {
                    point = hit.point, normal = hit.normal, collider = hit.collider, velocity = vHit, speed = speed, angle = angle,
                    ricochet = bounce, distance = r.distance, time = r.age, source = r.launch.source, owner = r.launch.owner,
                    round = r.launch.round, ammo = r.launch.ammo, tracer = r.tracer,
                };
                pending.Add(imp);
                if (!bounce) return false;
                // off it goes: slower, up off the surface and a little to the side, never back into it
                Vector3 refl = Vector3.Reflect(vHit, hit.normal).normalized;
                Vector3 side = Vector3.Cross(hit.normal, refl);
                refl = Quaternion.AngleAxis(UnityEngine.Random.Range(-18f, 18f), hit.normal) * refl;
                refl = Quaternion.AngleAxis(-UnityEngine.Random.Range(2f, 14f), side.sqrMagnitude > 1e-6f ? side.normalized : Vector3.right) * refl;
                if (Vector3.Dot(refl, hit.normal) < 0.05f) refl = (refl + hit.normal * 0.1f).normalized;
                r.velocity = refl * speed * UnityEngine.Random.Range(0.35f, 0.6f);
                r.position = hit.point + hit.normal * 0.02f;
                r.bounces++;
                return true;
            }
            r.position += move;
            r.velocity = v1;
            r.distance += len;
            r.age += dt;
            return r.distance < r.launch.maxDistance && r.age < 30f && r.velocity.sqrMagnitude > 25f;
        }

        static bool Ricochets(in Round r, float angle, Collider c)
        {
            float chance, maxAngle;
            // explosive rounds go off where they strike (impact fuzes): they never skip on
            if (r.launch.round != null && r.launch.round.kind == ProjectileKind.HighExplosive) return false;
            if (r.launch.ammo != null && r.launch.ammo.ExplosiveKg > 0f) return false;
            if (r.launch.round != null) { chance = r.launch.round.ricochetChance; maxAngle = r.launch.round.ricochetAngle; }
            else { chance = 0.15f; maxAngle = 8f; }   // main-gun shells: only the shallowest skip off
            if (chance <= 0f || maxAngle <= 0f || angle >= maxAngle) return false;
            if (c is TerrainCollider) chance *= 0.6f;   // soil takes most rounds in
            return UnityEngine.Random.value < chance * (1f - angle / maxAngle);
        }
    }
}
