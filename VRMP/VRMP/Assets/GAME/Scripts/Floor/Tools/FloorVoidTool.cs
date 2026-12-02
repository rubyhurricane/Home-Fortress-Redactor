// FloorVoidTool.cs
// Adds floor (the trigger) and cuts holes in it (A). Adding is what the floor mode is
// used for most — growing a storey out to the room's shape — so it has the trigger,
// the button every other painting action in the game uses; holes are rarer and get A.
//
// MARKS TRIANGLES DEAD, DOES NOT REMOVE THEM. Removal would need id compaction
// (breaking every stored triangle reference) or free-list churn on a per-frame
// operation. A flag is one byte, costs nothing to render past, and — the real
// win — makes undo trivial: flipping flags back is exact, whereas a genuine
// deletion would have to re-run a retriangulation that is not guaranteed to
// reproduce the same topology.
//
// TWO WAYS TO MARK, BECAUSE THEY SUIT DIFFERENT SHAPES
//   Brush     — every live triangle whose centroid falls inside the disc. Good
//               for organic shapes, and the only option on an open surface.
//   Flood     — a tap inside a region enclosed by constrained edges removes the
//               WHOLE region, with straight edges. The fill crosses ordinary
//               edges but never a constrained one.
// The tool tries flood first and falls back to brush when the fill escapes to
// the domain boundary, which means the region was not actually closed.
//
// ⚠ SINCE THE KNIFE WAS REMOVED, FLOOD EFFECTIVELY NEVER FIRES. Nothing creates
// interior constrained edges any more — only the domain rim and the borders of
// existing holes carry the flag — so a fill started anywhere on an intact floor
// reaches the rim and the tool falls back to the disc. The code is kept because
// the fallback IS the correct behaviour for an open surface, it costs one flood
// per tap and nothing per frame, and a hole's own border is constrained: tapping
// inside an already-cut region still takes it whole. Restoring a cutting tool
// would make flood live again with no further work.
//
// A CUTS, TRIGGER ADDS — two independent buttons. Holding both cancels out and does
// nothing. (Until the tools were merged this was trigger = cut, grip = restore; the
// grip now pulls the relief, see FloorBrushTool.)

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.Floor.Geometry;

namespace VRMP.Floor
{
    /// <summary>What the Void tool's buttons are asking for this frame. Read by
    /// FloorVoidPreview to show only what the held button will do.</summary>
    public enum VoidAction { None, Cutting, Adding, Cancelled }

    public class FloorVoidTool
    {
        private bool _stroking;
        private FloorLevel _level;

        /// <summary>The buttons' request as of the last Tick. None while idle,
        /// which the preview reads as "show both".</summary>
        public VoidAction CurrentAction { get; private set; }

        // Triangles this stroke changed, so undo can flip exactly those back.
        private readonly List<int> _changed = new(256);
        private readonly HashSet<int> _changedSet = new();

        // Flood-fill scratch.
        private readonly Stack<int> _fillStack = new(256);
        private readonly HashSet<int> _visited = new();
        private readonly List<int> _region = new(256);

        /// <summary>True from a cut or add starting until both buttons are up.</summary>
        public bool Stroking => _stroking;

        /// <summary>Triangles this stroke has changed so far; empty between strokes.
        /// The preview reads it to keep showing the floor the trigger has just added —
        /// by the time it draws, this frame's growth is already done, so a dry run of
        /// the next frame finds nothing left to add under the disc.</summary>
        public IReadOnlyList<int> StrokeChanged => _changed;

