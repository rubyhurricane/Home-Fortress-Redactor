// SelectedOutlineSetup.cs
// Editor menu tool: gives every button that can say it is selected (ISelectedState) the
// orange "selected" frame — a SelectedOutline component and a "Selected Frame" child
// Image wearing the matching selected_* sprite from palet_UI_SELECTED.png.
//
// Run via menu: Tools > HomeFortress > Setup Selected Outlines — on the open prefab, or
// the open scene when no prefab is open. Repeatable: buttons that already have a
// SelectedOutline are skipped, so after adding new buttons just run it again.
//
// The frame is sized here, once, rather than at runtime: it is the button rect grown by
// SelectedFrameBaker.Pad atlas pixels on every side, converted through the button's own
// 9-slice scale (sprite PPU over canvas reference PPU, times the pixels-per-unit
// multiplier), and sliced with that same multiplier — so its corners sit exactly round
// the button's corners whatever size the button is stretched to.

using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Build.EditorTools
{
    public static class SelectedOutlineSetup
    {
        private const string FrameObjectName = "Selected Frame";

        [MenuItem("Tools/HomeFortress/Setup Selected Outlines")]
        public static void SetupOpen()
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            int added = 0;

            if (stage != null)
            {
                added = Setup(stage.prefabContentsRoot, undo: true);
                if (added > 0) EditorSceneManager.MarkSceneDirty(stage.scene);
            }
            else
            {
                var scene = EditorSceneManager.GetActiveScene();
                foreach (var root in scene.GetRootGameObjects()) added += Setup(root, undo: true);
                if (added > 0) EditorSceneManager.MarkSceneDirty(scene);
            }

            Debug.Log($"[SelectedOutlineSetup] Added the selected frame to {added} button(s).");
        }

        /// <summary>Add frames under <paramref name="root"/>; returns how many were added.</summary>
        public static int Setup(GameObject root, bool undo)
        {
            var frames = new Dictionary<string, Sprite>();
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(SelectedFrameBaker.OutputPath))
                if (o is Sprite s) frames[s.name] = s;

            if (frames.Count == 0)
            {
                Debug.LogError($"[SelectedOutlineSetup] No frames in {SelectedFrameBaker.OutputPath} — " +
                               "run Tools > HomeFortress > Bake Selected Frames first.");
                return 0;
            }

            int added = 0;
            foreach (var button in root.GetComponentsInChildren<Button>(true))
            {
                if (button.GetComponent<ISelectedState>() == null) continue;
                if (button.GetComponent<SelectedOutline>() != null) continue;

                var image = button.GetComponent<Image>();
                if (image == null || image.sprite == null ||
                    !frames.TryGetValue(SelectedFrameBaker.FrameName(image.sprite.name), out var frameSprite))
                {
                    Debug.LogWarning($"[SelectedOutlineSetup] '{button.name}': no frame for background " +
                                     $"'{(image != null && image.sprite != null ? image.sprite.name : "none")}'. " +
                                     "Add it to SelectedFrameBaker.Sources and re-bake.", button);
                    continue;
                }

                var frame = new GameObject(FrameObjectName, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                if (undo) Undo.RegisterCreatedObjectUndo(frame, "Setup Selected Outlines");
                frame.layer = button.gameObject.layer;

                var rt = (RectTransform)frame.transform;
                rt.SetParent(button.transform, false);

                // Behind the icon and the label, in front of the button's own background.
                rt.SetAsFirstSibling();

                float pxToUnits = 1f / (image.pixelsPerUnit * image.pixelsPerUnitMultiplier);
                float grow = SelectedFrameBaker.Pad * pxToUnits;
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.offsetMin = new Vector2(-grow, -grow);
                rt.offsetMax = new Vector2(grow, grow);

                var img = frame.GetComponent<Image>();
                img.sprite = frameSprite;
                img.type = Image.Type.Sliced;
                img.fillCenter = false;
                img.pixelsPerUnitMultiplier = image.pixelsPerUnitMultiplier;
                img.raycastTarget = false;   // never steal the button's own clicks

                frame.SetActive(false);

                var outline = undo
                    ? Undo.AddComponent<SelectedOutline>(button.gameObject)
                    : button.gameObject.AddComponent<SelectedOutline>();
                var so = new SerializedObject(outline);
                so.FindProperty("_frame").objectReferenceValue = frame;
                so.ApplyModifiedPropertiesWithoutUndo();

                added++;
            }

            return added;
        }
    }
}
