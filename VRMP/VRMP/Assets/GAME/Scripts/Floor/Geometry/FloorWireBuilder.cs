// FloorWireBuilder.cs
// Builds the wireframe overlay: the REAL triangulation edges and vertices, as
// line geometry drawn over the surface.
//
// WHY A SEPARATE MESH RATHER THAN A SHADER EFFECT ON THE SURFACE
// The surface shader cannot draw its own triangulation. The two usual tricks both
// fail here, for reasons that are structural rather than incidental:
//
//   1. Barycentric coordinates in a spare vertex channel. URP's Varyings carries
//      only UV0 (plus lightmap UVs) and its Attributes never reads vertex colour,
//      so a second UV or a colour never reaches the fragment without forking the
//      forward pass — exactly what VRMPFloorBrushInput.hlsl is built to avoid.
//      UV0 itself is taken by the world-metre tiling the grid material needs.
//
//   2. Barycentrics in UV0.zw with unshared vertices. UV0 can be a float4, but
//      barycentrics require every triangle to own its three vertices. That is
//      precisely what FloorMeshBuilder refuses to do: it SHARES a vertex across a
//      smoothing run so a mound shades smoothly, and splits only at constrained
//      edges. Unsharing for the wireframe would flatten the shading of the whole
//      floor — trading the feature for the guide meant to help build it.
//
// A line mesh costs one extra draw call and sidesteps both. It also draws what is
// actually there: knife cuts, T-junctions and the retriangulated fan around them,
// not an idealised grid that stops matching the moment the player cuts anything.
//
// ---------------------------------------------------------------------------
// TWO PHASES, BECAUSE ONLY ONE OF THEM IS PER-FRAME. This split is the whole
// performance story; the measurements below are for the shipping default, a 1 m
// grid over 60x60 (3721 vertices, 7200 triangles, 10920 distinct edges).
//
//   BuildTopology  — which edges exist, and what kind each one is. Changes only
//                    when the triangulation changes: a knife cut, a hole, a load.
//                    Measured 1.0 ms.
//   RefreshPositions — read today's coordinates for that fixed edge list. This is
//                    what a brush stroke needs, every frame. Measured 0.28 ms.
//
// The first version rebuilt everything every frame and cost 19.3 ms per frame on
// a DESKTOP cpu, against an 11-14 ms budget for the whole game at 72-90 Hz. It
// was the single largest cost in the floor mode by an order of magnitude, and it
// was introduced by this file. A brush stroke never changes topology, so nearly
// all of that work was recomputing a constant.
//
// EDGES ARE DEDUPLICATED BY SORTING VERTEX PAIRS — NOT BY A DICTIONARY, AND NOT
// BY THE NEIGHBOUR LINKS.
//
//   Not the neighbour links: the obvious rule is "the lower-indexed triangle owns
//   the shared edge; a triangle with no neighbour is on the rim and owns it". That
//   draws duplicates, because after a knife cut some genuinely shared edges have
//   TN == -1 on BOTH sides — the retriangulation leaves a few slots unlinked, and
//   both triangles then believe they are the rim. FloorMeshData.Validate cannot
//   see this: it skips every slot where n < 0, so it checks that links which EXIST
//   are consistent and says nothing about links that are MISSING. Measured 9 of
//   500 edges duplicated on a grid with 30 random cuts. (Same shape of blind spot
//   that area conservation was introduced to cover.)
//
//   Not a dictionary: keying on the packed vertex pair is correct and was the
//   first fix, but hashing ~22k longs costs 20 ms — 20x the sort and 133x a plain
//   walk. It was the entire cost of the 19.3 ms figure above.
//
//   Sorting the packed pairs is correct for the same reason the dictionary was
//   (it only ever compares vertex ids, never links) at 1/20th the price.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRMP.Floor.Geometry
{
    public static class FloorWireBuilder
    {
        /// <summary>Colour key in the vertex stream, read by FloorWire.shader.
        /// Packed in the RED channel because a line mesh has no other free channel
        /// worth spending, and the shader only needs to pick between three tints.</summary>
        private const byte KindInterior = 0;      // a plain triangulation edge
        private const byte KindConstrained = 128; // a knife cut / hole rim / boundary
        private const byte KindVertex = 255;      // the dot marking a control point

        private const byte FlagConstrained = 1;
        private const byte FlagRim = 2;

        // --- Cached topology -----------------------------------------------------
        // The distinct edges of the triangulation, as vertex-id pairs. Rebuilt only
        // when the triangulation itself changes.
        private static int[] _edgeA = new int[1];
        private static int[] _edgeB = new int[1];
        private static byte[] _edgeKind = new byte[1];
        private static int _edgeCount;

        // Vertices used by at least one live triangle — the points the brush can
        // actually move. The vertex array also holds entries orphaned by cuts, and
        // drawing those would put dots in the middle of holes.
        private static int[] _dots = new int[1];
        private static int _dotCount;

        // Edges drawn as RIM QUADS rather than lines: the floor's outer edge and every
        // hole's edge (KindConstrained). Indices into _edgeA/_edgeB.
        private static int[] _rims = new int[1];
        private static int _rimCount;

        // Dedup scratch: packed edge keys, sorted, with flags carried alongside.
        private static long[] _keys = new long[1];
        private static byte[] _keyFlags = new byte[1];

        // --- Output buffers ------------------------------------------------------
        private static readonly List<Vector3> _verts = new(4096);
        private static readonly List<Color32> _colors = new(4096);
        private static readonly List<Vector3> _dotInfo = new(4096);
        private static readonly List<Vector3> _otherEnd = new(4096);
        private static readonly List<int> _lineIndices = new(8192);
        private static readonly List<int> _dotIndices = new(8192);

        // Vertices per vertex cross: two arms, each a quad.
        private const int DotVerts = 8;

        // Vertices per rim quad: each end of the edge twice.
        private const int RimVerts = 4;

        // The cross size the layout was built with. The corner offsets live in the
        // UVs, which the positions-only path does not rewrite.
        private static float _layoutDotSize = -1f;

        // Set when the index buffer and colours no longer match the cached topology,
        // so RefreshPositions knows it must do a full assignment rather than a
        // positions-only write.
        private static bool _layoutValid;

        /// <summary>
        /// Recompute which edges exist. Call when the triangulation changes — a
        /// knife cut, a hole, a load — not on a brush stroke.
        /// </summary>
        public static void BuildTopology(FloorMeshData data)
        {
            if (data == null) return;

            int cap = data.TriangleCapacity;
            int maxCorners = cap * 3;

            if (_keys.Length < maxCorners)
            {
                _keys = new long[maxCorners];
                _keyFlags = new byte[maxCorners];
                _edgeA = new int[maxCorners];
                _edgeB = new int[maxCorners];
                _edgeKind = new byte[maxCorners];
            }

            // Pass 1: every corner-edge of every live triangle, as a packed pair.
            int n = 0;
            for (int t = 0; t < cap; t++)
            {
                if (!data.IsLive(t)) continue;

                for (int e = 0; e < 3; e++)
                {
                    data.EdgeVerts(t, e, out int va, out int vb);

                    byte f = 0;
                    if (data.IsConstrained(t, e)) f |= FlagConstrained;

                    int nb = data.TN(t, e);
                    if (nb < 0 || !data.IsLive(nb)) f |= FlagRim;

                    _keys[n] = FloorMeshData.EdgeKey(va, vb);
                    _keyFlags[n] = f;
                    n++;
                }
            }

            // Pass 2: sort so identical edges become adjacent, then collapse runs.
            Array.Sort(_keys, _keyFlags, 0, n);

            _edgeCount = 0;
            int i = 0;
            while (i < n)
            {
                long key = _keys[i];

                // The two reasons an edge is drawn as HARD merge in opposite
                // directions across the run:
                //
                //   constrained — a knife cut. Authoritative, so ORed: if either
                //     side carries the flag the edge is a cut.
                //   rim — no live triangle on the far side. Only trustworthy when
                //     the edge appears ONCE. An edge reached from two live
                //     triangles is interior by definition, whatever the neighbour
                //     slots claim, so a run longer than one clears it outright.
                //     That is what makes this immune to the dangling-link defect.
                bool constrained = false;
                int runLength = 0;

                while (i < n && _keys[i] == key)
                {
                    if ((_keyFlags[i] & FlagConstrained) != 0) constrained = true;
                    runLength++;
                    i++;
                }

                bool rim = runLength == 1 && (_keyFlags[i - 1] & FlagRim) != 0;

                FloorMeshData.UnpackEdgeKey(key, out int va, out int vb);
                _edgeA[_edgeCount] = va;
                _edgeB[_edgeCount] = vb;
                _edgeKind[_edgeCount] = (constrained || rim) ? KindConstrained : KindInterior;
                _edgeCount++;
            }

            // Vertex dots: only vertices a live triangle actually uses.
            int vc = data.VertexCount;
            EnsureUsedCapacity(vc);
            Array.Clear(_used, 0, vc);

            for (int t = 0; t < cap; t++)
            {
                if (!data.IsLive(t)) continue;
                _used[data.TV(t, 0)] = true;
                _used[data.TV(t, 1)] = true;
                _used[data.TV(t, 2)] = true;
            }

            // The floor's edge, to be drawn wide (see the shader's _EdgeWidth).
            if (_rims.Length < _edgeCount) _rims = new int[Mathf.Max(_edgeCount, 1)];
            _rimCount = 0;
            for (int k = 0; k < _edgeCount; k++)
                if (_edgeKind[k] == KindConstrained) _rims[_rimCount++] = k;

            if (_dots.Length < vc) _dots = new int[vc];
            _dotCount = 0;
            for (int v = 0; v < vc; v++)
                if (_used[v]) _dots[_dotCount++] = v;

            _layoutValid = false;   // the index buffer must be rewritten
        }

        /// <summary>
        /// Rebuild <paramref name="into"/> from the cached topology at the current
        /// vertex positions.
        ///
        /// <paramref name="lift"/> raises the wire along +Y so it does not z-fight
        /// with the surface it traces. A depth OFFSET would be the usual fix, but
        /// the overlay renders with ZTest Always (the player must see the far side
        /// of a mound they are shaping), so the lift only keeps the wire visually
        /// seated on the surface rather than sunk into it.
        ///
        /// <paramref name="dotSize"/> is the half-length of the cross drawn at each
        /// vertex, in metres. Lines topology has no point primitive worth relying on
        /// across GL ES / Vulkan — gl_PointSize support is patchy on mobile — so a
        /// vertex is drawn as two short crossed arms.
        ///
        /// THE ARMS ARE TRIANGLES, NOT LINES. Line width is fixed at one pixel on
        /// GL ES and Vulkan, and the crosses must change width — thicker over the
        /// vertices the brush is about to lift. Each arm is a zero-width quad here;
        /// VRMP/FloorWire pushes its long sides apart in screen space. The floor's
        /// EDGE (outer rim and hole rims) is drawn the same way, as quads _EdgeWidth
        /// pixels wide, so the empty cells beyond it stand out. Interior edges stay
        /// Lines, so the mesh carries two submeshes: 0 = interior edges,
        /// 1 = crosses and rim quads.
        /// </summary>
        public static void RefreshPositions(Mesh into, FloorMeshData data,
                                            float lift, float dotSize)
        {
            if (into == null || data == null) return;

            bool withDots = dotSize > 0f;
            int expected = _edgeCount * 2 + (withDots ? _dotCount * DotVerts : 0)
                           + _rimCount * RimVerts;

            // POSITIONS-ONLY FAST PATH. Colours, cross offsets and indices depend
            // only on the topology, so once they are correct a brush stroke rewrites
            // nothing but the vertex buffer. This is the difference between 0.28 ms
            // and a full reassignment every frame.
            if (_layoutValid && _verts.Count == expected && dotSize == _layoutDotSize)
            {
                FillPositions(data, lift, dotSize, withDots);
                into.SetVertices(_verts);
                into.SetUVs(1, _otherEnd);
                into.RecalculateBounds();
                return;
            }

            _verts.Clear(); _colors.Clear(); _dotInfo.Clear();
            _lineIndices.Clear(); _dotIndices.Clear();

            FillPositions(data, lift, dotSize, withDots);

            // Every edge keeps its two line vertices, so the layout is a plain
            // function of the counts; only INTERIOR edges are indexed as lines. The
            // rim is drawn by its quads below — as a line as well, its alpha would
            // double down the middle.
            int edgeVerts = _edgeCount * 2;
            for (int i = 0; i < _edgeCount; i++)
            {
                var c = new Color32(_edgeKind[i], 0, 0, 255);
                _colors.Add(c); _colors.Add(c);

                // Side 0: the shader leaves edge vertices exactly where they are.
                _dotInfo.Add(Vector3.zero); _dotInfo.Add(Vector3.zero);

                if (_edgeKind[i] == KindConstrained) continue;
                _lineIndices.Add(2 * i);
                _lineIndices.Add(2 * i + 1);
            }

            if (withDots)
            {
                var c = new Color32(KindVertex, 0, 0, 255);
                for (int i = 0; i < _dotCount; i++)
                {
                    for (int k = 0; k < DotVerts; k++) _colors.Add(c);
                    AddDotInfo(-dotSize, 0f);   // arm along X
                    AddDotInfo(0f, -dotSize);   // arm along Z

                    int b = edgeVerts + i * DotVerts;
                    AddArmQuad(b);
                    AddArmQuad(b + 4);
                }
            }

            // Rim quads, after the crosses — the order FillPositions writes them.
            int rimBase = edgeVerts + (withDots ? _dotCount * DotVerts : 0);
            var rimColour = new Color32(KindConstrained, 0, 0, 255);
            for (int i = 0; i < _rimCount; i++)
            {
                for (int k = 0; k < RimVerts; k++) _colors.Add(rimColour);
                AddRimSides();
                AddArmQuad(rimBase + i * RimVerts);
            }

            // Lines take two indices per segment, so the 65535 ceiling arrives
            // sooner than on the surface mesh: a 1 m grid over 60x60 is ~10.9k
            // edges plus ~3.7k vertex crosses at eight vertices each, ~51k.
            into.indexFormat = _verts.Count > 60000 ? IndexFormat.UInt32 : IndexFormat.UInt16;

            into.Clear();
            into.SetVertices(_verts);
            into.SetColors(_colors);
            into.SetUVs(0, _dotInfo);
            into.SetUVs(1, _otherEnd);

            // ALWAYS TWO SUBMESHES, even with the crosses switched off. The renderer
            // carries two material slots, and Unity draws the LAST submesh again
            // for every slot past the submesh count — one submesh would draw the
            // edges twice, doubling their alpha.
            into.subMeshCount = 2;
            into.SetIndices(_lineIndices, MeshTopology.Lines, 0);
            into.SetIndices(_dotIndices, MeshTopology.Triangles, 1);
            into.RecalculateBounds();

            _layoutValid = true;
            _layoutDotSize = dotSize;
        }

        /// <summary>
        /// The four corners of one arm, in the order FillPositions writes them:
        /// near end twice, far end twice. xy is the corner's offset from the cross
        /// centre — the shader subtracts it to find the centre — and z the side.
        ///
        /// THE SIDE SIGNS ARE NOT A TYPO. The shader measures the arm's screen
        /// direction from the centre OUT to the corner, so that direction, and the
        /// perpendicular built from it, reverses between the two ends. Opposite
        /// signs at opposite ends put both corners of each long side on the same
        /// side of the arm; equal signs would twist the quad into a bow tie.
        /// </summary>
        private static void AddDotInfo(float nearX, float nearZ)
        {
            _dotInfo.Add(new Vector3(nearX, nearZ, 1f));
            _dotInfo.Add(new Vector3(nearX, nearZ, -1f));
            _dotInfo.Add(new Vector3(-nearX, -nearZ, -1f));
            _dotInfo.Add(new Vector3(-nearX, -nearZ, 1f));
        }

        /// <summary>
        /// Side signs for one rim quad, in FillPositions' order: this end twice, the
        /// far end twice. Reversed between the ends for the reason AddDotInfo gives —
        /// the shader measures the edge's direction from the OTHER end, which flips.
        /// </summary>
        private static void AddRimSides()
        {
            _dotInfo.Add(new Vector3(0f, 0f, 1f));
            _dotInfo.Add(new Vector3(0f, 0f, -1f));
            _dotInfo.Add(new Vector3(0f, 0f, -1f));
            _dotInfo.Add(new Vector3(0f, 0f, 1f));
        }

        private static void AddArmQuad(int b)
        {
            // Culling is off in the shader, so the winding does not matter.
            _dotIndices.Add(b);     _dotIndices.Add(b + 1); _dotIndices.Add(b + 2);
            _dotIndices.Add(b + 1); _dotIndices.Add(b + 3); _dotIndices.Add(b + 2);
        }

        private static void FillPositions(FloorMeshData data, float lift,
                                          float dotSize, bool withDots)
        {
            _verts.Clear();
            _otherEnd.Clear();

            for (int i = 0; i < _edgeCount; i++)
            {
                Vector3 a = data.VertexPos(_edgeA[i]);
                Vector3 b = data.VertexPos(_edgeB[i]);
                a.y += lift; b.y += lift;
                _verts.Add(a); _verts.Add(b);
            }

            if (withDots) FillDots(data, lift, dotSize);

            // Pad the "other end" stream over lines and crosses; only rim quads read it.
            for (int i = _otherEnd.Count; i < _verts.Count; i++) _otherEnd.Add(Vector3.zero);

            // Rim quads: each end twice, the shader splits each pair sideways. Each
            // corner also carries the edge's OTHER end, so the shader can widen the
            // quad square to the edge on screen.
            for (int i = 0; i < _rimCount; i++)
            {
                int e = _rims[i];
                Vector3 a = data.VertexPos(_edgeA[e]);
                Vector3 b = data.VertexPos(_edgeB[e]);
                a.y += lift; b.y += lift;
                _verts.Add(a); _verts.Add(a); _verts.Add(b); _verts.Add(b);
                _otherEnd.Add(b); _otherEnd.Add(b); _otherEnd.Add(a); _otherEnd.Add(a);
            }
        }

        private static void FillDots(FloorMeshData data, float lift, float dotSize)
        {
            // Each end of an arm twice: the shader splits the pair apart sideways.
            // The order must match AddDotInfo.
            for (int i = 0; i < _dotCount; i++)
            {
                Vector3 p = data.VertexPos(_dots[i]);
                p.y += lift;
                var xNear = new Vector3(p.x - dotSize, p.y, p.z);
                var xFar = new Vector3(p.x + dotSize, p.y, p.z);
                var zNear = new Vector3(p.x, p.y, p.z - dotSize);
                var zFar = new Vector3(p.x, p.y, p.z + dotSize);
                _verts.Add(xNear); _verts.Add(xNear); _verts.Add(xFar); _verts.Add(xFar);
                _verts.Add(zNear); _verts.Add(zNear); _verts.Add(zFar); _verts.Add(zFar);
            }
        }

        private static bool[] _used = new bool[4096];

        private static void EnsureUsedCapacity(int n)
        {
            if (_used.Length >= n) return;
            int size = _used.Length;
            while (size < n) size *= 2;
            _used = new bool[size];
        }

        /// <summary>Drop the cached layout so the next refresh reassigns the whole
        /// mesh. Needed when the Mesh object itself is replaced.</summary>
        public static void InvalidateLayout() => _layoutValid = false;
    }
}
