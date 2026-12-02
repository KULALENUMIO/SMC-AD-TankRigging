using UnityEngine;

namespace TankRig.Sights
{
    /// <summary>Angle unit used by a reticle's scales and readouts.</summary>
    public enum AngleUnit
    {
        [InspectorName("NATO ミル（1 周 = 6400）")] NatoMil,
        [InspectorName("ソ連・ロシアの千分（1 周 = 6000）")] Thousandth,
        [InspectorName("ミリラジアン（1 周 ≒ 6283）")] Milliradian,
        [InspectorName("度（1 周 = 360）")] Degree,
    }

    /// <summary>How the sight's line of sight moves.</summary>
    /// <summary>What a main-gun round is (its flight and impact look).</summary>
    public enum ShellKind
    {
        [InspectorName("APFSDS（装弾筒付翼安定徹甲弾）")] APFSDS,
        [InspectorName("HEAT-FS（翼安定対戦車榴弾）")] HEATFS,
        [InspectorName("HE（榴弾）")] HE,
        [InspectorName("機銃（照準の距離尺用）")] MachineGun,
    }

    public enum LineOfSight
    {
        [InspectorName("独立安定化（照準線は車体の揺れに関係なく止まる。砲が追いかける）")] Stabilized,
        [InspectorName("砲と連動（照準線は砲の向きそのもの。砲が遅れると視界も遅れる）")] GunLinked,
    }

    public enum ReticleStyle
    {
        [InspectorName("西側（十字 + ミル目盛り）")] Western,
        [InspectorName("ソ連・ロシア（山形 + 距離尺 + 測距曲線）")] Soviet,
    }

    public enum LaserReturn
    {
        [InspectorName("最初の反射")] First,
        [InspectorName("最後の反射")] Last,
    }

    /// <summary>One step of an optical sight: magnification and the true field of view seen through it.</summary>
    [System.Serializable]
    public class ZoomStep
    {
        [Tooltip("倍率（表示用）")] public float magnification = 3f;
        [Tooltip("実視界（度）。接眼レンズの円の直径に見える範囲")] public float fieldOfView = 18f;

        public ZoomStep() { }
        public ZoomStep(float magnification, float fieldOfView) { this.magnification = magnification; this.fieldOfView = fieldOfView; }
    }

    /// <summary>
    /// A round the fire-control system knows. Used for the ammunition readout and the ballistic range scales.
    /// The plugin's shot is still a straight line, so the drop only changes what the reticle draws.
    /// </summary>
    [System.Serializable]
    public class AmmoType
    {
        [Tooltip("照準器に出す名前（例: APFSDS）")] public string name = "APFSDS";
        [Tooltip("距離尺などに出す短い記号（例: БР, S）")] public string code = "S";
        [Tooltip("砲口初速（m/s）")] public float muzzleVelocity = 1650f;
        [Tooltip("空気抵抗: 1 km 飛ぶごとに失う速さの割合（0.05 = 5 %）")] [Range(0f, 0.9f)] public float velocityLossPerKm = 0.05f;
        [Tooltip("距離尺の最大距離（m）。主砲の弾はここまで飛ぶ")] public float maxRange = 4000f;
        [Tooltip("弾の種類（主砲で撃つときの見た目と着弾）")] public ShellKind kind = ShellKind.APFSDS;
        [Tooltip("装弾筒（サボ）の枚数。砲口を出てすぐ外れて飛び散る（0 = なし）")] [Range(0, 6)] public int sabotPetals = 3;
        [Tooltip("弾の重さ（kg、装弾筒を除く飛ぶ部分）。着弾の大きさに使う。0 = 種類から（APFSDS 4.6、HEAT-FS 11.4、HE 15）")] public float massKg = 0f;
        [Tooltip("炸薬（kg）。爆発の大きさ。-1 = 種類から（HEAT-FS 1.0、HE 2.5、APFSDS 0）")] public float explosiveKg = -1f;
        [Tooltip("曳光: 弾の尾部の曳光剤が淡く光る（実物の APFSDS-T / HEAT-MP-T の T）")] public bool tracer = true;
        [Tooltip("曳光の色（HDR）")] [ColorUsage(false, true)] public Color tracerColor = new Color(1f, 0.45f, 0.16f);
        [Tooltip("曳光の明るさ（機関銃の曳光弾 = 1。主砲弾の曳光は小さく淡い）")] [Range(0f, 1f)] public float tracerBrightness = 0.12f;
        [Tooltip("曳光が燃え尽きる距離（m）")] public float tracerBurnout = 3000f;

        public AmmoType() { }
        public AmmoType(string name, string code, float v0, float lossPerKm, float maxRange)
        {
            this.name = name; this.code = code; muzzleVelocity = v0; velocityLossPerKm = lossPerKm; this.maxRange = maxRange;
            kind = name.StartsWith("APFSDS") ? ShellKind.APFSDS : name.StartsWith("HEAT") ? ShellKind.HEATFS : name.StartsWith("HE") ? ShellKind.HE : ShellKind.MachineGun;
            sabotPetals = kind == ShellKind.APFSDS ? 3 : 0;
            tracer = kind == ShellKind.APFSDS || kind == ShellKind.HEATFS;
        }

