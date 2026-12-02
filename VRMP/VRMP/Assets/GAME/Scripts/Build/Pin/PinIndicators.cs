// PinIndicators.cs
// Small always-visible beads on every pinned point in the room.
//
// The pin tool's own markers are only up while the tool is on. The pins outlive it —
// and an object that will not move or turn in Main, with nothing on it to say why, looks
// like a bug. So every pinned point keeps a small violet bead (a third of a pin-mode
// marker by default) wherever the player is.
//
// Owned by PinController (a plain class, not a component) so it needs no scene wiring:
// the material and size come from the controller that is already set up.
//
// THE BEADS HAVE NO COLLIDER. They are display only; a collider on them would sit in
// front of every pinned corner and take hand rays meant for the object behind.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VRMP.Build.Parallelepiped;

namespace VRMP.Build.Pin
{
    public sealed class PinIndicators
    {
        private readonly List<Transform> _pool = new();
        private int _used;

        // A fully pinned object has no points of its own: like the pin tool, which paints
        // every marker pinned, it shows a bead on every corner. Those come from the mesh,
        // which is too costly to walk every frame, so they are cached per object and
        // recomputed only when its size changes (a fully pinned object cannot be scaled,
        // but a wall can still get an opening cut, which is why walls are not cached —
        // they have their own two points).
        private sealed class VertCache
        {
            public Vector3 Scale;
            public List<Vector3> Verts;
        }
        private readonly Dictionary<PinState, VertCache> _fullCache = new();
        private readonly List<PinState> _dead = new();

        /// <summary>
        /// Place the beads for this frame.
        /// <paramref name="skipA"/>/<paramref name="skipB"/> are objects the pin tool is
        /// drawing its own markers on right now; they get no beads.
        /// </summary>
        public void Refresh(Material material, float size, float minSeparation,
                            Transform skipA, Transform skipB)
        {
            _used = 0;

            // In the dollhouse view the room is shrunk through the world pivot; the beads
            // shrink with it so they stay the same size relative to the furniture.
            var pivot = WorldPivot.Root;
            if (pivot != null) size *= Mathf.Abs(pivot.lossyScale.x);

            var all = PinState.All;
            for (int i = 0; i < all.Count; i++)
            {
                var pin = all[i];
                if (pin == null || !pin.HasAnyPin) continue;

                Transform t = pin.transform;
                if (!t.gameObject.activeInHierarchy) continue;
                if (t == skipA || t == skipB) continue;

                // A group MEMBER keeps an inert copy of its pins (GroupFactory.
                // CollectMemberPins); the live ones are on the group root. Drawing both
                // would double up every bead and keep showing a member's pins after they
                // were changed on the group.
                if (VRMP.Build.Group.GroupRoot.Resolve(t) != t) continue;

                var wall = WallPinPoints.WallOf(t);
                if (wall != null)
                {
                    // Asked by END, matched by side, like the pin tool's colours — the
                    // stored point drifts from the face centre when an opening is cut.
                    for (int end = 0; end < 2; end++)
                        if (WallPinPoints.IsEndPinned(wall, end))
                            Place(t.TransformPoint(WallPinPoints.EndFaceLocal(wall, end)),
                                  material, size);
                    continue;
                }

                if (pin.FullyPinned)
                {
                    var verts = FullVerts(pin, minSeparation);
                    for (int k = 0; k < verts.Count; k++)
                        Place(t.TransformPoint(verts[k]), material, size);
                    continue;
                }

                var pts = pin.PinnedLocal;
                for (int k = 0; k < pts.Count; k++)
                    Place(t.TransformPoint(pts[k]), material, size);
            }

            for (int i = _used; i < _pool.Count; i++)
                if (_pool[i] != null && _pool[i].gameObject.activeSelf)
                    _pool[i].gameObject.SetActive(false);

            PruneCache();
        }

        private List<Vector3> FullVerts(PinState pin, float minSeparation)
        {
            Vector3 scale = pin.transform.lossyScale;
            if (!_fullCache.TryGetValue(pin, out var c))
            {
                c = new VertCache();
                _fullCache[pin] = c;
            }

            if (c.Verts == null || c.Scale != scale)
            {
                c.Verts = MeshVertexUtil.UniqueLocalVertices(pin.transform, minSeparation);
                c.Scale = scale;
            }
            return c.Verts;
        }

        // Drop cache entries for objects that were destroyed or are no longer fully pinned.
        private void PruneCache()
        {
            if (_fullCache.Count == 0) return;

            _dead.Clear();
            foreach (var kv in _fullCache)
                if (kv.Key == null || !kv.Key.FullyPinned) _dead.Add(kv.Key);
            for (int i = 0; i < _dead.Count; i++) _fullCache.Remove(_dead[i]);
        }

        private void Place(Vector3 world, Material material, float size)
        {
            if (_used == _pool.Count) _pool.Add(Create());

            var m = _pool[_used];
            if (m == null) { m = Create(); _pool[_used] = m; }
            _used++;

            m.SetPositionAndRotation(world, Quaternion.identity);
            m.localScale = Vector3.one * size;

            var r = m.GetComponent<Renderer>();
            if (material != null && r.sharedMaterial != material) r.sharedMaterial = material;

            if (!m.gameObject.activeSelf) m.gameObject.SetActive(true);
        }

        private static Transform Create()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.SetActive(false);
            go.name = "[PinIndicator]";

            // DestroyImmediate, not Destroy: a deferred destroy leaves the collider live
            // until the end of the frame, and the bead is shown this same frame.
            Object.DestroyImmediate(go.GetComponent<Collider>());

            var r = go.GetComponent<Renderer>();
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;

            return go.transform;
        }

        /// <summary>Destroy every bead (owner going away).</summary>
        public void Dispose()
        {
            for (int i = 0; i < _pool.Count; i++)
                if (_pool[i] != null) Object.Destroy(_pool[i].gameObject);
            _pool.Clear();
            _fullCache.Clear();
            _used = 0;
        }
    }
}
