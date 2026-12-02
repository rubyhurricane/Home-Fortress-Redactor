// GroupFactory.cs
// Builds a group root and attaches members to it.
//
// ONE implementation, shared by MergeGroupCommand (the player merged) and GroupRebuilder
// (a save was loaded). Two copies would drift, and that exact drift is what silently ate
// saved openings once already — see the "UPGRADE THE TAG BEFORE RESTORING PARAMETERS"
// comment in RoomSaveManager.Load. A group that comes back from disk must be assembled
// the same way as one made by hand, or the two behave differently and only one of them
// ever gets tested.
//
// The root is a bare GameObject: no mesh, no PlacedBlockTag, identity rotation, unit
// scale, sitting at the centre of the members' combined bounds.
//
//   NO MESH       — ResizeGeometry.LocalBounds walks GetComponentsInChildren<MeshFilter>,
//                   so the members' meshes ARE the group's bounds. A mesh on the root
//                   would be counted as part of the group's extent.
//   NO TAG        — RoomSaveManager sweeps PlacedBlockTag; a tagged root would be saved
//                   as a block whose id resolves to no prefab on load.
//   IDENTITY ROT  — LocalBounds and the arrow placement both derive from the root's
//                   rotation. Inheriting the first member's rotation would give a group
//                   of differently-turned blocks arrows skewed to one of them.
//   UNIT SCALE    — so a resize drag starts from 1, and the member scales (saved
//                   pivot-relative, see RoomSaveManager.Capture) round-trip exactly.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build.Resize;
using VRMP.Modes;

namespace VRMP.Build.Group
{
    public static class GroupFactory
    {
        // ResizeProfile defaults to a 10 m maximum, which a room-sized group exceeds on
        // the spot — it would spawn with arrows that refuse to move.
        public const float MaxGroupSize = 50f;
        public const float MinGroupSize = 0.05f;

        /// <summary>
        /// Create a root for these members and parent them under it. Does NOT set GroupId
        /// on the members — the caller owns that, because a merge assigns a fresh id while
        /// a rebuild reuses the one that came out of the save.
        /// </summary>
        public static GroupRootTag CreateRoot(IReadOnlyList<Transform> members, int groupId)
        {
            if (members == null || members.Count == 0) return null;

            var go = new GameObject($"[ Group {groupId} ]");

            // Under the world pivot, like every placed block: the room moves as a whole in
            // RoomPositioning, and a group left outside it would stay behind.
            go.transform.SetParent(WorldPivot.Root, false);

            Bounds b = CombinedWorldBounds(members);
            go.transform.SetPositionAndRotation(b.center, Quaternion.identity);
            go.transform.localScale = Vector3.one;

            var tag = go.AddComponent<GroupRootTag>();
            tag.GroupId = groupId;

            // Selectable requires a Collider. A TRIGGER one: the selection ray and
            // GrabHand's touch path both use QueryTriggerInteraction.Ignore, so this is
            // invisible to them — the player always hits a MEMBER and the walk up to the
            // root is done by GroupRoot's resolve helpers, not by this collider. A
            // solid collider would instead sit as an invisible box in front of the members
            // and swallow every ray aimed at them.
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = b.size;

            // GroupSelectable, not a plain Selectable: the root has no mesh, so it
            // forwards the highlight to every member instead of painting itself. A plain
            // one would leave the group with no hover/select feedback at all.
            var sel = go.AddComponent<GroupSelectable>();
            sel.SetHighlightRenderer(null);   // see Selectable.SetHighlightRenderer

            go.AddComponent<Draggable>();

            var profile = go.AddComponent<ResizeProfile>();
            profile.Shape = ResizeShape.Box;
            profile.MinSize = MinGroupSize;
            profile.MaxSize = MaxGroupSize;

            for (int i = 0; i < members.Count; i++)
                Attach(tag, members[i]);

            // Attach cleared each member's highlight on the way in, so re-assert whatever
            // the group's own state is now that it actually has members. Matters when a
            // group is rebuilt while selected (UngroupCommand.Undo).
            sel.RefreshMembers();

            CollectMemberPins(tag);

            // GroupRootTag.OnEnable already ran (AddComponent on an active object) before
            // GroupId was set, so it registered under id 0 and did nothing. Register now.
            GroupRegistry.Register(groupId, tag);

            return tag;
        }

