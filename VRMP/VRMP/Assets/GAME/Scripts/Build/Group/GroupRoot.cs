// GroupRoot.cs
// One place that answers "what does the player mean when they click this?".
//
// Clicking any member of a group selects the WHOLE group: the arrows span its combined
// bounds, a grab drags all of it, B/Y deletes all of it. To edit one member you ungroup
// first. So every system that resolves a hit into "the thing being acted on" has to walk
// past the member it hit and up to the root.
//
// NONE of them do it for free, and the reason is a Unity API detail worth stating plainly:
//
//   GetComponentInParent<T>() RETURNS DISABLED COMPONENTS.
//
// Its `includeInactive` flag is about inactive GAMEOBJECTS, not about disabled Behaviours.
// A member whose own Selectable/Draggable has been switched off is still the FIRST match
// walking up from its collider, so every resolution stops at the member and the root is
// never reached. Switching those components off is still worth doing — it stops the
// member acting on its own if something does reach it — but it is NOT what redirects a
// hit to the group. These helpers are.
//
// So every entry point has to resolve explicitly: the selection ray
// (SelectionController.RaycastSelectable), both of GrabHand's target searches, and
// CancelOrDeleteController's touch fallback.

using UnityEngine;
using VRMP.Modes;

namespace VRMP.Build.Group
{
    public static class GroupRoot
    {
        /// <summary>The group root at or above t, or null when t is not in a group.</summary>
        public static Transform Of(Transform t)
        {
            if (t == null) return null;
            var tag = t.GetComponentInParent<GroupRootTag>();
            return tag != null ? tag.transform : null;
        }

        /// <summary>Is this transform inside a group (or the root of one)?</summary>
        public static bool IsGrouped(Transform t) => Of(t) != null;

        /// <summary>The group root if t is in a group, otherwise t itself.</summary>
        public static Transform Resolve(Transform t) => Of(t) ?? t;

        /// <summary>
        /// The same resolution at the selection layer. Falls back to the member when the
        /// root has no Selectable, so a malformed group can still be picked rather than
        /// becoming unselectable.
        /// </summary>
        public static Selectable ResolveSelectable(Selectable s)
        {
            if (s == null) return null;

            var root = Of(s.transform);
            if (root == null || root == s.transform) return s;

            var rootSel = root.GetComponent<Selectable>();
            return rootSel != null ? rootSel : s;
        }

        /// <summary>
        /// The same resolution at the grab layer: a hit on any member yields the GROUP's
        /// Draggable, so dragging one block moves the whole group.
        /// </summary>
        public static VRMP.Build.Draggable ResolveDraggable(VRMP.Build.Draggable d)
        {
            if (d == null) return null;

            var root = Of(d.transform);
            if (root == null || root == d.transform) return d;

            var rootDrag = root.GetComponent<VRMP.Build.Draggable>();
            return rootDrag != null ? rootDrag : d;
        }
    }
}
