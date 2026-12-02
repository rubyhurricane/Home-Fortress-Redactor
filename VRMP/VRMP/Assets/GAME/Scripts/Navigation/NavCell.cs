// NavCell.cs
// The key of one navigation point: integer grid indices, not metres.
//
// THREE INTS, NOT A PACKED LONG.
// Packing (x,y,z) into a single long is the usual trick and it is wrong here. The room
// is anchored in world space, so negative indices are entirely normal — a wall two metres
// west of the origin has a negative X. Packing then needs a bias, the bias needs a range,
// and the whole thing goes quietly wrong near zero where most rooms are built. Three ints
// with a hand-written hash costs nothing extra under IL2CPP and cannot be subtly wrong.
//
// ⚠ IEquatable IS MANDATORY, not a nicety.
// Dictionary<NavCell, T> without IEquatable falls back to ObjectEqualityComparer, which
// BOXES the key on every single lookup. The flood fill does on the order of ten lookups
// per ray over hundreds of thousands of rays, so that is millions of allocations — and it
// presents as "the GC spikes while baking" with no visible cause. Implementing IEquatable
// and passing an explicit comparer is what avoids it.
//
// THE Y INDEX IS A LAYER SEPARATOR, NOT A HEIGHT.
// NavGrid stores the real hit height as a float alongside. Y exists so that the ground
// under a bridge and the bridge deck above it are different keys at the same XZ — which
// is precisely the case Unity's heightfield conflated, and the reason this grid exists.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Navigation
{
    public readonly struct NavCell : IEquatable<NavCell>
    {
        public readonly int X;
        public readonly int Y;
        public readonly int Z;

        public NavCell(int x, int y, int z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        /// <summary>
        /// The cell a world position falls in.
        ///
        /// FloorToInt, not RoundToInt: rounding makes the cell boundary fall in the middle
        /// of a cell, so two positions 1 mm apart on either side of x.5 land in different
        /// cells while looking identical. Flooring makes a cell the half-open interval
        /// [n*size, (n+1)*size), which tiles the world without gaps or overlaps.
        /// </summary>
        public static NavCell FromWorld(Vector3 world, float cellSize)
        {
            float inv = 1f / cellSize;
            return new NavCell(
                Mathf.FloorToInt(world.x * inv),
                Mathf.FloorToInt(world.y * inv),
                Mathf.FloorToInt(world.z * inv));
        }

        /// <summary>The centre of this cell in world space, on the XZ plane. Y comes from
        /// the grid's stored height, not from the index — see the header.</summary>
        public Vector3 ToWorldCentre(float cellSize, float y) =>
            new((X + 0.5f) * cellSize, y, (Z + 0.5f) * cellSize);

        /// <summary>This cell's column, i.e. the same XZ with the layer dropped. Used by
        /// the flood fill to mean "a ray has already been cast down here".</summary>
        public NavCell Column => new(X, 0, Z);

        /// <summary>The cell one step away in XZ, keeping the layer.</summary>
        public NavCell Offset(int dx, int dz) => new(X + dx, Y, Z + dz);

        public bool Equals(NavCell other) => X == other.X && Y == other.Y && Z == other.Z;

        public override bool Equals(object obj) => obj is NavCell c && Equals(c);

        /// <summary>
        /// Teschner's spatial hash primes. Chosen over a shift-and-combine because grid
        /// keys are highly structured — neighbouring cells differ by one in a single
        /// component — and a naive hash puts whole rows of them in the same bucket.
        /// </summary>
        public override int GetHashCode() =>
            unchecked((X * 73856093) ^ (Y * 19349663) ^ (Z * 83492791));

        public override string ToString() => $"({X},{Y},{Z})";

        /// <summary>
        /// The comparer to pass to every Dictionary/HashSet keyed on NavCell.
        ///
        /// A struct comparer, and passed EXPLICITLY. Even with IEquatable implemented,
        /// handing the comparer in is what guarantees the generic is resolved to the
        /// non-boxing path on IL2CPP rather than relying on the runtime finding it.
        /// </summary>
        public readonly struct Comparer : IEqualityComparer<NavCell>
        {
            public bool Equals(NavCell a, NavCell b) => a.Equals(b);
            public int GetHashCode(NavCell c) => c.GetHashCode();
        }

        public static readonly Comparer EqualityComparer = default;
    }
}
