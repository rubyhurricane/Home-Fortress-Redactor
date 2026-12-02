// LitRadialShaderGUI.cs
// Material inspector for VRMP/LitRadial.
//
// WHY THIS EXISTS
// The shader needs two things from its inspector that no single stock option gives:
//
//   1. URP's Surface Options (Surface Type, Blending Mode, Render Face, Alpha Clipping).
//      These are not plain values — they drive shader keywords and blend state, and the
//      disc is invisible unless the material is set to Transparent (or alpha-clipped).
//      Setting them by hand on the material is error-prone.
//
//   2. The disc's own properties (_RadiusScale, _EdgeSoftness, ...).
//
// Pointing CustomEditor at URP's own LitShader GUI gives (1) but silently drops (2):
// BaseShaderGUI draws a fixed set of sections and ignores properties it does not know
// about, so the disc controls would not appear at all. Using no CustomEditor gives (2)
// but drops (1). Subclassing URP's LitShader would give both, but it is `internal` and
// this assembly is not in URP's InternalsVisibleTo list.
//
// So: subclass BaseShaderGUI (which IS public) to inherit the Surface Options, and add
// the disc section through the documented FillAdditionalFoldouts hook.
//
// Lives under Scripts/Build/Editor/ so it compiles into the Editor assembly, next to
// ApkBuilder — a ShaderGUI referencing UnityEditor must never land in the runtime build.

using UnityEditor;
using UnityEditor.Rendering;                       // MaterialHeaderScopeList
using UnityEditor.Rendering.Universal.ShaderGUI;   // BaseShaderGUI
using UnityEngine;
using UnityEngine.Rendering;                       // CoreUtils

namespace VRMP.Build.EditorTools
{
    internal class LitRadialShaderGUI : BaseShaderGUI
    {
        // Foldout bit for our own section. BaseShaderGUI.Expandable already uses bits
        // 0..3 (SurfaceOptions, SurfaceInputs, Advanced, Details); this continues the
        // sequence so expanding the disc section does not toggle one of URP's.
        //
        // Declared here rather than reusing BaseShaderGUI.Expandable because that enum is
        // protected and has no member for this, and RegisterHeaderScope only needs
        // struct + IConvertible.
        private enum RadialExpandable
        {
            Disc = 1 << 4,
            DistanceFade = 1 << 5,
        }

        private MaterialProperty _playerRadiusScale;
        private MaterialProperty _radialBaseColor;
        private MaterialProperty _radialHighlightColor;

        private MaterialProperty _distanceFadeEnabled;
        private MaterialProperty _fadeNearDistance;
        private MaterialProperty _fadeFarDistance;
        private MaterialProperty _fadeMinAlpha;

        private MaterialProperty _radiusScale;
        private MaterialProperty _edgeSoftness;
        private MaterialProperty _useGlobalSoftness;
        private MaterialProperty _invertRadial;
        private MaterialProperty _minAlpha;

        // Standard Lit surface properties we still want drawn under Surface Inputs.
        private MaterialProperty _baseMap;
        private MaterialProperty _baseColor;
        private MaterialProperty _smoothness;
        private MaterialProperty _metallic;
        private MaterialProperty _bumpMap;
        private MaterialProperty _bumpScale;

        private static readonly GUIContent DiscHeader =
            EditorGUIUtility.TrTextContent("Raycast Disc");

        private static readonly GUIContent DistanceFadeHeader =
            EditorGUIUtility.TrTextContent("Distance Fade");

        private static readonly GUIContent PlayerRadiusLabel = EditorGUIUtility.TrTextContent(
            "Player Glow Radius Multiplier",
            "Scales the player's glow for this material. Its BRIGHTNESS is set once on " +
            "RaycastDecorHighlight in the scene, so every surface agrees how strong the " +
            "player's presence is. Set to 0 to exclude this material from the glow.");

        private static readonly GUIContent BaseColorLabel = EditorGUIUtility.TrTextContent(
            "Base Color",
            "Tint away from the ray. Multiplied into the albedo, so a base map still reads " +
            "through — white leaves it untouched. Its alpha scales the surface too.");

