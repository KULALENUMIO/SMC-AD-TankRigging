// A live explosion volume: the burst solver (GroundBurstSim) run in real time on its own grid and drawn by the main
// gun's raymarcher (BlastRaymarch via MuzzleBlastPass), so a vehicle blowing up is one body of gas from the first
// frame on - an instant flash inside its own smoke (the hot products glow, the soot round them hides most of it),
// the smoke rolling and folding as a fluid (no round puffs), and the fires that burn on afterwards feeding the same
// gas, so the burst's cloud and the column above the wreck have no seam (VFX_Research/EXPLOSION_TYPE_A.md, type A:
// the flash is a moment, the smoke is the body).
//
// Built for an RTX 3080 used fully: 0.25 m cells, 128 x 160 x 128 (32 x 40 x 32 m, 2.6 M cells), ~7 ms a frame for
// the solver + light fields, the raymarch at half resolution with temporal reuse. At most MaxLive at once (the oldest
// is taken over).
using System.Collections.Generic;
using UnityEngine;

namespace TankRig.FX
{
    [AddComponentMenu("")]
    public class BurstVolume : MonoBehaviour, IBlastVolume
    {
        [Header("Grid")]
        public float cell = 0.25f;
        public Vector3Int res = new Vector3Int(128, 160, 128);
        public int jacobi = 24;
        public float cfl = 6f, maxDt = 1f / 60f;
        [Header("Look (BlastRaymarch)")]
        [Tooltip("extinction of the smoke per unit density (1/m)")] public float sigma = 2.4f;
        public float gamma = 1f;
        [Tooltip("extinction of the dust (1/m per unit)")] public float dustSigma = 1.4f;
        [Tooltip("the glowing gas: extinction, radiance at full heat (nits), heat range, emission power")]
        public float flameSigma = 4f, flameRadiance = 1.6e6f, heatRange = 3.2f, emitPow = 2f;
        public float erosion = 0.6f, detailAmp = 0.3f, fireScatter = 0.8f, fireLightBlur = 1.5f;
        public float marchTau = 0.05f, marchMaxStep = 4f;
        [Header("Feeding fires")]
        [Tooltip("density a fire feeds into its column (at smoke 1; scaled by its rise speed over its radius)")] public float plumeDensity = 0.15f;
        [Header("Burst")]
        [Tooltip("radiative cooling of the glowing products (1/s per kg^-1/3): high = the flash is a moment")] public float coolHot = 30f;
        [Tooltip("1/s: cooling of warm gas (low: the column keeps its lift and rises out of the grid)")] public float plumeCool = 0.25f;
        [Tooltip("albedo of the burst's soot (TNT: dark grey) and the dust's brightness")] public float sootAlbedo = 0.07f, dustAlbedo = 0.7f;
        [Tooltip("the soot fraction thins as the smoke mixes with air (fast once the advection conserves the gas): all this volume's gas is the burst's products, so a high gain keeps it dark")] public float sootGain = 10f;
        [Tooltip("a vehicle's magazine: the products come from this many charges going off within cookOffTime (lumpy, not one round dome)")]
        public int cookOffCharges = 6;
        public float cookOffTime = 0.06f;
        [Tooltip("m/s^2: the gas of a charge in the turret ring is pushed up and out (the hull holds it in at the sides)")] public float ringJet = 2500f;
        [Header("Life")]
        [Tooltip("s: the volume runs this long, then thins out over fadeTime (fed fires go back to their own smoke). The burst is the volume's; a long-burning column is better left to the fires' own smoke: over tens of seconds the solver's gas slowly swells")] public float life = 5f;
        public float fadeTime = 5f;
        [Tooltip("s: after this the advection conserves the gas (Selle). The burst keeps its sharp billows; the cloud then drifts and thins instead of swelling out to the grid's sides (a packed box before it faded)")] public float conserveAfter = 1.5f;
        [Tooltip("while it fades the thin fringes go first (erosion x this at the end), not the whole cloud evenly")] public float fadeErosion = 3f;
        [Header("Wind")]
        [Tooltip("the wind follows the scene's every frame (FxWind: gusts); off = the wind given at Spawn")] public bool sceneWind = true;
        [Tooltip("1/s: clear air in the grid goes with the wind this fast (the burst's gas only by the solver's drag)")] public float airDrag = 1.5f;

