using System;
using UnityEditor;
using UnityEditor.ShortcutManagement;
using UnityEngine;

namespace TankRig.Editor
{
    /// <summary>
    /// Builder window: Blender-style editing of the selected point, machine gun or secondary muzzle in the scene view, and
    /// number fields for its position and direction.
    /// G moves, R turns; then X / Y / Z keep it to one of the tank's axes (again: the point's own axis, a third time: free),
    /// Shift + X / Y / Z to the other two, typed numbers give the exact amount, Ctrl steps, Shift moves finely,
    /// Enter or a left click keeps it, Esc or a right click puts it back.
    /// </summary>
    public partial class TankRigBuilderWindow
    {
        enum MoveOp { None, Grab, Rotate }

        const string UnitPref = "TankRig.MoveUnitBlocks";
        static readonly int MoveHash = "TankRigPointMove".GetHashCode();

        // the window the keys go to: the last one that drew its handles in a scene view
        static TankRigBuilderWindow keysOwner;
        static PointKeys pointKeys;
        static MoveKeys moveKeys;
        static bool keysOn;

        MoveOp moveOp, movePending;
        SceneView moveView;
        Transform moveT, moveMirror;
        Action moveAfter;
        Vector3 moveStartPos, mirrorStartPos;
        Quaternion moveStartRot, mirrorStartRot;
        Vector2 moveStartMouse, moveMouse;
        int moveAxis = -1;          // 0 = X (left / right), 1 = Y (height), 2 = Z (front / back)
        bool moveLocal, movePlane, moveCtrl;
        string moveTyped = "";
        int unitBlocks = -1;

        /// <summary>Typed numbers and the number fields in blocks (true) or metres.</summary>
        bool UnitBlocks
        {
            get { if (unitBlocks < 0) unitBlocks = EditorPrefs.GetBool(UnitPref, true) ? 1 : 0; return unitBlocks == 1; }
            set { unitBlocks = value ? 1 : 0; EditorPrefs.SetBool(UnitPref, value); }
        }

        float MoveUnit => UnitBlocks && setup ? TankRigBuilder.BlockSize(setup) : 1f;
        string UnitName => UnitBlocks ? "ブロック" : "m";

        // ------------------------------------------------------------------ keys

        /// <summary>G and R: while a point is selected in the builder and the mouse is in a scene view.</summary>
        class PointKeys : IShortcutContext
        {
            public bool active => keysOwner && keysOwner.CanMove() && EditorWindow.focusedWindow is SceneView && EditorWindow.mouseOverWindow is SceneView;
        }

        /// <summary>X / Y / Z (and 2, a digit): while moving or turning.</summary>
        class MoveKeys : IShortcutContext
        {
            public bool active => keysOwner && keysOwner.moveOp != MoveOp.None && EditorWindow.focusedWindow is SceneView;
        }

        [InitializeOnLoadMethod]
        static void RegisterMoveKeys()
        {
            EditorApplication.delayCall += () =>
            {
                pointKeys = new PointKeys();
                moveKeys = new MoveKeys();
                keysOn = TankRigShortcuts.RegisterPriority(pointKeys) && TankRigShortcuts.RegisterPriority(moveKeys);
            };
        }

        [Shortcut("SMC-AD 戦車/ポイントを移動", typeof(PointKeys), KeyCode.G)]
        static void KeyGrab(ShortcutArguments a) { if (keysOwner) keysOwner.StartMove(MoveOp.Grab); }

        [Shortcut("SMC-AD 戦車/ポイントを回転", typeof(PointKeys), KeyCode.R)]
        static void KeyRotate(ShortcutArguments a) { if (keysOwner) keysOwner.StartMove(MoveOp.Rotate); }

        [Shortcut("SMC-AD 戦車/移動中: X 軸", typeof(MoveKeys), KeyCode.X)]
        static void KeyX(ShortcutArguments a) { if (keysOwner) keysOwner.AxisKey(0, false); }

        [Shortcut("SMC-AD 戦車/移動中: Y 軸", typeof(MoveKeys), KeyCode.Y)]
        static void KeyY(ShortcutArguments a) { if (keysOwner) keysOwner.AxisKey(1, false); }

        [Shortcut("SMC-AD 戦車/移動中: Z 軸", typeof(MoveKeys), KeyCode.Z)]
        static void KeyZ(ShortcutArguments a) { if (keysOwner) keysOwner.AxisKey(2, false); }

        [Shortcut("SMC-AD 戦車/移動中: X 以外", typeof(MoveKeys), KeyCode.X, ShortcutModifiers.Shift)]
        static void KeyNotX(ShortcutArguments a) { if (keysOwner) keysOwner.AxisKey(0, true); }

