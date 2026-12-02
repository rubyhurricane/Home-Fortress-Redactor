using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using VRMP.Build.Save;

namespace VRMP.Tests
{
    /// <summary>
    /// The save slots on disk, in a throwaway folder: a room's manual save and autosave
    /// kept apart, what a card lists, which slot a new room takes, which save Continue
    /// opens, that a save interrupted half-way still leaves the room readable, and that
    /// both older layouts move in.
    /// </summary>
    public class SaveSlotStoreTests
    {
        private string _dir;
        private string _legacy;
        private SaveSlotStore _store;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "HomeFortressSlots_" + Guid.NewGuid().ToString("N"));
            _legacy = Path.Combine(_dir, "legacy");
            Directory.CreateDirectory(_legacy);
            _store = new SaveSlotStore(Path.Combine(_dir, "saves"), _legacy);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }

        private static string Room(int blocks)
        {
            var data = new RoomData();
            for (int i = 0; i < blocks; i++) data.blocks.Add(new PlacedBlock { blockId = "wall" });
            return JsonUtility.ToJson(data);
        }

        private static SlotMeta Meta(string name, long saved) =>
            new SlotMeta { name = name, createdUtc = saved, savedUtc = saved };

        private int Blocks(int slot, SaveKind kind) =>
            JsonUtility.FromJson<RoomData>(_store.ReadRoom(slot, kind)).blocks.Count;

        private string SlotDir(int slot) => Path.Combine(_store.Root, $"slot_{slot:000}");
        private string KindFile(int slot, SaveKind kind, string file) =>
            Path.Combine(SlotDir(slot), kind == SaveKind.Manual ? "manual" : "auto", file);

        [Test]
        public void EmptyStore_HasNoSlots_FirstFreeIsZero_NoLatest()
        {
            var entries = _store.ListSlots();
            Assert.AreEqual(SaveSlotStore.Capacity, entries.Length);
            Assert.AreEqual(0, SaveSlotStore.FirstFree(entries));
            Assert.AreEqual(-1, SaveSlotStore.Latest(entries, SaveKind.Manual));
            Assert.AreEqual(-1, SaveSlotStore.Latest(entries, SaveKind.Auto));
        }

        [Test]
        public void Write_ThenRead_RoundTripsRoomMetaAndPicture()
        {
            byte[] jpg = { 1, 2, 3, 4 };
            _store.Write(5, SaveKind.Manual, Room(3), Meta("Кухня", 100), jpg);

            var meta = _store.ReadMeta(5, SaveKind.Manual);
            Assert.AreEqual("Кухня", meta.name);
            Assert.AreEqual(100, meta.savedUtc);
            Assert.AreEqual(SaveKind.Manual, meta.kind);
            Assert.AreEqual(5, meta.slot);

            Assert.AreEqual(3, Blocks(5, SaveKind.Manual));
            CollectionAssert.AreEqual(jpg, _store.ReadThumb(5, SaveKind.Manual));
            Assert.IsNull(_store.ReadMeta(5, SaveKind.Auto), "a manual save is not an autosave");
        }

        [Test]
        public void ManualAndAutosave_OfOneRoom_DoNotOverwriteEachOther()
        {
            _store.Write(0, SaveKind.Manual, Room(1), Meta("r", 10), new byte[] { 1 });
            _store.Write(0, SaveKind.Auto, Room(2), Meta("r", 20), new byte[] { 2 });
            _store.Write(0, SaveKind.Auto, Room(3), Meta("r", 30));

            Assert.AreEqual(1, Blocks(0, SaveKind.Manual));
            Assert.AreEqual(3, Blocks(0, SaveKind.Auto));
            CollectionAssert.AreEqual(new byte[] { 1 }, _store.ReadThumb(0, SaveKind.Manual));
            CollectionAssert.AreEqual(new byte[] { 2 }, _store.ReadThumb(0, SaveKind.Auto),
                                      "a write without a picture keeps the old one");

            var entry = _store.ListSlots()[0];
            Assert.AreEqual(10, entry.Manual.savedUtc);
            Assert.AreEqual(30, entry.Auto.savedUtc);
            Assert.AreSame(entry.Auto, entry.Any, "Any is the newer save");
        }

        [Test]
        public void FirstFree_SkipsRoomsWithEitherSave()
        {
            _store.Write(0, SaveKind.Manual, Room(0), Meta("a", 1));
            _store.Write(1, SaveKind.Auto, Room(0), Meta("b", 1));
            _store.Write(3, SaveKind.Auto, Room(0), Meta("c", 1));

            Assert.AreEqual(2, SaveSlotStore.FirstFree(_store.ListSlots()));
        }

        [Test]
        public void Latest_IsPerKind_ManualSkipsRoomsWithOnlyAnAutosave()
        {
            _store.Write(0, SaveKind.Manual, Room(0), Meta("old manual", 10));
            _store.Write(1, SaveKind.Manual, Room(0), Meta("new manual", 20));
            _store.Write(2, SaveKind.Auto, Room(0), Meta("newest auto only", 50));
            _store.Write(0, SaveKind.Auto, Room(0), Meta("old manual", 40));

            var entries = _store.ListSlots();
            Assert.AreEqual(1, SaveSlotStore.Latest(entries, SaveKind.Manual));
            Assert.AreEqual(2, SaveSlotStore.Latest(entries, SaveKind.Auto));
        }

        [Test]
        public void Latest_Manual_IsMinusOne_WhenOnlyAutosavesExist()
        {
            _store.Write(4, SaveKind.Auto, Room(0), Meta("a", 5));

            var entries = _store.ListSlots();
            Assert.AreEqual(-1, SaveSlotStore.Latest(entries, SaveKind.Manual));
            Assert.AreEqual(4, SaveSlotStore.Latest(entries, SaveKind.Auto));
        }

        [Test]
        public void AllSlotsTaken_FirstFreeIsMinusOne()
        {
            for (int i = 0; i < SaveSlotStore.Capacity; i++)
                _store.Write(i, i % 2 == 0 ? SaveKind.Auto : SaveKind.Manual, Room(0), Meta("r" + i, i));

            Assert.AreEqual(-1, SaveSlotStore.FirstFree(_store.ListSlots()));
        }

        [Test]
        public void DeleteOneKind_KeepsTheOther_SlotFreedOnlyWhenBothGone()
        {
            _store.Write(2, SaveKind.Manual, Room(1), Meta("x", 1));
            _store.Write(2, SaveKind.Auto, Room(2), Meta("x", 2));

            _store.Delete(2, SaveKind.Manual);
            var entry = _store.ListSlots()[2];
            Assert.IsNull(entry.Manual);
            Assert.IsNotNull(entry.Auto);
            Assert.AreEqual(2, Blocks(2, SaveKind.Auto));
            Assert.AreNotEqual(2, SaveSlotStore.FirstFree(_store.ListSlots()));

            _store.Delete(2, SaveKind.Auto);
            Assert.IsTrue(_store.ListSlots()[2].Empty);
            Assert.IsFalse(Directory.Exists(SlotDir(2)), "the empty slot folder goes too");
        }

        [Test]
        public void RenameRoom_RenamesBothSaves_KeepsDatesAndRooms()
        {
            _store.Write(1, SaveKind.Manual, Room(1), Meta("old", 10));
            _store.Write(1, SaveKind.Auto, Room(2), Meta("old", 20));

            _store.RenameRoom(1, "Вітальня");

            var entry = _store.ListSlots()[1];
            Assert.AreEqual("Вітальня", entry.Manual.name);
            Assert.AreEqual("Вітальня", entry.Auto.name);
            Assert.AreEqual(10, entry.Manual.savedUtc);
            Assert.AreEqual(20, entry.Auto.savedUtc);
            Assert.AreEqual(1, Blocks(1, SaveKind.Manual));
            Assert.AreEqual(2, Blocks(1, SaveKind.Auto));
        }

        [Test]
        public void SaveInterrupted_AfterTheOldFileSteppedAside_ReadsTheBackup()
        {
            _store.Write(0, SaveKind.Auto, Room(4), Meta("r", 1));

            // The moment WriteAtomic is killed between moving the old file to .bak and
            // moving the new one in: no room.json, a whole .bak, a .tmp of unknown state.
            string room = KindFile(0, SaveKind.Auto, "room.json");
            File.Move(room, room + ".bak");
            File.WriteAllText(room + ".tmp", "{ half a fi");

            Assert.IsNotNull(_store.ReadMeta(0, SaveKind.Auto), "the save must still count");
            Assert.AreEqual(4, Blocks(0, SaveKind.Auto));

            // And the next save goes through, replacing the leftovers.
            _store.Write(0, SaveKind.Auto, Room(5), Meta("r", 2));
            Assert.AreEqual(5, Blocks(0, SaveKind.Auto));
        }

        [Test]
        public void MissingMeta_StillListsTheRoom()
        {
            _store.Write(7, SaveKind.Manual, Room(1), Meta("r", 1));
            File.Delete(KindFile(7, SaveKind.Manual, "meta.json"));

            var meta = _store.ListSlots()[7].Manual;
            Assert.IsNotNull(meta, "a room the player saved must not vanish because its card data did");
            Assert.AreEqual(7, meta.slot);
        }

        // --- Older layouts ------------------------------------------------------------

        // A slot as the one-card layout left it: room/meta/thumb straight in slot_NNN/.
        private void OneCardSlot(int slot, int blocks, SaveKind? kind, bool thumb = true)
        {
            string dir = SlotDir(slot);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "room.json"), Room(blocks));
            if (kind.HasValue)
                File.WriteAllText(Path.Combine(dir, "meta.json"),
                    JsonUtility.ToJson(new SlotMeta { version = 1, name = "old " + slot, savedUtc = 7, kind = kind.Value }));
            if (thumb) File.WriteAllBytes(Path.Combine(dir, "thumb.jpg"), new byte[] { 9 });
        }

        [Test]
        public void OneCardSlots_MoveIntoTheKindThatWroteThemLast()
        {
            OneCardSlot(0, 2, SaveKind.Manual);
            OneCardSlot(1, 3, SaveKind.Auto);
            OneCardSlot(2, 4, null, thumb: false);   // no meta: counts as an autosave

            var entries = _store.ListSlots();

            Assert.IsNotNull(entries[0].Manual);
            Assert.IsNull(entries[0].Auto);
            Assert.AreEqual("old 0", entries[0].Manual.name);
            Assert.AreEqual(2, Blocks(0, SaveKind.Manual));
            CollectionAssert.AreEqual(new byte[] { 9 }, _store.ReadThumb(0, SaveKind.Manual));

            Assert.IsNull(entries[1].Manual);
            Assert.AreEqual(3, Blocks(1, SaveKind.Auto));

            Assert.IsNotNull(entries[2].Auto);
            Assert.AreEqual(4, Blocks(2, SaveKind.Auto));

            Assert.IsFalse(File.Exists(Path.Combine(SlotDir(0), "room.json")), "nothing is left at the root");

            // A second scan changes nothing.
            var again = _store.ListSlots();
            Assert.AreEqual(2, Blocks(0, SaveKind.Manual));
            Assert.IsNull(again[0].Auto);
        }

        [Test]
        public void OneCardSlot_DoesNotOverwriteASaveAlreadyMovedIn()
        {
            _store.Write(0, SaveKind.Manual, Room(8), Meta("new", 100));
            OneCardSlot(0, 1, SaveKind.Manual);   // a leftover from a scan killed half-way

            _store.ListSlots();

            Assert.AreEqual(8, Blocks(0, SaveKind.Manual));
            Assert.IsFalse(File.Exists(Path.Combine(SlotDir(0), "room.json")));
        }

        [Test]
        public void OldSingleFileSaves_AreCopiedOnceAsManual_AndStayDeletedAfterwards()
        {
            File.WriteAllText(Path.Combine(_legacy, "room_0.json"), Room(2));
            File.WriteAllText(Path.Combine(_legacy, "room_1.json"), Room(6));

            var entries = _store.ListSlots();
            Assert.AreEqual("Старе збереження 0", entries[0].Manual.name);
            Assert.AreEqual(SaveKind.Manual, entries[0].Manual.kind);
            Assert.IsNull(entries[0].Auto);
            Assert.AreEqual(2, entries[0].Manual.blockCount);
            Assert.AreEqual(6, entries[1].Manual.blockCount);
            Assert.IsTrue(File.Exists(Path.Combine(_legacy, "room_0.json")), "the original is copied, not moved");

            // Deleted by the player: the next scan must not bring it back.
            _store.Delete(0, SaveKind.Manual);
            Assert.IsTrue(_store.ListSlots()[0].Empty);
        }
    }
}
