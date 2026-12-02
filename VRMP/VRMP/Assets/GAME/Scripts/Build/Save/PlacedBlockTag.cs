// PlacedBlockTag.cs
// Marks a spawned block instance so the room saver knows which BlockDefinition it
// came from. Added automatically by BuildManager when a block is placed.
//
// Future per-block parameters can be exposed here (override CollectParameters /
// ApplyParameters) so they round-trip through save/load.
//
// GROUP MEMBERSHIP LIVES HERE, ON THE BASE CLASS, and not on a GroupMemberTag subclass.
// A GameObject can only usefully carry ONE PlacedBlockTag — RoomSaveManager finds blocks
// with GetComponent<PlacedBlockTag>() and each tag owns the BlockId — which is why
// WallDataTag merged openings and joints into a single tag rather than chaining
// subclasses. A GroupMemberTag would collide with WallDataTag the moment anything is
// both grouped and a wall. Walls cannot be grouped today, but that is a rule of the
// GROUP TOOL (GroupController._forbidden, editable in the inspector), not a guarantee
// this class may rely on. See WallDataTag's header.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build.Save;

namespace VRMP.Build
{
    public class PlacedBlockTag : MonoBehaviour
    {
        [Tooltip("Id of the BlockDefinition this instance was placed from.")]
        public string BlockId;

        [Tooltip("Group this block belongs to (0 = not grouped). Set by MergeGroupCommand. " +
                 "The group ROOT is not saved — it has no prefab to spawn from — so this is " +
                 "the only record of the group, and GroupRebuilder recreates the root from it.")]
        public int GroupId;

        [Tooltip("Position within the group, so members restore in the order they were merged.")]
        public int GroupOrder;

        public const string KeyGroupId    = "groupId";
        public const string KeyGroupOrder = "groupOrder";

        /// <summary>
        /// Override to write custom parameters into a save entry.
        /// An override MUST call base first, or the block's group membership is silently
        /// dropped on save.
        /// </summary>
        public virtual void CollectParameters(List<BlockParam> into)
        {
            // Only write what there is to say, mirroring WallDataTag's ids.
            if (GroupId == 0) return;

            into.Add(new BlockParam { key = KeyGroupId,    value = GroupId.ToString() });
            into.Add(new BlockParam { key = KeyGroupOrder, value = GroupOrder.ToString() });
        }

        /// <summary>
        /// Override to restore custom parameters when loading.
        /// An override MUST call base first, or the block comes back ungrouped.
        /// </summary>
        public virtual void ApplyParameters(List<BlockParam> from)
        {
            if (from == null) return;

            for (int i = 0; i < from.Count; i++)
            {
                switch (from[i].key)
                {
                    case KeyGroupId:    GroupId    = ParseInt(from[i].value); break;
                    case KeyGroupOrder: GroupOrder = ParseInt(from[i].value); break;
                }
            }

            // Keep the id counter ahead of everything restored, or a group made after a
            // load would collide with one that came out of the save.
            VRMP.Build.Group.GroupRegistry.ReserveIds(GroupId);
        }

        protected static int ParseInt(string s) => int.TryParse(s, out int v) ? v : 0;
    }
}
