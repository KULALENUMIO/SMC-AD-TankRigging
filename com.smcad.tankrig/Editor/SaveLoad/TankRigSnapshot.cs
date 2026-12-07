using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Obj = TankRig.Editor.SaveLoad.TankRigJson.Obj;

namespace TankRig.Editor.SaveLoad
{
    /// <summary>
    /// The settings of a rigged tank as plain JSON (the "tank.json" of a tank file): every serialized value of every Tank
    /// Rigging component on the tank, read with <see cref="SerializedObject"/>, so fields added in later versions are
    /// written without touching this code. References to objects of the tank are written as a path from the tank's root,
    /// references to assets as GUID + path. It is the readable copy of the prefab, and the spare: <see cref="Restore"/>
    /// writes the values back onto the same tank (matching by path and field name; fields it does not know are skipped).
    /// </summary>
    public static class TankRigSnapshot
    {
        public const string Format = "smc-tankrig/settings";
        public const int Version = 1;

        // engine bookkeeping, not settings
        static readonly HashSet<string> Skip = new HashSet<string>
        {
            "m_ObjectHideFlags", "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset", "m_GameObject",
            "m_Script", "m_Name", "m_EditorHideFlags", "m_EditorClassIdentifier",
        };

        /// <summary>Components whose settings are kept: everything of this package (namespace TankRig...).</summary>
        public static bool IsRigComponent(Component c) =>
            c is MonoBehaviour && c.GetType().Namespace != null && c.GetType().Namespace.StartsWith("TankRig", StringComparison.Ordinal);

        // ------------------------------------------------------------------ capture

        /// <summary>The settings of the tank under <paramref name="root"/>.</summary>
        public static Obj Capture(Transform root)
        {
            var doc = new Obj
            {
                ["format"] = Format,
                ["version"] = Version,
                ["root"] = root.name,
            };
            var list = new List<object>();
            foreach (var c in root.GetComponentsInChildren<Component>(true))
            {
                if (!c || !IsRigComponent(c)) continue;
                if ((c.hideFlags & HideFlags.DontSave) != 0 || (c.gameObject.hideFlags & HideFlags.DontSave) != 0) continue;
                list.Add(CaptureComponent(root, c));
            }
            doc["components"] = list;
            return doc;
        }

        static Obj CaptureComponent(Transform root, Component c)
        {
            var e = new Obj
            {
                ["type"] = c.GetType().FullName,
                ["path"] = PathOf(root, c.transform),
                ["index"] = IndexOf(c),
            };
            var values = new Obj();
            using (var so = new SerializedObject(c))
            {
                var p = so.GetIterator();
                if (p.Next(true))
                    do
                    {
                        if (Skip.Contains(p.name)) continue;
                        values[p.name] = Write(p, root);
                    } while (p.Next(false));
            }
            e["values"] = values;
            return e;
        }

