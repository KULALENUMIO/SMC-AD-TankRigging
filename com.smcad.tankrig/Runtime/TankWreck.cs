// A tank being knocked out, and what it looks like afterwards (VFX_Research/KILL_FX_PLAN.md). No damage model: the game
// decides how badly it went and calls Kill(level). Four levels:
//   1 Disabled    nothing to see: the engine stops (a last puff of exhaust), the lights go out, the tracks brake, the
//                 turret stays and the gun sinks slowly as its hydraulics bleed off (optional: a thin wisp off the deck)
//   2 SmallFire   a pop on the engine deck, then a small fire there (a little grey smoke) for a minute or two, then smoke
//   3 LargeFire   a blast inside (a flash and smoke out of the hatches), smoke first, then the ammunition cooking off:
//                 flame jets out of the hatches (or a ring of flame out of the turret ring's gap) again and again, each
//                 a few seconds to 20 s, weaker each time, the hull rocking on its suspension as each one starts (ACE3's
//                 cook-off, footage); the hull fire spreads over the deck, black fuel smoke and white propellant smoke,
//                 secondary explosions now and then, burning bits
//                 and embers flying off, spot fires where they land; then it dies down and smoulders
//   4 TurretToss  the ammunition detonates: a fireball rising into a mushroom of black smoke, the turret thrown up
//                 (mostly a few metres, landing beside the hull; now and then tens of metres), propellant charges
//                 streaking off on white trails, burning bits raining round; the open turret ring roars like a chimney;
//                 then it burns as 3, stronger
// The gun (2, 3; gunFire): the burning propellant's gas blown out through the bore - 2: a thin white wisp out of the muzzle,
// then (gunFireDelay later) a long straight torch of flame out of it for a few seconds, then white smoke in puffs; 3: the
// torch at once, then smoke (footage: VFX_Research/KillRefs, 3frOnQM4-qI and Fvm6XVoR9XY).
// The paint chars as it burns (the materials' base colour is darkened through property blocks).
// Where the fire comes out: the openings placed in the builder (TankOpening: cupolas and hatches jet flame, blow-off
// panels take the cook-off when the tank has them, engine grilles are where the engine fire burns); guessed from the
// tank's shape for the kinds not placed.
using System;
using System.Collections.Generic;
using TankRig.FX;
using UnityEngine;

namespace TankRig
{
    [AddComponentMenu("SMC-AD/Tank Wreck")]
    [DisallowMultipleComponent]
    public class TankWreck : MonoBehaviour
    {
        public enum KillLevel { None = 0, Disabled = 1, SmallFire = 2, LargeFire = 3, TurretToss = 4 }

        [Tooltip("撃破される戦車（空 = この GameObject の TankController）")] public TankController tank;
        [Header("燃え方")]
        [Tooltip("燃料の量（炎と黒煙の大きさの倍率）")] [Range(0.3f, 2f)] public float fuel = 1f;
        [Tooltip("秒: 2 小規模の火が燃えている長さ")] public float smallFireTime = 90f;
        [Tooltip("秒: 3・4 盛大に燃えている長さ")] public float blazeTime = 100f;
        [Tooltip("秒: 3・4 その後に火が小さくなっていく長さ")] public float dieDownTime = 120f;
        [Tooltip("秒: 火が消えた後に煙がくすぶる長さ（0 = ずっと）")] public float smoulderTime = 300f;
        [Tooltip("1 変化なし: 機関室から細い煙を少し出す")] public bool disabledWisp;
        [Tooltip("3・4 燃えている間にときどき二次爆発")] public bool secondaryExplosions = true;
        [Tooltip("車体が焼けて黒くなる（マテリアルの基本色を暗くする）")] public bool charHull = true;
        [Tooltip("焼けたときの暗さ（1 = ほぼ黒）")] [Range(0f, 1f)] public float charAmount = 0.85f;
        [Tooltip("炎の光（点光源）")] public bool fireLights = true;
        [Header("4 砲塔が飛ぶ")]
        [Tooltip("戦車の質量のうち砲塔の割合")] [Range(0.1f, 0.5f)] public float turretMassShare = 0.28f;
        [Tooltip("誘爆の衝撃波で、車体の周りの小石・土塊・砂粒を外へ飛ばし、土煙の輪を地面に沿って押し出す")] public bool groundShock = true;
        [Tooltip("誘爆を GPU の流体（BurstVolume）で出す: 一瞬の閃光が煙の中に見え、煙が流体として巻き、車体の火の煙柱と境目なくつながる（RTX 3080 級向け）。オフ = 従来のパーティクル")] public bool liveExplosion = true;
        [Tooltip("流体の誘爆の強さ（TNT 換算 kg、7 m の車体で）")] public float liveExplosionKg = 4f;
        [Tooltip("秒: 流体の誘爆が見えている長さ（その後 5 秒で薄れる。立ち上る黒煙は車体の火のパーティクル）")] public float liveExplosionTime = 5f;
        [Tooltip("試験: 車体の火の煙も流体に入れる（爆発の雲と煙柱が同じ気体になる。数十秒で流体の気体が膨らむため既定はオフ）")] public bool liveSmokeFeed = false;
        [Header("流体の炎")]
        [Tooltip("3 大火災: 車体の真ん中（砲塔の真下）も燃える。砲塔が載ったままだと、車体上面から面で燃える炎が砲塔の下からはみ出して見えるので既定オフ（4 砲塔が飛ぶでは開いた砲塔リングの穴が燃えるので関係なし）")] public bool hullMidFire = false;
        [Tooltip("2〜4 車体の炎を GPU の流体（FireVolume）で出す: 炎の舌が熱いガスとして揺れ、ちぎれ、先から黒煙が巻き出る（RTX 3080 級向け、1 両 約 3 ms）。立ち上る煙柱は従来のパーティクル。オフ = 炎もパーティクル")] public bool liveFire = true;
        [Tooltip("砲塔が高く（18〜40 m）飛ぶ確率。それ以外は 6〜12 m 上がって車体の横に落ちる")] [Range(0f, 1f)] public float highTossChance = 0.2f;
        [Header("砲身の炎と煙")]
        [Tooltip("2・3 砲口から煙と炎を出す（車内の弾薬に火が回り、燃える装薬のガスが砲身を通って噴き出す）。" +
                 "2: 薄い煙がちょろちょろ → しばらくして炎が噴き出す → 落ち着いて煙。3: 最初から炎が噴き出す → 落ち着いて煙。1・4 は出さない")]
        public bool gunFire = true;
        [Tooltip("秒: 2 小規模で、砲口から炎が噴き出すまで（この間の乱数）")] public Vector2 gunFireDelay = new Vector2(15f, 35f);
        [Tooltip("秒: 砲口から炎が噴き出している長さ（目安。乱数で前後し、2 は短め）")] public float gunFlameTime = 12f;
        [Tooltip("m: 砲口から噴き出す炎の長さ（7 m の車体で。2 は短め）。燃えている間に変えても効く")] public float gunFlameLength = 8f;
        [Tooltip("m: 砲口から噴き出す炎の芯の太さ（7 m の車体で。2 は少し細め）。長さとは別に決まり、炎の上の白い煙の幅もこれに付いてくる。燃えている間に変えても効く")]
        public float gunFlameWidth = 0.6f;
        [Tooltip("砲口から出る煙の太さの倍率（炎の前のちょろちょろした煙と、炎のあと出続ける煙）。燃えている間に変えても効く")]
        [Range(0.2f, 3f)] public float gunSmokeWidth = 1f;
        [Header("火の出る所")]
        [Tooltip("キューポラ・ハッチ（誘爆の炎が噴き出す）、ブローオフパネル（誘爆の炎は主にここから上へ）、エンジングリル（機関室の火）。" +
                 "組み立てウィンドウの「④ ポイント」で置く。置いていない種類は形から推定する（グリル = 砲塔の後ろの車体の上、ハッチ = 砲塔の上に 2 つ）")]
        public List<TankOpening> openings = new List<TankOpening>();

