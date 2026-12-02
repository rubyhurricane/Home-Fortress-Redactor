// RoomData.cs
// Serializable model of a saved room. Designed to grow: PlacedBlock has an
// extensible key/value list for future per-block parameters, and RoomData has
// a version field so old saves can be migrated.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Save
{
    [Serializable]
    public class RoomData
    {
        // Bump when the format changes; load code can migrate old versions.
        // STILL 1 AFTER GROUPS WERE ADDED, deliberately. Group membership rides in each
        // block's `parameters` as two new optional keys, which old saves simply lack and
        // ApplyParameters leaves at zero — and the `scale` field kept its exact meaning
        // (RoomSaveManager.ScaleRelativeToPivot converts rather than redefining it). There
        // is no migration to perform, so a bump would only invite a `if (version < 2)`
        // branch with nothing to do in it. Bump this when a field's MEANING changes.
        //
        // ALSO BUMP IT WITH ANY BLOB CODEC'S CurrentVersion (Floor/Ceiling/Nav/Air) when
        // the new layout is one an older build cannot read. RoomSaveManager.Load refuses a
        // room newer than CurrentVersion WHOLE; a codec refuses only its own blob, so an
        // older build would load the room without that section — and its next autosave
        // would write the room back without it. (Introducing the envelope did not bump
        // it: builds from before it never read this field, so a bump would guard nothing.)
        public const int CurrentVersion = 1;
        public int version = CurrentVersion;

        // SUPERSEDED by `floor` below. Left in place because removing it would change
        // the serialized layout for no gain, but nothing reads or writes it any more:
        // RoomSaveManager._floor is unassigned in the scene, so both of its branches
        // were already dead. Do not wire it back up.
        public float floorHeight;

        // The sculpted floor: every storey, as base64 (see FloorCodec).
        //
        // NOT a block. It is one scene-wide object like the world pivot, so it sits
        // here rather than in `blocks` — which also keeps it out of BlockCatalog and
        // therefore out of the player's build menu. Null in saves written before the
        // floor existed, which correctly leaves the scene's authored floor alone.
        public VRMP.Floor.Save.FloorSaveData floor;

        // The ceiling panels. Not blocks either, and for the same reasons as the floor —
        // no prefab, no catalog entry, and they must not appear in the build menu.
        //
        // Each panel stores the WALLS it hangs from rather than its geometry, so a loaded
        // ceiling still follows those walls. That makes it depend on the blocks, which is
        // why RoomSaveManager restores it AFTER them (the floor goes before).
        public VRMP.Ceiling.Save.CeilingSaveData ceiling;

        // Navigation grid. Absent in rooms saved before it existed, which JsonUtility
        // leaves null and NavigationSystem treats as "no data" — so no version bump.
        public VRMP.Navigation.Save.NavSaveData nav;

        // Flying-navigation grid. Same rule as `nav`: null in older rooms, no version bump.
        public VRMP.Navigation.Save.AirNavSaveData air;

        public List<PlacedBlock> blocks = new();
    }

    [Serializable]
    public class PlacedBlock
    {
        public string blockId;        // BlockDefinition.Id
        public Vector3 position;
        public Quaternion rotation;

        // Walls/columns carry their size in localScale (the prefab is a unit cube),
        // so without this nothing keeps its dimensions across a save. Defaults to one
        // so saves written before this field existed load at the prefab's own size.
        public Vector3 scale = Vector3.one;

        // Room for future per-block parameters without changing the format.
        public List<BlockParam> parameters = new();
    }

    [Serializable]
    public struct BlockParam
    {
        public string key;
        public string value;
    }
}
