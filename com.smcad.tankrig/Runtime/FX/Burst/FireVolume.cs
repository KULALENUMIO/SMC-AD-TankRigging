// A burning vehicle's flames as a fluid: the burst solver (GroundBurstSim) without a burst, run live on a fine grid laid
// along the vehicle, fed by the wreck's fire sources (FireFX) and drawn by the main gun's raymarcher (BlastRaymarch via
// MuzzleBlastPass) like the explosion's volume. Each source blows hot gas in from its area (an engine grille, the deck)
// or its mouth (a hatch, the open turret ring) in pockets that come and go; the gas rises, swirls and cools, so the
// flames are tongues of glowing gas licking up and tearing off - not stacks of flame sprites - with the first of the
// black smoke rolling out of their tips. The smoke stays warm and keeps rising (it only cools fast while it glows); the
// column above is particles (FireFX puffs: over minutes the solver's gas would swell, VFX_Research/EXPLOSION_TYPE_A.md
// 6.4) that go on from where the volume's smoke leaves the grid - measured on the GPU (GroundBurstSim.Exits) - with
// its speed, at the rate it leaves, fading in as the volume fades out: one stream, not two.
//
// Built for an RTX 3080: 0.1 m cells over the hull and its flames (~1.3 M cells for a 7 m tank, ~3 ms a frame). At most
// MaxLive at once (the oldest is taken over: its fires go back to their flame particles).
using System.Collections.Generic;
using UnityEngine;

namespace TankRig.FX
{
    [AddComponentMenu("")]
    public class FireVolume : MonoBehaviour, IBlastVolume
    {
        [Header("Grid")]
        public float cell = 0.1f;
        [Tooltip("m round the hull's footprint (the flames lean with the wind, the smoke drifts)")] public float margin = 2.6f;
        [Tooltip("m: the grid's height is the tallest flame's top plus this (the first of the smoke)")] public float headroom = 3f;
        public int jacobi = 30;
        public float cfl = 4f, maxDt = 1f / 60f;
        [Header("Flames")]
        [Tooltip("1/s: once its fuel is burnt the gas cools this much faster while it glows (high: the flames end sharply)")] public float flameCool = 3f;
        [Tooltip("1/s: the smoke's cooling once it no longer glows (low: it stays warm and keeps rising, as a fire's column does)")] public float smokeCool = 0.05f;
        [Tooltip("the heat of burning gas (0.7 starts to glow; heatRange above that is white-yellow)")] public float burnTemp = 3.6f;
        [Tooltip("smoke given off per second of burning")] public float burnSmoke = 1f;
        [Tooltip("the burning gas's mean rise speed over its leaving speed (buoyancy speeds it up): sets the fuel for a flame height - flames over an area / jets")] public float riseGain = 1.2f;
        public float jetRiseGain = 0.7f;
        [Range(0f, 1f)] public float flicker = 0.85f;
        [Range(0f, 1f)] public float jetFlicker = 0.5f;
        public float buoyancy = 3.2f, vorticity = 2.5f, turbulence = 10f, turbSize = 0.7f, drag = 0.15f;
        [Tooltip("density of smoke a flame's bed gives off (at smoke 1; burning adds burnSmoke)")] public float smokeDensity = 0.4f;
        [Header("Look (BlastRaymarch)")]
        public float sigma = 2.4f, gamma = 1f;
        [Header("Wind")]
        [Tooltip("the wind follows the scene's every frame (FxWind: gusts); off = the wind given at Spawn")] public bool sceneWind = true;
        [Tooltip("1/s: clear air in the grid goes with the wind this fast (the flames lean because the air flows round them)")] public float airDrag = 3f;
        [Tooltip("s: the grid reaches this far downwind at the wind's speed (+ gusts): the flames lean and the smoke goes that way")] public float downwind = 2.4f;
        [Tooltip("the glowing gas: extinction, radiance at full heat (nits), heat range, emission power")]
        public float flameSigma = 2.5f, flameRadiance = 2.6e5f, heatRange = 2.4f, emitPow = 1.6f;
        public float erosion = 0.5f, detailAmp = 0.12f, fireScatter = 1f, fireLightBlur = 0.8f;
        public float marchTau = 0.05f, marchMaxStep = 4f;
        [Tooltip("albedo of the fuel soot and how strongly the soot share darkens the smoke (the share is carried as an amount, so it stays true as the gas mixes: about the column puffs' black at the same share)")] public float sootAlbedo = 0.05f, sootGain = 1.3f;
        [Tooltip("a jet's source over its mouth (the flame widens into a cone at once)")] public float jetWidth = 1.8f;
        [Header("Smoke column")]
        [Tooltip("the fires' smoke column (FireFX puffs) goes on from where this volume's smoke leaves the grid, at its speed")] public bool handOff = true;
        [Tooltip("s between readings of where the smoke leaves (GPU, read back without stalling)")] public float exitEvery = 0.1f;
        [Tooltip("s: a column puff fades in over this (the volume fades out over the same stretch)")] public float handFadeIn = 0.6f;
        [Tooltip("m: how far the volume's fade at the grid's faces swings in and out with noise riding on the gas (0: a straight fade - the face of the box shows as a wall of smoke where the wind takes it out)")] public float edgeRag = 2.8f;
        [Tooltip("m: the band along the grid's sides and top where the smoke is taken out of the volume - gradually, deeper in it the faster - and the column's puffs are born where it goes (a wide band: the one turns into the other over metres, not along a line)")] public float handBand = 4f;

