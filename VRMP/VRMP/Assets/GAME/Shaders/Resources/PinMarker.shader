// PinMarker.shader
// The pin-mode marker bead (PinController): a flat-coloured sphere whose colour says
// only whether the point is pinned, plus an optional hard RIM drawn on the bead itself
// to mark the one the ray is on.
//
// WHY A RIM ON THE BEAD, NOT A SEPARATE OUTLINE OBJECT
// An inverted-hull outline (a bigger sphere with its front faces culled) shows its FAR
// inner surface, which lies deeper than the bead's centre. Markers sit on corners and
// faces, half sunk into the block, so the block's face covered that rim almost entirely.
// Painting the rim on the bead's own front surface puts it at the bead's depth: the block
// cuts it exactly where it cuts the bead, which is what an outline of the bead should do.
//
// THE RIM IN SILHOUETTE UNITS
// For a sphere, r = sqrt(1 - NdotV^2) is how far a pixel sits from the disc's centre as a
// fraction of the silhouette radius (exact in orthographic view, close enough at marker
// distances). Pixels with r > 1 - _RimWidth are rim. C# grows the hovered bead by g and
// sets _RimWidth = 1 - 1/g, so the inner coloured disc keeps the un-hovered size and the
// rim reads as an outline added around it. The edge is antialiased over one pixel.
//
// Unlit and flat like the URP Unlit materials it replaces. Lives in Resources so a player
// build keeps it (it is only ever created from code); stereo-instanced for Quest/PICO.
// Colours are NOT [HDR]: palette colours are sRGB.

Shader "VRMP/PinMarker"
{
    Properties
    {
        _BaseColor("Base Color", Color) = (0.937, 0.812, 0.906, 1)
        _RimColor("Rim Color", Color) = (0.553, 0.373, 0.725, 1)
        _RimWidth("Rim Width (fraction of radius)", Range(0.0, 0.9)) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "PinMarker"
            Tags { "LightMode" = "UniversalForward" }

            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex MarkerVert
            #pragma fragment MarkerFrag

            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _RimColor;
                half  _RimWidth;
            CBUFFER_END

            Varyings MarkerVert(Attributes input)
            {
                Varyings o = (Varyings)0;

                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS   = TransformObjectToWorldNormal(input.normalOS);
                return o;
            }

            half4 MarkerFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                // Per eye: GetCameraPositionWS is the eye being rendered.
                float3 n = normalize(input.normalWS);
                float3 v = normalize(GetCameraPositionWS() - input.positionWS);
                float ndv = saturate(dot(n, v));

                // Distance from the disc centre, in silhouette radii. Derivative taken
                // before any branch.
                float r  = sqrt(saturate(1.0 - ndv * ndv));
                float aa = max(fwidth(r), 1e-4);

                float edge = 1.0 - _RimWidth;
                float rim  = _RimWidth > 0.0001h ? smoothstep(edge - aa, edge + aa, r) : 0.0;

                return half4(lerp(_BaseColor.rgb, _RimColor.rgb, rim), 1.0h);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
