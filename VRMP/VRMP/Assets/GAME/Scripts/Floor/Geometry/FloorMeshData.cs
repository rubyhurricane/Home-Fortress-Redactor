// FloorMeshData.cs
// The floor's topological truth: a triangulation of the XZ plane with a height
// carried per vertex. Every tool mutates this; FloorMeshBuilder reads it to
// produce a renderable Mesh.
//
// STRUCTURE: triangle-with-neighbours, in struct-of-arrays form.
// Triangle t occupies slots 3t..3t+2. Edge e of triangle t is OPPOSITE vertex
// _tv[3t+e], so it spans _tv[3t+(e+1)%3] -> _tv[3t+(e+2)%3], and the triangle
// on the other side of it is _tn[3t+e] (-1 when there is none).
//
// WHY NOT HALF-EDGE
// Per-edge records mean three times the object count: either class allocations
// (GC pressure inside a brush stroke, which is fatal on a Quest) or a struct
// array that IS this neighbour array with worse locality. Every operation this
// feature performs — constrained-edge insertion, triangle splitting, hole
// marking, point location, mesh emission — walks triangles and needs only _tn.
// Half-edge wins on edge collapse and non-manifold topology, neither of which
// occurs here. Serialization is also a straight int/float dump.
//
// FREE LIST, NOT COMPACTION. Deleted triangles are flagged and their ids pushed
// for reuse, so ids stay stable: an undo command can hold a triangle id across
// intervening edits. Compaction would invalidate every stored reference.
//
// 2.5D CONSTRAINT: the triangulation is purely 2D (XZ); Y is a payload
// interpolated barycentrically. There is exactly one height per (x,z) — no
// overhangs, no caves. A vertical face exists only as a constrained edge whose
// two sides carry different heights (a stair riser), which has zero XZ footprint
// and is therefore invisible to the downward raycasts the rest of the game uses
// to seat walls. That is the correct behaviour, not a limitation to work around.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Floor.Geometry
{
    /// <summary>Per-vertex flags.</summary>
    [System.Flags]
    public enum FloorVertexFlags : byte
    {
        None = 0,
        Boundary = 1 << 0,      // on the outer edge of the domain
        OnConstraint = 1 << 1,  // touched by at least one constrained edge
        Locked = 1 << 2,        // height not editable by the brush
    }

    /// <summary>Per-triangle flags.</summary>
    [System.Flags]
    public enum FloorTriFlags : byte
    {
        None = 0,
        Deleted = 1 << 0,   // free-list slot; not part of the triangulation
        Hole = 1 << 1,      // cut away by the Void tool; not rendered, not collided
    }

    public class FloorMeshData
    {
        // --- Vertices ------------------------------------------------------------
        private readonly List<float> _vx = new(256);
        private readonly List<float> _vz = new(256);
        private readonly List<float> _vy = new(256);   // the HEIGHT payload
        private readonly List<byte> _vFlags = new(256);

        // --- Triangles (3 slots each) --------------------------------------------
        private readonly List<int> _tv = new(768);          // vertex ids
        private readonly List<int> _tn = new(768);          // neighbour tri ids, -1 = none
        private readonly List<int> _tLineId = new(768);     // owning crease line per edge, -1 = none
        private readonly List<byte> _tFlags = new(256);     // one per triangle
        private readonly List<byte> _tConstrained = new(256); // one per triangle, low 3 bits

        private readonly List<int> _freeTris = new(32);

        /// <summary>Bumped whenever the TOPOLOGY changes (not on a mere height edit).
        /// FloorLevel uses this to decide between a cheap vertex-only mesh update
        /// and a full rebuild — the difference between a comfortable brush and a
        /// juddery one.</summary>
        public int TopologyVersion { get; private set; }

        /// <summary>Hard ceiling. Sharp-edge duplication multiplies the render
        /// vertex count 2-3x, and a 16-bit index buffer truncates SILENTLY at
        /// 65535 — a floor with a chunk missing and no error. Nothing adds vertices
        /// at runtime now that the knife is gone, so this only bounds the seed grid,
        /// but the check stays: the failure it guards against is invisible.</summary>
        public const int MaxVertices = 40000;

        public int VertexCount => _vx.Count;
        public int TriangleCapacity => _tFlags.Count;

        // --- Vertex accessors ----------------------------------------------------

        public float VX(int v) => _vx[v];
        public float VZ(int v) => _vz[v];
        public float VY(int v) => _vy[v];
        public void SetVY(int v, float y) => _vy[v] = y;

        public Vector3 VertexPos(int v) => new Vector3(_vx[v], _vy[v], _vz[v]);

        public FloorVertexFlags VFlags(int v) => (FloorVertexFlags)_vFlags[v];
        public void AddVFlag(int v, FloorVertexFlags f) => _vFlags[v] = (byte)(_vFlags[v] | (byte)f);
        public bool HasVFlag(int v, FloorVertexFlags f) => (_vFlags[v] & (byte)f) != 0;

        // --- Triangle accessors --------------------------------------------------

        public int TV(int t, int corner) => _tv[3 * t + corner];
        public int TN(int t, int edge) => _tn[3 * t + edge];
        public int TLineId(int t, int edge) => _tLineId[3 * t + edge];

        public bool IsDeleted(int t) => (_tFlags[t] & (byte)FloorTriFlags.Deleted) != 0;
        public bool IsHole(int t) => (_tFlags[t] & (byte)FloorTriFlags.Hole) != 0;

        /// <summary>Part of the triangulation and not cut away — i.e. rendered.</summary>
        public bool IsLive(int t) => _tFlags[t] == 0;

        /// <summary>Part of the triangulation, whether or not it has been cut away.
        /// Topology walks use this; rendering uses <see cref="IsLive"/>.</summary>
        public bool IsPresent(int t) => (_tFlags[t] & (byte)FloorTriFlags.Deleted) == 0;

        public void SetHole(int t, bool hole)
        {
            if (hole) _tFlags[t] = (byte)(_tFlags[t] | (byte)FloorTriFlags.Hole);
            else _tFlags[t] = (byte)(_tFlags[t] & ~(byte)FloorTriFlags.Hole);
            TopologyVersion++;
        }

        public bool IsConstrained(int t, int edge) => (_tConstrained[t] & (1 << edge)) != 0;

        /// <summary>Set or clear the constrained flag on one side of an edge.
        /// Prefer <see cref="SetConstrainedBoth"/> — a flag set on only one side of
        /// a shared edge is the classic source of a mesh that renders correctly but
        /// shades wrongly, and Validate() reports it.</summary>
        public void SetConstrained(int t, int edge, bool on, int lineId = -1)
        {
            if (on) _tConstrained[t] = (byte)(_tConstrained[t] | (1 << edge));
            else _tConstrained[t] = (byte)(_tConstrained[t] & ~(1 << edge));
            _tLineId[3 * t + edge] = on ? lineId : -1;
            TopologyVersion++;
        }

        /// <summary>Set the constrained flag on an edge and on its neighbour's
        /// matching slot, so the two sides always agree.</summary>
        public void SetConstrainedBoth(int t, int edge, bool on, int lineId = -1)
        {
            SetConstrained(t, edge, on, lineId);
            int n = _tn[3 * t + edge];
            if (n < 0) return;
            int ne = NeighbourEdgeIndex(n, t);
            if (ne >= 0) SetConstrained(n, ne, on, lineId);
        }

        /// <summary>Which edge slot of triangle <paramref name="t"/> faces
        /// <paramref name="neighbour"/>, or -1.</summary>
        public int NeighbourEdgeIndex(int t, int neighbour)
        {
            int b = 3 * t;
            if (_tn[b] == neighbour) return 0;
            if (_tn[b + 1] == neighbour) return 1;
            if (_tn[b + 2] == neighbour) return 2;
            return -1;
        }

        /// <summary>The two vertex ids spanning edge <paramref name="edge"/> of triangle t,
        /// in CCW order around the triangle.</summary>
        public void EdgeVerts(int t, int edge, out int va, out int vb)
        {
            int b = 3 * t;
            va = _tv[b + (edge + 1) % 3];
            vb = _tv[b + (edge + 2) % 3];
        }

        /// <summary>Corner slot (0-2) holding vertex v in triangle t, or -1.</summary>
        public int CornerOf(int t, int v)
        {
            int b = 3 * t;
            if (_tv[b] == v) return 0;
            if (_tv[b + 1] == v) return 1;
            if (_tv[b + 2] == v) return 2;
            return -1;
        }

        // --- Construction --------------------------------------------------------

        public void Clear()
        {
            _vx.Clear(); _vz.Clear(); _vy.Clear(); _vFlags.Clear();
            _tv.Clear(); _tn.Clear(); _tLineId.Clear();
            _tFlags.Clear(); _tConstrained.Clear();
            _freeTris.Clear();
            TopologyVersion++;
        }

        public int AddVertex(float x, float y, float z, FloorVertexFlags flags = FloorVertexFlags.None)
        {
            _vx.Add(x); _vy.Add(y); _vz.Add(z);
            _vFlags.Add((byte)flags);
            return _vx.Count - 1;
        }

        /// <summary>Allocate a triangle, reusing a free-list slot when one exists.
        /// Neighbours are initialised to -1; the caller wires them.</summary>
        public int AddTriangle(int v0, int v1, int v2)
        {
            int t;
            if (_freeTris.Count > 0)
            {
                t = _freeTris[_freeTris.Count - 1];
                _freeTris.RemoveAt(_freeTris.Count - 1);
                int b = 3 * t;
                _tv[b] = v0; _tv[b + 1] = v1; _tv[b + 2] = v2;
                _tn[b] = -1; _tn[b + 1] = -1; _tn[b + 2] = -1;
                _tLineId[b] = -1; _tLineId[b + 1] = -1; _tLineId[b + 2] = -1;
                _tFlags[t] = 0;
                _tConstrained[t] = 0;
            }
            else
            {
                t = _tFlags.Count;
                _tv.Add(v0); _tv.Add(v1); _tv.Add(v2);
                _tn.Add(-1); _tn.Add(-1); _tn.Add(-1);
                _tLineId.Add(-1); _tLineId.Add(-1); _tLineId.Add(-1);
                _tFlags.Add(0);
                _tConstrained.Add(0);
            }
            TopologyVersion++;
            return t;
        }

        /// <summary>
        /// Add a triangle, swapping the last two vertices if that is what it takes
        /// to come out counter-clockwise. Returns -1 for a degenerate (collinear)
        /// triple, which contributes nothing and must not be stored.
        ///
        /// Every construction site goes through this rather than asserting a
        /// winding it derived by hand. Hand-derived winding is what produced
        /// clockwise triangles from the edge flip, and a clockwise triangle poisons
        /// every predicate downstream — Orient2D, InCircle and the location walk
        /// all assume CCW. This is the same "compute the winding, don't assume it"
        /// discipline HoledBoxMeshBuilder.AddQuad uses for its normals.
        /// </summary>
        public int AddTriangleOriented(int v0, int v1, int v2)
        {
            int o = GeoPredicates.Orient2D(_vx[v0], _vz[v0], _vx[v1], _vz[v1], _vx[v2], _vz[v2]);
            if (o == 0) return -1;
            return o > 0 ? AddTriangle(v0, v1, v2) : AddTriangle(v0, v2, v1);
        }

        /// <summary>Return a triangle to the free list. Does NOT unlink neighbours —
        /// callers deleting a cavity rewire the boundary afterwards.</summary>
        public void DeleteTriangle(int t)
        {
            if (IsDeleted(t)) return;
            _tFlags[t] = (byte)FloorTriFlags.Deleted;
            _freeTris.Add(t);
            TopologyVersion++;
        }

        /// <summary>Wire the two-way neighbour link across an edge. Passing -1 for
        /// <paramref name="tb"/> marks a domain boundary.</summary>
        public void LinkNeighbours(int ta, int ea, int tb)
        {
            _tn[3 * ta + ea] = tb;
            if (tb < 0) return;

            // Find which edge of tb faces ta by matching the shared vertex pair.
            EdgeVerts(ta, ea, out int va, out int vb);
            for (int e = 0; e < 3; e++)
            {
                EdgeVerts(tb, e, out int wa, out int wb);
                if ((wa == va && wb == vb) || (wa == vb && wb == va))
                {
                    _tn[3 * tb + e] = ta;
                    return;
                }
            }
        }

        public void SetNeighbour(int t, int edge, int neighbour) => _tn[3 * t + edge] = neighbour;

        public void SetLineId(int t, int edge, int lineId) => _tLineId[3 * t + edge] = lineId;

        // --- Seeding -------------------------------------------------------------

        /// <summary>
        /// Reset to a flat rectangle spanning [minX,maxX] x [minZ,maxZ] at height y:
        /// four corners, two triangles, four constrained boundary edges. This is
        /// what a new storey starts as, and what the ground floor is seeded with in
        /// place of the old 60x60 Cube.
        /// </summary>
        public void SeedQuad(float minX, float minZ, float maxX, float maxZ, float y)
        {
            Clear();

            // CCW when viewed from +Y (looking down): the winding every predicate
            // in GeoPredicates assumes.
            int v0 = AddVertex(minX, y, minZ, FloorVertexFlags.Boundary);
            int v1 = AddVertex(maxX, y, minZ, FloorVertexFlags.Boundary);
            int v2 = AddVertex(maxX, y, maxZ, FloorVertexFlags.Boundary);
            int v3 = AddVertex(minX, y, maxZ, FloorVertexFlags.Boundary);

            int t0 = AddTriangle(v0, v1, v2);
            int t1 = AddTriangle(v0, v2, v3);

            // t0 edge 0 is opposite v0, spanning v1->v2. t1 edge 0 is opposite v0,
            // spanning v2->v3. The shared edge v0-v2 is t0's edge 1 and t1's edge 2.
            LinkNeighbours(t0, 1, t1);

            // The domain boundary is a constrained edge: it must not be flipped
            // away, and FloorMeshBuilder treats it as a hard shading break so the
            // floor's outer rim reads crisply.
            SetConstrained(t0, 0, true);  // v1->v2
            SetConstrained(t0, 2, true);  // v0->v1
            SetConstrained(t1, 0, true);  // v2->v3
            SetConstrained(t1, 1, true);  // v3->v0

            TopologyVersion++;
        }

        /// <summary>
        /// Reset to a flat rectangle already subdivided into a regular grid of
        /// <paramref name="cell"/>-metre squares, each split into two triangles.
        ///
        /// WHY THE FLOOR STARTS SUBDIVIDED
        /// A bare quad has vertices only at its four corners, so the brush has
        /// nothing to move anywhere else — the floor could not be shaped at all
        /// until a knife cut had first introduced vertices. That makes the knife a
        /// prerequisite for the brush, which is backwards: sculpting is the simple
        /// operation and should work immediately.
        ///
        /// The grid is the working resolution the brush sculpts. The structure is
        /// still an arbitrary triangulation rather than a heightmap — the constrained
        /// edge machinery it carries is what keeps a hole's rim sharp — but with the
        /// knife removed nothing subdivides it further at runtime.
        ///
        /// COST IS QUADRATIC IN THE CELL COUNT, so choose the cell size with care: a
        /// 60x60 floor at 1 m is 3,721 vertices and 7,200 triangles, which is fine,
        /// but at 0.25 m it would be 58,081 vertices — past the 16-bit index limit
        /// before the player has done anything. The caller clamps this.
        /// </summary>
        public void SeedGrid(float minX, float minZ, float maxX, float maxZ, float y, float cell)
        {
            Clear();

            float w = maxX - minX, h = maxZ - minZ;
            if (w <= 0f || h <= 0f || cell <= 0f)
            {
                SeedQuad(minX, minZ, maxX, maxZ, y);
                return;
            }

            int nx = Mathf.RoundToInt(w / cell); if (nx < 1) nx = 1;
            int nz = Mathf.RoundToInt(h / cell); if (nz < 1) nz = 1;

            // Refuse to build something that cannot be rendered. Falling back to a
            // single quad keeps the floor usable rather than silently truncating it.
            long verts = (long)(nx + 1) * (nz + 1);
            if (verts > MaxVertices)
            {
                Debug.LogWarning($"[Floor] grid {nx}x{nz} would need {verts} vertices " +
                                 $"(cap {MaxVertices}); falling back to a single quad.");
                SeedQuad(minX, minZ, maxX, maxZ, y);
                return;
            }

            // --- Vertices, row by row --------------------------------------------
            for (int j = 0; j <= nz; j++)
            {
                float vz = Mathf.Lerp(minZ, maxZ, j / (float)nz);
                for (int i = 0; i <= nx; i++)
                {
                    float vx = Mathf.Lerp(minX, maxX, i / (float)nx);
                    bool edge = i == 0 || j == 0 || i == nx || j == nz;
                    AddVertex(vx, y, vz,
                              edge ? FloorVertexFlags.Boundary : FloorVertexFlags.None);
                }
            }

            int Index(int i, int j) => j * (nx + 1) + i;

            // --- Triangles, two per cell -----------------------------------------
            // The diagonal alternates in a checkerboard. A grid whose diagonals all
            // run the same way has a visible directional bias when sculpted — mounds
            // come out subtly diamond-shaped — and alternating costs nothing.
            for (int j = 0; j < nz; j++)
            {
                for (int i = 0; i < nx; i++)
                {
                    int a = Index(i, j);
                    int b = Index(i + 1, j);
                    int c = Index(i + 1, j + 1);
                    int d = Index(i, j + 1);

                    if (((i + j) & 1) == 0)
                    {
                        AddTriangle(a, b, c);
                        AddTriangle(a, c, d);
                    }
                    else
                    {
                        AddTriangle(a, b, d);
                        AddTriangle(b, c, d);
                    }
                }
            }

            // Derive every neighbour link at once rather than wiring them by hand.
            // This is the same routine the save codec uses and the round-trip test
            // covers, so the grid inherits that verification instead of adding a
            // second hand-rolled linking path to get wrong.
            if (!RebuildNeighbours())
            {
                Debug.LogError("[Floor] grid seeding produced a non-manifold mesh; " +
                               "falling back to a single quad.");
                SeedQuad(minX, minZ, maxX, maxZ, y);
                return;
            }

            // The outer rim stays constrained, exactly as SeedQuad's does: it must
            // never be flipped away, and FloorMeshBuilder treats it as a hard shading
            // break so the floor's edge reads crisply.
            //
            // INTERIOR EDGES ARE LEFT UNCONSTRAINED on purpose. Constraining them
            // would make every grid line a permanent sharp crease, so the whole floor
            // would shade faceted and the Delaunay flips that keep triangle quality
            // reasonable would all be forbidden.
            for (int t = 0; t < TriangleCapacity; t++)
            {
                if (!IsPresent(t)) continue;
                for (int e = 0; e < 3; e++)
                    if (TN(t, e) < 0) SetConstrained(t, e, true);
            }

            TopologyVersion++;
        }

        // --- Queries -------------------------------------------------------------

        /// <summary>
        /// Collect vertices whose XZ position lies within <paramref name="radius"/>
        /// of (x,z). The brush's inner loop.
        ///
        /// Linear for now — a 0.5 m brush over a few thousand vertices is well
        /// inside budget. It exists as a method from day one precisely so a uniform
        /// grid can replace the body later without touching a single caller.
        /// </summary>
        public void QueryVerticesInRadius(float x, float z, float radius, List<int> into)
        {
            into.Clear();
            float r2 = radius * radius;
            for (int v = 0; v < _vx.Count; v++)
            {
                float dx = _vx[v] - x, dz = _vz[v] - z;
                if (dx * dx + dz * dz <= r2) into.Add(v);
            }
        }

        /// <summary>XZ bounding box of all vertices. Used to size a new storey's
        /// slab to the footprint of the one below rather than a fixed 60x60.</summary>
        public bool TryGetBoundsXZ(out float minX, out float minZ, out float maxX, out float maxZ)
        {
            minX = minZ = float.MaxValue;
            maxX = maxZ = float.MinValue;
            if (_vx.Count == 0) return false;

            for (int v = 0; v < _vx.Count; v++)
            {
                if (_vx[v] < minX) minX = _vx[v];
                if (_vx[v] > maxX) maxX = _vx[v];
                if (_vz[v] < minZ) minZ = _vz[v];
                if (_vz[v] > maxZ) maxZ = _vz[v];
            }
            return true;
        }

        /// <summary>
        /// Squared distance from a point to the nearest LIVE vertex, and that
        /// vertex's index. False when the mesh has no live triangle at all.
        ///
        /// ⚠ LIVE ONLY, and that is the entire point of this existing alongside
        /// TryGetBoundsXZ. The bounding box spans EVERY vertex, including the ones
        /// left behind by triangles the Void tool killed, so a storey whose visible
        /// remnant is across the room still claims a box reaching the player. Point
        /// location has the same blind spot by design — its own header says holes do
        /// not stop the walk and callers that care must check IsHole — so sampling a
        /// height inside a cut-away region happily returns a surface that is not
        /// there.
        ///
        /// Anything asking "which floor is nearest to my hands" has to mean the floor
        /// the player can SEE, so it must measure against live geometry.
        ///
        /// Vertices rather than triangle interiors: a vertex scan is a few thousand
        /// float ops, it needs no point-in-triangle test, and the error is bounded by
        /// the grid spacing — which is 1 m by default and cannot change which storey
        /// wins when they are metres apart. This runs once per grab, not per frame.
        /// </summary>
        /// <param name="aboveBias">Multiplier on the vertical distance to a vertex
        /// that sits ABOVE the query point. 1 leaves the metric euclidean.
        ///
        /// ⚠ APPLIED INSIDE THE SEARCH, not by the caller afterwards. Picking the
        /// nearest vertex by one metric and then scoring it with another does not
        /// return the minimum of either: the winner is whichever vertex happened to
        /// be closest in the unbiased sense, scored in the biased one. The result
        /// jumps as the player moves and a slab's reported distance is not its
        /// distance under any consistent measure.</param>
        public bool TryNearestLiveVertex(float x, float y, float z,
                                         out float bestSqr, out int bestVertex,
                                         float aboveBias = 1f)
        {
            bestSqr = float.MaxValue;
            bestVertex = -1;

            // Mark the vertices that a live triangle actually uses. A vertex can
            // outlive every triangle that referenced it, and those are precisely the
            // ones that must not count.
            EnsureLiveVertexMask();

            for (int v = 0; v < _vx.Count; v++)
            {
                if (!_liveVertex[v]) continue;

                float dx = _vx[v] - x;
                float dz = _vz[v] - z;

                // Positive when the vertex is BELOW the query point — the ordinary
                // case of a floor under the hands.
                float drop = y - _vy[v];
                float dy = drop >= 0f ? drop : -drop * aboveBias;

                float sqr = dx * dx + dy * dy + dz * dz;

                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    bestVertex = v;
                }
            }

            return bestVertex >= 0;
        }

        private bool[] _liveVertex = System.Array.Empty<bool>();

        private void EnsureLiveVertexMask()
        {
            if (_liveVertex.Length < _vx.Count) _liveVertex = new bool[_vx.Count];
            else System.Array.Clear(_liveVertex, 0, _vx.Count);

            int cap = _tFlags.Count;
            for (int t = 0; t < cap; t++)
            {
                if (!IsLive(t)) continue;
                _liveVertex[_tv[3 * t]] = true;
                _liveVertex[_tv[3 * t + 1]] = true;
                _liveVertex[_tv[3 * t + 2]] = true;
            }
        }

        /// <summary>Number of triangles that are present and not holes.</summary>
        public int CountLive()
        {
            int n = 0;
            for (int t = 0; t < _tFlags.Count; t++) if (IsLive(t)) n++;
            return n;
        }

        // --- Raw array access, for the codec only --------------------------------
        // FloorCodec needs to dump and restore these wholesale. Exposed as the
        // backing lists rather than copies so encoding allocates nothing.

        public List<float> RawVX => _vx;
        public List<float> RawVZ => _vz;
        public List<float> RawVY => _vy;
        public List<byte> RawVFlags => _vFlags;
        public List<int> RawTV => _tv;
        public List<int> RawTN => _tn;
        public List<int> RawTLineId => _tLineId;
        public List<byte> RawTFlags => _tFlags;
        public List<byte> RawTConstrained => _tConstrained;
        public List<int> RawFreeTris => _freeTris;

        public void BumpTopology() => TopologyVersion++;

        /// <summary>
        /// Rebuild every neighbour link from the vertex lists alone. Used after a
        /// load, where neighbours are deliberately not stored (they are derivable,
        /// and deriving them validates the file as a side effect).
        ///
        /// Returns false if any edge is claimed by more than two triangles, which
        /// means a corrupt save — the caller should reject the file rather than
        /// carry on with a non-manifold mesh.
        /// </summary>
        public bool RebuildNeighbours()
        {
            for (int i = 0; i < _tn.Count; i++) _tn[i] = -1;

            var edgeMap = new Dictionary<long, int>(_tFlags.Count * 2);

            for (int t = 0; t < _tFlags.Count; t++)
            {
                if (!IsPresent(t)) continue;
                for (int e = 0; e < 3; e++)
                {
                    EdgeVerts(t, e, out int va, out int vb);
                    long key = EdgeKey(va, vb);

                    if (edgeMap.TryGetValue(key, out int packedOther))
                    {
                        int ot = packedOther >> 2;
                        int oe = packedOther & 3;

                        // A third claimant means the file is corrupt.
                        if (_tn[3 * ot + oe] >= 0) return false;

                        _tn[3 * t + e] = ot;
                        _tn[3 * ot + oe] = t;
                        edgeMap.Remove(key);
                    }
                    else
                    {
                        edgeMap[key] = (t << 2) | e;
                    }
                }
            }

            TopologyVersion++;
            return true;
        }

        // --- Growing the footprint -----------------------------------------------

        /// <summary>
        /// Add grid cells covering the disc at (cx,cz), extending the floor beyond
        /// its current footprint. Returns the number of cells added.
        ///
        /// GROWTH SNAPS TO THE SAME GLOBAL LATTICE THE SEED USED, so a new cell's
        /// corners land exactly on existing vertices and the two share them. Growing
        /// off a free-floating position instead would butt new triangles against old
        /// ones along coincident-but-distinct vertices — a visible crack, and a mesh
        /// whose neighbour links cannot be derived.
        ///
        /// The lattice is THE FLOOR'S OWN, found on its vertices (FindLatticeFrame),
        /// not a fixed one. A floor that has never been moved sits on the lattice
        /// anchored at the origin (cell k spans [k*cell, (k+1)*cell]): SeedGrid lays
        /// its vertices on Lerp(min, max, i/n), which lands on that lattice because a
        /// new storey's bounds are rounded outward to it before seeding. The
        /// two-handed move then turns and shifts the whole floor, and its lattice
        /// with it.
        ///
        /// Everything below works in LATTICE coordinates (u, v): the disc centre is
        /// taken into them on entry, existing vertices are matched in them, and new
        /// corners are placed from them back into the level's space.
        ///
        /// <paramref name="height"/> is where the new floor goes: the height the
        /// player's ray landed at. It is given to every genuinely new vertex AND to
        /// every reused DEAD one (left from floor that was cut or undone — see
        /// NodeAt). Live vertices keep their height: the floor that is there stays.
        /// </summary>
        public int GrowDisc(float cx, float cz, float radius, float cell, float height) =>
            GrowDiscCore(cx, cz, radius, cell, height, null);

        /// <summary>
        /// What GrowDisc WOULD add here, without adding it: four corners per cell
        /// (i,j), (i+1,j), (i+1,j+1), (i,j+1), appended to <paramref name="corners"/>
        /// in level space. Returns the number of cells. The mesh is not touched.
        ///
        /// THE SAME PASS, NOT A COPY OF IT. The Void tool's preview shows the player
        /// where grip will put floor, and a second implementation of the eligibility
        /// rules would drift from the first the next time either changed — the
        /// preview would then promise cells that never grow, or hide ones that do.
        /// </summary>
        public int PreviewGrowDisc(float cx, float cz, float radius, float cell, float height,
                                   List<Vector3> corners) =>
            corners == null ? 0 : GrowDiscCore(cx, cz, radius, cell, height, corners);

        /// <summary>
        /// GrowDisc's body. With <paramref name="preview"/> null it grows; otherwise
        /// it is a dry run that reports the cells into it and leaves the mesh alone.
        /// </summary>
        private int GrowDiscCore(float cx, float cz, float radius, float cell, float height,
                                 List<Vector3> preview)
        {
            if (cell <= 0f || radius <= 0f) return 0;

            // Into the floor's own lattice. A disc is round, so only its centre
            // needs mapping; cx/cz are not used again below.
            FindLatticeFrame(cell);
            ToLattice(cx, cz, out float cu, out float cv);

            // Cell range covering the disc's bounding box.
            int i0 = Mathf.FloorToInt((cu - radius) / cell);
            int i1 = Mathf.FloorToInt((cu + radius) / cell);
            int j0 = Mathf.FloorToInt((cv - radius) / cell);
            int j1 = Mathf.FloorToInt((cv + radius) / cell);

            // EARLY OUT WHEN EVERY CELL UNDER THE DISC ALREADY HAS FLOOR.
            //
            // This runs every frame the grip is held, and on most of them the brush is
            // over existing floor with nothing to add. The scans below are
            // O(vertices + triangles), so they must be skipped when there is provably
            // nothing to do.
            //
            // ⚠ THIS USED TO BE A BOUNDING-BOX TEST, and that was the "some areas never
            // grow, from whichever side I paint" bug. "The disc is inside the floor's
            // bounding box" was read as "the disc is over floor" — true only for a
            // rectangle. Grow the floor into an L and the bounding box swallows the
            // empty notch between the arms: every dab over it returned 0 before
            // looking. Measured: painting such a notch from five directions added
            // nothing, and random growth left gaps that painting directly on them
            // could not fill.
            //
            // Asking the triangulation instead is exact and still cheap: a handful of
            // cells sit under the disc, and each is one point-location walk seeded
            // from the last. A cell whose centre lies in no present triangle is empty
            // and sends us down the full path.
            if (AllCellsUnderDiscCovered(cu, cv, radius * radius, i0, i1, j0, j1, cell))
                return 0;

            // Which vertices carry visible floor. The rest — left behind by a cut, an
            // undone growth, a deleted triangle — are DEAD: they still sit at whatever
            // height they had when the floor there went away.
            MarkLiveVertices();

            // Index existing vertices by lattice node so a new cell reuses them. Where
            // a live and a dead vertex share a node, the live one wins: a new cell
            // must attach to the floor that is there, not to a ghost of an old one.
            _latticeIndex.Clear();
            _settled.Clear();
            for (int v = 0; v < _vx.Count; v++)
            {
                ToLattice(_vx[v], _vz[v], out float u, out float w);
                if (!TryLatticeNode(u, w, cell, out long key)) continue;
                if (_latticeIndex.TryGetValue(key, out int prev) && _liveVert[prev]) continue;
                _latticeIndex[key] = v;
            }

            // Which cells already have geometry, so growth only fills gaps. A cell
            // is taken if any present triangle's centroid falls in it — cheaper and
            // more robust than matching corner sets, and a partially covered cell
            // must not be filled again or the two overlap.
            _occupied.Clear();
            for (int t = 0; t < _tFlags.Count; t++)
            {
                if (!IsPresent(t)) continue;
                int b = 3 * t;
                float ox = (_vx[_tv[b]] + _vx[_tv[b + 1]] + _vx[_tv[b + 2]]) / 3f;
                float oz = (_vz[_tv[b]] + _vz[_tv[b + 1]] + _vz[_tv[b + 2]]) / 3f;
                ToLattice(ox, oz, out float ou, out float ow);
                _occupied.Add(CellKey(Mathf.FloorToInt(ou / cell), Mathf.FloorToInt(ow / cell)));
            }

            float r2 = radius * radius;
            int added = 0;

            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    if (_occupied.Contains(CellKey(i, j))) continue;

                    // A CELL IS ELIGIBLE WHEN THE DISC OVERLAPS IT AT ALL — not when
                    // the disc covers its centre.
                    //
                    // The centre rule was tried first, to mirror how the cutting half
                    // picks triangles (by centroid). It fails badly for any brush
                    // smaller than a cell: with the default radius 0.5 on a 1 m grid,
                    // the disc can only ever reach a centre if the player aims within
                    // 0.5 m of it, so sweeping along an edge grew a cell at
                    // z = -2.5, -1.5, -0.5 and NOTHING at z = -3, -2, -1, 0. Measured
                    // exactly that alternation. On a small new storey, where the
                    // player is close to every edge, it reads as "it builds one way
                    // but refuses another".
                    //
                    // Overlap is the honest test of "the brush is over this cell".
                    // It does make growing reach slightly further than cutting
                    // removes, which is the right way round: failing to add ground
                    // you asked for is a dead tool, while adding one cell too many is
                    // undone by a tap of the trigger.
                    if (!DiscOverlapsCell(cu, cv, r2, i, j, cell)) continue;

                    // ANY CELL, NOT ONLY ONE TOUCHING THE FLOOR (2026-11-09).
                    //
                    // Growth used to require a shared corner with existing geometry,
                    // so pointing at a spot away from the built floor did nothing and
                    // previewed nothing — the player had to crawl the edge out to it.
                    // A detached patch is harmless here: point location falls back to
                    // a linear scan when a walk leaves its component, nothing else
                    // assumes the floor is connected, and an island lies on the same
                    // lattice (FindLatticeFrame), so growing towards it later meets
                    // it on shared nodes and the two become one floor.

                    if (_vx.Count + 4 > MaxVertices) return added;

                    if (preview != null)
                    {
                        // DRY RUN. Report the corners where growth would put them, and
                        // leave the cell taken and its nodes known exactly as the real
                        // pass does.
                        PreviewCorner(i, j, cell, height, preview);
                        PreviewCorner(i + 1, j, cell, height, preview);
                        PreviewCorner(i + 1, j + 1, cell, height, preview);
                        PreviewCorner(i, j + 1, cell, height, preview);
                        _occupied.Add(CellKey(i, j));
                        added++;
                        continue;
                    }

                    int a = NodeAt(i, j, cell, height);
                    int b2 = NodeAt(i + 1, j, cell, height);
                    int c = NodeAt(i + 1, j + 1, cell, height);
                    int d = NodeAt(i, j + 1, cell, height);

                    // Same alternating diagonal as SeedGrid, so a grown cell is
                    // indistinguishable from a seeded one.
                    if ((((i + j) % 2) + 2) % 2 == 0)
                    {
                        AddTriangleOriented(a, b2, c);
                        AddTriangleOriented(a, c, d);
                    }
                    else
                    {
                        AddTriangleOriented(a, b2, d);
                        AddTriangleOriented(b2, c, d);
                    }

                    _occupied.Add(CellKey(i, j));
                    added++;
                }
            }

            if (added > 0 && preview == null)
            {
                // Wholesale relink rather than stitching each cell by hand: growth is
                // a release-time operation, not a per-frame one, and reusing the
                // codec-tested path is worth far more here than the microseconds.
                RebuildNeighbours();
                ReconcileRimConstraints();
                RefreshBoundaryFlags();
                TopologyVersion++;
            }

            return added;
        }

        /// <summary>
        /// Move the rim constraint to wherever the rim now IS.
        ///
        /// Seeding marks every outer edge constrained, so the builder treats the
        /// floor's edge as a hard shading break. Growth then puts new cells against
        /// that edge — it is interior now — but the flag stayed on the old side only.
        /// The builder splits smoothing at it, so every grown floor carried a visible
        /// crease along the outline of its STARTING slab, and Validate reported
        /// "constrained flag mismatch" on each of those edges. With floors now
        /// starting small and grown by default, that crease would be on all of them.
        ///
        /// A ONE-SIDED flag across a linked edge can only be a stale rim: every
        /// deliberate constraint (the knife's, the codec's) is set on both sides, and
        /// holes do not use constraints at all. So one-sided flags are cleared, and
        /// every edge with no neighbour — the new rim — is constrained, matching the
        /// seeding policy.
        /// </summary>
        private void ReconcileRimConstraints()
        {
            int cap = _tFlags.Count;
            for (int t = 0; t < cap; t++)
            {
                if (!IsPresent(t)) continue;

                for (int e = 0; e < 3; e++)
                {
                    int n = _tn[3 * t + e];
                    if (n < 0)
                    {
                        if (!IsConstrained(t, e)) SetConstrained(t, e, true);
                        continue;
                    }

                    int ne = NeighbourEdgeIndex(n, t);
                    if (ne < 0) continue;

                    if (IsConstrained(t, e) != IsConstrained(n, ne))
                    {
                        SetConstrained(t, e, false);
                        SetConstrained(n, ne, false);
                    }
                }
            }
        }

        // --- The growth lattice ----------------------------------------------------

        // The lattice as found on the floor's vertices: unit axis (_latC, _latS) and
        // the offset (_latDu, _latDv) of its nodes within one cell, measured along
        // those axes. Exactly the identity for a floor that has never been moved.
        // Scratch state, set by FindLatticeFrame on entry to GrowDisc.
        private float _latC = 1f, _latS, _latDu, _latDv;

        /// <summary>
        /// Find the lattice this floor's vertices actually sit on.
        ///
        /// THE LATTICE MOVES WITH THE FLOOR. Seeded and grown cells all lie on one
        /// square lattice, and the two-handed move (FloorPlaceTool.ApplyRigid) turns
        /// and shifts every vertex rigidly — so after a move the cells still form a
        /// perfect lattice, just not the one anchored at the origin. Growth used to
        /// assume the origin's: TryLatticeNode then matched no vertex at all,
        /// growth (which then needed a shared corner) refused every cell, and the grip silently
        /// stopped growing once the floor had been nudged by as little as 13 cm or
        /// turned by any angle. Inside the 5% snap tolerance it was worse — a floor
        /// moved 2 cm still grew, but its new cells were bent onto the old lattice.
        ///
        /// READ FROM THE MESH, NOT STORED. The triangles are the one record that
        /// cannot fall out of step with themselves: no field to keep updated through
        /// every move and its undo, nothing new in the save format, and a floor that
        /// was moved before this existed is read correctly too.
        ///
        /// Any present triangle will do — each is half a lattice cell, two legs one
        /// cell long on the lattice axes plus a diagonal — so the first one that
        /// checks out is used, which is almost always triangle 0. If none does (a
        /// legacy mesh cut up by the old knife), the origin lattice is kept, which
        /// is exactly the old behaviour.
        /// </summary>
        private void FindLatticeFrame(float cell)
        {
            float legTol = cell * 0.01f;

            for (int t = 0; t < _tFlags.Count; t++)
            {
                if (!IsPresent(t)) continue;

                for (int e = 0; e < 3; e++)
                {
                    EdgeVerts(t, e, out int a, out int b);
                    float dx = _vx[b] - _vx[a], dz = _vz[b] - _vz[a];
                    float len = Mathf.Sqrt(dx * dx + dz * dz);
                    if (Mathf.Abs(len - cell) > legTol) continue;

                    // A leg runs along one of four lattice directions 90 degrees
                    // apart. Take the one nearest +X, so an unmoved floor comes out
                    // as the identity rather than a quarter turn of it — same cell
                    // indices, same diagonal parity, bit-identical growth.
                    float ux = dx / len, uz = dz / len;
                    for (int k = 0; k < 3 && ux < Mathf.Abs(uz); k++)
                    {
                        float x = ux;
                        ux = uz;
                        uz = -x;
                    }
                    if (Mathf.Abs(uz) < 1e-6f) { ux = 1f; uz = 0f; }

                    _latC = ux;
                    _latS = uz;
                    _latDu = 0f;
                    _latDv = 0f;

                    // Offset: where this corner falls within a cell, along each axis.
                    ToLattice(_vx[a], _vz[a], out float pu, out float pv);
                    _latDu = pu - Mathf.RoundToInt(pu / cell) * cell;
                    _latDv = pv - Mathf.RoundToInt(pv / cell) * cell;
                    if (Mathf.Abs(_latDu) < cell * 1e-4f) _latDu = 0f;
                    if (Mathf.Abs(_latDv) < cell * 1e-4f) _latDv = 0f;

                    // A cell-long edge alone could be a coincidence on a cut-up
                    // legacy mesh. A real half-cell has all three corners on nodes.
                    if (CornersOnLattice(t, cell)) return;
                }
            }

            _latC = 1f; _latS = 0f; _latDu = 0f; _latDv = 0f;
        }

        private bool CornersOnLattice(int t, float cell)
        {
            for (int k = 0; k < 3; k++)
            {
                int v = _tv[3 * t + k];
                ToLattice(_vx[v], _vz[v], out float u, out float w);
                if (!TryLatticeNode(u, w, cell, out _)) return false;
            }
            return true;
        }

        /// <summary>Level-space XZ to lattice coordinates; see FindLatticeFrame.</summary>
        private void ToLattice(float x, float z, out float u, out float v)
        {
            u = x * _latC + z * _latS - _latDu;
            v = -x * _latS + z * _latC - _latDv;
        }

        /// <summary>Lattice coordinates back to level-space XZ.</summary>
        private void FromLattice(float u, float v, out float x, out float z)
        {
            u += _latDu;
            v += _latDv;
            x = u * _latC - v * _latS;
            z = u * _latS + v * _latC;
        }

        /// <summary>
        /// True when every cell the disc overlaps has a present triangle over its
        /// centre — i.e. growth has nothing to add here. Disc and cells are in
        /// lattice coordinates; each centre is mapped back to level space to locate.
        ///
        /// Conservative in the safe direction only: a point the walk cannot place
        /// reports Outside and just means "take the full path", never "skip".
        /// Hole triangles count as covered, matching the occupancy rule below: a hole
        /// is restored by clearing its flag, not by stacking new cells on it.
        /// </summary>
        private bool AllCellsUnderDiscCovered(float cx, float cz, float r2,
                                              int i0, int i1, int j0, int j1, float cell)
        {
            int seed = -1;
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    if (!DiscOverlapsCell(cx, cz, r2, i, j, cell)) continue;

                    FromLattice((i + 0.5f) * cell, (j + 0.5f) * cell, out float px, out float pz);
                    int t = PointLocation.Locate(this, px, pz, seed);
                    if (t == PointLocation.Outside || !IsPresent(t)) return false;
                    seed = t;
                }
            }
            return true;
        }

        private readonly Dictionary<long, int> _latticeIndex = new(4096);
        private readonly HashSet<long> _occupied = new();

        /// <summary>
        /// Does the disc at (cx,cz) with squared radius <paramref name="r2"/> overlap
        /// cell (i,j)?
        ///
        /// Standard circle-vs-AABB: clamp the centre into the cell and measure to
        /// that closest point. A centre inside the cell clamps to itself and gives
        /// distance 0, so a disc entirely within one cell still counts.
        /// </summary>
        private static bool DiscOverlapsCell(float cx, float cz, float r2,
                                             int i, int j, float cell)
        {
            float minX = i * cell, minZ = j * cell;
            float maxX = minX + cell, maxZ = minZ + cell;

            float nx = cx < minX ? minX : (cx > maxX ? maxX : cx);
            float nz = cz < minZ ? minZ : (cz > maxZ ? maxZ : cz);

            float dx = cx - nx, dz = cz - nz;
            return dx * dx + dz * dz <= r2;
        }

        private static long CellKey(int i, int j) =>
            ((long)i << 32) ^ (uint)j;

        /// <summary>
        /// The position lattice node (i,j) would have after growth — a live vertex's,
        /// or <paramref name="height"/> for a new or dead one — for the dry run.
        /// A new node is entered into the index as -1 — known to the rest of the
        /// sweep, never dereferenced, because the real pass clears the index before
        /// it starts.
        /// </summary>
        private void PreviewCorner(int i, int j, float cell, float height, List<Vector3> into)
        {
            long key = CellKey(i, j);
            if (_latticeIndex.TryGetValue(key, out int v) && v >= 0)
            {
                into.Add(new Vector3(_vx[v], _liveVert[v] ? _vy[v] : height, _vz[v]));
                return;
            }

            FromLattice(i * cell, j * cell, out float x, out float z);
            into.Add(new Vector3(x, height, z));
            _latticeIndex[key] = -1;
        }

        /// <summary>
        /// Existing vertex at lattice node (i,j), or a new one at
        /// <paramref name="height"/>.
        ///
        /// A DEAD VERTEX IS MOVED TO <paramref name="height"/> as it is reused. It is
        /// left over from floor that was cut away or undone, and it still has the
        /// height that floor had — floor grown back over it came out at that old
        /// height, not where the player was pointing (after a room had been lowered,
        /// a whole metre-wide band of it). A live vertex is never moved: it carries
        /// floor the player can see.
        /// </summary>
        private int NodeAt(int i, int j, float cell, float height)
        {
            long key = CellKey(i, j);
            if (_latticeIndex.TryGetValue(key, out int v))
            {
                if (!_liveVert[v] && _settled.Add(v)) _vy[v] = height;
                return v;
            }

            FromLattice(i * cell, j * cell, out float x, out float z);
            v = AddVertex(x, height, z);
            _latticeIndex[key] = v;
            MarkLive(v);
            return v;
        }

        // Per-vertex "carries a live triangle", filled by MarkLiveVertices. Vertices
        // added during a grow are marked as they are made, so a later cell of the
        // same sweep sees them as the floor they now are.
        private readonly List<bool> _liveVert = new(256);

        // Dead vertices already moved by this grow. A vertex shared by several new
        // cells is set once; the set is the guard, the height is the same anyway.
        private readonly HashSet<int> _settled = new();

        private void MarkLiveVertices() => FillLiveVertices(_liveVert);

        private void MarkLive(int v)
        {
            while (_liveVert.Count <= v) _liveVert.Add(false);
            _liveVert[v] = true;
        }

        /// <summary>
        /// Fill <paramref name="into"/> with one flag per vertex: true when it belongs
        /// to at least one live (present, not cut away) triangle. Everything else is
        /// dead geometry still sitting at an old height. One pass over the triangles.
        /// </summary>
        public void FillLiveVertices(List<bool> into)
        {
            into.Clear();
            for (int v = 0; v < _vx.Count; v++) into.Add(false);

            for (int t = 0; t < _tFlags.Count; t++)
            {
                if (!IsLive(t)) continue;
                int b = 3 * t;
                into[_tv[b]] = true;
                into[_tv[b + 1]] = true;
                into[_tv[b + 2]] = true;
            }
        }

        /// <summary>Snap a position to a lattice node, or fail if it does not sit on
        /// one. The tolerance is a fraction of the cell, not an absolute epsilon, so
        /// it scales with the grid.</summary>
        private static bool TryLatticeNode(float x, float z, float cell, out long key)
        {
            float fi = x / cell, fj = z / cell;
            int i = Mathf.RoundToInt(fi), j = Mathf.RoundToInt(fj);

            const float Tol = 0.05f;   // 5% of a cell
            if (Mathf.Abs(fi - i) > Tol || Mathf.Abs(fj - j) > Tol)
            {
                key = 0;
                return false;
            }

            key = CellKey(i, j);
            return true;
        }

        /// <summary>
        /// Recompute the Boundary flag from the current topology.
        ///
        /// Growth turns former boundary vertices into interior ones. Leaving the
        /// stale flags would not corrupt the mesh, but Boundary is what marks a
        /// vertex as the rim, and the wireframe overlay and any future edge logic
        /// read it.
        /// </summary>
        public void RefreshBoundaryFlags()
        {
            for (int v = 0; v < _vFlags.Count; v++)
                _vFlags[v] = (byte)(_vFlags[v] & ~(byte)FloorVertexFlags.Boundary);

            for (int t = 0; t < _tFlags.Count; t++)
            {
                if (!IsPresent(t)) continue;
                for (int e = 0; e < 3; e++)
                {
                    if (_tn[3 * t + e] >= 0) continue;
                    EdgeVerts(t, e, out int va, out int vb);
                    AddVFlag(va, FloorVertexFlags.Boundary);
                    AddVFlag(vb, FloorVertexFlags.Boundary);
                }
            }
        }

        /// <summary>Order-independent key for the undirected edge (a,b).</summary>
        public static long EdgeKey(int a, int b)
        {
            int lo = a < b ? a : b;
            int hi = a < b ? b : a;
            return ((long)lo << 32) | (uint)hi;
        }

        /// <summary>
        /// Recover the vertex pair from an <see cref="EdgeKey"/>. Kept next to the
        /// packer so the two cannot drift apart.
        ///
        /// Because the low half is packed through (uint) it must be read back the
        /// same way — a plain (int) cast of the shifted value sign-extends and gives
        /// a negative vertex id for any index with the high bit set.
        /// </summary>
        public static void UnpackEdgeKey(long key, out int a, out int b)
        {
            a = (int)(key >> 32);
            b = (int)(uint)(key & 0xFFFFFFFFL);
        }

        // --- Validation ----------------------------------------------------------

