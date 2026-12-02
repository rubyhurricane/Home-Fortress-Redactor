// HandPosePreview.cs
// Editor window for dialling in HandPoseAnimator's curl axes without a headset.
//
// WHY THIS EXISTS
// The thumb axis cannot be derived from the model file — it depends on how the rig's
// bones were oriented in Blender, and there are six plausible answers. Finding the right
// one by building an APK and putting on a headset is minutes per guess. This drives the
// same curl code from a slider so a wrong axis is obvious in the Scene view immediately.
//
// It does NOT require Play Mode: it calls the animator's preview entry point directly and
// pushes the result into the Scene view. Bones are restored when the window closes or
// preview is switched off, so nothing is left half-curled in the prefab.
//
// Window ▸ VRMP ▸ Hand Pose Preview

using UnityEditor;
using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Avatar.EditorTools
{
    public class HandPosePreview : EditorWindow
    {
        private HandPoseAnimator _left;
        private HandPoseAnimator _right;

        private float _grip;
        private float _trigger;
        private bool _previewing;

        [MenuItem("Window/VRMP/Hand Pose Preview")]
        private static void Open() =>
            GetWindow<HandPosePreview>("Hand Pose").minSize = new Vector2(320f, 260f);

        private void OnEnable() => AutoFind();
        private void OnDisable() => StopPreview();

        private void AutoFind()
        {
            foreach (var a in FindObjectsByType<HandPoseAnimator>(FindObjectsInactive.Include,
                                                                 FindObjectsSortMode.None))
            {
                if (a.PreviewHand == HandSide.Left) _left = a;
                else _right = a;
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.HelpBox(
                "Drag the sliders and watch the hands in the Scene view. No Play Mode and " +
                "no headset needed.\n\n" +
                "The thumb is right when it closes OVER the curled fingers — not out to " +
                "the side, and not sunk into the palm.",
                MessageType.Info);

            EditorGUILayout.Space();

            _left  = (HandPoseAnimator)EditorGUILayout.ObjectField("Left",  _left,  typeof(HandPoseAnimator), true);
            _right = (HandPoseAnimator)EditorGUILayout.ObjectField("Right", _right, typeof(HandPoseAnimator), true);

            if (GUILayout.Button("Find in scene")) AutoFind();

            if (GUILayout.Button("Diagnose (log what is visible)")) Diagnose();

            EditorGUILayout.Space();

            using (new EditorGUI.DisabledScope(_left == null && _right == null))
            {
                bool wants = EditorGUILayout.ToggleLeft("Preview", _previewing);
                if (wants != _previewing)
                {
                    if (wants) StartPreview();
                    else StopPreview();
                }

                using (new EditorGUI.DisabledScope(!_previewing))
                {
                    EditorGUI.BeginChangeCheck();
                    _grip    = EditorGUILayout.Slider("Grip (4 fingers)", _grip,    0f, 1f);
                    _trigger = EditorGUILayout.Slider("Trigger (index)",  _trigger, 0f, 1f);

                    EditorGUILayout.BeginHorizontal();
                    if (GUILayout.Button("Open"))  { _grip = 0f; _trigger = 0f; GUI.changed = true; }
                    if (GUILayout.Button("Fist"))  { _grip = 1f; _trigger = 1f; GUI.changed = true; }
                    if (GUILayout.Button("Point")) { _grip = 1f; _trigger = 0f; GUI.changed = true; }
                    EditorGUILayout.EndHorizontal();

                    if (EditorGUI.EndChangeCheck()) Push();
                }
            }

            if (_previewing)
            {
                EditorGUILayout.Space();
                ShowBoneCount("Left", _left);
                ShowBoneCount("Right", _right);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Thumb axis", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "In this rig every bone runs along its local Y, so Y is the bone's own " +
                "length: rotating around it spins the thumb like a drill. Only the two " +
                "perpendicular axes bend it.\n\n" +
                "Set Grip to 1 and try, in order:\n" +
                "(0,0,-1)   (0,0,1)   (-1,0,0)   (1,0,0)",
                MessageType.None);

            if (_previewing)
                EditorGUILayout.HelpBox("Bones are being posed. Untick Preview to restore.",
                                        MessageType.Warning);
        }

        /// <summary>
        /// Bone count is the one number that separates "the axis is wrong" from "the
        /// fingers were never found" — two failures that look identical in the Scene view.
        /// </summary>
        private static void ShowBoneCount(string label, HandPoseAnimator a)
        {
            if (a == null) return;

            int n = a.PreviewBoneCount;
            if (n == 15)
                EditorGUILayout.LabelField(label, "15/15 bones");
            else
                EditorGUILayout.HelpBox(
                    $"{label}: only {n}/15 finger bones resolved. Check that Rig Root points " +
                    $"at the model and that the FBX has Optimize Game Objects off.",
                    MessageType.Error);
        }

        /// <summary>
        /// Print what the bone search can actually see. Three failures look identical from
        /// the outside — the animators are in a different scene than the rig, the rig is
        /// not loaded at all, or the bone names differ from what the matcher expects — and
        /// this separates them instead of guessing.
        /// </summary>
        private void Diagnose()
        {
            var all = FindObjectsByType<Transform>(FindObjectsInactive.Include,
                                                   FindObjectsSortMode.None);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"[VRMP] Hand Pose diagnosis — {all.Length} transforms visible.");
            sb.AppendLine($"  Prefab stage: {(UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null ? "OPEN" : "no")}");

            int fingerish = 0;
            var samples = new System.Collections.Generic.List<string>();
            foreach (var t in all)
            {
                string n = t.name.ToLowerInvariant();
                if (n.Contains("thumb") || n.Contains("index") || n.Contains("middle") ||
                    n.Contains("ring") || n.Contains("little") || n.Contains("pinky"))
                {
                    fingerish++;
                    if (samples.Count < 12) samples.Add(t.name);
                }
            }

            sb.AppendLine($"  Finger-like transforms: {fingerish}");
            foreach (var s in samples) sb.AppendLine($"    {s}");

            if (fingerish == 0)
                sb.AppendLine("  -> The rig is NOT in the same scene/stage as this window. " +
                              "Open the object that holds the Bamiko model, or drag the " +
                              "model into the scene you are testing in.");

            Debug.Log(sb.ToString());
        }

        private void StartPreview()
        {
            _previewing = true;
            if (_left  != null) _left.BeginPreview();
            if (_right != null) _right.BeginPreview();
            Push();
        }

        private void StopPreview()
        {
            if (!_previewing) return;
            _previewing = false;
            if (_left  != null) _left.EndPreview();
            if (_right != null) _right.EndPreview();
            SceneView.RepaintAll();
        }

        private void Push()
        {
            if (_left  != null) _left.PreviewPose(_grip, _trigger);
            if (_right != null) _right.PreviewPose(_grip, _trigger);
            SceneView.RepaintAll();
        }
    }
}
