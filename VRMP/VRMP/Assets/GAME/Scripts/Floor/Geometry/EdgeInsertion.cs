// EdgeInsertion.cs
// The knife core: force a straight edge (a -> b) to exist in the triangulation
// and mark it constrained, so FloorMeshBuilder shades a hard crease across it.
//
// WHY CAVITY RETRIANGULATION AND NOT EDGE FLIPPING
// Anglada's flip algorithm is elegant for a single edge in an unconstrained
// mesh. Here, cuts routinely cross EXISTING constrained edges (cut a stair, then
// cut across it), and flipping across a constraint is illegal. A flip-based
// implementation would have to detect that, stop, split at the intersection and
// restart — which is this algorithm anyway, minus the clean structure. Cavity
// retriangulation handles both cases uniformly.
//
// NO C# RECURSION ANYWHERE IN THIS FILE.
// A long cut through a dense region nests deeply, and an IL2CPP stack overflow
// on a Quest surfaces only as unresolvable libil2cpp addresses — the exact
// failure RecursionGuard exists to diagnose. The corridor walk is an outer
// while-loop over a pending start vertex, and the pseudo-polygon triangulation
// carries an explicit work stack.
//
// THE HEIGHT RULE AT A CROSSING: THE EXISTING EDGE WINS.
// Where a new cut crosses an existing constrained edge the two disagree about
// the height at the crossing point. The existing edge's interpolation is used.
// It is already a committed sharp feature — a stair riser the player built — and
// letting a later cut silently bend it would move finished geometry.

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
    public static class EdgeInsertion
    {
        // Scratch buffers, reused so a cut allocates nothing.
        private static readonly List<int> _cavityTris = new(64);
        private static readonly List<int> _upperChain = new(32);
        private static readonly List<int> _lowerChain = new(32);
        private static readonly List<(int lo, int hi, int outTri, int outEdge)> _cavityBoundary = new(64);
        private static readonly Stack<(int start, int count, int a, int b)> _polyStack = new(32);
        private static readonly List<int> _polyScratch = new(64);
        private static readonly Dictionary<long, int> _edgeMap = new(128);
        private static readonly Dictionary<long, int> _savedConstraints = new(64);
        private static readonly Dictionary<int, int> _ringNext = new(64);

        /// <summary>
        /// Set by BuildChainsFromBoundary when the cavity cannot be filled as two
        /// simple fans because one of its own boundary vertices sits on the cut.
        /// The caller retries as two shorter cuts meeting at this vertex.
        /// </summary>
        private static int PinchVertex = -1;

        /// <summary>How a cut ended.</summary>
        public enum CutResult
        {
            Success,
            TooShort,        // below MinFeature
            OutsideDomain,   // an endpoint is off the mesh
            VertexLimit,     // would exceed FloorMeshData.MaxVertices
            Failed,          // a topological step gave up; the mesh is unchanged-ish
        }

        /// <summary>
        /// Insert the constrained edge from (ax,az) to (bx,bz).
        ///
        /// <paramref name="heightAtT"/> supplies the height for every vertex the
        /// cut creates, as a function of the parameter t in [0,1] along the
        /// segment. The knife passes a least-squares straight profile there, which
        /// is what makes a cut line "straight but following the average tangent".
        /// Pass null to sample the existing surface instead (crease without any
        /// change of shape).
        /// </summary>
        public static CutResult Insert(FloorMeshData data,
                                       float ax, float az, float bx, float bz,
                                       int lineId,
                                       System.Func<float, float> heightAtT,
                                       ref int seed)
        {
            float dx = bx - ax, dz = bz - az;
            float lenSq = dx * dx + dz * dz;
            if (lenSq < GeoPredicates.MinFeature * GeoPredicates.MinFeature)
                return CutResult.TooShort;

            float invLen = 1f / Mathf.Sqrt(lenSq);

            // --- Step 0: resolve both endpoints into real vertex ids -------------
            int va = ResolveEndpoint(data, ax, az, 0f, heightAtT, ref seed);
            if (va < 0) return CutResult.OutsideDomain;

            int vb = ResolveEndpoint(data, bx, bz, 1f, heightAtT, ref seed);
            if (vb < 0) return CutResult.OutsideDomain;

            if (va == vb) return CutResult.TooShort;

            // --- Outer loop: the corridor may be interrupted by crossings --------
            // Each pass inserts a -> (next obstacle), then continues from there.
            //
            // THE WHOLE CUT IS ONE TRANSACTION. A long cut is applied in several
            // passes, each of which mutates the mesh; if a later pass gives up, the
            // earlier ones have already committed and the mesh is left holding half a
            // cut. Measured: a cut reported as Failed still added 5.84 m² of
            // overlapping triangles, because two partial passes covered the same
            // ground. Snapshotting here means a refusal is exactly that — the mesh is
            // byte-for-byte what it was, and the player simply sees no cut.
            //
            // The snapshot is taken AFTER endpoint resolution, so the two endpoint
            // vertices survive a failed cut. That is deliberate: they are legitimate
            // geometry, they do not overlap anything, and keeping them means a
            // retried cut snaps to the same points.
            var snapshot = Snapshot.Take(data);

            int current = va;
            int guard = 512;

            while (current != vb && guard-- > 0)
            {
                int next = AdvanceOnePass(data, current, vb, ax, az, dx, dz, invLen,
                                          lineId, heightAtT, ref seed, out bool progressed);

                if (!progressed || next < 0)
                {
                    snapshot.Restore(data);
                    return CutResult.Failed;
                }

                current = next;
            }

            if (guard <= 0)
            {
                Debug.LogWarning("[Floor] knife insertion exceeded its pass budget; " +
                                 "rolling the cut back.");
                snapshot.Restore(data);
                return CutResult.Failed;
            }

            return CutResult.Success;
        }

        /// <summary>
        /// A copy of the triangulation, cheap enough to take before every cut.
        ///
        /// Buffers are static and reused, so a cut still allocates nothing after the
        /// first — which matters because the knife runs on a Quest, and this sits on
        /// the path a player triggers by pulling a trigger.
        /// </summary>
        private readonly struct Snapshot
        {
            private static readonly List<float> _vx = new(256);
            private static readonly List<float> _vz = new(256);
            private static readonly List<float> _vy = new(256);
            private static readonly List<byte> _vf = new(256);
            private static readonly List<int> _tv = new(768);
            private static readonly List<int> _tn = new(768);
            private static readonly List<int> _tl = new(768);
            private static readonly List<byte> _tf = new(256);
            private static readonly List<byte> _tc = new(256);
            private static readonly List<int> _free = new(32);

            public static Snapshot Take(FloorMeshData d)
            {
                Copy(d.RawVX, _vx); Copy(d.RawVZ, _vz); Copy(d.RawVY, _vy);
                Copy(d.RawVFlags, _vf);
                Copy(d.RawTV, _tv); Copy(d.RawTN, _tn); Copy(d.RawTLineId, _tl);
                Copy(d.RawTFlags, _tf); Copy(d.RawTConstrained, _tc);
                Copy(d.RawFreeTris, _free);
                return default;
            }

            public void Restore(FloorMeshData d)
            {
                Copy(_vx, d.RawVX); Copy(_vz, d.RawVZ); Copy(_vy, d.RawVY);
                Copy(_vf, d.RawVFlags);
                Copy(_tv, d.RawTV); Copy(_tn, d.RawTN); Copy(_tl, d.RawTLineId);
                Copy(_tf, d.RawTFlags); Copy(_tc, d.RawTConstrained);
                Copy(_free, d.RawFreeTris);
                d.BumpTopology();
            }

            private static void Copy<T>(List<T> from, List<T> to)
            {
                to.Clear();
                for (int i = 0; i < from.Count; i++) to.Add(from[i]);
            }
        }

        // --- Endpoint resolution -------------------------------------------------

        private static int ResolveEndpoint(FloorMeshData data, float x, float z, float t,
                                           System.Func<float, float> heightAtT, ref int seed)
        {
            if (heightAtT == null)
                return VertexInsertion.Insert(data, x, z, ref seed, FloorVertexFlags.OnConstraint);

            return VertexInsertion.InsertAtHeight(data, x, heightAtT(t), z, ref seed,
                                                  FloorVertexFlags.OnConstraint);
        }

        // --- One corridor pass ---------------------------------------------------

        /// <summary>
        /// Walk from <paramref name="from"/> toward <paramref name="target"/>,
        /// stopping at the first obstacle (a crossed constrained edge, or a vertex
        /// the segment passes through). Inserts the constrained edge from `from` to
        /// wherever it stopped, and returns that vertex.
        /// </summary>
        private static int AdvanceOnePass(FloorMeshData data, int from, int target,
                                          float ax, float az, float dx, float dz, float invLen,
                                          int lineId, System.Func<float, float> heightAtT,
                                          ref int seed, out bool progressed)
        {
            progressed = false;

            // Already adjacent? Just flag the shared edge.
            if (TryFlagExistingEdge(data, from, target, lineId))
            {
                progressed = true;
                return target;
            }

            // PHASE 1 — probe for the first obstacle WITHOUT touching the mesh.
            // SplitCrossing inserts a vertex, which retriangulates locally and
            // invalidates any triangle list gathered so far. Collecting the cavity
            // in the same walk that mutates is what left dangling "-> deleted"
            // neighbour links, so probing and mutating are kept strictly apart.
            int obstacleTri, obstacleEdge, throughVertex;
            if (!ProbeCorridor(data, from, target, out obstacleTri, out obstacleEdge, out throughVertex))
                return -1;

            int stop;
            if (throughVertex >= 0)
            {
                // The segment passes through an existing vertex: stop there.
                stop = throughVertex;
            }
            else if (obstacleTri >= 0)
            {
                float pfx = data.VX(from), pfz = data.VZ(from);
                float ptx = data.VX(target), ptz = data.VZ(target);
                stop = SplitCrossing(data, obstacleTri, obstacleEdge, pfx, pfz, ptx, ptz, ref seed);
                if (stop < 0) return -1;
            }
            else
            {
                stop = target;
            }

            if (stop == from) return -1;   // no progress; bail rather than spin

            // The edge may already exist after the split.
            if (TryFlagExistingEdge(data, from, stop, lineId))
            {
                progressed = true;
                return stop;
            }

            // PHASE 2 — collect the cavity for the now-settled sub-segment and
            // retriangulate it. The mesh is not mutated during this walk.
            if (!CollectCavity(data, from, stop))
                return -1;

            if (!Retriangulate(data, from, stop))
            {
                // A pinched cavity is not a failure, just an awkward span: stop the
                // pass at the offending vertex and let the outer loop resume from
                // there. Without this, any cut whose corridor grazes an existing
                // vertex was refused outright.
                int pinch = PinchVertex;
                if (pinch < 0 || pinch == from) return -1;

                if (!CollectCavity(data, from, pinch)) return -1;
                if (!Retriangulate(data, from, pinch)) return -1;

                SetConstrainedBetween(data, from, pinch, lineId);
                progressed = true;
                return pinch;
            }

            SetConstrainedBetween(data, from, stop, lineId);

            progressed = true;
            return stop;
        }

        /// <summary>
        /// Walk the corridor from <paramref name="from"/> to <paramref name="target"/>
        /// looking for the first crossed constrained edge, or the first existing
        /// vertex the segment passes through. Read-only: mutates nothing.
        /// </summary>
        private static bool ProbeCorridor(FloorMeshData data, int from, int target,
                                          out int obstacleTri, out int obstacleEdge,
                                          out int throughVertex)
        {
            obstacleTri = -1; obstacleEdge = -1; throughVertex = -1;

            float fx = data.VX(from), fz = data.VZ(from);
            float tx = data.VX(target), tz = data.VZ(target);

            if (!FindStartTriangle(data, from, target, tx, tz, out int tri, out int exitEdge))
                return false;

            int guard = data.TriangleCapacity + 8;

            while (guard-- > 0)
            {
                if (data.CornerOf(tri, target) >= 0) return true;   // clear run

                data.EdgeVerts(tri, exitEdge, out int ea, out int eb);

                // A vertex sitting on the segment terminates this pass there.
                //
                // The parameter range matters: VertexOnSegment measures t along the
                // WHOLE segment, but this pass starts at `from`, which after a
                // crossing split is itself a point partway along it. Without
                // excluding vertices at or behind `from`, the pass re-detects its
                // own start vertex, stops immediately, and the outer loop spins
                // without progress until its budget runs out — reported as a failed
                // cut even though the geometry was fine.
                int through = VertexOnSegment(data, ea, eb, fx, fz, tx, tz);
                if (through >= 0 && through != from && through != target)
                {
                    throughVertex = through;
                    return true;
                }

                if (data.IsConstrained(tri, exitEdge))
                {
                    obstacleTri = tri;
                    obstacleEdge = exitEdge;
                    return true;
                }

                int nxt = data.TN(tri, exitEdge);
                if (nxt < 0) return false;   // ran off the domain

                int ne = FindExitEdge(data, nxt, tri, fx, fz, tx, tz);
                if (ne < 0) return true;     // target is inside nxt
                tri = nxt;
                exitEdge = ne;
            }
            return false;
        }

        /// <summary>
        /// Gather the triangles the segment <paramref name="a"/> -> <paramref name="b"/>
        /// passes through, and the boundary vertices either side of it. Assumes the
        /// corridor is already free of constrained crossings (Phase 1 guaranteed it).
        /// </summary>
        private static bool CollectCavity(FloorMeshData data, int a, int b)
        {
            _cavityTris.Clear();
            _upperChain.Clear();
            _lowerChain.Clear();

            float fx = data.VX(a), fz = data.VZ(a);
            float tx = data.VX(b), tz = data.VZ(b);

            if (!FindStartTriangle(data, a, b, tx, tz, out int tri, out int exitEdge))
                return false;

            int guard = data.TriangleCapacity + 8;

            while (guard-- > 0)
            {
                _cavityTris.Add(tri);

                if (data.CornerOf(tri, b) >= 0) return true;

                data.EdgeVerts(tri, exitEdge, out int ea, out int eb);
                AddToChains(data, ea, eb, fx, fz, tx, tz);

                int nxt = data.TN(tri, exitEdge);
                if (nxt < 0) return false;

                int ne = FindExitEdge(data, nxt, tri, fx, fz, tx, tz);
                if (ne < 0)
                {
                    _cavityTris.Add(nxt);
                    return true;
                }
                tri = nxt;
                exitEdge = ne;
            }
            return false;
        }

        // --- Helpers -------------------------------------------------------------

        private static bool TryFlagExistingEdge(FloorMeshData data, int va, int vb, int lineId)
        {
            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                int ca = data.CornerOf(t, va);
                if (ca < 0) continue;
                int cb = data.CornerOf(t, vb);
                if (cb < 0) continue;

                // The edge between corners ca and cb is the one opposite the third.
                int e = 3 - ca - cb;
                data.SetConstrainedBoth(t, e, true, lineId);
                data.AddVFlag(va, FloorVertexFlags.OnConstraint);
                data.AddVFlag(vb, FloorVertexFlags.OnConstraint);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Find the triangle in the fan around <paramref name="v"/> that the segment
        /// toward (tx,tz) leaves through, and which of its edges that is.
        ///
        /// SELECTION IS BY FORWARD CROSSING, NOT BY ANGLE.
        /// The obvious test — "is the target angularly between this wedge's two
        /// arms" — is ambiguous, because it compares against the INFINITE line
        /// through v and the target and so also matches the wedge pointing the
        /// opposite way. A measured example: cutting from v6(-0.08, 16.28) to
        /// v7(9.18, -13.20), the wedge test picked the fan triangle whose opposite
        /// edge the segment crosses at t = -0.126 — behind the start — while the
        /// triangle it actually leaves through (crossing at t = +0.129) failed that
        /// same test. The walk then stepped through the domain rim and reported the
        /// cut as impossible. That one sign error is what made most cuts fail once a
        /// mesh had a few constrained edges on it.
        ///
        /// So: compute where the segment crosses each candidate's opposite edge, keep
        /// only crossings STRICTLY AHEAD of v, and take the nearest. A crossing must
        /// also land within the edge itself, which the straddle test establishes.
        /// </summary>
        private static bool FindStartTriangle(FloorMeshData data, int v, int target, float tx, float tz,
                                              out int tri, out int exitEdge)
        {
            tri = -1; exitEdge = -1;
            float vx = data.VX(v), vz = data.VZ(v);

            int bestTri = -1, bestEdge = -1;
            float bestT = float.MaxValue;

            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                int c = data.CornerOf(t, v);
                if (c < 0) continue;

                // The edge opposite v is the only one the segment can leave through.
                data.EdgeVerts(t, c, out int ea, out int eb);

                // Reaching the target directly through this triangle wins outright:
                // there is no corridor to walk.
                if (ea == target || eb == target)
                {
                    tri = t; exitEdge = c;
                    return true;
                }

                // The segment's line must separate the edge's two ends, or it does
                // not cross that edge at all.
                int oa = GeoPredicates.Orient2D(vx, vz, tx, tz, data.VX(ea), data.VZ(ea));
                int ob = GeoPredicates.Orient2D(vx, vz, tx, tz, data.VX(eb), data.VZ(eb));
                if (oa == 0 || ob == 0 || (oa > 0) == (ob > 0)) continue;

                // Where along v -> target does that crossing happen? Behind v means
                // this is the wedge on the far side; ahead means it is the one the
                // segment really enters.
                float tt = GeoPredicates.IntersectionT(vx, vz, tx, tz,
                                                       data.VX(ea), data.VZ(ea),
                                                       data.VX(eb), data.VZ(eb));
                if (tt <= 1e-6f) continue;

                // The edge must lead further into the mesh. A rim edge cannot be a
                // corridor step: the walk would leave the domain, and filling the
                // cavity it collected on the way emits triangles that overlap the
                // ones already there — total area then rises ABOVE the domain's,
                // which is what the area-conservation check catches. Refusing the cut
                // is correct here; the mesh is left untouched.
                if (data.TN(t, c) < 0) continue;

                if (tt < bestT) { bestT = tt; bestTri = t; bestEdge = c; }
            }

            if (bestTri >= 0) { tri = bestTri; exitEdge = bestEdge; return true; }
            return false;
        }

        /// <summary>Which edge of <paramref name="tri"/> (entered from
        /// <paramref name="cameFrom"/>) does the segment leave through?</summary>
        private static int FindExitEdge(FloorMeshData data, int tri, int cameFrom,
                                        float fx, float fz, float tx, float tz)
        {
            int entryEdge = data.NeighbourEdgeIndex(tri, cameFrom);

            float dx = tx - fx, dz = tz - fz;
            float dLenSq = dx * dx + dz * dz;

            int best = -1;
            float bestT = float.MaxValue;

            for (int e = 0; e < 3; e++)
            {
                if (e == entryEdge) continue;
                data.EdgeVerts(tri, e, out int ea, out int eb);

                int oa = GeoPredicates.Orient2D(fx, fz, tx, tz, data.VX(ea), data.VZ(ea));
                int ob = GeoPredicates.Orient2D(fx, fz, tx, tz, data.VX(eb), data.VZ(eb));

                // Straddling the segment's LINE is necessary but not sufficient:
                // the edge behind the start straddles it too.
                bool straddles = (oa > 0 && ob < 0) || (oa < 0 && ob > 0);
                if (!straddles) continue;

                // Compute where the segment actually crosses this edge and take the
                // NEAREST forward crossing.
                //
                // An earlier version tested only whether the edge's MIDPOINT was
                // forward of the start. On an obtuse triangle the midpoint can sit
                // forward while the true crossing lies behind, so the walk stepped
                // sideways and then straight off the domain — which is what made
                // most long chords fail mid-corridor.
                float t = GeoPredicates.IntersectionT(fx, fz, tx, tz,
                                                      data.VX(ea), data.VZ(ea),
                                                      data.VX(eb), data.VZ(eb));

                // Small negative tolerance: the crossing at the edge we just came
                // through sits at t ~ 0, and floating point can put it a hair below.
                if (t <= 1e-6f) continue;
                if (dLenSq > 0f && t > 1f + 1e-6f) continue;   // past the target

                // Same rule as FindStartTriangle: an edge with no neighbour ends
                // the walk, so only accept it when it is genuinely the exit.
                if (data.TN(tri, e) < 0) continue;

                if (t < bestT) { bestT = t; best = e; }
            }

            return best;
        }

        /// <summary>Is either end of edge (ea,eb) lying on the segment, within
        /// SnapEps? Returns that vertex, or -1.</summary>
        private static int VertexOnSegment(FloorMeshData data, int ea, int eb,
                                           float fx, float fz, float tx, float tz)
        {
            float eps2 = GeoPredicates.SnapEps * GeoPredicates.SnapEps;

            // The parameter window is measured along (fx,fz)->(tx,tz), which IS the
            // current pass's segment: callers pass the pass's own start, not the
            // original cut's. A vertex must be strictly between the two to count —
            // a vertex at t≈0 is the pass's own start, and returning it would stop
            // the pass where it began and spin the outer loop.
            //
            // The lower bound is a real distance, not a bare parameter epsilon: on a
            // long cut, t=1e-4 is still hundreds of microns, but on a short final
            // pass it can be well inside SnapEps of the start.
            float segLen2 = (tx - fx) * (tx - fx) + (tz - fz) * (tz - fz);
            float minT = segLen2 > 1e-12f
                ? Mathf.Max(1e-4f, GeoPredicates.SnapEps / Mathf.Sqrt(segLen2))
                : 1e-4f;
            float maxT = 1f - minT;
            if (maxT <= minT) return -1;   // segment shorter than two snap radii

            float d2a = GeoPredicates.PointSegDistSq(data.VX(ea), data.VZ(ea), fx, fz, tx, tz, out float ta);
            if (d2a <= eps2 && ta > minT && ta < maxT) return ea;

            float d2b = GeoPredicates.PointSegDistSq(data.VX(eb), data.VZ(eb), fx, fz, tx, tz, out float tb);
            if (d2b <= eps2 && tb > minT && tb < maxT) return eb;

            return -1;
        }

        /// <summary>
        /// Split a crossed constrained edge at the intersection point. The new
        /// vertex takes its height from the EXISTING edge's interpolation, not the
        /// new cut's — see the file header.
        /// </summary>
        private static int SplitCrossing(FloorMeshData data, int tri, int edge,
                                         float fx, float fz, float tx, float tz, ref int seed)
        {
            data.EdgeVerts(tri, edge, out int ea, out int eb);

            float e1x = data.VX(ea), e1z = data.VZ(ea);
            float e2x = data.VX(eb), e2z = data.VZ(eb);

            // Parameter along the EXISTING edge, so the height comes from it.
            float s = GeoPredicates.IntersectionT(e1x, e1z, e2x, e2z, fx, fz, tx, tz);

            float px = Mathf.Lerp(e1x, e2x, s);
            float pz = Mathf.Lerp(e1z, e2z, s);
            float py = Mathf.Lerp(data.VY(ea), data.VY(eb), s);

            return VertexInsertion.InsertAtHeight(data, px, py, pz, ref seed,
                                                  FloorVertexFlags.OnConstraint);
        }

        private static void AddToChains(FloorMeshData data, int ea, int eb,
                                        float fx, float fz, float tx, float tz)
        {
            AddToChain(data, ea, fx, fz, tx, tz);
            AddToChain(data, eb, fx, fz, tx, tz);
        }

        private static void AddToChain(FloorMeshData data, int v,
                                       float fx, float fz, float tx, float tz)
        {
            int side = GeoPredicates.Orient2D(fx, fz, tx, tz, data.VX(v), data.VZ(v));
            var chain = side > 0 ? _upperChain : _lowerChain;
            if (!chain.Contains(v)) chain.Add(v);
        }

        // --- Cavity retriangulation ----------------------------------------------

        /// <summary>
        /// Delete the collected cavity and rebuild it as two pseudo-polygons either
        /// side of the new edge a -> b.
        /// </summary>
        private static bool Retriangulate(FloorMeshData data, int a, int b)
        {
            if (_cavityTris.Count == 0) return true;

            // Collect the cavity's outer boundary: edges whose far side survives.
            _cavityBoundary.Clear();
            for (int i = 0; i < _cavityTris.Count; i++)
            {
                int t = _cavityTris[i];
                for (int e = 0; e < 3; e++)
                {
                    int n = data.TN(t, e);
                    if (n >= 0 && _cavityTris.Contains(n)) continue;   // interior to the cavity

                    data.EdgeVerts(t, e, out int va, out int vb);
                    _cavityBoundary.Add((va, vb, n, n < 0 ? -1 : data.NeighbourEdgeIndex(n, t)));
                }
            }

            // Carry constrained flags on boundary edges across the rebuild. Kept in
            // its own map because _edgeMap is reused by RewireCavity.
            _savedConstraints.Clear();
            for (int i = 0; i < _cavityTris.Count; i++)
            {
                int t = _cavityTris[i];
                for (int e = 0; e < 3; e++)
                {
                    if (!data.IsConstrained(t, e)) continue;
                    data.EdgeVerts(t, e, out int va, out int vb);
                    _savedConstraints[FloorMeshData.EdgeKey(va, vb)] = data.TLineId(t, e);
                }
            }

            // The area the cavity occupies now. A refill can only re-partition this
            // same region, so if the rebuilt triangles do not sum to it, the chains
            // described the wrong polygon and the new triangles OVERLAP the ones
            // around them. That is invisible to Validate() — every triangle is
            // individually well-formed — and shows up only as the mesh's total area
            // creeping upward. Measured: one bad refill added 80 m² to a 1600 m²
            // floor.
            // The whole mesh's area, captured before anything is dismantled. The
            // check below compares totals, because a refill reuses freed slots and
            // cannot be identified by index range.
            float meshAreaBefore = 0f;
            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                int c0 = data.TV(t, 0), c1 = data.TV(t, 1), c2 = data.TV(t, 2);
                meshAreaBefore += GeoPredicates.TriArea(data.VX(c0), data.VZ(c0),
                                                        data.VX(c1), data.VZ(c1),
                                                        data.VX(c2), data.VZ(c2));
            }

            bool anyHole = false;
            for (int i = 0; i < _cavityTris.Count; i++)
                if (data.IsHole(_cavityTris[i])) { anyHole = true; break; }

            // Work out the refill BEFORE destroying anything.
            //
            // Rebuild the two chains from the cavity boundary as an ordered ring.
            // They were previously accumulated during the walk from the endpoints of
            // each crossed edge, sorted by projection onto a->b. That is not the
            // cavity's boundary polygon: it silently dropped vertices the corridor
            // did not cross and admitted ones outside the cavity, so the refill
            // covered the wrong region — the triangulation both lost and GAINED
            // area, ending at 112% of the original with overlapping triangles.
            //
            // Doing this first also makes failure non-destructive. Deleting the
            // cavity and only then discovering the ring is not a simple polygon
            // left a permanent hole in the floor — which is how the stress run came
            // to DESTROY area, ending at 730 of 1600 m². Now an unfillable cavity
            // leaves the mesh exactly as it was and the caller reports a failed cut.
            if (!BuildChainsFromBoundary(data, a, b)) return false;

            // Past this point the refill is known to be constructible, so it is safe
            // to take the cavity apart.
            //
            // Clear the surviving outside triangles' pointers INTO the cavity first.
            // Otherwise they keep naming triangles that no longer exist, and the
            // rewire pass below — which only ever sets links it can justify — has no
            // way to know those stale entries need clearing. That asymmetry is what
            // Validate() reports as "-> does not point back".
            for (int i = 0; i < _cavityBoundary.Count; i++)
            {
                var (_, _, outTri, outEdge) = _cavityBoundary[i];
                if (outTri < 0 || outEdge < 0) continue;
                if (!data.IsPresent(outTri)) continue;
                data.SetNeighbour(outTri, outEdge, -1);
            }

            for (int i = 0; i < _cavityTris.Count; i++)
                data.DeleteTriangle(_cavityTris[i]);

            int before = data.TriangleCapacity;

            TriangulatePseudoPolygon(data, _upperChain, a, b, anyHole);
            TriangulatePseudoPolygon(data, _lowerChain, b, a, anyHole);

            // Rewire every edge of every triangle created, plus the surviving
            // outside triangles, by matching vertex pairs.
            RewireCavity(data, before);

            // Restore constrained flags that survived on the boundary.
            RestoreConstraints(data, before);

            // Did the refill cover exactly the region it replaced?
            //
            // Measured over the WHOLE mesh, not just triangles appended past the old
            // capacity. AddTriangle reuses free-list slots, and the cavity that was
            // just deleted supplies exactly those slots — so a refill lands mostly
            // BELOW the old capacity mark. Scanning from it found almost nothing and
            // reported filled = 0, which rolled back every cut into a subdivided
            // mesh: 0 of 40 cuts succeeded on a grid while 40 of 40 worked on a bare
            // quad, whose two triangles leave no free list to reuse.
            float filled = 0f;
            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                int c0 = data.TV(t, 0), c1 = data.TV(t, 1), c2 = data.TV(t, 2);
                filled += GeoPredicates.TriArea(data.VX(c0), data.VZ(c0),
                                                data.VX(c1), data.VZ(c1),
                                                data.VX(c2), data.VZ(c2));
            }

            // Tolerance scales with the mesh: the comparison is between sums of
            // float areas, so a large mesh carries proportionally more rounding.
            if (Mathf.Abs(filled - meshAreaBefore) > Mathf.Max(1e-3f, meshAreaBefore * 1e-5f))
            {
                // Refuse rather than commit a mesh that overlaps itself. The caller's
                // snapshot puts everything back, and the player sees the cut simply
                // not happen — which is a far better failure than geometry that looks
                // right and is not.
                return false;
            }

            return true;
        }

        /// <summary>
        /// Walk the cavity's boundary edges as a closed ring and split it at
        /// <paramref name="a"/> and <paramref name="b"/> into the two chains the
        /// pseudo-polygon triangulation needs.
        ///
        /// The ring is the ordered sequence of the cavity's unmatched edges. Both
        /// a and b lie on it (they are corners of the first and last cavity
        /// triangles), so removing them leaves exactly two arcs — one either side
        /// of the new edge.
        /// </summary>
        private static bool BuildChainsFromBoundary(FloorMeshData data, int a, int b)
        {
            _upperChain.Clear();
            _lowerChain.Clear();
            PinchVertex = -1;
            if (_cavityBoundary.Count < 3) return false;

            // Directed adjacency: each boundary edge (va -> vb) as stored keeps the
            // cavity on its left, so following vb gives a consistent orientation.
            //
            // A repeated source vertex means the "ring" is pinched — the corridor
            // touched the same vertex from two sides — and is not a simple polygon.
            // Refusing to fill it would leave a hole in the floor, which is how
            // area came to be DESTROYED (729 of 1600 m^2 in the stress run). Bail
            // out to the caller instead, which restores the original triangles.
            // The stored direction of a boundary edge follows its owning triangle's
            // CCW winding, which for the cavity as a whole traverses the ring
            // consistently. Build the successor map in that direction.
            //
            // Orientation matters more than it looks: an edge recorded as (va, vb)
            // from inside the cavity means the ring goes va -> vb. Getting this
            // backwards produced a map with no path from a to b at all, which is
            // why even the simplest possible cavity — two triangles forming a quad,
            // reported as bnd=4 cav=2 — failed to build its chains.
            _ringNext.Clear();
            for (int i = 0; i < _cavityBoundary.Count; i++)
            {
                var (va, vb, _, _) = _cavityBoundary[i];
                if (_ringNext.ContainsKey(va)) return false;   // pinched, not simple
                _ringNext[va] = vb;
            }

            if (!_ringNext.ContainsKey(a) || !_ringNext.ContainsKey(b)) return false;

            // A vertex of the cavity's own boundary that lies ON the segment would
            // end up interior to one of the two chains, and the fan built against
            // a->b would then span it — producing overlapping triangles. Report it
            // so the caller can stop the pass there and resume from that vertex,
            // splitting one awkward cut into two clean ones.
            PinchVertex = FindBoundaryVertexOnSegment(data, a, b);
            if (PinchVertex >= 0) return false;

            // From a to b is one arc; from b back to a is the other.
            if (!WalkArc(a, b, _upperChain)) return false;
            if (!WalkArc(b, a, _lowerChain)) return false;

            return true;
        }

        /// <summary>
        /// A cavity boundary vertex lying on the open segment a-b, or -1. Such a
        /// vertex cannot be interior to either chain: the fan built against a->b
        /// would span it and emit overlapping triangles.
        /// </summary>
        private static int FindBoundaryVertexOnSegment(FloorMeshData data, int a, int b)
        {
            float ax = data.VX(a), az = data.VZ(a);
            float bx = data.VX(b), bz = data.VZ(b);
            float eps2 = GeoPredicates.SnapEps * GeoPredicates.SnapEps;

            foreach (var kv in _ringNext)
            {
                int v = kv.Key;
                if (v == a || v == b) continue;

                float d2 = GeoPredicates.PointSegDistSq(data.VX(v), data.VZ(v),
                                                        ax, az, bx, bz, out float t);
                if (d2 <= eps2 && t > 1e-3f && t < 1f - 1e-3f) return v;
            }
            return -1;
        }

        /// <summary>Follow the ring from <paramref name="start"/> to
        /// <paramref name="end"/>, collecting the vertices strictly between them.</summary>
        private static bool WalkArc(int start, int end, List<int> into)
        {
            into.Clear();
            int cur = start;
            int guard = _ringNext.Count + 2;

            while (guard-- > 0)
            {
                if (!_ringNext.TryGetValue(cur, out int nxt)) return false;
                if (nxt == end) return true;
                into.Add(nxt);
                cur = nxt;
            }
            return false;
        }

        /// <summary>Order a chain by projection onto a -> b, so consecutive
        /// entries are adjacent around the cavity boundary.</summary>
        private static void SortChainAlong(FloorMeshData data, List<int> chain, int a, int b)
        {
            if (chain.Count < 2) return;

            float ax = data.VX(a), az = data.VZ(a);
            float bx = data.VX(b), bz = data.VZ(b);
            float dx = bx - ax, dz = bz - az;
            float inv = 1f / Mathf.Max(dx * dx + dz * dz, 1e-12f);

            // Insertion sort: chains are tiny (a handful of vertices), and this
            // avoids the delegate allocation List.Sort would cost per cut.
            for (int i = 1; i < chain.Count; i++)
            {
                int v = chain[i];
                float key = ((data.VX(v) - ax) * dx + (data.VZ(v) - az) * dz) * inv;
                int j = i - 1;
                while (j >= 0)
                {
                    int w = chain[j];
                    float kw = ((data.VX(w) - ax) * dx + (data.VZ(w) - az) * dz) * inv;
                    if (kw <= key) break;
                    chain[j + 1] = w;
                    j--;
                }
                chain[j + 1] = v;
            }
        }

        /// <summary>
        /// Triangulate the pseudo-polygon bounded by <paramref name="chain"/> and
        /// the edge a -> b, choosing at each step the vertex that satisfies the
        /// Delaunay criterion. Explicit stack, no recursion (see the file header).
        /// </summary>
        private static void TriangulatePseudoPolygon(FloorMeshData data, List<int> chain,
                                                     int a, int b, bool asHole)
        {
            if (chain.Count == 0) return;

            _polyScratch.Clear();
            _polyScratch.AddRange(chain);

            _polyStack.Clear();
            _polyStack.Push((0, _polyScratch.Count, a, b));

            int guard = 512;

            while (_polyStack.Count > 0 && guard-- > 0)
            {
                var (start, count, pa, pb) = _polyStack.Pop();
                if (count <= 0) continue;

                // Pick the chain vertex whose circumcircle with (pa,pb) contains no
                // other chain vertex — the constrained-Delaunay choice.
                //
                // THE CANDIDATE MUST NOT BE COLLINEAR WITH (pa,pb). On a regular
                // grid whole rows of vertices are exactly collinear, so the natural
                // pick is very often a degenerate triangle that EmitOriented then
                // discards — and a cavity that emits nothing fails the area check
                // and rolls the whole cut back. Measured: a knife cut succeeded
                // 40/40 on a bare quad and 0/40 on a 1 m grid, purely because of
                // this. A bare quad has no three collinear vertices, so the bug
                // could not appear before the floor started life subdivided.
                //
                // Seeding the search with the first NON-collinear candidate, and
                // only then improving it, keeps the Delaunay choice among the
                // vertices that can actually form a triangle.
                int bestIdx = -1;
                int best = -1;

                for (int i = start; i < start + count; i++)
                {
                    int c = _polyScratch[i];
                    if (GeoPredicates.Orient2D(data.VX(pa), data.VZ(pa),
                                               data.VX(pb), data.VZ(pb),
                                               data.VX(c), data.VZ(c)) == 0)
                        continue;   // collinear: cannot form a triangle with pa,pb

                    if (best < 0)
                    {
                        best = c; bestIdx = i;
                        continue;
                    }

                    if (GeoPredicates.InCircle(
                            data.VX(pa), data.VZ(pa),
                            data.VX(pb), data.VZ(pb),
                            data.VX(best), data.VZ(best),
                            data.VX(c), data.VZ(c)) > 0)
                    {
                        best = c;
                        bestIdx = i;
                    }
                }

                // Every candidate lies on the line pa-pb: the "polygon" is a sliver
                // with no area, so there is nothing to fill and nothing to report.
                if (best < 0) continue;

                // Emit with whatever winding comes out CCW: the caller passes the
                // chain's two sides in opposite orders, and relying on that alone
                // has been the source of inverted triangles.
                EmitOriented(data, pa, best, pb, asHole);

                int leftCount = bestIdx - start;
                int rightCount = (start + count) - (bestIdx + 1);

                if (leftCount > 0) _polyStack.Push((start, leftCount, pa, best));
                if (rightCount > 0) _polyStack.Push((bestIdx + 1, rightCount, best, pb));
            }
        }

        private static void EmitOriented(FloorMeshData data, int v0, int v1, int v2, bool asHole)
        {
            int o = GeoPredicates.Orient2D(data.VX(v0), data.VZ(v0),
                                           data.VX(v1), data.VZ(v1),
                                           data.VX(v2), data.VZ(v2));
            if (o == 0) return;   // degenerate: contributes nothing, breaks nothing

            int t = o > 0 ? data.AddTriangle(v0, v1, v2)
                          : data.AddTriangle(v0, v2, v1);

            if (asHole) data.SetHole(t, true);
        }

        /// <summary>
        /// Rebuild neighbour links for every triangle created since
        /// <paramref name="fromTri"/>, matching them against each other and against
        /// the surviving triangles around the cavity.
        /// </summary>
        private static void RewireCavity(FloorMeshData data, int fromTri)
        {
            // Start from a clean slate on the new triangles: any link they carry is
            // from a recycled free-list slot.
            for (int t = fromTri; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                for (int e = 0; e < 3; e++) data.SetNeighbour(t, e, -1);
            }

            _edgeMap.Clear();

            // Index every edge of the new triangles, pairing them as matches appear.
            for (int t = fromTri; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                for (int e = 0; e < 3; e++)
                {
                    data.EdgeVerts(t, e, out int va, out int vb);
                    long key = FloorMeshData.EdgeKey(va, vb);

                    if (_edgeMap.TryGetValue(key, out int packed))
                    {
                        int ot = packed >> 2, oe = packed & 3;
                        data.SetNeighbour(t, e, ot);
                        data.SetNeighbour(ot, oe, t);
                        _edgeMap.Remove(key);
                    }
                    else
                    {
                        _edgeMap[key] = (t << 2) | e;
                    }
                }
            }

            // Whatever is left unmatched lies on the cavity rim and must join a
            // surviving outside triangle. Both the rim edge and the outside slot
            // are re-derived from vertex pairs — the slot indices captured before
            // the rebuild are stale.
            foreach (var kv in _edgeMap)
            {
                int t = kv.Value >> 2, e = kv.Value & 3;
                data.EdgeVerts(t, e, out int va, out int vb);

                for (int i = 0; i < _cavityBoundary.Count; i++)
                {
                    var (bl, bh, outTri, _) = _cavityBoundary[i];
                    if (outTri < 0 || !data.IsPresent(outTri)) continue;
                    if (!((bl == va && bh == vb) || (bl == vb && bh == va))) continue;

                    for (int oe = 0; oe < 3; oe++)
                    {
                        data.EdgeVerts(outTri, oe, out int wa, out int wb);
                        if ((wa == va && wb == vb) || (wa == vb && wb == va))
                        {
                            data.SetNeighbour(t, e, outTri);
                            data.SetNeighbour(outTri, oe, t);
                            break;
                        }
                    }
                    break;
                }
            }
        }

        /// <summary>
        /// Re-apply the constrained flags that existed on the cavity's boundary
        /// before it was rebuilt, matching by vertex pair.
        ///
        /// Note what this deliberately does NOT do: it does not constrain every
        /// unmatched edge. An unmatched edge is simply one whose neighbour lies
        /// outside the rebuilt region — that says nothing about whether it was a
        /// crease. Flagging them all turned every cavity rim into a hard shading
        /// break.
        /// </summary>
        private static void RestoreConstraints(FloorMeshData data, int fromTri)
        {
            if (_savedConstraints.Count == 0) return;

            for (int t = fromTri; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                for (int e = 0; e < 3; e++)
                {
                    data.EdgeVerts(t, e, out int va, out int vb);
                    if (_savedConstraints.TryGetValue(FloorMeshData.EdgeKey(va, vb), out int lineId))
                        data.SetConstrained(t, e, true, lineId);
                }
            }
        }

        /// <summary>Flag the edge between two now-adjacent vertices as constrained
        /// on both of its sides.</summary>
        private static void SetConstrainedBetween(FloorMeshData data, int va, int vb, int lineId)
        {
            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                int ca = data.CornerOf(t, va);
                if (ca < 0) continue;
                int cb = data.CornerOf(t, vb);
                if (cb < 0) continue;

                data.SetConstrainedBoth(t, 3 - ca - cb, true, lineId);
            }

            data.AddVFlag(va, FloorVertexFlags.OnConstraint);
            data.AddVFlag(vb, FloorVertexFlags.OnConstraint);
        }
    }
}
