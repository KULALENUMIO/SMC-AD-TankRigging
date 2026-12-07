using UnityEngine;

namespace TankRig
{
    /// <summary>
    /// One recorded moment of a tank (TankRig.Cinematics records them into a take and plays them back): where the hull is,
    /// where the turret and gun point, the suspension and the belts, and what the driver was doing (for the engine smoke,
    /// the machine guns and the lights).
    /// </summary>
    public class TankPose
    {
        public Vector3 position;
        public Quaternion rotation = Quaternion.identity;
        public Quaternion turret = Quaternion.identity, gun = Quaternion.identity;
        public Vector3 aimPoint;
        public float speed, throttle, steer;
        public bool machineGun, mainHold, secondary, lights;
        public float[] leftArms = new float[0], rightArms = new float[0];
        public float leftOffset, leftDistance, rightOffset, rightDistance;

        public void Resize(int left, int right)
        {
            if (leftArms.Length != left) leftArms = new float[left];
            if (rightArms.Length != right) rightArms = new float[right];
        }
    }

    public partial class TankController
    {
        bool playbackActive, playbackLive;

        /// <summary>True while a take player drives this tank (the controller itself is then switched off).</summary>
        public bool IsPlayingBack => playbackActive;

        /// <summary>Reads the tank as it is drawn now into <paramref name="pose"/> (for recording; call it in LateUpdate).</summary>
        public void CapturePose(TankPose pose)
        {
            pose.Resize(leftTrack ? leftTrack.ArmCount : 0, rightTrack ? rightTrack.ArmCount : 0);
            pose.position = transform.position;
            pose.rotation = transform.rotation;
            pose.turret = turret ? turret.localRotation : Quaternion.identity;
            pose.gun = gun ? gun.localRotation : Quaternion.identity;
            pose.aimPoint = AimPoint;
            pose.speed = Speed;
            pose.throttle = lastInput.throttle;
            pose.steer = lastInput.steer;
            pose.machineGun = lastInput.fireMachineGun;
            pose.mainHold = lastInput.holdMain;
            pose.secondary = lastInput.fireSecondary;
            pose.lights = lightsOn;
            if (leftTrack) { leftTrack.GetArmAngles(pose.leftArms); pose.leftOffset = leftTrack.BeltTravel; pose.leftDistance = leftTrack.BeltDistance; }
            if (rightTrack) { rightTrack.GetArmAngles(pose.rightArms); pose.rightOffset = rightTrack.BeltTravel; pose.rightDistance = rightTrack.BeltDistance; }
        }

        /// <summary>
        /// Shows a recorded pose. <paramref name="live"/> (play mode): the controller and its physics are switched off, the
        /// tank's effects (engine smoke, dust, machine guns, lights, the barrel's counter-recoil) keep running from the pose.
        /// Edit mode (Timeline scrubbing): only the transforms and the tracks are posed.
        /// </summary>
        public void ApplyPose(TankPose p, float dt, bool live)
        {
            if (!playbackActive || playbackLive != live) BeginPlayback(live);
            Vector3 pos = p.position;
            Quaternion rot = p.rotation;
            if (live && kickActive) StepKick(dt, ref pos, ref rot);
            transform.SetPositionAndRotation(pos, rot);
            if (live && rb) { rb.position = pos; rb.rotation = rot; }
            bool dead = live && knockedOut;
            if (dead && !deadPosed)
            {
                // knocked out (TankWreck): the crew is gone - the turret stays where it was, the gun sinks from where it was
                deadPosed = true;
                if (gun)
                {
                    (Quaternion.Inverse(gunRest) * gun.localRotation).ToAngleAxis(out float a, out Vector3 ax);
                    if (a > 180f) a -= 360f;
                    gunAngle = a * Mathf.Sign(Vector3.Dot(ax, gunAxisLocal)) * elevSign;
                }
            }
            if (!dead)
            {
                if (turret) turret.localRotation = p.turret;
                if (gun) gun.localRotation = p.gun;
            }
            else if (dt > 0f) Droop(dt);
            if (leftTrack) leftTrack.ApplyPose(p.leftArms, p.leftOffset, p.leftDistance);
            if (rightTrack) rightTrack.ApplyPose(p.rightArms, p.rightOffset, p.rightDistance);
            AimPoint = p.aimPoint;
            Speed = p.speed;
            if (!live) return;

            var input = dead ? default : new TankInputState { throttle = p.throttle, steer = p.steer, fireMachineGun = p.machineGun, holdMain = p.mainHold, fireSecondary = p.secondary };
            lastInput = input;
            if (dt > 0f)
            {
                PlaybackRecoil(dt);
                if (!dead)
                {
                    AimSecondaryWeapons(dt);
                    Weapons(input, dt);
                }
                UpdateEffects(input, dt);
            }
            if (!dead && p.lights != lightsOn) SetLights(p.lights);   // knocked out: the wreck put them out for good
        }

