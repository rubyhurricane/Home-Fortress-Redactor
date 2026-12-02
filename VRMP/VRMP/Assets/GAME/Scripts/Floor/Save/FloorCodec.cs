// FloorCodec.cs
// Encodes one FloorLevel's triangulation as a base64 string, for storage inside a
// BlockParam value.
//
// WHY NOT NESTED JsonUtility, WHICH IS WHAT WallDataTag DOES
// A wall carries a handful of OpeningRects; a floor carries thousands of vertices.
// Measured on a mesh of realistic size — 1,504 vertices, 3,002 triangles — this
// encoder produces 127 KB of base64. The nested-JSON route is ~144 KB BEFORE it is
// escaped as a string inside the room file, where every quote becomes \" and the
// real cost lands near 200 KB. So binary is roughly a third smaller, and rather
// more than that once escaping is counted.
//
// Size is the lesser reason, though. The decisive one is that base64's alphabet is
// already JSON-safe, so the blob passes through JsonUtility untouched — no escaping
// to get wrong, and no List<T> wrapper class needed to work around JsonUtility's
// refusal to serialize a bare list.
//
// NEIGHBOURS ARE NOT STORED. They are fully derivable from the triangle list, and
// deriving them validates the file as a side effect: an edge claimed by three
// triangles means a corrupt save, which is caught and reported rather than loaded
// into a mesh that then behaves inexplicably. That also saves ~34 KB.
//
// VERSIONED, IN AN ENVELOPE (Core/SaveBlob): magic "VFLV", then a layout version, the
// payload length and a CRC-32. A blob from a newer build, a short write or a flipped
// bit is refused and the level left at its default, rather than read as geometry.
//
// LEGACY "VFL1" records have no envelope and are still read — the record that follows
// the magic is the same one, byte for byte. They count as layout version 1.

using System;
using System.IO;
using UnityEngine;
using VRMP.Core;
using VRMP.Floor.Geometry;

namespace VRMP.Floor.Save
{
    public static class FloorCodec
    {
        private const int Magic = 0x564C4656;         // "VFLV" little-endian: enveloped
        private const int LegacyMagic = 0x314C4656;   // "VFL1": no envelope, layout 1

        // Layout versions. 1 = VFL1 (pre-envelope). 2 = the same record, enveloped.
        // Bump this when the LAYOUT changes — not when a field's meaning changes in a
        // way old files still express correctly — and add a branch in Decode.
        private const int CurrentVersion = 2;
        private const int FirstEnvelopedVersion = 2;

        // Grid spacing of every floor saved before the cell was stored in the record.
        private const float LegacyGridCell = 1f;

        // Bits of the trailing level-flags byte.
        private const byte LevelFlagBase = 1;

        /// <summary>Serialize a level's triangulation to base64.</summary>
        public static string Encode(FloorLevel level)
        {
            if (level?.Data == null) return string.Empty;

            var data = level.Data;

            using var ms = new MemoryStream(1024);
            using var w = new BinaryWriter(ms);

            SaveBlob.Begin(w, Magic, CurrentVersion);
            w.Write(level.LevelIndex);
            w.Write(level.BaseHeight);
            // THE GRID CELL, stored NEGATED in what used to be the skirt-depth slot.
            //
            // Reusing the slot keeps the record layout — and the magic — unchanged,
            // so every existing save still reads. The sign is what tells the two
            // apart: old records hold 0 or 0.4 (the skirt was never negative), a new
            // record holds -cell.
            //
            // The cell has to travel with the geometry because growth snaps new
            // cells to a lattice of that spacing. A room saved on a 1 m grid and
            // grown at 0.5 m would put new corners on the MIDPOINTS of old edges —
            // T-junctions the neighbour links cannot describe, i.e. cracks.
            //
            // Now that the envelope carries a version, the next layout change should
            // give the cell a field of its own and retire this sign trick.
            w.Write(-Mathf.Max(level.GridCell, 0f));

            int vCount = data.VertexCount;
            int tCap = data.TriangleCapacity;

            w.Write(vCount);

            for (int v = 0; v < vCount; v++)
            {
                w.Write(data.VX(v));
                w.Write(data.VY(v));
                w.Write(data.VZ(v));
                w.Write((byte)data.VFlags(v));
            }

            // Only PRESENT triangles are written: free-list slots carry no geometry,
            // and writing them would preserve fragmentation across a save/load cycle
            // for no benefit. Ids are therefore renumbered on load — which is safe
            // because nothing outside the mesh survives a load anyway (RoomSaveManager
            // clears the undo stack).
            int present = 0;
            for (int t = 0; t < tCap; t++) if (data.IsPresent(t)) present++;

            w.Write(present);

            for (int t = 0; t < tCap; t++)
            {
                if (!data.IsPresent(t)) continue;

                w.Write(data.TV(t, 0));
                w.Write(data.TV(t, 1));
                w.Write(data.TV(t, 2));

                // Hole flag only — Deleted is implied by not being written at all.
                w.Write((byte)(data.IsHole(t) ? 1 : 0));

                byte cons = 0;
                for (int e = 0; e < 3; e++)
                    if (data.IsConstrained(t, e)) cons |= (byte)(1 << e);
                w.Write(cons);

                w.Write(data.TLineId(t, 0));
                w.Write(data.TLineId(t, 1));
                w.Write(data.TLineId(t, 2));
            }

            // TRAILING LEVEL FLAGS, bit 0 = base floor. Appended after the triangles so
            // the layout and the magic stay the same: an older record simply ends
            // here, and Decode treats a missing byte as "no flags". FloorSystem then
            // picks the base itself (EnsureBase).
            w.Write((byte)(level.IsBase ? LevelFlagBase : 0));

            return SaveBlob.Finish(w, ms);
        }

