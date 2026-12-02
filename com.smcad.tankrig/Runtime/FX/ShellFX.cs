// The main gun's shells in flight (APFSDS, HEAT-FS). A real shell is too fast to see well; this draws what a camera
// catches, a little played up:
//   - the shell itself: its model (ShellModels: an M829A4-class dart, an M830A1-class projectile), spinning slowly on
//     its canted fins, with motion vectors (HDRP motion blur smears it), and a thin dark smear behind it as long as it
//     flies while the shutter is open
//   - its shock waves: the cone off the nose and the one off the fins, at the Mach angle for its speed (narrower the
//     faster it flies); the scene behind is bent through them a little (the flash pass, full resolution)
//   - a faint tracer at the tail, in the ammunition's tracer colour (AmmoType.tracer)
//   - the air it tore through: a line of heat haze behind it for a fraction of a second
//   - the sabot: its pieces (the model's, when there are 3) come off just past the muzzle, open out tumbling end over
//     end, slow down fast and fall a few hundred metres on, bouncing on the ground
//   - fired low over the ground: its shock wave lifts a line of dust off the ground under it (the particle main gun)
using System.Collections.Generic;
using TankRig.Sights;
using UnityEngine;

namespace TankRig.FX
{
    [AddComponentMenu("")]
    [DefaultExecutionOrder(60)]   // after TankBallistics (50) moved the rounds this frame: the models are drawn where they are now
    public class ShellFX : MonoBehaviour, IFlashParticles
    {
        public TankController controller;
        [Tooltip("シャッター時間（秒）: 弾のぶれの長さ = 速さ × これ")] public float shutter = 1f / 60f;
        [Tooltip("弾のぶれの濃さ（APFSDS / HEAT-FS。実物はほとんど見えない。少し盛った値）")] public Vector2 smearOpacity = new Vector2(0.4f, 0.6f);
        [Tooltip("弾の後ろの陽炎の強さ（0 = なし）")] [Range(0f, 3f)] public float hazeTrail = 1f;
        [Tooltip("陽炎の残る時間（秒）")] public float hazeTime = 0.25f;
        [Tooltip("低く飛んだときに地面から土煙が立つ高さ（m、0 = なし）")] public float dustLineHeight = 2.5f;
        [Tooltip("土煙の線が立つ距離（m）")] public float dustLineRange = 350f;
        [Tooltip("土煙の平均の間隔（m）。間隔は不揃いで、ところどころ途切れる")] public float dustLineStep = 4f;
        [Tooltip("装弾筒の花びらが地面に残る時間（秒）")] public float petalLinger = 20f;
        [Tooltip("砲弾のモデル（弾体・装弾筒）を描く")] public bool models = true;
        [Tooltip("弾の回転（回/秒）。安定翼のねじれで回る")] public float spin = 12f;
        [Tooltip("衝撃波（弾頭と安定翼から出る円錐）で後ろの景色が歪む強さ（0 = なし）")] [Range(0f, 3f)] public float shockWave = 1f;
        [Tooltip("衝撃波の円錐の長さ（m）")] public float shockLength = 9f;
        [Tooltip("衝撃波の線の濃さ（シャドウグラフ風の演出。0 = 歪みだけ）")] [Range(0f, 0.5f)] public float shockContrast = 0.4f;
        [Tooltip("曳光の明るさ（nit、弾種の曳光の明るさ 1 のとき。機関銃の曳光弾と同じ尺度）")] public float tracerRadiance = 6e4f;

        public MainGunFX mainGun;   // for the ground dust line (set by TankFx)
        Light sun;

        struct Petal
        {
            public Vector3 pos, vel, spin; public Quaternion rot; public float age, rest; public bool down;
            public ShellModels.Piece piece;   // null: the simple petal mesh
            public Matrix4x4 prev; public bool hasPrev;
        }
        readonly List<Petal> petals = new List<Petal>();
        readonly Dictionary<uint, Matrix4x4> prevFlier = new Dictionary<uint, Matrix4x4>();
        readonly List<uint> seen = new List<uint>();
        readonly Dictionary<uint, float> dustDone = new Dictionary<uint, float>();
        readonly List<uint> gone = new List<uint>();
        static Mesh petalMesh;
        Material petalMat;
        float petalScale = 1f;

