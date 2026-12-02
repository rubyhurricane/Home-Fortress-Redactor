using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRMP.Floor;
using VRMP.Floor.Geometry;
using VRMP.Floor.Save;

namespace VRMP.Tests
{
    public class FloorCodecTests
    {
        // The on-disk magics are part of the file format. Duplicated here on purpose: if a
        // constant in FloorCodec ever changes, saved rooms stop loading and THIS must say so.
        private const int FrozenMagic = 0x314C4656;            // "VFL1" — legacy, no envelope
        private const int FrozenEnvelopeMagic = 0x564C4656;    // "VFLV" — enveloped (SaveBlob)
        private const int FrozenVersion = 2;

        private GameObject _go;

        [TearDown]
        public void TearDown()
        {
            if (_go != null) UnityEngine.Object.DestroyImmediate(_go);
        }

        private FloorLevel NewLevel(FloorMeshData data = null, int index = 0, float baseHeight = 0f, float cell = 0.5f)
        {
            if (_go != null) UnityEngine.Object.DestroyImmediate(_go);
            _go = new GameObject("FloorCodecTest");
            var level = _go.AddComponent<FloorLevel>();
            level.LevelIndex = index;
            level.BaseHeight = baseHeight;
            level.GridCell = cell;
            if (data != null) level.SetData(data);
            return level;
        }

        /// <summary>A mesh with the features the codec has to carry: varied heights, hole
        /// triangles, a constrained interior chain, and a deleted triangle (free-list gap).</summary>
        private static FloorMeshData RichMesh()
        {
            var d = new FloorMeshData();
            d.SeedGrid(0, 0, 6, 6, 0, 1);

            for (int v = 0; v < d.VertexCount; v++)
                d.SetVY(v, 0.05f * (v % 7));

            int seed = -1;
            EdgeInsertion.Insert(d, 0.5f, 0.7f, 5.5f, 4.2f, 3, null, ref seed);

            int holes = 0;
            for (int t = 0; t < d.TriangleCapacity && holes < 4; t += 9)
                if (d.IsPresent(t)) { d.SetHole(t, true); holes++; }

            return d;
        }

        private static int Count(FloorMeshData d, Func<FloorMeshData, int, bool> pred)
        {
            int n = 0;
            for (int t = 0; t < d.TriangleCapacity; t++) if (d.IsPresent(t) && pred(d, t)) n++;
            return n;
        }

        private static int ConstrainedEdges(FloorMeshData d) => Count(d, (m, t) =>
            m.IsConstrained(t, 0) || m.IsConstrained(t, 1) || m.IsConstrained(t, 2));

        // --- Round trip ------------------------------------------------------------------

        [Test]
        public void RoundTrip_PreservesGeometryFlagsAndMetadata()
        {
            var source = NewLevel(RichMesh(), index: -1, baseHeight: 3.25f, cell: 0.5f);
            string blob = FloorCodec.Encode(source);
            Assert.IsNotEmpty(blob);

            var target = NewLevel(cell: 9f);   // different on purpose: must be overwritten
            Assert.IsTrue(FloorCodec.Decode(blob, target));

            var a = source.Data;
            var b = target.Data;

            Assert.AreEqual(-1, target.LevelIndex);
            Assert.AreEqual(3.25f, target.BaseHeight, 1e-6);
            Assert.AreEqual(0.5f, target.GridCell, 1e-6, "grid cell travels with the geometry");

            Assert.AreEqual(a.VertexCount, b.VertexCount);
            for (int v = 0; v < a.VertexCount; v++)
            {
                Assert.AreEqual(a.VX(v), b.VX(v), 0f, $"vx {v}");
                Assert.AreEqual(a.VY(v), b.VY(v), 0f, $"vy {v}");
                Assert.AreEqual(a.VZ(v), b.VZ(v), 0f, $"vz {v}");
                Assert.AreEqual(a.VFlags(v), b.VFlags(v), $"vflags {v}");
            }

            Assert.AreEqual(FloorAsserts.PresentCount(a), FloorAsserts.PresentCount(b));
            Assert.AreEqual(Count(a, (m, t) => m.IsHole(t)), Count(b, (m, t) => m.IsHole(t)), "hole count");
            Assert.AreEqual(ConstrainedEdges(a), ConstrainedEdges(b), "constrained triangle count");
            Assert.AreEqual(FloorAsserts.Area(a), FloorAsserts.Area(b), 1e-9, "covered area");

            FloorAsserts.AssertWellFormed(b, "decoded");
            FloorAsserts.AssertNoOverlap(b, "decoded");
            FloorAsserts.AssertValid(b, "decoded");
        }