        static object Write(SerializedProperty p, Transform root)
        {
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer:
                    return p.type == "ulong" ? (object)p.ulongValue : p.type == "long" || p.type == "uint" ? p.longValue : p.intValue;
                case SerializedPropertyType.Boolean: return p.boolValue;
                case SerializedPropertyType.Float: return p.type == "double" ? (object)p.doubleValue : p.floatValue;
                case SerializedPropertyType.String: return p.stringValue;
                case SerializedPropertyType.Character: return p.intValue;
                case SerializedPropertyType.LayerMask: return p.intValue;
                case SerializedPropertyType.Enum:
                    // by name, so a reordered enum still reads right; flags (no single name) by value
                    return p.enumValueIndex >= 0 && p.enumValueIndex < p.enumNames.Length ? (object)p.enumNames[p.enumValueIndex] : p.intValue;
                case SerializedPropertyType.Color: { var c = p.colorValue; return new List<object> { c.r, c.g, c.b, c.a }; }
                case SerializedPropertyType.Vector2: { var v = p.vector2Value; return new List<object> { v.x, v.y }; }
                case SerializedPropertyType.Vector3: { var v = p.vector3Value; return new List<object> { v.x, v.y, v.z }; }
                case SerializedPropertyType.Vector4: { var v = p.vector4Value; return new List<object> { v.x, v.y, v.z, v.w }; }
                case SerializedPropertyType.Quaternion: { var q = p.quaternionValue; return new List<object> { q.x, q.y, q.z, q.w }; }
                case SerializedPropertyType.Vector2Int: { var v = p.vector2IntValue; return new List<object> { v.x, v.y }; }
                case SerializedPropertyType.Vector3Int: { var v = p.vector3IntValue; return new List<object> { v.x, v.y, v.z }; }
                case SerializedPropertyType.Rect: { var r = p.rectValue; return new List<object> { r.x, r.y, r.width, r.height }; }
                case SerializedPropertyType.Bounds:
                {
                    var b = p.boundsValue;
                    return new Obj { ["center"] = new List<object> { b.center.x, b.center.y, b.center.z }, ["size"] = new List<object> { b.size.x, b.size.y, b.size.z } };
                }
                case SerializedPropertyType.AnimationCurve:
                {
                    var curve = p.animationCurveValue;
                    var keys = new List<object>();
                    if (curve != null)
                        foreach (var k in curve.keys)
                            keys.Add(new List<object> { k.time, k.value, k.inTangent, k.outTangent, k.inWeight, k.outWeight, (int)k.weightedMode });
                    return new Obj { ["$curve"] = keys, ["pre"] = curve != null ? (int)curve.preWrapMode : 0, ["post"] = curve != null ? (int)curve.postWrapMode : 0 };
                }
                case SerializedPropertyType.Gradient:
                {
                    var g = p.gradientValue;
                    if (g == null) return null;
                    return new Obj
                    {
                        ["$gradient"] = (int)g.mode,
                        ["colors"] = g.colorKeys.Select(k => (object)new List<object> { k.time, k.color.r, k.color.g, k.color.b }).ToList(),
                        ["alphas"] = g.alphaKeys.Select(k => (object)new List<object> { k.time, k.alpha }).ToList(),
                    };
                }
                case SerializedPropertyType.ObjectReference: return Ref(p.objectReferenceValue, root);
                case SerializedPropertyType.ExposedReference: return null;
                case SerializedPropertyType.FixedBufferSize: return p.intValue;
                case SerializedPropertyType.Hash128: return p.hash128Value.ToString();
                case SerializedPropertyType.ManagedReference:
                {
                    if (p.managedReferenceValue == null) return null;
                    var o = new Obj { ["$type"] = p.managedReferenceFullTypename };
                    WriteChildren(p, root, o);
                    return o;
                }
            }
            if (p.isArray)
            {
                var list = new List<object>(p.arraySize);
                for (int i = 0; i < p.arraySize; i++) list.Add(Write(p.GetArrayElementAtIndex(i), root));
                return list;
            }
            if (p.propertyType == SerializedPropertyType.Generic)
            {
                var o = new Obj();
                WriteChildren(p, root, o);
                return o;
            }
            return null;
        }

        static void WriteChildren(SerializedProperty p, Transform root, Obj o)
        {
            var c = p.Copy();
            var end = p.GetEndProperty(true);
            if (!c.Next(true)) return;
            while (!SerializedProperty.EqualContents(c, end))
            {
                o[c.name] = Write(c, root);
                if (!c.Next(false)) break;
            }
        }

