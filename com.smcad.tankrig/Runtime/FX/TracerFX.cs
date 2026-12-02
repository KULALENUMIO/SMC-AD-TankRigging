// Tracers: every tracer round in flight (TankBallistics) drawn as a camera's view of it - a glowing streak as long as the
// round flies while the shutter is open (speed x shutter time: about 14 m at 840 m/s and 1/60 s), white-hot in the
// core and the round's tracer colour round it, flickering a little as the composition burns. It lights up a little way
// out of the muzzle, burns out at its burn-out distance, and keeps glowing when it ricochets. The nearest few can
// light the ground (night). Drawn by the flash pass (PType.Tracer, full resolution, added light).
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace TankRig.FX
{
    [AddComponentMenu("")]
    public class TracerFX : MonoBehaviour, IFlashParticles
    {
        [Tooltip("シャッター時間（秒）: 光の筋の長さ = 弾の速さ × これ。1/60 で 840 m/s の弾は約 14 m")] public float shutter = 1f / 60f;
        [Tooltip("筋の長さの倍率（演出）")] [Range(0.25f, 3f)] public float streakScale = 1f;
        [Tooltip("光る芯の太さ（m）。遠くでも 1〜2 画素より細くはならない")] public float width = 0.035f;
        [Tooltip("曳光の明るさ（nit、曳光の明るさ 1 のとき）。約 1 万 cd の曳光剤を 14 m の筋に引き伸ばすと数万 nit")] public float radiance = 6e4f;
        [Tooltip("夜に地面を照らす点光源の数（近い順。0 = なし）")] [Range(0, 8)] public int lights = 4;
        [Tooltip("点光源の明るさ（ルーメン）")] public float lightLumen = 1500f;

        static TracerFX instance;
        Light sun;
        readonly List<Light> pool = new List<Light>();
        readonly List<(float d, Vector3 p, Color c)> near = new List<(float, Vector3, Color)>();

        /// <summary>The scene's tracer renderer (made on first use in play mode).</summary>
        public static TracerFX Ensure()
        {
            if (instance) return instance;
            var go = new GameObject("Tank Rig Tracers") { hideFlags = HideFlags.DontSave };
            instance = go.AddComponent<TracerFX>();
            return instance;
        }

        void OnEnable() { if (!sun) sun = FxScene.FindSun(); if (!GunFlashFX.Sources.Contains(this)) GunFlashFX.Sources.Add(this); }
        void OnDisable() { GunFlashFX.Sources.Remove(this); foreach (var l in pool) if (l) l.enabled = false; }
        void OnDestroy() { if (instance == this) instance = null; }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { instance = null; Application.quitting -= OnQuit; Application.quitting += OnQuit; }
        static void OnQuit() { if (instance) Destroy(instance.gameObject); instance = null; }

        public Vector3 SunDir => FxScene.DirOf(sun ? sun : FxScene.Sun);
        public Color SunLux => FxScene.LuxOf(sun ? sun : FxScene.Sun);
        public Color Ambient => new Color(0.55f, 0.65f, 0.85f) * 6000f;

        /// <summary>How brightly a tracer burns at a distance flown (0 before it lights, fading out at its burn-out).</summary>
        public static float Burn(RoundSpec r, float distance)
        {
            if (r == null) return 0f;
            float on = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(r.tracerStart * 0.4f, Mathf.Max(r.tracerStart, 1f), distance));
            float burnout = Mathf.Max(r.tracerBurnout, 1f);
            float off = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(burnout * 0.88f, burnout, distance));
            return on * off;
        }

        public int CopyVisible(List<GunFlashFX.Particle> dst)
        {
            int n = 0;
            var rounds = TankBallistics.Rounds;
            float t = Time.time;
            near.Clear();
            Vector3 cam = Camera.main ? Camera.main.transform.position : Vector3.zero;
            for (int i = 0; i < rounds.Count; i++)
            {
                var r = rounds[i];
                var spec = r.Spec;
                if (!r.tracer || spec == null || spec.tracerEvery <= 0) continue;
                var own = r.Owner;
                if (own && own.builtInEffects && !own.externalTracers) continue;   // that tank draws its own (built-in) tracers
                float burn = Burn(spec, r.distance);
                if (burn <= 0.002f) continue;
                float speed = r.velocity.magnitude;
                Vector3 dir = speed > 1e-3f ? r.velocity / speed : Vector3.forward;
                // the streak: back from where it is now, as far as it flew while the shutter was open (not past the muzzle
                // or the last bounce)
                float len = Mathf.Min(speed * shutter * streakScale, Mathf.Max(0f, r.distance - spec.tracerStart * 0.3f), Vector3.Distance(r.position, r.start) + 0.01f);
                if (len < 0.05f) continue;
                if (r.bounces > 0) len = Mathf.Min(len, speed * shutter * streakScale);
                // burning composition: a quick flicker and a slower wander, its own for each round
                float ph = r.id * 0.6180339f;
                float flick = 0.82f + 0.12f * Mathf.Sin(t * 97f + ph * 40f) + 0.06f * Mathf.Sin(t * 23f + ph * 13f);
                float I = radiance * Mathf.Max(0.05f, spec.tracerBrightness) * burn * flick * (r.bounces > 0 ? 0.75f : 1f);
                var col = spec.tracerColor;
                dst.Add(new GunFlashFX.Particle
                {
                    pos = r.position - dir * len, axis = dir, length = len, type = (float)GunFlashFX.PType.Tracer,
                    width = width * Mathf.Sqrt(Mathf.Max(spec.caliberMm, 5f) / 7.62f), intensity = I, seed = ph, life = 1f,
                    extra = new Vector4(col.r, col.g, col.b, 0f),
                });
                n++;
                if (lights > 0) near.Add(((r.position - cam).sqrMagnitude, r.position - dir * (len * 0.5f), col * (burn * flick * Mathf.Max(0.05f, spec.tracerBrightness))));
            }
            PlaceLights();
            return n;
        }

        /// <summary>A small point light on each of the nearest tracers (they light the ground at night).</summary>
        void PlaceLights()
        {
            int want = Mathf.Min(lights, near.Count);
            if (want > 1) near.Sort((a, b) => a.d.CompareTo(b.d));
            while (pool.Count < want)
            {
                var go = new GameObject("Tracer Light") { hideFlags = HideFlags.DontSave };
                go.transform.SetParent(transform, false);
                var l = go.AddComponent<Light>();
                go.AddComponent<HDAdditionalLightData>().volumetricDimmer = 0.2f;
                l.type = LightType.Point;
                l.lightUnit = UnityEngine.Rendering.LightUnit.Lumen;
                l.shadows = LightShadows.None;
                l.range = 18f;
                pool.Add(l);
            }
            for (int i = 0; i < pool.Count; i++)
            {
                var l = pool[i];
                if (i >= want) { if (l.enabled) l.enabled = false; continue; }
                var e = near[i];
                l.transform.position = e.p;
                float k = Mathf.Max(e.c.r, Mathf.Max(e.c.g, e.c.b));
                l.color = k > 1e-4f ? new Color(e.c.r / k, e.c.g / k, e.c.b / k) : Color.white;
                l.intensity = lightLumen * k;
                l.enabled = true;
            }
        }
    }
}
