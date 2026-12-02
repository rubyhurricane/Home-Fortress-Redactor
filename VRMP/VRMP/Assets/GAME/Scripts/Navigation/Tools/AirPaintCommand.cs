// AirPaintCommand.cs
// One stroke of the flying-grid brush, undone and redone as a unit. NavPaintCommand's
// contract — Record not Execute, lazy "before" snapshot — plus links.
//
// A NODE'S STATE INCLUDES ALL ITS LINKS — as many a side as it has (see AirGrid's Links).
// Restoring a node without them would bring back a gap nothing connects to. Links are
// symmetric in the grid, so restoring them from either end is enough — which is why Apply
// runs in three passes: removals (which clear the neighbours' ends too), then nodes, then
// links once every node they could point at exists.

using System.Collections.Generic;
using VRMP.Core.Undo;

namespace VRMP.Navigation
{
    /// <summary>One link as a node's recorded state holds it.</summary>
    public struct AirLinkState
    {
        public int Dir;
        public float Lo, Hi;
    }

    /// <summary>Everything about one flying node that a stroke can change.</summary>
    public struct AirNodeState
    {
        public bool Exists;
        public float Floor, Ceil, Cost;
        public AirPointFlags Flags;

        /// <summary>Every link, all four directions. Null when there are none.</summary>
        public AirLinkState[] Links;

        public static AirNodeState Capture(AirGrid grid, NavCell cell)
        {
            var s = new AirNodeState();
            if (!grid.TryGetSlot(cell, out int slot)) return s;

            s.Exists = true;
            s.Floor = grid.GetFloor(slot);
            s.Ceil = grid.GetCeil(slot);
            s.Cost = grid.GetCost(slot);
            s.Flags = grid.GetFlags(slot) & ~AirPointFlags.Passable;

            int n = 0;
            for (int d = 0; d < 4; d++)
            for (int l = grid.FirstLink(slot, d); l >= 0; l = grid.NextLink(l))
                n++;

            if (n == 0) return s;

            s.Links = new AirLinkState[n];
            int i = 0;
            for (int d = 0; d < 4; d++)
            for (int l = grid.FirstLink(slot, d); l >= 0; l = grid.NextLink(l))
            {
                grid.TryGetLink(slot, d, l, out float lo, out float hi, out _);
                s.Links[i++] = new AirLinkState { Dir = d, Lo = lo, Hi = hi };
            }

            return s;
        }

        public bool SameAs(in AirNodeState o)
        {
            if (Exists != o.Exists) return false;
            if (!Exists) return true;

            if (Floor != o.Floor || Ceil != o.Ceil || Cost != o.Cost || Flags != o.Flags) return false;

            int a = Links?.Length ?? 0, b = o.Links?.Length ?? 0;
            if (a != b) return false;

            // Order-free: a restore may rebuild a chain in a different order.
            for (int i = 0; i < a; i++)
            {
                bool found = false;
                for (int j = 0; j < b && !found; j++)
                    found = Links[i].Dir == o.Links[j].Dir && Links[i].Lo == o.Links[j].Lo && Links[i].Hi == o.Links[j].Hi;
                if (!found) return false;
            }

            return true;
        }
    }

    public sealed class AirPaintCommand : IUndoableCommand
    {
        private readonly AirGrid _grid;
        private readonly int _minLinks;
        private readonly NavCell[] _cells;
        private readonly AirNodeState[] _before;
        private readonly AirNodeState[] _after;

        private readonly HashSet<int> _dirty = new();

        public AirPaintCommand(AirGrid grid, int minLinks, NavCell[] cells,
                               AirNodeState[] before, AirNodeState[] after)
        {
            _grid = grid;
            _minLinks = minLinks;
            _cells = cells;
            _before = before;
            _after = after;
        }

        public bool IsValid
        {
            get
            {
                if (_grid == null || _cells == null) return false;

                int wouldCreate = 0;
                for (int i = 0; i < _cells.Length; i++)
                    if (_after[i].Exists && !_grid.Contains(_cells[i])) wouldCreate++;

                return _grid.Count + wouldCreate <= AirGrid.MaxPoints;
            }
        }

        public void Execute() => Apply(_after);
        public void Undo() => Apply(_before);

        private void Apply(AirNodeState[] states)
        {
            for (int i = 0; i < _cells.Length; i++)
                if (!states[i].Exists) _grid.Remove(_cells[i]);

            for (int i = 0; i < _cells.Length; i++)
            {
                if (!states[i].Exists) continue;
                var s = states[i];
                _grid.Set(_cells[i], s.Floor, s.Ceil, s.Cost, s.Flags);
            }

            for (int i = 0; i < _cells.Length; i++)
            {
                if (!states[i].Exists || !_grid.TryGetSlot(_cells[i], out int slot)) continue;

                // Exactly the recorded links: drop them all, put each back. A link to a node
                // also in this command is restored from both ends, identically.
                _grid.ClearLinks(slot);
                var links = states[i].Links;
                if (links == null) continue;

                foreach (var link in links) _grid.SetLink(slot, link.Dir, link.Lo, link.Hi);
            }

            RecomputeAround(_grid, _cells, _minLinks, _dirty);
        }

        /// <summary>
        /// Recompute passability for the touched nodes and every node in the four columns
        /// around each — a link appearing or vanishing changes the far end too.
        /// </summary>
        internal static void RecomputeAround(AirGrid grid, IReadOnlyList<NavCell> cells, int minLinks,
                                             HashSet<int> scratch)
        {
            scratch.Clear();

            for (int i = 0; i < cells.Count; i++)
            {
                var c = cells[i];
                AddColumn(grid, c.X, c.Z, scratch);
                for (int d = 0; d < 4; d++)
                    AddColumn(grid, c.X + AirGrid.DirX[d], c.Z + AirGrid.DirZ[d], scratch);
            }

            foreach (int slot in scratch) grid.RecomputePassability(slot, minLinks);
        }

        private static void AddColumn(AirGrid grid, int x, int z, HashSet<int> into)
        {
            for (int s = grid.ColumnHead(x, z); s >= 0; s = grid.NextInColumn(s)) into.Add(s);
        }
    }
}
