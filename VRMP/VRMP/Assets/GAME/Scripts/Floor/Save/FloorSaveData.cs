// FloorSaveData.cs
// The floor's slot in the room file, and the glue that reads and writes it.
//
// WHY NOT A SYNTHETIC BlockDefinition + FloorDataTag
// The plan's first sketch was to give the floor a catalog entry with Id
// "__floor__" so RoomSaveManager's existing block loop would carry it for free.
// That path was dropped on contact with the catalog: BlockCatalog.asset already
// contains a duplicate-id collision ([Block]-Semple box and [GAME]-bots both use
// "blockPortal"), BuildLookup logs an error and silently collapses colliding
// entries, and adding a fake block to a catalog the building menu also reads
// means it shows up as something the player can place.
//
// The floor is not a block. It is one scene-wide object, exactly like the world
// pivot. So it gets one extra field on RoomData and four lines in
// RoomSaveManager, which is less machinery than a fake catalog entry — and it
// keeps the floor out of the player's build menu.
//
// FORWARD COMPATIBILITY: RoomData.version is NOT bumped. A save written before
// this existed simply has no `floor` field, JsonUtility leaves it null, and the
// floor stays at whatever the scene authored. That is the same migration pattern
// groups used, and the reason RoomData's own comment says to bump the version
// only when a field's MEANING changes.

using System;
using System.Collections.Generic;

namespace VRMP.Floor.Save
{
    /// <summary>The whole floor, as it appears in a room file.</summary>
    [Serializable]
    public class FloorSaveData
    {
        /// <summary>Which storey was being edited when the room was saved.</summary>
        public int activeIndex;

        /// <summary>One base64 blob per storey — see FloorCodec.</summary>
        public List<string> levels = new();
    }
}
