// NavPointFlags.cs
// Per-point state that is not a number.
//
// A [Flags] byte rather than several bools: the grid holds hundreds of thousands of
// points in parallel arrays, and one byte per point against three is 400 KB saved at the
// working size. It is also what makes the save format a single byte per point.
//
// COST IS NOT IN HERE. "Normal / difficult / fast" is a float on the grid, deliberately,
// so a new kind of terrain is a new number rather than a new enum value and a new save
// format. These flags are for facts that are true or false.

using System;

namespace VRMP.Navigation
{
    [Flags]
    public enum NavPointFlags : byte
    {
        None = 0,

        /// <summary>
        /// Something can stand here.
        ///
        /// DERIVED, NEVER SAVED. It is recomputed from the point's neighbours, so writing
        /// it to disk would let a stale value outlive the geometry that justified it. The
        /// recompute after load doubles as a structural check on the file — the same rule
        /// FloorCodec follows for its neighbour links.
        /// </summary>
        Passable = 1 << 0,

        /// <summary>
        /// A player brush wrote this point.
        ///
        /// This is what protects hand-painted work from the auto fill: the fill only
        /// creates points where none exist, so a painted point is never overwritten. The
        /// flag has to survive a save/load or the protection would silently lapse the
        /// first time the room is reopened.
        /// </summary>
        Painted = 1 << 1,

        /// <summary>The auto flood fill created this point.</summary>
        Auto = 1 << 2,

        /// <summary>
        /// The support check found nothing under this point; it is drawn red and fading and
        /// will be removed when the fade ends (NavSupportValidator). TRANSIENT, NEVER SAVED.
        ///
        /// Bit 4, not 3: NavPoints.shader is shared with the air overlay, which puts
        /// AirPointFlags.OpenSky in bit 3. The shader tests this bit for both grids.
        /// </summary>
        Doomed = 1 << 4,
    }
}
