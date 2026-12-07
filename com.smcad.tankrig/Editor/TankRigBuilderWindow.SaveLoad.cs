using TankRig.Editor.SaveLoad;
using UnityEditor;
using UnityEngine;

namespace TankRig.Editor
{
    // saving / exporting the tank being built, and reading a saved one back (TankRig.Editor.SaveLoad)
    public partial class TankRigBuilderWindow
    {
        /// <summary>Under the finish button: save the tank into the project / write it to a file.</summary>
        void DrawLibraryRow()
        {
            string savedAs = TankRigLibrary.SavedPathOf(setup.gameObject);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(new GUIContent(savedAs != null ? "保存済み" : "未保存", savedAs ?? "まだプロジェクトに保存していません"), EditorStyles.miniLabel, GUILayout.Width(48f));
                if (GUILayout.Button(new GUIContent("プロジェクトに保存", "Assets/TankRig/Saved/<名前>/ にプレハブと設定（.tank.json）を保存します。保存済みなら同じプレハブを更新します"), EditorStyles.miniButtonLeft))
                {
                    string path = TankRigLibraryWindow.SaveWithMessage(setup.gameObject);
                    if (path != null) status = "保存しました: " + path;
                }
                if (GUILayout.Button(new GUIContent("ファイルに書き出す…", "戦車と使っているアセットを 1 つのファイル（.smctank）にまとめます"), EditorStyles.miniButtonMid))
                    TankRigLibraryWindow.ExportWithDialog(setup.gameObject);
                if (GUILayout.Button(new GUIContent("保存・読み込み…", "保存した戦車の一覧と、ファイルからの読み込み"), EditorStyles.miniButtonRight))
                    TankRigLibraryWindow.Open();
            }
        }

        /// <summary>On the start page: open a saved tank or a tank file instead of building a new one.</summary>
        void DrawLibraryStart()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("保存した戦車・ファイルから読み込む…", "保存した戦車をシーンに置くか、戦車のファイル（.smctank）を読み込みます。置いた戦車を選ぶと続きから組み立てられます")))
                    TankRigLibraryWindow.Open();
            }
        }
    }
}
