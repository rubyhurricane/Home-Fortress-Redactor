// FloorStoreyRemoveCommand.cs
// Removing a storey, as a single undo entry.
//
// DETACHES, NEVER DESTROYS. FloorSystem.DetachLevel deactivates the level and keeps
// it, so undo returns the very same FloorLevel. That is what keeps the rest of the
// floor history alive: every height / void / place command points at its level
// object, and would be dropped as invalid if the level were rebuilt from a snapshot.

using VRMP.Core.Undo;

namespace VRMP.Floor
{
    public class FloorStoreyRemoveCommand : IUndoableCommand
    {
        private readonly FloorSystem _system;
        private readonly FloorLevel _level;
        private bool _wasActive;

        public FloorStoreyRemoveCommand(FloorSystem system, FloorLevel level)
        {
            _system = system;
            _level = level;
        }

        /// <summary>False once a room load has destroyed the level or the system.</summary>
        public bool IsValid => _system != null && _level != null;

        public void Execute()
        {
            if (!IsValid) return;
            _wasActive = _level.LevelIndex == _system.ActiveIndex;
            _system.DetachLevel(_level);
        }

        public void Undo()
        {
            if (!IsValid) return;
            _system.ReattachLevel(_level, _wasActive);
        }
    }
}