        bool deadPosed;

        /// <summary>Takes the tank over for pose playback (see <see cref="ApplyPose"/>).</summary>
        public void BeginPlayback(bool live)
        {
            playbackActive = true;
            playbackLive = live;
            deadPosed = false;
            foreach (var t in new[] { leftTrack, rightTrack })
            {
                if (!t) continue;
                t.posePlayback = true;
                t.externalSuspension = false;
                t.ignoreRoot = transform;
                t.speed = 0f;
            }
            if (!live) return;
            enabled = false;   // no input, no drive, no aim: the pose says it all
            GunFired -= OnPlaybackShot;
            GunFired += OnPlaybackShot;
            kickActive = false;
            kickModelReady = false;
            if (!rb) rb = GetComponent<Rigidbody>();
            if (rb)
            {
                rb.isKinematic = true;
                rb.interpolation = RigidbodyInterpolation.None;
            }
        }

        /// <summary>Gives the tank back to its controller (physics and input) where the pose left it.</summary>
        public void EndPlayback()
        {
            if (!playbackActive) return;
            playbackActive = false;
            GunFired -= OnPlaybackShot;
            kickActive = false;
            foreach (var t in new[] { leftTrack, rightTrack })
            {
                if (!t) continue;
                t.posePlayback = false;
                if (!Application.isPlaying) t.Rebuild();
            }
            if (!playbackLive || !Application.isPlaying) return;
            enabled = true;
            if (rb) SetupPhysics();
            Vector3 f = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
            if (f.sqrMagnitude > 1e-6f) yaw = Quaternion.LookRotation(f).eulerAngles.y;
            basePos = transform.position;
        }

        // ------------------------------------------------------------------ recoil on top of a take

        /// <summary>
        /// Fires the main gun during playback. <paramref name="recoil"/> scales the hull's recoil that is added on top of the
        /// take (1 = as the physics would do it, 0 = none: use 0 for shots the take recorded, its pose already rocks).
        /// </summary>
        public void FireMainInPlayback(float recoil)
        {
            kickScale = Mathf.Max(0f, recoil);
            try { FireMain(); }
            finally { kickScale = 1f; }
        }

        float kickScale = 1f;
        bool kickActive, kickModelReady;
        // the hull's small departure from the take, about its centre of mass in the hull's axes: offset (m), velocity,
        // rotation (radians, small-angle vector) and spin
        Vector3 kickOffset, kickVel, kickAngle, kickSpin;
        // the physics drive's contacts as seen from the centre of mass: road wheels' ground points, their side (0 left,
        // 1 right), torsion-bar rate and damping; mass, inertia about the hull axes
        Vector3[] kickPoints = new Vector3[0];
        int[] kickSide = new int[0];
        float[] kickK = new float[0], kickC = new float[0];
        float kickMass;
        Vector3 kickInertia, kickCom, kickCentre;

        void OnPlaybackShot(TankController t, GunShot shot)
        {
            if (!playbackLive || shot.secondary != null || kickScale <= 0f || !shot.muzzle) return;
            AddRecoilKick(shot.muzzle.position, shot.muzzle.forward, recoilImpulse * shot.power * kickScale);
        }

        /// <summary>
        /// Recoil impulse <paramref name="impulse"/> (N·s) along -<paramref name="direction"/> at <paramref name="at"/>, added to
        /// the posed hull. The departure from the take is a small rigid-body simulation with the physics drive's own force
        /// laws at its own contact points: torsion bars (wheel rate = load / static deflection, damping ratio
        /// <see cref="suspensionDamping"/>), the tracks holding the speed / braking and turning, the sideways grip, all
        /// limited by grip, and the tilt rate cap. So a marker shot rocks the hull like a shot fired while recording.
        /// </summary>
        public void AddRecoilKick(Vector3 at, Vector3 direction, float impulse)
        {
            if (!kickModelReady) BuildKickModel();
            if (kickMass <= 0f) return;
            Quaternion inv = Quaternion.Inverse(transform.rotation);
            Vector3 J = inv * (-direction.normalized * impulse);
            Vector3 r = inv * (at - transform.TransformPoint(kickCom));
            kickVel += J / kickMass;
            kickSpin += Div(Vector3.Cross(r, J), kickInertia);
            CapTilt();
            kickActive = true;
        }

