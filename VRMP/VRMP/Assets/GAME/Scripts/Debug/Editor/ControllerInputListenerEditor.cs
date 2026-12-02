// ControllerInputListenerEditor.cs
// Adds an "Auto-Fill References For <Hand>" button to the ControllerInputListener
// inspector. It locates the XRI Default Input Actions asset and assigns the
// InputActionReference sub-assets matching the selected hand.

using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VRMP.DebugTools.EditorTools
{
    [CustomEditor(typeof(ControllerInputListener))]
    public class ControllerInputListenerEditor : Editor
    {
        // field name -> "Map Name :: Action Name" (with {hand} placeholder)
        private static readonly (string field, string map, string action)[] Mapping =
        {
            ("_trigger",         "XRI {0} Interaction", "Activate Value"),
            ("_grip",            "XRI {0} Interaction", "Select Value"),
            ("_thumbstick",      "XRI {0} Locomotion",  "Move"),
            ("_thumbstickClick", "XRI {0}",             "Thumbstick Clicked"),
            ("_primaryButton",   "XRI {0}",             "Primary Button"),
            ("_secondaryButton", "XRI {0}",             "Secondary Button"),
            ("_menuButton",      "XRI {0}",             "Menu Button"),
        };

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            var listener = (ControllerInputListener)target;
            EditorGUILayout.Space();

            // XRI maps are named "XRI LeftHand" / "XRI RightHand".
            string handName = listener.Hand.ToString() + "Hand"; // "LeftHand" / "RightHand"
            if (GUILayout.Button($"Auto-Fill References For {listener.Hand} Hand"))
                AutoFill(handName);
        }

        private void AutoFill(string handName)
        {
            var asset = FindInputActionAsset();
            if (asset == null)
            {
                EditorUtility.DisplayDialog("Auto-Fill",
                    "Could not find 'XRI Default Input Actions' asset in the project.", "OK");
                return;
            }

            // Index all InputActionReference sub-assets of the asset by "map/action".
            var refs = new System.Collections.Generic.Dictionary<string, InputActionReference>();
            string assetPath = AssetDatabase.GetAssetPath(asset);
            foreach (var sub in AssetDatabase.LoadAllAssetsAtPath(assetPath))
            {
                if (sub is InputActionReference r && r.action != null && r.action.actionMap != null)
                    refs[$"{r.action.actionMap.name}/{r.action.name}"] = r;
            }

            int filled = 0;
            serializedObject.Update();
            foreach (var (field, mapFmt, action) in Mapping)
            {
                string key = $"{string.Format(mapFmt, handName)}/{action}";
                if (refs.TryGetValue(key, out var reference))
                {
                    var prop = serializedObject.FindProperty(field);
                    if (prop != null) { prop.objectReferenceValue = reference; filled++; }
                }
                else
                {
                    Debug.LogWarning($"[VRMP] Auto-Fill: action not found '{key}'.");
                }
            }
            serializedObject.ApplyModifiedProperties();

            Debug.Log($"[VRMP] Auto-Fill: assigned {filled}/{Mapping.Length} references for {handName} hand.");
        }

        private static InputActionAsset FindInputActionAsset()
        {
            // Prefer the XRI default by name; fall back to the first one found.
            foreach (var guid in AssetDatabase.FindAssets("t:InputActionAsset"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.Contains("XRI Default Input Actions"))
                    return AssetDatabase.LoadAssetAtPath<InputActionAsset>(path);
            }
            var any = AssetDatabase.FindAssets("t:InputActionAsset");
            return any.Length > 0
                ? AssetDatabase.LoadAssetAtPath<InputActionAsset>(AssetDatabase.GUIDToAssetPath(any[0]))
                : null;
        }
    }
}
