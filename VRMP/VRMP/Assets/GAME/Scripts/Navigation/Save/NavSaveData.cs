// NavSaveData.cs
// The navigation grid's slot in the room file.
//
// One base64 string, exactly like FloorSaveData's per-storey blobs, and for the same
// reason: base64's alphabet is already JSON-safe, so it passes through JsonUtility with
// no escaping to get wrong and no List<T> wrapper to pay for. The measured alternative —
// nested JSON with escaped separators — was over half again as large.

using System;

namespace VRMP.Navigation.Save
{
    [Serializable]
    public class NavSaveData
    {
        /// <summary>The whole grid, encoded by NavCodec. Empty means "no navigation data",
        /// which is a legitimate state rather than an error.</summary>
        public string grid;

        /// <summary>
        /// Which frame the grid was written in. 1 = WorldPivot space (NavSpace) — every save
        /// from now on, which is what makes navigation come back where the room is.
        /// 0 = absent = an older room written in WORLD space, from before the grid followed
        /// the pivot. Those load unchanged (as if pivot space) with a warning: their world
        /// frame is unknown, and resampling a lattice into a yawed frame would tear it.
        /// </summary>
        public int space;

        public const int PivotSpace = 1;
    }
}
