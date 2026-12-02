// AirGrid.cs
// The flying-navigation data: XZ columns of free air, each node a vertical gap
// [floor, ceiling], with a passage band stored on every link to a neighbour.
//
// WHY COLUMNS, NOT VOXELS
// A voxel volume is the textbook answer and the wrong one here: it cannot be edited by
// hand (the player paints on surfaces, and a volume has no surface to paint), and its
// size is cubic. A column per XZ cell is the ground grid's shape plus one number — the
// ceiling — so the same brush and the same fill work, and the cost stays quadratic.
//
// WHAT A COLUMN CANNOT SAY, A LINK DOES.
// "Room on one side, street on the other" is two columns with a wall between them. The
// columns overlap vertically from floor to ceiling, but the only place a flyer can actually
// cross is the window. So each link carries its own BAND [lo, hi] — the heights at which
// the crossing is clear — measured by AirSampler.ProbeLink. For an open room the band is
// the whole overlap; for a window it is sill to lintel. The flyer flies inside the band
// while it crosses, which is all "flies through the window" needs.
//
// LINKS ARE STORED ON BOTH ENDS, written symmetrically, so a neighbour query never has to
// search the column next door for whoever owns the link. A node may hold SEVERAL links in
// one direction — one per gap next door it can reach (under a bridge and over it) — kept as
// a chain in a shared pool; see the Links section. The save stores +X and +Z only and
// mirrors them back on load.
//
// THE NEIGHBOUR AT THE OTHER END IS FOUND BY ALTITUDE, not stored: the band's midpoint lies
// inside both nodes' gaps by construction (a band is a subset of the overlap), and gaps in
// one column never overlap each other, so "the node in that column containing this height"
// is unambiguous. Storing a slot instead would be stale after every swap-with-last removal.
//
// ⚠ A COLUMN INDEX IS KEPT, unlike NavGrid. Ground layers sit within a step of each other
// and a ±2 Y-index window finds them; air gaps in one column are metres apart (under the
// roof, over the roof), so the Y index cannot be guessed from a height. A per-column linked
// list over slots answers "which nodes are in this column" in one or two hops.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Navigation
{
    public sealed class AirGrid
    {
        /// <summary>Hard ceiling on nodes — the same failure-loudly guard as NavGrid.</summary>
        public const int MaxPoints = 400_000;

        /// <summary>Link directions. Opposite(d) is d ^ 1.</summary>
        public const int PosX = 0, NegX = 1, PosZ = 2, NegZ = 3;

        public static readonly int[] DirX = { 1, -1, 0, 0 };
        public static readonly int[] DirZ = { 0, 0, 1, -1 };

        public static int Opposite(int dir) => dir ^ 1;

        private readonly Dictionary<NavCell, int> _index;
        private readonly Dictionary<NavCell, int> _columnHead;

        private float[] _floor;
        private float[] _ceil;
        private float[] _cost;
        private AirPointFlags[] _flags;
        private NavCell[] _cells;
        private int[] _nextInColumn;

        // Link chains: a head per slot and direction at slot * 4 + dir (-1 = no link), the
        // entries in a pool with a free list. See the Links section.
        private int[] _linkHead;
        private float[] _poolLo;
        private float[] _poolHi;
        private int[] _poolNext;
        private int _poolCount;
        private int _poolFree = -1;

        private int _count;

        /// <summary>Bumped on every mutation; the renderer and the flow fields compare it.</summary>
        public int Version { get; private set; }

        public float CellSize { get; private set; }

        public int Count => _count;

        public AirGrid(float cellSize, int capacity = 4096)
        {
            CellSize = Mathf.Max(0.01f, cellSize);

            _index = new Dictionary<NavCell, int>(capacity, NavCell.EqualityComparer);
            _columnHead = new Dictionary<NavCell, int>(capacity, NavCell.EqualityComparer);

            Allocate(capacity);
        }

        private void Allocate(int capacity)
        {
            _floor = new float[capacity];
            _ceil = new float[capacity];
            _cost = new float[capacity];
            _flags = new AirPointFlags[capacity];
            _cells = new NavCell[capacity];
            _nextInColumn = new int[capacity];
            _linkHead = new int[capacity * 4];
            _poolLo = new float[capacity * 2];
            _poolHi = new float[capacity * 2];
            _poolNext = new int[capacity * 2];
        }

        // --- Keys -----------------------------------------------------------------------

        /// <summary>
        /// The key of the gap whose floor is at <paramref name="floorY"/>. The Y index only
        /// separates gaps in one column — see NavCell — so it comes from the floor, which is
        /// the one height a gap is guaranteed to own alone.
        /// </summary>
        public NavCell KeyFor(int x, int z, float floorY) =>
            new(x, Mathf.FloorToInt(floorY / CellSize), z);

        private static NavCell ColumnKey(int x, int z) => new(x, 0, z);

        // --- Reading --------------------------------------------------------------------

        public bool Contains(NavCell cell) => _index.ContainsKey(cell);
        public bool TryGetSlot(NavCell cell, out int slot) => _index.TryGetValue(cell, out slot);

        public NavCell GetCell(int slot) => _cells[slot];
        public float GetFloor(int slot) => _floor[slot];
        public float GetCeil(int slot) => _ceil[slot];
        public float GetCost(int slot) => _cost[slot];
        public AirPointFlags GetFlags(int slot) => _flags[slot];

        public bool IsPassable(int slot) => (_flags[slot] & AirPointFlags.Passable) != 0;

        /// <summary>The world-space centre of a node's column at a given height.</summary>
        public Vector3 WorldOf(int slot, float y)
        {
            var c = _cells[slot];
            return new Vector3((c.X + 0.5f) * CellSize, y, (c.Z + 0.5f) * CellSize);
        }

        /// <summary>First slot in a column, or -1. Walk on with NextInColumn.</summary>
        public int ColumnHead(int x, int z) =>
            _columnHead.TryGetValue(ColumnKey(x, z), out int s) ? s : -1;

        public int NextInColumn(int slot) => _nextInColumn[slot];

        /// <summary>
        /// The node in column (x, z) whose gap contains <paramref name="y"/>, widened by
        /// <paramref name="tolerance"/>. When several qualify under the tolerance, the one
        /// whose gap is nearest wins — a strict containment beats a near miss.
        /// </summary>
        public bool TryFindByAltitude(int x, int z, float y, float tolerance, out int found)
        {
            found = -1;
            float best = float.MaxValue;

            for (int s = ColumnHead(x, z); s >= 0; s = _nextInColumn[s])
            {
                float d = y < _floor[s] ? _floor[s] - y : y > _ceil[s] ? y - _ceil[s] : 0f;
                if (d > tolerance || d >= best) continue;

                best = d;
                found = s;
            }

            return found >= 0;
        }

        // How close to a gap's cap an aim counts as standing ON that cap. Covers the float
        // noise of a hit on a zero-thickness sheet.
        private const float CapEpsilon = 0.01f;

        /// <summary>
        /// How well the gap [<paramref name="floor"/>, <paramref name="ceil"/>] matches a brush
        /// aimed at <paramref name="aimY"/>. Lower is better; +∞ means "not this gap".
        ///
        /// ⚠ NOT TryFindByAltitude, AND THAT WAS THE SECOND-FLOOR BUG. The player aims at a
        /// SURFACE, and a surface is the cap between two gaps: the slab's top is the floor of
        /// the gap above AND (for a zero-thickness ceiling sheet, exactly; for a thin slab,
        /// within its 0.35 tolerance) the ceiling of the gap below. "Inside the gap, widened by
        /// a tolerance" matched both, and a tie went to whichever node sat first in the column
        /// list. So painting the second floor recoloured the first floor's node and returned
        /// before ever creating one upstairs — the old grid swallowed the new — the eraser
        /// removed the first floor from upstairs, and the hover posts stood downstairs.
        ///
        /// The side of the surface decides, and only the hit normal knows it (a sheet has the
        /// same height from above and below):
        ///   floor or wall (<paramref name="ceilingSide"/> false) — the gap that STARTS at the
        ///     aim or contains it; a gap the aim sits on top of (aim at or above its ceiling)
        ///     never matches. Nearest floor wins.
        ///   ceiling from below (true) — mirrored: the gap that ENDS at the aim. Nearest
        ///     ceiling wins.
        /// <paramref name="tolerance"/> only reaches outward from the gap — below its floor,
        /// or above its ceiling — never across the cap into the neighbour.
        /// </summary>
        public static float AimScore(float floor, float ceil, float aimY, bool ceilingSide, float tolerance)
        {
            if (!ceilingSide)
            {
                if (aimY >= ceil - CapEpsilon) return float.PositiveInfinity;
                if (aimY < floor - tolerance) return float.PositiveInfinity;
                return Mathf.Abs(aimY - floor);
            }

            if (aimY <= floor + CapEpsilon) return float.PositiveInfinity;
            if (aimY > ceil + tolerance) return float.PositiveInfinity;
            return Mathf.Abs(ceil - aimY);
        }

        /// <summary>
        /// The node in column (x, z) the brush is aimed at — see AimScore. The brush, the
        /// eraser and the hover posts all use this, so what lights up is what gets painted.
        /// </summary>
        public bool TryFindAimed(int x, int z, float aimY, bool ceilingSide, float tolerance, out int found)
        {
            found = -1;
            float best = float.PositiveInfinity;

            for (int s = ColumnHead(x, z); s >= 0; s = _nextInColumn[s])
            {
                float d = AimScore(_floor[s], _ceil[s], aimY, ceilingSide, tolerance);
                if (d >= best) continue;

                best = d;
                found = s;
            }

            return found >= 0;
        }

        /// <summary>
        /// The first node whose FLOOR the ray passes within <paramref name="tolerance"/> of,
        /// up to <paramref name="maxDistance"/>. Returns that node's point at its floor —
        /// where AirNavOverlay draws it.
        ///
        /// The air twin of NavGrid.TryPickAlongRay, for the same reason: nodes outlive the
        /// surface their gap stood on, and a physics ray cannot aim at them.
        ///
        /// ⚠ FLOOR, NOT TryFindByAltitude. That one matches any height INSIDE a gap, and
        /// a gap is the whole air of a room — every ray would "hit" the first column it
        /// entered.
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

                int best = -1;
                float bestD = float.MaxValue;
                for (int s = ColumnHead(x, z); s >= 0; s = _nextInColumn[s])
                {
                    float d = Mathf.Abs(_floor[s] - p.y);
                    if (d > tolerance || d >= bestD) continue;
                    bestD = d;
                    best = s;
                }

                if (best < 0) continue;

                point = WorldOf(best, _floor[best]);
                return true;
            }

            return false;
        }

        // --- Writing --------------------------------------------------------------------

        /// <summary>
        /// Create or overwrite a node. Returns false only when the grid is full.
        ///
        /// ⚠ CHANGING AN EXISTING NODE'S GAP DROPS ITS LINKS. A band was measured against
        /// the old gap; keeping it would let the far end resolve to the wrong node by
        /// altitude. Callers re-probe afterwards.
        /// </summary>
        public bool Set(NavCell cell, float floor, float ceil, float cost, AirPointFlags flags)
        {
            if (_index.TryGetValue(cell, out int slot))
            {
                if (!Mathf.Approximately(_floor[slot], floor) || !Mathf.Approximately(_ceil[slot], ceil))
                    ClearLinks(slot);

                _floor[slot] = floor;
                _ceil[slot] = ceil;
                _cost[slot] = cost;
                _flags[slot] = flags;
                _boundsDirty = true;
                Version++;
                return true;
            }

            if (_count >= MaxPoints) return false;
            if (_count == _floor.Length) Grow();

            slot = _count++;
            _index[cell] = slot;
            _cells[slot] = cell;
            _floor[slot] = floor;
            _ceil[slot] = ceil;
            _cost[slot] = cost;
            _flags[slot] = flags;

            for (int d = 0; d < 4; d++) _linkHead[slot * 4 + d] = -1;

            // Push onto the front of its column's list.
            var col = ColumnKey(cell.X, cell.Z);
            _nextInColumn[slot] = _columnHead.TryGetValue(col, out int head) ? head : -1;
            _columnHead[col] = slot;

            _boundsDirty = true;
            Version++;
            return true;
        }

        public void SetCost(int slot, float cost)
        {
            if (Mathf.Approximately(_cost[slot], cost)) return;
            _cost[slot] = cost;
            Version++;
        }

        public void SetFlags(int slot, AirPointFlags flags)
        {
            if (_flags[slot] == flags) return;
            _flags[slot] = flags;
            Version++;
        }

        /// <summary>
        /// Remove a node, dropping its links at BOTH ends first so no neighbour keeps a band
        /// pointing at a gap that is gone.
        ///
        /// Swap-with-last, as NavGrid. Two lists need repointing for the moved slot: the
        /// dictionary entry and whichever column-list entry pointed at the old last index.
        /// </summary>
        public bool Remove(NavCell cell)
        {
            if (!_index.TryGetValue(cell, out int slot)) return false;

            ClearLinks(slot);
            UnlinkFromColumn(slot);

            int last = _count - 1;

            if (slot != last)
            {
                _floor[slot] = _floor[last];
                _ceil[slot] = _ceil[last];
                _cost[slot] = _cost[last];
                _flags[slot] = _flags[last];
                _cells[slot] = _cells[last];
                _nextInColumn[slot] = _nextInColumn[last];

                // The moved node's chains move with it; their far ends find it by altitude.
                for (int d = 0; d < 4; d++) _linkHead[slot * 4 + d] = _linkHead[last * 4 + d];

                _index[_cells[slot]] = slot;
                RepointInColumn(_cells[slot], last, slot);
            }

            _index.Remove(cell);
            _count = last;

            _boundsDirty = true;
            Version++;
            return true;
        }

        private void UnlinkFromColumn(int slot)
        {
            var c = _cells[slot];
            var col = ColumnKey(c.X, c.Z);

            if (!_columnHead.TryGetValue(col, out int head)) return;

            if (head == slot)
            {
                int next = _nextInColumn[slot];
                if (next >= 0) _columnHead[col] = next;
                else _columnHead.Remove(col);
                return;
            }

            for (int s = head; s >= 0; s = _nextInColumn[s])
            {
                if (_nextInColumn[s] != slot) continue;
                _nextInColumn[s] = _nextInColumn[slot];
                return;
            }
        }

        private void RepointInColumn(NavCell cell, int from, int to)
        {
            var col = ColumnKey(cell.X, cell.Z);
            if (!_columnHead.TryGetValue(col, out int head)) return;

            if (head == from)
            {
                _columnHead[col] = to;
                return;
            }

            for (int s = head; s >= 0; s = _nextInColumn[s])
            {
                if (_nextInColumn[s] != from) continue;
                _nextInColumn[s] = to;
                return;
            }
        }

        public void Clear()
        {
            _index.Clear();
            _columnHead.Clear();
            _count = 0;
            _poolCount = 0;
            _poolFree = -1;
            _boundsDirty = true;
            Version++;
        }

        public void ResetTo(float cellSize)
        {
            Clear();
            CellSize = Mathf.Max(0.01f, cellSize);
        }

        private void Grow()
        {
            int next = Mathf.Min(_floor.Length * 2, MaxPoints);

            System.Array.Resize(ref _floor, next);
            System.Array.Resize(ref _ceil, next);
            System.Array.Resize(ref _cost, next);
            System.Array.Resize(ref _flags, next);
            System.Array.Resize(ref _cells, next);
            System.Array.Resize(ref _nextInColumn, next);
            System.Array.Resize(ref _linkHead, next * 4);
        }

        // --- Links ----------------------------------------------------------------------
        //
        // A CHAIN PER SLOT AND DIRECTION, in one shared pool. Most nodes hold one link a side,
        // but the column next door can offer several gaps reachable from here — under a
        // bridge AND over it, the room under a roof AND the air above it — and each is a real
        // way through. The first version kept one band a side, so the second link had to
        // evict the first, and the eviction had to pick a winner: that is how a drone came to
        // dive under a 0.8 m table it could have flown over, with no grid on the table at all.
        //
        // Entries hold only the band; the far node is still found by altitude, so a
        // swap-with-last removal still only copies the four chain heads.

        /// <summary>Most links any one slot can hold in practice — size neighbour buffers
        /// with this. GetNeighbours stops at the buffer's length either way.</summary>
        public const int MaxNeighbours = 16;

        public bool HasLink(int slot, int dir) => _linkHead[slot * 4 + dir] >= 0;

        /// <summary>The first link of a slot in a direction (a pool handle), or -1. Walk on
        /// with NextLink; read with TryGetLink.</summary>
        public int FirstLink(int slot, int dir) => _linkHead[slot * 4 + dir];

        public int NextLink(int link) => _poolNext[link];

        /// <summary>
        /// Read one link: its band and the node at the far end. False when the far end has
        /// gone (which a correct grid never produces, but a reader must not trust that).
        /// </summary>
        public bool TryGetLink(int slot, int dir, int link, out float lo, out float hi, out int far)
        {
            lo = _poolLo[link];
            hi = _poolHi[link];

            var c = _cells[slot];
            return TryFindByAltitude(c.X + DirX[dir], c.Z + DirZ[dir], (lo + hi) * 0.5f, 0f, out far);
        }

        /// <summary>The link from a slot in a direction that ends at <paramref name="target"/>,
        /// or -1.</summary>
        public int FindLink(int slot, int dir, int target)
        {
            for (int l = _linkHead[slot * 4 + dir]; l >= 0; l = _poolNext[l])
                if (TryGetLink(slot, dir, l, out _, out _, out int far) && far == target) return l;
            return -1;
        }

        public bool HasLinkTo(int slot, int dir, int target) => FindLink(slot, dir, target) >= 0;

        /// <summary>
        /// Write a link at both ends — or re-measure it, when these two nodes are linked
        /// already. Other links of either node are left alone. False (and nothing written)
        /// when the far node does not exist: a half link is the asymmetric state every reader
        /// assumes away.
        /// </summary>
        public bool SetLink(int slot, int dir, float lo, float hi)
        {
            var c = _cells[slot];
            if (!TryFindByAltitude(c.X + DirX[dir], c.Z + DirZ[dir], (lo + hi) * 0.5f, 0f, out int far))
                return false;

            WriteEnd(slot, dir, far, lo, hi);
            WriteEnd(far, Opposite(dir), slot, lo, hi);

            Version++;
            return true;
        }

        private void WriteEnd(int owner, int dir, int target, float lo, float hi)
        {
            int l = FindLink(owner, dir, target);
            if (l < 0)
            {
                l = AllocLink();
                _poolNext[l] = _linkHead[owner * 4 + dir];
                _linkHead[owner * 4 + dir] = l;
            }

            _poolLo[l] = lo;
            _poolHi[l] = hi;
        }

        /// <summary>Drop the link between two nodes, at both ends.</summary>
        public void ClearLinkTo(int slot, int dir, int target)
        {
            bool changed = Unlink(slot, dir, target);
            changed |= Unlink(target, Opposite(dir), slot);
            if (changed) Version++;
        }

        /// <summary>Drop every link of a slot in one direction, at both ends.</summary>
        public void ClearLink(int slot, int dir)
        {
            int l = _linkHead[slot * 4 + dir];
            if (l < 0) return;

            while (l >= 0)
            {
                int next = _poolNext[l];
                if (TryGetLink(slot, dir, l, out _, out _, out int far))
                    Unlink(far, Opposite(dir), slot);
                FreeLink(l);
                l = next;
            }

            _linkHead[slot * 4 + dir] = -1;
            Version++;
        }

        public void ClearLinks(int slot)
        {
            for (int d = 0; d < 4; d++) ClearLink(slot, d);
        }

        private bool Unlink(int owner, int dir, int target)
        {
            int prev = -1;
            for (int l = _linkHead[owner * 4 + dir]; l >= 0; prev = l, l = _poolNext[l])
            {
                if (!TryGetLink(owner, dir, l, out _, out _, out int far) || far != target) continue;

                if (prev < 0) _linkHead[owner * 4 + dir] = _poolNext[l];
                else _poolNext[prev] = _poolNext[l];

                FreeLink(l);
                return true;
            }

            return false;
        }

        private int AllocLink()
        {
            if (_poolFree >= 0)
            {
                int free = _poolFree;
                _poolFree = _poolNext[free];
                return free;
            }

            if (_poolCount == _poolLo.Length)
            {
                int size = _poolLo.Length * 2;
                System.Array.Resize(ref _poolLo, size);
                System.Array.Resize(ref _poolHi, size);
                System.Array.Resize(ref _poolNext, size);
            }

            return _poolCount++;
        }

        private void FreeLink(int link)
        {
            _poolNext[link] = _poolFree;
            _poolFree = link;
        }

        /// <summary>
        /// Usable links out of a node: both ends passable. Writes far slots and bands, up to
        /// the buffers' length (size them with MaxNeighbours); returns how many.
        /// </summary>
        public int GetNeighbours(int slot, int[] farSlots, Vector2[] bands)
        {
            if (!IsPassable(slot)) return 0;

            int written = 0;
            int max = Mathf.Min(farSlots.Length, bands.Length);

            for (int d = 0; d < 4; d++)
            for (int l = _linkHead[slot * 4 + d]; l >= 0 && written < max; l = _poolNext[l])
            {
                if (!TryGetLink(slot, d, l, out float lo, out float hi, out int far)) continue;
                if (!IsPassable(far)) continue;

                farSlots[written] = far;
                bands[written] = new Vector2(lo, hi);
                written++;
            }

            return written;
        }

        // --- Passability ----------------------------------------------------------------

        /// <summary>A node is passable when it has at least <paramref name="minLinks"/>
        /// links. Zero links is a gap the rays found but nothing can fly into.</summary>
        public void RecomputePassability(int slot, int minLinks)
        {
            int links = 0;
            for (int d = 0; d < 4; d++)
            for (int l = _linkHead[slot * 4 + d]; l >= 0; l = _poolNext[l])
                links++;

            var next = links >= minLinks
                ? _flags[slot] | AirPointFlags.Passable
                : _flags[slot] & ~AirPointFlags.Passable;

            if (next == _flags[slot]) return;

            _flags[slot] = next;
            Version++;
        }

        public void RecomputePassabilityAll(int minLinks)
        {
            for (int slot = 0; slot < _count; slot++) RecomputePassability(slot, minLinks);
        }

        /// <summary>Drop every node still marked impassable. Swept BACKWARDS for the same
        /// swap-with-last reason as NavGrid.RemoveImpassable.</summary>
        public int RemoveImpassable()
        {
            int removed = 0;

            for (int i = _count - 1; i >= 0; i--)
            {
                if (i >= _count) continue;
                if ((_flags[i] & AirPointFlags.Passable) != 0) continue;
                if (Remove(_cells[i])) removed++;
            }

            return removed;
        }

        // --- Queries --------------------------------------------------------------------

        /// <summary>
        /// The passable node nearest to a world position: expanding square rings over XZ,
        /// and within a column the gap containing (or vertically nearest to) the position.
        /// </summary>
        public bool TryFindNearest(Vector3 world, int maxRadiusCells, out int found)
        {
            found = -1;

            int cx = Mathf.FloorToInt(world.x / CellSize);
            int cz = Mathf.FloorToInt(world.z / CellSize);

            for (int r = 0; r <= maxRadiusCells; r++)
            {
                float best = float.MaxValue;

                for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                {
                    if (r > 0 && Mathf.Abs(dx) != r && Mathf.Abs(dz) != r) continue;

                    for (int s = ColumnHead(cx + dx, cz + dz); s >= 0; s = _nextInColumn[s])
                    {
                        if (!IsPassable(s)) continue;

                        float dy = world.y < _floor[s] ? _floor[s] - world.y
                                 : world.y > _ceil[s] ? world.y - _ceil[s] : 0f;
                        float hx = (cx + dx + 0.5f) * CellSize - world.x;
                        float hz = (cz + dz + 0.5f) * CellSize - world.z;
                        float d = hx * hx + hz * hz + dy * dy;

                        if (d >= best) continue;
                        best = d;
                        found = s;
                    }
                }

                if (found >= 0) return true;
            }

            return false;
        }

        // --- Bounds ---------------------------------------------------------------------

        private Bounds _bounds;
        private bool _boundsDirty = true;

        /// <summary>World bounds of every gap, floor to ceiling. Culling bounds for the
        /// overlay — see NavGrid.Bounds for why it must enclose everything.</summary>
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
                    float x = c.X * CellSize, z = c.Z * CellSize;

                    if (x < min.x) min.x = x;
                    if (z < min.z) min.z = z;
                    if (x > max.x) max.x = x;
                    if (z > max.z) max.z = z;
                    if (_floor[slot] < min.y) min.y = _floor[slot];
                    if (_ceil[slot] > max.y) max.y = _ceil[slot];
                }

                _bounds = new Bounds();
                _bounds.SetMinMax(min - Vector3.one * CellSize, max + Vector3.one * CellSize);
                return _bounds;
            }
        }
    }
}
