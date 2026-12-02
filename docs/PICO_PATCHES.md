# VRMP local patches to PICO OpenXR Plugin

**Upstream:** https://github.com/Pico-Developer/PICO-Unity-OpenXR-SDK — tag `release_1.4.0`
(package version `1.4.1`).

This package is **embedded** (vendored into `Packages/`) rather than referenced by git URL,
because a `Library/PackageCache/` copy is regenerated on every resolve and would silently
lose these edits. If you re-import or upgrade the SDK, **re-apply the patches below** or the
cross-vendor build breaks again.

The SDK itself is **not** in this repository (its license forbids redistribution) — install it
into `VRMP/VRMP/Packages/com.unity.xr.openxr.picoxr/` as described in [`SETUP.md`](SETUP.md),
then apply the patch below. After patching, mark each edit with a `// VRMP PATCH` comment so
it is easy to find on the next upgrade.

## Why: a single APK for Quest and PICO 4

The project targets both Meta Quest and PICO 4 from one codebase, via AR Foundation
(`ARSession` + `ARCameraManager`) with each vendor supplying an OpenXR provider. Gameplay
code contains no vendor-specific calls, and the input bindings in
`Assets/GAME/XRI/XRI Default Input Actions.inputactions` use generic usages
(`<XRController>{LeftHand}/{Trigger}`, `{GripButton}`, `{Primary2DAxis}`), never a concrete
device — so both headsets resolve the same actions.

## Patch 1 — `Runtime/PICOFeature.cs`: validation rule no longer blocks the build

Upstream shipped a **build-blocking** (`error = true`) validation rule:

> "Only the PICO Touch Interaction Profile is supported right now."

with the predicate

```csharp
return touchFeatureEnabled && !otherInteractionFeatureEnabled;
```

It demands a PICO profile **and no other vendor's profile**. With Meta's Oculus Touch /
Quest Touch Pro profiles enabled it fails, and `OpenXRProjectValidation.LogBuildValidationIssues`
throws `BuildFailedException("OpenXR Build Failed.")` from `OnPreprocessBuild`. Verified by
build: `errors=5`, no APK.

There is no way to opt out. The "Ignore build errors" checkbox in the XR Project Validation
window is an `EditorPrefs` flag (`XRProjectValidation.BuildValidationIgnoreBuildErrors`) that
only affects how the window renders — `LogBuildValidationIssues` reads no prefs at all. The
rule is also only collected while `PICO Support` is enabled, and that feature can't simply be
turned off: its `[OpenXRFeature]` attribute declares
`CustomRuntimeLoaderBuildTargets = { BuildTarget.Android }`, i.e. it supplies PICO's native
OpenXR loader.

Changes made:

1. **`error = true` → `error = false`.** The rule still surfaces in validation, as a warning.
2. **Predicate relaxed** — it now returns true when *any* PICO-compatible profile is enabled,
   dropping the `&& !otherInteractionFeatureEnabled` clause. Other vendors' profiles are
   allowed alongside.
3. **`fixIt` made non-destructive.** Upstream did
   `feature.enabled = (feature is PICONeo3ControllerProfile || feature is PICO4ControllerProfile);`
   over *every* interaction feature, disabling all Meta profiles and silently breaking Quest.
   It now only enables `PICO4ControllerProfile` and leaves everything else untouched.
4. **Message rewritten** to describe what it now checks.

### Is dropping the restriction safe?

OpenXR is built for several interaction profiles to coexist; the runtime binds the one its
hardware advertises. The vendors register distinct paths —
`/interaction_profiles/oculus/touch_controller` vs
`/interaction_profiles/bytedance/pico4_controller` — and both expose the same generic usages
this project binds against. The upstream restriction reads as a vendor precaution, not an
OpenXR constraint.

**Not verified on PICO hardware** — no PICO 4 device was available when this patch was
written. Quest behaviour is unaffected either way (the rule is editor-side only). If PICO
controllers misbehave on device, fall back to per-platform builds that toggle the two profile
sets instead of shipping both.
