// PassthroughWindowDecor.shader
// A passthrough window (depth mask) with a semi-transparent texture film on it.
//
// REQUIRES TWO "Render Objects" RENDERER FEATURES — see setup at the bottom.
// Without them the film pass never runs and this behaves as a plain mask.
//
// THE PROBLEM THIS SOLVES
// Two window walls overlapping on screen: the rear wall stayed visible through
// the front one, and which one won depended on CREATION ORDER, not distance.
//
// Why depth cannot fix it: both windows write depth and NEITHER writes opaque
// color (ColorMask 0). If the rear wall is drawn first, its film is blended into
// the frame; the front wall then writes depth but no color, so there is nothing
// to paint over the film that is already there. Depth only hides things drawn
// LATER — it cannot erase what is already in the buffer.
//
// Why a shared stencil cannot fix it either: every window stamps the SAME ref
// value, so a film's "Comp Equal" test passes for a rear window just as readily
// as for the nearest one. The bit does not identify which window owns the pixel.
//
// The only real fix is ordering: EVERY mask must run before ANY film. A single
// material cannot do that — URP issues one DrawRenderers for all LightMode tags
// and draws per RENDERER, so one wall's mask and film run back to back, then the
// next wall's. Two renderer features enforce the two phases explicitly.
//
// HOW THE PASSES ARE DRIVEN
// Both passes use CUSTOM LightMode tags that URP's built-in forward pass does not
// know ("VRMPWindowMask" / "VRMPWindowFilm"), so neither is drawn automatically.
// Each is drawn by its own Render Objects feature, in a fixed order:
//   phase 1 — all masks: write depth, no color, stamp the stencil
//   phase 2 — all films: blend the texture only where this window owns the pixel
// By phase 2 every mask has already written depth, so a rear window's film is
// rejected by depth (ZTest Equal) on pixels a nearer window owns.
//
// URP-compatible, unlit, stereo safe.
//
// ------------------------------------------------------------------------
// RENDERER SETUP (Assets/GAME/Settings/11111_Renderer.asset, in the Inspector)
// Add TWO Render Objects features, IN THIS ORDER:
//
//  1) "Window Mask"
//       Event                : Before Rendering Opaques
//       Filters > Queue      : Opaque
//       Filters > Layer Mask : the layer your wall blocks are on (or Everything)
//       Filters > Pass Names : VRMPWindowMask
//
//  2) "Window Film"
//       Event                : Before Rendering Opaques
//       Filters > Queue      : Opaque
//       Filters > Layer Mask : same as above
//       Filters > Pass Names : VRMPWindowFilm
//
// Both stay at Before Rendering Opaques so the mask still hides the opaque
// geometry drawn afterwards. Order in the list is what separates the phases.
// ------------------------------------------------------------------------

Shader "VRMP/PassthroughWindowDecor"
{
    Properties
    {
        _OverlayTex   ("Overlay Texture", 2D) = "white" {}
        [HDR] _OverlayColor ("Overlay Tint", Color) = (1, 1, 1, 1)
        _OverlayAlpha ("Overlay Alpha", Range(0, 1)) = 0.35
    }

    SubShader
    {
        // Queue is still Geometry-1 so the masks land before opaque geometry.
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry-1"
            "RenderPipeline" = "UniversalPipeline"
        }

        // ------------------------------------------------------------------
        // PHASE 1 — the depth mask. Drawn by the "Window Mask" feature.
        // ------------------------------------------------------------------
        Pass
        {
            Name "WindowMask"
            Tags { "LightMode" = "VRMPWindowMask" }

            // Write depth, draw no color — the original mask, unchanged.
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
                // ColorMask 0 discards this anyway; return anything.
                return half4(0, 0, 0, 0);
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------
        // PHASE 2 — the texture film. Drawn by the "Window Film" feature,
        // after every mask above has written its depth.
        // ------------------------------------------------------------------
        Pass
        {
            Name "WindowFilm"
            Tags { "LightMode" = "VRMPWindowFilm" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off

            // ZTest Equal is correct HERE, unlike in the single-material version:
            // by phase 2 every mask has written depth, so the stored value at a
            // pixel belongs to the NEAREST window. An equal test therefore passes
            // only for the window that actually owns the pixel, and a rear
            // window's film is rejected. Both passes transform the vertex with the
            // same expression, so the depths match exactly.
            ZTest Equal
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_OverlayTex);
            SAMPLER(sampler_OverlayTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _OverlayTex_ST;
                half4  _OverlayColor;
                half   _OverlayAlpha;
            CBUFFER_END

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
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = TRANSFORM_TEX(IN.uv, _OverlayTex);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_OverlayTex, sampler_OverlayTex, IN.uv);
                return half4(tex.rgb * _OverlayColor.rgb,
                             tex.a * _OverlayColor.a * _OverlayAlpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
