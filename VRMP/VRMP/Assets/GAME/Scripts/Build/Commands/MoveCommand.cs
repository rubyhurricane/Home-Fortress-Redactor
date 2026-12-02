// MoveCommand.cs
// Undoable move of a transform (block or floor). Captures before/after poses at
// drag end; Undo restores the old pose, Execute (redo) restores the new one.

using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Build.Commands
{
    public class MoveCommand : IUndoableCommand
    {
        private readonly Transform _target;
        private readonly Vector3 _fromPos;
        private readonly Quaternion _fromRot;
        private readonly Vector3 _toPos;
        private readonly Quaternion _toRot;

        public MoveCommand(Transform target, Vector3 fromPos, Quaternion fromRot, Vector3 toPos, Quaternion toRot)
        {
            _target = target;
            _fromPos = fromPos;
            _fromRot = fromRot;
            _toPos = toPos;
            _toRot = toRot;
        }

        // Dead once the moved object is gone.
        public bool IsValid => _target != null;

        public void Execute()
        {
            if (_target == null) return;
            _target.SetPositionAndRotation(_toPos, _toRot);
        }

        public void Undo()
        {
            if (_target == null) return;
            _target.SetPositionAndRotation(_fromPos, _fromRot);
        }
    }
}
