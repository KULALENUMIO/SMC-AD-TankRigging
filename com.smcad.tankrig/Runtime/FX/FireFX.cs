// Fires: what burning wrecks (TankWreck) and the spot fires round them show, drawn by GunFlashPass like the other
// effects (VFX_Research/KILL_FX_PLAN.md; looks checked against footage in VFX_Research/KillRefs).
//   a fire source  flame tongues (screen-laid streaks, round seen end-on), smoke puffs above them (black fuel smoke,
//                  white propellant smoke, or a mix), embers, a flickering light. Its fire / smoke (0..1) are driven
//                  by its owner. Kinds: flames over an area (an engine deck, a hull), a jet (out of a hatch, up), a
//                  ring (out of the turret ring's gap, sideways) and ground fire (spilled fuel, a spot fire)
//   brands         burning bits flying off (ballistic, raycast): a flame and a smoke trail - white for propellant
//                  charges flying like rockets; where a burning one lands on ground that burns: a spot fire and a scorch
//   detonations    an ammunition detonation / a secondary explosion: a flash, burning gas rising into a mushroom of
//                  black smoke, propellant charges and burning bits thrown out, sparks, a big flash of light
// One for the scene (Ensure).
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace TankRig.FX
{
    public enum FireKind { Flames, Jet, Ring, Ground }

    /// <summary>One fire (made by <see cref="FireFX.AddSource"/>). Change fire / smoke each frame to drive it.</summary>
    public class FireSource
    {
        public Transform anchor;            // follows this (null: 'local' is in the world)
        public Vector3 local;               // where, in the anchor's space
        public FireKind kind;
        public float radius = 0.5f;         // m: the area the flames come out of (a jet: its mouth)
        public Vector2 rect;                // > 0: a rectangle instead (half its width / length, m), e.g. a grille, a blow-off panel
        public Quaternion localRot = Quaternion.identity;   // the area's frame in the anchor's space (its plane: x / z)
        public float height = 1f;           // m: flame height at fire 1 (a jet: how far it reaches)
        public Vector3 axis = Vector3.up;   // a jet: the way it blows (world); a ring: its axis
        [Range(0f, 1f)] public float fire = 1f, smoke = 1f;
        public float smokeSize = 1f;        // m: a smoke puff's start radius at smoke 1 (they swell about 6x)
        [Range(0f, 1f)] public float soot = 1f;   // 0 white-grey propellant smoke .. 1 black fuel smoke
        public float lightLumen;            // > 0: a flickering light at full fire
        public float smokeOpacity = 1f;     // its smoke puffs' opacity ×this (a thin wisp: < 1)
        public float lift;                  // a jet: m/s its flame lumps rise as they go (one blown out sideways - out of a gun's muzzle - curls up)
        public bool torch;                  // a jet out of a narrow bore (a gun's muzzle): a long straight torch, not a cone; its smoke is pushed out along it before it rises
        public float torchCore;             // m: a baked torch's core thickness at full fire (its smoke above widens with it); 0 = from its length
        public float life = -1f;            // > 0: burns out by itself (flares up, burns, dies down over its last 40 %)
        public float age;
        public bool dead;
        /// <summary>Set by a live explosion volume (BurstVolume.Feed): the smoke goes into its gas, no puffs of its own.</summary>
        public BurstVolume fedVolume;
        /// <summary>Set by a fire volume (FireVolume.Feed): the flames are its glowing gas, no flame particles of its own.</summary>
        public FireVolume flameVolume;
        internal float flameAcc, smokeAcc, emberAcc, skirtAcc, seed, popIn, speed;
        internal float torchT;   // a baked torch: its flipbook's clock (s)
        internal float lit;      // 0..1: how far its flames have caught (rises while it burns, never falls) - its smoke turns black with it
        internal float litT;     // s it has burned (counts while it burns, never falls)
        /// <summary>No smoke until its flames are up (FireFX.smokeLag after them): a wreck's fires (level 3, 4), whose
        /// smoke came out of the openings seconds before any flame.</summary>
        public bool smokeAfterFlames;
        internal Vector3 lastPos; internal bool hasLast;
        public Vector3 Position => anchor ? anchor.TransformPoint(local) : local;
        public Quaternion Frame => (anchor ? anchor.rotation : Quaternion.identity) * localRot;
    }

    [AddComponentMenu("")]
    [DefaultExecutionOrder(65)]
    public class FireFX : MonoBehaviour, IFlashParticles
    {
        [Header("量（1 = 既定）")]
        [Tooltip("炎の量・明るさ")] [Range(0f, 2f)] public float flameAmount = 1f;
        [Tooltip("煙の量")] [Range(0f, 2f)] public float smokeAmount = 1f;
        [Tooltip("火の粉の量")] [Range(0f, 2f)] public float emberAmount = 1f;
        [Tooltip("nits: 炎の明るさ（燃え続ける炎。爆発の火球より暗い）")] public float flameNits = 9e4f;
        [Tooltip("秒: 煙の 1 つの塊が残る長さ")] public float smokeLife = 22f;
        [Tooltip("秒: 炎が上がってから煙が出始めるまで（smokeAfterFlames の火元: 大破した車両）。0.4 秒かけて出きる")] public float smokeLag = 0.25f;
        [Tooltip("m/s: 炎が上がる前に、ハッチ・キューポラの口から押し出される煙の速さ（口で細く速く、昇りながら遅くなって膨らむ。車内から出てくる煙）")] public float smokePush = 4.5f;
        [Tooltip("秒: 火の煙の塊が生まれてから見えきるまで（生まれた瞬間は透明。0 で寿命の 3 %）")] public float smokeFadeIn = 0.6f;
        [Tooltip("デバッグ: 火の煙を、何が出したかで色分けして描く（青 煙の柱 / 水色 口から押し出される煙 / 緑 噴き出す炎の裾の煙 / 赤紫 炎の塊が消える所に残す煙 / 黄 ポン / 橙 流体の炎の煙の続き / 白 砲身 / 茶 その他（爆発の雲など） / 赤 炎の塊・炎の先のすす）。流体の炎（FireVolume）の煙は色分けしない")] public bool debugRoleColours;
        [Tooltip("噴き出す炎（ハッチ・ブローオフパネル）の塊が、すすで黒くなって消える所に残す黒煙の濃さ（0 で残さない: 炎の先の黒が出てはすぐ消える）")] [Range(0f, 2f)] public float lumpSmoke = 1f;
        [Tooltip("炎が上がる前の煙のすすの上限（0 白〜1 黒）: 炎が上がるまで黒煙にしない。炎が上がると 1 秒ほどで火元の色になる")] [Range(0f, 1f)] public float preFlameSoot = 0.1f;
        [Tooltip("秒: 煙が上がり続ける時間の目安（その後は風で横に流れる）")] public float smokeRiseTime = 7f;
        [Tooltip("煙が生まれたときに持っている風の速さの割合（1 = 風の中で生まれ、最初から風下へ流れる。0 = 真上に出てから風に乗る）")] [Range(0f, 1f)] public float smokeWindStart = 1f;
        [Tooltip("車体の上で燃える炎（エンジンデッキなど）の煙が昇る速さの倍率。小さいほど風で寝て、風下へ低く長く伸びる（ハッチから噴く炎は別）")] [Range(0.1f, 1.5f)] public float deckSmokeRise = 0.5f;
        [Tooltip("流体の炎（FireVolume）の上でも、黒煙の柱を炎から直接出す（低い所は透けて流体の煙が見え、上へ行くほど濃くなる）。オフ: 流体の煙が格子から出ていく所から柱を続ける")] public bool columnFromFlames = true;
        [Tooltip("黒煙が濃くなり始める所: 炎の高さのこの割合（流体の炎は設定の高さより低く揺れる。1 = 炎の先まで透ける）")] [Range(0.1f, 1f)] public float columnFlameShare = 0.4f;
        [Tooltip("m: 流体の炎の上で、黒煙が透けていて流体の煙が見えている距離（火元から、炎の先のさらにこれだけ先まで。ノイズで前後する）")] public float columnClear = 0.5f;
        [Tooltip("m: そこから、流体の煙が消えて黒煙が濃くなりきるまでの幅（同じ所で入れ替わる）")] public float columnFill = 3f;
        [Tooltip("透けている所の濃さ（0 = 見えない .. 1 = 透けない）")] [Range(0f, 1f)] public float columnClearOpacity = 0.12f;
        static readonly int ClearOpId = Shader.PropertyToID("_GF_ColumnClear");
        static readonly int RoleDebugId = Shader.PropertyToID("_GF_RoleDebug");
        int role;   // what the next Smoke() is (debugRoleColours): 1 column, 2 pushed column, 3 skirt, 4 left by a flame lump, 5 pop, 6 from a fluid volume's smoke, 7 gun bore, 0 else
        [Tooltip("砲口から噴く炎（大破した戦車の砲身の炎）を、流体シミュレーションから焼いたループ（gun torch）で描く。オフ = 炎の塊の粒子で")] public bool bakedTorch = true;
        [Tooltip("nits: 焼いた砲口の炎の明るさ（いちばん熱い所）")] public float torchNits = 2.5e5f;
        [Tooltip("焼いた砲口の炎の煙が風に流される強さ（上の方ほど流れる）")] [Range(0f, 2f)] public float torchWind = 1f;
        /// <summary>How far the baked torch's flame reaches (m) at its baked size: the cards are scaled by the reach wanted over this.</summary>
        public const float TorchReach = 4.1f;
        /// <summary>How thick the baked torch's core is (m) at its baked size: scaled across by FireSource.torchCore over this.</summary>
        public const float TorchCore = 0.46f;
        [Tooltip("炎の光（点光源）の数の上限")] [Range(0, 12)] public int maxLights = 6;
        [Tooltip("一番大きい炎の光だけ影を落とす")] public bool lightShadows = true;
        [Tooltip("燃える破片が落ちた所に小さな火（飛び火）を出す")] public bool spotFires = true;
        [Tooltip("同時に燃えている飛び火の上限")] public int maxSpotFires = 40;
        [Tooltip("シーンの風（TankRigWind / WindZone / 既定のそよ風、突風あり）に毎フレーム従う。オフ = 下の wind のまま")] public bool sceneWind = true;
        public Vector3 wind = new Vector3(1.2f, 0f, 1.8f);
        /// <summary>The wind at a point now (the scene's, gusting; else the field).</summary>
        public Vector3 W(Vector3 pos) => Application.isPlaying && sceneWind ? FxWind.At(pos) : wind;
        [Header("上限")]
        public int maxParticles = 9000;

        static FireFX instance;
        /// <summary>The scene's fires (made on first use).</summary>
        public static FireFX Ensure()
        {
            if (instance) return instance;
            var go = new GameObject("Tank Rig Fires") { hideFlags = HideFlags.DontSave };
            instance = go.AddComponent<FireFX>();
            var imp = ImpactFX.Instance;
            if (imp) instance.wind = imp.wind;
            return instance;
        }
        public static FireFX Instance => instance;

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

        // ---- particles
        struct Puff
        {
            public GunFlashFX.Particle p;
            public Vector3 vel;
            public float age, life, delay, drag, windK, rise, riseTau, gravity;
            public bool ember;   // drifts up on the fire's draught, jittering
            // a jet's flame lump: when it dies (sooted dark) black smoke takes its place there (> 0: that smoke's opacity)
            public float handOff, handSoot;
        }
        readonly List<Puff> puffs = new List<Puff>(2048);

        // ---- brands: burning bits in flight
        struct Brand
        {
            public Vector3 pos, vel; public float age, life, size, trailAcc; public bool white, burns;
            // its own trail (each bit burns its own way: no two trails alike)
            public float tw, tgrow, top, tlife, tsoot, smokeFor, rise;   // start width, swell, opacity, puff life, soot, how long it smokes
            public float spin, spinRate, spinPhase;                       // a tumbling charge corkscrews (m/s² sideways, turns/s)
            public float sputter, sputHz, seed, flameK, dist;             // its smoke comes and goes; flame size; how far it has flown
            public Vector3 tp; public bool tpSet;                          // where its trail's last segment ended
        }
        readonly List<Brand> brands = new List<Brand>(128);

        readonly List<FireSource> sources = new List<FireSource>();
        public IReadOnlyList<FireSource> Sources => sources;

        // ---- lights: one per lit source (the brightest first), and short flashes
        class Lamp { public Light light; public FireSource src; public float flashAge, flashLife, flashPeak; public Vector3 flashPos; }
        readonly List<Lamp> lamps = new List<Lamp>();
        readonly List<Lamp> flashLamps = new List<Lamp>();

        Light sun;
        System.Random rng = new System.Random(4711);
        float R() => (float)rng.NextDouble();
        float S() => R() * 2f - 1f;

        public Vector3 SunDir => FxScene.DirOf(sun ? sun : FxScene.Sun);
        public Color SunLux => FxScene.LuxOf(sun ? sun : FxScene.Sun);
        public Color Ambient => new Color(0.55f, 0.65f, 0.85f) * 6000f;

        /// <summary>Debug: spot fires started, brands thrown, detonations.</summary>
        public int SpotFiresLit { get; private set; }
        public int BrandsThrown { get; private set; }
        public int Detonations { get; private set; }

        void OnEnable()
        {
            if (!sun) sun = FxScene.FindSun();
            if (!GunFlashFX.Sources.Contains(this)) GunFlashFX.Sources.Add(this);
        }
        void OnDisable()
        {
            GunFlashFX.Sources.Remove(this);
            foreach (var l in lamps) if (l.light) l.light.enabled = false;
            foreach (var l in flashLamps) if (l.light) l.light.enabled = false;
        }
        void OnDestroy() { if (instance == this) instance = null; }

        /// <summary>Put out everything.</summary>
        public void Clear()
        {
            puffs.Clear(); brands.Clear(); sources.Clear();
            foreach (var l in lamps) { l.src = null; if (l.light) l.light.enabled = false; }
            foreach (var l in flashLamps) { l.flashAge = l.flashLife; if (l.light) l.light.enabled = false; }
        }

        // ------------------------------------------------------------------ sources

        public FireSource AddSource(FireKind kind, Transform anchor, Vector3 local, float radius, float height, float soot = 1f, float lightLumen = 0f, float life = -1f)
        {
            var s = new FireSource { kind = kind, anchor = anchor, local = local, radius = radius, height = height, soot = soot, lightLumen = lightLumen, life = life, seed = R() * 100f, fire = 0f, smoke = 0f };
            sources.Add(s);
            return s;
        }
        public void Remove(FireSource s) { if (s != null) s.dead = true; }

        // ------------------------------------------------------------------ one-off events

        /// <summary>A small pop: a flash, a puff of smoke (smoke: false - none) and a spray of sparks (something cooking off, a hit).</summary>
        public void Pop(Vector3 at, float size, float soot = 0.3f, Vector3? dir = null, bool smoke = true)
        {
            Vector3 d = dir ?? Vector3.up;
            Core(at, 0.8f * size, 0.05f, 1.2e6f);
            for (int i = 0; i < 2; i++) Fire(at + Random.insideUnitSphere * 0.2f * size, (0.35f + 0.2f * R()) * size, 0.35f + 0.2f * R(), Cone(d, 50f) * (2f + 3f * R()), 5e5f);
            int ns = Mathf.RoundToInt((10f + 20f * size) * emberAmount);
            for (int i = 0; i < ns; i++) Spark(at, Cone(d, 60f) * (4f + 10f * R()) * Mathf.Sqrt(size), 0.4f + 0.8f * R(), 1.6e5f);
            role = 5;
            if (smoke) for (int i = 0; i < 3; i++) Smoke(at + Random.insideUnitSphere * 0.3f * size, soot, (0.35f + 0.2f * R()) * size, 0.55f, Cone(d, 30f) * (1f + 2f * R()) * size, 2.5f, 0.12f + 0.06f * R(), smokeLife * 0.6f);
            role = 0;
            Flash(at + d * 0.5f * size, 1.5e6f * size * size, 0.12f);
        }

        /// <summary>
        /// An ammunition detonation (size ~2: the turret goes; ~1: a secondary explosion of a burning wreck), as the
        /// footage shows it and the owner asked: a white-hot flash, then the burning gas bursts out under high pressure -
        /// a fast spray of fire shot out and up through the turret ring, stopped by the air within a split second - and
        /// is gone almost at once (a fraction of a second), black smoke taking its place where each lump of it got to and
        /// boiling up into a dark cloud; propellant charges streak off on white trails, burning bits fly, sparks.
        /// (The wreck's own fires - the chimney jet out of the ring, the hatches - burn on after it.)
        /// </summary>
        public void Detonation(Vector3 at, float size, int rockets, int burningBits) => Detonation(at, size, rockets, burningBits, false);

        /// <summary>liveGas: the gas (the flash inside the smoke, the cloud) is a BurstVolume's - only the blast wave, the
        /// light, the thrown bits and the sparks are added here.</summary>
        public void Detonation(Vector3 at, float size, int rockets, int burningBits, bool liveGas)
        {
            Detonations++;
            float sq = Mathf.Sqrt(size);
            if (liveGas)
            {
                BlastWave(at, 1.2f * size, 34f * sq, 0.5f * sq, 20f, 1.4f, 1f);
                BlastWave(at - Vector3.up * 0.8f, 1.0f * size, 30f * sq, 0.6f * sq, 10f, 0.6f, 0.6f, 0.03f);
                for (int i = 0; i < rockets; i++) Throw(at + Random.insideUnitSphere * 0.5f, Cone(Vector3.up, 75f) * (24f + 30f * R()) * sq, true, true, 1.2f + 1.8f * R());
                for (int i = 0; i < burningBits; i++) Throw(at + Random.insideUnitSphere * 0.5f, Cone(Vector3.up, 80f) * (10f + 20f * R()) * sq, false, true, 2.5f + 3f * R());
                // fewer sparks, short-lived (long straight ones read as laser lines)
                int nl = Mathf.RoundToInt((30f + 25f * size) * emberAmount);
                for (int i = 0; i < nl; i++) Spark(at, Cone(Vector3.up, 85f) * (10f + 35f * R()) * sq, 0.25f + 0.6f * R(), 2.5e5f, gravity: true);
                // the light of the flash (the scene lit for a moment; the flash itself is the volume's glowing gas)
                Flash(at + Vector3.up * 2f * size, 5e7f * size * size, 0.06f * sq);
                return;
            }
            // the flash: white-hot, gone in a couple of hundredths of a second
            Core(at, 2.6f * size, 0.02f, 6e6f);
            Core(at + Vector3.up * 1.2f * size, 3.4f * size, 0.04f, 1.5e6f);
            // the blast wave: a shell of compressed air racing out (fast at first, slowing), bending the scene behind its
            // rim; a second, weaker one just behind it (the wave off the ground)
            BlastWave(at, 1.2f * size, 34f * sq, 0.5f * sq, 20f, 1.4f, 1f);
            BlastWave(at - Vector3.up * 0.8f, 1.0f * size, 30f * sq, 0.6f * sq, 10f, 0.6f, 0.6f, 0.03f);
            // the blast: lumps of burning gas shot out fast (mostly up through the ring, some out low over the hull),
            // braked hard by the air (drag) - the fireball's whole growth in ~0.15 s - cooling to nothing by 0.25-0.5 s;
            // black smoke is born where each lump got to as it dies, still carrying what is left of its speed
            int nf = Mathf.RoundToInt(16f + 10f * size);
            float smokeK = smokeAmount;
            for (int i = 0; i < nf; i++)
            {
                bool low = i % 4 == 0;
                Vector3 d = low ? Cone(Vector3.up, 88f) : Cone(Vector3.up, 45f);
                if (low) d = Vector3.ProjectOnPlane(d, Vector3.up).normalized * 0.95f + Vector3.up * 0.3f;
                float speed = (low ? 10f + 8f * R() : 18f + 20f * R()) * sq;
                const float k = 5f;                                   // the air's brake
                float life = (0.18f + 0.2f * R()) * sq;
                float w = (0.8f + 0.6f * R()) * size;
                Vector3 p0 = at + d * 0.4f * size;
                AddPuff(new GunFlashFX.Particle { pos = p0, type = (float)GunFlashFX.PType.Fire, width = w, grow = 1.2f + 0.8f * R(), intensity = 3e5f * (0.7f + 0.6f * R()), seed = R() * 100f, life = 1f },   // (orange almost at once: the white is the flash's)
                    life: life, vel: d * speed, drag: k, windK: 0f, rise: 0f, riseTau: 0f);
                // its smoke: where the lump is at 60 % of its life, born as it fades
                float tb = life * 0.6f;
                float e = Mathf.Exp(-k * tb);
                Vector3 pb = p0 + d * speed / k * (1f - e);
                int ns = R() < smokeK ? (R() < 0.5f ? 2 : 1) : 0;
                // (big and slowed: they overlap into one cloud, not lone black balls)
                for (int j = 0; j < ns; j++)
                    Smoke(pb + Random.insideUnitSphere * 0.5f * w, 0.88f + 0.1f * R(), w * (1.3f + 0.5f * R()), 0.8f,
                          d * speed * e * 0.3f + Vector3.up * 2f * sq, 3.5f + 1.5f * R(), 0.18f, smokeLife * (0.8f + 0.4f * R()), tb, (3.5f + 2f * R()) * sq, 4f,
                          glow: 1.5e4f, glowTime: 0.35f);
            }
            // no fire column: the blast just heaves the turret off. A short dark stem the turret drags up out of the ring,
            // and a low ring of dark smoke pushed out over the hull
            for (int i = 0; i < Mathf.RoundToInt(8f * smokeAmount); i++)
                Smoke(at + Vector3.up * (0.5f + 4f * R()) * sq, 0.85f, (0.6f + 0.4f * R()) * size, 0.7f, Vector3.up * (4f + 4f * R()) * sq, 3.5f, 0.2f, smokeLife * 0.8f, 0.12f + 0.2f * R(), 4f * sq, 3f,
                      glow: 1.5e4f, glowTime: 0.3f);
            // (slow enough to stay one skirt round the hull: thrown out fast, its puffs drifted off as lone black balls)
            for (int i = 0; i < Mathf.RoundToInt(16f * smokeAmount); i++)
            {
                Vector3 d = Flat(1f).normalized;
                Smoke(at + d * (0.8f + 1.2f * R()) * size, 0.6f, (0.6f + 0.3f * R()) * size, 0.5f, d * (4f + 4f * R()) * sq + Vector3.up * 1f, 3.5f, 0.15f, smokeLife * 0.5f, 0.08f + 0.1f * R(), 1.5f, 3f);
            }
            // propellant charges streaking off like rockets (white trails), burning bits (dark trails, they start spot
            // fires) - thrown hard
            for (int i = 0; i < rockets; i++) Throw(at + Random.insideUnitSphere * 0.5f, Cone(Vector3.up, 75f) * (24f + 30f * R()) * sq, true, true, 1.2f + 1.8f * R());
            for (int i = 0; i < burningBits; i++) Throw(at + Random.insideUnitSphere * 0.5f, Cone(Vector3.up, 80f) * (10f + 20f * R()) * sq, false, true, 2.5f + 3f * R());
            int nsp = Mathf.RoundToInt((80f + 70f * size) * emberAmount);
            for (int i = 0; i < nsp; i++) Spark(at, Cone(Vector3.up, 85f) * (15f + 45f * R()) * sq, 0.4f + 1.2f * R(), 2.5e5f, gravity: true);
            Flash(at + Vector3.up * 2f * size, 5e7f * size * size, 0.07f * sq);
        }

        /// <summary>Throws a burning bit (white: a propellant charge, with a white smoke trail). burns: it starts a spot fire where it lands.</summary>
        public void Throw(Vector3 from, Vector3 vel, bool white, bool burns, float life)
        {
            if (brands.Count >= 256) return;
            BrandsThrown++;
            var b = new Brand { pos = from, vel = vel, life = life, size = white ? 0.1f + 0.08f * R() : 0.06f + 0.08f * R(), white = white, burns = burns, seed = R() * 100f };
            // trails: thin lines that swell a little (a 3 m rope each before), every one different
            if (white)
            {
                b.tw = 0.03f + 0.06f * R() * R();             // most thin, a few fatter
                b.tgrow = 3f + 4f * R();
                b.top = 0.5f + 0.4f * R();
                b.tlife = 1.5f + 2f * R();
                b.tsoot = 0.3f * R() * R();                    // white .. a little grey
                b.smokeFor = life * (0.45f + 0.55f * R());     // some burn out and fly on dark
                b.rise = 0.2f + 0.6f * R();
                if (R() < 0.4f) { b.spin = 15f + 30f * R(); b.spinRate = 0.6f + 1.4f * R(); b.spinPhase = R() * 6.283f; }   // (a loop of ~0.5-2 m)
            }
            else
            {
                b.tw = 0.02f + 0.035f * R();
                b.tgrow = 2f + 2.5f * R();
                b.top = 0.3f + 0.3f * R();
                b.tlife = 0.8f + 1.2f * R();
                b.tsoot = 0.5f + 0.4f * R();
                b.smokeFor = R() < 0.3f ? life : 0.25f + 1.0f * R();   // most smoke early, some all the way
                b.rise = 0.3f + 0.5f * R();
                if (R() < 0.25f) { b.spin = 8f + 14f * R(); b.spinRate = 0.5f + 1.2f * R(); b.spinPhase = R() * 6.283f; }
            }
            if (R() < 0.35f) { b.sputter = 0.4f + 0.5f * R(); b.sputHz = 2f + 5f * R(); }
            b.flameK = 0.6f + 0.8f * R();
            // the far fliers (thrown hard, burning long): small bits - a smaller flame, a thinner, fainter line
            float far = Mathf.Clamp01((vel.magnitude * Mathf.Min(life, 3f) - 20f) / 60f);
            b.tw *= Mathf.Lerp(1f, 0.55f, far); b.top *= Mathf.Lerp(1f, 0.5f, far); b.tgrow *= Mathf.Lerp(1f, 0.75f, far);
            b.size *= Mathf.Lerp(1f, 0.6f, far); b.flameK *= Mathf.Lerp(1f, 0.7f, far);
            brands.Add(b);
        }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            Shader.SetGlobalFloat(ClearOpId, columnClearOpacity);
            Shader.SetGlobalFloat(RoleDebugId, debugRoleColours ? 1f : 0f);
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            float t = Time.time;
            if (Application.isPlaying && sceneWind) wind = FxWind.At(transform.position);
            for (int i = sources.Count - 1; i >= 0; i--)
            {
                var s = sources[i];
                if (s.dead || (s.anchor == null && !ReferenceEquals(s.anchor, null))) { sources.RemoveAt(i); continue; }
                s.age += dt;
                if (s.life > 0f)
                {
                    if (s.age >= s.life) { sources.RemoveAt(i); continue; }
                    float k = s.age / s.life;
                    s.fire = Mathf.Clamp01(s.age / 1.5f) * Mathf.Clamp01((1f - k) / 0.4f) * (0.8f + 0.2f * Mathf.PerlinNoise(s.seed, t * 0.7f));
                    s.smoke = Mathf.Clamp01(s.age / 2f) * Mathf.Clamp01((1f - k) / 0.25f) * 0.8f;
                }
                Emit(s, dt, t);
            }
            StepBrands(dt);
            StepPuffs(dt);
            StepLights(dt, t);
        }

        void Emit(FireSource s, float dt, float t)
        {
            Vector3 P = s.Position;
            // flying (a thrown turret burning): how fast, smoothed - its smoke goes thin and streams out behind it
            Vector3 Pprev = s.hasLast ? s.lastPos : P;
            if (s.hasLast) s.speed = Mathf.Lerp(s.speed, (P - s.lastPos).magnitude / dt, 1f - Mathf.Exp(-dt * 12f));
            s.lastPos = P; s.hasLast = true;
            float flight = Mathf.Clamp01((s.speed - 2f) / 8f);
            float fire = Mathf.Clamp01(s.fire) * flameAmount;
            bool baked = s.torch && TorchSlice(out _, out _) >= 0;   // (the flame is the baked flipbook: no tongues, no skirt)
            // black smoke only once it burns: before its flames come up a source smokes grey-white (the blast's, the
            // heat's), turning to its own soot over a second as they catch (black smoke out of a cold opening, the
            // flames only after it, looked wrong)
            if (s.fire > 0.05f) { s.lit = Mathf.Min(1f, s.lit + dt); s.litT += dt; }
            // (a wreck's fire: smoke and flames come together, the flames a moment first)
            float smokeGate = s.smokeAfterFlames ? Mathf.Clamp01((s.litT - smokeLag) / 0.4f) : 1f;
            float sootNow = Mathf.Lerp(Mathf.Min(s.soot, preFlameSoot), s.soot, s.lit);
            float preThin = s.torch ? 1f : Mathf.Lerp(0.6f, 1f, s.lit);   // (and thinner: a gun's wisps before its flame are set by the wreck)
            if (baked) s.torchT += dt;
            // flicker: the fire breathes (slow) and licks (fast)
            float breathe = 0.75f + 0.25f * Mathf.PerlinNoise(s.seed, t * 0.9f) + 0.15f * (Mathf.PerlinNoise(s.seed + 3.3f, t * 4f) - 0.5f);
            if (fire > 0.01f)
            {
                float area = s.kind == FireKind.Jet ? 1f : Mathf.Clamp(s.radius * s.radius * 3f, 0.6f, 12f);
                bool ownFlames = s.flameVolume == null || !s.flameVolume.Active;
                float rate = (s.kind == FireKind.Jet ? 110f : 16f * area) * Mathf.Sqrt(fire);
                if (ownFlames && !baked) s.flameAcc += rate * dt;
                while (s.flameAcc >= 1f) { s.flameAcc -= 1f; Tongue(s, P, fire * breathe); }
                s.emberAcc += (s.kind == FireKind.Jet ? 14f : 4f * Mathf.Sqrt(area)) * fire * emberAmount * dt;
                while (s.emberAcc >= 1f)
                {
                    s.emberAcc -= 1f;
                    Vector3 up = s.kind == FireKind.Jet ? s.axis : Vector3.up;
                    Vector3 o = P + Area(s, 1f) + up * s.height * fire * R() * 0.8f;
                    Ember(o, up * (2f + 4f * R()) + Random.insideUnitSphere * 1.5f, 1.2f + 2.2f * R());
                }
                // crackle: now and then a little burst of sparks
                if (R() < dt * 0.35f * fire * emberAmount)
                {
                    Vector3 o = P + Area(s, 1f) + Vector3.up * s.height * 0.3f * fire;
                    int n = 6 + rng.Next(14);
                    for (int i = 0; i < n; i++) Spark(o, Cone(Vector3.up, 55f) * (4f + 7f * R()), 0.4f + 0.7f * R(), 1.4e5f, gravity: true);
                }
            }
            // a jet throws a skirt of smoke out round its mouth (white propellant smoke when it roars), lit by it
            bool ownSmoke = s.fedVolume == null || !s.fedVolume.Active;
            if (s.kind == FireKind.Jet && fire > 0.25f && ownSmoke && !baked)
            {
                s.skirtAcc += 7f * fire * smokeAmount * smokeGate * dt;
                while (s.skirtAcc >= 1f)
                {
                    s.skirtAcc -= 1f;
                    Vector3 o = Area(s, 1.6f);
                    Vector3 outward = o.sqrMagnitude > 1e-4f ? o.normalized : Flat(1f).normalized;
                    role = 3;
                    Smoke(P + o + s.axis * s.height * fire * 0.15f * R(), Mathf.Clamp01(sootNow * 0.5f), s.smokeSize * (0.7f + 0.4f * R()), 0.55f,
                          outward * (1.5f + 2f * R()) + s.axis * (2f + 2f * R()), 4f, 0.2f, smokeLife * 0.6f * (0.8f + 0.4f * R()), 0f, 2.5f, 4f,
                          glow: fire * flameNits * 0.05f, glowTime: 0.8f, fadeIn: smokeFadeIn);
                    role = 0;
                }
            }
            float smoke = Mathf.Clamp01(s.smoke) * smokeAmount * smokeGate;
            if (smoke > 0.01f && ownSmoke)
            {
                // big fires: puffs close enough to run together into one column (footage: a dense, continuous plume)
                // the column: puffs every third of a puff's width along its rise, so each overlaps the next two or three
                // and they draw as one cloud (the shader's plume mode shares their billows); a spot fire's is thinner
                // (a spot fire's thin smoke drifts up slowly, a wisp, not a string of beads shot up)
                float riseK = s.life > 0f ? 0.45f : s.kind == FireKind.Flames ? deckSmokeRise : 1f;
                float riseSpeed = (1.2f + 3.2f * fire) * riseK;
                // smoke forced out of an opening (a hatch, a cupola) before its flames come: the gas inside pushes it out
                // of the mouth, fast and narrow, slowing and swelling as it rises (born up in the air over the mouth and
                // slow, it billowed over the cupola instead of coming out of the hull)
                float push = s.kind == FireKind.Jet && !s.torch ? smokePush * (0.6f + 0.4f * Mathf.Clamp01(s.smoke)) * (1f - Mathf.Clamp01(fire * 3f)) : 0f;
                // (puffs a third of a puff's width apart along the plume: as fast as it goes, up or with the wind)
                float plumeSpeed = Mathf.Max(Mathf.Max(riseSpeed, push), W(P).magnitude * smokeWindStart);
                float rate = Mathf.Clamp(plumeSpeed / (0.33f * Mathf.Max(s.smokeSize, s.life > 0f ? 0.4f : 0.6f)), 1.5f, s.life > 0f ? 8f : 22f) * smoke;
                // a spot fire: many small faint puffs, a few to each puff's width of rise, so the wisp is one soft line (sparse
                // puffs read as a string of lumps)
                if (s.life > 0f) rate = Mathf.Clamp(riseSpeed / (0.12f * Mathf.Max(s.smokeSize * 0.6f, 0.15f)), 4f, 22f) * smoke;
                // a gun's bore: white propellant smoke that thins out into the air - many small, faint puffs that swell a lot
                // and soon go (a few big dense ones read as lumps strung along it)
                if (s.torch) rate = Mathf.Clamp(rate * 1.6f, 5f, 24f);   // (more and the young ones piled up at the muzzle into a ball)
                // in flight: a thin streamer, puffs by the metre so it stays one line (a fat column strung out in beads before)
                float flyW = Mathf.Lerp(1f, 0.3f, flight);
                if (flight > 0f) rate = Mathf.Max(rate, s.speed * flight / (0.5f * Mathf.Max(s.smokeSize * flyW, 0.15f)));
                // flames in a fluid volume (FireVolume): the column goes on from where the volume's smoke leaves it, as much
                // as leaves (none until the smoke gets there) - one stream with the volume's, not a second one from the source
                // (columnFromFlames: the column comes straight off the flames as without a volume, see-through low down
                // where the volume's own smoke is - one column filling in above it, no seam where a hand-off happens)
                bool overVolume = columnFromFlames && s.flameVolume != null && s.flameVolume.Active;
                var hand = !overVolume && s.flameVolume != null && s.flameVolume.HandsOff ? s.flameVolume : null;
                if (hand != null) rate *= hand.HandOffLevel;
                float rampY = 0f, rampLen = 0f;
                if (overVolume)
                {
                    rampY = ColumnStart(s);   // (how far from the source it starts to fill in: the flames' tips + the clear stretch)
                    rampLen = Mathf.Max(columnFill, 0.5f);
                }
                s.smokeAcc += rate * dt;
                while (s.smokeAcc >= 1f)
                {
                    s.smokeAcc -= 1f;
                    Vector3 up = s.kind == FireKind.Jet ? s.axis : Vector3.up;
                    // smoke comes out of the upper flames (none: off the source), hotter fire rises faster
                    Vector3 o = push > 0f ? P + Area(s, 0.35f) + up * 0.05f   // (out of the mouth itself)
                                          : P + Area(s, 0.6f) + up * s.height * Mathf.Max(fire, 0.15f) * (0.4f + 0.4f * R());
                    float rise = riseSpeed * (0.8f + 0.4f * R());
                    float w = s.smokeSize * (0.8f + 0.4f * R()) * (0.6f + 0.4f * smoke);
                    float soot = Mathf.Clamp01(sootNow + 0.12f * S());
                    float life = smokeLife * (0.75f + 0.5f * R()) * (0.6f + 0.4f * smoke);
                    bool spot = s.life > 0f;   // a spot fire: a thin, pale wisp that swells little (not a dark ball by the ground)
                    if (spot) { soot *= 0.6f; w *= 0.6f; life *= 0.28f; }
                    if (flight > 0f) { w *= flyW; life *= Mathf.Lerp(1f, 0.5f, flight); o = Vector3.Lerp(o, Vector3.Lerp(P, Pprev, R()) + Area(s, 0.5f), flight); }
                    Vector3 v0 = up * rise * 0.8f + W(o) * smokeWindStart;   // (born in the moving air: it goes with it from the start)
                    if (s.torch) v0 += s.axis * (1.5f + 4f * fire);   // (out of a gun's bore: shot out along the barrel's line first, then it curls up)
                    float fadeIn = smokeFadeIn, glowK = 1f, grow = spot ? 4f + 1.5f * R() : (5f + 2f * R()) * Mathf.Lerp(1f, 0.45f, flight), hold = 0.2f + 0.1f * R(), opK = 1f;
                    if (push > 0f)
                    {
                        // narrow and quick at the mouth (the opening's width), swelling as the air slows it; it shows at
                        // once there (the mouth hides its birth: a slow fade-in would start the stream up in the air)
                        float k = push / Mathf.Max(smokePush, 1e-3f);
                        v0 += s.axis * push * (0.8f + 0.4f * R());
                        w = Mathf.Lerp(w, Mathf.Min(w, Mathf.Max(s.radius * 1.8f, 0.22f)), k);   // (the opening's width: thinner and the stream began in the air over it)
                        grow *= Mathf.Lerp(1f, 1.6f, k);
                        fadeIn = Mathf.Lerp(smokeFadeIn, 0.1f, k);
                        // dense where it comes out (small, few overlapping puffs there: as faint as the rest, the stream
                        // showed only a metre or two up, where they had swelled and piled up)
                        opK *= Mathf.Lerp(1f, 1.1f / preThin, k);
                        hold = Mathf.Lerp(hold, 0.04f, k);   // (thinning soon after: dense at the mouth, not a thick grey rope all the way up)
                    }
                    if (s.torch)
                    {
                        w *= 0.55f; grow = 8f + 2.5f * R(); hold = 0.05f; opK = 0.42f; life *= 0.35f;
                        soot *= 0.4f;   // (the propellant's: whiter than the soot scale's low end)
                        fadeIn = 1.1f;  // (fading in as it leaves the bore: the young puffs piled up at the muzzle read as one ball)
                        if (baked && fire > 0.05f)
                        {
                            // while the baked torch roars its own smoke is in the flipbook: these carry it on from where the
                            // card's smoke thins out (high over the flame), fading in there
                            TorchFrame(s, P, fire, out var dir, out var perpUp, out float k);
                            float kA = TorchAcross(s, k, fire);   // (the baked smoke thins out some 4-9 m along and 5-7 m above the muzzle)
                            o = P + dir * k * (4f + 5f * R()) + perpUp * kA * (5f + 2f * R()) + Perp(dir) * S() * kA;
                            v0 = Vector3.up * rise + W(o) * smokeWindStart;
                            fadeIn = 1.8f; w *= 1.8f; glowK = 0.2f; opK *= 0.6f;
                        }
                    }
                    if (hand != null)
                    {
                        // where (and as fast as) the volume's smoke is going out, fading in as it fades out there
                        if (!hand.HandOffPoint(R(), out var ho, out var hv, out var hs)) continue;
                        o = ho; v0 = hv; fadeIn = Mathf.Clamp(hand.handBand * 0.6f / Mathf.Max(hv.magnitude, 0.5f), hand.handFadeIn, 3f); glowK = 0.35f;   // (fading in about as the volume fades out across the band)   // (above the flames: less of their light)
                        soot = Mathf.Clamp01(hs + 0.06f * S());   // the gas's own soot where it leaves (white propellant and black fuel smoke mixed as they are there)
                    }
                    role = hand != null ? 6 : s.torch ? 7 : push > 0f ? 2 : 1;
                    Smoke(o, soot, w, (0.42f + 0.3f * smoke) * (spot ? 0.26f : 0.85f + 0.25f * R()) * s.smokeOpacity * opK * preThin, v0, grow, hold,
                          life, 0f, rise, smokeRiseTime * (0.7f + 0.6f * R()), glow: fire * flameNits * 0.03f * glowK, glowTime: 1.6f, fadeIn: fadeIn,
                          rampY: overVolume ? Mathf.Max(0f, rampY - Vector3.Distance(o, P)) : 0f, rampLen: rampLen);   // (by the distance it travels from where it is born: as far from the source as the volume's smoke fades)
                    role = 0;
                }
            }
        }

        /// <summary>One flame tongue of a source.</summary>
        void Tongue(FireSource s, Vector3 P, float fire)
        {
            Vector3 lean = W(P) * 0.12f;
            switch (s.kind)
            {
                case FireKind.Jet:
                {
                    // a jet as the footage shows it (KillRefs/board_jets): white-hot and narrow at the mouth, widening fast
                    // into a cone, orange higher up, its top tearing into loose lumps; pulsing. The body is lumps of burning
                    // gas shot out of the mouth that swell and cool as they go (streaks stacked up it drew a glowing tube);
                    // short streaks only at the mouth for its white-hot core.
                    float pulse = 0.7f + 0.45f * Mathf.PerlinNoise(s.seed + 7.3f, Time.time * 2.6f);
                    float reach = s.height * fire * pulse;
                    Vector3 ax = (s.axis + lean * 0.35f + Random.insideUnitSphere * 0.08f).normalized;
                    if (s.torch)
                    {
                        // out of a gun's bore (footage: a straight torch 1-1.5 barrel lengths long, narrow and white-hot at
                        // the muzzle, widening into a yellow plume that ends in billowing smoke): fast lumps, straighter,
                        // that carry the flame out to 'reach' before they cool; longer white-hot streaks at the mouth
                        ax = (s.axis + lean * 0.2f + Random.insideUnitSphere * 0.04f).normalized;
                        float wK = s.torchCore > 0f ? s.torchCore / 0.6f : 1f;   // (its thickness, as the baked one's: 0.6 m = as made)
                        if (R() < 0.35f)
                            AddPuff(new GunFlashFX.Particle { pos = P + ax * reach * 0.03f * R(), type = (float)GunFlashFX.PType.Flame, extra = new Vector4(0f, 1.15f, 0f, 0f), axis = ax, length = reach * (0.25f + 0.2f * R()), width = s.radius * (1.0f + 0.5f * R()) * wK, intensity = flameNits * (1.2f + 0.4f * R()), seed = R() * 100f, life = 1f },
                                life: 0.12f + 0.08f * R(), vel: ax * reach * 0.8f, drag: 0.6f, windK: 0f, rise: 0f, riseTau: 0f);
                        else
                            AddPuff(new GunFlashFX.Particle { pos = P + ax * reach * 0.05f * R(), type = (float)GunFlashFX.PType.Fire, width = s.radius * (2f + 0.8f * R()) * wK, grow = 3f + 1.5f * R(), intensity = flameNits * (1.4f + 0.6f * R()), seed = R() * 100f, life = 1f },
                                0.8f + 0.3f * R(), ax * reach * (2.6f + 0.5f * R()) + Random.insideUnitSphere * 0.6f, 0.7f, 0f, s.lift, 0f);
                        break;
                    }
                    if (R() < 0.2f)
                    {
                        float len = reach * (0.12f + 0.12f * R());
                        AddPuff(new GunFlashFX.Particle { pos = P + Area(s, 0.45f), type = (float)GunFlashFX.PType.Flame, extra = new Vector4(0f, 1.15f, 0f, 0f), axis = ax, length = len, width = s.radius * (0.8f + 0.4f * R()), intensity = flameNits * (1.0f + 0.4f * R()), seed = R() * 100f, life = 1f },
                            life: 0.14f + 0.1f * R(), vel: ax * reach * 0.6f, drag: 0.6f, windK: 0f, rise: 0f, riseTau: 0f);
                    }
                    else
                    {
                        // a lump: out of the mouth fast, slowed a little by the air, swelling into the cone and cooling from
                        // white-yellow to orange to nothing (the Fire shader cools it with age) - about 'reach' up by then
                        float life = 0.85f + 0.35f * R();
                        Vector3 v = ax * reach * (1.5f + 0.4f * R()) + Random.insideUnitSphere * (1f + 0.15f * reach);   // (light drag: hard braking piled them into a bright knot at the top)
                        float lw = s.radius * (1.5f + 0.5f * R()), lg = 3f + 1.5f * R();
                        // its black is smoke laid where it cools (lumpSmoke), not soot of its own: that went with the lump
                        // after a second - big dark masses coming and going over the jet, ~8 a second over a blow-off panel
                        bool laysSmoke = lumpSmoke > 0f && (s.fedVolume == null || !s.fedVolume.Active);
                        int before = puffs.Count;
                        AddPuff(new GunFlashFX.Particle { pos = P + Area(s, 0.6f) + ax * reach * 0.05f * R(), type = (float)GunFlashFX.PType.Fire, width = lw, grow = lg, intensity = flameNits * (1.4f + 0.6f * R()), seed = R() * 100f, life = 1f,
                                                         extra = new Vector4(laysSmoke ? 1f : 0f, 0f, 0f, 0f) },
                            life, v, 0.6f, 0f, s.lift, 0f);
                        if (laysSmoke && puffs.Count > before)
                        {
                            // as many as overlap into one dark mass where the lumps cool (about a third of one's width apart
                            // along the jet's reach), each as big as the lump
                            float lumps = 110f * Mathf.Sqrt(Mathf.Max(fire, 0.01f)) * 0.8f;
                            float want = Mathf.Clamp(6f * reach / Mathf.Max(lw * (1f + lg), 0.3f), 4f, 24f);
                            if (R() < want / lumps)
                            {
                                float gate = s.smokeAfterFlames ? Mathf.Clamp01((s.litT - smokeLag) / 0.4f) : 1f;
                                var q = puffs[puffs.Count - 1];
                                q.handOff = 0.55f * lumpSmoke * gate * smokeAmount * s.smokeOpacity;
                                q.handSoot = Mathf.Lerp(Mathf.Min(s.soot, preFlameSoot), s.soot, s.lit);
                                puffs[puffs.Count - 1] = q;
                            }
                        }
                    }
                    break;
                }
                case FireKind.Ring:
                {
                    // out of the turret ring's gap all round, curling up
                    float az = R() * Mathf.PI * 2f;
                    Vector3 t0 = Perp(s.axis), t1 = Vector3.Cross(s.axis, t0);
                    Vector3 rad = t0 * Mathf.Cos(az) + t1 * Mathf.Sin(az);
                    Vector3 ax = (rad * 0.85f + s.axis * 0.55f + lean).normalized;
                    float len = s.height * fire * (0.5f + 0.5f * R());
                    AddPuff(new GunFlashFX.Particle { pos = P + rad * s.radius, type = (float)GunFlashFX.PType.Flame, extra = new Vector4(0.3f * s.soot, 0f, 0f, 0f), axis = ax, length = len, width = Mathf.Max(0.18f, len * 0.25f), intensity = flameNits * 1.5f * (0.8f + 0.4f * R()), seed = R() * 100f, life = 1f },
                        life: 0.3f + 0.25f * R(), vel: ax * len * 1.5f, drag: 1f, windK: 0f, rise: 0f, riseTau: 0f);
                    break;
                }
                default:
                {
                    // flames over an area: licking up, leaning with the wind, the tallest in the middle
                    Vector3 o = Area(s, 1f, out float edge);
                    float centre = 1f - 0.5f * edge;
                    Vector3 ax = (Vector3.up + lean + Random.insideUnitSphere * 0.18f).normalized;
                    float len = s.height * fire * (0.35f + 0.65f * R()) * centre;
                    // ground fire (a pool of fuel): wide, low tongues that run together into a sheet
                    float w = s.kind == FireKind.Ground ? Mathf.Max(0.12f, len * (0.35f + 0.15f * R()) + s.radius * 0.18f)
                                                        : Mathf.Max(0.1f, len * (0.22f + 0.1f * R()) + s.radius * 0.08f);
                    AddPuff(new GunFlashFX.Particle { pos = P + o, type = (float)GunFlashFX.PType.Flame, extra = new Vector4(s.soot, 0f, 0f, 0f), axis = ax, length = len, width = w, intensity = flameNits * (0.75f + 0.5f * R()), seed = R() * 100f, life = 1f },
                        life: 0.35f + 0.35f * R(), vel: ax * len * 0.8f, drag: 1f, windK: 0f, rise: 0f, riseTau: 0f);
                    if (R() < 0.12f && s.kind == FireKind.Flames)
                        Fire(P + o + Vector3.up * len * 0.4f, w * 1.6f, 0.6f + 0.3f * R(), Vector3.up * (1.5f + 2f * R()), flameNits * 2.2f);
                    break;
                }
            }
        }

        // ------------------------------------------------------------------ brands

        void StepBrands(float dt)
        {
            for (int i = brands.Count - 1; i >= 0; i--)
            {
                var b = brands[i];
                b.age += dt;
                if (b.age >= b.life) { brands.RemoveAt(i); continue; }
                Vector3 from = b.pos;
                b.vel += Physics.gravity * dt;
                {
                    // air drag against the moving air (a heavy bit: the wind bends its path only a little)
                    Vector3 rel = b.vel - W(b.pos);
                    float kd = (b.white ? 0.012f : 0.02f) * rel.magnitude * dt;
                    b.vel -= rel * (kd / (1f + kd));
                }
                if (b.white && b.age < 0.8f * b.life) b.vel += b.vel.normalized * 6f * dt;   // a charge still burning pushes itself on
                if (b.spin > 0f && b.vel.sqrMagnitude > 1f)   // tumbling: its thrust wobbles round, the trail corkscrews
                {
                    Vector3 f = b.vel.normalized;
                    Vector3 e1 = Vector3.Cross(f, Mathf.Abs(f.y) < 0.95f ? Vector3.up : Vector3.right).normalized, e2 = Vector3.Cross(f, e1);
                    float ph = b.spinPhase + b.age * b.spinRate * 6.283f;
                    b.vel += (e1 * Mathf.Cos(ph) + e2 * Mathf.Sin(ph)) * b.spin * dt;
                }
                b.pos += b.vel * dt;
                Vector3 seg = b.pos - from;
                b.dist += seg.magnitude;
                if (seg.sqrMagnitude > 1e-6f && Physics.Raycast(from, seg.normalized, out var h, seg.magnitude, ~0, QueryTriggerInteraction.Ignore) && b.age > 0.05f)
                {
                    brands.RemoveAt(i);
                    Land(h, b);
                    continue;
                }
                // its flame, trailing back along its flight, and the trail
                float burn = 1f - b.age / b.life;
                Vector3 back = b.vel.sqrMagnitude > 1e-4f ? -b.vel.normalized : Vector3.down;
                if (R() < 0.6f)
                    AddPuff(new GunFlashFX.Particle { pos = b.pos, type = (float)GunFlashFX.PType.Flame, axis = back, length = (b.white ? 0.8f : 0.45f) * b.flameK * (0.6f + 0.4f * burn), width = b.size * 1.5f * Mathf.Sqrt(b.flameK), intensity = flameNits * (b.white ? 4f : 2.5f) * (0.8f + 0.4f * b.flameK), seed = R() * 100f, life = 1f },
                        life: 0.08f, vel: b.vel * 0.9f, drag: 0f, windK: 0f, rise: 0f, riseTau: 0f);
                // the trail: a thin line of segments (Trail particles: full resolution, a pixel or so wide at the least)
                // from where the last one ended to here, every 0.4 m or so (round puffs this thin drew dotted lines)
                if (!b.tpSet) { b.tp = from; b.tpSet = true; }
                if (b.age < b.smokeFor)
                {
                    Vector3 d = b.pos - b.tp;
                    float L = d.magnitude;
                    if (L >= 0.4f)
                    {
                        float fade = Mathf.Clamp01((b.smokeFor - b.age) / 0.3f);   // (runs out, does not stop dead)
                        float sput = b.sputter > 0f ? Mathf.Lerp(1f, Mathf.Clamp01(Mathf.PerlinNoise(b.seed, b.age * b.sputHz) * 1.8f - 0.3f), b.sputter) : 1f;
                        float thin = Mathf.Lerp(1f, 0.5f, Mathf.Clamp01(b.dist / 40f));   // the farther it has flown, the less is left burning
                        float w = b.tw * (0.6f + 0.4f * burn) * thin * (0.85f + 0.3f * R());   // a charge burning down smokes thinner
                        float op = b.top * fade * sput * Mathf.Lerp(0.6f, 1f, thin) * (0.85f + 0.3f * R()) * smokeAmount;
                        if (op > 0.02f)
                        {
                            float soot = Mathf.Clamp01(b.tsoot + 0.1f * S());
                            Color white = new Color(0.56f, 0.55f, 0.52f), black = new Color(0.022f, 0.02f, 0.018f);
                            Color c = Color.Lerp(white, black, Mathf.Pow(soot, 0.6f));
                            AddPuff(new GunFlashFX.Particle { pos = b.tp, type = (float)GunFlashFX.PType.Trail, axis = d / L, length = L, width = w, grow = b.tgrow * (0.8f + 0.4f * R()),
                                                              intensity = Mathf.Min(1f, op), extra = new Vector4(c.r, c.g, c.b, 0f), seed = R() * 100f, life = 1f },
                                life: b.tlife * (0.75f + 0.5f * R()), vel: b.vel * 0.03f, drag: 0.5f, windK: 1f, rise: b.rise, riseTau: 3f);
                        }
                        b.tp = b.pos;
                    }
                }
                else b.tp = b.pos;
                if (R() < dt * 8f) Spark(b.pos, b.vel * 0.3f + Random.insideUnitSphere * 2f, 0.3f + 0.4f * R(), 1.2e5f, gravity: true);
                brands[i] = b;
            }
        }

        void Land(RaycastHit h, Brand b)
        {
            for (int k = 0; k < 4; k++) Spark(h.point + h.normal * 0.05f, Cone(h.normal, 60f) * (2f + 4f * R()), 0.3f + 0.4f * R(), 1.2e5f, gravity: true);
            if (!b.burns || !spotFires || h.normal.y < 0.5f) return;
            var imp = ImpactFX.Instance;
            var surface = imp ? imp.SurfaceOf(h.collider) : ImpactSurface.Soil;
            if (surface == ImpactSurface.Hard || surface == ImpactSurface.Metal) return;   // concrete, rock, a hull: no spot fire
            int burning = 0;
            foreach (var s in sources) if (s.life > 0f && s.kind == FireKind.Ground) burning++;
            if (burning >= maxSpotFires) return;
            SpotFiresLit++;
            float big = b.white ? 0.7f : 1f;
            var src = AddSource(FireKind.Ground, null, h.point + h.normal * 0.02f, (0.15f + 0.3f * R()) * big, (0.35f + 0.5f * R()) * big, 0.55f, burning < 3 ? 4e4f : 0f, 12f + 40f * R() * big);
            src.smokeSize = 0.35f + 0.25f * R();
            if (imp) imp.Scorch(h.point, h.normal, 0.4f + 0.5f * R() * big);
        }

        // ------------------------------------------------------------------ particles

        void StepPuffs(float dt)
        {
            Vector3 up = Vector3.up;
            for (int i = puffs.Count - 1; i >= 0; i--)
            {
                var q = puffs[i];
                if (q.delay > 0f) { q.delay -= dt; puffs[i] = q; continue; }
                q.age += dt;
                if (q.handOff > 0f && q.age >= 0.45f * q.life)
                {
                    // a jet's lump cooling: smoke takes over from it there, fading in as the lump fades out (as big as the
                    // lump at its end), and goes on up (the lump's own soot went with it after a second)
                    float endW = q.p.width * (1f + q.p.grow);
                    role = 4;
                    Smoke(q.p.pos, q.handSoot, endW * 0.7f, q.handOff, q.vel * 0.6f, 1.8f + 0.6f * R(), 0.15f + 0.1f * R(),
                          smokeLife * 0.6f * (0.8f + 0.4f * R()), 0f, 1.2f + 1.5f * R(), smokeRiseTime * (0.7f + 0.6f * R()), fadeIn: 0.55f * q.life);
                    role = 0;
                    q.handOff = 0f;
                }
                if (q.age >= q.life) { puffs.RemoveAt(i); continue; }
                if (q.gravity > 0f)
                {
                    q.vel.y -= q.gravity * dt;
                    q.vel = FxWind.Drag(q.vel, W(q.p.pos), q.drag, dt);   // (against the moving air: sparks drift downwind)
                }
                else if (q.ember)
                {
                    // carried up on the fire's draught and away on the wind (light: all of it), jittering
                    q.vel += (W(q.p.pos) * 1.15f + up * 1.2f + Random.insideUnitSphere * 2.5f - q.vel) * (1f - Mathf.Exp(-1.5f * dt));
                }
                else if (q.windK > 0f || q.rise > 0f)
                {
                    float rise = q.riseTau > 0f ? q.rise * Mathf.Exp(-q.age / q.riseTau) : q.rise;   // the plume levels off and drifts
                    float above = q.p.type == (float)GunFlashFX.PType.Dust ? Mathf.Clamp(q.p.pos.y - q.p.extra2.y, 0f, 40f) : 0f;
                    float windK = q.windK * (1f + above * 0.02f);   // smoke: stronger wind higher up
                    q.vel += (W(q.p.pos) * windK + up * rise - q.vel) * (1f - Mathf.Exp(-Mathf.Max(q.drag, 0.2f) * dt));
                }
                else if (q.drag > 0f) q.vel = FxWind.Drag(q.vel, W(q.p.pos), q.drag, dt);   // flame tongues, burning lumps: they lean and go with the air
                q.p.pos += q.vel * dt;
                q.p.vel = q.vel;
                if (q.p.type == (float)GunFlashFX.PType.Spark && q.vel.sqrMagnitude > 1e-4f) q.p.axis = q.vel.normalized;
                q.p.age01 = q.age / q.life;
                puffs[i] = q;
            }
        }

        void AddPuff(GunFlashFX.Particle p, float life, Vector3 vel, float drag, float windK, float rise, float riseTau, float delay = 0f, float gravity = 0f, bool ember = false)
        {
            if (puffs.Count >= maxParticles) return;
            puffs.Add(new Puff { p = p, life = Mathf.Max(life, 0.02f), vel = vel, drag = drag, windK = windK, rise = rise, riseTau = riseTau, delay = delay, gravity = gravity, ember = ember });
        }

        /// <summary>A blast wave (Shock particle, sphere mode): radius r0 growing to r0 (1 + grow) as sqrt(age) over 'life' s;
        /// 'bend' pixels at the rim, 'glow' the shell's lightening, 'k' overall strength.</summary>
        void BlastWave(Vector3 centre, float r0, float grow, float life, float bend, float glow, float k, float delay = 0f) =>
            AddPuff(new GunFlashFX.Particle { pos = centre, type = (float)GunFlashFX.PType.Shock, width = r0, grow = grow, intensity = k, seed = R() * 100f, life = 1f,
                extra = new Vector4(0.3f, bend, glow, 1f) }, life, Vector3.zero, 0f, 0f, 0f, 0f, delay);

        void Core(Vector3 pos, float width, float life, float radiance) =>
            AddPuff(new GunFlashFX.Particle { pos = pos, type = (float)GunFlashFX.PType.Core, width = width, intensity = radiance, seed = R() * 100f, life = 1f }, life, Vector3.zero, 0f, 0f, 0f, 0f);

        void Fire(Vector3 pos, float width, float life, Vector3 vel, float radiance) =>
            AddPuff(new GunFlashFX.Particle { pos = pos, type = (float)GunFlashFX.PType.Fire, width = width, intensity = radiance, seed = R() * 100f, life = 1f }, life, vel, 1.5f, 0f, 0f, 0f);

        void Spark(Vector3 pos, Vector3 vel, float life, float radiance, bool gravity = false) =>
            AddPuff(new GunFlashFX.Particle { pos = pos, type = (float)GunFlashFX.PType.Spark, axis = vel.sqrMagnitude > 1e-4f ? vel.normalized : Vector3.up, vel = vel, width = 0.012f, intensity = radiance, seed = R() * 100f, life = 1f },
                life, vel, gravity ? 1.2f : 0f, 0f, 0f, 0f, 0f, gravity ? 9.81f * 0.6f : 0f);

        void Ember(Vector3 pos, Vector3 vel, float life) =>
            AddPuff(new GunFlashFX.Particle { pos = pos, type = (float)GunFlashFX.PType.Spark, axis = Vector3.up, vel = vel, width = 0.01f, intensity = 7e4f * (0.5f + R()), seed = R() * 100f, life = 1f },
                life, vel, 0f, 0f, 0f, 0f, 0f, 0f, ember: true);

        /// <summary>How far from a fire's source (m) the smoke over a fluid flame volume turns from the volume's own into
        /// the column's: its flames' tips plus columnClear. The volume's smoke fades out from there over columnFill as the
        /// column's puffs fill in.</summary>
        public float ColumnStart(FireSource s) => s.height * Mathf.Max(Mathf.Clamp01(s.fire) * flameAmount, 0.3f) * columnFlameShare + columnClear;

        /// <summary>A smoke puff (Dust particle: its albedo from soot), rising at 'rise' (decaying over riseTau s) and blown by the wind.</summary>
        void Smoke(Vector3 pos, float soot, float width, float opacity, Vector3 vel, float grow, float hold, float life, float delay = 0f, float rise = 2f, float riseTau = 6f,
                   float glow = 0f, float glowTime = 1.5f, float fadeIn = 0f, float rampY = 0f, float rampLen = 0f)
        {
            // (black: soot's albedo with a little of the light it scatters back - darker and the sun could not show the
            // billows' form, a flat black cut-out)
            Color white = new Color(0.56f, 0.55f, 0.52f), black = new Color(0.045f, 0.04f, 0.034f);
            Color c = Color.Lerp(white, black, Mathf.Pow(Mathf.Clamp01(soot), 0.6f));
            AddPuff(new GunFlashFX.Particle
            {
                pos = pos, type = (float)GunFlashFX.PType.Dust, axis = new Vector3(c.r, c.g, c.b), width = width, grow = grow, intensity = Mathf.Min(1f, opacity),
                seed = R() * 100f, life = 1f, delay = role, extra = new Vector4(hold, 2f, glow, glowTime / Mathf.Max(life, 0.1f)),   // (delay: what made it, for debugRoleColours - FireFX keeps its own)
                length = rampY, drag = rampLen,   // (plume mode, rampLen > 0: see-through until it has travelled rampY m from where it was born, filling in over rampLen)
                extra2 = new Vector4(pos.x, pos.y, pos.z, fadeIn / Mathf.Max(life, 0.1f)),   // (extra.y 2: the shader's plume mode; extra2.w: share of the life it fades in over)
            }, life, vel, 0.5f, 1f, rise, riseTau, delay);
        }

        // ------------------------------------------------------------------ lights

        void Flash(Vector3 pos, float lumen, float life)
        {
            if (maxLights <= 0) return;
            Lamp f = null;
            foreach (var x in flashLamps) if (x.flashAge >= x.flashLife) { f = x; break; }
            if (f == null)
            {
                if (flashLamps.Count >= 3) { f = flashLamps[0]; foreach (var x in flashLamps) if (x.flashAge / x.flashLife > f.flashAge / f.flashLife) f = x; }
                else { f = new Lamp { light = MakeLight("Fire Flash") }; flashLamps.Add(f); }
            }
            f.flashPos = pos; f.flashPeak = lumen; f.flashAge = 0f; f.flashLife = Mathf.Max(life, 0.02f);
            f.light.transform.position = pos;
            f.light.range = Mathf.Clamp(Mathf.Sqrt(lumen / 1e4f), 10f, 150f);
            f.light.intensity = lumen; f.light.enabled = true;
        }

        Light MakeLight(string name)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(transform, false);
            var l = go.AddComponent<Light>();
            var hd = go.AddComponent<HDAdditionalLightData>();
            hd.volumetricDimmer = 0.15f;
            l.type = LightType.Point; l.lightUnit = LightUnit.Lumen; l.shadows = LightShadows.None;
            l.color = new Color(1f, 0.56f, 0.26f);
            l.enabled = false;
            return l;
        }

        readonly List<FireSource> lit = new List<FireSource>();
        void StepLights(float dt, float t)
        {
            foreach (var f in flashLamps)
            {
                if (!f.light || !f.light.enabled) continue;
                f.flashAge += dt;
                if (f.flashAge >= f.flashLife) { f.light.enabled = false; continue; }
                float k = 1f - f.flashAge / f.flashLife;
                f.light.intensity = f.flashPeak * k * k;
            }
            // the brightest lit sources get the lamps
            lit.Clear();
            foreach (var s in sources) if (s.lightLumen > 0f && s.fire > 0.02f) lit.Add(s);
            lit.Sort((a, b) => (b.lightLumen * b.fire).CompareTo(a.lightLumen * a.fire));
            int n = Mathf.Min(lit.Count, Mathf.Max(0, maxLights - 1));
            while (lamps.Count < n) lamps.Add(new Lamp { light = MakeLight("Fire Light") });
            for (int i = 0; i < lamps.Count; i++)
            {
                var lamp = lamps[i];
                if (!lamp.light) continue;
                if (i >= n) { lamp.light.enabled = false; lamp.src = null; continue; }
                var s = lit[i];
                lamp.src = s;
                // flicker: brightness and a little movement (the shadows breathe)
                float f1 = Mathf.PerlinNoise(s.seed, t * 7f), f2 = Mathf.PerlinNoise(s.seed + 9.1f, t * 2.3f);
                float flick = 0.65f + 0.3f * f1 + 0.2f * f2;
                Vector3 up = s.kind == FireKind.Jet ? s.axis : Vector3.up;
                Vector3 jitter = new Vector3(Mathf.PerlinNoise(s.seed + 1f, t * 3f) - 0.5f, 0f, Mathf.PerlinNoise(s.seed + 2f, t * 3f) - 0.5f) * s.radius * 0.6f;
                lamp.light.transform.position = s.Position + up * s.height * s.fire * 0.45f + jitter;
                float lm = s.lightLumen * s.fire * flick;
                lamp.light.intensity = lm;
                lamp.light.range = Mathf.Clamp(Mathf.Sqrt(s.lightLumen / 1e4f) * 1.5f, 6f, 80f);
                var want = i == 0 && lightShadows ? LightShadows.Soft : LightShadows.None;
                if (lamp.light.shadows != want) lamp.light.shadows = want;
                lamp.light.enabled = true;
            }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>A random point of a source's area (circle or rectangle, in its frame), scaled by k; edge: 0 centre .. 1 rim.</summary>
        Vector3 Area(FireSource s, float k) => Area(s, k, out _);
        Vector3 Area(FireSource s, float k, out float edge)
        {
            Vector3 l;
            if (s.rect.x > 0f && s.rect.y > 0f)
            {
                float a = S(), b = S();
                l = new Vector3(a * s.rect.x, 0f, b * s.rect.y) * k;
                edge = Mathf.Max(Mathf.Abs(a), Mathf.Abs(b));
            }
            else
            {
                float ang = R() * Mathf.PI * 2f, d = Mathf.Sqrt(R());
                l = new Vector3(Mathf.Cos(ang) * d, 0f, Mathf.Sin(ang) * d) * s.radius * k;
                edge = d;
            }
            return s.Frame * l;
        }

        Vector3 Flat(float r)
        {
            float a = R() * Mathf.PI * 2f, d = Mathf.Sqrt(R()) * r;
            return new Vector3(Mathf.Cos(a) * d, 0f, Mathf.Sin(a) * d);
        }
        Vector3 Cone(Vector3 axis, float deg)
        {
            float a = deg * Mathf.Deg2Rad * Mathf.Sqrt(R()), az = R() * Mathf.PI * 2f;
            Vector3 t0 = Perp(axis), t1 = Vector3.Cross(axis, t0);
            return (axis * Mathf.Cos(a) + (t0 * Mathf.Cos(az) + t1 * Mathf.Sin(az)) * Mathf.Sin(a)).normalized;
        }
        static Vector3 Perp(Vector3 n) => Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right).normalized;

        public int CopyVisible(List<GunFlashFX.Particle> dst)
        {
            int n = 0;
            foreach (var q in puffs) if (q.delay <= 0f && q.age > 0f) { dst.Add(q.p); n++; }
            foreach (var s in sources) if (s.torch && !s.dead) n += TorchCards(s, dst);
            return n;
        }

        /// <summary>The baked torch's slices (side-on; its top-down and end-on partners), -1 = not in the atlas (or off).</summary>
        int TorchSlice(out int top, out int end)
        {
            top = end = -1;
            if (!bakedTorch) return -1;
            var at = FlashAtlas.Default;
            int sl = at.Slice("gun torch");
            if (sl < 0) return -1;
            top = at.top[sl]; end = at.end[sl];
            return sl;
        }

        /// <summary>The baked torch's frame now: its direction (the bore's, leaning with the wind), up across it, and its scale
        /// along it (k) and across it (TorchAcross: a jet made longer than baked keeps a narrow core).</summary>
        void TorchFrame(FireSource s, Vector3 P, float fire, out Vector3 dir, out Vector3 perpUp, out float k)
        {
            // (it pulses: the propellant burns in surges)
            float pulse = 0.85f + 0.25f * Mathf.PerlinNoise(s.seed + 7.3f, s.torchT * 1.3f);
            float reach = s.height * Mathf.Lerp(0.55f, 1f, fire) * pulse;
            k = reach / TorchReach;
            dir = (s.axis * 15f + W(P) * 0.7f).normalized;   // (a fast jet: the wind hardly turns it)
            perpUp = Vector3.ProjectOnPlane(Vector3.up, dir);
            perpUp = perpUp.sqrMagnitude > 1e-4f ? perpUp.normalized : Perp(dir);
        }

        /// <summary>A baked torch (FireSource.torch, the atlas has "gun torch"): one looping flipbook card side-on, with its
        /// top-down and end-on partners (the shader cross-fades them by the view), out of the source along its axis, sized
        /// by its reach, fading with its fire; the wind bends the smoke at its top.</summary>
        /// <summary>How much a baked torch is scaled across: to its torchCore (a little thinner as it dies down), else for a
        /// scale k along it (the core stays narrow, the smoke above it lower).</summary>
        static float TorchAcross(FireSource s, float k, float fire) =>
            s.torchCore > 0f ? s.torchCore / TorchCore * Mathf.Lerp(0.7f, 1f, fire) : Mathf.Pow(Mathf.Max(k, 0.05f), 0.35f);

        int TorchCards(FireSource s, List<GunFlashFX.Particle> dst)
        {
            float fire = Mathf.Clamp01(s.fire) * flameAmount;
            if (fire < 0.01f) return 0;
            int sl = TorchSlice(out int top, out int end);
            if (sl < 0) return 0;
            var at = FlashAtlas.Default;
            Vector3 P = s.Position;
            TorchFrame(s, P, fire, out var dir, out var perpUp, out float k);
            var tm = at.timing[sl]; var pl = at.place[sl];
            float frames = Mathf.Max(at.grid[sl].z, 1f), period = tm.z < 0f ? -tm.z : Mathf.Max(tm.y - tm.x, 0.1f);
            float frame = Mathf.Repeat((s.torchT + s.seed * 0.37f) / period * frames, frames);
            float yaw = Mathf.Atan2(dir.z, dir.x), elev = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f));
            float op = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(fire * 2.5f));
            Vector3 wind = W(P) * torchWind;
            Vector3 shear = wind * 2.2f;   // (how far the wind has carried the top: its smoke is some 2 s out of the bore)
            float kA = TorchAcross(s, k, fire);
            float hgt = 2f * tm.w * kA * Mathf.Max(at.grid[sl].w, 0.1f);
            if (shear.magnitude > 0.6f * hgt) shear = shear.normalized * 0.6f * hgt;
            Color c = new Color(0.56f, 0.55f, 0.52f);
            // (side-on: laid along the jet in the world, turned about it to the camera - it foreshortens as the jet does and
            //  stays on the muzzle from any side; with its top-down and end-on partners. Every card is placed from the
            //  muzzle - the baked muzzle on the real one - and the wind bends only the smoke above the jet: the flame's root
            //  and the smoke puffs coming out of the bore meet at the muzzle seen from anywhere)
            float role = top >= 0 ? (end >= 0 ? 60f : 10f) : 0f;
            var p = new GunFlashFX.Particle
            {
                pos = P + dir * pl.x * k, type = (float)GunFlashFX.PType.Sprite, axis = new Vector3(c.r, c.g, c.b),
                width = tm.w * k, seed = s.seed * 13.7f, delay = elev, length = -(1f + frame),   // (below 0: a looping flipbook)
                drag = kA / Mathf.Max(k, 1e-3f),   // (across / along: the shader scales the card across by it)
                life = -10f - pl.x / Mathf.Max(tm.w, 1e-3f),   // (-10 + where the muzzle is along the card, -1..1: nothing drawn behind it)
                intensity = op, age01 = 0.5f * (1f - op), vel = shear,
                extra = new Vector4(3f + role, sl, torchNits * fire, 0f),
                extra2 = new Vector4(pl.y * kA, 0.6f, 1f, 10f + Mathf.Repeat(yaw + Mathf.PI, 2f * Mathf.PI) - Mathf.PI),   // (x: the centre above the axis)
            };
            dst.Add(p); int n = 1;
            p.extra2.x = 0f; p.vel = Vector3.zero;   // (the partners: no turn, not bent - a bent flat card slid its root off the muzzle)
            if (end >= 0 && top >= 0)
            {
                // end-on: upright, a third of the way along the flame (the picture is the jet seen along it; its centre
                // stands above the axis as baked)
                var e = p;
                e.pos = P + dir * TorchReach * k * 0.3f + Vector3.up * pl.y * kA;
                e.width = tm.w * kA * at.timing[end].w / Mathf.Max(tm.w, 1e-3f);   // (seen along it: its cross-section)
                e.extra.x = 3f + 30f; e.extra.y = end; e.drag = -1f; e.life = 1f;   // (seen along it: no cut)   // (drag < 0: a beam card's partner - shown only close to the axis)
                dst.Add(e); n++;
            }
            if (top >= 0)
            {
                var q = p;
                q.pos = P + dir * pl.x * k + Vector3.up * at.place[top].y * kA;
                q.width = tm.w * k * at.timing[top].w / Mathf.Max(tm.w, 1e-3f);
                q.extra.x = 3f + 20f; q.extra.y = top;
                q.life = -10f - pl.x / Mathf.Max(at.timing[top].w, 1e-3f);   // (cut at the muzzle too, along its length)
                dst.Add(q); n++;
            }
            return n;
        }

        /// <summary>Debug: what is alive.</summary>
        public string Stats()
        {
            int spot = 0; foreach (var s in sources) if (s.life > 0f) spot++;
            int on = 0; foreach (var l in lamps) if (l.light && l.light.enabled) on++;
            return $"sources {sources.Count} ({spot} spot fires, {SpotFiresLit} lit so far), particles {puffs.Count}, brands {brands.Count} ({BrandsThrown} thrown), detonations {Detonations}, lights {on}";
        }
    }
}