        private static readonly GUIContent HighlightColorLabel = EditorGUIUtility.TrTextContent(
            "Highlight Color",
            "Tint at the centre of the disc, blended toward Base Color across the disc's " +
            "soft edge.");

        private static readonly GUIContent FadeEnabledLabel = EditorGUIUtility.TrTextContent(
            "Fade With Distance",
            "Thin the surface out the further it is from the viewer's head.");

        private static readonly GUIContent FadeNearLabel = EditorGUIUtility.TrTextContent(
            "Fully Opaque Within",
            "Distance in metres inside which there is no fading at all.");

        private static readonly GUIContent FadeFarLabel = EditorGUIUtility.TrTextContent(
            "Fully Faded Beyond",
            "Distance in metres at which the fade reaches its minimum. Must be greater " +
            "than the near distance.");

        private static readonly GUIContent FadeMinAlphaLabel = EditorGUIUtility.TrTextContent(
            "Alpha At Max Distance",
            "How much alpha survives at and beyond the far distance. " +
            "0 fades out completely.");

        private static readonly GUIContent RadiusScaleLabel = EditorGUIUtility.TrTextContent(
            "Radius Multiplier",
            "Scales the global radius published by RaycastDecorHighlight, so one material " +
            "can be wider or tighter than the rest without changing the driver.");

        private static readonly GUIContent EdgeSoftnessLabel = EditorGUIUtility.TrTextContent(
            "Edge Softness",
            "Width of the fade at the disc edge, as a fraction of the radius. " +
            "0 = hard circle. Ignored while Use Global Softness is on.");

        private static readonly GUIContent UseGlobalSoftnessLabel = EditorGUIUtility.TrTextContent(
            "Use Global Softness",
            "Take the edge softness from the driver instead of this material, so every " +
            "surface fades identically.");

        private static readonly GUIContent InvertLabel = EditorGUIUtility.TrTextContent(
            "Invert (hole instead of patch)",
            "Off: the surface appears only inside the disc. " +
            "On: the surface is whole except for a hole the ray bores in it.");

        private static readonly GUIContent MinAlphaLabel = EditorGUIUtility.TrTextContent(
            "Alpha Outside Disc",
            "Alpha kept where the disc does not reach. 0 hides the surface completely; " +
            "raise it to keep the material faintly visible.");

        // MUST be overridden. ShaderGUI.ValidateMaterial is virtual-and-empty, so omitting
        // it compiles fine and then silently breaks the material: the Surface Type dropdown
        // writes _Surface / _SrcBlend / _ZWrite as plain values, but the KEYWORDS that
        // actually select the transparent shader variant are set here. Without this, a
        // material reads _Surface = 1 (Transparent) while _SURFACE_TYPE_TRANSPARENT is
        // missing from m_ValidKeywords — it compiles as opaque, alpha is ignored, and the
        // disc never appears. That is exactly the bug this shader shipped with.
        //
        // SetMaterialKeywords also updates the render queue and blend state. URP's own
        // LitShader passes LitGUI.SetMaterialKeywords here for the metallic/specular
        // workflow keywords; that type is internal to URP, so we pass nothing and set the
        // workflow keyword ourselves below.
        public override void ValidateMaterial(Material material)
        {
            SetMaterialKeywords(material);

            // _SPECULAR_SETUP is normally handled by LitGUI. Mirror the one line that
            // matters so the specular workflow is not silently stuck on metallic.
            if (material.HasProperty("_WorkflowMode"))
                CoreUtils.SetKeyword(material, "_SPECULAR_SETUP",
                                     material.GetFloat("_WorkflowMode") == 0.0f);

            // Likewise for the maps: URP keys these off whether a texture is assigned.
            if (material.HasProperty("_BumpMap"))
                CoreUtils.SetKeyword(material, "_NORMALMAP",
                                     material.GetTexture("_BumpMap") != null);

            if (material.HasProperty("_MetallicGlossMap") && material.HasProperty("_SpecGlossMap"))
            {
                bool specular = material.HasProperty("_WorkflowMode") &&
                                material.GetFloat("_WorkflowMode") == 0.0f;
                Texture map = specular
                    ? material.GetTexture("_SpecGlossMap")
                    : material.GetTexture("_MetallicGlossMap");
                CoreUtils.SetKeyword(material, "_METALLICSPECGLOSSMAP", map != null);
            }

            if (material.HasProperty("_OcclusionMap"))
                CoreUtils.SetKeyword(material, "_OCCLUSIONMAP",
                                     material.GetTexture("_OcclusionMap") != null);
        }

