// VRMPLitRadialInput.hlsl
// A drop-in replacement for URP's LitInput.hlsl that multiplies surface alpha by the
// raycast disc. Included INSTEAD of LitInput.hlsl by LitRadial.shader.
//
// WHY THIS SHAPE, AND NOT A COPY OF LitForwardPass
// The obvious approach — copy LitForwardPass.hlsl and edit the fragment — means owning
// a copy of URP's lighting plumbing: GI macros that branch across LIGHTMAP_ON /
// DYNAMICLIGHTMAP_ON / probe volumes, shadow-coord selection, decals, APV occlusion,
// DEBUG_DISPLAY. All of it changes between URP versions, and a stale copy fails as
// wrong lighting rather than a compile error.
//
// Instead every stock pass is included UNMODIFIED. The single hook is that URP funnels
// all material sampling through InitializeStandardLitSurfaceData(uv, outSurfaceData) —
// so this file includes the real LitInput.hlsl, renaming that one function out of the
// way, and defines its own on top. Lighting, shadows, GI and fog stay URP's code.
//
// THE POSITION PROBLEM
// InitializeStandardLitSurfaceData receives only a UV — but the disc is measured in
// world space (see VRMPRadialMask.hlsl for why UV space is wrong for stretched wall
// blocks). There is no way to widen that signature without forking the pass, so the
// world position travels in a static global that the vertex stage writes and the
// fragment stage reads, per invocation.
//
// That is safe here for one specific reason: a fragment shader invocation is a single
// sequential program, and the write happens in the same invocation that reads it, before
// the read. It is NOT shared state between pixels — each invocation has its own copy of
// the static. What it must never become is a value written in the VERTEX stage and read
// in the FRAGMENT stage: those are separate programs, and the value would not survive.
// Hence VRMP_SetFragmentPositionWS is called from the fragment entry point below.

#ifndef VRMP_LIT_RADIAL_INPUT_INCLUDED
#define VRMP_LIT_RADIAL_INPUT_INCLUDED

// Push URP's own implementation aside so we can wrap it. The include below then compiles
// its function under the renamed symbol, leaving the real name free for ours.
#define InitializeStandardLitSurfaceData VRMP_URP_InitializeStandardLitSurfaceData
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
#undef InitializeStandardLitSurfaceData

#include "Assets/GAME/Shaders/VRMPRadialMask.hlsl"

// Material knobs for the disc. These are NOT in UnityPerMaterial: LitInput.hlsl above
// already opened and closed that CBUFFER with URP's exact layout, and appending to it
// from here is impossible. Declaring them outside costs SRP Batcher compatibility for
// this shader, which is the price of reusing URP's input file wholesale.
half _RadiusScale;
half _EdgeSoftness;
half _UseGlobalSoftness;
half _InvertRadial;
half _MinAlpha;

// Two-colour tinting. _BaseColor is left to URP (it is part of UnityPerMaterial and
// multiplies the albedo as usual); these two ride on top of it so the base map still
// shows through both.
half4 _RadialBaseColor;      // away from the disc
half4 _RadialHighlightColor; // at the centre of the disc

// Per-material scale on the player glow's radius, mirroring _RadiusScale for the hand
// disc. Its STRENGTH is global (on the driver) rather than per-material: "how bright is
// the player's presence" is a property of the scene, and having each wall answer it
// differently is how the effect stops reading as one pool of light.
half _PlayerRadiusScale;

// Distance fade, measured from the viewer.
half _DistanceFadeEnabled;
half _FadeNearDistance;
half _FadeFarDistance;
half _FadeMinAlpha;

// Per-invocation carrier for the fragment's world position. See the header note: written
// and read inside one fragment invocation only.
static float3 _VRMP_FragmentPositionWS = float3(0, 0, 0);

void VRMP_SetFragmentPositionWS(float3 positionWS)
{
    _VRMP_FragmentPositionWS = positionWS;
}

