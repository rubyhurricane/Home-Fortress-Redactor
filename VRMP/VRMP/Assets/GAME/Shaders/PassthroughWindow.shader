// PassthroughWindow.shader
// A depth-mask "window into passthrough". The block writes depth but no color
// (ColorMask 0) and renders BEFORE normal geometry (Queue "Geometry-1"). Any
// opaque block drawn afterwards fails the depth test where this window is, so it
// isn't drawn — leaving the camera's transparent background there, through which
// the underlay passthrough (real world) shows.
//
// Objects IN FRONT of the window still draw normally (closer depth passes).
//
// URP-compatible, unlit, single-pass. Use on a material for transparent blocks.

Shader "VRMP/PassthroughWindow"
{
    SubShader
    {
        // Render just before regular opaque geometry so it masks blocks drawn after.
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry-1"
            "RenderPipeline" = "UniversalPipeline"
        }

        Pass
        {
            Name "DepthMask"

            // Write depth, draw no color.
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
    }
}