        void OnEnable()
        {
            if (!sun) sun = FxScene.FindSun();
            if (!GunFlashFX.Sources.Contains(this)) GunFlashFX.Sources.Add(this);
            TankBallistics.Fired += OnFired;
        }
        void OnDisable() { GunFlashFX.Sources.Remove(this); TankBallistics.Fired -= OnFired; }

        public Vector3 SunDir => FxScene.DirOf(sun ? sun : FxScene.Sun);
        public Color SunLux => FxScene.LuxOf(sun ? sun : FxScene.Sun);
        public Color Ambient => new Color(0.55f, 0.65f, 0.85f) * 6000f;

        static bool IsShell(in Round r) => r.Source == RoundSource.MainGun && r.Ammo != null;

        void OnFired(Round r)
        {
            if (!controller || r.Owner != controller || !IsShell(r)) return;
            var a = r.Ammo;
            if (a.sabotPetals > 0) ReleaseSabot(r, a);
        }

        /// <summary>The model the round flies as (null: none, or models off).</summary>
        ShellModels.Model ModelOf(in Round r) => models && r.Ammo != null ? ShellModels.For(r.Ammo.kind) : null;

        /// <summary>The round's frame: nose at its position, +Z along its flight, turned by its spin.</summary>
        Quaternion Frame(in Round r, Vector3 f)
        {
            float roll = (r.id * 137.5f + r.age * spin * 360f) % 360f;
            return Quaternion.LookRotation(f, Mathf.Abs(f.y) > 0.99f ? Vector3.forward : Vector3.up) * Quaternion.AngleAxis(roll, Vector3.forward);
        }

        // ------------------------------------------------------------------ sabot

        void ReleaseSabot(in Round r, AmmoType ammo)
        {
            int n = ammo.sabotPetals;
            Vector3 v = r.velocity, f = v.normalized;
            var model = ModelOf(r);
            if (model != null && model.sabot.Length == n && n > 0)
            {
                // the model's pieces, from where they sit on the round: out from the axis, nose over outwards
                Quaternion q = Frame(r, f);
                foreach (var piece in model.sabot)
                {
                    Vector3 c = q * piece.centre;
                    Vector3 radial = Vector3.ProjectOnPlane(c, f).normalized;
                    petals.Add(new Petal
                    {
                        pos = r.position + c, piece = piece, rot = q,
                        vel = v * Random.Range(0.95f, 0.98f) + radial * Random.Range(30f, 60f),
                        spin = Vector3.Cross(f, radial).normalized * Random.Range(150f, 300f) + f * Random.Range(-40f, 40f),
                    });
                }
                return;
            }
            EnsurePetals();
            Vector3 a = Vector3.Cross(f, Vector3.up);
            if (a.sqrMagnitude < 1e-4f) a = Vector3.Cross(f, Vector3.right);
            a.Normalize();
            float roll = Random.value * 360f;
            for (int i = 0; i < n; i++)
            {
                Vector3 radial = Quaternion.AngleAxis(roll + i * 360f / n, f) * a;
                petals.Add(new Petal
                {
                    pos = r.position + f * 1.2f + radial * 0.05f * petalScale,
                    // the air peels them off: out from the axis, a little behind the shell
                    vel = v * Random.Range(0.93f, 0.97f) + radial * Random.Range(35f, 70f),
                    rot = Quaternion.LookRotation(f, radial),
                    // nose over outwards, end over end
                    spin = Vector3.Cross(f, radial).normalized * Random.Range(120f, 260f) + f * Random.Range(-30f, 30f),
                });
            }
        }

