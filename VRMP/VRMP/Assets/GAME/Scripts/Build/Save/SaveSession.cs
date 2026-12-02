// SaveSession.cs
// Which room is open, and when it gets written back. The start menu, the SAVE button and
// the autosave all go through here; RoomSaveManager does the room <-> data work and
// SaveSlotStore the files.
//
// TWO SAVES PER ROOM. A room lives in one slot from the moment it is named, and the slot
// holds two saves: the manual one, written only by the SAVE button, and the autosave,
// written by everything below. The autosave is always the room's newest state; the manual
// save stays as the player left it. «Продовжити» opens the newest manual save (the newest
// autosave only when no room has a manual save yet), and the load page lists either kind.
//
// WHEN THE AUTOSAVE RUNS
//   - the menu opens (StartMenuController) — with a fresh picture;
//   - before another room replaces this one (new room, load);
//   - the app is paused, loses focus or quits — synchronously and WITHOUT a picture:
//     the headset may suspend the process right after, and a picture costs a GPU stall;
//   - every Autosave Interval, if anything changed and nothing is mid-gesture. The file
//     is written on a worker thread so the hitch is only the capture itself.
//
// "ANYTHING CHANGED" is UndoManager.Revision: every edit in the game is an undoable step,
// so a revision that has not moved since the last AUTOSAVE means there is nothing to
// write. A manual save does not count: the autosave still has to catch up with it, so
// the next autosave writes the same room into its own file.

