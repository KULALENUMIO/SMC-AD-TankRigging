using System;
using System.Collections.Generic;
using TankRig.FX;
using UnityEngine;

namespace TankRig.Cinematics
{
    /// <summary>What a scripted main-gun round does to the tank it strikes (the marker's 命中の結果).</summary>
    public enum HitResult
    {
        [InspectorName("自動（ゲームの判定のまま）")] Auto,
        [InspectorName("跳弾（はじかれる）")] Ricochet,
        [InspectorName("止まる（装甲で止まる）")] Stopped,
        [InspectorName("貫通")] Penetrated,
    }

    /// <summary>How a tank is knocked out (<see cref="TankWreck.KillLevel"/>, with names a user reads).</summary>
    public enum KillChoice
    {
        [InspectorName("撃破しない")] None = 0,
        [InspectorName("1 止まるだけ（火なし）")] Disabled = 1,
        [InspectorName("2 小さく燃える")] SmallFire = 2,
        [InspectorName("3 大きく燃える")] LargeFire = 3,
        [InspectorName("4 砲塔が飛ぶ")] TurretToss = 4,
    }

    /// <summary>What a fire marker says its main-gun round does where it lands on a tank.</summary>
    [Serializable]
    public struct HitPlan
    {
        public HitResult result;
        public KillChoice kill;
        public float delay;
        public int seed;
        public bool Scripted => result != HitResult.Auto;
        public bool Kills => result == HitResult.Penetrated && kill != KillChoice.None;
    }

    /// <summary>
    /// The hand-made hits and kills of a shot. A fire marker's main-gun round carries a plan (<see cref="HitPlan"/>): the
    /// first tank it strikes gets the marker's outcome (ricochet / stopped / penetrated: the impact effects follow it, through
    /// <see cref="ImpactFX.OutcomeOf"/>) and, when it penetrates and a kill is set, that tank is knocked out
    /// (<see cref="TankWreck.Kill"/>) after the marker's delay. Rounds that land on anything but a tank keep the game's own
    /// outcome. Play mode and rendering only.
    /// </summary>
    public static class ScriptedHits
    {
        /// <summary>A scripted round struck a tank (target null: it landed nowhere near one and the plan lapsed).</summary>
        public static event Action<TankController, TankController, HitPlan, Vector3> Landed;
        /// <summary>A tank was knocked out by a marker (fire marker after its delay, or a kill marker).</summary>
        public static event Action<TankController, KillChoice> Knocked;

        class Pending { public TankController shooter; public HitPlan plan; public float firedAt; public string label; }
        struct Kill { public TankController target; public KillChoice level; public int seed; public float at; }

        static readonly List<Pending> pending = new List<Pending>();
        static readonly List<Kill> kills = new List<Kill>();
        static readonly HashSet<TankController> listening = new HashSet<TankController>();
        static Func<RoundImpact, ImpactOutcome> chained;
        static bool deciding;
        // the impact the plan was matched to (the tank's own event comes first, then the impact effects ask OutcomeOf)
        static TankController lastOwner;
        static Vector3 lastPoint;
        static float lastTime;
        static ImpactOutcome lastOutcome;
        static Runner runner;

        const float Lapse = 8f;   // s: a round still flying after this is not coming (out of range, or it missed)

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            pending.Clear(); kills.Clear(); listening.Clear();
            chained = null; deciding = false; lastOwner = null; runner = null;
        }

        /// <summary>
        /// Fires <paramref name="shooter"/>'s main gun during playback (recoil as <see cref="TankController.FireMainInPlayback"/>)
        /// with <paramref name="plan"/> for the round. label: how the console names it if the round never reaches a tank.
        /// </summary>
        public static void FireMain(TankController shooter, HitPlan plan, float recoil, string label = null)
        {
            if (!shooter) return;
            bool fired = false;
            TankController.GunShot shot = default;
            Action<TankController, TankController.GunShot> on = (t, s) => { if (s.secondary == null) { fired = true; shot = s; } };
            shooter.GunFired += on;
            try { shooter.FireMainInPlayback(recoil); }
            finally { shooter.GunFired -= on; }
            if (!fired || !plan.Scripted || !Application.isPlaying) return;

            Install();
            if (shooter.CurrentAmmo == null)
            {
                // no shell flies: the gun's line of sight is where it lands
                var target = shot.hit && shot.hitInfo.collider ? shot.hitInfo.collider.GetComponentInParent<TankController>() : null;
                if (target && target != shooter) Strike(shooter, target, plan, shot.hitInfo.point);
                else Missed(label);
                return;
            }
            pending.Add(new Pending { shooter = shooter, plan = plan, firedAt = Time.time, label = label });
            if (listening.Add(shooter)) shooter.RoundImpacted += OnRoundImpacted;
            EnsureRunner();
        }

