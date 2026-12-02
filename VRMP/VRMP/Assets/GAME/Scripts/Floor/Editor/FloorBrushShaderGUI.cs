// FloorBrushShaderGUI.cs
// Material inspector for VRMP/FloorBrush.
//
// Same reasoning as LitRadialShaderGUI, and the same trap: pointing CustomEditor at
// URP's own LitShader GUI looks correct and silently hides every brush property,
// because BaseShaderGUI draws a fixed set of sections and ignores properties it does
// not recognise. Using no CustomEditor at all loses URP's Surface Options — which
// matter here, because the highlight drives ALPHA and is invisible on an opaque
// material. Subclassing BaseShaderGUI (public) and adding a section through
// FillAdditionalFoldouts is the only combination that gives both.
//
// ValidateMaterial MUST be overridden. ShaderGUI.ValidateMaterial is virtual-and-
// empty, so omitting it compiles and then breaks the material at runtime: the
// Surface Type dropdown writes _Surface and the blend values, but the KEYWORDS that
// actually select the transparent variant are set here. Without it a material reads
// Transparent while compiling as opaque, and the brush disc never appears.
//
// Lives under Scripts/Floor/Editor/ so it compiles into the Editor assembly — a
// ShaderGUI referencing UnityEditor must never reach the runtime build.

using UnityEditor;
using UnityEditor.Rendering;                       // MaterialHeaderScopeList
using UnityEditor.Rendering.Universal.ShaderGUI;   // BaseShaderGUI
using UnityEngine;
using UnityEngine.Rendering;                       // CoreUtils

namespace VRMP.Floor.EditorTools
{
    internal class FloorBrushShaderGUI : BaseShaderGUI
    {
        // BaseShaderGUI.Expandable already uses bits 0..3; continue the sequence so
        // expanding this section does not toggle one of URP's.
        private enum FloorExpandable
        {
            Brush = 1 << 4,
            DistanceFade = 1 << 5,
        }

        private MaterialProperty _minAlpha;
        private MaterialProperty _brushRadiusScale;
        private MaterialProperty _handRadiusScale;
        private MaterialProperty _handSoftness;
        private MaterialProperty _playerRadiusScale;
        private MaterialProperty _respondToBrush;

        private MaterialProperty _brushColor;
        private MaterialProperty _voidColor;

        private MaterialProperty _distanceFadeEnabled;
        private MaterialProperty _fadeNearDistance;
        private MaterialProperty _fadeFarDistance;
        private MaterialProperty _fadeMinAlpha;

        private MaterialProperty _baseMap;
        private MaterialProperty _smoothness;
        private MaterialProperty _metallic;
        private MaterialProperty _bumpMap;
        private MaterialProperty _bumpScale;

        private static readonly GUIContent BrushHeader =
            EditorGUIUtility.TrTextContent("Floor Brush");

        private static readonly GUIContent DistanceFadeHeader =
            EditorGUIUtility.TrTextContent("Distance Fade");

        private static readonly GUIContent MinAlphaLabel = EditorGUIUtility.TrTextContent(
            "Alpha Outside Disc",
            "Alpha kept where the brush does not reach. Keep this HIGH (~0.85) on the " +
            "floor: unlike a wall, where the disc is a reveal, here it is an accent on " +
            "a surface that must stay visible everywhere.");

        private static readonly GUIContent HandRadiusLabel = EditorGUIUtility.TrTextContent(
            "Hand Ray Radius Multiplier",
            "Scales the ordinary pointer highlight — the one that lights walls and " +
            "blocks — where it lands on the floor. 5: at the walls' size (1) the spot " +
            "was too small to find on a floor seen from standing height. This is " +
            "separate from the floor brush: the brush is a sculpting tool, this is " +
            "just the cursor.");

        private static readonly GUIContent HandSoftnessLabel = EditorGUIUtility.TrTextContent(
            "Hand Ray Edge Softness",
            "How much of the pointer spot's radius fades out, 0..1 — the floor's own " +
            "value, not the walls'. Higher is a gentler edge; 0.85 fades over almost " +
            "the whole radius.");

        private static readonly GUIContent BrushRadiusLabel = EditorGUIUtility.TrTextContent(
            "Brush Radius Multiplier",
            "Scales the radius published by FloorBrushHighlight, so this material can " +
            "read wider or tighter than the tool's actual reach. Leave at 1 to make the " +
            "drawn disc match exactly what the brush edits.");

        private static readonly GUIContent PlayerRadiusLabel = EditorGUIUtility.TrTextContent(
            "Player Glow Radius Multiplier",
            "Scales the player's own glow, shared with the wall shader so the pool looks " +
            "the same on both. 0 excludes this material from it.");

        private static readonly GUIContent RespondLabel = EditorGUIUtility.TrTextContent(
            "Responds To Brush",
            "Driven per level by FloorSystem through a MaterialPropertyBlock: 1 on the " +
            "storey being edited, 0 on the rest. Setting it here only affects the " +
            "default; leave at 1.");

        private static readonly GUIContent FadeEnabledLabel = EditorGUIUtility.TrTextContent(
            "Fade With Distance",
            "Thin the floor out further from the viewer. Usually OFF here — a floor " +
            "fading away underfoot at range reads as a hole.");

