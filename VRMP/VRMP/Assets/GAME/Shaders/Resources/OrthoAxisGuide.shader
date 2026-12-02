// OrthoAxisGuide.shader
// The ORTHO move guide (OrthoAxisGuide.cs): a thin dash-dot centre line, the drafting
// convention for an axis, along the one axis a dragged object is held to.
//
// Built like HandRay.shader, for the same reasons: it lives in Resources so a player
// build keeps it; ZTest LEqual so it vanishes into walls and inside the dragged object
// instead of being painted across them; queue Transparent with sortingOrder -1 so menus
// cover it (queue Overlay would paint it over every menu); stereo-instanced so both eyes
// see it.
//
// PATTERN IN METRES
// The LineRenderer stretches uv.x over the whole segment, and C# sets _Length to that
// segment's length, so s = (uv.x - 0.5) * _Length is the signed distance in metres from
// the grab point along the axis. The dash-dot repeats every _Period. Edges are softened
// over one pixel (fwidth), and once a whole period shrinks to a few pixels the pattern
// gives way to its average density — far off it would only shimmer.
//
// "INFINITE"
// Alpha fades with |s| between _FadeStart and _FadeEnd, so the line has no visible end.
//
// _Color is NOT [HDR]: palette colours are sRGB (see the hand ray).

Shader "VRMP/OrthoAxisGuide"
{
    Properties
    {
        _Color("Color", Color) = (0.976, 0.976, 0.976, 0.7)
        _Length("Segment Length (m)", Float) = 200
        _Period("Pattern Period (m)", Float) = 0.098
        _Dash("Dash (m)", Float) = 0.06
        _Gap("Gap (m)", Float) = 0.015
        _DotLen("Dot (m)", Float) = 0.008
        _FadeStart("Fade Start (m)", Float) = 3
        _FadeEnd("Fade End (m)", Float) = 40
        _EdgeSoftness("Edge Softness", Range(0.0, 1.0)) = 0.5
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
            Name "OrthoAxisGuide"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex GuideVert
            #pragma fragment GuideFrag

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
                half4 _Color;
                float _Length;
                float _Period;
                float _Dash;
                float _Gap;
                float _DotLen;
                float _FadeStart;
                float _FadeEnd;
                half  _EdgeSoftness;
            CBUFFER_END

            Varyings GuideVert(Attributes input)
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

            // Coverage of the interval [a, b] at u, softened over w either side.
            float Segment(float u, float a, float b, float w)
            {
                return saturate(min(u - a, b - u) / w + 0.5);
            }

            half4 GuideFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                // Metres from the grab point along the axis. Derivatives before any branch.
                float s = (input.uv.x - 0.5) * _Length;
                float w = max(fwidth(s), 1e-5);

                // Dash at the start of each period, then gap, dot, gap. The dash is also
                // tested one period back so its leading edge is not cut at the wrap.
                float u = s - floor(s / _Period) * _Period;
                float dotA = _Dash + _Gap;
                float cover = max(max(Segment(u, 0.0, _Dash, w),
                                      Segment(u, _Period, _Period + _Dash, w)),
                                  Segment(u, dotA, dotA + _DotLen, w));

                // A period only a few pixels long: show its average density instead.
                float average = (_Dash + _DotLen) / _Period;
                cover = lerp(cover, average, saturate(w * 8.0 / _Period - 0.5));

                half4 col = input.color * _Color;
                col.a *= cover;
                col.a *= 1.0 - smoothstep(_FadeStart, _FadeEnd, abs(s));

                // Soft across the width, as the hand ray.
                half across = 1.0h - abs(input.uv.y * 2.0h - 1.0h);
                col.a *= saturate(across / max(_EdgeSoftness, 0.001h));

                clip(col.a - 0.004h);
                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
