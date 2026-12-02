using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRMP.Navigation;
using VRMP.Navigation.Save;

namespace VRMP.Tests
{
    public class NavCodecTests
    {
        private const int FrozenNavMagic = 0x3147564E;        // "NVG1" — legacy, no envelope
        private const int FrozenEnvelopeMagic = 0x5647564E;   // "NVGV" — enveloped (SaveBlob)
        private const int FrozenVersion = 2;

        private static NavGrid SampleGrid(float cell = 0.1f)
        {
            var g = new NavGrid(cell, 64);
            // A little ramp, a painted patch, a bridge above the ground (same x,z, higher Y
            // layer) and varied costs: everything the format has to carry.
            for (int x = 0; x < 8; x++)
                for (int z = 0; z < 6; z++)
                    g.Set(new NavCell(x, 0, z), 0.012f * x + 0.003f * z, 1f,
                          NavPointFlags.Auto | NavPointFlags.Passable);

            g.Set(new NavCell(3, 0, 2), 0.04f, 3f, NavPointFlags.Painted | NavPointFlags.Passable);
            g.Set(new NavCell(4, 0, 2), 0.05f, 0.5f, NavPointFlags.Painted);
            g.Set(new NavCell(3, 20, 2), 2.03f, 1f, NavPointFlags.Auto);   // bridge, 2 m up
            return g;
        }

        [Test]
        public void RoundTrip_PreservesCellsWithinQuantisation()
        {
            var src = SampleGrid();
            string blob = NavCodec.Encode(src);
            Assert.IsNotEmpty(blob);

            var dst = new NavGrid(0.5f, 8);   // different cell size: must be adopted from the file
            Assert.IsTrue(NavCodec.Decode(blob, dst));

            Assert.AreEqual(src.CellSize, dst.CellSize, 1e-6);
            Assert.AreEqual(src.Count, dst.Count);

            for (int s = 0; s < src.Count; s++)
            {
                var cell = src.GetCell(s);
                Assert.IsTrue(dst.TryGet(cell, out float y, out float cost, out var flags), $"missing {cell}");

                Assert.AreEqual(src.GetY(s), y, 0.006f, $"height of {cell} (1 cm quantisation)");
                Assert.AreEqual(src.GetCost(s), cost, 0.026f, $"cost of {cell} (0.05 quantisation)");
                Assert.AreEqual(src.GetFlags(s) & ~NavPointFlags.Passable, flags & ~NavPointFlags.Passable, $"flags of {cell}");
            }
        }

        [Test]
        public void RoundTrip_DoesNotStorePassability()
        {
            // Passable is DERIVED after load; a stale stored copy would outlive the geometry.
            var dst = new NavGrid(0.1f, 8);
            Assert.IsTrue(NavCodec.Decode(NavCodec.Encode(SampleGrid()), dst));

            for (int s = 0; s < dst.Count; s++)
                Assert.AreEqual(NavPointFlags.None, dst.GetFlags(s) & NavPointFlags.Passable,
                    $"cell {dst.GetCell(s)} came back already Passable");
        }

        [Test]
        public void RoundTrip_IsCanonical()
        {
            string first = NavCodec.Encode(SampleGrid());
            var loaded = new NavGrid(0.1f, 8);
            Assert.IsTrue(NavCodec.Decode(first, loaded));
            Assert.AreEqual(first, NavCodec.Encode(loaded));
        }

        [Test]
        public void RoundTrip_KeepsABridgeAndTheGroundBeneathItApart()
        {
            var dst = new NavGrid(0.1f, 8);
            NavCodec.Decode(NavCodec.Encode(SampleGrid()), dst);

            Assert.IsTrue(dst.Contains(new NavCell(3, 0, 2)));
            Assert.IsTrue(dst.Contains(new NavCell(3, 20, 2)));
        }

        [Test]
        public void Encode_WritesTheEnvelopeHeader()
        {
            var bytes = Convert.FromBase64String(NavCodec.Encode(SampleGrid()));
            SaveBlobAsserts.AssertEnvelope(bytes, FrozenEnvelopeMagic, FrozenVersion);
        }