        public KillLevel Level { get; private set; }
        public bool IsDead => Level != KillLevel.None;
        /// <summary>Seconds since Kill.</summary>
        public float TimeSinceKill => IsDead ? t : 0f;
        /// <summary>The turret once it has been blown off (level 4).</summary>
        public Transform TossedTurret { get; private set; }
        /// <summary>How high the turret was thrown (m above where it sat), level 4.</summary>
        public float TossHeight { get; private set; }
        public float Char => charNow;
        public event Action<TankWreck> Killed;
        public static event Action<TankWreck> AnyKilled;

        // the tank's shape (tank space): ground, hull box, turret top, overall height
        float groundY, hullTopY, turretTopY, H, Lh, Wh, ringR;
        Vector3 hullCentre;
        float t;
        System.Random rng = new System.Random();
        BurstVolume vol;   // the live explosion (L4, liveExplosion)
        FireVolume fireVol;   // the hull's flames (liveFire)
        float R() => (float)rng.NextDouble();
        float Range(float a, float b) => a + (b - a) * R();

        FireFX fx;
        // where the fire comes out (resolved at Kill: placed openings, mirrored ones, guesses for the kinds not placed)
        struct Spot
        {
            public Transform anchor;     // the tank or its turret
            public Vector3 local;
            public Quaternion rot;       // up = outward normal
            public Vector2 half;
            public bool round, guessed;
            public float Radius => round ? half.x : Mathf.Sqrt(half.x * half.y);
            public Vector3 World => anchor.TransformPoint(local);
            public Vector3 Normal => anchor.rotation * rot * Vector3.up;
        }
        readonly List<Spot> grilles = new List<Spot>(), hatchSpots = new List<Spot>(), panels = new List<Spot>();
        Vector3 turretRing;   // tank space: the ring's centre on the hull roof
        FireSource deck, deckMid, ring, chimney, turretFire;
        // the gun: smoke, then flame blown out of the muzzle (the burning propellant's gas through the bore), then smoke
        FireSource gunJet;
        Transform gunAnchor;
        float gunFlareAt = -1f, gunFlareDur, gunFlareK;
        bool gunFlared;
        readonly List<FireSource> deckExtra = new List<FireSource>();
        readonly List<FireSource> jets = new List<FireSource>();
        // the cook-off: bursts of flame out of the hatches / the ring
        float burstStart = -1f, burstDur, burstPeak = 1f, nextBurst, nextSecondary, nextPop, nextBrand;
        int burstWhere;   // 0 hatches, 1 blow-off panels, 2 the ring's gap
        readonly List<FireSource> panelJets = new List<FireSource>();
        bool panelsBlown;
        int bursts;
        float k = 1f;   // level 4 burns harder
        TankExhaustFX exhaust;
        float exhaustRateIdle, exhaustRateFull;
        // charring
        struct CharTarget { public Renderer r; public int index; public Color baseColor; }
        readonly List<CharTarget> charTargets = new List<CharTarget>();
        MaterialPropertyBlock mpb;
        float charNow, charSet = -1f;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        void Reset() { tank = GetComponent<TankController>(); }

        // the live explosion's grid and kernels made before the first kill (else the first burst hitches)
        void Start() { if (Application.isPlaying && liveExplosion && SystemInfo.supportsComputeShaders) BurstVolume.Prewarm(); }

