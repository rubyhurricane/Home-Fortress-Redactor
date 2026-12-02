// WallSnapMarker.shader
// The "latched on" marker of the wall-height snap (WallHeightSnapMarker.cs): a flat bead
// and two level lines, drawn with this one unlit material so they fade together.
//
// Built like OrthoAxisGuide.shader, for the same reasons: it lives in Resources so a player
// build keeps it (nothing in a scene references it); queue Transparent with the renderers'
// sortingOrder at -1 so menus cover it (queue Overlay would paint it over every menu);
// stereo-instanced so both eyes see it.
//
// ZTest Always: the marker sits ON the top edge of two walls, half inside them. With a
// depth test the wall would swallow the bead and z-fight the lines. It is a guide, drawn
// over the geometry it describes.
//
// Colour = _Color * vertex colour. The LineRenderer's start/end colour is what fades the
// level lines out toward their tips; the bead's mesh carries plain white.
// _Color is NOT [HDR]: palette colours are sRGB.

Shader "VRMP/WallSnapMarker"
{
    Properties
    {
        _Color("Color", Color) = (0.847, 0.259, 0.075, 1)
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
            Name "WallSnapMarker"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex MarkerVert
            #pragma fragment MarkerFrag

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
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
            CBUFFER_END

            Varyings MarkerVert(Attributes input)
            {
                Varyings o = (Varyings)0;

                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                // Every mesh drawn with this material carries white vertex colours (the bead's
                // are written by C#): a missing COLOR stream is not guaranteed to read as 1.
                o.color = input.color;
                return o;
            }

            half4 MarkerFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half4 col = _Color * input.color;
                clip(col.a - 0.004h);
                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