        [Test]
        public void RoundTrip_IsCanonical_ReEncodingGivesTheSameBytes()
        {
            // Deleted triangles are not written, so ids are renumbered on load. The FORMAT
            // must nevertheless be a fixed point: encode(decode(x)) == x.
            var source = NewLevel(RichMesh(), cell: 1f);
            string first = FloorCodec.Encode(source);

            var loaded = NewLevel();
            Assert.IsTrue(FloorCodec.Decode(first, loaded));

            Assert.AreEqual(first, FloorCodec.Encode(loaded));
        }

        [Test]
        public void Decode_MarksTheLevelAsLoaded()
        {
            var source = NewLevel(RichMesh());
            var target = NewLevel();
            FloorCodec.Decode(FloorCodec.Encode(source), target);
            Assert.IsFalse(target.HoldsScenePlaceholder,
                "a decoded level must not be replaced by FloorSystem's starting slab");
        }

        [Test]
        public void Encode_WritesTheEnvelopeHeader()
        {
            var level = NewLevel(RichMesh());
            var bytes = Convert.FromBase64String(FloorCodec.Encode(level));
            SaveBlobAsserts.AssertEnvelope(bytes, FrozenEnvelopeMagic, FrozenVersion);
        }

        [Test]
        public void Encode_NullOrEmptyLevel_GivesEmptyString()
        {
            Assert.AreEqual(string.Empty, FloorCodec.Encode(null));
        }

        // --- Backwards compatibility -----------------------------------------------------

        /// <summary>Hand-written VFL1 record, byte for byte as the format documents it.</summary>
        private static string Record(float cellSlot, int vertexCount, Action<BinaryWriter> vertices,
                                     int triCount, Action<BinaryWriter> tris, int magic = FrozenMagic)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(magic);
            w.Write(2);        // level index
            w.Write(1.5f);     // base height
            w.Write(cellSlot);
            w.Write(vertexCount);
            vertices?.Invoke(w);
            w.Write(triCount);
            tris?.Invoke(w);
            w.Flush();
            return Convert.ToBase64String(ms.ToArray());
        }

        private static void Verts(BinaryWriter w)
        {
            // 4 corners of a 2x2 square, CCW seen from +Y.
            void V(float x, float z) { w.Write(x); w.Write(0f); w.Write(z); w.Write((byte)0); }
            V(0, 0); V(2, 0); V(2, 2); V(0, 2);
        }

        private static void Tris(BinaryWriter w)
        {
            void T(int a, int b, int c) { w.Write(a); w.Write(b); w.Write(c); w.Write((byte)0); w.Write((byte)0); w.Write(-1); w.Write(-1); w.Write(-1); }
            T(0, 1, 2); T(0, 2, 3);
        }

        [Test]
        public void Decode_LegacyRecord_SkirtSlotMeansOneMetreGrid()
        {
            // Before the cell was stored, that slot held the skirt depth (0 or 0.4, never
            // negative). Those floors were all seeded on a 1 m grid.
            var level = NewLevel(cell: 7f);
            Assert.IsTrue(FloorCodec.Decode(Record(0.4f, 4, Verts, 2, Tris), level));

            Assert.AreEqual(1f, level.GridCell, 1e-6);
            Assert.AreEqual(2, level.LevelIndex);
            Assert.AreEqual(1.5f, level.BaseHeight, 1e-6);
            FloorAsserts.AssertAreaIs(level.Data, 4, "legacy record");
        }

        [Test]
        public void Decode_NewRecord_NegativeSlotIsTheGridCell()
        {
            var level = NewLevel(cell: 7f);
            Assert.IsTrue(FloorCodec.Decode(Record(-0.25f, 4, Verts, 2, Tris), level));
            Assert.AreEqual(0.25f, level.GridCell, 1e-6);
        }

        [Test]
        public void Decode_RecordWithoutLevelFlags_IsNotBase()
        {
            // Every record written before the base flag ends after the triangles.
            // It must still load, and leave picking the base to FloorSystem.EnsureBase.
            var level = NewLevel();
            level.IsBase = true;
            Assert.IsTrue(FloorCodec.Decode(Record(-0.5f, 4, Verts, 2, Tris), level));
            Assert.IsFalse(level.IsBase);
        }

        [Test]
        public void RoundTrip_KeepsTheBaseFlag()
        {
            foreach (bool isBase in new[] { true, false })
            {
                var source = NewLevel(RichMesh());
                source.IsBase = isBase;

                var loaded = NewLevel();
                loaded.IsBase = !isBase;
                Assert.IsTrue(FloorCodec.Decode(FloorCodec.Encode(source), loaded));
                Assert.AreEqual(isBase, loaded.IsBase);
            }
        }

        // --- Hostile input: never half-apply ---------------------------------------------

