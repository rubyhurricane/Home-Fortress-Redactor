// NavPoints.shader
// Draws the navigation grid: one flat quad per point, all of them in a single instanced
// draw call fed from a GraphicsBuffer.
//
// WHY PROCEDURAL INSTANCING RATHER THAN A GENERATED MESH
// A room at 0.10 m cells is ~40k points, and at 0.05 m it is ~160k. As a built mesh that
// is 160k-640k vertices rebuilt whenever the grid changes — which during a brush stroke
// is every frame. That is the entire vertex budget of a Quest spent on a debug overlay.
// Here the mesh is four vertices and the per-point data lives in a buffer the CPU only
// touches when the grid actually changes.
//
// ⚠ SINGLE-PASS INSTANCED STEREO IS THE FIRST THING THAT BREAKS.
// Without UNITY_VERTEX_INPUT_INSTANCE_ID / UNITY_SETUP_INSTANCE_ID and the stereo output
// macro, the right eye renders the left eye's view — the classic VR overlay bug, and it
// looks like a depth problem rather than a missing macro.
//
// ⚠ INSTANCE ID IS NOT THE VERTEX ID.
// With DrawMeshInstancedProcedural the vertex shader runs per vertex per instance, so the
// point index is the INSTANCE id and the corner index is the vertex id. Reading the
// buffer with the wrong one collapses every quad onto the first point.
//
// COLOUR CARRIES MEANING, not decoration:
//   impassable -> red, regardless of cost. The player is judging reachability first.
//   cost 1     -> neutral blue    (normal ground)
//   cost > 1   -> amber           (difficult)
//   cost < 1   -> green           (fast)
//   under the brush -> brightened, via the _VRMPNavBrush* globals.

