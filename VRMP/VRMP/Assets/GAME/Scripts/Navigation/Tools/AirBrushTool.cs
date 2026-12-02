// AirBrushTool.cs
// Paints the flying grid under the hand: trigger writes, A erases. NavBrushTool's
// stroke state machine (read its header for the non-edge start test and the resumable
// scan), applied to air gaps instead of ground points.
//
// THE PLAYER AIMS AT A SURFACE; THE GAP IS CHOSEN BY THAT SURFACE'S HEIGHT. Pointing at the
// floor of a room picks the room's gap; pointing at a roof picks the gap above the roof.
// A column holds several gaps, and the aim point is the only thing that says which one the
// player means.
//
// PAINTING AN EXISTING NODE ONLY RECOSTS IT. Its links were measured by physics and stay
// valid; re-probing a whole disc every frame would be hundreds of overlap queries a frame
// for no change. A NEW node probes its four links once, against whatever already exists
// around it — so a hand-painted corridor connects itself as it is drawn.
//
// A STROKE ACROSS A WALL PICKS UP ITS WINDOW. The column inside a wall has no gap at floor
// height, so aiming at the floor painted nothing there and a window was never crossed unless
// the player aimed at the sill. Such a column now gets its enclosed gap (the window) when that
// gap links to a node already painted next door — see PaintPassage.
//
// ⚠ ERASING IS HOW THE PLAYER CLOSES A WINDOW. Erase the nodes in the window's column and
// the link that crosses the wall goes with them; flyers then route somewhere else.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Core.Undo;

namespace VRMP.Navigation
{
    public sealed class AirBrushTool
    {
        // How far from the aimed surface a gap may start and still be "the one aimed at".
        private const float AimTolerance = 0.35f;

        private readonly List<NavCell> _cells = new();
        private readonly List<AirNodeState> _before = new();
        private readonly HashSet<NavCell> _touched = new(NavCell.EqualityComparer);
        private readonly HashSet<int> _dirtyScratch = new();
        private readonly List<NavCell> _dabCells = new();
        private readonly List<NavCell> _eraseKeys = new();
        private readonly AirSampler.Gap[] _gaps = new AirSampler.Gap[16];

        private bool _stroking;
        private bool _erasing;
        private int _scanOffset;

        // Existing nodes allowed to re-probe their missing links per dab. Each is up to four
        // overlap probes; the cap keeps a large brush over an old grid from stalling a frame.
        private const int HealPerDab = 24;
        private int _healBudget;

        public bool IsStroking => _stroking;
        public int LastDabColumns { get; private set; }

        public void Tick(NavigationController ctrl, AirNavigationSystem system, bool trigger, bool erase)
        {
            bool painting = trigger && !erase;
            bool erasing = erase && !trigger;
            bool acting = painting || erasing;

            if (acting && !_stroking) BeginStroke(erasing);

            if (_stroking && acting && ctrl.HasBrushPoint)
                Dab(ctrl, system, NavSpace.ToLocal(ctrl.BrushWorldPoint));   // grid = pivot space

            if (_stroking && !trigger && !erase) EndStroke(system);
        }

        public void Cancel()
        {
            _stroking = false;
            _cells.Clear();
            _before.Clear();
            _touched.Clear();
        }

        private void BeginStroke(bool erasing)
        {
            Cancel();
            _stroking = true;
            _erasing = erasing;
            _scanOffset = 0;
        }

        private void Dab(NavigationController ctrl, AirNavigationSystem system, Vector3 centre)
        {
            var grid = system.Grid;
            float cell = grid.CellSize;
            float radius = ctrl.BrushRadius;

            int half = Mathf.Max(1, Mathf.CeilToInt(radius / cell));
            int side = half * 2 + 1;
            int total = side * side;
            int start = _scanOffset % total;
            float radiusSq = radius * radius;

            int cx = Mathf.FloorToInt(centre.x / cell);
            int cz = Mathf.FloorToInt(centre.z / cell);

            var settings = system.SamplerSettings();
            int budget = ctrl.AirBrushColumnsPerFrame;

            // Which side of the surface the player aims from — see AirGrid.AimScore.
            bool ceilingSide = ctrl.BrushOnCeiling;
            int columns = 0, visited = 0;

            Physics.SyncTransforms();
            _dabCells.Clear();
            _healBudget = HealPerDab;

            for (; visited < total && columns < budget; visited++)
            {
                int flat = (start + visited) % total;
                int x = cx + flat % side - half;
                int z = cz + flat / side - half;

                float wx = (x + 0.5f) * cell, wz = (z + 0.5f) * cell;
                float ox = wx - centre.x, oz = wz - centre.z;
                if (ox * ox + oz * oz > radiusSq) continue;

                columns++;

                if (_erasing) Erase(grid, x, z, centre.y, ceilingSide, Mathf.Sqrt(Mathf.Max(0f, radiusSq - (ox * ox + oz * oz))));
                else Paint(grid, settings, x, z, centre.y, ceilingSide, ctrl.BrushCost);
            }

            _scanOffset = (start + visited) % total;
            LastDabColumns = columns;

            if (_dabCells.Count > 0)
                AirPaintCommand.RecomputeAround(grid, _dabCells, system.MinLinks, _dirtyScratch);
        }

