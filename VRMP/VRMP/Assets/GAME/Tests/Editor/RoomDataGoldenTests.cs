using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRMP.Build.Save;
using VRMP.Ceiling.Save;
using VRMP.Floor;
using VRMP.Floor.Geometry;
using VRMP.Floor.Save;
using VRMP.Navigation;
using VRMP.Navigation.Save;

namespace VRMP.Tests
{
    /// <summary>
    /// Golden room files: frozen copies of what a save looks like, so a refactor of the save
    /// pipeline (see docs/Review/Findings F8) can prove it still reads every room already
    /// written, and still writes the same bytes.
    ///
    ///   legacy_room_v1_blocks_only.json   hand-written; a room from before the floor, ceiling
    ///                                     and navigation existed (no such keys at all).
    ///   room_full_v1.json                 FROZEN; every section populated, blobs written
    ///                                     before the SaveBlob envelope (VFL1/NVG1/NVA2).
    ///                                     Never regenerate it: it is the old rooms.
    ///   room_full_current.json            generated; the same room in today's format.
    ///
    /// If a test here fails because you CHANGED THE FORMAT ON PURPOSE, regenerate with
    /// the menu VRMP ▸ Tests ▸ Regenerate golden room files (it rewrites only the
    /// _current file), and say why in the commit. Before a layout change, consider freezing
    /// a copy of the _current file as the next legacy fixture.
    /// If you did not change the format on purpose, you just broke every saved room.
    /// </summary>
    public class RoomDataGoldenTests
    {
        private static string GoldenDir => Path.Combine(Application.dataPath, "GAME", "Tests", "Editor", "Golden");
        private static string Read(string name) => File.ReadAllText(Path.Combine(GoldenDir, name));

        // --- Legacy room -----------------------------------------------------------------

        [Test]
        public void Legacy_RoomWithoutNewerSections_LoadsWithEmptySections()
        {
            // RoomData's comments say these are "null in older rooms". They are NOT:
            // JsonUtility never leaves a [Serializable] class field null, it builds an empty
            // one. The loaders cope because they test for EMPTY (levels.Count == 0, grid ==
            // ""), so a legacy save leaves the authored floor alone and clears nav. Any
            // refactor of the save pipeline has to keep testing emptiness, not null.
            var room = JsonUtility.FromJson<RoomData>(Read("legacy_room_v1_blocks_only.json"));

            Assert.AreEqual(1, room.version);
            Assert.IsEmpty(room.floor.levels, "a save from before the floor must leave the authored floor alone");
            Assert.IsEmpty(room.ceiling.surfaces);
            Assert.IsTrue(string.IsNullOrEmpty(room.nav.grid));
            Assert.IsTrue(string.IsNullOrEmpty(room.air.grid));
            Assert.AreEqual(2, room.blocks.Count);
        }

        [Test]
        public void Legacy_BlockWithoutScale_DefaultsToUnitScale()
        {
            // A zero scale would make the block invisible.
            var room = JsonUtility.FromJson<RoomData>(Read("legacy_room_v1_blocks_only.json"));
            Assert.AreEqual(Vector3.one, room.blocks[0].scale);
            Assert.AreEqual("wall", room.blocks[0].blockId);
            Assert.IsNotNull(room.blocks[0].parameters);
            Assert.AreEqual(0, room.blocks[0].parameters.Count);
        }

        [Test]
        public void Legacy_BlockWithScale_KeepsIt()
        {
            var room = JsonUtility.FromJson<RoomData>(Read("legacy_room_v1_blocks_only.json"));
            Assert.AreEqual(new Vector3(4f, 2.5f, 0.1f), room.blocks[1].scale);
            Assert.AreEqual(new Vector3(1.5f, 0f, -2f), room.blocks[1].position);
            Assert.AreEqual(1, room.blocks[1].parameters.Count);
            Assert.AreEqual("group.id", room.blocks[1].parameters[0].key);
        }

        [Test]
        public void Legacy_UnknownFutureFields_AreIgnored()
        {
            // A room written by a NEWER build must not crash an older one.
            string json = Read("legacy_room_v1_blocks_only.json")
                .Replace("\"version\": 1", "\"version\": 1, \"someFutureSection\": {\"x\": 1}");
            Assert.AreNotEqual(Read("legacy_room_v1_blocks_only.json"), json, "fixture changed; update this test");

            RoomData room = null;
            Assert.DoesNotThrow(() => room = JsonUtility.FromJson<RoomData>(json));
            Assert.AreEqual(2, room.blocks.Count);
        }

