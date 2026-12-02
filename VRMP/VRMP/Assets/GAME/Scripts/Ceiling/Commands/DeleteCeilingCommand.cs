// DeleteCeilingCommand.cs
// Undoable deletion of one ceiling panel.
//
// WHY IT DEACTIVATES INSTEAD OF DESTROYING — the same reasoning as DeleteBlockCommand.
// A panel that has been in the room a while is not just its contour: the player may have
// dragged individual vertices to build a slope, and those offsets exist nowhere but on the
// component. Destroying it and rebuilding from the anchors on undo would silently flatten
// every hand-made slope back onto the walls.
//
// The object is really destroyed only when the command falls out of the undo history, or
// when the room is cleared/loaded — at which point CeilingSystem.Clear takes it, and
// RoomSaveManager calls that.
//
// Deactivating also stops CeilingSystem's follow loop touching it (LateUpdate skips
// inactive panels) and takes it out of CaptureSave, so a deleted ceiling does not come
// back through a save file while its undo entry is still pending.

using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Ceiling.Commands
{
    public class DeleteCeilingCommand : IUndoableCommand
    {
        private readonly CeilingSurface _target;

        public DeleteCeilingCommand(CeilingSurface target)
        {
            _target = target;
        }

        /// <summary>The panel this command removes (may be null once destroyed).</summary>
        public CeilingSurface Target => _target;

        // Deletion only deactivates, so the object survives and this stays valid. It goes
        // dead only if something really destroyed it (a room load).
        public bool IsValid => _target != null;

        public void Execute()
        {
            if (_target == null) return;
            _target.gameObject.SetActive(false);
        }

        public void Undo()
        {
            if (_target == null) return;

            _target.gameObject.SetActive(true);

            // The walls may have moved while the panel was away, so put it back where its
            // anchors say it belongs rather than where it was when it left. The follow
            // loop would reach the same result a frame later; doing it here means undo
            // never shows a stale ceiling, even for one frame.
            _target.Rebuild(withCollider: true);
        }
    }
}
