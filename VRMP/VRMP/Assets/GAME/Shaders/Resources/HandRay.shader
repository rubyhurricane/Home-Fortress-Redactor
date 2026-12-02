// HandRay.shader
// The hand's pointing ray: a thin, pale, see-through line drawn by HandRaycaster.
//
// WHY IT LIVES IN A Resources FOLDER
// Nothing in any scene references this shader — HandRaycaster builds its material at
// runtime — so a player build would strip it, and Shader.Find succeeds in the Editor
// regardless (see FloorWireOverlay for how that reaches a headset). Anything under a
// Resources folder ships with the build, and Resources.Load<Shader>("HandRay") finds it,
// with no entry in Always Included Shaders to keep in sync.
//
// DEPTH-TESTED, UNLIKE THE OVERLAYS
// ZTest LEqual: the ray disappears into walls and blocks instead of being painted across
// them. It still writes no depth — it is a 5 mm transparent line, and writing depth would
// punch it into everything drawn after it.
//
// BEHIND THE MENUS — UNLESS IT IS POINTING AT ONE
// The menus are world-space canvases in queue 3000 that write no depth, so depth cannot
// order the ray against them. Ordering does: this stays in queue Transparent and
// HandRaycaster switches the renderer's sortingOrder per frame — -1 (under the menus, at
// 0) while the ray is in the world, so a panel covers it; +1 while it ends ON a panel, so
// the player sees it reach the button. It stops at the panel, so drawing on top never
// shows it passing through. Queue Overlay would paint it over every menu all the time —
// the floor wireframe's bug.
//
// _Dot = 1 turns the same shader into the round hit dot: a square line segment, faded by
// distance from its centre instead of across its width.
//
// COLOUR
// Per-vertex colour from the LineRenderer's gradient (the miss ray fades out at its
// tail) times _Color. _Color is NOT [HDR]: palette colours are sRGB, and an HDR colour
// is stored linear, which renders palette values pale.

Shader "VRMP/HandRay"
{
    Properties
    {
        _Color("Color", Color) = (0.976, 0.976, 0.976, 0.55)
        _EdgeSoftness("Edge Softness", Range(0.0, 1.0)) = 0.5
        [Toggle] _Dot("Round Dot", Float) = 0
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
            Name "HandRay"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex RayVert
            #pragma fragment RayFrag

            #pragma multi_compile_instancing
            // Single-pass instanced stereo. Without these the line renders into one eye
            // only — the classic VR overlay bug.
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
                half  _EdgeSoftness;
                half  _Dot;
            CBUFFER_END

            Varyings RayVert(Attributes input)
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

            half4 RayFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half4 col = input.color * _Color;

                // LineRenderer (Stretch) puts uv.y across the width, 0..1. Soften only the
                // outer part of the cross-section: a fully soft profile on a 5 mm line
                // leaves almost nothing visible a few metres out.
                half across = 1.0h - abs(input.uv.y * 2.0h - 1.0h);
                // The dot: distance from the centre of a square segment, so it reads round.
                half radial = 1.0h - length(input.uv * 2.0h - 1.0h);
                half profile = lerp(across, radial, _Dot);
                col.a *= saturate(profile / max(_EdgeSoftness, 0.001h));

                clip(col.a - 0.004h);
                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