        [Shortcut("SMC-AD 戦車/移動中: Y 以外", typeof(MoveKeys), KeyCode.Y, ShortcutModifiers.Shift)]
        static void KeyNotY(ShortcutArguments a) { if (keysOwner) keysOwner.AxisKey(1, true); }

        [Shortcut("SMC-AD 戦車/移動中: Z 以外", typeof(MoveKeys), KeyCode.Z, ShortcutModifiers.Shift)]
        static void KeyNotZ(ShortcutArguments a) { if (keysOwner) keysOwner.AxisKey(2, true); }

        // (Unity binds 2 to the 2D view)
        [Shortcut("SMC-AD 戦車/移動中: 数字 2", typeof(MoveKeys), KeyCode.Alpha2)]
        static void Key2(ShortcutArguments a) { if (keysOwner) keysOwner.TypeKey('2'); }

        // ------------------------------------------------------------------ what is moved

        /// <summary>The transform a target edits, its mirrored twin (points set to both sides) and what to call after a change.</summary>
        bool MoveTransform(Target target, out Transform t, out Transform mirror, out Action after)
        {
            t = mirror = null;
            after = null;
            if (!setup) return false;
            switch (target.kind)
            {
                case TargetKind.Point:
                    t = TankRigBuilder.GetPoint(setup, target.point);
                    if (TankRigBuilder.CanMirror(target.point) && TankRigBuilder.IsMirrored(setup, target.point)) mirror = TankRigBuilder.GetMirror(setup, target.point);
                    var s = setup;
                    after = () => s.SyncMirrors();
                    break;
                case TargetKind.MachineGun:
                    if (setup.machineGuns != null && target.index >= 0 && target.index < setup.machineGuns.Count && setup.machineGuns[target.index] != null)
                        t = setup.machineGuns[target.index].point;
                    break;
                case TargetKind.SecondaryMuzzle:
                    if (setup.secondaryTurrets != null && target.index >= 0 && target.index < setup.secondaryTurrets.Count && setup.secondaryTurrets[target.index] != null)
                        t = setup.secondaryTurrets[target.index].muzzle;
                    break;
            }
            return t;
        }

        bool CanMove() => setup && !EditorApplication.isPlaying && !placing.HasValue && MoveTransform(focus, out _, out _, out _);

        bool Moving(Transform t) => moveOp != MoveOp.None && t && moveT == t;

        void StartMove(MoveOp op)
        {
            if (moveOp != MoveOp.None)
            {
                // G <-> R while moving: start over with the other one
                if (op == moveOp) return;
                RestoreMove();
                moveOp = op;
                moveAxis = -1; moveLocal = movePlane = false; moveTyped = "";
                if (moveView) moveView.Repaint();
                return;
            }
            moveView = EditorWindow.mouseOverWindow as SceneView ?? EditorWindow.focusedWindow as SceneView;
            if (!moveView) return;
            movePending = op;   // begins in the scene view's next event, where the mouse position is known
            moveView.Repaint();
        }

        void AxisKey(int axis, bool plane)
        {
            if (moveOp == MoveOp.Rotate) plane = false;
            // the same key again: the point's own axis, then free again (as in Blender)
            if (moveAxis == axis && movePlane == plane)
            {
                if (!moveLocal) moveLocal = true;
                else { moveAxis = -1; moveLocal = movePlane = false; }
            }
            else { moveAxis = axis; movePlane = plane; moveLocal = false; }
            ApplyMove();
        }

        void TypeKey(char c)
        {
            moveTyped = PointMoveMath.Type(moveTyped, c);
            ApplyMove();
        }

        void RestoreMove()
        {
            if (moveT) moveT.SetPositionAndRotation(moveStartPos, moveStartRot);
            if (moveMirror) moveMirror.SetPositionAndRotation(mirrorStartPos, mirrorStartRot);
            moveAfter?.Invoke();
        }

        void EndMove()
        {
            moveOp = movePending = MoveOp.None;
            moveT = moveMirror = null;
            moveAfter = null;
            moveAxis = -1; moveLocal = movePlane = false; moveTyped = "";
            Repaint();
            SceneView.RepaintAll();
        }

        void CancelMove()
        {
            if (moveOp != MoveOp.None) RestoreMove();
            EndMove();
        }