#if UNITY_EDITOR
        /// <summary>
        /// Structural invariants, checked after every mutation in the Editor. This
        /// is the highest-value scaffolding in the feature: it catches a broken
        /// insertion WHERE IT HAPPENS instead of three edits later, when the only
        /// evidence is a hole in the floor.
        ///
        /// Editor-only by design — it is O(triangles) and has no business running
        /// inside a brush stroke on-device.
        /// </summary>
        public bool Validate(string context, bool logErrors = true)
        {
            bool ok = true;

            for (int t = 0; t < _tFlags.Count; t++)
            {
                if (!IsPresent(t)) continue;
                int b = 3 * t;
                int v0 = _tv[b], v1 = _tv[b + 1], v2 = _tv[b + 2];

                // 1. No repeated vertex.
                if (v0 == v1 || v1 == v2 || v0 == v2)
                {
                    if (logErrors) Debug.LogError($"[Floor:{context}] tri {t} has a repeated vertex ({v0},{v1},{v2})");
                    ok = false;
                    continue;
                }

                if (v0 < 0 || v0 >= _vx.Count || v1 < 0 || v1 >= _vx.Count || v2 < 0 || v2 >= _vx.Count)
                {
                    if (logErrors) Debug.LogError($"[Floor:{context}] tri {t} references a vertex out of range");
                    ok = false;
                    continue;
                }

                // 2. Positive (CCW) orientation.
                int o = GeoPredicates.Orient2D(_vx[v0], _vz[v0], _vx[v1], _vz[v1], _vx[v2], _vz[v2]);
                if (o <= 0)
                {
                    if (logErrors)
                        Debug.LogError($"[Floor:{context}] tri {t} is {(o == 0 ? "degenerate" : "clockwise")} " +
                                       $"({v0},{v1},{v2})");
                    ok = false;
                }

                for (int e = 0; e < 3; e++)
                {
                    int n = _tn[b + e];
                    if (n < 0) continue;

                    // 3. Neighbours point back.
                    if (!IsPresent(n))
                    {
                        if (logErrors) Debug.LogError($"[Floor:{context}] tri {t} edge {e} -> deleted tri {n}");
                        ok = false;
                        continue;
                    }

                    int ne = NeighbourEdgeIndex(n, t);
                    if (ne < 0)
                    {
                        if (logErrors) Debug.LogError($"[Floor:{context}] tri {t} edge {e} -> {n}, which does not point back");
                        ok = false;
                        continue;
                    }

                    // The shared edge must name the same two vertices from both sides.
                    EdgeVerts(t, e, out int va, out int vb);
                    EdgeVerts(n, ne, out int wa, out int wb);
                    if (!((va == wa && vb == wb) || (va == wb && vb == wa)))
                    {
                        if (logErrors)
                            Debug.LogError($"[Floor:{context}] tri {t} edge {e} ({va},{vb}) disagrees with " +
                                           $"tri {n} edge {ne} ({wa},{wb})");
                        ok = false;
                    }

                    // 4. Constrained flags agree across the shared edge.
                    if (IsConstrained(t, e) != IsConstrained(n, ne))
                    {
                        if (logErrors)
                            Debug.LogError($"[Floor:{context}] constrained flag mismatch on edge between " +
                                           $"tri {t}({e}) and tri {n}({ne})");
                        ok = false;
                    }
                }
            }

            return ok;
        }
#else
        /// <summary>No-op outside the Editor.</summary>
        public bool Validate(string context, bool logErrors = true) => true;
#endif
    }
}
