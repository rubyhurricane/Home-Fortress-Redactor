// PhysicalButtonSetup.cs
// Editor menu tools for the physical-button feature. Everything here is scene/asset
// wiring that cannot be done from a text edit — layers live in TagManager.asset and
// fingertips have to be parented to specific bones of the hand rig, and neither of
// those files may be hand-edited (see CLAUDE.md).
//
// Menu:
//   VRMP > Physical Buttons > Add FingerTip Layer
//   VRMP > Physical Buttons > Add Finger Tips To Hands
//   VRMP > Physical Buttons > Create Button (at scene view)

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRMP.Build.Physical;
using VRMP.DebugTools;

namespace VRMP.Build.EditorTools
{
    public static class PhysicalButtonSetup
    {
        public const string LayerName = "FingerTip";

        // --- Layer ------------------------------------------------------------------

        [MenuItem("VRMP/Physical Buttons/Add FingerTip Layer")]
        public static void AddLayer()
        {
            if (LayerMask.NameToLayer(LayerName) >= 0)
            {
                Debug.Log($"[VRMP] Layer '{LayerName}' already exists.");
                return;
            }

            var asset = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
            if (asset == null || asset.Length == 0)
            {
                Debug.LogError("[VRMP] Could not open TagManager.asset.");
                return;
            }

            var tagManager = new SerializedObject(asset[0]);
            var layers = tagManager.FindProperty("layers");

            // 0-7 are Unity's builtins and must not be touched.
            for (int i = 8; i < layers.arraySize; i++)
            {
                var slot = layers.GetArrayElementAtIndex(i);
                if (!string.IsNullOrEmpty(slot.stringValue)) continue;

                slot.stringValue = LayerName;
                tagManager.ApplyModifiedProperties();
                Debug.Log($"[VRMP] Added layer '{LayerName}' in slot {i}. Now clear that " +
                          "row in Project Settings > Physics so fingertips do not collide " +
                          "with the world.");
                return;
            }

            Debug.LogError("[VRMP] No free user layer slots.");
        }

        // --- Finger tips ------------------------------------------------------------

        [MenuItem("VRMP/Physical Buttons/Add Finger Tips To Hands")]
        public static void AddFingerTips()
        {
            int made = 0, already = 0, missing = 0;

            foreach (HandSide hand in new[] { HandSide.Left, HandSide.Right })
            {
                Transform distal = FindIndexDistal(hand);
                if (distal == null)
                {
                    Debug.LogWarning($"[VRMP] No Index_Distal bone found for the {hand} hand. " +
                                     "Open the scene containing the hand rig and run this again.");
                    missing++;
                    continue;
                }

                if (distal.GetComponentInChildren<FingerTip>() != null) { already++; continue; }

                var go = new GameObject("FingerTip");
                Undo.RegisterCreatedObjectUndo(go, "Create FingerTip");
                go.transform.SetParent(distal, false);

                // Along the bone's local +Y: in this rig every bone runs along its own Y
                // (the same fact HandPoseAnimator's axis tooltips document), so +Y from the
                // distal joint is toward the end of the finger. Nudge it in the Scene view
                // to sit on the pad of the fingertip.
                go.transform.localPosition = new Vector3(0f, 0.025f, 0f);

                int layer = LayerMask.NameToLayer(LayerName);
                if (layer >= 0) go.layer = layer;

                Undo.AddComponent<SphereCollider>(go);
                var tip = Undo.AddComponent<FingerTip>(go);

                var so = new SerializedObject(tip);
                so.FindProperty("_hand").enumValueIndex = (int)hand;
                so.ApplyModifiedProperties();

                made++;
            }

            MarkDirty();
            Debug.Log($"[VRMP] Finger tips: created {made}, already present {already}, " +
                      $"hands not found {missing}. Nudge each tip onto the finger pad, " +
                      "then save the scene/prefab.");
        }

        /// <summary>
        /// Find the distal joint of the index finger, by the same naming convention
        /// HandPoseAnimator uses ("Index_Distal.R", separators ignored).
        /// </summary>
        private static Transform FindIndexDistal(HandSide hand)
        {
            string side = hand == HandSide.Left ? "l" : "r";

            foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include,
                                                                  FindObjectsSortMode.None))
            {
                string n = t.name.ToLowerInvariant()
                                 .Replace("_", "").Replace(".", "")
                                 .Replace(" ", "").Replace("-", "");

                if (!n.Contains("index") || !n.Contains("distal")) continue;
                if (n.EndsWith("end")) continue;                       // Blender leaf bone
                if (n.Length == 0 || n[n.Length - 1].ToString() != side) continue;

                return t;
            }
            return null;
        }

        // --- Button prototype -------------------------------------------------------

        [MenuItem("VRMP/Physical Buttons/Create Button (at scene view)")]
        public static void CreateButton()
        {
            // Housing: the fixed part the cap sinks into.
            var root = new GameObject("PhysicalButton");
            Undo.RegisterCreatedObjectUndo(root, "Create Physical Button");

            var housing = GameObject.CreatePrimitive(PrimitiveType.Cube);
            housing.name = "Housing";
            housing.transform.SetParent(root.transform, false);
            housing.transform.localScale = new Vector3(0.07f, 0.07f, 0.02f);
            housing.transform.localPosition = new Vector3(0f, 0f, 0.011f);
            Object.DestroyImmediate(housing.GetComponent<Collider>());

            // Cap: the part that moves. Its collider is removed too — the press is a
            // distance test, and a collider here would only invite something to push it.
            var cap = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cap.name = "Cap";
            cap.transform.SetParent(root.transform, false);
            cap.transform.localScale = new Vector3(0.055f, 0.055f, 0.012f);
            cap.transform.localPosition = Vector3.zero;
            Object.DestroyImmediate(cap.GetComponent<Collider>());

            var button = Undo.AddComponent<PhysicalButton>(root);
            var so = new SerializedObject(button);
            so.FindProperty("_cap").objectReferenceValue = cap.transform;
            so.FindProperty("_faceHalfSize").vector2Value = new Vector2(0.0275f, 0.0275f);
            so.ApplyModifiedProperties();

            // Drop it in front of the scene camera so it is not created off-screen.
            var view = SceneView.lastActiveSceneView;
            if (view != null)
            {
                root.transform.position = view.camera.transform.position +
                                          view.camera.transform.forward * 0.6f;
                root.transform.rotation = Quaternion.LookRotation(-view.camera.transform.forward);
            }

            Selection.activeGameObject = root;
            MarkDirty();
            Debug.Log("[VRMP] Created a physical button. Add PhysicalButtonRelay and point " +
                      "it at an existing UI Button to give it an action.");
        }

        private static void MarkDirty()
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null)
                EditorSceneManager.MarkSceneDirty(stage.scene);
            else
                EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        }
    }
}
