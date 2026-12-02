// CeilingVertexHeightCommand.cs
// One drag of one ceiling vertex, as a single undo entry.
//
// Stores the OFFSET, not the resulting world height. The offset is the player's edit; the
// world position is that plus wherever the wall's top happens to be. Recording the world
// height would mean an undo after the wall moved would put the vertex back at a height
// that no longer relates to the wall — visibly detaching the ceiling from the room.
//
// Two floats' worth of data per entry, so the 100-deep history costs nothing.

using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Ceiling.Commands
{
    public class CeilingVertexHeightCommand : IUndoableCommand
    {
        private readonly CeilingSurface _surface;
        private readonly int _index;
        private readonly Vector3 _before;
        private readonly Vector3 _after;

        public CeilingVertexHeightCommand(CeilingSurface surface, int index,
                                          Vector3 before, Vector3 after)
        {
            _surface = surface;
            _index = index;
            _before = before;
            _after = after;
        }

        /// <summary>
        /// False once the panel is gone, or once its ring has shrunk past the index this
        /// command holds — a room load rebuilds every panel from the file.
        /// </summary>
        public bool IsValid =>
            _surface != null && _index >= 0 && _index < _surface.VertexCount;

        public void Execute() => Apply(_after);

        public void Undo() => Apply(_before);

        private void Apply(Vector3 offset)
        {
            if (!IsValid) return;

            _surface.SetVertexOffset(_index, offset);

            // Undo is a discrete action, so the collider is cooked here — unlike
            // mid-drag, where it is deferred until the vertex settles.
            _surface.Rebuild(withCollider: true);
        }
    }
}
