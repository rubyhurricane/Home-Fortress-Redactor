// HoledBoxMeshBuilder.cs
// Generates a BOX WITH N RECTANGULAR HOLES punched through it. Pure geometry — no
// scene access, no allocation per rebuild (static scratch buffers).
//
// WHY THIS EXISTS INSTEAD OF A CSG LIBRARY
// Every wall in this project is an axis-aligned box (the shared built-in cube mesh
// plus a localScale). Subtracting an axis-aligned rectangular prism from an
// axis-aligned box has a closed-form answer, so a general boolean/BSP solver would be
// all of the cost and none of the benefit: it would be slower, allocate per cut,
// produce T-junctions and slivers, and drag in a dependency. This builder is
// deterministic, ~200 verts, and cannot produce a non-manifold result.
//
// ALGORITHM
//  A. Front/back faces: cut into horizontal BANDS at every hole's top/bottom edge.
//     Inside a band a hole either spans it completely or is absent — never partially —
//     so each band is just a row of quads with gaps where the holes are.
//  B. The four side faces (top/bottom/both ends): normally one quad, but a hole flush
//     with that edge (every door is flush with the bottom) opens it up, so the same
//     1-D interval subtraction runs there too.
//  C. Jambs: four quads per hole lining the cut, facing INWARD.
//
// The result is a closed manifold: every edge is shared by exactly two triangles. That
// is what will let WallColliderBuilder swap in a MeshCollider later for navigation.
//
// Local axes follow BoxBuildState.Size: X = thickness, Y = height, Z = length.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Openings
{
    public static class HoledBoxMeshBuilder
    {
        // Reused across rebuilds so cutting a hole allocates nothing.
        private static readonly List<Vector3> _verts = new(256);
        private static readonly List<Vector3> _normals = new(256);
        private static readonly List<Vector2> _uvs = new(256);
        private static readonly List<int> _tris = new(512);

        // Scratch for the band/interval passes.
        private static readonly List<float> _bandEdges = new(16);
        private static readonly List<Vector2> _spans = new(16);

        // Resolved hole spans for the current Build call.
        private static readonly List<Vector2> _spanZ = new(16);
        private static readonly List<Vector2> _spanY = new(16);

        // Band boundaries of the face being built, held while _bandEdges is reused for
        // the per-row Z splits.
        private static readonly List<float> _rowBands = new(16);

        // --- UV policy -------------------------------------------------------------------
        // Walls carry a REPEATING texture, and a wall is the shared unit cube stretched by
        // localScale — so UVs measured in mesh-local units would stretch with it: one tile
        // would smear across a 6 m wall and squash on a 0.5 m one. UVs are therefore
        // emitted in WORLD METRES (local unit * the matching localScale component), which
        // makes tile density constant no matter how the wall is resized or stretched by a
        // joint. Material Tiling then scales all walls together.
        //
        // Only the two large faces are mapped. Every other surface — the wall's own ends
        // and top/bottom, plus the jambs lining each hole — is the wall's THICKNESS seen
        // edge-on, a strip a few centimetres wide where a repeating texture reads as noise
        // and its seams do not line up with anything. Those all collapse to a single point
        // at UV (0,0): one texel, flat colour, no stretching possible.
        private static readonly Vector2 EdgeUv = Vector2.zero;

        // Metres per texture repeat. 1 => one tile per metre.
        private const float MetresPerTile = 1f;

        // Set per Build call, since UVs need the metric size the caller passes in.
        private static float _uvScaleY = 1f;
        private static float _uvScaleZ = 1f;

        /// <summary>
        /// Rebuild <paramref name="into"/> as <paramref name="bounds"/> with the given
        /// holes cut through its two large faces.
        /// </summary>
        /// <param name="bounds">The pristine (un-cut) box, in the mesh's own local space.</param>
        /// <param name="holes">Holes in normalized wall coordinates.</param>
        /// <param name="worldScale">Wall localScale — used for metric hole sizing and UV density.</param>
        public static void Build(Mesh into, Bounds bounds, IReadOnlyList<OpeningRect> holes,
                                 Vector3 worldScale)
        {
            if (into == null) return;

            _verts.Clear(); _normals.Clear(); _uvs.Clear(); _tris.Clear();

            Vector3 min = bounds.min, max = bounds.max;

            // Wall dimensions in metres — the bridge between the holes' metric size and
            // the normalized space this builder works in.
            float lengthM = Mathf.Max(1e-6f, bounds.size.z * Mathf.Abs(worldScale.z));
            float heightM = Mathf.Max(1e-6f, bounds.size.y * Mathf.Abs(worldScale.y));

            // Local units -> tiles. Face UVs are built from local coordinates, so folding
            // localScale in here is what stops the texture stretching with the wall.
            _uvScaleZ = Mathf.Abs(worldScale.z) / MetresPerTile;
            _uvScaleY = Mathf.Abs(worldScale.y) / MetresPerTile;

            // Resolve every hole to a normalized span once, dropping any that no longer
            // has area (wall shrunk below the hole size).
            _spanZ.Clear(); _spanY.Clear();
            if (holes != null)
            {
                for (int i = 0; i < holes.Count; i++)
                {
                    holes[i].GetSpan(lengthM, heightM, out float z0, out float z1,
                                     out float y0, out float y1);
                    if (z1 - z0 <= OpeningRect.MinSpan || y1 - y0 <= OpeningRect.MinSpan) continue;
                    _spanZ.Add(new Vector2(z0, z1));
                    _spanY.Add(new Vector2(y0, y1));
                }
            }

            // ---- A. Front (-X) and back (+X) faces, band by band --------------------
            BuildHoledFace(min, max, _spanZ, _spanY, front: true);
            BuildHoledFace(min, max, _spanZ, _spanY, front: false);

            // ---- B. The four side faces --------------------------------------------
            // Bottom (-Y) and top (+Y) are opened by holes flush with them; the two ends
            // (-Z/+Z) by holes flush with the wall ends.
            BuildBottomOrTop(min, max, _spanZ, _spanY, top: false);
            BuildBottomOrTop(min, max, _spanZ, _spanY, top: true);
            BuildEnd(min, max, _spanZ, _spanY, farEnd: false);
            BuildEnd(min, max, _spanZ, _spanY, farEnd: true);

            // ---- C. Jambs (the reveal lining each hole) -----------------------------
            for (int i = 0; i < _spanZ.Count; i++)
                BuildJambs(min, max, _spanZ[i], _spanY[i], _spanZ, _spanY);

            // Triangles must be assigned last — Unity validates indices against the
            // current vertex count.
            into.Clear();
            into.SetVertices(_verts);
            into.SetNormals(_normals);
            into.SetUVs(0, _uvs);
            into.SetTriangles(_tris, 0);
            into.RecalculateBounds();
        }

        // --- A. A large face with holes ---------------------------------------------

        private static void BuildHoledFace(Vector3 min, Vector3 max,
                                           List<Vector2> spanZ, List<Vector2> spanY, bool front)
        {
            float x = front ? min.x : max.x;
            Vector3 normal = front ? Vector3.left : Vector3.right;

            // Band edges: the wall's own top/bottom plus every hole edge between them.
            CollectEdges(spanY);

            // Snapshot the band boundaries: EmitStrippedRow reuses _bandEdges for the
            // per-row Z splits.
            _rowBands.Clear();
            _rowBands.AddRange(_bandEdges);

            for (int b = 0; b + 1 < _rowBands.Count; b++)
            {
                float y0 = _rowBands[b], y1 = _rowBands[b + 1];
                if (y1 - y0 <= OpeningRect.MinSpan) continue;

                float mid = (y0 + y1) * 0.5f;

                // Which holes span this band? (A hole either covers a band fully or not
                // at all, because every hole edge is itself a band boundary.)
                _spans.Clear();
                for (int i = 0; i < spanY.Count; i++)
                    if (spanY[i].x <= mid && mid <= spanY[i].y)
                        _spans.Add(spanZ[i]);

                EmitStrippedRow(min, max, x, normal, y0, y1, _spans, front, spanZ);
            }
        }

        // One horizontal band: a row of quads with gaps where holes cut through it.
        private static void EmitStrippedRow(Vector3 min, Vector3 max, float x, Vector3 normal,
                                            float y0, float y1, List<Vector2> gaps, bool front,
                                            List<Vector2> allSpanZ)
        {
            SortSpans(gaps);

            // Split at EVERY hole's Z edges, so a band without a hole still lines up with
            // the bands above and below that do have one. Otherwise the tall quad's edge
            // meets two shorter ones — a T-junction, and a non-manifold mesh.
            CollectEdges(allSpanZ);

            float cursor = 0f;
            for (int i = 0; i < gaps.Count; i++)
            {
                EmitFaceRun(min, max, x, normal, cursor, gaps[i].x, y0, y1, front);
                cursor = Mathf.Max(cursor, gaps[i].y);
            }
            EmitFaceRun(min, max, x, normal, cursor, 1f, y0, y1, front);
        }

        // Emit [z0..z1] of a band, broken at each collected Z edge inside it.
        private static void EmitFaceRun(Vector3 min, Vector3 max, float x, Vector3 normal,
                                        float z0, float z1, float y0, float y1, bool front)
        {
            if (z1 - z0 <= OpeningRect.MinSpan) return;

            float cursor = z0;
            for (int i = 0; i < _bandEdges.Count; i++)
            {
                float e = _bandEdges[i];
                if (e <= cursor + OpeningRect.MinSpan) continue;
                if (e >= z1 - OpeningRect.MinSpan) break;

                EmitFaceQuad(min, max, x, normal, cursor, e, y0, y1, front);
                cursor = e;
            }
            EmitFaceQuad(min, max, x, normal, cursor, z1, y0, y1, front);
        }

        private static void EmitFaceQuad(Vector3 min, Vector3 max, float x, Vector3 normal,
                                         float z0, float z1, float y0, float y1, bool front)
        {
            if (z1 - z0 <= OpeningRect.MinSpan) return;

            float za = Mathf.Lerp(min.z, max.z, z0), zb = Mathf.Lerp(min.z, max.z, z1);
            float ya = Mathf.Lerp(min.y, max.y, y0), yb = Mathf.Lerp(min.y, max.y, y1);

            // UV planar on ZY, in metres — see the UV policy note. Measured from the
            // wall's min corner rather than its centre so that a wall stretched from one
            // end keeps the tiles already laid at the other: the anchored corner stays at
            // UV 0 and the texture grows out of the moving end, instead of every tile
            // sliding half the delta as it would about a centre origin.
            float ua = (za - min.z) * _uvScaleZ, ub2 = (zb - min.z) * _uvScaleZ;
            float va = (ya - min.y) * _uvScaleY, vb = (yb - min.y) * _uvScaleY;

            AddQuad(new Vector3(x, ya, za), new Vector3(x, ya, zb),
                    new Vector3(x, yb, zb), new Vector3(x, yb, za), normal,
                    new Vector2(ua, va), new Vector2(ub2, va),
                    new Vector2(ub2, vb), new Vector2(ua, vb));
        }

        // --- B. Bottom / top -----------------------------------------------------------

        private static void BuildBottomOrTop(Vector3 min, Vector3 max,
                                             List<Vector2> spanZ, List<Vector2> spanY, bool top)
        {
            float y = top ? max.y : min.y;
            Vector3 normal = top ? Vector3.up : Vector3.down;

            // Only holes flush with this edge open it up.
            _spans.Clear();
            for (int i = 0; i < spanY.Count; i++)
            {
                bool flush = top ? spanY[i].y >= 1f - OpeningRect.MinSpan
                                 : spanY[i].x <= OpeningRect.MinSpan;
                if (flush) _spans.Add(spanZ[i]);
            }
            SortSpans(_spans);

            // Split at EVERY hole's Z edges, not just the flush ones. The front and back
            // faces are cut at those same lines, so without matching splits here this
            // face's long edge would meet several shorter ones — a T-junction, which
            // leaves the mesh non-manifold and can show as a hairline crack.
            CollectEdges(spanZ);

            float cursor = 0f;
            for (int i = 0; i < _spans.Count; i++)
            {
                EmitSubdivided(cursor, _spans[i].x, min, max, y, normal, horizontal: true);
                cursor = Mathf.Max(cursor, _spans[i].y);
            }
            EmitSubdivided(cursor, 1f, min, max, y, normal, horizontal: true);
        }

        private static void EmitHorizontalQuad(Vector3 min, Vector3 max, float y, Vector3 normal,
                                               float z0, float z1)
        {
            if (z1 - z0 <= OpeningRect.MinSpan) return;

            float za = Mathf.Lerp(min.z, max.z, z0), zb = Mathf.Lerp(min.z, max.z, z1);

            // Thickness surface — collapsed to one texel (see the UV policy note).
            AddQuad(new Vector3(min.x, y, za), new Vector3(max.x, y, za),
                    new Vector3(max.x, y, zb), new Vector3(min.x, y, zb), normal,
                    EdgeUv, EdgeUv, EdgeUv, EdgeUv);
        }

        // --- B. The two ends -----------------------------------------------------------

        private static void BuildEnd(Vector3 min, Vector3 max,
                                     List<Vector2> spanZ, List<Vector2> spanY, bool farEnd)
        {
            float z = farEnd ? max.z : min.z;
            Vector3 normal = farEnd ? Vector3.forward : Vector3.back;

            _spans.Clear();
            for (int i = 0; i < spanZ.Count; i++)
            {
                bool flush = farEnd ? spanZ[i].y >= 1f - OpeningRect.MinSpan
                                    : spanZ[i].x <= OpeningRect.MinSpan;
                if (flush) _spans.Add(spanY[i]);
            }
            SortSpans(_spans);

            // Match the front/back faces' band splits — see BuildBottomOrTop.
            CollectEdges(spanY);

            float cursor = 0f;
            for (int i = 0; i < _spans.Count; i++)
            {
                EmitSubdivided(cursor, _spans[i].x, min, max, z, normal, horizontal: false);
                cursor = Mathf.Max(cursor, _spans[i].y);
            }
            EmitSubdivided(cursor, 1f, min, max, z, normal, horizontal: false);
        }

        // Gather every span boundary into _bandEdges, so a face can be split at exactly
        // the lines its neighbours are split at.
        private static void CollectEdges(List<Vector2> spans)
        {
            _bandEdges.Clear();
            _bandEdges.Add(0f);
            _bandEdges.Add(1f);
            for (int i = 0; i < spans.Count; i++)
            {
                AddEdge(spans[i].x);
                AddEdge(spans[i].y);
            }
            _bandEdges.Sort();
        }

        // Emit one run [a..b] as several quads, breaking at each collected edge inside it.
        private static void EmitSubdivided(float a, float b, Vector3 min, Vector3 max,
                                           float fixedCoord, Vector3 normal, bool horizontal)
        {
            if (b - a <= OpeningRect.MinSpan) return;

            float cursor = a;
            for (int i = 0; i < _bandEdges.Count; i++)
            {
                float e = _bandEdges[i];
                if (e <= cursor + OpeningRect.MinSpan) continue;
                if (e >= b - OpeningRect.MinSpan) break;

                EmitSideQuad(min, max, fixedCoord, normal, cursor, e, horizontal);
                cursor = e;
            }
            EmitSideQuad(min, max, fixedCoord, normal, cursor, b, horizontal);
        }

        private static void EmitSideQuad(Vector3 min, Vector3 max, float fixedCoord,
                                         Vector3 normal, float t0, float t1, bool horizontal)
        {
            if (horizontal) EmitHorizontalQuad(min, max, fixedCoord, normal, t0, t1);
            else EmitEndQuad(min, max, fixedCoord, normal, t0, t1);
        }

        private static void EmitEndQuad(Vector3 min, Vector3 max, float z, Vector3 normal,
                                        float y0, float y1)
        {
            if (y1 - y0 <= OpeningRect.MinSpan) return;

            float ya = Mathf.Lerp(min.y, max.y, y0), yb = Mathf.Lerp(min.y, max.y, y1);

            // Thickness surface — collapsed to one texel (see the UV policy note).
            AddQuad(new Vector3(min.x, ya, z), new Vector3(max.x, ya, z),
                    new Vector3(max.x, yb, z), new Vector3(min.x, yb, z), normal,
                    EdgeUv, EdgeUv, EdgeUv, EdgeUv);
        }

        // --- C. Jambs ------------------------------------------------------------------
        // The four faces lining a hole, pointing INWARD (into the opening). Any jamb whose
        // edge is flush with a wall edge is skipped — there is no material there to line,
        // and emitting it would double up with the stripped side face.

        private static void BuildJambs(Vector3 min, Vector3 max, Vector2 sz, Vector2 sy,
                                       List<Vector2> allSpanZ, List<Vector2> allSpanY)
        {
            float za = Mathf.Lerp(min.z, max.z, sz.x), zb = Mathf.Lerp(min.z, max.z, sz.y);
            float ya = Mathf.Lerp(min.y, max.y, sy.x), yb = Mathf.Lerp(min.y, max.y, sy.y);

            // Sill (bottom of the hole) — faces up into the opening. Split along Z at the
            // other holes' edges, for the same T-junction reason as the outer faces.
            if (sy.x > OpeningRect.MinSpan)
            {
                CollectEdges(allSpanZ);
                EmitJambRun(sz.x, sz.y, min, max, ya, Vector3.up, alongZ: true);
            }

            // Head (top of the hole) — faces down.
            if (sy.y < 1f - OpeningRect.MinSpan)
            {
                CollectEdges(allSpanZ);
                EmitJambRun(sz.x, sz.y, min, max, yb, Vector3.down, alongZ: true);
            }

            // Near jamb — faces along +Z into the opening. Split along Y so it lines up
            // with the bands another hole introduces at different heights.
            if (sz.x > OpeningRect.MinSpan)
            {
                CollectEdges(allSpanY);
                EmitJambRun(sy.x, sy.y, min, max, za, Vector3.forward, alongZ: false);
            }

            // Far jamb — faces along -Z.
            if (sz.y < 1f - OpeningRect.MinSpan)
            {
                CollectEdges(allSpanY);
                EmitJambRun(sy.x, sy.y, min, max, zb, Vector3.back, alongZ: false);
            }
        }

        // Emit a jamb strip [t0..t1], broken at each collected edge inside it.
        private static void EmitJambRun(float t0, float t1, Vector3 min, Vector3 max,
                                        float fixedCoord, Vector3 normal, bool alongZ)
        {
            if (t1 - t0 <= OpeningRect.MinSpan) return;

            float cursor = t0;
            for (int i = 0; i < _bandEdges.Count; i++)
            {
                float e = _bandEdges[i];
                if (e <= cursor + OpeningRect.MinSpan) continue;
                if (e >= t1 - OpeningRect.MinSpan) break;

                EmitJambQuad(min, max, fixedCoord, normal, cursor, e, alongZ);
                cursor = e;
            }
            EmitJambQuad(min, max, fixedCoord, normal, cursor, t1, alongZ);
        }

        private static void EmitJambQuad(Vector3 min, Vector3 max, float fixedCoord,
                                         Vector3 normal, float t0, float t1, bool alongZ)
        {
            if (t1 - t0 <= OpeningRect.MinSpan) return;

            // Jambs are the wall's thickness seen edge-on — collapsed to one texel, like
            // the wall's own ends and top/bottom (see the UV policy note).
            if (alongZ)
            {
                // A horizontal jamb (sill or head) at height fixedCoord, spanning Z.
                float a = Mathf.Lerp(min.z, max.z, t0), b = Mathf.Lerp(min.z, max.z, t1);
                AddQuad(new Vector3(min.x, fixedCoord, a), new Vector3(max.x, fixedCoord, a),
                        new Vector3(max.x, fixedCoord, b), new Vector3(min.x, fixedCoord, b), normal,
                        EdgeUv, EdgeUv, EdgeUv, EdgeUv);
            }
            else
            {
                // A vertical jamb at Z = fixedCoord, spanning Y.
                float a = Mathf.Lerp(min.y, max.y, t0), b = Mathf.Lerp(min.y, max.y, t1);
                AddQuad(new Vector3(min.x, a, fixedCoord), new Vector3(max.x, a, fixedCoord),
                        new Vector3(max.x, b, fixedCoord), new Vector3(min.x, b, fixedCoord), normal,
                        EdgeUv, EdgeUv, EdgeUv, EdgeUv);
            }
        }

        // --- Primitives ----------------------------------------------------------------

        /// <summary>
        /// Append one quad (a-b-c-d, in order around the rim) facing <paramref name="normal"/>.
        /// The winding is CORRECTED against the normal rather than hand-derived per face:
        /// getting it wrong on any of the ~20 emit sites would show up as an invisible or
        /// inside-out patch, so it is computed once here instead.
        /// </summary>
        private static void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal,
                                    Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud)
        {
            // Degenerate guard: a zero-area quad contributes nothing but breaks the
            // "every edge used twice" manifold invariant.
            Vector3 cross = Vector3.Cross(b - a, c - a);
            if (cross.sqrMagnitude < 1e-12f) return;

            int i0 = _verts.Count;

            _verts.Add(a); _verts.Add(b); _verts.Add(c); _verts.Add(d);
            _normals.Add(normal); _normals.Add(normal); _normals.Add(normal); _normals.Add(normal);
            _uvs.Add(ua); _uvs.Add(ub); _uvs.Add(uc); _uvs.Add(ud);

            if (Vector3.Dot(cross, normal) >= 0f)
            {
                _tris.Add(i0); _tris.Add(i0 + 1); _tris.Add(i0 + 2);
                _tris.Add(i0); _tris.Add(i0 + 2); _tris.Add(i0 + 3);
            }
            else
            {
                _tris.Add(i0); _tris.Add(i0 + 2); _tris.Add(i0 + 1);
                _tris.Add(i0); _tris.Add(i0 + 3); _tris.Add(i0 + 2);
            }
        }

        private static void AddEdge(float v)
        {
            v = Mathf.Clamp01(v);
            for (int i = 0; i < _bandEdges.Count; i++)
                if (Mathf.Abs(_bandEdges[i] - v) < OpeningRect.MinSpan) return;
            _bandEdges.Add(v);
        }

        // Insertion sort by span start — the lists here hold a handful of entries at most.
        private static void SortSpans(List<Vector2> spans)
        {
            for (int i = 1; i < spans.Count; i++)
            {
                var key = spans[i];
                int j = i - 1;
                while (j >= 0 && spans[j].x > key.x) { spans[j + 1] = spans[j]; j--; }
                spans[j + 1] = key;
            }
        }
    }
}