        /// <summary>
        /// Erase every node in the column the brush sphere reaches — a node whose floor (where
        /// it is drawn) lies within <paramref name="halfHeight"/> of the aim height — plus the
        /// node the brush is aimed at (AirGrid.TryFindAimed), so erasing a window's column
        /// still closes it.
        ///
        /// ⚠ THE AIMED NODE, NOT TryFindByAltitude: from the second floor that matched the
        /// first floor's gap through the slab and erased it — see AirGrid.AimScore.
        ///
        /// ⚠ COLLECT FIRST, REMOVE AFTER. Remove rewrites the column's linked list (and
        /// swaps slots), so removing while walking it skips or revisits nodes.
        /// </summary>
        private void Erase(AirGrid grid, int x, int z, float aimY, bool ceilingSide, float halfHeight)
        {
            _eraseKeys.Clear();

            if (grid.TryFindAimed(x, z, aimY, ceilingSide, AimTolerance, out int picked))
                _eraseKeys.Add(grid.GetCell(picked));

            for (int s = grid.ColumnHead(x, z); s >= 0; s = grid.NextInColumn(s))
            {
                if (s == picked) continue;
                if (Mathf.Abs(grid.GetFloor(s) - aimY) <= halfHeight)
                    _eraseKeys.Add(grid.GetCell(s));
            }

            foreach (var key in _eraseKeys)
            {
                Snapshot(grid, key);
                grid.Remove(key);
                _dabCells.Add(key);
            }
        }

        private void Paint(AirGrid grid, in AirSampler.Settings settings, int x, int z, float aimY,
                           bool ceilingSide, float cost)
        {
            // Already there: recost, and HEAL — re-probe only the directions that have no
            // link yet. A seam left by an earlier stroke (a neighbour that did not exist
            // then, or a probe that failed for a reason since fixed) closes when the player
            // simply paints over it again, instead of needing an erase and repaint.
            //
            // ⚠ THE AIMED NODE, NOT TryFindByAltitude. That matched the first floor's gap
            // from the slab above it, so painting the second floor recoloured the first and
            // returned here before creating anything upstairs — see AirGrid.AimScore.
            if (grid.TryFindAimed(x, z, aimY, ceilingSide, AimTolerance, out int existing))
            {
                var key = grid.GetCell(existing);
                var flags = grid.GetFlags(existing) | AirPointFlags.Painted;
                if (!Mathf.Approximately(grid.GetCost(existing), cost) || flags != grid.GetFlags(existing))
                {
                    Snapshot(grid, key);
                    grid.SetCost(existing, cost);
                    grid.SetFlags(existing, flags);
                }

                if (_healBudget > 0 && MissingLinks(grid, existing))
                {
                    _healBudget--;
                    if (ProbeLinks(grid, settings, existing, onlyMissing: true) > 0)
                        _dabCells.Add(key);
                }
                return;
            }

            float cell = grid.CellSize;
            int n = AirSampler.SampleColumn((x + 0.5f) * cell, (z + 0.5f) * cell, settings, _gaps);

            // The same rule as the existing-node match above, so a new node and an old one
            // are never chosen by two different ideas of "the gap under the brush".
            int pick = -1;
            float best = float.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                float d = AirGrid.AimScore(_gaps[i].Floor, _gaps[i].Ceil, aimY, ceilingSide, AimTolerance);
                if (d >= best) continue;
                best = d;
                pick = i;
            }

            if (pick < 0)
            {
                PaintPassage(grid, settings, x, z, n, cost);
                return;
            }

            var g = _gaps[pick];
            var nkey = grid.KeyFor(x, z, g.Floor);

