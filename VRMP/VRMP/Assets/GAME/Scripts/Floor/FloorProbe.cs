// FloorProbe.cs
// "How high is the floor here, and what does it do along this line?" — answered from the
// floor's own triangulation, with no physics at all.
//
// WHY NOT A RAYCAST
// The floor is not arbitrary geometry: it is FloorLevel.Data, a triangulation whose
// height inside any triangle is a linear interpolation of its three vertices. A down-ray
// answers a question we can answer exactly, and answers it worse:
//   - it hits whatever collider is highest (a table, a cabinet, another wall) and calls it
//     the floor, which is how walls "jumped" onto furniture;
//   - the floor's MeshCollider is re-cooked only when a brush stroke ENDS, while Data is
//     live, so a ray reads a floor that lags what the player sees;
//   - samples have gaps between them, and a miss cannot tell "hole in the floor" from
//     "floor is higher than where the ray started".
//
// PROFILE ALONG A SEGMENT
// Height along a straight line through a triangulation is piecewise LINEAR, with a
// breakpoint wherever the line crosses a triangle edge. ProfileAlong walks the triangles
// the segment passes through and emits exactly those pieces, so nothing between two
// samples can be missed.
//
// Allocation-free after warm-up, and no Dictionary (see floor-per-frame-budget: a
// Dictionary in the per-frame path cost 20 ms).

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Floor.Geometry;

namespace VRMP.Floor
{
    public static class FloorProbe
    {
        /// <summary>One straight piece of the floor profile. S is the fraction along the
        /// queried segment (0 = start, 1 = end); Y is WORLD height.</summary>
        public struct Span
        {
            public float S0, S1;
            public float Y0, Y1;
            /// <summary>False over a hole, or where the segment leaves the floor: there is
            /// no surface to stand on, so Y0/Y1 mean nothing.</summary>
            public bool Live;
        }

        /// <summary>True when a floor system with at least one storey exists.</summary>
        public static bool Available
        {
            get
            {
                var fs = GameContext.Get<FloorSystem>();
                return fs != null && fs.Levels.Count > 0;
            }
        }

        // --- Per-level cache -----------------------------------------------------------
        // Slot i belongs to FloorSystem.Levels[i]. Bounds are recomputed only when the
        // topology moves, and the point-location seed makes the common query 1-3 steps.
        // The bounds exist to refuse a point cheaply: PointLocation falls back to a LINEAR
        // SCAN of every triangle when a point is outside the domain, which is far too
        // expensive to pay for every storey the wall is not even over.

        private static FloorLevel[] _lvl = new FloorLevel[8];
        private static FloorMeshData[] _data = new FloorMeshData[8];
        private static int[] _topo = new int[8];
        private static int[] _seed = new int[8];
        private static float[] _minX = new float[8], _minZ = new float[8];
        private static float[] _maxX = new float[8], _maxZ = new float[8];
        private static bool[] _hasBounds = new bool[8];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            for (int i = 0; i < _lvl.Length; i++) { _lvl[i] = null; _data[i] = null; }
        }

        private static void Grow(int n)
        {
            if (n <= _lvl.Length) return;
            int size = Mathf.Max(n, _lvl.Length * 2);
            System.Array.Resize(ref _lvl, size);
            System.Array.Resize(ref _data, size);
            System.Array.Resize(ref _topo, size);
            System.Array.Resize(ref _seed, size);
            System.Array.Resize(ref _minX, size);
            System.Array.Resize(ref _minZ, size);
            System.Array.Resize(ref _maxX, size);
            System.Array.Resize(ref _maxZ, size);
            System.Array.Resize(ref _hasBounds, size);
        }

