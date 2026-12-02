// NavBrushTool.cs
// Paints navigation points under the hand: trigger writes, A erases.
//
// THE STROKE STATE LIVES HERE, NOT IN THE CONTROLLER. The controller passes raw held
// booleans every frame and this decides what a stroke is — the same split FloorBrushTool
// uses, and for the same reason: the controller should not need to know that releasing
// one of two held buttons is not the end of a stroke.
//
// ⚠ A STROKE BEGINS ON `acting && !_stroking`, WHICH IS NOT AN EDGE TEST.
// FloorBrushTool documents the bug this avoids and it applies verbatim: hold trigger and
// A together (they cancel out), then release one. An edge-based test never fires,
// because the button that is now acting was already down — and the brush reads as jammed.
//
// POINTS ARE CREATED ON THE FLY. The brush does not merely recolour points the auto fill
// found; it raycasts and adds what is missing. That is what lets the player build a mesh
// entirely by hand, starting from nothing.
//
// IT RAYCASTS ON A BUDGET. A 0.5 m disc at 0.10 m cells is ~78 columns, at 0.05 m it is
// ~314. Re-casting all of them at 72 Hz is tens of thousands of rays a second, so columns
// remember when they were last sampled and the per-frame count is capped.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Core.Undo;

namespace VRMP.Navigation
{
    public sealed class NavBrushTool
    {
        // Per-stroke record, for the undo command. Lazily filled: an entry appears the
        // first time the stroke touches that cell, so the "before" state is genuinely the
        // state before this stroke rather than before the last dab.
        private readonly List<NavCell> _cells = new();
        private readonly List<float> _beforeY = new(), _beforeCost = new();
        private readonly List<NavPointFlags> _beforeFlags = new();
        private readonly HashSet<NavCell> _touched = new(NavCell.EqualityComparer);

        // Reused per dab so a stroke does not allocate per frame.
        private readonly HashSet<NavCell> _dirty = new(NavCell.EqualityComparer);
        private readonly NavSampler.Sample[] _samples = new NavSampler.Sample[8];

        private bool _stroking;
        private bool _erasing;

        // Where the next dab resumes its scan — see Dab.
        private int _scanOffset;

        /// <summary>True while a stroke is in progress. The controller publishes the aim
        /// point differently during one.</summary>
        public bool IsStroking => _stroking;

        /// <summary>Columns sampled by the most recent dab — shown in the status text so
        /// the player can see the brush working.</summary>
        public int LastDabColumns { get; private set; }

        /// <summary>
        /// Drive the brush for one frame.
        ///
        /// <paramref name="trigger"/> paints, <paramref name="erase"/> (A) erases. Both held
        /// cancel out and do nothing, which is deliberate: it gives the player a way to
        /// hold position without committing, and it is the state the non-edge start test
        /// above exists to survive.
        /// </summary>
        public void Tick(NavigationController ctrl, NavigationSystem system,
                         bool trigger, bool erase)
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
            _beforeY.Clear();
            _beforeCost.Clear();
            _beforeFlags.Clear();
            _touched.Clear();
        }

        // --- Stroke ---------------------------------------------------------------------

        private void BeginStroke(bool erasing)
        {
            _stroking = true;
            _erasing = erasing;
            _scanOffset = 0;

            _cells.Clear();
            _beforeY.Clear();
            _beforeCost.Clear();
            _beforeFlags.Clear();
            _touched.Clear();
        }

        /// <summary>
        /// One frame of painting: sample the columns under the disc and write the result.
        ///
        /// The disc is walked in GRID CELLS rather than by stepping a world-space radius,
        /// so the points land exactly on the lattice and repeated dabs over the same spot
        /// hit the same cells instead of drifting.
        /// </summary>
        private void Dab(NavigationController ctrl, NavigationSystem system, Vector3 centre)
        {
            var grid = system.Grid;
            float cell = grid.CellSize;
            float radius = ctrl.BrushRadius;

            int half = Mathf.Max(1, Mathf.CeilToInt(radius / cell));
            float radiusSq = radius * radius;

            var centreCell = NavCell.FromWorld(centre, cell);
            var settings = system.SamplerSettings(centre.y);

            _dirty.Clear();
            int budget = ctrl.BrushRaysPerFrame;
            int columns = 0;

            // ⚠ WHERE THE SCAN RESUMES FROM, so a big brush covers its whole disc.
            //
            // The loop walks rows top to bottom and stops at the ray budget. At a 2 m
            // radius the disc is ~1250 columns against a budget of 128, so it always
            // painted the same tenth — the first few rows — and the rest of the circle
            // never got touched no matter how long the trigger was held.
            //
            // Carrying an offset across frames makes each dab continue where the last one
            // stopped, so a held brush sweeps the entire disc in a few frames rather than
            // repainting one edge forever. Reset per stroke, not per dab: within a stroke
            // the aim moves slowly and continuing is what gives full coverage.
            int total = (half * 2 + 1) * (half * 2 + 1);
            int start = total > 0 ? _scanOffset % total : 0;
            int visited = 0;

            // Auto Sync Transforms is off project-wide, so a collider moved from script
            // this frame still reports its old pose. Once per dab, not per ray.
            Physics.SyncTransforms();

            // ONE flat loop over the square, entered at the carried offset and wrapping
            // once. Two nested loops cannot resume mid-row without extra bookkeeping that
            // is easy to get subtly wrong.
            int side = half * 2 + 1;

            for (; visited < total && columns < budget; visited++)
            {
                int flat = (start + visited) % total;
                int dz = (flat / side) - half;
                int dx = (flat % side) - half;

                {
                    float wx = (centreCell.X + dx + 0.5f) * cell;
                    float wz = (centreCell.Z + dz + 0.5f) * cell;

                    // Round disc, not a square — the player is aiming a brush, and a
                    // square one would paint corners they never pointed at.
                    float ox = wx - centre.x;
                    float oz = wz - centre.z;
                    if (ox * ox + oz * oz > radiusSq) continue;

                    if (_erasing)
                    {
                        // The sphere's half-height at this column: what the highlight
                        // lights here (NavPoints.shader measures 3D distance).
                        float halfHeight = Mathf.Sqrt(Mathf.Max(0f, radiusSq - (ox * ox + oz * oz)));
                        EraseColumn(grid, centreCell.X + dx, centreCell.Z + dz, centre.y,
                                    Mathf.Max(halfHeight, system.MaxStep));
                        columns++;
                        continue;
                    }

                    int n = NavSampler.SampleColumn(wx, wz, settings, _samples);
                    columns++;

                    for (int i = 0; i < n; i++)
                    {
                        // Only layers near the aim point. Without this a dab on the ground
                        // also paints the balcony overhead, because the column ray found
                        // it too.
                        if (Mathf.Abs(_samples[i].Point.y - centre.y) > system.MaxStep) continue;

                        var target = NavCell.FromWorld(_samples[i].Point, cell);

                        Snapshot(grid, target);
                        grid.Set(target, _samples[i].Point.y, ctrl.BrushCost,
                                 NavPointFlags.Painted);

                        NavGrid.AddDirtyRing(target, _dirty);
                    }
                }
            }

            // Remember where to pick up next frame. Only advanced by what was actually
            // visited, so a disc smaller than the budget simply wraps and the offset
            // stays meaningless — which is correct, it had already covered everything.
            _scanOffset = total > 0 ? (start + visited) % total : 0;

            LastDabColumns = columns;

            // Passability over the touched points AND their one-ring: creating a point
            // changes whether its neighbours are passable too, and a lone speck becomes
            // passable once the brush fills in around it.
            foreach (var c in _dirty)
                grid.RecomputePassability(c, system.MaxStep, system.MinNeighbours);
        }

