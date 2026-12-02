using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRMP.Core;

namespace VRMP.Tests
{
    public class SaveBlobTests
    {
        private const int TestMagic = 0x54534554;   // "TEST"

        private static string Blob(int version, string payload)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            SaveBlob.Begin(w, TestMagic, version);
            w.Write(Encoding.ASCII.GetBytes(payload));
            return SaveBlob.Finish(w, ms);
        }

        private static bool Open(string blob, int min, int max, out int version, out string payload)
        {
            byte[] bytes = Convert.FromBase64String(blob);
            using var ms = new MemoryStream(bytes);
            using var r = new BinaryReader(ms);
            Assert.AreEqual(TestMagic, r.ReadInt32());

            payload = null;
            if (!SaveBlob.ReadHeader(r, bytes, min, max, "[Test]", out version)) return false;
            payload = Encoding.ASCII.GetString(r.ReadBytes(bytes.Length - SaveBlob.HeaderSize));
            return true;
        }

        [Test]
        public void Crc32_MatchesTheStandardCheckValue()
        {
            // The published check value of CRC-32/ISO-HDLC (zip, PNG) for "123456789". If
            // this changes, every blob written so far fails its checksum.
            byte[] check = Encoding.ASCII.GetBytes("123456789");
            Assert.AreEqual(0xCBF43926u, SaveBlob.Crc32(check, 0, check.Length));
        }

        [Test]
        public void RoundTrip_GivesBackVersionAndPayload()
        {
            Assert.IsTrue(Open(Blob(3, "hello"), 1, 3, out int version, out string payload));
            Assert.AreEqual(3, version);
            Assert.AreEqual("hello", payload);
        }

        [Test]
        public void EmptyPayload_IsValid()
        {
            Assert.IsTrue(Open(Blob(1, ""), 1, 1, out _, out string payload));
            Assert.AreEqual("", payload);
        }

        [Test]
        public void Header_IsLaidOutAsDocumented()
        {
            SaveBlobAsserts.AssertEnvelope(Convert.FromBase64String(Blob(7, "abc")), TestMagic, 7);
        }

        [Test]
        public void NewerVersion_IsRefused()
        {
            LogAssert.Expect(LogType.Warning, new Regex("newer build"));
            Assert.IsFalse(Open(Blob(4, "x"), 1, 3, out _, out _));
        }

        [Test]
        public void VersionBelowTheEnvelopedRange_IsRefused()
        {
            LogAssert.Expect(LogType.Error, new Regex("invalid format version"));
            Assert.IsFalse(Open(Blob(1, "x"), 2, 3, out _, out _));
        }

        [Test]
        public void FlippedPayloadByte_IsRefused()
        {
            LogAssert.Expect(LogType.Error, new Regex("checksum mismatch"));
            Assert.IsFalse(Open(SaveBlobAsserts.WithFlippedPayloadByte(Blob(1, "payload")), 1, 1, out _, out _));
        }

        [Test]
        public void CutShort_IsRefused()
        {
            LogAssert.Expect(LogType.Error, new Regex("truncated"));
            Assert.IsFalse(Open(SaveBlobAsserts.CutShort(Blob(1, "payload"), 3), 1, 1, out _, out _));
        }

        [Test]
        public void Padded_IsRefused()
        {
            byte[] bytes = Convert.FromBase64String(Blob(1, "payload"));
            Array.Resize(ref bytes, bytes.Length + 2);

            LogAssert.Expect(LogType.Error, new Regex("padded"));
            Assert.IsFalse(Open(Convert.ToBase64String(bytes), 1, 1, out _, out _));
        }

        [Test]
        public void ShorterThanTheHeader_IsRefused()
        {
            // Just the magic and half a version: nothing to read the rest of the header from.
            byte[] bytes = new byte[6];
            BitConverter.GetBytes(TestMagic).CopyTo(bytes, 0);

            LogAssert.Expect(LogType.Error, new Regex("truncated"));
            Assert.IsFalse(Open(Convert.ToBase64String(bytes), 1, 1, out _, out _));
        }
    }

    /// <summary>Envelope checks and corruptions shared by the codec tests.</summary>
    public static class SaveBlobAsserts
    {
        public static void AssertEnvelope(byte[] bytes, int magic, int version)
        {
            Assert.GreaterOrEqual(bytes.Length, SaveBlob.HeaderSize, "shorter than the header");
            Assert.AreEqual(magic, BitConverter.ToInt32(bytes, 0), "magic");
            Assert.AreEqual(version, BitConverter.ToInt32(bytes, 4), "version");

            int length = bytes.Length - SaveBlob.HeaderSize;
            Assert.AreEqual(length, BitConverter.ToInt32(bytes, 8), "payload length");
            Assert.AreEqual(SaveBlob.Crc32(bytes, SaveBlob.HeaderSize, length),
                            BitConverter.ToUInt32(bytes, 12), "payload checksum");
        }

        /// <summary>The same blob claiming another layout version (CRC still valid).</summary>
        public static string WithVersion(string blob, int version)
        {
            byte[] bytes = Convert.FromBase64String(blob);
            BitConverter.GetBytes(version).CopyTo(bytes, 4);
            return Convert.ToBase64String(bytes);
        }

        /// <summary>One bit flipped in the middle of the payload: a shape every structural
        /// check still accepts, which only the checksum can catch.</summary>
        public static string WithFlippedPayloadByte(string blob)
        {
            byte[] bytes = Convert.FromBase64String(blob);
            int at = SaveBlob.HeaderSize + (bytes.Length - SaveBlob.HeaderSize) / 2;
            bytes[at] ^= 0x10;
            return Convert.ToBase64String(bytes);
        }

        /// <summary>The blob with its last <paramref name="bytes"/> bytes missing — a
        /// write the app was killed in the middle of.</summary>
        public static string CutShort(string blob, int bytes)
        {
            byte[] all = Convert.FromBase64String(blob);
            var cut = new byte[all.Length - bytes];
            Array.Copy(all, cut, cut.Length);
            return Convert.ToBase64String(cut);
        }
    }
}
