// The scene's wind, shared by every effect of the plugin (smoke, fire, dust, exhaust, muzzle clouds, the live gas
// volumes). One mean wind (a TankRigWind in the scene, else a Unity WindZone, else a light default breeze) with gusts:
// the speed swells and drops and the direction wanders over seconds, gust fronts running downwind (so a column of
// smoke bends in waves, not all at once). Effects read it every frame; each responds by its own weight through its
// drag against the moving air (embers, sparks and smoke are carried, clods and wreckage hardly).
using UnityEngine;

namespace TankRig.FX
{
    /// <summary>The scene's wind for the plugin's effects (put one in the scene to set it; none: a WindZone or the default breeze).</summary>
    [AddComponentMenu("SMC-AD/Wind (FX)")]
    [DisallowMultipleComponent]
    public class TankRigWind : MonoBehaviour
    {
        [Tooltip("風が吹いていく方角（度、ワールドの +Z から時計回り）")] public float direction = 31f;
        [Tooltip("m/s: 高さ 10 m での平均の風速（そよ風 2、やや強い 6、強風 10）")] [Range(0f, 25f)] public float speed = 3f;
        [Tooltip("突風の強さ（平均の風速に対する割合）")] [Range(0f, 1f)] public float gust = 0.35f;
        [Tooltip("秒: 突風の周期の目安")] [Range(1f, 30f)] public float gustPeriod = 6f;
        [Tooltip("度: 風向きの揺れ")] [Range(0f, 45f)] public float wobble = 12f;
        [Tooltip("シーンに WindZone（Directional）があればその向き・強さを使う")] public bool useWindZone = false;

        void OnEnable() => FxWind.Invalidate();
        void OnDisable() => FxWind.Invalidate();
    }

    public static class FxWind
    {
        /// <summary>The breeze when the scene sets none (what the effects were tuned in).</summary>
        public static readonly Vector3 DefaultWind = new Vector3(1.5f, 0f, 2.5f);
        const float DefaultGust = 0.3f, DefaultPeriod = 6f, DefaultWobble = 10f;

        static TankRigWind cached; static WindZone zone; static int lastSearch = -1000;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { cached = null; zone = null; lastSearch = -1000; }
        internal static void Invalidate() { lastSearch = -1000; }

        static void Find()
        {
            if (Time.frameCount - lastSearch < 60 && lastSearch >= 0 && Time.frameCount >= lastSearch) return;
            lastSearch = Time.frameCount;
            cached = Object.FindFirstObjectByType<TankRigWind>();
            zone = null;
            if (!cached || cached.useWindZone)
                foreach (var z in Object.FindObjectsByType<WindZone>(FindObjectsSortMode.None))
                    if (z.mode == WindZoneMode.Directional && z.gameObject.activeInHierarchy) { zone = z; break; }
        }

        static void Settings(out Vector3 mean, out float gust, out float period, out float wobble)
        {
            Find();
            if (zone)
            {
                Vector3 d = Vector3.ProjectOnPlane(zone.transform.forward, Vector3.up);
                // (a WindZone's main is unitless for trees: about 1 = a fresh breeze, taken as 4 m/s)
                mean = (d.sqrMagnitude > 1e-4f ? d.normalized : Vector3.forward) * zone.windMain * 4f;
                gust = Mathf.Clamp01(Mathf.Max(zone.windTurbulence, zone.windPulseMagnitude) * 0.5f);
                period = zone.windPulseFrequency > 0.01f ? Mathf.Clamp(1f / zone.windPulseFrequency, 1f, 30f) : DefaultPeriod;
                wobble = cached ? cached.wobble : DefaultWobble;
                return;
            }
            if (cached && cached.isActiveAndEnabled)
            {
                float a = cached.direction * Mathf.Deg2Rad;
                mean = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * cached.speed;
                gust = cached.gust; period = cached.gustPeriod; wobble = cached.wobble;
                return;
            }
            mean = DefaultWind; gust = DefaultGust; period = DefaultPeriod; wobble = DefaultWobble;
        }

        /// <summary>The mean wind (m/s, world, horizontal; at 10 m).</summary>
        public static Vector3 Mean { get { Settings(out var m, out _, out _, out _); return m; } }

        /// <summary>The wind now at a world position (m/s): the mean with its gusts, fronts running downwind.</summary>
        public static Vector3 At(Vector3 pos) => At(pos, Time.time);

        public static Vector3 At(Vector3 pos, float t)
        {
            Settings(out var mean, out float gust, out float period, out float wobble);
            float sp = mean.magnitude;
            if (sp < 1e-3f) return Vector3.zero;
            Vector3 dir = mean / sp;
            // a gust front reaches a point downwind later; across the wind the gusts differ a little too
            float along = Vector3.Dot(pos, dir), across = Vector3.Dot(pos, new Vector3(dir.z, 0f, -dir.x));
            float ph = (t - along / Mathf.Max(sp, 0.5f)) / Mathf.Max(period, 0.5f);
            float n = Mathf.PerlinNoise(ph, across * 0.02f + 3.7f) * 0.7f + Mathf.PerlinNoise(ph * 2.7f + 5.1f, across * 0.05f) * 0.3f;   // 0..1
            float k = 1f + gust * (n * 2f - 1f) * 1.6f;
            float turn = (Mathf.PerlinNoise(ph * 0.45f + 11.3f, 0.5f) * 2f - 1f) * wobble * 1.4f;
            return Quaternion.AngleAxis(turn, Vector3.up) * dir * (sp * Mathf.Max(k, 0.15f));
        }

        /// <summary>How strong the wind is 'h' metres above the ground against at 10 m (the ground slows it: a power law, 1/7).</summary>
        public static float Height(float h) => Mathf.Pow(Mathf.Clamp(h, 0.5f, 60f) / 10f, 0.15f);

        /// <summary>A velocity relaxed toward the moving air at 'drag' (1/s): light things (high drag) are carried by the wind,
        /// heavy ones (low drag) hardly.</summary>
        public static Vector3 Drag(Vector3 vel, Vector3 air, float drag, float dt) => air + (vel - air) * Mathf.Exp(-drag * dt);
    }
}
