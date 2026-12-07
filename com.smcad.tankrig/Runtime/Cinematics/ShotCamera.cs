using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace TankRig.Cinematics
{
    /// <summary>
    /// A film camera for shots: lens in millimetres on a real sensor, f-stop and focus (HDRP physical depth of field), a
    /// shutter angle, an optional target to look at / keep in focus, and a little hand-held wobble. Every value is a plain
    /// field, so a Timeline Animation track keys it like Blender (record mode, then move the camera or change a value).
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Camera))]
    [DefaultExecutionOrder(20000)]
    [AddComponentMenu("SMC-AD/Tank Rigging/Cinematics/Shot Camera")]
    public class ShotCamera : MonoBehaviour
    {
        public enum Sensor
        {
            [InspectorName("Super 35（映画 24.9×18.7）")] Super35,
            [InspectorName("フルサイズ（36×24）")] FullFrame,
            [InspectorName("APS-C（23.5×15.6）")] APSC,
            [InspectorName("Super 16（12.5×7.4）")] Super16,
            [InspectorName("1/2.3 型（ハンディ・スマホ 6.2×4.6）")] Small,
        }

        [Header("レンズ")]
        public Sensor sensor = Sensor.Super35;
        [Tooltip("焦点距離（mm）")] [Range(8f, 1200f)] public float focalLength = 50f;
        [Tooltip("絞り（F 値）")] [Range(1f, 32f)] public float aperture = 4f;
        [Tooltip("ピントを合わせる対象（なければ下の距離）")] public Transform focusTarget;
        [Tooltip("ピント距離（m）")] [Min(0.1f)] public float focusDistance = 30f;
        [Tooltip("被写界深度（ボケ）を使う")] public bool depthOfField = true;
        [Tooltip("エディタ（プレイ前）でもボケを見る")] public bool depthOfFieldInEditor;

        [Header("向き")]
        [Tooltip("常にこれを向く（なければアニメーションした向きのまま）")] public Transform lookAt;
        [Tooltip("注視点のずらし（ワールド m）")] public Vector3 lookAtOffset = new Vector3(0f, 1.5f, 0f);
        [Tooltip("ロール（度）")] public float roll;

        [Header("シャッター・手持ち")]
        [Tooltip("シャッター開角度（度）。180° = 1/(2×fps) 秒。露出が物理カメラ（Physical Camera）のときに効く")] [Range(1f, 360f)] public float shutterAngle = 180f;
        [Tooltip("撮影のフレームレート（TankShot が設定する）")] public float frameRate = 24f;
        [Tooltip("手持ちの揺れの大きさ（度）。0 = 三脚")] [Range(0f, 3f)] public float handheld;
        [Tooltip("手持ちの揺れの速さ（Hz）")] [Range(0.05f, 4f)] public float handheldFrequency = 0.6f;
        [Tooltip("揺れの乱数の種")] public int handheldSeed = 1;

        Camera cam;
        HDAdditionalCameraData hd;
        Volume dofVolume;
        DepthOfField dof;
        Quaternion baseRotation, lastWritten;
        bool hasBase;

        public Camera Camera => cam ? cam : cam = GetComponent<Camera>();

        public static Vector2 SensorSize(Sensor s)
        {
            switch (s)
            {
                case Sensor.FullFrame: return new Vector2(36f, 24f);
                case Sensor.APSC: return new Vector2(23.5f, 15.6f);
                case Sensor.Super16: return new Vector2(12.52f, 7.41f);
                case Sensor.Small: return new Vector2(6.17f, 4.55f);
                default: return new Vector2(24.89f, 18.66f);
            }
        }

        void OnEnable()
        {
            cam = GetComponent<Camera>();
            hasBase = false;
        }

        void OnDisable()
        {
            if (dofVolume) dofVolume.enabled = false;
        }

        void OnDestroy()
        {
            if (dofVolume) DestroyVolume();
        }

        void DestroyVolume()
        {
            var p = dofVolume.sharedProfile;
            if (Application.isPlaying) { Destroy(dofVolume.gameObject); if (p) Destroy(p); }
            else { DestroyImmediate(dofVolume.gameObject); if (p) DestroyImmediate(p); }
            dofVolume = null;
        }

        void LateUpdate() => Apply();

        /// <summary>Writes the lens, focus and look-at to the camera (called every frame; call it after moving the camera by script).</summary>
        public void Apply()
        {
            var c = Camera;
            if (!c) return;
            c.usePhysicalProperties = true;
            c.sensorSize = SensorSize(sensor);
            c.gateFit = Camera.GateFitMode.Horizontal;
            c.focalLength = focalLength;
            c.aperture = aperture;
            float focus = focusTarget ? Mathf.Max(0.1f, Vector3.Dot(focusTarget.position - transform.position, transform.forward)) : focusDistance;
            c.focusDistance = focus;
            c.shutterSpeed = Mathf.Clamp(shutterAngle / 360f / Mathf.Max(1f, frameRate), 1e-5f, 1f);
            // a stray NaN / infinite pixel (a fluid's hot spot, say) would be smeared across the frame by the depth of field
            // and the temporal filters: HDRP blacks them out before the post-processing
            if (!hd) hd = GetComponent<HDAdditionalCameraData>();
            if (hd && !hd.stopNaNs) hd.stopNaNs = true;

            // rotation: whatever the animation (or the user) set, then look-at, roll and the hand-held wobble on top
            if (!hasBase || transform.rotation != lastWritten) baseRotation = transform.rotation;
            hasBase = true;
            Quaternion r = baseRotation;
            if (lookAt)
            {
                Vector3 d = lookAt.position + lookAtOffset - transform.position;
                if (d.sqrMagnitude > 1e-6f) r = Quaternion.LookRotation(d, Vector3.up);
            }
            if (Mathf.Abs(roll) > 1e-4f) r *= Quaternion.Euler(0f, 0f, roll);
            if (handheld > 0f)
            {
                float t = (Application.isPlaying ? Time.time : (float)UnityEditorTime()) * handheldFrequency;
                float s = handheldSeed * 17.31f;
                // two octaves of smooth noise per axis: slow drift plus a little faster tremble (a long lens magnifies it)
                float px = (Mathf.PerlinNoise(t, s) - 0.5f) + 0.35f * (Mathf.PerlinNoise(t * 3.1f, s + 5f) - 0.5f);
                float py = (Mathf.PerlinNoise(s + 11f, t) - 0.5f) + 0.35f * (Mathf.PerlinNoise(s + 3f, t * 2.7f) - 0.5f);
                float pz = Mathf.PerlinNoise(t * 0.7f, s + 23f) - 0.5f;
                r *= Quaternion.Euler(px * handheld * 2f, py * handheld * 2f, pz * handheld);
            }
            if (r != transform.rotation) transform.rotation = r;
            lastWritten = transform.rotation;

            UpdateDof(focus);
        }

        static double UnityEditorTime()
        {
#if UNITY_EDITOR
            return UnityEditor.EditorApplication.timeSinceStartup;
#else
            return Time.realtimeSinceStartup;
#endif
        }

        void UpdateDof(float focus)
        {
            bool want = depthOfField && (Application.isPlaying || depthOfFieldInEditor) && isActiveAndEnabled;
            if (!want)
            {
                if (dofVolume) dofVolume.enabled = false;
                return;
            }
            if (!dofVolume)
            {
                var go = new GameObject("__ShotCameraDOF") { hideFlags = HideFlags.HideAndDontSave };
                go.transform.SetParent(transform, false);
                dofVolume = go.AddComponent<Volume>();
                dofVolume.isGlobal = true;
                dofVolume.priority = 100f;
                var profile = ScriptableObject.CreateInstance<VolumeProfile>();
                profile.hideFlags = HideFlags.HideAndDontSave;
                dof = profile.Add<DepthOfField>(true);
                dof.focusMode.Override(DepthOfFieldMode.UsePhysicalCamera);
                dof.focusDistanceMode.Override(FocusDistanceMode.Camera);
                dof.quality.Override(2);   // high
                dofVolume.sharedProfile = profile;
            }
            dofVolume.enabled = true;
        }
    }
}