        private static bool Prepare(int i, FloorLevel lvl)
        {
            Grow(i + 1);
            var data = lvl.Data;
            if (data == null) return false;

            if (_lvl[i] != lvl || _data[i] != data || _topo[i] != data.TopologyVersion)
            {
                _lvl[i] = lvl;
                _data[i] = data;
                _topo[i] = data.TopologyVersion;
                _seed[i] = -1;
                _hasBounds[i] = data.TryGetBoundsXZ(out _minX[i], out _minZ[i],
                                                    out _maxX[i], out _maxZ[i]);
            }
            return _hasBounds[i];
        }

        private static bool InsideBounds(int i, float x, float z) =>
            x >= _minX[i] && x <= _maxX[i] && z >= _minZ[i] && z <= _maxZ[i];

        // --- Point queries -------------------------------------------------------------

        /// <summary>
        /// The floor under a world point: the HIGHEST storey surface that is not above
        /// <paramref name="maxY"/>. Holes are not floor.
        ///
        /// maxY plays the part the start of the old down-ray played: it keeps a storey
        /// overhead from being chosen over the one the caller is standing on.
        /// </summary>
        public static bool TryPick(Vector3 world, float maxY, out FloorLevel level, out float y)
        {
            level = null;
            y = float.NegativeInfinity;

            var fs = GameContext.Get<FloorSystem>();
            if (fs == null) return false;

            var levels = fs.Levels;
            for (int i = 0; i < levels.Count; i++)
            {
                var lvl = levels[i];
                if (lvl == null || !lvl.isActiveAndEnabled) continue;
                if (!Prepare(i, lvl)) continue;

                Vector3 lp = lvl.transform.InverseTransformPoint(world);
                if (!InsideBounds(i, lp.x, lp.z)) continue;

                var data = lvl.Data;
                int t = PointLocation.Locate(data, lp.x, lp.z, _seed[i]);
                if (t < 0) continue;
                _seed[i] = t;

                // Holes do not stop point location, so they are refused here.
                if (data.IsHole(t)) continue;

                float ly = PointLocation.HeightIn(data, t, lp.x, lp.z);
                float wy = lvl.transform.TransformPoint(new Vector3(lp.x, ly, lp.z)).y;
                if (wy > maxY) continue;

                if (wy > y) { y = wy; level = lvl; }
            }
            return level != null;
        }

        /// <summary>
        /// Height of ONE storey's surface under a world point, or false when the point is
        /// off that storey (past its edge, or over a hole).
        ///
        /// For things that REMEMBER which floor they stand on (walls). TryPick answers
        /// "which floor is highest under this point", which is a guess; an object that
        /// already knows its floor must not guess again every frame, or a floor above it
        /// comes into reach the moment it is lifted and it jumps up to it.
        /// </summary>
        public static bool TryHeightOn(FloorLevel level, Vector3 world, out float y)
        {
            y = 0f;
            if (level == null || !level.isActiveAndEnabled) return false;

            var fs = GameContext.Get<FloorSystem>();
            if (fs == null) return false;

            var levels = fs.Levels;
            for (int i = 0; i < levels.Count; i++)
            {
                if (levels[i] != level) continue;
                if (!Prepare(i, level)) return false;

                Vector3 lp = level.transform.InverseTransformPoint(world);
                if (!InsideBounds(i, lp.x, lp.z)) return false;

                var data = level.Data;
                int t = PointLocation.Locate(data, lp.x, lp.z, _seed[i]);
                if (t < 0) return false;
                _seed[i] = t;
                if (data.IsHole(t)) return false;

                float ly = PointLocation.HeightIn(data, t, lp.x, lp.z);
                y = level.transform.TransformPoint(new Vector3(lp.x, ly, lp.z)).y;
                return true;
            }
            return false;   // not in the live stack (detached, or destroyed)
        }

        /// <summary>Floor height under a world point; see <see cref="TryPick"/>.</summary>
        public static bool TryHeightAt(Vector3 world, float maxY, out float y) =>
            TryPick(world, maxY, out _, out y);

        // --- Profile along a segment ---------------------------------------------------

