// FloorWire.shader
// Unlit overlay that draws the floor's real triangulation as lines.
//
// A STANDALONE SHADER, NOT AN EXTENSION OF VRMP/FloorBrush.
// The surface shader wraps URP's Lit and therefore inherits URP's Varyings, which
// carries no channel this effect could use (see FloorWireBuilder's header). This
// one owns its whole vertex stage, so vertex COLOUR — the natural way to tag each
// segment's kind — is simply available. That is the entire reason the wireframe
// moved out of the surface shader and into its own mesh.
//
// DEPTH TEST IS A MATERIAL PROPERTY (_ZTest), LessEqual by default.
// The wire still draws through the FLOOR: the floor surface is transparent and
// writes no depth, so its far slope and the other storeys stay visible — the
// player is shaping a surface whose far slope is hidden behind its near one, and
// a guide you can only see on the side facing you is no guide at all. What it no
// longer does is show through WALLS AND BLOCKS: they write depth in their
// WindowMask pass, which a Render Objects feature runs before opaques, so by the
// time this transparent pass draws, their depth is there to hide it. Seen through
// every wall in the room the grid was too much to take in.
// The ceiling preview reuses this shader and sets _ZTest to Always: its contour
// lies on the wall tops and would sink into them. ZWrite Off, so it never
// occludes the world.
//
// QUEUE TRANSPARENT, NOT OVERLAY. Overlay drew the wire after everything —
// including every menu panel, so the grid showed straight through the UI. It now
// shares queue 3000 with the floor and the menus, and renderer sorting orders put
// it between them: surface -2, wire -1, menus 0. See FloorLevel.SurfaceSortingOrder.
//
// No fog, no lighting, no shadow/depth passes: this is a HUD element that happens
// to live in world space. Adding a DepthOnly pass would let it write into depth
// and tear holes in the transparent floor behind it.
//
// EDGES ARE LINES, VERTEX CROSSES ARE TRIANGLES. Line width is fixed at one pixel
// on GL ES and Vulkan (wide lines are an optional Vulkan feature Quest does not
// expose), and the crosses must change width: thin, small and in the edge colour
// by default; wider, full size and yellow over the vertices the brush is about to
// lift. So each cross arm is a quad whose
// two long sides are pushed apart HERE, in screen space, by a width in pixels.
// Screen space rather than metres because the lines it sits among are one pixel
// at every distance too, and because a quad lying flat on the floor would shrink
// to nothing along the view direction.
//
// THE FLOOR'S EDGE IS QUADS TOO (2026-11-14): the outer rim and every hole's rim,
// _EdgeWidth pixels wide (2), so the empty cells around the floor read clearly
// against the one-pixel grid inside it. Only interior edges stay Lines.
//
// The mesh carries both topologies as two submeshes drawn with this one material;
// the vertex stage tells them apart by the side sign in TEXCOORD0, which is zero
// on every line vertex, and quads apart by kind: a rim quad is red 0.5, a cross
// arm red 1. See FloorWireBuilder.FillPositions.

