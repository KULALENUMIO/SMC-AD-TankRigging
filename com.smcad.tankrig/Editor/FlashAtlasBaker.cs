// Bakes the sprite flipbooks from the main-gun simulation itself: a shot is fired with no tank and no wind, run at the
// cinematic settings, and at chosen moments each part is projected side-on (orthographic, across the bore) into one
// cell of an 8x8 flipbook:  0 fireball (0-0.25 s), 1 muzzle cloud (0.15-3 s), 2 ground dust (0.06-2.9 s).
// Then a high-explosive shell bursting on dry soil (GroundBurstSim, 2.5 kg TNT): its dark products (with the fireball's
// glow) and its soil / dust, each side-on and from above (the impact effect's explosion).
// A: r coverage (1 - e^-tau), g temperature, b brightness (1 - soot)   B: rg normal from the coverage's slope.
// B and C are half size. C: rg how the visible gas moves to the next frame (card uv, from the simulation's velocity; empty parts
// take the nearest motion) - the shader slides the two frames it blends along it, so the smoke flows instead of
// cross-fading in steps.
// D and E (half size, six-way lighting): how lit the gas seen in each texel is when the light comes from each side of
// the card - D: from the right, from above, from the camera's side; E: from the left, from below, from behind. Worked out
// by sweeping the box's optical depth (the slice's scale) along its axes and weighting by what is seen (FlashBake.compute);
// the run-time mixes them by the sun's direction on the card instead of shading a sphere.
// The look (how each slice is lit) is stored with it. Output: Resources/TankRigFX/BlastAtlas.asset in this package
// (FlashAtlas.Default) - our own simulation, so it ships under the package's licence.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TankRig.FX;
using UnityEditor;
using UnityEngine;

namespace TankRig.Editor
{
    public static class FlashAtlasBaker
    {
        public const string AssetPath = "Packages/com.smcad.tankrig/Runtime/Resources/TankRigFX/BlastAtlas.asset";
        const string ComputePath = "Packages/com.smcad.tankrig/Editor/Bake/FlashBake.compute";

        class Part
        {
            public string name; public int mode;          // 0 smoke + flame, 1 dust
            public bool burst;                             // from the ground-burst simulation (else the main gun's)
            public Vector3 centre; public float half, halfV, depth;   // in the firing frame (x down the bore, y up, z across), m; halfV: the box's half height
            public float k = 1f;                           // optical depth scale: keeps the thick middle from going flat white
            public float t0, t1, pow;                      // frame k at t0 + (t1 - t0) (k/15)^pow
            public int sideOf = -1;                        // >= 0: the same part seen from straight above (U down the bore, V across, W down
                                                           //       through the box); halfV is then the half width across, depth the half height
            public float cardY;                            // seen from above: the height the flat card lies at (firing frame, m)
            public int endOf = -1;                         // >= 0: the same part seen along the bore (U across, V up, W down the bore);
                                                           //       half is then the half width across, depth the half length along
            public float Time(int k, int n) => t0 + (t1 - t0) * Mathf.Pow(k / (n - 1f), pow);
        }

        // the burst's grid box (GroundBurstParams defaults: 192 x 224 x 192 at 0.18 m)
        const float BurstHalf = 17.28f, BurstH = 40.32f;
        /// <summary>The ground-burst simulation's settings for the bake ("key=value,..." overrides, tests).</summary>
        public static string BurstOverrides = "";

        [MenuItem("Tools/SMC-AD/戦車（Tank Rigging）/主砲の煙をフリップブックに焼く", priority = 64)]
        static void Menu()
        {
            var r = Bake(AssetPath, 256, null);   // 8 x 256 = 2048
            Debug.Log("[TankRig] " + r);
        }