        public GroundBurstSim Sim { get; private set; }
        public float Age { get; private set; }
        public bool Active { get; private set; }
        public Transform Anchor { get; private set; }

        public MaterialPropertyBlock Props => props ??= new MaterialPropertyBlock();
        MaterialPropertyBlock props;
        public Vector3 AnchorPos => Sim != null ? Sim.origin + Sim.rotation * new Vector3(0f, Sim.Size.y * 0.3f, 0f) : transform.position;
        public bool Drawable => Active && Sim != null && Sim.Ready;

        readonly List<FireSource> feeds = new List<FireSource>();
        readonly List<BurstPlume> plumes = new List<BurstPlume>();
        /// <summary>This frame's sources in the solver (tests).</summary>
        public IReadOnlyList<BurstPlume> Plumes => plumes;
        float idle;
        static ComputeShader occCs;
        float exitClock, exitSeen = -1f, exitPeak, exitAge;
        float[] exitCum = new float[0];
        readonly List<GroundBurstSim.Exit> exits = new List<GroundBurstSim.Exit>();
        /// <summary>Where the smoke was leaving at the last reading (tests).</summary>
        public IReadOnlyList<GroundBurstSim.Exit> Exits => exits;

        /// <summary>The column's puffs come out where this volume's smoke leaves (FireFX asks HandOffPoint for each).</summary>
        public bool HandsOff => handOff && Active && GroundBurstSim.ExitsSupported;
        /// <summary>How much of the fires' smoke is leaving the grid now (0..1: nothing yet .. as much as lately at most).</summary>
        public float HandOffLevel { get; private set; }

        // ------------------------------------------------------------------ the pool

        public const int MaxLive = 2;
        static readonly List<FireVolume> pool = new List<FireVolume>();
        public static IReadOnlyList<FireVolume> Pool => pool;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { pool.Clear(); }

        static FireVolume Take()
        {
            pool.RemoveAll(v => !v);
            foreach (var v in pool) if (!v.Active) return v;
            if (pool.Count < MaxLive)
            {
                var go = new GameObject("Tank Rig Fire Volume") { hideFlags = HideFlags.DontSave };
                var v = go.AddComponent<FireVolume>();
                pool.Add(v);
                return v;
            }
            FireVolume oldest = pool[0];
            foreach (var v in pool) if (v.Age > oldest.Age) oldest = v;
            oldest.Stop();
            return oldest;
        }

        /// <summary>A grid over a vehicle: 'centre' (the anchor's space) on the ground under the hull's middle, 'footprint'
        /// its width (x) and length (z) in metres, 'top' how high (m above the ground) the tallest flame reaches.</summary>
        public static FireVolume Spawn(Transform anchor, Vector3 centre, Vector2 footprint, float top, Vector3 wind)
        {
            var v = Take();
            v.Begin(anchor, centre, footprint, top, wind);
            return v;
        }

