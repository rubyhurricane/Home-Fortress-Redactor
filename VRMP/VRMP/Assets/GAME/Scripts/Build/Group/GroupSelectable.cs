// GroupSelectable.cs
// The group root's Selectable. Highlights the WHOLE group.
//
// A group root owns no mesh, so the ordinary Selectable has nothing to paint and the
// group hovered and selected without any visible feedback at all. Pointing it at one
// member's renderer instead would be worse in a different way: one block of the group
// would light up as if it alone were selected.
//
// So the state is FORWARDED to every member, and each member paints itself with its own
// inspector-assigned hover/select materials — the same ones it uses when it is not in a
// group. A group therefore lights up exactly like the blocks it is made of.
//
// The members' own Selectables are DISABLED (GroupFactory.Attach) so nothing selects them
// individually, but a disabled Behaviour still runs a method called directly on it —
// SetHovered/Select/Deselect all work, because none of them depend on Update or OnEnable.
// That is the same Unity detail that made GetComponentInParent return them; here it works
// in our favour.

using UnityEngine;
using VRMP.Modes;

namespace VRMP.Build.Group
{
    [RequireComponent(typeof(GroupRootTag))]
    public class GroupSelectable : Selectable
    {
        private GroupRootTag _group;

        private GroupRootTag Group
        {
            get
            {
                if (_group == null) _group = GetComponent<GroupRootTag>();
                return _group;
            }
        }

        protected override void ApplyState()
        {
            // Deliberately NOT calling base: the root has no renderer of its own, so the
            // base implementation is a no-op here by construction.
            var group = Group;
            if (group == null) return;

            group.Compact();
            var members = group.Members;

            for (int i = 0; i < members.Count; i++)
            {
                var t = members[i];
                if (t == null) continue;

                var sel = t.GetComponent<Selectable>();
                if (sel == null) continue;

                // Drive the member's OWN state machine rather than writing materials here.
                // It knows its materials, it honours the slot-0-only swap rule that keeps a
                // passthrough window's second material alive, and it will not fight the
                // member's appearance once the group is broken up again.
                switch (State)
                {
                    case HighlightState.Selected:
                        sel.SetHovered(false);
                        sel.Select();
                        break;

                    case HighlightState.Hovered:
                        sel.Deselect();
                        sel.SetHovered(true);
                        break;

                    default:
                        sel.Deselect();
                        sel.SetHovered(false);
                        break;
                }
            }
        }

        /// <summary>
        /// Re-apply the current highlight. Call after the membership changes, so a member
        /// attached to an already-selected group is painted too.
        /// </summary>
        public void RefreshMembers() => ApplyState();
    }
}
