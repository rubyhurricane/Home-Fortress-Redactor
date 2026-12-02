// VRMPFloorBrushInput.hlsl
// The floor's drop-in replacement for URP's LitInput.hlsl. Same rename-and-wrap
// technique as VRMPLitRadialInput.hlsl — see that file's header for the full
// reasoning; the short version is that every stock URP pass is included
// UNMODIFIED, and the only hook is that URP funnels all material sampling through
// InitializeStandardLitSurfaceData(uv, outSurfaceData).
//
// The world position reaches that UV-only function through a per-invocation static
// written in the FRAGMENT stage by VRMPFloorBrushForwardPass.hlsl. It is not
// shared state between pixels, and it must never be written in the vertex stage.

#ifndef VRMP_FLOOR_BRUSH_INPUT_INCLUDED
#define VRMP_FLOOR_BRUSH_INPUT_INCLUDED

#define InitializeStandardLitSurfaceData VRMP_URP_FloorInitializeStandardLitSurfaceData
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
#undef InitializeStandardLitSurfaceData

#include "Assets/GAME/Shaders/VRMPFloorBrushMask.hlsl"

// Outside UnityPerMaterial: LitInput.hlsl already opened and closed that CBUFFER
// with URP's exact layout. Costs SRP Batcher compatibility, which is the stated
// price of reusing URP's input file wholesale.
half _MinAlpha;
half _BrushRadiusScale;
half _HandRadiusScale;
half _HandSoftness;
half _PlayerRadiusScale;

// Per-level, set through a MaterialPropertyBlock by FloorSystem so inactive storeys
// stop responding to the brush. Without it the global disc lights every storey at
// once and the player cannot tell which one they are editing.
half _RespondToBrush;

half4 _BrushColor;
half4 _VoidColor;

half _DistanceFadeEnabled;
half _FadeNearDistance;
half _FadeFarDistance;
half _FadeMinAlpha;

static float3 _VRMP_FloorFragmentPositionWS = float3(0, 0, 0);

void VRMP_SetFloorFragmentPositionWS(float3 positionWS)
{
    _VRMP_FloorFragmentPositionWS = positionWS;
}

inline void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData outSurfaceData)
{
    VRMP_URP_FloorInitializeStandardLitSurfaceData(uv, outSurfaceData);

    half coverage = VRMPFloorCoverage(_VRMP_FloorFragmentPositionWS,
                                      _BrushRadiusScale, _PlayerRadiusScale);

    // The TOOL's disc on its own, kept separate from the total.
    //
    // Coverage decides how VISIBLE the floor is, and every source contributes to it
    // — hand ray, floor brush, player glow. The TINT is different: only the floor
    // tool has a colour to say something with (blue for raising ground, red for
    // cutting a hole). Driving the tint off the total would paint the ordinary
    // pointer highlight in the sculpting tool's colour, which claims the brush is
    // about to act when it is not.
    half toolCoverage = VRMPFloorDiscCoverage(_VRMP_FloorFragmentPositionWS,
                                              _BrushRadiusScale);

    // An inactive storey keeps its surface but stops reacting to the tool.
    coverage *= saturate(_RespondToBrush);
    toolCoverage *= saturate(_RespondToBrush);

    // The HAND RAY's disc on its own — the pointer highlight.
    //
    // Needed separately because the distance fade below must NOT touch it. The fade
    // measures from the player's feet, so multiplying it into everything killed the
    // pointer past Fade Far: point across the room and the spot under your ray
    // simply was not there. It worked near you and stopped working further out,
    // which reads as "the hand highlight only works inside the player's glow".
    //
    // The fade exists to stop the floor's ambient visibility running to the horizon.
    // That is a statement about the SURFACE, not about where the player may point —
    // a ray reaching twenty metres should still mark what it hits.
    //
    // The floor's OWN edge softness, not the global _VRMPHitSoftness the walls
    // use: the floor's spot is five times wider (see _HandRadiusScale), and at
    // the walls' 0.35 its rim read as a hard painted circle.
    half handCoverage = VRMPRadialCoverage(_VRMP_FloorFragmentPositionWS,
                                           _HandRadiusScale, _HandSoftness);
    handCoverage *= saturate(_RespondToBrush);

    // SUPPRESSED ONLY WHERE THE TOOL'S OWN DISC ALREADY COVERS THIS PIXEL.
    //
    // In the floor mode both discs can land on the same point, giving two concentric
    // circles: the tool's 0.5 m disc with a brighter 0.18 m core inside it, which
    // reads as the brush being much smaller than it is.
    //
    // ⚠ Scaled by toolCoverage, which is PER PIXEL — not by _VRMPFloorBrushPos.w,
    // which is a single global "the tool is aiming" flag. Using the flag switched
    // the pointer off across the WHOLE floor for as long as the mode was open, so
    // the hand highlight vanished everywhere the tool was not pointing. That is the
    // same "no highlight outside the player's radius" symptom, reintroduced by the
    // fix for the double disc.
    //
    // Per-pixel, the two statements compose correctly: inside the tool's disc the
    // tool wins, outside it the pointer is untouched.
    handCoverage *= 1.0h - saturate(toolCoverage);

    // The floor must stay visible everywhere — the disc is an accent here, not the
    // reveal it is on a wall. Hence a high _MinAlpha rather than the wall's ~0.
    half alpha = max(coverage, _MinAlpha);

    if (_DistanceFadeEnabled > 0.5h)
    {
        half fade = VRMPDistanceFade(_VRMP_FloorFragmentPositionWS,
                                     _FadeNearDistance, _FadeFarDistance);
        alpha *= lerp(_FadeMinAlpha, 1.0h, fade);
    }

    // Put the ACTIVE INDICATORS back, AFTER the fade.
    //
    // Both discs say "you are pointing here" and must read at full strength wherever
    // the ray lands, however far from the player. The fade's job is to stop the
    // floor's AMBIENT visibility running to the horizon — it is a statement about
    // the surface, not about how far the player may reach.
    //
    // The tool disc was missed the first time round: only the pointer was restored,
    // so the sculpting disc still died past Fade Far and the brush went invisible
    // exactly where the player had just been told they could still point.
    //
    // The player's glow is deliberately NOT restored here. It IS ambient — a wide
    // pool that says "you are here" — so it is the one source the fade should shape.
    alpha = max(alpha, max(handCoverage, toolCoverage));

    half3 tool = VRMPFloorTint(_BrushColor.rgb, _VoidColor.rgb);

    // White away from the tool, tool colour under it — so the base map reads through
    // normally and only the worked area is tinted.
    half3 tint = lerp(half3(1, 1, 1), tool, toolCoverage);
    outSurfaceData.albedo *= tint;

    outSurfaceData.alpha *= alpha;

    // Keeps premultiplied/additive blending correct: URP applied AlphaModulate above
    // against the unscaled alpha, so albedo has to follow the alpha down.
    outSurfaceData.albedo = AlphaModulate(outSurfaceData.albedo, alpha);

    // Emission is added after lighting and ignores alpha, so without this an
    // emissive floor would keep glowing at full strength outside the disc.
    outSurfaceData.emission *= tint * alpha;
}

#endif // VRMP_FLOOR_BRUSH_INPUT_INCLUDED