        void ConfirmMove()
        {
            if (!moveT) { EndMove(); return; }
            Vector3 p = moveT.position;
            Quaternion r = moveT.rotation;
            string label = moveOp == MoveOp.Grab ? "ポイントの移動" : "ポイントの回転";
            RestoreMove();
            Undo.RecordObject(moveT, label);
            if (moveMirror) Undo.RecordObject(moveMirror, label);
            moveT.SetPositionAndRotation(p, r);
            moveAfter?.Invoke();
            status = TargetLabel(focus) + (moveOp == MoveOp.Grab ? "を動かしました。" : "の向きを変えました。");
            EndMove();
        }

        static Vector3 AxisVector(int i) => i == 0 ? Vector3.right : i == 1 ? Vector3.up : Vector3.forward;
        static Color AxisColor(int i) => i == 0 ? Handles.xAxisColor : i == 1 ? Handles.yAxisColor : Handles.zAxisColor;

        Quaternion MoveFrame => moveLocal ? moveStartRot : setup.transform.rotation;

        string AxisName(int i, bool local)
        {
            if (local) return i == 2 ? "自分の Z（向いている方）" : i == 0 ? "自分の X" : "自分の Y";
            return i == 0 ? "左右（X）" : i == 1 ? "上下（Y）" : "前後（Z）";
        }

        // ------------------------------------------------------------------ scene view

        /// <summary>Runs first in the scene GUI: starts a pending move and, while one runs, takes the mouse and the keys.</summary>
        void MoveSceneGUI(SceneView sv)
        {
            keysOwner = this;
            var e = Event.current;
            if (movePending != MoveOp.None && sv == moveView)
            {
                var op = movePending;
                movePending = MoveOp.None;
                if (MoveTransform(focus, out var t, out var mirror, out var after))
                {
                    moveOp = op;
                    moveT = t; moveMirror = mirror; moveAfter = after;
                    moveStartPos = t.position; moveStartRot = t.rotation;
                    if (mirror) { mirrorStartPos = mirror.position; mirrorStartRot = mirror.rotation; }
                    moveStartMouse = moveMouse = e.mousePosition;
                    moveAxis = -1; moveLocal = movePlane = false; moveTyped = "";
                }
            }
            if (moveOp == MoveOp.None || sv != moveView) return;
            if (!moveT || !setup) { EndMove(); return; }

            int id = GUIUtility.GetControlID(MoveHash, FocusType.Passive);
            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(id);
            switch (e.type)
            {
                case EventType.MouseMove:
                case EventType.MouseDrag:
                    if (e.alt) break;   // orbiting the view
                    moveMouse += e.delta * (e.shift ? 0.1f : 1f);
                    moveCtrl = e.control;
                    ApplyMove();
                    e.Use();
                    break;
                case EventType.MouseDown:
                    if (e.button == 0 && !e.alt) { ConfirmMove(); e.Use(); return; }
                    if (e.button == 1) { CancelMove(); e.Use(); return; }
                    break;
                case EventType.KeyDown:
                    if (MoveKeyDown(e)) return;
                    break;
            }
            if (e.type == EventType.Repaint) DrawMove(sv);
        }

        /// <summary>Keys that reach the scene view while moving (X / Y / Z, G / R come through the shortcuts when those are on).</summary>
        bool MoveKeyDown(Event e)
        {
            var k = e.keyCode;
            if (k == KeyCode.None) return false;
            moveCtrl = e.control;
            switch (k)
            {
                case KeyCode.Return:
                case KeyCode.KeypadEnter: ConfirmMove(); e.Use(); return true;
                case KeyCode.Escape: CancelMove(); e.Use(); return true;
                case KeyCode.Backspace: TypeKey('\b'); e.Use(); return false;
                case KeyCode.Minus:
                case KeyCode.KeypadMinus: TypeKey('-'); e.Use(); return false;
                case KeyCode.Period:
                case KeyCode.KeypadPeriod: TypeKey('.'); e.Use(); return false;
                case KeyCode.B: UnitBlocks = !UnitBlocks; ApplyMove(); Repaint(); e.Use(); return false;
                case KeyCode.X: AxisKey(0, e.shift); e.Use(); return false;
                case KeyCode.Y: AxisKey(1, e.shift); e.Use(); return false;
                case KeyCode.Z: AxisKey(2, e.shift); e.Use(); return false;
                case KeyCode.G: StartMove(MoveOp.Grab); e.Use(); return false;
                case KeyCode.R: StartMove(MoveOp.Rotate); e.Use(); return false;
                case KeyCode.LeftControl:
                case KeyCode.RightControl: ApplyMove(); return false;
            }
            if (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9) { TypeKey((char)('0' + (k - KeyCode.Alpha0))); e.Use(); }
            else if (k >= KeyCode.Keypad0 && k <= KeyCode.Keypad9) { TypeKey((char)('0' + (k - KeyCode.Keypad0))); e.Use(); }
            return false;
        }

