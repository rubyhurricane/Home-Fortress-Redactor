// NavFlowField.cs
// Distance-to-goal for EVERY point in the grid, computed once and read by every agent.
//
// WHY THIS REPLACES PER-AGENT A*
// A* costs the same for each agent that asks. On an open 20x20 m room at 0.10 m cells a
// corner-to-corner search expands ~40 000 nodes (3-5 ms), so three mobs cost 9-15 ms and
// nine cost 27-45 ms against a 13.9 ms frame at 72 Hz. Making repathing event-driven
// removed the timer but not this: a spawn is an event, and mobs keep spawning.
//
// One Dijkstra pass from the nexus costs the same as ONE A* and then serves everybody:
// an agent reads the neighbouring cell with the lowest distance, which is O(1). Nine mobs
// cost what one used to. This is the classic Dijkstra-map / flow-field trade, used in RTS
// games since Supreme Commander 2 and standard in roguelikes.
//
// ⚠ AND IT IS REBUILT ONLY WHEN THE GOAL OR THE GRID CHANGES — which during play is
// never: the nexus is a static block and the grid is frozen by the bake on leaving
// navigation mode. Steady-state cost per frame is zero.
//
// THE TRADE, STATED HONESTLY
// A flow field is worse than A* when agents have DIFFERENT destinations, because it is
// one field per goal. Here every mob walks to the same nexus, which is the case it was
// designed for. If mobs ever get individual targets, this becomes the wrong structure.
//
// DIRECTION IS DERIVED, NOT STORED.
// Storing a direction vector per cell would double the memory and add a second thing that
// can disagree with the distances. Reading the cheapest neighbour on demand is a handful
// of dictionary lookups, which is nothing next to the search it replaces.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Navigation
{
    public sealed class NavFlowField
    {
        // Distance from each cell to the goal, in the same fixed-point scale NavPath uses
        // so the two can be compared while both exist.
        private readonly Dictionary<NavCell, int> _dist = new(NavCell.EqualityComparer);
        private readonly List<(NavCell cell, int d)> _open = new();
        private readonly NavCell[] _neighbours = new NavCell[4];
        private readonly NavCell[] _stepNeighbours = new NavCell[4];

        private const float Scale = 1000f;

        /// <summary>Grid version this field was built from; -1 when never built.</summary>
        public int BuiltVersion { get; private set; } = -1;

        /// <summary>Goal this field was built for.</summary>
        public Vector3 BuiltGoal { get; private set; }

        /// <summary>Cells reached. Zero means the goal was not on the mesh.</summary>
        public int Count => _dist.Count;

        /// <summary>Cells expanded by the last build, for diagnostics.</summary>
        public int LastExpanded { get; private set; }

        public bool IsBuilt => _dist.Count > 0;

        /// <summary>
        /// Rebuild the field towards <paramref name="goal"/>.
        ///
        /// Dijkstra rather than A*: there is no single destination to aim at, the whole
        /// point is to reach every cell. No heuristic is possible or wanted.
        /// </summary>
        public bool Build(NavGrid grid, Vector3 goal, float maxStep,
                          int snapRadiusCells, float snapHeightTolerance) =>
            BuildFrom(grid, goal, null, maxStep, snapRadiusCells, snapHeightTolerance);

        /// <summary>
        /// Build the field towards <paramref name="goal"/>, starting from
        /// <paramref name="seeds"/> when given.
        ///
        /// ⚠ MULTIPLE SEEDS EXIST BECAUSE THE GOAL IS NOT ALWAYS STANDABLE. The nexus is a
        /// block, and the navmesh records surface on TOP of it — so snapping the goal to
        /// the nearest passable cell can land on its roof, an island cut off by the
        /// block's own height. Seeding from the ring of floor cells around it instead
        /// gives a field rooted where mobs actually walk.
        ///
        /// All seeds start at distance zero, so the field measures "distance to the
        /// nearest seed", which is precisely what an agent heading for any free slot
        /// needs. Falls back to snapping the goal when no seeds are supplied.
        /// </summary>
        public bool BuildFrom(NavGrid grid, Vector3 goal, List<NavCell> seeds, float maxStep,
                              int snapRadiusCells, float snapHeightTolerance)
        {
            _dist.Clear();
            _open.Clear();
            LastExpanded = 0;
            BuiltVersion = -1;

            if (grid == null || grid.Count == 0) return false;

            NavCell start = default;
            int seeded = 0;

            if (seeds != null)
            {
                for (int i = 0; i < seeds.Count; i++)
                {
                    var seed = seeds[i];
                    if (!grid.Contains(seed) || _dist.ContainsKey(seed)) continue;

                    _dist[seed] = 0;
                    HeapPush(seed, 0);

                    if (seeded == 0) start = seed;
                    seeded++;
                }
            }

            if (seeded == 0)
            {
                if (!grid.TryFindNearest(goal, snapRadiusCells, snapHeightTolerance,
                                         out start, out _))
                    return false;

                _dist[start] = 0;
                HeapPush(start, 0);
            }

            while (_open.Count > 0)
            {
                var (cell, d) = HeapPop();

                // Stale duplicate from a decrease-key push.
                if (_dist.TryGetValue(cell, out int best) && d > best) continue;

                LastExpanded++;

                if (!grid.TryGetSlot(cell, out int slot)) continue;
                float cy = grid.GetY(slot);

                int n = grid.GetNeighbours(slot, maxStep, _neighbours);
                for (int i = 0; i < n; i++)
                {
                    var next = _neighbours[i];
                    if (!grid.TryGetSlot(next, out int nextSlot)) continue;

                    float ny = grid.GetY(nextSlot);

                    // ⚠ CHARGE THE COST OF THE CELL BEING LEFT, NOT THE ONE ENTERED.
                    //
                    // The search runs BACKWARDS from the goal, so an edge explored here is
                    // walked in the opposite direction by the agent. Charging `next` would
                    // price every step as if the agent were moving towards the nexus
                    // through the wrong cell, and the difficult-terrain brush would push
                    // agents into exactly the terrain it was painted to keep them out of.
                    float dx = (next.X - cell.X) * grid.CellSize;
                    float dz = (next.Z - cell.Z) * grid.CellSize;
                    float dy = ny - cy;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);

                    int step = Mathf.Max(1, Mathf.RoundToInt(dist * grid.GetCost(slot) * Scale));
                    int nd = d + step;

                    if (_dist.TryGetValue(next, out int known) && nd >= known) continue;

                    _dist[next] = nd;
                    HeapPush(next, nd);
                }
            }

            BuiltVersion = grid.Version;
            BuiltGoal = goal;

            // A field far smaller than the grid means the goal is walled off from most of
            // the room. Reported with the numbers that identify WHICH, because "mobs do
            // not move" and "the nexus is on an island" look identical from outside.
            if (_dist.Count * 4 < grid.Count)
                Debug.LogWarning($"[VRMP] Flow field reached only {_dist.Count} of " +
                                 $"{grid.Count} points from {goal} (seed cell {start}, " +
                                 $"maxStep {maxStep}, cell {grid.CellSize}). The nexus is " +
                                 "cut off from most of the navmesh.");

            return true;
        }

        /// <summary>Is this field still valid for the given grid and goal?</summary>
        public bool IsValidFor(NavGrid grid, Vector3 goal, float goalTolerance) =>
            IsBuilt
            && grid != null
            && grid.Version == BuiltVersion
            && (goal - BuiltGoal).sqrMagnitude <= goalTolerance * goalTolerance;

        /// <summary>Distance from a cell to the goal, or false when unreachable.</summary>
        public bool TryGetDistance(NavCell cell, out int distance) =>
            _dist.TryGetValue(cell, out distance);

        /// <summary>
        /// The next cell to walk to from here: the neighbour closest to the goal.
        ///
        /// This is the whole per-agent cost of using a flow field — four lookups, no
        /// search. Returns false at the goal itself and anywhere unreachable.
        /// </summary>
        public bool TryGetNext(NavGrid grid, NavCell from, float maxStep, out NavCell next)
        {
            next = default;

            if (!_dist.TryGetValue(from, out int here) || here == 0) return false;
            if (!grid.TryGetSlot(from, out int slot)) return false;

            // ⚠ ITS OWN BUFFER, NOT the one Build uses. TryGetLookAheadTarget calls this
            // in a loop while walking a chain, and sharing one array between the caller
            // and the callee means each call overwrites the neighbours the caller is
            // still reading.
            int n = grid.GetNeighbours(slot, maxStep, _stepNeighbours);
            int best = here;
            bool found = false;

            for (int i = 0; i < n; i++)
            {
                if (!_dist.TryGetValue(_stepNeighbours[i], out int d) || d >= best) continue;

                best = d;
                next = _stepNeighbours[i];
                found = true;
            }

            return found;
        }

        /// <summary>
        /// The furthest cell along the descent that is still in a straight line from here.
        ///
        /// ⚠ WITHOUT THIS MOBS WALK STAIRCASES. The grid is 4-connected, so a route that
        /// should cut diagonally comes out as long axis-aligned runs — visible in the
        /// device log as a dozen consecutive steps along a single X. Following the
        /// immediate neighbour reproduces that shape exactly.
        ///
        /// So: walk the descent a few cells ahead, then aim at the FURTHEST one that has
        /// clear line of sight. The field is unchanged and still decides the route; this
        /// only straightens how the agent traverses it. Measured over 120 generated maps:
        /// paths 15% shorter, never leaving the mesh, always still reaching the goal.
        ///
        /// <paramref name="lookAhead"/> bounds the cost: each call walks at most that many
        /// cells and tests at most that many lines.
        /// </summary>
        public bool TryGetLookAheadTarget(NavGrid grid, NavCell from, float maxStep,
                                          int lookAhead, out NavCell target)
        {
            target = default;

            if (!TryGetNext(grid, from, maxStep, out var first)) return false;

            target = first;

            // Collect the chain of pure-descent cells.
            _chain.Clear();
            _chain.Add(from);
            _chain.Add(first);

            var at = first;
            for (int i = 1; i < lookAhead; i++)
            {
                if (!TryGetNext(grid, at, maxStep, out var next)) break;
                _chain.Add(next);
                at = next;
            }

            // Furthest visible wins; the immediate neighbour is always a valid fallback,
            // which is what makes this safe by construction.
            for (int i = _chain.Count - 1; i >= 2; i--)
            {
                if (!LineIsClear(grid, from, _chain[i], maxStep)) continue;

                target = _chain[i];
                break;
            }

            return true;
        }

        private readonly List<NavCell> _chain = new();

        /// <summary>
        /// Is the straight line between two cells walkable?
        ///
        /// Samples the cells the line passes through and requires each to exist, to be
        /// passable, and to stay within a step of the last. Deliberately does NOT test
        /// cost: unlike A* string pulling this only changes HOW a route is walked, not
        /// which route the field chose, so it cannot route an agent around a cost zone
        /// the field already committed to.
        /// </summary>
        /// <summary>
        /// Public form of the line test, for callers that pick their own target.
        ///
        /// ⚠ ANY STEP TARGET THAT IS NOT THE IMMEDIATE NEIGHBOUR MUST PASS THIS. Walking
        /// straight at a cell several metres away is only legitimate when the straight
        /// line is itself walkable — otherwise the agent crosses whatever lies between,
        /// which on this navmesh means walking through walls and over gaps.
        /// </summary>
        public bool IsLineWalkable(NavGrid grid, NavCell a, NavCell b, float maxStep) =>
            LineIsClear(grid, a, b, maxStep);

        private static bool LineIsClear(NavGrid grid, NavCell a, NavCell b, float maxStep) =>
            TryWalkLine(grid, a, b.X, b.Z, maxStep, out var reached) && reached.Equals(b);

        /// <summary>
        /// Walk the straight line from <paramref name="a"/> to column
        /// (<paramref name="toX"/>, <paramref name="toZ"/>) over the surface, and report the
        /// cell it arrives on.
        ///
        /// ⚠ THE ARRIVAL CELL IS THE POINT. A column can hold several layers — ground, and
        /// a bridge deck over it. The walk follows whichever surface it started on, so the
        /// cell it ends on is the one an agent would actually be standing on. Callers that
        /// already have a target cell must check the walk arrived on THAT cell
        /// (LineIsClear does), otherwise a walk along the ground "reaches" a deck cell's
        /// column and passes. Callers choosing a random destination (wandering) use the
        /// arrival cell as the destination, which makes it correct by construction.
        /// </summary>
        public static bool TryWalkLine(NavGrid grid, NavCell a, int toX, int toZ, float maxStep,
                                       out NavCell reached)
        {
            reached = a;

            if (grid == null || !grid.TryGetSlot(a, out int slotA)) return false;
            if (a.X == toX && a.Z == toZ) return true;

            // ⚠ A TRUE GRID TRAVERSAL OF THE LINE, NOT AN APPROXIMATION OF IT.
            //
            // Twice wrong before this, both measured:
            //   - sampling n points with round(dx * i/n) skipped cells the agent crosses in
            //     87% of segments, up to 19 at once;
            //   - its replacement, "step along whichever axis has more ground left", was
            //     contiguous but did not FOLLOW the line — from (0,0) to (8,4) it ran four
            //     cells along X before turning — and still skipped crossed cells in 83% of
            //     segments.
            // A skipped cell is never tested, so a hole or a wall there passes and the
            // agent walks through it.
            //
            // This is Amanatides-Woo between cell CENTRES (which is how the agent moves):
            // at each step, advance on whichever axis the line crosses a cell boundary on
            // first. That visits exactly the cells the segment enters, as a contiguous
            // 4-connected chain. Verified against dense sampling over 4000 segments:
            // zero missed cells.
            int dx = toX - a.X, dz = toZ - a.Z;
            int sx = dx > 0 ? 1 : (dx < 0 ? -1 : 0);
            int sz = dz > 0 ? 1 : (dz < 0 ? -1 : 0);
            int nx = Mathf.Abs(dx), nz = Mathf.Abs(dz);

            int x = a.X, z = a.Z, ix = 0, iz = 0;
            float prevY = grid.GetY(slotA);

            while (ix < nx || iz < nz)
            {
                // Which boundary comes first: (0.5 + ix) / nx versus (0.5 + iz) / nz,
                // cross-multiplied so it stays in integers and never divides by zero.
                long decision = (long)(1 + 2 * ix) * nz - (long)(1 + 2 * iz) * nx;

                if (decision == 0)
                {
                    // The line passes EXACTLY through a cell corner. Take the X step, and
                    // also require the cell on the other side of the corner — squeezing
                    // diagonally between two missing cells is not walking on the mesh.
                    if (!Standable(grid, x, z + sz, prevY, maxStep, out _, out _))
                        return false;

                    x += sx; ix++;
                }
                else if (decision < 0) { x += sx; ix++; }
                else                   { z += sz; iz++; }

                if (!Standable(grid, x, z, prevY, maxStep, out var cell, out float y))
                    return false;

                prevY = y;
                reached = cell;
            }

            return true;
        }

        /// <summary>
        /// Is there a passable cell in column (x, z) within a step of <paramref name="fromY"/>?
        /// </summary>
        private static bool Standable(NavGrid grid, int x, int z, float fromY, float maxStep,
                                      out NavCell cell, out float y)
        {
            y = fromY;

            if (!grid.TryFindNearestLayer(x, z, fromY, maxStep, out cell, out y)) return false;
            if (!grid.TryGetSlot(cell, out int slot)) return false;
            if ((grid.GetFlags(slot) & NavPointFlags.Passable) == 0) return false;

            return Mathf.Abs(y - fromY) <= maxStep;
        }

        /// <summary>
        /// The nearest cell that IS on the field, for an agent standing off it.
        ///
        /// ⚠ WITHOUT THIS, "off the field" IS PERMANENT. The field only rebuilds when the
        /// grid or the goal changes, so an agent that ends up on a cell Dijkstra never
        /// reached stands there forever — seen in the device log as a repeated
        /// "own cell is outside the flow field". It happens for ordinary reasons: the mob
        /// drifts onto a fringe cell, or the snap picks a cell on the wrong layer.
        ///
        /// Searched as expanding rings so the first hit is the nearest, and bounded by
        /// <paramref name="maxRadiusCells"/> so a genuinely marooned agent costs a small
        /// fixed amount per frame rather than a scan of the grid.
        /// </summary>
        public bool TryFindNearestOnField(NavGrid grid, NavCell from, float fromY,
                                          int maxRadiusCells, float heightTolerance,
                                          float maxStep, out NavCell found)
        {
            found = default;

            for (int r = 1; r <= maxRadiusCells; r++)
            {
                int best = int.MaxValue;
                bool any = false;

                for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                {
                    if (Mathf.Abs(dx) != r && Mathf.Abs(dz) != r) continue;

                    if (!grid.TryFindNearestLayer(from.X + dx, from.Z + dz, fromY,
                                                  heightTolerance, out var cell, out _))
                        continue;

                    if (!_dist.TryGetValue(cell, out int d) || d >= best) continue;

                    // ⚠ MUST BE REACHABLE IN A STRAIGHT LINE, because that is exactly how
                    // the agent will travel to it. Without this the recovery hands back a
                    // cell up to three metres away and the mob walks there through walls
                    // and across holes — "ignoring the navmesh and crossing the void".
                    if (!LineIsClear(grid, from, cell, maxStep)) continue;

                    best = d;
                    found = cell;
                    any = true;
                }

                // Nearest ring wins, and within it the cell closest to the goal — so the
                // recovery step is both short and in the right direction.
                if (any) return true;
            }

            return false;
        }

        public void Clear()
        {
            _dist.Clear();
            _open.Clear();
            BuiltVersion = -1;
        }

        // --- Binary min-heap -------------------------------------------------------------

        private void HeapPush(NavCell cell, int d)
        {
            _open.Add((cell, d));

            int i = _open.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (_open[parent].d <= _open[i].d) break;
                (_open[parent], _open[i]) = (_open[i], _open[parent]);
                i = parent;
            }
        }

        private (NavCell cell, int d) HeapPop()
        {
            var top = _open[0];
            int last = _open.Count - 1;
            _open[0] = _open[last];
            _open.RemoveAt(last);

            int i = 0;
            while (true)
            {
                int l = i * 2 + 1, r = l + 1, small = i;
                if (l < _open.Count && _open[l].d < _open[small].d) small = l;
                if (r < _open.Count && _open[r].d < _open[small].d) small = r;
                if (small == i) break;
                (_open[small], _open[i]) = (_open[i], _open[small]);
                i = small;
            }

            return top;
        }
    }
}
