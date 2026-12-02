// Where rounds land (TankBallistics.Impact) and where an explosion's fragments land: what a camera sees there, sized by
// the round itself (VFX_Research/IMPACT_FX_DESIGN.md):
//   kinetic size L = (0.3 x kinetic energy / 1 MJ)^(1/3)  - how hard it digs in (7.62 mm 0.1, APFSDS 1.2)
//   explosion size X = (explosive kg)^(1/3)              - the blast (30 mm HE 0.3, HEAT-FS 1.0, HE 1.4)
// and by what it hit: soil (the ground's colour and stones), something hard (sparks, grey dust), metal (a tank: sparks,
// a flash for a heavy hit).
//   soil      dust thrown up the ground's colour (steep: up; grazing: long and low ahead of the round), clods streaking
//             out and falling back (a little puff where the big ones land), grains, stones of the ground's material,
//             a mark of torn-up soil (a furrow when grazing)
//   explosion flash, burning gas (with heat haze), a light, an earth column, dark smoke rising, a ring of dust racing
//             out along the ground, a heavier throw of soil and stones, fragments (unseen, straight lines) that kick up
//             small puffs or sparks where they land a moment later, a scorch mark
// Particles go to the flash pass (GunFlashPass) like the gun's; stones are instanced meshes; marks are HDRP decals.
// One for the scene (Ensure), made by TankFx.
using System.Collections.Generic;
using TankRig.Sights;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace TankRig.FX
{
    /// <summary>What a round hit.</summary>
    public enum ImpactSurface { Soil, Hard, Metal }

    [AddComponentMenu("")]
    [DefaultExecutionOrder(60)]   // after TankBallistics (50): this frame's impacts are drawn this frame
    public class ImpactFX : MonoBehaviour, IFlashParticles
    {
        [Header("量（1 = 既定。写実に少し盛った量）")]
        [Tooltip("土煙・煙の量")] [Range(0f, 2f)] public float dustAmount = 1f;
        [Tooltip("土塊・砂粒・石の量")] [Range(0f, 2f)] public float debrisAmount = 1f;
        [Tooltip("爆発の大きさの倍率")] [Range(0.25f, 2f)] public float explosionScale = 1f;
        [Tooltip("秒: 榴弾の土煙が広がり終わった後も漂いながら薄れていく長さ（0 = 焼いた形が終わると薄れる。黒い煙は短いまま）")]
        [Range(0f, 30f)] public float dustLinger = 2.2f;
        [Tooltip("秒: HEAT-FS の土煙（低い盛り上がり・輪・飛び散る土煙）が漂う長さの目安")]
        [Range(0f, 30f)] public float heatDustLinger = 0.3f;
        [Tooltip("弾の運動エネルギーのうち土を動かす割合（大きいほど運動だけの着弾が大きい）")] [Range(0.05f, 1f)] public float kineticShare = 0.3f;
        [Tooltip("爆発の破片を飛ばし、地面に当たった所に小さな土の跳ね・火花を出す")] public bool fragments = true;
        [Tooltip("着弾の跡（掘り返した土・焦げ）を地面に残す（HDRP デカール）")] public bool marks = true;
        [Tooltip("爆発の光（点光源の数）")] [Range(0, 8)] public int lights = 4;
        [Tooltip("石が地面に残る時間（秒）")] public float stoneLinger = 8f;
        [Tooltip("跡が残る時間（秒、最後の 2 割で薄れる）")] public float markLife = 90f;
        public Vector3 wind = new Vector3(1.2f, 0f, 1.8f);
        [Header("上限")]
        public int maxParticles = 4000;
        public int maxStones = 1500;
        public int maxMarks = 48;
        [Tooltip("nits of the burst's fireball at full temperature (the baked burst's glow)")] public float burstGlow = 6e5f;
        /// <summary>The charge the burst flipbooks were baked for: (2.5 kg TNT)^(1/3).</summary>
        const float BakedBurstScale = 1.357f;

        static ImpactFX instance;
        /// <summary>The scene's impact effects (made on first use in play mode).</summary>
        public static ImpactFX Ensure()
        {
            if (instance) return instance;
            var go = new GameObject("Tank Rig Impacts") { hideFlags = HideFlags.DontSave };
            instance = go.AddComponent<ImpactFX>();
            return instance;
        }
        public static ImpactFX Instance => instance;

        // ---- particles
        struct Puff
        {
            public GunFlashFX.Particle p;
            public float delay, age, life;
            public Vector3 vel; public float drag, windK, rise;
            public float gravity, groundY;   // falling bits (clods, grains, sparks): gravity, and the ground they vanish into
            public bool landPuff;            // a clod that raises a little dust where it lands
            public Color albedo;
            public int slice; public float bake0, rate, opacity, fadeIn, fadeOut;   // baked cards (slice >= 0): the flipbook's clock and fades
            public float bakeEnd;            // baked cards: the shot time it stops at (and holds while it lingers)
        }
        readonly List<Puff> puffs = new List<Puff>(1024);

        // ---- stones
        struct Stone { public Vector3 pos, vel, spin; public Quaternion rot; public float size, groundY, rest; public int shape; public Material mat; public bool down; }
        readonly List<Stone> stones = new List<Stone>(256);
        static Mesh[] rocks;
        readonly Dictionary<(Material, int), List<Matrix4x4>> batches = new Dictionary<(Material, int), List<Matrix4x4>>();

        // ---- fragments: where they land, and when
        struct Frag { public float delay; public Vector3 point, normal; public ImpactSurface surface; public Look look; }
        readonly List<Frag> frags = new List<Frag>(128);

        // ---- the ground's look: stone materials and dust colour, per ground (terrain layer / material)
        class Look { public Material[] shades; public Color dust, soil; public string name; }
        readonly Dictionary<string, Look> looks = new Dictionary<string, Look>();
        readonly Dictionary<int, ImpactSurface> surfaces = new Dictionary<int, ImpactSurface>();
        static readonly Look Plain = new Look { dust = new Color(0.6f, 0.54f, 0.45f), soil = new Color(0.3f, 0.25f, 0.2f), name = "plain" };
        /// <summary>Debug: the ground colours picked last (soil, dust).</summary>
        public string LastLook { get; private set; } = "";

        // ---- lights and marks
        class Flash { public Light light; public float age, life, peak; }
        readonly List<Flash> flashes = new List<Flash>();
        struct MarkSlot { public DecalProjector proj; public float age; }
        readonly List<MarkSlot> markPool = new List<MarkSlot>();
        Material soilMarkMat, scorchMat;

        Light sun;
        System.Random rng = new System.Random(2718);
        float R() => (float)rng.NextDouble();

        /// <summary>Debug: impacts handled, explosions, fragment hits.</summary>
        public int Impacts { get; private set; }
        public int Explosions { get; private set; }
        public int FragmentHits { get; private set; }

        public Vector3 SunDir => FxScene.DirOf(sun ? sun : FxScene.Sun);
        public Color SunLux => FxScene.LuxOf(sun ? sun : FxScene.Sun);
        public Color Ambient => new Color(0.55f, 0.65f, 0.85f) * 6000f;

        void OnEnable()
        {
            if (!sun) sun = FxScene.FindSun();
            if (!GunFlashFX.Sources.Contains(this)) GunFlashFX.Sources.Add(this);
            TankBallistics.Impact += OnImpact;
        }
        void OnDisable()
        {
            GunFlashFX.Sources.Remove(this);
            TankBallistics.Impact -= OnImpact;
            foreach (var f in flashes) if (f.light) f.light.enabled = false;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            instance = null;
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged -= OnSceneChanged;
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged += OnSceneChanged;
            Application.quitting -= OnQuit;
            Application.quitting += OnQuit;
        }
        static void OnSceneChanged(UnityEngine.SceneManagement.Scene a, UnityEngine.SceneManagement.Scene b) { if (instance) instance.Clear(); }
        static void OnQuit() { if (instance) Destroy(instance.gameObject); instance = null; }

        void OnDestroy()
        {
            if (instance == this) instance = null;
            foreach (var m in new[] { soilMarkMat, scorchMat }) if (m) { var tx = m.GetTexture("_BaseColorMap"); if (tx) Destroy(tx); Destroy(m); }
            foreach (var m in markPool) if (m.proj) Destroy(m.proj.gameObject);
            foreach (var l in looks.Values) if (l.shades != null) foreach (var m in l.shades) if (m) Destroy(m);
        }

        /// <summary>Remove everything (particles, stones, marks).</summary>
        public void Clear()
        {
            puffs.Clear(); stones.Clear(); frags.Clear();
            foreach (var f in flashes) { f.age = f.life; if (f.light) f.light.enabled = false; }
            foreach (var m in markPool) if (m.proj) m.proj.gameObject.SetActive(false);
        }

        // ------------------------------------------------------------------ an impact

        void OnImpact(RoundImpact imp)
        {
            if (imp.owner && imp.owner.builtInEffects && !imp.owner.externalImpacts) return;   // that tank draws its own (built-in) impacts
            float mass, explosive;
            if (imp.ammo != null) { mass = imp.ammo.MassKg; explosive = imp.ammo.ExplosiveKg; }
            else if (imp.round != null) { mass = imp.round.massGrams * 0.001f; explosive = imp.round.kind == ProjectileKind.HighExplosive ? mass * 0.1f : 0f; }
            else { mass = 0.01f; explosive = 0f; }
            bool shaped = imp.ammo != null && imp.ammo.kind == TankRig.Sights.ShellKind.HEATFS;
            Hit(imp.point, imp.normal, imp.velocity, imp.angle, mass, imp.ricochet ? 0f : explosive, imp.collider, imp.ricochet, shaped);
        }

        /// <summary>
        /// Something landed: a round of <paramref name="massKg"/> at <paramref name="velocity"/>, carrying
        /// <paramref name="explosiveKg"/> of explosive (0: none), hitting <paramref name="hit"/> at <paramref name="point"/>.
        /// angle: degrees between its path and the surface (0 grazing). ricochet: it flies on (a lighter mark).
        /// shaped: a shaped charge (HEAT-FS): a smaller, quicker burst thrown out all round instead of a standing column.
        /// </summary>
        public void Hit(Vector3 point, Vector3 normal, Vector3 velocity, float angle, float massKg, float explosiveKg, Collider hit, bool ricochet = false, bool shaped = false)
        {
            Vector3 n = normal.sqrMagnitude > 0.5f ? normal.normalized : Vector3.up;
            float speed = velocity.magnitude;
            Vector3 vdir = speed > 1e-3f ? velocity / speed : -n;
            float energy = 0.5f * Mathf.Max(massKg, 1e-4f) * speed * speed;
            float L = Mathf.Pow(Mathf.Max(energy * kineticShare, 10f) / 1e6f, 1f / 3f) * (ricochet ? 0.6f : 1f);
            float X = explosiveKg > 0f ? Mathf.Pow(explosiveKg, 1f / 3f) * explosionScale : 0f;
            var surface = SurfaceOf(hit);
            Look look = surface == ImpactSurface.Metal ? Plain : LookAt(point, hit);
            float graze = 1f - Mathf.Clamp01(angle / 45f);   // 1 grazing .. 0 from 45 deg up
            Vector3 along = Vector3.ProjectOnPlane(vdir, n);
            along = along.sqrMagnitude > 1e-4f ? along.normalized : Perp(n);
            Impacts++;

            // a shaped charge goes off on contact (its nose fuze): the soil its own impact throws up settles with its quick burst
            float cap = shaped && X > 0f ? 2.4f : 0f;
            if (surface == ImpactSurface.Soil) Kinetic(point, n, along, vdir, L, graze, look, cap: cap);
            else
            {
                Sparks(point, n, vdir, L, surface == ImpactSurface.Metal ? 1f : 0.5f);
                if (surface == ImpactSurface.Hard) Kinetic(point, n, along, vdir, L * 0.7f, graze, look, clods: false, cap: cap);
                else if (L > 0.5f && X <= 0f) { Core(point + n * 0.1f, 0.8f * L, 0.04f, 2.5e6f); Light(point + n * 0.5f, 6e6f * L * L, 0.06f); }   // a heavy round on armour
            }
            if (X > 0f) Explosion(point, n, X, surface, look, shaped);
            if (marks && surface != ImpactSurface.Metal && (X > 0f || L > 0.25f))
                Mark(point, n, along, X > 0f ? 1.4f * X : 0.8f * L, X > 0f ? 1f : 1f + 3f * graze, X > 0f);
        }

        // ---- soil thrown by the round itself
        void Kinetic(Vector3 point, Vector3 n, Vector3 along, Vector3 vdir, float L, float graze, Look look, bool clods = true, float cap = 0f)
        {
            float sq = Mathf.Sqrt(L);
            // the spray goes up for a steep hit, ahead and low for a grazing one
            Vector3 refl = Vector3.Reflect(vdir, n);
            Vector3 ej = Vector3.Slerp(n, (refl + n * 0.35f).normalized, graze).normalized;
            Color dc = look.dust, dark = Color.Lerp(look.dust, look.soil, 0.4f);
            float reach = (0.3f + 2.5f * L) * (1f + 1.5f * graze);
            if (L < 0.6f)
            {
                // a small round: a few soft puffs low over the hit (a quick spurt that thins out), not lumpy clouds
                int nd = Mathf.Clamp(Mathf.RoundToInt((2f + 6f * L) * dustAmount), 1, 8);
                for (int i = 0; i < nd; i++)
                {
                    float s = R() * reach;
                    Vector3 d = Cone(ej, 15f + 10f * graze);
                    float w = (0.08f + 0.45f * L) * (0.65f + 1.05f * R() * R());   // a few big, many small (same mean as before)
                    Dust(point + d * s * 0.6f + n * w * 0.15f, Color.Lerp(dark, dc, 0.2f + 0.4f * s / reach), w, 1.6f + 0.6f * R(), 0.5f + 0.25f * R(), d * (0.6f + 1.5f * R()) * sq + n * 0.2f,
                         Mathf.Min((0.8f + 3f * L) * (0.8f + 0.4f * R()), cap > 0f ? cap : 1e9f), 2.5f, 0.05f, 0.2f, s / (15f + 30f * sq), billow: false);
                }
            }
            else
            {
                // a heavy round: the baked cloud thrown along the spray (up for a steep hit, low and long ahead for a
                // grazing one), the baked dust at its foot, and a few lumps along the spray
                // (cap > 0: cut short at cap s, fading over its last second)
                Baked(FlashAtlas.SliceSmoke, point, 0.28f * L, Vector3.Slerp(ej, along, graze * 0.5f).normalized, 1.1f, 0.6f * dustAmount, Color.Lerp(dark, dc, 0.55f), 0f, cap > 0f ? 1f : 1.2f, cap);
                Baked(FlashAtlas.SliceDust, point + along * graze * reach * 0.35f, 0.45f * L, null, 0.7f, 0.45f * dustAmount, dc, 0f, cap > 0f ? 1f : 1.2f, cap);
                int nd = Mathf.RoundToInt((4f + 4f * L) * dustAmount);
                for (int i = 0; i < nd; i++)
                {
                    float s = Mathf.Pow(R(), 0.8f) * reach;
                    Vector3 d = Cone(ej, 12f + 10f * graze);
                    float w = 0.35f * L * (0.7f + 0.6f * s / reach);
                    Dust(point + d * s + n * w * 0.3f, Color.Lerp(dark, dc, s / reach), w * 1.4f, 1.6f + 0.6f * R(), 0.3f + 0.2f * R(), d * (0.5f + 2f * R()) * sq + n * 0.3f,
                         Mathf.Min((1.5f + 2f * L) * (0.8f + 0.4f * R()), cap > 0f ? cap : 1e9f), 2.5f, 0.1f, 0.15f, s / (20f + 30f * sq), billow: false);
                }
            }
            if (!clods) return;
            Ejecta(point, n, ej, L, look, 40f + 10f * graze, 1f + 0.6f * graze);
        }

        /// <summary>Clods, grains and stones thrown out along a cone round 'dir'.</summary>
        void Ejecta(Vector3 point, Vector3 n, Vector3 dir, float L, Look look, float coneDeg, float speedK)
        {
            float sq = Mathf.Sqrt(L);
            float gy = point.y;
            Color soil = look.soil;   // clods are the soil itself: darker than the dust
            int nc = Mathf.Clamp(Mathf.RoundToInt(32f * L * L * debrisAmount), L > 0.07f ? Mathf.RoundToInt(3f * debrisAmount) : 0, 220);
            for (int i = 0; i < nc; i++)
            {
                Vector3 v = Cone(dir, coneDeg) * (5f + 15f * R()) * sq * speedK;
                float w = (0.02f + 0.06f * Mathf.Pow(R(), 2f)) * (0.6f + 0.6f * L);
                Fall(new GunFlashFX.Particle
                {
                    pos = point + n * 0.05f, type = (float)GunFlashFX.PType.Mud, axis = -v.normalized, width = w, intensity = 0.9f, seed = R() * 100f, life = 1f,
                    extra = new Vector4(soil.r * (0.8f + 0.4f * R()), soil.g * (0.8f + 0.4f * R()), soil.b * (0.8f + 0.4f * R()), 0.04f),
                }, v, 1.5f, 0.4f, gy, w > 0.05f && L > 0.6f, look.dust);
            }
            int ng = Mathf.Clamp(Mathf.RoundToInt((25f * L + 4f) * debrisAmount), 0, 160);
            for (int i = 0; i < ng; i++)
            {
                Vector3 v = Cone(dir, coneDeg + 10f) * (6f + 22f * R()) * sq * speedK;
                Fall(new GunFlashFX.Particle
                {
                    pos = point + n * 0.03f, type = (float)GunFlashFX.PType.Grain, axis = new Vector3(soil.r, soil.g, soil.b),
                    width = (0.006f + 0.01f * R()) * (0.8f + 0.4f * L), intensity = 1f, seed = R() * 100f, life = 1f,
                }, v, 4f, 0.3f, gy, false, look.dust);
            }
            int ns = Mathf.Min(Mathf.RoundToInt(18f * L * L * debrisAmount), 200);
            if (ns > 0 && look.shades != null && stones.Count < maxStones)
            {
                if (rocks == null) rocks = GroundLook.MakeRocks(6);
                for (int i = 0; i < ns && stones.Count < maxStones; i++)
                {
                    float size = Mathf.Lerp(0.01f, 0.06f + 0.04f * L, Mathf.Pow(R(), 3f));
                    stones.Add(new Stone
                    {
                        pos = point + n * 0.05f, vel = Cone(dir, coneDeg) * (4f + 14f * R()) * sq * speedK,
                        spin = Random.insideUnitSphere * 900f, rot = Random.rotationUniform, size = size, groundY = gy,
                        shape = rng.Next(rocks.Length), mat = look.shades[rng.Next(look.shades.Length)],
                    });
                }
            }
        }

        // ---- an explosion (HE, HEAT, autocannon HE)
        void Explosion(Vector3 point, Vector3 n, float X, ImpactSurface surface, Look look, bool shaped = false)
        {
            Explosions++;
            float sx = Mathf.Sqrt(X);
            Vector3 c = point + n * 0.15f * X;
            // the flash, burning gas (it makes heat haze), the light
            Core(c, 1.3f * X, 0.05f, 2.5e6f);
            int nf = 3 + Mathf.RoundToInt(2f * R());
            for (int i = 0; i < nf; i++)
            {
                Vector3 d = Cone(n, 70f);
                Add(new GunFlashFX.Particle
                {
                    pos = c + d * 0.4f * X, type = (float)GunFlashFX.PType.Fire, width = (0.6f + 0.5f * R()) * X, intensity = 1.6e6f, seed = R() * 100f, life = 1f,
                }, (0.1f + 0.12f * R()) * sx, d * (5f + 9f * R()) * sx, 7f, 0f, 0f);
            }
            Light(c + n * 0.5f * X, 3e7f * X * X, 0.12f * sx);
            bool ground = surface != ImpactSurface.Metal;
            Color smokeCol = Color.Lerp(new Color(0.10f, 0.095f, 0.09f), look.soil, ground ? 0.35f : 0f);
            if (!ground) { DarkSmoke(c, n, X, smokeCol); return; }   // on a tank: no soil, the products' smoke
            // the simulated burst (GroundBurstSim, baked for 2.5 kg TNT): its soil and dust, and its dark products with the
            // fireball's glow - scaled to this charge by the cube root in size and in time (Hopkinson-Cranz)
            var atl = FlashAtlas.Default;
            int bDust = atl.Slice("burst dust"), bSmoke = atl.Slice("burst smoke");
            if (bDust >= 0 && bSmoke >= 0 && shaped)
            {
                // a shaped charge on the ground: most of its energy goes into the jet (down into the soil); the blast is
                // short and sharp. A smaller simulated burst (0.8x) played fast and held at its wide low dome, with the dust thrown out all round
                // - a low ring racing along the ground and a spray over the whole half-sphere - rather than a standing column
                float kb = 0.8f * X / BakedBurstScale;
                // (the baked burst stops at about 0.9 s of the 2.5 kg one, while it is still a wide low dome of thrown soil -
                //  later its dust rises into the column - and that dome drifts and settles)
                Baked(bDust, point, kb, null, 0.8f * kb, Mathf.Min(1f, dustAmount), Color.Lerp(look.dust, look.soil, 0.3f), 0f, 1.0f, 0f, heatDustLinger, 0.9f);
                Baked(bSmoke, point, kb, null, 0.5f * kb, Mathf.Min(1f, 0.35f * dustAmount), Color.Lerp(smokeCol, look.soil, 0.5f), burstGlow, 0.5f * kb, 1.0f * kb, 1.0f);
                Vector3 q0 = Perp(n), q1 = Vector3.Cross(n, q0);
                int nRing = Mathf.RoundToInt((14f + 8f * X) * dustAmount);
                for (int i = 0; i < nRing; i++)
                {
                    float a = (i + R()) / nRing * Mathf.PI * 2f;
                    Vector3 d = q0 * Mathf.Cos(a) + q1 * Mathf.Sin(a);
                    Dust(c + d * 0.5f * X - n * 0.1f * X, Color.Lerp(look.dust, look.soil, 0.25f), (0.45f + 0.3f * R()) * X, 2.6f + 0.8f * R(), 0.2f + 0.15f * R(), d * (14f + 16f * R()) * sx + n * (0.2f + 0.6f * R()),
                         (0.6f * heatDustLinger + 1.0f + 0.9f * R()) * (0.8f + 0.2f * X), 4f, 0.2f, 0.15f, 0.005f + 0.02f * R(), billow: false);
                }
                int nSpray = Mathf.RoundToInt((10f + 6f * X) * dustAmount);
                for (int i = 0; i < nSpray; i++)
                {
                    Vector3 d = Cone(n, 80f);
                    Dust(c + d * 0.4f * X, Color.Lerp(look.soil, look.dust, 0.3f + 0.4f * R()), (0.4f + 0.35f * R()) * X, 2.4f + 0.8f * R(), 0.18f + 0.14f * R(), d * (6f + 12f * R()) * sx,
                         (0.5f * heatDustLinger + 0.8f + 0.9f * R()) * (0.8f + 0.2f * X), 3f, 0.1f, 0.2f, 0.01f * R(), billow: false);
                }
                Ejecta(point, n, n, X, look, 70f, 1.3f);
                if (fragments) Fragments(c, n, X);
                return;
            }
            if (bDust >= 0 && bSmoke >= 0)
            {
                float kb = X / BakedBurstScale;
                // dust the colour of the soil (tan, as in footage of shells bursting on dry ground), the products dark
                // but mixed with soil: the column turns paler as the coarse soil falls out
                // played a little faster than baked (the simulated cloud spreads and settles slower than the footage), the
                // dark products only for their first moments: in footage the black smoke is swallowed by the dust and gone in
                // a second or two, it does not hang in the air
                Baked(bDust, point, kb, null, 0.75f * kb, Mathf.Min(1f, dustAmount), Color.Lerp(look.dust, look.soil, 0.3f), 0f, 1.5f * kb + 0.5f, 4.5f * kb + 0.5f, dustLinger);
                Baked(bSmoke, point, kb, null, 0.7f * kb, Mathf.Min(1f, 0.5f * dustAmount), Color.Lerp(smokeCol, look.soil, 0.5f), burstGlow, 0.9f * kb, 2f * kb);
                Ejecta(point, n, n, X * 1.1f, look, 50f, 1.2f);
                if (fragments) Fragments(c, n, X);
                return;
            }
            // (an atlas without the burst: built from parts)
            DarkSmoke(c, n, X, smokeCol);
            // the earth column: the baked cloud stood up (a real cloud's structure, rising and spreading), a second one
            // leaning off it, the baked dust at the foot, and lumps of soil-dark dust up the column
            Color colDark = Color.Lerp(look.soil, look.dust, 0.45f);
            Baked(FlashAtlas.SliceSmoke, point, 0.38f * X, Cone(n, 6f), 1.3f, 0.8f * dustAmount, colDark);
            Baked(FlashAtlas.SliceSmoke, point, 0.26f * X, Cone(n, 30f), 1.1f, 0.55f * dustAmount, Color.Lerp(colDark, look.dust, 0.5f));
            Baked(FlashAtlas.SliceDust, point, 0.7f * X, null, 0.8f, 0.55f * dustAmount, look.dust);
            float H = 7f * X;
            int nc = Mathf.RoundToInt((8f + 6f * X) * dustAmount);
            for (int i = 0; i < nc; i++)
            {
                float s = Mathf.Pow(R(), 0.8f) * H;
                Vector3 d = Cone(n, 10f);
                Dust(c + d * s, Color.Lerp(colDark, look.dust, s / H), (0.8f + 0.5f * R()) * X * (0.6f + 0.6f * s / H), 1.6f + 0.6f * R(), 0.3f + 0.2f * R(), d * (1f + 2f * R()) * sx,
                     (4f + 3f * R()) * (0.7f + 0.3f * X), 2f, 0.2f, 0.3f, s / (45f * sx), billow: false);
            }
            // the blast racing out along the ground: a low ring of dust
            int nr = Mathf.RoundToInt((16f + 10f * X) * dustAmount);
            Vector3 t0 = Perp(n), t1 = Vector3.Cross(n, t0);
            for (int i = 0; i < nr; i++)
            {
                float a = (i + R()) / nr * Mathf.PI * 2f;
                Vector3 d = t0 * Mathf.Cos(a) + t1 * Mathf.Sin(a);
                Dust(c + d * 0.6f * X - n * 0.1f * X, look.dust, (0.4f + 0.25f * R()) * X, 2.2f + 0.8f * R(), 0.35f + 0.2f * R(), d * (16f + 18f * R()) * sx + n * (0.2f + 0.5f * R()),
                     (2f + 1.5f * R()) * (0.8f + 0.2f * X), 4f, 0.25f, 0.15f, 0.005f + 0.02f * R(), billow: false);
            }
            // a heavier throw of soil and stones
            Ejecta(point, n, n, X * 1.1f, look, 45f, 1.4f);
            // fragments
            if (fragments) Fragments(c, n, X);
        }

        /// <summary>Dark smoke: the explosion's own products, low in the middle of the cloud, rising slowly.</summary>
        void DarkSmoke(Vector3 c, Vector3 n, float X, Color smokeCol)
        {
            float sx = Mathf.Sqrt(X);
            int ns = Mathf.RoundToInt((3f + 2f * X) * dustAmount);
            for (int i = 0; i < ns; i++)
            {
                Vector3 d = Cone(n, 30f);
                Dust(c + d * (0.3f + 1.2f * R()) * X, smokeCol, (0.5f + 0.3f * R()) * X, 1.8f + 0.6f * R(), 0.65f + 0.25f * R(), d * (1f + 2f * R()) * sx,
                     (5f + 4f * R()) * (0.8f + 0.2f * X), 1.4f, 0.2f, 0.9f, 0.02f + 0.05f * R());
            }
        }

        void Fragments(Vector3 c, Vector3 n, float X)
        {
            int nf = Mathf.Clamp(Mathf.RoundToInt(24f * X), 6, 60);
            float range = 60f * X;
            Vector3 t0 = Perp(n), t1 = Vector3.Cross(n, t0);
            for (int i = 0; i < nf; i++)
            {
                // mostly low and outwards (a ground burst sprays sideways), some down into the ground nearby
                float az = R() * Mathf.PI * 2f;
                float el = R() < 0.3f ? -(0.05f + 0.5f * R()) : Mathf.Asin(Mathf.Pow(R(), 2f)) * 0.7f;
                Vector3 d = (t0 * Mathf.Cos(az) + t1 * Mathf.Sin(az)) * Mathf.Cos(el) + n * Mathf.Sin(el);
                if (!Physics.Raycast(c + n * 0.05f, d, out var h, range, ~0, QueryTriggerInteraction.Ignore)) continue;
                var s = SurfaceOf(h.collider);
                frags.Add(new Frag
                {
                    delay = h.distance / (600f + 500f * R()) * (1f + h.distance / range),   // slowing down as it goes
                    point = h.point, normal = h.normal, surface = s, look = s == ImpactSurface.Metal ? Plain : LookAt(h.point, h.collider),
                });
            }
        }

        void FragmentLands(in Frag f)
        {
            FragmentHits++;
            if (f.surface == ImpactSurface.Metal) { Sparks(f.point, f.normal, -f.normal, 0.08f, 0.4f); return; }
            Vector3 n = f.normal;
            Dust(f.point + n * 0.05f, f.look.dust, 0.1f + 0.08f * R(), 1.8f, 0.5f + 0.2f * R(), (n + Random.insideUnitSphere * 0.4f) * (1f + 1.5f * R()), 1f + R(), 2.5f, 0.1f, 0.2f);
            Color soil = f.look.dust * 0.55f;
            for (int i = 0; i < 3; i++)
                Fall(new GunFlashFX.Particle
                {
                    pos = f.point + n * 0.02f, type = (float)GunFlashFX.PType.Grain, axis = new Vector3(soil.r, soil.g, soil.b), width = 0.006f + 0.006f * R(), intensity = 1f, seed = R() * 100f, life = 1f,
                }, Cone(n, 35f) * (2f + 5f * R()), 3f, 0.2f, f.point.y, false, f.look.dust);
        }

        // ---- sparks off metal or stone
        void Sparks(Vector3 point, Vector3 n, Vector3 vdir, float L, float k)
        {
            int ns = Mathf.Clamp(Mathf.RoundToInt((10f + 40f * L) * k), 3, 90);
            Vector3 dir = Vector3.Slerp(n, Vector3.Reflect(vdir, n), 0.6f).normalized;
            for (int i = 0; i < ns; i++)
            {
                Vector3 v = Cone(dir, 55f) * (15f + 45f * R()) * (0.6f + 0.4f * Mathf.Sqrt(L));
                Fall(new GunFlashFX.Particle
                {
                    pos = point + n * 0.02f, type = (float)GunFlashFX.PType.Spark, axis = v.normalized, vel = v, width = 0.008f * (1f + L), intensity = 2.4e5f, seed = R() * 100f, life = 1f,
                }, v, 1.5f, 0.25f + 0.35f * R(), -1e6f, false, Color.black);
            }
        }

        // ------------------------------------------------------------------ helpers that add things

        void Dust(Vector3 pos, Color albedo, float width, float grow, float opacity, Vector3 vel, float life, float drag, float hold, float rise, float delay = 0f, bool billow = true)
        {
            if (puffs.Count >= maxParticles) return;
            Add(new GunFlashFX.Particle
            {
                pos = pos, type = (float)GunFlashFX.PType.Dust, axis = new Vector3(albedo.r, albedo.g, albedo.b), width = width, grow = grow,
                intensity = Mathf.Min(1f, opacity), seed = R() * 100f, life = 1f, extra = new Vector4(hold, billow ? 1f : 0f, 0f, 0f),
                extra2 = new Vector4(pos.x, pos.y, pos.z, 0f),   // billow dust: where it started (its lumps stay put in the world)
            }, life, vel, drag, 1f, rise, delay);
        }

        /// <summary>A baked cloud (FlashAtlas slice, baked for a 120 mm blast; k = its size against that), round (it keeps its
        /// width seen from any side), its time stretched by 'stretch', with its top-down partner where the atlas has one.</summary>
        void Baked(int slice, Vector3 ground, float k, Vector3? dir, float stretch, float opacity, Color albedo, float emission = 0f, float fadeOut = 1.2f, float lifeCap = 0f, float linger = 0f, float endT = 0f)
        {
            var at = FlashAtlas.Default;
            if (at == null || opacity <= 0f || puffs.Count >= maxParticles) return;
            var tm = at.timing[slice];
            if (tm.w <= 0f) return;
            var pl = at.place[slice];
            float half = tm.w * k, rate = 1f / Mathf.Max(stretch, 0.05f);
            // round (dust at the foot: from the ground up), or along a direction (the cloud shot out along it, as the gun's
            // cloud along its bore; the shader tilts the card the way the direction runs on screen)
            Vector3 pos; float yaw, elev = 0f; bool oriented = dir.HasValue;
            if (oriented)
            {
                Vector3 d = dir.Value.normalized;
                elev = Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f));
                Vector3 flat = new Vector3(d.x, 0f, d.z);
                yaw = flat.sqrMagnitude > 1e-4f ? Mathf.Atan2(flat.z, flat.x) : R() * 6.283f;
                Vector3 side = flat.sqrMagnitude > 1e-4f ? Vector3.Cross(Vector3.up, flat.normalized) : Vector3.right;
                Vector3 perpUp = Vector3.Cross(d, side).normalized;
                if (Vector3.Dot(perpUp, Vector3.up) < 0f) perpUp = -perpUp;
                pos = ground + d * pl.x * k + perpUp * pl.y * 0.3f * k;
            }
            else { yaw = R() * 6.283f; pos = ground + Vector3.up * (pl.y + pl.z) * k; }
            float bakeEnd = endT > tm.x ? Mathf.Min(endT, tm.y) : tm.y;   // played up to here (then held)
            float life = Mathf.Max((bakeEnd - tm.x) / rate, 0.05f);
            if (lifeCap > 0f) life = Mathf.Min(life, lifeCap);   // cut short (it fades out over fadeOut before)
            // lingering: the last frame stays (drifting with the wind, rising a little) and dissolves slowly
            life += linger; fadeOut += 0.55f * linger;   // (it holds most of its body a while before it thins)
            int top = at.top[slice];
            var q = new Puff
            {
                p = new GunFlashFX.Particle
                {
                    pos = pos, type = (float)GunFlashFX.PType.Sprite, axis = new Vector3(albedo.r, albedo.g, albedo.b), width = half, seed = R() * 100f, life = 1f,
                    delay = elev,   // (the card's direction's elevation: the shader tilts it)
                    extra = new Vector4(3f + (top >= 0 && !oriented ? 10f : 0f), slice, emission, 0f),
                    extra2 = new Vector4((R() - 0.5f) * 0.08f, 1.5f, 1.0f, (oriented ? 1f : -1f) * (10f + Mathf.Repeat(yaw + Mathf.PI, 2f * Mathf.PI) - Mathf.PI)),
                },
                life = life, slice = slice, bake0 = tm.x, rate = rate, bakeEnd = bakeEnd, opacity = Mathf.Min(1f, opacity), fadeIn = 0.01f, fadeOut = fadeOut,
                drag = 0.5f, windK = 0.8f, rise = 0.1f, groundY = -1e6f,
            };
            puffs.Add(q);
            if (top < 0 || oriented) return;   // (a raised cloud has no flat partner)
            q.p.pos = pos + Vector3.up * (at.place[top].y - pl.y) * k;
            q.p.width = half * at.timing[top].w / Mathf.Max(tm.w, 1e-3f);
            q.p.extra.x = 3f + 20f; q.p.extra.y = top; q.p.extra2.y = 1.0f;
            q.p.seed = R() * 100f; q.slice = top;
            puffs.Add(q);
        }

        void Core(Vector3 pos, float width, float life, float radiance) =>
            Add(new GunFlashFX.Particle { pos = pos, type = (float)GunFlashFX.PType.Core, width = width, intensity = radiance, seed = R() * 100f, life = 1f }, life, Vector3.zero, 0f, 0f, 0f);

        void Add(GunFlashFX.Particle p, float life, Vector3 vel, float drag, float windK, float rise, float delay = 0f)
        {
            if (puffs.Count >= maxParticles) return;
            puffs.Add(new Puff { p = p, life = Mathf.Max(life, 0.02f), vel = vel, drag = drag, windK = windK, rise = rise, delay = delay, groundY = -1e6f, slice = -1 });
        }

        void Fall(GunFlashFX.Particle p, Vector3 vel, float drag, float life, float groundY, bool landPuff, Color albedo)
        {
            if (puffs.Count >= maxParticles) return;
            p.vel = vel;
            puffs.Add(new Puff { p = p, life = Mathf.Max(life, 0.02f) * (groundY > -1e5f ? 20f : 1f), vel = vel, drag = drag, gravity = 9.81f, groundY = groundY - 0.05f, landPuff = landPuff, albedo = albedo, slice = -1 });
        }

        void Light(Vector3 pos, float lumen, float life)
        {
            if (lights <= 0) return;
            Flash f = null;
            foreach (var x in flashes) if (x.age >= x.life) { f = x; break; }
            if (f == null)
            {
                if (flashes.Count >= lights) { f = flashes[0]; foreach (var x in flashes) if (x.age / x.life > f.age / f.life) f = x; }   // the oldest
                else
                {
                    var go = new GameObject("Impact Light") { hideFlags = HideFlags.DontSave };
                    go.transform.SetParent(transform, false);
                    var l = go.AddComponent<Light>();
                    go.AddComponent<HDAdditionalLightData>();
                    l.type = LightType.Point; l.lightUnit = LightUnit.Lumen; l.shadows = LightShadows.None;
                    l.color = new Color(1f, 0.72f, 0.45f);
                    f = new Flash { light = l };
                    flashes.Add(f);
                }
            }
            f.light.transform.position = pos;
            f.light.range = Mathf.Clamp(Mathf.Sqrt(lumen / 1e4f), 10f, 120f);
            f.peak = lumen; f.age = 0f; f.life = Mathf.Max(life, 0.02f);
            f.light.intensity = lumen; f.light.enabled = true;
        }

        // ---- marks on the ground (HDRP decals): torn soil, or a scorch
        void Mark(Vector3 point, Vector3 n, Vector3 along, float radius, float stretch, bool scorch)
        {
            EnsureMarkMaterials();
            if (!soilMarkMat || !scorchMat) return;   // no HDRP decal shader (marks are switched off)
            DecalProjector proj = null;
            if (markPool.Count < maxMarks)
            {
                var go = new GameObject("Impact Mark") { hideFlags = HideFlags.DontSave };
                go.transform.SetParent(transform, false);
                proj = go.AddComponent<DecalProjector>();
                markPool.Add(new MarkSlot { proj = proj, age = 0f });
            }
            else
            {
                int oldest = 0;
                for (int i = 1; i < markPool.Count; i++) if (markPool[i].age > markPool[oldest].age) oldest = i;
                proj = markPool[oldest].proj;
                markPool[oldest] = new MarkSlot { proj = proj, age = 0f };
            }
            if (!proj) return;
            for (int i = 0; i < markPool.Count; i++) if (markPool[i].proj == proj) markPool[i] = new MarkSlot { proj = proj, age = 0f };
            proj.gameObject.SetActive(true);
            proj.material = scorch ? scorchMat : soilMarkMat;
            radius = Mathf.Max(radius, 0.15f);
            Vector3 up = scorch ? Quaternion.AngleAxis(R() * 360f, n) * Perp(n) : along;
            proj.transform.SetPositionAndRotation(point + n * 0.3f, Quaternion.LookRotation(-n, up));   // projects along its forward
            proj.size = new Vector3(2f * radius, 2f * radius * stretch, 0.6f + radius);
            proj.pivot = new Vector3(0f, 0f, 0.3f);
            proj.fadeFactor = 1f;
        }

        void EnsureMarkMaterials()
        {
            if (soilMarkMat && scorchMat) return;
            var sh = Shader.Find("HDRP/Decal");
            if (!sh) { marks = false; return; }
            soilMarkMat = MakeMarkMaterial(sh, MarkTexture(false), Color.white, "Impact Soil Mark");
            scorchMat = MakeMarkMaterial(sh, MarkTexture(true), Color.white, "Impact Scorch");
        }

        static Material MakeMarkMaterial(Shader sh, Texture2D tex, Color tint, string name)
        {
            var m = new Material(sh) { name = name, hideFlags = HideFlags.DontSave };
            m.SetTexture("_BaseColorMap", tex);
            m.SetColor("_BaseColor", tint);
            if (m.HasProperty("_AffectAlbedo")) m.SetFloat("_AffectAlbedo", 1f);
            if (m.HasProperty("_AffectNormal")) m.SetFloat("_AffectNormal", 0f);
            // colour only: left on, the mask-map channels wrote their default smoothness over the projector's whole square
            // (no mask map to fade them), and looking toward the sun the square glinted white on the ground
            foreach (var k in new[] { "_AffectMetal", "_AffectAO", "_AffectSmoothness", "_AffectEmission" })
                if (m.HasProperty(k)) m.SetFloat(k, 0f);
            HDMaterial.ValidateMaterial(m);
            return m;
        }

        /// <summary>A mark's picture: torn soil (dark brown, ragged, a lighter rim of thrown earth) or a scorch (black,
        /// streaks out from the middle).</summary>
        static Texture2D MarkTexture(bool scorch)
        {
            const int N = 128;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, true) { name = scorch ? "Scorch" : "Torn soil", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            var px = new Color32[N * N];
            float seed = scorch ? 17.3f : 4.1f;
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    float u = (x + 0.5f) / N * 2f - 1f, v = (y + 0.5f) / N * 2f - 1f;
                    float r = Mathf.Sqrt(u * u + v * v), a = Mathf.Atan2(v, u);
                    float n1 = Mathf.PerlinNoise(u * 3f + seed, v * 3f + seed), n2 = Mathf.PerlinNoise(u * 9f + seed * 2f, v * 9f - seed);
                    float edge = 0.62f + 0.25f * (n1 - 0.5f) + 0.12f * (Mathf.PerlinNoise(Mathf.Cos(a) * 2f + seed, Mathf.Sin(a) * 2f) - 0.5f);
                    float alpha, shade;
                    if (scorch)
                    {
                        float rays = Mathf.Pow(Mathf.Abs(Mathf.Sin(a * 7f + n1 * 3f)), 3f) * 0.35f;
                        alpha = Mathf.Clamp01((edge + rays - r) / 0.25f) * (0.75f + 0.25f * n2);
                        shade = Mathf.Lerp(0.02f, 0.10f, Mathf.Clamp01(r / (edge + 0.2f))) * (0.7f + 0.6f * n2);
                    }
                    else
                    {
                        // dark, moist soil dug out in the middle; a rim of drier soil thrown out round it (lighter than the ground)
                        float q = r / edge;
                        alpha = Mathf.Clamp01((edge - r) / 0.18f) * (0.6f + 0.4f * n2);
                        shade = (q < 0.55f ? Mathf.Lerp(0.04f, 0.08f, q / 0.55f) : Mathf.Lerp(0.08f, 0.30f, Mathf.SmoothStep(0.55f, 0.85f, q))) * (0.75f + 0.5f * n2);
                    }
                    byte g(float f) => (byte)Mathf.Clamp(Mathf.RoundToInt(f * 255f), 0, 255);
                    px[y * N + x] = new Color32(g(shade * 1.1f), g(shade * 0.92f), g(shade * 0.75f), g(alpha));
                }
            tex.SetPixels32(px);
            tex.Apply(true, true);
            return tex;
        }

        // ------------------------------------------------------------------ what was hit

        ImpactSurface SurfaceOf(Collider c)
        {
            if (!c) return ImpactSurface.Soil;
            int id = c.GetInstanceID();
            if (surfaces.TryGetValue(id, out var s)) return s;
            s = ImpactSurface.Soil;
            if (c.GetComponentInParent<TankController>()) s = ImpactSurface.Metal;
            else if (!(c is TerrainCollider))
            {
                string names = (c.sharedMaterial ? c.sharedMaterial.name : "") + " " + c.name;
                var rend = c.GetComponent<Renderer>();
                if (rend && rend.sharedMaterial) names += " " + rend.sharedMaterial.name;
                names = names.ToLowerInvariant();
                if (names.Contains("metal") || names.Contains("steel") || names.Contains("iron") || names.Contains("armor") || names.Contains("armour")) s = ImpactSurface.Metal;
                else if (names.Contains("concrete") || names.Contains("rock") || names.Contains("stone") || names.Contains("asphalt") || names.Contains("brick") || names.Contains("cement")) s = ImpactSurface.Hard;
            }
            surfaces[id] = s;
            return s;
        }

        Look LookAt(Vector3 at, Collider c)
        {
            string key;
            if (c is TerrainCollider)
            {
                var ter = c.GetComponent<Terrain>();
                var td = ter ? ter.terrainData : null;
                key = td && td.terrainLayers != null && td.terrainLayers.Length > 0 ? "T:" + GroundLook.DominantLayer(ter, at).name : "T:";
            }
            else
            {
                var rend = c ? c.GetComponent<Renderer>() : null;
                key = "M:" + (rend && rend.sharedMaterial ? rend.sharedMaterial.name : c ? c.name : "-");
            }
            if (looks.TryGetValue(key, out var look)) return look;
            if (looks.Count >= 24) return Plain;
            var baseMat = GroundLook.BaseMaterial(at, null);
            look = new Look { name = key, shades = GroundLook.Shades(baseMat, "Impact Stone") };
            foreach (var m in look.shades) m.enableInstancing = true;
            Color alb = GroundLook.AverageAlbedo(baseMat);
            look.soil = alb * 0.7f;                                             // thrown soil: the ground itself, a little moist
            look.dust = Color.Lerp(alb, new Color(0.68f, 0.62f, 0.52f), 0.6f);   // fine dust is much paler than the soil (as the gun's)
            LastLook = $"{key}: albedo {alb}, dust {look.dust}";
            Destroy(baseMat);
            looks[key] = look;
            return look;
        }

        // ------------------------------------------------------------------ geometry

        Vector3 Cone(Vector3 axis, float deg)
        {
            float a = deg * Mathf.Deg2Rad * Mathf.Sqrt(R()), az = R() * Mathf.PI * 2f;
            Vector3 t0 = Perp(axis), t1 = Vector3.Cross(axis, t0);
            return (axis * Mathf.Cos(a) + (t0 * Mathf.Cos(az) + t1 * Mathf.Sin(az)) * Mathf.Sin(a)).normalized;
        }
        static Vector3 Perp(Vector3 n) => Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right).normalized;

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) { DrawStones(); return; }
            // fragments landing
            for (int i = frags.Count - 1; i >= 0; i--)
            {
                var f = frags[i];
                f.delay -= dt;
                if (f.delay > 0f) { frags[i] = f; continue; }
                frags.RemoveAt(i);
                FragmentLands(f);
            }
            StepPuffs(dt);
            StepStones(dt);
            StepLights(dt);
            StepMarks(dt);
            DrawStones();
        }

        void StepPuffs(float dt)
        {
            int landings = 0;
            for (int i = puffs.Count - 1; i >= 0; i--)
            {
                var q = puffs[i];
                if (q.delay > 0f) { q.delay -= dt; puffs[i] = q; continue; }
                q.age += dt;
                if (q.age >= q.life) { puffs.RemoveAt(i); continue; }
                if (q.gravity > 0f)
                {
                    q.vel.y -= q.gravity * dt;
                    q.vel *= Mathf.Exp(-q.drag * dt);
                    q.p.pos += q.vel * dt;
                    q.p.vel = q.vel;
                    if (q.p.type == (float)GunFlashFX.PType.Mud) q.p.axis = q.vel.sqrMagnitude > 1e-4f ? -q.vel.normalized : q.p.axis;
                    else if (q.p.type == (float)GunFlashFX.PType.Spark) q.p.axis = q.vel.sqrMagnitude > 1e-4f ? q.vel.normalized : q.p.axis;
                    if (q.p.pos.y < q.groundY && q.vel.y < 0f)
                    {
                        // into the ground: gone (a big clod raises a little dust where it lands)
                        if (q.landPuff && landings < 24)
                        {
                            landings++;
                            var a = q.albedo;
                            puffs.RemoveAt(i);
                            Dust(new Vector3(q.p.pos.x, q.groundY + 0.1f, q.p.pos.z), a, 0.15f + q.p.width * 3f, 1.8f, 0.45f, Vector3.up * 0.8f + Vector3.ProjectOnPlane(q.vel, Vector3.up) * 0.1f, 0.6f + 0.5f * R(), 2.5f, 0.1f, 0.2f);
                            continue;
                        }
                        puffs.RemoveAt(i); continue;
                    }
                }
                else
                {
                    if (q.windK > 0f) q.vel += (wind * q.windK + Vector3.up * q.rise - q.vel) * (1f - Mathf.Exp(-Mathf.Max(q.drag, 0.3f) * dt));
                    else if (q.drag > 0f) q.vel *= Mathf.Exp(-q.drag * dt);
                    q.p.pos += q.vel * dt;
                    if (q.slice >= 0)
                    {
                        q.p.length = FlashAtlas.Default.FrameAt(q.slice, Mathf.Min(q.bake0 + q.age * q.rate, q.bakeEnd));
                        float fin = q.fadeIn > 0f ? Mathf.Clamp01(q.age / q.fadeIn) : 1f, fout = q.fadeOut > 0f ? Mathf.Clamp01((q.life - q.age) / q.fadeOut) : 1f;
                        // fading in: the opacity; going: dissolved by the shader (age01 = how far)
                        q.p.intensity = q.opacity * fin * fin * (3f - 2f * fin);
                        q.p.age01 = 1f - fout * fout * (3f - 2f * fout);
                        puffs[i] = q;
                        continue;
                    }
                }
                q.p.age01 = q.age / q.life;
                puffs[i] = q;
            }
        }

        void StepStones(float dt)
        {
            for (int i = stones.Count - 1; i >= 0; i--)
            {
                var s = stones[i];
                if (s.down)
                {
                    s.rest += dt;
                    if (s.rest > stoneLinger) { stones.RemoveAt(i); continue; }
                    stones[i] = s; continue;
                }
                // quadratic air drag of a rock (as the gun's gravel)
                float k = 1.73e-4f / Mathf.Max(s.size, 0.004f);
                s.vel += Physics.gravity * dt;
                s.vel /= 1f + k * s.vel.magnitude * dt;
                s.pos += s.vel * dt;
                s.rot = (Quaternion.Euler(s.spin * dt) * s.rot).normalized;
                if (s.pos.y < s.groundY + s.size * 0.3f && s.vel.y < 0f)
                {
                    // check the real ground where it is now (it may have flown over a rise or into a dip)
                    if (Physics.Raycast(s.pos + Vector3.up * 3f, Vector3.down, out var h, 6f, ~0, QueryTriggerInteraction.Ignore)) s.groundY = h.point.y;
                    if (s.pos.y < s.groundY + s.size * 0.3f)
                    {
                        s.pos.y = s.groundY + s.size * 0.25f;
                        s.down = true;
                    }
                }
                if (s.pos.y < -5000f) { stones.RemoveAt(i); continue; }
                stones[i] = s;
            }
        }

        void StepLights(float dt)
        {
            foreach (var f in flashes)
            {
                if (!f.light || !f.light.enabled) continue;
                f.age += dt;
                if (f.age >= f.life) { f.light.enabled = false; continue; }
                float k = 1f - f.age / f.life;
                f.light.intensity = f.peak * k * k;
            }
        }

        void StepMarks(float dt)
        {
            for (int i = 0; i < markPool.Count; i++)
            {
                var m = markPool[i];
                if (!m.proj || !m.proj.gameObject.activeSelf) continue;
                m.age += dt;
                float life = Mathf.Max(markLife, 1f);
                if (m.age >= life) m.proj.gameObject.SetActive(false);
                else m.proj.fadeFactor = Mathf.Clamp01((life - m.age) / (life * 0.2f));
                markPool[i] = m;
            }
        }

        void DrawStones()
        {
            if (stones.Count == 0 || rocks == null) return;
            foreach (var b in batches.Values) b.Clear();
            foreach (var s in stones)
            {
                if (!s.mat) continue;
                var key = (s.mat, s.shape);
                if (!batches.TryGetValue(key, out var list)) batches[key] = list = new List<Matrix4x4>(64);
                list.Add(Matrix4x4.TRS(s.pos, s.rot, Vector3.one * s.size));
            }
            foreach (var kv in batches)
            {
                if (kv.Value.Count == 0) continue;
                var rp = new RenderParams(kv.Key.Item1) { shadowCastingMode = ShadowCastingMode.On, receiveShadows = true };
                Graphics.RenderMeshInstanced(rp, rocks[kv.Key.Item2], 0, kv.Value);
            }
        }

        public int CopyVisible(List<GunFlashFX.Particle> dst)
        {
            int n = 0;
            foreach (var q in puffs) if (q.delay <= 0f && q.age > 0f) { dst.Add(q.p); n++; }
            return n;
        }

        /// <summary>Debug: the marks' state (projector, material, shader passes).</summary>
        public string MarkInfo()
        {
            foreach (var m in markPool)
            {
                if (!m.proj) continue;
                var mat = m.proj.material;
                if (!mat) return "projector without material";
                string passes = "";
                for (int i = 0; i < mat.passCount; i++) passes += mat.GetPassName(i) + (mat.GetShaderPassEnabled(mat.GetPassName(i)) ? "+ " : "- ");
                return $"valid {m.proj.IsValid()}, active {m.proj.isActiveAndEnabled}, at {m.proj.transform.position}, size {m.proj.size}, pivot {m.proj.pivot}, fade {m.proj.fadeFactor}; " +
                       $"{mat.name} shader {mat.shader.name} supported {mat.shader.isSupported}; keywords [{string.Join(",", mat.shaderKeywords)}]; passes {passes}; " +
                       $"affectAlbedo {(mat.HasProperty("_AffectAlbedo") ? mat.GetFloat("_AffectAlbedo") : -1)} blend {(mat.HasProperty("_DecalBlend") ? mat.GetFloat("_DecalBlend") : -1)} colour {mat.GetColor("_BaseColor")}";
            }
            return "no marks";
        }

        /// <summary>Debug: what is alive.</summary>
        public string Stats()
        {
            int down = 0; foreach (var s in stones) if (s.down) down++;
            int ml = 0; foreach (var m in markPool) if (m.proj && m.proj.gameObject.activeSelf) ml++;
            return $"impacts {Impacts}, explosions {Explosions}, fragment hits {FragmentHits} ({frags.Count} in flight); particles {puffs.Count}, stones {stones.Count} ({down} down), marks {ml}, grounds {looks.Count}";
        }
    }
}
