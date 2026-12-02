// ManipulationRecorder.cs
// Turns one stick gesture into ONE undo step.
//
// SelectionManipulator writes the selected object's transform directly (rotate, raise,
// scale, push/pull), and for a wall that also drags its joined neighbours along. None of it
// went through UndoManager, so the Undo button skipped the gesture and undid whatever was
// recorded before it — and since autosave decides "the room changed" from
// UndoManager.Revision, a room edited only this way was never considered changed.
//
// Begin takes a snapshot BEFORE the gesture changes anything; Commit, when the gesture ends,
// records what differs. A gesture that changed nothing records nothing.
//
// Everything a wall gesture can move is in the snapshot: the wall itself, and every wall
// sharing a joint with it (the joint solver stretches those). Their joint ids are in it too,
// because the end of the gesture can cut a connection and undo has to restore it.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build.Commands;
using VRMP.Build.Parallelepiped;
using VRMP.Core;
using VRMP.Core.Undo;

namespace VRMP.Modes
{
    public class ManipulationRecorder
    {
        // "From" side of each entry; the "to" side is read at Commit.
        private readonly List<PoseCommand.Entry> _from = new();
        private readonly List<PoseCommand.Entry> _scratch = new();

        /// <summary>True between Begin and Commit/Cancel.</summary>
        public bool Active { get; private set; }

        /// <summary>
        /// Snapshot <paramref name="target"/> and, for a wall, its joint neighbours.
        /// Call BEFORE the gesture's first change of the frame.
        /// </summary>
        public void Begin(Transform target)
        {
            _from.Clear();
            Active = false;
            if (target == null) return;

            AddFrom(target, target.GetComponent<WallDataTag>());

            var data = target.GetComponent<WallDataTag>();
            if (data != null)
            {
                for (int end = 0; end < 2; end++)
                {
                    var members = WallJointRegistry.Members(data.JointFor(end));
                    for (int i = 0; i < members.Count; i++)
                    {
                        var m = members[i];
                        if (m == null || m == data || !m.isActiveAndEnabled) continue;
                        if (Contains(m.transform)) continue;   // a T-junction lists it twice

                        AddFrom(m.transform, m);
                    }
                }
            }

            Active = true;
        }

        /// <summary>
        /// Close the gesture: record one undo step with everything that changed. Does nothing
        /// when no gesture is open, and records nothing when nothing changed.
        /// </summary>
        public void Commit()
        {
            if (!Active) return;
            Active = false;

            _scratch.Clear();
            for (int i = 0; i < _from.Count; i++)
            {
                var e = _from[i];
                if (e.Target == null) continue;   // destroyed mid-gesture (room load)

                e.ToPos = e.Target.position;
                e.ToRot = e.Target.rotation;
                e.ToScale = e.Target.localScale;
                if (e.Wall != null)
                {
                    e.ToJointA = e.Wall.JointA;
                    e.ToJointB = e.Wall.JointB;
                }

                bool changed =
                    e.ToPos != e.FromPos || e.ToRot != e.FromRot || e.ToScale != e.FromScale ||
                    e.ToJointA != e.FromJointA || e.ToJointB != e.FromJointB;
                if (changed) _scratch.Add(e);
            }
            _from.Clear();

            if (_scratch.Count == 0) return;

            var undo = GameContext.Get<UndoManager>();
            if (undo == null) return;

            // Record, not Execute: the gesture has already happened.
            undo.Record(new PoseCommand(new List<PoseCommand.Entry>(_scratch)));
            _scratch.Clear();
        }

        /// <summary>Drop the snapshot without recording anything.</summary>
        public void Cancel()
        {
            _from.Clear();
            Active = false;
        }

        private void AddFrom(Transform t, WallDataTag wall)
        {
            var e = new PoseCommand.Entry
            {
                Target = t,
                FromPos = t.position,
                FromRot = t.rotation,
                FromScale = t.localScale,
                Wall = wall,
            };
            if (wall != null)
            {
                e.FromJointA = wall.JointA;
                e.FromJointB = wall.JointB;
            }
            _from.Add(e);
        }

        private bool Contains(Transform t)
        {
            for (int i = 0; i < _from.Count; i++)
                if (_from[i].Target == t) return true;
            return false;
        }
    }
}
