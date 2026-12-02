// LitRadial.shader
// URP Lit — full PBR lighting, shadows, normal/metallic/emission maps — whose surface
// is confined to a disc around the hand raycast hit.
//
// Companion to VRMP/PassthroughWindowDecorRadial. That one is an unlit passthrough
// window whose decorative FILM is limited to the disc; this one is an ordinary lit
// surface that only EXISTS inside the disc. Neither replaces the other:
//
//   PassthroughWindowDecorRadial   window into passthrough + a film under the cursor
//   LitRadial                      a normally lit material revealed under the cursor
//
// The hit point arrives in the same globals, from the same driver
// (Scripts/Build/RaycastDecorHighlight.cs), so one driver feeds both.
//
// HOW IT REUSES URP INSTEAD OF FORKING IT
// Every pass below includes URP's stock pass files unmodified. Only the forward pass is
// wrapped, and only to hand the fragment's world position to the surface function:
//
//   VRMPLitRadialInput.hlsl        wraps InitializeStandardLitSurfaceData, scales alpha
//   VRMPLitRadialForwardPass.hlsl  wraps LitPassFragment, supplies the world position
//   VRMPRadialMask.hlsl            the falloff itself, shared with the unlit variant
//
// So URP owns the lighting, GI, shadows, decals and fog; this shader owns one multiply.
// See the header of VRMPLitRadialInput.hlsl for why it is done that way round.
//
// MATERIAL SETUP (this is not optional — the default Lit settings hide the effect)
// The disc works by driving ALPHA, so the material must be able to show alpha:
//   Surface Type       = Transparent
//   Blending Mode      = Alpha
//   Render Face        = as the geometry needs (Back for closed blocks)
// With Surface Type = Opaque the alpha is written and then ignored, and the surface
// stays fully visible everywhere — the single most likely reason "nothing happens".
//
// Alternatively, for a hard-edged cut with no transparency cost, tick Alpha Clipping
// and set Threshold ~0.5, leaving Surface Type = Opaque.
//
// WHAT THE DISC DOES NOT AFFECT
// Only the forward (shading) pass sees the disc. Depth, shadow-caster and depth-normals
// are stock URP and clip on the material's own alpha, not on the mask — so a surface
// masked down to a small patch still writes full depth and still casts its whole
// shadow. Making the shadow match is not a matter of another include: the disc would
// have to be evaluated from the light's point of view, per shadow-map texel.
//
// QUEST / PICO NOTE
// There is deliberately NO GBuffer pass here. CLAUDE.md requires the renderer stay on
// Forward for both headsets, and the GBuffer pass would additionally raise the shader
// target to 4.5. Forward, DepthOnly, DepthNormals, ShadowCaster and Meta are present.

