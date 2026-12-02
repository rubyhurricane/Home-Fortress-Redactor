// PassthroughWindowDecorRadial.shader
// A variant of "VRMP/PassthroughWindowDecor". Same two-phase mask/film structure,
// same renderer-feature setup — the ONE difference is the film's extent:
//
//   PassthroughWindowDecor        film covers the whole window
//   PassthroughWindowDecorRadial  film covers only a DISC around the raycast hit
//
// So the passthrough hole stays exactly as it was (the mask pass is untouched);
// what changes is that the decorative texture is painted only where a hand ray is
// pointing, and fades out past the radius.
//
// WHY THE RADIUS IS MEASURED IN WORLD SPACE
// The disc is built from distance(hit point, fragment world position), not from UV.
// Wall blocks in this project are stretched cubes — a UV-space radius would come out
// as an ellipse on any non-square wall, and a differently scaled wall would show a
// differently sized "circle". World space gives one radius in metres everywhere.
//
// HOW THE HIT POINT ARRIVES
// _VRMPHitPos / _VRMPHitRadius / _VRMPHitSoftness are GLOBAL shader uniforms, set once
// per frame by Scripts/Build/RaycastDecorHighlight.cs (Shader.SetGlobalVector /
// SetGlobalFloat). Global — not per-material — because every wall shares one material
// instance here, and per-material writes would either instantiate a material per wall
// or fight each other. Two hands are supported: index 0 = left, 1 = right.
//
// _VRMPHitPos[i].w carries the strength of that hand's hit: 0 = that hand is not
// pointing (blocked, or missed), 1 = pointing. It is NOT a bool — the C# side ramps it
// so the disc fades in and out instead of popping. With w = 0 the disc contributes
// nothing, so with no script in the scene at all this shader draws no film (the mask
// still works). That is the deliberate default: a missing driver must not paint the
// whole wall.
//
// RENDERER SETUP
// Identical to PassthroughWindowDecor and shared with it: the same two Render Objects
// features ("Window Mask" with Pass Names = VRMPWindowMask, then "Window Film" with
// Pass Names = VRMPWindowFilm) draw this shader too, because the LightMode tags match.
// Nothing new to add to Assets/GAME/Settings/11111_Renderer.asset — a material using
// this shader is picked up by the existing features.

Shader "VRMP/PassthroughWindowDecorRadial"
{
    Properties
    {
        _OverlayTex   ("Overlay Texture", 2D) = "white" {}
        [HDR] _OverlayColor ("Overlay Tint", Color) = (1, 1, 1, 1)
        _OverlayAlpha ("Overlay Alpha", Range(0, 1)) = 0.35

        [Header(Radial mask)]
        _RadiusScale  ("Radius Multiplier", Range(0, 4)) = 1
        _EdgeSoftness ("Edge Softness (0..1 of radius)", Range(0, 1)) = 0.35
        [Toggle] _UseGlobalSoftness ("Use Global Softness", Float) = 1
        _PlayerRadiusScale ("Player Glow Radius Multiplier", Range(0, 4)) = 1

        [Header(Distance fade)]
        [Toggle] _DistanceFadeEnabled ("Fade With Distance", Float) = 1
        _FadeNearDistance ("Fully Opaque Within (m)", Float) = 1.5
        _FadeFarDistance  ("Fully Faded Beyond (m)", Float) = 8
        _FadeMinAlpha     ("Alpha At Max Distance", Range(0, 1)) = 0
    }

    SubShader
    {
        // Geometry-1, as in the original: masks land before opaque geometry.
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry-1"
            "RenderPipeline" = "UniversalPipeline"
        }

        // ------------------------------------------------------------------
        // PHASE 1 — the depth mask. Byte-for-byte the original mask pass.
        // The passthrough hole must NOT depend on where anyone is pointing.
        // ------------------------------------------------------------------
        Pass
        {
            Name "WindowMask"
            Tags { "LightMode" = "VRMPWindowMask" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                return half4(0, 0, 0, 0);
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------
        // PHASE 2 — the film, confined to a disc around the raycast hit.
        // ------------------------------------------------------------------
        Pass
        {
            Name "WindowFilm"
            Tags { "LightMode" = "VRMPWindowFilm" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off

            // ZTest Equal for the same reason as the original: by phase 2 every mask
            // has written depth, so an equal test passes only for the window that owns
            // the pixel. The vertex is transformed with the same expression as in the
            // mask pass, so the depths match exactly — do not add vertex offsets here.
            ZTest Equal
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/GAME/Shaders/VRMPRadialMask.hlsl"

            TEXTURE2D(_OverlayTex);
            SAMPLER(sampler_OverlayTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _OverlayTex_ST;
                half4  _OverlayColor;
                half   _OverlayAlpha;
                half   _RadiusScale;
                half   _PlayerRadiusScale;
                half   _EdgeSoftness;
                half   _UseGlobalSoftness;
                half   _DistanceFadeEnabled;
                half   _FadeNearDistance;
                half   _FadeFarDistance;
                half   _FadeMinAlpha;
            CBUFFER_END

            // The hit globals and the falloff itself live in VRMPRadialMask.hlsl,
            // included above and shared with the Lit variant.

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float3 positionWS  : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.positionWS  = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.uv = TRANSFORM_TEX(IN.uv, _OverlayTex);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half soft = _UseGlobalSoftness > 0.5h ? (half)_VRMPHitSoftness : _EdgeSoftness;
                half coverage = VRMPRadialCoverage(IN.positionWS, _RadiusScale, soft);

                // The player's own glow, as a third source alongside the two hands.
                // max(), so a hand disc inside the pool stays at full strength rather
                // than summing into a brighter patch.
                coverage = max(coverage,
                               VRMPPlayerCoverage(IN.positionWS, _PlayerRadiusScale));

                // Thin the film out with distance, matching VRMP/LitRadial so the two
                // shaders agree about how far away is "far".
                //
                // No base/highlight colour pair here, unlike the Lit variant: this pass
                // clips everything outside the disc, so there is no "away from the ray"
                // region for a second colour to apply to. _OverlayColor is the one tint.
                //
                // Applied BEFORE the clip so a fragment the fade has already reduced to
                // nothing is discarded too, rather than paying for a texture sample and a
                // blend to draw nothing.
                if (_DistanceFadeEnabled > 0.5h)
                {
                    half fade = VRMPDistanceFade(IN.positionWS,
                                                 _FadeNearDistance, _FadeFarDistance);
                    coverage *= lerp(_FadeMinAlpha, 1.0h, fade);
                }

                // THE POINTER SURVIVES THE FADE.
                //
                // The fade measures from the player's feet, so multiplying it into
                // everything made the hand disc vanish past Fade Far — pointing at a
                // block across the room did nothing, while the same block lit up when
                // stood next to. It reads as "the highlight only works near the
                // player".
                //
                // Re-applied from the raw hand discs, so the player's pool stays
                // faded: restoring the whole coverage would bring the wide glow back
                // at full strength everywhere and undo the fade entirely.
                coverage = max(coverage,
                               VRMPRadialCoverage(IN.positionWS, _RadiusScale, soft));

                // Nothing to draw here: discard rather than blend a fully transparent
                // fragment. On tiled mobile GPUs (Quest/PICO) that keeps the blend unit
                // out of it for the vast majority of the wall.
                clip(coverage - 0.001h);

                half4 tex = SAMPLE_TEXTURE2D(_OverlayTex, sampler_OverlayTex, IN.uv);
                return half4(tex.rgb * _OverlayColor.rgb,
                             tex.a * _OverlayColor.a * _OverlayAlpha * coverage);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
