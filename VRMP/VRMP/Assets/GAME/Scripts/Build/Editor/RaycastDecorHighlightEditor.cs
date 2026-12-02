// RaycastDecorHighlightEditor.cs
// Inspector for RaycastDecorHighlight, adding a live read-out of what is actually being
// published to the shaders.
//
// WHY: the globals this component writes are invisible — if the disc does not appear
// there is no way to tell whether the driver is publishing a hit at zero strength, or
// publishing nothing at all, or publishing fine and the *material* is misconfigured.
// The read-out separates those three cases at a glance, which is otherwise a guessing
// game between two systems.

using UnityEditor;
using UnityEngine;
using VRMP.Build;

namespace VRMP.Build.EditorTools
{
    [CustomEditor(typeof(RaycastDecorHighlight))]
    internal class RaycastDecorHighlightEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            var comp = (RaycastDecorHighlight)target;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Published To Shaders", EditorStyles.boldLabel);

            if (comp.IsUsingDebugPoint)
            {
                EditorGUILayout.HelpBox(
                    "Debug Point is ON — the disc follows the transform above and the hands " +
                    "are ignored. Untick it before playing normally.",
                    MessageType.Info);
            }
            else if (!Application.isPlaying)
            {
                EditorGUILayout.HelpBox(
                    "Not playing and Debug Point is off, so nothing is published and no disc " +
                    "is visible. Tick 'Use Debug Point' to tune materials in the Scene view.",
                    MessageType.None);
            }

            using (new EditorGUI.DisabledScope(true))
            {
                DrawSlot("Slot 0 (left / debug)", comp.GetPublishedHit(0));
                DrawSlot("Slot 1 (right)", comp.GetPublishedHit(1));

                Vector4 glow = comp.GetPublishedPlayerGlow();
                EditorGUILayout.LabelField(
                    "Player glow",
                    glow.w > 0f
                        ? $"strength {comp.PlayerGlowStrength:0.00}  " +
                          $"at ({glow.x:0.00}, {glow.y:0.00}, {glow.z:0.00})"
                        : "inactive");
            }

            // Values change every frame while playing, and while dragging the debug point;
            // without this the read-out would sit stale until the Inspector repainted for
            // some other reason.
            if (Application.isPlaying || comp.IsUsingDebugPoint)
                Repaint();
        }

        private static void DrawSlot(string label, Vector4 hit)
        {
            // w is the strength the shader multiplies its coverage by — the single most
            // useful number here, so it is spelled out rather than left as a vector member.
            EditorGUILayout.LabelField(
                label,
                hit.w > 0f
                    ? $"strength {hit.w:0.00}  at ({hit.x:0.00}, {hit.y:0.00}, {hit.z:0.00})"
                    : "inactive");
        }
    }
}
