// ResizeOpeningCommand.cs
// Undo entry for resizing one opening with the edit-marker arrows.
//
// It stores the OpeningRect before and after — NOT the marker's transform. A marker is
// only a view of the opening and may not even exist when undo runs (the edit toggle can
// be off), so restoring a transform would restore nothing. Openings are addressed by
// their stable Uid for the same reason CutOpeningCommand is: list positions shift.
//
// Recorded on release rather than executed, the same way ScaleCommand and MoveCommand
// are — the drag already applied the change frame by frame.

using VRMP.Build.Openings;
using VRMP.Core.Undo;

namespace VRMP.Build.Commands
{
    public class ResizeOpeningCommand : IUndoableCommand
    {
        private readonly WallOpenings _wall;
        private readonly int _uid;
        private readonly OpeningRect _from;
        private readonly OpeningRect _to;

        public ResizeOpeningCommand(WallOpenings wall, int uid, OpeningRect from, OpeningRect to)
        {
            _wall = wall;
            _uid = uid;
            _from = from;
            _to = to;
        }

        // Dead if the wall is gone, or the opening itself was removed since.
        public bool IsValid => _wall != null && _wall.IndexOfUid(_uid) >= 0;

        public void Execute() => Apply(_to);
        public void Undo() => Apply(_from);

        private void Apply(OpeningRect rect)
        {
            if (_wall == null) return;
            int index = _wall.IndexOfUid(_uid);
            if (index < 0) return;
            _wall.SetRect(index, rect);
        }
    }
}
