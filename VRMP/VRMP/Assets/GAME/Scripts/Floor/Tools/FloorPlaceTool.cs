// FloorPlaceTool.cs
// Both grips raise or lower the SELECTED storey, together with everything standing
// on it — walls, columns, furniture. Vertical only.
//
// IT USED TO MOVE AND TURN THE STOREY FREELY (all three axes plus yaw), mirroring the
// room grab. The player did not want that: the room alignment already places the
// room, a storey sliding sideways under its own walls only ever broke a layout, and
// the walls stayed behind. What is wanted is the storey's HEIGHT, and the walls on it
// going up and down with it. So the gesture follows only the hands' vertical travel.
//
// THE SELECTED STOREY, not the one nearest the hands. The left stick chooses which
// storey is being worked on; the lift acts on exactly that one, so what moves is
// never a guess.
//
// IT MOVES VERTICES, NOT THE LEVEL'S TRANSFORM. FloorLevel's transform stays at
// identity by design — all height lives in the mesh — which is what keeps the floor
// clear of the reactive-transform loops that have caused native stack overflows on
// this project before. The OBJECTS on the storey are ordinary placed blocks, moved
// by their transforms as a grab would move them; ceilings hang from wall tops and
// follow on their own.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.Net;

namespace VRMP.Floor
{
    public class FloorPlaceTool
    {
        private bool _grabbing;
        private FloorLevel _level;

        // Hand-midpoint height at grab start, and the lift applied so far.
        private float _startY;
        private float _applied;

        // Everything standing on the storey when the grab started.
        private readonly List<Transform> _objects = new();

        /// <summary>True while both hands are lifting a storey.</summary>
        public bool Grabbing => _grabbing;

        /// <summary>The storey being lifted, or null.</summary>
        public FloorLevel Level => _grabbing ? _level : null;

        /// <summary>
        /// Drive the gesture. <paramref name="held"/> is "both grips down".
        /// <paramref name="target"/> is read only on the frame a grab starts.
        /// </summary>
        public void Tick(FloorSystem system, FloorLevel target, bool held)
        {
            if (!held)
            {
                if (_grabbing) EndGrab();
                return;
            }

            if (!_grabbing)
            {
                if (target?.Data == null) return;
                BeginGrab(system, target);
            }

            UpdateGrab();
        }

        /// <summary>
        /// Close out a gesture with no release to detect (the mode was left mid-lift).
        /// COMMITS rather than rolling back: what moved has been seen to move.
        /// </summary>
        public void Cancel() => EndGrab();

        private void BeginGrab(FloorSystem system, FloorLevel level)
        {
            _grabbing = true;
            _level = level;
            _startY = GrabPoint().y;
            _applied = 0f;

            // Decided once, at the start, from where things stand now. Re-deciding
            // mid-lift would drop or pick up objects as the storey passed them.
            system.CollectObjectsOn(level, _objects);

            system.SetGrabbedLevel(level);
        }

        private void UpdateGrab()
        {
            if (_level?.Data == null) { _grabbing = false; return; }

            // Apply only the change since last frame: the vertices carry the state.
            float lift = GrabPoint().y - _startY;
            float dy = lift - _applied;
            if (Mathf.Abs(dy) < 1e-5f) return;

            Lift(_level, dy, _objects);
            _applied = lift;

            // No collider while dragging: cooking costs 8-40 ms against an 11-14 ms
            // budget. The surface is cooked once on release.
            _level.Rebuild(withCollider: false);

            // The objects' colliders, though, must follow now: the brush and the wall
            // tools raycast against them, and Auto Sync Transforms is off.
            Physics.SyncTransforms();
        }

        private void EndGrab()
        {
            if (!_grabbing) return;

            var level = _level;
            _grabbing = false;
            _level = null;

            GameContext.Get<FloorSystem>()?.SetGrabbedLevel(null);

            if (level?.Data == null) return;

            level.Rebuild(withCollider: true);

            // A grab pressed and released without travel puts nothing on the stack.
            if (Mathf.Abs(_applied) < 1e-4f) return;

            GameContext.Get<UndoManager>()?.Record(new FloorPlaceCommand(level, _applied, _objects));
        }

        /// <summary>
        /// Raise a storey and the given objects by <paramref name="dy"/> metres. Shared
        /// with FloorPlaceCommand's undo, so the gesture and its inverse cannot drift
        /// apart.
        ///
        /// BaseHeight moves too. It is the storey's nominal plane — aiming past the
        /// floor's edge lands on it, and new cells grow at it — and leaving it behind
        /// after a lift aimed the tools at the height the storey used to have.
        ///
        /// The vertical is the same in the level's space and the world's: levels sit
        /// under WorldPivot, which only ever yaws.
        /// </summary>
        public static void Lift(FloorLevel level, float dy, IReadOnlyList<Transform> objects)
        {
            var data = level?.Data;
            if (data == null) return;

            var ys = data.RawVY;
            for (int v = 0; v < ys.Count; v++) ys[v] += dy;
            level.BaseHeight += dy;

            if (objects == null) return;
            Vector3 up = Vector3.up * dy;
            for (int i = 0; i < objects.Count; i++)
                if (objects[i] != null) objects[i].position += up;

            // TOPOLOGY IS UNCHANGED — the same triangles, moved — so the render mesh
            // takes FloorLevel's cheap positions-only path; nothing bumps it here.
        }

        /// <summary>The midpoint between the hands; its height drives the lift.</summary>
        public static Vector3 GrabPoint()
        {
            var rig = XRRigReference.Instance;
            if (rig == null || rig.LeftHand == null || rig.RightHand == null)
                return Vector3.zero;

            return (rig.LeftHand.position + rig.RightHand.position) * 0.5f;
        }
    }
}
