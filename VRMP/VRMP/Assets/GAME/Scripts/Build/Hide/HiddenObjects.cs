// HiddenObjects.cs
// The registry of objects the player has hidden (A on a selection), and the one place
// that knows how to hide and show them again.
//
// HIDDEN IS NOT INACTIVE. SetActive(false) looks like the obvious tool and is wrong
// three ways over: RoomSaveManager finds blocks with FindObjectsByType (active only), so
// a hidden block would silently vanish from the save; the ceiling's live binding reads
// wall tops, and walls' joints read their neighbours; and an inactive object's OnDisable
// unregisters it from whatever registry it lives in. Hiding is a VIEW state — the object
// must stay a full member of the room.
//
// So hiding switches off only the two things the player meets:
//   Renderers -> forceRenderingOff. A separate flag from `enabled`, which other systems
//                (OpeningFrameTag, RoomPositioner dimming) toggle for their own reasons;
//                using it means they cannot accidentally un-hide anything, and we never
//                stomp on their state.
//   Colliders -> enabled = false. There is no equivalent spare flag, and the collider is
//                what makes the object reachable: without this the ray still "hits" an
//                invisible wall and the player can neither select nor build behind it.
//
// Each component's ORIGINAL state is recorded and restored on show, so a collider that
// was already off (an opening's stale collider, a preview) does not come back on.
//
// ENFORCED EVERY FRAME (HideController.LateUpdate -> Enforce). Walls rebuild their
// colliders when a neighbour moves (WallColliderBuilder re-enables boxes), openings
// spawn decoration children at runtime — either would make a hidden object reappear
// piecemeal. Enforce re-applies the hide to whatever is under each hidden root now.
//
// Not saved: a loaded room always comes back fully visible. Entries whose root was
// destroyed (deleted by undo, wiped by a room load) are pruned.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Hide
{
    public static class HiddenObjects
    {
        private sealed class Entry
        {
            public GameObject Root;
            public readonly List<Renderer> Renderers = new();
            public readonly List<bool> RendererWasOff = new();
            public readonly List<Collider> Colliders = new();
            public readonly List<bool> ColliderWasOn = new();
        }

        private static readonly List<Entry> _entries = new();

        // Components already owned by SOME entry. A component under two hidden roots
        // (a nested hide) belongs to the first one, so its original state is recorded
        // once — the second would record "already hidden" and restore it hidden forever.
        private static readonly HashSet<int> _owned = new();

        private static readonly List<Renderer> _rBuf = new();
        private static readonly List<Collider> _cBuf = new();

        /// <summary>Raised whenever the hidden set changes (hide, show, prune).</summary>
        public static event Action Changed;

        /// <summary>How many objects are hidden right now.</summary>
        public static int Count
        {
            get { Prune(); return _entries.Count; }
        }

        /// <summary>Snapshot of the hidden roots (live ones only).</summary>
        public static List<GameObject> Roots()
        {
            Prune();
            var list = new List<GameObject>(_entries.Count);
            foreach (var e in _entries) list.Add(e.Root);
            return list;
        }

        public static bool IsHidden(GameObject root) => Find(root) != null;

        /// <summary>Hide an object and everything under it. No-op if already hidden.</summary>
        public static void Hide(GameObject root)
        {
            if (root == null || Find(root) != null) return;

            var e = new Entry { Root = root };
            _entries.Add(e);
            Apply(e);

            Changed?.Invoke();
        }

        /// <summary>Show a hidden object again, restoring every component's own state.</summary>
        public static void Show(GameObject root)
        {
            var e = Find(root);
            if (e == null) return;

            Restore(e);
            _entries.Remove(e);
            Physics.SyncTransforms();   // Auto Sync Transforms is off in this project

            Changed?.Invoke();
        }

        /// <summary>Show everything. Returns the roots that were shown.</summary>
        public static List<GameObject> ShowAll()
        {
            var shown = Roots();
            if (shown.Count == 0) return shown;

            foreach (var e in _entries) Restore(e);
            _entries.Clear();
            _owned.Clear();
            Physics.SyncTransforms();

            Changed?.Invoke();
            return shown;
        }

        /// <summary>
        /// Re-apply every hide to what is under its root NOW. Picks up children spawned
        /// after the hide and colliders another system switched back on. Called once a
        /// frame by HideController.
        /// </summary>
        public static void Enforce()
        {
            if (_entries.Count == 0) return;

            bool pruned = false;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var e = _entries[i];
                if (e.Root == null) { Forget(e); _entries.RemoveAt(i); pruned = true; continue; }
                Apply(e);
            }

            if (pruned) Changed?.Invoke();
        }

        // --- internals ---------------------------------------------------------------

        private static void Apply(Entry e)
        {
            e.Root.GetComponentsInChildren(true, _rBuf);
            foreach (var r in _rBuf)
            {
                if (r == null) continue;

                int idx = e.Renderers.IndexOf(r);
                if (idx < 0)
                {
                    if (!_owned.Add(r.GetInstanceID())) continue;   // another entry's
                    e.Renderers.Add(r);
                    e.RendererWasOff.Add(r.forceRenderingOff);
                }

                if (!r.forceRenderingOff) r.forceRenderingOff = true;
            }

            e.Root.GetComponentsInChildren(true, _cBuf);
            foreach (var c in _cBuf)
            {
                if (c == null) continue;

                int idx = e.Colliders.IndexOf(c);
                if (idx < 0)
                {
                    if (!_owned.Add(c.GetInstanceID())) continue;
                    e.Colliders.Add(c);
                    e.ColliderWasOn.Add(c.enabled);
                }
                else if (c.enabled)
                {
                    // Something switched it back on while hidden (a wall rebuilding its
                    // boxes). That system wants it ON, so that is what show restores.
                    e.ColliderWasOn[idx] = true;
                }

                if (c.enabled) c.enabled = false;
            }

            _rBuf.Clear();
            _cBuf.Clear();
        }

        private static void Restore(Entry e)
        {
            for (int i = 0; i < e.Renderers.Count; i++)
                if (e.Renderers[i] != null) e.Renderers[i].forceRenderingOff = e.RendererWasOff[i];

            for (int i = 0; i < e.Colliders.Count; i++)
                if (e.Colliders[i] != null) e.Colliders[i].enabled = e.ColliderWasOn[i];

            Forget(e);
        }

        private static void Forget(Entry e)
        {
            // A destroyed component's instance id is still what we stored, so this works
            // for pruned entries too (the Unity object compares null, the int does not).
            foreach (var r in e.Renderers) if (!ReferenceEquals(r, null)) _owned.Remove(r.GetInstanceID());
            foreach (var c in e.Colliders) if (!ReferenceEquals(c, null)) _owned.Remove(c.GetInstanceID());
        }

        private static Entry Find(GameObject root)
        {
            if (root == null) return null;
            foreach (var e in _entries) if (e.Root == root) return e;
            return null;
        }

        private static void Prune()
        {
            bool pruned = false;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].Root != null) continue;
                Forget(_entries[i]);
                _entries.RemoveAt(i);
                pruned = true;
            }
            if (pruned) Changed?.Invoke();
        }
    }
}