        /// <summary>Puts the point where the mouse (or the typed number) says.</summary>
        void ApplyMove()
        {
            if (moveOp == MoveOp.None || !moveT || !setup || !moveView) return;
            var cam = moveView.camera;
            if (!cam) return;
            Vector3 camFwd = cam.transform.forward;
            Quaternion frame = MoveFrame;
            Vector3 axis = moveAxis >= 0 ? frame * AxisVector(moveAxis) : Vector3.zero;
            bool typed = PointMoveMath.TryParse(moveTyped, out float v);
            Vector3 p = moveStartPos;
            Quaternion r = moveStartRot;
            if (moveOp == MoveOp.Grab)
            {
                if (typed)
                    p += (moveAxis >= 0 && !movePlane ? axis : frame * Vector3.right) * v * MoveUnit;
                else
                {
                    var r0 = ScreenRay(cam, moveStartMouse);
                    var r1 = ScreenRay(cam, moveMouse);
                    Vector3 d = movePlane ? PointMoveMath.GrabDelta(r0, r1, moveStartPos, Vector3.zero, axis)
                                          : PointMoveMath.GrabDelta(r0, r1, moveStartPos, axis, camFwd);
                    // Ctrl steps (or, with block snapping on, moves freely)
                    bool snap = (SnapStep > 0f) != moveCtrl;
                    if (snap) d = PointMoveMath.SnapDelta(d, frame, SnapStep > 0f ? SnapStep : TankRigBuilder.BlockSize(setup) / 4f);
                    p += d;
                }
            }
            else
            {
                float angle;
                Vector3 about;
                if (typed)
                {
                    angle = v;
                    about = moveAxis >= 0 ? axis : -camFwd;
                }
                else
                {
                    Vector2 pivot = ScreenPoint(cam, moveStartPos);
                    angle = PointMoveMath.ScreenAngle(pivot, moveStartMouse, moveMouse);
                    // + on screen is clockwise: turn about the axis pointing at the viewer
                    about = moveAxis >= 0 ? (Vector3.Dot(axis, camFwd) > 0f ? -axis : axis) : -camFwd;
                    if (moveCtrl) angle = Mathf.Round(angle / 5f) * 5f;
                }
                r = Quaternion.AngleAxis(angle, about) * moveStartRot;
            }
            if (moveT.position != p || moveT.rotation != r)
            {
                moveT.SetPositionAndRotation(p, r);
                moveAfter?.Invoke();
            }
            moveView.Repaint();
        }

        // (the scene view's camera, so this works from a shortcut too, outside the scene GUI)
        static Ray ScreenRay(Camera cam, Vector2 gui)
        {
            Vector2 px = EditorGUIUtility.PointsToPixels(gui);
            px.y = cam.pixelHeight - px.y;
            return cam.ScreenPointToRay(px);
        }

        static Vector2 ScreenPoint(Camera cam, Vector3 world)
        {
            Vector3 s = cam.WorldToScreenPoint(world);
            return EditorGUIUtility.PixelsToPoints(new Vector2(s.x, cam.pixelHeight - s.y));
        }

