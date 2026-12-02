// RadialDebugSetup.cs
// Creates the Scene-view rig for tuning VRMP/LitRadial materials without a headset.
//
// WHY A MENU ITEM
// RaycastDecorHighlight spawns itself at runtime, but [RuntimeInitializeOnLoadMethod]
// does not run in Edit Mode — so in the Scene view there is nothing publishing a hit,
// and the disc cannot be seen while tuning radius, softness and colours. This drops a
// configured instance into the open scene, with its debug point already switched on and
// parked in front of the Scene camera so it lands somewhere visible instead of at the
// world origin.
//
//   Menu: Tools ▸ VRMP ▸ Create Radial Debug Point
//
// Delete the object when finished; nothing depends on it existing.

using UnityEditor;
using UnityEngine;
using VRMP.Build;

namespace VRMP.Build.EditorTools
{
    internal static class RadialDebugSetup
    {
        [MenuItem("Tools/VRMP/Create Radial Debug Point")]
        private static void Create()
        {
            var existing = Object.FindAnyObjectByType<RaycastDecorHighlight>();
            if (existing != null)
            {
                // Don't add a second publisher — two would fight over the same globals and
                // whichever ran last each frame would win, which looks like flicker.
                Selection.activeGameObject = existing.gameObject;
                EditorGUIUtility.PingObject(existing);
                Debug.Log("[Radial] A RaycastDecorHighlight already exists in the scene; " +
                          "selected it instead of adding another. Tick 'Use Debug Point' " +
                          "on it to drive the disc from the Scene view.", existing);
                return;
            }

            var go = new GameObject("Radial Debug Point");
            var comp = go.AddComponent<RaycastDecorHighlight>();

            // Park it in front of the Scene camera. Dropping it at the origin is the single
            // most common way this kind of helper gets written off as broken — it is often
            // inside the floor or far off screen.
            var view = SceneView.lastActiveSceneView;
            if (view != null && view.camera != null)
            {
                Transform cam = view.camera.transform;
                go.transform.position = cam.position + cam.forward * 2f;
            }

            // Turn the debug path on via SerializedObject: the fields are private and
            // [SerializeField], so this is the supported way to set them from the Editor
            // and it registers properly with Undo.
            var so = new SerializedObject(comp);
            var useDebug = so.FindProperty("_useDebugPoint");
            if (useDebug != null) useDebug.boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            Undo.RegisterCreatedObjectUndo(go, "Create Radial Debug Point");
            Selection.activeGameObject = go;

            // Frame it so the gizmo is on screen immediately.
            if (view != null) view.FrameSelected();

            Debug.Log("[Radial] Created 'Radial Debug Point'. Move it in the Scene view to " +
                      "position the disc; the wire sphere shows the radius. Untick " +
                      "'Use Debug Point' (or delete the object) to return to hand control.",
                      go);
        }
    }
}