        /// <summary>Knock the tank out. seed: 0 = a new random one each time.</summary>
        public void Kill(KillLevel level, int seed = 0)
        {
            if (IsDead || level == KillLevel.None) return;
            if (!tank) tank = GetComponent<TankController>();
            vol = null; fireVol = null;
            if (seed != 0) rng = new System.Random(seed);
            Level = level;
            t = 0f;
            fx = FireFX.Ensure();
            Measure();
            if (charHull) SetupChar();
            if (tank)
            {
                tank.knockedOut = true;
                tank.SetLights(false);
            }
            // the engine stops: one last puff, then nothing
            exhaust = GetComponentInChildren<TankExhaustFX>();
            if (exhaust)
            {
                exhaustRateIdle = exhaust.rateIdle; exhaustRateFull = exhaust.rateFull;
                exhaust.readTankThrottle = false;
                exhaust.load = 1f;
            }
            Vector3 up = transform.up;
            float S = Mathf.Clamp(Lh / 7f, 0.5f, 1.6f);   // the tank's size against a 7 m hull
            float fz = Mathf.Sqrt(fuel);
            var grille = grilles[0];
            switch (level)
            {
                case KillLevel.Disabled:
                    if (disabledWisp) { deck = AddAt(FireKind.Flames, grille, 0.6f, 0f, 0.25f, 0f); deck.smokeSize = 0.4f * S; }
                    break;
                case KillLevel.SmallFire:
                    fx.Pop(grille.World, 0.5f * S, 0.4f);
                    deck = AddAt(FireKind.Flames, grille, 0.8f * fz, 1.5f * S * fz, 0.45f, fireLights ? 2.5e5f : 0f);
                    deck.smokeSize = 0.85f * S * fz;
                    break;
                case KillLevel.LargeFire:
                case KillLevel.TurretToss:
                    k = level == KillLevel.TurretToss ? 1.25f : 1f;
                    // the engine deck burns over (and past) its grilles; the hull's middle catches later
                    for (int i = 0; i < grilles.Count; i++)
                    {
                        float share = 1f / Mathf.Sqrt(grilles.Count);
                        var g = AddAt(FireKind.Flames, grilles[i], 1.35f * fz, 1.25f * H * fz * k * Mathf.Lerp(1f, share, 0.5f), 0.95f, fireLights && i == 0 ? 1.6e6f * fz : 0f);
                        g.smokeSize = 1.7f * S * fz * k * share;
                        if (i == 0) deck = g; else deckExtra.Add(g);
                    }
                    // the hull's middle: under the turret while it sits there (flames out of the hull's roof, licking out
                    // from under the turret - not where a fighting compartment's fire comes out), so only when asked
                    if (level == KillLevel.TurretToss || hullMidFire)
                    {
                        Vector3 mid = new Vector3(hullCentre.x, hullTopY, hullCentre.z + 0.05f * Lh);
                        deckMid = fx.AddSource(FireKind.Flames, transform, mid, 0.38f * Wh * fz, 0.95f * H * fz * k, 0.85f);
                        deckMid.smokeSize = 1.3f * S * fz;
                    }
                    if (level == KillLevel.LargeFire)
                    {
                        // cook-off: flame jets out of the hatches / cupolas, and (if it has them) out of the blow-off panels
                        foreach (var h in hatchSpots)
                        {
                            var j = AddAt(FireKind.Jet, h, 0.6f, 2.4f * H, 0.3f, fireLights ? 7e5f : 0f);
                            j.axis = JetAxis(h); j.smokeSize = 0.7f * S;
                            jets.Add(j);
                        }
                        foreach (var pn in panels)
                        {
                            var j = AddAt(FireKind.Jet, pn, 0.85f, 2.8f * H, 0.25f, fireLights ? 9e5f : 0f);
                            j.axis = (pn.Normal + Vector3.up * 2f).normalized; j.smokeSize = 0.9f * S;
                            panelJets.Add(j);
                        }
                        ring = fx.AddSource(FireKind.Ring, transform, turretRing, ringR, 1.2f * S, 0.4f, 0f);
                        ring.axis = up; ring.smokeSize = 0.6f * S;
                        // the blast inside: a flash out of the ring's gap, smoke puffed out of the hatches (the propellant's:
                        // white-grey - black smoke only once the fuel burns, after the flames come up)
                        fx.Pop(transform.TransformPoint(turretRing), 1.2f * S, 0.15f);
                        foreach (var h in hatchSpots) fx.Pop(h.World, 0.6f * S, 0.1f);
                        nextBurst = Range(3f, 5f);
                    }
                    else
                    {
                        Vector3 rw = transform.TransformPoint(turretRing);
                        // live: the whole gas of the blast (flash, cloud, skirt of dust, the column after) is one fluid
                        if (liveExplosion && SystemInfo.supportsComputeShaders)
                        {
                            float gy = transform.TransformPoint(new Vector3(turretRing.x, groundY, turretRing.z)).y;
                            vol = BurstVolume.Spawn(rw + up * 0.4f, gy, liveExplosionKg * S * S * S, 1 + rng.Next(1 << 20), fx.sceneWind ? FxWind.Mean : fx.wind);
                            vol.life = liveSmokeFeed ? 60f : liveExplosionTime;
                        }
                        fx.Detonation(rw + up * 0.4f, 2.0f * S, 7, 14, vol != null);
                        if (!vol) GroundBurst(rw, 2f * S * S * S);   // the soil round it, hit hard (high pressure): not a second fireball
                        // the blast wave over the ground: stones, clods and grit thrown out all round the hull, a ring of dust pushed out flat
                        // (live: the volume lifts the dust itself; only the stones and clods)
                        if (groundShock)
                        {
                            var imp = ImpactFX.Ensure();
                            float da = imp.dustAmount;
                            if (vol) imp.dustAmount = 0f;
                            imp.GroundShock(rw, 0.5f * Wh, 0.5f * Lh + 9f * S, S * S * S, transform, tank ? tank.turret : null);
                            imp.dustAmount = da;
                        }
                        TossTurret();
                        chimney = fx.AddSource(FireKind.Jet, transform, turretRing, 0.55f * ringR, 2.8f * H, 0.55f, fireLights ? 1.2e6f : 0f);
                        chimney.axis = up; chimney.smokeSize = 1.2f * S;
                        jets.Add(chimney);
                        // the hull's own hatches (the driver's) blow flame too
                        foreach (var h in hatchSpots)
                        {
                            if (h.anchor != transform) continue;
                            var j = AddAt(FireKind.Jet, h, 0.6f, 1.6f * H, 0.4f, 0f);
                            j.axis = JetAxis(h); j.smokeSize = 0.6f * S;
                            jets.Add(j);
                        }
                        if (TossedTurret)
                        {
                            // the thrown turret burns inside: out of its hatches (or its open bottom)
                            Spot ts = default; bool found = false;
                            foreach (var h in hatchSpots) if (h.anchor == TossedTurret && !h.guessed) { ts = h; found = true; break; }
                            if (found) turretFire = AddAt(FireKind.Flames, ts, 1f, 0.8f * S, 0.85f, fireLights ? 2e5f : 0f);
                            else turretFire = fx.AddSource(FireKind.Flames, TossedTurret, Vector3.zero, 0.5f * S, 0.8f * S, 0.85f, fireLights ? 2e5f : 0f);
                            turretFire.smokeSize = 0.8f * S;
                        }
                        nextBurst = 0f;
                        if (vol && liveSmokeFeed)
                        {
                            // every fire of the wreck smokes into the volume: the column grows out of the burst's cloud
                            foreach (var j in jets) vol.Feed(j);
                            vol.Feed(deck); vol.Feed(deckMid);
                            foreach (var g in deckExtra) vol.Feed(g);
                            vol.Feed(turretFire);
                        }
                    }
                    nextSecondary = Range(18f, 40f);
                    nextPop = Range(2f, 6f);
                    nextBrand = Range(1f, 3f);
                    break;
            }
            if (gunFire && (level == KillLevel.SmallFire || level == KillLevel.LargeFire)) SetupGun(level, S);
            if (level >= KillLevel.LargeFire)
            {
                // wrecked: each fire smokes as its flames come up (the flames a moment first) - smoke out of the openings
                // seconds before any flame looked wrong (the blast's own puffs at the kill are separate)
                foreach (var f in new[] { deck, deckMid, ring, chimney, turretFire, gunJet }) if (f != null) f.smokeAfterFlames = true;
                foreach (var f in deckExtra) f.smokeAfterFlames = true;
                foreach (var f in jets) f.smokeAfterFlames = true;
                foreach (var f in panelJets) f.smokeAfterFlames = true;
            }
            if (level >= KillLevel.SmallFire) LiveFire();
            Killed?.Invoke(this);
            AnyKilled?.Invoke(this);
        }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            if (!IsDead) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            t += dt;
            if (exhaust)
            {
                if (t > 0.6f) { exhaust.load = 0f; exhaust.rateIdle = 0f; exhaust.rateFull = 0f; }
                if (t > 4f) { exhaust.enabled = false; exhaust = null; }
            }
            switch (Level)
            {
                case KillLevel.Disabled: StepDisabled(); break;
                case KillLevel.SmallFire: StepSmall(); break;
                default: StepLarge(dt); break;
            }
            if (gunJet != null) StepGun();
            if (charHull) SetChar(CharTarget01() * charAmount);
        }