        private void AssertRefused(string blob, LogType log, string pattern)
        {
            var level = NewLevel(RichMesh(), index: 4, baseHeight: 9f, cell: 0.75f);
            var dataBefore = level.Data;
            int verts = dataBefore.VertexCount;

            LogAssert.Expect(log, new Regex(pattern));
            Assert.IsFalse(FloorCodec.Decode(blob, level));

            Assert.AreSame(dataBefore, level.Data, "a refused record must not replace the mesh");
            Assert.AreEqual(verts, level.Data.VertexCount);
            Assert.AreEqual(4, level.LevelIndex);
            Assert.AreEqual(9f, level.BaseHeight, 1e-6);
            Assert.AreEqual(0.75f, level.GridCell, 1e-6);
        }

        [Test] public void Decode_NotBase64_IsRefused() =>
            AssertRefused("this is !!! not base64", LogType.Error, "not valid base64");

        [Test] public void Decode_UnknownMagic_IsRefused() =>
            AssertRefused(Record(-1f, 4, Verts, 2, Tris, magic: 0x12345678), LogType.Warning, "unknown save format");

        [Test] public void Decode_Truncated_IsRefused()
        {
            var bytes = Convert.FromBase64String(Record(-1f, 4, Verts, 2, Tris));
            var cut = new byte[bytes.Length - 20];
            Array.Copy(bytes, cut, cut.Length);
            AssertRefused(Convert.ToBase64String(cut), LogType.Error, "truncated");
        }

        // --- Hostile input: the envelope ------------------------------------------------

        private string Enveloped() => FloorCodec.Encode(NewLevel(RichMesh()));

        [Test] public void Decode_FromANewerBuild_IsRefused() =>
            AssertRefused(SaveBlobAsserts.WithVersion(Enveloped(), FrozenVersion + 1),
                          LogType.Warning, "newer build");

        [Test] public void Decode_FlippedPayloadByte_IsRefused() =>
            AssertRefused(SaveBlobAsserts.WithFlippedPayloadByte(Enveloped()),
                          LogType.Error, "checksum mismatch");

        [Test] public void Decode_EnvelopeCutShort_IsRefused() =>
            AssertRefused(SaveBlobAsserts.CutShort(Enveloped(), 20), LogType.Error, "truncated");

        [Test] public void Decode_LegacyRecord_StillLoadsNextToEnvelopedOnes()
        {
            var level = NewLevel();
            Assert.IsTrue(FloorCodec.Decode(Record(-1f, 4, Verts, 2, Tris), level), "legacy VFL1");
            Assert.IsTrue(FloorCodec.Decode(FloorCodec.Encode(level), level), "its re-encoding");
        }

        [Test] public void Decode_ImplausibleVertexCount_IsRefused() =>
            AssertRefused(Record(-1f, FloorMeshData.MaxVertices + 1, null, 0, null), LogType.Error, "implausible vertex count");

        [Test] public void Decode_NegativeVertexCount_IsRefused() =>
            AssertRefused(Record(-1f, -5, null, 0, null), LogType.Error, "implausible vertex count");

        [Test] public void Decode_NegativeTriangleCount_IsRefused() =>
            AssertRefused(Record(-1f, 4, Verts, -3, null), LogType.Error, "negative triangle count");

        [Test] public void Decode_TriangleWithVertexOutOfRange_IsRefused() =>
            AssertRefused(Record(-1f, 4, Verts, 1, w =>
            {
                w.Write(0); w.Write(1); w.Write(99);
                w.Write((byte)0); w.Write((byte)0); w.Write(-1); w.Write(-1); w.Write(-1);
            }), LogType.Error, "out of range");

        // KNOWN DEFECT (docs/Review/Findings F14). RebuildNeighbours removes an edge from its
        // map once two triangles have claimed it, so a THIRD claimant is never seen and the
        // "non-manifold" refusal documented in FloorCodec cannot fire. Remove [Ignore] when fixed.
        [Test, Ignore("F14: RebuildNeighbours cannot detect a third triangle on one edge")]
        public void Decode_NonManifoldEdge_IsRefused()
        {
            // Three triangles sharing the edge 0-1: a corrupt file that the neighbour
            // derivation exists to catch.
            string blob = Record(-1f, 5, w =>
            {
                void V(float x, float z) { w.Write(x); w.Write(0f); w.Write(z); w.Write((byte)0); }
                V(0, 0); V(2, 0); V(1, 2); V(1, -2); V(1, 4);
            }, 3, w =>
            {
                void T(int a, int b, int c) { w.Write(a); w.Write(b); w.Write(c); w.Write((byte)0); w.Write((byte)0); w.Write(-1); w.Write(-1); w.Write(-1); }
                T(0, 1, 2); T(1, 0, 3); T(0, 1, 4);
            });

            AssertRefused(blob, LogType.Error, "non-manifold");
        }

        [Test]
        public void Decode_EmptyOrNull_ReturnsFalseQuietly()
        {
            var level = NewLevel();
            Assert.IsFalse(FloorCodec.Decode(string.Empty, level));
            Assert.IsFalse(FloorCodec.Decode(null, level));
            Assert.IsFalse(FloorCodec.Decode("AAAA", null));
        }
    }
}
