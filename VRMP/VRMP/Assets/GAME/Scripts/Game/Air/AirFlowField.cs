// AirFlowField.cs
// Distance-to-nexus for every node of the FLYING grid, built once and read by every drone.
// The air twin of NavFlowField — read its header for why a shared field beats per-agent A*.
//
// THE GOAL IS A SET OF NODES, not a point: every node whose gap holds a spot within the
// flyer's reach of the nexus's SURFACE (in 3D — a drone two metres above the nexus is not in
// reach, unlike a walker beside it). The field descends towards whichever of them is closest.
//
// STORED PER SLOT, not per cell. The grid is frozen during play (navigation mode bakes on the
// way out), so slots are stable for as long as the field is valid — and the field is keyed
// on AirGrid.Version, which every slot-moving mutation bumps. An int[] indexed by slot is a
// flat lookup where a Dictionary<NavCell,int> would be a hash per neighbour per frame.
//
// STEP COST is the cell size times the cost of the node being LEFT, exactly as on the ground:
// a "difficult" patch of air is expensive to fly out of, so the field routes around it.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Navigation;

namespace VRMP.Game
{
    public sealed class AirFlowField
    {
        public const int Unreachable = int.MaxValue;
        private const float Scale = 1000f;

        private int[] _dist = new int[0];
        private readonly List<(int dist, int slot)> _heap = new();
        private readonly int[] _farScratch = new int[AirGrid.MaxNeighbours];
        private readonly Vector2[] _bandScratch = new Vector2[AirGrid.MaxNeighbours];

        public int BuiltVersion { get; private set; } = -1;
        public Vector3 BuiltGoal { get; private set; }
        public int Reached { get; private set; }
        public int GoalCount { get; private set; }

        public bool IsValidFor(AirGrid grid, Vector3 goal, float tolerance) =>
            BuiltVersion == grid.Version && (BuiltGoal - goal).sqrMagnitude <= tolerance * tolerance;

        /// <summary>Rebuild towards <paramref name="nexus"/>. False when no node is in reach.</summary>
        public bool Build(AirGrid grid, Nexus nexus, float reach, float flyerRadius)
        {
            int n = grid.Count;
            if (_dist.Length < n) _dist = new int[Mathf.NextPowerOfTwo(n)];
            for (int i = 0; i < n; i++) _dist[i] = Unreachable;

            _heap.Clear();
            Reached = 0;
            GoalCount = 0;

            // The grid is in pivot space (NavSpace); the nexus measures in world.
            var aim = NavSpace.ToLocal(nexus.AimPoint);

            for (int slot = 0; slot < n; slot++)
            {
                if (!grid.IsPassable(slot)) continue;

                // The closest the flyer's centre can be to the nexus while inside this gap:
                // its column centre at the aim height, clamped into the gap.
                float y = Mathf.Clamp(aim.y, grid.GetFloor(slot) + flyerRadius, grid.GetCeil(slot) - flyerRadius);
                var p = NavSpace.ToWorld(grid.WorldOf(slot, y));
                if (nexus.SurfaceDistance3D(p) > reach) continue;

                _dist[slot] = 0;
                Push(0, slot);
                GoalCount++;
            }

            float step = grid.CellSize * Scale;

            while (_heap.Count > 0)
            {
                var (d, slot) = Pop();
                if (d > _dist[slot]) continue;
                Reached++;

                int k = grid.GetNeighbours(slot, _farScratch, _bandScratch);
                for (int i = 0; i < k; i++)
                {
                    int far = _farScratch[i];
                    // Reverse search: the flyer travels far -> slot, leaving `far`.
                    int nd = d + Mathf.Max(1, Mathf.RoundToInt(step * grid.GetCost(far)));
                    if (nd >= _dist[far]) continue;

                    _dist[far] = nd;
                    Push(nd, far);
                }
            }

            BuiltVersion = grid.Version;
            BuiltGoal = aim;
            return GoalCount > 0;
        }

