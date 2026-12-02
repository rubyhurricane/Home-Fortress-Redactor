// AirCodec.cs
// Encodes the flying grid to base64 and back. NavCodec's rules apply unchanged — versioned
// in an envelope, decoded into a fresh grid and only then copied in, Passable never stored.
//
// LINKS ARE STORED, unlike passability. A link band is a measurement — up to a dozen
// overlap queries for a link that crosses a wall — not something derivable from the
// nodes. Recomputing them on load would be a full fill's worth of physics, in a frame,
// against a room that may not have finished loading its colliders.
//
// Only +X and +Z are written; the grid mirrors each one onto the far node when it is set.
//
// Per node: 3 x int key, floor offset (short, cm from the key's base), gap height (short,
// cm), cost (byte), flags (byte), then for +X and for +Z a link count (byte) and that many
// bands as (lo, hi) shorts in cm above the floor. 24 bytes a node with one link a side.
//
// VERSIONS. 1 = "NVA1": exactly one band a side ((lo, hi) shorts, short.MinValue = no
// link) — the grid could not hold more until a node could link both under a bridge and
// over it. 2 = "NVA2": the per-side link count above. 3 = the NVA2 record inside the
// Core/SaveBlob envelope (magic "NVAV", version, length, CRC-32). Both legacy magics are
// still read, so rooms saved before load unchanged.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using VRMP.Core;

namespace VRMP.Navigation.Save
{
    public static class AirCodec
    {
        private const int Magic = 0x5641564E;     // "NVAV" little-endian: enveloped
        private const int MagicV2 = 0x3241564E;   // "NVA2": no envelope, layout 2
        private const int MagicV1 = 0x3141564E;   // "NVA1": no envelope, layout 1

        // Bump when the LAYOUT changes, and branch in Decode.
        private const int CurrentVersion = 3;
        private const int FirstEnvelopedVersion = 3;

        private const float HeightScale = 100f;
        private const float CostScale = 20f;
        private const short NoLink = short.MinValue;

        private struct StoredLink
        {
            public int Node, Dir;
            public short Lo, Hi;
        }

        public static string Encode(AirGrid grid)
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
                float floor = grid.GetFloor(slot);

