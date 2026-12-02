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
        public float cool = 1.2f, coolHot = 8f, coarseSink = 3f, settleFine = 0.08f, settleCoarse = 2.2f;
        [Header("Look (checking renders)")]
        public float sigmaProducts = 1.6f, sigmaFine = 1.4f, sigmaCoarse = 3.5f, flameRadiance = 4e5f;
        public Color dustColor = new Color(0.62f, 0.55f, 0.45f), soilColor = new Color(0.30f, 0.24f, 0.18f);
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
        /// <summary>World -> the grid's 0..1 texture coordinates.</summary>
        public Matrix4x4 WorldToUvw => Matrix4x4.Scale(new Vector3(1f / Size.x, 1f / Size.y, 1f / Size.z)) * Matrix4x4.Translate(-(origin + Min));
        public Vector3 Size => (Vector3)p.res * p.cell;
        public Vector3 Min => new Vector3(-Size.x * 0.5f, 0f, -Size.z * 0.5f);
        public float Scale => Mathf.Pow(Mathf.Max(p.chargeKg, 1e-3f), 1f / 3f);

        RenderTexture v, s, d, t1, t2, t3, curl, pA, pB, div, expn, light;
        struct Clod { public Vector3 pos; public float amount; public Vector3 vel; public float radius; public float launch; }
        Clod[] clods;
        ComputeBuffer clodBuf;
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
        }

        public void Release()
        {
            foreach (var t in new[] { v, s, d, t1, t2, t3, curl, pA, pB, div, expn, light }) if (t) { t.Release(); UnityEngine.Object.DestroyImmediate(t); }
            v = s = d = t1 = t2 = t3 = curl = pA = pB = div = expn = light = null;
            clodBuf?.Release(); clodBuf = null;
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
            int k = cs.FindKernel("Clear");
            cs.SetInts("_Res", p.res.x, p.res.y, p.res.z);
            cs.SetTexture(k, "_VOut", v); cs.SetTexture(k, "_SOut", s); cs.SetTexture(k, "_DOut", d); cs.SetTexture(k, "_ExpRW", expn); cs.SetTexture(k, "_POut", pA);
            Dispatch(k);
            cs.SetTexture(k, "_VOut", t1); cs.SetTexture(k, "_SOut", t2); cs.SetTexture(k, "_DOut", t3); cs.SetTexture(k, "_POut", pB);
            Dispatch(k);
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
                    pos = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az)) * p.craterRadius * a * (0.3f + 0.6f * R()) + Vector3.up * 0.2f,
                    vel = dir * sp, amount = p.clodAmount * (0.4f + 1.2f * R()), radius = p.clodRadius * Mathf.Sqrt(a) * (0.6f + 0.8f * R()),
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
            float a = Scale;
            if (t < p.expandTime * a * 1.5f) return 450f;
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
            float turbEnv = t < 0.01f * a ? 0f : t < 0.04f * a ? (t - 0.01f * a) / (0.03f * a) : Mathf.Lerp(1f, 0.3f, Mathf.Clamp01((t - 0.5f * a) / (2f * a)));
            cs.SetFloat("_Turb", p.turbulence * turbEnv); cs.SetFloat("_TurbSize", p.turbSize * Mathf.Sqrt(a));
            cs.SetFloat("_Drag", p.drag); cs.SetVector("_Wind", p.wind);
            k = cs.FindKernel("Forces"); cs.SetTexture(k, "_VRW", v); cs.SetTexture(k, "_S", s); cs.SetTexture(k, "_D", d); cs.SetTexture(k, "_Curl", curl); Dispatch(k);
            // sources
            float te = p.expandTime * a;
            float rPocket = p.pocketRadius * a, rFire = p.fireballRadius * a;
            float pocketVol = 2f / 3f * Mathf.PI * rPocket * rPocket * rPocket;
            float addVol = 2f / 3f * Mathf.PI * (rFire * rFire * rFire - rPocket * rPocket * rPocket);
            bool expanding = t < te;
            float expEnv = expanding ? 2f * (1f - t / te) : 0f;   // a fast start that falls off (mean 1 over te)
            cs.SetFloat("_ExpRate", expanding ? addVol / Mathf.Max(pocketVol, 1e-3f) / te * expEnv : 0f);
            cs.SetFloat("_ExpRadius", rPocket);
            cs.SetFloat("_ProdRate", expanding ? p.prodDensity / te * expEnv : 0f);
            cs.SetFloat("_ProdTemp", p.prodTemp); cs.SetFloat("_Soot", p.soot);
            float tej = p.ejectaTime * a;
            float ejEnv = t < tej ? Mathf.Exp(-t / (0.35f * tej)) : 0f;
            cs.SetVector("_Ejecta", new Vector4(p.ejectaRate * ejEnv, p.craterRadius * a, p.ejectaSpeedAxis * Mathf.Sqrt(a) * (0.4f + 0.6f * ejEnv), p.ejectaSpeedRim * Mathf.Sqrt(a) * (0.4f + 0.6f * ejEnv)));
            cs.SetVector("_Ejecta2", new Vector4(p.coneAxisDeg * Mathf.Deg2Rad, p.coneRimDeg * Mathf.Deg2Rad, p.fineShare, p.ejectaLayer * a));
            float rs = ShockRadius(t);
            cs.SetVector("_Surge", new Vector4(rs, p.surgeWidth * a, p.surgeRate, p.surgeSpeed * Mathf.Sqrt(a) * Mathf.Exp(-t / (0.06f * a))));
            cs.SetVector("_Surge2", new Vector4(p.surgeLift, p.surgeRadius * a, p.surgeLayer * a, 0f));
            cs.SetFloat("_Cool", p.cool); cs.SetFloat("_CoolHot", p.coolHot / a); cs.SetFloat("_CoarseSink", p.coarseSink);
            k = cs.FindKernel("Sources"); cs.SetTexture(k, "_VRW", v); cs.SetTexture(k, "_SRW", s); cs.SetTexture(k, "_DRW", d); cs.SetTexture(k, "_ExpRW", expn); Dispatch(k);
            // clods
            StepClods(dt);
            k = cs.FindKernel("Splat"); cs.SetTexture(k, "_VRW", v); cs.SetTexture(k, "_DRW", d); cs.SetBuffer(k, "_Clods", clodBuf); cs.SetInt("_ClodCount", clods.Length);
            cs.Dispatch(k, (clods.Length + 63) / 64, 1, 1);
            // pressure
            k = cs.FindKernel("Divergence"); cs.SetTexture(k, "_V", v); cs.SetTexture(k, "_Exp", expn); cs.SetTexture(k, "_DivOut", div); cs.SetTexture(k, "_POut", pA); Dispatch(k);
            k = cs.FindKernel("Jacobi"); cs.SetTexture(k, "_DivIn", div);
            for (int i = 0; i < p.jacobi; i++)
            {
                cs.SetTexture(k, "_P", pA); cs.SetTexture(k, "_POut", pB); Dispatch(k);
                (pA, pB) = (pB, pA);
            }
            k = cs.FindKernel("Project"); cs.SetTexture(k, "_P", pA); cs.SetTexture(k, "_VRW", v); Dispatch(k);
            // advection: the products, the dust (settling), then the velocity itself
            Advect(ref s, dt, Vector2.zero);
            Advect(ref d, dt, new Vector2(p.settleFine, p.settleCoarse));
            Advect(ref v, dt, Vector2.zero);
        }

        void Advect(ref RenderTexture q, float dt, Vector2 settle)
        {
            int sl = cs.FindKernel("AdvectSL"), mc = cs.FindKernel("AdvectMC");
            cs.SetVector("_Settle", new Vector4(settle.x, settle.y, 0f, 0f));
            cs.SetFloat("_Dt", dt);
            cs.SetTexture(sl, "_V", v); cs.SetTexture(sl, "_QIn", q); cs.SetTexture(sl, "_QOut", t1); Dispatch(sl);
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
