// CrossVendorXRSetup.cs
// Lets a single Android build carry BOTH Meta Quest and PICO controller profiles.
//
// Why this exists
// ---------------
// PICO's own OpenXR feature (PICOFeature, "PICO Support") ships a build-BLOCKING
// validation rule: "Only the PICO Touch Interaction Profile is supported right now."
// Its predicate is
//
//     return touchFeatureEnabled && !otherInteractionFeatureEnabled;
//
// i.e. it demands a PICO profile AND no other vendor's profile. With Meta's
// Oculus Touch / Quest Touch Pro profiles enabled the rule fails and the build stops.
// Worse, its own "Fix" does
//
//     feature.enabled = (feature is PICONeo3ControllerProfile || feature is PICO4ControllerProfile);
//
// which DISABLES every Meta profile — silently breaking Quest. Never press that Fix.
//
// Why ignoring the rule is safe
// -----------------------------
// OpenXR is designed for several interaction profiles to coexist; the runtime picks the
// one its hardware advertises. The two vendors register DIFFERENT profile paths:
//
//     Meta  -> /interaction_profiles/oculus/touch_controller
//     PICO  -> /interaction_profiles/bytedance/pico4_controller
//
// and both expose the SAME generic usages (Trigger, GripButton, Primary2DAxis, ...).
// Our bindings in Assets/GAME/XRI/XRI Default Input Actions.inputactions are written
// against those generic usages (<XRController>{LeftHand}/{Trigger} etc.), never against a
// concrete device, so Quest and PICO 4 both resolve without per-device binding work.
//
// The PICO restriction is therefore a vendor precaution, not an OpenXR limitation.
//
// NOT YET VERIFIED ON HARDWARE: no PICO 4 available at the time of writing. If PICO
// controllers misbehave on device, the fallback is per-platform build profiles that
// toggle the profile sets — see README_CrossVendor notes in the commit message.
//
// What this tool does
// -------------------
// "Ignore build errors" in the XR Project Validation window is an EditorPrefs flag
// (XRProjectValidation.BuildValidationIgnoreBuildErrors), i.e. per-machine and NOT
// committed to git. So every machine building this project has to set it once. This menu
// item makes that explicit and self-documenting instead of relying on someone
// remembering a checkbox.

using UnityEditor;
using UnityEngine;

namespace VRMP.Build.EditorTools
{
    public static class CrossVendorXRSetup
    {
        // Key owned by com.unity.xr.core-utils (ProjectValidationDrawer).
        private const string IgnoreBuildErrorsPref = "XRProjectValidation.BuildValidationIgnoreBuildErrors";

        [MenuItem("VRMP/Cross-vendor XR/Allow Quest + PICO in one build", priority = 100)]
        public static void AllowBothVendors()
        {
            EditorPrefs.SetBool(IgnoreBuildErrorsPref, true);
            Debug.Log("[VRMP] Cross-vendor XR: build-blocking validation errors are now ignored " +
                      "on this machine, so Meta and PICO controller profiles can ship together. " +
                      "Re-check XR Project Validation manually — real issues are muted too.");
        }

        [MenuItem("VRMP/Cross-vendor XR/Restore strict validation", priority = 101)]
        public static void RestoreStrictValidation()
        {
            EditorPrefs.SetBool(IgnoreBuildErrorsPref, false);
            Debug.Log("[VRMP] Cross-vendor XR: strict build validation restored. A build with both " +
                      "Meta and PICO profiles enabled will now be blocked by PICO's rule.");
        }

        [MenuItem("VRMP/Cross-vendor XR/Allow Quest + PICO in one build", validate = true)]
        private static bool AllowBothVendorsValidate() =>
            !EditorPrefs.GetBool(IgnoreBuildErrorsPref, false);

        [MenuItem("VRMP/Cross-vendor XR/Restore strict validation", validate = true)]
        private static bool RestoreStrictValidationValidate() =>
            EditorPrefs.GetBool(IgnoreBuildErrorsPref, false);
    }
}
