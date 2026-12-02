// SaveSlotStore.cs
// The save slots on disk: 120 numbered folders, one room each, and nothing else. No
// Unity scene state is read or written here — RoomSaveManager turns the room into a
// RoomData and back, SaveSession decides when and where; this class only files bytes.
//
// TWO SAVES PER ROOM. A room keeps its manual save (the SAVE button) and its autosave
// apart, so the autosave never overwrites what the player chose to keep:
//
//   slot_000/manual/room.json   the RoomData, exactly as RoomSaveManager.Capture builds it
//   slot_000/manual/meta.json   name, dates — what a card shows
//   slot_000/manual/thumb.jpg   the card's picture (may be missing)
//   slot_000/auto/…             the same three for the autosave
//
// A slot is taken while either save exists; it is free again once both are gone.
//
// META IS ITS OWN FILE so the load page can list every slot without parsing 240 room
// files, each carrying a base64 floor.
//
// WRITES ARE ATOMIC PER FILE. The headset kills a suspended app without warning, and
// autosave runs exactly then (OnApplicationPause). A half-written room.json would cost
// the player the whole room; a slightly older one costs them a minute. So the new bytes
// go to *.tmp, the old file steps aside to *.bak, the tmp takes its place, and the bak is
// dropped. Whatever moment the process dies at, either the file or its .bak is whole,
// and every read falls back to the .bak.
//
// OLD LAYOUTS ARE MOVED IN ON SCAN:
//   - one-card slots (room.json straight in slot_000/, from when the autosave and SAVE
//     shared a file) move into the folder of the kind that wrote them last. Checked on
//     every scan and idempotent, so a scan killed half-way finishes on the next one.
//   - single-file saves (room_0.json … beside the saves folder, from before slots) are
//     COPIED into free slots as manual saves the first time the folder is scanned, then
//     never again — a marker file remembers it, or a migrated slot the player deleted
//     would come back on the next scan.