// How much the disc covers this fragment, in 0..1, BEFORE the _MinAlpha floor.
//
// Kept separate from the alpha because the two want different numbers: the tint must
// follow the disc's true shape, while the alpha wants the floor mixed in. Using the
// floored value for the tint would smear the highlight colour across the whole surface
// whenever _MinAlpha > 0 — which is exactly the configuration in use.
half VRMP_DiscCoverage()
{
    half soft = _UseGlobalSoftness > 0.5h ? (half)_VRMPHitSoftness : _EdgeSoftness;
    half coverage = VRMPRadialCoverage(_VRMP_FragmentPositionWS, _RadiusScale, soft);

    // Inverted: opaque everywhere EXCEPT the disc, i.e. the ray bores a hole in the
    // surface rather than painting one.
    if (_InvertRadial > 0.5h)
        coverage = 1.0h - coverage;

    // The player's glow, folded in as a third source.
    //
    // Combined with max(), like the two hands are: the pool and a hand disc overlapping
    // must not sum into a brighter ring than either. Because the player's contribution is
    // already scaled by its own strength, a wide-and-faint pool leaves a hand disc fully
    // visible inside it — which is the whole point of giving it a separate strength.
    //
    // Added AFTER the invert so that inverting punches a hole under the ray without also
    // inverting the player's pool, which would fill the room instead of lighting a patch
    // of it. The two settings are independent by design.
    coverage = max(coverage, VRMPPlayerCoverage(_VRMP_FragmentPositionWS, _PlayerRadiusScale));

    return coverage;
}

// The alpha multiplier: the disc, floored so the surface can stay faintly visible
// outside it, then thinned by distance from the viewer.
half VRMP_CurrentAlpha(half discCoverage)
{
    half a = max(discCoverage, _MinAlpha);

    if (_DistanceFadeEnabled > 0.5h)
    {
        half fade = VRMPDistanceFade(_VRMP_FragmentPositionWS,
                                     _FadeNearDistance, _FadeFarDistance);

        // Lerp toward _FadeMinAlpha rather than multiplying to zero, so a distant surface
        // can be set to stay faintly present instead of disappearing outright.
        a *= lerp(_FadeMinAlpha, 1.0h, fade);
    }

    // THE POINTER SURVIVES THE FADE.
    //
    // The fade measures from the player's feet, so multiplying it into everything
    // made the hand disc disappear past Fade Far — the highlight worked near the
    // player and nowhere else, which reads as "the hand highlight only works inside
    // the player's glow".
    //
    // The fade's job is to stop a surface's AMBIENT visibility running to the
    // horizon. Where the player is pointing is a different statement, and a ray that
    // reaches twenty metres should still mark what it hits.
    //
    // Re-applied from the raw hand discs, not from discCoverage: that already has the
    // player's pool folded in, and restoring the pool here would undo the fade for it
    // as well — the wide faint glow would come back at full strength everywhere.
    // Skipped when inverted: there the disc REMOVES alpha rather than adding it, so
    // restoring it would fill in the hole the ray is meant to bore.
    if (_InvertRadial <= 0.5h)
    {
        half soft = _UseGlobalSoftness > 0.5h ? (half)_VRMPHitSoftness : _EdgeSoftness;
        a = max(a, VRMPRadialCoverage(_VRMP_FragmentPositionWS, _RadiusScale, soft));
    }

    return a;
}

inline void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData outSurfaceData)
{
    // Everything normal first — albedo, normal map, metallic, emission, detail maps.
    VRMP_URP_InitializeStandardLitSurfaceData(uv, outSurfaceData);

    half disc  = VRMP_DiscCoverage();
    half alpha = VRMP_CurrentAlpha(disc);

    // Tint: base colour away from the ray, highlight colour under it. The same falloff
    // that shapes the alpha drives the blend, so the colour change lines up with the
    // disc's soft edge instead of being a separate ring.
    //
    // Multiplied into the albedo rather than replacing it, so a base map / _BaseColor
    // still reads through. Use white to leave the albedo untouched.
    half3 tint = lerp(_RadialBaseColor.rgb, _RadialHighlightColor.rgb, disc);
    outSurfaceData.albedo *= tint;

    // The colours' own alpha scales the surface too, which is what lets a material fade
    // its base out while keeping the highlight solid (or the reverse).
    alpha *= lerp(_RadialBaseColor.a, _RadialHighlightColor.a, disc);

    outSurfaceData.alpha *= alpha;

    // AlphaModulate is what makes premultiplied/additive blend modes behave; URP applied
    // it inside the call above against the UNSCALED alpha, so albedo has to follow the
    // alpha down or the surface stays at full brightness as it fades.
    outSurfaceData.albedo = AlphaModulate(outSurfaceData.albedo, alpha);

    // Emission is added after lighting and ignores alpha entirely — without this an
    // emissive material would keep glowing at full strength outside the disc. Tinted to
    // match, so an emissive material picks up the highlight colour as well.
    outSurfaceData.emission *= tint * alpha;
}

#endif // VRMP_LIT_RADIAL_INPUT_INCLUDED
