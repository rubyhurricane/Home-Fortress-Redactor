// CeilingMarkers.cs
// The pool of hoverable beads the ceiling mode puts on wall tops and on ceiling vertices.
//
// Lifted from PinController.CreateMarker, which is the system this feature was asked to
// copy its point-creation from. The mechanics are the same and hard-won:
//   - primitives created at runtime, never a prefab, so there is nothing to wire;
//   - pooled and toggled with SetActive, never destroyed, because a hover moves between
//     objects every few frames;
//   - the COLLIDER is enlarged past the visual (_colliderScale) so a bead is easy to hit
//     in VR while still reading as a small point;
//   - isTrigger, so markers never push anything about.
//
// THE LOOK IS THE PIN MODE'S (MarkerLook). A bead's COLOUR says only its state — chosen
// (already in the contour) or not — and the bead under the ray is shown by a RIM on its
// own edge plus a slight growth, never by a third colour. So a chosen bead under the ray
// still reads as chosen. The HITBOX keeps one world size whether the bead is hovered or
// not, so it cannot change size under the ray at the moment the ray finds it.
//
// BEADS TOO CLOSE TOGETHER ARE ONE BEAD. At a room corner two walls each put a top point
// in nearly the same place, and two overlapping beads only confuse — which one is which,
// and which did the tap take? Add() folds a bead into one already within the merge
// distance (set by the controller: half a bead radius) and returns that one instead. A
// merged bead is chosen when ANY of the points it stands for is.
//
// ⚠ AUTO SYNC TRANSFORMS IS OFF PROJECT-WIDE. Markers are moved and then raycast within
// the same Update, so the physics scene must be told — see SyncForRaycast. PinController
// does not do this and lives with a one-frame lag; for dragging a vertex that lag is
// visible, so it is fixed here.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build.Pin;

namespace VRMP.Ceiling
{
    public class CeilingMarkers
    {
        private readonly List<Transform> _pool = new();

        // Parallel to _pool: is that bead in the "chosen" state. Swapped with it.
        private readonly List<bool> _chosen = new();

        private int _used;

        private readonly float _scale;
        private readonly float _colliderScale;
        private readonly MarkerLook _look;

        /// <param name="scale">Bead diameter, metres.</param>
        /// <param name="colliderScale">Hitbox diameter as a multiple of the bead's.</param>
        /// <param name="look">Colours and hover rim; null draws plain beads.</param>
        public CeilingMarkers(float scale, float colliderScale, MarkerLook look)
        {
            _scale = scale;
            _colliderScale = colliderScale;
            _look = look;
        }

        /// <summary>How many markers are currently shown.</summary>
        public int Count => _used;

        /// <summary>Is the marker at <paramref name="index"/> in the chosen state.</summary>
        public bool IsChosen(int index) => index >= 0 && index < _used && _chosen[index];

        /// <summary>Start a fresh frame's worth of markers.</summary>
        public void Begin() => _used = 0;

        /// <summary>
        /// Place one bead at a world position, or fold it into a bead already closer than
        /// <paramref name="mergeDistance"/> (0 or less: never merge). Returns the bead's
        /// index; <paramref name="merged"/> says whether that was an existing one.
        /// </summary>
        public int Add(Vector3 world, bool chosen, float mergeDistance, out bool merged)
        {
            if (mergeDistance > 0f)
            {
                int near = IndexAt(world, mergeDistance);
                if (near >= 0)
                {
                    merged = true;

                    // Chosen if ANY point it stands for is: the bead is where the player
                    // will look to see whether this corner is already in the contour.
                    if (chosen && !_chosen[near])
                    {
                        _chosen[near] = true;
                        Paint(near, hovered: false);
                    }
                    return near;
                }
            }

            merged = false;

            while (_pool.Count <= _used) { _pool.Add(Create()); _chosen.Add(false); }

            var m = _pool[_used];
            m.gameObject.SetActive(true);
            m.position = world;
            m.rotation = Quaternion.identity;
            _chosen[_used] = chosen;

            Paint(_used, hovered: false);
            return _used++;
        }

        /// <summary>Place one bead without merging. Returns its index.</summary>
        public int Add(Vector3 world, bool chosen) => Add(world, chosen, 0f, out _);

        /// <summary>
        /// Index of a marker already placed at this position this frame, or -1.
        /// </summary>
        public int IndexAt(Vector3 world, float tolerance)
        {
            float tolSqr = tolerance * tolerance;

            for (int i = 0; i < _used; i++)
                if ((_pool[i].position - world).sqrMagnitude <= tolSqr) return i;

            return -1;
        }

        /// <summary>
        /// Drop the marker at <paramref name="index"/> by moving the LAST one into its
        /// slot — the standard swap-remove, so the pool stays contiguous without shifting
        /// everything after it.
        ///
        /// The caller owns a list running parallel to this one and MUST apply the same
        /// swap to it; the returned index says which entry moved (or -1 when the removed
        /// marker was itself the last). Getting that wrong silently mismatches every
        /// marker with someone else's meaning, which is why this reports it rather than
        /// leaving the caller to work it out.
        /// </summary>
        public int SwapRemoveAt(int index)
        {
            if (index < 0 || index >= _used) return -1;

            int last = _used - 1;

            if (index != last)
            {
                // Swap the TRANSFORMS, not the positions: the objects are pooled, so the
                // one being dropped goes back to the tail for the next Add to reuse. The
                // state goes with its bead.
                (_pool[index], _pool[last]) = (_pool[last], _pool[index]);
                (_chosen[index], _chosen[last]) = (_chosen[last], _chosen[index]);
            }

            _pool[last].gameObject.SetActive(false);
            _used--;

            return index != last ? last : -1;
        }