using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace VRMP.Build.Save
{
    public enum SaveKind
    {
        Auto = 0,
        Manual = 1,
    }

    /// <summary>What a save's card shows. Stored beside the room as meta.json.</summary>
    [Serializable]
    public class SlotMeta
    {
        public int version = 2;
        public string name = "";

        // DateTime ticks, UTC. Local time is applied only for display.
        public long createdUtc;
        public long savedUtc;

        // Which of the room's two saves this is. The folder decides it; the field is kept
        // so a meta read on its own (and the one-card layout's migration) still tells.
        public SaveKind kind;

        public int blockCount;

        /// <summary>Which slot this meta was read from. Not stored.</summary>
        [NonSerialized] public int slot = -1;
    }

    /// <summary>One slot as the load page sees it: the room's manual save and its autosave.</summary>
    public readonly struct SlotEntry
    {
        public readonly SlotMeta Manual;
        public readonly SlotMeta Auto;

        public SlotEntry(SlotMeta manual, SlotMeta auto)
        {
            Manual = manual;
            Auto = auto;
        }

        /// <summary>No room in this slot at all.</summary>
        public bool Empty => Manual == null && Auto == null;

        public SlotMeta Get(SaveKind kind) => kind == SaveKind.Manual ? Manual : Auto;

        /// <summary>Either save, the newer one first — for the room's name.</summary>
        public SlotMeta Any =>
            Manual == null ? Auto :
            Auto == null ? Manual :
            Auto.savedUtc > Manual.savedUtc ? Auto : Manual;
    }

    public sealed class SaveSlotStore
    {
        public const int Capacity = 120;

        private const string RoomFile = "room.json";
        private const string MetaFile = "meta.json";
        private const string ThumbFile = "thumb.jpg";
        private const string MigratedMarker = ".migrated";

        private static readonly string[] SlotFiles = { RoomFile, MetaFile, ThumbFile };
        private static readonly SaveKind[] Kinds = { SaveKind.Manual, SaveKind.Auto };

        private static readonly Regex SlotDirPattern = new(@"^slot_(\d{3})$");
        private static readonly Regex LegacyPattern = new(@"^room_(\d+)\.json$");

        /// <summary>The saves folder.</summary>
        public string Root { get; }

        // Where pre-slot saves (room_N.json) live. Null: nothing to migrate.
        private readonly string _legacyDir;

        public SaveSlotStore(string root, string legacyDir = null)
        {
            Root = root;
            _legacyDir = legacyDir;
        }

        /// <summary>The game's own store: persistentDataPath/saves.</summary>
        public static SaveSlotStore CreateDefault() =>
            new(Path.Combine(Application.persistentDataPath, "saves"), Application.persistentDataPath);

        private string SlotDir(int slot) => Path.Combine(Root, $"slot_{slot:000}");
        private string KindDir(int slot, SaveKind kind) => Path.Combine(SlotDir(slot), KindFolder(kind));
        private string KindFile(int slot, SaveKind kind, string file) => Path.Combine(KindDir(slot, kind), file);

        private static string KindFolder(SaveKind kind) => kind == SaveKind.Manual ? "manual" : "auto";

        private static bool InRange(int slot) => slot >= 0 && slot < Capacity;

        // --- Listing ---------------------------------------------------------------

        /// <summary>
        /// Every slot's two saves, indexed by slot. One scan of the folder plus one small
        /// read per save.
        /// </summary>
        public SlotEntry[] ListSlots()
        {
            MigrateLegacyOnce();

            var entries = new SlotEntry[Capacity];
            if (!Directory.Exists(Root)) return entries;

            foreach (string dir in Directory.GetDirectories(Root))
            {
                var m = SlotDirPattern.Match(Path.GetFileName(dir));
                if (!m.Success) continue;

                int slot = int.Parse(m.Groups[1].Value);
                if (!InRange(slot)) continue;

                MigrateOneCardSlot(slot);
                entries[slot] = new SlotEntry(ReadMeta(slot, SaveKind.Manual), ReadMeta(slot, SaveKind.Auto));
            }

            return entries;
        }

        /// <summary>
        /// The save's meta, or null if the slot holds no save of that kind. A room whose
        /// meta is missing or unreadable still counts — it gets a stand-in from the file's
        /// date, because hiding a room the player saved is worse than showing it unnamed.
        /// </summary>
        public SlotMeta ReadMeta(int slot, SaveKind kind)
        {
            if (!InRange(slot)) return null;

            string room = Existing(KindFile(slot, kind, RoomFile));
            if (room == null) return null;

            SlotMeta meta = null;
            string metaPath = Existing(KindFile(slot, kind, MetaFile));
            if (metaPath != null)
            {
                try { meta = JsonUtility.FromJson<SlotMeta>(File.ReadAllText(metaPath)); }
                catch (Exception e) { Debug.LogWarning($"[VRMP] Slot {slot} ({kind}): bad meta ({e.Message})."); }
            }

            if (meta == null)
            {
                long ticks = File.GetLastWriteTimeUtc(room).Ticks;
                meta = new SlotMeta { name = $"Слот {slot + 1}", createdUtc = ticks, savedUtc = ticks };
            }

            meta.kind = kind;
            meta.slot = slot;
            return meta;
        }

        public bool Has(int slot, SaveKind kind) =>
            InRange(slot) && Existing(KindFile(slot, kind, RoomFile)) != null;

        /// <summary>The slot holds a room: either save, or a one-card room not yet moved in.</summary>
        public bool IsOccupied(int slot) =>
            Has(slot, SaveKind.Manual) || Has(slot, SaveKind.Auto) ||
            (InRange(slot) && Existing(Path.Combine(SlotDir(slot), RoomFile)) != null);

        /// <summary>The lowest slot with no room in it, or -1 when all are taken.</summary>
        public static int FirstFree(SlotEntry[] entries)
        {
            for (int i = 0; i < entries.Length; i++)
                if (entries[i].Empty) return i;
            return -1;
        }

        /// <summary>The slot with the newest save of this kind, or -1 when there is none.</summary>
        public static int Latest(SlotEntry[] entries, SaveKind kind)
        {
            int best = -1;
            long bestTicks = 0;
            for (int i = 0; i < entries.Length; i++)
            {
                var meta = entries[i].Get(kind);
                if (meta != null && (best < 0 || meta.savedUtc > bestTicks))
                {
                    best = i;
                    bestTicks = meta.savedUtc;
                }
            }
            return best;
        }

        // --- Reading ---------------------------------------------------------------

        /// <summary>The save's room JSON, or null.</summary>
        public string ReadRoom(int slot, SaveKind kind)
        {
            if (!InRange(slot)) return null;
            string path = Existing(KindFile(slot, kind, RoomFile));
            return path != null ? File.ReadAllText(path) : null;
        }

        public bool HasThumb(int slot, SaveKind kind) =>
            InRange(slot) && Existing(KindFile(slot, kind, ThumbFile)) != null;

        /// <summary>The save's thumbnail JPEG bytes, or null.</summary>
        public byte[] ReadThumb(int slot, SaveKind kind)
        {
            if (!InRange(slot)) return null;
            string path = Existing(KindFile(slot, kind, ThumbFile));
            return path != null ? File.ReadAllBytes(path) : null;
        }

        // --- Writing ---------------------------------------------------------------

        /// <summary>
        /// Write one of a slot's saves. Room first, then meta, then the picture: occupancy
        /// is decided by room.json alone, so a crash after it leaves a playable save with
        /// a stand-in card rather than a card that opens nothing. A null jpg keeps the old
        /// picture.
        /// </summary>
        public void Write(int slot, SaveKind kind, string roomJson, SlotMeta meta, byte[] jpg = null)
        {
            if (!InRange(slot)) throw new ArgumentOutOfRangeException(nameof(slot));

            meta.kind = kind;
            Directory.CreateDirectory(KindDir(slot, kind));
            WriteAtomic(KindFile(slot, kind, RoomFile), Encoding.UTF8.GetBytes(roomJson));
            WriteMeta(slot, kind, meta);
            if (jpg != null) WriteThumb(slot, kind, jpg);
        }

        public void WriteMeta(int slot, SaveKind kind, SlotMeta meta)
        {
            if (!InRange(slot)) throw new ArgumentOutOfRangeException(nameof(slot));
            meta.kind = kind;
            Directory.CreateDirectory(KindDir(slot, kind));
            WriteAtomic(KindFile(slot, kind, MetaFile), Encoding.UTF8.GetBytes(JsonUtility.ToJson(meta, true)));
        }

        /// <summary>
        /// Replace only the picture. The thumbnail arrives a few frames after the room is
        /// written (GPU readback), so it has its own entry point.
        /// </summary>
        public void WriteThumb(int slot, SaveKind kind, byte[] jpg)
        {
            if (!InRange(slot)) throw new ArgumentOutOfRangeException(nameof(slot));
            if (jpg == null || !Directory.Exists(KindDir(slot, kind))) return;
            WriteAtomic(KindFile(slot, kind, ThumbFile), jpg);
        }

        /// <summary>
        /// Rename the room in both its saves. The rooms themselves and their dates stay as
        /// they are — renaming is not saving.
        /// </summary>
        public void RenameRoom(int slot, string name)
        {
            foreach (var kind in Kinds)
            {
                var meta = ReadMeta(slot, kind);
                if (meta == null) continue;
                meta.name = name;
                WriteMeta(slot, kind, meta);
            }
        }

        /// <summary>Delete one of the room's saves; the slot is freed once neither is left.</summary>
        public void Delete(int slot, SaveKind kind)
        {
            if (!InRange(slot)) return;

            string dir = KindDir(slot, kind);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);

            if (!IsOccupied(slot)) Delete(slot);
        }

        /// <summary>Delete the whole room, both saves.</summary>
        public void Delete(int slot)
        {
            if (!InRange(slot)) return;
            string dir = SlotDir(slot);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }

        // --- Atomic files ----------------------------------------------------------

        private static void WriteAtomic(string path, byte[] data)
        {
            string tmp = path + ".tmp";
            string bak = path + ".bak";

            File.WriteAllBytes(tmp, data);

            if (File.Exists(path))
            {
                if (File.Exists(bak)) File.Delete(bak);
                File.Move(path, bak);
            }

            File.Move(tmp, path);

            if (File.Exists(bak)) File.Delete(bak);
        }

        /// <summary>The file if it exists, else its .bak if that does, else null.</summary>
        private static string Existing(string path)
        {
            if (File.Exists(path)) return path;
            string bak = path + ".bak";
            return File.Exists(bak) ? bak : null;
        }

        // --- One-card slots --------------------------------------------------------

        // room/meta/thumb straight in slot_NNN/ move into the folder of the kind that wrote
        // them last (an old meta without a kind, or no meta, counts as an autosave). A file
        // the target folder already has is not overwritten — the leftover is dropped.
        private void MigrateOneCardSlot(int slot)
        {
            string dir = SlotDir(slot);
            string room = Existing(Path.Combine(dir, RoomFile));
            if (room == null) return;

            var kind = SaveKind.Auto;
            string metaPath = Existing(Path.Combine(dir, MetaFile));
            if (metaPath != null)
            {
                try { kind = JsonUtility.FromJson<SlotMeta>(File.ReadAllText(metaPath))?.kind ?? SaveKind.Auto; }
                catch (Exception e) { Debug.LogWarning($"[VRMP] Slot {slot}: bad old meta ({e.Message})."); }
            }

            string target = KindDir(slot, kind);
            Directory.CreateDirectory(target);

            foreach (string file in SlotFiles)
            {
                // The .bak goes first: if the scan dies between the two moves, the main file
                // is still at the root and the next scan finishes the job.
                foreach (string suffix in new[] { ".bak", "" })
                {
                    string from = Path.Combine(dir, file + suffix);
                    if (!File.Exists(from)) continue;

                    string to = Path.Combine(target, file + suffix);
                    if (File.Exists(to)) File.Delete(from);
                    else File.Move(from, to);
                }

                string tmp = Path.Combine(dir, file + ".tmp");
                if (File.Exists(tmp)) File.Delete(tmp);
            }

            Debug.Log($"[VRMP] Slot {slot}: moved the one-card save into {KindFolder(kind)}/.");
        }

        // --- Old single-file saves -------------------------------------------------

        private void MigrateLegacyOnce()
        {
            string marker = Path.Combine(Root, MigratedMarker);
            if (File.Exists(marker)) return;

            Directory.CreateDirectory(Root);

            if (_legacyDir != null && Directory.Exists(_legacyDir))
            {
                var found = new System.Collections.Generic.List<(int index, string path)>();
                foreach (string file in Directory.GetFiles(_legacyDir))
                {
                    var m = LegacyPattern.Match(Path.GetFileName(file));
                    if (m.Success) found.Add((int.Parse(m.Groups[1].Value), file));
                }
                found.Sort((a, b) => a.index.CompareTo(b.index));

                foreach (var (index, path) in found)
                {
                    // Scanned slot by slot rather than via ListSlots — that would recurse
                    // straight back into this method before the marker exists.
                    int slot = -1;
                    for (int i = 0; i < Capacity; i++)
                        if (!IsOccupied(i)) { slot = i; break; }
                    if (slot < 0) break;

                    string json = File.ReadAllText(path);
                    long ticks = File.GetLastWriteTimeUtc(path).Ticks;

                    int blocks = 0;
                    try { blocks = JsonUtility.FromJson<RoomData>(json)?.blocks?.Count ?? 0; }
                    catch (Exception e) { Debug.LogWarning($"[VRMP] Old save {path}: {e.Message}"); }

                    Write(slot, SaveKind.Manual, json, new SlotMeta
                    {
                        name = $"Старе збереження {index}",
                        createdUtc = ticks,
                        savedUtc = ticks,
                        blockCount = blocks,
                    });
                    Debug.Log($"[VRMP] Copied old save {Path.GetFileName(path)} into slot {slot}.");
                }
            }

            File.WriteAllText(marker, DateTime.UtcNow.ToString("o"));
        }
    }
}
