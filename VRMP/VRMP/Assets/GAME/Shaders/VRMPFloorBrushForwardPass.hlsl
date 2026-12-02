// VRMPFloorBrushForwardPass.hlsl
// Wraps URP's stock LitPassFragment so the fragment's world position reaches
// VRMPFloorBrushInput.hlsl's InitializeStandardLitSurfaceData override.
//
// Identical in shape to VRMPLitRadialForwardPass.hlsl — see that file for why a
// wrapper rather than a fork. One added statement, in the fragment stage, before
// the stock pass samples the surface.

#ifndef VRMP_FLOOR_BRUSH_FORWARD_PASS_INCLUDED
#define VRMP_FLOOR_BRUSH_FORWARD_PASS_INCLUDED

#define LitPassFragment VRMP_URP_FloorLitPassFragment
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
#undef LitPassFragment

void LitPassFragment(
    Varyings input
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out float4 outRenderingLayers : SV_Target1
#endif
)
{
    VRMP_SetFloorFragmentPositionWS(input.positionWS);

    VRMP_URP_FloorLitPassFragment(
        input
        , outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}

#endif // VRMP_FLOOR_BRUSH_FORWARD_PASS_INCLUDED
