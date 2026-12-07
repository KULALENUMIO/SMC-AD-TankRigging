using UnityEditor;
using UnityEditor.Timeline;
using UnityEngine;
using UnityEngine.Timeline;

namespace TankRig.Cinematics.Editor
{
    /// <summary>The fire marker's inspector: only what its kind uses, in the order you decide it.</summary>
    [CustomEditor(typeof(TankFireMarker)), CanEditMultipleObjects]
    class TankFireMarkerInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var action = serializedObject.FindProperty(nameof(TankFireMarker.action));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Time"), new GUIContent("時刻（秒）"));
            EditorGUILayout.PropertyField(action, new GUIContent("すること"));
            switch ((TankFireMarker.Action)action.enumValueIndex)
            {
                case TankFireMarker.Action.MainGun:
                {
                    EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TankFireMarker.recoil)), new GUIContent("反動"));
                    EditorGUILayout.Space(4);
                    EditorGUILayout.LabelField("当たった戦車で", EditorStyles.miniBoldLabel);
                    var result = serializedObject.FindProperty(nameof(TankFireMarker.result));
                    EditorGUILayout.PropertyField(result, new GUIContent("命中の結果"));
                    if ((HitResult)result.enumValueIndex == HitResult.Penetrated)
                    {
                        var kill = serializedObject.FindProperty(nameof(TankFireMarker.kill));
                        EditorGUILayout.PropertyField(kill, new GUIContent("撃破"));
                        if (kill.intValue != (int)KillChoice.None)
                        {
                            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TankFireMarker.killDelay)), new GUIContent("当たってから（秒）"));
                            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TankFireMarker.seed)), new GUIContent("乱数の種"));
                        }
                    }
                    EditorGUILayout.HelpBox(Help((HitResult)result.enumValueIndex, (KillChoice)serializedObject.FindProperty(nameof(TankFireMarker.kill)).intValue), MessageType.None);
                    break;
                }
                case TankFireMarker.Action.MachineGunBurst:
                    EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TankFireMarker.duration)), new GUIContent("連射の長さ（秒）"));
                    break;
            }
            serializedObject.ApplyModifiedProperties();
        }

        static string Help(HitResult r, KillChoice k)
        {
            switch (r)
            {
                case HitResult.Ricochet: return "この弾が最初に当たった戦車で、はじかれます（火花が飛ぶだけ）。";
                case HitResult.Stopped: return "この弾が最初に当たった戦車で、装甲に止められます（穴は開かない）。";
                case HitResult.Penetrated:
                    return k == KillChoice.None
                        ? "この弾が最初に当たった戦車を貫通します（撃破はしない）。撃破も起こすなら「撃破」を選びます。"
                        : "この弾が最初に当たった戦車を貫通して撃破します。撃破された戦車は撃つのをやめ、ライトが消え、テイクの道筋に沿って惰性で止まります。";
                default:
                    return "命中の結果はゲームの判定のままです（当たった面と角度で決まる）。手で決めるなら「命中の結果」を選びます。\n" +
                           "当たる相手は弾道で決まります。地面や建物に先に当たると結果は起きません（コンソールに出ます）。";
            }
        }
    }

    [CustomEditor(typeof(TankKillMarker)), CanEditMultipleObjects]
    class TankKillMarkerInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Time"), new GUIContent("時刻（秒）"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TankKillMarker.level)), new GUIContent("撃破のされ方"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TankKillMarker.seed)), new GUIContent("乱数の種"));
            EditorGUILayout.HelpBox("このトラックの戦車がこの時刻に撃破されます（画面に映らない一撃・地雷などに）。撃つのをやめ、ライトが消え、テイクの道筋に沿って惰性で止まります。\n" +
                                    "画面の中の戦車に撃たせて撃破するなら、撃つ側の「戦車: 発砲・ライト」マーカーで 命中の結果 = 貫通、撃破 を選びます。", MessageType.None);
            serializedObject.ApplyModifiedProperties();
        }
    }

    /// <summary>On the timeline: a hover text that says what the marker does, and a colour bar under the scripted ones.</summary>
    [CustomTimelineEditor(typeof(TankFireMarker))]
    class TankFireMarkerTimeline : MarkerEditor
    {
        public override MarkerDrawOptions GetMarkerOptions(IMarker marker)
        {
            var o = base.GetMarkerOptions(marker);
            if (marker is TankFireMarker m) o.tooltip = CinematicsEditor.Describe(m);
            return o;
        }

        public override void DrawOverlay(IMarker marker, MarkerUIStates uiState, MarkerOverlayRegion region)
        {
            if (!(marker is TankFireMarker m) || m.action != TankFireMarker.Action.MainGun || m.result == HitResult.Auto) return;
            Bar(region, m.Plan.Kills ? KillColour : m.result == HitResult.Penetrated ? PenColour : PlainColour);
        }

        internal static readonly Color KillColour = new Color(0.9f, 0.25f, 0.15f), PenColour = new Color(0.95f, 0.65f, 0.15f), PlainColour = new Color(0.6f, 0.7f, 0.8f);

        internal static void Bar(MarkerOverlayRegion region, Color c)
        {
            var r = region.markerRegion;
            EditorGUI.DrawRect(new Rect(r.x - 1f, r.yMax - 3f, r.width + 2f, 3f), c);
        }
    }

    [CustomTimelineEditor(typeof(TankKillMarker))]
    class TankKillMarkerTimeline : MarkerEditor
    {
        public override MarkerDrawOptions GetMarkerOptions(IMarker marker)
        {
            var o = base.GetMarkerOptions(marker);
            if (marker is TankKillMarker k) o.tooltip = CinematicsEditor.Describe(k);
            return o;
        }

        public override void DrawOverlay(IMarker marker, MarkerUIStates uiState, MarkerOverlayRegion region) =>
            TankFireMarkerTimeline.Bar(region, TankFireMarkerTimeline.KillColour);
    }
}
