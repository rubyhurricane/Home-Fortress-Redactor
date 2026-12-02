// CompositeCommand.cs
// Several changes that must undo together as one.
//
// Used where the parts are not independently meaningful — dragging a wall that is joined
// to others moves the wall AND stretches its neighbours, and undoing only the drag would
// leave the joints visibly torn apart.
//
// It is deliberately NOT used to group things the player authored one at a time (a chain
// of walls, say): those are separate deliberate acts, and collapsing them would make one
// bad segment cost the whole chain.

using System.Collections.Generic;

namespace VRMP.Core.Undo
{
    public class CompositeCommand : IUndoableCommand
    {
        private readonly List<IUndoableCommand> _parts;

        public CompositeCommand(List<IUndoableCommand> parts)
        {
            _parts = parts ?? new List<IUndoableCommand>();
        }

        public int Count => _parts.Count;

        /// <summary>
        /// Valid while ANY part still is. Parts that have gone dead are skipped rather
        /// than dragging the whole entry down — UndoManager discards an invalid command
        /// outright, so reporting invalid-if-any-part-died would silently throw away the
        /// still-restorable rest.
        /// </summary>
        public bool IsValid
        {
            get
            {
                for (int i = 0; i < _parts.Count; i++)
                    if (_parts[i] != null && _parts[i].IsValid) return true;
                return false;
            }
        }

        public void Execute()
        {
            for (int i = 0; i < _parts.Count; i++)
                if (_parts[i] != null && _parts[i].IsValid) _parts[i].Execute();
        }

        /// <summary>Undo in REVERSE order — the standard composite contract.</summary>
        public void Undo()
        {
            for (int i = _parts.Count - 1; i >= 0; i--)
                if (_parts[i] != null && _parts[i].IsValid) _parts[i].Undo();
        }
    }
}