        /// <summary>
        /// Put one object into a group: reparent it, record it, and stand its own
        /// interaction components down.
        /// </summary>
        public static void Attach(GroupRootTag root, Transform member)
        {
            if (root == null || member == null) return;

            member.SetParent(root.transform, true);   // keep the world pose
            root.AddMember(member);

            // Stand the member's own interaction components down.
            //
            // THIS IS NOT WHAT REDIRECTS A HIT TO THE GROUP — GetComponentInParent returns
            // DISABLED components (its includeInactive flag is about GameObjects, not
            // Behaviours), so a member is still the first match walking up from its
            // collider whether or not this runs. The redirection is done explicitly by
            // GroupRoot.ResolveSelectable/ResolveDraggable at each entry point; see
            // GroupRoot's header.
            //
            // It is still worth doing: it clears any highlight the member was wearing, and
            // it means a member that some future code path reaches directly cannot quietly
            // act on its own behind the group's back.
            //
            // Disabled, not destroyed: ungrouping must give them back exactly as they
            // were, and a destroyed component cannot be restored with its inspector values.
            SetMemberComponentsEnabled(member, false);
        }

        /// <summary>
        /// Lift the members' pins onto the group.
        ///
        /// A pin says "this point in the world does not move". That statement outlives the
        /// merge — a block pinned to the floor is still pinned to the floor once it is in
        /// a group — but nothing would honour it: every consumer (GrabHand, the resize
        /// arrows, the stick) reads GetComponent&lt;PinState&gt; on the object it acts on,
        /// which for a group is the ROOT. A member's own PinState is left holding pins
        /// that are invisible and inert.
        ///
        /// So they are copied up, converted from member-local into root-local space. The
        /// members KEEP their own copies untouched, which is what makes ungrouping give
        /// each block back exactly the pins it arrived with.
        ///
        /// A fully-pinned member pins the whole group: it cannot move, so nothing
        /// containing it can move either.
        /// </summary>
        public static void CollectMemberPins(GroupRootTag root)
        {
            if (root == null) return;

            root.Compact();
            var members = root.Members;

            VRMP.Build.Pin.PinState rootPin = null;
            bool anyFull = false;

            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (m == null) continue;

                var memberPin = m.GetComponent<VRMP.Build.Pin.PinState>();
                if (memberPin == null || !memberPin.HasAnyPin) continue;

                if (rootPin == null)
                {
                    rootPin = root.GetComponent<VRMP.Build.Pin.PinState>();
                    if (rootPin == null)
                        rootPin = root.gameObject.AddComponent<VRMP.Build.Pin.PinState>();
                }

                anyFull |= memberPin.FullyPinned;

                var pts = memberPin.PinnedLocal;
                for (int k = 0; k < pts.Count; k++)
                {
                    // member-local -> world -> root-local. Not a plain offset: the member
                    // may be rotated and scaled relative to the root.
                    Vector3 world = m.TransformPoint(pts[k]);
                    rootPin.AddPoint(root.transform.InverseTransformPoint(world));
                }
            }

            if (anyFull && rootPin != null && !rootPin.FullyPinned) rootPin.ToggleFull();
        }