        public override void FindProperties(MaterialProperty[] properties)
        {
            base.FindProperties(properties);

            // FindProperty with propertyIsMandatory:false — a material mid-shader-swap can
            // briefly lack these, and the mandatory overload logs an error for each.
            _radiusScale       = FindProperty("_RadiusScale", properties, false);
            _edgeSoftness      = FindProperty("_EdgeSoftness", properties, false);
            _useGlobalSoftness = FindProperty("_UseGlobalSoftness", properties, false);
            _invertRadial      = FindProperty("_InvertRadial", properties, false);
            _minAlpha          = FindProperty("_MinAlpha", properties, false);

            _playerRadiusScale = FindProperty("_PlayerRadiusScale", properties, false);

            _radialBaseColor      = FindProperty("_RadialBaseColor", properties, false);
            _radialHighlightColor = FindProperty("_RadialHighlightColor", properties, false);

            _distanceFadeEnabled = FindProperty("_DistanceFadeEnabled", properties, false);
            _fadeNearDistance    = FindProperty("_FadeNearDistance", properties, false);
            _fadeFarDistance     = FindProperty("_FadeFarDistance", properties, false);
            _fadeMinAlpha        = FindProperty("_FadeMinAlpha", properties, false);

            _baseMap    = FindProperty("_BaseMap", properties, false);
            _baseColor  = FindProperty("_BaseColor", properties, false);
            _smoothness = FindProperty("_Smoothness", properties, false);
            _metallic   = FindProperty("_Metallic", properties, false);
            _bumpMap    = FindProperty("_BumpMap", properties, false);
            _bumpScale  = FindProperty("_BumpScale", properties, false);
        }

        // The material's own surface inputs. BaseShaderGUI's DrawBaseProperties covers
        // base map + colour; the PBR knobs are added here so the inspector is usable
        // without falling back to the debug view.
        public override void DrawSurfaceInputs(Material material)
        {
            base.DrawSurfaceInputs(material);

            if (_metallic != null)
                materialEditor.ShaderProperty(_metallic, "Metallic");

            if (_smoothness != null)
                materialEditor.ShaderProperty(_smoothness, "Smoothness");

            if (_bumpMap != null)
                materialEditor.TexturePropertySingleLine(
                    EditorGUIUtility.TrTextContent("Normal Map"), _bumpMap,
                    _bumpMap.textureValue != null ? _bumpScale : null);

            DrawEmissionProperties(material, true);
            materialEditor.TextureScaleOffsetProperty(_baseMap);
        }

        // The disc section, as its own collapsible header alongside URP's.
        public override void FillAdditionalFoldouts(MaterialHeaderScopeList materialScopesList)
        {
            materialScopesList.RegisterHeaderScope(
                DiscHeader,
                RadialExpandable.Disc,
                _ => DrawDiscArea());

            materialScopesList.RegisterHeaderScope(
                DistanceFadeHeader,
                RadialExpandable.DistanceFade,
                _ => DrawDistanceFadeArea());
        }