        [Test]
        public void Decode_LegacyNVG1_StillLoads()
        {
            // The pre-envelope record: magic, then the same body the envelope now carries.
            string legacy = Header(FrozenNavMagic, 0.1f, 2, w =>
            {
                for (int i = 0; i < 2; i++)
                {
                    w.Write(i); w.Write(0); w.Write(0);
                    w.Write((short)5); w.Write((byte)20); w.Write((byte)NavPointFlags.Auto);
                }
            });

            var grid = new NavGrid(0.5f, 8);
            Assert.IsTrue(NavCodec.Decode(legacy, grid));
            Assert.AreEqual(2, grid.Count);
            Assert.AreEqual(0.1f, grid.CellSize, 1e-6);
        }

        [Test]
        public void Encode_NullOrEmptyGrid_GivesEmptyString()
        {
            Assert.AreEqual(string.Empty, NavCodec.Encode(null));
            Assert.AreEqual(string.Empty, NavCodec.Encode(new NavGrid(0.1f)));
        }

        [Test]
        public void Height_IsClampedNotWrapped_WhenOutOfRange()
        {
            var g = new NavGrid(0.1f, 8);
            g.Set(new NavCell(0, 0, 0), 900f, 1f, NavPointFlags.Auto);   // +900 m: beyond a short at 1 cm
            var dst = new NavGrid(0.1f, 8);
            Assert.IsTrue(NavCodec.Decode(NavCodec.Encode(g), dst));

            dst.TryGet(new NavCell(0, 0, 0), out float y, out _, out _);
            Assert.Greater(y, 0f, "an overflowing height must saturate, never wrap negative");
        }

        // --- Hostile input ---------------------------------------------------------------

        private static void AssertRefused(string blob, LogType log, string pattern)
        {
            var grid = SampleGrid();
            int count = grid.Count;
            int version = grid.Version;
            float cell = grid.CellSize;

            LogAssert.Expect(log, new Regex(pattern));
            Assert.IsFalse(NavCodec.Decode(blob, grid));

            Assert.AreEqual(count, grid.Count, "a refused file must leave the grid as it was");
            Assert.AreEqual(version, grid.Version);
            Assert.AreEqual(cell, grid.CellSize, 1e-6);
        }

        private static string Header(int magic, float cell, int count, Action<BinaryWriter> body = null)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(magic); w.Write(cell); w.Write(count);
            body?.Invoke(w);
            w.Flush();
            return Convert.ToBase64String(ms.ToArray());
        }

        [Test] public void Decode_NotBase64_IsRefused() =>
            AssertRefused("%%% nope", LogType.Warning, "not valid base64");

        [Test] public void Decode_WrongMagic_IsRefused() =>
            AssertRefused(Header(0x0BADF00D, 0.1f, 0), LogType.Warning, "wrong magic");

        [Test] public void Decode_ZeroCellSize_IsRefused() =>
            AssertRefused(Header(FrozenNavMagic, 0f, 0), LogType.Warning, "implausible cell size");

        [Test] public void Decode_HugeCellSize_IsRefused() =>
            AssertRefused(Header(FrozenNavMagic, 50f, 0), LogType.Warning, "implausible cell size");

        [Test] public void Decode_NegativeCount_IsRefused() =>
            AssertRefused(Header(FrozenNavMagic, 0.1f, -1), LogType.Warning, "out of range");

        [Test] public void Decode_CountBeyondMaximum_IsRefused() =>
            AssertRefused(Header(FrozenNavMagic, 0.1f, NavGrid.MaxPoints + 1), LogType.Warning, "out of range");

