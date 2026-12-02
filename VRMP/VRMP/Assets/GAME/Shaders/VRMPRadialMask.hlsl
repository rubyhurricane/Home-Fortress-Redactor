// VRMPRadialMask.hlsl
// The disc-around-the-raycast-hit maths, shared by every VRMP shader that wants it.
//
// Kept in its own file because there are now three consumers with nothing else in
// common: the unlit PassthroughWindowDecorRadial film pass, and the Lit variant's
// forward + depth passes. Duplicating a falloff in three places is how the two ends
// of a fade drift apart.
//
// THE GLOBALS
// Set once per frame by Scripts/Build/RaycastDecorHighlight.cs. Declared OUTSIDE any
// UnityPerMaterial CBUFFER on purpose: Shader.SetGlobal* does not write into a
// material's constant buffer, and with the SRP Batcher active a global declared inside
// UnityPerMaterial silently reads back as zero.
//
// _VRMPHitPos[i].xyz = world-space hit point, .w = strength of that hand's hit
//   (0 = not pointing, 1 = pointing; ramped by C# so the disc fades instead of popping).
//   Index 0 = left hand, 1 = right.

#ifndef VRMP_RADIAL_MASK_INCLUDED
#define VRMP_RADIAL_MASK_INCLUDED

// URP's built-in uniforms. Nothing here reads the camera any more — the distance
// fade measures from the player's feet — but this keeps the file self-contained for
// the transform and lighting macros it does use, and for anyone including it
// somewhere new. Both current includers pull in Core.hlsl first anyway.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/UnityInput.hlsl"

float4 _VRMPHitPos[2];
float  _VRMPHitRadius;
float  _VRMPHitSoftness;

// Brightness of the hand discs, 0..1.
//
// Mirrors _VRMPPlayerStrength so the two sources can be dimmed independently.
// Without it the hand disc had no strength of its own, and because the sources are
// combined with max() the player's pool set a floor under it: inside the pool the
// hand disc could not read any brighter than the glow, so turning the glow down
// took the pointer highlight with it.
float  _VRMPHitStrength;

// The player's own glow: a third source, centred on the player rather than on a ray.
//
// xyz = world position (the player's feet — see RaycastDecorHighlight), w = strength.
// Separate radius/softness/strength from the hand discs because it is a different shape
// of thing: a wide, faint pool that says "you are here", not a tight bright spot that
// says "you are pointing here".
float4 _VRMPPlayerPos;
float  _VRMPPlayerRadius;
float  _VRMPPlayerSoftness;
float  _VRMPPlayerStrength;

// Distance fade: the surface thins out the further it is from the player.
//
// MEASURED FROM THE PLAYER'S FLOOR POSITION. THE CAMERA IS NEVER USED.
//
// _WorldSpaceCameraPos is the head, and measuring from it has two visible faults.
// It is per-eye, so the two eyes fade by slightly different distances and the
// boundary does not fuse cleanly in stereo. Worse, the head moves independently of
// where the player is standing: crouch, lean or just look down and the lit patch
// slides and tilts under you, because a head 1.6 m up is further from the floor at
// its feet than from the floor two metres ahead — the pool comes out as an ellipse
// that swims when you move your head.
//
// _VRMPPlayerPos is the head dropped to floor level (RaycastDecorHighlight applies
// Player Height Offset), so the pool is a true circle centred on where the player
// actually stands, identical in both eyes, and steady while they look around.
//
// NO CAMERA FALLBACK, DELIBERATELY. An earlier version used the camera whenever the
// player position was unpublished, which is only true for the first frames of a
// session before the XR rig exists. That reintroduced exactly the head-centred
// lighting this replaced — briefly, but visibly, and on every startup. Returning 0
// instead means a surface is simply not lit until the game knows where the player
// is, which is the honest answer and lasts a frame or two.
//
// near = fully opaque at or closer than this; far = fully faded at or beyond it.
half VRMPDistanceFade(float3 positionWS, half nearDist, half farDist)
{
    // No player position yet: nothing to measure from, so nothing is lit.
    if (_VRMPPlayerPos.w <= 0.0) return 0.0h;

    // Guard the degenerate case: far <= near would divide by zero (or invert the fade).
    // Keeping a minimum band means "near == far" reads as a hard cut at that distance
    // rather than producing NaNs across the whole surface.
    float far = max(farDist, nearDist + 1e-4);

    float d = distance(_VRMPPlayerPos.xyz, positionWS);

    // 1 at/inside near, ramping to 0 at far. smoothstep gives an ease at both ends, which
    // reads better than a straight line for a fog-like falloff.
    return 1.0h - (half)smoothstep(nearDist, far, d);
}

