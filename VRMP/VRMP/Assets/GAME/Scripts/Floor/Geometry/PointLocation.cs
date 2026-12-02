// PointLocation.cs
// "Which triangle is under this world point, and how high is the floor there?"
//
// Straight-walk (Lawson) location, seeded from the caller's last result. The
// brush moves continuously, so a cached seed makes the common case 1-3 steps
// rather than a scan.
//
// THE ITERATION CAP IS NOT DEFENSIVE PADDING. With float predicates a walk can
// cycle between two triangles across a near-degenerate edge, and an uncapped
// loop inside Update() is a hung headset, not an exception. The cap converts
// that into a linear-scan fallback plus one warning.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Floor.Geometry
{
    public static class PointLocation
    {
        /// <summary>Returned when the point lies outside the triangulated domain.</summary>
        public const int Outside = -1;

        // Logged once per session rather than once per frame — a walk that cycles
        // tends to keep cycling, and a per-frame LogWarning is its own outage.
        private static bool _warnedCycle;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _warnedCycle = false;

        /// <summary>
        /// Locate the triangle containing (x,z), walking from <paramref name="seed"/>.
        /// Returns <see cref="Outside"/> if the point is beyond the domain edge.
        ///
        /// Holes do NOT stop the walk: a hole triangle is still part of the
        /// topology and must be walkable through, or a cut crossing a basement
        /// would dead-end. Callers that care check <see cref="FloorMeshData.IsHole"/>
        /// on the result.
        /// </summary>
        public static int Locate(FloorMeshData data, float x, float z, int seed = -1)
        {
            int t = ResolveSeed(data, seed);
            if (t < 0) return Outside;

            int cap = data.TriangleCapacity + 8;

            for (int step = 0; step < cap; step++)
            {
                // Collect every edge the point is outside of, then prefer one that
                // actually leads somewhere.
                //
                // Taking the FIRST failing edge is wrong: near a corner the point is
                // outside two edges at once, and if the first happens to be a domain
                // boundary the walk reports Outside for a point that is plainly
                // inside the mesh. That is what made most random chords fail to
                // find their start vertex. Only when NO failing edge has a
                // neighbour is the point genuinely outside.
                int fallbackOutside = -1;
                bool moved = false;

                for (int e = 0; e < 3; e++)
                {
                    data.EdgeVerts(t, e, out int va, out int vb);

                    // Edge va->vb runs CCW around the triangle, so the interior is
                    // to its LEFT. A point strictly to the right is outside across
                    // this edge.
                    int o = GeoPredicates.Orient2D(
                        data.VX(va), data.VZ(va),
                        data.VX(vb), data.VZ(vb),
                        x, z);

                    if (o >= 0) continue;   // inside or on the line: not this edge

                    int n = data.TN(t, e);
                    if (n < 0) { fallbackOutside = e; continue; }

                    t = n;
                    moved = true;
                    break;
                }

                if (moved) continue;

                // No edge led anywhere further in. Either the point is genuinely
                // outside, or the walk stalled against a boundary while a valid
                // triangle exists elsewhere — which happens after a cut leaves the
                // start triangle deleted and the walk restarts from an unrelated
                // corner of the mesh. A single linear scan settles it definitively;
                // it costs one pass and only runs on the rare stall, never on the
                // per-frame brush path where the cached seed keeps the walk short.
                if (fallbackOutside >= 0) return LinearScan(data, x, z);
                return t;                                    // inside every edge
            }

            // Cap hit: almost certainly a cycle across a near-degenerate edge.
            if (!_warnedCycle)
            {
                _warnedCycle = true;
                Debug.LogWarning("[Floor] PointLocation walk hit its iteration cap; " +
                                 "falling back to a linear scan. This means a near-degenerate " +
                                 "triangle exists — run FloorMeshData.Validate().");
            }
            return LinearScan(data, x, z);
        }

        private static int ResolveSeed(FloorMeshData data, int seed)
        {
            if (seed >= 0 && seed < data.TriangleCapacity && data.IsPresent(seed)) return seed;

            for (int t = 0; t < data.TriangleCapacity; t++)
                if (data.IsPresent(t)) return t;

            return -1;
        }

        private static int LinearScan(FloorMeshData data, float x, float z)
        {
            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                if (Contains(data, t, x, z)) return t;
            }
            return Outside;
        }

        /// <summary>Is (x,z) inside triangle t, edges and corners included?</summary>
        public static bool Contains(FloorMeshData data, int t, float x, float z)
        {
            for (int e = 0; e < 3; e++)
            {
                data.EdgeVerts(t, e, out int va, out int vb);
                if (GeoPredicates.Orient2D(data.VX(va), data.VZ(va),
                                           data.VX(vb), data.VZ(vb), x, z) < 0)
                    return false;
            }
            return true;
        }

        // --- Height sampling -----------------------------------------------------

        /// <summary>
        /// Surface height at (x,z), by barycentric interpolation within the located
        /// triangle. Returns false outside the domain.
        ///
        /// This is what makes vertex insertion shape-preserving: a new vertex takes
        /// the height the surface ALREADY had at its position, so splitting a
        /// triangle changes topology without moving the floor a millimetre.
        /// </summary>
        public static bool TrySampleHeight(FloorMeshData data, float x, float z,
                                           out float y, ref int seed)
        {
            y = 0f;
            int t = Locate(data, x, z, seed);
            if (t == Outside) return false;
            seed = t;

            y = HeightIn(data, t, x, z);
            return true;
        }

        /// <summary>Interpolated height at (x,z) assuming it lies in triangle t.</summary>
        public static float HeightIn(FloorMeshData data, int t, float x, float z)
        {
            int v0 = data.TV(t, 0), v1 = data.TV(t, 1), v2 = data.TV(t, 2);

            GeoPredicates.Barycentric(x, z,
                data.VX(v0), data.VZ(v0),
                data.VX(v1), data.VZ(v1),
                data.VX(v2), data.VZ(v2),
                out float wa, out float wb, out float wc);

            return data.VY(v0) * wa + data.VY(v1) * wb + data.VY(v2) * wc;
        }

        // --- Proximity classification --------------------------------------------

        /// <summary>How a probe point relates to an existing feature of the mesh.</summary>
        public enum Proximity
        {
            Interior,   // comfortably inside a triangle
            OnVertex,   // within SnapEps of a vertex -> reuse it
            OnEdge,     // within EdgeEps of an edge  -> split it
        }

        /// <summary>
        /// Classify (x,z) against triangle t. This is the decision that drives
        /// Step 0 of constrained-edge insertion, and the ordering matters: vertex
        /// snapping is tested first and with a LARGER tolerance than edge
        /// splitting, so a cut aimed at a corner lands on the corner rather than
        /// creating a sliver beside it.
        /// </summary>
        public static Proximity Classify(FloorMeshData data, int t, float x, float z,
                                         out int vertex, out int edge)
        {
            vertex = -1;
            edge = -1;

            // 1. Vertices, with the wider tolerance.
            float bestV = GeoPredicates.SnapEps * GeoPredicates.SnapEps;
            for (int c = 0; c < 3; c++)
            {
                int v = data.TV(t, c);
                float dx = data.VX(v) - x, dz = data.VZ(v) - z;
                float d2 = dx * dx + dz * dz;
                if (d2 <= bestV)
                {
                    bestV = d2;
                    vertex = v;
                }
            }
            if (vertex >= 0) return Proximity.OnVertex;

            // 2. Edges, tighter.
            float bestE = GeoPredicates.EdgeEps * GeoPredicates.EdgeEps;
            for (int e = 0; e < 3; e++)
            {
                data.EdgeVerts(t, e, out int va, out int vb);
                float d2 = GeoPredicates.PointSegDistSq(x, z,
                    data.VX(va), data.VZ(va), data.VX(vb), data.VZ(vb), out _);
                if (d2 <= bestE)
                {
                    bestE = d2;
                    edge = e;
                }
            }
            if (edge >= 0) return Proximity.OnEdge;

            return Proximity.Interior;
        }
    }
}