        /// <summary>
        /// Show the bead under the ray: its own state's colour with a rim, drawn a little
        /// bigger. Called once per frame after Add, which resets every bead to un-hovered.
        /// A negative index is a no-op, so "nothing hovered" needs no special case.
        /// </summary>
        public void SetHovered(int index)
        {
            if (index < 0 || index >= _used) return;
            Paint(index, hovered: true);
        }

        /// <summary>The material and size of one bead, from its state and hover.</summary>
        private void Paint(int index, bool hovered)
        {
            var t = _pool[index];

            // Grow only when the rim can be drawn: without it the growth alone would say
            // "hovered" with nothing to show what the bigger bead means.
            bool rim = hovered && _look != null && _look.HasRim;
            float visual = rim ? _look.Grow : 1f;

            t.localScale = Vector3.one * (_scale * visual);

            // THE HITBOX KEEPS ONE WORLD SIZE. Its radius is in the bead's local units, so
            // it is divided back by whatever the visual scale is (PinController.SetMarkerSize).
            var col = t.GetComponent<SphereCollider>();
            if (col != null) col.radius = 0.5f * _colliderScale / visual;   // primitive radius is 0.5

            if (_look == null) return;
            var mat = _look.For(_chosen[index], rim);
            var r = t.GetComponent<Renderer>();
            if (mat != null && r.sharedMaterial != mat) r.sharedMaterial = mat;
        }

        /// <summary>Hide every marker the current frame did not use.</summary>
        public void End()
        {
            for (int i = _used; i < _pool.Count; i++)
                if (_pool[i] != null) _pool[i].gameObject.SetActive(false);
        }

        /// <summary>Hide all markers (leaving the mode).</summary>
        public void HideAll()
        {
            _used = 0;
            for (int i = 0; i < _pool.Count; i++)
                if (_pool[i] != null) _pool[i].gameObject.SetActive(false);
        }

        /// <summary>Destroy the pool. Call from OnDestroy — these live at the scene root.</summary>
        public void Dispose()
        {
            for (int i = 0; i < _pool.Count; i++)
            {
                if (_pool[i] == null) continue;
                if (Application.isPlaying) Object.Destroy(_pool[i].gameObject);
                else Object.DestroyImmediate(_pool[i].gameObject);
            }
            _pool.Clear();
            _chosen.Clear();
            _used = 0;
        }

        public Vector3 PositionOf(int index) =>
            index >= 0 && index < _used ? _pool[index].position : Vector3.zero;

        /// <summary>The bead object itself, for tests and diagnostics.</summary>
        public Transform TransformOf(int index) =>
            index >= 0 && index < _used ? _pool[index] : null;

        /// <summary>
        /// Push this frame's marker positions into the physics scene.
        ///
        /// MANDATORY before Raycast: the project runs with Auto Sync Transforms OFF, so a
        /// collider moved from script is not where the query thinks it is until a sync.
        /// Physics otherwise only catches up in FixedUpdate, which a raycast issued from
        /// Update never waits for.
        /// </summary>
        public void SyncForRaycast() => Physics.SyncTransforms();

        /// <summary>
        /// Which marker is under the ray, or -1.
        ///
        /// QueryTriggerInteraction.Collide is REQUIRED — the markers are triggers, and the
        /// project's default query setting ignores those, so a plain raycast finds nothing
        /// at all. (HandRay uses Ignore deliberately, which is why this is a separate cast
        /// rather than a reuse of the hand's hit.)
        /// </summary>
        public int Raycast(Ray ray, float maxDistance, LayerMask mask)
        {
            int hits = Physics.RaycastNonAlloc(ray, _hits, maxDistance, mask,
                                               QueryTriggerInteraction.Collide);

            float best = float.MaxValue;
            int found = -1;

            for (int h = 0; h < hits; h++)
            {
                for (int i = 0; i < _used; i++)
                {
                    if (!_pool[i].gameObject.activeSelf) continue;
                    if (_hits[h].collider.transform == _pool[i] && _hits[h].distance < best)
                    {
                        best = _hits[h].distance;
                        found = i;
                    }
                }
            }

            return found;
        }

        private static readonly RaycastHit[] _hits = new RaycastHit[32];

        private Transform Create()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "[CeilingMarker]";

            // Enlarge only the collider so markers are easy to hover, while the visible
            // bead stays small. Paint() keeps it at this world size.
            var col = go.GetComponent<SphereCollider>();
            col.isTrigger = true;
            col.radius = 0.5f * _colliderScale;   // sphere primitive radius is 0.5

            var r = go.GetComponent<Renderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            go.SetActive(false);
            return go.transform;
        }
    }
}
