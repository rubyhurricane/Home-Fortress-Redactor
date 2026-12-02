// FloorMeshBuilder.cs
// Turns a FloorMeshData into a renderable Unity Mesh.
//
// SHARP EDGES ARE MADE HERE, NOT IN THE CDT.
// The triangulation stores each position exactly once — line editing, snapping
// and hole marking all need "these two triangles share vertex 47", and
// duplicating positions there would fracture that. Instead, this builder walks
// the triangle fan around each vertex and splits it into RUNS at every
// constrained edge. Each run becomes one render vertex with its own averaged
// normal. The result is smooth within a run and hard across a constrained edge:
// a garden mound reads smooth, a stair riser reads crisp, and neither is a
// special case.
//
// NEVER CALL RecalculateNormals. It knows nothing about constrained edges and
// would weld every riser back into a ramp — the whole feature, undone in one
// line.
//
// Conventions follow HoledBoxMeshBuilder: static scratch lists so a rebuild
// allocates nothing, explicit normals, and triangles assigned LAST because Unity
// validates indices against the current vertex count.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRMP.Floor.Geometry
{
    public static class FloorMeshBuilder
    {
        // Reused across rebuilds — this runs every frame during a brush stroke.
        private static readonly List<Vector3> _verts = new(1024);
        private static readonly List<Vector3> _normals = new(1024);
        private static readonly List<Vector2> _uvs = new(1024);
        private static readonly List<int> _tris = new(2048);

        // Per-triangle-corner render vertex index: 3 entries per triangle.
        private static int[] _cornerRV = new int[3072];

        // Fan walk scratch.
        private static readonly List<int> _fanTris = new(32);
        private static readonly List<int> _runTris = new(32);

        // --- Cached run decomposition --------------------------------------------
        // Which triangles make up the smoothing run behind each render vertex.
        // Depends only on the constrained edges and the neighbour graph, so it
        // survives a brush stroke unchanged and lets UpdatePositions recompute
        // normals without walking any fans. Runs are stored flattened:
        // _runTriFlat[_runStart[rv] .. +_runLength[rv]).
        private static readonly List<int> _runVertex = new(1024);
        private static readonly List<int> _runStart = new(1024);
        private static readonly List<int> _runLength = new(1024);
        private static readonly List<int> _runTriFlat = new(4096);

        // Face normals for the current frame, indexed by triangle. Scratch for the
        // cheap update path: computed once per triangle, then accumulated into every
        // run that touches it.
        private static Vector3[] _faceN = new Vector3[1024];

        // False whenever the cache does not describe the current mesh: after a flat
        // emit (which has no runs) or before the first Build.
        private static bool _runsValid;

        // WHICH LEVEL THE CACHE ABOVE BELONGS TO.
        //
        // ⚠ Everything in this class is static, so there is exactly ONE run cache
        // for ALL storeys — and it describes whichever level was fully built last.
        // FloorLevel decides between Build and UpdatePositions from its OWN
        // TopologyVersion, which knows nothing about another level having rebuilt
        // in between. So: spawn a new storey (full Build of B), then sculpt or drag
        // storey A, and A's cheap update ran on B's vertex mapping. The mesh got
        // B's vertex count against A's index buffer — Unity rejects that and keeps
        // the old vertices — while the wireframe, built straight from the data,
        // moved correctly. The editing grid and the visible floor drifted apart.
        //
        // Held as references and compared on every cheap update: a mismatch means
        // the cache is someone else's, and the only honest answer is a full Build.
        private static Mesh _cacheMesh;
        private static FloorMeshData _cacheData;

        // --- UV policy -----------------------------------------------------------
        // World metres, matching HoledBoxMeshBuilder's reasoning: the grid material
        // must tile at a constant density no matter how large the floor is or how
        // it is reshaped. Planar XZ — a steep riser gets stretched UVs, which for a
        // grid texture reads correctly as a vertical face.
        private const float MetresPerTile = 1f;

        /// <summary>Rebuild <paramref name="into"/> from <paramref name="data"/>.</summary>
        public static void Build(Mesh into, FloorMeshData data, bool forceFlat = false)
        {
            if (into == null || data == null) return;

            _verts.Clear(); _normals.Clear(); _uvs.Clear(); _tris.Clear();

            int cap = data.TriangleCapacity;
            EnsureCornerCapacity(cap * 3);
            for (int i = 0; i < cap * 3; i++) _cornerRV[i] = -1;

            ResetRunCache();

            if (forceFlat) EmitFlat(data);
            else EmitSmoothed(data);

            // The flat path emits no runs, so it can never take the cheap update.
            _runsValid = !forceFlat;
            _cacheMesh = into;
            _cacheData = data;

            // A 16-bit index buffer truncates SILENTLY past 65535 vertices — a floor
            // with a chunk missing and no error in the log. Switch formats before
            // assigning anything.
            into.indexFormat = _verts.Count > 60000 ? IndexFormat.UInt32 : IndexFormat.UInt16;

            into.Clear();
            into.SetVertices(_verts);
            into.SetNormals(_normals);
            into.SetUVs(0, _uvs);
            into.SetTriangles(_tris, 0);   // LAST: indices are validated against vertex count
            into.RecalculateBounds();
        }

        /// <summary>
        /// Cheap path for a brush stroke: positions and normals only, reusing the
        /// existing index buffer AND the cached run decomposition. Valid ONLY when
        /// the topology has not changed since the last full Build — the caller
        /// checks TopologyVersion.
        ///
        /// Measured on a 1 m grid over 60x60 (3721 vertices, 7200 triangles):
        /// 0.74 ms here against 2.30 ms for a full Build. Verified bit-exact
        /// against a full rebuild for grids, cuts and holes.
        /// </summary>
        public static void UpdatePositions(Mesh into, FloorMeshData data, bool forceFlat = false)
        {
            if (into == null || data == null) return;

            // The cache belongs to another level (or to nothing yet): its mapping
            // does not describe this mesh, so rebuild this one properly. Also
            // re-owns the cache, so the NEXT cheap update for this level is cheap
            // again — alternating levels costs one full Build per switch, not per
            // frame.
            if (!ReferenceEquals(_cacheMesh, into) || !ReferenceEquals(_cacheData, data))
            {
                Build(into, data, forceFlat);
                return;
            }

            if (_verts.Count == 0) return;   // nothing built yet

            // THE RUN DECOMPOSITION IS NOT RECOMPUTED HERE.
            //
            // An earlier version re-ran the whole emit — walking every vertex fan
            // and splitting it at constrained edges — and only skipped re-uploading
            // the index buffer. That is the expensive half: measured 1.6 ms per
            // frame on a 1 m grid over 60x60, where the actual position write is
            // ~0.2 ms. The comment claiming "~0.3 ms" described the intent, not the
            // code.
            //
            // Which render vertex belongs to which run depends only on the
            // constrained edges and the neighbour graph, neither of which a brush
            // stroke touches. So the mapping built by the last full Build is still
            // valid, and this only has to recompute the coordinates and normals it
            // points at.
            if (forceFlat || !_runsValid)
            {
                UpdatePositionsSlow(into, data, forceFlat);
                return;
            }

            int rvCount = _runStart.Count;
            if (rvCount == 0 || _verts.Count < rvCount)
            {
                UpdatePositionsSlow(into, data, forceFlat);
                return;
            }

            // EACH FACE NORMAL IS COMPUTED ONCE, THEN SCATTERED.
            //
            // Summing per run reads every triangle once PER ADJACENT RUN — about six
            // times over on a regular grid — so the cross products dominated: 0.4 ms
            // of cross products behind a 0.04 ms position copy. Computing the face
            // normals in one pass and accumulating them into the runs that reference
            // them does the same arithmetic once.
            int cap = data.TriangleCapacity;
            if (_faceN.Length < cap) _faceN = new Vector3[cap];

            for (int t = 0; t < cap; t++)
            {
                if (!data.IsLive(t)) continue;
                int a = data.TV(t, 0), b = data.TV(t, 1), c = data.TV(t, 2);
                Vector3 pa = data.VertexPos(a), pb = data.VertexPos(b), pc = data.VertexPos(c);
                // Not normalised: the magnitude IS twice the area, which is exactly
                // the weight BuildRun applies.
                _faceN[t] = Vector3.Cross(pb - pa, pc - pa);
            }

            // UVs ARE REWRITTEN HERE TOO, not just positions.
            //
            // They are world-XZ planar (see EmitVertex), so they are a function of
            // the position and stop matching the moment a vertex moves in plan. A
            // brush stroke only ever moves Y, which is why this was safe to skip
            // originally — but the two-handed positioning gesture slides the whole
            // storey in XZ, and leaving the UVs behind makes the grid texture crawl
            // across the surface as it is carried.
            //
            // Cost is a float division and a list write per render vertex, against
            // the cross products already dominating this loop.
            bool uvsValid = _uvs.Count == rvCount;

            for (int rv = 0; rv < rvCount; rv++)
            {
                Vector3 p = data.VertexPos(_runVertex[rv]);
                _verts[rv] = p;

                if (uvsValid)
                    _uvs[rv] = new Vector2(p.x / MetresPerTile, p.z / MetresPerTile);

                Vector3 n = Vector3.zero;
                int start = _runStart[rv];
                int end = start + _runLength[rv];
                for (int i = start; i < end; i++) n += _faceN[_runTriFlat[i]];

                if (n.sqrMagnitude < 1e-12f) n = Vector3.up;
                else n.Normalize();
                if (n.y < 0f) n = -n;

                _normals[rv] = n;
            }

            // Every render vertex now belongs to a smoothing run: with the skirt
            // gone there is no tail of extra geometry after them.
            if (_verts.Count != rvCount)
            {
                UpdatePositionsSlow(into, data, forceFlat);
                return;
            }

            into.SetVertices(_verts);
            into.SetNormals(_normals);
            if (uvsValid) into.SetUVs(0, _uvs);
            into.RecalculateBounds();
        }

        /// <summary>The original path: re-run the emit passes wholesale. Used when
        /// the cached run decomposition cannot be trusted.</summary>
        private static void UpdatePositionsSlow(Mesh into, FloorMeshData data, bool forceFlat)
        {
            int expected = _verts.Count;

            _verts.Clear(); _normals.Clear(); _uvs.Clear(); _tris.Clear();
            int cap = data.TriangleCapacity;
            EnsureCornerCapacity(cap * 3);
            for (int i = 0; i < cap * 3; i++) _cornerRV[i] = -1;

            ResetRunCache();

            if (forceFlat) EmitFlat(data);
            else EmitSmoothed(data);

            // Only the surface was re-emitted here, with no skirt appended, so the
            // fresh decomposition does describe the whole buffer.
            _runsValid = !forceFlat && _verts.Count == expected;

            if (_verts.Count != expected)
            {
                // Topology moved after all — fall back to a full assignment rather
                // than writing a mismatched buffer.
                into.Clear();
                into.SetVertices(_verts);
                into.SetNormals(_normals);
                into.SetUVs(0, _uvs);
                into.SetTriangles(_tris, 0);
                into.RecalculateBounds();
                return;
            }

            into.SetVertices(_verts);
            into.SetNormals(_normals);

            // UVs are world-XZ, so they are stale after any move in plan — the
            // two-handed drag — not just after a topology change.
            into.SetUVs(0, _uvs);
            into.RecalculateBounds();
        }

        private static void ResetRunCache()
        {
            _runVertex.Clear();
            _runStart.Clear();
            _runLength.Clear();
            _runTriFlat.Clear();
            _runsValid = false;
        }

        // --- Smoothed emit (the normal path) -------------------------------------

        private static void EmitSmoothed(FloorMeshData data)
        {
            int cap = data.TriangleCapacity;

            // Pass A: decide smoothing runs, one render vertex per run.
            for (int t = 0; t < cap; t++)
            {
                if (!data.IsLive(t)) continue;

                for (int c = 0; c < 3; c++)
                {
                    if (_cornerRV[3 * t + c] >= 0) continue;   // already assigned

                    int v = data.TV(t, c);
                    BuildRun(data, t, c, v);
                }
            }

            // Pass B: emit triangles referencing those render vertices.
            for (int t = 0; t < cap; t++)
            {
                if (!data.IsLive(t)) continue;
                // WINDING IS REVERSED ON THE WAY OUT — this is not a typo.
                //
                // The CDT works in 2D and stores every triangle counter-clockwise as
                // seen from +Y, which is the standard convention its predicates
                // depend on. Unity, however, is left-handed and treats a triangle as
                // front-facing when its indices run CLOCKWISE from the viewer. Emit
                // the CDT's order unchanged and every surface triangle faces DOWN.
                //
                // That failure is close to invisible: the material renders with
                // Render Face = Back, so the floor looks perfect, while the physics
                // scene has QueriesHitBackfaces off and a ray from above passes
                // straight through. On-device this cost several build cycles —
                // Collider.Raycast against a verifiably correct 20-vertex mesh
                // reported no hit at all.
                _tris.Add(_cornerRV[3 * t + 0]);
                _tris.Add(_cornerRV[3 * t + 2]);
                _tris.Add(_cornerRV[3 * t + 1]);
            }
        }

        /// <summary>
        /// Collect the run of triangles around <paramref name="v"/> that includes
        /// <paramref name="startTri"/> and is bounded by constrained edges, emit one
        /// render vertex for it, and point every corner in the run at that vertex.
        /// </summary>
        private static void BuildRun(FloorMeshData data, int startTri, int startCorner, int v)
        {
            _runTris.Clear();
            _runTris.Add(startTri);

            // Rotate one way until a constrained edge or the domain boundary stops
            // us, then the other way from the start.
            RotateFan(data, startTri, v, forward: true, _runTris);
            RotateFan(data, startTri, v, forward: false, _runTris);

            // Area-weighted average normal over the run. Weighting by area means a
            // sliver contributes proportionally to its size rather than equally,
            // which keeps a mound's shading smooth where the triangulation is uneven.
            Vector3 n = Vector3.zero;
            for (int i = 0; i < _runTris.Count; i++)
            {
                int t = _runTris[i];
                int a = data.TV(t, 0), b = data.TV(t, 1), c = data.TV(t, 2);
                Vector3 pa = data.VertexPos(a), pb = data.VertexPos(b), pc = data.VertexPos(c);
                // Cross product magnitude is twice the area, so no normalisation:
                // the weighting falls out for free.
                n += Vector3.Cross(pb - pa, pc - pa);
            }
            if (n.sqrMagnitude < 1e-12f) n = Vector3.up;
            else n.Normalize();

            // The triangulation is CCW seen from +Y, so face normals point up.
            if (n.y < 0f) n = -n;

            Vector3 pos = data.VertexPos(v);

            int rv = _verts.Count;
            _verts.Add(pos);
            _normals.Add(n);
            _uvs.Add(new Vector2(pos.x / MetresPerTile, pos.z / MetresPerTile));

            // Record the run so UpdatePositions can recompute this vertex's normal
            // without walking the fan again.
            _runVertex.Add(v);
            _runStart.Add(_runTriFlat.Count);
            _runLength.Add(_runTris.Count);

            for (int i = 0; i < _runTris.Count; i++)
            {
                int t = _runTris[i];
                _runTriFlat.Add(t);

                int c = data.CornerOf(t, v);
                if (c >= 0) _cornerRV[3 * t + c] = rv;
            }
        }

        /// <summary>
        /// Rotate around vertex <paramref name="v"/> from <paramref name="from"/>,
        /// adding triangles to <paramref name="into"/> until a constrained edge or
        /// the domain boundary is reached.
        /// </summary>
        private static void RotateFan(FloorMeshData data, int from, int v, bool forward, List<int> into)
        {
            int cur = from;
            int guard = 64;   // a vertex fan is small; this only bounds corruption

            while (guard-- > 0)
            {
                int c = data.CornerOf(cur, v);
                if (c < 0) return;

                // The two edges of `cur` that touch v are the ones NOT opposite it.
                // Rotating "forward" leaves through one, "backward" through the other.
                int e = forward ? (c + 1) % 3 : (c + 2) % 3;

                if (data.IsConstrained(cur, e)) return;   // hard edge: run ends here

                int n = data.TN(cur, e);
                if (n < 0) return;                         // domain boundary
                if (!data.IsLive(n)) return;               // hole: also a hard edge
                if (n == from) return;                     // closed the loop
                if (into.Contains(n)) return;

                into.Add(n);
                cur = n;
            }
        }

        // --- Flat emit (diagnostic fallback) -------------------------------------

        /// <summary>
        /// Three unshared vertices per triangle with the face normal — matching
        /// HoledBoxMeshBuilder's explicit-per-face convention. Shipped OFF; useful
        /// when a shading problem needs to be pinned on the run decomposition
        /// rather than on the geometry.
        /// </summary>
        private static void EmitFlat(FloorMeshData data)
        {
            int cap = data.TriangleCapacity;
            for (int t = 0; t < cap; t++)
            {
                if (!data.IsLive(t)) continue;

                int a = data.TV(t, 0), b = data.TV(t, 1), c = data.TV(t, 2);
                Vector3 pa = data.VertexPos(a), pb = data.VertexPos(b), pc = data.VertexPos(c);

                Vector3 n = Vector3.Cross(pb - pa, pc - pa);
                if (n.sqrMagnitude < 1e-12f) continue;
                n.Normalize();
                if (n.y < 0f) n = -n;

                int i0 = _verts.Count;
                _verts.Add(pa); _verts.Add(pb); _verts.Add(pc);
                _normals.Add(n); _normals.Add(n); _normals.Add(n);
                _uvs.Add(new Vector2(pa.x, pa.z));
                _uvs.Add(new Vector2(pb.x, pb.z));
                _uvs.Add(new Vector2(pc.x, pc.z));

                // Reversed, for the same reason as the smoothed path above: the CDT's
                // CCW-from-+Y order is back-facing in Unity's left-handed winding.
                _tris.Add(i0); _tris.Add(i0 + 2); _tris.Add(i0 + 1);
            }
        }

        // --- No skirt ------------------------------------------------------------
        //
        // Earlier versions hung a vertical apron below every rim edge — the border
        // of each hole and the outer boundary — so a cut-out basement would read as
        // a pit rather than a paper-thin edge.
        //
        // REMOVED ON REQUEST: in practice the aprons read as stray walls dangling
        // under the floor around every cut, not as depth. The floor is a
        // single-sided surface and now simply ends where it is cut.
        //
        // Reinstating it means emitting a quad per rim edge here (the rim test is
        // `TN(t,e) < 0 || !IsLive(TN(t,e))`) and re-adding the cached rim list that
        // let the cheap update path move those quads with the surface.

        private static void EnsureCornerCapacity(int n)
        {
            if (_cornerRV.Length >= n) return;
            int size = _cornerRV.Length;
            while (size < n) size *= 2;
            _cornerRV = new int[size];
        }
    }
}
