// An opening on the tank's skin that a wreck's fire comes out of (TankWreck): a cupola, a hatch, a blow-off panel, an
// engine grille. A round or square plate on the hull or the turret, placed in the builder window (④ ポイント).
using System;
using UnityEngine;

namespace TankRig
{
    [Serializable]
    public class TankOpening
    {
        public enum Kind { Cupola, Hatch, BlowOffPanel, EngineGrille }
        public enum Shape { Circle, Rectangle }
        public enum Part { Hull, Turret }

        public Kind kind;
        public Shape shape;
        [Tooltip("付いている部位（砲塔なら砲塔と一緒に回り、飛ぶ）")] public Part part;
        [Tooltip("部位のローカル座標（車体 = 戦車のルート、砲塔 = 砲塔）")] public Vector3 position;
        [Tooltip("部位のローカルの向き: 上 = 表面の外向き、前 = 四角形の長さの向き")] public Quaternion rotation = Quaternion.identity;
        [Tooltip("m: 円形は x = 直径、四角形は x = 幅（左右）、y = 長さ（前後）")] public Vector2 size = new Vector2(0.75f, 0.75f);
        [Tooltip("反対側（左右対称の位置）にも同じものがある")] public bool mirror;

        public static string Label(Kind k) => k switch
        {
            Kind.Cupola => "キューポラ",
            Kind.Hatch => "ハッチ",
            Kind.BlowOffPanel => "ブローオフパネル",
            _ => "エンジングリル",
        };

        public static TankOpening Default(Kind k) => k switch
        {
            Kind.Cupola => new TankOpening { kind = k, shape = Shape.Circle, size = new Vector2(0.75f, 0.75f) },
            Kind.Hatch => new TankOpening { kind = k, shape = Shape.Circle, size = new Vector2(0.6f, 0.6f) },
            Kind.BlowOffPanel => new TankOpening { kind = k, shape = Shape.Rectangle, size = new Vector2(1.0f, 0.75f), mirror = true },
            _ => new TankOpening { kind = k, shape = Shape.Rectangle, size = new Vector2(1.5f, 1.25f) },
        };

        public TankOpening Clone() => (TankOpening)MemberwiseClone();

        /// <summary>The same opening on the other side (x mirrored in its part's space).</summary>
        public TankOpening Mirrored()
        {
            var m = Clone();
            m.position = new Vector3(-position.x, position.y, position.z);
            // reflect the frame through the x = 0 plane: up and forward mirrored, then rebuilt
            Vector3 up = rotation * Vector3.up, fwd = rotation * Vector3.forward;
            up.x = -up.x; fwd.x = -fwd.x;
            m.rotation = Quaternion.LookRotation(fwd, up);
            m.mirror = false;
            return m;
        }

        /// <summary>The surface's outward normal, in its part's space.</summary>
        public Vector3 Normal => rotation * Vector3.up;
        /// <summary>Half the plate's extent along its own right (x) and forward (y), m.</summary>
        public Vector2 Half => shape == Shape.Circle ? new Vector2(size.x, size.x) * 0.5f : size * 0.5f;
        /// <summary>The radius of a circle of the same area (for things that only take a radius).</summary>
        public float Radius => shape == Shape.Circle ? size.x * 0.5f : Mathf.Sqrt(size.x * size.y / Mathf.PI);
    }
}