Shader "VRMP/NavPoints"
{
    Properties
    {
        [HDR] _NormalColor("Normal", Color) = (0.20, 0.70, 1.0, 0.55)
        [HDR] _DifficultColor("Difficult", Color) = (1.0, 0.65, 0.15, 0.65)
        [HDR] _FastColor("Fast", Color) = (0.35, 1.0, 0.45, 0.60)
        [HDR] _BlockedColor("Impassable", Color) = (1.0, 0.20, 0.20, 0.70)

        // A point the support check is about to remove (flag bit 4, Doomed). Palette red
        // #D84213, deliberately NOT [HDR]: a non-HDR colour is converted sRGB -> linear, so
        // it lands on the palette rather than a washed-out orange.
        _DoomColor("No Support (removing)", Color) = (0.847, 0.259, 0.075, 0.95)

        // A THIRD OF THE CELL, not most of it. Large quads tile into a continuous sheet
        // and hide the lattice; small ones read as discrete points with visible links
        // between them, which is what shows whether neighbours are actually connected.
        _PointScale("Point Scale", Range(0.05, 1.0)) = 0.28

        // Distance fade — a grid this dense collapses into a solid sheet seen from across
        // the room, which hides the very structure it exists to show.
        _FadeStart("Fade Starts (m)", Float) = 6.0
        _FadeEnd("Fade Ends (m)", Float) = 20.0
        _FadeMin("Alpha Beyond Fade", Range(0.0, 1.0)) = 0.10
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            // ⚠ BEFORE the UI, not after.
            //
            // A world-space canvas renders in the Transparent queue at 3000. At
            // Transparent+10 (3010) these points drew LATER, which for same-depth
            // transparent geometry means ON TOP — the grid covered the hand menu
            // regardless of where either actually was in space. Transparent-100 (2900)
            // puts them after opaque geometry but before any UI.
            "Queue" = "Transparent-100"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "NavPoints"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            // Occluded by real geometry: a navigation point visible through a wall reads
            // as reachable, which is the opposite of what it means.
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NavVert
            #pragma fragment NavFrag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // Must match NavMeshOverlay.PointData exactly: float3 + float + float.
            struct NavPoint
            {
                float3 position;
                float  cost;
                float  flags;
            };

            StructuredBuffer<NavPoint> _NavPoints;

            CBUFFER_START(UnityPerMaterial)
                half4 _NormalColor;
                half4 _DifficultColor;
                half4 _FastColor;
                half4 _BlockedColor;
                half4 _DoomColor;
                float _PointScale;
                float _FadeStart;
                float _FadeEnd;
                half  _FadeMin;
            CBUFFER_END

            // Written by NavBrushHighlight. Namespaced away from _VRMPFloorBrush* and
            // _VRMPHitPos so the three highlight systems cannot overwrite each other.
            float4 _VRMPNavBrushPos;      // xyz = point, w = strength
            float  _VRMPNavBrushRadius;
            float  _VRMPNavCellSize;

            // Written by NavSupportValidator: alpha of the doomed points, 1 -> 0 as they fade
            // out together. Globals default to 0, so the validator keeps it at 1 whenever it
            // is not fading — otherwise the red would be invisible from the start.
            float  _VRMPNavDoomFade;

            // Pivot space -> world, set per draw by the overlay (NavSpace.LocalToWorld). The
            // grids live in the room's own frame so they follow Room Setup; the buffer holds
            // pivot-local points. All zero (never set) reads as identity.
            float4x4 _NavToWorld;

            float3 NavToWS(float3 p)
            {
                if (_NavToWorld._m33 == 0.0) return p;
                return mul(_NavToWorld, float4(p, 1.0)).xyz;
            }

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4  color      : COLOR;
                float  viewDist   : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings NavVert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                Varyings o = (Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                NavPoint p = _NavPoints[instanceID];

                // A flat, Y-up quad centred on the point. Flat rather than billboarded:
                // these tile a floor, and a billboard would make them shimmer as the head
                // turns and stop reading as a surface.
                float half = _VRMPNavCellSize * 0.5 * _PointScale;
                float2 corner = float2((vertexID == 1 || vertexID == 3) ? 1.0 : -1.0,
                                       (vertexID >= 2) ? 1.0 : -1.0) * half;

                // The quad lies in the ROOM's floor plane, then goes to world with it.
                float3 positionWS = NavToWS(p.position + float3(corner.x, 0.0, corner.y));
                p.position = NavToWS(p.position);   // world, for the brush highlight below

                o.positionCS = TransformWorldToHClip(positionWS);
                o.viewDist = distance(positionWS, GetCameraPositionWS());

                // Flag bit 0 is Passable — see NavPointFlags.
                bool passable = (uint)p.flags & 1u;

                half4 col;
                if (!passable)
                {
                    col = _BlockedColor;
                }
                else if (p.cost > 1.05)
                {
                    col = _DifficultColor;
                }
                else if (p.cost < 0.95)
                {
                    col = _FastColor;
                }
                else
                {
                    col = _NormalColor;
                }

                // Brighten under the brush. Done in the vertex stage because the quad is
                // small enough that per-vertex is indistinguishable from per-pixel here,
                // and it keeps the fragment stage to a single multiply.
                if (_VRMPNavBrushRadius > 0.0 && _VRMPNavBrushPos.w > 0.0)
                {
                    float d = distance(p.position, _VRMPNavBrushPos.xyz);
                    float inside = 1.0 - saturate(d / _VRMPNavBrushRadius);
                    col.rgb += inside * _VRMPNavBrushPos.w * 0.8;
                    col.a = saturate(col.a + inside * _VRMPNavBrushPos.w * 0.35);
                }

                // Flag bit 4 is Doomed (NavPointFlags / AirPointFlags): nothing under the
                // point any more. Overrides everything, brush highlight included, so the
                // player sees exactly which points are about to go.
                if (((uint)p.flags & 16u) != 0u)
                {
                    col = _DoomColor;
                    col.a *= saturate(_VRMPNavDoomFade);
                }

                o.color = col;
                return o;
            }

            half4 NavFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half4 col = input.color;

                half fade = 1.0h - (half)smoothstep(_FadeStart, _FadeEnd, input.viewDist);
                col.a *= lerp(_FadeMin, 1.0h, fade);

                clip(col.a - 0.004h);
                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
