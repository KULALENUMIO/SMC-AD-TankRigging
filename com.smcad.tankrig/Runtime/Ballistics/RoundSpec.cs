using System;
using UnityEngine;

namespace TankRig
{
    /// <summary>Round models that fill a <see cref="RoundSpec"/> (approximate public figures; everything stays editable).</summary>
    public enum RoundModel
    {
        [InspectorName("7.62×51 mm NATO（機関銃）")] Nato762x51,
        [InspectorName("7.62×54 mmR（機関銃、東側）")] Rus762x54R,
        [InspectorName("12.7×99 mm NATO（重機関銃）")] Nato127x99,
        [InspectorName("12.7×108 mm（重機関銃、東側）")] Rus127x108,
        [InspectorName("14.5×114 mm（重機関銃、東側）")] Rus145x114,
        [InspectorName("25×137 mm（機関砲）")] Cannon25x137,
        [InspectorName("30×173 mm（機関砲）")] Cannon30x173,
        [InspectorName("30×165 mm（機関砲、東側）")] Cannon30x165,
        [InspectorName("自分で設定")] Custom,
    }

    /// <summary>What the round does where it lands (picks the impact effect).</summary>
    public enum ProjectileKind
    {
        [InspectorName("普通弾")] Ball,
        [InspectorName("徹甲弾")] ArmorPiercing,
        [InspectorName("榴弾")] HighExplosive,
    }

    /// <summary>
    /// A machine-gun or autocannon round: its flight (muzzle velocity, drag), its tracer (how many, colour, where it
    /// burns) and how it ricochets. Start from a <see cref="RoundModel"/>, then change anything.
    /// </summary>
    [Serializable]
    public class RoundSpec
    {
        [Tooltip("元にした弾のモデル（値を変えると「自分で設定」の扱い。組み立てウィンドウで選ぶと下の値がまとめて入る）")] public RoundModel model = RoundModel.Nato762x51;
        [Tooltip("弾の種類（着弾のエフェクトが変わる）")] public ProjectileKind kind = ProjectileKind.Ball;
        [Tooltip("口径（mm）")] public float caliberMm = 7.62f;
        [Tooltip("砲口初速（m/s）。着弾までの時間がこれで決まる")] public float muzzleVelocity = 840f;
        [Tooltip("空気抵抗: 1 km 飛ぶごとに失う速さの割合（0.5 = 1 km で半分の速さ）")] [Range(0f, 0.95f)] public float velocityLossPerKm = 0.5f;
        [Tooltip("弾の重さ（g）。着弾の強さに使う")] public float massGrams = 9.5f;

        [Header("曳光弾")]
        [Tooltip("曳光弾の割合: 何発に 1 発（0 = なし、1 = 全弾）")] [Range(0, 10)] public int tracerEvery = 4;
        [Tooltip("曳光の色")] public Color tracerColor = new Color(1f, 0.32f, 0.12f);
        [Tooltip("曳光の明るさ（1 = 標準）")] [Range(0.1f, 10f)] public float tracerBrightness = 1f;
        [Tooltip("光り始める距離（m）。実物も砲口のすぐ先はまだ暗い")] public float tracerStart = 30f;
        [Tooltip("燃え尽きる距離（m）。弾はその先も飛ぶ")] public float tracerBurnout = 900f;

        [Header("跳弾")]
        [Tooltip("浅い角度で当たったときに跳ねる確率（0〜1。角度が浅いほど跳ねやすい）")] [Range(0f, 1f)] public float ricochetChance = 0.35f;
        [Tooltip("跳ねる最大の角度（度、面からの角度）")] [Range(0f, 45f)] public float ricochetAngle = 20f;

        public RoundSpec Clone() => (RoundSpec)MemberwiseClone();

        /// <summary>Drag constant per metre (the speed falls off as e^(-k s) over the distance s).</summary>
        public float DragK => DragFromLoss(velocityLossPerKm);
        public static float DragFromLoss(float lossPerKm) => -Mathf.Log(Mathf.Clamp(1f - lossPerKm, 0.05f, 1f)) / 1000f;

        /// <summary>True for the rounds that show a tracer (the n-th round of the belt, counting from 0).</summary>
        public bool IsTracer(int n) => tracerEvery == 1 || (tracerEvery > 1 && n % tracerEvery == 0);

        static readonly Color Red = new Color(1f, 0.32f, 0.12f), Green = new Color(0.35f, 1f, 0.3f);

        /// <summary>A round with the model's values (approximate public figures).</summary>
        public static RoundSpec Preset(RoundModel m)
        {
            var r = new RoundSpec { model = m };
            switch (m)
            {
                case RoundModel.Nato762x51: r.Set(7.62f, 840f, 0.5f, 9.5f, ProjectileKind.Ball, 4, Red, 900f); break;
                case RoundModel.Rus762x54R: r.Set(7.62f, 830f, 0.5f, 9.6f, ProjectileKind.Ball, 4, Green, 900f); break;
                case RoundModel.Nato127x99: r.Set(12.7f, 890f, 0.32f, 42f, ProjectileKind.Ball, 5, Red, 1500f); break;
                case RoundModel.Rus127x108: r.Set(12.7f, 840f, 0.32f, 48f, ProjectileKind.Ball, 5, Green, 1500f); break;
                case RoundModel.Rus145x114: r.Set(14.5f, 990f, 0.28f, 64f, ProjectileKind.ArmorPiercing, 5, Green, 2000f); break;
                case RoundModel.Cannon25x137: r.Set(25f, 1100f, 0.18f, 185f, ProjectileKind.HighExplosive, 1, Red, 2000f); break;
                case RoundModel.Cannon30x173: r.Set(30f, 1080f, 0.16f, 360f, ProjectileKind.HighExplosive, 1, Red, 2200f); break;
                case RoundModel.Cannon30x165: r.Set(30f, 960f, 0.18f, 390f, ProjectileKind.HighExplosive, 1, Green, 2000f); break;
            }
            return r;
        }

        void Set(float cal, float v0, float loss, float grams, ProjectileKind k, int every, Color c, float burnout)
        {
            caliberMm = cal; muzzleVelocity = v0; velocityLossPerKm = loss; massGrams = grams; kind = k;
            tracerEvery = every; tracerColor = c; tracerBurnout = burnout;
            tracerStart = cal >= 20f ? 15f : 30f;
            ricochetChance = cal >= 20f ? 0.2f : 0.35f;
        }

        /// <summary>The model nearest to a calibre (for machine guns set up before round models existed).</summary>
        public static RoundModel ModelFor(float caliberMm) =>
            caliberMm < 10f ? RoundModel.Nato762x51 : caliberMm < 14f ? RoundModel.Nato127x99 : caliberMm < 20f ? RoundModel.Rus145x114
            : caliberMm < 28f ? RoundModel.Cannon25x137 : RoundModel.Cannon30x173;
    }
}
