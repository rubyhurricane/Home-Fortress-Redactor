// PoseCommand.cs
// Undo entry for a gesture that changed the POSE of one or more objects, and possibly the
// joints between walls: a stick rotating, raising or pushing the selected object.
//
// Each entry holds an object's position, rotation and localScale before and after, plus —
// for a wall — the joint ids at its two ends. Joints are in here because a gesture can
// BREAK them: rotating a wall swings its ends off their neighbours, and the end of the
// gesture cuts every connection that no longer holds (WallJointRegistry.BreakSeparated).
// Undoing only the poses would put the walls back where they were but leave them
// unconnected — touching, yet no longer pulling each other along.
//
// Recorded already-applied (UndoManager.Record), like MoveCommand and ScaleCommand; this
// one exists because neither of those carries joints, and ScaleCommand's contract is the
// resize arrow's.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build.Parallelepiped;
using VRMP.Core.Undo;

namespace VRMP.Build.Commands
{
    public class PoseCommand : IUndoableCommand
    {
        public struct Entry
        {
            public Transform Target;

            public Vector3 FromPos, ToPos;
            public Quaternion FromRot, ToRot;
            public Vector3 FromScale, ToScale;

            /// <summary>Null for anything that is not a wall.</summary>
            public WallDataTag Wall;
            public int FromJointA, FromJointB, ToJointA, ToJointB;
        }

        private readonly List<Entry> _entries;

        public PoseCommand(List<Entry> entries)
        {
            _entries = entries ?? new List<Entry>();
        }

        public int Count => _entries.Count;

        /// <summary>Valid while any object it moved still exists, like CompositeCommand.</summary>
        public bool IsValid
        {
            get
            {
                for (int i = 0; i < _entries.Count; i++)
                    if (_entries[i].Target != null) return true;
                return false;
            }
        }

        public void Execute() => Apply(to: true);

        public void Undo() => Apply(to: false);

        private void Apply(bool to)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.Target == null) continue;

                e.Target.SetPositionAndRotation(to ? e.ToPos : e.FromPos, to ? e.ToRot : e.FromRot);
                e.Target.localScale = to ? e.ToScale : e.FromScale;
            }

            // Joints in two passes, after every pose is back. Detaching first matters: a wall
            // moving from joint 3 to joint 4 must leave 3 before it joins 4, and doing it per
            // wall would let one wall's attach run against a partner still in the old state.
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.Wall == null) continue;

                if (e.Wall.JointA != (to ? e.ToJointA : e.FromJointA)) WallJointRegistry.Detach(e.Wall, 0);
                if (e.Wall.JointB != (to ? e.ToJointB : e.FromJointB)) WallJointRegistry.Detach(e.Wall, 1);
            }
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.Wall == null) continue;

                WallJointRegistry.Attach(e.Wall, 0, to ? e.ToJointA : e.FromJointA);
                WallJointRegistry.Attach(e.Wall, 1, to ? e.ToJointB : e.FromJointB);
            }
        }
    }
}
