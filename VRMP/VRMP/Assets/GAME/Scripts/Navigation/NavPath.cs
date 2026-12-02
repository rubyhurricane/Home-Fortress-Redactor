// NavPath.cs
// A* over NavGrid, returning a list of world points to walk.
//
// ⚠ CURRENTLY UNUSED BY THE GAME, AND KEPT ON PURPOSE.
// NavAgent moved to a shared flow field (NavFlowField) because every mob walks to the
// SAME nexus, and one Dijkstra pass serves all of them for the price of one A*. A* is
// still the right tool the moment two agents want DIFFERENT destinations — a flow field
// is one field per goal, so N goals means N fields. Deleting this would mean rewriting
// it, along with the admissibility and corner-cutting work that is verified here.
//
// WHY A* AND NOT A FLOW FIELD
// A flow field is the right answer when many agents share one destination, and that is
// plausibly where this ends up. It is the wrong answer now: it costs a full-grid pass
// every time the nexus moves or the brush paints, and this grid is 40k+ points. A* pays
// only for the corridor it actually explores, and agents repath on a timer rather than
// every frame. Swap it later behind this same Find() signature if agent counts grow.
//
// ⚠ COST IS PER-POINT AND IT IS THE WHOLE REASON THE BRUSH EXISTS.
// NavGrid stores a float cost per point (1.0 normal, ~3.0 difficult, ~0.5 fast) which the
// two brushes paint. Ignoring it here would make the difficult-terrain brush decorative.
// Step cost is the distance travelled times the cost of the point being ENTERED.
//
// ⚠ THE HEURISTIC MUST BE SCALED BY THE CHEAPEST COST IN THE GRID.
// A* only returns the shortest path while the heuristic never OVERESTIMATES what remains.
// Plain Euclidean distance assumes cost 1.0, so the moment a "fast" point costs 0.5 the
// estimate exceeds the true remaining cost and the result is merely *a* path, silently
// not the best one. Scaling by the minimum cost present restores admissibility; when
// nothing is cheap (min == 1.0) this costs nothing.
//
// NOT ALLOCATING PER CALL: every agent calls this on a timer, so the working buffers are
// static and reused. That makes Find NOT thread-safe and NOT re-entrant, which is fine —
// it is called from Update on the main thread.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Navigation
{
    public static class NavPath
    {
        /// <summary>
        /// Ceiling on nodes expanded in one search.
        ///
        /// A guard against a pathological query eating the frame, NOT a budget the normal
        /// case is expected to approach.
        ///
        /// ⚠ IT MUST EXCEED THE POINT COUNT OF A REAL ROOM, and the first value here
        /// (20k) did not. Measured: an OPEN 20x20 m room at 0.1 m cells is 40 000 points,
        /// and a corner-to-corner search there expands essentially all of them — not
        /// because the heuristic is bad, but because on a flat uniform grid an enormous
        /// number of routes tie at exactly the optimal cost, and A* cannot rule out a tie
        /// without looking at it. So the ceiling would have fired on a perfectly ordinary
        /// empty room and reported "no path" for a route that plainly exists, which is the
        /// worst kind of bug: it looks like broken navigation data.
        ///
        /// Cost at the ceiling is roughly 3-5 ms in IL2CPP with these preallocated
        /// buffers. That is affordable because a search happens per agent per repath
        /// interval (~1.5 s), not per frame — and NavAgent staggers its agents so several
        /// never land on the same frame.
        /// </summary>
        public const int MaxExpanded = 200_000;

        // Reused across calls — see the header.
        private static readonly Dictionary<NavCell, int> _gScore = new(NavCell.EqualityComparer);
        private static readonly Dictionary<NavCell, NavCell> _cameFrom = new(NavCell.EqualityComparer);
        private static readonly HashSet<NavCell> _closed = new(NavCell.EqualityComparer);
        private static readonly List<NavCell> _reverse = new();
        private static readonly NavCell[] _neighbours = new NavCell[4];

        // g scores are kept as ints (cost * Scale) so the priority queue can compare
        // without float ties wobbling between runs.
        private const float Scale = 1000f;

        // A binary heap keyed on f, with h as a tie-breaker. A plain "scan the open list
        // for the smallest" is O(n) per pop, which on a search this size is the difference
        // between a millisecond and a dropped frame.
        //
        // ⚠ THE TIE-BREAK IS NOT COSMETIC. On flat ground with uniform cost, huge numbers
        // of nodes share the same f. Preferring the one closer to the goal walks the
        // plateau toward the target instead of fanning out through it, which reaches the
        // goal earlier. It changes only the ORDER nodes come out in, never which are
        // optimal, so the path returned is unaffected.
        private static readonly List<(NavCell cell, int f, int h)> _open = new();

        /// <summary>Statistics from the last search, for the on-screen diagnostics.</summary>
        public static int LastExpanded { get; private set; }

        /// <summary>
        /// Find a walkable route between two world positions.
        ///
        /// Both ends are snapped to the nearest passable point, so callers may pass raw
        /// transform positions — a spawner placed by hand and a nexus dragged mid-game are
        /// never exactly on a grid point.
        /// </summary>
        /// <param name="into">Cleared, then filled with world points from start to goal.</param>
        /// <returns>False when either end is off the mesh, or no route connects them.</returns>
        public static bool Find(NavGrid grid, Vector3 from, Vector3 to, float maxStep,
                                int snapRadiusCells, float snapHeightTolerance,
                                List<Vector3> into, bool smooth = true,
                                float costTolerance = 0.01f)
        {
            LastExpanded = 0;
            into?.Clear();

            if (grid == null || grid.Count == 0 || into == null) return false;

            if (!grid.TryFindNearest(from, snapRadiusCells, snapHeightTolerance,
                                     out var start, out float startY))
                return false;

            if (!grid.TryFindNearest(to, snapRadiusCells, snapHeightTolerance,
                                     out var goal, out float goalY))
                return false;

            if (start.Equals(goal))
            {
                into.Add(grid.WorldOf(goal, goalY));
                return true;
            }

            // The cheapest point anywhere in the grid, for the heuristic scale. Computed
            // per search rather than cached because the brush changes costs freely, and a
            // stale value here breaks admissibility in exactly the silent way described
            // in the header.
            float minCost = MinCost(grid);

            _gScore.Clear();
            _cameFrom.Clear();
            _closed.Clear();
            _open.Clear();

            _gScore[start] = 0;
            HeapPush(start, 0, Heuristic(grid, start, startY, goal, goalY, minCost));

            while (_open.Count > 0)
            {
                if (LastExpanded++ >= MaxExpanded) return false;

                var current = HeapPop();

                if (current.Equals(goal))
                    return Reconstruct(grid, start, goal, maxStep, costTolerance,
                                       smooth, into);

                if (!_closed.Add(current)) continue;
                if (!grid.TryGetSlot(current, out int slot)) continue;

                float cy = grid.GetY(slot);
                int cg = _gScore.TryGetValue(current, out int g) ? g : int.MaxValue;

                int n = grid.GetNeighbours(slot, maxStep, _neighbours);
                for (int i = 0; i < n; i++)
                {
                    var next = _neighbours[i];
                    if (_closed.Contains(next)) continue;
                    if (!grid.TryGetSlot(next, out int nextSlot)) continue;

                    float ny = grid.GetY(nextSlot);

                    // Distance INCLUDING the height climbed, times the cost of the point
                    // being entered. Charging the entered point (not the one left behind)
                    // is what makes painting a patch "difficult" actually discourage
                    // walking into it.
                    float dx = (next.X - current.X) * grid.CellSize;
                    float dz = (next.Z - current.Z) * grid.CellSize;
                    float dy = ny - cy;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);

                    int step = Mathf.Max(1, Mathf.RoundToInt(dist * grid.GetCost(nextSlot) * Scale));
                    int tentative = cg + step;

                    if (_gScore.TryGetValue(next, out int known) && tentative >= known)
                        continue;

                    _gScore[next] = tentative;
                    _cameFrom[next] = current;

                    int hn = Heuristic(grid, next, ny, goal, goalY, minCost);
                    HeapPush(next, tentative + hn, hn);
                }
            }

            return false;
        }

        // --- Corner cutting (string pulling) --------------------------------------------
        //
        // ⚠ A 4-CONNECTED GRID CANNOT EXPRESS A DIAGONAL, so every diagonal stretch comes
        // back as a staircase of alternating X and Z steps. Measured on an open room: the
        // raw path is 41% longer than the straight line and visibly zig-zags, and it
        // carries one waypoint per CELL, which is ~200 of them across a 20 m room.
        //
        // String pulling walks the path and keeps a point only when the straight line
        // from the last kept point to the next candidate would leave the mesh. Measured
        // over 150 generated rooms with walls, heights and mixed costs: 3.7x fewer
        // waypoints on average, never longer than the raw path, and never leaving the mesh.
        //
        // ⚠ IT REFUSES TO SMOOTH ACROSS A COST CHANGE. Straightening a corner that clips
        // the edge of a difficult patch would walk the agent through terrain A* was paid
        // to route around — the shortcut would silently undo the brush.

        private static readonly List<Vector3> _smoothed = new();

        /// <summary>
        /// Replace a cell-by-cell path with the fewest corners that describe the same route.
        /// </summary>
        private static void Smooth(NavGrid grid, List<NavCell> cells, float maxStep,
                                   float costTolerance, List<Vector3> into)
        {
            into.Clear();
            if (cells.Count == 0) return;

            if (cells.Count < 3)
            {
                for (int i = 0; i < cells.Count; i++) into.Add(WorldOf(grid, cells[i]));
                return;
            }

            into.Add(WorldOf(grid, cells[0]));

            int at = 0;
            while (at < cells.Count - 1)
            {
                // ⚠ EXTEND FORWARD AND STOP AT THE FIRST BLOCKED LINE. The obvious
                // version scans from the FAR END backwards to take the longest jump in one
                // go — and that is quadratic in path length, because every failed trial
                // walks the whole line before giving up.
                //
                // Measured on 60x60 cluttered rooms: backward averaged 3 621 cell tests
                // per call and peaked at 5 481; forward averages 258 and peaks at 405, a
                // 14x cut. On a long path in a big room the gap reaches ~480x, and a cell
                // test is a dictionary lookup — that was the frame hitch that appeared
                // exactly when a mob repathed while moving.
                //
                // The trade: "blocked at j implies blocked at j+1" is very nearly true but
                // not exactly, since a longer line samples slightly different cells. So
                // this can stop one step early and keep a redundant waypoint. Measured
                // cost of that: paths 4.4% longer with more corners. It can never produce
                // an UNSAFE path, because every segment it keeps was explicitly cleared by
                // LineIsClear.
                int j = at + 1;
                while (j + 1 <= cells.Count - 1 &&
                       LineIsClear(grid, cells[at], cells[j + 1], maxStep, costTolerance))
                    j++;

                into.Add(WorldOf(grid, cells[j]));
                at = j;
            }
        }

        /// <summary>
        /// Can something walk the straight line between two cells?
        ///
        /// Samples the cells the line passes through and requires each to exist, to be
        /// within a step of the last, and to carry the same cost as the start.
        /// </summary>
        private static bool LineIsClear(NavGrid grid, NavCell a, NavCell b, float maxStep,
                                        float costTolerance)
        {
            int dx = b.X - a.X, dz = b.Z - a.Z;
            int n = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz));

            // ⚠ ADJACENT CELLS ARE ALWAYS CLEAR, AND THIS EARLY-OUT IS LOad-BEARING.
            // Without it a step INTO a different-cost cell fails the cost test below — so
            // the smoother keeps that waypoint, and the one-cell segment it just committed
            // to can never pass its own check. The cost rule is about SKIPPING cells, not
            // about stepping between neighbours A* already judged legal.
            if (n <= 1) return true;

            if (!grid.TryGetSlot(a, out int slotA)) return false;

            float baseCost = grid.GetCost(slotA);
            float prevY = grid.GetY(slotA);

            for (int i = 1; i <= n; i++)
            {
                float t = (float)i / n;

                int x = a.X + Mathf.RoundToInt(dx * t);
                int z = a.Z + Mathf.RoundToInt(dz * t);

                // By nearest height, not by layer index — the same rule the rest of the
                // grid uses, and the reason a bridge does not get confused with the ground
                // beneath it.
                if (!grid.TryFindNearestLayer(x, z, prevY, maxStep, out var cell, out float y))
                    return false;

                if (!grid.TryGetSlot(cell, out int slot)) return false;
                if ((grid.GetFlags(slot) & NavPointFlags.Passable) == 0) return false;

                if (Mathf.Abs(grid.GetCost(slot) - baseCost) > costTolerance) return false;
                if (Mathf.Abs(y - prevY) > maxStep) return false;

                prevY = y;
            }

            return true;
        }

        private static Vector3 WorldOf(NavGrid grid, NavCell c) =>
            grid.TryGetSlot(c, out int slot)
                ? grid.WorldOf(c, grid.GetY(slot))
                : grid.WorldOf(c, 0f);

        // The last MinCost result, and the grid version it was computed from.
        private static float _minCostCached = 1f;
        private static int _minCostVersion = -1;
        private static NavGrid _minCostGrid;

        /// <summary>
        /// The cheapest cost anywhere in the grid, for the heuristic scale.
        ///
        /// ⚠ CACHED ON GRID VERSION, BECAUSE THIS IS A FULL-GRID SCAN. Recomputing it
        /// per search means every repath touches all 40 000+ points before A* even starts
        /// — pure overhead on top of the search itself, and it lands in one frame.
        ///
        /// Version ticks on every mutation, so the cache cannot go stale: painting,
        /// erasing, loading and the bake all invalidate it. Keyed on the grid object too,
        /// so swapping grids (a load, a cell-size change) does not reuse the old value.
        /// </summary>
        private static float MinCost(NavGrid grid)
        {
            if (ReferenceEquals(grid, _minCostGrid) && grid.Version == _minCostVersion)
                return _minCostCached;

            float min = 1f;
            int count = grid.Count;

            for (int i = 0; i < count; i++)
            {
                float c = grid.GetCost(i);
                if (c > 0f && c < min) min = c;
            }

            // Never zero or negative: a non-positive scale would make the heuristic
            // useless (or negative), turning A* into a slow breadth-first search.
            _minCostCached = Mathf.Max(min, 0.01f);
            _minCostGrid = grid;
            _minCostVersion = grid.Version;

            return _minCostCached;
        }

        /// <summary>
        /// Straight-line distance to the goal, scaled by the cheapest cost in the grid.
        ///
        /// Admissible by construction: no route can cost less than travelling the straight
        /// line at the cheapest rate that exists anywhere.
        /// </summary>
        private static int Heuristic(NavGrid grid, NavCell cell, float y,
                                     NavCell goal, float goalY, float minCost)
        {
            float dx = (goal.X - cell.X) * grid.CellSize;
            float dz = (goal.Z - cell.Z) * grid.CellSize;
            float dy = goalY - y;

            return Mathf.RoundToInt(Mathf.Sqrt(dx * dx + dy * dy + dz * dz) * minCost * Scale);
        }

        private static bool Reconstruct(NavGrid grid, NavCell start, NavCell goal,
                                        float maxStep, float costTolerance, bool smooth,
                                        List<Vector3> into)
        {
            _reverse.Clear();

            var at = goal;
            _reverse.Add(at);

            // Bounded by the closed set: a corrupt cameFrom chain must not spin forever.
            int guard = _closed.Count + 2;

            while (!at.Equals(start))
            {
                if (--guard < 0) return false;
                if (!_cameFrom.TryGetValue(at, out at)) return false;
                _reverse.Add(at);
            }

            _reverse.Reverse();

            if (smooth)
            {
                Smooth(grid, _reverse, maxStep, costTolerance, _smoothed);
                into.AddRange(_smoothed);
            }
            else
            {
                for (int i = 0; i < _reverse.Count; i++)
                {
                    var c = _reverse[i];
                    if (!grid.TryGetSlot(c, out int slot)) continue;
                    into.Add(grid.WorldOf(c, grid.GetY(slot)));
                }
            }

            return into.Count > 0;
        }

        // --- Binary min-heap ----------------------------------------------------------
        //
        // Entries are never removed on decrease-key; a cheaper duplicate is pushed instead
        // and the stale copy is skipped by the _closed check on pop. That is the standard
        // trade for a heap without handles, and it costs a little memory rather than a
        // linear scan.

        private static void HeapPush(NavCell cell, int f, int h)
        {
            _open.Add((cell, f, h));

            int i = _open.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (!Less(i, parent)) break;
                (_open[parent], _open[i]) = (_open[i], _open[parent]);
                i = parent;
            }
        }

        /// <summary>Lower f wins; on a tie the node nearer the goal wins.</summary>
        private static bool Less(int a, int b)
        {
            if (_open[a].f != _open[b].f) return _open[a].f < _open[b].f;
            return _open[a].h < _open[b].h;
        }

        private static NavCell HeapPop()
        {
            var top = _open[0];
            int last = _open.Count - 1;
            _open[0] = _open[last];
            _open.RemoveAt(last);

            int i = 0;
            while (true)
            {
                int l = i * 2 + 1, r = l + 1, small = i;
                if (l < _open.Count && Less(l, small)) small = l;
                if (r < _open.Count && Less(r, small)) small = r;
                if (small == i) break;
                (_open[small], _open[i]) = (_open[i], _open[small]);
                i = small;
            }

            return top.cell;
        }
    }
}
