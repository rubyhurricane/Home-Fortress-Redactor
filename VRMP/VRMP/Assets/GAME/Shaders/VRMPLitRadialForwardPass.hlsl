// VRMPLitRadialForwardPass.hlsl
// Wraps URP's stock LitPassFragment so the disc's world position is available to
// VRMPLitRadialInput.hlsl's InitializeStandardLitSurfaceData override.
//
// WHY A WRAPPER AND NOT A FORK
// URP calls InitializeStandardLitSurfaceData(uv, ...) before InitializeInputData(...),
// so at the moment the surface alpha is computed there is no InputData and no hook that
// carries a world position. Rather than fork the pass to widen that call, this file
// includes the stock pass unmodified and simply runs one statement before it: stash
// input.positionWS where the input override can read it.
//
// input.positionWS is read unconditionally by URP's own InitializeInputData in this
// pass (for fog and shadow coords), so it is always present in the forward Varyings —
// this is not relying on an optional interpolator.
//
// The shadow-caster, depth and meta passes are NOT wrapped: they do not shade, so the
// disc reaches them through alpha clipping instead (see LitRadial.shader).

#ifndef VRMP_LIT_RADIAL_FORWARD_PASS_INCLUDED
#define VRMP_LIT_RADIAL_FORWARD_PASS_INCLUDED

// Rename URP's fragment entry so ours can take the name the #pragma points at.
#define LitPassFragment VRMP_URP_LitPassFragment
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
#undef LitPassFragment

// Same signature as URP's, including the optional second render target — the pragma
// that enables it (_WRITE_RENDERING_LAYERS) is declared in the shader, so both variants
// must line up with what URP expects.
void LitPassFragment(
    Varyings input
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out float4 outRenderingLayers : SV_Target1
#endif
)
{
    // The one added statement. Must happen in the FRAGMENT stage (see the static-global
    // note in VRMPLitRadialInput.hlsl) and before the stock pass samples the surface.
    VRMP_SetFragmentPositionWS(input.positionWS);

    VRMP_URP_LitPassFragment(
        input
        , outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}

#endif // VRMP_LIT_RADIAL_FORWARD_PASS_INCLUDED