        /// <summary>
        /// The pose jumped (playback started, the playhead moved, a cut to another take): no recoil is carried over, and the
        /// effects that read the hull's motion from frame to frame (dust, soil off the tracks) start afresh instead of taking
        /// the jump for a speed of hundreds of m/s and flinging their soil hundreds of metres. Call it after the new pose.
        /// </summary>
        public void PlaybackJumped()
        {
            ClearRecoilKick();
            foreach (var fx in FindObjectsByType<FX.TankTrackSpillFX>(FindObjectsSortMode.None)) if (fx.tank == transform || fx.transform.IsChildOf(transform)) Restart(fx);
            foreach (var fx in FindObjectsByType<FX.TankDustFX>(FindObjectsSortMode.None)) if (fx.tank == transform || fx.transform.IsChildOf(transform)) Restart(fx);
        }

        static void Restart(Behaviour b)
        {
            if (!b || !b.isActiveAndEnabled) return;
            b.enabled = false;   // (re-enabling sets it up again: it forgets where the hull was)
            b.enabled = true;
        }

        /// <summary>Drops any recoil still rocking the posed hull (the playhead jumped: the take's pose holds as recorded).</summary>
        public void ClearRecoilKick()
        {
            kickActive = false;
            kickOffset = kickVel = kickAngle = kickSpin = Vector3.zero;
        }

        static Vector3 Div(Vector3 a, Vector3 b) => new Vector3(a.x / b.x, a.y / b.y, a.z / b.z);

        void CapTilt()
        {
            var tilt = new Vector2(kickSpin.x, kickSpin.z);
            if (tilt.magnitude > maxTiltRate) { tilt = tilt.normalized * maxTiltRate; kickSpin.x = tilt.x; kickSpin.z = tilt.y; }
        }

        void BuildKickModel()
        {
            kickModelReady = true;
            if (!rb) rb = GetComponent<Rigidbody>();
            kickMass = rb ? rb.mass : 0f;
            if (kickMass <= 0f) return;
            kickCom = rb.centerOfMass;
            // inertia about the hull's own axes from the principal axes
            Vector3 I = rb.inertiaTensor;
            Quaternion ir = rb.inertiaTensorRotation;
            float About(Vector3 axis)
            {
                float sum = 0f;
                for (int k = 0; k < 3; k++)
                {
                    float d = Vector3.Dot(axis, ir * (k == 0 ? Vector3.right : k == 1 ? Vector3.up : Vector3.forward));
                    sum += I[k] * d * d;
                }
                return Mathf.Max(1f, sum);
            }
            kickInertia = new Vector3(About(Vector3.right), About(Vector3.up), About(Vector3.forward));

            float g = -Physics.gravity.y;
            var pts = new System.Collections.Generic.List<Vector3>();
            var side = new System.Collections.Generic.List<int>();
            var ks = new System.Collections.Generic.List<float>();
            var cs = new System.Collections.Generic.List<float>();
            int n = 0;
            foreach (var t in new[] { leftTrack, rightTrack })
                if (t) for (int i = 0; i < t.ArmCount; i++) if (t.IsSuspended(i)) n++;
            if (n == 0) { kickMass = 0f; return; }
            float mw = kickMass / n;
            for (int s = 0; s < 2; s++)
            {
                var t = s == 0 ? leftTrack : rightTrack;
                if (!t) continue;
                float scale = Mathf.Abs(t.transform.lossyScale.y);
                float k = mw * g / Mathf.Max(0.01f, t.droop * scale);
                float c = 2f * suspensionDamping * Mathf.Sqrt(k * mw);
                for (int i = 0; i < t.ArmCount; i++)
                {
                    if (!t.IsSuspended(i)) continue;
                    var w = t.wheels[i];
                    float below = (w.radius + t.pitchLineOffset + t.linkGroundDepth) * scale;
                    Vector3 ground = transform.InverseTransformPoint(w.transform.position) - Vector3.up * below;
                    pts.Add(ground - kickCom);
                    side.Add(s);
                    ks.Add(k);
                    cs.Add(c);
                }
            }
            kickPoints = pts.ToArray();
            kickSide = side.ToArray();
            kickK = ks.ToArray();
            kickC = cs.ToArray();
            // the sideways grip: the drive applies it at the contacts' height, but measured against the physics drive (a shot
            // fired while recording, RecoilMarkerTest) the hull rolls as if it acted level with the centre of mass - at
            // ground height it would slow the roll and make it 25 % bigger than the real thing
            kickCentre = Vector3.zero;
        }