        public override void ValidateMaterial(Material material)
        {
            SetMaterialKeywords(material);

            if (material.HasProperty("_WorkflowMode"))
                CoreUtils.SetKeyword(material, "_SPECULAR_SETUP",
                                     material.GetFloat("_WorkflowMode") == 0.0f);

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

            // propertyIsMandatory:false — a material mid-shader-swap can briefly lack
            // these, and the mandatory overload logs an error for every one.
            _minAlpha          = FindProperty("_MinAlpha", properties, false);
            _brushRadiusScale  = FindProperty("_BrushRadiusScale", properties, false);
            _handRadiusScale   = FindProperty("_HandRadiusScale", properties, false);
            _handSoftness      = FindProperty("_HandSoftness", properties, false);
            _playerRadiusScale = FindProperty("_PlayerRadiusScale", properties, false);
            _respondToBrush    = FindProperty("_RespondToBrush", properties, false);

            _brushColor = FindProperty("_BrushColor", properties, false);
            _voidColor  = FindProperty("_VoidColor", properties, false);

            _distanceFadeEnabled = FindProperty("_DistanceFadeEnabled", properties, false);
            _fadeNearDistance    = FindProperty("_FadeNearDistance", properties, false);
            _fadeFarDistance     = FindProperty("_FadeFarDistance", properties, false);
            _fadeMinAlpha        = FindProperty("_FadeMinAlpha", properties, false);

            _baseMap    = FindProperty("_BaseMap", properties, false);
            _smoothness = FindProperty("_Smoothness", properties, false);
            _metallic   = FindProperty("_Metallic", properties, false);
            _bumpMap    = FindProperty("_BumpMap", properties, false);
            _bumpScale  = FindProperty("_BumpScale", properties, false);
        }

        public override void DrawSurfaceInputs(Material material)
        {
            base.DrawSurfaceInputs(material);

            if (_metallic != null) materialEditor.ShaderProperty(_metallic, "Metallic");
            if (_smoothness != null) materialEditor.ShaderProperty(_smoothness, "Smoothness");

            if (_bumpMap != null)
                materialEditor.TexturePropertySingleLine(
                    EditorGUIUtility.TrTextContent("Normal Map"), _bumpMap,
                    _bumpMap.textureValue != null ? _bumpScale : null);

            DrawEmissionProperties(material, true);

            if (_baseMap != null) materialEditor.TextureScaleOffsetProperty(_baseMap);
        }

        public override void FillAdditionalFoldouts(MaterialHeaderScopeList materialScopesList)
        {
            materialScopesList.RegisterHeaderScope(
                BrushHeader, FloorExpandable.Brush, _ => DrawBrushArea());

            materialScopesList.RegisterHeaderScope(
                DistanceFadeHeader, FloorExpandable.DistanceFade, _ => DrawDistanceFadeArea());
        }

        private void DrawBrushArea()
        {
            if (_minAlpha != null) materialEditor.ShaderProperty(_minAlpha, MinAlphaLabel);
            if (_brushRadiusScale != null)
                materialEditor.ShaderProperty(_brushRadiusScale, BrushRadiusLabel);
            if (_handRadiusScale != null)
                materialEditor.ShaderProperty(_handRadiusScale, HandRadiusLabel);
            if (_handSoftness != null)
                materialEditor.ShaderProperty(_handSoftness, HandSoftnessLabel);
            if (_playerRadiusScale != null)
                materialEditor.ShaderProperty(_playerRadiusScale, PlayerRadiusLabel);
            if (_respondToBrush != null)
                materialEditor.ShaderProperty(_respondToBrush, RespondLabel);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Tool tints", EditorStyles.miniBoldLabel);

            if (_brushColor != null) materialEditor.ShaderProperty(_brushColor, "Brush");
            if (_voidColor != null) materialEditor.ShaderProperty(_voidColor, "Void");

            EditorGUILayout.Space();

            // The failure this shader produces in practice is "I assigned it and nothing
            // happens", and the cause is almost always an opaque material.
            foreach (var obj in materialEditor.targets)
            {
                if (obj is not Material mat) continue;

                bool alphaClipped = mat.HasProperty("_AlphaClip") && mat.GetFloat("_AlphaClip") > 0.5f;
                bool transparent = mat.HasProperty("_Surface") && mat.GetFloat("_Surface") > 0.5f;

                if (!transparent && !alphaClipped)
                {
                    EditorGUILayout.HelpBox(
                        "This material is Opaque with no Alpha Clipping, so the brush " +
                        "highlight will have no visible effect.\n\n" +
                        "Set Surface Type = Transparent (Blending Mode = Alpha).",
                        MessageType.Warning);
                }
                break;
            }
        }

        private void DrawDistanceFadeArea()
        {
            if (_distanceFadeEnabled != null)
                materialEditor.ShaderProperty(_distanceFadeEnabled, FadeEnabledLabel);

            bool enabled = _distanceFadeEnabled != null && _distanceFadeEnabled.floatValue > 0.5f;
            using (new EditorGUI.DisabledScope(!enabled))
            {
                if (_fadeNearDistance != null)
                    materialEditor.ShaderProperty(_fadeNearDistance, "Fully Opaque Within");
                if (_fadeFarDistance != null)
                    materialEditor.ShaderProperty(_fadeFarDistance, "Fully Faded Beyond");
                if (_fadeMinAlpha != null)
                    materialEditor.ShaderProperty(_fadeMinAlpha, "Alpha At Max Distance");
            }
        }
    }
}
