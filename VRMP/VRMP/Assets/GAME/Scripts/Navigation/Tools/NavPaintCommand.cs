// NavPaintCommand.cs
// One brush stroke, undone and redone as a unit.
//
// ONE STROKE = ONE UNDO ENTRY, and it goes through UndoManager.Record rather than
// Execute: by the time the stroke ends the points are already painted, so Execute would
// apply them a second time. That is the same split FloorBrushTool relies on.
//
// THE "BEFORE" SNAPSHOT IS LAZY, captured the first time the stroke touches a cell. A
// snapshot taken up front would have to guess which cells the stroke will reach, and a
// stroke reaches wherever the player drags it.
//
// float.NaN IN THE COST MEANS "THE POINT DID NOT EXIST".
// A sentinel rather than a parallel bool array: the arrays are already parallel and one
// more would be a fourth thing to keep in step. NaN is safe here because a cost is never
// legitimately NaN — it comes from a brush constant or from the file, both finite.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Navigation
{
    public sealed class NavPaintCommand : IUndoableCommand
    {
        private readonly NavGrid _grid;
        private readonly float _maxStep;
        private readonly int _minNeighbours;

        private readonly NavCell[] _cells;
        private readonly float[] _beforeY, _beforeCost;
        private readonly NavPointFlags[] _beforeFlags;
        private readonly float[] _afterY, _afterCost;
        private readonly NavPointFlags[] _afterFlags;

        // Reused across Execute/Undo: the ring is the same set every time, and rebuilding
        // it per call would allocate on every undo press.
        private readonly HashSet<NavCell> _dirty = new(NavCell.EqualityComparer);

        public NavPaintCommand(NavGrid grid, float maxStep, int minNeighbours,
                               NavCell[] cells,
                               float[] beforeY, float[] beforeCost, NavPointFlags[] beforeFlags,
                               float[] afterY, float[] afterCost, NavPointFlags[] afterFlags)
        {
            _grid = grid;
            _maxStep = maxStep;
            _minNeighbours = minNeighbours;

            _cells = cells;
            _beforeY = beforeY;
            _beforeCost = beforeCost;
            _beforeFlags = beforeFlags;
            _afterY = afterY;
            _afterCost = afterCost;
            _afterFlags = afterFlags;
        }

        /// <summary>
        /// Checks CAPACITY, not just null.
        ///
        /// A redo that would push the grid past its ceiling is not applicable — and the
        /// project's convention is explicit that IsValid must test bounds rather than
        /// merely that the target still exists.
        /// </summary>
        public bool IsValid
        {
            get
            {
                if (_grid == null || _cells == null) return false;

                int wouldCreate = 0;
                for (int i = 0; i < _cells.Length; i++)
                    if (!float.IsNaN(_afterCost[i]) && !_grid.Contains(_cells[i]))
                        wouldCreate++;

                return _grid.Count + wouldCreate <= NavGrid.MaxPoints;
            }
        }

        public void Execute() => Apply(_afterY, _afterCost, _afterFlags);

        public void Undo() => Apply(_beforeY, _beforeCost, _beforeFlags);

        /// <summary>
        /// Restore one side of the stroke.
        ///
        /// Passability is recomputed over the touched cells AND their one-ring at the end,
        /// not per cell: creating or removing a point changes its neighbours' passability
        /// too, and doing it per cell would judge a neighbour before the rest of the
        /// stroke had been applied around it.
        /// </summary>
        private void Apply(float[] y, float[] cost, NavPointFlags[] flags)
        {
            _dirty.Clear();

            for (int i = 0; i < _cells.Length; i++)
            {
                var cell = _cells[i];
                NavGrid.AddDirtyRing(cell, _dirty);

                if (float.IsNaN(cost[i]))
                {
                    _grid.Remove(cell);
                    continue;
                }

                _grid.Set(cell, y[i], cost[i], flags[i]);
            }

            foreach (var cell in _dirty)
                _grid.RecomputePassability(cell, _maxStep, _minNeighbours);
        }
    }
}
