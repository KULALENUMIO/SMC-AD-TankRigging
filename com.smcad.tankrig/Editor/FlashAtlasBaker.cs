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
// Then bursts in the air (nothing under them: an armour hit's cloud must not be cut off flat at the bottom), each its own
// GroundBurstSim lifted to the middle of its grid, no crater, skirt or clods: two dust puffs (cold, white: the run-time
// colours them - the dust and paint knocked off a hull) and a dark soot burst (a shaped charge on armour).
// Then the flame blown out of a burning wreck's gun (FireFX torch): a steady jet out of a bore in the fire volume's own
// simulation (GroundBurstSim run as FireVolume runs it, one plume, no wind), side-on, from above and along the bore, as a
// loop - frames from two stretches of the steady jet one period apart, cross-faded (frame k: k/n of the first and the rest
// of the second), so the last frame runs on into the first.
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
            public int cfg;                                // burst: which simulation (0 the ground burst, 1.. the bursts in the air: Configure)
            public float srcY;                             // burst in the air: the source's height in the grid (the card is placed against it)
            public Vector3 centre; public float half, halfV, depth;   // in the firing frame (x down the bore, y up, z across), m; halfV: the box's half height
            public float k = 1f;                           // optical depth scale: keeps the thick middle from going flat white
            public float t0, t1, pow;                      // frame k at t0 + (t1 - t0) (k/15)^pow
            public int sideOf = -1;                        // >= 0: the same part seen from straight above (U down the bore, V across, W down
                                                           //       through the box); halfV is then the half width across, depth the half height
            public float cardY;                            // seen from above: the height the flat card lies at (firing frame, m)
            public int endOf = -1;                         // >= 0: the same part seen along the bore (U across, V up, W down the bore);
                                                           //       half is then the half width across, depth the half length along
            public float srcX;                             // the source's place along the card's direction (the torch: its muzzle)
            public float loopT;                            // > 0: a loop of this period (s): frames t0 + k loopT / n, cross-faded with the next period's
            public int loopOf = -1;                        // >= 0: the next period of that loop (merged into it, then dropped)
            public Vector4 look;                           // != 0: the projection's look (smoke sigma, gamma, flame sigma, heat range)
            public float Time(int k, int n) => loopT > 0f ? t0 + loopT * k / n : t0 + (t1 - t0) * Mathf.Pow(k / (n - 1f), pow);
        }

        // the burst's grid box (GroundBurstParams defaults: 192 x 224 x 192 at 0.18 m)
        const float BurstHalf = 17.28f, BurstH = 40.32f;
        /// <summary>The ground-burst simulation's settings for the bake ("key=value,..." overrides, tests).</summary>
        public static string BurstOverrides = "";
        /// <summary>Tests: bake only the bursts in the air (to look at them; never to AssetPath).</summary>
        public static bool OnlyAirborne;
        /// <summary>Bake only the gun's torch (to look at it, or to append it).</summary>
        public static bool OnlyTorch;

        // the torch: the grid (cfg 5) and the jet in it (grid frame: floor at 0, centred in x / z; the jet along +x)
        const float TorchCell = 0.04f, TorchL = 18.6f, TorchH = 11f, TorchW = 7.6f;
        const float TorchX = -6.7f, TorchY = 3.6f;   // the muzzle
        // (the flame reaches about FireFX.TorchReach: the run time scales the cards by the reach wanted over it)
        /// <summary>The torch's source: gas leaving the muzzle at 50 m/s (a narrow, hard jet), burning for 3.6 s as it mixes (FireVolume's jet, faster: out of a bore; the propellant's gas burns on in the air).</summary>
        static BurstPlume TorchPlume()
        {
            const float speed = 50f, radius = 0.15f;
            return new BurstPlume
            {
                pos = new Vector3(TorchX, TorchY, 0f), radius = radius, dir = Vector3.right, speed = speed, flicker = 0.5f,
                fuel = 3.6f, temp = 0f,   // (the jet slows as it mixes: burning this long it reaches about FireFX.TorchReach)
                rate = 0.4f * speed / radius,   // (FireVolume: smokeDensity x speed / radius)
                soot = 0.12f,                   // the propellant's smoke: white-grey
            };
        }

        // the bursts in the air: grid sizes and the source's height
        const float DustH = 9.5f, SootH = 13f, WispH = 6.5f;
        /// <summary>Slices of earlier bakes in the air that the append removes (replaced by others).</summary>
        static readonly string[] Retired = { "hit dust", "hit dust lean", "hit dust top", "hit dust lean top" };
        /// <summary>The bursts in the air (cfg 1..): their simulations' settings.</summary>
        static void Configure(GroundBurstParams p, int cfg)
        {
            p.ejecta = false; p.surgeRate = 0f; p.clods = 0; p.clodAmount = 0f; p.groundSeal = true;
            p.charges = new List<BurstCharge>();
            // the clamped MacCormack step makes gas where it flows along the grid's axes (the mass grew 20-60x over the bake):
            // the lumps thrown along an axis kept swelling into a '+' of streaks, and the cloud overflowed its box (straight
            // cuts). The plain fallback keeps the mass; a little drag stops the throw, so the lumps that happen to travel
            // along an axis (less smeared by the grid) do not run on; more turbulence and vorticity keep it billowing
            p.mcRevert = true; p.drag = 1f;
            // one charge expanding on a grid comes out with the grid's axes in it (a cross): a cluster of small charges, each a
            // little off the middle, a moment apart and thrown its own way, gives the lumps of a real cloud
            // balanced: the charges in opposite pairs (the cloud's lumps all round, not a lopsided one leaning one way)
            void Cluster(int n, float spread, Vector3 dir, float cone, float push, int seed, bool balanced = false)
            {
                var rng = new System.Random(seed);
                float R() => (float)rng.NextDouble();
                float total = 0f; var sh = new float[n];
                for (int i = 0; i < n; i++) { sh[i] = 0.3f + 1.4f * R(); total += sh[i]; }
                Vector3 po = Vector3.zero, pd = Vector3.up;
                for (int i = 0; i < n; i++)
                {
                    Vector3 o = Random3(R) * spread;
                    Vector3 d = Vector3.Slerp(dir.normalized, Random3(R).normalized, cone).normalized;
                    if (balanced && (i & 1) == 1) { o = -po + Random3(R) * spread * 0.25f; d = Vector3.Slerp(-pd, Random3(R).normalized, 0.25f).normalized; }
                    po = o; pd = d;
                    p.charges.Add(new BurstCharge { offset = o + d * spread * 0.5f, delay = 0.0045f * R() * R(), share = sh[i] / total, jet = d * push * (0.5f + R()) });
                }
            }
            switch (cfg)
            {
                // (the puffs are thrown out evenly all round and hardly buoyant: the run-time throws each card off the plate
                //  its own way - a puff baked rising or leaning carried that bias into every hit, seen from any side)
                case 1:   // dust puff: cold, pale, lumpy, billowing out all round
                    p.res = new Vector3Int(240, 240, 240); p.cell = 0.09f; p.burstHeight = DustH; p.sponge = 1.2f;
                    p.chargeKg = 0.35f; p.prodTemp = 0.06f; p.soot = 0f; p.prodDensity = 1.25f; p.turbulence = 20f; p.turbSize = 2.8f; p.vorticity = 1.6f;
                    Cluster(16, 0.5f, Vector3.up, 1f, 1500f, 11, balanced: true);
                    break;
                case 2:   // dust puff, broken: more, smaller lumps and torn edges
                    p.res = new Vector3Int(240, 240, 240); p.cell = 0.09f; p.burstHeight = DustH; p.sponge = 1.2f;
                    p.chargeKg = 0.35f; p.prodTemp = 0.04f; p.soot = 0f; p.prodDensity = 2f; p.turbulence = 18f; p.turbSize = 2.6f; p.vorticity = 1.8f;
                    Cluster(18, 0.65f, Vector3.up, 1f, 1400f, 23, balanced: true);
                    break;
                case 3:   // soot burst: a shaped charge's products, hot (glowing at first) and black, a ball that rises slowly
                    p.res = new Vector3Int(288, 288, 288); p.cell = 0.12f; p.burstHeight = SootH; p.sponge = 1.5f;
                    p.chargeKg = 1f; p.soot = 0.95f; p.prodDensity = 1.8f; p.prodTemp = 0.7f; p.turbulence = 20f; p.turbSize = 3.2f; p.vorticity = 1.6f;
                    Cluster(16, 0.55f, Vector3.up, 1f, 1400f, 37, balanced: true);
                    break;
                case 5:   // the gun's torch: the fire volume's settings (FireVolume.Begin), a jet out of a bore, no wind
                    p.res = new Vector3Int(R8(TorchL), R8(TorchH), R8(TorchW)); p.cell = TorchCell;
                    p.chargeKg = 1f; p.burst = false; p.dust = false; p.burstHeight = 0f; p.burstOffset = Vector2.zero;
                    p.wind = Vector3.zero; p.airDrag = 0f; p.windAlpha = 0.15f;   // (no wind to lean on: the drag toward it only braked the jet)
                    p.buoyancy = 3.2f; p.vorticity = 1.5f; p.turbulence = 4f; p.turbSize = 0.7f; p.drag = 0.15f;   // (a hard jet: it mixes slowly, a long straight core)
                    p.heatStuff = 1f; p.cool = 0.05f; p.coolHot = 3f; p.coolHotFrom = 0.7f; p.burnTemp = 4.5f; p.burnSmoke = 1f;
                    p.sponge = 1.2f; p.spongeShape = 1f;
                    p.sootMass = false;   // (the projection reads the soot as a share)
                    p.restRelax = 0.5f; p.warmStart = true; p.pressureCascade = false; p.groundSeal = true;
                    p.maccormack = true; p.fireMaxSpeed = 56f; p.jacobi = 30; p.cfl = 4f; p.maxDt = 1f / 60f;
                    break;
                case 4:   // wisp: a small, thin, torn puff (scraped paint and metal vapour; the trail of a ricochet)
                    p.res = new Vector3Int(192, 192, 192); p.cell = 0.07f; p.burstHeight = WispH; p.sponge = 0.9f;
                    p.chargeKg = 0.12f; p.prodTemp = 0.04f; p.soot = 0.2f; p.prodDensity = 2.4f; p.turbulence = 14f; p.turbSize = 2.2f; p.vorticity = 1.8f;
                    Cluster(20, 0.45f, Vector3.up, 1f, 900f, 51, balanced: true);
                    break;
            }
        }
        static int R8(float m) => Mathf.Max(8, Mathf.CeilToInt(m / TorchCell / 8f) * 8);

        static Part[] Torch(int at)
        {
            // the card: from 2.5 m behind the muzzle (its outer 14 % stays empty) to 15.5 m out; 2 m above it in the middle
            // (the jet curls up as it burns out); a 64-frame loop at 20 frames a second
            const float half = 9f, halfV = 5.4f, period = 3.2f, ts = 4f;
            // FireVolume's sigma, gamma, flameSigma; a wider heat range (FireVolume 2.4: the whole flame saturated white on the
            // card) - white only in its core, yellow to orange as it cools
            var look = new Vector4(2.4f, 1f, 2.5f, 4.5f);
            Vector3 c = new Vector3(TorchX + 6.5f, TorchY + 2f, 0f);
            return new[]
            {
                new Part { name = "gun torch", mode = 0, burst = true, cfg = 5, srcX = TorchX, srcY = TorchY, centre = c, half = half, halfV = halfV, depth = TorchW * 0.5f, t0 = ts, t1 = ts + period * 63f / 64f, pow = 1f, loopT = period, k = 0.5f, look = look },
                new Part { name = "gun torch top", mode = 0, burst = true, cfg = 5, srcX = TorchX, srcY = TorchY, centre = c, half = half, halfV = TorchW * 0.5f, depth = halfV, t0 = ts, t1 = ts + period * 63f / 64f, pow = 1f, loopT = period, k = 0.5f, look = look, sideOf = at + 0, cardY = TorchY + 0.6f },
                new Part { name = "gun torch end", mode = 0, burst = true, cfg = 5, srcX = TorchX, srcY = TorchY, centre = c, half = TorchW * 0.5f, halfV = halfV, depth = half, t0 = ts, t1 = ts + period * 63f / 64f, pow = 1f, loopT = period, k = 0.5f, look = look, endOf = at + 0 },
            };
        }

        static Vector3 Random3(System.Func<float> R)
        {
            Vector3 v;
            do v = new Vector3(R() * 2f - 1f, R() * 2f - 1f, R() * 2f - 1f); while (v.sqrMagnitude > 1f || v.sqrMagnitude < 1e-4f);
            return v;
        }

        static Part[] Airborne(int at)
        {
            // (sideOf indices are in this list: shifted by 'at', where it starts in the whole list)
            return new[]
            {
                // (boxes round the source; the top-down ones are drawn facing the camera at the same centre, so cardY = centre)
                new Part { name = "hit puff", mode = 0, burst = true, cfg = 1, srcY = DustH, centre = new Vector3(0f, DustH + 0.5f, 0f), half = 9.5f, halfV = 9.5f, depth = 9.5f, t0 = 0.003f, t1 = 7f, pow = 2.4f, k = 0.55f },
                new Part { name = "hit puff b", mode = 0, burst = true, cfg = 2, srcY = DustH, centre = new Vector3(0f, DustH + 0.5f, 0f), half = 9.5f, halfV = 9.5f, depth = 9.5f, t0 = 0.003f, t1 = 7f, pow = 2.4f, k = 0.55f },
                new Part { name = "soot burst", mode = 0, burst = true, cfg = 3, srcY = SootH, centre = new Vector3(0f, SootH + 3f, 0f), half = 16f, halfV = 16f, depth = 16f, t0 = 0.003f, t1 = 8f, pow = 2.4f, k = 2.2f },
                new Part { name = "hit wisp", mode = 0, burst = true, cfg = 4, srcY = WispH, centre = new Vector3(0f, WispH + 0.3f, 0f), half = 6.2f, halfV = 6.2f, depth = 6.2f, t0 = 0.002f, t1 = 3.5f, pow = 2.4f, k = 0.8f },
                new Part { name = "hit puff top", mode = 0, burst = true, cfg = 1, srcY = DustH, centre = new Vector3(0f, DustH + 0.5f, 0f), half = 9.5f, halfV = 9.5f, depth = 9.5f, t0 = 0.003f, t1 = 7f, pow = 2.4f, k = 0.5f, sideOf = at + 0, cardY = DustH + 0.5f },
                new Part { name = "hit puff b top", mode = 0, burst = true, cfg = 2, srcY = DustH, centre = new Vector3(0f, DustH + 0.5f, 0f), half = 9.5f, halfV = 9.5f, depth = 9.5f, t0 = 0.003f, t1 = 7f, pow = 2.4f, k = 0.5f, sideOf = at + 1, cardY = DustH + 0.5f },
                new Part { name = "soot burst top", mode = 0, burst = true, cfg = 3, srcY = SootH, centre = new Vector3(0f, SootH + 3f, 0f), half = 16f, halfV = 16f, depth = 16f, t0 = 0.003f, t1 = 8f, pow = 2.4f, k = 2.0f, sideOf = at + 2, cardY = SootH + 3f },
                new Part { name = "hit wisp top", mode = 0, burst = true, cfg = 4, srcY = WispH, centre = new Vector3(0f, WispH + 0.3f, 0f), half = 6.2f, halfV = 6.2f, depth = 6.2f, t0 = 0.002f, t1 = 3.5f, pow = 2.4f, k = 0.7f, sideOf = at + 3, cardY = WispH + 0.3f },
            };
        }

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
            parts = OnlyAirborne ? Airborne(0) : OnlyTorch ? Torch(0) : parts.Concat(Airborne(parts.Length)).ToArray();
            if (!OnlyAirborne && !OnlyTorch) parts = parts.Concat(Torch(parts.Length)).ToArray();
            // loops: each also shot one period later (merged into it after, then dropped)
            int shown = parts.Length;
            parts = parts.Concat(parts.Select((pp, i) => (pp, i)).Where(x => x.pp.loopT > 0f).Select(x => new Part
            {
                name = x.pp.name + " #2", mode = x.pp.mode, burst = x.pp.burst, cfg = x.pp.cfg, srcX = x.pp.srcX, srcY = x.pp.srcY, centre = x.pp.centre,
                half = x.pp.half, halfV = x.pp.halfV, depth = x.pp.depth, k = x.pp.k, t0 = x.pp.t0 + x.pp.loopT, t1 = x.pp.t1 + x.pp.loopT, pow = x.pp.pow,
                sideOf = x.pp.sideOf, cardY = x.pp.cardY, endOf = x.pp.endOf, loopT = x.pp.loopT, look = x.pp.look, loopOf = x.i,
            })).ToArray();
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
                        if (p.look != Vector4.zero) cs.SetVector("_Look", p.look);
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
                if (!OnlyAirborne) {
                for (int i = 0; i < parts.Length; i++) if (!parts[i].burst) for (int f = 0; f < frames; f++) shots.Add((parts[i].Time(f, frames), i, f));
                shots.Sort((a, b) => a.t.CompareTo(b.t));
                foreach (var s in shots)
                {
                    while (s.t - sim.Time > 1e-5f) sim.Advance(Mathf.Min(s.t - sim.Time, 1f / 120f));
                    Shoot(s, sim.FireFrame);
                }
                }
                // the bursts: each its own simulation (the gun's grids freed first) - the ground burst at the origin, then the
                // ones in the air
                sim.enabled = false;
                foreach (int cfg in parts.Where(pp => pp.burst).Select(pp => pp.cfg).Distinct().OrderBy(c => c))
                {
                    burst?.Release();
                    burst = new GroundBurstSim();
                    if (cfg == 0) ApplyOverrides(burst.p, BurstOverrides); else Configure(burst.p, cfg);
                    burst.origin = Vector3.zero;
                    burst.Fire();
                    if (cfg == 5) burst.SetPlumes(new List<BurstPlume> { TorchPlume() });
                    shots.Clear();
                    for (int i = 0; i < parts.Length; i++) if (parts[i].burst && parts[i].cfg == cfg) for (int f = 0; f < frames; f++) shots.Add((parts[i].Time(f, frames), i, f));
                    shots.Sort((a, b) => a.t.CompareTo(b.t));
                    foreach (var s in shots)
                    {
                        while (s.t - burst.Time > 1e-5f) burst.Advance(Mathf.Min(s.t - burst.Time, 1f / 60f));
                        Shoot(s, Matrix4x4.Translate(burst.origin));
                    }
                }
                // loops: frame k = k/n of the first period + the rest of the next one (each step on runs on; the last into the first)
                for (int h = shown; h < parts.Length; h++)
                {
                    int m = parts[h].loopOf;
                    void Mix(Color32[] dst, Color32[] src, int size, int cl)
                    {
                        for (int y = 0; y < size; y++)
                            for (int x = 0; x < size; x++)
                            {
                                int fr = (y / cl) * F + x / cl;
                                float w = fr / (float)frames;
                                int q = y * size + x;
                                dst[q] = Color32.Lerp(src[q], dst[q], w);
                            }
                    }
                    Mix(A[m], A[h], N, cell); Mix(B[m], B[h], NC, hc); Mix(C[m], C[h], NC, hc); Mix(D[m], D[h], NC, hc); Mix(E[m], E[h], NC, hc);
                }
                if (parts.Length > shown)
                {
                    parts = parts.Take(shown).ToArray();
                    A = A.Take(shown).ToArray(); B = B.Take(shown).ToArray(); C = C.Take(shown).ToArray(); D = D.Take(shown).ToArray(); E = E.Take(shown).ToArray();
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
                        if (parts[i].cfg == 5) tmp.SetLook(i, softness: 0.5f, translucency: 0.3f, hgG: 0.45f, selfShadow: 0.8f, rim: 0.35f, ambSelfShadow: 0.5f, dirAmbMin: 0.6f, tempPower: 2.0f);   // the torch: flame and pale smoke
                        else if (parts[i].cfg == 1 || parts[i].cfg == 2 || parts[i].cfg == 4) tmp.SetLook(i, hgG: 0.5f, selfShadow: 0.85f, rim: 0.45f, ambSelfShadow: 0.5f, dirAmbMin: 0.6f);   // pale dust puffs
                        else if (parts[i].mode == 0) tmp.SetLook(i, tempPower: 2.2f);                                                   // thick dark products (and the fireball's glow)
                        else tmp.SetLook(i, hgG: 0.5f, selfShadow: 0.9f, rim: 0.45f, ambSelfShadow: 0.55f, dirAmbMin: 0.6f);      // soil and dust
                    }
                for (int i = 0; i < parts.Length; i++)
                    if (parts[i].sideOf >= 0 || parts[i].endOf >= 0) { int so2 = parts[i].sideOf >= 0 ? parts[i].sideOf : parts[i].endOf; tmp.light[i] = tmp.light[so2]; tmp.scatter[i] = tmp.scatter[so2]; tmp.look[i] = tmp.look[so2]; }
                var so = ScriptableObject.CreateInstance<FlashAtlasAsset>();
                so.A = arrA; so.B = arrB; so.C = arrC; so.D = arrD; so.E = arrE;
                so.sliceNames = parts.Select(p => p.name).ToArray();
                so.grid = parts.Select(pp => new Vector4(F, F, frames, pp.halfV / pp.half)).ToArray();   // w: the card's height / width
                so.timing = parts.Select(pp => new Vector4(pp.t0, pp.t1, pp.loopT > 0f ? -pp.loopT : pp.pow, pp.half)).ToArray();   // (z < 0: a loop of that period)
                so.place = parts.Select(pp => new Vector4(pp.centre.x - pp.srcX, (pp.sideOf >= 0 ? pp.cardY : pp.centre.y) - pp.srcY, pp.burst ? 0f : 2.3f, !pp.name.StartsWith("fireball") ? 1f : 0f)).ToArray();   // (in the air: against the source)   // the bake's muzzle is 2.3 m up; the cloud and the dust sit on the ground; the burst is on the ground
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

        /// <summary>
        /// Bake only the bursts in the air and add them to the atlas at assetPath, keeping its other slices as they are (no
        /// rebake of the gun and the ground burst: their simulations may have moved on since). Slices of the same names are
        /// replaced. Batch: FlashBakeRun.Append.
        /// </summary>
        public static string AppendAirborne(string assetPath, int cell, string previewDir) => Append(assetPath, cell, previewDir, false);

        /// <summary>Bake only the gun's torch and add it to the atlas at assetPath (the same way). Batch: FlashBakeRun.AppendTorch.</summary>
        public static string AppendTorch(string assetPath, int cell, string previewDir) => Append(assetPath, cell, previewDir, true);

        static string Append(string assetPath, int cell, string previewDir, bool torch)
        {
            const string tmpPath = "Assets/__AirborneBake.asset";
            if (torch) OnlyTorch = true; else OnlyAirborne = true;
            string r;
            try { r = Bake(tmpPath, cell, previewDir); }
            finally { OnlyAirborne = false; OnlyTorch = false; }
            var old = AssetDatabase.LoadAssetAtPath<FlashAtlasAsset>(assetPath);
            var add = AssetDatabase.LoadAssetAtPath<FlashAtlasAsset>(tmpPath);
            if (!old || !add) return "append: missing " + (!old ? assetPath : tmpPath) + "\n" + r;
            if (!old.A.isReadable) return "append: the atlas's arrays are not readable";
            // the old slices to keep (any of the new names go)
            var keep = Enumerable.Range(0, old.sliceNames.Length).Where(i => !add.sliceNames.Contains(old.sliceNames[i]) && !Retired.Contains(old.sliceNames[i])).ToArray();
            int nk = keep.Length, na = add.sliceNames.Length, total = nk + na;
            if (total > FlashAtlas.MaxSlices) return $"append: {total} slices > {FlashAtlas.MaxSlices}";
            var map = new int[old.sliceNames.Length]; for (int i = 0; i < map.Length; i++) map[i] = System.Array.IndexOf(keep, i);
            Texture2DArray Merge(Texture2DArray a, Texture2DArray b)
            {
                if (a.width != b.width || a.format != b.format || a.mipmapCount != b.mipmapCount) throw new System.InvalidOperationException($"{a.name}: {a.width} {a.format} vs {b.width} {b.format}");
                var m = new Texture2DArray(a.width, a.height, total, a.format, a.mipmapCount, true) { name = a.name, wrapMode = a.wrapMode, filterMode = a.filterMode };
                for (int mip = 0; mip < a.mipmapCount; mip++)
                {
                    for (int i = 0; i < nk; i++) m.SetPixelData(a.GetPixelData<byte>(mip, keep[i]), mip, i);
                    for (int i = 0; i < na; i++) m.SetPixelData(b.GetPixelData<byte>(mip, i), mip, nk + i);
                }
                m.Apply(false, false);
                return m;
            }
            T[] Cat<T>(T[] a, T[] b) => keep.Select(i => i < a.Length ? a[i] : default).Concat(Enumerable.Range(0, na).Select(i => i < b.Length ? b[i] : default)).ToArray();
            int[] CatIdx(int[] a, int[] b) => keep.Select(i => i < a.Length && a[i] >= 0 ? map[a[i]] : -1).Concat(Enumerable.Range(0, na).Select(i => i < b.Length && b[i] >= 0 ? nk + b[i] : -1)).ToArray();
            var so = ScriptableObject.CreateInstance<FlashAtlasAsset>();
            so.A = Merge(old.A, add.A); so.B = Merge(old.B, add.B); so.C = Merge(old.C, add.C); so.D = Merge(old.D, add.D); so.E = Merge(old.E, add.E);
            so.sliceNames = Cat(old.sliceNames, add.sliceNames);
            so.grid = Cat(old.grid, add.grid); so.light = Cat(old.light, add.light); so.scatter = Cat(old.scatter, add.scatter); so.look = Cat(old.look, add.look);
            so.timing = Cat(old.timing, add.timing); so.place = Cat(old.place, add.place);
            so.top = CatIdx(old.top, add.top); so.end = CatIdx(old.end ?? new int[0], add.end ?? new int[0]);
            so.notes = old.notes + " | appended " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm") + ": " + add.notes;
            AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(so, assetPath);
            foreach (var a in new Object[] { so.A, so.B, so.C, so.D, so.E }) AssetDatabase.AddObjectToAsset(a, so);
            AssetDatabase.SaveAssets();
            AssetDatabase.DeleteAsset(tmpPath);
            FlashAtlas.ResetDefault();
            return $"appended {na} slices to {assetPath}: now {total} ({string.Join(", ", so.sliceNames)})\n" + r;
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
