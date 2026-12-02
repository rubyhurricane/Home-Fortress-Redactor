// PassthroughWindowDecorEdges.shader
// PassthroughWindowDecor with outlined edges — the dollhouse view's look.
//
// SAME LOOK AS THE ROOM, PLUS EDGES. A lit, solid model was tried first and read as
// walls appearing from nowhere: the player did not recognise their own room. So this is
// the exact passthrough window (depth mask + faint film, same LightMode tags, same
// queue, drawn by the same two Render Objects features — see PassthroughWindowDecor.shader
// for why there are two phases), and only the film pass learns to draw edges.
//
// DollhouseViewController makes a runtime copy of each room material with this shader
// swapped in, so _OverlayTex / _OverlayColor / _OverlayAlpha carry over by name and the
// film looks exactly as before.
//
// EDGES WITHOUT AN OUTLINE PASS. Each renderer gets its object-space box (_BoxMin /
// _BoxMax from mesh.bounds, via MaterialPropertyBlock). A pixel is on an edge when it is
// near the box boundary along either axis in the face plane — the face axis being the
// dominant component of the object-space normal. Distances are divided by fwidth, so the
// line is a constant number of screen pixels at any wall scale or model zoom. Walls with
// openings are built in the same box space, so their jambs outline the holes as well.
//
// A TRIANGLE MODE for meshes that are not boxes (ceiling panels): TEXCOORD1 =
// (barycentric.xyz, 3) and TEXCOORD2 = (length in metres of the edge opposite each corner,
// NEGATIVE for an interior edge, 0). Only the edges the mesh marks as outline are drawn,
// with the same pixel width and corner fade as a box edge. See CeilingMeshBuilder.
//
// ALSO THE SELECTION OUTLINE. Selectable (via SelectionOutline) puts this shader on every
// placed object in all three states, with _EdgeColor per state from OutlineSettings —
// palette colours, so a plain Color, never [HDR]. _EdgeColor.a = 0 keeps the dollhouse's
// old look (the film tint, boosted).
//
// EDGES FADE INTO THE CORNERS. Each edge is brightest along its middle and fades out
// towards both ends (_CornerGap metres fully clear, then _CornerFade metres of ramp, both
// capped to a fraction of the edge's length), so corners read as soft breaks rather than
// hard joints — the look of the reference.
//
// A BOX PER VERTEX for generated shapes (tables, cylinders): TEXCOORD1 = (min.xyz, 2) and
// TEXCOORD2 = (max.xyz, 2 = silhouette) give each PART its own box, so a table leg gets
// its own edges instead of only where it touches the table's bounding box. The marker is
// 2, not 1: a mesh with an ordinary 2-component UV1 (the built-in cube's lightmap UVs)
// reads w = 1 from the vertex fetch's default fill, and a 1 there made every cube use its
// lightmap UVs as a box — no edges at all. Anything below 1.5 falls back to
// _BoxMin / _BoxMax. Round sides set huge x/z
// bounds (no straight edges) and the silhouette flag: a line where the surface turns away
// from the viewer, also a constant pixel width.

