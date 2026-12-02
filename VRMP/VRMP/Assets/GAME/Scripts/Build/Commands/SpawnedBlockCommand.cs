// SpawnedBlockCommand.cs
// Undo entry for something that was just built — the mirror of DeleteBlockCommand.
//
// Used by the parallelepiped/column/wall builders, which instantiate their result
// directly rather than going through PlaceBlockCommand. They cannot use that command:
// it only stores (block, position, rotation) and re-instantiates a bare prefab, so a
// redo would hand back a unit cube with no size, no WallTag, no DraggableWall and no
// openings.
//
// Like DeleteBlockCommand, this DEACTIVATES rather than destroys. The object keeps its
// scale, its components and any holes cut into it, so undo/redo is exact and free. The
// object is really destroyed only when a room is cleared or loaded — RoomSaveManager
// sweeps inactive tags too, precisely for this.
//
// Recorded (not executed) once the builder has already created the object.

using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Build.Commands
{
    public class SpawnedBlockCommand : IUndoableCommand
    {
        private readonly GameObject _target;

        public SpawnedBlockCommand(GameObject target)
        {
            _target = target;
        }

        public GameObject Target => _target;

        public bool IsValid => _target != null;

        /// <summary>Redo: bring the built object back.</summary>
        public void Execute()
        {
            if (_target != null) _target.SetActive(true);
        }

        /// <summary>Undo: take the built object away.</summary>
        public void Undo()
        {
            if (_target == null) return;

            // Drop any highlight so it doesn't come back mid-hover on redo — the same
            // courtesy DeleteBlockCommand does.
            var sel = _target.GetComponent<VRMP.Modes.Selectable>();
            if (sel != null)
            {
                sel.SetHovered(false);
                sel.Deselect();
            }

            _target.SetActive(false);
        }
    }
}
