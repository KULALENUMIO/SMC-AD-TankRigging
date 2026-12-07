using UnityEngine;

namespace TankRig.Cinematics
{
    /// <summary>Added by <see cref="TankShot.Render"/>: poses the scene for the frame before any other script's Update.</summary>
    [DefaultExecutionOrder(-30000)]
    [AddComponentMenu("")]
    public class TankShotStepper : MonoBehaviour
    {
        public TankShot shot;
        void Update() { if (shot) shot.StepFrame(); }
    }
}
