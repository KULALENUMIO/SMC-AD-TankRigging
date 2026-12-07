// A high-explosive shell bursting on dry soil, simulated on the GPU (GroundBurst.compute) - for baking the impact
// flipbooks (FlashAtlasBaker) and for checking the look against footage (Render). Not a run-time effect: one burst
// takes a few seconds of GPU time at the cinematic grid.
//
// The burst's stages (VFX_Research/BURST_SIM.md, from footage and the literature), all scaled by the cube root of the
// charge (Hopkinson-Cranz: lengths and times of a blast go as W^(1/3)):
//   0-8 ms     the detonation products expand from the charge's pocket into the fireball, glowing, black with soot
//   0-60 ms    the crater throws its soil up an inverted cone (steep and fast near the axis, flatter at the rim)
//   3-15 ms    clods leave the crater on ballistic paths, each drawing a streak of soil (the "spikes")
//   0-40 ms    the blast wave runs out over the ground and lifts a low skirt of fine dust behind it
//   then       the hot products rise and roll up; the soil-laden air of the column falls back and spreads at the
//              foot; fine dust hangs and drifts
// Grid: y = 0 is the ground, the burst at x = z = 0 (grid space = world space shifted by 'origin').
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace TankRig.FX
{
    [Serializable]
    public class GroundBurstParams
    {
        [Header("Charge and grid")]
        [Tooltip("TNT equivalent (kg): every length and time scales with its cube root")] public float chargeKg = 2.5f;
        public float cell = 0.18f;
        public Vector3Int res = new Vector3Int(192, 224, 192);   // 34.6 x 40.3 x 34.6 m: the column reaches 25-40 m by 3 s
        public int jacobi = 70;
        public float cfl = 2.5f, maxDt = 1f / 120f;
        [Header("Products (per kg^(1/3))")]
        [Tooltip("radius the fireball reaches (m): D = 3.6 W^(1/3) (Southampton, 41 kg TNT)")] public float fireballRadius = 1.8f;
        [Tooltip("the pocket the products come out of (m)")] public float pocketRadius = 0.7f;
        [Tooltip("how long they expand (s)")] public float expandTime = 0.007f;
        public float prodDensity = 0.5f, prodTemp = 4.5f, soot = 0.8f;
        [Header("Ejecta (per kg^(1/3))")]
        [Tooltip("crater radius (m): D = 0.65-0.8 W^(1/3) (Ambrosini, Kinney-Graham)")] public float craterRadius = 0.5f;
        [Tooltip("the ejecta curtain: an inverted cone of about 45 deg (steeper at the axis)")] public float ejectaTime = 0.07f, ejectaSpeedAxis = 35f, ejectaSpeedRim = 15f, coneAxisDeg = 16f, coneRimDeg = 62f;
        public float ejectaRate = 90f, fineShare = 0.5f, ejectaLayer = 0.6f;
        [Header("Dust skirt off the ground (per kg^(1/3))")]
        [Tooltip("the dense skirt reaches 5-15 m (2.5-7 kg); its front slows to 10-30 m/s within 0.2-0.5 s")] public float surgeRadius = 9f, surgeRate = 45f, surgeSpeed = 34f, surgeLift = 2.5f, surgeLayer = 1.0f, surgeWidth = 1.2f;
        [Header("Clods (spikes)")]
        [Tooltip("clods leaving the crater, each drawing a streak of soil (the dark radial jets of the first half second)")] public int clods = 70;
        public float clodSpeedMin = 15f, clodSpeedMax = 60f, clodElevMin = 30f, clodElevMax = 80f, clodAmount = 32f, clodRadius = 0.22f, clodShed = 2.5f, clodDrag = 0.006f;
        [Header("Air")]
        public float buoyancy = 2.5f, dustWeight = 3.5f, vorticity = 0.45f, turbulence = 18f, turbSize = 2.2f, drag = 0.08f;
        public Vector3 wind = Vector3.zero;
        [Tooltip("coolHot works above coolHotFrom (glowing; live: lower, so no dull glow lingers)")] public float coolHotFrom = 0.8f;
        public float cool = 1.2f, coolHot = 8f, coarseSink = 3f, settleFine = 0.08f, settleCoarse = 2.2f;
        [Header("Look (checking renders)")]
        public float sigmaProducts = 1.6f, sigmaFine = 1.4f, sigmaCoarse = 3.5f, flameRadiance = 4e5f;
        public Color dustColor = new Color(0.62f, 0.55f, 0.45f), soilColor = new Color(0.30f, 0.24f, 0.18f);
        [Header("Live (BurstVolume)")]
        [Tooltip("height of the charge above the ground (m): 0 = a shell on the ground; a vehicle's magazine sits higher (no crater then)")] public float burstHeight = 0f;
        [Tooltip("where the charge is over the grid's floor (x, z; m): the grid shifted downwind gives the column room")] public Vector2 burstOffset = Vector2.zero;
        [Tooltip("the crater's ejecta (off for a burst above the ground)")] public bool ejecta = true;
        [Tooltip("rest positions drift towards where the gas is now (1/s): long-lived smoke keeps billowing instead of stretching")] public float restRelax = 0.15f;
        [Tooltip("m: gas thins out this near the grid's sides and top (0 = off: the bake's closed look)")] public float sponge = 0f;
        [Tooltip("how the sponge's pull grows into its band: 2 = mostly at the very edge, 1 = evenly from its inner side (gas taken out across the band)")] public float spongeShape = 2f;
        [Tooltip("the pressure solve starts from the last step's (live: few Jacobi iterations still converge; cold, the rising gas is left half-projected and swells)")] public bool warmStart = false;
        [Tooltip("live: the pressure is solved on 1/4 and 1/2 grids first (iterations each), then 'jacobi' on the full grid")] public bool pressureCascade = false;
        [Tooltip("MacCormack correction of the advection (sharper); off = plain semi-Lagrangian")] public bool maccormack = true;
        [Tooltip("MacCormack: out-of-bounds corrections fall back to the plain value instead of being clamped (conserves the gas over long runs, softer)")] public bool mcRevert = false;
        public int jacobiQuarter = 120, jacobiHalf = 30;
        [Tooltip("nothing comes up out of the ground (live: else the floor row feeds gas up for ever; the bake was tuned without)")] public bool groundSeal = false;
        [Tooltip("the products come from several charges going off one after another (a magazine cooking off); empty = one charge")]
        public List<BurstCharge> charges = new List<BurstCharge>();
        [Header("Fire (FireVolume)")]
        [Tooltip("off: no burst at all (no charge, crater, skirt or clods) - only the plumes: a fire burning on its own grid")] public bool burst = true;
        [Tooltip("hot gas counts as 'something there' for the vorticity and turbulence (a flame has no smoke to carry its swirls)")] public float heatStuff = 0f;
        [Tooltip("the fastest the gas moves without a burst (m/s, for the step size)")] public float fireMaxSpeed = 16f;
        [Tooltip("the dust field is solved (off: a fire has none)")] public bool dust = true;
        [Tooltip("burning fuel (plumes' fuel) holds the gas at this heat and gives off this much smoke per second burnt")] public float burnTemp = 3.5f, burnSmoke = 0f;
        [Tooltip("1/s: clear air in the grid is carried along with the wind this fast (0: only 'drag' on everything, the bake)")] public float airDrag = 0f;
        [Tooltip("the soot is carried as an amount (conserved as the gas moves and mixes) instead of as a share (which the advection thins wherever the gas meets clear air, so a fire's black smoke greyed as it rose). Off: the bake's and the burst's look")] public bool sootMass = false;
        [Tooltip("> 0: the wind slows towards the ground (power law; 'wind' is at 10 m)")] public float windAlpha = 0f;
    }

    /// <summary>One of several charges of a burst: where (m from the burst, grid axes), when (s), its share of the products
    /// (its pocket and fireball scale with share^(1/3)) and a push on its gas (m/s^2 while it expands: out through an opening).</summary>
    [Serializable]
    public struct BurstCharge
    {
        public Vector3 offset;
        public float delay;
        public float share;
        public Vector3 jet;
    }

    /// <summary>Smoke fed into the burst's grid after the burst (a wreck burning on), or a fire's flames on its own grid:
    /// a ball of source at a world position.</summary>
    public struct BurstPlume
    {
        public Vector3 pos;      // world
        public float radius;     // m
        public float rate;       // products added per second at the centre
        public float temp;       // temperature held at the centre (lifts it; > 0.7 glows)
        public float soot;       // 0 white .. 1 black (the mix by mass)
        public float speed;      // speed it leaves at (m/s), along dir
        public Vector3 dir;      // world; zero = up
        public float flicker;    // 0 even .. 1 the source comes and goes in pockets rising with it (a flame's tongues)
        public float fuel;       // > 0: seconds of burning the gas carries away (the flames end where it runs out)
    }

    public class GroundBurstSim : IDisposable
    {
        public GroundBurstParams p = new GroundBurstParams();
        public ComputeShader cs;
        /// <summary>World position of the burst (on the ground).</summary>
        public Vector3 origin;
        public float Time { get; private set; }
        public int Steps { get; private set; }
        public RenderTexture V => v;
        public RenderTexture S => s;
        public RenderTexture D => d;
        /// <summary>Rest positions (xyz) and lump seeds (w) carried with the gas (null until AllocLive).</summary>
        public RenderTexture Rest => r;
        /// <summary>Raymarch light: sun transmittance, sky visibility (half resolution; after PrepareRender).</summary>
        public RenderTexture RayLight => rayLight;
        /// <summary>Fire light scattered by the smoke (quarter resolution; after PrepareRender).</summary>
        public RenderTexture FireLight => flA;
        /// <summary>Raymarch empty-space bricks of the products / the dust (after PrepareRender with an occupancy shader).</summary>
        public RenderTexture OccS => occS;
        public RenderTexture OccD => occD;
        public bool Ready => s && s.IsCreated();
        /// <summary>World -> the grid's 0..1 texture coordinates.</summary>
        public Matrix4x4 WorldToUvw => Matrix4x4.Scale(new Vector3(1f / Size.x, 1f / Size.y, 1f / Size.z)) * Matrix4x4.Translate(-Min) * Matrix4x4.Rotate(Quaternion.Inverse(rotation)) * Matrix4x4.Translate(-origin);
        /// <summary>The grid's turn about the vertical (a fire's grid lies along its vehicle): world = origin + rotation * grid.</summary>
        public Quaternion rotation = Quaternion.identity;
        public Vector3 ToGrid(Vector3 world) => Quaternion.Inverse(rotation) * (world - origin);
        public Vector3 DirToGrid(Vector3 world) => Quaternion.Inverse(rotation) * world;
        public Vector3 Size => (Vector3)p.res * p.cell;
        public Vector3 Min => new Vector3(-Size.x * 0.5f, 0f, -Size.z * 0.5f);
        /// <summary>The charge in grid space (m).</summary>
        public Vector3 BurstPos => new Vector3(p.burstOffset.x, p.burstHeight, p.burstOffset.y);
        public float Scale => Mathf.Pow(Mathf.Max(p.chargeKg, 1e-3f), 1f / 3f);

        RenderTexture v, s, d, t1, t2, t3, curl, pA, pB, div, expn, light;
        RenderTexture[] cDiv = new RenderTexture[2], cPA = new RenderTexture[2], cPB = new RenderTexture[2];   // pressure cascade: 1/4, 1/2
        // live rendering (BurstVolume): rest positions, raymarch light, fire light, occupancy; plumes
        RenderTexture r, rayLight, flA, flB, occRaw, occS, occD;
        ComputeBuffer plumeBuf;
        int plumeCount;
        readonly float[] plumeData = new float[MaxPlumes * 16];
        public const int MaxPlumes = 32;
        struct Clod { public Vector3 pos; public float amount; public Vector3 vel; public float radius; public float launch; }
        Clod[] clods;
        ComputeBuffer clodBuf, chargeBuf;
        const int MaxCharges = 16;
        readonly float[] chargeData = new float[MaxCharges * 12];
        System.Random rng;

        static RenderTexture Make(Vector3Int r, GraphicsFormat f, string name)
        {
            var t = new RenderTexture(new RenderTextureDescriptor(r.x, r.y, f, 0) { dimension = UnityEngine.Rendering.TextureDimension.Tex3D, volumeDepth = r.z, enableRandomWrite = true })
            { name = name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            t.Create();
            return t;
        }

        void Alloc()
        {
            if (v && v.IsCreated() && v.width == p.res.x && v.height == p.res.y && v.volumeDepth == p.res.z) return;
            Release();
            var h4 = GraphicsFormat.R16G16B16A16_SFloat;
            v = Make(p.res, h4, "Burst_V"); s = Make(p.res, h4, "Burst_S"); d = Make(p.res, h4, "Burst_D");
            t1 = Make(p.res, h4, "Burst_T1"); t2 = Make(p.res, h4, "Burst_T2"); t3 = Make(p.res, h4, "Burst_T3");
            curl = Make(p.res, h4, "Burst_Curl");
            pA = Make(p.res, GraphicsFormat.R32_SFloat, "Burst_PA"); pB = Make(p.res, GraphicsFormat.R32_SFloat, "Burst_PB");
            div = Make(p.res, GraphicsFormat.R32_SFloat, "Burst_Div");
            expn = Make(p.res, GraphicsFormat.R16_SFloat, "Burst_Exp");
            light = Make(p.res, GraphicsFormat.R16_SFloat, "Burst_Light");
            r = Make(p.res, h4, "Burst_R");
            plumeBuf = new ComputeBuffer(MaxPlumes, 64);
            chargeBuf = new ComputeBuffer(MaxCharges, 48);
        }

        Vector3Int LRes => new Vector3Int((p.res.x + 1) / 2, (p.res.y + 1) / 2, (p.res.z + 1) / 2);
        Vector3Int FLRes => new Vector3Int((p.res.x + 3) / 4, (p.res.y + 3) / 4, (p.res.z + 3) / 4);
        Vector3Int BRes => new Vector3Int((p.res.x + 7) / 8, (p.res.y + 7) / 8, (p.res.z + 7) / 8);

        void AllocLive()
        {
            if (rayLight && rayLight.width == LRes.x && rayLight.height == LRes.y && rayLight.volumeDepth == LRes.z) return;
            foreach (var t in new[] { rayLight, flA, flB, occRaw, occS, occD }) if (t) { t.Release(); UnityEngine.Object.DestroyImmediate(t); }
            rayLight = Make(LRes, GraphicsFormat.R16G16_SFloat, "Burst_RayLight");
            var h4 = GraphicsFormat.R16G16B16A16_SFloat;
            flA = Make(FLRes, h4, "Burst_FLA"); flB = Make(FLRes, h4, "Burst_FLB");
            occRaw = Make(BRes, GraphicsFormat.R16_SFloat, "Burst_OccRaw");
            occS = Make(BRes, GraphicsFormat.R16_SFloat, "Burst_OccS"); occD = Make(BRes, GraphicsFormat.R16_SFloat, "Burst_OccD");
            occS.filterMode = occD.filterMode = FilterMode.Point;
        }

        public void Release()
        {
            foreach (var t in new[] { v, s, d, t1, t2, t3, curl, pA, pB, div, expn, light, r, rayLight, flA, flB, occRaw, occS, occD }) if (t) { t.Release(); UnityEngine.Object.DestroyImmediate(t); }
            for (int i = 0; i < 2; i++) foreach (var t in new[] { cDiv[i], cPA[i], cPB[i] }) if (t) { t.Release(); UnityEngine.Object.DestroyImmediate(t); }
            cDiv = new RenderTexture[2]; cPA = new RenderTexture[2]; cPB = new RenderTexture[2];
            v = s = d = t1 = t2 = t3 = curl = pA = pB = div = expn = light = r = rayLight = flA = flB = occRaw = occS = occD = null;
            clodBuf?.Release(); clodBuf = null;
            exitBuf?.Release(); exitBuf = null; exitGen++; exitPending = false; Exits.Clear(); ExitRate = 0f; ExitStamp = -1f;
            plumeBuf?.Release(); plumeBuf = null; plumeCount = 0;
            chargeBuf?.Release(); chargeBuf = null;
        }
        public void Dispose() => Release();

        void Dispatch(int k) { cs.Dispatch(k, (p.res.x + 7) / 8, (p.res.y + 7) / 8, (p.res.z + 7) / 8); }

        /// <summary>Start a burst (seeded: the same seed gives the same burst).</summary>
        public void Fire(int seed = 7)
        {
            if (!cs) cs = Resources.Load<ComputeShader>("TankRigFX/GroundBurst");
            Alloc();
            rng = new System.Random(seed);
            Time = 0f; Steps = 0;
            exitGen++; exitPending = false; Exits.Clear(); ExitRate = 0f; ExitStamp = -1f;
            int k = cs.FindKernel("Clear");
            cs.SetInts("_Res", p.res.x, p.res.y, p.res.z);
            cs.SetTexture(k, "_VOut", v); cs.SetTexture(k, "_SOut", s); cs.SetTexture(k, "_DOut", d); cs.SetTexture(k, "_ExpRW", expn); cs.SetTexture(k, "_POut", pA);
            Dispatch(k);
            cs.SetTexture(k, "_VOut", t1); cs.SetTexture(k, "_SOut", t2); cs.SetTexture(k, "_DOut", t3); cs.SetTexture(k, "_POut", pB);
            Dispatch(k);
            cs.SetFloat("_H", p.cell); cs.SetVector("_Min", Min);
            k = cs.FindKernel("RestInit"); cs.SetTexture(k, "_QOut", r); Dispatch(k);
            plumeCount = 0;
            // clods: when and how each leaves the crater
            float a = Scale;
            clods = new Clod[Mathf.Max(p.clods, 1)];
            for (int i = 0; i < clods.Length; i++)
            {
                float az = R() * Mathf.PI * 2f;
                float el = Mathf.Lerp(p.clodElevMin, p.clodElevMax, Mathf.Pow(R(), 0.8f)) * Mathf.Deg2Rad;
                float sp = Mathf.Lerp(p.clodSpeedMin, p.clodSpeedMax, Mathf.Pow(R(), 1.6f)) * Mathf.Sqrt(a);
                Vector3 dir = new Vector3(Mathf.Cos(az) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Sin(az) * Mathf.Cos(el));
                clods[i] = new Clod
                {
                    pos = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az)) * p.craterRadius * a * (0.3f + 0.6f * R()) + BurstPos + Vector3.up * 0.2f,
                    vel = dir * sp, amount = i < p.clods ? p.clodAmount * (0.4f + 1.2f * R()) : 0f, radius = p.clodRadius * Mathf.Sqrt(a) * (0.6f + 0.8f * R()),
                    launch = (0.003f + 0.012f * R()) * a,
                };
            }
            clodBuf?.Release();
            clodBuf = new ComputeBuffer(clods.Length, 32);
        }
        float R() => (float)rng.NextDouble();

        /// <summary>The fastest the gas moves at a time (for the step size).</summary>
        float MaxSpeed(float t)
        {
            if (!p.burst) return p.fireMaxSpeed;
            float a = Scale;
            if (p.charges.Count > 0)
            {
                foreach (var c in p.charges)
                    if (t >= c.delay - 0.002f && t < c.delay + p.expandTime * a * Mathf.Pow(Mathf.Max(c.share, 1e-3f), 1f / 3f) * 1.5f) return 450f;
                if (t < 0.05f * a) return Mathf.Max(p.ejectaSpeedAxis, p.clodSpeedMax) * 1.2f;
            }
            else if (t < p.expandTime * a * 1.5f) return 450f;
            if (t < 0.05f * a) return Mathf.Max(p.ejectaSpeedAxis, p.clodSpeedMax) * 1.2f;
            if (t < 0.3f * a) return 60f;
            return 25f;
        }

        /// <summary>Advance by dt (sub-stepped for stability).</summary>
        public void Advance(float dt)
        {
            float end = Time + dt;
            while (Time < end - 1e-6f)
            {
                float h = Mathf.Min(p.cfl * p.cell / MaxSpeed(Time), p.maxDt, end - Time);
                Step(h);
                Time += h; Steps++;
            }
        }

        void Step(float dt)
        {
            float a = Scale, t = Time;
            cs.SetInts("_Res", p.res.x, p.res.y, p.res.z);
            cs.SetFloat("_H", p.cell);
            cs.SetVector("_Min", Min);
            cs.SetFloat("_Dt", dt);
            cs.SetFloat("_Time", t);
            int k;
            // vorticity
            k = cs.FindKernel("CurlK"); cs.SetTexture(k, "_V", v); cs.SetTexture(k, "_CurlOut", curl); Dispatch(k);
            // forces
            cs.SetFloat("_Buoy", p.buoyancy); cs.SetFloat("_DustWeight", p.dustWeight);
            cs.SetFloat("_Vort", p.vorticity);
            float turbEnv = !p.burst ? 1f : t < 0.01f * a ? 0f : t < 0.04f * a ? (t - 0.01f * a) / (0.03f * a) : Mathf.Lerp(1f, 0.3f, Mathf.Clamp01((t - 0.5f * a) / (2f * a)));
            cs.SetFloat("_Turb", p.turbulence * turbEnv); cs.SetFloat("_TurbSize", p.turbSize * Mathf.Sqrt(a));
            cs.SetFloat("_Drag", p.drag); cs.SetVector("_Wind", DirToGrid(p.wind)); cs.SetFloat("_HeatStuff", p.heatStuff);
            cs.SetFloat("_BurnTemp", p.burnTemp); cs.SetFloat("_BurnSmoke", p.burnSmoke);
            cs.SetFloat("_AirDrag", p.airDrag); cs.SetFloat("_WindAlpha", p.windAlpha);
            k = cs.FindKernel("Forces"); cs.SetTexture(k, "_VRW", v); cs.SetTexture(k, "_S", s); cs.SetTexture(k, "_D", d); cs.SetTexture(k, "_Curl", curl); Dispatch(k);
            // sources
            // each charge: its pocket expands into its share of the fireball, a fast start that falls off (mean 1 over te)
            int nc = !p.burst ? 0 : p.charges.Count > 0 ? Mathf.Min(p.charges.Count, MaxCharges) : 1;
            for (int i = 0; i < nc; i++)
            {
                var c = p.charges.Count > 0 ? p.charges[i] : new BurstCharge { share = 1f };
                float sc = Mathf.Pow(Mathf.Max(c.share, 1e-3f), 1f / 3f);
                float te = p.expandTime * a * sc;
                float rPocket = p.pocketRadius * a * sc, rFire = p.fireballRadius * a * sc;
                float pocketVol = 2f / 3f * Mathf.PI * rPocket * rPocket * rPocket;
                float addVol = 2f / 3f * Mathf.PI * (rFire * rFire * rFire - rPocket * rPocket * rPocket);
                float lt = t - c.delay;
                bool expanding = lt >= 0f && lt < te;
                float expEnv = expanding ? 2f * (1f - lt / te) : 0f;
                Vector3 cp = BurstPos + c.offset;
                int o = i * 12;
                chargeData[o + 0] = cp.x; chargeData[o + 1] = cp.y; chargeData[o + 2] = cp.z; chargeData[o + 3] = rPocket;
                chargeData[o + 4] = expanding ? addVol / Mathf.Max(pocketVol, 1e-3f) / te * expEnv : 0f;
                chargeData[o + 5] = expanding ? p.prodDensity / te * expEnv : 0f;
                chargeData[o + 6] = 0f; chargeData[o + 7] = 0f;
                chargeData[o + 8] = expanding ? c.jet.x : 0f; chargeData[o + 9] = expanding ? c.jet.y : 0f; chargeData[o + 10] = expanding ? c.jet.z : 0f; chargeData[o + 11] = 0f;
            }
            if (nc > 0) chargeBuf.SetData(chargeData, 0, 0, nc * 12);
            cs.SetInt("_ChargeCount", nc);
            cs.SetFloat("_ProdTemp", p.prodTemp); cs.SetFloat("_Soot", p.soot);
            cs.SetFloat("_Sponge", p.sponge); cs.SetFloat("_SootMass", p.sootMass ? 1f : 0f); cs.SetFloat("_SpongeShape", p.spongeShape);
            cs.SetFloat("_WarmStart", p.warmStart && Steps > 0 ? 1f : 0f);
            float tej = p.ejectaTime * a;
            float ejEnv = t < tej ? Mathf.Exp(-t / (0.35f * tej)) : 0f;
            cs.SetVector("_Ejecta", new Vector4(p.ejecta && p.burst ? p.ejectaRate * ejEnv : 0f, p.craterRadius * a, p.ejectaSpeedAxis * Mathf.Sqrt(a) * (0.4f + 0.6f * ejEnv), p.ejectaSpeedRim * Mathf.Sqrt(a) * (0.4f + 0.6f * ejEnv)));
            cs.SetVector("_Ejecta2", new Vector4(p.coneAxisDeg * Mathf.Deg2Rad, p.coneRimDeg * Mathf.Deg2Rad, p.fineShare, p.ejectaLayer * a));
            float rs = ShockRadius(t);
            cs.SetVector("_Surge", new Vector4(rs, p.surgeWidth * a, p.burst ? p.surgeRate : 0f, p.surgeSpeed * Mathf.Sqrt(a) * Mathf.Exp(-t / (0.06f * a))));
            cs.SetVector("_Surge2", new Vector4(p.surgeLift, p.surgeRadius * a, p.surgeLayer * a, 0f));
            cs.SetFloat("_Cool", p.cool); cs.SetFloat("_CoolHot", p.coolHot / a); cs.SetFloat("_CoolHotFrom", p.coolHotFrom); cs.SetFloat("_CoarseSink", p.coarseSink);
            cs.SetVector("_BurstPos", BurstPos); cs.SetFloat("_RestRelax", p.restRelax);
            cs.SetInt("_PlumeCount", plumeCount);
            k = cs.FindKernel("Sources"); cs.SetTexture(k, "_VRW", v); cs.SetTexture(k, "_SRW", s); cs.SetTexture(k, "_DRW", d); cs.SetTexture(k, "_ExpRW", expn);
            cs.SetTexture(k, "_RRW", r); cs.SetBuffer(k, "_Plumes", plumeBuf); cs.SetBuffer(k, "_Charges", chargeBuf); Dispatch(k);
            // clods
            if (p.burst)
            {
                StepClods(dt);
                k = cs.FindKernel("Splat"); cs.SetTexture(k, "_VRW", v); cs.SetTexture(k, "_DRW", d); cs.SetBuffer(k, "_Clods", clodBuf); cs.SetInt("_ClodCount", clods.Length);
                cs.Dispatch(k, (clods.Length + 63) / 64, 1, 1);
            }
            // pressure
            k = cs.FindKernel("Divergence"); cs.SetTexture(k, "_V", v); cs.SetTexture(k, "_Exp", expn); cs.SetTexture(k, "_DivOut", div); cs.SetTexture(k, "_POut", pA); Dispatch(k);
            if (p.pressureCascade) Cascade();
            cs.SetInts("_Res", p.res.x, p.res.y, p.res.z); cs.SetFloat("_H", p.cell);
            k = cs.FindKernel("Jacobi"); cs.SetTexture(k, "_DivIn", div);
            for (int i = 0; i < p.jacobi; i++)
            {
                cs.SetTexture(k, "_P", pA); cs.SetTexture(k, "_POut", pB); Dispatch(k);
                (pA, pB) = (pB, pA);
            }
            k = cs.FindKernel("Project"); cs.SetTexture(k, "_P", pA); cs.SetTexture(k, "_VRW", v); Dispatch(k);
            // advection: the products, the dust (settling), then the velocity itself
            Advect(ref s, dt, Vector2.zero);
            if (p.dust) Advect(ref d, dt, new Vector2(p.settleFine, p.settleCoarse));
            Advect(ref r, dt, Vector2.zero);
            Advect(ref v, dt, Vector2.zero);
        }

        // ------------------------------------------------------------------ live (BurstVolume)

        /// <summary>Where the gas leaves the grid: a 0.8 m brick of the sponge band (world space), how much smoke per second
        /// goes out of the volume there (m^3 at density 1), how fast that gas moves, how sooty it is.</summary>
        public struct Exit { public Vector3 pos, vel; public float rate, soot; }
        /// <summary>The bricks the gas was leaving through at the last reading (RequestExits), most first not guaranteed.</summary>
        public readonly List<Exit> Exits = new List<Exit>();
        /// <summary>All the smoke leaving per second at the last reading.</summary>
        public float ExitRate { get; private set; }
        /// <summary>The sim time of the last reading (-1: none yet).</summary>
        public float ExitStamp { get; private set; } = -1f;
        public static bool ExitsSupported => SystemInfo.supportsAsyncGPUReadback;
        ComputeBuffer exitBuf; bool exitPending; int exitGen;

        /// <summary>Measure where the gas is leaving (the sponge band, per brick) and read it back without stalling (wait:
        /// at once, for tools). Live grids only (sponge > 0).</summary>
        public void RequestExits(bool wait = false)
        {
            if (exitPending || cs == null || s == null || v == null || p.sponge <= 0f || !ExitsSupported) return;
            var nb = BRes;
            int n = nb.x * nb.y * nb.z * 2;
            if (exitBuf == null || exitBuf.count != n) { exitBuf?.Release(); exitBuf = new ComputeBuffer(n, 16); }
            cs.SetInts("_Res", p.res.x, p.res.y, p.res.z);
            cs.SetFloat("_H", p.cell);
            cs.SetVector("_Min", Min);
            cs.SetFloat("_Sponge", p.sponge); cs.SetFloat("_SootMass", p.sootMass ? 1f : 0f); cs.SetFloat("_SpongeShape", p.spongeShape);
            int k = cs.FindKernel("ExitSum");
            cs.SetTexture(k, "_S", s); cs.SetTexture(k, "_V", v); cs.SetBuffer(k, "_ExitOut", exitBuf);
            Dispatch(k);
            exitPending = true;
            int gen = exitGen; float stamp = Time; var rot = rotation; var org = origin;
            var req = UnityEngine.Rendering.AsyncGPUReadback.Request(exitBuf, r =>
            {
                if (gen != exitGen) return;
                exitPending = false;
                if (r.hasError) return;
                var data = r.GetData<Vector4>();
                Exits.Clear();
                float total = 0f;
                for (int i = 0; i + 1 < data.Length; i += 2)
                {
                    Vector4 a = data[i], b = data[i + 1];
                    if (!(a.x > 1e-7f)) continue;
                    float w = a.x;
                    Exits.Add(new Exit
                    {
                        pos = org + rot * new Vector3(a.y / w, a.z / w, a.w / w),
                        vel = rot * new Vector3(b.x / w, b.y / w, b.z / w),
                        rate = w, soot = Mathf.Clamp01(b.w / w),
                    });
                    total += w;
                }
                ExitRate = total; ExitStamp = stamp;
            });
            if (wait) req.WaitForCompletion();
        }

        /// <summary>Smoke fed in from now on (world positions; at most MaxPlumes; none = the burst alone).</summary>
        public void SetPlumes(IList<BurstPlume> plumes)
        {
            plumeCount = plumes == null ? 0 : Mathf.Min(plumes.Count, MaxPlumes);
            if (plumeCount == 0 || plumeBuf == null) return;
            for (int i = 0; i < plumeCount; i++)
            {
                var q = plumes[i];
                Vector3 g = ToGrid(q.pos);
                Vector3 dir = q.dir.sqrMagnitude > 1e-6f ? DirToGrid(q.dir).normalized : Vector3.up;
                int o = i * 16;
                plumeData[o + 0] = g.x; plumeData[o + 1] = g.y; plumeData[o + 2] = g.z; plumeData[o + 3] = q.radius;
                plumeData[o + 4] = q.rate; plumeData[o + 5] = q.temp; plumeData[o + 6] = q.soot; plumeData[o + 7] = q.speed;
                plumeData[o + 8] = dir.x; plumeData[o + 9] = dir.y; plumeData[o + 10] = dir.z; plumeData[o + 11] = q.flicker;
                plumeData[o + 12] = q.fuel; plumeData[o + 13] = 0f; plumeData[o + 14] = 0f; plumeData[o + 15] = 0f;
            }
            plumeBuf.SetData(plumeData, 0, 0, plumeCount * 16);
        }

        /// <summary>The fields BlastRaymarch reads besides S / D / R: sun transmittance and sky visibility through the gas
        /// and the dust (sigmas as the raymarch's: products sigma, gamma, dust sigma), the fire light (heat range,
        /// radiance, emission power, blur in metres) and, given MuzzleOcc, the empty-space bricks. Once per frame.</summary>
        public void PrepareRender(Vector3 toSun, float sigma, float gamma, float dustSigma, float heatRange, float flameRadiance, float emitPow, float fireBlur, ComputeShader occ)
        {
            if (!Ready) return;
            AllocLive();
            cs.SetInts("_Res", p.res.x, p.res.y, p.res.z);
            cs.SetFloat("_H", p.cell); cs.SetVector("_Min", Min);
            cs.SetVector("_SunDir", DirToGrid(toSun).normalized);
            var lr = LRes;
            cs.SetInts("_LRes", lr.x, lr.y, lr.z);
            cs.SetVector("_RSigma", new Vector4(sigma, gamma, dustSigma, 0f));
            int k = cs.FindKernel("RayLight");
            cs.SetTexture(k, "_S", s); cs.SetTexture(k, "_D", d); cs.SetTexture(k, "_RLOut", rayLight);
            cs.Dispatch(k, (lr.x + 3) / 4, (lr.y + 3) / 4, (lr.z + 3) / 4);
            // fire light: the glow gathered on a 4x coarser grid, blurred along each axis
            var fr = FLRes;
            cs.SetInts("_FLRes", fr.x, fr.y, fr.z);
            cs.SetInt("_FLScale", 4);
            cs.SetFloat("_HeatRange", heatRange); cs.SetFloat("_FlameRad", flameRadiance); cs.SetFloat("_EmitPow", emitPow);
            var n = new Vector3Int((fr.x + 3) / 4, (fr.y + 3) / 4, (fr.z + 3) / 4);
            k = cs.FindKernel("FireDown");
            cs.SetTexture(k, "_S", s); cs.SetTexture(k, "_FLOut", flA);
            cs.Dispatch(k, n.x, n.y, n.z);
            float sig = fireBlur / (p.cell * 4f);
            cs.SetFloat("_BlurSigma", sig); cs.SetInt("_BlurR", Mathf.CeilToInt(sig * 2.5f));
            k = cs.FindKernel("FireBlur");
            foreach (var axis in new[] { new[] { 1, 0, 0 }, new[] { 0, 1, 0 }, new[] { 0, 0, 1 } })
            {
                cs.SetInts("_BlurAxis", axis);
                cs.SetTexture(k, "_FLIn", flA); cs.SetTexture(k, "_FLOut", flB);
                cs.Dispatch(k, n.x, n.y, n.z);
                (flA, flB) = (flB, flA);
            }
            if (!occ) return;
            var b = BRes;
            occ.SetInts("_BRes", b.x, b.y, b.z);
            var nb = new Vector3Int((b.x + 3) / 4, (b.y + 3) / 4, (b.z + 3) / 4);
            void Occ(RenderTexture src, RenderTexture dst, Vector4 thr)
            {
                occ.SetVector("_Thr", thr);
                int kk = occ.FindKernel("OccMax");
                occ.SetTexture(kk, "_Src", src); occ.SetTexture(kk, "_Raw", occRaw);
                occ.Dispatch(kk, nb.x, nb.y, nb.z);
                kk = occ.FindKernel("OccDilate");
                occ.SetTexture(kk, "_RawIn", occRaw); occ.SetTexture(kk, "_Occ", dst);
                occ.Dispatch(kk, nb.x, nb.y, nb.z);
            }
            Occ(s, occS, new Vector4(1e-4f, 0.03f, 0f, 0f));
            Occ(d, occD, new Vector4(1e-4f, 0f, 1f, 0f));
        }

        // the pressure on 1/4 then 1/2 grids (each starting from its own last solution, or the coarser one's), handed to
        // the full grid as its starting guess
        void Cascade()
        {
            int[] facs = { 4, 2 };
            int[] iters = { p.jacobiQuarter, p.jacobiHalf };
            RenderTexture prev = null;
            int kr = cs.FindKernel("PRestrict"), kp = cs.FindKernel("PProlong"), kj = cs.FindKernel("Jacobi");
            cs.SetInts("_FineRes", p.res.x, p.res.y, p.res.z);
            for (int l = 0; l < 2; l++)
            {
                int f = facs[l];
                var cr = new Vector3Int((p.res.x + f - 1) / f, (p.res.y + f - 1) / f, (p.res.z + f - 1) / f);
                if (!cDiv[l] || cDiv[l].width != cr.x || cDiv[l].height != cr.y)
                {
                    cDiv[l] = Make(cr, GraphicsFormat.R32_SFloat, "Burst_CDiv" + f);
                    cPA[l] = Make(cr, GraphicsFormat.R32_SFloat, "Burst_CPA" + f); cPB[l] = Make(cr, GraphicsFormat.R32_SFloat, "Burst_CPB" + f);
                }
                cs.SetInts("_Res", cr.x, cr.y, cr.z); cs.SetFloat("_H", p.cell * f); cs.SetInt("_Fac", f);
                cs.SetTexture(kr, "_DivIn", div); cs.SetTexture(kr, "_DivOut", cDiv[l]);
                cs.Dispatch(kr, (cr.x + 3) / 4, (cr.y + 3) / 4, (cr.z + 3) / 4);
                if (prev != null) { cs.SetTexture(kp, "_PCoarse", prev); cs.SetTexture(kp, "_POut", cPA[l]); cs.Dispatch(kp, (cr.x + 7) / 8, (cr.y + 7) / 8, (cr.z + 7) / 8); }
                cs.SetTexture(kj, "_DivIn", cDiv[l]);
                for (int i = 0; i < iters[l]; i++)
                {
                    cs.SetTexture(kj, "_P", cPA[l]); cs.SetTexture(kj, "_POut", cPB[l]);
                    cs.Dispatch(kj, (cr.x + 7) / 8, (cr.y + 7) / 8, (cr.z + 7) / 8);
                    (cPA[l], cPB[l]) = (cPB[l], cPA[l]);
                }
                prev = cPA[l];
            }
            cs.SetInts("_Res", p.res.x, p.res.y, p.res.z); cs.SetFloat("_H", p.cell);
            cs.SetTexture(kp, "_PCoarse", prev); cs.SetTexture(kp, "_POut", pA); Dispatch(kp);
        }

        void Advect(ref RenderTexture q, float dt, Vector2 settle)
        {
            int sl = cs.FindKernel("AdvectSL"), mc = cs.FindKernel("AdvectMC");
            cs.SetVector("_Settle", new Vector4(settle.x, settle.y, 0f, 0f));
            cs.SetFloat("_GroundSeal", p.groundSeal ? 1f : 0f); cs.SetFloat("_McRevert", p.mcRevert ? 1f : 0f);
            cs.SetFloat("_Dt", dt);
            cs.SetTexture(sl, "_V", v); cs.SetTexture(sl, "_QIn", q); cs.SetTexture(sl, "_QOut", t1); Dispatch(sl);
            if (!p.maccormack) { (q, t1) = (t1, q); return; }
            cs.SetFloat("_Dt", -dt);
            cs.SetTexture(sl, "_QIn", t1); cs.SetTexture(sl, "_QOut", t2); Dispatch(sl);
            cs.SetFloat("_Dt", dt);
            cs.SetTexture(mc, "_V", v); cs.SetTexture(mc, "_QOld", q); cs.SetTexture(mc, "_QHat", t1); cs.SetTexture(mc, "_QRev", t2); cs.SetTexture(mc, "_QOut", t3); Dispatch(mc);
            (q, t3) = (t3, q);
        }

        /// <summary>The blast wave's radius over the ground (m) at time t: fast while the products push it, then at about
        /// the speed of sound.</summary>
        public float ShockRadius(float t)
        {
            float a = Scale;
            return 345f * t + 3.2f * a * (1f - Mathf.Exp(-t / (0.004f * a)));
        }

        static readonly float[] clodData = new float[0];
        void StepClods(float dt)
        {
            float t = Time;
            var data = new float[clods.Length * 8];
            for (int i = 0; i < clods.Length; i++)
            {
                var c = clods[i];
                float amount = 0f;
                if (t >= c.launch && c.amount > 0f)
                {
                    c.vel += Physics.gravity * dt;
                    c.vel /= 1f + p.clodDrag * c.vel.magnitude * dt;
                    c.pos += c.vel * dt;
                    float age = t - c.launch;
                    amount = c.amount * Mathf.Exp(-age * p.clodShed) * Mathf.Clamp01(c.vel.magnitude / 15f);
                    if (c.pos.y < 0f) c.amount = 0f;
                    clods[i] = c;
                }
                data[i * 8 + 0] = c.pos.x; data[i * 8 + 1] = c.pos.y; data[i * 8 + 2] = c.pos.z; data[i * 8 + 3] = amount;
                data[i * 8 + 4] = c.vel.x; data[i * 8 + 5] = c.vel.y; data[i * 8 + 6] = c.vel.z; data[i * 8 + 7] = c.radius;
            }
            clodBuf.SetData(data);
        }

        // ------------------------------------------------------------------ checking renders

        public enum View { Side, Top }

        /// <summary>A lit orthographic render of the burst now (linear radiance, alpha = coverage): side-on (centre
        /// 'centre', half width 'half') or from above.</summary>
        public RenderTexture Render(View view, Vector3 centre, float half, int size, Vector3 toSun, Color sunRadiance, Color ambient, RenderTexture target = null)
        {
            if (!target || target.width != size)
            {
                if (target) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
                target = new RenderTexture(size, size, 0, RenderTextureFormat.ARGBFloat) { enableRandomWrite = true, hideFlags = HideFlags.DontSave };
                target.Create();
            }
            cs.SetInts("_Res", p.res.x, p.res.y, p.res.z);
            cs.SetFloat("_H", p.cell); cs.SetVector("_Min", Min);
            cs.SetVector("_SunDir", toSun.normalized);
            cs.SetVector("_Sigma", new Vector4(p.sigmaProducts, p.sigmaFine, p.sigmaCoarse, 96f));
            int k = cs.FindKernel("Light"); cs.SetTexture(k, "_S", s); cs.SetTexture(k, "_D", d); cs.SetTexture(k, "_LightOut", light); Dispatch(k);
            cs.SetFloat("_SootMass", p.sootMass ? 1f : 0f); cs.SetFloat("_SpongeShape", p.spongeShape);
            k = cs.FindKernel("Preview");
            Vector3 o = centre, U, Vv, W;
            if (view == View.Side) { U = Vector3.right * half; Vv = Vector3.up * half; W = Vector3.forward * Size.z * 0.5f; }
            else { U = Vector3.right * half; Vv = Vector3.forward * half; W = Vector3.down * Size.y * 0.5f; o.y = Size.y * 0.5f; }
            cs.SetVector("_ViewO", o); cs.SetVector("_ViewU", U); cs.SetVector("_ViewV", Vv); cs.SetVector("_ViewW", W);
            cs.SetInt("_ViewRes", size); cs.SetInt("_ViewSteps", 256);
            cs.SetVector("_SunLux", sunRadiance); cs.SetVector("_Amb", ambient);
            cs.SetVector("_DustCol", p.dustColor); cs.SetVector("_SoilCol", p.soilColor);
            cs.SetFloat("_FlameRad", p.flameRadiance);
            cs.SetTexture(k, "_S", s); cs.SetTexture(k, "_D", d); cs.SetTexture(k, "_LightIn", light); cs.SetTexture(k, "_ViewOut", target);
            cs.Dispatch(k, (size + 7) / 8, (size + 7) / 8, 1);
            return target;
        }
    }
}