        public bool TryGetDistance(int slot, out int dist)
        {
            dist = slot >= 0 && slot < _dist.Length ? _dist[slot] : Unreachable;
            return dist != Unreachable;
        }

        /// <summary>
        /// The downhill neighbour of <paramref name="slot"/> and the band of the link to it.
        /// False on a goal node or where nothing is downhill.
        /// </summary>
        public bool TryGetNext(AirGrid grid, int slot, out int next, out Vector2 band)
        {
            next = -1;
            band = default;

            if (!TryGetDistance(slot, out int here) || here == 0) return false;

            int best = here;
            int k = grid.GetNeighbours(slot, _farScratch, _bandScratch);
            for (int i = 0; i < k; i++)
            {
                if (!TryGetDistance(_farScratch[i], out int d) || d >= best) continue;
                best = d;
                next = _farScratch[i];
                band = _bandScratch[i];
            }

            return next >= 0;
        }

        // --- Binary heap ----------------------------------------------------------------

        private void Push(int dist, int slot)
        {
            _heap.Add((dist, slot));
            int i = _heap.Count - 1;
            while (i > 0)
            {
                int p = (i - 1) >> 1;
                if (_heap[p].dist <= _heap[i].dist) break;
                (_heap[p], _heap[i]) = (_heap[i], _heap[p]);
                i = p;
            }
        }

        private (int, int) Pop()
        {
            var top = _heap[0];
            int last = _heap.Count - 1;
            _heap[0] = _heap[last];
            _heap.RemoveAt(last);

            int i = 0;
            while (true)
            {
                int l = i * 2 + 1, r = l + 1, m = i;
                if (l < _heap.Count && _heap[l].dist < _heap[m].dist) m = l;
                if (r < _heap.Count && _heap[r].dist < _heap[m].dist) m = r;
                if (m == i) break;
                (_heap[m], _heap[i]) = (_heap[i], _heap[m]);
                i = m;
            }

            return top;
        }
    }

    /// <summary>
    /// One flying field per nexus, shared by every drone heading there. Kept apart from
    /// GameRegistry's ground fields because the two are rebuilt from different grids.
    /// </summary>
    public static class AirFields
    {
        private static readonly Dictionary<Nexus, AirFlowField> _fields = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _fields.Clear();

        /// <summary>The field towards <paramref name="nexus"/>, rebuilt if the grid or the
        /// nexus moved. Null when nothing in the grid is within reach of it.</summary>
        public static AirFlowField For(Nexus nexus, AirGrid grid, float reach, float flyerRadius)
        {
            if (nexus == null || grid == null) return null;

            if (!_fields.TryGetValue(nexus, out var field))
            {
                // Destroyed nexuses compare equal to null; drop them while we are here.
                var dead = new List<Nexus>();
                foreach (var k in _fields.Keys) if (k == null) dead.Add(k);
                foreach (var k in dead) _fields.Remove(k);

                field = new AirFlowField();
                _fields[nexus] = field;
            }

            // In pivot space, like BuiltGoal: moving the whole room is not a reason to rebuild.
            if (field.IsValidFor(grid, NavSpace.ToLocal(nexus.AimPoint), 0.25f)) return field.GoalCount > 0 ? field : null;

            float t0 = Time.realtimeSinceStartup;
            bool ok = field.Build(grid, nexus, reach, flyerRadius);

            Debug.Log($"[VRMP] AirFlowField for '{nexus.name}': {field.GoalCount} goal nodes, " +
                      $"{field.Reached} reached of {grid.Count}, " +
                      $"{(Time.realtimeSinceStartup - t0) * 1000f:F0} ms." +
                      (ok ? "" : " ⚠ NOTHING in the flying grid is within reach of the nexus — " +
                                 "paint air around it."));

            return ok ? field : null;
        }
    }
}
