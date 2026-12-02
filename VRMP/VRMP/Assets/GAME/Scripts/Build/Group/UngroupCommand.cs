// UngroupCommand.cs
// Break a group apart, undoably.
//
// NOT implemented as MergeGroupCommand.Undo(). A merge command holds the state from
// BEFORE the merge; by the time the player ungroups, the group has usually been moved and
// resized, and replaying the merge's snapshot would teleport everything back to where it
// was when the group was made. This captures the CURRENT state instead.
//
// The same local-TRS rule as the merge applies, for the same reason: the group root may
// carry a non-unit scale, so members are detached to an explicit recorded local pose
// rather than through SetParent's reconstructing overload. See MergeGroupCommand's header.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Build.Group
{
    public class UngroupCommand : IUndoableCommand
    {
        private readonly List<Transform> _members = new();

        // Where each member sat INSIDE the group, so Undo can put it back exactly.
        private readonly List<Vector3>    _inGroupLocalPos   = new();
        private readonly List<Quaternion> _inGroupLocalRot   = new();
        private readonly List<Vector3>    _inGroupLocalScale = new();
        private readonly List<int>        _order             = new();

        // The root's own pose, so Undo rebuilds an identical one rather than a fresh one
        // recentred on the members (which would move nothing, but would silently change
        // the scale the arrows start from).
        private readonly Vector3    _rootPos;
        private readonly Quaternion _rootRot;
        private readonly Vector3    _rootScale;
        private readonly Transform  _rootParent;

        private readonly Transform _detachTo;
        private readonly int _groupId;

        private GameObject _root;

        public UngroupCommand(GroupRootTag root)
        {
            _root = root != null ? root.gameObject : null;
            _groupId = root != null ? root.GroupId : 0;

            var rt = root != null ? root.transform : null;
            _rootParent = rt != null ? rt.parent : null;
            _rootPos    = rt != null ? rt.position : Vector3.zero;
            _rootRot    = rt != null ? rt.rotation : Quaternion.identity;
            _rootScale  = rt != null ? rt.localScale : Vector3.one;

            // Members go back to the pivot, where every ungrouped placed block lives.
            // Falling back to the root's own parent keeps this working in a scene with no
            // pivot registered rather than stranding them at the scene root.
            _detachTo = WorldPivot.Root != null ? WorldPivot.Root : _rootParent;

            if (root != null)
            {
                root.Compact();
                var members = root.Members;
                for (int i = 0; i < members.Count; i++)
                {
                    var t = members[i];
                    if (t == null) continue;

                    _members.Add(t);
                    _inGroupLocalPos.Add(t.localPosition);
                    _inGroupLocalRot.Add(t.localRotation);
                    _inGroupLocalScale.Add(t.localScale);

                    var placed = t.GetComponent<PlacedBlockTag>();
                    _order.Add(placed != null ? placed.GroupOrder : i);
                }
            }
        }

        public int MemberCount => _members.Count;

        // Still worth undoing while any member survives: re-forming a group around what is
        // left is more useful than refusing because one block was deleted since.
        public bool IsValid
        {
            get
            {
                for (int i = 0; i < _members.Count; i++)
                    if (_members[i] != null) return true;
                return false;
            }
        }

        public void Execute()
        {
            // BEFORE detaching: a pin placed on the group lives on the root's PinState,
            // which dies with the root. Hand each point down to the member it sits on, or
            // ungrouping would silently unfix blocks the player had fixed in place. Must
            // run while the members are still children, since the conversion goes through
            // the root's transform.
            if (_root != null)
                GroupFactory.DistributePinsToMembers(_root.GetComponent<GroupRootTag>());

            for (int i = 0; i < _members.Count; i++)
            {
                var t = _members[i];
                if (t == null) continue;

                var placed = t.GetComponent<PlacedBlockTag>();
                if (placed != null) { placed.GroupId = 0; placed.GroupOrder = 0; }

                // World pose is preserved here on purpose: the blocks must not visibly
                // move when the group is broken. The lossy-scale caveat from the header
                // applies to the SHAPE, and is why groups are resized uniformly only
                // (see ResizeController.UpdateDrag) — under a uniform root scale this
                // reconstruction is exact.
                GroupFactory.Detach(t, _detachTo);
            }

            if (_root != null)
            {
                Object.Destroy(_root);
                _root = null;
            }
        }

        public void Undo()
        {
            var live = new List<Transform>(_members.Count);
            for (int i = 0; i < _members.Count; i++)
                if (_members[i] != null) live.Add(_members[i]);

            if (live.Count == 0) return;

            // Rebuilt directly rather than through GroupFactory.CreateRoot, because the
            // root's pose has to be the one that was there before — CreateRoot recentres
            // on the members' bounds and resets the scale to 1, which for a group that had
            // been resized would silently change what the arrows act on.
            var tag = GroupFactory.CreateRoot(live, _groupId);
            if (tag == null) return;

            _root = tag.gameObject;

            var rt = tag.transform;
            rt.SetParent(_rootParent, false);
            rt.SetPositionAndRotation(_rootPos, _rootRot);
            rt.localScale = _rootScale;

            // CreateRoot reparented with worldPositionStays against a root at a DIFFERENT
            // pose, so every member now sits wrong. Put each one back at its recorded
            // in-group local pose, which is the only exact answer.
            for (int i = 0; i < _members.Count; i++)
            {
                var t = _members[i];
                if (t == null) continue;

                t.localPosition = _inGroupLocalPos[i];
                t.localRotation = _inGroupLocalRot[i];
                t.localScale    = _inGroupLocalScale[i];

                var placed = t.GetComponent<PlacedBlockTag>();
                if (placed != null)
                {
                    placed.GroupId = _groupId;
                    placed.GroupOrder = _order[i];
                }
            }
        }
    }
}