        /// <summary>
        /// Erase EVERY point in this column within <paramref name="tolerance"/> of the aim
        /// height — not just the nearest one.
        ///
        /// ⚠ THE ERASER IS THE SPHERE THE HIGHLIGHT DRAWS. It used to take one point per
        /// column within MaxStep of the surface the ray hit, so on stairs, slopes and the
        /// level next door the points stayed lit and stayed put. The caller passes the
        /// sphere's half-height at this column, floored at MaxStep so the eraser never
        /// removes less than it did before.
        /// </summary>
        private void EraseColumn(NavGrid grid, int x, int z, float aroundY, float tolerance)
        {
            float cell = grid.CellSize;
            int centre = Mathf.FloorToInt(aroundY / cell);
            int span = Mathf.CeilToInt(tolerance / cell) + 1;

            for (int dy = -span; dy <= span; dy++)
            {
                var candidate = new NavCell(x, centre + dy, z);
                if (!grid.TryGet(candidate, out float y, out _, out _)) continue;
                if (Mathf.Abs(y - aroundY) > tolerance) continue;

                Snapshot(grid, candidate);
                grid.Remove(candidate);

                NavGrid.AddDirtyRing(candidate, _dirty);
            }
        }

        /// <summary>
        /// Record a cell's state, once per stroke.
        ///
        /// NaN cost means the point did not exist — see NavPaintCommand.
        /// </summary>
        private void Snapshot(NavGrid grid, NavCell cell)
        {
            if (!_touched.Add(cell)) return;

            _cells.Add(cell);

            if (grid.TryGet(cell, out float y, out float cost, out var flags))
            {
                _beforeY.Add(y);
                _beforeCost.Add(cost);
                _beforeFlags.Add(flags);
            }
            else
            {
                _beforeY.Add(0f);
                _beforeCost.Add(float.NaN);
                _beforeFlags.Add(NavPointFlags.None);
            }
        }

        /// <summary>
        /// Finish the stroke and hand it to undo.
        ///
        /// A stroke that changed nothing produces NO command: a stray trigger tap must not
        /// consume an undo slot, which is the same judgement FloorBrushTool makes.
        /// </summary>
        private void EndStroke(NavigationSystem system)
        {
            _stroking = false;

            if (_cells.Count == 0) return;

            var grid = system.Grid;
            int n = _cells.Count;

            var cells = _cells.ToArray();
            var beforeY = _beforeY.ToArray();
            var beforeCost = _beforeCost.ToArray();
            var beforeFlags = _beforeFlags.ToArray();

            var afterY = new float[n];
            var afterCost = new float[n];
            var afterFlags = new NavPointFlags[n];

            bool changed = false;

            for (int i = 0; i < n; i++)
            {
                if (grid.TryGet(cells[i], out float y, out float cost, out var flags))
                {
                    afterY[i] = y;
                    afterCost[i] = cost;
                    afterFlags[i] = flags;
                }
                else
                {
                    afterY[i] = 0f;
                    afterCost[i] = float.NaN;
                    afterFlags[i] = NavPointFlags.None;
                }

                if (float.IsNaN(beforeCost[i]) != float.IsNaN(afterCost[i])
                    || (!float.IsNaN(beforeCost[i])
                        && (!Mathf.Approximately(beforeCost[i], afterCost[i])
                            || !Mathf.Approximately(beforeY[i], afterY[i]))))
                    changed = true;
            }

            Cancel();

            if (!changed) return;

            var undo = GameContext.Get<UndoManager>();
            if (undo == null) return;

            // Record, not Execute: the points are already painted.
            undo.Record(new NavPaintCommand(
                grid, system.MaxStep, system.MinNeighbours,
                cells, beforeY, beforeCost, beforeFlags,
                afterY, afterCost, afterFlags));
        }
    }
}
