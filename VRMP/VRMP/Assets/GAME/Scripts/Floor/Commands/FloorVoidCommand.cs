// FloorVoidCommand.cs
// One void stroke, as a single undo entry.
//
// Cheap, unlike FloorCutCommand: marking a triangle as a hole does not touch
// topology, so undo is just flipping the flags back. No snapshot, no budget, no
// cap — a hundred of these cost less than one cut snapshot.
//
// Stores the AFTER state rather than a "was it removed" bool, so a stroke that
// both removed and restored triangles (grip released mid-sweep) still undoes
// correctly.

using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Floor
{
    public class FloorVoidCommand : IUndoableCommand
    {
        private readonly FloorLevel _level;
        private readonly int[] _triangles;
        private readonly bool[] _after;
        private readonly bool[] _before;

        public FloorVoidCommand(FloorLevel level, int[] triangles, bool[] after)
        {
            _level = level;
            _triangles = triangles;
            _after = after;

            // The stroke only ever toggles, so "before" is the inverse of "after".
            _before = new bool[after.Length];
            for (int i = 0; i < after.Length; i++) _before[i] = !after[i];
        }

        /// <summary>
        /// False once the level is gone, or once the triangulation has shrunk past
        /// the ids held here — a room load, or an undone cut that rebuilt the mesh.
        /// UndoManager walks past invalid entries and drops them.
        /// </summary>
        public bool IsValid
        {
            get
            {
                if (_level?.Data == null) return false;
                int cap = _level.Data.TriangleCapacity;
                for (int i = 0; i < _triangles.Length; i++)
                    if (_triangles[i] >= cap) return false;
                return true;
            }
        }

        public void Execute() => Apply(_after);

        public void Undo() => Apply(_before);

        private void Apply(bool[] state)
        {
            if (_level?.Data == null) return;

            var data = _level.Data;
            int cap = data.TriangleCapacity;

            for (int i = 0; i < _triangles.Length; i++)
            {
                int t = _triangles[i];
                if (t < 0 || t >= cap) continue;

                // A triangle recycled by an intervening edit is not ours any more.
                if (!data.IsPresent(t)) continue;

                data.SetHole(t, state[i]);
            }

            _level.Rebuild(withCollider: true);
        }
    }
}