Shader "VRMP/PassthroughWindowDecorEdges"
{
    Properties
    {
        _OverlayTex   ("Overlay Texture", 2D) = "white" {}
        [HDR] _OverlayColor ("Overlay Tint", Color) = (1, 1, 1, 1)
        _OverlayAlpha ("Overlay Alpha", Range(0, 1)) = 0.35

        [Header(Edges)]
        _EdgeAlpha    ("Edge Alpha", Range(0, 1)) = 0.85
        _EdgeBoost    ("Edge Brightness (x tint)", Range(0, 4)) = 1.5
        _EdgePixels   ("Edge Width (pixels)", Range(0.25, 6)) = 1.5
        _EdgeEnabled  ("Edges Enabled (per renderer)", Float) = 1
        _EdgeColor    ("Edge Color (a = 0: tint x boost)", Color) = (0, 0, 0, 0)
        _CornerGap    ("Corner Gap (m)", Range(0, 0.2)) = 0.02
        _CornerFade   ("Corner Fade (m)", Range(0, 1)) = 0.2
        _BoxMin       ("Box Min (object space, per renderer)", Vector) = (-0.5, -0.5, -0.5, 0)
        _BoxMax       ("Box Max (object space, per renderer)", Vector) = (0.5, 0.5, 0.5, 0)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry-1"
            "RenderPipeline" = "UniversalPipeline"
        }

        // PHASE 1 — the depth mask, identical to PassthroughWindowDecor.
        Pass
        {
            Name "WindowMask"
            Tags { "LightMode" = "VRMPWindowMask" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                return half4(0, 0, 0, 0);
            }
            ENDHLSL
        }

        // PHASE 2 — the film, plus edges.
        Pass
        {
            Name "WindowFilm"
            Tags { "LightMode" = "VRMPWindowFilm" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            // Equal, as in the original: both passes transform the vertex with the same
            // expression, so only the nearest window owns a pixel. That also hides the
            // edges of back faces and of walls behind walls.
            ZTest Equal
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_OverlayTex);
            SAMPLER(sampler_OverlayTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _OverlayTex_ST;
                half4  _OverlayColor;
                half   _OverlayAlpha;
                half   _EdgeAlpha;
                half   _EdgeBoost;
                float  _EdgePixels;
                float  _EdgeEnabled;
                float4 _BoxMin;
                float4 _BoxMax;
                half4  _EdgeColor;
                float  _CornerGap;
                float  _CornerFade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float4 boxMin     : TEXCOORD1;   // (min.xyz, 2 = use) — generated shapes only
                float4 boxMax     : TEXCOORD2;   // (max.xyz, 2 = silhouette)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float3 positionOS  : TEXCOORD1;
                float3 normalOS    : TEXCOORD2;
                float4 boxMin      : TEXCOORD3;
                float4 boxMax      : TEXCOORD4;
                float3 positionWS  : TEXCOORD5;
                float3 normalWS    : TEXCOORD6;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = TRANSFORM_TEX(IN.uv, _OverlayTex);
                OUT.positionOS = IN.positionOS.xyz;
                OUT.normalOS = IN.normalOS;
                OUT.boxMin = IN.boxMin;
                OUT.boxMax = IN.boxMax;
                OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                return OUT;
            }

            // Antialiased line: 1 on a line _EdgePixels wide, a one-pixel ramp at its border.
            half Line(float pixels)
            {
                return 1 - saturate(pixels - _EdgePixels + 0.5);
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_OverlayTex, sampler_OverlayTex, IN.uv);
                half3 col = tex.rgb * _OverlayColor.rgb;
                half  a   = tex.a * _OverlayColor.a * _OverlayAlpha;

                // The part's own box when the mesh carries one, else the renderer's.
                float own = step(1.5, IN.boxMin.w);
                float3 lo = lerp(_BoxMin.xyz, IN.boxMin.xyz, own);
                float3 hi = lerp(_BoxMax.xyz, IN.boxMax.xyz, own);

                // Derivatives outside any branch: fwidth in divergent flow is undefined
                // on some mobile GPUs.
                float3 fw   = max(fwidth(IN.positionOS), 1e-6);
                float3 nWS  = normalize(IN.normalWS);
                float  ndv  = dot(nWS, normalize(GetWorldSpaceViewDir(IN.positionWS)));
                float  ndvW = max(fwidth(ndv), 1e-6);

                // Per axis: distance to the nearer boundary in object units, in screen
                // pixels, and in metres (object scale from the model matrix columns).
                float3 d   = min(IN.positionOS - lo, hi - IN.positionOS);
                float3 pix = d / fw;
                float3 m   = float3(length(UNITY_MATRIX_M._m00_m10_m20),
                                    length(UNITY_MATRIX_M._m01_m11_m21),
                                    length(UNITY_MATRIX_M._m02_m12_m22));
                float3 dm  = d * m;
                float3 len = (hi - lo) * m;

                // Ignore the axis the face is perpendicular to: along it every pixel of the
                // face sits on the boundary by definition. Of the two in-plane axes the
                // nearer boundary is the edge; the OTHER axis runs along it, and the
                // distance on that one is how far this pixel is from the edge's corner.
                float3 an = abs(IN.normalOS);
                float dist, along, edgeLen;
                if (an.x >= an.y && an.x >= an.z)
                {
                    bool y = pix.y < pix.z;
                    dist = y ? pix.y : pix.z; along = y ? dm.z : dm.y; edgeLen = y ? len.z : len.y;
                }
                else if (an.y >= an.z)
                {
                    bool x = pix.x < pix.z;
                    dist = x ? pix.x : pix.z; along = x ? dm.z : dm.x; edgeLen = x ? len.z : len.x;
                }
                else
                {
                    bool x = pix.x < pix.y;
                    dist = x ? pix.x : pix.y; along = x ? dm.y : dm.x; edgeLen = x ? len.y : len.x;
                }

                // Fade towards the corners, capped so a short edge still shows its middle.
                float gap  = min(_CornerGap, 0.1 * edgeLen);
                float fade = max(min(_CornerFade, 0.35 * edgeLen), 1e-4);
                half corner = smoothstep(gap, gap + fade, along);

                half boxEdge = Line(dist) * corner;

                // TRIANGLE MODE (TEXCOORD1.w = 3): the mesh names its own outline edges,
                // for shapes that are not boxes (ceiling panels). TEXCOORD1.xyz is the
                // barycentric coordinate, TEXCOORD2.xyz the length in metres of the edge
                // OPPOSITE each corner, negative for an interior edge (no line). The
                // distance to the edge opposite corner i is bary.i, in pixels via fwidth —
                // taken here, unconditionally, like every derivative in this pass.
                float  tri   = step(2.5, IN.boxMin.w);
                float3 bary  = IN.boxMin.xyz;
                float3 bpix  = bary / max(fwidth(bary), 1e-6);
                float3 elen  = IN.boxMax.xyz;
                float3 tpix  = lerp(float3(1e6, 1e6, 1e6), bpix, step(0.0, elen));

                // The nearest outline edge; the two other coordinates run along it, and the
                // smaller share of them is how far this pixel is from that edge's corner.
                float tDist, tAlong, tLen;
                if (tpix.x <= tpix.y && tpix.x <= tpix.z)
                {
                    tDist = tpix.x; tLen = elen.x;
                    tAlong = min(bary.y, bary.z) / max(bary.y + bary.z, 1e-6) * tLen;
                }
                else if (tpix.y <= tpix.z)
                {
                    tDist = tpix.y; tLen = elen.y;
                    tAlong = min(bary.z, bary.x) / max(bary.z + bary.x, 1e-6) * tLen;
                }
                else
                {
                    tDist = tpix.z; tLen = elen.z;
                    tAlong = min(bary.x, bary.y) / max(bary.x + bary.y, 1e-6) * tLen;
                }
                tLen = max(tLen, 0);
                float tGap  = min(_CornerGap, 0.1 * tLen);
                float tFade = max(min(_CornerFade, 0.35 * tLen), 1e-4);
                half  triEdge = Line(tDist) * smoothstep(tGap, tGap + tFade, tAlong);

                boxEdge = lerp(boxEdge, triEdge, tri);

                half silEdge = Line(abs(ndv) / ndvW) * step(1.5, IN.boxMax.w);
                half edge = max(boxEdge, silEdge) * step(0.5, _EdgeEnabled);

                // A state colour from OutlineSettings; with none, the film's own tint,
                // brighter and far more opaque (the dollhouse's look).
                half3 edgeCol = _EdgeColor.a > 0 ? _EdgeColor.rgb : saturate(_OverlayColor.rgb * _EdgeBoost);
                col = lerp(col, edgeCol, edge);
                a   = lerp(a, _EdgeAlpha, edge);
                return half4(col, a);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