        public GroundBurstSim Sim { get; private set; }
        public float Age { get; private set; }
        public bool Active { get; private set; }
        public int Seed { get; private set; }

        public MaterialPropertyBlock Props => props ??= new MaterialPropertyBlock();
        MaterialPropertyBlock props;
        public Vector3 AnchorPos => Sim != null ? Sim.origin + Sim.BurstPos : transform.position;
        public bool Drawable => Active && Sim != null && Sim.Ready;

        readonly List<FireSource> feeds = new List<FireSource>();
        readonly List<BurstPlume> plumes = new List<BurstPlume>();
        static ComputeShader occCs;

        // ------------------------------------------------------------------ the pool

        public const int MaxLive = 2;
        static readonly List<BurstVolume> pool = new List<BurstVolume>();
        public static IReadOnlyList<BurstVolume> Pool => pool;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { pool.Clear(); }

        static BurstVolume Take()
        {
            pool.RemoveAll(v => !v);
            foreach (var v in pool) if (!v.Active) return v;
            if (pool.Count < MaxLive)
            {
                var go = new GameObject("Tank Rig Burst Volume") { hideFlags = HideFlags.DontSave };
                var v = go.AddComponent<BurstVolume>();
                pool.Add(v);
                return v;
            }
            BurstVolume oldest = pool[0];
            foreach (var v in pool) if (v.Age > oldest.Age) oldest = v;
            oldest.Stop();
            return oldest;
        }

        /// <summary>Allocate a volume and run every kernel once (first-use costs out of the way before the first burst).</summary>
        public static void Prewarm()
        {
            pool.RemoveAll(v => !v);
            if (pool.Count > 0) return;
            var v = Take();
            v.Begin(Vector3.zero, -1000f, 1f, 1, Vector3.zero);
            v.Step(1f / 60f);
            v.Stop();
        }

        /// <summary>A burst of 'chargeKg' (TNT equivalent) at a world position 'ground' metres... the grid's floor is the
        /// ground height 'groundY' under it; wind (world, m/s) drifts the column and shifts the grid downwind.</summary>
        public static BurstVolume Spawn(Vector3 at, float groundY, float chargeKg, int seed, Vector3 wind)
        {
            var v = Take();
            v.Begin(at, groundY, chargeKg, seed, wind);
            return v;
        }

