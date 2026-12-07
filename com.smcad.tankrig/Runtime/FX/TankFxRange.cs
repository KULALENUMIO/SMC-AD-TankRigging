// The effects test range: a rigged tank stands as the target and rounds come in from wherever you choose (an unseen gun:
// TankBallistics.Fire, the same as a real shot). Pick the round, where it strikes (hull / turret / the ground before it),
// the direction it comes from, the outcome (or the plugin's own armour rule), the wind, slow motion and the camera;
// fire the target's own main gun and machine gun; set it burning (TankWreck). An on-screen panel (IMGUI) and keys.
// Built by Tools > SMC-AD > 戦車（Tank Rigging） > エフェクト試験場を作る (or put this on any GameObject with a rigged
// tank in the scene).
using System.Collections;
using System.Collections.Generic;
using TankRig.Sights;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace TankRig.FX
{
    [AddComponentMenu("SMC-AD/Tank Rigging/エフェクト試験場（TankFxRange）")]
    public class TankFxRange : MonoBehaviour
    {
        public enum Shot { APFSDS, APFSDS_DU, HEATFS, HE, Cannon30, Cannon25, HMG127, MG762 }
        public enum Aim { Hull, Turret, HullFront, HullRear, Ground }

        [Tooltip("標的の戦車（空 = シーンの最初の TankController）")] public TankController target;
        [Tooltip("見るカメラ（空 = Camera.main）。戦車のカメラは止める")] public Camera view;
        [Header("射撃")]
        public Shot shot = Shot.APFSDS;
        public Aim aim = Aim.Hull;
        [Tooltip("戦車のほかに撃てる物（コンクリートの壁、鋼板など。名前で材質が決まる: concrete / rock / steel ...）")] public Transform[] props;
        [Tooltip("-1 = 戦車（aim）、0 以上 = props のその物を撃つ")] public int prop = -1;
        [Tooltip("度: 弾の来る方角（0 = 正面から、90 = 右側面、180 = 背面、-90 = 左側面）")] [Range(-180f, 180f)] public float bearing = -90f;
        [Tooltip("度: 弾の来る高さの角度（上から撃ち下ろす）")] [Range(0f, 60f)] public float elevation = 2f;
        [Tooltip("m: 撃つ位置までの距離（弾の飛ぶ時間に効く）")] [Range(20f, 2000f)] public float distance = 300f;
        [Tooltip("当たる所のばらつき（m）")] [Range(0f, 2f)] public float scatter = 0.15f;
        [Tooltip("Auto = プラグインの装甲の決まり（正面は貫通しない、背面は必ず貫通）")] public ImpactOutcome outcome = ImpactOutcome.Auto;
        [Tooltip("秒: 0 より大きいと、この間隔で撃ち続ける")] [Range(0f, 10f)] public float autoFire = 0f;
        [Header("環境")]
        [Tooltip("m/s: 風速（0 = 無風）")] [Range(0f, 15f)] public float windSpeed = 3f;
        [Tooltip("度: 風が吹いていく方角（+Z から時計回り）")] [Range(0f, 360f)] public float windDirection = 90f;
        [Tooltip("時間の速さ（スローモーション）")] [Range(0.02f, 1f)] public float timeScale = 1f;
        [Tooltip("パネルを出す（F1）")] public bool showPanel = true;

        readonly string[] shotNames = { "APFSDS", "APFSDS 劣化ウラン", "HEAT-FS", "HE 榴弾", "30 mm ×6", "25 mm ×6", "12.7 mm ×10", "7.62 mm ×20" };
        readonly string[] aimNames = { "車体", "砲塔", "車体の前", "車体の後ろ", "手前の地面" };
        readonly string[] outNames = { "自動（装甲の決まり）", "跳弾", "非貫通", "貫通" };
        readonly string[] camNames = { "横 22 m", "近く 8 m", "ドローン", "射手", "自由" };

        /// <summary>0 side 22 m, 1 close to the last hit, 2 drone, 3 over the shooter's shoulder, 4 free.</summary>
        public int CameraMode { get => camMode; set { camMode = Mathf.Clamp(value, 0, 4); ApplyCamera(true); } }

        ImpactFX fx;
        TankRigWind wind;
        Vector3 lastHit;
        bool hasHit;
        float nextAuto;
        int camMode = 0;
        // free / orbit camera
        Vector3 focus; float yaw = -60f, pitch = 12f, dist = 22f;
        Vector2 panelScroll;
        Rect panelRect = new Rect(10, 10, 330, 10);
        readonly List<string> log = new List<string>();

        void Start()
        {
            if (!target) target = FindFirstObjectByType<TankController>();
            if (!view) view = Camera.main;
            if (target)
            {
                target.useExternalInput = true;   // (the keys belong to the range)
                foreach (var c in target.GetComponentsInChildren<Camera>(true)) if (c != view) c.enabled = false;
                // the sights read the keyboard themselves (Shift / V into a sight, R lases, 1-4 ammo) and would take the
                // range's camera over and lock the cursor; the third-person camera too: off while the range runs
                foreach (var sr in FindObjectsByType<Sights.TankSightRig>(FindObjectsSortMode.None)) if (!sr.tank || sr.tank == target) sr.enabled = false;
                foreach (var tc in FindObjectsByType<TankCamera>(FindObjectsSortMode.None)) tc.enabled = false;
                focus = Centre();
            }
            if (view) { view.enabled = true; foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) if (c != view && c.targetTexture == null) c.enabled = false; }
            wind = FindFirstObjectByType<TankRigWind>();
            if (!wind) wind = new GameObject("Range Wind").AddComponent<TankRigWind>();
            fx = ImpactFX.Ensure();
            ImpactFX.OutcomeOf = Decide;
            TankBallistics.Impact += OnImpact;
            ApplyCamera(true);
        }

        void OnDestroy()
        {
            TankBallistics.Impact -= OnImpact;
            if (ImpactFX.OutcomeOf == (System.Func<RoundImpact, ImpactOutcome>)Decide) ImpactFX.OutcomeOf = null;
            Time.timeScale = 1f;
        }

        ImpactOutcome Decide(RoundImpact imp) => imp.owner == null && imp.collider && target && imp.collider.GetComponentInParent<TankController>() == target ? outcome : ImpactOutcome.Auto;

        void OnImpact(RoundImpact imp)
        {
            if (imp.owner != null) return;
            lastHit = imp.point; hasHit = true;
            string what = imp.collider ? imp.collider.name : "-";
            Line($"{Name(imp)} → {what}  {imp.angle:0}°{(imp.ricochet ? " 跳ねた" : "")}");
        }

        string Name(RoundImpact imp) => imp.ammo != null ? imp.ammo.name : imp.round != null ? imp.round.model.ToString() : "?";

        void Line(string s) { log.Insert(0, s); if (log.Count > 6) log.RemoveAt(log.Count - 1); }

        // ------------------------------------------------------------------ firing

        Bounds TankBounds()
        {
            var b = new Bounds(target.transform.position, Vector3.zero); bool any = false;
            foreach (var col in target.GetComponentsInChildren<Collider>())
            {
                if (col.isTrigger) continue;
                if (!any) b = col.bounds; else b.Encapsulate(col.bounds);
                any = true;
            }
            return b;
        }

        Vector3 Centre() => target ? TankBounds().center : transform.position;

        Vector3 Fwd => target ? Vector3.ProjectOnPlane(target.transform.forward, Vector3.up).normalized : Vector3.forward;

        /// <summary>Where the rounds come from (unit, toward the target): from 'bearing' round the tank, 'elevation' above.</summary>
        Vector3 IncomingDir()
        {
            Vector3 from = Quaternion.AngleAxis(bearing, Vector3.up) * Fwd;   // the side it comes from
            from = Quaternion.AngleAxis(-elevation, Vector3.Cross(Vector3.up, from)) * from;
            return -from.normalized;
        }

        Vector3 AimPoint()
        {
            if (props != null && prop >= 0 && prop < props.Length && props[prop])
            {
                var col = props[prop].GetComponentInChildren<Collider>();
                return col ? col.bounds.center : props[prop].position;
            }
            if (!target) return transform.position;
            var b = TankBounds();
            Vector3 p0 = target.transform.position, f = Fwd;
            float y = b.min.y;
            switch (aim)
            {
                case Aim.Turret: return new Vector3(p0.x, y + 0.8f * b.size.y, p0.z) + f * 0.3f;
                case Aim.HullFront: return new Vector3(p0.x, y + 0.4f * b.size.y, p0.z) + f * 2.0f;
                case Aim.HullRear: return new Vector3(p0.x, y + 0.4f * b.size.y, p0.z) - f * 2.6f;
                case Aim.Ground:
                {
                    Vector3 toShooter = -IncomingDir(); toShooter.y = 0f; toShooter.Normalize();
                    Vector3 g = p0 + toShooter * 9f;
                    if (Physics.Raycast(g + Vector3.up * 50f, Vector3.down, out var gh, 100f, ~0, QueryTriggerInteraction.Ignore)) g = gh.point;
                    return g;
                }
                default: return new Vector3(p0.x, y + 0.4f * b.size.y, p0.z) - f * 0.8f;
            }
        }

        public void Fire()
        {
            if (!target) return;
            StartCoroutine(Burst());
        }

        IEnumerator Burst()
        {
            var western = AmmoType.MainGunWestern();
            AmmoType ammo = null; RoundSpec round = null; int n = 1; float gap = 0f;
            switch (shot)
            {
                case Shot.APFSDS: ammo = western[0]; break;
                case Shot.APFSDS_DU: ammo = western[0]; break;
                case Shot.HEATFS: ammo = western[1]; break;
                case Shot.HE: ammo = new AmmoType("HE", "HE", 900f, 0.15f, 4000f) { kind = ShellKind.HE }; break;
                case Shot.Cannon30: round = RoundSpec.Preset(RoundModel.Cannon30x173); n = 6; gap = 60f / 200f; break;
                case Shot.Cannon25: round = RoundSpec.Preset(RoundModel.Cannon25x137); n = 6; gap = 60f / 200f; break;
                case Shot.HMG127: round = RoundSpec.Preset(RoundModel.Nato127x99); n = 10; gap = 60f / 550f; break;
                case Shot.MG762: round = RoundSpec.Preset(RoundModel.Nato762x51); n = 20; gap = 60f / 800f; break;
            }
            float burning0 = fx ? fx.burningFragments : 1f;
            if (shot == Shot.APFSDS_DU && fx) fx.burningFragments = Mathf.Max(burning0, 2.5f);
            Vector3 dir = IncomingDir(), aimAt = AimPoint();
            Vector3 up = Vector3.Cross(dir, Vector3.Cross(Vector3.up, dir)).normalized, across = Vector3.Cross(Vector3.up, dir).normalized;
            float v0 = ammo != null ? ammo.muzzleVelocity : round.muzzleVelocity;
            for (int i = 0; i < n; i++)
            {
                Vector3 jit = (across * (Random.value - 0.5f) + up * (Random.value - 0.5f)) * 2f * (scatter + (n > 1 ? 0.35f : 0f));
                Vector3 p = aimAt + jit;
                // no drag; launched along the line from a point raised by the drop over the flight (it falls onto the aim)
                float t = distance / v0;
                TankBallistics.Fire(new RoundLaunch
                {
                    position = p - dir * distance + Vector3.up * (0.5f * -Physics.gravity.y * t * t), direction = dir, speed = v0, maxDistance = distance + 200f,
                    dragK = 0f, source = ammo != null ? RoundSource.MainGun : RoundSource.MachineGun,
                    round = round, ammo = ammo, mask = ~0, tracer = ammo == null && i % 4 == 0,
                });
                if (gap > 0f) yield return new WaitForSeconds(gap);
            }
            if (shot == Shot.APFSDS_DU && fx)
            {
                yield return new WaitForSeconds(distance / v0 + 0.2f);
                fx.burningFragments = burning0;
            }
        }

        // ------------------------------------------------------------------ per frame

        void Update()
        {
            var k = Keyboard.current;
            Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
            if (k != null)
            {
                if (k.spaceKey.wasPressedThisFrame || k.enterKey.wasPressedThisFrame) Fire();
                for (int i = 0; i < 8; i++) if (k[(Key)((int)Key.Digit1 + i)].wasPressedThisFrame) shot = (Shot)i;
                if (k.cKey.wasPressedThisFrame) ClearFx();
                if (k.f1Key.wasPressedThisFrame) showPanel = !showPanel;
                if (k.tabKey.wasPressedThisFrame) { camMode = (camMode + 1) % camNames.Length; ApplyCamera(true); }
                if (k.pKey.wasPressedThisFrame) timeScale = timeScale < 0.99f ? 1f : 0.25f;
                if (k.mKey.wasPressedThisFrame && target) target.FireMain();
                if (k.leftArrowKey.wasPressedThisFrame) bearing = Mathf.Repeat(bearing - 15f + 180f, 360f) - 180f;
                if (k.rightArrowKey.wasPressedThisFrame) bearing = Mathf.Repeat(bearing + 15f + 180f, 360f) - 180f;
                if (k.rKey.wasPressedThisFrame) Reload();
            }
            if (autoFire > 0f && Time.time >= nextAuto) { nextAuto = Time.time + autoFire; Fire(); }
            Time.timeScale = timeScale;
            Time.fixedDeltaTime = 0.02f * Mathf.Max(timeScale, 0.05f);
            if (wind)
            {
                wind.speed = windSpeed; wind.direction = windDirection;
                wind.gust = windSpeed > 0.01f ? 0.35f : 0f; wind.wobble = windSpeed > 0.01f ? 12f : 0f;
            }
            ApplyCamera(false);
        }

        // (the scene must be in the build list in a player; in the editor it is loaded by its path)
        void Reload()
        {
            var s = SceneManager.GetActiveScene();
#if UNITY_EDITOR
            UnityEditor.SceneManagement.EditorSceneManager.LoadSceneInPlayMode(s.path, new LoadSceneParameters(LoadSceneMode.Single));
#else
            SceneManager.LoadScene(s.buildIndex);
#endif
        }

        void ClearFx()
        {
            if (fx) fx.Clear();
            Line("エフェクトを消した");
        }

        // ------------------------------------------------------------------ camera

        void ApplyCamera(bool snap)
        {
            if (!view || !target) return;
            Vector3 c = Centre(), f = Fwd, side = Vector3.Cross(Vector3.up, f);
            Vector3 hp = hasHit ? lastHit : AimPoint();
            var m = Mouse.current;
            bool overPanel = showPanel && panelRect.Contains(new Vector2(m != null ? m.position.ReadValue().x : 0f, Screen.height - (m != null ? m.position.ReadValue().y : 0f)));
            switch (camMode)
            {
                case 0:   // from the side the shots come from, 22 m
                {
                    Vector3 s = -IncomingDir(); s.y = 0f; s = s.sqrMagnitude > 1e-4f ? s.normalized : -side;
                    Vector3 sAcross = Vector3.Cross(Vector3.up, s);
                    Place(c + s * 22f + sAcross * 4f + Vector3.up * 1.2f, c + Vector3.up * 1.5f, snap);
                    break;
                }
                case 1:   // close to the last hit
                {
                    Vector3 s = -IncomingDir(); s.y = 0f; s = s.sqrMagnitude > 1e-4f ? s.normalized : -side;
                    Vector3 sAcross = Vector3.Cross(Vector3.up, s);
                    Place(hp + s * 7f + sAcross * 4.5f + Vector3.up * 0.6f, hp + Vector3.up * 0.6f, snap);
                    break;
                }
                case 2: Place(c - side * 60f - f * 30f + Vector3.up * 60f, c, snap); break;
                case 3:   // over the shooter's shoulder (at most 120 m back: the hit still shows)
                {
                    Vector3 d = IncomingDir();
                    Place(AimPoint() - d * Mathf.Min(distance, 120f) + Vector3.up * 2f, AimPoint(), snap);
                    break;
                }
                default:  // free: right mouse turns, wheel zooms, middle mouse moves the focus
                {
                    if (m != null && !overPanel)
                    {
                        Vector2 dl = m.delta.ReadValue();
                        if (m.rightButton.isPressed) { yaw += dl.x * 0.25f; pitch = Mathf.Clamp(pitch - dl.y * 0.25f, -5f, 85f); }
                        if (m.middleButton.isPressed) focus += (-view.transform.right * dl.x - view.transform.up * dl.y) * dist * 0.002f;
                        float sc = m.scroll.ReadValue().y;
                        if (Mathf.Abs(sc) > 0.01f) dist = Mathf.Clamp(dist * Mathf.Pow(0.9f, Mathf.Sign(sc)), 2f, 400f);
                    }
                    if (snap) focus = c;
                    var rot = Quaternion.Euler(pitch, yaw, 0f);
                    view.transform.position = focus - rot * Vector3.forward * dist;
                    view.transform.rotation = rot;
                    break;
                }
            }
        }

        void Place(Vector3 pos, Vector3 look, bool snap)
        {
            view.transform.position = pos;
            view.transform.rotation = Quaternion.LookRotation(look - pos, Vector3.up);
            var e = view.transform.eulerAngles; yaw = e.y; pitch = e.x > 180f ? e.x - 360f : e.x; dist = (look - pos).magnitude; focus = look;
        }

        // ------------------------------------------------------------------ panel

        void OnGUI()
        {
            if (!showPanel) { GUI.Label(new Rect(10, 10, 300, 22), "F1: パネル"); return; }
            panelRect = GUILayout.Window(73421, panelRect, Panel, "エフェクト試験場");
        }

        void Panel(int id)
        {
            panelScroll = GUILayout.BeginScrollView(panelScroll, GUILayout.Width(320), GUILayout.Height(Mathf.Min(Screen.height - 50, 900)));
            GUILayout.Label("弾（1〜8）");
            shot = (Shot)GUILayout.SelectionGrid((int)shot, shotNames, 2);
            GUILayout.Label("当てる所");
            int a = GUILayout.SelectionGrid(prop >= 0 ? -1 : (int)aim, aimNames, 3);
            if (a >= 0 && (a != (int)aim || prop >= 0)) { aim = (Aim)a; prop = -1; }
            if (props != null && props.Length > 0)
            {
                var names = new string[props.Length];
                for (int i = 0; i < props.Length; i++) names[i] = props[i] ? props[i].name : "-";
                int pr = GUILayout.SelectionGrid(prop, names, 3);
                if (pr != prop && pr >= 0) prop = pr;
            }
            GUILayout.Label("結果");
            outcome = (ImpactOutcome)GUILayout.SelectionGrid((int)outcome, outNames, 2);
            bearing = Slider($"来る方角 {bearing:0}°（0 正面 / ±90 側面 / 180 背面、←→）", bearing, -180f, 180f);
            elevation = Slider($"撃ち下ろし {elevation:0}°", elevation, 0f, 60f);
            distance = Slider($"距離 {distance:0} m", distance, 20f, 2000f);
            scatter = Slider($"ばらつき {scatter:0.00} m", scatter, 0f, 2f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("撃つ（Space）", GUILayout.Height(32))) Fire();
            if (GUILayout.Button("消す（C）", GUILayout.Height(32))) ClearFx();
            GUILayout.EndHorizontal();
            autoFire = Slider(autoFire > 0f ? $"連続射撃 {autoFire:0.0} 秒ごと" : "連続射撃 なし", autoFire, 0f, 10f);

            GUILayout.Space(6);
            GUILayout.Label("標的の戦車");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("主砲を撃つ（M）") && target) target.FireMain();
            if (GUILayout.Button("機関銃") && target) StartCoroutine(MachineGun());
            GUILayout.EndHorizontal();
            var wreck = target ? target.GetComponentInChildren<TankWreck>() : null;
            if (wreck)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("行動不能")) wreck.Kill(TankWreck.KillLevel.Disabled);
                if (GUILayout.Button("小火災")) wreck.Kill(TankWreck.KillLevel.SmallFire);
                if (GUILayout.Button("大火災")) wreck.Kill(TankWreck.KillLevel.LargeFire);
                if (GUILayout.Button("砲塔")) wreck.Kill(TankWreck.KillLevel.TurretToss);
                GUILayout.EndHorizontal();
            }
            if (GUILayout.Button("最初に戻す（R: シーンを読み直す）")) Reload();

            GUILayout.Space(6);
            GUILayout.Label("環境");
            windSpeed = Slider(windSpeed > 0.01f ? $"風 {windSpeed:0.0} m/s" : "風 なし", windSpeed, 0f, 15f);
            windDirection = Slider($"風の行く方角 {windDirection:0}°", windDirection, 0f, 360f);
            GUILayout.Label($"時間の速さ ×{timeScale:0.00}（P: 1 / 0.25）");
            GUILayout.BeginHorizontal();
            foreach (var ts in new[] { 1f, 0.5f, 0.25f, 0.1f }) if (GUILayout.Button("×" + ts)) timeScale = ts;
            GUILayout.EndHorizontal();
            timeScale = GUILayout.HorizontalSlider(timeScale, 0.02f, 1f);

            if (fx)
            {
                GUILayout.Space(6);
                GUILayout.Label("着弾エフェクト（ImpactFX）");
                fx.cinematic = Slider($"映画寄りの誇張 {fx.cinematic:0.00}", fx.cinematic, 0f, 1f);
                fx.sparkAmount = Slider($"火花 {fx.sparkAmount:0.00}", fx.sparkAmount, 0f, 3f);
                fx.burningFragments = Slider($"燃える破片 {fx.burningFragments:0.00}", fx.burningFragments, 0f, 4f);
                fx.vehicleDustAmount = Slider($"車体の埃 {fx.vehicleDustAmount:0.00}", fx.vehicleDustAmount, 0f, 2f);
                fx.dustAmount = Slider($"土煙・煙 {fx.dustAmount:0.00}", fx.dustAmount, 0f, 2f);
                fx.debrisAmount = Slider($"土塊・石 {fx.debrisAmount:0.00}", fx.debrisAmount, 0f, 2f);
                fx.explosionScale = Slider($"爆発の大きさ {fx.explosionScale:0.00}", fx.explosionScale, 0.25f, 2f);
            }

            GUILayout.Space(6);
            GUILayout.Label("カメラ（Tab。自由: 右ドラッグで回す、ホイールで寄る、中ドラッグで動かす）");
            int cm = GUILayout.SelectionGrid(camMode, camNames, 5);
            if (cm != camMode) { camMode = cm; ApplyCamera(true); }

            GUILayout.Space(6);
            if (fx) GUILayout.Label($"最後の結果: {fx.LastOutcome}");
            foreach (var s in log) GUILayout.Label(s);
            GUILayout.EndScrollView();
            GUI.DragWindow(new Rect(0, 0, 10000, 20));
        }

        IEnumerator MachineGun()
        {
            for (int i = 0; i < 25 && target; i++) { target.FireMachineGun(); yield return new WaitForSeconds(0.075f); }
        }

        static float Slider(string label, float v, float lo, float hi)
        {
            GUILayout.Label(label);
            return GUILayout.HorizontalSlider(v, lo, hi);
        }
    }
}
