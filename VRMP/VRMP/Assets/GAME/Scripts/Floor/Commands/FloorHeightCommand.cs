// FloorHeightCommand.cs
// One brush stroke, as a single undo entry.
//
// Stores only the vertices the stroke touched, with their heights before and
// after. A stroke is bounded in space, so this is a few hundred bytes even for a
// long sweep — cheap enough that the 100-entry history costs nothing, unlike the
// full-mesh snapshot a topology change would need.
//
// Topology is untouched by a height edit, so vertex ids stay valid and no
// snapshot of the triangulation is required.

using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Floor
{
    public class FloorHeightCommand : IUndoableCommand
    {
        private readonly FloorLevel _level;
        private readonly int[] _vertices;
        private readonly float[] _before;
        private readonly float[] _after;

        public FloorHeightCommand(FloorLevel level, int[] vertices, float[] before, float[] after)
        {
            _level = level;
            _vertices = vertices;
            _before = before;
            _after = after;
        }

        /// <summary>
        /// False once the level is gone, or once the triangulation has shrunk past
        /// the ids this command holds — a room load, or an undone cut that rebuilt
        /// the mesh. UndoManager walks past invalid entries and drops them.
        /// </summary>
        public bool IsValid
        {
            get
            {
                if (_level == null || _level.Data == null) return false;
                int count = _level.Data.VertexCount;
                for (int i = 0; i < _vertices.Length; i++)
                    if (_vertices[i] >= count) return false;
                return true;
            }
        }

        public void Execute() => Apply(_after);

        public void Undo() => Apply(_before);

        private void Apply(float[] heights)
        {
            if (_level?.Data == null) return;

            var data = _level.Data;
            int count = data.VertexCount;

            for (int i = 0; i < _vertices.Length; i++)
            {
                int v = _vertices[i];
                if (v < 0 || v >= count) continue;
                data.SetVY(v, heights[i]);
            }

            // Undo is a discrete action, so the collider is cooked here — unlike
            // mid-stroke, where it is deferred to the release.
            _level.Rebuild(withCollider: true);
        }
    }
}