        /// <summary>
        /// <paramref name="cut"/> (A) cuts, <paramref name="add"/> (trigger) fills holes
        /// back in and grows the floor past its edge — two independent buttons, two
        /// directions of one action.
        ///
        /// Holding both at once cancels out and does nothing, which is the honest
        /// answer to a contradictory instruction.
        /// </summary>
        public void Tick(FloorController ctrl, FloorSystem system, bool cut, bool add)
        {
            var level = system.ActiveLevel;
            if (level?.Data == null) { Cancel(); return; }

            if (!ctrl.HasBrushPoint)
            {
                CurrentAction = VoidAction.None;
                if (_stroking) EndStroke(level);
                ctrl.SetStrokeActive(false);
                return;
            }

            bool cutting = cut && !add;
            bool restoring = add && !cut;
            bool acting = cutting || restoring;

            CurrentAction = cutting ? VoidAction.Cutting
                          : restoring ? VoidAction.Adding
                          : cut && add ? VoidAction.Cancelled
                          : VoidAction.None;

            // A stroke spans from action starting to both buttons being released,
            // so switching direction mid-gesture stays ONE undo entry — the player
            // is still working the same opening.
            //
            // THE TEST IS "acting AND NOT ALREADY STROKING", not "acting and no
            // button was down last frame". Those differ in one real case: holding
            // BOTH buttons (which cancels out and does nothing) and then releasing
            // one. A button was down throughout, so an edge-based test never fires
            // and the tool stays dead until everything is released — it reads as
            // the tool having jammed.
            if (acting && !_stroking)
            {
                BeginStroke(level);

                // A tap inside a closed region takes the whole region in one go.
                // Only when the stroke starts: doing it every frame would keep
                // re-filling as the hand drifts, which is not what "tap" means.
                // Meaningless off the mesh, where there is no region to be inside of.
                if (!ctrl.AimingOffMesh)
                    TryFloodFill(ctrl, level, restore: restoring);
            }

            // The disc acts wherever it is, ON the mesh or not. "Off the mesh" means
            // the ray found no live floor under it — which is exactly what a HOLE is:
            // aiming into the middle of a cut-out, the ray falls through it, and the
            // old rule (paint only on the mesh) refused to fill it back in until the
            // disc's centre happened to touch the hole's rim. It showed no preview
            // either, so it read as the trigger working only sometimes. The off-mesh
            // point is on the plane of the floor nearest the aim
            // (FloorSystem.TryAimPastEdge), so the disc is where the player sees it.
            if (acting)
                PaintDisc(ctrl, level, restore: restoring);

            // Adding also GROWS the floor outward past its current edge, so the same
            // button both fills holes back in and extends the rim — one gesture,
            // "put floor here", whether or not floor used to be there.
            if (restoring) GrowEdge(ctrl, level);

            if (!cut && !add && _stroking) EndStroke(level);

            // The void tool flags triangles rather than moving them, so the surface
            // under the ray does not rise — but growth DOES change what the ray can
            // hit, so the same latch keeps the disc where it was aimed.
            ctrl.SetStrokeActive(_stroking);
        }

        private void BeginStroke(FloorLevel level)
        {
            _stroking = true;
            _level = level;
            _changed.Clear();
            _changedSet.Clear();
            _wasNew.Clear();
            _settled.Clear();
            level.Data.FillLiveVertices(_liveAtStart);
        }

        /// <summary>Mark or unmark every live triangle whose centroid is inside the
        /// brush disc.</summary>
        private void PaintDisc(FloorController ctrl, FloorLevel level, bool restore)
        {
            var data = level.Data;
            float r = ctrl.BrushRadius;
            float r2 = r * r;
            Vector3 p = LocalBrushPoint(ctrl, level);

            bool any = false;

            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;

                // Restoring looks at holes, removing looks at live triangles.
                if (restore ? !data.IsHole(t) : data.IsHole(t)) continue;

                CentroidXZ(data, t, out float cx, out float cz);
                float dx = cx - p.x, dz = cz - p.z;
                if (dx * dx + dz * dz > r2) continue;

                Record(t);
                data.SetHole(t, !restore);
                if (restore) SettleDeadCorners(data, t, p.y);
                any = true;
            }

            if (any) level.Rebuild(withCollider: false);
        }