        void StepDisabled()
        {
            if (deck == null) return;
            deck.fire = 0f;
            deck.smoke = Mathf.Clamp01(t / 3f) * Mathf.Clamp01((40f - t) / 15f) * 0.35f;
            if (t > 40f) { fx.Remove(deck); deck = null; }
        }

        void StepSmall()
        {
            if (deck == null) return;
            float end = smallFireTime;
            deck.fire = Mathf.Clamp01((t - 1.5f) / 3f) * Mathf.Clamp01((end + 40f - t) / 40f);
            deck.smoke = t < end + 40f ? Mathf.Clamp01(t / 2f) * 0.75f : Smoulder(t - end - 40f) * 0.5f;
            if (smoulderTime > 0f && t > end + 40f + smoulderTime + 30f) { fx.Remove(deck); deck = null; if (gunJet != null) { fx.Remove(gunJet); gunJet = null; } }
        }

        void StepLarge(float dt)
        {
            float blazeEnd = blazeTime, dieEnd = blazeTime + dieDownTime;
            bool toss = Level == KillLevel.TurretToss;
            // the hull fire: spreads over the deck, blazes, dies down, smoulders
            float spread = toss ? Mathf.Clamp01(t / 3f) : Mathf.Clamp01((t - 0.4f) / 10f);   // (3: catching within a second of the blast - with nothing but smoke for 2 s it read as smoke before fire)
            float hull = t < blazeEnd ? 1f : t < dieEnd ? Mathf.Lerp(1f, 0.2f, (t - blazeEnd) / dieDownTime) : Mathf.Clamp01(0.2f * (1f - (t - dieEnd) / 60f));
            float smoke = t < blazeEnd ? 1f : t < dieEnd ? Mathf.Lerp(1f, 0.45f, (t - blazeEnd) / dieDownTime) : Smoulder(t - dieEnd) * 0.45f;
            if (deck != null) { deck.fire = spread * hull; deck.smoke = Mathf.Max(spread, Mathf.Clamp01(t / 1.5f) * 0.6f) * smoke; }
            for (int i = 0; i < deckExtra.Count; i++)
            {
                float sp = toss ? spread : Mathf.Clamp01((t - 1.4f - 2f * i) / 10f);   // the next grille catches a little later
                deckExtra[i].fire = sp * hull; deckExtra[i].smoke = sp * smoke;
            }
            if (deckMid != null) { deckMid.fire = Mathf.Clamp01((t - (toss ? 4f : 2.4f)) / 10f) * hull * (toss ? 1f : 0.85f); deckMid.smoke = deckMid.fire * smoke; }
            if (turretFire != null) { float tf = Mathf.Clamp01((t - 0.5f) / 2f) * Mathf.Clamp01((blazeTime * 0.6f - t) / 30f); turretFire.fire = tf; turretFire.smoke = Mathf.Max(tf, t < blazeTime * 0.6f + 60f ? 0.3f : 0f); }

            // the cook-off: bursts of flame, weaker each time, until late in the blaze
            float cookEnd = blazeEnd * 0.75f;
            float jetLow = t > (toss ? 3f : 0.6f) && t < dieEnd ? 0.1f * hull : 0f;   // between bursts a small flame stays in the hatches (3: from just after the blast)
            float env = 0f;
            if (burstStart >= 0f)
            {
                float a = t - burstStart;
                if (a >= burstDur) { burstStart = -1f; nextBurst = t + Range(3f, 10f); }
                else env = Mathf.Clamp01(a / 2f) * Mathf.Clamp01((burstDur - a) / (0.25f * burstDur)) * burstPeak;
            }
            else if (t >= nextBurst && t < cookEnd)
            {
                burstStart = t; bursts++;
                // where it blows out: the blow-off panels if it has them (that is what they are for), else the
                // hatches; now and then the ring's gap
                float rr = R();
                burstWhere = !toss && ring != null && rr < (panelJets.Count > 0 ? 0.15f : 0.3f) ? 2
                           : panelJets.Count > 0 && (jets.Count == 0 || rr < 0.8f) ? 1 : 0;
                if (burstWhere == 1 && !panelsBlown)
                {
                    // the panels blow off: a pop out of each
                    panelsBlown = true;
                    foreach (var pn in panels) fx.Pop(pn.World, 0.9f, 0.3f, pn.Normal);
                }
                burstDur = Mathf.Min(20f, Mathf.Lerp(18f, 5f, Mathf.Clamp01(bursts / 6f)) + Range(0f, 6f)) * (toss && bursts == 1 ? 1.4f : 1f);
                burstPeak = Mathf.Max(0.35f, 1f - 0.13f * (bursts - 1)) * (0.85f + 0.3f * R());
                // the hull rocks down on its suspension as the jet starts
                var body = tank ? tank.Body : null;
                if (body && !body.isKinematic) body.AddForce(-transform.up * body.mass * 0.35f * burstPeak, ForceMode.Impulse);
            }
            // smoke first (before the flames), white-grey propellant smoke while jetting
            float preSmoke = t < 6f ? Mathf.Clamp01(t / 0.5f) : 0f;
            for (int i = 0; i < jets.Count + panelJets.Count; i++)
            {
                bool panel = i >= jets.Count;
                var j = panel ? panelJets[i - jets.Count] : jets[i];
                float e = burstWhere == (panel ? 1 : 0) ? env : 0f;
                if (j == chimney && t < 14f) e = Mathf.Max(e, Mathf.Clamp01((t - 0.3f) / 1f) * Mathf.Clamp01((14f - t) / 4f));   // the open ring: roaring at once
                j.fire = Mathf.Max(e * (0.75f + 0.25f * Mathf.PerlinNoise(i * 7.1f, t * 1.3f)), panel && !panelsBlown ? 0f : jetLow);
                j.smoke = Mathf.Max(panel ? 0f : preSmoke, 0.85f * e, (panel && !panelsBlown ? 0f : 0.35f) * hull * Mathf.Clamp01(t / 4f));
                // (while it jets: the propellant's white mixed with the burning stowage's black - the flame lumps go dark
                // at their tops and the smoke over them must carry that on up; white over them, the black came and went)
                j.soot = Mathf.Lerp(0.85f, 0.6f, Mathf.Clamp01(e * 2f));
            }
            if (ring != null)
            {
                float e = burstWhere == 2 ? env : 0f;
                ring.fire = e;
                ring.smoke = 0.7f * e;
            }

            if (t < blazeEnd)
            {
                // ammunition popping, bits flying, the odd secondary explosion
                if (t >= nextPop)
                {
                    nextPop = t + Range(2f, 8f);
                    Vector3 at = PickFirePoint();
                    fx.Pop(at, Range(0.3f, 0.7f), 0.2f);
                }
                if (t >= nextBrand)
                {
                    nextBrand = t + Range(0.8f, 3.5f) / Mathf.Max(env + 0.3f, 0.3f);
                    int n = 1 + rng.Next(3);
                    Vector3 at = PickFirePoint();
                    for (int i = 0; i < n; i++) fx.Throw(at, (transform.up * Range(5f, 11f) + UnityEngine.Random.insideUnitSphere * 5f), R() < 0.25f, true, Range(1.5f, 4f));
                }
                if (secondaryExplosions && t >= nextSecondary)
                {
                    nextSecondary = t + Range(20f, 50f);
                    Vector3 at = transform.TransformPoint(turretRing) + transform.up * 0.5f;
                    fx.Detonation(at, Range(0.8f, 1.2f), 4 + rng.Next(4), 3 + rng.Next(4));
                    var body = tank ? tank.Body : null;
                    if (body && !body.isKinematic) body.AddForce(-transform.up * body.mass * 0.4f, ForceMode.Impulse);
                }
            }
            // all out: drop the sources
            if (smoulderTime > 0f && t > dieEnd + 60f + smoulderTime + 30f && deck != null)
            {
                if (fireVol) { fireVol.Stop(); fireVol = null; }
                foreach (var s in new[] { deck, deckMid, ring, turretFire, gunJet }) if (s != null) fx.Remove(s);
                gunJet = null;
                foreach (var s in jets) fx.Remove(s);
                foreach (var s in panelJets) fx.Remove(s);
                foreach (var s in deckExtra) fx.Remove(s);
                deck = deckMid = ring = turretFire = chimney = null; jets.Clear(); panelJets.Clear(); deckExtra.Clear();
            }
        }