        /// <summary>Bake and save. previewDir: also write each slice as a PNG there (null = no previews).</summary>
        public static string Bake(string assetPath, int cell, string previewDir)
        {
            var parts = new[]
            {
                // boxes in the firing frame (muzzle at 0, ground at -2.3 m): just above the ground, wide enough for the last frame
                new Part { name = "fireball", mode = 0, centre = new Vector3(7f, 1.2f, 0f), half = 8f, halfV = 4f, depth = 9f, t0 = 0.004f, t1 = 0.25f, pow = 1.4f, k = 0.06f },
                new Part { name = "muzzle cloud", mode = 0, centre = new Vector3(16f, 4.5f, 0f), half = 18f, halfV = 7.5f, depth = 18f, t0 = 0.15f, t1 = 3.0f, pow = 1.3f, k = 0.12f },
                new Part { name = "ground dust", mode = 1, centre = new Vector3(4f, -2.3f + 4.7f, 0f), half = 18f, halfV = 5f, depth = 20f, t0 = 0.06f, t1 = 2.9f, pow = 1.3f, k = 0.3f },
                // the same three seen from straight above (a card baked side-on stands up like a wall when looked down on):
                // the run-time cross-fades to these as the view gets steep. Flat cards at about the gas's middle height.
                new Part { name = "fireball top", mode = 0, centre = new Vector3(7f, 1.2f, 0f), half = 8f, halfV = 6f, depth = 4f, t0 = 0.004f, t1 = 0.25f, pow = 1.4f, k = 0.06f, sideOf = 0, cardY = 0f },
                new Part { name = "muzzle cloud top", mode = 0, centre = new Vector3(16f, 4.5f, 0f), half = 18f, halfV = 12f, depth = 7.5f, t0 = 0.15f, t1 = 3.0f, pow = 1.3f, k = 0.17f, sideOf = 1, cardY = 1.0f },
                new Part { name = "ground dust top", mode = 1, centre = new Vector3(4f, -2.3f + 4.7f, 0f), half = 18f, halfV = 16f, depth = 5f, t0 = 0.06f, t1 = 2.9f, pow = 1.3f, k = 0.65f, sideOf = 2, cardY = -2.3f + 1.6f },
                // the ground burst (2.5 kg TNT, burst on the ground at 0): the grid's whole box, side-on and from above
                new Part { name = "burst smoke", mode = 0, burst = true, centre = new Vector3(0f, BurstH * 0.5f, 0f), half = BurstHalf, halfV = BurstH * 0.5f, depth = BurstHalf, t0 = 0.003f, t1 = 6f, pow = 2.2f, k = 0.3f },
                new Part { name = "burst dust", mode = 1, burst = true, centre = new Vector3(0f, BurstH * 0.5f, 0f), half = BurstHalf, halfV = BurstH * 0.5f, depth = BurstHalf, t0 = 0.003f, t1 = 6f, pow = 2.2f, k = 0.35f },
                new Part { name = "burst smoke top", mode = 0, burst = true, centre = new Vector3(0f, BurstH * 0.5f, 0f), half = BurstHalf, halfV = BurstHalf, depth = BurstH * 0.5f, t0 = 0.003f, t1 = 6f, pow = 2.2f, k = 0.25f, sideOf = 6, cardY = 2f },
                new Part { name = "burst dust top", mode = 1, burst = true, centre = new Vector3(0f, BurstH * 0.5f, 0f), half = BurstHalf, halfV = BurstHalf, depth = BurstH * 0.5f, t0 = 0.003f, t1 = 6f, pow = 2.2f, k = 0.2f, sideOf = 7, cardY = 1f },
                // the gun's three seen along the bore (from behind or in front of the gun): side-on they show the cloud's long
                // side, which looked wrong seen down the bore. The run-time cross-fades to these near the bore's line.
                new Part { name = "fireball end", mode = 0, centre = new Vector3(7f, 1.2f, 0f), half = 9f, halfV = 4f, depth = 8f, t0 = 0.004f, t1 = 0.25f, pow = 1.4f, k = 0.05f, endOf = 0 },
                new Part { name = "muzzle cloud end", mode = 0, centre = new Vector3(16f, 4.5f, 0f), half = 18f, halfV = 7.5f, depth = 18f, t0 = 0.15f, t1 = 3.0f, pow = 1.3f, k = 0.1f, endOf = 1 },
                new Part { name = "ground dust end", mode = 1, centre = new Vector3(4f, -2.3f + 4.7f, 0f), half = 20f, halfV = 5f, depth = 18f, t0 = 0.06f, t1 = 2.9f, pow = 1.3f, k = 0.25f, endOf = 2 },
            };
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
            if (!cs) return "no " + ComputePath;
            int k = cs.FindKernel("Project");
            int kDens = cs.FindKernel("Density"), kSU = cs.FindKernel("SweepU"), kSV = cs.FindKernel("SweepV"), kSW = cs.FindKernel("SweepW");
            const int F = FlashAtlas.BakedFrames, frames = F * F;
            int N = F * cell, hc = cell / 2, NC = F * hc;   // N must be a power of two (compression), B and C half of it
            var A = new Color32[parts.Length][]; var B = new Color32[parts.Length][]; var C = new Color32[parts.Length][];
            var D = new Color32[parts.Length][]; var E = new Color32[parts.Length][];
            for (int i = 0; i < parts.Length; i++) { A[i] = new Color32[N * N]; B[i] = new Color32[NC * NC]; C[i] = new Color32[NC * NC]; D[i] = new Color32[NC * NC]; E[i] = new Color32[NC * NC]; }
            var nrm = new Vector2[cell * cell];

            // a shot with no tank and no wind, cinematic grids
            var root = new GameObject("FlashBake") { hideFlags = HideFlags.DontSave };
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.hideFlags = HideFlags.DontSave; ground.transform.SetParent(root.transform); ground.transform.localScale = Vector3.one * 20f;
            var muzzle = new GameObject("Muzzle") { hideFlags = HideFlags.DontSave }.transform;
            muzzle.SetParent(root.transform);
            muzzle.SetPositionAndRotation(new Vector3(0f, 2.3f, 0f), Quaternion.LookRotation(Vector3.right));
            var sim = root.AddComponent<MuzzleBlastSim>();
            sim.muzzle = muzzle; sim.ignoreRoot = null; sim.obstacleRoot = null;
            sim.solver = Resources.Load<ComputeShader>("TankRigFX/MuzzleBlast");
            sim.dustSolver = Resources.Load<ComputeShader>("TankRigFX/MuzzleDust");
            sim.occSolver = Resources.Load<ComputeShader>("TankRigFX/MuzzleOcc");
            sim.p.wind = Vector3.zero;   // symmetric: the sprites get their own drift at run time
            sim.p.backBlow = 0f;         // the back-blow runs along the tank's hull: with no tank it only stands up a wall of dust
            sim.autoAdvance = false; sim.prewarmOnStart = false;
            var rt = new RenderTexture(cell, cell, 0, RenderTextureFormat.ARGBFloat) { enableRandomWrite = true };
            rt.Create();
            var read = new Texture2D(cell, cell, TextureFormat.RGBAFloat, false, true);
            var rtF = new RenderTexture(cell, cell, 0, RenderTextureFormat.RGFloat) { enableRandomWrite = true };
            rtF.Create();
            var readF = new Texture2D(cell, cell, TextureFormat.RGFloat, false, true);
            // six-way light: the box's extinction on a grid in the card's frame, its optical depth toward each side, and the
            // light seen in each texel from each side
            var gridN = new Vector3Int(128, 128, 96);
            RenderTexture Vol(string n) { var v = new RenderTexture(gridN.x, gridN.y, 0, RenderTextureFormat.RFloat) { dimension = UnityEngine.Rendering.TextureDimension.Tex3D, volumeDepth = gridN.z, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = n }; v.Create(); return v; }
            var vDens = Vol("BakeDens");
            var vTau = new[] { Vol("TUp"), Vol("TUn"), Vol("TVp"), Vol("TVn"), Vol("TWp"), Vol("TWn") };
            string[] tauRW = { "_TUp", "_TUn", "_TVp", "_TVn", "_TWp", "_TWn" }, tauR = { "_RUp", "_RUn", "_RVp", "_RVn", "_RWp", "_RWn" };
            var rtL0 = new RenderTexture(cell, cell, 0, RenderTextureFormat.ARGBFloat) { enableRandomWrite = true }; rtL0.Create();
            var rtL1 = new RenderTexture(cell, cell, 0, RenderTextureFormat.ARGBFloat) { enableRandomWrite = true }; rtL1.Create();
            var flow = new Vector2[cell * cell]; var has = new bool[cell * cell]; var tmpF = new Vector2[cell * cell]; var tmpH = new bool[cell * cell];
            string report; var stats = new System.Text.StringBuilder();
            GroundBurstSim burst = null;
            try
            {
                Physics.SyncTransforms();
                // one frame of one part: project the simulation's box into its flipbook cell (fr: the part's frame)
                void Shoot((float t, int part, int frame) s, Matrix4x4 fr)
                {
                        var p = parts[s.part];
                        bool top = p.sideOf >= 0, endOn = p.endOf >= 0;
                        Vector3 o = fr.MultiplyPoint(p.centre), U = fr.MultiplyVector(endOn ? Vector3.back : Vector3.right).normalized * p.half,
                                V = fr.MultiplyVector(top ? Vector3.forward : Vector3.up).normalized * p.halfV,
                                W = fr.MultiplyVector(top ? Vector3.down : endOn ? Vector3.right : Vector3.forward).normalized * p.depth;
                        if (p.burst) { BindBurst(cs, k, burst); BindBurst(cs, kDens, burst); } else { Bind(cs, k, sim); Bind(cs, kDens, sim); }
                        cs.SetInt("_Mode", p.mode);
                        cs.SetVector("_Origin", o); cs.SetVector("_AxisU", U); cs.SetVector("_AxisV", V); cs.SetVector("_AxisW", W);
                        cs.SetInt("_Steps", 192); cs.SetInt("_Res", cell);
                        // six-way light: extinction on the grid, then swept along each axis both ways
                        cs.SetInts("_GridN", gridN.x, gridN.y, gridN.z);
                        cs.SetFloat("_K", p.k);
                        cs.SetTexture(kDens, "_Dens", vDens);
                        cs.Dispatch(kDens, (gridN.x + 3) / 4, (gridN.y + 3) / 4, (gridN.z + 3) / 4);
                        foreach (var ks in new[] { kSU, kSV, kSW })
                        {
                            cs.SetTexture(ks, "_Dens", vDens);
                            for (int ti = 0; ti < 6; ti++) cs.SetTexture(ks, tauRW[ti], vTau[ti]);
                        }
                        cs.Dispatch(kSU, (gridN.y + 7) / 8, (gridN.z + 7) / 8, 1);
                        cs.Dispatch(kSV, (gridN.x + 7) / 8, (gridN.z + 7) / 8, 1);
                        cs.Dispatch(kSW, (gridN.x + 7) / 8, (gridN.y + 7) / 8, 1);
                        for (int ti = 0; ti < 6; ti++) cs.SetTexture(k, tauR[ti], vTau[ti]);
                        cs.SetInt("_Light", 1);
                        cs.SetTexture(k, "_OutL0", rtL0); cs.SetTexture(k, "_OutL1", rtL1);
                        cs.SetTexture(k, "_Out", rt);
                        cs.SetTexture(k, "_OutFlow", rtF);
                        cs.SetVector("_FlowU", U.normalized / (2f * p.half)); cs.SetVector("_FlowV", V.normalized / (2f * p.halfV));
                        cs.Dispatch(k, (cell + 7) / 8, (cell + 7) / 8, 1);
                        RenderTexture.active = rt; read.ReadPixels(new Rect(0, 0, cell, cell), 0, 0); read.Apply(); RenderTexture.active = null;
                        RenderTexture.active = rtF; readF.ReadPixels(new Rect(0, 0, cell, cell), 0, 0); readF.Apply(); RenderTexture.active = null;
                        var px = read.GetPixels();
                        var pf = readF.GetPixels();
                        RenderTexture.active = rtL0; read.ReadPixels(new Rect(0, 0, cell, cell), 0, 0); read.Apply(); RenderTexture.active = null;
                        var pl0 = read.GetPixels();
                        RenderTexture.active = rtL1; read.ReadPixels(new Rect(0, 0, cell, cell), 0, 0); read.Apply(); RenderTexture.active = null;
                        var pl1 = read.GetPixels();
                        // motion to the next frame (card uv): velocity x the time between the frames, where the gas is seen
                        float dtNext = s.frame < frames - 1 ? p.Time(s.frame + 1, frames) - s.t : s.t - p.Time(s.frame - 1, frames);
                        for (int q = 0; q < cell * cell; q++)
                        {
                            has[q] = 1f - Mathf.Exp(-p.k * px[q].a) > 0.02f;
                            flow[q] = has[q] ? new Vector2(pf[q].r, pf[q].g) * dtNext : Vector2.zero;
                        }
                        // empty parts take the nearest motion (the edge the gas moves into must slide too)
                        for (int it = 0; it < 24; it++)
                        {
                            bool any = false;
                            for (int y = 0; y < cell; y++)
                                for (int x = 0; x < cell; x++)
                                {
                                    int q = y * cell + x;
                                    tmpF[q] = flow[q]; tmpH[q] = has[q];
                                    if (has[q]) continue;
                                    Vector2 sum = Vector2.zero; int n = 0;
                                    if (x > 0 && has[q - 1]) { sum += flow[q - 1]; n++; }
                                    if (x < cell - 1 && has[q + 1]) { sum += flow[q + 1]; n++; }
                                    if (y > 0 && has[q - cell]) { sum += flow[q - cell]; n++; }
                                    if (y < cell - 1 && has[q + cell]) { sum += flow[q + cell]; n++; }
                                    if (n > 0) { tmpF[q] = sum / n; tmpH[q] = true; any = true; }
                                }
                            (flow, tmpF) = (tmpF, flow); (has, tmpH) = (tmpH, has);
                            if (!any) break;
                        }
                        int fx = s.frame % F, fy = s.frame / F;
                        {   // stats: the thickest optical depth near the ground (lowest fifth of the box) and above it; the largest motion
                            float lo = 0f, hi = 0f, mv = 0f;
                            for (int y = 0; y < cell; y++) for (int x = 0; x < cell; x++) { float a = px[y * cell + x].a; if (y < cell / 5) lo = Mathf.Max(lo, a); else hi = Mathf.Max(hi, a); mv = Mathf.Max(mv, flow[y * cell + x].magnitude); }
                            stats.AppendLine($"{p.name} f{s.frame} t={s.t:F3}: tau low {lo:F2} high {hi:F2}, motion to next frame up to {mv:F3} of the card");
                        }
                        // the motion at half size, 8 bit each way (+-FlowRange of the card)
                        for (int y = 0; y < hc; y++)
                            for (int x = 0; x < hc; x++)
                            {
                                Vector2 m = (flow[(2 * y) * cell + 2 * x] + flow[(2 * y) * cell + 2 * x + 1] + flow[(2 * y + 1) * cell + 2 * x] + flow[(2 * y + 1) * cell + 2 * x + 1]) * 0.25f;
                                m = m / FlashAtlas.FlowRange * 0.5f + new Vector2(0.5f, 0.5f);
                                C[s.part][(fy * hc + y) * NC + fx * hc + x] = new Color32((byte)(Mathf.Clamp01(m.x) * 255f + 0.5f), (byte)(Mathf.Clamp01(m.y) * 255f + 0.5f), 0, 255);
                            }
                        for (int y = 0; y < cell; y++)
                            for (int x = 0; x < cell; x++)
                            {
                                var c = px[y * cell + x];
                                float K = p.k;
                                // coverage from the scaled optical depth (a): the thick middle keeps its shape instead of going flat
                                float Cv(int xx, int yy) => 1f - Mathf.Exp(-K * px[Mathf.Clamp(yy, 0, cell - 1) * cell + Mathf.Clamp(xx, 0, cell - 1)].a);
                                // keep the cell's border empty (no seams between frames)
                                float edge = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.72f, 1f, Mathf.Max(Mathf.Abs((x + 0.5f) / cell * 2 - 1), Mathf.Abs((y + 0.5f) / cell * 2 - 1))));
                                float cov = Mathf.Clamp01(1f - Mathf.Exp(-K * c.a)) * edge;
                                var n = new Vector3(-(Cv(x + 1, y) - Cv(x - 1, y)) * 3f, -(Cv(x, y + 1) - Cv(x, y - 1)) * 3f, 1f).normalized;
                                int idx = (fy * cell + y) * N + fx * cell + x;
                                A[s.part][idx] = new Color32((byte)(cov * 255), (byte)(Mathf.Clamp01(c.g) * 255), (byte)(Mathf.Clamp01(c.b) * 255), 255);
                                nrm[y * cell + x] = new Vector2(n.x, n.y);
                            }
                        // the six-way light at half size
                        for (int y = 0; y < hc; y++)
                            for (int x = 0; x < hc; x++)
                            {
                                int q0 = (2 * y) * cell + 2 * x, q1 = q0 + 1, q2 = q0 + cell, q3 = q2 + 1;
                                Color l0 = (pl0[q0] + pl0[q1] + pl0[q2] + pl0[q3]) * 0.25f, l1 = (pl1[q0] + pl1[q1] + pl1[q2] + pl1[q3]) * 0.25f;
                                int hi = (fy * hc + y) * NC + fx * hc + x;
                                D[s.part][hi] = new Color32((byte)(Mathf.Clamp01(l0.r) * 255f + 0.5f), (byte)(Mathf.Clamp01(l0.g) * 255f + 0.5f), (byte)(Mathf.Clamp01(l0.b) * 255f + 0.5f), 255);
                                E[s.part][hi] = new Color32((byte)(Mathf.Clamp01(l1.r) * 255f + 0.5f), (byte)(Mathf.Clamp01(l1.g) * 255f + 0.5f), (byte)(Mathf.Clamp01(l1.b) * 255f + 0.5f), 255);
                            }
                        // the normal at half size
                        for (int y = 0; y < hc; y++)
                            for (int x = 0; x < hc; x++)
                            {
                                Vector2 nn = (nrm[(2 * y) * cell + 2 * x] + nrm[(2 * y) * cell + 2 * x + 1] + nrm[(2 * y + 1) * cell + 2 * x] + nrm[(2 * y + 1) * cell + 2 * x + 1]) * 0.25f;
                                B[s.part][(fy * hc + y) * NC + fx * hc + x] = new Color32((byte)((nn.x * 0.5f + 0.5f) * 255), (byte)((nn.y * 0.5f + 0.5f) * 255), 255, 255);
                            }
                }
                sim.Fire();
                var shots = new List<(float t, int part, int frame)>();
                for (int i = 0; i < parts.Length; i++) if (!parts[i].burst) for (int f = 0; f < frames; f++) shots.Add((parts[i].Time(f, frames), i, f));
                shots.Sort((a, b) => a.t.CompareTo(b.t));
                foreach (var s in shots)
                {
                    while (s.t - sim.Time > 1e-5f) sim.Advance(Mathf.Min(s.t - sim.Time, 1f / 120f));
                    Shoot(s, sim.FireFrame);
                }
                // the ground burst: its own simulation, burst on the ground at the origin (the gun's grids freed first)
                sim.enabled = false;
                burst = new GroundBurstSim();
                ApplyOverrides(burst.p, BurstOverrides);
                burst.origin = Vector3.zero;
                burst.Fire();
                shots.Clear();
                for (int i = 0; i < parts.Length; i++) if (parts[i].burst) for (int f = 0; f < frames; f++) shots.Add((parts[i].Time(f, frames), i, f));
                shots.Sort((a, b) => a.t.CompareTo(b.t));
                foreach (var s in shots)
                {
                    while (s.t - burst.Time > 1e-5f) burst.Advance(Mathf.Min(s.t - burst.Time, 1f / 60f));
                    Shoot(s, Matrix4x4.Translate(burst.origin));
                }
                // save
                // compressed: A as BC7 (coverage, temperature, brightness), B as BC5 (the normal's x, y) - about a quarter of RGBA32
                var arrA = Compressed(A, N, TextureFormat.BC7, "BlastAtlasA");
                var arrB = Compressed(B, NC, TextureFormat.BC5, "BlastAtlasB");
                var arrC = Compressed(C, NC, TextureFormat.BC5, "BlastAtlasFlow");
                var arrD = Compressed(D, NC, TextureFormat.BC7, "BlastAtlasLight0");   // six-way: right, above, the camera's side
                var arrE = Compressed(E, NC, TextureFormat.BC7, "BlastAtlasLight1");   // left, below, behind
                var tmp = new FlashAtlas();
                tmp.SetLook(FlashAtlas.SliceFire, softness: 0.5f, translucency: 0.2f, hgG: 0.3f, selfShadow: 0.6f, rim: 0.2f, tempPower: 2.0f);
                tmp.SetLook(FlashAtlas.SliceSmoke);
                tmp.SetLook(FlashAtlas.SliceDust, hgG: 0.45f, selfShadow: 0.6f, rim: 0.4f, ambSelfShadow: 0.35f, dirAmbMin: 0.7f);   // thin light dust: little self-shadow
                for (int i = 0; i < parts.Length; i++)
                    if (parts[i].burst && parts[i].sideOf < 0)
                    {
                        if (parts[i].mode == 0) tmp.SetLook(i, tempPower: 2.2f);                                                   // thick dark products (and the fireball's glow)
                        else tmp.SetLook(i, hgG: 0.5f, selfShadow: 0.9f, rim: 0.45f, ambSelfShadow: 0.55f, dirAmbMin: 0.6f);      // soil and dust
                    }
                for (int i = 0; i < parts.Length; i++)
                    if (parts[i].sideOf >= 0 || parts[i].endOf >= 0) { int so2 = parts[i].sideOf >= 0 ? parts[i].sideOf : parts[i].endOf; tmp.light[i] = tmp.light[so2]; tmp.scatter[i] = tmp.scatter[so2]; tmp.look[i] = tmp.look[so2]; }
                var so = ScriptableObject.CreateInstance<FlashAtlasAsset>();
                so.A = arrA; so.B = arrB; so.C = arrC; so.D = arrD; so.E = arrE;
                so.sliceNames = parts.Select(p => p.name).ToArray();
                so.grid = parts.Select(pp => new Vector4(F, F, frames, pp.halfV / pp.half)).ToArray();   // w: the card's height / width
                so.timing = parts.Select(pp => new Vector4(pp.t0, pp.t1, pp.pow, pp.half)).ToArray();
                so.place = parts.Select(pp => new Vector4(pp.centre.x, pp.sideOf >= 0 ? pp.cardY : pp.centre.y, pp.burst ? 0f : 2.3f, !pp.name.StartsWith("fireball") ? 1f : 0f)).ToArray();   // the bake's muzzle is 2.3 m up; the cloud and the dust sit on the ground; the burst is on the ground
                so.top = parts.Select(pp => System.Array.FindIndex(parts, qq => qq.sideOf >= 0 && parts[qq.sideOf] == pp)).ToArray();   // each side-on slice's top-down one (-1: none)
                so.end = parts.Select(pp => System.Array.FindIndex(parts, qq => qq.endOf >= 0 && parts[qq.endOf] == pp)).ToArray();   // ... and its end-on one
                so.light = tmp.light.Take(parts.Length).ToArray(); so.scatter = tmp.scatter.Take(parts.Length).ToArray(); so.look = tmp.look.Take(parts.Length).ToArray();
                so.notes = "baked " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " from MuzzleBlastSim (cinematic grids, no tank, no wind), " + cell + " px cells; " +
                           string.Join("; ", parts.Select(p => $"{p.name}: {p.t0:F3}-{p.t1:F2} s, box {p.half * 2:F0} m"));
                if (AssetDatabase.LoadAssetAtPath<Object>(assetPath)) AssetDatabase.DeleteAsset(assetPath);
                AssetDatabase.CreateAsset(so, assetPath);
                AssetDatabase.AddObjectToAsset(arrA, so);
                AssetDatabase.AddObjectToAsset(arrB, so);
                AssetDatabase.AddObjectToAsset(arrC, so);
                AssetDatabase.AddObjectToAsset(arrD, so);
                AssetDatabase.AddObjectToAsset(arrE, so);
                AssetDatabase.SaveAssets();
                FlashAtlas.ResetDefault();
                if (previewDir != null)
                {
                    Directory.CreateDirectory(previewDir);
                    for (int i = 0; i < parts.Length; i++)
                    {
                        var t = new Texture2D(N, N, TextureFormat.RGBA32, false);
                        // preview: coverage as grey, temperature as orange on top
                        var pv = A[i].Select(c => new Color32((byte)Mathf.Min(255, c.r + c.g), (byte)Mathf.Min(255, c.r + c.g / 2), (byte)c.r, 255)).ToArray();
                        t.SetPixels32(pv); t.Apply();
                        File.WriteAllBytes(Path.Combine(previewDir, $"slice{i}_{parts[i].name.Replace(' ', '_')}.png"), t.EncodeToPNG());
                        Object.DestroyImmediate(t);
                        // six-way light previews (half size): light from the right / above / the camera's side, and from the left / below / behind
                        var tl = new Texture2D(NC, NC, TextureFormat.RGBA32, false);
                        tl.SetPixels32(D[i]); tl.Apply();
                        File.WriteAllBytes(Path.Combine(previewDir, $"slice{i}_{parts[i].name.Replace(' ', '_')}_light0.png"), tl.EncodeToPNG());
                        tl.SetPixels32(E[i]); tl.Apply();
                        File.WriteAllBytes(Path.Combine(previewDir, $"slice{i}_{parts[i].name.Replace(' ', '_')}_light1.png"), tl.EncodeToPNG());
                        Object.DestroyImmediate(tl);
                    }
                }
                report = $"baked {parts.Length} slices of {frames} frames ({N} px) to {assetPath}\n" + stats;
            }
            finally
            {
                rt.Release(); Object.DestroyImmediate(rt); Object.DestroyImmediate(read);
                rtF.Release(); Object.DestroyImmediate(rtF); Object.DestroyImmediate(readF);
                rtL0.Release(); Object.DestroyImmediate(rtL0); rtL1.Release(); Object.DestroyImmediate(rtL1);
                vDens.Release(); Object.DestroyImmediate(vDens);
                foreach (var v in vTau) { v.Release(); Object.DestroyImmediate(v); }
                Object.DestroyImmediate(root);
                burst?.Release();
            }
            return report;
        }

        static Texture2DArray Compressed(Color32[][] slices, int n, TextureFormat fmt, string name)
        {
            int mips = Mathf.FloorToInt(Mathf.Log(n / 12f, 2f)) + 1;   // down to 12 px: every level a whole number of 4x4 blocks
            var arr = new Texture2DArray(n, n, slices.Length, fmt, mips, true) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
            for (int i = 0; i < slices.Length; i++)
            {
                var t = new Texture2D(n, n, TextureFormat.RGBA32, mips, true);
                t.SetPixels32(slices[i]); t.Apply(true, false);
                EditorUtility.CompressTexture(t, fmt, TextureCompressionQuality.Best);
                if (t.format != fmt) throw new System.InvalidOperationException($"{name}: {n} px did not compress to {fmt} (needs a power of two)");   // it fails silently otherwise
                for (int m = 0; m < t.mipmapCount; m++) arr.SetPixelData(t.GetPixelData<byte>(m), m, i);
                Object.DestroyImmediate(t);
            }
            arr.Apply(false, false);
            return arr;
        }

        static void Bind(ComputeShader cs, int k, MuzzleBlastSim sim)
        {
            var a = sim.ViewA; var b = sim.ViewB; var c = sim.ViewC; var d = sim.ViewD;
            var dummy = Texture3DDummy();
            cs.SetTexture(k, "_SA", a.valid ? (Texture)a.s : dummy); cs.SetMatrix("_W2UA", a.worldToUvw);
            cs.SetTexture(k, "_SB", b.valid ? (Texture)b.s : dummy); cs.SetMatrix("_W2UB", b.worldToUvw);
            cs.SetTexture(k, "_SC", c.valid ? (Texture)c.s : dummy); cs.SetMatrix("_W2UC", c.worldToUvw);
            cs.SetTexture(k, "_SD", d.valid ? (Texture)d.s : dummy); cs.SetMatrix("_W2UD", d.worldToUvw);
            cs.SetVector("_Use", new Vector4(a.valid ? 1 : 0, b.valid ? 1 : 0, c.valid ? 1 : 0, d.valid ? 1 : 0));
            cs.SetTexture(k, "_VA", a.valid ? (Texture)a.v : dummy); cs.SetMatrix("_RA", a.toWorld);
            cs.SetTexture(k, "_VB", b.valid ? (Texture)b.v : dummy); cs.SetMatrix("_RB", b.toWorld);
            cs.SetTexture(k, "_VC", c.valid ? (Texture)c.v : dummy); cs.SetMatrix("_RC", c.toWorld);
            cs.SetTexture(k, "_VD", d.valid ? (Texture)d.v : dummy); cs.SetMatrix("_RD", d.toWorld);
            cs.SetVector("_Look", sim.BakeLook);
            cs.SetFloat("_DustSigma", sim.BakeDustSigma);
        }

        static void BindBurst(ComputeShader cs, int k, GroundBurstSim b)
        {
            var dummy = Texture3DDummy();
            var w2u = b.WorldToUvw;
            cs.SetTexture(k, "_SA", b.S); cs.SetMatrix("_W2UA", w2u);
            cs.SetTexture(k, "_SB", dummy); cs.SetTexture(k, "_SC", dummy);
            cs.SetTexture(k, "_SD", b.D); cs.SetMatrix("_W2UD", w2u);
            cs.SetVector("_Use", new Vector4(1, 0, 0, 1));
            cs.SetTexture(k, "_VA", b.V); cs.SetMatrix("_RA", Matrix4x4.identity);
            cs.SetTexture(k, "_VB", dummy); cs.SetTexture(k, "_VC", dummy);
            cs.SetTexture(k, "_VD", b.V); cs.SetMatrix("_RD", Matrix4x4.identity);
            cs.SetVector("_Look", new Vector4(b.p.sigmaProducts, 1f, b.p.sigmaProducts * 3f, 3f));
            cs.SetFloat("_DustSigma", b.p.sigmaFine);
        }

        static void ApplyOverrides(object o, string kv)
        {
            if (string.IsNullOrEmpty(kv)) return;
            foreach (var part in kv.Split(','))
            {
                var q = part.Split('=');
                if (q.Length != 2) continue;
                var f = o.GetType().GetField(q[0].Trim());
                if (f == null) { Debug.LogWarning("burst: unknown param " + q[0]); continue; }
                if (f.FieldType == typeof(float)) f.SetValue(o, float.Parse(q[1], System.Globalization.CultureInfo.InvariantCulture));
                else if (f.FieldType == typeof(int)) f.SetValue(o, int.Parse(q[1], System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        static Texture3D dummy3D;
        static Texture3D Texture3DDummy()
        {
            if (dummy3D) return dummy3D;
            dummy3D = new Texture3D(1, 1, 1, TextureFormat.RGBAHalf, false) { hideFlags = HideFlags.DontSave };
            dummy3D.SetPixel(0, 0, 0, Color.clear); dummy3D.Apply();
            return dummy3D;
        }
    }
}