        [Test]
        public void Load_RoomFromANewerBuild_IsRefusedWhole()
        {
            // Refused BEFORE anything is cleared: a placed block in the scene must survive,
            // or the refusal would wipe the open room it was meant to protect.
            var manager = new GameObject("RoomSaveManagerTest").AddComponent<RoomSaveManager>();
            var block = new GameObject("PlacedBlock").AddComponent<VRMP.Build.PlacedBlockTag>();
            try
            {
                var room = Room(CurrentFull);
                room.version = RoomData.CurrentVersion + 1;

                LogAssert.Expect(LogType.Error, new Regex("newer build"));
                Assert.IsFalse(manager.Load(room));
                Assert.IsTrue(block != null, "the open room was cleared before the refusal");
            }
            finally
            {
                if (block != null) Object.DestroyImmediate(block.gameObject);
                Object.DestroyImmediate(manager.gameObject);
            }
        }

        // --- Full room -------------------------------------------------------------------
        //
        // Two copies of the same room. room_full_v1.json is FROZEN: written before the blob
        // envelope (Core/SaveBlob) existed, it stands for every room already saved on a
        // headset, and it is never regenerated. room_full_current.json is what this build
        // writes; it is the file the regenerate menu rewrites.

        private const string LegacyFull = "room_full_v1.json";
        private const string CurrentFull = "room_full_current.json";

        private static RoomData Room(string name) => JsonUtility.FromJson<RoomData>(Read(name));

        [TestCase(LegacyFull)]
        [TestCase(CurrentFull)]
        public void Full_EverySectionLoads(string file)
        {
            var room = Room(file);

            Assert.AreEqual(1, room.version);
            Assert.IsNotNull(room.floor);
            Assert.AreEqual(2, room.floor.levels.Count);
            Assert.AreEqual(1, room.floor.activeIndex);
            Assert.IsNotNull(room.ceiling);
            Assert.AreEqual(2, room.ceiling.surfaces.Count);
            Assert.IsNotNull(room.nav);
            Assert.IsNotEmpty(room.nav.grid);
            Assert.IsNotNull(room.air);
            Assert.IsNotEmpty(room.air.grid);
            Assert.AreEqual(3.5f, room.air.volumeTop, 1e-6);
            Assert.AreEqual(0.25f, room.air.volumeBottom, 1e-6);
            Assert.AreEqual(3, room.blocks.Count);
        }

