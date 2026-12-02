// GroupRebuilder.cs
// Rebuild every group after a room load.
//
// A group root is not a saved block — it has no BlockDefinition and no prefab to spawn
// from (see GroupFactory). Only MEMBERSHIP survives to disk, on each member's
// PlacedBlockTag.GroupId/GroupOrder. This turns that back into a hierarchy.
//
// MUST RUN AFTER THE WHOLE SPAWN LOOP, for exactly the reason WallJointRegistry.WeldAll
// does: a group's members are instantiated at different iterations of that loop, so a
// root built partway through would be missing everyone spawned after it. RoomSaveManager
// calls both from the same place, once the room is complete.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Group
{
    public static class GroupRebuilder
    {
        public static void RebuildAll()
        {
            // ACTIVE ONLY, matching RoomSaveManager.Capture's sweep. A deactivated block is
            // one that was deleted (DeleteBlockCommand deactivates so undo can restore it);
            // it was never written to the save, so it must not pull a group back either.
            var tags = Object.FindObjectsByType<PlacedBlockTag>(FindObjectsSortMode.None);

            var byGroup = new Dictionary<int, List<PlacedBlockTag>>();

            for (int i = 0; i < tags.Length; i++)
            {
                var tag = tags[i];
                if (tag == null || tag.GroupId == 0) continue;

                if (!byGroup.TryGetValue(tag.GroupId, out var list))
                {
                    list = new List<PlacedBlockTag>(4);
                    byGroup[tag.GroupId] = list;
                }
                list.Add(tag);
            }

            int rebuilt = 0;

            foreach (var pair in byGroup)
            {
                var list = pair.Value;

                // A group of one is not a group: it would give the player a root that looks
                // and behaves exactly like a lone block but cannot be edited without an
                // ungroup they have no reason to guess at. Can happen when the other
                // members were deleted before the save. Clear the stale id so it does not
                // keep coming back on every subsequent load.
                if (list.Count < 2)
                {
                    for (int i = 0; i < list.Count; i++)
                    { list[i].GroupId = 0; list[i].GroupOrder = 0; }
                    continue;
                }

                // Restore the merge order, so ungrouping a loaded group behaves like
                // ungrouping the one that was saved.
                list.Sort((a, b) => a.GroupOrder.CompareTo(b.GroupOrder));

                var members = new List<Transform>(list.Count);
                for (int i = 0; i < list.Count; i++) members.Add(list[i].transform);

                // The SAME factory the player's merge goes through — a loaded group and a
                // hand-made one must be the same thing, or only one of them gets tested.
                if (GroupFactory.CreateRoot(members, pair.Key) != null) rebuilt++;
            }

            if (rebuilt > 0) Debug.Log($"[VRMP] Rebuilt {rebuilt} group(s) from the save.");
        }
    }
}