        void EnsurePetals()
        {
            if (!petalMesh) petalMesh = BuildPetal();
            if (!petalMat && controller)
            {
                // the gun's own material (painted metal); any of the tank's otherwise
                Transform g = controller.barrel ? controller.barrel : controller.gun ? controller.gun : controller.transform;
                var mr = g.GetComponentInChildren<MeshRenderer>();
                if (!mr) mr = controller.GetComponentInChildren<MeshRenderer>();
                if (mr) petalMat = mr.sharedMaterial;
            }
            petalScale = 1f;
        }

        /// <summary>One petal of a 120 mm sabot: a third of a thick ring, flared at the front (the scoop), about 0.3 m long.</summary>
        static Mesh BuildPetal()
        {
            const int seg = 10;
            const float len = 0.30f, rIn = 0.016f, rOut = 0.06f, rFlare = 0.075f;
            var v = new List<Vector3>(); var t = new List<int>();
            float a0 = -60f * Mathf.Deg2Rad, a1 = 60f * Mathf.Deg2Rad;
            // rings: back inner/outer, front inner/outer (flared)
            for (int i = 0; i <= seg; i++)
            {
                float a = Mathf.Lerp(a0, a1, i / (float)seg);
                Vector3 d = new Vector3(Mathf.Sin(a), Mathf.Cos(a), 0f);   // radial (the petal's +y is outwards, +z along the shell)
                v.Add(d * rIn + Vector3.back * len * 0.5f);
                v.Add(d * rOut + Vector3.back * len * 0.5f);
                v.Add(d * rIn + Vector3.forward * len * 0.5f);
                v.Add(d * rFlare + Vector3.forward * len * 0.5f);
            }
            for (int i = 0; i < seg; i++)
            {
                int b = i * 4, c = b + 4;
                Quad(t, b + 1, c + 1, c + 3, b + 3);   // outside
                Quad(t, b + 0, b + 2, c + 2, c + 0);   // inside
                Quad(t, b + 0, c + 0, c + 1, b + 1);   // back
                Quad(t, b + 2, b + 3, c + 3, c + 2);   // front
            }
            int e = seg * 4;
            Quad(t, 0, 1, 3, 2);           // the two cut faces
            Quad(t, e, e + 2, e + 3, e + 1);
            var m = new Mesh { name = "Sabot petal", hideFlags = HideFlags.DontSave };
            m.SetVertices(v); m.SetTriangles(t, 0);
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }
        static void Quad(List<int> t, int a, int b, int c, int d) { t.Add(a); t.Add(b); t.Add(c); t.Add(a); t.Add(c); t.Add(d); }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            StepPetals(dt);
            DustLines();
            DrawFliers();
        }

        // the shells themselves (this runs after the flight moved them this frame)
        void DrawFliers()
        {
            seen.Clear();
            if (models && controller)
            {
                var rounds = TankBallistics.Rounds;
                for (int i = 0; i < rounds.Count; i++)
                {
                    var r = rounds[i];
                    if (r.Owner != controller || !IsShell(r)) continue;
                    var model = ModelOf(r);
                    if (model?.flier == null) continue;
                    float speed = r.velocity.magnitude;
                    Vector3 f = speed > 1e-3f ? r.velocity / speed : Vector3.forward;
                    Quaternion q = Frame(r, f);
                    var m = Matrix4x4.TRS(r.position, q, Vector3.one) * model.flier.align;
                    // last frame's matrix for the motion vectors (the first frame: from where it was a frame ago)
                    if (!prevFlier.TryGetValue(r.id, out var pm)) pm = Matrix4x4.TRS(r.lastPosition, q, Vector3.one) * model.flier.align;
                    Render(model.flier, m, pm);
                    prevFlier[r.id] = m;
                    seen.Add(r.id);
                    FliersDrawn++;
                }
            }
            if (prevFlier.Count > seen.Count)
            {
                gone.Clear();
                foreach (var id in prevFlier.Keys) if (!seen.Contains(id)) gone.Add(id);
                foreach (var id in gone) prevFlier.Remove(id);
            }
        }

