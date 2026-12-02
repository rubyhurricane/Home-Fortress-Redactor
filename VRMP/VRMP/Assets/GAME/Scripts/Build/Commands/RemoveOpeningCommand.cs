// RemoveOpeningCommand.cs
// Undoable removal of one opening — the mirror of CutOpeningCommand.
//
// Deleting an opening marker must NOT go through DeleteBlockCommand: a marker is a view
// of a hole, not a placed block, and deactivating it would leave the hole in the wall
// while the thing representing it vanished.
//
// The opening is addressed by its stable Uid, and the rect is captured on the first
// Execute so undo can put back exactly what was removed.

using VRMP.Build.Openings;
using VRMP.Core.Undo;

namespace VRMP.Build.Commands
{
    public class RemoveOpeningCommand : IUndoableCommand
    {
        private readonly WallOpenings _wall;
        private readonly int _uid;

        private OpeningRect _rect;
        private int _slotHint = -1;   // restore the original list order on undo
        private bool _captured;

        public RemoveOpeningCommand(WallOpenings wall, int uid)
        {
            _wall = wall;
            _uid = uid;
        }

        // Still valid once removed — undo needs to be able to put it back.
        public bool IsValid => _wall != null;

        public void Execute()
        {
            if (_wall == null) return;

            int index = _wall.IndexOfUid(_uid);
            if (index < 0) return;      // already gone

            if (!_captured)
            {
                _rect = _wall.Openings[index];
                _captured = true;
            }
            _slotHint = index;
            _wall.RemoveAt(index);
        }

        public void Undo()
        {
            if (_wall == null || !_captured) return;
            if (_wall.IndexOfUid(_uid) >= 0) return;   // somehow already back

            _wall.Insert(_slotHint, _rect);
        }
    }
}