Shader "VRMP/LitRadial"
{
    Properties
    {
        // Specular vs Metallic workflow
        _WorkflowMode("WorkflowMode", Float) = 1.0

        [MainTexture] _BaseMap("Albedo", 2D) = "white" {}
        [MainColor] _BaseColor("Color", Color) = (1,1,1,1)

        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5

        _Smoothness("Smoothness", Range(0.0, 1.0)) = 0.5
        _SmoothnessTextureChannel("Smoothness texture channel", Float) = 0

        _Metallic("Metallic", Range(0.0, 1.0)) = 0.0
        _MetallicGlossMap("Metallic", 2D) = "white" {}

        _SpecColor("Specular", Color) = (0.2, 0.2, 0.2)
        _SpecGlossMap("Specular", 2D) = "white" {}

        [ToggleOff] _SpecularHighlights("Specular Highlights", Float) = 1.0
        [ToggleOff] _EnvironmentReflections("Environment Reflections", Float) = 1.0

        _BumpScale("Scale", Float) = 1.0
        _BumpMap("Normal Map", 2D) = "bump" {}

        _Parallax("Scale", Range(0.005, 0.08)) = 0.005
        _ParallaxMap("Height Map", 2D) = "black" {}

        _OcclusionStrength("Strength", Range(0.0, 1.0)) = 1.0
        _OcclusionMap("Occlusion", 2D) = "white" {}

        [HDR] _EmissionColor("Color", Color) = (0,0,0)
        _EmissionMap("Emission", 2D) = "white" {}

        _DetailMask("Detail Mask", 2D) = "white" {}
        _DetailAlbedoMapScale("Scale", Range(0.0, 2.0)) = 1.0
        _DetailAlbedoMap("Detail Albedo x2", 2D) = "linearGrey" {}
        _DetailNormalMapScale("Scale", Range(0.0, 2.0)) = 1.0
        [Normal] _DetailNormalMap("Normal Map", 2D) = "bump" {}

        // --- the radial mask -------------------------------------------------
        [Header(Raycast Disc)]
        [Space(6)]

        _RadiusScale("Radius Multiplier", Range(0.0, 4.0)) = 1.0
        _EdgeSoftness("Edge Softness (fraction of radius)", Range(0.0, 1.0)) = 0.35

        [Toggle] _UseGlobalSoftness("Use Global Softness", Float) = 1.0

        [Toggle] _InvertRadial("Invert (hole instead of patch)", Float) = 0.0

        [Tooltip(Alpha kept outside the disc. 0 hides the surface completely.)]
        _MinAlpha("Alpha Outside Disc", Range(0.0, 1.0)) = 0.0

        // Multiplied into the albedo, so a base map still reads through. White = no tint.
        // Their alpha scales the surface as well, so the base can fade while the
        // highlight stays solid.
        [HDR] _RadialBaseColor("Base Color", Color) = (1, 1, 1, 1)
        [HDR] _RadialHighlightColor("Highlight Color (under ray)", Color) = (1, 1, 1, 1)

        // Scales the player glow's radius for this material. Its brightness is set
        // globally on RaycastDecorHighlight, so every surface agrees how strong the
        // player's presence is.
        _PlayerRadiusScale("Player Glow Radius Multiplier", Range(0.0, 4.0)) = 1.0

        [Header(Distance Fade)]
        [Space(6)]

        [Toggle] _DistanceFadeEnabled("Fade With Distance", Float) = 1.0
        _FadeNearDistance("Fully Opaque Within (m)", Float) = 1.5
        _FadeFarDistance("Fully Faded Beyond (m)", Float) = 8.0

        [Tooltip(Alpha kept at maximum distance. 0 fades out completely.)]
        _FadeMinAlpha("Alpha At Max Distance", Range(0.0, 1.0)) = 0.0
        // ---------------------------------------------------------------------

        // SRP batching compatibility for Clear Coat (Not used in Lit)
        [HideInInspector] _ClearCoatMask("_ClearCoatMask", Float) = 0.0
        [HideInInspector] _ClearCoatSmoothness("_ClearCoatSmoothness", Float) = 0.0

        // Blending state
        _Surface("__surface", Float) = 1.0
        _Blend("__blend", Float) = 0.0
        _Cull("__cull", Float) = 2.0
        [ToggleUI] _AlphaClip("__clip", Float) = 0.0
        [HideInInspector] _SrcBlend("__src", Float) = 1.0
        [HideInInspector] _DstBlend("__dst", Float) = 0.0
        [HideInInspector] _SrcBlendAlpha("__srcA", Float) = 1.0
        [HideInInspector] _DstBlendAlpha("__dstA", Float) = 0.0
        [HideInInspector] _ZWrite("__zw", Float) = 1.0
        [HideInInspector] _BlendModePreserveSpecular("_BlendModePreserveSpecular", Float) = 1.0
        [HideInInspector] _AlphaToMask("__alphaToMask", Float) = 0.0
        [HideInInspector] _AddPrecomputedVelocity("_AddPrecomputedVelocity", Float) = 0.0

        [ToggleUI] _ReceiveShadows("Receive Shadows", Float) = 1.0
        // Editmode props
        _QueueOffset("Queue offset", Float) = 0.0

        [HideInInspector][NoScaleOffset]unity_Lightmaps("unity_Lightmaps", 2DArray) = "" {}
        [HideInInspector][NoScaleOffset]unity_LightmapsInd("unity_LightmapsInd", 2DArray) = "" {}
        [HideInInspector][NoScaleOffset]unity_ShadowMasks("unity_ShadowMasks", 2DArray) = "" {}
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "IgnoreProjector" = "True"
        }
        LOD 300

        // ------------------------------------------------------------------
        //  Forward pass — the only pass that is wrapped.
        // ------------------------------------------------------------------
        Pass
        {
            Name "ForwardLit"
            Tags
            {
                "LightMode" = "UniversalForward"
            }

            Blend[_SrcBlend][_DstBlend], [_SrcBlendAlpha][_DstBlendAlpha]
            ZWrite[_ZWrite]
            Cull[_Cull]
            AlphaToMask[_AlphaToMask]

            HLSLPROGRAM
            #pragma target 2.0

            // -------------------------------------
            // Shader Stages
            #pragma vertex LitPassVertex
            #pragma fragment LitPassFragment

            // -------------------------------------
            // Material Keywords
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _PARALLAXMAP
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local _ _DETAIL_MULX2 _DETAIL_SCALED
            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _ _ALPHAPREMULTIPLY_ON _ALPHAMODULATE_ON
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _METALLICSPECGLOSSMAP
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma shader_feature_local_fragment _OCCLUSIONMAP
            #pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
            #pragma shader_feature_local_fragment _ENVIRONMENTREFLECTIONS_OFF
            #pragma shader_feature_local_fragment _SPECULAR_SETUP

            // -------------------------------------
            // Universal Pipeline keywords
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _FORWARD_PLUS
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            // -------------------------------------
            // Unity defined keywords
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #pragma multi_compile _ USE_LEGACY_LIGHTMAPS
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fog
            #pragma multi_compile_fragment _ DEBUG_DISPLAY
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"

            //--------------------------------------
            // GPU Instancing
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            // -------------------------------------
            // Includes — ours instead of URP's two. Each of these includes the URP file
            // it replaces, so nothing is lost; see their headers.
            #include "Assets/GAME/Shaders/VRMPLitRadialInput.hlsl"
            #include "Assets/GAME/Shaders/VRMPLitRadialForwardPass.hlsl"
            ENDHLSL
        }

        // ------------------------------------------------------------------
        // The remaining passes are URP's, verbatim and with URP's own LitInput.
        //
        // They deliberately do NOT get the disc. These passes do not call
        // InitializeStandardLitSurfaceData at all — they clip on
        // Alpha(SampleAlbedoAlpha(uv), _BaseColor, _Cutoff) directly — so the input
        // wrapper would have no effect on them even if included, and including it would
        // only imply otherwise.
        //
        // The practical consequence: the disc affects what you SEE, not what the object
        // occludes or the shadow it casts. A wall masked down to a small patch still
        // casts its whole shadow and still writes full depth. For this effect that is
        // usually what you want; if you need the shadow to match, that is a real change
        // (the disc would have to be evaluated per shadow-map texel, from the light's
        // point of view) and not just an extra include here.
        // ------------------------------------------------------------------
        Pass
        {
            Name "ShadowCaster"
            Tags
            {
                "LightMode" = "ShadowCaster"
            }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull[_Cull]

            HLSLPROGRAM
            #pragma target 2.0

            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags
            {
                "LightMode" = "DepthOnly"
            }

            ZWrite On
            ColorMask R
            Cull[_Cull]

            HLSLPROGRAM
            #pragma target 2.0

            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A

            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags
            {
                "LightMode" = "DepthNormals"
            }

            ZWrite On
            Cull[_Cull]

            HLSLPROGRAM
            #pragma target 2.0

            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _PARALLAXMAP
            #pragma shader_feature_local _ _DETAIL_MULX2 _DETAIL_SCALED
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A

            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitDepthNormalsPass.hlsl"
            ENDHLSL
        }

        // Lightmap baking only. Uses stock LitInput: a bake must not depend on where a
        // controller happened to point, and there is no hit at bake time anyway.
        Pass
        {
            Name "Meta"
            Tags
            {
                "LightMode" = "Meta"
            }

            Cull Off

            HLSLPROGRAM
            #pragma target 2.0

            #pragma vertex UniversalVertexMeta
            #pragma fragment UniversalFragmentMetaLit

            #pragma shader_feature EDITOR_VISUALIZATION
            #pragma shader_feature_local_fragment _SPECULAR_SETUP
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _METALLICSPECGLOSSMAP
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _ _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma shader_feature_local _ _DETAIL_MULX2 _DETAIL_SCALED

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitMetaPass.hlsl"
            ENDHLSL
        }
    }

    // Our own inspector, NOT URP's "…ShaderGUI.LitShader".
    //
    // Pointing this at URP's Lit GUI looks right and silently breaks the shader's own
    // controls: BaseShaderGUI draws a fixed set of sections and ignores properties it
    // does not know about, so every Raycast Disc property above would be invisible.
    // LitRadialShaderGUI subclasses BaseShaderGUI to keep URP's Surface Options — which
    // matter here, because the disc drives alpha and needs a Transparent or alpha-clipped
    // material — and adds the disc section through FillAdditionalFoldouts.
    CustomEditor "VRMP.Build.EditorTools.LitRadialShaderGUI"
    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