        /// <summary>
        /// Push pins made ON the group back down to the members, before it is dissolved.
        ///
        /// The mirror of CollectMemberPins, and needed for the same reason: the root's
        /// PinState dies with the root, so a pin the player placed on the group would
        /// simply be lost on ungroup — the blocks come apart no longer fixed to anything.
        ///
        /// Each point goes to the member whose bounds it falls in (nearest, if it is in
        /// none — a pin sits on a corner, which is on the boundary). A pin belongs to the
        /// geometry it was placed on; handing it to every member would over-constrain
        /// blocks nowhere near it.
        ///
        /// A fully-pinned GROUP fully pins every member: nothing in it was allowed to move.
        /// </summary>
        public static void DistributePinsToMembers(GroupRootTag root)
        {
            if (root == null) return;

            var rootPin = root.GetComponent<VRMP.Build.Pin.PinState>();
            if (rootPin == null || !rootPin.HasAnyPin) return;

            root.Compact();
            var members = root.Members;
            if (members.Count == 0) return;

            var pts = rootPin.PinnedLocal;

            for (int k = 0; k < pts.Count; k++)
            {
                Vector3 world = root.transform.TransformPoint(pts[k]);

                Transform owner = NearestMember(members, world);
                if (owner == null) continue;

                var memberPin = owner.GetComponent<VRMP.Build.Pin.PinState>();
                if (memberPin == null)
                    memberPin = owner.gameObject.AddComponent<VRMP.Build.Pin.PinState>();

                memberPin.AddPoint(owner.InverseTransformPoint(world));
            }

            if (!rootPin.FullyPinned) return;

            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (m == null) continue;

                var memberPin = m.GetComponent<VRMP.Build.Pin.PinState>();
                if (memberPin == null)
                    memberPin = m.gameObject.AddComponent<VRMP.Build.Pin.PinState>();

                if (!memberPin.FullyPinned) memberPin.ToggleFull();
            }
        }

        // Which member does this world point sit on? Renderer bounds, distance to the
        // closest point on the box — zero for anything the point is inside, so a corner
        // shared by two blocks resolves to whichever is listed first rather than to both.
        private static Transform NearestMember(IReadOnlyList<Transform> members, Vector3 world)
        {
            Transform best = null;
            float bestSqr = float.MaxValue;

            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (m == null) continue;

                float d = float.MaxValue;

                var renderers = m.GetComponentsInChildren<Renderer>();
                for (int r = 0; r < renderers.Length; r++)
                {
                    if (renderers[r] == null || !renderers[r].enabled) continue;
                    d = Mathf.Min(d, (renderers[r].bounds.ClosestPoint(world) - world).sqrMagnitude);
                }

                // No renderer: fall back to the transform, so it can still win if it is
                // the only member.
                if (d == float.MaxValue) d = (m.position - world).sqrMagnitude;

                if (d < bestSqr) { bestSqr = d; best = m; }
            }

            return best;
        }

        /// <summary>Take one object back out of a group, restoring its own components.</summary>
        public static void Detach(Transform member, Transform newParent)
        {
            if (member == null) return;

            member.SetParent(newParent, true);
            SetMemberComponentsEnabled(member, true);
        }

        /// <summary>Turn a member's own grab/select components on or off.</summary>
        public static void SetMemberComponentsEnabled(Transform member, bool on)
        {
            if (member == null) return;

            var drag = member.GetComponent<Draggable>();
            if (drag != null) drag.enabled = on;

            var sel = member.GetComponent<Selectable>();
            if (sel != null)
            {
                // Clear the highlight in BOTH directions.
                //
                // Going in: a member merged while hovered would keep its hover material
                // for good, because once the ray resolves to the root nothing ever calls
                // SetHovered(false) on the member again.
                //
                // Coming out: while grouped the member wears whatever GroupSelectable
                // painted on it. Detaching a SELECTED group leaves every member lit with
                // no group left to clear them — visible on an ungroup redo, and on
                // MergeGroupCommand.Undo. The object leaves the group looking exactly as
                // it did before it joined.
                sel.SetHovered(false);
                sel.Deselect();
                sel.enabled = on;
            }
        }

        /// <summary>
        /// Give a freshly Instantiated copy of a group root its OWN identity.
        ///
        /// Instantiate already deep-copies the hierarchy correctly — members, meshes,
        /// scales, the root's Draggable and ResizeProfile all come across. What it cannot
        /// do is make the copy a DIFFERENT group: the copied root and every copied member
        /// still carry the original's GroupId. Two groups sharing an id means
        /// GroupRegistry can only hold one of them, and a save writes both groups' members
        /// under the same id so the load rebuilds them as one impossible group straddling
        /// two places.
        ///
        /// This is the group-level counterpart of the pin/joint clearing in
        /// GrabHand.StartDuplicateDrag — same hazard, but a group cannot simply be cleared
        /// to zero: it needs a fresh id, on the root AND on every member.
        ///
        /// Also rebuilds the member LIST: GroupRootTag._members is not serialized, so the
        /// copy's list is empty however faithfully the transforms were cloned.
        /// </summary>
        public static GroupRootTag Reidentify(GameObject copiedRoot)
        {
            if (copiedRoot == null) return null;

            var tag = copiedRoot.GetComponent<GroupRootTag>();
            if (tag == null) return null;

            int newId = GroupRegistry.NewGroupId();

            // OnEnable already registered this tag under the ORIGINAL id, where it
            // overwrote the real group's entry. Put that back before claiming a new id.
            GroupRegistry.Unregister(tag.GroupId, tag);

            tag.GroupId = newId;
            copiedRoot.name = $"[ Group {newId} ]";

            // Direct children only: a group's members are its immediate children by
            // construction, and recursing would sweep up an opening marker or any other
            // decoration a member carries.
            var members = new List<Transform>(copiedRoot.transform.childCount);
            for (int i = 0; i < copiedRoot.transform.childCount; i++)
                members.Add(copiedRoot.transform.GetChild(i));

            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                tag.AddMember(m);

                var placed = m.GetComponent<PlacedBlockTag>();
                if (placed != null)
                {
                    placed.GroupId = newId;
                    placed.GroupOrder = i;
                }

                // A copied member must not inherit the source's pins or wall joints, for
                // the same reason a copied single block must not — it stands somewhere
                // else. GrabHand does this for the object it copies directly; for a group
                // the real blocks are one level down, where that code never reaches.
                var pin = m.GetComponent<VRMP.Build.Pin.PinState>();
                if (pin != null) Object.Destroy(pin);

                var wallData = m.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>();
                if (wallData != null)
                {
                    wallData.WallUid = 0;
                    wallData.JointA = 0;
                    wallData.JointB = 0;
                }

                // Instantiate copies component ENABLED state, so members come across
                // already stood down. Re-run it anyway: it also clears the highlight the
                // source was wearing, which the copy would otherwise keep for good.
                SetMemberComponentsEnabled(m, false);
            }

            GroupRegistry.Register(newId, tag);

            var sel = copiedRoot.GetComponent<GroupSelectable>();
            if (sel != null) sel.RefreshMembers();

            return tag;
        }

        /// <summary>
        /// The world-space box enclosing these objects' meshes.
        ///
        /// Renderer bounds rather than collider bounds: this decides where the root sits
        /// and how big it reads as, and the player is aiming at what they can SEE.
        /// </summary>
        public static Bounds CombinedWorldBounds(IReadOnlyList<Transform> members)
        {
            bool any = false;
            Bounds b = new Bounds();

            for (int i = 0; i < members.Count; i++)
            {
                var t = members[i];
                if (t == null) continue;

                var renderers = t.GetComponentsInChildren<Renderer>();
                for (int r = 0; r < renderers.Length; r++)
                {
                    var rend = renderers[r];
                    if (rend == null || !rend.enabled) continue;

                    if (!any) { b = rend.bounds; any = true; }
                    else b.Encapsulate(rend.bounds);
                }
            }

            // No renderers at all (every member invisible): fall back to the transforms
            // themselves, so the root still lands among the members rather than at origin.
            if (!any)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    var t = members[i];
                    if (t == null) continue;

                    if (!any) { b = new Bounds(t.position, Vector3.one * 0.1f); any = true; }
                    else b.Encapsulate(t.position);
                }
            }

            return b;
        }
    }
}