        void DrawMove(SceneView sv)
        {
            var root = setup.transform;
            Quaternion frame = MoveFrame;
            float hs = HandleUtility.GetHandleSize(moveStartPos);
            // the axis (or the two of a plane) through where it started
            for (int i = 0; i < 3; i++)
            {
                bool on = moveAxis >= 0 && (movePlane ? i != moveAxis : i == moveAxis);
                if (!on) continue;
                Vector3 a = frame * AxisVector(i);
                Handles.color = AxisColor(i);
                Handles.DrawLine(moveStartPos - a * hs * 40f, moveStartPos + a * hs * 40f, 2f);
            }
            // where it was
            Handles.color = new Color(1f, 1f, 1f, 0.6f);
            Handles.DrawWireDisc(moveStartPos, sv.camera.transform.forward, hs * 0.08f);
            Handles.DrawDottedLine(moveStartPos, moveT.position, 3f);
            // where it points now
            Handles.color = Color.white;
            Handles.DrawLine(moveT.position, moveT.position + moveT.forward * hs * 0.9f, 2f);
            Handles.SphereHandleCap(0, moveT.position, Quaternion.identity, hs * 0.1f, EventType.Repaint);

            Handles.BeginGUI();
            if (moveOp == MoveOp.Rotate)
            {
                Vector2 pivot = ScreenPoint(sv.camera, moveStartPos);
                Handles.color = new Color(1f, 1f, 1f, 0.7f);
                Handles.DrawDottedLine(pivot, moveMouse, 3f);
            }
            string what = moveOp == MoveOp.Grab ? "移動" : "回転";
            string axisText = moveAxis < 0 ? (moveOp == MoveOp.Grab ? "自由（画面に沿って）" : "画面の奥行きの軸")
                : movePlane ? AxisName(moveAxis, moveLocal) + " 以外" : AxisName(moveAxis, moveLocal);
            string amount;
            if (moveOp == MoveOp.Grab)
            {
                Vector3 d = Quaternion.Inverse(root.rotation) * (moveT.position - moveStartPos) / MoveUnit;
                amount = $"左右 {d.x:+0.###;-0.###;0} / 高さ {d.y:+0.###;-0.###;0} / 前後 {d.z:+0.###;-0.###;0} {UnitName}";
            }
            else
            {
                Quaternion dq = moveT.rotation * Quaternion.Inverse(moveStartRot);
                dq.ToAngleAxis(out float ang, out _);
                amount = $"{Mathf.DeltaAngle(0f, ang):0.#}°";
            }
            string typedText = moveTyped.Length > 0 ? $"　入力: {moveTyped}{(moveOp == MoveOp.Grab ? " " + UnitName : "°")}" : "";
            string line1 = $"{what}　軸: {axisText}　{amount}{typedText}";
            string line2 = (moveOp == MoveOp.Grab
                    ? "X / Y / Z: 軸（2 回目は自分の向き）　Shift+X / Y / Z: その軸以外　数字: 値（" + UnitName + "、B で切替）"
                    : "X / Y / Z: 軸（2 回目は自分の向き）　数字: 角度")
                + "\nCtrl: 刻み　Shift: 微調整　Enter・左クリック: 決定　Esc・右クリック: 取り消し"
                + (moveOp == MoveOp.Grab ? "　R: 回転へ" : "　G: 移動へ");
            var style = EditorStyles.helpBox;
            var content = new GUIContent(line1 + "\n" + line2);
            float w = Mathf.Min(sv.position.width - 20f, 640f);
            float h = style.CalcHeight(content, w) + 4f;
            var rect = new Rect(10f, sv.position.height - h - 34f, w, h);
            GUI.Box(rect, content, style);
            Handles.EndGUI();
        }

        // ------------------------------------------------------------------ number fields

        /// <summary>Position (in blocks or metres, in the tank's frame) and direction of the target, as number fields.</summary>
        void TransformFields(Target target)
        {
            if (!MoveTransform(target, out var t, out var mirror, out var after)) return;
            var root = setup.transform;
            float unit = MoveUnit;
            Vector3 local = root.InverseTransformPoint(t.position) / unit;
            Vector3 euler = (Quaternion.Inverse(root.rotation) * t.rotation).eulerAngles;
            for (int i = 0; i < 3; i++) euler[i] = (float)Math.Round(Mathf.DeltaAngle(0f, euler[i]), 3);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                Vector3 nl = EditorGUILayout.Vector3Field(new GUIContent("位置", "戦車の向きで測ります。X = 左右（+ が右）、Y = 高さ、Z = 前後（+ が前）"), local);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(t, "ポイントの移動");
                    if (mirror) Undo.RecordObject(mirror, "ポイントの移動");
                    t.position = root.TransformPoint(nl * unit);
                    after?.Invoke();
                    SceneView.RepaintAll();
                }
                int u = EditorGUILayout.Popup(UnitBlocks ? 0 : 1, new[] { "ブロック", "m" }, GUILayout.Width(66f));
                if (u != (UnitBlocks ? 0 : 1)) UnitBlocks = u == 0;
            }
            EditorGUI.BeginChangeCheck();
            Vector3 ne = EditorGUILayout.Vector3Field(new GUIContent("向き（度）", "戦車に対する回転。X = 上下の傾き、Y = 左右の振り、Z = ひねり"), euler);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(t, "ポイントの回転");
                if (mirror) Undo.RecordObject(mirror, "ポイントの回転");
                t.rotation = root.rotation * Quaternion.Euler(ne);
                after?.Invoke();
                SceneView.RepaintAll();
            }
            if (focus.Is(target))
                EditorGUILayout.LabelField(" ", keysOn
                    ? "シーンビューで G = 移動、R = 回転（続けて X / Y / Z で軸、数字で値）"
                    : "シーンビューの矢印で動かせます", EditorStyles.miniLabel);
        }
    }
}