        /// <summary>
        /// Put the corners of a triangle the trigger has just brought back at the
        /// height the ray landed at — but only corners that carried NO visible floor
        /// when the stroke began.
        ///
        /// A cut keeps the triangle's vertices at the height the floor had then. Lift
        /// or lower the storey, or sculpt around the hole, and the hole's own
        /// vertices do not follow; restoring it put the floor back at that stale
        /// height — a step up or down where the player had pointed at flat floor. A
        /// corner shared with live floor is never moved: that floor stays as it is,
        /// and the restored patch meets it there.
        ///
        /// Each corner is set once per stroke, to the height of the moment it was
        /// first restored, so a sweep does not keep re-levelling what it already put
        /// down. FloorMeshData.GrowDisc applies the same rule to the dead vertices it
        /// reuses.
        /// </summary>
        private void SettleDeadCorners(FloorMeshData data, int t, float height)
        {
            for (int k = 0; k < 3; k++)
            {
                int v = data.TV(t, k);
                if (v < _liveAtStart.Count && _liveAtStart[v]) continue;
                if (v >= _liveAtStart.Count) continue;   // made by this stroke's growth
                if (!_settled.Add(v)) continue;
                data.SetVY(v, height);
            }
        }

        // Which vertices carried visible floor when the stroke began, and which dead
        // ones this stroke has already set. See SettleDeadCorners.
        private readonly List<bool> _liveAtStart = new(1024);
        private readonly HashSet<int> _settled = new();

        /// <summary>
        /// Take the whole region the cursor is standing in, if it is enclosed by
        /// constrained edges. Returns false when the region is open, so the caller
        /// falls back to brushing.
        /// </summary>
        private bool TryFloodFill(FloorController ctrl, FloorLevel level, bool restore)
        {
            var data = level.Data;
            Vector3 p = LocalBrushPoint(ctrl, level);

            int seed = PointLocation.Locate(data, p.x, p.z, -1);
            if (seed == PointLocation.Outside) return false;
            if (restore ? !data.IsHole(seed) : data.IsHole(seed)) return false;

            _visited.Clear();
            _region.Clear();
            _fillStack.Clear();
            _fillStack.Push(seed);
            _visited.Add(seed);

            bool enclosed = true;

            while (_fillStack.Count > 0)
            {
                int t = _fillStack.Pop();
                _region.Add(t);

                for (int e = 0; e < 3; e++)
                {
                    int n = data.TN(t, e);

                    // Reaching the domain rim means the region runs to the edge of
                    // the world, so it is not an enclosed shape.
                    //
                    // This is checked BEFORE the constrained test, and that ordering
                    // is the whole trick: SeedQuad marks the outer boundary as
                    // constrained (so it is never flipped away), which means a fill
                    // that walks to the world's edge would otherwise stop there and
                    // report success. Tapping outside the rectangle then "enclosed"
                    // the entire rest of the floor and deleted it.
                    if (n < 0)
                    {
                        enclosed = false;
                        break;
                    }

                    // A knife line is the wall of the region — that is exactly what
                    // makes "cut a rectangle, tap inside" work.
                    if (data.IsConstrained(t, e)) continue;

                    if (!data.IsPresent(n)) continue;
                    if (restore ? !data.IsHole(n) : data.IsHole(n)) continue;
                    if (!_visited.Add(n)) continue;

                    _fillStack.Push(n);
                }

                if (!enclosed) break;
            }

            if (!enclosed) return false;

            for (int i = 0; i < _region.Count; i++)
            {
                Record(_region[i]);
                data.SetHole(_region[i], !restore);
                if (restore) SettleDeadCorners(data, _region[i], p.y);
            }

            level.Rebuild(withCollider: false);
            return true;
        }

        /// <summary>
        /// The brush point in the level's own space — the space FloorMeshData's
        /// vertices are in. Levels sit under WorldPivot, which the room positioner
        /// moves, so the world point matches the mesh only until the room is first
        /// repositioned; after that the tool would cut and grow off to one side of
        /// where it aims. FloorBrushTool converts the same way.
        /// </summary>
        private static Vector3 LocalBrushPoint(FloorController ctrl, FloorLevel level) =>
            level.transform.InverseTransformPoint(ctrl.BrushWorldPoint);

        private void Record(int t)
        {
            if (_changedSet.Add(t)) _changed.Add(t);
        }

