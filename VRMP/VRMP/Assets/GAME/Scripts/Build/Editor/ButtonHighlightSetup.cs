// ButtonHighlightSetup.cs
// Editor menu tool: adds UIButtonHighlight to every UI Button in the open prefab or
// scene, so hover/press become clearly visible in the headset.
//
// Doing this by hand across ~17 buttons is slow and easy to get half-done; this makes
// it one click and repeatable after new buttons are added.
//
// Run via menu:  VRMP > Setup Button Highlights
//                VRMP > Remove Button Highlights

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace VRMP.Build.EditorTools
{
    public static class ButtonHighlightSetup
    {
        [MenuItem("VRMP/Setup Button Highlights")]
        public static void Setup()
        {
            var buttons = FindButtons(out string where);
            if (buttons == null) return;

            int added = 0, already = 0;
            foreach (var b in buttons)
            {
                if (b.GetComponent<UIButtonHighlight>() != null) { already++; continue; }

                Undo.AddComponent<UIButtonHighlight>(b.gameObject);
                EditorUtility.SetDirty(b.gameObject);
                added++;
            }

            MarkDirty();
            Debug.Log($"[VRMP] Button highlights: added {added}, already present {already} " +
                      $"({buttons.Length} buttons in {where}). Save the prefab/scene to keep this.");
        }

        [MenuItem("VRMP/Remove Button Highlights")]
        public static void Remove()
        {
            var buttons = FindButtons(out string where);
            if (buttons == null) return;

            int removed = 0;
            foreach (var b in buttons)
            {
                var h = b.GetComponent<UIButtonHighlight>();
                if (h == null) continue;
                Undo.DestroyObjectImmediate(h);
                removed++;
            }

            MarkDirty();
            Debug.Log($"[VRMP] Button highlights removed from {removed} button(s) in {where}.");
        }

        // Prefer the prefab being edited (the hand menus live in prefabs, not the scene);
        // fall back to the open scene.
        private static Button[] FindButtons(out string where)
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null)
            {
                where = $"prefab '{stage.prefabContentsRoot.name}'";
                return stage.prefabContentsRoot.GetComponentsInChildren<Button>(true);
            }

            where = "the open scene";
            var found = Object.FindObjectsByType<Button>(FindObjectsInactive.Include,
                                                        FindObjectsSortMode.None);
            if (found.Length == 0)
            {
                Debug.LogWarning("[VRMP] No UI Buttons found. Open the hand-menu prefab first " +
                                 "(e.g. '[ Hend menu ] Left'), then run this again.");
                return null;
            }
            return found;
        }

        private static void MarkDirty()
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null) EditorSceneManager.MarkSceneDirty(stage.scene);
            else EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        }
    }
}
