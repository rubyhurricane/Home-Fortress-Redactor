// CeilingSaveData.cs
// The ceilings' slot in the room file.
//
// WHY NOT A SYNTHETIC BlockDefinition
// Same answer as the floor, for the same reasons: BlockCatalog.asset already contains a
// duplicate-id collision, BuildLookup logs an error and silently collapses colliding
// entries, and adding a fake block to a catalog the building menu also reads means it
// shows up as something the player can place from the palette.
//
// A ceiling panel is also not a block in any other sense — it has no prefab, its geometry
// is derived from walls rather than authored, and it is created by drawing rather than by
// spawning. So ceilings get one extra field on RoomData and four lines in RoomSaveManager,
// which is less machinery than a fake catalog entry.
//
// FORWARD COMPATIBILITY: RoomData.version is NOT bumped. A save written before this
// existed simply has no `ceiling` field, JsonUtility leaves it null, and ApplySave
// early-returns leaving the scene alone. Same migration pattern as groups and the floor,
// and the reason RoomData's own comment says to bump the version only when a field's
// MEANING changes.

using System;
using System.Collections.Generic;

namespace VRMP.Ceiling.Save
{
    /// <summary>Every ceiling panel, as it appears in a room file.</summary>
    [Serializable]
    public class CeilingSaveData
    {
        /// <summary>One base64 blob per panel — see CeilingCodec.</summary>
        public List<string> surfaces = new();
    }
}
