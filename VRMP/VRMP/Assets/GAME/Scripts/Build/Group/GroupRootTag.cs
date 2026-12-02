// GroupRootTag.cs
// Marks the root object of a group and remembers what merging changed about its members.
//
// The root is SYNTHESISED, not a placed block: it has no BlockDefinition, no prefab and
// no PlacedBlockTag. RoomSaveManager sweeps for PlacedBlockTag, so a root carrying one
// would be written to the save as a block whose id resolves to nothing on load. Instead
// only MEMBERSHIP is saved (PlacedBlockTag.GroupId/GroupOrder) and the root is rebuilt
// from it — the same reasoning that keeps a wall joint out of the scene graph, see
// WallJointRegistry's header.
//
// The root deliberately carries a plain Draggable, a Selectable and a Box ResizeProfile,
// so grabbing and resizing it reuse the ordinary object path unchanged — and combined
// bounds come for free, because ResizeGeometry.LocalBounds already walks
// GetComponentsInChildren<MeshFilter>().
//
// Getting a hit on a MEMBER to arrive at those components is not free, though: see
// GroupRoot's header for why GetComponentInParent stops at the member and every entry
// point has to resolve explicitly.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Group
{
    public class GroupRootTag : MonoBehaviour
    {
        [Tooltip("Stable id shared with this group's members (PlacedBlockTag.GroupId). " +
                 "Survives save/load so the group can be rebuilt without references.")]
        public int GroupId;

        // Members in merge order. Rebuilt on load from GroupOrder, so a group always
        // un-merges in the order it was made.
        //
        // NOT serialized (plain readonly field, no [SerializeField]) — deliberately, since
        // a List<Transform> of scene objects is not something to persist. The consequence
        // worth knowing: an Instantiate of a group root copies the hierarchy but NOT this
        // list, so a clone starts with an empty one. GroupFactory.Reidentify rebuilds it,
        // and Compact below re-derives it if anything else ever loses it.
        private readonly List<Transform> _members = new();

        public IReadOnlyList<Transform> Members => _members;

        public void AddMember(Transform t)
        {
            if (t != null && !_members.Contains(t)) _members.Add(t);
        }

        /// <summary>
        /// Drop destroyed members. Call before acting on the list.
        ///
        /// Also RE-DERIVES the list from the children when it is empty but children exist.
        /// The list is the merge ORDER, which the hierarchy does not record, so this is a
        /// repair and not the normal path — but an empty list on a group that plainly has
        /// members would otherwise make Ungroup and Delete silently do nothing, which is
        /// far worse than restoring them in child order.
        /// </summary>
        public void Compact()
        {
            _members.RemoveAll(m => m == null);

            if (_members.Count > 0 || transform.childCount == 0) return;

            for (int i = 0; i < transform.childCount; i++)
                _members.Add(transform.GetChild(i));
        }

        private void OnEnable()  => GroupRegistry.Register(GroupId, this);
        private void OnDisable() => GroupRegistry.Unregister(GroupId, this);
    }
}
