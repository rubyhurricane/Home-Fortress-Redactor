// AirPointFlags.cs
// Per-node state of the flying grid that is not a number. Same rules as NavPointFlags:
// a byte, cost lives on the grid as a float, and Passable is derived and never saved.

using System;

namespace VRMP.Navigation
{
    [Flags]
    public enum AirPointFlags : byte
    {
        None = 0,

        /// <summary>The node has at least one link a flyer can use. DERIVED, NEVER SAVED —
        /// see NavPointFlags.Passable.</summary>
        Passable = 1 << 0,

        /// <summary>A player brush wrote this node; the auto fill never overwrites it.</summary>
        Painted = 1 << 1,

        /// <summary>The auto flood fill created this node.</summary>
        Auto = 1 << 2,

        /// <summary>
        /// Nothing above this node inside the fill volume: its ceiling is the volume's top,
        /// not a real surface. Every OpenSky node overlaps every other one vertically, which
        /// is what stitches the street, the wall tops and the roofs into one "sky" without a
        /// separate layer for it.
        /// </summary>
        OpenSky = 1 << 3,

        /// <summary>Nothing under this node any more; red, fading, about to be removed —
        /// see NavPointFlags.Doomed (same bit, same shader). TRANSIENT, NEVER SAVED.</summary>
        Doomed = 1 << 4,
    }
}
