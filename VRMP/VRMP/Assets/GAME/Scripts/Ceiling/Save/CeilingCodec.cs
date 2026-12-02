// CeilingCodec.cs
// Encodes one CeilingSurface as a base64 string, for storage inside the room file.
//
// A ceiling is TINY compared to a floor — a dozen anchors of six numbers each, against a
// floor's thousands of vertices — so the size argument that drove FloorCodec to binary
// does not apply here. This is binary anyway, for the reason that outlived that argument:
// base64's alphabet is already JSON-safe, so the blob passes through JsonUtility untouched,
// with no escaping to get wrong and no List<T> wrapper class needed to work around
// JsonUtility's refusal to serialize a bare list. Matching the floor also means one
// convention in the room file rather than two.
//
// WHAT IS STORED IS THE BINDING, NOT THE GEOMETRY. Positions are deliberately NOT saved
// as the source of truth: they are re-derived from the walls on load, which is what makes
// a loaded ceiling still follow its walls. `lastWorld` rides along only as the fallback
// for a vertex whose wall is gone.
//
// THE ORDER OF THE RING IS THE DATA. A ceiling is a polygon, so the anchors are written in
// contour order and must be read back in it — sorting or de-duplicating them would rebuild
// a different room.
//
// VERSIONED, IN AN ENVELOPE (Core/SaveBlob): magic "VCLV", a layout version, the payload
// length and a CRC-32. An unknown, newer, short or damaged blob returns false and leaves
// the surface empty rather than reading garbage as geometry. Legacy "VCL1" blobs (no
// envelope, same record after the magic) are still read, as layout version 1.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using VRMP.Core;

namespace VRMP.Ceiling.Save
{
    public static class CeilingCodec
    {
        private const int Magic = 0x564C4356;         // "VCLV" little-endian: enveloped
        private const int LegacyMagic = 0x314C4356;   // "VCL1": no envelope, layout 1

        // Layout versions. 1 = VCL1 (pre-envelope). 2 = the same record, enveloped.
        // Bump when the LAYOUT changes — not when a field's meaning changes in a way old
        // files still express correctly — and add a branch in Decode.
        private const int CurrentVersion = 2;
        private const int FirstEnvelopedVersion = 2;

        /// <summary>Serialize one panel to base64.</summary>
        public static string Encode(CeilingSurface surface)
        {
            if (surface == null) return string.Empty;

            var anchors = surface.Anchors;
            if (anchors == null || anchors.Count == 0) return string.Empty;

            using var ms = new MemoryStream(256);
            using var w = new BinaryWriter(ms);

            SaveBlob.Begin(w, Magic, CurrentVersion);
            w.Write(surface.SurfaceUid);
            w.Write(anchors.Count);

            for (int i = 0; i < anchors.Count; i++)
            {
                var a = anchors[i];
                w.Write(a.wallUid);
                w.Write(a.corner);
                w.Write(a.offset.x); w.Write(a.offset.y); w.Write(a.offset.z);
                w.Write(a.lastWorld.x); w.Write(a.lastWorld.y); w.Write(a.lastWorld.z);
            }

            return SaveBlob.Finish(w, ms);
        }

        /// <summary>
        /// Restore one panel. Returns false and leaves the surface untouched when the blob
        /// is unreadable, so a corrupt entry costs one ceiling rather than the load.
        /// </summary>
        public static bool Decode(string blob, CeilingSurface into)
        {
            if (into == null || string.IsNullOrEmpty(blob)) return false;

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(blob);
            }
            catch (FormatException e)
            {
                Debug.LogWarning($"[Ceiling] save blob is not valid base64 ({e.Message}).");
                return false;
            }

            try
            {
                using var ms = new MemoryStream(bytes);
                using var r = new BinaryReader(ms);

                int magic = r.ReadInt32();
                if (magic == Magic)
                {
                    if (!SaveBlob.ReadHeader(r, bytes, FirstEnvelopedVersion, CurrentVersion,
                                             "[Ceiling]", out _))
                        return false;
                }
                else if (magic != LegacyMagic)
                {
                    Debug.LogWarning("[Ceiling] save blob has an unknown format tag — skipped.");
                    return false;
                }

                int uid = r.ReadInt32();
                int count = r.ReadInt32();

                if (count < 0 || count > 4096)
                {
                    Debug.LogWarning($"[Ceiling] save blob claims {count} vertices — skipped.");
                    return false;
                }

                var anchors = new List<CeilingAnchor>(count);
                for (int i = 0; i < count; i++)
                {
                    var a = new CeilingAnchor
                    {
                        wallUid = r.ReadInt32(),
                        corner = r.ReadInt32(),
                    };
                    a.offset = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    a.lastWorld = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    anchors.Add(a);
                }

                into.SurfaceUid = uid;
                into.SetContour(anchors);
                return true;
            }
            catch (EndOfStreamException)
            {
                Debug.LogWarning("[Ceiling] save blob is truncated — skipped.");
                return false;
            }
        }
    }
}