        /// <summary>The hull's flames as a fluid over the hull (liveFire): every fire source on it feeds the grid.</summary>
        void LiveFire()
        {
            if (!liveFire || !Application.isPlaying || !SystemInfo.supportsComputeShaders || fx == null) return;
            var srcs = new List<FireSource> { deck, deckMid, chimney };
            srcs.AddRange(deckExtra); srcs.AddRange(jets); srcs.AddRange(panelJets);
            float top = 0f;
            foreach (var s in srcs)
                if (s != null && s.anchor == transform && s.kind != FireKind.Ring)
                    top = Mathf.Max(top, s.local.y - groundY + s.height * (s.kind == FireKind.Jet ? Mathf.Max(0.3f, s.axis.y) : 1f) * 1.1f);
            if (top <= 0.5f) return;
            Vector3 centre = new Vector3(hullCentre.x, groundY, hullCentre.z);
            fireVol = FireVolume.Spawn(transform, centre, new Vector2(Wh, Lh), Mathf.Min(top, 16f), fx.sceneWind ? FxWind.Mean : fx.wind);
            foreach (var s in srcs) if (s != null && s.anchor == transform) fireVol.Feed(s);
        }

        // ------------------------------------------------------------------ the gun

        /// <summary>A jet at the muzzle (the barrel's far end: the muzzle point if set, else the end of the gun's meshes).
        /// 2: a thin wisp first, the flame after gunFireDelay; 3: the flame at once (the blast inside drives it out).</summary>
        void SetupGun(KillLevel level, float S)
        {
            if (!tank) return;
            Vector3 local = Vector3.zero;
            gunAnchor = tank.muzzle;
            if (!gunAnchor)
            {
                gunAnchor = tank.barrel ? tank.barrel : tank.gun;
                if (!gunAnchor || gunAnchor == transform) return;
                // the far end of the barrel: the gun's meshes' furthest reach along its forward, on its axis
                float far = 0f; bool any = false;
                foreach (var r in gunAnchor.GetComponentsInChildren<Renderer>())
                {
                    if (r is ParticleSystemRenderer) continue;
                    var b = r.bounds;
                    for (int c = 0; c < 8; c++)
                    {
                        Vector3 p = b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                        float d = Vector3.Dot(p - gunAnchor.position, gunAnchor.forward);
                        if (!any || d > far) { far = d; any = true; }
                    }
                }
                if (!any || far < 0.5f) return;
                local = gunAnchor.InverseTransformPoint(gunAnchor.position + gunAnchor.forward * far);
            }
            bool small = level == KillLevel.SmallFire;
            gunJet = fx.AddSource(FireKind.Jet, gunAnchor, local, 0.09f * S, gunFlameLength * S * (small ? 0.75f : 1f), 0.4f, fireLights ? (small ? 4e5f : 7e5f) : 0f);
            gunJet.axis = gunAnchor.forward;
            gunJet.lift = 2.5f; gunJet.torch = true;
            gunFlareK = small ? 0.8f : 1f;
            gunFlareAt = small ? Range(gunFireDelay.x, Mathf.Max(gunFireDelay.x, gunFireDelay.y)) : Range(0.4f, 1.2f);
            gunFlareDur = Mathf.Max(1f, gunFlameTime) * (small ? Range(0.6f, 1f) : Range(0.9f, 1.4f));
            gunFlared = false;
        }