        private struct LocalSpan { public float S0, S1, Y0, Y1; public bool Live; }
        private static readonly List<LocalSpan> _scratch = new(64);

        // Step past a vertex or edge the line runs through, in metres. Large enough to
        // clear the float noise in point location, far too small to matter on screen.
        private const float NudgeMetres = 1e-4f;

        /// <summary>
        /// Exact floor profile of one storey along the segment a→b (world space).
        /// <paramref name="into"/> receives spans covering [0,1] in order, no gaps. Spans
        /// are Live only where the segment is over solid floor.
        /// </summary>
        public static bool ProfileAlong(FloorLevel lvl, Vector3 a, Vector3 b, List<Span> into)
        {
            into.Clear();
            if (lvl == null) return false;

            var fs = GameContext.Get<FloorSystem>();
            if (fs == null) return false;

            int slot = -1;
            for (int i = 0; i < fs.Levels.Count; i++)
                if (fs.Levels[i] == lvl) { slot = i; break; }
            if (slot < 0 || !Prepare(slot, lvl)) return false;

            var data = lvl.Data;
            Transform tf = lvl.transform;
            Vector3 la = tf.InverseTransformPoint(a);
            Vector3 lb = tf.InverseTransformPoint(b);

            // Start inside the floor if either end is. A walk that begins outside would
            // need the domain edge found by scanning, which is the expensive case; a
            // walk from the inside end simply stops where it leaves.
            int tStart = LocateIn(slot, data, la.x, la.z);
            bool reversed = false;
            if (tStart < 0)
            {
                int tB = LocateIn(slot, data, lb.x, lb.z);
                if (tB >= 0) { reversed = true; tStart = tB; }
            }

            _scratch.Clear();
            if (tStart < 0)
            {
                _scratch.Add(new LocalSpan { S0 = 0f, S1 = 1f, Live = false });
            }
            else if (reversed)
            {
                Walk(slot, data, lb.x, lb.z, la.x, la.z, tStart);

                // Mirror back into a→b order.
                for (int i = 0, j = _scratch.Count - 1; i < j; i++, j--)
                    (_scratch[i], _scratch[j]) = (_scratch[j], _scratch[i]);
                for (int i = 0; i < _scratch.Count; i++)
                {
                    var s = _scratch[i];
                    _scratch[i] = new LocalSpan
                    {
                        S0 = 1f - s.S1, S1 = 1f - s.S0, Y0 = s.Y1, Y1 = s.Y0, Live = s.Live,
                    };
                }
            }
            else
            {
                Walk(slot, data, la.x, la.z, lb.x, lb.z, tStart);
            }

            // Local height -> world height, at the point the span actually sits over.
            for (int i = 0; i < _scratch.Count; i++)
            {
                var s = _scratch[i];
                var span = new Span { S0 = s.S0, S1 = s.S1, Live = s.Live };
                if (s.Live)
                {
                    span.Y0 = WorldY(tf, la, lb, s.S0, s.Y0);
                    span.Y1 = WorldY(tf, la, lb, s.S1, s.Y1);
                }
                into.Add(span);
            }
            return into.Count > 0;
        }

        private static float WorldY(Transform tf, Vector3 la, Vector3 lb, float s, float localY)
        {
            float x = la.x + (lb.x - la.x) * s;
            float z = la.z + (lb.z - la.z) * s;
            return tf.TransformPoint(new Vector3(x, localY, z)).y;
        }

        private static int LocateIn(int slot, FloorMeshData data, float x, float z)
        {
            if (!InsideBounds(slot, x, z)) return -1;
            int t = PointLocation.Locate(data, x, z, _seed[slot]);
            if (t >= 0) _seed[slot] = t;
            return t;
        }