        private void DrawDiscArea()
        {
            if (_radiusScale != null)
                materialEditor.ShaderProperty(_radiusScale, RadiusScaleLabel);

            if (_useGlobalSoftness != null)
                materialEditor.ShaderProperty(_useGlobalSoftness, UseGlobalSoftnessLabel);

            // Only meaningful when the material owns its softness — greying it out is
            // clearer than leaving a live-looking slider that changes nothing.
            if (_edgeSoftness != null)
            {
                bool usesGlobal = _useGlobalSoftness != null && _useGlobalSoftness.floatValue > 0.5f;
                using (new EditorGUI.DisabledScope(usesGlobal))
                    materialEditor.ShaderProperty(_edgeSoftness, EdgeSoftnessLabel);
            }

            if (_invertRadial != null)
                materialEditor.ShaderProperty(_invertRadial, InvertLabel);

            if (_minAlpha != null)
                materialEditor.ShaderProperty(_minAlpha, MinAlphaLabel);

            EditorGUILayout.Space();

            if (_playerRadiusScale != null)
                materialEditor.ShaderProperty(_playerRadiusScale, PlayerRadiusLabel);

            EditorGUILayout.Space();

            if (_radialBaseColor != null)
                materialEditor.ShaderProperty(_radialBaseColor, BaseColorLabel);

            if (_radialHighlightColor != null)
                materialEditor.ShaderProperty(_radialHighlightColor, HighlightColorLabel);

            EditorGUILayout.Space();

            // The failure this shader actually produces in practice is "I assigned it and
            // nothing happens", and the cause is almost always an opaque material: the
            // disc drives alpha, and an opaque surface writes alpha then ignores it.
            foreach (var obj in materialEditor.targets)
            {
                if (obj is not Material mat) continue;

                bool alphaClipped = mat.HasProperty("_AlphaClip") && mat.GetFloat("_AlphaClip") > 0.5f;
                bool transparent = mat.HasProperty("_Surface") && mat.GetFloat("_Surface") > 0.5f;

                if (!transparent && !alphaClipped)
                {
                    EditorGUILayout.HelpBox(
                        "This material is Opaque with no Alpha Clipping, so the disc will " +
                        "have no visible effect.\n\n" +
                        "Set Surface Type = Transparent (Blending Mode = Alpha) for a soft " +
                        "fade, or tick Alpha Clipping for a hard-edged cut.",
                        MessageType.Warning);
                }
                break;
            }

            EditorGUILayout.HelpBox(
                "The hit point comes from RaycastDecorHighlight in the scene. Without that " +
                "component nothing is published and the disc stays empty — the surface " +
                "then shows only its 'Alpha Outside Disc' value.",
                MessageType.None);
        }

        private void DrawDistanceFadeArea()
        {
            if (_distanceFadeEnabled != null)
                materialEditor.ShaderProperty(_distanceFadeEnabled, FadeEnabledLabel);

            bool enabled = _distanceFadeEnabled == null || _distanceFadeEnabled.floatValue > 0.5f;

            using (new EditorGUI.DisabledScope(!enabled))
            {
                if (_fadeNearDistance != null)
                    materialEditor.ShaderProperty(_fadeNearDistance, FadeNearLabel);

                if (_fadeFarDistance != null)
                    materialEditor.ShaderProperty(_fadeFarDistance, FadeFarLabel);

                if (_fadeMinAlpha != null)
                    materialEditor.ShaderProperty(_fadeMinAlpha, FadeMinAlphaLabel);
            }

            // Negative distances and far <= near are easy to type and produce a surface
            // that is either uniformly faded or inverted (nearer = more transparent). The
            // shader clamps the divide so it cannot NaN, but it cannot guess the intent —
            // so say so here rather than leaving a confusing result.
            if (enabled && _fadeNearDistance != null && _fadeFarDistance != null)
            {
                if (_fadeNearDistance.floatValue < 0f || _fadeFarDistance.floatValue < 0f)
                {
                    EditorGUILayout.HelpBox(
                        "Distances are metres from the viewer and should not be negative.",
                        MessageType.Warning);
                }
                else if (_fadeFarDistance.floatValue <= _fadeNearDistance.floatValue)
                {
                    EditorGUILayout.HelpBox(
                        "'Fully Faded Beyond' is not greater than 'Fully Opaque Within', so " +
                        "the fade collapses into a hard cut at that distance.",
                        MessageType.Warning);
                }
            }
        }
    }
}
