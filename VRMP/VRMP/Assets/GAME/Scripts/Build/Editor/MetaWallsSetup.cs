// MetaWallsSetup.cs
// Makes the Quest build ignore Meta's room walls (Space Setup / boundary).
//
// Why this exists
// ---------------
// Two OpenXR features on the Android tab decide whether Meta's walls touch the game:
//
//   * "Meta Quest: Planes" (ARPlaneFeature) turns on XR_FB_scene & co. and makes the
//     meta-openxr manifest hook add com.oculus.permission.USE_SCENE. That ties the app to
//     the Space Setup room (about 10x10 m) whatever the boundary toggle in Meta's settings
//     says. Nothing in the game reads planes: there is no ARPlaneManager anywhere, so the
//     feature only costs us the walls.
//   * "Meta Quest: Boundary Visibility" with "Suppress Visibility" asks the runtime, right
//     after XR starts, to hide the boundary. That is allowed only while passthrough is
//     rendered, which in this game is always the case. It adds BOUNDARY_VISIBILITY to the
//     manifest by itself; no runtime code is needed.
//
// In mixed reality the walls are pointless anyway: the player sees the real ones.
// PICO is unaffected: neither extension exists there, so both features switch themselves
// off in OnInstanceCreate (both are optional, the loader does not fail).
//
// Do not re-enable Planes from the Meta feature set or a "Fix All" button until something
// in the game actually consumes planes.
//
// Batchmode (Editor must be closed):
//   Unity.exe -batchmode -quit -projectPath <proj> \
//             -executeMethod VRMP.Build.EditorTools.MetaWallsSetup.Apply -logFile <log>

using UnityEditor;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Meta;

namespace VRMP.Build.EditorTools
{
    public static class MetaWallsSetup
    {
        private const string MenuPath = "VRMP/Cross-vendor XR/Ignore Meta walls (Space Setup + boundary)";

        [MenuItem(MenuPath, priority = 110)]
        public static void Apply()
        {
            OpenXRSettings settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (settings == null)
            {
                Debug.LogError("[VRMP] Meta walls: no OpenXR settings for Android.");
                return;
            }

            var planes = settings.GetFeature<ARPlaneFeature>();
            var boundary = settings.GetFeature<BoundaryVisibilityFeature>();
            if (planes == null || boundary == null)
            {
                Debug.LogError($"[VRMP] Meta walls: feature missing (planes={planes != null}, boundary={boundary != null}).");
                return;
            }

            planes.enabled = false;
            boundary.enabled = true;

            // m_SuppressVisibility is private and has no public setter.
            var so = new SerializedObject(boundary);
            so.FindProperty("m_SuppressVisibility").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(planes);
            EditorUtility.SetDirty(boundary);
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();

            Debug.Log($"[VRMP] Meta walls ignored: Planes={planes.enabled}, " +
                      $"BoundaryVisibility={boundary.enabled}, SuppressVisibility={IsSuppressing(boundary)}.");
        }

        [MenuItem(MenuPath, validate = true)]
        private static bool ApplyValidate()
        {
            OpenXRSettings settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (settings == null) return false;
            var planes = settings.GetFeature<ARPlaneFeature>();
            var boundary = settings.GetFeature<BoundaryVisibilityFeature>();
            if (planes == null || boundary == null) return false;
            return planes.enabled || !boundary.enabled || !IsSuppressing(boundary);
        }

        private static bool IsSuppressing(BoundaryVisibilityFeature boundary) =>
            new SerializedObject(boundary).FindProperty("m_SuppressVisibility").boolValue;
    }
}
