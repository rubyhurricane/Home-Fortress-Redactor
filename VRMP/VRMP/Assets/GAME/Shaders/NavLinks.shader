// NavLinks.shader
// Draws the connections between navigation points as thin instanced ribbons.
//
// WHY LINKS AT ALL
// Points on their own do not say whether anything can actually get from one to the next.
// A staircase where every tread is found but no riser is climbable looks identical to one
// that is fully connected — until the links are drawn, at which point the gap is obvious.
// This is the difference between "there is data here" and "this is navigable".
//
// INSTANCED QUADS, NOT LINE TOPOLOGY.
// Lines have no dependable width on mobile GL ES / Vulkan — the same reason FloorWire
// draws vertex crosses rather than points. A quad stretched between the two ends is a
// ribbon of controllable width that behaves the same on every driver.
//
// ⚠ SAME QUEUE AS THE POINTS, and below the world-space UI. See NavPoints.shader: at
// Transparent+10 the grid drew on top of the hand menu regardless of depth.

Shader "VRMP/NavLinks"
{
    Properties
    {
        [HDR] _LinkColor("Link", Color) = (0.35, 0.85, 1.0, 0.35)
        _LinkWidth("Width (fraction of cell)", Range(0.02, 0.5)) = 0.12

        // 0 = ribbon lies flat (floor links). 1 = ribbon turns to face the camera — for
        // lines standing in a vertical plane, such as a window frame, which a flat ribbon
        // shows edge-on (invisible) to anyone looking at the wall.
        [MaterialToggle] _FaceCamera("Face Camera", Float) = 0

        _FadeStart("Fade Starts (m)", Float) = 6.0
        _FadeEnd("Fade Ends (m)", Float) = 20.0
        _FadeMin("Alpha Beyond Fade", Range(0.0, 1.0)) = 0.10
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent-100"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "NavLinks"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex LinkVert
            #pragma fragment LinkFrag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // Must match NavMeshOverlay.LinkData exactly: two float3 ends.
            struct NavLink
            {
                float3 from;
                float3 to;
            };

            StructuredBuffer<NavLink> _NavLinks;

            CBUFFER_START(UnityPerMaterial)
                half4 _LinkColor;
                float _LinkWidth;
                float _FaceCamera;
                float _FadeStart;
                float _FadeEnd;
                half  _FadeMin;
            CBUFFER_END

            float4 _VRMPNavBrushPos;
            float  _VRMPNavBrushRadius;
            float  _VRMPNavCellSize;

            // Pivot space -> world, set per draw by the overlay (NavSpace.LocalToWorld). The
            // grids live in the room's own frame so they follow Room Setup; the buffer holds
            // pivot-local ends. All zero (never set) reads as identity.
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

            Varyings LinkVert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                Varyings o = (Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                NavLink link = _NavLinks[instanceID];

                // Into world first; everything below is world space as before.
                link.from = NavToWS(link.from);
                link.to = NavToWS(link.to);

                float3 along = link.to - link.from;
                float len = length(along);

                // A degenerate link would produce a NaN normal and a triangle full of
                // garbage; collapsing it to a point makes it draw nothing instead.
                if (len < 1e-5)
                {
                    o.positionCS = float4(0, 0, -10, 1);
                    return o;
                }

                along /= len;

                // Sideways in the horizontal plane. Cross with up rather than with the
                // view vector: these lie on a floor and a view-facing ribbon would twist
                // as the head turns.
                float3 side = normalize(cross(along, float3(0, 1, 0)));

                // ...unless the material asks to face the camera: a frame standing in a wall
                // would otherwise be seen edge-on. The view vector is taken to the link's
                // middle so both ends turn together and the ribbon does not twist.
                if (_FaceCamera > 0.5)
                {
                    float3 toCam = GetCameraPositionWS() - (link.from + link.to) * 0.5;
                    float3 facing = cross(along, toCam);
                    if (dot(facing, facing) > 1e-10) side = normalize(facing);
                }
                float halfWidth = _VRMPNavCellSize * _LinkWidth * 0.5;

                // Corner 0/2 at the near end, 1/3 at the far end.
                float t = (vertexID == 1 || vertexID == 3) ? 1.0 : 0.0;
                float s = (vertexID >= 2) ? 1.0 : -1.0;

                float3 positionWS = lerp(link.from, link.to, t) + side * (s * halfWidth);

                o.positionCS = TransformWorldToHClip(positionWS);
                o.viewDist = distance(positionWS, GetCameraPositionWS());

                half4 col = _LinkColor;

                // Brighten under the brush, matching the points so the two read as one
                // highlight rather than two systems disagreeing.
                if (_VRMPNavBrushRadius > 0.0 && _VRMPNavBrushPos.w > 0.0)
                {
                    float d = distance((link.from + link.to) * 0.5, _VRMPNavBrushPos.xyz);
                    float inside = 1.0 - saturate(d / _VRMPNavBrushRadius);
                    col.rgb += inside * _VRMPNavBrushPos.w * 0.8;
                    col.a = saturate(col.a + inside * _VRMPNavBrushPos.w * 0.35);
                }

                o.color = col;
                return o;
            }

            half4 LinkFrag(Varyings input) : SV_Target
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