        public void Begin(Transform anchor, Vector3 centre, Vector2 footprint, float top, Vector3 wind)
        {
            Sim ??= new GroundBurstSim();
            var p = Sim.p;
            Vector3 up = Vector3.up;
            Vector3 fwd = anchor ? Vector3.ProjectOnPlane(anchor.forward, up) : Vector3.forward;
            var rot = Quaternion.LookRotation(fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward, up);
            // (room for the hand-off band round the flames: it starts where the sponge is wider than the old 1.5 m)
            float band = handOff ? Mathf.Max(0f, handBand - 1.5f) : 0f;
            Vector3 size = new Vector3(footprint.x + 2f * (margin + band), top + headroom + band, footprint.y + 2f * (margin + band));
            // room downwind (the wind with its gusts): the grid longer that way, its middle moved half of it
            Vector3 wg = Quaternion.Inverse(rot) * new Vector3(wind.x, 0f, wind.z);
            float extra = Mathf.Clamp(wg.magnitude * 1.4f * downwind, 0f, 14f);
            Vector3 dg = wg.sqrMagnitude > 1e-6f ? wg.normalized : Vector3.zero;
            size.x += extra * Mathf.Abs(dg.x); size.z += extra * Mathf.Abs(dg.z);
            Vector3 shift = rot * (dg * (extra * 0.5f));
            int R8(float m) => Mathf.Max(8, Mathf.CeilToInt(m / cell / 8f) * 8);
            p.res = new Vector3Int(R8(size.x), R8(size.y), R8(size.z));
            p.cell = cell; p.jacobi = jacobi; p.cfl = cfl; p.maxDt = maxDt;
            p.chargeKg = 1f;
            p.burst = false; p.dust = false; p.ejecta = false; p.clods = 0;
            p.charges.Clear();
            p.burstHeight = 0f; p.burstOffset = Vector2.zero;
            p.wind = wind;
            p.airDrag = airDrag; p.windAlpha = 0.15f;
            p.buoyancy = buoyancy; p.vorticity = vorticity; p.turbulence = turbulence; p.turbSize = turbSize; p.drag = drag;
            p.heatStuff = 1f;
            p.cool = smokeCool; p.coolHot = flameCool; p.coolHotFrom = 0.7f;   // (fast only while it glows: 0.7 is where the glow starts)
            p.burnTemp = burnTemp; p.burnSmoke = burnSmoke;
            p.sponge = handOff ? handBand : 1.5f;
            p.spongeShape = handOff ? 1f : 2f;   // (taken out all across the band: the puffs start before the volume has faded - overlapping, not a gap)
            p.sootMass = true;   // (the share thinned as the gas met clear air: black smoke greyed as it rose)
            p.restRelax = 0.5f;
            p.warmStart = true;   // (a steady fire: the last step's pressure is a good start)
            p.pressureCascade = false;
            p.groundSeal = true;
            p.maccormack = true;
            p.mcRevert = true;    // burns for minutes: conserve the gas (the clamp makes it swell)
            p.fireMaxSpeed = 16f;
            Anchor = anchor;
            Sim.rotation = rot;
            Sim.origin = (anchor ? anchor.TransformPoint(centre) : centre) + shift;
            Sim.Fire(1);
            feeds.Clear(); plumes.Clear();
            Sim.SetPlumes(plumes);
            Age = 0f; idle = 0f;
            exitClock = 0f; exitSeen = -1f; exitPeak = 0f; exitAge = 0f; HandOffLevel = 0f; exits.Clear();
            Active = true;
            TankFx.EnsureBlastPasses();
            if (!BlastVolumes.Live.Contains(this)) BlastVolumes.Live.Add(this);
            Push();
        }

        /// <summary>This fire's flames go into the volume (its flame particles stop) while it is inside the grid.</summary>
        public void Feed(FireSource s)
        {
            if (s == null || feeds.Contains(s) || s.kind == FireKind.Ring) return;
            feeds.Add(s);
            s.flameVolume = this;
        }

        void Release(FireSource s) { if (s != null && s.flameVolume == this) s.flameVolume = null; }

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
            bool burning = GatherPlumes(Time.time);
            // nothing fed for a while (all out, or the fires gone): stop; what is left in the grid just fades out
            idle = burning ? 0f : idle + dt;
            if (idle > 4f || (Anchor == null && !ReferenceEquals(Anchor, null))) { Stop(); return; }
            if (sceneWind) Sim.p.wind = FxWind.At(Sim.origin);
            Sim.Advance(dt);
            if (handOff) StepExits(dt);
            if (!occCs) occCs = Resources.Load<ComputeShader>("TankRigFX/MuzzleOcc");
            Sim.PrepareRender(FxScene.DirOf(FxScene.Sun), sigma, gamma, 1f, heatRange, flameRadiance, emitPow, fireLightBlur, occCs);
            Push();
        }