        static void Render(ShellModels.Piece piece, Matrix4x4 m, Matrix4x4 prev)
        {
            for (int s = 0; s < piece.materials.Length; s++)
            {
                if (!piece.materials[s]) continue;
                var rp = new RenderParams(piece.materials[s])
                {
                    shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true,
                    motionVectorMode = MotionVectorGenerationMode.Object,
                };
                Graphics.RenderMesh(rp, piece.mesh, s, m, prev);
            }
        }

        void StepPetals(float dt)
        {
            const float k = 0.006f;   // tumbling plates: lots of drag, they fall a few hundred metres on
            Transform ignore = controller ? controller.transform : null;
            for (int i = petals.Count - 1; i >= 0; i--)
            {
                var p = petals[i];
                p.age += dt;
                if (p.down)
                {
                    p.rest += dt;
                    if (p.rest > petalLinger) { petals.RemoveAt(i); continue; }
                    Draw(ref p);
                    petals[i] = p;
                    continue;
                }
                float s = p.vel.magnitude;
                Vector3 v1 = p.vel / (1f + k * s * dt) + Vector3.down * 9.81f * dt;
                Vector3 move = (p.vel + v1) * 0.5f * dt;
                float len = move.magnitude;
                if (len > 1e-5f && TankPhysics.Raycast(p.pos, move / len, len + 0.05f, ~0, ignore, out var hit))
                {
                    p.pos = hit.point + hit.normal * 0.03f;
                    Vector3 rv = Vector3.Reflect(v1, hit.normal) * 0.3f;
                    rv = Vector3.ProjectOnPlane(rv, hit.normal) * 0.7f + hit.normal * Vector3.Dot(rv, hit.normal);
                    p.vel = rv;
                    p.spin *= 0.5f;
                    if (p.vel.magnitude < 2.5f)
                    {
                        // lying on the ground, on a cut face or its back
                        p.down = true;
                        p.rot = Quaternion.LookRotation(Vector3.ProjectOnPlane(p.rot * Vector3.forward, hit.normal).normalized + Vector3.ProjectOnPlane(Random.onUnitSphere, hit.normal) * 0.01f, hit.normal);
                    }
                }
                else { p.pos += move; p.vel = v1; }
                if (!p.down) p.rot = Quaternion.Normalize(Quaternion.AngleAxis(p.spin.magnitude * dt, p.spin.sqrMagnitude > 1e-6f ? p.spin.normalized : Vector3.up) * p.rot);   // (renormalised: the products drift)
                if (p.age > 30f || p.pos.y < -2000f) { petals.RemoveAt(i); continue; }
                Draw(ref p);
                petals[i] = p;
            }
        }