        /// <summary>
        /// Restore a level from base64. Returns false and leaves the level untouched
        /// on any problem — a bad string must not half-apply.
        /// </summary>
        public static bool Decode(string encoded, FloorLevel level)
        {
            if (string.IsNullOrEmpty(encoded) || level == null) return false;

            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); }
            catch (FormatException)
            {
                Debug.LogError("[Floor] saved level is not valid base64; skipping.");
                return false;
            }

            // Build into a fresh FloorMeshData and only swap it in on success, so a
            // truncated file cannot leave a half-populated level behind.
            var data = new FloorMeshData();

            try
            {
                using var ms = new MemoryStream(bytes);
                using var r = new BinaryReader(ms);

                // Enveloped or legacy, the record that follows is the same one (layout
                // 2 is layout 1 in an envelope), so both fall through to one reader.
                int magic = r.ReadInt32();
                if (magic == Magic)
                {
                    if (!SaveBlob.ReadHeader(r, bytes, FirstEnvelopedVersion, CurrentVersion,
                                             "[Floor]", out _))
                        return false;
                }
                else if (magic != LegacyMagic)
                {
                    Debug.LogWarning($"[Floor] unknown save format 0x{magic:X8}; " +
                                     "leaving this level at its default.");
                    return false;
                }

                int levelIndex = r.ReadInt32();
                float baseHeight = r.ReadSingle();
                // Negative: the grid cell this level was built on (see Encode).
                // Zero or positive: a LEGACY record, where this slot was the skirt
                // depth — every floor saved before the cell was stored was seeded on
                // the old 1 m grid, so that is the lattice it must keep growing on.
                float cellSlot = r.ReadSingle();
                float gridCell = cellSlot < 0f ? -cellSlot : LegacyGridCell;

                int vCount = r.ReadInt32();
                if (vCount < 0 || vCount > FloorMeshData.MaxVertices)
                {
                    Debug.LogError($"[Floor] implausible vertex count {vCount}; refusing.");
                    return false;
                }

                for (int v = 0; v < vCount; v++)
                {
                    float x = r.ReadSingle();
                    float y = r.ReadSingle();
                    float z = r.ReadSingle();
                    var flags = (FloorVertexFlags)r.ReadByte();
                    data.AddVertex(x, y, z, flags);
                }

                int tCount = r.ReadInt32();
                if (tCount < 0)
                {
                    Debug.LogError("[Floor] negative triangle count; refusing.");
                    return false;
                }

                for (int i = 0; i < tCount; i++)
                {
                    int v0 = r.ReadInt32();
                    int v1 = r.ReadInt32();
                    int v2 = r.ReadInt32();

                    if (v0 < 0 || v0 >= vCount || v1 < 0 || v1 >= vCount || v2 < 0 || v2 >= vCount)
                    {
                        Debug.LogError("[Floor] triangle references a vertex out of range; refusing.");
                        return false;
                    }

                    byte hole = r.ReadByte();
                    byte cons = r.ReadByte();

                    int l0 = r.ReadInt32();
                    int l1 = r.ReadInt32();
                    int l2 = r.ReadInt32();

                    int t = data.AddTriangle(v0, v1, v2);

                    if (hole != 0) data.SetHole(t, true);

                    for (int e = 0; e < 3; e++)
                    {
                        if ((cons & (1 << e)) == 0) continue;

                        // The line id is still READ AND RESTORED even though the
                        // knife and line editor are gone. It costs nothing, it keeps
                        // the format identical so existing saves load unchanged, and
                        // the remaining constrained edges (the domain boundary and
                        // hole rims) still carry ids that the mesh builder groups by
                        // when it decides where to break smoothing.
                        //
                        // There is no longer an id counter to advance: nothing
                        // allocates new line ids now that cuts cannot be made.
                        int lineId = e == 0 ? l0 : e == 1 ? l1 : l2;
                        data.SetConstrained(t, e, true, lineId);
                    }
                }

                // Derive the neighbour links. This doubles as a structural check: a
                // false return means an edge was claimed by three triangles, i.e. the
                // file is corrupt.
                if (!data.RebuildNeighbours())
                {
                    Debug.LogError("[Floor] saved level is non-manifold (an edge is shared " +
                                   "by more than two triangles); refusing to load it.");
                    return false;
                }

                // Optional trailing flags (see Encode). Absent in older records.
                byte levelFlags = ms.Position < ms.Length ? r.ReadByte() : (byte)0;

                level.LevelIndex = levelIndex;
                level.BaseHeight = baseHeight;
                level.GridCell = gridCell;
                level.IsBase = (levelFlags & LevelFlagBase) != 0;

                level.SetData(data);

                // Real data now: FloorSystem must not replace this with a starting
                // slab, whatever order Start and the load happen to run in.
                level.MarkLoaded();
                return true;
            }
            catch (EndOfStreamException)
            {
                Debug.LogError("[Floor] saved level is truncated; skipping.");
                return false;
            }
        }
    }
}
