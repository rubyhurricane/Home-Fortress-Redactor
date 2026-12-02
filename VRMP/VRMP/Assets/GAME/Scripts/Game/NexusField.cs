// NexusField.cs
// The shared flow field towards a nexus, plus the attack slots around it.
//
// ONE FIELD PER NEXUS, SHARED BY EVERY MOB HEADING THERE. That is the whole performance
// story: per-agent A* costs 3-5 ms EACH on a large grid, so nine mobs cost more than
// three frames; one Dijkstra pass costs the same as one A* and then every mob reads its
// direction in constant time.
//
// ⚠ REBUILT ONLY ON A REAL INVALIDATION — the grid version moved or the nexus was
// dragged. During play neither happens, so the steady-state cost is zero.
//
// ATTACK SLOTS
// Without them every mob walks to the same cell and they pile into one another, because
// nothing in the flow field says "someone is already standing here". A slot is a cell in
// a ring around the nexus, claimed by one mob at a time and ranked by the field's own
// distance, so a mob always takes the FREE position nearest the target rather than
// queueing behind another mob.
//
// Slots are claimed, not assigned centrally: a mob asks for one when it gets close and
// releases it when it dies or loses its target. That keeps the rule in one place and
// means a mob destroyed mid-fight frees its spot immediately.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Navigation;

namespace VRMP.Game
{
    public sealed class NexusField
    {
        public readonly NavFlowField Field = new();

        private readonly Nexus _nexus;

        public NexusField(Nexus nexus) => _nexus = nexus;

        // Which mob holds which cell. Keyed by cell so the common question — "is this
        // spot taken?" — is one lookup.
        private readonly Dictionary<NavCell, NavAgent> _claims = new(NavCell.EqualityComparer);

        // Candidate slots, nearest-to-nexus first. Rebuilt with the field.
        private readonly List<NavCell> _slots = new();

        public int SlotCount => _slots.Count;
        public int ClaimedCount => _claims.Count;

        /// <summary>
        /// Rebuild the field and the slot ring if anything invalidated them.
        /// Returns false when the nexus is not reachable from the mesh at all.
        ///
        /// <paramref name="goal"/> is in PIVOT space, like the grid — see NavSpace.
        /// </summary>
        public bool EnsureBuilt(NavGrid grid, Vector3 goal, float maxStep,
                                int snapRadiusCells, float snapHeightTolerance,
                                float goalTolerance, float slotInner, float slotOuter)
        {
            // ⚠ FLOORED, NEVER TRUSTED AS GIVEN. A zero tolerance makes IsValidFor demand
            // exact float equality on a goal derived from a transform, which almost never
            // holds — so the field would rebuild every frame for every agent, a full
            // Dijkstra pass each time. That is worse than the per-agent A* this replaced,
            // and it already shipped once via a prefab serialized before the field existed.
            // The floor is small enough that a real nexus move still triggers a rebuild.
            goalTolerance = Mathf.Max(goalTolerance, 0.02f);

            if (Field.IsValidFor(grid, goal, goalTolerance)) return true;

            // ⚠ SEED THE FIELD FROM THE SLOT RING, NOT FROM THE NEXUS ITSELF.
            //
            // The nexus is a placed BLOCK on layer 6 — the same layer the navmesh samples
            // — so the fill records walkable surface ON TOP OF IT. Snapping the goal to
            // "the nearest passable cell" therefore lands on the nexus's own roof, which
            // is a tiny plateau cut off from the floor by the block's height (0.30 m
            // against a 0.20 m max step). Dijkstra then seeded up there and reached
            // exactly nine cells — a 3x3 patch — while the grid held 16 000. Every mob
            // was correctly told "unreachable".
            //
            // The ring is built from the grid independently of the field, so it still
            // finds the floor cells around the nexus. Seeding from THOSE gives a field
            // rooted where mobs actually walk, and the distances remain correct because
            // the ring is where they are heading anyway.
            BuildSlots(grid, goal, slotInner, slotOuter);

            if (!Field.BuildFrom(grid, goal, _slots, maxStep,
                                 snapRadiusCells, snapHeightTolerance))
            {
                _slots.Clear();
                _claims.Clear();
                return false;
            }

            // Ranked by field distance, which only exists once the field is built.
            SortSlots();

            // Claims from the previous field refer to cells that may no longer exist, or
            // may no longer be slots. Dropping them all is correct and cheap: mobs
            // re-claim on their next update, and keeping a stale claim would block a slot
            // nothing can release.
            _claims.Clear();

            return true;
        }

