// DeleteGroupCommand.cs
// Delete a whole group with one press, undoably.
//
// Clicking a member selects the whole group, so B/Y on one block deletes all of it. To
// remove a single block, ungroup first.
//
// DEACTIVATE, DO NOT DESTROY — the same contract as DeleteBlockCommand, and the reason it
// holds here too: RoomSaveManager.Capture sweeps ACTIVE PlacedBlockTags only, so a deactivated
// group is correctly absent from a save, while an undo brings it back whole with its
// hierarchy, its scale and its membership intact. Destroying would make undo impossible
// and would strand the members' saved GroupId pointing at a root that no longer exists.
//
// Deactivating the ROOT alone would be enough to hide the group (the members are its
// children), but each member is deactivated explicitly as well: undoing a delete must
// restore the members even if the group is ungrouped in between, and a member left active
// under a deactivated root would still be swept into a save while being invisible.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Build.Group
{
    public class DeleteGroupCommand : IUndoableCommand
    {
        private readonly GameObject _root;
        private readonly List<GameObject> _members = new();

        public DeleteGroupCommand(GroupRootTag root)
        {
            _root = root != null ? root.gameObject : null;

            if (root == null) return;

            root.Compact();
            var members = root.Members;
            for (int i = 0; i < members.Count; i++)
                if (members[i] != null) _members.Add(members[i].gameObject);
        }

        public bool IsValid => _root != null;

        public void Execute()
        {
            for (int i = 0; i < _members.Count; i++)
            {
                var go = _members[i];
                if (go == null) continue;

                // Drop any highlight before it goes dark, or the block comes back from an
                // undo still wearing its selected material.
                var sel = go.GetComponent<VRMP.Modes.Selectable>();
                if (sel != null) { sel.SetHovered(false); sel.Deselect(); }

                go.SetActive(false);
            }

            if (_root != null)
            {
                var rootSel = _root.GetComponent<VRMP.Modes.Selectable>();
                if (rootSel != null) { rootSel.SetHovered(false); rootSel.Deselect(); }

                _root.SetActive(false);
            }
        }

        public void Undo()
        {
            if (_root != null) _root.SetActive(true);

            for (int i = 0; i < _members.Count; i++)
                if (_members[i] != null) _members[i].SetActive(true);
        }
    }
}