        /// <summary>Knocks <paramref name="target"/> out now (a kill marker). seed 0: a different fire every time.</summary>
        public static void KillNow(TankController target, KillChoice level, int seed)
        {
            if (!target || level == KillChoice.None || !Application.isPlaying) return;
            var w = WreckOf(target);
            if (w.IsDead) return;
            w.Kill((TankWreck.KillLevel)(int)level, seed);
            Knocked?.Invoke(target, level);
        }

        /// <summary>The tank's wreck behaviour (added with its defaults when it has none).</summary>
        public static TankWreck WreckOf(TankController tank)
        {
            var w = tank.GetComponent<TankWreck>();
            if (!w) w = tank.GetComponentInChildren<TankWreck>();
            if (!w)
            {
                w = tank.gameObject.AddComponent<TankWreck>();
                w.tank = tank;
                Debug.Log($"[撮影] {tank.name} に TankWreck（撃破の演出）が無かったので既定の設定で付けました。燃え方を調整するならシーンで付けておいてください。", tank);
            }
            return w;
        }

        static void Install()
        {
            if (ImpactFX.OutcomeOf == (Func<RoundImpact, ImpactOutcome>)Decide) return;
            chained = ImpactFX.OutcomeOf;
            ImpactFX.OutcomeOf = Decide;
        }

        static ImpactOutcome Decide(RoundImpact imp)
        {
            if (lastOwner && imp.owner == lastOwner && imp.point == lastPoint && imp.time == lastTime) return lastOutcome;
            if (Match(imp, out var outcome)) return outcome;
            if (deciding || chained == null) return ImpactOutcome.Auto;
            deciding = true;
            try { return chained(imp); }
            finally { deciding = false; }
        }

        static void OnRoundImpacted(TankController owner, RoundImpact imp) => Match(imp, out _);

        // a planned round: its plan goes to the first tank it strikes
        static bool Match(RoundImpact imp, out ImpactOutcome outcome)
        {
            outcome = ImpactOutcome.Auto;
            if (imp.source != RoundSource.MainGun || !imp.owner || !imp.collider) return false;
            if (lastOwner && imp.owner == lastOwner && imp.point == lastPoint && imp.time == lastTime) { outcome = lastOutcome; return true; }
            var target = imp.collider.GetComponentInParent<TankController>();
            if (!target || target == imp.owner) return false;
            // the round's own plan: the one fired when this round left the gun (its flight time back from now)
            float fired = Time.time - imp.time;
            int i = -1;
            float best = 0.25f;
            for (int j = 0; j < pending.Count; j++)
            {
                if (pending[j].shooter != imp.owner) continue;
                float d = Mathf.Abs(pending[j].firedAt - fired);
                if (d < best) { best = d; i = j; }
            }
            if (i < 0) return false;
            var plan = pending[i].plan;
            pending.RemoveAt(i);
            outcome = plan.result == HitResult.Ricochet ? ImpactOutcome.Ricochet
                    : plan.result == HitResult.Stopped ? ImpactOutcome.Stopped : ImpactOutcome.Penetrated;
            lastOwner = imp.owner; lastPoint = imp.point; lastTime = imp.time; lastOutcome = outcome;
            Strike(imp.owner, target, plan, imp.point);
            return true;
        }

        static void Strike(TankController shooter, TankController target, HitPlan plan, Vector3 point)
        {
            Landed?.Invoke(shooter, target, plan, point);
            if (!plan.Kills) return;
            kills.Add(new Kill { target = target, level = plan.kill, seed = plan.seed, at = Time.time + Mathf.Max(0f, plan.delay) });
            EnsureRunner();
        }

        static void Missed(string label)
        {
            Debug.LogWarning($"[撮影] {label ?? "マーカー"} の主砲は戦車に当たりませんでした（命中の結果・撃破は起きません）。砲の向きか、撃つ時刻を確かめてください。");
            Landed?.Invoke(null, null, default, Vector3.zero);
        }

        static void EnsureRunner()
        {
            if (runner) return;
            var go = new GameObject("[撮影] 命中・撃破") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(go);
            runner = go.AddComponent<Runner>();
        }

        static void Tick()
        {
            float now = Time.time;
            for (int i = kills.Count - 1; i >= 0; i--)
                if (now >= kills[i].at)
                {
                    var k = kills[i];
                    kills.RemoveAt(i);
                    KillNow(k.target, k.level, k.seed);
                }
            for (int i = pending.Count - 1; i >= 0; i--)
                if (!pending[i].shooter || now - pending[i].firedAt > Lapse)
                {
                    var p = pending[i];
                    pending.RemoveAt(i);
                    Missed(p.label);
                }
        }

        /// <summary>Drops every plan and waiting kill (a render starts over).</summary>
        public static void Clear() { pending.Clear(); kills.Clear(); }

        class Runner : MonoBehaviour
        {
            void Update() => Tick();
        }
    }
}
