// XRUISetupTool.cs
// Editor menu tool: wires the XR UI Input Module in the scene to the XRI UI action
// references and switches it to Input System mode — so ray + trigger drives UI clicks.
//
// Run via menu:  VRMP > Setup XR UI Input Module

using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace VRMP.Build.EditorTools
{
    public static class XRUISetupTool
    {
        // XRUIInputModule serialized field  ->  "XRI UI/<action>"
        private static readonly (string field, string action)[] Mapping =
        {
            ("m_PointAction",       "Point"),
            ("m_LeftClickAction",   "Click"),
            ("m_MiddleClickAction", "MiddleClick"),
            ("m_RightClickAction",  "RightClick"),
            ("m_ScrollWheelAction", "ScrollWheel"),
            ("m_NavigateAction",    "Navigate"),
            ("m_SubmitAction",      "Submit"),
            ("m_CancelAction",      "Cancel"),
        };

        private const int InputSystemActionsEnumValue = 1; // ActiveInputMode.InputSystemActions

        [MenuItem("VRMP/Setup XR UI Input Module")]
        public static void Setup()
        {
            var module = Object.FindFirstObjectByType<XRUIInputModule>(FindObjectsInactive.Include);
            if (module == null)
            {
                EditorUtility.DisplayDialog("XR UI Setup",
                    "No XRUIInputModule found in the open scene.\nCreate an EventSystem with an XR UI Input Module first.", "OK");
                return;
            }

            var refs = LoadUIActionReferences();
            if (refs == null)
            {
                EditorUtility.DisplayDialog("XR UI Setup",
                    "Could not find the 'XRI UI' action map in 'XRI Default Input Actions'.\n" +
                    "Make sure 'Generate Action References' is enabled on that asset.", "OK");
                return;
            }

            var so = new SerializedObject(module);

            // Switch to Input System mode.
            var modeProp = so.FindProperty("m_ActiveInputMode");
            if (modeProp != null) modeProp.enumValueIndex = InputSystemActionsEnumValue;

            int filled = 0;
            foreach (var (field, action) in Mapping)
            {
                if (!refs.TryGetValue(action, out var reference)) continue;
                var prop = so.FindProperty(field);
                if (prop != null) { prop.objectReferenceValue = reference; filled++; }
            }

            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(module);

            Debug.Log($"[VRMP] XR UI Input Module configured: Input System mode + {filled}/{Mapping.Length} UI actions assigned.", module);
        }

        // action name -> InputActionReference, for the "XRI UI" map.
        private static System.Collections.Generic.Dictionary<string, InputActionReference> LoadUIActionReferences()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:InputActionAsset"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.Contains("XRI Default Input Actions")) continue;

                var dict = new System.Collections.Generic.Dictionary<string, InputActionReference>();
                foreach (var sub in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    if (sub is InputActionReference r && r.action != null &&
                        r.action.actionMap != null && r.action.actionMap.name == "XRI UI")
                    {
                        dict[r.action.name] = r;
                    }
                }
                return dict.Count > 0 ? dict : null;
            }
            return null;
        }
    }
}
