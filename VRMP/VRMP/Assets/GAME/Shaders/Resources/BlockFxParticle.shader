// BlockFxParticle.shader
// The particles of the clone / delete puff (BlockFx.cs): a soft round dot per particle,
// tinted by the particle's vertex colour. No texture — the disc is drawn from the UV.
//
// Built like OrthoAxisGuide.shader and HandRay.shader, for the same reasons: it lives in
// Resources so a player build keeps it (no material in a scene references it); ZTest
// LEqual so the puff is hidden by walls in front of it; queue Transparent with
// sortingOrder -1 from C# so menus cover it; stereo-instanced so both eyes see it.

Shader "VRMP/BlockFxParticle"
{
    Properties
    {
        _Softness("Edge Softness", Range(0.01, 1.0)) = 0.6
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
        }

        Pass
        {
            Name "BlockFxParticle"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex FxVert
            #pragma fragment FxFrag

            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4  color      : COLOR;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4  color      : COLOR;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half _Softness;
            CBUFFER_END

            Varyings FxVert(Attributes input)
            {
                Varyings o = (Varyings)0;

                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.color = input.color;
                o.uv = input.uv;
                return o;
            }

            half4 FxFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                // 0 at the centre of the quad, 1 at the inscribed circle's edge.
                float r = length(input.uv * 2.0 - 1.0);
                half disc = 1.0h - smoothstep(1.0 - _Softness, 1.0, r);

                half4 col = input.color;
                col.a *= disc;
                return col;
            }
            ENDHLSL
        }
    }
}
