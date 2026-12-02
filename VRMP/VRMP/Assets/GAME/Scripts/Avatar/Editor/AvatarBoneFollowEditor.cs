// AvatarBoneFollowEditor.cs
// Adds an "Auto-bind now" button to AvatarBoneFollow.
//
// Auto-bind runs on Start, which is fine at runtime but leaves the inspector showing an
// empty list until you press Play — so there is no way to confirm the bones were found
// before building. This runs the same pass in the editor and writes the result into the
// prefab, so what you see in the list is what will be driven.

using UnityEditor;
using UnityEngine;

namespace VRMP.Avatar.EditorTools
{
    [CustomEditor(typeof(AvatarBoneFollow))]
    public class AvatarBoneFollowEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            var follow = (AvatarBoneFollow)target;

            EditorGUILayout.Space();

            if (GUILayout.Button("Auto-bind now"))
            {
                // Undo before the change, so one Ctrl+Z puts the list back.
                Undo.RecordObject(follow, "Auto-bind avatar bones");
                follow.AutoBind();
                EditorUtility.SetDirty(follow);

                if (PrefabUtility.IsPartOfPrefabInstance(follow))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(follow);
            }

            EditorGUILayout.HelpBox(follow.Report(), MessageType.None);
        }
    }
}