        public AmmoType Clone() => (AmmoType)MemberwiseClone();

        /// <summary>The flying part's mass (kg): the set value, else typical for the kind.</summary>
        public float MassKg => massKg > 0f ? massKg : kind switch { ShellKind.APFSDS => 4.6f, ShellKind.HEATFS => 11.4f, ShellKind.HE => 15f, _ => 0.01f };
        /// <summary>The explosive filling (kg): the set value, else typical for the kind.</summary>
        public float ExplosiveKg => explosiveKg >= 0f ? explosiveKg : kind switch { ShellKind.HEATFS => 1.0f, ShellKind.HE => 2.5f, _ => 0f };

        /// <summary>Drag constant per metre for the flight (TankBallistics).</summary>
        public float DragK => RoundSpec.DragFromLoss(velocityLossPerKm);

        /// <summary>The main gun's rounds: APFSDS and HEAT-FS (Western 120 mm, approximate public figures).</summary>
        public static AmmoType[] MainGunWestern() => new[]
        {
            new AmmoType("APFSDS", "S", 1650f, 0.05f, 4000f),
            new AmmoType("HEAT-FS", "H", 1140f, 0.12f, 3000f) { sabotPetals = 3 },   // M830A1 class: a sub-calibre body in a three-piece sabot
        };

        /// <summary>The main gun's rounds: APFSDS and HEAT-FS (Soviet / Russian 125 mm, approximate public figures).</summary>
        public static AmmoType[] MainGunSoviet() => new[]
        {
            new AmmoType("APFSDS", "БР", 1700f, 0.05f, 4000f),
            new AmmoType("HEAT-FS", "КУМ", 905f, 0.12f, 4000f),
        };

        /// <summary>Time of flight (s) to <paramref name="range"/> m, with the speed falling off exponentially.</summary>
        public float TimeOfFlight(float range)
        {
            float v0 = Mathf.Max(1f, muzzleVelocity);
            float k = -Mathf.Log(Mathf.Clamp(1f - velocityLossPerKm, 0.05f, 1f)) / 1000f;
            if (k < 1e-7f) return range / v0;
            return (Mathf.Exp(k * range) - 1f) / (k * v0);
        }

        /// <summary>Gun superelevation (radians) needed to hit at <paramref name="range"/> m on flat ground.</summary>
        public float Superelevation(float range)
        {
            if (range <= 1f) return 0f;
            float t = TimeOfFlight(range);
            return Mathf.Atan(0.5f * 9.81f * t * t / range);
        }

        /// <summary>The fire-control tables of a Western sight (range scales).</summary>
        public static AmmoType[] DefaultWestern() => new[]
        {
            new AmmoType("APFSDS", "S", 1650f, 0.05f, 4000f),
            new AmmoType("HEAT", "H", 1140f, 0.12f, 3000f),
            new AmmoType("HE", "HE", 900f, 0.15f, 4000f),
            new AmmoType("MG", "MG", 830f, 0.45f, 1500f),
        };

        public static AmmoType[] DefaultSoviet() => new[]
        {
            new AmmoType("APFSDS", "БР", 1700f, 0.05f, 4000f),
            new AmmoType("HEAT", "КУМ", 905f, 0.12f, 4000f),
            new AmmoType("HE-FRAG", "ОФ", 850f, 0.15f, 5000f),
            new AmmoType("PKT", "ПКТ", 825f, 0.45f, 1800f),
        };
    }

    /// <summary>Laser rangefinder settings.</summary>
    [System.Serializable]
    public class LaserRangefinder
    {
        [Tooltip("レーザー測距儀を使う")] public bool enabled = true;
        [Tooltip("測れる最短距離（m）")] public float minRange = 200f;
        [Tooltip("測れる最大距離（m）")] public float maxRange = 9990f;
        [Tooltip("表示の刻み（m）")] public float resolution = 10f;
        [Tooltip("反射が複数あるとき、どれを採るか（初期値は最後）")] public LaserReturn useReturn = LaserReturn.Last;
        [Tooltip("次に測れるまでの時間（秒）")] public float cycleTime = 1.3f;
        [Tooltip("表示の桁数")] [Range(3, 5)] public int digits = 4;
    }

    public static class SightMath
    {
        public static float PerCircle(AngleUnit u) => u switch
        {
            AngleUnit.NatoMil => 6400f,
            AngleUnit.Thousandth => 6000f,
            AngleUnit.Milliradian => 2000f * Mathf.PI,
            _ => 360f,
        };

        /// <summary>Radians per unit.</summary>
        public static float Rad(AngleUnit u) => 2f * Mathf.PI / PerCircle(u);

        public static string Short(AngleUnit u) => u switch
        {
            AngleUnit.NatoMil => "MIL",
            AngleUnit.Thousandth => "т.д.",
            AngleUnit.Milliradian => "MRAD",
            _ => "°",
        };

        /// <summary>Range text with a fixed number of digits ("----" when there is none).</summary>
        public static string RangeText(float range, int digits)
        {
            if (range <= 0f) return new string('-', digits);
            int max = (int)Mathf.Pow(10, digits) - 1;
            return Mathf.Min(max, Mathf.RoundToInt(range)).ToString(new string('0', digits));
        }
    }
}