// One soft sphere: 1 at the centre, falling to 0 at `radius`.
//
// Shared by the hand discs and the player glow so the two cannot drift apart — the edge
// of a hand disc and the edge of the player's pool are then the same kind of curve,
// which matters when they overlap.
half VRMPSphereFalloff(float3 positionWS, float3 centre, float radius, half softness)
{
    radius = max(radius, 1e-4);

    // Softness as a fraction of the radius, so a wider sphere keeps the same
    // proportional falloff instead of turning into a hard edge.
    //
    // Kept strictly below `radius`: with softness 0 the two edges would coincide and
    // smoothstep's (x - edge0) / (edge1 - edge0) divides by zero. A hair of a band
    // gives the hard edge that softness 0 asks for, without the NaN.
    float inner = min(radius * (1.0 - saturate(softness)), radius - 1e-5);

    float d = distance(centre, positionWS);

    // Rising ramp 0->1 across the falloff band, then inverted. Written this way round on
    // purpose: smoothstep with edge0 > edge1 (the obvious "smoothstep(radius, inner, d)")
    // is undefined in HLSL rather than a guaranteed flip, and compilers differ on it.
    return 1.0h - (half)smoothstep(inner, radius, d);
}

// Coverage of the raycast disc at a world position, in 0..1.
//
// radiusScale / softness come from the material so one material can be tuned
// independently of the global radius the driver publishes.
half VRMPRadialCoverage(float3 positionWS, half radiusScale, half softness)
{
    float radius = _VRMPHitRadius * radiusScale;

    // Two hands, combined with max(): where the discs overlap the result is full
    // strength once, rather than two contributions summing into a bright seam.
    half coverage = 0.0h;

    [unroll]
    for (int i = 0; i < 2; ++i)
    {
        float4 hit = _VRMPHitPos[i];

        // w = 0 means this hand contributes nothing. The skip also keeps a stale xyz
        // from an earlier frame from painting anything while the fade sits at zero.
        if (hit.w <= 0.0)
            continue;

        half c = VRMPSphereFalloff(positionWS, hit.xyz, radius, softness);
        coverage = max(coverage, c * (half)hit.w * (half)_VRMPHitStrength);
    }

    return coverage;
}

// Coverage of the player's glow at a world position, in 0..1.
//
// Deliberately NOT folded into VRMPRadialCoverage: the caller needs the two separately,
// because the player glow is scaled by its own strength before being combined. Merging
// them here would make "wide and faint" impossible to express — the max() would just
// take whichever was larger and the strength setting would do nothing.
//
// radiusScale lets a material widen or tighten the pool relative to the global value,
// mirroring how the hand disc works.
half VRMPPlayerCoverage(float3 positionWS, half radiusScale)
{
    if (_VRMPPlayerPos.w <= 0.0 || _VRMPPlayerStrength <= 0.0)
        return 0.0h;

    half c = VRMPSphereFalloff(positionWS, _VRMPPlayerPos.xyz,
                               _VRMPPlayerRadius * radiusScale,
                               (half)_VRMPPlayerSoftness);

    return c * (half)_VRMPPlayerPos.w * (half)_VRMPPlayerStrength;
}

#endif // VRMP_RADIAL_MASK_INCLUDED