        /// <summary>(Spawn uses it; public for tests.)</summary>
        public void Begin(Vector3 at, float groundY, float chargeKg, int seed, Vector3 wind)
        {
            Sim ??= new GroundBurstSim();
            var p = Sim.p;
            p.cell = cell; p.res = res; p.jacobi = jacobi; p.cfl = cfl; p.maxDt = maxDt;
            p.chargeKg = chargeKg;
            float a = Mathf.Pow(Mathf.Max(chargeKg, 1e-3f), 1f / 3f);
            p.burstHeight = Mathf.Max(0f, at.y - groundY);
            bool high = p.burstHeight > 0.8f * a;
            p.ejecta = !high;
            // the column needs room downwind: the charge upwind of the grid's middle
            Vector3 wf = new Vector3(wind.x, 0f, wind.z);
            float half = Mathf.Min(res.x, res.z) * cell * 0.5f;
            Vector3 off = -wf.normalized * Mathf.Min(wf.magnitude * 3f, half * 0.4f);
            p.burstOffset = new Vector2(off.x, off.z);
            p.wind = wind;
            p.airDrag = airDrag; p.windAlpha = 0.15f;
            // a burst above the ground (a vehicle): fragments instead of clods of soil (fewer, flatter), its skirt of
            // dust kept inside the grid
            p.clods = high ? 28 : 70;
            p.clodElevMin = high ? 10f : 30f;
            p.clodAmount = high ? 18f : 32f;
            p.surgeRadius = Mathf.Min(9f, (half - Mathf.Abs(off.magnitude) - 2f) / a);
            p.soot = 0.85f;
            p.coolHot = coolHot;
            p.coolHotFrom = 0.45f;
            p.cool = plumeCool;   // what is left warm keeps rising (the thermal, the fires' column) instead of stalling and spreading
            p.sponge = 6f;
            // (no warm start / pressure cascade: better projected, the burst's cloud comes out thin and small - the cold, few-
            // iteration solve lets it billow out as the films liked; over a few seconds its swelling does no harm)
            p.warmStart = false;
            p.groundSeal = true;
            p.pressureCascade = false;
            // a magazine cooking off: a main charge in the ring, the rest round it going off one after another, each pushed
            // its own way (up out of the ring, out low over the hull)
            p.charges.Clear();
            if (high && cookOffCharges > 1)
            {
                var rnd = new System.Random(seed * 31 + 7);
                float Rn() => (float)rnd.NextDouble();
                p.charges.Add(new BurstCharge { offset = Vector3.zero, delay = 0f, share = 0.35f, jet = Vector3.up * ringJet });
                for (int i = 1; i < cookOffCharges; i++)
                {
                    float az = Rn() * Mathf.PI * 2f;
                    Vector3 h = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az));
                    Vector3 co = h * (0.4f + 0.9f * Rn()) * a + Vector3.up * (Rn() * 1.2f - 0.2f) * a;
                    Vector3 dir = (h * (0.3f + 0.9f * Rn()) + Vector3.up * (0.6f + 0.8f * Rn())).normalized;
                    p.charges.Add(new BurstCharge { offset = co, delay = cookOffTime * Mathf.Pow(Rn(), 0.7f), share = 0.65f / (cookOffCharges - 1) * (0.5f + Rn()), jet = dir * ringJet * (0.4f + 0.8f * Rn()) });
                }
            }
            Sim.origin = new Vector3(at.x - off.x, groundY, at.z - off.z);
            Sim.Fire(seed);
            feeds.Clear(); plumes.Clear();
            Sim.SetPlumes(plumes);
            Seed = seed;
            Age = 0f;
            Active = true;
            TankFx.EnsureBlastPasses();
            if (!BlastVolumes.Live.Contains(this)) BlastVolumes.Live.Add(this);
            Push();
        }

        /// <summary>This fire's smoke goes into the volume (its own puffs stop) while it is inside the grid.</summary>
        public void Feed(FireSource s)
        {
            if (s == null || feeds.Contains(s)) return;
            feeds.Add(s);
            s.fedVolume = this;
        }

        void Release(FireSource s) { if (s != null && s.fedVolume == this) s.fedVolume = null; }

        public void Stop()
        {
            foreach (var s in feeds) Release(s);
            feeds.Clear();
            Active = false;
            BlastVolumes.Live.Remove(this);
        }

        void OnDisable() => Stop();
        void OnDestroy() { Stop(); Sim?.Release(); Sim = null; }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            if (!Active || Sim == null) return;
            float dt = Mathf.Min(Time.deltaTime, 1f / 20f);
            if (dt <= 0f) return;
            Step(dt);
        }

        /// <summary>One frame (Update calls it; public for tests).</summary>
        public void Step(float dt)
        {
            Age += dt;
            if (Age > life + fadeTime) { Stop(); return; }
            GatherPlumes();
            Sim.p.mcRevert = Age > conserveAfter;
            if (sceneWind) Sim.p.wind = FxWind.At(AnchorPos);
            Sim.Advance(dt);
            if (!occCs) occCs = Resources.Load<ComputeShader>("TankRigFX/MuzzleOcc");
            Sim.PrepareRender(FxScene.DirOf(FxScene.Sun), sigma, gamma, dustSigma, heatRange, flameRadiance, emitPow, fireLightBlur, occCs);
            Push();
        }

        void GatherPlumes()
        {
            plumes.Clear();
            bool feeding = Age < life;
            var p = Sim.p;
            Vector3 size = Sim.Size, min = Sim.origin + Sim.Min;
            float margin = 4f;
            float smokeAmount = FireFX.Instance ? FireFX.Instance.smokeAmount : 1f;
            float t = Time.time;
            for (int i = feeds.Count - 1; i >= 0; i--)
            {
                var s = feeds[i];
                Vector3 P = s.Position;
                Vector3 g = P - min;
                bool inside = g.x > margin && g.z > margin && g.x < size.x - margin && g.z < size.z - margin && g.y < size.y * 0.5f;
                if (s.dead || !feeding || !inside) { Release(s); feeds.RemoveAt(i); continue; }
                if (plumes.Count >= GroundBurstSim.MaxPlumes) continue;
                float fire = Mathf.Clamp01(s.fire), smoke = Mathf.Clamp01(s.smoke) * smokeAmount;
                if (smoke < 0.01f) continue;
                Vector3 up = s.kind == FireKind.Jet ? s.axis : Vector3.up;
                float speed = 1.2f + 3.2f * fire;
                float radius = Mathf.Max(s.smokeSize * 0.8f, s.rect.sqrMagnitude > 0f ? Mathf.Min(s.rect.x, s.rect.y) : s.radius, 2.5f * p.cell);
                // the fire breathes: its smoke comes in pulses (billows up the column, not an even tube)
                float pulse = 0.55f + 0.9f * Mathf.PerlinNoise(s.seed, t * 0.7f);
                plumes.Add(new BurstPlume
                {
                    pos = P + up * s.height * Mathf.Max(fire, 0.15f) * 0.6f,
                    radius = radius,
                    rate = plumeDensity * smoke * pulse * speed / radius,
                    temp = 0.35f + 0.25f * fire,
                    soot = s.soot,
                    speed = speed,
                });
            }
            Sim.SetPlumes(plumes);
        }

        void Push()
        {
            if (Sim == null || !Sim.Ready) return;
            var P = Props;
            var w2u = Sim.WorldToUvw;
            var r = Sim.p.res; float c = Sim.p.cell;
            P.SetMatrix("_MB_WorldToUVW", w2u);
            P.SetTexture("_MB_S", Sim.S);
            if (Sim.Rest) P.SetTexture("_MB_R", Sim.Rest);
            if (Sim.RayLight) { P.SetTexture("_MB_L", Sim.RayLight); P.SetTexture("_MB_LD", Sim.RayLight); }
            if (Sim.FireLight) P.SetTexture("_MB_FL", Sim.FireLight);
            P.SetVector("_MB_Look3", new Vector4(fireScatter, detailAmp, emitPow, sootAlbedo));
            P.SetVector("_MB_Res", new Vector4(r.x, r.y, r.z, c));
            bool occ = Sim.OccS && Sim.OccD;
            P.SetFloat("_MB_UseOcc", occ ? 1f : 0f);
            if (occ) { P.SetTexture("_MB_OA", Sim.OccS); P.SetTexture("_MB_OD", Sim.OccD); }
            P.SetVector("_MB_March", new Vector4(marchTau, Mathf.Max(1f, marchMaxStep), 0f, 0f));
            P.SetVector("_MB_Res2", new Vector4(0f, 0f, 0f, 1f));
            P.SetVector("_MB_ResB", Vector4.one);
            P.SetMatrix("_MB_WorldToUVW4", w2u);
            P.SetTexture("_MB_D", Sim.D);
            P.SetVector("_MB_ResD", new Vector4(r.x, r.y, r.z, c));
            P.SetVector("_MB_DustLook", new Vector4(1f, dustSigma, dustAlbedo, sootGain));
            var sun = FxScene.Sun;
            P.SetVector("_MB_SunDir", FxScene.DirOf(sun));
            P.SetVector("_MB_SunLux", FxScene.LuxOf(sun));
            P.SetVector("_MB_Ambient", FireFX.Instance ? FireFX.Instance.Ambient : new Color(0.55f, 0.65f, 0.85f) * 6000f);
            P.SetVector("_MB_Look", new Vector4(sigma, gamma, flameSigma, flameRadiance));
            float fk = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(life, life + fadeTime, Age));
            float fade = 1f - fk * fk;   // (late: the erosion eats the fringes first)
            P.SetVector("_MB_Look2", new Vector4(erosion * Mathf.Lerp(1f, fadeErosion, fk), Active ? 1f : 0f, heatRange, fade));
        }
    }
}
