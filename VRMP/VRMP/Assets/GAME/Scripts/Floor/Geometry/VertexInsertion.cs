// VertexInsertion.cs
// Adding a vertex to the triangulation: either inside a triangle (split into 3)
// or on an edge (split the two triangles either side into 2 each), followed by
// Delaunay restoration that flips outward from the new vertex.
//
// TWO INVARIANTS THIS FILE MUST NOT BREAK
//
// 1. A CONSTRAINED EDGE IS NEVER FLIPPED. Flipping one would delete a stair
//    riser the player deliberately cut. The flip loop tests the flag before
//    every flip, and edge splits propagate the flag (and its lineId) to BOTH
//    halves — a split constraint that loses its flag on one half is a crease
//    that silently half-disappears.
//
// 2. INSERTING A VERTEX DOES NOT CHANGE THE SHAPE. The new vertex takes the
//    height the surface already had at its position, sampled barycentrically
//    BEFORE any topology changes. Sampling afterwards would read a partially
//    rewired mesh.

// ⚠ CURRENTLY UNREACHABLE FROM THE GAME. The knife and line-edit tools were
// removed, and nothing else inserts geometry at runtime — the floor is seeded as a
// grid and only ever has its heights moved and its triangles flagged as holes.
//
// KEPT DELIBERATELY, not overlooked. The standalone test suite still exercises this
// code (39 of 40 checks), so it stays proven rather than rotting; IL2CPP strips
// unreachable code from the APK, so it costs the build nothing; and it is the
// hardest part of the whole feature to rebuild from scratch. Restoring a cutting
// tool means calling Insert again, not rewriting a CDT.
//

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Floor.Geometry
{
    public static class VertexInsertion
    {
        // Scratch, reused across calls so insertion allocates nothing.
        private static readonly Stack<(int tri, int edge)> _flipStack = new(64);

        /// <summary>
        /// Insert a vertex at (x,z), choosing the interior or on-edge path from the
        /// local geometry. Returns the vertex id, or -1 if the point is outside the
        /// domain or the mesh is at its vertex ceiling.
        ///
        /// When the point coincides with an existing vertex, that vertex's id is
        /// returned and nothing is inserted — which is exactly how two knife lines
        /// come to share a joint.
        /// </summary>
        public static int Insert(FloorMeshData data, float x, float z, ref int seed,
                                 FloorVertexFlags flags = FloorVertexFlags.None)
        {
            int t = PointLocation.Locate(data, x, z, seed);
            if (t == PointLocation.Outside) return -1;
            seed = t;

            var prox = PointLocation.Classify(data, t, x, z, out int existing, out int edge);

            if (prox == PointLocation.Proximity.OnVertex)
            {
                if (flags != FloorVertexFlags.None) data.AddVFlag(existing, flags);
                return existing;
            }

            if (data.VertexCount >= FloorMeshData.MaxVertices)
            {
                Debug.LogWarning($"[Floor] vertex ceiling ({FloorMeshData.MaxVertices}) reached; " +
                                 "refusing to insert. Simplify the floor or start a new storey.");
                return -1;
            }

            // Sample the height BEFORE mutating anything.
            float y = PointLocation.HeightIn(data, t, x, z);

            return prox == PointLocation.Proximity.OnEdge
                ? InsertOnEdge(data, t, edge, x, y, z, flags)
                : InsertInTriangle(data, t, x, y, z, flags);
        }

        /// <summary>Insert at an explicit height rather than sampling the surface.
        /// Used by the knife, whose new vertices sit on a fitted straight profile
        /// rather than on the old surface.</summary>
        public static int InsertAtHeight(FloorMeshData data, float x, float y, float z,
                                         ref int seed, FloorVertexFlags flags = FloorVertexFlags.None)
        {
            int t = PointLocation.Locate(data, x, z, seed);
            if (t == PointLocation.Outside) return -1;
            seed = t;

            var prox = PointLocation.Classify(data, t, x, z, out int existing, out int edge);

            if (prox == PointLocation.Proximity.OnVertex)
            {
                if (flags != FloorVertexFlags.None) data.AddVFlag(existing, flags);
                return existing;
            }

            if (data.VertexCount >= FloorMeshData.MaxVertices) return -1;

            return prox == PointLocation.Proximity.OnEdge
                ? InsertOnEdge(data, t, edge, x, y, z, flags)
                : InsertInTriangle(data, t, x, y, z, flags);
        }

        // --- Interior split: one triangle becomes three --------------------------

        private static int InsertInTriangle(FloorMeshData data, int t,
                                            float x, float y, float z, FloorVertexFlags flags)
        {
            int v = data.AddVertex(x, y, z, flags);

            int v0 = data.TV(t, 0), v1 = data.TV(t, 1), v2 = data.TV(t, 2);

            // The three outward neighbours and their constrained state, captured
            // before the original triangle is recycled.
            int n0 = data.TN(t, 0), n1 = data.TN(t, 1), n2 = data.TN(t, 2);
            bool c0 = data.IsConstrained(t, 0), c1 = data.IsConstrained(t, 1), c2 = data.IsConstrained(t, 2);
            int l0 = data.TLineId(t, 0), l1 = data.TLineId(t, 1), l2 = data.TLineId(t, 2);
            bool wasHole = data.IsHole(t);

            data.DeleteTriangle(t);

            // Each new triangle keeps one original edge as its own edge 0, so the
            // outward neighbour and constraint transfer straight across.
            int a = data.AddTriangleOriented(v, v1, v2);
            int b = data.AddTriangleOriented(v, v2, v0);
            int c = data.AddTriangleOriented(v, v0, v1);

            // Address every edge by its vertex pair: AddTriangleOriented may have
            // swapped the last two vertices, which renumbers the edge slots.
            WireOuter(data, a, a, v1, v2, n0, c0, l0);
            WireOuter(data, b, b, v2, v0, n1, c1, l1);
            WireOuter(data, c, c, v0, v1, n2, c2, l2);

            // Interior links between the three new triangles.
            LinkByPair(data, a, b, v2, v);
            LinkByPair(data, b, c, v0, v);
            LinkByPair(data, c, a, v1, v);

            if (wasHole)
            {
                data.SetHole(a, true);
                data.SetHole(b, true);
                data.SetHole(c, true);
            }

            _flipStack.Clear();
            _flipStack.Push((a, 0));
            _flipStack.Push((b, 0));
            _flipStack.Push((c, 0));
            RestoreDelaunay(data, v);

            return v;
        }

        // --- Edge split: the two triangles either side each become two -----------

        private static int InsertOnEdge(FloorMeshData data, int t, int edge,
                                        float x, float y, float z, FloorVertexFlags flags)
        {
            data.EdgeVerts(t, edge, out int ea, out int eb);

            bool constrained = data.IsConstrained(t, edge);
            int lineId = data.TLineId(t, edge);
            int other = data.TN(t, edge);

            if (constrained) flags |= FloorVertexFlags.OnConstraint;

            int v = data.AddVertex(x, y, z, flags);

            // Split the near side.
            SplitOneSide(data, t, edge, v, out int a1, out int a2);

            if (other >= 0)
            {
                int oe = data.NeighbourEdgeIndex(other, t);
                SplitOneSide(data, other, oe, v, out int b1, out int b2);

                // The split edge became two halves, ea-v and v-eb. Each exists on
                // both sides of the original edge; pair them up by their vertices.
                PairHalves(data, a1, a2, b1, b2, ea, v);
                PairHalves(data, a1, a2, b1, b2, v, eb);

                if (constrained)
                {
                    ConstrainHalf(data, a1, a2, b1, b2, ea, v, lineId);
                    ConstrainHalf(data, a1, a2, b1, b2, v, eb, lineId);
                }

                _flipStack.Clear();
                _flipStack.Push((a1, 0)); _flipStack.Push((a2, 0));
                _flipStack.Push((b1, 0)); _flipStack.Push((b2, 0));
            }
            else
            {
                // Domain boundary: only the near side exists, and the split halves
                // stay boundary edges.
                SetHalfBoundary(data, a1, a2, ea, v, constrained, lineId);
                SetHalfBoundary(data, a1, a2, v, eb, constrained, lineId);

                data.AddVFlag(v, FloorVertexFlags.Boundary);

                _flipStack.Clear();
                _flipStack.Push((a1, 0)); _flipStack.Push((a2, 0));
            }

            RestoreDelaunay(data, v);
            return v;
        }

        /// <summary>
        /// Replace triangle t (whose <paramref name="edge"/> is being split at v)
        /// with two triangles. Both new triangles put the split half on edge 0 and
        /// the apex-facing side on edge 1, so the caller can wire them positionally.
        /// </summary>
        private static void SplitOneSide(FloorMeshData data, int t, int edge, int v,
                                         out int first, out int second)
        {
            int apex = data.TV(t, edge);
            data.EdgeVerts(t, edge, out int ea, out int eb);

            // The two edges of t that are NOT being split, with their neighbours.
            // Edge (edge+1)%3 is opposite ea, spanning eb->apex.
            // Edge (edge+2)%3 is opposite eb, spanning apex->ea.
            int nEb = data.TN(t, (edge + 1) % 3);
            bool cEb = data.IsConstrained(t, (edge + 1) % 3);
            int lEb = data.TLineId(t, (edge + 1) % 3);

            int nEa = data.TN(t, (edge + 2) % 3);
            bool cEa = data.IsConstrained(t, (edge + 2) % 3);
            int lEa = data.TLineId(t, (edge + 2) % 3);

            bool wasHole = data.IsHole(t);

            data.DeleteTriangle(t);

            first = data.AddTriangleOriented(apex, ea, v);
            second = data.AddTriangleOriented(apex, v, eb);

            // By vertex pair, not slot index — AddTriangleOriented may have
            // swapped the winding, which renumbers the edges.
            WireOuter(data, first, first, apex, ea, nEa, cEa, lEa);
            WireOuter(data, second, second, eb, apex, nEb, cEb, lEb);

            // The seam apex-v is shared by the two halves.
            LinkByPair(data, first, second, apex, v);

            if (wasHole)
            {
                data.SetHole(first, true);
                data.SetHole(second, true);
            }
        }

        // --- Delaunay restoration ------------------------------------------------

        /// <summary>
        /// Flip non-Delaunay edges outward from the new vertex, never crossing a
        /// constrained edge. The stack is pre-loaded by the caller with the edges
        /// opposite <paramref name="v"/> in each freshly created triangle.
        ///
        /// The iteration cap is the same reasoning as the walk's: a float
        /// InCircle can, very rarely, disagree with itself across a flip and
        /// oscillate. Capping degrades mesh quality slightly; not capping hangs
        /// the headset.
        /// </summary>
        private static void RestoreDelaunay(FloorMeshData data, int v)
        {
            int budget = 256;

            while (_flipStack.Count > 0 && budget-- > 0)
            {
                var (t, e) = _flipStack.Pop();

                if (!data.IsPresent(t)) continue;

                // The stack stores an edge slot, but flips renumber slots — re-find
                // the edge opposite v rather than trusting the stored index.
                int corner = data.CornerOf(t, v);
                if (corner < 0) continue;
                e = corner;   // the edge opposite v

                if (data.IsConstrained(t, e)) continue;

                int n = data.TN(t, e);
                if (n < 0) continue;

                int ne = data.NeighbourEdgeIndex(n, t);
                if (ne < 0) continue;

                int far = data.TV(n, ne);   // the vertex opposite the shared edge

                data.EdgeVerts(t, e, out int ea, out int eb);

                // Is `far` inside the circumcircle of (v, ea, eb)? The triangle is
                // CCW by construction, which InCircle requires.
                if (GeoPredicates.InCircle(
                        data.VX(v), data.VZ(v),
                        data.VX(ea), data.VZ(ea),
                        data.VX(eb), data.VZ(eb),
                        data.VX(far), data.VZ(far)) <= 0)
                    continue;

                if (Flip(data, t, e, n, ne, out int newA, out int newB))
                {
                    _flipStack.Push((newA, 0));
                    _flipStack.Push((newB, 0));
                }
            }
        }

        /// <summary>
        /// Replace the two triangles sharing an edge with the two triangles across
        /// the other diagonal. Returns false when the quadrilateral is not convex,
        /// in which case the flip would produce an inverted triangle.
        /// </summary>
        private static bool Flip(FloorMeshData data, int t, int e, int n, int ne,
                                 out int newA, out int newB)
        {
            newA = newB = -1;

            int apexT = data.TV(t, e);
            int apexN = data.TV(n, ne);
            data.EdgeVerts(t, e, out int ea, out int eb);

            // Convexity: both new triangles must come out CCW.
            if (GeoPredicates.Orient2D(data.VX(apexT), data.VZ(apexT),
                                       data.VX(apexN), data.VZ(apexN),
                                       data.VX(eb), data.VZ(eb)) <= 0) return false;
            if (GeoPredicates.Orient2D(data.VX(apexN), data.VZ(apexN),
                                       data.VX(apexT), data.VZ(apexT),
                                       data.VX(ea), data.VZ(ea)) <= 0) return false;

            // Outward neighbours of the quad, with their constraints.
            // In t: edge opposite ea spans eb->apexT; edge opposite eb spans apexT->ea.
            int tEa = data.CornerOf(t, ea), tEb = data.CornerOf(t, eb);
            int nEa = data.CornerOf(n, ea), nEb = data.CornerOf(n, eb);

            int nb_t_ea = data.TN(t, tEa); bool c_t_ea = data.IsConstrained(t, tEa); int l_t_ea = data.TLineId(t, tEa);
            int nb_t_eb = data.TN(t, tEb); bool c_t_eb = data.IsConstrained(t, tEb); int l_t_eb = data.TLineId(t, tEb);
            int nb_n_ea = data.TN(n, nEa); bool c_n_ea = data.IsConstrained(n, nEa); int l_n_ea = data.TLineId(n, nEa);
            int nb_n_eb = data.TN(n, nEb); bool c_n_eb = data.IsConstrained(n, nEb); int l_n_eb = data.TLineId(n, nEb);

            bool hole = data.IsHole(t) && data.IsHole(n);

            data.DeleteTriangle(t);
            data.DeleteTriangle(n);

            // New diagonal apexT->apexN. Both new triangles put it on edge 0.
            // Orientation-safe construction: which of ea/eb ends up on which side
            // depends on the quad's shape, so let the predicate decide rather than
            // asserting a winding. A hand-derived winding here is what produced
            // clockwise triangles that then poisoned every downstream predicate.
            newA = data.AddTriangleOriented(eb, apexN, apexT);
            newB = data.AddTriangleOriented(ea, apexT, apexN);

            if (newA < 0 || newB < 0)
            {
                // Degenerate quad. The originals are already deleted, so rebuild
                // them as they were rather than leaving a hole.
                newA = data.AddTriangleOriented(apexT, ea, eb);
                newB = data.AddTriangleOriented(apexN, eb, ea);
                if (newA >= 0 && newB >= 0) RewireQuad(data, newA, newB,
                    apexT, apexN, ea, eb,
                    nb_t_ea, c_t_ea, l_t_ea, nb_t_eb, c_t_eb, l_t_eb,
                    nb_n_ea, c_n_ea, l_n_ea, nb_n_eb, c_n_eb, l_n_eb);
                return false;
            }

            RewireQuad(data, newA, newB, apexT, apexN, ea, eb,
                nb_t_ea, c_t_ea, l_t_ea, nb_t_eb, c_t_eb, l_t_eb,
                nb_n_ea, c_n_ea, l_n_ea, nb_n_eb, c_n_eb, l_n_eb);

            if (hole)
            {
                data.SetHole(newA, true);
                data.SetHole(newB, true);
            }

            return true;
        }

        /// <summary>
        /// Wire the two triangles of a flipped quad to their four outer neighbours
        /// and to each other, addressing every edge BY ITS VERTEX PAIR rather than
        /// by a slot index. AddTriangleOriented may have swapped a triangle's last
        /// two vertices, which renumbers its edge slots — so any index computed
        /// before construction is unreliable.
        /// </summary>
        private static void RewireQuad(FloorMeshData data, int ta, int tb,
                                       int apexT, int apexN, int ea, int eb,
                                       int nbTea, bool cTea, int lTea,
                                       int nbTeb, bool cTeb, int lTeb,
                                       int nbNea, bool cNea, int lNea,
                                       int nbNeb, bool cNeb, int lNeb)
        {
            // The four outer edges of the quad, each with the neighbour and
            // constraint it carried before the flip.
            //  old t's edge at corner ea spans eb->apexT
            //  old t's edge at corner eb spans apexT->ea
            //  old n's edge at corner ea spans apexN->eb
            //  old n's edge at corner eb spans ea->apexN
            WireOuter(data, ta, tb, eb, apexT, nbTea, cTea, lTea);
            WireOuter(data, ta, tb, apexT, ea, nbTeb, cTeb, lTeb);
            WireOuter(data, ta, tb, apexN, eb, nbNea, cNea, lNea);
            WireOuter(data, ta, tb, ea, apexN, nbNeb, cNeb, lNeb);

            // The new diagonal apexT-apexN is shared by both.
            int sa = FindEdge(data, ta, apexT, apexN);
            int sb = FindEdge(data, tb, apexT, apexN);
            if (sa >= 0) data.SetNeighbour(ta, sa, tb);
            if (sb >= 0) data.SetNeighbour(tb, sb, ta);
        }

        /// <summary>Attach one outer edge (identified by its two vertices) to its
        /// surviving neighbour, on whichever of the two new triangles owns it.</summary>
        private static void WireOuter(FloorMeshData data, int ta, int tb,
                                      int va, int vb, int neighbour, bool constrained, int lineId)
        {
            int t = ta, e = FindEdge(data, ta, va, vb);
            if (e < 0) { t = tb; e = FindEdge(data, tb, va, vb); }
            if (e < 0) return;

            data.SetNeighbour(t, e, neighbour);
            if (neighbour >= 0)
            {
                int ne = FindEdge(data, neighbour, va, vb);
                if (ne >= 0) data.SetNeighbour(neighbour, ne, t);
            }

            if (constrained)
            {
                data.SetConstrained(t, e, true, lineId);
                if (neighbour >= 0)
                {
                    int ne = FindEdge(data, neighbour, va, vb);
                    if (ne >= 0) data.SetConstrained(neighbour, ne, true, lineId);
                }
            }
        }

        /// <summary>
        /// Join the two triangles (one from each side of a split edge) that own the
        /// half-edge (va, vb). Four candidates go in; the two that actually contain
        /// that pair get linked.
        /// </summary>
        private static void PairHalves(FloorMeshData data, int a1, int a2, int b1, int b2,
                                       int va, int vb)
        {
            int first = -1, second = -1;
            foreach (int t in Four(a1, a2, b1, b2))
            {
                if (FindEdge(data, t, va, vb) < 0) continue;
                if (first < 0) first = t;
                else { second = t; break; }
            }
            if (first < 0 || second < 0) return;
            LinkByPair(data, first, second, va, vb);
        }

        private static void ConstrainHalf(FloorMeshData data, int a1, int a2, int b1, int b2,
                                          int va, int vb, int lineId)
        {
            foreach (int t in Four(a1, a2, b1, b2))
            {
                int e = FindEdge(data, t, va, vb);
                if (e >= 0) data.SetConstrained(t, e, true, lineId);
            }
        }

        private static void SetHalfBoundary(FloorMeshData data, int a1, int a2,
                                            int va, int vb, bool constrained, int lineId)
        {
            foreach (int t in Two(a1, a2))
            {
                int e = FindEdge(data, t, va, vb);
                if (e < 0) continue;
                data.SetNeighbour(t, e, -1);
                if (constrained) data.SetConstrained(t, e, true, lineId);
            }
        }

        // Reused scratch so these helpers allocate nothing inside a cut.
        private static readonly int[] _four = new int[4];
        private static readonly int[] _two = new int[2];

        private static int[] Four(int a, int b, int c, int d)
        { _four[0] = a; _four[1] = b; _four[2] = c; _four[3] = d; return _four; }

        private static int[] Two(int a, int b)
        { _two[0] = a; _two[1] = b; return _two; }

        /// <summary>Two-way link between two triangles across the edge they both
        /// contain, identified by its vertex pair.</summary>
        private static void LinkByPair(FloorMeshData data, int ta, int tb, int va, int vb)
        {
            int ea = FindEdge(data, ta, va, vb);
            int eb = FindEdge(data, tb, va, vb);
            if (ea < 0 || eb < 0) return;
            data.SetNeighbour(ta, ea, tb);
            data.SetNeighbour(tb, eb, ta);
        }

        /// <summary>Edge slot of <paramref name="t"/> spanning the unordered pair
        /// (va, vb), or -1.</summary>
        private static int FindEdge(FloorMeshData data, int t, int va, int vb)
        {
            if (t < 0 || !data.IsPresent(t)) return -1;
            for (int e = 0; e < 3; e++)
            {
                data.EdgeVerts(t, e, out int wa, out int wb);
                if ((wa == va && wb == vb) || (wa == vb && wb == va)) return e;
            }
            return -1;
        }
    }
}
