// A piece thrown off a wreck (the turret blown off by TankWreck): where it comes down hard it throws up soil (ImpactFX).
using TankRig.FX;
using UnityEngine;

namespace TankRig
{
    [AddComponentMenu("")]
    public class WreckPiece : MonoBehaviour
    {
        [Tooltip("m/s: slower contacts make nothing")] public float minSpeed = 3f;
        [Tooltip("the share of its mass that digs in (the impact effect's size goes with its energy)")] public float massShare = 0.002f;
        int hits;
        float lastHit = -1f;
        public int Hits => hits;

        void OnCollisionEnter(Collision c)
        {
            if (hits >= 3 || Time.time - lastHit < 0.3f) return;
            Vector3 rv = c.relativeVelocity;
            if (rv.magnitude < minSpeed || c.contactCount == 0) return;
            var imp = ImpactFX.Ensure();
            if (imp.SurfaceOf(c.collider) == ImpactSurface.Metal) return;   // on the hull: no shell-on-armour flash
            hits++; lastHit = Time.time;
            var cp = c.GetContact(0);
            var rb = GetComponent<Rigidbody>();
            float angle = 90f - Vector3.Angle(-rv, cp.normal);
            imp.Hit(cp.point, cp.normal, -rv, Mathf.Clamp(angle, 5f, 90f), (rb ? rb.mass : 1000f) * massShare, 0f, c.collider);
        }
    }
}