using System;
using System.Threading.Tasks;
using UnityEngine;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Build.Save
{
    public class SaveSession : MonoBehaviour
    {
        [Tooltip("Optional: room capture/restore. Resolved from GameContext when left empty.")]
        [SerializeField] private RoomSaveManager _rooms;

        [Tooltip("Seconds between background autosaves while the room has changes.")]
        [SerializeField] private float _autosaveInterval = 120f;

        /// <summary>The open room's slot, or -1 before any room is opened.</summary>
        public int CurrentSlot { get; private set; } = -1;

        /// <summary>The open room's name, or "" before any room is opened.</summary>
        public string CurrentName => _meta != null ? _meta.name : "";

        /// <summary>A room is open — what "a location is loaded" means for the menu.</summary>
        public bool HasRoom => CurrentSlot >= 0;

        /// <summary>Fired after the open room or the set of slots changed.</summary>
        public event Action Changed;

        private SaveSlotStore _store;
        public SaveSlotStore Store => _store ??= SaveSlotStore.CreateDefault();

        // The open room: its name and creation date, shared by both its saves.
        private SlotMeta _meta;
        // The revision the AUTOSAVE last wrote (and, below, last pictured).
        private int _savedRevision;
        private int _thumbRevision;
        private float _nextAutosaveAt;
        private Task _pendingWrite;

        private RoomSaveManager Rooms => _rooms != null ? _rooms : GameContext.Get<RoomSaveManager>();
        private static int Revision => GameContext.Get<VRMP.Core.Undo.UndoManager>()?.Revision ?? 0;
        private bool Dirty => Revision != _savedRevision;

        private void OnEnable() => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        // --- Slots -------------------------------------------------------------------

        /// <summary>Every slot's two saves.</summary>
        public SlotEntry[] ListSlots()
        {
            WaitForWrite();
            return Store.ListSlots();
        }

        public static string DefaultName(int slot) => $"Кімната {slot + 1}";

        // --- Opening rooms -----------------------------------------------------------

        /// <summary>
        /// Start a new room in an empty slot (-1: the first free one) and save it straight
        /// away, so it has its card from the start. False if no slot is free or the slot
        /// is taken — a new room never overwrites a card.
        /// </summary>
        public bool NewRoom(int slot, string name)
        {
            var entries = ListSlots();
            if (slot < 0) slot = SaveSlotStore.FirstFree(entries);
            if (slot < 0 || slot >= entries.Length || !entries[slot].Empty) return false;

            var rooms = Rooms;
            if (rooms == null) { Debug.LogWarning("[VRMP] SaveSession: no RoomSaveManager."); return false; }

            SaveIfDirty();
            if (!rooms.ResetToBlank()) return false;

            long now = DateTime.UtcNow.Ticks;
            CurrentSlot = slot;
            _meta = new SlotMeta
            {
                name = string.IsNullOrWhiteSpace(name) ? DefaultName(slot) : name.Trim(),
                createdUtc = now,
                slot = slot,
            };

            SaveCurrent(SaveKind.Auto, withThumb: true);
            Debug.Log($"[VRMP] New room '{_meta.name}' in slot {slot}.");
            return true;
        }

        /// <summary>
        /// Open one of a room's saves. The open room is autosaved first. The open room's
        /// own autosave just resumes it: the menu has saved it already, so reading it back
        /// would only cost time. Its manual save does load — that is going back to it.
        /// </summary>
        public bool LoadSlot(int slot, SaveKind kind)
        {
            if (slot == CurrentSlot && HasRoom && kind == SaveKind.Auto) return true;

            WaitForWrite();
            string json = Store.ReadRoom(slot, kind);
            if (json == null) return false;

            RoomData data;
            try { data = JsonUtility.FromJson<RoomData>(json); }
            catch (Exception e) { Debug.LogError($"[VRMP] Slot {slot} is unreadable: {e.Message}"); return false; }

            var rooms = Rooms;
            if (data == null || rooms == null) return false;

            SaveIfDirty();
            if (!rooms.Load(data)) return false;

            var meta = Store.ReadMeta(slot, kind);
            CurrentSlot = slot;
            _meta = new SlotMeta
            {
                name = meta != null ? meta.name : DefaultName(slot),
                createdUtc = meta != null ? meta.createdUtc : 0,
                slot = slot,
            };

            // The autosave holds what was just loaded only when it is what was loaded. After
            // a manual save is opened the autosave is another room until it is written again
            // — the next menu or interval does that, with a picture.
            bool autoMatches = kind == SaveKind.Auto;
            _savedRevision = autoMatches ? Revision : int.MinValue;

            // A room with no picture yet (one copied from an old save) gets one the next
            // time the menu opens, changed or not.
            _thumbRevision = autoMatches && Store.HasThumb(slot, SaveKind.Auto) ? Revision : int.MinValue;
            _nextAutosaveAt = Time.unscaledTime + _autosaveInterval;

            Changed?.Invoke();
            Debug.Log($"[VRMP] Opened '{_meta.name}' from slot {slot} ({kind}).");
            return true;
        }

        /// <summary>
        /// Open the room with the newest manual save; with no manual save anywhere, the one
        /// with the newest autosave. False when there are no saves at all.
        /// </summary>
        public bool ContinueLatest()
        {
            var entries = ListSlots();
            int slot = SaveSlotStore.Latest(entries, SaveKind.Manual);
            if (slot >= 0) return LoadSlot(slot, SaveKind.Manual);

            slot = SaveSlotStore.Latest(entries, SaveKind.Auto);
            return slot >= 0 && LoadSlot(slot, SaveKind.Auto);
        }

        /// <summary>True when «Продовжити» has something to open.</summary>
        public static bool AnySave(SlotEntry[] entries) => Array.Exists(entries, e => !e.Empty);

        /// <summary>
        /// Delete one of a room's saves; the slot is freed once neither is left. The open
        /// room's saves cannot be deleted — the session would go on writing into them.
        /// </summary>
        public bool DeleteSlot(int slot, SaveKind kind)
        {
            if (slot == CurrentSlot) return false;

            WaitForWrite();
            Store.Delete(slot, kind);
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// Rename the open room, in both its saves. Only the name changes: renaming is not
        /// saving, so it neither writes a manual save nor moves either save's date.
        /// </summary>
        public bool RenameCurrent(string name)
        {
            if (!HasRoom || string.IsNullOrWhiteSpace(name)) return false;

            string old = _meta.name;
            string trimmed = name.Trim();

            WaitForWrite();
            try
            {
                Store.RenameRoom(CurrentSlot, trimmed);
            }
            catch (Exception e)
            {
                Debug.LogError($"[VRMP] Renaming slot {CurrentSlot} failed: {e.Message}");
                return false;
            }

            _meta.name = trimmed;
            Changed?.Invoke();
            Debug.Log($"[VRMP] Renamed slot {CurrentSlot}: '{old}' -> '{trimmed}'.");
            return true;
        }

        // --- Saving ------------------------------------------------------------------

        /// <summary>
        /// Write the open room into one of its slot's two saves. sync = false hands the
        /// file write to a worker thread; the capture itself always happens here, on the
        /// main thread.
        /// </summary>
        public bool SaveCurrent(SaveKind kind, bool withThumb, bool sync = true)
        {
            if (!HasRoom) return false;

            var rooms = Rooms;
            var data = rooms != null ? rooms.Capture() : null;
            if (data == null) return false;

            string json = JsonUtility.ToJson(data);
            byte[] jpg = withThumb ? RoomThumbnail.Capture() : null;

            long now = DateTime.UtcNow.Ticks;
            if (_meta.createdUtc == 0) _meta.createdUtc = now;

            // A fresh meta goes to the writer, so a save that starts while a worker is
            // still serialising the previous one cannot change the meta under it.
            var meta = new SlotMeta
            {
                name = _meta.name,
                createdUtc = _meta.createdUtc,
                savedUtc = now,
                kind = kind,
                blockCount = data.blocks.Count,
            };
            int slot = CurrentSlot;

            WaitForWrite();
            if (sync)
            {
                Write(Store, slot, kind, json, meta, jpg);
            }
            else
            {
                var store = Store;
                _pendingWrite = Task.Run(() => Write(store, slot, kind, json, meta, jpg));
            }

            // Only the autosave counts as "saved": a manual save leaves the autosave behind,
            // and the next one catches it up.
            if (kind == SaveKind.Auto)
            {
                _savedRevision = Revision;
                if (jpg != null) _thumbRevision = _savedRevision;
                _nextAutosaveAt = Time.unscaledTime + _autosaveInterval;
            }

            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// The menu has opened: autosave if anything changed, with a picture. If the room
        /// was already saved by a background autosave, only that save's picture is brought
        /// up to date.
        /// </summary>
        public void SaveForMenu()
        {
            if (!HasRoom) return;

            if (Dirty)
            {
                SaveCurrent(SaveKind.Auto, withThumb: true);
                return;
            }

            if (_thumbRevision == Revision) return;

            byte[] jpg = RoomThumbnail.Capture();
            if (jpg == null) return;

            WaitForWrite();
            Store.WriteThumb(CurrentSlot, SaveKind.Auto, jpg);
            _thumbRevision = Revision;
            Changed?.Invoke();
        }

        /// <summary>Synchronous autosave without a picture, if there is anything to save.</summary>
        public void SaveIfDirty()
        {
            if (HasRoom && Dirty) SaveCurrent(SaveKind.Auto, withThumb: false);
        }

        private static void Write(SaveSlotStore store, int slot, SaveKind kind, string json, SlotMeta meta, byte[] jpg)
        {
            try
            {
                store.Write(slot, kind, json, meta, jpg);
            }
            catch (Exception e)
            {
                Debug.LogError($"[VRMP] Saving slot {slot} ({kind}) failed: {e.Message}");
            }
        }

        private void WaitForWrite()
        {
            if (_pendingWrite == null) return;
            _pendingWrite.Wait();
            _pendingWrite = null;
        }

        // --- Autosave ----------------------------------------------------------------

        private void Update()
        {
            if (!HasRoom || Time.unscaledTime < _nextAutosaveAt) return;

            if (!Dirty)
            {
                _nextAutosaveAt = Time.unscaledTime + _autosaveInterval;
                return;
            }

            // Not now: try again next frame, until the player lets go.
            if (!SafeMoment()) return;

            SaveCurrent(SaveKind.Auto, withThumb: false, sync: false);
        }

        // A capture in the middle of a gesture would save a wall half-dragged or a block
        // still hanging on the hand. The dollhouse refuses anyway (RoomSaveManager.Capture).
        private static bool SafeMoment()
        {
            var mode = GameContext.Get<InteractionModeManager>();
            if (mode != null && (mode.Current == InteractionMode.DollhouseView ||
                                 mode.Current == InteractionMode.Pause))
                return false;

            var build = GameContext.Get<BuildManager>();
            if (build != null && build.IsBuilding) return false;

            foreach (var g in FindObjectsByType<GrabHand>(FindObjectsSortMode.None))
                if (g.IsHolding) return false;

            return true;
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) SaveIfDirty();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) SaveIfDirty();
        }

        private void OnApplicationQuit()
        {
            SaveIfDirty();
            WaitForWrite();
        }
    }
}
