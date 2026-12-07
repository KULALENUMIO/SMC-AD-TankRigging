// Where rounds land (TankBallistics.Impact) and where an explosion's fragments land: what a camera sees there, sized by
// the round itself (VFX_Research/IMPACT_FX_DESIGN.md):
//   kinetic size L = (0.3 x kinetic energy / 1 MJ)^(1/3)  - how hard it digs in (7.62 mm 0.1, APFSDS 1.2)
//   explosion size X = (explosive kg)^(1/3)              - the blast (30 mm HE 0.3, HEAT-FS 1.0, HE 1.4)
// and by what it hit: soil (the ground's colour and stones), something hard (sparks, grey dust), metal (a tank), and
// on metal by the outcome (ImpactOutcome: ricochet / stopped / penetrated; the game may say, else by the face struck - ArmourRule):
//   metal     a 1-2 frame white flash and a short light (a fast round), the vehicle's dust and paint knocked off in a
//             pale cloud (the most visible thing at range), two kinds of sparks - steel sparks (gold to orange, short, some
//             bursting into little stars as their carbon burns) and burning fragments of the round (white, 0.5-2 s,
//             twinkling; many more for depleted uranium: burningFragments) - splashed along the surface toward the
//             reflection, or for a penetration mostly on along the shot line (into the vehicle) with some blown back out;
//             a ricochet: the round itself glowing as it flies off; HEAT: an orange-white flash, a dark soot puff that
//             grows to the size of a turret in half a second and drifts, fragments sparking out all round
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

    /// <summary>What a round did to armour. Auto: worked out by ImpactFX.ArmourRule (the face struck and the angle;
    /// a game with its own armour model says, through ImpactFX.OutcomeOf).</summary>
    public enum ImpactOutcome { Auto, Ricochet, Stopped, Penetrated }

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
        [Header("装甲への命中")]
        [Tooltip("装甲に当たったとき叩き出す車体の埃・塗料の粉の量（遠くから一番よく見える）")] [Range(0f, 2f)] public float vehicleDustAmount = 1f;
        [Tooltip("車体の埃の色（淡いベージュ）")] public Color vehicleDust = new Color(0.66f, 0.58f, 0.50f);
        [Tooltip("鋼の火花の量")] [Range(0f, 3f)] public float sparkAmount = 1f;
        [Tooltip("燃える破片（白く長く光る弾の破片）の量。1 = タングステン・鋼の弾、劣化ウラン弾は 2〜3")] [Range(0f, 4f)] public float burningFragments = 1f;
        [Tooltip("映画・ゲーム寄りの誇張。0 = 実写どおり（1〜2 コマの白い閃光と短い火花）、1 = ゲーム並み（橙の火の塊、長い火花の筋、漂う火の粉、強い光）")] [Range(0f, 1f)] public float cinematic = 0.6f;
        [Header("貫通の判定（ゲームが OutcomeOf で渡さないとき）")]
        [Tooltip("度: 正面の範囲（車体・砲塔の前から左右この角度まで）。正面は貫通しない")] [Range(0f, 90f)] public float frontArc = 35f;
        [Tooltip("度: 背面の範囲（後ろから左右この角度まで）。背面は必ず貫通する")] [Range(0f, 90f)] public float rearArc = 35f;
        [Tooltip("度: 側面でこれより立った角度（90 = 真横から直角）なら貫通")] [Range(0f, 90f)] public float sidePenetrateAngle = 60f;
        [Tooltip("度: これより浅い角度は跳ねる（正面・側面。炸薬の弾は跳ねずに表面で爆ぜる）")] [Range(0f, 60f)] public float ricochetBelow = 25f;
        [Tooltip("これより小さい弾（大きさ L。12.7 mm 0.18、30 mm 0.4、APFSDS 1.2）は戦車を貫通しない")] public float minPenetratingL = 0.3f;
        /// <summary>The game's penetration result for an impact (null: ImpactFX's own rule, see ArmourRule).</summary>
        public static System.Func<RoundImpact, ImpactOutcome> OutcomeOf;
        /// <summary>Debug: the outcome of the last impact on metal.</summary>
        public ImpactOutcome LastOutcome { get; private set; }
        [Tooltip("石が地面に残る時間（秒）")] public float stoneLinger = 8f;
        [Tooltip("跡が残る時間（秒、最後の 2 割で薄れる）")] public float markLife = 90f;
        [Tooltip("シーンの風（TankRigWind / WindZone / 既定のそよ風、突風あり）に毎フレーム従う。オフ = 下の wind のまま")] public bool sceneWind = true;
        public Vector3 wind = new Vector3(1.2f, 0f, 1.8f);
        Vector3 W(Vector3 pos) => Application.isPlaying && sceneWind ? FxWind.At(pos) : wind;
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
            public float burst;              // hot bits: the age (s) a steel spark bursts into a little star (0: never)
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

        /// <summary>Starts the effects' random numbers over (the same shot then looks the same: for side-by-side comparisons).</summary>
        public void Reseed(int seed) => rng = new System.Random(seed);

        /// <summary>Debug: impacts handled, explosions, fragment hits.</summary>
        public int Impacts { get; private set; }
        public int Explosions { get; private set; }
        public int FragmentHits { get; private set; }
        public int GroundShocks { get; private set; }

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
            var outcome = OutcomeOf != null ? OutcomeOf(imp) : ImpactOutcome.Auto;
            Hit(imp.point, imp.normal, imp.velocity, imp.angle, mass, imp.ricochet ? 0f : explosive, imp.collider, imp.ricochet, shaped, outcome);
        }

        /// <summary>
        /// Something landed: a round of <paramref name="massKg"/> at <paramref name="velocity"/>, carrying
        /// <paramref name="explosiveKg"/> of explosive (0: none), hitting <paramref name="hit"/> at <paramref name="point"/>.
        /// angle: degrees between its path and the surface (0 grazing). ricochet: it flies on (a lighter mark).
        /// shaped: a shaped charge (HEAT-FS): a smaller, quicker burst thrown out all round instead of a standing column.
        /// outcome: on armour, what the round did (Auto: the ricochet flag, else guessed - see ImpactOutcome).
        /// </summary>
        public void Hit(Vector3 point, Vector3 normal, Vector3 velocity, float angle, float massKg, float explosiveKg, Collider hit, bool ricochet = false, bool shaped = false,
                        ImpactOutcome outcome = ImpactOutcome.Auto)
        {
            if (outcome == ImpactOutcome.Ricochet) { ricochet = true; explosiveKg = 0f; }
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
            else if (surface == ImpactSurface.Hard)
            {
                Sparks(point, n, vdir, L, 0.5f, ImpactOutcome.Stopped, 0f, hit);
                Kinetic(point, n, along, vdir, L * 0.7f, graze, look, clods: false, cap: cap);
                if (ricochet && X <= 0f) RicochetStreak(point, n, vdir, speed, L, hit);
            }
            else
            {
                if (outcome == ImpactOutcome.Auto) outcome = ArmourRule(hit, vdir, angle, L, X, ricochet, shaped);
                LastOutcome = outcome;
                Armour(point, n, vdir, speed, L, X, outcome, hit);
            }
            if (X > 0f) Explosion(point, n, X, surface, look, shaped, vdir);
            if (marks && surface != ImpactSurface.Metal && (X > 0f || L > 0.25f))
                Mark(point, n, along, X > 0f ? 1.4f * X : 0.8f * L, X > 0f ? 1f : 1f + 3f * graze, X > 0f);
        }

        /// <summary>
        /// The plugin's own rule when the game does not say (the owner's, 2026-12-06), by which face of the tank was struck -
        /// the turret's facing for the turret, the hull's for the rest - seen from where the round came:
        ///   front (within frontArc of straight ahead): never through - glancing (below ricochetBelow) it skips off, else it is stopped;
        ///   side: square-on (sidePenetrateAngle and up) through, glancing it skips off, in between stopped;
        ///   rear (within rearArc of straight behind): always through.
        /// Small rounds (below minPenetratingL: machine guns) and high explosive never get through (a shaped charge does);
        /// explosive rounds never skip (their fuze).
        /// Something that is not a tank: stopped (or the ballistics' ricochet).
        /// </summary>
        public ImpactOutcome ArmourRule(Collider hit, Vector3 vdir, float angle, float L, float X, bool ricochet, bool shaped = false)
        {
            var tank = hit ? hit.GetComponentInParent<TankController>() : null;
            ImpactOutcome o;
            if (!tank) o = ricochet ? ImpactOutcome.Ricochet : ImpactOutcome.Stopped;
            else
            {
                // the face's front: the tank's for the hull, the gun's for the turret (the hull / turret parts' own axes are
                // the modelling tool's - an imported model's hull 'forward' may point up - so they are not used)
                bool onTurret = tank.turret && hit.transform.IsChildOf(tank.turret);
                Transform bore = tank.muzzle ? tank.muzzle : tank.gun;
                Vector3 up = tank.transform.up;
                Vector3 front = Vector3.ProjectOnPlane(onTurret && bore ? bore.forward : tank.transform.forward, up);
                if (front.sqrMagnitude < 1e-6f) front = Vector3.ProjectOnPlane(tank.transform.forward, up);
                Vector3 from = Vector3.ProjectOnPlane(-vdir, up);   // towards where it came from, flat
                float az = from.sqrMagnitude > 1e-8f ? Vector3.Angle(from, front) : 90f;   // 0 from straight ahead .. 180 from behind
                bool glancing = angle < ricochetBelow;
                if (az >= 180f - rearArc) o = ImpactOutcome.Penetrated;
                else if (az <= frontArc) o = glancing || ricochet ? ImpactOutcome.Ricochet : ImpactOutcome.Stopped;
                else o = angle >= sidePenetrateAngle ? ImpactOutcome.Penetrated : glancing || ricochet ? ImpactOutcome.Ricochet : ImpactOutcome.Stopped;
                if (o == ImpactOutcome.Penetrated && (X > 0f ? !shaped : L < minPenetratingL)) o = ricochet ? ImpactOutcome.Ricochet : ImpactOutcome.Stopped;   // (high explosive bursts on the plate)
            }
            if (o == ImpactOutcome.Ricochet && X > 0f) o = ImpactOutcome.Stopped;   // a fuzed round bursts where it strikes
            return o;
        }

        // ---- a round on armour (TANK_HIT_FX_STUDY.md, phase 1)
        void Armour(Vector3 point, Vector3 n, Vector3 vdir, float speed, float L, float X, ImpactOutcome outcome, Collider hit)
        {
            bool pen = outcome == ImpactOutcome.Penetrated, rico = outcome == ImpactOutcome.Ricochet;
            float fast = Mathf.Clamp01((speed - 250f) / 350f);   // only a fast round flashes and throws burning bits (not a falling wreck)
            if (X <= 0f)
            {
                // B: the flash - 1-2 frames of white, and a light as short (a thick plate flashes brighter and longer)
                float cine = cinematic * fast;
                if (fast > 0f)
                {
                    float k = (pen ? 1.25f : rico ? 0.55f : 1f) * fast;
                    Core(point + n * 0.06f, (0.1f + 0.75f * L) * k * (1f + 0.8f * cine), 0.03f + 0.03f * cine, 3e6f);
                    if (L > 0.3f) Light(point + n * 0.5f, 1.2e6f * L * L * k * (1f + 2f * cine), 0.035f + 0.05f * cine);   // (in daylight it hardly lights the hull)
                    if (cine > 0f) ImpactBurst(point, n, vdir, L, outcome, cine, hit);
                }
                // C: steel sparks and burning fragments (more and longer streaked as the look goes cinematic)
                float burning = Mathf.Clamp01((L - 0.3f) / 0.6f) * burningFragments * fast * (rico ? 0.4f : 1f);
                Sparks(point, n, vdir, L, (rico ? 0.7f : 1f) * (1f + 0.8f * cine), outcome, burning, hit, streak: 1f + 0.8f * cine);
                // D: the round itself, glowing as it flies off
                if (rico) RicochetStreak(point, n, vdir, speed, L, hit, whoosh: true);
            }
            else
            {
                // E's sparks: the warhead's body and fuze, out all round (the soot and flash are the explosion's)
                Sparks(point, n, -n, 0.4f + 0.3f * X, 1f, ImpactOutcome.Stopped, 0.3f * burningFragments, hit, radial: true);
            }
            // A: the vehicle's dust and paint knocked off, a pale cloud bulging out over 2-3 frames
            VehicleDust(point, n, vdir, X > 0f ? 0.45f * X : L * (pen ? 0.9f : rico ? 0.5f : 1f), X > 0f, rico);   // (a burst's own smoke is the main thing)
        }

        /// <summary>A: the dust, dried mud and paint knocked off the hull - a pale, lumpy cloud that bulges out from the hit in
        /// a few frames (from range the most visible thing about a hit: 2-3 times the hull for an APFSDS) and drifts.</summary>
        void VehicleDust(Vector3 point, Vector3 n, Vector3 vdir, float s, bool blast, bool rico = false)
        {
            if (vehicleDustAmount <= 0f || s <= 0.02f) return;
            float ss = Mathf.Sqrt(s);
            Vector3 refl = Vector3.Reflect(vdir, n);
            Vector3 axis = (n * 1.4f + refl * (blast ? 0f : 0.6f)).normalized;
            Vector3 t0 = Perp(n), t1 = Vector3.Cross(n, t0);
            var atl = FlashAtlas.Default;
            int sA = atl != null ? atl.Slice("hit puff") : -1, sB = atl != null ? atl.Slice("hit puff b") : -1, sW = atl != null ? atl.Slice("hit wisp") : -1;
            if (sA >= 0 && sB >= 0)
            {
                // the baked puffs (bursts simulated in the air, even all round: lumpy, nothing cut off under them), round
                // cards (the same width from any side), each in its own size and time (Hopkinson: a smaller puff plays
                // faster), each thrown off the plate its own way and stopped by the air: the main cloud out of the hit
                // (leaning the way the round went on - well along it for a ricochet), more round it for a heavy hit, and
                // thin wisps shaken off the plate round it, sliding out along it
                float amt = Mathf.Min(1.5f, vehicleDustAmount);
                Vector3 outDir = blast ? n : (n * 1.2f + refl * (rico ? 0.9f : 0.3f)).normalized;
                int nm = s > 0.45f ? 3 : s > 0.2f ? 2 : 1;
                for (int i = 0; i < nm; i++)
                {
                    float k = (i == 0 ? 0.5f : 0.26f + 0.18f * R()) * s;
                    Vector3 d = i == 0 ? outDir : Cone(outDir, 60f);
                    Vector3 off = d * (i == 0 ? 0.7f : 0.8f + 0.5f * R()) * s;   // (its middle well off the plate: a card close to it faded into it, only its top showed - a column)
                    Color c = Color.Lerp(vehicleDust, vehicleDust * 0.85f, R());
                    Baked(R() < 0.5f ? sA : sB, point + off, k * PuffGrow, null, Mathf.Clamp(k * 1.3f, 0.3f, 1.2f), (0.8f - 0.1f * i) * amt, c, 0f, 2.2f, 0f, 0.3f * s,   // (baked 7 s: it plays almost to the end, held only briefly)
                          vel: d * (i == 0 ? 3.5f : 4.5f + 3f * R()) * ss, drag: 2.2f, raised: true, soft: 0.4f);
                }
                int ns = s > 0.25f ? 2 + Mathf.RoundToInt(2f * R()) : 0;
                for (int i = 0; i < ns; i++)
                {
                    float a = R() * 6.283f, k = (sW >= 0 ? 0.3f + 0.2f * R() : 0.15f + 0.1f * R()) * s;
                    Vector3 tang = t0 * Mathf.Cos(a) + t1 * Mathf.Sin(a);
                    Baked(sW >= 0 ? sW : sB, point + n * 0.35f * s + tang * (0.4f + 0.5f * R()) * s, k * (sW >= 0 ? WispGrow : PuffGrow), null, Mathf.Clamp(k * 1.6f, 0.3f, 1f),
                          0.55f * amt, Color.Lerp(vehicleDust, Color.white, 0.1f), 0f, 1.6f, 0f, 0.2f * s,
                          vel: (tang * (2f + 3f * R()) + n * 0.6f) * ss, drag: 2.5f, raised: true, delay: 0.01f * R(), soft: 0.3f);
                }
                return;
            }
            // (an atlas without them: soft lumps)
            // lumps: most bulge straight out of the hit, some shaken off the plate round it (the whole hull rings)
            int nd = Mathf.Clamp(Mathf.RoundToInt((3f + 12f * s) * vehicleDustAmount), 1, 22);
            for (int i = 0; i < nd; i++)
            {
                bool shaken = i % 5 >= 3;
                Vector3 d = shaken ? Cone(n, 40f) : Cone(axis, 70f);
                float a = R() * 6.283f, rr = (0.3f + 0.7f * R()) * 1.1f * s;
                Vector3 at = point + n * 0.15f * s + (shaken ? (t0 * Mathf.Cos(a) + t1 * Mathf.Sin(a)) * rr : d * 0.25f * s);
                float w = (0.32f + 0.35f * R()) * s * (shaken ? 0.8f : 1f);
                Color c = Color.Lerp(vehicleDust, vehicleDust * 0.8f, R());
                Dust(at, c, w, 1.7f + 0.6f * R(), 0.55f + 0.25f * R(), d * (shaken ? 3f + 4f * R() : 10f + 22f * R()) * ss,
                     (2.2f + 2.2f * R()) * (0.7f + 0.3f * ss), 8f, 0.08f, 0.06f, 0.003f * i);
            }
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

        /// <summary>The blast wave of a big explosion on a vehicle (an ammunition fire throwing the turret off) running out
        /// over the ground round it: the loose stuff on the ground - clods, grit, stones - is picked up all round the hull and
        /// thrown outwards and up, and a ring of dust is pushed out flat along the ground. 'centre' is the blast's centre;
        /// nothing is picked up under anything that belongs to 'ignore' (the hull, the turret); 'inner'..'outer' (m) is the
        /// ring the wave throws things from; 'power' scales the amount and the speed (1 = a main battle tank's magazine).</summary>
        public void GroundShock(Vector3 centre, float inner, float outer, float power, params Transform[] ignore)
        {
            float k = Mathf.Sqrt(Mathf.Max(power, 0.05f));
            int n = Mathf.RoundToInt(420f * power * debrisAmount);
            int nd = Mathf.RoundToInt(90f * power * dustAmount);
            float falloff = 0.45f * (outer - inner) + 1f;
            if (rocks == null) rocks = GroundLook.MakeRocks(6);
            for (int i = 0, tries = 0; i < n + nd && tries < (n + nd) * 3; tries++)
            {
                bool dust = i >= n;
                float az = R() * Mathf.PI * 2f;
                Vector3 outDir = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az));
                float r = Mathf.Lerp(inner, outer, dust ? Mathf.Sqrt(R()) * 0.7f : Mathf.Pow(R(), 1.5f));
                Vector3 top = centre + outDir * r + Vector3.up * 8f;
                // the ground there (nothing under the hull: the first thing straight down is the tank)
                int hits = Physics.RaycastNonAlloc(top, Vector3.down, GroundLook.Hits, 30f, ~0, QueryTriggerInteraction.Ignore);
                RaycastHit g = default; float best = float.MaxValue; bool mine = false;
                for (int hi = 0; hi < hits; hi++)
                {
                    var h = GroundLook.Hits[hi];
                    if (h.distance >= best) continue;
                    best = h.distance; g = h;
                    mine = false;
                    foreach (var t in ignore) if (t && h.collider.transform.IsChildOf(t)) { mine = true; break; }
                }
                if (best == float.MaxValue || mine) continue;
                i++;
                var surface = SurfaceOf(g.collider);
                if (surface == ImpactSurface.Metal) continue;
                Look look = LookAt(g.point, g.collider);
                float s = 0.35f + 0.65f / (1f + ((r - inner) / falloff) * ((r - inner) / falloff));   // weaker further out
                float gy = g.point.y;
                Vector3 nrm = g.normal.sqrMagnitude > 0.5f ? g.normal : Vector3.up;
                Vector3 at = g.point + nrm * 0.04f;
                float arrive = r / (420f + 200f * s);   // when the wave gets there (supersonic near the hull)
                if (dust)
                {
                    // the dust kicked up and pushed out flat: a fast ring racing out over the ground, braked by the air
                    // (smooth, low, many: lumpy round puffs read as a ring of cotton balls)
                    float w = (0.45f + 0.45f * R()) * k;
                    Dust(at + Vector3.up * w * 0.2f, Color.Lerp(look.dust, look.soil, 0.15f + 0.35f * R()), w, 3.5f + 1.5f * R(), 0.3f + 0.25f * s,
                         outDir * (18f + 18f * R()) * s * k + Vector3.up * (0.4f + 1.2f * R()), 2.5f + 2.5f * R(), 2.0f, 0.1f, 0.3f, arrive, billow: false);
                    continue;
                }
                float pick = R();
                Vector3 dir = (outDir * Mathf.Cos(0.35f * (R() - 0.5f)) + Vector3.Cross(Vector3.up, outDir) * 0.25f * (R() - 0.5f)).normalized;
                if (pick < 0.45f && surface == ImpactSurface.Soil)
                {
                    // clods: lumps of the ground, trailing a little dust where the big ones come down
                    float w = (0.04f + 0.14f * Mathf.Pow(R(), 2.2f)) * (0.7f + 0.4f * s);
                    float sp = (7f + 16f * R()) * s * k * Mathf.Clamp(Mathf.Sqrt(0.06f / w), 0.7f, 1.4f);
                    Vector3 v = dir * sp + Vector3.up * sp * (0.35f + 0.6f * R());
                    Fall(new GunFlashFX.Particle
                    {
                        pos = at, type = (float)GunFlashFX.PType.Mud, axis = -v.normalized, width = w, intensity = 0.9f, seed = R() * 100f, life = 1f,
                        extra = new Vector4(look.soil.r * (0.75f + 0.45f * R()), look.soil.g * (0.75f + 0.45f * R()), look.soil.b * (0.75f + 0.45f * R()), 0.035f),
                    }, v, 0.9f, 0.4f, gy, w > 0.07f, look.dust);
                }
                else if (pick < 0.75f)
                {
                    // grit: fast and low
                    Vector3 v = dir * (12f + 22f * R()) * s * k + Vector3.up * (2f + 8f * R()) * s * k;
                    Fall(new GunFlashFX.Particle
                    {
                        pos = at, type = (float)GunFlashFX.PType.Grain, axis = new Vector3(look.soil.r, look.soil.g, look.soil.b),
                        width = 0.008f + 0.014f * R(), intensity = 1f, seed = R() * 100f, life = 1f,
                    }, v, 2.5f, 0.3f, gy, false, look.dust);
                }
                else if (look.shades != null && stones.Count < maxStones)
                {
                    // stones (lit meshes of the ground's own look): they tumble out and lie where they land
                    float size = Mathf.Lerp(0.02f, 0.2f, Mathf.Pow(R(), 3f));
                    float sp = (6f + 15f * R()) * s * k * Mathf.Clamp(Mathf.Sqrt(0.04f / size), 0.6f, 1.5f);
                    stones.Add(new Stone
                    {
                        pos = at + Vector3.up * size * 0.5f, vel = dir * sp + Vector3.up * sp * (0.3f + 0.7f * R()),
                        spin = Random.insideUnitSphere * 900f, rot = Random.rotationUniform, size = size, groundY = gy,
                        shape = rng.Next(rocks.Length), mat = look.shades[rng.Next(look.shades.Length)],
                    });
                }
            }
            GroundShocks++;
        }

        // ---- an explosion (HE, HEAT, autocannon HE)
        void Explosion(Vector3 point, Vector3 n, float X, ImpactSurface surface, Look look, bool shaped = false, Vector3 vdir = default)
        {
            Explosions++;
            float sx = Mathf.Sqrt(X);
            Vector3 c = point + n * 0.15f * X;
            if (surface == ImpactSurface.Metal && shaped) { HeatBurst(c, n, X); return; }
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
            bool ground = surface != ImpactSurface.Metal;
            Light(c + n * 0.5f * X, (ground ? 3e7f : 6e6f) * X * X, 0.12f * sx);   // (on a tank the light is close to the hull: less of it)
            Color smokeCol = Color.Lerp(new Color(0.10f, 0.095f, 0.09f), look.soil, ground ? 0.35f : 0f);
            if (!ground) { if (!SootCards(c, n, X, smokeCol, 0.55f, 0.9f)) DarkSmoke(c, n, X, smokeCol); return; }   // on a tank: no soil, the products' smoke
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

        /// <summary>A burst's products in the air (on armour): the baked soot burst (lumpy, glowing for its first moments, black,
        /// nothing cut off under it) - one card of size kMain x X and two smaller ones beside it. False: no such slice.</summary>
        bool SootCards(Vector3 c, Vector3 n, float X, Color col, float kMain, float stretch)
        {
            var at = FlashAtlas.Default;
            int sl = at != null ? at.Slice("soot burst") : -1;
            if (sl < 0) return false;
            float amt = Mathf.Min(1.5f, dustAmount);
            float sx = Mathf.Sqrt(X);
            Baked(sl, c + n * 0.6f * X, kMain * X * SootGrow, null, stretch * sx, amt, col, burstGlow * 0.35f, 2.5f, 0f, 0.4f,
                  vel: n * 4f * sx, drag: 2.5f, raised: true, soft: 0.5f);   // (the flash is the Core and the flames: the products only glow faintly)
            for (int i = 0; i < 2; i++)
            {
                Vector3 d = Cone(n, 70f);
                Baked(sl, c + d * 0.6f * X, (0.3f + 0.15f * R()) * X * SootGrow, null, 0.6f * stretch * sx, 0.8f * amt,
                      Color.Lerp(col, new Color(0.16f, 0.15f, 0.14f), 0.4f * R()), burstGlow * 0.2f, 2f, 0f, 0.3f,
                      vel: d * (5f + 4f * R()) * sx, drag: 2.5f, raised: true, soft: 0.5f);
            }
            return true;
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

        /// <summary>E: a shaped charge bursting on armour - a few frames of orange-white flash, a dark grey-black soot puff that
        /// grows to about the size of a turret in half a second and then drifts off (the jet itself is not seen).
        /// (Its fragments' sparks and the vehicle's dust come from Armour.)</summary>
        void HeatBurst(Vector3 c, Vector3 n, float X)
        {
            float sx = Mathf.Sqrt(X);
            float cb = 1f + 0.6f * cinematic;   // (the game look: a bigger, longer fireball)
            Core(c, 1.2f * X * cb, 0.05f * cb, 3e6f);
            int nf = 3 + Mathf.RoundToInt(2f * R() + 4f * cinematic);
            for (int i = 0; i < nf; i++)
            {
                Vector3 d = Cone(n, 80f);
                Add(new GunFlashFX.Particle
                {
                    pos = c + d * 0.25f * X, type = (float)GunFlashFX.PType.Fire, width = (0.45f + 0.35f * R()) * X * cb, intensity = 2e6f, seed = R() * 100f, life = 1f,
                }, (0.05f + 0.05f * R()) * sx * cb, d * (8f + 10f * R()) * sx, 9f, 0f, 0f);
            }
            Light(c + n * 0.5f * X, 2e6f * X * X * (1f + 2f * cinematic), 0.07f * sx * cb);
            // the soot: thrown out fast and stopped hard by the air, so it stands as a lumpy ball in about half a second
            Color soot = new Color(0.075f, 0.07f, 0.066f);
            if (SootCards(c, n, X, soot, 0.55f, 0.75f)) return;
            int ns = Mathf.RoundToInt((11f + 5f * X) * dustAmount);
            for (int i = 0; i < ns; i++)
            {
                Vector3 d = Cone(n, 85f);
                Dust(c + d * 0.2f * X, Color.Lerp(soot, new Color(0.16f, 0.15f, 0.14f), 0.5f * R() * R()), (0.7f + 0.35f * R()) * X, 1.2f + 0.5f * R(), 0.75f + 0.2f * R(),
                     d * (9f + 9f * R()) * sx, (4.5f + 3f * R()) * (0.8f + 0.2f * X), 6f, 0.1f, 0.35f, 0.01f * R());
            }
        }

        /// <summary>
        /// C: sparks off metal or stone. Steel sparks: hot bits of the armour and the round, gold cooling to orange, short;
        /// about a third burst into a little star as their carbon burns. Burning fragments (burning > 0: count against the
        /// round's size): white, bigger, 0.5-2 s, twinkling, falling (many with depleted uranium).
        /// Direction: stopped / ricochet - splashed out along the surface toward the reflection (wide for a square hit,
        /// a narrow fan ahead for a glancing one); penetrated - mostly on along the shot line (into the vehicle: seen only
        /// through openings) with some blown back out of the hole; radial - out all round (a warhead's fragments).
        /// </summary>
        void Sparks(Vector3 point, Vector3 n, Vector3 vdir, float L, float k, ImpactOutcome outcome = ImpactOutcome.Stopped, float burning = 0f, Collider hit = null, bool radial = false, float streak = 1f)
        {
            float sl = 0.6f + 0.4f * Mathf.Sqrt(L);
            float gy = burning > 0f ? GroundUnder(point, hit) : -1e6f;
            int ns = Mathf.Clamp(Mathf.RoundToInt((10f + 40f * L) * k * sparkAmount), Mathf.Min(3, Mathf.CeilToInt(3f * sparkAmount)), 140);
            for (int i = 0; i < ns; i++)
            {
                Vector3 d = SparkDir(n, vdir, outcome, radial, 1f);
                float sp = (15f + 45f * R()) * sl * (outcome == ImpactOutcome.Penetrated && Vector3.Dot(d, n) < 0f ? 1.6f : 1f);
                float heat = 0.66f + 0.2f * R();
                HotBit(point + n * 0.02f, d * sp * (0.8f + 0.2f * streak), 0.0035f * (1f + 0.6f * L), 1.3e5f, 0.2f + 0.35f * R(), heat, 0.45f, 0, 0.004f * streak, 1.5f, 9.81f, -1e6f,
                       R() < 0.35f ? 0f : -1f);
            }
            int nb = Mathf.Clamp(Mathf.RoundToInt((3f + 14f * L) * burning), 0, 60);
            for (int i = 0; i < nb; i++)
            {
                Vector3 d = SparkDir(n, vdir, outcome, radial, 1.25f);
                float sp = (6f + 28f * R()) * sl;
                float life = 0.5f + 1.5f * R() * R();
                HotBit(point + n * 0.03f, d * sp, (0.007f + 0.007f * R()) * (0.8f + 0.4f * L), 2.5e5f, life, 1.12f + 0.1f * R(), 0.35f, 1, 0.006f, 0.7f, 9.81f, gy);
            }
        }

        Vector3 SparkDir(Vector3 n, Vector3 vdir, ImpactOutcome outcome, bool radial, float wider)
        {
            if (radial)
            {
                Vector3 r = Cone(n, 88f);
                return (Vector3.ProjectOnPlane(r, n) * 1.3f + n * Mathf.Max(0.08f, Vector3.Dot(r, n)) * 0.6f).normalized;
            }
            if (outcome == ImpactOutcome.Penetrated)
                return R() < 0.4f ? Cone(vdir, 30f * wider) : Cone((n * 0.8f - vdir * 0.4f).normalized, 45f * wider);   // on into the vehicle (behind-armour cone) / back out of the hole
            float headOn = Mathf.Clamp01(Vector3.Dot(-vdir, n));   // 1 straight in .. 0 grazing
            Vector3 refl = Vector3.Reflect(vdir, n);
            Vector3 d = Cone(refl, (20f + 60f * headOn) * wider);
            float up = Mathf.Max(Vector3.Dot(d, n), 0f);
            d = Vector3.ProjectOnPlane(d, n) + n * Mathf.Max(up * (1f - 0.6f * headOn), 0.04f);   // a splash along the plate, not a fountain
            return d.normalized;
        }

        /// <summary>The game / film look of a hit (cinematic: 0..1): a burst of orange-white fire out of the hit for a tenth
        /// of a second (blown back out of the hole for a penetration, thrown along the bounce for a ricochet) and embers
        /// floating off it. (World of Tanks 2.4 draws a non-penetration as a fiery burst about twice a turret with long
        /// streak sparks and embers, gone to a grey haze in half a second; real footage shows only a frame or two of white.)</summary>
        void ImpactBurst(Vector3 point, Vector3 n, Vector3 vdir, float L, ImpactOutcome outcome, float c, Collider hit)
        {
            bool pen = outcome == ImpactOutcome.Penetrated, rico = outcome == ImpactOutcome.Ricochet;
            Vector3 refl = Vector3.Reflect(vdir, n);
            Vector3 axis = rico ? (refl + n * 0.3f).normalized : pen ? (n * 0.8f - vdir * 0.4f).normalized : n;
            float s = Mathf.Clamp(L, 0.15f, 1.6f) * (pen ? 1.25f : rico ? 0.75f : 1f) * c, ss = Mathf.Sqrt(s);
            int nf = 6 + Mathf.RoundToInt(4f * R());
            for (int i = 0; i < nf; i++)
            {
                Vector3 d = Cone(axis, rico ? 25f : 70f);
                Add(new GunFlashFX.Particle
                {
                    pos = point + n * 0.1f + d * 0.25f * s, type = (float)GunFlashFX.PType.Fire, width = (0.5f + 0.45f * R()) * s, intensity = 9e5f, seed = R() * 100f, life = 1f,
                }, (0.12f + 0.12f * R()) * (0.7f + 0.3f * ss), d * (6f + 9f * R()) * ss * (rico ? 1.8f : 1f), 7f, 0f, 0f, 0.01f * R());
            }
            // embers: orange, small, twinkling, carried off slowly (they hang in the smoke)
            float gy = GroundUnder(point, hit);
            int ne = Mathf.Clamp(Mathf.RoundToInt((8f + 25f * L) * c * sparkAmount), 0, 80);
            for (int i = 0; i < ne; i++)
            {
                Vector3 d = Cone(axis, rico ? 35f : 80f);
                HotBit(point + n * 0.05f, d * (2f + 9f * R()) * ss, 0.004f + 0.004f * R(), 8e4f, 0.6f + 1.0f * R(), 0.8f + 0.12f * R(), 0.3f, 1, 0.003f, 2.5f, 2.5f, gy);
            }
        }

        /// <summary>D: a ricochet - the round itself, heated white by the strike, flying off (not the tracer: every round).
        /// whoosh: with it, along the same line, a tight fan of fast long sparks and a string of thin smoke torn off with it
        /// (the game / film read of a bounce: everything streams off the way the round went).</summary>
        void RicochetStreak(Vector3 point, Vector3 n, Vector3 vdir, float speed, float L, Collider hit, bool whoosh = false)
        {
            if (speed < 120f) return;
            Vector3 refl = Vector3.Reflect(vdir, n);
            Vector3 side = Vector3.Cross(n, refl);
            refl = Quaternion.AngleAxis((R() - 0.5f) * 36f, n) * refl;
            refl = Quaternion.AngleAxis(-(2f + 12f * R()), side.sqrMagnitude > 1e-6f ? side.normalized : Vector3.right) * refl;
            if (Vector3.Dot(refl, n) < 0.05f) refl = (refl + n * 0.1f).normalized;
            float v = speed * (0.35f + 0.25f * R());
            float big = Mathf.Clamp(L, 0.1f, 1.4f);
            HotBit(point + n * 0.05f, refl * v, 0.012f + 0.02f * big, 1.2e6f * (0.4f + big), 0.25f + 0.3f * big, 1.2f, 0.5f, 2, 0.012f, 0.05f, 9.81f, -1e6f);
            if (whoosh) RicochetWhoosh(point, n, refl, L);
        }

        /// <summary>A ricochet's whoosh along the bounce (dir): sparks in a tight fan, fast and long-streaked, and thin smoke
        /// strung out along it - the first torn off fastest and flung furthest, all stopped hard by the air.</summary>
        void RicochetWhoosh(Vector3 point, Vector3 n, Vector3 dir, float L)
        {
            float s = Mathf.Clamp(L, 0.15f, 1.5f), ss = Mathf.Sqrt(s);
            int ns = Mathf.Clamp(Mathf.RoundToInt((12f + 40f * L) * sparkAmount), 4, 120);
            for (int i = 0; i < ns; i++)
            {
                Vector3 d = Cone(dir, 3f + 15f * R() * R());
                if (Vector3.Dot(d, n) < 0.02f) d = (d + n * 0.05f).normalized;
                HotBit(point + n * 0.03f, d * (60f + 90f * R()) * ss, 0.003f * (1f + 0.6f * L), 1.5e5f, 0.12f + 0.25f * R(), 0.75f + 0.25f * R(), 0.5f, 0, 0.006f, 2f, 9.81f, -1e6f,
                       R() < 0.25f ? 0f : -1f);
            }
            var atl = FlashAtlas.Default;
            int sW = atl != null ? atl.Slice("hit wisp") : -1;
            if (sW < 0 || vehicleDustAmount <= 0f) return;
            float amt = Mathf.Min(1.5f, vehicleDustAmount);
            int nw = 3 + Mathf.RoundToInt(2f * s);
            for (int i = 0; i < nw; i++)
            {
                float f = (i + 0.5f) / nw;
                Vector3 d = Cone(dir, 8f);
                float k = (0.3f + 0.3f * f) * s;
                Color c = Color.Lerp(vehicleDust, new Color(0.55f, 0.54f, 0.52f), 0.4f + 0.3f * R());
                Baked(sW, point + n * 0.3f * s + d * 0.3f * s * f, k * WispGrow, null, Mathf.Clamp(k * 1.6f, 0.3f, 1f), Mathf.Min(1f, (0.95f - 0.25f * f) * amt), c, 0f, 1.2f, 0f, 0.15f * s,
                      vel: d * (6f + 36f * (1f - f)) * ss, drag: 4f, raised: true, delay: 0.004f * i, soft: 0.3f);
            }
        }

        /// <summary>A hot bit of metal drawn as a streak (Spark): heat on the GFBlackbody scale (0.75 gold, 1 white, above whiter),
        /// cooling by 'cool' over its life; kind 0 steel spark, 1 burning fragment (twinkles), 2 ricocheting round; shutter:
        /// its streak = speed x shutter. burst: -1 none, 0 picks an age.</summary>
        void HotBit(Vector3 pos, Vector3 vel, float width, float radiance, float life, float heat, float cool, int kind, float shutter, float drag, float gravity, float groundY, float burst = -1f)
        {
            if (puffs.Count >= maxParticles) return;
            puffs.Add(new Puff
            {
                p = new GunFlashFX.Particle
                {
                    pos = pos, type = (float)GunFlashFX.PType.Spark, axis = vel.sqrMagnitude > 1e-6f ? vel.normalized : Vector3.up, vel = vel, width = width, intensity = radiance,
                    seed = R() * 100f, life = 1f, extra = new Vector4(heat, kind, shutter, cool),
                },
                life = Mathf.Max(life, 0.02f), vel = vel, drag = drag, gravity = gravity, groundY = groundY, slice = -1, albedo = Color.black,
                burst = burst >= 0f ? life * (0.35f + 0.45f * R()) : 0f,
            });
        }

        /// <summary>A steel spark's carbon burst: a few tiny, brighter sparks thrown out round it, and the spark is gone.</summary>
        void StarBurst(in Puff q)
        {
            float heat = q.p.extra.x - q.p.extra.w * (q.age / q.life) + 0.12f;
            int nc = 3 + Mathf.RoundToInt(2f * R());
            for (int i = 0; i < nc; i++)
            {
                Vector3 v = q.vel * 0.35f + Cone(q.vel.sqrMagnitude > 1e-4f ? q.vel.normalized : Vector3.up, 150f) * (3f + 6f * R());
                HotBit(q.p.pos, v, q.p.width * 0.6f, q.p.intensity * 1.2f, 0.05f + 0.08f * R(), heat, 0.6f, 0, 0.004f, 3f, 4f, -1e6f);
            }
        }

        /// <summary>The ground under a hit on something (a tank): the terrain, else the first thing below that is not part of it.</summary>
        float GroundUnder(Vector3 p, Collider hit)
        {
            var ter = Terrain.activeTerrain;
            if (ter) return ter.SampleHeight(p) + ter.transform.position.y;
            Transform root = hit ? (hit.attachedRigidbody ? hit.attachedRigidbody.transform : hit.transform.root) : null;
            float best = p.y - 3f, bd = 1e9f;
            foreach (var h in Physics.RaycastAll(p + Vector3.up * 0.1f, Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore))
                if (h.distance < bd && (!root || !h.transform.IsChildOf(root))) { bd = h.distance; best = h.point.y; }
            return best;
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
        /// width seen from any side), its time stretched by 'stretch', with its top-down partner where the atlas has one.
        /// vel / drag: thrown off (slowed by the air to the wind's drift); raised: a cloud baked in the air (its top-down
        /// partner faces the camera instead of lying flat).</summary>
        // the puffs in the air are baked mass-true now (the old bakes swelled 20-60x into a '+' of streaks): their clouds are
        // about 0.55-0.65 as wide, so their cards are drawn this much larger (the play speed still from the unscaled size)
        const float PuffGrow = 1.5f, SootGrow = 1.7f, WispGrow = 1.4f;

        void Baked(int slice, Vector3 ground, float k, Vector3? dir, float stretch, float opacity, Color albedo, float emission = 0f, float fadeOut = 1.2f, float lifeCap = 0f, float linger = 0f, float endT = 0f,
                   Vector3 vel = default, float drag = 0.5f, bool raised = false, float delay = 0f, float soft = 1.5f)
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
                    extra2 = new Vector4((R() - 0.5f) * 0.08f, soft, 1.0f, (oriented ? 1f : -1f) * (10f + Mathf.Repeat(yaw + Mathf.PI, 2f * Mathf.PI) - Mathf.PI)),
                },
                life = life, slice = slice, bake0 = tm.x, rate = rate, bakeEnd = bakeEnd, opacity = Mathf.Min(1f, opacity), fadeIn = 0.01f, fadeOut = fadeOut,
                drag = drag, windK = 0.8f, rise = 0.1f, groundY = -1e6f, vel = vel, delay = delay,
            };
            puffs.Add(q);
            if (top < 0 || oriented) return;   // (a raised cloud has no flat partner)
            q.p.pos = pos + Vector3.up * (at.place[top].y - pl.y) * k;
            q.p.width = half * at.timing[top].w / Mathf.Max(tm.w, 1e-3f);
            q.p.extra.x = 3f + (raised ? 50f : 20f); q.p.extra.y = top; q.p.extra2.y = Mathf.Min(soft, 1.0f);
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

        /// <summary>A scorch mark on the ground (burning wrecks, spot fires).</summary>
        public void Scorch(Vector3 point, Vector3 normal, float radius)
        {
            if (marks) Mark(point, normal.sqrMagnitude > 0.5f ? normal.normalized : Vector3.up, Vector3.forward, radius, 1f, true);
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

        /// <summary>What a collider is: a tank (metal), something hard (concrete, rock, asphalt...) or soil.</summary>
        public ImpactSurface SurfaceOf(Collider c)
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
                    if (q.burst > 0f && q.age >= q.burst) { q.burst = 0f; StarBurst(q); puffs[i] = q; puffs.RemoveAt(i); continue; }
                    q.vel.y -= q.gravity * dt;
                    q.vel = FxWind.Drag(q.vel, W(q.p.pos), q.drag, dt);   // (drag against the moving air: light bits drift, clods hardly)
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
                    if (q.windK > 0f) q.vel += (W(q.p.pos) * (q.windK * (q.slice >= 0 ? FlashAtlas.FootShare(q.p) : 1f)) + Vector3.up * q.rise - q.vel) * (1f - Mathf.Exp(-Mathf.Max(q.drag, 0.3f) * dt));   // (a baked cloud: its foot; the wind bends its top - Shear)
                    else if (q.drag > 0f) q.vel = FxWind.Drag(q.vel, W(q.p.pos), q.drag, dt);
                    q.p.pos += q.vel * dt;
                    if (q.slice >= 0)
                    {
                        FlashAtlas.Shear(ref q.p, q.vel, W(q.p.pos), q.windK, q.age, dt);
                        float bt = q.bake0 + q.age * q.rate;
                        if (bt > q.bakeEnd) q.p.width *= 1f + FlashAtlas.LingerGrowth(q.bakeEnd, q.rate, (bt - q.bakeEnd) / q.rate) * dt;   // (held on its last frame: still spreading)
                        q.p.length = FlashAtlas.Default.FrameAt(q.slice, Mathf.Min(bt, q.bakeEnd));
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
