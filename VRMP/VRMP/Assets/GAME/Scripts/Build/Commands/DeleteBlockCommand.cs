// DeleteBlockCommand.cs
// Undoable deletion of a placed object.
//
// WHY IT DEACTIVATES INSTEAD OF DESTROYING
// A wall can carry a lot of state that is expensive or impossible to rebuild from an
// id: cut openings, its size, pinned vertices, frame instances. Destroying it and
// re-instantiating the prefab on undo would silently lose all of that. Keeping the
// object alive but disabled makes undo exact and free.
//
// The object is really destroyed only when the command falls out of the undo history
// (see UndoManager's history limit) or when the room is cleared/loaded — at which point
// RoomSaveManager destroys every PlacedBlockTag, disabled ones included.
//
// Disabling also unregisters the wall from WallTag.All (its OnDisable runs), so the
// magnet stops snapping to a deleted wall — which is what you want.

using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Build.Commands
{
    public class DeleteBlockCommand : IUndoableCommand
    {
        private readonly GameObject _target;

        public DeleteBlockCommand(GameObject target)
        {
            _target = target;
        }

        /// <summary>The object this command removes (may be null once destroyed).</summary>
        public GameObject Target => _target;

        // Deletion only deactivates, so the object survives and this stays valid. It goes
        // dead only if something really destroyed it (e.g. a room load).
        public bool IsValid => _target != null;

        public void Execute()
        {
            if (_target == null) return;

            // Drop any selection/hover highlight first, so it doesn't come back
            // mid-highlight on undo.
            var sel = _target.GetComponent<VRMP.Modes.Selectable>();
            if (sel != null)
            {
                sel.SetHovered(false);
                sel.Deselect();
            }

            _target.SetActive(false);
        }

        public void Undo()
        {
            if (_target == null) return;
            _target.SetActive(true);
        }
    }
}
