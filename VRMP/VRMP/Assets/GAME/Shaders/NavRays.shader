// NavRays.shader
// Unlit line shader that draws vertex colour exactly as given.
//
// WHY NOT REUSE AN EXISTING ONE
//   Unlit/Color ignores vertex colour entirely — every ray would be one flat tint, which
//   defeats the point (the colour IS the information: walkable, blocked or miss).
//   VRMP/FloorWire does read vertex colour, but maps it through the floor's own three-tint
//   scheme (interior / constrained / vertex dot), so handing it a green would come back
//   as whatever that scheme decides. This shader passes the colour straight through.
//
// ZTest Always, UNLIKE the navigation points themselves.
// The points are occluded by geometry on purpose — a point visible through a wall reads
// as reachable. These are diagnostics about rays that are deliberately going INTO
// geometry, so hiding them behind that geometry would hide the case worth seeing.

Shader "VRMP/NavRays"
{
    Properties
    {
        _Strength("Strength", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Overlay"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "NavRays"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex RayVert
            #pragma fragment RayFrag

            #pragma multi_compile_instancing
            // Single-pass instanced stereo. Without these the lines render into one eye
            // only — the classic VR overlay bug.
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half _Strength;
            CBUFFER_END

            Varyings RayVert(Attributes input)
            {
                Varyings o = (Varyings)0;

                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.color = input.color;

                return o;
            }

            half4 RayFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half4 col = input.color;
                col.a *= _Strength;

                // Collapsed segments are written as clear; discarding them costs less
                // than blending a fully transparent line.
                clip(col.a - 0.004h);

                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