        void StepExits(float dt)
        {
            exitClock += dt; exitAge += dt;
            if (exitClock >= exitEvery) { exitClock = 0f; Sim.RequestExits(); }
            if (Sim.ExitStamp != exitSeen && Sim.ExitStamp >= 0f)
            {
                exitSeen = Sim.ExitStamp;
                exits.Clear(); exits.AddRange(Sim.Exits);
                var ex = exits;
                if (exitCum.Length < ex.Count) exitCum = new float[Mathf.NextPowerOfTwo(ex.Count)];
                float c = 0f;
                for (int i = 0; i < ex.Count; i++) { c += ex[i].rate; exitCum[i] = c; }
                // the level against the most that left lately (the peak forgets over ~20 s): the column thins as the fire does
                float flux = Sim.ExitRate;
                exitPeak = Mathf.Max(exitPeak * Mathf.Exp(-exitAge / 20f), flux);
                exitAge = 0f;
                HandOffLevel = exitPeak > 1e-6f ? Mathf.Clamp01(flux / (0.35f * exitPeak)) : 0f;
            }
        }

        /// <summary>A point where the volume's smoke is leaving, picked by how much leaves there ('u' 0..1), and that gas's
        /// velocity. False: nothing is leaving yet.</summary>
        public bool HandOffPoint(float u, out Vector3 pos, out Vector3 vel) => HandOffPoint(u, out pos, out vel, out _);

        /// <summary>... and how sooty that gas is (0 white .. 1 black, the share by mass).</summary>
        public bool HandOffPoint(float u, out Vector3 pos, out Vector3 vel, out float soot)
        {
            pos = vel = Vector3.zero; soot = 0f;
            if (Sim == null) return false;
            var ex = exits;
            int n = ex.Count;
            if (n == 0 || exitCum[n - 1] <= 0f) return false;
            float x = Mathf.Clamp01(u) * exitCum[n - 1];
            int lo = 0, hi = n - 1;
            while (lo < hi) { int m = (lo + hi) >> 1; if (exitCum[m] < x) lo = m + 1; else hi = m; }
            var e = ex[lo];
            // anywhere in the brick (0.8 m): the puffs make one soft column, not a stack on the brick's middle
            pos = e.pos + Random.insideUnitSphere * (0.35f * 8f * Sim.p.cell);
            vel = e.vel;
            soot = e.soot;
            return true;
        }

        /// <summary>The fuel (seconds of burning) a source's gas needs for its flames to reach 'h' metres leaving at 'speed'.</summary>
        public float FuelFor(float h, float speed, float gain) => Mathf.Clamp(h / Mathf.Max(speed * gain, 0.3f), 0.05f, 6f);

        bool GatherPlumes(float t)
        {
            plumes.Clear();
            bool any = false;
            Vector3 size = Sim.Size;
            float amount = FireFX.Instance ? FireFX.Instance.flameAmount : 1f;
            float smokeAmount = FireFX.Instance ? FireFX.Instance.smokeAmount : 1f;
            for (int i = feeds.Count - 1; i >= 0; i--)
            {
                var s = feeds[i];
                if (s.dead) { Release(s); feeds.RemoveAt(i); continue; }
                Vector3 P = s.Position;
                Vector3 g = Sim.ToGrid(P) - Sim.Min;
                float m = 0.6f;
                bool inside = g.x > m && g.z > m && g.x < size.x - m && g.z < size.z - m && g.y > 0f && g.y < size.y * 0.6f;
                if (!inside) { Release(s); feeds.RemoveAt(i); continue; }
                s.flameVolume = this;
                float fire = Mathf.Clamp01(s.fire) * amount;
                if (fire < 0.02f) continue;
                any = true;
                float smoke = Mathf.Clamp01(s.smoke) * smokeAmount;
                // the fire breathes (slow) - the pockets (in the solver) do the licking
                float breathe = 0.8f + 0.3f * Mathf.PerlinNoise(s.seed, t * 0.8f);
                if (s.kind == FireKind.Jet)
                {
                    float pulse = 0.7f + 0.45f * Mathf.PerlinNoise(s.seed + 7.3f, t * 2.6f);
                    float reach = s.height * fire * pulse;
                    float speed = Mathf.Clamp(reach * 2.2f, 3f, 15f);
                    Add(P + s.axis * (0.05f + 0.3f * s.radius), Mathf.Max(s.radius * jetWidth, 2f * cell), reach, speed, s.axis, jetFlicker, smoke, s.soot, jetRiseGain);
                }
                else
                {
                    float h = s.height * fire * breathe * 0.85f;
                    float speed = Mathf.Clamp(1.2f + 0.9f * Mathf.Sqrt(h), 1.2f, 4f);
                    var fr = s.Frame;
                    Vector3 n = fr * Vector3.up;
                    Vector3 c = P + n * 0.04f;
                    if (s.rect.x > 0f && s.rect.y > 0f)
                    {
                        // a rectangle (a grille): balls along its long side, each as wide as the short side
                        bool alongX = s.rect.x >= s.rect.y;
                        float lng = alongX ? s.rect.x : s.rect.y, sht = alongX ? s.rect.y : s.rect.x;
                        Vector3 ax = fr * (alongX ? Vector3.right : Vector3.forward);
                        int k = Mathf.Clamp(Mathf.RoundToInt(lng / Mathf.Max(sht, 0.05f)), 1, 4);
                        for (int j = 0; j < k; j++)
                        {
                            float u = k == 1 ? 0f : (j / (float)(k - 1) * 2f - 1f) * (lng - lng / k);
                            Add(c + ax * u, Mathf.Max(Mathf.Max(sht, lng / k) * 1.15f, 2f * cell), h * (0.85f + 0.3f * Mathf.PerlinNoise(s.seed + j, t * 0.6f)), speed, Vector3.up, flicker, smoke / k, s.soot, riseGain);
                        }
                    }
                    else Add(c, Mathf.Max(s.radius * 1.1f, 2f * cell), h, speed, Vector3.up, flicker, smoke, s.soot, riseGain);
                }
            }
            Sim.SetPlumes(plumes);
            return any;
        }