        [Test]
        public void Decode_RunsOutMidRecord_IsRefused()
        {
            // Claims 5 points, supplies 2: the room must not be left half-replaced.
            string blob = Header(FrozenNavMagic, 0.1f, 5, w =>
            {
                for (int i = 0; i < 2; i++)
                {
                    w.Write(i); w.Write(0); w.Write(0);
                    w.Write((short)0); w.Write((byte)20); w.Write((byte)0);
                }
            });
            AssertRefused(blob, LogType.Warning, "ended early");
        }

        [Test] public void Decode_FromANewerBuild_IsRefused() =>
            AssertRefused(SaveBlobAsserts.WithVersion(NavCodec.Encode(SampleGrid()), FrozenVersion + 1),
                          LogType.Warning, "newer build");

        [Test] public void Decode_FlippedPayloadByte_IsRefused() =>
            AssertRefused(SaveBlobAsserts.WithFlippedPayloadByte(NavCodec.Encode(SampleGrid())),
                          LogType.Error, "checksum mismatch");

        [Test] public void Decode_EnvelopeCutShort_IsRefused() =>
            AssertRefused(SaveBlobAsserts.CutShort(NavCodec.Encode(SampleGrid()), 7),
                          LogType.Error, "truncated");

        [Test]
        public void Decode_EmptyOrNull_ReturnsFalseQuietly()
        {
            Assert.IsFalse(NavCodec.Decode(string.Empty, new NavGrid(0.1f)));
            Assert.IsFalse(NavCodec.Decode(null, new NavGrid(0.1f)));
            Assert.IsFalse(NavCodec.Decode("AAAA", null));
        }
    }

    public class AirCodecTests
    {
        private static AirGrid SampleGrid()
        {
            var g = new AirGrid(0.5f, 64);
            // A 4x3 sheet of air with a 1.6 m gap, linked along +X and +Z.
            for (int x = 0; x < 4; x++)
                for (int z = 0; z < 3; z++)
                    g.Set(g.KeyFor(x, z, 0.2f), 0.2f, 1.8f, 1f, AirPointFlags.Auto);

            g.Set(g.KeyFor(1, 1, 0.2f), 0.2f, 1.8f, 3f, AirPointFlags.Painted | AirPointFlags.OpenSky);

            for (int x = 0; x < 4; x++)
                for (int z = 0; z < 3; z++)
                {
                    g.TryGetSlot(g.KeyFor(x, z, 0.2f), out int slot);
                    if (x < 3) g.SetLink(slot, AirGrid.PosX, 0.2f, 1.8f);
                    if (z < 2) g.SetLink(slot, AirGrid.PosZ, 0.2f, 1.8f);
                }
            return g;
        }

        private static int Links(AirGrid g)
        {
            int n = 0;
            for (int s = 0; s < g.Count; s++)
                for (int dir = 0; dir < 4; dir++)
                    for (int l = g.FirstLink(s, dir); l >= 0; l = g.NextLink(l)) n++;
            return n;
        }

        [Test]
        public void RoundTrip_PreservesNodesAndLinks()
        {
            var src = SampleGrid();
            string blob = AirCodec.Encode(src);
            Assert.IsNotEmpty(blob);

            var dst = new AirGrid(1f, 8);
            Assert.IsTrue(AirCodec.Decode(blob, dst));

            Assert.AreEqual(src.CellSize, dst.CellSize, 1e-6);
            Assert.AreEqual(src.Count, dst.Count);
            Assert.AreEqual(Links(src), Links(dst), "links are symmetric: both ends must survive");

            for (int s = 0; s < src.Count; s++)
            {
                var cell = src.GetCell(s);
                Assert.IsTrue(dst.TryGetSlot(cell, out int d), $"missing {cell}");
                Assert.AreEqual(src.GetFloor(s), dst.GetFloor(d), 0.006f, $"floor {cell}");
                Assert.AreEqual(src.GetCeil(s), dst.GetCeil(d), 0.011f, $"ceiling {cell}");
                Assert.AreEqual(src.GetCost(s), dst.GetCost(d), 0.026f, $"cost {cell}");
                Assert.AreEqual(src.GetFlags(s) & ~AirPointFlags.Passable,
                                dst.GetFlags(d) & ~AirPointFlags.Passable, $"flags {cell}");
            }
        }

        [Test]
        public void RoundTrip_IsCanonical()
        {
            string first = AirCodec.Encode(SampleGrid());
            var loaded = new AirGrid(0.5f, 8);
            Assert.IsTrue(AirCodec.Decode(first, loaded));
            Assert.AreEqual(first, AirCodec.Encode(loaded));
        }

        [Test]
        public void Decode_Garbage_LeavesTheGridUntouched()
        {
            var grid = SampleGrid();
            int count = grid.Count;
            int links = Links(grid);

            LogAssert.ignoreFailingMessages = true;   // the exact wording is the codec's business
            try
            {
                Assert.IsFalse(AirCodec.Decode("!!! not base64 !!!", grid));
                Assert.IsFalse(AirCodec.Decode(Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }), grid));
                Assert.IsFalse(AirCodec.Decode(Convert.ToBase64String(new byte[] { 1, 2 }), grid));
            }
            finally { LogAssert.ignoreFailingMessages = false; }

            Assert.AreEqual(count, grid.Count);
            Assert.AreEqual(links, Links(grid));
        }

        private const int FrozenAirEnvelopeMagic = 0x5641564E;   // "NVAV" — enveloped
        private const int FrozenAirV2Magic = 0x3241564E;         // "NVA2" — legacy
        private const int FrozenAirVersion = 3;

        [Test]
        public void Encode_WritesTheEnvelopeHeader()
        {
            var bytes = Convert.FromBase64String(AirCodec.Encode(SampleGrid()));
            SaveBlobAsserts.AssertEnvelope(bytes, FrozenAirEnvelopeMagic, FrozenAirVersion);
        }

        [Test]
        public void Decode_LegacyNVA2_StillLoads()
        {
            // One node, no links, in the pre-envelope NVA2 layout.
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(FrozenAirV2Magic); w.Write(0.5f); w.Write(1);
            w.Write(0); w.Write(0); w.Write(0);
            w.Write((short)20); w.Write((short)160);
            w.Write((byte)20); w.Write((byte)AirPointFlags.Auto);
            w.Write((byte)0); w.Write((byte)0);
            w.Flush();

            var grid = new AirGrid(1f, 8);
            Assert.IsTrue(AirCodec.Decode(Convert.ToBase64String(ms.ToArray()), grid));
            Assert.AreEqual(1, grid.Count);
            Assert.AreEqual(0.5f, grid.CellSize, 1e-6);
        }

        private static void AssertRefused(string blob, LogType log, string pattern)
        {
            var grid = SampleGrid();
            int count = grid.Count;
            int links = Links(grid);

            LogAssert.Expect(log, new Regex(pattern));
            Assert.IsFalse(AirCodec.Decode(blob, grid));

            Assert.AreEqual(count, grid.Count, "a refused file must leave the grid as it was");
            Assert.AreEqual(links, Links(grid));
        }

        [Test] public void Decode_FromANewerBuild_IsRefused() =>
            AssertRefused(SaveBlobAsserts.WithVersion(AirCodec.Encode(SampleGrid()), FrozenAirVersion + 1),
                          LogType.Warning, "newer build");

        [Test] public void Decode_FlippedPayloadByte_IsRefused() =>
            AssertRefused(SaveBlobAsserts.WithFlippedPayloadByte(AirCodec.Encode(SampleGrid())),
                          LogType.Error, "checksum mismatch");

        [Test] public void Decode_EnvelopeCutShort_IsRefused() =>
            AssertRefused(SaveBlobAsserts.CutShort(AirCodec.Encode(SampleGrid()), 5),
                          LogType.Error, "truncated");

        [Test]
        public void Encode_NullOrEmptyGrid_GivesEmptyString()
        {
            Assert.AreEqual(string.Empty, AirCodec.Encode(null));
            Assert.AreEqual(string.Empty, AirCodec.Encode(new AirGrid(0.5f)));
        }
    }
}
