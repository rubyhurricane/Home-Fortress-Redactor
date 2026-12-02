// DraggableWall.cs
// Drag behaviour for walls. Floor anchoring (base on the floor, never tilts, no in-hand
// grab) comes from DraggableGrounded; this adds what only walls have — joints: dragging
// a wall pulls its joined neighbours along, and the undo entry carries them.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Parallelepiped
{
    public class DraggableWall : DraggableGrounded
    {
        // Furniture on the floor turns with the hand; a wall does not. It carries joints
        // and drags its neighbours along, so it is turned by the stick alone.
        protected override bool TurnsWithHandYaw => false;

        /// <summary>
        /// Drag, then pull any joined neighbours back onto their shared joints.
        ///
        /// The order matters: base.UpdateDrag runs ConstrainTarget, which is what actually
        /// settles this wall's position for the frame. Propagating first would have the
        /// neighbours chase a position one frame stale. It also means the two never run
        /// concurrently on the same wall, so joint propagation cannot fight the floor
        /// re-seating — each stretched neighbour re-seats itself inside StretchEndTo.
        /// </summary>
        public override void UpdateDrag()
        {
            base.UpdateDrag();

            var data = GetComponent<WallDataTag>();
            if (data != null) WallJointSolver.PropagateFrom(data);
        }

        /// <summary>
        /// A wall stands on the FLOOR and on nothing else.
        ///
        /// The inherited version raycasts down and takes the highest collider, so a table,
        /// a cabinet or another wall under the wall's centre became "ground" and the wall
        /// jumped onto it. The floor is a known triangulation, so ask it directly: nothing
        /// that is not floor can be returned, whatever layer it sits on.
        /// </summary>
        protected override bool TryFindFloorY(Vector3 desired, out float floorY)
        {
            // No floor system (a bare test scene): keep the old behaviour rather than
            // leave walls with nothing to stand on.
            if (!VRMP.Floor.FloorProbe.Available) return base.TryFindFloorY(desired, out floorY);

            // THE WALL STANDS ON THE FLOOR IT WAS BUILT ON, and only that one. Searching all
            // storeys for the highest one in reach made a wall jump up a storey as soon as a
            // slab above came within reach of the hand's wanted position.
            var data = GetComponent<WallDataTag>();
            if (data != null)
            {
                // A wall that was never told (an old save) works it out once from where it
                // actually stands.
                if (!data.HasFloor) data.BindFloorFromGeometry();

                if (data.HasFloor)
                    // Off the edge of its own floor: no answer, so the base class keeps the
                    // last height instead of reaching for another storey.
                    return VRMP.Floor.FloorProbe.TryHeightOn(data.Floor, desired, out floorY);
            }

            return VRMP.Floor.FloorProbe.TryHeightAt(desired, desired.y + RayUp, out floorY);
        }

        // --- Undo across joints -----------------------------------------------------
        // A jointed drag changes the neighbours too, so the undo entry has to carry them.
        // Snapshots are taken at GRAB time, not release: a neighbour whose joint was
        // broken part-way through the drag still has to be restorable.

        private readonly List<Transform> _neighbours = new();
        private readonly List<Vector3> _nbPos = new();
        private readonly List<Quaternion> _nbRot = new();
        private readonly List<Vector3> _nbScale = new();

        protected override void OnGrabbed()
        {
            base.OnGrabbed();

            // Drop joints whose ends no longer meet, BEFORE anything reads them this drag.
            // Without this, a connection the player had already pulled apart with a resize
            // arrow sprang back to life the moment the wall was grabbed: the solver still
            // saw the joint and dragged the neighbour along with it.
            //
            // Done on grab rather than continuously so that a joint being STRETCHED by
            // this very drag is never judged mid-flight — the solver moves the neighbour's
            // end to follow, and a check racing it would break the joint it is maintaining.
            var data = GetComponent<WallDataTag>();
            if (data != null) WallJointRegistry.BreakSeparated(data);

            SnapshotNeighbours();
        }

        /// <summary>
        /// The drag has settled, so joints this wall no longer reaches are genuinely broken.
        ///
        /// WHY RELEASE AND NOT ONLY GRAB
        /// Checking on grab alone could never end a connection, because a joint is not
        /// separated DURING a drag: UpdateDrag runs the solver every frame, which stretches
        /// the neighbour back onto the shared point. The ends therefore still coincide when
        /// the next grab tests them, so the joint was re-affirmed forever — walls looked
        /// disconnected after the release but snapped back together the moment either was
        /// moved again.
        ///
        /// The pin/resize paths already close their gestures this way (ResizeController's
        /// CommitSnapJoint, SelectionManipulator's EndManipulation); a hand drag was the one
        /// gesture with no such closing check.
        /// </summary>
        public override void EndDrag()
        {
            // Base first: it clears IsBeingDragged and records the move for undo, and the
            // break test must judge the pose the wall actually came to rest in.
            base.EndDrag();

            var data = GetComponent<WallDataTag>();
            if (data != null) WallJointRegistry.BreakSeparated(data);
        }

        private void SnapshotNeighbours()
        {
            _neighbours.Clear(); _nbPos.Clear(); _nbRot.Clear(); _nbScale.Clear();

            var data = GetComponent<WallDataTag>();
            if (data == null) return;

            for (int end = 0; end < 2; end++)
            {
                var members = WallJointRegistry.Members(data.JointFor(end));
                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m == null || m == data || !m.isActiveAndEnabled) continue;
                    if (_neighbours.Contains(m.transform)) continue;   // T-junction: once each

                    _neighbours.Add(m.transform);
                    _nbPos.Add(m.transform.position);
                    _nbRot.Add(m.transform.rotation);
                    _nbScale.Add(m.transform.localScale);
                }
            }
        }

        protected override void RecordUndo(VRMP.Core.Undo.IUndoableCommand command)
        {
            if (_neighbours.Count == 0) { base.RecordUndo(command); return; }

            var parts = new List<VRMP.Core.Undo.IUndoableCommand>();
            if (command != null) parts.Add(command);

            for (int i = 0; i < _neighbours.Count; i++)
            {
                var t = _neighbours[i];
                if (t == null) continue;

                // Unchanged neighbours contribute nothing.
                if (t.position == _nbPos[i] && t.rotation == _nbRot[i] &&
                    t.localScale == _nbScale[i]) continue;

                // ScaleCommand already packs pos+rot+scale together, which is exactly the
                // set StretchEndTo mutates.
                parts.Add(new Commands.ScaleCommand(
                    t, _nbPos[i], _nbRot[i], _nbScale[i],
                    t.position, t.rotation, t.localScale));
            }

            _neighbours.Clear();

            if (parts.Count == 0) return;
            if (parts.Count == 1) { base.RecordUndo(parts[0]); return; }

            base.RecordUndo(new VRMP.Core.Undo.CompositeCommand(parts));
        }
    }
}