        /// <summary>
        /// Walk the triangles from (ax,az) to (bx,bz), starting in triangle
        /// <paramref name="t"/>, appending a span per triangle crossed to _scratch.
        /// </summary>
        private static void Walk(int slot, FloorMeshData data,
                                 float ax, float az, float bx, float bz, int t)
        {
            double dx = bx - ax, dz = bz - az;
            double len = System.Math.Sqrt(dx * dx + dz * dz);

            if (len < 1e-6)
            {
                float y0 = PointLocation.HeightIn(data, t, ax, az);
                _scratch.Add(new LocalSpan
                    { S0 = 0f, S1 = 1f, Y0 = y0, Y1 = y0, Live = !data.IsHole(t) });
                return;
            }

            float eps = (float)(NudgeMetres / len);
            float s = 0f;

            // Every iteration advances s by at least eps, and a segment cannot cross more
            // triangles than exist; the cap only turns a logic slip into a short profile
            // instead of a hung frame.
            int guard = data.TriangleCapacity + 16;

            while (s < 1f && guard-- > 0)
            {
                // Where does the line leave triangle t? Interior is to the LEFT of each
                // CCW edge: f(s) = cross(edge, p(s) - va) >= 0. The line exits through the
                // edge whose f first reaches 0 while decreasing.
                double best = double.MaxValue;
                for (int e = 0; e < 3; e++)
                {
                    data.EdgeVerts(t, e, out int va, out int vb);
                    double ex = data.VX(vb) - data.VX(va);
                    double ez = data.VZ(vb) - data.VZ(va);
                    double f0 = ex * (az - data.VZ(va)) - ez * (ax - data.VX(va));
                    double df = ex * dz - ez * dx;
                    if (df >= -1e-12) continue;           // not heading out through this edge
                    double se = -f0 / df;
                    if (se < best) best = se;
                }

                float sEnd = best >= 1.0 ? 1f : (float)best;
                if (sEnd < s + eps) sEnd = Mathf.Min(1f, s + eps);

                float px0 = ax + (float)dx * s, pz0 = az + (float)dz * s;
                float px1 = ax + (float)dx * sEnd, pz1 = az + (float)dz * sEnd;
                _scratch.Add(new LocalSpan
                {
                    S0 = s, S1 = sEnd,
                    Y0 = PointLocation.HeightIn(data, t, px0, pz0),
                    Y1 = PointLocation.HeightIn(data, t, px1, pz1),
                    Live = !data.IsHole(t),
                });

                if (sEnd >= 1f) return;

                // Cross into whatever contains the first point past the exit. Locating it
                // afresh (rather than trusting the neighbour across the exit edge) is what
                // keeps a line that runs exactly through a vertex from picking the wrong
                // triangle.
                float next = sEnd + eps;
                if (next >= 1f) { ExtendTo1(data, t, ax, az, dx, dz); return; }

                int n = PointLocation.Locate(data, ax + (float)dx * next, az + (float)dz * next, t);
                if (n < 0)
                {
                    // Left the floor. Not hunting for a re-entry: that is the expensive
                    // scan, and a wall straddling the edge of a storey has nothing to
                    // stand on beyond it anyway.
                    _scratch.Add(new LocalSpan { S0 = sEnd, S1 = 1f, Live = false });
                    return;
                }

                _seed[slot] = n;
                t = n;
                s = sEnd;
            }

            // Guard tripped: close the profile rather than leave a hole in [0,1].
            if (_scratch.Count > 0 && _scratch[_scratch.Count - 1].S1 < 1f)
                _scratch.Add(new LocalSpan { S0 = _scratch[_scratch.Count - 1].S1, S1 = 1f, Live = false });
        }

        private static void ExtendTo1(FloorMeshData data, int t, float ax, float az,
                                      double dx, double dz)
        {
            var last = _scratch[_scratch.Count - 1];
            last.S1 = 1f;
            last.Y1 = PointLocation.HeightIn(data, t, ax + (float)dx, az + (float)dz);
            _scratch[_scratch.Count - 1] = last;
        }
    }
}