        /// <summary>
        /// Collect the cells within the attack ring, sorted by distance to the nexus.
        ///
        /// A RING, not a disc: the inner radius keeps mobs off the nexus itself, so they
        /// stand around it rather than inside it. Both radii are metres, converted here
        /// because everything else in this class thinks in cells.
        /// </summary>
        private void BuildSlots(NavGrid grid, Vector3 goal, float inner, float outer)
        {
            _slots.Clear();
            _slotRank.Clear();

            // ⚠ THE RING STOPS SHORT OF THE ATTACK RANGE, BY A MARGIN THAT IS DERIVED,
            // NOT TUNED. A mob never stands exactly on its slot's centre: it settles within
            // half a cell of it, or — when it arrives through the field instead — stops
            // anywhere inside a ring cell, up to half a cell's DIAGONAL (0.71 x cell) off
            // centre. With the ring reaching exactly to the range, 2.7% of settled mobs
            // ended up just outside it: parked in their slot, never striking. Pulling the
            // outer edge in by 0.75 x cell covers both cases, so any position "at a slot"
            // is in range by construction.
            outer -= grid.CellSize * 0.75f;
            if (outer <= grid.CellSize * 0.5f) outer = grid.CellSize * 0.5f;
            if (inner >= outer) inner = outer * 0.5f;

            // Distances are to the nexus SURFACE (see Nexus.SurfaceDistance), so the search
            // square has to cover the block's own footprint as well as the ring around it.
            // The grid is in pivot space (NavSpace); the nexus is a world transform.
            Vector3 centre = _nexus != null ? NavSpace.ToLocal(_nexus.transform.position) : goal;
            float footprint = _nexus != null ? _nexus.FootprintRadius : 0f;
            float baseY = _nexus != null
                ? NavSpace.ToLocal(new Vector3(_nexus.transform.position.x, _nexus.BaseHeight,
                                               _nexus.transform.position.z)).y
                : goal.y;

            int reach = Mathf.CeilToInt((footprint + outer) / grid.CellSize) + 1;
            int gx = Mathf.FloorToInt(centre.x / grid.CellSize);
            int gz = Mathf.FloorToInt(centre.z / grid.CellSize);

            // Searched around the nexus's BASE height, not its aim point. The navmesh also
            // covers the nexus's own roof, and a search centred on the aim point picks the
            // roof over the floor beside it — which is how the field once seeded on a
            // nine-cell island on top of the block.
            float layerTolerance = Mathf.Max(0.3f, grid.CellSize * 3f);

            for (int dx = -reach; dx <= reach; dx++)
            for (int dz = -reach; dz <= reach; dz++)
            {
                int x = gx + dx, z = gz + dz;

                if (!grid.TryFindNearestLayer(x, z, baseY, layerTolerance, out var cell, out float y))
                    continue;

                if (!grid.TryGetSlot(cell, out int slot)) continue;
                if ((grid.GetFlags(slot) & NavPointFlags.Passable) == 0) continue;

                var local = grid.WorldOf(cell, y);
                float d = _nexus != null
                    ? _nexus.SurfaceDistance(NavSpace.ToWorld(local))
                    : new Vector2(local.x - goal.x, local.z - goal.z).magnitude;

                if (d < inner || d > outer) continue;

                _slots.Add(cell);
                _slotRank[cell] = d;
            }
        }

        /// <summary>
        /// Order slots nearest-first so the claim loop can stop at the first free one.
        ///
        /// Distance through the FIELD rather than straight line: a slot on the far side of
        /// a wall is further to walk to even though it is near in space. Called after the
        /// field is built, because that is when those distances exist.
        /// </summary>
        private void SortSlots()
        {
            // ⚠ BY DISTANCE TO THE NEXUS, NOT THROUGH THE FIELD. The ring cells ARE the
            // field's seeds, so every one of them sits at distance zero and ranking by
            // field distance would be a tie across the whole ring — arbitrary order, and
            // "nearest free slot" would stop meaning anything.
            _slots.Sort((a, b) => _slotRank[a].CompareTo(_slotRank[b]));
        }

        // Straight-line distance from each slot to the nexus, recorded while the ring is
        // built. Kept rather than recomputed so the sort stays a cheap comparison.
        private readonly Dictionary<NavCell, float> _slotRank = new(NavCell.EqualityComparer);

        /// <summary>
        /// Give this agent the free slot nearest the nexus, or keep the one it holds.
        /// Returns false when every slot is taken.
        /// </summary>
        public bool TryClaim(NavAgent agent, ref NavCell held, ref bool holding)
        {
            // Already holding a slot that is still ours: nothing to do. Re-claiming every
            // frame would make mobs swap places whenever two were equidistant.
            if (holding && _claims.TryGetValue(held, out var owner) && owner == agent)
                return true;

            holding = false;

            for (int i = 0; i < _slots.Count; i++)
            {
                var cell = _slots[i];

                if (_claims.TryGetValue(cell, out var who) && who != null && who != agent)
                    continue;

                // Adjacent cells are 0.1 m apart and a mob is ~0.3 m wide, so "a different
                // cell" is not "a different place": claimed slots must also keep apart.
                if (TooCloseToAClaim(cell, agent)) continue;

                _claims[cell] = agent;
                held = cell;
                holding = true;
                return true;
            }

            return false;
        }

        /// <summary>Minimum spacing between claimed slots, in cells.</summary>
        public int MinSpacingCells = 3;

        private bool TooCloseToAClaim(NavCell cell, NavAgent agent)
        {
            if (MinSpacingCells <= 1) return false;

            int minSqr = MinSpacingCells * MinSpacingCells;

            foreach (var kv in _claims)
            {
                if (kv.Value == null || kv.Value == agent) continue;

                int dx = kv.Key.X - cell.X, dz = kv.Key.Z - cell.Z;
                if (dx * dx + dz * dz < minSqr) return true;
            }

            return false;
        }

        /// <summary>Give a slot back. Safe to call when none is held.</summary>
        public void Release(NavAgent agent, NavCell cell)
        {
            if (_claims.TryGetValue(cell, out var who) && who == agent)
                _claims.Remove(cell);
        }

        /// <summary>Drop claims whose owner no longer exists.</summary>
        public void PruneClaims()
        {
            if (_claims.Count == 0) return;

            _scratch.Clear();

            foreach (var kv in _claims)
                if (kv.Value == null) _scratch.Add(kv.Key);

            for (int i = 0; i < _scratch.Count; i++) _claims.Remove(_scratch[i]);
        }

        private static readonly List<NavCell> _scratch = new();
    }
}
