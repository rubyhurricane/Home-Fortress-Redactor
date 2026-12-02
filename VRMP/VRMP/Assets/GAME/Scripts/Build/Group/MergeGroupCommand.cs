// MergeGroupCommand.cs
// Merge several placed objects into one group, undoably.
//
// WHY LOCAL TRS IS RECORDED AND NOT JUST THE OLD PARENT
// Undo cannot simply do SetParent(oldParent, worldPositionStays: true). That overload
// RECONSTRUCTS a local scale from the two lossy scales, and for a child rotated relative
// to a non-uniformly scaled parent the true result is a shear — which a Vector3 localScale
// cannot express, so Unity silently approximates it. A group root CAN pick up a non-unit
// scale (the resize arrows write it), so restoring anything other than the exact recorded
// local TRS is how "ungrouping deformed my blocks" happens. Hence the explicit snapshot.
//
// UNDO ORDERING, AND AN INVARIANT NOT TO BREAK
// Draggable.EndDrag records a MoveCommand holding WORLD position/rotation. Undoing such a
// move after its object has been reparented would put the object back in world space while
// its group root stayed put — the member would jump out of formation. That cannot happen
// today because the undo stack is strictly LIFO: this merge sits ABOVE any pre-merge move,
// so the merge is always undone first and the member is out of the group again by the time
// the move is reached. The invariant is "merge/ungroup go on the same stack as everything
// else"; do not add a "clear the history on merge" shortcut, which would break it.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Build.Group
{
    public class MergeGroupCommand : IUndoableCommand
    {
        private readonly List<Transform> _members = new();

        // Pre-merge state, one entry per member, captured in the constructor.
        private readonly List<Transform>  _oldParents    = new();
        private readonly List<Vector3>    _oldLocalPos   = new();
        private readonly List<Quaternion> _oldLocalRot   = new();
        private readonly List<Vector3>    _oldLocalScale = new();

        // Membership the blocks had BEFORE this merge, so undo can put an absorbed group
        // back together rather than leaving its blocks loose.
        private readonly List<int> _oldGroupIds    = new();
        private readonly List<int> _oldGroupOrders = new();

        // Roots of groups swallowed by this merge. Deactivated rather than destroyed, so
        // undo can hand them back with their own scale and pose intact.
        private readonly List<GameObject> _absorbedRoots = new();

        private readonly int _groupId;
        private GameObject _root;

        /// <summary>The root created by Execute, or null before it has run.</summary>
        public GroupRootTag Root => _root != null ? _root.GetComponent<GroupRootTag>() : null;

        public MergeGroupCommand(IReadOnlyList<Transform> picked)
        {
            _groupId = GroupRegistry.NewGroupId();

            // FLATTEN, DO NOT NEST.
            //
            // A pick may be an existing GROUP (pointing at any of its blocks resolves to
            // its root), which is how an object is added to a group and how two groups are
            // joined. Nesting one root under another would look right and then fail in
            // three separate places: PlacedBlockTag.GroupId holds ONE id so an inner
            // member could not say it belongs to both, GroupRebuilder buckets purely by
            // id and would rebuild the nesting as a single flat group anyway, and the
            // shear-free guarantee for scaling assumes exactly one root above a block.
            //
            // So a picked group contributes its MEMBERS and its old root is dissolved.
            // The result is always exactly one level deep, which is the only shape the
            // save format can express.
            for (int i = 0; i < picked.Count; i++)
            {
                var t = picked[i];
                if (t == null) continue;

                var oldRoot = t.GetComponent<GroupRootTag>();
                if (oldRoot != null)
                {
                    _absorbedRoots.Add(oldRoot.gameObject);

                    oldRoot.Compact();
                    var inner = oldRoot.Members;
                    for (int m = 0; m < inner.Count; m++) Record(inner[m]);
                    continue;
                }

                Record(t);
            }
        }

        // Snapshot one block's pre-merge state. Its parent is its old group root when it
        // came out of an absorbed group — which is exactly right: undo puts it back there,
        // and the root is restored by RestoreAbsorbedRoots first so the parent still
        // exists by then.
        private void Record(Transform t)
        {
            if (t == null || _members.Contains(t)) return;

            _members.Add(t);
            _oldParents.Add(t.parent);
            _oldLocalPos.Add(t.localPosition);
            _oldLocalRot.Add(t.localRotation);
            _oldLocalScale.Add(t.localScale);

            var placed = t.GetComponent<PlacedBlockTag>();
            _oldGroupIds.Add(placed != null ? placed.GroupId : 0);
            _oldGroupOrders.Add(placed != null ? placed.GroupOrder : 0);
        }

        public int MemberCount => _members.Count;

        // Valid while at least two members survive — a group of one is not a group, and
        // undoing into one would leave a root with a single child that the player cannot
        // tell apart from an ordinary block.
        public bool IsValid
        {
            get
            {
                int alive = 0;
                for (int i = 0; i < _members.Count; i++)
                    if (_members[i] != null) alive++;
                return alive >= 2;
            }
        }

        public void Execute()
        {
            var live = new List<Transform>(_members.Count);
            for (int i = 0; i < _members.Count; i++)
                if (_members[i] != null) live.Add(_members[i]);

            if (live.Count < 2) return;

            var tag = GroupFactory.CreateRoot(live, _groupId);
            if (tag == null) return;

            _root = tag.gameObject;

            // Membership is stamped on the members, not on the root: the root is not
            // saved, so this is the only record that survives to disk.
            for (int i = 0; i < live.Count; i++)
            {
                var placed = live[i].GetComponent<PlacedBlockTag>();
                if (placed == null) continue;

                placed.GroupId = _groupId;
                placed.GroupOrder = i;
            }

            // The absorbed groups are now empty shells — CreateRoot reparented every one
            // of their members onto the new root. Deactivate rather than destroy, so Undo
            // can hand them back with their own pose and scale, exactly as
            // DeleteBlockCommand does for a block.
            for (int i = 0; i < _absorbedRoots.Count; i++)
            {
                var go = _absorbedRoots[i];
                if (go == null) continue;

                var sel = go.GetComponent<VRMP.Modes.Selectable>();
                if (sel != null) { sel.SetHovered(false); sel.Deselect(); }

                go.SetActive(false);
            }
        }

        public void Undo()
        {
            // FIRST, so the members' recorded parents exist again. A block that came out
            // of an absorbed group has that group's root as its old parent, and
            // reparenting to a deactivated-then-destroyed object would silently strand it.
            for (int i = 0; i < _absorbedRoots.Count; i++)
                if (_absorbedRoots[i] != null) _absorbedRoots[i].SetActive(true);

            for (int i = _members.Count - 1; i >= 0; i--)
            {
                var t = _members[i];
                if (t == null) continue;

                // Restore the membership the block had BEFORE this merge — which is not
                // necessarily "none": a block absorbed from another group goes back into
                // that group, not loose into the room.
                var placed = t.GetComponent<PlacedBlockTag>();
                if (placed != null)
                {
                    placed.GroupId = _oldGroupIds[i];
                    placed.GroupOrder = _oldGroupOrders[i];
                }

                // worldPositionStays: false, then the exact recorded local TRS — see the
                // header for why the reconstructing overload is not safe here.
                t.SetParent(_oldParents[i], false);
                t.localPosition = _oldLocalPos[i];
                t.localRotation = _oldLocalRot[i];
                t.localScale    = _oldLocalScale[i];

                // Only a block that is loose again gets its own components back. One that
                // returned to an absorbed group must stay stood down, or it would be
                // grabbable on its own inside a group.
                GroupFactory.SetMemberComponentsEnabled(t, _oldGroupIds[i] == 0);
            }

            // Rebuild the restored groups' member lists (not serialized) and repaint them.
            for (int i = 0; i < _absorbedRoots.Count; i++)
            {
                var go = _absorbedRoots[i];
                if (go == null) continue;

                var tag = go.GetComponent<GroupRootTag>();
                if (tag == null) continue;

                tag.Compact();
                GroupRegistry.Register(tag.GroupId, tag);
            }

            if (_root != null)
            {
                Object.Destroy(_root);
                _root = null;
            }
        }
    }
}
