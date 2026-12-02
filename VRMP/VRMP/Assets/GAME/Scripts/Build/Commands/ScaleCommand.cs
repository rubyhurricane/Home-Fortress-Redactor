// ScaleCommand.cs
// Undo entry for a resize-arrow drag.
//
// Snapshots position, rotation AND localScale together: one-sided scaling moves the
// object (the anchor face stays put, so the centre shifts), and the drag rotates it
// as well. Restoring scale alone would leave it in the wrong place.
//
// Recorded once on release via UndoManager.Record (the already-applied form), the
// same way Draggable.EndDrag records a MoveCommand.

using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Build.Commands
{
    public class ScaleCommand : IUndoableCommand
    {
        private readonly Transform _target;

        private readonly Vector3 _fromPos;
        private readonly Quaternion _fromRot;
        private readonly Vector3 _fromScale;

        private readonly Vector3 _toPos;
        private readonly Quaternion _toRot;
        private readonly Vector3 _toScale;

        public ScaleCommand(Transform target,
                            Vector3 fromPos, Quaternion fromRot, Vector3 fromScale,
                            Vector3 toPos, Quaternion toRot, Vector3 toScale)
        {
            _target = target;
            _fromPos = fromPos; _fromRot = fromRot; _fromScale = fromScale;
            _toPos = toPos;     _toRot = toRot;     _toScale = toScale;
        }

        // Dead once the resized object is gone.
        public bool IsValid => _target != null;

        public void Execute()
        {
            if (_target == null) return;
            _target.SetPositionAndRotation(_toPos, _toRot);
            _target.localScale = _toScale;
        }

        public void Undo()
        {
            if (_target == null) return;
            _target.SetPositionAndRotation(_fromPos, _fromRot);
            _target.localScale = _fromScale;
        }
    }
}
