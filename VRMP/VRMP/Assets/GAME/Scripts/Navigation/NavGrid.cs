// NavGrid.cs
// The navigation data: a sparse set of points, keyed by grid cell, each carrying a real
// height, a traversal cost and a few flags.
//
// WHY THIS EXISTS AT ALL
// Unity's bake decided walkability by voxelising the room, and this project's geometry
// defeats that: 0.1 m walls only rasterise solid when they happen to align with the grid,
// and ceiling panels are double-sided sheets of zero thickness that enclose no volume. On
// top of which Unity exposes 6 of Recast's 15 parameters and not cell height — the one
// Recast provides specifically for precision in height tests. Here a raycast decides, and
// a ray cannot miss a thin wall.
//
// STRUCTURE OF ARRAYS, NOT Dictionary<NavCell, NavPoint>.
// The dictionary maps a cell to a SLOT; the payload lives in three parallel arrays. The
// renderer walks those arrays linearly every time the grid changes, and a dictionary of
// structs would make that a scattered walk over hash buckets. The dictionary is only ever
// used for lookup by key, which is what it is good at.
//
// THE STORED Y IS THE REAL HIT HEIGHT, not Y * cellSize.
// The Y index exists solely to separate layers — ground under a bridge from the deck
// above it. Everything that draws or measures uses the float. Quantising the height to
// the grid would throw away exactly the vertical precision this system was built to gain.
//
// NOT CHUNKED, DELIBERATELY, FOR NOW.
// A dictionary of dense 16³ chunks would cut per-point overhead from ~33 bytes to ~9 and
// give free render batching. It is the right end state and the wrong first version: it
// doubles the complexity of every traversal before anyone has answered "does 0.05 m even
// look different from 0.10 m in the headset?". Every caller goes through this class's
// API, so the backing store can be swapped later without touching anything above.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Navigation
{
    public sealed class NavGrid
    {
        /// <summary>
        /// Hard ceiling on stored points.
        ///
        /// Mirrors the limit the old WalkableSurfaceBuilder carried, and for the same
        /// reason: the ground storey seeds at 60x60 m, so an unbounded fill over the
        /// default slab is 1.4 million columns at 0.05 m. Failing loudly beats running a
        /// headset out of memory.
        /// </summary>
        public const int MaxPoints = 400_000;

        private readonly Dictionary<NavCell, int> _index;

        private float[] _y;
        private float[] _cost;
        private NavPointFlags[] _flags;
        private NavCell[] _cells;      // slot -> cell, for linear walks and compaction
        private int _count;

        /// <summary>
        /// Bumped on every mutation. The renderer compares it rather than diffing the
        /// grid, so an unchanged grid costs nothing per frame.
        /// </summary>
        public int Version { get; private set; }

        /// <summary>Cell size this grid was built at, in metres. Stored rather than
        /// assumed because a save can be loaded at a different setting.</summary>
        public float CellSize { get; private set; }

        public int Count => _count;

        /// <summary>Slot-indexed views for the renderer and the codec. Valid for
        /// [0, Count). Do not hold across a mutation.</summary>
        public IReadOnlyList<NavCell> Cells => _cells;

        public NavGrid(float cellSize, int capacity = 4096)
        {
            CellSize = Mathf.Max(0.01f, cellSize);

            _index = new Dictionary<NavCell, int>(capacity, NavCell.EqualityComparer);
            _y = new float[capacity];
            _cost = new float[capacity];
            _flags = new NavPointFlags[capacity];
            _cells = new NavCell[capacity];
        }

        // --- Reading --------------------------------------------------------------------

        public bool Contains(NavCell cell) => _index.ContainsKey(cell);

        /// <summary>
        /// Fresh copies of the raw slot arrays, for a worker thread (NavPathWorker).
        ///
        /// ⚠ COPIES, NOT VIEWS. The grid is mutated on the main thread; handing a worker the
        /// live arrays would let it read a point mid-removal (swap-with-last). A plain
        /// Array.Copy of 40k points is a fraction of a millisecond, once per settled edit.
        /// </summary>
        public void Snapshot(out NavCell[] cells, out float[] y, out float[] cost, out NavPointFlags[] flags)
        {
            int n = _count;
            cells = new NavCell[n];
            y = new float[n];
            cost = new float[n];
            flags = new NavPointFlags[n];

            System.Array.Copy(_cells, cells, n);
            System.Array.Copy(_y, y, n);
            System.Array.Copy(_cost, cost, n);
            System.Array.Copy(_flags, flags, n);
        }

        public bool TryGet(NavCell cell, out float y, out float cost, out NavPointFlags flags)
        {
            if (_index.TryGetValue(cell, out int slot))
            {
                y = _y[slot];
                cost = _cost[slot];
                flags = _flags[slot];
                return true;
            }

            y = 0f;
            cost = 1f;
            flags = NavPointFlags.None;
            return false;
        }

        public float GetY(int slot) => _y[slot];
        public float GetCost(int slot) => _cost[slot];
        public NavPointFlags GetFlags(int slot) => _flags[slot];
        public NavCell GetCell(int slot) => _cells[slot];

        public bool TryGetSlot(NavCell cell, out int slot) => _index.TryGetValue(cell, out slot);

        // --- Writing --------------------------------------------------------------------

        /// <summary>
        /// Create or overwrite a point. Returns false only when the grid is full.
        ///
        /// Passable is NOT set here — it is derived by RecomputePassability once the
        /// point's neighbours exist. Setting it optimistically at creation would light up
        /// every isolated speck the moment a ray found it.
        /// </summary>
        public bool Set(NavCell cell, float y, float cost, NavPointFlags flags)
        {
            if (_index.TryGetValue(cell, out int slot))
            {
                _y[slot] = y;
                _cost[slot] = cost;
                _flags[slot] = flags;
                Version++;
                return true;
            }

            if (_count >= MaxPoints) return false;

            if (_count == _y.Length) Grow();

            slot = _count++;
            _index[cell] = slot;
            _cells[slot] = cell;
            _y[slot] = y;
            _cost[slot] = cost;
            _flags[slot] = flags;

            _boundsDirty = true;
            Version++;
            return true;
        }

        public void SetCost(NavCell cell, float cost)
        {
            if (!_index.TryGetValue(cell, out int slot)) return;
            _cost[slot] = cost;
            Version++;
        }

        public void SetFlag(NavCell cell, NavPointFlags flag, bool on)
        {
            if (!_index.TryGetValue(cell, out int slot)) return;

            var next = on ? _flags[slot] | flag : _flags[slot] & ~flag;
            if (next == _flags[slot]) return;

            _flags[slot] = next;
            Version++;
        }

        /// <summary>
        /// Remove a point.
        ///
        /// SWAP-WITH-LAST, so the arrays stay dense and the renderer can walk [0, Count)
        /// without holes. The moved point's dictionary entry is repointed — forgetting
        /// that is the classic bug in this pattern and it corrupts lookups silently.
        /// </summary>
        public bool Remove(NavCell cell)
        {
            if (!_index.TryGetValue(cell, out int slot)) return false;

            int last = _count - 1;

            if (slot != last)
            {
                _y[slot] = _y[last];
                _cost[slot] = _cost[last];
                _flags[slot] = _flags[last];
                _cells[slot] = _cells[last];
                _index[_cells[slot]] = slot;
            }

            _index.Remove(cell);
            _count = last;

            _boundsDirty = true;
            Version++;
            return true;
        }

        /// <summary>
        /// Drop every point still marked impassable. Returns how many went.
        ///
        /// For the bake that runs when navigation mode closes: an impassable point is a
        /// record of where a ray found something unwalkable, which is worth seeing while
        /// painting and is pure cost afterwards — A* pays to visit and reject each one,
        /// and the overlay pays to draw it.
        ///
        /// ⚠ SWEPT BACKWARDS, BECAUSE Remove SWAPS WITH THE LAST ELEMENT. Going forwards,
        /// removing slot i moves a never-examined point INTO slot i, and the loop then
        /// steps past it — so roughly half the impassable points would survive, which
        /// would look like the bake simply being unreliable. Going backwards, whatever is
        /// swapped in comes from an index already passed.
        ///
        /// ⚠ CALLERS MUST RECOMPUTE PASSABILITY AFTERWARDS: a survivor's neighbour count
        /// may have depended on a point that just went.
        /// </summary>
        public int RemoveImpassable()
        {
            int removed = 0;

            for (int i = _count - 1; i >= 0; i--)
            {
                if ((_flags[i] & NavPointFlags.Passable) != 0) continue;
                if (Remove(_cells[i])) removed++;
            }

            return removed;
        }

        public void Clear()
        {
            _index.Clear();
            _count = 0;
            _boundsDirty = true;
            Version++;
        }

        private void Grow()
        {
            int next = Mathf.Min(_y.Length * 2, MaxPoints);

            System.Array.Resize(ref _y, next);
            System.Array.Resize(ref _cost, next);
            System.Array.Resize(ref _flags, next);
            System.Array.Resize(ref _cells, next);
        }

        // --- Layers ---------------------------------------------------------------------

        /// <summary>
        /// Find the point in this XZ column whose height is nearest to <paramref name="y"/>,
        /// within <paramref name="tolerance"/>.
        ///
        /// ⚠ NEAREST HEIGHT, NOT NEAREST LAYER INDEX. The Y index a point ended up with
        /// depends on where its surface happened to fall, so the "second" layer in one
        /// column can be the ground while in its neighbour it is a bridge deck. Matching
        /// by index stitches a bridge to a floor — the exact bug this grid was built to
        /// avoid, and the one the old WalkableSurfaceBuilder documented before it.
        ///
        /// Scans a Y index window rather than every layer: at 0.10 m cells and a 0.2 m
        /// step that is ±2 probes, which is cheaper than enumerating a column.
        /// </summary>
        public bool TryFindNearestLayer(int x, int z, float y, float tolerance, out NavCell found, out float foundY)
        {
            found = default;
            foundY = 0f;

            int centre = Mathf.FloorToInt(y / CellSize);
            int span = Mathf.Max(1, Mathf.CeilToInt(tolerance / CellSize) + 1);

            float best = float.MaxValue;
            bool any = false;

            for (int dy = -span; dy <= span; dy++)
            {
                var candidate = new NavCell(x, centre + dy, z);
                if (!_index.TryGetValue(candidate, out int slot)) continue;

                float d = Mathf.Abs(_y[slot] - y);
                if (d > tolerance || d >= best) continue;

                best = d;
                found = candidate;
                foundY = _y[slot];
                any = true;
            }

            return any;
        }

        // --- Passability ----------------------------------------------------------------

        /// <summary>
        /// The four XZ directions passability is judged on.
        ///
        /// FOUR, NOT EIGHT — and the flood fill uses eight. Two different questions: the
        /// fill asks "where else might there be ground", where diagonals spread faster and
        /// match how something moves; passability asks "is this part of a continuous
        /// surface", and a diagonal height difference is not a step anything takes.
        /// </summary>
        private static readonly int[] NeighbourDX = { 1, -1, 0, 0 };
        private static readonly int[] NeighbourDZ = { 0, 0, 1, -1 };

        /// <summary>
        /// Recompute one point's Passable flag from its four neighbours.
        ///
        /// A point is passable when at least <paramref name="minNeighbours"/> of them sit
        /// within <paramref name="maxStep"/> of it. Zero neighbours is an isolated speck on
        /// a step nose; one is a dead-end spur. Two is the minimum that means "part of a
        /// surface", which is the same judgement the old min-region-area filter made, only
        /// local and exact instead of statistical.
        /// </summary>
        public void RecomputePassability(NavCell cell, float maxStep, int minNeighbours)
        {
            if (!_index.TryGetValue(cell, out int slot)) return;

            float y = _y[slot];
            int walkable = 0;

            for (int i = 0; i < 4; i++)
            {
                if (TryFindNearestLayer(cell.X + NeighbourDX[i], cell.Z + NeighbourDZ[i],
                                        y, maxStep, out _, out float ny)
                    && Mathf.Abs(ny - y) <= maxStep)
                    walkable++;
            }

            bool passable = walkable >= minNeighbours;
            var next = passable ? _flags[slot] | NavPointFlags.Passable
                                : _flags[slot] & ~NavPointFlags.Passable;

            if (next == _flags[slot]) return;

            _flags[slot] = next;
            Version++;
        }

        /// <summary>
        /// Recompute every point.
        ///
        /// The ONLY legitimate global pass, and it belongs to loading: a brush stroke must
        /// only ever recompute the points it touched plus their one-ring, because a global
        /// pass here is hundreds of thousands of points times sixteen lookups and would
        /// drop the frame.
        /// </summary>
        public void RecomputePassabilityAll(float maxStep, int minNeighbours)
        {
            for (int slot = 0; slot < _count; slot++)
                RecomputePassability(_cells[slot], maxStep, minNeighbours);
        }

        /// <summary>
        /// Find this point's connected neighbours, for drawing the links between them.
        ///
        /// ONLY TWO OF THE FOUR DIRECTIONS (+X and +Z). Every link would otherwise be
        /// found twice — once from each end — and drawn twice, doubling the geometry for
        /// an identical picture. Walking only the positive directions visits each link
        /// exactly once, and the ones pointing the other way are found by the neighbour
        /// that owns them.
        ///
        /// A link exists when both ends are passable AND within a step of each other.
        /// That is deliberately the same test RecomputePassability uses, so what is drawn
        /// is exactly what the data says rather than a second opinion about it — the two
        /// disagreeing is the class of bug that cost this feature several device builds.
        /// </summary>
        public int GetLinks(int slot, float maxStep, NavCell[] into)
        {
            if (slot < 0 || slot >= _count || into == null) return 0;

            var cell = _cells[slot];

            // Impassable points have no links: drawing them would imply a connection the
            // data explicitly denies.
            if ((_flags[slot] & NavPointFlags.Passable) == 0) return 0;

            float y = _y[slot];
            int written = 0;

            // +X and +Z only — see the summary.
            for (int i = 0; i < 2 && written < into.Length; i++)
            {
                int nx = cell.X + (i == 0 ? 1 : 0);
                int nz = cell.Z + (i == 0 ? 0 : 1);

                if (!TryFindNearestLayer(nx, nz, y, maxStep, out var found, out float ny))
                    continue;

                if (Mathf.Abs(ny - y) > maxStep) continue;

                // The far end must be passable too, or the link claims a connection into
                // somewhere nothing can stand.
                if (!_index.TryGetValue(found, out int farSlot)) continue;
                if ((_flags[farSlot] & NavPointFlags.Passable) == 0) continue;

                into[written++] = found;
            }

            return written;
        }

        /// <summary>
        /// Every cell reachable in one step from this one, in ALL FOUR directions.
        ///
        /// ⚠ NOT GetLinks. That one returns +X and +Z only, because it exists for the
        /// renderer: an undirected edge drawn from both ends would be drawn twice. Walking
        /// those links would let something move only up and to the right — so pathfinding
        /// needs its own query, and conflating the two would be a bug that looks like the
        /// navmesh being wrong rather than the traversal being wrong.
        ///
        /// Same rules as GetLinks otherwise: both ends must be passable, and the far end is
        /// found by NEAREST HEIGHT rather than by layer index, because layer order is the
        /// order rays came back in — layer 2 here can be ground while layer 2 next door is
        /// a bridge.
        /// </summary>
        /// <returns>How many were written into <paramref name="into"/>.</returns>
        public int GetNeighbours(int slot, float maxStep, NavCell[] into)
        {
            if (slot < 0 || slot >= _count || into == null) return 0;
            if ((_flags[slot] & NavPointFlags.Passable) == 0) return 0;

            var cell = _cells[slot];
            float y = _y[slot];
            int written = 0;

            for (int i = 0; i < 4 && written < into.Length; i++)
            {
                int nx = cell.X + NeighbourDX[i];
                int nz = cell.Z + NeighbourDZ[i];

                if (!TryFindNearestLayer(nx, nz, y, maxStep, out var found, out float ny))
                    continue;

                if (Mathf.Abs(ny - y) > maxStep) continue;

                if (!_index.TryGetValue(found, out int farSlot)) continue;
                if ((_flags[farSlot] & NavPointFlags.Passable) == 0) continue;

                into[written++] = found;
            }

            return written;
        }

        /// <summary>
        /// The passable point nearest to a world position, or false when the grid has
        /// nothing usable within <paramref name="maxRadiusCells"/>.
        ///
        /// Searched as expanding square rings so the first hit IS the nearest — and it
        /// stops at the ring that found something rather than scanning the whole grid,
        /// which matters because this runs for every agent spawn and every repath.
        ///
        /// Needed because nothing in the game sits exactly on a grid point: a spawner is
        /// placed by hand and a nexus can be dragged mid-game.
        /// </summary>
        public bool TryFindNearest(Vector3 world, int maxRadiusCells, float heightTolerance,
                                   out NavCell found, out float foundY)
        {
            found = default;
            foundY = 0f;

            int cx = Mathf.FloorToInt(world.x / CellSize);
            int cz = Mathf.FloorToInt(world.z / CellSize);

            for (int r = 0; r <= maxRadiusCells; r++)
            {
                bool any = false;
                float best = float.MaxValue;

                for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                {
                    // Only the RING at radius r, not the filled square: the inner cells
                    // were already tested by earlier iterations.
                    if (r > 0 && Mathf.Abs(dx) != r && Mathf.Abs(dz) != r) continue;

                    if (!TryFindNearestLayer(cx + dx, cz + dz, world.y, heightTolerance,
                                             out var candidate, out float cy))
                        continue;

                    if (!_index.TryGetValue(candidate, out int slot)) continue;
                    if ((_flags[slot] & NavPointFlags.Passable) == 0) continue;

                    // Ties within a ring are broken by true 3D distance, so a point one
                    // cell away but two metres up loses to one further out but level.
                    float ddx = (candidate.X + 0.5f) * CellSize - world.x;
                    float ddz = (candidate.Z + 0.5f) * CellSize - world.z;
                    float ddy = cy - world.y;
                    float d = ddx * ddx + ddy * ddy + ddz * ddz;

                    if (d >= best) continue;

                    best = d;
                    found = candidate;
                    foundY = cy;
                    any = true;
                }

                if (any) return true;
            }

            return false;
        }

        /// <summary>
        /// The first point the ray passes within <paramref name="tolerance"/> of
        /// (vertically, in that point's column), up to <paramref name="maxDistance"/>.
        ///
        /// ⚠ AIMING AT THE GRID ITSELF, NOT AT PHYSICS. Points outlive the surface they
        /// were painted on: delete a table and its points hang in the air, where a physics
        /// ray passes straight through them to the floor (wrong height) or hits nothing
        /// at all. Without this the eraser could not reach them — only "clear all" could.
        ///
        /// Marches at half a cell, so a steep ray cannot step over a point: per step it
        /// moves at most half a cell vertically, well inside the tolerance callers pass.
        /// Each step is one TryFindNearestLayer, i.e. a short Y-index window of lookups.
        /// </summary>
        public bool TryPickAlongRay(Vector3 origin, Vector3 direction, float maxDistance,
                                    float tolerance, out Vector3 point)
        {
            point = default;
            if (_count == 0 || maxDistance <= 0f) return false;

            var dir = direction.normalized;
            float step = Mathf.Max(CellSize * 0.5f, 0.03f);

            for (float t = 0f; t <= maxDistance; t += step)
            {
                var p = origin + dir * t;
                int x = Mathf.FloorToInt(p.x / CellSize);
                int z = Mathf.FloorToInt(p.z / CellSize);

                if (!TryFindNearestLayer(x, z, p.y, tolerance, out var cell, out float y)) continue;

                point = WorldOf(cell, y);
                return true;
            }

            return false;
        }

        /// <summary>The world-space centre of a cell, at its recorded surface height.</summary>
        public Vector3 WorldOf(NavCell cell, float y) =>
            new((cell.X + 0.5f) * CellSize, y, (cell.Z + 0.5f) * CellSize);

        /// <summary>
        /// Add a cell and its four neighbours to a dirty set.
        ///
        /// Creating or removing a point changes ITS passability and its neighbours' — a
        /// lone speck becomes passable once the brush fills in around it, and erasing can
        /// strand the points that were leaning on what was removed. Callers collect the
        /// whole stroke's dirty set and recompute once, rather than per dab.
        /// </summary>
        public static void AddDirtyRing(NavCell cell, HashSet<NavCell> into)
        {
            into.Add(cell);

            for (int i = 0; i < 4; i++)
                into.Add(new NavCell(cell.X + NeighbourDX[i], cell.Y, cell.Z + NeighbourDZ[i]));
        }

        // --- Bounds ---------------------------------------------------------------------

        private Bounds _bounds;
        private bool _boundsDirty = true;

        /// <summary>
        /// World bounds of every point.
        ///
        /// Needed by the renderer: DrawMeshInstancedProcedural takes a bounds and culls
        /// against it, so one that does not enclose the grid makes it vanish at certain
        /// head angles — which reads as a flickering render bug rather than a wrong number.
        ///
        /// Recomputed lazily because removal can only shrink it and tracking that
        /// incrementally is not worth the bookkeeping.
        /// </summary>
        public Bounds Bounds
        {
            get
            {
                if (!_boundsDirty) return _bounds;
                _boundsDirty = false;

                if (_count == 0)
                {
                    _bounds = new Bounds(Vector3.zero, Vector3.one);
                    return _bounds;
                }

                var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                var max = new Vector3(float.MinValue, float.MinValue, float.MinValue);

                for (int slot = 0; slot < _count; slot++)
                {
                    var c = _cells[slot];
                    float x = c.X * CellSize;
                    float z = c.Z * CellSize;
                    float y = _y[slot];

                    if (x < min.x) min.x = x;
                    if (y < min.y) min.y = y;
                    if (z < min.z) min.z = z;
                    if (x > max.x) max.x = x;
                    if (y > max.y) max.y = y;
                    if (z > max.z) max.z = z;
                }

                // Padded by a cell so points on the rim are not exactly on the boundary.
                _bounds = new Bounds();
                _bounds.SetMinMax(min - Vector3.one * CellSize, max + Vector3.one * CellSize);
                return _bounds;
            }
        }

        /// <summary>
        /// Adopt a different cell size, discarding everything.
        ///
        /// Used when a save was written at another resolution: re-gridding is lossy and
        /// slow, so the honest move is to load at the size the file was written with.
        /// </summary>
        public void ResetTo(float cellSize)
        {
            Clear();
            CellSize = Mathf.Max(0.01f, cellSize);
        }
    }
}