        /// <summary>How a reference is written: a path in the tank, an asset, or (outside both) only its name.</summary>
        public static object Ref(UnityEngine.Object o, Transform root)
        {
            if (!o) return null;
            if (o is Component || o is GameObject)
            {
                var t = o is Component c ? c.transform : ((GameObject)o).transform;
                if (t == root || t.IsChildOf(root))
                {
                    var r = new Obj { ["$scene"] = PathOf(root, t), ["type"] = o.GetType().FullName };
                    if (o is Component comp && !(o is Transform)) r["index"] = IndexOf(comp);
                    return r;
                }
                if (!EditorUtility.IsPersistent(o)) return new Obj { ["$outside"] = o.name, ["type"] = o.GetType().FullName };
            }
            if (EditorUtility.IsPersistent(o) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out string guid, out long local))
                return new Obj
                {
                    ["$asset"] = guid,
                    ["local"] = local.ToString(),
                    ["path"] = AssetDatabase.GetAssetPath(o),
                    ["name"] = o.name,
                    ["type"] = o.GetType().FullName,
                };
            return new Obj { ["$outside"] = o.name, ["type"] = o.GetType().FullName };
        }

        /// <summary>"Model/Hull/Turret" (names from the root down; "" = the root; a repeated name gets "#n").</summary>
        public static string PathOf(Transform root, Transform t)
        {
            if (!t || t == root) return "";
            var parts = new List<string>();
            for (var x = t; x && x != root; x = x.parent)
            {
                string n = x.name;
                int dup = 0;
                if (x.parent)
                    for (int i = 0; i < x.GetSiblingIndex(); i++)
                        if (x.parent.GetChild(i).name == n) dup++;
                parts.Add(dup > 0 ? n + "#" + dup : n);
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        public static Transform Find(Transform root, string path)
        {
            if (string.IsNullOrEmpty(path)) return root;
            var t = root;
            foreach (var part in path.Split('/'))
            {
                string n = part;
                int dup = 0;
                int hash = part.LastIndexOf('#');
                if (hash > 0 && int.TryParse(part.Substring(hash + 1), out int d)) { n = part.Substring(0, hash); dup = d; }
                Transform next = null;
                for (int i = 0; i < t.childCount; i++)
                {
                    var ch = t.GetChild(i);
                    if (ch.name != n) continue;
                    if (dup-- == 0) { next = ch; break; }
                }
                if (!next) return null;
                t = next;
            }
            return t;
        }

        static int IndexOf(Component c)
        {
            int i = 0;
            foreach (var o in c.GetComponents(c.GetType()))
            {
                if (o == c) return i;
                if (o.GetType() == c.GetType()) i++;
            }
            return 0;
        }

        static Component ComponentAt(Transform t, Type type, int index)
        {
            int i = 0;
            foreach (var o in t.GetComponents(type))
                if (o.GetType() == type && i++ == index) return o;
            return null;
        }

        // ------------------------------------------------------------------ compare / restore

        /// <summary>One value of the file that the tank does not have (or has differently).</summary>
        public struct Difference
        {
            public string component, path, field;
            public override string ToString() => $"{(string.IsNullOrEmpty(path) ? "(ルート)" : path)} の {component}.{field}";
        }

        /// <summary>
        /// Values of <paramref name="settings"/> that differ on the tank under <paramref name="root"/> (same path, type and
        /// field name; components or fields the file or the tank does not know are skipped). With <paramref name="apply"/>,
        /// writes the file's values onto the tank (undoable).
        /// </summary>
        public static List<Difference> Compare(Transform root, Obj settings, bool apply, out List<string> skipped)
        {
            var diffs = new List<Difference>();
            skipped = new List<string>();
            var comps = settings?.A("components");
            if (comps == null) return diffs;
            var types = new Dictionary<string, Type>();
            foreach (var t in TypeCache.GetTypesDerivedFrom<MonoBehaviour>()) if (t.FullName != null) types[t.FullName] = t;

            foreach (var item in comps.OfType<Obj>())
            {
                string typeName = item.Str("type"), path = item.Str("path", "");
                if (typeName == null || !types.TryGetValue(typeName, out var type)) { skipped.Add($"{typeName}（この版にない部品）"); continue; }
                var t = Find(root, path);
                var comp = t ? ComponentAt(t, type, item.Int("index")) : null;
                if (!comp) { skipped.Add($"{path} の {type.Name}（戦車にない）"); continue; }
                var values = item.O("values");
                if (values == null) continue;
                using (var so = new SerializedObject(comp))
                {
                    var changed = new List<string>();
                    foreach (var key in values.OrderedKeys)
                    {
                        var p = so.FindProperty(key);
                        if (p == null || Skip.Contains(key)) continue;
                        if (!Same(p, values[key], root)) changed.Add(key);
                    }
                    if (changed.Count == 0) continue;
                    foreach (var f in changed) diffs.Add(new Difference { component = type.Name, path = path, field = f });
                    if (!apply) continue;
                    Undo.RecordObject(comp, "戦車の設定を戻す");
                    foreach (var f in changed) Read(so.FindProperty(f), values[f], root);
                    so.ApplyModifiedProperties();
                }
            }
            return diffs;
        }

        /// <summary>Writes every value of <paramref name="settings"/> that differs back onto the tank (undoable); returns what changed.</summary>
        public static List<Difference> Restore(Transform root, Obj settings) => Compare(root, settings, true, out _);

        static bool Same(SerializedProperty p, object fileValue, Transform root) => NearlySame(Write(p, root), fileValue);

        // a: as the tank has it now (float / int / ...), b: as read from the file (numbers are double)
        static bool NearlySame(object a, object b)
        {
            // an object outside the tank (a scene camera, say) cannot be carried: not a difference
            if (b is Obj ob0 && ob0.ContainsKey("$outside")) return true;
            if (a == null || b == null) return a == null && b == null;
            if (IsNumber(a))
            {
                if (!TankRigJson.TryNumber(b, out double nb)) return false;
                double na = Convert.ToDouble(a);
                if (double.IsNaN(na) || double.IsNaN(nb)) return double.IsNaN(na) && double.IsNaN(nb);
                if (double.IsInfinity(na) || double.IsInfinity(nb)) return na == nb;
                return Math.Abs(na - nb) <= 1e-6 * Math.Max(1.0, Math.Abs(na));
            }
            if (a is string sa && b is string sb) return sa == sb;
            if (a is bool ba && b is bool bb) return ba == bb;
            if (a is List<object> la && b is List<object> lb)
            {
                if (la.Count != lb.Count) return false;
                for (int i = 0; i < la.Count; i++) if (!NearlySame(la[i], lb[i])) return false;
                return true;
            }
            if (a is Obj oa && b is Obj ob)
            {
                // asset references: the same asset whatever its path or name today
                if (oa["$asset"] is string ga && ob["$asset"] is string gb) return ga == gb && oa.Str("local") == ob.Str("local");
                foreach (var k in oa.OrderedKeys)
                    if (ob.ContainsKey(k) && !NearlySame(oa[k], ob[k])) return false;
                return true;
            }
            return TankRigJson.Write(a, false) == TankRigJson.Write(b, false);
        }

        static bool IsNumber(object o) => o is float || o is double || o is int || o is long || o is uint || o is ulong;

        static float F(object v) => TankRigJson.TryNumber(v, out double d) ? (float)d : 0f;
        static float F(List<object> l, int i) => l != null && i < l.Count ? F(l[i]) : 0f;

        /// <summary>Writes a value of the file into <paramref name="p"/> (types that do not fit are left alone).</summary>
        static void Read(SerializedProperty p, object v, Transform root)
        {
            var l = v as List<object>;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer:
                    if (TankRigJson.TryNumber(v, out double n)) { if (p.type == "ulong") p.ulongValue = (ulong)n; else p.longValue = (long)n; }
                    return;
                case SerializedPropertyType.Boolean: if (v is bool b) p.boolValue = b; return;
                case SerializedPropertyType.Float:
                    if (TankRigJson.TryNumber(v, out double f)) { if (p.type == "double") p.doubleValue = f; else p.floatValue = (float)f; }
                    return;
                case SerializedPropertyType.String: if (v is string s) p.stringValue = s; return;
                case SerializedPropertyType.Character:
                case SerializedPropertyType.LayerMask:
                case SerializedPropertyType.FixedBufferSize:
                    if (TankRigJson.TryNumber(v, out double ci)) p.intValue = (int)ci;
                    return;
                case SerializedPropertyType.Enum:
                    if (v is string en) { int i = Array.IndexOf(p.enumNames, en); if (i >= 0) p.enumValueIndex = i; }
                    else if (TankRigJson.TryNumber(v, out double ev)) p.intValue = (int)ev;
                    return;
                case SerializedPropertyType.Color: if (l != null) p.colorValue = new Color(F(l, 0), F(l, 1), F(l, 2), F(l, 3)); return;
                case SerializedPropertyType.Vector2: if (l != null) p.vector2Value = new Vector2(F(l, 0), F(l, 1)); return;
                case SerializedPropertyType.Vector3: if (l != null) p.vector3Value = new Vector3(F(l, 0), F(l, 1), F(l, 2)); return;
                case SerializedPropertyType.Vector4: if (l != null) p.vector4Value = new Vector4(F(l, 0), F(l, 1), F(l, 2), F(l, 3)); return;
                case SerializedPropertyType.Quaternion: if (l != null) p.quaternionValue = new Quaternion(F(l, 0), F(l, 1), F(l, 2), F(l, 3)); return;
                case SerializedPropertyType.Vector2Int: if (l != null) p.vector2IntValue = new Vector2Int((int)F(l, 0), (int)F(l, 1)); return;
                case SerializedPropertyType.Vector3Int: if (l != null) p.vector3IntValue = new Vector3Int((int)F(l, 0), (int)F(l, 1), (int)F(l, 2)); return;
                case SerializedPropertyType.Rect: if (l != null) p.rectValue = new Rect(F(l, 0), F(l, 1), F(l, 2), F(l, 3)); return;
                case SerializedPropertyType.Bounds:
                    if (v is Obj bo) p.boundsValue = new Bounds(V3(bo.A("center")), V3(bo.A("size")));
                    return;
                case SerializedPropertyType.AnimationCurve:
                    if (v is Obj co && co.A("$curve") is List<object> keys)
                    {
                        var curve = new AnimationCurve(keys.OfType<List<object>>().Select(k => new Keyframe(F(k, 0), F(k, 1), F(k, 2), F(k, 3), F(k, 4), F(k, 5)) { weightedMode = (WeightedMode)(int)F(k, 6) }).ToArray())
                        {
                            preWrapMode = (WrapMode)co.Int("pre"),
                            postWrapMode = (WrapMode)co.Int("post"),
                        };
                        p.animationCurveValue = curve;
                    }
                    return;
                case SerializedPropertyType.Gradient:
                    if (v is Obj go)
                    {
                        var g = new Gradient { mode = (GradientMode)go.Int("$gradient") };
                        g.SetKeys(
                            (go.A("colors") ?? new List<object>()).OfType<List<object>>().Select(k => new GradientColorKey(new Color(F(k, 1), F(k, 2), F(k, 3)), F(k, 0))).ToArray(),
                            (go.A("alphas") ?? new List<object>()).OfType<List<object>>().Select(k => new GradientAlphaKey(F(k, 1), F(k, 0))).ToArray());
                        p.gradientValue = g;
                    }
                    return;
                case SerializedPropertyType.ObjectReference:
                    p.objectReferenceValue = Resolve(v as Obj, root, p);
                    return;
                case SerializedPropertyType.Hash128: if (v is string h) p.hash128Value = Hash128.Parse(h); return;
                case SerializedPropertyType.ManagedReference:
                    if (v == null) { p.managedReferenceValue = null; return; }
                    if (v is Obj mo && mo.Str("$type") is string mt)
                    {
                        if (p.managedReferenceValue == null || p.managedReferenceFullTypename != mt)
                        {
                            var type = FindManagedType(mt);
                            if (type == null) return;
                            p.managedReferenceValue = Activator.CreateInstance(type);
                        }
                        ReadChildren(p, mo, root);
                    }
                    return;
            }
            if (p.isArray && l != null)
            {
                p.arraySize = l.Count;
                for (int i = 0; i < l.Count; i++) Read(p.GetArrayElementAtIndex(i), l[i], root);
                return;
            }
            if (p.propertyType == SerializedPropertyType.Generic && v is Obj o) ReadChildren(p, o, root);
        }

        static void ReadChildren(SerializedProperty p, Obj o, Transform root)
        {
            foreach (var key in o.OrderedKeys)
            {
                if (key.StartsWith("$", StringComparison.Ordinal)) continue;
                var c = p.FindPropertyRelative(key);
                if (c != null) Read(c, o[key], root);
            }
        }

        static Vector3 V3(List<object> l) => new Vector3(F(l, 0), F(l, 1), F(l, 2));

        static Type FindManagedType(string fullTypename)
        {
            // "Assembly Namespace.Type"
            int sp = fullTypename.IndexOf(' ');
            string name = sp >= 0 ? fullTypename.Substring(sp + 1) : fullTypename;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = a.GetType(name.Replace('/', '+'));
                if (t != null) return t;
            }
            return null;
        }

        /// <summary>The object a written reference stands for (null when it cannot be found).</summary>
        public static UnityEngine.Object Resolve(Obj r, Transform root, SerializedProperty forField = null)
        {
            if (r == null) return null;
            if (r["$scene"] is string path)
            {
                var t = Find(root, path);
                if (!t) return null;
                string typeName = r.Str("type");
                if (typeName == typeof(GameObject).FullName) return t.gameObject;
                if (typeName == typeof(Transform).FullName || typeName == null) return t;
                foreach (var c in t.GetComponents<Component>())
                    if (c && c.GetType().FullName == typeName) return c;
                return null;
            }
            if (r["$asset"] is string guid)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(assetPath) || AssetDatabase.LoadMainAssetAtPath(assetPath) == null) assetPath = r.Str("path");
                if (string.IsNullOrEmpty(assetPath)) return null;
                long.TryParse(r.Str("local"), out long local);
                foreach (var a in AssetDatabase.LoadAllAssetsAtPath(assetPath))
                    if (a && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(a, out _, out long id) && id == local) return a;
                string name = r.Str("name"), type = r.Str("type");
                foreach (var a in AssetDatabase.LoadAllAssetsAtPath(assetPath))
                    if (a && a.name == name && a.GetType().FullName == type) return a;
                return AssetDatabase.LoadMainAssetAtPath(assetPath);
            }
            return null;
        }
    }
}
