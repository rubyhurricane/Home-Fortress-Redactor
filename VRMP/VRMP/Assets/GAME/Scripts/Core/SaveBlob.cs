// SaveBlob.cs
// The envelope every binary save blob (floor, ceiling, navigation, flying navigation) is
// written in. A header that says WHAT the bytes are, WHICH LAYOUT they use, HOW MANY of
// them there are and WHETHER THEY ARRIVED INTACT:
//
//   int32   magic     per codec: which decoder this blob belongs to
//   int32   version   layout version of the payload
//   int32   length    payload bytes after the header
//   uint32  crc32     IEEE CRC-32 of those payload bytes
//   ...     payload   the codec's own record
//
// WHY A VERSION SEPARATE FROM THE MAGIC. Before this, each codec's magic doubled as its
// version ("VFL1"), and every change that had to keep old files readable was smuggled into
// the old layout instead: a value stored NEGATED in a slot that used to mean something
// else, an optional trailing byte. That holds until two such tricks collide and an old
// record and a new one can no longer be told apart. With a version, a layout change is
// `CurrentVersion++` and a branch in Decode.
//
// WHY A NEWER VERSION IS REFUSED. A file written by a newer build and opened by an older
// one (an older APK sideloaded for testing is enough) would otherwise be read as the old
// layout: geometry that looks almost right. Refusing is loud and leaves the file alone.
//
// WHY A CHECKSUM. The codecs' structural checks (counts, index ranges, the floor's
// neighbour derivation) catch a shape that is wrong, but a flipped bit in a coordinate
// passes every one of them and loads as a spike in the floor. A short write — the app
// killed mid-save — is caught earlier still, by `length`.
//
// LEGACY BLOBS HAVE NO ENVELOPE. Their first four bytes are the codec's OLD magic, which
// is never reused, so a decoder tells the two apart from the magic alone and keeps its old
// reading path for them. Old rooms load unchanged; the next save upgrades them.

using System;
using System.IO;
using UnityEngine;

namespace VRMP.Core
{
    public static class SaveBlob
    {
        /// <summary>Bytes before the payload: magic, version, length, crc.</summary>
        public const int HeaderSize = 16;

        /// <summary>
        /// Start a blob. Must be the FIRST thing written to <paramref name="w"/>: it lays
        /// down the header with a placeholder length and CRC, which <see cref="Finish"/>
        /// fills in once the payload is known.
        /// </summary>
        public static void Begin(BinaryWriter w, int magic, int version)
        {
            w.Write(magic);
            w.Write(version);
            w.Write(0);    // length — patched by Finish
            w.Write(0u);   // crc    — patched by Finish
        }

        /// <summary>Patch length and CRC into the header; return the whole blob as base64.</summary>
        public static string Finish(BinaryWriter w, MemoryStream stream)
        {
            w.Flush();
            byte[] bytes = stream.ToArray();
            int length = bytes.Length - HeaderSize;

            PutInt(bytes, 8, length);
            PutInt(bytes, 12, unchecked((int)Crc32(bytes, HeaderSize, length)));
            return Convert.ToBase64String(bytes);
        }

        /// <summary>
        /// Read and check the rest of the header. Call with <paramref name="r"/> positioned
        /// just past the magic — the codec reads that itself, to choose between this and
        /// its legacy layout. Logs and returns false when the blob is cut short, damaged,
        /// or written by a newer build; on true the reader sits on the first payload byte
        /// and <paramref name="version"/> says which layout follows.
        /// </summary>
        public static bool ReadHeader(BinaryReader r, byte[] bytes, int minVersion, int maxVersion,
                                      string tag, out int version)
        {
            version = 0;

            if (bytes.Length < HeaderSize)
            {
                Debug.LogError($"{tag} save blob is truncated (header); skipping.");
                return false;
            }

            version = r.ReadInt32();
            int length = r.ReadInt32();
            uint crc = r.ReadUInt32();

            if (version > maxVersion)
            {
                Debug.LogWarning($"{tag} save blob was written by a newer build (format {version}, " +
                                 $"this build reads up to {maxVersion}); skipping rather than misreading it.");
                return false;
            }

            if (version < minVersion)
            {
                Debug.LogError($"{tag} save blob has an invalid format version {version}; skipping.");
                return false;
            }

            int actual = bytes.Length - HeaderSize;
            if (length != actual)
            {
                Debug.LogError($"{tag} save blob is truncated or padded (header says {length} " +
                               $"payload bytes, found {actual}); skipping.");
                return false;
            }

            if (Crc32(bytes, HeaderSize, length) != crc)
            {
                Debug.LogError($"{tag} save blob is damaged (checksum mismatch); skipping.");
                return false;
            }

            return true;
        }

        // ---- CRC-32 (IEEE 802.3, the zip/PNG one) ----
        // Hand-rolled because System.IO.Hashing is not available to Unity. Table-driven:
        // a floor blob is ~100 KB and this runs only on save and load.

        private static readonly uint[] Table = BuildTable();

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        public static uint Crc32(byte[] data, int offset, int count)
        {
            uint c = 0xFFFFFFFFu;
            for (int i = offset, end = offset + count; i < end; i++)
                c = Table[(c ^ data[i]) & 0xFF] ^ (c >> 8);
            return c ^ 0xFFFFFFFFu;
        }

        // Little-endian, matching BinaryWriter on every platform.
        private static void PutInt(byte[] b, int at, int v)
        {
            b[at]     = (byte)v;
            b[at + 1] = (byte)(v >> 8);
            b[at + 2] = (byte)(v >> 16);
            b[at + 3] = (byte)(v >> 24);
        }
    }
}