                w.Write(c.X);
                w.Write(c.Y);
                w.Write(c.Z);
                w.Write(Q(floor - c.Y * grid.CellSize));
                w.Write(Q(grid.GetCeil(slot) - floor));
                w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(grid.GetCost(slot) * CostScale), 0, 255));
                w.Write((byte)(grid.GetFlags(slot) & ~(AirPointFlags.Passable | AirPointFlags.Doomed)));

                WriteLinks(w, grid, slot, AirGrid.PosX, floor);
                WriteLinks(w, grid, slot, AirGrid.PosZ, floor);
            }

            return SaveBlob.Finish(w, stream);
        }

        private static void WriteLinks(BinaryWriter w, AirGrid grid, int slot, int dir, float floor)
        {
            int n = 0;
            for (int l = grid.FirstLink(slot, dir); l >= 0 && n < 255; l = grid.NextLink(l)) n++;
            w.Write((byte)n);

            int written = 0;
            for (int l = grid.FirstLink(slot, dir); l >= 0 && written < n; l = grid.NextLink(l), written++)
            {
                grid.TryGetLink(slot, dir, l, out float lo, out float hi, out _);
                w.Write(Q(lo - floor));
                w.Write(Q(hi - floor));
            }
        }

        private static short Q(float metres) =>
            (short)Mathf.Clamp(Mathf.RoundToInt(metres * HeightScale), short.MinValue + 1, short.MaxValue);

        public static bool Decode(string encoded, AirGrid grid)
        {
            if (string.IsNullOrEmpty(encoded) || grid == null) return false;

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(encoded);
            }
            catch (FormatException)
            {
                Debug.LogWarning("[AirCodec] not valid base64; flying navigation ignored.");
                return false;
            }

            try
            {
                using var stream = new MemoryStream(bytes);
                using var r = new BinaryReader(stream);

                // Layout 3 is layout 2 in an envelope, so only NVA1 reads differently.
                int magic = r.ReadInt32();
                if (magic == Magic)
                {
                    if (!SaveBlob.ReadHeader(r, bytes, FirstEnvelopedVersion, CurrentVersion,
                                             "[AirCodec]", out _))
                        return false;
                }
                else if (magic != MagicV2 && magic != MagicV1)
                {
                    Debug.LogWarning("[AirCodec] wrong magic; flying navigation left empty.");
                    return false;
                }

                bool v1 = magic == MagicV1;

                float cellSize = r.ReadSingle();
                if (cellSize <= 0f || cellSize > 10f) return false;

                int count = r.ReadInt32();
                if (count < 0 || count > AirGrid.MaxPoints) return false;

                var staging = new AirGrid(cellSize, Mathf.Max(count, 1024));
                var keys = new NavCell[count];
                var links = new List<StoredLink>(count * 2);

                for (int i = 0; i < count; i++)
                {
                    int x = r.ReadInt32();
                    int y = r.ReadInt32();
                    int z = r.ReadInt32();
                    float floor = y * cellSize + r.ReadInt16() / HeightScale;
                    float ceil = floor + r.ReadInt16() / HeightScale;
                    float cost = r.ReadByte() / CostScale;
                    var flags = (AirPointFlags)r.ReadByte() & ~(AirPointFlags.Passable | AirPointFlags.Doomed);

                    ReadLinks(r, v1, i, AirGrid.PosX, links);
                    ReadLinks(r, v1, i, AirGrid.PosZ, links);

                    keys[i] = new NavCell(x, y, z);
                    staging.Set(keys[i], floor, ceil, cost, flags);
                }

                // Links second: SetLink resolves the far node by altitude, so every node
                // has to exist before any link is written.
                foreach (var link in links)
                {
                    if (!staging.TryGetSlot(keys[link.Node], out int slot)) continue;
                    float floor = staging.GetFloor(slot);
                    staging.SetLink(slot, link.Dir, floor + link.Lo / HeightScale, floor + link.Hi / HeightScale);
                }

                CopyInto(staging, grid);
                return true;
            }
            catch (EndOfStreamException)
            {
                Debug.LogWarning("[AirCodec] data ended early; flying navigation left empty.");
                return false;
            }
        }

        private static void ReadLinks(BinaryReader r, bool v1, int node, int dir, List<StoredLink> into)
        {
            if (v1)
            {
                short lo = r.ReadInt16(), hi = r.ReadInt16();
                if (lo != NoLink && hi != NoLink)
                    into.Add(new StoredLink { Node = node, Dir = dir, Lo = lo, Hi = hi });
                return;
            }

            int n = r.ReadByte();
            for (int k = 0; k < n; k++)
                into.Add(new StoredLink { Node = node, Dir = dir, Lo = r.ReadInt16(), Hi = r.ReadInt16() });
        }

        /// <summary>Copy into the live grid instance (referenced by the system, the overlay
        /// and every flow field), nodes first, then links.</summary>
        private static void CopyInto(AirGrid from, AirGrid into)
        {
            into.ResetTo(from.CellSize);

            for (int slot = 0; slot < from.Count; slot++)
                into.Set(from.GetCell(slot), from.GetFloor(slot), from.GetCeil(slot),
                         from.GetCost(slot), from.GetFlags(slot));

            for (int slot = 0; slot < from.Count; slot++)
            {
                if (!into.TryGetSlot(from.GetCell(slot), out int to)) continue;

                for (int d = 0; d < 4; d += 2)
                for (int l = from.FirstLink(slot, d); l >= 0; l = from.NextLink(l))
                    if (from.TryGetLink(slot, d, l, out float lo, out float hi, out _))
                        into.SetLink(to, d, lo, hi);
            }
        }
    }
}
