// NavCodec.cs
// Encodes the navigation grid to a base64 blob and back. Modelled on FloorCodec, with the
// same rules — they are what make a save format survivable.
//
// VERSIONED, IN AN ENVELOPE (Core/SaveBlob): magic "NVGV", a layout version, the payload
// length and a CRC-32, all checked before anything is read. An unknown magic, a newer
// version, a short write or a damaged byte returns false and leaves the grid at its
// default rather than half-decoding it into something that looks almost right. Legacy
// "NVG1" blobs (no envelope, same record after the magic) are still read, as layout 1.
//
// The cost quantisation below tops out at 12.75. A terrain that needs more is a layout
// change: bump CurrentVersion and branch in Decode, which is what the version is for.
//
// NEVER HALF-APPLIES. Decoding builds a FRESH grid and the caller's grid is only replaced
// on complete success. A file that runs out mid-record leaves the room exactly as it was,
// which is the difference between "the save is corrupt" and "the room is now corrupt".
//
// DERIVED DATA IS NOT STORED. Passability is recomputed after load, which doubles as a
// structural check on the file: a grid whose points do not actually neighbour each other
// comes back impassable rather than silently wrong.
//
// QUANTISED, DELIBERATELY. Height goes to a short as an offset from the cell, cost to a
// byte — 13 bytes a point instead of 18, halving the file. The cost scale stays
// CONTINUOUS (a byte is still a number, not an enum), so the property that made a float
// worth choosing — new terrain types without a format change — is preserved exactly.

using System;
using System.IO;
using UnityEngine;
using VRMP.Core;

namespace VRMP.Navigation.Save
{
    public static class NavCodec
    {
        private const int Magic = 0x5647564E;         // "NVGV" little-endian: enveloped
        private const int LegacyMagic = 0x3147564E;   // "NVG1": no envelope, layout 1

        // Layout versions. 1 = NVG1 (pre-envelope). 2 = the same record, enveloped.
        private const int CurrentVersion = 2;
        private const int FirstEnvelopedVersion = 2;

        /// <summary>Height quantisation: a short of hundredths of a metre, so ±327 m of
        /// offset at 1 cm precision. Far more range than a cell needs and finer than the
        /// raycast that produced it.</summary>
        private const float HeightScale = 100f;

        /// <summary>Cost quantisation: cost x 20 in a byte, so 0 to 12.75 at 0.05
        /// resolution. Covers normal (1), difficult (3) and fast (0.5) with room to
        /// spare.</summary>
        private const float CostScale = 20f;

        public static string Encode(NavGrid grid)
        {
            if (grid == null || grid.Count == 0) return string.Empty;

            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);

            SaveBlob.Begin(w, Magic, CurrentVersion);
            w.Write(grid.CellSize);
            w.Write(grid.Count);

            for (int slot = 0; slot < grid.Count; slot++)
            {
                var c = grid.GetCell(slot);

                w.Write(c.X);
                w.Write(c.Y);
                w.Write(c.Z);

                // Height as an offset from the cell's own base, not absolute: the offset
                // is small and bounded, so it fits a short where the absolute height
                // would not.
                float baseY = c.Y * grid.CellSize;
                float dy = grid.GetY(slot) - baseY;
                w.Write((short)Mathf.Clamp(Mathf.RoundToInt(dy * HeightScale), short.MinValue, short.MaxValue));

                w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(grid.GetCost(slot) * CostScale), 0, 255));

                // Passable is masked off — it is derived, and a stale copy would outlive
                // the geometry that justified it.
                w.Write((byte)(grid.GetFlags(slot) & ~(NavPointFlags.Passable | NavPointFlags.Doomed)));
            }

            return SaveBlob.Finish(w, stream);
        }

        /// <summary>
        /// Decode into <paramref name="grid"/>, replacing its contents. Returns false and
        /// leaves the grid untouched on any problem.
        ///
        /// ⚠ CELL SIZE IS ADOPTED FROM THE FILE, not forced to the current setting.
        /// Re-gridding is lossy and slow, and snapping to a different size would corrupt
        /// every layer relationship — the whole point of the Y index is that it separates
        /// a bridge from the ground beneath it, and that separation is measured in cells.
        /// </summary>
        public static bool Decode(string encoded, NavGrid grid)
        {
            if (string.IsNullOrEmpty(encoded) || grid == null) return false;

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(encoded);
            }
            catch (FormatException)
            {
                Debug.LogWarning("[NavCodec] not valid base64; navigation data ignored.");
                return false;
            }

            try
            {
                using var stream = new MemoryStream(bytes);
                using var r = new BinaryReader(stream);

                int magic = r.ReadInt32();
                if (magic == Magic)
                {
                    if (!SaveBlob.ReadHeader(r, bytes, FirstEnvelopedVersion, CurrentVersion,
                                             "[NavCodec]", out _))
                        return false;
                }
                else if (magic != LegacyMagic)
                {
                    Debug.LogWarning("[NavCodec] wrong magic; this is not navigation data " +
                                     "this version understands. Left at default.");
                    return false;
                }

                float cellSize = r.ReadSingle();
                if (cellSize <= 0f || cellSize > 10f)
                {
                    Debug.LogWarning($"[NavCodec] implausible cell size {cellSize}; ignored.");
                    return false;
                }

                int count = r.ReadInt32();
                if (count < 0 || count > NavGrid.MaxPoints)
                {
                    Debug.LogWarning($"[NavCodec] point count {count} out of range; ignored.");
                    return false;
                }

                // Decoded into a FRESH grid — see the header. Only swapped in at the end.
                var staging = new NavGrid(cellSize, Mathf.Max(count, 1024));

                for (int i = 0; i < count; i++)
                {
                    int x = r.ReadInt32();
                    int y = r.ReadInt32();
                    int z = r.ReadInt32();
                    float dy = r.ReadInt16() / HeightScale;
                    float cost = r.ReadByte() / CostScale;
                    var flags = (NavPointFlags)r.ReadByte();

                    staging.Set(new NavCell(x, y, z), y * cellSize + dy, cost,
                                flags & ~(NavPointFlags.Passable | NavPointFlags.Doomed));
                }

                CopyInto(staging, grid);
                return true;
            }
            catch (EndOfStreamException)
            {
                Debug.LogWarning("[NavCodec] data ended early; navigation left at default.");
                return false;
            }
        }

        /// <summary>
        /// Move a decoded grid's contents into the live one.
        ///
        /// Copied rather than swapped because the live grid is referenced by the system
        /// and the renderer, and replacing the instance would leave both pointing at the
        /// old one until they happened to re-resolve it.
        /// </summary>
        private static void CopyInto(NavGrid from, NavGrid into)
        {
            into.ResetTo(from.CellSize);

            for (int slot = 0; slot < from.Count; slot++)
                into.Set(from.GetCell(slot), from.GetY(slot), from.GetCost(slot),
                         from.GetFlags(slot));
        }
    }
}