            Snapshot(grid, nkey);

            var nflags = AirPointFlags.Painted | (g.OpenSky ? AirPointFlags.OpenSky : AirPointFlags.None);
            if (!grid.Set(nkey, g.Floor, g.Ceil, cost, nflags)) return;
            if (!grid.TryGetSlot(nkey, out int slot)) return;

            _dabCells.Add(nkey);
            ProbeLinks(grid, settings, slot, onlyMissing: false);
        }

        /// <summary>
        /// A column with no gap at the aimed height — the inside of a wall — can still hold
        /// the window through it. Its gap is painted when it links to a node already painted
        /// next door. ENCLOSED gaps only: the open sky over a wall top is the fill's business,
        /// and painting it here would draw a row of passages along every wall stroked past.
        /// </summary>
        private void PaintPassage(AirGrid grid, in AirSampler.Settings settings, int x, int z, int n, float cost)
        {
            for (int i = 0; i < n; i++)
            {
                var g = _gaps[i];
                if (g.OpenSky || !HasOverlappingNeighbour(grid, x, z, g, settings.AgentSize)) continue;

                var key = grid.KeyFor(x, z, g.Floor);
                if (grid.TryGetSlot(key, out int existing))
                {
                    if (_healBudget > 0 && MissingLinks(grid, existing))
                    {
                        _healBudget--;
                        if (ProbeLinks(grid, settings, existing, onlyMissing: true) > 0)
                            _dabCells.Add(key);
                    }
                    return;
                }

                Snapshot(grid, key);
                if (!grid.Set(key, g.Floor, g.Ceil, cost, AirPointFlags.Painted)) return;
                if (!grid.TryGetSlot(key, out int slot)) return;

                // Nothing could fly into it after all — an opening narrower than the flyer.
                if (ProbeLinks(grid, settings, slot, onlyMissing: false) == 0)
                {
                    grid.Remove(key);
                    continue;
                }

                _dabCells.Add(key);
                return;
            }
        }

        private static bool HasOverlappingNeighbour(AirGrid grid, int x, int z, in AirSampler.Gap g, float agentSize)
        {
            for (int d = 0; d < 4; d++)
            for (int s = grid.ColumnHead(x + AirGrid.DirX[d], z + AirGrid.DirZ[d]); s >= 0; s = grid.NextInColumn(s))
                if (Mathf.Min(g.Ceil, grid.GetCeil(s)) - Mathf.Max(g.Floor, grid.GetFloor(s)) >= agentSize)
                    return true;
            return false;
        }

        private static bool MissingLinks(AirGrid grid, int slot)
        {
            for (int d = 0; d < 4; d++)
                if (!grid.HasLink(slot, d)) return true;
            return false;
        }

        /// <summary>
        /// Probe a node's links against every overlapping gap next door. Returns how many
        /// links were written. Refusals between height-compatible gaps go to
        /// AirNavDiagnostics, which names the collider in the log.
        /// </summary>
        // The probe itself lives in AirLinker, shared with NavSupportValidator. The brush
        // records both ends of every new link into its stroke through Snapshot; the delegate
        // is made once, not per call — this runs per dabbed column.
        private System.Action<AirGrid, NavCell> _snapshotCb;

        private int ProbeLinks(AirGrid grid, in AirSampler.Settings settings, int slot, bool onlyMissing)
        {
            _snapshotCb ??= Snapshot;
            return AirLinker.ProbeLinks(grid, settings, slot, onlyMissing, _snapshotCb);
        }

        private void Snapshot(AirGrid grid, NavCell cell)
        {
            if (!_touched.Add(cell)) return;

            _cells.Add(cell);
            _before.Add(AirNodeState.Capture(grid, cell));
        }

        private void EndStroke(AirNavigationSystem system)
        {
            _stroking = false;

            if (_cells.Count == 0) return;

            var grid = system.Grid;
            var cells = _cells.ToArray();
            var before = _before.ToArray();
            var after = new AirNodeState[cells.Length];

            bool changed = false;
            for (int i = 0; i < cells.Length; i++)
            {
                after[i] = AirNodeState.Capture(grid, cells[i]);
                if (!after[i].SameAs(before[i])) changed = true;
            }

            Cancel();

            if (!changed) return;

            GameContext.Get<UndoManager>()?.Record(
                new AirPaintCommand(grid, system.MinLinks, cells, before, after));
        }
    }
}