        /// <summary>
        /// Extend the floor onto grid cells the disc covers beyond its current edge.
        ///
        /// UNDO REMOVES GROWN TRIANGLES BY FLAGGING THEM AS HOLES, not by deleting
        /// them. FloorVoidCommand restores a recorded triangle's hole flag, and a
        /// triangle that did not exist before the stroke is recorded with a "before"
        /// state of hole — so undoing makes it invisible and non-colliding, which is
        /// indistinguishable from it never having been there. Genuinely deleting it
        /// would mean re-deriving the neighbour graph inside the undo command, for a
        /// result the player cannot tell apart.
        ///
        /// The cost is a few dead triangles kept in the array after an undo. They are
        /// reused by the free list on the next cut, and they cost one byte each.
        /// </summary>
        private void GrowEdge(FloorController ctrl, FloorLevel level)
        {
            float cell = level.GridCell;
            if (cell <= 0f) return;   // a bare quad has no lattice to grow on

            var data = level.Data;
            Vector3 p = LocalBrushPoint(ctrl, level);

            // Snapshot which slots hold geometry BEFORE growing.
            //
            // Scanning "from the old capacity upward" afterwards is not enough:
            // AddTriangle reuses free-list slots BELOW it, so new triangles can land
            // anywhere in the array. That exact assumption once rolled back every
            // valid knife cut, and it would silently lose grown cells here.
            _presentBefore.Clear();
            for (int t = 0; t < data.TriangleCapacity; t++)
                if (data.IsPresent(t)) _presentBefore.Add(t);

            // New floor goes at the height the ray landed at: on the floor, the hit
            // point; past its edge or into a hole, the plane of the nearest floor
            // (FloorSystem.TryAimPastEdge). Live vertices keep theirs.
            int added = data.GrowDisc(p.x, p.z, ctrl.BrushRadius, cell, p.y);
            if (added == 0) return;

            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsPresent(t)) continue;
                if (_presentBefore.Contains(t)) continue;
                _wasNew.Add(t);
                Record(t);

                // Growth has already put these corners where they belong (GrowDisc
                // sets dead ones it reuses). Restoring a neighbouring hole later in
                // the same stroke must not move them again.
                _settled.Add(data.TV(t, 0));
                _settled.Add(data.TV(t, 1));
                _settled.Add(data.TV(t, 2));
            }

            level.Rebuild(withCollider: false);
        }

        // Triangles created by growth during this stroke. FloorVoidCommand derives
        // "before" as the inverse of "after", which is exactly right for these: they
        // end the stroke not-a-hole, so undo flags them AS a hole and they vanish.
        private readonly HashSet<int> _wasNew = new();

        // Which slots held geometry before a grow, so the new ones can be identified
        // wherever the free list placed them.
        private readonly HashSet<int> _presentBefore = new();

        private static void CentroidXZ(FloorMeshData data, int t, out float cx, out float cz)
        {
            int v0 = data.TV(t, 0), v1 = data.TV(t, 1), v2 = data.TV(t, 2);
            cx = (data.VX(v0) + data.VX(v1) + data.VX(v2)) / 3f;
            cz = (data.VZ(v0) + data.VZ(v1) + data.VZ(v2)) / 3f;
        }

        private void EndStroke(FloorLevel level)
        {
            _stroking = false;

            if (_changed.Count == 0) { _level = null; return; }

            // The one collider cook of the stroke — a hole has to be a hole in the
            // physics too, or the player walks on air over a basement.
            level.Rebuild(withCollider: true);

            var data = level.Data;
            var after = new bool[_changed.Count];
            for (int i = 0; i < _changed.Count; i++)
                after[i] = data.IsHole(_changed[i]);

            var cmd = new FloorVoidCommand(level, _changed.ToArray(), after);
            var undo = GameContext.Get<UndoManager>();
            if (undo != null) undo.Record(cmd);

            _changed.Clear();
            _changedSet.Clear();
            _wasNew.Clear();
            _level = null;
        }

        public void Cancel()
        {
            if (_stroking && _level != null) EndStroke(_level);
            _stroking = false;
            CurrentAction = VoidAction.None;
            _level = null;
            _changed.Clear();
            _changedSet.Clear();
            _wasNew.Clear();
        }
    }
}
