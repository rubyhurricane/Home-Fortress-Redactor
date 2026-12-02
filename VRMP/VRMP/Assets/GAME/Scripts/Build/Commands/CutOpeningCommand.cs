// CutOpeningCommand.cs
// Undoable cutting of ONE opening into a wall. Execute cuts it (or re-cuts on redo);
// Undo fills it back in.
//
// The opening is tracked by its STABLE Uid, not by list position. Positions shift the
// moment any earlier opening is removed, so an index captured at cut time can quietly
// come to mean a different hole — this command would then undo the wrong one. The slot
// index is still remembered, but only as a hint for where redo should re-insert, so the
// list order the player built stays recognisable.

using VRMP.Build.Openings;
using VRMP.Core.Undo;

namespace VRMP.Build.Commands
{
    public class CutOpeningCommand : IUndoableCommand
    {
        private readonly WallOpenings _wall;
        private OpeningRect _rect;

        private int _slotHint = -1;   // where it sat, so redo restores the same order

        public CutOpeningCommand(WallOpenings wall, OpeningRect rect)
        {
            _wall = wall;
            _rect = rect;
        }

        // Dead once the wall is gone (destroyed, or wiped by a room load).
        public bool IsValid => _wall != null;

        public void Execute()
        {
            // The wall can be gone by the time a redo runs (destroyed, or a room loaded).
            if (_wall == null) return;

            if (_rect.Uid != 0 && _slotHint >= 0)
            {
                // Redo: put it back where it was, keeping its identity.
                _wall.Insert(_slotHint, _rect);
                return;
            }

            if (_wall.TryAdd(_rect, out int index, out _))
            {
                _slotHint = index;
                // TryAdd assigns the Uid; read the stored copy back so Undo can find it.
                _rect = _wall.Openings[index];
            }
        }

        public void Undo()
        {
            if (_wall == null) return;

            int index = _wall.IndexOfUid(_rect.Uid);
            if (index < 0) return;      // already gone (e.g. the room was reloaded)

            _slotHint = index;
            _wall.RemoveAt(index);
        }
    }
}
