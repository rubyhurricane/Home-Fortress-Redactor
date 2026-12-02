// CeilingMeshBuilder.cs
// Turns a ring of world-space contour points into a ceiling mesh.
//
// PLAN FIRST, THEN BUILD. Plan() decides the shape — which order the outline runs in and
// which triangles cover it — and both Build() and CeilingPreview read that one answer, so
// the outline the player sees while tapping is exactly the mesh A will make.
//
// 1. THE OUTLINE NEVER CROSSES ITSELF. The ring arrives in tap order, and the tap order
//    is the player's statement of which corner joins which — so it is kept whenever it
//    already makes a simple polygon. When it does not (a corner skipped and tapped
//    later, two corners swapped), the crossing is UNTANGLED with a 2-opt move: reverse
//    the stretch between the two crossing edges. Every such move strictly shortens the
//    outline, so it terminates, and it changes the order only as much as the crossings
//    demand. For a room whose corners are all convex — most rooms — the only crossing-
//    free order is the room itself, so a scrambled tap order still builds the right room.
//    Touching counts as crossing: a corner tapped "back" onto an edge already walked
//    makes a zero-width fold, which the same move straightens.
//
// 2. THE TRIANGLES NEVER OVERLAP. The ceiling used to be a fan from the centroid,
//    unconditionally. That is only right while the centroid can see every edge; in an
//    L-shaped room it does not, and the fan threw triangles outside the room and over
//    each other. Now, in order of preference:
//
//    a. A FAN FROM THE CENTROID, when the centroid is inside the polygon's KERNEL (the
//       region that sees every edge). Every convex room lands here, and gets exactly the
//       mesh it always had. The centre vertex is real geometry: it carries the average
//       height, so one raised corner reads as a hipped slope rather than a crease.
//    b. A FAN FROM INSIDE THE KERNEL, when the polygon is star-shaped but the centroid is
//       outside the kernel — an L-shaped room. The centre moves to the kernel's own
//       centroid, at the height a best-fit plane through the corners gives there, so a
//       flat or evenly sloped ceiling stays flat or evenly sloped.
//    c. EAR CLIPPING, when no point sees the whole room (a U, a room with two notches).
//       Each step cuts off the ear whose smallest angle is largest, so the triangles are
//       as full as the outline allows rather than a spray of slivers. No centre vertex:
//       a raised corner folds along a diagonal instead of forming a hip.
//
// Everything is decided in plan (XZ); heights ride along on the vertices. A triangulation
// that does not overlap in plan is a height field, so the 3D surface cannot pass through
// itself either.
//
// THE MESH IS BUILT DOUBLE-SIDED, AND THAT IS NOT A SHORTCUT
//
// An earlier version emitted a single set of downward faces and relied on the ring being
// wound counter-clockwise from +Y. That assumption is simply not available here: THE
// PLAYER TAPS THE WALL TOPS IN WHATEVER ORDER THEY WALK THE ROOM, so a contour gathered
// clockwise produces upward faces and one gathered anti-clockwise produces downward ones.
// Observed exactly that way on-device — the ceiling was visible only from above.
//
// The untangling above does not settle the winding either — it removes crossings and
// leaves the direction alone — so both sides are emitted, and the winding of the input
// stops mattering at all. Costs 2n triangles instead of n on a mesh of a dozen vertices —
// nothing, against a whole class of orientation bug that is invisible until you happen
// to stand on the wrong side.
//
// ⚠ THE VERTICES ARE DUPLICATED, not shared between the two sides: opposite faces need
// opposite NORMALS, and a normal belongs to a vertex. Normals are assigned flat (down for
// one set, up for the other) rather than calculated — RecalculateNormals averages every
// face sharing a vertex, and with faces pointing both ways it would average them to
// nothing and light the ceiling as if it were edge-on.
//
// THE OUTLINE RIDES IN UV1/UV2. Every triangle has its own three vertices, each carrying
// a barycentric coordinate (UV1, w = TriangleMarker) and the lengths of the triangle's
// OUTLINE edges (UV2, negative for interior ones). That is what lets the walls' own
// selection shader (PassthroughWindowDecorEdges) draw a ceiling's edge: its usual edge
// test is against the mesh's box, and a ceiling of any outline is not a box.
//
// The COLLIDER is double-sided too, but separately and for a different reason: a
// non-convex MeshCollider is one-sided to queries with m_QueriesHitBackfaces = 0. It
// shares its vertices, having no normals to disagree about. See BuildDoubleSided.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Ceiling
{
    /// <summary>
    /// The shape a contour will be built as. Filled by <see cref="CeilingMeshBuilder.Plan"/>;
    /// reusable, so the per-frame callers (the preview, a ceiling following a moving wall)
    /// do not allocate.
    /// </summary>
    public sealed class CeilingLayout
    {
        /// <summary>The ring with coincident neighbours merged, still in tap order.</summary>
        public readonly List<Vector3> Points = new(16);

        /// <summary>Indices into <see cref="Points"/>, in the order the outline runs —
        /// the tap order, untangled. Closed: the last joins the first.</summary>
        public readonly List<int> Outline = new(16);

        /// <summary>Index triples into <see cref="Points"/>; <see cref="CentreIndex"/>
        /// stands for <see cref="Centre"/>.</summary>
        public readonly List<int> Triangles = new(48);

        /// <summary>True when the triangles fan from <see cref="Centre"/>.</summary>
        public bool HasCentre;

        public Vector3 Centre;

        /// <summary>True when the tap order crossed itself and had to be reordered.</summary>
        public bool Reordered;

        public int CentreIndex => Points.Count;

        // Position of each point in Outline, or -1 (the centre is never on it). Filled by
        // IndexOutline at the end of Plan, so IsOutlineEdge is a lookup, not a search.
        private int[] _outlinePos = new int[17];

        /// <summary>A layout point, with <see cref="CentreIndex"/> standing for the centre.</summary>
        public Vector3 Vertex(int i) => i == CentreIndex ? Centre : Points[i];

        /// <summary>
        /// Is the triangle edge u–v part of the OUTLINE (the room's edge), rather than an
        /// interior edge between two triangles?
        ///
        /// ONE answer for everything that draws edges: the mesh marks its outline edges for
        /// the selection outline, and the preview and the panels' wire tell boundary from
        /// interior with it — so all three agree on which edges are the room's.
        /// </summary>
        public bool IsOutlineEdge(int u, int v)
        {
            int m = Outline.Count;
            if (u < 0 || v < 0 || u >= Points.Count || v >= Points.Count) return false;
            if (u >= _outlinePos.Length || v >= _outlinePos.Length) return false;   // not indexed

            int pu = _outlinePos[u], pv = _outlinePos[v];
            if (pu < 0 || pv < 0) return false;

            int gap = Mathf.Abs(pu - pv);
            return gap == 1 || gap == m - 1;
        }

        /// <summary>Rebuild the lookup behind <see cref="IsOutlineEdge"/>.</summary>
        internal void IndexOutline()
        {
            int n = Points.Count;
            if (_outlinePos.Length < n + 1) _outlinePos = new int[n + 1];
            for (int i = 0; i <= n; i++) _outlinePos[i] = -1;
            for (int i = 0; i < Outline.Count; i++) _outlinePos[Outline[i]] = i;
        }

        public void Clear()
        {
            Points.Clear();
            Outline.Clear();
            Triangles.Clear();
            HasCentre = false;
            Centre = Vector3.zero;
            Reordered = false;
            for (int i = 0; i < _outlinePos.Length; i++) _outlinePos[i] = -1;
        }

        /// <summary>Make this an exact copy of <paramref name="other"/>.</summary>
        public void CopyFrom(CeilingLayout other)
        {
            Clear();
            if (other == null) return;
            Points.AddRange(other.Points);
            Outline.AddRange(other.Outline);
            Triangles.AddRange(other.Triangles);
            HasCentre = other.HasCentre;
            Centre = other.Centre;
            Reordered = other.Reordered;
            IndexOutline();
        }
    }

    public static class CeilingMeshBuilder
    {
        /// <summary>Fewest contour points that enclose an area.</summary>
        public const int MinPoints = 3;

        // Below this, in plan, two things count as touching: 1 mm.
        private const double Tolerance = 1e-3;

        // Matches CeilingController._mergeDistance's floor. A constant rather than a knob:
        // this is the size below which a triangle is not worth making.
        private const float MinSpacing = 0.001f;   // 1 mm

        private const double MinArea = 1e-4;       // 1 cm^2 in plan

        // Scratch for the main thread — Build runs every frame a wall moves.
        private static readonly CeilingLayout BuildLayout = new();
        private static readonly List<int> Ccw = new(16);
        private static readonly List<int> Ears = new(16);
        private static readonly List<Vector2> Kernel = new(32);
        private static readonly List<Vector2> KernelNext = new(32);
        private static readonly List<Vector3> Verts = new(96);
        private static readonly List<Vector2> Uvs = new(96);
        private static readonly List<Vector3> Normals = new(96);
        private static readonly List<Vector4> Bary = new(96);
        private static readonly List<Vector4> EdgeLens = new(96);
        private static readonly List<int> Tris = new(96);

        /// <summary>
        /// Build <paramref name="ring"/> into <paramref name="mesh"/>.
        /// Returns false (leaving the mesh cleared) when the ring cannot make a surface.
        ///
        /// Points must be LOCAL to the surface object (CeilingSurface converts them).
        /// They are NOT world positions: the surface sits under the world pivot, which
        /// RoomPositioner moves, and world points written into the mesh get the pivot's
        /// transform applied twice — see CeilingSurface._local.
        /// </summary>
        public static bool Build(Mesh mesh, IReadOnlyList<Vector3> ring, CeilingLayout layout = null)
        {
            if (mesh == null) return false;

            mesh.Clear();

            // The caller's layout when it wants to keep the plan (CeilingSurface does, for
            // the wire), otherwise the shared scratch one.
            layout ??= BuildLayout;
            if (!Plan(ring, layout)) return false;

            // EVERY TRIANGLE HAS ITS OWN THREE VERTICES, on each side.
            //
            // Two reasons stack here. The two sides need OPPOSITE NORMALS and a normal
            // belongs to a vertex — that alone duplicated the ring. And the selection
            // outline (PassthroughWindowDecorEdges, "triangle mode") finds the room's edge
            // from a BARYCENTRIC coordinate per corner, which is a per-triangle quantity:
            // a vertex shared by two triangles is corner 0 of one and corner 2 of the
            // other, and cannot carry both. A dozen-point ceiling becomes ~70 vertices
            // instead of ~26 — nothing. (The collider copy is welded back by the cook.)
            Verts.Clear();
            Uvs.Clear();
            Normals.Clear();
            Bary.Clear();
            EdgeLens.Clear();
            Tris.Clear();

            var t = layout.Triangles;
            for (int side = 0; side < 2; side++)
            {
                // Assigned rather than calculated: RecalculateNormals would average the
                // faces of both sides wherever positions coincide.
                Vector3 normal = side == 0 ? Vector3.down : Vector3.up;

                for (int i = 0; i < t.Count; i += 3)
                {
                    int a = t[i], b = t[i + 1], c = t[i + 2];
                    Vector3 pa = layout.Vertex(a), pb = layout.Vertex(b), pc = layout.Vertex(c);

                    // Length of the edge OPPOSITE each corner, negative when that edge is
                    // inside the room — the shader draws only the outline, never the seams
                    // between triangles. Same order as the barycentrics: x is opposite
                    // corner a (edge b–c), y opposite b (c–a), z opposite c (a–b).
                    var lens = new Vector4(
                        OutlineLength(layout, b, c, pb, pc),
                        OutlineLength(layout, c, a, pc, pa),
                        OutlineLength(layout, a, b, pa, pb),
                        0f);   // w = 0: no silhouette line, which is for round shapes

                    int first = Verts.Count;
                    AddCorner(pa, normal, new Vector4(1f, 0f, 0f, TriangleMarker), lens);
                    AddCorner(pb, normal, new Vector4(0f, 1f, 0f, TriangleMarker), lens);
                    AddCorner(pc, normal, new Vector4(0f, 0f, 1f, TriangleMarker), lens);

                    Tris.Add(first);
                    if (side == 0) { Tris.Add(first + 1); Tris.Add(first + 2); }
                    else           { Tris.Add(first + 2); Tris.Add(first + 1); }   // other way round
                }
            }

            mesh.SetVertices(Verts);
            mesh.SetUVs(0, Uvs);
            mesh.SetUVs(1, Bary);
            mesh.SetUVs(2, EdgeLens);
            mesh.SetNormals(Normals);
            mesh.SetTriangles(Tris, 0, true);

            mesh.RecalculateBounds();
            return true;
        }

        /// <summary>
        /// The marker in UV1.w that puts PassthroughWindowDecorEdges into triangle mode:
        /// UV1.xyz is then a barycentric coordinate and UV2.xyz the outline edge lengths.
        /// 2 is already taken (a box per vertex, for generated shapes); anything under 1.5
        /// means "use the renderer's box", which is what every ordinary mesh reads.
        /// </summary>
        public const float TriangleMarker = 3f;

        private static float OutlineLength(CeilingLayout layout, int u, int v, Vector3 pu, Vector3 pv) =>
            layout.IsOutlineEdge(u, v) ? Vector3.Distance(pu, pv) : -1f;

        private static void AddCorner(Vector3 p, Vector3 normal, Vector4 bary, Vector4 lens)
        {
            Verts.Add(p);

            // METRIC UVs from world XZ, like the walls' openings mesh: a ceiling texture
            // should not stretch when the room does.
            Uvs.Add(new Vector2(p.x, p.z));
            Normals.Add(normal);
            Bary.Add(bary);
            EdgeLens.Add(lens);
        }

        /// <summary>
        /// Decide the shape of <paramref name="ring"/>: merge coincident neighbours,
        /// untangle the outline, triangulate. Returns false when it encloses no area.
        /// </summary>
        public static bool Plan(IReadOnlyList<Vector3> ring, CeilingLayout into)
        {
            into.Clear();
            if (ring == null || ring.Count < MinPoints) return false;

            // Drop points that repeat the previous one. The controller already merges
            // coincident wall tops as they are tapped, but this is the LAST line before
            // geometry, and it is reached by paths the controller never sees: a ring
            // restored from a save written before merging existed, and a ring whose
            // points have since been pulled together by the walls moving.
            Dedupe(ring, into.Points);

            var pts = into.Points;
            int n = pts.Count;
            if (n < MinPoints) return false;

            for (int i = 0; i < n; i++) into.Outline.Add(i);
            into.Reordered = Untangle(pts, into.Outline);

            // Degenerate ring (collinear, or every point on top of another): a mesh here
            // would be invisible and would cook into a collider that answers nothing.
            // Measured in plan only — height differences must NOT count, or a vertical
            // fold of collinear points would read as a valid surface.
            double area = SignedArea(pts, into.Outline);
            if (System.Math.Abs(area) <= MinArea) return false;

            // Triangulate on a positively wound copy, so "inside" is always to the left.
            Ccw.Clear();
            Ccw.AddRange(into.Outline);
            if (area < 0) Ccw.Reverse();

            Vector3 mean = Vector3.zero;
            for (int i = 0; i < n; i++) mean += pts[i];
            mean /= n;

            if (SeesEveryEdge(pts, Ccw, mean.x, mean.z))
            {
                Fan(into, mean);
            }
            else if (KernelCentre(pts, Ccw, out Vector2 k))
            {
                Fan(into, new Vector3(k.x, PlaneHeight(pts, mean, k.x, k.y), k.y));
            }
            else
            {
                EarClip(pts, Ccw, into.Triangles);
            }

            into.IndexOutline();
            return into.Triangles.Count >= 3;
        }

        // --- Outline ------------------------------------------------------------------

        /// <summary>
        /// Remove every crossing from <paramref name="order"/> by 2-opt moves. Returns
        /// true when the order changed. See the header for why this, and not sorting.
        /// </summary>
        private static bool Untangle(List<Vector3> pts, List<int> order)
        {
            int n = order.Count;
            if (n < 4) return false;   // a triangle cannot cross itself

            bool changed = false;
            bool crossed = true;

            // Each move strictly shortens the outline, so this ends on its own; the cap
            // only guards against a tie between collinear touches swapping back and forth.
            for (int pass = 0; crossed && pass < n * n * 4; pass++)
            {
                crossed = false;
                for (int i = 0; i < n - 2 && !crossed; i++)
                {
                    // Edge i runs order[i] -> order[i+1]; edge j likewise. Adjacent edges
                    // share a corner and are not compared — including the last edge with
                    // the first, which meet at order[0].
                    for (int j = i + 2; j < n && !crossed; j++)
                    {
                        if (i == 0 && j == n - 1) continue;

                        if (!Conflict(pts[order[i]], pts[order[i + 1]],
                                      pts[order[j]], pts[order[(j + 1) % n]]))
                            continue;

                        order.Reverse(i + 1, j - i);
                        changed = crossed = true;
                    }
                }
            }

            // Not settled within the cap: fall back to the order round the mean, which
            // is crossing-free for any ring that does not wrap round its own middle.
            if (crossed)
            {
                SortRound(pts, order);
                changed = true;
            }

            return changed;
        }

        /// <summary>Do segments ab and cd meet at all — crossing, touching, or lying
        /// along each other — in plan?</summary>
        private static bool Conflict(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int o1 = Orient(a, b, c), o2 = Orient(a, b, d);
            int o3 = Orient(c, d, a), o4 = Orient(c, d, b);

            if (o1 * o2 < 0 && o3 * o4 < 0) return true;

            return (o1 == 0 && Within(a, b, c)) || (o2 == 0 && Within(a, b, d)) ||
                   (o3 == 0 && Within(c, d, a)) || (o4 == 0 && Within(c, d, b));
        }

        /// <summary>Which side of ab point p is on, in plan: +1 left, -1 right, 0 on the
        /// line (within <see cref="Tolerance"/>).</summary>
        private static int Orient(Vector3 a, Vector3 b, Vector3 p)
        {
            double bx = b.x - a.x, bz = b.z - a.z;
            double cross = bx * (p.z - a.z) - bz * (p.x - a.x);
            double len = System.Math.Sqrt(bx * bx + bz * bz);
            if (System.Math.Abs(cross) <= Tolerance * System.Math.Max(len, Tolerance)) return 0;
            return cross > 0 ? 1 : -1;
        }

        /// <summary>For p on the line through ab: is it within the segment?</summary>
        private static bool Within(Vector3 a, Vector3 b, Vector3 p) =>
            p.x >= Mathf.Min(a.x, b.x) - Tolerance && p.x <= Mathf.Max(a.x, b.x) + Tolerance &&
            p.z >= Mathf.Min(a.z, b.z) - Tolerance && p.z <= Mathf.Max(a.z, b.z) + Tolerance;

        private static void SortRound(List<Vector3> pts, List<int> order)
        {
            Vector3 mean = Vector3.zero;
            foreach (int i in order) mean += pts[i];
            mean /= order.Count;

            order.Sort((x, y) =>
                Mathf.Atan2(pts[x].z - mean.z, pts[x].x - mean.x)
                     .CompareTo(Mathf.Atan2(pts[y].z - mean.z, pts[y].x - mean.x)));
        }

        private static double SignedArea(List<Vector3> pts, List<int> order)
        {
            double sum = 0;
            int n = order.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = pts[order[i]], b = pts[order[(i + 1) % n]];
                sum += (double)a.x * b.z - (double)b.x * a.z;
            }
            return sum * 0.5;
        }

        // --- Fan ------------------------------------------------------------------------

        private static void Fan(CeilingLayout into, Vector3 centre)
        {
            into.HasCentre = true;
            into.Centre = centre;

            int c = into.CentreIndex;
            int n = Ccw.Count;
            for (int i = 0; i < n; i++)
            {
                into.Triangles.Add(c);
                into.Triangles.Add(Ccw[i]);
                into.Triangles.Add(Ccw[(i + 1) % n]);
            }
        }

        /// <summary>
        /// Is (x, z) strictly inside the kernel — on the inner side of every edge, by
        /// more than the tolerance? Then a fan from it covers the polygon exactly once.
        /// </summary>
        private static bool SeesEveryEdge(List<Vector3> pts, List<int> ccw, float x, float z)
        {
            int n = ccw.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = pts[ccw[i]], b = pts[ccw[(i + 1) % n]];
                double bx = b.x - a.x, bz = b.z - a.z;
                double len = System.Math.Sqrt(bx * bx + bz * bz);
                if (len <= Tolerance) continue;
                if ((bx * (z - a.z) - bz * (x - a.x)) / len <= Tolerance) return false;
            }
            return true;
        }

        /// <summary>
        /// The centroid of the kernel, if the polygon has one with real area: the kernel
        /// is the intersection of every edge's inner half-plane, clipped here from the
        /// polygon itself (the kernel always lies inside it). Each half-plane is pulled
        /// in by the tolerance so the centre lands strictly inside, never on an edge line.
        /// </summary>
        private static bool KernelCentre(List<Vector3> pts, List<int> ccw, out Vector2 centre)
        {
            centre = default;

            Kernel.Clear();
            foreach (int i in ccw) Kernel.Add(new Vector2(pts[i].x, pts[i].z));

            int n = ccw.Count;
            for (int e = 0; e < n && Kernel.Count >= 3; e++)
            {
                Vector3 a3 = pts[ccw[e]], b3 = pts[ccw[(e + 1) % n]];
                Vector2 a = new Vector2(a3.x, a3.z), b = new Vector2(b3.x, b3.z);
                Vector2 dir = b - a;
                float len = dir.magnitude;
                if (len <= Tolerance) continue;

                // Signed distance to the left of ab, less the tolerance: >= 0 is kept.
                float Side(Vector2 p) => (dir.x * (p.y - a.y) - dir.y * (p.x - a.x)) / len - (float)Tolerance;

                KernelNext.Clear();
                for (int i = 0; i < Kernel.Count; i++)
                {
                    Vector2 p = Kernel[i], q = Kernel[(i + 1) % Kernel.Count];
                    float sp = Side(p), sq = Side(q);
                    if (sp >= 0) KernelNext.Add(p);
                    if ((sp >= 0) != (sq >= 0)) KernelNext.Add(p + (q - p) * (sp / (sp - sq)));
                }

                Kernel.Clear();
                Kernel.AddRange(KernelNext);
            }

            if (Kernel.Count < 3) return false;

            // Area centroid of the kernel polygon.
            double area = 0, cx = 0, cz = 0;
            for (int i = 0; i < Kernel.Count; i++)
            {
                Vector2 p = Kernel[i], q = Kernel[(i + 1) % Kernel.Count];
                double cross = (double)p.x * q.y - (double)q.x * p.y;
                area += cross;
                cx += (p.x + q.x) * cross;
                cz += (p.y + q.y) * cross;
            }
            area *= 0.5;
            if (area <= MinArea) return false;

            centre = new Vector2((float)(cx / (6 * area)), (float)(cz / (6 * area)));
            return SeesEveryEdge(pts, ccw, centre.x, centre.y);
        }

        /// <summary>
        /// Height at (x, z) of the least-squares plane through the points. A plane fitted
        /// with an intercept passes through the points' mean, so at the centroid this is
        /// exactly the average height — the old fan's centre — and elsewhere a flat or
        /// evenly sloped ceiling stays flat or evenly sloped.
        /// </summary>
        private static float PlaneHeight(List<Vector3> pts, Vector3 mean, float x, float z)
        {
            double sxx = 0, sxz = 0, szz = 0, sxy = 0, szy = 0;
            foreach (var p in pts)
            {
                double dx = p.x - mean.x, dz = p.z - mean.z, dy = p.y - mean.y;
                sxx += dx * dx; sxz += dx * dz; szz += dz * dz;
                sxy += dx * dy; szy += dz * dy;
            }

            double det = sxx * szz - sxz * sxz;
            if (System.Math.Abs(det) < 1e-12) return mean.y;

            double slopeX = (sxy * szz - szy * sxz) / det;
            double slopeZ = (szy * sxx - sxy * sxz) / det;
            return (float)(mean.y + slopeX * (x - mean.x) + slopeZ * (z - mean.z));
        }

        // --- Ear clipping -----------------------------------------------------------------

        /// <summary>
        /// Triangulate a simple, positively wound polygon by cutting ears, always the one
        /// whose smallest angle is largest.
        /// </summary>
        private static void EarClip(List<Vector3> pts, List<int> ccw, List<int> tris)
        {
            Ears.Clear();
            Ears.AddRange(ccw);

            while (Ears.Count > 3)
            {
                int m = Ears.Count;
                int best = -1, fallback = -1;
                double bestScore = double.MinValue, fallbackTurn = double.MinValue;

                for (int k = 0; k < m; k++)
                {
                    int ia = Ears[(k + m - 1) % m], ib = Ears[k], ic = Ears[(k + 1) % m];
                    Vector3 a = pts[ia], b = pts[ib], c = pts[ic];

                    double turn = (b.x - a.x) * (double)(c.z - b.z) - (b.z - a.z) * (double)(c.x - b.x);
                    if (turn > fallbackTurn) { fallbackTurn = turn; fallback = k; }
                    if (Orient(a, b, c) <= 0) continue;   // reflex or straight: not an ear

                    bool empty = true;
                    for (int q = 0; q < m && empty; q++)
                    {
                        int iq = Ears[q];
                        if (iq == ia || iq == ib || iq == ic) continue;
                        if (InTriangle(pts[iq], a, b, c)) empty = false;
                    }
                    if (!empty) continue;

                    double score = MinAngle(a, b, c);
                    if (score > bestScore) { bestScore = score; best = k; }
                }

                // No ear within tolerance — only rounding can do that to a simple
                // polygon. Cut the most convex corner so the loop always ends; a corner
                // that does not turn at all is dropped without a (zero-area) triangle.
                if (best < 0)
                {
                    best = fallback;
                    if (fallbackTurn <= 0)
                    {
                        Ears.RemoveAt(best);
                        continue;
                    }
                }

                tris.Add(Ears[(best + m - 1) % m]);
                tris.Add(Ears[best]);
                tris.Add(Ears[(best + 1) % m]);
                Ears.RemoveAt(best);
            }

            if (Ears.Count == 3 && Orient(pts[Ears[0]], pts[Ears[1]], pts[Ears[2]]) > 0)
            {
                tris.Add(Ears[0]);
                tris.Add(Ears[1]);
                tris.Add(Ears[2]);
            }
        }

        /// <summary>Is p inside or on triangle abc (positively wound), in plan? On the
        /// boundary counts: a vertex lying on a would-be ear's diagonal blocks it.</summary>
        private static bool InTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c) =>
            Orient(a, b, p) >= 0 && Orient(b, c, p) >= 0 && Orient(c, a, p) >= 0;

        /// <summary>The smallest of the triangle's three angles, in plan (radians).</summary>
        private static double MinAngle(Vector3 a, Vector3 b, Vector3 c)
        {
            Vector2 A = new Vector2(a.x, a.z), B = new Vector2(b.x, b.z), C = new Vector2(c.x, c.z);
            float angA = Vector2.Angle(B - A, C - A);
            float angB = Vector2.Angle(A - B, C - B);
            return Mathf.Min(angA, Mathf.Min(angB, 180f - angA - angB)) * Mathf.Deg2Rad;
        }

        /// <summary>
        /// Build a DOUBLE-SIDED copy of a finished ceiling mesh, for the collider.
        ///
        /// WHY THE COLLIDER CANNOT SHARE THE RENDER MESH
        /// A non-convex MeshCollider is ONE-SIDED to queries, and this project runs with
        /// m_QueriesHitBackfaces = 0 (ProjectSettings/DynamicsManager.asset). A ceiling
        /// faces DOWN — that is the whole point of its winding — so a ray cast from a hand
        /// underneath it arrives at the BACK of every triangle and passes straight
        /// through. The panel renders perfectly and does not exist to Physics.Raycast.
        ///
        /// Observed exactly that way on-device: the only panel the ray would interact with
        /// was one that had come out inverted, and it worked BECAUSE it was inverted.
        /// The diagnostic read "aim -> nothing (mask=64, dist=20)" — a full-distance miss
        /// through a panel that was visibly right there.
        ///
        /// This is the same family as the floor's winding bug, where m_QueriesHitBackfaces
        /// = 0 was one of three things masking an inverted surface. There it was hiding a
        /// mistake; here the winding is correct and the collider simply has to carry both
        /// faces.
        ///
        /// Render face is left alone — flipping or double-siding the VISIBLE mesh would
        /// double its triangles for nothing, since the material already draws both sides
        /// (Render Face = Both).
        /// </summary>
        public static void BuildDoubleSided(Mesh into, Mesh from)
        {
            if (into == null || from == null) return;

            into.Clear();

            var verts = from.vertices;
            var tris = from.triangles;
            if (verts.Length == 0 || tris.Length == 0) return;

            // A STRAIGHT COPY — the source is already double-sided.
            //
            // Build() emits both facings now (see the header), so the triangles handed in
            // already cover the ray from below AND from above. Doubling them again would
            // give the cook 4n triangles for the geometry of n, with every surface present
            // twice: wasted cook time on the expensive operation of the whole feature, and
            // duplicate hits for anything that collects all of them.
            //
            // The positions are taken as they are; normals and UVs are deliberately not
            // copied, since a collider has no use for either.
            into.SetVertices(verts);
            into.SetTriangles(tris, 0, true);
            into.RecalculateBounds();
        }

        /// <summary>
        /// Copy <paramref name="ring"/> into <paramref name="into"/>, collapsing runs of
        /// coincident points, including the wrap-around from the last point back to the
        /// first.
        ///
        /// Deliberately a CHEAP neighbour test, not a full all-pairs merge: a ring is a
        /// closed walk, so coincident points are adjacent in it. Two points that land on
        /// each other from opposite sides of the ring are a touch, which Untangle treats
        /// as a crossing.
        /// </summary>
        private static void Dedupe(IReadOnlyList<Vector3> ring, List<Vector3> into)
        {
            const float MinSpacingSqr = MinSpacing * MinSpacing;

            for (int i = 0; i < ring.Count; i++)
            {
                if (into.Count > 0 && (ring[i] - into[into.Count - 1]).sqrMagnitude <= MinSpacingSqr)
                    continue;
                into.Add(ring[i]);
            }

            // The wrap-around pair: the last point may coincide with the first.
            while (into.Count > 1 && (into[into.Count - 1] - into[0]).sqrMagnitude <= MinSpacingSqr)
                into.RemoveAt(into.Count - 1);
        }
    }
}
