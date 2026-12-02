// FloorPlaceCommand.cs
// One two-handed storey lift, as a single undo entry: the storey and everything
// standing on it, raised or lowered by one height.
//
// STORES A HEIGHT, NOT VERTICES. The gesture is a pure vertical translation, so
// however many thousand vertices and objects it moved, the whole thing is one float
// plus the list of objects. Undo re-applies the negated height to the live mesh and
// objects, rather than restoring remembered positions — so sculpting done after the
// lift survives undoing it.
//
// (The class kept its name from when the gesture also slid and turned the storey;
// renaming it would only churn the file.)
//
// It cannot survive a change in the VERTEX COUNT, because a reload replaces the
// triangulation wholesale and the level this points at is no longer the one that
// was moved. IsValid catches that. Objects destroyed since are skipped one by one.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Floor
{
    public class FloorPlaceCommand : IUndoableCommand
    {
        private readonly FloorLevel _level;
        private readonly float _dy;
        private readonly Transform[] _objects;
        private readonly int _vertexCount;    // guards against a reload underneath us

        public FloorPlaceCommand(FloorLevel level, float dy, IReadOnlyList<Transform> objects)
        {
            _level = level;
            _dy = dy;
            _objects = new Transform[objects?.Count ?? 0];
            for (int i = 0; i < _objects.Length; i++) _objects[i] = objects[i];
            _vertexCount = level != null && level.Data != null ? level.Data.VertexCount : 0;
        }

        /// <summary>
        /// False once the level is gone or its triangulation has been replaced. The
        /// vertex count is a cheap proxy for "still the same mesh": sculpting never
        /// changes it; growing does, and grown vertices were never part of this lift.
        /// </summary>
        public bool IsValid =>
            _level != null && _level.Data != null &&
            _level.Data.VertexCount == _vertexCount;

        public void Execute() => Apply(_dy);
        public void Undo() => Apply(-_dy);

        private void Apply(float dy)
        {
            if (_level?.Data == null) return;

            FloorPlaceTool.Lift(_level, dy, _objects);

            // Undo is a discrete action, so the collider is cooked here — unlike
            // mid-gesture, where it is deferred to the release.
            _level.Rebuild(withCollider: true);
            Physics.SyncTransforms();
        }
    }
}
