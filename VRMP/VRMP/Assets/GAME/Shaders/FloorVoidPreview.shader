// FloorVoidPreview.shader
// The Void tool's preview: the triangles the trigger would cut, and the floor the
// grip would add, drawn as flat fills over the surface before either happens.
//
// A SEPARATE MESH AND SHADER, NOT ANOTHER EFFECT ON THE FLOOR. The surface shader
// can only tint by distance from the brush point, which is not what the tool does:
// it cuts whole triangles by their centroid and grows whole lattice cells, so a
// round tint promises a shape the edit never has — and it cannot show the cells
// that do not exist yet at all. FloorVoidPreview builds this mesh from the exact
// triangles and cells the next frame of the stroke would touch.
//
// Vertex colour RED carries the kind: 0 = will be removed, 1 = will be added.
// The colours themselves are material properties (Assets/Resources/
// FloorVoidPreview.mat), so they are tuned in the inspector, not in code. They
// come from the game's palette: orange #D84213 for removal, pink #EECBE6 for
// addition.
//
// HATCHED, NOT FLAT. A solid fill over a patch of floor read as a painted slab
// rather than an indication. Diagonal stripes say "this is marked" and let the
// surface show between them. The stripes are laid in the level's own XZ, in
// metres, so they stay fixed to the floor instead of swimming with the head, and
// the two kinds lean opposite ways — removal "/", addition "\" — so they differ
// by more than colour alone.
//
// ZTest LEqual, unlike the wireframe: the preview sits ON the surface and should be
// hidden by a wall in front of it like the surface is. The floor itself writes no
// depth (it is transparent), so it never hides the preview lying on it.
//
// Queue Transparent with renderer sorting order -1, the same slot as the wire:
// after the floor surface (-2), before the menus (0). See FloorLevel.SurfaceSortingOrder.

Shader "VRMP/FloorVoidPreview"
{
    Properties
    {
        // Palette: orange #D84213, pink #EECBE6. Alpha is the stripes' strength.
        // NOT [HDR]: an HDR colour is stored and sent as LINEAR, so the palette's
        // sRGB values went in unconverted and rendered pale and washed out
        // (measured: the orange stripe came out #CE7944 instead of near #D84213).
        // Plain colours are sRGB, like the palette, and Unity linearises them.
        _CutColor("Will Be Removed", Color) = (0.847, 0.259, 0.075, 0.75)
        _AddColor("Will Be Added", Color) = (0.933, 0.796, 0.902, 0.65)

        // Stripes, in metres of floor.
        _StripePeriod("Stripe Spacing (m)", Float) = 0.1
        _StripeFill("Stripe Width (0-1 of spacing)", Range(0.05, 0.95)) = 0.45
        // Strength of the gaps between stripes, relative to the stripes. A little
        // fill keeps the marked area readable as one region, not loose lines.
        _GapAlpha("Gap Strength", Range(0.0, 1.0)) = 0.2
        // Slow drift of the stripes along their own direction, in metres a second:
        // movement reads as "pending" without the whole patch blinking.
        _StripeScroll("Stripe Drift (m/s)", Float) = 0.04

        // A gentle breathing of alpha on top, for the same reason.
        _PulseSpeed("Pulse Speed", Float) = 3.0
        _PulseDepth("Pulse Depth", Range(0.0, 1.0)) = 0.2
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
            Name "FloorVoidPreview"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            // 3.0 for fwidth, which keeps the stripe edges smooth at any distance.
            #pragma target 3.0
            #pragma vertex PreviewVert
            #pragma fragment PreviewFrag

            // Single-pass instanced stereo — without it the preview draws in one eye.
            #pragma multi_compile_instancing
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
                half   kind       : TEXCOORD0;
                float2 planeOS    : TEXCOORD1;   // level-space XZ, metres
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _CutColor;
                half4 _AddColor;
                float _StripePeriod;
                half  _StripeFill;
                half  _GapAlpha;
                float _StripeScroll;
                float _PulseSpeed;
                half  _PulseDepth;
            CBUFFER_END

            Varyings PreviewVert(Attributes input)
            {
                Varyings o = (Varyings)0;

                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.kind = input.color.r;
                o.planeOS = input.positionOS.xz;
                return o;
            }

            half4 PreviewFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half kind = saturate(input.kind);
                half4 col = lerp(_CutColor, _AddColor, kind);

                // Distance across the stripes, in metres: removal leans "/",
                // addition "\". The 1/sqrt(2) makes the spacing true metres.
                float2 p = input.planeOS;
                float across = (kind > 0.5h ? p.x - p.y : p.x + p.y) * 0.70710678;

                float period = max(_StripePeriod, 1e-3);
                float s = (across + _Time.y * _StripeScroll) / period;

                // Triangle wave, 0 at a stripe's centre and 1 halfway between two:
                // continuous across the wrap, so the edges need no special case.
                float tri = abs(frac(s) - 0.5) * 2.0;
                float aa = max(fwidth(tri), 1e-4);
                half stripe = 1.0h - (half)smoothstep(_StripeFill - aa, _StripeFill + aa, tri);

                col.a *= lerp(_GapAlpha, 1.0h, stripe);

                half pulse = 0.5h + 0.5h * (half)sin(_Time.y * _PulseSpeed);
                col.a *= 1.0h - _PulseDepth * pulse;

                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