        void Draw(ref Petal p)
        {
            if (p.piece != null)
            {
                // about its own middle: the piece's centre at pos, turned by rot
                var m = Matrix4x4.TRS(p.pos, p.rot, Vector3.one) * Matrix4x4.Translate(-p.piece.centre) * p.piece.align;
                Render(p.piece, m, p.hasPrev ? p.prev : m);
                p.prev = m; p.hasPrev = true;
                return;
            }
            if (!petalMesh || !petalMat) return;
            Graphics.RenderMesh(new RenderParams(petalMat) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true },
                                petalMesh, 0, Matrix4x4.TRS(p.pos, p.rot, Vector3.one * petalScale));
        }

        // ------------------------------------------------------------------ the dust line under a low shell

        void DustLines()
        {
            if (!mainGun) mainGun = GetComponent<MainGunFX>();   // (TankFx may make it again when the main gun's mode changes)
            if (!mainGun || dustLineHeight <= 0f || !controller) { dustDone.Clear(); return; }
            gone.Clear();
            foreach (var id in dustDone.Keys) gone.Add(id);
            var rounds = TankBallistics.Rounds;
            Transform ignore = controller.transform;
            for (int i = 0; i < rounds.Count; i++)
            {
                var r = rounds[i];
                if (r.Owner != controller || !IsShell(r)) continue;
                gone.Remove(r.id);
                dustDone.TryGetValue(r.id, out float done);
                if (done >= dustLineRange) { dustDone[r.id] = done; continue; }
                float d0 = r.distance - Vector3.Distance(r.lastPosition, r.position);
                Vector3 dir = r.velocity.normalized;
                float speedK = Mathf.Clamp01(r.velocity.magnitude / 1600f);
                float kindK = r.Ammo.kind == ShellKind.APFSDS ? 1f : 0.7f;
                // at uneven intervals along the stretch it flew this frame, in patches: the ground is not the same everywhere
                // (loose dust here, grass or hard soil there) - a line of puffs at even steps reads as an effect, not as dust
                float step = Mathf.Max(dustLineStep, 0.5f);
                float seed = (r.id % 97) * 13.7f;
                float d = Mathf.Max(done, 8f);
                while (true)
                {
                    d += step * (0.35f + 1.3f * Random.value);
                    if (d > Mathf.Min(r.distance, dustLineRange)) break;
                    done = d;
                    float patch = Mathf.PerlinNoise(d * 0.045f + seed, seed * 0.37f);
                    if (patch < 0.42f) continue;                                    // a stretch with nothing loose to lift
                    float f = Mathf.InverseLerp(d0, r.distance, d);
                    Vector3 p = Vector3.Lerp(r.lastPosition, r.position, f);
                    if (!TankPhysics.Raycast(p, Vector3.down, dustLineHeight + 0.5f, ~0, ignore, out var hit)) continue;
                    float h = p.y - hit.point.y;
                    float strength = Mathf.Pow(Mathf.Clamp01(1f - h / dustLineHeight), 1.5f) * (1f - d / dustLineRange) * speedK * kindK
                                   * Mathf.SmoothStep(0f, 1f, (patch - 0.42f) / 0.3f) * (0.5f + Random.value);
                    // the shock reaches the ground a moment after the shell has passed over
                    mainGun.ShellDustAt(hit.point, dir, strength, h / 340f + 0.01f * Random.value);
                    if (strength > 0.02f) DustPuffs++;
                }
                if (r.distance >= dustLineRange) done = dustLineRange;
                dustDone[r.id] = done;
            }
            foreach (var id in gone) dustDone.Remove(id);
        }

        // ------------------------------------------------------------------ drawing

        public int CopyVisible(List<GunFlashFX.Particle> dst)
        {
            int n = 0;
            var rounds = TankBallistics.Rounds;
            for (int i = 0; i < rounds.Count; i++)
            {
                var r = rounds[i];
                if (!controller || r.Owner != controller || !IsShell(r)) continue;
                var a = r.Ammo;
                bool apfsds = a.kind == ShellKind.APFSDS;
                float speed = r.velocity.magnitude;
                if (speed < 1f) continue;
                Vector3 dir = r.velocity / speed;
                float flown = Vector3.Distance(r.position, r.start);
                var model = ModelOf(r);
                float bodyLen = model != null ? model.length : apfsds ? 0.92f : 0.78f;
                float exposure = shutter * Time.timeScale;   // the shutter is real time: in slow motion it sees less of the flight
                // the smear: as far as it flew while the shutter was open (not back past the muzzle); with a model it
                // trails behind the model's tail
                float len = Mathf.Min(speed * exposure, flown);
                float back = model != null ? bodyLen : 0f;
                if (len - back > 0.3f)
                {
                    dst.Add(new GunFlashFX.Particle
                    {
                        pos = r.position - dir * len, axis = dir, length = len - back, type = (float)GunFlashFX.PType.Shell,
                        width = apfsds ? 0.05f : 0.12f, intensity = apfsds ? smearOpacity.x : smearOpacity.y, seed = r.id * 0.618f, life = 1f,
                    });
                    n++;
                }
                // the tracer at the tail: a short glowing streak (a dot in slow motion), faint
                if (a.tracer && a.tracerBrightness > 0f)
                {
                    float burnout = Mathf.Max(a.tracerBurnout, 1f);
                    float burn = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2f, 15f, flown)) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(burnout * 0.88f, burnout, r.distance)));
                    if (burn > 0.002f)
                    {
                        float tl = Mathf.Clamp(speed * exposure, 0.06f, Mathf.Max(flown - bodyLen, 0.06f));
                        float ph = r.id * 0.6180339f, tt = Time.time;
                        float flick = 0.82f + 0.12f * Mathf.Sin(tt * 97f + ph * 40f) + 0.06f * Mathf.Sin(tt * 23f + ph * 13f);
                        var col = a.tracerColor;
                        dst.Add(new GunFlashFX.Particle
                        {
                            pos = r.position - dir * (bodyLen + tl), axis = dir, length = tl, type = (float)GunFlashFX.PType.Tracer,
                            width = 0.012f, intensity = tracerRadiance * a.tracerBrightness * burn * flick, seed = ph, life = 1f,
                            extra = new Vector4(col.r, col.g, col.b, 0f),
                        });
                        n++;
                    }
                }
                // the shock waves: cones off the nose and off the fins at the Mach angle (a little steeper: attached
                // oblique shocks), only while it is supersonic
                float mach = speed / 343f;
                if (shockWave > 0f && mach > 1.05f)
                {
                    float tanT = Mathf.Tan(Mathf.Asin(1f / mach) * 1.06f);
                    float k = shockWave * Mathf.Clamp01((mach - 1.05f) * 2f) * Mathf.Clamp01(flown / 3f);   // (not in the muzzle blast)
                    float sl = Mathf.Max(shockLength, 0.5f);
                    for (int c = 0; c < 2; c++)
                    {
                        dst.Add(new GunFlashFX.Particle
                        {
                            pos = r.position - dir * (c == 0 ? 0f : bodyLen), axis = -dir, length = sl, type = (float)GunFlashFX.PType.Shock,
                            width = tanT, intensity = k * (c == 0 ? 1f : 0.55f), seed = r.id * 0.618f + c, life = 1f,
                            extra = new Vector4(tanT, sl, shockContrast, 0f),
                        });
                        n++;
                    }
                }
                // the haze behind it: hot, shocked air for a fraction of a second
                if (hazeTrail > 0f)
                {
                    float hl = Mathf.Min(speed * hazeTime, flown);
                    if (hl > 1f)
                    {
                        dst.Add(new GunFlashFX.Particle
                        {
                            pos = r.position - dir * hl, axis = dir, length = hl, type = (float)GunFlashFX.PType.ShellHaze,
                            width = apfsds ? 0.35f : 0.5f, intensity = hazeTrail * (apfsds ? 1f : 0.8f), seed = r.id * 0.618f, life = 1f,
                        });
                        n++;
                    }
                }
            }
            return n;
        }

        /// <summary>Debug: shell models drawn so far (frames x rounds).</summary>
        public int FliersDrawn { get; private set; }

        /// <summary>Debug: sabot pieces from the model in the air or on the ground.</summary>
        public int ModelPetals { get { int k = 0; foreach (var p in petals) if (p.piece != null) k++; return k; } }

        /// <summary>Debug: ground-dust spots raised so far.</summary>
        public int DustPuffs { get; private set; }

        /// <summary>Debug: petals in the air / on the ground.</summary>
        public string Stats()
        {
            int air = 0, down = 0;
            foreach (var p in petals) if (p.down) down++; else air++;
            return $"petals: {air} flying, {down} on the ground; dust-line spots {DustPuffs}";
        }

        /// <summary>Debug: where the petals are.</summary>
        public IEnumerable<(Vector3 pos, bool down)> PetalPositions() { foreach (var p in petals) yield return (p.pos, p.down); }
    }
}
