// GroupRegistry.cs
// Which group root owns which group id.
//
// Modelled on WallJointRegistry, and for the same reasons: a group is identified by an
// ID rather than by references, because RoomSaveManager.Load destroys every block and
// instantiates fresh ones — any reference written to disk is meaningless by definition,
// while an id survives the round trip.
//
// Unlike a wall joint, a group DOES have a scene object (the root). This registry maps
// id -> root so the load's second pass can tell whether a group has already been rebuilt,
// and so ids handed out after a load cannot collide with ids restored from it.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Group
{
    public static class GroupRegistry
    {
        private static readonly Dictionary<int, GroupRootTag> _roots = new();

        private static int _nextGroupId = 1;   // 0 means "not in a group"

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _roots.Clear();
            _nextGroupId = 1;
        }

        /// <summary>Wipe every group. Called when a room is cleared or loaded.</summary>
        public static void Clear() => _roots.Clear();

        public static int NewGroupId() => _nextGroupId++;

        /// <summary>
        /// Keep the counter ahead of ids restored from a save, so a group made after a
        /// load cannot be handed an id that already belongs to a restored one.
        /// </summary>
        public static void ReserveIds(int groupId)
        {
            if (groupId >= _nextGroupId) _nextGroupId = groupId + 1;
        }

        public static void Register(int groupId, GroupRootTag root)
        {
            if (groupId == 0 || root == null) return;
            _roots[groupId] = root;
        }

        public static void Unregister(int groupId, GroupRootTag root)
        {
            if (groupId == 0 || root == null) return;
            // Only drop the entry if it is still THIS root: a rebuild may already have
            // registered a replacement before the old one was disabled.
            if (_roots.TryGetValue(groupId, out var cur) && cur == root)
                _roots.Remove(groupId);
        }

        public static GroupRootTag Find(int groupId) =>
            groupId != 0 && _roots.TryGetValue(groupId, out var r) ? r : null;
    }
}