        [Test]
        public void Full_FloorLevels_DecodeAndReEncodeToTheSameBytes()
        {
            // The strongest format guarantee: a file loads, and saving it again does not
            // change a byte. Breaks if the codec's layout or canonical form drifts.
            var room = Room(CurrentFull);
            var go = new GameObject("GoldenFloor");
            try
            {
                var level = go.AddComponent<FloorLevel>();
                foreach (string blob in room.floor.levels)
                {
                    Assert.IsTrue(FloorCodec.Decode(blob, level), "golden floor level no longer decodes");
                    Assert.AreEqual(blob, FloorCodec.Encode(level), "re-encoding changed the floor bytes");
                    FloorAsserts.AssertWellFormed(level.Data, "golden floor");
                    FloorAsserts.AssertValid(level.Data, "golden floor");
                }
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void Full_NavGrid_DecodesAndReEncodesToTheSameBytes()
        {
            var room = Room(CurrentFull);
            var grid = new NavGrid(0.5f, 8);
            Assert.IsTrue(NavCodec.Decode(room.nav.grid, grid));
            Assert.Greater(grid.Count, 0);
            Assert.AreEqual(room.nav.grid, NavCodec.Encode(grid));
        }

        [Test]
        public void Full_AirGrid_DecodesAndReEncodesToTheSameBytes()
        {
            var room = Room(CurrentFull);
            var grid = new AirGrid(0.5f, 8);
            Assert.IsTrue(AirCodec.Decode(room.air.grid, grid));
            Assert.Greater(grid.Count, 0);
            Assert.AreEqual(room.air.grid, AirCodec.Encode(grid));
        }

        [TestCase(LegacyFull)]
        [TestCase(CurrentFull)]
        public void Full_Blocks_KeepPoseScaleAndParametersVerbatim(string file)
        {
            var room = Room(file);
            var wall = room.blocks[0];

            Assert.AreEqual("wall", wall.blockId);
            Assert.AreEqual(new Vector3(2f, 0f, 3f), wall.position);
            Assert.AreEqual(new Vector3(5f, 2.6f, 0.12f), wall.scale);
            Assert.AreEqual(3, wall.parameters.Count);
            Assert.AreEqual("wall.uid", wall.parameters[0].key);
            Assert.AreEqual("42", wall.parameters[0].value);
        }

        [TestCase(LegacyFull)]
        [TestCase(CurrentFull)]
        public void Full_CeilingSurfaces_PassThroughUntouched(string file)
        {
            // RoomData must not interpret them; CeilingSystem owns that format.
            var room = Room(file);
            CollectionAssert.AreEqual(new[] { "opaque-surface-0", "opaque-surface-1" }, room.ceiling.surfaces);
        }

        [TestCase(LegacyFull)]
        [TestCase(CurrentFull)]
        public void Full_ToJsonFromJson_IsAFixedPoint(string file)
        {
            var room = Room(file);
            string once = JsonUtility.ToJson(room);
            string twice = JsonUtility.ToJson(JsonUtility.FromJson<RoomData>(once));
            Assert.AreEqual(once, twice);
        }

        [Test]
        public void Full_MatchesWhatTheCurrentCodeWrites()
        {
            // Detects an accidental format change: the code today must still produce the
            // file. See the class comment before "fixing" this by regenerating.
            string golden = JsonUtility.ToJson(Room(CurrentFull), true);
            string current = JsonUtility.ToJson(GoldenFiles.BuildFullRoom(), true);
            Assert.AreEqual(golden, current,
                "The save format changed. If intentional: VRMP > Tests > Regenerate golden room files.");
        }

        // --- Legacy full room: upgraded by the next save ------------------------------------

        [Test]
        public void LegacyFull_IsStillThePreEnvelopeFile()
        {
            // Guards the fixture itself. Regenerated by mistake, it would hold enveloped
            // blobs, and the upgrade tests below would quietly test the current format
            // against itself — while no test read an old room any more.
            var room = Room(LegacyFull);
            Assert.AreEqual(0x314C4656, FirstInt(room.floor.levels[0]), "floor: VFL1");
            Assert.AreEqual(0x3147564E, FirstInt(room.nav.grid), "nav: NVG1");
            Assert.AreEqual(0x3241564E, FirstInt(room.air.grid), "air: NVA2");
        }

        private static int FirstInt(string base64) =>
            System.BitConverter.ToInt32(System.Convert.FromBase64String(base64), 0);

        [Test]
        public void LegacyFull_FloorLevels_UpgradeToExactlyTheCurrentBytes()
        {
            // A room saved before the envelope, loaded and saved once by this build, must
            // come out byte for byte as the same room written fresh: the envelope is added
            // and nothing else moves.
            var legacy = Room(LegacyFull);
            var current = Room(CurrentFull);
            var go = new GameObject("GoldenFloorUpgrade");
            try
            {
                var level = go.AddComponent<FloorLevel>();
                for (int i = 0; i < legacy.floor.levels.Count; i++)
                {
                    Assert.IsTrue(FloorCodec.Decode(legacy.floor.levels[i], level), $"legacy level {i} no longer decodes");
                    FloorAsserts.AssertWellFormed(level.Data, "legacy floor");
                    FloorAsserts.AssertValid(level.Data, "legacy floor");
                    Assert.AreEqual(current.floor.levels[i], FloorCodec.Encode(level), $"level {i} upgraded differently");
                }
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void LegacyFull_NavGrid_UpgradesToExactlyTheCurrentBytes()
        {
            var grid = new NavGrid(0.5f, 8);
            Assert.IsTrue(NavCodec.Decode(Room(LegacyFull).nav.grid, grid), "legacy nav no longer decodes");
            Assert.AreEqual(Room(CurrentFull).nav.grid, NavCodec.Encode(grid));
        }

        [Test]
        public void LegacyFull_AirGrid_UpgradesToExactlyTheCurrentBytes()
        {
            var grid = new AirGrid(0.5f, 8);
            Assert.IsTrue(AirCodec.Decode(Room(LegacyFull).air.grid, grid), "legacy air no longer decodes");
            Assert.AreEqual(Room(CurrentFull).air.grid, AirCodec.Encode(grid));
        }
    }

    /// <summary>Builds the golden fixtures. Deterministic: no randomness, no clock.</summary>
    public static class GoldenFiles
    {
        public static RoomData BuildFullRoom()
        {
            var room = new RoomData();

            room.floor = new FloorSaveData { activeIndex = 1 };
            room.floor.levels.Add(EncodeFloor(0, 0f, 1f, 6));
            room.floor.levels.Add(EncodeFloor(1, 3f, 0.5f, 4));

            room.ceiling = new CeilingSaveData();
            room.ceiling.surfaces.Add("opaque-surface-0");
            room.ceiling.surfaces.Add("opaque-surface-1");

            var nav = new NavGrid(0.5f, 64);
            for (int x = 0; x < 6; x++)
                for (int z = 0; z < 5; z++)
                    nav.Set(new NavCell(x, 0, z), 0.02f * x, (x + z) % 4 == 0 ? 3f : 1f,
                            (x == 2 ? NavPointFlags.Painted : NavPointFlags.Auto));
            room.nav = new NavSaveData { grid = NavCodec.Encode(nav) };

            var air = new AirGrid(0.5f, 64);
            for (int x = 0; x < 4; x++)
                for (int z = 0; z < 3; z++)
                    air.Set(air.KeyFor(x, z, 0.25f), 0.25f, 3.5f, 1f, AirPointFlags.Auto);
            for (int x = 0; x < 4; x++)
                for (int z = 0; z < 3; z++)
                {
                    air.TryGetSlot(air.KeyFor(x, z, 0.25f), out int s);
                    if (x < 3) air.SetLink(s, AirGrid.PosX, 0.25f, 3.5f);
                    if (z < 2) air.SetLink(s, AirGrid.PosZ, 0.25f, 3.5f);
                }
            room.air = new AirNavSaveData { grid = AirCodec.Encode(air), volumeTop = 3.5f, volumeBottom = 0.25f };

            room.blocks.Add(new PlacedBlock
            {
                blockId = "wall",
                position = new Vector3(2f, 0f, 3f),
                rotation = Quaternion.Euler(0f, 90f, 0f),
                scale = new Vector3(5f, 2.6f, 0.12f),
                parameters = new List<BlockParam>
                {
                    new BlockParam { key = "wall.uid", value = "42" },
                    new BlockParam { key = "wall.jointA", value = "7" },
                    new BlockParam { key = "wall.openings", value = "[]" },
                },
            });
            room.blocks.Add(new PlacedBlock
            {
                blockId = "nexus",
                position = new Vector3(0f, 0f, 0f),
                rotation = Quaternion.identity,
                scale = Vector3.one,
            });
            room.blocks.Add(new PlacedBlock
            {
                blockId = "spawner",
                position = new Vector3(-3f, 0f, 1f),
                rotation = Quaternion.identity,
                scale = Vector3.one,
                parameters = new List<BlockParam> { new BlockParam { key = "group.id", value = "9" } },
            });
            return room;
        }

        private static string EncodeFloor(int index, float baseHeight, float cell, int size)
        {
            var d = new FloorMeshData();
            d.SeedGrid(0, 0, size, size, 0, 1);
            for (int v = 0; v < d.VertexCount; v++) d.SetVY(v, 0.04f * (v % 5));
            int seed = -1;
            EdgeInsertion.Insert(d, 0.5f, 0.7f, size - 0.5f, size - 1.8f, 3, null, ref seed);
            for (int t = 0, holes = 0; t < d.TriangleCapacity && holes < 3; t += 11)
                if (d.IsPresent(t)) { d.SetHole(t, true); holes++; }

            var go = new GameObject("GoldenFloorBuild");
            try
            {
                var level = go.AddComponent<FloorLevel>();
                level.LevelIndex = index;
                level.BaseHeight = baseHeight;
                level.GridCell = cell;
                level.IsBase = index == 0;   // a real room always has its base floor
                level.SetData(d);
                return FloorCodec.Encode(level);
            }
            finally { Object.DestroyImmediate(go); }
        }

#if UNITY_EDITOR
        [UnityEditor.MenuItem("VRMP/Tests/Regenerate golden room files")]
#endif
        public static void Regenerate()
        {
            string dir = Path.Combine(Application.dataPath, "GAME", "Tests", "Editor", "Golden");
            Directory.CreateDirectory(dir);
            // Only the _current file. room_full_v1.json is the frozen pre-envelope room and
            // must keep its old bytes, or nothing tests that old rooms still load.
            File.WriteAllText(Path.Combine(dir, "room_full_current.json"), JsonUtility.ToJson(BuildFullRoom(), true));
            Debug.Log("[VRMP] Golden room file regenerated in " + dir);
        }
    }
}