        void StepGun()
        {
            var j = gunJet;
            if (gunAnchor) j.axis = gunAnchor.forward;   // (the gun sinks as its hydraulics bleed off)
            float S = Mathf.Clamp(Lh / 7f, 0.5f, 1.6f);
            bool small = Level == KillLevel.SmallFire;
            // the flame's length and thickness (set here each frame: changed in the inspector, they show at once)
            j.height = gunFlameLength * S * (small ? 0.75f : 1f);
            j.torchCore = Mathf.Max(0.05f, gunFlameWidth * S * (small ? 0.9f : 1f));
            float a = t - gunFlareAt;
            if (!gunFlared && a >= 0f)
            {
                gunFlared = true;
                // the charges catch: a bang at the muzzle, flame and sparks shot out along the bore; the hull dips
                fx.Pop(j.Position + j.axis * 0.3f, (small ? 0.5f : 0.8f) * S, 0.3f, j.axis, smoke: false);   // (no balls of smoke: the torch's own white smoke follows)
                var body = tank ? tank.Body : null;
                if (small && body && !body.isKinematic) body.AddForce(-transform.up * body.mass * 0.2f, ForceMode.Impulse);
            }
            // the flame: up in a moment, roaring hardest at first, settling, then dying away over its last 40 %
            float flare = 0f;
            if (a >= 0f && a < gunFlareDur)
                flare = Mathf.Clamp01(a / 0.25f) * Mathf.Lerp(1f, 0.75f, Mathf.Clamp01((a - 1f) / 2f)) * Mathf.Clamp01((gunFlareDur - a) / (0.4f * gunFlareDur)) * gunFlareK;
            float fire = flare;
            j.fire = fire * (0.8f + 0.2f * Mathf.PerlinNoise(j.local.x * 3f + 5f, t * 1.7f));
            // the smoke: before - a thin grey wisp out of the bore (2); while it roars - thick white-grey propellant smoke;
            // after - it settles into a steady darker smoke, dying with the fire inside
            float after;
            if (small)
            {
                float end = smallFireTime;
                after = t < end + 40f ? 0.55f : Smoulder(t - end - 40f) * 0.35f;
            }
            else
            {
                float dieEnd = blazeTime + dieDownTime;
                after = t < blazeTime ? 0.6f : t < dieEnd ? Mathf.Lerp(0.6f, 0.3f, (t - blazeTime) / dieDownTime) : Smoulder(t - dieEnd) * 0.3f;
            }
            float puffs = 0.6f + 0.4f * Mathf.PerlinNoise(t * 1.2f, 3.7f);   // (footage: it comes out of the bore in puffs, one after another)
            float settle = Mathf.Clamp01((a - gunFlareDur * 0.6f) / (0.4f * gunFlareDur + 3f));   // 0 while it roars .. 1 settled
            if (a < 0f)
            {
                // (2) before it flares: a thin white wisp
                float w = Mathf.Clamp01((t - 3f) / 4f);
                j.smoke = 0.4f * w * puffs; j.smokeOpacity = 0.9f; j.soot = 0.1f; j.smokeSize = 0.22f * S * gunSmokeWidth;
            }
            else
            {
                // (footage: white even with black smoke all round it - the propellant's, which burns clean (it carries its
                //  own oxygen): water vapour and fine salts, white to grey, thinning out into the air; the black fuel smoke
                //  goes out of the hatches and grilles)
                j.smoke = Mathf.Max(0.95f * fire, after * Mathf.Clamp01(a / 1.5f) * Mathf.Lerp(1f, puffs, settle));
                j.smokeOpacity = Mathf.Lerp(1f, 0.8f, settle);
                j.soot = Mathf.Lerp(0.1f, small ? 0.2f : 0.3f, settle * (1f - fire));
                j.smokeSize = Mathf.Lerp(0.6f, 0.35f, settle) * S * gunSmokeWidth;
            }
        }

        float Smoulder(float since) => smoulderTime <= 0f ? 1f : Mathf.Clamp01(1f - (since - smoulderTime) / 30f);

        float CharTarget01()
        {
            switch (Level)
            {
                case KillLevel.SmallFire: return 0.3f * Mathf.SmoothStep(0f, 1f, t / Mathf.Max(smallFireTime, 1f));
                case KillLevel.LargeFire: return Mathf.SmoothStep(0f, 1f, (t - 3f) / 50f);
                case KillLevel.TurretToss: return Mathf.SmoothStep(0f, 1f, t / 25f);
                default: return 0f;
            }
        }

        Vector3 PickFirePoint()
        {
            float r = R();
            if (Level != KillLevel.TurretToss && r < 0.5f && hatchSpots.Count > 0) { var h = hatchSpots[rng.Next(hatchSpots.Count)]; return h.World + h.Normal * 0.2f; }
            if (Level != KillLevel.TurretToss && r < 0.65f && panels.Count > 0 && panelsBlown) { var h = panels[rng.Next(panels.Count)]; return h.World + h.Normal * 0.2f; }
            if (r < 0.8f) { var g = grilles[rng.Next(grilles.Count)]; return g.World + transform.up * 0.3f; }
            return transform.TransformPoint(turretRing) + transform.up * 0.3f;
        }

        /// <summary>A fire source on a spot (its area, its frame), the area scaled by 'area'.</summary>
        FireSource AddAt(FireKind kind, Spot sp, float area, float height, float soot, float lumen)
        {
            var s = fx.AddSource(kind, sp.anchor, sp.local + sp.rot * Vector3.up * 0.03f, Mathf.Max(0.05f, sp.Radius * area), height, soot, lumen);
            if (!sp.round) s.rect = sp.half * area;
            s.localRot = sp.rot;
            return s;
        }

        /// <summary>A jet blows out along the hatch's normal, turned up (hot gas rises).</summary>
        Vector3 JetAxis(Spot h) => (h.Normal + Vector3.up * 1.5f).normalized;

        // ------------------------------------------------------------------ the turret

