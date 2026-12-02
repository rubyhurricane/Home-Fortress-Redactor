// VRMPFloorBrushMask.hlsl
// The floor's own brush/knife/selection highlight maths.
//
// WHY A SEPARATE SET OF GLOBALS FROM VRMPRadialMask
// The wall highlight (_VRMPHitPos etc.) is written unconditionally every LateUpdate
// by RaycastDecorHighlight, for BOTH hands, whatever mode the game is in. The floor
// brush needs a different radius, a different shape, and must not light up the walls.
// Sharing the globals would mean the two drivers fighting over the same registers
// every frame. Distinct names mean the two systems are simply independent.
//
// The PLAYER GLOW is deliberately NOT duplicated: this file includes VRMPRadialMask
// and reuses VRMPSphereFalloff / VRMPPlayerCoverage verbatim, so the player's pool
// looks identical on the floor and on the walls. Copying the falloff is how the two
// ends of a fade drift apart — the exact warning in that file's header.
//
// THE GLOBALS ARE OUTSIDE ANY CBUFFER, for the same reason as VRMPRadialMask's:
// Shader.SetGlobal* does not write into a material's constant buffer, and under the
// SRP Batcher a global declared inside UnityPerMaterial silently reads back as zero.

#ifndef VRMP_FLOOR_BRUSH_MASK_INCLUDED
#define VRMP_FLOOR_BRUSH_MASK_INCLUDED

#include "Assets/GAME/Shaders/VRMPRadialMask.hlsl"

// xyz = world point under the tool hand, w = strength (ramped in C# so the disc
// fades rather than pops; 0 whenever the mode is inactive or the ray is blocked).
float4 _VRMPFloorBrushPos;
float  _VRMPFloorBrushRadius;
float  _VRMPFloorBrushSoftness;

// 0 Brush, 1 Knife, 2 Void, 3 LineEdit — selects the tint below.
float  _VRMPFloorBrushMode;

// --- Disc -------------------------------------------------------------------
//
// XZ-ONLY DISTANCE, not the 3D sphere falloff the wall shader uses. A sphere
// pinches to an ellipse on a slope, and worse on a stair riser — exactly where the
// player is working. Measuring in plan keeps the brush a true circle on the ground
// however steep the surface under it is, which is also what the brush code itself
// does when it selects vertices, so what is drawn matches what is edited.
half VRMPFloorDiscCoverage(float3 positionWS, half radiusScale)
{
    if (_VRMPFloorBrushPos.w <= 0.0) return 0.0h;

    float dist   = length(positionWS.xz - _VRMPFloorBrushPos.xz);
    float radius = max(_VRMPFloorBrushRadius * radiusScale, 1e-4);

    // Kept strictly below radius: with softness 0 the two edges coincide and
    // smoothstep divides by zero.
    float inner  = min(radius * (1.0 - saturate(_VRMPFloorBrushSoftness)), radius - 1e-5);

    return (1.0h - (half)smoothstep(inner, radius, dist)) * (half)_VRMPFloorBrushPos.w;
}

// --- Brush reach ------------------------------------------------------------
//
// 1 where a Brush stroke started now would move a vertex sitting at this point,
// 0 elsewhere, scaled by the disc's fade so it ramps with the disc rather than
// popping. Read by VRMP/FloorWire to thicken the crosses of exactly the vertices
// the grip is about to lift.
//
// THE SAME TEST FloorBrushTool.BeginStroke APPLIES: plan distance strictly inside
// the radius, i.e. any falloff weight above zero. Binary, not graded by the
// falloff — a rim vertex that will move only a little still moves, and drawing it
// almost as thin as an untouched one would leave the player unsure whether it is
// in the stroke at all.
//
// The RAW radius, not the surface material's _BrushRadiusScale: that multiplier
// resizes the drawn disc, while this answers which vertices the stroke captures.
//
// Brush only. The Void tool cuts and grows triangles; it never moves a vertex, so
// highlighting vertices under its disc would promise an edit that is not coming.
half VRMPFloorBrushReach(float3 positionWS)
{
    if (_VRMPFloorBrushPos.w <= 0.0 || _VRMPFloorBrushMode > 0.5) return 0.0h;

    float dist = length(positionWS.xz - _VRMPFloorBrushPos.xz);
    return dist < _VRMPFloorBrushRadius ? (half)_VRMPFloorBrushPos.w : 0.0h;
}

// --- Editing guides: NOT HERE ---------------------------------------------
//
// The mesh's edges and vertices are drawn by a SEPARATE overlay mesh
// (FloorWireBuilder + VRMP/FloorWire), not by this shader.
//
// A world-space grid was tried here first and removed. It could only ever draw an
// idealised grid at the seed spacing — the moment the player cut anything with the
// knife, the lines they saw stopped matching the geometry they were editing, which
// is precisely when a guide has to be right. Barycentrics in a vertex channel would
// draw the true triangulation but cannot reach the fragment through URP's Varyings,
// and unsharing vertices to carry them would destroy the smooth shading
// FloorMeshBuilder exists to produce. See FloorWireBuilder's header.

// --- Combined ---------------------------------------------------------------

// max(), never sum: an overlapping disc and line must not add up into a brighter
// seam where they cross. Same rule, same reason, as VRMPRadialCoverage's two hands.
half VRMPFloorCoverage(float3 positionWS, half brushRadiusScale,
                       half playerRadiusScale)
{
    // The FLOOR TOOL's disc: only published while the floor mode is open.
    half c = VRMPFloorDiscCoverage(positionWS, brushRadiusScale);

    // THE HAND RAY'S DISC IS NOT HERE. It is applied by the caller AFTER the
    // distance fade, because the fade must not touch it: the fade measures from the
    // player's feet, so folding the pointer in here made it vanish past Fade Far —
    // the highlight worked near the player and nowhere else. See
    // VRMPFloorBrushInput.hlsl.

    c = max(c, VRMPPlayerCoverage(positionWS, playerRadiusScale));
    return c;
}

// Tool tint. Only two tools remain — Brush (0) and Void (2); 1 and 3 were the
// knife and the line editor, and their enum values are deliberately left unused so
// serialised inspector references do not shift. The mode therefore arrives as 0 or
// 2, and a single lerp over that range selects the colour.
half3 VRMPFloorTint(half3 brushCol, half3 voidCol)
{
    half m = saturate((half)_VRMPFloorBrushMode * 0.5h);   // 0 -> 0, 2 -> 1
    return lerp(brushCol, voidCol, m);
}

#endif // VRMP_FLOOR_BRUSH_MASK_INCLUDED
