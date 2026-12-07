using System;
using System.Globalization;
using System.Reflection;
using UnityEditor.ShortcutManagement;
using UnityEngine;

namespace TankRig.Editor
{
    /// <summary>
    /// The maths of the Blender-style move / rotate of a point in the builder window (G / R, X / Y / Z, typed numbers),
    /// kept apart from the window so it can be tested.
    /// </summary>
    public static class PointMoveMath
    {
        /// <summary>The typed value, once it is a number ("", "-" and "." are not yet).</summary>
        public static bool TryParse(string typed, out float v)
        {
            v = 0f;
            if (string.IsNullOrEmpty(typed)) return false;
            return float.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        /// <summary>One key of typed input: a digit or '.' is added, '-' flips the sign (as in Blender), '\b' removes the last.</summary>
        public static string Type(string typed, char c)
        {
            typed ??= "";
            if (c == '\b') return typed.Length > 0 ? typed.Substring(0, typed.Length - 1) : typed;
            if (c == '-') return typed.StartsWith("-") ? typed.Substring(1) : "-" + typed;
            if (c == '.') return typed.Contains(".") ? typed : typed + ".";
            if (c >= '0' && c <= '9') return typed + c;
            return typed;
        }

        /// <summary>The point of the line through <paramref name="p"/> along <paramref name="axis"/> closest to the ray (p itself when they are parallel).</summary>
        public static Vector3 ClosestOnLine(Vector3 p, Vector3 axis, Ray r)
        {
            Vector3 a = axis.normalized, d = r.direction.normalized, w = p - r.origin;
            float b = Vector3.Dot(a, d), denom = 1f - b * b;
            if (denom < 1e-4f) return p;
            float s = (b * Vector3.Dot(d, w) - Vector3.Dot(a, w)) / denom;
            return p + a * s;
        }

        /// <summary>Where the ray meets the plane through <paramref name="p"/> with normal <paramref name="n"/>.</summary>
        public static bool OnPlane(Vector3 p, Vector3 n, Ray r, out Vector3 hit)
        {
            hit = p;
            float dn = Vector3.Dot(r.direction, n);
            if (Mathf.Abs(dn) < 1e-5f) return false;
            hit = r.origin + r.direction * (Vector3.Dot(p - r.origin, n) / dn);
            return true;
        }

        /// <summary>
        /// The move for the mouse going from ray <paramref name="from"/> to ray <paramref name="to"/>: along <paramref name="axis"/>
        /// when it is given, otherwise in the plane through <paramref name="origin"/> with normal <paramref name="planeNormal"/>.
        /// </summary>
        public static Vector3 GrabDelta(Ray from, Ray to, Vector3 origin, Vector3 axis, Vector3 planeNormal)
        {
            if (axis.sqrMagnitude > 1e-8f) return ClosestOnLine(origin, axis, to) - ClosestOnLine(origin, axis, from);
            if (OnPlane(origin, planeNormal, from, out var a) && OnPlane(origin, planeNormal, to, out var b)) return b - a;
            return Vector3.zero;
        }

        /// <summary>The move rounded to whole steps along each axis of <paramref name="frame"/>.</summary>
        public static Vector3 SnapDelta(Vector3 delta, Quaternion frame, float step)
        {
            if (step <= 0f) return delta;
            Vector3 l = Quaternion.Inverse(frame) * delta;
            for (int i = 0; i < 3; i++) l[i] = Mathf.Round(l[i] / step) * step;
            return frame * l;
        }

        /// <summary>How far the mouse turned round <paramref name="pivot"/> on screen, in degrees (GUI coordinates: + is clockwise).</summary>
        public static float ScreenAngle(Vector2 pivot, Vector2 from, Vector2 to)
        {
            Vector2 a = from - pivot, b = to - pivot;
            if (a.sqrMagnitude < 1f || b.sqrMagnitude < 1f) return 0f;
            return Vector2.SignedAngle(a, b);
        }
    }

    /// <summary>Shortcut contexts whose keys win over Unity's own bindings while they are active.</summary>
    public static class TankRigShortcuts
    {
        /// <summary>
        /// Registers <paramref name="context"/> as a priority context: while it is active its keys win over the same keys bound
        /// elsewhere (Unity binds G, R, X, Y, Z and 2 in the scene view). Only internal API does this, so it goes through
        /// reflection; false (and a warning) when that is not there.
        /// </summary>
        public static bool RegisterPriority(IShortcutContext context)
        {
            const BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            try
            {
                var integration = typeof(ShortcutManager).Assembly.GetType("UnityEditor.ShortcutManagement.ShortcutIntegration");
                var controller = integration?.GetProperty("instance", bf)?.GetValue(null);
                var contexts = controller?.GetType().GetProperty("contextManager", bf)?.GetValue(controller);
                var register = contexts?.GetType().GetMethod("RegisterPriorityContext", bf);
                if (register == null)
                {
                    Debug.LogWarning("[TankRig] このバージョンの Unity では、ポイントの G / R キーを使えません（数値の欄と矢印のハンドルは使えます）。");
                    return false;
                }
                register.Invoke(contexts, new object[] { context });
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[TankRig] ポイントの G / R キーを登録できませんでした: " + e.Message);
                return false;
            }
        }
    }
}