        void TossTurret()
        {
            var tur = tank ? tank.turret : null;
            if (!tur || tur == transform) return;
            var body = tank.Body;
            Vector3 v0 = body ? body.linearVelocity : Vector3.zero;
            var hullCols = GetComponentsInChildren<Collider>();
            var turretCols = tur.GetComponentsInChildren<Collider>();
            tank.gunDroopSpeed = 0f;
            tur.SetParent(null, true);
            var trb = tur.gameObject.GetComponent<Rigidbody>();
            if (!trb) trb = tur.gameObject.AddComponent<Rigidbody>();
            float total = body ? body.mass : 50000f;
            trb.mass = total * turretMassShare;
            if (body) body.mass = Mathf.Max(total - trb.mass, total * 0.4f);
            trb.interpolation = RigidbodyInterpolation.Interpolate;
            trb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            trb.isKinematic = false;
            if (turretCols.Length == 0)
            {
                // no colliders of its own: a box round what it shows
                var box = tur.gameObject.AddComponent<BoxCollider>();
                var b = LocalBounds(tur, tur);
                box.center = b.center; box.size = b.size;
                turretCols = new Collider[] { box };
            }
            bool high = R() < highTossChance;
            TossHeight = high ? Range(18f, 40f) : Range(6f, 12f);
            float az = R() * Mathf.PI * 2f;
            Vector3 side = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az)) * (high ? Range(3f, 8f) : Range(1.5f, 4f));
            trb.linearVelocity = v0 + Vector3.up * Mathf.Sqrt(2f * 9.81f * TossHeight) + side;
            Vector3 spinAxis = Vector3.Cross(Vector3.up, side.normalized + new Vector3(0.01f, 0f, 0f)).normalized;
            trb.angularVelocity = (spinAxis + UnityEngine.Random.insideUnitSphere * 0.4f).normalized * (high ? Range(3f, 7f) : Range(1.5f, 4f));
            // keep it off the hull while it leaves (it sits on it, overlapping)
            var own = new HashSet<Collider>(turretCols);
            var hullOnly = Array.FindAll(hullCols, c => c && !own.Contains(c));
            foreach (var a in turretCols) foreach (var h in hullOnly) if (a && h) Physics.IgnoreCollision(a, h, true);
            StartCoroutine(Collide(turretCols, hullOnly, 0.8f));
            if (!tur.GetComponent<WreckPiece>()) tur.gameObject.AddComponent<WreckPiece>();
            TossedTurret = tur;
        }

        System.Collections.IEnumerator Collide(Collider[] a, Collider[] b, float after)
        {
            yield return new WaitForSeconds(after);
            foreach (var x in a) foreach (var y in b) if (x && y && x != y) Physics.IgnoreCollision(x, y, false);
        }

        /// <summary>The blast out of the turret ring throws the ground round the tank up too (the impact effect's burst on the soil under it).</summary>
        void GroundBurst(Vector3 near, float explosiveKg)
        {
            var hits = Physics.RaycastAll(near + Vector3.up * 2f, Vector3.down, 30f, ~0, QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (var h in hits)
            {
                if (h.collider.transform.IsChildOf(transform) || (tank && tank.turret && h.collider.transform.IsChildOf(tank.turret))) continue;
                ImpactFX.Ensure().Hit(h.point, h.normal, Vector3.down * 300f, 90f, 5f, explosiveKg, h.collider);
                return;
            }
        }

        // ------------------------------------------------------------------ the tank's shape

        void Measure()
        {
            var tur = tank ? tank.turret : null;
            Bounds? turBounds = null;
            // the shape the physics knows (the builder's COL_Hull / COL_Turret: no antennas, no turret basket hanging
            // inside the hull, no tracks); what is drawn when there are none
            var all = LocalBounds(transform, transform, tur);
            var hb = ColliderBounds(transform, tur, c => c.name == "COL_Hull") ?? ColliderBounds(transform, tur, c => !(c is CapsuleCollider) && !c.isTrigger) ?? all;
            Lh = Mathf.Max(hb.size.z, 1f); Wh = Mathf.Max(all.size.x, hb.size.x, 1f);
            hullTopY = hb.max.y;
            hullCentre = hb.center;
            // the ground: straight down under the hull (else the lowest thing drawn: the tracks)
            groundY = all.min.y;
            Vector3 down = transform.TransformPoint(new Vector3(hb.center.x, hb.max.y, hb.center.z));
            foreach (var h in SortedHits(down, -transform.up, hb.size.y + 6f))
            {
                if (h.collider.transform.IsChildOf(transform) || (tur && h.collider.transform.IsChildOf(tur))) continue;
                groundY = transform.InverseTransformPoint(h.point).y;
                break;
            }
            if (tur)
            {
                var tb = ColliderBounds(tur, null, c => c.name == "COL_Turret")
                         ?? ColliderBounds(tur, null, c => !c.isTrigger && (c.transform == tur || c.transform.parent == tur))
                         ?? LocalBounds(tur, transform);
                if (tb.max.y > hullTopY + 1.6f) tb.max = new Vector3(tb.max.x, hullTopY + 1.6f, tb.max.z);   // an antenna, a gun mount: not the roof
                turBounds = tb;
                turretTopY = tb.max.y;
                hullTopY = Mathf.Max(Mathf.Min(hullTopY, tb.min.y + 0.05f), groundY + 0.6f);
                ringR = Mathf.Clamp(Mathf.Min(tb.size.x, tb.size.z) * 0.38f, 0.5f, 1.6f);
                var ri = GetComponentInChildren<TurretRingInterior>();
                if (ri) ringR = ri.innerDiameter * 0.5f;
                Vector3 tp = transform.InverseTransformPoint(tur.position);
                turretRing = new Vector3(tp.x, hullTopY, tp.z);
            }
            else
            {
                turretTopY = hullTopY;
                ringR = 0.8f;
                turretRing = new Vector3(hb.center.x, hullTopY, hb.center.z);
            }
            H = Mathf.Max(turretTopY - groundY, 1f);

            // where the fire comes out: what was placed (and its mirror image), guesses for the kinds not placed
            grilles.Clear(); hatchSpots.Clear(); panels.Clear();
            foreach (var o in openings)
            {
                if (o == null) continue;
                Add(o);
                if (o.mirror) Add(o.Mirrored());
            }
            Quaternion flat = Quaternion.identity;
            if (grilles.Count == 0)
            {
                // the engine deck: behind the turret's bustle (the fire must not burn under it, out of sight)
                float z = hb.min.z + 0.22f * Lh;
                if (tur)
                {
                    float rear = ColliderBounds(tur, null, c => c.name == "COL_Turret")?.min.z ?? LocalBounds(tur, transform).min.z;
                    if (rear - hb.min.z > 0.9f) z = Mathf.Min(z, 0.5f * (hb.min.z + rear));
                    else z = hb.min.z + 0.12f * Lh;
                }
                grilles.Add(new Spot { anchor = transform, local = new Vector3(hullCentre.x, hullTopY, z), rot = flat, half = new Vector2(0.32f * Wh, 0.32f * Wh), round = true, guessed = true });
            }
            if (hatchSpots.Count == 0)
            {
                if (tur && turBounds.HasValue)
                {
                    var tb = turBounds.Value;
                    Vector3 tp = transform.InverseTransformPoint(tur.position);
                    float hx = tb.size.x * 0.22f, hz = tp.z - Mathf.Min(tb.size.x, tb.size.z) * 0.12f;
                    foreach (float sx in new[] { -1f, 1f })
                        hatchSpots.Add(new Spot { anchor = tur, local = tur.InverseTransformPoint(transform.TransformPoint(new Vector3(tp.x + sx * hx, tb.max.y, hz))),
                                                  rot = Quaternion.Inverse(tur.rotation) * transform.rotation, half = Vector2.one * 0.3f, round = true, guessed = true });
                }
                else hatchSpots.Add(new Spot { anchor = transform, local = new Vector3(hb.center.x, hullTopY, hb.center.z + 0.15f * Lh), rot = flat, half = Vector2.one * 0.3f, round = true, guessed = true });
            }

            void Add(TankOpening o)
            {
                var anchor = o.part == TankOpening.Part.Turret && tur ? tur : transform;   // no turret: on the hull
                var sp = new Spot { anchor = anchor, local = o.position, rot = o.rotation, half = o.Half, round = o.shape == TankOpening.Shape.Circle };
                switch (o.kind)
                {
                    case TankOpening.Kind.EngineGrille: grilles.Add(sp); break;
                    case TankOpening.Kind.BlowOffPanel: panels.Add(sp); break;
                    default: hatchSpots.Add(sp); break;
                }
            }
        }

        static RaycastHit[] SortedHits(Vector3 from, Vector3 dir, float dist)
        {
            var hits = Physics.RaycastAll(from, dir, dist, ~0, QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            return hits;
        }

        /// <summary>The bounds (in this tank's space) of the colliders under 'root' (not under 'skip') that 'pick' takes; null: none.</summary>
        Bounds? ColliderBounds(Transform root, Transform skip, Predicate<Collider> pick)
        {
            bool any = false;
            var b = new Bounds();
            void Add(Vector3 p) { if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p); }
            foreach (var c in root.GetComponentsInChildren<Collider>())
            {
                if (skip && c.transform.IsChildOf(skip)) continue;
                if (!pick(c)) continue;
                Bounds lb;
                if (c is BoxCollider bc) lb = new Bounds(bc.center, bc.size);
                else if (c is MeshCollider mc && mc.sharedMesh) lb = mc.sharedMesh.bounds;
                else if (c is SphereCollider sc) lb = new Bounds(sc.center, Vector3.one * sc.radius * 2f);
                else if (c is CapsuleCollider cc) lb = new Bounds(cc.center, new Vector3(cc.radius * 2f, cc.radius * 2f, cc.radius * 2f) + (cc.direction == 0 ? Vector3.right : cc.direction == 1 ? Vector3.up : Vector3.forward) * Mathf.Max(0f, cc.height - 2f * cc.radius));
                else continue;
                var m = transform.worldToLocalMatrix * c.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                    Add(m.MultiplyPoint3x4(lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
            }
            return any ? b : (Bounds?)null;
        }

        /// <summary>The bounds of what 'root' shows (renderers under it, not under 'skip'), in 'space'.</summary>
        static Bounds LocalBounds(Transform root, Transform space, Transform skip = null)
        {
            bool any = false;
            var b = new Bounds();
            foreach (var r in root.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                // (the effects' own pieces made at run time hang under the tank too - flying soil lumps and clods from the
                // tracks: a tank that drove on soil measured tens of metres wide and got a huge fire grid)
                if ((r.gameObject.hideFlags & HideFlags.DontSave) != 0) continue;
                if (skip && r.transform.IsChildOf(skip)) continue;
                var lb = r.localBounds;
                var m = space.worldToLocalMatrix * r.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 c = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = m.MultiplyPoint3x4(c);
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            if (!any) b = new Bounds(Vector3.up, new Vector3(3f, 2f, 7f));
            return b;
        }

        // ------------------------------------------------------------------ charring

        void SetupChar()
        {
            charTargets.Clear();
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                // (the effects' own pieces made at run time hang under the tank too - flying soil lumps and clods from the
                // tracks: a tank that drove on soil measured tens of metres wide and got a huge fire grid)
                if ((r.gameObject.hideFlags & HideFlags.DontSave) != 0) continue;
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                    if (mats[i] && mats[i].HasProperty(BaseColorId)) charTargets.Add(new CharTarget { r = r, index = i, baseColor = mats[i].GetColor(BaseColorId) });
            }
        }

        void SetChar(float c)
        {
            charNow = c;
            if (Mathf.Abs(c - charSet) < 0.004f) return;
            charSet = c;
            if (mpb == null) mpb = new MaterialPropertyBlock();
            // burnt paint: brown-black, a little lighter where it is grey ash
            Color tint = Color.Lerp(Color.white, new Color(0.11f, 0.095f, 0.085f), c);
            foreach (var ct in charTargets)
            {
                if (!ct.r) continue;
                ct.r.GetPropertyBlock(mpb, ct.index);
                Color bc = ct.baseColor * tint; bc.a = ct.baseColor.a;
                mpb.SetColor(BaseColorId, bc);
                ct.r.SetPropertyBlock(mpb, ct.index);
            }
        }

        // ------------------------------------------------------------------ editor

        [ContextMenu("撃破: 1 変化なし")] void KillDisabled() => Kill(KillLevel.Disabled);
        [ContextMenu("撃破: 2 小規模に燃える")] void KillSmall() => Kill(KillLevel.SmallFire);
        [ContextMenu("撃破: 3 大規模に燃える")] void KillLarge() => Kill(KillLevel.LargeFire);
        [ContextMenu("撃破: 4 砲塔が飛ぶ")] void KillToss() => Kill(KillLevel.TurretToss);

        /// <summary>Debug: the measured shape and the fire points.</summary>
        public string Info() => $"{Level} t {t:0.0}: ground {groundY:0.00}, hull top {hullTopY:0.00}, turret top {turretTopY:0.00}, H {H:0.00}, L {Lh:0.00}, W {Wh:0.00}, ring r {ringR:0.00}; " +
                                $"ring {turretRing}; gun {(gunJet != null ? $"flame at {gunFlareAt:0.0} s for {gunFlareDur:0.0} s, h {gunJet.height:0.0} core {gunJet.torchCore:0.00}" : "none")}; grilles {grilles.Count}, hatches {hatchSpots.Count}, blow-off panels {panels.Count} ({openings.Count} placed); bursts {bursts}, toss {TossHeight:0.0} m, char {charNow:0.00} ({charTargets.Count} materials)";
    }
}