Shader "VRMP/FloorWire"
{
    Properties
    {
        // Interior edges are deliberately faint: they are context for the crosses,
        // which are what the player actually works with. At 0.35 they competed
        // with the crosses and the grid read as a net rather than as points.
        [HDR] _InteriorColor("Interior Edge", Color) = (0.35, 0.75, 1.0, 0.18)
        [HDR] _ConstrainedColor("Cut / Boundary Edge", Color) = (1.0, 0.55, 0.15, 0.95)
        // ONLY under the brush. Away from it a cross takes the Interior Edge colour
        // and sits quietly in the grid; it turns this colour, grows and thickens
        // exactly on the vertices a grip would lift. See VRMPFloorBrushReach.
        [HDR] _VertexColor("Vertex Dot Under Brush", Color) = (1.0, 0.95, 0.35, 1.0)

        // Cross line width in pixels. Below one pixel the quad is still drawn one
        // pixel wide — a thinner one would break up into dashes — and the shortfall
        // goes into alpha instead, which reads as a finer line.
        _DotWidth("Cross Width (px)", Float) = 0.7
        _DotWidthActive("Cross Width Under Brush (px)", Float) = 3.0

        // Width of the floor's EDGE — its outer rim and the rim of every hole — in
        // pixels. Drawn as quads like the cross arms, because a line is stuck at one
        // pixel on Quest. Two by default: the empty cells around the floor have to
        // stand out from the grid inside it (at one pixel they did not).
        _EdgeWidth("Cut / Boundary Edge Width (px)", Float) = 2.0

        // Arm length away from the brush, as a fraction of the full size the mesh
        // is built at (FloorWireOverlay's Dot Size). Under the brush: full size.
        _DotScale("Cross Size Away From Brush", Range(0.1, 1.0)) = 0.5

        // NON-SELECTED STOREYS. In the floor mode the storeys above and below the
        // one being edited show the same grid, recoloured to one dark violet and at
        // 0.43 strength (first a third, then 30% brighter after testing) — enough
        // to see where they are, never mistakable for
        // the active storey's blue and yellow. _Inactive is set per renderer by
        // FloorWireOverlay through a property block; leave it 0 here.
        [HDR] _InactiveColor("Non-Selected Storey Colour", Color) = (0.40, 0.12, 0.70, 1.0)
        _InactiveStrength("Non-Selected Storey Strength", Range(0.0, 1.0)) = 0.43
        [HideInInspector] _Inactive("Is Non-Selected Storey", Range(0.0, 1.0)) = 0.0

        // REFUSED FLASH. A button was pressed but the command could not run — "add a
        // storey" over existing floor, "remove" on the base floor. The grid flashes
        // in the palette's orange for a moment so the press visibly registered.
        // _Refuse is driven per renderer by FloorWireOverlay.FlashRefused; leave 0.
        _RefuseColor("Refused Flash Colour", Color) = (0.847, 0.259, 0.075, 1.0)
        [HideInInspector] _Refuse("Refused Flash", Range(0.0, 1.0)) = 0.0

        // Master fade, driven by FloorBrushHighlight so the wire is invisible
        // outside the floor mode. A material property rather than a global because
        // the overlay renderers are simply disabled when not needed — this stays
        // for the fade in and out.
        _WireStrength("Strength", Range(0.0, 1.0)) = 1.0

        // Distance fade: a 60x60 metre grid seen from across the room collapses
        // into solid noise. Fading the far half of the floor out keeps the wire
        // readable where the player is actually working.
        _FadeStart("Fade Starts (m)", Float) = 6.0
        _FadeEnd("Fade Ends (m)", Float) = 18.0
        _FadeMin("Alpha Beyond Fade", Range(0.0, 1.0)) = 0.08

        // LessEqual (4): hidden behind walls and blocks, still seen through the
        // transparent floor. Always (8): through everything — the ceiling preview.
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest("Depth Test", Float) = 4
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
            Name "FloorWire"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest [_ZTest]
            Cull Off

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex WireVert
            #pragma fragment WireFrag

            #pragma multi_compile_instancing
            // Single-pass instanced stereo. Without these the wire renders into
            // one eye only — the classic VR-overlay bug.
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // The floor tool's disc globals, for VRMPFloorBrushReach. Globals sit
            // outside any CBUFFER there, so this costs the SRP Batcher nothing.
            #include "Assets/GAME/Shaders/VRMPFloorBrushMask.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4  color      : COLOR;

                // Cross arms and rim quads; all zero on a line vertex.
                //   xy = cross arms: this corner's offset from the cross centre, in
                //        object XZ. Constant per corner, so a brush stroke never
                //        re-uploads it. Unused on a rim quad.
                //   z  = which long side of the quad this corner sits on, +1 or -1.
                float3 dotInfo    : TEXCOORD0;

                // Rim quads only: the OTHER end of the edge, in object space. The
                // quad is widened square to the edge's direction on screen, which
                // needs both ends; rewritten with the positions, since the brush
                // moves them.
                float3 otherEnd   : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4  color      : COLOR;
                float  viewDist   : TEXCOORD0;
                // x = alpha for a sub-pixel width, y = brush reach (see vert).
                half2  wireDot    : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _InteriorColor;
                half4 _ConstrainedColor;
                half4 _VertexColor;
                half  _DotWidth;
                half  _DotWidthActive;
                half  _EdgeWidth;
                half  _DotScale;
                half4 _InactiveColor;
                half  _InactiveStrength;
                half4 _RefuseColor;
                half  _Refuse;
                half  _Inactive;
                half  _WireStrength;
                float _FadeStart;
                float _FadeEnd;
                half  _FadeMin;
            CBUFFER_END

            Varyings WireVert(Attributes input)
            {
                Varyings o = (Varyings)0;

                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 positionOS = input.positionOS.xyz;
                float3 centreOS = positionOS;
                half reach = 0.0h;

                float side = input.dotInfo.z;

                // A quad is a RIM EDGE when it carries the constrained kind (0.5 in
                // red); cross arms carry the vertex kind (1). Lines have side 0.
                bool rimQuad = side != 0.0 && input.color.r < 0.75h;

                if (side != 0.0 && !rimQuad)
                {
                    // Every corner of a cross recovers the same centre, so the whole
                    // cross switches together instead of splitting at the rim.
                    float3 offsetOS = float3(input.dotInfo.x, 0.0, input.dotInfo.y);
                    centreOS = positionOS - offsetOS;
                    // The brush disc is global, so without this a storey directly
                    // below the active one would light up crosses the grip cannot move.
                    reach = VRMPFloorBrushReach(TransformObjectToWorld(centreOS)) *
                            (1.0h - _Inactive);

                    // Small away from the brush, full size on what it will lift.
                    positionOS = centreOS + offsetOS * lerp((float)_DotScale, 1.0, (float)reach);
                }

                float3 positionWS = TransformObjectToWorld(positionOS);
                float4 positionCS = TransformWorldToHClip(positionWS);

                o.wireDot = half2(1.0h, reach);

                if (rimQuad)
                {
                    // Widen square to the edge on screen. The direction runs from the
                    // other end to this one, so it reverses between the two ends —
                    // the builder's side signs reverse with it (see AddRimQuad).
                    float4 otherCS = TransformWorldToHClip(TransformObjectToWorld(input.otherEnd));
                    if (positionCS.w > 1e-4 && otherCS.w > 1e-4)
                    {
                        float2 screen = _ScaledScreenParams.xy;
                        float2 dirPx = (positionCS.xy / positionCS.w -
                                        otherCS.xy / otherCS.w) * screen;
                        float len2 = dot(dirPx, dirPx);
                        dirPx = len2 > 1e-8 ? dirPx * rsqrt(len2) : float2(1.0, 0.0);

                        float2 perp = float2(-dirPx.y, dirPx.x);
                        // Same scale as the cross arms: half the width each side.
                        positionCS.xy += perp * (side * max((float)_EdgeWidth, 1.0)) /
                                         screen * positionCS.w;
                    }
                    o.wireDot.x = saturate(_EdgeWidth);
                }
                else if (side != 0.0)
                {
                    float4 centreCS = TransformWorldToHClip(TransformObjectToWorld(centreOS));

                    half widthPx = lerp(_DotWidth, _DotWidthActive, reach);
                    o.wireDot.x = saturate(widthPx);

                    // Behind the eye the divide flips sign; the triangle is clipped
                    // there anyway, so just leave it unwidened.
                    if (positionCS.w > 1e-4 && centreCS.w > 1e-4)
                    {
                        // The arm's direction ON SCREEN, in pixels — so the width
                        // is measured square to it whatever the aspect ratio.
                        float2 screen = _ScaledScreenParams.xy;
                        float2 dirPx = (positionCS.xy / positionCS.w -
                                        centreCS.xy / centreCS.w) * screen;
                        float len2 = dot(dirPx, dirPx);
                        dirPx = len2 > 1e-8 ? dirPx * rsqrt(len2) : float2(1.0, 0.0);

                        // Half the width each side: perp * w/2 px is perp * w/size
                        // in NDC, and times w to stay in clip space.
                        float2 perp = float2(-dirPx.y, dirPx.x);
                        positionCS.xy += perp * (side * max((float)widthPx, 1.0)) /
                                         screen * positionCS.w;
                    }
                }

                o.positionCS = positionCS;
                o.color = input.color;
                o.viewDist = distance(positionWS, GetCameraPositionWS());

                return o;
            }

            half4 WireFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                // The builder packs the segment kind into red: 0 interior,
                // 0.5 constrained, 1 vertex dot. Two lerps rather than branches —
                // a branch per fragment on a mobile GPU costs more than the maths.
                half k = input.color.r;

                // A cross is edge-coloured until the brush reaches it.
                half4 vertexCol = lerp(_InteriorColor, _VertexColor, input.wireDot.y);

                half4 col = _InteriorColor;
                col = lerp(col, _ConstrainedColor, saturate(k * 2.0h));
                col = lerp(col, vertexCol,         saturate(k * 2.0h - 1.0h));

                // Fade with distance so a large floor does not turn into a moire of
                // overlapping lines at the far wall.
                half fade = 1.0h - (half)smoothstep(_FadeStart, _FadeEnd, input.viewDist);
                fade = lerp(_FadeMin, 1.0h, fade);

                // Crosses under the brush keep full strength at any distance: they
                // mark what the grip is about to move, and the brush can be aimed
                // well past where the fade starts.
                fade = lerp(fade, 1.0h, input.wireDot.y);

                col.a *= fade * _WireStrength * input.wireDot.x;

                // A non-selected storey: the same grid, one colour, well under full strength.
                // Alpha per kind is kept, so its rim still reads above its interior.
                col.rgb = lerp(col.rgb, _InactiveColor.rgb, _Inactive);
                col.a *= lerp(1.0h, _InactiveStrength, _Inactive);

                // Refused flash: the whole grid in orange, lifted to a readable
                // alpha — the interior edges alone are far too faint to notice.
                col.rgb = lerp(col.rgb, _RefuseColor.rgb, _Refuse);
                col.a = lerp(col.a, max(col.a, 0.8h * _WireStrength), _Refuse);

                // Fully transparent fragments still cost blending; discarding them
                // matters on a mesh this dense.
                clip(col.a - 0.002h);

                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