        void Add(Vector3 pos, float radius, float h, float speed, Vector3 dir, float flick, float smoke, float soot, float gain)
        {
            if (plumes.Count >= GroundBurstSim.MaxPlumes) return;
            plumes.Add(new BurstPlume
            {
                pos = pos, radius = radius, dir = dir, speed = speed, flicker = flick,
                fuel = FuelFor(h, speed, gain),
                temp = 0f,
                rate = smokeDensity * smoke * speed / Mathf.Max(radius, 0.2f),
                soot = soot,
            });
        }

        const int MaxFadeSources = 8;
        readonly Vector4[] fadeSrc = new Vector4[MaxFadeSources];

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
            bool occ = Sim.OccS;
            P.SetFloat("_MB_UseOcc", occ ? 1f : 0f);
            P.SetFloat("_MB_EdgeFade", handOff ? handBand * 0.9f : 1.2f);   // (the volume fades over the band as its puffs take over)
            P.SetFloat("_MB_EdgeRag", handOff ? edgeRag : 0f);
            // the column comes straight off the flames (FireFX.columnFromFlames): the volume's smoke shows only near them,
            // fading out (ragged) from as far from each source as its column puffs start to fill in
            var fx = FireFX.Instance;
            int ns = 0;
            if (fx && fx.columnFromFlames)
                foreach (var f in feeds)
                {
                    if (ns >= MaxFadeSources || f == null || f.dead) continue;
                    Vector3 sp = f.Position;
                    fadeSrc[ns++] = new Vector4(sp.x, sp.y, sp.z, fx.ColumnStart(f));
                }
            for (int i = ns; i < MaxFadeSources; i++) fadeSrc[i] = Vector4.zero;
            P.SetVectorArray("_MB_FireSrc", fadeSrc);
            P.SetVector("_MB_FireFade", new Vector4(ns, fx ? Mathf.Max(fx.columnFill, 0.5f) : 4f, fx ? fx.columnFill * 0.45f : 1.8f, 0f));
            P.SetFloat("_MB_SootMass", Sim.p.sootMass ? 1f : 0f);
            if (occ) { P.SetTexture("_MB_OA", Sim.OccS); P.SetTexture("_MB_OD", Sim.OccS); }
            P.SetVector("_MB_March", new Vector4(marchTau, Mathf.Max(1f, marchMaxStep), 0f, 0f));
            P.SetVector("_MB_Res2", new Vector4(0f, 0f, 0f, 1f));
            P.SetVector("_MB_ResB", Vector4.one);
            // no dust: the dust grid is switched off (x = 0), its look kept for the soot gain
            P.SetMatrix("_MB_WorldToUVW4", w2u);
            P.SetTexture("_MB_D", Sim.D);
            P.SetVector("_MB_ResD", new Vector4(r.x, r.y, r.z, c));
            P.SetVector("_MB_DustLook", new Vector4(0f, 1f, 0.7f, sootGain));
            var sun = FxScene.Sun;
            P.SetVector("_MB_SunDir", FxScene.DirOf(sun));
            P.SetVector("_MB_SunLux", FxScene.LuxOf(sun));
            P.SetVector("_MB_Ambient", FireFX.Instance ? FireFX.Instance.Ambient : new Color(0.55f, 0.65f, 0.85f) * 6000f);
            P.SetVector("_MB_Look", new Vector4(sigma, gamma, flameSigma, flameRadiance));
            P.SetVector("_MB_Look2", new Vector4(erosion, Active ? 1f : 0f, heatRange, 1f));
        }
    }
}