        void StepKick(float dt, ref Vector3 pos, ref Quaternion rot)
        {
            if (dt > 0f)
            {
                float g = -Physics.gravity.y, m = kickMass, half = m * 0.5f;
                float brake = half * Mathf.Min(braking, tractionGrip * g);   // a side's grip on a level stand
                int steps = Mathf.Clamp(Mathf.CeilToInt(dt / 0.002f), 1, 200);
                float h = dt / steps;
                for (int step = 0; step < steps; step++)
                {
                    Vector3 F = Vector3.zero, T = Vector3.zero;
                    float vSide0 = 0f, vSide1 = 0f;
                    int n0 = 0, n1 = 0;
                    for (int i = 0; i < kickPoints.Length; i++)
                    {
                        Vector3 r = kickPoints[i];
                        Vector3 d = kickOffset + Vector3.Cross(kickAngle, r);
                        Vector3 u = kickVel + Vector3.Cross(kickSpin, r);
                        // torsion bar: only the change from the static load (gravity is already balanced in the take)
                        var f = new Vector3(0f, -(kickK[i] * d.y + kickC[i] * u.y), 0f);
                        F += f; T += Vector3.Cross(r, f);
                        if (kickSide[i] == 0) { vSide0 += u.z; n0++; } else { vSide1 += u.z; n1++; }
                    }
                    // the tracks: hold the take's speed (proportional, like the drive) and stop turning, within grip
                    if (n0 > 0) vSide0 /= n0;
                    if (n1 > 0) vSide1 /= n1;
                    float speedF = -half * driveResponse * (vSide0 + vSide1) * 0.5f;
                    float turnF = -half * turnResponse * (vSide0 - vSide1) * 0.5f;
                    float f0 = Mathf.Clamp(speedF + turnF, -brake, brake), f1 = Mathf.Clamp(speedF - turnF, -brake, brake);
                    for (int i = 0; i < kickPoints.Length; i++)
                    {
                        var f = new Vector3(0f, 0f, kickSide[i] == 0 ? f0 / Mathf.Max(1, n0) : f1 / Mathf.Max(1, n1));
                        F += f; T += Vector3.Cross(kickPoints[i], f);
                    }
                    // sideways grip
                    Vector3 uc = kickVel + Vector3.Cross(kickSpin, kickCentre);
                    var fl = new Vector3(Mathf.Clamp(-uc.x * m * lateralResponse, -lateralGrip * m * g, lateralGrip * m * g), 0f, 0f);
                    F += fl; T += Vector3.Cross(kickCentre, fl);

                    kickVel += F / m * h;
                    kickSpin += Div(T, kickInertia) * h;
                    CapTilt();
                    kickOffset += kickVel * h;
                    kickAngle += kickSpin * h;
                    // once it has stopped sliding, ease the hull back onto the take's line and heading (a few cm / a
                    // fraction of a degree over a second or so, too slow to see) so the take still lines up afterwards
                    float ease = 1f - Mathf.Exp(-h / 1.2f);
                    if (new Vector2(kickVel.x, kickVel.z).sqrMagnitude < 1e-6f) { kickOffset.x -= kickOffset.x * ease; kickOffset.z -= kickOffset.z * ease; }
                    if (Mathf.Abs(kickSpin.y) < 1e-3f) kickAngle.y -= kickAngle.y * ease;
                }
                if (kickAngle.sqrMagnitude < 1e-10f && kickSpin.sqrMagnitude < 1e-8f && kickOffset.sqrMagnitude < 1e-8f && kickVel.sqrMagnitude < 1e-8f)
                {
                    kickActive = false;
                    kickAngle = kickSpin = kickOffset = kickVel = Vector3.zero;
                }
            }
            // about the centre of mass, in the posed hull's frame
            float a = kickAngle.magnitude;
            Quaternion q = a > 1e-9f ? Quaternion.AngleAxis(a * Mathf.Rad2Deg, kickAngle / a) : Quaternion.identity;
            Vector3 comW = pos + rot * kickCom;
            Quaternion r2 = rot * q;
            pos = comW + rot * kickOffset - r2 * kickCom;
            rot = r2;
        }

        /// <summary>The barrel's counter-recoil after <see cref="FireMain"/> while the pose sets the gun (same as in Aim).</summary>
        void PlaybackRecoil(float dt)
        {
            if (!barrel || !barrel.parent) { recoil = 0f; return; }
            recoil = Mathf.MoveTowards(Mathf.Lerp(recoil, 0f, 1f - Mathf.Exp(-recoilReturn * dt)), 0f, 0.02f * dt);
            Transform space = gun ? gun : barrel.parent;
            Vector3 backW = -space.TransformDirection(barrelForward).normalized * recoil;
            if (barrelFollows)
                barrel.SetPositionAndRotation(gun.TransformPoint(barrelRelPos) + backW, gun.rotation * barrelRelRot);
            else
                barrel.localPosition = barrelRestPos + barrel.parent.InverseTransformVector(backW);
        }
    }
}
