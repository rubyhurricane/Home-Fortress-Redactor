// NavRunner.shader
// The little runner balls of navigation mode (NavRunners.cs) and their trails.
//
// Built like HandRay.shader and BlockFxParticle.shader, for the same reasons: it lives in
// Resources so a player build keeps it (no material in a scene references it); ZTest
// LEqual so walls in front hide the runners; queue Transparent with sortingOrder -1 from
// C# so menus cover them; stereo-instanced so both eyes see them.
//
// ONE SHADER, TWO SHAPES
//   _Trail = 0  the ball: a sphere mesh, flat _Color with a soft rim so it reads as round.
//               Vertex colour is NOT used — the built-in sphere has no colour channel, and
//               what a missing channel reads as is platform-dependent.
//   _Trail = 1  the trail: TrailRenderer geometry, _Color times the gradient's vertex
//               colour (its alpha fades the tail), softened across the width (uv.y).
//
// _Color is NOT [HDR]: palette colours are sRGB, and an HDR colour is stored linear,
// which renders palette values pale.

Shader "VRMP/NavRunner"
{
    Properties
    {
        _Color("Color", Color) = (0.847, 0.259, 0.075, 1)
        _Rim("Rim Darkening", Range(0.0, 1.0)) = 0.45
        [Toggle] _Trail("Trail", Float) = 0
        // Back for the sphere (its back faces would blend through it), Off for the trail
        // (TrailRenderer's winding depends on the direction of travel).
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "NavRunner"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex RunVert
            #pragma fragment RunFrag

            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4  color      : COLOR;
                float2 uv         : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float3 viewWS     : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half  _Rim;
                half  _Trail;
                half  _Cull;
            CBUFFER_END

            Varyings RunVert(Attributes input)
            {
                Varyings o = (Varyings)0;

                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(posWS);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.viewWS = GetWorldSpaceViewDir(posWS);
                o.color = input.color;
                o.uv = input.uv;
                return o;
            }

            half4 RunFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                if (_Trail > 0.5h)
                {
                    half4 col = input.color * _Color;
                    // TrailRenderer puts uv.y across the width, 0..1.
                    half across = 1.0h - abs(input.uv.y * 2.0h - 1.0h);
                    col.a *= saturate(across * 2.0h);
                    clip(col.a - 0.004h);
                    return col;
                }

                half ndv = saturate(dot(normalize(input.normalWS), normalize(input.viewWS)));
                half shade = lerp(1.0h - _Rim, 1.0h, ndv);
                return half4(_Color.rgb * shade, _Color.a);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
